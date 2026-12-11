

/// <summary>
/// Where new skills go on the skill bar (S→C 0x53, Agents/docs/protocol/11-skills.md §11). A saved bar maps each slot
/// to an effect, a specific gem effect, an action, or an empty string (<see cref="CharacterSaves.Save.SkillBar"/>).
/// Only empty slots take new skills.
/// </summary>
public static class SkillBarLayout
{
    /// <summary>The left mouse button: the default attack's slot on a new bar.</summary>
    public const int AttackSlot = 0;

    /// <summary>The slots in the order new skills take them: the right mouse button (2), Q W E R T (3–7), the middle mouse
    /// button (1), then the rest.</summary>
    public static readonly int[] FillOrder = [2, 3, 4, 5, 6, 7, 1, 8, 9, 10, 11, 12];

    const string UnassignedKey = "Game.SkillBar.Unassigned";
    const string UnassignedKeySet2 = "Game.SkillBar.Unassigned.Set2";
    const string GemPrefix = "Gem/";

    static string UnassignedKeyFor(byte weaponSet) => weaponSet == 1 ? UnassignedKeySet2 : UnassignedKey;

    internal static string GemBinding(Guid gem, string effect) => $"{GemPrefix}{gem:N}/{effect}";

    internal static string? BoundGemEffect(string entry) => TryGemBinding(entry, out _, out var effect) ? effect : null;

    internal static bool TryGemBinding(string entry, out Guid id, out string effect)
    {
        int separator = GemPrefix.Length + 32;
        id = default;
        effect = "";
        if (entry.Length <= separator + 1 || !entry.StartsWith(GemPrefix, StringComparison.Ordinal)
            || entry[separator] != '/' || !Guid.TryParseExact(entry.AsSpan(GemPrefix.Length, 32), "N", out id)) return false;
        effect = entry[(separator + 1)..];
        return true;
    }

    public static HashSet<string> Unassigned(CharacterSaves.Save? save) =>
        Unassigned(save, weaponSet: 0);

    public static HashSet<string> Unassigned(CharacterSaves.Save? save, byte weaponSet) =>
        (save?.ModuleData?.GetValueOrDefault(UnassignedKeyFor(weaponSet)) ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    public static void Bind(string character, byte slot, string entry) =>
        Bind(character, slot, entry, weaponSet: 0);

    public static void Bind(string character, byte slot, string entry, byte weaponSet)
    {
        Saves.Atomically(() =>
        {
            var save = CharacterSaves.Load(character);
            string? previous = CharacterSaves.SkillBarForSet(save, weaponSet).GetValueOrDefault(slot);
            var unassigned = Unassigned(save, weaponSet);
            string effect = BoundGemEffect(entry) ?? entry;
            bool changed = unassigned.Remove(effect);
            if (!string.IsNullOrEmpty(previous) && !previous.StartsWith("Action/"))
            {
                string previousEffect = BoundGemEffect(previous) ?? previous;
                if (previousEffect != effect) changed |= unassigned.Add(previousEffect);
            }
            if (changed) CharacterSaves.ChangeModuleData(character, UnassignedKeyFor(weaponSet), _ => string.Join('|', unassigned.Order()));
            CharacterSaves.SetSkillBar(character, slot, entry, weaponSet);
            return true;
        });
    }

    /// <summary>
    /// The entries to add to <paramref name="bar"/>: the default attack on the left mouse button when that slot was never
    /// set, and each of <paramref name="skills"/> that is nowhere on the bar on the first empty slot of
    /// <see cref="FillOrder"/>. A slot is empty when it was never set, or holds a skill
    /// <paramref name="has"/> says the character no longer has (its gem left the equipment).
    /// </summary>
    public static List<(int Slot, string Entry)> Fill(IReadOnlyDictionary<int, string> bar, string attack, IEnumerable<string> skills,
        Func<string, bool> has)
    {
        var added = new List<(int Slot, string Entry)>();
        if (!bar.ContainsKey(AttackSlot)) added.Add((AttackSlot, attack));
        bool Empty(int slot) => added.All(a => a.Slot != slot) && (!bar.TryGetValue(slot, out var entry) || entry.Length > 0 && !has(entry));
        foreach (var skill in skills.Distinct().Where(s => !bar.Values.Contains(s)))
            if (FillOrder.FirstOrDefault(Empty, -1) is int slot and >= 0)
                added.Add((slot, skill));
        return added;
    }
}
