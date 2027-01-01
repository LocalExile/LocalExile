using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

public static partial class Game
{
    public const uint DecayOnHit = Stat.DealChaosDamagePerSecondFor10SecondsOnHit;
    // The stat id is historical: the pinned client's stat description says eight seconds.
    public const double MonsterDecaySeconds = 8;
    const ushort DecayBuffRow = 766;
    sealed class DecayState
    {
        public readonly MonsterIgnites Damage = new();
        public ushort? Buff;
        public double TakenCarry, Rate = 1;
        public double[]? ShiftedCarry;
    }
    static readonly RuleTable<Player, DecayState> Decays = new();

    enum DecayActor { Player, Totem, Trap, Mine }

    readonly record struct DecayContact(DecayActor Actor, uint Source = 0, double? More = null);

    static readonly uint[] DecayMoreStats =
    [
        Stat.ActiveSkillDamagePlusPctFinal, Stat.SupportVoidManipulationChaosDamagePlusPctFinal,
        Stat.SupportEfficacyDamageOverTimePlusPctFinal, Stat.SupportRapidDecayDamageOverTimePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal, Stat.SupportReducedDurationDamagePlusPctFinal,
        Stat.CastOnDamageTakenDamagePlusPctFinal, Stat.CastOnWardBreakDamagePlusPctFinal, Stat.SupportCastOnCritSpellDamagePlusPctFinal,
        Stat.SupportCastWhileChannellingTriggeredSkillDamagePlusPctFinal, Stat.SupportSpellslingerDamagePlusPctFinal,
        Stat.SupportDivineCryDamagePlusPctFinal, Stat.SupportBrandDamagePlusPctFinal,
        Stat.UniqueRingSupportEffectDamagePlusPctFinal, Stat.SupportStormBarrierDamagePlusPctFinal,
        Stat.SupportSpellCascadeDamagePlusPctFinal,
    ];

    static void ApplySkillDecayLocked(Player player, uint id, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int>? skill, bool spell, double now,
        DecayContact contact, uint decayStat = DecayOnHit)
    {
        long basis = (long)caster.GetValueOrDefault(decayStat) + (skill?.GetValueOrDefault(decayStat) ?? 0);
        if (basis <= 0 || target is not { Hostile: true, Dead: false, Invulnerable: false, EntranceGrace: false }) return;
        ApplySkillDecayCoreLocked(player, id, target, caster, skill, spell, now, contact, basis);
    }

    static void ApplySkillDecayCoreLocked(Player player, uint id, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int>? skill, bool spell, double now,
        DecayContact contact, long basis)
    {
        int Get(uint key) => ActorScale.Saturate((long)caster.GetValueOrDefault(key) + (skill?.GetValueOrDefault(key) ?? 0));
        if (DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)
            || spell && Get(Stat.SpellSkillsDealNoDamage) != 0
            || contact.Actor == DecayActor.Player && (Get(Stat.DealNoDamageYourself) != 0 || Get(Stat.KeystoneAncestralBond) != 0))
            return;

        // Decay is a non-ailment debuff. It uses the hit skill's applicable modifiers and its own fixed
        // base duration. Spell-damage, attack, projectile, area and ailment modifiers cannot scale the debuff itself;
        // spell-DoT modifiers apply when the hitting skill is a spell.
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.ChaosDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct)
            + (spell ? Get(Stat.DamageOverTimePlusPctWithSpells) : 0);
        double multiplier = (double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
            + (spell ? Get(Stat.DamageOverTimeMultiplierPlusWithSpells) : 0);
        double More(uint key) => Math.Max(0, 1 + Get(key) / 100.0);
        double more = contact.More ?? 1;
        foreach (uint key in DecayMoreStats) more *= More(key);
        if (player.PlayerLife == 0) more *= More(Stat.CastOnDeathDamagePlusPctFinalWhileDead);
        if (contact.Actor == DecayActor.Totem)
        {
            increased += Get(Stat.TotemDamagePlusPct);
            more *= More(Stat.SupportTotemDamagePlusPctFinal) * More(Stat.SupportAdditionalTotemDamagePlusPctFinal)
                * More(Stat.SupportFocusedBallistaTotemDamagePlusPctFinal) * More(Stat.SupportCrabTotemDamagePlusPctFinal);
        }
        if (contact.Actor is DecayActor.Trap or DecayActor.Mine)
        {
            bool mine = contact.Actor == DecayActor.Mine;
            increased += (double)Get(Stat.TrapOrMineDamagePlusPct) + Get(mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct);
            foreach (uint key in PlacedChaosGroundMoreStats) more *= More(key);
            more *= More(Stat.SkitterbotsTrapMineDamagePlusPctFinal);
        }
        double dps = basis * Math.Max(0, 1 + increased / 100) * Math.Max(0, 1 + multiplier / 100) * more
            * HitRollsFor(caster).DamageFactor * Game.SupportedDotMore(DamageType.Chaos, Get);
        ApplyDecayToMonsterLocked(player, id, target, dps, now, contact.Source == 0 ? player.Id : contact.Source,
            KillLootSupport.Read(skill));
    }

    static void ApplyMinionDecayLocked(Player player, GolemState.Golem fighter, GolemState.Ability ability,
        uint id, SpawnedMonster target, double now, bool beastCompanion = false)
    {
        var effects = fighter.Monster.Effects;
        int Get(uint key) => ActorScale.Saturate((long)effects[key] + GolemStat(ability.Stats, key));
        int basis = Get(DecayOnHit);
        if (basis <= 0 || DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)) return;
        // The beast contact carries temporary combat inputs and does not own the minion lifecycle.
        var (_, supportedDps, _) = beastCompanion
            ? MinionHazardDamage(player, fighter, now, basis, area: false, ownerStats: CharacterPlayerStats(player))
            : GolemHazardDamage(player, fighter, now, basis, area: false);
        double dps = effects.OverTime(supportedDps, DamageType.Chaos)
            * DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        ApplyDecayToMonsterLocked(player, id, target, dps, now, fighter.Id, KillLootSupport.Read(ability.Stats));
    }

    static void ApplyDecayToMonsterLocked(Player player, uint id, SpawnedMonster target, double dps, double now, uint source,
        KillLootSupport loot)
    {
        var decay = target.Decay;
        decay.SetExpiryRate(now, target.RecipientDebuffRate);
        if (!decay.Add(now, dps, MonsterDecaySeconds, loot, spreadOwner: player)) return;
        player.Area.ActiveDecayMonsters.Add(id);
        ShowDot(player, id, ref decay.Buff, ref decay.BuffSource,
            new(DecayBuffRow, source, U68: Buff.Seconds(decay.RemainingBase(now))));
    }

    internal static Task TickMonsterDecays(Player player) =>
        TickStrongestDots(player, player.Area.ActiveDecayMonsters, m => m.Decay,
            (m, now) => MonsterDotTaken(m, DamageType.Chaos, now), "dies from Decay", DamageType.Chaos, skill: "Decay");

    public static void ApplyMonsterDecayLocked(Player player, uint source, SpawnedMonster monster, bool blocked,
        double now, IReadOnlyDictionary<uint, int> playerStats)
    {
        int carried = monster.Mods.Effects[DecayOnHit] + (monster.EncounterStats?.GetValueOrDefault(DecayOnHit) ?? 0);
        foreach (var temporary in monster.TemporaryStats.Values) carried += temporary.GetValueOrDefault(DecayOnHit);
        if (carried <= 0) return;
        var effects = monster.Effects;
        int basis = effects[DecayOnHit];
        if (basis <= 0 || blocked || player.Immune || player.PlayerLife == 0 || player.Closed || player.LeavingArea || InGracePeriod(player)
            || playerStats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0) return;
        double dps = effects.OverTime(basis, DamageType.Chaos, MonsterOnLowLife(monster) ? effects[Stat.DamagePlusPctWhenOnLowLife] : 0)
            * monster.Ailments.ChillDamageDealtFactor(now);
        var state = Decays.GetValue(player, _ => new());
        RetimeDecay(player, state, now, playerStats);
        if (!state.Damage.Add(now, dps, MonsterDecaySeconds)) return;
        DecayIcon(player, state, now, source);
    }

    public static double PlayerDecayStarted(Player player) =>
        Decays.TryGetValue(player, out var state) ? state.Damage.LastApplied : double.NegativeInfinity;

    public static void ClearPlayerDecay(Player player)
    {
        if (!Decays.TryGetValue(player, out var state)) return;
        state.Damage.Clear();
        state.TakenCarry = 0;
        DecayIcon(player, state, 0);
        Decays.Remove(player);
    }

    static void DecayIcon(Player player, DecayState state, double now, uint source = 0)
    {
        if (state.Buff is ushort previous)
            player.Minions.OutputQueue.Add(new(InstanceEntities.RemoveBuff(player.Id, previous), "Decay ends", WorldId: player.Id));
        state.Buff = null;
        if (!state.Damage.Burning) return;
        ushort buff = player.NextBuff++;
        state.Buff = buff;
        player.Minions.OutputQueue.Add(new(InstanceEntities.AddBuff(player.Id, buff, DecayBuffRow, source,
            u68: BitConverter.SingleToUInt32Bits((float)Math.Max(0, state.Damage.Until - now))), "Decay", WorldId: player.Id));
    }

    static void RetimeDecay(Player player, DecayState state, double now, IReadOnlyDictionary<uint, int> playerStats)
    {
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        double rate = RecipientEffectTime.Rate(2, Get);
        if (rate == state.Rate) return;
        state.Damage.SetExpiryRate(now, rate);
        state.Rate = rate;
        if (state.Buff is not null) DecayIcon(player, state, now);
    }

    /// <summary>Whether Decay is active on the player and when it ends.</summary>
    public static (bool Active, double Until) PlayerDecayInfo(Player player, double now) =>
        Decays.TryGetValue(player, out var state) && state.Damage.Burning && state.Damage.Until > now
            ? (true, state.Damage.Until)
            : default;

    public static int AdvancePlayerDecayLocked(Player player, double now, IReadOnlyDictionary<uint, int> playerStats,
        bool chaosImmune, double dotTakenFactor) =>
        AdvancePlayerDecayLocked(player, now, playerStats, chaosImmune, dotTakenFactor, now, null);

    static int AdvancePlayerDecayLocked(Player player, double now, IReadOnlyDictionary<uint, int> playerStats,
        bool chaosImmune, double dotTakenFactor, double from, HashSet<DamageType>? shiftedImmunities)
    {
        if (!Decays.TryGetValue(player, out var state) || !state.Damage.Burning) return 0;
        RetimeDecay(player, state, now, playerStats);
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        bool immune = player.Immune || chaosImmune || Get(Stat.BaseCannotBeDamaged) != 0;
        if (immune)
        {
            state.Damage.DiscardDamageCarry();
            state.TakenCarry = 0;
            state.ShiftedCarry = null;
        }
        if (shiftedImmunities is not null)
        {
            // Shift before mitigation. Only the remaining chaos portion can bypass ordinary ES.
            double rawFactor = immune ? 0 : PlayerAilmentDamageTakenFactor(player, now, 0) * dotTakenFactor;
            int raw = state.Damage.Advance(now, rawFactor);
            if (!state.Damage.Burning) DecayIcon(player, state, now);
            return immune || raw <= 0 ? 0 : ApplyShiftedOverTimeDamageLocked(player, DamageType.Chaos, raw,
                from, now, playerStats, shiftedImmunities, out _, out _, typedCarry: state.ShiftedCarry ??= new double[5]);
        }
        double factor = immune ? 0 : DamageModel.Mitigate(1d, Resistance(player, DamageType.Chaos) + Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct), MaxResistance(player, DamageType.Chaos))
            * PlayerAilmentDamageTakenFactor(player, now, 0) * dotTakenFactor * TypedDotFinalFactor(DamageType.Chaos, Get);
        int damage = state.Damage.Advance(now, factor);
        if (!state.Damage.Burning) DecayIcon(player, state, now);
        damage = PlayerTakenOverTime(player, damage, Get, ref state.TakenCarry,
            IncomingResourceDefences.LessTakenPct(player.Pools, Get), typedIncreasedPct: TypedDotIncreasedPct(DamageType.Chaos, Get, player.InCausticCloud),
            finalTakenPct: Get(IncomingResourceDefences.UnhingedSaneDamageFinal));
        return DamagePlayerChaosOverTime(player, damage, now, playerStats);
    }
}
