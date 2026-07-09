# OpenBikeControl (OBC) Gamepad Bridge

A lightweight, low-overhead Windows system tray application built with **.NET 10** and **C#** that bridges standard XInput game controllers to the **OpenBikeControl (OBC)** protocol. This allows indoor cyclists to control steering, virtual shifting, and workout execution in **MyWhoosh** directly from their handlebars using a wireless game controller.

---

## Technical Architecture & Design

To ensure zero impact on MyWhoosh frame rates and physics processing, this bridge operates under a strictly non-blocking, asynchronous event architecture:

```
[ Gamepad — XInput OR generic HID ]
        │ (≥90Hz Polling Thread, source auto-selected)
        ▼
[ Core Mapping Engine ] ──(Config Loop)──► [ Interactive WPF Config UI ]
        │
        │ Binary OBC messages, per-client TCP socket
        ▼
[ Local Network (mDNS/UDP discovery, 224.0.0.251:5353) ] ◄──(Discovery)──► [ MyWhoosh Client ]
```

> **Note on the wire format:** an earlier draft of this document described "OBC JSON over UDP
> broadcast." The actual OpenBikeControl spec in [`Resources/PROTOCOL.md`](Resources/PROTOCOL.md),
> [`Resources/MDNS.md`](Resources/MDNS.md) and [`Resources/BLE.md`](Resources/BLE.md) defines a
> compact **binary** message format sent over a **per-client TCP connection**; mDNS/UDP multicast
> is used only for *discovery* (advertising `_openbikecontrol._tcp.local.`), not for the control
> messages themselves. This implementation follows the real spec: mDNS for discovery, TCP for the
> binary button-state/status/haptic/app-info messages. BLE is **not** implemented (see
> [Scope](#scope--whats-implemented) below).

### Key Pillars
1. **Low Footprint:** Polls XInput directly via P/Invoke (`XInputGetState`, no third-party wrapper) on a dedicated background thread at ≥90Hz with negligible CPU, and ships the gamepad artwork downsampled to keep RAM well under the `< 40MB` target.
2. **Broad Controller Support (XInput + generic HID):** Xbox-compatible pads are read through XInput; generic DirectInput/HID pads that XInput can't see (e.g. a "6 axis 18 button gamepad with hat switch") are read through the in-box `Windows.Gaming.Input.RawGameController` API. Both sit behind one `IGamepadPoller` abstraction, and an `InputManager` auto-selects whichever source has a controller connected (XInput preferred). Because a generic pad reports its controls in an arbitrary raw order, its default mapping is a best-effort guess corrected by the per-device remap layer (US-205..211).
3. **mDNS Network Discovery:** Automatically announces itself on the local network using multicast DNS (`_openbikecontrol._tcp.local.`), enabling MyWhoosh to natively discover the gamepad bridge instantly without manual IP entry.
4. **Interactive Control Layout Mapping:** Displays an on-screen graphical representation of the gamepad controller (`Assets/GamepadLayout.png`). Pressing any button or moving a stick highlights the element in real-time (including a live analog crosshair for each stick) and opens a dropdown to bind it to a standard OBC action.

---

## Supported OpenBikeControl Actions

The default layout maps physical controller states to standard OpenBikeControl actions as follows (all bindings are user-configurable in the Config window):

| Action Category | OBC Protocol Byte | Typical Gamepad Map | Description |
| :--- | :--- | :--- | :--- |
| **Virtual Shifting** | `0x01` Shift Up | `R1` / `RB` | Shifts to a harder virtual gear ratio |
| | `0x02` Shift Down | `L1` / `LB` | Shifts to an easier virtual gear ratio |
| | `0x80` Front Shift Toggle *(custom)* | `Y` Button | Toggles between virtual chainrings (2x setup) — see note below |
| **Steering** | `0x18` Steer Left | Left Analog / D-Pad Left | Positions rider left inside the draft or lane |
| | `0x19` Steer Right | Left Analog / D-Pad Right | Positions rider right inside the draft or lane |
| **Workout Control**| `0x30` Increase Difficulty | `R2` / `RT` Trigger (analog) | Increases ERG target intensity |
| | `0x31` Decrease Difficulty | `L2` / `LT` Trigger (analog) | Decreases ERG target intensity |
| | `0x33`/`0x34` Pause/Resume *(auto-toggle)* | Start (diamond top) | Toggles playback state of a structured workout |
| **Navigation** | `0x14` Select/Confirm | `A` Button | Confirms on-screen prompts or dialogs |
| | `0x15` Back/Cancel | `B` Button | Closes current in-game overlay menu |

> **On `FrontShiftToggle` and `PauseResumeToggle`:** the base OBC spec has no dedicated "toggle
> chainring" action, and models Pause/Resume as two separate actions rather than one toggle.
> `FrontShiftToggle` (`0x80`) is a bridge-defined action in the protocol's reserved
> "app-specific custom" range (`0x80-0x9F`) — MyWhoosh (or any app) only reacts to it if it
> specifically implements this extension; everything else safely ignores it per the protocol's
> own compatibility guidance. `PauseResumeToggle` is **not** sent on the wire at all: the bridge
> tracks its own last-sent state internally and translates each press into a real `Pause` (`0x33`)
> or `Resume` (`0x34`) message, so MyWhoosh only ever sees standard bytes.

The full standard action set (navigation, social/emotes, training controls, view controls,
power-ups) from `PROTOCOL.md` is available in the Config window's mapping dropdown for every
button, trigger, D-pad direction, and stick-axis zone.

---

## Tech Stack & Dependencies

* **Runtime:** .NET 10 (CoreCLR), Windows only. The target framework is `net10.0-windows10.0.19041.0` (Windows 10 2004+) — pinned to a Windows 10 SDK version so the in-box `Windows.Gaming.Input` WinRT projection is available for generic-HID controller support without any NuGet package
* **UI Framework:** WPF, for precise, high-DPI-aware overlay rendering over the gamepad graphic (`PerMonitorV2` DPI awareness via the `ApplicationHighDpiMode` project property — not `app.manifest`, which would conflict with WinForms' own high-DPI bootstrap needed for the tray icon and trip CSC warning WFO0003)
* **Input Layer:** Two sources behind a shared `IGamepadPoller` abstraction, auto-selected by `InputManager`: direct P/Invoke over `xinput1_4.dll` (`Native/XInput.cs`) for Xbox-compatible pads, and `Windows.Gaming.Input.RawGameController` (`Input/HidGamepadPoller.cs`) for generic DirectInput/HID pads. No `SharpDX.XInput`, `SharpDX.DirectInput`, or other third-party wrapper — both APIs ship in the platform
* **Network / Discovery Layer:** Hand-rolled socket-based mDNS responder (`Obc/MdnsResponder.cs`, `Obc/DnsWireFormat.cs`) and a raw `TcpListener`-based OBC server (`Obc/ObcTcpServer.cs`) — no `Makaretu.Dns` or other third-party mDNS/Zeroconf package
* **Configuration Persistence:** `System.Text.Json` for a human-readable, fast-loading `config.json`
* **System tray:** `System.Windows.Forms.NotifyIcon` hosted from the WPF app (`UseWindowsForms` alongside `UseWPF`)

**This project has zero external NuGet package dependencies** — everything above ships in the .NET SDK (or, for `Windows.Gaming.Input`, in the Windows SDK targeting pack referenced automatically by the Windows 10 TFM), which keeps the build reproducible offline and avoids pulling in unmaintained wrapper packages.

---

## Project Structure

```
MyFreeBikeControlApp.sln
src/MyFreeBikeControlApp/
├── App.xaml(.cs)              Entry point; starts hidden, lives in the tray (US-301); global crash handling + crash.log (US-304)
├── app.manifest                OS-compatibility/execution-level declarations (DPI awareness lives in the .csproj, not here)
├── Native/XInput.cs             P/Invoke wrapper over XInputGetState
├── Input/                       Gamepad polling (XInput + generic HID)
│   ├── GamepadButton.cs           Every bindable physical input (buttons, triggers, stick zones); PhysicalControl grouping
│   ├── GamepadState.cs            Snapshot + raw StickPosition for live crosshair rendering
│   ├── IGamepadPoller.cs          Shared input-source surface (events, CurrentState, DeviceId, Start/Stop)
│   ├── GamepadPoller.cs           XInput source: ≥90Hz background polling thread, deadzones, reconnect handling
│   ├── HidGamepadPoller.cs        Generic-HID source via Windows.Gaming.Input.RawGameController; raw layout, device picker, calibration exposure
│   ├── HidControllerInfo.cs       Diagnostic descriptor for an enumerated HID controller (name, VID/PID, counts)
│   └── InputManager.cs            Runs both sources; Auto/XInputOnly/HidOnly selection (XInput preferred in Auto)
├── Obc/                          OpenBikeControl protocol layer
│   ├── ObcAction.cs                Standard action byte IDs + display names
│   ├── ObcMessage.cs               Binary message builder/parser (button state/status/haptic/app-info)
│   ├── ObcTcpServer.cs             Multi-client TCP server, heartbeat, non-blocking broadcast
│   ├── MdnsResponder.cs            Native mDNS responder (_openbikecontrol._tcp.local.)
│   ├── DnsWireFormat.cs            Minimal DNS message reader/writer used by MdnsResponder
│   └── NetworkUtils.cs             Local IPv4 lookup for the mDNS A record
├── Config/                       Persistence + layout data
│   ├── AppConfig.cs                Persisted settings, default mappings, input-source + HID-device prefs
│   ├── ConfigService.cs            Load/save config.json, corrupted-file fallback (US-204)
│   ├── RemapProfile.cs             Per-device identity-level remap for XInput (US-205-211)
│   ├── HidDeviceLayout.cs          Per-device RAW HID layout: raw button/axis → identity, invert, learned centers (US-208/212)
│   └── GamepadLayoutRegion.cs      Loads embedded Assets/GamepadLayout.json hit-region map
├── Core/BridgeEngine.cs          Orchestrates poller → remap → mapping → TCP/mDNS; source/device selection; diagnostics; US-304 failure handling
├── Tray/TrayIconManager.cs       NotifyIcon, context menu, dynamic gray/green icon (US-301-303)
├── ViewModels/                   MVVM backing for the Config window (mapping rows, remap wizard, source/device pickers, live diagnostics)
├── Views/ConfigWindow.xaml(.cs)  Graphical mapping UI (US-201-203); labels, "Last input", remap context menus, diagnostics panel
└── Assets/
    ├── GamepadLayout.png           Gamepad reference artwork
    ├── GamepadLayout.json          Normalized hit-region coordinates over the artwork
    ├── tray-idle.ico                Gray tray icon (stopped)
    └── tray-active.ico              Green tray icon (broadcasting)
```

---

## Building & Running

### Option A: Download a prebuilt release

Each tagged release publishes two Windows x64 builds (`.github/workflows/release.yml`) — pick one:

| Variant | Download size | Requirements |
| :--- | :--- | :--- |
| **`-selfcontained.zip`** | Larger | None — bundles its own .NET 10 runtime, runs on a clean Windows machine |
| **`-framework-dependent.zip`** | Smaller | Requires the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) already installed |

Unzip either one and run `MyFreeBikeControlApp.exe` — no installer.

### Option B: Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
# Restore & build (no external NuGet packages to fetch)
dotnet build MyFreeBikeControlApp.sln -c Release

# Run
dotnet run --project src/MyFreeBikeControlApp -c Release
```

The app launches with **no visible window** — look for its icon in the system tray. Double-click
the tray icon (or right-click → **Configure**) to open the mapping window. Settings are stored at
`%AppData%/MyFreeBikeControlApp/config.json`.

Recoverable failures (a port already in use, an unwritable config file, etc.) are reported as a
status message in the Config window rather than crashing the app. Anything unexpected is logged to
`%AppData%/MyFreeBikeControlApp/crash.log` and shown in a dialog instead of silently exiting.

---

## Scope: What's Implemented

* ✅ EPIC-01 — XInput **and generic-HID** polling (auto-selected), OBC binary protocol (button state / device status / haptic / app-info), mDNS discovery + TCP transport
* ✅ **Generic HID / DirectInput controllers** — pads that XInput cannot see are read via `Windows.Gaming.Input.RawGameController` (`Input/HidGamepadPoller.cs`). Buttons, axes, and the POV hat (mapped to the D-pad) are projected onto the bindable input set through a per-device **raw HID layout** (`Config/HidDeviceLayout.cs`) keyed by VID/PID: raw button index → on-screen identity, raw axis index → stick component with inversion and a rest center. Defaults are best-effort (left stick on axes 0/1, standard button order, right stick left uncalibrated); the right-click remap/calibration flow (US-207/208/212) is how the user corrects any pad. The HID source deliberately does **not** filter out WGI-"gamepad"-classified pads (some generic pads, e.g. a Stadia pad in generic mode, are mis-classified and would otherwise be invisible to both sources) — `InputManager` instead prefers the XInput source only when it is actually connected.
* ✅ **Input-source & HID-device selection + diagnostics (US-212..214)** — a manual Auto / XInputOnly / HidOnly source override; a device picker for choosing between several connected HID controllers; and a live diagnostics panel (with save-to-file) showing what the input layer sees.
* ✅ EPIC-02 — Graphical mapping UI: live highlight overlay, live analog stick crosshairs, click-to-map dropdowns for every button/trigger/D-pad direction/stick-axis zone, JSON persistence with corrupted-file fallback
* ✅ EPIC-03 — Hidden-at-launch tray app, Configure/Start-Stop Broadcast/Exit menu, gray/green dynamic icon
* ⛔ **BLE transport** — the spec defines an equivalent BLE GATT transport (`Resources/BLE.md`) as a fallback to mDNS/TCP. This bridge only implements mDNS/TCP ("Direct Connect"), since that's what a PC-based bridge running alongside MyWhoosh on the same network needs; acting as a BLE peripheral from a Windows desktop app is a materially different (and much more involved) integration that hasn't been built here. The mDNS TXT record's `service-uuids` field is left empty accordingly.
* ⛔ **Haptic feedback hardware** — the bridge parses incoming haptic commands (`0x03`) from MyWhoosh but, as a software-only "controller," has no physical actuator to drive; it accepts and ignores them per the protocol's guidance for devices without haptic hardware.
* ⛔ **Multiple simultaneous controllers** — one active controller at a time. The XInput source polls user slot 0 only (`Native/XInput.cs` keeps an unused `MaxControllers = 4` constant reflecting this as anticipated future work). When several HID controllers are connected the user picks which one to use (US-213), and `InputManager` fails over between the XInput and HID sources, but the bridge does not read two controllers at once.
* ⛔ **Analog triggers on generic HID pads** — HID triggers are mapped as digital buttons by default. Pads that expose triggers as analog axes (rest at 0.0) are read, but proportional trigger→ERG control from the HID source is not wired up (XInput triggers are analog as usual).

---

## User Stories & Product Backlog

Below is the definitive agile product backlog containing the functional user stories required to implement this application.

### Epics
1. **[EPIC-01] Core Engine & Protocol Layer** (Input Polling, OBC State Management, mDNS Network Broadcast)
2. **[EPIC-02] Interactive Configuration Interface** (Graphical mapping UI, Dynamic Highlights, Action Dropdowns)
3. **[EPIC-03] Windows System Integration** (System Tray orchestration, Startup lifecycle, Background execution)

---

### Epic 01: Core Engine & Protocol Layer

#### US-101: Low-Latency XInput Controller Polling
* **As an** indoor cyclist,
* **I want** the application to continuously sample my game controller inputs at a high frequency without loading down my CPU,
* **So that** my shifting and steering inputs are registered instantly in-game without lag.

**Acceptance Criteria:**
* Must poll XInput controller states using a dedicated high-resolution background timer at a minimum of 60Hz.
* Thread execution must remain non-blocking relative to the UI or network threads.
* CPU usage during active controller polling must remain below 0.5% on modern multi-core laptop processors.
* Disconnection of the gamepad must gracefully degrade and poll for reconnection without raising fatal exceptions.
* Controllers that XInput cannot see (generic DirectInput/HID pads) must additionally be polled via `Windows.Gaming.Input.RawGameController`, behind the same `IGamepadPoller` abstraction, so they work without XInput. When a controller is connected on either source, `InputManager` selects it (preferring XInput) and exposes it as the single active poller; the raw HID button/axis/hat layout is decoded with a best-effort default that the remap layer (US-205..211) can correct per device.

#### US-102: mDNS Local Network Broadcast
* **As a** MyWhoosh player,
* **I want** the bridge app to automatically broadcast its presence on my local network,
* **So that** the MyWhoosh client can discover it natively without requiring manual IP address or port configuration.

**Acceptance Criteria:**
* App must bind to a local UDP socket and use multicast DNS (mDNS) to advertise service type `_openbikecontrol._tcp.local`.
* The payload announcement must strictly conform to the OpenBikeControl discovery schema.
* The mDNS responder must dynamically start when the network service is "Started" via the tray menu, and fully tear down/free the port when "Stopped".

#### US-103: OBC Binary Payload Transmission over TCP
* **As a** rider making a maneuver,
* **I want** the app to convert my button presses into OpenBikeControl-formatted messages,
* **So that** MyWhoosh receives and processes the commands accurately.

**Acceptance Criteria:**
* Triggering a bound input must instantly construct the exact standard binary payload required for that OBC action (e.g., `[0x01, 0x01, 0x01]` for Shift Up pressed).
* The payload must be dispatched via a non-blocking per-client send so one slow/blocked client cannot stall delivery to the others.
* Multiple rapid button combinations (e.g., steering while shifting) must be processed concurrently without losing data packets.

---

### Epic 02: Interactive Configuration Interface

#### US-201: Graphical Layout Display
* **As a** user setting up my buttons,
* **I want** to see a clean, high-resolution dark-themed image of a standard gamepad when opening the configuration window,
* **So that** I have an intuitive visual frame of reference for my physical device.

**Acceptance Criteria:**
* The configuration window must load `Assets/GamepadLayout.png` cleanly as its centered visual canvas.
* Image rendering must support responsive layout handling or static crisp bounding logic to prevent blurry rendering on high-DPI laptop displays.

#### US-202: Live Input Coordinate Highlighting
* **As a** user testing my controller,
* **I want** the specific button or analog stick I manipulate on the physical controller to light up instantly on the screen graphic,
* **So that** I can verify my hardware is working and immediately identify which control I am about to map.

**Acceptance Criteria:**
* When an XInput button state evaluates to `True`, a vibrant, semi-translucent neon overlay (e.g., neon green `#00FF00` or cyan) must display exactly on top of that button's coordinate space.
* Releasing the button must instantly clear the highlight.
* Moving an analog stick must render a small crosshair or bounding circle offset tracking the real-time $X$ and $Y$ axis values.
* The live crosshair must apply the same deadzone as the digital stick-zone thresholds, so ordinary analog sensor noise (or the mechanical nudge of pressing a nearby face button) doesn't visibly move it while the stick is at rest.

#### US-203: Contextual Action Dropdown Configuration
* **As a** user customizing my layout,
* **I want** to select a specific controller button on the graphic and open a dropdown menu populated with all available OpenBikeControl features,
* **So that** I can bind individual inputs to matching virtual bike operations.

**Acceptance Criteria:**
* Clicking or interacting with an input target on the graphic must focus a standard Windows drop-down list (`ComboBox`).
* The dropdown menu must be pre-populated with clean, user-friendly labels representing valid OBC actions (e.g., "Shift Up", "Shift Down", "Steer Left", "Pause/Resume Workout").
* Selecting an option must map the physical button code to the underlying OBC protocol action token.
* Selecting a blank/unmapped row must cleanly unbind the action.
* Every clickable hit-region on the graphic must show its button's own label (e.g. "A", "Y", "L1") directly on the overlay, so all mappable controls — not just the analog sticks — are discoverable without trial and error.
* A small "Last input" readout in the side panel must name the most recent button/axis the poller detected, independent of which region highlights, so a mismatch between input and highlight is immediately observable.

#### US-204: Configuration Persistence via Local JSON File
* **As a** rider who tweaks settings occasionally,
* **I want** my custom key mappings to automatically save to a local configuration file,
* **So that** my configuration is retained exactly as I left it every time the app launches.

**Acceptance Criteria:**
* Changing any dropdown selection must trigger an implicit serialization routine saving the data to a local `config.json` file.
* If a corrupted `config.json` file is detected upon launch, the application must fallback safely to a hardcoded default layout and warn the user.

#### US-205: Physical Control Remap Layer
* **As a** user whose controller reports its buttons or axes in a nonstandard order (e.g. a generic Bluetooth pad where "X" registers as "Y"),
* **I want** the app to apply a translation layer between what a physical control actually is and what the app treats it as,
* **So that** a mis-numbered or mis-wired control behaves correctly without anyone having to change the app's decoding code for every new controller.

**Acceptance Criteria:**
* The remap layer sits between the raw poller output (XInput or generic HID, per US-101/HID input support) and everything downstream, including the OBC action-mapping UI (US-203) — an existing action mapping made against "X" stays bound to the on-screen "X" even if which physical control drives "X" later changes.
* Covers every remappable input: digital buttons, D-pad directions, thumbstick clicks, and analog controls (stick axes and triggers) — not buttons alone.
* Applies uniformly regardless of whether the active controller is XInput or generic HID.
* With no remap configured, the layer is a fully transparent no-op (identity mapping), so controllers that already behave correctly are completely unaffected by default.
* A physical control can only ever drive one on-screen identity at a time — completing a new remap for a physical control automatically clears any previous on-screen control it was driving.

#### US-206: Remap Entry Point on the Config Screen
* **As a** user setting up an unusual or generic controller,
* **I want** an obvious, discoverable way to start remapping a control,
* **So that** I don't have to be told (or guess) that the feature exists.

**Acceptance Criteria:**
* The config screen displays a persistent, unobtrusive hint directing the user to right-click any button or control on the graphic to remap it.
* Right-clicking any mappable region on the graphic (button, D-pad direction, stick, trigger) opens a context menu.
* The context menu offers a **Remap...** option, which starts the capture flow (US-207 for digital controls, US-208 for analog controls).
* The context menu also offers an **Unbind** option (US-209).
* Right-click for remapping does not interfere with the existing left-click action-mapping dropdown (US-203) — both interactions remain available on the same region.

#### US-207: Digital Control Remap Capture
* **As a** user whose button, D-pad direction, or stick-click is mapped to the wrong physical control,
* **I want** to click the on-screen control and then simply press the correct physical button,
* **So that** the app learns which physical control that on-screen element actually corresponds to, without me having to know its technical name.

**Acceptance Criteria:**
* Choosing **Remap...** (US-206) on a digital control highlights that control's on-screen region in blue and shows a prompt asking the user to press the matching physical control.
* The wizard listens for the next digital-control activation (button, D-pad direction, or stick click) from the currently-connected controller.
* On detecting a match, the on-screen region's highlight turns green momentarily to confirm registration, and the new binding is saved (per the persistence rules in US-210).
* Pressing Escape, or clicking elsewhere on the config screen, cancels the capture with no change made.
* If the physical control just captured was previously driving a different on-screen control, that previous binding is cleared (per US-205's one-to-one rule).

#### US-208: Analog Control Remap Capture via Movement Detection
* **As a** user whose analog stick or trigger is wired to the wrong axis (e.g. the right stick's left/right movement currently registers as the L2/R2 triggers),
* **I want** to click the on-screen stick or trigger and then move or press the correct physical analog control,
* **So that** the app can identify the right physical axis without expecting a simple discrete press.

**Acceptance Criteria:**
* Choosing **Remap...** (US-206) on an analog control (a stick or a trigger) highlights that control's on-screen region in blue and prompts the user to move the stick through its range, or fully depress the trigger.
* Rather than waiting for a single discrete transition, the wizard monitors every currently-unbound physical analog axis and identifies whichever one shows a clear, sustained deflection beyond the existing deadzone threshold as the intended match, requiring that deflection to hold for a brief debounce window so an accidental nudge doesn't cause a false capture.
* Capture is based on the physical control's raw identity, not on an assumption that sticks can only match other sticks — this must correctly handle a controller (like a Stadia pad in generic mode) where a stick's movement is currently being decoded as trigger activity, or vice versa.
* On a confirmed match, the on-screen region's highlight turns green momentarily, and the axis binding (including both directions of a stick's X/Y pair) is saved.
* Pressing Escape, or clicking elsewhere on the config screen, cancels the capture with no change made.

#### US-209: Unbind a Physical Control
* **As a** user with extra, duplicate, or non-functional physical controls,
* **I want** to explicitly mark an on-screen control as unbound,
* **So that** it doesn't produce confusing or unintended input, and I have a clear way to represent "nothing drives this" separately from "this is remapped to something."

**Acceptance Criteria:**
* The right-click context menu (US-206) offers an **Unbind** option for every mappable control.
* Choosing Unbind clears any existing remap for that on-screen control so no physical input drives it, and its region never highlights during normal use.
* Unbinding one on-screen control does not affect the remap of any other control.
* The config screen visually distinguishes an unbound control (e.g. a grayed-out label) from one with an active binding.

#### US-210: Per-Device Remap Profiles
* **As a** user who may connect more than one kind of controller over time,
* **I want** my remap to be remembered specifically for the controller it was made for,
* **So that** plugging in a different (or already-correct) controller later doesn't inherit a fix-up that doesn't apply to it.

**Acceptance Criteria:**
* Each remap profile is stored keyed to the connecting controller's identity (e.g. USB/Bluetooth vendor and product ID for a generic HID device).
* Connecting a controller with no saved profile uses the default (identity) mapping, per US-205.
* Switching between two previously-remapped controllers automatically restores each one's own saved profile.
* If a controller's identity can't be determined uniquely, the app falls back to a single shared "default" profile rather than failing outright or silently reusing an unrelated controller's profile.
* Profiles persist across app restarts alongside the rest of `config.json` (US-204).

#### US-211: Reset a Controller's Remap to Default
* **As a** user who made a remapping mistake,
* **I want** a simple way to undo all of it for the controller I'm currently using,
* **So that** a bad remap can't lock me out of using my controller correctly with no way back.

**Acceptance Criteria:**
* The config screen provides a **Reset Remap** action scoped to the currently-connected controller's profile (US-210).
* Confirming the reset immediately clears all custom bindings and unbinds for that specific controller's profile and reverts it to the default identity mapping.
* Resetting one controller's profile does not affect any other saved controller's profile.
* The OBC action mappings made against on-screen identities (US-203) are untouched by a remap reset, since remapping and action-mapping are independent layers (US-205).
* **For a generic-HID controller, "reset" clears that pad's raw HID layout** (`Config/HidDeviceLayout.cs`) back to its best-effort default (US-212), not an XInput identity profile.

---

### Epic 04: Generic-HID Controller Support

> Epic 04 extends the remap layer (US-205..211) to controllers XInput cannot see.
> For an XInput pad, remapping happens at the *identity* level (`RemapProfile`). For
> a generic HID pad, the raw button/axis ordering is device-specific, so the same
> right-click flow instead edits a *raw* layout (`HidDeviceLayout`) — raw button
> index → on-screen identity, and raw axis index → stick component. The two are
> selected automatically by which source is active.

#### US-212: Raw HID Calibration (buttons, stick axes, centers)
* **As a** user whose generic pad reports its controls in a nonstandard raw order (e.g. a Stadia pad in generic mode),
* **I want** the right-click remap flow to learn the actual raw button/axis behind each on-screen control,
* **So that** my pad works even though the app has never seen it before.

**Acceptance Criteria:**
* Right-clicking a digital control and pressing a physical button captures the **raw HID button index** (so buttons beyond a standard pad's count — e.g. an 18-button pad — are still reachable).
* Right-clicking a stick and choosing **Remap Stick Axes** runs a two-step gesture ("push right, then push down"); the app identifies each **raw axis**, its direction (inversion), and its **rest center**, measuring movement relative to a baseline captured when the gesture starts so a mis-sampled rest position can't derail it.
* Stick-axis rest centers default to **0.5** (the HID standard for a signed stick) rather than being sampled from a cold device — some pads report 0.0 on their axes until first touched, which would otherwise pin the center wrong and make a stick reach only one quadrant. A center learned during calibration is persisted per axis.
* The raw layout is saved per device (VID/PID) alongside the rest of `config.json` (US-204/210).

#### US-213: Choosing Among Multiple HID Controllers
* **As a** user with more than one HID device attached (e.g. a flight joystick and a gamepad),
* **I want** to pick which HID controller the bridge should use,
* **So that** it doesn't silently grab the wrong one.

**Acceptance Criteria:**
* When at least one HID controller is present, the config screen shows a device picker listing each controller's name and VID/PID.
* Selecting a controller makes the HID source read that specific device and loads that device's saved raw layout; the choice persists across restarts.
* If the chosen device isn't currently present, the source falls back to the first available rather than failing.

#### US-214: Input-Source Override
* **As a** user diagnosing an odd controller, or one who wants deterministic behavior,
* **I want** to force the bridge to use XInput only, HID only, or auto-select,
* **So that** an idle XInput device can't take priority over the pad I'm actually using.

**Acceptance Criteria:**
* The config screen offers an **Auto / XInputOnly / HidOnly** selector, persisted in `config.json`.
* **Auto** prefers XInput when a controller is present on slot 0, otherwise uses HID; **XInputOnly** / **HidOnly** restrict selection to that one source.

#### US-215: Controller Diagnostics
* **As a** user (or support helper) figuring out why a controller isn't recognized,
* **I want** a live view of exactly what the input layer sees,
* **So that** the problem can be localized without guesswork.

**Acceptance Criteria:**
* A diagnostics panel shows: input-source preference, whether XInput slot 0 is connected, every `RawGameController` reported by Windows (name, VID/PID, button/axis/switch counts, and whether Windows classifies it as an XInput-style pad), the active source and device id, and — for the active HID device — live raw axis values (with their rest centers) and pressed raw button indices.
* A **Save diagnostics to file** action writes the snapshot to `%AppData%/MyFreeBikeControlApp/diagnostics.txt` for sharing.

#### US-216: Remapping a Stick Click Separately from its Axes
* **As a** user configuring a stick,
* **I want** to remap the stick *click* (L3/R3) independently of the stick's axes,
* **So that** I can bind an action to pressing the stick down.

**Acceptance Criteria:**
* Right-clicking a stick offers **Remap Stick Axes…**, **Remap Stick Click (L3/R3)…**, and **Unbind** as distinct options.
* Choosing **Remap Stick Click** captures the physical control (raw button, on HID) that should drive L3/R3; the stick region on the graphic also highlights when its click is pressed.

---

### Epic 03: Windows System Integration

#### US-301: System Tray Execution Lifecycle
* **As a** minimalist cyclist,
* **I want** the application to run quietly in the Windows system tray without crowding my taskbar or distracting me from my workout screen,
* **So that** it acts as an invisible background infrastructure service.

**Acceptance Criteria:**
* On launch, the main window must remain hidden, initialization logs must be silent, and a custom icon must populate the Windows notification area (`NotifyIcon`).
* Closing the configuration window must simply minimize or hide it back to the system tray instead of terminating the process.
* The system tray icon must cleanly handle mouse events (Double-click to open configuration, Right-click to show context menu).

#### US-302: Tray Context Menu Control
* **As a** user on the bike,
* **I want** a simple right-click menu on the system tray icon to quickly toggle the bridge status or exit the app,
* **So that** I can control everything without expanding full windows.

**Acceptance Criteria:**
* The tray context menu must cleanly expose three structural elements:
  1. **Configure** (Brings mapping UI to front)
  2. **Start / Stop Broadcast** (Stateful toggle for the network and engine loops)
  3. **Exit** (Fully disposes sockets, unhooks input listeners, and exits cleanly)
* The menu text must alter dynamically depending on state (e.g., showing a checkmark or changing text to indicate if the service is running).

#### US-303: Dynamic Visual State Indication
* **As a** rider checking my setup before a ride,
* **I want** the system tray icon to visually reflect whether the bridge is actively broadcasting or stopped,
* **So that** I can diagnose connection status with a single glance at my taskbar.

**Acceptance Criteria:**
* When the application is idle/stopped, the notification icon must display a muted gray palette version of its icon.
* When the network loop is actively started and broadcasting mDNS/UDP beacons, the system tray icon must dynamically transition to a distinctive bright green or colored active state.

#### US-304: Resilient Error Handling
* **As a** rider mid-setup,
* **I want** a failure I can recover from (a busy port, a locked settings file, an unexpected bug) to tell me what went wrong instead of the whole app silently vanishing,
* **So that** I don't have to guess why the tray icon disappeared or lose my mapping progress to a crash I can't diagnose.

**Acceptance Criteria:**
* Starting broadcast when the TCP port or the mDNS UDP port (5353) is already in use (e.g. another instance of this app, or another mDNS-capable service) must not crash the app; it must report the failure as a status message in the Config window and leave broadcasting stopped.
* A `config.json` that can't be written (locked, permissions, disk full) must not crash the app; it must report the failure as a status message and keep the in-memory settings intact.
* Any other unhandled exception must be caught at the application level, logged with a timestamp and full details to `%AppData%/MyFreeBikeControlApp/crash.log`, and shown to the user in a dialog — the app should keep running in the tray afterward whenever it's safe to do so, rather than exiting with no explanation.
