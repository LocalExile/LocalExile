public static partial class Game
{
    static bool IsResonanceOnlyChange(IReadOnlyCollection<uint> changed)
    {
        if (changed.Count == 0) return false;
        foreach (uint key in changed)
            if (key is not (Stat.FireResonance or Stat.ColdResonance or Stat.LightningResonance or Stat.VirtualLowestResonance
                or Stat.PhysicalUnholyResonance or Stat.ChaosUnholyResonance or Stat.LightningUnholyResonance or Stat.VirtualLowestUnholyResonance))
                return false;
        return true;
    }

    /// <summary>
    /// The player's stats changed (or a life, mana or moving condition flipped), after the area's Stats phase: the systems
    /// that take their configuration from the stats read them here, once, instead of inside the steps that compute them.
    /// </summary>
    static void PlayerStatsUpdated(Player player, IReadOnlyDictionary<uint, int> stats, IReadOnlyCollection<uint>? changed = null)
    {
        PresentStats(player);
        // Pure Trinity/Unholy Trinity resonance counter ticks affect none of the reconcilers below.
        if (changed is not null && IsResonanceOnlyChange(changed)) return;
        int Get(uint key) => stats.GetValueOrDefault(key);
        RecoveryRatesChanged(player);
        ReconcileInsanityEffects(player, stats);
        double now = AreaTime(player);
        double buffExpiryRate = RecipientEffectTime.Rate(1, Get);
        FortificationOf(player).SetExpiryRate(now, buffExpiryRate);
        RetimeVaalReapCapacity(player, now, buffExpiryRate);
        player.SupportGems.SetArcaneSurgeExpiryRate(now, RecipientEffectTime.Rate(13, Get));
        player.UtilityFlaskEffects.SetExpiryRate(now, RecipientEffectTime.Rate(16, Get));
        if (player.UtilityFlaskEffects.Any && Get(Stat.DisableUtilityFlasks) != 0)
            PresentNearby(player);
        RetimeTriggeredGuard(player, now, RecipientEffectTime.Rate(1, Get));
        player.IncomingAilments.SetExpiryRate(now, Get);
        player.EnergyShield.SetRechargeProtection(Get(Stat.KeystoneWickedWard) != 0 ? RecentlySeconds : 0);
        // A periodic charge gain's stat may have come (ChargeSession.Observe): the charges ticker runs while it has work.
        ChargesOf(player).Observe(stats, PlayerStatVersion(player, stats));
        WakeCharges(player);
        WakeFootsteps(player);
        ReconcileArcaneWakeSource(player);
        // What the pools are built of (Adrenaline, Fortification, the aspects and aura reservations, conditional items):
        // a change rebuilds them, and the steps that read the pools run in the next phase.
        EnsureConditionalItemPools(player);
        EnsureWardBreakPools(player);
        EnsureOwnAuraPools(player);
        ReconcileDeathAura(player);
        ReconcileFaminebind(player);
        EnsureFortificationPools(player);
        EnsureEverlastingSacrificePools(player, Get);
        ReconcileBloodBarrier(player, Get);
        ReconcileBloodPhylactery(player, Get);
        ConfigureFortificationRecovery(player, player.Pools.Life, Get);
        ConfigureLeech(player, Get, CriticalOnLowLife(player, stats));
        ConfigureKillOnslaught(player, Get);
        EffectRules.Configure(player, Get, RuleSources(player), SkillHasChanceStatFor(player));
        ConfigureSoulEater(player, stats);
        ObserveWardBreak(player, stats);
        ReconcileRampageSource(player, stats);
        KeepChillingAreaLightning(player, player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && !InTown(player)
            ? Get(Stat.ChillingAreasAlsoGrantLightningDamageTakenPlusPct) : 0);
        if (player.RageRetired || player.PlayerLife == 0) player.Rage.Clear();
        if (player.ResourceEffectsState is ResourceEffectsState state && ResourceEffectsCurrent(player, state))
        {
            state.Mana.ObserveSpendBuffs(Get(Stat.GainOnslaughtOn200ManaSpent), Get(Stat.GainArcaneSurgeOn200LifeSpent));
            state.Mana.Observe(RageStat(stats, ManaRecoveryRules.RagePer200),
                Get(Stat.GainXFrenzyChargesAfterSpending200Mana), Get(Stat.LocalDisplayGainPowerChargeOnSpendingMana) > 0 ? 1 : 0);
            if (Get(Stat.GainSpellCostAsEnergyShieldEveryFifthCast) <= 0)
                state.TawhanukuPaidSpells = 0;
        }
        // A new immunity removes the ailments it rejects; the stats that read them follow.
        var ailments = player.ElementalAilments.Snapshot(now);
        player.ElementalAilments.Reconcile(PlayerElementalDefencesAt(player, now, Get));
        if (player.ElementalAilments.Snapshot(now) != ailments)
            foreach (var step in PlayerStatChangeReaders[(int)PlayerStatChange.ElementalAilments]) MarkPlayerStats(player, step);
        if (player.IncomingAilments.Reconcile(Get))
        {
            EnsureConditionalItemPools(player);
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    sealed record SkillChanceStatsCache(PlayerInventories Items, long Changes, long GemContent,
        GemEligibility Eligibility, GemRequirementInputs Requirements, int Ascendancy, int Descendancy,
        IReadOnlySet<uint>? Inactive, long HooksRevision, EnergyBladeState? Blade, HashSet<uint> Watched, HashSet<uint> Stats);
    static readonly RuleTable<Player, SkillChanceStatsCache> SkillChanceStatsByPlayer = new();

    internal static Func<uint, bool>? SkillHasChanceStatFor(Player player)
    {
        var watched = EffectRules.SkillChanceStatsFor(player);
        if (watched.Count == 0) return null;
        var items = ItemsOf(player);
        long changes = items.Changes, gemContent = items.GemContent, hooks = GameHooks.SkillHooksRevision;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        var eligibility = GemEligibility.Of(player);
        var requirements = GemRequirementInputs.Of(player);
        int ascendancy = player.Character.MainAscendancy.Allocated.Count, descendancy = player.Character.DescendancyNodes.Count;
        var blade = CurrentEnergyBlade(player); // Hides the skills its weapon grants.
        if (SkillChanceStatsByPlayer.TryGetValue(player, out var cached)
            && ReferenceEquals(cached.Items, items) && cached.Changes == changes
            && cached.GemContent == gemContent && cached.Eligibility == eligibility
            && cached.Requirements == requirements
            && cached.Ascendancy == ascendancy && cached.Descendancy == descendancy
            && cached.HooksRevision == hooks && SameInactiveItems(cached.Inactive, inactive)
            && ReferenceEquals(cached.Blade, blade) && ReferenceEquals(cached.Watched, watched))
            return cached.Stats.Count == 0 ? null : cached.Stats.Contains;
        HashSet<uint>? found = null;
        foreach (var source in PlayerSkillSourcesNow(player))
        {
            if (source.SourceGem is null && source.WornGrant is null) continue;
            var gemStats = SupportedSkill(player, source.Id).Stats;
            foreach (uint key in watched)
                if (gemStats.GetValueOrDefault(key) != 0)
                    (found ??= []).Add(key);
        }
        var stats = found ?? [];
        SkillChanceStatsByPlayer.AddOrUpdate(player, new(items, changes, gemContent, eligibility, requirements, ascendancy,
            descendancy, inactive, hooks, blade, watched, stats));
        return stats.Count == 0 ? null : stats.Contains;
    }
}
