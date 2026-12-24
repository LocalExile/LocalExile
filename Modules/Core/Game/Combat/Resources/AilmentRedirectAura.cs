using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// "Enemies inflict Elemental Ailments on you instead of nearby Allies" (Sign of the Sin Eater), worn by a player, their
// Animated Guardian or their Mercenary. The hit still lands on the ally: its damage, stun, bleeding and poison stay there.
public static partial class Game
{
    // BuffTemplates row 287 (ElementalAilmentsOnYouInsteadOfAlliesUnique__1): AuraRadius = 60. BuffDefinitions row 1336
    // (elemental_ailments_go_to_owner) is invisible, so the allies in the radius are shown nothing.
    public const int AilmentRedirectRadius = 60;

    static readonly RuleTable<Item, CachedItemGarb> ItemAilmentRedirects = new();
    static readonly RuleTable<Player, CachedOwnGarb> OwnAilmentRedirectCache = new();

    // Who takes the ailments: the player, or the body of theirs that wears the item.
    readonly record struct AilmentBearer(Player Player, GolemState.Golem? Guardian = null, ActiveCompanion? Companion = null)
    {
        public SpawnedMonster? Body => Guardian?.Monster ?? Companion?.Monster;
    }

    static bool ReadAilmentRedirect(Item item, ModCatalog mods)
    {
        if (item.Mods.Count == 0) return false;
        long modsRevision = mods.Revision;
        if (ItemAilmentRedirects.TryGetValue(item, out var cached) && ReferenceEquals(cached.Mods, mods)
            && cached.ModsRevision == modsRevision)
            return cached.Grants;
        bool grants = ItemModStats.ModifierStatValue(item, mods, Stat.LocalDisplayYouGetElementalAilmentsInsteadOfAllies) > 0;
        ItemAilmentRedirects.AddOrUpdate(item, new CachedItemGarb(mods, modsRevision, grants));
        return grants;
    }

    /// <summary>The wearer within reach of the ally hit at <paramref name="at"/>, never the ally itself. Redirected ailments
    /// do not look for another wearer, so two wearers beside each other take each other's.</summary>
    static AilmentBearer? AilmentBearerLocked(Player player, uint victim, (int X, int Y) at)
    {
        if (InTown(player)) return null;
        if (OwnAilmentBearerLocked(player, victim, at) is { } own) return own;
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersSnapshot)
                if (peer.Id != player.Id && InstancePresence.IsInGame(peer) && ReferenceEquals(peer.Area, player.Area)
                    && OwnAilmentBearerLocked(peer, victim, at, samePlayer: false) is { } ally)
                    return ally;
        return null;
    }

    static bool PlayerCannotBeDamaged(Player owner, bool samePlayer)
    {
        var stats = samePlayer
            ? PlayerStatValues(owner)
            : FrameStatsOf.TryGetValue(owner, out var frame) ? Volatile.Read(ref frame.Graph)?.Values : null;
        return stats is not null && stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0;
    }

    // A wearer nothing can hit takes nothing, so it does not stand in the way of another one.
    static AilmentBearer? OwnAilmentBearerLocked(Player owner, uint victim, (int X, int Y) at, bool samePlayer = true)
    {
        if (owner.Closed || owner.LeavingArea || owner.PlayerLife == 0) return null;
        double now = AreaTime(owner);
        if (owner.Id != victim && !owner.Immune
            && EquippedAllyAuraLocked(owner, OwnAilmentRedirectCache, ReadAilmentRedirect)
            && Dist(at, owner.Walk.Position(now)) <= AilmentRedirectRadius && !InGracePeriod(owner)
            && !PlayerCannotBeDamaged(owner, samePlayer))
            return new(owner);
        if (LiveGuardianWithAuraLocked(owner, ReadAilmentRedirect) is { } guardian && guardian.Id != victim
            && Dist(at, guardian.Monster.Walk.Position(now)) <= AilmentRedirectRadius && !InGracePeriod(owner)
            && !GolemIgnoresDots(guardian) && guardian.Monster.Effects[Stat.BaseCannotBeDamaged] == 0
            && !MinionRecentlySummonedImmune(guardian, now))
            return new(owner, Guardian: guardian);
        if (owner.Companion is { } companion && companion.EntityId != victim && CompanionAliveInArea(owner, companion)
            && companion.Monster.Effects[Stat.LocalDisplayYouGetElementalAilmentsInsteadOfAllies] > 0
            && Dist(at, companion.Monster.Walk.Position(now)) <= AilmentRedirectRadius && !InGracePeriod(owner)
            && !companion.Monster.Invulnerable && companion.Monster.Effects[Stat.BaseCannotBeDamaged] == 0)
            return new(owner, Companion: companion);
        return null;
    }

    /// <summary>Puts the elemental ailments of a hit on an ally onto the wearer, from the wearer's own mitigation, ailment
    /// threshold, avoidance and immunities. The ally's do not count, except that damage it avoided was never dealt.</summary>
    /// <param name="victim">The player hit, or the owner of the minion or Mercenary hit.</param>
    /// <param name="dealt">The rolled hit before the ally's mitigation, its critical multiplier included.</param>
    /// <param name="ailmentBase">What ignite reads: the same hit without the critical multiplier.</param>
    /// <param name="source">Null for an enemy spell with no monster behind it (a shrine's, a strongbox's).</param>
    static void RedirectHitAilmentsLocked(Player victim, AilmentBearer bearer, uint? attacker, SpawnedMonster? source,
        MonsterAttack? attack, DamagePacket dealt, DamagePacket ailmentBase, bool critical, bool area = false,
        bool projectile = false)
    {
        if (ReferenceEquals(bearer.Player, victim))
        {
            AilmentsOnBearerLocked(bearer, attacker, source, attack, dealt, ailmentBase, critical, area, projectile);
            return;
        }
        // Another player's gate is never taken while the hit is being committed (see IncomingImpaleContactLocked). On the
        // wearer's own queue it still lands when the victim leaves. The hit decided who takes it: a step out of the radius
        // before the queue runs does not undo that.
        var where = victim.Area;
        int epoch = bearer.Player.IncomingHitEpoch;
        ProjectilesFor(bearer.Player).Enqueue(() =>
        {
            using (ProjectileMutation(bearer.Player, advance: false))
                if (AilmentBearerCurrent(bearer, where, epoch))
                    AilmentsOnBearerLocked(bearer, attacker, source, attack, dealt, ailmentBase, critical, area, projectile);
            return Task.CompletedTask;
        });
    }

    // What ignite reads of a hit on a minion or Mercenary, with the factors a hit on a player gives it (CommitMonsterHitLocked).
    static DamagePacket RedirectedIgniteBase(Player player, SpawnedMonster source, MonsterAttack attack, DamagePacket landed,
        double criticalFactor, (int X, int Y) at, double now) =>
        landed.Scale(attack.DamagingAilmentFactor * EnemyAuraDotDamageFactorLocked(player, source, at, now)
            * Math.Max(0, 1 + source.Effects[Stat.DeliriumAuraDamageOverTimePlusPctFinal] / 100d) / criticalFactor);

    static bool AilmentBearerCurrent(AilmentBearer bearer, GameArea area, int epoch)
    {
        var (player, guardian, companion) = bearer;
        return CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && player.IncomingHitEpoch == epoch
            && (guardian is null || GolemCurrent(player, guardian) && guardian.Monster is { Dead: false, Life: > 0 })
            && (companion is null || ReferenceEquals(player.Companion, companion) && CompanionAliveInArea(player, companion));
    }

    static void AilmentsOnBearerLocked(AilmentBearer bearer, uint? attacker, SpawnedMonster? source, MonsterAttack? attack,
        DamagePacket dealt, DamagePacket ailmentBase, bool critical, bool area, bool projectile)
    {
        var player = bearer.Player;
        double now = AreaTime(player);
        if (bearer.Body is null && player.Immune || InGracePeriod(player)
            || source is not null && IsMonsterExtinguished(source, now)) return;
        var stats = PlayerStatValues(player);
        if (bearer.Body is null && stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0) return;
        // An enemy in a link's beam inflicts none, whoever was hit and whoever wears the item.
        if (source is not null && MonsterSuppressedByLinkBeamLocked(player, source, stats, now)) return;
        // Counts the whole party's blinds, so it is the same for the ally and the wearer.
        bool cannotIgnite = source is not null && BlindedEnemyModifier(player, source, now,
            Stat.EnemiesBlindedByYouCannotInflictDamagingAilments, reduction: false) != 0;
        var hit = new RedirectedHit(source, dealt,
            Attack: attack is { Spell: false, Secondary: false },
            Spell: attack is null or { Spell: true, Secondary: false },
            Ranged: attack is not null && (attack.Ranged || projectile),
            Projectile: projectile, Area: area, Critical: critical);
        if (bearer.Body is { } body)
            AilmentsOnBearerBodyLocked(bearer, body, attacker ?? 0, attack, hit, ailmentBase, critical, cannotIgnite, stats, now);
        else
            AilmentsOnBearerPlayerLocked(player, attacker, attack, hit, ailmentBase, critical, cannotIgnite, stats, now);
    }

    readonly record struct RedirectedHit(SpawnedMonster? Source, DamagePacket Dealt, bool Attack, bool Spell, bool Ranged,
        bool Projectile, bool Area, bool Critical);

    static void AilmentsOnBearerPlayerLocked(Player player, uint? attacker, MonsterAttack? attack, RedirectedHit hit,
        DamagePacket ailmentBase, bool critical, bool cannotIgnite, IReadOnlyDictionary<uint, int> stats, double now)
    {
        var taken = RedirectedDamageTaken(player, attacker, hit, stats, now);
        if (hit.Source is not { } source || attack is null)
        {
            ApplyPlayerAilmentsLocked(player, ailmentBase, taken, critical, blocked: false, now, stats, settings: default);
            return;
        }
        if (BlockedByCursedEnemyAilmentImmunity(source, stats, now)) return;
        var settings = IncomingHitAilments(player, source, attack, player.PlayerLife, stats, now);
        if (cannotIgnite) settings = settings with { NeverIgnite = true };
        var alternateEffects = IncomingAlternateEffects(player, source, settings, now);
        ApplyPlayerAilmentsLocked(player, ailmentBase, taken, critical, blocked: false, now, stats, settings, attacker,
            redirected: true);
        AlternateAilmentsOnPlayerLocked(player, source, taken, blocked: false, now, stats, settings, critical, hit.Attack,
            alternateEffects);
    }

    // The damage the player would take from this hit. They are not hit: nothing is spent or recorded, and what only a hit
    // rolls (block, spell suppression, damage avoidance, the chances of less area damage) does not apply.
    static DamagePacket RedirectedDamageTaken(Player player, uint? attacker, RedirectedHit hit,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        var mitigated = HitRollsFor(stats).MitigateIncomingHit(PlayerDamageTaken.Shift(hit.Dealt, Get), type =>
            new DamageModel.ResistanceValue(Resistance(player, type), MaxResistance(player, type),
                Penetration: hit.Source is null || PlayerResistanceCannotBePenetrated(stats, type) ? 0
                    : Math.Max(0, MonsterPenetration(hit.Source.Effects, type))), player.IncomingHitRandom);
        var immune = PlayerImmunities(player, stats);
        bool elementalHeals = Get(Stat.BaseElementalDamageHeals) != 0;
        bool ranged = hit.Attack && hit.Ranged;
        var armour = WithRangedHitArmour(IncomingArmourLocked(player, relevant: true, player.RecentEnemyHits.Count(now), stats,
            projectile: ranged, nonPhysicalRelevant: true), stats, ranged);
        long increased = (long)NearbyAllyDamageTaken(player, player.Walk.Position(now), now)
            + (CriticalOnLowLife(player.PlayerLife, player.PlayerMaxLife, stats) ? Get(Stat.DamageTakenPlusPctOnLowLife) : 0)
            + (hit.Attack && Get(Stat.IsIntimidated) != 0 || hit.Spell && Get(Stat.IsUnnerved) != 0 ? HitDebuffTakenPct : 0)
            + (hit.Area ? Get(Stat.AreaDamageTakenFromHitsPlusPct) : 0);
        double hitMore = InfusedChannellingHitFactor(player, now)
            * (hit.Spell ? DamageFactor(Get(Stat.RareMonsterModSpellDamageTakenPlusPctFinal)) : 1)
            * (Get(Stat.KeystoneAbyssSearching) == 0 ? 1 : hit.Critical ? .7 : 1.15);
        if (Get(Stat.DamageTakenPlusPctIfThereAreAtLeast2RareOrUniqueEnemiesNearby) is int crowd and not 0
            && !AtMostOneRareEnemy(player, now))
            hitMore *= DamageFactor(crowd);
        if (hit.Source is { } source)
        {
            increased += DamageTakenFromMonster(source, stats);
            hitMore *= ReservationHitTakenFactor(player, source, now, Get) * RavenousTakenFactor(player, source)
                * FocalPointNearMarkedFactor(player, source, now, Get);
        }
        if (attacker is uint id)
            increased += DamageTakenFromBlindedPct(player, id, stats)
                + (hit.Spell && Blinded(player, id, now) ? Get(Stat.SpellDamageTakenPlusPctFromBlindedEnemies) : 0);
        int elementalTaken = Get(player.RecentEvents.Happened(StatConditions.BeenHit, now)
            ? Stat.ElementalDamageTakenPlusPctIfBeenHitRecently : Stat.ElementalDamageTakenPlusPctIfNotHitRecently);
        int overwhelm = hit.Source?.Effects[Stat.EnemyPhysReductionPctPenaltyVsHit] ?? 0;
        var taken = DamagePacket.Empty;
        foreach (var (type, range) in mitigated.Components)
        {
            if (immune.Contains(type) || elementalHeals && DamageTypes.IsElemental(type)) continue;
            double typedMore = ReservationTypedHitTakenFactor(player, type, now, Get)
                * (type == DamageType.Physical ? MonsterPrideTakenFactorLocked(player, now) : 1);
            int value = FortificationDamageTakenLocked(player, TakenAfterResistance(player, type, (int)Math.Round(range.Min),
                armour.ArmourFor(type), stats, hit.Attack, ranged, hit.Spell,
                ActorScale.Saturate(increased + (DamageTypes.IsElemental(type) ? elementalTaken : 0)), hitMore * typedMore,
                projectile: hit.Projectile, overwhelm: type == DamageType.Physical ? overwhelm : 0), now, stats);
            if (value > 0) taken = taken.Add(type, new(value, value));
        }
        return taken;
    }

    static void AilmentsOnBearerBodyLocked(AilmentBearer bearer, SpawnedMonster body, uint attacker, MonsterAttack? attack,
        RedirectedHit hit, DamagePacket ailmentBase, bool critical, bool cannotIgnite,
        IReadOnlyDictionary<uint, int> ownerStats, double now)
    {
        var (player, guardian, companion) = bearer;
        var effects = body.Effects;
        if (body.Invulnerable || effects[Stat.BaseCannotBeDamaged] != 0
            || guardian is not null && (GolemIgnoresDots(guardian) || MinionRecentlySummonedImmune(guardian, now))) return;
        var random = player.IncomingHitRandom;
        bool suppressedRecently = guardian is not null ? MinionBlockRecent(guardian.SuppressedAt, now)
            : companion is not null && CompanionDefences.TryGetValue(companion, out var defence)
                && defence.Recovery.Recent.Happened(StatConditions.SuppressedSpell, now);
        var taken = RedirectedDamageTaken(bearer, body, attacker, hit, ownerStats, suppressedRecently, now);
        if (hit.Source is not { } source || attack is null)
        {
            // Such a spell carries no ailment chance, so only its cold damage does anything: it always chills.
            body.Ailments.Inflict(taken, critical, AilmentThresholdOf(body), now,
                key => key == Stat.AllDamageCanChill ? effects[Stat.AllDamageTakenCanChill] : 0,
                AllyAilmentDefence(body, suppressedRecently, now), random);
            return;
        }
        if (AllyBlocksElementalAilments(source, effects, suppressed: false, now)) return;
        var settings = MergeMonsterModAilments(attack.Ailments, source);
        if (cannotIgnite) settings = settings with { NeverIgnite = true };
        uint id = guardian?.Id ?? companion!.EntityId;
        if (taken.MinTotal > 0)
        {
            AllyHitAilmentsLocked(player, id, body, source, attack, taken, critical, suppressedRecently, MonsterOnLowLife(body),
                now, guardian);
            if (!attack.Secondary)
                AllyAlternateAilmentsLocked(player, body, settings.SourceStat, taken, critical, now, hit.Spell, suppressedRecently);
        }
        AllyHostileAilmentsLocked(player, guardian, body, attacker, source, ailmentBase.Roll(random), critical, hit.Attack, now,
            settings, damagingAilmentFactor: 1, hitCriticalMultiplier: 1, hit.Spell, attack, suppressedRecently: suppressedRecently,
            igniteOnly: true);
    }

    static DamagePacket RedirectedDamageTaken(AilmentBearer bearer, SpawnedMonster body, uint attacker, RedirectedHit hit,
        IReadOnlyDictionary<uint, int> ownerStats, bool suppressedRecently, double now)
    {
        var (player, guardian, companion) = bearer;
        var effects = body.Effects;
        int Get(uint key) => effects[key];
        var random = player.IncomingHitRandom;
        bool ranged = hit.Attack && hit.Ranged, elementalHeals = Get(Stat.BaseElementalDamageHeals) != 0;
        bool unaffectedByShock = Get(Stat.UnaffectedByShock) != 0
            || guardian is not null && Get(Stat.UnaffectedByShockWhileEsLeeching) != 0 && MinionShieldLeeching(guardian, now);
        double increased = (!unaffectedByShock ? body.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) : 0)
            + body.Ailments.ChillDamageTakenPct(now) + body.Ailments.FrozenDamageTakenPct(now)
            + (double)Get(Stat.DamageTakenPlusPctFromHits) + DamageTakenFromMonster(hit.Source, effects.Stats)
            + (hit.Attack || hit.Spell ? HitDebuffTaken(body, hit.Spell, now) : 0)
            + (MonsterOnFullLife(body) ? Get(Stat.DamageTakenPlusPctOnFullLife) : 0)
            + (MonsterOnLowLife(body) ? Get(Stat.DamageTakenPlusPctOnLowLife) : 0)
            + (hit.Area ? Get(Stat.AreaDamageTakenFromHitsPlusPct) : 0)
            + ((guardian is not null ? guardian.MaximumShield > 0 && guardian.ShieldPool.Full
                : companion!.EnergyShieldFull?.Invoke() == true) ? Get(Stat.DamageTakenPlusPctWhileEsFull) : 0)
            + (companion is not null && hit.Spell && Get(Stat.SpellDamageTakenPlusPctFromBlindedEnemies) is int blinded and not 0
                && Blinded(player, attacker, now) ? blinded : 0);
        bool moving = body.Walk.Moving(now);
        int stationaryElemental = guardian is not null && !moving ? Get(Stat.ElementalDamageTakenPlusPctWhileStationary) : 0;
        double more = (guardian is not null
            ? MinionFortificationHitFactor(player, guardian, now) * CompanionshipDamageTaken(player, guardian, now)
                * LoyalFewDamageTaken(player, ownerStats, now) * MinionSoulEaterDamageTaken(guardian, now)
                * MinionLinkDamageTaken(player, guardian, now) * GolemMeatShieldDamageFactor(guardian)
                * DamageFactor(GolemStat(guardian.Own, Stat.VaalUpgradeMinionDamageTakenPlusPctFinal))
            : CompanionFortificationHitFactorLocked(player, body, now)
                * CompanionLinkDefenceAt(player, companion!, ownerStats, now).DamageTakenFactor)
            * (hit.Spell ? DamageFactor(Get(Stat.RareMonsterModSpellDamageTakenPlusPctFinal)) : 1);
        if (Get(Stat.DamageTakenPlusPctIfNotHitRecentlyFinal) is int first and not 0
            && !(guardian is not null ? MinionItemEvents.TryGetValue(guardian, out var events) && events.Happened(StatConditions.BeenHit, now)
                : CompanionDefences.TryGetValue(companion!, out var history)
                    && history.Recovery.Recent.Happened(StatConditions.BeenHit, now)))
            more *= DamageFactor(first);
        int physicalReduction = Get(Stat.NoPhysicalDamageReduction) != 0 ? 0 : effects.PhysicalReduction - CrushReduction(body, now)
            + (!moving ? Get(Stat.PhysicalDamageReductionRatingPctWhileNotMoving)
                : guardian is not null ? Get(Stat.AdditionalPhysicalDamageReductionPctWhileMoving) : 0);
        int elementalReduction = CompanionElementalReduction(body, now);
        bool blockedRecently = guardian is not null ? MinionBlockRecent(guardian.BlockedAt, now)
            : MinionBlockRecent(companion!.AttackBlockedAt, now) || MinionBlockRecent(companion.SpellBlockedAt, now);
        double? hitArmour = null;
        double Armour() => hitArmour ??= guardian is not null
            ? GolemHitArmour(guardian, now, guardian.Shield, ranged, ranged, roll: true, blockedRecently, suppressedRecently, random)
            : CompanionHitArmour(companion!, CompanionArmourAt(companion!, now, ranged), ranged, now, random);
        var taken = DamagePacket.Empty;
        foreach (var (type, range) in PlayerDamageTaken.Shift(hit.Dealt, Get).Components)
        {
            if (effects.IsImmuneTo(type) || elementalHeals && DamageTypes.IsElemental(type)) continue;
            var resistance = MonsterHitResistance(body, type, default, now) with
            {
                Penetration = hit.Source is null || effects.PreventsPenetration(type) ? 0
                    : Math.Max(0, MonsterPenetration(hit.Source.Effects, type)),
            };
            bool ignoresResistance = type == DamageType.Lightning && Get(Stat.LightningResistanceDoesNotApplyToLightingDamage) != 0;
            double value = ignoresResistance ? range.Min
                : DamageModel.Mitigate(DamagePacket.Of(type, range.Min, range.Min), _ => resistance)[type].Min;
            int share = type == DamageType.Physical ? PlayerHitMitigation.ArmourPercent(type, Get, chaos: false)
                : MinionArmourShare(effects, type, blockedRecently);
            int reduced = PlayerHitMitigation.AfterResistance(type, (int)Math.Clamp(Math.Round(value), 0, int.MaxValue),
                physicalReduction, elementalReduction, share > 0 && value > 0 ? (int)Math.Min(int.MaxValue, Armour()) : 0, share,
                Get(Stat.KeystoneSacredBastion) != 0, hit.Source?.Effects[Stat.EnemyPhysReductionPctPenaltyVsHit] ?? 0);
            double factor = Math.Max(0, 1 + (increased + (DamageTypes.IsElemental(type) ? stationaryElemental : 0)
                    + AllyHitDebuffIncrease(body, type, now)
                    + PlayerDamageTaken.IncreasedPct(type, hit.Attack && !ranged, Get, hit.Spell, hit.Projectile)) / 100d)
                * more * AllyFinalHitFactor(body, type, now);
            int landed = (int)Math.Clamp(Math.Round(((double)reduced + PlayerDamageTaken.Flat(type, hit.Attack, Get)) * factor),
                0, int.MaxValue);
            if (landed > 0) taken = taken.Add(type, new(landed, landed));
        }
        return taken;
    }
}
