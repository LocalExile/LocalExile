using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Ventor's Strongbox (Gambling District, 3.29.1; poewiki, R7.2): the first open costs 250 Gold, each next one more, at most
/// five opens; every open drops one random reward. Lockpick: once, free, only a chance of a reward, then the box is done.
/// The Anomaly stays until the fifth open or the lockpick; the open count and the next cost are saved on the account, so a
/// revisit continues. Not in the wiki and so estimated: the cost step, the reward weights, the lockpick chance, the
/// confirming click before a dear open, and the Lockpick being a command (the client's choice window is not captured).
/// A Vaal Orb on the box is not implemented: the server has no currency-on-strongbox path.
/// </summary>
public static partial class AtlasAnomalies
{
    public const uint BoxFirstCost = 250;
    public const int BoxMaxOpens = 5;
    /// <summary>The wiki says each open's Gold cost is "increased by 600% to 1200%", and that the last roll costs 324k to
    /// 5.1m: 250 * 6^4 = 324,000 and 250 * 12^4 = 5,184,000, so the cost is multiplied by 6 to 12 (ESTIMATED reading: the
    /// percentages alone would give 7 to 13).</summary>
    public const int BoxCostFactorMin = 6, BoxCostFactorMax = 12;
    /// <summary>ESTIMATED: the wiki only says the Lockpick has "a chance" of a reward.</summary>
    public const int LockpickChancePercent = 50;
    const string BoxKey = "atlas.ventorsBox";
    const int BoxReach = 60;

    static readonly string[] MemoryThreadIds =
    [
        "Metadata/Items/Currency/FearMemoryThread", "Metadata/Items/Currency/BenevolenceMemoryThread",
        "Metadata/Items/Currency/IgnoranceMemoryThread",
    ];
    static readonly string[] ExceptionalSupports = ["Empower Support", "Enlighten Support", "Enhance Support"];

    /// <summary>What a box has done so far: the opens taken and what the next one costs (0 = the first cost).</summary>
    public sealed record BoxProgress(int Opens = 0, uint NextCost = 0, bool Lockpicked = false)
    {
        public uint Cost => NextCost == 0 ? BoxFirstCost : NextCost;
    }

    static BoxProgress LoadBox(AccountStash stash)
    {
        try { return stash.ModuleData(BoxKey) is { Length: > 0 } json ? JsonSerializer.Deserialize<BoxProgress>(json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>The cost after an open that cost <paramref name="paid"/>: times <see cref="BoxCostFactorMin"/> to
    /// <see cref="BoxCostFactorMax"/>.</summary>
    public static uint NextBoxCost(uint paid, Random rng) =>
        (uint)Math.Min(uint.MaxValue, (long)paid * rng.Next(BoxCostFactorMin, BoxCostFactorMax + 1));

    /// <summary>One random reward of the box: Ventor's Gamble, a random unique, a random Memory Thread, 20 Threads, an
    /// exceptional support gem of level 1 to 3 (Empower, Enlighten, Enhance); equal weights (ESTIMATED: the wiki list goes on
    /// past these and gives no weights, and what it adds is not verified). Null when nothing could be built.</summary>
    internal static Item? RollBoxReward(Player player, Random rng)
    {
        var catalog = ItemsFor(player);
        int roll = rng.Next(5);
        switch (roll)
        {
            case 0:
                return UniquesFor(player).Create("Ventor's Gamble", rng) is { } ring ? ring with { Identified = true } : null;
            case 1:
                return RollOffer(player, twiceCorrupted: false, rng, count: 1) is [var unique] ? unique : null;
            case 2:
            case 3:
                if (catalog.Find(MemoryThreadIds[rng.Next(MemoryThreadIds.Length)]) is not { Supported: true } thread) return null;
                return ItemCatalog.Create(thread) with { StackSize = (ushort)(roll == 2 ? 1 : Math.Min(20, (int)thread.MaxStack)) };
            default:
                if (catalog.Find(ExceptionalSupports[rng.Next(ExceptionalSupports.Length)]) is not { Supported: true } type
                    || catalog.Gem(type) is not { MaxLevel: > 0 } gem) return null;
                return ItemCatalog.Create(type) with { GemExperience = gem.ExperienceFor(Math.Min(rng.Next(1, 4), gem.MaxLevel)) };
        }
    }

    static async Task DropBoxReward(Player player, EncounterState state, Item item)
    {
        var at = player.Layout.Near((state.ObjX + 2, state.ObjY));
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = player.Instance.Ground.Add(ground, player);
        await global::Game.SendGroundItem(player, id, ground, "Ventor's Strongbox reward", justDropped: true);
    }

    /// <summary>Opens the box for Gold (a click on it) or with the Lockpick (<c>/lockpick</c>).</summary>
    static async Task OpenVentorsBox(Player player, EncounterState state, bool lockpick)
    {
        var stash = PersonalStashOf(player);
        var box = LoadBox(stash);
        var rng = Random.Shared;
        if (state.Cleared || box.Opens >= BoxMaxOpens || box.Lockpicked) return;
        var tell = PlayerOf(player);
        if (lockpick)
        {
            Item? picked = rng.Next(100) < LockpickChancePercent ? RollBoxReward(player, rng) : null;
            if (picked is not null) await DropBoxReward(player, state, picked);
            await tell.Tell(picked is not null ? "The lockpick springs the box: it gives up a reward."
                : "The lockpick slips: the box gives nothing and is jammed.");
            await FinishVentorsBox(player, state);
            return;
        }
        uint cost = box.Cost;
        // A dear open is shown first and paid with the next click (ESTIMATED: the client's confirmation is not captured).
        if (cost > BoxFirstCost && state.ConfirmedCost != cost)
        {
            state.ConfirmedCost = cost;
            await tell.Tell($"Opening the box again costs {cost:N0} Gold (open {box.Opens + 1} of {BoxMaxOpens}). Click it again to pay, or /lockpick.");
            return;
        }
        if (stash.Gold < cost)
        {
            await tell.Tell($"Opening the box costs {cost:N0} Gold. You can also /lockpick it once for free.");
            return;
        }
        if (RollBoxReward(player, rng) is not { } reward)
        {
            await tell.Tell("The box is empty.");
            return;
        }
        uint next = NextBoxCost(cost, rng);
        bool paid = false;
        Saves.Atomically(() =>
        {
            if (stash.TrySpendGold(cost) is null) return;
            stash.ChangeModuleData(BoxKey, _ => JsonSerializer.Serialize(new BoxProgress(box.Opens + 1, next)));
            paid = true;
        });
        if (!paid)
        {
            await tell.Tell($"Opening the box costs {cost:N0} Gold. You can also /lockpick it once for free.");
            return;
        }
        state.ConfirmedCost = 0;
        await Send(player, InstanceEntities.Gold(stash.Gold), "0x02aa Ventor's Strongbox gold balance");
        await DropBoxReward(player, state, reward);
        if (box.Opens + 1 >= BoxMaxOpens)
        {
            await tell.Tell("The box is spent.");
            await FinishVentorsBox(player, state);
            return;
        }
        await tell.Tell($"The box gives up a reward ({box.Opens + 1} of {BoxMaxOpens} opens). The next open costs {next:N0} Gold; /lockpick is free, once.");
    }

    /// <summary>The box is done: its state machine opens, the saved progress goes and the Anomaly is consumed.</summary>
    static async Task FinishVentorsBox(Player player, EncounterState state)
    {
        state.Cleared = true;
        if (QuestObjectTypes.Find(VentorsStrongboxPath) is { } boxInfo && boxInfo.Components.ToList().IndexOf("StateMachine") is var smIdx and >= 0)
        {
            var openedSm = VentorsStateMachine().Set("opened", 1).Set("started", 1).Set("dropping_item", 1).Set("complete", 1);
            await global::Game.SendWorldRecord(player, state.InteractiveObjectId,
                InstanceEntities.StateMachineUpdate(state.InteractiveObjectId, (byte)smIdx, openedSm),
                $"0x02bc VentorsStrongbox 0x{state.InteractiveObjectId:x} opened=1 started=1");
        }
        PersonalStashOf(player).ChangeModuleData(BoxKey, _ => "");
        await ClearInstanceAnomaly(player, state);
    }

    static async Task LockpickCommand(Player player, string[] _)
    {
        if (player.Instance is not { } instance || !Instances.TryGetValue(instance, out var state)
            || state.ObjPath != VentorsStrongboxPath || state.Cleared)
        {
            await PlayerOf(player).Tell("There is no Ventor's Strongbox to lockpick here.");
            return;
        }
        var (px, py) = player.Walk.Position(AreaTime(player));
        if (Math.Abs(px - state.ObjX) > BoxReach || Math.Abs(py - state.ObjY) > BoxReach)
        {
            await PlayerOf(player).Tell("Stand next to Ventor's Strongbox to lockpick it.");
            return;
        }
        await OpenVentorsBox(player, state, lockpick: true);
    }
}
