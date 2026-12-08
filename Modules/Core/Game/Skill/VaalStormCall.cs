using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string VaalStormCallEffect = "VaalStormCall";

    public sealed partial class ProjectileSession
    {
        const int VaalStormCallStrikeRadius = 16;
        const int VaalStormCallFinalRadius = 40;

        internal bool ScheduleVaalStormCall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, double releaseAt, Func<bool> current, VaalUseReservation paid)
        {
            using var mutation = ProjectileMutation(Player, advance: false);
            if (!Active || !current() || !paid.Executed) return false;

            var area = Player.Area;
            var source = SupportedSkill(Player, gem.Id);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            bool MarkerCurrent() => Active && Player.PlayerLife > 0 && ReferenceEquals(Player.Area, area)
                && paid.Epoch == Player.ProjectileEpoch && sacrifice.Current
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id));

            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && MarkerCurrent(), PlaceMarker);
            return true;

            void PlaceMarker()
            {
                var playerStats = CharacterPlayerStats(Player);
                int Own(uint stat) => source.Stats.GetValueOrDefault(stat);
                var kinds = DurationKinds(Player, gem.Effect);
                double Duration(uint stat) => SkillDurationModifiers.Seconds(Own(stat), playerStats.GetValueOrDefault, Own, kinds);
                long lifetime = ProjectileRuntime.Time(Duration(Stat.BaseSkillEffectDuration));
                long interval = Math.Max(1, ProjectileRuntime.Time(Duration(Stat.VaalStormCallBaseDelayMs)));
                var areaStats = SkillAreaStats(Player, source.Stats, gem.Effect, playerStats);
                int small = SkillArea.Radius(VaalStormCallStrikeRadius, areaStats.GetValueOrDefault, spell: true);
                int large = SkillArea.Radius(VaalStormCallFinalRadius, areaStats.GetValueOrDefault, spell: true);
                int variation = SkillArtVariation(Player, gem.Gem);
                string? ArtOf(string key) => Art.Animated(key, variation) ?? Art.Animated(key, 0);
                var loop = ArtOf("storm_call_loop");
                var pulse = ArtOf("storm_call_pulse");
                var smallImpact = ArtOf("storm_call_single_impact");
                var finalImpact = ArtOf("storm_call_impact");
                if (lifetime > 0 && loop is not null)
                    Effect(aim.X, aim.Y, loop, lifetime, positionedFlags0: EffectObject.FixedRotation);

                long expires = Runtime.Now + lifetime;
                ScheduleContact(expires, MarkerCurrent, () => Strike(aim, large, finalImpact));
                if (Own(Stat.VaalStormCallBaseDelayMs) > 0) ScheduleNext(Runtime.Now + interval);

                void ScheduleNext(long next)
                {
                    if (next >= expires) return;
                    ScheduleContact(next, MarkerCurrent, () =>
                    {
                        double now = ProjectileWorldTime(Player);
                        var random = AreaRng(Player);
                        var target = aim;
                        int seen = 0;
                        foreach (var (id, mob) in area.MonstersNear(aim, large))
                        {
                            if (mob is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false,
                                Invulnerable: false, Asleep: false } || MonsterAsleep(Player, id))
                                continue;
                            var at = mob.Walk.Position(now);
                            if (Dist(aim, at) <= large && random.Next(++seen) == 0) target = at;
                        }
                        if (seen > 0)
                        {
                            if (pulse is not null) Effect(aim.X, aim.Y, pulse, interval);
                            Strike(target, small, smallImpact);
                        }
                        ScheduleNext(next + interval);
                    });
                }

                void Strike((int X, int Y) at, int radius, string? art)
                {
                    if (art is not null)
                        Effect(at.X, at.Y, art, ProjectileRuntime.Time(StormCallImpactArtSeconds), radius,
                            positionedFlags0: EffectObject.FixedRotation);
                    var strike = AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true, sequence: sequence,
                        radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: MarkerCurrent,
                        hitAndAilmentMore: paid.PactDamageMore, scheduledSession: this,
                        triggeredSpellSource: source, savedVaalPayment: paid);
                    if (!strike.IsCompleted) throw new InvalidOperationException("Scheduled Vaal Storm Call strike must not yield.");
                    strike.GetAwaiter().GetResult();
                }
            }
        }
    }
}
