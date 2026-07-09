using MyFreeBikeControlApp.Input;

namespace MyFreeBikeControlApp.Config;

/// <summary>
/// A per-device <b>raw</b> HID layout: which raw button index maps to which
/// on-screen identity, and which raw axis indices drive each stick (with
/// inversion). Generic HID pads report their controls in an arbitrary order and
/// often have more buttons/axes than a standard gamepad, so — unlike XInput —
/// the fix has to happen at the raw index level. This is what the HID Remap flow
/// edits (US-207/208), keyed by VID/PID (US-210).
///
/// Axis rest centers are NOT stored here; the poller re-samples them each time a
/// controller connects (sticks are assumed centered at connect), which makes a
/// non-0.5 resting axis stop producing phantom deflection.
/// </summary>
public sealed class HidDeviceLayout
{
    public string DeviceId { get; set; } = "";

    /// <summary>Raw button index → on-screen bindable identity.</summary>
    public Dictionary<int, GamepadButton> Buttons { get; set; } = new();

    /// <summary>Raw switch (hat) index used for the D-pad, or null if the pad has no hat.</summary>
    public int? HatIndex { get; set; } = 0;

    // Raw axis indices assigned to each stick component (null = unmapped).
    public int? LeftXAxis { get; set; }
    public int? LeftYAxis { get; set; }
    public int? RightXAxis { get; set; }
    public int? RightYAxis { get; set; }

    public bool InvertLeftX { get; set; }
    public bool InvertLeftY { get; set; }
    public bool InvertRightX { get; set; }
    public bool InvertRightY { get; set; }

    /// <summary>
    /// Per-axis rest center (0..1). Absent axes default to 0.5 (the HID standard for a
    /// signed stick). A center is recorded during calibration so pads whose sticks
    /// idle at something other than 0.5 are handled without relying on sampling a
    /// cold device (which may report 0 until first touched).
    /// </summary>
    public Dictionary<int, double> AxisCenters { get; set; } = new();

    /// <summary>The rest center for a raw axis, defaulting to 0.5 when not calibrated.</summary>
    public double CenterOf(int rawAxis) => AxisCenters.TryGetValue(rawAxis, out var c) ? c : 0.5;

    /// <summary>
    /// Best-effort default: standard DirectInput button order, left stick on axes
    /// 0/1 (near-universal), and the right stick left UNMAPPED — its axis indices
    /// vary wildly between pads, so leaving it unmapped avoids a phantom
    /// deflection and the user calibrates it with one Remap gesture.
    /// </summary>
    public static HidDeviceLayout CreateDefault(string deviceId)
    {
        var layout = new HidDeviceLayout { DeviceId = deviceId };

        GamepadButton[] order =
        {
            GamepadButton.A, GamepadButton.B, GamepadButton.X, GamepadButton.Y,
            GamepadButton.LeftShoulder, GamepadButton.RightShoulder,
            GamepadButton.LeftTrigger, GamepadButton.RightTrigger,
            GamepadButton.Back, GamepadButton.Start,
            GamepadButton.LeftStickButton, GamepadButton.RightStickButton,
        };
        for (int i = 0; i < order.Length; i++)
            layout.Buttons[i] = order[i];

        layout.LeftXAxis = 0;
        layout.LeftYAxis = 1;
        layout.InvertLeftY = true; // raw Y increases downward; we want "up" positive
        // Right stick intentionally unmapped until calibrated.

        return layout;
    }

    // ------------------------------------------------------------- Mutations

    /// <summary>Binds a raw button index to an on-screen identity, one-to-one (US-207).</summary>
    public void SetButton(int rawIndex, GamepadButton onscreen)
    {
        // Clear any other raw button currently driving this on-screen identity.
        foreach (var other in Buttons.Where(kv => kv.Value == onscreen && kv.Key != rawIndex)
                                     .Select(kv => kv.Key).ToList())
            Buttons.Remove(other);

        Buttons[rawIndex] = onscreen;
    }

    /// <summary>Assigns one axis of a stick (US-208), replacing any prior assignment for that slot.</summary>
    public void SetStickAxis(PhysicalControl stick, bool isX, int rawAxis, bool invert, double center)
    {
        switch (stick)
        {
            case PhysicalControl.LeftStick when isX: LeftXAxis = rawAxis; InvertLeftX = invert; break;
            case PhysicalControl.LeftStick: LeftYAxis = rawAxis; InvertLeftY = invert; break;
            case PhysicalControl.RightStick when isX: RightXAxis = rawAxis; InvertRightX = invert; break;
            case PhysicalControl.RightStick: RightYAxis = rawAxis; InvertRightY = invert; break;
        }
        AxisCenters[rawAxis] = center; // learned rest position for this axis
    }

    /// <summary>Removes any mapping that drives the given on-screen control (US-209).</summary>
    public void Unbind(GamepadButton onscreen)
    {
        foreach (var raw in Buttons.Where(kv => kv.Value == onscreen).Select(kv => kv.Key).ToList())
            Buttons.Remove(raw);

        switch (onscreen)
        {
            case GamepadButton.LeftStickLeft or GamepadButton.LeftStickRight:
                LeftXAxis = null; break;
            case GamepadButton.LeftStickUp or GamepadButton.LeftStickDown:
                LeftYAxis = null; break;
            case GamepadButton.RightStickLeft or GamepadButton.RightStickRight:
                RightXAxis = null; break;
            case GamepadButton.RightStickUp or GamepadButton.RightStickDown:
                RightYAxis = null; break;
        }
    }

    /// <summary>The set of on-screen controls this layout currently drives (for the grayed-out UI, US-209).</summary>
    public HashSet<GamepadButton> DrivenOnscreen()
    {
        var driven = new HashSet<GamepadButton>(Buttons.Values);

        if (LeftXAxis is not null) { driven.Add(GamepadButton.LeftStickLeft); driven.Add(GamepadButton.LeftStickRight); }
        if (LeftYAxis is not null) { driven.Add(GamepadButton.LeftStickUp); driven.Add(GamepadButton.LeftStickDown); }
        if (RightXAxis is not null) { driven.Add(GamepadButton.RightStickLeft); driven.Add(GamepadButton.RightStickRight); }
        if (RightYAxis is not null) { driven.Add(GamepadButton.RightStickUp); driven.Add(GamepadButton.RightStickDown); }

        if (HatIndex is not null)
        {
            driven.Add(GamepadButton.DPadUp); driven.Add(GamepadButton.DPadDown);
            driven.Add(GamepadButton.DPadLeft); driven.Add(GamepadButton.DPadRight);
        }
        return driven;
    }
}
