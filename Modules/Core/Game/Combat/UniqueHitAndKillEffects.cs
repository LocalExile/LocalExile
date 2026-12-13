using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string CorrosionStatKey = "ceaseless_feast_corrosion";

    sealed class UniqueHitPlayerState
    {
        // Hand of the Fervent: Sacrificial Zeal buff (4s) + physical DoT per second + added spell physical damage.
        public double SacrificialZealUntil = double.NegativeInfinity;
        public double SacrificialZealDegenPerSecond;
        public int SacrificialZealAddedSpellPhys;

        // The Gull / Woodland Shrines: 10s internal cooldown + active lesser shrine buff.
        public double NextLesserShrineAt = double.NegativeInfinity;
        public double LesserShrineUntil = double.NegativeInfinity;
        public int LesserShrineKind; // 0=Brutal(+25% dmg), 1=Accelerating(+25% speed), 2=Impenetrable(+50% armour/eva), 3=Replenishing(+3% regen)

        // Arcane Retaliation: stunned while casting recently (4s).
        public double StunnedWhileCastingUntil = double.NegativeInfinity;

        // Replica Red Trail: last necrotic footprint position.
        public (int X, int Y) LastNecroticFootprint = (int.MinValue, int.MinValue);

        // Legacy of Fury: scorched death fire DoT zones (at, radius, dps, until).
        public readonly List<((int X, int Y) At, int Radius, double Dps, double Until)> ScorchExplosions = [];

        // Set when Corrosion or Malignant Madness is placed on nearby monsters so Advance checks expiry.
        public bool MayHaveMonsterStates;
    }

    sealed class UniqueHitMonsterState
    {
        // Ceaseless Feast: Corrosion stacks (max 30, 4s each; -5000 armour, -1000 evasion per stack).
        public int CorrosionStacks;
        public double CorrosionUntil = double.NegativeInfinity;

        // The Eternal Struggle: Malignant Madness on critical strike (Eater dominant, 4s).
        public double MalignantMadnessUntil = double.NegativeInfinity;

        // Legacy of Fury: fractional fire DoT accumulator across frames.
        public double ScorchDotCarry;
    }

    static readonly Store<Player, UniqueHitPlayerState> UniqueHitStates = new();
    static readonly RuleTable<SpawnedMonster, UniqueHitMonsterState> UniqueHitMonsterStates = new();

    static UniqueHitPlayerState UniqueHitStateOf(Player player) => UniqueHitStates.GetValue(player, static _ => new());
    static UniqueHitMonsterState UniqueHitMonsterStateOf(SpawnedMonster monster) => UniqueHitMonsterStates.GetOrCreateValue(monster);

    /// <summary>The Eternal Struggle (Searing Exarch dominant): returns 15% cull threshold when Exarch is dominant.</summary>
    internal static int EternalStruggleExarchCullThresholdPct(Player player, IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.LocalKillEnemyOnHitIfUnder15PctLifeIfSearingExarchDominant) != 0
        && EternalStruggleDominance(player).ExarchDominant
            ? 15
            : 0;

    /// <summary>Ceaseless Feast (Corrosion), Leper's Alms (Shared Suffering), and The Eternal Struggle (Eater Malignant Madness).</summary>
    internal static void OnUniqueHitPlayerHitMonsterLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> stats, bool isAttack, bool isCrit, bool inflictedElementalAilment, double now)
    {
        if (target.Dead || target.Life == 0) return;

        // Ceaseless Feast: Attacks have #% chance to inflict Corrosion on Hit (max 30 stacks, 4s; -5000 armour, -1000 evasion per stack).
        if (isAttack && stats.GetValueOrDefault(Stat.AttacksCorrosionOnHitPct) is int corrChance and > 0
            && RandomRolls.Chance(corrChance, 100, AreaRng(player)))
        {
            var mst = UniqueHitMonsterStateOf(target);
            mst.CorrosionStacks = mst.CorrosionUntil > now ? Math.Min(30, mst.CorrosionStacks + 1) : 1;
            mst.CorrosionUntil = now + 4.0;
            target.SetTemporaryStats(CorrosionStatKey, new Dictionary<uint, int>
            {
                [Stat.PhysicalDamageReductionRating] = -5000 * mst.CorrosionStacks,
                [Stat.EvasionRating] = -1000 * mst.CorrosionStacks,
            });
            UniqueHitStateOf(player).MayHaveMonsterStates = true;
        }

        // Leper's Alms (Shared Suffering): inflicting an elemental ailment removes elemental ailments from yourself.
        if (inflictedElementalAilment && stats.GetValueOrDefault(Stat.KeystoneSharedSuffering) != 0)
        {
            player.ElementalAilments.RemoveOrProtectChillFreeze(now, 0);
            player.ElementalAilments.RemoveOrProtectIgnite(now, 0);
            player.ElementalAilments.RemoveOrProtectShock(now, 0);
            RemovePlayerAlternateElementalAilments(player, now);
        }

        // The Eternal Struggle: Eater of Worlds dominant => Malignant Madness on critical strike.
        if (isCrit
            && stats.GetValueOrDefault(Stat.LocalInflictMalignantMadnessOnCriticalStrikePctIfEaterOfWorldsDominant) is int madChance and > 0
            && EternalStruggleDominance(player).EaterDominant
            && RandomRolls.Chance(madChance, 100, AreaRng(player)))
        {
            var mst = UniqueHitMonsterStateOf(target);
            mst.MalignantMadnessUntil = now + 4.0;
            target.SetTemporaryStats("eternal_struggle_madness", MalignantMadnessStats);
            UniqueHitStateOf(player).MayHaveMonsterStates = true;
        }
    }

    /// <summary>Inspects equipped Eldritch implicits on The Eternal Struggle to determine Searing Exarch vs Eater of Worlds dominance.</summary>
    static (bool ExarchDominant, bool EaterDominant) EternalStruggleDominance(Player player)
    {
        var mods = ItemsFor(player).Mods;
        int exarchTier = 0, eaterTier = 0;
        foreach (var entry in ItemsOf(player).EquipmentSnapshot())
        {
            if (IsInactive(player, entry.Item.Id)) continue;
            var local = PlainItemSum(entry.Item.Item, mods);
            if (local.GetValueOrDefault(Stat.LocalKillEnemyOnHitIfUnder15PctLifeIfSearingExarchDominant) == 0
                && local.GetValueOrDefault(Stat.LocalInflictMalignantMadnessOnCriticalStrikePctIfEaterOfWorldsDominant) == 0)
                continue;
            foreach (var mod in entry.Item.Item.Mods)
            {
                if (mod.Section != ModSection.Implicit || mods.ByHash(mod.Hash) is not { } row) continue;
                int tier = Math.Max(1, row.Level);
                if (row.Id.Contains("Cleansing", StringComparison.OrdinalIgnoreCase)
                    || row.Id.Contains("Exarch", StringComparison.OrdinalIgnoreCase)
                    || row.Id.Contains("Searing", StringComparison.OrdinalIgnoreCase))
                    exarchTier = Math.Max(exarchTier, tier);
                else if (row.Id.Contains("Tangle", StringComparison.OrdinalIgnoreCase)
                    || row.Id.Contains("Eater", StringComparison.OrdinalIgnoreCase))
                    eaterTier = Math.Max(eaterTier, tier);
            }
        }
        return (exarchTier > eaterTier, eaterTier > exarchTier);
    }

    /// <summary>Hand of the Fervent: grants Sacrificial Zeal for 4 seconds on skill activation.</summary>
    internal static void OnUniqueHitSkillUseLocked(Player player, int effect, bool activated,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!activated || player.PlayerLife == 0) return;
        if (stats.GetValueOrDefault(Stat.GainSacrificialZealOnSkillUsePctCostAsDamagePerMinute) is int zealPct and > 0)
        {
            var st = UniqueHitStateOf(player);
            int baseCost = 0;
            if (effect >= 0)
                foreach (var (k, v) in SkillsFor(player).EffectStats(effect, 1))
                    if (k == Stat.BaseManaCost) { baseCost = Math.Max(0, v); break; }
            int effectiveCost = Math.Max(1, baseCost);
            st.SacrificialZealDegenPerSecond = effectiveCost * (zealPct / 100.0) / 60.0;
            st.SacrificialZealAddedSpellPhys = effectiveCost / 4;
            bool wasActive = st.SacrificialZealUntil > now;
            st.SacrificialZealUntil = now + 4.0;
            if (!wasActive) MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    /// <summary>Hand of the Fervent: routes Sacrificial Zeal physical DoT through the player DoT pipeline.</summary>
    internal static int SacrificialZealPhysicalDotLocked(Player player, double from, double until,
        IReadOnlyDictionary<uint, int> stats, HashSet<DamageType> immunities)
    {
        if (!UniqueHitStates.TryGetValue(player, out var st) || st.SacrificialZealDegenPerSecond <= 0
            || st.SacrificialZealUntil <= from)
            return 0;
        double activeDt = Math.Max(0, Math.Min(until, st.SacrificialZealUntil) - from);
        double rate = st.SacrificialZealDegenPerSecond;
        if (until >= st.SacrificialZealUntil)
        {
            st.SacrificialZealDegenPerSecond = 0;
            st.SacrificialZealAddedSpellPhys = 0;
        }
        if (activeDt <= 0 || InTown(player) || InGracePeriod(player) || player.Immune
            || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0 || HardcoreProgressBlocked(player))
            return 0;
        return ApplyShiftedOverTimeDamageLocked(player, DamageType.Physical, rate * activeDt,
            from, until, stats, immunities, out _, out _);
    }

    static bool ApplyUniqueFireIndirectDamageLocked(Player player, uint id, SpawnedMonster enemy, (int X, int Y) centre,
        double rawFire, double now, string reason, DamageType? singleType = null, DamageType? dotType = null)
    {
        if (rawFire <= 0 || enemy.Effects.IsImmuneTo(DamageType.Fire)) return false;
        var resisted = DamageModel.Mitigate(DamagePacket.Of(DamageType.Fire, rawFire, rawFire),
            type => MonsterHitResistance(enemy, type, default, now));
        int damage = (int)Math.Round(resisted.MinTotal * MonsterDamageTaken(enemy, spell: false,
            now, elemental: true, hit: dotType is null));
        if (damage <= 0 || ApplyMonsterIndirectDamageLocked(player, enemy, damage, allyAt: centre,
            breakdown: resisted, singleType: singleType, damageOverTimeType: dotType) is not { } hit)
            return false;
        var session = ProjectilesFor(player);
        var order = HitOrder(player, player.Id);
        if (hit.Life == 0) SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        session.World(id, InstanceProtocol.LifeUpdate(id, hit.Life, orderKey: order.Key, checkpoint: order.Life),
            $"{reason} on monster 0x{id:x} for {damage}");
        long at = ProjectileRuntime.Time(now);
        if (hit.StageStarts) CommitProjectileBossStage(session, id, enemy, at);
        if (hit.Life == 0) CommitProjectileKill(session, id, enemy, at, AreaRng(player), playerKill: true);
        return true;
    }

    /// <summary>Torchoak Step: when a totem is hit, deal #% of totem's max life as AoE fire damage to nearby enemies.</summary>
    internal static void OnUniqueHitTotemHitLocked(Player player, TotemState.Totem totem, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.TotemPctMaximumLifeInflictedAsAoeFireDamageWhenHit);
        if (pct <= 0 || totem.MaxLife == 0) return;
        double rawFire = Math.Max(1.0, (double)totem.MaxLife * pct / 100.0);
        List<(uint Id, SpawnedMonster Enemy)>? targets = null;
        foreach (var (id, enemy) in player.Area.MonstersNear(totem.At, 25))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
            if (Dist(enemy.Walk.Position(now), totem.At) > 25) continue;
            (targets ??= []).Add((id, enemy));
        }
        if (targets is null) return;
        foreach (var (id, enemy) in targets)
            ApplyUniqueFireIndirectDamageLocked(player, id, enemy, totem.At, rawFire, now,
                "totem hit fire burst", singleType: DamageType.Fire);
    }

    /// <summary>Arcane Retaliation: records when player is stunned while casting.</summary>
    internal static void RecordUniqueHitPlayerStunnedWhileCastingLocked(Player player, double now)
    {
        UniqueHitStateOf(player).StunnedWhileCastingUntil = now + 4.0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>The Gull / Woodland Shrines &amp; Legacy of Fury death burn zones on monster kill.</summary>
    internal static void OnUniqueHitKillLocked(Player player, SpawnedMonster slain, double now,
        IReadOnlyDictionary<uint, int>? statsOverride = null)
    {
        if (!slain.Hostile) return;
        var stats = statsOverride ?? PlayerStatValues(player);
        var st = UniqueHitStateOf(player);

        // The Gull / Woodland Shrines: Summon Lesser Shrine on Kill (10s ICD).
        if (stats.GetValueOrDefault(Stat.LocalDisplayCastLevel1SummonLesserShrineOnKillPct) is int shrineChance and > 0
            && now >= st.NextLesserShrineAt
            && RandomRolls.Chance(shrineChance, 100, AreaRng(player)))
        {
            st.NextLesserShrineAt = now + 10.0;
            st.LesserShrineKind = AreaRng(player).Next(4);
            st.LesserShrineUntil = now + 30.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        // Legacy of Fury: Scorched enemies have #% chance to burn on death for 8% life as fire DoT.
        if (slain.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) > 0
            && stats.GetValueOrDefault(Stat.ScorchedEnemiesExplodeOnDeathFor8PctLifeAsFireDegenChance) is int expChance and > 0
            && RandomRolls.Chance(expChance, 100, AreaRng(player)))
        {
            double dps = slain.MaxLife * 0.08;
            st.ScorchExplosions.RemoveAll(z => z.Until <= now);
            st.ScorchExplosions.Add((slain.Walk.Position(now), 25, dps, now + 4.0));
        }
    }

    /// <summary>Advances timed unique effects: Replica Red Trail footprints, Legacy of Fury nearby scorch &amp; burn zones,
    /// and temporary monster debuff expiry.</summary>
    internal static void AdvanceUniqueHitEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        double dt = now - from;
        if (dt <= 0 || player.PlayerLife == 0) return;

        var st = UniqueHitStateOf(player);

        // Replica Red Trail: necrotic footprints while moving.
        if (stats.GetValueOrDefault(Stat.NecroticFootprintsFromItem) != 0)
        {
            var pos = player.Walk.Position(now);
            if (st.LastNecroticFootprint == (int.MinValue, int.MinValue) || Dist(pos, st.LastNecroticFootprint) >= 6)
                st.LastNecroticFootprint = pos;
        }

        // Legacy of Fury: nearby enemies are Scorched + scorch explosion burn zones, and temporary monster debuff expiry.
        bool nearbyScorch = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesScorched) != 0;
        if (nearbyScorch || st.ScorchExplosions.Count > 0 || st.MayHaveMonsterStates)
        {
            bool anyRemainingMonsterState = false;
            var origin = player.Walk.Position(now);
            st.ScorchExplosions.RemoveAll(z => z.Until <= now);
            List<(uint Id, SpawnedMonster Enemy, (int X, int Y) Pos)>? nearby = null;
            foreach (var (id, enemy) in player.Area.MonstersNear(origin, 70))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
                (nearby ??= []).Add((id, enemy, enemy.Walk.Position(now)));
            }
            if (nearby is not null)
            {
                foreach (var (id, enemy, epos) in nearby)
                {
                    if (nearbyScorch && Dist(epos, origin) <= 60)
                        AlternateAilmentWithoutHit(enemy.RuleAilments, AlternateKind.Scorch, now, stats.GetValueOrDefault, k => enemy.Effects[k]);
                    double burnRaw = 0;
                    foreach (var z in st.ScorchExplosions)
                        if (Dist(epos, z.At) <= z.Radius)
                            burnRaw += z.Dps * dt;
                    if (burnRaw > 0 && !enemy.Dead && enemy.Life > 0)
                    {
                        var mst = UniqueHitMonsterStateOf(enemy);
                        double total = burnRaw + mst.ScorchDotCarry;
                        int wholeRaw = (int)Math.Floor(total);
                        mst.ScorchDotCarry = total - wholeRaw;
                        if (wholeRaw > 0)
                            ApplyUniqueFireIndirectDamageLocked(player, id, enemy, epos, wholeRaw, now,
                                "scorch burn zone", dotType: DamageType.Fire);
                    }
                    if (UniqueHitMonsterStates.TryGetValue(enemy, out var state))
                    {
                        if (state.CorrosionStacks > 0 && now >= state.CorrosionUntil)
                        {
                            state.CorrosionStacks = 0;
                            enemy.RemoveTemporaryStats(CorrosionStatKey);
                        }
                        if (state.MalignantMadnessUntil > from && now >= state.MalignantMadnessUntil)
                        {
                            state.MalignantMadnessUntil = double.NegativeInfinity;
                            enemy.RemoveTemporaryStats("eternal_struggle_madness");
                        }
                        if (state.CorrosionStacks > 0 || state.MalignantMadnessUntil > now)
                            anyRemainingMonsterState = true;
                    }
                }
            }
            st.MayHaveMonsterStates = anyRemainingMonsterState;
        }
    }

    /// <summary>Applies derived and timed unique/notable stats in PlayerStatStep.Sources.</summary>
    internal static void ApplyUniqueHitPlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        // Stubborn Student: +Armour per 10 Unreserved Maximum Mana.
        int armourPer10Mana = Get(stats, Stat.ArmourPlusPer10UnreservedMaxMana);
        if (armourPer10Mana != 0)
        {
            long unreservedMana = Math.Max(0L, UnreservedMana(player));
            long steps = unreservedMana / 10;
            if (steps > 0) AddTo(stats, Stat.PhysicalDamageReductionRating, steps * armourPer10Mana);
        }

        // Glory of Command: Attack AoE and Accuracy with an Ally Nearby (golems/minions).
        int allyAoe = Get(stats, Stat.AttackAreaOfEffectPlusPctWithAllyNearby);
        int allyAcc = Get(stats, Stat.AccuracyRatingPlusPctWithAllyNearby);
        if (allyAoe != 0 || allyAcc != 0)
        {
            bool hasAlly = false;
            var origin = player.Walk.Position(now);
            foreach (var g in player.Golems.All.Values)
                if (!g.Monster.Dead && g.Monster.Life > 0 && Dist(g.Monster.Walk.Position(now), origin) <= 60) { hasAlly = true; break; }
            if (hasAlly)
            {
                if (allyAoe != 0) AddTo(stats, Stat.BaseSkillAreaOfEffectPlusPct, allyAoe);
                if (allyAcc != 0) AddTo(stats, Stat.AccuracyRatingPlusPct, allyAcc);
            }
        }

        if (!UniqueHitStates.TryGetValue(player, out var st)) return;

        // Hand of the Fervent: Sacrificial Zeal grants +# added spell physical damage and #% chance to ignore enemy PDR.
        if (st.SacrificialZealUntil > now)
        {
            if (st.SacrificialZealAddedSpellPhys > 0)
            {
                AddTo(stats, Stat.SpellMinimumAddedPhysicalDamage, st.SacrificialZealAddedSpellPhys);
                AddTo(stats, Stat.SpellMaximumAddedPhysicalDamage, st.SacrificialZealAddedSpellPhys);
            }
            int zealIgnorePdr = Get(stats, Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChanceWhileHaveSacrificialZeal);
            if (zealIgnorePdr != 0) AddTo(stats, Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance, zealIgnorePdr);
            StatsChangeIn(st.SacrificialZealUntil - now);
        }

        // Arcane Retaliation: Spell Damage +% final if stunned while casting recently.
        int arcRetal = Get(stats, Stat.SpellDamagePlusPctFinalIfYouHaveBeenStunnedWhileCastingRecently);
        if (arcRetal != 0 && st.StunnedWhileCastingUntil > now)
        {
            AddTo(stats, Stat.ActiveSkillSpellDamagePlusPctFinal, arcRetal);
            StatsChangeIn(st.StunnedWhileCastingUntil - now);
        }

        // The Gull / Woodland Shrines: active Lesser Shrine buff.
        if (st.LesserShrineUntil > now)
        {
            switch (st.LesserShrineKind)
            {
                case 0: AddTo(stats, Stat.DamagePlusPct, 25); break;
                case 1: AddTo(stats, Stat.AttackAndCastSpeedPlusPct, 25); AddTo(stats, Stat.BaseMovementVelocityPlusPct, 25); break;
                case 2: AddTo(stats, Stat.PhysicalDamageReductionRatingPlusPct, 50); AddTo(stats, Stat.EvasionRatingPlusPct, 50); break;
                default: AddTo(stats, Stat.LifeRegenerationRatePerMinutePct, 180); break;
            }
            StatsChangeIn(st.LesserShrineUntil - now);
        }
    }
}
