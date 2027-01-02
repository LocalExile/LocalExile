using System.Collections.Frozen;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

/// <summary>
/// The player's stats as ordered steps, each changing the stats the steps before it left (a <see cref="StatMap"/>). In an
/// area's frames each step is a rule of the player's stat graph (PlayerStatsCache.cs): it runs again only when a stat it
/// read changed before it or a change marks it (<see cref="PlayerStatStep"/>). Outside them, and for a fresh build, the
/// steps run in order on a plain map (<see cref="CharacterPlayerStatsSnapshot"/>).
/// <para>The character's own stats come first (the sources and what adds to them), then the class's attributes and pools,
/// which replace those ids, then the /set_stat replacements; the rest of the steps read the result.</para>
/// </summary>
public enum PlayerStatStep : byte
{
    Sources, Siphoning, SpiritCharges, CryMovement, Golems, Offerings, PanelDefaults, God, Auras, AuraPenetration, CatAspect,
    AvianCrab, Subscribers, ClassAttributes, OvercapCrit, BlockDamage, AttackSpeed, UtilityFlasks, SelfVulnerability,
    Onslaught, VaalPrevention, VaalAura, SpiritLeadership, TotemAura, Rage, Blind, UsingFlask, SoulEater, MaximumPoolItems,
    ActorScale, Recovery, TimedRecovery, Ward, TailPanels, Rampage, TailOffence, TailCritical, LeechingDefences, AuraRestriction, AlwaysHit, RecentHits, Resonance, ActiveEffectRules,
}

/// <summary>
/// What changed, as a caller of <c>SendCharacterStats</c> names it: the steps that read it run again in the next Stats
/// phase (<c>PlayerStatChangeReaders</c>), and the character panel is published once for the frame. What reaches the
/// stats only through CharacterStatSources is <see cref="Sources"/>; the pools are the caller's (a new Pools marks their
/// readers itself).
/// </summary>
public enum PlayerStatChange : byte
{
    /// <summary>Equipment, passives, jewels, level, tattoos, Pantheon, quest rewards: the steps that read the items,
    /// passives or pools (tracked inputs), and the sources.</summary>
    Build,
    /// <summary>A source CharacterStatSources folds in: charges, support gem buffs, links, guards, Hierophant, Slayer,
    /// conditional item stats.</summary>
    Sources,
    /// <summary>An aura, a stance or Petrified Blood on or off, or their reservation.</summary>
    Auras,
    /// <summary>A utility or recovery flask's effect.</summary>
    Flasks,
    /// <summary>The player's minions (golems, offerings, summon counts).</summary>
    Minions,
    /// <summary>Leech started or stopped.</summary>
    Leech,
    /// <summary>The player's elemental ailments.</summary>
    ElementalAilments,
    /// <summary>The damaging ailments on the player.</summary>
    IncomingAilments,
    /// <summary>/god.</summary>
    God,
    /// <summary>Only the panel: what changed is read when it is published (conditions the graph already tracks, a
    /// trap's degeneration, a revive).</summary>
    Panel,
    /// <summary>Trinity or Unholy Trinity resonance counters changed.</summary>
    Resonance,
}

public static partial class Game
{
    static int CorpsePactSpeed(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int perCorpse = stats.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctPerCorpseConsumedRecently);
        if (perCorpse <= 0) return 0;
        long cap = Math.Max(0, StatCaps.Of(StatCaps.CorpsePactSpeed, 200));
        if (cap == 0) return 0;
        long corpses = Math.Max(0L, player.RecentEvents.Amount(StatConditions.ConsumedCorpse, now));
        if (corpses == 0) return 0;
        if (corpses >= (cap + perCorpse - 1) / perCorpse) return (int)cap;
        return (int)(corpses * perCorpse);
    }

    /// <summary>What a step hands on that is not a stat: the recovery baseline (the Recovery step's).</summary>
    public sealed class PlayerStepOutputs
    {
        public double BaselineLifePerSecond;
        public double BaselineEnergyShieldFromLifePerSecond;
        public (long Flat, long Percent) TimedLifeRegeneration;
        /// <summary>The raw stats of the passives and items (CharacterStatSources) as the Sources step last summed them,
        /// published together with the clock/revision they were built at in one immutable snapshot.</summary>
        internal sealed record SourcesSnapshot(IReadOnlyDictionary<uint, int> Sources, long Revision, long Clock,
            int TattooRevision, HashSet<ushort> Clusters, int Level, PlayerInventories Items, long ItemChanges,
            long GemContent, long FlaskUses, int Thread, long OutsideRuns);
        internal SourcesSnapshot? SourcesState;
        /// <summary>The stats returned by <see cref="GameEvents.Stats"/> subscribers as the Subscribers step last ran,
        /// published with the <see cref="GameEvents.Stats"/> revision.</summary>
        internal sealed record SubscriberStatsSnapshot(IReadOnlyDictionary<uint, int> Stats, long Revision);
        internal SubscriberStatsSnapshot? SubscriberStatsState;
        /// <summary>The player's flask uses (<see cref="FlaskUsed"/>): the sources read the flask conditions.</summary>
        internal long FlaskUses;
        internal IReadOnlyDictionary<uint, int>? PlainSources;
        public IReadOnlyDictionary<uint, int>? Sources => PlainSources ?? Volatile.Read(ref SourcesState)?.Sources;
        internal sealed record TailHands(
            IReadOnlyList<InventoryItem> MainRow, IReadOnlyList<InventoryItem> OffRow,
            bool[] MainInactive, bool[] OffInactive,
            IReadOnlyDictionary<uint, int> MainLocal, IReadOnlyDictionary<uint, int> OffLocal,
            bool Moving, string? AttackEffectId);
        internal TailHands? PassTailHands;
    }

    static IReadOnlyDictionary<uint, int> PublishFrameSources(Player player, PlayerStepOutputs outputs)
    {
        // Seqlock validation: a provider changed while the sources were built cannot publish those sources under
        // the newer revision/clock. Retry a few times, then leave the cache invalid so CurrentFrameStatSources
        // rebuilds and mark Sources for the next Stats phase.
        for (int attempt = 0; ; attempt++)
        {
            long beforeClock = SourceRevisionClock.Value;
            long beforeRevision = PlayerSourceInputRevision(player);
            int beforeTattoo = player.Character.TattooRevision, passives = player.PassiveRevision;
            var clusters = player.Character.ClusterPassives;
            int level = player.Pools.Level;
            var items = ItemsOfUnread(player);
            long itemChanges = items.Changes, gemContent = items.GemContent;
            long flaskUses = Volatile.Read(ref outputs.FlaskUses), outsideRuns = GameEventOwners.OutsideRuns;
            var sources = CharacterStatSources(player).Stats;
            if (SourceRevisionClock.Value == beforeClock && PlayerSourceInputRevision(player) == beforeRevision
                && player.Character.TattooRevision == beforeTattoo && player.PassiveRevision == passives)
            {
                Volatile.Write(ref outputs.SourcesState,
                    new PlayerStepOutputs.SourcesSnapshot(sources, beforeRevision, beforeClock, beforeTattoo, clusters, level,
                        items, itemChanges, gemContent, flaskUses, Environment.CurrentManagedThreadId, outsideRuns));
                return sources;
            }
            if (attempt >= 2)
            {
                Volatile.Write(ref outputs.SourcesState, null);
                MarkPlayerStats(player, PlayerStatStep.Sources);
                return sources;
            }
        }
    }

    static readonly Action<Player, StatMap, PlayerStepOutputs>[] PlayerSteps = BuildPlayerSteps();

    static void AddTo(StatMap stats, uint key, long value) => stats[key] = ActorScale.Saturate(stats.GetValueOrDefault(key) + value);

    static Action<Player, StatMap, PlayerStepOutputs>[] BuildPlayerSteps()
    {
        var steps = new Action<Player, StatMap, PlayerStepOutputs>[Enum.GetValues<PlayerStatStep>().Length];
        void Step(PlayerStatStep step, Action<Player, StatMap, PlayerStepOutputs> run) => steps[(int)step] = run;
        static int GetIn(StatMap stats, uint name) => stats.GetValueOrDefault(name);

        // The character's own stats (BaseStats): every stat of the allocated passives and the active items, summed.
        Step(PlayerStatStep.Sources, (player, stats, outputs) =>
        {
            var sources = ReferenceEquals(outputs, runningFrame?.Outputs)
                ? PublishFrameSources(player, outputs)
                : outputs.PlainSources = CharacterStatSources(player).Stats;
            foreach (var (k, v) in sources)
                stats[k] = v;
            if (HasActiveItemRuleGrants)
            {
                double itemNow = AreaTime(player);
                double earliestItemGrantExpiry = double.PositiveInfinity;
                foreach (var (_, equipped) in EquipmentForStats(player))
                    if (!IsInactive(player, equipped.Id))
                    {
                        var itemGrantStats = ItemRuleStats(equipped.Item, itemNow, out double nextExpiry);
                        foreach (var (k, v) in itemGrantStats)
                            if (v != 0) AddTo(stats, k, v);
                        if (nextExpiry < earliestItemGrantExpiry) earliestItemGrantExpiry = nextExpiry;
                    }
                if (double.IsFinite(earliestItemGrantExpiry))
                    StatsChangeAt(earliestItemGrantExpiry, () => AreaTime(player));
            }
            if (GetIn(stats, Stat.ImmuneToStatusAilmentsWhileFocused) != 0 && GetIn(stats, Stat.HasFocus) != 0)
            {
                stats[Stat.ImmuneToElementalAilments] = 1;
                stats[Stat.ImmuneToBleeding] = 1;
                stats[Stat.ImmuneToPoison] = 1;
                AddTo(stats, Stat.AvoidAllElementalStatusPct, 100);
            }
            double now = AreaTime(player);
            if (HasChaoticMight(player, now, out double might))
            {
                AddTo(stats, Stat.PhysicalDamagePctToAddAsChaos, ChaoticMightPhysicalAsChaos);
                if (might > 0) StatsChangeIn(might);
            }
            AddDivinationBuffStats(player, stats, now);
            if (GetIn(stats, Stat.ImmuneToStatusAilments) != 0)
            {
                stats[Stat.ImmuneToElementalAilments] = 1;
                stats[Stat.ImmuneToScorch] = 1;
                stats[Stat.ImmuneToSap] = 1;
                stats[Stat.CannotGainBrittle] = 1;
                AddTo(stats, Stat.AvoidAllElementalStatusPct, 100);
            }
            if (GetIn(stats, Stat.MinionDamagePlusPctIfEnemyHitRecently) is int minionHitDamage and not 0
                && player.RecentEvents.Happened(OwnedEnemyHitRecently, now))
                AddTo(stats, Stat.MinionDamagePlusPct, minionHitDamage);
            if (GetIn(stats, Stat.TwoHandedMeleeAreaDamagePlusPct) is int twoHandArea and not 0
                && WeaponProfileFor(player, activeSet: true).TwoHandMelee)
                AddTo(stats, Stat.AreaDamagePlusPct, twoHandArea);
            if (MapModsOf(player) is { } map)
            {
                int attackSpeed = GetIn(stats, Stat.AttackSpeedPlusPctPerExplicitMapModAffectingArea);
                int attackDamage = GetIn(stats, Stat.AttackDamagePlusPctPerExplicitMapModAffectingArea);
                if (attackSpeed != 0 || attackDamage != 0)
                {
                    // Reconstituted area stats can lack the per-mod list. Fragments and quality never count.
                    int count = map.Get(Stat.MapNumberOfExplicitMods);
                    if (count == 0) count = MapRunOf(player)?.Mods.ExplicitMods.Count ?? 0;
                    if (count > 0 && attackSpeed != 0) AddTo(stats, Stat.AttackSpeedPlusPct, (long)attackSpeed * count);
                    if (count > 0 && attackDamage != 0) AddTo(stats, Stat.AttackDamagePlusPct, (long)attackDamage * count);
                }
                if (MapSkillCostPerUse(player) is int costPerUse and not 0)
                    AddTo(stats, Stat.BaseCostPlusPct, (long)ActorScale.Saturate(player.RecentEvents.Amount(StatConditions.UsedSkill, now)) * costPerUse);
                if (map.Get(Stat.MapPlayersDamagePlusPctFinalPerEquippedItem) is int damagePerItem and not 0)
                    AddTo(stats, Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap,
                        (long)damagePerItem * ItemsOf(player).EquipmentSnapshot().Count);
                AddTo(stats, Stat.MapPlayersNoRegenerationIncludingEs, map.Get(Stat.MapPlayersNoRegenerationIncludingEs));
                AddTo(stats, Stat.CannotInflictExposure, map.Get(Stat.MapPlayerCannotExpose));
                AddTo(stats, Stat.MapPlayerCannotRechargeEnergyShield, map.Get(Stat.MapPlayerCannotRechargeEnergyShield));
                AddTo(stats, Stat.MapPlayerLifeAndEsRecoverySpeedPlusPctFinal,
                    map.Get(Stat.MapPlayerLifeAndEsRecoverySpeedPlusPctFinal));
                AddTo(stats, Stat.MapPlayersSkillAreaOfEffectPlusPctFinal, map.Get(Stat.MapPlayersSkillAreaOfEffectPlusPctFinal));
                AddTo(stats, Stat.MapPlayerMaximumLeechRatePlusPct, map.Get(Stat.MapPlayerMaximumLeechRatePlusPct));
                AddTo(stats, Stat.BuffTimePassedPlusPctOnlyBuffCategory, map.Get(Stat.MapPlayerBuffTimePassedPlusPctOnlyBuffCategory));
                // Valdo's Ritual map mod: read with is_in_ritual by PetrifiedBlood.RecoveryCeilingPct.
                AddTo(stats, Stat.MapRitualCannotRecoverLifeOrEnergyShieldAboveXPct,
                    map.Get(Stat.MapRitualCannotRecoverLifeOrEnergyShieldAboveXPct));
                if (map.Get(Stat.MapPlayerActionSpeedPlusPctPerRecentSkillUse) != 0)
                    MarkLaterStep(player, PlayerStatStep.TailCritical);
            }
            // Their "recently" conditions change by themselves when an event ages out of its window.
            if (GetIn(stats, Stat.DamagePlusPctIfUsedTravelSkillRecently) is int travelDamage and not 0
                && player.RecentEvents.Happened(UsedTravelSkillRecently, now))
                AddTo(stats, Stat.DamagePlusPct, travelDamage);
            int perFreshShock = GetIn(stats, Stat.BurningDamagePlusPctPerNonShockedEnemyShockedRecentlyUpTo120Pct);
            if (perFreshShock > 0)
                AddTo(stats, Stat.BurnDamagePlusPct, Math.Min(120L,
                    Math.Min(120L, player.RecentEvents.Amount(ShockedUnshockedEnemy, now)) * perFreshShock));
            int minimumPerShockedKill = GetIn(stats, Stat.MinimumAddedLightningDamagePerShockedEnemyKilledRecently);
            int maximumPerShockedKill = GetIn(stats, Stat.MaximumAddedLightningDamagePerShockedEnemyKilledRecently);
            if (minimumPerShockedKill != 0 || maximumPerShockedKill != 0)
            {
                long recentShockedKills = player.RecentEvents.Amount(KilledShockedEnemyRecently, now);
                AddTo(stats, Stat.GlobalMinimumAddedLightningDamage, recentShockedKills * minimumPerShockedKill);
                AddTo(stats, Stat.GlobalMaximumAddedLightningDamage, recentShockedKills * maximumPerShockedKill);
            }
            if (GetIn(stats, Stat.ChaosDamagePlusPctPer100MaxManaUpTo80) is int chaosPerMana and not 0)
                AddTo(stats, Stat.ChaosDamagePlusPct, Math.Min(80L, (player.Pools.Mana / 100L) * chaosPerMana));
            if (GetIn(stats, Stat.AdditiveArmourModifiersApplyToEnergyShieldRechargeRateAtPctValue) is int rechargeShare and not 0)
                AddTo(stats, Stat.EnergyShieldRechargeRatePlusPct, (long)player.Pools.ArmourPct * rechargeShare / 100);
            if (GetIn(stats, Stat.AdditiveEvasionIncreaseModifiersApplyToSpellDamageAtPctValue) is int evasionSpellShare and not 0)
                AddTo(stats, Stat.SpellDamagePlusPct, (long)player.Pools.EvasionPct * evasionSpellShare / 100);
            int daggerSpeed = GetIn(stats, Stat.ProjectileSpeedPlusPctWithDaggers);
            int poisonMultiplier = GetIn(stats, Stat.PosionDamageOverTimeMultiplierPlusPctWhileWieldingClawsDaggers);
            if (daggerSpeed != 0 || poisonMultiplier != 0)
            {
                var weapons = WeaponProfileFor(player, activeSet: true);
                if (weapons.Dagger && daggerSpeed != 0) AddTo(stats, Stat.ProjectileSpeedPlusPct, daggerSpeed);
                if ((weapons.Dagger || weapons.Claw) && poisonMultiplier != 0)
                    AddTo(stats, Stat.PoisonDotMultiplierPlus, poisonMultiplier);
            }
            if (GetIn(stats, Stat.AdditiveLifeModifiersApplyToAttackDamageAt30PctValue) != 0)
                AddTo(stats, Stat.AttackDamagePlusPct, ((long)GetIn(stats, Stat.MaximumLifePlusPct)
                    + GetIn(stats, Stat.MaximumLifeManaAndEnergyShieldPlusPct)) * 30 / 100);
            if (GetIn(stats, Stat.AttackDamagePlusPctPer75ArmourOrEvasionOnShield) is int shieldDamage and not 0
                && ActiveShieldDefences(player) is { } shield)
                AddTo(stats, Stat.AttackDamagePlusPct, (long)((shield.Armour + shield.Evasion) / 75) * shieldDamage);
            if (GetIn(stats, Stat.CriticalMultiplierPlusPctPer10MaxEsOnShield) is int shieldCritMulti and not 0
                && ActiveShieldDefences(player) is { EnergyShield: > 0 } critShield)
                AddTo(stats, Stat.BaseCriticalStrikeMultiplierPlus, (long)(critShield.EnergyShield / 10) * shieldCritMulti);
            if (GetIn(stats, Stat.AdditiveEnergyShieldModifiersApplyToSpellDamageAt30PctValue) != 0)
                AddTo(stats, Stat.SpellDamagePlusPct, GetIn(stats, Stat.MaximumEnergyShieldPlusPct) * 30L / 100);
            int staffSocketLifeMana = GetIn(stats, Stat.MaximumLifeAndManaPlusPctIfRedAndBlueSocketOnStaff);
            int mainSocketArmourEvasion = GetIn(stats, Stat.ArmourAndEvasionPlusPctIfRedAndGreenSocketOnMainHandWeapon);
            if (staffSocketLifeMana != 0 || mainSocketArmourEvasion != 0)
            {
                var (staffRedBlue, mainRedGreen) = WeaponSocketMasteryFlags(player);
                if (staffRedBlue && staffSocketLifeMana != 0)
                {
                    AddTo(stats, Stat.MaximumLifePlusPct, staffSocketLifeMana);
                    AddTo(stats, Stat.MaximumManaPlusPct, staffSocketLifeMana);
                }
                if (mainRedGreen && mainSocketArmourEvasion != 0)
                    AddTo(stats, Stat.EvasionAndPhysicalDamageReductionRatingPlusPct, mainSocketArmourEvasion);
            }
            int arcaneSpellDmg = GetIn(stats, Stat.SpellDamagePlusPctWhileYouHaveArcaneSurge);
            int arcaneManaRegen = GetIn(stats, Stat.RegenerateXManaPerMinuteWhileYouHaveArcaneSurge);
            int arcaneAilmentImmune = GetIn(stats, Stat.ImmuneToElementalAilmentsWhileYouHaveArcaneSurge);
            if ((arcaneSpellDmg != 0 || arcaneManaRegen != 0 || arcaneAilmentImmune != 0) && ArcaneSurgeActive(player, now))
            {
                if (arcaneSpellDmg != 0) AddTo(stats, Stat.SpellDamagePlusPct, arcaneSpellDmg);
                if (arcaneManaRegen != 0) AddTo(stats, Stat.BaseManaRegenerationRatePerMinute, arcaneManaRegen);
                if (arcaneAilmentImmune != 0)
                {
                    stats[Stat.BaseImmuneToFreeze] = 1;
                    stats[Stat.BaseImmuneToChill] = 1;
                    stats[Stat.BaseImmuneToIgnite] = 1;
                    stats[Stat.BaseImmuneToShock] = 1;
                }
            }
            MasteryMechanics.ApplyManaModifiersToShockEffect(stats);
            ApplyUniqueTriggerPlayerStats(player, stats, now);
            ApplyUniqueHitPlayerStats(player, stats, now);
            if (TauntedKillDefence(player, stats, now) is not 0 and var taunted)
                AddTo(stats, Stat.EvasionAndPhysicalDamageReductionRatingPlusPct, taunted);
            if (GetIn(stats, Stat.EsRegenerationPerMinutePctWhileStationary) is int stationaryRegen and not 0
                && !player.Walk.Moving(now))
                AddTo(stats, Stat.BaseEnergyShieldRegenerationRatePerMinutePct, stationaryRegen);
            if (WeaponCriticalShieldRegeneration(player, now) is > 0 and var weaponCriticalRegen)
                AddTo(stats, Stat.BaseEnergyShieldRegenerationRatePerMinutePct, weaponCriticalRegen);
            if (GetIn(stats, Stat.EnergyShieldRegenerationPctPerMinuteIfEnemyCursedRecently) is int cursedRegen and not 0
                && player.RecentEvents.Happened(CursedEnemyRecently, now))
                AddTo(stats, Stat.BaseEnergyShieldRegenerationRatePerMinutePct, cursedRegen);
            if (GetIn(stats, Stat.EssenceDisplayElementalDamageTakenWhileNotMovingPlusPct) is int stationaryElemental and not 0
                && !player.Walk.Moving(now))
                AddTo(stats, Stat.ElementalDamageTakenPlusPct, stationaryElemental);
            if (player.ResourceEffectsState is ResourceEffectsState state
                && (state.Kalisa.Started || state.ReplicaKalisa.Started || state.FoulbornKalisa.Started)
                && ResourceEffectsCurrent(player, state))
            {
                int efficiency = GetIn(stats, Stat.BaseManaCostEfficiencyPlusPctFor2SecondsWhenYouSpend800Mana);
                int cost = GetIn(stats, Stat.ManaCostPlusPctFor2SecondsWhenYouSpend800Mana);
                if (KalisaRemaining(player, ref state.FoulbornKalisa, efficiency != 0 || cost != 0 ? 1 : 0) > 0)
                {
                    AddTo(stats, Stat.BaseManaCostEfficiencyPlusPct, efficiency);
                    AddTo(stats, Stat.ManaCostPlusPct, cost);
                    StatsChangeAt(state.FoulbornKalisa.Until, () => ResourceEffectsTime(player));
                }
                int crit = GetIn(stats, Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana);
                int area = GetIn(stats, Stat.GainAreaOfEffectPlusPctFor2SecondsWhenYouSpend800Mana);
                if (KalisaRemaining(player, ref state.Kalisa, crit) > 0)
                {
                    AddTo(stats, Stat.AdditionalBaseCriticalStrikeChance, crit);
                    StatsChangeAt(state.Kalisa.Until, () => ResourceEffectsTime(player));
                }
                if (KalisaRemaining(player, ref state.ReplicaKalisa, area) > 0)
                {
                    AddTo(stats, SkillArea.BaseIncreased, area);
                    StatsChangeAt(state.ReplicaKalisa.Until, () => ResourceEffectsTime(player));
                }
            }
            if (GetIn(stats, Stat.AreaOfEffectPlusPctForYouAndMinionsIfConsumedCorpseRecently) is int corpseArea and not 0
                && player.RecentEvents.Happened(StatConditions.ConsumedCorpse, now))
                AddTo(stats, SkillArea.BaseIncreased, corpseArea);
            AddPlayerNecromancerCorpseAuras(player, stats, now);
            DynamicScalingStats.ApplyElementalConflux(stats);
            if (DynamicScalingStats.ApplyCorpseStats(player, stats, now)) StatsChangeIn(0.5);
            ApplyCurseCastDamageBonuses(player, stats, now);
            if (GetIn(stats, Stat.LifeRegenerationPctPerMinuteIfPlayerMinionDiedRecently) is int minionDiedRegen and not 0
                && player.RecentEvents.Happened(StatConditions.OwnedMinionDied, now))
                AddTo(stats, Stat.LifeRegenerationRatePerMinutePct, minionDiedRegen);
            LabBootEnchantMechanics.Apply(player, stats, now);
            // The cast-only modifier is independent of Corpse Pact's 200% cap.
            if (GetIn(stats, Stat.CastSpeedPlusPctPerCorpseConsumedRecently) is int perCorpse and not 0)
                AddTo(stats, Stat.CastSpeedPlusPct, Math.Min(int.MaxValue, player.RecentEvents.Amount(StatConditions.ConsumedCorpse, now)) * perCorpse);
            if (GetIn(stats, Stat.EnchantmentBootsAttackAndCastSpeedPlusPctFor4SecondsOnKill) != 0)
                MarkLaterStep(player, PlayerStatStep.Rage);
            if (GetIn(stats, Stat.AttackAndCastSpeedPlusPctPerCorpseConsumedRecently) > 0)
            {
                AddTo(stats, Stat.CastSpeedPlusPct, CorpsePactSpeed(player, stats, now));
                MarkLaterStep(player, PlayerStatStep.Rage);
            }
            if (GetIn(stats, Stat.ArmourPlusPctPerSecondWhileStationaryUpTo100) > 0 && player.PlayerLife > 0)
            {
                StatGraph.ReadInput((int)StatInput.Walk);
                int armour = StationaryArmour(player, sources, now);
                if (armour > 0) AddTo(stats, Stat.PhysicalDamageReductionRatingPlusPct, armour);
                double arrives = player.Walk.ArrivesAt;
                if (armour < 100 && double.IsFinite(arrives))
                    StatsChangeIn(arrives + Math.Max(0, Math.Floor(now - arrives)) + 1 - now);
            }
            int plantedTotemDamage = GetIn(stats, Stat.TotemDamagePlusPctIfHaventSummonedTotemInPast2Seconds);
            if (plantedTotemDamage != 0 && !player.RecentEvents.Happened(TotemSummonedInPastTwoSeconds, now))
                AddTo(stats, Stat.TotemDamagePlusPct, plantedTotemDamage);
            int totemSpeed = GetIn(stats, Stat.AttackAndCastSpeedPlusPctOnPlacingTotem);
            if (totemSpeed != 0 && player.RecentEvents.Happened(StatConditions.SummonedTotem, now))
            {
                AddTo(stats, Stat.AttackSpeedPlusPct, totemSpeed);
                AddTo(stats, Stat.CastSpeedPlusPct, totemSpeed);
            }
            if (player.RecentEvents.Happened(TotemPlacementCriticalEvent, now))
                AddTo(stats, Stat.CriticalStrikeChancePlusPct, TotemPlacementCriticalIncrease);
            int castSpeedPerSpell = GetIn(stats, Stat.CastSpeedPlusPctPerNumUniqueSpellsCastRecently);
            int attackMorePerCast = GetIn(stats, Stat.InquisitorAttackDamagePlusPctFinalPerNonInstantSpellCastIn8SecondsMax30Pct);
            if (castSpeedPerSpell != 0 || attackMorePerCast != 0)
            {
                var casts = player.RecentEvents.CountIndexed(NonInstantCastHistory, now,
                    castSpeedPerSpell != 0 ? RecentEvents.WindowSeconds : 0,
                    attackMorePerCast != 0 ? RecentEvents.EightSecondWindow : 0);
                if (castSpeedPerSpell != 0)
                    AddTo(stats, Stat.BaseCastSpeedPlusPct, (long)castSpeedPerSpell * casts.Distinct);
                if (attackMorePerCast != 0)
                    stats[NonInstantAttackMore] = (int)Math.Clamp((long)attackMorePerCast * casts.Total, -100, 30);
                if (casts.Expiry is double pastCast) StatsChangeIn(pastCast - now);
            }
            ApplyCombatNotablePlayerStats(player, stats, now);
            ApplyUniqueKeystonePlayerStats(player, stats, now);
            // The pools carry these two bonuses (BuildPoolsFor), and ClassAttributes overwrites both increases with the
            // pools' own. When a window opens or closes, ClassAttributes rebuilds the pools (PlayerEvasion reaches
            // EnsureConditionalItemPools); the new pools mark the Pools input, so the panel follows on the next stat step.
            var (rechargeEvasion, rechargeExpiry) = RechargeEvasionWindow(player, sources, now);
            if (rechargeExpiry is double pastRecharge) StatsChangeIn(pastRecharge - now);
            var (retaliationArmour, distinctRetaliations, retaliationExpiry) = RetaliationArmourWindow(player, sources, now);
            if (GetIn(stats, Stat.TrackNumberOfRetaliationSkillsUsedInPast10Seconds) != 0)
                stats[Stat.NumUniqueRetaliationSkillsUsedInPast10Seconds] = distinctRetaliations;
            if (retaliationExpiry is double pastRetaliation) StatsChangeIn(pastRetaliation - now);
            if (MasteryWindowPoolsStale(player, rechargeEvasion, retaliationArmour))
                MarkLaterStep(player, PlayerStatStep.ClassAttributes);
            if (player.RecentEvents.NextExpiryUntracked(now) is double expiry) StatsChangeIn(expiry - now);
            if (GetIn(stats, Stat.LifeRegenerationPerMinutePctPerAilmentAffectingYou) is int regenerationPerAilment and not 0)
            {
                var elemental = player.ElementalAilments.Snapshot(now);
                int kinds = (elemental.Ignite ? 1 : 0) + (elemental.Chill > 0 ? 1 : 0)
                    + (elemental.Freeze ? 1 : 0) + (elemental.Shock > 0 ? 1 : 0)
                    + (player.IncomingAilments.Bleeding(now) ? 1 : 0) + (player.IncomingAilments.PoisonStacks(now) > 0 ? 1 : 0);
                foreach (var alternate in AlternateAilments)
                {
                    int kind = (int)alternate.Kind;
                    if (player.RuleAilments.Magnitude(kind, now) <= 0) continue;
                    kinds++;
                    if (player.RuleAilments.NextExpiry(kind, now) is double end) StatsChangeIn(end - now);
                }
                AddTo(stats, Stat.LifeRegenerationRatePerMinutePct, (long)kinds * regenerationPerAilment);
            }
            var (coldTaken, lessDealt) = player.ElementalAilments.ChillDamageModifiers(now, stats.GetValueOrDefault);
            if (coldTaken != 0) AddTo(stats, Stat.ColdDamageTakenPlusPct, coldTaken);
            if (lessDealt != 0) stats[DamageStats.ReflectedChillDamageEffect] = lessDealt;
            if (player.ElementalAilments.NextChangeAt(now) is double ailment) StatsChangeIn(ailment - now);
            if (player.IncomingAilments.NextChangeAt(now) is double incoming) StatsChangeIn(incoming - now);
            if (player.UtilityFlaskEffects.NextExpiry(now) is double utilityFlask) StatsChangeIn(utilityFlask - now);
            if (player.FlaskEffects.NextExpiry(now) is double recoveryFlask) StatsChangeIn(recoveryFlask - now);
            MarkLaterStep(player, PlayerStatStep.Onslaught);
        });
        Step(PlayerStatStep.Siphoning, (player, stats, _) =>
        {
            IReadOnlyList<(uint Key, int Value)> siphoning;
            siphoning = SiphoningRawStatsLocked(player, stats);
            foreach (var (key, value) in siphoning) AddTo(stats, key, value);
        });
        Step(PlayerStatStep.SpiritCharges, (player, stats, _) =>
        {
            ApplySpiritChargeStats(player, stats);
            ApplyVoidArrowStats(player, stats);
        });
        Step(PlayerStatStep.CryMovement, (player, stats, _) =>
        {
            if (Stat.BaseMovementVelocityPlusPct is var cryMovement)
                AddTo(stats, cryMovement, ScaleReceivedBuff(IntimidatingCryMovement(player), GetIn(stats, Stat.BuffEffectOnSelfPlusPct)));
        });
        Step(PlayerStatStep.Golems, (player, stats, _) => AddGolemStats(player, stats));
        Step(PlayerStatStep.Offerings, (player, stats, _) => AddSelfOfferingStats(player, stats));
        Step(PlayerStatStep.PanelDefaults, (player, stats, _) =>
        {
            ApplyConvergenceStats(player, stats);
            foreach (var (stat, value) in PanelStatDefaults.Compute(name => GetIn(stats, name)))
                if (stat is var key) stats[key] = value;
        });
        Step(PlayerStatStep.God, (player, stats, _) =>
        {
            if (!player.God) return;
            foreach (var (stat, value) in GodStats)
                if (stat is var key) stats[key] = stats.GetValueOrDefault(key) + value;
        });
        Step(PlayerStatStep.Auras, (player, stats, _) =>
        {
            ApplyCraftedAspectStats(player, stats);
            ApplyShieldShatterStats(player, stats);
            ApplyDancingDervishStats(player, stats);
            ApplyThirstForBloodStats(player, stats);
            if (player.Stance == StanceCatalog.SandSelection)
                AddTo(stats, Stat.SkillAreaOfEffectPlusPct, GetIn(stats, Stat.SkillAreaOfEffectPlusPctInSandStance));
            else
                AddTo(stats, Stat.DamagePlusPct, GetIn(stats, Stat.DamagePlusPctWhileInBloodStance));
            List<AuraCatalog.Aura> auras;
            auras = AffectingAuras(player);
            if (ManaStaffAura(player) is { } staff && WeaponRestricted(player, staff.Effect) is null)
            {
                var (manaCost, block) = ManaStaffGrants(staff);
                AddTo(stats, Stat.SkillManaCostPlusPctFinalFromManaInfusedStaff, manaCost);
                AddTo(stats, Stat.BlockChancePlusPctFinalFromManaInfusedStaff, block);
            }
            if (OwnEternalBlessingActive(player)) stats[Stat.NonBlessingSkillsWithManaReservationAreDisabled] = 1;
            // "X% increased Effect of Herald Buffs on you" (passives, gear and tattoos) scales the heralds' buff stats.
            int heraldEffectPct = GetIn(stats, Stat.HeraldEffectOnSelfPlusPct);
            int damagePerHerald = GetIn(stats, Stat.DamagePlusPctForEachHeraldAffectingYou);
            int auraPerHerald = GetIn(stats, Stat.AuraEffectOnSelfFromSkillsPlusPctPerHeraldEffectingYou);
            int heraldElementalDamage = GetIn(stats, Stat.ElementalDamagePlusPctWhileAffectedByAHerald);
            int heraldAilmentChance = GetIn(stats, Stat.ChanceToFreezeShockIgnitePctWhileAffectedByAHerald);
            int stunAvoidancePerHerald = GetIn(stats, Stat.AvoidStun35PctPerActiveHerald);
            int heralds = damagePerHerald == 0 && auraPerHerald == 0 && heraldElementalDamage == 0
                && heraldAilmentChance == 0 && stunAvoidancePerHerald == 0 ? 0 : ActiveHeraldCount(auras);
            if (heralds != 0)
            {
                AddTo(stats, Stat.ElementalDamagePlusPct, heraldElementalDamage);
                AddTo(stats, Stat.ChanceToFreezeShockIgnitePct, heraldAilmentChance);
            }
            int heraldColdDamage = GetIn(stats, Stat.ColdDamagePlusPctWhileAffectedByHeraldOfIce);
            if (heraldColdDamage != 0 && AffectedByHeraldOfIce(auras))
                AddTo(stats, Stat.ColdDamagePlusPct, heraldColdDamage);
            if (damagePerHerald != 0 && heralds != 0) AddTo(stats, Stat.DamagePlusPct, (long)damagePerHerald * heralds);
            if (stunAvoidancePerHerald != 0 && heralds != 0)
                AddTo(stats, Stat.AvoidStunPct, 35L * heralds);
            if (GetIn(stats, Stat.DamagePlusPctPerYourAuraOrHeraldSkillAffectingYou) is int damagePerAura and not 0)
            {
                var skills = SkillsFor(player);
                int count = auras.Where(a => a.AffectsSelf && a.ExternalEffectPct is null
                    && (a.IsHerald || skills.IsAura(a.Effect) && !skills.HasType(a.Effect, "AuraAffectsEnemies")))
                    .Select(a => a.EffectId).Distinct(StringComparer.Ordinal).Count();
                AddTo(stats, Stat.DamagePlusPct, (long)damagePerAura * count);
            }
            var minionAuras = SelectMinionAuras(player, player.Id, auras, player.Pools.AuraEffectPct);
            KeepOnlyAdditionalTyrantAuraStats(player, auras);
            KeepOnlyAdditionalTyrantMinionAuraStats(player, minionAuras);
            var personalAuras = WithHeraldScaledOwnAuras(auras.Where(a => a.AffectsSelf), SkillsFor(player), auraPerHerald, heralds);
            int loneMessengerBuff = LoneMessengerHeraldBuffMorePct(stats);
            bool farewellHerald = GetIn(stats, Stat.AlternateAscendancyHeraldBuffEffectPlusPctFinalPer1PctManaReserved) != 0;
            if (loneMessengerBuff != 0 || farewellHerald || auras.Any(a => a.IsHerald && a.SecondaryMoreEffectPct != 0))
                personalAuras = personalAuras.Select(a =>
                {
                    if (!a.IsHerald) return a;
                    int more = loneMessengerBuff != 0 && a.MoreEffectPct == 0 ? loneMessengerBuff : a.MoreEffectPct;
                    int secondary = farewellHerald ? HeraldBuffMoreEffectPct(player, a, stats) : 0;
                    return more == a.MoreEffectPct && secondary == a.SecondaryMoreEffectPct ? a
                        : a with { MoreEffectPct = more, SecondaryMoreEffectPct = secondary };
                });
            var personalAurasList = personalAuras.ToList();
            int tempestShieldEffect = GetIn(stats, Stat.TempestShieldBuffEffectPlusPct);
            bool hasSpecificHerald = GetIn(stats, Stat.HeraldOfAshBuffEffectPlusPct) != 0
                || GetIn(stats, Stat.HeraldOfIceBuffEffectPlusPct) != 0
                || GetIn(stats, Stat.HeraldOfThunderBuffEffectPlusPct) != 0
                || GetIn(stats, Stat.HeraldOfLightBuffEffectPlusPct) != 0
                || GetIn(stats, Stat.HeraldOfAgonyBuffEffectPlusPct) != 0;
            Func<AuraCatalog.Aura, int>? effectForAura = !hasSpecificHerald && tempestShieldEffect == 0
                ? null
                : aura => aura.EffectId == "TempestShield" ? tempestShieldEffect : HeraldBuffEffectPct(aura, stats);
            foreach (var (k, v) in AuraCatalog.RawStats(personalAurasList, player.Pools.AuraEffectPct, SkillsFor(player), Stats,
                         heraldEffectPct, effectForAura).Concat(minionAuras.SelectMany(a => a.Stats)).ToList())
                AddTo(stats, k, v);
            if (GetIn(stats, Stat.DamagePlusPctFinalPerHeraldSkillAffectingYou) != 0)
                AddTo(stats, Stat.NumberOfActiveHeralds, heralds != 0 ? heralds : ActiveHeraldCount(auras));
            // Commander of Darkness ("You and nearby Allies deal 30% increased Damage") and Loyalty ("You and nearby
            // Allies have 30% increased Attack and Cast Speed"): apply to the caster even with zero active auras,
            // deduplicated against any value already counted by AuraCatalog.
            int ownCommanderDamage = Math.Max(0, GetIn(stats, Stat.DamagePlusPctForYouAndAlliesAffectedByYourAuras));
            if (ownCommanderDamage > 0)
            {
                int auraCommanderDamage = auras.Where(a => a.AffectsSelf && AuraCatalog.CommanderEligible(a, SkillsFor(player)))
                    .Select(a => a.CommanderDamagePct).DefaultIfEmpty(0).Max();
                if (ownCommanderDamage > auraCommanderDamage) AddTo(stats, Stat.DamagePlusPct, ownCommanderDamage - auraCommanderDamage);
            }
            int ownAllySpeed = Math.Max(0, GetIn(stats, Stat.AttackAndCastSpeedPlusPctForYouAndAlliesAffectedByYourAuras));
            if (ownAllySpeed > 0)
            {
                int auraAllySpeed = auras.Where(a => a.AffectsSelf && AuraCatalog.CommanderEligible(a, SkillsFor(player)))
                    .Select(a => a.AllyAuraAttackCastSpeedPct).DefaultIfEmpty(0).Max();
                if (ownAllySpeed > auraAllySpeed) AddTo(stats, Stat.CastSpeedPlusPct, ownAllySpeed - auraAllySpeed);
            }
            // "Auras from your Skills grant #% increased Damage to you and Allies": once per aura family affecting
            // the player, deduplicated against any stronger external copy already counted by AuraCatalog.RawStats.
            if (GetIn(stats, Stat.AurasGrantDamagePlusPctToYouAndYourAllies) is int perAura and not 0)
            {
                var skills = SkillsFor(player);
                Dictionary<string, int>? ownByFamily = null, externalByFamily = null;
                for (int i = 0; i < personalAurasList.Count; i++)
                {
                    var aura = personalAurasList[i];
                    if (!skills.IsAura(aura.Effect)) continue;
                    string family = AuraCatalog.Family(aura.EffectId);
                    if (aura.ExternalEffectPct is int external)
                    {
                        if (aura.GrantedDamagePct == 0) continue;
                        int addedEffect = aura.IsHerald ? heraldEffectPct : 0;
                        if (effectForAura is not null) addedEffect = ActorScale.Saturate((long)addedEffect + effectForAura(aura));
                        double scale = Math.Max(0, 100d + external + aura.PerAuraEffectPct + addedEffect)
                            * (100d + aura.MoreEffectPct) / 10_000d;
                        int extDamage = (int)Math.Clamp(Math.Round(aura.GrantedDamagePct * scale, MidpointRounding.AwayFromZero),
                            int.MinValue, int.MaxValue);
                        externalByFamily ??= [];
                        externalByFamily[family] = externalByFamily.TryGetValue(family, out int prev)
                            ? Math.Max(prev, extDamage) : extDamage;
                    }
                    else
                    {
                        double scale = Math.Max(0, 100d + player.Pools.AuraEffectPct + aura.SupportEffectPct + aura.PerAuraEffectPct)
                            * (100d + aura.MoreEffectPct) / 10_000d;
                        int ownDamage = (int)Math.Clamp(Math.Round(perAura * scale, MidpointRounding.AwayFromZero),
                            int.MinValue, int.MaxValue);
                        ownByFamily ??= [];
                        ownByFamily[family] = ownByFamily.TryGetValue(family, out int prev)
                            ? Math.Max(prev, ownDamage) : ownDamage;
                    }
                }
                if (ownByFamily is not null)
                {
                    long auraDamage = 0;
                    foreach (var (family, ownDamage) in ownByFamily)
                    {
                        if (externalByFamily is not null && externalByFamily.TryGetValue(family, out int ext))
                        {
                            if (ownDamage > ext) auraDamage += ownDamage - ext;
                        }
                        else auraDamage += ownDamage;
                    }
                    if (auraDamage != 0) AddTo(stats, Stat.DamagePlusPct, auraDamage);
                }
            }
            SyncRadiantFaithPools(player, stats);
        });
        Step(PlayerStatStep.AuraPenetration, (player, stats, _) =>
        {
            List<AuraCatalog.Aura> auras;
            auras = AffectingAuras(player);
            foreach (var (k, v) in AuraCatalog.WhileAffectedPenetration(auras, stats, Stats).ToList()) AddTo(stats, k, v);
        });
        Step(PlayerStatStep.CatAspect, (player, stats, _) =>
        {
            IReadOnlyList<(uint Key, int Value)> catPhase;
            catPhase = CatAspectRawStatsLocked(player, player.Pools.AuraEffectPct,
                name => name is var key
                    ? stats.GetValueOrDefault(key)
                    : 0);
            foreach (var (k, v) in catPhase) AddTo(stats, k, v);
            MarkLaterStep(player, PlayerStatStep.Onslaught);
        });
        Step(PlayerStatStep.AvianCrab, (player, stats, _) =>
        {
            foreach (var (k, v) in AvianRawStatsLocked(player, stats).Concat(CrabRawStatsLocked(player, stats)).ToList()) AddTo(stats, k, v);
        });
        // The subscribers' stats (GameEvents.Stats), added like /god's: the pools (life, mana) are not rebuilt from them.
        Step(PlayerStatStep.Subscribers, (player, stats, outputs) =>
        {
            if (!GameEvents.Stats.Any)
            {
                Volatile.Write(ref outputs.SubscriberStatsState, null);
                return;
            }
            long revision = GameEvents.Stats.Revision;
            var added = GameEvents.RunStats(player);
            Volatile.Write(ref outputs.SubscriberStatsState,
                added.Count > 0
                    ? new PlayerStepOutputs.SubscriberStatsSnapshot(added, revision)
                    : null);
            foreach (var (stat, value) in added)
                if (stat is var key) AddTo(stats, key, value);
        });
        // The class's attributes and the pools replace what the sources gave for those ids (the first of a repeated id).
        Step(PlayerStatStep.ClassAttributes, (player, stats, outputs) =>
        {
            var sourceStats = outputs.Sources;
            uint soulConversion = Stat.AdditiveEnergyShieldModifiersApplyToSpellDamageAt30PctValue;
            bool convertsEnergyShield = GetIn(stats, soulConversion) != 0;
            bool convertedSource = sourceStats is not null && sourceStats.GetValueOrDefault(soulConversion) != 0;
            if (convertsEnergyShield || convertedSource)
            {
                long sourceContribution = convertedSource
                    ? sourceStats!.GetValueOrDefault(Stat.MaximumEnergyShieldPlusPct) * 30L / 100 : 0;
                long fullContribution = convertsEnergyShield
                    ? ((long)GetIn(stats, Stat.MaximumEnergyShieldPlusPct)
                        + GetIn(stats, Stat.MaximumLifeManaAndEnergyShieldPlusPct)
                        + player.Pools.SpellBlockEnergyShieldIncrease) * 30 / 100
                    : 0;
                if (fullContribution != sourceContribution)
                    AddTo(stats, Stat.SpellDamagePlusPct, fullContribution - sourceContribution);
            }
            var seen = new HashSet<uint>();
            foreach (var (k, v) in ClassAttributes(player.Character.ClassRow, player.Pools with
            {
                Accuracy = PlayerAccuracy(player, stats), Evasion = PlayerEvasion(player, stats),
                FireResistance = Resistance(player, DamageType.Fire), ColdResistance = Resistance(player, DamageType.Cold),
                LightningResistance = Resistance(player, DamageType.Lightning), ChaosResistance = Resistance(player, DamageType.Chaos),
            })) if (seen.Add(k)) stats[k] = v;
            if (GetIn(stats, Stat.UnaffectedByIgniteAndShockWhileMaxLifeManaWithin500) != 0
                && Math.Abs((long)player.Pools.Life - player.Pools.Mana) <= 500)
            {
                stats[Stat.UnaffectedByIgnite] = 1;
                stats[Stat.UnaffectedByShock] = 1;
            }
            int attributeCritical = AttributeCriticalIncrease(player.Pools,
                GetIn(stats, Stat.IncreaseCritChanceByLowestOfStrOrInt),
                GetIn(stats, Stat.CriticalStrikeChancePlusPctWithAtLeast200Int));
            if (attributeCritical != 0)
                AddTo(stats, Stat.CriticalStrikeChancePlusPct, attributeCritical);
            DynamicScalingStats.ApplyAttributeAndPoolStats(stats, player);
            int minionDamageShare = PlayerMinionDamageShare(stats);
            if (minionDamageShare > 0)
                AddTo(stats, Stat.DamagePlusPct, (long)GetIn(stats, Stat.MinionDamagePlusPct) * minionDamageShare / 100);
            if (GetIn(stats, Stat.PhysicalDamageTakenPlusPerLevel) is int takenPerLevel and not 0)
                AddTo(stats, Stat.PhysicalDamageTakenPlus, (long)takenPerLevel * player.Pools.Level);
            double now = AreaTime(player);
            if (player.RuleAilments.NextExpiry((int)AlternateKind.Scorch, now) is double scorchExpiry)
                StatsChangeIn(scorchExpiry - now);
        });
        // The overcapped lightning resistance's increased crit (PoolsFor derived it once into Pools): the spell consumers read
        // the raw increased stats here (SpellCriticalStrike), while the attack and panel chances already fold the same value
        // into the pools. Additive with whatever won above, as a derived stat source.
        Step(PlayerStatStep.OvercapCrit, (player, stats, outputs) =>
        {
            if (player.Pools.LightningOvercapManaPct != 0 && outputs.Sources is { } sources)
            {
                int Get(uint key) => sources.GetValueOrDefault(key);
                AddTo(stats, Stat.DamagePlusPct,
                    Hierophant.DamageFromMana(Get, player.Pools.LightningOvercapManaPct) - Hierophant.DamageFromMana(Get));
            }
            if (player.Pools.LightningOvercapCritPct is int overCrit and not 0 && Stat.CriticalStrikeChancePlusPct is var critInc)
                stats[critInc] = (int)Math.Clamp((long)stats.GetValueOrDefault(critInc) + overCrit, int.MinValue, int.MaxValue);
            bool firePenetration = GetIn(stats, Stat.OvercappedFireResistanceGainAsFirePenetration) != 0;
            int coldDot = GetIn(stats, Stat.ColdDamageOverTimeMultiplierPlusPer4PctOvercappedColdResistance);
            bool fireStun = GetIn(stats, Stat.StunThresholdIncreasedByOvercappedFireResistance) != 0;
            int coldArea = GetIn(stats, Stat.Take20PctLessAreaDamageFromHitsPctChancePer2PctOvercappedColdResistance);
            int missingResistanceDamage = GetIn(stats, Stat.ElementalDamagePlusPctPerMissingLightningColdFireResistance);
            bool fireRegeneration = GetIn(stats, Stat.LifeRegenerationPerMinutePer1PctUncappedFireDamageResistance) != 0;
            if (fireRegeneration)
                stats[Stat.UncappedFireDamageResistancePct] = Resistance(player, DamageType.Fire);
            int fireMissing = GetIn(stats, Stat.FireDamagePlusPctPerMissingFireResistance);
            int coldMissing = GetIn(stats, Stat.ColdDamagePlusPctPerMissingColdResistance);
            if (firePenetration || fireStun)
            {
                int overcap = DamageModel.Overcap(Resistance(player, DamageType.Fire), MaxResistance(player, DamageType.Fire));
                if (firePenetration) AddTo(stats, Stat.BaseReduceEnemyFireResistancePct, Math.Min(200, overcap));
                if (fireStun) AddTo(stats, Stat.StunThresholdPlusPct, overcap);
            }
            if (coldDot != 0 || coldArea != 0)
            {
                int overcap = DamageModel.Overcap(Resistance(player, DamageType.Cold), MaxResistance(player, DamageType.Cold));
                if (coldDot != 0) AddTo(stats, Stat.ColdDotMultiplierPlus, (long)coldDot * (overcap / 4));
                if (coldArea != 0) AddTo(stats, Stat.VirtualTake20PctLessAreaDamageFromHitsPctChance, (long)coldArea * (overcap / 2));
            }
            if (missingResistanceDamage != 0 || fireMissing != 0 || coldMissing != 0)
            {
                long Missing(DamageType type) => Math.Clamp((long)MaxResistance(player, type) - Resistance(player, type), 0, 450);
                long fire = Missing(DamageType.Fire), cold = Missing(DamageType.Cold);
                if (fireMissing != 0) AddTo(stats, Stat.FireDamagePlusPct, Math.Clamp(fire * fireMissing, -300, 300));
                if (coldMissing != 0) AddTo(stats, Stat.ColdDamagePlusPct, Math.Clamp(cold * coldMissing, -300, 300));
                if (missingResistanceDamage != 0)
                {
                    long missing = fire + cold + Missing(DamageType.Lightning);
                    AddTo(stats, Stat.ElementalDamagePlusPct, Math.Clamp(missing * missingResistanceDamage, -450, 450));
                }
            }
            if (fireRegeneration || firePenetration || fireStun || coldDot != 0 || coldArea != 0 || missingResistanceDamage != 0 || fireMissing != 0 || coldMissing != 0)
            {
                double now = AreaTime(player);
                if (player.RuleAilments.NextExpiry((int)AlternateKind.Scorch, now) is double expiry)
                    StatsChangeIn(expiry - now);
            }
        });
        // "#% increased Damage per 1% Chance to Block Attack Damage": the capped attack block chance in Pools.
        Step(PlayerStatStep.BlockDamage, (player, stats, _) =>
        {
            double now = AreaTime(player);
            int block = RecentFireBlock(player, stats, Math.Clamp(player.Pools.BlockChance, 0, player.Pools.BlockChanceMax), now);
            if (GetIn(stats, Stat.AttackBlockPctPer200FireHitDamageTakenRecently) != 0
                && player.RecentEvents.NextExpiryUntracked(now) is double expiry) StatsChangeIn(expiry - now);
            if (GetIn(stats, Stat.DamagePlusPctPer1PctBlockChance) is int perBlock and not 0)
                AddTo(stats, Stat.DamagePlusPct, (long)perBlock * block);
            if (GetIn(stats, Stat.SpellDamagePlusPctPer5PctBlockChance) is int spellPerBlock and not 0)
                AddTo(stats, Stat.SpellDamagePlusPct, (long)spellPerBlock * (block / 5));
            if (GetIn(stats, Stat.CriticalStrikeMultiplierPlusPer1PctBlockChance) is int critPerBlock and not 0)
                AddTo(stats, Stat.BaseCriticalStrikeMultiplierPlus, (long)critPerBlock * block);
            ApplyExtendedResistanceAndBlockStats(player, stats, block);
        });
        // The passives' conditional attack speed is already one final value in Pools. main_hand_attack_speed_+% is the
        // total the client swings with, so Unarmed reads only it.
        Step(PlayerStatStep.AttackSpeed, (player, stats, _) =>
        {
            stats[Stat.MainHandAttackSpeedPlusPct] = ActorScale.Saturate((long)player.Pools.AttackSpeedPct
                + SoulEaterAttackSpeed(player, stats) + LeechingAttackSpeed(player, stats));
            var storm = BladestormBonuses(player);
            if (storm.Blood) stats[Stat.AffectedByBloodstorm] = 1;
            if (storm.MoveIncreased > 0) stats[Stat.AffectedBySandstorm] = 1;
        });
        // The utility flasks' plain stats (UtilityFlasks.RawStats: maximum resistances, crit, damage, cast speed), with
        // Mageblood's permanent flasks deduplicated against the running ones, plus the flask grounds.
        Step(PlayerStatStep.UtilityFlasks, (player, stats, _) =>
        {
            int FlaskGet(uint name) => GetIn(stats, name);
            int groundEffect = FlaskGet(Stat.ConsecratedGroundEffectPlusPct);
            var running = UtilityStats(player, FlaskGet)
                .Concat(player.FlaskGrounds.PlayerStats(groundEffect)).ToList();
            if (player.FlaskGrounds.AccuracyRatingPct is int accuracy and not 0)
                AddTo(stats, Stat.AccuracyRatingPlusPct, accuracy);
            AddItemUtilityFlaskRawStats(stats, running, Stats);
            if (TimedUnholyMightActive(player, AreaTime(player))
                || player.EnergyShield.Current == 0 && GetIn(stats, Stat.UnholyMightWhileYouHaveNoEnergyShield) > 0)
                stats[Stat.HasUnholyMight] = 1;
            if (GetIn(stats, Stat.HasUnholyMight) > 0)
            {
                AddTo(stats, Stat.PhysicalDamagePctToConvertToChaos, 100);
                AddTo(stats, Stat.WitheredOnHitFor2SecondsPctChance, 25);
                ApplyJewelRound5UnholyMightStats(stats);
                // Abyssal Bloodline gaze (Ghastly): needs enough minion Abyss Jewels.
                int gazeWithered = GetIn(stats, Stat.AbyssalGazeUnholyMightOnYouWitheredEffectPlusPctIfEnoughMinionAbyssJewels);
                int gazePenetration = GetIn(stats, Stat.AbyssalGazeUnholyMightOnYouPenetrateEnemyChaosResistancePctIfEnoughMinionAbyssJewels);
                if ((gazeWithered != 0 || gazePenetration != 0)
                    && GetIn(stats, Stat.AbyssalGazeMinionAbyssJewelsNeeded) is > 0 and var minionJewels
                    && GetIn(stats, Stat.NumberOfMinionAbyssJewels) >= minionJewels)
                {
                    if (gazeWithered != 0) AddTo(stats, Stat.WitheredEffectPlusPct, gazeWithered);
                    if (gazePenetration != 0) AddTo(stats, Stat.ReduceEnemyChaosResistancePct, gazePenetration);
                }
            }
            ApplyWiseOak(stats, running);
            if (player.FlaskGrounds.ShieldRegeneration)
                stats[Stat.RecoverEsAsWellAsLifeFromLifeRegeneration] = 1;
        });
        Step(PlayerStatStep.SelfVulnerability, (player, stats, _) =>
        {
            var selfVulnerability = AddSelfVulnerabilityStats(player, stats);
            AddMapHexStats(player, MapModsOf(player), stats, existingVulnerability: selfVulnerability);
            if (GetIn(stats, Stat.DamagePlusPctPerActiveCurseOnSelf) is var damagePerCurse and not 0)
                AddTo(stats, Stat.DamagePlusPct, (long)damagePerCurse * CountActivePlayerCurses(player, stats));
            const uint conditional = Stat.DamageTakenPlusPctIfNotHitRecentlyFinal;
            if (stats.GetValueOrDefault(conditional) == 0 ||
                player.RecentEvents.LastWindow(StatConditions.BeenHit) is not { } hit || hit.Until <= AreaTime(player)) return;
            stats[conditional] = 0;
            StatsChangeAt(hit.Until, () => AreaTime(player));
        });
        Step(PlayerStatStep.Onslaught, (player, stats, _) =>
        {
            if (Stat.CurrentlyHasOnslaught is var onslaughtFlag) stats[onslaughtFlag] = HasOnslaught(player) ? 1 : 0;
        });
        Step(PlayerStatStep.VaalPrevention, (player, stats, _) => WithVaalPrevention(player, stats));
        Step(PlayerStatStep.VaalAura, (player, stats, _) => WithTemporaryAuraStats(player, stats));
        Step(PlayerStatStep.SpiritLeadership, (player, stats, _) => AddSpiritLeadershipStats(player, stats));
        Step(PlayerStatStep.TotemAura, (player, stats, _) =>
        {
            AddTotemAuraStats(player, stats);
            int perTotem = GetIn(stats, Stat.DamageTakenPlusPctFinalPerTotem);
            if (perTotem == 0) return;
            double now = AreaTime(player);
            int active = 0;
            foreach (var totem in player.Totems.All)
                if (totem.MercenaryOwner is null && totem.Alive(now)) active++;
            if (active > 0) AddTo(stats, Stat.DamageTakenPlusPctFinal, (long)perTotem * active);
        });
        Step(PlayerStatStep.Rage, (player, stats, _) => WithRage(player, stats));
        Step(PlayerStatStep.Blind, (player, stats, _) => WithBlind(player, stats));
        Step(PlayerStatStep.UsingFlask, (player, stats, _) => WithUsingFlask(player, stats));
        Step(PlayerStatStep.SoulEater, (player, stats, _) => WithSoulEater(player, stats));
        Step(PlayerStatStep.MaximumPoolItems, (player, stats, _) =>
            MaximumPoolItemSources.Apply(stats, Stats, player.Pools.Life, player.Pools.Mana, player.Pools.EnergyShield));
        Step(PlayerStatStep.ActorScale, (player, stats, _) => ActorScale.Project(stats, CosmeticScaleSources(player)));
        // Devout of Garukhan: the while-moving evasion rating, and the while-moving regeneration in the recovery below; the
        // unmodified recovery baseline.
        Step(PlayerStatStep.Recovery, (player, stats, outputs) =>
        {
            int Get(uint name) => GetIn(stats, name);
            double statsAt = AreaTime(player);
            // The later Rampage step runs after the recovery baseline has been captured.
            if (Get(Stat.LifeRegenerationRatePerMinutePctPer25RampageStacks) is int per25 and not 0
                && CurrentRampageWork && player.PlayerLife > 0 && RampageSource(player, stats)
                && player.Rampage.Current is { ExpiresAt: double rampageEnd, Stacks: >= 25 } streak
                && ProjectileWorldTime(player) < rampageEnd)
            {
                AddTo(stats, Stat.LifeRegenerationRatePerMinutePct, (long)(streak.Stacks / 25) * per25);
                StatsChangeAt(rampageEnd, () => ProjectileWorldTime(player));
            }
            // The recovery baseline and later offence rules both need the current buff count.
            DynamicScalingStats.ApplyActiveBuffStats(player, stats, statsAt);
            // Altar choices contribute their coefficient after charge sources have already been expanded.
            if (Get(Stat.LifeManaEsRecoveryRatePlusPctPerEnduranceCharge) is int recoveryPerCharge and not 0)
            {
                int count = ChargeScaling.CountsAsMaximum(ChargeType.Endurance, Get)
                    ? ChargeMaxima.Of(ChargeType.Endurance, Get)
                    : Charges.Converted(ChargeType.Endurance, Get) ? 0 : Get(Stat.ActualCurrentEnduranceCharges);
                if (count > 0)
                {
                    long recoveryAdjustment = (long)recoveryPerCharge * count;
                    AddTo(stats, Stat.LifeRecoveryRatePlusPct, recoveryAdjustment);
                    AddTo(stats, Stat.ManaRecoveryRatePlusPct, recoveryAdjustment);
                    AddTo(stats, Stat.EnergyShieldRecoveryRatePlusPct, recoveryAdjustment);
                }
            }
            if (Get(Stat.ManaRegenerationRatePlusPctPer1PctSpellBlockChance) is int regenPerBlock and not 0)
                AddTo(stats, Stat.ManaRegenerationRatePlusPct, (long)regenPerBlock * player.Pools.SpellBlockChance);
            int lifeRegenWhileIgnited = Get(Stat.LifeRegenerationPerMinuteWhileIgnited);
            if (lifeRegenWhileIgnited != 0)
            {
                if (player.ElementalAilments.Snapshot(statsAt).Ignite)
                    AddTo(stats, Stat.BaseLifeRegenerationRatePerMinute, lifeRegenWhileIgnited);
                if (player.ElementalAilments.NextChangeAt(statsAt) is double change)
                    StatsChangeIn(change - statsAt);
            }
            if (Get(Stat.LifeRecoveryRatePlusPctPerWitherOnSelf) is int perWither and not 0)
            {
                var (stacks, next) = PlayerWitherAt(player, statsAt);
                if (stacks > 0)
                {
                    AddTo(stats, Stat.LifeRecoveryRatePlusPct, (long)stacks * perWither);
                    StatsChangeIn(next - statsAt);
                }
            }
            if (Get(Stat.LifeAndEnergyShieldRecoveryRatePlusPct) is int sharedRecovery and not 0)
            {
                AddTo(stats, Stat.LifeRecoveryRatePlusPct, sharedRecovery);
                AddTo(stats, Stat.EnergyShieldRecoveryRatePlusPct, sharedRecovery);
            }
            if (Get(Stat.LifeAndEnergyShieldRecoveryRatePlusPctIfStoppedTakingDamageOverTimeRecently) is int stoppedDotRec and not 0
                && statsAt - player.LastStoppedTakingDotAt <= RecentEvents.WindowSeconds)
            {
                AddTo(stats, Stat.LifeRecoveryRatePlusPct, stoppedDotRec);
                AddTo(stats, Stat.EnergyShieldRecoveryRatePlusPct, stoppedDotRec);
                StatsChangeIn(player.LastStoppedTakingDotAt + RecentEvents.WindowSeconds - statsAt + 1e-6);
            }
            bool moving = player.Walk.Moving(statsAt);
            var recovery = PanelStats.WhileMoving(Get, moving);
            if (player.Pools.ArmourWhileMoving is not null)
                stats[Stat.PhysicalDamageReductionRating] = player.Pools.ArmourAt(moving);
            if (Stat.EvasionRating is var evasionKey)
                stats[evasionKey] = PlayerEvasion(player, statsAt, stats);
            if (Get(Stat.ProjectileSpeedPlus1PctPerXEvasionRatingUpTo75Pct) is int speedStep and > 0)
                AddTo(stats, Stat.BaseProjectileSpeedPlusPct, Math.Min(75, Get(Stat.EvasionRating) / speedStep));
            if (Get(Stat.HasFocus) != 0
                && Get(Stat.EvasionRatingPctAsLifeRegenerationPerMinuteDuringFocus) is int evaRegenPct and > 0)
            {
                int evasion = Stat.EvasionRating is var ek ? stats.GetValueOrDefault(ek) : 0;
                if (evasion > 0) AddTo(stats, Stat.BaseLifeRegenerationRatePerMinute, (long)evasion * evaRegenPct / 100);
            }
            WithLeechConditions(player, stats);
            if (player.Lifetap.ActiveAt(statsAt))
            {
                stats[Stat.HasLifetapBuff] = 1;
                StatsChangeIn(player.Lifetap.Until - statsAt);
            }
            // The low-life flag the damage pipeline reads (Pain Attunement's "30% more Spell Damage when on Low Life"), kept
            // here with the other live state flags so it cannot go stale with the cached stat head.
            bool onLowLife = CriticalOnLowLife(player, stats);
            stats[Stat.OnLowLife] = onLowLife ? 1 : 0;
            if (onLowLife && stats.GetValueOrDefault(Stat.DamageTakenPlusPctOnLowLife) is int lowLifeTaken and not 0)
                AddTo(stats, Stat.BaseDamageTakenPlusPct, lowLifeTaken);
            if (Get(Stat.KeystoneCorruptedDefences) != 0) AddTo(stats, IncomingResourceDefences.BypassStat, 50);
            // The unmodified recovery baseline, before the temporary contribution. The resource writer integrates
            // Fortification separately across exact expiry boundaries.
            var (lifePerMinute, esFromLifePerMinute) = PanelStats.LifeRegeneration(
                recovery, player.Pools.Life, player.Pools.EnergyShield, LifeRegenerationKeystoneFactor(Get));
            outputs.BaselineLifePerSecond = (PanelStats.ZealotsOath(Get) ? esFromLifePerMinute : lifePerMinute) / 60;
            outputs.BaselineEnergyShieldFromLifePerSecond = esFromLifePerMinute / 60;
        });
        Step(PlayerStatStep.TimedRecovery, (player, stats, outputs) =>
        {
            outputs.TimedLifeRegeneration = default;
            double now = AreaTime(player);
            if (player.WardBreak.RecoveryUntil(now) is var stun && stun > now) StatsChangeIn(stun - now);
            // Turtle Shell's exact one-second integral is consumed separately by the resource writer.
            if (Stat.BaseLifeRegenerationRatePerMinute is var turtle)
            {
                int before = stats.GetValueOrDefault(turtle);
                stats[turtle] = (int)Math.Clamp(before + player.WardBreak.RecoveryPerSecond(now) * 60, 0, int.MaxValue);
                outputs.TimedLifeRegeneration.Flat = (long)stats[turtle] - before;
            }
            var session = FortificationOf(player);
            var value = EvaluateFortificationLocked(player, now, stats).Value;
            if (value.NextExpiry is double expires) StatsChangeIn(expires - now);
            AddFortificationCounts(stats, value);
            int perStack = stats.GetValueOrDefault(Stat.DurationOfAilmentsOnSelfPlusPctPerFortification);
            if (perStack != 0 && value.Current > 0)
                AddTo(stats, Stat.BaseAllAilmentDurationOnSelfPlusPct, ActorScale.Saturate((long)perStack * value.Current));
            if (value.Current >= 20)
            {
                if (GetIn(stats, Stat.DamageOverTimeTakenPlusPctWhileYouHaveAtLeast20Fortification) is int dotTaken and not 0)
                    AddTo(stats, Stat.DegenEffectPlusPct, dotTaken);
                if (GetIn(stats, Stat.AttackDamagePlusPctWhileYouHaveAtLeast20Fortification) is int fortAtk and not 0)
                    AddTo(stats, Stat.AttackDamagePlusPct, fortAtk);
            }
            if (FortificationSession.Regeneration is var regen)
            {
                int before = stats.GetValueOrDefault(regen);
                stats[regen] = ActorScale.Saturate((long)before + value.LifeRegenerationPerMinutePercent(session.RegenPerStack));
                outputs.TimedLifeRegeneration.Percent = (long)stats[regen] - before;
            }
            int magmatic = GetIn(stats, Stat.Every10SecondsPhysicalDamagePctToAddAsFireFor3Seconds);
            if (magmatic != 0)
            {
                double cycle = now % 10;
                bool active = now >= 10 && cycle < 4;
                if (active) AddTo(stats, Stat.PhysicalDamagePctToAddAsFire, magmatic);
                StatsChangeIn(active ? 4 - cycle : 10 - cycle);
            }
        });
        Step(PlayerStatStep.TailPanels, (player, stats, outputs) => ComputeStatSnapshotTail(PlayerTailInputs(player, stats, outputs, StatSnapshotStage.Panels), StatSnapshotStage.Panels));
        Step(PlayerStatStep.Rampage, (player, stats, _) => WithRampage(player, stats));
        Step(PlayerStatStep.TailOffence, (player, stats, outputs) =>
        {
            // A module's own derived stats (GameEvents.DerivedStats), from this fresh snapshot: never written to the raw sources.
            if (GameEvents.DerivedStats.Any)
                foreach (var run in GameEvents.DerivedStats.For(player)) run(player, stats);
            AddIncomingImpaleEffect(player, stats);
            int remoraDamage = GetIn(stats, Stat.RemoraLinkGrantsDamagePlusPctWhenOnFullLife);
            if (remoraDamage != 0 && CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats))
                AddTo(stats, Stat.DamagePlusPct, remoraDamage);
            int damageWhileAfflicted = GetIn(stats, Stat.DamagingAilmentDamagePlusPctWhileSufferingFromThatAilment);
            if (damageWhileAfflicted != 0)
            {
                double now = AreaTime(player);
                if (player.ElementalAilments.Snapshot(now).Ignite)
                    AddTo(stats, Stat.IgniteDamagePlusPct, damageWhileAfflicted);
                if (player.IncomingAilments.Bleeding(now))
                    AddTo(stats, Stat.BleedingDamagePlusPct, damageWhileAfflicted);
                if (player.IncomingAilments.PoisonStacks(now) > 0)
                    AddTo(stats, Stat.BasePoisonDamagePlusPct, damageWhileAfflicted);
                if (player.ElementalAilments.NextChangeAt(now) is double elemental) StatsChangeIn(elemental - now);
                if (player.IncomingAilments.NextChangeAt(now) is double incoming) StatsChangeIn(incoming - now);
            }
            ComputeStatSnapshotTail(PlayerTailInputs(player, stats, outputs, StatSnapshotStage.Offence), StatSnapshotStage.Offence);
        });
        Step(PlayerStatStep.TailCritical, (player, stats, outputs) =>
        {
            int Get(uint name) => GetIn(stats, name);
            double now = AreaTime(player);
            var ailments = player.ElementalAilments.Snapshot(now);
            if (player.ElementalAilments.NextChangeAt(now) is double ailment) StatsChangeIn(ailment - now);
            if (now - player.LastEnemyHitAt <= RecentlySeconds) StatsChangeIn(player.LastEnemyHitAt + RecentlySeconds - now + 1e-6);
            ApplyElementalAilmentAvoidanceTransfers(player, stats, now);
            var spellDefences = SpellDefences(player);
            stats[Stat.ChanceToDodgeSpellsPct] = spellDefences.Dodge;
            ComputeStatSnapshotTail(PlayerTailInputs(player, stats, outputs, StatSnapshotStage.Critical) with
            {
                Ailments = [ailments.Ignite ? 1 : 0, ailments.Chill > 0 ? 1 : 0, ailments.Freeze ? 1 : 0, ailments.Shock > 0 ? 1 : 0],
                ActionFactor = PlayerActionFactorFrom(player, Get),
                SuppressionChance = spellDefences.Suppression,
            }, StatSnapshotStage.Critical);
        });
        Step(PlayerStatStep.LeechingDefences, (player, stats, _) => WithLeechingDefences(stats));
        Step(PlayerStatStep.AuraRestriction, (player, stats, outputs) =>
        {
            _ = GetIn(stats, OwnAuraRestriction.BaseDisabled);
            _ = GetIn(stats, OwnAuraRestriction.HeraldOfDoom);
            stats[OwnAuraRestriction.Disabled] = OwnAuraRestrictionValue(player, outputs.Sources);
        });
        Step(PlayerStatStep.AlwaysHit, (_, stats, _) =>
        {
            if (GetIn(stats, Stat.GlobalAlwaysHit) == 0) return;
            foreach (uint name in AlwaysHitRows)
                if (name is var hit) stats[hit] = 100;
        });
        Step(PlayerStatStep.RecentHits, (player, stats, _) => { AddRecentEnemyHitStatsLocked(player, stats); });
        Step(PlayerStatStep.Ward, (player, stats, _) =>
        {
            double now = AreaTime(player);
            bool brokenNow = player.Ward.Broken && now < player.Ward.RestoresAt;
            if (brokenNow) StatsChangeIn(player.Ward.RestoresAt - now);
            if (Stat.Ward is var ward) stats[ward] = (int)player.Ward.Maximum;
            if (Stat.WardBroken is var broken) stats[broken] = brokenNow ? 1 : 0;
        });
        Step(PlayerStatStep.Resonance, (player, stats, _) =>
        {
            AddResonanceStats(player, stats);
        });
        Step(PlayerStatStep.ActiveEffectRules, (player, stats, _) =>
        {
            RefreshPlayerActiveEffectRules(player, stats);
        });
        for (int i = 0; i < steps.Length; i++)
            if (steps[i] is null) throw new InvalidOperationException($"player stat step {(PlayerStatStep)i} has no code");
        return steps;
    }

    static readonly uint[] AlwaysHitRows = [Stat.MainHandChanceToHitPct, Stat.OffHandChanceToHitPct,
        Stat.MainHandChanceToHitEvasiveMonstersPct, Stat.OffHandChanceToHitEvasiveMonstersPct];

    // The tail's inputs as a step reads them: the stats before it and the state it reads.
    // Reuses hand/equipment capture across TailPanels, TailOffence and TailCritical in the same pass,
    // and computes panel-only inputs (LifeRegeneration, BloodCharges, LifeReservation) only in TailPanels.
    static StatSnapshotTailInputs PlayerTailInputs(Player player, StatMap stats, PlayerStepOutputs outputs, StatSnapshotStage stage)
    {
        // Always record StatInput.Items so every tail rule still invalidates on equipment changes in StatGraph.
        var items = ItemsOf(player);
        var hands = outputs.PassTailHands;
        if (hands is null)
        {
            var mainRow = WeaponProfileRow(player, PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1));
            var offRow = WeaponProfileRow(player, PlayerInventories.Offhand1, items.Items(PlayerInventories.Offhand1));
            var mainInactive = InactiveFlags(player, mainRow);
            var offInactive = InactiveFlags(player, offRow);
            var catalog = ItemsFor(player);
            var activeMain = ActiveHandIn(mainRow, id => InactiveIn(mainRow, mainInactive, id), catalog);
            var activeOff = OffHandForAttack(activeMain, ActiveHandIn(offRow, id => InactiveIn(offRow, offInactive, id), catalog), catalog);
            IReadOnlyDictionary<uint, int> mainLocal = activeMain is { } am
                ? QualifiedHandLocalStatsReadOnly(player, am.Item, isMain: true, isOff: false) : EmptyLocalStats;
            IReadOnlyDictionary<uint, int> offLocal = activeOff is { } ao
                ? QualifiedHandLocalStatsReadOnly(player, ao.Item, isMain: false, isOff: true) : EmptyLocalStats;
            bool moving = player.Walk.Moving(AreaTime(player));
            outputs.PassTailHands = hands = new(mainRow, offRow, mainInactive, offInactive, mainLocal, offLocal,
                moving, SkillEffectId(player, SkillCatalog.FirstSkillId));
        }
        var pools = player.Pools;
        int evasion = PlayerEvasion(player, stats);
        var effectivePools = evasion == pools.Evasion ? pools : pools with { Evasion = evasion };
        double lifeRegenToEs = 0;
        bool lifeRecoveryCapped = false;
        int reservedLife = 0;
        int bloodHeld = 0;
        bool bloodShown = false;
        int mapLightRadiusPct = 0;
        if (stage == StatSnapshotStage.Panels)
        {
            var recoveryGet = PanelStats.WhileMoving(name => name is var key ? stats.GetValueOrDefault(key) : 0, hands.Moving);
            var (lifeRegenPerMinute, esFromLife) = PanelStats.LifeRegeneration(
                recoveryGet, pools.Life, pools.EnergyShield,
                LifeRegenerationKeystoneFactor(name => stats.GetValueOrDefault(name)));
            lifeRegenToEs = esFromLife;
            uint recoveryMargin = PetrifiedBlood.RecoveryMargin(lifeRegenPerMinute / 60);
            lifeRecoveryCapped = player.PetrifiedBlood.Active && player.PlayerLife > 0
                && (long)player.PlayerLife + recoveryMargin
                    >= (uint)((long)player.PlayerMaxLife * LowLifeThresholdPct(stats) / 100)
                || PetrifiedBlood.LifeCeilingReached(player, player.PlayerLife,
                    PetrifiedBlood.RecoveryCeilingPct(stats), recoveryMargin);
            reservedLife = stats.GetValueOrDefault(Stat.MaximumLifeLeechAmountPerLeechPlusPctPer5PctLifeReserved) == 0
                ? 0 : LifeReservationFor(player, player.Auras.Values).Reserved;
            (bloodHeld, bloodShown) = BloodChargePanelInputs(player);
            mapLightRadiusPct = MapModsOf(player)?.Get(Stat.MapPlayerLightRadiusPlusPct) ?? 0;
        }
        return new()
        {
            Stats = stats,
            Pools = effectivePools,
            Skills = SkillsFor(player),
            Items = ItemsFor(player),
            ClassRow = player.Character.ClassRow,
            MainRow = hands.MainRow,
            OffRow = hands.OffRow,
            MainInactive = hands.MainInactive,
            OffInactive = hands.OffInactive,
            MainLocal = hands.MainLocal as Dictionary<uint, int> ?? EmptyLocalStats,
            OffLocal = hands.OffLocal as Dictionary<uint, int> ?? EmptyLocalStats,
            MainLocalReadOnly = hands.MainLocal,
            OffLocalReadOnly = hands.OffLocal,
            PlayerLife = player.PlayerLife,
            PlayerMaxLife = player.PlayerMaxLife,
            ReservedLife = reservedLife,
            EnergyShieldRecharging = stage == StatSnapshotStage.Panels && player.EnergyShield.Recharging,
            LifeRecoveryCapped = lifeRecoveryCapped,
            LifeRegenerationToEnergyShield = lifeRegenToEs,
            Moving = hands.Moving,
            IsPhasing = stage == StatSnapshotStage.Panels && player.IsPhasing,
            MapLightRadiusPct = mapLightRadiusPct,
            BlindLess = stage == StatSnapshotStage.Panels ? 0 : PlayerBlindPenalty(player, stats),
            MeleeCriticalMore = stage == StatSnapshotStage.Critical ? SecondSightCriticalMore(player, stats, melee: true) : 0,
            BloodChargesHeld = bloodHeld,
            BloodChargesShown = bloodShown,
            BloodChargeCapacityBonus = stage == StatSnapshotStage.Panels ? player.BloodChargeCapacityBonus : 0,
            Ailments = [],
            SuppressionChance = 0,
            AttackEffectId = hands.AttackEffectId,
        };

        static bool InactiveIn(IReadOnlyList<InventoryItem> row, bool[] flags, uint id)
        {
            for (int i = 0; i < row.Count; i++) if (row[i].Id == id) return flags[i];
            return false;
        }
    }

    /// <summary>Runs one step (a player stat graph rule).</summary>
    internal static void RunPlayerStep(PlayerStatStep step, Player player, StatMap stats, PlayerStepOutputs outputs) =>
        PlayerSteps[(int)step](player, stats, outputs);

    public sealed record PanelSourceSnapshot(IReadOnlyDictionary<uint, int> Raw, int PlayerLevel,
        IReadOnlyDictionary<uint, int> MainHand, IReadOnlyDictionary<uint, int> OffHand, bool MainArmed, bool OffArmed);

    public static Dictionary<uint, int> CharacterPlayerStatsCore(Player player, out double baselineLifePerSecond) =>
        CachedPlayerStats(player, out baselineLifePerSecond);

    public static Dictionary<uint, int> CharacterPlayerStatsCore(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond) =>
        CachedPlayerStats(player, out baselineLifePerSecond, out baselineEnergyShieldFromLifePerSecond);

    /// <summary>Every step in order on a plain map: a fresh build (outside an area's frames, or a scope that asks for one).
    /// With <paramref name="capturePanelSources"/>, the stats before the tail too, for the skill publication.</summary>
    public static Dictionary<uint, int> CharacterPlayerStatsSnapshot(Player player, out double baselineLifePerSecond,
        out PanelSourceSnapshot? panelSources, bool capturePanelSources = false) =>
        CharacterPlayerStatsSnapshot(player, out baselineLifePerSecond, out _, out panelSources, capturePanelSources);

    public static Dictionary<uint, int> CharacterPlayerStatsSnapshot(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond, out PanelSourceSnapshot? panelSources, bool capturePanelSources = false) =>
        CharacterPlayerStatsSnapshot(player, out baselineLifePerSecond, out baselineEnergyShieldFromLifePerSecond,
            out panelSources, out _, capturePanelSources);

    static Dictionary<uint, int> CharacterPlayerStatsSnapshot(Player player, out double baselineLifePerSecond,
        out double baselineEnergyShieldFromLifePerSecond, out PanelSourceSnapshot? panelSources,
        out (long Flat, long Percent) timedLifeRegeneration, bool capturePanelSources = false)
    {
        // Snapshots made inside a graph step belong to the outer measurement.
        long statProbe = StatGraph.InRule ? 0 : ConnectionPerformance.ProbeStart();
        var stats = new PlainStatMap();
        var outputs = new PlayerStepOutputs();
        panelSources = null;
        // A nested standalone build must not register its timers or row observer on the calling rule.
        var outer = runningFrame;
        runningFrame = null;
        try
        {
            for (int i = 0; i < PlayerSteps.Length; i++)
            {
                if (capturePanelSources && (PlayerStatStep)i == PlayerStatStep.TailPanels)
                    panelSources = PanelSources(player, stats.Stats.ToFrozenDictionary());
                PlayerSteps[i](player, stats, outputs);
            }
        }
        finally { runningFrame = outer; }
        baselineLifePerSecond = outputs.BaselineLifePerSecond;
        baselineEnergyShieldFromLifePerSecond = outputs.BaselineEnergyShieldFromLifePerSecond;
        timedLifeRegeneration = outputs.TimedLifeRegeneration;
        if (statProbe != 0) player.Connection.Performance.StatBuild(statProbe);
        return stats.Stats;
    }

    // The panel's sources: the stats before the tail, and the hands'.
    static PanelSourceSnapshot PanelSources(Player player, IReadOnlyDictionary<uint, int> raw)
    {
        var (mainLocal, offLocal) = HandLocalStats(player);
        return new(raw, player.Pools.Level, mainLocal.ToFrozenDictionary(), offLocal.ToFrozenDictionary(),
            WeaponIn(player, ActiveMainHand(player)) is not null,
            OffhandWeaponFor(player) is { } off && WeaponAttributeDamage.Armed(off));
    }
}
