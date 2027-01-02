using System.Numerics;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Trade;
using GameServer.Modding;
using GameServer.Core;
using Wire = GameServer.Core.Protocol.Instance.InstanceCurrencyExchange;

namespace GameServer.Modules.CurrencyExchange;

/// <summary>Faustus's Currency Exchange at the official leagues' prices (Agents/docs/protocol/29-currency-exchange.md): the module only
/// reads the prices from <c>data/</c>, and never connects to anything itself.</summary>
public sealed class CurrencyExchangeModule : IModule
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadCurrencyExchangeModuleData()
    {
        FaustusLine = LoadFaustusLine();
    }

    const string SaveKey = "currency-exchange", UnlockKey = "currency-exchange.act6-unlocked", Window = "currency-exchange", RatesFile = ExchangeRateStore.File;
    const double SettleEverySeconds = 30;

    static ExchangeOptions Options => ExchangeRateStore.Options;
    static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Starts full: the first tick in an area settles, so what filled while the player was away shows as they arrive.</summary>
    sealed class Timer { public double Seconds = SettleEverySeconds; public bool Arrived; }

    readonly ConditionalWeakTable<IPlayer, Timer> _timers = new();
    readonly object _ratesLock = new();
    ExchangeRates? _rates;
    Dictionary<string, ExchangePrice>? _baselinePrices;
    DateTime _ratesWritten;
    IModuleContext _module = null!;

    /// <summary>This module's game data, built in a fixed order when it loads: before the Gateway listens, as the
    /// Gateway's own (WorldLoader). Tests that use the module call it once.</summary>
    public static void LoadData()
    {
        LoadCurrencyExchangeModuleData();
        ExchangeItems.LoadExchangeMarketData();
    }

    /// <inheritdoc/>
    public void Load(IModuleContext module)
    {
        LoadData();
        _module = module;
        GameEvents.PlayerEntered.Add(module.Manifest.Id, player =>
        {
            RecordAct6UnlockIfReached(player);
            return Task.CompletedTask;
        });
        GameEvents.NpcOption.Add(module.Manifest.Id, async talk =>
        {
            if (!talk.Script.Contains("CurrencyExchangeWindow", StringComparison.Ordinal)) return false;
            await Open(talk.ModPlayer, shortcut: true);
            return true;
        });
        GameEvents.Command(module.Manifest.Id, "exchange", "/exchange (opens the Currency Exchange)", (player, args) => Open(PlayerOf(player)));
        Handle(Wire.RequestOrdersId, (player, _) => SendOrders(player));
        Handle(Wire.RequestFeeId, (player, m) => SendFee(player, Wire.ReadU32(m.Span)));
        Handle(Wire.RequestPartnersId, (player, m) => SendPartners(player, Wire.ReadU32(m.Span)));
        Handle(Wire.RequestMarketId, (player, m) => SendMarket(player, Wire.ReadRequestMarket(m.Span)));
        Handle(Wire.PlaceOrderId, (player, m) => Place(player, Wire.ReadPlaceOrder(m.Span)));
        Handle(Wire.CloseOrderId, (player, m) => Close(player, Wire.ReadU32(m.Span)));
        Handle(Wire.ClaimId, (player, m) => Claim(player, Wire.ReadClaim(m.Span)));
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(async (player, seconds) =>
        {
            var modPlayer = PlayerOf(player);
            var timer = _timers.GetOrCreateValue(modPlayer);
            if ((timer.Seconds += seconds) < SettleEverySeconds) return;
            timer.Seconds = 0;
            await Settle(modPlayer);
            // Faustus's bag does not outlast an area: it is lit again on arriving, if anything waits.
            if (timer.Arrived || !WorldOf(modPlayer).PlayerReady) return;
            timer.Arrived = true;
            if (!BookOf(modPlayer).HasClaims) return;
            await SendOrders(modPlayer);
            await Light(modPlayer);
        }));
    }

    static bool HasAct6Evidence(Player player) =>
        player.Layout.Id.StartsWith("2_", StringComparison.Ordinal)
        || MapDevices.IsMapArea(player.Layout.Hash)
        || ClientHasQuestFlag(player, "Visited-6_town")
        || ClientHasQuestFlag(player, "EndGameAvailable")
        || player.Character.LeagueQuestFlags.Contains(Quests.League.LillyHideoutUnlocked)
        || player.Character.LeagueQuestFlags.Contains(Quests.League.VillageFaustusMet)
        || player.Character.LeagueQuestFlags.Contains(Quests.League.VillageFaustusMetInKingsmarch);

    static void RecordAct6UnlockIfReached(Player player)
    {
        if (!Saves.IsOpen || !HasAct6Evidence(player)) return;
        var account = WorldOf(PlayerOf(player)).AccountData;
        if (account.Get(UnlockKey) != "1")
            account.Change(UnlockKey, _ => "1");
    }

    public static bool IsUnlocked(Player player)
    {
        if (HasAct6Evidence(player))
        {
            RecordAct6UnlockIfReached(player);
            return true;
        }
        return Saves.IsOpen && WorldOf(PlayerOf(player)).AccountData.Get(UnlockKey) == "1";
    }

    void Handle(ushort opcode, Func<IPlayer, ReadOnlyMemory<byte>, Task> run) => GameEvents.Packet(opcode).Add(_module.Manifest.Id, async (player, bytes) =>
    {
        if (!IsUnlocked(player))
        {
            await PlayerOf(player).Tell("The Currency Exchange unlocks in Act 6 (Lioneye's Watch).");
            return true;
        }
        if (opcode is Wire.PlaceOrderId or Wire.CloseOrderId or Wire.ClaimId
            && (player.ModuleWindow != Window || player.Closed || player.LeavingArea || player.PlayerLife == 0)) return true;
        await run(PlayerOf(player), bytes);
        return true;
    });

    Task Light(IPlayer player) => player.Send(Wire.OrdersWaiting(), "0x02fa orders wait to be claimed");

    async Task Open(IPlayer player, bool shortcut = false)
    {
        var raw = PlayerOf(player);
        var dialogue = global::Game.NpcDialogue.ForOption(raw);
        bool unlocked = IsUnlocked(raw);
        if (shortcut || unlocked)
        {
            if (await CloseNpcForOtherPanel(raw, "0x0084 close NPC dialogue for the Currency Exchange",
                raw.ActionCount, dialogue) is not { } closed) return;
            dialogue = closed;
        }
        if (!unlocked)
        {
            await player.Tell("The Currency Exchange unlocks in Act 6 (Lioneye's Watch).");
            return;
        }
        lock (raw.Npcs)
        {
            if (!dialogue.Current()) return;
            raw.StashOpen = false;
            raw.GuildStashOpen = false;
            raw.TradeStashOpen = false;
        }
        await ModuleWorld.OpenWindow(raw, Window, InstanceWaypoints.OpenUi(Wire.WindowUi),
            "0x007b open the Currency Exchange", dialogue);
    }

    ExchangeItems ItemsOf(IPlayer player) => ExchangeItems.For(WorldOf(player).Crafting);

    // Baseline chaos values for stock usability when data/currency-exchange-rates.json (liveeconomy) is absent.
    // Whenever data/currency-exchange-rates.json is present, it always takes priority.
    static readonly Dictionary<string, double> CoreBaselineChaos = new(StringComparer.Ordinal)
    {
        ["Metadata/Items/Currency/CurrencyRerollRare"] = 1.0,                 // Chaos Orb
        ["Metadata/Items/Currency/CurrencyModValues"] = 150.0,                // Divine Orb
        ["Metadata/Items/Currency/CurrencyAddModToRare"] = 15.0,              // Exalted Orb
        ["Metadata/Items/Currency/CurrencyDuplicate"] = 120_000.0,            // Mirror of Kalandra
        ["Metadata/Items/Currency/CurrencyDuplicateShard"] = 6_000.0,         // Mirror Shard
        ["Metadata/Items/Currency/CurrencyHinekorasLock"] = 12_000.0,         // Hinekora's Lock
        ["Metadata/Items/Currency/CurrencyImprintOrb"] = 50_000.0,            // Eternal Orb
        ["Metadata/Items/Currency/CurrencyAddModToMagic"] = 0.03,             // Orb of Augmentation
        ["Metadata/Items/Currency/CurrencyUpgradeToMagic"] = 0.02,            // Orb of Transmutation
        ["Metadata/Items/Currency/CurrencyRerollMagic"] = 0.1,                // Orb of Alteration
        ["Metadata/Items/Currency/CurrencyUpgradeMagicToRare"] = 0.5,         // Regal Orb
        ["Metadata/Items/Currency/CurrencyUpgradeToRare"] = 0.2,              // Orb of Alchemy
        ["Metadata/Items/Currency/CurrencyUpgradeRandomly"] = 0.1,            // Orb of Chance
        ["Metadata/Items/Currency/CurrencyConvertToNormal"] = 0.3,            // Orb of Scouring
        ["Metadata/Items/Currency/CurrencyCorrupt"] = 0.5,                    // Vaal Orb
        ["Metadata/Items/Currency/CurrencyRerollSocketLinks"] = 0.2,          // Orb of Fusing
        ["Metadata/Items/Currency/CurrencyRerollSocketNumbers"] = 0.05,       // Jeweller's Orb
        ["Metadata/Items/Currency/CurrencyRerollSocketColours"] = 0.08,       // Chromatic Orb
        ["Metadata/Items/Currency/CurrencyPassiveRefund"] = 0.4,              // Orb of Regret
        ["Metadata/Items/Currency/CurrencyAtlasPassiveRefund"] = 0.5,         // Orb of Unmaking
        ["Metadata/Items/Currency/CurrencyRemoveMod"] = 10.0,                 // Orb of Annulment
        ["Metadata/Items/Currency/CurrencyRerollImplicit"] = 0.2,             // Blessed Orb
        ["Metadata/Items/Currency/CurrencyGemQuality"] = 1.0,                 // Gemcutter's Prism
        ["Metadata/Items/Currency/CurrencyFlaskQuality"] = 0.35,              // Glassblower's Bauble
        ["Metadata/Items/Currency/CurrencyMapQuality"] = 0.4,                 // Cartographer's Chisel
        ["Metadata/Items/Currency/CurrencyArmourQuality"] = 0.02,             // Armourer's Scrap
        ["Metadata/Items/Currency/CurrencyWeaponQuality"] = 0.05,             // Blacksmith's Whetstone
        ["Metadata/Items/Currency/CurrencyIdentification"] = 0.005,           // Scroll of Wisdom
        ["Metadata/Items/Currency/CurrencyPortal"] = 0.01,                    // Portal Scroll
        ["Metadata/Items/Currency/CurrencyRerollMapType"] = 0.2,              // Orb of Horizons
        ["Metadata/Items/Currency/CurrencyUpgradeMapTier"] = 2.0,             // Harbinger's Orb
        ["Metadata/Items/Currency/CurrencyRerollUnique"] = 12.0,              // Ancient Orb
        ["Metadata/Items/Currency/CurrencyFractureOrb"] = 600.0,              // Fracturing Orb
        ["Metadata/Items/Currency/CurrencyVeiledOrb"] = 800.0,                // Veiled Orb
        ["Metadata/Items/Currency/CurrencyRerollDefences"] = 50.0,            // Sacred Orb
        ["Metadata/Items/Currency/CurrencyConflictOrb"] = 80.0,               // Orb of Conflict
        ["Metadata/Items/Currency/CurrencyUpgradeInfluenceMod"] = 300.0,      // Orb of Dominance
        ["Metadata/Items/Currency/CurrencyEnkindlingOrb"] = 0.3,              // Enkindling Orb
        ["Metadata/Items/Currency/CurrencyInstillingOrb"] = 0.3,              // Instilling Orb
        ["Metadata/Items/Currency/CurrencyStrongboxQuality"] = 0.25,          // Engineer's Orb
    };

    const string BaselineLeague = "Baseline";

    /// <summary>The built-in baseline price of every exchange item, built once; the fallback for rates files that do
    /// not price an item (see <see cref="WithUnpricedAtBaseline"/>).</summary>
    Dictionary<string, ExchangePrice> BaselinePricesOf(ExchangeItems items)
    {
        lock (_ratesLock)
        {
            if (_baselinePrices is null)
            {
                var prices = new Dictionary<string, ExchangePrice>(StringComparer.Ordinal);
                foreach (var row in items.ByHash.Values)
                {
                    double chaos = CoreBaselineChaos.TryGetValue(row.Id, out double fixedChaos)
                        ? fixedChaos
                        : row.ItemsPerGold
                            ? Math.Max(0.01, 0.25 / Math.Max(1u, row.Fee))
                            : Math.Clamp(row.Fee / 50.0, 0.25, 2_000.0);
                    double volume = Math.Max(5_000.0, chaos * 50.0);
                    prices[row.Id] = new ExchangePrice(chaos, volume);
                }
                _baselinePrices = prices;
            }
            return _baselinePrices;
        }
    }

    ExchangeRates BaselineRates(ExchangeItems items)
    {
        var prices = BaselinePricesOf(items);
        lock (_ratesLock)
        {
            long hour = ExchangeRates.QuantizeHour(Now);
            return new ExchangeRates(hour, BaselineLeague, new Dictionary<string, Dictionary<string, ExchangePrice>>(StringComparer.Ordinal)
            {
                [ExchangeRates.Standard] = prices,
                [BaselineLeague] = prices,
            }, Hours: 1);
        }
    }

    ExchangeRates? Rates(ExchangeItems items)
    {
        lock (_ratesLock)
        {
            var file = new FileInfo(RatesFile);
            if (!file.Exists)
            {
                _rates = null;
                _ratesWritten = default;
                return BaselineRates(items);
            }
            if (file.LastWriteTimeUtc == _ratesWritten && _rates is not null) return _rates;
            try
            {
                _rates = ExchangeRates.Parse(File.ReadAllText(RatesFile));
                _ratesWritten = file.LastWriteTimeUtc;
                _module.Log($"rates of {DateTimeOffset.FromUnixTimeSeconds(_rates?.SourceHour ?? 0):u}, current league {_rates?.Current}");
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                _module.Log($"{RatesFile} cannot be read, the rates stay as they were: {e.Message}");
            }
            return _rates ?? BaselineRates(items);
        }
    }

    /// <summary>The market this player trades on; falls back to built-in baseline rates when no rates file is present.</summary>
    ExchangeMarket? MarketOf(IPlayer player)
    {
        var items = ItemsOf(player);
        if (Rates(items) is not { } rates) return null;
        var options = Options;
        if (rates.Current != BaselineLeague && Now - rates.SourceHour > options.MaxRateAgeDays * 86400) return null;
        var league = player.League == ExchangeRates.Standard ? options.StandardPrices : options.LeaguePrices;
        return rates.Prices(league == ExchangeRatesLeague.Standard) is { } prices
            ? new(rates, WithUnpricedAtBaseline(items, prices), hash => items.ByHash.TryGetValue(hash, out var row) ? row.Id : null, options.SpreadScale, options.VolumeShare,
                options.PatientRange, options.PatientSpeed, options.CatchUpHours) : null;
    }

    /// <summary>The digests only price what the live league trades, which leaves
    /// items of this client's exchange with no market at all (the 3.29 scarab families, the shard currencies; live 2026-12-01,
    /// a Horned Scarab of Glittering): those trade at the built-in baseline.</summary>
    Dictionary<string, ExchangePrice> WithUnpricedAtBaseline(ExchangeItems items, Dictionary<string, ExchangePrice> prices)
    {
        var baseline = BaselinePricesOf(items);
        if (baseline.All(p => prices.ContainsKey(p.Key))) return prices;
        var merged = new Dictionary<string, ExchangePrice>(prices, StringComparer.Ordinal);
        foreach (var price in baseline) merged.TryAdd(price.Key, price.Value);
        return merged;
    }

    ExchangeBook BookOf(IPlayer player) => ExchangeBook.Parse(WorldOf(player).AccountData.Get(SaveKey));

    bool Save(IPlayer player, Action<ExchangeBook> change) => WorldOf(player).AccountData.Change(SaveKey, json =>
    {
        var book = ExchangeBook.Parse(json);
        change(book);
        return book.Serialize();
    });

    static Wire.Order ToWire(ExchangeOrder o, ExchangeMarket? market)
    {
        // A completed order stays claimable in the book. Its first withdrawal (from either side) switches the row's wire state to Removed.
        var state = o.State == Wire.OrderState.Completed && (o.Claimed || o.ClaimWant < o.Bought) ? Wire.OrderState.Removed : o.State;
        uint balance = state == Wire.OrderState.Completed ? o.GoldPaid : o.Remaining;
        var (give, get) = state == Wire.OrderState.Listed && market?.Trade(o.Have, o.Want) is { } quote
            ? quote : ((ushort)0, (ushort)0);
        return new(o.Id, "", o.Have, o.Want, o.HaveCount, o.ClaimHave, o.ClaimWant, balance, o.RatioHave, o.RatioWant, give, get, state)
            { PlacedAt = o.PlacedAt };
    }

    Task SendOrder(IPlayer player, ExchangeOrder order, string why, bool placed = false) =>
        player.Send(Wire.OrderChanged(ToWire(order, MarketOf(player)), placed), $"0x02f3 order {order.Id}: {why}");

    Task SendOrders(IPlayer player)
    {
        var market = MarketOf(player);
        var orders = BookOf(player).Orders;
        return player.Send(Wire.Orders([.. orders.Select(o => ToWire(o, market))], (byte)Math.Clamp(Options.OrderSlots, 1, 255)),
            $"0x02e9 {orders.Count} Currency Exchange orders");
    }

    static readonly string[] CurrencyExchangeFeeInputs = ["base_fee", "gold_fee", "items_per_gold"];

    /// <summary>The table's fee by the option: gold per item, or for a cheap item items per gold, which a dearer fee
    /// makes fewer; at least 1. A <see cref="ExchangeOptions.GoldFee"/> of exactly 0 makes it 0 (free), a negative or
    /// non-finite one counts as 1, and a <c>currency_exchange_gold_fee</c> quantity still overrides the result either
    /// way: exactly 0 is free, anything else at least 1.</summary>
    static uint FeeOf(IPlayer player, ExchangeItems.Row row)
    {
        double multiplier = Options.GoldFee;
        if (!double.IsFinite(multiplier) || multiplier < 0) multiplier = 1;
        bool free = multiplier == 0;
        double fee = free ? 0 :
            Math.Max(1, Math.Round(row.ItemsPerGold ? row.Fee / Math.Max(multiplier, .01) : row.Fee * multiplier));
        if (Quantities.HasOverrides)
            fee = Quantities.OfDouble("currency_exchange_gold_fee", fee, CurrencyExchangeFeeInputs,
                [row.Fee, multiplier, row.ItemsPerGold ? 1 : 0], LeagueFor(PlayerOf(player)));
        return fee == 0 ? 0 : (uint)Math.Clamp(fee, 1, uint.MaxValue);
    }

    Task SendFee(IPlayer player, uint item)
    {
        if (!ItemsOf(player).ByHash.TryGetValue(item, out var row)) return Task.CompletedTask;
        uint fee = FeeOf(player, row);
        // The client takes a fee of 0 for one it has not heard yet, and works out items per gold as (amount + fee - 1)
        // / fee in 32 bits: a free order goes out as a billion items per gold, which shows as 1 gold for any amount an
        // order takes.
        return fee == 0
            ? player.Send(Wire.Fee(item, 1_000_000_000, true), $"0x02f7 gold fee of {row.Id}: free")
            : player.Send(Wire.Fee(item, fee, row.ItemsPerGold), $"0x02f7 gold fee of {row.Id}: {fee}");
    }

    Task SendPartners(IPlayer player, uint item)
    {
        var market = MarketOf(player);
        uint[] partners = market is null ? [] : [.. ItemsOf(player).ByHash.Keys.Where(hash => hash != item && market.Trades(hash))];
        return player.Send(Wire.Partners(item, partners), "0x02f2 what trades against an item");
    }

    Task SendMarket(IPlayer player, (uint Low, uint High) pair)
    {
        var market = MarketOf(player);
        var used = market is null ? null : BookOf(player).UsedAt(market.Hour);
        return player.Send(Wire.Market(pair.Low, pair.High, market?.Levels(pair.Low, pair.High, used: used) ?? [], market?.Levels(pair.High, pair.Low, used: used) ?? []),
            $"0x02f4 market {pair.Low:x8} / {pair.High:x8}");
    }

    async Task Place(IPlayer player, Wire.PlaceOrder request)
    {
        var items = ItemsOf(player);
        if (request.Want == request.Have || request.WantCount is 0 or >= 1_000_000 || request.HaveCount is 0 or >= 1_000_000
            || !items.ByHash.TryGetValue(request.Want, out var want) || !items.ByHash.ContainsKey(request.Have))
        {
            await player.Send(Wire.Error(Wire.ErrorInvalidRequest), "0x02f9 Currency Exchange invalid request");
            return;
        }
        if (MarketOf(player) is not { } market || market.Trade(request.Want, request.Have) is null)
        {
            await player.Send(Wire.Error(Wire.ErrorMarketDisabled), "0x02f9 Currency Exchange market unavailable");
            await player.Tell("Currency Exchange: there is no market for these two items.");
            return;
        }
        uint divisor = (uint)BigInteger.GreatestCommonDivisor(request.WantCount, request.HaveCount);
        uint ratioWant = request.WantCount / divisor, ratioHave = request.HaveCount / divisor;
        if (ratioWant > ExchangeRatio.Max || ratioHave > ExchangeRatio.Max)
        {
            await player.Send(Wire.Error(Wire.ErrorInvalidRequest), "0x02f9 Currency Exchange ratio out of range");
            return;
        }
        if (BookOf(player).Orders.Count >= Options.OrderSlots)
        {
            await player.Send(Wire.Error(Wire.ErrorTooManyOrders), "0x02f9 Currency Exchange too many orders");
            await player.Tell("Currency Exchange: maximum number of active orders reached.");
            return;
        }
        ulong fee = FeeOf(player, want);
        ulong gold = fee == 0 ? 0 : want.ItemsPerGold ? (request.WantCount + fee - 1) / fee : request.WantCount * fee;
        if (gold > uint.MaxValue)
        {
            await player.Send(Wire.Error(Wire.ErrorGenericOrderFailure), "0x02f9 Currency Exchange gold fee overflow");
            await player.Tell("Currency Exchange: not enough gold.");
            return;
        }

        ExchangeOrder? placed = null;
        var filled = new List<ExchangeOrder>();
        bool paid = await WorldOf(player).PayCurrency(request.Have, (int)request.HaveCount, (uint)gold, () => Save(player, book =>
        {
            // It meets this hour's market at once, with what the book's other orders left of it.
            placed = new ExchangeOrder
            {
                Id = book.NextId++, Want = request.Want, Have = request.Have, WantCount = request.WantCount, HaveCount = request.HaveCount,
                Remaining = request.HaveCount, RatioWant = (ushort)ratioWant, RatioHave = (ushort)ratioHave, State = Wire.OrderState.Listed,
                LastHour = market.Hour - 3600, PlacedAt = Now, GoldPaid = (uint)gold,
            };
            book.Orders.Add(placed);
            filled = book.Settle(market, Now);
        }), $"Currency Exchange order, {gold} gold");
        if (!paid)
        {
            var owner = PlayerOf(player);
            var stash = PersonalStashOf(owner);
            var inv = global::Game.ItemsOf(owner);
            bool enoughGold = stash.Gold >= gold;
            long ownedHave = (long)inv.Count(PlayerInventories.MainInventory, request.Have) + stash.CountOf(request.Have);
            bool enoughCurrency = ownedHave >= request.HaveCount;
            if (!enoughCurrency && enoughGold)
            {
                await player.Send(Wire.Error(Wire.ErrorCouldNotFindSellItems), "0x02f9 Currency Exchange insufficient currency");
                await player.Tell("Currency Exchange: not enough currency.");
            }
            else if (!enoughGold && enoughCurrency)
            {
                await player.Send(Wire.Error(Wire.ErrorGenericOrderFailure), "0x02f9 Currency Exchange insufficient gold");
                await player.Tell($"Currency Exchange: not enough gold (need {gold}, have {stash.Gold}).");
            }
            else
            {
                await player.Send(Wire.Error(Wire.ErrorGenericOrderFailure), "0x02f9 Currency Exchange insufficient currency and gold");
                await player.Tell("Currency Exchange: not enough currency or gold.");
            }
            return;
        }
        await SendMarket(player, (Math.Min(request.Want, request.Have), Math.Max(request.Want, request.Have)));
        await SendFilled(player, filled, placed);
    }

    /// <summary>What filled, and for what completed one notification and one of Faustus's lines, however many: after a night away they would overlap.</summary>
    async Task SendFilled(IPlayer player, List<ExchangeOrder> filled, ExchangeOrder? placed = null)
    {
        bool completed = filled.Exists(o => o.State == Wire.OrderState.Completed);
        if (completed) await player.Send(Wire.OrderCompleted(), "0x02f8 an order completed");
        if (placed is not null) await SendOrder(player, placed, "placed", placed: Options.FaustusSpeaks);
        foreach (var order in filled)
            if (order != placed) await SendOrder(player, order, "filled");
        if (completed && placed is null && Options.FaustusSpeaks && FaustusLine is var (npc, line))
            await player.Send(InstanceNpcs.TextAudio(0, npc, line), "0x01c7 Faustus: an order is filled");
    }

    /// <summary>What he says of a filled order, from anywhere (S→C 0x1c7, object 0): the client picks among the row's group. Nothing in the client asks for it.</summary>
    static (ushort Npc, ushort Line)? FaustusLine = default!;

    static (ushort Npc, ushort Line)? LoadFaustusLine()
    {
        if (Npcs.Find("Metadata/NPC/League/Kalguur/VillageFaustusHideout") is not { } npc) return null;
        foreach (var line in ClientTables.Table("NPCTextAudio"))
            if (line.TextOrNull("Id") == "FaustusSettlersOrderFilled_Random") return ((ushort)npc.Row, (ushort)line.Index);
        return null;
    }

    /// <summary>The player's X on an order: what is left of it can be claimed. The gold stays paid, as the window warns.</summary>
    async Task Close(IPlayer player, uint id)
    {
        ExchangeOrder? closed = null;
        bool saved = Save(player, book =>
        {
            if (book.Orders.Find(o => o.Id == id) is not { } order) return;
            closed = order;
            if (order.State == Wire.OrderState.Listed)
            {
                order.ClaimHave = order.Remaining;
                order.Remaining = 0;
                order.State = Wire.OrderState.Cancelled;
            }
            Forget(book, order);
        });
        if (!saved || closed is null) return;
        await SendOrder(player, closed, "closed");
        if (BookOf(player).HasClaims) await Light(player);
    }

    /// <summary>An order with nothing left to claim leaves the book and the window.</summary>
    static void Forget(ExchangeBook book, ExchangeOrder order)
    {
        if (order.State == Wire.OrderState.Listed || order.ClaimWant + order.ClaimHave + order.Remaining > 0) return;
        order.State = Wire.OrderState.Removed;
        book.Orders.Remove(order);
    }

    async Task Claim(IPlayer player, Wire.Claim claim)
    {
        // As the window says, nothing is claimed until the order is completed or closed.
        bool bought = claim.Side == 1;
        var owner = PlayerOf(player);
        var inv = global::Game.ItemsOf(owner);

        // Resolve stack-limit subscribers once before either transaction (they run outside SaveDatabase._gate); the
        // order's item type is revalidated inside.
        var orderBefore = BookOf(player).Orders.Find(o => o.Id == claim.Order);
        if (orderBefore is null || orderBefore.State == Wire.OrderState.Listed) return;
        uint itemBefore = bought ? orderBefore.Want : orderBefore.Have;
        if (ItemsFor(owner).ByHash(itemBefore) is not { } catalogBefore) return;
        var prototypeBefore = ItemCatalog.Create(catalogBefore);
        var shapeBefore = global::Game.ShapeOf(prototypeBefore);
        (int Limit, int FullLimit) limitsBefore = shapeBefore is null
            ? (Math.Max(1, (int)catalogBefore.MaxStack), 0)
            : PlayerInventories.ResolveStackLimits(prototypeBefore, global::Game.ShapeOf);
        int maxStackBefore = limitsBefore.Limit;

        if (claim.ToCursor)
        {
            InventoryItem? removedCursor = null, addedCursor = null;
            ExchangeOrder? cursorOrder = null;
            bool committed = Saves.Atomically(() =>
            {
                if (BookOf(player).Orders.Find(o => o.Id == claim.Order) is not { } current
                    || current.State == Wire.OrderState.Listed) return false;
                uint item = bought ? current.Want : current.Have;
                uint available = bought ? current.ClaimWant : current.ClaimHave;
                if (item != itemBefore || available == 0 || ItemsFor(owner).ByHash(item) is not { } catalogType) return false;
                var prototype = ItemCatalog.Create(catalogType);
                var shape = global::Game.ShapeOf(prototype);
                int maxStack = maxStackBefore;
                var held = inv.Items(PlayerInventories.Cursor).FirstOrDefault();
                if (held is not null && (held.Item.TypeHash != item || held.Item.StackSize >= maxStack)) return false;
                int room = held is null ? maxStack : maxStack - held.Item.StackSize;
                if (room <= 0) return false;

                uint taken = 0;
                bool savedOk = WorldOf(player).AccountData.Change(SaveKey, json =>
                {
                    var book = ExchangeBook.Parse(json);
                    if (book.TryClaim(claim.Order, bought, (uint)room, out taken) is not { } updated) return null;
                    cursorOrder = updated;
                    return book.Serialize();
                });
                if (!savedOk || taken == 0 || cursorOrder is null) return false;

                if (held is null)
                {
                    var created = prototype with { StackSize = (ushort)taken };
                    if (shape is { } s) created = PlayerInventories.Completed(new InventoryItem(0, 0, 0, created), s).Item;
                    addedCursor = inv.Add(PlayerInventories.Cursor, 0, 0, created);
                }
                else
                {
                    removedCursor = held;
                    addedCursor = inv.Change(PlayerInventories.Cursor, held.Id, cur =>
                    {
                        var grown = cur with { StackSize = (ushort)(cur.StackSize + taken) };
                        return shape is { } s ? PlayerInventories.Completed(held with { Item = grown }, s).Item : grown;
                    });
                }
                if (addedCursor is null)
                    throw new InvalidOperationException("Currency Exchange cursor item update failed after debiting claim");
                return true;
            });
            if (!committed || addedCursor is null || cursorOrder is null) return;
            await SendOrder(player, cursorOrder, "claimed to cursor");
            await player.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
                inv.NextRevision(PlayerInventories.Cursor), removedCursor is null ? [] : [removedCursor.Id], [addedCursor]),
                $"0x00bf cursor: Currency Exchange claim x{addedCursor.Item.StackSize}");
            return;
        }

        // Ctrl+left-click (PressKind == 1) takes one stack to inventory; Ctrl+right-click (PressKind == 0) takes all stacks.
        ExchangeOrder? changed = null;
        ItemCatalog.BaseType? receivedType = null;
        uint wanted = 0;
        var (placed, stacks) = Saves.Atomically(() =>
        {
            if (BookOf(player).Orders.Find(o => o.Id == claim.Order) is not { } current
                || current.State == Wire.OrderState.Listed) return (0, (IReadOnlyList<PlayerInventories.Stacking>)[]);
            uint item = bought ? current.Want : current.Have;
            uint available = bought ? current.ClaimWant : current.ClaimHave;
            if (item != itemBefore || available == 0 || ItemsFor(owner).ByHash(item) is not { } catalogType)
                return (0, (IReadOnlyList<PlayerInventories.Stacking>)[]);
            receivedType = catalogType;
            var prototype = ItemCatalog.Create(catalogType);
            wanted = claim.PressKind == 0 ? available : Math.Min(available, (uint)maxStackBefore);
            return ItemMoves.ReceiveCurrency(inv, prototype, (int)wanted, global::Game.ShapeOf, into =>
                WorldOf(player).AccountData.Change(SaveKey, json =>
                {
                    var book = ExchangeBook.Parse(json);
                    if (book.TryClaim(claim.Order, bought, (uint)into, out uint debited) is not { } updated
                        || debited != (uint)into) return null;
                    changed = updated;
                    return book.Serialize();
                }), limitsBefore);
        });
        if (changed is not null) await SendOrder(player, changed, "claimed");
        foreach (var stack in stacks)
            await player.Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                inv.NextRevision(PlayerInventories.MainInventory), stack.RemovedIds, stack.AddedItems),
                $"Currency Exchange claim: {placed} {receivedType?.Name}");
        if (wanted > 0 && placed < wanted) await player.Tell("Currency Exchange: not enough room in the inventory.");
    }

    /// <summary>A listed order fills when the prices come to it, wherever the player is, and through the hours they were away.</summary>
    async Task Settle(IPlayer player)
    {
        if (!WorldOf(player).PlayerReady || MarketOf(player) is not { } market) return;
        if (!BookOf(player).SettleDue(market, Now)) return;
        var filled = new List<ExchangeOrder>();
        if (Save(player, saved => filled = saved.Settle(market, Now)))
            await SendFilled(player, filled);
    }
}
