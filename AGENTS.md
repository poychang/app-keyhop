# KeyHop contributor instructions

## Source of truth and implementation gates

- Read [the product specification](app-keyhop.md) and [the execution plan](app-keyhop.plan.md) before changing product behavior.
- Follow the plan in order. First build a minimal BLE keyboard/mouse probe and publish that same program as a .NET 10 Native AOT single executable.
- Do not implement the full input capture, edge switching, tray application, or Fluent 2 UI until a physical iPad receives text, pointer movement, and clicks from the built-in Bluetooth adapter using the published executable.
- Compilation, simulated tests, successful pairing, and another receiver's results do not satisfy the iPad gate. Record untested items explicitly.
- If iPad compatibility or Native AOT fails, stop subsequent stages and request a product decision. Do not silently change hardware requirements, receiver, runtime, or deployment format.

## Product boundaries

- Windows sender, one intended paired HOGP receiver, built-in Bluetooth only. No external adapter workaround, driver replacement, independent Bluetooth stack, network transport, cloud service, or receiver-side app.
- Target .NET 10 and Native AOT. Later UI must follow Fluent 2, support keyboard access and light/dark themes, and remain in the system tray.
- iPad is mandatory for v1; all other receivers are unverified candidates until measured.
- Single monitor only for v1. Exclude clipboard/file transfer, reverse control, touch gestures, automatic startup, and automatic updates.

## Safety and privacy invariants

- Local input must remain usable before the authorized receiver's keyboard and mouse notification channels are ready.
- Authorization, pairing, connection, subscription, and current input destination are separate states. Never broadcast input to arbitrary subscribers.
- On disconnect, stop, suspension, lock, or error, immediately restore local input; never wait on Bluetooth to release local capture.
- On an ordinary return, attempt all-keys/all-buttons-up reports. Connection loss can prevent delivery; report that honestly.
- A force-return shortcut must work independently of remote pointer estimation. Do not promise interception of secure desktop or system-reserved operations.
- Never record actual keystrokes, mouse activity, credentials, Bluetooth addresses, or persistent device identifiers in diagnostics or source control. `remember` stores only a per-user salted receiver fingerprint. A match can disambiguate selection but must never grant authorization or bypass live pairing and channel checks.
- `serve` and diagnostics must not capture physical input. Only `bridge --confirm-built-in --enable-input` may install hooks; require live authorization/readiness and an explicit switch before routing input.
- Keep hook callbacks synchronous and bounded, with no Bluetooth waits or console output. Release local routing before cancelling/awaiting transport work; preserve input order and stop on backpressure instead of losing key-up/button-up events.
- Touchpad gestures over DirectManipulation apps bypass `WH_MOUSE_LL`. While remote, keep the non-activating, hit-testable, alpha-1 topmost capture surface under the parked cursor so they arrive as hookable wheel input. Never make it click-through (`WS_EX_TRANSPARENT` or alpha 0) or activatable, and hide it whenever input returns to Windows.
- Pin each input relay to one receiver session. Drain/cancel and attempt neutral reports to that original session before allowing another relay; never redirect queued input to a newly authorized device.
- Do not enable radios, pair/unpair devices, or advertise Bluetooth automatically during builds/tests. Hardware tests are opt-in and require a built-in adapter and a physical iPad.
- BLE connection parameters and PHY are read-only diagnostics (`GetConnectionParameters`/`GetConnectionPhy`). Do not request parameter changes on the receiver or the user's other Bluetooth devices without an explicit product decision; all links share the built-in radio.

## Engineering practices

- Keep platform-independent HID encoding and state rules separate from Windows Bluetooth integration. Use Windows' native GATT server APIs; do not publish restricted services such as DIS.
- Keep HID report payload layouts stable because a bonded receiver may keep a cached report map until re-pairing. Add inputs only by repurposing declared padding bits; changing report lengths or field order requires a product decision and re-pairing guidance.
- Only the HID `GattServiceProvider` requests a connectable advertisement (`IsConnectable = true`). Publish auxiliary services such as Battery with `IsConnectable = false` and `IsDiscoverable = true`. Report Battery publication separately; recheck current HID advertising after asynchronous startup waits before allowing pairing guidance.
- Prefer small, typed implementations and source-generated serialization/interoperability compatible with trimming and AOT. Treat compiler, trimming, and AOT warnings as defects, not warnings to suppress.
- Surface capability, policy, authorization, transport, and configuration failures clearly. No swallowed exceptions or success-shaped fallback states.
- Write user-facing console messages in Traditional Chinese (zh-TW) with UTF-8 output. Keep command tokens, protocol identifiers, and raw diagnostic codes unchanged.
- Test report bytes, authorization/readiness transitions, and failure recovery without touching Bluetooth. Add hardware checks for claims that cannot be established in software.
- Use only original implementation or appropriately licensed dependencies. Reference projects are evidence and inspiration, not code to copy without license review.
- Document reproducible build, test, publish, and opt-in hardware-validation commands as they become available. Distinguish locally measured results from upstream claims.
- Keep changes focused. Preserve the specification's original intent; update product documents only for changed commitments, gates, or measured compatibility constraints.
- Never claim a supported iPad/iPadOS/hardware combination without recorded physical test evidence, including pointer settings and recovery results.

## Version control

- Commit coherent, verified milestones: contributor guidance, minimal protocol/probe implementation, and validation/documentation.
- Stage explicit paths; keep build artifacts, private device data, and local test evidence containing identifiers out of Git.
- Include a concise explanation of verification and any unpassed hardware gates in handoff notes.

## Repository layout and validation

- `src/KeyHop.Core`: platform-independent HID reports, receiver-readiness rules, and settings/setup models.
- `src/KeyHop.Platform`: Windows GATT, input bridge, tray icon and the public `KeyHopService` facade shared by the console probe and the app. It must not write user-facing text that names console commands.
- `src/KeyHop.Probe`: opt-in console front end (single AOT executable) kept for diagnostics and hardware validation.
- `src/KeyHop.App`: WinUI 3 (Windows App SDK, unpackaged, self-contained, Native AOT) tray application. Its CsWinRT AOT optimizer must stay enabled (`CsWinRTAotWarningLevel` 2): classes that cross the WinRT boundary (view models, collections bound to `ItemsSource`) must be `partial`, otherwise XAML bindings fail at runtime with 0x80070057 although the build passes. Use `src/KeyHop.App` only through `KeyHopService`; it must not start Bluetooth before the user presses Start.
- `tests/KeyHop.Core.Tests`: deterministic, hardware-free xUnit tests.
- Build: `dotnet build .\KeyHop.slnx -c Release`. The App alone needs `-p:Platform=x64`.
- Test: `dotnet test .\tests\KeyHop.Core.Tests\KeyHop.Core.Tests.csproj -c Release`.
- Publish probe: `dotnet publish .\src\KeyHop.Probe\KeyHop.Probe.csproj -c Release -r win-x64 -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\win-x64`.
- Publish app (a folder, not a single executable, because WinUI 3 ships native DLLs and resources): `dotnet publish .\src\KeyHop.App\KeyHop.App.csproj -c Release -r win-x64 -p:Platform=x64 -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\app-win-x64`.
- Follow [README](README.md) for native checks and physical iPad acceptance. Never run `serve --confirm-built-in` or `bridge --confirm-built-in --enable-input` as unattended validation. `verify-input` must remain free of hooks, hotkey registration, visible windows and cursor movement.
- Keep the explicitly patched AOT compiler/runtime aligned when updating dependencies; do not disable NuGet auditing to accommodate an older SDK's vulnerable bundled compiler.
