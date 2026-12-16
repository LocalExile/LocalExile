using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

static partial class QuestobjectsRules
{
    sealed record DivineFontOption(ushort Hash16, string Id, string Script, string Argument, int Tier, int MinDifficulty, bool HardMode);

    sealed class DivineFontSession
    {
        public readonly Lock Gate = new();
        public required int Tier;
        public byte RemainingUses;
        public List<DivineFontOption> Options = [];
        public List<Item> PendingResults = [];
        public uint PendingSourceItemId;
        public Item? PendingSourceItem;

        public bool HasPendingFor(InventoryItem? item) =>
            item is not null && PendingResults.Count > 0 && item.Id == PendingSourceItemId && item.Item == PendingSourceItem;

        public void ConsumeUse(Player player)
        {
            RemainingUses--;
            PendingResults = [];
            PendingSourceItemId = 0;
            PendingSourceItem = null;
            if (RemainingUses > 0) Options = RollDivineFontOptions(player, Tier);
        }
    }

    static readonly ConditionalWeakTable<InstanceState, Dictionary<string, DivineFontSession>> DivineFontSessions = new();
    static readonly Lock DivineFontCatalogGate = new();
    static object? DivineFontCatalogRevision;
    static IReadOnlyList<DivineFontOption> DivineFontCatalog = [];

    internal static void LoadDivineFontData() => _ = LoadDivineFontCatalog();

    static IReadOnlyList<DivineFontOption> LoadDivineFontCatalog()
    {
        var current = ClientTables.CacheKey;
        if (ReferenceEquals(DivineFontCatalogRevision, current)) return DivineFontCatalog;
        lock (DivineFontCatalogGate)
        {
            if (ReferenceEquals(DivineFontCatalogRevision, current)) return DivineFontCatalog;
            var list = new List<DivineFontOption>();
            if (ClientTables.Has("LabyrinthCraftOptions"))
            {
                foreach (var row in ClientTables.Table("LabyrinthCraftOptions"))
                {
                    string id = row.Text("Id") ?? "";
                    string script = row.Text("Script") ?? "";
                    string arg = (row.Text("ScriptArgument") ?? "").Trim().Trim('\'');
                    int tier = row.IntOrNull("Tier") ?? 0;
                    ushort hash16 = (ushort)(row.IntOrNull("HASH16") ?? 0);
                    if (hash16 == 0 || script.Length == 0) continue;
                    bool hardMode = id.StartsWith("HardMode", StringComparison.OrdinalIgnoreCase);
                    int minDiff = id.Contains("Uber", StringComparison.OrdinalIgnoreCase) ? 4
                        : id.Contains("Merciless", StringComparison.OrdinalIgnoreCase) ? 3
                        : id.Contains("Cruel", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
                    list.Add(new(hash16, id, script, arg, tier, minDiff, hardMode));
                }
            }
            DivineFontCatalog = list;
            DivineFontCatalogRevision = current;
            return list;
        }
    }

    static DivineFontSession GetOrCreateDivineFontSession(Player player, int tier)
    {
        var byChar = DivineFontSessions.GetOrCreateValue(player.Instance);
        string character = CharacterName(player);
        lock (byChar)
        {
            if (byChar.TryGetValue(character, out var existing)) return existing;
            var session = new DivineFontSession
            {
                // The Labyrinth of Opportunity (Gift to the Goddess) adds uses.
                RemainingUses = (byte)Math.Clamp((tier >= 4 ? 2 : 1) + DivineFontExtraUses(player)
                    + (DarkshrineActive(player, Stat.LabyrinthDarkshrineDivineFontGrantsOneAdditionalEnchantmentUseToPlayerX) ? 1 : 0), 1, byte.MaxValue),
                Tier = tier,
                Options = RollDivineFontOptions(player, tier),
            };
            byChar[character] = session;
            return session;
        }
    }

    static List<DivineFontOption> RollDivineFontOptions(Player player, int tier)
    {
        bool hardMode = LeagueFor(player).HardMode;
        var all = LoadDivineFontCatalog().Where(o => o.HardMode == hardMode && o.MinDifficulty <= tier).ToList();
        if (all.Count == 0) all = [.. LoadDivineFontCatalog()];
        var rng = AreaRng(player);
        var picked = new List<DivineFontOption>();
        // Always offer the signature transfigure-gem craft first when available, then tier-appropriate quality/XP crafts.
        if (all.FirstOrDefault(o => o.Script == "change_gem_to_random_alternate_gem_of_same_colour" && o.Argument.Length == 0) is { } transSame)
            picked.Add(transSame);
        if (tier >= 3 && all.FirstOrDefault(o => o.Script == "change_gem_to_alternate_gem") is { } transDirect)
            picked.Add(transDirect);
        var qualityPool = all.Where(o => o.Script == "use_x_gemcutter" && o.MinDifficulty == tier).ToList();
        if (qualityPool.Count == 0) qualityPool = all.Where(o => o.Script == "use_x_gemcutter").ToList();
        if (qualityPool.Count > 0) picked.Add(qualityPool[rng.Next(qualityPool.Count)]);
        var xpPool = all.Where(o => o.Script == "add_experience_to_gem" && o.MinDifficulty == tier).ToList();
        if (xpPool.Count == 0) xpPool = all.Where(o => o.Script == "add_experience_to_gem").ToList();
        if (xpPool.Count > 0) picked.Add(xpPool[rng.Next(xpPool.Count)]);
        var sacrificePool = all.Where(o => o.Script is ("sacrifice_gem_for_experience" or "sacrifice_gem_for_currency")
            && o.MinDifficulty == tier).ToList();
        if (sacrificePool.Count > 0) picked.Add(sacrificePool[rng.Next(sacrificePool.Count)]);
        // The Labyrinth of Potential (Dedication to the Goddess): the corrupted gem crafts too.
        if (DivineFontOffersCorrupted(player))
            picked.AddRange(all.Where(o => IsCorruptedGemCraft(o) && !picked.Contains(o)));
        if (tier >= 4)
        {
            var exchanges = all.Where(o => o.Script is ("exchange_gem_for_exceptional_gem"
                or "sacrifice_gem_for_treasure_keys" or "sacrifice_gem_for_random_currency")).ToArray();
            if (exchanges.Length > 0) picked.Add(exchanges[rng.Next(exchanges.Length)]);
        }
        return picked;
    }

    // LabyrinthCraftOptions' corrupted gem crafts (ScriptArgument input_is_corrupted): they take a corrupted gem, which
    // every other craft refuses.
    static bool IsCorruptedGemCraft(DivineFontOption option) => HasCraftFlag(option, "input_is_corrupted");

    static bool HasCraftFlag(DivineFontOption option, string flag) =>
        option.Argument.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(flag);

    const string FontWindow = "divine-font";

    /// <summary>The session survives closing the panel. Only an active Font owns the index packet shared with Unveiling (C→S 0x0245).</summary>
    internal static bool HasDivineFontSession(Player player) => player.ModuleWindow == FontWindow && TryGetDivineFontSession(player) is not null;

    static DivineFontSession? TryGetDivineFontSession(Player player)
    {
        if (!DivineFontSessions.TryGetValue(player.Instance, out var byChar)) return null;
        lock (byChar) return byChar.GetValueOrDefault(CharacterName(player));
    }

    static Task SendFont(Player player, byte[] bytes, string log) =>
        player.Connection.Outbox is { } outbox ? outbox(bytes, log) : Send(player, bytes, log);

    static Task SendDivineFontOptions(Player player, DivineFontSession session)
    {
        byte remaining;
        ushort[] hashes;
        lock (session.Gate)
        {
            remaining = session.RemainingUses;
            hashes = remaining > 0 ? [.. session.Options.Select(o => o.Hash16)] : [];
        }
        return SendFont(player, InstanceLabyrinth.CraftOptions(hashes, remaining),
            $"0x0246 Divine Font: {hashes.Length} option(s), {remaining} use(s) left");
    }

    // The Ascendancy Chamber's Divine Font (Metadata/Terrain/Labyrinth/Objects/LabyrinthBlessingBench):
    // once Izaro is defeated in this instance, send S→C 0x0246 (LabyrinthCraftOptions) to populate
    // LabyrinthCraftingWindow (0x140bc9a23, bound to PlayerInventories.CraftingBench row 16), then 0x007b kind 7 to open it.
    internal static async Task UseDivineFont(Player player)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (LabyrinthDay.DifficultyOf(player.Layout.Id) is not int tier) return;
        if (!player.Instance.HasState(IzaroFights.Beaten))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Divine Font: Izaro is not beaten in this instance");
            return;
        }
        var session = GetOrCreateDivineFontSession(player, tier);
        player.ModuleWindow = FontWindow;
        var here = player.Walk.Position(AreaTime(player));
        player.ModuleWindowAnchor = (FontWindow, here.X, here.Y);
        await SendDivineFontOptions(player, session);
        await SendFont(player, InstanceWaypoints.OpenUi(InstanceWaypoints.LabyrinthCraftingUi), "0x007b open the Divine Font");
        List<Item> pending;
        lock (session.Gate)
        {
            var slotItem = ItemsOf(player).Items(PlayerInventories.CraftingBench).FirstOrDefault();
            pending = session.HasPendingFor(slotItem) ? [.. session.PendingResults] : [];
        }
        if (pending.Count > 0)
            await SendFont(player, InstanceLabyrinth.CraftResultOptionsList(pending),
                $"0x02a2 Divine Font pending results ({pending.Count})");
    }

    internal static Task UseDivineFontOption(Player player, ushort optionHash16)
    {
        if (TryGetDivineFontSession(player) is not { } session) return Task.CompletedTask;
        DivineFontOption? option;
        lock (session.Gate) option = session.Options.Find(o => o.Hash16 == optionHash16);
        return option is not null ? ApplyDivineFontCraft(player, session, option) : Task.CompletedTask;
    }

    internal static Task UseDivineFontIndex(Player player, byte index)
    {
        if (TryGetDivineFontSession(player) is not { } session) return Task.CompletedTask;
        DivineFontOption? option;
        lock (session.Gate) option = index < session.Options.Count ? session.Options[index] : null;
        return option is not null ? ApplyDivineFontCraft(player, session, option) : Task.CompletedTask;
    }

    static async Task ApplyDivineFontCraft(Player player, DivineFontSession session, DivineFontOption option)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var items = ItemsOf(player);
        var slotItem = items.Items(PlayerInventories.CraftingBench).FirstOrDefault();
        byte usesLeft;
        bool hasPending = false;
        List<Item>? existingPending = null;
        lock (session.Gate)
        {
            usesLeft = session.RemainingUses;
            hasPending = session.PendingResults.Count > 0;
            if (session.HasPendingFor(slotItem)) existingPending = [.. session.PendingResults];
        }
        if (usesLeft == 0)
        {
            await SendDivineFontOptions(player, session);
            return;
        }
        // Prevent infinite rerolling and recipe switching while a rolled 0x02a2 choice is unresolved.
        if (hasPending)
        {
            await SendFont(player, InstanceLabyrinth.CraftResultOptionsList(existingPending ?? []),
                existingPending is not null
                    ? $"0x02a2 Divine Font pending results ({existingPending.Count} gem(s))"
                    : "0x02a2 Divine Font clear results (restore pending source gem to complete craft)");
            return;
        }
        var catalog = ItemsFor(player);
        if (slotItem is null || slotItem.Item.Corrupted != IsCorruptedGemCraft(option) || slotItem.Item.Mirrored || slotItem.Item.Vestigial
            || catalog.ByHash(slotItem.Item.TypeHash) is not { } baseType || catalog.Gem(baseType) is not { } gemType)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= Divine Font {option.Id}: no eligible skill gem in CraftingBench (row 16)");
            return;
        }

        if (option.Script == "use_x_gemcutter")
        {
            int addQuality = int.TryParse(option.Argument.Trim().Trim('\''), out int q) ? q : 2;
            byte nextQuality = (byte)Math.Min(20, slotItem.Item.Quality + addQuality);
            if (nextQuality == slotItem.Item.Quality) return;
            var updated = slotItem.Item with { Quality = nextQuality };
            await CommitDivineFontGem(player, session, slotItem, updated, $"Divine Font +{addQuality}% quality", option: option);
            return;
        }

        if (option.Script == "sacrifice_gem_for_experience")
        {
            if (!int.TryParse(option.Argument, out int percent) || percent is < 1 or > 100 || slotItem.Item.GemExperience <= 0) return;
            uint gain = (uint)((long)slotItem.Item.GemExperience * percent / 100);
            if (gain > 0) await SacrificeDivineFontGem(player, session, slotItem, gain, option);
            return;
        }

        if (option.Script == "sacrifice_gem_for_currency")
        {
            const string experience = "experience ";
            if (!option.Argument.StartsWith(experience, StringComparison.Ordinal)
                || !int.TryParse(option.Argument.AsSpan(experience.Length), out int percent) || percent is < 1 or > 100
                || catalog.Find(CurrencyEffects.FacetorsLens) is not { Supported: true } lens) return;
            long total = slotItem.Item.GemExperience == -1 && gemType.Thresholds.Count > 0
                ? gemType.Thresholds[^1] : slotItem.Item.GemExperience;
            long scaled = total > 0 ? total * percent / 100 : 0;
            int stored = (int)Math.Min(scaled, int.MaxValue);
            if (stored > 0)
                await CommitDivineFontGem(player, session, slotItem,
                    ItemCatalog.Create(lens) with { StackSize = 1, GemExperience = stored }, $"Divine Font Lens ({stored} XP)", option: option);
            return;
        }

        if (option.Script == "sacrifice_gem_for_treasure_keys")
        {
            if (catalog.Find(TreasureKeyType) is { Supported: true } key)
                await CommitDivineFontGem(player, session, slotItem, ItemCatalog.Create(key), "Divine Font Treasure Key", option: option);
            return;
        }

        if (option.Script == "sacrifice_gem_for_random_currency")
        {
            var league = LeagueFor(player);
            var context = DropContext.Container(areaId: player.Layout.Id, leagueId: league.Id, hardMode: league.HardMode);
            int level = Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
            if (Game.RollWeightedCurrency(catalog, level, AreaRng(player), context) is { } reward)
                await CommitDivineFontGem(player, session, slotItem, reward.Item, $"Divine Font currency ({reward.Type.Name})", option: option);
            return;
        }

        if (option.Script == "add_experience_to_gem")
        {
            int addXp = int.TryParse(option.Argument.Trim().Trim('\''), out int xp) ? xp : 3_000_000;
            if (CurrencyEffects.ApplyFacetorsLens(slotItem.Item, gemType, addXp) is not { } updated) return;
            await CommitDivineFontGem(player, session, slotItem, updated, $"Divine Font +{addXp} gem XP", option: option);
            return;
        }

        if (option.Script is "change_gem_to_alternate_gem" or "change_gem_to_random_alternate_gem_of_same_colour")
        {
            List<Item>? toSend = null;
            bool blockedByOtherPending = false;
            lock (session.Gate)
            {
                if (session.RemainingUses == 0 || !session.Options.Contains(option)) return;
                if (session.PendingResults.Count > 0)
                {
                    if (session.HasPendingFor(slotItem)) toSend = [.. session.PendingResults];
                    else blockedByOtherPending = true;
                }
                else
                {
                    int maxResults = HasCraftFlag(option, "present_up_to_3") ? 3 : 1;
                    var candidates = IsCorruptedGemCraft(option)
                        ? BuildCorruptedGemCandidates(catalog, slotItem.Item, gemType, HasCraftFlag(option, "input_is_alternate_gem"),
                            HasCraftFlag(option, "output_is_normal_gem"), HasCraftFlag(option, "retain_exp"), AreaRng(player))
                        : BuildTransfiguredCandidates(catalog, slotItem.Item, baseType, gemType,
                            sameGemOnly: option.Script == "change_gem_to_alternate_gem", maxResults, AreaRng(player));
                    if (candidates.Count == 0) return;
                    session.PendingResults = candidates;
                    session.PendingSourceItemId = slotItem.Id;
                    session.PendingSourceItem = slotItem.Item;
                    toSend = [.. candidates];
                }
            }
            if (blockedByOtherPending)
            {
                await SendFont(player, InstanceLabyrinth.CraftResultOptionsList([]),
                    "0x02a2 Divine Font clear results (restore pending source gem to complete craft)");
                return;
            }
            await SendFont(player, InstanceLabyrinth.CraftResultOptionsList(toSend!),
                $"0x02a2 Divine Font craft results ({toSend!.Count} gem(s) for {option.Id})");
            return;
        }

        if (option.Script == "exchange_gem_for_exceptional_gem")
        {
            if (!gemType.IsSupport) return;
            var pool = catalog.All.Where(t => t.Supported && t.Name is ("Empower Support" or "Enlighten Support" or "Enhance Support")
                && catalog.Gem(t) is { IsSupport: true, IsAwakened: false }).ToArray();
            if (pool.Length == 0) return;
            var chosen = pool[AreaRng(player).Next(pool.Length)];
            var created = ItemCatalog.Create(chosen) with { Quality = slotItem.Item.Quality };
            await CommitDivineFontGem(player, session, slotItem, created, $"Divine Font exceptional gem ({chosen.Name})", option: option);
            return;
        }

        if (option.Script == "exchange_gem_for_awakened_gem")
        {
            var pool = catalog.AwakenedShopGems();
            if (!gemType.IsSupport || pool.Count == 0) return;
            var chosen = pool[AreaRng(player).Next(pool.Count)];
            var created = ItemCatalog.Create(chosen.Type) with { GemVariant = chosen.Variant.Index, Quality = slotItem.Item.Quality };
            await CommitDivineFontGem(player, session, slotItem, created, $"Divine Font awakened gem ({chosen.Variant.Name})", option: option);
        }
    }

    // A corrupted gem craft (the Labyrinth of Potential): a corrupted skill gem (a transfigured one with
    // input_is_alternate_gem, else a normal one) becomes one random corrupted skill gem of the same colour, normal with
    // output_is_normal_gem, else transfigured; quality stays, and experience with retain_exp.
    static List<Item> BuildCorruptedGemCandidates(ItemCatalog catalog, Item source, ItemCatalog.GemType gemType,
        bool alternateInput, bool normalOutput, bool retainExperience, Random rng)
    {
        if (gemType.IsSupport || gemType.IsVaal || gemType.IsExceptional || gemType.IsAwakened
            || gemType.Colour is < 1 or > 3 || (source.GemVariant > 0) != alternateInput) return [];
        List<(ItemCatalog.BaseType Type, ItemCatalog.GemVariant Variant)> pool = normalOutput
            ? CurrencyEffects.GemcuttersLensPool(catalog, support: false)
                .Where(t => catalog.Gem(t) is { } g && g.Colour == gemType.Colour
                    && (t.Hash != source.TypeHash || source.GemVariant != 0))
                .Select(t => (Type: t, Variant: catalog.Gem(t)!.Variants[0]))
                .ToList()
            : catalog.FullShopGems(gemType.Colour, support: false, ordinaryOnly: true)
                .Where(g => g.Variant.Index > 0 && !g.Variant.IsTrarthan
                    && !g.Type.Id.Contains("Royale", StringComparison.Ordinal)
                    && !ItemCatalog.IsLegacyGemTwin(g.Type.Id)
                    && catalog.Gem(g.Type) is { IsVaal: false, IsAwakened: false, IsExceptional: false }
                    && !g.Variant.Name.StartsWith("Vaal ", StringComparison.Ordinal)
                    && (g.Type.Hash != source.TypeHash || g.Variant.Index != source.GemVariant))
                .ToList();
        if (pool.Count == 0) return [];
        var (type, variant) = pool[rng.Next(pool.Count)];
        int experience = retainExperience && catalog.Gem(type) is { } targetGem
            ? PreserveCorruptedGemExperience(gemType, targetGem, source.GemExperience)
            : 0;
        return [ItemCatalog.Create(type) with
        {
            GemVariant = variant.Index,
            Quality = source.Quality,
            GemExperience = experience,
            Corrupted = true,
        }];
    }

    static int PreserveCorruptedGemExperience(ItemCatalog.GemType source, ItemCatalog.GemType target, int experience)
    {
        if (target.Thresholds.Count == 0) return 0;
        int sourceLevel = source.Level(experience);
        if (experience == -1 && sourceLevel > target.MaxLevel) return -1;
        int level = Math.Clamp(sourceLevel, 1, target.MaxLevel);
        int floor = target.ExperienceFor(level);
        if (experience < 0) return floor;
        int cap = level >= target.MaxLevel ? target.Thresholds[^1]
            : Math.Max(floor, target.ExperienceFor(level + 1) - 1);
        return Math.Clamp(experience, floor, cap);
    }

    static List<Item> BuildTransfiguredCandidates(ItemCatalog catalog, Item source, ItemCatalog.BaseType baseType,
        ItemCatalog.GemType gemType, bool sameGemOnly, int maxResults, Random rng)
    {
        var pool = new List<(ItemCatalog.BaseType Type, ItemCatalog.GemVariant Variant)>();
        if (sameGemOnly)
        {
            if (gemType.IsSupport || gemType.IsVaal || source.GemVariant != 0) return [];
            foreach (var v in gemType.Variants)
                if (v.Creatable && v.Index > 0 && v.Index != source.GemVariant && !v.IsTrarthan && !v.Name.StartsWith("Vaal ", StringComparison.Ordinal))
                    pool.Add((baseType, v));
        }
        else if (gemType.Colour is >= 1 and <= 3)
        {
            foreach (var (t, v) in catalog.FullShopGems(gemType.Colour, gemType.IsSupport, ordinaryOnly: false))
                if (v.Index > 0 && !v.IsTrarthan && !v.Name.StartsWith("Vaal ", StringComparison.Ordinal)
                    && (t.Hash != source.TypeHash || v.Index != source.GemVariant))
                    pool.Add((t, v));
        }
        int take = Math.Min(maxResults, pool.Count);
        var results = new List<Item>(take);
        for (int i = 0; i < take; i++)
        {
            int pick = rng.Next(pool.Count);
            var (t, v) = pool[pick];
            pool.RemoveAt(pick);
            var created = ItemCatalog.Create(t) with
            {
                GemVariant = v.Index,
                Quality = source.Quality,
                GemExperience = source.GemExperience,
            };
            results.Add(created);
        }
        return results;
    }

    // C→S 0x02a3: player picked one of the gems offered via S→C 0x02a2.
    internal static async Task PickDivineFontResult(Player player, byte choiceIndex)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        if (TryGetDivineFontSession(player) is not { } session) return;
        // The client numbers the offered gems from 1 and sends 0 when the player declines them ("Are you sure you don't
        // want to transform this gem?"), which still spends the use: read as 0-based, Confirm (1) was ignored and the
        // decline (0) transformed the gem (live 2026-12-02).
        if (choiceIndex == 0)
        {
            bool declined;
            lock (session.Gate)
            {
                declined = session.RemainingUses > 0 && session.PendingResults.Count > 0;
                if (declined) session.ConsumeUse(player);
            }
            if (!declined) return;
            await SendDivineFontOptions(player, session);
            await SendFont(player, InstanceLabyrinth.CraftResultOptionsList([]), "0x02a2 Divine Font clear results (declined)");
            return;
        }
        choiceIndex--;
        Item chosen;
        uint expectedItemId;
        Item? expectedItem;
        lock (session.Gate)
        {
            if (session.RemainingUses == 0 || choiceIndex >= session.PendingResults.Count) return;
            chosen = session.PendingResults[choiceIndex];
            expectedItemId = session.PendingSourceItemId;
            expectedItem = session.PendingSourceItem;
        }
        var items = ItemsOf(player);
        var slotItem = items.Items(PlayerInventories.CraftingBench).FirstOrDefault();
        if (slotItem is null || slotItem.Id != expectedItemId || slotItem.Item != expectedItem
            // A corrupted source only for a corrupted gem craft, whose results are corrupted too.
            || (slotItem.Item.Corrupted && !chosen.Corrupted) || slotItem.Item.Mirrored || slotItem.Item.Vestigial)
        {
            await SendFont(player, InstanceLabyrinth.CraftResultOptionsList([]), "0x02a2 Divine Font clear results (source gem changed or removed)");
            return;
        }
        bool committed = await CommitDivineFontGem(player, session, slotItem, chosen, $"Divine Font result choice #{choiceIndex}", pendingChoice: true);
        if (committed)
            await SendFont(player, InstanceLabyrinth.CraftResultOptionsList([]), "0x02a2 Divine Font clear results");
    }

    static async Task SacrificeDivineFontGem(Player player, DivineFontSession session, InventoryItem gem, uint experience, DivineFontOption option)
    {
        const byte row = PlayerInventories.CraftingBench;
        var items = ItemsOf(player);
        ExperienceChange? change;
        lock (session.Gate)
        {
            if (session.RemainingUses == 0 || session.PendingResults.Count > 0 || !session.Options.Contains(option)) return;
            var current = items.Items(row).FirstOrDefault(item => item.Id == gem.Id);
            if (current is null || current.Item != gem.Item) return;
            var exchange = ExchangeForExperience(player, experience, () => items.Remove(row, gem.Id) is not null);
            if (!exchange.Spent) return;
            change = exchange.Change;
            session.ConsumeUse(player);
        }
        await SendFont(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [gem.Id], []),
            "0x00bf CraftingBench: Divine Font sacrificed gem");
        if (change is not null) await CompleteExperienceGain(player, change, "Divine Font gem sacrifice");
        await SendDivineFontOptions(player, session);
    }

    static async Task<bool> CommitDivineFontGem(Player player, DivineFontSession session, InventoryItem before, Item after, string label, bool pendingChoice = false, DivineFontOption? option = null)
    {
        var items = ItemsOf(player);
        var shape = ShapeOf(after);
        InventoryItem? replaced = null;
        lock (session.Gate)
        {
            if (session.RemainingUses == 0) return false;
            if (option is not null && !session.Options.Contains(option)) return false;
            if (pendingChoice ? !session.HasPendingFor(before) || !session.PendingResults.Contains(after) : session.PendingResults.Count > 0)
                return false;
            replaced = Saves.Atomically(() =>
            {
                var current = items.Items(PlayerInventories.CraftingBench).FirstOrDefault(i => i.Id == before.Id);
                if (current is null || current.Item != before.Item) return null;
                var next = shape is { } s ? PlayerInventories.Completed(before with { Item = after }, s).Item : after;
                return items.Change(PlayerInventories.CraftingBench, before.Id, _ => next);
            });
            if (replaced is null) return false;
            session.ConsumeUse(player);
        }
        await SendFont(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.CraftingBench),
            items.NextRevision(PlayerInventories.CraftingBench), [before.Id], [replaced]),
            $"0x00bf CraftingBench: {label}");
        await SendDivineFontOptions(player, session);
        return true;
    }
}
