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
/// additional currency, divination card, map, shard, essence, Vaal fragment, jewel and Shaper/Elder item drops, increased
/// unique and map chances, fractured drops (our 1% base), pack upgrades, duplicated rares, mods to the killer and the rare
/// that stands up as an ally. The ambush chests and veiled drops roll and show but do not act: no client table names the
/// chest, and the drops roll no veiled mods.</item>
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
    sealed record PendingRevival(double At, MonsterCatalog.Variety Variety, byte Level, MonsterRarity Rarity,
        (int X, int Y) Where, MonsterModSet Mods, bool Rewards, SpawnedMonster? Corpse, uint From);

    sealed class MapExtrasState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool GroundsLaid;
        public double NextFlaskCharge = -1;
        public double NextValdoMeteor = -1;
        public MaddeningTentacles? Tentacles;
        public readonly List<PendingRevival> Rising = [];
        // Corpse ids currently executing ReviveMonster after leaving Rising, under Rising's lock.
        public readonly HashSet<uint> InFlightRevivals = [];
        public readonly HashSet<uint> Risen = [];
        // Fallen bodies a revival was queued for, under Risen's lock.
        public readonly HashSet<uint> Queued = [];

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
    // Set on the instance once every descent is over: a module reload clears MapExtras, never this.
    static readonly string BossIntroOver = Quests.InstanceFlag("MapBossIntroOver");

    static void BossIntroGrace(Player player, MapExtrasState state, double now)
    {
        // Only an area whose own boss descends looks at its monsters, and only until the intro is over.
        state.HasIntroBoss ??= Packs.For(player.Layout.Id)?.Bosses
            .Any(row => Monsters.Find(row.ToString())?.Id is { } id && DescendingBosses.Contains(id)) == true;
        if (state.HasIntroBoss != true || state.IntroOver) return;
        if (player.Instance.HasState(BossIntroOver)) { state.IntroOver = true; return; }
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
        if (state.IntroOver) player.Instance.SetState(BossIntroOver);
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
            if (mods.Get(Stat.MapSupporterCometSpawnDaemon) > 0) StepValdoMeteor(player, state, now);
            if (mods.Get(Stat.MapSupporterMaddeningTentacleDaemonSpawn) > 0)
                await (state.Tentacles ??= new()).Step(player, now);
            if (!state.GroundsLaid)
            {
                state.GroundsLaid = true;
                await LayMapGroundPatches(player, mods);
            }
            // Kills add to these lists outside the gate (MapRestlessDead, MapSynthesisKill): take the due ones under their lock.
            if (state.Rising.Count > 0)
            {
                List<PendingRevival> due;
                lock (state.Rising)
                {
                    due = [.. state.Rising.Where(r => now >= r.At)];
                    state.Rising.RemoveAll(r => now >= r.At);
                    foreach (var r in due)
                        if (r.From != 0) state.InFlightRevivals.Add(r.From);
                }
                foreach (var r in due)
                {
                    try
                    {
                        uint revived = await ReviveMonster(player, r.Variety, r.Level, r.Rarity, r.Where, r.Mods,
                            MonsterModSet.None, r.Rewards ? null : (_, risen) => risen.NoRewards = true,
                            r.Corpse, from: r.From);
                        if (revived != 0 && r.Corpse is { } corpse)
                            await CampaignBossHelpers.RetireMonsters(player, [corpse.ObjectId]);
                    }
                    finally
                    {
                        if (r.From != 0)
                            lock (state.Rising) state.InFlightRevivals.Remove(r.From);
                    }
                }
            }
            if (state.Allies.Count > 0)
            {
                List<(MonsterCatalog.Variety Variety, byte Level, (int X, int Y) Where, MonsterModSet Mods)> allies;
                lock (state.Allies) { allies = [.. state.Allies]; state.Allies.Clear(); }
                foreach (var ally in allies)
                {
                    // Already risen: MakeMonsterAlly does not reach one that waits buried.
                    uint id = await ReviveMonster(player, ally.Variety, ally.Level, MonsterRarity.Rare, ally.Where,
                        ally.Mods, MonsterModSet.None,
                        onRevived: (_, risen) => risen.NoRewards = true, unrisen: false);
                    if (id != 0) await MakeMonsterAlly(player, id, SynthesisAllySeconds);
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    static void StepValdoMeteor(Player player, MapExtrasState state, double now)
    {
        // shortcut: the Valdo scheduler is not exported. Use FireMeteor's native 4 s interval.
        const double interval = 4;
        if (state.NextValdoMeteor < 0) state.NextValdoMeteor = now + interval;
        if (now < state.NextValdoMeteor || MapRunOf(player) is not { } map) return;
        var targets = CampaignBossHelpers.ActivePlayers(player).Where(p => ReferenceEquals(p.Area, player.Area)
            && p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();
        if (targets.Length == 0) return;
        state.NextValdoMeteor = now + interval;
        var target = targets[AreaRng(player).Next(targets.Length)];
        QueueMapMeteor(target, now, map.Area.Level, "Metadata/Monsters/LeagueRitual/FireMeteorDaemon",
            "GSRitualMeteorImpact", "Valdo meteor");
    }

    // The ground objects laid, kept on the instance (which outlives a module reload, unlike MapExtras and HostileGrounds).
    const string GroundsKey = "MapModExtras.grounds";

    static async Task LayMapGroundPatches(Player player, MapMods mods)
    {
        var bounds = (X0: 0, Y0: 0, X1: player.Layout.GridW, Y1: player.Layout.GridH);
        var batch = PlanMapGroundPatches(player, mods, bounds, new Random(unchecked((int)player.Seed ^ 0x6a3d)));
        await ReplaceMapGroundPatches(player, GroundsKey, batch);
        if (batch.Count > 0)
            Console.WriteLine($"[gateway] {player.Layout.Id}: map ground patches: {batch.Count} of " +
                $"{string.Join("/", batch.Select(p => p.Kind.Type).Distinct())} (radius {batch[0].Radius})");
    }

    internal static async Task ReplaceMapGroundPatches(Player player, string key,
        IReadOnlyList<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats, (int X, int Y) At, double Radius)> batch)
    {
        // After a module reload the old patches still show but no longer act: take them away, then lay them again.
        if (player.Instance.ContentState.TryRemove(key, out var old))
            foreach (var text in old.Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (uint.TryParse(text, out uint stale))
                {
                    // A content-only reload leaves the game module's active grounds intact.
                    if (HostileGrounds.TryGetValue(player.Area, out var grounds) && grounds.TryRemove(stale, out _))
                        MarkHostileGroundsChanged(player.Area);
                    if (player.Area.Owned)
                        player.Area.Delta.RemoveSharedObject(stale, InstanceProtocol.RemoveObject(stale));
                    else
                        await SendWorldRemoval(player, stale, "map ground patch: reload");
                }
        var createdIds = await PlaceHostileGroundBatch(player, batch, 86400);
        if (createdIds.Count > 0)
            player.Instance.ContentState[key] = string.Join(',', createdIds);
    }

    internal static List<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats, (int X, int Y) At, double Radius)>
        PlanMapGroundPatches(Player player, MapMods mods, (int X0, int Y0, int X1, int Y1) bounds, Random rng)
    {
        int per100 = mods.Get(Stat.MapGroundEffectPatchesPer100Tiles);
        int radius = mods.Get(Stat.MapGroundEffectRadius);
        if (per100 <= 0 || radius <= 0 || player.Layout.Walkable is not { } walk) return [];
        // Every kind the map names (burning, desecrated, chilled, shocked, consecrated): a map with more than one lays them in turn.
        var kinds = new List<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats)>();
        foreach (var spec in MapGroundPatchSpecs(mods))
            if (GroundKindOf(spec.Kind) is { } kind)
                kinds.Add((kind, spec.Stats));
        if (kinds.Count == 0) return [];
        var arrival = (X: player.Layout.SpawnX, Y: player.Layout.SpawnY);
        var cells = new List<(int X, int Y)>();
        long walkable = 0;
        for (int y = bounds.Y0; y < bounds.Y1; y += 4)
            for (int x = bounds.X0; x < bounds.X1; x += 4)
                if (walk(x, y))
                {
                    walkable += 16;
                    if (Dist((x, y), arrival) > 40) cells.Add((x, y));
                }
        int count = (int)Math.Min(cells.Count, Math.Round(per100 * (walkable / 529.0) / 100));
        if (count <= 0) return [];
        var placed = new List<(int X, int Y)>();
        var batch = new List<(GroundKind Kind, IReadOnlyDictionary<uint, int> Stats, (int X, int Y) At, double Radius)>();
        for (int tries = 0; placed.Count < count && tries < count * 20; tries++)
        {
            var at = cells[rng.Next(cells.Count)];
            if (placed.Any(p => Dist(p, at) < radius * 2)) continue;
            var (kind, stats) = kinds[placed.Count % kinds.Count];
            placed.Add(at);
            batch.Add((kind, stats, at, radius));
        }
        return batch;
    }

    /// <summary>Restless dead: an undead monster that fell in a map with the stat stands up once, X seconds later.</summary>
    /// (GameEvents.Kill: whoever killed it, the player or their totem, trap, mine or minion.)
    public static void MapRestlessDead(KillContext kill)
    {
        var player = kill.Player;
        var m = kill.Monster;
        if (kill.CreditedByGravebind || MapModsOf(player) is not { } mods || m.Variety is not { } variety
            || m.TemporarilyAllied || m.Rarity == MonsterRarity.Unique) return;
        bool valdo = mods.Get(Stat.MapContainsAdditionalRevivingPacks) > 0 && MapStatMonsters.IsRevivingPackVariety(variety.Row)
            && m.Rarity is MonsterRarity.Normal or MonsterRarity.Magic;
        if (valdo && (m.NoRewards || m.CreatedAsCorpse || m.CorpseConsumed || m.Ailments.Shattered)) return;
        int seconds = valdo ? 10 : mods.Get(Stat.MapUndeadMonstersGetUpAfterXSeconds);
        if (seconds <= 0 || !valdo && !MonsterModRolls.HasVarietyTag(variety.Row, "undead")) return;
        var state = MapExtras.GetValue(player.Area, _ => new MapExtrasState());
        if (MapRevives(player.Area, m.ObjectId)) return;
        lock (state.Risen) state.Queued.Add(m.ObjectId);
        lock (state.Rising)
            state.Rising.Add(new(AreaTime(player) + seconds, variety, (byte)m.Level, m.Rarity, kill.At, m.Mods, false,
                valdo ? m : null, m.ObjectId));
    }

    /// <summary>Whether a revival has this body already (queued or taken), or raised this monster: no other one takes
    /// it.</summary>
    internal static bool MapRevives(GameArea area, uint id)
    {
        if (!MapExtras.TryGetValue(area, out var state)) return false;
        lock (state.Risen) return state.Queued.Contains(id) || state.Risen.Contains(id);
    }

    /// <summary>Whether a map revival (Valdo reviving pack, Restless Dead, or ReviveOnce) is queued or in flight
    /// for <paramref name="id"/>.</summary>
    internal static bool HasPendingMapRevival(GameArea area, uint id)
    {
        if (!MapExtras.TryGetValue(area, out var state)) return false;
        lock (state.Rising)
            return state.InFlightRevivals.Contains(id) || state.Rising.Exists(r => r.From == id);
    }

    /// <summary><see cref="MapRevives"/> as the Synthesised ally and <see cref="ReviveOnce"/> ask it in the kill's own
    /// handlers: a queued revival that gives nothing back (Restless Dead's, or a Valdo reviving pack's) does not keep
    /// the body from them, and the one that takes the body drops it. <see cref="MapRestlessDead"/>, which queues both,
    /// runs before theirs (GameModule registers it before the ally, and the Atlas module's petals come after the whole
    /// Game module), so registration order must not decide.</summary>
    static bool RevivalKeeps(GameArea area, uint id)
    {
        if (!MapExtras.TryGetValue(area, out var state)) return false;
        lock (state.Rising)
            if (state.Rising.Exists(r => r.From == id && !r.Rewards)) return false;
        return MapRevives(area, id);
    }

    /// <summary>The body a revival took (0 when none is kept) and the monster it raised: no other revival takes
    /// either. <see cref="ReviveMonster"/> marks its own.</summary>
    internal static void MarkRaised(GameArea area, uint bodyId, uint raisedId)
    {
        var state = MapExtras.GetValue(area, _ => new MapExtrasState());
        lock (state.Risen)
        {
            if (bodyId != 0) state.Risen.Add(bodyId);
            state.Risen.Add(raisedId);
        }
    }

    /// <summary>How long a monster that an effect revives lies before it stands up (ESTIMATED).</summary>
    const double ReviveOnceSeconds = 1;

    /// <summary>The fallen monster stands up once more with its modifiers and gives its rewards again, when
    /// <paramref name="pays"/> agrees. One that stood up before does not (and is not asked for).</summary>
    public static void ReviveOnce(KillContext kill, Func<bool> pays)
    {
        var m = kill.Monster;
        if (m.Variety is not { } variety) return;
        var state = MapExtras.GetValue(kill.Player.Area, _ => new MapExtrasState());
        if (RevivalKeeps(kill.Player.Area, m.ObjectId)) return;
        if (!pays()) return;
        lock (state.Risen) state.Queued.Add(m.ObjectId);
        lock (state.Rising)
        {
            state.Rising.RemoveAll(r => r.From == m.ObjectId);
            state.Rising.Add(new(AreaTime(kill.Player) + ReviveOnceSeconds, variety, (byte)m.Level, m.Rarity, kill.At,
                m.Mods, true, null, m.ObjectId));
        }
    }

    // "Monsters' Melee Attacks apply random Hexes on Hit" (Maelstrom of Chaos): the curses the maps' own player hexes use,
    // at gem level 20, each for its skill's duration (5 s when it names none).
    static readonly (string Effect, uint Flag, ushort Buff)[] RandomHexes =
    [
        ("Vulnerability", Stat.YouAreCursedWithVulnerability, 79), ("TemporalChains", Stat.YouAreCursedWithTemporalChains, 69),
        ("ElementalWeakness", Stat.YouAreCursedWithElementalWeakness, 70), ("Flammability", Stat.YouAreCursedWithFlammability, 71),
        ("Frostbite", Stat.YouAreCursedWithFrostbite, 72), ("Conductivity", Stat.YouAreCursedWithConductivity, 73),
        ("Despair", Stat.YouAreCursedWithDespair, 1016),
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
        stats[hex.Flag] = 1;
        double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var ms ? ms / 1000d : 5;
        await AddPlayerDebuff(player, hex.Buff, caster, stats, seconds);
    }

    // --- Synthesis ---

    static IReadOnlyList<(ModCatalog.Mod Mod, int Weight, int Min, int Max)> synthesisLocal = [], synthesisGlobal = [];

    internal static void LoadSynthesisPool()
    {
        var mods = Program.Items.Mods;
        synthesisLocal = [.. mods.All.Where(m => m.Domain == 18).Select(m =>
            (m, Math.Max(1, m.SpawnWeights.FirstOrDefault().Weight), m.Level, m.MaxLevel))];
        var global = new List<(ModCatalog.Mod, int, int, int)>();
        foreach (var row in ClientTables.TableOrEmpty("SynthesisGlobalMods"))
            if (row.IntOrNull("ModsKey") is int key && mods.Row(key) is { Domain: 19 } mod && row.Int("Weight") is > 0 and var weight)
                global.Add((mod, weight, row.Int("MinLevel"), row.Int("MaxLevel")));
        synthesisGlobal = global;
    }

    /// <summary>Rolls the map's local and global Synthesis modifiers from the same seed used for display.</summary>
    public static void AddSynthesisExtraMods(Dictionary<uint, int> stats, int areaLevel, uint seed)
    {
        var rng = new Random(unchecked((int)seed ^ 0x5717));
        Roll(synthesisLocal, stats.GetValueOrDefault(Stat.MapAddsXExtraSynthesisMods));
        Roll(synthesisGlobal, stats.GetValueOrDefault(Stat.MapAddsXExtraSynthesisSpecialMods));

        void Roll(IReadOnlyList<(ModCatalog.Mod Mod, int Weight, int Min, int Max)> source, int count)
        {
            if (count <= 0) return;
            var pool = source.Where(p => areaLevel >= p.Min && areaLevel <= p.Max).ToList();
            for (int n = 0; n < count && pool.Count > 0; n++)
            {
                int roll = rng.Next(pool.Sum(p => p.Weight)), i = 0;
                while (roll >= pool[i].Weight) roll -= pool[i++].Weight;
                var mod = pool[i].Mod;
                pool.RemoveAt(i);
                if (source == synthesisLocal) pool.RemoveAll(p => mod.Families.Intersect(p.Mod.Families).Any());
                var affix = mod.Roll(ModSection.Implicit, rng);
                for (int j = 0; j < mod.Stats.Count; j++)
                {
                    uint key = mod.Stats[j].Id;
                    stats[key] = stats.GetValueOrDefault(key) + affix.Values[j];
                }
            }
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
            && RandomRolls.Chance(SynthesisedStat(mods, m, GivesModsToKiller), 100, Random.Shared) && m.Mods.Affixes.Any())
            player.StolenMods.Steal(m.Mods, ItemsFor(player).Mods, AreaTime(player), 20);
        if (!RevivalKeeps(player.Area, m.ObjectId)
            && RandomRolls.Chance(SynthesisedStat(mods, m, ResurrectAsAlly), 100, Random.Shared)
            && m.Variety is { } variety)
        {
            var state = MapExtras.GetValue(player.Area, _ => new MapExtrasState());
            // The ally takes this body (MapRevives): nothing else stands it up a second time.
            lock (state.Risen) state.Queued.Add(m.ObjectId);
            lock (state.Rising) state.Rising.RemoveAll(r => r.From == m.ObjectId);
            lock (state.Allies) state.Allies.Add((variety, (byte)m.Level, kill.At, m.Mods));
        }
    }

    /// <summary>The population's Synthesised packs (all members tagged synthesised_monster) under the map's Synthesis mods:
    /// a pack upgraded to magic or to a rare pack, an additional rare in a rare pack, and X Synthesised rares duplicated
    /// beside themselves.</summary>
    public static List<AreaPopulation.Spawn> MapSynthesisPacks(List<AreaPopulation.Spawn> spawns, MapMods? mods, uint seed,
        Func<int, int, bool> walkable)
    {
        int Get(uint key) => mods?.Get(key) ?? 0;
        int toMagic = Get(Stat.MapUpgradeSynthesisedPackToMagicPctChance), toRare = Get(Stat.MapUpgradeSynthesisedPackToRarePctChance);
        int extraRare = Get(Stat.MapAdditionalRareInSynthesisedRarePackPctChance), duplicate = Get(Stat.MapDuplicateXSynthesisedRareMonsters);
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

    // A map_synthesised_{,magic_,rare_}monster_X stat by the monster's rarity (0: the rarity has none).
    readonly record struct SynthesisedStatKeys(uint Normal, uint Magic, uint Rare);
    static readonly SynthesisedStatKeys GivesModsToKiller = new(0, 0, Stat.MapSynthesisedRareMonsterGivesModsToKillerChancePct),
        ResurrectAsAlly = new(0, 0, Stat.MapSynthesisedRareMonsterResurrectAsAllyChancePct),
        FracturedChance = new(Stat.MapSynthesisedMonsterFracturedItemDropChancePlusPct,
            Stat.MapSynthesisedMagicMonsterFracturedItemDropChancePlusPct, Stat.MapSynthesisedRareMonsterFracturedItemDropChancePlusPct),
        DroppedQuantity = new(Stat.MapSynthesisedMonsterDroppedItemQuantityPlusPct,
            Stat.MapSynthesisedMagicMonsterDroppedItemQuantityPlusPct, Stat.MapSynthesisedRareMonsterDroppedItemQuantityPlusPct),
        DroppedRarity = new(Stat.MapSynthesisedMonsterDroppedItemRarityPlusPct,
            Stat.MapSynthesisedMagicMonsterDroppedItemRarityPlusPct, Stat.MapSynthesisedRareMonsterDroppedItemRarityPlusPct),
        UniqueChance = new(Stat.MapSynthesisedMonsterUniqueItemDropChancePlusPct,
            Stat.MapSynthesisedMagicMonsterUniqueItemDropChancePlusPct, Stat.MapSynthesisedRareMonsterUniqueItemDropChancePlusPct),
        MapChance = new(Stat.MapSynthesisedMonsterMapDropChancePlusPct,
            Stat.MapSynthesisedMagicMonsterMapDropChancePlusPct, Stat.MapSynthesisedRareMonsterMapDropChancePlusPct),
        DropCorrupted = new(Stat.MapSynthesisedMonsterItemsDropCorruptedPct,
            Stat.MapSynthesisedMagicMonsterItemsDropCorruptedPct, Stat.MapSynthesisedRareMonsterItemsDropCorruptedPct),
        SlainExperience = new(Stat.MapSynthesisedMonsterSlainExperiencePlusPct,
            Stat.MapSynthesisedMagicMonsterSlainExperiencePlusPct, Stat.MapSynthesisedRareMonsterSlainExperiencePlusPct);

    // Synthesised monsters' extra drops (SynthesisedExtraDrops).
    static readonly SynthesisedStatKeys
        K_additional_currency_item_drop_chance = new(Stat.MapSynthesisedMonsterAdditionalCurrencyItemDropChancePct, Stat.MapSynthesisedMagicMonsterAdditionalCurrencyItemDropChancePct, Stat.MapSynthesisedRareMonsterAdditionalCurrencyItemDropChancePct),
        K_additional_currency_shard_drop_chance = new(Stat.MapSynthesisedMonsterAdditionalCurrencyShardDropChancePct, Stat.MapSynthesisedMagicMonsterAdditionalCurrencyShardDropChancePct, Stat.MapSynthesisedRareMonsterAdditionalCurrencyShardDropChancePct),
        K_additional_divination_card_drop_chance = new(Stat.MapSynthesisedMonsterAdditionalDivinationCardDropChancePct, Stat.MapSynthesisedMagicMonsterAdditionalDivinationCardDropChancePct, Stat.MapSynthesisedRareMonsterAdditionalDivinationCardDropChancePct),
        K_additional_elder_item_drop_chance = new(Stat.MapSynthesisedMonsterAdditionalElderItemDropChancePct, Stat.MapSynthesisedMagicMonsterAdditionalElderItemDropChancePct, Stat.MapSynthesisedRareMonsterAdditionalElderItemDropChancePct),
        K_additional_essence_drop_chance = new(0, 0, Stat.MapSynthesisedRareMonsterAdditionalEssenceDropChancePct),
        K_additional_jewel_drop_chance = new(0, 0, Stat.MapSynthesisedRareMonsterAdditionalJewelDropChancePct),
        K_additional_map_drop_chance = new(0, 0, Stat.MapSynthesisedRareMonsterAdditionalMapDropChancePct),
        K_additional_quality_currency_item_drop_chance = new(Stat.MapSynthesisedMonsterAdditionalQualityCurrencyItemDropChancePct, Stat.MapSynthesisedMagicMonsterAdditionalQualityCurrencyItemDropChancePct, Stat.MapSynthesisedRareMonsterAdditionalQualityCurrencyItemDropChancePct),
        K_additional_shaper_item_drop_chance = new(Stat.MapSynthesisedMonsterAdditionalShaperItemDropChancePct, Stat.MapSynthesisedMagicMonsterAdditionalShaperItemDropChancePct, Stat.MapSynthesisedRareMonsterAdditionalShaperItemDropChancePct),
        K_additional_vaal_fragment_drop_chance = new(0, 0, Stat.MapSynthesisedRareMonsterAdditionalVaalFragmentDropChancePct),
        K_drop_additional_currency = new(0, Stat.MapSynthesisedMagicMonsterDropAdditionalCurrency, Stat.MapSynthesisedRareMonsterDropAdditionalCurrency),
        K_drop_additional_currency_shard = new(0, Stat.MapSynthesisedMagicMonsterDropAdditionalCurrencyShard, Stat.MapSynthesisedRareMonsterDropAdditionalCurrencyShard),
        K_drop_additional_quality_currency = new(0, Stat.MapSynthesisedMagicMonsterDropAdditionalQualityCurrency, Stat.MapSynthesisedRareMonsterDropAdditionalQualityCurrency);

    // The map's value of the stat for this monster's rarity; 0 when the monster is not synthesised.
    static int SynthesisedStat(MapMods? mods, SpawnedMonster m, SynthesisedStatKeys keys)
    {
        if (mods is null || !IsSynthesised(m)) return 0;
        uint key = m.Rarity switch { MonsterRarity.Rare or MonsterRarity.Unique => keys.Rare, MonsterRarity.Magic => keys.Magic, _ => keys.Normal };
        return key == 0 ? 0 : mods.Get(key);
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
        int fractured = SynthesisedStat(mods, m, FracturedChance);
        return new(1 + SynthesisedStat(mods, m, DroppedQuantity) / 10000d,
            SynthesisedStat(mods, m, DroppedRarity) / 100,
            1 + SynthesisedStat(mods, m, UniqueChance) / 100d,
            1 + SynthesisedStat(mods, m, MapChance) / 100d,
            SynthesisedStat(mods, m, DropCorrupted),
            fractured > 0 ? SynthesisedFracturedBase * (1 + fractured / 100d) : 0);
    }

    /// <summary>Fractures each non-unique equipment drop of a synthesised monster with the mods' chance.</summary>
    internal static void SynthesisedFracture(Player player, SpawnedMonster m, List<ItemDrops.Drop> drops, double chance, Random rng)
    {
        if (chance <= 0) return;
        for (int i = 0; i < drops.Count; i++)
            if (drops[i].Item is { Rarity: ItemRarity.Magic or ItemRarity.Rare } item && drops[i].Type.Class is { } cls
                && UniqueBossRareClasses.Contains(cls) && rng.NextDouble() < chance
                && ItemRolls.FractureDropped(item, drops[i].Type, rng) is { } fractured)
                drops[i] = drops[i] with { Item = fractured };
    }

    /// <summary>The experience bonus (%) of a kill: Synthesised monsters' from the map's Synthesis mods, and the map
    /// boss's "Unique Boss gives X% increased Experience".</summary>
    internal static int MapKillExperienceBonus(Player player, SpawnedMonster m)
    {
        var mods = MapModsOf(player);
        if (mods is null) return 0;
        int bonus = SynthesisedStat(mods, m, SlainExperience);
        if (mods.Get(Stat.DisplayMapBossGivesExperiencePlusPct) is > 0 and var boss && IsMapBoss(player, m))
            bonus += boss;
        return bonus;
    }

    static readonly string[] QualityCurrencyIds =
    [
        "Metadata/Items/Currency/CurrencyWeaponQuality",
        "Metadata/Items/Currency/CurrencyArmourQuality",
        "Metadata/Items/Currency/CurrencyFlaskQuality",
        "Metadata/Items/Currency/CurrencyGemQuality",
    ];

    // No Breach Splinters (3.27), Fossils (3.28), Talismans or Abyss Jewels (3.29): other content no longer gives them, and
    // the client's synthesised map mods for them have no spawn weight.
    static readonly (SynthesisedStatKeys Chance, Func<ItemCatalog.BaseType, bool> Pick)[] SynthesisedStackableDrops =
    [
        (K_additional_essence_drop_chance, EssenceBases.Droppable),
        (K_additional_vaal_fragment_drop_chance,
            t => t.Class == "MapFragment" && t.Id.StartsWith("Metadata/Items/MapFragments/CurrencyVaalFragment1_", StringComparison.Ordinal)),
    ];

    static readonly (SynthesisedStatKeys Chance, Func<ItemCatalog.BaseType, bool> Pick, ItemInfluence Influence)[] SynthesisedRareDrops =
    [
        (K_additional_jewel_drop_chance,
            t => t.Id is "Metadata/Items/Jewels/JewelStr" or "Metadata/Items/Jewels/JewelDex" or "Metadata/Items/Jewels/JewelInt",
            ItemInfluence.None),
        (K_additional_shaper_item_drop_chance, t => UniqueBossRareClasses.Contains(t.Class), ItemInfluence.Shaper),
        (K_additional_elder_item_drop_chance, t => UniqueBossRareClasses.Contains(t.Class), ItemInfluence.Elder),
    ];

    /// <summary>Synthesised monsters' additional currency, divination card and map drops.</summary>
    static IEnumerable<ItemDrops.Drop> SynthesisedExtraDrops(Player player, SpawnedMonster m, Random rng, DropWeights? weights,
        DropContext context)
    {
        var mods = MapModsOf(player);
        if (mods is null || !IsSynthesised(m)) yield break;
        var drops = DropsFor(player);
        bool rare = m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        // "Synthesised [Rare/Magic] Monsters have X% chance to drop an additional …" / "drop an additional …":
        // sum both guaranteed count and percent chance uniformly across rarities.
        int Extra(SynthesisedStatKeys chanceName, SynthesisedStatKeys? countName = null) =>
            (countName is { } countKeys ? Math.Max(0, SynthesisedStat(mods, m, countKeys)) : 0)
            + (RandomRolls.Chance(SynthesisedStat(mods, m, chanceName), 100, rng) ? 1 : 0);
        int currencies = Extra(K_additional_currency_item_drop_chance, K_drop_additional_currency);
        for (int i = 0; i < currencies; i++)
            if (drops.CurrencyDrop(m.Level, rng, weights, context) is { } currency) yield return currency;
        int qualityCurrencies = Extra(K_additional_quality_currency_item_drop_chance, K_drop_additional_quality_currency);
        for (int i = 0; i < qualityCurrencies; i++)
            if (QualityCurrency(player, m.Level, rng) is { } quality) yield return quality;
        if (RandomRolls.Chance(SynthesisedStat(mods, m, K_additional_divination_card_drop_chance), 100, rng)
            && drops.Card(rng, m.Level, weights, context) is { } card) yield return card;
        if (rare && RandomRolls.Chance(SynthesisedStat(mods, m, K_additional_map_drop_chance), 100, rng)
            && drops.Map(mods, MapInfluence.MapRollFor(player), m.Level, m.Rarity, Math.Max(1, MapRunOf(player)?.Area.Tier ?? 1), rng, chanceFactor: 1_000_000) is { } map)
            yield return map;
        int shards = Extra(K_additional_currency_shard_drop_chance, K_drop_additional_currency_shard);
        for (int i = 0; i < shards; i++)
            if (CurrencyShard(player, m.Level, rng) is { } shard) yield return shard;
        foreach (var (chanceKey, pick) in SynthesisedStackableDrops)
        {
            int count = Extra(chanceKey);
            for (int i = 0; i < count; i++)
                if (Stackable(player, pick, m.Level, rng) is { } stack) yield return stack;
        }
        foreach (var (chanceKey, pick, influence) in SynthesisedRareDrops)
        {
            int count = Extra(chanceKey);
            for (int i = 0; i < count; i++)
                if (RareOf(player, pick, m.Level, influence, rng) is { } rolled) yield return rolled;
        }
    }

    // One of the four standard quality currencies weighted by DropDataProvider.CurrencyWeights, a stack of one.
    static ItemDrops.Drop? QualityCurrency(Player player, int level, Random rng)
    {
        var catalog = ItemsFor(player);
        var weights = DropDataProvider.Default.Current.CurrencyWeights;
        double WeightOf(ItemCatalog.BaseType t) =>
            weights.TryGetValue(t.Id, out var row) && row.Enabled && row.Weight > 0 ? row.Weight : 1.0;
        double total = 0;
        for (int i = 0; i < QualityCurrencyIds.Length; i++)
            if (catalog.ById(QualityCurrencyIds[i]) is { Supported: true } t && t.DropLevel <= level)
                total += WeightOf(t);
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        for (int i = 0; i < QualityCurrencyIds.Length; i++)
        {
            if (catalog.ById(QualityCurrencyIds[i]) is not { Supported: true } t || t.DropLevel > level) continue;
            double wt = WeightOf(t);
            if (pick < wt) return new(ItemCatalog.Create(t) with { StackSize = 1 }, t);
            pick -= wt;
        }
        return null;
    }

    // One of the active 3.29 currency shards (HarbingerCatalog.Shards, weighted), a stack of one.
    static ItemDrops.Drop? CurrencyShard(Player player, int level, Random rng)
    {
        var catalog = ItemsFor(player);
        var shards = HarbingerCatalog.Shards;
        double total = 0;
        for (int i = 0; i < shards.Count; i++)
            if (catalog.ById(shards[i].Id) is { Supported: true } t && t.DropLevel <= level && shards[i].Weight > 0)
                total += shards[i].Weight;
        if (total <= 0) return null;
        double pick = rng.NextDouble() * total;
        for (int i = 0; i < shards.Count; i++)
        {
            if (catalog.ById(shards[i].Id) is not { Supported: true } t || t.DropLevel > level || shards[i].Weight <= 0) continue;
            if (pick < shards[i].Weight) return new(ItemCatalog.Create(t) with { StackSize = 1 }, t);
            pick -= shards[i].Weight;
        }
        return null;
    }

    // One of the catalogue's supported stackable items the filter picks, legal at the monster's level, a stack of one.
    static ItemDrops.Drop? Stackable(Player player, Func<ItemCatalog.BaseType, bool> pick, int level, Random rng)
    {
        var types = ItemsFor(player).All.Where(t => t.Supported && t.DropLevel <= level && pick(t)).ToList();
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
