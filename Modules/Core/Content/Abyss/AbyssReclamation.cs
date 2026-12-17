using System.Buffers.Binary;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Abyss;

static class AbyssReclamation
{
    const string Arena = "AbyssLeagueBoss3";
    const string Rooms = "Metadata/Terrain/Leagues/Abyss/Rooms_Boss3/";
    const string Jump = "Metadata/MiscellaneousObjects/LeagueAbyssTwo/AreaTransition_AbyssPit";
    const string Return = "Metadata/MiscellaneousObjects/AreaTransition_Animate";
    const string Skull = "Metadata/Terrain/Leagues/AbyssTwo/PinnacleBossPitSkullObject";
    const string Head = "Metadata/Terrain/Leagues/AbyssTwo/PinnacleBossPitSkullFX";
    const ushort TaskId = 0x6830;
    const byte Input = PlayerInventories.AbyssExchangeInput, Output = PlayerInventories.AbyssExchangeOutput;
    // GraphicalItemExchangeSlot[0..3] and ItemConditions[4..7].
    static readonly uint[] Words = [590219494, 1183396727, 1900449238, 627151828];
    static readonly string[] Components = ["Positioned", "StateMachine", "BaseEvents", "Animated", "InteractionAction"];
    static readonly byte[] TaskData = new BlobWriter().WStr32("AbyssPinnacleExchangeSkull").U16(0).U8(0).U8(0).ToArray();
    // The client .ot files define these shared state names; naming them lets StateMachineData.Set mark the
    // overridden flag (0x02) the client keeps instead of treating the state as client-controlled.
    static readonly StateMachineData ExchangeStates = new([0, 0, 0, 0, 0, 0], 0,
        ["murderous_eye", "hypnotic_eye", "searching_eye", "ghastly_eye", "eyes_socketed", "hide"]);
    static readonly StateMachineData HeadStates = new([0], 0, ["animate"]);
    static readonly RuleTable<GameArea, Pit> Pits = new();

    sealed class Pit
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public uint SkullId, HeadId, DownId, UpId;
        public bool Ready;
        public (int X, int Y) SkullAt, DownAt, UpAt, UpperPad, LowerPad;
    }

    public static async Task Entered(Player player)
    {
        if (player.Layout.Id != Arena || !player.Instance.ContentState.ContainsKey(AbyssBloodline.DefeatKey)
            || player.Layout.Level is not { } level) return;
        var area = player.Area;
        var pit = Pits.GetOrCreateValue(area);
        await pit.Gate.WaitAsync();
        try
        {
            if (!AbyssPinnacle.Current(player, area) || pit.Ready && pit.SkullId != 0 && area.Objects.Has(pit.SkullId)) return;
            pit.Ready = false;
            var skull = level.RoomObjects.FirstOrDefault(p => p.Type == Skull);
            var head = level.RoomObjects.FirstOrDefault(p => p.Type == Head);
            var down = level.RoomObjects.FirstOrDefault(p => p.Type == Jump);
            if (skull is null || down is null || Pad("boss.arm") is not { } upper || Pad("post_boss.arm") is not { } lower) return;
            var up = level.RoomObjects.FirstOrDefault(p => p.Type == Return && p.SourceRoom == skull.SourceRoom);
            if (up is null) return;
            pit.UpperPad = player.Layout.Near(upper);
            pit.LowerPad = player.Layout.Near(lower);
            pit.SkullAt = (skull.X, skull.Y);
            pit.DownAt = (down.X, down.Y);
            pit.UpAt = (up.X, up.Y);

            var exchange = new QuestObject(skull.X, skull.Y, Components, skull.Rotation, skull.Z)
            {
                StateMachine = ExchangeStates,
                Tasks = [(TaskId, TaskData)],
            };
            // The arena layout publishes both teleports before the fight. They are not dynamic world objects.
            pit.DownId = player.Layout.AreaTransitions.FirstOrDefault(t =>
                t.Transition.GridX == down.X && t.Transition.GridY == down.Y).Id;
            pit.UpId = player.Layout.AreaTransitions.FirstOrDefault(t =>
                t.Transition.GridX == up.X && t.Transition.GridY == up.Y).Id;
            if (pit.DownId == 0 || pit.UpId == 0) return;
            if (head is not null)
            {
                pit.HeadId = await Create(ExistingOrNew(Head), Head, new QuestObject(head.X, head.Y, Components, head.Rotation, head.Z)
                    { StateMachine = HeadStates }.Blob());
                if (pit.HeadId == 0) return;
            }
            uint skullId = ExistingOrNew(Skull);
            if (area.Objects.Has(skullId))
            {
                pit.SkullId = skullId;
                await SendWorldRecord(player, skullId, InstanceEntities.AddTask(skullId, TaskId, TaskData), "Zorath's Reclamation");
            }
            else
            {
                pit.SkullId = await Create(skullId, Skull, exchange.Blob());
                if (pit.SkullId == 0) return;
            }
            pit.Ready = true;

            (int X, int Y)? Pad(string file)
            {
                var room = level.Records.SelectMany(r => r.Rooms).FirstOrDefault(r =>
                    r.Room.Path.Equals(Rooms + file, StringComparison.OrdinalIgnoreCase));
                var point = room?.Room.Points.FirstOrDefault(p => p.Name == "telepad");
                if (room is null || point is null) return null;
                var (x, y, _) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                return (x, y);
            }

            uint ExistingOrNew(string type)
            {
                uint existing = area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == InstanceEntities.ObjectTypeHash(type)).Id;
                return existing == 0 ? player.TakeObjectId() : existing;
            }

            async Task<uint> Create(uint id, string type, byte[] blob)
            {
                if (area.Objects.Has(id)) return id;
                return await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
                    type, wake: true, awaitBirth: false) ? id : 0;
            }
        }
        finally { pit.Gate.Release(); }
    }

    static bool Available(Player player, GameArea area, Pit pit) =>
        AbyssPinnacle.Current(player, area) && player.PlayerLife > 0 && AbyssPinnacle.IsOwner(player)
        && area.Objects.Has(pit.SkullId)
        && PlayerWalk.InReach(player.Walk.Position(AreaTime(player)), pit.SkullAt, 1, player.Layout.Walkable);

    static async Task<Pit?> EnsurePit(Player player, GameArea area)
    {
        if (Pits.TryGetValue(area, out var pit) && pit.Ready && pit.SkullId != 0 && area.Objects.Has(pit.SkullId))
            return pit;
        await Entered(player);
        return Pits.TryGetValue(area, out pit) && pit.Ready && pit.SkullId != 0 && area.Objects.Has(pit.SkullId)
            ? pit : null;
    }

    static int Slot(Item item) => item.Rarity == ItemRarity.Unique && item.NameWords.Count == 1
        ? Array.IndexOf(Words, item.NameWords[0]) : -1;

    public static string? Refusal(InventoryPlacement placement) => placement.Row switch
    {
        Output => "Zorath's Reclamation result",
        Input when !Pits.TryGetValue(placement.Player.Area, out var pit)
            || !Available(placement.Player, placement.Player.Area, pit)
            || Slot(placement.Item) != placement.X || placement.Y != 0 => "Zorath's matching jewel slot",
        _ => null,
    };

    public static async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != Arena || use.TargetId == 0) return false;
        var area = player.Area;
        var pit = await EnsurePit(player, area);
        if (pit is null) return false;
        bool down = use.TargetId == pit.DownId, up = use.TargetId == pit.UpId, skull = use.TargetId == pit.SkullId;
        if (!down && !up && !skull) return false;
        if (!AbyssPinnacle.Current(player, area) || player.PlayerLife <= 0) return true;
        if (skull && !area.Objects.Has(pit.SkullId)) return false;
        var at = down ? pit.DownAt : up ? pit.UpAt : pit.SkullAt;
        int reach = down || up ? 3 : 1;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, reach, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        bool Current() => PlayerActionCurrent(player, action) && AbyssPinnacle.Current(player, area) && player.PlayerLife > 0;
        if (!use.Started)
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null, still: Current);
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!Current()) return true;
        if ((down || up) && PlayerWalk.InReach(stop, at, reach, player.Layout.Walkable, search: 48))
            await FadeTeleportPlayer(player, down ? pit.LowerPad : pit.UpperPad, down ? "Zorath's pit" : "Zorath's arena", Current);
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: Current);
        return true;
    }

    public static async Task<bool> OnTask(Player player, byte[] bytes)
    {
        if (bytes.Length < 11 || BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(6)) != TaskId) return false;
        var area = player.Area;
        var pit = await EnsurePit(player, area);
        if (pit is null || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(2)) != pit.SkullId) return false;
        if (BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(8)) != bytes.Length - 10 || !Available(player, area, pit)) return true;

        await pit.Gate.WaitAsync();
        try
        {
            if (!Available(player, area, pit)) return true;
            var items = ItemsOf(player);
            switch (bytes[10])
            {
                case 1 when bytes.Length == 19:
                    uint nativeRow = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(11));
                    uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(15));
                    if (nativeRow is not (PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory or PlayerInventories.Cursor)) break;
                    byte row = (byte)nativeRow;
                    if (items.Items(row).FirstOrDefault(i => i.Id == itemId) is not { } item) break;
                    int slot = Slot(item.Item);
                    if (slot < 0 || items.MoveToEmptyInput(row, item, Input, (byte)slot) is not { } moved) break;
                    await Change(player, items, row, [item.Id], []);
                    await Change(player, items, Input, [], [moved]);
                    break;
                case 2 when bytes.Length == 11:
                    var inputs = items.Items(Input).OrderBy(i => i.X).ToArray();
                    if (inputs.Length != Words.Length || inputs.Where((item, x) => item.X != x || item.Y != 0 || Slot(item.Item) != x).Any()
                        || items.Items(Output).Count != 0
                        || UniquesFor(player).Create("Reclaimed Malevolence", AreaRng(player)) is not { Mods.Count: > 0 } result
                        || !items.TryExchangeSet(Input, inputs, Output, result with { Identified = true }, out var reward) || reward is null) break;
                    await Change(player, items, Input, inputs.Select(i => i.Id).ToArray(), []);
                    await Change(player, items, Output, [], [reward]);
                    if (pit.HeadId != 0)
                        await SendWorldRecord(player, pit.HeadId,
                            InstanceEntities.StateMachineUpdate(pit.HeadId, 1, HeadStates.Set("animate", 1)),
                            "Zorath's Reclamation effect");
                    break;
            }
        }
        finally { pit.Gate.Release(); }
        return true;
    }

    static Task Change(Player player, PlayerInventories items, byte row, uint[] removed, InventoryItem[] added) =>
        Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), removed, added),
            "Zorath's Reclamation inventory");
}
