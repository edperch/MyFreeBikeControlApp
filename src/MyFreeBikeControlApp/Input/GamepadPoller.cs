using System.Diagnostics;
using MyFreeBikeControlApp.Native;

namespace MyFreeBikeControlApp.Input;

/// <summary>Tunable thresholds for the poller. Defaults follow the XInput reference values.</summary>
public sealed class PollerOptions
{
    /// <summary>Left-stick radial deadzone (raw units, 0-32767). XInput default 7849.</summary>
    public short LeftStickDeadzone { get; set; } = 7849;

    /// <summary>Right-stick radial deadzone (raw units, 0-32767). XInput default 8689.</summary>
    public short RightStickDeadzone { get; set; } = 8689;

    /// <summary>Trigger activation threshold (0-255). XInput default 30.</summary>
    public byte TriggerThreshold { get; set; } = 30;

    /// <summary>Target poll frequency in Hz. README requires >=90Hz; floor is 60Hz.</summary>
    public int PollHz { get; set; } = 90;

    /// <summary>Normalized radial deadzone for HID stick axes (0-1). Used by the generic-HID source.</summary>
    public float HidStickDeadzone { get; set; } = 0.15f;
}

/// <summary>
/// Polls XInput user slot 0 on a dedicated background thread at >=90Hz (US-101).
/// Non-blocking relative to the UI and network threads: it only raises change
/// events and swaps an immutable <see cref="CurrentState"/> reference. A
/// disconnected controller degrades gracefully and keeps polling for reconnect
/// without throwing.
/// </summary>
public sealed class GamepadPoller : IGamepadPoller
{
    private readonly PollerOptions _options;
    private readonly int _valueCount = Enum.GetValues<GamepadButton>().Length;

    private Thread? _thread;
    private volatile bool _running;
    private byte[] _previous;

    /// <summary>The most recent snapshot. Read freely from any thread (reference swap is atomic).</summary>
    public GamepadState CurrentState { get; private set; } = GamepadState.Disconnected;

    /// <summary>Raised when a bindable button's OBC state byte changes: (button, newValue, oldValue).</summary>
    public event Action<GamepadButton, byte, byte>? ButtonChanged;

    /// <summary>Raised when the controller connects (true) or disconnects (false).</summary>
    public event Action<bool>? ConnectionChanged;

    /// <summary>Raised once per poll that produced any change; carries the fresh snapshot.</summary>
    public event Action<GamepadState>? StateUpdated;

    /// <summary>Raised when the device becomes available (XInput can't identify a VID/PID, so id is "default").</summary>
    public event Action<string>? DeviceChanged;

    public GamepadPoller(PollerOptions? options = null)
    {
        _options = options ?? new PollerOptions();
        _previous = new byte[_valueCount];
    }

    public bool IsConnected => CurrentState.Connected;

    /// <summary>XInput cannot uniquely identify a controller, so it uses the shared default profile (US-210).</summary>
    public string DeviceId => GamepadDeviceIds.Default;

    /// <summary>One-shot probe of whether XInput slot 0 currently has a controller (diagnostics).</summary>
    public static bool ProbeSlot0Connected()
    {
        try { return XInput.XInputGetState(0, out _) == XInput.ErrorSuccess; }
        catch { return false; }
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "GamepadPoller",
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(500);
        _thread = null;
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
                bool connected = Poll(out var state);
                if (connected != wasConnected)
                {
                    wasConnected = connected;
                    ConnectionChanged?.Invoke(connected);
                    if (connected) DeviceChanged?.Invoke(DeviceId);
                }
            }
            catch
            {
                // A transient P/Invoke failure must never take down the thread.
                // Treat it as a momentary disconnect and keep polling.
                if (wasConnected)
                {
                    wasConnected = false;
                    ConnectionChanged?.Invoke(false);
                }
            }

            double elapsed = sw.ElapsedMilliseconds - tickStart;
            int sleep = (int)Math.Floor(periodMs - elapsed);
            if (sleep > 0) Thread.Sleep(sleep);
        }
    }

    private bool Poll(out GamepadState state)
    {
        uint result = XInput.XInputGetState(0, out var native);
        if (result != XInput.ErrorSuccess)
        {
            state = GamepadState.Disconnected;
            if (CurrentState.Connected)
            {
                // Transition to disconnected: clear all held buttons so downstream
                // sees releases rather than a stuck press.
                EmitChangesToZero();
                CurrentState = state;
            }
            return false;
        }

        var values = new byte[_valueCount];
        var gp = native.Gamepad;

        // --- Digital buttons ---
        SetDigital(values, GamepadButton.A, gp.Buttons, XInput.Buttons.A);
        SetDigital(values, GamepadButton.B, gp.Buttons, XInput.Buttons.B);
        SetDigital(values, GamepadButton.X, gp.Buttons, XInput.Buttons.X);
        SetDigital(values, GamepadButton.Y, gp.Buttons, XInput.Buttons.Y);
        SetDigital(values, GamepadButton.LeftShoulder, gp.Buttons, XInput.Buttons.LeftShoulder);
        SetDigital(values, GamepadButton.RightShoulder, gp.Buttons, XInput.Buttons.RightShoulder);
        SetDigital(values, GamepadButton.Back, gp.Buttons, XInput.Buttons.Back);
        SetDigital(values, GamepadButton.Start, gp.Buttons, XInput.Buttons.Start);
        SetDigital(values, GamepadButton.LeftStickButton, gp.Buttons, XInput.Buttons.LeftThumb);
        SetDigital(values, GamepadButton.RightStickButton, gp.Buttons, XInput.Buttons.RightThumb);
        SetDigital(values, GamepadButton.DPadUp, gp.Buttons, XInput.Buttons.DPadUp);
        SetDigital(values, GamepadButton.DPadDown, gp.Buttons, XInput.Buttons.DPadDown);
        SetDigital(values, GamepadButton.DPadLeft, gp.Buttons, XInput.Buttons.DPadLeft);
        SetDigital(values, GamepadButton.DPadRight, gp.Buttons, XInput.Buttons.DPadRight);

        // --- Triggers (analog) ---
        values[(int)GamepadButton.LeftTrigger] = ScaleTrigger(gp.LeftTrigger);
        values[(int)GamepadButton.RightTrigger] = ScaleTrigger(gp.RightTrigger);

        // --- Sticks: radial deadzone, then split into per-direction zones ---
        var left = ApplyRadialDeadzone(gp.ThumbLX, gp.ThumbLY, _options.LeftStickDeadzone);
        var right = ApplyRadialDeadzone(gp.ThumbRX, gp.ThumbRY, _options.RightStickDeadzone);

        SetZone(values, GamepadButton.LeftStickRight, left.X > 0 ? left.X : 0);
        SetZone(values, GamepadButton.LeftStickLeft, left.X < 0 ? -left.X : 0);
        SetZone(values, GamepadButton.LeftStickUp, left.Y > 0 ? left.Y : 0);
        SetZone(values, GamepadButton.LeftStickDown, left.Y < 0 ? -left.Y : 0);
        SetZone(values, GamepadButton.RightStickRight, right.X > 0 ? right.X : 0);
        SetZone(values, GamepadButton.RightStickLeft, right.X < 0 ? -right.X : 0);
        SetZone(values, GamepadButton.RightStickUp, right.Y > 0 ? right.Y : 0);
        SetZone(values, GamepadButton.RightStickDown, right.Y < 0 ? -right.Y : 0);

        state = new GamepadState(values, true, left, right, native.PacketNumber);

        // Emit per-button changes vs the previous snapshot.
        EmitChanges(values);
        CurrentState = state;
        return true;
    }

    private static void SetDigital(byte[] values, GamepadButton b, ushort raw, XInput.Buttons mask)
        => values[(int)b] = (raw & (ushort)mask) != 0 ? (byte)1 : (byte)0;

    private byte ScaleTrigger(byte raw)
    {
        if (raw < _options.TriggerThreshold) return 0;
        // Map [threshold..255] onto the OBC analog range [2..255].
        float t = (raw - _options.TriggerThreshold) / (float)(255 - _options.TriggerThreshold);
        return (byte)Math.Clamp(2 + (int)MathF.Round(t * 253f), 2, 255);
    }

    private static void SetZone(byte[] values, GamepadButton b, float magnitude)
    {
        if (magnitude <= 0f) { values[(int)b] = 0; return; }
        values[(int)b] = (byte)Math.Clamp(2 + (int)MathF.Round(magnitude * 253f), 2, 255);
    }

    /// <summary>Standard radial deadzone; returns a normalized position in [-1, 1] per axis.</summary>
    private static StickPosition ApplyRadialDeadzone(short x, short y, short deadzone)
    {
        float fx = x;
        float fy = y;
        float magnitude = MathF.Sqrt((fx * fx) + (fy * fy));
        if (magnitude < deadzone) return StickPosition.Zero;

        // Rescale so that the edge of the deadzone maps to 0 and full deflection to 1.
        float max = 32767f;
        float normalized = MathF.Min(1f, (magnitude - deadzone) / (max - deadzone));
        float nx = (fx / magnitude) * normalized;
        float ny = (fy / magnitude) * normalized;
        return new StickPosition(nx, ny);
    }

    private void EmitChanges(byte[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] != _previous[i])
            {
                ButtonChanged?.Invoke((GamepadButton)i, values[i], _previous[i]);
                _previous[i] = values[i];
            }
        }
        StateUpdated?.Invoke(CurrentState);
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
