using GameServer.Core;

namespace GameServer.Modules.Bestiary;

/// <summary>Bestial Rage belongs to each capturable encounter monster. Hunters' Cunning belongs to
/// the character who defeated it in this map, once per beast regardless of duplicate captures.</summary>
static class DeadlyPrey
{
    // A stable area stat-buff owner keeps a hot reload from stacking a second copy on the same character.
    const string Owner = "Bestiary.HuntersCunning";
    static string Key(Player player) => Owner + "." + CharacterName(player);
    static readonly Dictionary<uint, int> Rage = [], Cunning = [];

    public static void Load()
    {
        Rage.Clear();
        Cunning.Clear();
        var definitions = ClientTables.TableOrEmpty("BuffDefinitions");
        foreach (var row in ClientTables.TableOrEmpty("BuffTemplates"))
        {
            var target = row.TextOrNull("Id") switch
            {
                "BestialRageStack" => Rage,
                "HuntersCunningStack" => Cunning,
                _ => null,
            };
            if (target is null || row.IntOrNull("BuffDefinitionsKey") is not int id || definitions.Row(id) is not { } definition) continue;
            var keys = definition.Ints("GrantedStats");
            var values = row.Ints("Buff_StatValues");
            if (keys.Length != values.Length) continue;
            for (int i = 0; i < keys.Length; i++) target[(uint)keys[i] + 1] = values[i];
        }
    }

    public static MonsterModSet? BeastMods(int count) => count <= 0 || Rage.Count == 0 ? null
        : new([], [], new MonsterModEffects(Rage.ToDictionary(p => p.Key, p => p.Value * count)));

    public static void Grant(Player player)
    {
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.Instance is not { } instance
            || !(MapModsOf(player)?.Get(Stat.MapBestiaryBeastHasXBestialRage) > 0)) return;
        string key = Key(player);
        int.TryParse(instance.ContentState.GetValueOrDefault(key), out int earned);
        int count = Math.Clamp(earned, 0, ushort.MaxValue - 1) + 1;
        instance.ContentState[key] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Apply(player, count);
    }

    // BuffTemplates 637 has no duration and BuffDefinitions 2427 keeps its stacks through death.
    public static void Enter(Player player)
    {
        if (player.Instance is { } instance && ushort.TryParse(instance.ContentState.GetValueOrDefault(Key(player)), out var count))
            Apply(player, count);
    }

    static void Apply(Player player, int count)
    {
        if (Cunning.Count == 0 || count <= 0) return;
        var stats = Cunning.ToDictionary(p => p.Key, p => p.Key == Stat.CanSeeMonsterTypeBeasts ? p.Value : p.Value * count);
        player.Area.SetStatBuff(new(player.Id), Owner, stats);
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(BuffRows.Find("hunters_cunning"), player.Id, stats)
            with { Stacks = (ushort)count, KeepInstance = true });
    }

    public static void Leave(Player player)
    {
        if (player.Instance is not { } instance || !instance.ContentState.ContainsKey(Key(player))) return;
        player.Area.RemoveStatBuff(new(player.Id), Owner);
        player.Area.Buffs.Clear(player.Id, BuffRows.Find("hunters_cunning"), player.Id);
    }

    public static void Drops(DropRoll roll)
    {
        var player = roll.Player;
        if (player.Area.StatBuff(new(player.Id), Owner) is not { } stats
            || Monsters.Find(roll.Monster.VarietyId) is not { } variety || !MonsterModRolls.HasVarietyTag(variety.Row, "beast")) return;
        roll.Quantity *= 1 + stats.GetValueOrDefault(Stat.ItemQuantityPlusPctFromBeasts) / 100d;
        roll.Rarity *= 1 + stats.GetValueOrDefault(Stat.ItemRarityPlusPctFromBeasts) / 100d;
    }
}
