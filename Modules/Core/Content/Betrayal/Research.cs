using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string EvidenceMarker = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalEvidenceMarker";
    const string Scientist = "Metadata/Monsters/LeagueBetrayal/LaboratoryScientist";
    const string ResearchPortalKey = "Betrayal.researchExit";
    const string ResearchPortalArt = "Metadata/Effects/Spells/portal/portal.ao";

    static (int X, int Y)? ResearchParentCell(Player player) =>
        player.Layout.Level?.Exits
            .FirstOrDefault(e => e.Feature == LaboratoryFeature && e.FeatureWorldArea >= 0 && e.Enabled
                && e.Target is not null)
            ?.Object is { } exit
            ? player.Layout.Near((exit.X, exit.Y))
            : null;

    static AreaTransitionObject ResearchExitGate(Player player, (int X, int Y) at, (int X, int Y) dest) =>
        new(at.X, at.Y, player.Layout.Hash, ResearchPortalArt, Type: AreaTransitionObject.MetadataPath)
        {
            Kind = 1,
            TeleportTo = dest,
        };

    static void RegisterResearchExitOn(Player viewer, uint id, AreaTransitionObject gate)
    {
        lock (viewer.Connection.ShownTransitions) viewer.Connection.ShownTransitions.Add(id);
        if (viewer.Layout.AreaTransitions.Any(t => t.Id == id)) return;
        viewer.AddAreaTransition(id, gate);
    }

    internal static void SyncResearchExitPortal(Player player)
    {
        if (player.Instance?.ContentState.TryGetValue(ResearchPortalKey, out var saved) != true
            || saved is null) return;
        var parts = saved.Split(',');
        if (parts.Length != 5
            || !uint.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) || id == 0
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
            || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dx)
            || !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dy))
            return;
        RegisterResearchExitOn(player, id, ResearchExitGate(player, (x, y), (dx, dy)));
    }

    /// <summary>Spawns a return portal beside Jun inside the resolved Research lab targeting the parent map's
    /// entrance.</summary>
    internal static async Task EnsureResearchExitPortal(Player player, BetrayalRun run)
    {
        if (run.Plan.Job != Job.Research || run.Plan.Raid != null || run.Plan.MastermindStage != 0) return;
        if (player.Instance is not { } instance) return;
        var state = instance.ContentState;
        if (state.ContainsKey(ResearchPortalKey))
        {
            SyncResearchExitPortal(player);
            return;
        }
        if (ResearchParentCell(player) is not { } dest) return;
        string pending = $"pending:{Guid.NewGuid():N}";
        if (!state.TryAdd(ResearchPortalKey, pending)) return;
        var junCell = run.ChoiceCell ?? run.Plan.MemberCell;
        var junAt = player.Layout.Near((junCell.X + 8, junCell.Y - 4));
        var at = player.Layout.Near((junCell.X + 12, junCell.Y - 2));
        if (at == junAt)
            at = player.Layout.Near((junCell.X + 14, junCell.Y));
        uint id = instance.World.TakeObjectId();
        var gate = ResearchExitGate(player, at, dest);
        bool created = false;
        bool orphan = false;
        try
        {
            created = await SendWorldCreate(player, id,
                () => BetrayalWire.Create(id, AreaTransitionObject.MetadataPath, gate.Blob()),
                $"0x02bb Research exit portal 0x{id:x} at ({at.X}, {at.Y}) -> ({dest.X}, {dest.Y})",
                wake: true, awaitBirth: false);
        }
        finally
        {
            if (!created)
            {
                state.TryRemove(new KeyValuePair<string, string>(ResearchPortalKey, pending));
            }
            else
            {
                string payload = string.Create(CultureInfo.InvariantCulture,
                    $"{id},{at.X},{at.Y},{dest.X},{dest.Y}");
                if (state.TryUpdate(ResearchPortalKey, payload, pending))
                {
                    foreach (var viewer in Clients(player)) RegisterResearchExitOn(viewer, id, gate);
                }
                else
                {
                    orphan = true;
                }
            }
        }
        if (orphan)
        {
            try
            {
                await SendWorldRemoval(player, id, $"0x02bd remove orphaned Research exit portal 0x{id:x}");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException
                or System.Net.Sockets.SocketException && IsDisconnected(player))
            { }
        }
    }

    // The .arm markers distinguish tall evidence (BetrayalEvidence5–8) from short
    // evidence (1–4 and 9–13). The laboratory rooms pair 54 evidence markers with
    // 54 named scientist points. Their separate BeamTarget objects are server-only.
    static async Task StartResearch(Player player, Live live)
    {
        var run = live.Run;
        if (player.Layout.Level is not { } level) return;
        var rng = AreaRng(player);
        var targets = new List<BetrayalRun.Evidence>();
        var conduits = new List<(uint Id, PlacedTileObject Point)>();
        var positions = level.RoomObjects.Where(o => o.Type is Scientist + "1" or Scientist + "2").ToList();
        foreach (var marker in level.RoomObjects.Where(o => o.Type is EvidenceMarker or EvidenceMarker + "High"))
        {
            if (positions.Where(p => ReferenceEquals(marker.SourceRoom, p.SourceRoom))
                    .MinBy(p => Distance((marker.X, marker.Y), (p.X, p.Y))) is not { } point) continue;
            int kind = marker.Type != EvidenceMarker ? rng.Next(5, 9) : rng.Next(1, 10);
            if (marker.Type == EvidenceMarker && kind > 4) kind += 4;
            string suffix = kind == 12 ? "12_" : kind.ToString();
            if (Monsters.Find("Metadata/Monsters/LeagueBetrayal/LaboratoryEvidence" + suffix) is not { Supported: true } evidence
                || Monsters.Find(point.Type) is not { Supported: true } scientist)
                continue;
            uint id = await SpawnMonster(player, evidence, run.Level, MonsterRarity.Normal, marker.X, marker.Y,
                rotation: marker.Rotation, friendly: true, instanceOwned: true, scripted: true, nonBlocking: true,
                placement: MonsterPlacement.Established, owned: (_, body) =>
                {
                    body.DamageImmune = true;
                    body.ExcludedFromRemaining = true;
                    body.NoRewards = true;
                });
            if (id == 0) continue;
            positions.Remove(point);
            uint agent = await SpawnMonster(player, scientist, run.Level, MonsterRarity.Normal, point.X, point.Y,
                rotation: point.Rotation, placement: MonsterPlacement.Established);
            targets.Add(new(id, agent, (kind - 1) % 6));
            if (agent != 0 && scientist.GrantedEffects?.Contains(ReflectionSkill) == true) conduits.Add((agent, point));
        }
        if (targets.Count == 0) return;
        if (conduits.Count > 0) live.Beams = await PlaceReflectors(player, conduits, level.RoomObjects);
        run.Research = new(AreaTime(player), [.. targets], 0);
        await SyncResearchHud(player, run);
        Console.WriteLine($"[betrayal] Research: {targets.Count} evidence caches, {live.Beams?.Paths.Length ?? 0} reflection paths");
    }

    // 0x024e drives the Research evidence HUD (0x14038f8b0 / 0x140390540): primary is the minimum surviving
    // caches required (1), and values are 0..5 LabEvidence icon indices; an empty list clears the slots.
    static Task SyncResearchHud(Player player, BetrayalRun run, Player? only = null)
    {
        uint[] icons = run.Research is { } lab && !run.Failed
            ? [.. lab.Targets
                .Where(t => player.Area.Monsters.TryGetValue(t.Id, out var body) && !body.Dead && body.Life > 0)
                .Select(t => (uint)Math.Clamp(t.Icon, 0, 5))]
            : [];
        byte[] packet = InstanceBetrayal.StateList(icons.Length > 0 ? 1u : 0u, icons);
        string log = $"0x024e Research evidence HUD ({icons.Length} surviving)";
        return only is not null ? Send(only, packet, log) : Broadcast(player, packet, log);
    }

    static Task ClearResearchHud(Player player) =>
        Broadcast(player, InstanceBetrayal.StateList(0, []), "0x024e Research evidence HUD cleared");

    // BetrayalEvidence.ot has four damaged effects before destruction. Each scientist
    // destroys its assigned evidence over five pulses, unless killed. The interval and
    // one-survivor threshold are estimates. No marker means no invisible failure timer.
    static async Task<bool> ResearchFailed(Player player, BetrayalRun run, double now)
    {
        if (run.Research is not { Damage: < 5 } lab) return false;
        int damage = Math.Min(5, (int)((now - lab.Start) / 8));
        if (damage <= lab.Damage) return false;
        run.Research = lab with { Damage = damage };
        int lost = 0;
        foreach (var (id, agent, _) in lab.Targets)
        {
            if (player.Area.Monsters.GetValueOrDefault(agent) is not { Dead: false, Life: > 0, Hostile: true }
                || player.Area.Monsters.GetValueOrDefault(id) is not { Variety: { } variety } body) continue;
            if (damage == 5)
            {
                using (ProjectileMutation(player))
                {
                    body.Dead = true;
                    body.Life = 0;
                    player.Area.Monsters.Remove(id);
                    player.Area.MonstersVersion++;
                    player.Instance.World.MonsterOrigins.TryRemove(id, out _);
                }
                await SendWorldRemoval(player, id, "Betrayal evidence destroyed");
                lost++;
                continue;
            }
            body.Life = Math.Max(1u, (uint)((long)body.MaxLife * (5 - damage) / 5));
            await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, body.Life), "Betrayal evidence life");
            if ((body.States ?? variety.StateMachine) is { } states
                && variety.StateMachineComponentIndex is int index and >= 0)
            {
                body.States = states.Set("damaged", damage);
                if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = body.States } };
                await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)index, body.States), "Betrayal damaged evidence");
            }
        }
        bool allLost = lost == lab.Targets.Length;
        // When all evidence is lost, Retreat clears the Research HUD once.
        if (lost > 0 && !allLost) await SyncResearchHud(player, run);
        return allLost;
    }
}
