using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The Offerings to the Brine King: five animal altars (MiscObjects 1735-1739), each with its own Blessing of
/// the Deep (the client's titles, "Offer Tsoatha's Fodder"...), and the Altar of the Deep (1781) that gives a random one
/// ("Receive a random Blessing of the Deep"). A click gives the Blessing to every player in the area (3.29.0 patch
/// notes); the same one a second time empowers it. The values are the Mods <c>DeepwaterAltar*</c> rows', and what an
/// empowered one adds is the wiki's ("Curse of the Allflame"). Guesses (G): the click costs nothing, where the altars
/// stand and how often (world.db <c>deepwater_weight_altar_*</c>), the uniform pick of the Altar of the Deep, and that
/// death or leaving the area ends the Blessings (a same-instance reload keeps them). The wiki's "certain combinations" that also empower one are unknown and
/// not done.</summary>
internal static class DeepwaterAltars
{
    const string Objects = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    public const string AltarOfTheDeep = Objects + "DeepwaterSacrificeAltarUpgrade";
    /// <summary>The five offerings by their Mods row (the object is Objects + the same name), and BuffDefinitions Id.</summary>
    static readonly (string Name, string Buff)[] Offerings =
    [
        ("DeepwaterAltarFish", "deepwater_altar_fish"), ("DeepwaterAltarOctopus", "deepwater_altar_octopus"),
        ("DeepwaterAltarPufferFish", "deepwater_altar_pufferfish"), ("DeepwaterAltarCrab", "deepwater_altar_crab"),
        ("DeepwaterAltarCoral", "deepwater_altar_coral"),
    ];

    /// <summary>The altar types, the five offerings in <see cref="Offerings"/>' order.</summary>
    public static IEnumerable<string> OfferingTypes => Offerings.Select(o => Objects + o.Name);

    /// <summary>What an empowered Blessing has that its Mods row lacks (wiki; the client has no Mods row for it).</summary>
    static readonly Dictionary<uint, int> Empowered = new()
    {
        [Stat.BaseMovementVelocityPlusPct] = 15, [Stat.BaseMaximumColdDamageResistancePct] = 5,
        [Stat.GainElusiveOnKillChancePct] = 100, [Stat.ElusiveEffectPlusPct] = 30,
        [Stat.EnemiesPoisonedByYouCannotRegenLife] = 1, [Stat.AdditionalPoisonChancePctWhenInflictingPoison] = 30,
        [Stat.AdditionalMaximumAllElementalResistancesPct] = 3, [Stat.BaseAdditionalPhysicalDamageReductionPct] = 10,
        [Stat.ChanceToDealDoubleDamagePctIfHaveStunnedAnEnemyRecently] = 30, [Stat.BaseStunThresholdReductionPlusPct] = 30,
    };

    /// <summary>An empowered Blessing's conversion chance (wiki, 3.29.2: 20% from 8%; plain is the Mods row's 10).</summary>
    const int EmpoweredConversion = 20;

    /// <summary>One Blessing at one strength: its BuffDefinitions row, its stats in that row's order (the values 0x01c1
    /// sends), and the plain row's stats an empowered row leaves out, which only the server adds (the wiki's empowered
    /// effects are additional: the Pufferfish's empowered rows drop base_unaffected_by_poison).</summary>
    internal sealed record Blessing(ushort Row, (uint Stat, int Value)[] Stats)
    {
        public (uint Stat, int Value)[] Kept { get; init; } = [];
    }

    /// <summary>An offering in one ruleset: the altar's Mods row and the Blessing plain and empowered.</summary>
    internal sealed record Offering(ItemMod Mod, (uint Stat, int Value)[] AltarStats, Blessing Plain, Blessing Buffed);

    // [ruleset: 0, or 1 in Ruthless (HardMode rows, no currency conversion)][offering]; null where the tables lack it.
    static Offering?[][] Rows = [new Offering?[5], new Offering?[5]];

    public static void LoadGameData()
    {
        var mods = ClientTables.TableOrEmpty("Mods");
        var modRows = mods.Where(r => r.TextOrNull("Id")?.StartsWith("DeepwaterAltar", StringComparison.Ordinal) == true)
            .ToDictionary(r => r.Text("Id")!);
        var buffRows = ClientTables.TableOrEmpty("BuffDefinitions")
            .Where(r => r.TextOrNull("Id")?.StartsWith("deepwater_altar_", StringComparison.Ordinal) == true)
            .ToDictionary(r => r.Text("Id")!);
        uint[] conversions = [.. Conversions.Select(c => c.Stat)];
        var loaded = new[] { new Offering?[5], new Offering?[5] };
        for (int hard = 0; hard < 2; hard++)
            for (int i = 0; i < Offerings.Length; i++)
            {
                var (name, buff) = Offerings[i];
                if (!modRows.TryGetValue(name + (hard == 1 ? "Hardmode" : ""), out var mod)) continue;
                var stats = new List<(uint Stat, int Value)>();
                for (int n = 1; n <= 6; n++)
                    if (mod.IntOrNull($"StatsKey{n}") is int key) stats.Add(((uint)key + 1, mod.Int($"Stat{n}Min")));
                var values = stats.ToDictionary(s => s.Stat, s => s.Value);
                Blessing? Of(string id)
                {
                    if (!buffRows.TryGetValue(id + (hard == 1 ? "_hardmode" : ""), out var row)) return null;
                    var of = row.Ints("StatsKeys").Select(key => (uint)key + 1)
                        .Select(stat => (stat, id != buff && conversions.Contains(stat) ? EmpoweredConversion
                            : values.TryGetValue(stat, out int v) ? v : Empowered.GetValueOrDefault(stat)))
                        .ToArray();
                    return new((ushort)row.Index, of);
                }
                if (Of(buff) is not { } plain || Of(buff + "_buffed") is not { } buffed) continue;
                buffed = buffed with { Kept = [.. plain.Stats.Where(p => buffed.Stats.All(b => b.Stat != p.Stat))] };
                loaded[hard][i] = new(new ItemMod(ModSection.Implicit, (ushort)mod.Int("HASH16"), [.. stats.Select(s => s.Value)]),
                    [.. stats], plain, buffed);
            }
        Rows = loaded;
    }

    static int IndexOf(string type) => Array.FindIndex(Offerings, o => type.Length == Objects.Length + o.Name.Length
        && type.EndsWith(o.Name, StringComparison.Ordinal));

    internal static Offering? Find(int offering, bool hardMode) => Rows[hardMode ? 1 : 0][offering];

    /// <summary>An offering altar as it shows its effects ("Bestows the following effects", show_stats); the Altar of the
    /// Deep has none.</summary>
    public static QuestObject Describe(QuestObject altar, string type, bool hardMode) =>
        IndexOf(type) is var i and >= 0 && Find(i, hardMode) is { } offering
            ? altar with { Mods = [offering.Mod], Stats = offering.AltarStats } : altar;

    sealed class Held
    {
        public readonly byte[] Level = new byte[5];
        public readonly ushort[] Instance = new ushort[5];
        public bool HardMode;
    }

    static readonly ConditionalWeakTable<Player, Held> Holders = new();
    // The Blessings on their way through a same-instance reload, which comes back as a new Player: by instance and
    // character, with the Player that left.
    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<string, (Held Held, Player From)>> Reloading = new();
    // Players holding a Blessing: the per-stat-build and per-tick hooks return at once while none does.
    static int _holders;

    internal static void ClearCache()
    {
        Holders.Clear();
        Reloading.Clear();
        Volatile.Write(ref _holders, 0);
    }

    /// <summary>The strength a Blessing goes to from <paramref name="level"/> (0 none, 1 plain, 2 empowered), or the same
    /// one when it is already empowered.</summary>
    internal static byte Next(byte level) => (byte)Math.Min(level + 1, 2);

    /// <summary>A clicked altar: its Blessing (the Altar of the Deep's by a uniform pick, G) for every player in the area.</summary>
    public static async Task Offer(IModuleContext module, Player player, string type)
    {
        int i = type == AltarOfTheDeep ? AreaRng(player).Next(Offerings.Length) : IndexOf(type);
        if (i < 0) return;
        foreach (var member in DeepwaterLoot.Members(player).ToList())
            await Grant(module, member, i);
    }

    static async Task Grant(IModuleContext module, Player player, int i)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        bool hardMode = LeagueFor(player).HardMode;
        if (Find(i, hardMode) is not { } offering) return;
        // Still arriving from a reload: the Blessing joins the carried ones, and Restore sends them.
        var arriving = Arriving(player);
        var held = arriving ?? Holders.GetValue(player, _ => new());
        ushort old, buff = 0;
        byte level;
        lock (held)
        {
            level = Next(held.Level[i]);
            if (level == held.Level[i]) return;
            if (held.Level.All(l => l == 0)) Interlocked.Increment(ref _holders);
            held.HardMode = hardMode;
            held.Level[i] = level;
            old = held.Instance[i];
            if (arriving is null) held.Instance[i] = buff = NewBuff(player);
        }
        if (arriving is not null) return;
        if (old != 0)
            await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.RemoveBuff(player.Id, old), "0x01c2 Blessing of the Deep empowered");
        // Gone or dead while the old one was removed: nothing more to add.
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || held.Instance[i] != buff) return;
        await Add(player, i, buff, level == 2 ? offering.Buffed : offering.Plain);
        module.Log($"{CharacterName(player)}: {Offerings[i].Buff}{(old != 0 ? " empowered" : "")}");
        await DeepwaterBuffs.SendStats(player, "Blessing of the Deep");
    }

    static ushort NewBuff(Player player)
    {
        ushort buff = player.NextBuff++;
        return buff == 0 ? player.NextBuff++ : buff;
    }

    static Task Add(Player player, int i, ushort buff, Blessing blessing) =>
        global::Game.SendWorldRecord(player, player.Id,
            InstanceEntities.AddBuff(player.Id, buff, blessing.Row, values: [.. blessing.Stats.Select(s => unchecked((uint)s.Value))]),
            $"0x01c1 Blessing of the Deep {Offerings[i].Buff}");

    static Held? Arriving(Player player) =>
        player.Instance is { } instance && Reloading.TryGetValue(instance, out var waiting)
        && waiting.TryGetValue(CharacterName(player), out var carried) && carried.From != player ? carried.Held : null;

    /// <summary>The player reloads the same instance (a chosen Ascendancy or Bloodline): its Blessings wait for the new
    /// connection. The old one keeps them too, in case the reload is refused.</summary>
    public static void Carry(Player player)
    {
        if (Volatile.Read(ref _holders) == 0 || player.Instance is not { } instance || !Holders.TryGetValue(player, out var held)) return;
        Reloading.GetValue(instance, _ => new(StringComparer.OrdinalIgnoreCase))[CharacterName(player)] = (held, player);
    }

    /// <summary>The player entered the area: the Blessings carried through its reload, with their icons and stats.</summary>
    public static async Task Restore(IModuleContext module, Player player)
    {
        if (player.Closed || player.LeavingArea || player.Instance is not { } instance || !Reloading.TryGetValue(instance, out var waiting)
            || !waiting.TryRemove(CharacterName(player), out var carried) || carried.From == player) return;
        var held = carried.Held;
        if (player.PlayerLife == 0)
        {
            Take(held);
            return;
        }
        var added = new List<(int Offering, ushort Buff, Blessing Blessing)>();
        lock (held)
            for (int i = 0; i < Offerings.Length; i++)
                if (held.Level[i] != 0 && Find(i, held.HardMode) is { } offering)
                    added.Add((i, held.Instance[i] = NewBuff(player), held.Level[i] == 2 ? offering.Buffed : offering.Plain));
        if (added.Count == 0) return;
        Holders.AddOrUpdate(player, held);
        foreach (var (i, buff, blessing) in added)
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || held.Instance[i] != buff) return;
            await Add(player, i, buff, blessing);
        }
        module.Log($"{CharacterName(player)}: {added.Count} Blessing(s) of the Deep kept through the reload");
        await DeepwaterBuffs.SendStats(player, "Blessing of the Deep");
    }

    /// <summary>Each tick: at life 0 the Blessings end (G).</summary>
    public static async Task Tick(IModuleContext module, Player player)
    {
        if (Volatile.Read(ref _holders) == 0 || player.PlayerLife != 0 || player.Closed || player.LeavingArea
            || !Holders.TryGetValue(player, out var held)) return;
        var ended = Take(held);
        if (ended.Count == 0) return;
        foreach (ushort buff in ended)
            await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.RemoveBuff(player.Id, buff), "0x01c2 Blessing of the Deep ends (died)");
        module.Log($"{CharacterName(player)}: Blessings of the Deep end (died)");
        await DeepwaterBuffs.SendStats(player, "died");
    }

    /// <summary>The player left the area: its Blessings went with it.</summary>
    public static void Forget(Player player)
    {
        if (Volatile.Read(ref _holders) == 0) return;
        if (player.Instance is { } instance && Reloading.TryGetValue(instance, out var waiting)
            && waiting.TryRemove(CharacterName(player), out var carried)) Take(carried.Held);
        if (!Holders.TryGetValue(player, out var held)) return;
        Take(held);
        Holders.Remove(player);
    }

    static List<ushort> Take(Held held)
    {
        lock (held)
        {
            var ended = held.Instance.Where(b => b != 0).ToList();
            if (held.Level.Any(l => l != 0)) Interlocked.Decrement(ref _holders);
            Array.Clear(held.Level);
            Array.Clear(held.Instance);
            return ended;
        }
    }

    const string Currency = "Metadata/Items/Currency/Currency";

    /// <summary>Each conversion stat with the currency it turns and what that becomes.</summary>
    static readonly (uint Stat, string From, string To)[] Conversions =
    [
        (Stat.DeepwaterTransmuteToChaosPct, Currency + "UpgradeToMagic", Currency + "RerollRare"),
        (Stat.DeepwaterChanceToAncientPct, Currency + "UpgradeRandomly", Currency + "RerollUnique"),
        (Stat.DeepwaterJewellerToChromaticPct, Currency + "RerollSocketNumbers", Currency + "RerollSocketColours"),
        (Stat.DeepwaterScourToAnnulmentPct, Currency + "ConvertToNormal", Currency + "RemoveMod"),
        (Stat.DeepwaterChaosToDivinePct, Currency + "RerollRare", Currency + "ModValues"),
    ];

    /// <summary>What a dropped <paramref name="typeId"/> becomes under these Blessing stats, or null when it stays. One
    /// roll, and a converted one is not converted again (G).</summary>
    internal static string? Converted(IReadOnlyDictionary<uint, int> stats, string typeId, Random rng)
    {
        foreach (var (stat, from, to) in Conversions)
            if (typeId == from)
                return stats.GetValueOrDefault(stat) is > 0 and var chance && rng.Next(100) < chance ? to : null;
        return null;
    }

    /// <summary>GameEvents.GroundItemPreparing: a Blessing holder's new currency drop may drop as the rarer currency. A
    /// stack is rolled once as a whole and cut to the new currency's stack size (G).</summary>
    public static Item Convert(Player player, Item item)
    {
        if (Volatile.Read(ref _holders) == 0 || !Holders.TryGetValue(player, out _)) return item;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { Class: "StackableCurrency" } type
            || Converted(PlayerStats(player, []), type.Id, AreaRng(player)) is not { } id
            || catalog.Find(id) is not { Supported: true } target) return item;
        return ItemCatalog.Create(target) with
        {
            StackSize = (ushort)Math.Clamp((int)item.StackSize, 1, Math.Max(1, (int)target.MaxStack)),
            ItemLevel = item.ItemLevel, HeaderFlags = item.HeaderFlags,
        };
    }

    /// <summary>PlayerStatSources: the held Blessings' stats.</summary>
    public static Dictionary<uint, int> PlayerStats(Player player, Dictionary<uint, int> sources)
    {
        if (Volatile.Read(ref _holders) == 0 || !Holders.TryGetValue(player, out var held)) return sources;
        lock (held)
            for (int i = 0; i < Offerings.Length; i++)
                if (held.Level[i] != 0 && Find(i, held.HardMode) is { } offering)
                {
                    var blessing = held.Level[i] == 2 ? offering.Buffed : offering.Plain;
                    foreach (var (stat, value) in blessing.Stats)
                        sources[stat] = sources.GetValueOrDefault(stat) + value;
                    foreach (var (stat, value) in blessing.Kept)
                        sources[stat] = sources.GetValueOrDefault(stat) + value;
                }
        return sources;
    }
}
