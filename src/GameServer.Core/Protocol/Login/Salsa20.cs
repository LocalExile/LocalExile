using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace GameServer.Core.Protocol.Login;

/// <summary>
/// Salsa20 stream cipher (256-bit key, 64-bit nonce, 64-bit block counter starting at 0), matching Crypto++'s
/// Salsa20::Encryption as the client uses it: one continuous keystream per direction for the whole connection.
/// Encrypt and decrypt are the same operation.
/// </summary>
public sealed class Salsa20
{
    private readonly uint[] _input = new uint[16];
    private readonly byte[] _block = new byte[64];
    private readonly int _rounds;
    private int _used = 64;

    public Salsa20(ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv, int rounds = 20)
    {
        if (key.Length != 32) throw new ArgumentException("key must be 32 bytes", nameof(key));
        if (iv.Length != 8) throw new ArgumentException("iv must be 8 bytes", nameof(iv));
        if (rounds is not (8 or 12 or 20)) throw new ArgumentOutOfRangeException(nameof(rounds));
        _rounds = rounds;
        _input[0] = 0x61707865; _input[5] = 0x3320646e; _input[10] = 0x79622d32; _input[15] = 0x6b206574;
        for (int i = 0; i < 4; i++)
        {
            _input[1 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key[(i * 4)..]);
            _input[11 + i] = BinaryPrimitives.ReadUInt32LittleEndian(key[(16 + i * 4)..]);
        }
        _input[6] = BinaryPrimitives.ReadUInt32LittleEndian(iv);
        _input[7] = BinaryPrimitives.ReadUInt32LittleEndian(iv[4..]);
    }

    /// <summary>XORs the keystream into <paramref name="data"/> in place.</summary>
    public void Process(Span<byte> data)
    {
        if (data.IsEmpty) return;
        int pos = 0;
        int len = data.Length;

        if (_used < 64)
        {
            int take = Math.Min(64 - _used, len);
            XorChunk(data.Slice(0, take), _block.AsSpan(_used, take));
            _used += take;
            pos += take;
        }

        if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            if (len - pos >= 64)
            {
                ref byte dataRef = ref MemoryMarshal.GetReference(data);
                while (len - pos >= 64)
                {
                    ComputeBlockSimd(out var row0, out var row1, out var row2, out var row3);
                    ref byte dst = ref Unsafe.Add(ref dataRef, pos);
                    (Vector128.LoadUnsafe(ref dst, 0) ^ row0.AsByte()).StoreUnsafe(ref dst, 0);
                    (Vector128.LoadUnsafe(ref dst, 16) ^ row1.AsByte()).StoreUnsafe(ref dst, 16);
                    (Vector128.LoadUnsafe(ref dst, 32) ^ row2.AsByte()).StoreUnsafe(ref dst, 32);
                    (Vector128.LoadUnsafe(ref dst, 48) ^ row3.AsByte()).StoreUnsafe(ref dst, 48);
                    pos += 64;
                }
            }
            if (pos < len)
            {
                ComputeBlockSimd(out var row0, out var row1, out var row2, out var row3);
                ref byte blockRef = ref MemoryMarshal.GetArrayDataReference(_block);
                row0.AsByte().StoreUnsafe(ref blockRef, 0);
                row1.AsByte().StoreUnsafe(ref blockRef, 16);
                row2.AsByte().StoreUnsafe(ref blockRef, 32);
                row3.AsByte().StoreUnsafe(ref blockRef, 48);
                int remain = len - pos;
                XorChunk(data.Slice(pos, remain), _block.AsSpan(0, remain));
                _used = remain;
            }
            return;
        }

        while (pos < len)
        {
            NextBlockScalar();
            int take = Math.Min(64, len - pos);
            XorChunk(data.Slice(pos, take), _block.AsSpan(0, take));
            _used = take;
            pos += take;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ComputeBlockSimd(out Vector128<uint> row0, out Vector128<uint> row1, out Vector128<uint> row2, out Vector128<uint> row3)
    {
        uint[] inp = _input;
        // Arrange state in diagonal layout so all 4 column quarter-rounds execute in parallel.
        var init0 = Vector128.Create(inp[0], inp[5], inp[10], inp[15]);
        var init1 = Vector128.Create(inp[4], inp[9], inp[14], inp[3]);
        var init2 = Vector128.Create(inp[8], inp[13], inp[2], inp[7]);
        var init3 = Vector128.Create(inp[12], inp[1], inp[6], inp[11]);

        var v0 = init0;
        var v1 = init1;
        var v2 = init2;
        var v3 = init3;

        var shuf1230 = Vector128.Create(1u, 2u, 3u, 0u);
        var shuf2301 = Vector128.Create(2u, 3u, 0u, 1u);
        var shuf3012 = Vector128.Create(3u, 0u, 1u, 2u);

        int rounds = _rounds;
        for (int r = 0; r < rounds; r += 2)
        {
            // Column round: QR(0,4,8,12), QR(5,9,13,1), QR(10,14,2,6), QR(15,3,7,11)
            v1 ^= RotL(v0 + v3, 7);
            v2 ^= RotL(v1 + v0, 9);
            v3 ^= RotL(v2 + v1, 13);
            v0 ^= RotL(v3 + v2, 18);

            // Shuffle diagonals into row-round lanes: QR(0,1,2,3), QR(5,6,7,4), QR(10,11,8,9), QR(15,12,13,14)
            var r1 = Vector128.Shuffle(v3, shuf1230);
            var r2 = Vector128.Shuffle(v2, shuf2301);
            var r3 = Vector128.Shuffle(v1, shuf3012);

            r1 ^= RotL(v0 + r3, 7);
            r2 ^= RotL(r1 + v0, 9);
            r3 ^= RotL(r2 + r1, 13);
            v0 ^= RotL(r3 + r2, 18);

            // Shuffle back into column-round diagonal lanes
            v1 = Vector128.Shuffle(r3, shuf1230);
            v2 = Vector128.Shuffle(r2, shuf2301);
            v3 = Vector128.Shuffle(r1, shuf3012);
        }

        v0 += init0;
        v1 += init1;
        v2 += init2;
        v3 += init3;

        // Un-diagonalize back to row-major order using 8 ConditionalSelect blends.
        var mask02 = Vector128.Create(0xFFFFFFFFu, 0u, 0xFFFFFFFFu, 0u);
        var mask01 = Vector128.Create(0xFFFFFFFFu, 0xFFFFFFFFu, 0u, 0u);

        var t0 = Vector128.ConditionalSelect(mask02, v0, v3); // (o0, o1, o10, o11)
        var t1 = Vector128.ConditionalSelect(mask02, v1, v0); // (o4, o5, o14, o15)
        var t2 = Vector128.ConditionalSelect(mask02, v2, v1); // (o8, o9, o2,  o3)
        var t3 = Vector128.ConditionalSelect(mask02, v3, v2); // (o12, o13, o6, o7)

        row0 = Vector128.ConditionalSelect(mask01, t0, t2);
        row1 = Vector128.ConditionalSelect(mask01, t1, t3);
        row2 = Vector128.ConditionalSelect(mask01, t2, t0);
        row3 = Vector128.ConditionalSelect(mask01, t3, t1);

        if (++inp[8] == 0) inp[9]++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> RotL(Vector128<uint> v, int count) =>
        Vector128.ShiftLeft(v, count) | Vector128.ShiftRightLogical(v, 32 - count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void XorChunk(Span<byte> dst, ReadOnlySpan<byte> keystream)
    {
        int i = 0;
        int len = dst.Length;
        ref byte dRef = ref MemoryMarshal.GetReference(dst);
        ref byte kRef = ref MemoryMarshal.GetReference(keystream);
        if (Vector128.IsHardwareAccelerated)
        {
            while (i + 16 <= len)
            {
                var dv = Vector128.LoadUnsafe(ref dRef, (nuint)i);
                var kv = Vector128.LoadUnsafe(ref kRef, (nuint)i);
                (dv ^ kv).StoreUnsafe(ref dRef, (nuint)i);
                i += 16;
            }
        }
        while (i + 8 <= len)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dRef, i),
                Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref dRef, i)) ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref kRef, i)));
            i += 8;
        }
        while (i < len)
        {
            Unsafe.Add(ref dRef, i) ^= Unsafe.Add(ref kRef, i);
            i++;
        }
    }

    private void NextBlockScalar()
    {
        Span<uint> x = stackalloc uint[16];
        _input.CopyTo(x);
        for (int r = 0; r < _rounds; r += 2)
        {
            QR(x, 0, 4, 8, 12); QR(x, 5, 9, 13, 1); QR(x, 10, 14, 2, 6); QR(x, 15, 3, 7, 11);
            QR(x, 0, 1, 2, 3); QR(x, 5, 6, 7, 4); QR(x, 10, 11, 8, 9); QR(x, 15, 12, 13, 14);
        }
        for (int i = 0; i < 16; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(_block.AsSpan(i * 4), x[i] + _input[i]);
        if (++_input[8] == 0) _input[9]++;
        _used = 0;
    }

    private static void QR(Span<uint> x, int a, int b, int c, int d)
    {
        x[b] ^= BitOperations.RotateLeft(x[a] + x[d], 7);
        x[c] ^= BitOperations.RotateLeft(x[b] + x[a], 9);
        x[d] ^= BitOperations.RotateLeft(x[c] + x[b], 13);
        x[a] ^= BitOperations.RotateLeft(x[d] + x[c], 18);
    }
}
