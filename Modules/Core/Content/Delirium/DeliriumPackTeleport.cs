using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Spatial Distortion (Mods <c>MonsterAfflictionMagicRandomPackTeleport</c>): as long as a monster of the fog that carries
/// it lives, a daemon beside it sends a beam toward a player again and again. Where the beam lands an apparition
/// rises and casts at the player's place (GrantedEffects <c>AfflictionPackTeleport</c>): lightning damage in an area,
/// and the carrier's whole pack stands there.
/// <para>Measured in the official recordings (5 carriers in three areas, frames of 33 ms): the daemon uses its skill on a
/// target up to 120 cells away; 29 frames later it aims the beam at the spot 25 cells before the target's place at the
/// use, or at its own cell when the target is nearer; 14 frames after that the apparition is there, and casts one frame
/// later at the target's cell of that moment. At three quarters of the cast the area hits, and the living members of the carrier's
/// pack are at the target in the formation they had, the carrier on the target's cell. Other packs stay. A carrier that
/// dies before the beam lands brings no apparition. The time between two uses is the skill's cooldown, the radius the
/// client's own (its action class: 30 cells, less the skill's 25%).</para>
/// <para>Own choices, where the recordings do not say it: the target is the nearest player (the official daemon also takes
/// totems and minions); the daemon is made for each use instead of standing beside the carrier; the corpse of a carrier
/// that died after the beam landed stays where it is (the official one goes with the pack). The modifier's
/// <c>corpse_cannot_be_destroyed</c> stat still protects that corpse. The official daemon also sends a second 0x1ce of a
/// third skill on a non-monster object; the server does not send it.</para>
/// </summary>
static class DeliriumPackTeleport
{
    const string BeamEffect = "AfflictionBeamMonsterGTPackTeleport", LandingEffect = "AfflictionBeamMonsterTBPackTeleport", TeleportEffect = "AfflictionPackTeleport",
        Daemon = "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonPackTeleport",
        Apparition = "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonMonsterPackTeleport__";
    const string CorpseProtectionKey = "DeliriumSpatialDistortion";
    const ushort FirstSkill = DeliriumDeathDaemon.FirstSkill;
    const double Frame = .033, UseAfter = 3 * Frame, BeamAfter = 29 * Frame, LandAfter = 43 * Frame, CorpseSeconds = 30 * Frame, HitPart = .75, Reach = 120;
    const int Before = 25, FirstUseMin = 47, FirstUseMax = 68;   // the first use: frames after a target is there
    // Watch spawns the daemon after a frame and it uses its skill UseAfter later.
    const double WatchToUse = Frame + UseAfter;

    static IModuleLifetime? lifetime;
    static bool cleared;
    static bool Active => ActiveFor(lifetime);
    static bool ActiveFor(IModuleLifetime? generation) =>
        !cleared && CurrentGameRules && ReferenceEquals(lifetime, generation) && (generation?.IsActive ?? true);
    static readonly IReadOnlyDictionary<uint, int> CorpseProtection = new Dictionary<uint, int> { [Stat.CorpseCannotBeDestroyed] = 1 };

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

    public static void EnsureMod(SpawnedMonster monster)
    {
        if (!monster.TemporaryStats.ContainsKey(CorpseProtectionKey))
            monster.SetTemporaryStats(CorpseProtectionKey, CorpseProtection);
    }

    public static void Release(SpawnedMonster monster) => Carriers.Remove(monster);

    sealed class Carrier
    {
        public double Next;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, Carrier> Carriers = [];

    /// <summary>Starts the next use of a carrier that stands in the fog, when its cooldown is over and a player is in
    /// reach. Under the area's frame.</summary>
    public static void Watch(Player player, DeliriumMirrorEncounter.MirrorState state, uint id, SpawnedMonster monster, bool inFog, double now)
    {
        if (!Active || !inFog || !Awake(player, id, monster) || player.Instance is not { } instance) return;
        if (Carriers.TryGetValue(monster, out var carrier) && now < carrier.Next) return;
        if (Target(player, instance, monster.Walk.Position(now), now) is null) return;
        if (carrier is null)
        {
            double firstUse = AreaRng(player).Next(FirstUseMin, FirstUseMax + 1) * Frame;
            Carriers.Add(monster, carrier = new() { Next = now + Math.Max(0, firstUse - WatchToUse) });
            return;
        }
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(BeamEffect);
        if (effect < 0) return;
        carrier.Next = now + Math.Max(1, skills.CooldownMs(effect, skills.MaxLevelAt(effect, monster.Level)) / 1000d);
        var generation = lifetime;
        var stopping = generation?.Stopping ?? default;
        bool current() => ActiveFor(generation);
        var area = player.Area;
        StagedAttack.After(player, Frame, () =>
        {
            if (!current() || state.Stage != DeliriumMirrorEncounter.MirrorStage.Active
                || StagedAttack.Viewer(player, instance, area) is not { } viewer
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster) || !Awake(viewer, id, monster)) return Task.CompletedTask;
            return DeliriumDeathDaemon.Leave(viewer, state, monster.Level, id, monster.Walk.Position(AreaTime(viewer)),
                Daemon, [BeamEffect, LandingEffect], UseAfter,
                daemon => Beam(viewer, state, daemon, id, monster, current, stopping), active: current);
        });
    }

    static bool Awake(Player player, uint id, SpawnedMonster monster) =>
        monster is { Hostile: true, Dead: false, Life: > 0, Asleep: false, WorldHidden: false, ScriptHeld: false, Scripted: false, EntranceGrace: false }
        && !MonsterEmerge.Waiting(player, id);

    static Player? Target(Player viewer, InstanceState instance, (int X, int Y) at, double now) =>
        MonsterPerception.NearestLiving(viewer, viewer.Frames.Players(), at, now, Reach, peer => StagedAttack.Eligible(peer, instance));

    // The daemon's part. It ends early with the encounter and with the carrier's death.
    static async Task Beam(Player player, DeliriumMirrorEncounter.MirrorState state, DeliriumDeathDaemon daemon, uint id,
        SpawnedMonster monster, Func<bool> current, CancellationToken stopping)
    {
        try
        {
            if (daemon.Viewer(player) is not { } first) return;
            if (!ReferenceEquals(first.Area.Monsters.GetValueOrDefault(id), monster) || !Awake(first, id, monster)) return;
            double start = AreaTime(first);
            await daemon.Move(first, monster.Walk.Position(start));
            if (!current() || Target(first, daemon.Instance, daemon.At, start) is not { } target) return;
            var from = daemon.At;
            var aim = target.Walk.Position(start);
            await SendWorldRecord(first, daemon.Id, InstanceProtocol.ActionStartedNow(daemon.Id, from.X, from.Y, aim.X, aim.Y, FirstSkill,
                daemon.Monster.NextSequence(), first.MonsterOrderFlags, target.Id), $"0x01ab Spatial Distortion 0x{daemon.Id:x}");

            if (!await Follow(start + BeamAfter) || daemon.Viewer(player) is not { } aiming) return;
            var origin = daemon.At;
            double distance = Dist(origin, aim), part = distance <= Before ? 0 : (distance - Before) / distance;
            var spot = distance <= Before ? origin
                : CampaignBossHelpers.WalkableNear(aiming, ((int)Math.Round(origin.X + (aim.X - origin.X) * part), (int)Math.Round(origin.Y + (aim.Y - origin.Y) * part)));
            await SendWorldRecord(aiming, daemon.Id, InstanceProtocol.InstantAction(daemon.Id, FirstSkill + 1, spot.X, spot.Y,
                sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce Spatial Distortion beam 0x{daemon.Id:x} at ({spot.X}, {spot.Y})");

            if (!await Follow(start + LandAfter) || daemon.Viewer(player) is not { } landing) return;
            await DeliriumDeathDaemon.Leave(landing, state, monster.Level, id, spot, Apparition, [TeleportEffect], Frame,
                apparition => Teleport(player, apparition, target, monster, current, stopping), active: current);
            await Follow(start + LandAfter + 1);   // the beam's end is not cut

            async Task<bool> Follow(double time)
            {
                while (daemon.Viewer(player) is { } present && ReferenceEquals(present.Area.Monsters.GetValueOrDefault(id), monster)
                    && !monster.Dead && monster.Life > 0 && monster.Hostile)
                {
                    double next = AreaTime(present);
                    await daemon.Move(present, monster.Walk.Position(next));
                    if (time - next <= .001) return true;
                    if (!await daemon.Until(player, Math.Min(time, next + Frame), stopping)) return false;
                }
                return false;
            }
        }
        catch (OperationCanceledException) when (!current()) { }
    }

    // The apparition's part, which the carrier's death does not stop.
    static async Task Teleport(Player player, DeliriumDeathDaemon apparition, Player target, SpawnedMonster carrier,
        Func<bool> current, CancellationToken stopping)
    {
        try
        {
            if (apparition.Viewer(player) is not { } first || apparition.Monster.Variety is not { } variety) return;
            double start = AreaTime(first);
            if (!StagedAttack.Eligible(target, apparition.Instance) && Target(first, apparition.Instance, apparition.At, start) is { } other) target = other;
            if (!StagedAttack.Eligible(target, apparition.Instance)) return;
            var aim = target.Walk.Position(start);
            var skills = SkillsFor(first);
            int effect = skills.EffectRow(TeleportEffect);
            if (effect < 0) return;
            // The skill has no Area type, so BossKits.AreaRadius names no radius and the hit comes without one: it gets it here,
            // or the defences against area damage would not count.
            var stats = GolemData.Skill(skills, effect, apparition.Monster.Level).Stats;
            double radius = SkillArea.Radius(ActionClasses.OfEffect(effect)?.BaseRadius ?? 0, key => stats.GetValueOrDefault(key), spell: true);
            var attack = BossKits.TriggeredHit(first, apparition.Monster, variety, effect, FirstSkill) with { AreaRadius = radius };
            await SendWorldRecord(first, apparition.Id, InstanceProtocol.ActionStartedNow(apparition.Id, apparition.At.X, apparition.At.Y, aim.X, aim.Y, FirstSkill,
                apparition.Monster.NextSequence(), first.MonsterOrderFlags, target.Id), $"0x01ab Spatial Distortion apparition 0x{apparition.Id:x}");

            if (!await apparition.Until(player, start + attack.Seconds * HitPart, stopping) || apparition.Viewer(player) is not { } there) return;
            await Bring(there, carrier, aim);
            await StagedAttack.HitPlayers(apparition.Instance, apparition.Id, apparition.Monster, attack,
                cell => Dist(aim, cell) <= radius, () => current() && apparition.Viewer(player) is not null);

            if (!await apparition.Until(player, start + attack.Seconds, stopping) || apparition.Viewer(player) is not { } last) return;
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
            await SendWorldRecord(last, apparition.Id, InstanceProtocol.LifeUpdate(apparition.Id, 0), $"0x01b1 Spatial Distortion apparition 0x{apparition.Id:x} ends");
            await apparition.Until(player, start + attack.Seconds + CorpseSeconds, stopping);
        }
        catch (OperationCanceledException) when (!current()) { }
    }

    // The living of the pack go to the place, each as far from the carrier as it was, and choose anew what they do.
    static async Task Bring(Player player, SpawnedMonster carrier, (int X, int Y) to)
    {
        var area = player.Area;
        var landed = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) At, bool Ended)>();
        using (ProjectileMutation(player))
        {
            double now = AreaTime(player);
            var from = carrier.Walk.Position(now);
            foreach (var (id, monster) in area.Monsters)
            {
                if (!ReferenceEquals(monster, carrier) && (carrier.PackId == 0 || monster.PackId != carrier.PackId) || !Awake(player, id, monster)) continue;
                var was = monster.Walk.Position(now);
                var at = CampaignBossHelpers.WalkableNear(player, (to.X + was.X - from.X, to.Y + was.Y - from.Y));
                bool ended = monster.StageRunning
                    || monster.QueuedActionGeneration == monster.ActionGeneration
                    || monster.SwingGeneration == monster.ActionGeneration;
                ReleaseInterruptedAction(monster, now);
                monster.ActionGeneration++;
                CancelMonsterAction(area, monster);
                monster.MeleeClock = null;
                monster.ClientActionWalkStop = null;
                monster.KnockbackPending = null;
                monster.NativeKnockbackPending = null;
                monster.ReturningHome = false;
                monster.Aggro = true;
                monster.ForgetSpawnAnchor();
                monster.LastTarget = null;
                monster.Walk.Teleport(at.X, at.Y, now);
                area.Grid.Set(new(id), at, monster.StopRange);
                landed.Add((id, monster, at, ended));
            }
        }
        foreach (var (id, monster, at, ended) in landed)
            if (ended)
                await SendWorldRecords(player, id, () => [InstanceProtocol.ActionEnded(id), MonsterPositionCorrection(id, monster, at)],
                    $"0x01ac/0x01b7 Spatial Distortion monster 0x{id:x} at ({at.X}, {at.Y})");
            else
                await SendWorldRecord(player, id, MonsterPositionCorrection(id, monster, at),
                    $"0x01b7 Spatial Distortion monster 0x{id:x} at ({at.X}, {at.Y})");
    }
}
