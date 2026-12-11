using GameServer.Core.Projectiles;

public static partial class Game
{
    const string VaalIceNovaEffect = "VaalIceNova";

    public sealed partial class ProjectileSession
    {
        const int VaalIceNovaBaseRadius = 26;
        const string VaalIceNovaRingArt = "Metadata/Effects/Spells/icenova_02/ice_nova.ao";

        internal bool ScheduleVaalIceNova((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            ushort sequence, double releaseAt, Func<bool> current, VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;
            var source = SupportedSkill(Player, gem.Id);
            var own = source.Stats;
            int maximum = Math.Clamp(own.GetValueOrDefault(Stat.IceNovaNumberOfRepeats), 0, 5);
            int reduced = own.GetValueOrDefault(Stat.IceNovaRadiusPlusPctPerRepeat);
            int variation = SkillArtVariation(Player, gem.Gem);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            var origins = new HashSet<uint>();
            bool CastCurrent() => Active && Player.PlayerLife > 0 && sacrifice.Current
                && paid.Epoch == Player.ProjectileEpoch && SameTriggerSource(source, SupportedSkill(Player, gem.Id));

            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && CastCurrent(), () =>
            {
                var area = SkillAreaStats(Player, own, gem.Effect);
                int baseRadius = own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, VaalIceNovaBaseRadius);
                int Size(int depth) => SkillArea.Radius(baseRadius,
                    stat => stat == SkillArea.BaseIncreased
                        ? ActorScale.Saturate((long)area.GetValueOrDefault(stat) + (long)depth * reduced)
                        : area.GetValueOrDefault(stat), spell: true);
                Expand(Player.Walk.Position(ProjectileWorldTime(Player)), 0, 0);

                void Expand((int X, int Y) at, int depth, uint origin)
                {
                    int radius = Size(depth);
                    if (radius <= 0) return;
                    if (depth > 0)
                        Effect(at.X, at.Y, VaalIceNovaRingArt, ProjectileRuntime.Time(IceNovaRing.Seconds(variation)), radius);
                    long started = Runtime.Now;
                    double now = ProjectileWorldTime(Player);
                    foreach (var (id, target) in Player.Area.MonstersNear(at, radius))
                    {
                        if (id == origin || target is not
                            { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }) continue;
                        double distance = Dist(at, target.Walk.Position(now));
                        if (distance > radius) continue;
                        long reaches = started + ProjectileRuntime.Time(IceNovaRing.Reach(distance, radius, variation));
                        ScheduleContact(reaches, CastCurrent, () => Hit(id, target));
                    }

                    void Hit(uint id, SpawnedMonster target)
                    {
                        if (!Player.Area.Monsters.TryGetValue(id, out var currentTarget)
                            || !ReferenceEquals(currentTarget, target)) return;
                        var hit = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true,
                            sequence: sequence, radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: CastCurrent, hitAndAilmentMore: paid.PactDamageMore, scheduledSession: this,
                            triggeredSpellSource: source, savedVaalPayment: paid, singleStrikeTarget: id,
                            contactTargets: [id], onHit: depth < maximum ? Spread : null);
                        if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Vaal Ice Nova contact must not yield.");
                        hit.GetAwaiter().GetResult();

                        void Spread(uint hitId)
                        {
                            if (!origins.Add(hitId)) return;
                            Expand(target.Walk.Position(ProjectileWorldTime(Player)), depth + 1, hitId);
                        }
                    }
                }
            });
            return true;
        }
    }
}
