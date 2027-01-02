using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Blight;

/// <summary>
/// Blight Unique item mechanics and the Prismatic Oil keystone:
/// - <b>Breathstealer</b> (<c>create_blighted_spore_on_killing_rare_enemy</c>): killing a Rare monster spawns a 10-second
///   Blighted Spore carrying a weighted random aura from <c>BlightedSporeAuras</c> joined directly with <c>BuffDefinitions.StatsKeys</c>
///   (radius 60: speed, medium/large phys, life regen, resists, life-as-ES, accuracy/crits, cannot die, or enemy slow).
/// - <b>Sporeguard</b> &amp; <b>Worship the Blightheart</b>: <c>Modules/Core/Game/Item/Sporeguard.cs</c> and
///   <c>KillExplosions.cs</c> own Sporeguard's stationary/on-kill Fungal Ground creation, visuals, Worship the Blightheart
///   Consecrated Ground conversion, and 10% max-life Chaos corpse explosion. This class applies Fungal Ground's 3.29
///   stat effects (<c>ReminderTextFungalGround</c> / <c>BuffDefinitions</c> 1413 &amp; 1415: allies +25% Chaos Resistance,
///   enemies -10% to all Resistances) alongside Breathstealer spore auras via <see cref="GameEvents.PlayerStatSources"/>.
/// </summary>
public static class BlightSpores
{
    public const double SporeDurationSeconds = 10.0;
    public const double FungalGroundDurationSeconds = 5.0;
    public const int FungalGroundKillRadius = 22;
    public const int FungalExplosionRadius = 22;
    const string MinionSpeedKey = "blight_spore_minion_speed";
    public const string SporeSlowKey = "blight_spore_enemy_slow";
    public const string FungalGroundEnemyKey = "blight_fungal_ground_enemy";

    public sealed record ActiveSpore(int X, int Y, double Until, BlightTables.SporeAura Aura)
    {
        public SpawnedMonster? Actor { get; init; }

        public bool Active(double now) => now < Until && Actor is not ({ Dead: true } or { Life: 0 });
    }
    public sealed record FungalPatch(int X, int Y, int Radius, double Until);

    // Instance-scoped Stores (ConditionalWeakTable) so closed instances are automatically reclaimed by GC.
    static readonly Store<InstanceState, List<ActiveSpore>> Spores = new();
    static readonly Store<InstanceState, List<FungalPatch>> FungalPatches = new();
    // Per-player cached active spore/fungal aura contribution (empty outside active spores/fungal ground -> O(1) PlayerStatSources).
    sealed record PlayerSporeState(IReadOnlyDictionary<uint, int> Stats, bool OnFungalGround);
    static readonly ConcurrentDictionary<Player, PlayerSporeState> PlayerSporeStates = new();
    static readonly object SporeRegeneration = new();
    // Per-player equipment scan cache: 0 allocations & 0 PlayerStatValues calls on kills for players without Breathstealer.
    sealed record EquipSporeCache(IReadOnlyList<(byte Row, InventoryItem Item)> Snapshot,
        ModCatalog Mods, long ModsRevision, bool HasBreathstealer);
    static readonly Store<Player, EquipSporeCache> EquipCaches = new();
    // Per-monster applied debuff mask (bit 1 = SporeSlow, bit 2 = FungalGround) so SetTemporaryStats only runs on enter/exit.
    sealed class DebuffMask { public byte Mask; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, DebuffMask> MonsterDebuffs = new();
    static readonly RuleTable<GameArea, HashSet<SpawnedMonster>> DebuffedMonsters = new();
    static readonly RuleTable<GameArea, HashSet<SpawnedMonster>> ZoneCandidates = new();
    const byte MaskSporeSlow = 1, MaskFungal = 2;

    static bool HasBreathstealerEquipment(Player player)
    {
        var snapshot = ItemsOf(player).EquipmentSnapshot();
        var mods = ItemsFor(player).Mods;
        long modsRevision = mods.Revision;
        if (EquipCaches.TryGetValue(player, out var cached) && ReferenceEquals(cached.Snapshot, snapshot)
            && ReferenceEquals(cached.Mods, mods) && cached.ModsRevision == modsRevision)
            return cached.HasBreathstealer;
        bool found = false;
        for (int i = 0; i < snapshot.Count && !found; i++)
        {
            var item = snapshot[i].Item.Item;
            foreach (var m in item.Mods)
            {
                if (m.Section != ModSection.Enchant && !item.Identified) continue;
                if (mods.ByHash(m.Hash) is not { } row) continue;
                for (int s = 0; s < row.Stats.Count && s < m.Values.Count; s++)
                {
                    if (row.Stats[s].Id == Stat.CreateBlightedSporeOnKillingRareEnemy && m.Values[s] != 0)
                    {
                        found = true;
                        break;
                    }
                }
                if (found) break;
            }
        }
        EquipCaches.AddOrUpdate(player, new EquipSporeCache(snapshot, mods, modsRevision, found));
        return found;
    }

    static readonly IReadOnlyDictionary<uint, int> EnemySlowStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -25 };

    sealed record SpeedSporeCache(BlightTables.SporeAura Aura, IReadOnlyDictionary<uint, int> Stats);
    static volatile SpeedSporeCache? CachedSpeedSporeStats;

    static IReadOnlyDictionary<uint, int> SpeedSporeStatsFor(BlightTables.SporeAura aura)
    {
        var cached = CachedSpeedSporeStats;
        if (cached is not null && ReferenceEquals(cached.Aura, aura)) return cached.Stats;
        var stats = SporeStatsFor(aura);
        CachedSpeedSporeStats = new(aura, stats);
        return stats;
    }

    // 3.29 ReminderTextFungalGround / BuffDefinitions 1413 (fungal_ground): enemies on your Fungal Ground have -10% to all Resistances.
    static readonly IReadOnlyDictionary<uint, int> FungalEnemyDebuffStats =
        new Dictionary<uint, int>
        {
            [Stat.BaseResistAllElementsPct] = -10,
            [Stat.BaseChaosDamageResistancePct] = -10,
        };

    /// <summary>Rolls one weighted random aura from <c>BlightedSporeAuras</c> (rows 0..8).</summary>
    public static BlightTables.SporeAura? RollSporeAura(Random rng)
    {
        var auras = BlightTables.SporeAuras;
        if (auras.Count == 0) return null;
        int total = auras.Sum(a => Math.Max(1, a.Weight));
        int roll = rng.Next(total);
        foreach (var aura in auras)
            if ((roll -= Math.Max(1, aura.Weight)) < 0) return aura;
        return auras[^1];
    }

    /// <summary>Exact stat bonuses granted to players standing inside a <c>BlightedSporeAuras</c> spore
    /// (100% data-driven from <c>BuffDefinitions.StatsKeys</c> × <c>BlightedSporeAuras.BuffStatValues</c>).</summary>
    public static IReadOnlyDictionary<uint, int> SporeStatsFor(BlightTables.SporeAura aura)
    {
        var s = new Dictionary<uint, int>();
        if (aura.AffectsEnemies) return s;
        foreach (var (statId, value) in aura.Stats)
            if (statId != 0 && value != 0)
                s[statId] = s.GetValueOrDefault(statId) + value;
        return s;
    }

    /// <summary>Returns whether cell <paramref name="at"/> is currently covered by any active Fungal Ground patch in <paramref name="instance"/>.</summary>
    public static bool IsOnFungalGround(InstanceState? instance, (int X, int Y) at, double now)
    {
        if (instance is null || !SporesOrPatches(FungalPatches, instance, out var list)) return false;
        lock (list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (now >= list[i].Until) { list.RemoveAt(i); continue; }
                double dx = list[i].X - at.X, dy = list[i].Y - at.Y;
                if (dx * dx + dy * dy <= (double)list[i].Radius * list[i].Radius) return true;
            }
        }
        return false;
    }

    static bool SporesOrPatches<T>(Store<InstanceState, List<T>> store, InstanceState instance, out List<T> list) =>
        store.TryGetValue(instance, out list!);

    /// <summary>Spawns a Blighted Spore at <paramref name="at"/> for 10 seconds (called on Rare kill with Breathstealer or directly by tests).</summary>
    public static ActiveSpore? SpawnSpore(InstanceState instance, (int X, int Y) at, double now, Random rng)
    {
        if (RollSporeAura(rng) is not { } aura) return null;
        var spore = new ActiveSpore(at.X, at.Y, now + SporeDurationSeconds, aura);
        RegisterSpore(instance, spore, now);
        return spore;
    }

    static void RegisterSpore(InstanceState instance, ActiveSpore spore, double now)
    {
        var list = Spores.GetValue(instance, _ => []);
        lock (list)
        {
            list.RemoveAll(s => !s.Active(now));
            list.Add(spore);
        }
    }

    static async Task SpawnSporeActor(Player player, InstanceState instance, (int X, int Y) at, BlightTables.SporeAura aura)
    {
        if (!ReferenceEquals(player.Instance, instance) || Monsters.Find("8194") is not { Supported: true } variety) return;
        var area = player.Area;
        await SpawnMonster(player, variety, (byte)Math.Clamp(player.Pools.Level, 1, 100), MonsterRarity.Normal, at.X, at.Y,
            friendly: true, log: false, alone: false, instanceOwned: true, nonBlocking: true,
            ownedCurrent: () => ReferenceEquals(player.Area, area),
            owned: (id, actor) =>
            {
                actor.AlliedFighter = true;
                actor.NoRewards = true;
                double now = AreaTime(player);
                var position = actor.Walk.Position(now);
                RegisterSpore(instance, new(position.X, position.Y, now + SporeDurationSeconds, aura) { Actor = actor }, now);
                SendAfter(player, SporeDurationSeconds, async () =>
                {
                    if (LiveAreaPlayer(player, instance) is not { } live || !ReferenceEquals(live.Area, area)) return;
                    using (ProjectileMutation(live))
                    {
                        if (area.Monsters.GetValueOrDefault(id) != actor || actor.Dead) return;
                        actor.Life = 0;
                        actor.Dead = true;
                        area.Monsters.Remove(id);
                        instance.World.MonsterOrigins.TryRemove(id, out _);
                    }
                    await SendWorldRemoval(live, id, "Blighted Spore expired");
                });
            });
    }

    /// <summary>Creates a Fungal Ground patch at <paramref name="at"/> for <paramref name="duration"/> seconds.</summary>
    public static FungalPatch CreateFungalGround(InstanceState instance, (int X, int Y) at, int radius, double now,
        double duration = FungalGroundDurationSeconds)
    {
        var patch = new FungalPatch(at.X, at.Y, Math.Max(8, radius), now + duration);
        var list = FungalPatches.GetValue(instance, _ => []);
        lock (list)
        {
            list.RemoveAll(p => now >= p.Until);
            list.Add(patch);
        }
        return patch;
    }

    /// <summary>GameEvents.Kill: handles Breathstealer spore spawn on Rare kill (Sporeguard Fungal Ground and its 10%
    /// Chaos corpse explosion are owned by <c>Modules/Core/Game/Item/Sporeguard.cs</c> and <c>KillExplosions.cs</c>).</summary>
    public static void OnKill(KillContext kill)
    {
        if (!kill.PlayerKill || kill.Monster.Rarity != MonsterRarity.Rare) return;
        var player = kill.Player;
        var instance = player.Instance;
        if (instance is null || !HasBreathstealerEquipment(player)) return;
        if (PlayerStatValues(player).GetValueOrDefault(Stat.CreateBlightedSporeOnKillingRareEnemy) <= 0) return;
        if (RollSporeAura(AreaRng(player)) is { } aura)
            kill.Later(() => SpawnSporeActor(player, instance, kill.At, aura));
    }

    static bool InAnyZone(List<(int X, int Y, int Radius)> zones, (int X, int Y) at)
    {
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            double dx = z.X - at.X, dy = z.Y - at.Y;
            if (dx * dx + dy * dy <= (double)z.Radius * z.Radius) return true;
        }
        return false;
    }

    static void ClearTrackedMonsterDebuffs(Player player)
    {
        if (!DebuffedMonsters.TryGetValue(player.Area, out var set)) return;
        bool hasAny;
        lock (set) hasAny = set.Count > 0;
        if (!hasAny) return;
        using (ProjectileMutation(player, advance: false))
        {
            lock (set)
            {
                if (set.Count == 0) return;
                foreach (var m in set)
                {
                    if (MonsterDebuffs.TryGetValue(m, out var state)) state.Mask = 0;
                    m.RemoveTemporaryStats(MinionSpeedKey);
                    m.RemoveTemporaryStats(SporeSlowKey);
                    m.RemoveTemporaryStats(FungalGroundEnemyKey);
                }
                set.Clear();
            }
        }
    }

    static void AddMemberFungalZones(Player member, double now, ref List<(int X, int Y, int Radius)>? zones)
    {
        if (!HasOwnFungalGround(member) && !member.FlaskGrounds.HasFungalGround) return;
        CollectOwnFungalGrounds(member, now, zones ??= []);
    }

    static void CollectInstanceFungalZones(Player player, InstanceState instance, double now,
        ref List<(int X, int Y, int Radius)>? zones)
    {
        AddMemberFungalZones(player, now, ref zones);
        if (InGame.Count <= 1) return;
        foreach (var (peer, _) in InGame)
        {
            if (ReferenceEquals(peer, player) || peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance))
                continue;
            AddMemberFungalZones(peer, now, ref zones);
        }
    }

    static bool HasAnyInstanceFungalCandidate(Player player, InstanceState instance)
    {
        if (HasOwnFungalGround(player) || player.FlaskGrounds.HasFungalGround) return true;
        if (InGame.Count <= 1) return false;
        foreach (var (peer, _) in InGame)
        {
            if (ReferenceEquals(peer, player) || peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance))
                continue;
            if (HasOwnFungalGround(peer) || peer.FlaskGrounds.HasFungalGround) return true;
        }
        return false;
    }

    /// <summary>Updates player spore/fungal bonuses and enemy fungal/spore-slow debuffs in one tick (O(1) no-op with zero
    /// <c>PlayerStatValues</c> calls when neither spores, fungal ground, flask ground, nor Sporeguard patches are active).</summary>
    public static async Task Tick(Player player, double dt)
    {
        var instance = player.Instance;
        if (instance is null || player.Closed || player.LeavingArea) return;
        bool hasSpores = Spores.TryGetValue(instance, out var sporeList);
        bool hasFungal = FungalPatches.TryGetValue(instance, out var fungalList);
        bool hasPeerFungalCandidate = HasAnyInstanceFungalCandidate(player, instance);
        if (!hasSpores && !hasFungal && !hasPeerFungalCandidate)
        {
            if (!PlayerSporeStates.IsEmpty && RemoveSporeStats(player))
                await RefreshPlayerSporeStats(player);
            if (IsMonsterRunner(player))
                ClearTrackedMonsterDebuffs(player);
            return;
        }

        double now = AreaTime(player);
        List<(int X, int Y, int Radius)>? fungalZones = null;
        if (hasFungal && fungalList is not null)
        {
            lock (fungalList)
            {
                for (int i = fungalList.Count - 1; i >= 0; i--)
                {
                    if (now >= fungalList[i].Until) { fungalList.RemoveAt(i); continue; }
                    (fungalZones ??= []).Add((fungalList[i].X, fungalList[i].Y, fungalList[i].Radius));
                }
            }
        }
        if (hasPeerFungalCandidate)
            CollectInstanceFungalZones(player, instance, now, ref fungalZones);

        List<ActiveSpore>? liveSpores = null;
        if (hasSpores && sporeList is not null)
        {
            lock (sporeList)
            {
                sporeList.RemoveAll(s => !s.Active(now));
                if (sporeList.Count > 0) liveSpores = [.. sporeList];
            }
        }

        if (liveSpores is null && (fungalZones is null || fungalZones.Count == 0))
        {
            if (!PlayerSporeStates.IsEmpty && RemoveSporeStats(player))
                await RefreshPlayerSporeStats(player);
            if (IsMonsterRunner(player))
                ClearTrackedMonsterDebuffs(player);
            return;
        }

        if (player.PlayerLife == 0)
        {
            if (!PlayerSporeStates.IsEmpty && RemoveSporeStats(player))
                await RefreshPlayerSporeStats(player);
        }
        else
        {
            var pos = player.Walk.Position(now);
            Dictionary<uint, int>? merged = null;
            if (liveSpores is not null)
            {
                var auraStats = new Dictionary<(int Buff, uint Stat), int>();
                foreach (var sp in liveSpores)
                {
                    if (sp.Aura.AffectsEnemies) continue;
                    double dx = sp.X - pos.X, dy = sp.Y - pos.Y;
                    if (dx * dx + dy * dy > (double)sp.Aura.Radius * sp.Aura.Radius) continue;
                    foreach (var (stat, value) in SporeStatsFor(sp.Aura))
                    {
                        var key = (sp.Aura.BuffRow, stat);
                        if (!auraStats.TryGetValue(key, out int old) || Math.Abs((long)value) > Math.Abs((long)old))
                            auraStats[key] = value;
                    }
                }
                foreach (var (key, value) in auraStats)
                {
                    merged ??= [];
                    merged[key.Stat] = merged.GetValueOrDefault(key.Stat) + value;
                }
            }

            bool onFungal = fungalZones is not null && InAnyZone(fungalZones, pos);
            if (onFungal)
            {
                // 3.29 ReminderTextFungalGround / BuffDefinitions 1415 (fungal_ground_allies): +25% Chaos Resistance.
                merged ??= [];
                merged[Stat.IsOnFungalGround] = 1;
                merged[Stat.BaseChaosDamageResistancePct] = merged.GetValueOrDefault(Stat.BaseChaosDamageResistancePct) + 25;
            }

            bool statsChanged;
            if (merged is { Count: > 0 } || onFungal)
            {
                merged ??= [];
                statsChanged = !PlayerSporeStates.TryGetValue(player, out var prev)
                    || prev.OnFungalGround != onFungal
                    || !StatsEqual(prev.Stats, merged);
                if (statsChanged)
                {
                    const uint regen = Stat.LifeRegenerationRatePerMinutePct;
                    int value = merged.GetValueOrDefault(regen);
                    if (value != (prev?.Stats.GetValueOrDefault(regen) ?? 0))
                    {
                        if (value == 0) player.Area.RemoveStatBuff(new(player.Id), SporeRegeneration);
                        else player.Area.SetStatBuff(new(player.Id), SporeRegeneration, new Dictionary<uint, int> { [regen] = value });
                    }
                    PlayerSporeStates[player] = new PlayerSporeState(merged, onFungal);
                }
            }
            else
            {
                statsChanged = !PlayerSporeStates.IsEmpty && RemoveSporeStats(player);
            }
            if (statsChanged) await RefreshPlayerSporeStats(player);
        }

        // Apply enemy-affecting spores (monster_aura_slow) and Fungal Ground enemy debuff (-10% to all Resistances)
        // ONLY on enter/exit transitions so StatGraph is never dirtied every tick.
        if (IsMonsterRunner(player))
        {
            bool anyEnemySpore = false;
            BlightTables.SporeAura? speedAura = null;
            if (liveSpores is not null)
            {
                for (int i = 0; i < liveSpores.Count; i++)
                {
                    var aura = liveSpores[i].Aura;
                    if (aura.AffectsEnemies) anyEnemySpore = true;
                    if (speedAura is null && aura.Row == 0) speedAura = aura;
                }
            }
            bool anyEnemyFungal = fungalZones is { Count: > 0 };
            var speedStats = speedAura is null ? null : SpeedSporeStatsFor(speedAura);
            if (!anyEnemySpore && !anyEnemyFungal && speedAura is null)
            {
                ClearTrackedMonsterDebuffs(player);
                return;
            }

            var tracked = DebuffedMonsters.GetValue(player.Area, _ => []);
            using (ProjectileMutation(player, advance: false))
            {
                // Include prior recipients for exits and deaths, even outside every current zone.
                var candidates = ZoneCandidates.GetValue(player.Area, _ => []);
                candidates.Clear();
                lock (tracked) candidates.UnionWith(tracked);
                if (liveSpores is not null)
                    foreach (var sp in liveSpores)
                        if (sp.Aura.Row == 0 || sp.Aura.AffectsEnemies)
                            foreach (var (_, near) in player.Area.MonstersNear((sp.X, sp.Y), sp.Aura.Radius))
                                candidates.Add(near);
                if (fungalZones is not null)
                    foreach (var zone in fungalZones)
                        foreach (var (_, near) in player.Area.MonstersNear((zone.X, zone.Y), zone.Radius))
                            candidates.Add(near);
                foreach (var m in candidates)
                {
                    if (m.AlliedMinion && m.OwnerId is not null)
                    {
                        bool covered = false;
                        if (!m.Dead && m.Life > 0 && speedStats is not null && liveSpores is not null)
                        {
                            var at = m.Walk.Position(now);
                            for (int i = 0; i < liveSpores.Count; i++)
                            {
                                var sp = liveSpores[i];
                                if (sp.Aura.Row != 0) continue;
                                double dx = sp.X - at.X, dy = sp.Y - at.Y;
                                if (dx * dx + dy * dy <= (double)sp.Aura.Radius * sp.Aura.Radius) { covered = true; break; }
                            }
                        }
                        if (covered != m.TemporaryStats.ContainsKey(MinionSpeedKey))
                        {
                            if (covered) m.SetTemporaryStats(MinionSpeedKey, speedStats!);
                            else m.RemoveTemporaryStats(MinionSpeedKey);
                            lock (tracked)
                            {
                                if (covered) tracked.Add(m);
                                else tracked.Remove(m);
                            }
                        }
                        continue;
                    }
                    if (!m.Hostile || m.Dead || m.Life == 0)
                    {
                        if (MonsterDebuffs.TryGetValue(m, out var deadState) && deadState.Mask != 0)
                        {
                            deadState.Mask = 0;
                            m.RemoveTemporaryStats(SporeSlowKey);
                            m.RemoveTemporaryStats(FungalGroundEnemyKey);
                            lock (tracked) tracked.Remove(m);
                        }
                        continue;
                    }
                    var mp = m.Walk.Position(now);
                    bool slowed = false;
                    if (anyEnemySpore)
                    {
                        foreach (var sp in liveSpores!)
                        {
                            if (!sp.Aura.AffectsEnemies) continue;
                            double dx = sp.X - mp.X, dy = sp.Y - mp.Y;
                            if (dx * dx + dy * dy <= (double)sp.Aura.Radius * sp.Aura.Radius) { slowed = true; break; }
                        }
                    }
                    bool enemyOnFungal = anyEnemyFungal && InAnyZone(fungalZones!, mp);

                    byte want = (byte)((slowed ? MaskSporeSlow : 0) | (enemyOnFungal ? MaskFungal : 0));
                    if (!MonsterDebuffs.TryGetValue(m, out var state))
                    {
                        if (want == 0) continue;
                        state = MonsterDebuffs.GetValue(m, _ => new DebuffMask());
                    }
                    byte prev = state.Mask;
                    if (prev == want) continue;
                    state.Mask = want;
                    if (((prev ^ want) & MaskSporeSlow) != 0)
                    {
                        if (slowed) m.SetTemporaryStats(SporeSlowKey, EnemySlowStats);
                        else m.RemoveTemporaryStats(SporeSlowKey);
                    }
                    if (((prev ^ want) & MaskFungal) != 0)
                    {
                        if (enemyOnFungal) m.SetTemporaryStats(FungalGroundEnemyKey, FungalEnemyDebuffStats);
                        else m.RemoveTemporaryStats(FungalGroundEnemyKey);
                    }
                    lock (tracked)
                    {
                        if (want != 0) tracked.Add(m);
                        else tracked.Remove(m);
                    }
                }
            }
        }
    }

    static bool StatsEqual(IReadOnlyDictionary<uint, int> a, Dictionary<uint, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in b)
            if (!a.TryGetValue(k, out int av) || av != v) return false;
        return true;
    }

    static async Task RefreshPlayerSporeStats(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, Math.Max(1, player.Pools.Level));
        player.ApplyMovementSpeed();
        if (player.Connection.PlayerSent)
            await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), "0x01b3 player stats (Blight spore/fungal)");
    }

    /// <summary>GameEvents.PlayerStatSources: adds active Breathstealer Spore &amp; Fungal Ground stats (O(1) no-op otherwise).</summary>
    public static void ApplyStats(Player player, Dictionary<uint, int> stats)
    {
        if (PlayerSporeStates.IsEmpty || !PlayerSporeStates.TryGetValue(player, out var state)) return;
        foreach (var (k, v) in state.Stats)
            if (k != Stat.LifeRegenerationRatePerMinutePct)
                stats[k] = stats.GetValueOrDefault(k) + v;
    }

    static bool RemoveSporeStats(Player player)
    {
        if (!PlayerSporeStates.TryRemove(player, out var prior)) return false;
        if (prior.Stats.GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct) != 0 && player.Area is { } area)
            area.RemoveStatBuff(new(player.Id), SporeRegeneration);
        return true;
    }
    public static async Task ClearPlayer(Player player)
    {
        if (RemoveSporeStats(player))
            await RefreshPlayerSporeStats(player);
    }

    public static void ClearAll()
    {
        Dictionary<GameArea, List<Player>>? playersByArea = null;
        foreach (var (player, _) in PlayerSporeStates)
        {
            if (!RemoveSporeStats(player) || player.Closed || player.LeavingArea) continue;
            if (player.Area is { } area)
                ((playersByArea ??= []).TryGetValue(area, out var list) ? list : playersByArea[area] = []).Add(player);
            else
                MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        if (playersByArea is not null)
        {
            foreach (var (area, players) in playersByArea)
            {
                var snapshot = players.ToArray();
                void Mark()
                {
                    foreach (var p in snapshot)
                        if (!p.Closed && !p.LeavingArea)
                            MarkPlayerStats(p, PlayerStatStep.Sources);
                }
                if (area.Owned || !area.Driven) Mark();
                else area.Defer(_ => Mark());
            }
        }
        foreach (var (area, set) in DebuffedMonsters)
        {
            SpawnedMonster[] snapshot;
            lock (set)
            {
                if (set.Count == 0) continue;
                snapshot = [.. set];
                set.Clear();
            }
            foreach (var m in snapshot)
                if (MonsterDebuffs.TryGetValue(m, out var state)) state.Mask = 0;
            void Strip()
            {
                foreach (var m in snapshot)
                {
                    m.RemoveTemporaryStats(MinionSpeedKey);
                    m.RemoveTemporaryStats(SporeSlowKey);
                    m.RemoveTemporaryStats(FungalGroundEnemyKey);
                }
            }
            if (area.Owned || !area.Driven) Strip();
            else area.Defer(_ => Strip());
        }
        Spores.Clear();
        FungalPatches.Clear();
        PlayerSporeStates.Clear();
        EquipCaches.Clear();
        DebuffedMonsters.Clear();
        ZoneCandidates.Clear();
        MonsterDebuffs.Clear();
    }

    /// <summary>Returns active spores in an instance (for diagnostics and unit tests).</summary>
    public static IReadOnlyList<ActiveSpore> ActiveSporesIn(InstanceState instance, double now)
    {
        if (!Spores.TryGetValue(instance, out var list)) return [];
        lock (list)
        {
            list.RemoveAll(s => !s.Active(now));
            return [.. list];
        }
    }
}
