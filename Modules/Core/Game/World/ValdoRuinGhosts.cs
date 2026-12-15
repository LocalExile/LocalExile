using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int ValdoCasterRuinGhost = 9111, ValdoMeleeRuinGhost = 9112;
    const int ValdoRuinLimit = 7;
    const string ValdoRuinFailedKey = "Valdo/RuinFailed";
    static readonly RuleTable<object, SemaphoreSlim> ValdoRuinSpawns = new();

    public static bool IsValdoRuinGhost(int? variety) => variety is ValdoCasterRuinGhost or ValdoMeleeRuinGhost;

    public static bool ValdoRuinFailed(Player player) => player.Instance?.ContentState.ContainsKey(ValdoRuinFailedKey) == true;

    static string ValdoRuinKey(Player player) => "Valdo/Ruin/" + CharacterName(player);

    static int ReadValdoRuin(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int ruin) ? Math.Clamp(ruin, 0, ValdoRuinLimit) : 0;

    static void ShowValdoRuin(Player player, int ruin)
    {
        if (ruin > 0 && BuffRows.Find("supporter_map_ruin") is > 0 and var row)
            player.Area.Buffs.Set(player.Id, new(row, player.Id, Stacks: (ushort)ruin, KeepInstance: true));
    }

    public static void ReceiveValdoRuin(Player player, SpawnedMonster source, MonsterAttack attack, bool blocked)
    {
        if (blocked || !IsValdoRuinGhost(source.Variety?.Row)
            || player.Instance is not { } instance || MapModsOf(player) is not { } mods
            || mods.Get(Stat.MapSupporterRuinGhostDaemonSpawn) <= 0) return;
        int applied = Math.Max(source.Effects[Stat.ApplySupporterMapRuinOnHit],
            attack.Ailments.SourceStats?.Invoke(Stat.ApplySupporterMapRuinOnHit) ?? 0);
        if (applied <= 0) return;

        string saved = instance.ContentState.AddOrUpdate(ValdoRuinKey(player),
            Math.Min(applied, ValdoRuinLimit).ToString(CultureInfo.InvariantCulture), (_, existing) =>
                Math.Min(ReadValdoRuin(existing) + Math.Min(applied, ValdoRuinLimit), ValdoRuinLimit)
                    .ToString(CultureInfo.InvariantCulture));
        int ruin = ReadValdoRuin(saved);
        if (ruin >= ValdoRuinLimit && mods.Get(Stat.MapReliquaryFailOn7Ruin) > 0)
            instance.ContentState.TryAdd(ValdoRuinFailedKey, "1");
        ShowValdoRuin(player, ruin);
    }

    public static async Task EnterValdoRuin(Player player)
    {
        if (player.Instance is not { } instance || MapModsOf(player) is not { } mods
            || mods.Get(Stat.MapSupporterRuinGhostDaemonSpawn) <= 0) return;
        ShowValdoRuin(player, ReadValdoRuin(instance.ContentState.GetValueOrDefault(ValdoRuinKey(player))));

        var gate = ValdoRuinSpawns.GetValue(instance, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            // The map flag does not encode placement or density. Place one of each native variety near the first entrant.
            await SpawnValdoRuinGhost(player, ValdoMeleeRuinGhost, 32, 18);
            await SpawnValdoRuinGhost(player, ValdoCasterRuinGhost, -32, -18);
        }
        finally { gate.Release(); }
    }

    static async Task SpawnValdoRuinGhost(Player player, int row, int xOffset, int yOffset)
    {
        if (player.Closed || player.LeavingArea
            || player.Area.Monsters.Values.Any(m => m.Variety?.Row == row)
            || player.Area.DormantMonsters.Values.Any(m => m.Variety?.Row == row)
            || HeldBackLocked(player).Any(m => m.Variety == row)
            || Monsters.Find(row.ToString(CultureInfo.InvariantCulture)) is not { Supported: true, GrantedEffects: { Count: > 0 } effects } variety)
            return;

        byte level = (byte)Math.Clamp(MapRunOf(player)?.Area.Level ?? ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        var kit = BossKits.KitFromEffects(player, variety, level, effects);
        if (kit.Count == 0)
            throw new InvalidDataException($"Valdo Ruin ghost {variety.Id} has no native skill executor");
        var from = player.Walk.Position(AreaTime(player));
        var at = player.Layout.Near((from.X + xOffset, from.Y + yOffset));
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            owned: PrepareValdoRuinGhost, instanceOwned: true, nonBlocking: true, ownedKit: kit);
        if (id != 0 && player.Area.Monsters.TryGetValue(id, out var ghost))
            await SetMonsterStateAsync(player, id, ghost, "ruinous", 1);
    }

    static void PrepareValdoRuinGhost(uint _, SpawnedMonster ghost)
    {
        ghost.NoRewards = true;
        ghost.DamageImmune = true;
        ghost.ExcludedFromRemaining = true;
    }
}
