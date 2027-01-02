using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>A fighting minion's target this AI step: the hostile monster and where it stands, whether it is in reach, and
/// the cell the minion walks to so it is.</summary>
public readonly record struct MinionTarget(uint Id, SpawnedMonster Monster, (int X, int Y) At, bool InReach, (int X, int Y) Approach);

public static partial class Game
{
    public const string EinharMonsterType = "Metadata/Monsters/Masters/Einhar";

    static readonly RuleTable<BeastCompanions.ActiveBeast, Dictionary<ushort, int>> BeastRuthlessCounts = new();

    sealed record FriendlyAttackDamage(DamagePacket Raw, MonsterModEffects Mods, byte Level, double Effectiveness);
    static readonly RuleTable<MonsterAttack, FriendlyAttackDamage> FriendlyAttackDamageInputs = new();

    internal static void TrackFriendlyAttackDamage(MonsterAttack attack, DamagePacket raw, MonsterModEffects mods,
        byte level, double effectiveness) =>
        FriendlyAttackDamageInputs.Add(attack, new(raw, mods, level, effectiveness));
    public static void SetInitialAlliedFighterTarget(SpawnedMonster fighter, SpawnedMonster target) =>
        InitialAlliedFighterTargets.AddOrUpdate(fighter, target);

    static readonly RuleTable<SpawnedMonster, SpawnedMonster> InitialAlliedFighterTargets = new();

    // Damage gained during the fight is not in the attack as built (MonsterModEffects.FightDamagePlusPct).
    static DamagePacket FriendlyHitAgainst(SpawnedMonster attacker, MonsterAttack attack, SpawnedMonster target,
        double now, DamageRange addedFire = default, int damageIncrease = 0) =>
        WithFightDamage(attacker, FriendlyBuiltHit(attacker, attack, target, now, addedFire, damageIncrease));

    static DamagePacket FriendlyBuiltHit(SpawnedMonster attacker, MonsterAttack attack, SpawnedMonster target,
        double now, DamageRange addedFire, int damageIncrease)
    {
        var added = PoachersAddedPhysical(target, now);
        bool brined = HasAllyBrine(attacker);
        if (!brined && damageIncrease == 0 && added.IsZero && addedFire.IsZero) return attack.Damage;
        if (!FriendlyAttackDamageInputs.TryGetValue(attack, out var source))
        {
            var fallback = brined ? MonsterModEffects.AddedTo(attack.Damage, BrineAllyStats) : attack.Damage;
            return fallback.Scale(Math.Max(0, 1 + damageIncrease / 100d));
        }
        if (!brined && damageIncrease == 0 && source.Effectiveness == 0) return attack.Damage;
        var raw = source.Raw;
        if (!added.IsZero) raw = raw.Add(DamageType.Physical, added.Scale(source.Effectiveness));
        if (!addedFire.IsZero) raw = raw.Add(DamageType.Fire, addedFire.Scale(source.Effectiveness));
        return (brined ? attacker.Effects : source.Mods).Plus(Stat.DamagePlusPct, damageIncrease).Hit(raw, source.Level, 0, 0, 0, applyConversionScaling: false);
    }

    // Instance companions with their own equipment use the same ally hit path
    // for melee and projectile contacts. Their kit already includes flat damage.
    public const string AllyEquipment = "Game.AllyEquipment";

    /// <summary>Art a minion's melee contact sets off where it lands, by the swing's granted effect row: for a swing
    /// whose hit the client draws as a separate triggered skill (an explosion) rather than through the swing's
    /// own rig. Plain .ao paths only, so no module's code outlives a reload in it.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> MinionContactArt = new();

    /// <summary>A triggered skill a minion's melee contact sets off where it lands, by the swing's granted effect row:
    /// the minion's granted skill id, sent as a triggered instant action (0x80) so the client plays that skill's own
    /// effect. The server's hit stays the swing's; the action only shows it. Takes the place of
    /// <see cref="MinionContactArt"/> for the same swing.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<int, ushort> MinionContactSkill = new();

    // Contact damage can include extra components added after the attack was built.
    // Check the final packet before mitigation, keeping non-damaging hit effects intact.
    static DamagePacket LimitMonsterHitTypes(DamagePacket hit, MonsterAttack attack, MonsterModEffects effects,
        IReadOnlyDictionary<uint, int>? skill = null, bool? offHand = null)
    {
        if (effects.Stats.Count == 0 && skill is not { Count: > 0 }) return hit;
        int Get(uint key) => effects[key] != 0 || (skill?.GetValueOrDefault(key) ?? 0) != 0 ? 1 : 0;
        int excluded = 0;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            if (hit[type].IsZero) continue;
            if (DamageStats.HitProhibited(type, Get, attack.Spell, attack.Secondary)
                || !attack.Spell && !attack.Secondary && offHand is bool off && HandProhibited(type, off))
                excluded |= 1 << (int)type;
        }
        return excluded == 0 ? hit : hit.Select((type, range) => (excluded & (1 << (int)type)) != 0 ? default : range);

        bool HandProhibited(DamageType type, bool off) =>
            Get(off ? Stat.BaseDealNoOffHandDamage : Stat.BaseDealNoMainHandDamage) != 0
            || Get(off ? Stat.DealNoOffHandDamage : Stat.DealNoMainHandDamage) != 0
            || Get(type switch
            {
                DamageType.Physical => off ? Stat.DealNoOffHandPhysicalDamage : Stat.DealNoMainHandPhysicalDamage,
                DamageType.Fire => off ? Stat.DealNoOffHandFireDamage : Stat.DealNoMainHandFireDamage,
                DamageType.Cold => off ? Stat.DealNoOffHandColdDamage : Stat.DealNoMainHandColdDamage,
                DamageType.Lightning => off ? Stat.DealNoOffHandLightningDamage : Stat.DealNoMainHandLightningDamage,
                DamageType.Chaos => off ? Stat.DealNoOffHandChaosDamage : Stat.DealNoMainHandChaosDamage,
                _ => 0u,
            }) != 0;
    }

    static DamagePacket EquippedAllyHit(Player player, SpawnedMonster source, MonsterAttack attack,
        IReadOnlyDictionary<uint, int> gear, DamagePacket hit, SpawnedMonster target, double now, Random random, out bool critical)
    {
        // The equipment is one of the ally's temporary sources; the others (a
        // buff put on it, AreaStatBuffs) add their increases too. Allies hold
        // one or two sources, so this stays a short loop with no allocation.
        int Increased(uint stat)
        {
            int sum = 0;
            foreach (var stats in source.TemporaryStats.Values) sum += stats.GetValueOrDefault(stat);
            return sum;
        }
        int increased = Increased(Stat.DamagePlusPct);
        if (!attack.Secondary)
            increased += Increased(attack.Spell ? Stat.SpellDamagePlusPct
                : attack.Projectile is not null || attack.Ranged ? Stat.ProjectileAttackDamagePlusPct : Stat.MeleeDamagePlusPct);
        if (target.MaxLife > 0 && target.Life >= target.MaxLife)
            increased += Increased(Stat.DamageVsEnemiesOnFullLifePlusPct);
        if (increased != 0) hit = hit.Scale(Math.Max(0, 1 + increased / 100d));
        if (target.Rarity == MonsterRarity.Unique && gear.TryGetValue(Stat.MasterDamagePlusPctFinalVsUniqueMonsters, out int final))
            hit = hit.Scale(Math.Max(0, 1 + final / 100d));
        int extraRolls = source.Effects[Stat.BaseExtraDamageRolls];
        int lightningExtraRolls = source.Effects[Stat.ExtraDamageRollsWithLightningDamage];
        var rolled = extraRolls != 0 || lightningExtraRolls != 0
            ? new HitRollModifiers { DamageExtraRolls = extraRolls, LightningExtraRolls = lightningExtraRolls }.RollBeforeDamageMultiplier(hit, random)
            : hit.Roll(random);
        return MonsterModHit(source, rolled, target.Life, target.MaxLife, random, out critical,
            () => target.Effects.NoExtraCriticalDamage ? 100 : target.Effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct],
            now, cannotCrit: target.Effects.CannotBeCrit || MonsterAttackCannotCrit(player, source, attack),
            baseCritPermyriad: MonsterAttackCriticalBase(player, source, attack, now));
    }

    // A fighting minion reaches a monster's edge: its attack's distance (MaximumAttackDistance, as a monster's reach of the
    // player) plus the target's body.
    static double MinionReach(MonsterAttack a, SpawnedMonster target) => a.Range + Math.Max(0, LivingCollision.Size(target));

    // An instance ally can be escorting a different party member from the
    // one stepping its AI. Do not retain a departed connection in the area.
    static readonly RuleTable<SpawnedMonster, WeakReference<Player>> AllyLeaders = new();

    public static void SetAllyLeader(SpawnedMonster ally, Player leader)
    {
        if (!AllyLeaders.TryGetValue(ally, out var current)) AllyLeaders.Add(ally, new(leader));
        else if (!current.TryGetTarget(out var previous) || previous != leader) current.SetTarget(leader);
    }

    /// <summary>
    /// The monster a fighting minion goes for this AI step: the living hostile one nearest it within its aggro range, of it
    /// and of the player (it does not leave him for a distant pack), one a minion may target (MinionMayTarget: a lurking one is). Null when there is none or the
    /// player is dead; it then follows him. In the area's frame.
    /// </summary>
    public static MinionTarget? MinionTargetLocked(Player player, uint id, SpawnedMonster m, (int X, int Y) at,
        (int X, int Y) playerAt, double now) => MinionTargetLocked(player, id, m, at, playerAt, now, false);

    static MinionTarget? MinionTargetLocked(Player player, uint id, SpawnedMonster m, (int X, int Y) at,
        (int X, int Y) playerAt, double now, bool chooseAkoyaSkill)
    {
        if (m.Attack is not { } a) return null;
        if (m.AlliedFighter && AllyLeaders.TryGetValue(m, out var escort))
        {
            if (!escort.TryGetTarget(out var leader) || leader.Closed || leader.LeavingArea
                || leader.Instance != player.Instance || leader.PlayerLife == 0) return null;
            playerAt = leader.Walk.Position(now);
        }
        else if (player.PlayerLife == 0) return null;
        MinionTarget? best = null;
        var beast = player.Beasts.Active;
        var stats = beast?.Id == id && ReferenceEquals(beast.Monster, m) ? beast.SkillStats : null;
        var (aggressive, defensive) = stats is null ? default : MinionStance(stats, CharacterPlayerStats(player), false, false);
        int range = aggressive ? Math.Max(AggressiveMinionMinimumRange, m.AggroRange) : m.AggroRange;
        int ownerRange = defensive ? Math.Min(DefensiveMinionMaximumRange, range) : range;
        bool useParent = OwnedFighter(player, id) is { } fighter
            && GolemStat(fighter.Own, Stat.MinionTargetingUseParentLocation) != 0;
        var targetOrigin = useParent ? playerAt : at;
        double nearest = double.MaxValue;
        var taunter = MercenaryCryTaunter(m, now);
        if (taunter is not null && (!ValidMinionCombatTarget(player, taunter) || !taunter.CanFight(player)
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(taunter.ObjectId), taunter))) taunter = null;
        double nearestPick = double.MaxValue;
        bool chooseSkill = chooseAkoyaSkill && m.Variety?.Row == AkoyaSpiritVariety && m.Kit.Count > 1;
        MonsterAttack? pickedAttack = null;
        InitialAlliedFighterTargets.TryGetValue(m, out var initial);
        bool TryPickCandidate(uint targetId, SpawnedMonster t)
        {
            if (m.AlliedFighter && m.EncounterObject != 0 && t.EncounterObject != m.EncounterObject) return false;
            if (targetId == id || taunter is not null && t != taunter || !ValidMinionCombatTarget(player, t)
                || !chooseSkill && !MonsterAttackCanReach(t, a)) return false;
            var to = t.Walk.Position(now);
            double d = Dist(to, targetOrigin);
            bool prey = t == taunter || ReferenceEquals(initial, t) && d <= range
                || stats is not null && IsPrey(player, stats, targetId, t, now);
            if (m.AlliedCombatAnchor is { } anchor && Dist(to, anchor.At) > anchor.Radius) return false;
            bool outside = m.AlliedCombatAnchor is null
                && (d > range || !m.TemporarilyAllied && Dist(to, playerAt) > ownerRange);
            if (!prey && (d >= nearestPick || outside)) return false;
            double distance = Dist(to, at);
            MonsterAttack? candidate = null;
            if (chooseSkill && !MonsterFlight.IsMeleeReachable(t))
            {
                // Check the rotation without spending opener state on a candidate we may not pick.
                double gap = Math.Max(0, distance - LivingCollision.Size(t));
                int slot = UtilityAbilitySelector.BestRotation(new(player, id, m, now, gap, CachedAreaLists: true), out _, t);
                if (slot < 0) return false;
                candidate = m.Kit[slot].Attack;
            }
            pickedAttack = candidate;
            nearestPick = d;
            nearest = distance;
            best = new(targetId, t, to, false, default);
            return prey;
        }
        bool foundPrey = false;
        if (taunter is not null)
        {
            if (player.Area.Monsters.TryGetValue(taunter.ObjectId, out var taunterBody)
                && ReferenceEquals(taunterBody, taunter))
                foundPrey = TryPickCandidate(taunter.ObjectId, taunter);
        }
        else
        {
            if (stats is not null && player.Summons.SignalledPrey is { } signalled && now < signalled.Until
                && player.Area.Monsters.TryGetValue(signalled.Id, out var preyMonster)
                && ReferenceEquals(preyMonster, signalled.Monster))
                foundPrey = TryPickCandidate(signalled.Id, preyMonster);
            if (!foundPrey && initial is not null && initial.ObjectId != 0
                && player.Area.Monsters.TryGetValue(initial.ObjectId, out var initialMonster)
                && ReferenceEquals(initialMonster, initial))
                foundPrey = TryPickCandidate(initial.ObjectId, initialMonster);
            if (!foundPrey)
            {
                var queryOrigin = m.AlliedCombatAnchor?.At ?? targetOrigin;
                double queryRadius = (m.AlliedCombatAnchor?.Radius ?? range) + AreaMaxMonsterRadius(player.Area);
                foreach (var (targetId, t) in player.Area.MonstersNear(queryOrigin, queryRadius, now))
                    if (TryPickCandidate(targetId, t)) break;
            }
        }
        if (best is not { } picked) return null;
        if (chooseSkill)
        {
            double rangeToBody = Math.Max(0, nearest - LivingCollision.Size(picked.Monster));
            a = m.Attack = pickedAttack ?? MonsterAbilitySelection.Select(new(player, id, m, now, rangeToBody, CachedAreaLists: true)) ?? a;
        }
        double reach = MinionReach(a, picked.Monster), fraction = nearest > 0 ? Math.Max(0, reach - 1) / nearest : 0;
        var toTarget = picked.At;
        return picked with
        {
            InReach = nearest <= reach,
            Approach = ((int)Math.Round(toTarget.X + (at.X - toTarget.X) * fraction),
                (int)Math.Round(toTarget.Y + (at.Y - toTarget.Y) * fraction)),
        };
    }

    internal static byte[] MinionActionHit(uint attacker, uint target, byte code, byte angle, bool critical = false,
        SpawnedMonster? knockedBack = null)
    {
        ushort flags = MonsterHitFlags(blocked: false, critical);
        byte kind = 0x03;
        ushort speed = 0, distance = 0;
        if (knockedBack is not null)
            ConsumeNativeKnockbackLocked(knockedBack, ref flags, ref kind, ref angle, out speed, out distance);
        return InstanceProtocol.ActionHit(attacker, 0xffff, target, flags: flags, kind: kind,
            code: code, angle: angle, u3c: speed, u3e: distance);
    }

    /// <summary>
    /// A fighting minion's hit at its swing's contact, in the area's frame: both still there and the target in reach,
    /// the minion's accuracy (DefaultMonsterStats at its level) against the target's evasion, the target's block
    /// (Stalwart), then the attack's damage (the minion's own, with the owner's applicable minion modifiers)
    /// mitigated by the target as any hit. It is the minion's hit, not the player's (no hit-recently). Null when it did not
    /// land.
    /// </summary>
    public static (MonsterHit Hit, int Damage, byte HitCode)? MinionHitLocked(Player player, uint id, SpawnedMonster m, MinionTarget target,
        double now, Random random)
    {
        var hit = MinionHitTargetLocked(player, id, m, target.Id, target.Monster, now, random, checkReach: true);
        return hit is { } landed ? (landed.Hit, landed.Damage, landed.HitCode) : null;
    }

    internal readonly record struct MinionContact(MonsterHit Hit, int Damage, byte HitCode, bool Critical, bool KnockedBack,
        StunHit? Stun = null);

    static DamagePacket ColdOnlyMinionHit(DamagePacket rolled)
    {
        var cold = rolled[DamageType.Cold];
        if (cold.IsZero) return DamagePacket.Empty;
        return rolled[DamageType.Physical].IsZero && rolled[DamageType.Fire].IsZero
            && rolled[DamageType.Lightning].IsZero && rolled[DamageType.Chaos].IsZero
            ? rolled : DamagePacket.Of(DamageType.Cold, cold);
    }

    // Melee splash shares a supported ability. Piercing and split shots share a launch snapshot.
    static readonly RuleTable<object, SkillCriticalRoll> BeastChargeUses = new();

    static void RecoverBeastLifeLocked(Player player, BeastCompanions.ActiveBeast beast, long gain)
    {
        var m = beast.Monster;
        uint ceiling = MonsterRecoveryCeiling(m, m.Life, m.MaxLife);
        if (m.Life >= ceiling) return;
        m.Life = (uint)Math.Min(ceiling, m.Life + gain);
        if (m.Life == m.MaxLife && !KeepsMinionLifeLeech(m)) MonsterLifeLeeches.Remove(m);
        player.Minions.OutputQueue.Add(new([], null, beast.Id, m, PlayerMinions.OutputKind.Life));
    }

    static void BeastChargesOnContact(Player player, BeastCompanions.ActiveBeast beast, SpawnedMonster target,
        MonsterModEffects effects, GolemState.Ability ability, object action, bool melee, bool critical,
        Random random, double now)
    {
        bool primary = !BeastChargeUses.TryGetValue(action, out var use);
        if (primary) BeastChargeUses.Add(action, use = new(0));
        var hit = CompanionCharges.ChargeHit(beast.Id, beast.Monster, target, ability.Stats,
            ability.Attack.Spell, melee, critical, primary, use, now);
        ApplyBeastChargeEvent(player, beast, effects, hit, random, now);
        var at = beast.Monster.Walk.Position(now);
        AllyGrantsNearbyChargesLocked(player, beast.Id, effects, at, now, random, kill: false);
        if (target.Life == 0)
        {
            ApplyBeastChargeEvent(player, beast, effects, CompanionCharges.ChargeKill(target, ability.Stats, now), random, now);
            AllyGrantsNearbyChargesLocked(player, beast.Id, effects, at, now, random, kill: true);
            BeastKillBuffs(player, beast, effects, random, now);
        }
    }

    static void ApplyBeastChargeEvent(Player player, BeastCompanions.ActiveBeast beast, MonsterModEffects effects,
        ChargeEvent trigger, Random random, double now)
    {
        foreach (var gain in ChargeGains.Roll(player, trigger, key => effects[key], default, random))
            ApplyBeastChargeGain(player, beast, gain, now);
    }

    static void ApplyBeastChargeGain(Player player, BeastCompanions.ActiveBeast beast, ChargeGains.Gain gain, double now)
    {
        if (gain.Count < 0)
            LoseBeastChargesLocked(player, beast, gain.Type,
                gain.Count == ChargeGains.Gain.All ? int.MaxValue : -gain.Count, now);
        else
            GrantBeastChargeLocked(player, beast, gain.Type, gain.ToMaximum ? int.MaxValue : gain.Count, now);
    }

    internal static MinionContact? MinionHitTargetLocked(Player player, uint id, SpawnedMonster m,
        uint targetId, SpawnedMonster targetMonster, double now, Random random, bool checkReach,
        MonsterAttack? attack = null, int? accuracy = null, GolemState.Ability? beastAttack = null,
        double damageMore = 1, DamageRange addedFire = default, RuthlessUse? ruthless = null, bool projectileContact = false)
    {
        var t = targetMonster;
        if (!CurrentGameWork || (attack ?? m.Attack) is not { } a || m.Dead || !player.Minions.Fights(id) && !m.FightsForPlayers || !player.Area.Monsters.TryGetValue(id, out var self)
            || !ReferenceEquals(self, m) || !ValidMinionCombatTarget(player, t)
            || !player.Area.Monsters.TryGetValue(targetId, out var current) || !ReferenceEquals(current, t)) return null;
        bool melee = MonsterAttackIsMelee(a);
        if (melee && !projectileContact && !MonsterFlight.IsMeleeReachable(t)) return null;
        var at = m.Walk.Position(now);
        var targetAt = t.Walk.Position(now);
        if (m.AlliedCombatAnchor is { } anchor && Dist(targetAt, anchor.At) > anchor.Radius) return null;
        if (checkReach && Dist(at, targetAt) > MinionReach(a, t) + 2) return null;
        bool activeBeast = player.Beasts.Active is { } companion && companion.Id == id && ReferenceEquals(companion.Monster, m);
        // Another contact may have granted a charge after the last companion tick.
        if (activeBeast) RefreshBeastModifiers(player, player.Beasts.Active!, now);
        bool attackHit = !a.Spell && !a.Secondary;
        if (attackHit && t.Effects[Stat.AttacksNeverHitYou] != 0) return null;
        if ((m.TemporarilyAllied || activeBeast) && attackHit && !TargetCannotEvade(t.Effects.Stats)
            && !AttackAccuracyProfile.AlwaysHits(m.Effects.Stats, beastAttack?.Stats)
            && !TauntPreventsAttackEvasion(player, t, now))
        {
            bool usesOwnerAccuracy = activeBeast && PlayerStat(player, Stat.MinionsAccuracyIsEqualToYours) != 0;
            int hitAccuracy = usesOwnerAccuracy ? player.Pools.Accuracy
                : accuracy ?? m.Mods.Effects.Accuracy(Monsters.BaseAccuracy(m.Level) ?? 0);
            int evasion = UnderBlind(player, targetId, EnemyEvasionAt(t, t.Effects, Monsters.BaseEvasion(t.Variety, t.Level) ?? 0, now));
            if (!DamageModel.Hits(MonsterAdditionalEvasion(t, DamageModel.AccuracyHitChance(evasion, hitAccuracy)), random.Next(100))) return null;
        }
        var supportedFromBeast = BeastSupportedAttack(player, id, m, a, now, out var beast);
        var supported = beastAttack ?? supportedFromBeast;
        bool cannotBlockOrSuppress = a.CannotBeBlockedDodgedOrSuppressed
            || TargetStateModifiers.CannotBeBlockedOrSuppressed(t, now, id, m.Effects.Stats, supported?.Stats);
        bool blocked = !a.Secondary && !cannotBlockOrSuppress && MonsterBlocks(t, random, a.Spell, now,
            beast is not null && supported is not null ? beast.Own : supported?.Stats, m.Effects.Stats, projectileContact, id);
        double baseStunSeconds = 0;
        if (supported is not null)
        {
            double hitMore = damageMore * (ruthless?.HitMore ?? 1);
            double ailmentMore = damageMore * (ruthless?.AilmentMore ?? 1);
            if (hitMore != 1 || ailmentMore != 1)
                supported = MinionDamageScale(supported, hitMore, ailmentMore);
            baseStunSeconds = ruthless?.BaseStunSeconds ?? 0;
        }
        MinionHitProfile? profile = null;
        if (supported is not null) MinionHitProfiles.TryGetValue(supported, out profile);
        int allyIncrease = player.Minions.OwnsSpiritChieftain(id, m)
            ? CharacterPlayerStats(player).GetValueOrDefault(Stat.MinionDamagePlusPct) : 0;
        // The conversion belongs to the area, even when another player now drives the ally.
        if (m.TemporarilyAllied && player.Area.Buffs.Get(id, ConversionTrapBuffRow)?.Values is [var increase, ..])
            allyIncrease = unchecked((int)increase);
        TargetStateEffects against = default;
        AllyContact contact = default;
        int frenzy = 0;
        if (supported is not null && beast is not null)
        {
            addedFire = ImmolateAddedFire(player, beast.Own, t, now).Add(addedFire);
            against = MinionContactEffects(player, beast, supported, profile, targetId, t, now, projectileContact);
            frenzy = BeastChargeCount(player, id, m, now, ChargeType.Frenzy);
            if (profile is { CheckContact: true })
            {
                contact = MinionDamageAtContact(player, beast, supported, profile, t, now, frenzy);
                if (contact.ColdAsFire != 0) against = against with { ColdAsExtraFirePct = contact.ColdAsFire };
            }
        }
        DamagePacket offense = supported is not null
            ? MinionHitAgainst(supported, profile, t, now, addedFire, against: against, contact: contact)
            : FriendlyHitAgainst(m, a, t, now, addedFire, allyIncrease);
        if (contact.ChaosMore != 0)
            offense = offense.Select((type, range) => type == DamageType.Chaos ? range.Scale(DamageFactor(contact.ChaosMore)) : range);
        if (t.Rarity == MonsterRarity.Unique && m.Variety?.Id == "Metadata/Monsters/Masters/Einhar")
        {
            int increased = MapModsOf(player)?.Get(Stat.MapEinharDamageVsUniqueMonstersPlusPctFinal) ?? 0;
            if (increased != 0) offense = offense.Scale(Math.Max(0, 1 + increased / 100d));
        }
        // A minion the player summoned takes his minion modifiers; a shrine's ally is not his to scale (GGG: "You are not
        // considered to be summoning them").
        int Flat(string bound) => player.Minions.Owns(id) && Stats.Key($"non_golem_minion_global_{bound}_added_physical_damage") is uint key
            ? player.Golems.OwnerStats.GetValueOrDefault(key) : 0;
        if (supported is null && Flat("maximum") > 0) offense = offense.Add(GameServer.Core.World.DamageType.Physical,
            new GameServer.Core.World.DamageRange(Flat("minimum"), Flat("maximum")).Scale(Math.Max(0, 1 + (
                (double)m.Mods.Effects[Stat.DamagePlusPct] + m.Effects[MonsterModEffects.FightDamagePlusPct] +
                    allyIncrease)
                / 100.0)));
        bool critical = false, controlledBlaze = false;
        int recentIgnites = 0;
        double ailmentFactor = 1;
        var effects = m.Effects;
        if (supported is not null && beast is not null)
        {
            int bloodlust = GolemStat(beast.Own, Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies);
            if (MonsterAttackIsMelee(a) && bloodlust != 0 && t.Bleeds.IgnitedAt(now))
                offense = offense.ScalePhysicalOrigin(Math.Max(0, 1 + bloodlust / 100d));
            ailmentFactor = MinionTacticsDamage(player, beast, id, t, now);
            controlledBlaze = beast.Own.ContainsKey(Stat.SupportRecentIgnitesDamagePerRecentIgnitePlusPctFinal)
                && !a.Spell && !a.Secondary && MinionMelee(player, supported);
            recentIgnites = controlledBlaze ? RecentMinionSkillIgnites(beast, supported.Effect, now) : 0;
            if (controlledBlaze) ailmentFactor *= ControlledBlazeDamageFactor(beast.Own, recentIgnites);
            int powerCharges = BeastChargeCount(player, id, m, now, ChargeType.Power);
            double conditional = ConditionalSupportMore(beast.Own, attack: !a.Spell,
                chilled: t.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0,
                lowLife: MonsterOnLowLife(t), fullLife: MonsterOnFullLife(m), lifetap: false,
                poisonStacks: t.Poisons.Stacks(now), powerCharges: powerCharges, enduranceCharges: BeastChargeCount(player, id, m, now, ChargeType.Endurance));
            int roll = supported.RepeatCriticalRoll ?? random.Next(10_000);
            critical = CanCritTarget(t, effects.Stats, now) && !GolemCannotCrit(supported, m.Mods)
                && (effects[Stat.AlwaysCrit] != 0 || AlwaysCritShockedTarget(t, effects.Stats, supported.Stats, now)
                    || roll < GolemCriticalChanceCore(supported, m.Mods,
                        ActorScale.Saturate(against.CritChanceIncreased
                            + IcicleMineCriticalChance(t, now) + GolemStat(beast.Utility, Stat.CriticalStrikeChancePlusPct)),
                        ActorScale.Saturate(against.BaseCritPermyriad + HitCurseStat(t, Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, now)),
                        against.CritChanceMoreFactor) + BrittleCriticalChance(t, now));
            double crit = 1;
            if (critical && !t.Effects.NoExtraCriticalDamage)
            {
                double criticalBonus = .3
                    + ((double)against.CritMultiplierPlus + effects[Stat.BaseCriticalStrikeMultiplierPlus] + effects[Stat.Of("critical_strike_multiplier_+")]
                        + GolemStat(beast.Utility, Stat.BaseCriticalStrikeMultiplierPlus)
                        + HitCurseStat(t, Stat.EnemyAdditionalCriticalStrikeMultiplierAgainstSelf, now)) / 100d;
                if (criticalBonus > 0)
                    criticalBonus *= 1 - Math.Clamp(t.Effects[Stat.BaseSelfCriticalStrikeMultiplierMinusPct], 0, 100) / 100d;
                crit = 1 + criticalBonus;
            }
            if (profile is { CheckContact: true }) conditional *= contact.HitMore;
            offense = offense.Scale(ailmentFactor * conditional * Math.Max(0, crit));
        }
        if (m.BlightTowerDamageMore is double towerMore)
        {
            if (t.Effects[Stat.IsBlightChaosMonster] > 0) towerMore *= 0.01;
            if (towerMore != 1) offense = offense.Scale(towerMore);
        }
        DamagePacket rolled;
        if (beast is not null && supported is not null)
        {
            int extraDouble = ActorScale.Saturate((long)HighImpactDoubleDamage(t, now) + supported.RepeatDoubleDamageChance
                + MinionDoubleDamageChanceLocked(player, beast, MonsterOnFullLife(m), now)
                + against.DoubleDamageChance);
            rolled = GolemRollHit(offense, effects, a.Spell, random, MonsterOnFullLife(m), false, extraDouble,
                skill: supported.Stats, critical: critical, area: supported.Radius > 0 || profile is { AreaSkill: true },
                elementalSkill: profile is { ElementalSkill: true });
        }
        else
        {
            int extraRolls = effects[Stat.BaseExtraDamageRolls];
            int lightningExtraRolls = effects[Stat.ExtraDamageRollsWithLightningDamage];
            rolled = m.AlliedFighter && m.TemporaryStats.TryGetValue(AllyEquipment, out var gear)
                ? EquippedAllyHit(player, m, a, gear, offense, t, now, random, out critical)
                : extraRolls != 0 || lightningExtraRolls != 0
                    ? new HitRollModifiers { DamageExtraRolls = extraRolls, LightningExtraRolls = lightningExtraRolls }.RollBeforeDamageMultiplier(offense, random)
                    : offense.Roll(random);
            rolled = new HitRollModifiers().Against(t, now).ApplyDamageMultiplier(rolled, random);
        }
        if (!blocked && !a.Spell && !a.Secondary)
            TryConsumeHallowingFlameLocked(player, t, ref rolled, now, isMinion: true);
        var ownerStats = beast is not null || player.Minions.Owns(id, m) ? CharacterPlayerStats(player) : null;
        bool coldOnly = ownerStats is not null && ownerStats.GetValueOrDefault(Stat.MinionDealNoNonColdDamage) != 0;
        if (coldOnly) rolled = ColdOnlyMinionHit(rolled);
        rolled = LimitMonsterHitTypes(rolled, a, effects, supported?.Stats);
        int ensnaredTaken = projectileContact && !a.Spell && !a.Secondary ? EnsnaredProjectileAttackTaken(t, now) : 0;
        DamagePacket mitigated;
        HitTakenRules takenRules;
        int damage;
        if (beast is not null && supported is not null)
        {
            (damage, _, mitigated, takenRules) = ResolveMinionDamage(beast, supported, profile, beast.Own, beast.Player,
                t, now, rolled, critical, cannotBlockOrSuppress, against, ensnaredTaken, random);
        }
        else
        {
            int chance = supported?.Stats.GetValueOrDefault(Stat.TreatEnemyResistancesAsNegatedOnElementalDamageHitPctChance) ?? 0;
            bool invert = chance > 0 && rolled.Components.Any(component =>
                    DamageTypes.IsElemental(component.Type) && component.Range.Max > 0)
                && RandomRolls.Chance(chance, 100, random);
            mitigated = MitigateMonsterHit(t, rolled, now, profile?.Penetration ?? default,
                cannotPenetrateOrIgnore: m.Mods.Effects[Stat.CannotPenetrateOrIgnoreElementalResistances], random: random,
                invertElemental: invert);
            bool ignorePhysical = MinionIgnoresPhysicalReduction(mitigated, m.Effects, t, now, random, supported?.Stats, ownerStats);
            damage = MonsterTakesMitigatedCore(t, mitigated, a.Spell, now, ensnaredTaken, ignorePhysical, random,
                cannotSuppress: cannotBlockOrSuppress || m.Effects[Stat.YourSpellsCannotBeSuppressed] != 0
                    || (supported?.Stats.GetValueOrDefault(Stat.YourSpellsCannotBeSuppressed) ?? 0) != 0);
            takenRules = new(ensnaredTaken, 0, ignorePhysical);
        }
        double physShare = rolled[DamageType.Physical].Min / Math.Max(1, rolled.MinTotal);
        double stunning = a.Secondary || a.CannotStun || effects[Stat.CannotStun] != 0
            || critical && mitigated[DamageType.Cold].Min > 0
            ? 0 : HitReaction.StunningDamage(damage, physShare, melee);
        int thresholdReduction = ActorScale.Saturate((long)effects[Stat.BaseStunThresholdReductionPlusPct]
            + (supported?.Stats.GetValueOrDefault(Stat.BaseStunThresholdReductionPlusPct) ?? 0));
        var stun = new StunHit(stunning, thresholdReduction,
            effects[Stat.BaseStunDurationPlusPct], Melee: melee, BaseSeconds: baseStunSeconds)
        {
            MonsterAttacker = true,
            HasEnergyShield = MonsterEnergyShieldOf(t).Current > 0,
        };
        if (beast is not null && supported is not null)
            stun = AllyStunModifiers(stun, effects, supported.Stats, MonsterLifeIsFull(t, t.Life), critical);
        stun = stun with { ThresholdReductionPct =
            ActorScale.Saturate((long)stun.ThresholdReductionPct + a.StunThresholdReductionPct) };
        if (blocked)
        {
            TryBlockedMonsterFlinchLocked(player, targetId, t, stun, now, random);
            if (MonsterBlockedDamagePct(t) == 0) return null;
        }
        var cull = supported is null ? default : Cull.Of(effects.Stats, supported.Stats, critical, a.Spell);
        cull = cull with
        {
            Threshold = Math.Max(cull.Threshold, MinionCullLocked(player, null, at, now).Threshold),
            RecoverLifePct = 0,
            CannotKill = cull.CannotKill || player.Minions.Owns(id, m)
                && MinionIgniteKillRule(PlayerStatValues(player), t, now).CannotKill,
        };
        int chaosDamage = MonsterHitChaosDamage(t, mitigated, a.Spell, now, damage, takenRules);
        int blockedPct = blocked ? MonsterBlockedDamagePct(t) : 0;
        if (blockedPct > 0)
        {
            ApplyMonsterBlockedDamageLocked(player, t, blockedPct, damage, chaosDamage, now, allyAt: at, cannotKill: cull.PreventsKill(t, now), byMinion: true);
            return null;
        }
        ImpaleContact? impale = supported is not null
            ? MinionImpaleContact(t, supported, effects.Stats, null, rolled, critical, melee, now, random)
            : t.Impale.Stacks > 0 ? new(0, now, default, random) : null;
        bool feedingFrenzy = supported is not null && beast is not null && damage > 0 && !t.Invulnerable
            && GolemStat(beast.Own, Stat.MinionGrantPuppetMasterBuffToParentOnHitPct) > 0;
        bool leeches = damage > 0 && m.BlightTowerDamageMore is not null && m.Life < m.MaxLife
            && effects[Stat.LifeLeechFromAnyDamagePermyriad] > 0 && !t.Invulnerable && !t.EntranceGrace
            && t.Effects[Stat.CannotHaveLifeLeechedFrom] == 0 && t.Effects[Stat.MapMonstersCannotBeLeechedFrom] == 0;
        uint lifeBefore = t.Life;
        bool targetWasFullLife = MonsterLifeIsFull(t, lifeBefore);
        var ailmentHit = supported is not null && beast is not null
            ? MinionAilmentConditions(player, t, now, !a.Spell && !a.Secondary, a.Spell, critical, targetWasFullLife, chaosDamage,
                key => ActorScale.Saturate((long)effects[key] + GolemStat(supported.Stats, key)))
            : m.TemporarilyAllied
                ? MinionAilmentConditions(player, t, now, !a.Spell && !a.Secondary, a.Spell && !a.Secondary,
                    critical, targetWasFullLife, chaosDamage, key => ActorScale.Saturate((long)effects[key]
                        + (a.Ailments.SourceStats?.Invoke(key) ?? 0)))
                : default;
        var curseStats = beast is not null && !a.Spell && !a.Secondary && damage > 0 && t.HasCurses
            ? t.Curses.StatsAt(now) : null;
        bool canRecover = beast is not null && supported is not null && damage > 0 && m.Life < m.MaxLife;
        double beastLeech = canRecover && !Enervated(m, now)
            && effects[Stat.KeystoneGhostReaver] == 0 && effects[Stat.LeechEnergyShieldInsteadOfLife] == 0
            && t.Effects[Stat.CannotHaveLifeLeechedFrom] == 0 && t.Effects[Stat.MapMonstersCannotBeLeechedFrom] == 0
            && (effects[Stat.CannotLeechWhenOnLowLife] == 0 || !MonsterOnLowLife(m))
            ? MinionHitLeech(profile?.Recovery, t, now, mitigated, damage, critical,
                curseStats?.GetValueOrDefault(Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad) ?? 0).Life
                * LeechFactor(t.Effects[Stat.ResistLifeLeechPct])
            : 0;
        uint shieldBefore = feedingFrenzy || leeches ? MonsterEnergyShieldOf(t).Current : 0;
        if (ApplyMonsterHitCoreLocked(player, t, damage, rampageSource: null, playerStats: null, allyAt: at,
            cull: cull, cullPlayer: null, chaosDamage: chaosDamage, impale: impale,
            critical: critical, breakdown: mitigated, playerSource: m.BlightTowerDamageMore is null) is not { } hit) return null;
        if (canRecover && beast is not null)
        {
            long gain = LifeRecovery.NonLeechBlocked(key => effects[key]) ? 0
                : MinionLifeOnHit(player, beast, profile?.Recovery, targetId, t, now,
                    curseStats?.GetValueOrDefault(Stat.LifeGrantedWhenHitByAttacks) ?? 0);
            if (hit.Life == 0 && t.Hostile && !LifeRecovery.NonLeechBlocked(key => effects[key]))
            {
                var curse = t.CurseStatsAtDeath ?? t.ExistingCurses?.StatsAt(now);
                gain += Math.Max(0, curse?.GetValueOrDefault(Stat.LifeGrantedWhenKilled) ?? 0);
                gain += MinionLifeOnKill(player, beast, t, now);
            }
            if ((gain > 0 || beastLeech > 0) && player.Beasts.Active is { } recipient && recipient.Id == id
                && ReferenceEquals(recipient.Monster, m) && HasSourceValidBeastMinion(player))
            {
                if (gain > 0) RecoverBeastLifeLocked(player, recipient, gain);
                // BeastSupportedAttack rebuilds its combat inputs on every hit. Keep recovery on the persistent body.
                if (beastLeech > 0 && m.Life < m.MaxLife)
                {
                    double common = effects[Stat.LeechIsInstant] != 0 ? 100 : effects[Stat.LeechPctIsInstant];
                    double power = (double)(profile?.Recovery?.InstantLeechPerEnemyPower ?? 0) * WarcryPower(t.Rarity);
                    double pct = InstantMinionLifeLeech(effects, profile?.Recovery, critical, melee, false, false, common, power);
                    double instant = GrantMonsterLifeLeech(m, now, beastLeech, pct);
                    if (instant > 0 && effects[Stat.KeystoneStrengthOfBlood] == 0
                        && m.Life < MonsterRecoveryCeiling(m, m.Life, m.MaxLife))
                    {
                        double total = RecoveryPool.SnapWholePoint(m.Regen + instant);
                        long whole = (long)total;
                        m.Regen = total - whole;
                        if (whole > 0) RecoverBeastLifeLocked(player, recipient, whole);
                        if (m.Life >= MonsterRecoveryCeiling(m, m.Life, m.MaxLife)) m.Regen = 0;
                    }
                }
            }
        }
        if (leeches)
        {
            long dealt = Math.Max(0, (long)lifeBefore - t.Life)
                + Math.Max(0, (long)shieldBefore - MonsterEnergyShieldOf(t).Current);
            LeechFromMonsterHit(m, now, Math.Min(damage, dealt), resistance: t.Effects[Stat.ResistLifeLeechPct]);
        }
        if (!t.Dead && t.Life > 0 && effects[Stat.MaledictionOnHit] > 0)
            ApplyMinionMalediction(t, now);
        HitLandedLocked(player, t, critical, a.Spell, supported?.Stats, CombatActors.Minion, at: now, damage: mitigated,
            monsterId: targetId, enemyWasFullLife: targetWasFullLife);
        bool knockedBack = false;
        if (supported is not null && beast is not null)
        {
            if (!t.Invulnerable && player.Beasts.Active is { } sourceBeast
                && sourceBeast.Id == id && ReferenceEquals(sourceBeast.Monster, m))
                BeastChargesOnContact(player, sourceBeast, t, effects, supported,
                    projectileContact ? a : beastAttack ?? supported, melee, critical, random, now);
            if (player.Beasts.Active is { } active && active.Id == id && ReferenceEquals(active.Monster, m))
            {
                // Only a successful stun grants charges. A support on the summon may already be
                // in the body stats, so use the source gem only for missing support values.
                var summon = melee ? SupportedSkill(player, active.SourceSkill).Stats : null;
                int Skill(uint key)
                {
                    if (summon is not null && effects[key] == 0
                        && key is Stat.GainEnduranceChargeOnMeleeStun or Stat.GainEnduranceChargeOnMeleeStunPct)
                        return GolemStat(summon, key);
                    return GolemStat(supported.Stats, key);
                }
                int gain = stun.LifeGainedOnStun;
                stun = stun with { OnStun = () =>
                {
                    if (!ReferenceEquals(player.Beasts.Active, active) || m.Dead || m.Life == 0) return;
                    ApplyBeastChargeEvent(player, active, effects, new ChargeEvent.Stun(melee, Skill), random, now);
                    if (gain > 0 && HasSourceValidBeastMinion(player) && !LifeRecovery.NonLeechBlocked(key => m.Effects[key]))
                        RecoverBeastLifeLocked(player, active, gain);
                } };
            }
            PhantasmsOnHitLocked(player, t, beast.Source, now, random, beast);
            if (feedingFrenzy && (t.Life < lifeBefore || shieldBefore > 0 && MonsterEnergyShieldOf(t).Current < shieldBefore))
                FeedingFrenzyOnHitLocked(player, beast, now);
            if (!t.Dead)
            {
                int attackKnockback = a.Spell || a.Secondary ? 0 : GolemStat(beast.Player, Stat.MinionAttackHitsKnockbackChancePct);
                if (damage > 0 && (long)effects[KnockbackChanceStat] + GolemStat(supported.Stats, KnockbackChanceStat) + attackKnockback > 0)
                    knockedBack = KnockbackOnHitLocked(player, t, effects.Stats, supported.Stats, now, random,
                        origin: at, attackerSize: LivingCollision.Size(m), extraChance: attackKnockback);
                int Raw(uint stat) => effects[stat] + GolemStat(supported.Stats, stat);
                int Get(uint stat) => ailmentHit.Adjust(stat, PanelStats.Of(stat, Raw));
                if (damage > 0)
                {
                    MinionExposureOnHitLocked(beast.Own, t, mitigated, now, random);
                    ExposureOnHitLocked(t, Get, mitigated, now, random, null, recordPlayerEvent: false);
                }
                double ailmentArea = Raw(Stat.ElementalStatusEffectAuraRadius) > 0
                    ? SkillArea.Modifier(Raw, a.Spell) : 1;
                int blindChilled = Get(Stat.BlindChilledEnemiesOnHitPct);
                if (blindChilled != 0 && t.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) <= 0) blindChilled = 0;
                t.Ailments.Inflict(mitigated, critical, AilmentThresholdOf(t), now, Get, stat => t.Effects[stat], random, ailmentArea);
                if (damage > 0 && mitigated.MinTotal > 0)
                    AlternateAilmentsOnHitLocked(t, mitigated.Scale(damage / mitigated.MinTotal), critical, now,
                        Get, random, attack: !a.Spell && !a.Secondary, source: id);
                HitDebuffsOnHitLocked(t, Get, a.Spell, critical, now, random,
                    targetWasFullLife, minionAttack: !a.Spell && !a.Secondary);
                WitherOnHitLocked(t, Get, now, random, id);
                var blind = BlindHitInput.Capture(Get);
                if (blindChilled != 0) blind = blind with { GlobalChance = ActorScale.Saturate((long)blind.GlobalChance + blindChilled) };
                InflictMonsterBlind(player, targetId, t, now, blind, a.Spell, critical, random, ownerStats: null);
                if (!coldOnly)
                {
                    MinionAilmentsLocked(player, beast, supported, beast.Own, targetId, t, critical, now, ailmentFactor,
                        controlledBlaze, recentIgnites, ailmentHit, against, profile is { CheckContact: true } ? contact : null);
                    ApplyMinionDecayLocked(player, beast, supported, targetId, t, now, beastCompanion: true);
                }
                if (damage > 0)
                {
                    int flee = Get(Stat.GlobalHitCausesMonsterFleePct);
                    if (!a.Spell) flee += Get(Stat.MainHandHitCausesMonsterFleePct);
                    TryFleeFromHitLocked(player, t, at, flee, now);
                }
            }
        }
        else if (m.TemporarilyAllied && !t.Dead && damage > 0)
        {
            // Conversion changes allegiance, but the ally still uses its own skill and monster modifiers.
            var settings = MergeMonsterModAilments(a.Ailments, m);
            Func<uint, int> sourceStat = settings.SourceStat;
            int Get(uint key) => ailmentHit.Adjust(key, key switch
            {
                Stat.ChanceToFreezePct => settings.FreezeChance,
                Stat.ChanceToShockPct => settings.ShockChance,
                Stat.NeverFreeze when settings.NeverFreeze => 1,
                Stat.NeverChill when settings.NeverChill => 1,
                Stat.NeverShock when settings.NeverShock => 1,
                Stat.AllDamageCanFreeze when settings.AllDamageCanFreeze => 1,
                Stat.AllDamageCanChill when settings.AllDamageCanChill => 1,
                Stat.AllDamageCanShock when settings.AllDamageCanShock => 1,
                Stat.PhysicalDamageCanChill when settings.PhysicalDamageCanChill => 1,
                _ => PanelStats.Of(key, sourceStat),
            });
            int ContactStat(uint key)
            {
                int native = key switch
                {
                    Stat.MaimOnHitPct => a.MaimChance,
                    Stat.GlobalChanceToBlindOnHitPct => a.BlindChance,
                    Stat.BaseInflictFireExposureOnHitPctChance => a.FireExposureChance,
                    _ => 0,
                };
                // Some monster kits store the same skill chance on both the action and its stat reader.
                return ailmentHit.Adjust(key, native != 0 && (settings.SourceStats?.Invoke(key) ?? 0) == 0
                    ? ActorScale.Saturate((long)sourceStat(key) + native) : sourceStat(key));
            }
            ExposureOnHitLocked(t, ContactStat, mitigated, now, random, null, recordPlayerEvent: false);
            AllyHitDebuffsLocked(player, targetId, t, a, critical, targetWasFullLife, now, ContactStat, random, id);
            t.Ailments.Inflict(mitigated, critical, AilmentThresholdOf(t), now, Get, stat => t.Effects[stat], random);
            AlternateAilmentsOnHitLocked(t, mitigated, critical, now, Get, random, attack: !a.Spell && !a.Secondary, source: id);
        }
        return new(hit, damage, HitCode(mitigated), critical, knockedBack, stun);
    }

    static PlayerMinions.MeleeSequence? BeastMeleeSequence(Player player, uint id, SpawnedMonster minion,
        MonsterAttack attack, double startsAt)
    {
        if (attack.Spell || attack.Ranged || attack.Projectile is not null || attack.Effect is not int effect
            || player.Beasts.Active is not { } beast || beast.Id != id || !ReferenceEquals(beast.Monster, minion)
            || !SkillsFor(player).IsMelee(effect)) return null;
        int Get(uint stat) => beast.SkillStats.GetValueOrDefault(stat);
        int repeats = Math.Clamp(Get(Stat.BaseMeleeAttackRepeatCount), 0, 3);
        if (repeats > 0 && (Get(Stat.DisableAttackRepeats) != 0 || Get(Stat.DisableSkillRepeats) != 0
            || !MinionSupportMatches(effect, "SupportMultistrike"))) repeats = 0;
        var ruthless = Get(Stat.SupportRuthlessBigHitMaxCount) > 0 && MinionSupportMatches(effect, "SupportRuthless")
            ? CaptureRuthlessUse(BeastRuthlessCounts.GetValue(beast, _ => []), attack.SkillId, Get) : RuthlessUse.None;
        if (repeats == 0 && ruthless == RuthlessUse.None) return null;
        double buffed = MonsterBuffedSkillSeconds(minion, attack, attack.Seconds);
        double seconds = repeats == 0 ? buffed : Math.Max(.1, buffed /
            Math.Max(.01, 1 + Get(Stat.SupportMultipleAttacksMeleeAttackSpeedPlusPctFinal) / 100d));
        return new(attack, startsAt, seconds, 0, repeats)
        {
            Ruthless = ruthless == RuthlessUse.None ? null : (ruthless.HitMore, ruthless.AilmentMore, ruthless.BaseStunSeconds),
        };
    }

    static void ReserveBeastMeleeRepeat(Player player, PlayerMinions.Attack previous, MonsterAttack attack,
        (int X, int Y) at, double now)
    {
        if (previous.Repeats is not { Remaining: > 0 } repeats || player.PlayerLife == 0
            || player.Beasts.Active is not { } beast || !ReferenceEquals(beast.Monster, previous.Monster)
            || !player.Minions.Owns(previous.Id, previous.Monster) || previous.Monster.Dead
            || !BeastSourceGenerationCurrentLocked(player, beast.Source)) return;
        var next = player.Area.MonstersNear(at, attack.Range)
            .Where(entry => ValidMinionCombatTarget(player, entry.Value) && MonsterFlight.IsMeleeReachable(entry.Value)
                && Dist(at, entry.Value.Walk.Position(now)) <= MinionReach(attack, entry.Value) + 2)
            .OrderBy(entry => entry.Key == previous.TargetId ? 0 : 1)
            .ThenBy(entry => Dist(at, entry.Value.Walk.Position(now))).FirstOrDefault();
        if (next.Value is not { } target) return;
        double start = Math.Max(now, repeats.StartsAt + repeats.Seconds);
        previous.Monster.BusyUntil = start + repeats.Seconds;
        player.Minions.Attacks[previous.Id] = new(previous.Id, previous.Monster, at, next.Key, target,
            target.Walk.Position(now), start + repeats.Seconds * (attack.Release?.Fraction ?? .5))
        {
            Repeats = repeats with { StartsAt = start, Index = repeats.Index + 1, Remaining = repeats.Remaining - 1 },
        };
    }

    // A fighting minion attacks its target: its skill aimed at it (0x1ab with the target's id, as a monster's swing at the
    // player), and at the contact point (half the attack time) the hit lands (MinionHitTargetLocked): 0x1af from the minion, then
    // the target's hit and death as for the player's hits. Its kills give the player their experience, items and quest
    // progress, but are not his for his on-kill effects.
    static void StartMinionSwing(Player player,
        PlayerMinions.Attack attack)
    {
        var updates = AreaUpdateContext.Value;
        if (!CurrentGameWork || updates is null || !PlayerUpdatesCurrent(player, updates)
            || !updates.MinionAttacks.Add(attack)) return;
        _ = Continue();
        async Task Continue()
        {
            try { await MinionSwing(player, attack); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            finally { updates.MinionAttacks.Remove(attack); }
        }
    }

    public static async Task MinionSwing(Player player,
        PlayerMinions.Attack attack)
    {
        uint id = attack.Id;
        try
        {
        var rules = CombatLifetime;
        var (_, m, from, targetId, targetMonster, toAt, contactAt) = attack;
        var target = new MinionTarget(targetId, targetMonster, toAt, true, toAt);
        bool Current() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules) && !player.Closed && !player.LeavingArea
            && (player.Minions.Fights(id) || m.FightsForPlayers)
            && TemporaryAllyAttackCurrent(attack, AreaTime(player))
            && player.Area.Monsters.TryGetValue(id, out var held) && ReferenceEquals(held, m) && !m.Dead
            && player.Minions.Attacks.TryGetValue(id, out var pending) && ReferenceEquals(pending, attack);
        if (!Current()) return;
        var a = attack.Repeats?.Attack ?? attack.AcceptedAttack ?? m.Attack!;
        if (attack.Repeats is { Index: > 0 } repeat && !await WaitForSwingTime(repeat.StartsAt)) return;
        if (!attack.Started)
            await SendWorldRecord(player, id, [],
                $"0x01ab minion 0x{id:x} ({m.Label}) attacks monster 0x{target.Id:x} with skill 0x{a.SkillId:x4}, attack time {attack.Repeats?.Seconds ?? a.Seconds:0.00} s", atGate: () =>
                {
                    if (!Current() || attack.Started) return null;
                    attack.Started = true;
                    return a.InPlace
                        ? InstanceProtocol.ActionStarted(id, from.X, from.Y, target.At.X, target.At.Y, a.SkillId, 0xffff, player.MonsterOrderFlags, targetObjectId: target.Id)
                        : InstanceProtocol.ActionStartedNow(id, from.X, from.Y, target.At.X, target.At.Y, a.SkillId, 0xffff, player.MonsterOrderFlags, target.Id);
                });
        while (true)
        {
            int wait;
            if (!Current()) return;
            double left = contactAt - AreaTime(player);
            wait = !player.Paused && left <= 0 ? 0 : (int)Math.Clamp(Math.Ceiling(left * 1000), 1, 1000);
            if (wait == 0) break;
            await AreaWait(PlayerUpdateRole.MonsterAction, wait);
        }
        MinionContact? landed = null;
        (int X, int Y) at, to;
        while (true)
        {
            using (ProjectileMutation(player))
            {
                if (!Current()) return;
                if (!player.Paused)
                {
                    double now = ProjectileWorldTime(player);
                    (at, to) = (m.Walk.Position(now), target.Monster.Walk.Position(now));
                    if (a.Projectile is { } projectile)
                    {
                        ReleaseMinionProjectile(player, attack, projectile, now);
                        return;
                    }
                    player.Minions.Attacks.Remove(id);
                    var random = AreaRng(player);
                    var supported = BeastSupportedAttack(player, id, m, a, now, out _);
                    double repeatMore = attack.Repeats is { Index: > 0 } swing && player.Beasts.Active is { } source
                        ? MinionRepeatDamageMore(swing.Index, source.SkillStats.GetValueOrDefault) : 1;
                    RuthlessUse? ruthless = attack.Repeats?.Ruthless is { } blow
                        ? new(blow.HitMore, blow.AilmentMore, blow.BaseStunSeconds) : null;
                    landed = MinionHitTargetLocked(player, id, m, target.Id, target.Monster, now, random,
                        checkReach: true, attack: a, beastAttack: supported, damageMore: repeatMore, ruthless: ruthless);
                    if (landed is { } accepted)
                    {
                        bool owned = player.Minions.Owns(id, m);
                        var fighter = owned ? OwnedFighter(player, id) : null;
                        var beast = owned && player.Beasts.Active is { } active && active.Id == id ? active : null;
                        IReadOnlyDictionary<uint, int>? skill = (IReadOnlyDictionary<uint, int>?)fighter?.Own ?? beast?.SkillStats;
                        CommitContact(target.Id, target.Monster, accepted, to);
                        if (a.Effect is int triggerEffect && MinionContactSkill.TryGetValue(triggerEffect, out var contactSkill))
                            player.Minions.OutputQueue.Add(new(InstanceProtocol.InstantAction(id, contactSkill, to.X, to.Y,
                                targetObjectId: target.Id, triggered: true),
                                $"0x{InstanceProtocol.InstantActionId:x4} minion 0x{id:x} ({m.Label}) contact triggers skill 0x{contactSkill:x}"));
                        else if (a.Effect is int swingEffect && MinionContactArt.TryGetValue(swingEffect, out var contactArt))
                            QueueExplosionEffect(player, to, contactArt, $"0x02bb minion 0x{id:x} ({m.Label}) contact art {contactArt}");
                        if (beast is not null && supported is not null && MinionMelee(player, supported)
                            && MinionSupportMatches(supported.Effect, "SupportMeleeSplash")
                            && MeleeSplash.Settings(beast.SkillStats.GetValueOrDefault) is { } splash)
                        {
                            foreach (var (otherId, other) in player.Area.MonstersNear(to, splash.Radius).ToArray())
                            {
                                if (otherId == target.Id || !ValidMinionCombatTarget(player, other)
                                    || !MonsterFlight.IsMeleeReachable(other)) continue;
                                var otherAt = other.Walk.Position(now);
                                if (Dist(otherAt, to) > splash.Radius + LivingCollision.Size(other)) continue;
                                if (MinionHitTargetLocked(player, id, m, otherId, other, now, random,
                                        checkReach: false, attack: a, beastAttack: supported, damageMore: splash.More * repeatMore,
                                        ruthless: ruthless) is { } splashHit)
                                    CommitContact(otherId, other, splashHit, otherAt);
                            }
                        }

                        void CommitContact(uint victimId, SpawnedMonster victim,
                            MinionContact contact, (int X, int Y) victimAt)
                        {
                            var result = contact.Hit;
                            if (result.StageStarts)
                            {
                                CommitBossStage(player, victimId, victim, now);
                                result = result with { StageStarts = false };
                            }
                            // The immediate result reaches the minion's native action consumer.
                            player.Minions.OutputQueue.Add(new(MinionActionHit(id, victimId, contact.HitCode,
                                HitAngle(victimAt.X - at.X, victimAt.Y - at.Y), contact.Critical, contact.KnockedBack ? victim : null),
                                $"0x01af minion 0x{id:x} hit on monster 0x{victimId:x}", victimId, victim, WorldId: id));
                            CommitMinionHitLocked(player, victimId, victim, result, contact.Damage, now,
                                $"minion 0x{id:x} ({m.Label})", stun: contact.Stun, source: owned ? m : null, skill: skill, fighter: fighter, slayer: id);
                        }
                    }
                    ReserveBeastMeleeRepeat(player, attack, a, at, now);
                    break;
                }
            }
            await AreaWait(PlayerUpdateRole.MonsterAction, 100);
        }
        if (landed is not { } hit)
        {
            if (player.Minions.OutputQueue.Count > 0) await PublishMinionOutcomesFor(player, rules);
            Console.WriteLine($"[gateway] {player.Connection.Remote} minion 0x{id:x} ({m.Label}) missed monster 0x{target.Id:x}");
            return;
        }
        await PublishMinionOutcomesFor(player, rules);

        async Task<bool> WaitForSwingTime(double deadline)
        {
            while (Current())
            {
                double left = deadline - AreaTime(player);
                if (!player.Paused && left <= 0) return true;
                int wait = player.Paused ? 100 : (int)Math.Clamp(Math.Ceiling(left * 1000), 1, 1000);
                await AreaWait(PlayerUpdateRole.MonsterAction, wait);
            }
            return false;
        }
        }
        finally
        {
            if (player.Minions.Attacks.TryGetValue(id, out var pending) && ReferenceEquals(pending, attack))
                player.Minions.Attacks.Remove(id);
        }
    }
}
