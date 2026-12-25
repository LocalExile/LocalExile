using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static Dictionary<uint, int> WithSummonBuffs(Player player, Dictionary<uint, int> sources)
    {
        Dictionary<uint, int>? result = null;
        void Add(uint name, int value)
        {
            if (value == 0 || !(name is var key)) return;
            result ??= new(sources);
            result[key] = ActorScale.Saturate((long)result.GetValueOrDefault(key) + value);
        }
        int spellBlockPerMinion = sources.GetValueOrDefault(Stat.SpellBlockPctPerMinion);
        int resistPerMinion = sources.GetValueOrDefault(Stat.ElementalResistancePctPerMinionUpTo30Pct);
        int recoveryPerMinion = sources.GetValueOrDefault(Stat.LifeAndEnergyShieldRecoveryRatePlusPctPerMinionUpTo30Pct);
        if (spellBlockPerMinion != 0 || resistPerMinion != 0 || recoveryPerMinion != 0)
        {
            var (minions, _, earliestExpiry) = ActiveMinionCounts(player, AreaTime(player));
            if (minions > 0)
            {
                Add(Stat.AdditionalSpellBlockPct, ActorScale.Saturate((long)minions * spellBlockPerMinion));
                Add(Stat.BaseResistAllElementsPct, ActorScale.Saturate(Math.Min(30L, (long)minions * resistPerMinion)));
                // 3.29 stat_descriptions caps this recovery rate at 20% despite the older stat name.
                int recovery = ActorScale.Saturate(Math.Min(20L, (long)minions * recoveryPerMinion));
                Add(Stat.LifeRecoveryRatePlusPct, recovery);
                Add(Stat.EnergyShieldRecoveryRatePlusPct, recovery);
                if (double.IsFinite(earliestExpiry)) StatsChangeAt(earliestExpiry, () => AreaTime(player));
            }
        }
        if (AreaTime(player) < player.Summons.FeedingFrenzyUntil)
            StatsChangeAt(player.Summons.FeedingFrenzyUntil, () => AreaTime(player));
        if (StrongestHolyRegeneration(player.Summons, AreaTime(player)) is { } holy)
        {
            StatsChangeAt(holy.Until, () => AreaTime(player));
            Add(Stat.BaseLifeRegenerationRatePerMinute, holy.RatePerMinute);
        }
        if (player.PlayerLife > 0 && AfflictionRecovery.TryGetValue(player, out var affliction))
            Add(Stat.BaseLifeRegenerationRatePerMinute, ActorScale.Saturate(affliction.PerMinute));
        if (AreaTime(player) < player.Summons.FeedingFrenzyUntil && player.PlayerLife > 0)
        {
            Add(Stat.HasPuppetMaster, 1);
            Add(Stat.PuppetMasterMinionDamagePlusPctFinal, 10);
            Add(Stat.MinionMovementSpeedPlusPct, 10);
            Add(Stat.MinionAttackSpeedPlusPct, 10);
            Add(Stat.MinionCastSpeedPlusPct, 10);
        }
        if (player.PlayerLife > 0 && GolemStat(sources, Stat.SummonedPhantasmsGrantBuff) > 0)
        {
            double now = AreaTime(player), nextExpiry = double.PositiveInfinity;
            long min = 0, max = 0;
            foreach (var fighter in player.Summons.Fighters.Values)
                if (PhantasmGrantsMight(player, fighter, now, out double until))
                {
                    min += GolemStat(fighter.Own, Stat.PhantasmMinimumAddedPhysicalDamageToGrant);
                    max += GolemStat(fighter.Own, Stat.PhantasmMaximumAddedPhysicalDamageToGrant);
                    nextExpiry = Math.Min(nextExpiry, until);
                }
            Add(Stat.SpellMinimumAddedPhysicalDamage, ActorScale.Saturate(min));
            Add(Stat.SpellMaximumAddedPhysicalDamage, ActorScale.Saturate(max));
            if (double.IsFinite(nextExpiry)) StatsChangeAt(nextExpiry, () => AreaTime(player));
        }
        double at = AreaTime(player), nextReaperExpiry = double.PositiveInfinity;
        int damage = int.MaxValue, life = int.MaxValue;
        bool foundReaper = false;
        foreach (var reaper in player.Summons.Fighters.Values)
        {
            if (reaper.Definition.Kind != "Reaper" || reaper.Monster.Dead || reaper.Monster.Life == 0
                || !player.Summons.Until.TryGetValue(reaper.Id, out double until) || at >= until) continue;
            foundReaper = true;
            damage = Math.Min(damage, GolemStat(reaper.Own, Stat.ActiveSkillNonReaperMinionDamagePlusPctFinal));
            life = Math.Min(life, GolemStat(reaper.Own, Stat.ActiveSkillNonReaperMinionMaximumLifePlusPctFinal));
            nextReaperExpiry = Math.Min(nextReaperExpiry, until);
        }
        if (foundReaper)
        {
            Add(Stat.ActiveSkillNonReaperMinionDamagePlusPctFinal, damage);
            Add(Stat.ActiveSkillNonReaperMinionMaximumLifePlusPctFinal, life);
        }
        if (double.IsFinite(nextReaperExpiry)) StatsChangeAt(nextReaperExpiry, () => AreaTime(player));
        return result ?? sources;
    }

    static void HolyRelicsOnHitLocked(Player player, uint target, SpawnedMonster victim, double now)
    {
        if (player.PlayerLife == 0 || InTown(player) || InGracePeriod(player)) return;
        var session = ProjectilesFor(player);
        foreach (var relic in player.Summons.Fighters.Values.Where(g => g.Definition.Kind == "HolyRelic"
            && g.Pending is null && LivingSummonAt(player, g, now)))
            if (relic.Abilities.FirstOrDefault(a => a.Effect is 9927 or 9928) is { } nova && GolemReady(relic, nova, now))
            {
                if (GolemStat(relic.Own, Stat.HolyRelicTargetsNearestEnemy) != 0)
                {
                    var at = player.Walk.Position(now);
                    var nearest = player.Area.Monsters.Where(p => p.Value.Hostile && !p.Value.Dead && p.Value.Life > 0
                            && !p.Value.Invulnerable && !p.Value.Asleep && !MonsterAsleep(player, p.Key))
                        .Where(p => Dist(at, p.Value.Walk.Position(now)) <= nova.Attack.Range)
                        .MinBy(p => Dist(at, p.Value.Walk.Position(now)));
                    if (nearest.Value is not null)
                        TriggerHolyRelicNovaLocked(player, session, relic, nova, nearest.Key, nearest.Value, now);
                    continue;
                }
                TriggerHolyRelicNovaLocked(player, session, relic, nova, target, victim, now);
            }
    }

    static void TriggerHolyRelicNovaLocked(Player player, ProjectileSession session, GolemState.Golem relic,
        GolemState.Ability nova, uint target, SpawnedMonster victim, double now)
    {
        if (!GolemCurrent(player, relic) || relic.Monster.Life == 0 || MonsterActionFactor(relic.Monster, now) == 0) return;
        GolemStartCooldown(relic, nova, now);
        var aim = victim.Walk.Position(now);
        var action = new GolemState.Action(nova, target, victim, aim, now, relic.Monster.ActionGeneration);
        session.ScheduleContact(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now)),
            () => GolemCurrent(player, relic) && !relic.Monster.Dead && relic.Monster.Life > 0 && player.PlayerLife > 0,
            () =>
            {
                player.Minions.OutputQueue.Add(new(InstanceEntities.PlayerSkillsChange(relic.Id,
                    GolemNativeSkills(player, relic.Monster.Level, [nova]), []), null, relic.Id, relic.Monster,
                        WorldId: relic.Id)
                { InvalidatesSkillSignature = relic });
                player.Minions.OutputQueue.Add(new(InstanceProtocol.InstantAction(relic.Id, nova.Skill, aim.X, aim.Y),
                    null, relic.Id, relic.Monster, WorldId: relic.Id));
                GolemAbilityContactLocked(player, relic, action, AreaTime(player));
            });
    }

    public static void HolyRelicRegenerationLocked(Player player, GolemState.Golem relic, GolemState.Ability nova, double now)
    {
        double duration = SkillDurationModifiers.Seconds(GolemStat(nova.Stats, Stat.BaseSkillEffectDuration),
            _ => 0, key => GolemStat(nova.Stats, key) + GolemStat(relic.Own, key));
        if (duration <= 0) return;
        GrantHolyRelicRegenerationLocked(player, relic.Id, relic.Monster.Walk.Position(now), nova.Radius,
            duration, relic.Own, now, GolemStat(relic.Player, Stat.HolyRelicBuffEffectPlusPct));
    }

    public static void GrantHolyRelicRegenerationLocked(Player player, uint source, (int X, int Y) centre,
        double radius, double duration, IReadOnlyDictionary<uint, int> own, double now, int bonus = 0)
    {
        if (duration <= 0) return;
        double effect = Math.Max(0, 1 + ((long)GolemStat(own, Stat.SkillBuffEffectPlusPct) + bonus) / 100d);
        int Rate(uint key) => ActorScale.Saturate((long)Math.Round(GolemStat(own, key) * effect));
        int playerRate = Rate(Stat.HolyRelicNovaLifeRegenerationRatePerMinute);
        int minionRate = Rate(Stat.HolyRelicNovaMinionLifeRegenerationRatePerSecond);
        void Receive(Player ally, double at)
        {
            var state = ally.Summons;
            double until = at + duration;
            if (playerRate > 0 && ally.PlayerLife > 0 && Dist(centre, ally.Walk.Position(at)) <= radius)
            {
                state.HolyRegenerations.RemoveAll(holy => holy.Source == source && holy.RatePerMinute <= playerRate);
                state.HolyRegenerations.Add(new(source, playerRate, until));
                UpdateHolyRegenerationLocked(ally, at);
            }
            if (minionRate <= 0) return;
            foreach (var minion in UtilityFighters(ally))
                if (minion.Id != source && GolemCurrent(ally, minion) && Dist(centre, minion.Monster.Walk.Position(at)) <= radius)
                {
                    minion.Regeneration += HolyRelicRecoveryBetween(minion, minion.LastStep, at);
                    minion.HolyRegenerationSince = at;
                    minion.HolyRegenerationUntil = until;
                    minion.HolyRegenerationPerSecond = minionRate;
                }
        }
        Receive(player, now);
        foreach (var ally in player.Instance?.PlayersExcept(player.Id) ?? [])
            if (!ally.Closed && !ally.LeavingArea && ReferenceEquals(player.Instance, ally.Instance))
                Receive(ally, AreaTime(ally));
    }

    static SummonedMinions.HolyRegeneration? StrongestHolyRegeneration(SummonedMinions state, double now) =>
        state.HolyRegenerations.Where(holy => now < holy.Until).MaxBy(holy => (holy.RatePerMinute, holy.Until));

    static void UpdateHolyRegenerationLocked(Player player, double now)
    {
        var state = player.Summons;
        state.HolyRegenerations.RemoveAll(holy => now >= holy.Until);
        var strongest = StrongestHolyRegeneration(state, now);
        var previous = state.VisibleHolyRegeneration;
        if (strongest == previous) return;
        state.VisibleHolyRegeneration = strongest;
        player.Area.Buffs.ClearRow(player.Id, 1181);
        if (strongest is not null)
            player.Area.Buffs.Set(player.Id, new(1181, strongest.Source, U68: Buff.Seconds(strongest.Until - now)));
        player.Minions.StatRevision++;
    }

    static double HolyRelicRecoveryBetween(GolemState.Golem minion, double from, double to) =>
        Math.Max(0, Math.Min(to, minion.HolyRegenerationUntil) - Math.Max(from, minion.HolyRegenerationSince))
            * minion.HolyRegenerationPerSecond;

    const double ReaperConsumeRange = 15;

    static bool ReaperConsumeLocked(Player player, GolemState.Golem reaper, double now)
    {
        if (reaper.Definition.Kind != "Reaper") return false;
        if (reaper.WrathUntil > 0 && now >= reaper.WrathUntil)
        {
            reaper.WrathUntil = 0;
            reaper.Gear.Clear(); reaper.InputHash = 0; player.Summons.RefreshAt = 0;
        }
        int effect = reaper.Monster.Life < reaper.Monster.MaxLife * .75 ? 12032 : 12033;
        if (effect == 12033 && (now < reaper.SummonedAt + 25 || now < reaper.WrathUntil)) return false;
        if (reaper.Abilities.FirstOrDefault(a => a.Effect == effect) is not { } consume || !GolemReady(reaper, consume, now)) return false;
        var from = reaper.Monster.Walk.Position(now);
        var meal = player.Golems.All.Values.Concat(player.Summons.Fighters.Values).Concat(player.Reservations.Fighters.Values)
            .Where(g => ReaperMealEligible(g, reaper, now, from)
                && (effect == 12032 || ReaperMealNearEnemy(player, reaper, g, now)))
            .MinBy(g => Dist(g.Monster.Walk.Position(now), from));
        if (meal is null) return false;
        GolemReserveLocked(player, reaper, consume, meal.Id, meal.Monster, meal.Monster.Walk.Position(now), now);
        return true;
    }

    static void ReaperConsumedLocked(Player player, GolemState.Golem reaper, GolemState.Action action, double now)
    {
        if (OwnedFighter(player, action.Target) is not { } meal
            || !ReferenceEquals(action.Victim, meal.Monster) || !GolemCurrent(player, meal)
            || !ReaperMealEligible(meal, reaper, now, reaper.Monster.Walk.Position(now))
            || action.Ability.Effect == 12033 && (now < reaper.WrathUntil || !ReaperMealNearEnemy(player, reaper, meal, now))) return;
        GolemDieLocked(player, meal, now, ownerConsumed: true);   // eaten by the owner's Reaper, not killed
        reaper.Monster.Life = (uint)Math.Min(reaper.Monster.MaxLife, reaper.Monster.Life + reaper.Monster.MaxLife / 2L);
        reaper.WrathUntil = now + GolemStat(action.Ability.Stats, Stat.BaseSkillEffectDuration) / 1000d;
        reaper.Gear = new() { [Stat.AttackSpeedPlusPct] = 20, [Stat.BaseMovementVelocityPlusPct] = 20, [Stat.BaseSkillAreaOfEffectPlusPct] = 40, [Stat.BaseActorScalePlusPct] = 10 };
        reaper.InputHash = 0; player.Summons.RefreshAt = 0;
        player.Minions.OutputQueue.Add(new([], "Reaper consumed allied minion", reaper.Id, reaper.Monster, PlayerMinions.OutputKind.Life));
        player.Area.Buffs.Set(reaper.Id, new(1870, reaper.Id, U68: Buff.Seconds(Math.Max(0.1, reaper.WrathUntil - now))));
    }

    static bool ReaperMealEligible(GolemState.Golem meal, GolemState.Golem reaper, double now, (int X, int Y) from) =>
        meal != reaper && meal.Definition.Kind is not ("Reaper" or "RagingSpirit") && !GolemIgnoresDots(meal)
        && meal.Monster.Effects[Stat.BaseCannotBeDamaged] == 0 && !meal.Monster.Dead && meal.Monster.Life > 0
        && Dist(meal.Monster.Walk.Position(now), from) <= ReaperConsumeRange;

    static bool ReaperMealNearEnemy(Player player, GolemState.Golem reaper, GolemState.Golem meal, double now)
    {
        var at = meal.Monster.Walk.Position(now);
        return player.Area.Monsters.Values.Any(m => MinionMayTarget(m)
            && Dist(m.Walk.Position(now), at) <= reaper.Monster.AggroRange);
    }
}
