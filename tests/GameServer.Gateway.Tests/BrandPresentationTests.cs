using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class BrandPresentationTests
{
    sealed class Capture(Player player) : IDisposable
    {
        readonly Action<Player, byte[]>? previous = Program.Outgoing;
        readonly List<byte[]> packets = [];
        public void Start() => Program.Outgoing = (p, bytes) =>
        {
            previous?.Invoke(p, bytes);
            if (ReferenceEquals(p, player)) packets.Add(bytes.ToArray());
        };
        public byte[] Bytes => [.. packets.SelectMany(p => p)];
        public void Clear() => packets.Clear();
        public void Dispose() { Game.ClearBrands(player); Program.Outgoing = previous; }
    }

    static uint U32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at));
    static ushort U16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at));
    static ushort BeamRow(byte[] blob) => BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(19));

    static void AssertBeamRemovedBeforeSource(byte[] bytes, uint beam, uint source)
    {
        int beamRemoval = bytes.AsSpan().IndexOf(InstanceProtocol.RemoveObject(beam));
        int sourceRemoval = bytes.AsSpan().IndexOf(InstanceProtocol.RemoveObject(source));
        Assert.True(beamRemoval >= 0 && sourceRemoval > beamRemoval,
            $"Expected beam removal before source removal, found offsets {beamRemoval} and {sourceRemoval}.");
    }

    static IEnumerable<(uint Id, byte[] Blob)> Creates(byte[] bytes, string type)
    {
        uint hash = InstanceEntities.ObjectTypeHash(type);
        for (int i = 0; i + 18 <= bytes.Length; i++)
            if (U16(bytes, i) == InstanceEntities.CreateObjectId && U32(bytes, i + 12) == hash)
            {
                int size = U16(bytes, i + 16);
                Assert.True(i + 18 + size <= bytes.Length);
                yield return (U32(bytes, i + 2), bytes[(i + 18)..(i + 18 + size)]);
                i += 17 + size;
            }
    }

    static IEnumerable<byte[]> WinterBuffs(byte[] bytes)
    {
        for (int i = 0; i + 27 <= bytes.Length; i++)
            if (U16(bytes, i) == InstanceEntities.AddBuffId && U16(bytes, i + 14) == 1550)
            {
                Assert.Equal(0, bytes[i + 22]); // non-recovery row: no values, duration or stacks override
                int count = checked((int)U32(bytes, i + 23));
                yield return bytes[i..(i + 27 + 4 * count)];
                i += 26 + 4 * count;
            }
    }

    [Fact]
    public async Task Storm_brand_beams_keep_their_source_alive_and_leave_primary_damage_intact()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Storm Brand", "Brand Recall");
        var player = battle.Player;
        player.Clock.Start();
        using var capture = new Capture(player); capture.Start();
        var gems = Game.GemSkillEffects(player).ToDictionary(g => g.Name);
        var gem = gems["Storm Brand"];
        // First place a detached sigil, then allow it to acquire an enemy.
        battle.Enemy.Walk.Teleport(180, 100, 0);
        Assert.True(await Game.ResolveCastBrand(player, gem.Id, gem, (100, 100), player.ActionInterruptionGeneration, () => true));
        var brand = Assert.Single(Game.ActiveBrandsFor(player));
        uint source = brand.GroundObjectId;
        Assert.NotEqual(0u, source);
        capture.Clear();
        battle.Enemy.Walk.Teleport(120, 100, 0);
        player.Area.Monsters[202] = new("secondary", new(125, 100, 0), 0, 0, 100000) { Hostile = true };
        uint before = battle.Enemy.Life;
        double now = Game.AreaTime(player);
        await Game.TickBrands(player, now);
        var beams = Creates(capture.Bytes, BeamEffectObject.TypePath).ToArray();
        var attach = Assert.Single(beams, b => BeamRow(b.Blob) == 115); // row 114 + 1
        Assert.Equal(source, BinaryPrimitives.ReadUInt32LittleEndian(attach.Blob.AsSpan(32)));
        Assert.Equal(200u, BinaryPrimitives.ReadUInt32LittleEndian(attach.Blob.AsSpan(48)));
        Assert.Equal(0u, brand.GroundObjectId);
        Assert.Equal(-1, capture.Bytes.AsSpan().IndexOf(InstanceProtocol.RemoveObject(source)));
        var damage = Assert.Single(beams, b => BeamRow(b.Blob) == 116);
        Assert.Equal(200u, BinaryPrimitives.ReadUInt32LittleEndian(damage.Blob.AsSpan(32)));
        Assert.Equal(202u, BinaryPrimitives.ReadUInt32LittleEndian(damage.Blob.AsSpan(48)));
        Assert.True(battle.Enemy.Life < before);
        capture.Clear();
        await Game.TickBrands(player, now + 0.26);
        AssertBeamRemovedBeforeSource(capture.Bytes, attach.Id, source);

        // Only one brand can attach. Recall still activates the second brand from the ground.
        player.Area.Monsters.Remove(202);
        Assert.True(await Game.ResolveCastBrand(player, gem.Id, gem, (100, 100), player.ActionInterruptionGeneration, () => true));
        capture.Clear();
        var recall = gems["Brand Recall"];
        Assert.True(await Game.CastBrandRecall(player, recall.Id, recall, () => true));
        var recallBytes = capture.Bytes;
        damage = Assert.Single(Creates(recallBytes, BeamEffectObject.TypePath), b => BeamRow(b.Blob) == 116);
        Assert.Equal(200u, BinaryPrimitives.ReadUInt32LittleEndian(damage.Blob.AsSpan(48)));
        uint recallSource = BinaryPrimitives.ReadUInt32LittleEndian(damage.Blob.AsSpan(32));
        Assert.NotEqual(0u, recallSource);
        var circle = Assert.Single(Creates(recallBytes, EffectObject.TypePath), e => e.Id == recallSource);
        Assert.Equal(new EffectObject(100, 100, Game.PresentationOf(Game.BrandFamily.Conduit).RecallCircleAo)
            { Flags0 = EffectObject.FixedRotation }.Blob(), circle.Blob);
        Assert.True(recallBytes.AsSpan().IndexOf(circle.Blob) < recallBytes.AsSpan().IndexOf(damage.Blob));
        capture.Clear();
        now = Game.AreaTime(player);
        await Game.TickBrands(player, now + 0.26);
        Assert.True(capture.Bytes.AsSpan().IndexOf(InstanceProtocol.RemoveObject(damage.Id)) >= 0);
        Assert.Equal(-1, capture.Bytes.AsSpan().IndexOf(InstanceProtocol.RemoveObject(recallSource)));
        await Game.TickBrands(player, now + 0.61);
        AssertBeamRemovedBeforeSource(capture.Bytes, damage.Id, recallSource);
        Game.ClearBrands(player);

        // Immediate attachment also needs a live source, although no detached object existed before the cast.
        capture.Clear();
        Assert.True(await Game.ResolveCastBrand(player, gem.Id, gem, (100, 100), player.ActionInterruptionGeneration, () => true));
        attach = Assert.Single(Creates(capture.Bytes, BeamEffectObject.TypePath), b => BeamRow(b.Blob) == 115);
        source = BinaryPrimitives.ReadUInt32LittleEndian(attach.Blob.AsSpan(32));
        Assert.Contains(Creates(capture.Bytes, EffectObject.TypePath), e => e.Id == source);
        Assert.Equal(-1, capture.Bytes.AsSpan().IndexOf(InstanceProtocol.RemoveObject(source)));
        capture.Clear();
        player.PlayerLife = 0;
        await Game.TickBrands(player, Game.AreaTime(player));
        AssertBeamRemovedBeforeSource(capture.Bytes, attach.Id, source);
        Assert.Empty(Game.ActiveBrandsFor(player));
    }

    [Fact]
    public async Task Wintertide_visual_intensity_tracks_stages_recall_and_expiry()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Wintertide Brand", "Brand Recall");
        var player = battle.Player;
        player.Clock.Start();
        using var capture = new Capture(player); capture.Start();
        var gems = Game.GemSkillEffects(player).ToDictionary(g => g.Name);
        var gem = gems["Wintertide Brand"];
        Assert.True(await Game.ResolveCastBrand(player, gem.Id, gem, (120, 100), player.ActionInterruptionGeneration, () => true));
        var brand = Assert.Single(Game.ActiveBrandsFor(player));
        var packet = Assert.Single(WinterBuffs(capture.Bytes));
        Assert.Equal(2u, U32(packet, 23));
        Assert.Equal((uint)brand.Stages, U32(packet, 27));
        Assert.Equal(20u, U32(packet, 31));
        ushort instance = U16(packet, 12);

        async Task<byte[]> ActivateWintertide()
        {
            capture.Clear();
            double now = Game.AreaTime(player);
            brand.SteppedAt = now - 0.002;
            brand.NextActivationAt = now - 0.001;
            await Game.TickBrands(player, now);
            return Assert.Single(WinterBuffs(capture.Bytes));
        }

        packet = await ActivateWintertide();
        Assert.Equal(instance, U16(packet, 12));
        Assert.Equal(2u, U32(packet, 27));
        capture.Clear();
        var recall = gems["Brand Recall"];
        Assert.True(await Game.CastBrandRecall(player, recall.Id, recall, () => true));
        packet = Assert.Single(WinterBuffs(capture.Bytes));
        Assert.Equal(3u, U32(packet, 27));
        capture.Clear();
        await Game.TickBrands(player, Game.AreaTime(player)); // same stages publish nothing again
        Assert.Empty(WinterBuffs(capture.Bytes));
        var extraStages = Stat.Of("winter_brand_max_number_of_stages_+");
        battle.StatOverrides[extraStages] = 4;
        player.MarkStatsDirty(StatInput.Passives);
        packet = await ActivateWintertide();
        Assert.Equal(4u, U32(packet, 27));
        Assert.Equal(24u, U32(packet, 31));
        for (int stage = 5; stage <= 24; stage++)
            Assert.Equal((uint)stage, U32(await ActivateWintertide(), 27));
        battle.StatOverrides.Remove(extraStages);
        player.MarkStatsDirty(StatInput.Passives);
        packet = await ActivateWintertide();
        Assert.Equal(instance, U16(packet, 12));
        Assert.Equal(20u, U32(packet, 27));
        Assert.Equal(20u, U32(packet, 31));
        brand.AttachedRemaining = 0;
        await Game.TickBrands(player, brand.SteppedAt + 0.01);
        Assert.True(capture.Bytes.AsSpan().IndexOf(InstanceEntities.RemoveBuff(200, instance)) >= 0);
        Game.ClearBrands(player);
    }
}
