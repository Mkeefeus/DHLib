// The named pipe server: accepts local clients, runs their requests and delivers events.
#pragma once

namespace dh::PipeServer {

// Starts the accept and event threads. Returns false if the pipe could not be created.
bool Start();

// Disconnects every client and waits for all server threads. Returns false if a thread did not stop in time,
// in which case the DLL must stay loaded, because that thread is still running its code.
bool Stop();

}  // namespace dh::PipeServer
