namespace MyFreeBikeControlApp.Input;

/// <summary>
/// Every individually bindable input on a controller: face buttons, shoulders,
/// the two analog triggers, menu buttons, stick clicks, the four D-pad
/// directions, and the eight analog stick-axis "zones" (a stick pushed far
/// enough in one direction). These are the granular identities the OBC action
/// mapping (US-203) binds to and the remap layer (US-205) translates.
/// </summary>
public enum GamepadButton
{
    None = 0,

    // Face buttons
    A,
    B,
    X,
    Y,

    // Shoulders (bumpers)
    LeftShoulder,   // L1 / LB
    RightShoulder,  // R1 / RB

    // Analog triggers (report a 0x02-0xFF analog value when bound to an analog action)
    LeftTrigger,    // L2 / LT
    RightTrigger,   // R2 / RT

    // Menu buttons
    Back,           // Select / Share
    Start,          // Options / Menu

    // Stick clicks (L3 / R3)
    LeftStickButton,
    RightStickButton,

    // D-pad directions
    DPadUp,
    DPadDown,
    DPadLeft,
    DPadRight,

    // Left stick axis zones
    LeftStickUp,
    LeftStickDown,
    LeftStickLeft,
    LeftStickRight,

    // Right stick axis zones
    RightStickUp,
    RightStickDown,
    RightStickLeft,
    RightStickRight,
}

/// <summary>
/// A coarse-grained physical control that the remap layer (US-205, US-208)
/// reasons about. A physical analog stick owns two zone pairs (its X and Y
/// axes); a trigger owns one. Digital controls own exactly one button.
/// </summary>
public enum PhysicalControl
{
    None = 0,

    // Digital physical controls
    A, B, X, Y,
    LeftShoulder, RightShoulder,
    Back, Start,
    LeftStickButton, RightStickButton,
    DPadUp, DPadDown, DPadLeft, DPadRight,

    // Analog physical controls (a whole stick or a whole trigger)
    LeftStick,
    RightStick,
    LeftTrigger,
    RightTrigger,
}

/// <summary>Static metadata / classification helpers for <see cref="GamepadButton"/>.</summary>
public static class GamepadButtons
{
    /// <summary>Short label drawn on the layout overlay (US-203) — e.g. "A", "L1", "LS←".</summary>
    public static string Label(this GamepadButton b) => b switch
    {
        GamepadButton.A => "A",
        GamepadButton.B => "B",
        GamepadButton.X => "X",
        GamepadButton.Y => "Y",
        GamepadButton.LeftShoulder => "L1",
        GamepadButton.RightShoulder => "R1",
        GamepadButton.LeftTrigger => "L2",
        GamepadButton.RightTrigger => "R2",
        GamepadButton.Back => "Select",
        GamepadButton.Start => "Start",
        GamepadButton.LeftStickButton => "L3",
        GamepadButton.RightStickButton => "R3",
        GamepadButton.DPadUp => "D-Up",
        GamepadButton.DPadDown => "D-Down",
        GamepadButton.DPadLeft => "D-Left",
        GamepadButton.DPadRight => "D-Right",
        GamepadButton.LeftStickUp => "LS↑",
        GamepadButton.LeftStickDown => "LS↓",
        GamepadButton.LeftStickLeft => "LS←",
        GamepadButton.LeftStickRight => "LS→",
        GamepadButton.RightStickUp => "RS↑",
        GamepadButton.RightStickDown => "RS↓",
        GamepadButton.RightStickLeft => "RS←",
        GamepadButton.RightStickRight => "RS→",
        _ => "?",
    };

    /// <summary>True for triggers and stick-axis zones, which carry an analog magnitude.</summary>
    public static bool IsAnalog(this GamepadButton b) => b switch
    {
        GamepadButton.LeftTrigger or GamepadButton.RightTrigger => true,
        GamepadButton.LeftStickUp or GamepadButton.LeftStickDown
            or GamepadButton.LeftStickLeft or GamepadButton.LeftStickRight => true,
        GamepadButton.RightStickUp or GamepadButton.RightStickDown
            or GamepadButton.RightStickLeft or GamepadButton.RightStickRight => true,
        _ => false,
    };

    /// <summary>The coarse physical control a bindable button belongs to (for remap grouping).</summary>
    public static PhysicalControl Physical(this GamepadButton b) => b switch
    {
        GamepadButton.A => PhysicalControl.A,
        GamepadButton.B => PhysicalControl.B,
        GamepadButton.X => PhysicalControl.X,
        GamepadButton.Y => PhysicalControl.Y,
        GamepadButton.LeftShoulder => PhysicalControl.LeftShoulder,
        GamepadButton.RightShoulder => PhysicalControl.RightShoulder,
        GamepadButton.Back => PhysicalControl.Back,
        GamepadButton.Start => PhysicalControl.Start,
        GamepadButton.LeftStickButton => PhysicalControl.LeftStickButton,
        GamepadButton.RightStickButton => PhysicalControl.RightStickButton,
        GamepadButton.DPadUp => PhysicalControl.DPadUp,
        GamepadButton.DPadDown => PhysicalControl.DPadDown,
        GamepadButton.DPadLeft => PhysicalControl.DPadLeft,
        GamepadButton.DPadRight => PhysicalControl.DPadRight,
        GamepadButton.LeftTrigger => PhysicalControl.LeftTrigger,
        GamepadButton.RightTrigger => PhysicalControl.RightTrigger,
        GamepadButton.LeftStickUp or GamepadButton.LeftStickDown
            or GamepadButton.LeftStickLeft or GamepadButton.LeftStickRight => PhysicalControl.LeftStick,
        GamepadButton.RightStickUp or GamepadButton.RightStickDown
            or GamepadButton.RightStickLeft or GamepadButton.RightStickRight => PhysicalControl.RightStick,
        _ => PhysicalControl.None,
    };

    /// <summary>True if the physical control is an analog stick or trigger (US-208 capture path).</summary>
    public static bool IsAnalog(this PhysicalControl c) => c is
        PhysicalControl.LeftStick or PhysicalControl.RightStick or
        PhysicalControl.LeftTrigger or PhysicalControl.RightTrigger;

    /// <summary>All bindable buttons, in a stable display order.</summary>
    public static readonly IReadOnlyList<GamepadButton> All =
        Enum.GetValues<GamepadButton>().Where(b => b != GamepadButton.None).ToArray();
}
