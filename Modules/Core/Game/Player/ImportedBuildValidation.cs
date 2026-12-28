using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public static void ValidateImportedBuild(GameServer.Core.Accounts.Character character, CharacterSaves.Save input)
    {
        var save = ImportedProgress.Normalize(input);
        var ordinary = save.Passives ?? [];
        var ascendancy = save.MainAscendancy ?? new();
        byte cls = (byte)character.Class;
        AscendancyRules.Validate(cls, ascendancy);
        if (save.Descendancy is byte desc && desc != 0)
            Descendancies.Validate(desc, save.DescendancyNodes ?? [], AscendancyRules.SpentPoints(cls, ascendancy),
                ascendancy.EarnedPoints, DescendancyCatalog.BonusPoints(desc));
        var savedJewels = save.Inventories.GetValueOrDefault(PlayerInventories.PassiveJewels) ?? [];
        var jewels = savedJewels.Select(p => (p.X, Item: CharacterSaves.FromSaved(p.Item, Items))).ToArray();
        var allocated = ordinary.ToHashSet();
        var descendancyAllocated = (save.DescendancyNodes ?? []).ToHashSet();
        var placedJewels = new List<InventoryItem>();
        var occupiedSlots = new HashSet<int>();
        foreach (var placement in savedJewels)
        {
            var x = placement.X;
            if (placement.Y != 0 || !occupiedSlots.Add(x))
                throw new InvalidDataException($"Imported jewel {placement.Id} occupies a duplicate or invalid passive jewel socket ({placement.X}, {placement.Y}).");
            var item = CharacterSaves.FromSaved(placement.Item, Items);
            if (!item.Identified)
                throw new InvalidDataException($"Imported jewel {placement.Id} is not identified.");
            if (Passives.CharmNodeForSlot(x) is ushort charmNode)
            {
                if (!IsCharm(item))
                    throw new InvalidDataException($"Imported charm slot item {placement.Id} is not a Wildwood charm.");
                if (!allocated.Contains(charmNode) && !descendancyAllocated.Contains(charmNode))
                    throw new InvalidDataException($"Imported charm {placement.Id} is in an unallocated charm socket.");
                continue;
            }
            if (Items.ByHash(item.TypeHash) is not { } type || type.Class is not ("Jewel" or "AbyssJewel"))
                throw new InvalidDataException($"Imported passive jewel {placement.Id} is not a jewel.");
            if (Passives.IsAtlasJewelSlot(x))
                throw new InvalidDataException($"Imported jewel {placement.Id} is in Atlas passive jewel socket {x}, which is not part of a character build import.");
            bool expansion = Passives.ClusterNodeForSlot(x) is not null;
            if (!expansion && (Passives.JewelNodeForSlot(x) is not ushort socket || !allocated.Contains(socket)))
                throw new InvalidDataException($"Imported jewel {placement.Id} is in an unallocated or unknown passive jewel socket.");
            if (expansion && TimelessJewelCatalog.IsTimeless(item, Items))
                throw new InvalidDataException($"Imported timeless jewel {placement.Id} cannot be socketed in a cluster jewel socket.");
            if (TimelessJewelCatalog.IsHistoric(item, Items) && TimelessJewelCatalog.Read(item, Items.Mods) is null)
                throw new InvalidDataException($"Imported timeless jewel {placement.Id} has an invalid seed, version, or conqueror.");
            if (!JewelFitsCell(x, item))
                throw new InvalidDataException($"Imported jewel {placement.Id} does not fit passive jewel socket {x}.");
            if (SocketedJewelLimitRefusal(Items, Uniques, placedJewels, item) is { } limitRefusal)
                throw new InvalidDataException(limitRefusal);
            placedJewels.Add(new InventoryItem(placement.Id, placement.X, placement.Y, item));
        }
        var clusterAllocated = new HashSet<ushort>();
        if (save.ClusterPassives is { Count: > 0 } clusterPassives)
        {
            foreach (ushort node in clusterPassives)
            {
                if (node > MaxClusterNodeId)
                    throw new InvalidDataException(
                        $"Imported cluster passive {node} exceeds max client cluster layout id {MaxClusterNodeId} (PoB synthetic cluster IDs such as 65552+ are not client cluster layout IDs).");
                if (!clusterAllocated.Add(node))
                    throw new InvalidDataException($"Imported build contains duplicate cluster passive {node}.");
            }
        }
        bool ClusterSlotOpenForImport(int cell)
        {
            if (Passives.IsAtlasJewelSlot(cell) || Passives.ClusterNodeForSlot(cell) is null) return false;
            if (!TryClusterHost(Passives, placedJewels, cell, out var holder, out var layout, atlasCatalog: null, Items)) return false;
            int hostCell = holder.X;
            if (Passives.IsAtlasJewelSlot(hostCell)) return false;
            if (Passives.JewelNodeForSlot(hostCell) is ushort treeNode)
            {
                if (!allocated.Contains(treeNode)) return false;
            }
            else if (!ClusterSlotOpenForImport(hostCell))
            {
                return false;
            }
            if (ClusterSize(holder.Item) is not int size || size <= 0) return false;
            if (ClusterSocketCount(holder.Item, Items) <= 0) return false;
            if (layout is not null)
            {
                if (!layout.ChildSockets.TryGetValue(cell, out int offset)) return false;
                return clusterAllocated.Contains((ushort)(layout.Base + offset));
            }
            return Passives.ClusterSlots(hostCell).Contains(cell) && size > Passives.ClusterCellSize(cell);
        }
        foreach (var jewel in placedJewels)
        {
            if (Passives.ClusterNodeForSlot(jewel.X) is not null && !ClusterSlotOpenForImport(jewel.X))
                throw new InvalidDataException(
                    $"Imported jewel {jewel.Id} is in closed cluster jewel socket {jewel.X} (parent cluster socket node is not allocated or host cluster jewel has no open socket).");
        }
        if (clusterAllocated.Count > 0)
        {
            int clusterBudget = 0;
            var openClusterJewels = new List<InventoryItem>();
            foreach (var jewel in placedJewels)
            {
                if (ClusterSize(jewel.Item) is null) continue;
                if (Passives.JewelNodeForSlot(jewel.X) is null && !ClusterSlotOpenForImport(jewel.X)) continue;
                openClusterJewels.Add(jewel);
                clusterBudget += ClusterNodeBudget(jewel.Item, atlasCatalog: null, Items);
            }
            if (clusterAllocated.Count > clusterBudget)
                throw new InvalidDataException(
                    $"Imported build has {clusterAllocated.Count} cluster passive(s), exceeding the {clusterBudget}-node budget of its socketed cluster jewels.");
            bool ClusterNodeExistsForImport(ushort node)
            {
                foreach (var jewel in openClusterJewels)
                {
                    if (ClusterJewelLayout.For(jewel.X, jewel.Item, atlasCatalog: null, Items) is not { } layout
                        || layout.ByOffset.ContainsKey(node - layout.Base))
                        return true;
                }
                return false;
            }
            foreach (ushort node in clusterAllocated)
            {
                if (!ClusterNodeExistsForImport(node))
                    throw new InvalidDataException($"Imported cluster passive {node} does not exist in any imported socketed cluster jewel.");
            }
        }
        var ascendancyDefinition = ascendancy.Selection is { } selection ? Ascendancies.Find(selection) : null;
        var bypass = AllocationBypassNodes(allocated, jewels, Items.Mods, Passives, newlyAllocated: allocated, cls,
            ascendancyDefinition);
        OrdinaryPassives.Validate(cls, ascendancy.Selection?.Family ?? AscendancyFamily.Normal, ordinary, ascendancy.Allocated,
            bypass.Keys.ToHashSet(), bypass);
        var tattoos = save.Tattoos ?? [];
        int limit = Items.Limits.Get("tattoo_total", SystemSettings.Default.TattooTotalLimit);
        if (limit > 0 && tattoos.Values.Count(name => TattooCatalogue.Find(name)?.IsRunegraft != true) > limit)
            throw new InvalidDataException($"The import exceeds the {limit}-tattoo limit.");
        foreach (var (node, name) in tattoos)
        {
            if (Passives.Find(node) is not { } passive || TattooCatalogue.Find(name) is not { } entry)
                throw new InvalidDataException($"Unknown imported passive override '{name}' on {node}.");
            if (!TattooCatalogue.TargetMatches(passive, entry.Target))
                throw new InvalidDataException($"Imported '{name}' replaces {entry.Target}, not {passive.Name}.");
            if (TattooCatalogue.TattooLimitRefusal(tattoos, node, entry, Items.Limits) is { } refusal)
                throw new InvalidDataException(refusal);
            if (!entry.GrantsSkill && !entry.Forbidden && TattooStats.For(name) is null)
                throw new InvalidDataException($"Imported passive override '{name}' has no installed server effect.");
        }
    }
}
