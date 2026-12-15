using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Mercenary;

/// <summary>Mercenary spells whose 3.29 behaviour the generic area hit misses.</summary>
public sealed partial class MercenaryModule
{
    // Game.PlacedFrostBomb's art: the crystal while it waits, its pulses and its discharge.
    const string FrostBombCrystalArt = "Metadata/Effects/Spells/frost_bomb/ice_crystal_loop.ao";
    const string FrostBombPulseArt = "Metadata/Effects/Spells/frost_bomb/frostpulse.ao";
    const string FrostBombDischargeArt = "Metadata/Effects/Spells/frost_bomb/ice_discharge.ao";

    /// <summary>Frost Bomb: a crystal at the target that pulses every half second, giving the enemies in its area cold
    /// exposure and less life regeneration for its secondary duration, and detonates after its duration.</summary>
    static void ExecuteCompanionFrostBombLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now,
        ref List<(uint Id, byte[] Create, byte[] Wake)>? spawns)
    {
        int effect = pending.Skill.Effect;
        var stats = GolemData.Skill(SkillsFor(player), effect, comp.Mercenary.Level).Stats;
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Own(uint key) => stats.GetValueOrDefault(key) + (support?.GetValueOrDefault(key) ?? 0);
        int Source(uint key) => comp.Computed.StatValues.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Source, Own);
        double debuff = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Source, Own);
        if (seconds <= 0) seconds = 2;
        var aim = !pending.Target.Dead && MinionMayTarget(pending.Target) ? pending.Target.Walk.Position(now) : pending.Aim;
        uint markerId = player.TakeObjectId();
        (spawns ??= []).Add((markerId,
            InstanceEntities.CreateObject(markerId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(aim.X, aim.Y, FrostBombCrystalArt) { Flags0 = EffectObject.FixedRotation }.Blob()),
            InstanceProtocol.EnterWakeZone(markerId)));
        double radius = pending.ScaledAttack.AreaRadius > 0 ? pending.ScaledAttack.AreaRadius : 16;
        var baseAttack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack) with { Strike = null };
        comp.ActiveStrikes.Add(new CompanionDelayedStrike(markerId, true, baseAttack, effect, aim, radius, now + seconds,
            FrostBombDischargeArt, 1.5)
        {
            Pulse = debuff > 0 ? new(FrostBombPulseArt,
                InflictedExposure(k => Own(k) + Source(k), DamageType.Cold, Own(Stat.BaseColdDamageResistancePct)),
                Own(Stat.LifeRegenerationRatePlusPct), debuff) : null,
            NextPulseAt = now,
        });
    }

    double StartCompanionBladeTrapLocked(Player player, CompanionRuntime comp, CompanionTrap trap, double now)
    {
        var own = GolemData.Skill(SkillsFor(player), trap.Effect, comp.Mercenary.Level).Stats;
        int Read(uint key) => own.GetValueOrDefault(key) + comp.Monster.Effects[key];
        bool dual = comp.Computed.Weapons.IsDualWielding;
        double turns = (Read(Stat.BaseWeaponTrapTotalRotationPct)
            + (dual ? Read(Stat.WeaponTrapTotalRotationPctIfDualWielding) : 0)) / 100d;
        double speed = 2 * (1 + (Read(Stat.BaseWeaponTrapRotationSpeedPlusPct)
            + (dual ? Read(Stat.WeaponTrapRotationSpeedPlusPctIfDualWielding) : 0)) / 100d);
        double radius = EvaluateForEffectLocked(player, comp, trap.Effect, trap.Payload, null, now,
            useOffHand: false, useOverrideBase: true).Attack.AreaRadius;
        if (radius <= 0) radius = SkillArea.Radius(14, Read, spell: false);
        if (turns <= 0 || speed <= 0 || radius <= 0) return 0;
        double seconds = turns / speed;
        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        long start = Math.Max(runtime.Now, ProjectileRuntime.Time(now));
        long end = start + ProjectileRuntime.Time(seconds);
        long step = ProjectileRuntime.Time(.1);
        long previous = start;
        var ready = new Dictionary<uint, long>();
        runtime.Schedule(Math.Min(end, start + step), Sweep);

        void Sweep()
        {
            if (!CurrentGameWork || !session.Active || comp.Closed || comp.Monster.Dead
                || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            long at = runtime.Now;
            double time = at / (double)ProjectileRuntime.QuantaPerSecond;
            double angle = -Math.PI / 2 - (previous - start) * speed * Math.Tau / ProjectileRuntime.QuantaPerSecond;
            double travelled = (at - previous) * speed * Math.Tau / ProjectileRuntime.QuantaPerSecond;
            foreach (var (id, target) in player.Area.MonstersNear(trap.At, radius).ToArray())
            {
                if (!MinionMayTarget(target) || ready.GetValueOrDefault(id) > at) continue;
                var position = target.Walk.Position(time);
                if (Dist(position, trap.At) > radius) continue;
                double fromBlade = (angle - Math.Atan2(position.Y - trap.At.Y, position.X - trap.At.X)) % Math.Tau;
                if (fromBlade < 0) fromBlade += Math.Tau;
                bool second = fromBlade > travelled && fromBlade >= Math.PI && fromBlade - Math.PI <= travelled;
                if (position != trap.At && fromBlade > travelled && !second) continue;
                ready[id] = at + ProjectileRuntime.Time(.2);
                var offense = EvaluateForEffectLocked(player, comp, trap.Effect, trap.Payload, target, time,
                    useOffHand: dual && second, useOverrideBase: true);
                CommitCompanionSingleHitLocked(player, comp, id, target, offense, time, isProjectile: false);
            }
            session.Enqueue(() => PublishMinionOutcomes(player));
            previous = at;
            if (at < end) runtime.Schedule(Math.Min(end, at + step), Sweep);
        }
        return seconds;
    }

    double StartCompanionLightningSpireLocked(Player player, CompanionRuntime comp, CompanionTrap trap, double now)
    {
        var own = GolemData.Skill(SkillsFor(player), trap.Effect, comp.Mercenary.Level).Stats;
        int Read(uint key) => own.GetValueOrDefault(key) + comp.Monster.Effects[key];
        int count = Math.Max(0, Read(Stat.LightningTowerTrapNumberOfBeams) + Read(Stat.LightningTowerTrapAdditionalNumberOfBeams));
        int interval = Read(Stat.LightningTowerTrapBaseIntervalDurationMs);
        if (interval > 0 && Read(Stat.ModifiersToTrapThrowSpeedApplyToLightningSpireTrapFrequency) != 0)
        {
            long speedInc = (long)Read(Stat.TrapThrowingSpeedPlusPct) + Read(Stat.LightningTowerTrapThrowingSpeedPlusPct);
            if (Read(Stat.AdditiveCastSpeedModifiersApplyToTrapThrowingSpeed) != 0)
                speedInc += (long)Read(Stat.BaseCastSpeedPlusPct) + Read(Stat.CastSpeedPlusPct) + Read(Stat.AttackAndCastSpeedPlusPct);
            interval = (int)Math.Clamp(interval / Math.Max(.01, 1 + speedInc / 100d), 1, int.MaxValue);
        }
        double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            comp.Monster.Effects.Stats.GetValueOrDefault, own.GetValueOrDefault);
        if (interval <= 0 || count == 0 || seconds <= 0) return 0;
        var session = ProjectilesFor(player);
        var runtime = session.Runtime;
        double radius = SkillArea.Radius(12, Read, spell: true);
        int variation = SkillsFor(player).BehaviourVariation(trap.Effect);
        long end = ProjectileRuntime.Time(now + seconds);
        byte frame = 0;
        runtime.Schedule(Math.Max(runtime.Now, ProjectileRuntime.Time(now)), Strike);

        void Strike()
        {
            if (!CurrentGameWork || !session.Active || comp.Closed || comp.Monster.Dead
                || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
            long at = runtime.Now;
            double time = at / (double)ProjectileRuntime.QuantaPerSecond;
            var random = new AnimationVariantSelector.NativeRandom([ushort.MaxValue, 2, 0, trap.Id, frame]);
            for (int beam = 0; beam < count; beam++, frame++)
                for (int attempt = 0; attempt < 49; attempt++)
                {
                    float angle = random.Range(0, 1) * MathF.Tau;
                    float distance = MathF.Sqrt(random.Range(0, 441)) + 3;
                    var point = (X: trap.At.X + (int)(MathF.Sin(angle) * distance),
                        Y: trap.At.Y - (int)(MathF.Cos(angle) * distance));
                    if (!player.Layout.WalkableFor(point.X, point.Y, 0) || !MeleeArcSight(player, trap.At, point)) continue;
                    ApplyCompanionAreaDamageLocked(player, comp, trap.Effect, trap.Payload, point, radius, time,
                        useOffHand: false, useOverrideBase: true);
                    break;
                }
            session.Enqueue(() => PublishMinionOutcomes(player));
            double jitter = variation == 1 ? 0 : random.Range(0, 1) * 300 - 150;
            long next = at + ProjectileRuntime.Time(Math.Max(.01, (interval + jitter) / 1000d));
            if (next <= end) runtime.Schedule(next, Strike);
        }
        return seconds;
    }

    static void PulseCompanionStrikeLocked(Player player, CompanionDelayedStrike strike, CompanionStrikePulse pulse, double now)
    {
        PresentAreaImpact(player, pulse.Art, strike.At, strike.At, strike.Radius);
        foreach (var (id, enemy) in player.Area.MonstersNear(strike.At, strike.Radius + 8).ToArray())
            if (MinionMayTarget(enemy)
                && Dist(strike.At, enemy.Walk.Position(now)) <= strike.Radius + Math.Max(0, LivingCollision.Size(enemy)))
                FrostBombPulse(player, id, enemy, pulse.Exposure, pulse.Recovery, now, pulse.Seconds);
    }
}
