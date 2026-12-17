using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

/// <summary>
/// An Elder Guardian's own area (<c>MapWorldsElder_*</c>, ElderBossArenas): three platforms, the dgr's arena_1_1,
/// arena_2_1 and arena_3_1, each a room <c>Arena_k_1.arm</c> with a <c>BossPlacementMarker</c> doodad (where the
/// guardian stands) and a <c>telepad</c> point (where the player lands). The Elder stages every step with the client's
/// own scene objects (MiscObjects 927-929, his model TheElder.ao, each playing its clip from its create):
/// <list type="bullet">
/// <item>entry: the guardian waits in its cocoon (ElderGuardians.ot create state 1: guardian_emerge.ao, its emerge clip
/// paused); <c>ElderCreateGuardian</c> comes through his portal and strikes it with tentacles (create_guardian 8.833 s,
/// createguardian.ao reaches it at 5.16 s); the cocoon goes in a burst and the guardian stands in its place, then
/// fights;</item>
/// <item>at 66 % and 33 %: the guardian kneels (its environment_change clip), <c>ElderMoveGuardian</c> comes out, strikes it
/// (palms at 3.87 s; it vanishes, <c>teleporting</c> 1, and is set on the next platform), roars, and his own event fades
/// the screen at 4.6 s (FadeToBlack 300/300/300): the player lands on the next telepad;</item>
/// <item>death: <c>ElderKillGuardian</c> drains the falling guardian (destroy_guardian 9.166 s) and goes back through
/// his portal; the loot falls at the kill, as in the game.</item>
/// </list>
/// The thresholds are not in the client's data (the guardian's .ais is server side) nor readable online here (poewiki
/// and fandom refuse automated reads): 66 % and 33 %, one third of the life per platform.
/// </summary>
public static partial class Game
{
    const string ElderBossMarker = "Metadata/Monsters/AtlasBosses/TheElder/ArenaObjects/BossPlacementMarker";
    const string ElderCreateType = "Metadata/Monsters/ElderBosses/ElderCreateGuardian";
    const string ElderMoveType = "Metadata/Monsters/ElderBosses/ElderMoveGuardian";
    const string ElderKillType = "Metadata/Monsters/ElderBosses/ElderKillGuardian";
    // ElderGuardian1..4_ in ElderGuardians order: the Enslaver, the Eradicator, the Constrictor, the Purifier.
    static readonly int[] ElderGuardianRows = [6365, 6368, 6371, 6375];
    // Phase 0 is the entry (the cocoon, held at full life); the platform changes follow.
    static readonly int[] ElderGuardianThresholds = [100, 66, 33];
    // ElderGuardian rig (Art/Models/MONSTERS/ElderGuardian/rig.amd, shared by the four): environment_change clip index
    // per guardian (ElderGuardian*.ot create_state_1 names its set): plain/obsidian, lightning, chaos, holy.
    static readonly uint[] ElderGuardianKneelClips = [69, 53, 17, 31];
    // The guardian's own teleport burst (ElderGuardian2.ot preloads it): it hides the cocoon's going.
    const string GuardianAppearArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/ElderGuardian/LightningGuardian/Teleport_skill/explo_small.ao";
    // The Elder's tentacle portal (createguardian.ao attaches it); destroy_guardian has none, so the death scene adds it.
    const string ElderPortalArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/create_guardian/portal.ao";
    // TheElder rig (Art/Models/MONSTERS/Elder/rig.amd): create_guardian 8.833 s, environment_change 5.833 s (palm
    // particles 3.87 s, Attack cry 4.33 s, fade 4.6 s), destroy_guardian 9.166 s.
    // The tentacles reach the cocoon at the effect's ping (createguardian.ao ping_midline 5.16 s; its first particles,
    // at 4.33 s, come too early).
    const double ElderCreateSeconds = 8.833, ElderCreateHitSeconds = 5.16;
    // After the cocoon breaks, the guardian stands at once (its emerge clip made it show late) and fights shortly after.
    const double GuardianStandSeconds = 1.5;
    const double ElderMoveSeconds = 5.833, ElderMoveStrikeSeconds = 3.87, ElderMoveFadeSeconds = 4.6;
    const double ElderKillSeconds = 9.166;
    // ElderGuardian rig: every death clip is 6.166 s and ends with the body curled up in the air; the corpse then goes.
    const double GuardianDeathSeconds = 6.166;
    static readonly Regex ElderArenaRoom = new(@"arena_(\d)_\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Monsters.SpawnPackMonster: a guardian in its own arena is created in its cocoon (state 1).</summary>
    internal static byte ElderGuardianStartState(Player player, MonsterCatalog.Variety variety, byte otherwise) =>
        Array.IndexOf(ElderGuardianRows, variety.Row) >= 0
        && !(player.Instance is { } instance && ElderArenaRuns.TryGetValue(instance, out var run) && run.Freed)
        && player.Layout?.Id?.StartsWith("MapWorldsElder_", StringComparison.Ordinal) == true ? (byte)1 : otherwise;

    sealed class ElderArenaRun
    {
        public uint GuardianId;
        public bool Busy;
        // Index 0 is the first platform; null when the room was not found.
        public (int X, int Y)?[] Boss = new (int, int)?[3];
        public (int X, int Y)?[] Landing = new (int, int)?[3];
        public bool Mapped;
        public bool CorpseGone;
        // The cocoon is broken: a guardian made now stands (ElderGuardianStartState).
        public bool Freed;
    }

    static readonly RuleTable<InstanceState, ElderArenaRun> ElderArenaRuns = new();

    /// <summary>GameEvents.AreaTick: a guardian's arena area (MapWorldsElder_*) runs the platform phases.</summary>
    internal static Func<Player, double, Task>? ElderArenaTick(Player player) =>
        !elderMapsUnloading && player.Instance is not null
        && player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal)
            ? (p, _) => TickElderArena(p) : null;

    static Task TickElderArena(Player player)
    {
        if (elderMapsUnloading || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Instance is not { } instance) return Task.CompletedTask;
        var run = ElderArenaRuns.GetOrCreateValue(instance);
        lock (run)
        {
            if (run.Busy) return Task.CompletedTask;
            if (!run.Mapped) MapElderArena(player, run);
            SpawnedMonster? guardian = null;
            if (run.GuardianId != 0) player.Area.Monsters.TryGetValue(run.GuardianId, out guardian);
            if (guardian is { } fallen && (fallen.Dead || fallen.Life == 0) && fallen.LifePhases is not null && !run.CorpseGone)
            {
                run.CorpseGone = true;
                _ = ElderKillsGuardian(player, run.GuardianId, fallen);
                return Task.CompletedTask;
            }
            if (guardian is null || guardian.Dead)
            {
                guardian = null;
                foreach (var (id, m) in player.Area.Monsters)
                    if (!m.Dead && m.Variety is { } v && Array.IndexOf(ElderGuardianRows, v.Row) >= 0)
                    {
                        run.GuardianId = id;
                        guardian = m;
                        break;
                    }
            }
            if (guardian is null || guardian.Dead || guardian.Life == 0) return Task.CompletedTask;
            if (guardian.LifePhases is null)
            {
                guardian.LifePhases = new LifePhaseGate(ElderGuardianThresholds);
                Console.WriteLine($"[elder-arena] {player.Layout.Id}: guardian 0x{run.GuardianId:x} {guardian.Variety!.Id}, platforms " +
                    string.Join(", ", Enumerable.Range(0, 3).Select(i => $"{i + 1}: boss {run.Boss[i]?.ToString() ?? "?"} landing {run.Landing[i]?.ToString() ?? "?"}")));
            }
            var gate = guardian.LifePhases;
            if (!gate.Begin(guardian.Life, guardian.MaxLife)) return Task.CompletedTask;
            run.Busy = true;
            if (gate.Completed == 0) _ = ElderCreatesGuardian(player, run, run.GuardianId, guardian);
            else _ = ElderMovesGuardian(player, run, run.GuardianId, guardian, gate.Completed);
        }
        return Task.CompletedTask;
    }

    /// <summary>The three platforms of the arena's level: the rooms named arena_k_1 (tag or file), their boss marker
    /// (BossPlacementMarker*, else the mapboss point) and their telepad.</summary>
    static void MapElderArena(Player player, ElderArenaRun run)
    {
        run.Mapped = true;
        if (player.Layout.Level?.Records is not { } records) return;
        foreach (var record in records)
            foreach (var room in record.Rooms)
            {
                var match = ElderArenaRoom.Match(room.Room.Tag ?? "");
                if (!match.Success) match = ElderArenaRoom.Match(room.Room.Path);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out int k) || k is < 1 or > 3) continue;
                int i = k - 1;
                foreach (var d in room.Room.Doodads)
                    if (d.Type.StartsWith(ElderBossMarker, StringComparison.Ordinal))
                    {
                        var (x, y, _) = AreaObjects.Place(room, d.X, d.Y, d.Angle);
                        run.Boss[i] = (x, y);
                    }
                foreach (var p in room.Room.Points)
                {
                    if (p.Name == "telepad" && run.Landing[i] is null)
                    {
                        var (x, y, _) = AreaObjects.Place(room, p.X, p.Y, p.Angle);
                        run.Landing[i] = (x, y);
                    }
                    else if (p.Name == "mapboss" && run.Boss[i] is null)
                    {
                        var (x, y, _) = AreaObjects.Place(room, p.X, p.Y, p.Angle);
                        run.Boss[i] = (x, y);
                    }
                }
            }
    }

    static (int X, int Y) ElderSpot(Player player, (int X, int Y) at) =>
        player.Layout.Walkable?.Invoke(at.X, at.Y) == true ? at : player.Layout.Near(at);

    /// <summary>One of the Elder's scene objects (ElderCreateGuardian, ElderMoveGuardian, ElderKillGuardian): ElderReach
    /// cells behind the guardian as seen from <paramref name="viewer"/>, facing it. It plays its clip from its create.</summary>
    static async Task<(uint Id, (int X, int Y) At)> ElderActor(Player player, string type, (int X, int Y) bossAt, (int X, int Y) viewer, string why)
    {
        if (QuestObjectTypes.Find(type) is not { } info)
        {
            Console.WriteLine($"[elder-arena] {player.Layout.Id}: {type} unknown, no Elder for {why}");
            return (0, bossAt);
        }
        double dx = bossAt.X - viewer.X, dy = bossAt.Y - viewer.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) (dx, dy, length) = (0, 1, 1);
        var at = ElderSpot(player, (bossAt.X + (int)Math.Round(dx / length * ElderReach), bossAt.Y + (int)Math.Round(dy / length * ElderReach)));
        // Characters face -Y at rotation 0 (KingInMists.Facing).
        float facing = MathF.Atan2(bossAt.X - at.X, at.Y - bossAt.Y);
        uint id = player.TakeObjectId();
        var states = ClientTables.TableOrNull("object_types")?.First("type", type) is { } typeRow
            ? ObjectTypes.StateMachine(typeRow, ObjectTypes.SharedStates()) : null;
        var obj = new QuestObject(at.X, at.Y, info.Components, Rotation: facing, TransitionState: 1)
        {
            Awake = true,
            StateMachine = states,
        };
        return await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
            $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) for {why}, guardian at ({bossAt.X}, {bossAt.Y})", wake: true, awaitBirth: false)
            ? (id, at) : (0, at);
    }

    static async Task<uint> ElderArenaEffect(Player player, (int X, int Y) at, string ao)
    {
        uint effect = player.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, ao);
        return await SendWorldCreate(player, effect, () => InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()),
            $"0x02bb effect {ao} 0x{effect:x} at ({at.X}, {at.Y})", wake: true, awaitBirth: false) ? effect : 0;
    }

    static uint? GuardianKneelClip(SpawnedMonster guardian) =>
        guardian.Variety is { } v && Array.IndexOf(ElderGuardianRows, v.Row) is int i and >= 0 ? ElderGuardianKneelClips[i] : null;

    static async Task RemoveElderActor(Player player, uint id, double afterSeconds)
    {
        if (id == 0) return;
        try
        {
            await AreaDelay(player, afterSeconds);
            if (!player.Closed && !player.LeavingArea) await SendWorldRemoval(player, id);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    /// <summary>Entry: the Elder frees the guardian from its cocoon, then leaves; the fight starts when it stands.</summary>
    static async Task ElderCreatesGuardian(Player player, ElderArenaRun run, uint guardianId, SpawnedMonster guardian)
    {
        string tag = $"[elder-arena] {player.Layout.Id}";
        var gate = guardian.LifePhases;
        bool freed = false;
        try
        {
            // The cocoon hangs over the platform's marker (the population may have set it on the mapboss point).
            double now = AreaTime(player);
            var bossAt = run.Boss[0] is { } marker ? ElderSpot(player, marker) : guardian.Walk.Position(now);
            if (run.Boss[0] is not null)
            {
                guardian.Walk.Teleport(bossAt.X, bossAt.Y, now);
                await SendWorldRecord(player, guardianId, InstanceProtocol.Teleport(guardianId, bossAt.X, bossAt.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    $"0x01b7 cocoon 0x{guardianId:x} to the first marker ({bossAt.X}, {bossAt.Y})");
            }
            // The client builds the area first: the scene starts once the player stands in it.
            await AreaDelay(player, 1.0);
            if (ElderSceneGone(player)) return;
            var viewer = run.Landing[0] ?? player.Walk.Position(AreaTime(player));
            var (elder, _) = await ElderActor(player, ElderCreateType, bossAt, viewer, "the guardian's creation");
            // create_guardian ends with him gone through his portal.
            _ = RemoveElderActor(player, elder, ElderCreateSeconds + 0.3);
            await AreaDelay(player, ElderCreateHitSeconds);
            if (ElderSceneGone(player)) return;
            freed = true;
            gate = await FreeGuardian(player, run, guardianId, guardian, bossAt, viewer) ?? gate;
            await AreaDelay(player, GuardianStandSeconds);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Console.WriteLine($"{tag}: Elder creation stopped: {ex.Message}");
        }
        finally
        {
            try
            {
                // Never leave it in its cocoon: whatever happened, it stands and fights.
                if (!freed && !player.Closed && !player.LeavingArea)
                    gate = await FreeGuardian(player, run, guardianId, guardian, guardian.Walk.Position(AreaTime(player)),
                        run.Landing[0] ?? player.Walk.Position(AreaTime(player))) ?? gate;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            lock (run)
            {
                gate?.Finish();
                run.Busy = false;
            }
        }
    }

    /// <summary>The tentacles strike: the cocoon goes in a burst and the guardian stands in its place. The client keeps
    /// the cocoon (guardian_emerge.ao, attached at create state 1) on the creature, so the creature is made anew,
    /// created standing (run.Freed), and plays its emerge. Returns its gate, held active until the emerge ends.</summary>
    static async Task<LifePhaseGate?> FreeGuardian(Player player, ElderArenaRun run, uint cocoonId, SpawnedMonster cocoon,
        (int X, int Y) at, (int X, int Y) viewer)
    {
        string tag = $"[elder-arena] {player.Layout.Id}";
        lock (run) run.Freed = true;
        if (cocoon.Variety is not { } variety) return null;
        float facing = MathF.Atan2(viewer.X - at.X, at.Y - viewer.Y);
        // Burst, cocoon gone and guardian made in the same moment.
        uint burst = await ElderArenaEffect(player, at, GuardianAppearArt);
        _ = RemoveElderActor(player, burst, 3);
        await CampaignBossHelpers.RetireMonsters(player, [cocoonId]);
        uint fresh = await SpawnMonster(player, variety, cocoon.Level, cocoon.Rarity, at.X, at.Y, rotation: facing);
        if (fresh == 0 || !player.Area.Monsters.TryGetValue(fresh, out var guardian))
        {
            Console.WriteLine($"{tag}: the guardian could not be made anew");
            return null;
        }
        // Held (invulnerable, idle) while it emerges; the intro's Finish opens the first platform's interval.
        var gate = new LifePhaseGate(ElderGuardianThresholds);
        gate.Begin(guardian.MaxLife, guardian.MaxLife);
        lock (run)
        {
            guardian.LifePhases = gate;
            run.GuardianId = fresh;
        }
        Console.WriteLine($"{tag}: the Elder breaks the cocoon 0x{cocoonId:x}: guardian 0x{fresh:x} at ({at.X}, {at.Y})");
        return gate;
    }

    /// <summary>66 % and 33 %: the guardian kneels, the Elder strikes it to the next platform and roars the player
    /// after it.</summary>
    static async Task ElderMovesGuardian(Player player, ElderArenaRun run, uint guardianId, SpawnedMonster guardian, int next)
    {
        string tag = $"[elder-arena] {player.Layout.Id}";
        var gate = guardian.LifePhases;
        bool hidden = false;
        try
        {
            if (run.Boss[next] is not { } bossTo || run.Landing[next] is not { } landing)
            {
                Console.WriteLine($"{tag}: platform {next + 1} not found, the guardian stays");
                return;
            }
            double now = AreaTime(player);
            var bossAt = guardian.Walk.Position(now);
            Console.WriteLine($"{tag}: guardian at {guardian.Life}/{guardian.MaxLife}, the Elder takes it to platform {next + 1}");
            if (GuardianKneelClip(guardian) is { } kneel)
                await SendWorldRecord(player, guardianId, InstanceProtocol.AnimationUpdate(guardianId, 0, kneel, 1f),
                    $"0x01b2 guardian 0x{guardianId:x} kneels");
            var (elder, _) = await ElderActor(player, ElderMoveType, bossAt, player.Walk.Position(now), $"platform {next + 1}");
            _ = RemoveElderActor(player, elder, ElderMoveSeconds + 0.3);
            double start = AreaTime(player);

            // His palms strike: the guardian goes (teleporting 1 hides it, ElderGuardian*.ot) to the next marker.
            await AreaDelay(player, ElderMoveStrikeSeconds);
            if (ElderSceneGone(player)) return;
            await SetMonsterStateAsync(player, guardianId, guardian, "teleporting", 1, $"0x02bc guardian 0x{guardianId:x} teleporting=1");
            hidden = true;
            var to = ElderSpot(player, bossTo);
            guardian.Walk.Teleport(to.X, to.Y, AreaTime(player));
            await SendWorldRecord(player, guardianId, InstanceProtocol.Teleport(guardianId, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 guardian 0x{guardianId:x} to platform {next + 1} ({to.X}, {to.Y})");

            // His roar: environment_change's own fade (4.6 s) covers the player's move.
            double wait = ElderMoveFadeSeconds - (AreaTime(player) - start);
            if (wait > 0) await AreaDelay(player, wait);
            if (ElderSceneGone(player)) return;
            var land = ElderSpot(player, landing);
            // Everyone in the arena follows the guardian; the others' fades run on their own frames (as Sirus's pull).
            foreach (var other in CampaignBossHelpers.ActivePlayers(player))
                if (!ReferenceEquals(other, player))
                {
                    var otherLand = ElderSpot(other, (land.X + 4, land.Y + 4));
                    _ = AreaFrames.Start(() => FadeTeleportPlayer(other, otherLand, $"the Elder's roar to platform {next + 1}"));
                }
            await FadeTeleportPlayer(player, land, $"the Elder's roar to platform {next + 1}");
            Console.WriteLine($"{tag}: platform {next + 1}: guardian at ({to.X}, {to.Y}), player landed at ({land.X}, {land.Y})");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            Console.WriteLine($"{tag}: Elder platform change stopped: {ex.Message}");
        }
        finally
        {
            try
            {
                if (hidden && !player.Closed && !player.LeavingArea)
                    await SetMonsterStateAsync(player, guardianId, guardian, "teleporting", 0, $"0x02bc guardian 0x{guardianId:x} teleporting=0");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            // Whatever happened, the guardian fights again: the gate opens on the next interval.
            lock (run)
            {
                gate?.Finish();
                run.Busy = false;
            }
        }
    }

    /// <summary>Death: the loot has fallen with the kill; the Elder drains the dying guardian and leaves, and the corpse
    /// goes once its death clip has played out.</summary>
    static async Task ElderKillsGuardian(Player player, uint id, SpawnedMonster guardian)
    {
        try
        {
            double now = AreaTime(player);
            var at = guardian.Walk.Position(now);
            var (elder, elderAt) = await ElderActor(player, ElderKillType, at, player.Walk.Position(now), "the guardian's death");
            _ = RemoveElderActor(player, elder, ElderKillSeconds + 0.3);
            // He comes and goes through his tentacle portal (its own once clip opens and closes it).
            if (elder != 0)
            {
                uint portal = await ElderArenaEffect(player, elderAt, ElderPortalArt);
                _ = RemoveElderActor(player, portal, ElderKillSeconds + 1.0);
            }
            await AreaDelay(player, GuardianDeathSeconds);
            if (ElderSceneGone(player)) return;
            if (player.Area.Monsters.ContainsKey(id))
            {
                await CampaignBossHelpers.RetireMonsters(player, [id]);
                Console.WriteLine($"[elder-arena] {player.Layout.Id}: guardian 0x{id:x} drained, corpse gone");
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }
}
