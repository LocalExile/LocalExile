using System.Collections.Concurrent;
using System.Globalization;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string UnionOfSoulsKey = "UnionOfSouls/";
    const ushort UnionOfSoulsBuff = 2329;
    // BuffTemplates[584] gives these to the corresponding BuffDefinitions[2329] stats for each soul.
    const int UnionOfSoulsSizePermyriad = 40, UnionOfSoulsLifePct = 10;

    sealed record UnionOfSoulsMember(SpawnedMonster Monster, int BaseLife, int PartyLifePct);
    sealed class UnionOfSoulsPack(InstanceState instance, int packId)
    {
        readonly string key = UnionOfSoulsKey + packId.ToString(CultureInfo.InvariantCulture);
        public readonly Dictionary<uint, UnionOfSoulsMember> Members = [];
        int? deaths;

        public int Deaths
        {
            get => deaths ??= int.TryParse(instance.ContentState.GetValueOrDefault(key), NumberStyles.None,
                CultureInfo.InvariantCulture, out int saved) ? Math.Min(saved, ushort.MaxValue) : 0;
            set
            {
                deaths = value;
                instance.ContentState[key] = value.ToString(CultureInfo.InvariantCulture);
            }
        }

        public void RememberView(uint id, int life, int scale)
        {
            if (instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                instance.World.MonsterOrigins[id] = origin with
                {
                    Object = SyncOriginStat(SyncOriginStat(origin.Object, Stat.MaximumLife, life, keep: true),
                        Stat.ActorScalePlusPct, scale, keep: true) with { Life = (uint)life },
                };
        }
    }

    static readonly RuleTable<GameArea, ConcurrentDictionary<int, UnionOfSoulsPack>> UnionOfSoulsAreas = new();

    static UnionOfSoulsPack? UnionOfSoulsPackForSpawn(Player player, int packId, MonsterRarity rarity, MonsterModEffects effects)
    {
        if (packId <= 0 || rarity is not (MonsterRarity.Normal or MonsterRarity.Magic)
            || effects[Stat.MonsterImmuneToUnionOfSoulsEffect] != 0
            || player.Instance is not { } instance || MapModsOf(player)?.Get(Stat.MapSupporterUnionOfSouls) is not > 0)
            return null;
        return UnionOfSoulsAreas.GetOrCreateValue(player.Area).GetOrAdd(packId, pack => new(instance, pack));
    }

    static uint UnionOfSoulsMaximum(MonsterModEffects effects, int baseLife, byte level, int stacks, int partyLifePct = 0) =>
        (uint)effects.Plus(Stat.MaximumLifePlusPct, stacks * UnionOfSoulsLifePct - partyLifePct).MaxLife(baseLife, level);

    static int UnionOfSoulsScale(MonsterModEffects effects, int stacks) =>
        ActorScale.Derive(effects.ActorScalePct, effects[Stat.CappedActorScalePlusPct],
            ActorScale.Add(Stat.MetamorphosisBossActorScalePlusPctPermyriad,
                effects[Stat.MetamorphosisBossActorScalePlusPctPermyriad], stacks * UnionOfSoulsSizePermyriad),
            limit: effects[Stat.ActorScalePlusPctLimit]);

    static void RegisterUnionOfSoulsMember(GameArea area, UnionOfSoulsPack pack, uint id, SpawnedMonster monster,
        int baseLife, int partyLifePct)
    {
        var member = new UnionOfSoulsMember(monster, baseLife, partyLifePct);
        pack.Members.Add(id, member);
        if (pack.Deaths > 0 && monster.Life > 0) ApplyUnionOfSouls(area, pack, id, member);
    }

    static void UnionOfSoulsDeathLocked(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!monster.Hostile || !monster.Dead || monster.Life != 0 || monster.PackId <= 0
            || !UnionOfSoulsAreas.TryGetValue(area, out var packs)
            || !packs.TryGetValue(monster.PackId, out var pack)
            || !pack.Members.TryGetValue(id, out var member) || !ReferenceEquals(member.Monster, monster))
            return;
        // Also prevents different death cleanup paths from counting the same corpse twice.
        pack.Members.Remove(id);
        pack.Deaths = Math.Min(ushort.MaxValue, pack.Deaths + 1);
        foreach (var (allyId, ally) in pack.Members)
            if (MonsterLiving(ally.Monster) && ReferenceEquals(ally.Monster,
                    area.Monsters.GetValueOrDefault(allyId) ?? area.DormantRoster.GetValueOrDefault(allyId)))
                ApplyUnionOfSouls(area, pack, allyId, ally);
    }

    static void ApplyUnionOfSouls(GameArea area, UnionOfSoulsPack pack, uint id, UnionOfSoulsMember member)
    {
        var monster = member.Monster;
        int stacks = pack.Deaths;
        var effects = monster.Mods.Effects;
        uint maximum = UnionOfSoulsMaximum(effects, member.BaseLife, monster.Level, stacks);
        if (monster.LifeConvertedToShield) maximum = effects.LifeAfterConversion(maximum);
        uint previous = monster.MaxLife;
        monster.MaxLife = maximum;
        monster.Life = (uint)Math.Clamp((long)monster.Life + maximum - previous, 1, maximum);
        if (member.PartyLifePct > 0)
        {
            uint solo = UnionOfSoulsMaximum(effects, member.BaseLife, monster.Level, stacks, member.PartyLifePct);
            monster.MaxLifeWithoutParty = monster.LifeConvertedToShield ? effects.LifeAfterConversion(solo) : solo;
        }
        monster.SetTemporaryStats(UnionOfSoulsKey, new Dictionary<uint, int>
        {
            [Stat.MaximumLifePlusPct] = stacks * UnionOfSoulsLifePct,
            [Stat.MetamorphosisBossActorScalePlusPctPermyriad] = stacks * UnionOfSoulsSizePermyriad,
        });
        // Berserking's size grows with the Life lost, on top of the mods' own.
        int berserking = monster.TemporaryStats.GetValueOrDefault(MonsterBerserkingStatsKey)?.GetValueOrDefault(Stat.BaseActorScalePlusPct) ?? 0;
        int scale = UnionOfSoulsScale(effects.Plus(Stat.BaseActorScalePlusPct, berserking), stacks);
        area.Stats.Set(id, Stat.MaximumLife, (int)maximum);
        area.Stats.Set(id, Stat.ActorScalePlusPct, scale);
        pack.RememberView(id, (int)maximum, scale);
        area.Buffs.Set(id, new Buff(UnionOfSoulsBuff, Source: id, Stacks: (ushort)stacks,
            Values: [(uint)(stacks * UnionOfSoulsSizePermyriad), (uint)(stacks * UnionOfSoulsLifePct)]));
    }
}
