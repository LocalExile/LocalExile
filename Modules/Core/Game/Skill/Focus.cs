using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FocusEffect = "Focus";
    sealed record FocusState(GameArea Area, ushort Row, double Until, SingleUseCooldownState? Cooldown);
    static readonly RuleTable<Player, FocusState> FocusBuffs = new();
    static readonly IReadOnlyDictionary<uint, int> FocusStats = new Dictionary<uint, int> { [Stat.HasFocus] = 1 };

    static GemSupports.Applied? FocusTriggerSupport(SupportedGem gem) =>
        gem.Stats.GetValueOrDefault(Stat.SkillTriggeredWhenYouFocusChancePct) <= 0 ? null
            : gem.Supports.FirstOrDefault(s => s.Effect.Id == "SupportTriggerSpellFromHelmet");

    static bool StartFocus(Player player, ushort skill, (int X, int Y) aim)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (player.Closed || player.LeavingArea || player.Paused || player.PendingTransfer is not null
            || player.PlayerLife == 0 || InTown(player) || FocusBuffs.TryGetValue(player, out _)
            || CurrentPlayerSkillSourceLocked(player, skill) is not { Active: true, WornGrant: { EffectId: FocusEffect } grant })
            return false;
        var gem = SupportedSkill(player, skill);
        double duration = gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        ushort buffRow = BuffRows.Find("focus");
        if (!gem.RequirementsMet || duration <= 0 || buffRow == 0) return false;
        double now = AreaTime(player);
        var cooldown = SingleUseState(player, grant.Effect, skill);
        if (cooldown is { FullyRecovered: false }) cooldown.Hold(cooldown.TotalBaseMilliseconds);
        var focus = new FocusState(player.Area, buffRow, now + duration, cooldown);
        FocusBuffs.AddOrUpdate(player, focus);
        focus.Area.Buffs.Set(player.Id, BuffRows.Spec(buffRow, player.Id, FocusStats, duration) with { SourceSkill = skill });
        focus.Area.SetStatBuff(new(player.Id), focus, FocusStats);
        var session = ProjectilesFor(player);
        TriggerFocusHelmetSpells(player, session, aim, now);
        return true;
    }

    static void EndFocusLocked(Player player, FocusState focus, double now)
    {
        FocusBuffs.Remove(player);
        focus.Area.Buffs.Clear(player.Id, focus.Row, player.Id);
        focus.Area.RemoveStatBuff(new(player.Id), focus);
        if (focus.Cooldown is { Held: true } cooldown) cooldown.Resume(now, cooldown.TotalBaseMilliseconds);
    }

    static void TriggerFocusHelmetSpells(Player player, ProjectileSession session, (int X, int Y) aim, double now)
    {
        var helmet = ItemsOf(player).Items(PlayerInventories.Helmet).FirstOrDefault();
        if (!session.Active || helmet is null || IsInactive(player, helmet.Id)) return;
        var origin = player.Walk.Position(now);
        if (aim == origin && PlacedSpellTarget(player, origin, 60, now).Value is { } enemy)
            aim = enemy.Walk.Position(now);
        var epoch = player.ProjectileEpoch;
        foreach (var source in PlayerSkillSourcesLocked(player)
            .Where(s => s.Active && s.Identity.Host == helmet.Id && s.SourceGem is not null)
            .OrderBy(s => s.Identity.Socket))
        {
            var gem = SupportedSkill(player, source.Id);
            if (FocusTriggerSupport(gem) is null || !TriggeredSpellExecutable(player, source.Id, gem)
                || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null
                || CooldownForSkill(player, source.Id) is not { } cooldown) continue;

            bool Current() => CurrentGameWork && player.ProjectileActive(epoch) && session.Active
                && !player.Paused && !player.LeavingArea && player.PendingTransfer is null && player.PlayerLife > 0
                && SameTriggerSource(gem, SupportedSkill(player, source.Id));
            var release = PrepareTriggeredPayload(player, session, source.Id, aim, Current);
            if (release is null || !TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { },
                    out var ticket, null, true, null, source.Id, Current, reserveAttack: false,
                    triggered: true, advanceProjectiles: false) || ticket?.TryExecute(player, gem.Effect) != true) continue;
            ticket.CommitNativeUse(player, source.Id);
            if (!TriggerGuardSpell(player, gem))
            {
                var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
                    sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                    flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
                session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Focus triggers socketed spell"));
            }
            release();
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Focus socketed spell cost"));
        }
        session.Enqueue(() => SendNativeCooldownRefresh(player));
    }
}
