using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // The zones of the auras a player shares (one per aura skill), around them, reaching the other players and the
    // friendly monsters: an ally coming in or going out presents its auras again (a minion: its owner's stats).
    const ZoneKind SharedAuraZones = ZoneKind.SharedAuras;

    const int UniqueNearbyAuraRadius = 60;

    static Item? ActiveUniqueHelmet(Player player) => ItemsOf(player).Items(PlayerInventories.Helmet)
        .FirstOrDefault(item => item.Item.Rarity == ItemRarity.Unique && !IsInactive(player, item.Id))?.Item;

    static void KeepOnlyAdditionalTyrantAuraStats(Player player, List<AuraCatalog.Aura> auras)
    {
        Dictionary<uint, int>? own = null;
        for (int i = 0; i < auras.Count; i++)
        {
            var aura = auras[i];
            if (aura.EffectId != AuraCatalog.TyrantCrownAlly || aura.SkillStats is not { } received) continue;
            if (own is null)
            {
                if (ActiveUniqueHelmet(player) is not { } helmet) return;
                own = [];
                EmptySocketPools.ApplyItemSocketScaling([helmet], ItemsFor(player).Mods, own);
                if (own.Count == 0) return;
            }
            auras[i] = aura with
            {
                SkillStats = [.. received.Select(stat => (stat.Key,
                    Math.Max(0, stat.Value - own.GetValueOrDefault(stat.Key))))],
            };
        }
    }

    static void KeepOnlyAdditionalTyrantMinionAuraStats(Player player, PlayerMinions.Aura[] auras)
    {
        Dictionary<uint, int>? own = null;
        for (int i = 0; i < auras.Length; i++)
        {
            var aura = auras[i];
            if (aura.EffectId != AuraCatalog.TyrantCrownAlly || aura.Stats.Count == 0) continue;
            if (own is null)
            {
                if (ActiveUniqueHelmet(player) is not { } helmet) return;
                own = [];
                EmptySocketPools.ApplyItemSocketScaling([helmet], ItemsFor(player).Mods, own);
                if (own.Count == 0) return;
            }
            auras[i] = aura with
            {
                Stats = [.. aura.Stats.Select(stat => (stat.Key,
                    Math.Max(0, stat.Value - own.GetValueOrDefault(stat.Key))))],
            };
        }
    }

    static IEnumerable<SharedAura> SharedEquipmentAndAscendancyAuras(Player player)
    {
        if (player.PlayerLife == 0 || InTown(player)) yield break;
        var (_, resistance, damage, allySpeed) = CommanderAndAllyAuraBonuses(player, StatSourceValues(player), AreaTime(player));
        if (resistance > 0 || damage > 0 || allySpeed > 0)
            yield return new(new(ushort.MaxValue, -1, AuraCatalog.CommanderProximity, "Commander of Darkness",
                0, 0, 0, 0, CommanderElementalResistancePct: resistance, CommanderDamagePct: damage)
                { AllyAuraAttackCastSpeedPct = allySpeed }, AuraCatalog.BaseRadius, 0);

        // Ambu's Charge: "Your nearby party members maximum Endurance Charges is equal to yours". The wearer's own
        // maximum is the panel row already computed from its stats (no charge maximum rebuild here).
        if (StatSourceValues(player).GetValueOrDefault(Stat.NearbyPartyMembersMaxEnduranceChargesIsEqualToYours) != 0)
            yield return new(new(ushort.MaxValue - 3, -1, AuraCatalog.AmbusChargeParty, "Ambu's Charge", 0, 0, 0, 0,
                SkillStats: [(Stat.AmbusChargeMaxEnduranceChargeOverride, PlayerStat(player, Stat.VirtualMaximumEnduranceCharges))]),
                UniqueNearbyAuraRadius, 0);

        if (ActiveUniqueHelmet(player) is not { } helmet) yield break;
        var mods = ItemsFor(player).Mods;
        var damageFromSockets = new Dictionary<uint, int>();
        EmptySocketPools.ApplyItemSocketScaling([helmet], mods, damageFromSockets);
        if (damageFromSockets.Count > 0)
            yield return new(new(ushort.MaxValue - 1, -1, AuraCatalog.TyrantCrownAlly, "Crown of the Tyrant",
                0, 0, 0, 0, SkillStats: [.. damageFromSockets.Select(x => (x.Key, x.Value))]), UniqueNearbyAuraRadius, 0);

        var stats = PlainItemSum(helmet, mods);
        int PerHundred(uint stat, int attribute) => ActorScale.Saturate((long)stats.GetValueOrDefault(stat) * (attribute / 100));
        int block = PerHundred(Stat.DominanceAdditionalBlockPctOnNearbyAlliesPer100Strength, player.Pools.Strength);
        int critical = PerHundred(Stat.DominanceCriticalStrikeMultiplierPlusOnNearbyAlliesPer100Dexterity, player.Pools.Dexterity);
        int cast = PerHundred(Stat.DominanceCastSpeedPlusPctOnNearbyAlliesPer100Intelligence, player.Pools.Intelligence);
        if (block != 0 || critical != 0 || cast != 0)
            yield return new(new(ushort.MaxValue - 2, -1, AuraCatalog.TribunalAlly, "Mask of the Tribunal", 0, 0, 0, 0,
                SkillStats: [(Stat.AdditionalBlockPct, block), (Stat.BaseCriticalStrikeMultiplierPlus, critical),
                    (Stat.BaseCastSpeedPlusPct, cast)]), UniqueNearbyAuraRadius, 0);
    }

    static int SharedSkillAuraEffect(Player player) => ActorScale.Saturate((long)player.Pools.AuraEffectPct
        - StatSourceValues(player).GetValueOrDefault(Stat.AuraEffectOnSelfFromYourSkillsPlusPct));

    static IEnumerable<SharedAura> SharedSkillBuffAuras(Player player)
    {
        if (player.Pools.BuffAurasDoNotReachAllies) return [];

        int sharedEffect = SharedSkillAuraEffect(player);
        return player.Auras.Values.Where(a => !a.SelfOnly && SharedPlayerAura(a.EffectId))
            .Select(a => new SharedAura(a, AuraRadius.Of(a, player.Pools.AuraAreaPct + PlayerStat(player, SkillArea.Increase), SkillsFor(player), Stats),
                ActorScale.Saturate((long)sharedEffect + a.SupportEffectPct)))
            .Concat(SharedAvianAuras(player));
    }

    static bool NonCurseAurasOnlyReachLinks(Player player) =>
        StatSourceValues(player).GetValueOrDefault(Stat.NonCurseAurasOnlyApplyToYouAndLinkedTargets) != 0;

    static void SyncSharedAuraZones(Player player, IReadOnlyList<SharedAura> shared)
    {
        bool linkedOnly = NonCurseAurasOnlyReachLinks(player);
        if (!player.CanPublishToArea) return;
        var ordinary = shared.Where(aura => !linkedOnly || !SharedPlayerAura(aura.Aura.EffectId));
        SyncZones(player, player.Id, SharedAuraZones, ordinary.Select(a => ((uint)a.Aura.SkillId, a.Radius, default((int, int)))),
            new(ReachesAlliesBut(player, player.Id), new EntityId(player.Id), id =>
            {
                if (player.Instance.Player(id.Value) is { } ally
                    && ReferenceEquals(ally.Frames.Area, player.Frames.Area))
                    PresentNearby(ally);
                else PresentStats(player);
            }));
    }

    // No Ambu's Charge aura shares this player's maximum (a shared maximum of 0 is a real value).
    const int NoAmbusCharge = -1;

    // The maximum Endurance Charges that Ambu's Charge shares, -1 for any other aura.
    static int AmbusChargeMaximum(AuraCatalog.Aura aura) =>
        aura.EffectId == AuraCatalog.AmbusChargeParty && aura.SkillStats is [var (_, maximum), ..] ? maximum : NoAmbusCharge;

    // The aura's shared maximum, or NoAmbusCharge when it has none (presence and value both compared).
    static int SharedAmbusChargeMaximum(IReadOnlyList<SharedAura> auras)
    {
        int maximum = NoAmbusCharge;
        for (int i = 0; i < auras.Count; i++)
            maximum = Math.Max(maximum, AmbusChargeMaximum(auras[i].Aura));
        return maximum;
    }

    // For the party, and not for a member who shares their own maximum.
    static bool AmbusChargeReaches(Player player, Player wearer) => HumanPartyMembers(player)?.Contains(wearer) == true
        && StatSourceValues(player).GetValueOrDefault(Stat.NearbyPartyMembersMaxEnduranceChargesIsEqualToYours) == 0;

    // Whether a player's shared aura reaches the entity.
    static bool SharedAuraReaches(Player player, uint owner, ushort skill, uint id) => InZone(player, owner, SharedAuraZones, skill, id);

    // Several copies of one aura do not stack. External snapshots retain the caster's effect,
    // never the receiving player's aura-effect modifier; Generosity still reaches nearby allies.
    public static List<AuraCatalog.Aura> AffectingAuras(Player player) => player.Auras.Values.Where(a => a.AffectsSelf)
        .Concat(player.Pools.ImmuneToAllyBuffAuras ? [] : player.ReceivedAuras.Values).ToList();

    // Buff instance IDs change on renewal. The record's other fields and every skill stat determine its effect.
    static bool SameAuraEffect(AuraCatalog.Aura old, AuraCatalog.Aura next) =>
        next with { Buff = old.Buff, SourceBuff = old.SourceBuff, SkillStats = old.SkillStats } == old
        && (ReferenceEquals(next.SkillStats, old.SkillStats)
            || next.SkillStats is { } stats && old.SkillStats is { } oldStats && stats.SequenceEqual(oldStats));

    static byte[][] ReconcileReceivedAuraRecordsLocked(Player player, bool restore)
    {
        var desired = player.PlayerLife == 0 || InTown(player) || player.Pools.ImmuneToAllyBuffAuras
            ? [] : player.Instance.PlayersExcept(player.Id)
            .Where(p => p.PlayerLife > 0).SelectMany(p => p.SharedAuras.Where(a => SharedAuraReaches(player, p.Id, a.Aura.SkillId, player.Id)
                    && (a.Aura.EffectId != AuraCatalog.AmbusChargeParty || AmbusChargeReaches(player, p)))
                .Select(a => (Key: (p.Id, a.Aura.SkillId), Aura: a.Aura with { SourceBuff = null,
                    AffectsSelf = true, ExternalEffectPct = a.Effect }))).ToDictionary(p => p.Key, p => p.Aura);
        var packets = new List<byte[]>();
        var previousAvian = player.ReceivedAuras.Values.Select(a => a.EffectId).ToHashSet();
        bool changed = false;
        foreach (var (key, old) in player.ReceivedAuras.ToArray())
        {
            // Peer snapshots can recreate the stat array without changing the received effect.
            if (desired.TryGetValue(key, out var next) && next.SourceBuff == old.SourceBuff && SameAuraEffect(old, next))
            {
                // A cancelled transfer can clear all rows while the same ally still reaches us.
                if (restore && old.BuffRow != 0) player.Area.Buffs.SetForPlayer(player, new(old.BuffRow, key.Item1), keep: true);
                continue;
            }
            if (old.BuffRow != 0) player.Area.Buffs.ClearForPlayer(player, old.BuffRow, key.Item1);
            player.ReceivedAuras.Remove(key); changed = true;
        }
        foreach (var (key, candidate) in desired)
        {
            if (player.ReceivedAuras.ContainsKey(key)) continue;
            player.ReceivedAuras[key] = candidate; changed = true;
            // A received buff has no cancellation association with an unrelated local skill id; its source is the caster.
            if (candidate.BuffRow != 0) player.Area.Buffs.SetForPlayer(player, new(candidate.BuffRow, key.Item1));
        }
        if (changed)
        {
            foreach (string gained in player.ReceivedAuras.Values.Select(a => a.EffectId).Distinct()
                         .Where(id => id is "AvianMightShared" or "AvianFlightShared" && !previousAvian.Contains(id)))
                QueueTwisterGainLocked(player);
            int ofParty = NoAmbusCharge;
            foreach (var aura in player.ReceivedAuras.Values)
                ofParty = Math.Max(ofParty, AmbusChargeMaximum(aura));
            if (player.PartyMaximumEnduranceCharges != ofParty)
            {
                player.PartyMaximumEnduranceCharges = ofParty;   // WithCharges
                MarkPlayerStats(player, PlayerStatStep.Sources);
            }
            player.AuraStatsDirty = true;
            MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
            MarkPlayerStats(player, PlayerStatStep.VaalAura);
            MarkPlayerStats(player, PlayerStatStep.Auras);
            player.Pools = BuildPoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
            ReconcilePlayerMinionAuraBuffs(player, AreaTime(player));
        }
        return [.. packets];
    }

    public static Dictionary<uint, int> MinionAuraStats(Player player, GolemState.Golem minion)
    {
        bool linkedOnly = player.Auras.Count > 0 && NonCurseAurasOnlyReachLinks(player);
        bool linked = linkedOnly && minion.Monster is not null && ActiveMinionLink(player, minion, AreaTime(player)) is not null;
        int ownMinionEffect = StatSourceValues(player).GetValueOrDefault(Stat.MinionsHaveNonCurseAuraEffectPlusPctFromParentSkills);
        bool immuneToAllyBuffs = GolemStat(minion.Gear, Stat.ImmuneToAllyBuffAuras) != 0;
        var values = AllyAuraValues(player, minion.Id, minion.Monster, linkedOnly, linked, ownMinionEffect,
            out var at, out double auraTime, minion: true,
            immuneToAllyBuffs: immuneToAllyBuffs);
        if (minion.Monster is not null && !immuneToAllyBuffs)
        {
            var passiveAuras = CollectAllyPassiveAuras(player, auraTime, null, at);
            Add(Stat.LifeRegenerationRatePerMinutePct, passiveAuras.ReplenishingLifeRegenPerMin);
            Add(Stat.MinimumAddedPhysicalDamagePerImpaledOnEnemy, passiveAuras.ImpaleMinPhys);
            Add(Stat.MaximumAddedPhysicalDamagePerImpaledOnEnemy, passiveAuras.ImpaleMaxPhys);
        }
        void Add(uint name, decimal raw)
        {
            int value = (int)Math.Clamp(raw, int.MinValue, int.MaxValue);
            if (value != 0) values[name] = values.GetValueOrDefault(name) + value;
        }
        if (MinionIntimidatingCryMovement(player, minion.Monster) is > 0 and var cryMovement)
            values[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
                + cryMovement);
        if (minion.Monster is not null)
        {
            if (minion.Definition.Kind == "AnimatedGuardian")
            {
                int speed = GolemStat(minion.Gear, Stat.MovementSpeedPlusPctPerNearbyCorpse);
                int regen = GolemStat(minion.Gear, Stat.LifeRegenerationPerMinutePerNearbyCorpse);
                if (speed != 0 || regen != 0)
                {
                    int count = NearbyCorpsewalkerCorpses(player, at, auraTime);
                    Add(Stat.BaseMovementVelocityPlusPct, (long)speed * count);
                    Add(Stat.BaseLifeRegenerationRatePerMinute, (long)regen * count);
                }
            }
            AddMinionNecromancerCorpseAuras(player, minion.Monster, values, auraTime);
            AddSpectreFamilyDamage(player, minion, values, auraTime, JudgementSkeletonAura, 10241, 10242,
                SpectreAidRadius, JudgementAttackDamage, minion.Definition.Kind is "Skeleton" or "VaalSkeleton" or "SpectreSkeleton");
            AddSpectreFamilyDamage(player, minion, values, auraTime, SpiderMatriarchBuff, 10259, 10260,
                SpiderMatriarchRadius, SpiderMatriarchAttackDamage,
                minion.Monster.Variety is { } variety && MonsterModRolls.HasVarietyTag(variety.Row, "spider"));
        }
        if (!immuneToAllyBuffs)
        {
            var fortAlly = MinionAllyFortificationLocked(player, minion, at, auraTime);
            Add(Stat.BaseCriticalStrikeMultiplierPlus, fortAlly.KingmakerCritMulti);
            Add(Stat.BaseItemFoundRarityPlusPct, fortAlly.KingmakerIir);
            if (AllyPerquilsToeSourceLocked(player, minion, at, auraTime) is not null
                && values.GetValueOrDefault(Stat.BaseExtraDamageRolls) <= 0)
                values[Stat.BaseExtraDamageRolls] = values.GetValueOrDefault(Stat.BaseExtraDamageRolls) + 1;
        }
        uint? actionFloorSource = immuneToAllyBuffs ? null : AllyActionSpeedFloorSourceLocked(player, minion, at, auraTime);
        if (actionFloorSource is not null)
            values[Stat.ActionSpeedCannotBeReducedBelowBase] = 1;
        if (minion.Monster is { } floorTarget)
            floorTarget.ReceivedActionFloor = actionFloorSource is not null;
        AddMinionSigilLightning(player, at, auraTime, values);
        if (!immuneToAllyBuffs) AddAllyBannerAuraStats(player, at, auraTime, values, minion: minion);
        return values;
    }

    /// <summary>The aura stats a Mercenary (an ally, not a minion) receives where it stands: every non-curse aura of its
    /// owner and of the other players whose radius reaches it, at the caster's own aura effect, as a minion gets them
    /// but without the minion-only aura effect and the minion-only sources.
    /// <paramref name="icons"/> is each player aura reaching it, by buff row and caster, for its buff bar.</summary>
    public static Dictionary<uint, int> AllyAuraStats(Player player, uint id, SpawnedMonster body, out List<(ushort Row, uint Source)> icons)
    {
        var values = AllyAuraStats(player, id, body, out List<(ushort Row, uint Source, ushort SkillId)> detailed);
        icons = [.. detailed.Select(i => (i.Row, i.Source))];
        return values;
    }

    /// <summary>Same as <see cref="AllyAuraStats(Player, uint, SpawnedMonster, out List{ValueTuple{ushort, uint}})"/>
    /// but includes the caster's skill id on each buff icon so the client binds the buff to the source skill.</summary>
    public static Dictionary<uint, int> AllyAuraStats(Player player, uint id, SpawnedMonster body,
        out List<(ushort Row, uint Source, ushort SkillId)> icons)
    {
        bool linkedOnly = player.Auras.Count > 0 && NonCurseAurasOnlyReachLinks(player);
        bool linked = linkedOnly && player.Companion is { } linkedComp && linkedComp.EntityId == id
            && ActiveCompanionLink(player, id, AreaTime(player)) is not null;
        icons = [];
        if (player.PlayerLife > 0 && !InTown(player) && (!linkedOnly || linked) && !player.Pools.BuffAurasDoNotReachAllies)
            foreach (var a in player.Auras.Values)
                if (!a.SelfOnly && SharedPlayerAura(a.EffectId) && (linked || SharedAuraReaches(player, player.Id, a.SkillId, id)))
                    icons.Add((a.BuffRow, player.Id, a.SkillId));
        foreach (var p in player.Instance.PlayersExcept(player.Id).Where(p => p.PlayerLife > 0))
            foreach (var a in p.SharedAuras)
                if (a.Aura.BuffRow != 0 && SharedAuraReaches(player, p.Id, a.Aura.SkillId, id))
                    icons.Add((a.Aura.BuffRow, p.Id, a.Aura.SkillId));
        var values = AllyAuraValues(player, id, body, linkedOnly, linked: linked, ownEffect: 0, out var at, out double auraTime);
        AddMinionSigilLightning(player, at, auraTime, values);
        AddMinionNecromancerCorpseAuras(player, body, values, auraTime);
        AddAllyBannerAuraStats(player, at, auraTime, values, icons,
            companionId: player.Companion?.EntityId == id ? id : null);
        if (player.Companion is { } companion && companion.EntityId == id && companion.IsPermanent)
        {
            var (armour, shield) = RadiantFaithForAlly(player, at, auraTime);
            if (armour > 0) values[Stat.BasePhysicalDamageReductionRating] =
                ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BasePhysicalDamageReductionRating) + armour);
            if (shield > 0) values[Stat.BaseMaximumEnergyShield] =
                ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseMaximumEnergyShield) + shield);
        }
        var fortAlly = MinionAllyFortificationLocked(player, golem: null, at, auraTime, excludeEntityId: id);
        if (fortAlly.KingmakerCulling)
            values[Stat.KillEnemyOnHitIfUnder10PctLife] = Math.Max(values.GetValueOrDefault(Stat.KillEnemyOnHitIfUnder10PctLife), 1);
        if (fortAlly.KingmakerCritMulti != 0)
            values[Stat.BaseCriticalStrikeMultiplierPlus] = ActorScale.Saturate(
                (long)values.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus) + fortAlly.KingmakerCritMulti);
        if (fortAlly.KingmakerIir != 0)
            values[Stat.BaseItemFoundRarityPlusPct] = ActorScale.Saturate(
                (long)values.GetValueOrDefault(Stat.BaseItemFoundRarityPlusPct) + fortAlly.KingmakerIir);
        uint? actionFloorSource = AllyActionSpeedFloorSourceLocked(player, golem: null, at, auraTime, excludeEntityId: id);
        if (actionFloorSource is uint floorSource)
        {
            values[Stat.ActionSpeedCannotBeReducedBelowBase] = 1;
            icons.Add((GarbActionSpeedFloorBuffRow, floorSource, 0));
        }
        body.ReceivedActionFloor = actionFloorSource is not null;
        uint? perquilsSource = AllyPerquilsToeSourceLocked(player, golem: null, at, auraTime, excludeEntityId: id);
        if (perquilsSource is uint luckySource)
        {
            if (values.GetValueOrDefault(Stat.BaseExtraDamageRolls) <= 0)
                values[Stat.BaseExtraDamageRolls] = values.GetValueOrDefault(Stat.BaseExtraDamageRolls) + 1;
            icons.Add((PerquilsToeBuffRow, luckySource, 0));
        }
        return values;
    }

    static readonly CharacterStats.Bonus EmptyAuraBonus = new();
    static readonly (uint Base, uint Immune)[] AilmentImmunities =
    [
        (Stat.BaseImmuneToIgnite, Stat.ImmuneToIgnite),
        (Stat.BaseImmuneToFreeze, Stat.ImmuneToFreeze),
        (Stat.BaseImmuneToChill, Stat.ImmuneToChill),
        (Stat.BaseImmuneToShock, Stat.ImmuneToShock),
    ];

    // The auras reaching an allied body (a minion, or a Mercenary): its owner's whose zone holds it (a body-less minion stands
    // with its owner, so all of his), the other players', their raw and temporary stats, the selected minion-aura stats, the
    // aura bonuses and the owner's Commander of Darkness when near.
    static Dictionary<uint, int> AllyAuraValues(Player player, uint id, SpawnedMonster? body, bool linkedOnly, bool linked,
        int ownEffect, out (int X, int Y) at, out double auraTime, bool minion = false, bool immuneToAllyBuffs = false)
    {
        bool Reaches(uint owner, ushort skill) => !immuneToAllyBuffs
            && (body is null ? owner == player.Id : SharedAuraReaches(player, owner, skill, id));
        var skills = SkillsFor(player);
        bool active = player.PlayerLife > 0 && !InTown(player);
        bool sharesSkillBuffs = active && !immuneToAllyBuffs && !player.Pools.BuffAurasDoNotReachAllies;
        int sharedEffect = active && player.Auras.Count > 0 ? SharedSkillAuraEffect(player) : 0;
        List<AuraCatalog.Aura>? auraList = null;
        if (sharesSkillBuffs)
        {
            if (player.Auras.Count > 0)
            {
                foreach (var a in player.Auras.Values)
                {
                    if (a.SelfOnly || !SharedPlayerAura(a.EffectId)
                        || !(linkedOnly ? linked : Reaches(player.Id, a.SkillId)))
                        continue;
                    (auraList ??= []).Add(a with
                    {
                        AffectsSelf = true,
                        ExternalEffectPct = ActorScale.Saturate((long)sharedEffect + a.SupportEffectPct + ownEffect),
                    });
                }
            }
            foreach (var a in SharedAvianAuras(player))
            {
                if (!Reaches(player.Id, a.Aura.SkillId)) continue;
                (auraList ??= []).Add(a.Aura with { ExternalEffectPct = ActorScale.Saturate((long)a.Effect
                    + ownEffect) });
            }
        }
        if (player.SharedAuras.Count > 0)
        {
            foreach (var a in player.SharedAuras)
            {
                if (a.Aura.EffectId is not (AuraCatalog.TyrantCrownAlly or AuraCatalog.TribunalAlly)
                    || !Reaches(player.Id, a.Aura.SkillId)) continue;
                (auraList ??= []).Add(a.Aura);
            }
        }
        var peers = player.Instance.PlayersSnapshot;
        if (peers.Length > 1)
        {
            for (int pi = 0; pi < peers.Length; pi++)
            {
                var p = peers[pi];
                if (p.Id == player.Id || !InstancePresence.IsInGame(p) || p.PlayerLife == 0
                    || p.SharedAuras.Count == 0) continue;
                foreach (var a in p.SharedAuras)
                {
                    if (!Reaches(p.Id, a.Aura.SkillId)) continue;
                    (auraList ??= []).Add(a.Aura with { AffectsSelf = true, ExternalEffectPct = a.Effect });
                }
            }
        }
        var auras = auraList ?? [];
        var shared = immuneToAllyBuffs ? [] : SelectMinionAuras(player, id, auras, 0);
        var values = auras.Count == 0 ? new Dictionary<uint, int>()
            : AuraCatalog.RawStats(auras, 0, skills, Stats).ToDictionary(p => p.Key, p => p.Value);
        if (minion && auras.Count > 0)
        {
            List<AuraCatalog.Aura>? aspects = null;
            for (int i = 0; i < auras.Count; i++)
                if (auras[i].EffectId is "AvianMightShared" or "AvianFlightShared")
                    (aspects ??= []).Add(auras[i]);
            if (aspects is not null)
            {
                var sharedAvian = AuraCatalog.RawStats(aspects, 0, skills, Stats).ToDictionary(p => p.Key, p => p.Value);
                var ownerAvian = AvianRawStatsLocked(player, StatSourceValues(player), includeReceived: true)
                    .ToDictionary(p => p.Key, p => p.Value);
                void MergeAvian(uint ordinary, uint inherited)
                {
                    int bodyEffect = sharedAvian.GetValueOrDefault(ordinary);
                    int bodyMinionEffect = sharedAvian.GetValueOrDefault(inherited);
                    if (bodyEffect == 0 && bodyMinionEffect == 0) return;
                    int remainingEffect = Math.Max(0, Math.Max(bodyEffect, bodyMinionEffect) - ownerAvian.GetValueOrDefault(inherited));
                    values[ordinary] = values.GetValueOrDefault(ordinary) - bodyEffect + remainingEffect;
                    values[inherited] = values.GetValueOrDefault(inherited) - bodyMinionEffect;
                }
                MergeAvian(Stat.ChanceToDealDoubleDamagePct, Stat.MinionChanceToDealDoubleDamagePct);
                MergeAvian(Stat.BaseMovementVelocityPlusPct, Stat.MinionMovementSpeedPlusPct);
            }
        }
        if (auras.Count > 0) WithTemporaryAuraStats(auras, 0, values);
        for (int i = 0; i < AilmentImmunities.Length; i++)
            if (values.GetValueOrDefault(AilmentImmunities[i].Base) != 0) values[AilmentImmunities[i].Immune] = 1;
        var bonus = auras.Count == 0 ? EmptyAuraBonus : AuraCatalog.Bonus(auras, 0, skills, Stats);
        if (auras.Count > 0) bonus = WithTemporaryAuraBonus(auras, 0, bonus);
        void Add(uint name, decimal raw)
        {
            int value = (int)Math.Clamp(raw, int.MinValue, int.MaxValue);
            if (value != 0) values[name] = values.GetValueOrDefault(name) + value;
        }
        foreach (var aura in shared)
        {
            if (aura.PoolBonus is { } poolBonus)
                bonus = AuraCatalog.CombineAuraPoolBonuses(bonus, poolBonus);
            foreach (var (stat, value) in aura.Stats) Add(stat, value);
        }
        Add(Stat.BaseFireDamageResistancePct, bonus.FireResistance);
        Add(Stat.BaseColdDamageResistancePct, bonus.ColdResistance);
        Add(Stat.BaseLightningDamageResistancePct, bonus.LightningResistance);
        Add(Stat.BaseMaximumFireDamageResistancePct, bonus.FireMaxResistance);
        Add(Stat.BaseMaximumColdDamageResistancePct, bonus.ColdMaxResistance);
        Add(Stat.BaseMaximumLightningDamageResistancePct, bonus.LightningMaxResistance);
        Add(Stat.AccuracyRating, bonus.Accuracy); Add(Stat.AttackSpeedPlusPct, bonus.AttackSpeedPct);
        Add(Stat.BaseMovementVelocityPlusPct, bonus.MovementVelocityPct);
        Add(Stat.BasePhysicalDamageReductionRating, bonus.Armour);
        Add(Stat.DeterminationAuraArmourPlusPctFinal, bonus.ArmourMorePct);
        Add(Stat.BaseEvasionRating, bonus.Evasion); Add(Stat.GraceAuraEvasionRatingPlusPctFinal, bonus.EvasionMorePct);
        auraTime = AreaTime(player);
        if (body is { } monster && MinionWarcryGrants.TryGetValue(monster, out var cries))
        {
            for (int i = cries.Count - 1; i >= 0; i--)
            {
                var cry = cries[i];
                if (cry.Area == player.Area && cry.Until > auraTime && !monster.Dead) continue;
                if (cry.Area == player.Area) player.Area.Buffs.Clear(id, cry.Row, cry.Source);
                cries.RemoveAt(i);
            }
            if (cries.Count == 0) MinionWarcryGrants.Remove(monster);
            else AddWarcryStats(cries, player.Area, auraTime, values);
        }
        if (body is not null && HasSpectreOvercharge(body, auraTime))
        {
            Add(Stat.DamagePlusPct, SpectreOverchargeDamagePct);
            Add(Stat.AttackAndCastSpeedPlusPct, SpectreOverchargeSpeedPct);
        }
        at = body?.Walk.Position(auraTime) ?? player.Walk.Position(auraTime);
        Add(Stat.BasePhysicalDamageReductionRating, MasterOfMetalNearbyArmour(player, at, auraTime));
        if (!immuneToAllyBuffs && player.PlayerLife > 0 && !InTown(player)
            && (body is null || Dist(at, player.Walk.Position(auraTime)) <= AuraCatalog.BaseRadius))
        {
            var (_, ownCommanderRes, ownCommanderDamage, ownAllySpeed) = CommanderAndAllyAuraBonuses(
                player, StatSourceValues(player), auraTime);
            if (ownCommanderRes > 0 || ownCommanderDamage > 0 || ownAllySpeed > 0)
            {
                int auraRes = 0, auraDmg = 0, auraAllySpeed = 0;
                foreach (var a in auras)
                    if (AuraCatalog.CommanderEligible(a, skills))
                    {
                        auraRes = Math.Max(auraRes, a.CommanderElementalResistancePct);
                        auraDmg = Math.Max(auraDmg, a.CommanderDamagePct);
                        auraAllySpeed = Math.Max(auraAllySpeed, a.AllyAuraAttackCastSpeedPct);
                    }
                if (ownCommanderRes > auraRes)
                {
                    int extraRes = ownCommanderRes - auraRes;
                    Add(Stat.BaseFireDamageResistancePct, extraRes);
                    Add(Stat.BaseColdDamageResistancePct, extraRes);
                    Add(Stat.BaseLightningDamageResistancePct, extraRes);
                }
                if (ownCommanderDamage > auraDmg) Add(Stat.DamagePlusPct, ownCommanderDamage - auraDmg);
                if (ownAllySpeed > auraAllySpeed)
                {
                    int extraSpeed = ownAllySpeed - auraAllySpeed;
                    Add(Stat.AttackSpeedPlusPct, extraSpeed);
                    Add(Stat.CastSpeedPlusPct, extraSpeed);
                }
            }
        }
        if (!immuneToAllyBuffs)
        {
            var itemRegeneration = NearbyItemRegeneration(player, at, auraTime, playerReceiver: false);
            Add(Stat.LifeRegenerationRatePerMinutePct, itemRegeneration.LifePerMinutePct);
            Add(Stat.ManaRegenerationRatePlusPct, itemRegeneration.ManaRatePct);
            AddAllyGuardianWarcrySpeed(player, at, auraTime, values);
            var radiant = RadiantEffects(player, at, auraTime);
            if (radiant.Damage > 0) values[RadiantDamage] = radiant.Damage;
            if (radiant.Onslaught) values[Stat.CurrentlyHasOnslaught] = 1;
        }
        return values;
    }
}
