using System.Numerics;
using GameServer.Core.World;

public static partial class Game
{
    const int ArcaneSurgePerCasterAbyssCap = 40;
    const int MinionDotPerMinionAbyssCap = 30;
    const int MainHandCritPerMeleeAbyssCap = 200;
    const int OffHandCritMultiPerMeleeAbyssCap = 100;
    const double DefaultPunishmentBaseSeconds = 9.0;

    sealed record PunishmentSelfCursePayload(Dictionary<uint, int> Stats, double BaseSeconds);

    static readonly RuleTable<SkillCatalog, PunishmentSelfCursePayload> PunishmentSelfCurseCache = new();

    public static bool HasJewelRound5WeaponStanceStat(IReadOnlyDictionary<uint, int> sources) =>
        sources.GetValueOrDefault(Stat.ManaRegenerationRatePerMinuteWhileDualWielding) != 0
        || sources.GetValueOrDefault(Stat.ManaRegenerationRatePerMinuteWhileHoldingShield) != 0
        || sources.GetValueOrDefault(Stat.ManaRegenerationRatePerMinuteWhileWieldingStaff) != 0;

    /// <summary>Applies Round 5 keystone-count, abyss-jewel-count/rarity/type, and weapon-stance synthesis jewel
    /// modifiers into the character's summed <paramref name="sources"/> and <paramref name="rawAttributes"/>
    /// (called right after <see cref="AbyssJewels.Count"/> and before <c>AttributeInputs(rawAttributes)</c>).</summary>
    public static void ApplyJewelRound5Sources(Dictionary<uint, int> sources, Dictionary<uint, long> rawAttributes,
        IReadOnlyList<ushort> nodes, PassiveTree tree, WeaponProfile? weapons = null)
    {
        int attrPctPerKeystone = sources.GetValueOrDefault(Stat.AllAttributesPlusPctPerAssignedKeystone);
        int pdrPerKeystone = sources.GetValueOrDefault(Stat.AdditionalPhysicalDamageReductionPctPerKeystone);
        if (attrPctPerKeystone != 0 || pdrPerKeystone != 0)
        {
            int keystones = CountAllocatedKeystones(nodes, tree);
            if (keystones > 0)
            {
                if (attrPctPerKeystone != 0)
                {
                    long next = rawAttributes.GetValueOrDefault(Stat.AllAttributesPlusPct) + (long)attrPctPerKeystone * keystones;
                    rawAttributes[Stat.AllAttributesPlusPct] = next;
                    sources[Stat.AllAttributesPlusPct] = AttributeModifiers.Signed(next);
                }
                if (pdrPerKeystone != 0)
                    AddJewelSourceStat(sources, Stat.BaseAdditionalPhysicalDamageReductionPct, (long)pdrPerKeystone * keystones);
            }
        }

        ApplyAbyssJewelBonuses(sources);

        if (weapons is { } w)
        {
            if (w.DualWield && sources.GetValueOrDefault(Stat.ManaRegenerationRatePerMinuteWhileDualWielding) is int dwMana and not 0)
                AddJewelSourceStat(sources, Stat.BaseManaRegenerationRatePerMinute, dwMana);
            if (w.Shield && sources.GetValueOrDefault(Stat.ManaRegenerationRatePerMinuteWhileHoldingShield) is int shieldMana and not 0)
                AddJewelSourceStat(sources, Stat.BaseManaRegenerationRatePerMinute, shieldMana);
            if (w.Staff && sources.GetValueOrDefault(Stat.ManaRegenerationRatePerMinuteWhileWieldingStaff) is int staffMana and not 0)
                AddJewelSourceStat(sources, Stat.BaseManaRegenerationRatePerMinute, staffMana);
        }
    }

    // Counts come from the wearer's own active sockets, independently of any passive tree.
    public static void ApplyAbyssJewelBonuses(Dictionary<uint, int> sources)
    {
        int totalAbyss = sources.GetValueOrDefault(Stat.NumberOfAbyssJewels);
        if (totalAbyss > 0)
        {
            if (sources.GetValueOrDefault(Stat.PenetrateElementalResistancePctPerAbyssalJewelAffectingYou) is int penPerAbyss and not 0)
                AddJewelSourceStat(sources, Stat.BasePenetrateElementalResistancesPct, (long)penPerAbyss * totalAbyss);

            int abyssTypes = sources.GetValueOrDefault(Stat.NumberOfAbyssJewelTypes);
            if (abyssTypes > 0 && sources.GetValueOrDefault(Stat.DamagePlusPctPerAbyssJewelType) is int dmgPerType and not 0)
                AddJewelSourceStat(sources, Stat.DamagePlusPct, (long)dmgPerType * abyssTypes);

            if (sources.GetValueOrDefault(Stat.NumberOfMagicAbyssJewels) > 0
                && sources.GetValueOrDefault(Stat.MovementVelocityPlusPctWithMagicAbyssJewelSocketed) is int magicMs and not 0)
                AddJewelSourceStat(sources, Stat.BaseMovementVelocityPlusPct, magicMs);

            if (sources.GetValueOrDefault(Stat.NumberOfRareAbyssJewels) > 0
                && sources.GetValueOrDefault(Stat.ElementalAilmentOnSelfDurationPlusPctWithRareAbyssJewelSocketed) is int rareAilmentDur and not 0)
                AddJewelSourceStat(sources, Stat.SelfElementalStatusDurationMinusPct, -(long)rareAilmentDur);

            if (sources.GetValueOrDefault(Stat.NumberOfUniqueAbyssJewels) > 0
                && sources.GetValueOrDefault(Stat.ReservationEfficiencyPlusPctWithUniqueAbyssJewelSocketed) is int uniqueResEff and not 0)
                AddJewelSourceStat(sources, Stat.ReservationEfficiencyPlusPct, uniqueResEff);

            int casterAbyss = sources.GetValueOrDefault(Stat.NumberOfCasterAbyssJewels);
            if (casterAbyss > 0
                && sources.GetValueOrDefault(Stat.ArcaneSurgeEffectOnSelfPlusPctPerCasterAbyssJewelUpToPlus40Pct) is int surgePerCaster and > 0)
                AddJewelSourceStat(sources, Stat.ArcaneSurgeEffectPlusPct,
                    Math.Min(ArcaneSurgePerCasterAbyssCap, (long)surgePerCaster * casterAbyss));

            int minionAbyss = sources.GetValueOrDefault(Stat.NumberOfMinionAbyssJewels);
            if (minionAbyss > 0
                && sources.GetValueOrDefault(Stat.MinionDamageOverTimeMultiplierPlusPerMinionAbyssJewelUpToPlus30) is int dotPerMinion and > 0)
                AddJewelSourceStat(sources, Stat.BaseMinionDotMultiplierPlus,
                    Math.Min(MinionDotPerMinionAbyssCap, (long)dotPerMinion * minionAbyss));
        }
    }

    /// <summary>Applies jewel modifiers gated on active Unholy Might (called inside <c>PlayerStatStep.UtilityFlasks</c>
    /// when <see cref="Stat.HasUnholyMight"/> is active).</summary>
    public static void ApplyJewelRound5UnholyMightStats(StatMap stats)
    {
        if (stats.GetValueOrDefault(Stat.HasUnholyMight) <= 0) return;
        int physWithUnholy = stats.GetValueOrDefault(Stat.PhysicalDamagePlusPctWithUnholyMight);
        if (physWithUnholy != 0) AddTo(stats, Stat.PhysicalDamagePlusPct, physWithUnholy);
    }

    /// <summary>Returns Chaos-skill cast speed bonus from <see cref="Stat.CastSpeedForChaosSkillsPlusPct"/>
    /// (called from <c>TaggedCastSpeedBonusPct</c>).</summary>
    public static int JewelRound5CastSpeedBonusPct(SkillCatalog skills, int effect, Func<uint, int> playerStat, Func<uint, int> own)
    {
        int value = ActorScale.Saturate((long)playerStat(Stat.CastSpeedForChaosSkillsPlusPct)
            + own(Stat.CastSpeedForChaosSkillsPlusPct));
        return value != 0 && skills.HasType(effect, "Chaos") ? value : 0;
    }

    /// <summary>Returns main-hand critical strike chance bonus from
    /// <see cref="Stat.MainHandCriticalStrikeChancePlusPctPerMeleeAbyssJewelUpToPlus200Pct"/> (Tecrod's Gaze, capped at +200%).</summary>
    public static int JewelRound5AttackCriticalChanceBonusPct(IReadOnlyDictionary<uint, int> playerStats, AttackHand hand)
    {
        if (hand != AttackHand.Main) return 0;
        int perMelee = playerStats.GetValueOrDefault(Stat.MainHandCriticalStrikeChancePlusPctPerMeleeAbyssJewelUpToPlus200Pct);
        if (perMelee <= 0) return 0;
        int meleeAbyss = playerStats.GetValueOrDefault(Stat.NumberOfMeleeAbyssJewels);
        if (meleeAbyss <= 0) return 0;
        return (int)Math.Min(MainHandCritPerMeleeAbyssCap, (long)perMelee * meleeAbyss);
    }

    /// <summary>Returns hand-scoped critical strike multiplier bonus from Tecrod's Gaze off-hand crit multi
    /// per Murderous Eye Jewel (capped at +100%).</summary>
    public static long JewelRound5HandCriticalMultiplierBonus(IReadOnlyDictionary<uint, int> playerStats, AttackHand hand)
    {
        if (hand != AttackHand.Off) return 0;
        int perMelee = playerStats.GetValueOrDefault(Stat.OffHandCriticalStrikeMultiplierPlusPerMeleeAbyssJewelUpToPlus100);
        if (perMelee <= 0) return 0;
        int meleeAbyss = playerStats.GetValueOrDefault(Stat.NumberOfMeleeAbyssJewels);
        return meleeAbyss > 0 ? Math.Min(OffHandCritMultiPerMeleeAbyssCap, (long)perMelee * meleeAbyss) : 0;
    }

    /// <summary>Returns skill-scoped jewel critical strike multiplier bonuses: Tecrod's Gaze off-hand crit multi
    /// per Murderous Eye Jewel (capped at +100%), Vaal skill crit multi, and melee crit multi while holding a shield.</summary>
    public static long JewelRound5SkillCriticalMultiplierBonus(SkillCatalog skills, int effect, WeaponProfile weapons,
        AttackHand hand, Func<uint, int> sum)
    {
        long extra = 0;
        if (hand == AttackHand.Off)
        {
            int perMelee = sum(Stat.OffHandCriticalStrikeMultiplierPlusPerMeleeAbyssJewelUpToPlus100);
            int meleeAbyss = sum(Stat.NumberOfMeleeAbyssJewels);
            if (perMelee > 0 && meleeAbyss > 0)
                extra += Math.Min(OffHandCritMultiPerMeleeAbyssCap, (long)perMelee * meleeAbyss);
        }
        if (skills.HasType(effect, "Vaal"))
        {
            int vaalCrit = sum(Stat.VaalSkillCriticalStrikeMultiplierPlus);
            if (vaalCrit != 0) extra += vaalCrit;
        }
        if (weapons.Shield && skills.IsAttack(effect) && skills.HasType(effect, "Melee"))
        {
            int shieldMeleeCrit = sum(Stat.MeleeCriticalStrikeMultiplierPlusWhileWieldingShield);
            if (shieldMeleeCrit != 0) extra += shieldMeleeCrit;
        }
        return extra;
    }

    /// <summary>Rolls Self-Flagellation's <see cref="Stat.ChanceToCurseSelfWithPunishmentOnKillPct"/> without
    /// duplicating <see cref="Stat.SelfCurseDurationPlusPct"/> (already scaled inside <c>AddPlayerDebuff</c>).</summary>
    public static bool TryRollJewelRound5PunishmentOnKill(Player player, IReadOnlyDictionary<uint, int> playerStats,
        double now, Random random, out (ushort Buff, Dictionary<uint, int> Stats, double BaseSeconds) payload)
    {
        payload = default;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        int punishmentChance = playerStats.GetValueOrDefault(Stat.ChanceToCurseSelfWithPunishmentOnKillPct);
        if (punishmentChance <= 0 || !RandomRolls.Chance(punishmentChance, 100, random)
            || PlayerRejectsCurse(player, now, playerStats)
            || !CurseCatalog.All.TryGetValue("Punishment", out var definition))
            return false;
        var (curseStats, baseSeconds) = GetPunishmentSelfCursePayload(SkillsFor(player));
        if (baseSeconds <= 0) return false;
        payload = (definition.Buff, curseStats, baseSeconds);
        return true;
    }

    /// <summary>Applies Self-Flagellation's <see cref="Stat.ChanceToCurseSelfWithPunishmentOnKillPct"/> on kill.</summary>
    public static Task ApplyJewelRound5PunishmentOnKillLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
        double now) =>
        TryRollJewelRound5PunishmentOnKill(player, playerStats, now, AreaRng(player), out var punishment)
            ? AddPlayerDebuff(player, punishment.Buff, player.Id, punishment.Stats, punishment.BaseSeconds, endsOnDeath: true)
            : Task.CompletedTask;

    /// <summary>Returns flat life gained on hit from <see cref="Stat.LifeGainedOnHitPerEnemyStatusAilment"/> (attacks)
    /// and <see cref="Stat.LifeGainedOnSpellHitPerEnemyStatusAilment"/> (spells) based on active elemental ailments
    /// on <paramref name="target"/>.</summary>
    public static int JewelRound5LifeGainOnHitFromAilments(int perAilment, SpawnedMonster target, double now)
    {
        if (perAilment <= 0) return 0;
        int count = BitOperations.PopCount((uint)ElementalHitAilmentsOn(target, now));
        return count > 0 ? ActorScale.Saturate((long)perAilment * count) : 0;
    }

    /// <summary>Recovers maximum life percentage from <see cref="Stat.RecoverPctMaximumLifeWhenCorpseDestroyedOrConsumed"/>
    /// when the player consumes a corpse (called from <c>NoteCorpseConsumedLocked</c>).</summary>
    public static void ApplyJewelRound5CorpseConsumedRecoveryLocked(Player player, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (player.PlayerLife == 0 || player.PlayerMaxLife == 0) return;
        int pct = playerStats.GetValueOrDefault(Stat.RecoverPctMaximumLifeWhenCorpseDestroyedOrConsumed);
        if (pct <= 0 || LifeRecovery.NonLeechBlocked(playerStats.GetValueOrDefault)) return;
        uint before = player.PlayerLife;
        var leech = LeechOf(player);
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, (double)player.PlayerMaxLife * pct / 100,
            ref leech.LifeInstantCarry, minimum: 1, ceilingPct: PetrifiedBlood.RecoveryCeilingPct(playerStats.GetValueOrDefault));
        if (player.PlayerLife != before)
        {
            leech.InstantLifeChanged = true;
            TrimLeechLocked(player);
        }
    }

    static int CountAllocatedKeystones(IReadOnlyList<ushort> nodes, PassiveTree tree)
    {
        int count = 0;
        for (int i = 0; i < nodes.Count; i++)
            if (tree.Find(nodes[i]) is { IsKeystone: true }) count++;
        return count;
    }

    static void AddJewelSourceStat(Dictionary<uint, int> sources, uint key, long delta)
    {
        if (delta == 0) return;
        sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + delta);
    }

    static PunishmentSelfCursePayload GetPunishmentSelfCursePayload(SkillCatalog skills) =>
        PunishmentSelfCurseCache.GetValue(skills, static catalog =>
        {
            var raw = new Dictionary<uint, int>();
            int effectRow = catalog.EffectRow("Punishment");
            double baseSeconds = DefaultPunishmentBaseSeconds;
            if (effectRow >= 0)
            {
                var list = catalog.EffectStats(effectRow, 1);
                for (int i = 0; i < list.Count; i++)
                {
                    var (k, v) = list[i];
                    if (k == Stat.BaseSkillEffectDuration && v > 0) baseSeconds = v / 1000d;
                    raw[k] = v;
                }
            }
            return new(PlayerHexStats("Punishment", raw, 1), baseSeconds);
        });
}
