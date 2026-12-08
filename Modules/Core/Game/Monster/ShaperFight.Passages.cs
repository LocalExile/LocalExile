using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;

sealed partial class ShaperFight
{
    const string PassageBossMarker = "Metadata/QuestObjects/Shaper/ShaperGauntletBossMarker";
    const string PortalArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/shaper_portal/rig.ao";
    const string FirstPassageBoss = "Metadata/Monsters/Undying/CityStalkerFemaleShaperBoss1";
    const string SecondPassageBoss = "Metadata/Monsters/Undying/CityStalkerFemaleShaperBoss2";
    static readonly string[] PortalMonsters =
    [
        "Metadata/Monsters/Undying/CityStalkerMaleWorkerColdShaperMinion",
        "Metadata/Monsters/Undying/CityStalkerMaleFreezingPulse2ShaperMinion",
        "Metadata/Monsters/Grappler/GrapplerShaperMinion",
    ];

    internal readonly record struct PassageRoute((int X, int Y) Start, (int X, int Y) End);
    sealed class Passage(GameArea area, PassageRoute route, uint guardId, SpawnedMonster guard, double releaseAt)
    {
        public readonly GameArea Area = area;
        public readonly PassageRoute Route = route;
        public readonly uint GuardId = guardId;
        public readonly SpawnedMonster Guard = guard;
        public readonly double ReleaseAt = releaseAt;
        public readonly HashSet<Player> Sent = [];
        public readonly HashSet<Player> Banished = [];
        public readonly HashSet<Player> Returned = [];
        public uint PortalId;
        public AreaTransitionObject? Portal;
    }

    static readonly RuleTable<GameArea, ShaperFight> ReturnPortals = new();
    Passage? passage;
    uint monsterPortal;
    (int X, int Y) monsterPortalAt;
    double monsterPortalUntil, nextPortalMonster, nextMonsterPortal;
    int portalDamageTaken;

    bool OrdinaryShaper(Player player) => Variety.Id == AtlasBosses.Shaper
        && player.Layout.Id is "MapWorldsShapersRealm" or "MapAtlasShapersRealm";

    internal static PassageRoute[] FindPassages(ServerLevels.Level level)
    {
        var result = new List<PassageRoute>();
        foreach (var record in level.Records)
        {
            var start = record.Rooms.FirstOrDefault(room => room.Room.Path.EndsWith("/gauntlet_begin.arm", StringComparison.OrdinalIgnoreCase));
            var end = record.Rooms.FirstOrDefault(room => room.Room.Points.Any(point => point.Name == PassageBossMarker));
            if (start is null || end is null) continue;
            var marker = end.Room.Points.First(point => point.Name == PassageBossMarker);
            var pad = start.Room.Points.FirstOrDefault(point => point.Name == "telepad");
            if (pad is null) continue;
            var from = AreaObjects.Place(start, pad.X, pad.Y, pad.Angle);
            var to = AreaObjects.Place(end, marker.X, marker.Y, marker.Angle);
            result.Add(new((from.X, from.Y), (to.X, to.Y)));
        }
        return result.ToArray();
    }

    async Task<bool> StepPassage(Player player, double now)
    {
        if (!OrdinaryShaper(player) || Phases is not { NextPercent: 50 or 25 } phase) return false;
        if (passage is null)
        {
            if (intermission || player.Layout.Level is not { } level) return false;
            var routes = FindPassages(level);
            int index = phase.NextPercent == 50 ? 0 : 1;
            if (index >= routes.Length
                || Monsters.Find(index == 0 ? FirstPassageBoss : SecondPassageBoss) is not { Supported: true } guard) return false;
            var route = routes[index];
            route = new(player.Layout.Near(route.Start), player.Layout.Near(route.End));
            if (!player.Layout.WalkableFor(route.Start.X, route.Start.Y, 0)
                || !player.Layout.WalkableFor(route.End.X, route.End.Y, 0)) return false;
            SpawnedMonster? spawnedGuard = null;
            uint guardId = await SpawnMonster(player, guard, boss.Level, MonsterRarity.Unique, route.End.X, route.End.Y,
                instanceOwned: true, owned: (_, m) =>
                {
                    m.NoRewards = true;
                    spawnedGuard = m;
                });
            if (guardId == 0 || spawnedGuard is null) return false;
            double cast = Attack(player, AtlasBosses.ShaperTeleportPlayerEffect).Seconds;
            passage = new(player.Area, route, guardId, spawnedGuard, now + cast);
            beamUntil = now;
            SwingWith(player, Attack(player, AtlasBosses.ShaperTeleportPlayerEffect) with { NoContact = true },
                AtlasBosses.ShaperTeleportPlayerEffect);
            await Shield(player, true);
            return true;
        }

        var active = passage;
        if (now < active.ReleaseAt) return true;
        foreach (var peer in Watchers())
        {
            lock (active.Banished)
                if (!active.Banished.Add(peer)) continue;
            _ = AreaFrames.Start(async () =>
            {
                if (!await FadeTeleportPlayer(peer, active.Route.Start, "Shaper passage",
                    still: () => ReferenceEquals(passage, active) && peer.PlayerLife > 0))
                    lock (active.Banished) active.Banished.Remove(peer);
            });
        }

        if (!active.Guard.Dead && active.Guard.Life > 0) return true;
        if (active.Portal is not { } portal)
        {
            var at = player.Layout.Near((active.Route.End.X + 5, active.Route.End.Y));
            active.PortalId = player.TakeObjectId();
            portal = new(at.X, at.Y, player.Layout.Hash, PortalArt) { Kind = 1, TeleportTo = Stage(player) };
            active.Portal = portal;
            ReturnPortals.AddOrUpdate(active.Area, this);
        }
        foreach (var peer in Watchers())
        {
            if (active.Sent.Contains(peer)) continue;
            if (await SendWorldCreate(peer, active.PortalId, () => InstanceEntities.CreateObject(active.PortalId,
                InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath), portal.Blob()),
                "[Shaper] open passage return portal", wake: true, awaitBirth: false))
                active.Sent.Add(peer);
        }

        bool everyoneReturned;
        lock (active.Returned)
            everyoneReturned = active.Returned.Count > 0 && Watchers().All(active.Returned.Contains);
        if (everyoneReturned)
        {
            await ClearPassage(player);
            await Shield(player, false);
            EndIntermission();
            busyUntil = now + 1;
        }
        return true;
    }

    internal static async Task<bool> UseReturnPortal(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!ReturnPortals.TryGetValue(player.Area, out var fight) || fight.passage is not { Portal: { } portal } active
            || use.TargetId != active.PortalId) return false;
        if (!TryBeginObjectWalk(player, requestedAt, portal.GridX, portal.GridY, AreaTransitionObjectSize, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, portal.GridX,
                portal.GridY, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        bool Current() => ReferenceEquals(fight.passage, active) && PlayerActionCurrent(player, action) && player.PlayerLife > 0;
        try
        {
            if (Current() && PlayerWalk.InWalkUpRange(stop, (portal.GridX, portal.GridY), AreaTransitionObjectSize)
                && portal.TeleportTo is { } destination && await FadeTeleportPlayer(player, player.Layout.Near(destination),
                    "Shaper passage return", Current))
                lock (active.Returned) active.Returned.Add(player);
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    async Task ClearPassage(Player player)
    {
        if (passage is not { } active) return;
        passage = null;
        ReturnPortals.Remove(active.Area);
        if (active.Area.Monsters.TryGetValue(active.GuardId, out var guard) && !guard.Dead && guard.Life > 0)
        {
            lock (active.Area.Monsters)
            {
                guard.ActionGeneration++;
                active.Area.Monsters.Remove(active.GuardId);
                player.Instance.World.MonsterOrigins.TryRemove(active.GuardId, out _);
            }
            await All(InstanceProtocol.RemoveObject(active.GuardId));
        }
        if (active.PortalId != 0) await All(InstanceProtocol.RemoveObject(active.PortalId));
    }

    async Task<bool> TryOpenMonsterPortal(Player player, double now)
    {
        if (!OrdinaryShaper(player)) return false;
        if (nextMonsterPortal == 0) nextMonsterPortal = now + 15;
        if (now < nextMonsterPortal) return false;
        int duration = GolemData.Skill(SkillsFor(player), AtlasBosses.ShaperPortalWarpEffect, boss.Level)
            .Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (duration <= 0) return false;

        var centre = Stage(player);
        monsterPortalAt = player.Layout.Near((centre.X + 18, centre.Y));
        monsterPortalUntil = now + duration / 1000d;
        nextPortalMonster = now + 2;
        nextMonsterPortal = monsterPortalUntil + 25;
        await Teleport(player, monsterPortalAt, now);
        if (Phases is { } phase)
        {
            portalDamageTaken = phase.DamageTakenPercent;
            phase.DamageTakenPercent = 0;
        }
        await Shield(player, true);
        SwingWith(player, Attack(player, AtlasBosses.ShaperPortalWarpEffect) with { NoContact = true }, AtlasBosses.ShaperPortalWarpEffect);
        monsterPortal = await Effect(player, monsterPortalAt, PortalArt, duration / 1000d);
        busyUntil = monsterPortalUntil;
        return true;
    }

    async Task TickMonsterPortal(Player player, double now)
    {
        if (monsterPortal == 0) return;
        if (now >= monsterPortalUntil || Watchers().Length == 0)
        {
            await CloseMonsterPortal(player);
            return;
        }
        if (!player.AiEnabled || now < nextPortalMonster) return;
        nextPortalMonster = now + 2;
        string path = PortalMonsters[AreaRng(player).Next(PortalMonsters.Length)];
        if (Monsters.Find(path) is { Supported: true } variety)
            await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, monsterPortalAt.X, monsterPortalAt.Y,
                instanceOwned: true, owned: (_, m) => m.NoRewards = true);
    }

    protected override void OnStop()
    {
        if (passage is not { } active) return;
        passage = null;
        ReturnPortals.Remove(active.Area);
    }

    async Task CloseMonsterPortal(Player player)
    {
        if (monsterPortal == 0) return;
        uint old = monsterPortal;
        monsterPortal = 0;
        if (Phases is { } phase) phase.DamageTakenPercent = portalDamageTaken;
        busyUntil = 0;
        if (IsShielding) await Shield(player, false);
        if (effects.Any(effect => effect.Id == old)) await RemoveEffect(old);
    }
}
