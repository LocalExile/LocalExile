using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;

/// <summary>Scarab empowerment is rolled once per pack, including monsters created after map entry.</summary>
public static class MapWisps
{
    public const string Content = "WildwoodWisps";
    public const uint CountStat = Stat.MapMonstersCanBeEmpoweredByXWildwoodWisps;
    public const int RollSize = 2000, ReplicaChancePct = 25;
    public sealed record Kind(string Id, ushort Hash, ushort Row, ushort Visual, uint Amount, uint[] Keys);
    public static IReadOnlyList<Kind> Kinds { get; private set; } = [];

    public static void LoadGameData()
    {
        var result = new List<Kind>();
        foreach (var (id, visual, amount) in new[]
        {
            ("AzmeriDustWarden", "AzmeriDustVisualWarden", Stat.HasXAzmeriDustBuffWarden),
            ("AzmeriDustVoodooShaman", "AzmeriDustVisualVoodoo", Stat.HasXAzmeriDustBuffVoodoo),
            ("AzmeriDustPrimalist", "AzmeriDustVisualPrimal", Stat.HasXAzmeriDustBuffPrimal),
        })
        {
            var template = ClientTables.TableOrEmpty("BuffTemplates").Where(r => r.Text("Id") == visual)
                .Select(r => (ClientRow?)r).FirstOrDefault();
            if (MonsterModRolls.Mods.ById(id) is not { } mod || template is not { } row
                || row.IntOrNull("BuffDefinitionsKey") is not int buff || row.IntOrNull("BuffVisualsKey") is not int art) continue;
            result.Add(new(id, mod.Hash, (ushort)buff, (ushort)art, amount, mod.Stats.Select(s => s.Id).ToArray()));
        }
        Kinds = result;
    }

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening || opening.Mods.Get(CountStat) <= 0 || Kinds.Count != 3) return;
        request.HandledContent.Add(Content);
        request.ContentWarnings.Add((Content + ".Balance",
            $"area={opening.Area.Id} content={Content}: native colours, modifier/visual rows and 0.04 toughness per wisp; selection and other scaling use replica balance"));
    }

    public static int[] Amounts(int wisps, Random random)
    {
        var amounts = new int[3];
        for (int left = Math.Clamp(wisps, 0, 50000); left > 0; left -= RollSize)
            for (int colour = 0; colour < amounts.Length; colour++)
                if (random.Next(100) < ReplicaChancePct)
                    amounts[colour] += Math.Min(RollSize, left);
        return amounts;
    }

    // Revival rebuilds rarity and species effects first. Reapply the saved colours once at the usual spawn stage.
    internal static IReadOnlyList<ItemMod> AffixesForRevival(MonsterModSet original) =>
        original.Effects[Stat.NumberOfWispTypesOnMonster] > 0 || original.AppliedSources.Contains(Content, StringComparer.Ordinal)
            ? original.Mods.Where(mod => !Kinds.Any(kind => kind.Hash == mod.Hash)).ToArray() : original.Mods;

    public static MonsterModSet Apply(Player player, MonsterCatalog.Variety variety, MonsterModSet mods, int pack, int x, int y,
        MonsterModSet? revivedFrom = null) => ApplyForSpawn(player, variety, mods, pack, x, y, revivedFrom, null);

    internal static MonsterModSet ApplyForSpawn(Player player, MonsterCatalog.Variety variety, MonsterModSet mods,
        int pack, int x, int y, MonsterModSet? revivedFrom, int? cellWisps)
    {
        int wisps = cellWisps ?? MapModsOf(player)?.Get(CountStat) ?? 0;
        bool restore = revivedFrom?.AppliedSources.Contains(Content, StringComparer.Ordinal) == true;
        if ((!restore && wisps <= 0) || Kinds.Count != 3 || mods.AppliedSources.Contains(Content, StringComparer.Ordinal)
            || mods.Effects[Stat.CannotHaveAzmeriDust] > 0 || mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0
            || variety.Id.StartsWith("Metadata/Monsters/Daemon/", StringComparison.Ordinal)) return mods;
        int identity = pack > 0 ? pack * 397 : unchecked(x * 397 ^ y * 31 ^ variety.Row);
        var amounts = restore
            ? Kinds.Select(kind => revivedFrom!.Effects[kind.Amount]).ToArray()
            : Amounts(wisps, new Random(unchecked((int)player.Seed ^ identity ^ 0x57495350)));
        return ApplyAmounts(mods, amounts, Content);
    }

    public static MonsterModSet ApplyAmounts(MonsterModSet mods, ReadOnlySpan<int> amounts, string source = Content)
    {
        if (Kinds.Count != 3 || amounts.Length < 3 || mods.AppliedSources.Contains(source, StringComparer.Ordinal)
            || mods.Effects[Stat.CannotHaveAzmeriDust] > 0 || mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0)
            return mods;
        var stats = new Dictionary<uint, int>();
        var all = mods.Mods.ToList();
        int types = 0;
        for (int i = 0; i < Kinds.Count; i++)
        {
            int amount = amounts[i]; if (amount <= 0) continue;
            types++;
            var kind = Kinds[i];
            var values = new Dictionary<uint, int>
            {
                [kind.Amount] = amount,
                [Stat.MonsterDifficultyTankinessPlusPct] = amount / 25,
            };
            if (i == 0)
            {
                values[Stat.AttackCastMovementSpeedPlusPct] = amount / 100;
                values[Stat.FromLeagueItemQuantityPlusPctPermyriad] = amount * 5 / 2;
            }
            else if (i == 1)
            {
                values[Stat.NumberOfAdditionalProjectiles] = amount / RollSize;
                values[Stat.AreaOfEffectPlusPctFinalFromAzmeriDust] = amount / 100;
                values[Stat.FromLeagueItemRarityPlusPctPermyriad] = amount * 5;
            }
            else
            {
                values[Stat.CriticalStrikeChancePlusPctFinalFromAzmeriDust] = amount / 20;
                values[Stat.BaseCriticalStrikeMultiplierPlus] = amount / 40;
                values[Stat.ChanceToDropCurrencyPerItemPermyriadFromAzmeriDust] = amount / 2;
            }
            all.Add(new(ModSection.Implicit, kind.Hash, kind.Keys.Select(key => values.GetValueOrDefault(key)).ToArray()));
            foreach (var (key, value) in values) stats[key] = stats.GetValueOrDefault(key) + value;
        }
        stats[Stat.NumberOfWispTypesOnMonster] = types;
        if (stats.GetValueOrDefault(Stat.AttackCastMovementSpeedPlusPct) is int speed and > 0)
        {
            stats[Stat.BaseMovementVelocityPlusPct] = speed;
            stats[Stat.AttackAndCastSpeedPlusPct] = speed;
        }
        // Existing monster kits read the ordinary increased stats. Convert the native more modifiers at this roll's inputs.
        if (stats.GetValueOrDefault(Stat.AreaOfEffectPlusPctFinalFromAzmeriDust) is int area and > 0)
            stats[Stat.BaseSkillAreaOfEffectPlusPct] = ActorScale.Saturate((100L + mods.Effects[Stat.BaseSkillAreaOfEffectPlusPct]) * area / 100);
        if (stats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctFinalFromAzmeriDust) is int crit and > 0)
            stats[Stat.CriticalStrikeChancePlusPct] = ActorScale.Saturate((100L + mods.Effects[Stat.CriticalStrikeChancePlusPct]) * crit / 100);
        return mods with { Mods = all, Effects = mods.Effects.Combine(stats), AppliedSources = [.. mods.AppliedSources, source] };
    }

    public static void Show(Player player, uint id, SpawnedMonster monster)
    {
        if (monster.NoRewards) return;
        for (int i = 0; i < Kinds.Count; i++)
            if (monster.Mods.Effects[Kinds[i].Amount] > 0)
                player.Area.Buffs.Set(id, new(Kinds[i].Row, id, Visual: Kinds[i].Visual, Tag: (ushort)(618 + i)));
    }

    public static void Drops(DropRoll roll)
    {
        if (!roll.Player.Area.Monsters.TryGetValue(roll.Monster.ObjectId, out var monster)) return;
        int chance = monster.Effects[Stat.ChanceToDropCurrencyPerItemPermyriadFromAzmeriDust];
        if (chance <= 0) return;
        roll.Changes.Add((drop, rng) => Currency(roll, drop, rng, chance));
    }

    static IEnumerable<ItemDrops.Drop> Currency(DropRoll roll, ItemDrops.Drop drop, Random random, int chance)
    {
        yield return drop;
        if (drop.Type.Class == ItemDrops.GoldClass) yield break;
        int count = chance / 10000 + (random.Next(10000) < chance % 10000 ? 1 : 0);
        for (int i = 0; i < count; i++)
            if (DropsFor(roll.Player).CurrencyDrop(roll.Monster.Level, random, roll.Weights) is { } currency) yield return currency;
    }
}
