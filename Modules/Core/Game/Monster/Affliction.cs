using GameServer.Core.World;

public static partial class Game
{
    const string AfflictionEffect = "Affliction";
    const ushort AfflictionDamageBuff = 2337;
    const ushort AfflictionRecoveryBuff = 2338;
    // MiscAnimated 61/62 draw the 300-unit cast and 100-unit burst. Their ratio gives a 10-cell base burst.
    const int AfflictionExplosionRadius = 10;
    const string AfflictionCastArt = "Metadata/Effects/Spells/curses_02/area/minion_sacrifice_aoe/minion_sacrifice_aoe.ao";
    const string AfflictionExplosionArt = "Metadata/Effects/Spells/curses/minion_sacrifice_explosion/minion_sacrifice_explosion.ao";

    sealed class MinionAffliction(double started, int damagePct, int recoveryPct, int explosionPct)
    {
        public readonly double Started = started;
        public readonly int DamagePct = damagePct;
        public readonly int RecoveryPct = recoveryPct;
        public readonly int ExplosionPct = explosionPct;
        public double Carry;
        public int RecoveryPerMinute;
    }

    sealed class AfflictionRecoveryState
    {
        public int Count;
        public long PerMinute;
    }

    static readonly RuleTable<GolemState.Golem, MinionAffliction> AfflictedMinions = new();
    static readonly RuleTable<Player, AfflictionRecoveryState> AfflictionRecovery = new();

    // A totem casts Affliction only while an eligible allied minion is in the cast area.
    internal static bool AfflictionTargetsMinionLocked(Player player, SupportedGem gem, (int X, int Y) aim, double now)
    {
        int damage = GolemStat(gem.Stats, Stat.MinionSacrificePctMinionLifeToDegen);
        int radius = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        if (damage <= 0 || radius <= 0) return false;
        foreach (var minion in UtilityFighters(player))
        {
            var body = minion.Monster;
            if (!GolemCurrent(player, minion) || !body.AlliedMinion || GolemIgnoresDots(minion)
                || body.Effects[Stat.BaseCannotBeDamaged] != 0 || body.Effects[Stat.CannotBeAfflicted] != 0
                || Dist(body.Walk.Position(now), aim) > radius
                || AfflictedMinions.TryGetValue(minion, out _)) continue;
            return true;
        }
        return false;
    }

    static bool ReleaseAffliction(Player player, SupportedGem gem, (int X, int Y) aim, Func<bool> current)
    {
        using var mutation = ProjectileMutation(player);
        if (!CurrentGameWork || !current() || player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        int damage = GolemStat(gem.Stats, Stat.MinionSacrificePctMinionLifeToDegen);
        int recovery = GolemStat(gem.Stats, Stat.MinionSacrificePctDamageToRegen);
        int explosion = GolemStat(gem.Stats, Stat.MinionSacrificePctMinionLifeExplosion);
        int radius = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        if (damage <= 0 || radius <= 0) return false;

        double now = AreaTime(player);
        QueueUtilityEffect(player, aim, AfflictionCastArt, ArtMs(AfflictionCastArt) / 1000d, "Affliction cast",
            scale: AreaArtScale(radius, AfflictionCastArt));
        foreach (var minion in UtilityFighters(player).ToArray())
        {
            var body = minion.Monster;
            if (!GolemCurrent(player, minion) || !body.AlliedMinion || GolemIgnoresDots(minion)
                || body.Effects[Stat.BaseCannotBeDamaged] != 0 || body.Effects[Stat.CannotBeAfflicted] != 0
                || Dist(body.Walk.Position(now), aim) > radius
                || AfflictedMinions.TryGetValue(minion, out _)) continue;

            AfflictedMinions.Add(minion, new(now, damage, recovery, explosion));
            player.Area.Buffs.Set(minion.Id, new(AfflictionDamageBuff, player.Id));
            if (AfflictionRecovery.GetOrCreateValue(player).Count++ == 0)
                player.Area.Buffs.Set(player.Id, new(AfflictionRecoveryBuff, player.Id));
            MinionInstabilityLocked(player, minion, now);
        }
        return true;
    }

    // Integrate the whole interval, including frames that straddle an increase at an exact second.
    static double AfflictionDamageUnits(double elapsed)
    {
        double whole = Math.Floor(elapsed);
        return whole * (whole + 1) / 2 + (elapsed - whole) * (whole + 1);
    }

    static int AfflictionDamageLocked(Player player, GolemState.Golem minion, double from, double to,
        bool immune, double damageTaken)
    {
        if (!AfflictedMinions.TryGetValue(minion, out var affliction) || to <= affliction.Started) return 0;
        var body = minion.Monster;
        double baseRate = body.MaxLife * (affliction.DamagePct / 100d);
        double elapsed = to - affliction.Started;
        // The debuff's own DPS feeds regeneration even when the recipient mitigates the damage.
        double ratePerSecond = baseRate * (1 + Math.Floor(elapsed)) * affliction.RecoveryPct / 100;
        int recovery = (int)Math.Clamp(ratePerSecond * 60, 0, int.MaxValue);
        if (recovery != affliction.RecoveryPerMinute && AfflictionRecovery.TryGetValue(player, out var total))
        {
            total.PerMinute += (long)recovery - affliction.RecoveryPerMinute;
            affliction.RecoveryPerMinute = recovery;
            AfflictionRecoveryChanged(player);
        }
        if (immune) return 0;
        double since = Math.Max(0, from - affliction.Started);
        double taken = damageTaken * MinionDotTaken(minion, DamageType.Physical, to);
        double damage = affliction.Carry + (AfflictionDamageUnits(elapsed) - AfflictionDamageUnits(since)) * baseRate * taken;
        double whole = Math.Floor(damage);
        affliction.Carry = damage - whole;
        return (int)Math.Min(whole, int.MaxValue);
    }

    static void AfflictionRecoveryChanged(Player player)
    {
        player.Minions.StatRevision++;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static void ClearMinionAfflictionLocked(Player player, GolemState.Golem minion)
    {
        if (!AfflictedMinions.TryGetValue(minion, out var affliction)) return;
        AfflictedMinions.Remove(minion);
        player.Area.Buffs.Clear(minion.Id, AfflictionDamageBuff, player.Id);
        if (!AfflictionRecovery.TryGetValue(player, out var total)) return;
        total.PerMinute -= affliction.RecoveryPerMinute;
        if (--total.Count == 0)
        {
            AfflictionRecovery.Remove(player);
            player.Area.Buffs.Clear(player.Id, AfflictionRecoveryBuff, player.Id);
        }
        if (affliction.RecoveryPerMinute != 0) AfflictionRecoveryChanged(player);
    }

    // These actors leave the ordinary fighter step before it advances their damage-over-time effects.
    static bool AfflictedSpecialMinionSurvives(Player player, GolemState.Golem minion, double now)
    {
        if (!AfflictedMinions.TryGetValue(minion, out _)) return true;
        GolemDotsLocked(player, minion, minion.LastStep, now);
        minion.LastStep = Math.Max(minion.LastStep, now);
        return !minion.Monster.Dead;
    }

    static bool MinionHasOnslaught(Player player, GolemState.Golem minion, IReadOnlyDictionary<uint, int> ownerStats,
        double now, IReadOnlyDictionary<uint, int>? stats = null)
    {
        if (now < minion.OnslaughtUntil || GolemStat(minion.Auras, Stat.CurrentlyHasOnslaught) != 0
            || GolemStat(ownerStats, Stat.MinionsAffectedByAfflictionHaveOnslaught) != 0
                && AfflictedMinions.TryGetValue(minion, out _)
            || MinionAtMaximumEnduranceOnslaught(minion, ownerStats, stats))
            return true;
        if (stats is not null)
            return GolemStat(stats, Stat.BaseShouldHaveOnslaughtFromStat) != 0
                || GolemStat(stats, Stat.GainOnslaughtWhileOnLowLife) != 0
                    && minion.Monster is { } wearer && MonsterOnLowLife(wearer);
        var shield = NecromanticShieldStats(player, ownerStats);
        if (GolemStat(minion.Gear, Stat.BaseShouldHaveOnslaughtFromStat) != 0
            || GolemStat(minion.Own, Stat.BaseShouldHaveOnslaughtFromStat) != 0
            || GolemStat(minion.Auras, Stat.BaseShouldHaveOnslaughtFromStat) != 0
            || GolemStat(minion.InheritedMods.Effects.Stats, Stat.BaseShouldHaveOnslaughtFromStat) != 0
            || (MinionStatBuffSets.TryGetValue(minion, out var statBuffs)
                && GolemStat(statBuffs.Combined, Stat.BaseShouldHaveOnslaughtFromStat) != 0)
            || (shield is not null && GolemStat(shield, Stat.BaseShouldHaveOnslaughtFromStat) != 0))
            return true;
        if ((GolemStat(minion.Gear, Stat.GainOnslaughtWhileYouHaveFortify) != 0
                || shield is not null && GolemStat(shield, Stat.GainOnslaughtWhileYouHaveFortify) != 0)
            && GuardianFortified(player, minion, now))
            return true;
        return (GolemStat(minion.Gear, Stat.GainOnslaughtWhileOnLowLife) != 0
                || shield is not null && GolemStat(shield, Stat.GainOnslaughtWhileOnLowLife) != 0)
            && minion.Monster is { } body && MonsterOnLowLife(body);
    }

    static bool MinionAtMaximumEnduranceOnslaught(GolemState.Golem minion, IReadOnlyDictionary<uint, int> ownerStats,
        IReadOnlyDictionary<uint, int>? stats = null)
    {
        var source = stats ?? minion.Monster?.Effects.Stats;
        if (source is null || GolemStat(source, Stat.GainOnslaughtWhileAtMaximumEnduranceCharges) == 0) return false;
        int maxEndurance = MinionChargeMaximum(minion, ownerStats, source, ChargeType.Endurance);
        return StandardChargesAtMaximum(MinionHeldCharges(minion, ownerStats, source, ChargeType.Endurance),
            maxEndurance, converted: false, ChargeScaling.CountsAsMaximum(ChargeType.Endurance, key => GolemStat(source, key)));
    }

    static void ExplodeAfflictionLocked(Player player, GolemState.Golem minion, int percent, (int X, int Y) at, double now)
    {
        double radius = MinionFireRadius(minion, AfflictionExplosionRadius);
        if (TakeExplosionArt(player, now))
            QueueUtilityEffect(player, at, AfflictionExplosionArt, ArtMs(AfflictionExplosionArt) / 1000d, "Affliction burst",
                scale: AreaArtScale(radius, AfflictionExplosionArt));
        if (percent <= 0) return;
        var body = minion.Monster;
        var effects = body.Effects;
        double basis = body.MaxLife * (percent / 100d) * MindlessAggressionDamage(minion.Player)
            * LoyalFewDamageDealt(player, minion.Player, now)
            * Math.Max(0, 1 + GolemStat(minion.Own, Stat.ActiveSkillMinionDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + GolemStat(minion.Own, Stat.SupportMinionDamagePlusPctFinal) / 100d)
            * Math.Max(0, 1 + effects[Stat.NecromancerMinionDamagePlusPctFinal] / 100d);
        var conversion = DamageStats.Conversion(effects.Stats, Stats, attack: null);
        conversion.AddGain(DamageType.Physical, DamageType.Chaos,
            GolemStat(minion.Player, Stat.MinionsDealPctOfPhysicalDamageAsAdditionalChaosDamage));
        var raw = DamagePacket.Of(DamageType.Physical, basis, basis);
        var support = minion.Own.Select(p => (p.Key, p.Value)).ToArray();
        var damage = PlayerHitDamage.Resolve(raw, stat => effects[stat], conversion, spell: false,
            area: true, secondary: true, supportModifiers: support);
        if (damage.MaxTotal <= 0) return;

        int StatValue(uint stat) => effects[stat];
        var rows = AilmentPanelStats.Compute(new("secondary", false), raw, conversion, StatValue);
        var ignite = WithIgniteSpread(IgniteSettingsFrom(rows, "secondary", StatValue),
            effects.Stats, null, spell: false, "secondary", includeActorBaseArea: true);
        var poison = PoisonSettingsFrom(rows, "secondary", StatValue);
        var penetration = Penetration.Of(effects.Stats, Stats, attack: false);
        int poisonChance = effects[Stat.BaseChanceToPoisonOnHitPct]
            + (damage[DamageType.Chaos].Max > 0 ? effects[Stat.ChaosDamageChanceToPoisonPct] : 0);
        var profile = new MinionHitProfile(ignite, MonsterIgnites.Settings.None, poison, poisonChance,
            effects[Stat.AdditionalPoisonsPlusToApplyVsNonPoisonedEnemies], penetration);
        int effect = SkillsFor(player).EffectRow(AfflictionEffect);
        foreach (var (id, target) in player.Area.MonstersNear(at, radius + 10).ToArray())
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.Asleep
                || Dist(at, target.Walk.Position(now)) > radius + LivingCollision.Size(target)) continue;
            var rng = AreaRng(player);
            var mitigated = MitigateMonsterHit(target, damage, now, penetration,
                cannotPenetrateOrIgnore: effects[Stat.CannotPenetrateOrIgnoreElementalResistances]);
            int hit = MonsterTakesMitigated(target, mitigated, spell: false, now);
            var impale = MinionExplosionImpaleContact(minion, target, damage, now, rng);
            if (hit <= 0 || !CommitMinionFireDamage(player, id, target, hit, at, now, AfflictionEffect, minion,
                impale: impale, breakdown: mitigated, onAccepted: IgniteCorpse)
                || target.Dead || target.Life == 0) continue;
            target.Ailments.Inflict(mitigated, critical: false, AilmentThresholdOf(target), now, stat => MonsterHitAilmentStat(effects, stat),
                stat => target.Effects[stat], rng);
            ApplyMinionAilmentsLocked(player, minion, effect, minion.Own, id, target, critical: false, now, profile);

            // As Minion Instability: before the kill is committed, and only for kill credit when it shattered.
            void IgniteCorpse()
            {
                if (target.Life == 0 && ignite.Max > 0
                    && IgniteOnHitLocked(player, id, target, ignite with { KillCreditOnly = true },
                        critical: false, now, default, out _,
                        playerIgnite: false, ailmentOwned: false, spreadsOnKill: false) is { } packets)
                    foreach (var packet in packets)
                        player.Minions.OutputQueue.Add(new(packet, "Affliction ignite", id, target));
            }
        }
    }
}
