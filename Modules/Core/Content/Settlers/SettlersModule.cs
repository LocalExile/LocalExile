using GameServer.Modding;
using GameServer.Modules.Settlers.Bosses;
using GameServer.Modules.Settlers.MapOres;
using GameServer.Modules.Settlers.Operations;
using GameServer.Modules.Settlers.Town;

namespace GameServer.Modules.Settlers;

/// <summary>
/// Settlers of Kalguur / Kingsmarch module entry point (3.29.3c).
/// Wires Town (<see cref="TownSubsystem"/>), Operations (<see cref="OperationsSubsystem"/>), Map Ores
/// (<see cref="SettlersMapOres"/>), and Boss Arenas (<see cref="SettlersBosses"/>) over one shared authoritative
/// <see cref="TownOperationsBridge"/> backed by <see cref="VillageTownService"/> and <see cref="VillageStore"/>.
/// </summary>
public sealed partial class SettlersModule : IModule
{
    public static SettlersSettings Settings { get; private set; } = SettlersSettings.Default;

    readonly TownOperationsBridge _bridge = new();
    IModuleContext _module = null!;

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    public static void LoadData()
    {
        TownSubsystem.LoadGameData();
        OperationsSubsystem.LoadGameData();
        MapOreTables.LoadGameData();
        SettlersBosses.LoadGameData();
    }

    public void Load(IModuleContext module)
    {
        _module = module;
        Settings = module.Settings<SettlersSettings>();
        LoadData();

        // Install the single authoritative Town <-> Operations <-> MapOres <-> Bosses bridge before registering handlers.
        OperationsSubsystem.SetHost(_bridge);
        module.Lifetime.Own(new Cleanup(() => _bridge.Clear()));

        // 1. Kingsmarch Hub World, Karui Shores Intro/Quests, and Core Idle Town Engine.
        // VillageTownService.SimulateLocked advances ships and banks funded seconds for Mapping/Disenchanting step-by-step.
        TownSubsystem.Register(module);
        // Campaign town Faustus placements from each town room's .arm line (Acts 6–10; Karui Shores stays in TownNpcs).
        const string faustusId = "Metadata/NPC/League/Kalguur/VillageFaustusTown";
        const string faustusModel = "Metadata/NPC/League/Heist/Faustus/Faustus.ao";
        GameEvents.ExtraTownNpcs.Add(module.Manifest.Id, player => player.Layout.Hash switch
        {
            StashCatalog.LioneyesWatchAct6 => TownNpcs.PlacementsFor(player, new TownNpcs.Line(faustusId, 242, 362, -1.12649f, Model: faustusModel, Z: -310.462f)),
            0x2a6d => TownNpcs.PlacementsFor(player, new TownNpcs.Line(faustusId, 55, 385, 1.47594f, Model: faustusModel)),
            0x0334 => TownNpcs.PlacementsFor(player, new TownNpcs.Line(faustusId, 345, 365, -2.14115f, Model: faustusModel)),
            0x23f3 => TownNpcs.PlacementsFor(player, new TownNpcs.Line(faustusId, 326, 202, 1.04833f, Model: faustusModel)),
            StashCatalog.OriathDocks => TownNpcs.PlacementsFor(player, new TownNpcs.Line(faustusId, 617, 321, -1.29781f, Model: faustusModel)),
            _ => [],
        });

        // 2. Shipping, Atlas Map Runners, Rewards Stash, Disenchanting, and Dual-Mode Recombinator.
        OperationsSubsystem.Register(module);

        // 3. Map-Side Ore Deposits (all 5 + Dust Hourglass), Lost Shipments, Starfall Crater Entrance, Scarabs, Atlas, Astrolabe.
        SettlersMapOres.Register(module, _bridge, () => Settings.OreFoundMultiplier);

        // 4. Settlers Boss Arenas (The Black Knight, Admiral Valerius, Sasan the Bandit Lord).
        SettlersBosses.Register(module);
        SettlersBossCallbacks.GetOreFoundMultiplier = () => Settings.OreFoundMultiplier;
        SettlersBossCallbacks.GetBossRewardMultiplier = () => Settings.ShippingRewardMultiplier;
        Func<BossVerisiumClaimedEvent, Task> onBossVerisium = evt =>
        {
            _bridge.GrantResource(evt.Player, VillageResourceKind.PendingVerisiumOre, evt.OreAmount, "boss:black-knight");
            return Task.CompletedTask;
        };
        Func<RescueShipmentEvent, Task> onRescueShipment = evt =>
            OperationsSubsystem.OnPirateBossDefeatedAsync(evt.Player);
        Func<RescueMappersEvent, Task> onRescueMappers = evt =>
            OperationsSubsystem.OnBanditBossDefeatedAsync(evt.Player);
        SettlersBossCallbacks.OnBossVerisiumClaimed += onBossVerisium;
        SettlersBossCallbacks.OnRescueShipment += onRescueShipment;
        SettlersBossCallbacks.OnRescueMappers += onRescueMappers;

        module.Lifetime.Own(new Cleanup(() =>
        {
            SettlersBossCallbacks.OnBossVerisiumClaimed -= onBossVerisium;
            SettlersBossCallbacks.OnRescueShipment -= onRescueShipment;
            SettlersBossCallbacks.OnRescueMappers -= onRescueMappers;
            SettlersBossCallbacks.GetOreFoundMultiplier = static () => 1.0;
            SettlersBossCallbacks.GetBossRewardMultiplier = static () => 1.0;
        }));
    }
}
