using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;

public static partial class Game
{
    /// <summary>Reconcile saved Atlas progress with online siblings before local player creation.</summary>
    public static Func<Player, Task>? RestoreAtlasRequirements;

    /// <summary>Extra S→C messages next to the 0x3d Atlas presets, before 0x21. The Atlas module restores completed
    /// maps here so the client's HUD is not up yet and does not announce them.</summary>
    public static Func<Player, IEnumerable<(string Log, byte[] Message)>>? ExtraPlayerMessages;

    /// <summary>Module data keys: active Atlas preset (0..2), respec points, one-off free reset flag, preset names,
    /// serialized presets/points, selected map layout, and legacy per-character migration markers.</summary>
    public const string AtlasActiveKey = "atlas.active", AtlasRespecKey = "atlas.respec",
        AtlasFreeResetKey = "atlas.free_reset", AtlasPassivesKey = "atlas.passives.v1",
        AtlasSelectedLayoutKey = "atlas.selected_layout", AtlasMigratedCharsKey = "atlas.migrated.v1";

    // Catch-up depends on ever having acquired a stone, even in another league or before first socketing.
    public const string VoidstoneAcquiredKey = "atlas.voidstone_acquired";

    public static AccountStash VoidstoneAccount(Player player) =>
        AccountStash.For(AccountStash.Key(player.Character.Account ?? CharacterName(player), LeagueCatalog.Standard), ItemsFor(player));

    public static void RecordVoidstoneAcquired(Player player) =>
        VoidstoneAccount(player).ChangeModuleData(VoidstoneAcquiredKey, old => old is null ? "1" : null);

    public sealed record SavedAccountAtlasPassives(List<List<ushort>> Presets, ushort Points);

    public static string AtlasTreeNameKey(int preset) => $"atlas.name.{preset}";

    public static ISavedData AtlasDataOf(IPlayer player) => WorldOf(player).AccountData;
    public static ISavedData AtlasDataOf(Player player) => WorldOf(PlayerOf(player)).AccountData;

    public static string[] AtlasTreeNames(Player player)
    {
        var stash = PersonalStashOf(player);
        return
        [
            stash.ModuleData(AtlasTreeNameKey(0)) ?? "",
            stash.ModuleData(AtlasTreeNameKey(1)) ?? "",
            stash.ModuleData(AtlasTreeNameKey(2)) ?? "",
        ];
    }

    public static void SetAtlasTreeName(Player player, int preset, string name) =>
        PersonalStashOf(player).ChangeModuleData(AtlasTreeNameKey(preset), _ => name);

    public static byte[] AtlasTreeNamesMessage(Player player)
    {
        var names = AtlasTreeNames(player);
        return InstanceEntities.AtlasTreeNames(names[0], names[1], names[2]);
    }

    public static bool HasAtlasFreeReset(Player player) =>
        PersonalStashOf(player).ModuleData(AtlasFreeResetKey) == "1";

    public static void SetAtlasFreeReset(Player player, bool available) =>
        PersonalStashOf(player).ChangeModuleData(AtlasFreeResetKey, _ => available ? "1" : "");

    /// <summary>The preset the client's tree shows and allocates into (C→S 0x2a8 picks it).</summary>
    public static int AtlasActivePreset(Player player) => AtlasActivePreset(PersonalStashOf(player), player.Character.AtlasPassives);

    /// <summary>Active preset index in an account+league stash, -1 when <paramref name="presets"/> is empty.</summary>
    public static int AtlasActivePreset(AccountStash stash, IReadOnlyList<IReadOnlyCollection<ushort>> presets) =>
        ResolveActivePreset(stash.ModuleData(AtlasActiveKey), presets);

    /// <summary>A character's (or legacy save's) active preset of <paramref name="presets"/>, -1 when it has none.
    /// Without a saved one it is the first preset with nodes, else 0.</summary>
    public static int AtlasActivePreset(string character, IReadOnlyList<IReadOnlyCollection<ushort>> presets) =>
        ResolveActivePreset(CharacterSaves.ModuleData(character, AtlasActiveKey), presets);

    static int ResolveActivePreset(string? saved, IReadOnlyList<IReadOnlyCollection<ushort>> presets)
    {
        if (presets.Count == 0) return -1;
        if (int.TryParse(saved, out int preset) && preset >= 0 && preset < presets.Count)
            return preset;
        for (int i = 0; i < presets.Count; i++)
            if (presets[i].Count > 0) return i;
        return 0;
    }

    public static void SetAtlasActivePreset(Player player, int preset) =>
        PersonalStashOf(player).ChangeModuleData(AtlasActiveKey, _ => preset.ToString());

    /// <summary>Atlas passive respec points: a refund (C→S 0x3f) spends one, an Orb of Unmaking grants one.</summary>
    public static ushort AtlasRespecPoints(Player player) =>
        ushort.TryParse(PersonalStashOf(player).ModuleData(AtlasRespecKey), out ushort points) ? points : (ushort)0;

    public static void SetAtlasRespecPoints(Player player, ushort points) =>
        PersonalStashOf(player).ChangeModuleData(AtlasRespecKey, _ => points.ToString());

    public static SavedAccountAtlasPassives? LoadAccountAtlasPassives(AccountStash stash) =>
        ReadAccountAtlasPassives(stash.ModuleData(AtlasPassivesKey));

    static SavedAccountAtlasPassives? ReadAccountAtlasPassives(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<SavedAccountAtlasPassives>(json); }
        catch (JsonException) { return null; }
    }

    static readonly RuleTable<Player, int[]> IncompleteAtlasPresetsOnEntry = new();

    static bool HasUnavailableAtlasPassives(Player player, IReadOnlyList<ushort> nodes)
    {
        if (nodes.All(node => AtlasPassiveNodes.Find(node) is not null)) return false;
        var active = AtlasClusterPassives.ActiveJewels(player, nodes);
        return nodes.Any(node => AtlasPassiveNodes.Find(node) is null && !AtlasClusterPassives.ContainsClusterNode(active, node));
    }

    static List<List<ushort>> StoredAtlasPresets(Player player, SavedAccountAtlasPassives? account) =>
        account?.Presets ?? CharacterSaves.Load(CharacterName(player))?.AtlasPassivePresets ?? [];

    static bool AtlasPresetNeedsReload(Player player, int preset, IReadOnlyList<ushort> saved)
    {
        if (HasUnavailableAtlasPassives(player, saved)) return true;
        if (IncompleteAtlasPresetsOnEntry.TryGetValue(player, out var incomplete)) return incomplete.Contains(preset);
        // Hot reload discards the entry snapshot. Restored data alone cannot restore nodes filtered out on login.
        var active = player.Character.AtlasPassives;
        return preset >= active.Length || saved.Any(node => !active[preset].Contains(node));
    }

    public static int[] AtlasPresetsNeedingReload(Player player)
    {
        var saved = StoredAtlasPresets(player, LoadAccountAtlasPassives(PersonalStashOf(player)));
        return [.. Enumerable.Range(0, saved.Count).Where(preset => AtlasPresetNeedsReload(player, preset, saved[preset]))];
    }

    internal sealed class AtlasPassivesCasExhaustedException(string message) : InvalidOperationException(message);

    public static void SaveAccountAtlasPassives(Player player, IReadOnlyList<IReadOnlyList<ushort>> presets, ushort points)
    {
        const int MaxCasAttempts = 32;
        var stash = PersonalStashOf(player);
        for (int attempt = 0; attempt < MaxCasAttempts; attempt++)
        {
            string? beforeRaw = stash.ModuleData(AtlasPassivesKey);
            var previous = StoredAtlasPresets(player, ReadAccountAtlasPassives(beforeRaw));
            // Compute reload preservation outside AccountStash._lock so the callback never touches PlayerInventories._lock or ClusterJewelLayout.
            var preserved = new List<(int Index, List<ushort> Nodes)>();
            for (int i = 0; i < previous.Count; i++)
                if (AtlasPresetNeedsReload(player, i, previous[i]))
                    preserved.Add((i, previous[i]));

            bool committed = false;
            stash.ChangeModuleData(AtlasPassivesKey, current =>
            {
                if (!string.Equals(current, beforeRaw, StringComparison.Ordinal))
                    return null;
                committed = true;
                var saved = new SavedAccountAtlasPassives([.. presets.Select(p => p.ToList())], points);
                foreach (var (index, nodes) in preserved)
                {
                    // Preserve the whole preset: an omitted node may supply points or connect a branch.
                    while (saved.Presets.Count <= index) saved.Presets.Add([]);
                    saved.Presets[index] = nodes;
                }
                return JsonSerializer.Serialize(saved);
            });
            if (committed) return;
        }
        throw new AtlasPassivesCasExhaustedException($"Failed to save account Atlas passives after {MaxCasAttempts} concurrent update attempts.");
    }

    public static string? SelectedAtlasLayout(Player player) =>
        PersonalStashOf(player).ModuleData(AtlasSelectedLayoutKey) is { Length: > 0 } id ? id : null;

    public static void SetSelectedAtlasLayout(Player player, string layoutId) =>
        PersonalStashOf(player).ChangeModuleData(AtlasSelectedLayoutKey, _ => layoutId);

    /// <summary>One-way idempotent migration from legacy per-character Atlas maps/passives into the shared
    /// per-account + per-league stash (<see cref="PersonalStashOf"/>).</summary>
    public static void EnsureAccountAtlasMigrated(Player player)
    {
        string? currentName = CharacterName(player);
        var candidates = new List<string>();
        var seen = new HashSet<string>(Saves.SaveNames);
        if (!string.IsNullOrWhiteSpace(currentName) && seen.Add(currentName))
            candidates.Add(currentName);
        if (!string.IsNullOrWhiteSpace(player.Character.Account) && !string.IsNullOrWhiteSpace(player.Character.League))
        {
            foreach (var ch in CharacterSaves.GetLeagueCharacters(player.Character.Account, player.Character.League, includeDead: true))
                if (seen.Add(ch.Name)) candidates.Add(ch.Name);
        }
        if (candidates.Count == 0) return;
        // A name listed in another case is this character's, renamed, once no character and no save has it: a rename
        // moves the save along.
        bool Migrated(HashSet<string> names, string c) => names.Contains(c)
            || names.Any(n => string.Equals(n, c, StringComparison.OrdinalIgnoreCase)
                && CharacterSaves.LookupCharacter(n) is null && !CharacterSaves.EverSaved(n));

        var stash = PersonalStashOf(player);
        var migratedAlready = ReadCsvSet(stash.ModuleData(AtlasMigratedCharsKey), Saves.SaveNames);
        var pending = candidates.Where(c => !Migrated(migratedAlready, c)).ToList();
        if (pending.Count == 0) return;

        Saves.Atomically(() =>
        {
            var migrated = ReadCsvSet(stash.ModuleData(AtlasMigratedCharsKey), Saves.SaveNames);
            var todo = pending.Where(c => !Migrated(migrated, c)).ToList();
            if (todo.Count == 0) return;

            var completed = ReadCsvSet(stash.ModuleData("completed"), StringComparer.Ordinal);
            bool hasAccountBonus = stash.ModuleData("atlas.bonusCompleted") is not null;
            var bonus = ReadCsvSet(stash.ModuleData("atlas.bonusCompleted") ?? stash.ModuleData("completed"), StringComparer.Ordinal);
            var witnessed = ReadCsvSet(stash.ModuleData("atlas.mavenWitnessed"), StringComparer.OrdinalIgnoreCase);

            var currentPassives = LoadAccountAtlasPassives(stash);
            var adoptedPresets = currentPassives?.Presets ?? [[], [], []];
            while (adoptedPresets.Count < 3) adoptedPresets.Add([]);
            ushort maxPoints = currentPassives?.Points ?? 0;
            bool hasAccountNodes = adoptedPresets.Any(p => p.Count > 0);
            int bestNodeCount = 0;
            ushort bestNodePoints = 0;
            string? bestCharForMeta = null;

            long respecSum = ushort.TryParse(stash.ModuleData(AtlasRespecKey), out ushort curRespec) ? curRespec : 0;
            byte maxTangle = byte.TryParse(stash.ModuleData("atlas.tangleProgress"), out byte curTangle) ? curTangle : (byte)0;
            byte maxCleansing = byte.TryParse(stash.ModuleData("atlas.cleansingProgress"), out byte curCleansing) ? curCleansing : (byte)0;
            bool anyCompletedChanged = false, anyBonusChanged = false, anyWitnessedChanged = false;
            bool anyPassivesChanged = false, anyRespecChanged = false;
            byte nextTangle = maxTangle, nextCleansing = maxCleansing;
            string? layout = stash.ModuleData(AtlasSelectedLayoutKey);

            Dictionary<string, string>? mergedScry = null;
            string? scryJson = stash.ModuleData("atlas.scryLinks");
            if (!string.IsNullOrWhiteSpace(scryJson))
                try { mergedScry = JsonSerializer.Deserialize<Dictionary<string, string>>(scryJson); } catch (JsonException) { }

            string? memoryLines = stash.ModuleData("atlas.memoryLines");
            string? nextMemoryId = stash.ModuleData("atlas.nextMemoryLineId");
            string? shapedRegions = stash.ModuleData("atlas.shapedRegions");
            string? vaultCursor = stash.ModuleData("atlas.vaultCursor");
            string? selectedTarget = stash.ModuleData("atlas.selectedTarget");

            foreach (string ch in todo)
            {
                var save = CharacterSaves.Load(ch);
                string? chCompleted = CharacterSaves.ModuleData(ch, "completed");
                if (!string.IsNullOrWhiteSpace(chCompleted))
                {
                    int before = completed.Count;
                    completed.UnionWith(chCompleted.Split(',', StringSplitOptions.RemoveEmptyEntries));
                    if (completed.Count != before) anyCompletedChanged = true;
                }
                string? chBonus = CharacterSaves.ModuleData(ch, "atlas.bonusCompleted") ?? chCompleted;
                if (!string.IsNullOrWhiteSpace(chBonus))
                {
                    int before = bonus.Count;
                    bonus.UnionWith(chBonus.Split(',', StringSplitOptions.RemoveEmptyEntries));
                    if (bonus.Count != before) anyBonusChanged = true;
                }
                string? chWitnessed = CharacterSaves.ModuleData(ch, "atlas.mavenWitnessed");
                if (!string.IsNullOrWhiteSpace(chWitnessed))
                {
                    int before = witnessed.Count;
                    witnessed.UnionWith(chWitnessed.Split(',', StringSplitOptions.RemoveEmptyEntries));
                    if (witnessed.Count != before) anyWitnessedChanged = true;
                }
                if (byte.TryParse(CharacterSaves.ModuleData(ch, "atlas.tangleProgress"), out byte t) && t > nextTangle) nextTangle = t;
                if (byte.TryParse(CharacterSaves.ModuleData(ch, "atlas.cleansingProgress"), out byte cl) && cl > nextCleansing) nextCleansing = cl;

                if (CharacterSaves.ModuleData(ch, "atlas.scryLinks") is { Length: > 0 } chScry)
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<Dictionary<string, string>>(chScry) is { Count: > 0 } parsed)
                        {
                            mergedScry ??= new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (var kv in parsed)
                                mergedScry.TryAdd(kv.Key, kv.Value);
                        }
                    }
                    catch (JsonException) { }
                }

                if (string.IsNullOrWhiteSpace(memoryLines) && CharacterSaves.ModuleData(ch, "atlas.memoryLines") is { Length: > 0 } ml)
                    memoryLines = ml;
                if (string.IsNullOrWhiteSpace(nextMemoryId) && CharacterSaves.ModuleData(ch, "atlas.nextMemoryLineId") is { Length: > 0 } nmi)
                    nextMemoryId = nmi;
                if (string.IsNullOrWhiteSpace(shapedRegions) && CharacterSaves.ModuleData(ch, "atlas.shapedRegions") is { Length: > 0 } sr)
                    shapedRegions = sr;
                if (string.IsNullOrWhiteSpace(vaultCursor) && CharacterSaves.ModuleData(ch, "atlas.vaultCursor") is { Length: > 0 } vc)
                    vaultCursor = vc;
                if (string.IsNullOrWhiteSpace(selectedTarget) && CharacterSaves.ModuleData(ch, "atlas.selectedTarget") is { Length: > 0 } st)
                    selectedTarget = st;

                if (ushort.TryParse(CharacterSaves.ModuleData(ch, AtlasRespecKey), out ushort chRespec) && chRespec > 0)
                {
                    respecSum += chRespec;
                    anyRespecChanged = true;
                }

                ushort chPoints = save?.AtlasPassivePoints ?? 0;
                if (chPoints > maxPoints) { maxPoints = chPoints; anyPassivesChanged = true; }
                if (string.IsNullOrWhiteSpace(layout) && !string.IsNullOrWhiteSpace(save?.SelectedAtlasLayout))
                    layout = save!.SelectedAtlasLayout;

                var chPresets = save?.AtlasPassivePresets;
                int chNodes = chPresets?.Sum(p => p.Count) ?? 0;
                if (!hasAccountNodes && chPresets is { Count: > 0 } && (chNodes > bestNodeCount || (chNodes == bestNodeCount && chPoints > bestNodePoints)))
                {
                    bestNodeCount = chNodes;
                    bestNodePoints = chPoints;
                    bestCharForMeta = ch;
                    adoptedPresets = [[], [], []];
                    for (int i = 0; i < 3; i++)
                        adoptedPresets[i] = i < chPresets.Count ? [.. chPresets[i]] : [];
                    anyPassivesChanged = true;
                }
                migrated.Add(ch);
            }

            if (anyCompletedChanged)
                stash.ChangeModuleData("completed", _ => string.Join(',', completed.Order(StringComparer.Ordinal)));
            if (anyBonusChanged || (!hasAccountBonus && bonus.Count > 0))
                stash.ChangeModuleData("atlas.bonusCompleted", _ => string.Join(',', bonus.Order(StringComparer.Ordinal)));
            if (anyWitnessedChanged)
                stash.ChangeModuleData("atlas.mavenWitnessed", _ => string.Join(',', witnessed.Order(StringComparer.OrdinalIgnoreCase)));
            if (nextTangle != maxTangle)
                stash.ChangeModuleData("atlas.tangleProgress", _ => nextTangle.ToString());
            if (nextCleansing != maxCleansing)
                stash.ChangeModuleData("atlas.cleansingProgress", _ => nextCleansing.ToString());
            if (mergedScry is { Count: > 0 } && stash.ModuleData("atlas.scryLinks") != JsonSerializer.Serialize(mergedScry))
                stash.ChangeModuleData("atlas.scryLinks", _ => JsonSerializer.Serialize(mergedScry));
            if (string.IsNullOrWhiteSpace(stash.ModuleData("atlas.memoryLines")) && !string.IsNullOrWhiteSpace(memoryLines))
                stash.ChangeModuleData("atlas.memoryLines", _ => memoryLines);
            if (string.IsNullOrWhiteSpace(stash.ModuleData("atlas.nextMemoryLineId")) && !string.IsNullOrWhiteSpace(nextMemoryId))
                stash.ChangeModuleData("atlas.nextMemoryLineId", _ => nextMemoryId);
            if (string.IsNullOrWhiteSpace(stash.ModuleData("atlas.shapedRegions")) && !string.IsNullOrWhiteSpace(shapedRegions))
                stash.ChangeModuleData("atlas.shapedRegions", _ => shapedRegions);
            if (string.IsNullOrWhiteSpace(stash.ModuleData("atlas.vaultCursor")) && !string.IsNullOrWhiteSpace(vaultCursor))
                stash.ChangeModuleData("atlas.vaultCursor", _ => vaultCursor);
            if (string.IsNullOrWhiteSpace(stash.ModuleData("atlas.selectedTarget")) && !string.IsNullOrWhiteSpace(selectedTarget))
                stash.ChangeModuleData("atlas.selectedTarget", _ => selectedTarget);
            if (string.IsNullOrWhiteSpace(stash.ModuleData(AtlasSelectedLayoutKey)) && !string.IsNullOrWhiteSpace(layout))
                stash.ChangeModuleData(AtlasSelectedLayoutKey, _ => layout);
            if (anyRespecChanged)
                stash.ChangeModuleData(AtlasRespecKey, _ => ((ushort)Math.Clamp(respecSum, 0, ushort.MaxValue)).ToString());
            if (anyPassivesChanged)
                stash.ChangeModuleData(AtlasPassivesKey, _ => JsonSerializer.Serialize(new SavedAccountAtlasPassives(adoptedPresets, maxPoints)));
            if (bestCharForMeta is not null)
            {
                if (string.IsNullOrWhiteSpace(stash.ModuleData(AtlasActiveKey))
                    && CharacterSaves.ModuleData(bestCharForMeta, AtlasActiveKey) is { Length: > 0 } active)
                    stash.ChangeModuleData(AtlasActiveKey, _ => active);
                if (string.IsNullOrWhiteSpace(stash.ModuleData(AtlasFreeResetKey))
                    && CharacterSaves.ModuleData(bestCharForMeta, AtlasFreeResetKey) is { Length: > 0 } freeReset)
                    stash.ChangeModuleData(AtlasFreeResetKey, _ => freeReset);
                for (int i = 0; i < 3; i++)
                    if (string.IsNullOrWhiteSpace(stash.ModuleData(AtlasTreeNameKey(i)))
                        && CharacterSaves.ModuleData(bestCharForMeta, AtlasTreeNameKey(i)) is { Length: > 0 } name)
                        stash.ChangeModuleData(AtlasTreeNameKey(i), _ => name);
            }
            stash.ChangeModuleData(AtlasMigratedCharsKey, _ => string.Join(',', migrated.Order(StringComparer.OrdinalIgnoreCase)));
        });
    }

    static HashSet<string> ReadCsvSet(string? raw, IEqualityComparer<string> comparer) =>
        (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(comparer);

    // One Atlas preset, sorted (the client diffs and binary-searches the list): u28 the respec points, u2a the points
    // before what allocated nodes grant. Bit 0 is set only when the character has an unused free full reset.
    // Mod-provided Atlas trees (e.g. Atlas Tree Expansion) deduct their spent points from u2a so vanilla & expansion share one pool.
    public static byte[] AtlasSlots(Player player, int preset) => AtlasSlots(player, preset, player.Character.AtlasPassivePoints);

    /// <summary>As above, with <paramref name="total"/> points instead of the character's (an intermediate count).</summary>
    public static byte[] AtlasSlots(Player player, int preset, ushort total)
    {
        int extraSpent = GameEvents.ResolveAtlasExtraPointsSpent(player, preset);
        ushort effectiveTotal = extraSpent <= 0
            ? total
            : (ushort)Math.Max(0, total - extraSpent);
        return InstanceEntities.PassiveSlots(AtlasRespecPoints(player), effectiveTotal,
            (byte)((1 << (2 + preset)) | (HasAtlasFreeReset(player) ? InstanceEntities.PassiveFreeResetFlag : 0)),
            [.. player.Character.AtlasPassives[preset].Order()]);
    }

    /// <summary>The three presets, the active one last: a single-preset 0x3d also makes that preset the client's active
    /// one, which the client never changes by itself.</summary>
    public static IEnumerable<(string Log, byte[] Message)> AtlasPresetMessages(Player player, string label)
    {
        int active = AtlasActivePreset(player);
        foreach (int preset in Enumerable.Range(0, player.Character.AtlasPassives.Length).Where(p => p != active).Append(active))
            yield return ($"0x003d {label}: Atlas preset {preset}{(preset == active ? " (active)" : "")}, " +
                $"{player.Character.AtlasPassives[preset].Count}/{player.Character.AtlasPassivePoints} points, {AtlasRespecPoints(player)} respec",
                AtlasSlots(player, preset));
    }

    public static async Task SendAtlasSlots(Player player,
        string label)
    {
        foreach (var (log, message) in AtlasPresetMessages(player, label))
            await Send(player, message, log);
    }

    /// <summary>The allocated Atlas passives' composed stats of the active preset (applying Small node effect scaling,
    /// Wandering Path / Grand Design notable/small suppression, per-notable pack size, and HardMode tree selection).</summary>
    public static Dictionary<uint, int> AtlasStats(Player player)
    {
        int preset = AtlasActivePreset(player);
        if (preset < 0 || preset >= player.Character.AtlasPassives.Length) return [];
        var allocated = player.Character.AtlasPassives[preset];
        if (allocated.Count == 0) return [];
        var league = LeagueFor(player);
        var catalog = league.HardMode ? HardModeAtlasPassives : AtlasPassiveNodes;
        return global::AtlasStats.Compose(AtlasClusterPassives.Resolve(catalog, CharacterName(player), allocated, league));
    }

    /// <summary>Only for manual encounter rolls. ExtraTerrainFeatures.LeagueStruct already adds the primary
    /// bonus at CoreLeagues +177 before multiplying by the encounter's increased chance.</summary>
    public static int AdditionalLeagueChance(string areaId, int league, IReadOnlyDictionary<uint, int>? stats, int specific)
    {
        if (stats is null) return specific;
        long added = (long)stats.GetValueOrDefault(Stat.MapLeagueContentAdditionalChancePct) + specific;
        int primary = stats.GetValueOrDefault(Stat.MapPrimaryLeagueContentAdditionalChancePct);
        if (primary != 0 && ServerLevels.IsMapArea(areaId)
            && GameServer.Core.ClientTables.TableOrEmpty("CoreLeagues").Row(league)?.BoolOrNull("__col17") == true)
            added += primary;
        return ActorScale.Saturate(added);
    }

    /// <summary>The stats of the area the player is in that league mechanics read: a map's own (its affixes, scarabs and
    /// fragments) and, in a map, the Atlas passives'. Uses <see cref="InstanceState.KeptAreaStats"/> directly when
    /// populated so Atlas passives are never double-counted on top of composed map area stats.</summary>
    public static Dictionary<uint, int> AreaLeagueStats(Player player)
    {
        bool randomMap = MapDevices.IsRandomLeagueMapArea(player.Layout.Hash);
        if (MapRunOf(player) is not { } map)
            return randomMap ? AtlasStats(player) : [];
        if (player.Instance?.KeptAreaStats is { } kept)
            return new(kept);
        var stats = new Dictionary<uint, int>(map.Mods.Stats);
        if (map.Atlas && randomMap)
        {
            var (atlas, _, _, _) = LoadMapAtlas(player.Character.League, map.Owner, map.Mods, player.Seed);
            foreach (var (name, value) in atlas) stats[name] = stats.GetValueOrDefault(name) + value;
        }
        return stats;
    }
}
