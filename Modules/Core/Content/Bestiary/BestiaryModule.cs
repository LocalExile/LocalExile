using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Bestiary;

/// <summary>
/// Bestiary: Einhar's mission in campaign Act 2+ and map areas, plus Menagerie World panel pin &amp; <c>/menagerie</c>.
/// A new instance rolls it from the area's league/master-mission stats (<see cref="BestiaryEncounter.Rolled"/>); the area then
/// holds the EinharMissions row's red beast and yellow beasts, captured as they are killed (<see cref="BestiaryEncounter"/>).
/// Einhar arrives when a beast is first brought low and leaves after the last.
/// </summary>
public sealed class BestiaryModule : IModule
{
    const string NpcPrefix = "Metadata/NPC/League/Bestiary/";
    const string EinharNpc = NpcPrefix + "Einhar";
    static readonly TownNpcs.Town ForestEncampment = TownWith(0x2233, new TownNpcs.Line(EinharNpc, 236, 153, -2.04067f, Z: -15.625f));
    static readonly TownNpcs.Town Oriath = TownWith(0xf580, new TownNpcs.Line(EinharNpc, 389, 349, 0.0594198f));
    static readonly TownNpcs.Town KaruiShores = TownWith(0xb4e7, new TownNpcs.Line(EinharNpc, 618, 715, 0.380878f));

    static TownNpcs.Town TownWith(ushort area, params TownNpcs.Line[] lines)
    {
        var town = TownNpcs.Of(area)!;
        return new(area, town.AreaId, town.Parts[0].Room, lines);
    }

    static IReadOnlyList<NpcCatalog.Placement> ExtraTownNpcs(Player player)
    {
        var town = player.Layout.Hash switch
        {
            0x2233 => ForestEncampment,
            0xf580 => Oriath,
            0xb4e7 => KaruiShores,
            _ => null,
        };
        return town is null ? [] : town.Placements(player.Seed, rooms: player.Layout.Level?.Rooms);
    }

    readonly BestiaryEncounter encounter = new();

    /// <summary>This module's game data, built once when it loads.</summary>
    public static void LoadData()
    {
        BestiaryTables.LoadGameData();
        DeadlyPrey.Load();
        BestiaryRecipes.LoadGameData();
    }

    static bool Unlocked(Player player) =>
        player.Character.LeagueQuestFlags.Contains(Quests.League.MenagerieUnlocked);

    /// <param name="choose">Ctrl + click on the World panel's pin (0x17b's u8 is 1): a new instance (even from inside the
    /// Menagerie).</param>
    static async Task VisitMenagerie(Player player, string why, bool choose = false)
    {
        if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        if (GameEvents.IsMenagerieDisabled(player))
        {
            await PlayerOf(player).Tell("The Menagerie is not available in this league.");
            return;
        }
        if (!Unlocked(player))
        {
            await PlayerOf(player).Tell("You must complete Einhar's quests to unlock the Menagerie.");
            return;
        }
        if (choose && AreaTransitionCatalog.HashOf(WaypointCatalog.MenagerieHub) is { } chosen)
        {
            // The client's chooser offers the Menagerie no New row (its pick there is always an existing instance), so
            // Ctrl + click goes straight to a fresh instance.
            await ChangeArea(player, new PendingTransfer(chosen, 0, true, AtSpawn: true), why + " (Ctrl: new instance)");
            return;
        }
        if (AreaTransitionCatalog.HashOf(WaypointCatalog.MenagerieHub) is { } menagerie && player.Layout.Hash != menagerie)
            await ChangeArea(player, new PendingTransfer(menagerie, 0, false, AtSpawn: true)
            {
                TransitionType = InstanceTransfer.TransitionWaypoint,
            }, why);
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        BestiaryAltar.Prepare();
        string id = module.Manifest.Id;
        module.Lifetime.Own(new Cleanup(encounter.Clear));
        module.Lifetime.Own(new Cleanup(BestiaryAltar.Clear));
        module.Lifetime.Own(new Cleanup(Craiceann.Clear));
        module.Lifetime.Own(new Cleanup(BestiaryCove.Clear));
        module.Lifetime.Own(RegisterDeliriumPauseSource(encounter.IsActivePause));
        module.Lifetime.Own(GameEvents.NpcUsesLeagueFlags.Add(id, (_, npc) =>
            npc.Id.StartsWith(NpcPrefix, StringComparison.Ordinal) || npc.Id == BestiaryEncounter.EinharType));
        GameEvents.ExtraTownNpcs.Add(id, ExtraTownNpcs);
        GameEvents.Packet(InstanceWaypoints.VisitMenagerieId).Add(id, async (player, bytes) =>
        {
            var visit = InstanceWaypoints.ReadVisitHideout(bytes);
            module.Log($"{PlayerOf(player).Character} <= 0x017b visit Menagerie of {visit.Character} (from object 0x{visit.Waypoint:x}, u8 {visit.Flag})");
            await VisitMenagerie(player, "World panel Menagerie pin", choose: visit.Flag != 0);
            return true;
        });
        GameEvents.Packet(InstanceItems.CommandId).Add(id, async (player, bytes) =>
        {
            if (InstanceItems.ReadCommand(bytes).Id != InstanceItems.WarpToMenagerieCommand) return false;
            await VisitMenagerie(player, "/menagerie");
            return true;
        });
        GameEvents.MapOpening.Add(id, BestiaryTables.Opening);
        GameEvents.AreaPopulated.Add(id, encounter.Place);
        GameEvents.PlayerEntered.Add(id, encounter.Entered);
        // Leaving clears the tracker and Hunters' Cunning before a transfer can be refused.
        GameEvents.TransferFailed.Add(id, encounter.Entered);
        GameEvents.TransferFailed.Add(id, BestiaryAltar.ReconcileSynced);
        GameEvents.AreaTick.Add(id, GameEvents.Always((player, seconds) => encounter.Has(player) ? encounter.Advance(player, seconds) : Task.CompletedTask));
        GameEvents.PlayerLeaving.Add(id, (player, _) => encounter.Leaving(player));
        GameEvents.Kill.Add(id, encounter.Killed);
        GameEvents.Drops.Add(id, DeadlyPrey.Drops);
        GameEvents.Drops.Add(id, BestiaryEncounter.Drops);
        // Right-click an Imprinted Bestiary Orb: the beast goes back to the Bestiary (ClientStrings ItemDescriptionItemisedCapturedMonster).
        GameEvents.ItemUse.Add(id, BestiaryItemise.Use);
        // The Bestiary's itemise (C→S 0x221) needs QuestFlags ThisIsMyHideout (0x1407f42f0): the Menagerie is the player's own.
        GameEvents.AreaQuestFlags.Add(id, player => player.Layout.Id == WaypointCatalog.MenagerieHub ? ["ThisIsMyHideout"] : []);
        module.Lifetime.Own(GameEvents.StateBuilding.Add(id, encounter.Describe));

        // The Menagerie's Blood Altar (BestiaryAltar), and the Synthesis unique maps one of its recipes makes.
        BestiarySynthesisMaps.Register(id, Uniques);
        GameEvents.AreaGenerated.Add(id, BestiaryAltar.Place);
        GameEvents.PlayerEntered.Add(id, BestiaryAltar.Entered);
        GameEvents.ObjectUse.Add(id, BestiaryAltar.Use);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(WaypointCatalog.MenagerieHub, BestiaryAltar.CleanupClosedWindowPreviews));
        module.Lifetime.Own(Quests.Register(id, [new BestiaryCove.Gates()]));
        GameEvents.PlayerEntered.Add(id, BestiaryCove.Entered);
        GameEvents.PlayerLeaving.Add(id, BestiaryCove.Leaving);
        GameEvents.TransferFailed.Add(id, BestiaryCove.Refresh);
        GameEvents.TransferResolved.Add(id, BestiaryCove.TransferResolved);
        GameEvents.Kill.Add(id, BestiaryCove.Killed);
        GameEvents.ObjectUse.Add(id, BestiaryCove.Use);
        GameEvents.AreaTick.Add(id, GameEvents.InArea(BestiaryCove.AreaId, Craiceann.Tick));
        GameEvents.AreaTick.Add(id, GameEvents.InArea(BestiaryCove.AreaId, BestiaryCove.Refresh));
        GameEvents.Kill.Add(id, BestiaryAltar.Killed);
        GameEvents.PlayerLeaving.Add(id, (player, _) => BestiaryAltar.Leaving(player));
        GameEvents.TransferResolved.Add(id, BestiaryAltar.TransferResolved);
        GameEvents.CurrencyUse.Add(id, BestiaryAltar.UseImprint);
        // The altar's item slot (row 31) only while its window is open, one item, nothing during a ritual.
        GameEvents.InventoryPick.Add(id, (player, pick) => Task.FromResult(BestiaryAltar.RefusedPick(module, player, pick)));
        GameEvents.InventoryPlace.Add(id, (player, place) => Task.FromResult(BestiaryAltar.RefusedPlace(module, player, place)));
        GameEvents.InventoryItemAction.Add(id, (player, action) => Task.FromResult(BestiaryAltar.RefusedItemAction(module, player, action)));
        module.Lifetime.Own(GameEvents.RowHoldsItems.Add(id, (player, row) => row == BestiaryAltar.Slot && BestiaryAltar.SlotClosed(player) is not null));
        module.Lifetime.Own(GameEvents.InventoryPlacementRefusal.Add(id, BestiaryAltar.PlacementRefusal));
        GameEvents.Packet(InstanceBestiary.CraftId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceBestiary.CraftLength) return false;
            await BestiaryAltar.Craft(module, player, InstanceBestiary.ReadCraft(bytes));
            return true;
        });
        GameEvents.Packet(BestiaryAltar.SelectBeastsId).Add(id, async (player, bytes) =>
        {
            await BestiaryAltar.SetManualBeastsAsync(module, player, bytes.ToArray());
            return true;
        });
        GameEvents.Packet(BestiaryAltar.QuickMoveId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < BestiaryAltar.QuickMoveLength || !BestiaryAltar.InMenagerie(player)) return false;
            await BestiaryAltar.QuickMove(module, player, bytes);
            return true;
        });
        GameEvents.Packet(InstanceBestiary.RequestBeastsId).Add(id, async (player, _) =>
        {
            await BestiaryAltar.Sync(player);
            return true;
        });
        GameEvents.Packet(InstanceBestiary.ItemiseId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceBestiary.ReleaseLength) return false;
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
            ushort wire = InstanceBestiary.ReadRelease(bytes);
            module.Log($"{PlayerOf(player).Character} <= 0x0221 itemise beast {wire}");
            // The client offers it only there (QuestFlags ThisIsMyHideout); ClientStrings BestiaryErrorItemiseOutsideMenagerie.
            if (player.Layout.Id != WaypointCatalog.MenagerieHub && !OwnHideout(player))
            {
                await PlayerOf(player).Tell("You can only itemise captured monsters inside your Menagerie.");
                return true;
            }
            var beast = BestiaryCaptures.Load(WorldOf(PlayerOf(player)).AccountData).FirstOrDefault(b => BestiaryCaptures.WireId(b.Id) == wire);
            // Since 3.27 the Menagerie's Bestiary UI itemises a beast directly and free of charge. Empty Bestiary
            // Orbs are no longer sold or dropped, so requiring one here made every itemise attempt impossible.
            string? why = beast is null ? "That beast is not in your Menagerie." : await BestiaryItemise.TakeOut(player, beast.Id, payOrb: false);
            if (why is not null) await PlayerOf(player).Tell(why);
            return true;
        });
        GameEvents.Packet(InstanceBestiary.ReleaseId).Add(id, async (player, bytes) =>
        {
            if (bytes.Length < InstanceBestiary.ReleaseLength) return false;
            await BestiaryAltar.Release(module, player, InstanceBestiary.ReadRelease(bytes));
            return true;
        });
    }

    sealed class Cleanup(Action clean) : IDisposable
    {
        public void Dispose() => clean();
    }
}
