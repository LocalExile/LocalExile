using GameServer.Core.Projectiles;

public static partial class Game
{
    const string VaalIceNovaEffect = "VaalIceNova";

    // Shared Vaal Ice Nova release: expansion rings propagate from each struck target, with the proxy hit callback
    // applying the skill's per-target damage through the totem/trap/mine pipeline.
    static void ReleaseVaalIceNovaCore(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) origin, Func<bool> current, IReadOnlyDictionary<uint, int> caster,
        double damageMore,
        Action<uint, (int X, int Y), int, double, Action<uint>?> hit, int? artVariation = null)
    {
        bool CastCurrent() => session.Active && current();
        if (!CastCurrent()) return;
        var own = source.Stats;
        int maximum = Math.Clamp(own.GetValueOrDefault(Stat.IceNovaNumberOfRepeats), 0, 5);
        int reduced = own.GetValueOrDefault(Stat.IceNovaRadiusPlusPctPerRepeat);
        int variation = artVariation ?? SentSkillStat(player, gem.Id, Stat.SkillArtVariation, gem.Effect)
            ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem),
                own.GetValueOrDefault(Stat.SkillArtVariation));
        var origins = new HashSet<uint>();
        var area = SkillAreaStats(player, own, gem.Effect, caster);
        int GetArea(uint key) => area.GetValueOrDefault(key);
        int baseRadius = own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, VaalIceNovaBaseRadius);
        int Size(int depth) => SkillArea.Radius(baseRadius,
            stat => stat == SkillArea.BaseIncreased
                ? ActorScale.Saturate((long)GetArea(stat) + (long)depth * reduced)
                : GetArea(stat), spell: true);
        Expand(origin, 0, 0);

        void Expand((int X, int Y) at, int depth, uint origin)
        {
            if (!CastCurrent()) return;
            int radius = Size(depth);
            if (radius <= 0) return;
            if (depth > 0 || at != player.Walk.Position(ProjectileWorldTime(player)))
                session.Effect(at.X, at.Y, VaalIceNovaRingArt, ProjectileRuntime.Time(IceNovaRing.Seconds(variation)), radius);
            long started = session.Runtime.Now;
            long duration = Math.Max(1L, ProjectileRuntime.Time(IceNovaRing.Seconds(variation)));
            long ends = started + duration;
            var contacted = new HashSet<uint>();
            Pulse();

            void Pulse()
            {
                double now = ProjectileWorldTime(player);
                double reach = radius * Math.Clamp((session.Runtime.Now - started) / (double)duration, 0, 1);
                foreach (var (id, target) in player.Area.MonstersNear(at, reach))
                {
                    if (id == origin || target is not
                        { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }
                        || Dist(at, target.Walk.Position(now)) > reach || !contacted.Add(id)) continue;
                    Hit(id, target);
                }
                if (session.Runtime.Now < ends)
                    session.ScheduleContact(Math.Min(ends, session.Runtime.Now + ProjectileRuntime.TickQuanta), CastCurrent, Pulse);
            }

            void Hit(uint id, SpawnedMonster target)
            {
                if (!CastCurrent() || !player.Area.Monsters.TryGetValue(id, out var currentTarget)
                    || !ReferenceEquals(currentTarget, target)) return;
                Action<uint>? spread = depth < maximum ? Spread : null;
                hit(id, at, radius, damageMore, spread);
                void Spread(uint hitId)
                {
                    if (!origins.Add(hitId)) return;
                    Expand(target.Walk.Position(ProjectileWorldTime(player)), depth + 1, hitId);
                }
            }
        }
    }

    const int VaalIceNovaBaseRadius = 26;
    const string VaalIceNovaRingArt = "Metadata/Effects/Spells/icenova_02/ice_nova.ao";

    public sealed partial class ProjectileSession
    {
        internal bool ScheduleVaalIceNova((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, double releaseAt, Func<bool> current, VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;
            var source = SupportedSkill(Player, gem.Id);
            int variation = SentSkillStat(Player, gem.Id, Stat.SkillArtVariation, gem.Effect)
                ?? SkillArtBase.Variation(SkillsFor(Player), gem.Effect, WornSkillArt(Player, gem.Gem),
                    source.Stats.GetValueOrDefault(Stat.SkillArtVariation));
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            bool CastCurrent() => Active && Player.PlayerLife > 0 && sacrifice.Current
                && paid.Epoch == Player.ProjectileEpoch && SameTriggerSource(source, SupportedSkill(Player, gem.Id));
            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && CastCurrent(), () =>
            {
                var origin = SpellCentre(Player, gem.Effect, Player.Walk.Position(ProjectileWorldTime(Player)), aim);
                ReleaseVaalIceNovaCore(Player, this, gem, source, origin, CastCurrent,
                    CharacterPlayerStats(Player), 1, (id, at, radius, more, onHit) =>
                    {
                        var hit = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true,
                            sequence: sequence, radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: CastCurrent, hitAndAilmentMore: paid.PactDamageMore * more,
                            scheduledSession: this, triggeredSpellSource: source, savedVaalPayment: paid,
                            singleStrikeTarget: id, contactTargets: [id], onHit: onHit);
                        if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Vaal Ice Nova contact must not yield.");
                        hit.GetAwaiter().GetResult();
                    }, artVariation: variation);
            });
            return true;
        }
    }
}
