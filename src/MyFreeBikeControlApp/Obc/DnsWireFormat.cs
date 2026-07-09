using System.IO;
using System.Net;
using System.Text;

namespace MyFreeBikeControlApp.Obc;

/// <summary>DNS record type codes used by the mDNS responder.</summary>
public static class DnsRecordType
{
    public const ushort A = 1;
    public const ushort PTR = 12;
    public const ushort TXT = 16;
    public const ushort AAAA = 28;
    public const ushort SRV = 33;
    public const ushort ANY = 255;
}

/// <summary>DNS class values. mDNS overloads the top bit as the cache-flush / unicast-response flag.</summary>
public static class DnsClass
{
    public const ushort IN = 1;
    public const ushort CacheFlush = 0x8000; // top bit of the CLASS field in answers
    public const ushort UnicastResponse = 0x8000; // top bit of the CLASS field in questions (QU)
    public const ushort Mask = 0x7FFF;
}

/// <summary>A single parsed question from an incoming mDNS query.</summary>
public readonly record struct DnsQuestion(string Name, ushort Type, ushort Class)
{
    /// <summary>True if the querier requested a unicast response (QU bit set).</summary>
    public bool WantsUnicast => (Class & DnsClass.UnicastResponse) != 0;

    public ushort ClassValue => (ushort)(Class & DnsClass.Mask);
}

/// <summary>Header + questions parsed from an incoming DNS/mDNS packet.</summary>
public sealed record ParsedDnsMessage(ushort Id, ushort Flags, IReadOnlyList<DnsQuestion> Questions)
{
    /// <summary>True for a query (QR bit clear); mDNS responders act only on queries.</summary>
    public bool IsQuery => (Flags & 0x8000) == 0;
}

/// <summary>
/// A minimal, allocation-light DNS message reader/writer — just enough of RFC 1035 /
/// RFC 6762 to parse incoming mDNS questions and emit PTR/SRV/TXT/A answer records.
/// Name compression is honored on read; writes are emitted uncompressed (valid DNS,
/// and simpler to keep correct).
/// </summary>
public static class DnsWireFormat
{
    // ---------------------------------------------------------------- Parsing

    /// <summary>Parses header + questions. Returns null if the packet is malformed/truncated.</summary>
    public static ParsedDnsMessage? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length < 12) return null;
            ushort id = ReadU16(data, 0);
            ushort flags = ReadU16(data, 2);
            ushort qd = ReadU16(data, 4);

            int offset = 12;
            var questions = new List<DnsQuestion>(qd);
            for (int i = 0; i < qd; i++)
            {
                string name = ReadName(data, ref offset);
                if (offset + 4 > data.Length) return null;
                ushort type = ReadU16(data, offset);
                ushort cls = ReadU16(data, offset + 2);
                offset += 4;
                questions.Add(new DnsQuestion(name, type, cls));
            }

            return new ParsedDnsMessage(id, flags, questions);
        }
        catch
        {
            return null; // never let a malformed multicast packet throw
        }
    }

    private static string ReadName(ReadOnlySpan<byte> data, ref int offset)
    {
        var sb = new StringBuilder();
        int pos = offset;
        bool jumped = false;
        int safety = 0;

        while (true)
        {
            if (pos >= data.Length) break;
            byte len = data[pos];

            if ((len & 0xC0) == 0xC0)
            {
                // Compression pointer.
                if (pos + 1 >= data.Length) break;
                int pointer = ((len & 0x3F) << 8) | data[pos + 1];
                if (!jumped) offset = pos + 2;
                pos = pointer;
                jumped = true;
                if (++safety > 128) break; // guard against pointer loops
                continue;
            }

            if (len == 0)
            {
                pos += 1;
                if (!jumped) offset = pos;
                break;
            }

            pos += 1;
            if (pos + len > data.Length) break;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(data.Slice(pos, len)));
            pos += len;
        }

        return sb.ToString();
    }

    private static ushort ReadU16(ReadOnlySpan<byte> d, int o) => (ushort)((d[o] << 8) | d[o + 1]);

    // ---------------------------------------------------------------- Writing

    /// <summary>Fluent builder for an mDNS response packet.</summary>
    public sealed class ResponseBuilder
    {
        private readonly List<byte[]> _answers = new();

        public ResponseBuilder AddPtr(string name, uint ttl, string target, bool cacheFlush = false)
        {
            var rdata = EncodeName(target);
            _answers.Add(BuildRecord(name, DnsRecordType.PTR, ttl, rdata, cacheFlush));
            return this;
        }

        public ResponseBuilder AddSrv(string name, uint ttl, ushort priority, ushort weight, ushort port, string target, bool cacheFlush = true)
        {
            var targetName = EncodeName(target);
            var rdata = new byte[6 + targetName.Length];
            WriteU16(rdata, 0, priority);
            WriteU16(rdata, 2, weight);
            WriteU16(rdata, 4, port);
            Array.Copy(targetName, 0, rdata, 6, targetName.Length);
            _answers.Add(BuildRecord(name, DnsRecordType.SRV, ttl, rdata, cacheFlush));
            return this;
        }

        public ResponseBuilder AddTxt(string name, uint ttl, IReadOnlyList<string> entries, bool cacheFlush = true)
        {
            using var ms = new MemoryStream();
            if (entries.Count == 0)
            {
                ms.WriteByte(0); // a single empty string per RFC 6763 for an "empty" TXT
            }
            else
            {
                foreach (var e in entries)
                {
                    var bytes = Encoding.UTF8.GetBytes(e);
                    if (bytes.Length > 255)
                        throw new ArgumentException($"TXT entry too long ({bytes.Length} bytes): {e}");
                    ms.WriteByte((byte)bytes.Length);
                    ms.Write(bytes, 0, bytes.Length);
                }
            }
            _answers.Add(BuildRecord(name, DnsRecordType.TXT, ttl, ms.ToArray(), cacheFlush));
            return this;
        }

        public ResponseBuilder AddA(string name, uint ttl, IPAddress address, bool cacheFlush = true)
        {
            var rdata = address.GetAddressBytes(); // 4 bytes for IPv4
            _answers.Add(BuildRecord(name, DnsRecordType.A, ttl, rdata, cacheFlush));
            return this;
        }

        /// <summary>Serializes the full response packet (multicast: id=0, QR=1, AA=1).</summary>
        public byte[] Build(ushort id = 0)
        {
            using var ms = new MemoryStream();
            Span<byte> header = stackalloc byte[12];
            WriteU16(header, 0, id);
            WriteU16(header, 2, 0x8400);          // QR=1, AA=1, opcode 0, rcode 0
            WriteU16(header, 4, 0);               // QDCOUNT
            WriteU16(header, 6, (ushort)_answers.Count); // ANCOUNT
            WriteU16(header, 8, 0);               // NSCOUNT
            WriteU16(header, 10, 0);              // ARCOUNT
            ms.Write(header);
            foreach (var a in _answers) ms.Write(a, 0, a.Length);
            return ms.ToArray();
        }

        public int AnswerCount => _answers.Count;
    }

    private static byte[] BuildRecord(string name, ushort type, uint ttl, byte[] rdata, bool cacheFlush)
    {
        var nameBytes = EncodeName(name);
        ushort cls = cacheFlush ? (ushort)(DnsClass.IN | DnsClass.CacheFlush) : DnsClass.IN;
        var record = new byte[nameBytes.Length + 10 + rdata.Length];
        int o = 0;
        Array.Copy(nameBytes, 0, record, o, nameBytes.Length); o += nameBytes.Length;
        WriteU16(record, o, type); o += 2;
        WriteU16(record, o, cls); o += 2;
        WriteU32(record, o, ttl); o += 4;
        WriteU16(record, o, (ushort)rdata.Length); o += 2;
        Array.Copy(rdata, 0, record, o, rdata.Length);
        return record;
    }

    /// <summary>Encodes a dotted DNS name into length-prefixed labels terminated by a zero byte.</summary>
    public static byte[] EncodeName(string name)
    {
        using var ms = new MemoryStream();
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length > 63)
                throw new ArgumentException($"DNS label too long: {label}");
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes, 0, bytes.Length);
        }
        ms.WriteByte(0);
        return ms.ToArray();
    }

    private static void WriteU16(Span<byte> b, int o, ushort v)
    {
        b[o] = (byte)(v >> 8);
        b[o + 1] = (byte)(v & 0xFF);
    }

    private static void WriteU32(Span<byte> b, int o, uint v)
    {
        b[o] = (byte)(v >> 24);
        b[o + 1] = (byte)(v >> 16);
        b[o + 2] = (byte)(v >> 8);
        b[o + 3] = (byte)(v & 0xFF);
    }
}
