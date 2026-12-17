using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int ShockNovaRadius = 26, ShockNovaRingOuter = 20, ShockNovaRingInner = 13;
    const double ShockNovaOuterDelay = .045;

    static bool ShockNovaEffect(string? effect) => effect is "ShockNova" or "ShockNovaAltX" or "ShockNovaRoyale";

    static int ShockNovaProcessionRepeats(Player player, int effect, int level, int quality) =>
        SkillsFor(player).EffectId(effect) == "ShockNovaAltX"
            ? Math.Clamp(SkillsFor(player).EffectStats(effect, level, quality)
                .FirstOrDefault(s => s.Item1 == Stat.BaseSpellRepeatCount).Item2, 0, 8)
            : 0;

    public readonly record struct ShockNovaPulse((int X, int Y) Centre, int Radius, int InnerRadius,
        double DamageMore, int ExtraShockChance, int RingDamageIncreased = 0)
    {
        public bool OutsideInnerRadius((int X, int Y) at) => InnerRadius == 0 || Dist(at, Centre) >= InnerRadius;
    }

    public sealed partial class ProjectileSession
    {
        public void ScheduleShockNova(int effect, int level, int quality, (int X, int Y) from, (int X, int Y) aim,
            IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster, Func<bool> current,
            Action<ShockNovaPulse> contact, bool companion = false)
        {
            var direction = GroundSlamWave.Direction(from, aim);
            if (direction == default) direction = (1, 0);
            int Radius(int baseRadius) => companion
                ? NonPlayerSkillRadius(Player, baseRadius, own, spell: true, effect, caster)
                : SkillRadius(Player, baseRadius, own, spell: true, effect, caster);
            int radius = Radius(ShockNovaRadius), ringOuter = Radius(ShockNovaRingOuter), ringInner = Radius(ShockNovaRingInner);
            int total = companion ? 1 + Math.Clamp(own.GetValueOrDefault(Stat.SkillRepeatCount), 0, 8)
                : ShockNovaProcessionRepeats(Player, effect, level, quality) + 1;
            int areaPerRepeat = companion ? own.GetValueOrDefault(Stat.SupportGreaterSpellEchoAreaOfEffectPlusPctPerRepeat) : 0;
            int ringShockChance = own.GetValueOrDefault(Stat.ShockNovaRingChanceToShockPlusPct);
            int ringDamageIncreased = own.GetValueOrDefault(Stat.ShockNovaRingDamagePlusPct);
            double ringDamage = Math.Max(0, 1 + own.GetValueOrDefault(Stat.NewshocknovaFirstRingDamagePlusPctFinal) / 100d);
            // The geometry and spacing are local estimates. Spell Echo is handled separately from the intrinsic repeats.
            long start = Runtime.Now;
            for (int pulse = 0; pulse < total; pulse++)
            {
                double offset = companion ? 0 : pulse * ringOuter;
                var centre = (from.X + (int)Math.Round(offset * direction.X), from.Y + (int)Math.Round(offset * direction.Y));
                double scale = SkillArea.RadiusMultiplier(areaPerRepeat * pulse);
                int ring = (int)Math.Round(ringOuter * scale), inner = (int)Math.Round(ringInner * scale);
                int nova = (int)Math.Round(radius * scale);
                long due = start + ProjectileRuntime.Time(pulse * .16);
                ScheduleContact(due, current, () => contact(new(centre, ring, inner, ringDamage, ringShockChance, ringDamageIncreased)));
                ScheduleContact(due + ProjectileRuntime.Time(ShockNovaOuterDelay), current, () => contact(new(centre, nova, 0, 1, 0, 0)));
            }
        }

        internal void ReleaseTotemShockNova(TotemState.Totem totem, (int X, int Y) aim, ushort sequence, Func<bool> current)
        {
            var skill = SupportedSkill(Player, totem.SkillId);
            ScheduleShockNova(skill.Effect, skill.Level, skill.Quality, SpellCentre(Player, skill.Effect, totem.At, aim), aim, skill.Stats,
                TotemCasterStats(CharacterPlayerStats(Player)), current,
                pulse => TotemNovaLocked(Player, this, totem, pulse.Centre, pulse.Radius, sequence,
                    covers: pulse.OutsideInnerRadius, damageMore: pulse.DamageMore, extraShockChance: pulse.ExtraShockChance,
                    extraDamageIncreased: pulse.RingDamageIncreased));
        }

        internal void ReleasePlacedShockNova(PlacedSkills.Placed placed, (int X, int Y) aim, double damageMore, Func<bool> current)
        {
            var skill = SupportedSkill(Player, placed.Skill);
            ScheduleShockNova(placed.Effect, skill.Level, skill.Quality, SpellCentre(Player, placed.Effect, placed.At, aim), aim, placed.Own,
                placed.Offense?.Caster ?? CharacterPlayerStats(Player), current, pulse =>
                    PlacedAreaDamageLocked(Player, placed, pulse.Centre, pulse.Radius, ProjectileWorldTime(Player),
                        damageMore * pulse.DamageMore, currentSkill: true, spellDamage: true, shockNova: new(this, pulse),
                        extraDamageIncreased: pulse.RingDamageIncreased));
        }
    }

    sealed record PlacedShockNova(ProjectileSession Session, ShockNovaPulse Pulse);
}
