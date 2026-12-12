using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

/// <summary>The hired rogue's job on a wing object (a reward chest, a job door): the rogue walks up to it, plays its job's
/// skill at it for the job's time and finishes. One job at a time per wing.</summary>
static class HeistRogueJob
{
    public enum Outcome { Done, NoRogue, Busy, Interrupted }

    // The companion's kit: its strike is 0x4000, each job it has follows as 0x4001, 0x4002, ... (BossKits.SkillsOf).
    const string Working = "Heist.rogue.job";
    static string SkillSlot(int job) => $"Heist.rogue.skill.{job}";
    const double Step = 0.25;

    // The effect each HeistJobs row plays, by the GrantedEffects Id prefixes the rogues' own varieties grant (Estimated:
    // the client names no job per effect; e.g. Karst grants HeistLockPick, Tibbs HeistDoorSmash, Isla HeistEngineerBlowtorch).
    static readonly string[][] JobEffects =
    [
        ["HeistLockPick"],
        ["HeistDoorSmash", "GAHeistTibbsSlamObjectives"],
        ["EGHeistPerceptionDiscoverHidden", "HeistFindDoor"],
        ["HeistSetupBarrel"],
        ["HeistDisableMagic"],
        ["HeistDemolitionistTrapDisarm"],
        ["EGHeistAgilityPullLever"],
        ["EGHeistDeceptionTrickGuard"],
        ["HeistEngineerBlowtorch", "HeistEngineerDrill", "HeistEngineerLaser"],
    ];

    /// <summary>The granted effect the rogue plays for a job: the first of its own effects matching the job's names
    /// (HeistLockPick before HeistLockPickGround), or null when the rogue has none.</summary>
    public static int? Effect(Player player, MonsterCatalog.Variety rogue, int job)
    {
        if (job < 0 || job >= JobEffects.Length || rogue.GrantedEffects is not { } granted) return null;
        var skills = SkillsFor(player);
        foreach (var name in JobEffects[job])
        {
            int? prefix = null;
            foreach (int effect in granted)
            {
                if (skills.EffectId(effect) is not { } id || !id.StartsWith(name, StringComparison.Ordinal)) continue;
                if (id == name) return effect;
                prefix ??= effect;
            }
            if (prefix is not null) return prefix;
        }
        return null;
    }

    /// <summary>The kit entries for the jobs the rogue has (HeistNPCs SkillLevel_HeistJobsKeys), after its strike: never
    /// chosen by the AI, only played by <see cref="Run"/>. Records each job's actor skill id in the instance.</summary>
    public static IEnumerable<MonsterKitSkill> KitEntries(Player player, InstanceState instance, int crew,
        MonsterCatalog.Variety rogue, byte level)
    {
        var jobs = ClientTables.Table("HeistNPCs")[crew].Ints("SkillLevel_HeistJobsKeys");
        List<int> effects = [];
        foreach (int job in jobs)
        {
            if (Effect(player, rogue, job) is not { } effect) continue;
            int index = effects.IndexOf(effect);
            if (index < 0)
            {
                index = effects.Count;
                effects.Add(effect);
                var attack = BossKits.AttackFor(player, rogue, level, effect, (ushort)(0x4001 + index));
                yield return new(effect, attack with
                {
                    Effect = effect, Seconds = Math.Max(0.1, SkillsFor(player).CastTimeMs(effect) / 1000d), NoContact = true,
                }, 0) { ContinuationOnly = true };
            }
            instance.ContentState[SkillSlot(job)] = (0x4001 + index).ToString();
        }
    }

    /// <summary>The wing's rogue, when it is spawned and alive.</summary>
    public static (uint Id, SpawnedMonster Monster)? Rogue(Player player) =>
        player.Instance is { } instance && instance.ContentState.TryGetValue(HeistWingGuards.CompanionSlot, out var value)
            && uint.TryParse(value, out uint id) && player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead
            ? (id, m) : null;

    /// <summary>Whether the rogue is on a job now.</summary>
    public static bool Busy(Player player) => player.Instance?.ContentState.ContainsKey(Working) == true;

    /// <summary>
    /// Sends the rogue to the object at <paramref name="at"/> (Positioned size <paramref name="size"/>), plays the job's
    /// skill at it for <paramref name="seconds"/> and ends it. <paramref name="still"/> is checked every quarter second
    /// (the object still wants the job); <paramref name="begun"/> runs once the rogue starts working (e.g. the chest's
    /// being-opened state). Moving players do not interrupt the rogue; leaving the instance or the rogue dying does.
    /// </summary>
    public static async Task<Outcome> Run(Player player, int job, uint target, (int X, int Y) at, int size, double seconds,
        Func<bool>? still = null, Func<Task>? begun = null)
    {
        if (player.Instance is not { } instance || Rogue(player) is not var (id, rogue)) return Outcome.NoRogue;
        if (!instance.ContentState.TryAdd(Working, target.ToString())) return Outcome.Busy;
        // A job the rogue has no skill for still takes its time, standing at the object.
        ushort? skill = instance.ContentState.TryGetValue(SkillSlot(job), out var slot) && ushort.TryParse(slot, out var s) ? s : null;
        bool Current() => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance) && !rogue.Dead
            && player.Area.Monsters.TryGetValue(id, out var m) && ReferenceEquals(m, rogue) && still?.Invoke() != false;
        bool working = false;
        try
        {
            // Hold the rogue: no swing, chase or follow until the job ends.
            rogue.BusyUntil = double.PositiveInfinity;
            rogue.LastTarget = null;
            double now = AreaTime(player);
            var from = rogue.Walk.Position(now);
            if (Dist(from, at) > 120)
            {
                var near = player.Layout.Near(at);
                rogue.Walk.Teleport(near.X, near.Y, now);
                await SendWorldRecord(player, id, InstanceProtocol.Teleport(id, near.X, near.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    $"Heist rogue 0x{id:x} jumps to its job");
                from = near;
            }
            var (here, stop, arrive) = rogue.Walk.WalkUpTo(at.X, at.Y, size, now);
            if (stop != here)
                await SendWorldRecord(player, id, InstanceProtocol.ActionStarted(id, here.X, here.Y, stop.X, stop.Y, 0x2909, 0xffff,
                    player.MonsterOrderFlags), $"Heist rogue 0x{id:x} walks to its job at ({stop.X}, {stop.Y})");
            while (AreaTime(player) < arrive)
            {
                if (!Current()) return Outcome.Interrupted;
                await AreaDelay(player, Math.Min(Step, arrive - AreaTime(player) + .001));
            }
            if (!Current()) return Outcome.Interrupted;
            var spot = rogue.Walk.Position(AreaTime(player));
            if (skill is { } use)
            {
                await SendWorldRecord(player, id, InstanceProtocol.ActionStarted(id, spot.X, spot.Y, at.X, at.Y, use, 0xffff,
                    player.MonsterOrderFlags, targetObjectId: target), $"Heist rogue 0x{id:x} starts job {job} on 0x{target:x}");
                working = true;
            }
            if (begun is not null) await begun();
            double end = AreaTime(player) + seconds;
            while (AreaTime(player) < end)
            {
                if (!Current()) return Outcome.Interrupted;
                await AreaDelay(player, Math.Min(Step, end - AreaTime(player) + .001));
            }
            return Current() ? Outcome.Done : Outcome.Interrupted;
        }
        finally
        {
            if (working && !rogue.Dead && ReferenceEquals(player.Instance, instance))
                await SendWorldRecord(player, id, InstanceProtocol.ActionEnded(id), $"Heist rogue 0x{id:x} ends its job");
            rogue.BusyUntil = 0;
            instance.ContentState.TryRemove(Working, out _);
        }
    }

    static double Dist((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));
}
