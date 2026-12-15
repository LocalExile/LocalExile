using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed record MinionHitProfile(MonsterIgnites.Settings Ignite, MonsterIgnites.Settings Bleed,
        MonsterPoisons.Settings Poison, int PoisonChance, int AdditionalPoisons, Penetration.PerType Penetration,
        DamagePacket LifeLeech, DamagePacket ShieldLeech, GolemState.Ability? AgainstIgnited = null)
    {
        public GolemState.Ability? AgainstPierced { get; init; }
        public GolemState.Ability? AgainstBlinded { get; init; }
        public DamageRange AddedPhysicalAgainstBleeding { get; init; }
        public GolemState.Ability? AgainstAbyssal { get; init; }
        public Func<DamageRange, DamageRange, DamageRange, int, DamageRange, DamagePacket>? HitWithAddedDamage { get; init; }
    }
    static readonly RuleTable<GolemState.Ability, MinionHitProfile> MinionHitProfiles = new();

    static DamagePacket MinionHitAgainst(GolemState.Ability ability, MinionHitProfile? profile,
        SpawnedMonster target, double now, DamageRange addedFire = default, DamageRange addedPhysical = default, DamageRange addedChaos = default, int hitIncrease = 0, DamageRange addedLightning = default)
    {
        if (profile?.HitWithAddedDamage is not { } resolve) return ability.Attack.Damage;
        var added = PoachersAddedPhysical(target, now).Add(addedPhysical);
        if (!profile.AddedPhysicalAgainstBleeding.IsZero && target.Bleeds.IgnitedAt(now))
            added = added.Add(profile.AddedPhysicalAgainstBleeding);
        if (added.IsZero && addedFire.IsZero && addedChaos.IsZero && addedLightning.IsZero && hitIncrease == 0) return ability.Attack.Damage;
        var hit = resolve(added, addedFire, addedChaos, hitIncrease, addedLightning);
        return MinionDamageScalings.TryGetValue(ability, out var scaling) && scaling.HitMore != 1
            ? hit.Scale(scaling.HitMore) : hit;
    }

    static Penetration.PerType MinionCursedEnemyPenetration(Penetration.PerType penetration, SpawnedMonster target,
        double now, int extra) => extra != 0 && target.HasCurses && target.Curses.HasActive(now)
        ? new(penetration.Fire + extra, penetration.Cold + extra, penetration.Lightning + extra,
            penetration.Chaos, penetration.ColdVsChilled) : penetration;

    static void MinionExposureOnHitLocked(IReadOnlyDictionary<uint, int> skillStats, SpawnedMonster target,
        DamagePacket mitigated, double now, Random random)
    {
        int chance = GolemStat(skillStats, Stat.Of("minions_inflict_exposure_on_hit_%_chance"));
        if (chance <= 0) return;
        var effects = target.Effects;
        if (effects[Stat.Of("immune_to_exposure")] != 0) return;
        int element = -1;
        double highest = 0;
        for (int i = 0; i < ExposureTypes.Length; i++)
        {
            var type = ExposureTypes[i];
            double amount = mitigated[type].Min * (100 + ElementalHitTakenPercent(effects, target, type, now));
            if (amount <= highest) continue;
            element = i;
            highest = amount;
        }
        if (element >= 0 && RandomRolls.Chance(chance, 100, random))
            Expose(target, element, DefaultExposure, now);
    }

    static int RecentMinionSkillIgnites(GolemState.Golem minion, int effect, double now)
    {
        if (minion.RecentSkillIgnites?.GetValueOrDefault(effect) is not { } ignites) return 0;
        while (ignites.TryPeek(out double at) && at <= now - RecentEvents.WindowSeconds) ignites.Dequeue();
        return ignites.Count;
    }

    static void MinionAilmentsLocked(Player player, GolemState.Golem minion, GolemState.Ability ability,
        IReadOnlyDictionary<uint, int> own, uint id, SpawnedMonster target, bool critical, double now, double factor,
        bool controlledBlaze, int recentIgnites)
    {
        if (!MinionHitProfiles.TryGetValue(ability, out var profile)) return;
        ApplyMinionAilmentsLocked(player, minion, ability.Effect, own, id, target, critical, now, profile, factor,
            controlledBlaze, recentIgnites, attackHit: !ability.Attack.Spell && !ability.Attack.Secondary);
    }

    static void ApplyMinionAilmentsLocked(Player player, GolemState.Golem minion, int effect,
        IReadOnlyDictionary<uint, int> own, uint id, SpawnedMonster target, bool critical, double now,
        MinionHitProfile profile, double factor = 1, bool controlledBlaze = false, int recentIgnites = 0,
        bool attackHit = false)
    {
        if (factor != 1)
        {
            MonsterIgnites.Settings Scale(MonsterIgnites.Settings s) => s with
            { Min = s.Min * factor, Max = s.Max * factor, CriticalMin = s.CriticalMin * factor, CriticalMax = s.CriticalMax * factor };
            var poison = profile.Poison;
            profile = profile with { Ignite = Scale(profile.Ignite), Bleed = Scale(profile.Bleed),
                Poison = poison with { Min = poison.Min * factor, Max = poison.Max * factor,
                    CriticalMin = poison.CriticalMin * factor, CriticalMax = poison.CriticalMax * factor } };
        }
        var packets = new List<byte[]>();
        var loot = KillLootSupport.Read(own);
        double igniteMore = controlledBlaze ? ControlledBlazeIgniteFactor(
            GolemStat(own, Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinal),
            GolemStat(own, Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinalMaximum), recentIgnites) : 1;
        bool alwaysIgnites = minion.Monster.Effects[Stat.AlwaysIgniteWhileBurning] != 0
            && BurningTarget(player, minion.Monster, now);
        var ignite = profile.Ignite with
        {
            Loot = loot,
            Chance = alwaysIgnites && minion.Monster.Effects[Stat.NeverIgnite] == 0
                ? 100 : ActorScale.Saturate((long)profile.Ignite.Chance + target.Effects[Stat.ChanceToBeIgnitedPct]),
            Seconds = profile.Ignite.Seconds * MonsterIgnites.SelfDuration(n => target.Effects[n]),
            Min = profile.Ignite.Min * igniteMore, Max = profile.Ignite.Max * igniteMore,
            CriticalMin = profile.Ignite.CriticalMin * igniteMore, CriticalMax = profile.Ignite.CriticalMax * igniteMore,
        };
        if (target.Ignites.TryApply(ignite, critical, now,
            ActorScale.Saturate((long)target.Effects[Stat.AvoidIgnitePct] + target.Effects[Stat.BaseAvoidIgnitePct]
                + target.Effects[Stat.AvoidAllElementalStatusPct]),
            CannotBeIgnited(target.Effects), AreaRng(player)))
        {
            if (controlledBlaze)
            {
                var skills = minion.RecentSkillIgnites ??= [];
                if (!skills.TryGetValue(effect, out var ignites)) skills.Add(effect, ignites = new());
                ignites.Enqueue(now);
            }
            if (attackHit && minion.Monster.Effects[Stat.GainFrenzyChargeIfAttackIgnites] != 0)
                GrantMinionChargeLocked(player, minion, ChargeType.Frenzy, 1, now);
            int recoverPct = minion.Monster.Effects[Stat.RecoverPctMaximumLifeOnEnemyIgnited];
            if (recoverPct > 0)
                RecoverMinionLifeLocked(player, minion, (long)minion.Monster.MaxLife * recoverPct / 100);
            player.Area.ActiveIgniteMonsters.Add(id);
            player.Area.RecentlyIgnitedMonsters.Add(id);
            ApplyIgniteFirePenaltyLocked(target, ignite, now);
            ShowDotBuffLocked(player, id, target.Ignites, IgnitedBuffRow, now);
        }
        if (BleedOnHitLocked(player, id, target, profile.Bleed with { Loot = loot }, critical, now,
            reflect: false, playerOwned: false, attackHit: attackHit)
            is { } bleeding) packets.AddRange(bleeding);
        int poisonChance = profile.PoisonChance;
        if (target.HasCurses && target.Curses.HasActive(now))
            poisonChance = ActorScale.Saturate((long)poisonChance + minion.Monster.Effects[Stat.ChanceToPoisonPctVsCursedEnemies]);
        if (profile.Poison.Seconds > 0 && poisonChance > 0 && RandomRolls.Chance(poisonChance, 100, AreaRng(player))
            && !CannotBePoisoned(target.Effects) && !RandomRolls.Chance(AvoidPoisonPct(target.Effects), 100, AreaRng(player)))
        {
            var p = profile.Poison;
            double min = critical ? p.CriticalMin : p.Min, max = critical ? p.CriticalMax : p.Max;
            double dps = min + (Math.Max(min, max) - min) * AreaRng(player).NextDouble();
            if (ApplyHitPoisonsLocked(target.Poisons, now, dps, p.Seconds * MonsterPoisons.SelfDuration(n => target.Effects[n]),
                profile.AdditionalPoisons, out _, loot: loot, owner: player))
                player.Area.ActivePoisonMonsters.Add(id);
        }
        foreach (var packet in packets) player.Minions.OutputQueue.Add(new(packet, null));
    }
}
