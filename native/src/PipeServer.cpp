#define WIN32_LEAN_AND_MEAN
#include "PipeServer.h"

#include <windows.h>

#include <atomic>
#include <list>
#include <memory>
#include <mutex>
#include <vector>

#include "EngineLayout.h"
#include "GameThread.h"
#include "Protocol.h"

namespace dh::PipeServer {
namespace {

namespace P = dh::protocol;

constexpr const wchar_t* PipeName = L"\\\\.\\pipe\\DishonoredBridge";
constexpr DWORD PipeBufferBytes = 64 * 1024;
constexpr DWORD WriteTimeoutMs = 5000;  // a client that stops reading is disconnected
constexpr DWORD ThreadStopTimeoutMs = 20000;

#ifdef DH_DEBUG_COMMANDS
constexpr const char* Flavor = "debug";
#else
constexpr const char* Flavor = "release";
#endif

HANDLE g_stopEvent = nullptr;

// One connected client. The handle uses overlapped I/O, so the event thread can write while the client thread is
// blocked in a read. (A synchronous pipe handle would serialize the two and deadlock.)
class Client {
public:
    explicit Client(HANDLE pipe) : pipe_(pipe) {
        readEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        writeEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    }
    ~Client() {
        DisconnectNamedPipe(pipe_);
        CloseHandle(pipe_);
        CloseHandle(readEvent_);
        CloseHandle(writeEvent_);
    }
    Client(const Client&) = delete;
    Client& operator=(const Client&) = delete;

    bool ReadExact(void* buffer, DWORD size) {
        auto* cursor = static_cast<uint8_t*>(buffer);
        while (size > 0) {
            DWORD transferred = 0;
            if (!Transfer(false, cursor, size, readEvent_, INFINITE, transferred) || transferred == 0) return false;
            cursor += transferred;
            size -= transferred;
        }
        return true;
    }

    bool Send(const std::vector<uint8_t>& frame) {
        std::lock_guard<std::mutex> lock(writeMutex_);
        const uint8_t* cursor = frame.data();
        DWORD remaining = static_cast<DWORD>(frame.size());
        while (remaining > 0) {
            DWORD transferred = 0;
            if (!Transfer(true, const_cast<uint8_t*>(cursor), remaining, writeEvent_, WriteTimeoutMs, transferred) ||
                transferred == 0) {
                CancelIoEx(pipe_, nullptr);  // also wakes the client thread's read, which ends the connection
                return false;
            }
            cursor += transferred;
            remaining -= transferred;
        }
        return true;
    }

    std::atomic<bool> receivesEvents{ false };
    std::atomic<bool> finished{ false };

private:
    bool Transfer(bool write, uint8_t* buffer, DWORD size, HANDLE event, DWORD timeoutMs, DWORD& transferred) {
        OVERLAPPED overlapped = {};
        overlapped.hEvent = event;
        ResetEvent(event);
        BOOL completed = write ? WriteFile(pipe_, buffer, size, nullptr, &overlapped)
                               : ReadFile(pipe_, buffer, size, nullptr, &overlapped);
        if (!completed && GetLastError() != ERROR_IO_PENDING) return false;

        HANDLE waits[2] = { event, g_stopEvent };
        DWORD waited = WaitForMultipleObjects(2, waits, FALSE, timeoutMs);
        if (waited != WAIT_OBJECT_0) {
            // The kernel still owns the buffer and OVERLAPPED until the cancelled operation completes.
            CancelIoEx(pipe_, &overlapped);
            GetOverlappedResult(pipe_, &overlapped, &transferred, TRUE);
            return false;
        }
        return GetOverlappedResult(pipe_, &overlapped, &transferred, FALSE) != FALSE;
    }

    HANDLE pipe_;
    HANDLE readEvent_;
    HANDLE writeEvent_;
    std::mutex writeMutex_;
};

// Threads are plain Windows handles on purpose. When the game exits, Windows ends these threads and then runs this
// DLL's static destructors, and destroying a std::thread that was never joined aborts the process.
struct ClientSlot {
    std::shared_ptr<Client> client;
    HANDLE thread;
};

std::mutex g_clientsMutex;
std::list<ClientSlot> g_clients;
HANDLE g_acceptThread = nullptr;
HANDLE g_eventThread = nullptr;
std::atomic<bool> g_running{ false };

bool ReadFrame(Client& client, P::Frame& frame) {
    uint8_t lengthBytes[4];
    if (!client.ReadExact(lengthBytes, 4)) return false;
    uint32_t length = lengthBytes[0] | (lengthBytes[1] << 8) | (lengthBytes[2] << 16) | (static_cast<uint32_t>(lengthBytes[3]) << 24);
    if (length < 5 || length > P::MaxFrameBytes) return false;

    std::vector<uint8_t> bytes(length);
    if (!client.ReadExact(bytes.data(), length)) return false;
    frame.type = static_cast<P::FrameType>(bytes[0]);
    frame.requestId = bytes[1] | (bytes[2] << 8) | (bytes[3] << 16) | (static_cast<uint32_t>(bytes[4]) << 24);
    frame.body.assign(bytes.begin() + 5, bytes.end());
    return true;
}

void SendError(Client& client, uint32_t requestId, const std::string& message) {
    client.Send(P::Encode(P::FrameType::Error, requestId, P::EncodeError(message)));
}

bool Handshake(Client& client) {
    P::Frame frame;
    if (!ReadFrame(client, frame)) return false;
    uint32_t clientVersion = 0;
    if (frame.type != P::FrameType::Hello || !P::DecodeHello(frame.body, clientVersion)) {
        SendError(client, frame.requestId, "the first frame must be Hello");
        return false;
    }
    if (clientVersion != P::Version) {
        SendError(client, frame.requestId, "protocol version mismatch: bridge speaks " + std::to_string(P::Version) +
                                               ", client speaks " + std::to_string(clientVersion));
        return false;
    }
    auto reply = P::EncodeHelloReply(layout::GameBuild, Flavor, GameThread::IsActive());
    if (!client.Send(P::Encode(P::FrameType::HelloReply, frame.requestId, reply))) return false;
    client.receivesEvents = true;
    return true;
}

void ServeClient(std::shared_ptr<Client> client) {
    if (Handshake(*client)) {
        P::Frame frame;
        while (ReadFrame(*client, frame)) {
            P::Request request;
            if (frame.type != P::FrameType::Request || !P::DecodeRequest(frame.body, request)) {
                SendError(*client, frame.requestId, "malformed request");
                break;
            }
            auto results = RunRequest(request.commands, request.stopOnError);
            if (!client->Send(P::Encode(P::FrameType::Response, frame.requestId, P::EncodeResponse(results)))) break;
        }
    }
    client->receivesEvents = false;
    client->finished = true;
}

DWORD WINAPI ClientThread(LPVOID parameter) {
    std::unique_ptr<std::shared_ptr<Client>> client(static_cast<std::shared_ptr<Client>*>(parameter));
    ServeClient(*client);
    return 0;
}

// Releases threads of clients that have disconnected.
void ReapFinishedClients() {
    std::lock_guard<std::mutex> lock(g_clientsMutex);
    for (auto it = g_clients.begin(); it != g_clients.end();) {
        if (it->client->finished) {
            WaitForSingleObject(it->thread, INFINITE);
            CloseHandle(it->thread);
            it = g_clients.erase(it);
        } else {
            ++it;
        }
    }
}

HANDLE CreateInstance(bool firstInstance) {
    DWORD openMode = PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | (firstInstance ? FILE_FLAG_FIRST_PIPE_INSTANCE : 0);
    return CreateNamedPipeW(PipeName, openMode, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                            PIPE_UNLIMITED_INSTANCES, PipeBufferBytes, PipeBufferBytes, 0, nullptr);
}

// Waits for a client on this instance. Returns false if the server is stopping or the wait failed.
bool WaitForConnection(HANDLE pipe) {
    HANDLE connected = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    OVERLAPPED overlapped = {};
    overlapped.hEvent = connected;
    bool success = false;

    if (ConnectNamedPipe(pipe, &overlapped)) {
        success = true;
    } else {
        DWORD error = GetLastError();
        if (error == ERROR_PIPE_CONNECTED) {
            success = true;
        } else if (error == ERROR_IO_PENDING) {
            HANDLE waits[2] = { connected, g_stopEvent };
            if (WaitForMultipleObjects(2, waits, FALSE, INFINITE) == WAIT_OBJECT_0) {
                DWORD ignored;
                success = GetOverlappedResult(pipe, &overlapped, &ignored, FALSE) != FALSE;
            } else {
                DWORD ignored;
                CancelIoEx(pipe, &overlapped);
                GetOverlappedResult(pipe, &overlapped, &ignored, TRUE);
            }
        }
    }
    CloseHandle(connected);
    return success;
}

DWORD WINAPI AcceptThread(LPVOID firstPipe) {
    HANDLE pipe = static_cast<HANDLE>(firstPipe);
    while (WaitForSingleObject(g_stopEvent, 0) != WAIT_OBJECT_0) {
        if (!WaitForConnection(pipe)) {
            if (WaitForSingleObject(g_stopEvent, 0) == WAIT_OBJECT_0) break;
            DisconnectNamedPipe(pipe);  // that client left early; reuse the instance
            continue;
        }
        auto client = std::make_shared<Client>(pipe);
        pipe = INVALID_HANDLE_VALUE;
        HANDLE thread = CreateThread(nullptr, 0, ClientThread, new std::shared_ptr<Client>(client), 0, nullptr);
        if (thread) {
            std::lock_guard<std::mutex> lock(g_clientsMutex);
            g_clients.push_back({ client, thread });
        }
        ReapFinishedClients();
        pipe = CreateInstance(false);
        if (pipe == INVALID_HANDLE_VALUE) break;
    }
    if (pipe != INVALID_HANDLE_VALUE) CloseHandle(pipe);
    return 0;
}

DWORD WINAPI EventThread(LPVOID) {
    while (WaitForSingleObject(g_stopEvent, 0) != WAIT_OBJECT_0) {
        std::vector<events::GameEvent> batch;
        if (!events::WaitForEvents(batch, 100)) continue;

        std::vector<std::shared_ptr<Client>> receivers;
        {
            std::lock_guard<std::mutex> lock(g_clientsMutex);
            for (const ClientSlot& slot : g_clients)
                if (slot.client->receivesEvents) receivers.push_back(slot.client);
        }
        for (const events::GameEvent& event : batch) {
            auto frame = P::Encode(P::FrameType::Event, 0, P::EncodeEvent(event));
            for (auto& client : receivers)
                if (client->receivesEvents && !client->Send(frame)) client->receivesEvents = false;
        }
    }
    return 0;
}

}  // namespace

bool Start() {
    g_stopEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    // FIRST_PIPE_INSTANCE: fail rather than join a pipe another process has already created under this name.
    HANDLE pipe = CreateInstance(true);
    if (pipe == INVALID_HANDLE_VALUE) {
        OutputDebugStringA("DishonoredBridge: could not create the pipe\n");
        return false;
    }
    g_running = true;
    g_acceptThread = CreateThread(nullptr, 0, AcceptThread, pipe, 0, nullptr);
    g_eventThread = CreateThread(nullptr, 0, EventThread, nullptr, 0, nullptr);
    return true;
}

bool Stop() {
    if (!g_running) return true;
    g_running = false;
    SetEvent(g_stopEvent);
    events::WakeWaiters();

    HANDLE serverThreads[2] = { g_acceptThread, g_eventThread };
    if (WaitForMultipleObjects(2, serverThreads, TRUE, ThreadStopTimeoutMs) != WAIT_OBJECT_0) return false;
    CloseHandle(g_acceptThread);
    CloseHandle(g_eventThread);

    std::lock_guard<std::mutex> lock(g_clientsMutex);
    for (ClientSlot& slot : g_clients) {
        if (WaitForSingleObject(slot.thread, ThreadStopTimeoutMs) != WAIT_OBJECT_0) return false;
        CloseHandle(slot.thread);
    }
    g_clients.clear();
    CloseHandle(g_stopEvent);
    g_stopEvent = nullptr;
    return true;
}

}  // namespace dh::PipeServer
