using GameServer.Core.Protocol.Instance;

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
    /// <summary>Logarithmic Armour -> Resolve Mitigation %, capping at 40% (~3M Armour, PoE 3.29 wiki).</summary>
    public static double ArmourResolveMitigationPct(int armour, int bonusPct = 0)
    {
        double baseMit = armour <= 0 ? 0.0 : Math.Min(40.0, 40.0 * Math.Log10(1.0 + armour / 250.0) / Math.Log10(1.0 + 3_000_000.0 / 250.0));
        return Math.Clamp(baseMit + bonusPct, 0.0, 75.0);
    }

    /// <summary>Logarithmic Evasion -> Resolve Avoidance %, capping at 40% (~3M Evasion, PoE 3.29 wiki).</summary>
    public static double EvasionResolveAvoidancePct(int evasion)
    {
        if (evasion <= 0) return 0.0;
        return Math.Clamp(40.0 * Math.Log10(1.0 + evasion / 250.0) / Math.Log10(1.0 + 3_000_000.0 / 250.0), 0.0, 40.0);
    }

    /// <summary>Logarithmic Maximum Energy Shield -> Resolve Aegis pool (~65 at 160k ES, PoE 3.29 wiki).</summary>
    public static int EnergyShieldResolveAegis(int maxEs)
    {
        if (maxEs <= 0) return 0;
        double aegis = 65.0 * Math.Log10(1.0 + maxEs / 80.0) / Math.Log10(1.0 + 160_000.0 / 80.0);
        return Math.Max(1, (int)Math.Round(aegis));
    }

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
        int cap = (int)Math.Round(EnergyShieldResolveAegis(maxEs) * DefencesMultiplier(run));
        if (run.MaxAegis != cap)
        {
            run.MaxAegis = cap;
            if (!run.AegisBroken) run.CurrentAegis = Math.Min(run.CurrentAegis == 0 ? cap : run.CurrentAegis, cap);
        }

        if (run.AegisBroken && cap > 0 && now - run.LastResolveLossAt >= SanctumRun.AegisRechargeSeconds)
        {
            run.AegisBroken = false;
            run.CurrentAegis = cap;
        }
    }

    /// <summary>
    /// Applies Resolve/Inspiration/Aegis loss from an incoming enemy hit in a Sanctum floor room.
    /// Returns true if the hit caused Resolve to drop to 0 (failing the Sanctum run).
    /// </summary>
    public static bool ApplyEnemyHitResolveDamage(Player player, SanctumRun run, int hitDamage, double now, Random rng, out string summary)
    {
        summary = "";
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond || hitDamage <= 0)
            return false;

        // Convert raw life/ES hit into 3.29 Sanctum Resolve damage scale (roughly 8..45 Resolve per enemy hit depending on floor & hit size).
        double baseResolveDamage = Math.Clamp(6.0 + hitDamage / Math.Max(60.0, player.PlayerMaxLife * 0.03), 6.0, 55.0);
        baseResolveDamage *= 1.0 + run.CurrentFloor * 0.12;

        // Monster damage and "Monsters impact X% Resolve" modifiers.
        if (run.HasEffect("AfflictionMonsterDamage")) baseResolveDamage *= 1.50;
        if (run.HasEffect("BoonMonsterDamage")) baseResolveDamage *= 0.60;
        if (run.HasEffect("AfflictionMonsterSanctumDamage")) baseResolveDamage *= 1.25;
        if (run.HasEffect("BoonMonsterReducedSanctumDamage")) baseResolveDamage *= 0.75;
        baseResolveDamage *= ResolveLostMultiplier(run);
        // Mark of Terror's Resolve Weakness (sanctum_resolve_vulnerability: "Hits against you impact 50% more Resolve").
        if (now < run.ResolveWeakUntil) baseResolveDamage *= 1.5;

        bool noDefences = HasNoResolveDefences(run);
        double defences = DefencesMultiplier(run);
        var stats = CharacterPlayerStats(player);
        int armour = stats.GetValueOrDefault(Stat.PhysicalDamageReductionRating);
        int evasion = stats.GetValueOrDefault(Stat.EvasionRating);

        // 1. Evasion -> Resolve Avoidance check.
        if (!noDefences && !run.HasEffect("AfflictionNoResolveAvoidance"))
        {
            double avoidPct = Math.Min(75.0, EvasionResolveAvoidancePct(evasion) * defences);
            if (avoidPct > 0 && rng.NextDouble() * 100.0 < avoidPct)
            {
                summary = $"[Sanctum] Evaded Resolve loss ({avoidPct:F0}% avoidance). Resolve: {run.Resolve}/{run.MaxResolve} | Insp: {run.Inspiration}";
                return false;
            }
        }

        // 2. Armour -> Resolve Mitigation.
        double mitPct = noDefences || run.HasEffect("AfflictionNoResolveReduction")
            ? 0.0
            : Math.Min(75.0, ArmourResolveMitigationPct(armour, run.Relics.ResolveMitigationBonusPct) * defences);
        int resolveLoss = Math.Max(1, (int)Math.Round(baseResolveDamage * (1.0 - mitPct / 100.0)));

        // Ivory Charm ignores the first Resolve lost from Hits in each room; Dimensional Shard (1s) after any Hit loss.
        if (run.HasEffect("BoonBlockXHitsEachRoom") && !run.IgnoredHitThisRoom)
        {
            run.IgnoredHitThisRoom = true;
            summary = $"[Sanctum] Ignored Resolve loss (first Hit this room). Resolve: {run.Resolve}/{run.MaxResolve} | Insp: {run.Inspiration}";
            return false;
        }
        if (run.HasEffect("BoonSanctumDamageCooldown") && now - run.LastResolveLossAt < 1.0)
            return false;

        // 3. Energy Shield -> Resolve Aegis (up to 50% absorbed before Inspiration/Resolve).
        int aegisAbsorbed = 0;
        if (!noDefences && !run.HasEffect("AfflictionNoResolveAegis") && !run.AegisBroken && run.CurrentAegis > 0)
        {
            int maxAbsorb = (int)Math.Floor(resolveLoss * 0.5);
            aegisAbsorbed = Math.Min(run.CurrentAegis, maxAbsorb);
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
            run.NoHitIntact = false;
            run.LostResolveThisRoom = true;
        }

        string extra = LoseResolve(run, resolveLoss);
        summary = $"[Sanctum] -{resolveLoss} Resolve" +
                  (inspAbsorbed > 0 ? $", -{inspAbsorbed} Inspiration" : "") +
                  (aegisAbsorbed > 0 ? $" ({aegisAbsorbed} Aegis)" : "") +
                  $" -> Resolve {run.Resolve}/{run.MaxResolve} | Insp {run.Inspiration}" +
                  (run.MaxAegis > 0 ? $" | Aegis {run.CurrentAegis}/{run.MaxAegis}" : "") + extra;

        return CheckDefeat(run);
    }

    /// <summary>Applies trap Resolve damage (bypasses Armour/Evasion/Aegis; honours Deadly Snare, Dark Pit, and Black Pearl).</summary>
    public static bool ApplyTrapResolveDamage(SanctumRun run, int baseTrapDamage, double now, out string summary)
    {
        summary = "";
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond) return false;

        int damage;
        if (run.HasEffect("AfflictionLethalTraps"))
            damage = run.MaxResolve + run.Inspiration + 9999;
        else
        {
            double pct = 100;
            if (run.HasEffect("AfflictionTrapSanctumDamage")) pct += 200;
            if (run.HasEffect("BoonTrapsImpactReducedResolve")) pct -= 50;
            damage = Math.Max(0, (int)Math.Round(baseTrapDamage * pct / 100.0 * ResolveLostMultiplier(run)));
        }

        int inspAbsorbed = AbsorbWithInspiration(run, ref damage, now);
        if (run.HasEffect("BoonCannotLoseResolve")) damage = 0;
        if (damage > 0) run.LastResolveLossAt = now;
        if (inspAbsorbed > 0 || damage > 0)
        {
            run.NoHitIntact = false;
            run.LostResolveThisRoom = true;
        }

        string extra = LoseResolve(run, damage);
        summary = $"[Sanctum] Trap hit! -{damage} Resolve" +
                  (inspAbsorbed > 0 ? $", -{inspAbsorbed} Inspiration" : "") +
                  $" -> Resolve {run.Resolve}/{run.MaxResolve} | Insp {run.Inspiration}" + extra;

        return CheckDefeat(run);
    }

    /// <summary>Resolve lost outright, not from a Hit or a trap (Liquid Cowardice, Corrupted Lockpick): no Mitigation,
    /// Avoidance or Aegis; the "more Resolve lost" modifiers and Inspiration apply.</summary>
    public static bool ApplyFlatResolveLoss(SanctumRun run, int amount, double now, out string summary)
    {
        summary = "";
        if (!run.Active || run.Failed || run.Completed || run.IsInBeyond || amount <= 0) return false;
        int loss = Math.Max(0, (int)Math.Round(amount * ResolveLostMultiplier(run)));
        int inspAbsorbed = AbsorbWithInspiration(run, ref loss, now);
        if (run.HasEffect("BoonCannotLoseResolve")) loss = 0;
        if (loss > 0) run.LastResolveLossAt = now;
        if (inspAbsorbed > 0 || loss > 0) run.LostResolveThisRoom = true;
        string extra = LoseResolve(run, loss);
        summary = $"-{loss} Resolve" + (inspAbsorbed > 0 ? $", -{inspAbsorbed} Inspiration" : "") +
                  $" -> Resolve {run.Resolve}/{run.MaxResolve} | Insp {run.Inspiration}" + extra;
        return CheckDefeat(run);
    }

    /// <summary>Restores Resolve (clamped to MaxResolve; applies recovery Boons, Afflictions, and the Pact of Recovery).</summary>
    public static int RestoreResolve(SanctumRun run, int amount)
    {
        if (amount <= 0 || run.Resolve >= run.MaxResolve) return 0;
        // Demonic Skull, and Haemorrhage until the next Floor Boss dies (both sanctum_cannot_recover_health).
        if (run.HasEffect("AfflictionNoSanctumHealthRecovery") || run.HasEffect("AfflictionNoResolveRecoveredThisFloor")) return 0;

        double increased = 0;
        if (run.HasEffect("AfflictionSanctumRecovery")) increased -= 50;
        if (run.HasEffect("BoonSanctumRecovery")) increased += 50;
        if (run.HasEffect("BoonResolveRecoveryOnLowResolve") && IsLowResolve(run)) increased += 100;
        double scaled = amount * Math.Max(0.0, 1.0 + increased / 100.0);
        bool pact = run.HasEffect("PactRecoveryFromMaxResolve");
        if (pact) scaled *= 2;

        int before = run.Resolve;
        run.Resolve = Math.Min(run.MaxResolve, run.Resolve + (int)Math.Round(scaled));
        int recovered = run.Resolve - before;
        if (pact && recovered > 0) run.AdjustMaxResolve(-(recovered / 2));
        return run.Resolve - before;
    }

    /// <summary>Grants Inspiration (blocked to 0 when The Original Scripture is active).</summary>
    public static int GainInspiration(SanctumRun run, int amount)
    {
        if (amount <= 0 || run.IsOriginalScriptureRun) return 0;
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

        double increased = run.Relics.IncreasedAureusPct;
        if (run.HasEffect("BoonAureusGainOnLowResolve") && IsLowResolve(run)) increased += 100;
        double mult = Math.Max(0.0, 1.0 + increased / 100.0);
        if (run.HasEffect("BoonMoreGold")) mult *= 1.50;
        if (run.HasEffect("AfflictionLessGold")) mult *= 0.50;
        if (source != AureusSource.Other)
        {
            if (run.HasEffect("BoonDoubleGold")) mult *= 2;
            if (run.HasEffect("BoonDoubleGoldThisFloor")) mult *= 2;
        }
        return Math.Max(1, (int)Math.Round(baseAmount * mult));
    }

    /// <summary>Modifies Merchant Aureus prices by active Boons, Afflictions, Pacts, and Relics.</summary>
    public static int ScaleMerchantPrice(SanctumRun run, int baseCost)
    {
        double increased = -Math.Min(50, run.Relics.ReducedMerchantPricesPct);
        if (run.HasEffect("BoonMerchantCost")) increased -= 50;
        if (run.HasEffect("AfflictionMerchantCost")) increased += 50;
        double mult = Math.Max(0.0, 1.0 + increased / 100.0);
        if (run.HasEffect("PactNoGoldGainReducedPrices")) mult *= 0.50;
        return Math.Max(5, (int)Math.Round(baseCost * mult));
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
        if (run.HasEffect("BoonShieldAtStartOfFloor")) GainInspiration(run, 100);
    }

    /// <summary>How many stages past the current one the Sanctum Map shows (Relics, Glass Eye boon, Blindfold-style affliction).</summary>
    public static int RoomsAheadVisible(SanctumRun run)
    {
        if (run.HasEffect("BoonRevealWholeFloor")) return SanctumRun.StagesPerFloor;   // All-Seeing Eye
        int depth = 1 + run.Relics.AdditionalRoomsRevealed;
        if (run.HasEffect("BoonViewRoomsAhead")) depth++;
        if (run.HasEffect("AfflictionViewRoomsAhead")) depth--;
        return Math.Max(0, depth);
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
        if (run.HasEffect("BoonGainExtraResolveOnFountainUse")) run.AdjustMaxResolve(40);
    }

    /// <summary>
    /// Room completion: recovery, Aureus, and countdown effects (Prayer Beads, Fatal Resolve loss, delayed Resolve loss,
    /// no-damage Inspiration). Returns true if the completion depleted Resolve.
    /// </summary>
    public static bool OnRoomCompleted(SanctumRun run, out string summary)
    {
        var notes = new List<string>();
        run.ConsumeEffect("BoonCannotLoseResolve");

        if (run.HasEffect("BoonHealOnRoomComplete") && RestoreResolve(run, 15) is > 0 and var healed)
            notes.Add($"+{healed} Resolve");
        if (run.HasEffect("AfflictionLose%ResolveOnRoomCompletion"))
        {
            int loss = (int)Math.Floor(run.Resolve * 0.05);
            if (loss > 0) { run.Resolve -= loss; notes.Add($"-{loss} Resolve"); }
        }
        if (run.HasEffect("AfflictionLoseGoldOnRoomComplete")) run.Aureus = Math.Max(0, run.Aureus - 30);
        if (run.HasEffect("BoonGoldPerRoomRemovedAtMerchant")) run.Aureus = (int)Math.Round(run.Aureus * 1.10);

        // Losing Resolve ends your Sanctum: lasts 3 rooms (Fatal3 -> Fatal2 -> Fatal1 -> gone).
        StepCountdown(run, "AfflictionResolveLossIsFatal", 3, _ => { });

        StepCountdown(run, "AfflictionLoseResolveInXRooms", 8, _ =>
        {
            string extra = LoseResolve(run, 250);
            notes.Add("-250 Resolve (delayed Affliction)" + extra);
        });

        if (run.LostResolveThisRoom)
        {
            run.ConsumeEffect("BoonGainShieldIfNoSanctumDamageTaken2");
            run.ConsumeEffect("BoonGainShieldIfNoSanctumDamageTaken1");
        }
        else
        {
            StepCountdown(run, "BoonGainShieldIfNoSanctumDamageTaken", 2, _ =>
            {
                if (GainInspiration(run, 150) is > 0 and var insp) notes.Add($"+{insp} Inspiration");
            });
        }

        summary = notes.Count == 0 ? "" : $"[Sanctum] Room complete: {string.Join(", ", notes)}.";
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
                // Tattered Blindfold's map stat is read off map mods, which the Sanctum has none of: the player's own.
                if (key == Stat.MapPlayerLightRadiusPlusPct) yield return (Stat.LightRadiusPlusPct, val);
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

    /// <summary>Movement speed factor from active Sanctum Boons/Afflictions (Hare Foot +60%, Worn Sandals -40%).</summary>
    public static double MovementSpeedFactor(Player player, SanctumRun? run)
    {
        if (run is null || !run.Active || !SanctumTables.IsSanctumCombatArea(player.Layout.Hash))
            return 1.0;

        double pct = 0;
        if (run.HasEffect("BoonMovementSpeed")) pct += 60;
        if (run.HasEffect("AfflictionReducedMovementSpeed")) pct -= 40;
        double factor = Math.Max(0.5, 1.0 + pct / 100.0);
        // Chiselled Stone's Petrification all but stops the player; Chains of Binding's slow them.
        double now = AreaTime(player);
        if (now < run.PetrifiedUntil) factor *= PetrifiedSpeed;
        else if (now < run.BoundUntil) factor *= BoundSpeed;
        return factor;
    }

    /// <summary>Speed left to a Petrified player (Chiselled Stone) and to one in Binding Chains (Chains of Binding).</summary>
    const double PetrifiedSpeed = 0.05, BoundSpeed = 0.4;

    static bool HasNoResolveDefences(SanctumRun run) =>
        run.IsOriginalScriptureRun || run.HasEffect("AfflictionNoDefences");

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
        if (loss <= 0 || run.Inspiration <= 0 || run.IsOriginalScriptureRun) return 0;
        int absorbed = Math.Min(run.Inspiration, loss);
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
    static string LoseResolve(SanctumRun run, int loss)
    {
        if (loss <= 0) return "";
        string extra = "";
        run.Resolve = Math.Max(0, run.Resolve - loss);

        if (run.HasEffect("AfflictionResolveLossIsFatal3") || run.HasEffect("AfflictionResolveLossIsFatal2") || run.HasEffect("AfflictionResolveLossIsFatal1"))
            run.Resolve = 0;

        if (run.Resolve > 0 && run.Resolve * 5 < run.MaxResolve && run.ConsumeEffect("BoonHealOnPercentHealth"))
        {
            int healed = RestoreResolve(run, run.MaxResolve / 2);
            extra += $" | Healed +{healed} Resolve";
        }

        if (run.Resolve <= 0 && run.ConsumeEffect("BoonDefyDeathOnce"))
        {
            run.Resolve = Math.Max(1, (int)Math.Round(run.MaxResolve * 0.75));
            extra += $" | Defied death ({run.Resolve} Resolve)";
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
                extra += $" | Lost Boon {lost.Name}";
            }
            extra += $" | Defied death ({run.Resolve} Resolve)";
        }
        return extra;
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
