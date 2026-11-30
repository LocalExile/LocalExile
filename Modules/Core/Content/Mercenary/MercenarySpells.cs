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

    static void PulseCompanionStrikeLocked(Player player, CompanionDelayedStrike strike, CompanionStrikePulse pulse, double now)
    {
        PresentAreaImpact(player, pulse.Art, strike.At, strike.At, strike.Radius);
        foreach (var (id, enemy) in player.Area.MonstersNear(strike.At, strike.Radius + 8).ToArray())
            if (MinionMayTarget(enemy)
                && Dist(strike.At, enemy.Walk.Position(now)) <= strike.Radius + Math.Max(0, LivingCollision.Size(enemy)))
                FrostBombPulse(player, id, enemy, pulse.Exposure, pulse.Recovery, now, pulse.Seconds);
    }
}
