using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// One player's Forbidden Sanctum run: a floor, its <see cref="SanctumTables.RoomsPerFloor"/> rooms in order, the
/// Resolve the run carries, and the afflictions and boons its rooms grant. It covers only the tables (the 129 effects,
/// the 78 room tiles, the 19 room types, the 4 floors) and the Resolve model.
/// <para>
/// WHAT IS A ROOM HERE. The four floor areas cannot be generated: SanctumCellar, SanctumVaults, SanctumNave and
/// SanctumCrypt are among the 202 areas that need data from the server, and the client rebuilds the floor graph from
/// the rooms the server sends. So a run here does not move the player between areas: the floor's 8 rooms are the
/// server's own record, and each room's monsters are placed where the player stands, in whatever area that is. The
/// room transition, the entry device and its six portals, and the Resolve the server sends to the client are NOT
/// built -- the client tables carry no record of them.
/// </para>
/// <para>
/// The tables are read from the client database, so the rooms, floors and bosses are this build's rows and no game
/// data is added. The run itself (a floor, its rooms, entering them) exists; the granted effects reach the character
/// through <c>GameEvents.PlayerStatSources</c> as the effects' own Stats rows; the rooms place the Sanctum's own
/// monsters through <see cref="Monsters.SpawnMonster"/>; and Avoidance is rolled, not multiplied
/// (<see cref="SanctumResolve"/>).
/// </para>
/// </summary>
public sealed class SanctumEncounter
{
    /// <summary>How far from the player a room's monsters stand (cells). Where a Sanctum room puts its
    /// monsters is in its .arm tile, which this server does not generate, so the ring is estimated from the
    /// Mercenary / Rogue Exile placement rule; the hub entry must place one even in a cramped room, so the
    /// player's own cell will do when nothing else fits.</summary>
    public const int PlaceDistMin = 6, PlaceDistMax = 16;
    const int SiteTries = 24;

    public sealed class State
    {
        public bool Running;
        public int FloorRow = -1;
        public string FloorId = "";
        public IReadOnlyList<SanctumTables.Room> Rooms = [];
        /// <summary>Which room of <see cref="Rooms"/> the run is in; -1 before the first and after the last.</summary>
        public int At = -1;
        public int Resolve;
        public int MaxResolve;
        public List<SanctumTables.Effect> Granted = [];
        /// <summary>The deferred reward row the floor's end granted, if any.</summary>
        public SanctumTables.DeferredReward? FloorReward;
        /// <summary>The world items the floor's end granted.</summary>
        public List<Item> FloorRewardItems = [];
        /// <summary>The monsters the room the run is in placed.</summary>
        public List<uint> Monsters = [];
        public byte Level;
        public string Why = "";
    }

    readonly ConditionalWeakTable<IPlayer, State> _states = new();

    public State For(IPlayer player) => _states.GetOrCreateValue(player);

    public bool Has(IPlayer player) => _states.TryGetValue(player, out var state) && state.Running;

    public SanctumTables.Room? Room(State state) =>
        state.At >= 0 && state.At < state.Rooms.Count ? state.Rooms[state.At] : null;

    static void Reset(State state)
    {
        state.Running = false;
        state.FloorRow = -1;
        state.FloorId = "";
        state.Rooms = [];
        state.At = -1;
        state.Resolve = 0;
        state.MaxResolve = 0;
        state.Granted = [];
        state.FloorReward = null;
        state.FloorRewardItems = [];
        state.Monsters = [];
        state.Level = 0;
        state.Why = "";
    }

    /// <summary>
    /// A run's start, from the SanctumHub entry (<see cref="SanctumModule.EnterFromHub"/>): a run on one floor,
    /// its first room entered at once. The floor is the argument (a SanctumFloors Id, its index, or the WorldAreas
    /// id of its own area), else the floor of the area the player stands in, else the first (Cellar). The shared
    /// league roll is not checked here (the Mercenary / Expedition Start shape): the entry is an explicit request.
    /// </summary>
    public async Task Start(IPlayer player, Action<string>? note, string? floor = null)
    {
        var state = For(player);
        await Clear(player, state);
        // A previous run's granted effects belong to that run: publish them off before Reset wipes the list, in the
        // same order every other ending uses (OnAreaGenerated, End, Next, Hit).
        if (state.Running)
        {
            state.Running = false;
            state.At = -1;
            await DropGranted(player, state, "a new Sanctum run starts");
        }
        Reset(state);
        var want = floor is { Length: > 0 }
            ? SanctumTables.FindFloor(floor)
            : SanctumTables.FindFloor(player.AreaId) ?? SanctumTables.Floors.FirstOrDefault();
        if (want is null)
        {
            state.Why = floor is { Length: > 0 }
                ? $"no SanctumFloors row matches \"{floor}\""
                : "the client tables carry no SanctumFloors row";
            note?.Invoke($"Sanctum not started: {state.Why}.");
            return;
        }
        var layout = PlayerOf(player).Layout;
        if (layout.Walkable is null && layout.Clearance is null)
        {
            state.Why = $"{layout.Id} has no walkability.";
            note?.Invoke($"Sanctum not started: {state.Why}");
            return;
        }
        var rng = new Random(HashCode.Combine(player.Seed, "floor", want.Row));
        var rooms = SanctumTables.FloorPlan(want.Row, rng);
        if (rooms.Count == 0)
        {
            state.Why = $"the client tables carry no SanctumRooms tile of floor {want.Id}";
            note?.Invoke($"Sanctum not started: {state.Why}.");
            return;
        }
        state.Running = true;
        state.FloorRow = want.Row;
        state.FloorId = want.Id;
        state.Rooms = rooms;
        state.MaxResolve = SanctumTables.MaxResolve;
        state.Resolve = SanctumTables.MaxResolve;
        // The Sanctum's monster level is unknown: its own four areas read WorldAreas AreaLevel 1, and no table
        // turns a Sanctum run into a level, so the monsters are the player's level (Delirium's and Legion's rule).
        state.Level = (byte)Math.Clamp(player.Level, 1, 100);
        note?.Invoke($"Sanctum: {want.Id} ({(want.AreaId.Length > 0 ? want.AreaId : "no area row")}), "
            + $"{rooms.Count} rooms, Resolve {state.Resolve} / {state.MaxResolve}. {want.Description}.");
        await Enter(player, state, 0, note);
    }

    /// <summary>The next room of the run: the one the player is in is left behind (its living monsters are removed),
    /// and the new one is entered. The last room ends the run.</summary>
    public async Task Next(IPlayer player, Action<string>? note)
    {
        var state = For(player);
        if (!state.Running)
        {
            note?.Invoke("Sanctum: no run here (the SanctumHub entry starts one).");
            return;
        }
        if (state.At + 1 >= state.Rooms.Count)
        {
            await Clear(player, state);
            state.Running = false;
            state.At = -1;
            await DropGranted(player, state, "the Sanctum floor is done");
            await GrantDeferredReward(player, state, note);
            note?.Invoke($"Sanctum: the {state.Rooms.Count} rooms of {state.FloorId} are done, Resolve "
                + $"{state.Resolve} / {state.MaxResolve}, {state.Granted.Count} effect(s) carried.");
            return;
        }
        await Enter(player, state, state.At + 1, note);
    }

    /// <summary>
    /// Entering a room: what the room's own type says it holds.
    /// <list type="bullet">
    /// <item>a fought type (SanctumRoomTypes with a QuestFlagEnter) places the Sanctum's own monsters: a Boss room the
    /// floor's bosses (SanctumFloors' Description names them), any other one guard of the ten;</item>
    /// <item>an Afflicted Fountain grants one affliction, a Benevolent Fountain one boon, both drawn from the table's
    /// own rows;</item>
    /// <item>every other reward type (Merchant, Fountain, Radiant Fountain, Accursed Pact, Deferral, Treasure,
    /// TreasureMinor, Final) is named and placed empty: what it holds is in no client table or capture.</item>
    /// </list>
    /// </summary>
    async Task Enter(IPlayer player, State state, int index, Action<string>? note)
    {
        await Clear(player, state);
        state.At = index;
        var room = Room(state);
        if (room is null) return;
        var type = SanctumTables.TypeOf(room);
        string what = type?.Id ?? $"room type {room.Type}";
        note?.Invoke($"Sanctum room {index + 1} / {state.Rooms.Count}: {room.Id} ({what}"
            + $"{(type is { Description.Length: > 0 } d ? $", {d.Description}" : "")}).");
        if (type is { Encounter: true })
        {
            await Fight(player, state, room, type, note);
            return;
        }
        switch (type?.Id)
        {
            case "CurseFountain":
                await Offer(player, state, SanctumTables.Curses, "affliction", note);
                break;
            case "BoonFountain":
                await Offer(player, state, SanctumTables.Boons, "boon", note);
                break;
            case "Deal":
                // With OfferPacts on, the offer is the list itself -- taking one awaits the choice window;
                // no window is built here, and no capture carries one.
                if (SanctumTables.OfferPacts && SanctumTables.Pacts.Count > 0)
                    note?.Invoke("Sanctum: the Accursed Pact offers a choice: "
                        + string.Join(", ", SanctumTables.Pacts.Select(p => p.Name))
                        + " -- taking one awaits the choice window.");
                else
                    note?.Invoke($"Sanctum: the Accursed Pact offers nothing ({SanctumTables.Pacts.Count} pact rows are read, "
                        + "offering them is undecided).");
                break;
            default:
                note?.Invoke($"Sanctum: {what} places nothing (what it holds is in no table or capture).");
                break;
        }
    }

    /// <summary>A fought room's monsters: the floor's bosses in a Boss room, else one guard. A variety's rarity is the
    /// client's own BossHealthBar flag (unique for a boss, normal for a guard): what rarity the game gives a
    /// Sanctum guard is in no capture.</summary>
    async Task Fight(IPlayer player, State state, SanctumTables.Room room, SanctumTables.RoomType type, Action<string>? note)
    {
        var floor = SanctumTables.Floors.FirstOrDefault(f => f.Row == state.FloorRow);
        List<string> paths = [];
        if (type.Id == "Boss" && floor is not null) paths = [.. floor.BossPaths];
        if (paths.Count == 0)
        {
            var guards = SanctumTables.Guards();
            if (guards.Count == 0)
            {
                note?.Invoke($"Sanctum: {type.Id} places nothing (no Sanctum guard variety this server can create).");
                return;
            }
            // Which guard a room holds, and how often, is in no client table (the game's own weights are
            // MonsterPacks / GameStats that read 0 here): the draw is uniform, as the Mercenary module's is.
            var rng = new Random(HashCode.Combine(player.Seed, "guard", room.Row));
            paths = [guards[rng.Next(guards.Count)].Id];
        }
        var placed = new List<string>();
        foreach (string path in paths)
        {
            if (global::Game.Monsters.Find(path) is not { Supported: true } variety)
            {
                note?.Invoke($"Sanctum: no MonsterVarieties row {path} this server can create.");
                continue;
            }
            var cell = Site(player, room, placed.Count, note);
            if (cell is null) return;
            var conn = PlayerOf(player);
            uint id = await SpawnMonster(conn, variety, state.Level,
                variety.BossHealthBar ? MonsterRarity.Unique : MonsterRarity.Normal, cell.Value.X, cell.Value.Y);
            if (id == 0)
            {
                note?.Invoke("Sanctum: the spawn was refused (the connection left).");
                return;
            }
            state.Monsters.Add(id);
            placed.Add($"{variety.Name} ({(variety.BossHealthBar ? "unique" : "normal")}) at {cell.Value}");
        }
        if (placed.Count > 0)
            note?.Invoke($"Sanctum: {string.Join(", ", placed)}, level {state.Level}"
                + $"{(SanctumTables.MoreLife(state.Level, false) is int more ? $" (the table's MoreLife at this level is {more}%, not applied)" : "")}.");
    }

    /// <summary>A fountain's own offer: one row of the table, granted at once (the game lets the player choose
    /// between three, which is a choice window this does not build).</summary>
    async Task Offer(IPlayer player, State state, IReadOnlyList<SanctumTables.Effect> pool, string kind, Action<string>? note)
    {
        if (pool.Count == 0)
        {
            note?.Invoke($"Sanctum: no {kind} row is read.");
            return;
        }
        var rng = new Random(HashCode.Combine(player.Seed, kind, state.At));
        await Grant(player, state, pool[rng.Next(pool.Count)], note);
    }

    /// <summary>Grants one affliction, boon or pact: it joins the run's own list, and its stats reach the character
    /// through <see cref="PlayerStatSources"/>.</summary>
    public async Task Grant(IPlayer player, State state, SanctumTables.Effect effect, Action<string>? note)
    {
        state.Granted.Add(effect);
        string text = effect.CurseDesc.Length > 0 && effect.BoonDesc.Length > 0
            ? $"{effect.BoonDesc} / {effect.CurseDesc}"
            : effect.CurseDesc.Length > 0 ? effect.CurseDesc : effect.BoonDesc;
        note?.Invoke($"Sanctum: {effect.Name} [{effect.Id}] -- {(text.Length > 0 ? text : "no text in the table")}"
            + $"{(effect.Stats.Count == 0 ? " (the row carries no stat: nothing is applied)" : "")}.");
        if (effect.Stats.Count > 0) await WorldOf(player).RefreshStats();
    }

    /// <summary>
    /// The floor-end reward: one SanctumDeferredRewards row of DeferralCategory 6 (End of Floor Offers),
    /// drawn uniformly from the floor rows whose category's item this server can create, granted as
    /// world items at the player's feet (BestiaryCrafting's shape: a WorldItemObject on the ground, its 0x2bb
    /// create through player.Send). Behind <see cref="SanctumTables.OfferDeferredRewards"/> (on); with it off,
    /// nothing is granted. The reward is granted on BOTH endings of the run: walked to the last room and
    /// Resolve run out. Recorded (<see cref="State.FloorRewardItems"/>) as one item per stack until the row's
    /// Count is spent. Returns the first granted stack, or null when nothing was granted. The draw is
    /// uniform, which is estimated: which row the game picks, and how often, is in no client table. Whether
    /// the game grants the reward when the run ends by area generation is unknown -- it does not here.
    /// </summary>
    public async Task<Item?> GrantDeferredReward(IPlayer player, State state, Action<string>? note)
    {
        if (!SanctumTables.OfferDeferredRewards)
        {
            note?.Invoke("Sanctum: the floor's deferred reward is off.");
            return null;
        }
        var conn = PlayerOf(player);
        var catalog = global::Game.ItemsFor(conn);
        var rng = new Random(HashCode.Combine(player.Seed, "deferred reward", state.FloorRow));
        var pool = SanctumTables.FloorRewards
            .Where(r => SanctumTables.CategoryOf(r) is { } c && catalog.Row(c.Item) is { Supported: true })
            .ToList();
        if (pool.Count == 0)
        {
            note?.Invoke("Sanctum: no deferred reward row resolves to an item this server can create.");
            return null;
        }
        var reward = pool[rng.Next(pool.Count)];
        var category = SanctumTables.CategoryOf(reward)!;
        var type = catalog.Row(category.Item)!;
        // One item per stack until the row's Count is spent: a row whose Count exceeds the item's MaxStack drops
        // floor(Count / MaxStack) full stacks and one remainder stack, not a single capped stack.
        var (x, y) = player.Position;
        var cell = conn.Layout.Near((x, y));
        Item? first = null;
        int left = reward.Count;
        while (left > 0)
        {
            var item = ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(Math.Max(1, (int)type.MaxStack), left) };
            var ground = new WorldItemObject(cell.X, cell.Y, item);
            uint dropped = conn.Instance.Ground.Add(ground, conn);
            await player.Send(InstanceEntities.CreateObject(dropped, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath), ground.Blob(justDropped: true)),
                $"0x02bb Sanctum floor reward 0x{dropped:x} ({type.Id}, {item.StackSize})");
            await player.Send(InstanceProtocol.EnterWakeZone(dropped));
            state.FloorReward = reward;
            state.FloorRewardItems.Add(item);
            first ??= item;
            left -= item.StackSize;
        }
        if (first is null)
        {
            note?.Invoke($"Sanctum: the floor's deferred reward row [{reward.Id}] carries Count {reward.Count}, "
                + "so it grants no item.");
            return null;
        }
        note?.Invoke($"Sanctum: the floor's deferred reward is {category.NamePlural} x{reward.Count} [{reward.Id}].");
        return first;
    }

    /// <summary>
    /// The run's effects on the character's stats (GameEvents.PlayerStatSources): each granted row's Stats, as the
    /// client's own stat keys (the Stats.dat row + 1, the shrine buffs' rule), with its StatValues. 17 of the 129 rows
    /// carry no stat at all, and a row whose stat belongs to the monsters or the area ("Monsters deal 50% more
    /// Damage", Stats row 16262 <c>map_monster_damage_+%_final_from_deadly_atlas</c>) does nothing on a character:
    /// where the game carries those is unknown, and nothing is supplied for them here.
    /// <para>
    /// Only while the run is on: a boon or affliction belongs to the run that granted it, so the floor's last room,
    /// a drained Resolve and leaving the area all take it off the character (<see cref="Next"/>, <see cref="Hit"/>
    /// and <see cref="End"/> publish the stats again when they ended a run that had granted one). The list itself is
    /// kept for the run's own report (<see cref="Describe"/>) until the next <see cref="Reset"/>.
    /// </para>
    /// </summary>
    public Dictionary<uint, int> PlayerStatSources(IPlayer player, Dictionary<uint, int> sources)
    {
        if (!_states.TryGetValue(player, out var state) || !state.Running) return sources;
        foreach (var effect in state.Granted)
            for (int i = 0; i < effect.Stats.Count && i < effect.Values.Count; i++)
            {
                uint key = (uint)(effect.Stats[i] + 1);
                sources[key] = (int)Math.Clamp((long)sources.GetValueOrDefault(key) + effect.Values[i],
                    int.MinValue, int.MaxValue);
            }
        return sources;
    }

    /// <summary>One hit's Resolve loss, from a base the caller gives (the base per hit has not been measured).
    /// A run that runs out of Resolve ends, as the game's does; what the game then does with the character is
    /// not built.</summary>
    public async Task Hit(IPlayer player, int baseLoss, double armour, double evasion, double energyShield, Action<string>? note)
    {
        var state = For(player);
        if (!state.Running)
        {
            note?.Invoke("Sanctum: no run here (the SanctumHub entry starts one).");
            return;
        }
        var hit = SanctumResolve.Lose(baseLoss, armour, evasion, energyShield, Random.Shared);
        state.Resolve = Math.Max(0, state.Resolve - hit.FromResolve);
        note?.Invoke(hit.Avoided
            ? $"Sanctum: the hit was avoided (Avoidance {SanctumResolve.Avoidance(evasion):F1}% at {evasion:F0} evasion). "
              + $"Resolve {state.Resolve} / {state.MaxResolve}."
            : $"Sanctum: base {hit.Base} -> {hit.AfterMitigation} after Mitigation {SanctumResolve.Mitigation(armour):F1}%, "
              + $"the Aegis took {hit.FromAegis} ({SanctumResolve.Aegis(energyShield):F1}%), Resolve lost {hit.FromResolve}. "
              + $"Resolve {state.Resolve} / {state.MaxResolve}.");
        if (state.Resolve > 0) return;
        await Clear(player, state);
        state.Running = false;
        state.At = -1;
        await DropGranted(player, state, "the Sanctum run ran out of Resolve");
        await GrantDeferredReward(player, state, note);
        note?.Invoke("Sanctum: Resolve is out, the run ends (what the official does to the character then is not built).");
    }

    /// <summary>The area entry: a run does not survive it. No area ever gets a natural Sanctum: this module never
    /// asks the league roll for one -- the way in is the SanctumHub entry
    /// (<see cref="SanctumModule.EnterFromHub"/>).</summary>
    public async Task OnAreaGenerated(IPlayer player)
    {
        var state = For(player);
        // The run's monsters are placed in the area that was generated; leaving it must not strand them.
        await Clear(player, state);
        bool wasRunning = state.Running;
        if (wasRunning)
        {
            state.Running = false;
            state.At = -1;
            await DropGranted(player, state, "the area regenerated");
        }
        Reset(state);
        state.Why = "the league roll gives this area no Sanctum (the row is league-only)";
    }

    /// <summary>The player leaves: the run's monsters go with it.</summary>
    public async Task End(IPlayer player)
    {
        if (!_states.TryGetValue(player, out var state)) return;
        await Clear(player, state);
        bool wasRunning = state.Running;
        state.Running = false;
        state.At = -1;
        if (wasRunning) await DropGranted(player, state, "the Sanctum run ended with the area");
    }

    /// <summary>Publishes the character's stats again after a run ended, so the boons and afflictions it granted come
    /// off (<see cref="PlayerStatSources"/> reads them only while the run is on). Nothing to publish when the run
    /// granted none.</summary>
    static async Task DropGranted(IPlayer player, State state, string why)
    {
        if (state.Granted.Any(effect => effect.Stats.Count > 0)) await WorldOf(player).RefreshStats();
    }

    public string Describe(IPlayer player)
    {
        var state = For(player);
        if (!state.Running)
            return $"Sanctum: no run here{(state.Why.Length > 0 ? $" ({state.Why})" : "")}. "
                + $"The tables read {SanctumTables.Effects.Count} effects ({SanctumTables.Boons.Count} boons, "
                + $"{SanctumTables.Curses.Count} afflictions, {SanctumTables.Pacts.Count} pacts), "
                + $"{SanctumTables.Rooms.Count} room tiles, {SanctumTables.RoomTypes.Count} room types, "
                + $"{SanctumTables.Floors.Count} floors, "
                + $"{SanctumTables.DeferredRewards.Count} deferred rewards "
                + $"({SanctumTables.FloorRewards.Count} floor-end).";
        var room = Room(state);
        string granted = state.Granted.Count == 0 ? "none"
            : string.Join(", ", state.Granted.Select(e => e.Name));
        return $"Sanctum {state.FloorId}: room {state.At + 1} / {state.Rooms.Count} "
            + $"({room?.Id ?? "none"}, {SanctumTables.TypeOf(room ?? state.Rooms[0])?.Id ?? "?"}), "
            + $"Resolve {state.Resolve} / {state.MaxResolve}, level {state.Level}, "
            + $"{state.Monsters.Count} monster(s) here, effects: {granted}.";
    }

    /// <summary>Removes the monsters the room the run is in placed (a dead one is already gone).</summary>
    async Task Clear(IPlayer player, State state)
    {
        if (state.Monsters.Count == 0) return;
        var conn = PlayerOf(player);
        foreach (uint id in state.Monsters.ToList())
        {
            bool alive;
                alive = conn.Area.Monsters.TryGetValue(id, out var monster) && !monster.Dead && monster.Life > 0;
            if (alive) await player.Send(InstanceProtocol.RemoveObject(id), $"Sanctum monster 0x{id:x} removed");
        }
        state.Monsters.Clear();
    }

    /// <summary>A cell for a room's monster: in the ring around the player, pulled onto the layout and inside the map
    /// (the client crashes on an object outside it), the player's own cell when nothing in the ring fits.
    /// Drawn from the Sanctum row's own deterministic stream in (area, seed, room, where the player stands), as the
    /// Mercenary module's placement is.</summary>
    static (int X, int Y)? Site(IPlayer player, SanctumTables.Room room, int nth, Action<string>? note)
    {
        var conn = PlayerOf(player);
        var layout = conn.Layout;
        var origin = player.Position;
        var rng = new Random(HashCode.Combine(player.Seed, "site", room.Row, nth, origin.X, origin.Y));
        for (int t = 0; t < SiteTries; t++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            double dist = PlaceDistMin + rng.NextDouble() * (PlaceDistMax - PlaceDistMin);
            var aim = ((int)Math.Round(origin.X + dist * Math.Cos(angle)), (int)Math.Round(origin.Y + dist * Math.Sin(angle)));
            var site = layout.Near(aim);
            if (InMap(layout, site) && layout.WalkableFor(site.X, site.Y, 0)) return site;
        }
        var here = layout.Near(origin);
        if (InMap(layout, here) && layout.WalkableFor(here.X, here.Y, 0)) return here;
        note?.Invoke("Sanctum: no floor near the player, nothing is placed.");
        return null;
    }

    static bool InMap(AreaLayout layout, (int X, int Y) c) =>
        c.X >= 0 && c.Y >= 0 && c.X < layout.GridW && c.Y < layout.GridH;
}

