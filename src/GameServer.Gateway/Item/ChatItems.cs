using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Items linked in chat as they travel through a chat server: the saved form, not the client's bytes, since a chat
/// server is open to anyone and the client stops at an item it cannot read. Each Gateway builds the bytes itself, from what
/// its own game data knows.</summary>
public static class ChatItems
{
    const int MaxSockets = 6;
    const int MaxItemDepth = 8;

    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static string Write(Item item, ItemCatalog catalog) => JsonSerializer.Serialize(CharacterSaves.ToSaved(item, catalog.Mods), Options);

    /// <summary>The bytes for the client, or null for what this game data does not know or an item could not be.</summary>
    public static byte[]? Wire(string written, ItemCatalog catalog)
    {
        try
        {
            if (JsonSerializer.Deserialize<CharacterSaves.SavedItem>(written, Options) is not { } saved
                || !Possible(saved, catalog, socketable: true)) return null;
            // A link from an older gateway must show the sender's jewel, even inside a socket.
            return CharacterSaves.FromSaved(Known(saved, catalog), catalog, recoverEmptyEyes: false).Wire();
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidDataException
            or ArgumentException or InvalidOperationException or OverflowException) { return null; }
    }

    // What FromSaved takes on trust from a save of this server.
    static bool Possible(CharacterSaves.SavedItem item, ItemCatalog catalog, bool socketable, int depth = 1)
    {
        // Bound the whole item tree before Known and FromSaved walk the same children.
        if (depth > MaxItemDepth || !Enum.IsDefined(item.Rarity)) return false;
        if (item.Mods?.Any(m => m is not { Id: not null, Values: not null } || !Enum.IsDefined(m.Section)) == true)
            return false;
        if (!CompleteComponents(item, catalog)) return false;
        var sockets = item.Sockets ?? [];
        if (sockets.Count > (socketable ? MaxSockets : 0)) return false;
        if (item.Links is { } links && (links.Contains((byte)0) || links.Sum(n => n) != sockets.Count)) return false;
        if (item.OriginalItem is { } original && !Possible(original, catalog, socketable, depth + 1)) return false;
        if (item.SkinTransferSource is { } donor
            && (!socketable || donor.SkinTransferSource is not null
                || !Possible(donor, catalog, socketable: true, depth + 1))) return false;
        return sockets.All(s => s is not null && Enum.IsDefined(s.Colour)
            && (s.Gem is null || Possible(s.Gem, catalog, socketable: false, depth + 1)));
    }

    // A component may be absent, but its writer expects every required list and entry when present.
    static bool CompleteComponents(CharacterSaves.SavedItem item, ItemCatalog catalog)
    {
        if (item.IncursionTemple is { Rooms: null }) return false;
        // The client derives the reward payload size and Expedition stat counts from its tables.
        if (item.UltimatumTrial is { } trial)
        {
            var rewards = ClientTables.TableOrNull("UltimatumItemisedRewards");
            if (trial.Modifiers is null || rewards is null
                || !rewards.By("HASH16")[trial.Reward].Any(r => r.Int("RewardType") == trial.RewardType))
                return false;
        }
        if (item.RitualEncounter is { } ritual
            && (ritual.Monsters is null || ritual.Monsters.Any(m => m is null))) return false;
        if (item.ExpeditionSaga is { } saga)
        {
            if (saga.Areas is null) return false;
            foreach (var area in saga.Areas)
            {
                if (area?.Implicits is null) return false;
                foreach (var mod in area.Implicits)
                    if (mod?.Values is null || catalog.Mods.ByHash(mod.Hash) is not { } row
                        || mod.Values.Count != row.Stats.Count) return false;
            }
        }
        if (item.HeistBlueprint is { } blueprint)
        {
            if (blueprint.Wings is null) return false;
            foreach (var wing in blueprint.Wings)
            {
                if (wing is not { Jobs: not null, Crew: not null, Rooms: not null }) return false;
                if (wing.Jobs.Any(j => j is null) || wing.Rooms.Any(r => r is null)) return false;
            }
        }
        if (item.MercenaryContract is { } contract
            && (contract.Mercenary?.Skills is null || contract.Mercenary.Skills.Any(s => s?.SupportHashes16 is null)))
            return false;
        return true;
    }

    static CharacterSaves.SavedItem Known(CharacterSaves.SavedItem item, ItemCatalog catalog) => item with
    {
        Visual = item.Visual is ushort visual && catalog.IsVisual(visual) ? visual : null,
        Name = item.Name is { } name && name.All(catalog.IsWord) ? name : null,
        AlternateQualityType = item.AlternateQualityType is byte quality && catalog.IsAlternateQuality(quality) ? quality : null,
        GemVariant = catalog.ByHash(item.Type) is { } type && catalog.Gem(type) is { } gem && item.GemVariant >= 0 && item.GemVariant < gem.Variants.Count ? item.GemVariant : 0,
        Sockets = item.Sockets?.Select(s => s with { Gem = s.Gem is null ? null : Known(s.Gem, catalog) }).ToList(),
        OriginalItem = item.OriginalItem is null ? null : Known(item.OriginalItem, catalog),
        SkinTransferSource = item.SkinTransferSource is null ? null : Known(item.SkinTransferSource, catalog),
    };
}
