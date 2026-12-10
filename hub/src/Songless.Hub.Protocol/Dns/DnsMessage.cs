using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace Songless.Hub.Protocol.Dns;

/// <summary>DNS record types the mDNS code uses.</summary>
public enum DnsType : ushort
{
    A = 1,
    Ptr = 12,
    Txt = 16,
    Aaaa = 28,
    Srv = 33,
    Any = 255,
}

public sealed record DnsQuestion(string Name, DnsType Type, bool UnicastResponse = false);

/// <summary>A resource record. Which data fields are set depends on <see cref="Type"/>.</summary>
public sealed record DnsRecord(string Name, DnsType Type, uint Ttl, bool CacheFlush = false)
{
    /// <summary>PTR target.</summary>
    public string? Target { get; init; }
    /// <summary>SRV.</summary>
    public ushort Port { get; init; }
    public string? Host { get; init; }
    /// <summary>TXT strings (<c>key=value</c>).</summary>
    public IReadOnlyList<string>? Text { get; init; }
    /// <summary>A / AAAA.</summary>
    public IPAddress? Address { get; init; }
}

/// <summary>
/// A small DNS message codec (RFC 1035 with the mDNS bits of RFC 6762): enough for DNS-SD queries and answers.
/// Reads compressed names; writes uncompressed ones.
/// </summary>
public sealed class DnsMessage
{
    public ushort Id { get; set; }
    public bool IsResponse { get; set; }
    public bool Authoritative { get; set; }
    public List<DnsQuestion> Questions { get; } = [];
    public List<DnsRecord> Answers { get; } = [];
    public List<DnsRecord> Authorities { get; } = [];
    public List<DnsRecord> Additionals { get; } = [];

    public byte[] Encode()
    {
        using var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, Id);
        ushort flags = 0;
        if (IsResponse) flags |= 0x8000;
        if (Authoritative) flags |= 0x0400;
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], flags);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)Questions.Count);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..], (ushort)Answers.Count);
        BinaryPrimitives.WriteUInt16BigEndian(header[8..], (ushort)Authorities.Count);
        BinaryPrimitives.WriteUInt16BigEndian(header[10..], (ushort)Additionals.Count);
        ms.Write(header);
        foreach (var q in Questions)
        {
            WriteName(ms, q.Name);
            WriteUInt16(ms, (ushort)q.Type);
            WriteUInt16(ms, (ushort)(1 | (q.UnicastResponse ? 0x8000 : 0)));
        }
        foreach (var r in Answers.Concat(Authorities).Concat(Additionals)) WriteRecord(ms, r);
        return ms.ToArray();
    }

    public static DnsMessage Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12) throw new FormatException("DNS message shorter than its header");
        var message = new DnsMessage
        {
            Id = BinaryPrimitives.ReadUInt16BigEndian(data),
        };
        var flags = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
        message.IsResponse = (flags & 0x8000) != 0;
        message.Authoritative = (flags & 0x0400) != 0;
        int qd = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
        int an = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        int ns = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
        int ar = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
        var offset = 12;
        for (var i = 0; i < qd; i++)
        {
            var name = ReadName(data, ref offset);
            Need(data, offset, 4);
            var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            var cls = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
            offset += 4;
            message.Questions.Add(new DnsQuestion(name, type, (cls & 0x8000) != 0));
        }
        ReadRecords(data, ref offset, an, message.Answers);
        ReadRecords(data, ref offset, ns, message.Authorities);
        ReadRecords(data, ref offset, ar, message.Additionals);
        return message;
    }

    private static void ReadRecords(ReadOnlySpan<byte> data, ref int offset, int count, List<DnsRecord> into)
    {
        for (var i = 0; i < count; i++)
        {
            var name = ReadName(data, ref offset);
            Need(data, offset, 10);
            var type = (DnsType)BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            var cls = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
            var ttl = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 8)..]);
            offset += 10;
            Need(data, offset, length);
            var start = offset;
            var record = new DnsRecord(name, type, ttl, (cls & 0x8000) != 0);
            switch (type)
            {
                case DnsType.Ptr:
                    {
                        var o = start;
                        record = record with { Target = ReadName(data, ref o) };
                        break;
                    }
                case DnsType.Srv:
                    {
                        Need(data, start, 6);
                        var port = BinaryPrimitives.ReadUInt16BigEndian(data[(start + 4)..]);
                        var o = start + 6;
                        record = record with { Port = port, Host = ReadName(data, ref o) };
                        break;
                    }
                case DnsType.Txt:
                    {
                        var strings = new List<string>();
                        var o = start;
                        while (o < start + length)
                        {
                            int len = data[o++];
                            Need(data, o, len);
                            if (o + len > start + length) throw new FormatException("TXT string overruns its record");
                            if (len > 0) strings.Add(Encoding.UTF8.GetString(data.Slice(o, len)));
                            o += len;
                        }
                        record = record with { Text = strings };
                        break;
                    }
                case DnsType.A when length == 4:
                case DnsType.Aaaa when length == 16:
                    record = record with { Address = new IPAddress(data.Slice(start, length)) };
                    break;
            }
            into.Add(record);
            offset = start + length;
        }
    }

    private static string ReadName(ReadOnlySpan<byte> data, ref int offset)
    {
        var labels = new List<string>();
        var position = offset;
        var jumped = false;
        var jumps = 0;
        while (true)
        {
            Need(data, position, 1);
            int len = data[position];
            if (len == 0)
            {
                position++;
                break;
            }
            if ((len & 0xC0) == 0xC0)
            {
                Need(data, position, 2);
                var pointer = ((len & 0x3F) << 8) | data[position + 1];
                if (!jumped) offset = position + 2;
                jumped = true;
                if (++jumps > 32 || pointer >= data.Length) throw new FormatException("bad name compression pointer");
                position = pointer;
                continue;
            }
            if ((len & 0xC0) != 0) throw new FormatException("unsupported label type");
            Need(data, position + 1, len);
            labels.Add(Encoding.UTF8.GetString(data.Slice(position + 1, len)));
            position += 1 + len;
            if (labels.Count > 64) throw new FormatException("name too long");
        }
        if (!jumped) offset = position;
        return string.Join('.', labels);
    }

    private static void Need(ReadOnlySpan<byte> data, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count > data.Length) throw new FormatException("DNS message truncated");
    }

    private static void WriteRecord(MemoryStream ms, DnsRecord r)
    {
        WriteName(ms, r.Name);
        WriteUInt16(ms, (ushort)r.Type);
        WriteUInt16(ms, (ushort)(1 | (r.CacheFlush ? 0x8000 : 0)));
        Span<byte> ttl = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(ttl, r.Ttl);
        ms.Write(ttl);
        using var rdata = new MemoryStream();
        switch (r.Type)
        {
            case DnsType.Ptr:
                WriteName(rdata, r.Target ?? throw new InvalidOperationException("PTR without target"));
                break;
            case DnsType.Srv:
                WriteUInt16(rdata, 0); // priority
                WriteUInt16(rdata, 0); // weight
                WriteUInt16(rdata, r.Port);
                WriteName(rdata, r.Host ?? throw new InvalidOperationException("SRV without host"));
                break;
            case DnsType.Txt:
                var strings = r.Text is { Count: > 0 } ? r.Text : [""];
                foreach (var s in strings)
                {
                    var bytes = Encoding.UTF8.GetBytes(s);
                    if (bytes.Length > 255) throw new InvalidOperationException("TXT string longer than 255 bytes");
                    rdata.WriteByte((byte)bytes.Length);
                    rdata.Write(bytes);
                }
                break;
            case DnsType.A:
            case DnsType.Aaaa:
                rdata.Write((r.Address ?? throw new InvalidOperationException("address record without address")).GetAddressBytes());
                break;
            default:
                throw new InvalidOperationException($"can't write {r.Type} records");
        }
        WriteUInt16(ms, (ushort)rdata.Length);
        rdata.Position = 0;
        rdata.CopyTo(ms);
    }

    private static void WriteName(MemoryStream ms, string name)
    {
        foreach (var label in name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length > 63) throw new InvalidOperationException($"DNS label longer than 63 bytes: {label}");
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);
    }

    private static void WriteUInt16(MemoryStream ms, ushort value)
    {
        ms.WriteByte((byte)(value >> 8));
        ms.WriteByte((byte)value);
    }
}

/// <summary>Names used for the hub's DNS-SD records.</summary>
public static class DnsSd
{
    public const string Domain = "local";
    public static readonly string ServiceName = $"{HubProtocol.ServiceType}.{Domain}";
    public const string ServicesEnumeration = "_services._dns-sd._udp.local";
    public static readonly IPAddress MulticastV4 = IPAddress.Parse("224.0.0.251");
    public const int Port = 5353;

    /// <summary>Escapes nothing but dots, which an instance name can't carry in this codec.</summary>
    public static string InstanceLabel(string name)
    {
        var cleaned = new string(name.Select(c => c == '.' ? '-' : c).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "Songless Hub";
        while (Encoding.UTF8.GetByteCount(cleaned) > 63) cleaned = cleaned[..^1];
        return cleaned;
    }

    public static bool NameEquals(string a, string b) =>
        string.Equals(a.TrimEnd('.'), b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
}
