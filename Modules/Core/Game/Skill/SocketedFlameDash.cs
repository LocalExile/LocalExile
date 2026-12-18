using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal static bool SocketedFlameDashTriggerEquipped(Player player, SupportedGem source)
    {
        uint host = source.WornGrant?.Host ?? source.Host;
        foreach (var row in PlayerSkillSourcesLocked(player))
            if (row.Active && row.WornGrant is { } worn && worn.Host == host && IsSocketedFlameDashGrant(worn))
                return true;
        return false;
    }

    static bool IsSocketedFlameDashGrant(WornGrantedSkills.Grant grant) =>
        grant.EffectId is "FlameDash" or "FlameDashHardMode" && grant.ModId is "TriggerFlameDashOnSocketedSkillUseImplicitE1"
            or "TriggerFlameDashOnSocketedSkillUseImplicitE2" or "TriggerFlameDashOnSocketedSkillUseImplicitE3_";

    static bool IsSocketedFlameDashPayload(SupportedGem gem) =>
        gem.WornGrant is { } grant && IsSocketedFlameDashGrant(grant)
        && gem.Stats.GetValueOrDefault(Stat.SkillHasTriggerFromUniqueItem) != 0;

    static bool TryResolveFlameDashDestination(Player player, ushort skillId, (int X, int Y) from,
        (int X, int Y) aim, out (int X, int Y) to)
    {
        to = FlameDashLanding(player, from, aim, skillId, minRange: 25);
        return to != from;
    }

    static ushort TriggeredActionSequence(Player player) =>
        player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff;

    // Shared triggered/socketed Flame Dash delivery: face the segment, register its server fire ground and queue the
    // native S->C 0x02c8 segment record (after the teleport/action records, before the hit records).
    static void RegisterFlameDashGround(Player player, ushort skillId, SupportedGem gem,
        (int X, int Y) from, (int X, int Y) to, double now)
    {
        player.Walk.Face(from, to);
        PlaceFlameDashGround(player, from, to, skillId, gem.Effect, now);
    }

    static void EmitFlameDashGroundSegment(Player player, ProjectileSession session, ushort skillId,
        SupportedGem gem, (int X, int Y) from, (int X, int Y) to, ushort sequence, string log) =>
        session.World(player.Id, FlameDashGroundSegment(player, skillId, gem.Effect, sequence, from, to), log);

    static void RecordFlameDashTravelUse(Player player, SupportedGem gem, ushort skillId,
        (int X, int Y) landing, double acceptedAt)
    {
        RecordAcceptedGemUseAt(player, gem.Effect, landing, acceptedAt, manualSkill: skillId, triggered: true);
        if (SkillsFor(player).IsTravel(gem.Effect))
        {
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel);
            LoyaltyTravelSkillTriggered(player);
        }
    }

    static (int X, int Y)? TryTriggerSocketedFlameDash(Player player, ushort sourceSkill, int sourceEffect, (int X, int Y) aim)
    {
        var gem = BaseSupportedSkill(player, sourceSkill);
        if (gem.SourceGem is null || gem.Effect != sourceEffect || !gem.RequirementsMet
            || gem.Stats.GetValueOrDefault(Stat.TriggerSkillGrantedByItemOnSkillUse) == 0) return null;

        using var mutation = ProjectileMutation(player, advance: false);
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player)) return null;
        var session = ProjectilesFor(player);
        if (!session.Active) return null;
        var grant = PlayerSkillSourcesLocked(player).FirstOrDefault(row => row.Active && row.WornGrant is { } worn
            && worn.Host == gem.Host && IsSocketedFlameDashGrant(worn));
        if (grant is null) return null;
        var dash = SupportedSkill(player, grant.Id);
        if (!IsSocketedFlameDashPayload(dash)
            || !TriggerPayloadExecutable(player, grant.Id, dash, TriggerSourceFamily.ItemGrant)
            || GemSkillInstanceDisabled(player, dash.Effect, grant.Id, triggered: true) is not null
            || IsTotemSkill(player, grant.Id) || CooldownForSkill(player, grant.Id) is not { } cooldown) return null;

        double now = ProjectileWorldTime(player);
        var from = player.Walk.Position(now);
        if (PlacedKind(gem) == (false, false) && !IsTotemSkill(player, sourceSkill))
            aim = SpellCentre(player, sourceEffect, from, aim);
        if (aim == from)
        {
            // The native trigger uses the source skill's actual target. A self-targeted skill supplies no direction.
            double angle = AreaRng(player).NextDouble() * Math.Tau;
            aim = (from.X + (int)Math.Round(60 * Math.Cos(angle)), from.Y + (int)Math.Round(60 * Math.Sin(angle)));
        }
        if (!TryResolveFlameDashDestination(player, grant.Id, from, aim, out var to)) return null;

        int epoch = player.ProjectileEpoch;
        bool Current() => CurrentGameWork && player.ProjectileActive(epoch) && session.Active
            && !player.Paused && !player.LeavingArea && player.PendingTransfer is null && player.PlayerLife > 0
            && SameTriggerSource(dash, SupportedSkill(player, grant.Id));
        if (!TryBeginCooldownUseCore(player, dash.Effect, cooldown, instant: true, () => { }, out var ticket,
                null, true, null, grant.Id, Current, reserveAttack: false, triggered: true, advanceProjectiles: false,
                cooldownAt: now) || ticket?.TryExecute(player, dash.Effect) != true) return null;

        ticket.CommitNativeUse(player, grant.Id, synchronizeProgress: true);
        player.Walk.TeleportForSkill(to.X, to.Y, now);
        RecordFlameDashTravelUse(player, dash, grant.Id, to, AreaTime(player));
        RegisterFlameDashGround(player, grant.Id, dash, from, to, now);
        ushort sequence = TriggeredActionSequence(player);
        session.World(player.Id, InstanceProtocol.InstantAction(player.Id, grant.Id, to.X, to.Y, sequence: sequence,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true), "0x01ce socketed Flame Dash");
        session.World(player.Id, InstanceProtocol.Teleport(player.Id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ), "0x01b7 socketed Flame Dash landing");
        EmitFlameDashGroundSegment(player, session, grant.Id, dash, from, to, sequence,
            "0x02c8 socketed Flame Dash burning ground");
        if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
            session.Enqueue(() => SendSkillCost(player, paid.Life, "socketed Flame Dash cost"));
        session.Enqueue(() => SendNativeCooldownRefresh(player));
        var payload = (grant.Id, grant.Effect, grant.Name, grant.Level, grant.Quality, grant.Gem);
        session.Enqueue(() => AreaSkillHitForUse(null, player, grant.Id, payload, from, to, immediate: true,
            sequence: sequence, triggeredCurrent: Current, triggeredSpellSource: dash));
        return to;
    }
}
