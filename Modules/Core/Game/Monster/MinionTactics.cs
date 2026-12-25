using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int AggressiveMinionMinimumRange = 80;
    const int DefensiveMinionMaximumRange = 30;
    const int MeatShieldNearbyRange = 30;

    static (bool Aggressive, bool Defensive) MinionStance(IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> player, bool isGolem, bool recentlyBlocked)
    {
        bool aggressive = GolemStat(own, Stat.MinionLargerAggroRadius) != 0
            || GolemStat(player, Stat.MinionLargerAggroRadius) != 0
            || isGolem && GolemStat(player, Stat.GolemsLargerAggroRadius) != 0
            || GolemStat(player, Stat.MinionAreAggressiveIfHaveBlockedRecently) != 0
                && recentlyBlocked;
        bool defensive = GolemStat(own, Stat.MinionsAreDefensive) != 0
            || GolemStat(player, Stat.MinionsAreDefensive) != 0;
        return (aggressive && !defensive, defensive && !aggressive);
    }

    static bool ValidMinionCombatTarget(Player player, SpawnedMonster monster) =>
        MinionMayTarget(monster) && !monster.WorldHidden && !ArenaHazards.Untargetable(player, monster);

    static bool SignalPreyTargetAvailable(Player player, uint id) =>
        player.Area.Monsters.GetValueOrDefault(id) is { } monster && ValidMinionCombatTarget(player, monster);

    internal static bool SignalPreyLocked(Player player, ushort source, SupportedGem gem,
        (int X, int Y) aim, uint target, double now)
    {
        if (target == 0)
            target = player.Area.MonstersNear(aim, 15).Where(p => ValidMinionCombatTarget(player, p.Value)
                    && Dist(p.Value.Walk.Position(now), aim) <= 15)
                .MinBy(p => Dist(p.Value.Walk.Position(now), aim)).Key;
        if (player.Area.Monsters.GetValueOrDefault(target) is not { } monster || !ValidMinionCombatTarget(player, monster))
            return false;
        ClearPreyLocked(player);
        double duration = SkillDurationModifiers.Seconds(GolemStat(gem.Stats, Stat.BaseSkillEffectDuration),
            n => GolemStat(CharacterPlayerStats(player), n), n => GolemStat(gem.Stats, n));
        player.Summons.SignalledPrey = new(target, monster, source, now + duration, 1);
        player.Area.Buffs.Set(target, new(1376, player.Id, source, U68: Buff.Seconds(duration)));
        return true;
    }

    static void ClearPreyLocked(Player player)
    {
        if (player.Summons.SignalledPrey is not { } prey) return;
        if (player.Area.Monsters.GetValueOrDefault(prey.Id) == prey.Monster)
            player.Area.Buffs.Clear(prey.Id, 1376, player.Id);
        player.Summons.SignalledPrey = null;
    }

    static bool IsPrey(Player player, IReadOnlyDictionary<uint, int> own, uint id, SpawnedMonster monster, double now) =>
        GolemStat(own, Stat.SupportMinionUseFocussedTarget) != 0
        && player.Summons.SignalledPrey is { } prey && now < prey.Until && prey.Id == id
        && ReferenceEquals(prey.Monster, monster) && player.Area.Monsters.GetValueOrDefault(id) == monster;

    // Puppet Master's Feeding Frenzy buff on the player (BuffDefinitions row).
    const ushort FeedingFrenzyBuffRow = 1372;

    static double MinionTacticsBaseDamage(Player player, GolemState.Golem fighter, double now,
        IReadOnlyDictionary<uint, int> ownerStats)
    {
        double more = Math.Max(0, 1 + GolemStat(fighter.Own, Stat.DeathmarkMinionDamagePlusPctFinal) / 100d);
        if (player.PlayerLife > 0 && (now < player.Summons.FeedingFrenzyUntil
            || GolemStat(ownerStats, Stat.HasPuppetMaster) != 0 && !player.Area.Buffs.HasRow(player.Id, FeedingFrenzyBuffRow)
            || GolemStat(ownerStats, Stat.VirtualYouHaveFeedingFrenzy) != 0))
            more *= 1.1 * Math.Max(0, 1 + GolemStat(fighter.Own,
                Stat.SupportMinionOffensiveStanceMinionDamagePlusPctFinalWhileYouHavePuppetMaster) / 100d);
        return more;
    }

    static double MinionTacticsDamage(Player player, GolemState.Golem fighter, uint id, SpawnedMonster target, double now)
    {
        double more = MinionTacticsBaseDamage(player, fighter, now, fighter.Player);
        if (IsPrey(player, fighter.Own, id, target, now))
            more *= Math.Max(0, 1 + GolemStat(fighter.Own, Stat.SupportMinionFocusFireDamagePlusPctFinalVsFocussedTarget) / 100d);
        return more * MeatShieldDamage(player, fighter.Own, target, now);
    }

    static double MeatShieldDamage(Player player, IReadOnlyDictionary<uint, int> own, SpawnedMonster target, double now)
    {
        int nearby = GolemStat(own, Stat.SupportMinionDefensiveStanceMinionDamagePlusPctFinalAgainstEnemiesNearYou);
        if (nearby != 0 && Dist(player.Walk.Position(now), target.Walk.Position(now)) <= MeatShieldNearbyRange)
            return Math.Max(0, 1 + nearby / 100d);
        return 1;
    }

    static void MinionTauntOnHitLocked(Player player, GolemState.Golem fighter, GolemState.Ability ability,
        IReadOnlyDictionary<uint, int> own, uint id, SpawnedMonster target, double now)
    {
        var effects = fighter.Monster.Effects;
        if (GolemStat(own, Stat.MinionsCannotTauntEnemies) != 0) return;
        // Keep the body's taunt and owner-granted modifiers, but resolve links from the accepted hit.
        long Current(uint direct, uint minionScoped) => (long)effects[direct]
            - GolemStat(fighter.Own, direct) - GolemStat(fighter.Own, minionScoped)
            + GolemStat(own, direct) + GolemStat(own, minionScoped);
        long chance = Current(Stat.ChanceToTauntOnHitPct, Stat.MinionChanceToTauntOnHitPct)
            + GolemStat(ability.Stats, Stat.ChanceToTauntOnHitPct);
        if (!ability.Attack.Spell && !ability.Attack.Secondary) chance += Current(Stat.AttacksChanceToTauntOnHitPct, Stat.MinionAttacksChanceToTauntOnHitPct);
        if (fighter.Definition.Kind == "Zombie") chance += GolemStat(fighter.Player, Stat.RaisedZombiePctChanceToTaunt);
        if (chance <= 0 || target.Effects[Stat.CannotBeTaunted] != 0
            || MinionTauntImmunity.TryGetValue(target, out var immunity) && now < immunity.Until
            || MinionCannotTauntEnemies(fighter, own)
            || player.Summons.Definitions.GetValueOrDefault(fighter.Id) is { Targetable: false }
            || player.Minions.Random.Next(100) >= chance) return;

        // A permanent minion can taunt many different monsters over its lifetime.
        if (fighter.Taunts.Count >= 32)
            foreach (var expired in fighter.Taunts.Where(t => t.Value <= now || !player.Area.Monsters.ContainsKey(t.Key)).ToArray())
                fighter.Taunts.Remove(expired.Key);
        double tauntDuration = FlaskGrounds.TauntSeconds / target.RecipientDebuffRate;
        fighter.Taunts[id] = now + tauntDuration;
        MinionTauntSources.AddOrUpdate(target, new(player.Area, id, fighter));
        int immuneMs = target.Effects[Stat.CannotBeTauntedWhenTauntedMs];
        if (immuneMs > 0)
            MinionTauntImmunity.AddOrUpdate(target, new(Math.Max(now + tauntDuration, now + immuneMs / 1000d)));
    }

    sealed record MinionTaunt(GameArea Area, uint TargetId, GolemState.Golem Fighter);
    sealed record TauntImmunityWindow(double Until);
    static readonly RuleTable<SpawnedMonster, MinionTaunt> MinionTauntSources = new();
    static readonly RuleTable<SpawnedMonster, TauntImmunityWindow> MinionTauntImmunity = new();

    internal static bool IsTauntedForHit(SpawnedMonster monster, double now) =>
        monster.TauntedUntil > now || DecoyTarget(monster, now) is not null
        || MinionTauntSources.TryGetValue(monster, out var taunt) && LiveMinionTaunt(taunt, now);

    static bool LiveMinionTaunt(MinionTaunt taunt, double now) =>
        taunt.Fighter.Taunts.GetValueOrDefault(taunt.TargetId) > now && !taunt.Fighter.Monster.Dead
        && ReferenceEquals(taunt.Area.Monsters.GetValueOrDefault(taunt.Fighter.Id), taunt.Fighter.Monster);

    static double TauntedHitAgainstMinion(Player player, uint attacker, SpawnedMonster source, GolemState.Golem target, double now)
    {
        if (source.TauntedUntil > now || DecoyTarget(source, now) is not null
            || ActiveCompanionTaunter(player, source, now) is not null)
            return .9 * TauntedEnemyNonTauntTargetFactorForMinion(player, attacker, source, target, now);
        var taunter = ActiveMinionTaunter(player, attacker, source, now);
        return taunter is not null && !ReferenceEquals(target, taunter)
            ? .9 * TauntedEnemyNonTauntTargetFactorForMinion(player, attacker, source, target, now) : 1;
    }

    static GolemState.Golem? ActiveMinionTaunter(Player player, uint id, SpawnedMonster monster, double now) =>
        MinionTauntSources.TryGetValue(monster, out var source)
        && ReferenceEquals(source.Area, player.Area) && source.TargetId == id && LiveMinionTaunt(source, now)
            ? source.Fighter : null;

    static void RetimeMinionTaunt(Player player, uint id, SpawnedMonster target, double now, double oldRate, double rate)
    {
        if (ActiveMinionTaunter(player, id, target, now) is not { } fighter) return;
        double until = RecipientEffectTime.RetimedDeadline(fighter.Taunts[id], now, oldRate, rate);
        System.Diagnostics.Debug.Assert(until >= now);
        fighter.Taunts[id] = until;
    }

    internal static void FeedingFrenzyOnHitLocked(Player player, GolemState.Golem fighter, double now)
    {
        int chance = GolemStat(fighter.Own, Stat.MinionGrantPuppetMasterBuffToParentOnHitPct);
        if (player.PlayerLife == 0 || chance <= 0 || player.Minions.Random.Next(100) >= chance) return;
        double duration = GolemStat(fighter.Own, Stat.PuppetMasterBaseDurationMs) / 1000d;
        if (duration <= 0) return;
        duration /= RecipientEffectTime.Rate(1, PlayerStatValues(player).GetValueOrDefault);
        bool starting = now >= player.Summons.FeedingFrenzyUntil;
        player.Summons.FeedingFrenzyUntil = now + duration;
        player.Area.Buffs.Set(player.Id, new(FeedingFrenzyBuffRow, player.Id, fighter.Source, U68: Buff.Seconds(duration)));
        if (starting) RefreshMinionTacticsLocked(player);
    }

    static void RefreshMinionTacticsLocked(Player player)
    {
        player.Minions.StatRevision++;
        player.Golems.RefreshAt = player.Summons.RefreshAt = 0;
        using var scope = new PlayerStatScope(player, fresh: true);
        var playerStats = CharacterPlayerStats(player);
        foreach (var fighter in UtilityFighters(player)) RefreshGolemLocked(player, fighter, playerStats);
    }

    static void MinionTacticsTick(Player player, double now)
    {
        if (player.Area.Buffs.HasRow(player.Id, FeedingFrenzyBuffRow) && (player.PlayerLife == 0 || now >= player.Summons.FeedingFrenzyUntil))
        {
            player.Area.Buffs.Clear(player.Id, FeedingFrenzyBuffRow, player.Id);
            player.Summons.FeedingFrenzyUntil = 0;
            RefreshMinionTacticsLocked(player);
        }
        if (player.Summons.SignalledPrey is { } prey && (player.PlayerLife == 0 || now >= prey.Until
            || prey.Monster.Dead || prey.Monster.Life == 0 || player.Area.Monsters.GetValueOrDefault(prey.Id) != prey.Monster
            || !GemSkillEffects(player).Any(g => g.Id == prey.Source && SkillsFor(player).EffectId(g.Effect) == "SignalPrey")))
            ClearPreyLocked(player);
    }
}
