using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string RavenousEffect = "Ravenous";
    const int RavenousCorpseReach = 60;
    const int RavenousCursorReach = 15;

    // MonsterCategories rows 0–5 and the matching BuffDefinitions stats.
    static readonly (ushort Row, uint Taken, uint Dealt)[] RavenousBuffs =
    [
        (2343, Stat.DamageTakenPlusPctFinalVsEldritchCorpseType, Stat.DamagePlusPctFinalVsEldritchCorpseType),
        (2344, Stat.DamageTakenPlusPctFinalVsDemonsCorpseType, Stat.DamagePlusPctFinalVsDemonsCorpseType),
        (2345, Stat.DamageTakenPlusPctFinalVsConstructCorpseType, Stat.DamagePlusPctFinalVsConstructCorpseType),
        (2346, Stat.DamageTakenPlusPctFinalVsUndeadCorpseType, Stat.DamagePlusPctFinalVsUndeadCorpseType),
        (2347, Stat.DamageTakenPlusPctFinalVsBeastCorpseType, Stat.DamagePlusPctFinalVsBeastCorpseType),
        (2348, Stat.DamageTakenPlusPctFinalVsHumanoidCorpseType, Stat.DamagePlusPctFinalVsHumanoidCorpseType),
    ];

    sealed record RavenousBuff(GameArea Area, int Category, int Magnitude);
    static readonly Store<Player, RavenousBuff> RavenousBuffOf = new();
    static volatile bool AnyRavenousBuffs;

    static int? RavenousCorpseCategory(SpawnedMonster corpse) =>
        corpse.Variety?.Category is int index && (uint)index < RavenousBuffs.Length ? index : null;

    static bool RavenousCorpseUsable(SpawnedMonster corpse, (int X, int Y) from, double now) =>
        corpse is { Hostile: true, OwnerId: null, WorldHidden: false } && IsCorpse(corpse)
        && !corpse.Ailments.Shattered && RavenousCorpseCategory(corpse) is not null
        && Dist(from, corpse.Walk.Position(now)) <= RavenousCorpseReach;

    static (uint Id, SpawnedMonster Corpse)? FindRavenousCorpseLocked(Player player, (int X, int Y) aim, uint targetId)
    {
        double now = ProjectileWorldTime(player);
        var from = player.Walk.Position(now);
        if (targetId != 0 && targetId != player.Id)
            return player.Area.Monsters.GetValueOrDefault(targetId) is { } selected
                && RavenousCorpseUsable(selected, from, now) ? (targetId, selected) : null;
        return player.Area.SyncDeadMonsters()
            .Where(p => RavenousCorpseUsable(p.Monster, from, now)
                && Dist(aim, p.Monster.Walk.Position(now)) <= RavenousCursorReach)
            .OrderBy(p => Dist(aim, p.Monster.Walk.Position(now))).ThenBy(p => p.Id)
            .Select(p => ((uint Id, SpawnedMonster Corpse)?)p).FirstOrDefault();
    }

    static bool ReleaseRavenous(Player player, ushort skill, (uint Id, SpawnedMonster Corpse) selected, Func<bool> current)
    {
        using var mutation = ProjectileMutation(player);
        if (!current() || !CurrentGameWork || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return false;
        double now = ProjectileWorldTime(player);
        var (id, corpse) = selected;
        if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), corpse)
            || !RavenousCorpseUsable(corpse, player.Walk.Position(now), now)
            || RavenousCorpseCategory(corpse) is not int category) return false;
        var gem = SupportedSkill(player, skill);
        int magnitude = GolemStat(gem.Stats, Stat.RavenousBuffMagnitude);
        if (magnitude <= 0) return false;
        ProjectilesFor(player).ConsumeSpellCorpse(id, corpse, now);

        if (RavenousBuffOf.TryGetValue(player, out var previous) && previous.Category != category)
            player.Area.Buffs.Clear(player.Id, RavenousBuffs[previous.Category].Row, player.Id);
        RavenousBuffOf.AddOrUpdate(player, new(player.Area, category, magnitude));
        AnyRavenousBuffs = true;
        player.Area.Buffs.Set(player.Id, new(RavenousBuffs[category].Row, player.Id, skill));
        MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }

    static void ReconcileRavenousLocked(Player player)
    {
        if (!RavenousBuffOf.TryGetValue(player, out _)) return;
        var catalog = SkillsFor(player);
        if (!GemSkillEffects(player).Any(g => catalog.EffectId(g.Effect) == RavenousEffect))
            ClearRavenousLocked(player);
    }

    static void ClearRavenousLocked(Player player)
    {
        if (!RavenousBuffOf.TryGetValue(player, out var buff)) return;
        RavenousBuffOf.Remove(player);
        buff.Area.Buffs.Clear(player.Id, RavenousBuffs[buff.Category].Row, player.Id);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static Dictionary<uint, int> WithRavenousStats(Player player, Dictionary<uint, int> stats)
    {
        if (!RavenousBuffOf.TryGetValue(player, out var buff) || !ReferenceEquals(player.Area, buff.Area))
            return stats;
        var (_, taken, dealt) = RavenousBuffs[buff.Category];
        stats[taken] = ActorScale.Saturate((long)stats.GetValueOrDefault(taken) - buff.Magnitude);
        stats[dealt] = ActorScale.Saturate((long)stats.GetValueOrDefault(dealt) + buff.Magnitude);
        return stats;
    }

    static int RavenousMagnitude(Player player, SpawnedMonster? enemy) =>
        AnyRavenousBuffs && enemy is { Hostile: true, Variety.Category: int category } ? RavenousMagnitude(player, category) : 0;

    static int RavenousMagnitude(Player player, int? category) =>
        category is not null && AnyRavenousBuffs && RavenousBuffOf.TryGetValue(player, out var buff) && buff.Category == category
        && ReferenceEquals(buff.Area, player.Area) && player.PlayerLife > 0 ? buff.Magnitude : 0;

    static DamagePacket RavenousOutgoingDamage(Player player, IReadOnlyDictionary<uint, int> _, SpawnedMonster target, DamagePacket damage)
    {
        int magnitude = RavenousMagnitude(player, target);
        return magnitude == 0 ? damage : damage.Scale(1 + magnitude / 100d);
    }

    static double RavenousDealtFactor(Player player, SpawnedMonster target) =>
        1 + RavenousMagnitude(player, target) / 100d;

    static double RavenousTakenFactor(Player player, SpawnedMonster? source) =>
        Math.Max(0, 1 - RavenousMagnitude(player, source) / 100d);
}
