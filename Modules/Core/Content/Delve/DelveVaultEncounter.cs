using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    const string VaultType = "Metadata/Terrain/Leagues/Delve/Objects/EncounterControlObjects/AzuriteEncounterControllerTier2";
    // EncounterControllerBase contributes the first five components. Tier2 adds the four-state Transitionable.
    static readonly string[] VaultComponents = ["Positioned", "BaseEvents", "Animated", "StateMachine", "InteractionAction", "Transitionable"];

    sealed record VaultEncounter(uint Id, (int X, int Y) Cell, byte Transition, Func<bool> Current)
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    static bool IsAzuriteVault(byte feature) => feature is >= 14 and <= 17;

    static PlacedTileObject? VaultSite(ServerLevels.Level? scene, (int X, int Y) end) =>
        scene?.RoomObjects.Where(o => o.Type == VaultType)
            .MinBy(o => DelveRailRoute.Distance(end, (o.X, o.Y)));

    static async Task<VaultEncounter> OpenVaultEncounter(IPlayer modPlayer, State state, (int X, int Y) end, Func<bool> valid)
    {
        var player = PlayerOf(modPlayer);
        var site = VaultSite(ServerLevels.For(player.Layout.Id, player.Seed), end)
            ?? throw new InvalidOperationException("The Azurite Vault has no authored encounter controller.");
        var components = QuestObjectTypes.Find(VaultType)?.Components ?? VaultComponents;
        int transition = QuestObject.TransitionableIndex(components);
        if (transition < 0 || !QuestObject.CanSerialize(components, haveStateMachine: true))
            throw new InvalidOperationException("The Azurite Vault controller layout is unsupported.");

        var vault = new VaultEncounter(player.TakeObjectId(), (site.X, site.Y), (byte)transition,
            () => valid() && player.PlayerLife > 0);
        var controller = new QuestObject(site.X, site.Y, components, site.Rotation,
            float.IsFinite(site.Z) ? site.Z : null, TransitionState: 2)
        {
            InteractionFlags = 1,
            StateMachine = new StateMachineData([], 0),
        };
        state.Vault = vault;
        if (!await global::Game.SendWorldCreate(player, vault.Id, InstanceEntities.CreateObject(vault.Id,
                InstanceEntities.ObjectTypeHash(VaultType), controller.Blob()), "Delve Vault ready", valid))
            throw new InvalidOperationException("The Azurite Vault controller did not enter the instance.");
        await global::Game.SendWorldRecord(player, vault.Id, InstanceProtocol.EnterWakeZone(vault.Id), null, valid);
        return vault;
    }

    static Task SetVaultState(Player player, VaultEncounter vault, byte phase, Func<bool> valid) =>
        global::Game.SendWorldRecord(player, vault.Id, InstanceEntities.TransitionableUpdate(vault.Id, vault.Transition, phase),
            $"Delve Vault state {phase}", valid);

    static async Task RemoveVaultEncounter(IPlayer modPlayer, State state)
    {
        var vault = state.Vault;
        state.Vault = null;
        var player = PlayerOf(modPlayer);
        if (vault is not null && !player.Closed && !player.LeavingArea)
            await RemoveSceneObject(modPlayer, vault.Id);
    }
}
