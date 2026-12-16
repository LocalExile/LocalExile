using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

public static partial class MemoryTears
{
    const string MemoryAltarPath = "Metadata/MiscellaneousObjects/Memories_of_Zana/MemoryAltar";

    // Each offered stat already drives map loot through MapModApply, the last one the petals (OriginatorPetals).
    static readonly HashSet<uint> MemoryAltarLootStats =
    [
        Stat.MapItemDropQuantityPlusPct, Stat.MapItemDropRarityPlusPct, Stat.MapDivinationCardDropChancePlusPct,
        Stat.MapScarabDropChancePlusPctFinalFromUberMod, Stat.MapCurrencyDropChancePlusPctFinalFromUberMod,
        Stat.MapMonsterRosePetalQuantityPlusPct,
    ];

    public readonly record struct MemoryAltarReward(byte Step, uint Stat, int Value);
    sealed record AltarMod(uint Hash, uint Stat, int Min, int Max)
    {
        public MemoryAltarReward Roll(byte step, Random rng) => new(step, Stat, rng.Next(Min, Max + 1));
    }

    sealed record MemoryAltar(uint Id, uint LineId, MemoryAltarReward First, MemoryAltarReward Second);
    static readonly RuleTable<InstanceState, MemoryAltar> MemoryAltars = new();
    static AltarMod[] memoryAltarMods = [];

    static void LoadMemoryAltarMods()
    {
        var mods = new List<AltarMod>();
        foreach (var row in ClientTables.TableOrEmpty("Mods"))
        {
            if (row.TextOrNull("Id")?.StartsWith("MemoryAltar", StringComparison.Ordinal) != true
                || row.IntOrNull("StatsKey1") is not int statRow
                || !MemoryAltarLootStats.Contains((uint)statRow + 1)
                || row.UIntOrNull("HASH32") is not uint hash || hash == 0
                || row.IntOrNull("Stat1Min") is not int min || row.IntOrNull("Stat1Max") is not int max || max < min)
                continue;
            mods.Add(new(hash, (uint)statRow + 1, min, max));
        }
        memoryAltarMods = [.. mods];
    }

    static async Task SpawnMemoryAltar(Player player, (int X, int Y) anchor, uint lineId, byte step)
    {
        if (player.Instance is not { } instance || memoryAltarMods.Length < 2) return;
        var rng = global::Game.AreaRng(player);
        int firstIndex = rng.Next(memoryAltarMods.Length);
        int secondIndex = rng.Next(memoryAltarMods.Length - 1);
        if (secondIndex >= firstIndex) secondIndex++;
        var first = memoryAltarMods[firstIndex];
        var second = memoryAltarMods[secondIndex];
        var (x, y) = player.Layout.Near((anchor.X + 5, anchor.Y));
        var altar = new MemoryAltar(player.TakeObjectId(), lineId, first.Roll(step, rng), second.Roll(step, rng));
        MemoryAltars.AddOrUpdate(instance, altar);

        var obj = new PrimordialAltarObject(x, y,
        [
            new(PrimordialAltarObject.Choice1UpsidePrimary, first.Hash, [altar.First.Value]),
            new(PrimordialAltarObject.Choice2UpsidePrimary, second.Hash, [altar.Second.Value]),
        ]);
        await global::Game.SendWorldCreate(player, altar.Id,
            () => InstanceEntities.CreateObject(altar.Id, InstanceEntities.ObjectTypeHash(MemoryAltarPath), obj.Blob()),
            $"0x02bb create Memory Altar 0x{altar.Id:x} at ({x}, {y})", wake: true);
    }

    internal static async Task<bool> SelectMemoryAltar(Player player, InstanceMapDevice.SelectEldritchAltar choice)
    {
        if (player.Instance is not { } instance || !MemoryAltars.TryGetValue(instance, out var altar)
            || altar.Id != choice.AltarEntityId)
            return false;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || choice.Choice is not (1 or 2)
            || global::Game.MapRunOf(player) is not { } run
            || !string.Equals(run.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase))
            return true;

        var reward = choice.Choice == 1 ? altar.First : altar.Second;
        var data = WorldOf(PlayerOf(player)).AccountData;
        bool selected = Saves.Atomically(() =>
        {
            var lines = LoadLines(data);
            int idx = lines.FindIndex(line => line.LineId == altar.LineId);
            if (idx < 0) return false;
            var line = lines[idx];
            if (line.CurrentStepIndex != reward.Step + 1 || line.AltarRewards?.Any(r => r.Step == reward.Step) == true)
                return false;
            lines[idx] = line with { AltarRewards = [.. line.AltarRewards ?? [], reward] };
            SaveLines(data, lines);
            return true;
        });
        if (selected)
            await global::Game.SendWorldRecord(player, altar.Id, PrimordialAltarObject.ActivatedUpdate(altar.Id),
                $"0x02bc Memory Altar 0x{altar.Id:x} activated (choice {choice.Choice})");
        return true;
    }
}
