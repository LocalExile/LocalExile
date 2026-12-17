using GameServer.Modding;

namespace GameServer.Modules.Abyss;

/// <summary>
/// Abyss: a crack in the ground that opens into a pit. A new instance rolls CoreLeagues row 9 at its WorldAreaLeagueChances
/// +0x44 chance and the map's stats (<see cref="AbyssEncounter.Rolled"/>) when its monsters are placed and, with a roll,
/// plans one encounter on the lattice around an encounter spot (<see cref="AbyssEncounter"/>). The encounter belongs to the
/// area instance. Agents/docs/game/league-encounters.md.
/// </summary>
public sealed class AbyssModule : IModule
{
    readonly AbyssEncounter _encounter = new();

    public static void LoadData() { AbyssTables.LoadGameData(); AbyssScarabs.Load(); AbyssLich.LoadGameData(); }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(_encounter.Clear));
        module.Lifetime.Own(new Cleanup(AbyssEncounter.CleanupLichBeams));
        module.Lifetime.Own(RegisterDeliriumPauseSource(_encounter.IsActivePause));
        GameEvents.MapOpening.Add(id, AbyssScarabs.Opening);
        GameEvents.MapOpening.Add(id, AbyssZorath.Opening);
        GameEvents.AreaPopulated.Add(id, area =>
        {
            if (_encounter.Place(area) is { } why) module.Log(why);
            return Task.CompletedTask;
        });
        GameEvents.AreaPopulated.Add(id, AbyssCrystalSpires.Populated);
        GameEvents.PlayerEntered.Add(id, _encounter.Entered);
        GameEvents.TransferFailed.Add(id, _encounter.ReconcileDepthGates);
        GameEvents.PlayerEntered.Add(id, AbyssBloodline.Entered);
        GameEvents.PlayerEntered.Add(id, AbyssPinnacle.Entered);
        GameEvents.ObjectUse.Add(id, AbyssPinnacle.OnUse);
        GameEvents.Packet(AbyssPinnacle.ObjectTaskAction).Add(id, AbyssPinnacle.OnTask);
        GameEvents.PlayerEntered.Add(id, AbyssReclamation.Entered);
        GameEvents.Packet(AbyssPinnacle.ObjectTaskAction).Add(id, AbyssReclamation.OnTask);
        GameEvents.ObjectUse.Add(id, AbyssReclamation.OnUse);
        GameEvents.InventoryPlacementRefusal.Add(id, AbyssReclamation.Refusal);
        GameEvents.PlayerEntered.Add(id, AbyssLich.Entered);
        GameEvents.MapRewardRequirement.Add(id, (player, stat) =>
            stat == Stat.MapReliquaryMustCompleteAbysses && _encounter.AllCompleted(player));
        GameEvents.PlayerLeaving.Add(id, (player, _) => _encounter.KeepBodies(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => _encounter.Tick(player, seconds)));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(AbyssZorath.Arena, AbyssZorath.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea("AbyssLeagueBoss", AbyssEncounter.AdvanceLichBeams));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(AbyssCrystalSpires.Arena, AbyssCrystalSpires.Tick));
        GameEvents.Kill.Add(id, _encounter.Killed);
        GameEvents.Experience.Add(id, _encounter.OnExperience);
        GameEvents.Kill.Add(id, AbyssBloodline.Killed);
        GameEvents.Kill.Add(id, AbyssLich.Killed);
        GameEvents.Drops.Add(id, AbyssMirage.Drops);
        GameEvents.MonsterSpawnStats.Add(id, AbyssLich.SpawnStats);
        GameEvents.ObjectUse.Add(id, AbyssBloodline.OnUse);
        GameEvents.ObjectUse.Add(id, AbyssLich.OnUse);
        GameEvents.ObjectUse.Add(id, _encounter.OnUse);
        GameEvents.ChestsOpened.Add(id, _encounter.OpenNear);
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
