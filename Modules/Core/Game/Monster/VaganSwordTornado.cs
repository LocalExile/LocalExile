using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal static bool IsVaganSwordTornado(int? variety, int? effect) => variety == 7367 && effect == 8864;

    internal static readonly EncounterRegistration VaganSwordTornadoRegistration = new(
        EncounterRegistration.AllAreas, nameof(VaganSwordTornadoes), ctx => new VaganSwordTornadoes(ctx.Area),
        CanRun: area => VaganTornadoesFor(area) is { Empty: false });

    static VaganSwordTornadoes? VaganTornadoesFor(GameArea area) =>
        TryGetLiveEncounter(area, nameof(VaganSwordTornadoes), out var live) ? (VaganSwordTornadoes)live : null;

    static Task StartVaganSwordTornado(Player player, uint owner, SpawnedMonster body, MonsterAttack attack, ushort sequence) =>
        player.Instance is null ? Task.CompletedTask
            : ((VaganSwordTornadoes)LiveEncounter(HostFor(player.Area), VaganSwordTornadoRegistration, player.Area, player))
                .Spawn(player, owner, body, attack, sequence);

    public static Task StopVaganSwordTornadoes(Player player, uint owner) =>
        VaganTornadoesFor(player.Area)?.RemoveOwner(player, owner) ?? Task.CompletedTask;

    sealed class VaganSwordTornadoes(GameArea area) : IEncounter
    {
        const double Life = 6, MoveEvery = .25;
        // shortcut: use the native secondary duration for the contact cadence and 12 cells/s for drift until measured.
        const double HitEvery = 1.5, MoveStep = 3;

        sealed class Tornado(uint owner, SpawnedMonster body, MonsterAttack attack, ushort sequence, (int X, int Y) at, double now)
        {
            public readonly uint Owner = owner;
            public readonly SpawnedMonster Body = body;
            public readonly MonsterAttack Attack = attack;
            public readonly ushort Sequence = sequence;
            public readonly double Ends = now + Life;
            public (int X, int Y) From = at, To = at;
            public double MoveAt = now, NextHit = now + HitEvery;
            public volatile bool Created;

            public (int X, int Y) Position(double time) => ArenaHazards.Toward(From, To,
                ArenaHazards.Distance(From, To) * Math.Clamp((time - MoveAt) / MoveEvery, 0, 1));
        }

        readonly ConcurrentDictionary<uint, Tornado> winds = new();
        public bool Empty => winds.IsEmpty;
        public bool NeedsBind => false;
        public Task Bind(Player _) => Task.CompletedTask;
        public Task Leaving(Player _) => Task.CompletedTask;

        bool OwnerFighting(uint owner, SpawnedMonster body) =>
            !body.Dead && body.Life > 0 && ReferenceEquals(area.Monsters.GetValueOrDefault(owner), body)
            && (body.LifePhases is not { } phases || (!phases.Active && !phases.CanBegin(body.Life, body.MaxLife)));

        public async Task Spawn(Player runner, uint owner, SpawnedMonster body, MonsterAttack attack, ushort sequence)
        {
            if (runner.Instance is not { } instance) return;
            double now = AreaTime(runner);
            var at = body.Walk.Position(now);
            uint id = instance.World.TakeObjectId();
            var wind = new Tornado(owner, body, attack, sequence, at, now);
            winds[id] = wind;
            bool Current() => CurrentGameWork && ReferenceEquals(runner.Area, area)
                && winds.ContainsKey(id) && OwnerFighting(owner, body);
            // shortcut: share Daresso's sword-tornado art until the Vagan action's own effect is resolved.
            if (await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, DaressoKaomEncounters.SwordTornadoArt).Blob()),
                "Vagan Sword Tornado", still: Current, wake: true, awaitBirth: false))
                wind.Created = true;
            else
                winds.TryRemove(id, out _);
        }

        public async Task Step(Player runner, double now)
        {
            if (runner.Paused) return;
            foreach (var (id, wind) in winds)
            {
                bool Current() => CurrentGameWork && winds.ContainsKey(id) && OwnerFighting(wind.Owner, wind.Body)
                    && ReferenceEquals(runner.Area, area) && AreaTime(runner) < wind.Ends;
                if (now >= wind.Ends || !OwnerFighting(wind.Owner, wind.Body))
                {
                    await Remove(runner, id);
                    continue;
                }
                if (!wind.Created || !Current()) continue;
                bool hit = now >= wind.NextHit;
                bool move = now >= wind.MoveAt + MoveEvery;
                if (!hit && !move) continue;

                var at = wind.Position(now);
                var peers = CampaignBossHelpers.ActivePlayers(runner);
                if (hit)
                {
                    wind.NextHit += (Math.Floor((now - wind.NextHit) / HitEvery) + 1) * HitEvery;
                    foreach (var peer in peers)
                    {
                        if (peer.PlayerUpdatesState is not PlayerUpdatesState updates) continue;
                        await AsPlayer(peer, updates, () => MonsterDetachedAreaHit(peer, wind.Owner, wind.Body,
                            wind.Attack, at, wind.Attack.AreaRadius, wind.Sequence,
                            () => Current() && !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area)));
                    }
                }
                if (!move || !Current()) continue;
                wind.MoveAt = now;
                wind.From = wind.To = at;
                var target = peers.Where(p => p.PlayerLife > 0 && !InGracePeriod(p))
                    .MinBy(p => ArenaHazards.Distance(at, p.Walk.Position(now)));
                if (target is null) continue;
                var goal = ArenaHazards.Toward(at, target.Walk.Position(now), MoveStep);
                foreach (var cell in ClientPathfinder.Line(at, goal))
                {
                    if (cell == at) continue;
                    if (runner.Barrier.Contains(cell) || !runner.Layout.WalkableFor(cell.X, cell.Y, 0)) break;
                    wind.To = cell;
                }
                if (wind.To != at)
                    await SendWorldRecord(runner, id,
                        InstanceProtocol.MoveTo(id, wind.To.X, wind.To.Y, (float)MoveEvery, InstanceProtocol.FollowTerrain),
                        null, still: Current);
            }
        }

        public async Task RemoveOwner(Player player, uint owner)
        {
            foreach (var (id, wind) in winds)
                if (wind.Owner == owner) await Remove(player, id);
        }

        async Task Remove(Player player, uint id)
        {
            if (winds.TryRemove(id, out _))
                await SendWorldRemoval(player, id, "Vagan Sword Tornado ended");
        }

        public void Stop()
        {
            foreach (uint id in winds.Keys)
                if (winds.TryRemove(id, out _))
                    area.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id), "Vagan Sword Tornado unloaded");
        }
    }
}
