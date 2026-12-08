using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// Betrayal: Jun's mission in map areas. A new instance rolls it from the map's master-mission stats
/// (<see cref="BetrayalPlan.Rolled"/>); a Transportation (carts and their guards) or an Intervention (assassination portals
/// and its ruleset) led by a Syndicate member of that division, who kneels by a MakeChoice when brought down
/// (<see cref="BetrayalEncounter"/>). Not built yet: the choice window and the Syndicate board (the choice is Interrogate),
/// the Fortification and Research missions, the cart's drive, the assassins the portals send, the members who intervene,
/// the safehouses and Catarina, and the rewards.
/// </summary>
public sealed class BetrayalModule : IModule
{
    readonly BetrayalEncounter encounter = new();

    /// <summary>This module's game data, built once when it loads.</summary>
    public static void LoadData() => BetrayalTables.LoadGameData();

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        string id = module.Manifest.Id;
        GameEvents.MapOpening.Add(id, Opening);
        module.Lifetime.Own(new Cleanup(encounter.Clear));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith("Metadata/NPC/League/Betrayal/", StringComparison.Ordinal)));
        module.Lifetime.Own(Quests.Register(id, [new BetrayalQuests()]));
        GameEvents.ExtraTownNpcs.Add(id, BetrayalQuests.ExtraTownNpcs);
        GameEvents.AreaPopulated.Add(id, encounter.Place);
        GameEvents.EnterMessages.Add(id, encounter.EnterMessages);
        GameEvents.PlayerEntered.Add(id, encounter.Entered);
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
