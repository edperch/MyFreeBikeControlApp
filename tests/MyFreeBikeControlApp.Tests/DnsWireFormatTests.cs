using System.Net;
using MyFreeBikeControlApp.Obc;
using Xunit;

namespace MyFreeBikeControlApp.Tests;

public class DnsWireFormatTests
{
    [Fact]
    public void EncodeName_ProducesLengthPrefixedLabelsTerminatedByZero()
    {
        var bytes = DnsWireFormat.EncodeName("_tcp.local.");
        // "_tcp" (4) + "local" (5) + terminating 0
        Assert.Equal(4, bytes[0]);
        Assert.Equal((byte)'_', bytes[1]);
        Assert.Equal(5, bytes[5]); // length of "local"
        Assert.Equal(0, bytes[^1]);
    }

    [Fact]
    public void Parse_ReadsQuestionFromCraftedQuery()
    {
        // Header: id=0x1234, flags=0 (query), qd=1, others 0.
        var packet = new List<byte>
        {
            0x12, 0x34, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };
        packet.AddRange(DnsWireFormat.EncodeName(MdnsServiceInfo.ServiceType));
        packet.AddRange(new byte[] { 0x00, (byte)DnsRecordType.PTR }); // QTYPE = 12 (PTR)
        packet.AddRange(new byte[] { 0x00, 0x01 });              // QCLASS = IN

        var parsed = DnsWireFormat.Parse(packet.ToArray());
        Assert.NotNull(parsed);
        Assert.True(parsed!.IsQuery);
        var q = Assert.Single(parsed.Questions);
        Assert.Equal(MdnsServiceInfo.ServiceType.TrimEnd('.'), q.Name.TrimEnd('.'));
        Assert.Equal(DnsRecordType.PTR, q.Type);
    }

    [Fact]
    public void Parse_UnicastResponseBitDetected()
    {
        var packet = new List<byte>
        {
            0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };
        packet.AddRange(DnsWireFormat.EncodeName("host.local."));
        packet.AddRange(new byte[] { 0x00, (byte)DnsRecordType.A });
        packet.AddRange(new byte[] { 0x80, 0x01 }); // QU bit set + IN

        var parsed = DnsWireFormat.Parse(packet.ToArray());
        Assert.True(parsed!.Questions[0].WantsUnicast);
        Assert.Equal(DnsClass.IN, parsed.Questions[0].ClassValue);
    }

    [Fact]
    public void Parse_MalformedPacket_ReturnsNull()
    {
        Assert.Null(DnsWireFormat.Parse(new byte[] { 0x00, 0x01 }));
    }

    [Fact]
    public void ResponseBuilder_HeaderHasCorrectFlagsAndAnswerCount()
    {
        var packet = new DnsWireFormat.ResponseBuilder()
            .AddPtr(MdnsServiceInfo.ServiceType, 120, "OBC." + MdnsServiceInfo.ServiceType)
            .AddSrv("OBC." + MdnsServiceInfo.ServiceType, 120, 0, 0, 26499, "host.local.")
            .AddTxt("OBC." + MdnsServiceInfo.ServiceType, 120, new[] { "version=1", "id=abc" })
            .AddA("host.local.", 120, IPAddress.Parse("192.168.1.50"))
            .Build();

        // Flags at bytes 2..3 must be 0x8400 (QR=1, AA=1).
        Assert.Equal(0x84, packet[2]);
        Assert.Equal(0x00, packet[3]);
        // ANCOUNT at bytes 6..7 == 4.
        Assert.Equal(0x00, packet[6]);
        Assert.Equal(0x04, packet[7]);
    }
}
