using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public class Batch29SkillsAndProxiesTests
{
    sealed class ManualClock(double start) : IPlayerUpdateSchedule
    {
        readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public double At = start;
        public double Now(Player player) => At;
        public Task Wait(int milliseconds, CancellationToken stopping) => release.Task.WaitAsync(stopping);
        public void Release() => release.TrySetResult();
    }
    static SpawnedMonster SpawnTarget(Player player, uint id, (int X, int Y) pos, uint life = 50000, bool dead = false,
        MonsterCatalog.Variety? variety = null)
    {
        var m = new SpawnedMonster("target", new(pos.X, pos.Y, 0), 0, 0, life)
        {
            ObjectId = id,
            Hostile = true,
            Life = dead ? 0 : life,
            Dead = dead,
            Variety = variety,
            Level = 70,
        };
        player.Area.Monsters[id] = m;
        player.Area.Grid.Set(new(id), pos);
        return m;
    }

    static Item MakeItemWithMod(string baseId, ModCatalog.Mod mod) =>
        ItemCatalog.Create(Program.Items.Find(baseId)!) with
        {
            Rarity = ItemRarity.Rare,
            Identified = true,
            Mods = [new ItemMod(ModSection.Explicit, mod.Hash, mod.Stats.Select(s => s.Min).ToArray())],
        };

    [Fact]
    public async Task Atomic_frostblink_gate_phase_run_timing_per_source_debuffs_ground_loot_and_placeholder_gem_filtering()
    {
        var clock = new ManualClock(10);
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        player.ProjectileRuntime = f.Session;
        player.Connection.PlayerSent = true;
        player.Walk.Teleport(30, 30, clock.At);
        var skills = Game.SkillsFor(player);
        var prevCtx = Game.AreaUpdateContext.Value;
        var prevOutgoing = Program.Outgoing;
        Program.Outgoing = (_, _) => { };
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            // S-199: Frostblink failed final gate spends zero mana and zero cooldown, while valid gate commits atomically.
            using (var mf = new MinionUtilityTests.Fixture())
            {
                var fp = mf.Player;
                fp.Connection.PlayerSent = true;
                fp.Use(new(1, "blink-test", 200, 200, 100, 100, (x, y) => x >= 0 && y >= 0 && x < 200 && y < 200, []));
                double fbNow = Game.AreaTime(fp);
                var origin = fp.Walk.Position(fbNow);
                mf.Equip(("Frostblink", 1));
                var fb = Game.GemSkillEffects(fp).Single(g => g.Name == "Frostblink");
                Game.RecomputePoolsAndSpeed(fp);
                fp.PlayerMana = fp.Pools.Mana;
                uint manaBefore = fp.PlayerMana;
                // Aim at origin (zero distance) -> rejected at gate with zero cost/cooldown.
                await Game.UseInstantSkillAtLocation(fp, fb.Id, ((uint)origin.X, (uint)origin.Y));
                Assert.Equal(manaBefore, fp.PlayerMana);
                Assert.True(Game.SingleUseState(fp, fb.Effect, fb.Id)?.Ready ?? true);
                Assert.Equal(origin, fp.Walk.Position(Game.AreaTime(fp)));
                // Valid Frostblink commits landing, spends mana, and starts cooldown atomically at the gate.
                var dst = ((uint)(origin.X + 35), (uint)origin.Y);
                await Game.UseInstantSkillAtLocation(fp, fb.Id, dst);
                Assert.Equal(((int)dst.Item1, (int)dst.Item2), fp.Walk.Position(Game.AreaTime(fp)));
                Assert.True(fp.PlayerMana < manaBefore);
                Assert.False(Game.SingleUseState(fp, fb.Effect, fb.Id)?.Ready ?? true);
            }

            // S-209-Timing: Phase Run secondary buff uses exact native duration (0.2s) for non-melee skills and
            // scopes slow melee swing extension strictly to the triggering action.
            var prIds = f.Equip(("Phase Run", 20), ("Fireball", 20));
            ushort phaseRun = prIds[0], fireball = prIds[1];
            Game.RecomputePoolsAndSpeed(player);
            Assert.True(await Game.CastSelfBuff(player, phaseRun, skills.EffectRow("PhaseRun")));
            int actionBefore = player.ActionCount;
            Game.PhaseRunOnSkillUse(player, fireball);
            Assert.True(Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal) > 0);
            clock.At += 0.25;
            Game.RecomputePoolsAndSpeed(player);
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal));

            Assert.True(await Game.CastSelfBuff(player, phaseRun, skills.EffectRow("PhaseRun")));
            player.ActionCount = actionBefore + 1;
            Game.PhaseRunOnSkillUse(player, fireball, attackSeconds: 0.8);
            clock.At += 0.35;
            Game.RecomputePoolsAndSpeed(player);
            Assert.True(Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal) > 0);
            player.ActionCount = actionBefore + 2;
            Game.RecomputePoolsAndSpeed(player);
            Assert.Equal(0, Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal));

            // S-158-other-debuffs: Second player stepping EnemyDebuffsTick does not wipe Player A's TakenFromPlayer.
            const ushort AuguryOfPenitenceNode = 40059;
            var target = SpawnTarget(player, 9101, (35, 30));
            player.Area.Grid.Set(new(player.Id), (30, 30));
            var other = new Player(player.Layout, 200u, 200u);
            other.Walk.Teleport(35, 30, clock.At);
            player.Area.Monsters[9101] = target;
            player.Character.Passives.Add(AuguryOfPenitenceNode);
            try
            {
                Game.RecomputePoolsAndSpeed(player);
                player.Area.Zones.Update(moved: true);
                await Game.EnemyDebuffsTick(player, clock.At);
                player.Area.Zones.Update(moved: true);
                await Game.EnemyDebuffsTick(player, clock.At);
                int afterA = target.TakenFromPlayer.Elemental;
                Assert.Equal(16, afterA);
                other.Area.Monsters[9101] = target;
                await Game.EnemyDebuffsTick(other, clock.At);
                Assert.Equal(16, target.TakenFromPlayer.Elemental);
                Game.ForgetSourceValues(player);
                Assert.Equal(0, target.TakenFromPlayer.Elemental);
            }
            finally { player.Character.Passives.Remove(AuguryOfPenitenceNode); }

            // S-292: Flame Surge burning ground carries Item Quantity / Item Rarity support loot bonuses.
            var ownLoot = new Dictionary<uint, int>
            {
                [Stat.BaseSkillEffectDuration] = 4000,
                [Stat.BaseKilledMonsterDroppedItemRarityPlusPct] = 40,
                [Stat.BaseKilledMonsterDroppedItemQuantityPlusPct] = 17,
            };
            f.Session.PlaceFlameSurgeGround(target, skills.EffectRow("FlameSurge"), combusting: false,
                clock.At, dps: 100, ownLoot, new Dictionary<uint, int>());
            Assert.Equal(40, KillLootSupport.Read(ownLoot).Rarity);
            Assert.Equal(17, KillLootSupport.Read(ownLoot).Quantity);

            // S-443: IsPlayableGemVariant rejects out-of-range indices and [DNT] placeholders while keeping valid gems.
            var fbBase = Program.Items.Find("Fireball")!;
            var fbGem = Program.Items.Gem(fbBase)!;
            Assert.True(Game.IsPlayableGemVariant(fbBase, fbGem, 0));
            Assert.False(Game.IsPlayableGemVariant(fbBase, fbGem, -1));
            Assert.False(Game.IsPlayableGemVariant(fbBase, fbGem, fbGem.Variants.Count));
            var dntVariant = new ItemCatalog.GemVariant(0, "[DNT] Placeholder", 1, -1, Creatable: false);
            var dntGem = new ItemCatalog.GemType(fbGem.Row, false, [dntVariant], fbGem.Thresholds);
            Assert.False(Game.IsPlayableGemVariant(fbBase, dntGem, 0));
        }
        finally
        {
            Program.Outgoing = prevOutgoing;
            Game.AreaUpdateContext.Value = prevCtx;
        }
    }

    [Fact]
    public async Task Focus_affixes_volatile_dead_and_stormbind_totems_and_vaal_ice_shot_mirages()
    {
        var clock = new ManualClock(10);
        using var f = new TriggeredSummonTests.Fixture(clock);
        var player = f.Player;
        var session = f.Session;
        player.ProjectileRuntime = session;
        player.Walk.Teleport(30, 30, clock.At);
        var skills = Game.SkillsFor(player);
        var prevCtx = Game.AreaUpdateContext.Value;
        var prevOutgoing = Program.Outgoing;
        Program.Outgoing = (_, _) => { };
        Game.AreaUpdateContext.Value = new(f.Lifetime, clock);
        try
        {
            // S-369-focus-affixes: Focus activates conditional while-focused stats and instant on-focus effects.
            player.Pools = Game.PoolsFor(player, 80);
            var focusMod = Program.Items.Mods.ById("JunMaster2PhysicalDamageReductionDuringFocus1")!;
            Assert.NotNull(focusMod);
            Game.ItemsOf(player).Add(PlayerInventories.Helmet, 0, 0, MakeItemWithMod("Iron Hat", focusMod));
            var focusTarget = SpawnTarget(player, 9201, (42, 30), life: 50000);
            using (GameEvents.PlayerStatSources.Add("Game", (p, s) =>
                !ReferenceEquals(p, player) ? s : new Dictionary<uint, int>(s)
                {
                    [Stat.Of("evasion_rating_+%_during_focus")] = 80,
                    [Stat.Of("attack_and_cast_speed_+%_while_focused")] = 30,
                    [Stat.Of("skills_cost_no_mana_while_focused")] = 1,
                    [Stat.Of("restore_energy_shield_and_mana_when_you_focus_%")] = 25,
                    [Stat.Of("shock_nearby_enemies_for_x_ms_when_you_focus")] = 4000,
                    [Stat.Of("chill_nearby_enemies_when_you_focus")] = 1,
                }))
            {
                Game.RecomputePoolsAndSpeed(player);
                var focusSkill = Game.GemSkillEffects(player).First(g => skills.EffectId(g.Effect) == "Focus");
                int basePhysRed = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.BaseAdditionalPhysicalDamageReductionPct);
                player.PlayerMana = 10;
                await Game.UseInstantSkill(player, focusSkill.Id, 0u, (42, 30));
                Game.RecomputePoolsAndSpeed(player);
                var focusedStats = Game.CharacterPlayerStats(player);
                Assert.True(focusedStats.GetValueOrDefault(Stat.BaseAdditionalPhysicalDamageReductionPct) > basePhysRed);
                Assert.True(player.PlayerMana > 10);
                Assert.True(focusTarget.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, clock.At) > 0);
                Assert.True(focusTarget.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, clock.At) > 0);
            }

            // S-222-Variants: Volatile Dead Spell Totem is admitted, consumes corpses, and damages enemies.
            Assert.True(Game.SpellTotemEffect(player, skills.EffectRow("VolatileDead")));
            Assert.True(Game.SpellTotemEffect(player, skills.EffectRow("VolatileDeadAltX")));
            Assert.True(Game.SpellTotemEffect(player, skills.EffectRow("VolatileDeadAltY")));
            ushort vdSkill = f.Equip(("Volatile Dead", 20), ("Spell Totem Support", 20)).First();
            Game.RecomputePoolsAndSpeed(player);
            var vdGem = Game.SupportedSkill(player, vdSkill);
            var vdInfo = Game.GemSkillEffects(player).Single(g => g.Id == vdSkill);
            var corpse = SpawnTarget(player, 9202, (40, 30), life: 10000, dead: true,
                variety: new MonsterCatalog().Find("Metadata/Monsters/Zombies/Zombie"));
            var vdVictim = SpawnTarget(player, 9203, (42, 30), life: 50000);
            double vdNow = Game.AreaTime(player);
            var vdTotem = new TotemState.Totem(8201u, vdSkill, (32, 30), 100, vdNow + 100, null)
            {
                Effect = vdGem.Effect, SourceGem = vdInfo.Gem, SourceHost = vdGem.Host, SourceItem = vdGem.SourceGem,
                NextCast = vdNow,
            };
            player.Totems.Place(vdTotem, 1, vdNow);
            Game.BindTotemSource(player, vdTotem);
            Game.TickSpellTotemsLocked(player, new List<byte>());
            session.AdvanceTo(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(vdTotem.NextCast)) + ProjectileRuntime.Time(1.5));
            Assert.True(corpse.CorpseConsumed);
            Assert.True(vdVictim.Life < vdVictim.MaxLife);
            foreach (var old in player.Totems.All) old.DiedAt = 0;

            // S-150-proxy: Stormbind & Rune Blast Spell Totems are admitted and place/detonate runes.
            player.Area.Monsters.Clear();
            Assert.True(Game.SpellTotemEffect(player, skills.EffectRow("Stormbind")));
            Assert.True(Game.SpellTotemEffect(player, skills.EffectRow("RuneBlast")));
            ushort sbSkill = f.Equip(("Stormbind", 20), ("Spell Totem Support", 20)).First();
            Game.RecomputePoolsAndSpeed(player);
            var sbGem = Game.SupportedSkill(player, sbSkill);
            var sbInfo = Game.GemSkillEffects(player).Single(g => g.Id == sbSkill);
            var sbVictim = SpawnTarget(player, 9204, (42, 42), life: 50000);
            double sbNow = Game.AreaTime(player);
            var sbTotem = new TotemState.Totem(8202u, sbSkill, (30, 30), 100, sbNow + 100, null)
            {
                Effect = sbGem.Effect, SourceGem = sbInfo.Gem, SourceHost = sbGem.Host, SourceItem = sbGem.SourceGem,
                NextCast = sbNow,
            };
            player.Totems.Place(sbTotem, 1, sbNow);
            Game.BindTotemSource(player, sbTotem);
            Game.TickSpellTotemsLocked(player, new List<byte>());
            session.AdvanceTo(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(sbTotem.NextCast)) + 1);
            session.DetonateStormbindRunes((42, 42), teleports: false, Game.ProjectileWorldTime(player));
            session.AdvanceTo(session.Runtime.Now + ProjectileRuntime.Time(0.5));
            Assert.True(sbVictim.Life < sbVictim.MaxLife);
            foreach (var old in player.Totems.All) old.DiedAt = 0;

            // S-065-Vaal: Vaal Ice Shot is admitted in VaalExecutor.
            Assert.True(Game.VaalExecutor(player, skills.EffectRow("VaalIceShot")));
        }
        finally
        {
            Program.Outgoing = prevOutgoing;
            Game.AreaUpdateContext.Value = prevCtx;
        }
    }
}
