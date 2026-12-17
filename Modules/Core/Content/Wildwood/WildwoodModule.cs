using GameServer.Modding;

namespace GameServer.Modules.Wildwood;

/// <summary>
/// Core 3.29 Viridian Wildwood module: Twisted Burrow spawns in T16+ maps, in-instance <c>AzmeriLeagueArea</c>
/// terrain via <c>AzmeriPlugin</c>, <c>AzmeriRules</c> (<c>0x91</c>) darkness/fuel/wisp loop, core 3.29 clearing
/// phenomena, native Wildwood uniques, and mod-agnostic hooks for Phase 2 (<c>mods/affliction</c>).
/// </summary>
public sealed class WildwoodModule : IModule
{
    public static WildwoodSettings Settings { get; private set; } = WildwoodSettings.Default;

    readonly WildwoodPhenomena _phenomena = new();
    readonly WildwoodEncounter _encounter;

    public WildwoodModule()
    {
        _encounter = new WildwoodEncounter(_phenomena, () => Settings);
    }

    sealed class Cleanup(Action clean) : IDisposable { public void Dispose() => clean(); }

    public static void LoadData() => WildwoodTables.LoadGameData();

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        Settings = module.Settings<WildwoodSettings>();
        LoadData();
        string id = module.Manifest.Id;

        WildwoodEvents.ReadWispsImpl = _encounter.ReadWisps;
        WildwoodEvents.SpendWispsImpl = _encounter.TrySpendWisps;

        module.Lifetime.Own(new Cleanup(() =>
        {
            WildwoodEvents.ReadWispsImpl = null;
            WildwoodEvents.SpendWispsImpl = null;
            _encounter.Clear();
            _phenomena.Clear();
        }));

        InstanceEvents.TerrainPluginStates.Add(id, _encounter.PlanTerrain);
        GameEvents.MapOpening.Add(id, Opening);
        GameEvents.AreaRuleset.Add(id, _encounter.HeaderRuleset);
        module.Lifetime.Own(RegisterDeliriumPauseSource(_encounter.IsActiveDeliriumPause));

        GameEvents.AreaPopulated.Add(id, _encounter.Populated);
        GameEvents.PlayerEntered.Add(id, _encounter.Entered);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) =>
            _encounter.Has(player) ? _encounter.Advance(player, seconds) : _phenomena.TickPlayerBuffsAsync(player)));
        GameEvents.ObjectUse.Add(id, _encounter.OnUse);
        GameEvents.RulesetAction(WildwoodTables.RulesetRow ?? AzmeriRuleset.RulesetRow).Add(id, _encounter.OnRulesetAction);

        GameEvents.PlayerStatSources.Add(id, _phenomena.AddPlayerStats);
        GameEvents.Experience.Add(id, _phenomena.ApplyExperience);
        GameEvents.Drops.Add(id, roll => _phenomena.ApplyDrops(roll, _encounter.IsInsideWildwood));
        GameEvents.PlayerDeath.Add(id, _encounter.OnDeath);
        GameEvents.PlayerLeaving.Add(id, (player, _) => _encounter.Leaving(player));
    }

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && request.Opening is { } opening
            && MapDevices.IsMapArea(opening.Area.Hash16)
            && opening.Mods.Get(Stat.MapAzmeriLeague) > 0
            && WildwoodTables.PluginId is not null
            && WildwoodTables.RulesetRow is not null)
            request.HandledContent.Add("Azmeri");
    }
}
