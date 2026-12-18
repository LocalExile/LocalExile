using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string VaalStormCallEffect = "VaalStormCall";
    const int VaalStormCallStrikeRadius = 16;
    const int VaalStormCallFinalRadius = 40;

    // Shared Vaal Storm Call release: one marker with periodic strikes at nearby targets and a final large strike.
    // The strike callback resolves the hit through the direct spell pipeline or the totem/trap/mine pipeline.
    static void ReleaseVaalStormCall(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) aim, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster, double damageMore,
        Action<(int X, int Y), int, double> strike, int? artVariation = null)
    {
        if (!session.Active || !current()) return;
        var area = player.Area;
        var stats = source.Stats;
        int Own(uint stat) => stats.GetValueOrDefault(stat);
        bool MarkerCurrent() => session.Active && player.PlayerLife > 0 && ReferenceEquals(player.Area, area)
            && current();
        var kinds = DurationKinds(player, gem.Effect);
        double Duration(uint stat) => SkillDurationModifiers.Seconds(Own(stat), caster.GetValueOrDefault, Own, kinds);
        long lifetime = ProjectileRuntime.Time(Duration(Stat.BaseSkillEffectDuration));
        long interval = Math.Max(1, ProjectileRuntime.Time(Duration(Stat.VaalStormCallBaseDelayMs)));
        var areaStats = SkillAreaStats(player, stats, gem.Effect, caster);
        int small = SkillArea.Radius(VaalStormCallStrikeRadius, areaStats.GetValueOrDefault, spell: true);
        int large = SkillArea.Radius(VaalStormCallFinalRadius, areaStats.GetValueOrDefault, spell: true);
        int variation = artVariation ?? StormCallVariation(player, gem.Id, gem.Effect, gem.Gem, stats);
        string? ArtOf(string key) => Art.Animated(key, variation) ?? Art.Animated(key, 0);
        var loop = ArtOf("storm_call_loop");
        var pulse = ArtOf("storm_call_pulse");
        var smallImpact = ArtOf("storm_call_single_impact");
        var finalImpact = ArtOf("storm_call_impact");
        if (lifetime > 0 && loop is not null)
            session.Effect(aim.X, aim.Y, loop, lifetime, positionedFlags0: EffectObject.FixedRotation);
        if (!MarkerCurrent()) return;

        long expires = session.Runtime.Now + lifetime;
        session.ScheduleContact(expires, MarkerCurrent, () => Strike(aim, large, finalImpact));
        if (Own(Stat.VaalStormCallBaseDelayMs) > 0) ScheduleNext(session.Runtime.Now + interval);

        void ScheduleNext(long next)
        {
            if (next >= expires) return;
            session.ScheduleContact(next, MarkerCurrent, () =>
            {
                double now = ProjectileWorldTime(player);
                var random = AreaRng(player);
                var target = aim;
                int seen = 0;
                foreach (var (id, mob) in area.MonstersNear(aim, large))
                {
                    if (mob is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false,
                        Invulnerable: false, Asleep: false } || MonsterAsleep(player, id))
                        continue;
                    var at = mob.Walk.Position(now);
                    if (Dist(aim, at) <= large && random.Next(++seen) == 0) target = at;
                }
                if (seen > 0)
                {
                    if (pulse is not null) session.Effect(aim.X, aim.Y, pulse, interval);
                    Strike(target, small, smallImpact);
                }
                ScheduleNext(next + interval);
            });
        }

        void Strike((int X, int Y) at, int radius, string? art)
        {
            if (art is not null)
                session.Effect(at.X, at.Y, art, ProjectileRuntime.Time(StormCallImpactArtSeconds), radius,
                    positionedFlags0: EffectObject.FixedRotation);
            strike(at, radius, damageMore);
        }
    }

    public sealed partial class ProjectileSession
    {
        internal bool ScheduleVaalStormCall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, double releaseAt, Func<bool> current, VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;

            var area = Player.Area;
            var source = SupportedSkill(Player, gem.Id);
            int variation = StormCallVariation(Player, gem.Id, gem.Effect, gem.Gem, source.Stats);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            bool MarkerCurrent() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && paid.Epoch == Player.ProjectileEpoch && sacrifice.Current
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id));
            // Initial admission remains action-gated; later strikes follow the paid cast like the direct skill.
            if (!MarkerCurrent()) return false;
            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && MarkerCurrent(), () =>
                ReleaseVaalStormCall(Player, this, gem, source, aim, MarkerCurrent,
                    CharacterPlayerStats(Player), 1, (at, radius, more) =>
                    {
                        var strike = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true,
                            sequence: sequence, radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: MarkerCurrent, hitAndAilmentMore: paid.PactDamageMore * more,
                            scheduledSession: this, triggeredSpellSource: source, savedVaalPayment: paid);
                        if (!strike.IsCompleted) throw new InvalidOperationException("Scheduled Vaal Storm Call strike must not yield.");
                        strike.GetAwaiter().GetResult();
                    }, artVariation: variation));
            return true;
        }
    }
}
