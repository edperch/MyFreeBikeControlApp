using System.Net;
using System.Net.Sockets;
using MyFreeBikeControlApp.Config;
using MyFreeBikeControlApp.Input;
using MyFreeBikeControlApp.Obc;

namespace MyFreeBikeControlApp.Core;

/// <summary>Result of a start/stop or save operation that may fail recoverably (US-304).</summary>
public readonly record struct BridgeResult(bool Success, string? Error)
{
    public static BridgeResult Ok => new(true, null);
    public static BridgeResult Fail(string error) => new(false, error);
}

/// <summary>
/// The heart of the bridge (US-103). Owns the poller, TCP server and mDNS
/// responder and wires them together: raw physical input → remap translation →
/// OBC action lookup → non-blocking broadcast. The poller runs continuously so
/// the config UI always shows live input; only the network layer toggles with
/// Start/Stop broadcast. Recoverable failures (port in use, unwritable config)
/// are returned as messages rather than thrown (US-304).
/// </summary>
public sealed class BridgeEngine : IDisposable
{
    private readonly ConfigService _configService;
    private readonly object _sync = new();

    private ObcTcpServer? _server;
    private MdnsResponder? _mdns;

    // Active remap translation: physical GamepadButton index → on-screen identity.
    private GamepadButton[] _translation;

    // PauseResumeToggle virtual state: false = last sent Resume/none, true = last sent Pause.
    private bool _paused;

    public AppConfig Config { get; private set; }
    public IGamepadPoller Poller { get; }
    public bool IsBroadcasting { get; private set; }
    public string ActiveDeviceId { get; private set; } = RemapProfile.DefaultId;

    /// <summary>The active physical→on-screen translation (indexed by physical button). For the UI overlay.</summary>
    public GamepadButton[] CurrentTranslation => _translation;

    private InputManager Manager => (InputManager)Poller;

    /// <summary>True when the active controller is a generic HID device (raw-layout remap applies).</summary>
    public bool ActiveIsHid => Manager.ActiveIsHid;

    /// <summary>The generic-HID poller (for raw calibration reads).</summary>
    public HidGamepadPoller HidPoller => Manager.Hid;

    /// <summary>The raw HID layout for the active HID device, or null when XInput is active.</summary>
    public HidDeviceLayout? ActiveHidLayout { get; private set; }

    /// <summary>Raised when broadcasting starts (true) or stops (false).</summary>
    public event Action<bool>? BroadcastStateChanged;

    /// <summary>Raised with a human-readable status/error message for the config window (US-304).</summary>
    public event Action<string>? StatusMessage;

    /// <summary>Raised when the connected client count changes.</summary>
    public event Action<int>? ClientCountChanged;

    /// <summary>Raised when a connected app announces its identity (0x04).</summary>
    public event Action<AppInfo>? AppInfoReceived;

    /// <summary>Raised when the active controller (and thus its remap profile) changes.</summary>
    public event Action? ActiveDeviceChanged;

    public BridgeEngine(ConfigService configService, AppConfig config)
    {
        _configService = configService;
        Config = config;
        Poller = new InputManager(config.ToPollerOptions());
        _translation = ActiveProfile().BuildTranslation();

        Poller.ButtonChanged += OnPhysicalButtonChanged;
        Poller.ConnectionChanged += OnConnectionChanged;
        Poller.DeviceChanged += OnDeviceChanged;

        // Restore the saved input-source preference and preferred HID device.
        if (Enum.TryParse<InputSourceMode>(config.InputSourcePreference, out var mode))
            Manager.Preference = mode;
        Manager.Hid.SetPreferredDevice(string.IsNullOrEmpty(config.HidPreferredDeviceId)
            ? null : config.HidPreferredDeviceId);
    }

    /// <summary>Starts the input poller. Safe to call once at startup; never throws for input.</summary>
    public void Initialize() => Poller.Start();

    // ---------------------------------------------------------- Broadcast toggle

    /// <summary>Binds the TCP server and mDNS responder. Returns a failure message on port conflict.</summary>
    public BridgeResult StartBroadcast()
    {
        lock (_sync)
        {
            if (IsBroadcasting) return BridgeResult.Ok;

            var server = new ObcTcpServer((ushort)Config.TcpPort);
            try
            {
                server.Start();
            }
            catch (SocketException ex)
            {
                server.Dispose();
                return BridgeResult.Fail(
                    $"Could not start broadcasting: TCP port {Config.TcpPort} is already in use " +
                    $"(another instance or app may be running). {ex.SocketErrorCode}.");
            }

            server.ClientCountChanged += n => ClientCountChanged?.Invoke(n);
            server.AppInfoReceived += info => AppInfoReceived?.Invoke(info);
            server.HapticReceived += _ => { /* software-only device: accept and ignore (per spec) */ };

            MdnsResponder mdns;
            try
            {
                mdns = new MdnsResponder(BuildServiceInfo((ushort)Config.TcpPort));
                mdns.Start();
            }
            catch (SocketException ex)
            {
                server.Dispose();
                return BridgeResult.Fail(
                    $"Could not start mDNS discovery: UDP port 5353 unavailable " +
                    $"(another mDNS/Bonjour service?). {ex.SocketErrorCode}.");
            }

            _server = server;
            _mdns = mdns;
            _paused = false;
            IsBroadcasting = true;
            BroadcastStateChanged?.Invoke(true);
            return BridgeResult.Ok;
        }
    }

    /// <summary>Tears down the network layer and frees both ports (US-102).</summary>
    public void StopBroadcast()
    {
        lock (_sync)
        {
            if (!IsBroadcasting) return;
            _mdns?.Dispose();
            _mdns = null;
            _server?.Dispose();
            _server = null;
            IsBroadcasting = false;
            BroadcastStateChanged?.Invoke(false);
        }
    }

    // ---------------------------------------------------------- Input pipeline

    private void OnPhysicalButtonChanged(GamepadButton physical, byte newValue, byte oldValue)
    {
        // Physical → on-screen identity via the active remap profile (US-205).
        var onscreen = _translation[(int)physical];
        if (onscreen == GamepadButton.None) return;

        if (!Config.ActionMap.TryGetValue(onscreen, out var action) || action == ObcAction.None)
            return;

        var server = _server;
        if (server is null || !IsBroadcasting) return; // input still highlights in UI, just not sent

        HandleAction(action, newValue, server);
    }

    private void HandleAction(ObcAction action, byte value, ObcTcpServer server)
    {
        switch (action)
        {
            case ObcAction.PauseResumeToggle:
                // Never sent on the wire; translate each press into a real Pause/Resume.
                if (value != 0) // fire on press only
                {
                    var real = _paused ? ObcAction.Resume : ObcAction.Pause;
                    _paused = !_paused;
                    // A momentary press: send pressed then released so the app sees a discrete tap.
                    server.Broadcast(ObcMessage.BuildButtonState(real.ProtocolByte(), ObcState.Pressed));
                    server.Broadcast(ObcMessage.BuildButtonState(real.ProtocolByte(), ObcState.Released));
                }
                break;

            default:
                // Standard (and FrontShiftToggle custom) on-wire actions: forward the state byte.
                if (action.IsOnWire())
                    server.Broadcast(ObcMessage.BuildButtonState(action.ProtocolByte(), value));
                break;
        }
    }

    private void OnConnectionChanged(bool connected)
    {
        // The active device id (and thus which remap profile applies) is set by
        // OnDeviceChanged; here we just refresh the translation on (re)connect.
        if (connected) RebuildTranslation();
    }

    private void OnDeviceChanged(string deviceId)
    {
        // Switch to the connected controller's own remap profile (US-210). An HID pad
        // brings its VID/PID id; XInput and unidentifiable devices use "default".
        ActiveDeviceId = string.IsNullOrEmpty(deviceId) ? RemapProfile.DefaultId : deviceId;

        if (Manager.ActiveIsHid)
        {
            // Load this pad's raw layout and hand it to the HID poller.
            ActiveHidLayout = Config.GetOrCreateHidLayout(ActiveDeviceId);
            Manager.Hid.SetLayout(ActiveHidLayout);
        }
        else
        {
            ActiveHidLayout = null;
        }

        RebuildTranslation();
        ActiveDeviceChanged?.Invoke();
    }

    // ---- HID raw-layout edits (US-207/208/209/211), persisted immediately ----

    /// <summary>Binds a raw HID button index to an on-screen identity (US-207).</summary>
    public void RemapHidButton(int rawIndex, GamepadButton onscreen)
    {
        if (ActiveHidLayout is null) return;
        ActiveHidLayout.SetButton(rawIndex, onscreen);
        SaveConfig();
    }

    /// <summary>Assigns a raw HID axis to a stick component, with inversion and learned rest center (US-208).</summary>
    public void RemapHidStickAxis(PhysicalControl stick, bool isX, int rawAxis, bool invert, double center)
    {
        if (ActiveHidLayout is null) return;
        ActiveHidLayout.SetStickAxis(stick, isX, rawAxis, invert, center);
        SaveConfig();
    }

    /// <summary>Unbinds an on-screen control in the active HID layout (US-209).</summary>
    public void UnbindHid(GamepadButton onscreen)
    {
        if (ActiveHidLayout is null) return;
        ActiveHidLayout.Unbind(onscreen);
        SaveConfig();
    }

    /// <summary>Resets the active HID device's raw layout to the default (US-211).</summary>
    public void ResetActiveHidLayout()
    {
        ActiveHidLayout = Config.ResetHidLayout(ActiveDeviceId);
        Manager.Hid.SetLayout(ActiveHidLayout);
        SaveConfig();
    }

    // ---- Input source selection & diagnostics ----

    /// <summary>Manual input-source selection (Auto / XInputOnly / HidOnly), persisted.</summary>
    public InputSourceMode InputSource
    {
        get => Manager.Preference;
        set
        {
            Manager.Preference = value;
            Config.InputSourcePreference = value.ToString();
            SaveConfig();
        }
    }

    /// <summary>All HID controllers Windows currently reports (for the device picker).</summary>
    public IReadOnlyList<HidControllerInfo> HidControllers => HidGamepadPoller.Enumerate();

    /// <summary>Preferred HID device id ("hid-vvvvpppp"); empty means first available.</summary>
    public string PreferredHidDeviceId
    {
        get => Config.HidPreferredDeviceId;
        set
        {
            Config.HidPreferredDeviceId = value ?? "";
            Manager.Hid.SetPreferredDevice(string.IsNullOrEmpty(value) ? null : value);
            SaveConfig();
        }
    }

    /// <summary>Builds a human-readable snapshot of what the input layer currently sees.</summary>
    public string BuildDiagnostics()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"OpenBikeControl Bridge — controller diagnostics {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Input source preference : {Manager.Preference}");
        sb.AppendLine($"XInput slot 0 connected : {GamepadPoller.ProbeSlot0Connected()}");
        sb.AppendLine($"HID source connected    : {Manager.HidConnected}");
        sb.AppendLine($"Active source           : {(IsInputConnected ? (ActiveIsHid ? "generic HID" : "XInput") : "none")}");
        sb.AppendLine($"Active device id        : {Poller.DeviceId}");
        sb.AppendLine();

        var controllers = HidGamepadPoller.Enumerate();
        sb.AppendLine($"RawGameControllers reported by Windows.Gaming.Input: {controllers.Count}");
        foreach (var c in controllers) sb.AppendLine("  " + c);
        sb.AppendLine();

        if (ActiveIsHid)
        {
            sb.AppendLine($"Active HID controller  : {HidPoller.ActiveName}");
            int axes = HidPoller.RawAxisCount;
            sb.Append("Raw axes (value@center): ");
            for (int i = 0; i < axes; i++)
                sb.Append($"a{i}={HidPoller.RawAxisValue(i):0.00}@{HidPoller.RawAxisCenter(i):0.00} ");
            sb.AppendLine();

            sb.Append("Pressed raw buttons    : ");
            var pressed = new List<int>();
            for (int i = 0; i < HidPoller.RawButtonCount; i++)
                if (HidPoller.RawButton(i)) pressed.Add(i);
            sb.AppendLine(pressed.Count == 0 ? "(none)" : string.Join(", ", pressed));
        }

        if (ActiveHidLayout is not null)
        {
            sb.AppendLine();
            sb.AppendLine($"HID layout: leftAxes={ActiveHidLayout.LeftXAxis}/{ActiveHidLayout.LeftYAxis} " +
                          $"rightAxes={ActiveHidLayout.RightXAxis}/{ActiveHidLayout.RightYAxis} " +
                          $"buttons={ActiveHidLayout.Buttons.Count} hat={ActiveHidLayout.HatIndex}");
        }

        return sb.ToString();
    }

    /// <summary>True when any source currently has a controller.</summary>
    public bool IsInputConnected => Poller.IsConnected;

    /// <summary>Writes the diagnostics snapshot to a file and returns its path.</summary>
    public string SaveDiagnosticsToFile()
    {
        System.IO.Directory.CreateDirectory(_configService.ConfigDirectory);
        string path = System.IO.Path.Combine(_configService.ConfigDirectory, "diagnostics.txt");
        System.IO.File.WriteAllText(path, BuildDiagnostics());
        return path;
    }

    // ---------------------------------------------------------- Config / remap

    private RemapProfile ActiveProfile() => Config.GetOrCreateProfile(ActiveDeviceId);

    /// <summary>Recomputes the physical→on-screen translation from the active profile.</summary>
    public void RebuildTranslation()
    {
        _translation = ActiveProfile().BuildTranslation();
    }

    /// <summary>Persists config; surfaces a status message on failure but keeps memory intact (US-304).</summary>
    public bool SaveConfig()
    {
        if (!_configService.TrySave(Config, out var error))
        {
            if (error is not null) StatusMessage?.Invoke(error);
            return false;
        }
        return true;
    }

    /// <summary>Binds an OBC action to an on-screen control and saves (US-203/204).</summary>
    public void SetActionMapping(GamepadButton onscreen, ObcAction action)
    {
        if (action == ObcAction.None) Config.ActionMap.Remove(onscreen);
        else Config.ActionMap[onscreen] = action;
        SaveConfig();
    }

    private MdnsServiceInfo BuildServiceInfo(ushort port)
    {
        string host = Dns.GetHostName();
        if (!host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) host += ".local";
        var address = NetworkUtils.GetPrimaryIPv4();

        return new MdnsServiceInfo
        {
            InstanceName = $"{Config.DeviceName}.{MdnsServiceInfo.ServiceType}",
            HostName = host + ".",
            Address = address,
            Port = port,
            TxtEntries = new[]
            {
                "version=1",
                $"id={Config.DeviceId}",
                $"name={Config.DeviceName}",
                "service-uuids=",           // empty: BLE transport not implemented (see Scope)
                "manufacturer=MyFreeBikeControlApp",
                "model=Gamepad Bridge",
            },
        };
    }

    public void Dispose()
    {
        StopBroadcast();
        Poller.Dispose();
    }
}
