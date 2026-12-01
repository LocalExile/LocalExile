using System.Reflection;
using System.Runtime.CompilerServices;

namespace GameServer.Gateway.Tests;

public sealed class RuleTableUsageTests
{
    // Raw fields that predate the reload guard. Remove each entry when its field migrates.
    static readonly HashSet<string> LegacyFields =
    [
        "AreaSetup.Running",
        "AttackHands.Logs",
        "BossKits.States",
        "ClientEntityGrid.AreaGrids",
        "Game.AreaAis",
        "Game.AreaContacts",
        "Game.AreaCursedCorpses",
        "Game.AreaStatBuffSyncs",
        "Game.AreaWalks",
        "Game.ChannelEnds",
        "Game.ChargeHitSkillStats",
        "Game.ConvertedMonsters",
        "Game.CurrencyPoolsByCatalog",
        "Game.DeathAuras",
        "Game.DebuffsOf",
        "Game.Fixtures",
        "Game.FlaskLocalCache",
        "Game.FrameStatsOf",
        "Game.GroundHolders",
        "Game.InstancePackCache",
        "Game.MapDeviceButtons",
        "Game.MapHexRows",
        "Game.MapModsByStats",
        "Game.MinionKillAfterwards",
        "Game.MinionRadiantFaithStates",
        "Game.MinionSaveLocks",
        "Game.PassiveSpiderGrantCaches",
        "Game.PhysicalGainElementByMap",
        "Game.PinnedUntil",
        "Game.PopulationsAhead",
        "Game.Reflections",
        "Game.RelicTriggerCaches",
        "Game.Shown",
        "Game.VaalRefreshCaches",
        "Game.ZoneTables",
        "Game+InstanceCheckpoints.byPlayer",
        "Game+ProjectileSession.dotRemainders",
        "Game+ProjectileSession.totemActors",
        "Game+ProjectileSession+AreaDamageGrounds.Remainders",
        "MapEssences.BuffApplied",
        "MapEssences.HorrorCharges",
        "MapEssences.HysteriaGround",
        "MapEssences.MaelstromTrails",
        "MapEssences.OrbBodies",
        "MapEssences.ProximityShields",
        "MapEssences.TotemCasts",
        "MapSulphite.Placements",
        "MonsterAiCadence.monsters",
        "MonsterSkills.MonsterBuffs",
        "SpellCastTiming.UnmodifiedCastTime",
    ];

    [Fact]
    public void Game_module_uses_RuleTable_instead_of_raw_ConditionalWeakTable()
    {
        const BindingFlags fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
            | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var raw = new HashSet<string>();
        foreach (var type in typeof(Game).Assembly.GetTypes())
        {
            foreach (var field in type.GetFields(fields))
            {
                if (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>))
                    raw.Add($"{type.FullName}.{field.Name}");
            }
        }

        // RuleTable owns the backing table and clears it on unload.
        raw.Remove($"{typeof(RuleTable<,>).FullName}.table");
        Assert.True(raw.IsSubsetOf(LegacyFields),
            "Use RuleTable or Store for these Game fields so module unload clears their state: "
            + string.Join(", ", raw.Except(LegacyFields).Order()));
        Assert.True(LegacyFields.IsSubsetOf(raw),
            "Remove the exemptions for migrated Game fields: " + string.Join(", ", LegacyFields.Except(raw).Order()));
    }
}
