using System.Buffers.Binary;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Abyss;

static class AbyssPinnacle
{
    const string Arena = "AbyssLeagueBoss3";
    const string Boss = "Metadata/Monsters/AbyssTwoLeague/AbyssPinnacleBoss";
    const string SkullPath = "Metadata/Terrain/Leagues/AbyssTwo/PinnacleBossSkullObject";
    const string Started = "Abyss.ZorathResurrected";
    const string EyesKey = "Abyss.ZorathEyes";
    const string Receptacle = "AbyssPinnacleActivationSkull";
    const ushort ReceptacleTask = 0x1567;
    public const ushort ObjectTaskAction = 0x02c4;
    const string EyePrefix = "Metadata/Items/MapFragments/AbyssPinnacleKey";
    static readonly uint SkullType = InstanceEntities.ObjectTypeHash(SkullPath);
    static readonly Dictionary<string, string> EyeSlots = new(StringComparer.Ordinal)
    {
        [EyePrefix + "Murderous"] = "murderous_eye",
        [EyePrefix + "Hypnotic"] = "hypnotic_eye",
        [EyePrefix + "Searching"] = "searching_eye",
        [EyePrefix + "Ghastly"] = "ghastly_eye",
    };

    sealed class Skull
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<uint, (string State, byte Row, uint Id, uint TypeHash)> Eyes = [];
        public Player? PlacingPlayer;
        public uint Id;
        public int X, Y, Reach;
        public byte StateComponent;
        public StateMachineData? States;
    }

    sealed record SavedEye(uint Slot, string State, byte Row, uint Id, uint TypeHash);

    static readonly RuleTable<GameArea, Skull> Skulls = new();

    public static async Task Entered(Player player)
    {
        if (player.Layout.Id != Arena || player.Instance is not { } instance) return;
        var area = player.Area;
        var skull = Skulls.GetOrCreateValue(area);
        await skull.Gate.WaitAsync();
        try
        {
            if (!Current(player, area) || skull.Id != 0 && area.Objects.Has(skull.Id)) return;
            var point = player.Layout.Level?.RoomObjects.FirstOrDefault(p => p.Type == SkullPath);
            var type = ObjectTypes.All().FirstOrDefault(t => t.Type == SkullPath);
            if (point is null || type.Type is null
                || ObjectTypes.StateMachine(type.Row, ObjectTypes.SharedStates()) is not { } states) return;
            var components = ObjectTypes.Components(type.Row);
            int component = components.ToList().IndexOf("StateMachine");
            if (component < 0 || !QuestObject.CanSerialize(components, haveStateMachine: true)) return;
            skull.X = point.X;
            skull.Y = point.Y;
            skull.Reach = Math.Max(1, StationaryCollision.Resolve(SkullPath).Size);
            skull.StateComponent = (byte)component;
            skull.States = states;
            bool started = instance.ContentState.ContainsKey(Started) || instance.ContentState.ContainsKey(AbyssBloodline.DefeatKey)
                || area.Monsters.Values.Any(m => m.Variety?.Id == Boss);
            if (started)
            {
                instance.ContentState.TryAdd(Started, "1");
                skull.Eyes.Clear();
                instance.ContentState.TryRemove(EyesKey, out _);
            }
            else LoadEyes(instance, skull);
            // GraphicalItemReceptacle task factory reads its native record ID as a WStr32 (0x141feb3c0).
            byte[] taskData = new BlobWriter().WStr32(Receptacle).ToArray();
            var obj = new QuestObject(skull.X, skull.Y, components, point.Rotation, point.Z)
            {
                StateMachine = SkullStates(skull, occupied: started, hide: started),
                Tasks = started ? [] : [(ReceptacleTask, taskData)],
            };
            uint existing = area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == SkullType).Id;
            if (existing != 0)
            {
                skull.Id = existing;
                if (!started)
                    await SendWorldRecord(player, existing, InstanceEntities.AddTask(existing, ReceptacleTask, taskData),
                        "Zorath's skull receptacle");
                else
                    await SendWorldRecord(player, existing, InstanceEntities.RemoveTask(existing, ReceptacleTask),
                        "Zorath's skull receptacle closed");
                await Sync(player, skull, started);
                return;
            }
            if (started) skull.Eyes.Clear();
            uint id = player.TakeObjectId();
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, SkullType, obj.Blob()),
                    "Zorath's skull", wake: true, awaitBirth: false)) return;
            skull.Id = id;
        }
        finally { skull.Gate.Release(); }
    }

    static void LoadEyes(InstanceState instance, Skull skull)
    {
        skull.Eyes.Clear();
        if (!instance.ContentState.TryGetValue(EyesKey, out var text)) return;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedEye[]>(text);
            if (saved is null) return;
            foreach (var eye in saved)
                if (eye.Slot < EyeSlots.Count && EyeSlots.Values.Contains(eye.State))
                    skull.Eyes[eye.Slot] = (eye.State, eye.Row, eye.Id, eye.TypeHash);
        }
        catch (JsonException) { }
    }

    static void SaveEyes(InstanceState instance, Skull skull)
    {
        if (skull.Eyes.Count == 0)
        {
            instance.ContentState.TryRemove(EyesKey, out _);
            return;
        }
        instance.ContentState[EyesKey] = JsonSerializer.Serialize(
            skull.Eyes.Select(pair => new SavedEye(pair.Key, pair.Value.State, pair.Value.Row, pair.Value.Id, pair.Value.TypeHash)).ToArray());
    }

    static async Task<Skull?> EnsureSkull(Player player, GameArea area)
    {
        if (Skulls.TryGetValue(area, out var skull) && skull.Id != 0 && area.Objects.Has(skull.Id) && skull.States is not null)
            return skull;
        await Entered(player);
        return Skulls.TryGetValue(area, out skull) && skull.Id != 0 && area.Objects.Has(skull.Id) && skull.States is not null
            ? skull : null;
    }

    internal static bool Current(Player player, GameArea area) =>
        ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea;

    static StateMachineData SkullStates(Skull skull, bool occupied, bool hide)
    {
        var states = skull.States!;
        foreach (string slot in EyeSlots.Values)
            states = states.Set(slot, occupied || skull.Eyes.Values.Any(eye => eye.State == slot) ? 1 : 0);
        return states.Set("eyes_socketed", occupied || skull.Eyes.Count == EyeSlots.Count ? 1 : 0)
            .Set("hide", hide ? 1 : 0);
    }

    static Task Sync(Player player, Skull skull, bool started = false) =>
        SendWorldRecord(player, skull.Id,
            InstanceEntities.StateMachineUpdate(skull.Id, skull.StateComponent, SkullStates(skull, started, started)),
            "Zorath's skull state");

    internal static bool IsOwner(Player player) => MapRunOf(player)?.Owner is not { Length: > 0 } owner
        || string.Equals(owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    static bool AtSkull(Player player, Skull skull) =>
        PlayerWalk.InWalkUpRange(player.Walk.Position(AreaTime(player)), (skull.X, skull.Y), skull.Reach);

    static bool EyesLive(PlayerInventories items, Skull skull)
    {
        foreach (var eye in skull.Eyes.Values)
            if (items.Items(eye.Row).FirstOrDefault(i => i.Id == eye.Id) is not { } item
                || item.Item.Stolen || items.IsOffered(eye.Id) || item.Item.TypeHash != eye.TypeHash)
                return false;
        return true;
    }

    public static async Task<bool> OnTask(Player player, byte[] bytes)
    {
        if (player.Layout.Id != Arena || bytes.Length < 11
            || BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(6)) != ReceptacleTask) return false;
        var area = player.Area;
        var skull = await EnsureSkull(player, area);
        if (skull is null || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != skull.Id) return false;

        if (BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(8)) != bytes.Length - 10
            || !IsOwner(player) || !Current(player, area) || player.PlayerLife <= 0 || !AtSkull(player, skull)
            || player.Instance is not { } instance || instance.ContentState.ContainsKey(Started)) return true;
        if (bytes[10] == 3 && bytes.Length == 12)
        {
            await Resurrect(player, area, skull);
            return true;
        }
        if (bytes[10] != 1 || bytes.Length != 23) return true;

        // The client writes the item ID, Inventories.dat row and slot, in that order (0x140c5b350, 0x141726890).
        uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(11));
        uint inventory = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(15));
        uint slot = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(19));
        if (slot >= EyeSlots.Count) return true;

        await skull.Gate.WaitAsync();
        try
        {
            if (!Current(player, area) || player.PlayerLife <= 0 || instance.ContentState.ContainsKey(Started)
                || !area.Objects.Has(skull.Id) || !AtSkull(player, skull)) return true;
            var items = ItemsOf(player);
            if (skull.PlacingPlayer is null) skull.PlacingPlayer = player;
            else if (skull.PlacingPlayer != player)
            {
                skull.Eyes.Clear();
                skull.PlacingPlayer = player;
            }
            if (itemId == 0)
            {
                if (!skull.Eyes.Remove(slot)) return true;
                SaveEyes(instance, skull);
                await Sync(player, skull);
                return true;
            }
            if (!EyesLive(items, skull))
            {
                Console.WriteLine($"[abyss] {player.Connection.Remote} <= Zorath skull eye refused: socketed item no longer in inventory");
                return true;
            }
            if (inventory is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory)) return true;
            byte row = (byte)inventory;
            if (items.Items(row).FirstOrDefault(i => i.Id == itemId) is not { } item || item.Item.Stolen || items.IsOffered(itemId)
                || ItemsFor(player).ByHash(item.Item.TypeHash) is not { } type
                || !EyeSlots.TryGetValue(type.Id, out string? state)
                || skull.Eyes.Any(pair => pair.Key != slot && pair.Value.State == state)) return true;
            skull.Eyes[slot] = (state, row, itemId, item.Item.TypeHash);
            SaveEyes(instance, skull);
            await Sync(player, skull);
        }
        finally { skull.Gate.Release(); }
        return true;
    }

    public static async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        var area = player.Area;
        if (player.Layout.Id != Arena) return false;
        var skull = await EnsureSkull(player, area);
        if (skull is null || skull.Id != use.TargetId) return false;
        if (!IsOwner(player) || player.PlayerLife <= 0 || !Current(player, area) ||
            !TryBeginObjectWalk(player, requestedAt, skull.X, skull.Y, skull.Reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, skull.X, skull.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: skull.Id), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        return true;
    }

    static async Task Resurrect(Player player, GameArea area, Skull skull)
    {
        if (player.Instance is not { } instance) return;
        await skull.Gate.WaitAsync();
        try
        {
            if (!Current(player, area) || player.PlayerLife <= 0 || !area.Objects.Has(skull.Id) || !AtSkull(player, skull)
                || skull.PlacingPlayer is not null && skull.PlacingPlayer != player
                || skull.Eyes.Count != EyeSlots.Count || instance.ContentState.ContainsKey(Started)
                || Monsters.Find(Boss) is not { Supported: true } boss) return;
            var items = ItemsOf(player);
            if (!EyesLive(items, skull))
            {
                Console.WriteLine($"[abyss] {player.Connection.Remote} <= Zorath resurrection refused: eye no longer in inventory");
                return;
            }
            var eyes = skull.Eyes.Values.Select(eye => (eye.Row, eye.Id, eye.TypeHash)).ToArray();
            var originals = skull.Eyes.Values.Select(eye => (eye.Row, Item: items.Items(eye.Row).First(i => i.Id == eye.Id))).ToArray();
            IReadOnlyList<(byte Row, uint Id, InventoryItem? Left)>? paid = null;
            bool Admit()
            {
                paid = items.ConsumeOneEach(eyes);
                return paid is not null;
            }

            byte level = (byte)Math.Clamp(MapRunOf(player)?.Area.Level ?? ServerLevels.AreaLevel(Arena), 1, 100);
            var at = player.LaterFormPoints.TryGetValue(Boss, out var bossPoint) ? bossPoint : player.Layout.Near((skull.X, skull.Y));
            uint id = await SpawnMonster(player, boss, level, MonsterRarity.Unique, at.X, at.Y, alone: false,
                unrisen: false, owned: (_, _) => { }, ownedCurrent: () => Current(player, area),
                ownedAdmission: Admit, instanceOwned: true, bulk: true,
                shape: monster => monster with
                {
                    StateMachine = monster.StateMachine?.Set("boss_life_bar", 1).Set("emerge", 1)
                        .Set("murderous_eye", 1).Set("hypnotic_eye", 1).Set("searching_eye", 1).Set("ghastly_eye", 1),
                });
            if (id == 0 || paid is null)
            {
                if (paid is not null) RestoreEyes(items, paid, originals);
                else Console.WriteLine($"[abyss] {player.Connection.Remote} <= Zorath resurrection refused: eye items changed");
                return;
            }
            instance.ContentState[Started] = "1";
            skull.Eyes.Clear();
            skull.PlacingPlayer = null;
            SaveEyes(instance, skull);
            foreach (var row in paid.GroupBy(change => change.Row))
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row.Key), items.NextRevision(row.Key),
                    row.Select(change => change.Id).ToArray(), row.Select(change => change.Left).OfType<InventoryItem>().ToArray()),
                    "Zorath's eyes consumed");
            await Sync(player, skull, started: true);
            await SendWorldRecord(player, skull.Id, InstanceEntities.RemoveTask(skull.Id, ReceptacleTask),
                "Zorath's skull receptacle closed");
        }
        finally { skull.Gate.Release(); }
    }

    // The client was never sent the consumption update on a failed spawn, so restoring the same item ids/amounts
    // server-side keeps both sides identical without any extra inventory packet.
    static void RestoreEyes(PlayerInventories items,
        IReadOnlyList<(byte Row, uint Id, InventoryItem? Left)> paid,
        IReadOnlyList<(byte Row, InventoryItem Item)> originals)
    {
        foreach (var original in originals)
        {
            var paidEntry = paid.FirstOrDefault(change => change.Row == original.Row && change.Id == original.Item.Id);
            if (paidEntry.Left is not null)
                items.Change(original.Row, original.Item.Id, _ => original.Item.Item);
            else
                items.Put(original.Row, original.Item);
        }
    }

}
