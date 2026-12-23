using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.NpcDialogue;

/// <summary>What every NPC's dialogue options do: their text, quest rewards, hideout selection, respec and identifying.</summary>
public sealed class NpcDialogueModule : IModule
{
    /// <inheritdoc/>
    public void Load(IModuleContext module) => GameEvents.NpcOption.Add(module.Manifest.Id, async talk =>
    {
        var world = WorldOf(talk.Player);
        switch (talk.Category)
        {
            case "ManageAsyncTrade":
                await global::Game.OpenAsyncTradeStash(talk.Player);
                return true;
            case "SelectHideout":
                await world.NpcClose("0x0084 close NPC dialogue for hideout selection");
                await talk.ModPlayer.Send(InstanceWaypoints.OpenUi(InstanceNpcs.HideoutSelectionUi, talk.OpensGuildHideouts ? 1u : 0u),
                    $"0x007b open hideout selection ({(talk.OpensGuildHideouts ? "guild" : "character")})");
                return true;
            case "Quests" when !talk.HasText && talk.Script.Contains("OpenMenageriePortal", StringComparison.Ordinal):
                await world.NpcClose("0x0084 close NPC dialogue for Menagerie travel");
                if (!talk.Player.Character.LeagueQuestFlags.Contains(Quests.League.MenagerieUnlocked))
                    await talk.ModPlayer.Tell("You must complete Einhar's quests to unlock the Menagerie.");
                else if (AreaTransitionCatalog.HashOf(WaypointCatalog.MenagerieHub) is { } menagerieHash)
                    await world.TravelToAsync(new PendingTransfer(menagerieHash, 0, false, AtSpawn: true)
                    {
                        TransitionType = InstanceTransfer.TransitionTownPortal,
                    }, $"{talk.Npc}: {talk.Option}");
                return true;
            case "QuestReward" when talk.RewardOffer is { } offer && await world.NpcOfferReward(offer):
                return true;
            case "BanditRespec":
                // Eramir's BanditRespec (Offer 33, QF5=NEVER_SET) is GGG's one-time patch migration respec, not a free
                // dispenser; retail 3.29 bandit respec uses the 20 Orbs of Regret + Amulet vendor recipe for a Book of Reform.
                await talk.ModPlayer.Send(InstanceChat.ChatLine(
                    "To change your bandit favour, vendor 20 Orbs of Regret with an Amber (Oak), Jade (Kraityn), Lapis (Alira), or Onyx (Eramir) Amulet for a Book of Reform."),
                    "0x0017 bandit respec vendor recipe guidance");
                await world.NpcClose("0x0084 close NPC dialogue after bandit respec guidance");
                return true;
            case "Gossip" or "Quests" or "QuestReward" when talk.HasText:
                // 0x84 with the row's index: the client opens the dialogue window on that NPCTalk row (its text and audio).
                await world.NpcSay(talk.Npc, talk.Option, talk.Index, talk.Row);
                return true;
            // Bestel's Respecialisation (script: SendOpenScreen( CharacterPassiveTreeScreen, 1 )): the character's passive tree,
            // S→C 0x7b kind 0x5f with 1. Its refunds come back as C→S 0x36 (per node) and 0x37 (Refund All), paid in gold.
            case "RespecPassivePointsForGold":
                await world.NpcClose("0x0084 close NPC dialogue for passive tree respec");
                await talk.ModPlayer.Send(InstanceWaypoints.OpenUi(InstanceNpcs.PassiveTreeUi, 1), "0x007b open the passive tree (respec)");
                return true;
            // Kirac's Atlas Respecialisation (script: SendOpenScreen( AtlasPassiveTreeScreen, 1 )): the Atlas passive tree
            // in gold-respec mode, S→C 0x7b kind 0x11 with 1. Refunds come back as C→S 0x3f (gold flag) and 0x40 (Refund All).
            case "RespecAtlasPassivePointsForGold":
                await world.NpcClose("0x0084 close NPC dialogue for Atlas passive tree respec");
                await talk.ModPlayer.Send(InstanceWaypoints.OpenUi(InstanceWaypoints.AtlasUi, 1), "0x007b open the Atlas passive tree (respec)");
                return true;
            // Nessa's Identify Items (script: triggerer.IdentifyItems(), then the IdentifyAll sound): every unidentified item
            // in the main inventory, free. Emits S→C 0x01c9 PlaySoundEffect (SoundEffects row 704 IdentifyAll) in Npcs.cs.
            case "IdentifyItems":
                await world.NpcIdentifyItems();
                return true;
            // Universal "Invite to Hideout" across all invitable town, league, and wild NPCs (Tujen, Gwennen, Rog, Dannig,
            // Kirac, Einhar, Niko, Alva, Jun, Cassia, Lilly, Helena, Tane, Arimor, Ailith, etc.).
            case "InviteToHideout":
            {
                SpawnedNpc? npc;
                lock (talk.Player.Npcs) npc = talk.Player.Npcs.GetValueOrDefault(talk.Player.TalkingTo);
                string npcId = npc?.Npc.Id ?? "";
                string npcName = npc?.Npc.Name is { Length: > 0 } n ? n : talk.Npc;
                var target = NpcCatalog.HideoutInviteTarget(npcId);
                string hideoutId = target?.HideoutNpcId ?? npcId;
                if (!string.IsNullOrEmpty(hideoutId))
                    PersonalStashOf(talk.Player).InviteHideoutNpc(hideoutId);
                if (target?.LeagueFlag is int flag && !talk.Player.Character.LeagueQuestFlags.Contains(flag))
                    await global::Game.SetLeagueQuestFlags(talk.Player, [flag]);
                else
                    await global::Game.SendHideoutUnlocks(talk.Player, $"0x02bc hideout unlocks after inviting {hideoutId}");
                await talk.ModPlayer.Send(InstanceChat.ChatLine($"{npcName} has been invited to your Hideout."),
                    $"0x0017 {npcName} invited to hideout");
                if (talk.HasText)
                    await world.NpcSay(talk.Npc, talk.Option, talk.Index, talk.Row);
                else
                    await world.NpcClose($"0x0084 {npcName} invite to hideout complete");
                return true;
            }
            case "ViewNecropolisCorpses":
                await world.NpcClose("0x0084 close NPC dialogue for Necropolis Locker");
                await world.OpenWindow(LeagueLockers.NecropolisWindow, InstanceWaypoints.NecropolisLockerUi,
                    "0x007b open Necropolis Locker (0x51)");
                return true;
            default:
                // Any other dialogue option that carries text/audio still opens and speaks its lines cleanly.
                if (talk.HasText)
                {
                    await world.NpcSay(talk.Npc, talk.Option, talk.Index, talk.Row);
                    return true;
                }
                return false;
        }
    });
}
