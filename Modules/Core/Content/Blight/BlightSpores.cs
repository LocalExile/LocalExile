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
    public const string SporeSlowKey = "blight_spore_enemy_slow";
    public const string FungalGroundEnemyKey = "blight_fungal_ground_enemy";

    public sealed record ActiveSpore(int X, int Y, double Until, BlightTables.SporeAura Aura);
    public sealed record FungalPatch(int X, int Y, int Radius, double Until);

    // Instance-scoped Stores (ConditionalWeakTable) so closed instances are automatically reclaimed by GC.
    static readonly Store<InstanceState, List<ActiveSpore>> Spores = new();
    static readonly Store<InstanceState, List<FungalPatch>> FungalPatches = new();
    // Per-player cached active spore/fungal aura contribution (empty outside active spores/fungal ground -> O(1) PlayerStatSources).
    sealed record PlayerSporeState(IReadOnlyDictionary<uint, int> Stats, bool OnFungalGround);
    static readonly ConcurrentDictionary<Player, PlayerSporeState> PlayerSporeStates = new();
    // Per-player equipment scan cache: 0 allocations & 0 PlayerStatValues calls on kills for players without Breathstealer.
    sealed record EquipSporeCache(IReadOnlyList<(byte Row, InventoryItem Item)> Snapshot, bool HasBreathstealer);
    static readonly Store<Player, EquipSporeCache> EquipCaches = new();
    // Per-monster applied debuff mask (bit 1 = SporeSlow, bit 2 = FungalGround) so SetTemporaryStats only runs on enter/exit.
    sealed class DebuffMask { public byte Mask; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, DebuffMask> MonsterDebuffs = new();
    const byte MaskSporeSlow = 1, MaskFungal = 2;

    static bool HasBreathstealerEquipment(Player player)
    {
        var snapshot = ItemsOf(player).EquipmentSnapshot();
        if (EquipCaches.TryGetValue(player, out var cached) && ReferenceEquals(cached.Snapshot, snapshot))
            return cached.HasBreathstealer;
        var mods = ItemsFor(player).Mods;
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
        EquipCaches.AddOrUpdate(player, new EquipSporeCache(snapshot, found));
        return found;
    }

    static readonly IReadOnlyDictionary<uint, int> EnemySlowStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -25 };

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
        var list = Spores.GetValue(instance, _ => []);
        lock (list)
        {
            list.RemoveAll(s => now >= s.Until);
            list.Add(spore);
        }
        return spore;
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
        SpawnSpore(instance, kill.At, AreaTime(player), AreaRng(player));
    }

    /// <summary>Updates player spore/fungal bonuses and enemy fungal/spore-slow debuffs in one tick (O(1) no-op with zero
    /// <c>PlayerStatValues</c> calls when neither spores, fungal ground, flask ground, nor Sporeguard patches are active).</summary>
    public static async Task Tick(Player player, double dt)
    {
        var instance = player.Instance;
        if (instance is null || player.Closed || player.LeavingArea) return;
        bool hasSpores = Spores.TryGetValue(instance, out var sporeList);
        bool hasFungal = FungalPatches.TryGetValue(instance, out var fungalList);
        bool hasSporeguardFungal = HasOwnFungalGround(player);
        bool hasFlaskGround = player.FlaskGrounds.Any;
        if (!hasSpores && !hasFungal && !hasSporeguardFungal && !hasFlaskGround)
        {
            if (!PlayerSporeStates.IsEmpty && PlayerSporeStates.TryRemove(player, out _))
                await RefreshPlayerSporeStats(player);
            return;
        }

        IReadOnlyDictionary<uint, int>? pStats = hasFlaskGround ? PlayerStatValues(player) : null;
        bool worshipBlightheart = hasFlaskGround
            && pStats!.GetValueOrDefault(Stat.CreateFungalGroundInsteadOfConsecratedGround) > 0;
        if (!hasSpores && !hasFungal && !hasSporeguardFungal && !worshipBlightheart)
        {
            if (!PlayerSporeStates.IsEmpty && PlayerSporeStates.TryRemove(player, out _))
                await RefreshPlayerSporeStats(player);
            return;
        }

        double now = AreaTime(player);
        var pos = player.Walk.Position(now);
        var merged = new Dictionary<uint, int>();
        List<ActiveSpore> liveSpores = [];
        if (hasSpores && sporeList is not null)
        {
            lock (sporeList)
            {
                sporeList.RemoveAll(s => now >= s.Until);
                liveSpores.AddRange(sporeList);
            }
            foreach (var sp in liveSpores)
            {
                if (sp.Aura.AffectsEnemies) continue;
                double dx = sp.X - pos.X, dy = sp.Y - pos.Y;
                if (dx * dx + dy * dy <= (double)sp.Aura.Radius * sp.Aura.Radius)
                    foreach (var (k, v) in SporeStatsFor(sp.Aura))
                        merged[k] = merged.GetValueOrDefault(k) + v;
            }
        }

        bool onFungal = IsOnFungalGround(instance, pos, now)
            || OnOwnFungalGround(player, pos, now, pStats);
        if (onFungal)
        {
            // 3.29 ReminderTextFungalGround / BuffDefinitions 1415 (fungal_ground_allies): +25% Chaos Resistance.
            merged[Stat.IsOnFungalGround] = 1;
            merged[Stat.BaseChaosDamageResistancePct] = merged.GetValueOrDefault(Stat.BaseChaosDamageResistancePct) + 25;
        }

        bool statsChanged;
        if (merged.Count > 0 || onFungal)
        {
            statsChanged = !PlayerSporeStates.TryGetValue(player, out var prev)
                || prev.OnFungalGround != onFungal
                || !StatsEqual(prev.Stats, merged);
            if (statsChanged) PlayerSporeStates[player] = new PlayerSporeState(merged, onFungal);
        }
        else
        {
            statsChanged = !PlayerSporeStates.IsEmpty && PlayerSporeStates.TryRemove(player, out _);
        }
        if (statsChanged) await RefreshPlayerSporeStats(player);

        // Apply enemy-affecting spores (monster_aura_slow) and Fungal Ground enemy debuff (-10% to all Resistances)
        // ONLY on enter/exit transitions so StatGraph is never dirtied every tick.
        bool anyEnemyFungalSource = hasFungal || hasSporeguardFungal || worshipBlightheart;
        if (IsMonsterRunner(player) && (liveSpores.Any(s => s.Aura.AffectsEnemies) || anyEnemyFungalSource))
        {
            foreach (var (_, m) in player.Area.Monsters)
            {
                if (!m.Hostile || m.Dead || m.Life == 0) continue;
                var mp = m.Walk.Position(now);
                bool slowed = false;
                foreach (var sp in liveSpores)
                {
                    if (!sp.Aura.AffectsEnemies) continue;
                    double dx = sp.X - mp.X, dy = sp.Y - mp.Y;
                    if (dx * dx + dy * dy <= (double)sp.Aura.Radius * sp.Aura.Radius) { slowed = true; break; }
                }
                bool enemyOnFungal = IsOnFungalGround(instance, mp, now)
                    || OnOwnFungalGround(player, mp, now, pStats);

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
            stats[k] = stats.GetValueOrDefault(k) + v;
    }

    public static async Task ClearPlayer(Player player)
    {
        if (PlayerSporeStates.TryRemove(player, out _))
            await RefreshPlayerSporeStats(player);
    }

    public static void ClearAll()
    {
        Spores.Clear();
        FungalPatches.Clear();
        PlayerSporeStates.Clear();
        EquipCaches.Clear();
        MonsterDebuffs.Clear();
    }

    /// <summary>Returns active spores in an instance (for diagnostics and unit tests).</summary>
    public static IReadOnlyList<ActiveSpore> ActiveSporesIn(InstanceState instance, double now)
    {
        if (!Spores.TryGetValue(instance, out var list)) return [];
        lock (list)
        {
            list.RemoveAll(s => now >= s.Until);
            return [.. list];
        }
    }
}
