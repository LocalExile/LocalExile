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
/// that died after the beam landed stays where it is (the official one goes with the pack).</para>
/// </summary>
static class DeliriumPackTeleport
{
    const string BeamEffect = "AfflictionBeamMonsterGTPackTeleport", LandingEffect = "AfflictionBeamMonsterTBPackTeleport", TeleportEffect = "AfflictionPackTeleport",
        Daemon = "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonPackTeleport",
        Apparition = "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonMonsterPackTeleport__";
    const ushort FirstSkill = DeliriumDeathDaemon.FirstSkill;
    const double Frame = .033, UseAfter = 3 * Frame, BeamAfter = 29 * Frame, LandAfter = 43 * Frame, CorpseSeconds = 30 * Frame, HitPart = .75, Reach = 120;
    const int Before = 25, FirstUseMin = 47, FirstUseMax = 68;   // the first use: frames after a target is there

    static IModuleLifetime? lifetime;
    static bool Active => CurrentGameRules && (lifetime?.IsActive ?? true);
    static CancellationToken Stopping => lifetime?.Stopping ?? default;

    /// <summary>Binds the current module generation, so that work in flight stops when only Delirium is reloaded.</summary>
    public static void Attach(IModuleLifetime module) => lifetime = module;

    sealed class Carrier
    {
        public double Next;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, Carrier> Carriers = [];

    /// <summary>Starts the next use of a carrier that stands in the fog, when its cooldown is over and a player is in
    /// reach. Under the area's frame.</summary>
    public static void Watch(Player player, DeliriumMirrorEncounter.MirrorState state, uint id, SpawnedMonster monster, bool inFog, double now)
    {
        if (!Active || !inFog || !Awake(monster) || player.Instance is not { } instance || Target(player, instance, monster.Walk.Position(now), now) is not { } target) return;
        if (!Carriers.TryGetValue(monster, out var carrier))
            Carriers.Add(monster, carrier = new() { Next = now + AreaRng(player).Next(FirstUseMin, FirstUseMax + 1) * Frame });
        if (now < carrier.Next) return;
        var skills = SkillsFor(player);
        int effect = skills.EffectRow(BeamEffect);
        if (effect < 0) return;
        carrier.Next = now + Math.Max(1, skills.CooldownMs(effect, skills.MaxLevelAt(effect, monster.Level)) / 1000d);
        StagedAttack.After(player, Frame, () => !Active ? Task.CompletedTask : DeliriumDeathDaemon.Leave(player, state, monster.Level, id, monster.Walk.Position(AreaTime(player)),
            Daemon, [BeamEffect, LandingEffect], UseAfter, daemon => Beam(player, state, daemon, id, monster), active: () => Active));
    }

    static bool Awake(SpawnedMonster monster) => monster is { Dead: false, Life: > 0, Asleep: false, WorldHidden: false, ScriptHeld: false, Scripted: false };

    static Player? Target(Player viewer, InstanceState instance, (int X, int Y) at, double now) =>
        MonsterPerception.NearestLiving(viewer, viewer.Frames.Players(), at, now, Reach, peer => StagedAttack.Eligible(peer, instance));

    // The daemon's part. It ends early with the encounter and with the carrier's death.
    static async Task Beam(Player player, DeliriumMirrorEncounter.MirrorState state, DeliriumDeathDaemon daemon, uint id, SpawnedMonster monster)
    {
        if (daemon.Viewer(player) is not { } first) return;
        double start = AreaTime(first);
        await daemon.Move(first, monster.Walk.Position(start));
        if (Target(first, daemon.Instance, daemon.At, start) is not { } target) return;
        var from = daemon.At;
        var aim = target.Walk.Position(start);
        await SendWorldRecord(first, daemon.Id, InstanceProtocol.ActionStartedNow(daemon.Id, from.X, from.Y, aim.X, aim.Y, FirstSkill,
            daemon.Monster.NextSequence(), first.MonsterOrderFlags, target.Id), $"0x01ab Spatial Distortion 0x{daemon.Id:x}");

        if (!await Follow(start + BeamAfter) || daemon.Viewer(player) is not { } aiming) return;
        double distance = Dist(from, aim), part = distance <= Before ? 0 : (distance - Before) / distance;
        var spot = distance <= Before ? daemon.At
            : CampaignBossHelpers.WalkableNear(aiming, ((int)Math.Round(from.X + (aim.X - from.X) * part), (int)Math.Round(from.Y + (aim.Y - from.Y) * part)));
        await SendWorldRecord(aiming, daemon.Id, InstanceProtocol.InstantAction(daemon.Id, FirstSkill + 1, spot.X, spot.Y,
            sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce Spatial Distortion beam 0x{daemon.Id:x} at ({spot.X}, {spot.Y})");

        if (!await Follow(start + LandAfter) || daemon.Viewer(player) is not { } landing) return;
        await DeliriumDeathDaemon.Leave(landing, state, monster.Level, id, spot, Apparition, [TeleportEffect], Frame,
            apparition => Teleport(player, apparition, target, monster), active: () => Active);
        await Follow(start + LandAfter + 1);   // the beam's end is not cut

        async Task<bool> Follow(double time)
        {
            while (daemon.Viewer(player) is { } present && ReferenceEquals(present.Area.Monsters.GetValueOrDefault(id), monster) && !monster.Dead)
            {
                double next = AreaTime(present);
                await daemon.Move(present, monster.Walk.Position(next));
                if (time - next <= .001) return true;
                if (!await daemon.Until(player, Math.Min(time, next + Frame), Stopping)) return false;
            }
            return false;
        }
    }

    // The apparition's part, which the carrier's death does not stop.
    static async Task Teleport(Player player, DeliriumDeathDaemon apparition, Player target, SpawnedMonster carrier)
    {
        if (apparition.Viewer(player) is not { } first || apparition.Monster.Variety is not { } variety) return;
        double start = AreaTime(first);
        if (!StagedAttack.Eligible(target, apparition.Instance) && Target(first, apparition.Instance, apparition.At, start) is { } other) target = other;
        if (!StagedAttack.Eligible(target, apparition.Instance)) return;
        var aim = target.Walk.Position(start);
        var skills = SkillsFor(first);
        int effect = skills.EffectRow(TeleportEffect);
        // The skill has no Area type, so BossKits.AreaRadius names no radius and the hit comes without one: it gets it here,
        // or the defences against area damage would not count.
        var stats = GolemData.Skill(skills, effect, apparition.Monster.Level).Stats;
        double radius = SkillArea.Radius(ActionClasses.OfEffect(effect)?.BaseRadius ?? 0, key => stats.GetValueOrDefault(key), spell: true);
        var attack = BossKits.TriggeredHit(first, apparition.Monster, variety, effect, FirstSkill) with { AreaRadius = radius };
        await SendWorldRecord(first, apparition.Id, InstanceProtocol.ActionStartedNow(apparition.Id, apparition.At.X, apparition.At.Y, aim.X, aim.Y, FirstSkill,
            apparition.Monster.NextSequence(), first.MonsterOrderFlags, target.Id), $"0x01ab Spatial Distortion apparition 0x{apparition.Id:x}");

        if (!await apparition.Until(player, start + attack.Seconds * HitPart, Stopping) || apparition.Viewer(player) is not { } there) return;
        await Bring(there, carrier, aim);
        await StagedAttack.HitPlayers(apparition.Instance, apparition.Id, apparition.Monster, attack,
            cell => Dist(aim, cell) <= radius, () => apparition.Viewer(player) is not null);

        if (!await apparition.Until(player, start + attack.Seconds, Stopping) || apparition.Viewer(player) is not { } last) return;
        await SendWorldRecord(last, apparition.Id, InstanceProtocol.LifeUpdate(apparition.Id, 0), $"0x01b1 Spatial Distortion apparition 0x{apparition.Id:x} ends");
        await apparition.Until(player, start + attack.Seconds + CorpseSeconds, Stopping);
    }

    // The living of the pack go to the place, each as far from the carrier as it was, and choose anew what they do.
    static async Task Bring(Player player, SpawnedMonster carrier, (int X, int Y) to)
    {
        var area = player.Area;
        var landed = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) At)>();
        using (ProjectileMutation(player))
        {
            double now = AreaTime(player);
            var from = carrier.Walk.Position(now);
            foreach (var (id, monster) in area.Monsters)
            {
                if (!ReferenceEquals(monster, carrier) && (carrier.PackId == 0 || monster.PackId != carrier.PackId) || !monster.Hostile || !Awake(monster)) continue;
                var was = monster.Walk.Position(now);
                var at = CampaignBossHelpers.WalkableNear(player, (to.X + was.X - from.X, to.Y + was.Y - from.Y));
                ReleaseInterruptedAction(monster, now);
                monster.ActionGeneration++;
                CancelMonsterAction(area, monster);
                monster.LastTarget = null;
                monster.Walk.Teleport(at.X, at.Y, now);
                landed.Add((id, monster, at));
            }
        }
        foreach (var (id, monster, at) in landed)
            await SendWorldRecord(player, id, MonsterPositionCorrection(id, monster, at),
                $"0x01b7 Spatial Distortion monster 0x{id:x} at ({at.X}, {at.Y})");
    }
}
