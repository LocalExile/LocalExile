using System.Text;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

public sealed class LeceHandshakeTests : IDisposable
{
    readonly Player player = new(new(1, "Handshake", 1000, 1000, 100, 100, null, []), 1, 1);
    readonly List<byte[]> replies = [];
    static readonly ModArea Area = new("pack", "other", "Test Area", "base", 42, new Dictionary<string, JsonElement>());

    public LeceHandshakeTests()
    {
        player.Connection.Outbox = (bytes, _) => { replies.Add(bytes); return Task.CompletedTask; };
    }

    public void Dispose()
    {
        Client.Release(player);
        LeceHandshake.Configure([], null);
        ClientTables.ClearOverlay();
    }

    static void ConfigureContent()
    {
        var map = ContentRowMap.Parse("""
            {"schemaVersion":1,"digest":"full","gameplayDigest":"game","cosmeticDigest":"art","mods":["server-pack"]}
            """);
        new MergedContentSnapshot(map, new Dictionary<string, ClientTable>()).Apply();
    }

    static byte[] Envelope(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        return new LoginWriter().U32(0x4e4d4f44).U16(7).Str("__host").Str("ClientHandshake")
            .U32((uint)body.Length).Bytes(body).RawU64(0).ToArray();
    }

    static byte[] Action(byte[] envelope)
    {
        byte[] packet = InstanceRulesets.Data(Client.DefaultRulesetId, envelope);
        packet[1] = 0xca;
        return packet;
    }

    JsonElement Reply()
    {
        var packet = Assert.Single(replies);
        Assert.Equal(0xc9, packet[1]);
        packet[1] = 0xca;
        var (row, payload) = InstanceRulesets.ReadAction(packet);
        Assert.Equal(Client.DefaultRulesetId, row);
        var r = new LoginReader(payload);
        Assert.Equal(0x4e4d4f44u, r.U32());
        Assert.Equal(7, r.U16());
        Assert.Equal("__host", r.Str());
        Assert.Equal("ServerHandshake", r.Str());
        return JsonSerializer.Deserialize<JsonElement>(r.Fixed((int)r.U32()));
    }

    [Theory]
    [InlineData("FULL", null, true)]
    [InlineData("full", "different", true)]
    [InlineData("other", "GAME", true)]
    [InlineData("other", "different", false)]
    [InlineData(null, null, false)]
    public async Task Gameplay_or_full_match_is_required_on_each_connection(string? full, string? gameplay, bool allowed)
    {
        ConfigureContent();
        LeceHandshake.Configure([Area], "area");
        Assert.False(LeceHandshake.HasConfirmedHandshake(player));
        Assert.Contains("missing LECE handshake", LeceHandshake.ContentRefusal(player));
        Assert.Contains("server-pack", LeceHandshake.Summary());
        var frame = Envelope(JsonSerializer.Serialize(new { AreaRowsDigest = "AREA", CONTENTROWMAPDIGEST = full,
            GameplayContentDigest = gameplay, CosmeticContentDigest = "different" }));
        Assert.True(await LeceHandshake.ObserveAsync(Client.For(player), frame));
        Assert.True(LeceHandshake.HasConfirmedHandshake(player));
        Assert.Equal("different", LeceHandshake.Negotiated(player)!.SentCosmeticDigest);
        Assert.Equal(allowed, LeceHandshake.IsContentCompatible(player));
        Assert.Equal(allowed, LeceHandshake.Refusal(player, 42) is null);
        if (!allowed)
        {
            Assert.Contains("mismatched", LeceHandshake.ContentRefusal(player));
            Assert.Contains("server-pack", LeceHandshake.ContentRefusal(player));
        }
        var reply = Reply();
        Assert.Equal("area", reply.GetProperty("expectedAreaRowsDigest").GetString());
        Assert.Equal("full", reply.GetProperty("expectedContentRowMapDigest").GetString());
        Assert.Equal("game", reply.GetProperty("expectedGameplayContentDigest").GetString());
        Assert.Equal(["mod.areas", "mod.content"], reply.GetProperty("serverCapabilities").Deserialize<string[]>()!);
    }

    [Fact]
    public async Task Stock_and_area_only_clients_retain_the_original_protocol()
    {
        var frame = Envelope("""{"areaRowsDigest":"AREA"}""");
        Assert.True(LeceHandshake.TryReadClientHandshake(frame, out ushort protocol, out string? area));
        Assert.Equal(7, protocol);
        Assert.Equal("AREA", area);
        Assert.False(LeceHandshake.TryReadClientHandshake(frame[..^1], out _));
        Assert.True(LeceHandshake.IsContentCompatible(player));
        Assert.False(await LeceHandshake.ObserveAsync(Client.For(player), frame));
        LeceHandshake.Configure([Area], "area");
        Assert.NotNull(LeceHandshake.Refusal(player, 42));
        Assert.Null(LeceHandshake.Refusal(player, 1));
        Assert.True(await LeceHandshake.ObserveAsync(Client.For(player), frame));
        Assert.Null(LeceHandshake.Refusal(player, 42));
        Assert.False(Reply().TryGetProperty("expectedContentRowMapDigest", out _));
        Assert.True(await LeceHandshake.ObserveAsync(Client.For(player), Envelope("""{"areaRowsDigest":"wrong"}""")));
        Assert.NotNull(LeceHandshake.Refusal(player, 42));
    }

    [Fact]
    public async Task Admission_handles_fragmented_encrypted_actions_without_losing_the_next_message()
    {
        ConfigureContent();
        byte[] key = new byte[64];
        player.Connection.Session = new("test", null!, new ConnectionCiphers(key, false));
        var packet = Action(Envelope("""{"contentRowMapDigest":"full"}"""));
        byte[] plain = [.. packet, 0x00, 0x7d];
        byte[] encrypted = [.. plain];
        new ConnectionCiphers(key, true).Send.Process(encrypted);
        using var rest = new MemoryStream(encrypted[5..]);
        Assert.Null(await LeceHandshake.AdmitAsync(player, rest, encrypted[..5], default));
        Assert.Equal(plain, player.Connection.Session.Carry);
        Assert.True(await Client.DispatchRulesetAsync(player, packet));
        Assert.False(Reply().TryGetProperty("expectedAreaRowsDigest", out _));
    }

    [Fact]
    public async Task No_handshake_never_admits_a_stock_player_to_gameplay_tables()
    {
        ConfigureContent();
        player.Connection.Session = new("test", null!, new ConnectionCiphers(new byte[64], false));
        string? refusal = await LeceHandshake.AdmitAsync(player, Stream.Null, [], default);
        Assert.NotNull(refusal);
        Assert.Contains("server-pack", refusal);
        Assert.Contains("missing LECE handshake", refusal);
        Assert.Empty(replies);

        // Pre-0x001d refusal encodes as S→C 0x0026 Disconnect with 1-based BackendErrors Disconnected (0x0d) and UTF-16LE reason text.
        byte[] wire = InstanceProtocol.Disconnect(InstanceProtocol.DisconnectErrorCode, refusal);
        var reader = new LoginReader(wire);
        Assert.Equal(InstanceProtocol.DisconnectId, reader.U16());
        Assert.Equal((ushort)0x0d, reader.U16());
        Assert.Equal(refusal, reader.WStr());
        Assert.False(reader.Short);
        Assert.Equal(wire.Length, reader.Position);
    }
}
