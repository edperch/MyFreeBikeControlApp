namespace MyFreeBikeControlApp.Input;

/// <summary>Which input source the manager may select.</summary>
public enum InputSourceMode
{
    /// <summary>Prefer XInput when connected, else use HID (default).</summary>
    Auto,
    /// <summary>Only ever use the XInput source.</summary>
    XInputOnly,
    /// <summary>Only ever use the generic-HID source (forces the HID path for debugging/odd pads).</summary>
    HidOnly,
}

/// <summary>
/// Aggregates the XInput and generic-HID input sources behind one
/// <see cref="IGamepadPoller"/>. Both poll continuously; whichever has a
/// controller connected becomes the active source (XInput is preferred when both
/// happen to be present). Consumers — the bridge engine and config UI — see a
/// single, seamless input surface and never need to know which backend a given
/// controller uses.
/// </summary>
public sealed class InputManager : IGamepadPoller
{
    private readonly GamepadPoller _xinput;
    private readonly HidGamepadPoller _hid;
    private readonly object _sync = new();

    private IGamepadPoller? _active;
    private InputSourceMode _preference = InputSourceMode.Auto;

    public event Action<GamepadButton, byte, byte>? ButtonChanged;
    public event Action<bool>? ConnectionChanged;
    public event Action<GamepadState>? StateUpdated;
    public event Action<string>? DeviceChanged;

    public InputManager(PollerOptions? options = null)
    {
        _xinput = new GamepadPoller(options);
        _hid = new HidGamepadPoller(options);

        Wire(_xinput);
        Wire(_hid);
    }

    public GamepadState CurrentState => _active?.CurrentState ?? GamepadState.Disconnected;
    public bool IsConnected => _active is not null;
    public string DeviceId => _active?.DeviceId ?? GamepadDeviceIds.Default;

    /// <summary>The generic-HID source, exposed so the config UI can calibrate its raw layout.</summary>
    public HidGamepadPoller Hid => _hid;

    /// <summary>True when the active controller is a generic HID device (uses raw-layout remap).</summary>
    public bool ActiveIsHid => ReferenceEquals(_active, _hid);

    /// <summary>True when an XInput controller is present on slot 0.</summary>
    public bool XInputConnected => _xinput.IsConnected;

    /// <summary>True when the HID source currently has a controller.</summary>
    public bool HidConnected => _hid.IsConnected;

    /// <summary>Manual source selection. Setting it re-selects the active source immediately.</summary>
    public InputSourceMode Preference
    {
        get => _preference;
        set
        {
            _preference = value;
            RecomputeActive();
        }
    }

    public void Start()
    {
        _xinput.Start();
        _hid.Start();
    }

    public void Stop()
    {
        _xinput.Stop();
        _hid.Stop();
    }

    public void Dispose()
    {
        _xinput.Dispose();
        _hid.Dispose();
    }

    private void Wire(IGamepadPoller source)
    {
        source.ButtonChanged += (b, n, o) =>
        {
            if (ReferenceEquals(_active, source)) ButtonChanged?.Invoke(b, n, o);
        };
        source.StateUpdated += s =>
        {
            if (ReferenceEquals(_active, source)) StateUpdated?.Invoke(s);
        };
        source.DeviceChanged += id =>
        {
            if (ReferenceEquals(_active, source)) DeviceChanged?.Invoke(id);
        };
        source.ConnectionChanged += _ => RecomputeActive();
    }

    /// <summary>Re-selects the active source, preferring XInput, and notifies consumers on change.</summary>
    private void RecomputeActive()
    {
        lock (_sync)
        {
            IGamepadPoller? next = _preference switch
            {
                InputSourceMode.XInputOnly => _xinput.IsConnected ? _xinput : null,
                InputSourceMode.HidOnly => _hid.IsConnected ? _hid : null,
                _ => _xinput.IsConnected ? _xinput : _hid.IsConnected ? _hid : null,
            };

            if (ReferenceEquals(next, _active)) return;

            _active = next;

            if (next is null)
            {
                ConnectionChanged?.Invoke(false);
            }
            else
            {
                ConnectionChanged?.Invoke(true);
                DeviceChanged?.Invoke(next.DeviceId);
            }
        }
    }
}
