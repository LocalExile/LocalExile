using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Atlas;

/// <summary>
/// Reliquary Vaults (Voidborn, Ancient, Timeworn, Vaal, and all 10 Uber Pinnacle Reliquaries), each opened by its
/// corresponding Reliquary Key through MapDeviceRecipes: no monsters, one Relic Vault chest
/// (<c>Metadata/Chests/Legacy/ForgottenReliquary*</c>) holding a foil unique. Voidborn Reliquary draws from world.db's
/// weighted <c>voidborn_reliquary_outcomes</c> table (ilvl 75, RelicItemEffectVariations 1–6); Ancient, Timeworn, Vaal
/// (corrupted Ruby foil), and the 10 Uber Boss Reliquaries (ilvl 87, Celestial foils 7–12) draw from their themed pools.
/// </summary>
public static class VoidbornReliquary
{
    public const string AreaId = "ClassicTreasury_Cosmic";
    const string ChestPath = "Metadata/Chests/Legacy/ForgottenReliquaryCosmic";
    const byte ItemLevel = 75;

    sealed record Outcome(string Reward, byte Foil, double Weight);

    sealed record VaultSpec(
        string AreaId,
        string ChestPath,
        byte ItemLevel,
        byte[] Foils,
        bool Corrupted,
        bool UseVoidbornTable,
        string[] Pool);

    static readonly Dictionary<string, VaultSpec> Vaults = new VaultSpec[]
    {
        new(AreaId, ChestPath, ItemLevel, [1, 2, 3, 4, 5, 6], false, true, []),
        new("3_ClassicTreasury", "Metadata/Chests/Legacy/ForgottenReliquary", 75, [2, 6], false, false,
        [
            "Kaom's Heart", "Shavronne's Wrappings", "Soul Taker", "Aegis Aurora", "Brinerot Whalers",
            "The Bringer of Rain", "Cloak of Defiance", "The Covenant", "Dream Fragments", "Eye of Chayula",
            "Facebreaker", "Goldwyrm", "Headhunter", "Kintsugi", "Lightning Coil", "Lioneye's Glare",
            "Maligaro's Virtuosity", "Meginord's Girdle", "Mjölner", "Perandus Blazon", "Prism Guardian",
            "Quill Rain", "Rainbowstride", "Reach of the Council", "Rumi's Concoction", "Saffell's Frame",
            "The Searing Touch", "Silverbranch", "Tabula Rasa", "Taste of Hate", "The Anvil",
            "Thunderfist", "Vessel of Vinktar", "Void Battery", "Voll's Devotion", "Windripper",
        ]),
        new("ClassicTreasury_2", "Metadata/Chests/Legacy/ForgottenReliquary2", 75, [2, 1, 6], false, false,
        [
            "Headhunter", "Mageblood", "The Squire", "Badge of the Brotherhood", "Berek's Respite",
            "Xoph's Blood", "Presence of Chayula", "Shadows and Dust", "Unnatural Instinct",
            "Inspired Learning", "Farrul's Fur", "Craiceann's Carapace", "Rigwald's Quills",
            "Rigwald's Savagery", "Voll's Devotion", "Perseverance", "Yoke of Suffering",
            "Aul's Uprising", "Crown of the Tyrant", "Bubonic Trail", "Tombfist",
            "Darkness Enthroned", "Lightpoacher", "Shroud of the Lightless", "The Surrender",
            "The Pandemonius", "The Halcyon", "Uul-Netol's Vow", "Megalomaniac", "Voices",
            "Cinderswallow Urn", "Paradoxica", "Dialla's Malefaction", "Kalandra's Touch",
            "Original Sin", "Svalinn", "Ralakesh's Impatience", "Defiance of Destiny",
        ]),
        new("ClassicTreasury_Vaal", "Metadata/Chests/Legacy/ForgottenReliquaryVaal", 75, [3], true, false,
        [
            "Atziri's Acuity", "Atziri's Disfavour", "Atziri's Promise", "Atziri's Reflection",
            "Atziri's Rule", "Atziri's Splendour", "Atziri's Step", "Doryani's Catalyst",
            "Doryani's Invitation", "Doryani's Fist", "Doryani's Prototype", "The Vertex",
            "Pledge of Hands", "Triumvirate Authority", "Apep's Slumber", "Apep's Supremacy",
            "Architect's Hand", "Slavedriver's Hand", "Mask of the Spirit Drinker", "Mask of the Stitched Demon",
            "Shadowstitch", "Soul Catcher", "Soul Ripper", "Zerphi's Heart", "String of Servitude",
            "Story of the Vaal", "Fate of the Vaal", "Coward's Chains", "Coward's Legacy",
            "Dance of the Offered", "Omeyocan", "Sacrificial Heart", "The Adorned", "Vaal Caress",
        ]),
        new("UberVenariusVault", "Metadata/Chests/Legacy/ForgottenReliquaryVenarius", 87, [9], false, false,
        [
            "Bottled Faith", "Garb of the Ephemeral", "Nebulis", "Offering to the Serpent",
            "Rational Doctrine", "Mask of the Tribunal", "Circle of Ambition", "Circle of Anguish",
            "Circle of Fear", "Circle of Guilt", "Circle of Nostalgia", "Circle of Regret",
            "Perepiteia", "Storm's Gift",
        ]),
        new("UberEaterOfWorldsVault", "Metadata/Chests/Legacy/ForgottenReliquaryEaterOfWorlds", 87, [11], false, false,
        [
            "Ashes of the Stars", "Curio of Consumption", "Forbidden Flesh", "Inextricable Fate",
            "Melding of the Flesh", "Nimis", "Ravenous Passion", "The Gluttonous Tide",
        ]),
        new("UberMavenVault", "Metadata/Chests/Legacy/ForgottenReliquaryMaven", 87, [12], false, false,
        [
            "Arn's Anguish", "Doppelgänger Guise", "Echoforge", "Grace of the Goddess",
            "Graven's Secret", "Impossible Escape", "Legacy of Fury", "Olesya's Delight",
            "Progenesis", "Viridi's Veil",
        ]),
        new("UberSearingExarchVault", "Metadata/Chests/Legacy/ForgottenReliquarySearingExarch", 87, [8], false, false,
        [
            "Annihilation's Approach", "Crystallised Omniscience", "Curio of Absorption",
            "Dawnbreaker", "Dawnstrider", "Dissolution of the Flesh", "Forbidden Flame",
            "The Annihilating Light", "The Celestial Brace",
        ]),
        new("UberSirusVault", "Metadata/Chests/Legacy/ForgottenReliquarySirus", 87, [8], false, false,
        [
            "Crown of the Inward Eye", "Hands of the High Templar", "Oriath's End",
            "The Burden of Truth", "The Saviour", "The Tempest Rising", "Thread of Hope",
        ]),
        new("UberShaperVault", "Metadata/Chests/Legacy/ForgottenReliquaryShaper", 87, [10], false, false,
        [
            "Dying Sun", "Echoes of Creation", "Entropic Devastation", "Shaper's Touch",
            "Solstice Vigil", "Starforge", "Sublime Vision", "The Tides of Time", "Voidwalker",
        ]),
        new("UberUberElderVault", "Metadata/Chests/Legacy/ForgottenReliquaryUberElder", 87, [9], false, false,
        [
            "Call of the Void", "Disintegrator", "Impresence", "Indigon",
            "Mark of the Elder", "Mark of the Shaper", "Sublime Vision",
            "The Eternity Shroud", "Voidfletcher", "Voidforge", "Watcher's Eye",
        ]),
        new("UberNeglectVault", "Metadata/Chests/Legacy/ForgottenReliquaryNeglect", 87, [11], false, false,
        [
            "Coiling Whisper", "Enmity's Embrace", "Servant of Decay", "Starcaller",
            "The Unseen Hue", "Whispers of Infinity",
        ]),
        new("UberBenevolenceVault_", "Metadata/Chests/Legacy/ForgottenReliquaryBenevolence", 87, [10], false, false,
        [
            "Bonemeld", "Bound By Destiny", "The Dark Monarch", "The Hallowed Monarch",
            "Wine of the Prophet",
        ]),
        new("UberIgnoranceVault", "Metadata/Chests/Legacy/ForgottenReliquaryIgnorance", 87, [12], false, false,
        [
            "Betrayal's Sting", "Legacy of the Rose", "Venarius' Astrolabe",
        ]),
    }.ToDictionary(v => v.AreaId, StringComparer.Ordinal);

    static IReadOnlyList<Outcome> _outcomes = [];

    /// <summary>The chest's unique name, Words "Voidborn Chest" (row 915, Text2): over the Chests row's "Relic Vault"
    /// it shows the unique nameplate, and the client adds its own FlavourText line (ChestForgottenReliquaryCosmic).</summary>
    static uint? _nameWord;

    sealed class ChestState
    {
        public uint Id;
        public int X, Y;
        public bool Opened;
        public required VaultSpec Vault;
    }
    static readonly RuleTable<object, ChestState> Chests = new();

    public static void LoadData()
    {
        _nameWord = ClientTables.TableOrEmpty("Words").Where(r => r.Text("Text2") == "Voidborn Chest")
            .Select(r => (uint?)r.UInt("HASH32")).FirstOrDefault();
        if (GameData.Store is not { } store) return;
        _outcomes = [.. store.LoadRows("voidborn_reliquary_outcomes", "reward, foil").Select(r => new Outcome(
            (string)r["reward"]!, (byte)Convert.ToInt64(r["foil"]), Convert.ToDouble(r["weight"])))];
    }

    internal static void ClearTables() => Chests.Clear();

    public static void Register(string owner)
    {
        GameEvents.AreaGenerated.Add(owner, PlaceChest);
        GameEvents.ObjectUse.Add(owner, OpenChest);
    }

    static async Task PlaceChest(Player player)
    {
        if (!Vaults.TryGetValue(player.Layout.Id, out var vault) || player.Instance is not { } instance || Chests.TryGetValue(instance, out _)) return;
        string chestPath = vault.ChestPath;
        if (QuestObjectTypes.Find(chestPath) is not { } info || !QuestObject.CanSerialize(info.Components))
        {
            chestPath = ChestPath;
            if (QuestObjectTypes.Find(chestPath) is not { } fallback || !QuestObject.CanSerialize(fallback.Components))
            {
                Console.WriteLine($"[reliquary] {player.Connection.Remote} no {vault.ChestPath} object type: the reliquary stays empty");
                return;
            }
            info = fallback;
        }
        // The room's own chest placement when the level data has one; else, as the vault stands in the area, at its far
        // end: the open cell farthest (by walk) from the arrival and its portal.
        var placed = ServerLevels.For(player.Layout.Id, player.Seed)?.RoomObjects
            .FirstOrDefault(o => o.Type.StartsWith("Metadata/Chests/Legacy/ForgottenReliquary", StringComparison.Ordinal));
        var (x, y) = placed is { } o ? player.Layout.Near((o.X, o.Y))
            : FarthestOpenCell(player.Layout) ?? player.Layout.Near((player.Layout.SpawnX + 20, player.Layout.SpawnY));
        var chest = new ChestState { Id = player.TakeObjectId(), X = x, Y = y, Vault = vault with { ChestPath = chestPath } };
        Chests.AddOrUpdate(instance, chest);
        await SendChest(player, info, chest, "placed");
        Console.WriteLine($"[reliquary] {player.Connection.Remote} {vault.AreaId}: Relic Vault 0x{chest.Id:x} ({chestPath}) at ({x}, {y})"
            + (placed is null ? " (the far end from the arrival)" : " (room placement)"));
    }

    /// <summary>The walkable cell with room around it (clearance 3) the longest walk from the arrival: a flood fill over
    /// the area's walkable cells. Null when the layout has no walk data.</summary>
    static (int X, int Y)? FarthestOpenCell(AreaLayout layout)
    {
        int w = layout.GridW, h = layout.GridH;
        if (w <= 0 || h <= 0 || !layout.WalkableFor(layout.SpawnX, layout.SpawnY, 0)) return null;
        var distance = new int[w * h];
        Array.Fill(distance, -1);
        var queue = new Queue<(int X, int Y)>();
        distance[layout.SpawnY * w + layout.SpawnX] = 0;
        queue.Enqueue((layout.SpawnX, layout.SpawnY));
        (int X, int Y)? best = null;
        int bestDistance = -1;
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            int d = distance[cy * w + cx];
            if (d > bestDistance && layout.WalkableFor(cx, cy, 3)) (best, bestDistance) = ((cx, cy), d);
            foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                if (nx >= 0 && ny >= 0 && nx < w && ny < h && distance[ny * w + nx] < 0 && layout.WalkableFor(nx, ny, 0))
                {
                    distance[ny * w + nx] = d + 1;
                    queue.Enqueue((nx, ny));
                }
        }
        return best;
    }

    static Task<bool> SendChest(Player player, QuestObjectTypes.Info info, ChestState chest, string what)
    {
        bool isVoidborn = chest.Vault.UseVoidbornTable;
        var obj = new QuestObject(chest.X, chest.Y, info.Components, Opened: chest.Opened)
        {
            Model = info.AnimatedModel,
            Rarity = (byte)ItemRarity.Unique,
            NameWords = isVoidborn && _nameWord is uint word ? [word] : [],
        };
        return SendWorldCreate(player, chest.Id,
            () => InstanceEntities.CreateObject(chest.Id, InstanceEntities.ObjectTypeHash(chest.Vault.ChestPath), obj.Blob()),
            $"0x02bb {chest.Vault.AreaId} Relic Vault 0x{chest.Id:x} {what} at ({chest.X}, {chest.Y})", wake: true);
    }

    const int ChestReach = 4;

    static async Task<bool> OpenChest(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || !Chests.TryGetValue(instance, out var chest) || use.TargetId != chest.Id) return false;
        if (chest.Opened) return true;
        if (!TryBeginObjectWalk(player, requestedAt, chest.X, chest.Y, ChestReach, out var walk)) return true;
        var (action, now, _, _, arrive) = walk;
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || !GameServer.Core.World.PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (chest.X, chest.Y), ChestReach))
            return true;
        uint oldId;
        lock (chest)
        {
            if (chest.Opened) return true;
            chest.Opened = true;
            // A Chest has no update reader: the opened one is a new object (CampaignChests.Open).
            oldId = chest.Id;
            chest.Id = player.TakeObjectId();
        }
        var targetInstance = player.Instance;
        var targetArea = player.Area;
        await SendWorldRecord(player, oldId, InstanceProtocol.AnimationUpdate(oldId, 0, 0, 1),
            $"0x02bc {chest.Vault.AreaId} Relic Vault 0x{oldId:x} opens");
        await AreaDelay(player, 0.8);
        bool stillHere = CurrentGameWork && !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Instance, targetInstance) && ReferenceEquals(player.Area, targetArea);
        if (stillHere)
        {
            await SendWorldRemoval(player, oldId, null);
            if (QuestObjectTypes.Find(chest.Vault.ChestPath) is { } info)
                await SendChest(player, info, chest, "opened");
        }
        if (!ReferenceEquals(player.Instance, targetInstance)) return true;
        var random = AreaRng(player);
        if (RollReward(player, chest.Vault, random) is not var (rewardName, foil, item))
        {
            Console.WriteLine($"[reliquary] {player.Connection.Remote} {chest.Vault.AreaId} Relic Vault opened: no reward ({_outcomes.Count} outcomes in world.db)");
            if (stillHere) await PlayerOf(player).Tell("The Relic Vault is empty: no matching unique could be created.");
            return true;
        }
        var at = player.Layout.Near((chest.X + 1, chest.Y + 1));
        var ground = new WorldItemObject(at.X, at.Y, item);
        uint id = targetInstance.Ground.Add(ground, player);
        if (stillHere)
            await SendGroundItem(player, id, ground, $"{chest.Vault.AreaId} reward {rewardName} (foil {foil})", justDropped: true);
        Console.WriteLine($"[reliquary] {player.Connection.Remote} {chest.Vault.AreaId} Relic Vault opened: {rewardName} (foil {foil}) at ({at.X}, {at.Y})");
        return true;
    }

    static (string Name, byte Foil, Item Item)? RollReward(Player player, VaultSpec vault, Random random)
    {
        if (vault.UseVoidbornTable)
        {
            for (int attempt = 0; attempt < 8; attempt++)
                if (RollVoidborn(random) is { } outcome && Create(player, outcome.Reward, outcome.Foil, vault.ItemLevel, vault.Corrupted, random) is { } item)
                    return (outcome.Reward, outcome.Foil, item);
            return null;
        }
        if (vault.Pool.Length > 0)
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                string name = vault.Pool[random.Next(vault.Pool.Length)];
                byte foil = vault.Foils.Length > 0 ? vault.Foils[random.Next(vault.Foils.Length)] : (byte)2;
                if (Create(player, name, foil, vault.ItemLevel, vault.Corrupted, random) is { } item)
                    return (name, foil, item);
            }
        }
        if (RollVoidborn(random) is { } fallback)
        {
            byte foil = vault.Foils.Length > 0 ? vault.Foils[random.Next(vault.Foils.Length)] : fallback.Foil;
            if (Create(player, fallback.Reward, foil, vault.ItemLevel, vault.Corrupted, random) is { } item)
                return (fallback.Reward, foil, item);
        }
        return null;
    }

    static Outcome? RollVoidborn(Random random)
    {
        double total = _outcomes.Sum(o => o.Weight);
        if (total <= 0) return null;
        double pick = random.NextDouble() * total;
        foreach (var outcome in _outcomes)
            if ((pick -= outcome.Weight) < 0) return outcome;
        return _outcomes[^1];
    }

    /// <summary>The outcome's unique (a unique map by its name when it is one), foil, at the vault's item level.</summary>
    static Item? Create(Player player, string reward, byte foil, byte itemLevel, bool corrupted, Random random)
    {
        var item = FoilRewards.Create(player, reward, random);
        return item is null ? null : item with { RelicStyle = foil, ItemLevel = itemLevel, Corrupted = corrupted || item.Corrupted };
    }
}
