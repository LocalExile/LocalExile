using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Above any item, gem or jewel attribute requirement.
    const int IgnoredAttributeRequirement = 10000;

    // The tail of the player's stats (PlayerStatSteps.cs: TailPanels, TailOffence, TailCritical): the character panel's
    // derived rows, the default attack's hit and ailment rows, accuracy, critical and off-hand rows. Each stage reads only
    // StatSnapshotTailInputs: the stats before it and the state read into the inputs.

    /// <summary>Everything the tail reads.</summary>
    public sealed record StatSnapshotTailInputs
    {
        /// <summary>The stats before the tail, which it changes in place.</summary>
        public required StatMap Stats;
        public required CharacterStats.Pools Pools;
        public required SkillCatalog Skills;
        public required ItemCatalog Items;
        public required int ClassRow;
        /// <summary>The active set's hands, rows 2 and 3 (immutable item records), and which of them are inactive.</summary>
        public required IReadOnlyList<InventoryItem> MainRow, OffRow;
        public required bool[] MainInactive, OffInactive;
        public required IReadOnlyDictionary<uint, int> MainLocal, OffLocal;
        public required uint PlayerLife, PlayerMaxLife;
        public int ReservedLife;
        public required bool EnergyShieldRecharging;
        /// <summary>Petrified Blood runs and Life is above Low Life, or Life is at a "cannot recover above X%" ceiling:
        /// the client's own recovery step must not raise it past the boundary, so <c>life_recovery_per_minute</c> is
        /// published as 0.</summary>
        public required bool LifeRecoveryCapped;
        public required double LifeRegenerationToEnergyShield;
        /// <summary>Walking when the head was read: the while-moving regeneration in the Recovery rows (PanelStats.WhileMoving).</summary>
        public required bool Moving;
        public bool IsPhasing;
        public int MapLightRadiusPct;
        public int BlindLess;
        public int MeleeCriticalMore;
        public required int BloodChargesHeld;
        public int BloodChargeCapacityBonus;
        public required bool BloodChargesShown;
        /// <summary>is_ignited, is_chilled, is_frozen, is_shocked, after reconciliation.</summary>
        public required int[] Ailments;
        public double ActionFactor;
        public required int SuppressionChance;
        public required string? AttackEffectId;
        public bool HasClient = true;

        public IReadOnlyList<InventoryItem> Row(byte row) => row switch
        {
            PlayerInventories.Weapon1 => MainRow,
            PlayerInventories.Offhand1 => OffRow,
            _ => throw new InvalidOperationException($"the stat snapshot's tail reads rows 2 and 3, not {row}"),
        };

        public bool Inactive(uint id)
        {
            for (int i = 0; i < MainRow.Count; i++) if (MainRow[i].Id == id) return MainInactive[i];
            for (int i = 0; i < OffRow.Count; i++) if (OffRow[i].Id == id) return OffInactive[i];
            throw new InvalidOperationException($"the stat snapshot's tail asked about item {id}, outside rows 2 and 3");
        }
    }

    /// <summary>Same keys and values in the same enumeration order.</summary>
    public static bool SameInOrder<TKey>(Dictionary<TKey, int> a, Dictionary<TKey, int> b) where TKey : notnull
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        using var x = a.GetEnumerator();
        using var y = b.GetEnumerator();
        while (x.MoveNext())
        {
            if (!y.MoveNext()) return false;
            if (!EqualityComparer<TKey>.Default.Equals(x.Current.Key, y.Current.Key) || x.Current.Value != y.Current.Value) return false;
        }
        return !y.MoveNext();
    }

    /// <summary>Same keys and values for any <see cref="IReadOnlyDictionary{TKey, TValue}"/> (fast paths for identical
    /// references and <see cref="StatsMap"/>).</summary>
    public static bool SameInOrder(IReadOnlyDictionary<uint, int> a, IReadOnlyDictionary<uint, int> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is StatsMap smA && b is StatsMap smB)
        {
            if (smA.Parent is not null || smB.Parent is not null)
            {
                if (smA.Count != smB.Count) return false;
                foreach (var (k, v) in smA) if (!smB.TryGetValue(k, out int bv) || bv != v) return false;
                return true;
            }
            return smA.OwnSpan.SequenceEqual(smB.OwnSpan);
        }
        if (a is Dictionary<uint, int> da && b is Dictionary<uint, int> db) return SameInOrder(da, db);
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a) if (!b.TryGetValue(k, out int bv) || bv != v) return false;
        return true;
    }

    public enum StatSnapshotStage { Panels, Offence, Critical }

    /// <summary>Game_STAT_SNAPSHOT_VERIFY=1 (or a test): a reused result is also computed again and compared.</summary>
    public static bool VerifyStatSnapshotTail = Environment.GetEnvironmentVariable("Game_STAT_SNAPSHOT_VERIFY") == "1";
    // Reads the tail's inputs. Called where the tail starts, after the head; stats is the head's (not copied).
    public static StatSnapshotTailInputs ReadStatSnapshotTailInputs(Player player, StatMap stats,
        IReadOnlyDictionary<uint, int> mainLocal, IReadOnlyDictionary<uint, int> offLocal,
        double lifeRegenerationToEnergyShield, bool moving)
    {
        var items = ItemsOf(player);
        var mainRow = EnergyBladeRow(player, PlayerInventories.Weapon1, items.Items(PlayerInventories.Weapon1));
        var offRow = EnergyBladeRow(player, PlayerInventories.Offhand1, items.Items(PlayerInventories.Offhand1));
        var (bloodHeld, bloodShown) = BloodChargePanelInputs(player);
        var recoveryGet = PanelStats.WhileMoving(name => name is var key ? stats.GetValueOrDefault(key) : 0, moving);
        var (lifeRegenPerMinute, _) = PanelStats.LifeRegeneration(
            recoveryGet, player.Pools.Life, player.Pools.EnergyShield,
            LifeRegenerationKeystoneFactor(name => stats.GetValueOrDefault(name)));
        uint recoveryMargin = PetrifiedBlood.RecoveryMargin(lifeRegenPerMinute / 60);
        var pools = player.Pools;
        int evasion = PlayerEvasion(player, stats);
        return new()
        {
            Stats = stats, Pools = evasion == pools.Evasion ? pools : pools with { Evasion = evasion },
            Skills = SkillsFor(player), Items = ItemsFor(player), ClassRow = player.Character.ClassRow,
            MainRow = mainRow, OffRow = offRow,
            MainInactive = [.. mainRow.Select(i => IsInactive(player, i.Id))], OffInactive = [.. offRow.Select(i => IsInactive(player, i.Id))],
            MainLocal = mainLocal, OffLocal = offLocal,
            PlayerLife = player.PlayerLife, PlayerMaxLife = player.PlayerMaxLife,
            ReservedLife = stats.GetValueOrDefault(Stat.MaximumLifeLeechAmountPerLeechPlusPctPer5PctLifeReserved) == 0
                ? 0 : LifeReservationFor(player, player.Auras.Values).Reserved,
            EnergyShieldRecharging = player.EnergyShield.Recharging,
            LifeRecoveryCapped = player.PetrifiedBlood.Active && player.PlayerLife > 0
                && (long)player.PlayerLife + recoveryMargin
                    >= (uint)((long)player.PlayerMaxLife * LowLifeThresholdPct(stats) / 100)
                || PetrifiedBlood.LifeCeilingReached(player, player.PlayerLife,
                    PetrifiedBlood.RecoveryCeilingPct(stats), recoveryMargin),
            LifeRegenerationToEnergyShield = lifeRegenerationToEnergyShield, Moving = moving,
            IsPhasing = player.IsPhasing, MapLightRadiusPct = MapModsOf(player)?.Get(Stat.MapPlayerLightRadiusPlusPct) ?? 0,
            BlindLess = PlayerBlindPenalty(player, stats),
            MeleeCriticalMore = SecondSightCriticalMore(player, stats, melee: true),
            BloodChargesHeld = bloodHeld, BloodChargesShown = bloodShown,
            BloodChargeCapacityBonus = player.BloodChargeCapacityBonus,
            Ailments = [], SuppressionChance = 0,
            AttackEffectId = SkillEffectId(player, SkillCatalog.FirstSkillId),
            HasClient = player.HasClient,
        };
    }

    // The tail: reads only inputs (and the game data). Changes inputs.Stats in place and returns it.
    static StatMap ComputeStatSnapshotTail(StatSnapshotTailInputs inputs, StatSnapshotStage stage)
    {
        var stats = inputs.Stats;
        var pools = inputs.Pools;
        var mainLocal = inputs.MainLocal;
        var offLocal = inputs.OffLocal;
        int Get(uint k) => stats.GetValueOrDefault(k);
        (Item Item, ItemCatalog.BaseType? Type)? ActiveMainHand() => ActiveHandIn(inputs.MainRow, inputs.Inactive, inputs.Items);
        (Item Item, ItemCatalog.BaseType? Type)? AttackOffHand() =>
            OffHandForAttack(ActiveMainHand(), ActiveHandIn(inputs.OffRow, inputs.Inactive, inputs.Items), inputs.Items);
        SkillCatalog.Unarmed WeaponFor() => WeaponIn(inputs.Skills, inputs.Items, inputs.ClassRow, ActiveMainHand(), mainHand: true, level: pools.Level)
            ?? inputs.Skills.UnarmedFor(inputs.ClassRow);
        SkillCatalog.Unarmed? OffhandWeaponFor() =>
            ActiveMainHand()?.Type is { } type && inputs.Skills.WeaponBase(type.Row) is not null
                ? WeaponIn(inputs.Skills, inputs.Items, inputs.ClassRow, AttackOffHand(), offHand: true, level: pools.Level) : null;
        WeaponProfile Profile() => WeaponProfileFrom(inputs.Row, inputs.Inactive, inputs.Items, activeSet: true,
            () => throw new InvalidOperationException("the active set's profile does not look at the stored off hands"));
        bool MeleeAttack() => Profile().Melee;
        bool OnLowLife(IReadOnlyDictionary<uint, int> player) => CriticalOnLowLife(inputs.PlayerLife, inputs.PlayerMaxLife, player);
        int AttackMultiplier(IReadOnlyDictionary<uint, int> player) =>
            AttackCriticalMultiplier(pools, Profile().Unarmed, MeleeAttack(), spell: false, player);
        int ScopedAccuracy(WeaponProfile equipped, WeaponProfile selected, long localDifference)
        {
            if (selected == equipped && localDifference == 0)
                return PlayerAccuracyModifiers.Unselected(pools, Get(PlayerAccuracyModifiers.BootsMore), inputs.BlindLess);
            long Raw(uint key) => Get(key);
            long flatDifference = selected == equipped ? 0
                : AccuracyRating.Flat(selected, Raw, includeLocal: false) - AccuracyRating.Flat(equipped, Raw, includeLocal: false);
            long increaseDifference = selected == equipped ? 0
                : AccuracyRating.Increased(selected, Raw) - AccuracyRating.Increased(equipped, Raw);
            return PlayerAccuracyModifiers.Selected(pools, selected, _ => 0,
                Get(PlayerAccuracyModifiers.BootsMore), localDifference, inputs.BlindLess, flatDifference, increaseDifference);
        }

        if (stage == StatSnapshotStage.Panels)
        {
            if (inputs.HasClient)
            {
                bool projectileAttack = OrdinaryRangedAttack.ProjectileId(Profile()) is not null;
                // Calculate every row against the same snapshot before publishing any of them.
                var panel = PanelStats.Compute(Get, n => mainLocal.GetValueOrDefault(n), n => offLocal.GetValueOrDefault(n),
                    playerLevel: pools.Level, mainArmed: WeaponIn(inputs.Skills, inputs.Items, inputs.ClassRow, ActiveMainHand(), mainHand: true) is not null,
                    offArmed: OffhandWeaponFor() is not null, mainProjectileAttack: projectileAttack,
                    offProjectileAttack: projectileAttack && AttackOffHand() is { Type.Class: "Wand" });
                var poolRows = PanelStats.FromPools(Get, pools);
                var defenceRows = PanelStats.Defence(Get, pools, pools.ArmourAt(inputs.Moving),
                    Monsters.BaseDamage(pools.Level), Monsters.BaseAccuracy(pools.Level));
                var recoveryRows = PanelStats.Recovery(PanelStats.WhileMoving(Get, inputs.Moving), pools.Life, pools.Mana,
                    LifeRegenerationKeystoneFactor(Get), pools.EnergyShield);
                // Leech limits and the client display use the full maximum pool. Petrified Blood caps only the
                // recovery actually applied, not the instance's contribution or its displayed cap.
                var leechRows = LeechLimits.Compute(Get, pools.Life, pools.Mana, pools.EnergyShield, OnLowLife(stats), inputs.ReservedLife);
                var flaskRows = FlaskCharges.GainStats(Get);
                ReadOnlySpan<(uint, int)> shieldRows =
                [
                    (Stat.EnergyShieldRecoveryPerMinute, (int)Math.Round(EnergyShield.PredictionPerMinute(pools.EnergyShield, Get, inputs.EnergyShieldRecharging) + inputs.LifeRegenerationToEnergyShield)),
                    (Stat.TotalEnergyShieldRecoveryPerMinuteFromRegeneration, (int)Math.Round(EnergyShield.RegenPerMinute(pools.EnergyShield, Get) + inputs.LifeRegenerationToEnergyShield)),
                    (Stat.EnergyShieldRechargeRatePerMinute, (int)Math.Round(EnergyShield.ShieldRechargePerMinute(pools.EnergyShield, Get))),
                    (Stat.EnergyShieldRechargeActive, 0)
                ];
                var maxima = ChargeMaxima.Compute(Get);
                void PublishRows(List<(uint Stat, int Value)> rows)
                {
                    foreach (var (stat, value) in rows) stats[stat] = value;
                }
                PublishRows(panel);
                PublishRows(poolRows);
                PublishRows(defenceRows);
                PublishRows(recoveryRows);
                PublishRows(leechRows);
                PublishRows(flaskRows);
                foreach (var (stat, value) in shieldRows) stats[stat] = value;
                PublishRows(maxima);
                // Special maxima mirror completed standard maxima, including explicit final replacements.
                foreach (var (stat, value) in ChargePanelStats.MirroredMaximums(Get))
                    if (stat is var key) stats[key] = value;
                // Reap's Blood Charges: the count held, the maximum and the rows' gate (BloodChargePanelRows).
                foreach (var (stat, value) in BloodChargePanelRows(inputs.BloodChargesHeld, inputs.BloodChargesShown, Get, inputs.BloodChargeCapacityBonus))
                    if (stat is var key) stats[key] = value;
                // Petrified Blood and "cannot recover above X%": the client's Life step reads life_recovery_per_minute, not
                // the display total, and it only clamps to the maximum pool. Publish 0 while recovery stops at the boundary.
                if (inputs.LifeRecoveryCapped && Stat.LifeRecoveryPerMinute is var lifeRecovery)
                    stats[lifeRecovery] = 0;
            }
            else
            {
                // Headless server-driven actors (no client UI sheet): compute only gameplay-read charge maxima.
                foreach (var (stat, value) in ChargeMaxima.Compute(Get))
                    stats[stat] = value;
            }
            // Requirement checks read virtual_*_for_requirements (0x3d1b-0x3d1d, 0x1421f3a40); default them to the
            // resolved attributes without clobbering pre-existing overrides.
            // Supreme Ostentation (keystone_supreme_prodigy) ignores attribute requirements: the client checks only these
            // stats, so publish a value no requirement reaches (the server's own checks read the keystone directly).
            if (Get(Stat.KeystoneSupremeProdigy) != 0)
            {
                stats[Stat.VirtualStrengthForRequirements] = IgnoredAttributeRequirement;
                stats[Stat.VirtualDexterityForRequirements] = IgnoredAttributeRequirement;
                stats[Stat.VirtualIntelligenceForRequirements] = IgnoredAttributeRequirement;
            }
            stats.TryAdd(Stat.VirtualStrengthForRequirements, Get(Stat.Strength));
            stats.TryAdd(Stat.VirtualDexterityForRequirements, Get(Stat.Dexterity));
            stats.TryAdd(Stat.VirtualIntelligenceForRequirements, Get(Stat.Intelligence));
            if (inputs.HasClient)
            {
                // Client player light (0x141659b80 / 0x141656e50) reads virtual_light_radius_+% (0x1e59, calculator
                // 0x142745510: light_radius_+% + light_radius_+%_while_phased while phased) and
                // virtual_blind_does_not_affect_light_radius (0x2fa8, calculator 0x1428b52f0: keystone_blind_monk ||
                // blind_does_not_affect_light_radius). Direct light stats (blinded, unique_loris_lantern_golden_light,
                // disable_player_light, light_radius_scales_with_energy_shield) pass through from character stat sources.
                bool phased = inputs.IsPhasing || Get(Stat.PhaseThroughObjects) != 0;
                int virtualLight = ActorScale.Saturate((long)Get(Stat.LightRadiusPlusPct)
                    + (phased ? Get(Stat.LightRadiusPlusPctWhilePhased) : 0) + inputs.MapLightRadiusPct);
                if (virtualLight != 0)
                    stats[Stat.VirtualLightRadiusPlusPct] = virtualLight;
                if (Get(Stat.KeystoneBlindMonk) != 0 || Get(Stat.BlindDoesNotAffectLightRadius) != 0)
                    stats[Stat.VirtualBlindDoesNotAffectLightRadius] = 1;
            }
            // Derive once from the resolved final rating, after pools and explicit stat replacements. Only this
            // temporary dictionary changes; repeated builds and removal cannot feed the bonus back into raw sources.
            if ((Get(ArmourAttackDamage.Per450Armour) != 0 || Get(ArmourAttackDamage.Per450Evasion) != 0)
                && Stat.AttackDamagePlusPct is var attackDamage)
                stats[attackDamage] = ArmourAttackDamage.Total(Get(Stat.AttackDamagePlusPct),
                    Get(Stat.PhysicalDamageReductionRating), Get(ArmourAttackDamage.Per450Armour),
                    Get(Stat.EvasionRating), Get(ArmourAttackDamage.Per450Evasion));
            if (Get(Stat.AttackDamagePlus1PctPer300OfMinOfArmourOrEvasion) is int perseverance and not 0
                && Stat.AttackDamagePlusPct is var perseveranceAttack)
                stats[perseveranceAttack] = ActorScale.Saturate(Get(perseveranceAttack)
                    + (long)perseverance * (Math.Max(0, Math.Min(Get(Stat.PhysicalDamageReductionRating), Get(Stat.EvasionRating))) / 300L));
            return stats;
        }
        if (stage == StatSnapshotStage.Offence)
        {
            // Release calculations, item-requirement checks (quivers require main_hand_weapon_type == 9 / Bow,
            // 0x1421f3925) and initial player creation all share the active hands' native weapon types and dual-wield
            // flag, including after weapon swaps.
            int mainType = WeaponTypeStats.Of(ActiveMainHand()?.Type?.Class);
            int offType = WeaponTypeStats.Of(AttackOffHand()?.Type?.Class);
            stats.TryAdd(Stat.MainHandWeaponType, mainType);
            stats.TryAdd(Stat.OffHandWeaponType, offType);
            stats.TryAdd(Stat.IsDualWielding, WeaponTypeStats.IsDualWielding(mainType, offType,
                Get(Stat.UnarmedCountsAsDualWielding) != 0) ? 1 : 0);
            stats[WeaponIdentity.MainAllOneHandMelee] = WeaponIdentity.AllOneHandMelee(mainLocal) ? 1 : 0;
            stats[WeaponIdentity.OffAllOneHandMelee] = WeaponIdentity.AllOneHandMelee(offLocal) ? 1 : 0;
            // Dual Wielding Mastery's generic increase applies to hits and damage over time, once per fresh snapshot.
            if (Get(Stat.DamagePlusPctWhileWieldingTwoDifferentWeaponTypes) is int differentDamage and not 0
                && WeaponIdentity.WieldingDifferentTypes(Get))
                stats[Stat.DamagePlusPct] = Get(Stat.DamagePlusPct) + differentDamage;
            // Dreadful Attitude: increased damage per complete 5 of the lowest final attribute, from this snapshot only.
            if (Get(LowestAttributeDamage) is int perFive and not 0 && Stat.DamagePlusPct is var damageKey)
                stats[damageKey] = (int)Math.Clamp(Get(Stat.DamagePlusPct) + (long)perFive
                    * (Math.Min(Get(Stat.Strength), Math.Min(Get(Stat.Dexterity), Get(Stat.Intelligence))) / 5), int.MinValue, int.MaxValue);
            // Prodigal Perfection counts complete hundreds of final maximum mana, with the native description's 40% cap.
            if (Get(Stat.SpellDamagePlusPctPer100MaximumManaUpTo60Pct) is int perHundredMana and not 0)
            {
                long increased = (long)Math.Max(0, Get(Stat.MaximumMana)) / 100 * perHundredMana;
                stats[Stat.SpellDamagePlusPct] = ActorScale.Saturate(Get(Stat.SpellDamagePlusPct) + Math.Min(40, increased));
            }
            // Aristocrat: "cannot be X if A is higher than B" becomes the plain cannot_be_X while it holds (strictly higher),
            // which the Defence tab shows and the ailment consumer reads.
            foreach (var (conditional, plain, higher, lower) in AttributeAilmentConditions)
                if (Get(conditional) != 0 && Get(higher) > Get(lower) && plain is var plainKey)
                    stats[plainKey] = 1;
            if (Stat.SkillUsesMainHand is var usesMainHand) stats[usesMainHand] = 1;
            if (!inputs.HasClient) return stats;
            // Publish the default attack's hit for each hand that can swing (client Character Sheet Offence tab).
            var equipped = Profile();
            var mainWeapon = WeaponFor();
            var mainProfile = AttackWeaponProfile(equipped, mainWeapon);
            int mainAccuracy = ScopedAccuracy(equipped, mainProfile, localDifference: 0);
            var attackConversion = SupportedAttackDamage.WithWeaponGains(
                DamageStats.Conversion(stats, Stats, attack: true), mainWeapon, Get);
            var attack = AttackHitConverted(mainWeapon, stats, MeleeAttack(), attackConversion, new(mainAccuracy));
            foreach (var (stat, value) in PanelStats.HandDamage(attack, "main_hand"))
                if (stat is var key) stats[key] = value;
            // The default attack's damaging-ailment rows per hand (AilmentPanelStats), from the same raw packet and
            // conversion as its hit; an off hand that is not swung keeps no stale rows.
            var ailmentContext = new AilmentPanelStats.Context("main_hand", Spell: false, Melee: MeleeAttack())
            { WeaponStats = mainWeapon.LocalSources };
            var ailmentRows = AilmentPanelStats.Compute(ailmentContext,
                SupportedAttackDamage.Raw(mainWeapon, Get, new(mainAccuracy), melee: ailmentContext.Melee), attackConversion, Get);
            if (OffhandWeaponFor() is { } offWeapon)
            {
                bool offHandMatchesMain = equipped.DualWield && equipped.Sword
                    && Get(Stat.OffHandAccuracyEqualToMainHandAccuracyWhileWieldingSword) != 0;
                long localDifference = offHandMatchesMain ? 0
                    : (long)offLocal.GetValueOrDefault(Stat.LocalAccuracyRating) - mainLocal.GetValueOrDefault(Stat.LocalAccuracyRating);
                var offAccuracyProfile = AttackWeaponProfile(equipped, offHandMatchesMain ? mainWeapon : offWeapon);
                int offAccuracy = ScopedAccuracy(equipped, offAccuracyProfile, localDifference);
                var offConversion = SupportedAttackDamage.WithWeaponGains(
                    DamageStats.Conversion(stats, Stats, attack: true), offWeapon, Get);
                var offHit = AttackHitConverted(offWeapon, stats, ailmentContext.Melee, offConversion, new(offAccuracy));
                foreach (var (stat, value) in PanelStats.HandDamage(offHit, "off_hand"))
                    stats[stat] = value;
                ailmentRows.AddRange(AilmentPanelStats.Compute(ailmentContext with { Hand = "off_hand", WeaponStats = offWeapon.LocalSources },
                    SupportedAttackDamage.Raw(offWeapon, Get, new(offAccuracy)), offConversion, Get));
            }
            foreach (var (stat, value) in ailmentRows)
                if (stat is var key) stats[key] = value;
            return stats;
        }
        // The native walk (0x141e827a0), action clip (0x1419fd730) and animation rate (0x141ea4760) read the final
        // virtual_action_speed_+%, derived natively from the intermediary (0x142822e80) only in a calculator; network
        // stats hold what is sent (04 §4.1a), so it is sent too. Only a clamp to -100 applies, so a reversed chill's
        // positive value goes through. A freeze stays on is_frozen: -100 there would divide the native clip by zero.
        if (inputs.Ailments.Length == 4)
        {
            if (inputs.Ailments[0] != 0) stats[Stat.IsIgnited] = stats.GetValueOrDefault(Stat.IsIgnited) + inputs.Ailments[0];
            if (inputs.Ailments[1] != 0) stats[Stat.IsChilled] = stats.GetValueOrDefault(Stat.IsChilled) + inputs.Ailments[1];
            if (inputs.Ailments[2] != 0) stats[Stat.IsFrozen] = stats.GetValueOrDefault(Stat.IsFrozen) + inputs.Ailments[2];
            if (inputs.Ailments[3] != 0) stats[Stat.IsShocked] = stats.GetValueOrDefault(Stat.IsShocked) + inputs.Ailments[3];
        }
        if (Stat.ActionSpeedMinusPct is var actionSpeedKey)
            stats[actionSpeedKey] = (int)Math.Round(100 * (1 - inputs.ActionFactor));
        if (Stat.IntermediaryCombinedActionSpeedPlusPct is var actionCombinedKey)
            stats[actionCombinedKey] = (int)Math.Round(100 * (inputs.ActionFactor - 1));
        if (Stat.VirtualActionSpeedPlusPct is var virtualActionKey && inputs.ActionFactor > 0)
            stats[virtualActionKey] = (int)Math.Round(100 * (inputs.ActionFactor - 1));
        // The conditions as they are now: full life, full Energy Shield and moving are stat conditions, and "hit an
        // enemy recently" marks and times the step (StatInput.EnemyHit).
        foreach (uint key in SuppressionChanceKeys) stats[key] = inputs.SuppressionChance;
        if (!inputs.HasClient)
        {
            if (Stat.VirtualOnLowLife is var botLowLife)
                stats[botLowLife] = OnLowLife(stats) ? 1 : 0;
            if (Stat.VirtualExtraCriticalRolls is var botRolls)
                stats[botRolls] = CriticalExtraRollsFor(OnLowLife(stats), stats);
            return stats;
        }
        var criticalEquipped = Profile();
        var criticalMainWeapon = WeaponFor();
        var criticalMainProfile = AttackWeaponProfile(criticalEquipped, criticalMainWeapon);
        int criticalMainAccuracy = ScopedAccuracy(criticalEquipped, criticalMainProfile, localDifference: 0);
        int baseAttackMultiplier = AttackMultiplier(stats);
        long mainFamilyMultiplier = criticalMainProfile == criticalEquipped ? 0
            : AttackFamilyCriticalMultiplier(criticalMainProfile, Get) - AttackFamilyCriticalMultiplier(criticalEquipped, Get);
        if (Stat.MainHandCriticalStrikeMultiplier is var multiplier)
            stats[multiplier] = mainFamilyMultiplier == 0 ? baseAttackMultiplier
                : CriticalHitMultiplier((long)baseAttackMultiplier + mainFamilyMultiplier, stats);
        if (criticalMainProfile != criticalEquipped)
        {
            stats[Stat.MainHandAccuracyRating] = criticalMainAccuracy;
            if (Get(Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance) == 0)
            {
                int RawCritical(uint key) => IsCriticalProhibition(key) ? 0 : Get(key);
                long mainFamilyCrit = AttackBaseCriticalStrike.IncreasedSum(criticalMainProfile, key => RawCritical(key))
                    - AttackBaseCriticalStrike.IncreasedSum(criticalEquipped, key => RawCritical(key));
                long mainCritIncrease = AttackCriticalIncreaseForAccuracy(pools,
                        Get(Stat.AttackCriticalStrikeChancePlusPctPer200AccuracyRating), criticalMainAccuracy)
                    + mainFamilyCrit + JewelRound5AttackCriticalChanceBonusPct(stats, AttackHand.Main);
                int mainBasis = AttackBaseCriticalStrike.OfMainHand(!criticalMainProfile.Unarmed, criticalMainProfile.Critical, RawCritical);
                int mainCritChance = AttackBaseCriticalStrike.ChanceOfBase(mainBasis, mainCritIncrease, RawCritical,
                    skill: null, meleeMore: criticalMainWeapon.Melee ? inputs.MeleeCriticalMore : 0);
                if (CriticalProhibitedBy(stats, attack: true, own: null)) mainCritChance = 0;
                else if (mainCritChance > 0 && Get(Stat.AlwaysCrit) != 0) mainCritChance = 10_000;
                else if (LimitedCriticalChance(stats, own: null)) mainCritChance = Math.Min(mainCritChance, 5_000);
                stats[Stat.MainHandCriticalStrikeChance] = mainCritChance;
            }
        }
        var accuracy = OrdinaryAccuracy(inputs.Skills, inputs.AttackEffectId, pools, stats, mainLocal) with { Rating = criticalMainAccuracy };
        foreach (var (name, evasion) in new[]
        {
            (Stat.MainHandChanceToHitPct, Monsters.BaseEvasion(pools.Level) ?? 0),
            (Stat.MainHandChanceToHitEvasiveMonstersPct, Monsters.BaseEvasiveEvasion(pools.Level) ?? 0),
        })
            if (name is var key)
                stats[key] = accuracy.Chance(evasion, false, false);
        // The Off Hand rows of a dual-wielded default attack; the flag clears when nothing is swung with the off hand.
        if (Stat.SkillUsesOffHand is var usesOffHand) stats[usesOffHand] = 0;
        foreach (var (name, value) in OffHandPanelStats(OffhandWeaponFor, AttackOffHand, () => pools, () => criticalEquipped, inputs.Items,
            () => baseAttackMultiplier, stats, mainLocal, offLocal, stats.GetValueOrDefault(Stat.MainHandAttackSpeedPlusPct),
            own: null, blindLess: inputs.BlindLess, elusiveActive: false, extraCriticalMultiplier: 0,
            meleeCriticalMore: inputs.MeleeCriticalMore, mainHandWeapon: () => criticalMainWeapon) ?? [])
            if (name is var key) stats[key] = value;
        if (Stat.VirtualOnLowLife is var lowLife)
            stats[lowLife] = OnLowLife(stats) ? 1 : 0;
        if (Stat.VirtualExtraCriticalRolls is var rolls)
            stats[rolls] = CriticalExtraRollsFor(OnLowLife(stats), stats);
        // The Offence tab's effective (and twice-) critical chance for spells: the pools' chance after the luck and
        // bifurcation policies; a selected spell gets its own (GemSkills).
        foreach (var (stat, value) in SpellEffectiveCritical(() => OnLowLife(stats), stats, pools.SpellCriticalStrikeChance, own: null))
            if (stat is var key) stats[key] = value;
        return stats;
    }
}
