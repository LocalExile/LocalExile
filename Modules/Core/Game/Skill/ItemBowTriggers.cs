using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string RainOfArrowsTriggeredEffect = "RainOfArrowsTriggered";
    public const string ToxicRainTriggeredEffect = "ToxicRainTriggered";

    static bool IsItemBowRainTrigger(string? effectId) =>
        effectId is RainOfArrowsTriggeredEffect or ToxicRainTriggeredEffect;

    // Lioneye's Paws ("Trigger Level 5 Rain of Arrows when you Attack with a Bow") and Replica Lioneye's Paws
    // ("Trigger Level 5 Toxic Rain when you Attack with a Bow"): triggered on player bow attacks (excluding
    // totems, traps, mines, and recursive triggers from the triggered rain skills themselves).
    static void TriggerItemBowAttacksLocked(Player player, ushort driverSkill, int driverEffect, (int X, int Y) aim, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return;
        if (!WeaponProfileFor(player, activeSet: true).Bow) return;
        string? driverId = driverEffect >= 0 ? SkillsFor(player).EffectId(driverEffect) : null;
        if (IsItemBowRainTrigger(driverId) || driverId == VoidShotEffect) return;
        TriggerVoidShotOnBowAttackLocked(player, driverSkill, driverEffect, aim, now);

        using var mutation = ProjectileMutation(player, advance: false);
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var sources = PlayerSkillSourcesLocked(player);
        bool anyTriggered = false;
        for (int i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            if (!source.Active || source.Id == driverSkill
                || source.WornGrant is not { } grant || !IsItemBowRainTrigger(grant.EffectId)
                || IsInactive(player, grant.Host))
                continue;

            var gem = SupportedSkill(player, source.Id);
            int chance = gem.Stats.GetValueOrDefault(Stat.TriggerOnBowAttackPct);
            if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
                continue;
            if (!RandomRolls.Chance(chance, 100, AreaRng(player))) continue;

            var skill = GemSkillEffects(player).FirstOrDefault(g => g.Id == source.Id);
            if (skill.Name is null) continue;

            var cooldown = CooldownForSkill(player, source.Id);
            if (cooldown is not null)
            {
                if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                        null, true, null, source.Id, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                        cooldownAt: now)
                    || ticket?.TryExecute(player, gem.Effect) != true) continue;
                ticket.CommitNativeUse(player, source.Id, synchronizeProgress: true);
                if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                    session.Enqueue(() => SendSkillCost(player, paid.Life, $"{grant.EffectId} cost"));
            }
            else if (!PayMana(player, source.Id, out uint mana, out uint life, 100, triggered: true))
            {
                continue;
            }
            else if (mana > 0 || life > 0)
            {
                session.Enqueue(() => SendSkillCost(player, life, $"{grant.EffectId} cost"));
            }

            var critical = CaptureSkillCriticalRoll(player, source.Id);
            ReleaseArrowRain(session, source.Id, skill, aim, critical, 0,
                additionalArrows: TakeMinionArrows(player, MinionArrowsFor(player, gem.Effect)));

            var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
                sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action, $"0x01ce {grant.EffectId} triggered on bow attack"));
            anyTriggered = true;
        }
        if (anyTriggered) session.Enqueue(() => SendNativeCooldownRefresh(player));
    }
}
