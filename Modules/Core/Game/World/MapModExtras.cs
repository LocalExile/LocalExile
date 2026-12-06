using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>
/// Map modifiers no other part of the game reads, mostly the unique maps':
/// <list type="bullet">
/// <item>Ground patches: "Area has patches of Burning / Chilled / Desecrated Ground"
/// (<c>map_ground_effect_patches_per_100_tiles</c> per 100 tiles of 23x23 cells, <c>map_ground_effect_radius</c> cells, the
/// kind from <c>map_base_ground_fire_damage_to_deal_per_10_seconds</c> / <c>…_per_minute</c>,
/// <c>map_base_ground_desecration_damage_to_deal_per_minute</c> or <c>map_ground_ice_base_magnitude</c>), laid once per area
/// away from the arrival for the whole visit.</item>
/// <item>The Synthesis maps' extra mods (<c>map_adds_X_extra_synthesis_mods</c>, <c>…_special_mods</c>): that many
/// distinct rolls from SynthesisGlobalMods (by weight, within its level range), seeded by the instance so every
/// player of it reads the same. The table does not mark which rows are "special", so both draw from the whole pool.</item>
/// <item>Synthesised monsters' rewards from those mods (by the monster's rarity: <c>map_synthesised_{rare_|magic_|}monster_*</c>):
/// item quantity and rarity (hundredths of a percent, as poewiki's texts read them), experience, corrupted drops, and the
/// additional currency, divination card, map, shard, splinter, fossil, essence, Vaal fragment, jewel, abyss jewel,
/// talisman and Shaper/Elder item drops, increased unique and map chances, fractured drops (our 1% base), pack upgrades,
/// duplicated rares, mods to the killer and the rare that stands up as an ally. The ambush chests and veiled drops roll
/// and show but do not act: no client table names the chest, and the drops roll no veiled mods.</item>
/// <item>"Unique Boss gives X% increased Experience" (<c>display_map_boss_gives_experience_+%</c>: Death and Taxes,
/// Hallowed Ground) and "X% of Flask Charges recovered every 3 seconds" (<c>map_flask_charges_recovered_per_3_seconds_%</c>,
/// Hallowed Ground).</item>
/// <item>Restless dead: "Undead Monsters resurrect after X seconds" (<c>map_undead_monsters_get_up_after_X_seconds</c>,
/// Acton's Nightmare): an undead monster stands up once, at its corpse, that long after it falls.</item>
/// <item>"Monsters' Melee Attacks apply random Hexes on Hit" (<c>map_monster_melee_attacks_apply_random_curses</c>,
/// Maelstrom of Chaos): one of the player-hex curses at gem level 20 for its duration, on a hit from within reach.</item>
/// </list>
/// </summary>
public static partial class Game
{
    sealed class MapExtrasState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool GroundsLaid;
        public double NextFlaskCharge = -1;
        public readonly List<(double At, MonsterCatalog.Variety Variety, byte Level, MonsterRarity Rarity, (int X, int Y) Where, MonsterModSet Mods)> Rising = [];
        public readonly HashSet<uint> Risen = [];
        public readonly List<(Player Player, uint Caster)> Curses = [];
        public readonly List<(MonsterCatalog.Variety Variety, byte Level, (int X, int Y) Where, MonsterModSet Mods)> Allies = [];
        // A boss with a descent intro: when its grace ends (NaN until a player first comes near, 0 once over), by object id.
        public readonly Dictionary<uint, double> IntroUntil = [];
        public bool? HasIntroBoss;
        public bool IntroOver;
    }

    /// <summary>Bosses whose client plays a descent when they wake (Cortex's Venarius: his emerge clip
    /// possess_map_device_01, 3 s in monster_takehit). They take no damage until it ends; killed before it, live
    /// 2026-12-06.</summary>
    static readonly HashSet<string> DescendingBosses = new(StringComparer.Ordinal)
    {
        "Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss",
    };
    const double IntroWakeCells = 60;

    static void BossIntroGrace(Player player, MapExtrasState state, double now)
    {
        // Only an area whose own boss descends looks at its monsters, and only until the intro is over.
        state.HasIntroBoss ??= Packs.For(player.Layout.Id)?.Bosses
            .Any(row => Monsters.Find(row.ToString())?.Id is { } id && DescendingBosses.Contains(id)) == true;
        if (state.HasIntroBoss != true || state.IntroOver) return;
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (m.Dead || m.Variety is not { } v || !DescendingBosses.Contains(v.Id)) continue;
            if (!state.IntroUntil.TryGetValue(id, out double until))
            {
                state.IntroUntil[id] = double.NaN;
                m.EntranceGrace = true;
                continue;
            }
            if (double.IsNaN(until))
            {
                var at = m.Walk.Position(now);
                if (CampaignBossHelpers.ActivePlayers(player).Any(p => Dist(p.Walk.Position(now), at) <= IntroWakeCells))
                    state.IntroUntil[id] = now + Emerges.Seconds(v) + 0.5;
            }
            else if (until > 0 && now >= until)
            {
                m.EntranceGrace = false;
                state.IntroUntil[id] = 0;
            }
        }
        state.IntroOver = state.IntroUntil.Count > 0 && state.IntroUntil.Values.All(u => u == 0);
    }

    static readonly RuleTable<GameArea, MapExtrasState> MapExtras = new();

    /// <summary>Each area tick in a map: lays the ground patches once, keeps the flask charges coming, raises the dead.</summary>
    public static async Task MapModExtrasTick(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent || player.Paused
            || MapModsOf(player) is not { } mods) return;
        var state = MapExtras.GetValue(player.Area, _ => new MapExtrasState());
        double now = AreaTime(player);
        if (state.Curses.Count > 0)
        {
            (Player Player, uint Caster)[] curses;
            lock (state.Curses) { curses = [.. state.Curses]; state.Curses.Clear(); }
            foreach (var (target, caster) in curses) await MapRandomHex(target, caster);
        }
        // The rest is the instance's: one player's tick (the monster runner) drives it for everyone in it.
        if (!IsMonsterRunner(player)) return;
        if (mods.Get(Stat.MapFlaskChargesRecoveredPer3SecondsPct) is > 0 and var flaskPct)
        {
            if (state.NextFlaskCharge < 0) state.NextFlaskCharge = now + 3;
            else if (now >= state.NextFlaskCharge)
            {
                state.NextFlaskCharge = now + 3;
                foreach (var p in CampaignBossHelpers.ActivePlayers(player))
                    await GainFlaskCharges(p, (flask, local) => ItemsFor(p).ByHash(flask.Item.TypeHash) is { } type
                        && ItemsFor(p).FlaskChargesOf(type) is { } baseCharges
                        ? FlaskCharges.Of(baseCharges, local).MaxCharges * flaskPct / 100d : 0, "map: flask charges every 3 seconds");
            }
        }
        await state.Gate.WaitAsync();
        try
        {
            BossIntroGrace(player, state, now);
            if (!state.GroundsLaid)
            {
                state.GroundsLaid = true;
                await LayMapGroundPatches(player, mods);
            }
            // Kills add to these lists outside the gate (MapRestlessDead, MapSynthesisKill): take the due ones under their lock.
            if (state.Rising.Count > 0)
            {
                List<(double At, MonsterCatalog.Variety Variety, byte Level, MonsterRarity Rarity, (int X, int Y) Where, MonsterModSet Mods)> due;
                lock (state.Rising)
                {
                    due = [.. state.Rising.Where(r => now >= r.At)];
                    state.Rising.RemoveAll(r => now >= r.At);
                }
                foreach (var r in due)
                {
                    uint id = await ReviveMonster(player, r.Variety, r.Level, r.Rarity, r.Where, r.Mods, MonsterModSet.None);
                    if (id != 0) lock (state.Risen) state.Risen.Add(id);
                }
            }
            if (state.Allies.Count > 0)
            {
                List<(MonsterCatalog.Variety Variety, byte Level, (int X, int Y) Where, MonsterModSet Mods)> allies;
                lock (state.Allies) { allies = [.. state.Allies]; state.Allies.Clear(); }
                foreach (var ally in allies)
                {
                    uint id = await ReviveMonster(player, ally.Variety, ally.Level, MonsterRarity.Rare, ally.Where, ally.Mods, MonsterModSet.None);
                    if (id != 0) await MakeMonsterAlly(player, id, SynthesisAllySeconds);
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    // The ground objects laid, kept on the instance (which outlives a module reload, unlike MapExtras and HostileGrounds).
    const string GroundsKey = "MapModExtras.grounds";

    static async Task LayMapGroundPatches(Player player, MapMods mods)
    {
        // After a module reload the old patches still show but no longer act: take them away, then lay them again.
        if (player.Instance.ContentState.TryRemove(GroundsKey, out var old))
            foreach (var text in old.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (uint.TryParse(text, out uint stale)) await SendWorldRemoval(player, stale, "map ground patch: reload");
        int per100 = mods.Get(Stat.MapGroundEffectPatchesPer100Tiles);
        int radius = mods.Get(Stat.MapGroundEffectRadius);
        if (per100 <= 0 || radius <= 0 || player.Layout.Walkable is not { } walk) return;
        int fire = mods.Get(Stat.MapBaseGroundFireDamageToDealPerMinute)
            + (Program.Stats.Key("map_base_ground_fire_damage_to_deal_per_10_seconds") is uint per10 ? mods.Get(per10) * 6 : 0);
        int desecration = mods.Get(Stat.MapBaseGroundDesecrationDamageToDealPerMinute);
        int chill = Program.Stats.Key("map_ground_ice_base_magnitude") is uint iceKey ? mods.Get(iceKey) : 0;
        if (chill == 0 && mods.Get(Stat.MapGroundIce) > 0) chill = 10;
        // Every kind the map names: a map with more than one lays them in turn.
        var kinds = new List<(GroundKind Kind, Dictionary<uint, int> Stats)>();
        if (fire > 0 && GroundKindOf("Fire") is { } fireKind) kinds.Add((fireKind, new() { [Stat.BaseFireDamageTakenPerMinute] = fire }));
        if (desecration > 0 && GroundKindOf("Desecration") is { } desecrated)
            kinds.Add((desecrated, new() { [Stat.BaseChaosDamageTakenPerMinute] = desecration }));
        if (chill > 0 && GroundKindOf("Ice") is { } ice) kinds.Add((ice, new() { [Stat.ActionSpeedMinusPctFromChill] = chill }));
        if (kinds.Count == 0) return;
        int w = player.Layout.GridW, h = player.Layout.GridH;
        var arrival = (X: player.Layout.SpawnX, Y: player.Layout.SpawnY);
        var cells = new List<(int X, int Y)>();
        long walkable = 0;
        for (int y = 0; y < h; y += 4)
            for (int x = 0; x < w; x += 4)
                if (walk(x, y))
                {
                    walkable += 16;
                    if (Dist((x, y), arrival) > 40) cells.Add((x, y));
                }
        int count = (int)Math.Min(cells.Count, Math.Round(per100 * (walkable / 529.0) / 100));
        if (count <= 0) return;
        var rng = new Random(unchecked((int)player.Seed ^ 0x6a3d));
        var placed = new List<(int X, int Y)>();
        var grounds = HostileGrounds.GetOrCreateValue(player.Area);
        var before = grounds.Keys.ToHashSet();
        for (int tries = 0; placed.Count < count && tries < count * 20; tries++)
        {
            var at = cells[rng.Next(cells.Count)];
            if (placed.Any(p => Dist(p, at) < radius * 2)) continue;
            var (kind, stats) = kinds[placed.Count % kinds.Count];
            placed.Add(at);
            await PlaceHostileGround(player, 0, kind, stats, at, radius, 86400);
        }
        player.Instance.ContentState[GroundsKey] = string.Join(',', grounds.Keys.Where(id => !before.Contains(id)));
        Console.WriteLine($"[gateway] {player.Layout.Id}: map ground patches: {placed.Count} of " +
            $"{string.Join("/", kinds.Select(k => k.Kind.Type))} (radius {radius})");
    }

    /// <summary>Restless dead: an undead monster that fell in a map with the stat stands up once, X seconds later.</summary>
    /// (GameEvents.Kill: whoever killed it, the player or their totem, trap, mine or minion.)
    public static void MapRestlessDead(KillContext kill)
    {
        var player = kill.Player;
        var m = kill.Monster;
        if (MapModsOf(player) is not { } mods
            || mods.Get(Stat.MapUndeadMonstersGetUpAfterXSeconds) is not (> 0 and var seconds)
            || m.Variety is not { } variety || m.TemporarilyAllied
            || !MonsterModRolls.HasVarietyTag(variety.Row, "undead") || m.Rarity == MonsterRarity.Unique) return;
        var state = MapExtras.GetValue(player.Area, _ => new MapExtrasState());
        lock (state.Risen) if (state.Risen.Remove(m.ObjectId)) return;
        lock (state.Rising) state.Rising.Add((AreaTime(player) + seconds, variety, (byte)m.Level, m.Rarity, kill.At, m.Mods));
    }

    // "Monsters' Melee Attacks apply random Hexes on Hit" (Maelstrom of Chaos): the curses the maps' own player hexes use,
    // at gem level 20, each for its skill's duration (5 s when it names none).
    static readonly (string Effect, string Name, ushort Buff)[] RandomHexes =
    [
        ("Vulnerability", "vulnerability", 79), ("TemporalChains", "temporal_chains", 69), ("ElementalWeakness", "elemental_weakness", 70),
        ("Flammability", "flammability", 71), ("Frostbite", "frostbite", 72), ("Conductivity", "conductivity", 73), ("Despair", "despair", 1016),
    ];

    /// <summary>A monster's hit on a player (GameEvents.MonsterHitTaken): a melee hit queues a random hex for the next tick.</summary>
    public static void MapRandomCurseOnHit(MonsterHitTaken hit)
    {
        var player = hit.Player;
        if (hit.Blocked || hit.Damage <= 0 || MapModsOf(player)?.Get(Stat.MapMonsterMeleeAttacksApplyRandomCurses) is not > 0) return;
        // A melee hit lands from beside the player: within the attacker's reach of its body.
        int reach = (hit.Attacker.Variety?.ObjectSize ?? 3) + 12;
        if (Dist(hit.Attacker.Walk.Position(hit.Now), player.Walk.Position(hit.Now)) > reach) return;
        var state = MapExtras.GetValue(player.Area, _ => new MapExtrasState());
        lock (state.Curses) state.Curses.Add((player, hit.AttackerId));
    }

    static async Task MapRandomHex(Player player, uint caster)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var hex = RandomHexes[Random.Shared.Next(RandomHexes.Length)];
        var skills = SkillsFor(player);
        int row = skills.EffectRow(hex.Effect);
        if (row < 0) return;
        var native = skills.EffectStats(row, 20).ToDictionary(s => s.Item1, s => s.Item2);
        var stats = MonsterSkills.CursePlayerStats(native);
        if (Program.Stats.Key("you_are_cursed_with_" + hex.Name) is uint flag) stats[flag] = 1;
        double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var ms ? ms / 1000d : 5;
        await AddPlayerDebuff(player, hex.Buff, caster, stats, seconds);
    }

    // --- Synthesis ---

    static IReadOnlyList<(uint Stat, int Value, int Weight, int Min, int Max)>? synthesisPool;

    static IReadOnlyList<(uint Stat, int Value, int Weight, int Min, int Max)> SynthesisPool()
    {
        if (synthesisPool is { } pool) return pool;
        var mods = ClientTables.TableOrEmpty("Mods");
        var list = new List<(uint, int, int, int, int)>();
        foreach (var r in ClientTables.TableOrEmpty("SynthesisGlobalMods"))
        {
            if (r.IntOrNull("ModsKey") is not int k || k < 0 || k >= mods.Count || r.Int("Weight") <= 0) continue;
            var mod = mods[k];
            if (mod.IntOrNull("StatsKey1") is int s)
                list.Add(((uint)s + 1, mod.Int("Stat1Max"), r.Int("Weight"), r.Int("MinLevel"), r.Int("MaxLevel")));
        }
        return synthesisPool = list;
    }

    /// <summary>The extra Synthesis mods of a map's stats, rolled from the instance seed, added to <paramref name="stats"/>.</summary>
    public static void AddSynthesisExtraMods(Dictionary<uint, int> stats, int areaLevel, uint seed)
    {
        int count = stats.GetValueOrDefault(Stat.MapAddsXExtraSynthesisMods) + stats.GetValueOrDefault(Stat.MapAddsXExtraSynthesisSpecialMods);
        if (count <= 0) return;
        var pool = SynthesisPool().Where(p => areaLevel >= p.Min && areaLevel <= p.Max).ToList();
        var rng = new Random(unchecked((int)seed ^ 0x5717));
        for (int n = 0; n < count && pool.Count > 0; n++)
        {
            int roll = rng.Next(pool.Sum(p => p.Weight)), i = 0;
            while (roll >= pool[i].Weight) roll -= pool[i++].Weight;
            var pick = pool[i];
            pool.RemoveAt(i);
            stats[pick.Stat] = stats.GetValueOrDefault(pick.Stat) + pick.Value;
        }
    }

    /// <summary>How long a Synthesised rare raised as an ally fights for the players: the rest of a visit in practice.</summary>
    const double SynthesisAllySeconds = 3600;

    /// <summary>A kill (GameEvents.Kill): a Synthesised rare may give its mods to its killer for 20 s
    /// (<c>…_gives_mods_to_killer_chance_%</c>, as Haemophilia does) and stand up as an ally (<c>…_resurrect_as_ally_chance_%</c>).</summary>
    public static void MapSynthesisKill(KillContext kill)
    {
        var player = kill.Player;
        var m = kill.Monster;
        if (m.Rarity != MonsterRarity.Rare || m.TemporarilyAllied || MapModsOf(player) is not { } mods || !IsSynthesised(m)) return;
        // The mods go to a killer: the player, or what the player owns (its totem, trap, mine or minion) on the player's behalf.
        if (KilledByPlayerOrOwned(kill) && player.PlayerLife > 0
            && RandomRolls.Chance(SynthesisedStat(mods, m, "gives_mods_to_killer_chance_%"), 100, Random.Shared) && m.Mods.Affixes.Any())
            player.StolenMods.Steal(m.Mods, ItemsFor(player).Mods, AreaTime(player), 20);
        if (RandomRolls.Chance(SynthesisedStat(mods, m, "resurrect_as_ally_chance_%"), 100, Random.Shared) && m.Variety is { } variety)
        {
            var state = MapExtras.GetValue(player.Area, _ => new MapExtrasState());
            lock (state.Allies) state.Allies.Add((variety, (byte)m.Level, kill.At, m.Mods));
        }
    }

    /// <summary>The population's Synthesised packs (all members tagged synthesised_monster) under the map's Synthesis mods:
    /// a pack upgraded to magic or to a rare pack, an additional rare in a rare pack, and X Synthesised rares duplicated
    /// beside themselves.</summary>
    public static List<AreaPopulation.Spawn> MapSynthesisPacks(List<AreaPopulation.Spawn> spawns, MapMods? mods, uint seed,
        Func<int, int, bool> walkable)
    {
        int Get(string name) => mods is not null && Program.Stats.Key(name) is uint key ? mods.Get(key) : 0;
        int toMagic = Get("map_upgrade_synthesised_pack_to_magic_%_chance"), toRare = Get("map_upgrade_synthesised_pack_to_rare_%_chance");
        int extraRare = Get("map_additional_rare_in_synthesised_rare_pack_%_chance"), duplicate = Get("map_duplicate_x_synthesised_rare_monsters");
        if (toMagic <= 0 && toRare <= 0 && extraRare <= 0 && duplicate <= 0) return spawns;
        bool Synthesised(AreaPopulation.Spawn s) => MonsterModRolls.HasVarietyTag(s.Variety, "synthesised_monster");
        var rng = new Random(unchecked((int)seed ^ 0x5e7a));
        var result = spawns.ToList();
        foreach (var pack in result.Select((s, i) => (s, i)).Where(p => p.s.PackId > 0).GroupBy(p => p.s.PackId).ToList())
        {
            var members = pack.ToList();
            if (!members.All(p => Synthesised(p.s)) || members.Any(p => p.s.Rarity == MonsterRarity.Unique)) continue;
            void Make(int index, MonsterRarity rarity) => result[index] = result[index] with { Rarity = rarity };
            var normals = members.Where(p => result[p.i].Rarity == MonsterRarity.Normal).Select(p => p.i).ToList();
            bool hasRare = members.Any(p => result[p.i].Rarity == MonsterRarity.Rare);
            if (!hasRare && rng.Next(100) < toRare && members.Count > 0)
            {
                Make(members[rng.Next(members.Count)].i, MonsterRarity.Rare);
                hasRare = true;
            }
            else if (rng.Next(100) < toMagic)
                foreach (int i in normals) Make(i, MonsterRarity.Magic);
            normals = [.. members.Where(p => result[p.i].Rarity == MonsterRarity.Normal).Select(p => p.i)];
            if (hasRare && normals.Count > 0 && rng.Next(100) < extraRare) Make(normals[rng.Next(normals.Count)], MonsterRarity.Rare);
        }
        var rares = result.Where(s => s.Rarity == MonsterRarity.Rare && Synthesised(s)).ToList();
        rng.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(rares));
        foreach (var rare in rares.Take(duplicate))
            for (int tries = 0; tries < 12; tries++)
            {
                var at = (X: rare.X + rng.Next(-4, 5), Y: rare.Y + rng.Next(-4, 5));
                if (!walkable(at.X, at.Y) || at == (rare.X, rare.Y)) continue;
                result.Add(rare with { X = at.X, Y = at.Y });
                break;
            }
        return result;
    }

    static bool IsSynthesised(SpawnedMonster m) => m.Variety is { } v && MonsterModRolls.HasVarietyTag(v.Row, "synthesised_monster");

    // The map's map_synthesised_{rare_|magic_|}monster_{name} for this monster's rarity; 0 when the monster is not synthesised.
    static int SynthesisedStat(MapMods? mods, SpawnedMonster m, string name)
    {
        if (mods is null || !IsSynthesised(m)) return 0;
        string rarity = m.Rarity switch { MonsterRarity.Rare or MonsterRarity.Unique => "rare_", MonsterRarity.Magic => "magic_", _ => "" };
        return Program.Stats.Key($"map_synthesised_{rarity}monster_{name}") is uint key ? mods.Get(key) : 0;
    }

    /// <summary>What the map's Synthesis mods do to a synthesised monster's drops: increased quantity (a factor), rarity
    /// (%), the factors on its unique and map drop chances, its corrupted chance (%) and fractured chance (0..1).</summary>
    internal readonly record struct SynthesisedDrops(double Quantity, int Rarity, double Unique, double Maps, int Corrupted, double Fractured);

    /// <summary>Base chance an equipment drop of a synthesised monster is fractured, before the mods' increase: our own
    /// estimate (the client data has no base).</summary>
    const double SynthesisedFracturedBase = 0.01;

    static readonly SynthesisedDrops NoSynthesis = new(1, 0, 1, 1, 0, 0);

    internal static SynthesisedDrops SynthesisedDropBonus(Player player, SpawnedMonster m)
    {
        // Every kill passes here: outside a map or for an ordinary monster, one lookup each and no stat names.
        if (MapModsOf(player) is not { } mods || !IsSynthesised(m)) return NoSynthesis;
        int fractured = SynthesisedStat(mods, m, "fractured_item_drop_chance_+%");
        return new(1 + SynthesisedStat(mods, m, "dropped_item_quantity_+%") / 10000d,
            SynthesisedStat(mods, m, "dropped_item_rarity_+%") / 100,
            1 + SynthesisedStat(mods, m, "unique_item_drop_chance_+%") / 100d,
            1 + SynthesisedStat(mods, m, "map_drop_chance_+%") / 100d,
            SynthesisedStat(mods, m, "items_drop_corrupted_%"),
            fractured > 0 ? SynthesisedFracturedBase * (1 + fractured / 100d) : 0);
    }

    /// <summary>Fractures each non-unique equipment drop of a synthesised monster with the mods' chance.</summary>
    internal static void SynthesisedFracture(Player player, SpawnedMonster m, List<ItemDrops.Drop> drops, double chance, Random rng)
    {
        if (chance <= 0) return;
        var rolls = RollsFor(player);
        for (int i = 0; i < drops.Count; i++)
            if (drops[i].Item is { Rarity: ItemRarity.Magic or ItemRarity.Rare } item && drops[i].Type.Class is { } cls
                && UniqueBossRareClasses.Contains(cls) && rng.NextDouble() < chance
                && CurrencyEffects.Fracture(item, rolls, rng) is { } fractured)
                drops[i] = drops[i] with { Item = fractured };
    }

    /// <summary>The experience bonus (%) of a kill: Synthesised monsters' from the map's Synthesis mods, and the map
    /// boss's "Unique Boss gives X% increased Experience".</summary>
    internal static int MapKillExperienceBonus(Player player, SpawnedMonster m)
    {
        var mods = MapModsOf(player);
        if (mods is null) return 0;
        int bonus = SynthesisedStat(mods, m, "slain_experience_+%");
        if (mods.Get(Stat.DisplayMapBossGivesExperiencePlusPct) is > 0 and var boss && IsMapBoss(player, m))
            bonus += boss;
        return bonus;
    }

    /// <summary>Synthesised monsters' additional currency, divination card and map drops.</summary>
    static IEnumerable<ItemDrops.Drop> SynthesisedExtraDrops(Player player, SpawnedMonster m, Random rng, DropWeights? weights,
        DropContext context)
    {
        var mods = MapModsOf(player);
        if (mods is null || !IsSynthesised(m)) yield break;
        var drops = DropsFor(player);
        bool rare = m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        int currencies = rare ? SynthesisedStat(mods, m, "drop_additional_currency")
            : RandomRolls.Chance(SynthesisedStat(mods, m, "additional_currency_item_drop_chance_%"), 100, rng) ? 1 : 0;
        currencies += rare ? SynthesisedStat(mods, m, "drop_additional_quality_currency")
            : RandomRolls.Chance(SynthesisedStat(mods, m, "additional_quality_currency_item_drop_chance_%"), 100, rng) ? 1 : 0;
        for (int i = 0; i < currencies; i++)
            if (drops.CurrencyDrop(m.Level, rng, weights, context) is { } currency) yield return currency;
        if (RandomRolls.Chance(SynthesisedStat(mods, m, "additional_divination_card_drop_chance_%"), 100, rng)
            && drops.Card(rng, m.Level, weights, context) is { } card) yield return card;
        if (rare && RandomRolls.Chance(SynthesisedStat(mods, m, "additional_map_drop_chance_%"), 100, rng)
            && drops.Map(m.Level, m.Rarity, Math.Max(1, MapRunOf(player)?.Area.Tier ?? 1), rng, chanceFactor: 1_000_000) is { } map)
            yield return map;
        // "Synthesised [Rare/Magic] Monsters have X% chance to drop an additional …": a rare monster's stat is a count for
        // splinters, shards and currency ("drop_additional_*"), a chance (%) for the rest.
        int Extra(string chanceName, string? countName = null) =>
            countName is not null && SynthesisedStat(mods, m, countName) is > 0 and var count ? count
            : RandomRolls.Chance(SynthesisedStat(mods, m, chanceName), 100, rng) ? 1 : 0;
        foreach (var (count, pick) in new (int, Func<ItemCatalog.BaseType, bool>)[]
        {
            (Extra("additional_currency_shard_drop_chance_%", "drop_additional_currency_shard"),
                t => t.Class == "StackableCurrency" && t.Id.EndsWith("Shard", StringComparison.Ordinal) && !t.Id.Contains("Breach", StringComparison.Ordinal)),
            (Extra("additional_breach_splinter_drop_chance_%", "drop_additional_breach_splinter"),
                t => t.Id.StartsWith("Metadata/Items/Currency/CurrencyBreach", StringComparison.Ordinal) && t.Id.EndsWith("Shard", StringComparison.Ordinal)),
            (Extra("additional_fossil_drop_chance_%"), t => t.Id.StartsWith("Metadata/Items/Currency/CurrencyDelveCrafting", StringComparison.Ordinal)),
            (Extra("additional_essence_drop_chance_%"), t => t.Id.StartsWith("Metadata/Items/Currency/CurrencyEssence", StringComparison.Ordinal)
                && !t.Id.Contains("Corrupt", StringComparison.Ordinal) && t.DropLevel <= m.Level),
            (Extra("additional_vaal_fragment_drop_chance_%"), t => t.Class == "MapFragment" && t.Id.Contains("/VaalFragment", StringComparison.Ordinal)),
        })
            for (int i = 0; i < count; i++)
                if (Stackable(player, pick, rng) is { } stack) yield return stack;
        foreach (var (count, pick, influence) in new (int, Func<ItemCatalog.BaseType, bool>, ItemInfluence)[]
        {
            (Extra("additional_jewel_drop_chance_%"), t => t.Class == "Jewel" && !t.Id.Contains("Timeless", StringComparison.Ordinal), ItemInfluence.None),
            (Extra("additional_abyss_jewel_drop_chance_%"), t => t.Class == "AbyssJewel", ItemInfluence.None),
            (Extra("additional_talisman_drop_chance_%"), t => t.Class == "Amulet" && t.Id.Contains("/Talisman", StringComparison.Ordinal), ItemInfluence.None),
            (Extra("additional_shaper_item_drop_chance_%"), t => UniqueBossRareClasses.Contains(t.Class), ItemInfluence.Shaper),
            (Extra("additional_elder_item_drop_chance_%"), t => UniqueBossRareClasses.Contains(t.Class), ItemInfluence.Elder),
        })
            for (int i = 0; i < count; i++)
                if (RareOf(player, pick, m.Level, influence, rng) is { } rolled) yield return rolled;
    }

    // One of the catalogue's supported stackable items the filter picks, a stack of one.
    static ItemDrops.Drop? Stackable(Player player, Func<ItemCatalog.BaseType, bool> pick, Random rng)
    {
        var types = ItemsFor(player).All.Where(t => t.Supported && pick(t)).ToList();
        if (types.Count == 0) return null;
        var type = types[rng.Next(types.Count)];
        return new(ItemCatalog.Create(type) with { StackSize = 1 }, type);
    }

    // A rare of a base the filter picks, legal at the monster's level, with an influence when one is given.
    static ItemDrops.Drop? RareOf(Player player, Func<ItemCatalog.BaseType, bool> pick, int level, ItemInfluence influence, Random rng)
    {
        // An influenced item is ordinary equipment: talismans (Amulets too) take no influence.
        var types = ItemsFor(player).All.Where(t => t.Supported && t.DropLevel <= level && pick(t)
            && (influence == ItemInfluence.None || !t.Id.Contains("Talisman", StringComparison.Ordinal))).ToList();
        if (types.Count == 0) return null;
        var type = types[rng.Next(types.Count)];
        var item = ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(level + 1, 1, 100), Influences = influence };
        var rolls = RollsFor(player);
        if (rolls.Pool(type, item).Count == 0) return null;
        return new(rolls.Roll(item, ItemRarity.Rare, rng) with { Identified = false }, type);
    }
}
