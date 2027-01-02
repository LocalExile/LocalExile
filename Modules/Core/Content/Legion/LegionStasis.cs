using System.Buffers.Binary;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Legion;

/// <summary>
/// The two armies standing in stasis around the monolith: the planned monsters and chest monsters are spawned as the
/// instance's own hostile monsters, held the way the Essence's encased previews are (no aggro, no attack, no rewards, AI
/// held) and given the client's own <c>LegionBreakout</c> action (R10, R11): created in its state 0 they are hidden and have
/// no collision on the client and on the server (SpawnMonster noBodyUntilReleased) and take no hits; the reveal sends state 2
/// (the client poses them mid-attack and attaches the faction's crystal), the break-out state 3 (shards, breaking_free, the 3 s
/// ramp), the end state 5. The client draws the crystal itself (it is in the Legion monsters' models, and their StateMachine
/// defaults breakout 0 / activated 0 mean frozen). Hits on a revealed member are stored and zeroed until the encounter ends
/// (LegionMonolith.Breakout.cs).
/// </summary>
static class LegionStasis
{
    /// <summary>A spawned army member: its object id, the army (index into the plan's factions), the rank tier (0 normal,
    /// 1 elite, 2 sergeant, 3 general), whether it is a chest monster (a War Hoard when WarHoard), whether it broke out, the
    /// sequence of its LegionBreakout action (the 0x2c8 updates must carry it), whether it was revealed (state 2), its reward types
    /// (LegionRewardTypeVisuals rows; null or empty: none), its formation facing angle, how many times it was broken out
    /// (Eternal Conflict scarab), whether a Treasures chest explosion spread rewards onto it, its variety/cell for re-entry rebinding,
    /// and its maximum life before the encounter scaled it (0: not known), so a general's next form gets the same scale.</summary>
    public sealed record Member(uint Id, ushort Buff, int Faction, int Tier, bool Chest, bool WarHoard, bool Broken = false, ushort Sequence = 0, bool Revealed = false, int[]? Rewards = null, float? Facing = null,
        int Breakouts = 0, bool Spread = false, string Variety = "", int X = 0, int Y = 0, uint BaseLife = 0);

    /// <summary>The LegionBreakout action: ActionTypes HASH16 (the 0x2c8 header's action type) and its skill id, the type's HASH16 &amp; 0x3fff (R11 section 0).</summary>
    const ushort ActionType = 0xd8fe, ActionSkill = 0x18fe;
    /// <summary>The action's states (R10 section 1): hidden, revealed, breaking out, ended.</summary>
    public const byte Hidden = 0, Revealed = 2, BreakingOut = 3, Ended = 5;

    /// <summary>Whether buff 1311 and the paused animation (0x1b2 speed 0) are sent as well as the action. OFF for the first live test of the
    /// action alone, so the client's native rendering is seen cleanly (user decision 2026-11-24); set true to restore the old stasis.</summary>
    public static readonly bool SendFreezeBuff = false;   // not a const: the compiler rejects the dead branches of a const (CS0162, an error here)

    /// <summary>BuffDefinitions 1328 legion_reward_display: its list is [LegionRewardTypeVisuals row, hidden (0 shows), height, index, count], always 5 entries.</summary>
    public const ushort RewardBuff = 1328;
    /// <summary>BuffDefinitions 2459 legion_breakout_monster_enhanced: applied when Eternal Conflict breaks a monster out multiple times.</summary>
    public const ushort EnhancedBuff = 2459;

    /// <summary>A woken member as the drops see it: its reward types (LegionRewardTypeVisuals rows), its faction's LegionFactions Id,
    /// its rank tier, Eternal Conflict reward multiplier, variety/cell/original id for re-entry rebinding, and any bonus sergeant item rarity (%).</summary>
    public sealed record Fighter(int[] Rewards, string FactionId, int Tier, double RewardFactor = 1,
        string Variety = "", int X = 0, int Y = 0, uint OriginalId = 0, int SergeantRarityPct = 0);

    /// <summary>The members that woke and fight, by the new monster's id, per AREA (ids restart in every area instance; the table goes with its area).
    /// Also persisted in Instance.ContentState["LegionFighters"] so module hot-reloads keep sergeant/general rewards intact.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, System.Collections.Concurrent.ConcurrentDictionary<uint, Fighter>> FightersByArea = new();
    /// <summary>Map generals whose Defeat line was already claimed in this area (guards against duplicate speech when both Killed and Drops run).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, System.Collections.Concurrent.ConcurrentDictionary<uint, byte>> DefeatSpokenByArea = new();
    static volatile bool anyFighter;
    const string FightersSaveKey = "LegionFighters";
    static readonly JsonSerializerOptions Json = new() { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    /// <summary>True once any fighter was registered (the drops' cheap first test); false after the module's cleanup.</summary>
    public static bool AnyFighter => anyFighter;

    /// <summary>The module's registration: kills are batched again until its next cleanup. A reload into a fresh
    /// load context starts that way anyway; an in-process re-registration reuses these statics.</summary>
    public static void BatchKills() => unloading = false;

    /// <summary>The module's cleanup. Saves the tables that kills left unsaved first: a reload reads them back.</summary>
    public static void ClearFighters()
    {
        unloading = true;   // the module's kill hooks are still attached here: a kill from now on saves at once
        foreach (var (_, unsaved) in UnsavedAreas) lock (unsaved.Fighters) Save(unsaved.Instance, unsaved.Fighters);
        FightersByArea.Clear(); DefeatSpokenByArea.Clear(); UnsavedAreas.Clear(); anyFighter = false;
    }

    /// <summary>Claims the map General's Defeat voiceline once per monster id in the area (whichever of Killed or Drops runs first).</summary>
    public static bool TryClaimDefeat(Player player, uint id) => DefeatSpokenByArea.GetOrCreateValue(player.Area).TryAdd(id, 0);

    static void PersistFighters(Player player, System.Collections.Concurrent.ConcurrentDictionary<uint, Fighter> fighters)
    {
        if (player.Instance is not { } instance) return;
        Save(instance, fighters);
        UnsavedAreas.Remove(player.Area);
    }

    static void Save(InstanceState instance, System.Collections.Concurrent.ConcurrentDictionary<uint, Fighter> fighters)
    {
        var snapshot = fighters.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (snapshot.Count == 0) instance.ContentState.TryRemove(FightersSaveKey, out _);
        else instance.ContentState[FightersSaveKey] = JsonSerializer.Serialize(snapshot, Json);
    }

    /// <summary>Restores woken fighters persisted across a module reload for this instance, rebinds the ones whose monster
    /// was re-created under a new id, and saves the table when either changed it or a kill left it unsaved. Runs every
    /// area tick (LegionMonolith.AllOf), so a table that needs none of that is left alone: no copy, no serialisation.</summary>
    public static void RestoreFighters(Player player)
    {
        if (player.Instance is not { } instance) return;
        var map = FightersByArea.GetOrCreateValue(player.Area);
        lock (map)
        {
            // A table with unsaved kills is newer than the save: never reload the save over it.
            bool changed = UnsavedAreas.TryGetValue(player.Area, out _);
            if (!changed && map.IsEmpty && instance.ContentState.TryGetValue(FightersSaveKey, out string? text)
                && JsonSerializer.Deserialize<Dictionary<uint, Fighter>>(text, Json) is { Count: > 0 } saved)
            {
                foreach (var entry in saved) map[entry.Key] = entry.Value;
                changed = true;
            }
            if (NeedsRebind(player, map))
                foreach (var (id, fighter) in map.ToArray())
                {
                    if (player.Area.Monsters.TryGetValue(id, out var current) && !current.Dead) continue;
                    if (fighter.Variety.Length == 0) continue;
                    var restored = player.Area.Monsters.FirstOrDefault(p => !p.Value.Dead && !map.ContainsKey(p.Key)
                        && p.Value.Variety?.Id == fighter.Variety && Near(p.Value, fighter.X, fighter.Y, player));
                    if (restored.Value is null) continue;
                    map.TryRemove(id, out _); map[restored.Key] = fighter with { OriginalId = id };
                    changed = true;
                }
            if (changed) PersistFighters(player, map);
        }
        if (!map.IsEmpty) anyFighter = true;
    }

    /// <summary>Whether a fighter with a variety has no living monster under its id (the case the rebinding handles).</summary>
    static bool NeedsRebind(Player player, System.Collections.Concurrent.ConcurrentDictionary<uint, Fighter> map)
    {
        foreach (var (id, fighter) in map)
            if (fighter.Variety.Length != 0 && !(player.Area.Monsters.TryGetValue(id, out var current) && !current.Dead)) return true;
        return false;
    }

    /// <summary>Areas whose fighter table lost a fighter to a kill since it was last saved; the next area tick saves it
    /// (RestoreFighters), so a battle does not re-serialise every remaining fighter on each kill.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameArea, Unsaved> UnsavedAreas = new();
    sealed record Unsaved(InstanceState Instance, System.Collections.Concurrent.ConcurrentDictionary<uint, Fighter> Fighters);
    static volatile bool unloading;

    /// <summary>Registers a fighter under a new monster id (a general's next form takes the drops of the first) and saves the table.</summary>
    public static void AddFighter(Player player, uint id, Fighter fighter)
    {
        var map = FightersByArea.GetOrCreateValue(player.Area);
        lock (map)
        {
            map[id] = fighter;
            anyFighter = true;
            PersistFighters(player, map);
        }
    }

    static bool Near(SpawnedMonster monster, int x, int y, Player player)
    {
        var at = monster.Walk.Position(global::Game.AreaTime(player));
        return Math.Abs(at.X - x) <= 3 && Math.Abs(at.Y - y) <= 3;
    }

    public static Task KeepFighters(Player player)
    {
        if (!FightersByArea.TryGetValue(player.Area, out var fighters)) return Task.CompletedTask;
        lock (fighters)
        {
            foreach (var (id, fighter) in fighters.ToArray())
                if (player.Area.Monsters.TryGetValue(id, out var monster) && !monster.Dead)
                {
                    var at = monster.Walk.Position(global::Game.AreaTime(player));
                    fighters[id] = fighter with { X = at.X, Y = at.Y };
                }
            PersistFighters(player, fighters);
        }
        return Task.CompletedTask;
    }

    public static Member[] RebindArmy(Player player, Member[] army)
    {
        var used = new HashSet<uint>();
        return [.. army.Select(m =>
        {
            if (player.Area.Monsters.ContainsKey(m.Id) || m.Variety.Length == 0) { used.Add(m.Id); return m; }
            var restored = player.Area.Monsters.FirstOrDefault(p => !p.Value.Dead && !used.Contains(p.Key)
                && p.Value.Variety?.Id == m.Variety && Near(p.Value, m.X, m.Y, player));
            if (restored.Value is null) return m;
            used.Add(restored.Key); return m with { Id = restored.Key };
        })];
    }

    public static uint[] RebindReleased(Player player, uint[] ids) => !FightersByArea.TryGetValue(player.Area, out var fighters) ? ids
        : [.. ids.Select(id => fighters.FirstOrDefault(p => p.Value.OriginalId == id || p.Key == id).Key is uint found and not 0 ? found : id)];

    static void PublishMaximumLife(Player player, uint id, SpawnedMonster monster)
    {
        int life = (int)Math.Min(int.MaxValue, monster.MaxLife);
        player.Area.Stats.Set(id, Stat.MaximumLife, life);
        if (player.Instance?.World.MonsterOrigins is { } origins && origins.TryGetValue(id, out var origin))
        {
            var existing = origin.Object.Stats;
            if (existing is null || existing.Count == 0)
            {
                origins[id] = origin with { Object = origin.Object with { Stats = [(Stat.MaximumLife, life)] } };
                return;
            }
            for (int i = 0; i < existing.Count; i++)
            {
                if (existing[i].Key != Stat.MaximumLife) continue;
                if (existing[i].Value == life) return;
                var updated = new (uint Key, int Value)[existing.Count];
                for (int j = 0; j < existing.Count; j++) updated[j] = existing[j];
                updated[i] = (Stat.MaximumLife, life);
                origins[id] = origin with { Object = origin.Object with { Stats = updated } };
                return;
            }
            var grown = new (uint Key, int Value)[existing.Count + 1];
            for (int j = 0; j < existing.Count; j++) grown[j] = existing[j];
            grown[existing.Count] = (Stat.MaximumLife, life);
            origins[id] = origin with { Object = origin.Object with { Stats = grown } };
        }
    }

    public static void ScaleFrozen(Player player, uint id, SpawnedMonster monster, IReadOnlyDictionary<uint, int> stats, bool refill = true)
    {
        var previous = monster.EncounterStats;
        monster.EncounterStats = stats;
        int before = monster.Mods.Effects.MaxLifeWithOverlay(100000, monster.Level, previous);
        int after = monster.Mods.Effects.MaxLifeWithOverlay(100000, monster.Level, stats);
        if (before == after)
        {
            if (refill && monster.Life != monster.MaxLife) monster.Life = monster.MaxLife;
            return;
        }
        monster.MaxLife = (uint)Math.Clamp((long)monster.MaxLife * after / Math.Max(1, before), 1, uint.MaxValue);
        monster.Life = refill ? monster.MaxLife : (uint)Math.Min(monster.MaxLife, (long)monster.Life * after / Math.Max(1, before));
        PublishMaximumLife(player, id, monster);
    }

    public static Fighter? FighterOf(Player player, uint id, bool remove)
    {
        if (!FightersByArea.TryGetValue(player.Area, out var fighters))
        {
            RestoreFighters(player);
            if (!FightersByArea.TryGetValue(player.Area, out fighters)) return null;
        }
        if (remove)
        {
            lock (fighters)
            {
            if (!fighters.TryRemove(id, out var taken)) return null;
            // Saved by the next area tick, not per kill. The last kill clears the save at once (no serialisation).
            if (unloading || fighters.IsEmpty || player.Instance is not { } instance) PersistFighters(player, fighters);
            else UnsavedAreas.AddOrUpdate(player.Area, new Unsaved(instance, fighters));
            return taken;
            }
        }
        return fighters.TryGetValue(id, out var found) ? found : null;
    }

    /// <summary>Persists all currently tracked fighters for this area into ContentState once (called after batched ReleaseArmy).</summary>
    public static void FlushFighters(Player player)
    {
        if (!FightersByArea.TryGetValue(player.Area, out var fighters)) return;
        lock (fighters) PersistFighters(player, fighters);
    }

    /// <summary>The minimap icon stat (monster_minimap_icon = MinimapIcons row + 1) of a reward row, the first reward's; null when none.</summary>
    public static int? RewardIcon(int[]? rewards) =>
        rewards is { Length: > 0 } && LegionData.Current.RewardTypesByRow.TryGetValue(rewards[0], out var t) && t.MinimapIcon >= 0 ? t.MinimapIcon + 1 : null;

    /// <summary>The create stats of a reward carrier: the icon, and hidden until its reveal when <paramref name="hidden"/> (state 0 shows on the minimap otherwise).</summary>
    internal static List<(uint Key, int Value)>? RewardStats(int[]? rewards, bool hidden)
    {
        if (RewardIcon(rewards) is not int icon) return null;
        var stats = new List<(uint, int)> { (Stat.MonsterMinimapIcon, icon) };
        if (hidden) stats.Add((Stat.MonsterHideMinimapIcon, 1));
        return stats;
    }

    /// <summary>The symbols over a monster: one 1328 buff per reward, side by side (index, count), in the AREA's Buffs component (Tag = index + 1,
    /// so each is its own instance): the area writes them to every client now, replays them to one that joins later and ends them with the
    /// monster. With <paramref name="reveal"/> also the minimap icon's hide stat 0, through the area's Stats component.</summary>
    public static void ShowRewards(Player player, uint id, int[]? rewards, bool reveal)
    {
        if (rewards is not { Length: > 0 }) return;
        for (int i = 0; i < rewards.Length; i++)
            player.Area.Buffs.Set(id, new Buff(RewardBuff, List: [(uint)rewards[i], 0, 0, (uint)i, (uint)rewards.Length], Tag: (ushort)(i + 1)));
        if (reveal && RewardIcon(rewards) is not null) player.Area.Stats.Set(id, Stat.MonsterHideMinimapIcon, 0);
    }

    /// <summary>The sequence of the next LegionBreakout action: a simple counter, never 0.</summary>
    static int sequences;
    static ushort NextSequence() => (ushort)((uint)Interlocked.Increment(ref sequences) % 0xffff + 1);

    /// <summary>BuffDefinitions frozen_in_time, with its default visual 1082 legion_petrify; the faction visual overrides it (TimeLockVisual).</summary>
    const ushort FrozenBuff = 1311;

    /// <summary>The faction's BuffVisuals row (1099-1103 legion_time_lock_*), sent as the AddBuff visual override of 1311 so the soldier is drawn
    /// under a thin faction-coloured coat instead of the default 1082 legion_petrify (big purple spikes). Faridun (Afarud) has no
    /// row of its own: it uses the Maraketh one (GUESS: the same desert faction). An unknown id keeps the default.</summary>
    static ushort? TimeLockVisual(string? faction) => faction switch
    {
        "Karui" => 1099, "Maraketh" or "Faridun" => 1100, "Vaal" => 1101, "Templar" => 1102, "EternalEmpire" => 1103, _ => null,
    };

    /// <summary>EncounterStats carried by frozen army members: knockback immunity plus any map_legion_frozen_monsters_damage_taken_+%
    /// (mirrors BuffDefinitions 1311 frozen_in_time). Shared dictionary when the modifier is 0.</summary>
    static readonly IReadOnlyDictionary<uint, int> BaseFrozenStats = new Dictionary<uint, int> { [Stat.CannotBeKnockedBack] = 1 };

    public static IReadOnlyDictionary<uint, int> FrozenStats(int damageTakenPct) =>
        damageTakenPct == 0 ? BaseFrozenStats
            : new Dictionary<uint, int> { [Stat.CannotBeKnockedBack] = 1, [Stat.BaseDamageTakenPlusPct] = damageTakenPct };

    internal static int AstrolabeTier(Player player) =>
        MapModsOf(player) is { } mods && mods.Get(Stat.MapAstrolabeLegionMonsterRewardAndDifficulty) > 0
            ? Math.Max(0, mods.Get(Stat.MapAtlasMissionNumCompletedMapsInRegion)) : 0;

    public readonly record struct PlannedMember(int Faction, int Row, MonsterRarity Rarity, int Tier,
        bool Chest, bool Hoard, int From, int To, int[]? Rewards);

    /// <summary>Holds a Legion monolith's planned hidden stasis spawns so BeginArmy can time-slice ~209 spawns
    /// across the 45-frame charge window (~12-14/frame) instead of stalling one area frame for ~90 ms.</summary>
    public sealed class StagedArmy
    {
        readonly IModuleContext module;
        readonly LegionArmy.ArmyPlan plan;
        readonly IReadOnlyDictionary<uint, int> frozenStats;
        readonly int astrolabe;
        readonly uint monolithId;
        readonly int lifePerRewardPct, sextantLifePct;
        readonly byte areaLevel;
        readonly Func<Player, Member, bool> keep;
        readonly Func<Player, Member, Task> standing;
        readonly Action<int>? onCursorAdvanced;
        readonly Dictionary<int, MonsterCatalog.Variety?> varietyCache;
        readonly LegionFormation[] formations;
        readonly List<PlannedMember> queue;
        readonly int[] skippedBy, counts, skipReasons;
        readonly SemaphoreSlim gate = new(1, 1);
        int cursor, skipped, sergeants, generals, chests;
        long lastFrame = -1;
        bool stopped, completed, logged;

        public double Axis { get; }

        internal StagedArmy(IModuleContext module, Player player, LegionArmy.ArmyPlan plan, int cx, int cy, int level,
            Func<Player, Member, bool> keep, Func<Player, Member, Task> standing, int frozenDamageTakenPct, float monolithRotation,
            uint monolithId, int lifePerRewardPct, int sextantLifePct, int startCursor = 0,
            double? savedAxis = null, IReadOnlyList<Member>? existingMembers = null, Action<int>? onCursorAdvanced = null)
        {
            this.module = module;
            this.plan = plan;
            this.keep = keep;
            this.standing = standing;
            this.onCursorAdvanced = onCursorAdvanced;
            this.monolithId = monolithId;
            this.lifePerRewardPct = lifePerRewardPct;
            this.sextantLifePct = sextantLifePct;
            var rng = global::Game.AreaRng(player);
            frozenStats = FrozenStats(frozenDamageTakenPct);
            astrolabe = AstrolabeTier(player);
            int generalArmy = Array.FindIndex(plan.Factions, f => f.Squads.Any(s => s.Tier == 3));
            double axis = savedAxis is double fixedAxis && double.IsFinite(fixedAxis)
                ? fixedAxis
                : generalArmy >= 0 && float.IsFinite(monolithRotation)
                    ? monolithRotation + (generalArmy == 0 ? -Math.PI / 2 : Math.PI / 2)
                    : rng.NextDouble() * Math.PI * 2;
            Axis = axis;
            varietyCache = new Dictionary<int, MonsterCatalog.Variety?>();
            formations = plan.Factions.Select((f, i) => new LegionFormation(player, rng, cx, cy, axis, i, f,
                row => FindVariety(row) is { } v ? v.ObjectSize : 3)).ToArray();
            if (existingMembers is { Count: > 0 })
            {
                for (int i = 0; i < existingMembers.Count; i++)
                {
                    var m = existingMembers[i];
                    if ((uint)m.Faction >= (uint)formations.Length) continue;
                    int size = !string.IsNullOrEmpty(m.Variety) && Monsters.Find(m.Variety) is { } v ? v.ObjectSize : 3;
                    formations[m.Faction].SeedOccupied(m.X, m.Y, size);
                }
            }
            areaLevel = (byte)Math.Clamp(level, 1, 100);
            skippedBy = new int[plan.Factions.Length];
            counts = new int[plan.Factions.Length];
            skipReasons = new int[5];
            queue = new List<PlannedMember>(256);
            // Priority order across all factions: Generals first (rear-centre), then War Hoards and War Chests
            // (never crowded out by soldiers on tight or juiced maps), then Sergeants, Elites, and regular soldiers.
            for (int f = 0; f < plan.Factions.Length; f++)
            {
                var faction = plan.Factions[f];
                foreach (var squad in faction.Squads.Where(q => q.Tier == 3))
                    for (int i = 0; i < squad.Count; i++)
                        queue.Add(new(f, squad.Monster, (MonsterRarity)(squad.Rarities is { } rs && i < rs.Length ? rs[i] : LegionArmy.TierRarity(squad.Tier)), squad.Tier, false, false, squad.FromPct, squad.ToPct, squad.Rewards is { } r && i < r.Length ? r[i] : null));
            }
            for (int f = 0; f < plan.Factions.Length; f++)
            {
                var faction = plan.Factions[f];
                foreach (var chest in faction.Chests.Where(c => c.WarHoard))
                    queue.Add(new(f, chest.Monster, MonsterRarity.Normal, 0, true, true, chest.FromPct, chest.ToPct, chest.Rewards));
            }
            for (int f = 0; f < plan.Factions.Length; f++)
            {
                var faction = plan.Factions[f];
                foreach (var chest in faction.Chests.Where(c => !c.WarHoard))
                    queue.Add(new(f, chest.Monster, MonsterRarity.Normal, 0, true, false, chest.FromPct, chest.ToPct, chest.Rewards));
            }
            for (int f = 0; f < plan.Factions.Length; f++)
            {
                var faction = plan.Factions[f];
                foreach (var squad in faction.Squads.Where(q => q.Tier < 3).OrderByDescending(q => q.Tier))
                    for (int i = 0; i < squad.Count; i++)
                        queue.Add(new(f, squad.Monster, (MonsterRarity)(squad.Rarities is { } rs && i < rs.Length ? rs[i] : LegionArmy.TierRarity(squad.Tier)), squad.Tier, false, false, squad.FromPct, squad.ToPct, squad.Rewards is { } r && i < r.Length ? r[i] : null));
            }
            cursor = Math.Clamp(startCursor, 0, queue.Count);
            completed = cursor >= queue.Count;
        }

        public bool Done => Volatile.Read(ref completed);
        public int Cursor => Volatile.Read(ref cursor);

        MonsterCatalog.Variety? FindVariety(int row)
        {
            if (varietyCache.TryGetValue(row, out var cached)) return cached;
            return varietyCache[row] = Monsters.Find(row.ToString());
        }

        /// <summary>Stops further stasis spawns without spawning new monsters and waits for any in-flight spawn to settle.</summary>
        public async Task StopAndWaitAsync()
        {
            Volatile.Write(ref stopped, true);
            await gate.WaitAsync();
            try
            {
                Volatile.Write(ref completed, true);
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task<bool> SpawnBatch(Func<Player?> resolveRunner, int maxCount, bool waitForInFlight = true, long frame = -1)
        {
            if (Done) return true;
            if (!module.Lifetime.IsActive || Volatile.Read(ref stopped)) return false;
            if (waitForInFlight) await gate.WaitAsync();
            else if (!gate.Wait(0)) return false;
            try
            {
                if (Done) return true;
                if (!module.Lifetime.IsActive) return false;
                if (Volatile.Read(ref stopped))
                {
                    Volatile.Write(ref completed, true);
                    return true;
                }
                if (frame >= 0 && frame == lastFrame) return false;
                if (frame >= 0) lastFrame = frame;
                Player? active = resolveRunner();
                if (active is null || active.Closed || active.LeavingArea || active.Connection.WorldOutput.Closed) return false;
                var hidden = new global::Game.HiddenMonsterBatch(active);
                int target = maxCount == int.MaxValue ? queue.Count : Math.Min(queue.Count, cursor + maxCount);
                int failovers = 0;
                while (cursor < target && !Volatile.Read(ref stopped))
                {
                    if (!module.Lifetime.IsActive) return false;
                    if (active.Closed || active.LeavingArea || active.Connection.WorldOutput.Closed)
                    {
                        active = resolveRunner();
                        if (active is null || active.Closed || active.LeavingArea || active.Connection.WorldOutput.Closed)
                            return false; // Pause without advancing cursor; resume when a live runner exists.
                        hidden = new global::Game.HiddenMonsterBatch(active);
                    }
                    var entry = queue[cursor];
                    bool advanced;
                    try
                    {
                        advanced = await SpawnOne(active, hidden, entry, cursor);
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                    {
                        if (!Volatile.Read(ref stopped) && module.Lifetime.IsActive && global::Game.CurrentGameWork
                            && failovers++ < 16
                            && ResolvePeer(resolveRunner, active) is { } next)
                        {
                            active = next;
                            hidden = new global::Game.HiddenMonsterBatch(active);
                            continue;
                        }
                        throw;
                    }
                    if (!advanced)
                    {
                        if (!Volatile.Read(ref stopped) && module.Lifetime.IsActive && global::Game.CurrentGameWork
                            && (active.Closed || active.LeavingArea || active.Connection.WorldOutput.Closed)
                            && failovers++ < 16
                            && ResolvePeer(resolveRunner, active) is { } next)
                        {
                            active = next;
                            hidden = new global::Game.HiddenMonsterBatch(active);
                            continue;
                        }
                        return Volatile.Read(ref stopped) && Volatile.Read(ref completed);
                    }
                }
                if (Volatile.Read(ref stopped) || cursor >= queue.Count)
                {
                    Volatile.Write(ref completed, true);
                    if (!logged)
                    {
                        logged = true;
                        string names = string.Join(" + ", plan.Factions.Select((f, i) => $"{f.Id} {counts[i]}"));
                        module.Log($"army spawned: {names} ({sergeants} sergeants, {generals} general, {chests} chests), {skipped} skipped (unsupported {skipReasons[0]}, area closing {skipReasons[1]}, no free spot {skipReasons[2]}, spawn failed {skipReasons[3]}; {skipReasons[4]} of them chests), formations {string.Join(", ", formations.Select((f, i) => $"{f.Describe()} skipped {skippedBy[i]}"))}");
                    }
                }
                return Volatile.Read(ref completed);
            }
            finally
            {
                gate.Release();
            }
        }

        static Player? ResolvePeer(Func<Player?> resolveRunner, Player failed)
        {
            var next = resolveRunner();
            if (next is not null && !ReferenceEquals(next, failed)
                && !next.Closed && !next.LeavingArea && !next.Connection.WorldOutput.Closed)
                return next;
            if (failed.Instance is { } inst)
                foreach (var p in inst.PlayersExcept(0))
                    if (!ReferenceEquals(p, failed)
                        && !p.Closed && !p.LeavingArea && !p.Connection.WorldOutput.Closed
                        && ReferenceEquals(p.Instance, inst))
                        return p;
            return null;
        }

        void AdvanceCursor(int next)
        {
            Volatile.Write(ref cursor, next);
            onCursorAdvanced?.Invoke(next);
        }

        static async Task CleanupOrphanedSpawn(Player player, uint id)
        {
            if (!global::Game.CurrentGameWork) return;
            using (global::Game.ProjectileMutation(player, advance: false))
            {
                if (player.Area.Monsters.Remove(id, out var orphan))
                {
                    orphan.Dead = true;
                    orphan.Life = 0;
                    orphan.ActionGeneration++;
                }
                player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
                LegionOutput.ForgetComponents(player, id);
            }
            try
            {
                await LegionOutput.ToArea(player, p => global::Game.SendWorldRemoval(p, id));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        }

        async Task<bool> SpawnOne(Player player, global::Game.HiddenMonsterBatch hidden, PlannedMember e, int entryIndex)
        {
            if (!module.Lifetime.IsActive) return false;
            if (Volatile.Read(ref stopped))
            {
                Volatile.Write(ref completed, true);
                return false;
            }
            if (FindVariety(LegionData.Current.SpawnRow(e.Row)) is not { Supported: true } variety) { skipped++; skippedBy[e.Faction]++; skipReasons[0]++; if (e.Chest) skipReasons[4]++; AdvanceCursor(entryIndex + 1); return true; }
            if (player.Closed || player.LeavingArea || player.Connection.WorldOutput.Closed) return false;
            if (formations[e.Faction].Place(e.From, e.To, variety.ObjectSize, e.Tier == 3, guaranteed: e.Tier == 3 || e.Chest) is not { } at) { skipped++; skippedBy[e.Faction]++; skipReasons[2]++; if (e.Chest) skipReasons[4]++; AdvanceCursor(entryIndex + 1); return true; }
            ushort sequence = NextSequence();
            var action = BreakoutAction(player, variety, e.Row, sequence, Hidden, 100);
            float facing = formations[e.Faction].Facing;
            uint id = await hidden.Spawn(variety, areaLevel, e.Rarity, at.X, at.Y,
                action, facing, RewardStats(e.Rewards, true),
                shape: monolithId == 0 ? null : o => o with { StateMachine = (o.StateMachine ?? variety.StateMachine)?.Set("present", 0).Set("owning_initiator", (int)monolithId) });
            if (id == 0)
            {
                if (!module.Lifetime.IsActive || !global::Game.CurrentGameWork) return false;
                if (Volatile.Read(ref stopped))
                {
                    Volatile.Write(ref completed, true);
                    return false;
                }
                if (player.Closed || player.LeavingArea || player.Connection.WorldOutput.Closed) return false;
                skipped++; skippedBy[e.Faction]++; skipReasons[3]++; if (e.Chest) skipReasons[4]++;
                AdvanceCursor(entryIndex + 1);
                return true;
            }
            if (!module.Lifetime.IsActive || Volatile.Read(ref stopped))
            {
                await CleanupOrphanedSpawn(player, id);
                if (Volatile.Read(ref stopped)) Volatile.Write(ref completed, true);
                return false;
            }
            bool committed = false;
            Member member;
            try
            {
                uint baseLife = 0;
                if (!e.Chest && player.Area.Monsters.TryGetValue(id, out var spawned))
                {
                    baseLife = spawned.MaxLife;
                    double mult = InitialLifeMultiplier(e.Rewards?.Length ?? 0, lifePerRewardPct, sextantLifePct)
                        * (1.0 + astrolabe * 0.30);
                    if (mult > 1.001)
                    {
                        spawned.MaxLife = (uint)Math.Clamp(Math.Round(spawned.MaxLife * mult), 1, uint.MaxValue);
                        spawned.Life = spawned.MaxLife;
                        PublishMaximumLife(player, id, spawned);
                    }
                }
                ushort buff = await Freeze(player, id, variety.Id, TimeLockVisual(plan.Factions[e.Faction].Id), frozenStats);
                if (!module.Lifetime.IsActive || Volatile.Read(ref stopped))
                {
                    committed = true;
                    await CleanupOrphanedSpawn(player, id);
                    if (Volatile.Read(ref stopped)) Volatile.Write(ref completed, true);
                    return false;
                }
                member = new Member(id, buff, e.Faction, e.Tier, e.Chest, e.Hoard, Sequence: sequence, Rewards: e.Rewards is { Length: > 0 } ? e.Rewards : null, Facing: facing,
                    Variety: variety.Id, X: at.X, Y: at.Y, BaseLife: baseLife);
                if (!keep(player, member))
                {
                    if (!module.Lifetime.IsActive)
                    {
                        committed = true;
                        await CleanupOrphanedSpawn(player, id);
                        return false;
                    }
                    Volatile.Write(ref stopped, true);
                    committed = true;
                    AdvanceCursor(entryIndex + 1);
                    await Remove(player, [member]);
                    return true;
                }
                committed = true;
                // Advance cursor immediately once keep() commits member so a transient send failure in standing()
                // never retries this slot and spawns a duplicate.
                AdvanceCursor(entryIndex + 1);
            }
            catch
            {
                if (!committed) await CleanupOrphanedSpawn(player, id);
                throw;
            }
            counts[e.Faction]++;
            if (e.Chest) chests++; else if (e.Tier == 2) sergeants++; else if (e.Tier == 3) generals++;
            await standing(player, member);
            return true;
        }
    }

    /// <summary>Prepares a <see cref="StagedArmy"/> that spawns both armies of the plan hidden (action state 0); each member is handed to <paramref name="keep"/> (false: the timer ended, it is removed and spawning stops),
    /// then to <paramref name="standing"/> (outside the encounter's lock, for a reveal when the shatter has already passed).
    /// When a general is planned and <paramref name="monolithRotation"/> is finite, the axis aligns the general's army with the monolith's forward direction.
    /// <paramref name="monolithId"/> is written into each unit's <c>owning_initiator</c> state (with <c>present=0</c>).</summary>
    public static StagedArmy PrepareSpawn(IModuleContext module, Player player, LegionArmy.ArmyPlan plan, int cx, int cy, int level,
        Func<Player, Member, bool> keep, Func<Player, Member, Task> standing, int frozenDamageTakenPct = 0, float monolithRotation = float.NaN,
        uint monolithId = 0, int lifePerRewardPct = 0, int sextantLifePct = 0, int startCursor = 0,
        double? savedAxis = null, IReadOnlyList<Member>? existingMembers = null, Action<int>? onCursorAdvanced = null) =>
        new(module, player, plan, cx, cy, level, keep, standing, frozenDamageTakenPct, monolithRotation, monolithId, lifePerRewardPct, sextantLifePct, startCursor, savedAxis, existingMembers, onCursorAdvanced);

    /// <summary>The attack clip a hidden soldier is created in (R11 section 4): the server names the clip, the client picks the time inside it at
    /// the reveal. The variety's "Melee" pool of the contact data (the bow skills map to Melee in SkillAnimations.Key), chosen as the client
    /// chooses a clip for an action with this sequence (a stanced variety, a Rogue Exile, plays its stance's pool); else the variety's ordinary
    /// melee clock; else clip 0 (idle).</summary>
    static int AttackClip(Player player, MonsterCatalog.Variety variety, ushort sequence)
    {
        if (SkillAnimations.IsStanced(variety.Id)
            && SkillAnimations.StanceClip(variety.Id, SkillAnimations.StanceName(variety.Weapons), "Melee", sequence) is { } stanced) return (int)stanced.Index;
        var catalog = global::Game.SkillsFor(player);
        return catalog.MonsterContact(variety.Id, "Melee", sequence) is { } clip ? (int)clip.Index
            : catalog.MeleeClock(variety.Id, sequence) is { } clock ? (int)clock.Index : 0;
    }

    /// <summary>The paused props a soldier is created with (R10 section 2): LegionMonsterVarieties.MiscAnimatedKey rows (an arrow rain, a
    /// ballista ball), each frozen at a time inside its clip from col10..col11 in ms. A monster gets props with col5 percent chance;
    /// col15 gives the prop count per MiscAnimatedKey entry (col6 is the variety spawn weight, not prop count). The client creates them at
    /// the monster with a random rotation, so no position is sent.</summary>
    static int At(int[]? values, int i) => values is not { Length: > 0 } ? 0 : values[Math.Min(i, values.Length - 1)];

    static List<(int Row, AnimationControllerState Animation)> PropsOf(int monsterRow, Random rng)
    {
        var props = new List<(int, AnimationControllerState)>();
        if (!LegionData.Current.VarietyByMonster.TryGetValue(monsterRow, out var row) || row.MiscAnimated.Length == 0
            || row.PropChance <= 0 || rng.Next(100) >= row.PropChance) return props;
        int pick = rng.Next(row.MiscAnimated.Length);
        int n = Math.Max(0, At(row.PropCounts, pick));
        if (n == 0) return props;
        int from = At(row.PropFromMs, pick), to = At(row.PropToMs, pick);
        for (int i = 0; i < n; i++)
        {
            int ms = to > from ? rng.Next(from, to + 1) : from;
            props.Add((row.MiscAnimated[pick], new AnimationControllerState(0) { Time = ms / 1000f }));
        }
        return props;
    }

    /// <summary>The LegionBreakout action in <paramref name="state"/> as the client's creation reader takes it (R11 section 1): the attack clip, then
    /// i32 prop count, i8 state, u32 last threshold percent, two f32 (the client overwrites them), then each prop's MiscAnimated row and animation.</summary>
    static ActorAction BreakoutAction(Player player, MonsterCatalog.Variety variety, int monsterRow, ushort sequence, byte state, uint percent)
    {
        var props = PropsOf(monsterRow, global::Game.AreaRng(player));
        var w = new BlobWriter().I32(props.Count).U8(state).U32(percent).F32(0).F32(0);
        foreach (var (row, animation) in props) animation.Write(w.U32((uint)row));
        return new ActorAction(ActionSkill, sequence) { Animation = new AnimationControllerState(AttackClip(player, variety, sequence)), Payload = w.ToArray() };
    }

    /// <summary>Builds S->C 0x2c8 bytes for the member's action: payload <c>i8 state, u32 percent</c>
    /// (R11 section 2).</summary>
    public static byte[] StatePacket(uint id, ushort sequence, byte state, uint percent)
    {
        Span<byte> payload = stackalloc byte[5];
        payload[0] = state;
        BinaryPrimitives.WriteUInt32LittleEndian(payload[1..], percent);
        return InstanceProtocol.ActionData(id, ActionType, ActionSkill, sequence, 0, payload);
    }

    /// <summary>S->C 0x2c8 for the member's action: its payload <c>i8 state, u32 percent</c> (R11 section 2). The sub-id is 0.</summary>
    public static Task SendState(Player player, uint id, ushort sequence, byte state, uint percent, string? log = null)
    {
        Span<byte> payload = stackalloc byte[5];
        payload[0] = state;
        BinaryPrimitives.WriteUInt32LittleEndian(payload[1..], percent);
        return global::Game.SendActionData(player, id, ActionType, ActionSkill, sequence, 0, payload, log);
    }

    /// <summary>Writes the action's state into the monster's origin, so a client that joins later is created with it (its create carries the action).</summary>
    public static void SetOriginState(Player player, uint id, byte state)
    {
        if (!player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) || origin.Object.CurrentAction is not { Payload.Length: >= 5 } action) return;
        byte[] payload = [.. action.Payload];
        payload[4] = state;   // after the i32 prop count
        player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { CurrentAction = action with { Payload = payload } } };
    }

    /// <summary>The stasis of one spawned monster: held scripted with EntranceGrace until RevealMembers arms its non-lethal
    /// combat floor and clears EntranceGrace; EncounterStats supplies knockback immunity and frozen damage taken.</summary>
    static async Task<ushort> Freeze(Player player, uint id, string variety, ushort? visual, IReadOnlyDictionary<uint, int> frozenStats)
    {
        if (player.Area.Monsters.TryGetValue(id, out var monster))
        {
            monster.NoRewards = true; monster.Attack = null; monster.Aggro = false; monster.EntranceGrace = true;
            monster.BusyUntil = double.PositiveInfinity;
            monster.ScriptHeld = true;
            monster.EncounterStats = frozenStats;
        }
        ushort buff = player.NextBuff++;
        if (SendFreezeBuff) await LegionOutput.ToArea(player, p => SendStasis(p, id, buff, variety, true, visual));
        return buff;
    }

    /// <summary>The old stasis (SendFreezeBuff): buff 1311 and the animation paused at its first frame.</summary>
    static async Task SendStasis(Player player, uint id, ushort buff, string variety, bool withBuff, ushort? visual)
    {
        if (withBuff) await global::Game.SendWorldRecord(player, id, InstanceEntities.AddBuff(id, buff, FrozenBuff, visual: visual), $"legion stasis {variety}");
        // Pause the actor: 0x1b2 kind 0 plays animation 0 at speed 0.
        await global::Game.SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, 0, 0), $"legion freeze {variety}");
    }

    /// <summary>A player who enters later: the area gives its client the monsters with their states and their action (MonsterOrigins), so this goes to
    /// that player alone, after the creates: a 0x2c8 state 2 for a revealed member that has not broken out (a broken one is created in state 3 from its origin and gets none). With
    /// <see cref="SendFreezeBuff"/> also the buff and the paused animation the area does not keep.</summary>
    public static async Task Present(Player player, IReadOnlyList<Member>? army, LegionArmy.ArmyPlan? plan)
    {
        if (army is not { Count: > 0 }) return;
        await LegionOutput.ToOne(player, async () =>
        {
            foreach (var member in army)
            {
                if (!player.Area.Monsters.TryGetValue(member.Id, out var m) || m.Dead) continue;
                if (SendFreezeBuff)
                    await SendStasis(player, member.Id, member.Buff, "member", !member.Broken,
                        plan is not null && member.Faction < plan.Factions.Length ? TimeLockVisual(plan.Factions[member.Faction].Id) : null);   // a broken-out one is still paused, without the buff
                // A revealed member's origin is state 0, so the joiner gets the same 0 -> 2 change (pose, a general's shell). A broken one is created in state 3
                // from its origin: no 0x2c8 (it would replay breaking_free, the shards and the 3 s ramp).
                if (member.Revealed && !member.Broken)
                    await SendState(player, member.Id, member.Sequence, Revealed, 100, "legion action state (joiner)");
            }
        });
    }

    /// <summary>Sets StateMachine states (each to 1) on a monster via <see cref="MonsterStateMachine"/> (server-side for late joiners and once for every client in the area).</summary>
    public static async Task SetState(Player player, uint id, SpawnedMonster monster, params string[] names)
    {
        if (names.Length == 0) return;
        if (monster.States is null && monster.Variety?.StateMachine is { } defaults)
            monster.States = defaults;
        var changes = new (string Name, int Value)[names.Length];
        for (int i = 0; i < names.Length; i++) changes[i] = (names[i], 1);
        if (!MonsterStateMachine.TrySet(player, id, monster, changes, out var packet) || packet is null) return;
        await LegionOutput.ToArea(player, p => global::Game.SendWorldRecord(p, id, [.. packet], null));
    }

    public static double InitialLifeMultiplier(int rewardCount, int lifePerRewardPct, int sextantLifePct)
    {
        double mult = 1.0;
        if (rewardCount > 0 && lifePerRewardPct > 0) mult *= 1.0 + rewardCount * (lifePerRewardPct / 100.0);
        if (sextantLifePct > 0) mult *= 1.0 + sextantLifePct / 100.0;
        return mult;
    }

    /// <summary>The end of the stasis for a member that broke out. The frozen monster was spawned scripted (no AI, no kit, cannot be
    /// stunned: all fixed at spawn), so it is swapped for a new ordinary monster of the same variety, rarity, cell and formation facing,
    /// shaped with <c>present=1</c>, <c>breakout=1</c>, <c>activated=1</c> and <c>owning_initiator</c> right in its 0x02bb create so no crystal flickers and no post-spawn state update is needed.
    /// Preserves stasis life/damage scaling from Logistical Support, Eternal Conflict multi-breakouts, and Treasures reward spread.
    /// Returns the woken monster's object id, or 0 when the new monster could not be made (the frozen one is then left standing).</summary>
    public static async Task<uint> Wake(Player player, Member member, SpawnedMonster monster, int cx, int cy, string? factionId = null, uint monolithId = 0, int lifePerRewardPct = 0, int sextantLifePct = 0, int sergeantRarityPct = 0, bool deferRemove = false, bool deferPersist = false)
    {
        var variety = monster.Variety;
        if (variety is null) return 0;
        var (x, y) = monster.Walk.Position(global::Game.AreaTime(player));
        float rotation = member.Facing is float f && float.IsFinite(f) ? f : (float)Math.Atan2(cx - x, -(cy - y));
        int difficulty = LegionScarabs.Difficulty(member.Breakouts, member.Spread);
        int astrolabe = AstrolabeTier(player);
        bool carryRewardLife = astrolabe > 0 || sextantLifePct > 0 || (lifePerRewardPct > 0 && member.Rewards is { Length: > 0 });
        var effects = difficulty > 0
            ? new MonsterModEffects(LegionScarabs.Stats(difficulty, null).ToDictionary(s => s.Key, s => s.Value))
            : MonsterModEffects.None;
        effects = effects.Plus(Stat.DamagePlusPct, astrolabe * 20);
        uint id = await SpawnMonster(player, variety, monster.Level, monster.Rarity, x, y, mods: monster.Mods,
            friendly: false, unrisen: false, alone: false, instanceOwned: true, bulk: true, log: false, placement: MonsterPlacement.Established,
            rotation: rotation,
            ownedMaximumLife: carryRewardLife ? monster.MaxLife : null,
            extraStats: RewardStats(member.Rewards, false),   // the icon, shown
            extraMods: difficulty > 0 || astrolabe > 0 ? MonsterModSet.None with { Effects = effects } : null,
            shape: o =>
            {
                var sm = (o.StateMachine ?? variety.StateMachine)?.Set("present", 1).Set("breakout", 1).Set("activated", 1);
                if (monolithId != 0) sm = sm?.Set("owning_initiator", (int)monolithId);
                return o with { StateMachine = sm };
            });
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var woken)) return 0;   // the frozen one stays: the caller removes it
        if (!deferRemove) await Remove(player, [member]);
        if (member.Breakouts > 0) player.Area.Buffs.Set(id, new Buff(EnhancedBuff, Tag: 1));
        if (member.Rewards is { Length: > 0 } rewards) ShowRewards(player, id, rewards, false);
        if (factionId is not null)
        {
            var map = FightersByArea.GetOrCreateValue(player.Area);
            double rewardFactor = LegionScarabs.Rewards(member.Breakouts, LegionMonolith.AreaStats(player).GetValueOrDefault(Stat.MapLegionMultipleBreakout));
            lock (map)
            {
                map[id] = new Fighter(member.Rewards ?? [], factionId, member.Tier, rewardFactor, variety.Id, x, y, id,
                    SergeantRarityPct: member.Tier == 2 ? sergeantRarityPct : 0);   // for the drops (LegionRewards)
                anyFighter = true;
                if (!deferPersist) PersistFighters(player, map);
            }
        }
        // A general's next form (Aukuna on foot) takes the life scale the encounter gave this one (rewards, sextant, break-outs, spread).
        if (member.Tier == 3) await LegionGenerals.Woken(player, id, member.BaseLife > 0 ? woken.MaxLife / (double)member.BaseLife : 1);
        return id;
    }

    /// <summary>Removes the members still standing from the instance and from every client in the area; returns how many.</summary>
    public static async Task<int> Remove(Player player, IEnumerable<Member> army)
    {
        var ids = new List<uint>();
        foreach (var member in army)
            if (player.Area.Monsters.Remove(member.Id, out var m))
            {
                m.Dead = true; m.Life = 0; m.ActionGeneration++;
                m.OnNonLethalZero = null;
                player.Instance.World.MonsterOrigins.TryRemove(member.Id, out _);
                ids.Add(member.Id);
            }
        if (ids.Count == 0) return 0;
        var members = LegionOutput.Members(player).ToList();
        if (members.Count == 0)
        {
            foreach (uint id in ids) LegionOutput.ForgetComponents(player, id);
        }
        else
        {
            await LegionOutput.ToArea(members, async p =>
            {
                foreach (uint id in ids) await global::Game.SendWorldRemoval(p, id);
            });
        }
        return ids.Count;
    }
}
