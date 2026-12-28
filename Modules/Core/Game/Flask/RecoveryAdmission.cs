using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static bool RecoveryFlaskWaivesManaCost(Player player, double at) =>
        player.RecoveryFlaskStats.HasStat(player.FlaskEffects, Stat.LocalUniqueFlaskNoManaCostWhileHealing, at);

    static bool RecoveryFlaskWaivesManaCost(Player player) => RecoveryFlaskWaivesManaCost(player, AreaTime(player));

    static bool NoManaCostFor(Player player, int noManaCost) =>
        noManaCost != 0 || RecoveryFlaskWaivesManaCost(player, ProjectileWorldTime(player));

    static bool RecoveryFlasksRestoreEnergyShield(Func<uint, int> get) =>
        (get(Stat.LifeRecoveryFromFlasksAlsoRecoversEnergyShield) != 0 || get(Stat.KeystoneEmperorsHeart) != 0)
        && get(Stat.CannotRecoverEnergyShield) == 0 && get(Stat.NoEnergyShieldRecovery) == 0;

    static uint EnergyShieldRecoveryCeiling(Player player, Func<uint, int> get) =>
        EnergyShieldRecoveryCeiling(player, PetrifiedBlood.RecoveryCeilingPct(get));

    static uint EnergyShieldRecoveryCeiling(Player player, int percent) =>
        (uint)((long)player.EnergyShield.Maximum * percent / 100);

    static bool CanRecoverFlaskEnergyShield(Player player, Func<uint, int> get) =>
        RecoveryFlasksRestoreEnergyShield(get)
        && player.EnergyShield.Current < Math.Min(EnergyShieldRecoveryCeiling(player, get), EnergyShieldGainCeiling(player));

    // Called only inside SpendFlask's accepted charge transaction, in the area's frame and FlaskBarGate.
    // No continuation after the inventory send is allowed to install or acknowledge this paid use again.
    static int? AcceptRecoveryFlaskLocked(Player player, uint slot, InventoryItem flask,
        ItemCatalog.BaseType type, Flasks.Flask use, FlaskRecovery.Use recovery, bool copyLife,
        IReadOnlyDictionary<uint, int> local, Func<uint, int> character, bool appliesToPlayer,
        IReadOnlyList<UtilityFlasks.Source>? during = null)
    {
        var state = Automation(player);
        state.Enqueue(new(FlaskEnchantments.Trigger.Adjacent, flask.Id, (byte)slot));
        if (use.LifePerUse > 0) state.Enqueue(new(FlaskEnchantments.Trigger.LifeFlask, flask.Id, (byte)slot));
        state.QueuePacket(new(InstanceItems.ItemUsed(flask.Item.TypeHash,
            PlayerInventories.InventoryId(PlayerInventories.Flask), flask.Id), $"0x0263 flask {slot} used (native use sound)"));
        double now = AreaTime(player);
        QueueMapFlaskMeteor(player, now, character(Stat.CreateEnemyMeteorDaemonOnFlaskUsePctChance));
        TriggerTauntingContraptionOnFlaskUseLocked(player, now);
        QueueWrithingWorms(player, local.GetValueOrDefault(Stat.LocalNumberOfBloodwormsToSpawnOnFlaskUse), now);
        TryRestoreBrokenWard(player, now, character(Stat.WardPctChanceToRestoreOnFlaskUse), AreaRng(player));
        if (appliesToPlayer) ProtectFlaskMovementDebuffsLocked(player, local, now);
        RemoveFlaskMovementDebuffsLocked(player, character(Stat.RemoveMaimAndHinderOnFlaskUse));
        Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0070 use flask {slot} ({type.Name}): {recovery.Life:0.#} life, {recovery.Mana:0.#} mana over {recovery.Seconds:0.##} s, " +
            $"instantly {recovery.InstantLife:0.#} life, {recovery.InstantMana:0.#} mana{(recovery.ManaAtEnd > 0 ? $", {recovery.ManaAtEnd:0.#} mana at the end" : "")}" +
            $"{(recovery.RemovesLife + recovery.RemovesMana > 0 ? $", removes {recovery.RemovesLife:0.#} life, {recovery.RemovesMana:0.#} mana" : "")}" +
            $"{(recovery.ExtraLife > 0 ? $", {recovery.ExtraLife:0.#} more life over {FlaskRecovery.ExtraLifeSeconds} s" : "")}");
        if (use.LifePerUse > 0)
        {
            player.RecentEvents.Record(StatConditions.UsedLifeFlask, now);
            int rage = character(Stat.GainXRageWhenYouUseALifeFlask);
            if (rage > 0)
                player.Rage.Gain(rage, now, RageStats.Inputs(player, character), character(Stat.HasSoulGainPrevention) != 0);
            if (character(Stat.RemoveBleedOnLifeFlaskUse) != 0)
                player.IncomingAilments.RemoveOrProtectBleeding(now, 0);
        }
        if (use.ManaPerUse > 0)
            player.RecentEvents.Record("used_mana_flask", now);
        int manaFlaskLifePct = use.ManaPerUse > 0 ? Math.Max(0, character(Stat.RecoverPctMaximumLifeOnManaFlaskUse)) : 0;
        bool sharesLife = use.LifePerUse > 0 || copyLife || manaFlaskLifePct > 0;
        double toAllies = sharesLife ? AllyFlaskShare(character) : 0;
        bool ownMinionsHandled = ApplyMinionRecoveryFlasksLocked(player, flask.Item, (byte)slot, use, recovery, local,
            copyLife, toAllies, manaFlaskLifePct, character, now);
        if (toAllies > 0)
            ShareLifeFlaskLocked(player, (byte)slot, recovery, toAllies, copyLife, manaFlaskLifePct, ownMinionsHandled,
                character, now);
        static void RaiseFlaskUseEvent(Player player, uint flaskId, string flaskKind)
        {
            if (!(EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.FlaskUse)) && !GameEvents.Combat.Any)
                return;
            var used = new ChargeEvent.FlaskUse(flaskId, flaskKind);
            EffectRules.Run(player, used);
            GameEvents.RaiseCombat(player, used);
        }
        string flaskKind = use.LifePerUse > 0 && use.ManaPerUse > 0 ? "hybrid" : use.LifePerUse > 0 ? "life" : "mana";
        int chargeChance = use.ManaPerUse > 0 ? character(Stat.GainPowerChargeOnManaFlaskUsePctChance) : 0;
        if (chargeChance > 0 && RandomRolls.Chance(chargeChance, 100, AreaRng(player)))
            ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Power, 1,
                Stats.Name(Stat.GainPowerChargeOnManaFlaskUsePctChance)));
        if (!appliesToPlayer)
        {
            RaiseFlaskUseEvent(player, flask.Id, flaskKind);
            TryGrantAlchemistsGenius(player);
            return null;
        }
        uint lifeBefore = player.PlayerLife, manaBefore = player.PlayerMana;
        uint lifeCap = LifeCap(player);
        int unreservedMana = UnreservedMana(player);
        var effectiveRecovery = recovery with
        {
            InstantLife = LifeRecovery.NonLeechBlocked(character) ? 0 : recovery.InstantLife * (1 - toAllies),
            InstantMana = character(Stat.NoManaRecovery) != 0 ? 0 : recovery.InstantMana,
        };
        // Liveness and the exact source/generation were admitted by 'still' before the charge deduction.
        var (life, mana) = FlaskRecovery.Instant(effectiveRecovery, lifeBefore, manaBefore, player.PlayerMaxLife,
            lifeCap, unreservedMana)!.Value;
        if (ManaRecoveryBlocked(player, now)) mana = Math.Min(manaBefore, mana);
        // "Cannot recover Life above X%" (Valdo's Ritual, Executioner's Presence) holds instant Life as it holds Life over
        // time: the flask raises Life to the ceiling at most, and never lowers Life already above it.
        if (life > lifeBefore && PetrifiedBlood.LifeCeiling(player, PetrifiedBlood.RecoveryCeilingPct(character)) is uint lifeCeiling)
            life = Math.Min(life, Math.Max(lifeBefore, lifeCeiling));
        // Recovery is measured before the flask's own life removal below: that removal is a separate loss, not wasted
        // recovery.
        uint lifeRecovered = life;
        if (local.GetValueOrDefault(Stat.LocalUniqueFlaskInstantlyRemovesPctMaximumLife) is > 0 and var removeLife)
        {
            uint removed = (uint)Math.Min(life, ((long)player.PlayerMaxLife * removeLife + 99) / 100);
            life = VaalImmortalCallLife(player, life - removed, now);
        }
        (player.PlayerLife, player.PlayerMana) = (life, mana);
        RecoveryReport.Pool(player, "life", "flask", lifeBefore, lifeRecovered, effectiveRecovery.InstantLife);
        RecoveryReport.Pool(player, "mana", "flask", manaBefore, mana, effectiveRecovery.InstantMana);
        if (life > 0) ApplyRecoverMaxLifeOnManaFlaskUseLocked(player, use.ManaPerUse > 0, character, 1 - toAllies);
        if (life == 0)
        {
            player.InvalidateIncomingHits();
            ClearWardBreakOnDeath(player);
            RecordHardcoreDeath(player);
        }
        else if (recovery.InstantLife > 0 && RecoveryFlasksRestoreEnergyShield(character))
        {
            using var flaskSource = RecoverySourceScope.Enter("flask");
            player.EnergyShield.Gain(recovery.InstantLife * (1 - toAllies), Math.Min(EnergyShieldRecoveryCeiling(player, character),
                EnergyShieldGainCeiling(player)));
        }
        // Paid recovery flask modifiers can remove a pool, deal a separate hit, or grant charges.
        if (local.GetValueOrDefault(Stat.LocalFlaskRemovesPctMaximumEnergyShieldOnUse) is > 0 and var shieldPct)
        {
            double carry = 0;
            player.EnergyShield.Lose(player.EnergyShield.Maximum * (long)shieldPct / 100, ref carry);
        }
        if (local.GetValueOrDefault(Stat.LocalFlaskDealsPctMaximumLifeAsChaosDamageOnUse) is > 0 and var chaosPct)
        {
            int chaos = ActorScale.Saturate(player.PlayerMaxLife * (long)chaosPct / 100);
            if (chaos > 0) ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Chaos, chaos, chaos), now);
        }
        (life, mana) = (player.PlayerLife, player.PlayerMana);
        TrimLeechLocked(player); // Full-Mana leech/Recoup settlement is part of the accepted pool commit.
        if (life != lifeBefore) state.QueuePacket(new([], $"0x01b1 player life {life} (flask)", FlaskOutputPool.Life));
        if (mana != manaBefore) state.QueuePacket(new([], $"0x01b1 player mana {mana} (flask)", FlaskOutputPool.Mana));
        if (life == 0) return player.IncomingHitEpoch;
        QueueFlaskUseCharges(player, type.Name, local);
        if (local.GetValueOrDefault(Stat.LocalUniqueFlaskStartEnergyShieldRecharge) != 0)
            player.EnergyShield.StartRecharge(now, character);
        ApplyConditionalFlaskAilmentProtectionLocked(player, local, now);
        ApplyFlaskHinderNearbyEnemiesLocked(player, local, character,
            !CountsAsFullLife(lifeBefore, player.PlayerMaxLife, character),
            manaBefore < player.Pools.Mana, now);
        ApplyFlaskMasteryAilmentCleanseLocked(player, use, character, now);
        bool uniqueStatChanged = ApplyFlaskOnUseEffectsLocked(player, local, character, now);
        bool hadRecoveryFlask = player.FlaskEffects.Any;
        bool hadLifeFlask = player.FlaskEffects.AnyLife;
        if (recovery.ExtraLife > 0)
            player.FlaskEffects.Start(new((byte)slot, 0, 0, recovery.ExtraLife / FlaskRecovery.ExtraLifeSeconds, 0, now, now + FlaskRecovery.ExtraLifeSeconds,
                LifeStays: recovery.LifeStaysAtFull || toAllies > 0)
                { ItemId = flask.Id, LifeShare = 1 - toAllies });
        var effects = Flasks.RecoveryEffects(recovery, (byte)slot, now, () => player.NextBuff++, FlaskEffectLifeBuffRow, FlaskEffectManaBuffRow, flask.Id);
        // The part on its user lasts its whole time, also at full life (poewiki, The Druggery). LifeShare also scales the
        // mana-to-life copy in AdvanceFlaskRecovery; the mana itself stays the user's.
        if (toAllies > 0)
        {
            for (int i = 0; i < effects.Count; i++)
            {
                var effect = effects[i] with { LifeShare = 1 - toAllies };
                if (effect.LifePerSecond > 0) effect = effect with { LifeStays = true };
                effects[i] = effect;
            }
        }
        // Blood of the Karui's "Recover Full Life at the end of the Effect" is applied to the user, not to nearby Allies
        // (poewiki, The Druggery Interactions), so it is not scaled by the share or threaded to the recipients.
        int recoveryAtEnd = local.GetValueOrDefault(Stat.LocalUniqueFlaskRecoverPctMaximumLifeWhenEffectReachesDuration);
        if (recoveryAtEnd > 0 && effects.FindIndex(static effect => effect.LifePerSecond > 0) is >= 0 and var lifeEffect)
            effects[lifeEffect] = effects[lifeEffect] with { RecoverLifeAtEndPct = recoveryAtEnd };
        StartRecoveryEffectsLocked(player, effects, copyLife);
        bool startedDuring = during is { Count: > 0 } && effects.Count > 0;
        if (startedDuring) player.RecoveryFlaskStats.Start(effects, during!);
        bool carrierChanged = (!hadRecoveryFlask && player.FlaskEffects.Any || !hadLifeFlask && player.FlaskEffects.AnyLife)
                && EffectRules.HasCarrierRules(player, ItemCarrier)
            || effects.Count > 0 && EffectRules.HasDuringFlaskWornRules(player);
        if (carrierChanged) MarkPlayerStats(player, PlayerStatStep.Sources);
        bool grantedArcaneSurge = character(Stat.ArcaneSurgeDuringManaFlaskEffect) != 0 && effects.Any(e => e.RestoresMana);
        if (startedDuring || uniqueStatChanged || grantedArcaneSurge || carrierChanged || !hadRecoveryFlask && player.FlaskEffects.Any
            || !hadLifeFlask && player.FlaskEffects.AnyLife)
        {
            RecomputePoolsAndSpeed(player);
            state.StatRevision++;   // PublishFlaskChanges sends the character's stats
            if (startedDuring)
                Console.WriteLine($"[gateway] {player.Connection.Remote} flask {slot} ({type.Name}) during effect: " +
                    string.Join(", ", during!.Select(s => $"{s.Stat} {s.Value}")));
        }
        RaiseFlaskUseEvent(player, flask.Id, flaskKind);
        // IsRecovery rows carry one u32 recovery-per-minute value, duration as f32 seconds (+0x68),
        // and the flask-bar source cell (+0x60). Preserve the existing native timer/sound payloads.
        bool withDuration = Environment.GetEnvironmentVariable("Game_FLASK_BUFF_DURATION") != "0";
        foreach (var effect in effects)
        {
            uint perMinute = (uint)Math.Round((effect.LifePerSecond * effect.LifeShare + effect.ManaPerSecond) * 60);
            double duration = effect.Ends - effect.Started;
            if (FlaskBuffs)
            {
                player.Area.Buffs.Set(player.Id, Flasks.Buff(player.Id, effect.Buff, effect.BuffRow, (byte)slot,
                    withDuration ? duration : null, [perMinute], FlaskEffectVisual(player, (byte)slot)));
                Note($"player buff {effect.Buff}: {(effect.BuffRow == FlaskEffectLifeBuffRow ? "flask_effect_life" : "flask_effect_mana")} " +
                    $"(BuffDefinitions row {effect.BuffRow}), {perMinute} per minute, {(withDuration ? $"{duration:0.##} s" : "no duration")}");
            }
        }
        if (FlaskBuffs) ShowRecoveryUniqueFlaskBuffs(player, flask.Item, local, effects, (byte)slot, withDuration);
        TryGrantAlchemistsGenius(player);
        return null;
    }

    public static void QueueWrithingWorms(Player player, int count, double now, (int X, int Y)? at = null)
    {
        if (count <= 0 || InTown(player)
            || Monsters.Find("Metadata/Monsters/BloodWorm/FlaskWorm") is not { Supported: true } worm) return;
        var area = player.Area;
        var centre = at ?? player.Walk.Position(now);
        int epoch = player.ProjectileEpoch;
        byte level = (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        bool Current() => CurrentGameWork && player.ProjectileActive(epoch) && ReferenceEquals(player.Area, area)
            && player.PlayerLife > 0;
        _ = AreaFrames.Start(async () =>
        {
            double angle = AreaRng(player).NextDouble() * Math.Tau;
            for (int i = 0; i < Math.Min(count, 16) && Current(); i++)
            {
                double bearing = angle + Math.Tau * i / count;
                var spot = player.Layout.Near((centre.X + (int)Math.Round(5 * Math.Cos(bearing)),
                    centre.Y + (int)Math.Round(5 * Math.Sin(bearing))));
                await SpawnMonster(player, worm, level, MonsterRarity.Normal, spot.X, spot.Y, log: false,
                    alone: false, unrisen: false, ownedMaximumLife: 1, ownedCurrent: Current,
                    owned: (_, monster) => monster.NoRewards = true, instanceOwned: true, nonBlocking: true);
            }
        });
    }

    // The extracted "if afflicted" suffixes remove an ailment that exists when the paid use is accepted and then
    // protect against new applications for the rolled seconds. None grants protection if its trigger ailment was
    // absent. Bleed/poison live in IncomingAilments; elemental ailments live in ElementalAilments.
    static int BleedFlaskProtection(IReadOnlyDictionary<uint, int> local) =>
        Math.Max(local.GetValueOrDefault(Stat.LocalFlaskBleedingImmunityIfBleedingAndRemoveCorruptedBloodS),
            local.GetValueOrDefault(Stat.LocalFlaskBleedingImmunityIfBleedingAndRemoveCorruptedBlood) != 0 ? 4 : 0);

    static int PoisonFlaskProtection(IReadOnlyDictionary<uint, int> local) =>
        Math.Max(local.GetValueOrDefault(Stat.LocalFlaskPoisonImmunityIfPoisonedS),
            local.GetValueOrDefault(Stat.LocalFlaskPoisonImmunityIfPoisoned) != 0 ? 4 : 0);

    static int ChillFreezeFlaskProtection(IReadOnlyDictionary<uint, int> local) =>
        Math.Max(local.GetValueOrDefault(Stat.LocalFlaskChillOrFreezeImmunityIfChilledOrFrozenS),
            local.GetValueOrDefault(Stat.LocalFlaskChillOrFreezeImmunityIfChilledOrFrozen) != 0 ? 4 : 0);

    static int IgniteFlaskProtection(IReadOnlyDictionary<uint, int> local) =>
        Math.Max(local.GetValueOrDefault(Stat.LocalFlaskIgniteImmunityIfIgnitedAndRemoveBurningS),
            local.GetValueOrDefault(Stat.LocalFlaskIgniteImmunityIfIgnitedAndRemoveBurning) != 0 ? 4 : 0);

    static int ShockFlaskProtection(IReadOnlyDictionary<uint, int> local) =>
        Math.Max(local.GetValueOrDefault(Stat.LocalFlaskShockImmunityIfShockedS),
            local.GetValueOrDefault(Stat.LocalFlaskShockImmunityIfShocked) != 0 ? 4 : 0);

    static bool DispelsBurning(IReadOnlyDictionary<uint, int> local) =>
        local.GetValueOrDefault(Stat.LocalFlaskDispelsBurningAndIgniteImmunityDuringEffect) != 0
        || local.GetValueOrDefault(Stat.LocalFlaskIgniteImmunityIfIgnitedAndRemoveBurning) != 0
        || local.GetValueOrDefault(Stat.LocalFlaskIgniteImmunityIfIgnitedAndRemoveBurningS) > 0;

    static void ApplyFlaskUseHinderLocked(Player player, double now)
    {
        int milliseconds = PlayerStatValues(player).GetValueOrDefault(Stat.HinderedMsOnFlaskUse);
        if (milliseconds <= 0 || FlaskMovementImmune(player, HinderedBuffRow, now)) return;
        // Payment and the flask's cleansing/immunity precede this new application.
        _ = AreaFrames.Start(() => AddPlayerDebuff(player, HinderedBuffRow, player.Id,
            new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -50 }, milliseconds / 1000d));
    }

    static void ApplyEquipmentFlaskUseEffectsLocked(Player player, double now)
    {
        bool cleanse = player.IncomingAilments.Bleeding(now) || player.IncomingAilments.PoisonStacks(now) > 0
            || player.ElementalAilments.HasEffects || !player.RuleAilments.Idle
            || FlameTouchedOf(player)?.Source is not null;
        bool hasSouls = player.SoulEater.Stacks(now) > 0;
        if (!cleanse && !hasSouls) return;
        // Read equipment at the paid use, after the flask's own suffix has had a chance to grant immunity.
        var stats = CharacterStatSources(player).Stats;
        if (hasSouls && stats.GetValueOrDefault(Stat.LoseSoulEaterSoulsOnFlaskUse) != 0)
            player.SoulEater.LoseSouls();
        if (!cleanse) return;
        if (stats.GetValueOrDefault(Stat.DispelStatusAilmentsOnFlaskUse) != 0)
        {
            RemoveFlaskChillFreezeLocked(player, now, 0);
            player.ElementalAilments.RemoveOrProtectIgnite(now, 0);
            player.ElementalAilments.RemoveOrProtectShock(now, 0);
            foreach (var ailment in AlternateAilments)
                if (player.RuleAilments.Magnitude((int)ailment.Kind, now) > 0)
                    MarkPlayerAlternateAilmentStats(player, ailment.Kind);
            player.RuleAilments.Clear();
        }
        if (stats.GetValueOrDefault(Stat.RemoveBleedOnFlaskUse) != 0)
            player.IncomingAilments.RemoveOrProtectBleeding(now, 0);
        if (stats.GetValueOrDefault(Stat.RemoveIgniteAndBurningOnFlaskUse) != 0)
        {
            player.ElementalAilments.RemoveOrProtectIgnite(now, 0);
            EndFlameTouched(player, now);
        }
        if (stats.GetValueOrDefault(Stat.RemoveChillAndFreezeOnFlaskUse) != 0)
            RemoveFlaskChillFreezeLocked(player, now, 0);
        ApplyCombatFlaskUseCleansesLocked(player, stats.GetValueOrDefault, now);
        if (!EffectRules.Enabled
            && stats.GetValueOrDefault(Stat.RemoveRandomAilmentOnFlaskUseIfAllEquippedItemsAreElder) != 0
            && AllEquippedItemsAreElder(player))
            RemoveRandomAilmentLocked(player, now);
    }

    internal static bool AllEquippedItemsAreElder(Player player)
    {
        bool any = false;
        foreach (var (_, entry) in EquipmentForStats(player))
        {
            if (entry.Item.MercenaryLocked || IsInactive(player, entry.Id)) continue;
            any = true;
            if ((entry.Item.Influences & ItemInfluence.Elder) == 0) return false;
        }
        return any;
    }

    internal static bool RemoveRandomAilmentLocked(Player player, double now,
        bool elementalOnly = false, bool nonElementalOnly = false)
    {
        Span<int> candidates = stackalloc int[9];
        int count = 0;
        if (!nonElementalOnly)
        {
            for (int k = 0; k <= (int)PlayerElementalAilments.Kind.Shock; k++)
                if (player.ElementalAilments.Magnitude((PlayerElementalAilments.Kind)k, now) > 0)
                    candidates[count++] = k;
            for (int a = 0; a < AlternateAilments.Length; a++)
                if (player.RuleAilments.Magnitude((int)AlternateAilments[a].Kind, now) > 0)
                    candidates[count++] = 100 + (int)AlternateAilments[a].Kind;
        }
        if (!elementalOnly)
        {
            if (player.IncomingAilments.Bleeding(now)) candidates[count++] = 200;
            if (player.IncomingAilments.PoisonStacks(now) > 0) candidates[count++] = 201;
        }
        if (count == 0) return false;
        int picked = candidates[count == 1 ? 0 : AreaRng(player).Next(count)];
        if (picked == 200)
        {
            player.IncomingAilments.RemoveOrProtectBleeding(now, 0);
            return true;
        }
        if (picked == 201)
        {
            player.IncomingAilments.RemoveOrProtectPoison(now, 0);
            return true;
        }
        if (picked < 100)
        {
            var kind = (PlayerElementalAilments.Kind)picked;
            var before = player.ElementalAilments.Snapshot(now);
            if (!player.ElementalAilments.Remove(now, kind)) return false;
            if (kind == PlayerElementalAilments.Kind.Freeze)
                player.FreezeHeldUntil = player.ElementalAilments.ActionHeldUntil(now);
            if (kind is PlayerElementalAilments.Kind.Chill or PlayerElementalAilments.Kind.Freeze)
                player.ApplyMovementSpeedAt(now);
            PlayerAilmentBuffs(player, before, player.ElementalAilments.Snapshot(now));
            return true;
        }
        var altKind = (AlternateKind)(picked - 100);
        if (!player.RuleAilments.RemoveActive((int)altKind, now)) return false;
        MarkPlayerAlternateAilmentStats(player, altKind);
        return true;
    }

    static void ApplyFlaskMasteryAilmentCleanseLocked(Player player, Flasks.Flask use,
        Func<uint, int> character, double now)
    {
        if (use.ManaPerUse > 0 && character(Stat.RemoveRandomElementalAilmentOnManaFlaskUse) != 0)
            RemoveRandomAilmentLocked(player, now, elementalOnly: true);
        if (use.LifePerUse > 0 && character(Stat.RemoveRandomNonElementalAilmentOnLifeFlaskUse) != 0)
            RemoveRandomAilmentLocked(player, now, nonElementalOnly: true);
    }

    static bool RemoveFlaskChillFreezeLocked(Player player, double now, int protectSeconds)
    {
        if (!player.ElementalAilments.RemoveOrProtectChillFreeze(now, protectSeconds)) return false;
        player.FreezeHeldUntil = player.ElementalAilments.ActionHeldUntil(now);
        player.ApplyMovementSpeedAt(now);
        return true;
    }

    internal static void ApplyConditionalFlaskAilmentProtectionLocked(Player player,
        IReadOnlyDictionary<uint, int> local, double now)
    {
        // "of Warding" (local_flask_remove_curses_on_use, Mods row 6826 FlaskCurseImmunity1): the flask removes the
        // player's curses when it is used. No other consumer of the stat existed.
        if (local.GetValueOrDefault(Stat.LocalFlaskRemoveCursesOnUse) != 0) RemovePlayerCurses(player);
        int bleed = BleedFlaskProtection(local);
        if (bleed > 0 && player.IncomingAilments.RemoveOrProtectBleeding(now, bleed) && ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] flask removed bleeding and protects for {bleed} s");
        if (CorruptedBloodStacks(player, now) > 0)
        {
            if (bleed > 0 || CharacterPlayerStats(player).GetValueOrDefault(Stat.RemoveCorruptedBloodWhenYouUseAFlask) != 0)
                RemoveCorruptedBlood(player, now, bleed);
        }
        int poison = PoisonFlaskProtection(local);
        if (poison > 0 && player.IncomingAilments.RemoveOrProtectPoison(now, poison) && ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] flask removed poison and protects for {poison} s");
        int chillFreeze = ChillFreezeFlaskProtection(local);
        bool dispelsFreezeChill = local.GetValueOrDefault(Stat.LocalFlaskDispelsFreezeAndChill) != 0;
        if ((chillFreeze > 0 || dispelsFreezeChill) && RemoveFlaskChillFreezeLocked(player, now, chillFreeze) && ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] flask removed chill/freeze{(chillFreeze > 0 ? $" and protects for {chillFreeze} s" : "")}");
        int ignite = IgniteFlaskProtection(local);
        if (ignite > 0 && player.ElementalAilments.RemoveOrProtectIgnite(now, ignite) && ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] flask removed ignite and protects for {ignite} s");
        int shock = ShockFlaskProtection(local);
        if (shock > 0 && player.ElementalAilments.RemoveOrProtectShock(now, shock) && ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] flask removed shock and protects for {shock} s");
        if (DispelsBurning(local))
            EndFlameTouched(player, now);
    }

    // "of Interference" / "of Obstruction" / "of Occlusion" / "of Restraint" (Mods rows 27798-27805): Hinders enemies
    // within 3 metres (30 cells) with the rolled reduced Movement Speed (17-40%) for 4 seconds if used while not on Full
    // Life (Life flasks) or not on Full Mana (Mana flasks).
    static void ApplyFlaskHinderNearbyEnemiesLocked(Player player, IReadOnlyDictionary<uint, int> local,
        Func<uint, int> character, bool notOnFullLife, bool notOnFullMana, double now)
    {
        if (InTown(player)) return;
        int slow = 0;
        if (notOnFullLife)
            slow = Math.Max(slow, local.GetValueOrDefault(Stat.LocalFlaskHinderNearbyEnemiesPctFor4SecondsIfNotOnFullLife));
        if (notOnFullMana)
            slow = Math.Max(slow, local.GetValueOrDefault(Stat.LocalFlaskHinderNearbyEnemiesPctFor4SecondsIfNotOnFullMana));
        if (slow <= 0) return;
        const int radius = 30;
        var at = player.Walk.Position(now);
        int regeneration = character(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct);
        int chaosTaken = character(Stat.HinderEnemyChaosDamageTakenPlusPct);
        foreach (var (_, monster) in player.Area.MonstersNear(at, radius))
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0 || monster.WorldHidden || monster.Invulnerable
                || Dist(at, monster.Walk.Position(now)) > radius) continue;
            if (monster.Effects[Stat.ImmuneToHinder] != 0 || monster.Effects[Stat.YouCannotBeHindered] != 0) continue;
            int pct = (int)Math.Clamp(Math.Round(slow * (1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100);
            if (pct <= 0) continue;
            var hinders = monster.WitherHinders ??= [];
            double until = now + HinderSeconds / monster.RecipientDebuffRate;
            int same = hinders.FindIndex(h => h.Pct == pct);
            if (same < 0) hinders.Add((until, pct));
            else hinders[same] = (Math.Max(until, hinders[same].Until), pct);
            if (regeneration < 0)
                HinderRegeneration.GetOrCreateValue(monster).Add(now, until, 0 - Math.Max(-100, regeneration));
            if (chaosTaken > 0)
                RecordHinderChaosTakenLocked(monster, now, until - now, chaosTaken);
            monster.PresentationChanged?.Invoke();
        }
    }

    static bool HasAnyPlayerCurse(Player player, double now)
    {
        if (!DebuffsOf.TryGetValue(player, out var set) || !ReferenceEquals(set.Area, player.Layout)) return false;
        foreach (var debuff in set.Active)
            if (IsPlayerCurseRow(debuff.Row) && debuff.Until > now) return true;
        return false;
    }

    static bool ConditionalFlaskAilmentProtectionTriggered(Player player,
        IReadOnlyDictionary<uint, int> local, double now) =>
        BleedFlaskProtection(local) > 0
            && (player.IncomingAilments.Bleeding(now) || CorruptedBloodStacks(player, now) > 0)
        || PoisonFlaskProtection(local) > 0
            && player.IncomingAilments.PoisonStacks(now) > 0
        || (ChillFreezeFlaskProtection(local) > 0 || local.GetValueOrDefault(Stat.LocalFlaskDispelsFreezeAndChill) != 0)
            && (player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Chill, now) > 0
                || player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Freeze, now) > 0)
        || IgniteFlaskProtection(local) > 0
            && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Ignite, now) > 0
        || ShockFlaskProtection(local) > 0
            && player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, now) > 0
        || local.GetValueOrDefault(Stat.LocalFlaskImmuneToMaimForXSecondsIfMaimed) > 0 && HasPlayerDebuff(player, MaimedBuffRow)
        || local.GetValueOrDefault(Stat.LocalFlaskImmuneToHinderForXSecondsIfHindered) > 0 && HasPlayerDebuff(player, HinderedBuffRow)
        || local.GetValueOrDefault(Stat.LocalFlaskRemoveCursesOnUse) != 0 && (HasAnyPlayerCurse(player, now) || HasRemovablePlayerCurse(player))
        || DispelsBurning(local) && FlameTouchedActive(player);
}
