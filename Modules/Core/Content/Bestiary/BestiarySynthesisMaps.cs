using GameServer.Core;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// The Synthesis unique maps the Blood Altar's "Synthesis Unique Map" recipe (EinharMasterCraftMemoryLine7) makes. The unique
/// tables hold only Replica Cortex; Cortex and the four Distant Memories are defined here from the client's UniqueMaps rows
/// (their names and ItemVisualIdentity) on Replica Cortex's own map base, with the Synthesis map mods Mods.dat has for them.
/// Encounter-only: nothing else drops them. [ESTIMATE: retail's exact mod lists are not in the client data; these are
/// the Synthesis unique-map mods it names, the monster level overrides as Replica Cortex's.]
/// </summary>
public static class BestiarySynthesisMaps
{
    const string Base = "Metadata/Items/Maps/MapKeyTier1";

    static readonly (string Name, string[] Mods)[] Maps =
    [
        ("Cortex", ["SynthesisUniqueMapsMod_", "MapMonsterLevelOverrideCortex", "MapAddsExtraSynthesisMods", "MapAddsExtraSynthesisSpecialModsCortex"]),
        ("Altered Distant Memory", ["SynthesisUniqueMapsMod_", "MapMonsterLevelOverrideSynthesisGuardian_", "MapAddsExtraSynthesisMods"]),
        ("Augmented Distant Memory", ["SynthesisUniqueMapsMod_", "MapMonsterLevelOverrideSynthesisGuardian_", "MapAddsExtraSynthesisMods"]),
        ("Rewritten Distant Memory", ["SynthesisUniqueMapsMod_", "MapMonsterLevelOverrideSynthesisGuardian_", "MapAddsExtraSynthesisMods"]),
        ("Twisted Distant Memory", ["SynthesisUniqueMapsMod_", "MapMonsterLevelOverrideSynthesisGuardian_", "MapAddsExtraSynthesisMods"]),
    ];

    public static readonly string[] Names = ["Cortex", "Replica Cortex", .. Maps.Skip(1).Select(m => m.Name)];

    /// <summary>Registers the maps the unique tables lack (not one they already define), owned by the module.</summary>
    public static void Register(string owner, UniqueCatalog uniques)
    {
        var visuals = ClientTables.TableOrEmpty("ItemVisualIdentity");
        var rows = ClientTables.TableOrEmpty("UniqueMaps");
        foreach (var (name, mods) in Maps)
        {
            if (uniques.Find(name) is { } known && known.Name == name) continue;
            ushort? visual = rows.FirstOrDefault(r => r.TextOrNull("Name") == name && (r.IntOrNull("__col4") ?? 0) == 0)
                is { Table: not null } row && row.IntOrNull("ItemVisualIdentityKey") is int v && v >= 0 && v < visuals.Count
                && visuals[v].IntOrNull("HASH16") is int h ? (ushort)h : null;
            try
            {
                UniqueCatalog.RegisterOverlay(owner, new UniqueCatalog.Definition(name, Base, mods, ItemLevel: 84, EncounterOnly: true)
                    { VisualIdentityHash = visual });
            }
            catch (ArgumentException ex)
            {
                Console.WriteLine($"[bestiary] Synthesis map {name} not defined: {ex.Message}");
            }
        }
    }
}
