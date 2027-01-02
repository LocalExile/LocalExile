using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using static GameServer.Modules.Breach.BreachTables;

namespace GameServer.Modules.Breach;

// The gameplay gate spans awaits. A checkpoint instead owns an immutable base and small,
// replacement snapshots of the fields changed by kills and held drops since the last step.
internal sealed class BreachCheckpoint<T> where T : class
{
    internal readonly SemaphoreSlim Gate = new(1, 1);
    readonly Dictionary<int, Action<T>> deaths = [], loot = [];
    readonly List<Action<T>> appendedDeaths = [];
    string? saved;
    long revision;
    bool retired;
    internal bool Dirty { get { lock (this) return deaths.Count != 0 || appendedDeaths.Count != 0; } }

    internal bool Save(InstanceState instance, string key, string text, bool clearLoot = false)
    {
        lock (this)
        {
            if (retired) return false;
            instance.ContentState[key] = saved = text;
            deaths.Clear();
            appendedDeaths.Clear();
            if (clearLoot) loot.Clear();
            revision++;
            return true;
        }
    }

    internal bool Publish(int index, Action<T> apply, bool items = false, bool append = false)
    {
        lock (this)
        {
            if (retired) return false;
            if (!items && append) appendedDeaths.Add(apply);
            else (items ? loot : deaths)[index] = apply;
            revision++;
            return true;
        }
    }

    internal void Flush(InstanceState instance, string key, JsonSerializerOptions json, bool retire = false, Action<T>? normalize = null)
    {
        Action<T>[] changes;
        string? text;
        long version;
        lock (this)
        {
            if (retired) return;
            retired = retire;
            if (deaths.Count == 0 && appendedDeaths.Count == 0 && loot.Count == 0) return;
            text = saved ?? instance.ContentState.GetValueOrDefault(key);
            if (text is null) return;
            changes = [.. deaths.Values, .. appendedDeaths, .. loot.Values];
            version = ++revision;
        }
        var copy = JsonSerializer.Deserialize<T>(text, json)!;
        foreach (var apply in changes) apply(copy);
        normalize?.Invoke(copy);
        text = JsonSerializer.Serialize(copy, json);
        lock (this)
            if (version == revision && (retire || !retired)) instance.ContentState[key] = text;
    }
}

/// <summary>
/// Single host entry point registering all Breach world encounter subsystems (<see cref="BreachEncounter"/>,
/// <see cref="BreachHive"/>, <see cref="BreachFortress"/>, and <see cref="BreachBosses"/>) so <c>BreachModule.cs</c>
/// stays minimal and merge-safe.
/// </summary>
public sealed class BreachWorldHost
{
    public BreachEncounter Unstable { get; } = new();
    public BreachHive Hives { get; }
    public BreachFortress Fortresses { get; } = new();
    public BreachBosses Bosses { get; } = new();

    public BreachWorldHost()
    {
        Hives = new() { Unstable = Unstable };
    }

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    public void Clear()
    {
        Unstable.Clear();
        Hives.Clear();
        Fortresses.Clear();
        Bosses.Clear();
        if (ReferenceEquals(Current, this)) BreachBosses.ClearWildStates();
    }

    void Flush(InstanceState? instance)
    {
        Unstable.Flush(instance);
        Hives.Flush(instance);
        Fortresses.Flush(instance);
    }

    public bool IsActivePause(Player player) =>
        Unstable.IsActivePause(player) || Hives.IsActivePause(player) || Fortresses.IsActivePause(player);

    public async Task<bool> OnActivateEncounterSkill(Player player, uint targetOrIndex) =>
        await Hives.OnActivateEncounterSkill(player, targetOrIndex)
        || await Fortresses.OnActivateEncounterSkill(player, targetOrIndex);

    bool Established(Player player) =>
        player.Instance is { } instance && (Hives.HasHive(player) || Fortresses.Of(instance) is not null
            || BreachFortress.HasFortress(player, out _, out _));

    /// <summary>The loaded module's host, for dev and test mods (gm commands) that act on a running encounter.</summary>
    public static BreachWorldHost? Current { get; private set; }

    // Indirect kills (owned projectiles, totems, traps, mines, minions) skip MonsterKilled. Capture the victim before
    // shatter removes it, then credit it outside the combat lock through the same gate and death set as a direct kill.
    internal void OnIndirectKill(KillContext kill)
    {
        if (Current != this || kill.Player.Instance is not { } instance) return;
        uint id = kill.Monster.ObjectId;
        if (kill.VarietyId == WildBossId && !Bosses.TryMarkWildBossKilled(instance, id))
            kill.Later(() =>
            {
                if (Current == this) Bosses.MarkWildBossKilled(instance, id);
                return Task.CompletedTask;
            });
        if (kill.PlayerKill) return;
        if (Unstable.Of(instance) is { } encounter && encounter.AllMonsterIds.ContainsKey(id))
        {
            var death = new MonsterKill(kill.Player, ModMonster(kill.Monster, kill.At));
            kill.Later(() => Unstable.CreditDeath(death, instance, encounter, indirect: true));
        }
        else if (Hives.Of(instance) is { } hive && hive.AllMonsterIds.ContainsKey(id))
        {
            var death = new MonsterKill(kill.Player, ModMonster(kill.Monster, kill.At));
            kill.Later(() => Hives.CreditDeath(death, instance, hive, indirect: true));
        }
        else if (Fortresses.Of(instance) is { } fortress && fortress.AllMonsterIds.ContainsKey(id))
        {
            var death = new MonsterKill(kill.Player, ModMonster(kill.Monster, kill.At));
            kill.Later(() => Fortresses.CreditDeath(death, instance, fortress, indirect: true));
        }
    }

    public void Register(IModuleContext module)
    {
        string id = module.Manifest.Id;
        Current = this;
        module.Lifetime.Own(new Cleanup(() => { Clear(); if (Current == this) Current = null; }));
        module.Lifetime.Own(RegisterDeliriumPauseSource(IsActivePause));
        GameEvents.LeagueContentBlockedAt.Add(id, Fortresses.BlocksContentAt);
        GameEvents.LeagueContentBlockedAt.Add(id, Hives.BlocksContentAt);
        // Ailith in a Hive or Fortress: ChayulaFarmer.ot's create_state_exists_0 disables her rendering, and only her Emerge
        // actions enable it again; created with exists 0 and set to 1 after, she stood there invisible. Created as existing
        // (exists 1), she is drawn at once, for whoever enters later too.
        module.Lifetime.Own(MonsterKitHooks.AddStateTransitions((variety, current) =>
            variety.Id == ChayulaFarmerWildMonsterId ? (current ?? variety.StateMachine)?.Set("exists", 1) : current));
        module.Lifetime.Own(MonsterKitHooks.AddComboBindings(BreachBosses.WarcryBindings));
        module.Lifetime.Own(MonsterKitHooks.AddClipEventObserver(Bosses.MarkWarcryTargets));
        GameEvents.MapOpening.Add(id, BreachAtlas.OnMapOpening);
        GameEvents.MapRewardRequirement.Add(id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteUnstableBreaches && Unstable.AllStabilisedAndClosed(player));
        GameEvents.FeatureFilled.Add(id, (_, row) => row == SkyHiveFeatureRow);
        GameEvents.AreaPopulated.Add(id, async area =>
        {
            if (await Unstable.Populate(area) is { } why)
                module.Log($"Breach: no unstable breach in {area.Player.Layout.Id} ({why})");
            await Hives.Populate(area);
        });
        GameEvents.AreaGenerated.Add(id, async player =>
        {
            await Fortresses.AreaGenerated(player);
            await Bosses.AreaGenerated(player);
        });
        // The 0x1d header is built before PopulateArea: it lists the rows for what the area places, as retail does.
        GameEvents.AreaRuleset.Add(id, Unstable.HeaderRuleset);
        GameEvents.AreaRuleset.Add(id, player => EstablishedRulesetRow is { } row && Established(player) ? (row, null) : null);
        GameEvents.AreaRuleset.Add(id, player => BarrierRulesetRow is { } row && Established(player) ? (row, null) : null);
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            if (await Unstable.PopulateDelve(player) is { } why)
                module.Log($"Breach: no unstable breach in {player.Layout.Id} ({why})");
            await Unstable.Enter(player);
            await Hives.Enter(player);
            await Fortresses.Enter(player);
            await Bosses.Enter(player);
        });
        GameEvents.BeforeSaveFlush.Add(id, () => Flush(null));
        GameEvents.PlayerLeaving.Add(id, async (player, _) =>
        {
            if (player.Instance is { } instance) Flush(instance);
            await Hives.Leave(player);
        });
        GameEvents.AreaTick.Add(id, start =>
        {
            string areaId = start.Layout.Id;
            if (areaId == BossAreaId) return (player, dt) => Bosses.Step(player, dt);
            if (areaId == FortressAreaId) return (player, dt) => Fortresses.Step(player, dt);
            if (!BreachEncounter.Eligible(start)) return null;
            return async (player, dt) =>
            {
                await Unstable.Step(player);
                await Hives.Step(player, dt);
                await Fortresses.Step(player, dt);
                await Bosses.StepWild(player, dt);
            };
        });
        GameEvents.Kill.Add(id, OnIndirectKill);
        GameEvents.MonsterKilled.Add(id, async kill =>
        {
            await Bosses.OnMonsterKilled(kill);
            await Unstable.OnMonsterKilled(kill);
            await Hives.OnMonsterKilled(kill);
            await Fortresses.OnMonsterKilled(kill);
        });
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
            await Unstable.OnUse(player, use, at)
            || await Hives.OnUse(player, use, at)
            || await Fortresses.OnUse(player, use, at)
            || await Bosses.OnUse(player, use, at));
        GameEvents.Drops.Add(id, drop =>
        {
            Unstable.OnDrops(drop);
            Bosses.OnDrops(drop);
            Fortresses.OnDrops(drop);
            Hives.OnDrops(drop);
        });
        GameEvents.Experience.Add(id, gain =>
        {
            Unstable.OnExperience(gain);
        });
        // C->S 0x02ca for Rulesets#165 (EstablishedBrequelEncounterRules): BrequelActivateEncounterSkill
        // (payload: u8 0x00, u32 LE skillObjectEntityId — sent both by clicking the floating widget and hotkey #44).
        if (EstablishedRulesetRow is { } estRow)
        {
            Client.OnRuleset(id, estRow, async (channel, payload) =>
            {
                if (!BreachRulesets.TryReadActivateSkillAction(payload.Span, out uint entityId)) return false;
                return await OnActivateEncounterSkill(channel.Player, entityId);
            });
        }
    }
}

/// <summary>
/// An area instance's Unstable Breaches: kill-driven progress, collapse timer extension, BrequelStabiliser &amp;
/// Grasping Coffer (<c>BrequelChestBase</c>) spawns, Hiveblood + Wombgift rewards, enraged rares, Wild Breach Boss
/// (Vruun, Marshal of Xesht), and full Atlas + Breach Scarab (<c>ScarabBreachNew2/3/4/6</c>) support.
/// </summary>
public sealed class BreachEncounter
{
    static readonly LootConstant StabilisedBonusBase = new("breach.wombgift.stabilised_bonus_chance", 0.75),
        StabilisedBonusMax = new("breach.wombgift.stabilised_bonus_max", 1.5);

    const string StateKey = "Breach.Encounter";
    const uint RollSalt = 0x42726561;

    /// <summary>The Breach monsters' map drop chance (Mods LeagueDropPenalty: map_related_item_drop_chance_+%_final_from_league).</summary>
    const int LeagueMapDropPct = -50;

    /// <summary>One Clasped Hand / Grasping Coffer spawned inside an Unstable Breach.</summary>
    public sealed class BreachChest
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public string Model { get; set; } = BrequelChestModels[0];
        public bool IsLarge { get; set; }
        public bool Opened { get; set; }
        public bool Created { get; set; }
    }

    /// <summary>One BrequelStabiliser spawned inside an Unstable Breach that boosts progress when activated.</summary>
    public sealed class Stabiliser
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public bool Activated { get; set; }
        public bool Created { get; set; }
    }

    /// <summary>One Unstable Breach of the area.</summary>
    public sealed class Breach
    {
        public byte Index { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public uint Initiator { get; set; }
        public int State { get; set; }
        public double Since { get; set; }
        public double? TouchedAt { get; set; }
        public int Line { get; set; } = -1;
        public int Spawned { get; set; }
        public int Packs { get; set; }
        public List<uint> Monsters { get; set; } = [];
        public HashSet<uint> CreditedDeaths { get; set; } = [];
        [JsonIgnore] internal readonly List<uint> Uncredited = [];
        /// <summary>The kill bar's radius (cells): <see cref="BreachTables.KillStart"/> of the max radius at the touch,
        /// each kill adding its <see cref="BreachTables.KillStep"/>; reaching the max radius stabilises the Breach.</summary>
        public double KillRadius { get; set; }
        public int Kills { get; set; }
        public int IndirectKills { get; set; }
        public int OpenedOrder { get; set; }
        /// <summary>The seconds the timer stood still (Clawed Open's hold) and when the running hold began.</summary>
        public double Held { get; set; }
        public double? HoldAt { get; set; }
        /// <summary>When the stabilising timer reaches the full kill bar: the enraged line goes out then.</summary>
        public double? StabiliseAt { get; set; }
        /// <summary>The client's ring as last sent (ExpandingRadius): the timer's radius it runs from, the kill bar's
        /// radius it runs to, over how long, and when.</summary>
        public float Shown { get; set; }
        public float Target { get; set; }
        public float Ease { get; set; }
        public double EaseAt { get; set; }
        public bool BossSpawned { get; set; }
        /// <summary>Whether a stabilised Breach's Vruun is still to rise: he does in the frame its last stabilise rare
        /// dies (3.30 captures, 5 Breaches).</summary>
        public bool BossDue { get; set; }
        public bool CompletionAwarded { get; set; }
        /// <summary>The rares a stabilised Breach releases at its hand: without a boss the Breach is won once they are all
        /// dead; with one, they bring him.</summary>
        public List<uint> FinalMonsters { get; set; } = [];
        /// <summary>Vruun (and his duplicate): a Breach with a boss is won in the frame he dies, whatever else still
        /// stands (3.30 capture: his bells and hand portals were alive).</summary>
        public List<uint> Bosses { get; set; } = [];
        /// <summary>Other monsters spawned by the Breach (Vruun from a large Clasped Hand), for loot holding only.</summary>
        public List<uint> ExtraMonsters { get; set; } = [];
        /// <summary>Whether Clawed Open's hold has been used.</summary>
        public bool HoldUsed { get; set; }
        public bool Stabilised { get; set; }
        public List<BreachChest> Chests { get; set; } = [];
        public List<Stabiliser> Stabilisers { get; set; } = [];
        public bool Gone { get; set; }
        [JsonIgnore] public bool Open => State is Expanding or Enraged;
        /// <summary>The loot its monsters dropped while it was open, held until it ends (<see cref="OnDrops"/>).</summary>
        [JsonIgnore] internal List<ItemDrops.Drop> HeldLoot { get; } = [];
        /// <summary>The held loot falling once the close is done: the stacks, the centre, when it began, how many fell.</summary>
        [JsonIgnore] internal List<Item>? Falling { get; set; }
        [JsonIgnore] internal (int X, int Y) FallFrom { get; set; }
        [JsonIgnore] internal double FallAt { get; set; }
        [JsonIgnore] internal int Fallen { get; set; }
        /// <summary>How many ticks the next falling item has failed to drop (it is tried again, then at the centre).</summary>
        [JsonIgnore] internal int FallTries { get; set; }
        // Written only on unload. The instance keeps item records, never a reference to a player or item catalogue.
        [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] internal LootSnapshot? SavedLoot { get; set; }
        [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load."), JsonIgnore] public int Ramp { get; set; }
        [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load."), JsonIgnore] public double KillScore { get; set; }
        [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load."), JsonIgnore] public float LastProgress { get; set; }
        [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load."), JsonIgnore] public double TimeBar { get; set; }
        [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load."), JsonIgnore] public double TimeBarAt { get; set; }
        [Obsolete("Main's step ramp; the Breach ring now runs on BreachTables' timer and kill bar. Kept so compiled mods still load."), JsonIgnore] public bool InitiatorRemoved { get; set; }
    }

    internal sealed record LootSnapshot(List<Item> Items, int X, int Y, double At, int Fallen);

    /// <summary>The instance's Unstable Breaches.</summary>
    public sealed class Encounter
    {
        public List<Breach> Breaches { get; set; } = [];
        public int BreachesOpened { get; set; }
        public bool EnvironmentOn { get; set; }
        [JsonIgnore] internal readonly BreachCheckpoint<Encounter> Checkpoint = new();
        [JsonIgnore] internal double LastSavedAt = double.NegativeInfinity;
        [JsonIgnore] internal SemaphoreSlim Gate => Checkpoint.Gate;
        /// <summary>The cells a Breach's wave may stand on: reachable from its cell. Not kept: learnt again after a reload.</summary>
        [JsonIgnore] internal Dictionary<byte, bool[]?> Reach { get; } = [];
        [JsonIgnore] internal BreachAtlas? Atlas;
        [JsonIgnore] internal ConcurrentDictionary<uint, byte> AllMonsterIds { get; } = new();
        /// <summary>Thread-safe map from every Breach-owned monster/initiator id to its Breach (kept through RemoveWave until Gone).</summary>
        [JsonIgnore] internal ConcurrentDictionary<uint, Breach> OwnedMonsters { get; } = new();
    }

    readonly ConditionalWeakTable<InstanceState, Encounter> encounters = new();
    readonly ConditionalWeakTable<InstanceState, SemaphoreSlim> delvePopulateGates = new();
    readonly ConcurrentDictionary<(string Area, byte Level), AreaInfo?> areaInfos = new();
    readonly JsonSerializerOptions serialization = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    static readonly ConditionalWeakTable<MonsterCatalog.Variety, MonsterCatalog.Variety> Transitioned = new();
    volatile bool unloaded;

    public void Clear()
    {
        // Keep loot in the encounter until the scheduled close. A direct ground add here would skip
        // preparation and party allocation and show held items to the party before the Breach closed.
        unloaded = true;
        foreach (var (instance, current) in encounters)
            current.Checkpoint.Flush(instance, StateKey, serialization, retire: true);
        encounters.Clear();
        delvePopulateGates.Clear();
        areaInfos.Clear();
    }

    static bool Enrage => SystemSettings.Default.Get("breach_enrage") != 0;

    /// <summary>The instance's Breaches, or null when it placed none.</summary>
    public Encounter? Of(InstanceState instance)
    {
        if (unloaded) return null;
        if (encounters.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(StateKey, out var text)) return null;
        return encounters.GetValue(instance, _ =>
        {
            var restored = JsonSerializer.Deserialize<Encounter>(text, serialization) ?? new();
            foreach (var b in restored.Breaches)
            {
                if (b.Initiator != 0) restored.OwnedMonsters[b.Initiator] = b;
                foreach (uint id in b.Monsters) { restored.AllMonsterIds.TryAdd(id, 0); restored.OwnedMonsters[id] = b; }
                foreach (uint id in b.FinalMonsters) restored.OwnedMonsters[id] = b;
                foreach (uint id in b.Bosses) restored.OwnedMonsters[id] = b;
                foreach (uint id in b.ExtraMonsters) restored.OwnedMonsters[id] = b;
                FromMainSave(b);
                foreach (uint id in b.Monsters)
                    if (!b.CreditedDeaths.Contains(id)) b.Uncredited.Add(id);
                if (b.SavedLoot is { } saved)
                {
                    b.Falling = saved.Items;
                    b.FallFrom = (saved.X, saved.Y);
                    b.FallAt = saved.At;
                    b.Fallen = saved.Fallen;
                    b.SavedLoot = null;
                    PublishLoot(restored, b);
                }
            }
            return restored;
        });
    }

    public bool AllStabilisedAndClosed(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } encounter) return false;
        lock (encounter)
            return encounter.Breaches.Count > 0
                && encounter.Breaches.All(b => b.Stabilised && b.State == Closing);
    }

    public bool IsActivePause(Player player)
    {
        if (player.Instance is not { } instance || !encounters.TryGetValue(instance, out var encounter)) return false;
        for (int i = 0; i < encounter.Breaches.Count; i++)
        {
            var b = encounter.Breaches[i];
            if (!b.Gone && b.Open) return true;
        }
        return false;
    }

    internal void Flush(InstanceState? instance)
    {
        if (instance is null)
        {
            foreach (var (owner, current) in encounters)
                current.Checkpoint.Flush(owner, StateKey, serialization);
        }
        else if (encounters.TryGetValue(instance, out var current))
            current.Checkpoint.Flush(instance, StateKey, serialization);
    }

    void Save(InstanceState instance, Encounter encounter)
    {
        if (!unloaded) encounter.Checkpoint.Save(instance, StateKey, JsonSerializer.Serialize(encounter, serialization));
    }

    /// <summary>A close saved by main carries main's ramp Shown/Ease (an Ease of 0.2 s up to 1e6 s), which could hold the
    /// shrink for days: such a Breach gets the won close (100 over 5 s) from its saved start.</summary>
    internal static void FromMainSave(Breach b)
    {
        if (!b.Gone && b.State >= ClosingEnraged && b.Line != Closing && !OwnClose(b))
            (b.Shown, b.Ease) = CloseFrom(CloseRadius);
    }

    /// <summary>Whether Shown/Ease are a close <see cref="Close"/> set (<see cref="CloseFrom"/>: Ease = Shown / CloseSpeed,
    /// at most the won close's); main's ramp values almost never are.</summary>
    static bool OwnClose(Breach b) =>
        b.Ease >= 0 && b.Ease <= CloseFrom(CloseRadius).Seconds && Math.Abs(b.Shown - b.Ease * CloseSpeed) < 0.01;

    static BreachAtlas AtlasOf(Player player, Encounter encounter) => encounter.Atlas ??= BreachAtlas.From(player);

    public Task<string?> Populate(AreaPopulated area)
    {
        if (TempleInitiators(area.Player).ToArray() is { Length: > 0 } sites)
        {
            int index = 0;
            return Populate(area.Player, area.Seed, area.Taken, (_, _) => index < sites.Length ? sites[index++] : null);
        }
        return Populate(area.Player, area.Seed, area.Taken, (taken, rng) => AreaPopulation.EncounterSpot(area, taken, rng));
    }

    /// <summary>The Delve scene's Breach room (<c>encounter_major_breach.arm</c>, Delve feature 8): the generic monster
    /// population does not run in the mine, so the entering player's scene places its Breach (<see cref="Populate(Player, int,
    /// IReadOnlyList{ValueTuple{int, int}}, Func{List{ValueTuple{int, int}}, Random, ValueTuple{int, int}?})"/>).</summary>
    public async Task<string?> PopulateDelve(Player player)
    {
        if (DelveBreach(player) is not { } room || player.Instance is not { } instance || Of(instance) is not null)
            return null;
        var gate = delvePopulateGates.GetValue(instance, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            if (Of(instance) is not null) return null;
            return await Populate(player, AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed), [], (_, _) =>
            {
                // The room's own Breach spot (its rotation is already in X/Y), the room centre only when the room has none.
                var spot = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == DelveBreachSpot);
                return player.Layout.Near(spot is null ? (room.X + room.Width / 2, room.Y + room.Height / 2) : (spot.X, spot.Y));
            });
        }
        finally { gate.Release(); }
    }

    async Task<string?> Populate(Player player, int seed, IReadOnlyList<(int X, int Y)> populated,
        Func<List<(int X, int Y)>, Random, (int X, int Y)?> spot)
    {
        if (player.Instance is not { } instance) return "no instance";
        if (Of(instance) is not null) return "the instance has its Breaches already";
        if (RulesetRow is not { } row || Initiator is not { } initiator) return "the client data has no Breach ruleset or Initiator";
        var (components, states, _) = initiator;
        var layout = player.Layout;
        if (!Eligible(player)) return "not a map or Part 2 combat area";
        if (!PlacesUnstable(player)) return "a campaign Hive area (the Hive defence runs instead of Unstable Breaches)";
        if (layout.Walkable is null) return "no walk map";
        var (count, roll) = Count(player, unchecked((uint)seed));
        if (count <= 0) return $"the roll gave none ({roll})";
        var rng = new Random(unchecked(seed ^ (int)RollSalt));
        var atlas = BreachAtlas.From(player);
        var taken = populated.ToList();
        var encounter = new Encounter { Atlas = atlas };
        double now = AreaTime(player);
        for (int i = 0; i < Math.Min(count, 32); i++)
        {
            if (spot(taken, rng) is not { } site) break;
            taken.Add(site);
            var breach = new Breach
            {
                Index = (byte)i,
                X = site.X,
                Y = site.Y,
                Initiator = instance.World.TakeObjectId(),
                Since = now,
                Line = Inactive,
            };
            PlanBreachObjects(layout, instance, breach, atlas, rng);
            encounter.Breaches.Add(breach);
            encounter.OwnedMonsters[breach.Initiator] = breach;
        }
        if (encounter.Breaches.Count == 0) return "no open ground for a Breach";
        encounters.AddOrUpdate(instance, encounter);
        Save(instance, encounter);
        var members = Members(player);
        if (!members.Contains(player)) members.Insert(0, player);
        uint type = InstanceEntities.ObjectTypeHash(InitiatorType);
        foreach (var breach in encounter.Breaches)
        {
            var blob = new QuestObject(breach.X, breach.Y, components) { StateMachine = states.Set("encounter_state", Inactive) }.Blob();
            await SendWorldCreate(player, breach.Initiator, () => InstanceEntities.CreateObject(breach.Initiator, type, blob),
                $"0x02bb Breach {breach.Index} Initiator 0x{breach.Initiator:x} at ({breach.X}, {breach.Y})", wake: true, awaitBirth: false);
            await Broadcast(members, LineFor(row, breach, breach.Line, atlas, 0), $"0x02c9 Breach {breach.Index} ruleset idle");
        }
        Console.WriteLine($"[breach] {layout.Id}: {roll} gave {count}; placed {encounter.Breaches.Count}: " +
            string.Join(", ", encounter.Breaches.Select(b => $"({b.X}, {b.Y})")));
        return null;
    }

    static void PlanBreachObjects(AreaLayout layout, InstanceState instance, Breach breach, BreachAtlas atlas, Random rng)
    {
        // No BrequelStabiliser: it is the Hive's "Summon Ailith" object (BrequelStabiliser.ot, Breach minimap hand), not
        // part of an Unstable Breach, which used to get 1-2 of them.
        int stabCount = 0;
        for (int s = 0; s < stabCount; s++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            double dist = 28 + rng.NextDouble() * 34;
            var cell = layout.Near(((int)Math.Round(breach.X + Math.Cos(angle) * dist),
                (int)Math.Round(breach.Y + Math.Sin(angle) * dist)));
            breach.Stabilisers.Add(new Stabiliser { Id = instance.World.TakeObjectId(), X = cell.X, Y = cell.Y });
        }

        if (atlas.NoChests) return;
        // An Unstable Breach has no chests of its own: Grasping Coffers (BreachBoxChest01-04, the classic Breach's Clasped
        // Hands) are not placed by any 3.29 Brequel layout. Only the legacy modifiers that grant them ("Breaches in Area
        // contain {0} additional Clasped Hands", "Breaches contain a Breachlord's Clasped Hand") still add some. It used
        // to place 2-4 and a 25% large one in every Breach.
        int smallCount = atlas.AdditionalChests;
        int largeCount = (atlas.HasLargeChest || (atlas.LargeChestChancePct > 0 && rng.Next(100) < atlas.LargeChestChancePct) ? 1 : 0)
            + atlas.AdditionalLargeChests;
        if (atlas.HandsAreSmall) { smallCount += largeCount; largeCount = 0; }
        int totalChests = Math.Min(12, smallCount + largeCount);
        for (int c = 0; c < totalChests; c++)
        {
            bool large = c < largeCount;
            double angle = (c + rng.NextDouble() * 0.6) * Math.Tau / Math.Max(1, totalChests);
            double dist = 22 + rng.NextDouble() * 52;
            var cell = layout.Near(((int)Math.Round(breach.X + Math.Cos(angle) * dist),
                (int)Math.Round(breach.Y + Math.Sin(angle) * dist)));
            breach.Chests.Add(new BreachChest
            {
                Id = instance.World.TakeObjectId(),
                X = cell.X,
                Y = cell.Y,
                Rotation = (float)(rng.NextDouble() * Math.Tau),
                Model = BrequelChestModels[large ? BrequelChestModels.Length - 1 : rng.Next(BrequelChestModels.Length)],
                IsLarge = large,
            });
        }
    }

    /// <summary>The Act 6 Coast area id (<c>2_6_2</c>), where Ailith's first-encounter intro runs before the Monastery unlocks.</summary>
    internal const string CoastAreaId = "2_6_2";

    const string DelveAreaId = "Delve_Main", DelveBreachRoom = "/encounter_major_breach.arm",
        DelveBreachSpot = "Metadata/Terrain/Leagues/Delve/Objects/EncounterControlObjects/BreachEncounterController";

    /// <summary>3.28.0: Delve's Breach rooms (feature 8, "Whispering Gallery") contain an Unstable Breach. The mine terrain
    /// carries the room only when the Delve trip's generation chose that feature; the room's own spot is its centre.</summary>
    static PlacedArmRoom? DelveBreach(Player player) => player.Layout.Id == DelveAreaId && player.Layout.Level is { } level
        ? level.Rooms.FirstOrDefault(r => r.Path.EndsWith(DelveBreachRoom, StringComparison.OrdinalIgnoreCase)) : null;

    // IncursionRooms 25/47/69 place one, two or three native initiators in breech_present_*.arm.
    // Only the present Temple uses them. BreachAtlas already reads the room's time-passed stat.
    static IEnumerable<(int X, int Y)> TempleInitiators(Player player)
    {
        if (!player.Layout.Id.StartsWith("Incursion_Temple", StringComparison.Ordinal)
            || player.Layout.Level is not { } level) yield break;
        foreach (var spot in level.RoomObjects)
            if (spot.Type == InitiatorType) yield return (spot.X, spot.Y);
    }

    internal static bool Eligible(Player player) =>
        DelveBreach(player) is not null || TempleInitiators(player).Any()
        || player.Layout.Id is not (FortressAreaId or BossAreaId or MonasteryAreaId)
        && AllowsRandomLeagueEncounters(player)
        && (MapDevices.IsMapArea(player.Layout.Hash) || player.Layout.Id.StartsWith("2_", StringComparison.Ordinal));

    /// <summary>Where Unstable Breaches are placed and announced: <see cref="Eligible"/> minus areas with a ground Hive room
    /// (those run the Hive defence instead; the area tick still binds there).</summary>
    static bool PlacesUnstable(Player player) => Eligible(player) && !BreachHive.HoldsRoomHive(player.Layout);

    /// <summary>The area header's (0x1d) row: the area holds Breaches, or its population will place some.</summary>
    public (byte Row, byte? PreloadGroup)? HeaderRuleset(Player player)
    {
        if (player.Instance is not { } instance || RulesetRow is not { } row || !PlacesUnstable(player)) return null;
        return Of(instance) is { Breaches.Count: > 0 }
            || Count(player, unchecked((uint)AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed))).Count > 0 ? (row, null) : null;
    }

    AreaInfo? AreaInfoOf(string layoutId, byte level)
    {
        var key = (layoutId, level);
        if (areaInfos.TryGetValue(key, out var cached)) return cached;
        try
        {
            var loaded = AreaInfo.Load(GamePack.Default.TryRead, layoutId, level);
            areaInfos[key] = loaded;
            return loaded;
        }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException)
        {
            areaInfos[key] = null;
            return null;
        }
        catch (IOException)
        {
            // Transient I/O error: leave uncached so a later attempt can retry.
            return null;
        }
    }

    internal static AreaInfo? LoadAreaInfoUncached(string layoutId, byte level)
    {
        try { return AreaInfo.Load(GamePack.Default.TryRead, layoutId, level); }
        catch (Exception e) when (e is ArgumentException or IOException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>True when <c>Dimensional Foothold</c> (<c>MapOnlyBreachHives</c>) converts a successful Breach roll
    /// in this map into a ground Hive (matching <see cref="UnstableBreaches"/> suppressing Unstable
    /// Breaches).</summary>
    internal bool RolledDimensionalFootholdHive(Player player) =>
        RolledDimensionalFootholdHive(player, AreaInfoOf);

    internal static bool RolledDimensionalFootholdHive(Player player, Func<string, byte, AreaInfo?> loadAreaInfo)
    {
        if (player.Instance?.KeptAreaStats is not { } kept) return false;
        if (kept.GetValueOrDefault(Stat.MapOnlyBreachHives) == 0
            || kept.GetValueOrDefault(Stat.MapOnlyUnstableBreaches) != 0) return false;
        if (LeagueChances.Current.LeagueOf(LeagueChances.Breach) is { } league
            && LeagueChances.Forced(league.Id) is not null)
            return false;
        if (loadAreaInfo(player.Layout.Id, AreaLevel(player)) is not { } info) return false;
        var stats = kept.ToDictionary(s => (int)s.Key, s => s.Value);
        uint seed = unchecked((uint)AreaPopulation.PopulationSeed(player.Layout.Hash, player.Seed));
        return RollBreach(info with { Stats = stats, HardMode = LeagueFor(player).HardMode },
            new LevelRandom(unchecked(seed ^ RollSalt), false)).ConvertedToHive;
    }

    (int Count, string Roll) Count(Player player, uint seed)
    {
        string layoutId = player.Layout.Id;
        if (DelveBreach(player) is not null) return (1, "the Delve Breach room");
        int temple = TempleInitiators(player).Count();
        if (temple > 0) return (temple, "the Temple Breach room");
        if (LeagueChances.Current.LeagueOf(LeagueChances.Breach) is { } league && LeagueChances.Forced(league.Id) is int forced)
            return (LeagueChances.Current.Count(layoutId, LeagueChances.Breach, new Random(unchecked((int)(seed ^ RollSalt)))),
                $"Game_LEAGUE_CHANCES {forced}%");
        var info = AreaInfoOf(layoutId, AreaLevel(player));
        if (info is null) return (0, "area row not read");
        var stats = player.Instance.KeptAreaStats?.ToDictionary(s => (int)s.Key, s => s.Value) ?? [];
        return (UnstableBreaches(info with { Stats = stats, HardMode = LeagueFor(player).HardMode },
            new LevelRandom(unchecked(seed ^ RollSalt), false)), "the area's roll");
    }

    static (int UnstableCount, bool ConvertedToHive) RollBreach(AreaInfo area, LevelRandom rng)
    {
        if (area.IsTown || area.RandomnessDisabled || area.AreaType is 0x13 or 0x20 or 0xb || area.Hash16 is 0x8f53 or 0x7757
            || area.RolledLeagueChance is null) return (0, false);
        int S(uint id) => area.Stat((int)id);
        if (S(Stat.IsBlightedMap) != 0 || S(Stat.MapNukeEverything) != 0 || S(Stat.GoAwayOtherLeagues) != 0
            || S(Stat.MapDisableBreachAbyss) != 0 || S(Stat.AtlasKeystoneNoExtraContent) != 0
            || (S(Stat.MapDisableLeagues) & (1 << LeagueChances.Breach)) != 0) return (0, false);
        bool Roll(int chance) => chance > 0 && (chance >= 100 || rng.Next(100u) < (uint)chance);
        int extra = Math.Max(0, S(Stat.MapContainsAdditionalUnstableBreaches));
        bool rolled = ExtraTerrainFeatures.LeagueCount(area, rng, LeagueChances.Breach) != 0;
        if (rolled)
        {
            bool first = S(Stat.MapFirstBrequelEncounter) != 0 && S(Stat.MapOnlyUnstableBreaches) == 0;
            bool onlyHives = !(S(Stat.MapOnlyBreachHives) == 0 || S(Stat.MapOnlyUnstableBreaches) != 0);
            bool hive = S(Stat.MapContainsBreachHive) != 0 || first
                || (extra == 0 && (S(Stat.MapOnlyUnstableBreaches) == 0 || S(Stat.MapOnlyBreachHives) != 0)
                    && (onlyHives || rng.Next(100u) < 50));
            if (hive) return (0, true);
        }
        int count = (rolled ? 1 : 0) + extra;
        if (extra != 0 || rolled)
        {
            if (Roll(S(Stat.MapBreachPctChanceFor10AdditionalBreach))) count += 10;
            if (Roll(S(Stat.MapBreachPctChanceFor3AdditionalBreach))) count += 3;
            if (Roll(S(Stat.MapBreachPctChanceFor2AdditionalBreach))) count += 2;
            if (Roll(S(Stat.MapBreachPctChanceFor1AdditionalBreach))) count += 1;
        }
        return (count, false);
    }

    public static int UnstableBreaches(AreaInfo area, LevelRandom rng) => RollBreach(area, rng).UnstableCount;

    public async Task Enter(Player player)
    {
        // All Breaches finished still get their closed lines: the hands stay in state 4.
        if (player.Instance is not { } instance || RulesetRow is not { } row || Of(instance) is not { } encounter) return;
        await encounter.Gate.WaitAsync();
        try
        {
            var atlas = AtlasOf(player, encounter);
            // Every index gets a line, a finished Breach its closed one (its hand stays in state 4): the reader
            // (0x141686ef0) sizes its slots to the highest index and leaves the others null, and the HUD getter
            // (0x141686d90) reads each slot without a null check, so a gap (re-entering after Breach 3 of 0..5 closed)
            // crashed the client (live 2026-12-02).
            foreach (var breach in encounter.Breaches)
                await Send(player, breach.Line < 0
                        ? InstanceRulesets.Data(row, BreachRulesets.Body(breach.Index, breach.X, breach.Y, Inactive))
                        : LineFor(row, breach, breach.Gone ? Closing : breach.Line, atlas, AreaTime(player)),
                    $"0x02c9 Breach {breach.Index} ruleset (state {(breach.Line < 0 ? Inactive : breach.Gone ? Closing : breach.State)})");
            if (encounter.EnvironmentOn && EnvRow is { } onEnv)
            {
                AreaEnvironments.EnsureState(player, "breach", (onEnv, (float)EnvSeconds));
                await AreaEnvironments.Sync(player, "0x00df Breach environment override");
            }
        }
        finally { encounter.Gate.Release(); }
    }

    const double DirtyFlushSeconds = 0.25;

    public async Task Step(Player runner)
    {
        if (runner.Instance is not { } instance || Of(instance) is not { } encounter || !Current(runner) || runner.Paused
            || !IsMonsterRunner(runner)) return;
        if (!encounter.EnvironmentOn && encounter.Breaches.All(b => b.Gone)) return;
        if (!await encounter.Gate.WaitAsync(0)) return;
        try
        {
            bool changed = true;
            // A tick that throws still saves what it committed (e.g. Vruun's raise cleared before his spawn).
            try { changed = await Advance(runner, encounter); }
            finally
            {
                double now = AreaTime(runner);
                if (changed || (encounter.Checkpoint.Dirty && now - encounter.LastSavedAt >= DirtyFlushSeconds))
                {
                    Save(instance, encounter);
                    encounter.LastSavedAt = now;
                }
            }
        }
        finally { encounter.Gate.Release(); }
    }

    public Task OnMonsterKilled(MonsterKill kill)
    {
        if (unloaded || kill.Player.Instance is not { } instance || Of(instance) is not { } encounter
            || !encounter.AllMonsterIds.ContainsKey(kill.Monster.ObjectId)) return Task.CompletedTask;
        return CreditDeath(kill, instance, encounter, indirect: false);
    }

    internal async Task CreditDeath(MonsterKill kill, InstanceState instance, Encounter encounter, bool indirect)
    {
        var player = kill.Player;
        await encounter.Gate.WaitAsync();
        try
        {
            if (unloaded || !encounters.TryGetValue(instance, out var current) || current != encounter) return;
            var actor = ReferenceEquals(player.Instance, instance) && Current(player)
                ? player
                : instance.PlayersExcept(0).FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && Current(p));
            if (actor is null) return;
            uint id = kill.Monster.ObjectId;
            if (!encounter.AllMonsterIds.ContainsKey(id) || !encounter.OwnedMonsters.TryGetValue(id, out var breach)
                || !breach.Open || breach.Gone || breach.CompletionAwarded || !breach.CreditedDeaths.Add(id)) return;
            if (indirect) breach.IndirectKills++;
            var atlas = AtlasOf(actor, encounter);
            int experience = Monsters.Find(kill.Monster.VarietyId)?.ExperienceMultiplier ?? 100;
            await CreditKill(actor, encounter, breach, id, kill.Monster.Rarity, experience,
                (kill.Monster.X, kill.Monster.Y), atlas);
        }
        finally { encounter.Gate.Release(); }
    }

    /// <summary>What an activated stabiliser adds to the kill bar, of the max radius: the 180 of 965 kill score it gave
    /// before the 3.30 ring, of the bar above its start. ESTIMATED; unreached while PlanBreachObjects places no
    /// stabilisers (3.29 Unstable Breaches).</summary>
    const double StabiliserShare = 180.0 / 965 * (1 - KillStart);

    async Task CreditKill(Player player, Encounter encounter, Breach breach, uint killId, MonsterRarity rarity,
        int experience, (int X, int Y) at, BreachAtlas atlas)
    {
        breach.Kills++;
        // The kill bar: the variety's experience and its rarity, of the max radius (BreachTables.KillStep).
        breach.KillRadius += atlas.EffectiveMaxRadius * KillStep * Math.Max(1, experience) / 100.0 * KillRarityFactor(rarity);

        var counts = (breach.Kills, breach.IndirectKills, breach.KillRadius);
        byte index = breach.Index;
        encounter.Checkpoint.Publish(index, copy =>
        {
            if (copy.Breaches.Find(b => b.Index == index) is not { } target) return;
            (target.Kills, target.IndirectKills, target.KillRadius) = counts;
            (target.CreditedDeaths ??= []).Add(killId);
        }, append: true);

        // Award Hiveblood on every Breach monster kill (scaled by rarity + Atlas). Wombgifts come from completing
        // the encounter (stabilised payout), not from individual kills.
        int baseBlood = rarity switch
        {
            MonsterRarity.Unique => 45,
            MonsterRarity.Rare => 16,
            MonsterRarity.Magic => 5,
            _ => 2,
        };
        await GiveHiveblood(player, atlas.ScaleHiveblood(player, baseBlood, enragedBonus: breach.State == Enraged));
    }

    /// <summary>Keeps a Wombgift rolled during an Unstable Breach with the Breach's held loot, so it falls only when
    /// the Breach ends; false when the Breach is not active (already closed) and the drop falls where it is.</summary>
    internal bool TryHoldWombgift(Player player, Breach breach, Item gift)
    {
        if (ItemsFor(player).ByHash(gift.TypeHash) is not { } type) return false;
        if (player.Instance is not { } instance || Of(instance) is not { } encounter) return false;
        lock (breach.HeldLoot)
        {
            if (unloaded || breach.Gone || breach.State == Inactive) return false;
            breach.HeldLoot.Add(new ItemDrops.Drop(gift, type));
            if (!PublishLoot(encounter, breach))
            {
                breach.HeldLoot.RemoveAt(breach.HeldLoot.Count - 1);
                return false;
            }
        }
        return true;
    }

    /// <summary>Holds a Wombgift for the active Unstable Breach that owns <paramref name="ownerId"/>, if any.</summary>
    internal bool TryHoldWombgift(Player player, uint ownerId, Item gift)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } encounter
            || !encounter.OwnedMonsters.TryGetValue(ownerId, out var breach)) return false;
        return TryHoldWombgift(player, breach, gift);
    }

    /// <summary>Applies Atlas Breach loot modifiers to Breach wave monsters.</summary>
    public void OnDrops(DropRoll drop)
    {
        if (drop.Player.Instance is not { } instance || Of(instance) is not { } encounter) return;
        var player = drop.Player;
        if (!global::Game.TryGetMonsterOwner(player, drop.Monster, encounter.OwnedMonsters, out var breach)
            || breach.Gone || breach.State == Inactive) return;
        var atlas = AtlasOf(player, encounter);
        if (atlas.BrequelMonsterRarityPct != 0)
            drop.Rarity *= Math.Max(0.25, 1.0 + atlas.BrequelMonsterRarityPct / 100.0);
        atlas.ApplyAstrolabeReward(drop);
        if (atlas.MonsterUniqueItemDropChancePct != 0)
            drop.Rarity *= Math.Max(0.25, 1.0 + atlas.MonsterUniqueItemDropChancePct / 200.0);
        // League monsters drop fewer maps: Mods LeagueDropPenalty, map_related_item_drop_chance_+%_final_from_league -50.
        drop.MapRelated *= 1 + LeagueMapDropPct / 100.0;
        // A Breach's monsters drop nothing where they die: it is kept and, once the Breach has closed, falls in a
        // spiral around the player. Only committed drops, after map suppression, corruption and identification run.
        drop.AddPlacing(drops =>
        {
            // After an unload nothing reads HeldLoot any more: let the drops fall where the monster died.
            lock (breach.HeldLoot)
            {
                if (unloaded || breach.Gone) return;
                breach.HeldLoot.AddRange(drops);
                if (!PublishLoot(encounter, breach)) return;
            }
            drops.Clear();
        });
    }

    // Called by the loot owner. A falling item is claimed before ground hooks or sends.
    static bool PublishLoot(Encounter encounter, Breach breach)
    {
        byte index = breach.Index;
        var (x, y) = breach.FallFrom;
        var at = breach.FallAt;
        int fallen = breach.Fallen;
        Item[] falling = [.. breach.Falling ?? []];
        ItemDrops.Drop[] held = [.. breach.HeldLoot];
        return encounter.Checkpoint.Publish(index, copy =>
        {
            if (copy.Breaches.Find(b => b.Index == index) is { } target)
                target.SavedLoot = falling.Length == 0 && held.Length == 0 ? null :
                    new([.. falling, .. ItemDrops.Stacked(held).Select(d => d.Item)], x, y, at, fallen);
        }, items: true);
    }

    /// <summary>Drops the held loot that is due over <see cref="LootSeconds"/> from a frame after the closed line,
    /// walking around the player. True once all fell.</summary>
    async Task<bool> DropFallingLoot(Player player, Encounter encounter, Breach breach, double now)
    {
        if (breach.Falling is not { } falling) return false;
        // The kept currency falls in stacks (e.g. twenty-one Chaos Orbs as 20 and 1), not one world item each; loot of a
        // monster that died during the close joins the walk.
        lock (breach.HeldLoot)
        {
            if (unloaded) return false;
            if (breach.HeldLoot.Count > 0)
            {
                falling.AddRange(ItemDrops.Stacked(breach.HeldLoot).Select(d => d.Item));
                breach.HeldLoot.Clear();
            }
        }
        var at = breach.FallFrom;
        double gap = LootGap(falling.Count);
        var instance = player.Instance;
        while (breach.Fallen < falling.Count && now >= breach.FallAt + breach.Fallen * gap)
        {
            if (!Current(player) || !ReferenceEquals(player.Instance, instance)) return false;
            // Claim the item before calling the ground hooks. A concurrent unload saves only the rest.
            int i;
            lock (breach.HeldLoot)
            {
                if (unloaded) return false;
                i = breach.Fallen++;
                if (!PublishLoot(encounter, breach)) return false;
            }
            double angle = LootWalkAngle(i), radius = LootWalkRadius(i);
            // Near never returns the cell itself (it searches rings 6-20): resolve once, keeping a walkable walk point.
            // An item counts as fallen once it is on the ground: a spot or ground add that fails is tried again next
            // tick, its last try at the centre, and only an item that fails there too is given up (logged). A failed
            // send is not retried: the item is already on the ground (a retry would add it twice).
            WorldItemObject ground;
            uint id;
            try
            {
                var spot = breach.FallTries < FallRetries
                    ? player.Layout.Validated(((int)Math.Round(at.X + Math.Cos(angle) * radius), (int)Math.Round(at.Y + Math.Sin(angle) * radius)))
                    : at;
                ground = new WorldItemObject(spot.X, spot.Y, falling[i]);
                id = player.Instance.Ground.Add(ground, player);
                if (id == 0) { breach.FallTries = 0; continue; }
            }
            catch (Exception e)
            {
                Console.WriteLine($"[breach] Breach {breach.Index}: held item {i} failed to drop (try {breach.FallTries + 1}): {e.Message}");
                lock (breach.HeldLoot)
                {
                    if (!unloaded && breach.FallTries++ < FallRetries)
                    {
                        breach.Fallen = i;
                        PublishLoot(encounter, breach);
                        return false;
                    }
                }
                breach.FallTries = 0;
                continue;
            }
            breach.FallTries = 0;
            try { await SendGroundItem(player, id, ground, "Unstable Breach monster loot", justDropped: true); }
            catch (Exception e) { Console.WriteLine($"[breach] Breach {breach.Index}: held item {i} is on the ground, its send failed: {e.Message}"); }
        }
        if (breach.Fallen < falling.Count) return false;
        // Loot held while the last drops were awaited joins the walk next tick.
        lock (breach.HeldLoot)
        {
            if (unloaded || breach.HeldLoot.Count > 0) return false;
            breach.Gone = true;
            breach.Falling = null;
            PublishLoot(encounter, breach);
        }
        if (falling.Count > 0)
            Console.WriteLine($"[breach] Breach {breach.Index}: {falling.Count} held item(s) fell at ({at.X}, {at.Y})");
        return true;
    }

    /// <summary>Honors <c>map_breach_monster_granted_experience_+%</c> on Breach wave monsters.</summary>
    public void OnExperience(ExperienceGain gain)
    {
        if (gain.Player.Instance is not { } instance || Of(instance) is not { } encounter) return;
        if (!encounter.AllMonsterIds.ContainsKey(gain.Monster.ObjectId)) return;
        var atlas = AtlasOf(gain.Player, encounter);
        if (atlas.MonsterGrantedExperiencePct != 0)
            gain.Experience = (uint)Math.Max(1, Math.Round(gain.Experience * Math.Max(0.25, 1.0 + atlas.MonsterGrantedExperiencePct / 100.0)));
    }

    /// <summary>Handles clicking Grasping Coffers (<c>BrequelChestBase</c>) and <c>BrequelStabiliser</c> objects inside Unstable Breaches.</summary>
    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } encounter) return false;
        Breach? ownerBreach = null;
        BreachChest? chest = null;
        Stabiliser? stab = null;
        foreach (var b in encounter.Breaches)
        {
            // The chests stay in the world after the Breach closes; only its stabilisers go.
            if (b.Chests.FirstOrDefault(c => c.Created && c.Id == use.TargetId) is { } foundChest)
            {
                ownerBreach = b; chest = foundChest; break;
            }
            if (b.Gone) continue;
            if (b.Stabilisers.FirstOrDefault(s => s.Created && s.Id == use.TargetId) is { } foundStab)
            {
                ownerBreach = b; stab = foundStab; break;
            }
        }
        if (ownerBreach is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
        var cell = chest is not null ? (chest.X, chest.Y) : (stab!.X, stab.Y);
        int reach = chest is not null ? 4 : 15;
        if (!TryBeginObjectWalk(player, requestedAt, cell.X, cell.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, cell.X, cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await encounter.Gate.WaitAsync();
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            var atlas = AtlasOf(player, encounter);
            var rng = AreaRng(player);
            if (chest is not null && !chest.Opened)
            {
                chest.Opened = true;
                chest.Id = await ShowChestOpened(player, chest.Id, chest.X, chest.Y, chest.Rotation, chest.Model);
                int dropLevel = AreaLevel(player);
                var dropCell = (chest.X, chest.Y);
                bool isLarge = chest.IsLarge;
                var placed = await PlaceBreachChestRewards(player, dropCell, dropLevel, atlas, rng, brokenSpawners: 0,
                    isLarge: isLarge, isFortress: false, holdWombgift: gift => TryHoldWombgift(player, ownerBreach, gift));
                if (placed.Count > 0)
                    await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds,
                        viewer => PresentBreachChestRewards(viewer, placed));
                // map_breach_%_chance_to_spawn_breachlord_on_opening_large_chest
                if (chest.IsLarge && !ownerBreach.BossSpawned && !atlas.NoBosses
                    && atlas.SpawnBossOnLargeChestPct > 0 && rng.Next(100) < atlas.SpawnBossOnLargeChestPct)
                {
                    ownerBreach.BossSpawned = true;
                    if (await BreachBosses.SpawnWildBoss(player, (chest.X, chest.Y), AreaLevel(player), atlas, rng) is var chestBoss and not 0)
                    {
                        ownerBreach.ExtraMonsters.Add(chestBoss);
                        encounter.OwnedMonsters[chestBoss] = ownerBreach;
                    }
                }
                Save(instance, encounter);
            }
            else if (stab is not null && !stab.Activated && ownerBreach.Open)
            {
                stab.Activated = true;
                ownerBreach.KillRadius += atlas.EffectiveMaxRadius * StabiliserShare;
                await SetObjectStates(player, stab.Id, StabiliserType, ("interaction_state", 1), ("bomb_defence", 2));
                await GiveHiveblood(player, atlas.ScaleHiveblood(player, 25));
                Save(instance, encounter);
            }
        }
        finally
        {
            encounter.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    async Task<bool> Advance(Player runner, Encounter encounter)
    {
        double now = AreaTime(runner);
        var members = Members(runner);
        byte row = RulesetRow!.Value;
        var atlas = AtlasOf(runner, encounter);
        bool changed = false;
        foreach (var breach in encounter.Breaches)
        {
            if (unloaded) break;
            if (breach.Gone) continue;
            switch (breach.State)
            {
                case Inactive:
                    if (encounter.Breaches.Count(b => !b.Gone && b.Open) >= MaxOpen || !members.Any(m => Touches(m, breach))) break;
                    breach.TouchedAt = now;
                    breach.OpenedOrder = ++encounter.BreachesOpened;
                    // The environment first, then the state: the order Delirium's start sends them in.
                    if (!encounter.EnvironmentOn && EnvRow is { } onEnv)
                    {
                        await AreaEnvironments.Set(runner, "breach", onEnv, (float)EnvSeconds,
                            $"0x00df Breach environment override [{onEnv} slot 0], {EnvSeconds:0.0} s");
                        encounter.EnvironmentOn = true;
                    }
                    breach.KillRadius = KillStart * atlas.EffectiveMaxRadius;
                    await SetState(runner, breach, Expanding, now);
                    await RevealBreachObjects(runner, breach);
                    changed = true;
                    break;

                case Expanding:
                {
                    float max = atlas.EffectiveMaxRadius;
                    // A save from before the kill bar was a radius (a touched Breach of ours starts at KillStart): give it
                    // a touch's head start over the timer plus any kill credited since the restore, capped below a full
                    // bar so it does not stabilise on its first tick (a save near main's 60 s timeout, whose timer is
                    // past the cap, collapses at once; main's score is not convertible). Before the kills below credit.
                    if (breach.KillRadius < KillStart * max)
                        breach.KillRadius = Math.Min((TimerRadius(Clock(breach, atlas, now)) + KillStart) * max + breach.KillRadius, 0.95 * max);
                    // Fallback death sync in case any wave monster died outside standard Kill dispatch.
                    if (await SyncMissedDeaths(runner, encounter, breach, atlas)) changed = true;
                    // Proximity activation of Stabilisers when player walks onto them
                    await CheckStabiliserProximity(runner, members, breach, atlas);
                    await SpawnWave(runner, members, encounter, breach, atlas, now);
                    // Two bars (3.30 capture): the kill bar (the ring's target) moves only with the kills; the timer (the
                    // ground the client draws) runs on its own up to it. A full kill bar stabilises the Breach once the
                    // timer has run up to it; the timer catching the kill bar first collapses it.
                    if (breach.StabiliseAt is { } stabiliseAt)
                    {
                        if (now < stabiliseAt) break;
                        breach.StabiliseAt = null;
                        breach.Stabilised = true;
                        // Every stabilised Breach keeps a final fight with its enraged rares; a boss roll also draws
                        // players in at once and raises Vruun when those rares die. The roll is committed before any
                        // send: a failed send or spawn below must not win the Breach without Vruun.
                        bool boss = RollsBoss(runner, breach, atlas);
                        if (boss) (breach.BossSpawned, breach.BossDue) = (true, true);
                        await SetState(runner, breach, Enraged, now);
                        await SendLine(members, row, breach, Enraged, atlas, now, "enraged (stabilised)");
                        if (boss)
                        {
                            // The draw-in is a visual: its failure must not keep the rares from rising.
                            try { await DrawIn(runner, members, breach, atlas); }
                            catch (Exception e) { Console.WriteLine($"[breach] Breach {breach.Index}: draw-in failed: {e.Message}"); }
                        }
                        // A stabilised Breach always releases its final rares; Vruun, when rolled, rises after they die.
                        await SpawnEnrageReinforcements(runner, encounter, breach, atlas);
                        changed = true;
                        break;
                    }
                    double clock = Clock(breach, atlas, now);
                    float timer = (float)(TimerRadius(clock) * max), kills = (float)Math.Min(breach.KillRadius, max);
                    // A kill lifting the kill bar over a held timer ends the hold.
                    if (breach.HoldAt is { } heldFrom && kills > timer)
                    {
                        breach.Held += now - heldFrom;
                        breach.HoldAt = null;
                        changed = true;
                    }
                    bool full = Enrage && breach.Kills > 0 && breach.KillRadius >= max && now - breach.TouchedAt!.Value >= ClipActivate;
                    if (full || breach.Line != Expanding || kills != breach.Target)
                    {
                        float speed = (float)(TimerSpeed(clock) * max * atlas.TimeSpeedFactor);
                        breach.Shown = timer;
                        breach.Target = kills;
                        breach.Ease = (float)Math.Max(BreachRulesets.Rate, (kills - timer) / (full ? StabiliseSpeed * max : speed));
                        breach.EaseAt = now;
                        if (full) breach.StabiliseAt = now + breach.Ease;
                        await SendLine(members, row, breach, Expanding, atlas, now,
                            $"{(full ? "stabilising" : "line")} timer={timer:0.0} kills={kills:0.0} over {breach.Ease:0.00} s");
                        changed |= full;
                        if (full) break;
                    }
                    // The server's timer (the integral of the slowing speed) decides, not the client's straight ease: the
                    // timed-out collapse's frame is ESTIMATED either way (the client gets there up to ~2 s sooner).
                    if (now - breach.TouchedAt!.Value < ClipActivate || timer < kills) break;
                    // The timer caught the kill bar: Clawed Open holds it once; else the Breach collapses in that frame.
                    if (breach.HoldAt is { } holdStart)
                    {
                        if (now - holdStart < atlas.AdditionalSecondsBeforeCollapse) break;
                    }
                    else if (!breach.HoldUsed && atlas.AdditionalSecondsBeforeCollapse > 0)
                    {
                        breach.HoldAt = now;
                        breach.HoldUsed = true;
                        await SendLine(members, row, breach, Expanding, atlas, now, $"held {atlas.AdditionalSecondsBeforeCollapse} s");
                        changed = true;
                        break;
                    }
                    await AwardCompletion(runner, members, breach, atlas, stabilised: false);
                    // A failed Breach shrinks from its ground (at most CloseRadius) at CloseSpeed (3.30 capture).
                    await Close(runner, members, row, breach, atlas, now, ShownAt(breach, now), "collapsing");
                    changed = true;
                    break;
                }

                case Enraged:
                    if (await SyncMissedDeaths(runner, encounter, breach, atlas)) changed = true;
                    // Vruun rises in the frame the last of the stabilise rares dies (3.30 captures, 5 Breaches).
                    if (breach.BossDue && Alive(runner, breach.FinalMonsters) == 0)
                    {
                        // A runner gone since the tick began (the sends above await) leaves the raise to the next one.
                        if (!Current(runner)) break;
                        // Cleared first and never retried: a raise that threw may already have put him up, and a
                        // second Vruun is worse than a Breach won without him.
                        breach.BossDue = false;
                        await SpawnBoss(runner, encounter, breach, atlas);
                        changed = true;
                    }
                    if (now - breach.Since < EnragedSeconds || breach.BossDue) break;
                    // A stabilised Breach is won in the frame its boss dies, or without one when its rares are all dead;
                    // then it pays out and closes.
                    if (breach.Stabilised)
                    {
                        if (Alive(runner, WinWatch(breach)) > 0) break;
                        await AwardCompletion(runner, members, breach, atlas, stabilised: true);
                    }
                    await Close(runner, members, row, breach, atlas, now, CloseRadius, "closing");
                    changed = true;
                    break;

                default:
                    // The close (3.30 capture): the ring shrinks, then the closed line; the monsters still standing go
                    // with it and the held loot starts falling around the player a frame later. The hand stays.
                    // Close keeps the shrink in Shown (from) and Ease (seconds).
                    if (breach.Line != Closing)
                    {
                        if (now - breach.Since < breach.Ease) break;
                        // The fall is committed before the sends, so a send that throws cannot lose the held loot.
                        StartFall(runner, encounter, breach, now);
                        changed = true;
                        // A close saved by main mid-shrink (state 3) ends in state 4 like ours.
                        if (breach.State != Closing) await SetState(runner, breach, Closing, breach.Since);
                        await SendLine(members, row, breach, Closing, atlas, now, "closed");
                    }
                    // A tick that threw before starting its fall can still have loot to deliver.
                    else if (breach.Falling is null) StartFall(runner, encounter, breach, now);
                    // The wave and stabilisers go with the closed line; a removal that threw is tried again next tick.
                    if (breach.Monsters.Count > 0) await RemoveWave(runner, encounter, breach);
                    await RemoveStabilisers(runner, breach);
                    if (await DropFallingLoot(runner, encounter, breach, now)) changed = true;
                    break;
            }
        }
        if (encounter.EnvironmentOn && !encounter.Breaches.Any(b => !b.Gone && b.Open))
        {
            await AreaEnvironments.Clear(runner, "breach", log: "0x00df Breach environment override cleared");
            encounter.EnvironmentOn = false;
            changed = true;
        }
        return changed;
    }

    async Task RevealBreachObjects(Player runner, Breach breach)
    {
        foreach (var stab in breach.Stabilisers)
        {
            if (stab.Created) continue;
            if (await CreateWorldObject(runner, stab.Id, StabiliserType, stab.X, stab.Y,
                log: $"0x02bb Breach {breach.Index} Stabiliser 0x{stab.Id:x} at ({stab.X}, {stab.Y})",
                states: [("interaction_state", 0), ("bomb_defence", 0)]))
                stab.Created = true;
        }
        foreach (var chest in breach.Chests)
        {
            if (chest.Created) continue;
            if (await CreateWorldObject(runner, chest.Id, ChestBaseType, chest.X, chest.Y, chest.Rotation,
                model: chest.Model, opened: chest.Opened,
                log: $"0x02bb Breach {breach.Index} Clasped Hand 0x{chest.Id:x} at ({chest.X}, {chest.Y})",
                states: [("open", chest.Opened ? 1 : 0)]))
                chest.Created = true;
        }
    }

    async Task CheckStabiliserProximity(Player runner, List<Player> members, Breach breach, BreachAtlas atlas)
    {
        double now = AreaTime(runner);
        foreach (var stab in breach.Stabilisers)
        {
            if (!stab.Created || stab.Activated) continue;
            bool near = members.Any(m => m.PlayerLife > 0 && !InGracePeriod(m)
                && double.Hypot(stab.X - m.Walk.Position(now).X, stab.Y - m.Walk.Position(now).Y) <= 10);
            if (!near) continue;
            stab.Activated = true;
            breach.KillRadius += atlas.EffectiveMaxRadius * StabiliserShare;
            await SetObjectStates(runner, stab.Id, StabiliserType, ("interaction_state", 1), ("bomb_defence", 2));
            foreach (var m in members)
                await GiveHiveblood(m, atlas.ScaleHiveblood(m, 25));
        }
    }

    async Task<bool> SyncMissedDeaths(Player runner, Encounter encounter, Breach breach, BreachAtlas atlas)
    {
        bool changed = false;
        foreach (uint id in breach.Uncredited)
        {
            if (breach.CreditedDeaths.Contains(id)) continue;
            if (runner.Area.Monsters.TryGetValue(id, out var m))
            {
                if (!m.Dead && m.Life > 0) continue;
                breach.CreditedDeaths.Add(id);
                changed = true;
                await CreditKill(runner, encounter, breach, id, m.Rarity,
                    m.Variety?.ExperienceMultiplier ?? 100, m.Walk.Position(AreaTime(runner)), atlas);
            }
        }
        if (breach.Uncredited.Count > breach.Monsters.Count - breach.CreditedDeaths.Count)
            breach.Uncredited.RemoveAll(breach.CreditedDeaths.Contains);
        return changed;
    }

    /// <summary>Whether a stabilising Breach brings its boss (Vruun, Marshal of Xesht): Dreamer / Marshal scarabs or
    /// HasBoss always, else 15%; never twice, never with NoBosses.</summary>
    static bool RollsBoss(Player runner, Breach breach, BreachAtlas atlas)
    {
        if (breach.BossSpawned || atlas.NoBosses) return false;
        if (atlas.UnstableBreachSpawnsBoss || atlas.HasBoss) return true;
        return new Random(unchecked((int)(runner.Seed ^ (uint)(breach.Index * 4999) ^ 0x424f5353u))).Next(100) < 15;
    }

    async Task SpawnEnrageReinforcements(Player runner, Encounter encounter, Breach breach, BreachAtlas atlas)
    {
        byte level = AreaLevel(runner);
        var rng = new Random(unchecked((int)(runner.Seed ^ (uint)(breach.Index * 4999) ^ 0x454e5247u)));
        var extra = atlas.BuildMonsterMods(level, isBoss: false, breachesOpened: breach.OpenedOrder, enraged: true);

        // Spawn enraged rare monsters (4 base + map_unstable_breach_enrage_x_additional_rare_monsters
        // + AdditionalRareMonsters), additive and bounded to [4, 32].
        // Retail 3.30 (no Clawed Open 45606): 7/7 lvl-83 map Breaches (S6 p2/p3, S7 p5) spawned 4;
        // lvl-65 S2 p2 spawned 3. Base floor is fixed at 4 across all area levels for now;
        // scaling below lvl 83 is deferred pending more samples.
        int rares = (int)Math.Clamp(
            4L + Math.Max(0, atlas.EnrageAdditionalRareMonsters) + Math.Max(0, atlas.AdditionalRareMonsters), 4, 32);
        var pools = BreachTables.Packs
            .Select(p => p.Entries
                .Select(e => Monsters.Find(e.Variety.ToString()))
                .Where(v => v is { Supported: true })
                .Cast<MonsterCatalog.Variety>()
                .ToArray())
            .Where(entries => entries.Length > 0)
            .ToArray();
        if (pools.Length == 0) return;

        var layout = runner.Layout;
        if (!encounter.Reach.TryGetValue(breach.Index, out var reach) && layout.Walkable is { } walkable)
            encounter.Reach[breach.Index] = reach = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, (breach.X, breach.Y));
        var used = new HashSet<(int X, int Y)>();

        for (int i = 0; i < rares; i++)
        {
            if (unloaded || !Current(runner)) break;
            var entries = pools[rng.Next(pools.Length)];
            var variety = entries[rng.Next(entries.Length)];
            double angle = i * Math.Tau / rares + rng.NextDouble() * 0.4;
            var at = EnrageRareSpot(layout, reach, breach, angle, used);
            used.Add(at);
            uint id = await SpawnMonster(runner, Marked(variety), level, MonsterRarity.Rare, at.X, at.Y,
                alone: false, extraMods: extra, bulk: true);
            if (id == 0) continue;
            breach.Monsters.Add(id);
            breach.Uncredited.Add(id);
            breach.FinalMonsters.Add(id);
            encounter.AllMonsterIds.TryAdd(id, 0);
            encounter.OwnedMonsters[id] = breach;
            if (runner.Area.Monsters.TryGetValue(id, out var monster)
                || runner.Area.DormantRoster.TryGetValue(id, out monster))
                monster.SummonerId = breach.Initiator;
        }
    }

    static (int X, int Y) EnrageRareSpot(AreaLayout layout, bool[]? reach, Breach breach, double angle,
        HashSet<(int X, int Y)> used)
    {
        if (layout.Walkable is not { } walkable)
            return layout.Near(((int)Math.Round(breach.X + Math.Cos(angle) * 20),
                (int)Math.Round(breach.Y + Math.Sin(angle) * 20)));

        bool Reachable(int x, int y) =>
            x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
            && (reach is null || reach[y * layout.GridW + x])
            && layout.WalkableFor(x, y, 1)
            && !layout.InFeatureArea(x, y);

        (int X, int Y) Cell(double a, double r) =>
            ((int)Math.Round(breach.X + Math.Cos(a) * r), (int)Math.Round(breach.Y + Math.Sin(a) * r));

        for (int radius = 20; radius >= 4; radius -= 2)
        {
            var c = Cell(angle, radius);
            if (Reachable(c.X, c.Y) && !used.Contains(c)) return c;
        }
        for (int step = 1; step < 12; step++)
        {
            double alt = angle + step * (Math.PI / 6);
            for (int radius = 16; radius >= 4; radius -= 4)
            {
                var c = Cell(alt, radius);
                if (Reachable(c.X, c.Y) && !used.Contains(c)) return c;
            }
        }
        for (int r = 1; r <= 12; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
                    var c = (X: breach.X + dx, Y: breach.Y + dy);
                    if (Reachable(c.X, c.Y) && !used.Contains(c)) return c;
                }
        return walkable(breach.X, breach.Y) ? (breach.X, breach.Y) : layout.Near((breach.X, breach.Y));
    }

    /// <summary>Wild Breach Boss: Vruun, Marshal of Xesht (rolled by <see cref="RollsBoss"/>), on the hand once the
    /// stabilise rares are dead.</summary>
    static async Task SpawnBoss(Player runner, Encounter encounter, Breach breach, BreachAtlas atlas)
    {
        byte level = AreaLevel(runner);
        var rng = new Random(unchecked((int)(runner.Seed ^ (uint)(breach.Index * 4999) ^ 0x56525555u)));
        var bossAt = runner.Layout.Near((breach.X, breach.Y));
        if (await BreachBosses.SpawnWildBoss(runner, bossAt, level, atlas, rng, bells: true) is var boss and not 0)
        {
            breach.Bosses.Add(boss);
            encounter.OwnedMonsters[boss] = breach;
        }
        if (atlas.EffectiveBossDuplicateChancePct > 0 && rng.Next(100) < atlas.EffectiveBossDuplicateChancePct)
        {
            var dupAt = runner.Layout.Near((breach.X - 8, breach.Y - 8));
            if (await BreachBosses.SpawnWildBoss(runner, dupAt, level, atlas, rng) is var dup and not 0)
            {
                breach.Bosses.Add(dup);
                encounter.OwnedMonsters[dup] = breach;
            }
        }
    }

    async Task AwardCompletion(Player runner, List<Player> members, Breach breach, BreachAtlas atlas, bool stabilised)
    {
        if (breach.CompletionAwarded) return;
        breach.CompletionAwarded = true;
        byte level = AreaLevel(runner);
        var rng = AreaRng(runner);
        int baseBlood = stabilised ? 75 + Math.Min(100, breach.Kills * 2) : 20 + Math.Min(50, breach.Kills);
        foreach (var member in members)
        {
            // One member's failed payout (a peer disconnecting) does not cost the others theirs.
            try
            {
                if (runner.Layout.Id != CoastAreaId)
                    await BreachHub.UnlockMonasteryForAsync(member);
                await GiveHiveblood(member, atlas.ScaleHiveblood(member, baseBlood, enragedBonus: stabilised));
                if (stabilised)
                {
                    // Guaranteed Wombgift on stabilised Unstable Breach, plus chance for a second with Atlas bonuses.
                    double bonusChance = Math.Min(StabilisedBonusMax.Value, StabilisedBonusBase.Value * atlas.WombgiftChanceFactor(enragedBonus: true));
                    int drops = bonusChance >= 1.0 ? 1 + (rng.NextDouble() < bonusChance - 1.0 ? 1 : 0) : (rng.NextDouble() < bonusChance ? 1 : 0);
                    for (int d = 0; d < drops; d++)
                    {
                        string? giftId = atlas.RollWombgiftBaseId(member, level, rng);
                        if (giftId is not null && MakeWombgift(member, giftId, level, rng) is { } gift)
                            await DropGroundItem(member, member.Walk.Position(AreaTime(member)), gift, "Stabilised Breach Wombgift");
                    }
                    if (BreachHub.TryRollBodyPart(member, level, rng, BreachHub.BodyPartSource.Unstable) is { } bodyPart)
                    {
                        await DropGroundItem(member, member.Walk.Position(AreaTime(member)), bodyPart, "Breach quest body part");
                        await BreachHub.NotifyBodyPartDroppedAsync(member, bodyPart);
                    }
                    await BreachGenesisTree.DropMirageFoulborn(member, atlas, member.Walk.Position(AreaTime(member)), level, rng,
                        "Mirage Breach Foulborn unique");
                }
            }
            catch (Exception e) { Console.WriteLine($"[breach] Breach {breach.Index}: {member.Character} payout failed: {e.Message}"); }
        }
        Console.WriteLine($"[breach] Breach {breach.Index} {(stabilised ? "stabilised" : "collapsed")} (kills={breach.Kills}, kill bar {breach.KillRadius:0.0}) indirect={breach.IndirectKills}");
    }

    /// <summary>Whose deaths win a stabilised Breach: Vruun (and a duplicate) when he rose, else the final group.</summary>
    internal static List<uint> WinWatch(Breach breach) => breach.Bosses.Count > 0 ? breach.Bosses : breach.FinalMonsters;

    /// <summary>How many of <paramref name="ids"/> (a stabilised Breach's rares or bosses) are still alive (in the area
    /// or dormant).</summary>
    internal static int Alive(Player runner, List<uint> ids) =>
        ids.Count(id =>
            (runner.Area.Monsters.TryGetValue(id, out var m) || runner.Area.DormantRoster.TryGetValue(id, out m)) && !m.Dead && m.Life > 0);

    static bool Touches(Player player, Breach breach)
    {
        if (player.PlayerLife == 0 || InGracePeriod(player)) return false;
        var (x, y) = player.Walk.Position(AreaTime(player));
        return double.Hypot(breach.X - x, breach.Y - y) <= TouchRadius;
    }

    /// <summary>The draw-in of a stabilised Breach that releases its boss, on each living player inside its ring: the
    /// Initiator's client function
    /// <c>PlayerDrawInEPK</c> (BrequelInitiator.ot -&gt; BreachHandPortal.ao: the 3 s effect pack
    /// <c>player_boss_drawin.epk</c> on arg1, the player). Its moment, the stabilisation, is ESTIMATED: the client data
    /// names no trigger, and it is the moment the hand releases its boss group.</summary>
    static async Task DrawIn(Player runner, List<Player> members, Breach breach, BreachAtlas atlas)
    {
        foreach (var member in members)
        {
            if (member.PlayerLife == 0 || member.Area != runner.Area) continue;
            var (x, y) = member.Walk.Position(AreaTime(member));
            if (double.Hypot(breach.X - x, breach.Y - y) > atlas.EffectiveMaxRadius) continue;
            await CallObjectFunction(runner, breach.Initiator, InitiatorType, "PlayerDrawInEPK", FunctionArg.Objects(member.Id));
        }
    }

    static async Task SetState(Player runner, Breach breach, int state, double now)
    {
        breach.State = state;
        breach.Since = now;
        var (_, states, index) = Initiator!.Value;
        try
        {
            await SendWorldRecord(runner, breach.Initiator, InstanceEntities.StateMachineUpdate(breach.Initiator, index, states.Set("encounter_state", state)),
                $"0x02bc Breach {breach.Index} Initiator 0x{breach.Initiator:x} encounter_state {state}");
        }
        catch (Exception e) { Console.WriteLine($"[breach] Breach {breach.Index}: the hand's state {state} failed to send: {e.Message}"); }
    }

    /// <summary>The timer's age: the seconds since the touch less Clawed Open's holds, run at the atlas's time speed.</summary>
    static double Clock(Breach breach, BreachAtlas atlas, double now) => breach.TouchedAt is not { } touched ? 0
        : Math.Max(0, now - touched - breach.Held - (breach.HoldAt is { } h ? now - h : 0)) * atlas.TimeSpeedFactor;

    /// <summary>Starts the close (3.30 captures, won and failed): the hand's encounter_state goes to 4 and the ring gets
    /// the state-3 line shrinking from <paramref name="from"/> at <see cref="CloseSpeed"/> (the won close: 100 over 5 s).</summary>
    static async Task Close(Player runner, List<Player> members, byte row, Breach breach, BreachAtlas atlas, double now, float from, string what)
    {
        breach.HoldAt = null;
        (breach.Shown, breach.Ease) = CloseFrom(from);
        await SetState(runner, breach, Closing, now);
        await SendLine(members, row, breach, ClosingEnraged, atlas, now, what);
    }

    /// <summary>Where the client's ground (the timer, eased from Shown to Target) stands at <paramref name="now"/> (reader
    /// 0x141686ef0 and tick 0x141686a00: Shown + (Target - Shown) * clamp(elapsed / ease)).</summary>
    static float ShownAt(Breach breach, double now) =>
        breach.Ease <= 0 ? breach.Shown
            : breach.Shown + (breach.Target - breach.Shown) * (float)Math.Clamp((now - breach.EaseAt) / breach.Ease, 0.0, 1.0);

    static Task SendLine(List<Player> members, byte row, Breach breach, int state, BreachAtlas atlas, double now, string what)
    {
        breach.Line = state;
        return Broadcast(members, LineFor(row, breach, state, atlas, now), $"0x02c9 Breach {breach.Index} ruleset {what} at ({breach.X}, {breach.Y})");
    }

    static byte[] LineFor(byte row, Breach breach, int state, BreachAtlas atlas, double now)
    {
        float max = atlas.EffectiveMaxRadius;
        byte[] body;
        if (state == Expanding && breach.TouchedAt is not null)
        {
            // Retail (3.30 capture): start = the timer's radius (the ground drawn), target = the kill bar, duration = how
            // long the timer takes to get there; Clawed Open shows the hold overlay only while it holds.
            float left = (float)Math.Max(0.05, breach.Ease - (now - breach.EaseAt));
            int hold = breach.HoldAt is not null ? atlas.AdditionalSecondsBeforeCollapse : 0;
            float remaining = breach.HoldAt is { } h ? (float)Math.Max(0, hold - (now - h)) : -BreachRulesets.Rate;
            body = BreachRulesets.Body(breach.Index, breach.X, breach.Y, state, ShownAt(breach, now), breach.Target,
                left + BreachRulesets.Rate, max, remaining, hold);
        }
        else if (state == Enraged)
            // Stabilised: the stabilising line again, run to its end (retail sends it with elapsed = duration).
            body = BreachRulesets.Body(breach.Index, breach.X, breach.Y, state, breach.Shown, breach.Target, breach.Ease, max);
        else if (state is ClosingEnraged && OwnClose(breach))
        {
            // The shrink Close set, from Shown to 0 over Ease; a player entering mid-shrink gets the rest of it, so the
            // ring meets the closed line.
            float done = breach.Ease > 0 ? (float)Math.Clamp((now - breach.Since) / breach.Ease, 0.0, 1.0) : 1f;
            body = BreachRulesets.Body(breach.Index, breach.X, breach.Y, state, breach.Shown * (1 - done), 0,
                Math.Max(BreachRulesets.Rate, breach.Ease * (1 - done)), max, -BreachRulesets.Rate, 0);
        }
        else if (state is Closing && OwnClose(breach))
            // The closed line carries elapsed = Ease (a Breach finished under main, with its ramp's values, gets the fixed one).
            body = BreachRulesets.Body(breach.Index, breach.X, breach.Y, state, breach.Shown, 0, breach.Ease, max, -BreachRulesets.Rate, 0);
        else
            body = BreachRulesets.Body(breach.Index, breach.X, breach.Y, state);
        return InstanceRulesets.Data(row, body);
    }

    /// <summary>
    /// The wave members due by now: the measured per-second curve (<see cref="WaveRates"/>) integrated to the age, at
    /// most <see cref="MaxWavePerTick"/> a tick. Each draw is a whole pack of the Breach packs (their members, counts and
    /// bosses as the area's packs place them), at the area's monster level with the Breach life scaling, around a cell
    /// on the outward-moving <see cref="WaveBand"/> around the Breach that its cell walks to. The members are created
    /// transitioned: every Breach variety inherits BrequelMonster.ot, whose create_untransitioned removes collision and rendering.
    /// </summary>
    async Task SpawnWave(Player runner, List<Player> members, Encounter encounter, Breach breach, BreachAtlas atlas, double now)
    {
        if (breach.TouchedAt is null || breach.State != Expanding || BreachTables.Packs.Count == 0) return;
        double age = Clock(breach, atlas, now);
        if (age < 0) return;
        double waveAge = Math.Min(age, WaveSeconds);
        double mapPackSize = Math.Max(0, MapModsOf(runner)?.PackSizeFactor ?? 1.0);
        double cascade = atlas.ResonantCascadeFactor(breach.OpenedOrder);
        double atlasPackSize = Math.Max(0, 1 + atlas.MonsterQuantityPct / 100.0);
        // Apply map pack size once to both the wave quota and pack footprint so larger packs spawn extra monsters
        // instead of consuming an unscaled quota faster with fewer packs.
        double packFactor = mapPackSize * cascade * atlasPackSize;
        int due = (int)Math.Min(int.MaxValue, Math.Floor(ExpectedWaveMembers(waveAge) * packFactor));
        if (breach.Spawned >= due) return;
        var layout = runner.Layout;
        if (!encounter.Reach.TryGetValue(breach.Index, out var reach) && layout.Walkable is { } walkable)
            encounter.Reach[breach.Index] = reach = AreaPopulation.Reachable(layout.GridW, layout.GridH, walkable, (breach.X, breach.Y));
        double activeRing = atlas.EffectiveMaxRadius;
        double wakeSpan = global::Game.WakeZoneTileRadius * global::Game.TileSize;
        double maxWakeDistance = 0;
        var players = members.Where(m => m.PlayerLife > 0 && m.Area == runner.Area)
            .Select(m => m.Walk.Position(now))
            .Where(p =>
            {
                double dist = double.Hypot(p.X - breach.X, p.Y - breach.Y);
                if (!global::Game.InWakeZone((breach.X, breach.Y), p) && dist > activeRing) return false;
                maxWakeDistance = Math.Max(maxWakeDistance, dist + wakeSpan);
                return true;
            }).ToArray();
        if (players.Length == 0) return;
        // Keep the wave band inside both the active Breach ring and participating players' wake range so packs do not
        // miss Open() out at WaveReach (320 cells) while the player stands near the hand.
        double waveReach = Math.Clamp(Math.Min(WaveReach * Math.Min(1.0, activeRing / BreachRulesets.FullRadius),
            Math.Min(activeRing, maxWakeDistance)), 0, activeRing);
        bool Open(int x, int y)
        {
            if (x < 0 || y < 0 || x >= layout.GridW || y >= layout.GridH
                || (reach is not null && !reach[y * layout.GridW + x])) return false;
            foreach (var player in players)
                if (global::Game.InWakeZone((x, y), player)) return layout.WalkableFor(x, y, 1);
            return false;
        }
        byte level = AreaLevel(runner);
        var extra = atlas.BuildMonsterMods(level, isBoss: false, breachesOpened: breach.OpenedOrder, enraged: breach.State == Enraged);
        // Cap monsters spawned per tick so ultra-juiced maps drain their backlog smoothly without stuttering.
        int budget = MaxWavePerTick;
        int failedPlacements = 0;
        const int maxFailedPlacements = 8;
        var (inner, outer) = WaveBand(waveAge, waveReach);
        using (HoldMonstersRemaining(runner))
        {
            while (!unloaded && Current(runner) && breach.Spawned < due
                && budget > 0 && failedPlacements < maxFailedPlacements)
            {
                var rng = new Random(unchecked((int)(runner.Seed * 0x9e3779b1u ^ (uint)(breach.Index * 7919) ^ (uint)(breach.Packs * 104729))));
                breach.Packs++;
                var pack = BreachTables.Packs[rng.Next(BreachTables.Packs.Count)];
                var rarity = atlas.RollPackRarity(rng);
                (int X, int Y) centre = (breach.X, breach.Y);
                (int X, int Y) Cell(double angle, double radius) =>
                    ((int)Math.Round(breach.X + radius * Math.Cos(angle)), (int)Math.Round(breach.Y + radius * Math.Sin(angle)));
                // 16 random cells of the band first; where they all miss (little or no open ground there: a small or
                // narrow map, a map edge), the furthest open cell of 16 random rays walked inward from the band's outer
                // edge, so the band's own ground still comes first and the hand's ground fills last.
                bool placed = false;
                for (int attempt = 0; attempt < 16 && !placed; attempt++)
                {
                    var at = Cell(rng.NextDouble() * Math.Tau, inner + rng.NextDouble() * (outer - inner));
                    if (Open(at.X, at.Y)) { centre = at; placed = true; }
                }
                double best = 0;
                for (int attempt = 0; attempt < 16 && !placed; attempt++)
                {
                    double angle = rng.NextDouble() * Math.Tau;
                    for (double radius = outer; radius > best; radius -= 4)
                        if (Cell(angle, radius) is var at && Open(at.X, at.Y)) { centre = at; best = radius; break; }
                }
                if (!placed && best == 0 && !Open(centre.X, centre.Y)) break;
                var spawns = AreaPopulation.AtPacks([(pack, centre.X, centre.Y, rarity)], Open,
                    v => Monsters.Find(v.ToString()) is { Supported: true }, rng.Next(), packFactor);
                if (spawns.Count == 0)
                {
                    failedPlacements++;
                    continue;
                }
                // Debit only spawned monsters so failed placements do not starve the wave quota.
                int spawnedThisPack = 0;
                foreach (var spawn in spawns)
                {
                    if (unloaded || !Current(runner)) break;
                    if (Monsters.Find(spawn.Variety.ToString()) is not { Supported: true } variety) continue;
                    uint id = await SpawnMonster(runner, Risen(variety), level, spawn.Rarity, spawn.X, spawn.Y,
                        alone: false, extraMods: extra, bulk: true);
                    if (id == 0) continue;
                    spawnedThisPack++;
                    breach.Spawned++;
                    breach.Monsters.Add(id);
                    breach.Uncredited.Add(id);
                    encounter.AllMonsterIds.TryAdd(id, 0);
                    encounter.OwnedMonsters[id] = breach;
                    if (runner.Area.Monsters.TryGetValue(id, out var monster)) monster.SummonerId = breach.Initiator;
                }
                if (spawnedThisPack == 0) failedPlacements++;
                else budget -= spawnedThisPack;
            }
        }
        if (!unloaded && Current(runner)) await SendRemainingMonsters(runner);
    }

    internal static MonsterCatalog.Variety Risen(MonsterCatalog.Variety variety) =>
        Transitioned.GetValue(variety, v => v with { TransitionStates = MonsterEmerge.RisenState(v) });

    static readonly ConditionalWeakTable<MonsterCatalog.Variety, MonsterCatalog.Variety> MarkedVarieties = new();

    /// <summary>A stabilised Breach's rare (and a Fortress hunter): risen, with its minimap icon from birth
    /// (BrequelMonster.ot: on_or_create_state_minimap_icon_1 = ShowMinimapIcon). Retail creates only those 4 rares with
    /// minimap_icon 1; wave members, elites included, get 0 (a 3.30 capture). Baked into the create, so no separate
    /// update can miss it.</summary>
    internal static MonsterCatalog.Variety Marked(MonsterCatalog.Variety variety) =>
        MarkedVarieties.GetValue(variety, v => Risen(v) with
        {
            StateMachine = v.StateMachine is { } sm && sm.IndexOf("minimap_icon") >= 0 ? sm.Set("minimap_icon", 1) : v.StateMachine,
        });

    static void StartFall(Player runner, Encounter encounter, Breach breach, double now)
    {
        lock (breach.HeldLoot)
        {
            breach.Falling ??= [];
            breach.FallFrom = runner.Walk.Position(now);
            breach.FallAt = now + BreachRulesets.Rate;
            breach.Fallen = 0;
            PublishLoot(encounter, breach);
        }
    }

    static async Task RemoveStabilisers(Player runner, Breach breach)
    {
        foreach (var stab in breach.Stabilisers)
        {
            if (!stab.Created) continue;
            await SendWorldRemoval(runner, stab.Id, null);
            stab.Created = false;
        }
    }

    static async Task RemoveWave(Player runner, Encounter encounter, Breach breach)
    {
        var area = runner.Area;
        using (HoldMonstersRemaining(runner))
        {
            foreach (uint id in breach.Monsters)
            {
                encounter.AllMonsterIds.TryRemove(id, out _);
                bool dormant = false;
                if (!area.Monsters.TryGetValue(id, out var monster))
                {
                    if (!area.DormantRoster.TryGetValue(id, out monster)) continue;
                    dormant = true;
                }
                if (monster.Dead || monster.Life == 0) continue;
                monster.Life = 0;
                monster.Dead = true;
                monster.Aggro = false;
                monster.ActionGeneration++;
                if (dormant) area.DormantRoster.Remove(id);
                else area.Monsters.Remove(id);
                runner.Instance.World.MonsterOrigins.TryRemove(id, out _);
                try { await SendWorldRemoval(runner, id, $"0x02bd Breach {breach.Index} wave monster 0x{id:x} removed"); }
                catch (Exception e) { Console.WriteLine($"[breach] Breach {breach.Index}: wave monster 0x{id:x} removal failed to send: {e.Message}"); }
            }
        }
        breach.Monsters.Clear();
        breach.Uncredited.Clear();
        await SendRemainingMonsters(runner);
    }
}
