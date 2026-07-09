# CLAUDE.md — implementation notes for the OpenBikeControl Gamepad Bridge

This file is guidance for anyone (human or AI) implementing or extending this
project. The product specification lives in [`readme.md`](readme.md); the
protocol lives in [`Resources/`](Resources/). This file exists to capture the
non-obvious build pitfalls that bit us the first time, so a fresh build from the
same spec compiles cleanly on the first try.

## Build & test

```powershell
dotnet build MyFreeBikeControlApp.sln -c Release
dotnet test  MyFreeBikeControlApp.sln -c Release
dotnet run --project src/MyFreeBikeControlApp -c Release
```

Requires the **.NET 10 SDK** on **Windows** (the app is `net10.0-windows`, WPF +
WinForms, so it cannot build or run on Linux/macOS — not even the test project,
because it references the app).

---

## Build pitfalls to avoid (read before writing code)

Every first-build error we hit traces back to one fact:

> **This project sets both `UseWPF` and `UseWindowsForms`. The Windows Desktop
> SDK then generates a global-usings set that includes `System.Drawing` and
> `System.Windows.Forms` but does NOT include `System.IO`.**

You can confirm the generated set at
`obj/Debug/net10.0-windows/MyFreeBikeControlApp.GlobalUsings.g.cs`. It contains:
`System`, `System.Collections.Generic`, `System.Drawing`, `System.Linq`,
`System.Threading`, `System.Threading.Tasks`, `System.Windows.Forms` — and
nothing from `System.Windows.*` (WPF). Two consequences follow.

### 1. `System.IO` is not implicit — import it explicitly

Any file using `Stream`, `MemoryStream`, `File`, `Directory`, `Path`,
`StreamReader`, etc. must start with `using System.IO;`. Missing it produces
`CS0246: The type or namespace name 'Stream' could not be found`. Affected files
here: `Obc/ObcMessage.cs`, `Obc/DnsWireFormat.cs`, `Config/ConfigService.cs`,
`Config/GamepadLayoutRegion.cs`, `App.xaml.cs`, and any test that touches
streams or paths.

### 2. WPF vs WinForms/Drawing simple-name collisions — alias them

Because `System.Drawing` and `System.Windows.Forms` are always in scope, common
WPF type names become ambiguous (`CS0104`). Add a `using X = <fully.qualified>;`
alias at the top of each WPF-side file for the names it uses. The ones this
project needed:

| Simple name | Collides between | Alias to (in WPF/app code) |
| :--- | :--- | :--- |
| `Application` | `System.Windows.Forms` vs `System.Windows` | `System.Windows.Application` |
| `MessageBox` | `System.Windows.Forms` vs `System.Windows` | `System.Windows.MessageBox` |
| `Timer` | `System.Windows.Forms` vs `System.Threading` | `System.Threading.Timer` |
| `Brush`, `Brushes`, `Color`, `Colors` | `System.Drawing` vs `System.Windows.Media` | the `System.Windows.Media` ones |
| `ContextMenu`, `MenuItem` | `System.Windows.Forms` vs `System.Windows.Controls` | the `System.Windows.Controls` ones |
| `Cursors` | `System.Windows.Forms` vs `System.Windows.Input` | `System.Windows.Input.Cursors` |

Where this shows up: `App.xaml.cs` (Application, MessageBox),
`Tray/TrayIconManager.cs` and `ViewModels/ConfigViewModel.cs` (Application),
`Obc/ObcTcpServer.cs` (Timer), `Views/ConfigWindow.xaml.cs` (Brush/Brushes/
Color/Colors/ContextMenu/MenuItem/Cursors).

Watch out for other members of the same collision families if you add code:
`Point`, `Size`, `Rectangle`, `Image`, `Pen`, `Font`, `Padding`, `Control`,
`Label`, `Panel`, `Button`, `TextBox`, `Screen`, `SystemColors` are all
ambiguous in this project and will need the same treatment. The tray manager
deliberately keeps its WinForms usage behind `Forms.`/`Drawing.` aliases
(`using Forms = System.Windows.Forms; using Drawing = System.Drawing;`) so it can
reach WinForms types explicitly while `Application`/etc. resolve to WPF.

### 3. `[LibraryImport]` requires `AllowUnsafeBlocks`

`Native/XInput.cs` uses the source-generated `[LibraryImport]` P/Invoke. The
generator emits `unsafe` marshalling code, so the project must set
`<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` or you get `CS0227`. The `.csproj`
already does this; keep it.

### 4. Don't capture a `stackalloc` `Span<T>` in a lambda

The overlay hot path uses `Span<byte> onscreen = stackalloc byte[...]`. A `Span`
is a `ref struct` and cannot be captured by a lambda/LINQ expression — doing so
is `CS8175`. Use an explicit `for`/`foreach` loop instead of e.g. `.Any(z => span[z] > 0)`.
(See the stick-highlight loop in `Views/ConfigWindow.xaml.cs`.)

### 5. Cast `ushort` protocol constants in `byte[]` initializers

`DnsRecordType.*` and similar are `ushort`. Putting them straight into a
`new byte[] { ... }` is `CS0266`; write `(byte)DnsRecordType.PTR`. This mostly
affects the tests that hand-craft DNS packets.

---

### 6. HID input needs a Windows 10 SDK TFM (WinRT), and both projects must match

Generic DirectInput/HID pads (the "6 axis 18 button gamepad with hat switch"
kind) are invisible to XInput. They're handled by `Input/HidGamepadPoller.cs`
via `Windows.Gaming.Input.RawGameController`, which is **in-box** (no NuGet — the
zero-dependency rule holds) but only projected when the TFM is pinned to a
Windows 10 SDK version. The app targets `net10.0-windows10.0.19041.0` (and sets
`SupportedOSPlatformVersion`) for exactly this reason. **The test project
references the app, so it must use the same TFM** — a bare `net10.0-windows`
test project against a `net10.0-windows10.0.19041.0` app fails to reference.

`InputManager` runs both the XInput and HID pollers and picks whichever has a
controller (XInput preferred in Auto; also XInputOnly / HidOnly overrides,
US-214). HID pads get a per-device VID/PID id (`hid-{vid}{pid}`).

### 7. Getting generic HID pads to actually work (hard-won lessons)

Every one of these bit us on a real Stadia-in-generic-mode pad; keep them:

- **Enumeration needs an event subscription.** `RawGameController.RawGameControllers`
  does not reliably populate until you subscribe to
  `RawGameControllerAdded`/`Removed` (the handlers can be no-ops). Subscribe in
  the poller's `Start()`.
- **Do NOT filter by `Gamepad.FromGameController(c) != null`.** It looks like a
  clean "is this XInput?" test, but some generic pads are mis-classified as WGI
  gamepads and then get skipped by the HID source *and* are invisible to XInput
  (XInput slot 0 stays empty) — the pad vanishes entirely. Read every
  `RawGameController` and let `InputManager`'s XInput-preference avoid double-use.
- **Pick the right device when several are attached.** The poller targets a
  preferred device id (US-213), not "the first controller" — otherwise a flight
  joystick sharing the bus wins the coin toss. Persisted as `HidPreferredDeviceId`.
- **Axis centers: default 0.5, never sample a cold device.** WGI reports `0.0`
  for a pad's axes until a stick is first touched. Sampling rest at connect (even
  after a delay) captures `0.0`, so `(0.5 − 0.0)*2 = 1.0` pins the stick to one
  corner and you can only reach one quadrant. Default the center to `0.5` (the HID
  norm for a signed stick) and *learn* a real center during calibration
  (`HidDeviceLayout.AxisCenters`), measuring calibration movement from a baseline
  captured when the gesture starts.
- **Remap is raw-level for HID.** `HidDeviceLayout` maps raw button index →
  on-screen identity and raw axis → stick component; the config UI's remap flow
  branches on `ActiveIsHid` to edit it (vs `RemapProfile` for XInput). This is why
  an 18-button pad's extra buttons are reachable at all.
- **When stuck, use the built-in diagnostics** (US-215) — the live panel /
  `diagnostics.txt` shows exactly what WGI reports, which is far faster than
  reasoning about it blind.

## Project shape (for orientation)

`readme.md` has the authoritative file tree. In short: `Native/` (XInput
P/Invoke), `Input/` (XInput + HID pollers behind `IGamepadPoller`, selected by
`InputManager`), `Obc/` (protocol, DNS wire format, mDNS, TCP),
`Config/` (persistence, XInput `RemapProfile` + raw `HidDeviceLayout`),
`Core/BridgeEngine.cs` (orchestration),
`Tray/` (NotifyIcon), `ViewModels/` + `Views/` (WPF config UI), `Assets/`
(artwork, hit-region JSON, tray icons). Tests are under `tests/`. Zero external
NuGet dependencies in the app itself (tests use xUnit).

## Conventions worth keeping

- **Zero third-party runtime NuGet packages** in the app project — everything is
  in the .NET SDK, or (for `Windows.Gaming.Input`) in the Windows SDK targeting
  pack that the Windows 10 TFM references automatically: hand-rolled mDNS/DNS,
  raw `TcpListener`, direct P/Invoke for XInput, in-box WinRT for HID. Do not add
  wrapper packages like SharpDX (`XInput`/`DirectInput`) or Makaretu.Dns.
- **DPI awareness is declared in the `.csproj`** via
  `<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>`, **not** in
  `app.manifest` — a `dpiAware` manifest entry conflicts with the WinForms
  high-DPI bootstrap and trips warning `WFO0003`.
- **Wire-format changes must match `Resources/`.** The `ObcMessage` builders are
  covered by tests that assert against the exact byte examples in `MDNS.md` /
  `BLE.md`; update those tests alongside any protocol change.
