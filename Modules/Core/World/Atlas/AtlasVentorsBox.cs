using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Ventor's Strongbox (Gambling District, 3.29.1; poewiki, R7.2): the first open costs 250 Gold, each next one more, at most
/// five opens, one random reward each; the open count and next cost are saved on the account. Lockpick is not implemented
/// (the client's choice window is not captured), nor a Vaal Orb on the box (no currency-on-strongbox path); the cost step,
/// the reward weights and the confirming click before a dear open are estimated.
/// </summary>
public static partial class AtlasAnomalies
{
    public const uint BoxFirstCost = 250;
    public const int BoxMaxOpens = 5;
    /// <summary>The wiki says each open's Gold cost is "increased by 600% to 1200%", and that the last roll costs 324k to
    /// 5.1m: 250 * 6^4 = 324,000 and 250 * 12^4 = 5,184,000, so the cost is multiplied by 6 to 12 (ESTIMATED reading: the
    /// percentages alone would give 7 to 13).</summary>
    public const int BoxCostFactorMin = 6, BoxCostFactorMax = 12;
    const string BoxKey = "atlas.ventorsBox";

    static readonly string[] MemoryThreadIds =
    [
        "Metadata/Items/Currency/FearMemoryThread", "Metadata/Items/Currency/BenevolenceMemoryThread",
        "Metadata/Items/Currency/IgnoranceMemoryThread",
    ];
    static readonly string[] ExceptionalSupports = ["Empower Support", "Enlighten Support", "Enhance Support"];

    /// <summary>What a box has done so far: the opens taken and what the next one costs (0 = the first cost).</summary>
    public sealed record BoxProgress(int Opens = 0, uint NextCost = 0)
    {
        public uint Cost => NextCost == 0 ? BoxFirstCost : NextCost;
    }

    // UniqueChests supplies the name, model and four modifiers. The cost and remaining reopens
    // describe this particular contraption, so replace those two rolls with its saved progress.
    static QuestObject VentorAppearance(Player player, QuestObject obj, BoxProgress box)
    {
        if (StrongboxCatalog.FindUnique("VentorsStrongbox") is not { } unique) return obj;
        int remaining = Math.Max(0, BoxMaxOpens - 1 - box.Opens);
        int cost = checked((int)box.Cost);
        var mods = new List<ItemMod>();
        foreach (int row in unique.ModRows)
        {
            if (ItemsFor(player).Mods.Row(row) is not { } mod) continue;
            var roll = mod.Roll(ModSection.Explicit, Random.Shared);
            mods.Add(mod.Id switch
            {
                "VentorsStrongboxGoldCost" => roll with { Values = [cost] },
                "VentorsStrongboxReopenNumTime" => roll with { Values = [remaining] },
                _ => roll,
            });
        }
        return obj with
        {
            Model = unique.Model, NameWords = [unique.NameWord], Rarity = 3, Identified = true, Mods = mods,
            Stats = [(Stat.StrongboxGoldCostToOpen, cost), (Stat.StrongboxCanReopenXTimes, remaining)],
        };
    }

    static async Task UpdateVentorAppearance(Player player, EncounterState state, BoxProgress box)
    {
        if (QuestObjectTypes.Find(VentorsStrongboxPath) is not { } info) return;
        int index = info.Components.ToList().IndexOf("ObjectMagicProperties");
        if (index < 0) return;
        var obj = VentorAppearance(player, new QuestObject(state.ObjX, state.ObjY, info.Components), box);
        if (obj.Mods.Count == 0) return;
        uint id = state.InteractiveObjectId;
        var magic = new BlobWriter();
        MagicProperties.Write(magic, obj.Rarity, obj.Identified, obj.Mods, obj.NameWords);
        magic.U8(0);
        await global::Game.SendWorldRecords(player, id, () =>
        [
            InstanceEntities.StatsUpdate(id, obj.Stats),
            InstanceEntities.ComponentUpdate(id, (byte)index, magic.ToArray()),
        ], $"Ventor's Strongbox: {box.Opens} opens, next cost {box.Cost}");
    }

    static BoxProgress BoxForDisplay(Player viewer)
    {
        if (RunOwner(viewer) is { } owner) return LoadBox(PersonalStashOf(owner));
        // A guest can enter first while the owner is offline or between areas.
        if (MapOwnerOf(viewer) is not { Length: > 0 } name) return new();
        var key = AccountStash.Key(CharacterSaves.AccountOf(name) ?? name, viewer.Character.League);
        return ReadBox(Saves.LoadStash(key)?.ModuleData?.GetValueOrDefault(BoxKey));
    }

    static BoxProgress LoadBox(AccountStash stash) => ReadBox(stash.ModuleData(BoxKey));

    static BoxProgress ReadBox(string? json)
    {
        try { return json is { Length: > 0 } ? JsonSerializer.Deserialize<BoxProgress>(json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    /// <summary>The cost after an open that cost <paramref name="paid"/>: times <see cref="BoxCostFactorMin"/> to
    /// <see cref="BoxCostFactorMax"/>.</summary>
    public static uint NextBoxCost(uint paid, Random rng) =>
        (uint)Math.Min(uint.MaxValue, (long)paid * rng.Next(BoxCostFactorMin, BoxCostFactorMax + 1));

    /// <summary>One random reward of the box: Ventor's Gamble, a random unique, a random Memory Thread, 20 Threads, an
    /// exceptional support gem of level 1 to 3 (Empower, Enlighten, Enhance); equal weights (ESTIMATED: the wiki list goes on
    /// past these and gives no weights, and what it adds is not verified). Null when nothing could be built.</summary>
    internal static List<Item>? RollBoxReward(Player player, Random rng)
    {
        var catalog = ItemsFor(player);
        int roll = rng.Next(5);
        switch (roll)
        {
            case 0:
                return UniquesFor(player).Create("Ventor's Gamble", rng) is { } ring ? [ring with { Identified = true }] : null;
            case 1:
                return RollOffer(player, twiceCorrupted: false, rng, count: 1) is [var unique] ? [unique] : null;
            case 2:
            case 3:
                if (catalog.Find(MemoryThreadIds[rng.Next(MemoryThreadIds.Length)]) is not { Supported: true } thread) return null;
                {
                    // 20 Threads as stacks of the base's stack size (10), so two ground items.
                    int stack = Math.Max(1, (int)thread.MaxStack), left = roll == 2 ? 1 : 20;
                    var stacks = new List<Item>();
                    for (; left > 0; left -= stack) stacks.Add(ItemCatalog.Create(thread) with { StackSize = (ushort)Math.Min(stack, left) });
                    return stacks;
                }
            default:
                if (catalog.Find(ExceptionalSupports[rng.Next(ExceptionalSupports.Length)]) is not { Supported: true } type
                    || catalog.Gem(type) is not { MaxLevel: > 0 } gem) return null;
                return [ItemCatalog.Create(type) with { GemExperience = gem.ExperienceFor(Math.Min(rng.Next(1, 4), gem.MaxLevel)) }];
        }
    }

    static async Task DropBoxReward(Player player, EncounterState state, List<Item> rewards)
    {
        for (int i = 0; i < rewards.Count; i++)
        {
            var at = player.Layout.Near((state.ObjX + 2 + i * 2, state.ObjY));
            var ground = new WorldItemObject(at.X, at.Y, rewards[i]);
            uint id = player.Instance.Ground.Add(ground, player);
            await global::Game.SendGroundItem(player, id, ground, "Ventor's Strongbox reward", justDropped: true);
        }
    }

    /// <summary>Opens the box for Gold (a click on it). The progress is the run owner's, kept on their account.</summary>
    static async Task OpenVentorsBox(Player player, EncounterState state)
    {
        if (state.Cleared) return;
        if (await LiveAnomalyOwner(player, state) is not { } owner) return;
        var stash = PersonalStashOf(player);
        var ownerStash = PersonalStashOf(owner);
        var box = LoadBox(ownerStash);
        var rng = Random.Shared;
        if (box.Opens >= BoxMaxOpens)
        {
            // The fifth payment was saved but the box never finished (a crash): finish it now.
            await FinishVentorsBox(player, owner, state);
            return;
        }
        var tell = PlayerOf(player);
        uint cost = box.Cost;
        // A dear open is shown first and paid with the payer's next click (ESTIMATED: the client's confirmation is not
        // captured); each party member confirms for themselves.
        if (cost > BoxFirstCost && state.ConfirmedCosts.GetValueOrDefault(player.Id) != cost)
        {
            state.ConfirmedCosts[player.Id] = cost;
            await tell.Tell($"Opening the box again costs {cost:N0} Gold (open {box.Opens + 1} of {BoxMaxOpens}). Click it again to pay.");
            return;
        }
        if (stash.Gold < cost)
        {
            await tell.Tell($"Opening the box costs {cost:N0} Gold.");
            return;
        }
        if (RollBoxReward(player, rng) is not { } reward)
        {
            await tell.Tell("The box is empty.");
            return;
        }
        uint next = NextBoxCost(cost, rng);
        int opens = box.Opens + 1;
        bool paid = false, gone = false;
        Saves.Atomically(() =>
        {
            // The Anomaly and the progress are read again inside the transaction: another click, or the box's end in
            // another instance, may have come in the meantime.
            if (!ownerStash.LeagueQuestFlags.Contains(state.AnomalyLqf)) { gone = true; return; }
            var now = LoadBox(ownerStash);
            if (now.Opens != box.Opens || now.Cost != cost || stash.TrySpendGold(cost) is null) return;
            ownerStash.ChangeModuleData(BoxKey, _ => JsonSerializer.Serialize(new BoxProgress(opens, next)));
            paid = true;
        });
        if (gone)
        {
            state.Cleared = true;
            await tell.Tell("This Anomaly is no longer open on its owner's Atlas.");
            return;
        }
        if (!paid)
        {
            await tell.Tell($"Opening the box costs {cost:N0} Gold.");
            return;
        }
        state.ConfirmedCosts.Clear();
        // The last open ends the box before its reward drops, so no click meanwhile finishes it a second time.
        if (opens >= BoxMaxOpens) state.Cleared = true;
        await Send(player, InstanceEntities.Gold(stash.Gold), "0x026e Ventor's Strongbox gold balance");
        await DropBoxReward(player, state, reward);
        if (opens >= BoxMaxOpens)
        {
            await tell.Tell("The box is spent.");
            await FinishVentorsBox(player, owner, state);
            return;
        }
        await UpdateVentorAppearance(player, state, new(opens, next));
        await tell.Tell($"The box gives up a reward ({opens} of {BoxMaxOpens} opens). The next open costs {next:N0} Gold.");
    }

    /// <summary>The box is done: its state machine opens, and the saved progress and the Anomaly go together.</summary>
    static async Task FinishVentorsBox(Player player, Player owner, EncounterState state)
    {
        state.Cleared = true;
        if (QuestObjectTypes.Find(VentorsStrongboxPath) is { } boxInfo && boxInfo.Components.ToList().IndexOf("StateMachine") is var smIdx and >= 0)
        {
            var openedSm = VentorsStateMachine().Set("opened", 1).Set("started", 1).Set("dropping_item", 1).Set("complete", 1);
            await global::Game.SendWorldRecord(player, state.InteractiveObjectId,
                InstanceEntities.StateMachineUpdate(state.InteractiveObjectId, (byte)smIdx, openedSm),
                $"0x02bc VentorsStrongbox 0x{state.InteractiveObjectId:x} opened=1 started=1");
        }
        var ownerStash = PersonalStashOf(owner);
        Saves.Atomically(() =>
        {
            ownerStash.ChangeModuleData(BoxKey, _ => "");
            ownerStash.ChangeLeagueQuestFlags([state.AnomalyLqf], false);
        });
        await ClearInstanceAnomaly(player, state);
    }
}
