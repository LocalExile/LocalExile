using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    public const string VaalBlightEffect = "VaalBlight";

    public sealed partial class ProjectileSession
    {
        static readonly int[] VaalBlightWaveRadii = [20, 32, 44];
        const double VaalBlightWaveGap = .3;

        internal bool ScheduleVaalBlight(ushort skill, SupportedGem source, (int X, int Y) aim, double releaseAt,
            Func<bool> current, Func<IReadOnlyDictionary<uint, int>> casterAt, double pact, Func<(int X, int Y)> originAt,
            bool totem = false, Func<bool>? waveCurrent = null)
        {
            if (!Active || !current()) return false;
            int epoch = Player.ProjectileEpoch;
            var lifetime = CombatLifetime;
            long release = Math.Max(Runtime.Now, ProjectileRuntime.Time(releaseAt));
            ScheduleContact(release, () => Active && current()
                && SameTriggerSource(source, SupportedSkill(Player, skill)), () =>
            {
                var own = source.Stats;
                var caster = casterAt();
                int Own(uint key) => own.GetValueOrDefault(key);
                int Caster(uint key) => caster.GetValueOrDefault(key);
                int Get(uint key) => Caster(key) + Own(key);
                const SkillDurationModifiers.Kinds vaal = SkillDurationModifiers.Kinds.Vaal;
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own, vaal);
                double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Caster,
                    key => key == SkillDurationModifiers.IncreasedDuration
                        ? ActorScale.Saturate((long)Own(key) + Own(Stat.BlightSecondarySkillEffectDurationPlusPct)
                            + Caster(Stat.BlightSecondarySkillEffectDurationPlusPct))
                        : Own(key),
                    vaal | SkillDurationModifiers.Kinds.Secondary);
                int maximum = Own(Stat.DisplayMaxBlightStacks);
                if (duration <= 0 || maximum <= 0) return;
                double dps = BlightDamage(Own, caster, duration, pact);
                int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
                int chaosTaken = Own(Stat.HinderEnemyChaosDamageTakenPlusPct) + Caster(Stat.HinderEnemyChaosDamageTakenPlusPct)
                    + Own(Stat.BlightHinderEnemyChaosDamageTakenPlusPct) + Caster(Stat.BlightHinderEnemyChaosDamageTakenPlusPct);
                int regeneration = Own(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct)
                    + Caster(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct);
                var origin = originAt();
                var hindered = new HashSet<SpawnedMonster>();
                long first = Runtime.Now;
                bool WavesCurrent() => Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                    && Player.ProjectileActive(epoch) && Player.PlayerLife > 0
                    && (waveCurrent?.Invoke() ?? true);
                for (int wave = 0; wave < VaalBlightWaveRadii.Length; wave++)
                {
                    int radius = SkillRadius(Player, VaalBlightWaveRadii[wave], own, spell: true, source.Effect, caster);
                    if (radius <= 0) continue;
                    int waveRadius = radius;
                    var cast = new BlightCast(Player, dps, maximum, Spreads: false, ShieldedEnemyChaosMore(key => Own(key) + Caster(key)));
                    long due = first + ProjectileRuntime.Time(wave * VaalBlightWaveGap);
                    ScheduleContact(due, WavesCurrent,
                        () => ReleaseVaalBlightWave(origin, waveRadius, cast, duration, hinder, slow, chaosTaken, regeneration, hindered, Get));
                }
            });
            return true;
        }

        void ReleaseVaalBlightWave((int X, int Y) origin, int radius, BlightCast cast, double duration,
            double hinder, int slow, int chaosTaken, int regeneration, HashSet<SpawnedMonster> hindered, Func<uint, int> get)
        {
            double now = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            // The client's Vaal Blight cast natively draws all three expanding waves (including Astral Projector casts).
            foreach (var (id, monster) in Player.Area.MonstersNear(origin, radius))
            {
                if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, OwnerId: null, WorldHidden: false }
                    || ArenaHazards.Untargetable(Player, monster)) continue;
                var position = monster.Walk.Position(now);
                if (Dist(origin, position) > radius + LivingCollision.Size(monster)
                    || Player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, position, sight, 1)) continue;
                SpreadingRotLocked(monster, Player, get, now);
                var state = BlightOn(Player.Area, id, monster, now);
                state.Accrue(monster, now);
                double rate = Math.Max(.25, monster.RecipientDebuffRate);
                state.Add(new(cast, now + duration / rate), monster);
                if (hinder > 0 && slow > 0 && hindered.Add(monster)
                    && monster.Effects[Stat.ImmuneToHinder] == 0 && monster.Effects[Stat.YouCannotBeHindered] == 0)
                {
                    int inflicted = Math.Clamp((int)Math.Round(slow * (1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100);
                    if (inflicted > 0)
                    {
                        bool active = state.VaalHinderUntil > now;
                        state.VaalSlow = active ? Math.Max(state.VaalSlow, inflicted) : inflicted;
                        state.VaalChaosTaken = active ? Math.Max(state.VaalChaosTaken, chaosTaken) : chaosTaken;
                        state.VaalHinderUntil = Math.Max(state.VaalHinderUntil, now + hinder / rate);
                        ApplyBlightHinderLocked(monster, state, slow, hinder / rate, regeneration, 0, now);
                    }
                }
                PresentBlight(Player.Area, id, state);
            }
        }
    }
}
