using System.Buffers.Binary;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Ventor's Strongbox (Gambling District, 3.29.1; poewiki, R7.2): the first open costs 250 Gold, each next one more, at most
/// five opens, one random reward each; the open count and next cost are saved on the account. Lockpick spends the box without Gold.
/// A Vaal Orb corrupts the box, and what it can corrupt then drops corrupted. A Divine Orb breaks its Gold price: only the
/// Lockpick opens it then. The cost step, the reward weights and the confirming click before a dear open are estimated.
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
    const string BoxSpent = "Atlas/ventorsBoxSpent";
    // On the instance: poewiki (Gambling District) has a new instance of the area lose the box's corruption and keep its cost.
    const string BoxCorrupted = "Atlas/ventorsBoxCorrupted";
    // The Divine Orb rolls the mod VentorsStrongboxGoldCost again, whose range in the Mods table is -1 to -1: the client writes
    // that price as "???". Kept on the instance like the corruption (ESTIMATED: the wiki does not say what a new instance does).
    const string BoxPriceBroken = "Atlas/ventorsBoxPriceBroken";

    // A module reload drops the encounter store, but the area still has the original chest and its updates.
    static EncounterState VentorEncounter(Player player, InstanceState instance) =>
        Instances.GetValue(instance, area =>
        {
            uint type = InstanceEntities.ObjectTypeHash(VentorsStrongboxPath);
            var id = player.Area.Objects.SnapshotCreates().FirstOrDefault(c => c.TypeHash == type).Id;
            if (id == 0 || player.Area.Objects.StaticPosition(id, new HashSet<uint> { type }) is not { } at)
                return new EncounterState();
            return new EncounterState
            {
                Spawned = true, Cleared = area.HasState(BoxSpent), AnomalyLqf = ResolveInstanceAnomalyLqf(player),
                InteractiveObjectId = id, ObjPath = VentorsStrongboxPath, ObjX = at.X, ObjY = at.Y,
            };
        });

    static readonly string[] MemoryThreadIds =
    [
        "Metadata/Items/Currency/FearMemoryThread", "Metadata/Items/Currency/BenevolenceMemoryThread",
        "Metadata/Items/Currency/IgnoranceMemoryThread",
    ];
    static readonly string[] ExceptionalSupports = ["Empower Support", "Enlighten Support", "Enhance Support"];

    /// <summary>What a box has done so far: the opens taken and what the next one costs (0 = the first cost).</summary>
    public sealed record BoxProgress(int Opens = 0, uint NextCost = 0)
    {
        public uint Cost => Opens >= BoxMaxOpens ? 0 : NextCost == 0 ? BoxFirstCost : NextCost;
        // All runs of one discovery share progress. Legacy saves and their runs both lack this id.
        public string? Discovery { get; init; }
    }

    static void ResetVentorsBox(AccountStash stash) =>
        stash.ChangeModuleData(BoxKey, _ => JsonSerializer.Serialize(new BoxProgress { Discovery = Guid.NewGuid().ToString("N") }));

    static bool CurrentBox(Player player, BoxProgress box) =>
        MapDevice.ForInstance(player)?.ContentData?.GetValueOrDefault(BoxKey) == box.Discovery;

    static int DisplayedCost(Player player, BoxProgress box) =>
        player.Instance?.HasState(BoxPriceBroken) == true ? -1 : checked((int)box.Cost);

    // UniqueChests supplies the name, model and four modifiers. The cost and remaining reopens
    // describe this particular contraption, so replace those two rolls with its saved progress.
    static QuestObject VentorAppearance(Player player, QuestObject obj, BoxProgress box)
    {
        if (StrongboxCatalog.FindUnique("VentorsStrongbox") is not { } unique) return obj;
        int remaining = Math.Max(0, BoxMaxOpens - 1 - box.Opens);
        int cost = DisplayedCost(player, box);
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
            Corrupted = player.Instance?.HasState(BoxCorrupted) == true,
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
        magic.U8((byte)(obj.Corrupted ? 1 : 0));
        await global::Game.SendWorldRecords(player, id, () =>
        [
            InstanceEntities.StatsUpdate(id, obj.Stats),
            InstanceEntities.ComponentUpdate(id, (byte)index, magic.ToArray()),
        ], $"Ventor's Strongbox: {box.Opens} opens, next cost {DisplayedCost(player, box)}",
            still: () => state.Cleared == (box.Opens >= BoxMaxOpens));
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
    /// exceptional support gem of level 1 to 3 (Empower, Enlighten, Enhance), or six Divine Orbs (ESTIMATED weights: the wiki lists more
    /// rewards and gives no weights). Null when nothing could be built.</summary>
    internal static List<Item>? RollBoxReward(Player player, Random rng)
    {
        var catalog = ItemsFor(player);
        int roll = rng.Next(6);
        switch (roll)
        {
            case 0:
                return UniquesFor(player).Create("Ventor's Gamble", rng) is { } ring ? [ring with { Identified = true }] : null;
            case 1:
                return RollOffer(player, twiceCorrupted: false, rng, count: 1) is [var unique] ? [unique] : null;
            case 2:
            case 3:
            case 5:
                string id = roll == 5 ? "Metadata/Items/Currency/CurrencyModValues" : MemoryThreadIds[rng.Next(MemoryThreadIds.Length)];
                if (catalog.Find(id) is not { Supported: true } currency) return null;
                int stack = Math.Max(1, (int)currency.MaxStack), left = roll == 2 ? 1 : roll == 3 ? 20 : 6;
                var stacks = new List<Item>();
                for (; left > 0; left -= stack) stacks.Add(ItemCatalog.Create(currency) with { StackSize = (ushort)Math.Min(stack, left) });
                return stacks;
            default:
                if (catalog.Find(ExceptionalSupports[rng.Next(ExceptionalSupports.Length)]) is not { Supported: true } type
                    || catalog.Gem(type) is not { MaxLevel: > 0 } gem) return null;
                return [ItemCatalog.Create(type) with { GemExperience = gem.ExperienceFor(Math.Min(rng.Next(1, 4), gem.MaxLevel)) }];
        }
    }

    // corrupted is read with the payment: an orb used while this reward is still on its way counts for the next one.
    static async Task DropBoxReward(Player player, EncounterState state, List<Item> rewards, bool corrupted)
    {
        for (int i = 0; i < rewards.Count; i++)
        {
            if (corrupted && ItemsFor(player).ByHash(rewards[i].TypeHash) is { } type)
                rewards[i] = global::Game.CorruptOneDrop(ItemsFor(player), RollsFor(player), UniquesFor(player), MapDevices,
                    DropsFor(player).UniqueWeight, new(rewards[i], type), Random.Shared).Item;
            var at = player.Layout.Near((state.ObjX + 2 + i * 2, state.ObjY));
            var ground = new WorldItemObject(at.X, at.Y, rewards[i]);
            uint id = player.Instance.Ground.Add(ground, player);
            await global::Game.SendGroundItem(player, id, ground, "Ventor's Strongbox reward", justDropped: true);
        }
    }

    static Task<bool> UseItemOnVentorsBox(Player player, byte[] message) =>
        message.Length < InstanceItems.UseItemOnObjectLength
            ? Task.FromResult(false)
            : UseCurrencyOnVentorsBox(player, new(InstanceItems.ReadUseItemOnObject(message)));

    static Task<bool> UseItemTypeOnVentorsBox(Player player, byte[] message) =>
        message.Length < InstanceItems.UseItemTypeOnObjectLength
            ? Task.FromResult(false)
            : UseCurrencyOnVentorsBox(player, new(InstanceItems.ReadUseItemTypeOnObject(message)));

    /// <summary>For the rest of this instance a Vaal Orb corrupts the box, and a Divine Orb breaks its price (poewiki: the Gold
    /// cost becomes "???", no amount of Gold opens it, the Lockpick still works, and more Divine Orbs change nothing). No other
    /// currency changes it.</summary>
    static async Task<bool> UseCurrencyOnVentorsBox(Player player, WorldObjectCurrency use)
    {
        if (player.Layout.Id != VentorsStrongboxArea || player.Instance is not { } instance) return false;
        var state = VentorEncounter(player, instance);
        if (state.InteractiveObjectId == 0 || state.InteractiveObjectId != use.TargetId) return false;
        if (player.Closed || player.LeavingArea) return true;
        if (state.Cleared || instance.HasState(BoxSpent) || player.PlayerLife == 0)
            return await use.Refuse(player, "You cannot use this strongbox right now.");
        if (await LiveAnomalyOwner(player, state) is not { } owner) return true;
        if (player.Closed || player.LeavingArea) return true;
        // Neither the box of an earlier discovery nor one whose last open is paid gives another reward, so they take no orb.
        var ownerStash = PersonalStashOf(owner);
        var box = LoadBox(ownerStash);
        if (!CurrentBox(player, box) || box.Opens >= BoxMaxOpens)
            return await use.Refuse(player, "You cannot use this strongbox right now.");
        if (!PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (state.ObjX, state.ObjY), 20))
            return await use.Refuse(player, "You are too far from the strongbox.");
        // Validation, payment and the box state share Saves.Atomically's persistence gate. External currency sources
        // are deliberately out of scope here: their callbacks must never run while that gate and its transaction are held.
        if (use.Find(player, includeExternalSources: false) is not { } stack)
            return await use.Refuse(player, "The item is unavailable. Carry the currency in your inventory.");
        string? orb = ItemsFor(player).ByHash(stack.Used.Item.TypeHash)?.Id;
        if (orb is not (CurrencyEffects.VaalOrb or CurrencyEffects.DivineOrb))
            return await use.Refuse(player, "This currency does nothing to the strongbox.");
        // As with Lockpick, only the owner may give up the remaining paid opens in this instance.
        if (orb == CurrencyEffects.DivineOrb && player != owner)
            return await use.Refuse(player, "Only the owner of this Anomaly can change the Gold price.");
        // Validate the box and spend the orb under the same lock as CommitBoxOpen.
        Func<Task>? notify = null;
        string? refusal = null;
        Saves.Atomically(() =>
        {
            if (player.Closed || player.LeavingArea) return;
            if (state.Cleared || instance.HasState(BoxSpent) || player.PlayerLife == 0
                || !Instances.TryGetValue(instance, out var current) || current != state
                || RunOwner(player) != owner || !ownerStash.LeagueQuestFlags.Contains(state.AnomalyLqf))
            {
                refusal = "You cannot use this strongbox right now.";
                return;
            }
            var liveBox = LoadBox(ownerStash);
            if (!CurrentBox(player, liveBox) || liveBox.Opens >= BoxMaxOpens)
            {
                refusal = "You cannot use this strongbox right now.";
                return;
            }
            if (instance.HasState(BoxCorrupted))
            {
                refusal = "Target is corrupted.";
                return;
            }
            bool vaal = orb == CurrencyEffects.VaalOrb;
            if (use.Pay(player, stack, $"{(vaal ? "Vaal" : "Divine")} Orb used on Ventor's Strongbox 0x{use.TargetId:x}",
                includeExternalSources: false) is not { } paid)
            {
                refusal = "The item is no longer available.";
                return;
            }
            instance.SetState(vaal ? BoxCorrupted : BoxPriceBroken);
            notify = paid;
        });
        if (notify is null)
            return refusal is null || await use.Refuse(player, refusal);
        await notify();
        var shown = LoadBox(ownerStash);
        if (!state.Cleared && !instance.HasState(BoxSpent) && CurrentBox(player, shown) && shown.Opens < BoxMaxOpens)
            await UpdateVentorAppearance(player, state, shown);
        return true;
    }

    /// <summary>Opens the box for Gold (a click on it). The progress is the run owner's, kept on their account.</summary>
    static async Task OpenVentorsBox(Player player, EncounterState state)
    {
        if (state.Cleared) return;
        if (await LiveAnomalyOwner(player, state) is not { } owner) return;
        var stash = PersonalStashOf(player);
        var box = LoadBox(PersonalStashOf(owner));
        if (!CurrentBox(player, box)) return;
        var rng = Random.Shared;
        if (box.Opens >= BoxMaxOpens)
        {
            // Recover a fifth payment saved by an older server before the box was closed.
            if (CommitBoxOpen(player, owner, state, box, payment: null, next: null, out _))
                await FinishVentorsBox(player, state, dropping: false);
            return;
        }
        var tell = PlayerOf(player);
        if (player.Instance.HasState(BoxPriceBroken))
        {
            await tell.Tell("No amount of Gold opens the box any more. Its lock can still be picked.");
            return;
        }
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
        int opens = box.Opens + 1;
        var next = opens < BoxMaxOpens ? box with { Opens = opens, NextCost = NextBoxCost(cost, rng) } : null;
        if (!CommitBoxOpen(player, owner, state, box, stash, next, out bool corrupted)) return;
        if (next is null) await FinishVentorsBox(player, state, dropping: true);
        else await UpdateVentorAppearance(player, state, next);
        await Send(player, InstanceEntities.Gold(stash.Gold), "0x026e Ventor's Strongbox gold balance");
        await DropBoxReward(player, state, reward, corrupted);
        await tell.Tell(next is null ? "The box is spent."
            : $"The box gives up a reward ({opens} of {BoxMaxOpens} opens). The next open costs {next.Cost:N0} Gold.");
    }

    // 3.29.3d: 0x140c93610 sends the WorldObjectQuickActions row (LockPick = 0) and the chest id.
    // 0x141f99580 writes u16 id, u8 row, u32 object id, big endian.
    const ushort WorldObjectQuickActionId = 0x2d6;

    static async Task<bool> TryLockpick(Player player, byte[] bytes)
    {
        if (bytes.Length != 7 || bytes[2] != 0 || player.Layout.Id != VentorsStrongboxArea
            || player.Instance is not { } instance) return false;
        var state = VentorEncounter(player, instance);
        if (state.ObjPath != VentorsStrongboxPath || state.InteractiveObjectId == 0
            || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(3)) != state.InteractiveObjectId) return false;
        if (state.Cleared || player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        // Only the run owner can abandon all remaining paid opens (local policy).
        if (await LiveAnomalyOwner(player, state) is not { } owner) return true;
        if (owner != player)
        {
            await PlayerOf(player).Tell("Only the owner of this Anomaly can pick the lock.");
            return true;
        }
        var box = LoadBox(PersonalStashOf(owner));
        if (!CurrentBox(player, box) || box.Opens >= BoxMaxOpens) return true;
        if (!await WorldOf(player).WalkUpTo(state.ObjX, state.ObjY, 4, AreaTime(player)) || state.Cleared) return true;
        // ESTIMATED: the action promises a possible item, but the success rate is not in the client tables.
        bool success = Random.Shared.Next(2) == 0;
        var reward = success ? RollBoxReward(player, Random.Shared) : null;
        if (success && reward is null) return true;
        if (!CommitBoxOpen(player, owner, state, box, payment: null, next: null, out bool corrupted)) return true;
        await FinishVentorsBox(player, state, success);
        if (reward is not null) await DropBoxReward(player, state, reward, corrupted);
        await PlayerOf(player).Tell(success ? "You pick the lock. The box is spent." : "The lock breaks. The box is spent.");
        return true;
    }

    // Lockpick snapshots progress before walking. A competing payment invalidates that attempt.
    // Both terminal actions clear the flag and progress together, including any final Gold charge.
    static bool CommitBoxOpen(Player player, Player owner, EncounterState state, BoxProgress expected,
        AccountStash? payment, BoxProgress? next, out bool corrupted)
    {
        var stash = PersonalStashOf(owner);
        bool wasCorrupted = false;
        bool committed = Saves.Atomically(() =>
        {
            if (state.Cleared || player.Instance.HasState(BoxSpent) || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !Instances.TryGetValue(player.Instance, out var current) || current != state
                || RunOwner(player) != owner || !stash.LeagueQuestFlags.Contains(state.AnomalyLqf)
                || LoadBox(stash) != expected) return false;
            if (payment is not null && (player.Instance.HasState(BoxPriceBroken) || payment.TrySpendGold(expected.Cost) is null)) return false;
            wasCorrupted = player.Instance.HasState(BoxCorrupted);
            stash.ChangeModuleData(BoxKey, _ => next is null ? "" : JsonSerializer.Serialize(next));
            if (next is null)
            {
                stash.ChangeLeagueQuestFlags([state.AnomalyLqf], false);
                state.Cleared = true;
                player.Instance.SetState(BoxSpent);
            }
            return true;
        });
        if (committed) state.ConfirmedCosts.Clear();
        corrupted = wasCorrupted;
        return committed;
    }

    static async Task FinishVentorsBox(Player player, EncounterState state, bool dropping)
    {
        state.Cleared = true;
        player.Instance.SetState(BoxSpent);
        await ClearInstanceAnomaly(player, state);
        await UpdateVentorAppearance(player, state, new(BoxMaxOpens));
        if (QuestObjectTypes.Find(VentorsStrongboxPath) is { } boxInfo && boxInfo.Components.ToList().IndexOf("StateMachine") is var smIdx and >= 0)
        {
            var openedSm = VentorsStateMachine().Set("opened", 1).Set("started", 1).Set("dropping_item", dropping ? 1 : 0).Set("complete", 1);
            await global::Game.SendWorldRecord(player, state.InteractiveObjectId,
                InstanceEntities.StateMachineUpdate(state.InteractiveObjectId, (byte)smIdx, openedSm),
                $"0x02bc VentorsStrongbox 0x{state.InteractiveObjectId:x} opened=1 started=1");
        }
    }
}
