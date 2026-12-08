using GameServer.Core.Projectiles;

public static partial class Game
{
    public const string VaalFlameblastEffect = "VaalFlameblast";
    static void ScheduleVaalFlameblast(Player player, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, ushort sequence, int castMs, double startedAt, VaalUseReservation vaalUse, Func<bool> current)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        double stageSeconds = Math.Max(TickSeconds, castMs / 1000d);
        double contact = startedAt + stageSeconds
            * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
        ProjectilesFor(player).ScheduleVaalFlameblast(gem, aim, sequence, contact, stageSeconds,
            () => current() && player.ActionInterruptionGeneration == vaalUse.RecoveryGeneration, vaalUse);
    }

    public sealed partial class ProjectileSession
    {
        const int VaalFlameblastBaseRadius = 45;
        const int VaalFlameblastStagesPerBlast = 3;
        const int VaalFlameblastMaximumStages = 15;
        const string VaalFlameblastMarker = "Metadata/Effects/Spells/vaal_skills/flameblast/vaal_flameblast_target.ao";
        const string VaalFlameblastGreater = "Metadata/Effects/Spells/vaal_skills/flameblast/vaal_flameblast_greater.ao";
        const string VaalFlameblastLesser = "Metadata/Effects/Spells/vaal_skills/flameblast/vaal_flameblast_lesser.ao";

        internal bool ScheduleVaalFlameblast((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, double releaseAt, double stageSeconds, Func<bool> current, VaalUseReservation paid)
        {
            if (!Active || !current() || !paid.Executed || stageSeconds <= 0) return false;
            var source = SupportedSkill(Player, gem.Id);
            var sacrifice = new SacrificeUse(Player, gem.Id, gem.Effect, gem.Gem);
            var critical = paid.CriticalRoll ?? CaptureSkillCriticalRoll(Player, gem.Id);
            long spacing = Math.Max(1, ProjectileRuntime.Time(stageSeconds));
            int epoch = Player.ProjectileEpoch;
            var lifetime = CombatLifetime;
            bool CurrentBlast() => Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
                && Player.ProjectileActive(epoch) && Player.PlayerLife > 0 && sacrifice.Current;
            ScheduleContact(ProjectileRuntime.Time(releaseAt), () => current() && CurrentBlast() && SameTriggerSource(source, SupportedSkill(Player, gem.Id)), () =>
            {
                var own = source.Stats;
                var caster = CharacterPlayerStats(Player);
                var area = SkillAreaStats(Player, own, gem.Effect, caster);
                int Size(int stages) => SkillArea.Radius(Math.Max(0,
                    VaalFlameblastBaseRadius + stages * own.GetValueOrDefault(Stat.VaalFlameblastRadiusPlusPerStage)),
                    area.GetValueOrDefault, spell: true);
                int starting = Math.Clamp(caster.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages)
                    + own.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages), 0, VaalFlameblastMaximumStages);
                long start = Runtime.Now;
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
                        ScheduleContact(previous, CurrentBlast,
                            () => Effect(aim.X, aim.Y, VaalFlameblastMarker, duration, radius));
                    }
                    previous = due;
                    ScheduleContact(due, CurrentBlast, () =>
                    {
                        string art = stacks == VaalFlameblastMaximumStages ? VaalFlameblastGreater : VaalFlameblastLesser;
                        Effect(aim.X, aim.Y, art, ProjectileRuntime.Time(.3), radius);
                        if (radius <= 0) return;
                        var (_, hit, ailment) = FlameblastRelease(own, stacks);
                        Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, aim, aim, immediate: true,
                            sequence: sequence, radiusOverride: radius, criticalRoll: critical, sacrifice: sacrifice,
                            triggeredCurrent: CurrentBlast, hitAndAilmentMore: paid.PactDamageMore, spellMore: hit,
                            ailmentMore: ailment, triggeredSpellSource: source, savedVaalPayment: paid));
                    });
                }
            });
            return true;
        }
    }
}
