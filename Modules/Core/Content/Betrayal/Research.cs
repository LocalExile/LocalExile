using GameServer.Core.Protocol.Instance;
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
        var pylons = level.RoomObjects.Where(o => o.Type == BeamTarget).ToList();
        var beams = new List<Reflection>();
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
            targets.Add(new(id, agent));
            if (agent == 0 || scientist.GrantedEffects?.Contains(ReflectionSkill) != true) continue;
            var path = new List<Pylon>();
            var at = (point.X, point.Y);
            while (pylons.Where(p => ReferenceEquals(point.SourceRoom, p.SourceRoom))
                .MinBy(p => Distance(at, (p.X, p.Y))) is { } target)
            {
                pylons.Remove(target);
                uint anchor = player.Instance.World.TakeObjectId();
                if (!await SendWorldCreate(player, anchor, () => BetrayalWire.Create(anchor, BeamTarget, PylonBody(target)),
                    "0x02bb Research reflector", wake: true, awaitBirth: false)) continue;
                path.Add(new(anchor, target.X, target.Y));
                at = (target.X, target.Y);
            }
            if (path.Count != 0) beams.Add(new(agent, [.. path]));
        }
        if (targets.Count == 0) return;
        if (beams.Count != 0) live.Beams = new([.. beams]);
        run.Research = new(AreaTime(player), [.. targets], 0);
        Console.WriteLine($"[betrayal] Research: {targets.Count} evidence caches, {beams.Count} reflection paths");
    }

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
        foreach (var (id, agent) in lab.Targets)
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
        return lost == lab.Targets.Length;
    }
}
