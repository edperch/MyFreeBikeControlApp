using System.IO;
using System.Text;
using MyFreeBikeControlApp.Obc;
using Xunit;

namespace MyFreeBikeControlApp.Tests;

/// <summary>
/// Verifies the binary wire format against the exact byte examples in
/// Resources/MDNS.md / BLE.md. These are the highest-stakes bytes in the app,
/// so each spec example is a test.
/// </summary>
public class ObcMessageTests
{
    [Fact]
    public void ButtonState_SingleAction_MatchesSpecExample()
    {
        // Spec: "Single button press (button 0x01 pressed)" => [0x01, 0x01, 0x01]
        var bytes = ObcMessage.BuildButtonState(0x01, ObcState.Pressed);
        Assert.Equal(new byte[] { 0x01, 0x01, 0x01 }, bytes);
    }

    [Fact]
    public void ButtonState_MultipleButtons_MatchesSpecExample()
    {
        // Spec: button 0x01 pressed, button 0x02 released => [0x01, 0x01, 0x01, 0x02, 0x00]
        var bytes = ObcMessage.BuildButtonState(new (byte, byte)[]
        {
            (0x01, ObcState.Pressed),
            (0x02, ObcState.Released),
        });
        Assert.Equal(new byte[] { 0x01, 0x01, 0x01, 0x02, 0x00 }, bytes);
    }

    [Fact]
    public void ButtonState_Analog_MatchesSpecExample()
    {
        // Spec: analog input (button 0x10 at 50% = 0x80) => [0x01, 0x10, 0x80]
        var bytes = ObcMessage.BuildButtonState(0x10, 0x80);
        Assert.Equal(new byte[] { 0x01, 0x10, 0x80 }, bytes);
    }

    [Fact]
    public void MultipleActionsPerButton_MatchesSpecExample()
    {
        // Spec: Shift Up + ERG Up + Select => [0x01, 0x01, 0x01, 0x30, 0x01, 0x14, 0x01]
        var bytes = ObcMessage.BuildButtonState(new (byte, byte)[]
        {
            (0x01, 0x01), (0x30, 0x01), (0x14, 0x01),
        });
        Assert.Equal(new byte[] { 0x01, 0x01, 0x01, 0x30, 0x01, 0x14, 0x01 }, bytes);
    }

    [Fact]
    public void DeviceStatus_MatchesSpecExamples()
    {
        // 85% battery, connected => [0x02, 0x55, 0x01]
        Assert.Equal(new byte[] { 0x02, 0x55, 0x01 }, ObcMessage.BuildDeviceStatus(0x55, connected: true));
        // no battery monitoring, connected => [0x02, 0xFF, 0x01]
        Assert.Equal(new byte[] { 0x02, ObcMessage.NoBattery, 0x01 },
            ObcMessage.BuildDeviceStatus(ObcMessage.NoBattery, connected: true));
    }

    [Fact]
    public void ReadInbound_Haptic_ParsesFourByteCommand()
    {
        // [0x03, 0x02, 0x14, 0x80] = Double pulse, 200ms, intensity 128
        using var ms = new MemoryStream(new byte[] { 0x03, 0x02, 0x14, 0x80 });
        var msg = ObcMessage.ReadInbound(ms);
        var haptic = Assert.IsType<InboundMessage.Haptic>(msg);
        Assert.Equal(new HapticCommand(0x02, 0x14, 0x80), haptic.Command);
    }

    [Fact]
    public void ReadInbound_AppInfo_ParsesSpecExample()
    {
        // [0x04,0x01,0x05,'z','w','i','f','t',0x06,'1','.','5','2','.','0',0x04,0x01,0x02,0x10,0x14]
        var data = new List<byte> { 0x04, 0x01, 0x05 };
        data.AddRange(Encoding.UTF8.GetBytes("zwift"));
        data.Add(0x06);
        data.AddRange(Encoding.UTF8.GetBytes("1.52.0"));
        data.Add(0x04);
        data.AddRange(new byte[] { 0x01, 0x02, 0x10, 0x14 });

        using var ms = new MemoryStream(data.ToArray());
        var msg = ObcMessage.ReadInbound(ms);
        var info = Assert.IsType<InboundMessage.Info>(msg);
        Assert.Equal("zwift", info.AppInfo.AppId);
        Assert.Equal("1.52.0", info.AppInfo.AppVersion);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x10, 0x14 }, info.AppInfo.SupportedButtons);
        Assert.False(info.AppInfo.SupportsAll);
    }

    [Fact]
    public void ReadInbound_AppInfo_ZeroButtons_MeansSupportsAll()
    {
        var data = new List<byte> { 0x04, 0x01, 0x00, /*app id len 0*/ 0x00, /*ver len 0*/ 0x00 /*count*/ };
        using var ms = new MemoryStream(data.ToArray());
        var info = Assert.IsType<InboundMessage.Info>(ObcMessage.ReadInbound(ms));
        Assert.True(info.AppInfo.SupportsAll);
    }

    [Fact]
    public void ReadInbound_UnknownType_IsSurfaced()
    {
        using var ms = new MemoryStream(new byte[] { 0x7F });
        Assert.IsType<InboundMessage.Unknown>(ObcMessage.ReadInbound(ms));
    }

    [Fact]
    public void ReadInbound_EmptyStream_ReturnsNull()
    {
        using var ms = new MemoryStream(Array.Empty<byte>());
        Assert.Null(ObcMessage.ReadInbound(ms));
    }
}
