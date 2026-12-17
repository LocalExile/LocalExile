using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>
/// Active effects granted by mods on worn items. The mod's GrantedEffectsPerLevelKeys name exact rows; those rows,
/// not translated item text, supply the effect, level and mode identity. Supports are retained for the support
/// resolver, while <see cref="For"/> exposes every grant so later trigger, minion, aspect and temporary-state owners
/// can use the same source identity without placing a non-executable skill in the player's Actor.
/// </summary>
public sealed class WornGrantedSkills(SkillCatalog skills, ModCatalog mods, bool ruthless, string folder,
    IReadOnlyDictionary<string, string>? legacyGrantMods, IReadOnlyDictionary<uint, int>? statGrantRows)
{
    public WornGrantedSkills(SkillCatalog skills, ModCatalog mods, bool ruthless = false, string folder = "data",
        IReadOnlyDictionary<string, string>? legacyGrantMods = null)
        : this(skills, mods, ruthless, folder, legacyGrantMods, statGrantRows: null) { }

    /// <summary>
    /// One item-granted effect source. <paramref name="Socket"/> is a negative synthetic host slot, so an active gem
    /// in the same item, another grant on the item and the same effect on another host cannot collide. It remains
    /// stable while the host item and its mod order remain present.
    /// </summary>
    public readonly record struct Grant(uint Host, int Socket, int ModRow, string ModId, int EffectsPerLevelRow,
        int Effect, string EffectId, int Level, bool ManuallyCast, bool Support, bool Ruthless)
    {
        public (uint Host, int Socket, int Effect) Identity => (Host, Socket, Effect);
    }

    readonly record struct Template(int ModRow, string ModId, int EffectsPerLevelRow, int Effect,
        string EffectId, int Level, bool ManuallyCast, bool Support, ushort? PreferredMod = null, int StatIndex = -1);

    readonly Dictionary<ushort, Template[]> _byHash = Load(skills, mods, ruthless, folder, legacyGrantMods, statGrantRows);
    readonly IndexedSupportGems indexedSupports = new("IndexableSupportGems");
    readonly Dictionary<ushort, ModCatalog.Mod> indexedSupportMods = LoadIndexedSupportMods(mods);

    /// <summary>Adds linked native grants for items whose persisted modifier only names the first effect.
    /// Each linked grant still uses its native level and source modifier. An explicitly present modifier wins.</summary>
    public WornGrantedSkills(SkillCatalog skills, ModCatalog mods, IReadOnlyDictionary<string, string[]> linkedGrantMods,
        bool ruthless = false, string folder = "data", IReadOnlyDictionary<string, string>? legacyGrantMods = null,
        IReadOnlyDictionary<uint, int>? statGrantRows = null)
        : this(skills, mods, ruthless, folder, legacyGrantMods, statGrantRows)
    {
        foreach (var (id, linkedIds) in linkedGrantMods)
        {
            if (mods.ById(id) is not { } parent || !_byHash.TryGetValue(parent.Hash, out var originals)) continue;
            var grants = new List<Template>(originals);
            foreach (string linkedId in linkedIds)
                if (mods.ById(linkedId) is { } linked && _byHash.TryGetValue(linked.Hash, out var templates))
                    foreach (var template in templates)
                        grants.Add(template with { PreferredMod = linked.Hash });
            _byHash[parent.Hash] = [.. grants];
        }
    }

    /// <summary>
    /// Every active and support grant on these equipped hosts, in equipment then mod order. The caller decides which
    /// sources are active and executable; keeping all of them here preserves their identities while an item is inactive.
    /// </summary>
    public IReadOnlyList<Grant> For(IReadOnlyList<(byte Row, InventoryItem Item)> equipment) => For(equipment, active: null);

    /// <summary>
    /// Every active and support grant on these equipped hosts, in equipment then mod order. A reflecting ring
    /// (<see cref="Stat.LocalRingDuplicateOtherRing"/>, Kalandra's Touch) in <see cref="PlayerInventories.Ring1"/> or
    /// <see cref="PlayerInventories.Ring2"/> grants the opposite ring's item-granted skills under its own host identity
    /// when both rings are <paramref name="active"/> (or <paramref name="active"/> is null) and the opposite ring does
    /// not also reflect.
    /// </summary>
    public IReadOnlyList<Grant> For(IReadOnlyList<(byte Row, InventoryItem Item)> equipment, Func<InventoryItem, bool>? active)
    {
        InventoryItem? leftRing = null, rightRing = null;
        for (int i = 0; i < equipment.Count; i++)
        {
            var (row, worn) = equipment[i];
            if (row == PlayerInventories.Ring1) leftRing = worn;
            else if (row == PlayerInventories.Ring2) rightRing = worn;
        }
        bool leftReflects = leftRing is not null && ReflectsOtherRing(leftRing.Item);
        bool rightReflects = rightRing is not null && ReflectsOtherRing(rightRing.Item);
        bool ringsReflect = leftRing is not null && rightRing is not null && leftReflects != rightReflects
            && (active is null || (active(leftRing) && active(rightRing)));

        var result = new List<Grant>();
        foreach (var (row, item) in equipment.OrderBy(e => e.Row))
        {
            Item source = item.Item;
            if (ReflectsOtherRing(source))
            {
                if (!ringsReflect || row is not (PlayerInventories.Ring1 or PlayerInventories.Ring2))
                    continue;
                source = (row == PlayerInventories.Ring1 ? rightRing! : leftRing!).Item;
            }
            int sourceSlot = 0;
            var allMods = ItemModStats.AllMods(source);
            for (int modIndex = 0; modIndex < allMods.Count; modIndex++)
            {
                var itemMod = allMods[modIndex];
                foreach (var template in _byHash.GetValueOrDefault(itemMod.Hash) ?? [])
                {
                    if (template.StatIndex >= 0 && (template.StatIndex >= itemMod.Values.Count
                        || itemMod.Values[template.StatIndex] <= 0)) continue;
                    if (template.PreferredMod is ushort preferred)
                    {
                        bool hasPreferred = false;
                        for (int j = 0; j < allMods.Count; j++)
                            if (allMods[j].Hash == preferred) { hasPreferred = true; break; }
                        if (hasPreferred) continue;
                    }
                    // One synthetic socket per host/GEPL occurrence. It is unaffected by another host, active gem
                    // socket or passive node and is unique even if an item carries the same mod twice.
                    int socket = -1 - sourceSlot++;
                    result.Add(new(item.Id, socket, template.ModRow, template.ModId, template.EffectsPerLevelRow,
                        template.Effect, template.EffectId, template.Level, template.ManuallyCast, template.Support, ruthless));
                }
                if (!indexedSupportMods.TryGetValue(itemMod.Hash, out var definition)) continue;
                foreach (var (effects, level) in indexedSupports.Rolls(definition, itemMod.Values))
                {
                    int socket = -1 - sourceSlot++;
                    foreach (int effect in effects)
                        if (!skills.IsSupportEffect(effect) && skills.EffectId(effect) is { } effectId
                            && skills.FindByRow(0, effect, level) is { } granted)
                            result.Add(new(item.Id, socket, definition.Row, definition.Id, (int)granted.EffectsPerLevelRow,
                                effect, effectId, level, skills.IsManuallyCasted(effect), false, ruthless));
                }
            }
        }
        return result;
    }

    bool ReflectsOtherRing(Item item)
    {
        var itemMods = item.Mods;
        for (int i = 0; i < itemMods.Count; i++)
        {
            if (mods.ByHash(itemMods[i].Hash) is not { } mod) continue;
            var stats = mod.Stats;
            for (int j = 0; j < stats.Count; j++)
                if (stats[j].Id == Stat.LocalRingDuplicateOtherRing)
                    return true;
        }
        return false;
    }

    /// <summary>Whether this exact host/mod/GEPL source is still on the supplied equipment snapshot.</summary>
    public bool StillWorn(Grant grant, IReadOnlyList<(byte Row, InventoryItem Item)> equipment) =>
        StillWorn(grant, equipment, active: null);

    /// <summary>Whether this exact host/mod/GEPL source is still on the supplied equipment snapshot.</summary>
    public bool StillWorn(Grant grant, IReadOnlyList<(byte Row, InventoryItem Item)> equipment, Func<InventoryItem, bool>? active) =>
        For(equipment, active).Any(current => current.Identity == grant.Identity
            && current.EffectsPerLevelRow == grant.EffectsPerLevelRow && current.Level == grant.Level);

    static Dictionary<ushort, ModCatalog.Mod> LoadIndexedSupportMods(ModCatalog mods)
    {
        var result = new Dictionary<ushort, ModCatalog.Mod>();
        foreach (var mod in mods.All)
            if (IndexedSupportGems.IsIndexedSupportMod(mod) && mods.ByHash(mod.Hash) == mod)
                result.TryAdd(mod.Hash, mod);
        return result;
    }

    static Dictionary<ushort, Template[]> Load(SkillCatalog skills, ModCatalog mods, bool ruthless, string folder,
        IReadOnlyDictionary<string, string>? legacyGrantMods, IReadOnlyDictionary<uint, int>? statGrantRows)
    {
        var result = new Dictionary<ushort, Template[]>();
        foreach (var mod in mods.All)
        {
            var rows = ruthless && mod.RuthlessGrantedEffectLevels.Count > 0
                ? mod.RuthlessGrantedEffectLevels : mod.GrantedEffectLevels;
            List<Template>? grants = null;
            foreach (int row in rows)
            {
                // Mods reference exact GEPL rows. HardMode uses GrantedEffectRuthless when it is nonempty and otherwise
                // preserves the normal rows; GemEffects' regular-to-HardMode map resolves gem names, not item mods.
                if (skills.EffectsPerLevel(row) is not { } level || skills.EffectId(level.Effect) is not { } effectId)
                    continue;
                (grants ??= []).Add(new(mod.Row, mod.Id, row, level.Effect, effectId, level.Level,
                    skills.IsManuallyCasted(level.Effect), skills.IsSupportEffect(level.Effect)));
            }
            if (statGrantRows is { Count: > 0 })
                for (int i = 0; i < mod.Stats.Count; i++)
                {
                    if (!statGrantRows.TryGetValue(mod.Stats[i].Id, out int row) || rows.Contains(row)
                        || skills.EffectsPerLevel(row) is not { } level || skills.EffectId(level.Effect) is not { } effectId)
                        continue;
                    (grants ??= []).Add(new(mod.Row, mod.Id, row, level.Effect, effectId, level.Level,
                        skills.IsManuallyCasted(level.Effect), skills.IsSupportEffect(level.Effect), StatIndex: i));
                }
            if (grants is not null) result.TryAdd(mod.Hash, [.. grants]);
        }
        if (legacyGrantMods is not null)
            foreach (var (legacyId, nativeId) in legacyGrantMods)
            {
                var legacy = mods.All.FirstOrDefault(mod => mod.Id == legacyId);
                var native = mods.All.FirstOrDefault(mod => mod.Id == nativeId);
                if (legacy is not null && native is not null && result.TryGetValue(native.Hash, out var templates))
                    result.TryAdd(legacy.Hash, [.. templates.Select(template => template with
                        { ModRow = legacy.Row, ModId = legacy.Id, PreferredMod = native.Hash })]);
            }
        return result;
    }
}

/// <summary>Resolves both native effects of an indexed support and the modifier's rolled level.</summary>
public sealed class IndexedSupportGems(string table)
{
    const string RollIndex = "local_random_support_gem_index";
    const string RollLevel = "local_random_support_gem_level";
    readonly Dictionary<int, int[]> byIndex = Load(table);

    public IReadOnlyList<int> Effects(int index) => byIndex.GetValueOrDefault(index) ?? [];

    internal static bool IsIndexedSupportMod(ModCatalog.Mod mod) =>
        mod.Stats.Any(stat => stat.Name.StartsWith(RollIndex, StringComparison.Ordinal));

    public IEnumerable<(IReadOnlyList<int> Effects, int Level)> Rolls(ModCatalog.Mod mod, IReadOnlyList<int> values)
    {
        int count = Math.Min(mod.Stats.Count, values.Count);
        for (int i = 0; i < count; i++)
        {
            string name = mod.Stats[i].Name;
            if (!name.StartsWith(RollIndex, StringComparison.Ordinal) || !byIndex.TryGetValue(values[i], out var effects)
                || Program.Stats.Key(RollLevel + name[RollIndex.Length..]) is not uint levelKey) continue;
            for (int j = 0; j < count; j++)
                if (mod.Stats[j].Id == levelKey)
                {
                    if (values[j] > 0) yield return (effects, values[j]);
                    break;
                }
        }
    }

    static Dictionary<int, int[]> Load(string table)
    {
        var result = new Dictionary<int, int[]>();
        if (ClientTables.TableOrNull(table) is not { } indexes
            || ClientTables.TableOrNull("SkillGems") is not { } gems
            || ClientTables.TableOrNull("GemEffects") is not { } effects) return result;
        foreach (var row in indexes)
            if (row.IntOrNull("Index") is int index && row.IntOrNull("SupportGem") is int gem and >= 0 && gem < gems.Count
                && gems[gem].Ints("GemVariants").FirstOrDefault(-1) is int variant and >= 0 && variant < effects.Count
                && effects[variant].IntOrNull("GrantedEffect") is int primary and >= 0)
            {
                int secondary = effects[variant].IntOrNull("GrantedEffect2") ?? -1;
                result.TryAdd(index, secondary >= 0 ? [primary, secondary] : [primary]);
            }
        return result;
    }
}
