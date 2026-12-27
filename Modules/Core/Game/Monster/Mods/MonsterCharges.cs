using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Hostile monster Endurance, Frenzy and Power charges.
// Retail 3.29 values verified directly from Metadata/Monsters/Monster.ot:
//   - Max charges: 3 of each, 10 s base duration
//   - Endurance (hostile): +15% all elemental resistances, +15% additional physical damage reduction per charge
//   - Frenzy (hostile):    +15% attack speed, +15% cast speed, +5% movement speed, +4% more damage per charge
//   - Power (hostile):     +200% increased critical strike chance per charge
// Unlocks MonsterModEnduranceChargeGain ("of Endurance"), MonsterModFrenzyChargeGain ("of Frenzy"),
// MonsterModPowerChargeGain ("of Power"), MonsterModGainCharges ("Charged"), MonsterModFrenzied ("Enraging"),
// and species charge mods such as MonsterImplicitGainsPowerChargeOnHit1.
public static partial class Game
{
    const int MonsterMaxCharges = 3;
    const double MonsterDaemonChargeIntervalSeconds = 3.0;
    const double MonsterDaemonChargeRadiusCells = 45.0;
    const string MonsterChargeStatsKey = "monster_charges";

    sealed class MonsterChargeState
    {
        public int Endurance, Frenzy, Power;
        public double EnduranceUntil = double.NegativeInfinity;
        public double FrenzyUntil = double.NegativeInfinity;
        public double PowerUntil = double.NegativeInfinity;
        public double LastEnduranceTickAt = double.NegativeInfinity;
        public double LastDaemonPulseAt = double.NegativeInfinity;
        public double LastMapChargeTickAt = double.NegativeInfinity;
        public bool HasChargedMod, HasEnragingMod;
        public IReadOnlyList<ItemMod>? CheckedMods;
        public int AppliedEndurance, AppliedFrenzy, AppliedPower;
        public (int Endurance, int Frenzy, int Power) AppliedPermanent;
        public (bool Endurance, bool Frenzy, bool Power) AppliedConversion;
        public readonly Dictionary<uint, int> StatBuffer = new(6);
    }

    static readonly RuleTable<SpawnedMonster, MonsterChargeState> MonsterCharges = new();

    static ushort _chargedModHash;
    static ushort _enragingModHash;

    /// <summary>Pre-resolves daemon charge mod hashes once at startup (<see cref="LoadMonsterModsData"/>).</summary>
    public static void LoadMonsterChargesData()
    {
        _chargedModHash = MonsterModRolls.Mods.ById("MonsterModGainCharges")?.Hash ?? 0;
        _enragingModHash = MonsterModRolls.Mods.ById("MonsterModFrenzied")?.Hash ?? 0;
    }

    static MonsterChargeState GetOrCreateChargeState(SpawnedMonster m) =>
        MonsterCharges.GetValue(m, _ => new MonsterChargeState());

    static void EnsureChargeModFlags(SpawnedMonster m, MonsterChargeState state)
    {
        var list = m.Mods.Mods;
        if (ReferenceEquals(state.CheckedMods, list)) return;
        state.CheckedMods = list;
        state.HasChargedMod = state.HasEnragingMod = false;
        ushort charged = _chargedModHash, enraging = _enragingModHash;
        for (int i = 0; i < list.Count; i++)
        {
            ushort h = list[i].Hash;
            if (charged != 0 && h == charged) state.HasChargedMod = true;
            if (enraging != 0 && h == enraging) state.HasEnragingMod = true;
        }
    }

    /// <summary>Damage multiplier from active Frenzy charges on <paramref name="m"/> (+4% more damage per charge,
    /// from Monster.ot <c>object_inherent_damage_+%_final_per_frenzy_charge = 4</c>).</summary>
    public static double MonsterFrenzyDamageFactor(SpawnedMonster m)
    {
        int frenzy = MonsterCharges.TryGetValue(m, out var s) ? s.Frenzy : 0;
        if (!m.Hostile && (frenzy > 0 || MinionHasChargeMinimum(m.Effects.Stats)
            || m.Effects[ChargeScaling.CountAsMaximumStat(ChargeType.Frenzy)] != 0
            || m.Effects[ChargeScaling.AllCountAsMaximum] != 0))
            frenzy = MonsterEffectiveCharges(m, ChargeType.Frenzy);
        return frenzy > 0 ? 1.0 + 0.04 * frenzy : 1.0;
    }

    /// <summary>Active (Endurance, Frenzy, Power) charge counts on <paramref name="m"/>.</summary>
    public static (int Endurance, int Frenzy, int Power) MonsterChargesOf(SpawnedMonster m) =>
        MonsterCharges.TryGetValue(m, out var s)
            ? (s.Endurance, s.Frenzy, s.Power) : (0, 0, 0);

    static bool SpendMonsterChargeLocked(GameArea area, uint id, SpawnedMonster monster, ChargeType type, double now)
    {
        if (!MonsterCharges.TryGetValue(monster, out var state)) return false;
        switch (type)
        {
            case ChargeType.Endurance when state.Endurance > 0 && now < state.EnduranceUntil:
                state.Endurance--;
                break;
            case ChargeType.Power when state.Power > 0 && now < state.PowerUntil:
                state.Power--;
                break;
            default:
                return false;
        }
        SyncMonsterChargeStatsLocked(area, id, monster, state, now);
        return true;
    }

    static int MonsterChargeMaximum(SpawnedMonster monster, ChargeType type) =>
        MonsterChargeLimit(monster.Effects.Stats, type);

    public static int MonsterChargeLimit(IReadOnlyDictionary<uint, int> stats, ChargeType type)
    {
        if (stats.GetValueOrDefault(Stat.MaximumEnduranceFrenzyPowerChargesIs0) != 0) return 0;
        int mapBonus = type switch
        {
            ChargeType.Endurance => stats.GetValueOrDefault(Stat.MapMonsterMaximumEnduranceCharges),
            ChargeType.Frenzy => stats.GetValueOrDefault(Stat.MapMonsterMaximumFrenzyCharges),
            ChargeType.Power => stats.GetValueOrDefault(Stat.MapMonsterMaximumPowerCharges),
            _ => 0
        };
        bool hasCharacterMax = stats.ContainsKey(Stat.MaxEnduranceCharges)
            || stats.ContainsKey(Stat.MaxFrenzyCharges)
            || stats.ContainsKey(Stat.MaxPowerCharges)
            || stats.ContainsKey(Stat.MaximumPowerAndEnduranceChargesPlus)
            || stats.ContainsKey(Stat.MaximumFrenzyPowerEnduranceCharges)
            || stats.ContainsKey(Stat.MaximumEnduranceChargesIsEqualToMaximumFrenzyCharges)
            || stats.ContainsKey(Stat.MaximumFrenzyChargesIsEqualToMaximumPowerCharges)
            || stats.ContainsKey(Stat.MaximumEnduranceChargesPlusWhileAffectedByDetermination)
            || stats.ContainsKey(Stat.MaximumFrenzyChargesPlusWhileAffectedByGrace)
            || stats.ContainsKey(Stat.MaximumPowerChargesPlusWhileAffectedByDiscipline);
        int baseMax = hasCharacterMax
            ? ChargeMaxima.Of(type, key => stats.GetValueOrDefault(key))
            : MonsterMaxCharges;
        return Math.Max(0, ActorScale.Saturate((long)baseMax + mapBonus));
    }

    /// <summary>Effective charge count for a monster or companion, clamping held charges to its maximum and
    /// respecting <see cref="ChargeScaling.CountsAsMaximum"/> (e.g. Ralakesh's Impatience).</summary>
    public static int MonsterEffectiveCharges(SpawnedMonster m, ChargeType type) =>
        EffectiveChargeCount(m.Effects.Stats, MonsterChargesOf(m), type, minimum: !m.Hostile);

    public static int MonsterEffectiveCharges(IReadOnlyDictionary<uint, int> stats,
        (int Endurance, int Frenzy, int Power) held, ChargeType type) =>
        EffectiveChargeCount(stats, held, type, minimum: true);

    static int EffectiveChargeCount(IReadOnlyDictionary<uint, int> stats,
        (int Endurance, int Frenzy, int Power) held, ChargeType type, bool minimum)
    {
        int maximum = MonsterChargeLimit(stats, type);
        if (ChargeScaling.CountsAsMaximum(type, key => stats.GetValueOrDefault(key)))
            return maximum;
        if (minimum && stats.GetValueOrDefault(Charges.ConversionFlag(type)) != 0) return 0;
        return HeldChargeCount(stats, held, type, maximum, minimum);
    }

    // Special charges use the actual stack and floor even when standard effects count as maximum.
    public static int CompanionHeldCharges(IReadOnlyDictionary<uint, int> stats,
        (int Endurance, int Frenzy, int Power) held, ChargeType type) =>
        HeldChargeCount(stats, held, type, MonsterChargeLimit(stats, type), minimum: true);

    static int HeldChargeCount(IReadOnlyDictionary<uint, int> stats,
        (int Endurance, int Frenzy, int Power) held, ChargeType type, int maximum, bool minimum)
    {
        int count = type switch
        {
            ChargeType.Endurance => held.Endurance,
            ChargeType.Frenzy => held.Frenzy,
            ChargeType.Power => held.Power,
            _ => 0,
        };
        int floor = minimum ? CompanionMinimum(stats, type, maximum) : 0;
        return Math.Clamp(count, floor, maximum);
    }

    static int CompanionMinimum(IReadOnlyDictionary<uint, int> stats, ChargeType type, int maximum) =>
        MinionHasChargeMinimum(stats)
            ? Charges.LimitsOf(type, key => stats.GetValueOrDefault(key), maximum: maximum).Minimum : 0;

    /// <summary>Grants <paramref name="count"/> charges of <paramref name="type"/> to <paramref name="m"/>, capped by its maximum
    /// and using its modified duration. Immediately syncs its temporary stats and client charge buff (refreshing duration even
    /// when already at max stacks).</summary>
    public static void GrantMonsterChargeLocked(GameArea? area, uint id, SpawnedMonster m, ChargeType type, double now, int count = 1) =>
        GrantMonsterChargeLocked(area, id, m, type, now, count, allowFriendly: false);

    public static void GrantMonsterChargeLocked(GameArea? area, uint id, SpawnedMonster m, ChargeType type, double now, int count, bool allowFriendly) =>
        GrantMonsterChargeCore(area, id, m, type, now, Random.Shared, count, allowFriendly);

    static void GrantMonsterChargeCore(GameArea? area, uint id, SpawnedMonster m, ChargeType type, double now,
        Random random, int count = 1, bool allowFriendly = false)
    {
        if (count <= 0 || m.Dead || m.Life == 0 || (!allowFriendly && !m.Hostile)) return;
        if (m.Hostile && NearbyEnemyBlocksChargeGain(area, m.Walk.Position(now), now)) return;
        var state = GetOrCreateChargeState(m);
        int refreshMask = 0;
        ReconcileMonsterCharges(area, id, m, state, now, ref refreshMask);
        int granted = AddMonsterCharges(area, id, m, state, type, count, now, ref refreshMask, random);
        SyncMonsterChargeStatsLocked(area, id, m, state, now, refreshMask);
        if (granted > 0 && (m.Hostile || !Charges.Converted(type, key => m.Effects[key])))
            ShareNearbyActorCharge(area, m.Walk.Position(now), type, granted, now);
    }

    static bool ActorCannotGainCharge(ChargeType type, Func<uint, int> get) =>
        ChargeTriggers.CannotGain(type, get) || type == ChargeType.Endurance
        && get(Stat.CannotGainEnduranceChargesWhileHaveOnslaught) != 0 && get(Stat.CurrentlyHasOnslaught) != 0;

    // Hit, skill and periodic grants use the same restrictions and expiry. Per-frenzy duration uses
    // the post-gain count, including a refresh at the cap. A rejected grant cannot refresh or share.
    static int AddMonsterCharges(GameArea? area, uint id, SpawnedMonster m, MonsterChargeState state, ChargeType type,
        int count, double now, ref int refreshMask, Random? random = null)
    {
        var effects = m.Effects;
        int Get(uint key) => effects[key];
        if (ActorCannotGainCharge(type, Get))
            return 0;
        int maximum = MonsterChargeMaximum(m, type);
        if (maximum <= 0) return 0;
        int held = type switch
        {
            ChargeType.Endurance => state.Endurance,
            ChargeType.Frenzy => state.Frenzy,
            _ => state.Power,
        };
        if (!m.Hostile) held = Math.Max(held, CompanionMinimum(effects.Stats, type, maximum));
        // Resolve the roll once for direct grants, pulses and companion triggers, before
        // calculating frenzy duration or testing the transition to maximum.
        if ((long)held + count < maximum && Get(ChargeGains.ToMaximumStat(type)) is > 0 and var chance
            && ChargeGains.Rolls(chance, random ?? Random.Shared))
            count = maximum - held;
        int next = (int)Math.Min(maximum, (long)held + count);
        int duration = Charges.LimitsOf(type, Get, next, maximum).DurationMs;
        if (duration <= 0) return 0;
        double until = now + duration / 1000d;
        switch (type)
        {
            case ChargeType.Endurance:
                state.Endurance = next;
                state.EnduranceUntil = until;
                break;
            case ChargeType.Frenzy:
                state.Frenzy = next;
                state.FrenzyUntil = until;
                break;
            case ChargeType.Power:
                state.Power = next;
                state.PowerUntil = until;
                break;
        }
        refreshMask |= 1 << (int)type;
        bool converted = !m.Hostile && Charges.Converted(type, Get);
        if (!m.Hostile && type is ChargeType.Power or ChargeType.Frenzy
            && CompanionEvents.TryGetValue(m, out var events) && !converted)
            events.Record(type == ChargeType.Power ? StatConditions.GainedPowerCharge : StatConditions.GainedFrenzyCharge, now);

        // Trigger once on the transition to maximum, never on a duration refresh at the cap or on converted charges.
        if (held < maximum && next == maximum && !converted)
        {
            if (type == ChargeType.Power)
            {
                if (Get(Stat.LoseAllPowerChargesOnReachingMaximumPowerCharges) != 0)
                {
                    state.Power = 0;
                    MonsterChargeLoss(area, id, m, state, type, next, 0, now, ref refreshMask);
                }
                if (Get(Stat.ShockedFor4SecondsOnReachingMaximumPowerCharges) != 0)
                    m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 4, now, static _ => 0, Get);
                if (Get(Stat.GainFrenzyChargeOnReachingMaximumPowerCharges) != 0)
                    AddMonsterCharges(area, id, m, state, ChargeType.Frenzy, 1, now, ref refreshMask, random);
            }
            else if (type == ChargeType.Endurance && Get(Stat.LoseAllEnduranceChargesWhenReachingMaximum) != 0)
            {
                state.Endurance = 0;
                MonsterChargeLoss(area, id, m, state, type, next, 0, now, ref refreshMask);
            }
        }
        return Math.Min(count, maximum);
    }

    static void MonsterChargeLoss(GameArea? area, uint id, SpawnedMonster m, MonsterChargeState state, ChargeType type,
        int before, int after, double now, ref int refreshMask)
    {
        if (before <= after || m.Dead || m.Life == 0 || type == ChargeType.Frenzy) return;
        var e = m.Effects;
        int floor = m.Hostile ? 0 : CompanionMinimum(e.Stats, type, MonsterChargeMaximum(m, type));
        int lost = before - Math.Max(floor, after);
        if (lost <= 0) return;
        if (type == ChargeType.Power && !m.Hostile && e[Stat.GainPowerChargePerSecondIfHaveNotLostPowerChargeRecently] != 0)
            CompanionCharges.LostPower(m, now);
        // Brutal/Affliction/Absorption charges are not standard charges, so standard on-loss triggers do not fire.
        if (!m.Hostile && Charges.Converted(type, key => e[key])) return;
        if (type == ChargeType.Power && e[Stat.GainEnduranceChargeOnPowerChargeExpiry] != 0)
            AddMonsterCharges(area, id, m, state, ChargeType.Endurance, lost, now, ref refreshMask);
        if (type == ChargeType.Endurance && e[Stat.GainXLifeWhenEnduranceChargeExpiresOrConsumed] is int life and > 0
            && !LifeRecovery.NonLeechBlocked(key => e[key]))
        {
            uint ceiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
            if (m.Life < ceiling)
            {
                uint previousLife = m.Life;
                m.Life = (uint)Math.Min(ceiling, m.Life + (long)life * lost);
                if (m.Life != previousLife)
                {
                    if (m.Life >= m.MaxLife)
                    {
                        if (!KeepsMinionLifeLeech(m)) MonsterLifeLeeches.Remove(m);
                        CompanionPoolsChanged(m, now);
                    }
                    uint lifeId = id != 0 ? id : m.ObjectId;
                    if (area is not null && lifeId != 0) area.Life.Set(lifeId, AreaLife.LifePool, m.Life);
                }
            }
        }
    }

    /// <summary>Removes <paramref name="count"/> (or all when <paramref name="count"/> is at most 0) charges of
    /// <paramref name="type"/> from monster <paramref name="m"/>.</summary>
    public static void LoseMonsterChargeLocked(GameArea? area, uint id, SpawnedMonster m, ChargeType type, double now, int count = 1)
    {
        if (!MonsterCharges.TryGetValue(m, out var state)) return;
        int refreshMask = 0;
        ReconcileMonsterCharges(area, id, m, state, now, ref refreshMask);
        int floor = m.Hostile ? 0 : CompanionMinimum(m.Effects.Stats, type, MonsterChargeMaximum(m, type));
        int before = type switch
        {
            ChargeType.Endurance => state.Endurance,
            ChargeType.Frenzy => state.Frenzy,
            _ => state.Power,
        };
        int next = count <= 0 ? 0 : Math.Max(0, before - count);
        if (next <= floor) next = 0;
        switch (type)
        {
            case ChargeType.Endurance:
                state.Endurance = next;
                break;
            case ChargeType.Frenzy:
                state.Frenzy = next;
                break;
            default:
                state.Power = next;
                break;
        }
        MonsterChargeLoss(area, id, m, state, type, before, next, now, ref refreshMask);
        if (next > 0) refreshMask |= 1 << (int)type;
        SyncMonsterChargeStatsLocked(area, id, m, state, now, refreshMask);
    }

    /// <summary>Called when a monster deals a hit (or casts a spell) on the player: triggers <c>of Frenzy</c>,
    /// <c>of Power</c>, <c>MonsterImplicitGainsPowerChargeOnHit1</c>, and <c>of Enervation</c> charge removal.
    /// This overload keeps the pre-skill-endurance signature for compiled mods.</summary>
    public static void MonsterChargesOnHitDealtLocked(Player player, uint id, SpawnedMonster m, bool spell, bool blocked, double now, Random random) =>
        MonsterChargesOnHitDealtLocked(player, id, m, spell, blocked, now, random, 0);

    /// <summary>Called when a monster deals a hit (or casts a spell) on the player: triggers <c>of Frenzy</c>,
    /// <c>of Power</c>, <c>MonsterImplicitGainsPowerChargeOnHit1</c>, and <c>of Enervation</c> charge removal.</summary>
    public static void MonsterChargesOnHitDealtLocked(Player player, uint id, SpawnedMonster m, bool spell, bool blocked, double now, Random random, int skillEndurancePct)
    {
        if (m.Dead || m.Life == 0 || !m.Hostile) return;
        var e = m.Effects;
        bool protectedCharges = !blocked && (e[Stat.MapMonstersStealCharges] > 0
            || e[Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct] > 0 || e[Stat.RemoveChargesOnHitPct] > 0
            || e[Stat.RemoveRandomChargeOnHitPct] > 0) && PlayerChargesProtectedFromMonsters(player);
        if (!blocked)
        {
            if (!protectedCharges) StealChargesOnMonsterHitLocked(player, id, m, victim: null, now, random);
            GainMonsterHitChargesLocked(player.Area, id, m, now, random, spell, skillEndurancePct);
        }

        if (spell && e[Stat.GainXPowerChargesOnCastingASpell] is int spellPower and > 0)
            GrantMonsterChargeCore(player.Area, id, m, ChargeType.Power, now, random, spellPower);

        if (!blocked && !protectedCharges && e[Stat.RemoveChargesOnHitPct] is int removePct and > 0
            && RandomRolls.Chance(removePct, 100, random))
        {
            // of Enervation: removes one Endurance, Frenzy and Power charge from the hit player (respecting converted
            // charges, minimum charges, loss triggers and client presentation sync via ChargeSession).
            var charges = ChargesOf(player);
            foreach (var type in Charges.Types)
                if (!charges.Converted(type) && charges.CanSpend(type))
                    charges.Enqueue(new ChargeEvent.Spend(type, 1, "of Enervation"));
        }

        if (!blocked && !protectedCharges && e[Stat.RemoveRandomChargeOnHitPct] is int randomRemovePct and > 0
            && RandomRolls.Chance(randomRemovePct, 100, random))
        {
            var charges = ChargesOf(player);
            Span<ChargeType> eligible = stackalloc ChargeType[Charges.Types.Length];
            int count = 0;
            foreach (var type in Charges.Types)
                if (charges.CanSpend(type)) eligible[count++] = type;
            if (count > 0)
                charges.Enqueue(new ChargeEvent.Spend(eligible[random.Next(count)], 1, "Eldritch Altar"));
        }
    }

    // Zana's Ingenuity always rolls one of these (sql: zana_ingenuity_random_mods); older copies have none.
    static readonly string[] ZanaIngenuityRolledMods =
        ["MaximumLifeUnique__27", "IncreasedEnergyShieldPercentUnique__6", "MaximumManaUnique__10"];

    static bool PlayerChargesProtectedFromMonsters(Player player)
    {
        if (CharacterPlayerStats(player).GetValueOrDefault(Stat.YourChargesCannotBeStolen) > 0) return true;
        // Copies generated before the ring rolled its lines may lack the charge row. Their native unique name still
        // identifies them. A rolled copy is protected only when it rolled that row.
        const uint zanaName = 2258649698;
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        return OldRing(PlayerInventories.Ring1) || OldRing(PlayerInventories.Ring2)
            || (OldRing(PlayerInventories.Ring3) && Ring3Enabled(player, items.EquipmentSnapshot()));

        bool OldRing(byte row) => items.Items(row).Any(entry => entry.Item.Rarity == ItemRarity.Unique
            && entry.Item.NameWords.Contains(zanaName) && !IsInactive(player, entry.Id)
            && !entry.Item.Mods.Any(mod => ZanaIngenuityRolledMods.Any(id => catalog.Mods.ById(id)?.Hash == mod.Hash)));
    }

    static void GainMonsterHitChargesLocked(GameArea area, uint id, SpawnedMonster monster, double now, Random random, bool spell, int skillEndurancePct = 0)
    {
        if (spell && monster.Effects[Stat.GainArcaneSurgeOnSpellHitByYouOrYourTotems] > 0)
            GrantEnemyBuff(area, id, monster, ArcaneSurgeBuffRow, ArcaneSurgeDurationMs / 1000d);
        int enduranceChance = (int)Math.Clamp((long)monster.Effects[Stat.AddEnduranceChargeOnSkillHitPct] + skillEndurancePct, 0, 100);
        if (RandomRolls.Chance(enduranceChance, 100, random))
            GrantEnduranceOnSkillHitLocked(area, id, monster, now, random);

        if (ItemEffectRules.Enabled)
        {
            foreach (var (stat, type) in ItemEffectRules.For(area.League).MonsterHitCharges)
                if (stat != Stat.AddEnduranceChargeOnSkillHitPct && RandomRolls.Chance(monster.Effects[stat], 100, random))
                    GrantMonsterChargeCore(area, id, monster, type, now, random);
            return;
        }
        if (monster.Effects[Stat.AddFrenzyChargeOnSkillHitPct] is > 0 and var frenzy
            && RandomRolls.Chance(frenzy, 100, random))
            GrantMonsterChargeCore(area, id, monster, ChargeType.Frenzy, now, random);
        if (monster.Effects[Stat.AddPowerChargeOnSkillHitPct] is > 0 and var power
            && RandomRolls.Chance(power, 100, random))
            GrantMonsterChargeCore(area, id, monster, ChargeType.Power, now, random);
    }

    static void GrantEnduranceOnSkillHitLocked(GameArea area, uint id, SpawnedMonster source, double now, Random random)
    {
        GrantMonsterChargeCore(area, id, source, ChargeType.Endurance, now, random);
        if (source.Effects[Stat.MonsterShareChargesWithPack] == 0) return;

        // The arena trio is placed as distinct boss objects outside ordinary monster packs.
        bool gladiator = source.Variety is { } variety && DaressoKaomEncounters.GladiatorTrio.Contains(variety.Id);
        if (!gladiator && source.PackId <= 0) return;
        foreach (var (allyId, ally) in area.Monsters)
        {
            if (allyId == id) continue;
            bool samePack = gladiator
                ? ally.Variety is { } member && DaressoKaomEncounters.GladiatorTrio.Contains(member.Id)
                : ally.PackId == source.PackId;
            if (samePack) GrantMonsterChargeCore(area, allyId, ally, ChargeType.Endurance, now, random);
        }
    }

    static void GainMonsterChargeWhenHitLocked(Player player, SpawnedMonster monster, double now)
    {
        if (ItemEffectRules.Enabled)
        {
            foreach (var (stat, type) in ItemEffectRules.For(player).MonsterWhenHitCharges)
                if (RandomRolls.Chance(monster.Effects[stat], 100, AreaRng(player)))
                    GrantMonsterChargeCore(player.Area, monster.ObjectId, monster, type, now, AreaRng(player));
            return;
        }
        if (monster.Effects[Stat.ChanceToGainEnduranceChargeWhenHitPct] is > 0 and var chance
            && RandomRolls.Chance(chance, 100, AreaRng(player)))
            GrantMonsterChargeCore(player.Area, monster.ObjectId, monster, ChargeType.Endurance, now, AreaRng(player));
    }

    static void GainChargesFromQuarterLifeLostLocked(GameArea area, SpawnedMonster monster, uint before, uint after,
        double now)
    {
        if (after == 0 || after >= before || monster.MaxLife == 0) return;
        // One charge of a kind a quarter: both stats are flags (Stats.dat Semantics 4; Mods holds 100 or 1),
        // not counts.
        bool frenzy = monster.Effects.GainFrenzyChargePerQuarterLifeValue > 0;
        bool power = monster.Effects.GainPowerChargePerQuarterLifeValue > 0;
        if (!frenzy && !power) return;
        uint maximum = monster.MaxLife;
        int previousQuarter = (int)(4L * (maximum - Math.Min(before, maximum)) / maximum);
        int currentQuarter = (int)(4L * (maximum - Math.Min(after, maximum)) / maximum);
        int quarters = currentQuarter - previousQuarter;
        if (quarters <= 0) return;
        if (frenzy)
            GrantMonsterChargeLocked(area, monster.ObjectId, monster, ChargeType.Frenzy, now, quarters);
        if (power)
            GrantMonsterChargeLocked(area, monster.ObjectId, monster, ChargeType.Power, now, quarters);
    }

    static (uint Life, bool StageStarts) TakeAreaDamageLocked(GameArea area, SpawnedMonster monster, int damage, double now)
    {
        uint before = monster.Life;
        var result = TakeDamageLocked(monster, damage, area);
        GainChargesFromQuarterLifeLostLocked(area, monster, before, result.Life, now);
        return result;
    }

    static void StealChargesOnMonsterHitLocked(Player player, uint attacker, SpawnedMonster monster, GolemState.Golem? victim,
        double now, Random random)
    {
        if (!monster.Hostile || monster.Dead || monster.Life == 0) return;
        var effects = monster.Effects;
        int chance = (int)Math.Clamp((long)effects[Stat.MapMonstersStealCharges]
            + effects[Stat.BaseStealPowerFrenzyEnduranceChargesOnHitPct], 0, 100);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, random)) return;
        if (victim is null)
        {
            var charges = ChargesOf(player);
            double at = Math.Max(now, ResourceEffectsTime(player));
            foreach (var type in Charges.Types)
                if (!charges.Converted(type) && charges.Spend(type, 1, at) > 0)
                    GrantMonsterChargeCore(player.Area, attacker, monster, type, now, random);
            return;
        }
        if (victim.ChargesFollowOwner || victim.Monster.Effects[Stat.YourChargesCannotBeStolen] > 0) return;
        ExpireMinionChargesLocked(player, victim, now);
        if (victim.CombatCharges is not { } local) return;
        int Get(uint key) => victim.Monster.Effects[key];
        foreach (var type in Charges.Types)
        {
            if (Charges.Converted(type, Get)) continue;
            int? maximum = GolemStat(victim.Player, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
                ? ChargeMaxima.Of(type, key => GolemStat(victim.Player, key)) : null;
            var limits = Charges.LimitsOf(type, Get, local.Held(type), maximum);
            var (before, count) = local.Lose(type, 1, limits);
            if (count == before) continue;
            PublishMinionChargeLocked(player, victim, type, count, count <= limits.Minimum
                ? double.PositiveInfinity : local.ExpiresAt(type), now);
            MinionChargeLossLocked(player, victim, type, before - count, now);
            GrantMonsterChargeCore(player.Area, attacker, monster, type, now, random);
        }
    }

    static bool CanTakeMonsterCharge(SpawnedMonster monster, ChargeType type) =>
        monster.Effects[Stat.YourChargesCannotBeStolen] <= 0 && monster.Effects[Charges.ConversionFlag(type)] == 0;

    static void StealMonsterChargesOnHitLocked(Player player, SpawnedMonster monster, double now, int chance, Random random,
        GolemState.Golem? minion = null, SpawnedMonster? ally = null)
    {
        if (chance <= 0 || player.PlayerLife == 0 || !monster.Hostile || monster.Dead || monster.Life == 0
            || monster.Invulnerable || !MonsterCharges.TryGetValue(monster, out var source)) return;
        int refreshMask = 0;
        ReconcileMonsterCharges(player.Area, monster.ObjectId, monster, source, now, ref refreshMask);
        SyncMonsterChargeStatsLocked(player.Area, monster.ObjectId, monster, source, now, refreshMask);
        bool endurance = source.Endurance > 0 && source.EnduranceUntil > now && CanTakeMonsterCharge(monster, ChargeType.Endurance);
        bool frenzy = source.Frenzy > 0 && source.FrenzyUntil > now && CanTakeMonsterCharge(monster, ChargeType.Frenzy);
        bool power = source.Power > 0 && source.PowerUntil > now && CanTakeMonsterCharge(monster, ChargeType.Power);
        if (!(endurance || frenzy || power) || !RandomRolls.Chance(chance, 100, random)) return;
        if (minion is { ChargesFollowOwner: true }) return;
        refreshMask = 0;
        if (endurance) Steal(ChargeType.Endurance, ref source.Endurance);
        if (frenzy) Steal(ChargeType.Frenzy, ref source.Frenzy);
        if (power) Steal(ChargeType.Power, ref source.Power);
        SyncMonsterChargeStatsLocked(player.Area, monster.ObjectId, monster, source, now, refreshMask);

        void Steal(ChargeType type, ref int held)
        {
            held--;
            MonsterChargeLoss(player.Area, monster.ObjectId, monster, source, type, held + 1, held, now, ref refreshMask);
            if (ally is not null) GrantMonsterChargeCore(player.Area, ally.ObjectId, ally, type, now, random, count: 1, allowFriendly: true);
            else if (minion is null) ChargesOf(player).Enqueue(new ChargeEvent.Grant(type, 1, "stolen from a monster"));
            else GrantMinionChargeLocked(player, minion, type, 1, now);
        }
    }

    /// <summary>Player hits with stolen <c>remove_charges_on_hit_%</c> ("of Enervation"): removes one Endurance, Frenzy
    /// and Power charge from the hit monster on roll.</summary>
    static void RemoveMonsterChargesOnHitLocked(Player player, SpawnedMonster monster, double now, int chance, Random random)
    {
        if (chance <= 0 || player.PlayerLife == 0 || !monster.Hostile || monster.Dead || monster.Life == 0
            || monster.Invulnerable || !MonsterCharges.TryGetValue(monster, out var source)) return;
        int refreshMask = 0;
        ReconcileMonsterCharges(player.Area, monster.ObjectId, monster, source, now, ref refreshMask);
        SyncMonsterChargeStatsLocked(player.Area, monster.ObjectId, monster, source, now, refreshMask);
        bool endurance = source.Endurance > 0 && source.EnduranceUntil > now && CanTakeMonsterCharge(monster, ChargeType.Endurance);
        bool frenzy = source.Frenzy > 0 && source.FrenzyUntil > now && CanTakeMonsterCharge(monster, ChargeType.Frenzy);
        bool power = source.Power > 0 && source.PowerUntil > now && CanTakeMonsterCharge(monster, ChargeType.Power);
        if (!(endurance || frenzy || power) || !RandomRolls.Chance(chance, 100, random)) return;
        refreshMask = 0;
        if (endurance) source.Endurance--;
        if (frenzy) source.Frenzy--;
        if (power) source.Power--;
        if (endurance) MonsterChargeLoss(player.Area, monster.ObjectId, monster, source, ChargeType.Endurance, source.Endurance + 1, source.Endurance, now, ref refreshMask);
        if (power) MonsterChargeLoss(player.Area, monster.ObjectId, monster, source, ChargeType.Power, source.Power + 1, source.Power, now, ref refreshMask);
        SyncMonsterChargeStatsLocked(player.Area, monster.ObjectId, monster, source, now, refreshMask);
    }

    public static bool SpendMonsterEnduranceChargeLocked(GameArea area, SpawnedMonster monster, double now)
    {
        if (!MonsterCharges.TryGetValue(monster, out var state)) return false;
        int refreshMask = 0;
        ReconcileMonsterCharges(area, monster.ObjectId, monster, state, now, ref refreshMask);
        if (!monster.Hostile && Charges.Converted(ChargeType.Endurance, key => monster.Effects[key]))
        {
            if (refreshMask != 0) SyncMonsterChargeStatsLocked(area, monster.ObjectId, monster, state, now, refreshMask);
            return false;
        }
        int floor = monster.Hostile ? 0 : CompanionMinimum(monster.Effects.Stats, ChargeType.Endurance, MonsterChargeMaximum(monster, ChargeType.Endurance));
        if (state.Endurance <= floor || now >= state.EnduranceUntil)
        {
            if (refreshMask != 0) SyncMonsterChargeStatsLocked(area, monster.ObjectId, monster, state, now, refreshMask);
            return false;
        }
        int before = state.Endurance;
        int next = before - 1;
        if (next <= floor) next = 0;
        state.Endurance = next;
        MonsterChargeLoss(area, monster.ObjectId, monster, state, ChargeType.Endurance, before, next, now, ref refreshMask);
        if (next > 0) refreshMask |= 1 << (int)ChargeType.Endurance;
        SyncMonsterChargeStatsLocked(area, monster.ObjectId, monster, state, now, refreshMask);
        return true;
    }

    /// <summary>Steps monster charge expiry and periodic generators (<c>of Endurance</c>, <c>Charged</c>,
    /// <c>Enraging</c>) once per recovery tick (every 0.5 s).</summary>
    public static void StepMonsterChargesLocked(GameArea area, IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now, Random rng)
    {
        ushort chargedHash = _chargedModHash, enragingHash = _enragingModHash;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, m) = living[i];
            if (m.Dead || m.Life == 0) continue;
            if (!m.Hostile)
            {
                if (MonsterCharges.TryGetValue(m, out var allied))
                {
                    int alliedRefresh = 0;
                    ReconcileMonsterCharges(area, id, m, allied, now, ref alliedRefresh);
                    SyncMonsterChargeStatsLocked(area, id, m, allied, now, alliedRefresh);
                }
                continue;
            }

            bool hasEnduranceGen = m.Effects[Stat.GainEnduranceChargePerSecondIfHaveBeenHitRecently] > 0;
            bool hasMapChargeGen = m.Effects[Stat.MapMonstersGainXFrenzyChargesEvery20Seconds] > 0
                || m.Effects[Stat.MapMonstersGainXEnduranceChargesEvery20Seconds] > 0
                || m.Effects[Stat.MapMonstersGainXPowerChargesEvery20Seconds] > 0;
            if (!MonsterCharges.TryGetValue(m, out var state))
            {
                bool hasDaemonMod = false;
                if (m.Rarity is MonsterRarity.Magic or MonsterRarity.Rare)
                {
                    var modList = m.Mods.Mods;
                    for (int j = 0; j < modList.Count; j++)
                    {
                        ushort h = modList[j].Hash;
                        if ((chargedHash != 0 && h == chargedHash) || (enragingHash != 0 && h == enragingHash))
                        {
                            hasDaemonMod = true;
                            break;
                        }
                    }
                }
                if (!hasEnduranceGen && !hasMapChargeGen && !hasDaemonMod) continue;
                state = GetOrCreateChargeState(m);
            }

            if (state is null) continue;
            EnsureChargeModFlags(m, state);

            int refreshMask = 0;
            ReconcileMonsterCharges(area, id, m, state, now, ref refreshMask);

            // of Endurance: +1 Endurance charge every 1 s while hit within the last 4 s.
            if (hasEnduranceGen && now - m.PlayerHitAt <= RecentlySeconds && now - state.LastEnduranceTickAt >= 1.0
                && !NearbyEnemyBlocksChargeGain(area, m.Walk.Position(now), now))
            {
                state.LastEnduranceTickAt = now;
                int gain = m.Effects[Stat.GainEnduranceChargePerSecondIfHaveBeenHitRecently];
                AddMonsterCharges(area, id, m, state, ChargeType.Endurance, gain, now, ref refreshMask, rng);
            }

            // Charged / Enraging: periodically pulse charges to self and nearby living hostile allies.
            if ((state.HasChargedMod || state.HasEnragingMod) && now - state.LastDaemonPulseAt >= MonsterDaemonChargeIntervalSeconds)
            {
                state.LastDaemonPulseAt = now;
                var origin = m.Walk.Position(now);
                double r2 = MonsterDaemonChargeRadiusCells * MonsterDaemonChargeRadiusCells;
                ChargeType pulseType = state.HasChargedMod
                    ? (ChargeType)rng.Next(3)
                    : ChargeType.Frenzy;
                for (int k = 0; k < living.Count; k++)
                {
                    var (allyId, ally) = living[k];
                    if (!ally.Hostile || ally.Dead || ally.Life == 0) continue;
                    var at = ally.Walk.Position(now);
                    double dx = at.X - origin.X, dy = at.Y - origin.Y;
                    if (dx * dx + dy * dy <= r2)
                        GrantMonsterChargeCore(area, allyId, ally, pulseType, now, rng);
                }
            }

            if (!hasMapChargeGen) state.LastMapChargeTickAt = double.NegativeInfinity;
            else
            {
                if (double.IsNegativeInfinity(state.LastMapChargeTickAt))
                    state.LastMapChargeTickAt = now;
                else if (now - state.LastMapChargeTickAt >= 20.0)
                {
                    state.LastMapChargeTickAt = now;
                    int frenzyGain = m.Effects[Stat.MapMonstersGainXFrenzyChargesEvery20Seconds];
                    int enduranceGain = m.Effects[Stat.MapMonstersGainXEnduranceChargesEvery20Seconds];
                    int powerGain = m.Effects[Stat.MapMonstersGainXPowerChargesEvery20Seconds];
                    if (frenzyGain > 0) GrantMonsterChargeCore(area, id, m, ChargeType.Frenzy, now, rng, frenzyGain);
                    if (enduranceGain > 0) GrantMonsterChargeCore(area, id, m, ChargeType.Endurance, now, rng, enduranceGain);
                    if (powerGain > 0) GrantMonsterChargeCore(area, id, m, ChargeType.Power, now, rng, powerGain);
                }
            }

            SyncMonsterChargeStatsLocked(area, id, m, state, now, refreshMask);
        }
    }

    public static void ExpireCompanionChargesLocked(GameArea area, ActiveCompanion companion, double now) =>
        RefreshMonsterChargeStatsLocked(area, companion.EntityId, companion.Monster, now);

    /// <summary>Reconciles and re-syncs monster charge temporary stats after expiry or base mod changes
    /// (e.g. equipping/unequipping Ralakesh's Impatience or max-charge modifiers on a companion).</summary>
    public static void RefreshMonsterChargeStatsLocked(GameArea? area, uint id, SpawnedMonster m, double now)
    {
        if (!MonsterCharges.TryGetValue(m, out var state)) return;
        int refreshMask = 0;
        ReconcileMonsterCharges(area, id, m, state, now, ref refreshMask);
        SyncMonsterChargeStatsLocked(area, id, m, state, now, refreshMask);
    }

    static void ReconcileMonsterCharges(GameArea? area, uint id, SpawnedMonster monster, MonsterChargeState state, double now,
        ref int refreshMask)
    {
        int endurance = state.Endurance, power = state.Power;
        if (now >= state.EnduranceUntil) state.Endurance = 0;
        else if (state.Endurance > 0) state.Endurance = Math.Min(state.Endurance, MonsterChargeMaximum(monster, ChargeType.Endurance));
        if (now >= state.FrenzyUntil) state.Frenzy = 0;
        else if (state.Frenzy > 0) state.Frenzy = Math.Min(state.Frenzy, MonsterChargeMaximum(monster, ChargeType.Frenzy));
        if (now >= state.PowerUntil) state.Power = 0;
        else if (state.Power > 0) state.Power = Math.Min(state.Power, MonsterChargeMaximum(monster, ChargeType.Power));
        // Reconcile all three clocks before a power loss can grant a fresh endurance charge.
        if (endurance > 0 && now >= state.EnduranceUntil)
            MonsterChargeLoss(area, id, monster, state, ChargeType.Endurance, endurance, 0, now, ref refreshMask);
        if (power > 0 && now >= state.PowerUntil)
            MonsterChargeLoss(area, id, monster, state, ChargeType.Power, power, 0, now, ref refreshMask);
    }

    /// <summary>Clears monster charges, temporary stats, and charge buff icons (rows 27/28/29 and converted rows) on death.</summary>
    public static void ClearMonsterChargesLocked(GameArea area, uint id, SpawnedMonster m)
    {
        if (!MonsterCharges.TryGetValue(m, out var state)) return;
        bool hadEndurance = state.AppliedEndurance > 0 || state.Endurance > 0;
        bool hadFrenzy = state.AppliedFrenzy > 0 || state.Frenzy > 0;
        bool hadPower = state.AppliedPower > 0 || state.Power > 0;
        var prevConversion = state.AppliedConversion;
        state.Endurance = state.Frenzy = state.Power = 0;
        state.AppliedEndurance = state.AppliedFrenzy = state.AppliedPower = 0;
        state.AppliedPermanent = default;
        state.AppliedConversion = default;
        if (hadEndurance || hadFrenzy || hadPower)
            m.RemoveTemporaryStats(MonsterChargeStatsKey);
        if (id == 0) return;
        if (hadEndurance)
        {
            area.Buffs.Clear(id, ChargeBuffs.Row(ChargeType.Endurance, false), id);
            if (prevConversion.Endurance) area.Buffs.Clear(id, ChargeBuffs.Row(ChargeType.Endurance, true), id);
        }
        if (hadFrenzy)
        {
            area.Buffs.Clear(id, ChargeBuffs.Row(ChargeType.Frenzy, false), id);
            if (prevConversion.Frenzy) area.Buffs.Clear(id, ChargeBuffs.Row(ChargeType.Frenzy, true), id);
        }
        if (hadPower)
        {
            area.Buffs.Clear(id, ChargeBuffs.Row(ChargeType.Power, false), id);
            if (prevConversion.Power) area.Buffs.Clear(id, ChargeBuffs.Row(ChargeType.Power, true), id);
        }
    }

    // The companion's equipment already supplies minimum and counted-maximum bonuses. Keep only
    // the excess from expiring charges in the temporary stats, including after equipment changes.
    static (int Endurance, int Frenzy, int Power) PermanentChargeBonuses(SpawnedMonster m)
    {
        if (m.Hostile) return default;
        var stats = m.Effects.Stats;
        if (!MinionHasChargeMinimum(stats) && stats.GetValueOrDefault(ChargeScaling.AllCountAsMaximum) == 0
            && stats.GetValueOrDefault(ChargeScaling.CountAsMaximumStat(ChargeType.Endurance)) == 0
            && stats.GetValueOrDefault(ChargeScaling.CountAsMaximumStat(ChargeType.Frenzy)) == 0
            && stats.GetValueOrDefault(ChargeScaling.CountAsMaximumStat(ChargeType.Power)) == 0)
            return default;
        return (MonsterEffectiveCharges(stats, default, ChargeType.Endurance),
            MonsterEffectiveCharges(stats, default, ChargeType.Frenzy),
            MonsterEffectiveCharges(stats, default, ChargeType.Power));
    }

    static void SyncMonsterChargeStatsLocked(GameArea? area, uint id, SpawnedMonster m, MonsterChargeState state, double now, int refreshMask = 0)
    {
        var permanent = PermanentChargeBonuses(m);
        bool Converted(ChargeType type) => !m.Hostile && m.Effects[Charges.ConversionFlag(type)] != 0;
        var conversion = (Endurance: Converted(ChargeType.Endurance), Frenzy: Converted(ChargeType.Frenzy),
            Power: Converted(ChargeType.Power));
        bool countsChanged = state.Endurance != state.AppliedEndurance
            || state.Frenzy != state.AppliedFrenzy
            || state.Power != state.AppliedPower
            || permanent != state.AppliedPermanent || conversion != state.AppliedConversion;
        if (!countsChanged && refreshMask == 0)
            return;

        bool hadEndurance = state.AppliedEndurance > 0;
        bool hadFrenzy = state.AppliedFrenzy > 0;
        bool hadPower = state.AppliedPower > 0;
        var prevConversion = state.AppliedConversion;

        if (countsChanged)
        {
            state.AppliedEndurance = state.Endurance;
            state.AppliedFrenzy = state.Frenzy;
            state.AppliedPower = state.Power;
            state.AppliedPermanent = permanent;
            state.AppliedConversion = conversion;

            int tempEndurance = conversion.Endurance ? 0 : Math.Max(0, state.Endurance - permanent.Endurance);
            int tempFrenzy = conversion.Frenzy ? 0 : Math.Max(0, state.Frenzy - permanent.Frenzy);
            int tempPower = conversion.Power ? 0 : Math.Max(0, state.Power - permanent.Power);

            if (tempEndurance == 0 && tempFrenzy == 0 && tempPower == 0)
            {
                m.RemoveTemporaryStats(MonsterChargeStatsKey);
            }
            else
            {
                var buf = state.StatBuffer;
                buf.Clear();
                if (tempEndurance > 0)
                {
                    buf[Stat.BaseResistAllElementsPct] = 15 * tempEndurance;
                    buf[Stat.BaseAdditionalPhysicalDamageReductionPct] = 15 * tempEndurance;
                }
                if (tempFrenzy > 0)
                {
                    buf[Stat.AttackSpeedPlusPct] = 15 * tempFrenzy;
                    buf[Stat.BaseCastSpeedPlusPct] = 15 * tempFrenzy;
                    buf[Stat.BaseMovementVelocityPlusPct] = 5 * tempFrenzy;
                }
                if (tempPower > 0)
                {
                    buf[Stat.CriticalStrikeChancePlusPct] = 200 * tempPower;
                    // Hostile only: a mercenary companion's and a minion's gear already counts this stat.
                    if (m.Hostile && m.Effects[Stat.CastSpeedPlusPctPerPowerCharge] is not 0 and var castSpeed)
                        buf[Stat.BaseCastSpeedPlusPct] = buf.GetValueOrDefault(Stat.BaseCastSpeedPlusPct)
                            + castSpeed * tempPower;
                }
                m.SetTemporaryStats(MonsterChargeStatsKey, new Dictionary<uint, int>(buf));
            }
        }

        if (area is null || id == 0) return;
        if (countsChanged || (refreshMask & (1 << (int)ChargeType.Endurance)) != 0)
            SyncChargeBuff(area, id, ChargeType.Endurance, conversion.Endurance, prevConversion.Endurance,
                state.Endurance, hadEndurance, state.EnduranceUntil - now);
        if (countsChanged || (refreshMask & (1 << (int)ChargeType.Frenzy)) != 0)
            SyncChargeBuff(area, id, ChargeType.Frenzy, conversion.Frenzy, prevConversion.Frenzy,
                state.Frenzy, hadFrenzy, state.FrenzyUntil - now);
        if (countsChanged || (refreshMask & (1 << (int)ChargeType.Power)) != 0)
            SyncChargeBuff(area, id, ChargeType.Power, conversion.Power, prevConversion.Power,
                state.Power, hadPower, state.PowerUntil - now);
    }

    static void SyncChargeBuff(GameArea area, uint id, ChargeType type, bool converted, bool wasConverted,
        int count, bool had, double remaining)
    {
        ushort row = ChargeBuffs.Row(type, converted);
        if (had && converted != wasConverted)
            area.Buffs.Clear(id, ChargeBuffs.Row(type, wasConverted), id);
        if (count > 0)
        {
            area.Buffs.Set(id, new(row, id, Stacks: (ushort)count,
                U68: remaining > 0 ? Buff.Seconds(remaining) : null));
        }
        else if (had)
        {
            area.Buffs.Clear(id, row, id);
        }
    }
}
