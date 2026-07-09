using System.IO;
using System.Text;

namespace MyFreeBikeControlApp.Obc;

/// <summary>OpenBikeControl binary message type prefixes (shared by BLE and mDNS/TCP).</summary>
public static class ObcMessageType
{
    public const byte ButtonState = 0x01;
    public const byte DeviceStatus = 0x02;
    public const byte HapticFeedback = 0x03;
    public const byte AppInfo = 0x04;
}

/// <summary>OBC state byte values for a single button entry.</summary>
public static class ObcState
{
    public const byte Released = 0x00;
    public const byte Pressed = 0x01;
    // 0x02-0xFF = analog magnitude (0x02 = minimum, 0xFF = maximum).
}

/// <summary>A haptic feedback command received from the app (message type 0x03).</summary>
public readonly record struct HapticCommand(byte Pattern, byte Duration, byte Intensity);

/// <summary>App identity/capabilities received from the app (message type 0x04).</summary>
public sealed record AppInfo(byte Version, string AppId, string AppVersion, IReadOnlyList<byte> SupportedButtons)
{
    /// <summary>Per spec, a button count of 0 means "supports all buttons".</summary>
    public bool SupportsAll => SupportedButtons.Count == 0;
}

/// <summary>Result of reading one inbound message from a client stream.</summary>
public abstract record InboundMessage
{
    public sealed record Haptic(HapticCommand Command) : InboundMessage;
    public sealed record Info(AppInfo AppInfo) : InboundMessage;
    /// <summary>An unexpected or unparseable type byte; the caller should close the connection.</summary>
    public sealed record Unknown(byte Type) : InboundMessage;
}

/// <summary>
/// Builds outbound OBC messages and parses inbound ones, exactly per
/// Resources/PROTOCOL.md / MDNS.md / BLE.md. The wire format is identical
/// across transports, so this single implementation serves the TCP path.
/// </summary>
public static class ObcMessage
{
    /// <summary>
    /// Builds a button-state message (0x01) from one or more (buttonId, state) pairs:
    /// <c>[0x01, id1, state1, id2, state2, ...]</c>. Sending multiple actions for a
    /// single physical press (per PROTOCOL.md "Multiple Actions Per Button") is just
    /// a longer list of pairs.
    /// </summary>
    public static byte[] BuildButtonState(IReadOnlyList<(byte Id, byte State)> pairs)
    {
        var buffer = new byte[1 + (pairs.Count * 2)];
        buffer[0] = ObcMessageType.ButtonState;
        int i = 1;
        foreach (var (id, state) in pairs)
        {
            buffer[i++] = id;
            buffer[i++] = state;
        }
        return buffer;
    }

    /// <summary>Convenience: a single-action button-state message, e.g. <c>[0x01, 0x01, 0x01]</c>.</summary>
    public static byte[] BuildButtonState(byte id, byte state)
        => new[] { ObcMessageType.ButtonState, id, state };

    /// <summary>Builds a device-status message (0x02): <c>[0x02, battery, connected]</c>.</summary>
    public static byte[] BuildDeviceStatus(byte battery, bool connected)
        => new[] { ObcMessageType.DeviceStatus, battery, connected ? (byte)0x01 : (byte)0x00 };

    /// <summary>Battery byte for a device with no battery (mains/USB powered): 0xFF.</summary>
    public const byte NoBattery = 0xFF;

    /// <summary>
    /// Reads a single inbound message from a stream. Only haptic (0x03, fixed 4 bytes)
    /// and app-info (0x04, self-delimiting) are expected from an app; both are parsed
    /// deterministically. Any other type is surfaced as <see cref="InboundMessage.Unknown"/>.
    /// Returns null on end-of-stream.
    /// </summary>
    public static InboundMessage? ReadInbound(Stream stream)
    {
        int typeByte = stream.ReadByte();
        if (typeByte < 0) return null; // connection closed

        switch ((byte)typeByte)
        {
            case ObcMessageType.HapticFeedback:
            {
                Span<byte> b = stackalloc byte[3];
                if (!ReadExact(stream, b)) return null;
                return new InboundMessage.Haptic(new HapticCommand(b[0], b[1], b[2]));
            }
            case ObcMessageType.AppInfo:
            {
                return ReadAppInfo(stream);
            }
            default:
                return new InboundMessage.Unknown((byte)typeByte);
        }
    }

    private static InboundMessage? ReadAppInfo(Stream stream)
    {
        int version = stream.ReadByte();
        if (version < 0) return null;

        int idLen = stream.ReadByte();
        if (idLen < 0) return null;
        var idBytes = new byte[idLen];
        if (!ReadExact(stream, idBytes)) return null;

        int verLen = stream.ReadByte();
        if (verLen < 0) return null;
        var verBytes = new byte[verLen];
        if (!ReadExact(stream, verBytes)) return null;

        int count = stream.ReadByte();
        if (count < 0) return null;
        var buttons = new byte[count];
        if (!ReadExact(stream, buttons)) return null;

        var info = new AppInfo(
            (byte)version,
            Encoding.UTF8.GetString(idBytes),
            Encoding.UTF8.GetString(verBytes),
            buttons);
        return new InboundMessage.Info(info);
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = stream.Read(buffer[read..]);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }
}
