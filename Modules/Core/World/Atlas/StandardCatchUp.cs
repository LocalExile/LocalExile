using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Atlas catch-up on the permanent leagues (poewiki, Atlas of Worlds 3.28.0): once the account has acquired any
/// Voidstone, completing a node completes every node of the same tier and lower. A run that meets its bonus objective
/// also completes their bonus objectives (Version 3.9.3 rule; retail 3.30 capture 204225 grants one point per node).
/// </summary>
public static class StandardCatchUp
{
    public const string AcquiredKey = global::Game.VoidstoneAcquiredKey;

    /// <summary>One node the catch-up changed: newly completed, or newly bonus-completed (<see cref="Bonus"/>).</summary>
    public readonly record struct CaughtUp(AtlasProgress.Node Node, bool Bonus);

    /// <summary>A permanent league is one on the Standard base: Standard, Hardcore, SSF and Ruthless. A temporary league
    /// has a base of its own (Allflame).</summary>
    public static bool IsPermanent(string? league) =>
        LeagueCatalog.Startup.FindLoaded(league ?? LeagueCatalog.Standard)
            is { } found && found.Base.Equals(LeagueCatalog.Standard, StringComparison.OrdinalIgnoreCase);

    public static void Latch(Player player) => global::Game.RecordVoidstoneAcquired(player);

    public static bool VoidstoneAcquired(Player player)
    {
        if (global::Game.VoidstoneAccount(player).ModuleData(AcquiredKey) is not null) return true;
        // Migrate characters who picked up their first stone before pickups recorded the account flag.
        var catalog = ItemsFor(player);
        bool Carried(byte row) => ItemsOf(player).Items(row).Any(i =>
            catalog.ByHash(i.Item.TypeHash) is { } type && MapBossFights.Current?.StoneByItem(type.Id) is not null);
        if (MapBossFights.CachedVoidstoneMask(PersonalStashOf(player), catalog) == 0
            && !Carried(PlayerInventories.MainInventory) && !Carried(PlayerInventories.ExpandedInventory)
            && !Carried(PlayerInventories.Cursor)) return false;
        Latch(player);
        return true;
    }

    /// <summary>Lists every other normal or unique map node of a tier at or below the completed node's that the
    /// catch-up changes. <see cref="Announce"/> saves them after the run's own node: a 0x1a3 refresh that already held
    /// them would announce them once more before their 0x1a4.</summary>
    public static IReadOnlyList<CaughtUp> Apply(Player player, ISavedData data, AtlasProgress.Node node, bool withBonus)
    {
        if (!IsPermanent(player.Character.League)) return [];
        var devices = global::Game.MapDevices;
        var atlas = devices?.Atlas;
        if (atlas?.Find(node.Id) is not { Tier: > 0 } layout || !VoidstoneAcquired(player)) return [];
        int Tier(AtlasProgress.Node n) => n.IsUniqueMap
            ? n.AreaHashes.Select(devices!.UniqueMapTier).DefaultIfEmpty(0).Max()
            : n.IsNormalMap && !n.RequiresSpecificItem && atlas.Find(n.Id) is { } l ? l.Tier : 0;
        // Retail 3.30 (capture 204225 part 1) also completes the legendary maps, not the Synthesis memory nodes.
        // ESTIMATED: that run was T16, so it cannot show whether a unique map above the run's tier is skipped.
        var nodes = AtlasProgress.Maps.Where(n => n.Id != node.Id
            && !n.Id.StartsWith("Synthesis_", StringComparison.Ordinal)
            && Tier(n) is > 0 and var tier && tier <= layout.Tier).ToList();
        return Changes(nodes, AtlasProgress.Completed(data), AtlasProgress.BonusCompleted(data), withBonus);
    }

    /// <summary>The old silent catch-up, kept for compiled mods: completes the nodes <see cref="Apply(Player, ISavedData,
    /// AtlasProgress.Node, bool)"/> lists (no bonus; now with unique maps and without Synthesis nodes, as retail) and
    /// saves them, with no notice.</summary>
    [Obsolete("Use Apply(player, data, node, withBonus) and then Announce, which saves and sends the per-node notices.")]
    public static bool Apply(Player player, ISavedData data, AtlasProgress.Node node) =>
        Apply(player, data, node, withBonus: false) is { Count: > 0 } caught && AtlasProgress.Complete(data, caught.Select(c => c.Node));

    /// <summary>The nodes that change, in retail's order (capture 204225 part 1): normal maps first, unique maps last.
    /// A unique map is only completed: retail sends it with flags 00, no bonus.</summary>
    internal static List<CaughtUp> Changes(IEnumerable<AtlasProgress.Node> nodes, IReadOnlySet<string> completed,
        IReadOnlySet<string> bonusCompleted, bool withBonus) =>
        [.. nodes.Select(n => new CaughtUp(n, withBonus && !n.IsUniqueMap && !bonusCompleted.Contains(n.Id)))
            .Where(c => c.Bonus || !completed.Contains(c.Node.Id))
            .OrderBy(c => c.Node.IsUniqueMap)];

    /// <summary>The entries of <paramref name="caught"/> not yet saved: a bonus entry while the node's bonus is not done,
    /// a plain one while the node is not completed.</summary>
    internal static List<CaughtUp> StillNew(IReadOnlyList<CaughtUp> caught, IReadOnlySet<string> completed,
        IReadOnlySet<string> bonusCompleted) =>
        [.. caught.Where(c => c.Bonus ? !bonusCompleted.Contains(c.Node.Id) : !completed.Contains(c.Node.Id))];

    /// <summary>Of the <paramref name="earned"/> points, how many the caught-up bonus nodes gave: the rise of the
    /// expected total they caused, never more than was earned.</summary>
    internal static int NodePoints(int earned, int expectedBefore, int expectedAfter) =>
        Math.Clamp(expectedAfter - expectedBefore, 0, Math.Max(0, earned));

    /// <summary>Retail 3.30 (capture 204225 part 1, 291.77 s): per node one S→C 0x1a4; a node whose bonus earned a
    /// point is preceded by 0x0018 ReceivedAtlasPassivePoint1 and the active preset's 0x3d, one point higher.</summary>
    public static async Task Announce(Player player, ISavedData data, IReadOnlyList<CaughtUp> caught,
        int? completedTier)
    {
        // Apply saved nothing: another completion announced since (two bosses killed by one hit) may have saved some
        // of these nodes already. Keep only what is still new, before anything is saved or sent.
        caught = StillNew(caught, AtlasProgress.Completed(data), AtlasProgress.BonusCompleted(data));
        if (caught.Count == 0) return;
        AtlasProgress.Complete(data, caught.Select(c => c.Node));
        EldritchInfluence.SyncKiracProgress(player, data, completedTier);
        var (tangle, cleansing) = AtlasFeature.PrimordialTrackerCounts(data);
        int expectedBefore = AtlasModule.ExpectedAtlasPassivePoints(player, data);
        AtlasProgress.CompleteBonus(data, caught.Where(c => c.Bonus).Select(c => c.Node));
        int before = player.Character.AtlasPassivePoints;
        int earned = AtlasModule.ApplyBonusPoints(player, data);
        // Only the points these bonus nodes add are tied to a node; the others (the caught-up unique maps', and owed
        // quest or Book points) are not.
        int nodePoints = NodePoints(earned, expectedBefore, AtlasModule.ExpectedAtlasPassivePoints(player, data));
        int preset = global::Game.AtlasActivePreset(player), point = 0;
        var bonusDone = AtlasProgress.BonusCompleted(data);
        foreach (var (node, bonus) in caught)
        {
            bool pointed = bonus && point < nodePoints;
            if (pointed)
            {
                point++;
                await Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                    InstanceProtocol.BackendErrorId.ReceivedAtlasPassivePoint1), "0x0018 Atlas catch-up: Atlas passive point");
                await Send(player, global::Game.AtlasSlots(player, preset, (ushort)(before + point)),
                    $"0x003d Atlas catch-up: Atlas preset {preset}, {before + point} points");
            }
            // Retail sets bit 0 exactly on the nodes that came with a point (meaning ESTIMATED). 3.29.3d tests only bits 1
            // and 2 (Agents/docs/re/013-atlas-progress.md section 4), so it ignores it.
            var message = AtlasProgress.NodeMessage(node, bonus: bonusDone.Contains(node.Id),
                tangleCount: tangle, cleansingCount: cleansing);
            if (pointed) message[^1] |= AtlasProgress.NodePointFlag;
            await Send(player, message,
                $"0x01a4 Atlas catch-up: {node.Name} ({node.Id}){(bonus && node.HasBonusObjective ? " + bonus" : "")}");
        }
        // Points no node carried (the caught-up unique maps', and pending quest or Book points) go out the usual way,
        // with every preset.
        // Otherwise only the active preset was updated, as retail does; a tab switch (SelectPreset) sends
        // that preset's 0x3d with the saved total.
        if (point < earned) await AtlasModule.PublishBonusPoints(player, PlayerOf(player), earned - point, "Atlas catch-up");
        else await AtlasFeature.SyncTreeFlags(player);
    }
}
