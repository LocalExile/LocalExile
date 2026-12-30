using GameServer.Core.Protocol.Instance;
using static Game;

internal sealed partial class EaterOfWorldsFight
{
    const string StalkerType = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrb";
    // The first delay is provisional, from the Uber capture implementation in #2780.
    const double FirstStalkers = 13.5, StalkerInterval = 30;
    const int StalkerLimit = 18;
    readonly InstanceWorld stalkerWorld = player.Instance.World;
    readonly List<SpawnedMonster> stalkers = [];
    double nextStalkerWave, nextStalkerMove;
    int stalkerWaveSize = 3;

    void ResumeStalkers(double delay)
    {
        if (nextStalkerWave > 0) nextStalkerWave += delay;
        if (nextStalkerMove > 0) nextStalkerMove += delay;
    }

    async Task TickStalkers(Player player, double now, Player[] watchers)
    {
        if (nextStalkerWave == 0) nextStalkerWave = now + FirstStalkers;
        if (now >= nextStalkerWave && stalkers.Count < StalkerLimit)
        {
            nextStalkerWave = now + StalkerInterval;
            await SpawnStalkers(player, Math.Min(stalkerWaveSize, StalkerLimit - stalkers.Count));
            stalkerWaveSize = Math.Min(6, stalkerWaveSize + 1);
        }

        if (stalkers.Count == 0) return;
        var viewers = Present();
        if (now >= nextStalkerMove)
        {
            nextStalkerMove = now + DrownOrbs.ChaseInterval;
            var targets = watchers.Where(DrownOrbs.CanTarget).ToArray();
            foreach (var orb in stalkers.ToArray())
            {
                if (!Running) return;
                var at = orb.Walk.Position(now);
                var target = targets.MinBy(p => Distance(at, p.Walk.Position(now)));
                if (target is null) break;
                var to = DrownOrbs.Stalk(target, at, now);
                if (to == at) continue;
                // Keep the native actor's walk in sync for contacts and late entrants.
                orb.Walk.Slide(to.X, to.Y, DrownOrbs.ChaseInterval, now);
                await SendVisual(viewers, peer => SendWorldRecord(peer, orb.ObjectId,
                    InstanceProtocol.MoveTo(orb.ObjectId, to.X, to.Y, (float)DrownOrbs.ChaseInterval,
                        InstanceProtocol.FollowTerrain), null));
            }
        }
        foreach (var peer in viewers)
        {
            if (!Running || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) continue;
            var at = peer.Walk.Position(now);
            bool touching = stalkers.Exists(orb => DrownOrbs.InReach(at, orb.Walk.Position(now)));
            await drowning.Step(peer, id, now, touching);
        }
    }

    async Task SpawnStalkers(Player player, int count)
    {
        if (Monsters.Find(StalkerType) is not { Supported: true } variety) return;
        RegisterEaterType((ushort)variety.Row, boss.Level);
        var sites = CampaignBossHelpers.AreaPlacements(player).Of(StalkerType + "Spawner")
            .Select(p => (p.X, p.Y)).ToArray();
        AreaRng(player).Shuffle(sites.AsSpan());
        var centre = Stage(player);
        var placed = new List<(int X, int Y)>();
        // Prefer the arena's spawners. Several can lie outside the walkable mask.
        for (int i = 0; i < sites.Length + 24 && placed.Count < count; i++)
        {
            var at = i < sites.Length ? sites[i] : Polar(centre, Math.Tau * (i - sites.Length) / 24, 65);
            if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)
                || placed.Exists(p => DrownOrbs.InReach(p, at))) continue;
            if (!await SpawnStalker(variety, at)) break;
            placed.Add(at);
        }
    }

    async Task<bool> SpawnStalker(MonsterCatalog.Variety variety, (int X, int Y) at)
    {
        var viewers = Present();
        bool Current(Player p) => Running && !boss.Dead && boss.Life > 0 && !p.LeavingArea
            && !Program.OutputEnded(p) && ReferenceEquals(p.Area, area);
        // Spawn once for the instance. Prefer a shared frame and retry on another connection
        // only if the roster callback never ran.
        foreach (var producer in viewers.OrderByDescending(InAreaFrame))
        {
            if (!Current(producer)) continue;
            uint actor = 0;
            try
            {
                if (!await EnsureDirectType(producer, (ushort)variety.Row, boss.Level)) continue;
                await SpawnMonster(producer, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                    extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1), (Stat.BaseDealNoDamage, 1)],
                    placement: MonsterPlacement.Established, scripted: true, nonBlocking: true, instanceOwned: true,
                    ownedCurrent: () => Current(producer), owned: (key, body) =>
                    {
                        actor = key;
                        body.SummonerId = id;
                        body.NoRewards = body.ExcludedFromRemaining = true;
                        body.NonTargetable = body.ProjectileUntargetable = true;
                        body.DamageImmune = body.EntranceGrace = true;
                        stalkers.Add(body);
                    });
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(producer, ex)) { }
            if (actor == 0) continue;
            if (!stalkerWorld.MonsterOrigins.TryGetValue(actor, out var origin)) return false;

            await SendVisual(viewers.Where(p => p != producer && !InAreaFrame(p)), async peer =>
            {
                if (!await EnsureDirectType(peer, origin.Row, origin.Level)) return;
                await SendWorldCreate(peer, actor, () => InstanceEntities.CreateObject(actor, origin.Type,
                    origin.Object.Blob()), still: () => Current(peer), wake: true, awaitBirth: false);
            });
            return true;
        }
        return false;
    }

    async Task ClearStalkers()
    {
        var direct = Present().Where(p => !InAreaFrame(p)).ToArray();
        var bodies = stalkers.ToArray();
        StopStalkers();
        foreach (var body in bodies)
            await SendVisual(direct, peer => SendWorldRemoval(peer, body.ObjectId));
    }

    void StopStalkers()
    {
        if (stalkers.Count == 0) return;
        var bodies = stalkers.ToArray();
        stalkers.Clear();
        var world = stalkerWorld;
        void Remove(GameArea arena)
        {
            foreach (var body in bodies)
            {
                uint key = body.ObjectId;
                if (!ReferenceEquals(arena.Monsters.GetValueOrDefault(key), body)) continue;
                arena.Monsters.Remove(key);
                world.MonsterOrigins.TryRemove(key, out _);
                arena.Delta.RemoveSharedObject(key, InstanceProtocol.RemoveObject(key));
            }
        }
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }
}
