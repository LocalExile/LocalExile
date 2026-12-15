using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string EvidenceMarker = "Metadata/Terrain/Leagues/Betrayal/Objects/BetrayalEvidenceMarker";
    const string Scientist = "Metadata/Monsters/LeagueBetrayal/LaboratoryScientist";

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
            if ((body.States ?? variety.StateMachine) is { } states && variety.ComponentsOrBase.ToList().IndexOf("StateMachine") is int index and >= 0)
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
