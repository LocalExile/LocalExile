using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Blight;

/// <summary>Blight's pump defence (<see cref="BlightEncounter"/>), Sister Cassia, anointing, Oil Extractor, and Blight unique spores.</summary>
public sealed class BlightModule : IModule
{
    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    /// <summary>This module's game data, built when it loads, before the Gateway listens. Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        BlightTables.Load();
        BlightAnointing.LoadData();
    }

    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        GameEvents.ItemEnchantingQuery.Add(id, BlightAnointing.Enchantings);
        var encounter = new BlightEncounter();
        module.Lifetime.Own(new Cleanup(() =>
        {
            encounter.SaveForReload();
            encounter.Runs.Clear();
            BlightTowers.ClearAllImbuements();
            BlightEncounter.ClearBlightreach();
            BlightSpores.ClearAll();
            BlightChests.ClearCache();
            BlightedMapRules.Clear();
        }));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        // The official header (0x1d) lists BlightRules on a map with a Blight encounter; the layout's pumps decide it.
        module.Lifetime.Own(GameEvents.AreaRuleset.Add(id, BlightEncounter.HeaderRuleset));

        module.Lifetime.Own(GameEvents.MapOpening.Add(id, BlightEncounter.OnMapOpening));
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id == BlightTables.CassiaWildVariety
            || npc.Id.StartsWith("Metadata/NPC/League/Blight/", StringComparison.Ordinal)));
        // Town Cassia from Oriath fountain.arm L132 (2_11_town) and Karui Shores camp.arm L164 (2_11_endgame_town).
        module.Lifetime.Own(GameEvents.ExtraTownNpcs.Add(id, player => player.Layout.Hash switch
        {
            StashCatalog.Oriath => TownNpcs.PlacementsFor(player, new TownNpcs.Line("Metadata/NPC/League/Blight/BlightBuilder", 381, 331, -0.806705f)),
            StashCatalog.KaruiShores => TownNpcs.PlacementsFor(player, new TownNpcs.Line("Metadata/NPC/League/Blight/BlightBuilder", 760, 569, 1.53253f)),
            _ => [],
        }));
        module.Lifetime.Own(GameEvents.NpcTalk.Add(id, BlightCassia.OnNpcTalk));
        module.Lifetime.Own(GameEvents.NpcOption.Add(id, BlightAnointing.OnNpcOption));
        module.Lifetime.Own(GameEvents.PlayerEntered.Add(id, encounter.Enter));
        module.Lifetime.Own(GameEvents.MapRewardRequirement.Add(id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteBlights && encounter.AllPumpsDefended(player)));
        // Spawn Hideout Cassia on ClientReady (after SpawnTownNpcs, HideoutReady, and QuestObjects PlayerEntered)
        // so all quest-engine hideout NPCs and stations are already placed.
        module.Lifetime.Own(GameEvents.ClientReady.Add(id, BlightCassia.SpawnInHideout));
        // Pump defence tick only runs in maps or areas with a BlightPump; spore/fungal tick skips in O(1) when unused.
        module.Lifetime.Own(GameEvents.AreaTick.Add(id, start =>
        {
            bool mayDefend = encounter.MayHaveDefence(start);
            return async (player, dt) =>
            {
                if (mayDefend) await encounter.Step(player);
                await BlightSpores.Tick(player, dt);
                await BlightedMapRules.Tick(player);
            };
        }));
        module.Lifetime.Own(GameEvents.ObjectUse.Add(id, encounter.Use));
        module.Lifetime.Own(GameEvents.Packet(InstanceBlight.TowerBuildId).Add(id, (player, bytes) => encounter.Build(player, bytes)));
        module.Lifetime.Own(GameEvents.Packet(InstanceBlight.FastForwardId).Add(id, (player, bytes) => encounter.FastForward(player, bytes)));
        module.Lifetime.Own(GameEvents.Packet(InstanceBlight.AnointId).Add(id, BlightAnointing.HandleAnoint));
        module.Lifetime.Own(GameEvents.Packet(InstanceBlight.AnointMoveId).Add(id, BlightAnointing.HandleQuickMove));
        module.Lifetime.Own(GameEvents.Packet(InstanceItems.UseItemOnId).Add(id, BlightAnointing.HandleOilExtractorPacket));
        module.Lifetime.Own(GameEvents.InventoryPlacementRefusal.Add(id, BlightAnointing.ValidateCraftingPlacement));
        module.Lifetime.Own(GameEvents.InventoryPlacementRefusal.Add(id, BlightedMapRules.PlacementRefusal));
        module.Lifetime.Own(GameHooks.AreaStatsComposed.Add(id, BlightedMapRules.DropOtherContent));
        module.Lifetime.Own(GameEvents.InventoryChanged.Add(id, async (player, row) =>
        {
            await BlightChests.GiveDeviceMapsALayout(player, row);
            await BlightedMapRules.ShowRefusal(player, row);
        }));
        module.Lifetime.Own(GameEvents.MapDeviceOpened.Add(id, async player =>
        {
            await BlightChests.GiveDeviceMapsALayout(player, PlayerInventories.MapDevice);
            await BlightedMapRules.ShowRefusal(player, PlayerInventories.MapDevice, opened: true);
        }));
        module.Lifetime.Own(GameEvents.Kill.Add(id, kill =>
        {
            BlightSpores.OnKill(kill);
            if (encounter.Credit(kill) is { } paid) kill.Later(() => BlightEncounter.SendResource(kill.Player, paid));
        }));
        module.Lifetime.Own(GameEvents.OutgoingDamage.Add(id, encounter.OnOutgoingDamage));
        module.Lifetime.Own(GameEvents.PlayerHitMonster.Add(id, encounter.OnPlayerHit));
        module.Lifetime.Own(GameEvents.Drops.Add(id, encounter.OnDrops));
        module.Lifetime.Own(GameEvents.PlayerStatSources.Add(id, (player, stats) =>
        {
            BlightTowers.ApplyPlayerImbuement(player, stats);
            BlightSpores.ApplyStats(player, stats);
            return stats;
        }));
        module.Lifetime.Own(GameEvents.PlayerLeaving.Add(id, async (player, _) =>
        {
            await BlightTowers.ClearPlayerImbuement(player);
            await BlightSpores.ClearPlayer(player);
        }));
    }
}
