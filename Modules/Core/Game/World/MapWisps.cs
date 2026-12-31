using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;

/// <summary>Scarab and Viridian Wildwood wisp empowerment, rolled once per pack (including monsters created after map entry).</summary>
public static class MapWisps
{
    public const string Content = "WildwoodWisps";
    public const string WildwoodSource = "ViridianWildwood";
    public const uint CountStat = Stat.MapMonstersCanBeEmpoweredByXWildwoodWisps;
    public const int RollSize = 2000, ReplicaChancePct = 25, MaxDispersedPerColor = 10000;
    public sealed record Kind(string Id, ushort Hash, ushort Row, ushort Visual, uint Amount, uint[] Keys);
    public static IReadOnlyList<Kind> Kinds { get; private set; } = [];
    // Per-instance Wildwood dispersed wisp budgets in Kinds order: [0=Vivid/Warden, 1=Wild/Voodoo, 2=Primal/Primalist].
    static readonly Store<InstanceState, int[]> InstanceDispersed = new();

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

    public static int[]? DispersedFor(InstanceState? instance) =>
        instance is not null && InstanceDispersed.TryGetValue(instance, out var budget) ? budget : null;

    /// <summary>Registers dispersed Viridian Wildwood wisps for <paramref name="instance"/> in <see cref="Kinds"/> order
    /// <c>[0=Vivid/Warden, 1=Wild/Voodoo, 2=Primal/Primalist]</c>. Subsequent calls accumulate additively.</summary>
    public static int[] RegisterInstanceWisps(InstanceState instance, ReadOnlySpan<int> mapWispAmounts)
    {
        var budget = InstanceDispersed.GetValue(instance, _ => new int[3]);
        lock (budget)
        {
            for (int i = 0; i < 3 && i < mapWispAmounts.Length; i++)
                budget[i] = Math.Clamp(budget[i] + Math.Max(0, mapWispAmounts[i]), 0, MaxDispersedPerColor);
            return [budget[0], budget[1], budget[2]];
        }
    }

    /// <summary>Rolls per-color wisp empowerment from a dispersed Wildwood budget (guaranteed at least one non-zero color
    /// on Rare/Unique monsters so high-value targets always feel the Wildwood exit dispersal).</summary>
    public static int[] RollFromBudget(ReadOnlySpan<int> budget, Random random, bool guaranteedAtLeastOne = false)
    {
        var amounts = new int[3];
        int activeColors = 0;
        for (int c = 0; c < 3 && c < budget.Length; c++)
        {
            if (budget[c] <= 0) continue;
            activeColors++;
            int chance = Math.Clamp(40 + budget[c] / 120, 40, 85);
            if (random.Next(100) < chance)
                amounts[c] = Math.Clamp(budget[c], 0, MaxDispersedPerColor);
        }
        if (guaranteedAtLeastOne && activeColors > 0 && amounts[0] == 0 && amounts[1] == 0 && amounts[2] == 0)
        {
            int pick = random.Next(activeColors);
            for (int c = 0; c < 3 && c < budget.Length; c++)
            {
                if (budget[c] <= 0) continue;
                if (pick-- == 0) { amounts[c] = Math.Clamp(budget[c], 0, MaxDispersedPerColor); break; }
            }
        }
        return amounts;
    }

    /// <summary>Empowers already-living parent-map monsters immediately when wisps disperse from the Viridian Wildwood,
    /// stacking cleanly with any existing Scarab wisps, preserving all non-wisp mods/effects, and publishing their
    /// visual buffs, walk speed and client stats.</summary>
    public static int EmpowerLivingMonsters(Player player, ReadOnlySpan<int> budget, Func<int, int, bool>? skipCell = null)
    {
        if (Kinds.Count != 3 || budget.Length < 3 || (budget[0] <= 0 && budget[1] <= 0 && budget[2] <= 0))
            return 0;
        double now = AreaTime(player);
        int empowered = 0;
        foreach (var (id, monster) in player.Area.Monsters)
        {
            if (monster.Dead || monster.Life == 0 || monster.NoRewards || !monster.Hostile || monster.Variety is not { } variety) continue;
            if (monster.Mods.Effects[Stat.CannotHaveAzmeriDust] > 0) continue;
            if (variety.Id.StartsWith("Metadata/Monsters/Daemon/", StringComparison.Ordinal)) continue;
            var pos = monster.Walk.Position(now);
            if (skipCell is not null && skipCell(pos.X, pos.Y)) continue;

            var rng = new Random(unchecked((int)player.Seed ^ (int)id * 397 ^ 0x415a4d52));
            bool highValue = monster.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
            var added = RollFromBudget(budget, rng, guaranteedAtLeastOne: highValue);
            if (added[0] == 0 && added[1] == 0 && added[2] == 0) continue;

            var combined = new int[3];
            for (int i = 0; i < 3; i++)
                combined[i] = Math.Clamp(monster.Mods.Effects[Kinds[i].Amount] + added[i], 0, MaxDispersedPerColor);

            var baseMods = StripWisps(monster.Mods);
            monster.Mods = ApplyAmounts(baseMods, combined, WildwoodSource);
            monster.RebuildStats();
            double modsSpeed = WithBerserking(monster, monster.Mods.Effects).MovementSpeed(variety.MovementSpeed)
                * MonsterSpeedRoll.Factor(monster.SpeedRoll) * monster.Movement.SpeedFactor;
            if (monster.Ailments.WalkFactor <= 0) monster.WalkSpeedAtZeroFactor = modsSpeed;
            else monster.Walk.SetSpeed(modsSpeed * monster.Ailments.WalkFactor, now);
            Show(player, id, monster);
            PublishLivingMonsterStats(player, id, monster, variety, monster.Mods);
            empowered++;
        }
        return empowered;
    }

    static bool IsWispSource(string source) =>
        string.Equals(source, Content, StringComparison.Ordinal)
        || string.Equals(source, WildwoodSource, StringComparison.Ordinal)
        || string.Equals(source, "ThoroughExploration", StringComparison.Ordinal);

    /// <summary>Removes only the wisp mods and their exact stat contribution from a monster's mods, keeping every other
    /// mod, species/map/shrine/influence effect and <see cref="MonsterModSet"/> field intact.</summary>
    static MonsterModSet StripWisps(MonsterModSet mods)
    {
        if (Kinds.Count != 3) return mods;
        var old = new int[3];
        for (int i = 0; i < 3; i++) old[i] = mods.Effects[Kinds[i].Amount];
        bool hasWispMod = false;
        for (int i = 0; i < mods.Mods.Count && !hasWispMod; i++)
        {
            uint hash = mods.Mods[i].Hash;
            for (int k = 0; k < Kinds.Count; k++)
                if (Kinds[k].Hash == hash) { hasWispMod = true; break; }
        }
        if (!hasWispMod && mods.Effects[Stat.NumberOfWispTypesOnMonster] <= 0) return mods;

        var effects = new Dictionary<uint, int>(mods.Effects.Ids);
        void Sub(uint key, long delta)
        {
            if (delta == 0) return;
            int next = ActorScale.Saturate((long)effects.GetValueOrDefault(key) - delta);
            if (next == 0) effects.Remove(key);
            else effects[key] = next;
        }
        int types = 0;
        for (int i = 0; i < 3; i++)
        {
            int amount = old[i];
            if (amount <= 0) continue;
            types++;
            Sub(Kinds[i].Amount, amount);
            Sub(Stat.MonsterDifficultyTankinessPlusPct, amount / 25);
            if (i == 0)
            {
                int speed = amount / 100;
                Sub(Stat.AttackCastMovementSpeedPlusPct, speed);
                Sub(Stat.FromLeagueItemQuantityPlusPctPermyriad, amount * 5 / 2);
                if (speed > 0)
                {
                    Sub(Stat.BaseMovementVelocityPlusPct, speed);
                    Sub(Stat.AttackAndCastSpeedPlusPct, speed);
                }
            }
            else if (i == 1)
            {
                Sub(Stat.NumberOfAdditionalProjectiles, amount / RollSize);
                Sub(Stat.AreaOfEffectPlusPctFinalFromAzmeriDust, amount / 100);
                Sub(Stat.FromLeagueItemRarityPlusPctPermyriad, amount * 5);
            }
            else
            {
                Sub(Stat.CriticalStrikeChancePlusPctFinalFromAzmeriDust, amount / 20);
                Sub(Stat.BaseCriticalStrikeMultiplierPlus, amount / 40);
                Sub(Stat.ChanceToDropCurrencyPerItemPermyriadFromAzmeriDust, amount / 2);
            }
        }
        Sub(Stat.NumberOfWispTypesOnMonster, types);
        Sub(Stat.BaseSkillAreaOfEffectPlusPct, mods.WispAddedBaseSkillAreaOfEffectPct);
        Sub(Stat.CriticalStrikeChancePlusPct, mods.WispAddedCriticalStrikeChancePct);

        var kept = new List<ItemMod>(mods.Mods.Count);
        foreach (var mod in mods.Mods)
        {
            bool wisp = false;
            for (int k = 0; k < Kinds.Count; k++)
                if (Kinds[k].Hash == mod.Hash) { wisp = true; break; }
            if (!wisp) kept.Add(mod);
        }
        var sources = new List<string>(mods.AppliedSources.Count);
        foreach (string source in mods.AppliedSources)
            if (!IsWispSource(source)) sources.Add(source);
        return mods with
        {
            Mods = kept,
            Effects = effects.Count == 0 ? MonsterModEffects.None : new MonsterModEffects(effects),
            AppliedSources = sources,
            WispAddedBaseSkillAreaOfEffectPct = 0,
            WispAddedCriticalStrikeChancePct = 0,
        };
    }

    static void PublishLivingMonsterStats(Player player, uint id, SpawnedMonster monster, MonsterCatalog.Variety variety, MonsterModSet mods)
    {
        int baseLife = Monsters.BaseLife(variety, monster.Level) ?? 100;
        var client = new List<(uint Key, int Value)>();
        foreach (var stat in MonsterModClientStats(WithBerserking(monster, mods.Effects), monster.MaxLife,
            baseLife)) client.Add(stat);
        if (client.Count == 0) return;
        if (player.Instance?.World.MonsterOrigins.TryGetValue(id, out var origin) == true)
        {
            var keys = new HashSet<uint>(client.Count);
            foreach (var (key, _) in client) keys.Add(key);
            var merged = new List<(uint Key, int Value)>();
            if (origin.Object.Stats is { } stats)
                foreach (var stat in stats)
                    if (!keys.Contains(stat.Key)) merged.Add(stat);
            merged.AddRange(client);
            player.Instance.World.MonsterOrigins[id] = origin with
            {
                Object = origin.Object with { Mods = mods.Mods, NameWords = mods.NameWords, Stats = merged },
            };
        }
        SetStats(player, id, client);
    }

    // Revival rebuilds rarity and species effects first. Reapply the saved colours once at the usual spawn stage.
    internal static IReadOnlyList<ItemMod> AffixesForRevival(MonsterModSet original) =>
        original.Effects[Stat.NumberOfWispTypesOnMonster] > 0
            || original.AppliedSources.Contains(Content, StringComparer.Ordinal)
            || original.AppliedSources.Contains(WildwoodSource, StringComparer.Ordinal)
            ? original.Mods.Where(mod => !Kinds.Any(kind => kind.Hash == mod.Hash)).ToArray() : original.Mods;

    public static MonsterModSet Apply(Player player, MonsterCatalog.Variety variety, MonsterModSet mods, int pack, int x, int y,
        MonsterModSet? revivedFrom = null) => ApplyForSpawn(player, variety, mods, pack, x, y, revivedFrom, null);

    internal static bool MayApplyForSpawn(Player player, MonsterModSet? revivedFrom, int? cellWisps)
    {
        if (Kinds.Count != 3) return false;
        if ((cellWisps ?? MapModsOf(player)?.Get(CountStat) ?? 0) > 0) return true;
        if (DispersedFor(player.Instance) is { Length: >= 3 } d && (d[0] > 0 || d[1] > 0 || d[2] > 0)) return true;
        return revivedFrom?.AppliedSources.Contains(Content, StringComparer.Ordinal) == true
            || revivedFrom?.AppliedSources.Contains(WildwoodSource, StringComparer.Ordinal) == true;
    }

    internal static MonsterModSet ApplyForSpawn(Player player, MonsterCatalog.Variety variety, MonsterModSet mods,
        int pack, int x, int y, MonsterModSet? revivedFrom, int? cellWisps)
    {
        int wisps = cellWisps ?? MapModsOf(player)?.Get(CountStat) ?? 0;
        int[]? dispersed = DispersedFor(player.Instance);
        bool hasDispersed = dispersed is { Length: >= 3 } && (dispersed[0] > 0 || dispersed[1] > 0 || dispersed[2] > 0);
        bool restore = revivedFrom?.AppliedSources.Contains(Content, StringComparer.Ordinal) == true
            || revivedFrom?.AppliedSources.Contains(WildwoodSource, StringComparer.Ordinal) == true;
        if ((!restore && wisps <= 0 && !hasDispersed) || Kinds.Count != 3
            || mods.AppliedSources.Contains(Content, StringComparer.Ordinal)
            || mods.AppliedSources.Contains(WildwoodSource, StringComparer.Ordinal)
            || mods.Effects[Stat.CannotHaveAzmeriDust] > 0 || mods.Effects[Stat.NumberOfWispTypesOnMonster] > 0
            || variety.Id.StartsWith("Metadata/Monsters/Daemon/", StringComparison.Ordinal)) return mods;
        int identity = pack > 0 ? pack * 397 : unchecked(x * 397 ^ y * 31 ^ variety.Row);
        var rng = new Random(unchecked((int)player.Seed ^ identity ^ 0x57495350));
        int[] amounts;
        if (restore)
        {
            amounts = Kinds.Select(kind => revivedFrom!.Effects[kind.Amount]).ToArray();
        }
        else
        {
            amounts = wisps > 0 ? Amounts(wisps, rng) : new int[3];
            if (hasDispersed)
            {
                var wildwood = RollFromBudget(dispersed!, rng);
                for (int i = 0; i < 3; i++)
                    amounts[i] = Math.Clamp(amounts[i] + wildwood[i], 0, MaxDispersedPerColor);
            }
        }
        if (amounts[0] == 0 && amounts[1] == 0 && amounts[2] == 0) return mods;
        return ApplyAmounts(mods, amounts, hasDispersed && wisps <= 0 ? WildwoodSource : Content);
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
        int addedArea = 0, addedCrit = 0;
        if (stats.GetValueOrDefault(Stat.AreaOfEffectPlusPctFinalFromAzmeriDust) is int area and > 0)
        {
            addedArea = ActorScale.Saturate((100L + mods.Effects[Stat.BaseSkillAreaOfEffectPlusPct]) * area / 100);
            stats[Stat.BaseSkillAreaOfEffectPlusPct] = addedArea;
        }
        if (stats.GetValueOrDefault(Stat.CriticalStrikeChancePlusPctFinalFromAzmeriDust) is int crit and > 0)
        {
            addedCrit = ActorScale.Saturate((100L + mods.Effects[Stat.CriticalStrikeChancePlusPct]) * crit / 100);
            stats[Stat.CriticalStrikeChancePlusPct] = addedCrit;
        }
        return mods with
        {
            Mods = all,
            Effects = mods.Effects.Combine(stats),
            AppliedSources = [.. mods.AppliedSources, source],
            WispAddedBaseSkillAreaOfEffectPct = addedArea,
            WispAddedCriticalStrikeChancePct = addedCrit,
        };
    }

    const ushort FirstWispTag = 618;

    static bool IsWispTag(ushort tag) => tag is >= FirstWispTag and < FirstWispTag + 3;

    public static void Show(Player player, uint id, SpawnedMonster monster)
    {
        if (monster.Dead || monster.Life == 0 || monster.NoRewards) return;
        for (int i = 0; i < Kinds.Count; i++)
            if (monster.Mods.Effects[Kinds[i].Amount] > 0)
                player.Area.Buffs.Set(
                    id, new(Kinds[i].Row, id, Visual: Kinds[i].Visual, Tag: (ushort)(FirstWispTag + i)));
    }

    public static void Clear(GameArea area, uint monsterId) =>
        area.Buffs.ClearWhere(monsterId, b => b.Source == monsterId && IsWispTag(b.Tag));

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
