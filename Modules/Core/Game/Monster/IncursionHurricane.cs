using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int IncursionHurricane = 8860;
    static bool IsIncursionHurricane(int variety) => variety is 3274 or 3275;

    static async Task StartIncursionHurricane(Player player, uint id, SpawnedMonster hazard, MonsterCatalog.Variety variety,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        var stats = GolemData.Skill(SkillsFor(player), IncursionHurricane, hazard.Level).Stats;
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        double radius = SkillArea.Radius(12, key => stats.GetValueOrDefault(key), spell: true) * hazard.Effects.AreaScaleFactor;
        double ends = AreaTime(player) + duration;
        hazard.ExpiresAt = ends;
        var attack = BossKits.AttackFor(player, variety, hazard.Level, IncursionHurricane, 0x4000)
            with { Effect = IncursionHurricane, Spell = true, CannotStun = true };
        var frames = player.Frames;
        var area = player.Area;
        var contacts = new Dictionary<uint, double>();
        int turn = variety.Row == 3274 ? -1 : 1;
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X) + turn * Math.PI / 8;
        double nextMove = 0;
        const string art = "Metadata/Effects/Spells/monsters_effects/League_Incursion/Vaal_Architects/spells/ultimate_spells/lightning_hurricane/hurricane/lightning_hurricane.ao";
        uint visualId = player.TakeObjectId();
        var visual = new EffectObject(origin.X, origin.Y, art) { Parent = id };
        bool presented = await SendWorldCreate(player, visualId, () => InstanceEntities.CreateObject(visualId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()), wake: true, awaitBirth: false,
            still: () => MonsterPresent(player, id, hazard) && !hazard.Dead && AreaTime(player) < ends);
        SendAfter(player, .05, Step);

        async Task Step()
        {
            var viewer = frames.Players().FirstOrDefault(peer => ReferenceEquals(peer.Area, area)
                && !peer.Closed && !peer.LeavingArea);
            if (viewer is null) return;
            double now = AreaTime(viewer);
            bool Current() => AreaTime(viewer) < ends && MonsterPresent(viewer, id, hazard) && !hazard.Dead;
            if (!Current())
            {
                if (presented) await SendWorldRemoval(viewer, visualId);
                if (now >= ends && MonsterPresent(viewer, id, hazard))
                    await RetireSummonedMonsters(viewer, [id], "hurricane expires");
                return;
            }

            var at = hazard.Walk.Position(now);
            const double stride = .5;
            if (now >= nextMove)
            {
                nextMove = now + stride;
                var end = at;
                for (int attempt = 0; attempt < 8 && end == at; attempt++)
                {
                    double angle = heading + attempt * turn * Math.PI / 4;
                    var candidate = ((int)Math.Round(at.X + Math.Cos(angle) * variety.MovementSpeed * stride),
                        (int)Math.Round(at.Y + Math.Sin(angle) * variety.MovementSpeed * stride));
                    if (!ClearRoute(candidate)) continue;
                    end = candidate;
                    heading = angle + turn * Math.PI / 12;
                }
                if (end != at)
                    await SendWorldRecord(viewer, id, [], null, atGate: () =>
                    {
                        if (!Current()) return null;
                        hazard.Walk.Slide(end.X, end.Y, stride, now);
                        return InstanceProtocol.ActionStarted(id, at.X, at.Y, end.X, end.Y,
                            AtlasBosses.MoveSkill, hazard.NextSequence(), viewer.MonsterOrderFlags);
                    });

                bool ClearRoute((int X, int Y) candidate)
                {
                    int steps = Math.Max(Math.Abs(candidate.X - at.X), Math.Abs(candidate.Y - at.Y));
                    for (int step = 1; step <= steps; step++)
                    {
                        double t = step / (double)steps;
                        var point = ((int)Math.Round(at.X + (candidate.X - at.X) * t),
                            (int)Math.Round(at.Y + (candidate.Y - at.Y) * t));
                        if (!viewer.Layout.WalkableFor(point.Item1, point.Item2, 0) || viewer.Barrier.Contains(point)) return false;
                    }
                    return true;
                }
            }

            foreach (var peer in frames.Players())
            {
                if (!ReferenceEquals(peer.Area, area) || peer.Closed || peer.LeavingArea) continue;
                await ArenaHazards.Hit(peer, id, hazard, attack,
                    point => ArenaHazards.Distance(point, hazard.Walk.Position(AreaTime(peer))) <= radius,
                    Current, minionFactor: 1, actorSource: true, affectsMinions: true, contact: target =>
                    {
                        if (now < contacts.GetValueOrDefault(target)) return false;
                        contacts[target] = now + .33;
                        return true;
                    });
            }
            SendAfter(viewer, .05, Step);
        }
    }
}
