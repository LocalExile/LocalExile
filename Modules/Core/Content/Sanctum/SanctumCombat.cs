using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// 3.29 Forbidden Sanctum Resolve, Inspiration, Resolve Aegis, Boon, and Affliction combat engine:
/// - Armour grants logarithmic Resolve Mitigation (up to 40% at ~3M Armour).
/// - Evasion grants logarithmic Resolve Avoidance (up to 40% chance to avoid Resolve loss from hits).
/// - Energy Shield grants a Resolve Aegis (absorbs up to 50% of Resolve loss from hits; breaks when Resolve is lost; restores after 4s).
/// - Damage order: Evasion check -> Armour mitigation -> Resolve Aegis (up to 50%) -> Inspiration -> Resolve.
/// - Traps bypass Armour/Evasion/Aegis and honour trap effects (Deadly Snare, Dark Pit, Black Pearl).
/// - Effect ids and magnitudes follow <c>SanctumPersistentEffects</c> BoonDesc/CurseDesc text.
/// </summary>
public static class SanctumCombat
{
    static readonly string[] SanctumInspirationAbsorbInputs = ["resolve_loss", "inspiration"];
    static readonly string[] SanctumDefyDeathInputs = ["max_resolve"];

    static int ComputeSanctumInspirationAbsorb(int resolveLoss, int inspiration)
    {
        int code = Math.Min(Math.Max(0, resolveLoss), Math.Max(0, inspiration));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.Of("wave16_sanctum_inspiration_absorb", code, SanctumInspirationAbsorbInputs,
            [resolveLoss, inspiration]);
        return (int)Math.Clamp(value, 0, Math.Min(inspiration, resolveLoss));
    }

    static readonly string[] SanctumRoomsVisibleInputs = ["relic_rooms", "boon_add", "affliction_sub"];

    static int ComputeSanctumRoomsVisible(int relicRooms, int boonAdd, int afflictionSub)
    {
        int code = (int)Math.Clamp(1L + relicRooms + boonAdd - afflictionSub, 0, int.MaxValue);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.Of("wave18_sanctum_rooms_visible", code, SanctumRoomsVisibleInputs,
            [relicRooms, boonAdd, afflictionSub]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumScaledMerchantPriceInputs = ["base_cost", "mult"];

    static int ComputeSanctumScaledMerchantPrice(int baseCost, double mult)
    {
        int code = Math.Max(5, (int)Math.Round(baseCost * mult));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_scaled_merchant", code, SanctumScaledMerchantPriceInputs,
            [baseCost, mult]);
        return (int)Math.Clamp(value, 5, int.MaxValue);
    }

    static readonly string[] SanctumScaledAureusInputs = ["base_amount", "mult"];

    static int ComputeSanctumScaledAureus(int baseAmount, double mult)
    {
        int code = Math.Max(1, (int)Math.Round(baseAmount * mult));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_scaled_aureus", code, SanctumScaledAureusInputs,
            [baseAmount, mult]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumRestoreAmountInputs = ["amount", "inc_pct", "pact_double"];

    static int ComputeSanctumRestoreAmount(int amount, double incPct, int pactDouble)
    {
        int code = (int)Math.Round(amount * Math.Max(0d, 1d + incPct / 100d) * (pactDouble != 0 ? 2d : 1d));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_restore_amount", code, SanctumRestoreAmountInputs,
            [amount, incPct, pactDouble]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumFlatResolveLossInputs = ["amount", "loss_mult"];

    static int ComputeSanctumFlatResolveLoss(double amount, double lossMult)
    {
        int code = Math.Max(0, (int)Math.Round(amount * lossMult));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_flat_loss", code, SanctumFlatResolveLossInputs,
            [amount, lossMult]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumTrapResolveLossInputs = ["base_trap", "pct", "loss_mult"];

    static int ComputeSanctumTrapResolveLoss(double baseTrap, double pct, double lossMult)
    {
        int code = Math.Max(0, (int)Math.Round(baseTrap * pct / 100d * lossMult));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_trap_loss", code, SanctumTrapResolveLossInputs,
            [baseTrap, pct, lossMult]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumAegisAbsorbInputs = ["current_aegis", "resolve_loss"];

    static int ComputeSanctumAegisAbsorb(int currentAegis, int resolveLoss)
    {
        int code = Math.Min(Math.Max(0, currentAegis), (int)Math.Floor(Math.Max(0, resolveLoss) * 0.5d));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_aegis_absorb", code, SanctumAegisAbsorbInputs,
            [currentAegis, resolveLoss]);
        return (int)Math.Clamp(value, 0, Math.Min(currentAegis, resolveLoss));
    }

    static readonly string[] SanctumHitResolveLossInputs = ["base_dmg", "mit_pct"];

    static int ComputeSanctumHitResolveLoss(double baseDmg, double mitPct)
    {
        int code = Math.Max(1, (int)Math.Round(baseDmg * (1d - mitPct / 100d)));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_hit_resolve_loss", code, SanctumHitResolveLossInputs,
            [baseDmg, mitPct]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumEsResolveAegisInputs = ["max_es"];

    static int ComputeSanctumEsResolveAegis(int maxEs)
    {
        int code = maxEs <= 0 ? 0 : Math.Max(1, (int)Math.Round(65d * Math.Log10(1d + maxEs / 80d) / Math.Log10(1d + 160_000d / 80d)));
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_es_aegis", code, SanctumEsResolveAegisInputs,
            [maxEs]);
        return (int)Math.Clamp(value, 0, int.MaxValue);
    }

    static readonly string[] SanctumEvasionAvoidPctInputs = ["evasion"];

    static double ComputeSanctumEvasionAvoidPct(int evasion)
    {
        double code = evasion <= 0 ? 0d : Math.Clamp(40d * Math.Log10(1d + evasion / 250d) / Math.Log10(1d + 3_000_000d / 250d), 0d, 40d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_evasion_avoid_pct", code, SanctumEvasionAvoidPctInputs,
            [evasion]);
        return Math.Clamp(value, 0, 40);
    }

    static readonly string[] SanctumArmourMitPctInputs = ["armour", "bonus_pct"];

    static double ComputeSanctumArmourMitPct(int armour, int bonusPct)
    {
        double code = Math.Clamp((armour <= 0 ? 0d : Math.Min(40d, 40d * Math.Log10(1d + armour / 250d) / Math.Log10(1d + 3_000_000d / 250d))) + bonusPct, 0d, 75d);
        if (!Quantities.HasOverrides) return code;
        var value = Quantities.OfDouble("wave18_sanctum_armour_mit_pct", code, SanctumArmourMitPctInputs,
            [armour, bonusPct]);
        return Math.Clamp(value, 0, 75);
    }

    /// <summary>Logarithmic Armour -> Resolve Mitigation %, capping at 40% (~3M Armour, PoE 3.29 wiki).</summary>
    public static double ArmourResolveMitigationPct(int armour, int bonusPct = 0) =>
        ComputeSanctumArmourMitPct(armour, bonusPct);

    /// <summary>Logarithmic Evasion -> Resolve Avoidance %, capping at 40% (~3M Evasion, PoE 3.29 wiki).</summary>
    public static double EvasionResolveAvoidancePct(int evasion) =>
        ComputeSanctumEvasionAvoidPct(evasion);

    /// <summary>Logarithmic Maximum Energy Shield -> Resolve Aegis pool (~65 at 160k ES, PoE 3.29 wiki).</summary>
    public static int EnergyShieldResolveAegis(int maxEs) =>
        ComputeSanctumEsResolveAegis(maxEs);

    /// <summary>Recomputes the player's Resolve Aegis cap from current max Energy Shield and handles 4s Aegis recharge.</summary>
    public static void TickAegis(Player player, SanctumRun run, double now)
    {
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond) return;
        if (HasNoResolveDefences(run) || run.HasEffect("AfflictionNoResolveAegis"))
        {
            run.MaxAegis = 0;
            run.CurrentAegis = 0;
            run.AegisBroken = true;
            return;
        }

        int maxEs = (int)player.EnergyShield.Maximum;
        var relics = run.Relics;
        int cap = Math.Max(0, (int)Math.Round(EnergyShieldResolveAegis(maxEs) * DefencesMultiplier(run)
            * Math.Max(0.0, 1 + relics.IncreasedResolveAegisPct / 100.0)));
        if (run.MaxAegis != cap)
        {
            run.MaxAegis = cap;
            if (!run.AegisBroken) run.CurrentAegis = Math.Min(run.CurrentAegis == 0 ? cap : run.CurrentAegis, cap);
        }

        double aegisRecoveryRate = Math.Max(0.0, 1 + relics.AegisRecoveryRatePct / 100.0);
        if (run.AegisBroken && cap > 0 && aegisRecoveryRate > 0
            && (now - run.LastResolveLossAt) * aegisRecoveryRate >= SanctumRun.AegisRechargeSeconds)
        {
            run.AegisBroken = false;
            run.CurrentAegis = cap;
        }
    }

    /// <summary>
    /// Applies Resolve/Inspiration/Aegis loss from an incoming enemy hit in a Sanctum floor room.
    /// Returns true if the hit caused Resolve to drop to 0 (failing the Sanctum run).
    /// </summary>
    public static bool ApplyEnemyHitResolveDamage(Player player, SanctumRun run, double sanctumDamage, double now, Random rng,
        bool projectileContact = false, bool meleeHit = false)
    {
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond || sanctumDamage <= 0)
            return false;

        // The hit's Resolve cost is its skill's base_sanctum_damage (the caller reads it off the monster's skill).
        double baseResolveDamage = sanctumDamage;

        // Only modifiers to a monster's Resolve impact scale this channel.
        if (run.HasEffect("AfflictionMonsterSanctumDamage")) baseResolveDamage *= 1.25;
        if (run.HasEffect("BoonMonsterReducedSanctumDamage")) baseResolveDamage *= 0.75;
        baseResolveDamage *= ResolveLostMultiplier(run);
        // Mark of Terror's Resolve Weakness (sanctum_resolve_vulnerability: "Hits against you impact 50% more Resolve").
        if (now < run.ResolveWeakUntil) baseResolveDamage *= 1.5;

        bool noDefences = HasNoResolveDefences(run);
        double defences = DefencesMultiplier(run);
        var relics = run.Relics;
        var stats = CharacterPlayerStats(player);
        int armour = (int)Math.Clamp(
            stats.GetValueOrDefault(Stat.PhysicalDamageReductionRating) * Math.Max(0.0, 1 + relics.MitigationArmourPct / 100.0),
            0.0, int.MaxValue);
        int evasion = stats.GetValueOrDefault(Stat.EvasionRating);

        // 1. Evasion -> Resolve Avoidance check.
        // Melee/Projectile relics are "% increased chance to Avoid Resolve Loss" (_+%); recently-hit is flat "% chance" (chance_%).
        if (!noDefences && !run.HasEffect("AfflictionNoResolveAvoidance"))
        {
            // The event of a hit comes before it is recorded, so "recently" is about the hits before this one.
            double baseAvoid = EvasionResolveAvoidancePct(evasion) * defences;
            if (relics.RecentlyHitResolveAvoidancePct != 0 && player.RecentEvents.Happened(StatConditions.BeenHit, now))
                baseAvoid += relics.RecentlyHitResolveAvoidancePct;
            int increasedAvoid = (projectileContact ? relics.ProjectileResolveAvoidancePct : 0)
                + (meleeHit ? relics.MeleeResolveAvoidancePct : 0);
            double avoidPct = Math.Clamp(baseAvoid * Math.Max(0.0, 1.0 + increasedAvoid / 100.0), 0.0, 75.0);
            if (avoidPct > 0 && rng.NextDouble() * 100.0 < avoidPct)
            {
                return false;
            }
        }

        // 2. Armour -> Resolve Mitigation ("% chance for Resolve Mitigation to be doubled when Hit by an Enemy").
        double mitPct = 0.0;
        if (!noDefences && !run.HasEffect("AfflictionNoResolveReduction"))
        {
            double mitMult = defences;
            if (relics.DoubleMitigationChancePct > 0 && rng.Next(100) < relics.DoubleMitigationChancePct) mitMult *= 2.0;
            mitPct = Math.Min(75.0, ArmourResolveMitigationPct(armour) * mitMult);
        }
        int resolveLoss = ComputeSanctumHitResolveLoss(baseResolveDamage, mitPct);

        // Ivory Charm ignores the first Resolve lost from Hits in each room; Dimensional Shard (1s) after any Hit loss.
        if (run.HasEffect("BoonBlockXHitsEachRoom") && !run.IgnoredHitThisRoom)
        {
            run.IgnoredHitThisRoom = true;
            return false;
        }
        if (run.HasEffect("BoonSanctumDamageCooldown") && now - run.LastResolveLossAt < 1.0)
            return false;

        // 3. Energy Shield -> Resolve Aegis (up to 50% absorbed before Inspiration/Resolve).
        int aegisAbsorbed = 0;
        if (!noDefences && !run.HasEffect("AfflictionNoResolveAegis") && !run.AegisBroken && run.CurrentAegis > 0)
        {
            aegisAbsorbed = ComputeSanctumAegisAbsorb(run.CurrentAegis, resolveLoss);
            run.CurrentAegis -= aegisAbsorbed;
            resolveLoss -= aegisAbsorbed;
        }

        // 4. Inspiration absorbs before Resolve.
        int inspAbsorbed = AbsorbWithInspiration(run, ref resolveLoss, now);

        // 5. Remaining loss hits Resolve directly (Prayer Beads blocks it until the next room is completed).
        if (run.HasEffect("BoonCannotLoseResolve")) resolveLoss = 0;
        if (resolveLoss > 0)
        {
            run.LastResolveLossAt = now;
            if (run.MaxAegis > 0)
            {
                run.AegisBroken = true;
                run.CurrentAegis = 0;
            }
            if (run.HasEffect("BoonGainGoldWhenDamaged")) run.Aureus += ScaleAureusGain(run, 10);
            if (run.HasEffect("AfflictionLoseGoldWhenDamaged")) run.Aureus = Math.Max(0, run.Aureus - 20);
        }

        if (inspAbsorbed > 0 || resolveLoss > 0)
        {
            run.LostResolveThisRoom = true;
        }

        LoseResolve(run, resolveLoss);

        return CheckDefeat(run);
    }

    /// <summary>Applies trap Resolve damage (bypasses Armour/Evasion/Aegis; honours Deadly Snare, Dark Pit, and Black Pearl).</summary>
    public static bool ApplyTrapResolveDamage(SanctumRun run, double baseTrapDamage, double now)
    {
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond) return false;

        int damage;
        if (run.HasEffect("AfflictionLethalTraps"))
            damage = run.MaxResolve + run.Inspiration + 9999;
        else
        {
            double pct = 100;
            if (run.HasEffect("AfflictionTrapSanctumDamage")) pct += 200;
            if (run.HasEffect("BoonTrapsImpactReducedResolve")) pct -= 50;
            damage = ComputeSanctumTrapResolveLoss(baseTrapDamage, pct, ResolveLostMultiplier(run));
        }

        int inspAbsorbed = AbsorbWithInspiration(run, ref damage, now);
        if (run.HasEffect("BoonCannotLoseResolve")) damage = 0;
        if (damage > 0) run.LastResolveLossAt = now;
        if (inspAbsorbed > 0 || damage > 0)
        {
            run.LostResolveThisRoom = true;
        }

        LoseResolve(run, damage);

        return CheckDefeat(run);
    }

    /// <summary>Resolve lost outright, not from a Hit or a trap (Liquid Cowardice, Corrupted Lockpick): no Mitigation,
    /// Avoidance or Aegis; the "more Resolve lost" modifiers and Inspiration apply.</summary>
    public static bool ApplyFlatResolveLoss(SanctumRun run, double amount, double now)
    {
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond || amount <= 0) return false;
        int loss = ComputeSanctumFlatResolveLoss(amount, ResolveLostMultiplier(run));
        int inspAbsorbed = AbsorbWithInspiration(run, ref loss, now);
        if (run.HasEffect("BoonCannotLoseResolve")) loss = 0;
        if (loss > 0) run.LastResolveLossAt = now;
        if (inspAbsorbed > 0 || loss > 0) run.LostResolveThisRoom = true;
        LoseResolve(run, loss);
        return CheckDefeat(run);
    }

    /// <summary>Restores Resolve (clamped to MaxResolve; applies recovery Boons, Afflictions, and the Pact of Recovery).</summary>
    public static int RestoreResolve(SanctumRun run, int amount)
    {
        if (amount <= 0 || run.Resolve >= run.MaxResolve) return 0;
        // Demonic Skull, Haemorrhage, and Unique Relics with sanctum_cannot_recover_health.
        if (run.HasNoResolveRecovery || run.HasEffect("AfflictionNoSanctumHealthRecovery") || run.HasEffect("AfflictionNoResolveRecoveredThisFloor")) return 0;

        double increased = run.Relics.IncreasedResolveRecoveryPct;
        if (run.HasEffect("AfflictionSanctumRecovery")) increased -= 50;
        if (run.HasEffect("BoonSanctumRecovery")) increased += 50;
        if (run.HasEffect("BoonResolveRecoveryOnLowResolve") && IsLowResolve(run)) increased += 100;
        bool pact = run.HasEffect("PactRecoveryFromMaxResolve");
        int delta = ComputeSanctumRestoreAmount(amount, increased, pact ? 1 : 0);

        int before = run.Resolve;
        run.Resolve = (int)Math.Min(run.MaxResolve, (long)run.Resolve + delta);
        int recovered = run.Resolve - before;
        if (pact && recovered > 0) run.AdjustMaxResolve(-(recovered / 2));
        return run.Resolve - before;
    }

    /// <summary>Grants Inspiration (blocked to 0 when The Original Scripture or another cannot-have-Inspiration relic is active).</summary>
    public static int GainInspiration(SanctumRun run, int amount)
    {
        if (amount <= 0 || run.HasNoInspiration) return 0;
        int before = run.Inspiration;
        run.Inspiration = Math.Min(SanctumRun.HardCapInspiration, run.Inspiration + amount);
        return run.Inspiration - before;
    }

    public enum AureusSource { Other, Monster, Chest }

    /// <summary>Modifies Aureus gain by active Boons, Afflictions, Pacts, and Relic bonuses.</summary>
    public static int ScaleAureusGain(SanctumRun run, int baseAmount, AureusSource source = AureusSource.Other)
    {
        if (baseAmount <= 0 || run.HasEffect("AfflictionCannotGainGold")) return 0;
        if (source == AureusSource.Monster && (run.HasEffect("AfflictionNoGoldFromMonsters") || run.HasEffect("PactNoGoldGainReducedPrices")))
            return 0;
        if (source == AureusSource.Chest && run.HasEffect("AfflictionNoGoldFromChests")) return 0;

        double increased = 0;
        if (run.HasEffect("BoonAureusGainOnLowResolve") && IsLowResolve(run)) increased += 100;
        double mult = Math.Max(0.0, 1.0 + increased / 100.0);
        if (run.HasEffect("BoonMoreGold")) mult *= 1.50;
        if (run.HasEffect("AfflictionLessGold")) mult *= 0.50;
        if (source != AureusSource.Other)
        {
            if (run.HasEffect("BoonDoubleGold")) mult *= 2;
            if (run.HasEffect("BoonDoubleGoldThisFloor")) mult *= 2;
            // Relics: "Monsters / Chests have % chance to drop Double Aureus Coins".
            int doubled = source == AureusSource.Monster ? run.Relics.MonsterDoubleAureusChancePct : run.Relics.ChestDoubleAureusChancePct;
            if (doubled > 0 && Random.Shared.Next(100) < doubled) mult *= 2;
        }
        return ComputeSanctumScaledAureus(baseAmount, mult);
    }

    /// <summary>Modifies Merchant Aureus prices by active Boons, Afflictions, Pacts, and Relics.</summary>
    public static int ScaleMerchantPrice(SanctumRun run, int baseCost)
    {
        double increased = -run.Relics.ReducedMerchantPricesPct;
        if (run.HasEffect("BoonMerchantCost")) increased -= 50;
        if (run.HasEffect("AfflictionMerchantCost")) increased += 50;
        double mult = Math.Max(0.0, 1.0 + increased / 100.0);
        if (run.HasEffect("PactNoGoldGainReducedPrices")) mult *= 0.50;
        return ComputeSanctumScaledMerchantPrice(baseCost, mult);
    }

    /// <summary>Start of a newly chosen room: resets per-room Boon state and applies room-entry effects.</summary>
    public static void OnRoomEntered(SanctumRun run, bool isBossRoom)
    {
        run.IgnoredHitThisRoom = false;
        run.LostResolveThisRoom = false;
        run.MerchantRerolled = false;
        run.RoomAureus = 0;
        if (run.HasEffect("PactShieldEveryRoom"))
        {
            run.Inspiration = 0;
            GainInspiration(run, 10);
        }
        if (isBossRoom && run.HasEffect("BoonResolveRecoveredOnEnterBossRoom"))
            RestoreResolve(run, run.MaxResolve / 2);
    }

    /// <summary>Floor change: floor-completion Afflictions, floor-scoped Boons, and start-of-floor Inspiration.</summary>
    public static void OnFloorAdvanced(SanctumRun run)
    {
        if (run.HasEffect("AfflictionLoseAllGoldOnFloorComplete")) run.Aureus = 0;
        run.ConsumeEffect("AfflictionNoResolveRecoveredThisFloor");   // Haemorrhage: "removed after killing the next Floor Boss"
        run.ConsumeEffect("BoonDoubleGoldThisFloor");
        GainInspiration(run, Math.Max(0, run.Relics.InspirationAtStartOfFloor) + (run.HasEffect("BoonShieldAtStartOfFloor") ? 100 : 0));
    }

    /// <summary>How many stages past the current one the Sanctum Map shows (Relics, Glass Eye boon, Blindfold-style affliction).</summary>
    public static int RoomsAheadVisible(SanctumRun run)
    {
        if (run.HasHideRoomAll || run.HasEffect("AfflictionHideRoomAll")) return 0;
        if (run.HasEffect("BoonRevealWholeFloor")) return SanctumRun.StagesPerFloor;   // All-Seeing Eye
        return ComputeSanctumRoomsVisible(
            run.Relics.AdditionalRoomsRevealed,
            run.HasEffect("BoonViewRoomsAhead") ? 1 : 0,
            run.HasEffect("AfflictionViewRoomsAhead") ? 1 : 0);
    }

    /// <summary>
    /// <c>AfflictionWrongRoom</c>: "You are not always taken to the room you select": its <c>sanctum_wrong_room_%_chance</c>
    /// (33). Returns the room actually entered.
    /// </summary>
    public static SanctumRun.RoomNode RedirectRoomChoice(SanctumRun run, SanctumRun.RoomNode chosen, List<SanctumRun.RoomNode> choices, Random rng)
    {
        int chance = SanctumTables.EffectsById.TryGetValue("AfflictionWrongRoom", out var mirror) && mirror.StatValues.Length > 0 ? mirror.StatValues[0] : 33;
        if (!run.HasEffect("AfflictionWrongRoom") || choices.Count < 2 || rng.Next(100) >= chance) return chosen;
        var others = choices.Where(n => n != chosen).ToList();
        return others[rng.Next(others.Count)];
    }

    /// <summary>Using any Fountain (Chipped Dice / Tarnished Vial-style fountain effects).</summary>
    public static void OnFountainUsed(SanctumRun run)
    {
        run.AdjustMaxResolve(run.Relics.MaxResolveOnFountainUse);
        if (run.HasEffect("BoonGainExtraResolveOnFountainUse")) run.AdjustMaxResolve(40);
        RestoreResolve(run, run.Relics.ResolveOnFountainUse);
    }

    /// <summary>
    /// Room completion: recovery, Aureus, and countdown effects (Prayer Beads, Fatal Resolve loss, delayed Resolve loss,
    /// no-damage Inspiration). Returns true if the completion depleted Resolve.
    /// </summary>
    public static bool OnRoomCompleted(SanctumRun run)
    {
        run.ConsumeEffect("BoonCannotLoseResolve");

        RestoreResolve(run, Math.Max(0, run.Relics.ResolveOnRoomCompletion) + (run.HasEffect("BoonHealOnRoomComplete") ? 15 : 0));
        run.Aureus += ScaleAureusGain(run, run.Relics.AureusOnRoomCompletion);
        if (run.HasEffect("AfflictionLose%ResolveOnRoomCompletion"))
        {
            int loss = (int)Math.Floor(run.Resolve * 0.05);
            if (loss > 0) run.Resolve -= loss;
        }
        if (run.HasEffect("AfflictionLoseGoldOnRoomComplete")) run.Aureus = Math.Max(0, run.Aureus - 30);
        if (run.HasEffect("BoonGoldPerRoomRemovedAtMerchant")) run.Aureus = (int)Math.Round(run.Aureus * 1.10);

        // Losing Resolve ends your Sanctum: lasts 3 rooms (Fatal3 -> Fatal2 -> Fatal1 -> gone).
        StepCountdown(run, "AfflictionResolveLossIsFatal", 3, _ => { });

        StepCountdown(run, "AfflictionLoseResolveInXRooms", 8, _ => LoseResolve(run, 250));

        if (run.LostResolveThisRoom)
        {
            run.ConsumeEffect("BoonGainShieldIfNoSanctumDamageTaken2");
            run.ConsumeEffect("BoonGainShieldIfNoSanctumDamageTaken1");
        }
        else
        {
            StepCountdown(run, "BoonGainShieldIfNoSanctumDamageTaken", 2, _ => GainInspiration(run, 150));
        }

        return CheckDefeat(run);
    }

    /// <summary>Returns player stat contributions from all active 3.29 Sanctum Boons and Afflictions while inside the Sanctum.</summary>
    public static IEnumerable<(uint Key, int Value)> PlayerStatContributions(Player player, SanctumRun? run)
    {
        if (run is null || !run.Active || !SanctumTables.IsSanctumCombatArea(player.Layout.Hash))
            yield break;

        yield return (Stat.PlayerInSanctum, 1);

        foreach (var eff in run.ActiveEffects())
        {
            int count = Math.Min(eff.StatKeys.Length, eff.StatValues.Length);
            for (int i = 0; i < count; i++)
            {
                uint key = eff.StatKeys[i];
                int val = eff.StatValues[i];
                if (val == 0) continue;
                yield return (key, val);
                // These map stats apply to the player in a Sanctum room.
                if (key == Stat.MapPlayerLightRadiusPlusPct) yield return (Stat.LightRadiusPlusPct, val);
                if (key == Stat.MapPlayersMovementSpeedPlusPct) yield return (Stat.BaseMovementVelocityPlusPct, val);
            }
        }
    }

    /// <summary>The player's (and minions') more/less Damage: Ornate Dagger 50% more
    /// (map_player_damage_+%_final_from_sanctum_boon), Blunt Sword 40% less (..._from_sanctum_curse).</summary>
    public static double PlayerDamageMore(SanctumRun run)
    {
        static int Value(string id, int fallback) =>
            SanctumTables.EffectsById.TryGetValue(id, out var e) && e.StatValues.Length > 0 ? e.StatValues[0] : fallback;
        double more = 1;
        if (run.HasEffect("BoonPlayerMoreDamage")) more *= 1 + Value("BoonPlayerMoreDamage", 50) / 100.0;
        if (run.HasEffect("AfflictionLessDamage")) more *= Math.Max(0, 1 + Value("AfflictionLessDamage", -40) / 100.0);
        return more;
    }

    /// <summary>Relics: "Monsters / Guards / Bosses take % increased Damage" (a Guard or a Boss is a Monster too).</summary>
    public static int DamageTakenPct(SanctumRun run, string varietyId)
    {
        var relics = run.Relics;
        return relics.MonsterDamageTakenPct + (SanctumTables.IsGuard(varietyId) ? relics.GuardDamageTakenPct : 0)
            + (SanctumTables.IsBoss(varietyId) ? relics.BossDamageTakenPct : 0);
    }

    /// <summary>Relics: the change (%) of the Resolve that a hit of this monster costs.</summary>
    public static int ResolveDamagePct(SanctumRun run, string varietyId)
    {
        var relics = run.Relics;
        return relics.MonsterResolveDamagePct + (SanctumTables.IsGuard(varietyId) ? relics.GuardResolveDamagePct : 0)
            + (SanctumTables.IsBoss(varietyId) ? relics.BossResolveDamagePct : 0);
    }

    // The wiki's figures (The First Crest); the client's data has no rate.
    public const int ExperiencePerAureus = 30000, MaxAureusConverted = 10000;

    /// <summary>The First Crest, "Aureus Coins are converted to Experience upon defeating the Herald of the Scourge":
    /// takes the run's Aureus and gives the experience for it, after the level penalty that a kill in this area
    /// has (0 at or above <see cref="Progression.MaxLevel"/>).</summary>
    public static uint ConvertAureusToExperience(SanctumRun run, int playerLevel)
    {
        if (run.Aureus <= 0
            || SanctumRelics.UniqueRelicStat(run.ActiveUniqueRelic, Stat.MapLycia2AureusConvertedToExperience) <= 0)
            return 0;
        int converted = run.Aureus;
        run.Aureus = 0;
        if (playerLevel >= Progression.MaxLevel) return 0;
        double experience = (double)Math.Min(converted, MaxAureusConverted) * ExperiencePerAureus
            * Progression.LevelPenalty(Math.Max(1, playerLevel), run.AreaLevel) * Progression.ExperienceMultiplier;
        return (uint)Math.Clamp(Math.Round(experience), 0, uint.MaxValue);
    }

    static bool HasNoResolveDefences(SanctumRun run) =>
        run.HasNoResolveDefences || run.HasEffect("AfflictionNoDefences");

    /// <summary>Lustrous Lacquer: 50% more Defences (Resolve Mitigation, Avoidance, and Aegis).</summary>
    static double DefencesMultiplier(SanctumRun run) => run.HasEffect("BoonMoreDefences") ? 1.5 : 1.0;

    static bool IsLowResolve(SanctumRun run) => run.Resolve * 2 < run.MaxResolve;

    /// <summary>"More/less Resolve lost" modifiers shared by Hits and traps.</summary>
    static double ResolveLostMultiplier(SanctumRun run)
    {
        double mult = 1.0;
        if (run.HasEffect("BoonSanctumDamageTakenWithSanctumShield") && run.Inspiration > 0) mult *= 0.60;
        if (run.HasEffect("AfflictionDamageTakenOnLowResolve") && IsLowResolve(run)) mult *= 2.0;
        if (run.HasEffect("PactDamageInBossEncounters"))
            mult *= run.CurrentNode()?.EncounterType == SanctumTables.RoomBoss ? 0.5 : 2.0;
        return mult;
    }

    /// <summary>Arcane Aegis: how long its Arcane Buffer keeps all Resolve loss off once Inspiration reaches 0. The
    /// client data names the trigger only; 2 seconds is used.</summary>
    public const double ArcaneBufferSeconds = 2;

    static int AbsorbWithInspiration(SanctumRun run, ref int loss, double now)
    {
        if (now < run.ArcaneBufferUntil) { loss = 0; return 0; }
        if (loss <= 0 || run.Inspiration <= 0 || run.HasNoInspiration) return 0;
        int absorbed = ComputeSanctumInspirationAbsorb(loss, run.Inspiration);
        run.Inspiration -= absorbed;
        loss -= absorbed;
        // Arcane Aegis: "Trigger Arcane Buffer when your Inspiration reaches 0" (it takes the rest of this loss too).
        if (run.Inspiration == 0 && run.HasEffect("BoonArcaneBufferOnShieldBreak"))
        {
            run.ArcaneBufferUntil = now + ArcaneBufferSeconds;
            loss = 0;
        }
        return absorbed;
    }

    /// <summary>Aureus picked up: Bronze Coin recovers Resolve for 100% of it (sanctum_heal_for_%_of_gold_gained).
    /// Returns the Resolve recovered.</summary>
    public static int OnAureusGained(SanctumRun run, int gained)
    {
        if (gained <= 0 || !run.HasEffect("BoonHealFromGold")) return 0;
        int pct = SanctumTables.EffectsById.TryGetValue("BoonHealFromGold", out var coin) && coin.StatValues.Length > 0 ? coin.StatValues[0] : 100;
        return RestoreResolve(run, gained * pct / 100);
    }

    /// <summary>Removes Resolve, then applies Fatal-loss, low-Resolve heal, and Defy Death effects. Returns a summary suffix.</summary>
    static void LoseResolve(SanctumRun run, int loss)
    {
        if (loss <= 0) return;
        run.Resolve = Math.Max(0, run.Resolve - loss);

        if (run.HasEffect("AfflictionResolveLossIsFatal3") || run.HasEffect("AfflictionResolveLossIsFatal2") || run.HasEffect("AfflictionResolveLossIsFatal1"))
            run.Resolve = 0;

        if (run.Resolve > 0 && run.Resolve * 5 < run.MaxResolve && run.ConsumeEffect("BoonHealOnPercentHealth"))
        {
            RestoreResolve(run, run.MaxResolve / 2);
        }

        if (run.Resolve <= 0 && run.ConsumeEffect("BoonDefyDeathOnce"))
        {
            int restored = Math.Max(1, (int)Math.Round(run.MaxResolve * 0.75));
            if (Quantities.HasOverrides)
                restored = (int)Math.Clamp(Quantities.Of("sanctum_defy_death_resolve", restored,
                    SanctumDefyDeathInputs, [run.MaxResolve]), 1, Math.Max(1, run.MaxResolve));
            run.Resolve = restored;
        }
        else if (run.Resolve <= 0 && run.ConsumeEffect("BoonDefyDeathRemoveBoon"))
        {
            run.AdjustMaxResolve(-(run.MaxResolve / 2));
            run.Resolve = run.MaxResolve;
            var boons = run.ActiveEffects().Where(e => e.IsBoon).ToList();
            if (boons.Count > 0)
            {
                var lost = boons[Random.Shared.Next(boons.Count)];
                run.ConsumeEffect(lost.Id);
            }
        }
    }

    /// <summary>Steps a numbered countdown effect (<c>{prefix}N</c> -> <c>{prefix}N-1</c>); fires <paramref name="onExpire"/> when N=1 completes.</summary>
    static void StepCountdown(SanctumRun run, string prefix, int maxN, Action<int> onExpire)
    {
        for (int n = 1; n <= maxN; n++)
        {
            string id = prefix + n;
            if (!run.HasEffect(id)) continue;
            run.ConsumeEffect(id);
            if (n == 1) { onExpire(n); return; }
            // Next stage of the same effect: not a newly gained Affliction (no on-gain triggers).
            if (SanctumTables.EffectsById.TryGetValue(prefix + (n - 1), out var next) && !run.ActiveEffectRows.Contains(next.Row))
            {
                run.ActiveEffectRows.Add(next.Row);
                run.PendingAddedEffects.Add(next.Row);
            }
            return;
        }
    }

    static bool CheckDefeat(SanctumRun run)
    {
        if (run.Resolve > 0) return false;
        run.Failed = true;
        run.Active = false;
        return true;
    }
}
