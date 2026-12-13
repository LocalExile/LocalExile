using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string CorrosionStatKey = "ceaseless_feast_corrosion";

    sealed class UniqueHitPlayerState
    {
        // Hand of the Fervent: Sacrificial Zeal buff (4s) + degen per second.
        public double SacrificialZealUntil = double.NegativeInfinity;
        public double SacrificialZealDegenPerSecond;
        public double SacrificialZealCarry;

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
    }

    static readonly Store<Player, UniqueHitPlayerState> UniqueHitStates = new();
    static readonly RuleTable<SpawnedMonster, UniqueHitMonsterState> UniqueHitMonsterStates = new();

    static UniqueHitPlayerState UniqueHitStateOf(Player player) => UniqueHitStates.GetValue(player, static _ => new());
    static UniqueHitMonsterState UniqueHitMonsterStateOf(SpawnedMonster monster) => UniqueHitMonsterStates.GetOrCreateValue(monster);

    /// <summary>Blood Price &amp; Enervating Presence: reserves #% of nearby enemies' maximum life.</summary>
    static uint ApplyNearbyEnemyLifeReservation(Player player, SpawnedMonster monster, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int reservePct = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct);
        if (reservePct <= 0 || !monster.Hostile || monster.Dead || monster.Life == 0) return monster.Life;
        if (Dist(monster.Walk.Position(now), player.Walk.Position(now)) > 60) return monster.Life;
        uint cap = (uint)Math.Max(1L, (long)monster.MaxLife * Math.Clamp(100 - reservePct, 1, 100) / 100L);
        if (monster.Life > cap) monster.Life = cap;
        return monster.Life;
    }

    /// <summary>Ceaseless Feast (Corrosion), Leper's Alms (Shared Suffering), and The Eternal Struggle (15% Exarch cull / Eater Malignant Madness).</summary>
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

        // The Eternal Struggle: Searing Exarch dominant => 15% cull; Eater of Worlds dominant => Malignant Madness on crit.
        var struggle = EternalStruggleDominance(player);
        if (struggle.ExarchDominant && stats.GetValueOrDefault(Stat.LocalKillEnemyOnHitIfUnder15PctLifeIfSearingExarchDominant) != 0
            && target.Effects[Stat.ImmuneToCullingStrike] == 0
            && target.MaxLife > 0 && (long)target.Life * 100 < (long)target.MaxLife * 15)
        {
            target.Life = 0;
        }
        if (isCrit && struggle.EaterDominant
            && stats.GetValueOrDefault(Stat.LocalInflictMalignantMadnessOnCriticalStrikePctIfEaterOfWorldsDominant) is int madChance and > 0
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
            bool wasActive = st.SacrificialZealUntil > now;
            st.SacrificialZealUntil = now + 4.0;
            if (!wasActive) MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    /// <summary>Torchoak Step: when a totem is hit, deal #% of totem's max life as AoE fire damage to nearby enemies.</summary>
    internal static int OnUniqueHitTotemHitLocked(Player player, TotemState.Totem totem, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.TotemPctMaximumLifeInflictedAsAoeFireDamageWhenHit);
        if (pct <= 0 || totem.MaxLife == 0) return 0;
        int rawFire = (int)Math.Clamp((long)totem.MaxLife * pct / 100L, 1, int.MaxValue);
        int hitCount = 0;
        foreach (var (_, enemy) in player.Area.MonstersNear(totem.At, 25))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
            if (Dist(enemy.Walk.Position(now), totem.At) > 25) continue;
            int effRes = DamageModel.Capped(enemy.Effects[Stat.BaseFireDamageResistancePct], MonsterModEffects.MaxResistance);
            int dealt = Math.Max(1, (int)Math.Round(rawFire * (1.0 - effRes / 100.0)));
            enemy.Life = (uint)Math.Max(0, (long)enemy.Life - dealt);
            hitCount++;
        }
        return hitCount;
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

    /// <summary>Advances timed unique hit/degen/aura effects: Hand of the Fervent degen, Replica Red Trail footprints,
    /// Legacy of Fury nearby scorch &amp; death burn zones, Blood Price life reservation, and temporary monster debuffs.</summary>
    internal static void AdvanceUniqueHitEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        double dt = now - from;
        if (dt <= 0 || player.PlayerLife == 0) return;

        var st = UniqueHitStateOf(player);

        // Hand of the Fervent: Sacrificial Zeal degen while active.
        if (st.SacrificialZealDegenPerSecond > 0 && st.SacrificialZealUntil > from)
        {
            double activeDt = Math.Max(0, Math.Min(now, st.SacrificialZealUntil) - from);
            if (activeDt > 0)
            {
                double loss = st.SacrificialZealDegenPerSecond * activeDt + st.SacrificialZealCarry;
                int whole = (int)Math.Floor(loss);
                st.SacrificialZealCarry = loss - whole;
                if (whole > 0)
                {
                    player.PlayerLife = (uint)Math.Max(0, (long)player.PlayerLife - whole);
                    if (player.PlayerLife == 0) RecordHardcoreDeath(player);
                }
            }
            if (now >= st.SacrificialZealUntil) { st.SacrificialZealDegenPerSecond = 0; st.SacrificialZealCarry = 0; }
        }

        // Replica Red Trail: necrotic footprints while moving.
        if (stats.GetValueOrDefault(Stat.NecroticFootprintsFromItem) != 0)
        {
            var pos = player.Walk.Position(now);
            if (st.LastNecroticFootprint == (int.MinValue, int.MinValue) || Dist(pos, st.LastNecroticFootprint) >= 6)
                st.LastNecroticFootprint = pos;
        }

        // Legacy of Fury: nearby enemies are Scorched + scorch explosion burn zones, Blood Price life reservation, and temporary monster debuff expiry.
        bool nearbyScorch = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesScorched) != 0;
        bool nearbyLifeReserve = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct) > 0;
        if (nearbyScorch || nearbyLifeReserve || st.ScorchExplosions.Count > 0 || st.MayHaveMonsterStates)
        {
            bool anyRemainingMonsterState = false;
            var origin = player.Walk.Position(now);
            st.ScorchExplosions.RemoveAll(z => z.Until <= now);
            foreach (var (_, enemy) in player.Area.MonstersNear(origin, 70))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
                var epos = enemy.Walk.Position(now);
                if (nearbyScorch && Dist(epos, origin) <= 60)
                    AlternateAilmentWithoutHit(enemy.RuleAilments, AlternateKind.Scorch, now, stats.GetValueOrDefault, k => enemy.Effects[k]);
                if (nearbyLifeReserve)
                    ApplyNearbyEnemyLifeReservation(player, enemy, stats, now);
                foreach (var z in st.ScorchExplosions)
                {
                    if (Dist(epos, z.At) <= z.Radius)
                    {
                        int effRes = DamageModel.Capped(enemy.Effects[Stat.BaseFireDamageResistancePct], MonsterModEffects.MaxResistance);
                        int dmg = (int)Math.Floor(z.Dps * dt * (1.0 - effRes / 100.0));
                        if (dmg > 0) enemy.Life = (uint)Math.Max(0, (long)enemy.Life - dmg);
                    }
                }
                if (UniqueHitMonsterStates.TryGetValue(enemy, out var mst))
                {
                    if (mst.CorrosionStacks > 0 && now >= mst.CorrosionUntil)
                    {
                        mst.CorrosionStacks = 0;
                        enemy.RemoveTemporaryStats(CorrosionStatKey);
                    }
                    if (mst.MalignantMadnessUntil > from && now >= mst.MalignantMadnessUntil)
                    {
                        mst.MalignantMadnessUntil = double.NegativeInfinity;
                        enemy.RemoveTemporaryStats("eternal_struggle_madness");
                    }
                    if (mst.CorrosionStacks > 0 || mst.MalignantMadnessUntil > now)
                        anyRemainingMonsterState = true;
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

        // Hand of the Fervent: #% chance to ignore enemy PDR while affected by Sacrificial Zeal.
        if (st.SacrificialZealUntil > now)
        {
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
