using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

namespace GameServer.Modules.Abyss;

public sealed partial class AbyssEncounter
{
    const string Phylactery = "Metadata/Monsters/AbyssTwoLeague/AbyssLichBossTotem";
    const string SpireMarker = "Metadata/Monsters/ReligiousTemplar/AbyssLichBoss/AbyssCrystalTotemMarker";
    const int LichBeamEffect = 7792; // GSAbyssLichBossPhylacteryBeam
    const ushort LichBeamArt = 16; // MiscBeams.PhylacteralLinkBeam

    static readonly RuleTable<GameArea, LichBeamFight> LichBeams = new();

    sealed class LichBeamLane((int X, int Y) from, (int X, int Y) to)
    {
        public readonly (int X, int Y) From = from;
        public readonly (int X, int Y) To = to;
        public uint FromId;
        public uint ToId;
    }

    sealed class LichBeamFight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public InstanceState? Instance;
        public LichBeamLane[]? Lanes;
        public int Cursor;
        public uint Beam;
        public double NextAt;
        public double HitAt;
        public double EndAt;
        public ((int X, int Y) From, (int X, int Y) To)? ActiveLane;
    }

    /// <summary>Removes in-flight beam objects from clients before the module's RuleTables are emptied on unload.</summary>
    internal static void CleanupLichBeams()
    {
        foreach (var (_, fight) in LichBeams.ToArray())
        {
            uint beam = fight.Beam;
            fight.Beam = 0;
            fight.ActiveLane = null;
            if (beam == 0 || fight.Instance is not { } instance) continue;
            _ = SendToAreaMembers(instance.PlayersExcept(0).Where(p => !p.Closed && !p.LeavingArea),
                member => SendWorldRemoval(member, beam, "Abyss Lich beam removed on module unload"));
        }
        LichBeams.Clear();
    }

    internal static async Task AdvanceLichBeams(Player player)
    {
        if (player.Layout.Id != "AbyssLeagueBoss" || !Current(player) || player.Paused || !IsMonsterRunner(player))
            return;
        var area = player.Area;
        var fight = LichBeams.GetValue(area, _ => new());
        fight.Instance ??= player.Instance;
        if (!fight.Gate.Wait(0)) return;
        try
        {
            const string lich = "Metadata/Monsters/ReligiousTemplar/AbyssLichBoss1";
            var (bossId, boss) = area.Monsters.FirstOrDefault(entry =>
                entry.Value.Variety?.Id == lich && entry.Value.Rarity == MonsterRarity.Unique && !entry.Value.Dead && entry.Value.Life > 0);
            bool Active() => Current(player) && ReferenceEquals(player.Area, area) && boss != null && !boss.Dead && boss.Life > 0;
            IEnumerable<Player> Peers() => player.Instance.PlayersExcept(player.Id).Prepend(player)
                .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance).Distinct().ToList();
            double now = AreaTime(player);
            if (fight.Beam != 0 && (!Active() || now >= fight.EndAt))
            {
                uint beamId = fight.Beam;
                fight.Beam = 0;
                fight.ActiveLane = null;
                await SendToAreaMembers(Peers(), peer => SendWorldRemoval(peer, beamId, null));
            }
            if (boss is null || !Active()) return;

            if (fight.ActiveLane is { } active)
            {
                if (now < fight.HitAt) return;
                fight.ActiveLane = null;
                var attack = BossKits.AttackFor(player, boss.Variety!, boss.Level, LichBeamEffect, boss.Attack?.SkillId ?? 0x4000)
                    with { Spell = true, Scripted = true };
                bool Inside((int X, int Y) at) => AbyssCrystalSpires.OnLine(at, active.From, active.To, 3);
                foreach (var peer in Peers())
                    await ArenaHazards.Hit(peer, bossId, boss, attack, Inside, Active);
                return;
            }

            if (fight.Beam != 0 || now < fight.NextAt
                || MonsterAsleep(player, bossId) || !Peers().Any(p => p.PlayerLife > 0 && !p.Paused
                    && !InGracePeriod(p) && Dist(boss.Walk.Position(now), p.Walk.Position(now)) <= 100))
                return;
            fight.Lanes ??= LichBeamLanes(player);
            if (fight.Lanes.Length == 0 || Monsters.Find(Phylactery) is not { Supported: true } variety || variety.Id != Phylactery)
                return;

            var lane = fight.Lanes[fight.Cursor];
            lane.FromId = await EnsureSpire(lane.FromId, lane.From);
            lane.ToId = await EnsureSpire(lane.ToId, lane.To);
            if (!Active() || !area.Monsters.TryGetValue(lane.FromId, out var fromSpire)
                || !area.Monsters.TryGetValue(lane.ToId, out var toSpire)) return;

            var from = fromSpire.Walk.Position(now);
            var to = toSpire.Walk.Position(now);
            var beam = new BeamEffectObject(from.X, from.Y, lane.FromId,
                to.X * BeamEffectObject.WorldPerCell, to.Y * BeamEffectObject.WorldPerCell, lane.ToId, LichBeamArt);
            uint id = player.TakeObjectId();
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), still: Active, wake: true)) return;

            double shownAt = AreaTime(player);
            // ESTIMATED: pulse timing and width are provisional until an original encounter capture is available.
            fight.Beam = id;
            fight.ActiveLane = (from, to);
            fight.HitAt = shownAt + .7;
            fight.EndAt = shownAt + 1.25;
            fight.NextAt = shownAt + 5;
            fight.Cursor = (fight.Cursor + 1) % fight.Lanes.Length;

            Task<uint> EnsureSpire(uint existing, (int X, int Y) at)
            {
                // Re-create a dead/corpse spire instead of reusing its id (the lane's old totem may be gone after a kill).
                if (existing != 0 && area.Monsters.TryGetValue(existing, out var current) && !current.Dead && current.Life > 0)
                    return Task.FromResult(existing);
                // After a hot reload the lane ids are cleared while the arena's spires persist: adopt the living spire
                // still standing at this marker instead of spawning a duplicate.
                double now = AreaTime(player);
                foreach (var (id, mon) in area.Monsters)
                    if (!mon.Dead && mon.Life > 0 && mon.NoRewards && mon.DamageImmune && mon.Variety?.Id == Phylactery
                        && Dist(mon.Walk.Position(now), at) <= 3)
                        return Task.FromResult(id);
                return SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                    log: false, instanceOwned: true, scripted: true, nonBlocking: true, unrisen: false, ownedCurrent: Active,
                    owned: (_, spire) => { spire.NoRewards = true; spire.DamageImmune = true; });
            }
        }
        finally { fight.Gate.Release(); }
    }

    static LichBeamLane[] LichBeamLanes(Player player)
    {
        var markers = player.Layout.Level?.RoomObjects ?? [];
        var farSide = markers.Where(o => o.Type == SpireMarker + "2").Select(o => (o.X, o.Y)).ToList();
        var lanes = new List<LichBeamLane>();
        foreach (var marker in markers.Where(o => o.Type == SpireMarker))
        {
            if (farSide.Count == 0) break;
            var from = (marker.X, marker.Y);
            var to = farSide.MaxBy(at => Dist(from, at));
            farSide.Remove(to);
            lanes.Add(new(from, to));
        }
        return [.. lanes];
    }
}
