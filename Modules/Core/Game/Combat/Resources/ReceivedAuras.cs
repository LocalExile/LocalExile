using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // The zones of the auras a player shares (one per aura skill), around them, reaching the other players and the
    // friendly monsters: an ally coming in or going out presents its auras again (a minion: its owner's stats).
    const ZoneKind SharedAuraZones = ZoneKind.SharedAuras;

    const int UniqueHelmetAuraRadius = 60;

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

    static IEnumerable<SharedAura> SharedEquipmentAndAscendancyAuras(Player player)
    {
        if (player.PlayerLife == 0 || InTown(player)) yield break;
        var (_, resistance, damage) = CommanderOfDarkness(StatSourceValues(player));
        if (resistance > 0 || damage > 0)
            yield return new(new(ushort.MaxValue, -1, AuraCatalog.CommanderProximity, "Commander of Darkness",
                0, 0, 0, 0, CommanderElementalResistancePct: resistance, CommanderDamagePct: damage), AuraCatalog.BaseRadius, 0);

        if (ActiveUniqueHelmet(player) is not { } helmet) yield break;
        var mods = ItemsFor(player).Mods;
        var damageFromSockets = new Dictionary<uint, int>();
        EmptySocketPools.ApplyItemSocketScaling([helmet], mods, damageFromSockets);
        if (damageFromSockets.Count > 0)
            yield return new(new(ushort.MaxValue - 1, -1, AuraCatalog.TyrantCrownAlly, "Crown of the Tyrant",
                0, 0, 0, 0, SkillStats: [.. damageFromSockets.Select(x => (x.Key, x.Value))]), UniqueHelmetAuraRadius, 0);

        var stats = PlainItemSum(helmet, mods);
        int PerHundred(uint stat, int attribute) => ActorScale.Saturate((long)stats.GetValueOrDefault(stat) * (attribute / 100));
        int block = PerHundred(Stat.DominanceAdditionalBlockPctOnNearbyAlliesPer100Strength, player.Pools.Strength);
        int critical = PerHundred(Stat.DominanceCriticalStrikeMultiplierPlusOnNearbyAlliesPer100Dexterity, player.Pools.Dexterity);
        int cast = PerHundred(Stat.DominanceCastSpeedPlusPctOnNearbyAlliesPer100Intelligence, player.Pools.Intelligence);
        if (block != 0 || critical != 0 || cast != 0)
            yield return new(new(ushort.MaxValue - 2, -1, AuraCatalog.TribunalAlly, "Mask of the Tribunal", 0, 0, 0, 0,
                SkillStats: [(Stat.AdditionalBlockPct, block), (Stat.BaseCriticalStrikeMultiplierPlus, critical),
                    (Stat.BaseCastSpeedPlusPct, cast)]), UniqueHelmetAuraRadius, 0);
    }

    static int SharedSkillAuraEffect(Player player) => ActorScale.Saturate((long)player.Pools.AuraEffectPct
        - StatSourceValues(player).GetValueOrDefault(Stat.AuraEffectOnSelfFromYourSkillsPlusPct));

    static bool NonCurseAurasOnlyReachLinks(Player player) =>
        StatSourceValues(player).GetValueOrDefault(Stat.NonCurseAurasOnlyApplyToYouAndLinkedTargets) != 0;

    static readonly SharedAura PerquilLuck = new(new(ushort.MaxValue - 4, -1,
        AuraCatalog.PerquilAllyLuck, "Perquil's Toe", 0, 1175, 0, 0), 50, 0);

    const int GarbCriticalTemplate = 285, GarbAllySpeedTemplate = 286;
    const ushort GarbCriticalBuff = 1290;
    static readonly SharedAura GarbAllySpeed = new(new(ushort.MaxValue - 3, -1,
        AuraCatalog.GarbAllySpeed, "Garb of the Ephemeral", 0, 1291, 0, 0), 50, 0);

    static bool HasActiveGarbAura(Player player, int template)
    {
        if (player is not { PlayerLife: > 0, Closed: false, LeavingArea: false } || InTown(player)
            || ItemsOf(player).Items(PlayerInventories.BodyArmour) is not [var armour, ..]
            || armour.Item.Rarity != ItemRarity.Unique || IsInactive(player, armour.Id)) return false;
        var mods = ItemsFor(player).Mods;
        foreach (var mod in ItemModStats.AllMods(armour.Item))
            if (mods.ByHash(mod.Hash)?.BuffTemplate == template && mod.Values is [> 0, ..]) return true;
        return false;
    }

    static bool HasPerquilAllyLuck(Player player)
    {
        if (player.PlayerLife == 0 || InTown(player)
            || ItemsOf(player).Items(PlayerInventories.Amulet) is not [var amulet, ..]
            || amulet.Item.Rarity != ItemRarity.Unique || IsInactive(player, amulet.Id)
            || ItemsFor(player).Mods.ById("UniqueNearbyAlliesAreLuckyDisplay") is not { } source) return false;
        foreach (var mod in ItemModStats.AllMods(amulet.Item))
            if (mod.Hash == source.Hash && mod.Values is [> 0, ..]) return true;
        return false;
    }

    static void SyncSharedAuraZones(Player player, IReadOnlyList<SharedAura> shared)
    {
        bool linkedOnly = NonCurseAurasOnlyReachLinks(player);
        var ordinary = shared.Where(aura => !linkedOnly || !SharedPlayerAura(aura.Aura.EffectId));
        SyncZones(player, player.Id, SharedAuraZones, ordinary.Select(a => ((uint)a.Aura.SkillId, a.Radius, default((int, int)))),
            new(ReachesAlliesBut(player, player.Id), new EntityId(player.Id), id =>
            {
                if (AreaPlayer(player, id.Value) is { } ally) PresentNearby(ally);
                else PresentStats(player);
            }));
    }

    // Whether a player's shared aura reaches the entity.
    static bool SharedAuraReaches(Player player, uint owner, ushort skill, uint id) => InZone(player, owner, SharedAuraZones, skill, id);

    // Several copies of one aura do not stack. External snapshots retain the caster's effect,
    // never the receiving player's aura-effect modifier; Generosity still reaches nearby allies.
    public static List<AuraCatalog.Aura> AffectingAuras(Player player) => player.Auras.Values.Where(a => a.AffectsSelf)
        .Concat(player.Pools.ImmuneToAllyBuffAuras ? [] : player.ReceivedAuras.Values).ToList();

    static byte[][] ReconcileReceivedAuraRecordsLocked(Player player)
    {
        var desired = player.PlayerLife == 0 || InTown(player) || player.Pools.ImmuneToAllyBuffAuras
            ? [] : player.Instance.PlayersExcept(player.Id)
            .Where(p => p.PlayerLife > 0).SelectMany(p => p.SharedAuras.Where(a => SharedAuraReaches(player, p.Id, a.Aura.SkillId, player.Id))
                .Select(a => (Key: (p.Id, a.Aura.SkillId), Aura: a.Aura with { SourceBuff = null,
                    AffectsSelf = true, ExternalEffectPct = a.Effect }))).ToDictionary(p => p.Key, p => p.Aura);
        var packets = new List<byte[]>();
        var previousAvian = player.ReceivedAuras.Values.Select(a => a.EffectId).ToHashSet();
        bool changed = false;
        foreach (var (key, old) in player.ReceivedAuras.ToArray())
        {
            // Peer snapshots can recreate the stat array without changing the received effect.
            if (desired.TryGetValue(key, out var next)
                && next with { Buff = old.Buff, SkillStats = old.SkillStats } == old
                && (ReferenceEquals(next.SkillStats, old.SkillStats)
                    || next.SkillStats is { } stats && old.SkillStats is { } oldStats && stats.SequenceEqual(oldStats)))
                continue;
            if (old.BuffRow != 0) player.Area.Buffs.Clear(player.Id, old.BuffRow, key.Item1);
            player.ReceivedAuras.Remove(key); changed = true;
        }
        foreach (var (key, candidate) in desired)
        {
            if (player.ReceivedAuras.ContainsKey(key)) continue;
            player.ReceivedAuras[key] = candidate; changed = true;
            // A received buff has no cancellation association with an unrelated local skill id; its source is the caster.
            if (candidate.BuffRow != 0) player.Area.Buffs.Set(player.Id, new(candidate.BuffRow, key.Item1));
        }
        if (changed)
        {
            foreach (string gained in player.ReceivedAuras.Values.Select(a => a.EffectId).Distinct()
                         .Where(id => id is "AvianMightShared" or "AvianFlightShared" && !previousAvian.Contains(id)))
                QueueTwisterGainLocked(player);
            player.AuraStatsDirty = true;
            MarkPlayerStats(player, PlayerStatStep.Auras);
            MarkPlayerStats(player, PlayerStatStep.VaalAura);
            MarkPlayerStats(player, PlayerStatStep.Auras);
            player.Pools = BuildPoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
        }
        return [.. packets];
    }

    public static Dictionary<uint, int> MinionAuraStats(Player player, GolemState.Golem minion)
    {
        bool linkedOnly = player.Auras.Count > 0 && NonCurseAurasOnlyReachLinks(player);
        bool linked = linkedOnly && minion.Monster is not null && ActiveMinionLink(player, minion, AreaTime(player)) is not null;
        int ownMinionEffect = StatSourceValues(player).GetValueOrDefault(Stat.MinionsHaveNonCurseAuraEffectPlusPctFromParentSkills);
        var values = AllyAuraValues(player, minion.Id, minion.Monster, linkedOnly, linked, ownMinionEffect, out var at, out double auraTime);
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
            AddMinionNecromancerCorpseAuras(player, minion, values, auraTime);
            AddSpectreSkeletonDamage(player, minion, values, auraTime);
        }
        var fortAlly = MinionAllyFortificationLocked(player, minion, at, auraTime);
        Add(Stat.BaseCriticalStrikeMultiplierPlus, fortAlly.KingmakerCritMulti);
        AddMinionSigilLightning(player, at, auraTime, values);
        return values;
    }

    static void AddMinionWarcryStats(GameArea area, SpawnedMonster monster, uint id, double now, Dictionary<uint, int> values)
    {
        if (!MinionWarcryGrants.TryGetValue(monster, out var cries)) return;
        for (int i = cries.Count - 1; i >= 0; i--)
        {
            var cry = cries[i];
            if (cry.Area == area && cry.Until > now && !monster.Dead) continue;
            if (cry.Area == area) area.Buffs.Clear(id, cry.Row, cry.Source);
            cries.RemoveAt(i);
        }
        if (cries.Count == 0) MinionWarcryGrants.Remove(monster);
        else AddWarcryStats(cries, area, now, values);
    }

    /// <summary>The aura stats a Mercenary (an ally, not a minion) receives where it stands: every non-curse aura of its
    /// owner and of the other players whose radius reaches it, at the caster's own aura effect, as a minion gets them
    /// but without the minion-only aura effect and the minion-only sources.
    /// <paramref name="icons"/> is each player aura reaching it, by buff row and caster, for its buff bar.</summary>
    public static Dictionary<uint, int> AllyAuraStats(Player player, uint id, SpawnedMonster body, out List<(ushort Row, uint Source)> icons)
    {
        // shortcut: under "non-curse auras only apply to you and linked targets" a Mercenary is never counted as linked;
        // read the Luminary link to it here when that keystone and link skills meet.
        bool linkedOnly = player.Auras.Count > 0 && NonCurseAurasOnlyReachLinks(player);
        icons = [];
        if (player.PlayerLife > 0 && !InTown(player) && !linkedOnly && !player.Pools.BuffAurasDoNotReachAllies)
            foreach (var a in player.Auras.Values)
                if (!a.SelfOnly && SharedPlayerAura(a.EffectId) && SharedAuraReaches(player, player.Id, a.SkillId, id))
                    icons.Add((a.BuffRow, player.Id));
        if (player.PlayerLife > 0)
            foreach (var aura in player.SharedAuras)
                if ((aura == PerquilLuck || aura == GarbAllySpeed)
                    && SharedAuraReaches(player, player.Id, aura.Aura.SkillId, id))
                    icons.Add((aura.Aura.BuffRow, player.Id));
        foreach (var p in player.Instance.PlayersExcept(player.Id).Where(p => p.PlayerLife > 0))
            foreach (var a in p.SharedAuras)
                if (a.Aura.BuffRow != 0 && SharedAuraReaches(player, p.Id, a.Aura.SkillId, id)) icons.Add((a.Aura.BuffRow, p.Id));
        return AllyAuraValues(player, id, body, linkedOnly, linked: false, ownEffect: 0, out _, out _);
    }

    // The auras reaching an allied body (a minion, or a Mercenary): its owner's whose zone holds it (a body-less minion stands
    // with its owner, so all of his), the other players', their raw and temporary stats, the selected minion-aura stats, the
    // aura bonuses and the owner's Commander of Darkness when near.
    static Dictionary<uint, int> AllyAuraValues(Player player, uint id, SpawnedMonster? body, bool linkedOnly, bool linked,
        int ownEffect, out (int X, int Y) at, out double auraTime)
    {
        bool Reaches(uint owner, ushort skill) => body is null ? owner == player.Id : SharedAuraReaches(player, owner, skill, id);
        var skills = SkillsFor(player);
        bool active = player.PlayerLife > 0 && !InTown(player);
        int sharedEffect = active && player.Auras.Count > 0 ? SharedSkillAuraEffect(player) : 0;
        var own = !active ? [] : player.Auras.Values
            .Where(a => !a.SelfOnly && SharedPlayerAura(a.EffectId) && (linkedOnly ? linked : Reaches(player.Id, a.SkillId)))
            .Select(a => a with { AffectsSelf = true, ExternalEffectPct = ActorScale.Saturate((long)sharedEffect
                + a.SupportEffectPct + ownEffect) });
        if (player.Pools.BuffAurasDoNotReachAllies) own = [];
        var directAvian = player.Pools.BuffAurasDoNotReachAllies ? [] : SharedAvianAuras(player).Where(a => Reaches(player.Id, a.Aura.SkillId))
            .Select(a => a.Aura with { ExternalEffectPct = ActorScale.Saturate((long)a.Effect + ownEffect) });
        var ownHelmet = player.SharedAuras
            .Where(a => (a.Aura.EffectId is AuraCatalog.TyrantCrownAlly or AuraCatalog.TribunalAlly) && Reaches(player.Id, a.Aura.SkillId))
            .Select(a => a.Aura);
        var auras = own.Concat(directAvian).Concat(ownHelmet).Concat(player.Instance.PlayersExcept(player.Id).Where(p => p.PlayerLife > 0)
                .SelectMany(p => p.SharedAuras.Where(a => Reaches(p.Id, a.Aura.SkillId))
                    .Select(a => a.Aura with { AffectsSelf = true, ExternalEffectPct = a.Effect })))
            .ToList();
        if (player.PlayerLife > 0)
            foreach (var aura in player.SharedAuras)
                if ((aura == PerquilLuck || aura == GarbAllySpeed) && Reaches(player.Id, aura.Aura.SkillId))
                    auras.Add(aura.Aura);
        var shared = SelectMinionAuras(player, id, auras, 0);
        var values = AuraCatalog.RawStats(auras, 0, skills, Stats).ToDictionary(p => p.Key, p => p.Value);
        if (body is not null)
        {
            body.ReceivedActionFloor = values.GetValueOrDefault(Stat.ActionSpeedCannotBeReducedBelowBase) != 0;
            AddMinionWarcryStats(player.Area, body, id, AreaTime(player), values);
        }
        WithTemporaryAuraStats(auras, 0, values);
        foreach (string ailment in new[] { "ignite", "freeze", "chill", "shock", "scorch", "brittle", "sap" })
            if (values.GetValueOrDefault(Stat.Of($"base_immune_to_{ailment}")) != 0) values[Stat.Of($"immune_to_{ailment}")] = 1;
        var bonus = AuraCatalog.Bonus(auras, 0, skills, Stats);
        bonus = WithTemporaryAuraBonus(auras, 0, bonus);
        void Add(uint name, decimal raw)
        {
            int value = (int)Math.Clamp(raw, int.MinValue, int.MaxValue);
            if (value != 0) values[name] = values.GetValueOrDefault(name) + value;
        }
        foreach (var aura in shared)
            foreach (var (stat, value) in aura.Stats) Add(stat, value);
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
        at = body?.Walk.Position(auraTime) ?? player.Walk.Position(auraTime);
        if (player.PlayerLife > 0 && !InTown(player)
            && (body is null || Dist(at, player.Walk.Position(auraTime)) <= AuraCatalog.BaseRadius))
        {
            var (_, ownCommanderRes, ownCommanderDamage) = CommanderOfDarkness(StatSourceValues(player));
            if (ownCommanderRes > 0 || ownCommanderDamage > 0)
            {
                int auraRes = 0, auraDmg = 0;
                foreach (var a in auras)
                    if (AuraCatalog.CommanderEligible(a, skills))
                    {
                        auraRes = Math.Max(auraRes, a.CommanderElementalResistancePct);
                        auraDmg = Math.Max(auraDmg, a.CommanderDamagePct);
                    }
                if (ownCommanderRes > auraRes)
                {
                    int extraRes = ownCommanderRes - auraRes;
                    Add(Stat.BaseFireDamageResistancePct, extraRes);
                    Add(Stat.BaseColdDamageResistancePct, extraRes);
                    Add(Stat.BaseLightningDamageResistancePct, extraRes);
                }
                if (ownCommanderDamage > auraDmg) Add(Stat.DamagePlusPct, ownCommanderDamage - auraDmg);
            }
        }
        var itemRegeneration = NearbyItemRegeneration(player, at, auraTime, playerReceiver: false);
        Add(Stat.LifeRegenerationRatePerMinutePct, itemRegeneration.LifePerMinutePct);
        Add(Stat.ManaRegenerationRatePlusPct, itemRegeneration.ManaRatePct);
        AddAllyGuardianWarcrySpeed(player, at, auraTime, values);
        return values;
    }
}
