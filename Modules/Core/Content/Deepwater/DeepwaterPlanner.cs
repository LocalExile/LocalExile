using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The Voyage planner's server side (ruleset 172 ops 4-7): the charted charts in inventory 104 moved, turned and
/// deleted, and the 3 × 3 board's 12 border modifiers with their rerolls. The board itself is the client's until a start
/// (op 0) names its charts. The border and the reroll count are saved per character (module data
/// <see cref="SaveKey"/>), so a relog does not reroll for free.</summary>
internal static class DeepwaterPlanner
{
    public const string SaveKey = "deepwater.plan";
    /// <summary>Mods domain 40, generation type 3: the 66 border modifiers. They carry no spawn weights.</summary>
    const int BorderDomain = 40, BorderGeneration = 3;
    const string HardModeOnly = "HardMode";
    // Border mods in Mods.dat whose rolled stat values have no matching rule in
    // Metadata/StatDescriptions/deepwater_implicit_stat_descriptions.txt (0x140419720), causing the client to render
    // the raw mod Id. DeepwaterBorderMagicMonsterMods2 rolls map_magic_monster_num_additional_modifiers = 2, while
    // deepwater_implicit_stat_descriptions.txt only defines a rule for value 1.
    static readonly HashSet<string> UndescribedBorderMods = new(StringComparer.Ordinal)
    {
        "DeepwaterBorderMagicMonsterMods2",
    };

    sealed record SavedMod(string Id, int[] Values);
    sealed record Saved(List<SavedMod> Border, int Rerolls);

    /// <summary>The plan as saved: the 12 border modifiers (none before the 3 × 3 board) and the rerolls made on them.</summary>
    public sealed record Plan(IReadOnlyList<ItemMod> Border, int Rerolls);

    public static Plan Load(Player player)
    {
        var mods = ItemsFor(player).Mods;
        try
        {
            if (CharacterSaves.ModuleData(CharacterName(player), SaveKey) is { } json && JsonSerializer.Deserialize<Saved>(json) is { } saved)
            {
                var border = saved.Border.Select(s => !UndescribedBorderMods.Contains(s.Id) && mods.ById(s.Id) is { } mod
                    ? new ItemMod(ModSection.Implicit, mod.Hash, s.Values) : null).ToList();
                if (border.All(b => b is not null)) return new([.. border!], saved.Rerolls);
            }
        }
        catch (JsonException) { }
        return new([], 0);
    }

    /// <summary>Saves a plan as it was (a Voyage whose entry failed gets its border back).</summary>
    public static void Put(Player player, Plan plan) => Save(player, plan);

    static void Save(Player player, Plan plan)
    {
        var mods = ItemsFor(player).Mods;
        var saved = new Saved([.. plan.Border.Select(m => new SavedMod(mods.ByHash(m.Hash)?.Id ?? "", [.. m.Values]))], plan.Rerolls);
        CharacterSaves.ChangeModuleData(CharacterName(player), SaveKey, _ => JsonSerializer.Serialize(saved));
    }

    /// <summary>The 3 × 3 board is open (league quest flag 1893 Deepwater3x3VoyagesEnabled; the window's side is 2 + the
    /// flag, H).</summary>
    public static bool Board3x3(Player player) =>
        player.Character.LeagueQuestFlags.Contains(DeepwaterConstants.VoyagesEnabledLeagueFlag);

    /// <summary>The cost of the next reroll after <paramref name="rerolls"/>: RerollBorderCostBase × (GrowthPercent / 100)^k
    /// (3000, 6000 … with the 3.29 values); <see cref="DeepwaterHubRuleset.NoReroll"/> once RerollBorderMax were made.</summary>
    public static uint Cost(int rerolls)
    {
        if (rerolls >= DeepwaterConstants.RerollBorderMax) return DeepwaterHubRuleset.NoReroll;
        double cost = DeepwaterConstants.RerollBorderCostBase * Math.Pow(DeepwaterConstants.RerollBorderCostGrowthPercent / 100.0, rerolls);
        return cost >= uint.MaxValue ? DeepwaterHubRuleset.NoReroll : (uint)cost;
    }

    /// <summary>The plan, with border modifiers rolled and saved when the 3 × 3 board is open and it has none.</summary>
    public static Plan Current(Player player)
    {
        var plan = Load(player);
        if (!Board3x3(player) || plan.Border.Count == 12) return plan;
        plan = new(Roll(player, AreaRng(player)), 0);
        Save(player, plan);
        return plan;
    }

    /// <summary>New border modifiers and no rerolls (after a started Voyage).</summary>
    public static Plan Renew(Player player)
    {
        var plan = new Plan(Board3x3(player) ? Roll(player, AreaRng(player)) : [], 0);
        Save(player, plan);
        return plan;
    }

    /// <summary>Mode 1 for this player: the border and the next reroll's cost, or no mods and no reroll before the 3 × 3
    /// board (the first Voyage has none, the wiki).</summary>
    public static byte[]? Message(Player player, Plan plan) => Board3x3(player)
        ? DeepwaterHubRuleset.Border(Cost(plan.Rerolls), plan.Border)
        : DeepwaterHubRuleset.Border(DeepwaterHubRuleset.NoReroll, []);

    public static async Task Send(Player player, Plan plan)
    {
        if (Message(player, plan) is not { } message) return;
        await PlayerOf(player).Send(message, $"0x02c9 DeepwaterHubRules mode 1: {plan.Border.Count} border mods, reroll cost {(Board3x3(player) ? Cost(plan.Rerolls) : DeepwaterHubRuleset.NoReroll)}");
    }

    static string BorderFamily(string id)
    {
        if (id.EndsWith(HardModeOnly, StringComparison.Ordinal))
            id = id[..^HardModeOnly.Length];
        return id.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
    }

    /// <summary>12 border modifiers: uniform over the pool, no family (the Id without its HardMode suffix or tier digit)
    /// twice on the board; in Ruthless any family with a HardMode variant uses only that variant (all G: the client data
    /// has no weights).</summary>
    static List<ItemMod> Roll(Player player, Random random)
    {
        bool hard = LeagueFor(player).HardMode;
        var allBorder = ItemsFor(player).Mods.All
            .Where(m => m.Domain == BorderDomain && m.GenerationType == BorderGeneration && !UndescribedBorderMods.Contains(m.Id))
            .ToList();
        HashSet<string>? hardModeFamilies = hard
            ? allBorder.Where(m => m.Id.EndsWith(HardModeOnly, StringComparison.Ordinal)).Select(m => BorderFamily(m.Id)).ToHashSet(StringComparer.Ordinal)
            : null;
        var pool = allBorder.Where(m => hard
            ? m.Id.EndsWith(HardModeOnly, StringComparison.Ordinal) || !hardModeFamilies!.Contains(BorderFamily(m.Id))
            : !m.Id.EndsWith(HardModeOnly, StringComparison.Ordinal)).ToList();
        var chosen = new List<ItemMod>();
        var families = new HashSet<string>(StringComparer.Ordinal);
        while (chosen.Count < 12 && pool.Count > 0)
        {
            var mod = pool[random.Next(pool.Count)];
            pool.Remove(mod);
            if (!families.Add(BorderFamily(mod.Id))) continue;
            chosen.Add(mod.Roll(ModSection.Implicit, random));
        }
        return chosen;
    }

    // ---- the ops ----

    static InventoryItem? At(Player player, int x) => ItemsOf(player).Items(DeepwaterLocker.ChartedRow).FirstOrDefault(i => i.X == x);

    /// <summary>Op 4: the chart at <paramref name="from"/> in 104 goes to <paramref name="to"/>, swapping with a chart
    /// there; one 0xbf with both.</summary>
    public static async Task Move(IModuleContext module, Player player, int from, int to)
    {
        var items = ItemsOf(player);
        string what = $"{CharacterName(player)} <= 0x02ca DeepwaterHubRules MoveStoredChart {from} → {to}";
        int width = InstanceInventories.PlayerDefaults[DeepwaterLocker.ChartedRow].Width;
        if (At(player, from) is not { } moving || to < 0 || to >= width || from == to)
        {
            module.Log($"{what}: refused (no chart there, or no such cell)");
            return;
        }
        var other = At(player, to);
        var added = new List<InventoryItem>();
        Saves.Atomically(() =>
        {
            if (items.Remove(DeepwaterLocker.ChartedRow, moving.Id) is not { } a) return;
            var b = other is null ? null : items.Remove(DeepwaterLocker.ChartedRow, other.Id);
            added.Add(items.Put(DeepwaterLocker.ChartedRow, a with { X = (byte)to }));
            if (b is not null) added.Add(items.Put(DeepwaterLocker.ChartedRow, b with { X = (byte)from }));
        });
        if (added.Count == 0) return;
        module.Log($"{what}{(other is null ? "" : $", swapped with item {other.Id}")}");
        await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(DeepwaterLocker.ChartedRow), items.NextRevision(DeepwaterLocker.ChartedRow),
            [.. added.Select(a => a.Id)], added), $"0x00bf inventory {PlayerInventories.InventoryId(DeepwaterLocker.ChartedRow)}: charts moved");
    }

    /// <summary>Op 5: the chart at <paramref name="x"/> in 104 turns one quarter (rotation + 1 mod 4, G: the direction) and
    /// is sent again (remove and add of the same id), as the client changes nothing itself.</summary>
    public static async Task Rotate(IModuleContext module, Player player, int x)
    {
        var items = ItemsOf(player);
        string what = $"{CharacterName(player)} <= 0x02ca DeepwaterHubRules RotateStoredChart {x}";
        if (At(player, x) is not { Item.Chart: { } chart } it
            || items.Change(DeepwaterLocker.ChartedRow, it.Id, i => i with { Chart = chart with { Rotation = (byte)((chart.Rotation + 1) & 3) } }) is not { } turned)
        {
            module.Log($"{what}: refused (no chart there)");
            return;
        }
        module.Log($"{what}: item {it.Id} rotation {chart.Rotation} → {turned.Item.Chart!.Value.Rotation}");
        await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(DeepwaterLocker.ChartedRow), items.NextRevision(DeepwaterLocker.ChartedRow),
            [turned.Id], [turned]), $"0x00bf inventory {PlayerInventories.InventoryId(DeepwaterLocker.ChartedRow)}: item {turned.Id} turned");
    }

    /// <summary>Op 6: the chart at <paramref name="x"/> in 104 is destroyed (G: the client asks first).</summary>
    public static async Task Delete(IModuleContext module, Player player, int x)
    {
        var items = ItemsOf(player);
        string what = $"{CharacterName(player)} <= 0x02ca DeepwaterHubRules DeleteStoredChart {x}";
        if (At(player, x) is not { } it || items.Remove(DeepwaterLocker.ChartedRow, it.Id) is null)
        {
            module.Log($"{what}: refused (no chart there)");
            return;
        }
        module.Log($"{what}: item {it.Id} destroyed");
        await PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(DeepwaterLocker.ChartedRow), items.NextRevision(DeepwaterLocker.ChartedRow),
            [it.Id], []), $"0x00bf inventory {PlayerInventories.InventoryId(DeepwaterLocker.ChartedRow)}: remove item {it.Id}");
    }

    /// <summary>Op 7: new border modifiers for <see cref="Cost"/> Sulphur (locker first, then the main inventory, G); none
    /// before the 3 × 3 board or after RerollBorderMax. Mode 1 is sent again either way.</summary>
    public static async Task Reroll(IModuleContext module, Player player)
    {
        var plan = Current(player);
        string what = $"{CharacterName(player)} <= 0x02ca DeepwaterHubRules RerollBorderModifiers";
        uint cost = Cost(plan.Rerolls);
        string? why = !Board3x3(player) ? "no border modifiers before the 3 × 3 board"
            : cost == DeepwaterHubRuleset.NoReroll ? $"{plan.Rerolls} rerolls made already"
            : DeepwaterLocker.SulphurHeld(player) < cost ? $"{cost} Sulphur needed, {DeepwaterLocker.SulphurHeld(player)} held"
            : !await DeepwaterLocker.PaySulphur(player, (int)cost) ? "the Sulphur could not be taken" : null;
        if (why is null)
        {
            plan = new(Roll(player, AreaRng(player)), plan.Rerolls + 1);
            Save(player, plan);
            module.Log($"{what}: paid {cost} Sulphur, reroll {plan.Rerolls}: {string.Join(", ", plan.Border.Select(m => ItemsFor(player).Mods.ByHash(m.Hash)?.Id))}");
        }
        else module.Log($"{what}: refused ({why})");
        await Send(player, plan);
    }
}
