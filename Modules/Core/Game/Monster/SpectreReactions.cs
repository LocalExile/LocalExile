using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int MeatsackCausticCloud = 5687;
    const int EldritchEyeChannel = 7604, EldritchEyeBeam = 7605;
    const double EldritchEyeBeamLength = 65, EldritchEyeStartSeconds = 1.25, EldritchEyeLoopSeconds = .5;
    const double EldritchEyeEndSeconds = 2.799, EldritchEyeActionSeconds = 3.25;

    static bool StopEldritchEyeChannelLocked(Player player, GolemState.Golem g, double now, bool forceEnd = false)
    {
        if (!GolemActionClocks.TryGetValue(g, out var timing) || timing.ChannelAim is null) return false;
        timing.ChannelAim = null;
        if (!timing.ActionEndedSent && (forceEnd || (timing.Generation == g.Monster.ActionGeneration && now >= g.Monster.FlinchUntil)))
        {
            timing.ActionEndedSent = true;
            player.Minions.OutputQueue.Add(new([.. InstanceProtocol.ChannelFinished(g.Id, timing.ChannelSequence),
                .. InstanceProtocol.ActionEnded(g.Id)], null, g.Id, g.Monster, WorldId: g.Id));
        }
        return true;
    }

    static void TickEldritchEyeChannelLocked(Player player, GolemState.Golem g, GolemActionClock timing,
        (int X, int Y) aim, double now)
    {
        double time = timing.Clock.Elapsed(now) * EldritchEyeActionSeconds / timing.Duration;
        if (time >= EldritchEyeEndSeconds)
        {
            StopEldritchEyeChannelLocked(player, g, now);
            return;
        }
        if (time < EldritchEyeStartSeconds + timing.ChannelContacts * EldritchEyeLoopSeconds
            || g.Abilities.FirstOrDefault(a => a.Effect == EldritchEyeBeam) is not { } beam) return;
        timing.ChannelContacts = 1 + (int)((time - EldritchEyeStartSeconds) / EldritchEyeLoopSeconds);
        System.Diagnostics.Debug.Assert(timing.ChannelContacts is >= 1 and <= 4);
        var from = g.Monster.Walk.Position(now);
        double length = Dist(from, aim);
        if (length <= 0) return;
        double dx = (aim.X - from.X) / length, dy = (aim.Y - from.Y) / length;
        foreach (var (id, victim) in player.Area.MonstersNear(from, EldritchEyeBeamLength + 15).ToArray())
        {
            if (victim is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }) continue;
            var to = victim.Walk.Position(now);
            double x = to.X - from.X, y = to.Y - from.Y, along = x * dx + y * dy;
            double size = LivingCollision.Size(victim);
            if (along < 0 || along > EldritchEyeBeamLength + size || Math.Abs(x * dy - y * dx) > 7.5 + size
                || !MinionHasClearShot(player, from, to, (int)size)) continue;
            GolemHitLocked(player, g, beam, id, victim, now);
        }
    }

    const int EldritchEyeShockExplosion = 7606;
    const int BloodDemonCorruptExplosion = 7607;

    static void SpectreDamagedLocked(Player player, GolemState.Golem spectre, double now, Random random)
    {
        if (spectre.Definition.Kind != "Spectre"
            || spectre.Abilities.FirstOrDefault(a => a.Effect == MeatsackCausticCloud) is not { } cloud
            || !GolemReady(spectre, cloud, now)
            || !RandomRolls.Chance(GolemStat(cloud.Stats, Stat.CastOnAnyDamageTakenPct), 100, random)) return;
        double seconds = GolemStat(cloud.Stats, Stat.BaseSkillEffectDuration) / 1000d;
        var (dps, unscaledDps, increase) = GolemHazardDamage(player, spectre, now,
            GolemStat(cloud.Stats, Stat.BaseChaosDamageToDealPerMinute) / 60d, area: true);
        if (seconds <= 0 || dps <= 0 || cloud.Radius <= 0) return;
        GolemStartCooldown(spectre, cloud, now);
        var at = spectre.Monster.Walk.Position(now);
        uint? objectId = null;
        if (GroundKindOf("CausticCloud") is { } kind)
        {
            uint id = player.TakeObjectId();
            objectId = id;
            float scale = kind.ArtCells > 0 ? (float)(cloud.Radius / kind.ArtCells) : 1;
            var ground = new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 0 };
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
                ground.Blob()), null, WorldId: id, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
        }
        double more = DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        spectre.Hazards.Add(new(cloud.Effect, at, now + seconds, cloud.Radius, dps * more, DamageType.Chaos,
            UnitDamagePerSecond: unscaledDps * more, NormalDamageIncrease: increase) { LastAt = now, Object = objectId });
    }

    static void SpectreBloodExplosionLocked(Player player, GolemState.Golem spectre, GolemState.Ability hit,
        uint targetId, SpawnedMonster target, double now)
    {
        if (target.Dead || target.Life == 0 || target.Invulnerable || hit.Effect == BloodDemonCorruptExplosion
            || spectre.Monster.Variety?.Row is not (10203 or 10204)
            || spectre.Abilities.FirstOrDefault(a => a.Effect == BloodDemonCorruptExplosion) is not { Radius: > 0 } burst
            || burst.Attack.Damage[DamageType.Physical].Max <= 0 || !GolemReady(spectre, burst, now)) return;
        // shortcut: turn the outstanding blood damage into one hit until the native detonation coefficient is known.
        double bloodDamage = ConsumeOwnedMonsterCorruptedBloodLocked(player, targetId, target, now);
        if (bloodDamage <= 0) return;

        GolemStartCooldown(spectre, burst, now);
        var centre = target.Walk.Position(now);
        foreach (var (id, enemy) in player.Area.MonstersNear(centre, burst.Radius + 8).ToArray())
            if (Dist(enemy.Walk.Position(now), centre) <= burst.Radius + LivingCollision.Size(enemy))
                ResolveGolemHitLocked(player, spectre, burst, id, enemy, now, 1, projectile: false,
                    consumedCorruptedBlood: bloodDamage);
    }

    static void SpectreShockExplosionLocked(Player player, GolemState.Golem spectre, GolemState.Ability hit,
        SpawnedMonster target, (int X, int Y) centre, double now)
    {
        if (hit.Effect != EldritchEyeBeam || spectre.Definition.Kind != "Spectre"
            || spectre.Abilities.FirstOrDefault(a => a.Effect == EldritchEyeShockExplosion) is not { } burst
            || !GolemReady(spectre, burst, now)
            || !target.Ailments.RemoveActive(MonsterElementalAilments.Kind.Shock, now)) return;
        GolemStartCooldown(spectre, burst, now);
        target.PresentationChanged?.Invoke();
        foreach (var (id, enemy) in player.Area.Monsters.ToArray())
            if (enemy.Hostile && !enemy.Dead
                && Dist(enemy.Walk.Position(now), centre) <= burst.Radius + LivingCollision.Size(enemy))
                GolemHitLocked(player, spectre, burst, id, enemy, now);
    }
}
