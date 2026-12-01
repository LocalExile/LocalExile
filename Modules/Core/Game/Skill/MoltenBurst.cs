using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string TriggeredMoltenStrikeEffect = "TriggeredMoltenStrike";
    static readonly uint MoltenBurstDisplayChanceStat = Stat.Of("local_display_molten_burst_on_melee_hit_%");
    static readonly uint MoltenBurstTriggerChanceStat = Stat.Of("attack_trigger_on_melee_hit_%");

    // S-315 (TriggeredMoltenStrike / Molten Burst): Ngamahu's Flame (20% chance on melee hit, level 16)
    // and Reliquarian AscendancyReliquarian24 (100% chance on melee hit, level 20), 150 ms cooldown,
    // firing lobbed fire-converted magma balls around the struck enemy.
    internal static bool ReleaseMoltenBurstLocked(Player player, ProjectileSession session, ushort skillId,
        uint hostId, AttackHand hand, (int X, int Y) hitAt, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player) || !session.Active)
            return false;
        if (hostId < PassiveGrantedSkills.HostBase && IsInactive(player, hostId)) return false;

        var gem = SupportedSkill(player, skillId);
        if (SkillsFor(player).EffectId(gem.Effect) != TriggeredMoltenStrikeEffect) return false;
        if (gem.WornGrant is { } grant && grant.Host != hostId) return false;
        if (GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is not null) return false;

        var cooldown = CooldownForSkill(player, skillId);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, skillId, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true)
                return false;
            ticket.CommitNativeUse(player, skillId, synchronizeProgress: true);
            session.Enqueue(() => SendNativeCooldownRefresh(player));
        }

        var playerStats = CharacterPlayerStats(player);
        int extraProj = Math.Max(0,
            gem.Stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles)
            + playerStats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles));
        int count = Math.Clamp(1 + extraProj, 1, 24);
        var areaStats = SkillAreaStats(player, gem.Stats, gem.Effect, playerStats);
        int radiusPct = SkillArea.RadiusPercent(areaStats.GetValueOrDefault, spell: false);
        int projSpeedPct = playerStats.GetValueOrDefault(Stat.BaseProjectileSpeedPlusPct)
            + gem.Stats.GetValueOrDefault(Stat.BaseProjectileSpeedPlusPct);
        var (minDist, maxDist) = MoltenStrikeGeometry.DistanceBounds(radiusPct, projSpeedPct, 0);
        int animSpeedPct = MoltenStrikeGeometry.EffectiveAnimationSpeedPct(0, count);
        var origin = new ProjectileVector(hitAt.X, hitAt.Y);
        var playerAt = player.Walk.Position(now);
        var aimDir = new ProjectileVector(hitAt.X - playerAt.X, hitAt.Y - playerAt.Y);
        var rng = AreaRng(player);
        var lifetime = CombatLifetime;
        int epoch = player.ProjectileEpoch;

        for (int i = 0; i < count; i++)
        {
            var (targetVec, speed) = MoltenStrikeGeometry.SampleBall(origin, aimDir, minDist, maxDist,
                MoltenStrikeGeometry.DefaultClipSeconds, animSpeedPct, rng);
            double dist = (targetVec - origin).Length;
            double flight = speed > 0 ? dist / speed : MoltenStrikeGeometry.DefaultClipSeconds;
            var landing = ((int)Math.Round(targetVec.X), (int)Math.Round(targetVec.Y));
            long due = Math.Max(session.Runtime.Now + 1, ProjectileRuntime.Time(now + flight));
            session.Runtime.Schedule(due, () =>
            {
                if (!CurrentGameWork || !session.Active || !ReferenceEquals(lifetime, CombatLifetime)
                    || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.ProjectileEpoch != epoch)
                    return;
                double impactAt = ProjectileWorldTime(player);
                ApplyWeaponAreaTriggerHitLocked(player, session, skillId, gem, landing,
                    baseRadius: MoltenStrikeGeometry.BaseExplosionRadius, impactAt, hand, "Molten Burst");
            });
        }

        var action = InstanceProtocol.InstantAction(player.Id, skillId, hitAt.X, hitAt.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        session.Enqueue(() => SendWorldRecord(player, player.Id, action, "0x01ce Molten Burst triggered on melee hit"));
        return true;
    }
}
