using System.Numerics;
using GameServer.Core.Protocol.Login;

namespace GameServer.Core.Protocol.Instance;

/// <summary>
/// "HNC", the instance connection's hidden side channel (stream +0xd0). Some message fields are carriers: their bits
/// are fed, LSB first, into a byte accumulator, and every completed byte is decrypted with a second Salsa20 pair and
/// run through a small state machine (0x1429a71b0): idle while bytes decrypt to 0; otherwise a type byte (0xDA–0xDD),
/// a length byte (not 0) and that many payload bytes form a packet. Any other byte throws "HNC Protocol Violated".
/// The pair is keyed like the main stream, from km' = the 0x14 key XOR a 64-byte table in the client (0x142feaed0) with
/// six byte swaps (0x1429a6ec0), built when 0x11 arrives.
/// </summary>
public sealed class HncSender
{
    /// <summary>SHA-256 of the 64-byte mask: the same bytes in every allowed build (and in 3.29.3b), at an address of the
    /// build's own (<see cref="ClientBuild.HncMaskVa"/>). The mask itself is extracted from the local client, not shipped.</summary>
    private const string MaskSha256 = "0e88f29acc9cab88ee400ca78bbfeeeaebc333afb11f1ea9be3fd37aeb7cbc31";

    private static byte[]? _mask;

    private static byte[] Mask => _mask ?? throw new InvalidOperationException(
        "HNC mask not loaded: call HncSender.UseMask with the extracted mask (data/client-constants.json).");

    /// <summary>Reads the mask from the executable of an allowed build (<see cref="ClientBuilds"/>) and checks it against
    /// the known hash; any other file throws.</summary>
    public static void LoadMask(byte[] clientExe) => UseMask(ReadMask(clientExe, ClientBuilds.Require(clientExe)));

    /// <summary>The 64 bytes where <paramref name="build"/> keeps the mask in its executable (PE file).</summary>
    public static byte[] ReadMask(byte[] clientExe, ClientBuild build) => PeImage.ReadAtVa(clientExe, build.HncMaskVa, 64);

    /// <summary>Uses a mask extracted from the client (data/client-constants.json), checked against the known hash.</summary>
    public static void UseMask(byte[] mask)
    {
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(mask)).ToLowerInvariant();
        if (hash != MaskSha256)
            throw new InvalidDataException($"HNC mask not found: the client is not a {ClientBuilds.Versions} build LocalExile runs.");
        _mask = mask;
    }

    /// <summary>Tests only: any 64 bytes (both sides derive with the same mask).</summary>
    public static void UseMaskForTests(byte[] mask) => _mask = mask.Length == 64 ? mask : throw new ArgumentException("64 bytes");

    /// <summary>Tests only: installs a 64-byte mask and restores the previous mask when disposed.</summary>
    public static IDisposable ScopedMaskForTests(byte[] mask)
    {
        if (mask.Length != 64) throw new ArgumentException("64 bytes", nameof(mask));
        byte[]? previous = _mask;
        _mask = mask;
        return new MaskScope(previous);
    }

    private sealed class MaskScope(byte[]? previous) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _mask = previous;
        }
    }

    private readonly Salsa20 _send;

    /// <param name="instanceKey">The 64 key bytes sent in login 0x14.</param>
    public HncSender(ReadOnlySpan<byte> instanceKey) => _send = Pair(instanceKey, isClient: false).Send;

    public static byte[] DeriveKey(ReadOnlySpan<byte> instanceKey)
    {
        if (instanceKey.Length != 64) throw new ArgumentException("instance key must be 64 bytes", nameof(instanceKey));
        byte[] k = new byte[64];
        for (int i = 0; i < 64; i++) k[i] = (byte)(instanceKey[i] ^ Mask[i]);
        foreach (var (a, b) in new[] { (0, 0x15), (4, 2), (0xd, 0x2a), (0x30, 1), (0x1d, 0x1e), (0x32, 0x13) })
            (k[a], k[b]) = (k[b], k[a]);
        return k;
    }

    /// <summary>The HNC Salsa20 pair for one side (the client builds it with isClient = 1).</summary>
    public static ConnectionCiphers Pair(ReadOnlySpan<byte> instanceKey, bool isClient) => new(DeriveKey(instanceKey), isClient);

    /// <summary>
    /// The u32 for a 0x1c carrying four idle (zero) HNC bytes. The reader (0x141fa7150) feeds bits 9..31 and then
    /// bits 0..8 into the accumulator, so the byte stream r (little-endian) is rotr(v, 9) and v = rotl(r, 9).
    /// </summary>
    public uint NextIdleU32()
    {
        Span<byte> b = stackalloc byte[4];
        b.Clear();
        _send.Process(b);
        return BitOperations.RotateLeft(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b), 9);
    }

    /// <summary>The HNC bytes the client would see for carrier u32 <paramref name="v"/> of a 0x1c (before decryption).</summary>
    public static byte[] CarrierBytes(uint v)
    {
        byte[] r = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(r, BitOperations.RotateRight(v, 9));
        return r;
    }
}
