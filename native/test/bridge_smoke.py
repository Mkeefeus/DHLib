"""Smoke test for the native bridge. Run it with the game at the main menu and the debug bridge injected.

It reads engine state, writes back values it just read, and unloads the bridge at the end (pass --keep to stay loaded).
It does not load or write save files.
"""

from __future__ import annotations

import struct
import sys
import threading
import time

PIPE = r"\\.\pipe\DishonoredBridge"
HELLO, HELLO_REPLY, REQUEST, RESPONSE, EVENT, ERROR = 1, 2, 3, 4, 5, 6
OK, FAILED, SKIPPED, TIMED_OUT = 0, 1, 2, 3
PROTOCOL_VERSION = 1


def encode_string(text: str) -> bytes:
    data = text.encode("utf-8")
    return struct.pack("<I", len(data)) + data


class Bridge:
    """A minimal protocol client."""

    def __init__(self, version: int = PROTOCOL_VERSION, handshake: bool = True):
        self.pipe = open(PIPE, "r+b", buffering=0)
        self.next_id = 1
        self.events: list[tuple[int, str, str, str]] = []
        if handshake:
            self.send(HELLO, struct.pack("<I", version))
            kind, _, body = self.read_frame()
            self.hello = (kind, body)

    def send(self, kind: int, body: bytes) -> int:
        request_id = self.next_id
        self.next_id += 1
        self.pipe.write(struct.pack("<IBI", 5 + len(body), kind, request_id) + body)
        return request_id

    def read_exact(self, size: int) -> bytes:
        data = b""
        while len(data) < size:
            chunk = self.pipe.read(size - len(data))
            if not chunk:
                raise ConnectionError("pipe closed")
            data += chunk
        return data

    def read_frame(self) -> tuple[int, int, bytes]:
        length = struct.unpack("<I", self.read_exact(4))[0]
        data = self.read_exact(length)
        kind, request_id = struct.unpack_from("<BI", data)
        return kind, request_id, data[5:]

    def batch(self, commands: list[list[str]], stop_on_error: bool = False) -> list[tuple[int, str]]:
        body = struct.pack("<BI", 1 if stop_on_error else 0, len(commands))
        for command in commands:
            body += struct.pack("<I", len(command)) + b"".join(encode_string(f) for f in command)
        request_id = self.send(REQUEST, body)
        while True:
            kind, reply_id, data = self.read_frame()
            if kind == EVENT:
                self.events.append(decode_event(data))
                continue
            if kind != RESPONSE or reply_id != request_id:
                raise RuntimeError(f"unexpected frame {kind} for request {reply_id}: {data[:200]!r}")
            return decode_response(data)

    def run(self, *command: str) -> tuple[int, str]:
        return self.batch([list(command)])[0]

    def close(self) -> None:
        self.pipe.close()


def read_string(data: bytes, position: int) -> tuple[str, int]:
    length = struct.unpack_from("<I", data, position)[0]
    position += 4
    return data[position:position + length].decode("utf-8", "replace"), position + length


def decode_response(data: bytes) -> list[tuple[int, str]]:
    count = struct.unpack_from("<I", data)[0]
    position, results = 4, []
    for _ in range(count):
        status = data[position]
        text, position = read_string(data, position + 1)
        results.append((status, text))
    return results


def decode_event(data: bytes) -> tuple[int, str, str, str]:
    dropped = struct.unpack_from("<I", data)[0]
    class_name, position = read_string(data, 4)
    object_path, position = read_string(data, position)
    function_name, position = read_string(data, position)
    return dropped, class_name, object_path, function_name


failures = 0


def check(condition: bool, what: str, detail: object = "") -> None:
    global failures
    print(("ok   " if condition else "FAIL ") + what + (f"  [{str(detail)[:140]}]" if detail != "" and not condition else ""))
    failures += not condition


def main() -> int:
    keep = "--keep" in sys.argv
    bridge = Bridge()
    kind, body = bridge.hello
    check(kind == HELLO_REPLY, "handshake", body)
    version = struct.unpack_from("<I", body)[0]
    build, position = read_string(body, 4)
    flavor, position = read_string(body, position)
    hooked = body[position] == 1
    print(f"     protocol {version}, build {build}, {flavor}, hooked={hooked}")
    check(version == PROTOCOL_VERSION and build == "8335061", "version and build")
    check(hooked, "game hooked", bridge.run("system.status")[1])
    if not hooked:
        return 1

    status, text = bridge.run("system.ping")
    frames_1 = int(text.split("frames=")[1])
    time.sleep(0.5)
    frames_2 = int(bridge.run("system.ping")[1].split("frames=")[1])
    check(status == OK and frames_2 > frames_1, f"frames advance ({frames_1} -> {frames_2})")
    check(bridge.run("system.selftest")[0] == OK, "self-test on the game thread")

    status, text = bridge.run("object.find", "*", "DishonoredPlayerController", "5")
    live = [line.split(" ", 1)[1] for line in text.splitlines() if "Default__" not in line]
    check(status == OK and bool(live), "object.find player controller", text)
    controller = live[-1]

    status, value = bridge.run("property.get", controller, "bGodMode")
    check(status == OK and value in ("True", "False"), f"property.get bool = {value}", value)
    status, written = bridge.run("property.set", controller, "bGodMode", value)
    check(status == OK and written == value, "property.set writes the same value back", written)
    check(bridge.run("property.expect", controller, "bGodMode", value) == (OK, value), "property.expect matches")
    other = "False" if value == "True" else "True"
    results = bridge.batch([["property.expect", controller, "bGodMode", other], ["system.ping"]], stop_on_error=True)
    check([r[0] for r in results] == [FAILED, SKIPPED], "a failed property.expect stops the batch", results)
    check(bridge.run("property.get", controller, "NoSuchProperty")[0] == FAILED, "unknown property fails")
    check(bridge.run("no.such.command")[0] == FAILED, "unknown command fails")
    check(bridge.run("property.get")[0] == FAILED, "missing arguments fail")

    status, text = bridge.run("console.run", "getall DishonoredGameInfo m_CurrentChapterTag")
    check(status == OK and "m_CurrentChapterTag" in text, "console.run", text)
    status, text = bridge.run("function.call", controller, "IsLocalPlayerController")
    check(status == OK and "ReturnValue = True" in text, "function.call return value", text)

    status, text = bridge.run("object.construct", "Engine.SeqAct_Destroy")
    check(status == OK and text.startswith("SeqAct_Destroy "), "object.construct", text)
    node = text.split(" ", 1)[1]
    status, text = bridge.run("array.append", node, "Targets", controller)
    check(status == OK and text.startswith("[1]{"), "array.append", text)
    status, text = bridge.run("array.resize", node, "Targets", "0")
    check(status == OK and text.startswith("[0]{"), "array.resize to zero", text)

    frames_before = int(bridge.run("system.ping")[1].split("frames=")[1])
    results = bridge.batch([["system.ping"], ["property.get", controller, "bGodMode"]] * 100)
    frames_after = int(bridge.run("system.ping")[1].split("frames=")[1])
    check(len(results) == 200 and all(r[0] == OK for r in results), "batch of 200 commands")
    check(frames_after - frames_before <= 4, f"batch ran in about one frame ({frames_after - frames_before})")

    results = bridge.batch([["property.get", controller, "bGodMode"], ["no.such.command"],
                            ["property.get", controller, "bGodMode"]], stop_on_error=True)
    check([r[0] for r in results] == [OK, FAILED, SKIPPED], "stop on error skips the rest", results)

    second = Bridge()
    check(second.hello[0] == HELLO_REPLY, "second client connects while the first is connected")
    answers: list[int] = []
    workers = [threading.Thread(target=lambda c=c: answers.extend(c.run("system.ping")[0] for _ in range(1)))
               for c in (bridge, second)]
    for worker in workers:
        worker.start()
    for worker in workers:
        worker.join(10)
    check(answers == [OK, OK], "both clients answered at once", answers)

    check(bridge.run("events.watch", "GameViewportClient", "PostRender")[0] == OK, "events.watch")
    deadline = time.time() + 3
    while time.time() < deadline and not second.events:
        second.run("system.ping")
        time.sleep(0.1)
    check(bool(second.events) and second.events[0][3] == "PostRender", "event pushed to another client",
          second.events[:1])
    check(bridge.run("events.unwatch")[0] == OK, "events.unwatch")
    second.close()

    wrong = Bridge(version=999)
    check(wrong.hello[0] == ERROR, "wrong protocol version is rejected", wrong.hello)
    wrong.close()

    malformed = Bridge()
    malformed.send(REQUEST, b"\x00\xff\xff\xff\xff")
    check(malformed.read_frame()[0] == ERROR, "malformed request is rejected")
    malformed.close()

    commands = bridge.run("system.commands")[1]
    if flavor == "debug":
        check("debug.peek" in commands, "debug build has debug commands")
        status, text = bridge.run("debug.peek", "00470640", "5")
        check(status == OK and len(text.split()) == 6, "debug.peek returns the address and 5 bytes", text)
    else:
        check("debug." not in commands, "release build has no debug commands")

    check(bridge.run("system.ping")[0] == OK, "bridge still healthy")
    if not keep:
        check(bridge.run("system.unload") == (OK, "unloading"), "system.unload")
    bridge.close()

    print("\nFAILED: %d" % failures if failures else "\nALL PASSED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
