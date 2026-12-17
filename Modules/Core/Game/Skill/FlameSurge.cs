using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const int MercenaryFlameSurgeEffect = 3224;
    sealed class MercenaryFlameSurgeCooldown { public double ReadyAt; }
    static readonly RuleTable<SpawnedMonster, MercenaryFlameSurgeCooldown> MercenaryFlameSurgeCooldowns = new();
    internal sealed record MercenarySurgeGround(GameArea Area, (int X, int Y) At, int DamagePerMinute,
        double Radius, double Seconds, IReadOnlySet<string>? Participants);

    static MercenarySurgeGround? CaptureMercenarySurgeGround(Player target, SpawnedMonster caster,
        (int X, int Y) at, double now, double ignite)
    {
        if (ignite <= 0) return null;
        var own = GolemData.Skill(SkillsFor(target), MercenaryFlameSurgeEffect, caster.Level).Stats;
        int Own(uint key) => own.GetValueOrDefault(key);
        if (Own(Stat.FlameSurgeCannotCreateBurningGround) != 0) return null;
        int fraction = Own(Stat.FlameSurgeIgniteDamageAsBurningGroundDamagePct);
        int damage = (int)Math.Clamp(Math.Round(ignite * (fraction / 100d) * 60), 0, int.MaxValue);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => caster.Effects[key], Own);
        if (damage <= 0 || seconds <= 0) return null;
        var cooldown = MercenaryFlameSurgeCooldowns.GetValue(caster, static _ => new());
        double delay = Own(Stat.FlameSurgeBurningGroundCreationCooldownMs) / 1000d;
        System.Diagnostics.Debug.Assert(delay > 0);
        lock (cooldown)
        {
            if (now < cooldown.ReadyAt) return null;
            cooldown.ReadyAt = now + delay;
        }
        double scale = caster.Effects.AreaScaleFactor > 0 ? caster.Effects.AreaScaleFactor : 1;
        return new(target.Area, at, damage, SkillArea.Radius(25, Own, spell: true) * scale, seconds, caster.CombatParticipants);
    }

    static bool IsFlameSurgeTotemSpell(string? effect) => effect is "FlameSurge" or "FlameSurgeAltX";

    public sealed partial class ProjectileSession
    {
        sealed class FlameSurgeTotemCooldowns
        {
            public long GroundReady;
            public long CombustingReady;
        }

        static readonly RuleTable<TotemState.Totem, FlameSurgeTotemCooldowns> FlameSurgeTotemTimers = new();
        long flameSurgeGroundReady, combustingGroundReady, companionFlameSurgeGroundReady;

        public void PlaceFlameSurgeGround(SpawnedMonster target, int effect, bool combusting, double now, double dps,
            IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, TotemState.Totem? totem = null,
            bool proxy = false, bool companion = false)
        {
            if (dps <= 0 || own.GetValueOrDefault(Stat.FlameSurgeCannotCreateBurningGround) != 0
                || DamageStats.ProhibitedOverTime(DamageType.Fire, own.GetValueOrDefault)
                || DamageStats.ProhibitedOverTime(DamageType.Fire, caster.GetValueOrDefault)
                || own.GetValueOrDefault(Stat.SpellSkillsDealNoDamage) != 0
                || caster.GetValueOrDefault(Stat.SpellSkillsDealNoDamage) != 0) return;
            long contact = ProjectileRuntime.Time(now);
            ref long ready = ref (companion ? ref companionFlameSurgeGroundReady
                : ref (combusting ? ref combustingGroundReady : ref flameSurgeGroundReady));
            if (totem is not null)
            {
                var timers = FlameSurgeTotemTimers.GetOrCreateValue(totem);
                ready = ref (combusting ? ref timers.CombustingReady : ref timers.GroundReady);
            }
            if (contact < ready) return;
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                key => caster.GetValueOrDefault(key), key => own.GetValueOrDefault(key));
            int radius = companion ? NonPlayerSkillRadius(Player, 25, own, spell: true, effect, caster)
                : SkillRadius(Player, 25, own, spell: true, effect, caster);
            if (duration <= 0 || radius <= 0) return;
            int cooldown = combusting ? 1000 : own.GetValueOrDefault(Stat.FlameSurgeBurningGroundCreationCooldownMs);
            ready = contact + ProjectileRuntime.Time(Math.Max(0, cooldown) / 1000d);
            PlaceDamageGround(Vector(target.Walk.Position(now)), radius, duration, DamageType.Fire, dps, contact,
                loot: KillLootSupport.Read(own), proxy: totem is not null || proxy);
        }
    }
}
