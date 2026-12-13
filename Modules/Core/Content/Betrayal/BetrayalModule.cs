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

    static bool terrainAvailable;

    /// <summary>This module's game data, built when it loads.</summary>
    public static void LoadData()
    {
        BetrayalTables.LoadGameData();
        terrainAvailable = File.Exists(GamePack.DefaultFile) && GamePack.Default.TryRead("Data/BetrayalJobs.datc64") is not null
            && GamePack.Default.TryRead("Data/BetrayalForts.datc64") is not null;
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        GameEvents.MapOpening.Add(id, Opening);
        GameHooks.AreaStatsComposed.Add(id, PlanTerrain);
        GameEvents.FeatureFilled.Add(id, (_, feature) => feature == BetrayalTables.LaboratoryFeature);
        module.Lifetime.Own(new Cleanup(encounter.Clear));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Betrayal/", StringComparison.Ordinal)));
        module.Lifetime.Own(Quests.Register(id, [new BetrayalQuests()]));
        GameEvents.ExtraTownNpcs.Add(id, BetrayalQuests.ExtraTownNpcs);
        GameEvents.AreaPopulated.Add(id, encounter.Place);
        GameEvents.EnterMessages.Add(id, encounter.EnterMessages);
        GameEvents.PlayerEntered.Add(id, encounter.Entered);
        GameEvents.PlayerDied.Add(id, (player, _) => encounter.PlayerDied(player));
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => encounter.Has(player) ? encounter.Advance(player, seconds) : Task.CompletedTask));
        GameEvents.ObjectUse.Add(id, encounter.Use);
        GameEvents.Kill.Add(id, encounter.Killed);
        module.Lifetime.Own(new Cleanup(Unveiling.Clear));
        GameEvents.ItemCurrencyEffect.Add(id, VeiledOrbs.Effect);
        GameEvents.NpcOption.Add(id, Unveiling.OnNpcOption);
        // LeagueQuestFlags 592 (BetrayalEncounter.JunTutorialCompleteLeagueFlag) gates town Jun's "Invite to Hideout"
        // (NPCTalk 1891), "Veiled Items" (1895), "Syndicate Members" (1900) and "Why Jun Fights" (1901). Retail sets it
        // through the Syndicate board's Investigation (NPCTalk 1916/1918, DispatchRulesetEvent( jun_tutorial_complete )),
        // which needs the board; no NPCTalk row of the campaign sets it. Until the board exists her own campaign content
        // stands in for it: the Act 9 town Introduction (1893) and the Forbidden Vault's "Jun's Secret" (1946).
        GameEvents.NpcOptionPicked.Add(id, async (player, talk) =>
        {
            if (talk.Row is 1893 or 1946 && !player.Character.LeagueQuestFlags.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag))
                await SetLeagueQuestFlags(player, [BetrayalEncounter.JunTutorialCompleteLeagueFlag]);
            return true;
        });
        GameEvents.Packet(InstanceUnveiling.RequestId).Add(id, (player, _) => Unveiling.Request(player));
        GameEvents.Packet(InstanceUnveiling.ChooseId).Add(id, (player, bytes) =>
            bytes.Length >= 3 ? Unveiling.Choose(player, bytes[2]) : Task.FromResult(false));
    }

    internal static void PlanTerrain(AreaStatsRequest request, Dictionary<uint, int> stats)
    {
        if (request.Map is not { } map || request.Area != map.Area.Hash16 || BetrayalTables.Members.Count == 0
            || !MapDevices.IsRandomLeagueMapArea(request.Area) || stats.ContainsKey(Stat.BetrayalJobIndex) || !terrainAvailable) return;

        var rng = new Random(unchecked((int)request.Seed) ^ 0x4a756e21);
        bool rolled = BetrayalPlan.Rolled(map.Area.Id, stats, isMap: true, rng, request.HardMode,
            BetrayalPlan.ForcedChance(Environment.GetEnvironmentVariable("Game_LEAGUE_CHANCES")));
        var job = rolled ? (BetrayalTables.Job)rng.Next(1, 5) : BetrayalTables.Job.Unassigned;
        stats[Stat.BetrayalJobIndex] = BetrayalPlan.JobBit(job);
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
