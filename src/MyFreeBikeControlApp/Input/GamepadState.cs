namespace MyFreeBikeControlApp.Input;

/// <summary>Normalized analog stick position, each axis in the range [-1, 1].</summary>
public readonly record struct StickPosition(float X, float Y)
{
    public static readonly StickPosition Zero = new(0f, 0f);

    /// <summary>Euclidean magnitude of the deflection, clamped to [0, 1].</summary>
    public float Magnitude => MathF.Min(1f, MathF.Sqrt((X * X) + (Y * Y)));
}

/// <summary>
/// An immutable snapshot of a controller at one poll tick. Carries the OBC
/// "state" byte for every bindable <see cref="GamepadButton"/> (0 = released,
/// 1 = pressed, 2-255 = analog magnitude) plus the raw, deadzone-corrected
/// stick positions used to draw the live crosshairs (US-202).
/// </summary>
public sealed class GamepadState
{
    private readonly byte[] _values; // indexed by (int)GamepadButton

    public bool Connected { get; }
    public StickPosition LeftStick { get; }
    public StickPosition RightStick { get; }

    /// <summary>The packet number reported by XInput; unchanged means no input changed.</summary>
    public uint PacketNumber { get; }

    public GamepadState(byte[] values, bool connected, StickPosition left, StickPosition right, uint packetNumber)
    {
        _values = values;
        Connected = connected;
        LeftStick = left;
        RightStick = right;
        PacketNumber = packetNumber;
    }

    /// <summary>OBC state byte for a button: 0 released, 1 pressed, 2-255 analog.</summary>
    public byte this[GamepadButton button] => _values[(int)button];

    /// <summary>True when the button is active (state byte non-zero).</summary>
    public bool IsPressed(GamepadButton button) => _values[(int)button] != 0;

    public static GamepadState Disconnected { get; } =
        new(new byte[Enum.GetValues<GamepadButton>().Length], false, StickPosition.Zero, StickPosition.Zero, 0);

    internal byte[] RawValues => _values;
}
