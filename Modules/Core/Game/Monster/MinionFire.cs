using GameServer.Core.World;

public static partial class Game
{
    sealed class InfernalLegionField
    {
        public GameArea? Area;
        public double LastAt;
        public readonly HashSet<SpawnedMonster> Burning = [];
        public readonly Dictionary<uint, (SpawnedMonster Target, double Remainder)> Carry = new();
        public readonly HashSet<uint> SelfBuffed = [];
        public readonly HashSet<uint> ActiveOwnMinions = [];
        public readonly List<uint> StaleSelfBuffed = [];
        public readonly HashSet<uint> EnemyBuffed = [];
        public readonly HashSet<uint> ActiveBurningEnemies = [];
        public readonly List<uint> StaleEnemyBuffed = [];
        public readonly HashSet<uint> ClaimedByField = [];
        public readonly List<(uint Id, SpawnedMonster Target, (int X, int Y) At, GolemState.Golem Minion,
            double Dps)> OwnedTargets = [];
        public readonly List<uint> StaleCarry = [];
    }

    sealed class InfernalLegionSelfBurn { public double Carry; }

    public const string MinionInstabilityAo = "Metadata/Effects/Spells/monsters_effects/act3/experimenter/gore_explosion_fire.ao";

    static readonly RuleTable<Player, InfernalLegionField> InfernalLegionFields = new();
    static readonly RuleTable<GolemState.Golem, InfernalLegionSelfBurn> InfernalLegionSelfBurns = new();
    static readonly HashSet<int> MinionAreaDamageTags = [7, 28];

    static double MinionFireDamage(GolemState.Golem minion, double basis, bool damageOverTime) =>
        basis * MinionAreaDamageFactor(minion.Monster, DamageType.Fire, minion.Own, damageOverTime);

    static double MinionElementalArmyMore(IReadOnlyDictionary<uint, int>? own) =>
        Math.Max(0, 1 + (own?.GetValueOrDefault(Stat.SupportMinionTotemResistanceElementalDamagePlusPctFinal) ?? 0) / 100d);

    static double MinionAreaDamageFactor(SpawnedMonster minion, DamageType type,
        IReadOnlyDictionary<uint, int>? skill, bool damageOverTime = false, DamageTypeHistory? converted = null)
    {
        var effects = minion.Effects;
        var history = converted ?? DamageTypes.HistoryOf(type);
        long typedIncrease = (history & DamageTypeHistory.Elemental) != 0 ? effects[Stat.ElementalDamagePlusPct] : 0;
        foreach (var source in DamageTypes.ConversionOrder)
            if ((history & DamageTypes.HistoryOf(source)) != 0)
                typedIncrease += effects[source switch
                {
                    DamageType.Physical => Stat.PhysicalDamagePlusPct,
                    DamageType.Fire => Stat.FireDamagePlusPct,
                    DamageType.Cold => Stat.ColdDamagePlusPct,
                    DamageType.Lightning => Stat.LightningDamagePlusPct,
                    DamageType.Chaos => Stat.ChaosDamagePlusPct,
                    _ => throw new ArgumentOutOfRangeException(nameof(source)),
                }];
        long increased = (long)effects[Stat.DamagePlusPct] + effects[Stat.AreaDamagePlusPct] + typedIncrease;
        if (damageOverTime)
            increased += (long)effects[Stat.DamageOverTimePlusPct] + effects[Stat.BurnDamagePlusPct]
                + effects[Stat.FireDamageOverTimePlusPct];
        int Own(uint stat) => skill?.GetValueOrDefault(stat) ?? 0;
        var support = skill?.Select(p => (p.Key, p.Value)) ?? [];
        int Get(uint id) => Own(id) != 0 || effects[id] != 0 ? 1 : 0;
        if ((damageOverTime ? DamageStats.ProhibitedOverTime(type, Get) : DamageStats.Prohibited(type, Get))
            || GemSupportDamage.Prohibited(type, support)) return 0;
        if (!damageOverTime && DamageStats.HitProhibited(type, Get, spell: false, secondary: true)) return 0;
        // Infernal Legion burns without a hit. Keep the hit penalty on Minion Instability only.
        var applicable = damageOverTime
            ? support.Where(pair => pair.Key != Stat.SupportBetterAilmentsHitDamagePlusPctFinal
                && pair.Key != Stat.SupportCrueltyHitDamagePlusPctFinal) : support;
        var (general, typed) = GemSupportDamage.Multipliers(history, applicable, MinionAreaDamageTags);
        double factor = Math.Max(0, 1 + increased / 100d) * general * typed
            * Math.Max(0, 1 + Own(Stat.ActiveSkillMinionDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Own(Stat.SupportMinionDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + effects[Stat.NecromancerMinionDamagePlusPctFinal] / 100d);
        if ((history & DamageTypeHistory.Elemental) != 0)
            factor *= MinionElementalArmyMore(skill);
        if (damageOverTime)
            factor *= Math.Max(0, 1 + ((double)effects[Stat.DotMultiplierPlus] + effects[Stat.FireDotMultiplierPlus]) / 100d)
                * DamageFactor(Own(Stat.SupportBurningDamagePlusPctFinal))
                * DamageFactor(Own(Stat.SupportEfficacyDamageOverTimePlusPctFinal))
                * DamageFactor(Own(Stat.SupportRapidDecayDamageOverTimePlusPctFinal));
        return factor;
    }

    static double MinionFireRadius(GolemState.Golem minion, double basis) =>
        basis * Math.Sqrt(Math.Max(0, 1 + minion.Monster.Effects[Stat.BaseSkillAreaOfEffectPlusPct] / 100d));

    internal static int InfernalLegionSelfDamage(GolemState.Golem minion, double elapsed, double taken)
    {
        int coefficient = GolemStat(minion.Own, Stat.MinionFireDamagePctOfMaximumLifeTakenPerMinute)
            + (minion.Definition.Kind == "Zombie" ? GolemStat(minion.Player, Stat.RaisedZombiesFireDamagePctOfMaximumLifeTakenPerMinute)
            : minion.Definition.Kind is "Skeleton" or "VaalSkeleton" ? GolemStat(minion.Player, Stat.SummonedSkeletonsFireDamagePctOfMaximumLifeTakenPerMinute) : 0);
        if (coefficient <= 0 || elapsed <= 0 || taken <= 0) return 0;
        var state = InfernalLegionSelfBurns.GetOrCreateValue(minion);
        double total = state.Carry + minion.Monster.MaxLife * (coefficient / 6000d) * elapsed * taken
            * GolemMeatShieldDamageFactor(minion);
        int damage = (int)Math.Min(int.MaxValue, Math.Floor(total));
        state.Carry = total - Math.Floor(total);
        return damage;
    }

    internal static void InfernalLegionTickLocked(Player player, double now)
    {
        List<(uint Owner, GolemState.Golem Minion, (int X, int Y) At, double Radius, double Dps)>? fields = null;
        void AddFields(Player owner)
        {
            if (owner.PlayerLife == 0 || InTown(owner)) return;
            foreach (var minion in UtilityFighters(owner))
            {
                int basis = GolemStat(minion.Own, Stat.SupportMinionInstabilityMinionBaseFireAreaDamagePerMinute);
                if (basis <= 0) continue;
                double dps = MinionFireDamage(minion, basis / 60d, damageOverTime: true)
                    * MinionTacticsBaseDamage(owner, minion, now, minion.Player)
                    * LoyalFewDamageDealt(owner, minion.Player, now)
                    * DoedreSewers.MinionDamageFactor(owner) * MapMinionDamageFactor(owner);
                if (dps <= 0) continue;
                var at = minion.Monster.Walk.Position(now);
                double radius = MinionFireRadius(minion, 15 + GolemStat(minion.Own, Stat.InfernalLegionMinionsHaveBurningEffectRadiusPlus));
                (fields ??= []).Add((owner.Id, minion, at, radius, dps));
            }
        }
        AddFields(player);
        if (fields is null)
        {
            if (InfernalLegionFields.TryGetValue(player, out var cleared))
            {
                if (ReferenceEquals(cleared.Area, player.Area))
                {
                    foreach (uint selfId in cleared.SelfBuffed)
                        player.Area.Buffs.Clear(selfId, 1404, player.Id);
                    foreach (uint enemyId in cleared.EnemyBuffed)
                        player.Area.Buffs.Clear(enemyId, 1403, player.Id);
                }
                InfernalLegionFields.Remove(player);
            }
            return;
        }
        if (!InfernalLegionFields.TryGetValue(player, out var state) || !ReferenceEquals(state.Area, player.Area))
        {
            state = InfernalLegionFields.GetOrCreateValue(player);
            state.Area = player.Area;
            state.LastAt = now;
            state.Burning.Clear();
            state.Carry.Clear();
            state.SelfBuffed.Clear();
            state.EnemyBuffed.Clear();
            return;
        }
        var activeOwnMinions = state.ActiveOwnMinions;
        activeOwnMinions.Clear();
        foreach (var f in fields)
            if (f.Owner == player.Id)
            {
                activeOwnMinions.Add(f.Minion.Id);
                state.SelfBuffed.Add(f.Minion.Id);
                player.Area.Buffs.Keep(f.Minion.Id, new(1404, player.Id));
            }
        var staleSelfBuffed = state.StaleSelfBuffed;
        staleSelfBuffed.Clear();
        foreach (uint bufferedId in state.SelfBuffed)
            if (!activeOwnMinions.Contains(bufferedId))
                staleSelfBuffed.Add(bufferedId);
        foreach (uint staleId in staleSelfBuffed)
        {
            state.SelfBuffed.Remove(staleId);
            player.Area.Buffs.Clear(staleId, 1404, player.Id);
        }
        double elapsed = Math.Max(0, now - state.LastAt);
        state.LastAt = Math.Max(state.LastAt, now);
        if (elapsed == 0) return;
        state.Burning.Clear();
        var activeBurningEnemies = state.ActiveBurningEnemies;
        activeBurningEnemies.Clear();
        foreach (var owner in player.Instance?.PlayersExcept(player.Id) ?? [])
            if (!owner.Closed && owner.Instance == player.Instance) AddFields(owner);
        fields.Sort((a, b) => a.Dps == b.Dps ? a.Owner.CompareTo(b.Owner) : b.Dps.CompareTo(a.Dps));
        var claimed = state.ClaimedByField;
        claimed.Clear();
        var ownedTargets = state.OwnedTargets;
        ownedTargets.Clear();
        int maxRadius = AreaMaxMonsterRadius(player.Area);
        for (int fi = 0; fi < fields.Count; fi++)
        {
            var f = fields[fi];
            foreach (var (id, target) in player.Area.MonstersNear(f.At, f.Radius + maxRadius, now))
            {
                if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.NonTargetable
                    || target.Asleep) continue;
                if (Dist(f.At, target.Walk.Position(now)) > f.Radius + LivingCollision.Size(target)) continue;
                if (claimed.Add(id) && f.Owner == player.Id)
                    ownedTargets.Add((id, target, f.At, f.Minion, f.Dps));
            }
        }
        ownedTargets.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        for (int ti = 0; ti < ownedTargets.Count; ti++)
        {
            var (id, target, fieldAt, fieldMinion, fieldDps) = ownedTargets[ti];
            if (target.Dead || target.Life == 0 || player.Area.Monsters.GetValueOrDefault(id) != target) continue;
            state.Burning.Add(target);
            activeBurningEnemies.Add(id);
            state.EnemyBuffed.Add(id);
            player.Area.Buffs.Keep(id, new(1403, player.Id));
            double total = fieldDps * elapsed * MonsterDotTakenOver(target, DamageType.Fire, now - elapsed, now, now);
            if (state.Carry.TryGetValue(id, out var carry) && ReferenceEquals(carry.Target, target)) total += carry.Remainder;
            int damage = (int)Math.Min(int.MaxValue, Math.Floor(total));
            state.Carry[id] = (target, total - Math.Floor(total));
            if (damage == 0) continue;
            uint lifeBefore = target.Life;
            uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, target);
            int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, target, damage, chaos: false, AreaTime(player));
            bool stageStarts = false;
            if (lifeDamage > 0)
            {
                using var _ = new FloorDamageScope(FloorDamageSource.Proxy(player));
                (target.Life, stageStarts) = TakeOwnerDamageLocked(player, target, lifeDamage);
            }
            if (!target.EntranceGrace && !target.NonTargetable) target.Aggro = target.Life > 0;
            if (target.Life == 0)
            {
                target.Dead = true;
                activeBurningEnemies.Remove(id);
                CleanupDeadMonsterLocked(player.Area, id, target);
                CollectVaalSoulAtDeathLocked(player, target);
                OwnedKillLocked(target, 0);
                TriggerElementalRelicLocked(player, target, hit: false, killed: true, fieldAt);
            }
            else if (target.Life == 1) OwnedKillLocked(target, 1);
            ReportMonsterDotLocked(player, id, target, DamageType.Fire, damage, lifeBefore, shieldBefore, now);
            if (stageStarts) CommitBossStage(player, id, target, now);
            CommitAcceptedHitLocked(player, id, target, new(target.Life, false), damage, now,
                "Infernal Legion", playerKill: false, damageOverTime: true, killerId: fieldMinion.Id);
            if (target.Life == 0)
                ResolveCursedMinionKillLocked(player, id, target, fieldMinion.Monster, fieldMinion.Own, now);
        }
        var staleEnemyBuffed = state.StaleEnemyBuffed;
        staleEnemyBuffed.Clear();
        foreach (uint enemyId in state.EnemyBuffed)
            if (!activeBurningEnemies.Contains(enemyId))
                staleEnemyBuffed.Add(enemyId);
        foreach (uint staleId in staleEnemyBuffed)
        {
            state.EnemyBuffed.Remove(staleId);
            player.Area.Buffs.Clear(staleId, 1403, player.Id);
        }
        var staleCarry = state.StaleCarry;
        staleCarry.Clear();
        foreach (var (id, carry) in state.Carry)
            if (carry.Target.Dead || player.Area.Monsters.GetValueOrDefault(id) != carry.Target) staleCarry.Add(id);
        for (int i = 0; i < staleCarry.Count; i++)
            state.Carry.Remove(staleCarry[i]);
    }

    internal static bool MinionInstabilityLocked(Player player, GolemState.Golem minion, double now)
    {
        var monster = minion.Monster;
        if (monster.Dead || monster.Life == 0 || monster.Life * 2L > monster.MaxLife || GolemIgnoresDots(minion)) return false;
        int percent = GolemStat(minion.Player, Stat.MinionsExplodeOnLowLifeMaximumLifePctToDeal);
        if (GolemStat(minion.Player, Stat.KeystoneMinionInstability) > 0) percent = Math.Max(percent, 33);
        var affliction = monster.Life * 5L <= monster.MaxLife && AfflictedMinions.TryGetValue(minion, out var active)
            ? active : null;
        if (percent <= 0 && affliction is null) return false;
        var at = monster.Walk.Position(now);
        if (percent <= 0)
        {
            GolemDieLocked(player, minion, now);
            ExplodeAfflictionLocked(player, minion, affliction!.ExplosionPct, at, now);
            return true;
        }
        double radius = MinionFireRadius(minion, 22)
            * SkillArea.RadiusMultiplier(monster.Effects[Stat.SupportConcentratedEffectSkillAreaOfEffectPlusPctFinal]);
        double basis = monster.MaxLife * (percent / 100d);
        double loyalFewMore = LoyalFewDamageDealt(player, minion.Player, now);
        double areaMore = loyalFewMore * DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        var basePacket = DamagePacket.Of(DamageType.Fire, basis, basis);
        foreach (var type in DamageTypes.ConversionOrder)
        {
            var (low, high) = type switch
            {
                DamageType.Physical => (Stat.GlobalMinimumAddedPhysicalDamage, Stat.GlobalMaximumAddedPhysicalDamage),
                DamageType.Fire => (Stat.GlobalMinimumAddedFireDamage, Stat.GlobalMaximumAddedFireDamage),
                DamageType.Cold => (Stat.GlobalMinimumAddedColdDamage, Stat.GlobalMaximumAddedColdDamage),
                DamageType.Lightning => (Stat.GlobalMinimumAddedLightningDamage, Stat.GlobalMaximumAddedLightningDamage),
                DamageType.Chaos => (Stat.GlobalMinimumAddedChaosDamage, Stat.GlobalMaximumAddedChaosDamage),
                _ => throw new ArgumentOutOfRangeException(nameof(type)),
            };
            int min = monster.Effects[low];
            int max = monster.Effects[high];
            if (max != 0) basePacket = basePacket.Add(type, new(min, max));
        }
        var conversion = new DamageConversion();
        int elemental = monster.Effects[Stat.ElementalDamagePctToAddAsChaos];
        int nonChaos = monster.Effects[Stat.NonChaosDamageToAddAsChaosDamagePct];
        foreach (var type in DamageTypes.ConversionOrder)
        {
            int gain = nonChaos + (DamageTypes.IsElemental(type) ? elemental : 0);
            if (gain > 0 && type != DamageType.Chaos) conversion.AddGain(type, DamageType.Chaos, gain);
        }
        var damagePacket = DamagePacket.Empty;
        foreach (var path in conversion.Trace(basePacket))
            damagePacket = damagePacket.Add(path.Type, path.Range.Scale(areaMore
                * MinionAreaDamageFactor(monster, path.Type, minion.Own, converted: path.History)));
        var ignite = damagePacket[DamageType.Fire].Max > 0
            ? MinionInstabilityIgnite(minion, basePacket[DamageType.Fire].Scale(loyalFewMore)) : MonsterIgnites.Settings.None;
        int cannotPenetrate = monster.Mods.Effects[Stat.CannotPenetrateOrIgnoreElementalResistances];
        var basePenetration = Penetration.Of(monster.Mods.Effects.Stats, Stats, attack: false);
        int cursedPen = cannotPenetrate == 0 ? GolemStat(minion.Player, Stat.MinionsPenetrateElementalResistancesPctVsCursedEnemies) : 0;
        var rng = AreaRng(player);
        // Same sources as the minion's melee hits: its own stats, its linked supports, and Kingmaker's nearby aura.
        var cull = Cull.Of(monster.Mods.Effects.Stats, minion.Own, critical: false, spell: false, weaponHit: false);
        cull = cull with
        {
            Threshold = Math.Max(cull.Threshold, MinionCullLocked(player, minion, at, now).Threshold),
            MinionRecipient = minion,
        };
        GolemDieLocked(player, minion, now);
        if (affliction is not null) ExplodeAfflictionLocked(player, minion, affliction.ExplosionPct, at, now);
        if (TakeExplosionArt(player, now))
            QueueExplosionEffect(player, at, MinionInstabilityAo, "Minion Instability explosion");
        foreach (var (id, target) in SnapshotMonstersNear(player.Area, at, radius, now))
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.NonTargetable || target.Asleep
                || Dist(target.Walk.Position(now), at) > radius + LivingCollision.Size(target)) continue;
            var added = PoachersAddedPhysical(target, now);
            int physical = added.IsZero ? 0 : added.Scale(MinionAreaDamageFactor(monster, DamageType.Physical, minion.Own) * loyalFewMore).Roll(rng);
            double nearby = MeatShieldDamage(player, minion.Own, target, now);
            var contact = damagePacket.Select((_, range) =>
            {
                if (range.Min == range.Max) return range;
                int rolled = range.Roll(rng);
                return new(rolled, rolled);
            }).Add(DamageType.Physical, new(physical, physical)).Scale(nearby);
            var penetration = cursedPen != 0 && target.HasCurses && target.Curses.HasActive(now)
                ? new Penetration.PerType(basePenetration.Fire + cursedPen, basePenetration.Cold + cursedPen,
                    basePenetration.Lightning + cursedPen, basePenetration.Chaos, basePenetration.ColdVsChilled)
                : basePenetration;
            if (IsPrey(player, minion.Own, id, target, now))
                contact = contact.Scale(Math.Max(0, 1 + GolemStat(minion.Own,
                    Stat.SupportMinionFocusFireDamagePlusPctFinalVsFocussedTarget) / 100d));
            bool critical = monster.Effects[Stat.AlwaysCrit] != 0 && monster.Effects[Stat.Of("cannot_crit")] == 0
                && !target.Effects.CannotBeCrit;
            if (critical && !target.Effects.NoExtraCriticalDamage)
                contact = contact.Scale(1.3 + (monster.Effects[Stat.BaseCriticalStrikeMultiplierPlus]
                    + monster.Effects[Stat.Of("critical_strike_multiplier_+")]
                    + target.Curses[Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf]) / 100d);
            var mitigated = MitigateMonsterHit(target, contact, now, penetration,
                cannotPenetrateOrIgnore: cannotPenetrate, random: rng);
            int damage = MonsterTakesMitigated(target, mitigated, spell: false, now);
            var impale = MinionExplosionImpaleContact(minion, target, contact, now, rng);
            if (damage <= 0 || !CommitMinionFireDamage(player, id, target, damage, at, now, "Minion Instability", minion, cull,
                impale: impale, critical: critical, breakdown: mitigated, onAccepted: Ignite)) continue;
            FeedingFrenzyOnHitLocked(player, minion, now);
            if (target.Life > 0 && !target.Dead)
                WitherOnHitLocked(target, stat => monster.Effects[stat], now, rng, minion.Id);

            // A killing hit ignites the corpse too, unless it shattered.
            void Ignite()
            {
                if (ignite.Max > 0
                    && IgniteOnHitLocked(player, id, target, ignite.ScaleDamage(nearby) with { KillCreditOnly = true },
                        critical, now, default, out _,
                        playerIgnite: false, ailmentOwned: false, spreadsOnKill: false) is { } ignitePackets)
                    foreach (var packet in ignitePackets)
                        player.Minions.OutputQueue.Add(new(packet, "Minion Instability ignite", id, target));
            }
        }
        return true;
    }

    static MonsterIgnites.Settings MinionInstabilityIgnite(GolemState.Golem minion, DamageRange basis)
    {
        var effects = minion.Monster.Effects;
        int Own(uint stat) => minion.Own.GetValueOrDefault(stat);
        if (GemSupportDamage.Prohibited(DamageType.Fire, minion.Own.Select(p => (p.Key, p.Value))))
            return MonsterIgnites.Settings.None;
        bool spiritAlwaysIgnites = minion.Definition.Kind == "RagingSpirit"
            && GolemStat(minion.Player, Stat.RagingSpiritsAlwaysIgnite) != 0;
        int MinionStat(uint name)
        {
            int value = effects[name];
            if (name == Stat.BaseChanceToIgnitePct)
            {
                value = ActorScale.Saturate((long)value + effects[Stat.ChanceToIgnitePct]);
                if (spiritAlwaysIgnites) value = Math.Max(100, value);
            }
            return value;
        }
        double more = Math.Max(0, 1 + Own(Stat.ActiveSkillMinionDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + Own(Stat.SupportMinionDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + effects[Stat.NecromancerMinionDamagePlusPctFinal] / 100d);
        more *= MinionElementalArmyMore(minion.Own);
        var rows = AilmentPanelStats.Compute(new("secondary", false),
            DamagePacket.Empty.Add(DamageType.Fire, basis.Scale(more)), new DamageConversion(), MinionStat);
        return WithIgniteSpread(IgniteSettingsFrom(rows, "secondary", MinionStat),
            effects.Stats, null, spell: false, "secondary", includeActorBaseArea: true);
    }

    static ImpaleContact? MinionExplosionImpaleContact(GolemState.Golem minion, SpawnedMonster target,
        DamagePacket rolled, double now, Random random)
    {
        double physical = target.Effects.IsImmuneTo(DamageType.Physical) ? 0 : rolled[DamageType.Physical].Min;
        bool existing = target.Impale.Stacks > 0;
        if (physical <= 0 && !existing) return null;
        var stats = minion.Monster.Effects.Stats;
        ImpaleRules rules = WithRingImpaleDuration(ImpaleStats.FromSecondaryHit(stats, minion.Own), stats);
        return existing || rules.Base.Chance > 0 ? new(physical, now, rules, random) : null;
    }

    static bool CommitMinionFireDamage(Player player, uint id, SpawnedMonster target, int damage,
        (int X, int Y) at, double now, string effect, GolemState.Golem minion, Cull cull = default,
        ImpaleContact? impale = null, DamagePacket? breakdown = null, bool critical = false, Action? onAccepted = null)
    {
        if (MinionIgniteKillRule(PlayerStatValues(player), target, now).CannotKill)
            cull = cull with { CannotKill = true };
        int chaosDamage = breakdown is { } b ? MonsterHitChaosDamage(target, b, spell: false, now, damage) : 0;
        if (ApplyTypedMonsterHitLocked(player, target, damage, chaosDamage, allyAt: at, cull: cull,
            critical: critical, breakdown: breakdown, singleType: breakdown is null ? DamageType.Fire : null, impale: impale) is not { } hit) return false;
        if (hit.StageStarts)
        {
            CommitBossStage(player, id, target, now);
            hit = hit with { StageStarts = false };
        }
        else if (hit.Life == 0)
            ShatterKilledLocked(player, id, target, Act9To10Encounters.EmptyStats, minion.Own, now, AreaRng(player),
                owned: false, sourceEffect: -1, chillsCauseShattering: false);
        // Before the kill is committed: a kill credited to the player (Gravebind) reads the corpse's ailments there.
        onAccepted?.Invoke();
        CommitMinionHitLocked(player, id, target, hit, damage, now, effect, source: minion.Monster, skill: minion.Own, fighter: minion, secondary: true);
        return true;
    }
}
