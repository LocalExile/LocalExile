using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string QueensDemandEffect = "QueensDemand";
    const string FlamesOfJudgement = "AtziriUniqueStaffFlameblast";
    const string StormOfJudgement = "AtziriUniqueStaffStormCall";
    const int StormMarkerRadius = 20, StormMarkerSpread = 60;

    static bool IsJudgementPayload(string? effect) => effect is FlamesOfJudgement or StormOfJudgement;

    sealed class QueenAlternation(WornGrantedSkills.Grant grant)
    {
        public readonly WornGrantedSkills.Grant Grant = grant;
        public bool StormNext;
    }
    static readonly RuleTable<Player, QueenAlternation> QueensDemandState = new();

    static bool ScheduleQueensDemand(Player player, ushort id, (int X, int Y) aim, int castMs, double start,
        int interruption, Func<bool> actionCurrent)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        var parent = SupportedSkill(player, id);
        if (parent.WornGrant is not { EffectId: QueensDemandEffect } grant) return false;
        var session = ProjectilesFor(player);
        var lifetime = CombatLifetime;
        bool Current() => session.Active && CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime)
            && PlayerStateAllowsAction(player) && player.ActionInterruptionGeneration == interruption && actionCurrent()
            && SameTriggerSource(parent, SupportedSkill(player, id));
        if (!Current()) return false;
        double seconds = castMs / 1000d;
        double release = Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
        int repeats = SpellRepeats(player, id, parent.Effect);
        int seals = UnleashSeals(player, id, parent, ProjectileWorldTime(player), spend: true);
        double sealMore = Math.Max(0, 1 + GolemStat(parent.Stats, Stat.SupportSpellRapidFireRepeatUseDamagePlusPctFinal) / 100d);
        for (int i = 0; i <= repeats + seals; i++)
        {
            double offset = Math.Min(i, seals) * .1 + Math.Max(0, i - seals);
            double more = i > 0 && i <= seals ? sealMore : 1;
            session.ScheduleContact(ProjectileRuntime.Time(start + seconds * (release + offset)), Current,
                () => ReleaseQueensDemand(player, session, grant, aim, more));
        }
        return true;
    }

    static void ReleaseQueensDemand(Player player, ProjectileSession session, WornGrantedSkills.Grant parent,
        (int X, int Y) aim, double more)
    {
        if (!QueensDemandState.TryGetValue(player, out var state) || state.Grant != parent)
            QueensDemandState.AddOrUpdate(player, state = new(parent));
        string effect = state.StormNext ? StormOfJudgement : FlamesOfJudgement;
        var child = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
            && s.WornGrant is { } grant && grant.Host == parent.Host && grant.EffectId == effect);
        if (child is null || GemSkillInstanceDisabled(player, child.Effect, child.Id, triggered: true) is not null
            || CooldownForSkill(player, child.Id) is not { } plan) return;
        var source = SupportedSkill(player, child.Id);
        if (!source.RequirementsMet || source.WornGrant != child.WornGrant) return;
        double now = ProjectileWorldTime(player);
        int key = CooldownKey(player, child.Effect, child.Id);
        var cooldown = CooldownStateLocked(player, key, plan, now);
        if (!cooldown.Ready) return;
        bool preventsCooldown = CooldownResetTriggered(player, child.Effect, child.Id, AreaRng(player));
        if (!preventsCooldown && !cooldown.TryUse(now, plan)) return;
        state.StormNext = !state.StormNext;
        player.CooldownSources[child.Effect] = child.Id;
        player.SkillReadyAt[key] = now + cooldown.RemainingSeconds;
        if (preventsCooldown) cooldown.SynchronizeNativeReset(child.Id, plan.BaseMilliseconds);
        else cooldown.ConfirmNativeUse(cooldown.UseVersion, child.Id, synchronizeProgress: true);
        session.Enqueue(() => SendNativeCooldownRefresh(player));

        var stats = CharacterPlayerStats(player);
        double delay = SkillDurationModifiers.Seconds(source.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            stats.GetValueOrDefault, source.Stats.GetValueOrDefault, DurationKinds(player, child.Effect));
        if (delay <= 0) return;
        var critical = CaptureSkillCriticalRoll(player, child.Id);
        var gem = (child.Id, child.Effect, child.Name, child.Level, child.Quality, child.Gem);
        var origins = HasActiveTriggerbots(player) ? TriggerbotPositions(player, now) : [];
        if (origins.Count == 0) origins = [player.Walk.Position(now)];
        ushort sequence = NextLockstepSequence(player);
        if (!player.Connection.LockstepClient) sequence &= 0x7fff;
        bool Current() => session.Active && CurrentGameWork && !player.Closed && !player.LeavingArea
            && player.PendingTransfer is null && !player.Paused && !InTown(player) && player.PlayerLife > 0
            && SameTriggerSource(source, SupportedSkill(player, child.Id));

        bool storm = effect == StormOfJudgement;
        int radius = SkillRadius(player, storm ? StormMarkerRadius : FlameJudgementRadius(player, source, child.Id, delay),
            source.Stats, spell: true, child.Effect, stats);
        int spread = storm ? SkillRadius(player, StormMarkerSpread, source.Stats, spell: true, child.Effect, stats) : 0;
        foreach (var origin in origins)
        {
            var points = storm ? StormJudgementPoints(player, source, aim, spread) : [origin, aim];
            session.ScheduleJudgement(storm, points, aim, radius, now, delay, Current, Hit);
            if (ServerTrace.Skills)
                Console.WriteLine($"[gateway] Queen's Demand triggered {child.Name}, {points.Length} markers, radius {radius}, delay {delay:0.###}");
        }

        void Hit((int X, int Y) centre)
        {
            var hit = AreaSkillHitForUse(null, player, child.Id, gem, centre, centre, immediate: true, sequence: sequence,
                melee: false, criticalRoll: critical, radiusOverride: radius, triggeredCurrent: Current,
                nearbyOnly: true, triggeredSpellSource: source, scheduledSession: session, hitAndAilmentMore: more);
            if (!hit.IsCompleted) throw new InvalidOperationException("A Judgement marker contact must not yield.");
            hit.GetAwaiter().GetResult();
        }
    }

    static int FlameJudgementRadius(Player player, SupportedGem source, ushort id, double duration)
    {
        // Approximate stage growth pending a capture of the staff's native fire marker radius.
        const int InitialRadius = 2, RadiusPerStage = 3;
        const double StageSeconds = .2;
        var timing = SpellTimingFor(player, source.Effect, id);
        double castRate = timing is { DurationMilliseconds: > 0 } cast
            ? SkillsFor(player).CastMs(source.Effect) / (double)cast.DurationMilliseconds : 1;
        return InitialRadius + RadiusPerStage * (int)Math.Clamp(Math.Floor(duration * castRate / StageSeconds), 0, 100);
    }

    static (int X, int Y)[] StormJudgementPoints(Player player, SupportedGem source, (int X, int Y) aim, int spread)
    {
        int total = Math.Clamp(source.Stats.GetValueOrDefault(Stat.AtziriUniqueStaffStormCallNumberOfMarkersToPlace), 0, 64);
        if (total == 0) return [];
        var points = new List<(int X, int Y)>(total);
        var sight = player.Layout.Sight;
        if (player.Layout.WalkableFor(aim.X, aim.Y, 0)) points.Add(aim);
        var rng = AreaRng(player);
        double band = spread / 2d;
        // The first marker is at the aim. Later ones alternate between the inner and outer halves of the spread.
        for (int i = 1; i < total; i++)
        {
            for (int retry = 0; retry <= 8; retry++)
            {
                double angle = rng.NextDouble() * Math.Tau;
                double distance = band * (Math.Sqrt(rng.NextDouble()) + (i % 2 == 0 ? 1 : 0));
                var at = (X: aim.X + (int)(Math.Cos(angle) * distance), Y: aim.Y + (int)(Math.Sin(angle) * distance));
                if (!player.Layout.WalkableFor(at.X, at.Y, 0)
                    || sight is not null && ClientPathfinder.LineBelow(aim, at, sight, 1)) continue;
                points.Add(at);
                break;
            }
        }
        return [.. points];
    }

    public sealed partial class ProjectileSession
    {
        const string FireMarkerArt = "Metadata/Effects/Spells/monsters_effects/flameblast/flameblast_target.ao";
        const string FireImpactArt = "Metadata/Effects/Spells/monsters_effects/flameblast/flameblast_explode_large.ao";
        const string StormMarkerArt = "Metadata/Effects/Spells/storm_call_atziri/atz_stormcall_idle.ao";
        const string StormImpactArt = "Metadata/Effects/Spells/storm_call_atziri/stormcall_impact.ao";

        Dictionary<uint, Visual>? judgementVisuals;

        internal void ScheduleJudgement(bool storm, (int X, int Y)[] points, (int X, int Y) aim, int radius, double now, double delay,
            Func<bool> current, Action<(int X, int Y)> hit)
        {
            string marker = storm ? StormMarkerArt : FireMarkerArt;
            string impact = storm ? StormImpactArt : FireImpactArt;
            for (int i = 0; i < points.Length; i++)
            {
                var at = points[i];
                // Storm Call places a marker every 80 ms and counts its duration from the first placement.
                double placeAt = storm ? now + .01 + .08 * i : now;
                double strikeAt = storm ? Math.Max(placeAt + .01, now + .01 + delay - Dist(aim, at) * .006) : now + delay;
                ScheduleContact(ProjectileRuntime.Time(placeAt), current, () =>
                {
                    uint armed = CreateJudgementVisual(at, marker, radius, current);
                    ScheduleContact(ProjectileRuntime.Time(strikeAt), () => true, () =>
                    {
                        RemoveJudgementVisual(armed);
                        if (!current()) return;
                        uint id = CreateJudgementVisual(at, impact, radius, current);
                        ScheduleContact(Runtime.Now + ProjectileRuntime.Time(1.5), () => true, () => RemoveJudgementVisual(id));
                        hit(at);
                    });
                });
            }
        }

        uint CreateJudgementVisual((int X, int Y) at, string art, int radius, Func<bool> current)
        {
            uint id = Player.TakeObjectId();
            var visual = new Visual(id, default);
            (judgementVisuals ??= []).Add(id, visual);
            Player.TrackProjectileObject(id);
            var effect = new EffectObject(at.X, at.Y, art) { Flags0 = EffectObject.FixedRotation, Scale = AreaArtScale(radius, art) };
            Create(id, () =>
            {
                if (visual.Ended || !current()) return null;
                visual.Created = true;
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true, log: $"Judgement effect {art} at {at}");
            return id;
        }

        void RemoveJudgementVisual(uint id)
        {
            if (judgementVisuals is null || !judgementVisuals.Remove(id, out var visual)) return;
            visual.Ended = true;
            WorldRecords(id, () => Player.UntrackProjectileObject(id) && visual.Created
                ? [InstanceProtocol.RemoveObject(id)] : null, remove: true);
        }

        void ClearJudgementVisuals()
        {
            if (judgementVisuals is null) return;
            foreach (var (id, visual) in judgementVisuals)
            {
                visual.Ended = true;
                RetireSkillEffectObject(id);
            }
            judgementVisuals.Clear();
        }
    }
}
