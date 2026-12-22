using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    // Brine Rot (Velka Bloodline) triggers Drowning Domain when allocated: 30% of the damage over time that an enemy takes within
    // the Domain is stored on it, from any source, and it loses that much life at once when it leaves (the passive's reminder
    // text). The radius is the aura's own (BuffTemplates "BrineRotAura": 50 cells = 5 m) and no area of effect stat moves it. The
    // loss is no hit and no damage: energy shield, resistances and culling have no part in it, but it can kill.
    const int BrineRotRadius = 50;
    const double BrineRotShare = .3;
    const uint BrineRotZone = 1;

    // One store per enemy: where the Domains of two players overlap, it counts once and is lost when the last one is left.
    sealed class BrineRotStore(GameArea area, uint buffSource)
    {
        public readonly GameArea Area = area;
        public readonly uint BuffSource = buffSource;
        public readonly List<Player> Domains = [];
        public double Stored;
    }

    static readonly RuleTable<SpawnedMonster, BrineRotStore> BrineRotStores = new();
    static readonly RuleTable<Player, GameArea> DrowningDomains = new();
    // Set by the first Domain of this load: until then no tick of damage over time looks for a store.
    static volatile bool anyBrineRot;

    static readonly Lazy<string?> BrineRotLossArt = new(() => ClientTables.TableOrEmpty("MiscAnimated")
        .Where(r => r.Text("Id") == "BrinerotAuraLeavingHit").Select(r => r.TextOrNull("AOFile")).FirstOrDefault());
    static ushort BrineRotBuffRow => BuffRows.Find("brine_rot");
    static ushort BrineRotAuraRow => BuffRows.Find("brine_rot_aura");

    // The Domain follows the player while they are alive and have the passive. Run with the player's other enemy auras.
    static void SyncDrowningDomain(Player player, bool active, (int X, int Y) here)
    {
        bool mapped = DrowningDomains.TryGetValue(player, out var mappedArea);
        bool had = mapped && ReferenceEquals(mappedArea, player.Area);
        if (!active && !mapped) return;
        if (active) anyBrineRot = true;
        SyncZones(player, player.Id, ZoneKind.DrowningDomain, active ? [(BrineRotZone, BrineRotRadius, here)] : [],
            new(ReachesHostileMonsters(player, body: false), new EntityId(player.Id), id => DrowningDomainChanged(player, id.Value)));
        if (active && had) return;
        if (mapped)
        {
            DrowningDomains.Remove(player);
            if (mappedArea is not null && BrineRotAuraRow is > 0 and var oldRow)
                mappedArea.Buffs.Clear(player.Id, oldRow, player.Id, auraSource: true);
        }
        if (!active) return;
        DrowningDomains.Add(player, player.Area);
        if (BrineRotAuraRow is > 0 and var row)
            player.Area.Buffs.Set(player.Id, new(row, player.Id, AuraSource: true, DisplayState: 0) { AuraRadius = BrineRotRadius, AuraFilter = 0x00004004u });
    }

    // A monster came in, left, died or changed sides.
    static void DrowningDomainChanged(Player player, uint id)
    {
        if (player.Area.Monsters.GetValueOrDefault(id) is not { } m)
        {
            // The zone's Left callback can run after the monster has left the area's roster (death cleanup, despawn, a
            // form change). Its store is dead with it: drop it and its buff, without a loss of life.
            if (!anyBrineRot) return;
            foreach (var (monster, orphan) in BrineRotStores.ToArray())
                if (monster.ObjectId == id && ReferenceEquals(orphan.Area, player.Area))
                    EndBrineRotLocked(monster, orphan);
            return;
        }
        if (InZone(player, player.Id, ZoneKind.DrowningDomain, BrineRotZone, id))
        {
            if (!BrineRotStores.TryGetValue(m, out var entered))
            {
                BrineRotStores.Add(m, entered = new(player.Area, player.Id));
                if (BrineRotBuffRow is > 0 and var row) player.Area.Buffs.Set(id, new(row, player.Id));
            }
            if (!entered.Domains.Contains(player)) entered.Domains.Add(player);
            return;
        }
        if (!BrineRotStores.TryGetValue(m, out var store) || !store.Domains.Remove(player) || store.Domains.Count > 0) return;
        EndBrineRotLocked(m, store);
        int lost = (int)Math.Min(int.MaxValue, store.Stored);
        // Not inside the zones' own update: the loss can kill, and a death drops zones.
        if (lost > 0 && m is { Dead: false, Life: > 0, Hostile: true }) player.Area.Defer(_ => LoseBrineRotLocked(player, id, m, lost));
    }

    static void EndBrineRotLocked(SpawnedMonster m, BrineRotStore store)
    {
        BrineRotStores.Remove(m);
        if (BrineRotBuffRow is > 0 and var row) store.Area.Buffs.Clear(m.ObjectId, row, store.BuffSource);
    }

    // What a tick of damage over time adds, on life and energy shield alike (the client's own count for the bar is the same).
    static void StoreBrineRotLocked(SpawnedMonster m, int damage)
    {
        if (anyBrineRot && damage > 0 && BrineRotStores.TryGetValue(m, out var store)) store.Stored += damage * BrineRotShare;
    }

    static void LoseBrineRotLocked(Player player, uint id, SpawnedMonster m, int amount)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || m is not { Dead: false, Life: > 0, Hostile: true }
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m)) return;
        double now = AreaTime(player);
        uint before = m.Life;
        bool stageStarts;
        using (new FloorDamageScope(FloorDamageSource.Direct(player)))
            (m.Life, stageStarts) = TakeOwnerDamageLocked(player, m, amount);
        if (m.Life == before) return;
        if (m.Kit.Count > 0) BossKits.TakeDamage(m, (long)before - m.Life, dot: true);
        if (BrineRotLossArt.Value is { Length: > 0 } art)
            QueueUtilityEffect(player, m.Walk.Position(now), art, ArtMs(art) / 1000d, "Brine Rot");
        var session = ProjectilesFor(player);
        if (m.Life == 0)
        {
            RecordDegenLoot(player.Area, m, now);
            m.Aggro = false;
            m.Dead = true;
            m.LastHitBy = player;
            CleanupDeadMonsterLocked(player.Area, id, m);
            CollectVaalSoulAtDeathLocked(player, m);
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
            session.Enqueue(() => DotKilled(player, id, m));
        }
        var order = HitOrder(player, player.Id);
        session.World(id, InstanceProtocol.LifeUpdate(id, m.Life, u2c: DotDeathKind(m, m.Life), orderKey: order.Key, checkpoint: order.Life),
            $"Brine Rot took {before - m.Life} life of monster 0x{id:x}");
        if (stageStarts) CommitBossStage(player, id, m, now);
        if (m.ThresholdReached) session.Enqueue(() => QuestThreshold(player, id, m));
    }

    // A player who leaves the area takes their Domain away: what only it held is gone, without a loss of life.
    static void ForgetBrineRot(Player player, SpawnedMonster m)
    {
        if (anyBrineRot && BrineRotStores.TryGetValue(m, out var store) && store.Domains.Remove(player) && store.Domains.Count == 0)
            EndBrineRotLocked(m, store);
    }

    static void ForgetDrowningDomain(Player player)
    {
        if (!DrowningDomains.TryGetValue(player, out var area)) return;
        DrowningDomains.Remove(player);
        if (BrineRotAuraRow is > 0 and var row) area.Buffs.Clear(player.Id, row, player.Id, auraSource: true);
    }

    public static IDisposable CleanupBrineRot() => new BrineRotUnload();

    sealed class BrineRotUnload : IDisposable
    {
        public void Dispose()
        {
            foreach (var (monster, store) in BrineRotStores.ToArray())
                Off(store.Area, () => EndBrineRotLocked(monster, store));
            foreach (var (player, area) in DrowningDomains.ToArray())
            {
                DrowningDomains.Remove(player);
                Off(area, () => { if (BrineRotAuraRow is > 0 and var row) area.Buffs.Clear(player.Id, row, player.Id, auraSource: true); });
            }
        }

        static void Off(GameArea area, Action end)
        {
            if (area.Driven && !area.Owned) area.Defer(_ => end());
            else end();
        }
    }
}
