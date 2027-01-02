using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace GameServer.Core.Protocol.Login;

/// <summary>
/// Writes login-connection fields the way the client's stream (send 0x140dfa000) does: integers big-endian through
/// htons/htonl, except where a serializer copies memory as-is (<see cref="RawU32"/>, <see cref="RawU64"/>).
/// </summary>
public sealed class LoginWriter
{
    private readonly List<byte> _b = new(64);

    public int Length => _b.Count;
    public byte[] ToArray() => [.. _b];

    public LoginWriter U8(byte v) { _b.Add(v); return this; }
    public LoginWriter Bool(bool v) => U8(v ? (byte)1 : (byte)0);
    public LoginWriter U16(ushort v) { _b.Add((byte)(v >> 8)); _b.Add((byte)v); return this; }
    public LoginWriter U32(uint v)
    {
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + 4);
        BinaryPrimitives.WriteUInt32BigEndian(CollectionsMarshal.AsSpan(_b).Slice(start, 4), v);
        return this;
    }

    /// <summary>A 4-byte field copied from memory without htonl (little-endian on the wire).</summary>
    public LoginWriter RawU32(uint v)
    {
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(CollectionsMarshal.AsSpan(_b).Slice(start, 4), v);
        return this;
    }

    /// <summary>An 8-byte field copied from memory without byte swapping (little-endian on the wire).</summary>
    public LoginWriter RawU64(ulong v)
    {
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + 8);
        BinaryPrimitives.WriteUInt64LittleEndian(CollectionsMarshal.AsSpan(_b).Slice(start, 8), v);
        return this;
    }

    public LoginWriter Bytes(ReadOnlySpan<byte> v)
    {
        if (v.IsEmpty) return this;
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + v.Length);
        v.CopyTo(CollectionsMarshal.AsSpan(_b).Slice(start, v.Length));
        return this;
    }

    /// <summary>A fixed-size field (digests, ids): exactly <paramref name="size"/> bytes.</summary>
    public LoginWriter Fixed(byte[] v, int size)
    {
        if (v.Length != size) throw new ArgumentException($"field must be {size} bytes, got {v.Length}");
        return Bytes(v);
    }

    /// <summary>u16 length + bytes (client 0x14083f460 / 0x141faaf20).</summary>
    public LoginWriter Blob(byte[] v) => U16(checked((ushort)v.Length)).Bytes(v);

    /// <summary>A narrow std::string as u16 length + bytes; the client converts with UTF-8.</summary>
    public LoginWriter Str(string v)
    {
        int byteCount = Encoding.UTF8.GetByteCount(v);
        U16(checked((ushort)byteCount));
        if (byteCount == 0) return this;
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + byteCount);
        Encoding.UTF8.GetBytes(v, CollectionsMarshal.AsSpan(_b).Slice(start, byteCount));
        return this;
    }

    /// <summary>
    /// A wide string in the compact form of client 0x140e0b250: u16 count of code points, then per code point either
    /// one byte (&lt; 0x80), 0x80 + the UTF-16 unit little-endian, or 0xC0 + the code point as u32 little-endian.
    /// Lone surrogates go out as 0x80 + U+FFFD, as the client does.
    /// </summary>
    public LoginWriter WStr(string v)
    {
        int cpCount = 0;
        int byteLen = 0;
        for (int i = 0; i < v.Length; i++)
        {
            char c = v[i];
            cpCount++;
            if (c < 0x80) byteLen += 1;
            else if (char.IsHighSurrogate(c) && i + 1 < v.Length && char.IsLowSurrogate(v[i + 1])) { byteLen += 5; i++; }
            else byteLen += 3;
        }
        U16(checked((ushort)cpCount));
        if (byteLen == 0) return this;
        int start = _b.Count;
        CollectionsMarshal.SetCount(_b, start + byteLen);
        Span<byte> dst = CollectionsMarshal.AsSpan(_b).Slice(start, byteLen);
        int pos = 0;
        for (int i = 0; i < v.Length; i++)
        {
            char c = v[i];
            if (c < 0x80)
            {
                dst[pos++] = (byte)c;
            }
            else if (char.IsHighSurrogate(c) && i + 1 < v.Length && char.IsLowSurrogate(v[i + 1]))
            {
                uint cp = (uint)char.ConvertToUtf32(c, v[++i]);
                dst[pos++] = 0xC0;
                BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(pos, 4), cp);
                pos += 4;
            }
            else
            {
                ushort u = char.IsSurrogate(c) ? (ushort)0xFFFD : (ushort)c;
                dst[pos++] = 0x80;
                BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(pos, 2), u);
                pos += 2;
            }
        }
        return this;
    }
}

/// <summary>Result of measuring a variable-length wire field without allocating or throwing.</summary>
public enum WireMeasure { Ok, Incomplete, Invalid }

/// <summary>
/// Reads login-connection fields. Like the client's receive stream (0x140df9ed0, flag +0x252), running out of data
/// does not throw: <see cref="Short"/> is set and defaults are returned, so the caller can wait for more bytes.
/// Malformed data (bad wide-string markers) throws <see cref="InvalidDataException"/>.
/// </summary>
public ref struct LoginReader(ReadOnlySpan<byte> buf)
{
    private readonly ReadOnlySpan<byte> _buf = buf;

    public int Position { get; private set; }
    public bool Short { get; private set; }

    private ReadOnlySpan<byte> Take(int n)
    {
        if (Short || _buf.Length - Position < n) { Short = true; return default; }
        var s = _buf.Slice(Position, n);
        Position += n;
        return s;
    }

    public byte U8() { var s = Take(1); return Short ? (byte)0 : s[0]; }
    public bool Bool() => U8() != 0;
    public ushort U16() { var s = Take(2); return Short ? (ushort)0 : BinaryPrimitives.ReadUInt16BigEndian(s); }
    public uint U32() { var s = Take(4); return Short ? 0 : BinaryPrimitives.ReadUInt32BigEndian(s); }
    public uint RawU32() { var s = Take(4); return Short ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(s); }
    public ulong RawU64() { var s = Take(8); return Short ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(s); }
    public byte[] Fixed(int n) { var s = Take(n); return Short ? new byte[n] : s.ToArray(); }
    public byte[] Blob() { int n = U16(); return Short ? [] : Fixed(n); }
    public string Str() => Encoding.UTF8.GetString(Blob());

    /// <summary>Inverse of <see cref="LoginWriter.WStr"/>, with the client's checks from 0x140e0b480.</summary>
    public string WStr()
    {
        int count = U16();
        var sb = new StringBuilder(count);
        for (int i = 0; i < count && !Short; i++)
        {
            byte tag = U8();
            if (Short) break;
            if (tag < 0x80) sb.Append((char)tag);
            else if (tag == 0x80)
            {
                var s = Take(2);
                if (Short) break;
                ushort u = BinaryPrimitives.ReadUInt16LittleEndian(s);
                if (u is >= 0xD800 and < 0xE000) throw new InvalidDataException("Protocol violation reading wstring from the network");
                sb.Append((char)u);
            }
            else if (tag == 0xC0)
            {
                uint cp = RawU32();
                if (Short) break;
                if (cp is >= 0xD800 and < 0xDC00)
                {
                    // A high surrogate sent as its own 0xC0 element; the client pairs it with a following 0xC0 low surrogate.
                    int save = Position;
                    if (i + 1 < count && U8() == 0xC0 && RawU32() is uint lo and >= 0xDC00 and < 0xE000 && !Short)
                    {
                        sb.Append((char)cp).Append((char)lo);
                        i++;
                    }
                    else if (Short) break;
                    else { Position = save; sb.Append('�'); }
                }
                else if (cp is >= 0xDC00 and < 0xE000 || cp > 0x10FFFF) sb.Append('�');
                else if (cp < 0x10000) throw new InvalidDataException("Protocol violation reading wstring from the network");
                else sb.Append(char.ConvertFromUtf32((int)cp));
            }
            else throw new InvalidDataException("Protocol violation reading wstring from the network");
        }
        return Short ? "" : sb.ToString();
    }

    /// <summary>
    /// Measures a compact wide string (<see cref="WStr"/>) at the start of <paramref name="data"/> without allocating or
    /// throwing. Distinguishes an incomplete prefix (<see cref="WireMeasure.Incomplete"/>) from malformed markers or
    /// disallowed code points (<see cref="WireMeasure.Invalid"/>), matching client reader 0x140e0b480.
    /// </summary>
    public static WireMeasure TryMeasureWStr(ReadOnlySpan<byte> data, out int byteLength)
    {
        byteLength = 0;
        if (data.Length < 2) return WireMeasure.Incomplete;
        int count = BinaryPrimitives.ReadUInt16BigEndian(data);
        int pos = 2;
        for (int i = 0; i < count; i++)
        {
            if (pos >= data.Length) return WireMeasure.Incomplete;
            byte tag = data[pos++];
            if (tag < 0x80) continue;
            if (tag == 0x80)
            {
                if (data.Length - pos < 2) return WireMeasure.Incomplete;
                ushort u = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(pos, 2));
                if (u is >= 0xD800 and < 0xE000) return WireMeasure.Invalid;
                pos += 2;
            }
            else if (tag == 0xC0)
            {
                if (data.Length - pos < 4) return WireMeasure.Incomplete;
                uint cp = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
                pos += 4;
                if (cp is >= 0xD800 and < 0xDC00)
                {
                    if (i + 1 < count)
                    {
                        if (pos >= data.Length) return WireMeasure.Incomplete;
                        if (data[pos] == 0xC0)
                        {
                            if (data.Length - pos < 5) return WireMeasure.Incomplete;
                            uint lo = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 1, 4));
                            if (lo is >= 0xDC00 and < 0xE000)
                            {
                                pos += 5;
                                i++;
                            }
                        }
                    }
                }
                else if (cp < 0x10000 && cp is not (>= 0xDC00 and < 0xE000)) return WireMeasure.Invalid;
            }
            else return WireMeasure.Invalid;
        }
        byteLength = pos;
        return WireMeasure.Ok;
    }
}
