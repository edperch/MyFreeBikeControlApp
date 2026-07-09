namespace MyFreeBikeControlApp.Input;

/// <summary>
/// Common surface for an input source (XInput or generic HID). The bridge and
/// config UI talk to this, so either backend — or an aggregator that switches
/// between them — can drive the app transparently.
/// </summary>
public interface IGamepadPoller : IDisposable
{
    /// <summary>Raised when a bindable button's OBC state byte changes: (button, newValue, oldValue).</summary>
    event Action<GamepadButton, byte, byte>? ButtonChanged;

    /// <summary>Raised when the active controller connects (true) or disconnects (false).</summary>
    event Action<bool>? ConnectionChanged;

    /// <summary>Raised each poll that produced a change; carries the fresh snapshot.</summary>
    event Action<GamepadState>? StateUpdated;

    /// <summary>Raised when the active device identity changes (source switch / (re)connect).</summary>
    event Action<string>? DeviceChanged;

    /// <summary>The most recent snapshot. Safe to read from any thread.</summary>
    GamepadState CurrentState { get; }

    /// <summary>True when a controller is currently connected on this source.</summary>
    bool IsConnected { get; }

    /// <summary>Stable identity for the active device (VID/PID for HID, or "default").</summary>
    string DeviceId { get; }

    void Start();
    void Stop();
}

/// <summary>Well-known device-id constants.</summary>
public static class GamepadDeviceIds
{
    /// <summary>Shared fallback profile id (US-210), used for XInput and unidentifiable devices.</summary>
    public const string Default = "default";
}
