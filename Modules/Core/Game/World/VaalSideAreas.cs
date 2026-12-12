using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using static Game;

/// <summary>
/// The Vaal side areas (WorldAreas <c>IsVaalArea</c>): the way in, the way back, corrupted Domain-5 area mods,
/// co-op instance sharing, and the clickable Vaal Vessel reward chest (<c>Metadata/Chests/SideArea/SideAreaChest</c>).
/// A side area has no WorldAreas connection of its own and every one of its rows is AreaLevel 1, so the transfer carries
/// a <see cref="MapDevice.Run"/> with the scaled level (<c>min(68, parentLevel + 1)</c> in campaign, <c>parentLevel</c>
/// from maps), rolled Domain-5 mods (<c>secret_area</c>) unless Lucid Dreams, and <see cref="MapDevice.Run.ReturnTo"/> pointing
/// back to the parent instance and entrance cell.
/// </summary>
public static class VaalSideAreas
{
    public const string VaalVesselType = "Metadata/Chests/SideArea/SideAreaChest";
    const int SideAreaModDomain = 5;
    const string SideAreaModTag = "secret_area";
    const string VaalGemPrefix = "Metadata/Items/Gems/SkillGemVaal";
    const string VaalBreachGemId = "Metadata/Items/Gems/SkillGemVaalPortal";
    static readonly string[] SacrificeLowFragments =
    [
        "Metadata/Items/MapFragments/CurrencyVaalFragment1_2", // Dawn
        "Metadata/Items/MapFragments/CurrencyVaalFragment1_3", // Noon
        "Metadata/Items/MapFragments/CurrencyVaalFragment1_4", // Dusk
    ];
    const string SacrificeMidnightFragment = "Metadata/Items/MapFragments/CurrencyVaalFragment1_1";

    sealed record VesselDef(string Id, string Name, string Model, IReadOnlyList<string> Components, int States);

    sealed class VesselState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint Id;
        public int X, Y;
        public float Rotation;
        public float? Z;
        public bool Placed;
        public bool Shown;
    }

    sealed class EntranceState
    {
        public readonly ConcurrentDictionary<(int X, int Y), ulong> Instances = new();
        public readonly ConcurrentDictionary<(int X, int Y), TaskCompletionSource<ulong>> InFlight = new();
    }

    static readonly RuleTable<InstanceState, VesselState> Vessels = new();
    static readonly RuleTable<InstanceState, EntranceState> Entrances = new();
    static readonly Lock LookupLock = new();
    static VesselDef? CachedVesselDef;
    static bool VesselDefLoaded;
    static Dictionary<string, (IReadOnlyList<string> Components, StateMachineData? StateMachine)>? CachedObjectTypes;

    /// <summary>Refreshes cached Vaal Vessel and transition object-type metadata on game-data load/reload.</summary>
    public static void LoadGameData()
    {
        lock (LookupLock)
        {
            CachedVesselDef = null;
            VesselDefLoaded = false;
            CachedObjectTypes = null;
        }
        if (ClientTables.Has("Chests")) _ = ResolveVesselDef();
        if (ClientTables.Has("ObjectTypes")) _ = ResolveTransitionType(AreaTransitionObject.MetadataPath);
    }

    static string EntranceSaveKey(int x, int y) => $"VaalSideArea.entrance.{x}.{y}";

    static VesselDef? ResolveVesselDef()
    {
        if (VesselDefLoaded) return CachedVesselDef;
        lock (LookupLock)
        {
            if (VesselDefLoaded) return CachedVesselDef;
            VesselDefLoaded = true;
            if (!ClientTables.Has("Chests")) return null;
            var row = ClientTables.Table("Chests")
                .FirstOrDefault(r => string.Equals(r.Text("Id"), VaalVesselType, StringComparison.OrdinalIgnoreCase));
            if (row.Table is null) return null;
            string? inheritsFrom = row.TextOrNull("InheritsFrom");
            var types = ObjectTypes.All().ToDictionary(t => t.Type, t => t.Row, StringComparer.OrdinalIgnoreCase);
            if (!types.TryGetValue(VaalVesselType, out var ot)
                && !(inheritsFrom is { Length: > 0 } parent && types.TryGetValue(parent, out ot)))
                return null;
            var components = ObjectTypes.Components(ot);
            if (!QuestObject.CanSerialize(components, haveStateMachine: false)) return null;
            string model = row.Texts("AOFiles").FirstOrDefault(s => !string.IsNullOrEmpty(s))
                ?? "Metadata/Chests/VaalChests/VaalChest.ao";
            int states = Math.Max(2, ot.IntOrNull("transitionable_num_states") ?? 2);
            string name = row.Text("Name") ?? "Vaal Vessel";
            CachedVesselDef = new(VaalVesselType, name, model, components, states);
            return CachedVesselDef;
        }
    }

    static (string Type, StateMachineData? StateMachine) ResolveTransitionType(string? rawType)
    {
        if (string.IsNullOrEmpty(rawType)) return (AreaTransitionObject.MetadataPath, null);
        var map = CachedObjectTypes;
        if (map is null)
        {
            lock (LookupLock)
            {
                if (CachedObjectTypes is null)
                {
                    var shared = ObjectTypes.SharedStates();
                    CachedObjectTypes = ObjectTypes.All().ToDictionary(
                        t => t.Type,
                        t => (ObjectTypes.Components(t.Row), ObjectTypes.StateMachine(t.Row, shared)),
                        StringComparer.OrdinalIgnoreCase);
                }
                map = CachedObjectTypes;
            }
        }
        if (!map.TryGetValue(rawType, out var info) || !AreaTransitionObject.CanSerialize(info.Components))
            return (AreaTransitionObject.MetadataPath, null);
        StateMachineData? sm = info.Components.Contains("StateMachine")
            ? info.StateMachine ?? new StateMachineData([], 0)
            : null;
        return (rawType, sm);
    }

    static ((int X, int Y) Cell, float Rotation, float? Z) FindVesselSpot(AreaLayout layout)
    {
        if (layout.Level?.RoomObjects is { Count: > 0 } roomObjects)
        {
            var placed = roomObjects.FirstOrDefault(o =>
                string.Equals(o.Type, VaalVesselType, StringComparison.OrdinalIgnoreCase));
            if (placed is not null)
            {
                float? z = !float.IsNaN(placed.Z) ? placed.Z : null;
                return ((placed.X, placed.Y), placed.Rotation, z);
            }
        }
        if (layout.Level?.Records is { Count: > 0 } records)
        {
            var (monsterPoints, _) = AreaPopulation.LayoutRoomPoints(records);
            var bossPoint = monsterPoints.FirstOrDefault(p =>
                p.Name.StartsWith("mapboss", StringComparison.OrdinalIgnoreCase));
            if (bossPoint is not null)
                return (layout.Near((bossPoint.X + 4, bossPoint.Y)), 0f, null);
        }
        return (layout.Near((layout.SpawnX + 10, layout.SpawnY)), 0f, null);
    }

    static async Task EnsureVessel(Player player)
    {
        if (player.Instance is not { } instance || ResolveVesselDef() is not { } def) return;
        var state = Vessels.GetOrCreateValue(instance);
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Placed)
            {
                var (cell, rotation, z) = FindVesselSpot(player.Layout);
                state.X = cell.X;
                state.Y = cell.Y;
                state.Rotation = rotation;
                state.Z = z;
                state.Id = instance.World.TakeObjectId();
                state.Placed = true;
            }
            bool opened = instance.ChestOpened(state.X, state.Y);
            if (!state.Shown)
            {
                var blob = new QuestObject(state.X, state.Y, def.Components, state.Rotation, state.Z, def.Model,
                    TransitionState: (byte)(opened ? def.States : 1), Opened: opened).Blob();
                if (await SendWorldCreate(player, state.Id,
                    () => InstanceEntities.CreateObject(state.Id, InstanceEntities.ObjectTypeHash(def.Id), blob),
                    $"0x02bb Vaal Vessel 0x{state.Id:x} at ({state.X}, {state.Y})", wake: true, awaitBirth: false))
                    state.Shown = true;
            }
            player.SetBlocker(state.Id, state.X, state.Y, 1);
        }
        finally { state.Gate.Release(); }
    }

    /// <summary><see cref="GameEvents.PlayerEntered"/>: spawns the shared Vaal Vessel reward chest and the
    /// player-private way back to the parent instance.</summary>
    public static async Task Entered(Player player)
    {
        if (!AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)) return;
        await EnsureVessel(player);
        if (MapRunOf(player)?.ReturnTo is not { } origin)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Vaal side area {player.Layout.Id}: no origin instance " +
                "(not entered through its entrance), no way back created");
            return;
        }
        var exit = player.Layout.Level?.Exits.FirstOrDefault(e => e.Kind == ExitKind.SideAreaReturn)?.Object;
        (int X, int Y) at = exit is { } placed ? (placed.X, placed.Y) : player.Layout.Near((player.Layout.SpawnX + 6, player.Layout.SpawnY));
        float? height = exit is { } withHeight && !float.IsNaN(withHeight.Z) ? withHeight.Z : null;
        var (resolvedType, sm) = ResolveTransitionType(exit?.Type);
        var gate = new AreaTransitionObject(at.X, at.Y, origin.Area, exit?.Model, Rotation: exit?.Rotation ?? 0, Height: height, Type: resolvedType)
        {
            Kind = 3,
            SourceType = exit?.Type,
            StateMachine = sm,
        };
        uint id = player.TakeObjectId();
        player.AddAreaTransition(id, gate);
        // The entry's own transitions are recorded as shown when they are created (Player.SendPlayer): a gate that is
        // not would be created a second time by the next UpdateShownTransitions.
        lock (player.Connection.ShownTransitions) player.Connection.ShownTransitions.Add(id);
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(gate.Type), gate.Blob()),
                $"0x02bb Vaal side area return 0x{id:x} at ({at.X}, {at.Y}) → {AreaTransitionCatalog.IdOf(origin.Area)}",
                wake: true, awaitBirth: false);
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    static async Task<bool> TryUseVessel(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !Vessels.TryGetValue(instance, out var state)
            || !state.Placed || state.Id != use.TargetId || ResolveVesselDef() is not { } def)
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return true;
        if (instance.ChestOpened(state.X, state.Y))
        {
            int current = player.ActionCount;
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, current));
            return true;
        }
        if (!TryBeginObjectWalk(player, requestedAt, state.X, state.Y, 1, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, state.X, state.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: state.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        await state.Gate.WaitAsync();
        try
        {
            if (state.Id != use.TargetId || !PlayerActionCurrent(player, action)
                || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (state.X, state.Y), 1))
                return true;
            if (!instance.OpenChest(state.X, state.Y)) return true;
            uint oldId = state.Id;
            uint openedId = instance.World.TakeObjectId();
            state.Id = openedId;
            await SendWorldRemoval(player, oldId, null);
            var blob = new QuestObject(state.X, state.Y, def.Components, state.Rotation, state.Z, def.Model,
                TransitionState: (byte)def.States, Opened: true).Blob();
            await SendWorldCreate(player, openedId,
                () => InstanceEntities.CreateObject(openedId, InstanceEntities.ObjectTypeHash(def.Id), blob),
                $"0x02bb Vaal Vessel 0x{openedId:x} opened at ({state.X}, {state.Y})", wake: true, awaitBirth: false);
            foreach (var member in Program.InGame.Keys)
            {
                if (!ReferenceEquals(member.Instance, instance)) continue;
                member.RemoveBlocker(oldId);
                member.SetBlocker(openedId, state.X, state.Y, 1);
            }
            await DropVesselLoot(player, state, def);
            if (def.Components.Contains("Animated"))
                await ChestAnimations.PlayOpen(player, openedId, 0);
        }
        finally
        {
            state.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
                still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    static async Task DropVesselLoot(Player player, VesselState vessel, VesselDef def)
    {
        if (Environment.GetEnvironmentVariable("Game_DROPS") == "0" || !GameEvents.AllowsLoot(player)) return;
        int level = Math.Clamp(MapRunOf(player) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        int charLevel = player.Pools.Level;
        string areaId = player.Layout.Id;
        var rng = AreaRng(player);
        var catalog = ItemsFor(player);
        var drops = DropsFor(player);
        var league = LeagueFor(player);
        var scale = ContainerLoot.Of(player, areaLevel: level, at: (vessel.X, vessel.Y));
        var chestContext = DropContext.Container(areaId: areaId, leagueId: league.Id, hardMode: league.HardMode);

        var allDrops = new List<ItemDrops.Drop>();

        // 1. Vaal Skill Gem (excluding Breach-only Vaal Breach) and/or a Sacrifice or Mortal fragment.
        var vaalGems = catalog.All
            .Where(t => t.Supported && t.Id.StartsWith(VaalGemPrefix, StringComparison.Ordinal)
                && !string.Equals(t.Id, VaalBreachGemId, StringComparison.Ordinal)
                && t.DropLevel <= level)
            .ToArray();
        var fragments = new List<ItemCatalog.BaseType>();
        var mods = MapModsOf(player);
        bool mortal = mods?.Get(Stat.MapVaalVesselGivesMortalFragment) > 0;
        if (mortal)
        {
            for (int i = 1; i <= 4; i++)
                if (catalog.Find($"Metadata/Items/MapFragments/CurrencyVaalFragment2_{i}") is { Supported: true } frag)
                    fragments.Add(frag);
        }
        else if (level >= 36)
        {
            foreach (string fid in SacrificeLowFragments)
                if (catalog.Find(fid) is { Supported: true } frag) fragments.Add(frag);
            if (level >= 60 && catalog.Find(SacrificeMidnightFragment) is { Supported: true } midnight)
                fragments.Add(midnight);
        }
        bool dropGem, dropFrag;
        if (fragments.Count == 0) { dropGem = true; dropFrag = false; }
        else if (level >= 68 || mortal) { dropGem = true; dropFrag = true; }
        else
        {
            int pick = rng.Next(4);
            dropGem = pick is 0 or 1 or 3;
            dropFrag = pick is 2 or 3;
        }
        if (dropGem && vaalGems.Length > 0)
        {
            var gemType = vaalGems[rng.Next(vaalGems.Length)];
            var gem = ItemCatalog.Create(gemType) with { ItemLevel = (byte)level, Corrupted = true };
            allDrops.Add(new(gem, gemType));
        }
        if (dropFrag && fragments.Count > 0)
        {
            var fragType = fragments[rng.Next(fragments.Count)];
            var frag = ItemCatalog.Create(fragType) with { ItemLevel = (byte)level };
            allDrops.Add(new(frag, fragType));
        }

        // 2. Corrupted rare equipment + area loot.
        double chestQty = Math.Max(1.0, scale.Quantity()) * Math.Max(0, league.Rules.ItemDropMultiplier);
        double chestRar = Math.Max(0, league.Rules.EquipmentRarityMultiplier);
        var corruptedItems = new List<ItemDrops.Drop>();
        int rolls = rng.Next(2, 5);
        for (int i = 0; i < rolls; i++)
            corruptedItems.AddRange(drops.Roll(level, MonsterRarity.Rare, rng,
                increasedRarity: scale.IncreasedRarity() + 100, quantityMultiplier: chestQty,
                rarityMultiplier: chestRar, mapTier: 0, mods: MapModsOf(player), areaId: areaId,
                scarabQuantity: 1, characterLevel: charLevel, areaLevel: level, weights: null,
                context: chestContext, equipmentLevelBonus: 0, categoryMultipliers: scale.Categories));
        if (corruptedItems.Count > 0)
        {
            CorruptDrops(player, corruptedItems, 100, rng);
            allDrops.AddRange(corruptedItems);
        }
        if (drops.Gold(level, MonsterRarity.Rare, rng,
            multiplier: league.Rules.GoldMultiplier * SystemSettings.Default.GoldDropMultiplier,
            increasedRarity: scale.IncreasedRarity(), quantityFactor: scale.GoldQuantity) is { } gold)
            allDrops.Add(gold);

        GameEvents.RunChestDrops(player, "vaal_vessel", def.Id, allDrops);
        if (allDrops.Count == 0) return;
        DuplicateVesselRewards(mods, allDrops, rng);
        foreach (var drop in ItemDrops.Stacked(allDrops))
        {
            var at = player.Layout.Near((vessel.X + rng.Next(-4, 5), vessel.Y + rng.Next(-4, 5)));
            var ground = new WorldItemObject(at.X, at.Y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground, $"Vaal Vessel drops {drop.Type.Name}", justDropped: true);
        }
    }

    static void DuplicateVesselRewards(MapMods? mods, List<ItemDrops.Drop> drops, Random rng)
    {
        int chance = mods?.Get(Stat.MapVaalSideAreaVaalVesselPctChanceToDuplicateRewards) ?? 0;
        if (chance > 0 && rng.Next(100) < chance) drops.AddRange(drops);
    }

    internal static MonsterModEffects MonsterEffects(MonsterModEffects effects, MapMods mods, bool boss)
    {
        effects = effects.Plus(Stat.UpgradedVaalSideAreaMonsterDamagePlusPctFinal,
            mods.Get(Stat.MapUpgradedVaalSideAreaMonsterDamagePlusPctFinal));
        if (!boss) return effects;
        return effects.Plus(Stat.VaalSideAreaBossMaximumLifePlusPctFinal, mods.Get(Stat.MapVaalSideAreaBossMaximumLifePlusPctFinal))
            .Plus(Stat.VaalSideAreaBossDamagePlusPctFinal, mods.Get(Stat.MapVaalSideAreaBossDamagePlusPctFinal));
    }

    static MapMods RollSideAreaMods(ModCatalog catalog, MapMods? parent, int level, Random rng)
    {
        // Side areas are off-Atlas. Snapshot the opener's applicable stats once, alongside the area's own roll.
        var inherited = new Dictionary<uint, int>();
        if (parent is not null)
        {
            foreach (uint stat in new[] { Stat.MapVaalSideAreaBossMaximumLifePlusPctFinal, Stat.MapVaalSideAreaBossDamagePlusPctFinal,
                Stat.MapVaalSideAreaVaalVesselPctChanceToDuplicateRewards })
                if (parent.Get(stat) is int value and not 0) inherited[stat] = value;
            if (parent.Get(Stat.MapUpgradeVaalSideAreaChancePct) is int chance and > 0 && rng.Next(100) < chance
                && catalog.ById("UpgradedVaalSideArea") is { } upgrade)
            {
                var rolled = upgrade.Roll(ModSection.Implicit, rng);
                for (int i = 0; i < upgrade.Stats.Count; i++)
                    inherited[upgrade.Stats[i].Id] = rolled.Values[i];
            }
            if (parent.Get(Stat.MapVaalSideAreasAreNormalAndCanBeModified) > 0)
                return new MapMods(inherited) { Implicit = inherited, MapRarity = ItemRarity.Normal };
        }
        var mods = catalog.All;
        static int WeightOf(ModCatalog.Mod m)
        {
            foreach (var (tag, weight) in m.SpawnWeights)
                if (tag == SideAreaModTag) return weight;
            return 0;
        }
        static ModCatalog.Mod? Pick(List<(ModCatalog.Mod Mod, int Weight)> pool, Random rng)
        {
            if (pool.Count == 0) return null;
            int total = 0;
            for (int i = 0; i < pool.Count; i++) total += pool[i].Weight;
            if (total <= 0) return null;
            int roll = rng.Next(total);
            for (int i = 0; i < pool.Count; i++)
                if ((roll -= pool[i].Weight) < 0) return pool[i].Mod;
            return pool[^1].Mod;
        }

        var prefixes = new List<(ModCatalog.Mod Mod, int Weight)>();
        var suffixes = new List<(ModCatalog.Mod Mod, int Weight)>();
        var fallbackPrefixes = new List<(ModCatalog.Mod Mod, int Weight)>();
        var fallbackSuffixes = new List<(ModCatalog.Mod Mod, int Weight)>();
        for (int i = 0; i < mods.Count; i++)
        {
            var m = mods[i];
            if (m.Domain != SideAreaModDomain || m.GenerationType is not (1 or 2) || m.Stats.Count == 0) continue;
            int w = WeightOf(m);
            if (w <= 0) continue;
            bool fitsLevel = m.Level <= level && level <= m.MaxLevel;
            if (m.GenerationType == 1)
            {
                if (fitsLevel) prefixes.Add((m, w));
                else if (m.Level <= level) fallbackPrefixes.Add((m, w));
            }
            else
            {
                if (fitsLevel) suffixes.Add((m, w));
                else if (m.Level <= level) fallbackSuffixes.Add((m, w));
            }
        }

        var chosen = new List<ModCatalog.Mod>(2);
        if (Pick(prefixes.Count > 0 ? prefixes : fallbackPrefixes, rng) is { } prefix) chosen.Add(prefix);
        if (Pick(suffixes.Count > 0 ? suffixes : fallbackSuffixes, rng) is { } suffix) chosen.Add(suffix);
        if (chosen.Count == 0) return new MapMods(inherited) { Implicit = inherited, Corrupted = true };

        var totalStats = new Dictionary<uint, int>(inherited);
        var explicitMods = new List<IReadOnlyDictionary<uint, int>>(chosen.Count);
        var explicitKinds = new List<int>(chosen.Count);
        foreach (var mod in chosen)
        {
            var rolled = mod.Roll(ModSection.Explicit, rng);
            var perMod = new Dictionary<uint, int>();
            for (int i = 0; i < mod.Stats.Count && i < rolled.Values.Count; i++)
            {
                uint statId = mod.Stats[i].Id;
                int val = rolled.Values[i];
                perMod[statId] = perMod.GetValueOrDefault(statId) + val;
                totalStats[statId] = totalStats.GetValueOrDefault(statId) + val;
            }
            explicitMods.Add(perMod);
            explicitKinds.Add(mod.GenerationType);
        }
        return new MapMods(totalStats)
        {
            Corrupted = true,
            MapRarity = ItemRarity.Magic,
            Implicit = inherited,
            ExplicitMods = explicitMods,
            ExplicitModKinds = explicitKinds,
        };
    }

    /// <summary><see cref="GameEvents.ObjectUse"/>: Vaal Vessel opening, entrance of a rolled side area (type 2), and
    /// the way back (type 3). False for every other object and for the Abyssal Depths' own type 2/3 gates.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash)
            && await TryUseVessel(player, use, requestedAt))
            return true;

        var gate = player.Layout.AreaTransitions.FirstOrDefault(t => t.Id == use.TargetId).Transition;
        if (gate is null || gate.Kind is not (2 or 3)) return false;
        bool inSideArea = AreaTransitionCatalog.IsVaalSideArea(player.Layout.Hash);
        // The entrance leads to a side area and stands in an area that is not one; the way back stands in a side area.
        if (gate.Kind == 2 ? !AreaTransitionCatalog.IsVaalSideArea(gate.DestinationHash16) || inSideArea : !inSideArea) return false;
        MapDevice.Origin? origin = gate.Kind == 3 ? MapRunOf(player)?.ReturnTo : null;
        // A way back whose origin is absent is the generic exit's to take.
        if (gate.Kind == 3 && origin is null) return false;
        // The client walks to the gate first; follow it and act once the player is there (a move meanwhile cancels).
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !TryBeginObjectWalk(player, requestedAt, gate.GridX, gate.GridY, 3, out var walk)) return true;
        if (walk.Arrive > walk.Now) await AreaDelay(player, walk.Arrive - walk.Now);
        if (!PlayerActionCurrent(player, walk.Action)) return true;
        if (!GameServer.Core.World.PlayerWalk.InWalkUpRange(walk.Stop, (gate.GridX, gate.GridY), 3))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Vaal side area gate 0x{use.TargetId:x} out of reach from ({walk.Stop.X}, {walk.Stop.Y})");
            return true;
        }
        if (origin is { } back)
        {
            bool gone = back.Instance != 0 && await AreaInstances.Gone(player, back.Area, back.Instance);
            if (!PlayerActionCurrent(player, walk.Action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            PendingTransfer transfer;
            if (!gone)
                transfer = new PendingTransfer(back.Area, back.Instance, false, ArriveAt: (back.X, back.Y));
            else if (MapDevices.IsMapArea(back.Area))
                transfer = ExpiredMapFallbackTransfer(player);
            else
                transfer = new PendingTransfer(back.Area, 0, false, AtSpawn: true);
            await ChangeArea(player, transfer, "Vaal side area return");
            return true;
        }
        // In: share one side-area instance per parent-instance entrance so co-op party members enter together.
        // Scale campaign Vaal side areas to min(68, parentLevel + 1) and map Vaal side areas to the map's level,
        // attaching 1-2 corrupted Domain-5 mods.
        var parentInstance = player.Instance;
        var entranceKey = (gate.GridX, gate.GridY);
        var entranceState = parentInstance is not null ? Entrances.GetOrCreateValue(parentInstance) : null;
        while (true)
        {
            if (!PlayerActionCurrent(player, walk.Action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                return true;
            if (entranceState is not null && entranceState.InFlight.TryGetValue(entranceKey, out var pending))
            {
                await pending.Task;
                continue;
            }
            ulong sharedInstance = 0;
            if (entranceState is not null && parentInstance is not null)
            {
                if (!entranceState.Instances.TryGetValue(entranceKey, out sharedInstance)
                    && parentInstance.ContentState.TryGetValue(EntranceSaveKey(gate.GridX, gate.GridY), out var rawId)
                    && ulong.TryParse(rawId, out var savedId))
                    sharedInstance = savedId;
                if (sharedInstance != 0)
                {
                    if (await AreaInstances.Gone(player, gate.DestinationHash16, sharedInstance))
                    {
                        entranceState.Instances.TryRemove(new KeyValuePair<(int X, int Y), ulong>(entranceKey, sharedInstance));
                        parentInstance.ContentState.TryRemove(new KeyValuePair<string, string>(EntranceSaveKey(gate.GridX, gate.GridY), sharedInstance.ToString()));
                        sharedInstance = 0;
                    }
                    if (!PlayerActionCurrent(player, walk.Action) || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                        return true;
                }
            }
            if (sharedInstance != 0)
            {
                await ChangeArea(player, new PendingTransfer(gate.DestinationHash16, sharedInstance, New: false, AtSpawn: true),
                    "Vaal side area entrance (shared)");
                return true;
            }
            TaskCompletionSource<ulong>? created = null;
            if (entranceState is not null)
            {
                created = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!entranceState.InFlight.TryAdd(entranceKey, created))
                    continue;
            }
            void CompleteInFlight(ulong instanceId)
            {
                if (entranceState is null || created is null) return;
                entranceState.InFlight.TryRemove(new KeyValuePair<(int X, int Y), TaskCompletionSource<ulong>>(entranceKey, created));
                created.TrySetResult(instanceId);
            }
            bool handedToTransfer = false;
            try
            {
                if (entranceState is not null && entranceState.Instances.TryGetValue(entranceKey, out ulong raced) && raced != 0)
                {
                    CompleteInFlight(raced);
                    await ChangeArea(player, new PendingTransfer(gate.DestinationHash16, raced, New: false, AtSpawn: true),
                        "Vaal side area entrance (shared)");
                    return true;
                }
                int parentLevel = Math.Clamp(
                    MapRunOf(player) is { Area.Level: > 0 } parentRun
                        ? parentRun.Area.Level
                        : ServerLevels.PlayedLevel(player.Layout.Id, player.Seed),
                    1, 100);
                int level = MapDevices.IsMapArea(player.Layout.Hash) ? parentLevel : Math.Min(68, parentLevel + 1);
                string sideId = AreaTransitionCatalog.IdOf(gate.DestinationHash16) ?? "";
                var area = new MapDevice.MapArea(gate.DestinationHash16, sideId, AreaTransitionCatalog.NameOf(gate.DestinationHash16) ?? sideId, 0)
                { Level = level };
                var modRng = new Random(HashCode.Combine(player.Seed, gate.GridX, gate.GridY, 0x5641414c));
                var mods = RollSideAreaMods(ItemsFor(player).Mods, MapModsOf(player), level, modRng);
                var run = new MapDevice.Run(MapOwnerOf(player) ?? CharacterName(player), area, mods,
                    ReturnTo: new(player.Layout.Hash, player.InstanceNumber, gate.GridX, gate.GridY)) { Atlas = false };
                var transfer = new PendingTransfer(area.Hash16, 0, New: true, AtSpawn: true)
                {
                    Map = run,
                    Done = response =>
                    {
                        ulong inst = response.Ok ? response.Instance : 0;
                        if (inst != 0 && entranceState is not null && parentInstance is not null)
                        {
                            entranceState.Instances[entranceKey] = inst;
                            parentInstance.ContentState[EntranceSaveKey(gate.GridX, gate.GridY)] = inst.ToString();
                        }
                        CompleteInFlight(inst);
                    },
                };
                if (created is not null)
                    _ = player.Connection.Ended.Task.ContinueWith(_ => CompleteInFlight(0), TaskScheduler.Default);
                handedToTransfer = true;
                await ChangeArea(player, transfer, "Vaal side area entrance");
                return true;
            }
            catch
            {
                CompleteInFlight(0);
                throw;
            }
            finally
            {
                if (!handedToTransfer) CompleteInFlight(0);
            }
        }
    }
}
