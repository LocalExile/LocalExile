using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class UniqueHitPlayerState
    {
        // Bitter Instinct: periodic retaliation usability window.
        public double NextRetaliationUsableAt = double.NegativeInfinity;
        public double RetaliationWindowUntil = double.NegativeInfinity;

        // Dissolution of the Flesh / Dissolution ascendancy: life reserved instead of lost on hit.
        public uint DissolutionReservedLife;
        public double DissolutionExpiresAt = double.NegativeInfinity;

        // Impresence: Debilitating Presence on rare/unique kill.
        public double DebilitatingPresenceUntil = double.NegativeInfinity;

        // Khatal's Weeping: temporary ailment DoT multiplier from consumed life flask charges.
        public int KhatalAilmentDotMulti;
        public double KhatalUntil = double.NegativeInfinity;

        // Replica Rumi's Concoction: petrified state while flask is active.
        public double PetrifiedUntil = double.NegativeInfinity;

        // Coruscating Elixir: ES regeneration from removed life.
        public double CoruscatingEsPerSecond;
        public double CoruscatingEsUntil = double.NegativeInfinity;
        public double CoruscatingEsCarry;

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

        // Ancestral Might: last time player summoned a totem.
        public double LastTotemSummonedAt = double.NegativeInfinity;

        // Escalation: active warcry start timestamp.
        public double WarcryAffectingSince = double.NegativeInfinity;
        public double WarcryAffectingUntil = double.NegativeInfinity;

        // Replica Red Trail: last necrotic footprint position.
        public (int X, int Y) LastNecroticFootprint = (int.MinValue, int.MinValue);

        // Matua Tupuna / Whakatutuki o Matua: tarred ground patches (at, radius, until).
        public readonly List<((int X, int Y) At, int Radius, double Until)> TarredGrounds = [];

        // Legacy of Fury: scorched death fire DoT zones (at, radius, dps, until).
        public readonly List<((int X, int Y) At, int Radius, double Dps, double Until)> ScorchExplosions = [];
    }

    sealed class UniqueHitMonsterState
    {
        // Ceaseless Feast: Corrosion stacks (max 30, 4s each; -5000 armour, -1000 evasion per stack).
        public int CorrosionStacks;
        public double CorrosionUntil = double.NegativeInfinity;

        // Roots of the Grove / Vinespike Cordial: Grasping Vines stacks (max 10; -8% move speed per stack).
        public int GraspingVines;
        public (int X, int Y) VinesAnchor = (int.MinValue, int.MinValue);

        // Chalice of Horrors: 8s chaos DoT on curse.
        public double CurseChaosDps;
        public double CurseChaosUntil = double.NegativeInfinity;
        public double CurseChaosCarry;

        // The Eternal Struggle: Malignant Madness on critical strike (Eater dominant, 4s).
        public double MalignantMadnessUntil = double.NegativeInfinity;

        // Last Rites: corpse exorcised on death while cursed.
        public bool Exorcised;
    }

    static readonly Store<Player, UniqueHitPlayerState> UniqueHitStates = new();
    static readonly RuleTable<SpawnedMonster, UniqueHitMonsterState> UniqueHitMonsterStates = new();

    static UniqueHitPlayerState UniqueHitStateOf(Player player) => UniqueHitStates.GetValue(player, static _ => new());
    static UniqueHitMonsterState UniqueHitMonsterStateOf(SpawnedMonster monster) => UniqueHitMonsterStates.GetOrCreateValue(monster);

    /// <summary>Bitter Instinct: checks whether a periodic retaliation window is open and advances its timer.</summary>
    public static bool BitterInstinctRetaliationUsable(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int intervalMs = stats.GetValueOrDefault(Stat.RetaliationSkillsBecomeUsableEveryXMs);
        if (intervalMs <= 0) return false;
        var st = UniqueHitStateOf(player);
        if (double.IsNegativeInfinity(st.NextRetaliationUsableAt))
            st.NextRetaliationUsableAt = now;
        if (now >= st.NextRetaliationUsableAt)
        {
            st.RetaliationWindowUntil = now + 2.0;
            st.NextRetaliationUsableAt = now + intervalMs / 1000.0;
        }
        return now < st.RetaliationWindowUntil;
    }

    /// <summary>Dissolution of the Flesh &amp; Dissolution ascendancy: converts incoming life loss into temporary life reservation.</summary>
    public static bool TryDissolutionReserveDamageLocked(Player player, uint lifeLoss, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int durationMs = stats.GetValueOrDefault(Stat.ReserveLifeInsteadOfLossFromDamageForXMs);
        if (durationMs <= 0 || lifeLoss == 0 || player.PlayerLife == 0) return false;
        var st = UniqueHitStateOf(player);
        ulong nextReserved = (ulong)st.DissolutionReservedLife + lifeLoss;
        uint maxLife = Math.Max(1u, player.PlayerMaxLife);
        if (nextReserved >= maxLife)
        {
            st.DissolutionReservedLife = 0;
            st.DissolutionExpiresAt = double.NegativeInfinity;
            player.PlayerLife = 0;
            RecordHardcoreDeath(player);
            return true;
        }
        st.DissolutionReservedLife = (uint)nextReserved;
        st.DissolutionExpiresAt = now + durationMs / 1000.0;
        uint cap = maxLife - st.DissolutionReservedLife;
        if (player.PlayerLife > cap) player.PlayerLife = cap;
        return true;
    }

    public static uint DissolutionReservedLife(Player player, double now) =>
        UniqueHitStates.TryGetValue(player, out var st) && st.DissolutionExpiresAt > now ? st.DissolutionReservedLife : 0;

    /// <summary>Blood Price &amp; Enervating Presence: reserves #% of nearby enemies' maximum life.</summary>
    public static uint ApplyNearbyEnemyLifeReservation(Player player, SpawnedMonster monster, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int reservePct = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct);
        if (reservePct <= 0 || !monster.Hostile || monster.Dead || monster.Life == 0) return monster.Life;
        if (Dist(monster.Walk.Position(now), player.Walk.Position(now)) > 60) return monster.Life;
        uint cap = (uint)Math.Max(1L, (long)monster.MaxLife * Math.Clamp(100 - reservePct, 1, 100) / 100L);
        if (monster.Life > cap) monster.Life = cap;
        return monster.Life;
    }

    /// <summary>Crown of the Tyrant: nearby enemies have -10% to all resistances (resist_all_% on NearbyEnemiesHaveReducedAllResistancesUnique__1).</summary>
    public static int CrownOfTheTyrantResistPenalty(Player player, SpawnedMonster monster, double now)
    {
        if (!monster.Hostile || monster.Dead) return 0;
        if (Dist(monster.Walk.Position(now), player.Walk.Position(now)) > 60) return 0;
        var items = ItemsOf(player);
        var mods = ItemsFor(player).Mods;
        int penalty = 0;
        foreach (var entry in items.EquipmentSnapshot())
        {
            if (IsInactive(player, entry.Item.Id)) continue;
            foreach (var mod in entry.Item.Item.Mods)
            {
                if (mods.ByHash(mod.Hash) is not { Id: "NearbyEnemiesHaveReducedAllResistancesUnique__1" } row) continue;
                for (int i = 0; i < row.Stats.Count && i < mod.Values.Count; i++)
                    if (row.Stats[i].Id == Stat.ResistAllPct) penalty += mod.Values[i];
            }
        }
        return penalty;
    }

    /// <summary>Impresence: Debilitating Presence (-20% enemy damage dealt and -20% enemy action speed while active).</summary>
    public static bool HasDebilitatingPresence(Player player, double now) =>
        UniqueHitStates.TryGetValue(player, out var st) && st.DebilitatingPresenceUntil > now;

    /// <summary>Replica Rumi's Concoction: whether the player is currently petrified by the flask.</summary>
    public static bool IsPlayerPetrified(Player player, double now) =>
        UniqueHitStates.TryGetValue(player, out var st) && st.PetrifiedUntil > now;

    /// <summary>Hand of the Fervent: whether Sacrificial Zeal is active (grants ignore enemy PDR chance).</summary>
    public static bool HasSacrificialZeal(Player player, double now) =>
        UniqueHitStates.TryGetValue(player, out var st) && st.SacrificialZealUntil > now;

    public static bool RollSacrificialZealIgnorePdr(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!HasSacrificialZeal(player, now)) return false;
        int chance = stats.GetValueOrDefault(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChanceWhileHaveSacrificialZeal);
        return chance > 0 && RandomRolls.Chance(chance, 100, AreaRng(player));
    }

    /// <summary>The Goddess Scorned: returns true if an equipped weapon restricts damage strictly to itself and the active weapon doesn't match.</summary>
    public static bool SuppressedByGoddessScorned(Player player, bool usingMainHand, bool usingOffHand, bool isSpell)
    {
        var mods = ItemsFor(player).Mods;
        bool mainOnly = ActiveMainHand(player) is { Item: var mh } && PlainItemSum(mh, mods).GetValueOrDefault(Stat.LocalCanOnlyDealDamageWithThisWeapon) != 0;
        bool offOnly = ActiveOffHand(player) is { Item: var oh } && PlainItemSum(oh, mods).GetValueOrDefault(Stat.LocalCanOnlyDealDamageWithThisWeapon) != 0;
        if (!mainOnly && !offOnly) return false;
        if (isSpell) return true;
        if (mainOnly && !usingMainHand) return true;
        if (offOnly && !usingOffHand) return true;
        return false;
    }

    /// <summary>The Vigil (threshold jewel): Vigilant Strike fortifies nearby allies (minions/golems/party) for X seconds.</summary>
    internal static void ApplyVigilantStrikeAllyFortifyLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int seconds = stats.GetValueOrDefault(Stat.VigilantStrikeAppliesToNearbyAlliesForXSeconds);
        if (seconds <= 0) return;
        var origin = player.Walk.Position(now);
        foreach (var golem in player.Golems.All.Values)
        {
            if (golem.Monster.Dead || golem.Monster.Life == 0) continue;
            if (Dist(golem.Monster.Walk.Position(now), origin) > 60) continue;
            MinionFortification.GetOrCreateValue(golem).State.GrantExplicitStacks(now, 20, 0, seconds);
        }
    }

    /// <summary>Overlord (cluster notable): gain Fortify for X seconds on melee hit with Mace, Sceptre, or Staff.</summary>
    internal static void ApplyOverlordFortifyOnMeleeHitLocked(Player player, SkillCatalog.Unarmed weapon,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        int seconds = stats.GetValueOrDefault(Stat.GainFortifyForXSecondsOnMeleeHitWithMaceSceptreStaff);
        if (seconds <= 0) return;
        if (!WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "OneHandMace")
            && !WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "TwoHandMace")
            && !WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Sceptre")
            && !WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Staff")
            && !WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Warstaff"))
            return;
        GrantFortificationStacksLocked(player, 1, seconds, stats, now);
    }

    static void GrantFortificationStacksLocked(Player player, int stacks, double seconds, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (stacks <= 0 || seconds <= 0) return;
        FortificationOf(player).State.GrantExplicitStacks(now, stacks, stats.GetValueOrDefault(Stat.FortifyDurationPlusPct), seconds);
    }

    /// <summary>Ceaseless Feast (Corrosion) + Roots of the Grove / Vinespike Cordial (Grasping Vines) + Touch of Cruelty (Chaos Hinder)
    /// + The Eternal Struggle (15% Exarch cull &amp; Eater Malignant Madness) + Leper's Alms (Shared Suffering) + The Monastery Bell.</summary>
    internal static void OnUniqueHitPlayerHitMonsterLocked(Player player, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> stats, bool isAttack, bool isChaosSkill, bool isCrit, bool isShieldAttackFirstTarget,
        bool inflictedElementalAilment, double now)
    {
        if (target.Dead || target.Life == 0) return;

        // Ceaseless Feast: Attacks have #% chance to inflict Corrosion on Hit (max 30 stacks, 4s).
        if (isAttack && stats.GetValueOrDefault(Stat.AttacksCorrosionOnHitPct) is int corrChance and > 0
            && RandomRolls.Chance(corrChance, 100, AreaRng(player)))
        {
            var mst = UniqueHitMonsterStateOf(target);
            mst.CorrosionStacks = mst.CorrosionUntil > now ? Math.Min(30, mst.CorrosionStacks + 1) : 1;
            mst.CorrosionUntil = now + 4.0;
        }

        // Roots of the Grove (add_x_grasping_vines_on_hit) & Vinespike Cordial (grasping_vines_on_hit_while_life_flask_active_up_to_x).
        int vinesAdd = stats.GetValueOrDefault(Stat.AddXGraspingVinesOnHit);
        int flaskVinesCap = stats.GetValueOrDefault(Stat.GraspingVinesOnHitWhileLifeFlaskActiveUpToX);
        bool lifeFlaskActive = stats.GetValueOrDefault(Stat.UsingLifeFlask) != 0;
        if (vinesAdd > 0 || (flaskVinesCap > 0 && lifeFlaskActive))
        {
            var mst = UniqueHitMonsterStateOf(target);
            var pos = target.Walk.Position(now);
            if (mst.VinesAnchor != (int.MinValue, int.MinValue) && Dist(pos, mst.VinesAnchor) > 4)
                mst.GraspingVines = 0;
            mst.VinesAnchor = pos;
            int cap = vinesAdd > 0 ? 10 : Math.Min(10, flaskVinesCap);
            int delta = Math.Max(vinesAdd, flaskVinesCap > 0 && lifeFlaskActive ? 1 : 0);
            mst.GraspingVines = Math.Min(cap, mst.GraspingVines + delta);
        }

        // Touch of Cruelty: Chaos Skills have #% chance to Hinder Enemies on Hit (30% reduced movement speed, 4s).
        if (isChaosSkill && stats.GetValueOrDefault(Stat.ChaosSkillChanceToHinderOnHitPct) is int hinderChance and > 0
            && RandomRolls.Chance(hinderChance, 100, AreaRng(player)))
            ApplyHinderLocked(target, now);

        // Leper's Alms (Shared Suffering): inflicting an elemental ailment removes elemental ailments from yourself.
        if (inflictedElementalAilment && stats.GetValueOrDefault(Stat.KeystoneSharedSuffering) != 0)
            ClearPlayerElementalAilmentsLocked(player, now);

        // The Monastery Bell: first enemy hit by a shield attack counts as blocking an attack.
        if (isShieldAttackFirstTarget && stats.GetValueOrDefault(Stat.CountAsBlockingAttackFromShieldAttackFirstTarget) != 0)
            OnUniqueHitPlayerBlockLocked(player, target, stats, now);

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
            UniqueHitMonsterStateOf(target).MalignantMadnessUntil = now + 4.0;
        }
    }

    static void ClearPlayerElementalAilmentsLocked(Player player, double now)
    {
        player.ElementalAilments.RemoveOrProtectChillFreeze(now, 0);
        player.ElementalAilments.RemoveOrProtectIgnite(now, 0);
        player.ElementalAilments.RemoveOrProtectShock(now, 0);
        RemovePlayerAlternateElementalAilments(player, now);
    }

    /// <summary>Inspects equipped Eldritch implicits on The Eternal Struggle to determine Searing Exarch vs Eater of Worlds dominance.</summary>
    public static (bool ExarchDominant, bool EaterDominant) EternalStruggleDominance(Player player)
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

    /// <summary>Returns Corrosion armour/evasion reduction on a monster (Ceaseless Feast).</summary>
    public static (int ArmourPenalty, int EvasionPenalty) MonsterCorrosionPenalties(SpawnedMonster monster, double now)
    {
        if (!UniqueHitMonsterStates.TryGetValue(monster, out var mst) || mst.CorrosionUntil <= now || mst.CorrosionStacks <= 0)
            return (0, 0);
        return (mst.CorrosionStacks * 5000, mst.CorrosionStacks * 1000);
    }

    /// <summary>Returns Grasping Vines count on a monster (Roots of the Grove / Vinespike Cordial).</summary>
    public static int UniqueMonsterGraspingVines(SpawnedMonster monster, double now)
    {
        if (!UniqueHitMonsterStates.TryGetValue(monster, out var mst) || mst.GraspingVines <= 0) return 0;
        var pos = monster.Walk.Position(now);
        if (mst.VinesAnchor != (int.MinValue, int.MinValue) && Dist(pos, mst.VinesAnchor) > 4)
        {
            mst.GraspingVines = 0;
            return 0;
        }
        return mst.GraspingVines;
    }

    /// <summary>Roots of the Grove: all damage can inflict Poison against enemies with at least X Grasping Vines.</summary>
    public static bool AllDamagePoisonsMonsterByVines(SpawnedMonster monster, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int threshold = stats.GetValueOrDefault(Stat.UniqueBootsAllDamageInflictsPoisonAgainstEnemiesWithAtLeastXGraspingVines);
        return threshold > 0 && UniqueMonsterGraspingVines(monster, now) >= threshold;
    }

    /// <summary>Disease Vector: Enemies Poisoned by you cannot Regenerate Life.</summary>
    public static bool PoisonedMonsterCannotRegenLife(SpawnedMonster monster, Player player, double now) =>
        monster.Poisons.Stacks(now) > 0
        && StatSourceValues(player).GetValueOrDefault(Stat.EnemiesPoisonedByYouCannotRegenLife) != 0;

    /// <summary>Storm Weaver &amp; Snowforged &amp; The Felbog Fang &amp; The Eternal Struggle (Malignant Madness) monster damage/resist hooks.</summary>
    public static int UniqueMonsterElementalDamageTakenPct(SpawnedMonster monster, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int bonus = 0;
        int stormWeaver = playerStats.GetValueOrDefault(Stat.ShockAndFreezeApplyElementalDamageTakenPlusPct);
        if (stormWeaver != 0 && (monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0
            || monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0))
            bonus += stormWeaver;
        return bonus;
    }

    public static int UniqueMonsterElementalResistanceMod(SpawnedMonster monster, Player player, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int mod = CrownOfTheTyrantResistPenalty(player, monster, now);
        int snowforged = playerStats.GetValueOrDefault(Stat.IgnitesAndChillApplyElementalResistancePlus);
        if (snowforged != 0 && (monster.Ignites.BurningAt(now)
            || monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0))
            mod += snowforged;
        return mod;
    }

    /// <summary>The Felbog Fang: curse-expiry threshold Hinder (>=25% expired) and increased damage taken (>=75% expired).</summary>
    public static (int HinderPct, int DamageTakenPct) FelbogFangCurseBonuses(SpawnedMonster monster, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int hinderStat = playerStats.GetValueOrDefault(Stat.WhileCurseIs25PctExpiredHinderEnemyPct);
        int dmgStat = playerStats.GetValueOrDefault(Stat.WhileCurseIs75PctExpiredEnemyDamageTakenPlusPct);
        if ((hinderStat == 0 && dmgStat == 0) || !monster.HasCurses) return (0, 0);
        int hinder = 0, dmg = 0;
        foreach (var c in monster.Curses.All.Values)
        {
            if (c.Until <= now || !double.IsFinite(c.Until) || c.Until <= c.Applied) continue;
            double frac = (now - c.Applied) / (c.Until - c.Applied);
            if (frac >= 0.25 && hinderStat != 0) hinder = Math.Max(hinder, hinderStat);
            if (frac >= 0.75 && dmgStat != 0) dmg = Math.Max(dmg, dmgStat);
        }
        return (hinder, dmg);
    }

    /// <summary>Fated End: non-aura hexes gain +20% effect per second and expire on reaching 200% (+200% bonus = 10s elapsed).</summary>
    public static (int ExtraCurseEffectPct, bool Expired) FatedEndCurseScaling(MonsterCurses.Curse curse, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (curse.Aura || curse.Mark) return (0, false);
        bool ramps = playerStats.GetValueOrDefault(Stat.NonAuraHexesGain20PctEffectPerSecond) != 0;
        bool expiresAt200 = playerStats.GetValueOrDefault(Stat.HexesExpireOnReaching200PctEffect) != 0;
        if (!ramps && !expiresAt200) return (0, false);
        double elapsed = Math.Max(0, now - curse.Applied);
        int extra = ramps ? (int)Math.Floor(elapsed * 20.0) : 0;
        bool expired = expiresAt200 && extra >= 200;
        return (Math.Min(extra, 200), expired);
    }

    /// <summary>Mark the Prey: marked enemy accuracy rating modifier.</summary>
    public static int MarkedEnemyAccuracyModifierPct(SpawnedMonster attacker, IReadOnlyDictionary<uint, int> defenderStats, double now)
    {
        if (!attacker.HasCurses) return 0;
        int pct = defenderStats.GetValueOrDefault(Stat.MarkedEnemyAccuracyRatingPlusPct);
        if (pct == 0) return 0;
        foreach (var c in attacker.Curses.All.Values)
            if (c.Mark && c.Until > now) return pct;
        return 0;
    }

    /// <summary>Chalice of Horrors: applying a curse inflicts X chaos DPS for 8 seconds.</summary>
    internal static void OnUniqueHitCurseAppliedLocked(SpawnedMonster monster, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int dps = playerStats.GetValueOrDefault(Stat.DealChaosDamagePerSecondFor8SecondsOnCurse);
        if (dps <= 0) return;
        var mst = UniqueHitMonsterStateOf(monster);
        mst.CurseChaosDps = Math.Max(mst.CurseChaosDps, dps);
        mst.CurseChaosUntil = now + 8.0;
    }

    /// <summary>Thirst for Horrors / Chalice of Horrors (block causes flee) &amp; Matua Tupuna / Whakatutuki o Matua (tarred ground on block).</summary>
    internal static void OnUniqueHitPlayerBlockLocked(Player player, SpawnedMonster? attacker, IReadOnlyDictionary<uint, int> stats, double now)
    {
        // Thirst for Horrors & Chalice of Horrors: #% chance to cause attacking monster to flee on block.
        if (attacker is not null && !attacker.Dead && attacker.Life > 0
            && stats.GetValueOrDefault(Stat.BlockCausesMonsterFleePct) is int fleeChance and > 0)
            TryFleeFromHitLocked(player, attacker, player.Walk.Position(now), fleeChance, now);

        // Matua Tupuna & Whakatutuki o Matua: spread Tar on block (radius + duration).
        int tarRadius = stats.GetValueOrDefault(Stat.GroundTarOnBlockBaseAreaOfEffectRadius);
        int tarMs = stats.GetValueOrDefault(Stat.GroundTarOnBlockDurationMs);
        if (tarRadius > 0 && tarMs > 0)
        {
            var st = UniqueHitStateOf(player);
            st.TarredGrounds.RemoveAll(g => g.Until <= now);
            st.TarredGrounds.Add((player.Walk.Position(now), tarRadius, now + tarMs / 1000.0));
        }
    }

    /// <summary>Returns true if a hostile monster is standing on player-created Tarred Ground (50% movement slow).</summary>
    public static bool MonsterOnTarredGround(Player player, SpawnedMonster monster, double now)
    {
        if (!UniqueHitStates.TryGetValue(player, out var st) || st.TarredGrounds.Count == 0) return false;
        var pos = monster.Walk.Position(now);
        foreach (var g in st.TarredGrounds)
            if (g.Until > now && Dist(pos, g.At) <= g.Radius) return true;
        return false;
    }

    /// <summary>On flask use: Coruscating Elixir, Lion's Roar, Replica Rumi's Concoction, The Druggery.</summary>
    internal static void OnUniqueHitFlaskUsedLocked(Player player, Item flaskItem, double flaskDurationSec,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        var local = ItemModStats.Local(flaskItem, ItemsFor(player).Mods);
        var st = UniqueHitStateOf(player);

        // Coruscating Elixir: remove all but 1 Life, regenerate ES equal to removed life over duration_ms.
        if (local.GetValueOrDefault(Stat.LocalUniqueRemoveLifeAndRegenEsFromRemovedLife) != 0)
        {
            int durMs = Math.Max(100, local.GetValueOrDefault(Stat.LocalUniqueRegenEsFromRemovedLifeDurationMs));
            if (player.PlayerLife > 1)
            {
                uint removed = player.PlayerLife - 1;
                player.PlayerLife = 1;
                st.CoruscatingEsPerSecond = removed / (durMs / 1000.0);
                st.CoruscatingEsUntil = now + durMs / 1000.0;
                st.CoruscatingEsCarry = 0;
            }
        }

        // Replica Rumi's Concoction: petrifies player for flask duration.
        if (local.GetValueOrDefault(Stat.LocalFlaskIsPetrified) != 0)
        {
            st.PetrifiedUntil = Math.Max(st.PetrifiedUntil, now + Math.Max(0.5, flaskDurationSec));
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        // Lion's Roar: area knockback + area flee on flask use.
        bool areaKnockback = local.GetValueOrDefault(Stat.LocalFlaskUseCausesAreaKnockback) != 0;
        int areaFlee = local.GetValueOrDefault(Stat.LocalFlaskUseCausesMonsterFleeChancePct);
        if (areaKnockback || areaFlee > 0)
        {
            var origin = player.Walk.Position(now);
            foreach (var (id, enemy) in player.Area.MonstersNear(origin, 30))
            {
                if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
                var epos = enemy.Walk.Position(now);
                if (Dist(epos, origin) > 30) continue;
                if (areaKnockback)
                {
                    int dx = epos.X - origin.X, dy = epos.Y - origin.Y;
                    double len = Math.Sqrt(dx * dx + dy * dy);
                    int pushX = len > 0.01 ? (int)Math.Round(epos.X + dx / len * 10) : epos.X + 10;
                    int pushY = len > 0.01 ? (int)Math.Round(epos.Y + dy / len * 10) : epos.Y;
                    enemy.Walk.Place(pushX, pushY, now);
                }
                if (areaFlee > 0)
                    TryFleeFromHitLocked(player, enemy, origin, areaFlee, now);
            }
        }

        // The Druggery: life recovery from flasks instead applies to nearby allies (minions/golems).
        if (stats.GetValueOrDefault(Stat.LifeRecoveryFromFlasksInsteadAppliesToNearbyAlliesPct) is int allyPct and > 0
            && ItemsFor(player).ByHash(flaskItem.TypeHash) is { } type
            && ItemsFor(player).FlaskOf(type) is { LifePerUse: > 0 } flaskDef)
        {
            uint heal = (uint)Math.Max(1L, (long)flaskDef.LifePerUse * allyPct / 100L);
            var origin = player.Walk.Position(now);
            foreach (var golem in player.Golems.All.Values)
            {
                if (golem.Monster.Dead || golem.Monster.Life == 0) continue;
                if (Dist(golem.Monster.Walk.Position(now), origin) > 60) continue;
                golem.Monster.Life = (uint)Math.Min(golem.Monster.MaxLife, (long)golem.Monster.Life + heal);
            }
        }
    }

    /// <summary>Khatal's Weeping &amp; Hand of the Fervent hooks on skill use.</summary>
    internal static void OnUniqueHitSkillUseLocked(Player player, int effect, bool activated,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!activated || player.PlayerLife == 0) return;
        var st = UniqueHitStateOf(player);

        // Hand of the Fervent: Gain Sacrificial Zeal for 4s (degen = % of skill mana cost per minute).
        if (stats.GetValueOrDefault(Stat.GainSacrificialZealOnSkillUsePctCostAsDamagePerMinute) is int zealPct and > 0)
        {
            int baseCost = 0;
            if (effect >= 0)
                foreach (var (k, v) in SkillsFor(player).EffectStats(effect, 1))
                    if (k == Stat.BaseManaCost) { baseCost = Math.Max(0, v); break; }
            int effectiveCost = Math.Max(1, baseCost);
            st.SacrificialZealDegenPerSecond = effectiveCost * (zealPct / 100.0) / 60.0;
            st.SacrificialZealUntil = now + 4.0;
        }

        // Khatal's Weeping: consume up to 50% of a Life Flask's charges on attack for +ailment DoT multi per charge.
        if (effect >= 0 && SkillsFor(player).IsAttack(effect)
            && stats.GetValueOrDefault(Stat.ConsumeUpTo50PctLifeFlaskChargesOnAttackForAilmentDotMultiplierPlusPerCharge) is int perCharge and > 0)
        {
            var items = ItemsOf(player);
            var catalog = ItemsFor(player);
            foreach (var f in items.Items(PlayerInventories.Flask))
            {
                if (f.Item.Charges < 2) continue;
                if (catalog.ByHash(f.Item.TypeHash) is not { } ftype || catalog.FlaskOf(ftype) is not { LifePerUse: > 0 }) continue;
                int take = f.Item.Charges / 2;
                if (take <= 0) continue;
                items.Change(PlayerInventories.Flask, f.Id, it => it with { Charges = (byte)Math.Max(0, it.Charges - take) });
                st.KhatalAilmentDotMulti = take * perCharge;
                st.KhatalUntil = now + 2.0;
                MarkPlayerStats(player, PlayerStatStep.Sources);
                break;
            }
        }
    }

    /// <summary>Soul Mantle: curses player with a random Level X hex when a totem dies.</summary>
    internal static void OnUniqueHitTotemDiedLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int curseLevel = stats.GetValueOrDefault(Stat.RandomlyCursedWhenTotemsDieCurseLevel);
        if (curseLevel <= 0 || player.PlayerLife == 0) return;
        string[] hexPool = ["Vulnerability", "Enfeeble", "TemporalChains", "ElementalWeakness", "Flammability", "Frostbite", "Conductivity", "Despair"];
        string chosen = hexPool[AreaRng(player).Next(hexPool.Length)];
        int scale = Math.Max(10, 10 + curseLevel);
        var debuffStats = chosen switch
        {
            "Enfeeble" => new Dictionary<uint, int> { [Stat.EnfeebleDamagePlusPctFinal] = -scale / 2 },
            "TemporalChains" => new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = scale / 2 },
            _ => new Dictionary<uint, int> { [Stat.BaseDamageTakenPlusPct] = scale / 2 },
        };
        ReflectSocketedHexLocked(player, chosen, 0, debuffStats, now, 10.0, 0, 1.0);
    }

    /// <summary>Torchoak Step: when a totem is hit, deal #% of totem's max life as AoE fire damage to nearby enemies.</summary>
    internal static int OnUniqueHitTotemHitLocked(Player player, TotemState.Totem totem, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.TotemPctMaximumLifeInflictedAsAoeFireDamageWhenHit);
        if (pct <= 0 || totem.MaxLife == 0) return 0;
        int rawFire = (int)Math.Clamp((long)totem.MaxLife * pct / 100L, 1, int.MaxValue);
        int hitCount = 0;
        foreach (var (id, enemy) in player.Area.MonstersNear(totem.At, 25))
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

    /// <summary>Ancestral Might: records when a totem was summoned.</summary>
    internal static void RecordUniqueHitTotemSummonedLocked(Player player, double now)
    {
        UniqueHitStateOf(player).LastTotemSummonedAt = now;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Mob Mentality &amp; Escalation hooks on Warcry activation.</summary>
    internal static void OnUniqueHitWarcryLocked(Player player, int power, double durationSec, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var st = UniqueHitStateOf(player);
        if (st.WarcryAffectingUntil <= now) st.WarcryAffectingSince = now;
        st.WarcryAffectingUntil = Math.Max(st.WarcryAffectingUntil, now + Math.Max(1.0, durationSec));

        // Mob Mentality: #% chance per Warcry Power to gain a random Endurance, Frenzy, or Power charge.
        int perPower = stats.GetValueOrDefault(Stat.WarcryChanceToGainFrenzyPowerEnduranceChargePctPerPower);
        if (perPower > 0 && power > 0)
        {
            int totalChance = Math.Min(100, perPower * power);
            if (RandomRolls.Chance(totalChance, 100, AreaRng(player)))
            {
                var charge = (ChargeType)AreaRng(player).Next(3);
                ChargesOf(player).Enqueue(new ChargeEvent.Grant(charge, 1, "Mob Mentality"));
            }
        }
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Arcane Retaliation: records when player is stunned while casting.</summary>
    internal static void RecordUniqueHitPlayerStunnedWhileCastingLocked(Player player, double now)
    {
        UniqueHitStateOf(player).StunnedWhileCastingUntil = now + 4.0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Impresence, The Gull / Woodland Shrines, Legacy of Fury, Nuro's Harp, Last Rites on monster kill.</summary>
    internal static void OnUniqueHitKillLocked(Player player, SpawnedMonster slain, double now,
        IReadOnlyDictionary<uint, int>? statsOverride = null)
    {
        if (!slain.Hostile) return;
        var stats = statsOverride ?? PlayerStatValues(player);
        var st = UniqueHitStateOf(player);

        // Impresence: Debilitating Presence on killing Rare or Unique enemy.
        if (slain.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            && stats.GetValueOrDefault(Stat.GainDebilitatingPresenceMsOnKillVsRareOrUniqueEnemy) is int debilMs and > 0)
        {
            st.DebilitatingPresenceUntil = now + debilMs / 1000.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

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

        // Nuro's Harp: #% chance to create Consecrated Ground for 3s when shattering a frozen enemy.
        if (slain.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0
            && stats.GetValueOrDefault(Stat.ConsecrateGroundOnShatterPctChanceFor3Seconds) is int consChance and > 0
            && RandomRolls.Chance(consChance, 100, AreaRng(player)))
        {
            player.FlaskGrounds.Add(CreateOwnConsecratedGroundLocked(player, slain.Walk.Position(now), 20, now + 3.0, stats));
        }

        // Last Rites: Cursed Enemies you Kill are Exorcised (cannot be raised/detonated).
        if (slain.HasCurses && slain.Curses.HasActive(now)
            && stats.GetValueOrDefault(Stat.CursedEnemiesAreExorcisedOnKill) != 0)
        {
            UniqueHitMonsterStateOf(slain).Exorcised = true;
        }
    }

    public static bool IsMonsterCorpseExorcised(SpawnedMonster monster) =>
        UniqueHitMonsterStates.TryGetValue(monster, out var mst) && mst.Exorcised;

    /// <summary>Replica Bones of Ullr: Phantasm / Raging Spirit hit vs Rare/Unique refreshes duration.</summary>
    internal static bool TryRefreshMinionDurationOnRareUniqueHitLocked(Player player, GolemState.Golem minion,
        SpawnedMonster target, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (target.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return false;
        int chance = minion.Definition.Kind switch
        {
            "Phantasm" => playerStats.GetValueOrDefault(Stat.PhantasmRefreshDurationOnHitVsRareOrUniquePctChance),
            "RagingSpirit" or "SummonRagingSpirit" => playerStats.GetValueOrDefault(Stat.RagingSpiritsRefreshDurationOnHitVsRareOrUniquePctChance),
            _ => 0,
        };
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return false;
        minion.SummonedAt = now;
        return true;
    }

    /// <summary>Arcane Pyrotechnics: gain Arcane Surge when Trap triggered or Mine detonated targeting an enemy.</summary>
    internal static void OnUniqueHitTrapOrMineTriggeredLocked(Player player, bool isMine, IReadOnlyDictionary<uint, int> stats, double now)
    {
        uint stat = isMine ? Stat.GainArcaneSurgeWhenMineDetonatedTargetingAnEnemy : Stat.GainArcaneSurgeWhenTrapTriggeredByAnEnemy;
        if (stats.GetValueOrDefault(stat) != 0)
            GainArcaneSurgeLocked(player, now);
    }

    /// <summary>Slivertongue &amp; Arcing Shot projectile crit/damage helpers.</summary>
    public static (int ExtraCritChancePct, int ExtraCritMulti, int ExtraDamagePct) UniqueArrowProjectileBonuses(
        IReadOnlyDictionary<uint, int> stats, bool isArrow, bool hasForked, bool hasPierced, double distanceTravelled)
    {
        if (!isArrow) return (0, 0, 0);
        int critChance = hasForked ? stats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctForForkingArrows) : 0;
        int critMulti = hasPierced ? stats.GetValueOrDefault(Stat.CriticalStrikeMultiplierForArrowsThatPiercePlus) : 0;
        int dmg = 0;
        // Arcing Shot: scales linearly with distance travelled up to max at 70 units.
        double frac = Math.Clamp(distanceTravelled / 70.0, 0.0, 1.0);
        if (frac > 0)
        {
            int maxDmg = stats.GetValueOrDefault(Stat.ArrowDamagePlusPctMaxAsDistanceTravelledIncreases);
            int maxCrit = stats.GetValueOrDefault(Stat.ArrowCriticalStrikeChancePlusPctMaxAsDistanceTravelledIncreases);
            if (maxDmg != 0) dmg += (int)Math.Round(maxDmg * frac);
            if (maxCrit != 0) critChance += (int)Math.Round(maxCrit * frac);
        }
        return (critChance, critMulti, dmg);
    }

    /// <summary>Concussive Force (stunning melee hit ignite more damage &amp; fire stun threshold), Surprise Sabotage (trap ele pen),
    /// Broadside (bow AoE), Deliberate Brutality (impales past 1s), Bastion of Faith (consecrated ground ailment duration),
    /// Unwaveringly Evil (stun immunity while using chaos skill).</summary>
    public static int UniqueTrapElementalPenetration(IReadOnlyDictionary<uint, int> stats, bool isTrap) =>
        isTrap ? stats.GetValueOrDefault(Stat.TrapDamagePenetratesPctElementalResistance) : 0;

    public static int UniqueBowAreaOfEffectPct(IReadOnlyDictionary<uint, int> stats, bool isBowSkill) =>
        isBowSkill ? stats.GetValueOrDefault(Stat.AreaOfEffectPlusPctWithBowSkills) : 0;

    public static int UniqueConcussiveForceIgniteMorePct(IReadOnlyDictionary<uint, int> stats, bool meleeStunned) =>
        meleeStunned ? stats.GetValueOrDefault(Stat.PassiveSkillIgnitesFromStunningMeleeHitsDealDamagePlusPctFinal) : 0;

    public static int UniqueConcussiveForceFireStunMorePct(IReadOnlyDictionary<uint, int> stats, bool meleeFire) =>
        meleeFire ? stats.GetValueOrDefault(Stat.PassiveSkillHitsStunAsIfDealingMeleeFireDamagePlusPctFinal) : 0;

    public static int UniqueDeliberateBrutalityImpaleEffectPct(IReadOnlyDictionary<uint, int> stats, double impaleAgeSeconds) =>
        impaleAgeSeconds >= 1.0 ? stats.GetValueOrDefault(Stat.ImpaleEffectPlusPctForImpalesPast1000Millisecond) : 0;

    public static int UniqueConsecratedGroundSelfAilmentDurationPct(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var pos = player.Walk.Position(now);
        bool onConsecrated = player.FlaskGrounds.Grounds.Any(g =>
            g.Kind == FlaskGrounds.Kind.ConsecratedGround && now < g.Ends && Dist(pos, (g.X, g.Y)) <= g.Radius);
        return onConsecrated ? stats.GetValueOrDefault(Stat.ConsecratedGroundDamagingAilmentDurationOnSelfPlusPct) : 0;
    }

    public static bool UniqueUnwaveringlyEvilStunImmune(IReadOnlyDictionary<uint, int> stats, bool usingChaosSkill) =>
        usingChaosSkill && stats.GetValueOrDefault(Stat.CannotBeStunnedWhileUsingChaosSkill) != 0;

    /// <summary>Nuro's Harp: scales chilled ground slow effect by chilled_ground_effect_+%.</summary>
    public static int UniqueChilledGroundEffect(int baseChillPct, IReadOnlyDictionary<uint, int> stats)
    {
        int inc = stats.GetValueOrDefault(Stat.ChilledGroundEffectPlusPct);
        return inc == 0 ? baseChillPct : (int)Math.Clamp(Math.Round(baseChillPct * Math.Max(0, 1 + inc / 100.0)), 0, 30);
    }

    /// <summary>Advances Wave 7 timed effects: Dissolution expiry, Coruscating Elixir ES regen, Hand of the Fervent degen,
    /// Legacy of Fury nearby scorch + death burn zones, Chalice of Horrors curse chaos DoT, Blood Price life reservation.</summary>
    internal static void AdvanceUniqueHitEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        double dt = now - from;
        if (dt <= 0 || player.PlayerLife == 0) return;

        var st = UniqueHitStateOf(player);

        // Dissolution of the Flesh: release reserved life once damage-free window elapses.
        if (st.DissolutionReservedLife > 0 && now >= st.DissolutionExpiresAt)
        {
            st.DissolutionReservedLife = 0;
            st.DissolutionExpiresAt = double.NegativeInfinity;
        }

        // Coruscating Elixir: regenerate ES from removed life over duration.
        if (st.CoruscatingEsPerSecond > 0 && st.CoruscatingEsUntil > from)
        {
            double activeDt = Math.Max(0, Math.Min(now, st.CoruscatingEsUntil) - from);
            if (activeDt > 0 && stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                && stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
            {
                double gain = st.CoruscatingEsPerSecond * activeDt + st.CoruscatingEsCarry;
                uint whole = (uint)Math.Floor(gain);
                st.CoruscatingEsCarry = gain - whole;
                if (whole > 0)
                    player.EnergyShield.Gain(whole, EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, stats));
            }
            if (now >= st.CoruscatingEsUntil) { st.CoruscatingEsPerSecond = 0; st.CoruscatingEsCarry = 0; }
        }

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

        // Legacy of Fury: nearby enemies are Scorched + scorch explosion burn zones.
        bool nearbyScorch = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesScorched) != 0;
        bool nearbyLifeReserve = stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct) > 0;
        if (nearbyScorch || nearbyLifeReserve || st.ScorchExplosions.Count > 0)
        {
            var origin = player.Walk.Position(now);
            st.ScorchExplosions.RemoveAll(z => z.Until <= now);
            foreach (var (id, enemy) in player.Area.MonstersNear(origin, 70))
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
                if (UniqueHitMonsterStates.TryGetValue(enemy, out var mst) && mst.CurseChaosDps > 0 && mst.CurseChaosUntil > from)
                {
                    double cDt = Math.Max(0, Math.Min(now, mst.CurseChaosUntil) - from);
                    int chaosRes = DamageModel.Capped(enemy.Effects[Stat.BaseChaosDamageResistancePct], MonsterModEffects.MaxResistance);
                    double tick = mst.CurseChaosDps * cDt * (1.0 - chaosRes / 100.0) + mst.CurseChaosCarry;
                    int whole = (int)Math.Floor(tick);
                    mst.CurseChaosCarry = tick - whole;
                    if (whole > 0) enemy.Life = (uint)Math.Max(0, (long)enemy.Life - whole);
                }
            }
        }
    }

    /// <summary>Replica Red Trail: incoming spell hits have #% chance to inflict Poison on player.</summary>
    internal static void OnUniqueHitPlayerHitBySpellLocked(Player player, int damage, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (damage <= 0 || player.PlayerLife == 0) return;
        int chance = stats.GetValueOrDefault(Stat.SpellHitsAgainstYouInflictPoisonPct);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return;
        player.IncomingAilments.ApplyPoison(now, Math.Max(1.0, damage * 0.30), 2.0, victim: stats.GetValueOrDefault);
    }

    /// <summary>Applies all Wave 7 derived/timed player stats in PlayerStatStep.Sources.</summary>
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

        // Ancestral Might: Totem Damage +% if you haven't Summoned a Totem in the past 2 seconds.
        int ancestralDmg = Get(stats, Stat.TotemDamagePlusPctIfHaventSummonedTotemInPast2Seconds);
        if (ancestralDmg != 0)
        {
            double lastSummon = UniqueHitStates.TryGetValue(player, out var wst) ? wst.LastTotemSummonedAt : double.NegativeInfinity;
            if (now - lastSummon >= 2.0) AddTo(stats, Stat.TotemDamagePlusPct, ancestralDmg);
            else StatsChangeIn(2.0 - (now - lastSummon));
        }

        if (!UniqueHitStates.TryGetValue(player, out var st)) return;

        // Escalation: Melee Damage +% per second of Warcry affecting you.
        int escPerSec = Get(stats, Stat.MeleeDamagePlusPctPerSecondOfWarcryAffectingYou);
        if (escPerSec != 0 && st.WarcryAffectingUntil > now && double.IsFinite(st.WarcryAffectingSince))
        {
            int secs = Math.Max(1, (int)Math.Floor(now - st.WarcryAffectingSince));
            AddTo(stats, Stat.MeleeDamagePlusPct, (long)escPerSec * secs);
            StatsChangeIn(1.0);
        }

        // Arcane Retaliation: Spell Damage +% final if stunned while casting recently.
        int arcRetal = Get(stats, Stat.SpellDamagePlusPctFinalIfYouHaveBeenStunnedWhileCastingRecently);
        if (arcRetal != 0 && st.StunnedWhileCastingUntil > now)
        {
            AddTo(stats, Stat.ActiveSkillSpellDamagePlusPctFinal, arcRetal);
            StatsChangeIn(st.StunnedWhileCastingUntil - now);
        }

        // Khatal's Weeping: Ailment DoT multiplier from consumed life flask charges.
        if (st.KhatalUntil > now && st.KhatalAilmentDotMulti > 0)
        {
            AddTo(stats, Stat.CombinedDotMultiplierPlus, st.KhatalAilmentDotMulti);
            StatsChangeIn(st.KhatalUntil - now);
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

        // Replica Rumi's Concoction: petrified sets action speed to -100%.
        if (st.PetrifiedUntil > now)
        {
            AddTo(stats, Stat.ActionSpeedMinusPct, 100);
            StatsChangeIn(st.PetrifiedUntil - now);
        }
    }
}
