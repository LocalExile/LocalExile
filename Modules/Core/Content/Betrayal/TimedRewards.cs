using System.Buffers.Binary;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using GameServer.Core.World;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // 3.29.3d 0x14216aa0f / 0x14216ab28: both countdowns take milliseconds. CraftingSpreeType
    // supplies the input prompt. Its currency arrays are empty, so duration and stacks are local tuning.
    internal sealed record TimedReward(int Rank, int? Spree, string[] Currency)
    {
        public int EssenceTier { get; init; }
        public uint Duration => (uint)(5000 + Rank * 5000);
        public byte[] Window(uint id) => Spree is int row
            ? InstanceWaypoints.OpenUi(0x24, id, (uint)row + 1, PlayerInventories.InventoryId(CraftSlot), Duration)
            : InstanceWaypoints.OpenUi(0x25, id, Duration);

        // CraftingSpreeType's prompts pair Normal/Magic/Rare with masks 1/2/4. Apply the
        // restrictions only at admission. The currencies can then change the item's rarity.
        public bool Accepts(ItemCatalog items, Item item) => Accepts(Spree, items, item);

        public static bool Accepts(int? spree, ItemCatalog items, Item item)
        {
            if (spree is not int row || ClientTables.TableOrEmpty("CraftingSpreeType").Row(row) is not { } recipe
                || items.ByHash(item.TypeHash) is not { } type) return false;
            string id = recipe.Text("Id")!;
            if (id.StartsWith("GemReroll", StringComparison.Ordinal)
                && (items.Gem(type) is not { } gem || id.EndsWith("Support", StringComparison.Ordinal) != gem.IsSupport)) return false;
            if (id.StartsWith("Jewel", StringComparison.Ordinal) || id.StartsWith("AbyssJewel", StringComparison.Ordinal)
                || id.StartsWith("DeliriumJewel", StringComparison.Ordinal))
                return item.Rarity <= ItemRarity.Rare && JewelKind(type) is { } kind && id.StartsWith(kind, StringComparison.Ordinal);
            int mask = recipe.Int("__col6");
            if (mask != 0 && (mask & (1 << (int)item.Rarity)) == 0) return false;
            int[] classes = recipe.Ints("ItemClass");
            return classes.Length == 0 || ClientTables.Table("BaseItemTypes").Row(type.Row)?.IntOrNull("ItemClassesKey")
                is int itemClass && classes.Contains(itemClass);
        }
    }

    // Cameria's three jewel series have no ItemClass filters. Keep the ordinary craft
    // to the same basic jewels as the drop pool, excluding Timeless and Prismatic bases.
    static string? JewelKind(ItemCatalog.BaseType? type) => type switch
    {
        { Class: "AbyssJewel" } when !type.Tags.Contains("abyss_jewel_special") => "AbyssJewel",
        { Class: "Jewel", Cluster: not null } => "DeliriumJewel",
        { Class: "Jewel" } when ItemDrops.Droppable(type) => "Jewel",
        _ => null,
    };

    internal static TimedReward? TimedFor(Member member, bool ruthless, ItemCatalog.BaseType? input = null)
    {
        if (member.Rank is < 1 or > 3) return null;
        int rank = member.Rank;
        if (ruthless)
        {
            // Description2 pairs the ten Research property gambles with the ten class-restricted
            // HardMode*Craft prompts. The jewel station starts at Magic. Supplies are local tuning.
            if (member.Job != Job.Research) return null;
            var theme = RuthlessRewards.Theme(member);
            var kind = theme switch
            {
                "Rings" => "Ring", "Gloves" => "Glove", "Belts" => "Belt", "Amulets" => "Amulet", "Weapons" => "Weapon",
                "Boots" or "Shield" or "BodyArmour" or "Jewel" or "Helmet" => theme,
                _ => null,
            };
            if (kind == null || ClientTables.TableOrEmpty("CraftingSpreeType").First("Id", $"HardMode{kind}Craft") is not { } row)
                return null;
            return new(rank, row.Index, kind == "Jewel"
                ? [CurrencyEffects.OrbOfAlteration, CurrencyEffects.OrbOfAugmentation, CurrencyEffects.RegalOrb]
                : [CurrencyEffects.OrbOfTransmutation, CurrencyEffects.OrbOfAlteration,
                    CurrencyEffects.OrbOfAugmentation, CurrencyEffects.RegalOrb]);
        }
        TimedReward? Craft(string id, params string[] currencies)
        {
            string key = id switch
            {
                "Essences" or "Jewel" or "AbyssJewel" or "DeliriumJewel" when rank == 1 => id,
                "GemReroll" => id + rank + (input != null && Items.Gem(input)?.IsSupport == true ? "Support" : "Skill"),
                _ => id + rank,
            };
            return ClientTables.TableOrEmpty("CraftingSpreeType").First("Id", key) is { } row
                ? new(rank, row.Index, currencies) : null;
        }
        return (member.Job, member.Id) switch
        {
            (Job.Research, "Cameria") => Craft(JewelKind(input) ?? "Jewel", CurrencyEffects.OrbOfTransmutation,
                CurrencyEffects.OrbOfAlteration, CurrencyEffects.OrbOfAugmentation, CurrencyEffects.RegalOrb,
                CurrencyEffects.OrbOfScouring, CurrencyEffects.OrbOfAlchemy, CurrencyEffects.ChaosOrb),
            (Job.Research, "Vorici") => Craft("ChanceScour", CurrencyEffects.OrbOfChance, CurrencyEffects.OrbOfScouring),
            (Job.Research, "Korell") => Craft("Essences") is { } spree ? spree with { EssenceTier = rank + 4 } : null,
            (Job.Research, "Elreon") => Craft("TaintedCurrency", CurrencyEffects.TaintedChaosOrb,
                CurrencyEffects.TaintedExaltedOrb, CurrencyEffects.TaintedDivineTeardrop),
            (Job.Research, "ItThatFled") => Craft("TaintedLinks", CurrencyEffects.TaintedChromaticOrb,
                CurrencyEffects.TaintedJewellersOrb, CurrencyEffects.TaintedOrbOfFusing),
            (Job.Research, "Tora") => Craft("GemReroll", "Metadata/Items/Currency/CurrencyRerollGem"),
            // The Ancestral Artifacts reward mentions hair. Only the Lock targets an item here.
            (Job.Research, "Haku") => Craft("Hinekora", CurrencyEffects.HinekorasLock),
            (Job.Research, "Leo") => Craft("SuperVaal", VaalCorruption.DjinnOrb),
            (Job.Research, "Guff") => Craft("ReflectingMist", CurrencyEffects.ReflectingMist),
            (Job.Research, "Riker") => Craft("Ancient", CurrencyEffects.AncientOrb),
            (Job.Research, "Hillock") => Craft("EldritchImplicits", "Metadata/Items/Currency/CurrencyEldritchEmber" + rank,
                "Metadata/Items/Currency/CurrencyEldritchIchor" + rank),
            (Job.Research, "Vagan") => Craft("Fracture", CurrencyEffects.FracturingOrb),
            (Job.Research, "Aisling") => Craft("VeiledChaos", "Metadata/Items/Currency/CurrencyRerollRareVeiledChaos"),
            (Job.Fortification, "Hillock") => Craft("InfluenceExalts", [.. InfluencedItems.ExaltedOrbs.Keys]),
            (Job.Fortification, "Aisling") => Craft("VeiledExalt", "Metadata/Items/Currency/CurrencyRerollRareVeiled"),
            // Riker's "Protecting Unique Items from Theft (Trapped Chests!)" and the Trapped Stash
            // object use the take-one interaction (ClientStrings 4438 and 4461).
            (Job.Fortification, "Riker") => new(rank, null, []),
            _ => null,
        };
    }

    // Some Standard stations lack prompt text in CraftingSpreeType. Let the owner
    // know which item the supplied currencies can actually modify before starting the timer.
    internal static string? CraftInput(Member member) => (member.Job, member.Id) switch
    {
        (Job.Research, "Cameria") => "a modifiable basic, Abyss or Cluster Jewel",
        (Job.Research, "Elreon") => "a corrupted rare item",
        (Job.Research, "ItThatFled") => "a corrupted item with sockets",
        (Job.Research, "Haku") => "a modifiable item for Hinekora's Lock",
        (Job.Research, "Guff") => "a rare ring or amulet for Reflecting Mist",
        (Job.Research, "Tora") => "a regular skill or support gem",
        (Job.Research, "Riker" or "Leo") => "an eligible unique item",
        (Job.Research, "Vagan") => "a rare item with at least four modifiers",
        (Job.Research, "Hillock") => "a helmet, body armour, gloves or boots for Eldritch implicits",
        (Job.Research, "Korell") => "normal or rare equipment for essence crafting",
        (Job.Fortification, "Hillock") => "an uninfluenced rare item with room for a modifier",
        (_, "Aisling") => "eligible rare equipment for veiled modifiers",
        _ => null,
    };

    // A temporary manager-0 view. Never insert these stacks in PlayerInventories, where
    // they could be taken, saved or spent outside the crafting window.
    const uint RewardInventory = 0x7b24;
    sealed record SavedStack(uint Id, byte X, byte Y, CharacterSaves.SavedItem Item);
    sealed record SavedTimer(uint Station, uint Input, double End, int X, int Y, uint Revision, SavedStack[] Stock, int? Spree = null);

    sealed class TimedWindow(InstanceState instance, uint station, uint input, double end, (int X, int Y) at, InventoryItem[] offers, int? spree = null)
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly string Panel = CraftWindow + station;
        public uint Input = input;
        public readonly int? Spree = spree;
        public readonly List<InventoryItem> Stock = [.. offers];
        public uint Revision;
        public bool Active(Player player) => player.Instance == instance && Current(player) && player.PlayerLife > 0
            && player.ModuleWindow == Panel && AreaTime(player) < end && (Input != 0 || Stock.Count != 0)
            && PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), at, Input == 0 ? ChoiceReach : BenchReach);

        // A module reload discards the typed store. Keep the same offer ids, quantities, revision
        // and absolute deadline for the still-open window. A new connection has no such panel.
        public void Save(ItemCatalog catalog)
        {
            var saved = new SavedTimer(station, Input, end, at.X, at.Y, Revision, [.. Stock.Select(i =>
                new SavedStack(i.Id, i.X, i.Y, CharacterSaves.ToSaved(i.Item, catalog.Mods)))], Spree);
            instance.ContentState[Panel] = JsonSerializer.Serialize(saved, Json);
        }

        public void Forget() => instance.ContentState.TryRemove(Panel, out _);
    }
    static readonly Store<Player, TimedWindow> Windows = new();

    static TimedWindow? Timer(Player player)
    {
        if (Windows.TryGetValue(player, out var active)) return active;
        if (player.ModuleWindow is not { } panel || !panel.StartsWith(CraftWindow, StringComparison.Ordinal)
            || !player.Instance.ContentState.TryGetValue(panel, out string? data) || Owner(player) != player
            || JsonSerializer.Deserialize<SavedTimer>(data, Json) is not { } state || panel != CraftWindow + state.Station)
            return null;
        var catalog = ItemsFor(player);
        return Windows.GetValue(player, _ => new TimedWindow(player.Instance, state.Station, state.Input, state.End,
            (state.X, state.Y), [.. state.Stock.Select(i => new InventoryItem(i.Id, i.X, i.Y,
                CharacterSaves.FromSaved(i.Item, catalog)))], state.Spree) { Revision = state.Revision });
    }

    internal static void RegisterTimedRewards(string id)
    {
        GameEvents.AreaTick.Add(id, p => Safehouses.IsRaid(p) ? Expire : null);
        GameEvents.PlayerLeaving.Add(id, (p, _) => CloseReward(p, departing: true));
        GameEvents.PlayerDied.Add(id, (p, _) => CloseReward(p));
        GameEvents.RowHoldsItems.Add(id, (p, row) => row == CraftSlot && Timer(p) is { Input: not 0 } active && active.Active(p));
        GameEvents.Packet(InstanceBench.CloseId).Add(id, async (p, bytes) =>
        {
            if (InstanceBench.ReadClose(bytes).UiKind is not (0x23 or 0x24 or 0x25)
                || p.ModuleWindow?.StartsWith(CraftWindow, StringComparison.Ordinal) != true) return false;
            await CloseReward(p);
            return true;
        });
        GameEvents.Packet(InstanceItems.PickUpItemId).Add(id, (p, bytes) =>
        {
            if (!Safehouses.IsRaid(p)) return Task.FromResult(false);
            var pick = InstanceItems.ReadPickUpItem(bytes);
            return pick.InventoryId == RewardInventory ? Take(p, pick.ItemId) : Task.FromResult(false);
        });
        GameEvents.Packet(InstanceItems.UseItemOnId).Add(id, (p, bytes) =>
        {
            if (!Safehouses.IsRaid(p)) return Task.FromResult(false);
            var use = InstanceItems.ReadUseItemOn(bytes);
            return use.InventoryId == RewardInventory ? Spend(p, use) : Task.FromResult(false);
        });
        GameEvents.Packet(InstanceItems.UseItemTypeOnId).Add(id, (p, bytes) =>
        {
            // 0x72 also embeds the source inventory after its flag byte. A late shift-repeat
            // from expired supplies must not fall through and consume the player's own stack.
            if (BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(15)) != RewardInventory) return Task.FromResult(false);
            var use = InstanceItems.ReadUseItemTypeOn(bytes);
            return Spend(p, new(RewardInventory, 0, use.TargetInventoryId, use.TargetId), use.TypeHash);
        });
    }

    static Task Expire(Player p, double _) => Timer(p) is { } active && !active.Active(p)
        ? CloseReward(p) : Task.CompletedTask;

    static async Task CloseReward(Player player, bool departing = false)
    {
        if (Timer(player) is not { } active)
        {
            if (player.ModuleWindow?.StartsWith(CraftWindow, StringComparison.Ordinal) == true)
            {
                if (Owner(player) == player) player.Instance.ContentState.TryRemove(player.ModuleWindow, out _);
                player.ModuleWindow = null;
                player.ModuleWindowAnchor = null;
            }
            return;
        }
        await active.Gate.WaitAsync();
        try
        {
            if (!Windows.TryGetValue(player, out var current) || current != active) return;
            Windows.Remove(player);
            active.Forget();
            if (player.ModuleWindow == active.Panel)
            {
                player.ModuleWindow = null;
                player.ModuleWindowAnchor = null;
            }
            if (!departing && Current(player))
                await Send(player, InstanceInventories.RemoveInventory(RewardInventory), "0x00c1 end safehouse timer");
        }
        finally { active.Gate.Release(); }
    }

    internal static InventoryItem[] Stock(TimedReward reward, ItemCatalog catalog, Func<uint> nextId, Func<Item?> unique,
        EssenceCrafting essences, Random rng)
    {
        var stock = new List<InventoryItem>();
        if (reward.Spree == null)
        {
            // Six 2x4 columns fit even the largest uniques in the 12x5 steal grid.
            for (byte i = 0; i < reward.Rank * 2; i++)
                if (unique() is { } item && catalog.ByHash(item.TypeHash) is { Width: <= 2, Height: <= 4 })
                    stock.Add(new(nextId(), (byte)(2 * i), 0, item with { Identified = true }));
        }
        else
        {
            // Each essence must be usable on equipment. Eight slots fill the 2×4 supply grid.
            var currency = reward.EssenceTier == 0 ? reward.Currency
                : essences.All.Where(e => e.Tier == reward.EssenceTier).OrderBy(_ => rng.Next()).Take(8).Select(e => e.Id).ToArray();
            foreach (string id in currency)
            {
                if (catalog.ById(id) is not { Supported: true } type) return [];
                int count = id switch
                {
                    CurrencyEffects.OrbOfChance or CurrencyEffects.OrbOfScouring or CurrencyEffects.OrbOfAlteration => 5 * reward.Rank,
                    CurrencyEffects.ReflectingMist or CurrencyEffects.HinekorasLock or CurrencyEffects.OrbOfTransmutation
                        or CurrencyEffects.RegalOrb => 1,
                    _ => InfluencedItems.ExaltedOrbs.ContainsKey(id) ? 1 : reward.Rank,
                };
                stock.Add(new(nextId(), (byte)(stock.Count % 2), (byte)(stock.Count / 2),
                    ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(type.MaxStack, count) }));
            }
        }
        return [.. stock];
    }

    // 0x0259 identifies the station. 0x025a (0x14215a01a) echoes it and binds the supplies
    // inventory (2x4 at 0x140394dd0) or the steal grid (12x5 at 0x140398110).
    async Task StartTimer(Player player, Live live, TimedReward reward)
    {
        if (!GameEvents.AllowsLoot(player) || Timer(player) != null) return;
        var run = live.Run;
        if (run.Plan.RewardCell is not { } at) return;
        var items = ItemsOf(player);
        bool craft = reward.Spree != null;
        var rng = AreaRng(player);
        var stock = Stock(reward, ItemsFor(player), items.NewItemId, () => DropsFor(player).UniqueDrop(run.Level, rng)?.Item,
            EssencesFor(player), rng);
        if (stock.Length == 0) return;
        uint input = 0;
        if (craft)
        {
            if (items.Items(CraftSlot) is not [var slot]
                || !reward.Accepts(ItemsFor(player), slot.Item)
                || !stock.Any(orb => Roll(player, slot.Item, orb.Item, new Random(0), out _) != null))
            {
                await PlayerOf(player).Tell("Place an eligible item without socketed gems in the bench first.");
                return;
            }
            input = slot.Id;
        }
        else if (items.Items(PlayerInventories.Cursor).Count > 0)
        {
            await PlayerOf(player).Tell("Clear your cursor before opening the trapped stash.");
            return;
        }
        uint id = run.Cache;
        var grid = new InstanceInventories.Slot(26, 0x12, craft ? (byte)2 : (byte)12, craft ? (byte)4 : (byte)5);
        var supply = InstanceInventories.AddInventory(RewardInventory, grid, 0, stock,
            flags: InstanceInventories.FlagNotWritable | InstanceInventories.FlagSkipScans);
        var session = new TimedWindow(player.Instance, id, input, AreaTime(player) + reward.Duration / 1000d, at, stock, reward.Spree);
        if (Windows.GetValue(player, _ => session) != session) return;
        run.Cache = 0;
        Persist(player, live);
        session.Save(ItemsFor(player));
        await Send(player, supply, $"0x00c0 safehouse {stock.Length} temporary stacks");
        await Send(player, new LoginWriter().U16(0x025a).U32(id).U32(RewardInventory).ToArray(),
            $"0x025a start {run.Plan.Member.Id} reward 0x{id:x}");
        await UseStation(player, id);
        if (!craft) await Safehouses.Trap(player, run, id);
    }

    static Item? Roll(Player player, Item item, Item orb, Random rng, out Item? reflected)
    {
        reflected = null;
        if (item.MercenaryLocked || item.Foreseeing || item.SkinTransferSource != null || item.StackSize != 1
            || !item.Identified || item.Sockets.Any(s => s.Gem != null)
            || RefusedByState(player, orb, item) != null || GameEvents.FirstCurrencyRefusal(player, item, orb.TypeHash) != null)
            return null;
        string? currency = ItemsFor(player).ByHash(orb.TypeHash)?.Id;
        if (currency == CurrencyEffects.HinekorasLock) return RollsFor(player).ApplyLock(item, rng);
        if (currency == CurrencyEffects.ReflectingMist)
        {
            var rolls = RollsFor(player);
            if (rolls.ReflectRefusal(item) != null || ItemsOf(player).Items(PlayerInventories.Cursor).Count != 0) return null;
            var pair = rolls.Reflect(item, rng);
            reflected = pair.Copy;
            return pair.Kept;
        }
        var result = CurrencyResult(player, item, orb.TypeHash, rng);
        return result == null || ReferenceEquals(result, VaalCorruption.Destroyed) || !Item.CanSerialize(result.Components) ? null : result;
    }

    static async Task<bool> Spend(Player player, InstanceItems.UseItemOn use, uint? repeat = null)
    {
        if (Timer(player) is not { } active) return true;
        await active.Gate.WaitAsync();
        try
        {
            if (!Windows.TryGetValue(player, out var current) || current != active || !active.Active(player)
                || active.Input == 0 || use.TargetInventoryId != PlayerInventories.InventoryId(CraftSlot)
                || Owner(player) != player || !GameEvents.AllowsLoot(player)) return true;
            var items = ItemsOf(player);
            int index = active.Stock.FindIndex(i => repeat != null ? i.Item.TypeHash == repeat : i.Id == use.ItemId);
            if (index < 0 || items.Items(CraftSlot) is not [var slot] || slot.Id != use.TargetId) return true;
            var orb = active.Stock[index];
            // ClientStrings 4462: craft as much as you can. The client can swap the bench item
            // during the countdown. Reapply admission to each replacement, not to a continued
            // craft whose earlier currency changed its rarity (e.g. Chance followed by Scouring).
            bool accepted = slot.Id == active.Input || TimedReward.Accepts(active.Spree, ItemsFor(player), slot.Item);
            if (!accepted || Roll(player, slot.Item, orb.Item, AreaRng(player), out var reflected) is not { } result)
            {
                ushort error = RefusedByState(player, orb.Item, slot.Item) ?? (slot.Item switch
                {
                    { Identified: false } => 1212, // ItemErrorTargetNotIdentified
                    _ when slot.Item.Sockets.Any(s => s.Gem != null) => 1230, // ItemErrorSocketsNotEmpty
                    _ when accepted && ItemsFor(player).ByHash(orb.Item.TypeHash) is { } orbType
                        && (orbType.Id == CurrencyEffects.FracturingOrb
                            || ItemsFor(player).CurrencyAction(orbType) == "fracture_random_mod")
                        && FractureRefusalError(player, slot.Item) is ushort fractureError => fractureError,
                    // Other Roll() preconditions (MercenaryLocked, Foreseeing, SkinTransferSource, StackSize != 1).
                    _ => 5262, // ItemErrorCraftingGenericFailure
                });
                await Send(player, InstanceProtocol.FailedToApplyCurrencyMessage(error), "0x0018 safehouse currency refused");
                await Send(player, InstanceItems.ItemUsed(orb.Item.TypeHash, RewardInventory, orb.Id, result: error),
                    "0x0263 safehouse currency refused");
                return true;
            }
            const byte cursor = PlayerInventories.Cursor;
            InventoryItem? copy = null;
            var changed = Saves.Atomically(() =>
            {
                if (reflected != null && items.Items(cursor).Count != 0
                    || items.Items(CraftSlot) is not [var currentSlot] || currentSlot != slot
                    || items.Change(CraftSlot, slot.Id, _ => result) is not { } placed) return null;
                if (reflected != null) copy = items.Add(cursor, 0, 0, reflected);
                return placed;
            });
            if (changed == null) return true;
            active.Input = slot.Id;
            InventoryItem[] update = [];
            if (orb.Item.StackSize == 1) active.Stock.RemoveAt(index);
            else
            {
                active.Stock[index] = orb with { Item = orb.Item with { StackSize = (ushort)(orb.Item.StackSize - 1) } };
                update = [active.Stock[index]];
            }
            active.Revision++;
            active.Save(ItemsFor(player));
            await Send(player, InstanceItems.InventoryChange(RewardInventory, active.Revision, [orb.Id], update),
                "0x00bf safehouse currency spent");
            await ShowResult(player, changed);
            if (copy != null)
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(cursor), items.NextRevision(cursor), [], [copy]),
                    "0x00bf safehouse reflected copy");
            await Send(player, InstanceItems.CurrencyUseEffect(0, 0, 2, 4, orb.Item.TypeHash, use.TargetInventoryId),
                "0x0225 safehouse currency effect");
        }
        finally { active.Gate.Release(); }
        return true;
    }

    static async Task<bool> Take(Player player, uint itemId)
    {
        if (Timer(player) is not { } active) return true;
        await active.Gate.WaitAsync();
        try
        {
            if (!Windows.TryGetValue(player, out var current) || current != active || !active.Active(player) || active.Input != 0
                || Owner(player) != player || !GameEvents.AllowsLoot(player)
                || active.Stock.FirstOrDefault(i => i.Id == itemId) is not { } choice) return true;
            const byte cursor = PlayerInventories.Cursor;
            var items = ItemsOf(player);
            if (items.Items(cursor).Count != 0) return true;
            var held = items.Put(cursor, choice with { X = 0, Y = 0 });
            uint[] removed = [.. active.Stock.Select(i => i.Id)];
            active.Stock.Clear();
            active.Revision++;
            active.Save(ItemsFor(player));
            await Send(player, InstanceItems.InventoryChange(RewardInventory, active.Revision, removed, []),
                "0x00bf trapped stash claimed");
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(cursor), items.NextRevision(cursor), [], [held]),
                "0x00bf take one trapped stash item");
        }
        finally { active.Gate.Release(); }
        return true;
    }
}
