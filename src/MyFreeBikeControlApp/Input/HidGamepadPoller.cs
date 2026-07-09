using System.Diagnostics;
using MyFreeBikeControlApp.Config;
using Windows.Gaming.Input;

namespace MyFreeBikeControlApp.Input;

/// <summary>
/// A generic-HID input source built on <see cref="RawGameController"/> from
/// Windows.Gaming.Input (in-box on Windows 10 2004+, no NuGet). It reads DirectInput/
/// HID gamepads that XInput cannot see — the "6 axis 18 button gamepad" kind — and
/// projects their raw buttons/axes/hat onto <see cref="GamepadButton"/> using a
/// per-device <see cref="HidDeviceLayout"/> (raw index → on-screen identity).
///
/// Two behaviours make an unknown pad usable:
/// <list type="bullet">
/// <item>Axis rest centers are re-sampled on connect, so an axis that idles at
/// something other than 0.5 stops producing a phantom deflection.</item>
/// <item>The raw axis/button values are exposed so the config UI can calibrate
/// the layout by watching what the user actually moves (US-207/208).</item>
/// </list>
///
/// Controllers that are also XInput-compatible are skipped here (handled by
/// <see cref="GamepadPoller"/>) so the two sources never fight over one device.
/// </summary>
public sealed class HidGamepadPoller : IGamepadPoller
{
    private readonly PollerOptions _options;
    private readonly int _valueCount = Enum.GetValues<GamepadButton>().Length;
    private byte[] _previous;

    private Thread? _thread;
    private volatile bool _running;

    private RawGameController? _active;
    private string _deviceId = GamepadDeviceIds.Default;
    private volatile HidDeviceLayout? _layout;
    private volatile string? _preferredDeviceId;

    // Reusable reading buffers for the active controller. Axis rest centers come
    // from the layout (default 0.5), not from sampling the device.
    private bool[] _buttons = Array.Empty<bool>();
    private GameControllerSwitchPosition[] _switches = Array.Empty<GameControllerSwitchPosition>();
    private double[] _axes = Array.Empty<double>();

    private StickPosition _lastLeft = StickPosition.Zero;
    private StickPosition _lastRight = StickPosition.Zero;

    public GamepadState CurrentState { get; private set; } = GamepadState.Disconnected;
    public bool IsConnected => CurrentState.Connected;
    public string DeviceId => _deviceId;

    public event Action<GamepadButton, byte, byte>? ButtonChanged;
    public event Action<bool>? ConnectionChanged;
    public event Action<GamepadState>? StateUpdated;
    public event Action<string>? DeviceChanged;

    // Subscribing to the WGI added/removed events is what makes the
    // RawGameControllers collection actually populate/refresh; the handlers
    // themselves can be no-ops.
    private readonly EventHandler<RawGameController> _onAdded = (_, _) => { };
    private readonly EventHandler<RawGameController> _onRemoved = (_, _) => { };
    private bool _subscribed;

    /// <summary>Display name of the active HID controller (diagnostics).</summary>
    public string ActiveName { get; private set; } = "";

    public HidGamepadPoller(PollerOptions? options = null)
    {
        _options = options ?? new PollerOptions();
        _previous = new byte[_valueCount];
    }

    /// <summary>Sets the raw layout for the active device (called by the input manager on device change).</summary>
    public void SetLayout(HidDeviceLayout layout) => _layout = layout;

    /// <summary>
    /// Chooses which HID device to read when several are connected (by "hid-vvvvpppp"
    /// id). Null means "first available". Forces a re-pick on the next poll.
    /// </summary>
    public void SetPreferredDevice(string? deviceId)
    {
        _preferredDeviceId = deviceId;
        _active = null; // force PickController to re-evaluate against the new preference
    }

    // ---- Raw exposure for calibration (config UI, same assembly) ----
    public int RawAxisCount => _axes.Length;
    public int RawButtonCount => _buttons.Length;
    /// <summary>Signed deflection of a raw axis from its layout center, in [-1, 1]-ish units.</summary>
    public double AxisDelta(int i) => (i >= 0 && i < _axes.Length) ? (_axes[i] - (_layout?.CenterOf(i) ?? 0.5)) * 2.0 : 0.0;
    public bool RawButton(int i) => i >= 0 && i < _buttons.Length && _buttons[i];

    public void Start()
    {
        if (_running) return;
        _running = true;

        if (!_subscribed)
        {
            try
            {
                RawGameController.RawGameControllerAdded += _onAdded;
                RawGameController.RawGameControllerRemoved += _onRemoved;
                _subscribed = true;
                // Touch the collection once to kick off enumeration.
                _ = RawGameController.RawGameControllers;
            }
            catch { /* WGI unavailable: HID simply reports no controllers */ }
        }

        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "HidGamepadPoller",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(500);
        _thread = null;

        if (_subscribed)
        {
            try
            {
                RawGameController.RawGameControllerAdded -= _onAdded;
                RawGameController.RawGameControllerRemoved -= _onRemoved;
            }
            catch { }
            _subscribed = false;
        }
    }

    public void Dispose() => Stop();

    private void Loop()
    {
        int hz = Math.Max(60, _options.PollHz);
        double periodMs = 1000.0 / hz;
        var sw = Stopwatch.StartNew();
        bool wasConnected = false;

        while (_running)
        {
            long tickStart = sw.ElapsedMilliseconds;

            try
            {
                bool connected = Poll();
                if (connected != wasConnected)
                {
                    wasConnected = connected;
                    ConnectionChanged?.Invoke(connected);
                }
            }
            catch
            {
                if (wasConnected)
                {
                    wasConnected = false;
                    ConnectionChanged?.Invoke(false);
                }
                _active = null;
            }

            double elapsed = sw.ElapsedMilliseconds - tickStart;
            int sleep = (int)Math.Floor(periodMs - elapsed);
            if (sleep > 0) Thread.Sleep(sleep);
        }
    }

    private bool Poll()
    {
        var controller = PickController();
        if (controller is null)
        {
            _active = null;
            if (CurrentState.Connected)
            {
                EmitChangesToZero();
                CurrentState = GamepadState.Disconnected;
            }
            return false;
        }

        if (!ReferenceEquals(controller, _active))
        {
            _active = controller;
            _deviceId = BuildDeviceId(controller);
            ActiveName = SafeName(controller);
            _buttons = new bool[controller.ButtonCount];
            _switches = new GameControllerSwitchPosition[controller.SwitchCount];
            _axes = new double[controller.AxisCount];

            DeviceChanged?.Invoke(_deviceId); // triggers layout load in the manager/engine
        }

        controller.GetCurrentReading(_buttons, _switches, _axes);

        var layout = _layout;
        var values = new byte[_valueCount];

        if (layout is not null)
        {
            ApplyButtons(values, layout);
            ApplyHat(values, layout);
            ApplyStick(values, layout.LeftXAxis, layout.LeftYAxis, layout.InvertLeftX, layout.InvertLeftY,
                GamepadButton.LeftStickLeft, GamepadButton.LeftStickRight,
                GamepadButton.LeftStickUp, GamepadButton.LeftStickDown, out _lastLeft);
            ApplyStick(values, layout.RightXAxis, layout.RightYAxis, layout.InvertRightX, layout.InvertRightY,
                GamepadButton.RightStickLeft, GamepadButton.RightStickRight,
                GamepadButton.RightStickUp, GamepadButton.RightStickDown, out _lastRight);
        }

        var state = new GamepadState(values, true, _lastLeft, _lastRight, 0);
        EmitChanges(values, state);
        CurrentState = state;
        return true;
    }

    private void ApplyButtons(byte[] values, HidDeviceLayout layout)
    {
        foreach (var (rawIndex, onscreen) in layout.Buttons)
        {
            if (rawIndex >= 0 && rawIndex < _buttons.Length && _buttons[rawIndex] && onscreen != GamepadButton.None)
                values[(int)onscreen] = 1;
        }
    }

    private void ApplyHat(byte[] values, HidDeviceLayout layout)
    {
        if (layout.HatIndex is not int hat || hat < 0 || hat >= _switches.Length) return;
        switch (_switches[hat])
        {
            case GameControllerSwitchPosition.Up: values[(int)GamepadButton.DPadUp] = 1; break;
            case GameControllerSwitchPosition.Down: values[(int)GamepadButton.DPadDown] = 1; break;
            case GameControllerSwitchPosition.Left: values[(int)GamepadButton.DPadLeft] = 1; break;
            case GameControllerSwitchPosition.Right: values[(int)GamepadButton.DPadRight] = 1; break;
            case GameControllerSwitchPosition.UpLeft:
                values[(int)GamepadButton.DPadUp] = 1; values[(int)GamepadButton.DPadLeft] = 1; break;
            case GameControllerSwitchPosition.UpRight:
                values[(int)GamepadButton.DPadUp] = 1; values[(int)GamepadButton.DPadRight] = 1; break;
            case GameControllerSwitchPosition.DownLeft:
                values[(int)GamepadButton.DPadDown] = 1; values[(int)GamepadButton.DPadLeft] = 1; break;
            case GameControllerSwitchPosition.DownRight:
                values[(int)GamepadButton.DPadDown] = 1; values[(int)GamepadButton.DPadRight] = 1; break;
        }
    }

    private void ApplyStick(byte[] values, int? xAxis, int? yAxis, bool invX, bool invY,
        GamepadButton left, GamepadButton right, GamepadButton up, GamepadButton down, out StickPosition pos)
    {
        float x = AxisValue(xAxis, invX);
        float y = AxisValue(yAxis, invY);

        float magnitude = MathF.Sqrt((x * x) + (y * y));
        float dz = _options.HidStickDeadzone;
        if (magnitude < dz)
        {
            pos = StickPosition.Zero;
            return;
        }

        float scaled = MathF.Min(1f, (magnitude - dz) / (1f - dz));
        pos = new StickPosition((x / magnitude) * scaled, (y / magnitude) * scaled);

        SetZone(values, right, pos.X > 0 ? pos.X : 0);
        SetZone(values, left, pos.X < 0 ? -pos.X : 0);
        SetZone(values, up, pos.Y > 0 ? pos.Y : 0);
        SetZone(values, down, pos.Y < 0 ? -pos.Y : 0);
    }

    /// <summary>Raw axis (0..1) → normalized [-1,1] about its layout center (default 0.5), optionally inverted.</summary>
    private float AxisValue(int? axis, bool invert)
    {
        if (axis is not int i || i < 0 || i >= _axes.Length) return 0f;
        double center = _layout?.CenterOf(i) ?? 0.5;
        float v = (float)((_axes[i] - center) * 2.0);
        if (invert) v = -v;
        return Math.Clamp(v, -1f, 1f);
    }

    /// <summary>
    /// Chooses the raw controller to read. If a preferred device id is set (the user
    /// picked one from the list because several are connected), match it; otherwise
    /// use the first. We deliberately do NOT filter out XInput-classified pads: some
    /// generic pads (e.g. a Stadia pad in generic mode) get mis-classified as WGI
    /// gamepads and would then be invisible to both sources. <see cref="InputManager"/>
    /// still prefers the XInput source when it is actually connected.
    /// </summary>
    private RawGameController? PickController()
    {
        string? pref = _preferredDeviceId;
        RawGameController? first = null;

        foreach (var c in RawGameController.RawGameControllers)
        {
            first ??= c;
            if (pref is null) return c;                 // no preference → first available
            if (BuildDeviceId(c) == pref) return c;     // exact match
        }

        // Preferred device isn't currently present → fall back to the first available.
        return first;
    }

    private static string SafeName(RawGameController c)
    {
        try { return string.IsNullOrWhiteSpace(c.DisplayName) ? "(unnamed HID controller)" : c.DisplayName; }
        catch { return "(HID controller)"; }
    }

    // ---- Diagnostics: enumerate everything WGI currently reports ----

    public double RawAxisValue(int i) => (i >= 0 && i < _axes.Length) ? _axes[i] : 0.0;
    public double RawAxisCenter(int i) => _layout?.CenterOf(i) ?? 0.5;

    /// <summary>Snapshot of every RawGameController the system currently reports.</summary>
    public static IReadOnlyList<HidControllerInfo> Enumerate()
    {
        var list = new List<HidControllerInfo>();
        try
        {
            int idx = 0;
            foreach (var c in RawGameController.RawGameControllers)
            {
                bool isWgiGamepad;
                try { isWgiGamepad = Gamepad.FromGameController(c) is not null; }
                catch { isWgiGamepad = false; }

                list.Add(new HidControllerInfo(
                    idx++, SafeName(c), c.HardwareVendorId, c.HardwareProductId,
                    c.ButtonCount, c.AxisCount, c.SwitchCount, isWgiGamepad));
            }
        }
        catch { /* WGI unavailable */ }
        return list;
    }

    private static string BuildDeviceId(RawGameController c)
    {
        ushort vid = c.HardwareVendorId;
        ushort pid = c.HardwareProductId;
        if (vid == 0 && pid == 0) return GamepadDeviceIds.Default;
        return $"hid-{vid:x4}{pid:x4}";
    }

    private static void SetZone(byte[] values, GamepadButton b, float magnitude)
    {
        if (magnitude <= 0f) { values[(int)b] = 0; return; }
        values[(int)b] = (byte)Math.Clamp(2 + (int)MathF.Round(magnitude * 253f), 2, 255);
    }

    private void EmitChanges(byte[] values, GamepadState state)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] != _previous[i])
            {
                ButtonChanged?.Invoke((GamepadButton)i, values[i], _previous[i]);
                _previous[i] = values[i];
            }
        }
        StateUpdated?.Invoke(state);
    }

    private void EmitChangesToZero()
    {
        for (int i = 0; i < _previous.Length; i++)
        {
            if (_previous[i] != 0)
            {
                ButtonChanged?.Invoke((GamepadButton)i, 0, _previous[i]);
                _previous[i] = 0;
            }
        }
    }
}
