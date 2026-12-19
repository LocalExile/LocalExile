using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// What the fog's modifiers that call an apparition share: as long as a monster of the fog that carries one lives, a
/// daemon beside it uses its skill on a player again and again and sends a beam to a spot near that player. Where the
/// beam lands an apparition rises and does its work.
/// <para>Measured in the official recordings (frames of 33 ms): the use is aimed at a target up to 120 cells away; 29
/// frames later the beam goes out; 14 frames after that the apparition is there, and casts one frame later. A carrier that
/// dies before the beam lands brings no apparition; one that is there finishes. The time between two uses is the
/// skill's cooldown.</para>
/// <para>Own choices, where the recordings do not say it: the target is the nearest player (the official daemon also takes
/// totems and minions); the daemon is made for each use instead of standing beside the carrier.</para>
/// </summary>
static class DeliriumApparitions
{
    /// <summary>One such modifier. <paramref name="Effects"/> are the daemon's skills in the order of their ids: the beam is
    /// the second, <paramref name="Use"/> the one it uses on the target, with the cooldown. With <paramref name="Clip"/>
    /// an action of the first skill, set off by the daemon's clip, goes out before the beam. <paramref name="Skills"/> are the
    /// apparition's, <paramref name="Cast"/> the one it casts.</summary>
    internal sealed record Kind(string Name, string Daemon, string[] Effects, int Use, InstanceProtocol.ActionAnimationEvent? Clip,
        string Apparition, string[] Skills, int Cast, Func<Player, (int X, int Y), (int X, int Y), (int X, int Y)> Spot,
        Func<Player, DeliriumDeathDaemon, Player, SpawnedMonster, Run, Task> Work);

    /// <summary>The module generation that a use belongs to: with its end the work in flight stops.</summary>
    internal readonly record struct Run(Func<bool> Current, CancellationToken Stopping);

    const ushort FirstSkill = DeliriumDeathDaemon.FirstSkill;
    const double Frame = .033, UseAfter = 3 * Frame, BeamAfter = 29 * Frame, LandAfter = 43 * Frame, CorpseSeconds = 30 * Frame, Reach = 120;
    const int FirstUseMin = 47, FirstUseMax = 68;   // the first use: frames after a target is there
    // Watch spawns the daemon after a frame and it uses its skill UseAfter later.
    const double WatchToUse = Frame + UseAfter;

    static IModuleLifetime? lifetime;
    static bool cleared;
    static bool ActiveFor(IModuleLifetime? generation) =>
        !cleared && CurrentGameRules && ReferenceEquals(lifetime, generation) && (generation?.IsActive ?? true);

    /// <summary>Binds the current module generation, so that work in flight stops when only Delirium is reloaded.</summary>
    public static void Attach(IModuleLifetime module)
    {
        lifetime = module;
        cleared = false;
    }

    /// <summary>Stops all in-flight work and drops timer state when the module unloads.</summary>
    public static void Clear()
    {
        cleared = true;
        Carriers.Clear();
    }

    public static void Release(SpawnedMonster monster) => Carriers.Remove(monster);

    sealed class Carrier
    {
        public double Next;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, Carrier> Carriers = [];

    /// <summary>Starts the next use of a carrier that stands in the fog, when its cooldown is over and a player is in
    /// reach. Under the area's frame.</summary>
    public static void Watch(Kind kind, Player player, DeliriumMirrorEncounter.MirrorState state, uint id, SpawnedMonster monster,
        bool inFog, double now)
    {
        var generation = lifetime;
        if (!ActiveFor(generation) || !inFog || !Awake(player, id, monster) || player.Instance is not { } instance) return;
        if (Carriers.TryGetValue(monster, out var carrier) && now < carrier.Next) return;
        if (Target(player, instance, monster.Walk.Position(now), now) is null) return;
        if (carrier is null)
        {
            double firstUse = AreaRng(player).Next(FirstUseMin, FirstUseMax + 1) * Frame;
            Carriers.Add(monster, carrier = new() { Next = now + Math.Max(0, firstUse - WatchToUse) });
            return;
        }
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(kind.Effects[kind.Use]);
        if (effect < 0) return;
        carrier.Next = now + Math.Max(1, skills.CooldownMs(effect, skills.MaxLevelAt(effect, monster.Level)) / 1000d);
        var run = new Run(() => ActiveFor(generation), generation?.Stopping ?? default);
        var area = player.Area;
        StagedAttack.After(player, Frame, () =>
        {
            if (!run.Current() || state.Stage != DeliriumMirrorEncounter.MirrorStage.Active
                || StagedAttack.Viewer(player, instance, area) is not { } viewer
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster) || !Awake(viewer, id, monster)) return Task.CompletedTask;
            return DeliriumDeathDaemon.Leave(viewer, state, monster.Level, id, monster.Walk.Position(AreaTime(viewer)),
                kind.Daemon, kind.Effects, UseAfter,
                daemon => Guarded(run, () => Beam(kind, viewer, state, daemon, id, monster, run)), active: run.Current);
        });
    }

    public static bool Awake(Player player, uint id, SpawnedMonster monster) =>
        monster is { Hostile: true, Dead: false, Life: > 0, Asleep: false, WorldHidden: false, ScriptHeld: false, Scripted: false, EntranceGrace: false }
        && !MonsterEmerge.Waiting(player, id);

    static Player? Target(Player viewer, InstanceState instance, (int X, int Y) at, double now) =>
        MonsterPerception.NearestLiving(viewer, viewer.Frames.Players(), at, now, Reach, peer => StagedAttack.Eligible(peer, instance));

    // A wait that the module's unload cancels ends the work without an error.
    static async Task Guarded(Run run, Func<Task> work)
    {
        try { await work(); }
        catch (OperationCanceledException) when (!run.Current()) { }
    }

    // The daemon's part. It ends early with the encounter and with the carrier's death.
    static async Task Beam(Kind kind, Player player, DeliriumMirrorEncounter.MirrorState state, DeliriumDeathDaemon daemon, uint id,
        SpawnedMonster monster, Run run)
    {
        if (daemon.Viewer(player) is not { } first) return;
        if (!ReferenceEquals(first.Area.Monsters.GetValueOrDefault(id), monster) || !Awake(first, id, monster)) return;
        double start = AreaTime(first);
        await daemon.Move(first, monster.Walk.Position(start));
        if (!run.Current() || Target(first, daemon.Instance, daemon.At, start) is not { } target) return;
        var from = daemon.At;
        var aim = target.Walk.Position(start);
        await SendWorldRecord(first, daemon.Id, InstanceProtocol.ActionStartedNow(daemon.Id, from.X, from.Y, aim.X, aim.Y, (ushort)(FirstSkill + kind.Use),
            daemon.Monster.NextSequence(), first.MonsterOrderFlags, target.Id), $"0x01ab {kind.Name} 0x{daemon.Id:x}");

        if (!await Follow(start + BeamAfter) || daemon.Viewer(player) is not { } aiming) return;
        if (kind.Clip is { } clip)
            await SendWorldRecord(aiming, daemon.Id, InstanceProtocol.AnimationEventAction(daemon.Id, FirstSkill, aim.X, aim.Y, clip,
                sequence: daemon.Monster.NextSequence()), $"0x01cf {kind.Name} 0x{daemon.Id:x}");
        var spot = kind.Spot(aiming, daemon.At, aim);
        await SendWorldRecord(aiming, daemon.Id, InstanceProtocol.InstantAction(daemon.Id, FirstSkill + 1, spot.X, spot.Y,
            sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce {kind.Name} beam 0x{daemon.Id:x} at ({spot.X}, {spot.Y})");

        if (!await Follow(start + LandAfter) || daemon.Viewer(player) is not { } landing) return;
        await DeliriumDeathDaemon.Leave(landing, state, monster.Level, id, spot, kind.Apparition, kind.Skills, Frame,
            apparition => Guarded(run, () => kind.Work(player, apparition, target, monster, run)), active: run.Current);
        await Follow(start + LandAfter + 1);   // the beam's end is not cut

        async Task<bool> Follow(double time)
        {
            while (daemon.Viewer(player) is { } present && ReferenceEquals(present.Area.Monsters.GetValueOrDefault(id), monster)
                && !monster.Dead && monster.Life > 0 && monster.Hostile)
            {
                double next = AreaTime(present);
                await daemon.Move(present, monster.Walk.Position(next));
                if (time - next <= .001) return true;
                if (!await daemon.Until(player, Math.Min(time, next + Frame), run.Stopping)) return false;
            }
            return false;
        }
    }

    /// <summary>The apparition begins its cast at the target's cell of now, or at the nearest other player when the target is
    /// gone. Null: there is nobody.</summary>
    public static async Task<(MonsterAttack Attack, int Effect, double Start, (int X, int Y) Aim, Player Target)?> Cast(Kind kind, Player player,
        DeliriumDeathDaemon apparition, Player target)
    {
        if (apparition.Viewer(player) is not { } first || apparition.Monster.Variety is not { } variety) return null;
        double start = AreaTime(first);
        if (!StagedAttack.Eligible(target, apparition.Instance) && Target(first, apparition.Instance, apparition.At, start) is { } other) target = other;
        if (!StagedAttack.Eligible(target, apparition.Instance)) return null;
        var aim = target.Walk.Position(start);
        int effect = SkillsFor(first).EffectRow(kind.Skills[kind.Cast]);
        ushort skill = (ushort)(FirstSkill + kind.Cast);
        if (effect < 0) return null;
        var attack = BossKits.TriggeredHit(first, apparition.Monster, variety, effect, skill);
        await SendWorldRecord(first, apparition.Id, InstanceProtocol.ActionStartedNow(apparition.Id, apparition.At.X, apparition.At.Y, aim.X, aim.Y, skill,
            apparition.Monster.NextSequence(), first.MonsterOrderFlags, target.Id), $"0x01ab {kind.Name} apparition 0x{apparition.Id:x}");
        return (attack, effect, start, aim, target);
    }

    /// <summary>A free cell at a random distance in a ring around the target, in any direction.</summary>
    public static (int X, int Y) Ring(Player player, (int X, int Y) aim, int min, int max)
    {
        const int Tries = 16;
        var random = AreaRng(player);
        var spot = aim;
        // RingSpot moves a blocked place to the nearest free cell, which can lie far out of the ring: then another one is drawn.
        for (int i = 0; i < Tries; i++)
        {
            spot = CampaignBossHelpers.RingSpot(player, aim, random.NextDouble() * Math.Tau, min + random.NextDouble() * (max - min));
            double far = Dist(spot, aim);
            if (far >= min - 1 && far <= max + 1) break;
        }
        return spot;
    }

    /// <summary>When its work is done the apparition dies, lies there for a moment and is removed.</summary>
    public static async Task End(Kind kind, Player player, DeliriumDeathDaemon apparition, double ends, Run run)
    {
        if (!await apparition.Until(player, ends, run.Stopping) || apparition.Viewer(player) is not { } last) return;
        using (ProjectileMutation(last))
        {
            var body = apparition.Monster;
            if (ReferenceEquals(last.Area.Monsters.GetValueOrDefault(apparition.Id), body) && !body.Dead)
            {
                body.Life = 0;
                body.Aggro = false;
                body.Dead = true;
                body.ActionGeneration++;
            }
        }
        await SendWorldRecord(last, apparition.Id, InstanceProtocol.LifeUpdate(apparition.Id, 0), $"0x01b1 {kind.Name} apparition 0x{apparition.Id:x} ends");
        await apparition.Until(player, ends + CorpseSeconds, run.Stopping);
    }
}
