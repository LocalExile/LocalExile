using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The Offerings to the Brine King: five animal altars (MiscObjects 1735-1739), each with its own Blessing of
/// the Deep (the client's titles, "Offer Tsoatha's Fodder"...), and the Altar of the Deep (1781) that gives a random
/// one ("Receive a random Blessing of the Deep"). A click gives the Blessing to every player in the area (3.29.1 patch
/// notes); the same one a second time empowers it, and a right-click on its icon ends it. The values are the Mods
/// <c>DeepwaterAltar*</c> rows', and what an empowered one adds is the wiki's ("Curse of the Allflame"). Guesses (G):
/// the click costs nothing, where the altars stand and how often (world.db <c>deepwater_weight_altar_*</c>), the
/// uniform pick of the Altar of the Deep, and that leaving the area ends the Blessings (a same-instance reload keeps
/// them). Their BuffDefinitions rows have CancelOnDeath 0: death and a checkpoint resurrection keep them, and a dead
/// player in the area gets them too. The wiki's "certain combinations" that also empower one are unknown and not
/// done.</summary>
internal static class DeepwaterAltars
{
    const string Objects = "Metadata/Terrain/Leagues/Deepwater/Objects/";
    public const string AltarOfTheDeep = Objects + "DeepwaterSacrificeAltarUpgrade";
    /// <summary>The five offerings by their Mods row (the object is Objects + the same name), and BuffDefinitions
    /// Id.</summary>
    static readonly (string Name, string Buff)[] Offerings =
    [
        ("DeepwaterAltarFish", "deepwater_altar_fish"), ("DeepwaterAltarOctopus", "deepwater_altar_octopus"),
        ("DeepwaterAltarPufferFish", "deepwater_altar_pufferfish"), ("DeepwaterAltarCrab", "deepwater_altar_crab"),
        ("DeepwaterAltarCoral", "deepwater_altar_coral"),
    ];

    /// <summary>The altar types, the five offerings in <see cref="Offerings"/>' order.</summary>
    public static IEnumerable<string> OfferingTypes => Offerings.Select(o => Objects + o.Name);

    /// <summary>What an empowered Blessing has that its Mods row lacks (wiki; the client has no Mods row for
    /// it).</summary>
    static readonly Dictionary<uint, int> Empowered = new()
    {
        [Stat.BaseMovementVelocityPlusPct] = 15, [Stat.BaseMaximumColdDamageResistancePct] = 5,
        [Stat.GainElusiveOnKillChancePct] = 100, [Stat.ElusiveEffectPlusPct] = 30,
        [Stat.EnemiesPoisonedByYouCannotRegenLife] = 1, [Stat.AdditionalPoisonChancePctWhenInflictingPoison] = 30,
        [Stat.AdditionalMaximumAllElementalResistancesPct] = 3, [Stat.BaseAdditionalPhysicalDamageReductionPct] = 10,
        [Stat.ChanceToDealDoubleDamagePctIfHaveStunnedAnEnemyRecently] = 30,
        [Stat.BaseStunThresholdReductionPlusPct] = 30,
    };

    /// <summary>An empowered Blessing's conversion chance (wiki, 3.29.2: 20% from 8%; plain is the Mods row's
    /// 10).</summary>
    const int EmpoweredConversion = 20;

    /// <summary>One Blessing at one strength: its BuffDefinitions row, its stats in that row's order (0x01c1 sends
    /// their values only for an IsRecovery row, which the 3.29.3 altar rows are not), and the plain row's stats an
    /// empowered row leaves out, which only the server adds (the wiki's empowered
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
        var modRows = mods
            .Where(r => r.TextOrNull("Id")?.StartsWith("DeepwaterAltar", StringComparison.Ordinal) == true)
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
                // Explicit: the hover lists no effect lines for a mod sent as implicit (3.29.3c client).
                var altar = new ItemMod(ModSection.Explicit, (ushort)mod.Int("HASH16"),
                    [.. stats.Select(s => s.Value)]);
                loaded[hard][i] = new(altar,
                    [.. stats], plain, buffed);
            }
        Rows = loaded;
        Ended = false;
    }

    static int IndexOf(string type) => Array.FindIndex(Offerings, o => type.Length == Objects.Length + o.Name.Length
        && type.EndsWith(o.Name, StringComparison.Ordinal));

    internal static Offering? Find(int offering, bool hardMode) => Rows[hardMode ? 1 : 0][offering];

    /// <summary>An offering altar as it shows its effects ("Bestows the following effects", show_stats); the Altar of
    /// the Deep has none.</summary>
    public static QuestObject Describe(QuestObject altar, string type, bool hardMode) =>
        IndexOf(type) is var i and >= 0 && Find(i, hardMode) is { } offering
            ? altar with { Mods = [offering.Mod], Stats = offering.AltarStats } : altar;

    /// <summary>A character's Blessings in one instance. They are not a connection's: a same-instance reload's new
    /// <see cref="Player"/> reads the same ones, so nothing is carried, and elsewhere they do not apply.</summary>
    sealed class Held(InstanceState instance)
    {
        readonly WeakReference<InstanceState> _instance = new(instance);
        public readonly byte[] Level = new byte[5];
        // The latest connection to show them; guarded by lock(this).
        public Worn? Worn;
        public bool In(InstanceState at) => _instance.TryGetTarget(out var mine) && mine == at;
        public bool Any => Level.Any(level => level != 0);
    }

    /// <summary>The icons one connection shows. <see cref="Sends"/> orders every icon send to it (wear, cancel,
    /// unload): <see cref="Icon"/> is written only while holding it, so no call acts on an icon another one is still
    /// sending. Nothing else is taken or awaited under it but the send itself.</summary>
    sealed class Worn(Player wearer)
    {
        readonly WeakReference<Player> _wearer = new(wearer);
        public readonly SemaphoreSlim Sends = new(1, 1);
        public readonly ushort[] Icon = new ushort[5];
        public Player? Wearer => _wearer.TryGetTarget(out var player) ? player : null;
    }

    // The module has unloaded: no Blessing is given and no icon added any more.
    static volatile bool Ended;

    // Orders what writes Holdings against the unload, so that it leaves no entry behind, and a cancel against an
    // altar raising the same Blessing. Nothing is sent under it.
    static readonly object Writes = new();

    // By character name, one small entry each; the character's next arrival elsewhere or login replaces it.
    static readonly ConcurrentDictionary<string, Held> Holdings = new(StringComparer.OrdinalIgnoreCase);

    static Held? Of(Player player) =>
        Holdings.TryGetValue(CharacterName(player), out var held) && held.In(player.Instance) ? held : null;

    /// <summary>A connection arrives in its area (before its first messages): another instance than the last one, or a
    /// new login, starts without Blessings.</summary>
    public static void Arrive(Player player)
    {
        lock (Writes)
        {
            if (!player.LoggedIn && Of(player) is { } held)
                // A new connection shows no icons yet; an unload before Show still refreshes its stats.
                lock (held) held.Worn = new(player);
            else if (!Ended) Holdings[CharacterName(player)] = new(player.Instance);
        }
        // Its stats may have been summed from what a login has just dropped.
        if (player.LoggedIn) Changed(player);
    }

    /// <summary>The module unloads: the Blessings end, with their icons and stats.</summary>
    internal static void ClearCache(IModuleContext module)
    {
        // Before the icons are looked up: a Wear not listed here sees it and adds nothing.
        List<Held> all;
        lock (Writes)
        {
            Ended = true;
            all = Holdings.Values.ToList();
            Holdings.Clear();
        }
        foreach (var held in all)
        {
            Worn? worn;
            lock (held) worn = held.Worn;
            if (worn?.Wearer is not { Closed: false } player) continue;
            // The unload runs off the area's thread.
            var area = player.Instance.World.Area;
            void Run(GameArea world) => _ = EndUnloaded(module, player, worn);
            if (area.Driven && !area.Owned) area.Defer(Run);
            else Run(area);
        }
    }

    static async Task EndUnloaded(IModuleContext module, Player player, Worn worn)
    {
        try { await End(module, player, worn, "module unload"); }
        catch (Exception e)
        { module.Log($"{CharacterName(player)}: Blessings of the Deep not ended on unload: {e.Message}"); }
    }

    static async Task End(IModuleContext module, Player player, Worn worn, string why)
    {
        if (player.Closed) return;
        Changed(player);
        // After any send under way, so that an icon it adds is removed too.
        await worn.Sends.WaitAsync();
        try
        {
            for (int i = 0; i < Offerings.Length; i++)
            {
                if (worn.Icon[i] == 0) continue;
                try
                {
                    ushort shown = worn.Icon[i];
                    if (await global::Game.SendWorldRecord(player, player.Id,
                        () => InstanceEntities.RemoveBuff(player.Id, shown),
                        $"0x01c2 Blessing of the Deep ends ({why})"))
                        worn.Icon[i] = 0;
                }
                catch (Exception e)
                { module.Log($"{CharacterName(player)}: Blessing of the Deep icon not removed: {e.Message}"); }
            }
        }
        finally { worn.Sends.Release(); }
        try { await DeepwaterBuffs.SendStats(player, why); }
        catch (Exception e)
        { module.Log($"{CharacterName(player)}: Blessing of the Deep stats not sent: {e.Message}"); }
    }

    /// <summary>The strength a Blessing goes to from <paramref name="level"/> (0 none, 1 plain, 2 empowered), or the
    /// same one when it is already empowered.</summary>
    internal static byte Next(byte level) => (byte)Math.Min(level + 1, 2);

    /// <summary>The Altar of the Deep's kind: a uniform pick (G) among those the clicker does not hold empowered, or
    /// among all of them when it holds every one so.</summary>
    static int DeepPick(Player player)
    {
        var held = Of(player);
        int[] rising = [.. Enumerable.Range(0, Offerings.Length)
            .Where(i => held is null || Next(held.Level[i]) != held.Level[i])];
        return rising.Length > 0 ? rising[AreaRng(player).Next(rising.Length)] : AreaRng(player).Next(Offerings.Length);
    }

    /// <summary>The Blessing a clicked altar gives (the Altar of the Deep's by <see cref="DeepPick"/>), negative for
    /// none. Taken from the clicker at once, as <see cref="Offer"/> may be run for a member standing in.</summary>
    public static int Choose(Player clicker, string type) => type == AltarOfTheDeep ? DeepPick(clicker) : IndexOf(type);

    /// <summary>A clicked altar: its Blessing <paramref name="i"/> (<see cref="Choose"/>) for every character in the
    /// area, also one between the two connections of its reload.</summary>
    public static async Task Offer(IModuleContext module, Player player, int i)
    {
        if (Ended) return;
        if (i < 0 || Find(i, LeagueFor(player).HardMode) is null) return;
        var members = DeepwaterLoot.Members(player).ToList();
        // Everyone's Blessing before the first send, so what a send awaits or throws loses nobody's.
        var raised = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (Writes)
        {
            if (Ended) return;
            foreach (var member in members)
                if (Of(member) is null) Holdings[CharacterName(member)] = new(member.Instance);
            foreach (var (name, held) in Holdings)
                if (held.In(player.Instance) && Next(held.Level[i]) != held.Level[i])
                {
                    held.Level[i]++;
                    raised.Add(name);
                }
        }
        members.RemoveAll(m => !raised.Contains(CharacterName(m)));
        foreach (var member in members) Changed(member);
        foreach (var member in members)
        {
            if (Of(member) is not { } held) continue;
            try
            {
                bool shown = await Wear(member, held, i);
                module.Log($"{CharacterName(member)}: {Offerings[i].Buff}{(held.Level[i] == 2 ? " empowered" : "")}"
                    + (shown ? "" : ", its icon not sent"));
            }
            catch (Exception e) { module.Log($"{CharacterName(member)}: {Offerings[i].Buff} not sent: {e.Message}"); }
            try { await DeepwaterBuffs.SendStats(member, "Blessing of the Deep"); }
            catch (Exception e)
            { module.Log($"{CharacterName(member)}: Blessing of the Deep stats not sent: {e.Message}"); }
        }
    }

    /// <summary>The record of <paramref name="player"/>'s icons, new for another connection than the last; null once it
    /// is gone, so that it cannot take the record from the connection after it.</summary>
    static Worn? WornBy(Held held, Player player)
    {
        lock (held)
        {
            if (player.Closed || player.LeavingArea) return null;
            if (held.Worn?.Wearer != player) held.Worn = new(player);
            return held.Worn;
        }
    }

    /// <summary>One Blessing's icon on this connection, in place of the one it shows.</summary>
    static async Task<bool> Wear(Player player, Held held, int i)
    {
        if (WornBy(held, player) is not { } worn || Find(i, LeagueFor(player).HardMode) is not { } offering)
            return false;
        // A cancel, the unload or an area change does not wait for Sends.
        bool Wanted() => !Ended && held.Level[i] != 0 && !player.Closed && !player.LeavingArea;
        await worn.Sends.WaitAsync();
        try
        {
            // A cancel whose removal was refused left its icon: it is removed now.
            if (held.Level[i] == 0 && worn.Icon[i] != 0 && !Ended && !player.Closed && !player.LeavingArea)
            {
                ushort left = worn.Icon[i];
                if (await global::Game.SendWorldRecord(player, player.Id,
                    () => InstanceEntities.RemoveBuff(player.Id, left),
                    "0x01c2 Blessing of the Deep ends (cancelled)"))
                    worn.Icon[i] = 0;
                return false;
            }
            if (!Wanted()) return false;
            if (worn.Icon[i] != 0)
            {
                // The record keeps the old icon until it is gone: a right-click still ends it, and a failed send keeps
                // it.
                ushort old = worn.Icon[i];
                if (!await global::Game.SendWorldRecord(player, player.Id,
                    () => InstanceEntities.RemoveBuff(player.Id, old),
                    "0x01c2 Blessing of the Deep replaced"))
                    return false;
                worn.Icon[i] = 0;
                if (!Wanted()) return false;
            }
            // Read after the removal: the Blessing may have been empowered meanwhile.
            var blessing = held.Level[i] == 2 ? offering.Buffed : offering.Plain;
            // Recorded before the send, so that a right-click finds it at once.
            ushort icon = worn.Icon[i] = NewBuff(player);
            bool sent = false;
            try
            {
                sent = await global::Game.SendWorldRecord(player, player.Id,
                    () => InstanceEntities.AddBuff(player.Id, icon, blessing.Row,
                        values: BuffRows.WireValues(BuffRows.Of(blessing.Row),
                        [.. blessing.Stats.Select(s => unchecked((uint)s.Value))])),
                    $"0x01c1 Blessing of the Deep {Offerings[i].Buff}");
            }
            finally
            {
                // Refused or thrown: the client does not show it.
                if (!sent) worn.Icon[i] = 0;
            }
            return sent;
        }
        finally { worn.Sends.Release(); }
    }

    /// <summary>The icons and stats of what the player holds here, for a client that does not show them yet.</summary>
    public static async Task Show(IModuleContext module, Player player)
    {
        if (Of(player) is not { } held) return;
        Worn? worn;
        lock (held) worn = held.Worn;
        // Nothing held, and no icon that a refused cancel left behind.
        if (!held.Any && !(worn?.Wearer == player && worn.Icon.Any(icon => icon != 0))) return;
        Changed(player);
        // A failed send loses neither the other icons and the stats nor what the caller does next.
        for (int i = 0; i < Offerings.Length; i++)
            try { await Wear(player, held, i); }
            catch (Exception e) { module.Log($"{CharacterName(player)}: {Offerings[i].Buff} not sent: {e.Message}"); }
        try { await DeepwaterBuffs.SendStats(player, "Blessing of the Deep"); }
        catch (Exception e)
        { module.Log($"{CharacterName(player)}: Blessing of the Deep stats not sent: {e.Message}"); }
    }

    /// <summary>The player's Blessings changed: its cached stat sum (<see cref="Modifiers"/>) is out of date.</summary>
    static void Changed(Player player)
    {
        SourceRevisionClock.Bump();
        InvalidatePlayerStatSources(player);
    }

    static ushort NewBuff(Player player)
    {
        ushort buff = player.NextBuff++;
        return buff == 0 ? player.NextBuff++ : buff;
    }

    /// <summary>GameEvents.BuffCancel: a right-click on a Blessing's icon ends that one.</summary>
    public static async Task<bool> Cancel(IModuleContext module, Player player, ushort buff)
    {
        if (buff == 0 || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || Of(player) is not { } held) return false;
        Worn? worn;
        lock (held) worn = held.Worn;
        if (worn?.Wearer != player) return false;
        int i = Array.IndexOf(worn.Icon, buff);
        if (i < 0) return false;
        lock (Writes) held.Level[i] = 0;
        Changed(player);
        module.Log($"{CharacterName(player)}: {Offerings[i].Buff} cancelled");
        try
        {
            await worn.Sends.WaitAsync();
            try
            {
                // A replacement under way may have removed it. As in Wear, a failed send keeps the record.
                if (worn.Icon[i] == buff)
                {
                    if (await global::Game.SendWorldRecord(player, player.Id,
                        () => InstanceEntities.RemoveBuff(player.Id, buff),
                        "0x01c2 Blessing of the Deep ends (cancelled)"))
                        worn.Icon[i] = 0;
                }
            }
            finally { worn.Sends.Release(); }
        }
        finally
        {
            try { await DeepwaterBuffs.SendStats(player, "cancelled"); }
            catch (Exception e)
            { module.Log($"{CharacterName(player)}: Blessing of the Deep stats not sent: {e.Message}"); }
        }
        return true;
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
        if (Of(player) is not { Any: true }) return item;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { Class: "StackableCurrency" } type) return item;
        var stats = new Dictionary<uint, int>();
        Modifiers(player, stats);
        if (Converted(stats, type.Id, AreaRng(player)) is not { } id
            || catalog.Find(id) is not { Supported: true } target) return item;
        return ItemCatalog.Create(target) with
        {
            StackSize = (ushort)Math.Clamp((int)item.StackSize, 1, Math.Max(1, (int)target.MaxStack)),
            ItemLevel = item.ItemLevel, HeaderFlags = item.HeaderFlags,
        };
    }

    /// <summary>GameEvents.PlayerModifiers: the held Blessings' stats, which count like passives' (the empowered
    /// Octopus's Elusive on kill, the empowered Coral's double damage after a stun).</summary>
    public static void Modifiers(Player player, Dictionary<uint, int> modifiers)
    {
        if (Of(player) is not { } held) return;
        bool hardMode = LeagueFor(player).HardMode;
        for (int i = 0; i < Offerings.Length; i++)
            if (held.Level[i] != 0 && Find(i, hardMode) is { } offering)
            {
                var blessing = held.Level[i] == 2 ? offering.Buffed : offering.Plain;
                foreach (var (stat, value) in blessing.Stats)
                    modifiers[stat] = modifiers.GetValueOrDefault(stat) + value;
                foreach (var (stat, value) in blessing.Kept)
                    modifiers[stat] = modifiers.GetValueOrDefault(stat) + value;
            }
    }
}
