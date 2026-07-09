namespace MyFreeBikeControlApp.Input;

/// <summary>Diagnostic description of one raw HID controller reported by Windows.Gaming.Input.</summary>
public readonly record struct HidControllerInfo(
    int Index,
    string Name,
    ushort VendorId,
    ushort ProductId,
    int ButtonCount,
    int AxisCount,
    int SwitchCount,
    bool IsWgiGamepad)
{
    public string VidPid => $"{VendorId:x4}:{ProductId:x4}";

    /// <summary>Stable id matching <see cref="HidGamepadPoller"/>'s device id (keys the remap layout).</summary>
    public string DeviceId => (VendorId == 0 && ProductId == 0)
        ? GamepadDeviceIds.Default
        : $"hid-{VendorId:x4}{ProductId:x4}";

    /// <summary>Compact label for the device-picker dropdown.</summary>
    public string Display =>
        $"{Name} ({VidPid}) — {(IsWgiGamepad ? "XInput-style" : "generic")}, {ButtonCount} btn / {AxisCount} ax";

    public override string ToString()
        => $"[{Index}] {Name}  VID:PID={VidPid}  buttons={ButtonCount} axes={AxisCount} " +
           $"switches={SwitchCount}  {(IsWgiGamepad ? "WGI-Gamepad(XInput-style)" : "generic-HID")}";
}
