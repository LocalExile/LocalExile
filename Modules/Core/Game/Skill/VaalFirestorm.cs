using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const string VaalFirestormEffect = "VaalFirestorm";

    public sealed partial class ProjectileSession
    {
        internal bool ScheduleVaalFirestorm((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) from, (int X, int Y) aim, ushort sequence, double releaseAt, Func<bool> current,
            VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;
            var area = Player.Area;
            var source = SupportedSkill(Player, gem.Id);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            bool CurrentStorm() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && RetainedVaalPaymentCurrent(Player, paid, gem.Id, gem.Effect) && sacrifice.Current
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id));
            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && CurrentStorm(), () =>
            {
                var caster = CharacterPlayerStats(Player);
                int Caster(uint key) => caster.GetValueOrDefault(key);
                int count = Own(Stat.VaalFirestormNumberOfMeteors);
                double interval = Own(Stat.FireStormFireballDelayMs) / 1000d * Math.Max(.01,
                    1 + (Own(Stat.FireStormFireballDelayPlusPct) + Caster(Stat.FireStormFireballDelayPlusPct)) / 100d);
                if (count <= 0 || interval <= 0) return;
                var areaStats = SkillAreaStats(Player, source.Stats, gem.Effect, caster);
                int Area(uint key) => areaStats.GetValueOrDefault(key);
                int radius = SkillArea.Radius(SkillArea.BaseRadius(VaalFirestormEffect, Area), Area, spell: true,
                    Math.Max(0, 1 + Own(Stat.VaalFirestormGemExplosionAreaOfEffectPlusPctFinal) / 100d));
                int spread = SkillRadius(Player, FirestormSpreadRadius, source.Stats, spell: true, gem.Effect, caster);
                double duration = SkillDurationModifiers.Seconds(Own(Stat.FirestormDropBurningGroundDurationMs),
                    Caster, Own, SkillDurationModifiers.Kinds.Vaal);
                double dps = FireSpellGroundDps(Player, source.Stats, caster, areaStats, duration, Own(Stat.BaseFireDamageToDealPerMinute))
                    * paid.PactDamageMore;
                var loot = KillLootSupport.Read(source.Stats);
                long spacing = Math.Max(1, ProjectileRuntime.Time(interval));
                long start = Runtime.Now;
                double direction = Math.Atan2((double)aim.Y - from.Y, (double)aim.X - from.X);
                for (int i = 0; i < count; i++)
                {
                    bool last = i == count - 1;
                    double progress = last ? 1 : i / (double)(count - 1);
                    double angle = direction + 2 * Math.Tau * progress;
                    double distance = spread * (1 - progress);
                    var point = (X: aim.X + (int)Math.Round(distance * Math.Cos(angle)),
                        Y: aim.Y + (int)Math.Round(distance * Math.Sin(angle)));
                    ScheduleContact(start + spacing * (i + 1), CurrentStorm, () =>
                    {
                        Effect(point.X, point.Y, last ? FirestormImpactArt : FirestormSmallImpactArt,
                            ProjectileRuntime.Time(.4), radius);
                        PlaceDamageGround(Vector(point), radius, duration, DamageType.Fire, dps, Runtime.Now, loot: loot);
                        Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, point, point, immediate: true,
                            sequence: sequence, hitAndAilmentMore: paid.PactDamageMore, radiusOverride: radius,
                            criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: CurrentStorm,
                            triggeredSpellSource: source, savedVaalPayment: paid));
                    });
                }
            });
            return true;
        }
    }
}
