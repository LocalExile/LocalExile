using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The buffs an Allflame encounter's opener gets (the wiki: "until the character dies or leaves the area"; a
/// re-entry grants none again, as the chest stays opened): Craiceann's Call (Coral Nest, BuffDefinitions 2735, stat 23062:
/// a rare or unique kill brings a DeepwaterCrabBuffPack), Sailor's Lantern (Brinerot Plunder, 2733, stat 23047: a kill's
/// gold has a chance to be duplicated) and a Possession (Cursed Treasure: a random Grip, the Game module's
/// <see cref="MapTorment.PossessPlayer"/>). The chances are world.db's <c>deepwater_craiceann_chance</c> and
/// <c>deepwater_sailors_lantern_chance</c> (G); the data's CancelOnDeath is 0, so ending them at death is the server's (G).
/// Per kill and per stat build: nothing but a counter read while nobody holds one, else one table lookup.</summary>
internal static class DeepwaterBuffs
{
    public const ushort CraiceannsCall = 2735, SailorsLantern = 2733;
    const uint CraiceannStat = Stat.ChancePctToSpawnCrabPackOnKillVsRareOrUnique, SailorStat = Stat.PctChanceToDuplicateDroppedGold;
    const string CrabPack = "DeepwaterCrabBuffPack";

    sealed class Held
    {
        /// <summary>The buff instances, 0 when not held.</summary>
        public ushort Craiceann, Sailor;
        public readonly Dictionary<int, (ushort Instance, DeepwaterAltars.Blessing Blessing)> Offerings = [];
        /// <summary>Where a crab pack is due (the corpses), spawned on the next tick, off the kill path.</summary>
        public readonly List<(int X, int Y)> Crabs = [];
    }

    static readonly ConditionalWeakTable<Player, Held> Holders = new();
    // How many buffs are held on the server: the per-kill and per-stat-build hooks return at once while none is.
    static int _held;

    internal static void ClearCache()
    {
        Holders.Clear();
        Volatile.Write(ref _held, 0);
    }

    static int Setting(string key) => DeepwaterLoot.Setting(key);

    /// <summary>An encounter's opener gets its buff (under the encounter gate, once per chest).</summary>
    public static async Task Grant(IModuleContext module, Player player, DeepwaterEncounters.EncounterKind kind)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (kind == DeepwaterEncounters.EncounterKind.CursedTreasure)
        {
            // Until death or leaving the area (G: no duration in the data; the Game module removes it at life 0 and on leaving).
            int? row = MapTorment.PossessPlayer(player, null, double.PositiveInfinity);
            module.Log($"{CharacterName(player)}: Cursed Treasure possession {(row is int r ? $"by spirit row {r}" : "not given (none fits or already held)")}");
            return;
        }
        bool coral = kind == DeepwaterEncounters.EncounterKind.CoralNest;
        var held = Holders.GetValue(player, _ => new());
        ushort buff;
        lock (held)
        {
            if ((coral ? held.Craiceann : held.Sailor) != 0) return;
            buff = player.NextBuff++;
            if (buff == 0) buff = player.NextBuff++;
            if (coral) held.Craiceann = buff; else held.Sailor = buff;
            Interlocked.Increment(ref _held);
        }
        string name = coral ? "Craiceann's Call" : "Sailor's Lantern";
        await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.AddBuff(player.Id, buff, coral ? CraiceannsCall : SailorsLantern),
            $"0x01c1 {name} ({kind} opened)");
        module.Log($"{CharacterName(player)}: {name} granted");
        await SendStats(player, name);
    }

    public static async Task GrantOffering(Player player, DeepwaterAltars.Blessing blessing)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var held = Holders.GetValue(player, _ => new());
        ushort instance, previous = 0;
        lock (held)
        {
            if (held.Offerings.TryGetValue(blessing.Family, out var current))
            {
                if (current.Blessing.Empowered || !blessing.Empowered) return;
                previous = current.Instance;
            }
            else Interlocked.Increment(ref _held);
            instance = player.NextBuff++;
            if (instance == 0) instance = player.NextBuff++;
            held.Offerings[blessing.Family] = (instance, blessing);
        }
        if (previous != 0)
            await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.RemoveBuff(player.Id, previous), "0x01c2 replace a Blessing of the Deep");
        await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.AddBuff(player.Id, instance, blessing.Row,
            values: blessing.Values.Select(value => unchecked((uint)value)).ToArray()), "0x01c1 Blessing of the Deep");
        await SendStats(player, "Blessing of the Deep");
    }

    public static ItemDrops.Drop ConvertOffering(Player player, ItemDrops.Drop drop, Random random)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(player, out var held)) return drop;
        lock (held)
        {
            foreach (var offering in held.Offerings.Values)
            {
                var converted = DeepwaterAltars.Convert(ItemsFor(player), offering.Blessing, drop, random);
                if (converted.Type.Id != drop.Type.Id) return converted;
            }
        }
        return drop;
    }

    public static IReadOnlyList<ItemDrops.Drop> ConvertOfferingDrops(Player player, IReadOnlyList<ItemDrops.Drop> drops, Random random)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(player, out var held)) return drops;
        lock (held)
            if (held.Offerings.Count == 0) return drops;
        List<ItemDrops.Drop>? changed = null;
        for (int i = 0; i < drops.Count; i++)
        {
            var converted = ConvertOffering(player, drops[i], random);
            if (ReferenceEquals(converted, drops[i])) continue;
            changed ??= [.. drops];
            changed[i] = converted;
        }
        if (changed is null) return drops;
        return ItemDrops.Stacked(changed);
    }

    public static async Task EndOfferings(Player player)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(player, out var held)) return;
        ushort[] ended;
        lock (held)
        {
            if (held.Offerings.Count == 0) return;
            ended = [.. held.Offerings.Values.Select(value => value.Instance)];
            held.Offerings.Clear();
            Interlocked.Add(ref _held, -ended.Length);
        }
        if (player.Closed || player.LeavingArea) return;
        foreach (ushort instance in ended)
            await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.RemoveBuff(player.Id, instance), "0x01c2 Blessing of the Deep ends");
        await SendStats(player, "Blessing of the Deep ends");
    }

    /// <summary>Each tick: at life 0 the buffs end; otherwise spawn any queued crab packs.</summary>
    public static async Task Tick(IModuleContext module, Player player)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(player, out var held) || player.Closed || player.LeavingArea) return;
        if (player.PlayerLife == 0)
        {
            var ended = Take(held);
            if (ended.Count == 0) return;
            foreach (ushort buff in ended)
                await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.RemoveBuff(player.Id, buff), "0x01c2 Allflame encounter buff ends (died)");
            module.Log($"{CharacterName(player)}: Allflame encounter buffs end (died)");
            await SendStats(player, "died");
            return;
        }
        (int X, int Y)[] crabs;
        lock (held)
        {
            crabs = held.Crabs.Count == 0 ? [] : [.. held.Crabs];
            held.Crabs.Clear();
        }
        foreach (var at in crabs) await SpawnCrabs(module, player, at);
    }

    /// <summary>The player left the area: its buffs went with it (the next area does not show them again).</summary>
    public static void Forget(Player player)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(player, out var held)) return;
        Take(held);
        Holders.Remove(player);
    }

    static List<ushort> Take(Held held)
    {
        var ended = new List<ushort>(2);
        lock (held)
        {
            if (held.Craiceann != 0) ended.Add(held.Craiceann);
            if (held.Sailor != 0) ended.Add(held.Sailor);
            ended.AddRange(held.Offerings.Values.Select(value => value.Instance));
            held.Offerings.Clear();
            held.Craiceann = held.Sailor = 0;
            held.Crabs.Clear();
        }
        if (ended.Count > 0) Interlocked.Add(ref _held, -ended.Count);
        return ended;
    }

    /// <summary>PlayerStatSources: the held buffs' stats (the chances), so the sheet shows them.</summary>
    public static Dictionary<uint, int> PlayerStats(Player player, Dictionary<uint, int> sources)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(player, out var held)) return sources;
        if (held.Craiceann != 0) sources[CraiceannStat] = sources.GetValueOrDefault(CraiceannStat) + Setting("deepwater_craiceann_chance");
        if (held.Sailor != 0) sources[SailorStat] = sources.GetValueOrDefault(SailorStat) + Setting("deepwater_sailors_lantern_chance");
        lock (held)
            foreach (var offering in held.Offerings.Values)
                foreach (var (key, value) in offering.Blessing.Stats)
                {
                    // This native buff uses the generic monster block key; the player stat build reads AdditionalBlockPct.
                    uint stat = key == Stat.MonsterBaseBlockPct ? Stat.AdditionalBlockPct : key;
                    sources[stat] = sources.GetValueOrDefault(stat) + value;
                }
        return sources;
    }

    /// <summary>GameEvents.MonsterKilled: a rare or unique killed by a Craiceann's Call holder queues a crab pack at the
    /// corpse (at <c>deepwater_craiceann_chance</c> percent, G 100).</summary>
    public static Task Killed(MonsterKill kill)
    {
        if (kill.Monster.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique) || Volatile.Read(ref _held) == 0
            || !Holders.TryGetValue(kill.Player, out var held) || held.Craiceann == 0) return Task.CompletedTask;
        if (AreaRng(kill.Player).Next(100) < Setting("deepwater_craiceann_chance"))
            lock (held) if (held.Craiceann != 0) held.Crabs.Add((kill.Monster.X, kill.Monster.Y));
        return Task.CompletedTask;
    }

    /// <summary>GameEvents.Drops: a Sailor's Lantern holder's kill drops twice the gold at
    /// <c>deepwater_sailors_lantern_chance</c> percent (G 25; "Gold dropped from slain enemies has a chance to be duplicated").</summary>
    public static void Drops(IModuleContext module, DropRoll roll)
    {
        if (Volatile.Read(ref _held) == 0 || !Holders.TryGetValue(roll.Player, out var held)) return;
        lock (held)
            if (held.Offerings.Count > 0)
                roll.Changes.Add((drop, random) => [ConvertOffering(roll.Player, drop, random)]);
        if (held.Sailor == 0) return;
        if (AreaRng(roll.Player).Next(100) >= Setting("deepwater_sailors_lantern_chance")) return;
        roll.Gold *= 2;
        module.Log($"{CharacterName(roll.Player)}: Sailor's Lantern duplicates the gold of {roll.Monster.Name}");
    }

    // MonsterPacks 3160 (3-8 of CoconutCrabEncounter / NimbleCrabEncounter) at the corpse: normal, the area level,
    // aggressive (G: the data names only the pack), each emerging (the crabs' emerge_01: DeepwaterEntrances).
    static async Task SpawnCrabs(IModuleContext module, Player player, (int X, int Y) at)
    {
        if (Packs.Find(CrabPack) is not { } pack) return;
        var layout = player.Layout;
        var members = AreaPopulation.AtPacks([(pack, at.X, at.Y, MonsterRarity.Normal)], (x, y) => layout.WalkableFor(x, y, 1),
            v => Monsters.Find(v.ToString()) is { Supported: true }, AreaRng(player).Next());
        byte level = (byte)DeepwaterEncounters.AreaLevel(player);
        int spawned = 0;
        foreach (var m in members)
        {
            if (player.Closed || player.LeavingArea) break;
            if (Monsters.Find(m.Variety.ToString()) is not { Supported: true } variety) continue;
            var entrance = DeepwaterEntrances.Of(variety);
            uint id = await SpawnMonster(player, variety, level, m.Rarity, m.X, m.Y, log: false,
                unrisen: DeepwaterEntrances.Unrisen(entrance), alone: false, shape: DeepwaterEntrances.Shape(entrance),
                owned: (_, monster) => monster.Aggro = true);
            if (id == 0) continue;
            spawned++;
            await DeepwaterEntrances.Play(player, id, entrance);
        }
        module.Log($"{CharacterName(player)}: Craiceann's Call brings {spawned} crabs at ({at.X}, {at.Y})");
    }

    static async Task SendStats(Player player, string why)
    {
        MarkPlayerStats(player, PlayerStatStep.Sources);
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player),
            $"0x01b3 player stats (Allflame buff: {why})");
    }
}
