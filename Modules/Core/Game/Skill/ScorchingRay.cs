using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort ScorchingRayBuffRow = 762;
    public const double RayBaseLength = 60;
    const double RayHalfWidth = 3;

    sealed class ScorchingRayArea
    {
        public readonly Dictionary<Player, PlayerRayBeam> Beams = [];
        public readonly Dictionary<TotemState.Totem, TotemRayBeam> TotemBeams = [];
        public readonly Dictionary<uint, SpawnedMonster> Targets = [];
        public readonly List<KeyValuePair<uint, SpawnedMonster>> Pending = [];
    }

    class RayBeam(double angle)
    {
        public double Angle = angle;
        public double Length, Dps, Duration, ExtraStage;
        public int Pulse, Maximum, Exposure;
    }

    sealed class PlayerRayBeam(Player caster, AimedPulseChannel channel, int action, double angle, double now) : RayBeam(angle)
    {
        public readonly Player Caster = caster;
        public readonly AimedPulseChannel Channel = channel;
        public readonly int Action = action, Interruption = caster.ActionInterruptionGeneration;
        public double UpdatedAt = now, TurnSpeed;
    }

    sealed class TotemRayBeam(Player caster, double angle) : RayBeam(angle)
    {
        public int CastInterruption;
        public readonly Player Caster = caster;
    }

    readonly record struct RaySource(Player Caster, uint TotemId = 0);

    sealed class RayBurn(double now)
    {
        public readonly Dictionary<RaySource, RayMark> Marks = [];
        public double Cursor = now;
        public PendingDotDamage Damage;
        public uint ShownSource;
        public int ShownStages;

        public void Accrue(SpawnedMonster target, double now)
        {
            if (now <= Cursor) return;
            Dictionary<Player, double> perCaster = [];
            while (Cursor < now && Marks.Count > 0)
            {
                perCaster.Clear();
                Player? caster = null;
                double end = now, best = 0;
                foreach (var (source, mark) in Marks)
                {
                    if (mark.Until <= Cursor) continue;
                    end = Math.Min(end, mark.Until);
                    perCaster[source.Caster] = Math.Max(perCaster.GetValueOrDefault(source.Caster), mark.Dps);
                    if (mark.Dps <= best) continue;
                    best = mark.Dps;
                    caster = source.Caster;
                }
                if (best > 0)
                    Damage.Add(perCaster.Values.Sum() * (end - Cursor)
                        * MonsterDotTakenOver(target, DamageType.Fire, Cursor, end, Cursor), caster, end);
                Cursor = end;
            }
            Cursor = now;
            foreach (var (caster, mark) in Marks)
                if (mark.Until <= now) Marks.Remove(caster);
        }
    }

    sealed class RayMark
    {
        public RayBeam? Beam;
        public int Pulse, Stages;
        public double Until, Dps;
    }

    static readonly RuleTable<GameArea, ScorchingRayArea> ScorchingRayAreas = new();
    static readonly RuleTable<SpawnedMonster, RayBurn> ScorchingRayBurns = new();

    static bool IsScorchingRay(string? effect) => effect is "ScorchingRay" or "ScorchingRayAltX" or "ScorchingRayAltY"
        or "ScorchingRayDivineUnique";

    internal static bool HasScorchingRayDamage(GameArea area) =>
        ScorchingRayAreas.TryGetValue(area, out var rays) && rays.Targets.Count != 0;

    static double ScorchingRayDps(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> stats, double duration, double elapsed, double pact)
    {
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.FireDamagePlusPct) + Get(Stat.ElementalDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.FireDamageOverTimePlusPct) + Get(Stat.BurnDamagePlusPct)
            + Get(Stat.FireBeamDamagePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        double more = DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal));
        if (Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            increased += DamageStats.SpellIncrease(Get);
            more *= PlayerHitDamage.SpellDamageMore(playerStats.GetValueOrDefault, DamageTypeHistory.Fire);
        }
        foreach (uint key in SearingBondDamageMore)
            more *= Math.Max(0, 1 + own.GetValueOrDefault(key) / 100d);
        more *= pact * FocusedChannelMore(elapsed, Get(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));
        double multiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d);
        double dps = own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute) / 60d
            * Math.Max(0, 1 + increased / 100d) * more * multiplier
            * Game.SupportedDotMore(DamageType.Fire, Get, lifetap: false);
        return new SkillDamageContext(SkillHitKind.Spell, stats).OverTime(new(DamageType.Fire, dps, duration),
            channellingSpellModifiers: Get(Stat.SpellDamageModifiersApplyToSkillDot) != 0).DamagePerSecond;
    }

    static double ScorchingRaySupportFactor(Player player, double now, IReadOnlyDictionary<uint, int> caster,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> stats)
    {
        double more = FireDotSupportFactor(player, now, own);
        int surge = own.GetValueOrDefault(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge);
        if (surge != 0 && stats.GetValueOrDefault(Stat.SpellDamageModifiersApplyToSkillDot) != 0
            && (caster.GetValueOrDefault(Stat.HasArcaneSurge) != 0
                || SkillDynamic.RecordBool(SkillDynamicKey.ArcaneSurge, ArcaneSurgeActive(player, now))))
            more *= Math.Max(0, 1 + surge / 100d);
        return more;
    }

    static void PayScorchingRayPulse(Player player, AimedPulseChannel channel, int effect, int action,
        double interval, double elapsed, double pact)
    {
        var own = SupportedSkill(player, channel.Skill).Stats;
        var playerStats = CharacterPlayerStats(player);
        var stats = MergeSkillStats(playerStats, own);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            playerStats.GetValueOrDefault, own.GetValueOrDefault);
        double dps = ScorchingRayDps(playerStats, own, stats, duration, elapsed, pact);
        int exposure = own.GetValueOrDefault(Stat.BaseFireDamageResistancePct);
        double unmodified = SkillsFor(player).CastMs(effect) / 1000d;

        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            if (!ChannelCurrent(player, channel.Skill, action, channel.Generation) || PlayerActionBlocked(player, now, now))
                return;
            dps *= ScorchingRaySupportFactor(player, now, playerStats, own, stats);
            var area = ScorchingRayAreas.GetOrCreateValue(player.Area);
            if (!area.Beams.TryGetValue(player, out var beam) || !ReferenceEquals(beam.Channel, channel))
            {
                var direction = channel.DirectionFrom(player.Walk.Position(now));
                area.Beams[player] = beam = new(player, channel, action, Math.Atan2(direction.Y, direction.X), now);
            }

            beam.Pulse++;
            beam.Length = RayBaseLength * Math.Max(0, 1 + Get(Stat.FireBeamLengthPlusPct) / 100d);
            beam.TurnSpeed = Math.Tau * Math.Clamp(unmodified / interval, 0, 2.5)
                * Math.Max(0, 1 + Get(Stat.FireBeamRotationSpeedPlusPct) / 100d);
            beam.Dps = dps;
            beam.Duration = duration;
            beam.Maximum = Math.Max(1, own.GetValueOrDefault(Stat.DisplayMaxFireBeamStacks));
            beam.ExtraStage = Math.Max(0, 1 + own.GetValueOrDefault(Stat.FireBeamAdditionalStackDamagePlusPctFinal) / 100d);
            beam.Exposure = exposure < 0 ? InflictedExposure(Get, DamageType.Fire, exposure) : 0;
            AdvanceRayBeam(area, beam, now, paidPulse: true);
        }
    }

    internal static void AdvanceScorchingRays(GameArea area)
    {
        if (!ScorchingRayAreas.TryGetValue(area, out var rays)) return;
        foreach (var (player, beam) in rays.Beams)
        {
            if (!ReferenceEquals(player.Area, area) || beam.Interruption != player.ActionInterruptionGeneration
                || !ChannelCurrent(player, beam.Channel.Skill, beam.Action, beam.Channel.Generation))
            {
                rays.Beams.Remove(player);
                continue;
            }
            if (player.Paused || PlayerActionBlocked(player, area.Time, area.Time)) continue;
            AdvanceRayBeam(rays, beam, area.Time);
        }
        foreach (var (totem, beam) in rays.TotemBeams)
        {
            var player = beam.Caster;
            if (!ReferenceEquals(player.Area, area) || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !totem.Alive(area.Time) || beam.CastInterruption != totem.CastInterruption)
            {
                rays.TotemBeams.Remove(totem);
                continue;
            }
            if (!player.Paused)
                AdvanceRayContacts(rays, beam, new(player, totem.Id), totem.At, area.Time);
        }
    }

    static void AdvanceRayBeam(ScorchingRayArea area, PlayerRayBeam beam, double now, bool paidPulse = false)
    {
        // Reaching the maximum stage can inflict Exposure even if the ray cannot deal fire damage.
        if (beam.Length <= 0 || beam.Duration <= 0 || (beam.Dps <= 0 && beam.Exposure >= 0)) return;
        var player = beam.Caster;
        var origin = player.Walk.Position(now);
        var direction = beam.Channel.DirectionFrom(origin);
        double desired = Math.Atan2(direction.Y, direction.X);
        double turn = Math.IEEERemainder(desired - beam.Angle, Math.Tau);
        double limit = beam.TurnSpeed * Math.Max(0, now - beam.UpdatedAt);
        beam.Angle += Math.Clamp(turn, -limit, limit);
        beam.UpdatedAt = Math.Max(beam.UpdatedAt, now);
        AdvanceRayContacts(area, beam, new(player), origin, now, paidPulse);
    }

    static void AdvanceRayContacts(ScorchingRayArea area, RayBeam beam, RaySource source,
        (int X, int Y) origin, double now, bool paidPulse = false)
    {
        var player = source.Caster;
        var (sin, cos) = Math.SinCos(beam.Angle);
        var middle = (origin.X + cos * beam.Length / 2, origin.Y + sin * beam.Length / 2);
        foreach (var (id, target) in player.Area.MonstersNear(middle, beam.Length / 2 + RayHalfWidth))
        {
            if (target is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, OwnerId: null, WorldHidden: false }
                || ArenaHazards.Untargetable(player, target) || target.Effects[Stat.BaseCannotBeDamaged] != 0) continue;
            var at = target.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            double along = dx * cos + dy * sin;
            int body = Math.Max(0, LivingCollision.Size(target));
            if (along < 0 || along > beam.Length + body || Math.Abs(dx * sin - dy * cos) > RayHalfWidth + body) continue;
            if (player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, at, sight, 1)) continue;

            area.Targets[id] = target;
            var burn = ScorchingRayBurns.GetValue(target, _ => new(now));
            burn.Accrue(target, now);
            if (!burn.Marks.TryGetValue(source, out var mark))
                burn.Marks[source] = mark = new();
            if (mark.Until <= now) mark.Stages = 0;
            if (mark.Stages == 0 || paidPulse && (!ReferenceEquals(mark.Beam, beam) || mark.Pulse != beam.Pulse))
            {
                mark.Beam = beam;
                mark.Pulse = beam.Pulse;
                mark.Stages = Math.Min(beam.Maximum, mark.Stages + 1);
                if (mark.Stages == beam.Maximum && beam.Exposure < 0 && target.Effects[Stat.ImmuneToExposure] == 0)
                    Expose(target, 0, beam.Exposure, now);
                if (ServerTrace.Skills)
                    Console.WriteLine($"[gateway] Scorching Ray stage target 0x{id:x} stages={mark.Stages} pulse={beam.Pulse} now={now:F3}");
            }
            mark.Dps = beam.Dps * (1 + (mark.Stages - 1) * beam.ExtraStage);
            mark.Until = now + beam.Duration / Math.Max(.25, target.RecipientDebuffRate);
            PresentScorchingRay(player.Area, id, burn, now);
        }
    }

    static void PresentScorchingRay(GameArea area, uint id, RayBurn burn, double now, bool living = true)
    {
        int stages = 0;
        uint source = 0;
        if (living)
            foreach (var (key, mark) in burn.Marks)
                if (mark.Until > now && mark.Stages > stages)
                    (stages, source) = (mark.Stages, key.Caster.Id);

        if (stages == burn.ShownStages && source == burn.ShownSource) return;
        if (burn.ShownStages != 0 && burn.ShownSource != source)
            area.Buffs.Clear(id, ScorchingRayBuffRow, burn.ShownSource);
        if (stages > 0)
            area.Buffs.Set(id, new(ScorchingRayBuffRow, source, Stacks: (ushort)stages, KeepInstance: true));
        (burn.ShownStages, burn.ShownSource) = (stages, source);
    }

    static void RetimeScorchingRay(SpawnedMonster target, double now, double oldRate, double rate)
    {
        if (!ScorchingRayBurns.TryGetValue(target, out var burn)) return;
        burn.Accrue(target, now);
        double scale = Math.Max(.25, oldRate) / Math.Max(.25, rate);
        foreach (var mark in burn.Marks.Values)
            if (mark.Until > now) mark.Until = now + (mark.Until - now) * scale;
    }
}
