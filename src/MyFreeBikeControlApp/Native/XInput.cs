using System.Runtime.InteropServices;

namespace MyFreeBikeControlApp.Native;

/// <summary>
/// Thin P/Invoke wrapper over <c>xinput1_4.dll</c> (the version shipped with
/// Windows 8 and later). No third-party wrapper such as SharpDX is used — this
/// keeps the project at zero external NuGet dependencies and avoids the extra
/// managed allocations those wrappers add on every poll.
/// </summary>
internal static partial class XInput
{
    /// <summary>ERROR_SUCCESS — the controller in this slot is connected.</summary>
    public const uint ErrorSuccess = 0x00000000;

    /// <summary>ERROR_DEVICE_NOT_CONNECTED — no controller in this slot.</summary>
    public const uint ErrorDeviceNotConnected = 0x0000048F; // 1167

    /// <summary>
    /// XInput exposes four user slots (0-3). Only slot 0 is polled today
    /// (see <c>Scope</c> in the README); this constant documents the ceiling
    /// for the not-yet-built multi-controller support and is deliberately kept
    /// even though nothing iterates the full range yet.
    /// </summary>
    public const uint MaxControllers = 4;

    /// <summary>
    /// Retrieves the current state of the controller in the given user slot.
    /// Returns <see cref="ErrorSuccess"/> when connected, otherwise
    /// <see cref="ErrorDeviceNotConnected"/> (or another Win32 error code).
    /// </summary>
    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    public static partial uint XInputGetState(uint dwUserIndex, out XInputStateNative pState);

    /// <summary>Native XINPUT_STATE. <c>PacketNumber</c> changes only when input changed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XInputStateNative
    {
        public uint PacketNumber;
        public XInputGamepadNative Gamepad;
    }

    /// <summary>Native XINPUT_GAMEPAD.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct XInputGamepadNative
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    /// <summary>Digital button bitmasks as defined by the XInput header.</summary>
    [Flags]
    public enum Buttons : ushort
    {
        None = 0x0000,
        DPadUp = 0x0001,
        DPadDown = 0x0002,
        DPadLeft = 0x0004,
        DPadRight = 0x0008,
        Start = 0x0010,
        Back = 0x0020,
        LeftThumb = 0x0040,
        RightThumb = 0x0080,
        LeftShoulder = 0x0100,
        RightShoulder = 0x0200,
        // 0x0400 / 0x0800 are the Guide button (undocumented) — not used.
        A = 0x1000,
        B = 0x2000,
        X = 0x4000,
        Y = 0x8000,
    }
}
