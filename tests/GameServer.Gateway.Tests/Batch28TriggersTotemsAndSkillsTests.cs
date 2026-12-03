using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch28TriggersTotemsAndSkillsTests
{
    sealed class CastClock : IPlayerUpdateSchedule
    {
        public double At = 1;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping)
        {
            stopping.ThrowIfCancellationRequested();
            At += milliseconds / 1000d;
            return Task.CompletedTask;
        }
    }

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
        using var accuracy = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (ReferenceEquals(owner, player)) stats[Stat.ResoluteTechnique] = 1;
            return stats;
        });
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
        var behind = new SpawnedMonster("behind-slam", new(origin.X - 12, origin.Y, 0), 0, 0, 50_000) { Hostile = true, Life = 50_000 };
        player.Area.Monsters[9501] = slamTarget;
        player.Area.Monsters[9505] = behind;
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
        long slamDue = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(slamTotem.NextCast + .3));
        session.AdvanceTo(slamDue);
        Assert.True(slamTarget.Life < 50_000);
        Assert.Equal(50_000u, behind.Life);
        foreach (var old in player.Totems.All) old.DiedAt = 0;
        player.Area.Monsters.Remove(9501);
        player.Area.Monsters.Remove(9505);

        var quakeType = Program.Items.FindGem("Earthquake")!.Value;
        var quakeGem = ItemCatalog.Create(quakeType.Type) with
        {
            GemVariant = quakeType.Variant.Index,
            GemExperience = Program.Items.Gem(quakeType.Type)!.ExperienceFor(20),
        };
        items.Add(PlayerInventories.Boots, 0, 0, MakeItemWithMods("Vaal Greaves", "OneAncestorTotemBuffUnique__1") with
        {
            Sockets = [new ItemSocket(SocketColour.Red, quakeGem)],
            Links = [1],
        });
        ushort quake = Game.GemSkillEffects(player).Single(g => g.Name == "Earthquake").Id;
        Assert.True(Game.EarthbreakerPathAvailable(player, quake));
        Assert.Equal(1, Game.SupportedSkill(player, quake).Stats.GetValueOrDefault(Stat.IsPlayerEarthquake));
        var updates = Game.AreaUpdateContext.Value;
        var clock = new CastClock { At = Math.Max(Game.ProjectileWorldTime(player), 1) };
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            Assert.True(await Game.CastGemSkill(player, quake, origin, (origin.X + 4, origin.Y)));
            var quakeTotem = Assert.Single(player.Totems.All, t => t.SkillId == quake && t.DiedAt is null);
            var quakeTarget = new SpawnedMonster("quake-target", new(quakeTotem.At.X + 4, quakeTotem.At.Y, 0), 0, 0, 50_000)
                { Hostile = true, Life = 50_000 };
            player.Area.Monsters[9501] = quakeTarget;
            clock.At = Math.Max(clock.At, quakeTotem.NextCast) + .1;
            Game.TickSpellTotemsLocked(player, new List<byte>());
            Assert.True(quakeTotem.NextCast > clock.At);
            double contact = quakeTotem.NextCast;
            session.AdvanceTo(ProjectileRuntime.Time(contact) + 1);
            double firstLife = quakeTarget.Life;
            Assert.True(firstLife < 50_000);
            session.AdvanceTo(ProjectileRuntime.Time(contact + 2));
            Assert.True(quakeTarget.Life < firstLife, $"Aftershock at t={Game.ProjectileWorldTime(player)}: life {firstLife} -> {quakeTarget.Life}, totem current {Game.SpellTotemCurrent(player, quakeTotem)}");
            quakeTotem.DiedAt = 0;
            player.Area.Monsters.Remove(9501);
        }
        finally { Game.AreaUpdateContext.Value = updates; }

        // S-177-totem-scale: SupportedHitInputsFor(..., totem: true) applies SupportTotemDamagePlusPctFinal to area spells.
        ushort frostBombSkill = f.Equip(("Frost Bomb", 20), ("Spell Totem Support", 20)).First();
        var fbPlain = Game.SupportedHitInputsFor(player, frostBombSkill, area: true, totem: false)!;
        var fbTotem = Game.SupportedHitInputsFor(player, frostBombSkill, area: true, totem: true)!;
        int totemPenalty = Game.SupportedSkill(player, frostBombSkill).Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal);
        Assert.True(totemPenalty < 0);
        double expectedScale = 1 + totemPenalty / 100d;
        Assert.InRange(fbTotem.Raw[DamageType.Cold].Max / fbPlain.Raw[DamageType.Cold].Max, expectedScale - 0.01, expectedScale + 0.01);

        ushort orb = f.Equip(("Orb of Storms", 20), ("Spell Totem Support", 20)).First();
        using (GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (ReferenceEquals(owner, player))
            {
                stats[Stat.BaseChanceToIgnitePct] = 100;
                stats[Stat.BaseChanceToPoisonOnHitPct] = 100;
                stats[Stat.AllDamageCanIgnite] = 1;
                stats[Stat.AllDamageCanPoison] = 1;
            }
            return stats;
        }))
        {
            Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
            try
            {
                clock.At = Game.ProjectileWorldTime(player) + .25;
                int effect = Game.SupportedSkill(player, orb).Effect;
                Assert.True(Game.TryBeginSkillCooldownUse(player, orb, effect, Game.CooldownForSkill(player, orb),
                    false, () => { }, out var use));
                Assert.True(await Game.CastGemSkill(player, orb, origin, (origin.X + 4, origin.Y), cooldownUse: use));
                var orbTotem = Assert.Single(player.Totems.All, t => t.SkillId == orb && t.DiedAt is null);
                var victim = new SpawnedMonster("orb-target", new(orbTotem.At.X + 4, orbTotem.At.Y, 0), 0, 0, 50_000)
                    { Hostile = true, Life = 50_000 };
                player.Area.Monsters[9503] = victim;
                clock.At = Math.Max(clock.At, orbTotem.NextCast) + .1;
                Game.TickSpellTotemsLocked(player, new List<byte>());
                Assert.True(orbTotem.NextCast > clock.At);
                session.AdvanceTo(ProjectileRuntime.Time(orbTotem.NextCast) + 1);
                double pulse = Game.SupportedSkill(player, orb).Stats.GetValueOrDefault(Stat.OrbOfStormsBaseBoltFrequencyMs) / 1000d;
                session.AdvanceTo(ProjectileRuntime.Time(orbTotem.NextCast + pulse + .02));
                Assert.True(victim.Life < 50_000);
                Assert.True(victim.Ignites.Burning);
                Assert.Equal(1, victim.Poisons.Stacks(Game.ProjectileWorldTime(player)));
                orbTotem.DiedAt = 0;
                player.Area.Monsters.Remove(9503);
            }
            finally { Game.AreaUpdateContext.Value = updates; }
        }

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
        f.Equip(("Summon Flame Golem of Hordes", 20), ("Summon Stone Golem", 20));
        var golemSkills = Game.GemSkillEffects(player);
        ushort hordes = golemSkills.Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "SummonFlameGolemAltX").Id;
        ushort ordinary = golemSkills.Single(g => Game.SkillsFor(player).EffectId(g.Effect) == "SummonStoneGolem").Id;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            await SummonGolem(hordes, (104, 100));
            clock.At += 8;
            await SummonGolem(hordes, (106, 100));
            var previousGolems = player.Golems.All.Keys.ToArray();
            Assert.Equal(2, previousGolems.Length);
            await SummonGolem(ordinary, (108, 100));
            var golem = Assert.Single(player.Golems.All).Value;
            Assert.DoesNotContain(golem.Id, previousGolems);
        }
        finally { Game.AreaUpdateContext.Value = updates; }

        async Task SummonGolem(ushort skill, (int X, int Y) aim)
        {
            int effect = Game.SupportedSkill(player, skill).Effect;
            Assert.True(Game.TryBeginSkillCooldownUse(player, skill, effect, Game.CooldownForSkill(player, skill),
                false, () => { }, out var use));
            Assert.True(await Game.CastGemSkill(player, skill, (100, 100), aim, cooldownUse: use));
        }
    }

    [Fact]
    public async Task Batch28_molten_burst_vaal_flameblast_vaal_blight_and_channelled_totems_work()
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
        f.Equip(("Heavy Strike", 20), ("Spectral Throw", 20), ("Concentrated Effect Support", 20));
        Assert.Contains(Game.TriggeredMoltenStrikeEffect, Game.WornGrantedSkillsOf(player).Select(g => g.EffectId));
        var mbGrant = Game.WornGrantedSkillsOf(player).Single(g => g.EffectId == Game.TriggeredMoltenStrikeEffect);
        var mbSkill = Game.GemSkillEffects(player).Single(g => g.Effect == mbGrant.Effect);
        Assert.Equal((17000, 17000), skills.DamageCoefficients(mbSkill.Effect, mbSkill.Level));
        Assert.Equal((20000, 20000), skills.DamageCoefficients(mbSkill.Effect, 20));
        Assert.Contains(Game.SupportedSkill(player, mbSkill.Id).Supports, support => support.Effect.Id == "SupportConcentratedEffect");
        Assert.True(Game.ReleaseMoltenBurstLocked(player, session, mbSkill.Id, mbGrant.Host, AttackHand.Main, (110, 100), now));
        Assert.False(Game.ReleaseMoltenBurstLocked(player, session, mbSkill.Id, mbGrant.Host, AttackHand.Main, (110, 100), now + .149));
        Assert.True(Game.ReleaseMoltenBurstLocked(player, session, mbSkill.Id, mbGrant.Host, AttackHand.Main, (110, 100), now + .151));

        // S-142-vaal & S-145-vaal: Vaal Flameblast and Vaal Blight are admitted by VaalExecutor and execute cleanly.
        int vaalFlameRow = skills.EffectRow(Game.VaalFlameblastEffect);
        int vaalBlightRow = skills.EffectRow(Game.VaalBlightEffect);
        Assert.True(Game.VaalExecutor(player, vaalFlameRow));
        Assert.True(Game.VaalExecutor(player, vaalBlightRow));

        var clock = new CastClock { At = 5 };
        var previousUpdates = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            using var vaalStats = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            {
                if (ReferenceEquals(owner, player))
                {
                    stats[Stat.NovaSpellsCastAtTargetLocation] = 1;
                    stats[Stat.HinderEnemyChaosDamageTakenPlusPct] = 10;
                }
                return stats;
            });
            var origin = (100, 100);
            var aim = (168, 100);
            player.Walk.Teleport(origin.Item1, origin.Item2, clock.At);
            var near = Target(9601, aim.Item1 + 28);
            var middle = Target(9602, aim.Item1 + 35);
            var far = Target(9603, aim.Item1 + 50);
            var byCaster = Target(9604, origin.Item1);
            var blight = await VaalCast("Vaal Blight", vaalBlightRow, origin, aim);
            await Advance(blight.Contact + .02);
            Assert.Equal(1.4, Taken(near), 3);
            Assert.Equal(1, Taken(middle));
            Assert.Equal(1, Taken(far));
            await Advance(blight.Contact + .37);
            Assert.Equal(1.4, Taken(middle), 3);
            Assert.Equal(1, Taken(far));
            await Advance(blight.Contact + .72);
            Assert.Equal(1.4, Taken(far), 3);
            Assert.Equal(1, Taken(byCaster));
            for (uint id = 9601; id <= 9604; id++) player.Area.Monsters.Remove(id);

            await Advance(clock.At + 10);
            SpawnedMonster[] rings = [Target(9611, 206), Target(9612, 200), Target(9613, 194),
                Target(9614, 188), Target(9615, 182)];
            var flame = await VaalCast("Vaal Flameblast", vaalFlameRow, origin, aim);
            for (int wave = 0; wave < rings.Length; wave++)
            {
                var life = rings.Select(m => m.Life).ToArray();
                await Advance(flame.Contact + (2 + 3 * wave) * flame.CastSeconds + .02);
                for (int i = 0; i < rings.Length; i++)
                    Assert.Equal(i >= wave, rings[i].Life < life[i]);
            }
            for (uint id = 9611; id <= 9615; id++) player.Area.Monsters.Remove(id);
        }
        finally { Game.AreaUpdateContext.Value = previousUpdates; }

        SpawnedMonster Target(uint id, int x) => player.Area.Monsters[id] = new("vaal-target", new(x, 100, 0), 0, 0, 1_000_000)
            { Hostile = true, Life = 1_000_000 };

        double Taken(SpawnedMonster target) => Game.MonsterDamageTaken(target, spell: true, clock.At, chaos: true);

        async Task Advance(double at)
        {
            clock.At = at;
            session.AdvanceTo(ProjectileRuntime.Time(at));
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Enqueue(() => { done.SetResult(); return Task.CompletedTask; });
            await done.Task;
        }

        async Task<(double Contact, double CastSeconds)> VaalCast(string name, int effect, (int X, int Y) from, (int X, int Y) to)
        {
            ushort skill = f.Equip((name, 20)).First(id => Game.SupportedSkill(player, id).Effect == effect);
            Game.RefreshVaalSouls(player);
            Assert.False(Game.TryBeginSkillCooldownUse(player, skill, effect, null, false, () => { }, out _));
            int cost = Assert.NotNull(skills.VaalBudget(effect, 20)).BaseCost;
            for (int i = 0; i < cost; i++) Assert.True(player.VaalSouls.Gain());
            Assert.True(Game.TryBeginSkillCooldownUse(player, skill, effect, null, false, () => { }, out var use));
            double seconds = Assert.NotNull(Game.CastMs(player, effect, skill)) / 1000d;
            double start = clock.At;
            Assert.True(await Game.CastGemSkill(player, skill, from, to, cooldownUse: use));
            Assert.Equal(0u, Assert.Single(player.VaalSouls.Read()).Current);
            return (start + seconds * Game.Animations.SpellAreaRelease(skills.ClassFor(player.Character.ClassRow).AnimatedObject), seconds);
        }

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
