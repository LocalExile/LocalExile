using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>GrantedEffects WbRejuvenationTotem (Invari and the other Wb characters): an aura with no damage, so it
    /// is let into the kit by name, plays on its totem only and never stands on the caster.</summary>
    internal const int MonsterRejuvenationTotemEffect = 2095;

    sealed record MonsterRejuvenationSource(SpawnedMonster Totem, int PerMinute, double Radius);

    static readonly RuleTable<GameArea, Dictionary<uint, MonsterRejuvenationSource>> MonsterRejuvenationTotems = new();
    static readonly RuleTable<SpawnedMonster, MonsterRejuvenationSource> MonsterRejuvenationRecipients = new();

    // The areas this module load has already looked through for standing totems.
    static readonly RuleTable<GameArea, object> MonsterRejuvenationRestored = new();

    // The aura's row and base radius are the ones the player's Rejuvenation Totem uses (TotemAuras).
    static void RegisterMonsterRejuvenationTotemLocked(Player player, uint id, SpawnedMonster totem)
    {
        var stats = GolemData.Skill(SkillsFor(player), MonsterRejuvenationTotemEffect, totem.Level).Stats;
        var (row, radius) = TotemAuras["RejuvenationTotem"];
        MonsterRejuvenationTotems.GetOrCreateValue(player.Area)[id] = new(totem,
            stats.GetValueOrDefault(Stat.BaseLifeRegenerationRatePerMinute),
            SkillArea.Radius(radius, key => stats.GetValueOrDefault(key), spell: true));
        player.Area.Buffs.Set(id, global::BuffRows.Spec(row, id, null) with { AuraSource = true });
    }

    static void ClearMonsterRejuvenationTotemAura(GameArea area, uint id) =>
        area.Buffs.Clear(id, TotemAuras["RejuvenationTotem"].Buff, id, auraSource: true);
    static bool MonsterRejuvenationTotemStands(SpawnedMonster totem, double now) =>
        !totem.Dead && totem.Life > 0 && totem.ExpiresAt > now;

    // A module reload empties the table while the totems keep standing, so each area is looked through once per load
    // (a later totem registers as it spawns). A totem's body is known by the attack BossKits.BodyAttack gave it; the
    // caster's own kit attack is no proxy.
    static void RestoreMonsterRejuvenationTotemsLocked(GameArea area, Player[] players,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now)
    {
        if (MonsterRejuvenationRestored.TryGetValue(area, out _)) return;
        Player? viewer = null;
        for (int i = 0; viewer is null && i < players.Length; i++)
            if (ReferenceEquals(players[i].Area, area)) viewer = players[i];
        if (viewer is null) return;
        MonsterRejuvenationRestored.AddOrUpdate(area, area);
        var registered = MonsterRejuvenationTotems.TryGetValue(area, out var totems) ? totems : null;
        for (int i = 0; i < living.Count; i++)
        {
            var (id, monster) = living[i];
            if (monster.Attack is { Effect: MonsterRejuvenationTotemEffect, Proxy: true, Summon: null }
                && MonsterRejuvenationTotemStands(monster, now) && registered?.ContainsKey(id) != true)
                RegisterMonsterRejuvenationTotemLocked(viewer, id, monster);
        }
    }

    static void StepMonsterRejuvenationTotemsLocked(GameArea area, Player[] players,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living,
        double now)
    {
        RestoreMonsterRejuvenationTotemsLocked(area, players, living, now);
        if (!MonsterRejuvenationTotems.TryGetValue(area, out var totems)) return;
        foreach (var (id, source) in totems)
        {
            if (!MonsterRejuvenationTotemStands(source.Totem, now)
                || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), source.Totem))
            {
                totems.Remove(id);
                ClearMonsterRejuvenationTotemAura(area, id);
                continue;
            }
            var at = source.Totem.Walk.Position(now);
            foreach (var (_, monster) in living)
                if (monster.Hostile == source.Totem.Hostile && Dist(at, monster.Walk.Position(now)) <= source.Radius)
                    MonsterRejuvenationRecipients.AddOrUpdate(monster, source);
        }
    }

    // Auras of one kind do not stack: a recipient holds one source, read while that totem stands, reaches it and is on
    // its side (a Conversion Trap can turn either of them after the hand-out).
    static int MonsterRejuvenationPerMinute(SpawnedMonster monster, double now) =>
        MonsterRejuvenationRecipients.TryGetValue(monster, out var source)
            && monster.Hostile == source.Totem.Hostile
            && MonsterRejuvenationTotemStands(source.Totem, now)
            && Dist(source.Totem.Walk.Position(now), monster.Walk.Position(now)) <= source.Radius
            ? source.PerMinute : 0;
}
