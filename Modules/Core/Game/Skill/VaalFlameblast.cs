using GameServer.Core.Projectiles;

public static partial class Game
{
    const int MercenaryVaalFlameblastEffect = 3109;
    public const string VaalFlameblastEffect = "VaalFlameblast";
    internal const int VaalFlameblastBaseRadius = 45;
    internal const int VaalFlameblastStagesPerBlast = 3;
    internal const int VaalFlameblastMaximumStages = 15;
    internal const string VaalFlameblastMarker = "Metadata/Effects/Spells/vaal_skills/flameblast/vaal_flameblast_target.ao";
    internal const string VaalFlameblastGreater = "Metadata/Effects/Spells/vaal_skills/flameblast/vaal_flameblast_greater.ao";
    internal const string VaalFlameblastLesser = "Metadata/Effects/Spells/vaal_skills/flameblast/vaal_flameblast_lesser.ao";

    static void ScheduleVaalFlameblast(Player player, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, ushort sequence, int castMs, double startedAt, VaalUseReservation vaalUse, Func<bool> current)
    {
        double spellAreaRelease = Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
        using var mutation = ProjectileMutation(player, advance: false);
        double stageSeconds = Math.Max(TickSeconds, castMs / 1000d);
        double contact = startedAt + stageSeconds * spellAreaRelease;
        ProjectilesFor(player).ScheduleVaalFlameblast(gem, aim, sequence, contact, stageSeconds,
            () => current() && player.ActionInterruptionGeneration == vaalUse.RecoveryGeneration, vaalUse);
    }

    // Shared Vaal Flameblast release: automatic stages release a blast every three stages up to fifteen.
    static void ReleaseVaalFlameblast(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) aim, double stageSeconds, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster,
        Action<(int X, int Y), int, double, double> hit)
    {
        if (!session.Active || !current() || stageSeconds <= 0) return;
        var own = source.Stats;
        var area = SkillAreaStats(player, own, gem.Effect, caster);
        int Size(int stages) => SkillArea.Radius(Math.Max(0,
            VaalFlameblastBaseRadius + stages * own.GetValueOrDefault(Stat.VaalFlameblastRadiusPlusPerStage)),
            area.GetValueOrDefault, spell: true);
        int starting = Math.Clamp(caster.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages)
            + own.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages), 0, VaalFlameblastMaximumStages);
        long spacing = Math.Max(1, ProjectileRuntime.Time(stageSeconds));
        long start = session.Runtime.Now;
        long previous = start;
        for (int stage = VaalFlameblastStagesPerBlast; stage <= VaalFlameblastMaximumStages;
            stage += VaalFlameblastStagesPerBlast)
        {
            int stacks = stage;
            int radius = Size(stacks);
            long due = start + Math.Max(0, stacks - starting) * spacing;
            if (due > previous)
            {
                long duration = due - previous;
                session.ScheduleContact(previous, current,
                    () => session.Effect(aim.X, aim.Y, VaalFlameblastMarker, duration, radius));
            }
            previous = due;
            session.ScheduleContact(due, current, () =>
            {
                string art = stacks == VaalFlameblastMaximumStages ? VaalFlameblastGreater : VaalFlameblastLesser;
                session.Effect(aim.X, aim.Y, art, ProjectileRuntime.Time(.3), radius);
                if (radius <= 0) return;
                var (_, hitMore, ailmentMore) = FlameblastRelease(own, stacks);
                hit(aim, radius, hitMore, ailmentMore);
            });
        }
    }

    public sealed partial class ProjectileSession
    {
        internal bool ScheduleVaalFlameblast((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, double releaseAt, double stageSeconds, Func<bool> current, VaalUseReservation paid)
        {
            if (!Active || !current() || !paid.Executed || stageSeconds <= 0) return false;
            var source = SupportedSkill(Player, gem.Id);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            var epoch = Player.ProjectileEpoch;
            var lifetime = CombatLifetime;
            bool CurrentBlast() => Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                && Player.ProjectileActive(epoch) && Player.PlayerLife > 0 && sacrifice.Current;
            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && CurrentBlast()
                && SameTriggerSource(source, SupportedSkill(Player, gem.Id)), () =>
            {
                ReleaseVaalFlameblast(Player, this, gem, source, aim, stageSeconds, CurrentBlast,
                    CharacterPlayerStats(Player), (at, radius, hitMore, ailmentMore) =>
                    {
                        Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, at, at, immediate: true,
                            sequence: sequence, radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: CurrentBlast, hitAndAilmentMore: paid.PactDamageMore,
                            spellMore: hitMore, ailmentMore: ailmentMore,
                            triggeredSpellSource: source, savedVaalPayment: paid));
                    });
            });
            return true;
        }

        internal void ReleaseMercenaryVaalFlameblast(uint id, SpawnedMonster source, MonsterAttack attack,
            (int X, int Y) aim, ushort sequence, double stageSeconds)
        {
            var own = GolemData.Skill(SkillsFor(Player), MercenaryVaalFlameblastEffect, source.Level).Stats;
            var area = Player.Area;
            var lifetime = CombatLifetime;
            double areaScale = source.Effects.AreaScaleFactor > 0 ? source.Effects.AreaScaleFactor : 1;
            bool Current() => Active && ReferenceEquals(CombatLifetime, lifetime) && ReferenceEquals(Player.Area, area)
                && MonsterAreaAlive(area, id, source) && source.Hostile;
            long spacing = Math.Max(1, ProjectileRuntime.Time(Math.Max(TickSeconds, stageSeconds)));
            System.Diagnostics.Debug.Assert(own.GetValueOrDefault(Stat.VaalFlameblastRadiusPlusPerStage) < 0);
            ScheduleVaalFlameblastStages(aim, spacing, 0, Current, own.GetValueOrDefault, own, (stacks, radius) =>
            {
                var (_, hit, ailment) = FlameblastRelease(own, stacks);
                var explosion = attack with { Damage = attack.Damage.Scale(hit),
                    DamagingAilmentFactor = attack.DamagingAilmentFactor * (hit > 0 ? ailment / hit : 1) };
                var peers = AreaPlayers(Player).Where(peer => !peer.Paused && peer.PlayerLife > 0).ToArray();
                Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, source,
                    explosion, aim, radius * areaScale, sequence, current: Current))));
            }, areaScale);
        }

        void ScheduleVaalFlameblastStages((int X, int Y) aim, long spacing, int starting, Func<bool> current,
            Func<uint, int> area, IReadOnlyDictionary<uint, int> own, Action<int, int> hit, double artScale = 1)
        {
            long start = Runtime.Now;
            long previous = start;
            for (int stacks = VaalFlameblastStagesPerBlast; stacks <= VaalFlameblastMaximumStages;
                stacks += VaalFlameblastStagesPerBlast)
            {
                int stage = stacks;
                int radius = SkillArea.Radius(Math.Max(0,
                    VaalFlameblastBaseRadius + stage * own.GetValueOrDefault(Stat.VaalFlameblastRadiusPlusPerStage)),
                    area, spell: true);
                long due = start + Math.Max(0, stage - starting) * spacing;
                if (due > previous)
                {
                    long duration = due - previous;
                    ScheduleContact(previous, current,
                        () => Effect(aim.X, aim.Y, VaalFlameblastMarker, duration, radius * artScale));
                }
                previous = due;
                ScheduleContact(due, current, () =>
                {
                    string art = stage == VaalFlameblastMaximumStages ? VaalFlameblastGreater : VaalFlameblastLesser;
                    Effect(aim.X, aim.Y, art, ProjectileRuntime.Time(.3), radius * artScale);
                    if (radius > 0) hit(stage, radius);
                });
            }
        }
    }
}
