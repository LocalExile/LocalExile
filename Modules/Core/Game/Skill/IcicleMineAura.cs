using GameServer.Core.World;

public static partial class Game
{
    sealed record IcicleMineAura(Player Owner, GameArea Area, PlacedSkills.Placed Mine, Zone Zone, int CriticalChance);
    static readonly RuleTable<GameArea, Dictionary<uint, IcicleMineAura>> IcicleMineAuras = new();
    static readonly RuleTable<SpawnedMonster, Dictionary<uint, IcicleMineAura>> IcicleMineRecipients = new();

    static void KeepIcicleMineAura(Player player, PlacedSkills.Placed mine)
    {
        int baseChance = mine.Own.GetValueOrDefault(Stat.ColdProjectileMineEnemyCriticalStrikeChancePlusPctAgainstSelf);
        if (baseChance <= 0) return;

        var area = player.Area;
        if (IcicleMineAuras.TryGetValue(area, out var active) && active.ContainsKey(mine.Id)) return;
        var stats = CharacterPlayerStats(player);
        int Get(uint stat) => GolemStat(stats, stat) + GolemStat(mine.Own, stat);
        double increased = (double)Get(Stat.AuraEffectPlusPct) + Get(Stat.NonCurseAuraEffectPlusPct)
            + Get(Stat.NonCurseAuraEffectPlusPctVsEnemies) + Get(Stat.MineAuraEffectPlusPct)
            + Get(Stat.StormblastIciclePyroclastMineAuraEffectPlusPct);
        int chance = (int)Math.Clamp(baseChance * Math.Max(0, 1 + increased / 100), 0, 500);
        if (chance == 0) return;

        var scaling = SkillAreaStats(player, mine.Own, mine.Effect, stats);
        int radius = SkillArea.Radius(35, key => scaling.GetValueOrDefault(key)
            + (key == SkillArea.Increase ? player.Pools.AuraAreaPct : 0), spell: true);
        IcicleMineAura? aura = null;
        var zone = new Zone
        {
            At = mine.At,
            Radius = () => radius,
            Reach = id => area.Monsters.GetValueOrDefault(id.Value) is { Dead: false, Life: > 0, Hostile: true, OwnerId: null }
                ? 0 : null,
            Entered = id =>
            {
                if (area.Monsters.GetValueOrDefault(id.Value) is { } monster)
                    IcicleMineRecipients.GetOrCreateValue(monster)[mine.Id] = aura!;
            },
            Left = id => RemoveIcicleMineRecipient(area, mine.Id, id),
        };
        aura = new(player, area, mine, zone, chance);
        (active ?? IcicleMineAuras.GetOrCreateValue(area)).Add(mine.Id, aura);
        area.Zones.Add(zone, CombatLifetime);
    }

    static int IcicleMineCriticalChanceIncrease(SpawnedMonster monster, double now)
    {
        if (!monster.Hostile || !IcicleMineRecipients.TryGetValue(monster, out var auras)) return 0;
        int increased = 0;
        foreach (var aura in auras.Values)
        {
            var owner = aura.Owner;
            var mine = aura.Mine;
            if (!mine.Landed || mine.Armed > now || mine.Until <= now
                || owner is not { PlayerLife: > 0, Closed: false, LeavingArea: false }
                || !ReferenceEquals(owner.Area, aura.Area) || owner.Placed.All.GetValueOrDefault(mine.Id) != mine) continue;
            increased += aura.CriticalChance;
            if (increased >= 500) return 500;
        }
        return increased;
    }

    static void RemoveIcicleMineRecipient(GameArea area, uint mineId, EntityId id)
    {
        if (area.Monsters.GetValueOrDefault(id.Value) is not { } monster
            || !IcicleMineRecipients.TryGetValue(monster, out var sources)) return;
        sources.Remove(mineId);
        if (sources.Count == 0) IcicleMineRecipients.Remove(monster);
    }

    static void RemoveIcicleMineAura(GameArea area, uint mineId)
    {
        if (!IcicleMineAuras.TryGetValue(area, out var auras) || !auras.Remove(mineId, out var aura)) return;
        foreach (var id in aura.Zone.Inside) RemoveIcicleMineRecipient(area, mineId, id);
        area.Zones.Remove(aura.Zone);
        if (auras.Count == 0) IcicleMineAuras.Remove(area);
    }

    static void ClearIcicleMineAuras(Player player, GameArea area)
    {
        if (!IcicleMineAuras.TryGetValue(area, out var auras)) return;
        foreach (var aura in auras.Values.Where(aura => ReferenceEquals(aura.Owner, player)).ToArray())
            RemoveIcicleMineAura(area, aura.Mine.Id);
    }
}
