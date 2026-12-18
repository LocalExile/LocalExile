using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    static PlayerMinions.Aura[] DivineSentinelAuras = [];
    sealed record MinionAuraEmitter(Player Owner, PlayerMinions.Minion Source, bool RegisteredAura)
    {
        public PlayerMinions.Aura[] Auras = [];
        public double Until;
        public double RadiusScale;
        public int EnemyCurseEffect, EnemyCurseRadius;
        public readonly HashSet<(uint Recipient, ushort Row)>? PublishedSpectreBuffs = Source.Kind == "Spectre" ? [] : null;
    }
    static readonly RuleTable<GameArea, Dictionary<uint, MinionAuraEmitter>> SharedMinionAuraEmitters = new();
    static readonly RuleTable<MinionAuraEmitter, HashSet<uint>> CancelledLightningGolemWrath = new();

    static bool CancelSharedLightningGolemWrath(Player recipient, uint source, double now)
    {
        if (!SharedMinionAuraEmitters.TryGetValue(recipient.Area, out var emitters)
            || !emitters.TryGetValue(source, out var emitter) || !SharedMinionAuraActive(emitter, now)
            || !emitter.Auras.Any(aura => aura.BuffRow == 676 && ReachesFromMinionAura(emitter, aura, recipient.Id))) return false;
        CancelledLightningGolemWrath.GetOrCreateValue(emitter).Add(recipient.Id);
        RefreshMinionAuraRecipient(emitter, recipient.Id);
        return true;
    }

    static void LoadDivineSentinelAuraData()
    {
        var definitions = ClientTables.TableOrEmpty("BuffDefinitions");
        DivineSentinelAuras = [.. ClientTables.TableOrEmpty("BuffTemplates").Where(row =>
            row.Text("Id")?.StartsWith("DivineSentinelAura", StringComparison.Ordinal) == true).Select(row =>
        {
            int buff = row.Int("BuffDefinitionsKey");
            var stats = definitions[buff].Ints("StatsKeys").Zip(row.Ints("Buff_StatValues"),
                (stat, value) => ((uint)stat + 1, value)).ToArray();
            return new PlayerMinions.Aura(row.Text("Id")!, checked((ushort)buff), row.Int("AuraRadius"), stats)
            { SharesWithAllies = true, BuffValues = [.. stats.Select(stat => unchecked((uint)stat.value))] };
        })];
    }

    static PlayerMinions.Aura? RollDivineSentinelAura(Player owner, GolemState.Golem minion, PlayerMinions.Aura? retained = null)
    {
        string kind = minion.Definition.Kind;
        if (kind is not ("Purity" or "Absolution" or "VaalAbsolution" or "VaalDomination")
            && !kind.StartsWith("Dominating", StringComparison.Ordinal)) return null;
        if (GolemStat(minion.Own, Stat.SummonedSentinelsHaveRandomTemplarAura) == 0) return null;
        var choices = DivineSentinelAuras;
        return retained is { SharesWithAllies: true } ? retained
            : choices.Length > 0 ? choices[AreaRng(owner).Next(choices.Length)] : null;
    }

    static bool SharedMinionAuraActive(MinionAuraEmitter emitter, double now)
    {
        var (owner, source, registered) = emitter;
        // An ally NPC's aura (Einhar's) is the area's, not its owner's (the runner's): it stays while the owner is dead.
        if ((owner.PlayerLife == 0 && source.Kind != AllyNpcKind) || owner.Closed || owner.LeavingArea || source.Monster.Dead || source.Monster.Life == 0
            || now >= emitter.Until || !ReferenceEquals(owner.Area.Monsters.GetValueOrDefault(source.Id), source.Monster)) return false;
        if (source.Kind == "Mercenary")
            return owner.Companion is { } comp && comp.EntityId == source.Id && ReferenceEquals(comp.Monster, source.Monster);
        if (source.Kind == AllyNpcKind) return true;
        if (!registered) return OwnedFighter(owner, source.Id) is { } native && ReferenceEquals(native.Monster, source.Monster);
        if (IsRelicSkill(source.Skill)) return now < source.Until;
        return now < owner.Reservations.Until.GetValueOrDefault(source.Id, owner.Summons.Until.GetValueOrDefault(source.Id))
            && OwnedFighter(owner, source.Id) is { } fighter
            && ReferenceEquals(fighter.Monster, source.Monster)
            && GolemStat(fighter.Own, Stat.SummonedSentinelsHaveRandomTemplarAura) != 0;
    }

    /// <summary>Publishes (or updates) an active companion's shared non-curse auras into <c>SharedMinionAuraEmitters</c>.
    /// Each aura's own increased aura effect (<see cref="PlayerMinions.Aura.OwnAuraEffectPct"/>, e.g. Generosity + gear)
    /// adds linearly with Bestowed Knighthood's <c>permanenet_mercenary_non_curse_aura_effect_+%</c> when
    /// <paramref name="scaleByLuminary"/> is true and the companion is permanent.</summary>
    public static void SyncCompanionSharedAuras(Player owner, ActiveCompanion companion, PlayerMinions.Aura[] auras,
        double now, bool scaleByLuminary = true)
    {
        if (auras.Length == 0 || !CompanionAliveInArea(owner, companion))
        {
            ClearSharedMinionAuras(owner, companion.EntityId);
            return;
        }
        int luminaryPct = scaleByLuminary && companion.IsPermanent ? LuminaryBonusesOf(owner).NonCurseAuraEffectPct : 0;
        var effective = new PlayerMinions.Aura[auras.Length];
        for (int i = 0; i < auras.Length; i++)
        {
            // Bestowed Knighthood ("Non-Curse Auras from your Permanent Mercenary's Skills") never scales item-granted display auras.
            int totalPct = auras[i].IsItemAura ? 0 : auras[i].OwnAuraEffectPct + luminaryPct;
            var scaled = totalPct == 0 ? auras[i] : ScaleCompanionNonCurseAura(auras[i], totalPct);
            effective[i] = scaled with { SharesWithAllies = true, OwnAuraEffectPct = 0 };
        }
        var source = new PlayerMinions.Minion(companion.EntityId, companion.Monster, "Mercenary", "Mercenary")
        {
            Until = double.PositiveInfinity,
        };
        SyncSharedMinionAuras(owner, source, effective, now, double.PositiveInfinity, registered: false);
    }

    /// <summary>Clears any shared non-curse auras published by a companion entity.</summary>
    public static void ClearCompanionSharedAuras(Player owner, uint entityId)
    {
        ClearSharedMinionAuras(owner, entityId);
        SyncCompanionResistanceAuras(owner, entityId, 0, 0);
        ClearAllyEquipmentEnemyAuras(owner, entityId);
    }

    const string AllyNpcKind = "AllyNpc";

    /// <summary>Publishes an allied NPC's aura (Einhar's Boon of the First Ones): a zone following the monster that puts the
    /// aura's buff and stats on the players and allied monsters inside, for as long as the monster stands alive in the
    /// owner's area. Cleared with <see cref="ClearCompanionSharedAuras"/>. In the area's frame.</summary>
    public static void SyncAllyNpcAura(Player owner, uint entityId, SpawnedMonster monster, PlayerMinions.Aura aura, double now)
    {
        var source = new PlayerMinions.Minion(entityId, monster, AllyNpcKind, AllyNpcKind) { Until = double.PositiveInfinity };
        SyncSharedMinionAuras(owner, source, [aura with { SharesWithAllies = true }], now, double.PositiveInfinity, registered: false);
    }

    static void SyncSharedMinionAura(Player owner, PlayerMinions.Minion source, PlayerMinions.Aura aura, double now) =>
        SyncSharedMinionAuras(owner, source, [aura], now, double.PositiveInfinity, registered: true);

    static void SyncSharedMinionAuras(Player owner, PlayerMinions.Minion source, PlayerMinions.Aura[] auras, double now,
        double until, bool registered = false)
    {
        if (owner.Frames.Area is not { } area) return;
        if (auras.Length == 0)
        {
            ClearSharedMinionAuras(owner, source.Id);
            return;
        }
        var emitters = SharedMinionAuraEmitters.GetOrCreateValue(area);
        if (!emitters.TryGetValue(source.Id, out var emitter))
            emitters[source.Id] = emitter = new(owner, source, registered);
        else if (source.Kind == AllyNpcKind
            && (!ReferenceEquals(emitter.Owner, owner) || !ReferenceEquals(emitter.Source.Monster, source.Monster)))
        {
            ClearSharedMinionAuras(owner, source.Id);
            emitters[source.Id] = emitter = new(owner, source, registered);
        }
        emitter.Until = until;
        if (!SharedMinionAuraActive(emitter, now))
        {
            ClearSharedMinionAuras(owner, source.Id);
            return;
        }
        int aoePct = source.Monster.Effects[Stat.BaseSkillAreaOfEffectPlusPct]
            + source.Monster.Effects[Stat.BaseAuraAreaOfEffectPlusPct];
        double radiusScale = Math.Sqrt(Math.Max(0, 1 + aoePct / 100d));
        if (emitter.RadiusScale == radiusScale && SameSharedAuras(emitter.Auras, auras)) return;
        HashSet<EntityId>? changedRecipients = null;
        HashSet<(uint Recipient, ushort Row)>? removedBuffs = null;
        bool removedOnslaught = false;
        foreach (var old in emitter.Auras)
            if (!auras.Any(next => SameSharedAura(old, next)))
            {
                removedOnslaught |= old.EffectId == ForestWarriorOnslaught;
                foreach (var id in ZoneMembers(owner, source.Id, MinionAuraZones, old.BuffRow))
                {
                    if (old.BuffRow != 0)
                    {
                        owner.Area.Buffs.Clear(id.Value, old.BuffRow, source.Id);
                        emitter.PublishedSpectreBuffs?.Remove((id.Value, old.BuffRow));
                        (removedBuffs ??= []).Add((id.Value, old.BuffRow));
                    }
                    (changedRecipients ??= []).Add(id);
                }
            }
        emitter.Auras = auras;
        emitter.RadiusScale = radiusScale;
        var at = source.Monster.Walk.Position(now);
        SyncZones(owner, source.Id, MinionAuraZones,
            auras.Select(aura => ((uint)aura.BuffRow,
                aura.RadiusIncludesSourceArea ? aura.Radius : (int)Math.Round(aura.Radius * radiusScale), at)),
            new(ReachesAlliesBut(owner, 0), new(source.Id), recipient => RefreshMinionAuraRecipient(emitter, recipient.Value)));
        if (removedBuffs is not null)
            foreach (var (recipient, row) in removedBuffs)
                ReconcileMinionAuraBuffRow(area, owner, recipient, row, now);
        if (changedRecipients is not null)
            foreach (var id in changedRecipients) RefreshMinionAuraRecipient(emitter, id.Value, removedOnslaught);
    }

    static bool SameSharedAuras(PlayerMinions.Aura[] a, PlayerMinions.Aura[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!SameSharedAura(a[i], b[i])) return false;
        return true;
    }

    static bool SameSharedAura(PlayerMinions.Aura a, PlayerMinions.Aura b) =>
        a.EffectId == b.EffectId && a.BuffRow == b.BuffRow && a.Radius == b.Radius
        && a.SharesWithAllies == b.SharesWithAllies && a.AffectsSource == b.AffectsSource
        && a.RadiusIncludesSourceArea == b.RadiusIncludesSourceArea
        && a.Stats.SequenceEqual(b.Stats)
        && Equals(a.PoolBonus, b.PoolBonus)
        && (a.BuffValues is null ? b.BuffValues is null : b.BuffValues is not null && a.BuffValues.SequenceEqual(b.BuffValues));

    static void RefreshMinionAuraRecipient(MinionAuraEmitter emitter, uint recipient, bool onslaughtRemoved = false)
    {
        var (owner, source, registered) = emitter;
        if (owner.Frames.Area is not { } area) return;
        double now = AreaTime(owner);
        bool active = SharedMinionAuraActive(emitter, now);
        foreach (var aura in emitter.Auras)
        {
            bool inside = active && ReachesFromMinionAura(emitter, aura, recipient);
            if (registered && recipient == owner.Id) source.OwnerBuff = inside ? (ushort)1 : (ushort)0;
            if (aura.BuffRow != 0) ReconcileMinionAuraBuffRow(area, owner, recipient, aura.BuffRow, now);
        }
        InvalidateMinionAuraRecipient(owner, recipient,
            onslaughtRemoved || emitter.Auras.Any(aura => aura.EffectId == ForestWarriorOnslaught));
    }

    static bool PlayerHasAffectingAuraRow(Player player, ushort buffRow)
    {
        foreach (var aura in player.Auras.Values)
            if (aura.AffectsSelf && aura.BuffRow == buffRow) return true;
        if (!player.Pools.ImmuneToAllyBuffAuras)
            foreach (var aura in player.ReceivedAuras.Values)
                if (aura.BuffRow == buffRow) return true;
        return false;
    }

    static void ReconcileMinionAuraBuffRow(GameArea area, Player context, uint recipient, ushort buffRow, double now)
    {
        if (buffRow == 0 || !SharedMinionAuraEmitters.TryGetValue(area, out var emitters) || emitters.Count == 0) return;
        MinionAuraEmitter? winner = null;
        PlayerMinions.Aura? winnerAura = null;
        long bestStrength = long.MinValue;
        foreach (var entry in emitters.Values)
        {
            if (!SharedMinionAuraActive(entry, now)) continue;
            for (int i = 0; i < entry.Auras.Length; i++)
            {
                var candidate = entry.Auras[i];
                if (candidate.BuffRow != buffRow || !ReachesFromMinionAura(entry, candidate, recipient)) continue;
                long strength = SharedAuraStrength(AuraCatalog.Family(candidate.EffectId), candidate.Stats, candidate.PoolBonus);
                if (winner is null || strength > bestStrength
                    || (strength == bestStrength && entry.Source.Id < winner.Source.Id))
                {
                    winner = entry;
                    winnerAura = candidate;
                    bestStrength = strength;
                }
            }
        }
        if (winner is not null)
        {
            var recipientPlayer = context.Id == recipient ? context : AreaPlayer(context, recipient);
            if (recipientPlayer is not null && PlayerHasAffectingAuraRow(recipientPlayer, buffRow))
            {
                winner = null;
                winnerAura = null;
            }
        }
        foreach (var entry in emitters.Values)
        {
            if (ReferenceEquals(entry, winner))
            {
                entry.PublishedSpectreBuffs?.Add((recipient, buffRow));
                area.Buffs.Keep(recipient, new(buffRow, entry.Source.Id,
                    Values: winnerAura!.BuffValues ?? [.. winnerAura.Stats.Select(stat => unchecked((uint)stat.Value))]));
            }
            else if (entry.PublishedSpectreBuffs?.Remove((recipient, buffRow)) == true
                || area.Buffs.Has(recipient, buffRow, entry.Source.Id))
                area.Buffs.Clear(recipient, buffRow, entry.Source.Id);
        }
    }

    static void ReconcilePlayerMinionAuraBuffs(Player player, double now)
    {
        if (player.Frames.Area is not { } area || !SharedMinionAuraEmitters.TryGetValue(area, out var emitters)
            || emitters.Count == 0) return;
        HashSet<ushort>? rows = null;
        foreach (var entry in emitters.Values)
            for (int i = 0; i < entry.Auras.Length; i++)
                if (entry.Auras[i].BuffRow is not 0 and ushort row) (rows ??= []).Add(row);
        if (rows is null) return;
        foreach (ushort row in rows)
            ReconcileMinionAuraBuffRow(area, player, player.Id, row, now);
    }

    static bool ReachesFromMinionAura(MinionAuraEmitter emitter, PlayerMinions.Aura aura, uint recipient) =>
        (aura.AffectsSource || recipient != emitter.Source.Id)
        && (aura.BuffRow != 676 || !CancelledLightningGolemWrath.TryGetValue(emitter, out var cancelled) || !cancelled.Contains(recipient))
        && InZone(emitter.Owner, emitter.Source.Id, MinionAuraZones, aura.BuffRow, recipient);

    static void ClearSharedMinionAuras(Player owner, uint source)
    {
        if (owner.Frames.Area is not { } area || !SharedMinionAuraEmitters.TryGetValue(area, out var emitters)
            || !emitters.Remove(source, out var emitter)) return;
        double now = AreaTime(owner);
        if (emitter.EnemyCurseEffect != 0) SyncGuardianCurseAura(emitter, 0, now);
        emitter.Source.OwnerBuff = 0;
        var recipients = new HashSet<EntityId>();
        HashSet<(uint Recipient, ushort Row)>? clearedBuffs = null;
        foreach (var aura in emitter.Auras)
            foreach (var recipient in ZoneMembers(owner, source, MinionAuraZones, aura.BuffRow))
            {
                if (aura.BuffRow != 0)
                {
                    area.Buffs.Clear(recipient.Value, aura.BuffRow, source);
                    emitter.PublishedSpectreBuffs?.Remove((recipient.Value, aura.BuffRow));
                    (clearedBuffs ??= []).Add((recipient.Value, aura.BuffRow));
                }
                recipients.Add(recipient);
            }
        DropZones(owner, source, MinionAuraZones);
        if (clearedBuffs is not null)
            foreach (var (recipient, row) in clearedBuffs)
                ReconcileMinionAuraBuffRow(area, owner, recipient, row, now);
        bool onslaught = emitter.Auras.Any(aura => aura.EffectId == ForestWarriorOnslaught);
        foreach (var recipient in recipients) InvalidateMinionAuraRecipient(owner, recipient.Value, onslaught);
    }

    static void InvalidateMinionAuraRecipient(Player owner, uint recipient, bool onslaught)
    {
        if ((owner.Id == recipient ? owner : AreaPlayer(owner, recipient)) is not { } player) return;
        if (onslaught)
        {
            UpdateSpectreOnslaught(player);
            MarkPlayerStats(player, PlayerStatStep.Onslaught);
        }
        player.Minions.StatRevision++;
        player.AuraStatsDirty = true;
        MarkPlayerStats(player, PlayerStatStep.Auras);
        player.Pools = BuildPoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
        PresentNearby(player);
    }

    static IEnumerable<PlayerMinions.Aura> SharedMinionAurasReaching(Player recipient, uint id)
    {
        if (recipient.Frames.Area is not { } area || !SharedMinionAuraEmitters.TryGetValue(area, out var emitters) || emitters.Count == 0)
            return [];
        double now = AreaTime(recipient);
        return emitters.Values.Where(entry => SharedMinionAuraActive(entry, now))
            .SelectMany(entry => entry.Auras.Where(aura => ReachesFromMinionAura(entry, aura, id)));
    }

    static bool PlayerAuraAtLeastAsStrong(Player player, PlayerMinions.Aura minion, IEnumerable<AuraCatalog.Aura> auras, int effect)
    {
        string family = AuraCatalog.Family(minion.EffectId);
        var same = auras.Where(a => AuraCatalog.Family(a.EffectId) == family)
            .Select(a => a.CommanderAttackCastSpeedPct == 0 && a.CommanderElementalResistancePct == 0
                && a.CommanderDamagePct == 0 && a.AllyAuraAttackCastSpeedPct == 0
                ? a
                : a with
                {
                    CommanderAttackCastSpeedPct = 0,
                    CommanderElementalResistancePct = 0,
                    CommanderDamagePct = 0,
                    AllyAuraAttackCastSpeedPct = 0,
                })
            .ToArray();
        if (same.Length == 0) return false;
        var playerRaw = AuraCatalog.RawStats(same, effect, SkillsFor(player), Stats).ToArray();
        if (family == "Smite")
        {
            var temporary = new Dictionary<uint, int>();
            WithTemporaryAuraStats(same, effect, temporary);
            return temporary.Values.Sum(value => (long)value) >= minion.Stats.Sum(s => (long)s.Value);
        }
        var playerPool = AuraCatalog.Bonus(same, effect, SkillsFor(player), Stats);
        return SharedAuraStrength(family, playerRaw, playerPool) >= SharedAuraStrength(family, minion.Stats, minion.PoolBonus);
    }

    /// <summary>Compares two instances of the same aura family using the family's primary stat (covering both
    /// <see cref="AuraCatalog.Bonus"/> pool stats and <see cref="AuraCatalog.RawStats"/>), falling back to total
    /// stat sum for unfamiliar/custom auras so empty RawStats defence/resistance auras never tie at 0.</summary>
    static long SharedAuraStrength(string family, IReadOnlyList<(uint Key, int Value)> stats, CharacterStats.Bonus? pool)
    {
        long Raw(uint key)
        {
            long sum = 0;
            for (int i = 0; i < stats.Count; i++)
                if (stats[i].Key == key) sum += stats[i].Value;
            return sum;
        }
        return family switch
        {
            "Determination" => pool is not null ? (long)pool.ArmourMorePct * 10000 + (long)pool.Armour : Raw(Stat.BasePhysicalDamageReductionRating),
            "Grace" => pool is not null ? (long)pool.EvasionMorePct * 10000 + (long)pool.Evasion : Raw(Stat.BaseEvasionRating),
            "Discipline" => pool is not null && pool.EnergyShield > 0 ? pool.EnergyShield : Raw(Stat.BaseMaximumEnergyShield),
            "PurityOfElements" => pool is not null ? pool.FireResistance : Raw(Stat.BaseResistAllElementsPct),
            "PurityOfFire" => pool is not null ? pool.FireMaxResistance * 1000L + pool.FireResistance : Raw(Stat.BaseFireDamageResistancePct),
            "PurityOfIce" => pool is not null ? pool.ColdMaxResistance * 1000L + pool.ColdResistance : Raw(Stat.BaseColdDamageResistancePct),
            "PurityOfLightning" => pool is not null ? pool.LightningMaxResistance * 1000L + pool.LightningResistance : Raw(Stat.BaseLightningDamageResistancePct),
            "Precision" => pool is not null ? pool.CriticalStrikeChancePct * 10000 + pool.Accuracy : Raw(Stat.CriticalStrikeChancePlusPct),
            "Haste" => pool is not null ? pool.AttackSpeedPct * 1000L + pool.MovementVelocityPct + Raw(Stat.CastSpeedPlusPct) : Raw(Stat.CastSpeedPlusPct),
            "Zealotry" => Raw(Stat.SpellDamageAuraSpellDamagePlusPctFinal) * 10000 + Raw(Stat.SpellCriticalStrikeChancePlusPct),
            "Hatred" => Raw(Stat.PhysicalDamagePctToAddAsCold),
            "Wrath" => Raw(Stat.WrathAuraSpellLightningDamagePlusPctFinal) * 10000 + Raw(Stat.AttackMaximumAddedLightningDamage),
            "Anger" => Raw(Stat.AttackMaximumAddedFireDamage) + Raw(Stat.SpellMaximumAddedFireDamage),
            "Envy" => Raw(Stat.AttackMaximumAddedChaosDamage) + Raw(Stat.SpellMaximumAddedChaosDamage),
            "Malevolence" => Raw(Stat.DeliriumAuraDamageOverTimePlusPctFinal) * 10000 + Raw(Stat.SkillEffectDurationPlusPct),
            "Clarity" => Raw(Stat.BaseManaRegenerationRatePerMinute),
            "Vitality" => Raw(Stat.BaseLifeRegenerationRatePerMinute),
            "AegisOfTheSea" => -Raw(Stat.ColdDamageTakenPlusPct),
            _ => stats.Sum(s => (long)s.Value),
        };
    }
}
