using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using System.Text.Json;

namespace GameServer.Modules.Atlas;

public static partial class AtlasAnomalies
{
    const string CourtSpinner = "Metadata/Terrain/EndGame/MapAtlasEncounter_VaalUniqueSacrifice/Objects/VaalUniqueSacrificeFloorSpinner";
    const string CourtMarker = "Metadata/Terrain/EndGame/MapAtlasEncounter_VaalUniqueSacrifice/Objects/ChestMarker";
    const string BenchKey = "Atlas/anomalyBench";
    const byte CourtUi = 0x65, LakeUi = 0x43, LakeRules = 158;
    sealed record Fixture(uint Id, int X, int Y, string Type);

    static void RegisterAnomalyBenches(string owner)
    {
        GameEvents.AreaGenerated.Add(owner, PlaceAnomalyBench);
        GameEvents.AreaRuleset.Add(owner, p => p.Layout.Id switch
        {
            ReflectingMistArea => (LakeRules, null),
            VaalSacrificeArea => (PerandusRules, null), // WorldAreas.Ruleset = RandomAtlasContentMiscRules
            _ => null,
        });
        GameEvents.Packet(0x290).Add(owner, OfferToChaos);
        GameEvents.Packet(InstanceRulesets.ActionId).Add(owner, ReflectAtLake);
        GameEvents.InventoryPick.Add(owner, (p, pick) => pick.InventoryId == LakeInventory && p.Layout.Id == ReflectingMistArea
            ? ChooseReflection(p, pick.ItemId, quick: false) : Task.FromResult(false));
        GameEvents.Packet(0xfe).Add(owner, QuickReflection);
        GameEvents.Packet(InstanceBench.CloseId).Add(owner, (p, bytes) =>
            InstanceBench.ReadClose(bytes).UiKind is CourtUi or LakeUi && p.Layout.Id is VaalSacrificeArea or ReflectingMistArea
                ? CloseAnomalyBench(p) : Task.FromResult(false));
        GameEvents.PlayerLeaving.Add(owner, (p, _) => CloseAnomalyBench(p, leaving: true));
        GameEvents.PlayerDied.Add(owner, (p, _) => CloseAnomalyBench(p));
    }

    // Area objects and instance content survive a module reload. A guest may generate the area first.
    static async Task PlaceAnomalyBench(Player p)
    {
        if (p.Layout.Id is not (VaalSacrificeArea or ReflectingMistArea) || p.Layout.Level?.RoomObjects is not { } room
            || RunAnomalyLqf(p) is not int flag || FindByLqf(flag)?.AreaId != p.Layout.Id) return;
        bool court = p.Layout.Id == VaalSacrificeArea;
        if (p.Instance.ContentState.ContainsKey(BenchKey)) return;
        if (room.FirstOrDefault(o => o.Type == (court ? VaalSacrificeDevicePath : ReflectingMistPath)) is not { } bench) return;
        var pieces = new List<PlacedTileObject> { bench };
        if (court)
        {
            // ChestMarker is server-only. Its corresponding floor spinner is the interactive trove.
            var markers = room.Where(o => o.Type == CourtMarker).Select(o => (o.X, o.Y)).ToHashSet();
            pieces.AddRange(room.Where(o => o.Type == CourtSpinner && markers.Remove((o.X, o.Y))));
            if (markers.Count != 0 || pieces.Count == 1) return;
        }
        List<Fixture> placed = [];
        foreach (var o in pieces)
        {
            if (QuestObjectTypes.Find(o.Type) is not { } info || !QuestObject.CanSerialize(info.Components, true)
                || LoadStateMachine(o.Type) is not { } sm) return;
            var obj = new QuestObject(o.X, o.Y, info.Components, o.Rotation, float.IsFinite(o.Z) ? o.Z : null, info.AnimatedModel)
            {
                StateMachine = sm, InteractionFlags = 1, Scale = o.Scale, Flipped = o.Flip,
            };
            uint id = p.TakeObjectId();
            if (!await SendWorldCreate(p, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(o.Type), obj.Blob()),
                $"0x02bb {o.Type.Split('/')[^1]} 0x{id:x} at ({o.X},{o.Y})", wake: true)) return;
            placed.Add(new(id, o.X, o.Y, o.Type));
        }
        p.Instance.ContentState[BenchKey] = JsonSerializer.Serialize(placed);
    }

    static Fixture[] Fixtures(Player p) => p.Instance.ContentState.TryGetValue(BenchKey, out var saved)
        ? JsonSerializer.Deserialize<Fixture[]>(saved) ?? [] : [];

    static Task UpdateFixture(Player p, Fixture at, string state, int value)
    {
        var info = QuestObjectTypes.Find(at.Type)!;
        byte index = checked((byte)info.Components.ToList().IndexOf("StateMachine"));
        var sm = LoadStateMachine(at.Type)!.Set(state, value);
        return SendWorldRecord(p, at.Id, InstanceEntities.StateMachineUpdate(at.Id, index, sm),
            $"0x02bc {at.Type.Split('/')[^1]} 0x{at.Id:x} {state}={value}");
    }

    static bool CanUseBench(Player p) => !p.Closed && !p.LeavingArea && p.PendingTransfer is null
        && p.PlayerLife > 0 && OwnsAnomalyRun(p) && GameEvents.AllowsLoot(p);

    // A failed inventory save must leave the same reflection pair or altar available for retry.
    static InventoryItem? SpendBench(InstanceState instance, Func<InventoryItem?> exchange) =>
        Saves.Atomically<InventoryItem?>(() =>
        {
            if (!instance.SetState(BenchKey)) return null;
            Saves.Db.OnRollback(() => instance.ClearState(BenchKey));
            var item = exchange();
            if (item is null) instance.ClearState(BenchKey);
            return item;
        });

    static bool AtBench(Player p, Fixture at) => p.ModuleWindow == BenchKey && CanUseBench(p)
        && PlayerWalk.InWalkUpRange(p.Walk.Position(AreaTime(p)), (at.X, at.Y), QuestObjectTypes.Find(at.Type)!.Size);

    static async Task<bool> UseAnomalyBench(Player p, uint id, double requestedAt)
    {
        if (Fixtures(p).FirstOrDefault(o => o.Id == id) is not { } at) return false;
        var instance = p.Instance;
        if (!CanUseBench(p) || !await WorldOf(p).WalkUpTo(at.X, at.Y, QuestObjectTypes.Find(at.Type)!.Size, requestedAt)
            || instance != p.Instance || !CanUseBench(p)) return true;
        if (at.Type == CourtSpinner)
        {
            await OpenChaosTrove(p, at);
            return true;
        }
        if (instance.HasState(BenchKey)) return true;
        var here = p.Walk.Position(AreaTime(p));
        p.ModuleWindow = BenchKey;
        p.ModuleWindowAnchor = (BenchKey, here.X, here.Y);
        if (at.Type == VaalSacrificeDevicePath)
            await Send(p, InstanceWaypoints.OpenUi(CourtUi, id, ChaosBenchRow), "0x007b Sacrifice to Chaos");
        else await ShowReflection(p);
        return true;
    }

    static async Task<bool> CloseAnomalyBench(Player p, bool leaving = false)
    {
        if (p.Layout.Id is not (VaalSacrificeArea or ReflectingMistArea) || p.Instance is null) return false;
        if (p.ModuleWindow == BenchKey)
        {
            p.ModuleWindow = null;
            p.ModuleWindowAnchor = null;
        }
        if (p.Instance.ClearState(LakeInventoryKey(p)) && !leaving)
            await Send(p, InstanceInventories.RemoveInventory(LakeInventory), "0x00c1 close Reflection");
        return true;
    }
}
