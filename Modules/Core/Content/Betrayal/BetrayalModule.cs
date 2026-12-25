using GameServer.Core.Protocol.Instance;
using GameServer.Data.Ggpk;
using GameServer.Modding;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Betrayal: Jun's mission in map areas. A new instance rolls it from the map's master-mission stats
/// (<see cref="BetrayalPlan.Rolled"/>). Its four divisions share the encounter's member and choice flow
/// (<see cref="BetrayalEncounter"/>); the two terrain jobs use the fort and laboratory supplied by the level generator.
/// </summary>
public sealed class BetrayalModule : IModule
{
    readonly BetrayalEncounter encounter = new();

    const int MasterNinjaCop = 343, VaultExterior = 363, SafehouseJun = 364;
    static bool terrainAvailable;

    /// <summary>This module's game data, built when it loads.</summary>
    public static void LoadData()
    {
        BetrayalTables.LoadGameData();
        BetrayalSpawners.Load();
        terrainAvailable = File.Exists(GamePack.DefaultFile) && GamePack.Default.TryRead("Data/BetrayalJobs.datc64") is not null
            && GamePack.Default.TryRead("Data/BetrayalForts.datc64") is not null;
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        GameEvents.MapOpening.Add(id, Opening);
        GameHooks.PlanSafehouseAnomaly.Add(id, Safehouses.Invitation);
        GameHooks.MapPortalRefusal.Add(id, Safehouses.PortalRefusal);
        GameHooks.AreaStatsComposed.Add(id, PlanTerrain);
        GameEvents.FeatureFilled.Add(id, (_, feature) => feature == BetrayalTables.LaboratoryFeature);
        module.Lifetime.Own(new Cleanup(encounter.Clear));
        module.Lifetime.Own(MonsterModEffects.HandOverMore([], [], [Stat.MonsterDamageTakenPlusPctFinalFromLerp]));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        // Jun in town, on a raid, in the hideout, as MasterNinjaCop, at the vault and in a safehouse.
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Row is >= 338 and <= 340 or MasterNinjaCop or VaultExterior or SafehouseJun
            || npc.Id.StartsWith("Metadata/NPC/League/Betrayal/CadiroBetrayal", StringComparison.Ordinal)));
        module.Lifetime.Own(Quests.Register(id, [new BetrayalQuests()]));
        GameEvents.ExtraTownNpcs.Add(id, BetrayalQuests.ExtraTownNpcs);
        GameEvents.AreaPopulated.Add(id, encounter.Place);
        GameEvents.PlayerEntered.Add(id, encounter.Entered);
        GameEvents.TransferResolved.Add(id, (player, _, result) =>
        {
            if (!result.Ok) encounter.BindFort(player);
            return Task.CompletedTask;
        });
        GameEvents.PlayerLeaving.Add(id, (player, _) => encounter.CancelInteractions(player));
        GameEvents.PlayerDied.Add(id, (player, _) => encounter.PlayerDied(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => encounter.Has(player) ? encounter.Advance(player, seconds) : Task.CompletedTask));
        GameEvents.PlayerEntered.Add(id, Safehouses.EnterField);
        GameEvents.ObjectUse.Add(id, Safehouses.UseField);
        GameEvents.ObjectUse.Add(id, encounter.Use);
        GameEvents.Kill.Add(id, encounter.Killed);
        GameEvents.Drops.Add(id, BetrayalEncounter.OnDrops);
        GameEvents.InventoryChanged.Add(id, Unveiling.Changed);
        GameEvents.PlayerLeaving.Add(id, (player, _) => Unveiling.Forget(player));
        GameEvents.ItemCurrencyEffect.Add(id, VeiledOrbs.Effect);
        GameEvents.NpcOption.Add(id, Unveiling.OnNpcOption);
        GameEvents.NpcOption.Add(id, Investigation.OnNpcOption);
        Cadiro.Register(id);
        BetrayalEncounter.RegisterTimedRewards(id);
        module.Lifetime.Own(MemberSkills.Register());
        module.Lifetime.Own(MonsterKitHooks.AddEffectFilter(BetrayalEncounter.ScientistSkill));
        module.Lifetime.Own(MonsterKitHooks.AddStateTransitions(SyndicateBanner.Initial));
        module.Lifetime.Own(MonsterKitHooks.AddStateTransitions(BetrayalEncounter.MapBossStaff));
        module.Lifetime.Own(MonsterKitHooks.AddActionLifecycleObserver(BetrayalEncounter.EngageMapBoss));
        module.Lifetime.Own(MonsterKitHooks.AddContactOwner(BetrayalEncounter.OwnContact));
        InstanceEvents.TerrainPluginStates.Add(id, Safehouses.Terrain);
        GameEvents.Packet(BetrayalEncounter.CraftId).Add(id, encounter.CraftRequest);
        GameEvents.RulesetEvent.Add(id, Investigation.OnRulesetEvent);
        GameEvents.Packet(Investigation.RequestId).Add(id, (player, _) => Investigation.Show(player));
        GameEvents.Packet(Investigation.ChooseId).Add(id, encounter.Reply);
        GameEvents.MapCompleted.Add(id, Investigation.OnMapCompleted);
        GameEvents.Packet(Safehouses.OpenId).Add(id, Safehouses.Open);
        GameEvents.InventoryRefusal.Add(id, Unveiling.Refusal);
        GameEvents.Packet(Unveiling.MoveId).Add(id, Unveiling.Move);
        GameEvents.Packet(InstanceUnveiling.RequestId).Add(id, (player, _) => Unveiling.Request(player));
        GameEvents.Packet(InstanceUnveiling.ChooseId).Add(id, (player, bytes) =>
            bytes.Length >= 3 ? Unveiling.Choose(player, bytes[2]) : Task.FromResult(false));
    }

    internal static void PlanTerrain(AreaStatsRequest request, Dictionary<uint, int> stats)
    {
        if (!terrainAvailable || BetrayalTables.Members.Count == 0 || stats.ContainsKey(Stat.BetrayalJobIndex)) return;
        if (request.Map is not { } map)
        {
            // QuestStates 1129 expects a fort. -1 is the generator's single-fort case.
            // Compose it before 0x1d so every party member builds the same room.
            string? area = AreaTransitionCatalog.IdOf(request.Area);
            if (area is not ("2_9_3" or "2_9_5") || LeagueChances.Forced("Betrayal") is < 100
                || !BetrayalPlan.Rolled(area, stats, false, Random.Shared, request.HardMode, forced: 100)) return;
            var online = InGame.Keys.FirstOrDefault(p => !p.Closed
                && string.Equals(CharacterName(p), request.Character, StringComparison.OrdinalIgnoreCase));
            bool completed = online != null
                ? online.Character.LeagueQuestFlags.Contains(BetrayalEncounter.CampaignCompleteLeagueFlag)
                : CharacterSaves.AccountOf(request.Character) is { } account
                    && AccountStash.For(AccountStash.Key(account, request.League), request.HardMode ? HardModeItems : Items)
                        .LeagueQuestFlags.Contains(BetrayalEncounter.CampaignCompleteLeagueFlag);
            if (!completed) stats[Stat.BetrayalJobIndex] = -1;
            return;
        }
        if (request.Area != map.Area.Hash16 || !MapDevices.IsRandomLeagueMapArea(request.Area)) return;

        var rng = new Random(unchecked((int)request.Seed) ^ 0x4a756e21);
        bool rolled = BetrayalPlan.Rolled(map.Area.Id, stats, isMap: true, rng, request.HardMode,
            BetrayalPlan.ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")));
        var third = rng.Next(2) == 0 ? BetrayalTables.Job.Transportation : BetrayalTables.Job.Fortification;
        stats[Stat.BetrayalJobIndex] = rolled ? BetrayalPlan.JobBit(third)
            | BetrayalPlan.JobBit(BetrayalTables.Job.Research) | BetrayalPlan.JobBit(BetrayalTables.Job.Intervention) : 0;
    }

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && request.Opening is { } opening && MapDevices.IsMapArea(opening.Area.Hash16)
            && BetrayalTables.Members.Count > 0 && BetrayalTables.AssassinationRules is not null) request.HandledContent.Add("Betrayal");
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
