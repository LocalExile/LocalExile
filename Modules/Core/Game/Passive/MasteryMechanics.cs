using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>Shared, zero-allocation mechanics for Round 2 passives, masteries, triggers, and supports.</summary>
    public static class MasteryMechanics
    {
        public const int ManaModifiersToShockEffectPct = 30;

        static IReadOnlyDictionary<int, int>? armourMovementPenalties;

        /// <summary>Returns true if the player has or counts as having at least their maximum stacks of <paramref name="type"/>.</summary>
        public static bool IsAtMaximumCharges(Player player, ChargeType type, IReadOnlyDictionary<uint, int> playerStats)
        {
            int PlayerStat(uint k) => playerStats.GetValueOrDefault(k);
            var limits = ChargeMaxima.LimitsOf(type, PlayerStat, ChargesOf(player).State.Held(type));
            int held = ChargesOf(player).State.Effective(type, limits);
            return held >= limits.Maximum || ChargeScaling.CountsAsMaximum(type, PlayerStat);
        }

        /// <summary>Resolves on-hit buff/debuff triggers gated on holding maximum charges.</summary>
        public static void OnHitChargeBuffsLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
            IReadOnlyDictionary<uint, int>? skillStats, SpawnedMonster target, bool spell, bool attack,
            double now, Random random) =>
            OnHitChargeBuffsLocked(player, playerStats, skillStats, target, spell, attack, now, random, personalBuffs: true);

        /// <summary>Resolves on-hit buff/debuff triggers gated on holding maximum charges, restricting personal
        /// on-hit buffs (Arcane Surge, Onslaught) when <paramref name="personalBuffs"/> is false (traps/mines).</summary>
        public static void OnHitChargeBuffsLocked(Player player, IReadOnlyDictionary<uint, int> playerStats,
            IReadOnlyDictionary<uint, int>? skillStats, SpawnedMonster target, bool spell, bool attack,
            double now, Random random, bool personalBuffs)
        {
            if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
            int Sum(uint stat) => ActorScale.Saturate((long)playerStats.GetValueOrDefault(stat)
                + (skillStats?.GetValueOrDefault(stat) ?? 0));

            if (personalBuffs && spell && Sum(Stat.GainArcaneSurgeOnHitChanceWithSpellsWhileAtMaximumPowerChargesPct) is int surgeChance and > 0
                && IsAtMaximumCharges(player, ChargeType.Power, playerStats)
                && RandomRolls.Chance(surgeChance, 100, random))
                GainArcaneSurgeLocked(player, now);

            if (personalBuffs && Sum(Stat.GainOnslaughtOnHitChanceWhileAtMaximumFrenzyChargesPct) is int onslaughtChance and > 0
                && IsAtMaximumCharges(player, ChargeType.Frenzy, playerStats)
                && RandomRolls.Chance(onslaughtChance, 100, random))
                OnslaughtOnHitLocked(player, now, 4000);

            if (attack && target is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                && Sum(Stat.IntimidateOnHitChanceWithAttacksWhileAtMaximumEnduranceChargesPct) is int intimidateChance and > 0
                && IsAtMaximumCharges(player, ChargeType.Endurance, playerStats)
                && RandomRolls.Chance(intimidateChance, 100, random))
                ApplyIntimidateLocked(target, now, now + HitDebuffSeconds / target.RecipientDebuffRate,
                    Sum(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), Sum);
        }

        /// <summary>Adds Main-Hand Claw Life Gain on Hit and Off-Hand Claw Mana Gain on Hit.</summary>
        public static LeechSources WithClawHandGain(LeechSources sources, IReadOnlyDictionary<uint, int> playerStats,
            SkillCatalog.Unarmed? weapon, bool offHand) =>
            WithClawHandGain(sources, playerStats, weapon?.ItemClass, weapon?.LocalSources, offHand);

        /// <summary>Adds Main-Hand Claw Life Gain on Hit and Off-Hand Claw Mana Gain on Hit.</summary>
        public static LeechSources WithClawHandGain(LeechSources sources, IReadOnlyDictionary<uint, int> playerStats,
            string? itemClass, IReadOnlyDictionary<uint, int>? localSources, bool offHand)
        {
            if (!sources.Attack || string.IsNullOrEmpty(itemClass)
                || !WeaponIdentity.CountsAs(itemClass, localSources, "Claw"))
                return sources;
            int life = offHand ? 0 : Math.Max(0, playerStats.GetValueOrDefault(Stat.MainHandClawLifeGainOnHit));
            int mana = offHand ? Math.Max(0, playerStats.GetValueOrDefault(Stat.OffHandClawManaGainOnHit)) : 0;
            if (life == 0 && mana == 0) return sources;
            return sources with
            {
                GainOnHit = (
                    ActorScale.Saturate((long)sources.GainOnHit.Life + life),
                    ActorScale.Saturate((long)sources.GainOnHit.Mana + mana),
                    sources.GainOnHit.EnergyShield),
            };
        }

        /// <summary>Lightning Mastery: increases and reductions to maximum mana also apply to shock effect at 30% value.</summary>
        public static void ApplyManaModifiersToShockEffect(StatMap stats)
        {
            if (stats.GetValueOrDefault(Stat.AdditiveManaModifiersApplyToShockEffectAt30PctValue) == 0) return;
            long delta = (long)stats.GetValueOrDefault(Stat.MaximumManaPlusPct) * ManaModifiersToShockEffectPct / 100;
            if (delta == 0) return;
            AddTo(stats, Stat.ShockEffectPlusPct, delta);
        }

        /// <summary>Lightning Mastery overload for dictionary-backed stat maps.</summary>
        public static void ApplyManaModifiersToShockEffect(Dictionary<uint, int> stats)
        {
            if (stats.GetValueOrDefault(Stat.AdditiveManaModifiersApplyToShockEffectAt30PctValue) == 0) return;
            long delta = (long)stats.GetValueOrDefault(Stat.MaximumManaPlusPct) * ManaModifiersToShockEffectPct / 100;
            if (delta == 0) return;
            uint key = Stat.ShockEffectPlusPct;
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + delta);
        }

        /// <summary>Mace Mastery: returns true when the weapon counts as a Mace or Sceptre.</summary>
        public static bool IsMaceOrSceptre(string? itemClass, IReadOnlyDictionary<uint, int>? localSources) =>
            WeaponIdentity.CountsAs(itemClass, localSources, "One Hand Mace")
            || WeaponIdentity.CountsAs(itemClass, localSources, "Two Hand Mace")
            || WeaponIdentity.CountsAs(itemClass, localSources, "Sceptre");

        /// <summary>Mace Mastery: all damage with Maces and Sceptres inflicts Chill.</summary>
        public static bool WeaponAllDamageCanChill(IReadOnlyDictionary<uint, int> playerStats,
            IReadOnlyDictionary<uint, int>? skillStats, bool spell, SkillCatalog.Unarmed? weapon) =>
            WeaponAllDamageCanChill(playerStats, skillStats, spell, weapon?.ItemClass, weapon?.LocalSources);

        /// <summary>Mace Mastery: all damage with Maces and Sceptres inflicts Chill.</summary>
        public static bool WeaponAllDamageCanChill(IReadOnlyDictionary<uint, int> playerStats,
            IReadOnlyDictionary<uint, int>? skillStats, bool spell, string? itemClass, IReadOnlyDictionary<uint, int>? localSources) =>
            !spell && !string.IsNullOrEmpty(itemClass)
            && IsMaceOrSceptre(itemClass, localSources)
            && (playerStats.GetValueOrDefault(Stat.AllDamageFromMaceAndSceptreAlsoChills) != 0
                || (skillStats?.GetValueOrDefault(Stat.AllDamageFromMaceAndSceptreAlsoChills) ?? 0) != 0);

        /// <summary>Sword Mastery: returns true when the weapon counts as a Sword.</summary>
        public static bool CountsAsSword(string? itemClass, IReadOnlyDictionary<uint, int>? localSources) =>
            WeaponIdentity.CountsAs(itemClass, localSources, "One Hand Sword")
            || WeaponIdentity.CountsAs(itemClass, localSources, "Thrusting One Hand Sword")
            || WeaponIdentity.CountsAs(itemClass, localSources, "Two Hand Sword");

        /// <summary>Sword Mastery: enemy attack block reduction while attacking with a Sword.</summary>
        public static int SwordReduceEnemyBlockPct(IReadOnlyDictionary<uint, int>? skill,
            IReadOnlyDictionary<uint, int>? attacker, SkillCatalog.Unarmed? weapon, bool spell) =>
            SwordReduceEnemyBlockPct(skill, attacker, weapon?.ItemClass, weapon?.LocalSources, spell);

        /// <summary>Sword Mastery: enemy attack block reduction while attacking with a Sword.</summary>
        public static int SwordReduceEnemyBlockPct(IReadOnlyDictionary<uint, int>? skill,
            IReadOnlyDictionary<uint, int>? attacker, string? itemClass, IReadOnlyDictionary<uint, int>? localSources, bool spell)
        {
            if (spell || string.IsNullOrEmpty(itemClass)
                || !CountsAsSword(itemClass, localSources)) return 0;
            long total = skill?.GetValueOrDefault(Stat.WhileUsingSwordReduceEnemyBlockPct) ?? 0;
            if (!ReferenceEquals(skill, attacker) && attacker is not null)
                total += attacker.GetValueOrDefault(Stat.WhileUsingSwordReduceEnemyBlockPct);
            return total > 0 ? ActorScale.Saturate(total) : 0;
        }

        /// <summary>Returns true if the player currently has any active damaging ailment (Ignite, Bleed, or Poison).</summary>
        public static bool HasActiveDamagingAilment(Player player, double now) =>
            player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now) > 0
            || player.IncomingAilments.Bleeding(now)
            || player.IncomingAilments.PoisonStacks(now) > 0;

        /// <summary>Returns true if the player has any active non-damaging ailment
        /// (Chill, Freeze, Shock, Scorch, Brittle, or Sap).</summary>
        public static bool HasActiveNonDamagingAilment(Player player, double now) =>
            HasActiveNonDamagingAilment(player, now, exclude: null);

        /// <summary>Returns true if the player has any active non-damaging ailment
        /// (Chill, Freeze, Shock, Scorch, Brittle, or Sap), optionally excluding
        /// <paramref name="exclude"/> so same-kind ground sources can compete.</summary>
        public static bool HasActiveNonDamagingAilment(Player player, double now,
            PlayerElementalAilments.Kind? exclude) =>
            exclude != PlayerElementalAilments.Kind.Chill
                && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, now) > 0
            || exclude != PlayerElementalAilments.Kind.Freeze
                && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, now) > 0
            || exclude != PlayerElementalAilments.Kind.Shock
                && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, now) > 0
            || player.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) > 0
            || player.RuleAilments.Magnitude((int)AlternateKind.Brittle, now) > 0
            || player.RuleAilments.Magnitude((int)AlternateKind.Sap, now) > 0
            || HasAilmentGround(player, now, exclude);

        /// <summary>Mastery: damaging ailments cannot be inflicted on the player if they already have one.</summary>
        public static bool AllowsPlayerDamagingAilment(Player player, Func<uint, int> get, double now) =>
            get(Stat.CannotHaveMoreThan1DamagingAilment) == 0 || !HasActiveDamagingAilment(player, now);

        /// <summary>Mastery: non-damaging ailments cannot be inflicted on the player if they already have one.</summary>
        public static bool AllowsPlayerNonDamagingAilment(Player player, Func<uint, int> get, double now) =>
            get(Stat.CannotHaveMoreThan1NonDamagingAilment) == 0 || !HasActiveNonDamagingAilment(player, now);

        /// <summary>Inherent movement speed penalty (%) from equipped body armour and active shield, returning 0 when ignored.</summary>
        public static int ArmourMovementPenaltyPct(Player player, IReadOnlyDictionary<uint, int> sources)
        {
            if (sources.GetValueOrDefault(Stat.IgnoreArmourMovementPenalties) != 0) return 0;
            var map = ArmourMovementMap();
            if (map.Count == 0) return 0;
            var catalog = ItemsFor(player);
            int total = 0;
            var equipment = EquipmentForStats(player);
            for (int i = 0; i < equipment.Count; i++)
            {
                var (row, equipped) = equipment[i];
                if (row is not (PlayerInventories.BodyArmour or PlayerInventories.Offhand1)) continue;
                if (IsInactive(player, equipped.Id)) continue;
                if (catalog.ByHash(equipped.Item.TypeHash) is not { } baseType) continue;
                if (map.TryGetValue(baseType.Row, out int penalty) && penalty < 0)
                    total += penalty;
            }
            return total;
        }

        static IReadOnlyDictionary<int, int> ArmourMovementMap()
        {
            if (armourMovementPenalties is { } existing) return existing;
            var result = new Dictionary<int, int>();
            if (ClientTables.Has("ArmourTypes"))
            {
                var table = ClientTables.Table("ArmourTypes");
                foreach (var row in table)
                    if (row.IntOrNull("BaseItemTypesKey") is int key
                        && row.Has("IncreasedMovementSpeed")
                        && row.Int("IncreasedMovementSpeed") is int move && move < 0)
                        result[key] = move;
            }
            armourMovementPenalties = result;
            return result;
        }

        /// <summary>Trap Mastery: recover X Life when an enemy triggers your trap.</summary>
        public static void RecoverOnTrapTriggeredLocked(Player player, IReadOnlyDictionary<uint, int> ownerStats)
        {
            if (player.PlayerLife == 0) return;
            int life = ownerStats.GetValueOrDefault(Stat.GainXLifeOnTrapTriggeredByAnEnemy);
            if (life <= 0) return;
            if (ownerStats.GetValueOrDefault(Stat.CannotRecoverLife) != 0
                || ownerStats.GetValueOrDefault(Stat.KeystoneVaalPact) != 0)
                return;
            var session = LeechOf(player);
            uint before = player.PlayerLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, life, ref session.LifeInstantCarry, minimum: 1);
            session.InstantLifeChanged |= before != player.PlayerLife;
            TrimLeechLocked(player);
        }

        /// <summary>Impale Mastery: bleeding DoT multiplier bonus per Impale stack on the target.</summary>
        public static int BleedDotMultiplierPerImpale(int impaleStacks, IReadOnlyDictionary<uint, int>? playerStats,
            IReadOnlyDictionary<uint, int>? skillStats = null)
        {
            if (impaleStacks <= 0) return 0;
            long perImpale = (playerStats?.GetValueOrDefault(Stat.BleedDotMultiplierPlusPerImpaleOnEnemy) ?? 0L)
                + (skillStats?.GetValueOrDefault(Stat.BleedDotMultiplierPlusPerImpaleOnEnemy) ?? 0L);
            return perImpale == 0 ? 0 : ActorScale.Saturate(perImpale * impaleStacks);
        }

        /// <summary>Returns minimum age in ms for aggravating older bleeds on hit (0 if not enabled).</summary>
        public static int AggravateBleedOlderThanMs(IReadOnlyDictionary<uint, int>? playerStats,
            IReadOnlyDictionary<uint, int>? skillStats = null) =>
            ActorScale.Saturate((long)(playerStats?.GetValueOrDefault(Stat.AggravateBleedingOlderThanMsOnHit) ?? 0)
                + (skillStats?.GetValueOrDefault(Stat.AggravateBleedingOlderThanMsOnHit) ?? 0));

        /// <summary>Returns chance (0..100) to aggravate bleeding on an exerted attack hit.</summary>
        public static int ExertedAggravateChance(IReadOnlyDictionary<uint, int>? playerStats,
            IReadOnlyDictionary<uint, int>? skillStats = null) =>
            (int)Math.Clamp((long)(playerStats?.GetValueOrDefault(Stat.AggravateBleedingOnExertedAttackHitChancePct) ?? 0)
                + (skillStats?.GetValueOrDefault(Stat.AggravateBleedingOnExertedAttackHitChancePct) ?? 0), 0, 100);

        /// <summary>Applies mastery bleed aggravation triggers on hit (older-than-ms &amp; exerted attack hit chance).</summary>
        public static bool ApplyMasteryBleedAggravateLocked(SpawnedMonster target, MonsterIgnites.Settings settings,
            bool exerted, IReadOnlyDictionary<uint, int>? playerStats, IReadOnlyDictionary<uint, int>? skillStats,
            double now, Random random)
        {
            if (!target.Bleeds.Burning) return false;
            bool aggravated = false;

            int olderThanMs = settings.AggravateOlderThanMs;
            if (olderThanMs > 0 && target.Bleeds.AggravateOlderThan(now, olderThanMs / 1000.0) > 0)
                aggravated = true;

            if (exerted)
            {
                int exertChance = ExertedAggravateChance(playerStats, skillStats);
                if (exertChance > 0 && RandomRolls.Chance(exertChance, 100, random))
                {
                    target.Bleeds.Aggravate();
                    aggravated = true;
                }
            }

            return aggravated;
        }

        /// <summary>Cruelty Support: returns true if skill carries either <c>supported_by_cruelty</c> or <c>hits_grant_cruelty</c>.</summary>
        public static bool GrantsCruelty(IReadOnlyDictionary<uint, int> skill) =>
            skill.GetValueOrDefault(CrueltySupportedStat) != 0 || skill.GetValueOrDefault(Stat.HitsGrantCruelty) != 0;

        /// <summary>Apply tag-restricted modifiers to this skill only, after supports can turn it into a trap.</summary>
        public static void ApplyTaggedSkillStats(Player player, int effect, Dictionary<uint, int> own,
            IReadOnlyList<GemSupports.Applied> supports)
        {
            var skills = SkillsFor(player);
            var raw = RawGemStats(player);
            long Read(uint key) => (long)own.GetValueOrDefault(key) + raw.GetValueOrDefault(key);
            void Add(uint key, long value)
            {
                if (value != 0) own[key] = ActorScale.Saturate(own.GetValueOrDefault(key) + value);
            }

            var effectId = skills.EffectId(effect);
            if (TargetStateModifiers.IsDoubleStrikeEffect(effectId) || IsDualStrike(effectId))
                Add(Stat.GainSoulEaterFor20SecondsOnRareOrUniqueKillChancePct,
                    Read(Stat.DoubleAndDualStrikeSoulEaterFor20SecondsOnRareOrUniqueKillChancePct));
            if (IsSmite(effect) || IsStaticStrike(effect))
                Add(Stat.KillingBlowConsumesCorpseRestorePctLife, Read(Stat.SmiteStaticStrikeKillingBlowConsumesCorpseRestorePctLife));

            long duration = 0;
            if (skills.HasType(effect, "Chaos"))
            {
                duration += Read(Stat.ChaosSkillEffectDurationPlusPct);
                Add(Stat.BaseChanceToIgnitePct, Read(Stat.ChaosSkillChanceToIgnitePct));
            }
            if (skills.HasType(effect, "Hex"))
                duration += Read(Stat.HexSkillDurationPlusPct);
            if (skills.HasType(effect, "Physical"))
                duration += Read(Stat.PhysicalSkillEffectDurationPer12IntelligencePlusPct) * (player.Pools.Intelligence / 12);
            if (Read(Stat.TrapSkillEffectDurationPlusPct) is long trap and not 0
                && (Supports.Of(effect)?.Types.Contains(32) == true || supports.Any(s => s.Effect.Added.Contains(32))))
                duration += trap;
            Add(SkillDurationModifiers.IncreasedDuration, duration);
            if (IsChannelledScourgeArrow(effect))
            {
                Add(Stat.VirulentArrowAdditionalSporesAtMaxStages, raw.GetValueOrDefault(Stat.VirulentArrowAdditionalSporesAtMaxStages));
                Add(Stat.VirulentArrowChanceToPoisonPctPerStage, raw.GetValueOrDefault(Stat.VirulentArrowChanceToPoisonPctPerStage));
            }
            if (skills.IsAttack(effect))
            {
                Add(Stat.DamageOverTimePlusPct, Read(Stat.DamageOverTimePlusPctWithAttackSkills));
                if (skills.IsArea(effect))
                    Add(Stat.AccuracyRatingPlusPct, Read(Stat.AreaSkillAccuracyRatingPlusPct));
                if (skills.IsChannelled(effect))
                {
                    Add(Stat.AttackSpeedPlusPct, Read(Stat.AttackSpeedPlusPctWithChannellingSkills));
                    Add(Stat.AttackDamagePlusPct, Read(Stat.AttackDamagePlusPctWithChannellingSkills));
                }
            }
            if (Read(Stat.CriticalStrikeMultiplierPlusWithHeraldSkills) is long herald and not 0
                && skills.EffectId(effect) is { } heraldId && IsHeraldAura(heraldId))
                Add(Stat.BaseCriticalStrikeMultiplierPlus, herald);
            if (Read(Stat.NonProjectileChainingLightningSkillAdditionalChains) is long chains and not 0
                && skills.HasType(effect, "Lightning") && skills.HasType(effect, "Chains") && !skills.IsProjectile(effect))
                Add(Stat.NumberOfChains, chains);
            if (skills.RequiresShield(effect))
            {
                long perBlock = Read(Stat.DamagePlusPctWithShieldSkillsPer2PctAttackBlock);
                int block = Math.Max(0, Math.Min(player.Pools.BlockChance, player.Pools.BlockChanceMax));
                Add(Stat.DamagePlusPct, Read(Stat.DamagePlusPctWithShieldSkills) + perBlock * (block / 2));
            }
            if (Read(Stat.ScorchOnCriticalStrikeWithFireSkills) != 0 && skills.HasType(effect, "Fire"))
                own[Stat.ScorchOnCriticalStrike] = 1;
            if (Read(Stat.FrostburnOnCriticalStrikeWithColdSkills) != 0 && skills.HasType(effect, "Cold"))
                own[Stat.FrostburnOnCriticalStrike] = 1;
            if (Read(Stat.SapOnCriticalStrikeWithLightningSkills) != 0 && skills.HasType(effect, "Lightning"))
                own[Stat.SapOnCriticalStrike] = 1;
            if (Read(Stat.ArcanistBrandUnnerveOnHit) != 0 && skills.IsSpell(effect)
                && supports.Any(s => s.Effect.Id == ArcanistBrandSupportEffect))
                Add(Stat.ChanceToUnnerveOnHitWithSpellsPct, 100);
            if (Read(Stat.LinkSkillCostLifeInsteadOfMana) != 0 && skills.HasType(effect, "Link"))
                own[Stat.SkillCostLifeInsteadOfMana] = 1;
            if (Read(Stat.TriggeredSpellSpellDamagePlusPct) is long triggered and not 0 && skills.IsSpell(effect)
                && (own.GetValueOrDefault(Stat.SkillIsTriggered) != 0 || Supports.Of(effect)?.Types.Contains(36) == true
                    || supports.Any(s => s.Effect.Added.Contains(36))))
                Add(Stat.SpellDamagePlusPct, triggered);
            if (skills.IsMovement(effect))
            {
                if (Read(Stat.MovementSkillsDealNoPhysicalDamage) != 0) own[Stat.BaseDealNoPhysicalDamage] = 1;
                if (skills.IsAttack(effect)) Add(Stat.AttackSpeedPlusPct, Read(Stat.MovementAttackSkillsAttackSpeedPlusPct));
            }
        }

        /// <summary>Reservation Mastery: "Non-Curse Aura Skills have 50% increased Duration" folds
        /// <c>skill_effect_duration_+%_with_non_curse_aura_skills</c> onto Aura skills that are not Curses (Hex, Mark).
        /// Runs after the skill's base-aura flag is set, so a support that makes the skill an Aura counts.</summary>
        public static void ApplyNonCurseAuraDuration(Player player, int effect, Dictionary<uint, int> own)
        {
            long auraDuration = (long)own.GetValueOrDefault(Stat.SkillEffectDurationPlusPctWithNonCurseAuraSkills)
                + RawGemStat(player, Stat.SkillEffectDurationPlusPctWithNonCurseAuraSkills);
            if (auraDuration == 0) return;
            var skills = SkillsFor(player);
            if (own.GetValueOrDefault(OwnAuraRestriction.BaseAura) == 0
                || skills.HasType(effect, "Hex") || skills.HasType(effect, "Mark")
                || skills.HasType(effect, "Curse") || own.GetValueOrDefault(OwnAuraRestriction.Curse) != 0) return;
            own[SkillDurationModifiers.IncreasedDuration] = ActorScale.Saturate(
                (long)own.GetValueOrDefault(SkillDurationModifiers.IncreasedDuration) + auraDuration);
        }
    }
}
