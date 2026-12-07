using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    public const string VaalBlightEffect = "VaalBlight";

    public sealed partial class ProjectileSession
    {
        const string VaalBlightWaveArt = "Metadata/Effects/Spells/vaal_skills/blight/vaal_blight_wave.ao";
        static readonly int[] VaalBlightWaveRadii = [18, 27, 40];
        const double VaalBlightWaveGap = .315;

        internal bool ScheduleVaalBlight(ushort skill, SupportedGem source, double releaseAt, Func<bool> current, double pact)
        {
            if (!Active || !current()) return false;
            int epoch = Player.ProjectileEpoch;
            var lifetime = CombatLifetime;
            long release = Math.Max(Runtime.Now, ProjectileRuntime.Time(releaseAt));
            ScheduleContact(release, () => Active && current()
                && SameTriggerSource(source, SupportedSkill(Player, skill)), () =>
            {
                var caster = CharacterPlayerStats(Player);
                var own = source.Stats;
                int Own(uint key) => own.GetValueOrDefault(key);
                int Caster(uint key) => caster.GetValueOrDefault(key);
                const SkillDurationModifiers.Kinds vaal = SkillDurationModifiers.Kinds.Vaal;
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own, vaal);
                double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Caster, Own,
                    vaal | SkillDurationModifiers.Kinds.Secondary)
                    * Math.Max(0, 1 + (Own(Stat.BlightSecondarySkillEffectDurationPlusPct)
                        + Caster(Stat.BlightSecondarySkillEffectDurationPlusPct)) / 100d);
                int maximum = Own(Stat.DisplayMaxBlightStacks);
                if (duration <= 0 || maximum <= 0) return;
                double dps = BlightDamage(Own, caster, duration, pact);
                int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
                int chaosTaken = Own(Stat.HinderEnemyChaosDamageTakenPlusPct)
                    + Own(Stat.BlightHinderEnemyChaosDamageTakenPlusPct) + Caster(Stat.BlightHinderEnemyChaosDamageTakenPlusPct);
                int regeneration = Own(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct)
                    + Caster(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct);
                var origin = Player.Walk.Position(ProjectileWorldTime(Player));
                var hindered = new HashSet<SpawnedMonster>();
                long first = Runtime.Now;
                bool WavesCurrent() => Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                    && Player.ProjectileActive(epoch) && Player.PlayerLife > 0;
                for (int wave = 0; wave < VaalBlightWaveRadii.Length; wave++)
                {
                    int radius = SkillRadius(Player, VaalBlightWaveRadii[wave], own, spell: true, source.Effect, caster);
                    radius = (int)Math.Clamp((long)radius
                        * (100L + Own(Stat.BlightRadiusPlusPct) + Caster(Stat.BlightRadiusPlusPct)) / 100L, 0, int.MaxValue);
                    if (radius <= 0) continue;
                    int waveRadius = radius;
                    var cast = new BlightCast(Player, dps, maximum, Spreads: false);
                    long due = first + ProjectileRuntime.Time(wave * VaalBlightWaveGap);
                    ScheduleContact(due, WavesCurrent,
                        () => ReleaseVaalBlightWave(origin, waveRadius, cast, duration, hinder, slow, chaosTaken, regeneration, hindered));
                }
            });
            return true;
        }

        void ReleaseVaalBlightWave((int X, int Y) origin, int radius, BlightCast cast, double duration,
            double hinder, int slow, int chaosTaken, int regeneration, HashSet<SpawnedMonster> hindered)
        {
            double now = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            Effect(origin.X, origin.Y, VaalBlightWaveArt, ProjectileRuntime.Time(.63), radius);
            foreach (var (id, monster) in Player.Area.MonstersNear(origin, radius))
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, OwnerId: null, WorldHidden: false }
                    || ArenaHazards.Untargetable(Player, monster)) continue;
                var position = monster.Walk.Position(now);
                if (Dist(origin, position) > radius + LivingCollision.Size(monster)
                    || Player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, position, sight, 1)) continue;
                var state = BlightOn(Player.Area, id, monster, now);
                state.Accrue(monster, now);
                double rate = Math.Max(.25, monster.RecipientDebuffRate);
                state.Add(new(cast, now + duration / rate));
                if (hinder > 0 && slow > 0 && hindered.Add(monster)
                    && monster.Effects[Stat.ImmuneToHinder] == 0 && monster.Effects[Stat.YouCannotBeHindered] == 0)
                {
                    int inflicted = Math.Clamp((int)Math.Round(slow * (1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100);
                    if (inflicted > 0)
                    {
                        state.VaalSlow = inflicted;
                        state.VaalChaosTaken = chaosTaken;
                        state.VaalHinderUntil = now + hinder / rate;
                        ApplyBlightHinderLocked(monster, state, slow, hinder / rate, regeneration, 0, now);
                        monster.PresentationChanged?.Invoke();
                    }
                }
                PresentBlight(Player.Area, id, state);
            }
        }
    }
}
