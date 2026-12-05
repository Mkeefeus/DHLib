# Bridge protocol (version 1)

Transport: the named pipe `\\.\pipe\DishonoredBridge`, local machine only. All integers are little-endian.

## Frames

Every message is one frame:

| Field | Type | Meaning |
|---|---|---|
| `length` | u32 | Bytes after this field (maximum 16 MiB) |
| `type` | u8 | Frame type, below |
| `requestId` | u32 | Chosen by the client and echoed in the reply. 0 for events |
| `body` | bytes | Depends on the type |

A `string` is a u32 byte count followed by UTF-8 bytes, with no terminator.

| Type | Name | Direction | Body |
|---|---|---|---|
| 1 | Hello | client → bridge | `protocolVersion: u32` |
| 2 | HelloReply | bridge → client | `protocolVersion: u32`, `gameBuild: string`, `flavor: string` (`release` or `debug`), `hookActive: u8` |
| 3 | Request | client → bridge | see below |
| 4 | Response | bridge → client | see below |
| 5 | Event | bridge → client | `droppedBefore: u32`, `className: string`, `objectPath: string`, `functionName: string`, `detail: string` |
| 6 | Error | bridge → client | `message: string`. The bridge closes the connection after sending it |

The first frame from a client must be Hello. A version mismatch gets an Error frame.

## Requests and responses

```text
Request:  flags: u8, commandCount: u32, commands...
Command:  fieldCount: u32, name: string, arg: string...
Response: resultCount: u32, results...
Result:   status: u8, output: string
```

`flags` bit 0 is **stop on error**: after a failure, the remaining commands are not run and report `Skipped`.

| Status | Name | Meaning |
|---|---|---|
| 0 | Ok | The command succeeded |
| 1 | Failed | The command failed. `output` holds the reason |
| 2 | Skipped | Not run, because an earlier command in the batch failed |
| 3 | TimedOut | The game thread did not finish in 15 seconds. The batch **may have partly run** |

All commands in one request run in the same frame, in order, so a batch is a single step from the game's point of view.

## Events

Script events from `events.watch` carry the script function's name and an empty `detail`. The bridge also raises
events of its own for hooked pickup classes, with `detail` set to `tweakPath|(X=..,Y=..,Z=..)`:

| `functionName` | Meaning |
|---|---|
| `PickupUsed` | The pickup's give function ran, whatever it gave. `detail` ends with `\|given=1` or `\|given=0`. Reading a note that stays in the world raises this with `given=0` on every read, first or repeat, and opens the note screen. Reading from the journal does not touch the pickup, so it does not raise this |
| `PickupCollected` | The player took the pickup and the game granted it. Follows a `PickupUsed` with `given=1` |
| `PickupRedirected` | The player took a marked pickup, which showed a display item and granted nothing |

## Commands

Arguments in `[brackets]` are optional. `system.commands` lists what the connected build supports.

| Command | Arguments | Result |
|---|---|---|
| `system.ping` | | Build, hook state and frame count |
| `system.status` | | Startup self-test report |
| `system.selftest` | | Runs the layout self-test again |
| `system.commands` | | Every command with its usage |
| `system.executable` | | The full path of the game's exe |
| `system.unload` | | Removes all hooks and unloads the bridge. Also works when the bridge is not hooked |
| `console.run` | `command` | Runs a console command and returns its output |
| `object.find` | `nameOrStar [class] [limit]` | `Class Path` lines |
| `object.properties` | `object` | All properties with values |
| `object.construct` | `class [outer] [name] [template] [pin]` | New object. Use `-` to skip an optional argument. `pin` keeps it from being garbage collected |
| `object.pin` | `object` | Keeps an object from being garbage collected |
| `property.get` | `object property` | Value. The property may be `a[3].b` |
| `property.set` | `object property value` | New value |
| `property.expect` | `object property value` | Value. Fails unless it matches the text `property.get` returns. In a stop-on-error batch, the commands after it then do not run. Arrays only compare their size and first 200 elements |
| `function.call` | `object function [args...]` | Out and return values |
| `array.resize` | `object property size` | New array |
| `array.append` | `object property value` | New array |
| `action.run` | `target handler class [field=value...]` | Creates an action, fills it and passes it to the handler in one step. `name[]=n` resizes an array field |
| `marker.get` | `player name` | The ID of a marker in the player's story flags, as 32 hex digits, or `none`. `name` is `Package.Set`. All three marker commands fail if the name has more than one entry |
| `marker.expect` | `player name id` | The ID. Fails with `changed: ` and the current ID if it is different. With the ID `none`, it also checks that `marker.set` can add the marker, which adds its name to the engine's name table |
| `marker.set` | `player name id` | Changes the ID, and adds the marker if it is missing. The bridge does not check whether the game uses the name |
| `sound.load` | `bank event` | Makes a sound event playable. Creates the event and its bank if they are missing, loads the bank from its `.pck` file unless it is already loaded, and pins both until the game quits. Both paths are `Package.Name`. Returns what was created and loaded |
| `package.load` | `fileName` | Loads `DishonoredGame\CookedPCConsole\<fileName>.upk` with the engine's `LoadPackage`, as the game does for its seek-free packages. Fails if there is no such file, so no empty package is left behind. Returns the package's path. Objects that nothing references are freed at the next garbage collection, so use them in the same batch |
| `texture.create` | `package.name width height hexPixels` | Creates a texture and pins it until the game quits. The pixels are hex text, 4 bytes each (blue, green, red, alpha) from the top row. Returns `created`, or `found` if the texture exists, which is left as it is |
| `events.watch` | `class [function] [block]` | Pushes matching script events to all clients. With `block`, the game skips the call and the event's detail is `blocked` |
| `events.unwatch` | `[class]` | Stops one watch, or all of them |
| `overlay.set` | `element...` | Replaces what the bridge draws each frame. `rect\|x\|y\|w\|h\|RRGGBBAA` `text\|x\|y\|scale\|RRGGBBAA\|font\|text` or `image\|x\|y\|w\|h\|RRGGBBAA\|texture\|u\|v\|uWidth\|vHeight` (texture coordinates are fractions). Positions are fractions of the screen; text scale 1 is the font's size at 1080p; font is an object path or `-` |
| `overlay.clear` | | Removes everything from the overlay |
| `overlay.hold` | `milliseconds [release-controls]` | The overlay disappears unless this is called again in time. `release-controls` also gives back one level of ignored move and look input. 0 turns it off |
| `input.capture` | `none`, `all` or hex key codes | Keeps these keys from the game for 3 s (renew to keep them). `all` includes mouse buttons and the wheel. Raises `Input` events `KeyPressed` and `KeyReleased`, detail `code\|repeat` |
| `input.send` | `hexKey down\|up` | Sends a key to the game past the capture |
| `overlay.status` | | Element count, frames drawn, screen size, last error |
| `pickup.hook` | `class...` | Enables the pickup redirect for those classes |
| `pickup.mark` | `actor giveAction [removeAction]` | That actor's next pickup shows the display item instead of granting |
| `pickup.log` | | Returns and clears the redirect log |
| `pickup.unhook` | | Removes the redirect |

The debug build adds `debug.*` raw memory commands. These are not part of the stable protocol.
