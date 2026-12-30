using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string EvidenceMarker = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalEvidenceMarker";
    const string Scientist = "Metadata/Monsters/LeagueBetrayal/LaboratoryScientist";
    const string PulseTotem = "Metadata/Monsters/LeagueBetrayal/LaboratoryScientistPulseTotem";
    const string ResearchPortalKey = "Betrayal.researchExit";
    const string ResearchPortalArt = "Metadata/Effects/Spells/portal/portal.ao";
    const double ResearchDrainSeconds = 40.0;
    const double ResearchHpIntervalSeconds = 1.0 / 30.0;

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
            catch (Exception ex) when (IsDisconnect(ex, player)) { }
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
        var totemRooms = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pulseTotemIds = new List<uint>();
        var pulseTotem = Monsters.Find(PulseTotem) is { Supported: true } pt ? pt : null;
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
            if (agent != 0 && pulseTotem is not null && marker.SourceRoom is { } room && totemRooms.Add(room))
            {
                var totemAt = player.Layout.Near((point.X + 4, point.Y));
                uint totemId = await SpawnMonster(player, pulseTotem, run.Level, MonsterRarity.Normal,
                    totemAt.X, totemAt.Y, scripted: true, nonBlocking: true,
                    placement: MonsterPlacement.Established, log: false,
                    owned: (_, body) => { body.ExcludedFromRemaining = true; body.NoRewards = true; });
                if (totemId != 0) pulseTotemIds.Add(totemId);
            }
            targets.Add(new(id, agent, (kind - 1) % 6));
            if (agent != 0 && scientist.GrantedEffects?.Contains(ReflectionSkill) == true) conduits.Add((agent, point));
        }
        if (targets.Count == 0) return;
        if (pulseTotemIds.Count > 0) live.ResearchPulseTotemIds = [.. pulseTotemIds];
        if (conduits.Count > 0) live.Beams = await PlaceReflectors(player, conduits, level.RoomObjects);
        double now = AreaTime(player);
        run.Research = new(now, [.. targets], 0);
        live.ResearchHp = new float[targets.Count];
        Array.Fill(live.ResearchHp, 1f);
        live.ResearchLastTick = now;
        live.ResearchLastBroadcast = now;
        await SyncResearchHud(player, run, liveHp: live.ResearchHp);
        Console.WriteLine(
            $"[betrayal] Research: {targets.Count} evidence caches, {totemRooms.Count} pulse totems, "
            + $"{live.Beams?.Paths.Length ?? 0} reflection paths");
    }

    static float[] SurvivingEvidenceFractions(Player player, BetrayalRun.Laboratory lab, float[]? liveHp)
    {
        var values = new List<float>(lab.Targets.Length);
        for (int i = 0; i < lab.Targets.Length; i++)
        {
            if (player.Area.Monsters.TryGetValue(lab.Targets[i].Id, out var body) && !body.Dead && body.Life > 0)
                values.Add(liveHp is not null && i < liveHp.Length
                    ? Math.Clamp(liveHp[i], 0f, 1f)
                    : body.MaxLife > 0 ? Math.Clamp((float)body.Life / body.MaxLife, 0f, 1f) : 1f);
        }
        return [.. values];
    }

    static float[] AllEvidenceFractions(Player player, BetrayalRun.Laboratory lab)
    {
        var values = new float[lab.Targets.Length];
        for (int i = 0; i < lab.Targets.Length; i++)
        {
            if (player.Area.Monsters.TryGetValue(lab.Targets[i].Id, out var body) && !body.Dead && body.Life > 0)
                values[i] = body.MaxLife > 0 ? Math.Clamp((float)body.Life / body.MaxLife, 0f, 1f) : 1f;
        }
        return values;
    }

    // 0x024e drives the Research evidence HUD (0x14038f8b0 / 0x140390540): primary is the minimum surviving
    // caches required (1), and values are 0..5 LabEvidence icon indices; an empty list clears the slots.
    static async Task SyncResearchHud(Player player, BetrayalRun run, Player? only = null, float[]? liveHp = null)
    {
        List<uint>? iconList = null;
        List<float>? fractionList = null;
        if (run.Research is { } lab && !run.Failed)
        {
            iconList = new List<uint>(lab.Targets.Length);
            fractionList = new List<float>(lab.Targets.Length);
            for (int i = 0; i < lab.Targets.Length; i++)
            {
                var t = lab.Targets[i];
                if (player.Area.Monsters.TryGetValue(t.Id, out var body) && !body.Dead && body.Life > 0)
                {
                    iconList.Add((uint)Math.Clamp(t.Icon, 0, 5));
                    fractionList.Add(liveHp is not null && i < liveHp.Length
                        ? Math.Clamp(liveHp[i], 0f, 1f)
                        : body.MaxLife > 0 ? Math.Clamp((float)body.Life / body.MaxLife, 0f, 1f) : 1f);
                }
            }
        }
        uint[] icons = iconList is { Count: > 0 } ? [.. iconList] : [];
        float[] fractions = fractionList is { Count: > 0 } ? [.. fractionList] : [];
        byte[] packet = InstanceBetrayal.StateList(icons.Length > 0 ? 1u : 0u, icons);
        string log = $"0x024e Research evidence HUD ({icons.Length} surviving)";
        if (only is not null) await Send(only, packet, log);
        else await Broadcast(player, packet, log);
        if (icons.Length > 0)
        {
            byte[] hpPacket = InstanceBetrayal.ResearchEvidenceHp(false, fractions);
            string hpLog = $"0x024d Research evidence HP ({fractions.Length} targets)";
            if (only is not null) await Send(only, hpPacket, hpLog);
            else await Broadcast(player, hpPacket, hpLog);
        }
    }

    static async Task ClearResearchHud(Player player, BetrayalRun? run = null, float[]? liveHp = null)
    {
        if (run?.Research is { } lab)
        {
            await Broadcast(player,
                InstanceBetrayal.ResearchEvidenceHp(true, SurvivingEvidenceFractions(player, lab, liveHp)),
                "0x024d Research evidence HP done");
        }
        await Broadcast(player, InstanceBetrayal.StateList(0, []), "0x024e Research evidence HUD cleared");
    }

    // BetrayalEvidence.ot has four damaged effects before destruction. Each scientist drains its assigned
    // evidence continuously over ResearchDrainSeconds (40s) while alive and hostile, streaming S→C 0x024d
    // at ~30 Hz (matching retail Map 1's 589-packet 6-float stream).
    static async Task<bool> ResearchFailed(Player player, Live live, double now)
    {
        var run = live.Run;
        if (run.Research is not { Damage: < 5 } lab) return false;
        if (live.ResearchHp is null || live.ResearchHp.Length != lab.Targets.Length)
        {
            live.ResearchHp = AllEvidenceFractions(player, lab);
            live.ResearchLastTick = now;
        }
        double dt = Math.Max(0, now - live.ResearchLastTick);
        live.ResearchLastTick = now;
        if (dt <= 0) return false;

        float drain = (float)(dt / ResearchDrainSeconds);
        int destroyed = 0, aliveTotal = 0;
        int maxDamageStage = lab.Damage;
        for (int i = 0; i < lab.Targets.Length; i++)
        {
            var (id, agent, _) = lab.Targets[i];
            if (player.Area.Monsters.GetValueOrDefault(id) is not { Dead: false, Life: > 0, Variety: { } variety } body)
            {
                live.ResearchHp[i] = 0f;
                continue;
            }
            aliveTotal++;
            if (player.Area.Monsters.GetValueOrDefault(agent) is not { Dead: false, Life: > 0, Hostile: true })
                continue;

            float prev = live.ResearchHp[i];
            float next = Math.Max(0f, prev - drain);
            live.ResearchHp[i] = next;
            if (next <= 0f)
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
                destroyed++;
                aliveTotal--;
                continue;
            }
            int prevStage = Math.Clamp((int)((1f - prev) * 5f), 0, 4);
            int nextStage = Math.Clamp((int)((1f - next) * 5f), 0, 4);
            if (nextStage > maxDamageStage) maxDamageStage = nextStage;
            uint newLife = Math.Max(1u, (uint)Math.Round(body.MaxLife * next));
            if (newLife != body.Life)
            {
                body.Life = newLife;
                if (nextStage != prevStage)
                    await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, body.Life), null);
            }
            if (nextStage > prevStage && (body.States ?? variety.StateMachine) is { } states
                && variety.StateMachineComponentIndex is int index and >= 0)
            {
                body.States = states.Set("damaged", nextStage);
                if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = body.States } };
                await SendWorldRecord(player, id, InstanceEntities.StateMachineUpdate(id, (byte)index, body.States),
                    "Betrayal damaged evidence");
            }
        }

        if (maxDamageStage != lab.Damage) run.Research = lab with { Damage = maxDamageStage };
        bool allLost = aliveTotal == 0;
        if (allLost)
        {
            run.Research = run.Research with { Damage = 5 };
            return true;
        }
        if (destroyed > 0) await SyncResearchHud(player, run, liveHp: live.ResearchHp);
        else if (now - live.ResearchLastBroadcast >= ResearchHpIntervalSeconds)
        {
            live.ResearchLastBroadcast = now;
            await Broadcast(player,
                InstanceBetrayal.ResearchEvidenceHp(false, SurvivingEvidenceFractions(player, lab, live.ResearchHp)),
                "");
        }
        return false;
    }
}
