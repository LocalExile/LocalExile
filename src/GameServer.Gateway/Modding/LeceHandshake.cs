using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core.Accounts;

/// <summary>
/// The LECE client handshake, for the mods' new areas (Agents/docs/dev/modding.md, "New areas"). A LECE client sends a
/// <c>ClientHandshake</c> envelope on ruleset <see cref="Client.DefaultRulesetId"/> after each connection, with
/// <c>areaRowsDigest</c>, the digest of the WorldAreas rows its mods add (<see cref="ModAreaDigest"/>). When this
/// server has mod areas, it answers with a <c>ServerHandshake</c> carrying its own digest, and travel to a mod area is
/// refused for a connection whose digest did not match, or that sent no handshake (a stock client never sends one; it
/// hears the "not confirmed yet" text of <see cref="Refusal"/>): a client without the same rows cannot load the area.
/// The handshake still reaches the other ruleset handlers (LECE server mods read it too), so the client may get more
/// than one <c>ServerHandshake</c>. A server without mod areas leaves the handshake alone. Only a handshake in one
/// <c>NMOD</c> frame counts: LECE's chat fallback and chunked (<c>NMCK</c>) handshakes count as none.
/// </summary>
public static class LeceHandshake
{
    const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD", LECE MessageCodec.EncodeEnvelope
    const string HostChannel = "__host";

    static IReadOnlyDictionary<ushort, ModArea> areas = new Dictionary<ushort, ModArea>();
    static string? expected;
    static readonly ConditionalWeakTable<Player, string> Sent = new(); // expected digest on a match, empty otherwise

    /// <summary>The server's mod areas and their digest; null or no areas turns the handshake off.</summary>
    public static void Configure(IReadOnlyList<ModArea> modAreas, string? digest)
    {
        areas = modAreas.ToDictionary(a => a.Hash16);
        expected = modAreas.Count > 0 ? digest : null;
    }

    /// <summary>Reads a <c>ClientHandshake</c> on the host ruleset: records whether the areas match and answers. True
    /// when it answered; false for anything else, or when this server has no mod areas. It never consumes the packet.</summary>
    internal static async Task<bool> ObserveAsync(IClientChannel channel, ReadOnlyMemory<byte> payload)
    {
        if (expected is not { } mine || !TryReadClientHandshake(payload.Span, out ushort protocol, out string? theirs))
            return false;
        bool same = string.Equals(theirs, mine, StringComparison.OrdinalIgnoreCase);
        Sent.AddOrUpdate(channel.Player, same ? mine : "");
        string clientDigest = theirs is null ? "none"
            : theirs.Length == 64 && theirs.All(char.IsAsciiHexDigit) ? theirs[..8] : "invalid";
        Console.WriteLine($"[lece] {channel.Player.Character.Name}: handshake, mod areas " + (same
            ? "match" : $"differ (client {clientDigest}, server {mine[..Math.Min(8, mine.Length)]}): no travel to them"));
        await channel.SendRuleset(Client.DefaultRulesetId, ServerHandshake(protocol, mine), "lece ServerHandshake");
        return true;
    }

    /// <summary>Why <paramref name="player"/> may not go to <paramref name="area"/> (HASH16), or null. Each area change is
    /// a new connection, so until its handshake arrives (well under a second) a LECE client is told to try again.</summary>
    public static string? Refusal(Player player, ushort area)
    {
        if (!areas.TryGetValue(area, out var a) || expected is null) return null;
        if (!Sent.TryGetValue(player, out string? theirs))
            return $"your client has not confirmed the mod area {a.Name} yet: try again in a moment (needs the LECE mod package)";
        return theirs == expected ? null : $"your client does not have the mod area {a.Name} (LECE mod package missing or different)";
    }

    /// <summary>Reads a LECE <c>__host</c>/<c>ClientHandshake</c> envelope:
    /// <c>[u32 magic][u16 protocol][u16+utf8 channel][u16+utf8 type][u32+utf8 json][i64 sequence]</c>, big-endian.</summary>
    internal static bool TryReadClientHandshake(ReadOnlySpan<byte> frame, out ushort protocol, out string? areaRowsDigest)
    {
        protocol = 0;
        areaRowsDigest = null;
        if (frame.Length < 4 + 2 + 2 + 2 + 4 + 8 || BinaryPrimitives.ReadUInt32BigEndian(frame) != EnvelopeMagic) return false;
        protocol = BinaryPrimitives.ReadUInt16BigEndian(frame[4..]);
        int at = 6;
        if (!Text(frame, ref at, 2, out string channel) || channel != HostChannel
            || !Text(frame, ref at, 2, out string type) || type != "ClientHandshake"
            || !Text(frame, ref at, 4, out string json) || frame.Length - at != 8)
            return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Name.Equals("areaRowsDigest", StringComparison.OrdinalIgnoreCase)) // LECE reads JSON case-insensitively
                    areaRowsDigest = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
            return true;
        }
        // JsonDocument defers decoding escaped property names and strings until they are read.
        // An unpaired surrogate there throws InvalidOperationException even after parsing succeeded.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            areaRowsDigest = null;
            return false;
        }
    }

    static bool Text(ReadOnlySpan<byte> frame, ref int at, int lengthBytes, out string text)
    {
        text = "";
        if (frame.Length - at < lengthBytes) return false;
        long length = lengthBytes == 2 ? BinaryPrimitives.ReadUInt16BigEndian(frame[at..]) : BinaryPrimitives.ReadUInt32BigEndian(frame[at..]);
        at += lengthBytes;
        if (length > frame.Length - at) return false;
        text = Encoding.UTF8.GetString(frame.Slice(at, (int)length));
        at += (int)length;
        return true;
    }

    /// <summary>The <c>ServerHandshake</c> envelope (LECE <c>ServerHandshake</c> record, camelCase JSON): host ruleset
    /// transport, no required mods, and <c>expectedAreaRowsDigest</c>.</summary>
    internal static byte[] ServerHandshake(ushort protocol, string digest)
    {
        string json = JsonSerializer.Serialize(new
        {
            serverVersion = "LocalExile",
            bridgeVersion = "LocalExile",
            protocolVersion = (int)protocol,
            hostRulesetId = Client.DefaultRulesetId,
            preferredTransport = 1, // NetTransportKind.HostRuleset
            requiredMods = Array.Empty<string>(),
            serverCapabilities = new[] { "mod.areas" },
            expectedAreaRowsDigest = digest,
        });
        byte[] channel = Encoding.UTF8.GetBytes(HostChannel), type = Encoding.UTF8.GetBytes("ServerHandshake"), body = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[4 + 2 + 2 + channel.Length + 2 + type.Length + 4 + body.Length + 8];
        var s = frame.AsSpan();
        BinaryPrimitives.WriteUInt32BigEndian(s, EnvelopeMagic);
        BinaryPrimitives.WriteUInt16BigEndian(s[4..], protocol);
        int at = 6;
        foreach (var (bytes, size) in new[] { (channel, 2), (type, 2), (body, 4) })
        {
            if (size == 2) BinaryPrimitives.WriteUInt16BigEndian(s[at..], (ushort)bytes.Length);
            else BinaryPrimitives.WriteUInt32BigEndian(s[at..], (uint)bytes.Length);
            at += size;
            bytes.CopyTo(s[at..]);
            at += bytes.Length;
        }
        return frame; // sequence (last 8 bytes) 0
    }
}
