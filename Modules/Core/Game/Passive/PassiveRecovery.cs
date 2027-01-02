using System.Text.Json;

public static partial class Game
{
    static readonly RuleTable<Player, List<string>> PassiveRecoveryNotices = new();

    static void RecordPassiveRecovery(Player player, string tree, ushort[] removed)
    {
        Console.WriteLine($"[gateway] {CharacterName(player)}: {tree} refunded unavailable nodes {string.Join(", ", removed)}");
        PassiveRecoveryNotices.GetOrCreateValue(player).Add(
            $"{tree} refunded {removed.Length} unavailable or disconnected passive allocations. No refund points were spent.");
    }

    internal static async Task ReportPassiveRecovery(Player player)
    {
        if (!PassiveRecoveryNotices.TryGetValue(player, out var messages)) return;
        PassiveRecoveryNotices.Remove(player);
        foreach (string message in messages) await PlayerOf(player).Tell(message);
    }

    // Point budgets already subtract allocated nodes. Persisting the smaller set once is the entire refund.
    // A tattoo on an ordinary, voluntarily refunded passive stays attached as usual.
    static void RecoverSavedPassives(Player player, CharacterSaves.Save save, ushort[] removed)
    {
        var character = CharacterName(player);
        var state = player.Character;
        foreach (ushort id in removed)
        {
            state.Tattoos.Remove(id);
            state.TattooKeystones.Remove(id);
        }
        Saves.Atomically(() =>
        {
            CharacterSaves.SetMainAscendancy(character, state.MainAscendancy, state.Passives, state.MasteryEffects,
                expected: CharacterSaves.PassiveProgressSnapshot.From(save));
            CharacterSaves.SetTattoos(character, state.Tattoos, state.TattooKeystones);
            CharacterSaves.ChangeModuleData(character, "passives.recovery.v1", _ => JsonSerializer.Serialize(new
            {
                AscendancyCatalog.Revision, Removed = removed, save.MasteryEffects, save.Tattoos, save.TattooKeystones
            }));
        });
        RecordPassiveRecovery(player, "Character tree", removed);
    }

    internal static List<ushort>? RecoverAtlasPreset(AtlasPassives tree, List<ushort> saved)
    {
        var links = tree.Links;
        if (!tree.Loaded || !links.ContainsKey(AtlasPassives.StartGraphId)
            || !saved.Any(id => tree.Find(id) is null)) return null;
        // Disagreement between the graph and the client table is a data problem. Keep this preset read-only.
        if (saved.Any(id => (tree.Find(id) is not null) != links.ContainsKey(id))) return null;
        var known = saved.Where(id => tree.Find(id) is not null).ToList();
        var reached = AtlasPassives.Reached(known, links, AtlasPassives.StartGraphId);
        return [.. known.Where(reached.Contains)];
    }

    static SavedAccountAtlasPassives? RecoverAccountAtlas(Player player)
    {
        var stash = PersonalStashOf(player);
        var atlas = LoadAccountAtlasPassives(stash);
        if (atlas is null || !atlas.Presets.Any(p => HasUnavailableAtlasPassives(player, p))) return atlas;
        return Saves.Atomically(() =>
        {
            // Re-read under the account save lock so a concurrent edit of another preset survives.
            var current = LoadAccountAtlasPassives(stash);
            if (current is null) return null;
            bool changed = false;
            for (int i = 0; i < Math.Min(current.Presets.Count, player.Character.AtlasPassives.Length); i++)
            {
                var saved = current.Presets[i];
                // Presets are account-wide, but jewels belong to one character. Presets holding any node in an Atlas
                // cluster socket's reserved 39-id block (including nested medium/small offsets 12..38) are excluded
                // from auto-recovery so another character's login never prunes them.
                if (Passives.AtlasJewelSlots.Any(pair => saved.Contains(pair.Value)
                    && Passives.ClusterBlockBase(pair.Key) is int block
                    && saved.Any(id => id >= block && id < block + PassiveTree.ClusterBlockSize && AtlasPassiveNodes.Find(id) is null))) continue;
                if (RecoverAtlasPreset(AtlasPassiveNodes, saved) is not { } kept) continue;
                stash.ChangeModuleData($"atlas.recovery.v1.{i}", _ => JsonSerializer.Serialize(new
                    { AscendancyCatalog.Revision, Nodes = saved }));
                current.Presets[i] = kept;
                RecordPassiveRecovery(player, $"Atlas preset {i + 1}", saved.Except(kept).ToArray());
                changed = true;
            }
            if (changed) stash.ChangeModuleData(AtlasPassivesKey, _ => JsonSerializer.Serialize(current));
            return current;
        });
    }
}
