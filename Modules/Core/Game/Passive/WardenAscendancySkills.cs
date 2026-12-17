using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string BarkskinEffect = "Barkskin";
    public const string AilmentBearerEffect = "AilmentBearer";

    // BuffDefinitions rows verified in data/client.db (3.29.3c/d):
    // [2318] barkskin (Invisible=1, SkillBuff=1, CancelOnDeath=1, Removable=1)
    // [2319] barkskin_stacks (Name='Bark', ShowCount=1, Visual=2063, Max=max_barkskin_stacks, Cur=current_barkskin_stacks)
    // [2463] ailment_bearer_buff (Name='Unbound', Visual=2163, GrantedFlags=['ailment_bearer_active'])
    // [2475] ailment_bearer_activation_buff (Name='Unbound Fury', Limit=100, Visual=2158)
    public const ushort BarkskinBuffRow = 2318;
    public const ushort BarkskinStacksBuffRow = 2319;
    public const ushort UnboundBuffRow = 2463;
    public const ushort UnboundFuryBuffRow = 2475;

    public const double BarkskinGainIntervalSeconds = 1.0;
    public const double UnboundFuryAilmentCooldownSeconds = 0.2;
    public const int DefaultMaxBarkskinStacks = 10;
    public const int DefaultMaxUnboundFury = 100;
    public const double DefaultUnboundDurationSeconds = 10.0;

    public enum UnboundFuryAilment
    {
        Chill = 0,
        Freeze = 1,
        Shock = 2,
        Ignite = 3,
        Scorch = 4,
        Brittle = 5,
        Sap = 6,
    }

    public sealed class BarkskinState
    {
        public bool Active;
        public ushort SkillId;
        public int Stacks;
        public int StacksBeforeHit;
        public int MaxStacks = DefaultMaxBarkskinStacks;
        public int PhysicalAttackTakenPerStack = -60;
        public int EvadeMorePerMissingStack = 4;
        public int ArmourPctPerStack;
        public double NextGainAt;

        public int PassivesCount = -1;
        public int AscendancyCount = -1;
        public int DescendancyCount = -1;
        public int NodeHash;
        public bool HardMode;
        public bool HasGrant;

        public bool PresentedActive;
        public int PresentedStacks = -1;

        public int MissingStacks => Active ? Math.Max(0, MaxStacks - Stacks) : 0;
    }

    public sealed class UnboundAvatarState
    {
        public int Charges;
        public int MaxCharges = DefaultMaxUnboundFury;
        public double DurationSeconds = DefaultUnboundDurationSeconds;
        public bool UnboundActive;
        public double UnboundUntil;
        public ushort SkillId;
        internal int CooldownKey;
        internal int CooldownVersion = -1;
        public readonly double[] AilmentReadyAt = new double[7];

        public int PassivesCount = -1;
        public int AscendancyCount = -1;
        public int NodeHash;
        public bool HardMode;
        public bool HasGrant;

        public int PresentedCharges = -1;
        public bool PresentedUnbound;
    }

    static readonly RuleTable<Player, BarkskinState> BarkskinStates = new();
    static readonly Store<Player, UnboundAvatarState> UnboundAvatarStates = new();
    static volatile bool AnyUnboundAvatarStates;

    // ---- Barkskin (Mother's Teachings / Wildwood Blessing + Lesson of the Seasons) ---------------------------------

    static bool HasBarkskinGrant(Player player, BarkskinState state)
    {
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        var descendancy = player.Character.DescendancyNodes;
        ushort forbidden = ForbiddenPassives.GrantedFor(player) ?? 0;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = unchecked(PassiveNodesHash(passives, ascendancy) * 31 + forbidden);
        foreach (ushort node in descendancy) hash = unchecked(hash * 31 + node);
        if (state.PassivesCount == passives.Count && state.AscendancyCount == ascendancy.Count
            && state.DescendancyCount == descendancy.Count && state.NodeHash == hash && state.HardMode == hardMode)
            return state.HasGrant;

        state.PassivesCount = passives.Count;
        state.AscendancyCount = ascendancy.Count;
        state.DescendancyCount = descendancy.Count;
        state.NodeHash = hash;
        state.HardMode = hardMode;
        ushort[] nodes = forbidden == 0
            ? [.. passives, .. ascendancy, .. descendancy]
            : [.. passives, .. ascendancy, .. descendancy, forbidden];
        var grant = (hardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes)
            .FirstOrDefault(g => g.EffectId == BarkskinEffect);
        state.HasGrant = grant.Node != 0 && LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId);
        if (state.HasGrant)
        {
            var own = SkillsFor(player).EffectStats(grant.Effect, grant.Level)
                .ToDictionary(s => s.Item1, s => s.Item2);
            state.MaxStacks = own.GetValueOrDefault(Stat.MaxBarkskinStacks) is > 0 and var m ? m : DefaultMaxBarkskinStacks;
            state.PhysicalAttackTakenPerStack = own.GetValueOrDefault(Stat.PhysicalAttackDamageTakenPlusPerBarkskinStack);
            state.EvadeMorePerMissingStack = own.GetValueOrDefault(Stat.ChanceToEvadeAttacksPlusPctFinalPerMissingBarkskinStack);
            state.ArmourPctPerStack = own.GetValueOrDefault(Stat.ArmourPlusPctPerBarkskinStack);
        }
        return state.HasGrant;
    }

    /// <summary>Inspects the player's current Barkskin state (active flag, current Bark stacks, max stacks).</summary>
    public static BarkskinState BarkskinStatus(Player player) => BarkskinStates.GetOrCreateValue(player);

    static bool? HandleCastBarkskin(Player player, string? effectId, ushort skillId, (int X, int Y) to, Func<bool> current)
    {
        if (effectId != BarkskinEffect) return null;
        double now = AreaTime(player);
        bool accepted = ToggleBarkskinLocked(player, skillId, now);
        if (accepted && !player.Closed && !player.LeavingArea)
            _ = SendCharacterStats(player, PlayerStatChange.Sources);
        return accepted;
    }

    /// <summary>Toggles Barkskin on or off (ZeroReservation instant skill from Mother's Teachings or Wildwood Blessing).</summary>
    public static bool ToggleBarkskinLocked(Player player, ushort skillId, double now)
    {
        if (player.PlayerLife == 0) return false;
        var state = BarkskinStates.GetOrCreateValue(player);
        if (!HasBarkskinGrant(player, state)) return false;

        if (state.Active)
        {
            DeactivateBarkskinLocked(player, state);
            return true;
        }

        state.Active = true;
        state.SkillId = skillId;
        state.Stacks = 0;
        state.StacksBeforeHit = 0;
        state.NextGainAt = now + BarkskinGainIntervalSeconds;
        PresentBarkskinBuffsLocked(player, state);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
        return true;
    }

    static void DeactivateBarkskinLocked(Player player, BarkskinState state)
    {
        state.Active = false;
        state.Stacks = 0;
        state.NextGainAt = 0;
        PresentBarkskinBuffsLocked(player, state);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
    }

    /// <summary>
    /// Incoming-hit hook (called in <c>Monsters.cs</c> after <c>RecordIncomingHitLocked</c>): removes 1 Bark stack
    /// when hit by an enemy attack, and removes <c>lose_X_bark_on_enemy_spell_hit</c> (1 with Lesson of the Seasons)
    /// when hit by an enemy spell.
    /// </summary>
    public static void BarkskinOnEnemyHitLocked(Player player, bool attackHit, bool spellHit, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (!BarkskinStates.TryGetValue(player, out var state) || !state.Active || state.Stacks <= 0)
            return;
        int lose = 0;
        if (attackHit) lose += 1;
        if (spellHit)
        {
            int spellLose = stats.GetValueOrDefault(Stat.LoseXBarkOnEnemySpellHit);
            if (spellLose > 0) lose += spellLose;
        }
        if (lose <= 0) return;

        int next = Math.Max(0, state.Stacks - lose);
        if (next == state.Stacks) return;
        state.StacksBeforeHit = next > 0 ? state.Stacks : 0;
        state.Stacks = next;
        if (attackHit) state.NextGainAt = now + BarkskinGainIntervalSeconds;
        PresentBarkskinBuffsLocked(player, state);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
    }

    static void PresentBarkskinBuffsLocked(Player player, BarkskinState state)
    {
        if (player.Area is null) return;
        bool show = state.Active && player.PlayerLife > 0;
        int stacks = show ? state.Stacks : 0;
        if (state.PresentedActive == show && state.PresentedStacks == stacks) return;
        state.PresentedActive = show;
        state.PresentedStacks = stacks;

        var buffs = player.Area.Buffs;
        if (!show)
        {
            buffs.Clear(player.Id, BarkskinBuffRow, player.Id);
            buffs.Clear(player.Id, BarkskinStacksBuffRow, player.Id);
            return;
        }
        buffs.Keep(player.Id, new(BarkskinBuffRow, player.Id, state.SkillId,
            Values:
            [
                unchecked((uint)state.ArmourPctPerStack),
                unchecked((uint)state.EvadeMorePerMissingStack),
                unchecked((uint)state.PhysicalAttackTakenPerStack),
            ]));
        if (stacks > 0)
            buffs.Set(player.Id, new(BarkskinStacksBuffRow, player.Id, state.SkillId,
                Stacks: (ushort)Math.Clamp(stacks, 0, ushort.MaxValue), List: [(uint)state.StacksBeforeHit]));
        else
            buffs.Clear(player.Id, BarkskinStacksBuffRow, player.Id);
    }

    /// <summary>
    /// Hot-path-cheap <see cref="GameEvents.PlayerStatSources"/> contributor for Barkskin + Lesson of the Seasons
    /// (zero allocations when Barkskin is inactive).
    /// </summary>
    static Dictionary<uint, int> WithBarkskinStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.PlayerLife <= 0 || !BarkskinStates.TryGetValue(player, out var state) || !state.Active)
            return stats;

        int stacks = Math.Clamp(state.Stacks, 0, state.MaxStacks);
        int missing = Math.Max(0, state.MaxStacks - stacks);
        stats[Stat.CurrentBarkskinStacks] = stacks;
        stats[Stat.MaxBarkskinStacks] = state.MaxStacks;

        void Add(uint stat, long delta)
        {
            if (delta != 0)
                stats[stat] = ActorScale.Saturate((long)stats.GetValueOrDefault(stat) + delta);
        }

        // Mother's Teachings / Barkskin L20: -60 flat physical attack damage taken per Bark; +4% more evade per missing Bark.
        Add(Stat.PhysicalAttackDamageTakenPlus, (long)stacks * state.PhysicalAttackTakenPerStack);
        Add(Stat.ChanceToEvadeAttacksPlusPctFinal, (long)missing * state.EvadeMorePerMissingStack);
        if (state.ArmourPctPerStack != 0)
            Add(Stat.PhysicalDamageReductionRatingPlusPct, (long)stacks * state.ArmourPctPerStack);

        // Lesson of the Seasons (Node 11597): +3% prevented suppressed spell damage per Bark below max
        // (and -25 spell damage taken per Bark applied per damage type via SpellDamageTakenPlusPerBarkskinStack * CurrentBarkskinStacks).
        int suppressPerMissing = stats.GetValueOrDefault(Stat.SpellDamagePctSuppressedPerBarkBelowMax);
        if (suppressPerMissing != 0 && missing > 0)
            Add(Stat.BaseSpellDamagePctSuppressed, (long)missing * suppressPerMissing);

        // Wildwood Lesson of the Seasons (Node 34814): reduced damaging ailment duration per Bark, avoid non-damaging ailments per missing Bark.
        int selfAilmentDur = stats.GetValueOrDefault(Stat.SelfDamagingAilmentDurationPlusPctPerBarkskinStack);
        if (selfAilmentDur != 0 && stacks > 0)
            Add(Stat.SelfDamagingAilmentDurationPlusPct, (long)stacks * selfAilmentDur);
        int avoidNonDamaging = stats.GetValueOrDefault(Stat.AvoidNonDamagingAilmentsPctPerMissingBarkskinStack);
        if (avoidNonDamaging != 0 && missing > 0)
        {
            long bonus = (long)missing * avoidNonDamaging;
            Add(Stat.BaseAvoidChillPct, bonus);
            Add(Stat.BaseAvoidFreezePct, bonus);
            Add(Stat.BaseAvoidShockPct, bonus);
        }

        return stats;
    }

    static bool TickBarkskinLocked(Player player, double now)
    {
        if (!BarkskinStates.TryGetValue(player, out var state)) return false;
        if (!state.Active) return false;

        if (player.PlayerLife == 0 || !HasBarkskinGrant(player, state))
        {
            DeactivateBarkskinLocked(player, state);
            return true;
        }

        bool changed = false;
        if (state.Stacks < state.MaxStacks && now >= state.NextGainAt)
        {
            if (player.RecentEvents.LastWindow(EnemyAttackHit) is { } attack)
            {
                state.NextGainAt = Math.Max(state.NextGainAt, attack.Until);
                if (now < state.NextGainAt) return false;
            }
            int gained = 1 + (int)Math.Floor((now - state.NextGainAt) / BarkskinGainIntervalSeconds);
            state.Stacks = Math.Min(state.MaxStacks, state.Stacks + gained);
            state.NextGainAt = state.Stacks < state.MaxStacks
                ? state.NextGainAt + gained * BarkskinGainIntervalSeconds
                : now + BarkskinGainIntervalSeconds;
            PresentBarkskinBuffsLocked(player, state);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            RecomputePoolsAndSpeed(player);
            changed = true;
        }
        return changed;
    }

    // ---- Unbound Avatar / AilmentBearer (Avatar of the Wilds) --------------------------------------------------------

    static bool HasAilmentBearerGrant(Player player, UnboundAvatarState state)
    {
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        ushort forbidden = ForbiddenPassives.GrantedFor(player) ?? 0;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = unchecked(PassiveNodesHash(passives, ascendancy) * 31 + forbidden);
        if (state.PassivesCount == passives.Count && state.AscendancyCount == ascendancy.Count
            && state.NodeHash == hash && state.HardMode == hardMode)
            return state.HasGrant;

        state.PassivesCount = passives.Count;
        state.AscendancyCount = ascendancy.Count;
        state.NodeHash = hash;
        state.HardMode = hardMode;
        ushort[] nodes = forbidden == 0 ? [.. passives, .. ascendancy] : [.. passives, .. ascendancy, forbidden];
        var grant = (hardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes)
            .FirstOrDefault(g => g.EffectId == AilmentBearerEffect);
        state.HasGrant = grant.Node != 0 && LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId);
        if (state.HasGrant)
        {
            var own = SkillsFor(player).EffectStats(grant.Effect, grant.Level)
                .ToDictionary(s => s.Item1, s => s.Item2);
            state.MaxCharges = own.GetValueOrDefault(Stat.DisplayMaxAilmentBearerCharges) is > 0 and var max
                ? max : DefaultMaxUnboundFury;
            state.DurationSeconds = own.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var durMs
                ? durMs / 1000.0 : DefaultUnboundDurationSeconds;
        }
        return state.HasGrant;
    }

    /// <summary>Inspects the player's current Unbound Avatar state (Unbound Fury charges and Unbound buff status).</summary>
    static UnboundAvatarState UnboundAvatarStateOf(Player player)
    {
        AnyUnboundAvatarStates = true;
        return UnboundAvatarStates.GetOrCreateValue(player);
    }

    public static UnboundAvatarState UnboundAvatarStatus(Player player) => UnboundAvatarStateOf(player);

    internal static bool HasAilmentBearerGrant(Player player)
    {
        var catalog = LeagueFor(player).HardMode ? RuthlessGrantedSkills : GrantedSkills;
        bool possible = false;
        var passives = player.Character.Passives;
        for (int i = 0; i < passives.Count && !possible; i++)
            possible = catalog.GrantsNode(passives[i], AilmentBearerEffect);
        if (!possible)
        {
            var ascendancy = player.Character.MainAscendancy.Allocated;
            for (int i = 0; i < ascendancy.Count && !possible; i++)
                possible = catalog.GrantsNode(ascendancy[i], AilmentBearerEffect);
        }
        if (!possible && ForbiddenPassives.GrantedFor(player) is ushort forbidden)
            possible = catalog.GrantsNode(forbidden, AilmentBearerEffect);
        return possible && HasAilmentBearerGrant(player, UnboundAvatarStatus(player));
    }

    /// <summary>
    /// Pre-payment / pre-cooldown gate (for <c>Combat.cs</c> / <c>Cooldowns.cs</c>): refuses casting
    /// <c>AilmentBearer</c> unless the player has reached maximum Unbound Fury (100) and is not already Unbound.
    /// </summary>
    public static string? AilmentBearerRefused(Player player, int effect)
    {
        if (SkillsFor(player).EffectId(effect) != AilmentBearerEffect) return null;
        var state = UnboundAvatarStateOf(player);
        if (!HasAilmentBearerGrant(player, state)) return "Unbound Avatar is not granted";
        if (state.UnboundActive && AreaTime(player) < state.UnboundUntil) return "already Unbound";
        if (state.Charges < state.MaxCharges) return $"requires {state.MaxCharges} Unbound Fury (have {state.Charges})";
        return null;
    }

    /// <summary>
    /// Grants 1 Unbound Fury for inflicting <paramref name="ailment"/> with a Hit on an enemy, subject to the
    /// 0.2 s per-ailment-type cooldown and 100 charge cap. Cannot gain Unbound Fury while Unbound.
    /// Returns true if a charge was gained.
    /// </summary>
    public static bool RecordUnboundFuryLocked(Player player, UnboundFuryAilment ailment, double now)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        if (!HasAilmentBearerGrant(player)) return false;
        var state = UnboundAvatarStatus(player);
        if (state.UnboundActive && now < state.UnboundUntil) return false;
        if (state.Charges >= state.MaxCharges) return false;

        int slot = (int)ailment;
        if (slot < 0 || slot >= state.AilmentReadyAt.Length) return false;
        if (now < state.AilmentReadyAt[slot] - 1e-9) return false;

        state.AilmentReadyAt[slot] = now + UnboundFuryAilmentCooldownSeconds;
        state.Charges = Math.Min(state.MaxCharges, state.Charges + 1);
        PresentUnboundBuffsLocked(player, state, now);
        return true;
    }

    /// <summary>
    /// Combat hook (called in <c>MonsterAilments.cs</c> <c>AilmentsOnHitLocked</c> on <c>playerHit</c>):
    /// records Unbound Fury gains for each elemental ailment (Chill, Freeze, Shock, Scorch, Brittle, Sap) inflicted.
    /// </summary>
    public static void RecordUnboundFuryAilmentsLocked(Player player,
        IReadOnlyList<MonsterElementalAilments.Effect> elemental,
        IReadOnlyList<(AlternateAilment A, RuleAilments.Instance Instance)> alternate,
        double now)
    {
        if (elemental.Count == 0 && alternate.Count == 0) return;
        for (int i = 0; i < elemental.Count; i++)
        {
            var kind = elemental[i].Kind switch
            {
                MonsterElementalAilments.Kind.Chill => UnboundFuryAilment.Chill,
                MonsterElementalAilments.Kind.Freeze => UnboundFuryAilment.Freeze,
                MonsterElementalAilments.Kind.Shock => UnboundFuryAilment.Shock,
                _ => (UnboundFuryAilment)(-1),
            };
            if ((int)kind >= 0) RecordUnboundFuryLocked(player, kind, now);
        }
        for (int i = 0; i < alternate.Count; i++)
        {
            var kind = alternate[i].A.Kind switch
            {
                AlternateKind.Scorch => UnboundFuryAilment.Scorch,
                AlternateKind.Brittle => UnboundFuryAilment.Brittle,
                AlternateKind.Sap => UnboundFuryAilment.Sap,
                _ => (UnboundFuryAilment)(-1),
            };
            if ((int)kind >= 0) RecordUnboundFuryLocked(player, kind, now);
        }
    }

    /// <summary>Combat hook (called on player hit ignite): records 1 Unbound Fury for Ignite (0.2 s Ignite CD).</summary>
    public static bool RecordUnboundFuryIgniteLocked(Player player, double now) =>
        RecordUnboundFuryLocked(player, UnboundFuryAilment.Ignite, now);

    static bool? HandleCastAilmentBearer(Player player, string? effectId, ushort skillId)
    {
        if (effectId != AilmentBearerEffect) return null;
        bool activated;
        using (ProjectileMutation(player, advance: false))
            activated = ActivateUnboundAvatarLocked(player, skillId, AreaTime(player));
        if (activated && !player.Closed && !player.LeavingArea)
            _ = SendCharacterStats(player, PlayerStatChange.Sources);
        return activated;
    }

    /// <summary>
    /// Consumes 100 Unbound Fury to activate the fixed 10 s Unbound buff (<c>ailment_bearer_buff</c>, row 2463).
    /// Returns false if charges &lt; 100 or already Unbound.
    /// </summary>
    public static bool ActivateUnboundAvatarLocked(Player player, ushort skillId, double now)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        var state = UnboundAvatarStateOf(player);
        if (!HasAilmentBearerGrant(player, state)) return false;
        if (state.UnboundActive && now < state.UnboundUntil) return false;
        if (state.Charges < state.MaxCharges) return false;

        state.Charges = 0;
        state.SkillId = skillId;
        state.UnboundActive = true;
        state.UnboundUntil = now + state.DurationSeconds / RecipientEffectTime.Rate(1, PlayerStatValues(player).GetValueOrDefault);
        HoldSkillCooldownLocked(player, skillId, SkillsFor(player).EffectRow(AilmentBearerEffect), now,
            out state.CooldownKey, out state.CooldownVersion);
        PresentUnboundBuffsLocked(player, state, now);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
        return true;
    }

    static void EndUnboundAvatarLocked(Player player, UnboundAvatarState state, double now)
    {
        state.UnboundActive = false;
        state.UnboundUntil = 0;
        ResumeSkillCooldownLocked(player, state.CooldownKey, state.CooldownVersion, now);
        state.CooldownVersion = -1;
        PresentUnboundBuffsLocked(player, state, now);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
    }

    static void PresentUnboundBuffsLocked(Player player, UnboundAvatarState state, double now)
    {
        if (player.Area is null) return;
        bool unbound = state.UnboundActive && now < state.UnboundUntil;
        int charges = !unbound && state.HasGrant ? state.Charges : 0;
        if (state.PresentedUnbound == unbound && state.PresentedCharges == charges) return;
        state.PresentedUnbound = unbound;
        state.PresentedCharges = charges;

        var buffs = player.Area.Buffs;
        if (unbound)
        {
            buffs.Clear(player.Id, UnboundFuryBuffRow, player.Id);
            buffs.Set(player.Id, new(UnboundBuffRow, player.Id, state.SkillId,
                U68: Buff.Seconds(Math.Max(0, state.UnboundUntil - now))));
        }
        else
        {
            buffs.Clear(player.Id, UnboundBuffRow, player.Id);
            if (charges > 0)
                buffs.Set(player.Id, new(UnboundFuryBuffRow, player.Id,
                    Stacks: (ushort)Math.Clamp(charges, 0, ushort.MaxValue)));
            else
                buffs.Clear(player.Id, UnboundFuryBuffRow, player.Id);
        }
    }

    /// <summary>
    /// Hot-path-cheap <see cref="GameEvents.PlayerStatSources"/> contributor while Unbound is active (zero allocations
    /// when inactive): sets <c>ailment_bearer_active = 1</c> and activates Avatar of the Wilds' guaranteed Freeze,
    /// Shock, and Ignite + any Unbound duration/scorch bonuses.
    /// </summary>
    static Dictionary<uint, int> WithUnboundAvatarStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.PlayerLife <= 0 || !UnboundAvatarStates.TryGetValue(player, out var state) || !state.UnboundActive)
            return stats;
        if (AreaTime(player) >= state.UnboundUntil) return stats;

        stats[Stat.AilmentBearerActive] = 1;
        if (stats.GetValueOrDefault(Stat.AilmentBearerAlwaysFreezeShockIgnite) != 0)
        {
            stats[Stat.AlwaysFreeze] = 1;
            stats[Stat.AlwaysShock] = 1;
            stats[Stat.AlwaysIgnite] = 1;
            stats[Stat.ChanceToFreezePct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.ChanceToFreezePct) + 100);
            stats[Stat.ChanceToShockPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.ChanceToShockPct) + 100);
            stats[Stat.BaseChanceToIgnitePct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BaseChanceToIgnitePct) + 100);
        }
        if (stats.GetValueOrDefault(Stat.AilmentBearerAllDamageCanInflictElementalAilments) != 0)
        {
            stats[Stat.AllDamageCanIgniteFreezeShock] = 1;
            stats[Stat.AllDamageCanIgnite] = 1;
            stats[Stat.AllDamageCanFreeze] = 1;
            stats[Stat.AllDamageCanShock] = 1;
            stats[Stat.AllDamageCanChill] = 1;
            stats[Stat.AllDamageCanScorch] = 1;
            stats[Stat.AllDamageCanInflictBrittle] = 1;
            stats[Stat.AllDamageCanSap] = 1;
        }
        int dur = stats.GetValueOrDefault(Stat.AilmentBearerIgniteFreezeShockDurationPlusPct);
        if (dur != 0)
        {
            stats[Stat.VirtualIgniteDurationPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.VirtualIgniteDurationPlusPct) + dur);
            stats[Stat.VirtualFreezeDurationPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.VirtualFreezeDurationPlusPct) + dur);
            stats[Stat.VirtualShockDurationPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.VirtualShockDurationPlusPct) + dur);
        }
        int scorch = stats.GetValueOrDefault(Stat.AilmentBearerScorchEffectPlusPct);
        if (scorch != 0)
            stats[Stat.VirtualScorchEffectPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.VirtualScorchEffectPlusPct) + scorch);
        return stats;
    }

    /// <summary>
    /// <see cref="GameEvents.OutgoingDamage"/> contributor while Unbound is active: scales elemental hit damage
    /// (Fire, Cold, Lightning) by <c>ailment_bearer_elemental_damage_+%_final</c> (100% more = 2.0x in 3.29).
    /// </summary>
    public static DamagePacket UnboundAvatarOutgoingDamage(Player player, IReadOnlyDictionary<uint, int> playerStats,
        SpawnedMonster _, DamagePacket rolled)
    {
        double factor = UnboundAvatarElementalMore(player, playerStats);
        return factor == 1 ? rolled : rolled.ScaleElementalOrigin(factor);
    }

    static double UnboundAvatarElementalMore(Player player, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (!AnyUnboundAvatarStates || !UnboundAvatarStates.TryGetValue(player, out var state) || !state.UnboundActive
            || AreaTime(player) >= state.UnboundUntil) return 1;
        return Math.Max(0, 1 + playerStats.GetValueOrDefault(Stat.AilmentBearerElementalDamagePlusPctFinal) / 100d);
    }

    static bool TickUnboundAvatarLocked(Player player, double now)
    {
        if (!UnboundAvatarStates.TryGetValue(player, out var state)) return false;
        bool hasGrant = HasAilmentBearerGrant(player, state);
        if (!hasGrant)
        {
            bool wasActive = state.UnboundActive || state.Charges > 0;
            state.Charges = 0;
            if (state.UnboundActive) EndUnboundAvatarLocked(player, state, now);
            else PresentUnboundBuffsLocked(player, state, now);
            return wasActive;
        }
        if (state.UnboundActive && now >= state.UnboundUntil)
        {
            EndUnboundAvatarLocked(player, state, state.UnboundUntil);
            return true;
        }
        PresentUnboundBuffsLocked(player, state, now);
        return false;
    }

    static void ClearWardenAscendancySkills(Player player)
    {
        if (BarkskinStates.TryGetValue(player, out var bark))
        {
            if (player.Area is not null)
            {
                player.Area.Buffs.Clear(player.Id, BarkskinBuffRow, player.Id);
                player.Area.Buffs.Clear(player.Id, BarkskinStacksBuffRow, player.Id);
            }
            BarkskinStates.Remove(player);
        }
        if (UnboundAvatarStates.TryGetValue(player, out var unbound))
        {
            using var mutation = ProjectileMutation(player, advance: false);
            ResumeSkillCooldownLocked(player, unbound.CooldownKey, unbound.CooldownVersion, AreaTime(player));
            if (player.Area is not null)
            {
                player.Area.Buffs.Clear(player.Id, UnboundBuffRow, player.Id);
                player.Area.Buffs.Clear(player.Id, UnboundFuryBuffRow, player.Id);
            }
            UnboundAvatarStates.Remove(player);
        }
    }
}
