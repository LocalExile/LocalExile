using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const int ChampionFortitudeRadius = 40;
    public const int KingmakerAuraRadius = 30;
    // BuffTemplates row 286 (NearbyAlliesCannotBeSlowedUnique__1): AuraRadius = 50, BuffDefinitions row 1291.
    public const int GarbActionSpeedFloorRadius = 50;
    const ushort GarbActionSpeedFloorBuffRow = 1291;
    // BuffTemplates row 264 (UniqueNearbyAlliesAreLucky): AuraRadius = 50, BuffDefinitions row 1175.
    public const int PerquilsToeRadius = 50;
    const ushort PerquilsToeBuffRow = 1175;

    public readonly record struct KingmakerAura(int Fortify, bool Culling, int CritMulti, int Iir, int Radius = KingmakerAuraRadius)
    {
        public bool Active => Fortify > 0 || Culling || CritMulti > 0 || Iir > 0;
    }

    public readonly record struct AllyFortificationBonus(int ChampionFortification, int KingmakerFortify,
        bool KingmakerCulling, int KingmakerCritMulti, int KingmakerIir);

    static readonly RuleTable<FortificationSession, PermanentPresentation> PresentedPermanent = new();
    static readonly RuleTable<Item, CachedItemKingmaker> ItemKingmakers = new();
    static readonly RuleTable<Player, CachedOwnKingmaker> OwnKingmakerCache = new();
    static readonly RuleTable<Item, CachedItemGarb> ItemGarbAuras = new();
    static readonly RuleTable<Player, CachedOwnGarb> OwnGarbCache = new();
    static readonly RuleTable<Player, PresentedActionSpeedFloor> PresentedGarbFloor = new();
    static readonly RuleTable<Item, CachedItemGarb> ItemPerquilsToes = new();
    static readonly RuleTable<Player, CachedOwnGarb> OwnPerquilsToeCache = new();
    static readonly RuleTable<Player, ActionSpeedFloorShare> PerquilsToeShares = new();
    static readonly RuleTable<Player, PresentedActionSpeedFloor> PresentedPerquilsToe = new();

    sealed class PermanentPresentation
    {
        public int Current;
        public int Maximum;
        public bool HasExpiry;
    }

    sealed class CachedItemKingmaker(ModCatalog mods, long modsRevision, KingmakerAura aura)
    {
        public readonly ModCatalog Mods = mods;
        public readonly long ModsRevision = modsRevision;
        public readonly KingmakerAura Aura = aura;
    }

    sealed class CachedOwnKingmaker
    {
        public PlayerInventories? Items;
        public long Changes;
        public HashSet<uint>? Inactive;
        public ModCatalog? Mods;
        public long ModsRevision;
        public KingmakerAura Aura;
    }

    sealed class CachedItemGarb(ModCatalog mods, long modsRevision, bool grants)
    {
        public readonly ModCatalog Mods = mods;
        public readonly long ModsRevision = modsRevision;
        public readonly bool Grants = grants;
    }

    sealed class CachedOwnGarb
    {
        public PlayerInventories? Items;
        public long Changes;
        public HashSet<uint>? Inactive;
        public ModCatalog? Mods;
        public long ModsRevision;
        public bool Grants;
    }

    sealed class PresentedActionSpeedFloor
    {
        public uint? Source;
        public GameArea? Area;
    }

    static bool ReadGarbActionSpeedFloor(Item item, ModCatalog mods)
    {
        if (item.Mods.Count == 0) return false;
        long modsRevision = mods.Revision;
        if (ItemGarbAuras.TryGetValue(item, out var cached) && ReferenceEquals(cached.Mods, mods)
            && cached.ModsRevision == modsRevision)
            return cached.Grants;
        bool grants = false;
        foreach (var mod in item.Mods)
        {
            if (mods.ByHash(mod.Hash) is not { } row) continue;
            for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                if (row.Stats[s].Id == Stat.LocalDisplayNearbyAlliesActionSpeedCannotBeReducedBelowBase && mod.Values[s] != 0)
                {
                    grants = true;
                    break;
                }
            if (grants) break;
        }
        ItemGarbAuras.AddOrUpdate(item, new CachedItemGarb(mods, modsRevision, grants));
        return grants;
    }

    static GolemState.Golem? LiveAnimatedGuardianWithGarbLocked(Player player) =>
        LiveGuardianWithAuraLocked(player, ReadGarbActionSpeedFloor);

    static GolemState.Golem? LiveGuardianWithAuraLocked(Player player, Func<Item, ModCatalog, bool> grants)
    {
        if (player.Summons.GuardianEquipment.Count == 0) return null;
        GolemState.Golem? ag = null;
        foreach (var g in player.Summons.Fighters.Values)
            if (g.Definition.Kind == "AnimatedGuardian" && !g.Monster.Dead && g.Monster.Life > 0)
            {
                ag = g;
                break;
            }
        if (ag is null) return null;
        var mods = ItemsFor(player).Mods;
        foreach (var item in player.Summons.GuardianEquipment.Values)
            if (grants(item, mods))
                return ag;
        return null;
    }

    static bool OwnEquippedGarbActionSpeedFloorLocked(Player player) =>
        EquippedAllyAuraLocked(player, OwnGarbCache, ReadGarbActionSpeedFloor);

    static bool EquippedAllyAuraLocked(Player player, RuleTable<Player, CachedOwnGarb> cache, Func<Item, ModCatalog, bool> read)
    {
        var items = ItemsOf(player);
        var mods = ItemsFor(player).Mods;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        long changes = items.Changes, modsRevision = mods.Revision;
        var entry = cache.GetOrCreateValue(player);
        if (ReferenceEquals(entry.Items, items) && entry.Changes == changes
            && SameInactiveItems(entry.Inactive, inactive)
            && ReferenceEquals(entry.Mods, mods) && entry.ModsRevision == modsRevision)
            return entry.Grants;

        bool grants = false;
        foreach (byte row in ItemModStats.EquipmentRows)
        {
            foreach (var placed in items.Items(row))
                if ((inactive is null || !inactive.Contains(placed.Id)) && read(placed.Item, mods))
                {
                    grants = true;
                    break;
                }
            if (grants) break;
        }

        entry.Items = items;
        entry.Changes = changes;
        entry.Inactive = inactive;
        entry.Mods = mods;
        entry.ModsRevision = modsRevision;
        entry.Grants = grants;
        return grants;
    }

    static ActiveCompanion? LiveCompanionWithGarbLocked(Player player) =>
        player.Companion is { ActionSpeedFloorAura: true } c && !c.Monster.Dead && c.Monster.Life > 0 ? c : null;

    public static ActionSpeedFloorShare? OwnActionSpeedFloorShareLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        bool own = OwnEquippedGarbActionSpeedFloorLocked(player);
        var ag = LiveAnimatedGuardianWithGarbLocked(player);
        var comp = LiveCompanionWithGarbLocked(player);
        if (!own && ag is null && comp is null) return null;
        return new(own, GarbActionSpeedFloorRadius,
            ag is not null ? ag.Monster.Walk.Position(now) : null,
            own ? player.Walk.Position(now) : null,
            comp is not null ? comp.Monster.Walk.Position(now) : null);
    }

    internal static void UpdateActionSpeedFloorShareLocked(Player player, double now)
    {
        var next = player.Closed || player.LeavingArea ? null : OwnActionSpeedFloorShareLocked(player, now);
        var previous = player.ActionSpeedFloor;
        if (next == previous) return;
        player.ActionSpeedFloor = next;
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                PresentNearby(peer);
    }

    public static uint? SelfAllyActionSpeedFloorSourceLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        var peers = player.Instance?.PlayersExcept(player.Id);
        var comp = LiveCompanionWithGarbLocked(player);
        if (player.Summons.GuardianEquipment.Count == 0 && comp is null && (peers is null || peers.Length == 0)) return null;
        var here = player.Walk.Position(now);
        if (LiveAnimatedGuardianWithGarbLocked(player) is { } ag
            && Dist(here, ag.Monster.Walk.Position(now)) <= GarbActionSpeedFloorRadius)
            return ag.Id;
        if (comp is not null && Dist(here, comp.Monster.Walk.Position(now)) <= GarbActionSpeedFloorRadius)
            return comp.EntityId;
        if (peers is not null)
            for (int i = 0; i < peers.Length; i++)
            {
                var peer = peers[i];
                if (peer.PlayerLife == 0 || peer.ActionSpeedFloor is not { } share) continue;
                if (share.OwnAura && Dist(here, peer.Walk.Position(now)) <= share.Radius)
                    return peer.Id;
                if (share.AnimatedGuardianAt is { } peerAg && Dist(here, peerAg) <= share.Radius)
                    return peer.Id;
                if (share.CompanionAt is { } peerComp && Dist(here, peerComp) <= share.Radius)
                    return peer.Id;
            }
        return null;
    }

    public static uint? AllyActionSpeedFloorSourceLocked(Player player, GolemState.Golem? golem,
        (int X, int Y) allyAt, double now) =>
        AllyActionSpeedFloorSourceLocked(player, golem, allyAt, now, excludeEntityId: 0);

    public static uint? AllyActionSpeedFloorSourceLocked(Player player, GolemState.Golem? golem,
        (int X, int Y) allyAt, double now, uint excludeEntityId)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        if (OwnEquippedGarbActionSpeedFloorLocked(player)
            && Dist(allyAt, player.Walk.Position(now)) <= GarbActionSpeedFloorRadius)
            return player.Id;
        if (LiveAnimatedGuardianWithGarbLocked(player) is { } ag && !ReferenceEquals(ag, golem)
            && Dist(allyAt, ag.Monster.Walk.Position(now)) <= GarbActionSpeedFloorRadius)
            return ag.Id;
        if (LiveCompanionWithGarbLocked(player) is { } comp && comp.EntityId != excludeEntityId
            && Dist(allyAt, comp.Monster.Walk.Position(now)) <= GarbActionSpeedFloorRadius)
            return comp.EntityId;
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
            {
                if (peer.PlayerLife == 0 || peer.ActionSpeedFloor is not { } share) continue;
                if (share.OwnAura && Dist(allyAt, peer.Walk.Position(now)) <= share.Radius)
                    return peer.Id;
                if (share.AnimatedGuardianAt is { } peerAg && Dist(allyAt, peerAg) <= share.Radius)
                    return peer.Id;
                if (share.CompanionAt is { } peerComp && Dist(allyAt, peerComp) <= share.Radius)
                    return peer.Id;
            }
        return null;
    }

    static Task SendActionSpeedFloor(Player player)
    {
        double now = AreaTime(player);
        var comp = LiveCompanionWithGarbLocked(player);
        if (player.Connection.PlayerSent && (player.ActionSpeedFloor is not null
            || player.Summons.GuardianEquipment.Count > 0 || comp is not null || OwnEquippedGarbActionSpeedFloorLocked(player)))
            UpdateActionSpeedFloorShareLocked(player, now);
        bool hadPresented = PresentedGarbFloor.TryGetValue(player, out var presented) && presented.Source is not null;
        var peers = player.Instance?.PlayersExcept(player.Id);
        if (!hadPresented && player.Summons.GuardianEquipment.Count == 0 && comp is null
            && (peers is null || peers.Length == 0 || !peers.Any(p => p.PlayerLife > 0 && p.ActionSpeedFloor is not null)))
            return Task.CompletedTask;

        uint? source = !CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired
            ? null : SelfAllyActionSpeedFloorSourceLocked(player, now);
        uint? oldSource = presented?.Source;
        bool sameArea = presented is not null && ReferenceEquals(presented.Area, player.Area);
        if (oldSource == source && (source is null || sameArea)) return Task.CompletedTask;

        if (oldSource is uint previous && sameArea)
            player.Area.Buffs.Clear(player.Id, GarbActionSpeedFloorBuffRow, previous);
        if (source is uint next)
        {
            presented ??= PresentedGarbFloor.GetOrCreateValue(player);
            presented.Source = next;
            presented.Area = player.Area;
            player.Area.Buffs.Set(player.Id, new(GarbActionSpeedFloorBuffRow, next));
        }
        else if (presented is not null)
        {
            presented.Source = null;
            presented.Area = null;
            PresentedGarbFloor.Remove(player);
        }

        if ((oldSource is not null) != (source is not null) && !player.Closed && !player.LeavingArea)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.TailCritical);
            if (!player.Frames.Running)
            {
                var stats = CharacterPlayerStats(player);
                player.ElementalAilments.Reconcile(PlayerElementalDefencesAt(player, now, stats.GetValueOrDefault));
                player.ApplyMovementSpeedAt(now);
            }
        }
        return Task.CompletedTask;
    }

    static bool ReadPerquilsToe(Item item, ModCatalog mods)
    {
        if (item.Mods.Count == 0) return false;
        long modsRevision = mods.Revision;
        if (ItemPerquilsToes.TryGetValue(item, out var cached) && ReferenceEquals(cached.Mods, mods)
            && cached.ModsRevision == modsRevision)
            return cached.Grants;
        bool grants = ItemModStats.ModifierStatValue(item, mods, Stat.LocalDisplayNearbyAlliesExtraDamageRolls) > 0;
        ItemPerquilsToes.AddOrUpdate(item, new CachedItemGarb(mods, modsRevision, grants));
        return grants;
    }

    static GolemState.Golem? LiveAnimatedGuardianWithPerquilsToeLocked(Player player) =>
        LiveGuardianWithAuraLocked(player, ReadPerquilsToe);

    static bool OwnEquippedPerquilsToeLocked(Player player) =>
        EquippedAllyAuraLocked(player, OwnPerquilsToeCache, ReadPerquilsToe);

    static ActiveCompanion? LiveCompanionWithPerquilsToeLocked(Player player) =>
        player.Companion is { PerquilsToeAura: true } c && !c.Monster.Dead && c.Monster.Life > 0 ? c : null;

    public static ActionSpeedFloorShare? OwnPerquilsToeShareLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        bool own = OwnEquippedPerquilsToeLocked(player);
        var ag = LiveAnimatedGuardianWithPerquilsToeLocked(player);
        var comp = LiveCompanionWithPerquilsToeLocked(player);
        if (!own && ag is null && comp is null) return null;
        return new(own, PerquilsToeRadius,
            ag is not null ? ag.Monster.Walk.Position(now) : null,
            own ? player.Walk.Position(now) : null,
            comp is not null ? comp.Monster.Walk.Position(now) : null);
    }

    internal static void UpdatePerquilsToeShareLocked(Player player, double now)
    {
        var next = player.Closed || player.LeavingArea ? null : OwnPerquilsToeShareLocked(player, now);
        PerquilsToeShares.TryGetValue(player, out var previous);
        if (next == previous) return;
        if (next is null) PerquilsToeShares.Remove(player);
        else PerquilsToeShares.AddOrUpdate(player, next);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
                PresentNearby(peer);
    }

    public static uint? SelfAllyPerquilsToeSourceLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        var peers = player.Instance?.PlayersExcept(player.Id);
        var comp = LiveCompanionWithPerquilsToeLocked(player);
        if (player.Summons.GuardianEquipment.Count == 0 && comp is null && (peers is null || peers.Length == 0)) return null;
        var here = player.Walk.Position(now);
        if (LiveAnimatedGuardianWithPerquilsToeLocked(player) is { } ag
            && Dist(here, ag.Monster.Walk.Position(now)) <= PerquilsToeRadius)
            return ag.Id;
        if (comp is not null && Dist(here, comp.Monster.Walk.Position(now)) <= PerquilsToeRadius)
            return comp.EntityId;
        if (peers is not null)
            for (int i = 0; i < peers.Length; i++)
            {
                var peer = peers[i];
                if (peer.PlayerLife == 0 || !PerquilsToeShares.TryGetValue(peer, out var share)) continue;
                if (share.OwnAura && Dist(here, peer.Walk.Position(now)) <= share.Radius)
                    return peer.Id;
                if (share.AnimatedGuardianAt is { } peerAg && Dist(here, peerAg) <= share.Radius)
                    return peer.Id;
                if (share.CompanionAt is { } peerComp && Dist(here, peerComp) <= share.Radius)
                    return peer.Id;
            }
        return null;
    }

    public static uint? AllyPerquilsToeSourceLocked(Player player, GolemState.Golem? golem,
        (int X, int Y) allyAt, double now, uint excludeEntityId = 0)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        if (OwnEquippedPerquilsToeLocked(player)
            && Dist(allyAt, player.Walk.Position(now)) <= PerquilsToeRadius)
            return player.Id;
        if (LiveAnimatedGuardianWithPerquilsToeLocked(player) is { } ag && !ReferenceEquals(ag, golem)
            && Dist(allyAt, ag.Monster.Walk.Position(now)) <= PerquilsToeRadius)
            return ag.Id;
        if (LiveCompanionWithPerquilsToeLocked(player) is { } comp && comp.EntityId != excludeEntityId
            && Dist(allyAt, comp.Monster.Walk.Position(now)) <= PerquilsToeRadius)
            return comp.EntityId;
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
            {
                if (peer.PlayerLife == 0 || !PerquilsToeShares.TryGetValue(peer, out var share)) continue;
                if (share.OwnAura && Dist(allyAt, peer.Walk.Position(now)) <= share.Radius)
                    return peer.Id;
                if (share.AnimatedGuardianAt is { } peerAg && Dist(allyAt, peerAg) <= share.Radius)
                    return peer.Id;
                if (share.CompanionAt is { } peerComp && Dist(allyAt, peerComp) <= share.Radius)
                    return peer.Id;
            }
        return null;
    }

    // An ally can cross an aura boundary without changing its owner's equipment or Fortification count.
    static Task SendNearbyKingmaker(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return Task.CompletedTask;
        double now = AreaTime(player);
        var share = player.Fortification;
        var (comp, _) = LiveCompanionKingmakerLocked(player);
        var peers = player.Instance?.PlayersExcept(player.Id);
        var (guardian, aura) = LiveAnimatedGuardianKingmakerLocked(player);
        if (share?.CompanionAt != comp?.Monster.Walk.Position(now)
            || share?.AnimatedGuardianAt != (aura.Active ? guardian?.Monster.Walk.Position(now) : null))
            PublishFortificationShareLocked(player, now);

        var presented = PresentingOf.GetOrCreateValue(player);
        if (comp is null && player.Summons.GuardianEquipment.Count == 0 && peers is not { Length: > 0 }
            && presented.AllyFortification == default) return Task.CompletedTask;
        var ally = SelfAllyFortificationBonusLocked(player, now);
        if (presented.AllyFortification == ally) return Task.CompletedTask;
        presented.AllyFortification = ally;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        MarkPlayerStats(player, PlayerStatStep.TailCritical);
        return SendFortification(player);
    }

    static void PublishFortificationShareLocked(Player player, double now)
    {
        var next = OwnFortificationShareLocked(player, now);
        if (player.Fortification == next) return;
        player.Fortification = next;
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id)) PresentNearby(peer);
    }

    static Task SendPerquilsToe(Player player)
    {
        double now = AreaTime(player);
        var comp = LiveCompanionWithPerquilsToeLocked(player);
        if (player.Connection.PlayerSent && (PerquilsToeShares.TryGetValue(player, out _)
            || player.Summons.GuardianEquipment.Count > 0 || comp is not null || OwnEquippedPerquilsToeLocked(player)))
            UpdatePerquilsToeShareLocked(player, now);
        bool hadPresented = PresentedPerquilsToe.TryGetValue(player, out var presented) && presented.Source is not null;
        var peers = player.Instance?.PlayersExcept(player.Id);
        if (!hadPresented && player.Summons.GuardianEquipment.Count == 0 && comp is null
            && (peers is null || peers.Length == 0))
            return Task.CompletedTask;

        uint? source = !CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired
            ? null : SelfAllyPerquilsToeSourceLocked(player, now);
        uint? oldSource = presented?.Source;
        bool sameArea = presented is not null && ReferenceEquals(presented.Area, player.Area);
        if (oldSource == source && (source is null || sameArea)) return Task.CompletedTask;

        if (oldSource is uint previous && sameArea)
            player.Area.Buffs.Clear(player.Id, PerquilsToeBuffRow, previous);
        if (source is uint next)
        {
            presented ??= PresentedPerquilsToe.GetOrCreateValue(player);
            presented.Source = next;
            presented.Area = player.Area;
            player.Area.Buffs.Set(player.Id, new(PerquilsToeBuffRow, next));
        }
        else if (presented is not null)
        {
            presented.Source = null;
            presented.Area = null;
            PresentedPerquilsToe.Remove(player);
        }

        if ((oldSource is not null) != (source is not null) && !player.Closed && !player.LeavingArea)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            MarkPlayerStats(player, PlayerStatStep.TailCritical);
        }
        return Task.CompletedTask;
    }

    static KingmakerAura ReadKingmaker(Item item, ModCatalog mods)
    {
        if (item.Mods.Count == 0) return default;
        long modsRevision = mods.Revision;
        if (ItemKingmakers.TryGetValue(item, out var cached) && ReferenceEquals(cached.Mods, mods)
            && cached.ModsRevision == modsRevision)
            return cached.Aura;
        int fortify = 0, critMulti = 0, iir = 0;
        bool culling = false;
        foreach (var mod in item.Mods)
        {
            if (mods.ByHash(mod.Hash) is not { } row) continue;
            for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                switch (row.Stats[s].Id)
                {
                    case Stat.LocalDisplayNearbyAlliesHaveFortify:
                        fortify = Math.Max(fortify, mod.Values[s]);
                        break;
                    case Stat.LocalDisplayAuraAlliesHaveCullingStrike:
                        if (mod.Values[s] != 0) culling = true;
                        break;
                    case Stat.LocalDisplayNearbyAlliesCriticalStrikeMultiplierPlus:
                        critMulti = Math.Max(critMulti, mod.Values[s]);
                        break;
                    case Stat.LocalDisplayAuraAlliesHaveIncreasedItemRarityPlusPct:
                        iir = Math.Max(iir, mod.Values[s]);
                        break;
                }
        }
        var aura = new KingmakerAura(fortify, culling, critMulti, iir);
        ItemKingmakers.AddOrUpdate(item, new CachedItemKingmaker(mods, modsRevision, aura));
        return aura;
    }

    public static KingmakerAura ReadKingmaker(IEnumerable<Item> items, ModCatalog mods)
    {
        KingmakerAura combined = default;
        foreach (var item in items)
            combined = MergeKingmaker(combined, ReadKingmaker(item, mods));
        return combined;
    }

    static KingmakerAura MergeKingmaker(KingmakerAura a, KingmakerAura b) => new(
        Math.Max(a.Fortify, b.Fortify),
        a.Culling || b.Culling,
        Math.Max(a.CritMulti, b.CritMulti),
        Math.Max(a.Iir, b.Iir));

    static (GolemState.Golem? Guardian, KingmakerAura Aura) LiveAnimatedGuardianKingmakerLocked(Player player)
    {
        if (player.Summons.GuardianEquipment.Count == 0) return default;
        GolemState.Golem? ag = null;
        foreach (var g in player.Summons.Fighters.Values)
            if (g.Definition.Kind == "AnimatedGuardian" && !g.Monster.Dead && g.Monster.Life > 0)
            {
                ag = g;
                break;
            }
        if (ag is null) return default;
        var mods = ItemsFor(player).Mods;
        KingmakerAura combined = default;
        foreach (var item in player.Summons.GuardianEquipment.Values)
            combined = MergeKingmaker(combined, ReadKingmaker(item, mods));
        return (ag, combined);
    }

    static KingmakerAura OwnEquippedKingmakerLocked(Player player)
    {
        var items = ItemsOf(player);
        var mods = ItemsFor(player).Mods;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        long changes = items.Changes, modsRevision = mods.Revision;
        var entry = OwnKingmakerCache.GetOrCreateValue(player);
        if (ReferenceEquals(entry.Items, items) && entry.Changes == changes
            && SameInactiveItems(entry.Inactive, inactive)
            && ReferenceEquals(entry.Mods, mods) && entry.ModsRevision == modsRevision)
            return entry.Aura;

        KingmakerAura aura = default;
        foreach (byte row in ItemModStats.EquipmentRows)
            foreach (var placed in items.Items(row))
                if (inactive is null || !inactive.Contains(placed.Id))
                    aura = MergeKingmaker(aura, ReadKingmaker(placed.Item, mods));

        entry.Items = items;
        entry.Changes = changes;
        entry.Inactive = inactive;
        entry.Mods = mods;
        entry.ModsRevision = modsRevision;
        entry.Aura = aura;
        return aura;
    }

    static (ActiveCompanion? Companion, KingmakerAura Aura) LiveCompanionKingmakerLocked(Player player)
    {
        if (player.Companion is not { } comp || comp.Monster.Dead || comp.Monster.Life == 0) return default;
        var k = comp.KingmakerAura;
        var aura = new KingmakerAura(k.Fortify, k.Culling, k.CritMulti, k.Iir, k.Radius > 0 ? k.Radius : KingmakerAuraRadius);
        return aura.Active ? (comp, aura) : default;
    }

    static KingmakerAura PeerKingmakerAt(FortificationShare share, (int X, int Y) ownerAt, (int X, int Y) recipient)
    {
        KingmakerAura aura = Dist(recipient, ownerAt) <= share.KingmakerRadius
            ? new(share.KingmakerFortify, share.KingmakerCulling, share.KingmakerCritMulti, share.KingmakerIir, share.KingmakerRadius)
            : default;
        var ag = share.GuardianKingmaker;
        if (share.AnimatedGuardianAt is { } guardian && Dist(recipient, guardian) <= ag.Radius)
            aura = MergeKingmaker(aura, new(ag.Fortify, ag.Culling, ag.CritMulti, ag.Iir, ag.Radius));
        var comp = share.CompanionKingmaker;
        if (share.CompanionAt is { } companion && Dist(recipient, companion) <= comp.Radius)
            aura = MergeKingmaker(aura, new(comp.Fortify, comp.Culling, comp.CritMulti, comp.Iir, comp.Radius));
        return aura;
    }

    static bool HasGuardianOrPeerFortificationAura(Player player)
    {
        if (player.PlayerLife == 0) return false;
        if (Stat.YouHaveYourMaximumFortification is uint key
            && (player.StatSourcesCache?.Sources.GetValueOrDefault(key) ?? 0) != 0)
            return true;
        if (InTown(player)) return false;
        if (player.Summons.GuardianEquipment.Count > 0 && player.Summons.Fighters.Values.Any(g =>
            g.Definition.Kind == "AnimatedGuardian" && !g.Monster.Dead && g.Monster.Life > 0))
            return true;
        if (LiveCompanionKingmakerLocked(player).Aura.Active)
            return true;
        if (player.Instance is { } instance && instance.PlayersExcept(player.Id).Any(p => p.PlayerLife > 0 && p.Fortification is not null))
            return true;
        return false;
    }

    public static AllyFortificationBonus SelfAllyFortificationBonusLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)) return default;
        var here = player.Walk.Position(now);
        int championFort = 0;
        KingmakerAura km = default;

        var (ag, agKm) = LiveAnimatedGuardianKingmakerLocked(player);
        if (ag is not null && agKm.Active && Dist(here, ag.Monster.Walk.Position(now)) <= agKm.Radius)
            km = MergeKingmaker(km, agKm);

        var (comp, compKm) = LiveCompanionKingmakerLocked(player);
        if (comp is not null && compKm.Active && Dist(here, comp.Monster.Walk.Position(now)) <= compKm.Radius)
            km = MergeKingmaker(km, compKm);

        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
            {
                if (peer.PlayerLife == 0 || peer.Fortification is not { } share) continue;
                var peerPos = peer.Walk.Position(now);
                if (share.ChampionFortification > 0 && Dist(here, peerPos) <= share.ChampionRadius)
                    championFort = Math.Max(championFort, share.ChampionFortification);
                km = MergeKingmaker(km, PeerKingmakerAt(share, peerPos, here));
            }

        return new(championFort, km.Fortify, km.Culling, km.CritMulti, km.Iir);
    }

    public static (FortificationState.Value Value, int Above20AttackSpeedPct, int Above20DefenceMorePct, int SuppressionPct, int MinionDoubleDamagePct)
        EvaluateFortificationLocked(Player player, double now, IReadOnlyDictionary<uint, int>? stats = null,
            bool skipPeerShare = false, AllyFortificationBonus? allyOverride = null)
    {
        var session = FortificationOf(player);
        int GetStat(uint key) => (stats ?? player.StatSourcesCache?.Sources)?.GetValueOrDefault(key) ?? 0;
        int addedMax = stats is not null
            ? GetStat(FortificationState.MaximumStat) + GetStat(Stat.MaxFortificationPlus1Per5) / 5
                + (GetStat(Stat.HasFocus) != 0 || FocusActive(player) ? GetStat(Stat.MaxFortificationWhileFocusedPlus1Per5) / 5 : 0)
            : session.AddedMaximum;
        int maximum = FortificationState.Maximum(addedMax);
        bool hasChampionFortitude = GetStat(Stat.YouHaveYourMaximumFortification) != 0;
        var ally = allyOverride ?? (skipPeerShare ? default : SelfAllyFortificationBonusLocked(player, now));
        int minimumOverride = Math.Max(hasChampionFortitude ? maximum : 0, ally.ChampionFortification);
        var value = session.Read(now, addedMax, ally.KingmakerFortify, minimumOverride);
        if (!skipPeerShare) session.State.SetRecoveryFloors(now, ally.KingmakerFortify, minimumOverride);
        int above20 = Math.Max(0, value.Current - 20);
        int speed = above20 * GetStat(Stat.AttackSpeedPlusPctPerFortificationAbove20);
        int defenceMore = above20 * GetStat(Stat.ArmourEvasionRatingPlusPctFinalPerFortificationAbove20);
        int suppression = value.Current * GetStat(Stat.SpellSuppressionChancePctPerFortification);
        int minionDouble = value.Current * GetStat(Stat.MinionChanceToDealDoubleDamagePctPerFortification);
        return (value, speed, defenceMore, suppression, minionDouble);
    }

    /// <summary>Per-type hit damage (indexed by <see cref="DamageType"/>) after Fortification: the total is reduced as
    /// <see cref="FortificationDamageTakenLocked"/> reduces a hit, and shared back out by type, largest remainders
    /// first, so
    /// the parts sum to it exactly.</summary>
    internal static DamagePacket FortifiedPerType(Player player, int[] byType, double now, IReadOnlyDictionary<uint,
        int>? stats)
    {
        long total = 0;
        foreach (int v in byType) total += Math.Max(0, v);
        if (total <= 0) return DamagePacket.Empty;
        int fortified = FortificationDamageTakenLocked(player, (int)Math.Min(int.MaxValue, total), now, stats);
        Span<int> shares = stackalloc int[byType.Length];
        int given = 0;
        for (int i = 0; i < byType.Length; i++)
        {
            shares[i] = (int)((long)Math.Max(0, byType[i]) * fortified / total);
            given += shares[i];
        }
        for (; given < fortified; given++)
        {
            int best = -1;
            double bestLeft = -1;
            for (int i = 0; i < byType.Length; i++)
            {
                double left = (double)Math.Max(0, byType[i]) * fortified / total - shares[i];
                if (byType[i] > 0 && left > bestLeft) (best, bestLeft) = (i, left);
            }
            if (best < 0) break;
            shares[best]++;
        }
        var packet = DamagePacket.Empty;
        for (int i = 0; i < byType.Length; i++)
            if (shares[i] > 0) packet = packet.Add((DamageType)i, new(shares[i], shares[i]));
        return packet;
    }

    public static int FortificationDamageTakenLocked(Player player, int damage, double now, IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (damage <= 0) return damage;
        int alternate = 0;
        if (Stat.ShouldUseAlternateFortify is uint altKey)
            alternate = (stats ?? player.StatSourcesCache?.Sources)?.GetValueOrDefault(altKey) ?? 0;
        if (alternate != 0) return damage;
        var value = EvaluateFortificationLocked(player, now, stats).Value;
        return value.Current == 0 ? damage : (int)Math.Round(damage * value.HitDamageFactor);
    }

    public static FortificationShare? OwnFortificationShareLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)) return null;
        int championFort = 0;
        if (Stat.ChampionAscendancyNearbyAlliesFortificationIsEqualToYours is uint shareKey
            && (player.StatSourcesCache?.Sources.GetValueOrDefault(shareKey) ?? 0) != 0)
        {
            championFort = EvaluateFortificationLocked(player, now, skipPeerShare: true).Value.Current;
        }
        var ownKm = OwnEquippedKingmakerLocked(player);
        var (ag, agKm) = LiveAnimatedGuardianKingmakerLocked(player);
        (int X, int Y)? agPos = ag is not null && agKm.Active ? ag.Monster.Walk.Position(now) : null;
        var (comp, compKm) = LiveCompanionKingmakerLocked(player);
        (int X, int Y)? compPos = comp is not null && compKm.Active ? comp.Monster.Walk.Position(now) : null;
        if (championFort <= 0 && !ownKm.Active && agPos is null && compPos is null) return null;
        return new(championFort, ChampionFortitudeRadius, ownKm.Fortify, ownKm.Culling, ownKm.CritMulti,
            ownKm.Iir, ownKm.Radius, agPos)
        {
            GuardianKingmaker = (agKm.Fortify, agKm.Culling, agKm.CritMulti, agKm.Iir, agKm.Radius),
            CompanionAt = compPos,
            CompanionKingmaker = (compKm.Fortify, compKm.Culling, compKm.CritMulti, compKm.Iir, compKm.Radius),
        };
    }

    public static Dictionary<uint, int> FortificationAllyPlayerStats(Player player, Dictionary<uint, int> stats)
    {
        double now = AreaTime(player);
        var ally = SelfAllyFortificationBonusLocked(player, now);
        var session = FortificationOf(player);
        var sessionValue = session.Read(now);
        int GetStat(uint key) => stats.GetValueOrDefault(key);
        var eval = EvaluateFortificationLocked(player, now, stats, allyOverride: ally);
        int deltaStacks = eval.Value.Current - sessionValue.Current;
        bool countsChanged = eval.Value != sessionValue;
        int extraAttackSpeed = deltaStacks * session.SpeedPerStack + eval.Above20AttackSpeedPct;
        int suppression = eval.SuppressionPct;
        long recovery = (long)eval.Value.Current * GetStat(Stat.BlockAndStunPlusPctRecoveryPerFortification);
        int minionLifeShare = GetStat(Stat.AdditiveMinionMaximumLifeModifiersApplyToYouAtPctValue);
        int minionLifePct = minionLifeShare != 0
            ? (int)Math.Clamp((long)GetStat(Stat.MinionMaximumLifePlusPct) * minionLifeShare / 100, int.MinValue, int.MaxValue)
            : 0;
        bool allyActionFloor = GetStat(Stat.ActionSpeedCannotBeReducedBelowBase) == 0
            && SelfAllyActionSpeedFloorSourceLocked(player, now) is not null;
        bool allyPerquilsToe = GetStat(Stat.BaseExtraDamageRolls) <= 0
            && SelfAllyPerquilsToeSourceLocked(player, now) is not null;

        if (!countsChanged && !ally.KingmakerCulling && ally.KingmakerCritMulti == 0 && ally.KingmakerIir == 0
            && extraAttackSpeed == 0 && suppression == 0 && minionLifePct == 0 && recovery == 0
            && !allyActionFloor && !allyPerquilsToe)
            return stats;

        var next = new Dictionary<uint, int>(stats);
        if (countsChanged) AddFortificationCounts(new PlainStatMap(next), eval.Value);
        if (allyActionFloor)
            next[Stat.ActionSpeedCannotBeReducedBelowBase] = 1;
        if (allyPerquilsToe)
            next[Stat.BaseExtraDamageRolls] = next.GetValueOrDefault(Stat.BaseExtraDamageRolls) + 1;
        if (ally.KingmakerCulling)
            next[Stat.KillEnemyOnHitIfUnder10PctLife] = Math.Max(next.GetValueOrDefault(Stat.KillEnemyOnHitIfUnder10PctLife), 1);
        if (ally.KingmakerCritMulti != 0)
            next[Stat.BaseCriticalStrikeMultiplierPlus] = next.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus) + ally.KingmakerCritMulti;
        if (ally.KingmakerIir != 0)
            next[Stat.BaseItemFoundRarityPlusPct] = next.GetValueOrDefault(Stat.BaseItemFoundRarityPlusPct) + ally.KingmakerIir;
        if (extraAttackSpeed != 0)
            next[Stat.AttackSpeedPlusPct] = (int)Math.Clamp((long)next.GetValueOrDefault(Stat.AttackSpeedPlusPct) + extraAttackSpeed, int.MinValue, int.MaxValue);
        if (suppression != 0)
            next[Stat.BaseSpellSuppressionChancePct] = (int)Math.Clamp((long)next.GetValueOrDefault(Stat.BaseSpellSuppressionChancePct) + suppression, int.MinValue, int.MaxValue);
        if (recovery != 0)
            next[Stat.BaseStunRecoveryPlusPct] = ActorScale.Saturate(next.GetValueOrDefault(Stat.BaseStunRecoveryPlusPct) + recovery);
        if (minionLifePct != 0)
            next[Stat.MaximumLifePlusPct] = (int)Math.Clamp((long)next.GetValueOrDefault(Stat.MaximumLifePlusPct) + minionLifePct, int.MinValue, int.MaxValue);
        return next;
    }

    public static Cull MinionCullLocked(Player player, GolemState.Golem? golem, (int X, int Y) minionAt, double now) =>
        MinionAllyFortificationLocked(player, golem, minionAt, now).KingmakerCulling ? new Cull(10, 0) : default;

    public static AllyFortificationBonus MinionAllyFortificationLocked(Player player, GolemState.Golem? golem,
        (int X, int Y) minionAt, double now) =>
        MinionAllyFortificationLocked(player, golem, minionAt, now, excludeEntityId: 0);

    public static AllyFortificationBonus MinionAllyFortificationLocked(Player player, GolemState.Golem? golem,
        (int X, int Y) minionAt, double now, uint excludeEntityId)
    {
        if (player.PlayerLife == 0 || InTown(player)) return default;
        var ownerAt = player.Walk.Position(now);
        int championFort = 0;
        KingmakerAura km = default;

        // Owner's Champion Fortitude ("Nearby Allies count as having Fortification equal to yours").
        if (Stat.ChampionAscendancyNearbyAlliesFortificationIsEqualToYours is uint shareKey
            && (player.StatSourcesCache?.Sources.GetValueOrDefault(shareKey) ?? 0) != 0
            && Dist(minionAt, ownerAt) <= ChampionFortitudeRadius)
        {
            championFort = EvaluateFortificationLocked(player, now).Value.Current;
        }

        // Owner wielding Kingmaker directly buffs nearby minions within 30.
        var ownKm = OwnEquippedKingmakerLocked(player);
        if (ownKm.Active && Dist(minionAt, ownerAt) <= ownKm.Radius)
            km = MergeKingmaker(km, ownKm);

        // Living Animated Guardian wielding Kingmaker buffs OTHER nearby allies (not itself).
        var (ag, agKm) = LiveAnimatedGuardianKingmakerLocked(player);
        if (ag is not null && !ReferenceEquals(ag, golem) && agKm.Active
            && Dist(minionAt, ag.Monster.Walk.Position(now)) <= agKm.Radius)
            km = MergeKingmaker(km, agKm);

        // Living Mercenary wielding Kingmaker buffs OTHER nearby allies (not itself).
        var (comp, compKm) = LiveCompanionKingmakerLocked(player);
        if (comp is not null && comp.EntityId != excludeEntityId && compKm.Active
            && Dist(minionAt, comp.Monster.Walk.Position(now)) <= compKm.Radius)
            km = MergeKingmaker(km, compKm);

        // Nearby party members and their Animated Guardians / Mercenaries.
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
            {
                if (peer.PlayerLife == 0 || peer.Fortification is not { } share) continue;
                var peerPos = peer.Walk.Position(now);
                if (share.ChampionFortification > 0 && Dist(minionAt, peerPos) <= share.ChampionRadius)
                    championFort = Math.Max(championFort, share.ChampionFortification);
                km = MergeKingmaker(km, PeerKingmakerAt(share, peerPos, minionAt));
            }

        return new(championFort, km.Fortify, km.Culling, km.CritMulti, km.Iir);
    }

    sealed class VigilFortification { public double Until; }
    static readonly RuleTable<GolemState.Golem, VigilFortification> VigilFortifications = new();

    // The Vigil is a timed grant at the hit, not an aura that follows the attacker.
    static void FortifyVigilAlliesLocked(Player player, int seconds, double now)
    {
        var origin = player.Walk.Position(now);
        void FortifyMinions(Player owner, double at)
        {
            foreach (var minion in owner.Golems.All.Values.Concat(owner.Summons.Fighters.Values)
                .Concat(owner.Reservations.Fighters.Values))
            {
                if (minion.Monster.Dead || Dist(origin, minion.Monster.Walk.Position(at)) > GuardianShareRadius) continue;
                var buff = VigilFortifications.GetOrCreateValue(minion);
                buff.Until = Math.Max(buff.Until, at + seconds);
            }
        }
        FortifyMinions(player, now);
        if (HumanPartyMembers(player) is not { } party) return;
        var area = player.Area;
        foreach (var peer in party)
        {
            if (!IsAlliedAreaPeer(player, peer) || peer.PlayerLife == 0) continue;
            int epoch = peer.IncomingHitEpoch;
            ProjectilesFor(player).Enqueue(async () =>
            {
                using (ProjectileMutation(peer, advance: false))
                {
                    if (!CurrentGameWork || !ReferenceEquals(peer.Area, area) || !IsAlliedAreaPeer(player, peer)
                        || peer.PlayerLife == 0 || peer.IncomingHitEpoch != epoch) return;
                    double at = AreaTime(peer);
                    FortifyMinions(peer, at);
                    if (Dist(origin, peer.Walk.Position(at)) > GuardianShareRadius) return;
                    var stats = CharacterPlayerStats(peer);
                    if (!FortificationOf(peer).GrantFromAlly(at, seconds, stats.GetValueOrDefault)) return;
                    EnsureFortificationPools(peer);
                    AfterFortificationGainLocked(peer, stats);
                }
                await SendFortification(peer);
            });
        }
    }

    public static int MinionFortificationStacksLocked(Player player, GolemState.Golem? golem, (int X, int Y) minionAt, double now)
    {
        if (golem is not null && VigilFortifications.TryGetValue(golem, out var buff) && now < buff.Until)
            return FortificationState.BaseMaximum;
        var ally = MinionAllyFortificationLocked(player, golem, minionAt, now);
        int kingmaker = Math.Min(FortificationState.BaseMaximum, ally.KingmakerFortify);
        return Math.Max(kingmaker, ally.ChampionFortification);
    }

    public static int MinionDoubleDamageChanceLocked(Player player, GolemState.Golem g, bool minionFullLife, double now)
    {
        int total = g.Monster.Effects[Stat.MinionChanceToDealDoubleDamagePct];
        int perFort = GolemStat(g.Player, Stat.MinionChanceToDealDoubleDamagePctPerFortification);
        if (perFort > 0)
            total += EvaluateFortificationLocked(player, now, g.Player).Value.Current * perFort;
        return Math.Clamp(total, 0, 100);
    }

    public static IReadOnlyDictionary<uint, int>? WithStrikeFortifySkillStat(IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, bool strike, bool cleave = false)
    {
        if (!(strike && GolemStat(playerStats, Stat.StrikeSkillsFortifyOnHit) != 0
                || cleave && GolemStat(playerStats, Stat.CleaveFortifyOnHit) != 0)
            || (skillStats is not null && GolemStat(skillStats, FortificationSession.OnMeleeHit) != 0))
            return skillStats;
        var copy = skillStats is not null ? new Dictionary<uint, int>(skillStats) : new Dictionary<uint, int>();
        copy[FortificationSession.OnMeleeHit] = 1;
        return copy;
    }

    public static void AfterFortificationGainLocked(Player player, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        int loseChance = 0;
        if (Stat.LoseAnEnduranceChargeOnFortifyGainPctChance is uint key)
            loseChance = (playerStats ?? player.StatSourcesCache?.Sources)?.GetValueOrDefault(key) ?? 0;
        if (loseChance > 0 && RandomRolls.Chance(loseChance, 100, AreaRng(player)))
            ChargesOf(player).Spend(ChargeType.Endurance);
    }

    static bool FortificationPresentationDirtyLocked(Player player, FortificationSession session, double now)
    {
        var value = EvaluateFortificationLocked(player, now).Value;
        var state = PresentedPermanent.GetOrCreateValue(session);
        return state.Current != value.Current || state.Maximum != value.Maximum || state.HasExpiry != value.LatestExpiry.HasValue;
    }

    static void MarkFortificationPresentedLocked(Player player, FortificationSession session, double now)
    {
        var value = EvaluateFortificationLocked(player, now).Value;
        var state = PresentedPermanent.GetOrCreateValue(session);
        state.Current = value.Current;
        state.Maximum = value.Maximum;
        state.HasExpiry = value.LatestExpiry.HasValue;
    }
}
