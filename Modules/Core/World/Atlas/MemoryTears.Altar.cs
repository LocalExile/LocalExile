using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Program;

namespace GameServer.Modules.Atlas;

public static partial class MemoryTears
{
    const string MemoryAltarPath = "Metadata/MiscellaneousObjects/Memories_of_Zana/MemoryAltar";

    // Stats nothing acts on yet: the lines that consume petals, the Originator's own packs (none are placed), the Delirium pack
    // size and the Ultimatum reward tiers. A line with one of them is not offered, its choice would do less than it says. The
    // counts of the league lines (map_num_extra_blights, map_harvest_league, ...) are read by the area's league roll
    // (ExtraTerrainFeatures.LeagueStruct), not by name.
    static readonly HashSet<uint> MemoryAltarUnreadStats =
    [
        Stat.MapConsumeXPetalsOnRareMonsterDeathAllNaturalDropsSameClass, Stat.MapConsumeXPetalsOnRareMonsterDeathDropNoItemsWithMods,
        Stat.MapConsumeXPetalsOnRareMonsterDeathReviveOnce, Stat.MapConsumeXPetalsOnRareMonsterDeathConvertNonUniquesToGold,
        Stat.MapConsumeXPetalsOnRareMonsterDeathStealMods,
        Stat.MapInfluencePackSizePlusPct, Stat.MapZanaInfluencePackPlus, Stat.MapZanaInfluenceNumberOfInfluencedMagicPacksPlusPct,
        Stat.MapZanaInfluenceNumberOfInfluencedRarePacksPlusPct, Stat.MapAfflictionPackSizePlusPct, Stat.MapUltimatumRewardTiersPlus,
    ];

    /// <summary>One stat of a chosen line; a line with several stats is saved as several of these with the same step.</summary>
    public readonly record struct MemoryAltarReward(byte Step, uint Stat, int Value);

    internal sealed record AltarMod(uint Hash, int Weight, IReadOnlyList<(uint Stat, int Min, int Max)> Stats)
    {
        public AltarLine Roll(Random rng) => new(this, [.. Stats.Select(s => rng.Next(s.Min, s.Max + 1))]);
    }

    /// <summary>A line of an altar: its modifier and the rolled value of each of its stats, in the modifier's order.</summary>
    internal sealed record AltarLine(AltarMod Mod, IReadOnlyList<int> Values)
    {
        public IEnumerable<MemoryAltarReward> Rewards(byte step) => Mod.Stats.Select((s, i) => new MemoryAltarReward(step, s.Stat, Values[i]));
    }

    sealed record MemoryAltar(uint Id, uint LineId, byte Step, AltarLine First, AltarLine Second);
    static readonly RuleTable<InstanceState, MemoryAltar> MemoryAltars = new();
    static AltarMod[] memoryAltarMods = [];

    static void LoadMemoryAltarMods()
    {
        var mods = new List<AltarMod>();
        foreach (var row in ClientTables.TableOrEmpty("Mods"))
        {
            if (row.TextOrNull("Id")?.StartsWith("MemoryAltar", StringComparison.Ordinal) != true
                || row.Ints("SpawnWeight_Values").FirstOrDefault() is not (> 0 and var weight)
                || row.UIntOrNull("HASH32") is not uint hash || hash == 0)
                continue;
            var stats = new List<(uint Stat, int Min, int Max)>();
            for (int slot = 1; slot <= 4; slot++)
                if (row.IntOrNull($"StatsKey{slot}") is int statRow and >= 0)
                {
                    int min = row.IntOrNull($"Stat{slot}Min") ?? 0;
                    stats.Add(((uint)statRow + 1, min, Math.Max(min, row.IntOrNull($"Stat{slot}Max") ?? min)));
                }
            if (stats.Count == 0 || stats.Any(s => MemoryAltarUnreadStats.Contains(s.Stat))) continue;
            mods.Add(new(hash, weight, stats));
        }
        memoryAltarMods = [.. mods];
    }

    /// <summary>The two different lines of one altar, each drawn by its spawn weight, with their values.</summary>
    internal static (AltarLine First, AltarLine Second)? RollMemoryAltarLines(Random rng)
    {
        if (memoryAltarMods.Length < 2) return null;
        var first = Pick(memoryAltarMods);
        var second = Pick([.. memoryAltarMods.Where(mod => mod != first)]);
        return (first.Roll(rng), second.Roll(rng));

        AltarMod Pick(AltarMod[] from)
        {
            int at = rng.Next(from.Sum(mod => mod.Weight));
            foreach (var mod in from)
                if ((at -= mod.Weight) < 0) return mod;
            return from[^1];
        }
    }

    static async Task SpawnMemoryAltar(Player player, (int X, int Y) anchor, uint lineId, byte step)
    {
        if (player.Instance is not { } instance || RollMemoryAltarLines(global::Game.AreaRng(player)) is not var (first, second)) return;
        var (x, y) = player.Layout.Near((anchor.X + 5, anchor.Y));
        var altar = new MemoryAltar(player.TakeObjectId(), lineId, step, first, second);
        MemoryAltars.AddOrUpdate(instance, altar);

        var obj = new PrimordialAltarObject(x, y,
        [
            new(PrimordialAltarObject.Choice1UpsidePrimary, first.Mod.Hash, first.Values),
            new(PrimordialAltarObject.Choice2UpsidePrimary, second.Mod.Hash, second.Values),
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

        var chosen = choice.Choice == 1 ? altar.First : altar.Second;
        var data = WorldOf(PlayerOf(player)).AccountData;
        bool selected = Saves.Atomically(() =>
        {
            var lines = LoadLines(data);
            int idx = lines.FindIndex(line => line.LineId == altar.LineId);
            if (idx < 0) return false;
            var line = lines[idx];
            if (line.CurrentStepIndex != altar.Step + 1 || line.AltarRewards?.Any(r => r.Step == altar.Step) == true)
                return false;
            lines[idx] = line with { AltarRewards = [.. line.AltarRewards ?? [], .. chosen.Rewards(altar.Step)] };
            SaveLines(data, lines);
            return true;
        });
        if (selected)
            await global::Game.SendWorldRecord(player, altar.Id, PrimordialAltarObject.ActivatedUpdate(altar.Id),
                $"0x02bc Memory Altar 0x{altar.Id:x} activated (choice {choice.Choice})");
        return true;
    }
}
