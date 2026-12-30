using GameServer.Core.Projectiles;


/// <summary>Binds resolved stats to source-neutral projectile profiles and their child stages.</summary>
public static class GatewayProjectileModifiers
{
    internal static int PierceBudget(Func<uint, int> get, bool arrowSkill, int skillPierce = 0)
    {
        long rawPierce = (long)get(Stat.ProjectileNumberOfTargetsToPierce) + get(Stat.ProjectileBaseNumberOfTargetsToPierce);
        rawPierce += get(Stat.ProjectilesPierce1AdditionalTargetPer10StatValue) / 10
            + get(Stat.ProjectilesPierce1AdditionalTargetPer15StatValue) / 15;
        // The doubled talisman implicit rounds down before doubling its pierce count.
        int talisman = get(Stat.TalismanImplicitProjectilesPierce1AdditionalTargetPer10);
        if (talisman > 0) rawPierce += talisman >= 50 ? talisman / 20 * 2 : talisman / 10;
        if (get(Stat.QuiverProjectilesPierce1AdditionalTarget) != 0) rawPierce += 1;
        if (get(Stat.QuiverProjectilesPierce2AdditionalTargets) != 0) rawPierce += 2;
        if (arrowSkill)
            rawPierce = Math.Max(get(Stat.ArrowNumberOfTargetsToPierce), rawPierce
                + get(Stat.ArrowBaseNumberOfTargetsToPierce) + get(Stat.ArrowsPierceAdditionalTarget)
                + get(Stat.ArrowsPierce1AdditionalTargetPer10StatValue) / 10);
        int pierce = Math.Max(0, ActorScale.Saturate(rawPierce + skillPierce));
        if (get(Stat.AlwaysPierce) != 0 || get(Stat.VirtualAlwaysPierce) != 0
            || arrowSkill && (get(Stat.ArrowsAlwaysPierce) != 0 || get(Stat.BaseArrowsAlwaysPierce) != 0)) pierce = -1;
        return pierce;
    }

    static int NativeForkRoll(ProjectileEntity source)
    {
        var random = new AnimationVariantSelector.NativeRandom([source.Use.Sequence, (byte)(2 + source.ContinuationIndex),
            source.Use.Owner.Id, source.Use.RepeatsLeft, 0, 0, 0, 0]);
        return random.Uniform(0, 99);
    }

    static ProjectileVector NativeCoincidentReturnOffset(ProjectileEntity source)
    {
        var random = new AnimationVariantSelector.NativeRandom([source.Use.Sequence, (byte)(2 + source.ContinuationIndex),
            (uint)source.CompletedChains, source.Use.RepeatsLeft, source.Use.Owner.Id]);
        float angle = random.Range(0, MathF.Tau);
        return new((int)(60 * MathF.Sin(angle)), (int)(60 * MathF.Cos(angle)));
    }

    public static ProjectileProfile Resolve(ProjectileProfile profile, Func<uint, int> get, bool attack,
        bool arrows = false, bool chainInputConsumed = false, bool intrinsicSplitCount = false,
        int skillExtraProjectiles = 0, int skillPierce = 0)
    {
        var p = profile;
        long eyeChance = (long)get(Stat.ProjecitleChanceToBeAbleToChainFromTerrainPctPerRangedAbyssJewelUpTo20Pct)
            * get(Stat.NumberOfRangedAbyssJewels);
        int splitTargets = Math.Max(get(Stat.ProjectileNumberToSplit), get(Stat.Of("projectile_number_of_targets_to_split_to")));
        int extra = 0;
        if (get(Stat.ModifiersToProjectileCountDoNotApply) == 0)
        {
            extra = skillExtraProjectiles + get(Stat.NumberOfAdditionalProjectiles)
                + get(attack ? Stat.AttacksNumberOfAdditionalProjectiles : Stat.SpellsNumberOfAdditionalProjectiles)
                + (attack && get(Stat.SkillCanFireWandProjectiles) != 0 && WeaponTypeDamage.FamilyOf(get(Stat.MainHandWeaponType)) == "wand"
                    ? get(Stat.WandAttacksFireAnAdditionalProjectile) : 0)
                + (attack && WeaponIdentity.WieldingClawOrDagger(get)
                    ? get(Stat.AttackSkillAdditionalNumProjectilesWhileWieldingClawsDaggers) : 0)
                + (get(Stat.IsTotem) != 0 ? get(Stat.TotemNumberOfAdditionalProjectiles) : 0)
                + (arrows ? AdditionalArrows(get) : 0);
        }
        // The arrow result already includes generic pierce. A snapshot can contain both that result
        // and the raw inputs, including the two legacy quiver stats.
        bool arrowSkill = arrows && attack && get(Stat.MainHandWeaponType) == WeaponTypeStats.Bow
            && get(Stat.SkillCanFireArrows) != 0;
        int pierce = PierceBudget(get, arrowSkill, skillPierce);
        int chains = Math.Max(get(Stat.NumberOfChains), get(Stat.VirtualNumberOfChainsForProjectiles))
            + get(Stat.NumberOfAdditionalChainsForProjectiles)
            + (attack ? get(Stat.AttacksNumOfAdditionalChains) : get(Stat.NumberOfAdditionalChainsForSpellProjectiles));
        if (arrows) chains += get(Stat.ArrowChainsPlus);
        if (get(Stat.VirtualMaximumFrenzyCharges) is > 0 and var maximumFrenzy
            && get(Stat.CurrentFrenzyCharges) >= maximumFrenzy)
            chains += get(Stat.NumOfAdditionalChainsAtMaxFrenzyCharges);
        int chainMore = get(Stat.SupportChainCountPlusPctFinal);
        bool convertsProjectilesToGroundChains = p.CountConsumer == ProjectileCountConsumer.GroundChains;
        if (chainInputConsumed) chains = 0;
        int ScaledChains(long count) => Game.FinalChainCount(count, chainMore);
        bool forks = get(Stat.ProjectilesFork) != 0 || get(Stat.VirtualProjectilesFork) != 0
            || (attack ? get(Stat.AttackProjectilesFork) != 0 : get(Stat.ProjectilesFromSpellsFork) != 0)
            || arrowSkill && (get(Stat.ArrowsFork) != 0 || get(Stat.VirtualArrowsFork) != 0);
        int forkCount = Math.Max(get(Stat.VirtualNumberOfForksForProjectilesFinal),
            (forks ? 1 : 0) + get(Stat.NumberOfAdditionalForksBase)
                + (attack ? get(Stat.AttackProjectilesForkAdditionalTimes) : 0));
        bool forksApplyToZigZags = get(Stat.KineticBoltForksApplyToZigZags) != 0;
        int theoreticalForks = Math.Max(get(Stat.TheoreticalNumberOfForks), forkCount);
        int zigZags = Math.Max(0, get(Stat.KineticWandBaseNumberOfZigZags) + (forksApplyToZigZags ? theoreticalForks : 0));
        bool vaalLightningArrow = get(Stat.VaalLightningArrowNumberOfRedirects) > 0;
        bool redirectsReplaceContinuations = vaalLightningArrow
            && get(Stat.VaalLightningArrowForkAndChainModifiersApplyToNumberOfRedirects) != 0;
        if (vaalLightningArrow)
            zigZags = Math.Clamp(ActorScale.Saturate((long)get(Stat.VaalLightningArrowNumberOfRedirects)
                + (redirectsReplaceContinuations ? (long)ScaledChains(chains) + Math.Max(0L, (long)theoreticalForks) : 0)), 0, 64);
        bool barbedTips = get(Stat.KeystoneBarbedTips) != 0;
        var modifiers = new ProjectileModifiers
        {
            ExtraProjectiles = extra, Pierce = pierce,
            Fork = forkCount, Chain = chains,
            ForkExtraProjectileChance = Math.Clamp(get(Stat.ChanceToForkExtraProjectilePct), 0, 100),
            TerrainChainChance = (int)Math.Clamp((long)get(Stat.ProjectileChainFromTerrainChancePct)
                + Math.Clamp(eyeChance, 0, 20), 0, 100),
            Split = Math.Max(splitTargets, get(Stat.IntermediaryProjectileNumberOfTargetsToSplitTo)),
            Returns = get(Stat.ProjectilesReturn) != 0 || attack && get(Stat.AttackProjectilesReturn) != 0
                || get(Stat.ProjectileReturnPctChance) >= 100,
            CannotPierce = barbedTips || get(Stat.CannotPierce) != 0 || get(Stat.VirtualProjectilesCannotPierce) != 0
                || !attack && get(Stat.ProjectilesFromSpellsCannotPierce) != 0,
            CannotFork = barbedTips || forksApplyToZigZags || redirectsReplaceContinuations || get(Stat.VirtualProjectilesCannotFork) != 0
                || !attack && get(Stat.ProjectilesFromSpellsCannotFork) != 0,
            CannotChain = barbedTips || redirectsReplaceContinuations || get(Stat.VirtualProjectilesCannotChain) != 0 || !attack && get(Stat.ProjectilesFromSpellsCannotChain) != 0,
            CannotSplit = get(Stat.ProjectilesCannotSplit) != 0,
            CannotReturn = get(Stat.SkillProjectilesCannotReturn) != 0
        };
        // An intrinsic split budget owns this conversion even when the generic stat also enables it.
        if (!intrinsicSplitCount && get(Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting) != 0)
        {
            if (p.CountConsumer == ProjectileCountConsumer.Primary)
            {
                int split = ActorScale.Saturate((long)p.Split + Math.Max(0, extra));
                // Ghostly Artillery uses the same bonus for its cannon row and for each shot's splits.
                if (get(Stat.ModifiersToNumberOfProjectilesInsteadApplyToNumberOfSummonedGhostCannons) != 0)
                    p = p with { Split = split };
                else
                {
                    p = p with { Count = 1, Split = split };
                    modifiers = modifiers with { ExtraProjectiles = 0 };
                }
            }
            // Arrow Nova's payload cannot split, but its landing volley uses the supported skill's split budget.
            else if (p.CountConsumer == ProjectileCountConsumer.Children && p.CannotSplit
                && p.EndEmission is { Child.CannotSplit: false } && !modifiers.CannotSplit)
                modifiers = modifiers with
                {
                    ExtraProjectiles = 0,
                    Split = ActorScale.Saturate((long)modifiers.Split + Math.Max(0, extra)),
                };
            else if (!p.CannotSplit && !modifiers.CannotSplit)
                throw new InvalidOperationException("Unresolved competing projectile count conversions: " + p.Id);
        }
        if (intrinsicSplitCount)
        {
            p = p with { Split = Math.Max(0, ActorScale.Saturate((long)p.Split + extra)) };
            modifiers = modifiers with { ExtraProjectiles = 0, Split = 0 };
        }
        if (get(Stat.ProjectileDistanceOverride) is > 0 and var distance)
        {
            if (p.EndEmission is not null || p.Lobbed)
                throw new InvalidOperationException("Distance override needs an explicit early-end recipe for " + p.Id);
            p = p with { Range = distance };
        }
        // "Projectiles from Supported Skills have X metres maximum Direct Flight": the values are client units (10 per
        // metre), so 48 is 4.8 m. It caps rather than replaces either the baseline or a distance override.
        if (get(Stat.ProjectileMaximumRangeOverride) is > 0 and var maximum)
            p = p with { Range = Math.Min(p.Range, maximum) };
        double chainRangeFactor = Math.Max(0, 1 + get(Stat.ChainingRangePlusPct) / 100d);
        double forkAngleFactor = Math.Max(0, 1 + get(Stat.ForkingAnglePlusPct) / 100d);
        bool stopOnEnemy = get(Stat.ProjectileObjectCollisionBehaviourOnlyExplode) != 0;
        bool splitOnTerrain = get(Stat.ProjectilesCanSplitFromTerrain) != 0;
        bool splitAtEndOfRange = get(Stat.ProjectilesCanSplitAtEndOfRange) != 0;
        ProjectileProfile ContinuationControls(ProjectileProfile target) => target with
        {
            GroundChains = barbedTips ? 0 : target.GroundChains,
            SplitRange = target.SplitRange ?? target.ChainRange,
            ChainRange = target.ChainRange * chainRangeFactor,
            ForkAngleRadians = Math.Min(Math.PI, target.ForkAngleRadians * forkAngleFactor),
            ForkExtraProjectileRoll = target.ForkExtraProjectileChancePercent > 0 ? NativeForkRoll : null,
            CoincidentReturnOffset = NativeCoincidentReturnOffset,
            StopOnEnemy = target.StopOnEnemy || stopOnEnemy,
            Pierce = target.CannotPierce ? 0 : target.Pierce,
            PierceAllAfterFork = !target.CannotPierce && (target.PierceAllAfterFork
                || arrowSkill && get(Stat.ArrowsAlwaysPierceAfterForking) != 0),
            PierceAllAfterChain = !target.CannotPierce && (target.PierceAllAfterChain
                || arrowSkill && (get(Stat.ArrowsAlwaysPierceAfterChaining) != 0
                    || get(Stat.ArrowsAlwaysPierceAfterForking) != 0)),
            PierceAllNearbyDistance = Math.Max(target.PierceAllNearbyDistance, get(Stat.ProjectilesPierceAllNearbyTargets) != 0 ? 35 : 0),
            SplitOnTerrain = target.SplitOnTerrain || splitOnTerrain,
            SplitAtEndOfRange = target.SplitAtEndOfRange || splitAtEndOfRange,
            ReturnChancePercent = Math.Max(target.ReturnChancePercent, Math.Clamp(get(Stat.ProjectileReturnPctChance), 0, 100)),
            PierceAllOnReturn = target.PierceAllOnReturn || get(Stat.ReturningProjectilesAlwaysPierce) != 0,
            ReturnSpeedMultiplier = target.ReturnSpeedMultiplier * Math.Max(.01, 1 + get(Stat.ReturnedProjectileSpeedPlusPct) / 100d)
        };
        ProjectileProfile ResolveStage(ProjectileProfile stage, ProjectileModifiers inputs)
        {
            if (chainInputConsumed || chainMore == 0) return ProjectileParameters.Resolve(stage, inputs);
            if (stage.CountConsumer == ProjectileCountConsumer.GroundChains)
                return ProjectileParameters.Resolve(stage, inputs);
            var resolved = ProjectileParameters.Resolve(stage, inputs);
            return resolved with { Chain = ScaledChains((long)stage.Chain + inputs.Chain) };
        }

        p = ContinuationControls(ResolveStage(p with
        {
            ZigZags = Math.Max(p.ZigZags, zigZags),
            AngleByAimDistanceDegrees = get(Stat.ProjectileRandomAngleBasedOnDistanceToTargetLocationPct),
            AngleVarianceDegrees = get(Stat.ProjectileAngleVariance),
            SpeedVariationPercent = Math.Clamp(get(Stat.ProjectileSpeedVariationPlusPct)
                + get(Stat.ActiveSkillProjectileSpeedPlusPctVariationFinal) / 2, 0, 99)
        }, modifiers));
        // Children receive already resolved continuation grants, never another count expansion.
        if (!chainInputConsumed && convertsProjectilesToGroundChains && p.GroundChains > 0 && chainMore > 0)
            p = p with { GroundChains = (int)(p.GroundChains * (1 + chainMore / 100.0)) };
        if ((p.EndEmission is not null || p.TravelEmission is not null) && modifiers.ExtraProjectiles != 0)
            modifiers = modifiers with { ExtraProjectiles = 0 };
        if (p.EndEmission is { } endEmission)
            p = p with { EndEmission = endEmission with
                { Child = ContinuationControls(ResolveStage(endEmission.Child, modifiers)) } };
        if (p.TravelEmission is { } travelEmission)
            p = p with { TravelEmission = travelEmission with
                { Child = ContinuationControls(ResolveStage(travelEmission.Child, modifiers)) } };
        int locusCount = get(Stat.ModifiersToProjectileCountDoNotApply) == 0
            ? get(Stat.NumberOfProjectilesPlusPctFinalFromLocusMineSupport) : 0;
        int skillCount = get(Stat.ModifiersToProjectileCountDoNotApply) == 0
            ? get(Stat.NumberOfProjectilesPlusPctFinalFromSkill) : 0;
        if (locusCount != 0 || skillCount != 0)
        {
            int ScaleCount(int n) => (int)Math.Clamp(Math.Floor(n * Math.Max(0, 100d + locusCount)
                * Math.Max(0, 100d + skillCount) / 10000d), 1, 256);
            p = p.CountConsumer switch
            {
                ProjectileCountConsumer.Primary when p.Count > 0 => p with { Count = ScaleCount(p.Count) },
                ProjectileCountConsumer.Children when p.EndEmission is { Child.Count: > 0 } e =>
                    p with { EndEmission = e with { Child = e.Child with { Count = ScaleCount(e.Child.Count) } } },
                ProjectileCountConsumer.ContactAreas when p.ContactArea is { Count: > 0 } a =>
                    p with { ContactArea = a with { Count = ScaleCount(a.Count) } },
                _ => p
            };
        }
        if (get(Stat.MaximumNumberOfProjectilesToFireIs1) != 0)
        {
            p = p with { Count = Math.Min(1, p.Count) };
            if (p.CountConsumer == ProjectileCountConsumer.ContactAreas && p.ContactArea is { } area)
                p = p with { ContactArea = area with { Count = Math.Min(1, area.Count) } };
        }
        if (get(Stat.MinimumNumberOfProjectilesToFireIs1) != 0)
            p = p.CountConsumer switch
            {
                ProjectileCountConsumer.Primary => p with { Count = Math.Max(1, p.Count) },
                ProjectileCountConsumer.Children when p.EndEmission is { } e =>
                    p with { EndEmission = e with { Child = e.Child with { Count = Math.Max(1, e.Child.Count) } } },
                ProjectileCountConsumer.ContactAreas when p.ContactArea is { } a =>
                    p with { ContactArea = a with { Count = Math.Max(1, a.Count) } },
                _ => p with { Count = Math.Max(1, p.Count) },
            };
        if (get(Stat.ProjectilesCanShotgun) != 0)
            p = p with { HitRule = new(ProjectileHitScope.Projectile) };
        return p;
    }

    // Native arrow alias 29cb: the generic additions above plus number_of_additional_arrows and the
    // main-hand-accuracy condition. Dash-recently folds onto that plain arrow stat at its accepted-use owner.
    // A profile passes arrows = true only for a bow attack.
    static int AdditionalArrows(Func<uint, int> get)
    {
        int count = get(Stat.NumberOfAdditionalArrows);
        if (get(Stat.MainHandAccuracyRating) >= 3000)
            count += get(Stat.NumberOfAdditionalArrowsWhileMainHandAccuracyIs3000OrMore);
        return count;
    }
}
