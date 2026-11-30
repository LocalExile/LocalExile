using System.Text.RegularExpressions;

namespace GameServer.Gateway.Tests;

/// <summary>Per-connection, per-area, and per-monster state in <c>Modules/Core/Game/</c> must use
/// <c>RuleTable&lt;TKey, TValue&gt;</c> or <c>Store&lt;TKey, TValue&gt;</c> (<c>Modules/Core/Game/RuleTable.cs</c>)
/// instead of a raw <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey, TValue}"/> so module
/// hot-reload empties it on unload. Existing legacy tables are grandfathered below by file and member name; any new
/// runtime table must use <c>RuleTable</c> or <c>Store</c>.</summary>
public sealed class RuleTableUsageTests
{
    static readonly Regex RawCwt = new(@"\bConditionalWeakTable\s*<\s*([^,>]+)", RegexOptions.Compiled);

    // Static catalog/item data caches that do not hold live connection/area/monster state across reloads.
    static readonly Regex SafeKeyType = new(
        @"^(?:SkillCatalog|ItemCatalog|ModCatalog|MonsterCatalog(?:\.\w+)?|MapMods|Item)$|^(?:IReadOnlyList|IReadOnlyDictionary)<",
        RegexOptions.Compiled);

    // Grandfathered legacy ConditionalWeakTable fields in Modules/Core/Game/ (migrate to RuleTable when touching them).
    static readonly (string File, string Name)[] Grandfathered =
    [
        ("Modules/Core/Game/AreaSetup.cs", "Running"),
        ("Modules/Core/Game/Combat/AreaMovement.cs", "AreaWalks"),
        ("Modules/Core/Game/Combat/ClientEntityGrid.cs", "AreaGrids"),
        ("Modules/Core/Game/Combat/Combat.cs", "ChannelEnds"),
        ("Modules/Core/Game/Combat/DeathsOath.cs", "DeathAuras"),
        ("Modules/Core/Game/Combat/KillExplosions.cs", "AreaCursedCorpses"),
        ("Modules/Core/Game/Combat/Pins.cs", "PinnedUntil"),
        ("Modules/Core/Game/Combat/PlayerDebuffs.cs", "DebuffsOf"),
        ("Modules/Core/Game/Combat/Resources/RadiantFaith.cs", "MinionRadiantFaithStates"),
        ("Modules/Core/Game/Combat/Resources/VaalSouls.cs", "VaalRefreshCaches"),
        ("Modules/Core/Game/Combat/StationaryCollision.Rules.cs", "Fixtures"),
        ("Modules/Core/Game/Monster/BossKits.cs", "States"),
        ("Modules/Core/Game/Monster/Golems.cs", "MinionSaveLocks"),
        ("Modules/Core/Game/Monster/MinionOutcomes.cs", "MinionKillAfterwards"),
        ("Modules/Core/Game/Monster/Mods/EssenceBuffs.cs", "BuffApplied"),
        ("Modules/Core/Game/Monster/Mods/EssenceHorror.cs", "HorrorCharges"),
        ("Modules/Core/Game/Monster/Mods/EssenceHorror.cs", "MaelstromTrails"),
        ("Modules/Core/Game/Monster/Mods/EssenceHysteria.cs", "HysteriaGround"),
        ("Modules/Core/Game/Monster/Mods/EssenceMisery.cs", "ProximityShields"),
        ("Modules/Core/Game/Monster/Mods/EssenceOrbs.cs", "OrbBodies"),
        ("Modules/Core/Game/Monster/Mods/EssenceTotems.cs", "TotemCasts"),
        ("Modules/Core/Game/Monster/MonsterAiCadence.cs", "monsters"),
        ("Modules/Core/Game/Monster/MonsterAiSystem.cs", "AreaAis"),
        ("Modules/Core/Game/Monster/MonsterAiSystem.cs", "AreaStatBuffSyncs"),
        ("Modules/Core/Game/Monster/MonsterContactSystem.cs", "AreaContacts"),
        ("Modules/Core/Game/Monster/MonsterSkills.cs", "MonsterBuffs"),
        ("Modules/Core/Game/Monster/Monsters.Population.cs", "InstancePackCache"),
        ("Modules/Core/Game/Monster/Monsters.Population.cs", "PopulationsAhead"),
        ("Modules/Core/Game/Monster/SharedMonsters.cs", "Shown"),
        ("Modules/Core/Game/Passive/PassiveGrantedSkills.Rules.cs", "PassiveSpiderGrantCaches"),
        ("Modules/Core/Game/Passive/PassiveGrantedSkills.Rules.cs", "RelicTriggerCaches"),
        ("Modules/Core/Game/Projectile/Projectiles.cs", "totemActors"),
        ("Modules/Core/Game/Skill/AttackHands.cs", "Logs"),
        ("Modules/Core/Game/Skill/CausticClouds.cs", "Remainders"),
        ("Modules/Core/Game/Skill/ConversionTrap.cs", "ConvertedMonsters"),
        ("Modules/Core/Game/Skill/HostileGrounds.cs", "GroundHolders"),
        ("Modules/Core/Game/Skill/PlayerStatsCache.cs", "FrameStatsOf"),
        ("Modules/Core/Game/Skill/ToxicPods.cs", "dotRemainders"),
        ("Modules/Core/Game/World/HideoutMapDevice.cs", "MapDeviceButtons"),
        ("Modules/Core/Game/World/MapSulphite.cs", "Placements"),
        ("Modules/Core/Game/World/OwnedZones.cs", "ZoneTables"),
        ("Modules/Core/Game/World/Travel.cs", "byPlayer"),
    ];

    [Fact]
    public void Game_module_uses_RuleTable_instead_of_raw_ConditionalWeakTable()
    {
        string gameRoot = Path.Combine(TestEnvironment.Repository, "Modules", "Core", "Game");
        var found = new List<string>();
        foreach (string path in Directory.EnumerateFiles(gameRoot, "*.cs", SearchOption.AllDirectories))
        {
            string file = Path.GetRelativePath(TestEnvironment.Repository, path).Replace('\\', '/');
            if (file == "Modules/Core/Game/RuleTable.cs" || file.Split('/').Any(part => part is "bin" or "obj"))
                continue;
            foreach (var (line, number) in File.ReadLines(path).Select((l, i) => (l, i + 1)))
            {
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal))
                    continue;
                string code = line.Split("//", 2)[0];
                if (code.Contains("RuleTable<", StringComparison.Ordinal))
                    continue;
                var match = RawCwt.Match(code);
                if (!match.Success) continue;
                if (SafeKeyType.IsMatch(match.Groups[1].Value.Trim())) continue;
                if (Grandfathered.Any(g => g.File == file && code.Contains(g.Name, StringComparison.Ordinal))) continue;
                found.Add($"{file}:{number}: {line.Trim()}");
            }
        }

        Assert.True(found.Count == 0,
            "Use RuleTable<TKey, TValue> or Store<TKey, TValue> (Modules/Core/Game/RuleTable.cs) instead of a raw " +
            "ConditionalWeakTable so module hot-reload empties it on unload:\n" + string.Join('\n', found));
    }
}
