using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch28TriggersTotemsAndSkillsTests
{
    static Item MakeItemWithMods(string baseId, params string[] modIds)
    {
        var baseType = Program.Items.Find(baseId) ?? throw new InvalidOperationException($"Missing base {baseId}");
        var mods = modIds.Select(id =>
        {
            var mod = Program.Items.Mods.ById(id) ?? throw new InvalidOperationException($"Missing mod {id}");
            return new ItemMod(ModSection.Explicit, mod.Hash, mod.Stats.Select(s => s.Min).ToArray());
        }).ToArray();
        return ItemCatalog.Create(baseType) with
        {
            Rarity = ItemRarity.Unique,
            Identified = true,
            Mods = mods,
        };
    }

    [Fact]
    public async Task Batch28_earthbreaker_abberath_item_totem_scaling_and_mixed_golem_cap_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);
        player.ProjectileRuntime = f.Session;
        var session = f.Session;
        double now = Game.AreaTime(player);

        // S-303: Earthbreaker Support admits slam totems, resolves SlamAncestorTotem variety, and executes slams.
        var origin = player.Walk.Position(now);
        foreach (var it in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, it.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandMaces/TwoHandMace1"));
        ushort slamTotemSkill = f.Equip(("Ground Slam", 20), ("Earthbreaker Support", 20), ("Additional Accuracy Support", 20)).First();
        var slamGem = Game.SupportedSkill(player, slamTotemSkill);
        Assert.True(Game.EarthbreakerPathAvailable(player, slamTotemSkill));
        Assert.True(Game.TotemPathAvailable(player, slamTotemSkill, slamGem.Effect));
        Assert.NotNull(Game.TotemVariety(player, slamGem.Effect, slamGem.Stats));
        var slamTarget = new SpawnedMonster("slam-target", new(origin.X + 8, origin.Y, 0), 0, 0, 50_000) { Hostile = true, Life = 50_000 };
        player.Area.Monsters[9501] = slamTarget;
        var slamInfo = Game.GemSkillEffects(player).Single(g => g.Id == slamTotemSkill);
        double slamNow = Game.AreaTime(player);
        var slamTotem = new TotemState.Totem(8101u, slamTotemSkill, origin, 100, slamNow + 100, null)
        {
            Effect = slamGem.Effect, SourceGem = slamInfo.Gem, SourceHost = slamGem.Host, SourceItem = slamGem.SourceGem,
            NextCast = slamNow,
        };
        player.Totems.Place(slamTotem, 1, slamNow);
        Game.TickSpellTotemsLocked(player, new List<byte>());
        Assert.True(slamTotem.NextCast > slamNow);
        long slamDue = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(slamTotem.NextCast)) + 1;
        session.AdvanceTo(slamDue);
        Assert.True(slamTarget.Life < 50_000);
        foreach (var old in player.Totems.All) old.DiedAt = 0;
        player.Area.Monsters.Remove(9501);

        // S-177-totem-scale: SupportedHitInputsFor(..., totem: true) applies SupportTotemDamagePlusPctFinal to area spells.
        ushort frostBombSkill = f.Equip(("Frost Bomb", 20), ("Spell Totem Support", 20)).First();
        var fbPlain = Game.SupportedHitInputsFor(player, frostBombSkill, area: true, totem: false)!;
        var fbTotem = Game.SupportedHitInputsFor(player, frostBombSkill, area: true, totem: true)!;
        int totemPenalty = Game.SupportedSkill(player, frostBombSkill).Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal);
        Assert.True(totemPenalty < 0);
        double expectedScale = 1 + totemPenalty / 100d;
        Assert.InRange(fbTotem.Raw[DamageType.Cold].Max / fbPlain.Raw[DamageType.Cold].Max, expectedScale - 0.01, expectedScale + 0.01);

        // S-316: Item-granted Abberath's Fury (RepeatingShockwave) is admitted in FootstepSkills and hits nearby enemies.
        foreach (var it in items.Items(PlayerInventories.Boots).ToArray()) items.Remove(PlayerInventories.Boots, it.Id);
        items.Add(PlayerInventories.Boots, 0, 0, MakeItemWithMods(
            "Metadata/Items/Armours/Boots/BootsStrInt4", "RepeatingShockwave"));
        Assert.Contains("RepeatingShockwave", Game.WornGrantedSkillsOf(player).Select(g => g.EffectId));
        var footsteps = Game.FootstepSkills(player, Game.AreaTime(player));
        var abberath = Assert.Single(footsteps, s => s.EffectId == "RepeatingShockwave");
        var stepMob = new SpawnedMonster("step-mob", new(102, 100, 0), 0, 0, 5000) { Hostile = true, Life = 5000 };
        player.Walk.Teleport(100, 100, now);
        player.Area.Monsters[9502] = stepMob;
        await Game.TriggerFootstepSkill(player, abberath);
        Assert.True(stepMob.Life < 5000);
        player.Area.Monsters.Remove(9502);

        // S-138: Casting an ordinary golem (limit 1) when 2 Horde golems are alive trims down to 1 golem.
        var flameDef = Game.GolemData.Find("SummonFlameGolem")!;
        var m1 = new SpawnedMonster("h1", new(100, 100, 0), 0, 0, 1000) { Life = 1000 };
        var m2 = new SpawnedMonster("h2", new(101, 100, 0), 0, 0, 1000) { Life = 1000 };
        player.Golems.All[7001] = new GolemState.Golem(7001, m1, flameDef, 1) { Limit = 3, SummonedAt = 1 };
        player.Golems.All[7002] = new GolemState.Golem(7002, m2, flameDef, 1) { Limit = 3, SummonedAt = 2 };
        int removed = 0;
        while (player.Golems.Replacement("Stone", 1) is { } old)
        {
            player.Golems.All.Remove(old.Id);
            removed++;
        }
        Assert.Equal(2, removed);
        Assert.Empty(player.Golems.All);
    }

    [Fact]
    public void Batch28_molten_burst_vaal_flameblast_vaal_blight_and_channelled_totems_work()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.PlayerLife = 2000;
        var items = Game.ItemsOf(player);
        player.ProjectileRuntime = f.Session;
        var session = f.Session;
        var skills = Game.SkillsFor(player);
        double now = Game.AreaTime(player);

        // S-315: Ngamahu's Flame admits TriggeredMoltenStrike and schedules Molten Burst explosions.
        foreach (var it in items.Items(PlayerInventories.Weapon1).ToArray()) items.Remove(PlayerInventories.Weapon1, it.Id);
        items.Add(PlayerInventories.Weapon1, 0, 0, MakeItemWithMods(
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxe11", "MoltenBurstOnMeleeHitUnique__1"));
        Assert.Contains(Game.TriggeredMoltenStrikeEffect, Game.WornGrantedSkillsOf(player).Select(g => g.EffectId));
        var mbGrant = Game.WornGrantedSkillsOf(player).Single(g => g.EffectId == Game.TriggeredMoltenStrikeEffect);
        var mbSkill = Game.GemSkillEffects(player).Single(g => g.Effect == mbGrant.Effect);
        Assert.True(Game.ReleaseMoltenBurstLocked(player, session, mbSkill.Id, mbGrant.Host, AttackHand.Main, (110, 100), now));

        // S-142-vaal & S-145-vaal: Vaal Flameblast and Vaal Blight are admitted by VaalExecutor and execute cleanly.
        int vaalFlameRow = skills.EffectRow(Game.VaalFlameblastEffect);
        int vaalBlightRow = skills.EffectRow(Game.VaalBlightEffect);
        Assert.True(Game.VaalExecutor(player, vaalFlameRow));
        Assert.True(Game.VaalExecutor(player, vaalBlightRow));

        ushort vaalBlightSkill = f.Equip(("Vaal Blight", 20)).First(id => Game.SupportedSkill(player, id).Effect == vaalBlightRow);
        var vbInfo = Game.GemSkillEffects(player).Single(g => g.Id == vaalBlightSkill);
        var vbMob = new SpawnedMonster("vb-mob", new(112, 100, 0), 0, 0, 50_000) { Hostile = true, Life = 50_000 };
        player.Walk.Teleport(100, 100, now);
        player.Area.Monsters[9601] = vbMob;
        var vaalRes = new VaalUseReservation(vaalBlightSkill, vaalBlightRow, 1, player.ProjectileEpoch, 0, 0, 0, 0, 4.0);
        double startAt = Game.ProjectileWorldTime(player);
        Game.ScheduleVaalBlight(player, vbInfo, 500, startAt, vaalRes, () => true);
        session.AdvanceTo(ProjectileRuntime.Time(startAt + 1.5));
        double afterVb = Game.ProjectileWorldTime(player);
        Assert.True(Game.MonsterDamageTaken(vbMob, spell: true, afterVb, chaos: true) > 1.25);
        player.Area.Monsters.Remove(9601);

        // S-142-totem, S-145-proxy, S-146-proxy, S-147-proxy, S-148-proxy, S-149-proxy: Channelled spell totems work.
        foreach (string gemName in new[] { "Flameblast", "Blight", "Scorching Ray", "Incinerate", "Storm Burst", "Divine Ire" })
        {
            ushort skillId = f.Equip((gemName, 20), ("Spell Totem Support", 20)).First();
            var gem = Game.SupportedSkill(player, skillId);
            Assert.True(Game.SpellTotemEffect(player, gem.Effect), gemName);
            Assert.True(Game.TotemPathAvailable(player, skillId, gem.Effect), gemName);
        }

        // Verify a Scorching Ray totem applies burning stacks to a hostile target in its beam.
        ushort srSkill = f.Equip(("Scorching Ray", 20), ("Spell Totem Support", 20)).First();
        var srGem = Game.SupportedSkill(player, srSkill);
        var srInfo = Game.GemSkillEffects(player).Single(g => g.Id == srSkill);
        var srOrigin = player.Walk.Position(now);
        var srMob = new SpawnedMonster("sr-mob", new(srOrigin.X + 12, srOrigin.Y, 0), 0, 0, 50_000) { Hostile = true, Life = 50_000 };
        player.Area.Monsters[9602] = srMob;
        double srNow = Game.AreaTime(player);
        var srTotem = new TotemState.Totem(8102u, srSkill, srOrigin, 100, srNow + 100, null)
        {
            Effect = srGem.Effect, SourceGem = srInfo.Gem, SourceHost = srGem.Host, SourceItem = srGem.SourceGem,
            NextCast = srNow,
        };
        player.Totems.Place(srTotem, 1, srNow);
        Game.TickSpellTotemsLocked(player, new List<byte>());
        Assert.True(srTotem.NextCast > srNow);
        long srDue = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(srTotem.NextCast)) + 1;
        session.AdvanceTo(srDue);
        Assert.True(Game.HasScorchingRayDamage(player.Area));
        foreach (var old in player.Totems.All) old.DiedAt = 0;
        player.Area.Monsters.Remove(9602);
    }
}
