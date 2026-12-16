using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

/// <summary>LECE host ruleset negotiation. Mod areas require their independent digest for travel.
/// Gameplay tables require confirmation before the first monster preload or area header on every connection.</summary>
public static class LeceHandshake
{
    const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD", LECE MessageCodec.EncodeEnvelope
    const string HostChannel = "__host";

    static IReadOnlyDictionary<ushort, ModArea> areas = new Dictionary<ushort, ModArea>();
    static string? expected;
    public sealed record ClientHandshakeInfo(ushort Protocol, string? SentAreaDigest, string? SentContentDigest,
        string? SentGameplayDigest, string? SentCosmeticDigest);

    static readonly ConditionalWeakTable<Player, ClientHandshakeInfo> Sent = new();

    public static ClientHandshakeInfo? Negotiated(Player player) => Sent.TryGetValue(player, out var info) ? info : null;
    public static bool HasConfirmedHandshake(Player player) => Negotiated(player) is not null;

    public static void Configure(IReadOnlyList<ModArea> modAreas, string? digest)
    {
        areas = modAreas.ToDictionary(a => a.Hash16);
        expected = modAreas.Count > 0 ? digest : null;
    }

    static bool Matches(string? mine, string? theirs) =>
        !string.IsNullOrWhiteSpace(mine) && string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase);

    public static bool IsContentCompatible(Player player) => ContentRefusal(player) is null;

    public static string? ContentRefusal(Player player)
    {
        if (MergedContentSnapshot.Current is not { HasGameplayContent: true } snapshot) return null;
        var map = snapshot.Map;
        var sent = Negotiated(player);
        if (Matches(map.GameplayDigest, sent?.SentGameplayDigest) || Matches(map.Digest, sent?.SentContentDigest)) return null;
        string why = sent is null
            ? "missing LECE handshake (install or update LECE)"
            : "missing or mismatched LECE content digest";
        return $"{why}. Expected gameplayContentDigest {map.GameplayDigest ?? "none"} or contentRowMapDigest {map.Digest ?? "none"}. "
            + $"Install the server mods ({string.Join(", ", map.Mods)}) and rebuild the merged cache.";
    }

    public static string Summary()
    {
        if (MergedContentSnapshot.Current is not { } snapshot) return $"stock tables, area digest {expected ?? "none"}";
        var map = snapshot.Map;
        var changes = snapshot.Tables.Select(t =>
        {
            var info = map.Tables[t.Key];
            int stock = info.StockRowCount > 0 ? info.StockRowCount : ClientTables.StockTableOrNull(t.Key)?.Count ?? 0;
            string edits = info.ReportsModifications ? info.ModifiedRows.Count.ToString() : "unknown";
            return $"{t.Key} {t.Value.Count} (+{t.Value.Count - stock}, {edits} modified)";
        });
        return $"mods [{string.Join(", ", map.Mods)}], content {map.Digest ?? "none"}, gameplay {map.GameplayDigest ?? "none"}, "
            + $"cosmetic {map.CosmeticDigest ?? "none"}, areas {expected ?? "none"}, tables [{string.Join(", ", changes)}]";
    }

    internal static async Task<bool> ObserveAsync(IClientChannel channel, ReadOnlyMemory<byte> payload)
    {
        var map = MergedContentSnapshot.Current?.Map;
        if ((expected is null && map is null) || !TryReadClientHandshake(payload.Span, out var info)) return false;
        var player = channel.Player;
        // The admission read leaves the original frame in the inbox for normal mod dispatch.
        if (Negotiated(player) == info) return true;
        Sent.AddOrUpdate(player, info);
        string area = expected is null ? "none" : Matches(expected, info.SentAreaDigest) ? "match" : "mismatch, travel blocked";
        string? refusal = ContentRefusal(player);
        Console.WriteLine($"[lece] {player.Character.Name}: areas {area}, content {refusal ?? "compatible"}");
        await channel.SendRuleset(Client.DefaultRulesetId, ServerHandshake(info.Protocol, expected, map), "lece ServerHandshake");
        return true;
    }

    // Only inspect complete host actions. Retain all plaintext, including a partial last frame, for OnClientData.
    // Admission cannot run a mod handler, enter the simulation or emit a gameplay packet before a match.
    internal static async Task<string?> AdmitAsync(Player player, Stream stream, byte[] initial, CancellationToken timeout)
    {
        var session = player.Connection.Session;
        var channel = Client.For(player);
        using var pending = new MemoryStream();
        byte[] part = initial;
        byte[] carry = [];
        var buffer = new byte[8192];
        while (pending.Length + part.Length <= InstanceProtocol.MaxClientCarryBytes)
        {
            session.Ciphers.Receive.Process(part);
            pending.Write(part);
            var frames = InstanceProtocol.SplitClientMessages([.. carry, .. part], out carry, out var unknown);
            foreach (var (id, bytes) in frames)
            {
                if (id != InstanceRulesets.ActionId) continue;
                var (row, payload) = InstanceRulesets.ReadAction(bytes);
                if (row != Client.DefaultRulesetId || !await ObserveAsync(channel, payload)) continue;
                session.Carry = pending.ToArray();
                return ContentRefusal(player) ?? Refusal(player, player.Layout.Hash);
            }
            if (unknown.Length > 0) break;
            int n;
            try { n = await stream.ReadAsync(buffer, timeout); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { break; }
            if (n == 0) break;
            part = buffer[..n];
        }
        return ContentRefusal(player) ?? "LECE handshake required";
    }

    /// <summary>Why <paramref name="player"/> may not go to <paramref name="area"/> (HASH16), or null. Each area change is
    /// a new connection, so until its handshake arrives (well under a second) a LECE client is told to try again.</summary>
    public static string? Refusal(Player player, ushort area)
    {
        if (!areas.TryGetValue(area, out var a) || expected is null) return null;
        if (ContentRefusal(player) is { } refusal) return refusal;
        if (!Sent.TryGetValue(player, out var theirs))
            return $"your client has not confirmed the mod area {a.Name} yet: try again in a moment (needs the LECE mod package)";
        return Matches(expected, theirs.SentAreaDigest) ? null : $"your client does not have the mod area {a.Name} (LECE mod package missing or different)";
    }

    /// <summary>Reads a LECE <c>__host</c>/<c>ClientHandshake</c> envelope:
    /// <c>[u32 magic][u16 protocol][u16+utf8 channel][u16+utf8 type][u32+utf8 json][i64 sequence]</c>, big-endian.</summary>
    internal static bool TryReadClientHandshake(ReadOnlySpan<byte> frame, out ushort protocol, out string? areaRowsDigest)
    {
        bool ok = TryReadClientHandshake(frame, out var info);
        protocol = info?.Protocol ?? 0;
        areaRowsDigest = info?.SentAreaDigest;
        return ok;
    }

    internal static bool TryReadClientHandshake(ReadOnlySpan<byte> frame, out ClientHandshakeInfo info)
    {
        info = null!;
        if (frame.Length < 4 + 2 + 2 + 2 + 4 + 8 || BinaryPrimitives.ReadUInt32BigEndian(frame) != EnvelopeMagic) return false;
        ushort protocol = BinaryPrimitives.ReadUInt16BigEndian(frame[4..]);
        int at = 6;
        if (!Text(frame, ref at, 2, out string channel) || channel != HostChannel
            || !Text(frame, ref at, 2, out string type) || type != "ClientHandshake"
            || !Text(frame, ref at, 4, out string json) || frame.Length - at != 8)
            return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            string? area = null, content = null, gameplay = null, cosmetic = null;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                string? value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                switch (p.Name.ToLowerInvariant())
                {
                    case "arearowsdigest": area = value; break;
                    case "contentrowmapdigest": content = value; break;
                    case "gameplaycontentdigest": gameplay = value; break;
                    case "cosmeticcontentdigest": cosmetic = value; break;
                }
            }
            info = new(protocol, area, content, gameplay, cosmetic);
            return true;
        }
        // JsonDocument defers decoding escaped property names and strings until they are read.
        // An unpaired surrogate there throws InvalidOperationException even after parsing succeeded.
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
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
    internal static byte[] ServerHandshake(ushort protocol, string digest) => ServerHandshake(protocol, digest, null);

    static readonly JsonSerializerOptions JsonOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    static byte[] ServerHandshake(ushort protocol, string? digest, ContentRowMap? map)
    {
        var capabilities = new List<string>();
        if (digest is not null) capabilities.Add("mod.areas");
        if (map is not null) capabilities.Add("mod.content");
        string json = JsonSerializer.Serialize(new
        {
            serverVersion = "LocalExile",
            bridgeVersion = "LocalExile",
            protocolVersion = (int)protocol,
            hostRulesetId = Client.DefaultRulesetId,
            preferredTransport = 1, // NetTransportKind.HostRuleset
            requiredMods = Array.Empty<string>(),
            serverCapabilities = capabilities,
            expectedAreaRowsDigest = digest,
            expectedContentRowMapDigest = map?.Digest,
            expectedGameplayContentDigest = map?.GameplayDigest,
        }, JsonOptions);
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
