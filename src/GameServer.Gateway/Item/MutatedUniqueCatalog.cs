using System.Collections.Concurrent;
using System.Collections.Immutable;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// The Foulborn versions of uniques: world.db's unique_item_foulborn_mods pairs each PoE 3.29 <c>MutatedUnique*</c>
/// modifier with the original modifier of the generated unique it replaces. Framework catalog only: game rules deciding
/// when/how many mutations apply live in modules.
/// </summary>
public static class MutatedUniqueCatalog
{
    /// <summary>Mod hook, set when a mod loads and put back to null when it unloads: whether a retired Foulborn modifier
    /// (Mods Id), which <see cref="Mutate"/> otherwise never gives, can be given again.</summary>
    public static Func<string, bool>? AllowRetiredHook { get; set; }

    /// <summary>Nothing to build: the pairs load with the game data (<see cref="GameDataCatalog.FoulbornMods"/>). Kept
    /// for compiled mods that call it.</summary>
    public static void LoadGameData(ModCatalog mods) { }

    /// <summary>The uniques that have a Foulborn version: those world.db's unique_item_foulborn_mods names (keys of
    /// <see cref="GameDataCatalog.FoulbornMods"/>, by <see cref="UniqueCatalog.NameKey"/>).</summary>
    public static IReadOnlyList<string> EligibleUniques(ModCatalog mods) =>
        [.. GameDataCatalog.FoulbornMods.Keys.Union(_overlays.Select(o => o.Key), StringComparer.OrdinalIgnoreCase)
            .Where(name => HasFoulborn(name, mods)).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The Foulborn modifier rows for <paramref name="uniqueName"/>: the ones its unique_item_foulborn_mods
    /// pairs name, which <see cref="Mutate"/> puts in place of their originals. Empty when it has no Foulborn version.</summary>
    public static IReadOnlyList<ModCatalog.Mod> MutatedModsFor(string uniqueName, ModCatalog mods) =>
        PairsOf(uniqueName) is { } pairs
            ? [.. pairs.Select(p => mods.ById(p.Foulborn)).OfType<ModCatalog.Mod>().Distinct()]
            : [];

    /// <summary>A unique explicit modifier slot that has Foulborn counterparts: the item mod index and the Foulborn
    /// replacement mods that may take that slot.</summary>
    public sealed record FoulbornSlot(int Index, IReadOnlyList<ModCatalog.Mod> Options);

    /// <summary>The explicit slots of <paramref name="uniqueItem"/> that have Foulborn counterparts, in item mod order.
    /// Each original goes to the explicit with its exact Id, else to one with the same stats in the same order (a
    /// definition can name a renamed or reissued row: FireResistUnique__9 and its copy, an …Updated row). Retired
    /// Foulborn rows are left out. Empty when the unique has no Foulborn version or none of its originals is on the
    /// item.</summary>
    public static IReadOnlyList<FoulbornSlot> FoulbornSlots(Item uniqueItem, string uniqueName, ModCatalog mods) =>
        uniqueItem.Rarity == ItemRarity.Unique && PairsOf(uniqueName) is { } pairs
            ? SlotsOf(uniqueItem, pairs, mods, AllowRetiredHook) : [];

    static IReadOnlyList<FoulbornSlot> SlotsOf(Item uniqueItem,
        IReadOnlyList<(string Original, string Foulborn)> pairs, ModCatalog mods, Func<string, bool>? allowRetired)
    {
        var explicits = new List<(int Index, ModCatalog.Mod Mod)>();
        for (int i = 0; i < uniqueItem.Mods.Count; i++)
            if (uniqueItem.Mods[i].Section == ModSection.Explicit && mods.ByHash(uniqueItem.Mods[i].Hash) is { } mod)
                explicits.Add((i, mod));
        var bySlot = new Dictionary<int, List<ModCatalog.Mod>>();
        foreach (var original in pairs.Select(p => p.Original).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            int slot = explicits.FindIndex(e => e.Mod.Id.Equals(original, StringComparison.OrdinalIgnoreCase));
            if (slot < 0 && mods.ById(original) is { Stats.Count: > 0 } row)
                slot = explicits.FindIndex(e => e.Mod.Stats.Select(s => s.Id).SequenceEqual(row.Stats.Select(s => s.Id)));
            if (slot < 0) continue;
            var list = bySlot.TryGetValue(explicits[slot].Index, out var l) ? l : bySlot[explicits[slot].Index] = [];
            // Retired in 3.28. Existing items still need their definitions when loaded.
            list.AddRange(pairs.Where(p => p.Original.Equals(original, StringComparison.OrdinalIgnoreCase))
                .Select(p => mods.ById(p.Foulborn)).OfType<ModCatalog.Mod>()
                .Where(mod => !Retired.Contains(mod.Id) || AllowsRetired(mod.Id, allowRetired)));
        }
        return [.. bySlot.Where(s => s.Value.Count > 0)
            .OrderBy(s => s.Key)
            .Select(s => new FoulbornSlot(s.Key, s.Value))];
    }

    /// <summary>Replaces up to <paramref name="count"/> of <paramref name="uniqueItem"/>'s explicit modifiers with their own
    /// Foulborn counterparts: each Foulborn mod replaces the one original world.db's unique_item_foulborn_mods pairs it
    /// with (poewiki: "directly corresponds"), and an original with several counterparts takes one of them. The
    /// replaced slots are picked at random among those with a counterpart. Null when the unique has no Foulborn version
    /// or none of its originals is on the item.</summary>
    public static Item? Mutate(Item uniqueItem, string uniqueName, int count, ModCatalog mods, Random random) =>
        MutateCore(uniqueItem, uniqueName, count, mods, random, exact: false);

    /// <summary>Replaces exactly <paramref name="count"/> explicit slots, or returns null without rolling.
    /// Slot selection and rolls share one overlay and retired-hook snapshot.</summary>
    public static Item? MutateExact(Item uniqueItem, string uniqueName, int count, ModCatalog mods, Random random) =>
        MutateCore(uniqueItem, uniqueName, count, mods, random, exact: true);

    static Item? MutateCore(Item uniqueItem, string uniqueName, int count, ModCatalog mods, Random random, bool exact)
    {
        if (count <= 0 || uniqueItem.Rarity != ItemRarity.Unique) return null;
        // One read for the whole mutation: an overlay registered or removed meanwhile cannot mix its pairs and ranges
        // with another's.
        var overlay = OverlayOf(uniqueName);
        var allowRetired = AllowRetiredHook;
        if ((overlay?.Pairs ?? GameDataCatalog.FoulbornMods.GetValueOrDefault(UniqueCatalog.NameKey(uniqueName))) is not { } pairs)
            return null;
        var slots = SlotsOf(uniqueItem, pairs, mods, allowRetired);
        if (slots.Count == 0 || (exact && slots.Count < count)) return null;
        var nextMods = uniqueItem.Mods.ToList();
        foreach (var slot in slots.OrderBy(_ => random.Next()).Take(count))
        {
            var chosen = slot.Options[random.Next(slot.Options.Count)];
            nextMods[slot.Index] = UniqueCatalog.RollOwn(chosen, ModSection.Explicit, random, stat => RangeOf(overlay, chosen, stat));
        }
        return uniqueItem with { Mods = nextMods, Foulborn = true };
    }

    static readonly HashSet<string> Retired = new(StringComparer.OrdinalIgnoreCase)
        { "MutatedUniqueRing20IgnitedEnemiesExplode", "MutatedUniqueGlovesDexInt7PoisonSpread" };

    static bool Usable(ModCatalog.Mod foulborn) => !Retired.Contains(foulborn.Id) || AllowsRetired(foulborn.Id);

    static bool AllowsRetired(string modId) => AllowsRetired(modId, AllowRetiredHook);

    static bool AllowsRetired(string modId, Func<string, bool>? hook)
    {
        if (hook is null) return false;
        try { return hook(modId); }
        catch (Exception ex)
        {
            GameServer.Core.Diagnostics.HookFailures.Report("MutatedUniqueCatalog.AllowRetiredHook", modId, ex.Message);
            return false;
        }
    }

    sealed record Overlay(long Id, string Key, (string Original, string Foulborn)[] Pairs, UniqueCatalog.RollRange[] Ranges);

    static ImmutableArray<Overlay> _overlays = [];
    static long _nextOverlay;

    // The originals of every Foulborn modifier that an overlay has paired: kept after it is gone, as the items made with it are.
    static readonly ConcurrentDictionary<string, ImmutableArray<string>> _overlayOriginals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The modifiers that overlays have replaced with this Foulborn one (none for world.db's pairs).</summary>
    internal static ImmutableArray<string> OverlayOriginals(string foulborn) =>
        _overlayOriginals.TryGetValue(foulborn, out var originals) ? originals : [];

    /// <summary>Gives a unique these Foulborn pairs in place of world.db's until the result is disposed or
    /// <paramref name="owner"/> unloads (<see cref="GameEventOwners"/>); none means it has no Foulborn version. The last
    /// one registered for a name counts. <paramref name="ranges"/> are the rolls of Foulborn modifiers that differ from
    /// the modifiers' own; neither end may be <see cref="int.MaxValue"/>, whose inclusive roll would overflow, and one for
    /// an implicit (<see cref="UniqueCatalog.RollRange.Implicit"/>) is not used: Foulborn modifiers are explicits.</summary>
    public static IDisposable RegisterOverlay(string owner, string uniqueName, IEnumerable<(string Original, string Foulborn)> pairs,
        IEnumerable<UniqueCatalog.RollRange>? ranges = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(uniqueName);
        ArgumentNullException.ThrowIfNull(pairs);
        (string Original, string Foulborn)[] own = [.. pairs];
        foreach (var (original, foulborn) in own)
            if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(foulborn))
                throw new ArgumentException($"{uniqueName}: a pair without a modifier id (\"{original}\", \"{foulborn}\").", nameof(pairs));
        UniqueCatalog.RollRange[] rolls = [.. ranges ?? []];
        foreach (var range in rolls)
            if (string.IsNullOrWhiteSpace(range.Mod))
                throw new ArgumentException($"{uniqueName}: a range without a modifier id.", nameof(ranges));
            else if (Math.Max(range.Min, range.Max) == int.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(ranges), $"{range.Mod}[{range.Stat}]: {range.Min} to {range.Max}");
        var overlay = new Overlay(Interlocked.Increment(ref _nextOverlay), UniqueCatalog.NameKey(uniqueName), own, rolls);
        foreach (var (original, foulborn) in own)
            _overlayOriginals.AddOrUpdate(foulborn, [original], (_, known) => known.Contains(original, StringComparer.OrdinalIgnoreCase) ? known : known.Add(original));
        ImmutableInterlocked.Update(ref _overlays, list => list.Add(overlay));
        return GameEventOwners.Own(owner, new Undo(() => ImmutableInterlocked.Update(ref _overlays, list => list.Remove(overlay))));
    }

    /// <summary>Whether the unique has a Foulborn version: one of its pairs names modifiers that exist, and not a retired one
    /// (<see cref="AllowRetiredHook"/>). <see cref="Mutate"/> still needs the original on the item (<see cref="FoulbornSlots"/>).</summary>
    public static bool HasFoulborn(string uniqueName, ModCatalog mods) => PairsOf(uniqueName) is { } pairs
        && pairs.Any(p => mods.ById(p.Original) is not null && mods.ById(p.Foulborn) is { } foulborn && Usable(foulborn));

    /// <summary>The (original, Foulborn) modifier ids of a unique: an overlay's, else world.db's; null when neither names it.</summary>
    public static IReadOnlyList<(string Original, string Foulborn)>? PairsOf(string uniqueName) =>
        OverlayOf(uniqueName)?.Pairs ?? GameDataCatalog.FoulbornMods.GetValueOrDefault(UniqueCatalog.NameKey(uniqueName));

    static Overlay? OverlayOf(string uniqueName)
    {
        string key = UniqueCatalog.NameKey(uniqueName);
        return _overlays.LastOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The roll an overlay gives this Foulborn modifier on the unique; null when none does.</summary>
    internal static (int Min, int Max)? RangeFor(string uniqueName, ModCatalog.Mod foulborn, int stat) =>
        !_overlays.IsEmpty && OverlayOf(uniqueName) is { } overlay
            && overlay.Pairs.Any(p => p.Foulborn.Equals(foulborn.Id, StringComparison.OrdinalIgnoreCase))
            ? RangeOf(overlay, foulborn, stat) : null;

    static (int Min, int Max)? RangeOf(Overlay? overlay, ModCatalog.Mod mod, int stat) =>
        !mod.RangeOverridden(stat) && overlay?.Ranges.FirstOrDefault(r => !r.Implicit && r.Stat == stat
            && r.Mod.Equals(mod.Id, StringComparison.OrdinalIgnoreCase)) is { } own
            ? (own.Min, own.Max) : null;

    sealed class Undo(Action undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose() => Interlocked.Exchange(ref _undo, null)?.Invoke();
    }
}
