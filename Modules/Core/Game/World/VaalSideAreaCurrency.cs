using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

public static partial class VaalSideAreas
{
    // The layout is cached across runs. Only the parent instance owns an entrance's roll.
    sealed record Roll(ItemRarity Rarity, bool Corrupted, ItemMod[] Mods)
    {
        public uint NameWord { get; init; }

        public byte[] Properties()
        {
            var w = new BlobWriter();
            MagicProperties.Write(w, (byte)Rarity, true, Mods, nameWords: NameWord == 0 ? null : [NameWord]);
            return w.U8((byte)(Corrupted ? 1 : 0)).ToArray();
        }
    }

    static string RollKey(AreaTransitionObject gate) => $"VaalSideArea.mods.{gate.GridX}.{gate.GridY}";

    static bool Entrance(AreaTransitionObject gate) =>
        gate.Kind == 2 && AreaTransitionCatalog.IsVaalSideArea(gate.DestinationHash16);

    static bool CanModify(Player p) =>
        MapModsOf(p)?.Get(Stat.MapVaalSideAreasAreNormalAndCanBeModified) > 0
        && string.Equals(MapOwnerOf(p), CharacterName(p), StringComparison.OrdinalIgnoreCase);

    static bool Entered(InstanceState instance, AreaTransitionObject gate) =>
        instance.ContentState.ContainsKey(EntranceSaveKey(gate.GridX, gate.GridY))
        || Entrances.TryGetValue(instance, out var state) && state.Instances.ContainsKey((gate.GridX, gate.GridY));

    public static byte[] TransitionBlob(Player player, AreaTransitionObject gate)
    {
        if (!Entrance(gate) || player.Instance is not { } instance) return gate.Blob();
        var roll = GateRoll(player, gate, SideLevel(player));
        bool allowCurrency = !roll.Corrupted && roll.Rarity != ItemRarity.Unique
            && CanModify(player) && !Entered(instance, gate);
        return gate.Blob(roll.Properties(), allowCurrency);
    }

    static int SideLevel(Player player)
    {
        int level = Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run
            ? run.Area.Level : ServerLevels.PlayedLevel(player.Layout.Id, player.Seed), 1, 100);
        return MapDevices.IsMapArea(player.Layout.Hash) || AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)
            ? level : Math.Min(68, level + 1);
    }

    static Roll GateRoll(Player p, AreaTransitionObject gate, int level)
    {
        var raw = p.Instance.ContentState.GetOrAdd(RollKey(gate), _ =>
        {
            var rng = new Random(HashCode.Combine(p.Seed, gate.GridX, gate.GridY, 0x5641414c));
            var catalog = ItemsFor(p).Mods;
            var parent = MapModsOf(p);
            if (IsChain(gate))
            {
                // A continuation inherits the upgrade but rerolls its own random affixes.
                ItemMod[] keep = parent?.Get(Stat.MapVaalVesselGivesMortalFragment) > 0
                    && catalog.ById("UpgradedVaalSideArea") is { } upgrade ? [upgrade.Roll(ModSection.Implicit, rng)] : [];
                if (Unique(catalog, keep, Nightmare, level, rng) is { } next) return JsonSerializer.Serialize(next);
            }
            return JsonSerializer.Serialize(Initial(catalog, parent, level, rng));
        });
        return JsonSerializer.Deserialize<Roll>(raw)!;
    }

    static Roll Initial(ModCatalog catalog, MapMods? parent, int level, Random rng)
    {
        var mods = new List<ItemMod>();
        if (parent?.Get(Stat.MapUpgradeVaalSideAreaChancePct) is int chance and > 0 && rng.Next(100) < chance
            && catalog.ById("UpgradedVaalSideArea") is { } upgrade)
            mods.Add(upgrade.Roll(ModSection.Implicit, rng));
        if (parent?.Get(Stat.MapVaalSideAreasAreNormalAndCanBeModified) > 0)
            return new(ItemRarity.Normal, false, [.. mods]);
        var result = Add(catalog, mods, ItemRarity.Magic, 2, level, rng, natural: true);
        return new(result.Count == mods.Count ? ItemRarity.Normal : ItemRarity.Magic, true, [.. result]);
    }

    static MapMods Compose(ModCatalog catalog, MapMods? parent, Roll roll)
    {
        var inherited = new Dictionary<uint, int>();
        if (parent != null)
            foreach (uint stat in new[] { Stat.MapVaalSideAreaBossMaximumLifePlusPctFinal, Stat.MapVaalSideAreaBossDamagePlusPctFinal,
                Stat.MapVaalSideAreaVaalVesselPctChanceToDuplicateRewards })
                if (parent.Get(stat) is int value and not 0) inherited[stat] = value;
        var total = new Dictionary<uint, int>(inherited);
        var explicitMods = new List<IReadOnlyDictionary<uint, int>>();
        var kinds = new List<int>();
        foreach (var item in roll.Mods)
        {
            if (catalog.ByHash(item.Hash) is not { } mod) continue;
            var stats = inherited;
            if (item.Section == ModSection.Explicit)
            {
                stats = new();
                explicitMods.Add(stats);
                kinds.Add(mod.GenerationType);
            }
            for (int i = 0; i < mod.Stats.Count && i < item.Values.Count; i++)
            {
                uint id = mod.Stats[i].Id;
                stats[id] = stats.GetValueOrDefault(id) + item.Values[i];
                total[id] = total.GetValueOrDefault(id) + item.Values[i];
            }
        }
        return new MapMods(total)
        {
            Corrupted = roll.Corrupted, MapRarity = roll.Rarity, Implicit = inherited,
            ExplicitMods = explicitMods, ExplicitModKinds = kinds,
        };
    }

    static List<ItemMod> Add(ModCatalog catalog, IReadOnlyList<ItemMod> current, ItemRarity rarity, int count, int level, Random rng, bool natural = false)
    {
        var result = current.ToList();
        var choices = new List<(ModCatalog.Mod Mod, int Weight)>();
        foreach (var m in catalog.All)
        {
            if (m.Domain != SideAreaModDomain || m.GenerationType is not (1 or 2) || m.Stats.Count == 0 || m.Level > level) continue;
            int weight = m.SpawnWeights.FirstOrDefault(w => w.Tag == SideAreaModTag).Weight;
            if (weight > 0) choices.Add((m, weight));
        }
        int cap = rarity == ItemRarity.Magic ? 1 : 3;
        int[] used = new int[3];
        void Exclude(ModCatalog.Mod affix)
        {
            if (affix.GenerationType is 1 or 2) used[affix.GenerationType]++;
            choices.RemoveAll(c => used[c.Mod.GenerationType] >= cap || c.Mod.Hash == affix.Hash
                || c.Mod.Families.Any(affix.Families.Contains));
        }
        foreach (var item in current)
            if (item.Section == ModSection.Explicit && catalog.ByHash(item.Hash) is { } mod) Exclude(mod);
        // Preserve the ordinary entrance's draw order (prefix, suffix, then values).
        var chosen = new List<ModCatalog.Mod>(count);
        for (int i = 0; i < count && choices.Count > 0; i++)
        {
            var eligible = natural ? choices.Where(c => c.Mod.GenerationType == i + 1).ToList() : choices;
            if (eligible.Count == 0) continue;
            var pool = eligible.Where(c => level <= c.Mod.MaxLevel).ToList();
            if (pool.Count == 0) pool = eligible;
            int draw = rng.Next(pool.Sum(c => c.Weight));
            foreach (var (mod, weight) in pool)
            {
                if ((draw -= weight) >= 0) continue;
                chosen.Add(mod);
                break;
            }
            Exclude(chosen[^1]);
        }
        foreach (var mod in chosen) result.Add(mod.Roll(ModSection.Explicit, rng));
        return result;
    }

    static Roll? Change(ModCatalog catalog, Roll old, string? orb, int level, Random rng)
    {
        if (old.Corrupted || old.Rarity == ItemRarity.Unique) return null;
        var keep = old.Mods.Where(m => m.Section != ModSection.Explicit).ToArray();
        var affixes = old.Mods.Where(m => m.Section == ModSection.Explicit).ToList();
        Roll? More(ItemRarity rarity, bool fresh)
        {
            var start = fresh ? keep : old.Mods;
            int count = !fresh ? 1 : rarity == ItemRarity.Magic ? rng.Next(1, 3) : rng.Next(4, 7);
            var mods = Add(catalog, start, rarity, count, level, rng);
            return mods.Count == start.Length ? null : new(rarity, false, [.. mods]);
        }
        switch (orb)
        {
            case CurrencyEffects.OrbOfTransmutation when old.Rarity == ItemRarity.Normal:
            case CurrencyEffects.OrbOfAlteration when old.Rarity == ItemRarity.Magic:
                return More(ItemRarity.Magic, true);
            case CurrencyEffects.OrbOfAlchemy when old.Rarity == ItemRarity.Normal:
            case CurrencyEffects.ChaosOrb when old.Rarity == ItemRarity.Rare:
                return More(ItemRarity.Rare, true);
            case CurrencyEffects.RegalOrb when old.Rarity == ItemRarity.Magic:
            case CurrencyEffects.ExaltedOrb when old.Rarity == ItemRarity.Rare:
                return More(ItemRarity.Rare, false);
            case CurrencyEffects.OrbOfAugmentation when old.Rarity == ItemRarity.Magic:
                return More(ItemRarity.Magic, false);
            case CurrencyEffects.OrbOfAnnulment when affixes.Count > 0:
                affixes.RemoveAt(rng.Next(affixes.Count));
                return old with { Mods = [.. keep, .. affixes] };
            case CurrencyEffects.DivineOrb when affixes.Count > 0:
                if (!affixes.Any(m => catalog.ByHash(m.Hash)?.Stats.Any(s => s.Min != s.Max) == true)) return null;
                return old with { Mods = [.. keep, .. affixes.Select(m => catalog.ByHash(m.Hash)?.Roll(ModSection.Explicit, rng) ?? m)] };
            case CurrencyEffects.OrbOfScouring when old.Rarity != ItemRarity.Normal:
                return new(ItemRarity.Normal, false, keep);
            case CurrencyEffects.VaalOrb:
                return old with { Corrupted = true };
            case CurrencyEffects.OrbOfChance when old.Rarity == ItemRarity.Normal:
                // Use the server's ordinary unique chance and magic/rare split. The client omits area weights.
                if (rng.NextDouble() < OrbOfChanceUnique.ActiveBaseUniqueChance)
                    return Unique(catalog, keep, rng.Next(3) switch
                    {
                        0 => "Grand Dreams", 1 => Nightmare, _ => "Bane of Chaos",
                    }, level, rng);
                return More(rng.Next(100) < 30 ? ItemRarity.Rare : ItemRarity.Magic, true);
            default:
                return null;
        }
    }

    static readonly byte[] CurrencyRows = [PlayerInventories.MainInventory, PlayerInventories.ExpandedInventory, PlayerInventories.Cursor];

    public static Task<bool> UseOrb(Player p, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemOnObjectLength) return Task.FromResult(false);
        var use = InstanceItems.ReadUseItemOnObject(message);
        return Apply(p, use.TargetObjectId, use, null);
    }

    public static Task<bool> RepeatOrb(Player p, byte[] message)
    {
        if (message.Length < InstanceItems.UseItemTypeOnObjectLength) return Task.FromResult(false);
        var use = InstanceItems.ReadUseItemTypeOnObject(message);
        return Apply(p, use.TargetObjectId, null, use.TypeHash);
    }

    static bool Shown(Player p, uint id)
    {
        lock (p.Connection.ShownTransitions) return p.Connection.ShownTransitions.Contains(id);
    }

    static async Task<bool> Apply(Player p, uint id, InstanceItems.UseItemOnObject? use, uint? type)
    {
        var gate = p.Layout.AreaTransitions.FirstOrDefault(t => t.Id == id).Transition;
        if (gate is null || !Entrance(gate)) return false;
        if (p.Instance is not { } instance || p.Closed || p.LeavingArea || p.PlayerLife == 0 || !Shown(p, id)
            || !CanModify(p)
            || !PlayerWalk.InWalkUpRange(p.Walk.Position(AreaTime(p)), (gate.GridX, gate.GridY), 20)) return true;
        // The table can be populated lazily when the first transition is a currency target.
        _ = ResolveTransitionType(gate.Type);
        int index = CachedObjectTypes?.GetValueOrDefault(gate.Type).Components?.ToList().IndexOf("ObjectMagicProperties") ?? -1;
        if (index < 0)
        {
            Console.WriteLine($"[map-content] No ObjectMagicProperties on side area entrance {gate.Type}");
            return true;
        }

        // Serialize payments with the first transfer. No new roll can replace the one a party has entered.
        var state = Entrances.GetOrCreateValue(instance);
        var key = (gate.GridX, gate.GridY);
        var claim = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!state.InFlight.TryAdd(key, claim)) return true;
        try
        {
            if (Entered(instance, gate))
                return true;
            var items = ItemsOf(p);
            var catalog = ItemsFor(p);
            int level = SideLevel(p);

            async Task<bool> UseStack(InventoryItem used, uint inventory, Func<Func<Task>?> pay)
            {
                var currency = catalog.ByHash(used.Item.TypeHash);
                var old = GateRoll(p, gate, level);
                var changed = Change(catalog.Mods, old, currency?.Id, level, AreaRng(p));
                if (changed is null)
                {
                    await Send(p, InstanceChat.ChatLine("Failed to apply item: Invalid target."), "side area currency refused");
                    return true;
                }
                var raw = JsonSerializer.Serialize(changed);
                var update = InstanceEntities.ComponentUpdate(id, (byte)index, changed.Properties());
                if (pay() is not { } notify) return true;
                instance.ContentState[RollKey(gate)] = raw;
                await notify();
                await Send(p, InstanceItems.ItemUsed(used.Item.TypeHash, inventory, used.Id), $"0x0263 {currency?.Name} used on side area");
                foreach (var peer in instance.PlayersExcept(p.Id).Prepend(p))
                    if (!peer.Closed && !peer.LeavingArea && Shown(peer, id))
                        await Private(peer, () => SendWorldRecord(peer, id, update, $"side area 0x{id:x} changed to {changed.Rarity}"));
                return true;
            }

            foreach (byte row in CurrencyRows)
            {
                uint inventory = PlayerInventories.InventoryId(row);
                if (use is { } target ? inventory != target.InventoryId : row == PlayerInventories.Cursor) continue;
                var used = items.Items(row).LastOrDefault(i => !items.IsOffered(i.Id)
                    && (use is { } specific ? i.Id == specific.ItemId : i.Item.TypeHash == type && items.RowOf(i.Id) == row));
                if (used is null) continue;
                return await UseStack(used, inventory, () =>
                {
                    if (items.ConsumeOne(row, used.Id) is not { } taken) return null;
                    return () => Send(p, InstanceItems.InventoryChange(inventory, items.NextRevision(row), [used.Id],
                        taken.Left is { } left ? [left] : []), $"0x00bf inventory {inventory}: {catalog.ByHash(used.Item.TypeHash)?.Name} used");
                });
            }
            if (GameEvents.WorldObjectCurrencySources.Any
                && GameEvents.FindWorldObjectCurrencySource(new(p, id, use?.InventoryId ?? 0, use?.ItemId ?? 0, type ?? 0)) is { } source)
                return await UseStack(source.Stack, source.InventoryId,
                    () => source.Consume($"currency used on Vaal side area entrance 0x{id:x}"));
            return true;
        }
        finally
        {
            state.InFlight.TryRemove(key, out _);
            claim.TrySetResult(0);
        }
    }
}
