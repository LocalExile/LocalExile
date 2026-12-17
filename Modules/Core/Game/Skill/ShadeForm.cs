using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string ShadeFormEffect = "ShadeForm";
    // The Blind Prophet's Formless: a passive-granted skill (ShadeFormWhenHit, GrantedEffectsPerLevel 53391).
    public const string ShadeFormWhenHitEffect = "ShadeFormWhenHit";
    // BuffDefinitions row 1018 (shade_form, Name="Shade Form", Stats=['physical_immunity', 'stealth_+%']).
    public const ushort ShadeFormBuffRow = 1018;

    sealed class ShadeFormState
    {
        public object? Rules;
        public int Epoch;
        public uint Host;
        public ushort SkillId;
        public int CooldownKey;
        public int CooldownVersion = -1;
        public double Until;
        public int Stealth;
        public ulong Generation;
        public ProjectileSession? Session;
    }

    static readonly RuleTable<Player, ShadeFormState> ShadeFormStates = new();
    sealed class ShadeFormWhenHitGrant { public bool Available; }
    static readonly RuleTable<StatSourcesResult, ShadeFormWhenHitGrant> PassiveShadeFormWhenHitGrants = new();

    static bool HasPassiveShadeFormWhenHitGrant(Player player)
    {
        var sources = player.StatSourcesCache;
        if (sources is not null && PassiveShadeFormWhenHitGrants.TryGetValue(sources, out var found)) return found.Available;
        bool available = false;
        foreach (var s in PlayerSkillSourcesLocked(player))
            if (s.Active && s.PassiveGrant?.EffectId == ShadeFormWhenHitEffect) { available = true; break; }
        if (sources is not null) PassiveShadeFormWhenHitGrants.AddOrUpdate(sources, new() { Available = available });
        return available;
    }

    static bool ShadeFormCurrent(Player player, ShadeFormState state) =>
        ReferenceEquals(state.Rules, CombatLifetime) && state.Epoch == player.ProjectileEpoch
        && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
        && player.PlayerLife > 0;

    /// <summary>True while Shade Form is active on <paramref name="player"/> (granting Physical Immunity).</summary>
    public static bool ShadeFormActive(Player player) => ShadeFormActiveAt(player, AreaTime(player));

    internal static bool ShadeFormActiveAt(Player player, double now)
    {
        if (!ShadeFormStates.TryGetValue(player, out var state) || state.Until <= 0) return false;
        if (!ShadeFormCurrent(player, state) || now >= state.Until)
        {
            EndShadeFormLocked(player, state, Math.Min(now, state.Until > 0 ? state.Until : now));
            return false;
        }
        return true;
    }

    /// <summary>Shade Form's own stealth_+% while it is up.</summary>
    static Dictionary<uint, int> WithShadeFormStats(Player player, Dictionary<uint, int> stats)
    {
        // Read only: a stat build must not end the buff.
        if (!ShadeFormStates.TryGetValue(player, out var state) || state.Stealth == 0
            || AreaTime(player) >= state.Until || !ShadeFormCurrent(player, state))
            return stats;
        StatsChangeAt(state.Until, () => AreaTime(player));
        var result = new Dictionary<uint, int>(stats);
        result[Stat.StealthPlusPct] = result.GetValueOrDefault(Stat.StealthPlusPct) + state.Stealth;
        return result;
    }

    static void ClearShadeForm(Player player)
    {
        if (!ShadeFormStates.TryGetValue(player, out var state)) return;
        double now = AreaTime(player);
        EndShadeFormLocked(player, state, now);
        ShadeFormStates.Remove(player);
    }

    static void EndShadeFormLocked(Player player, ShadeFormState state, double now)
    {
        if (state.Until <= 0) return;
        state.Until = 0;
        InvalidatePlayerStatSources(player);
        int key = state.CooldownKey;
        int version = state.CooldownVersion;
        state.CooldownVersion = -1;
        if (player.SingleUseCooldowns.GetValueOrDefault(key) is { } cd && cd.UseVersion == version)
            cd.Resume(now, cd.TotalBaseMilliseconds);
        if (CurrentGameWork && !player.Closed && !player.LeavingArea)
            player.Area.Buffs.Clear(player.Id, ShadeFormBuffRow, player.Id);
        if (state.Session is { Active: true } session)
        {
            session.Enqueue(() => SendNativeCooldownRefresh(player));
            session.Enqueue(() => SendCharacterStats(player, PlayerStatChange.Sources));
        }
    }

    static void TryTriggerShadeFormOnChestSkillUse(Player player, ushort sourceSkill, double now)
    {
        int effect = SkillsFor(player).EffectRow(ShadeFormEffect);
        if (effect < 0 || !CurrentGameWork || player.Closed || player.LeavingArea
            || player.PendingTransfer is not null || player.Paused || player.PlayerLife == 0 || InTown(player))
            return;

        var usedGem = BaseSupportedSkill(player, sourceSkill);
        if (usedGem.SourceGem is null || usedGem.Host == 0 || !usedGem.RequirementsMet) return;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active && s.Id != sourceSkill
            && s.WornGrant is { EffectId: ShadeFormEffect } grant
            && grant.Host == usedGem.Host && !IsInactive(player, grant.Host));
        if (source is null) return;

        if (ShadeFormActiveAt(player, now)) return;

        var gem = SupportedSkill(player, source.Id);
        ActivateShadeFormLocked(player, session, source.Id, gem, usedGem.Host,
            gem.Stats.GetValueOrDefault(Stat.TriggerOnSkillUseFromChestPct), now, "chest skill use");
    }

    /// <summary>Formless: the passive-granted Shade Form triggers when an enemy hit lands on the player.</summary>
    static void TryTriggerShadeFormWhenHitLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)
            || !HasPassiveShadeFormWhenHitGrant(player)) return;

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active || ShadeFormActiveAt(player, now)) return;

        ushort skillId = 0;
        uint host = 0;
        bool matched = false;
        foreach (var s in PlayerSkillSourcesLocked(player))
            if (s.Active && s.PassiveGrant is { EffectId: ShadeFormWhenHitEffect } found)
            {
                skillId = s.Id;
                host = found.Host;
                matched = true;
                break;
            }
        if (!matched) return;

        var gem = SupportedSkill(player, skillId);
        ActivateShadeFormLocked(player, session, skillId, gem, host,
            gem.Stats.GetValueOrDefault(Stat.CastWhenHitPct), now, "being hit");
    }

    static void ActivateShadeFormLocked(Player player, ProjectileSession session, ushort skill, SupportedGem gem,
        uint host, int chance, double now, string trigger)
    {
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, skill, triggered: true) is not null)
            return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        var playerStats = CharacterPlayerStats(player);
        double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, gem.Stats.GetValueOrDefault);
        if (duration <= 0) return;
        duration /= RecipientEffectTime.Rate(1, playerStats.GetValueOrDefault);

        var cooldown = CooldownForSkill(player, skill);
        int cdKey = CooldownKey(player, gem.Effect, gem.Level);
        int cdVersion = -1;
        if (cooldown is { } cd)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cd, instant: true, () => { }, out var ticket,
                    null, true, null, skill, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true) return;
            ticket.CommitNativeUse(player, skill, synchronizeProgress: true);
            if (player.SingleUseCooldowns.GetValueOrDefault(cdKey) is { } cdState)
            {
                cdState.Hold(cd.BaseMilliseconds);
                cdVersion = cdState.UseVersion;
            }
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Shade Form cost"));
        }
        else if (!PayMana(player, skill, out uint mana, out uint life, 100, triggered: true))
        {
            return;
        }
        else if (mana > 0 || life > 0)
        {
            session.Enqueue(() => SendSkillCost(player, life, "Shade Form cost"));
        }

        var state = ShadeFormStates.GetOrCreateValue(player);
        state.Rules = CombatLifetime;
        state.Epoch = player.ProjectileEpoch;
        state.Host = host;
        state.Stealth = gem.Stats.GetValueOrDefault(Stat.StealthPlusPct);
        state.SkillId = skill;
        state.CooldownKey = cdKey;
        state.CooldownVersion = cdVersion;
        state.Until = now + duration;
        state.Session = session;
        ulong gen = ++state.Generation;
        InvalidatePlayerStatSources(player);

        player.Area.Buffs.Set(player.Id, new(ShadeFormBuffRow, player.Id, skill,
            U68: Buff.Seconds(duration)));

        var at = player.Walk.Position(now);
        var action = InstanceProtocol.InstantAction(player.Id, skill, at.X, at.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce Shade Form triggered on {trigger}"));
        session.Enqueue(() => SendNativeCooldownRefresh(player));
        session.Enqueue(() => SendCharacterStats(player, PlayerStatChange.Sources));

        AfterSeconds(player, duration, () =>
        {
            if (state.Generation != gen) return;
            using (ProjectileMutation(player, advance: false))
                if (state.Generation == gen) EndShadeFormLocked(player, state, AreaTime(player));
        });
    }
}
