using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static readonly RuleTable<Player, MapThornsWindow> PlayerMapThornsReceived = new();

    static readonly (DamageType Type, uint Flat, uint Min, uint Max)[] MeleeThornsStats =
    [
        (DamageType.Physical, Stat.PhysicalDamageToReturnToMeleeAttacker, Stat.MinimumPhysicalDamageToReturnToMeleeAttacker, Stat.MaximumPhysicalDamageToReturnToMeleeAttacker),
        (DamageType.Fire, Stat.FireDamageToReturnToMeleeAttacker, Stat.MinimumFireDamageToReturnToMeleeAttacker, Stat.MaximumFireDamageToReturnToMeleeAttacker),
        (DamageType.Cold, Stat.ColdDamageToReturnToMeleeAttacker, Stat.MinimumColdDamageToReturnToMeleeAttacker, Stat.MaximumColdDamageToReturnToMeleeAttacker),
        (DamageType.Lightning, Stat.LightningDamageToReturnToMeleeAttacker, Stat.MinimumLightningDamageToReturnToMeleeAttacker, Stat.MaximumLightningDamageToReturnToMeleeAttacker),
        (DamageType.Chaos, Stat.ChaosDamageToReturnToMeleeAttacker, Stat.MinimumChaosDamageToReturnToMeleeAttacker, Stat.MaximumChaosDamageToReturnToMeleeAttacker),
    ];

    /// <summary>Builds the raw melee thorns damage packet from both flat (<c>*_damage_to_return_to_melee_attacker</c>)
    /// and ranged (<c>minimum/maximum_*_damage_to_return_to_melee_attacker</c>) player stats.
    /// Pass <paramref name="panelResolved"/> = <c>true</c> for <c>PlayerStatValues</c> snapshots where
    /// <c>PanelStats.Compute</c> has already folded the flat thorns stats into the minimum/maximum totals.</summary>
    public static DamagePacket BuildMeleeThornsPacket(IReadOnlyDictionary<uint, int> stats, Func<Random> rngFactory,
        bool panelResolved = false)
    {
        var raw = DamagePacket.Empty;
        Random? rng = null;
        for (int i = 0; i < MeleeThornsStats.Length; i++)
        {
            var (type, flatStat, minStat, maxStat) = MeleeThornsStats[i];
            int flat = panelResolved ? 0 : Math.Max(0, stats.GetValueOrDefault(flatStat));
            int lo = Math.Max(0, stats.GetValueOrDefault(minStat));
            int hi = Math.Max(lo, stats.GetValueOrDefault(maxStat));
            int rolled = lo == hi ? lo : lo + (rng ??= rngFactory()).Next(hi - lo + 1);
            long total = (long)flat + rolled;
            if (total > 0)
            {
                int dmg = ActorScale.Saturate(total);
                raw = raw.Add(type, new(dmg, dmg));
            }
        }
        return raw;
    }

    static void ApplyMeleeThornsToMonsterLocked(Player player, uint id, SpawnedMonster m,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable
            || m.Effects[Stat.BaseCannotBeDamaged] > 0 || m.Effects[Stat.ImmuneToReflectedDamage] != 0)
            return;
        var raw = BuildMeleeThornsPacket(stats, () => AreaRng(player), panelResolved: true);
        if (raw.MaxTotal <= 0) return;

        bool physImmune = m.Effects[Stat.CannotTakeReflectedPhysicalDamage] != 0
            || m.Effects[Stat.VirtualCannotTakeReflectedPhysicalDamage] != 0;
        bool elemImmune = m.Effects[Stat.CannotTakeReflectedElementalDamage] != 0
            || m.Effects[Stat.VirtualCannotTakeReflectedElementalDamage] != 0;
        int genericTaken = m.Effects[Stat.ReflectDamageTakenPlusPct];
        int physTaken = m.Effects[Stat.PhysicalReflectDamageTakenPlusPct];
        int elemTaken = m.Effects[Stat.ElementalReflectDamageTakenPlusPct];
        if (physImmune || elemImmune || genericTaken != 0 || physTaken != 0 || elemTaken != 0)
        {
            raw = raw.Select((type, range) =>
            {
                if (type == DamageType.Physical && physImmune) return default;
                if (DamageTypes.IsElemental(type) && elemImmune) return default;
                int extra = genericTaken + (type == DamageType.Physical ? physTaken
                    : DamageTypes.IsElemental(type) ? elemTaken : 0);
                return extra == 0 ? range : range.Scale(Math.Max(0, 1 + extra / 100d));
            });
            if (raw.MaxTotal <= 0) return;
        }

        // Reflected thorns damage: mitigated by monster resistances (no penetration), PDR/armour, and damage taken;
        // does not crit, trigger leech, inflict ailments, or re-reflect.
        var resisted = MitigateMonsterHit(m, raw, now, default);
        int totalDamage = MonsterTakesMitigated(m, resisted, spell: false, now);
        if (totalDamage <= 0) return;
        int chaosDamage = MonsterHitChaosDamage(m, resisted, spell: false, now, totalDamage);
        int afterShell = AbsorbSomaticShell(m, totalDamage, ref chaosDamage, now, bypassesShell: false);
        int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, m, afterShell, chaosDamage, now);
        if (lifeDamage <= 0) return;
        uint before = m.Life;
        (m.Life, bool stageStarts) = TakeOwnerDamageLocked(player, m, lifeDamage);
        if (m.Kit.Count > 0) BossKits.TakeDamage(m, (long)before - m.Life);
        if (stageStarts) CommitBossStage(player, id, m, now);
        if (m.Life == 0)
        {
            m.Overkill = (int)Math.Clamp((long)lifeDamage - before, 0, int.MaxValue);
            m.Aggro = false;
            m.Dead = true;
            CleanupDeadMonsterLocked(player.Area, id, m);
            CollectVaalSoulAtDeathLocked(player, m);
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            player.KillShares.Enqueue(_ => MonsterKilled(player, id, m, byHit: false));
        }
    }

    static bool PunishmentCastReflectImmune(Player player, IReadOnlyDictionary<uint, int> playerStats, double now) =>
        playerStats.GetValueOrDefault(Stat.ImmuneToReflectDamageIfCastPunishmentInPast10Seconds) != 0
        && player.RecentEvents.Happened(StatConditions.CastEventKey("punishment", CurseCastHistorySeconds), now);

    /// <summary>Whether the player is completely immune to reflected damage of <paramref name="type"/>.</summary>
    public static bool IsPlayerReflectImmune(Player player, DamageType type, IReadOnlyDictionary<uint, int> playerStats,
        double now, IReadOnlyDictionary<uint, int>? skillStats = null, bool critical = false)
    {
        if (player.Immune || playerStats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0
            || playerStats.GetValueOrDefault(Stat.ImmuneToReflectedDamage) != 0
            || playerStats.GetValueOrDefault(Stat.MapPlayersCannotTakeReflectedDamage) != 0
            || (MapModsOf(player)?.Get(Stat.MapPlayersCannotTakeReflectedDamage) ?? 0) != 0
            || PunishmentCastReflectImmune(player, playerStats, now)
            || playerStats.GetValueOrDefault(Stat.DamageCannotBeReflected) != 0
            || playerStats.GetValueOrDefault(Stat.VirtualDamageCannotBeReflected) != 0
            || (skillStats?.GetValueOrDefault(Stat.DamageCannotBeReflected) ?? 0) != 0
            || critical && (playerStats.GetValueOrDefault(Stat.CriticalStrikeDamageCannotBeReflected) != 0
                || (skillStats?.GetValueOrDefault(Stat.CriticalStrikeDamageCannotBeReflected) ?? 0) != 0))
            return true;
        if (type == DamageType.Physical)
            return playerStats.GetValueOrDefault(Stat.CannotTakeReflectedPhysicalDamage) != 0
                || playerStats.GetValueOrDefault(Stat.VirtualCannotTakeReflectedPhysicalDamage) != 0;
        if (DamageTypes.IsElemental(type))
            return playerStats.GetValueOrDefault(Stat.CannotTakeReflectedElementalDamage) != 0
                || playerStats.GetValueOrDefault(Stat.VirtualCannotTakeReflectedElementalDamage) != 0
                || playerStats.GetValueOrDefault(Stat.ElementalDamageCannotBeReflected) != 0
                || (skillStats?.GetValueOrDefault(Stat.ElementalDamageCannotBeReflected) ?? 0) != 0;
        return false;
    }

    static long RingSlotReflectReductionPct(Player player, byte row, byte otherRow, uint stat)
    {
        if (Items is null) return 0;
        var items = ItemsOfUnread(player);
        var mods = ItemsFor(player).Mods;
        long total = 0;
        var list = items.Items(row);
        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (IsInactive(player, entry.Id)) continue;
            total -= ItemModStats.LocalValue(entry.Item, mods, stat);
            if (ReflectsOtherRing(entry.Item, mods))
            {
                var otherList = items.Items(otherRow);
                for (int j = 0; j < otherList.Count; j++)
                {
                    var other = otherList[j];
                    if (IsInactive(player, other.Id) || ReflectsOtherRing(other.Item, mods)) continue;
                    total -= ItemModStats.LocalValue(other.Item, mods, stat);
                }
            }
        }
        return total;
    }

    static long ActiveFlaskReflectReductionPct(Player player, IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        if (!player.UtilityFlaskEffects.Any) return 0;
        long total = 0;
        double mapMultiplier = MapFlaskEffectMultiplier(player);
        int playerLevel = player.Pools.Level;
        int CharStat(uint key) => playerStats.GetValueOrDefault(key);
        foreach (var effect in player.UtilityFlaskEffects.All())
        {
            if (effect.Started > now || now >= effect.Ends || effect.LocalStats is null) continue;
            int raw = effect.LocalStats.GetValueOrDefault(Stat.LocalFlaskMinusPctOfYourDamageCannotBeReflected);
            if (raw == 0) continue;
            double scale = FlaskEffectScaling.Multiplier(CharStat, playerLevel,
                effect.LocalStats.GetValueOrDefault(Stat.LocalFlaskEffectPlusPct), 0, mapMultiplier);
            total += UtilityFlasks.Scale(-raw, scale);
        }
        return total;
    }

    /// <summary>Percentage (0..100) of <paramref name="type"/> reflected damage prevented by player reflect mitigation
    /// (Punishment 10s Balance of Terror, masteries, Watcher's Eye, Sibyl's Lament, Cinderswallow Urn, cannot-reflect).</summary>
    public static int PlayerReflectReductionPct(Player player, DamageType type, IReadOnlyDictionary<uint, int> playerStats,
        double now, IReadOnlyDictionary<uint, int>? skillStats = null, bool critical = false)
    {
        if (IsPlayerReflectImmune(player, type, playerStats, now, skillStats, critical))
            return 100;
        long reduction = playerStats.GetValueOrDefault(Stat.PctOfYourDamageCannotBeReflected)
            + (long)playerStats.GetValueOrDefault(Stat.PctOfYourAndYourMinionsDamageCannotBeReflected)
            - playerStats.GetValueOrDefault(Stat.MinusPctOfYourDamageCannotBeReflected)
            - (skillStats?.GetValueOrDefault(Stat.MinusPctOfYourDamageCannotBeReflected) ?? 0);
        long flask = ActiveFlaskReflectReductionPct(player, playerStats, now);
        reduction += flask != 0 ? flask
            : -(long)playerStats.GetValueOrDefault(Stat.LocalFlaskMinusPctOfYourDamageCannotBeReflected);
        if (type == DamageType.Physical)
        {
            reduction += playerStats.GetValueOrDefault(Stat.PctOfYourPhysicalDamageCannotBeReflected)
                + (long)playerStats.GetValueOrDefault(Stat.PctOfYourAndYourMinionsPhysicalDamageCannotBeReflected)
                + playerStats.GetValueOrDefault(Stat.VirtualPctOfYourPhysicalDamageCannotBeReflected)
                - playerStats.GetValueOrDefault(Stat.MinusPctOfYourAndYourMinionsPhysicalDamageCannotBeReflected);
            long ring = RingSlotReflectReductionPct(player, RightRing, LeftRing,
                Stat.LocalRightRingSlotMinusPctOfYourPhysicalDamageCannotBeReflected);
            reduction += ring != 0 ? ring
                : -(long)playerStats.GetValueOrDefault(Stat.LocalRightRingSlotMinusPctOfYourPhysicalDamageCannotBeReflected);
        }
        else if (DamageTypes.IsElemental(type))
        {
            reduction += playerStats.GetValueOrDefault(Stat.PctOfYourElementalDamageCannotBeReflected)
                + (long)playerStats.GetValueOrDefault(Stat.PctOfYourAndYourMinionsElementalDamageCannotBeReflected)
                + playerStats.GetValueOrDefault(Stat.VirtualPctOfYourElementalDamageCannotBeReflected)
                - playerStats.GetValueOrDefault(Stat.MinusPctOfYourAndYourMinionsElementalDamageCannotBeReflected);
            long ring = RingSlotReflectReductionPct(player, LeftRing, RightRing,
                Stat.LocalLeftRingSlotMinusPctOfYourElementalDamageCannotBeReflected);
            reduction += ring != 0 ? ring
                : -(long)playerStats.GetValueOrDefault(Stat.LocalLeftRingSlotMinusPctOfYourElementalDamageCannotBeReflected);
        }
        return (int)Math.Clamp(reduction, 0L, 100L);
    }

    static void ReflectAttackSelfHitMitigatedLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double now,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (player.PlayerLife == 0) return;
        int physical = playerStats.GetValueOrDefault(Stat.MinimumPhysicalDamageToReflectToSelfOnAttack);
        if (physical <= 0) return;
        int preventPct = PlayerReflectReductionPct(player, DamageType.Physical, playerStats, now, skillStats);
        if (preventPct >= 100) return;
        int remaining = preventPct <= 0 ? physical : (int)Math.Round(physical * (100 - preventPct) / 100d);
        if (remaining <= 0) return;
        ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Physical, remaining, remaining), now,
            "death from reflected attack self-damage", reflectedPhysical: true);
    }

    static void ApplyMonsterReflectToPlayerLocked(Player player, uint enemyId, SpawnedMonster monster,
        DamagePacket hit, bool critical, double now, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (!monster.Hostile || player.PlayerLife == 0 || player.Immune
            || playerStats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0)
            return;

        int physThorns = monster.Rarity == MonsterRarity.Rare ? monster.Effects[Stat.PhysicalThornsBaseDamage] : 0;
        int elemThorns = monster.Rarity == MonsterRarity.Rare ? monster.Effects[Stat.ElementalThornsBaseDamage] : 0;
        var mapMods = MapModsOf(player);
        int physPct = Math.Max(0, (mapMods?.Get(Stat.MapMonstersReflectPctPhysicalDamage) ?? 0)
            + monster.Effects[Stat.MapMonstersReflectPctPhysicalDamage]);
        int elemPct = Math.Max(0, (mapMods?.Get(Stat.MapMonstersReflectPctElementalDamage) ?? 0)
            + monster.Effects[Stat.MapMonstersReflectPctElementalDamage]);
        if (physThorns <= 0 && elemThorns <= 0 && physPct <= 0 && elemPct <= 0) return;

        double rawPhys = 0;
        var rawElem = DamagePacket.Empty;
        bool anyElem = false;

        if (physPct > 0 && hit[DamageType.Physical].Min > 0)
            rawPhys += hit[DamageType.Physical].Min * physPct / 100d;
        if (elemPct > 0)
        {
            foreach (var (type, range) in hit.Components)
                if (DamageTypes.IsElemental(type) && range.Min > 0)
                {
                    double part = range.Min * elemPct / 100d;
                    if (part > 0) { rawElem = rawElem.Add(type, new(part, part)); anyElem = true; }
                }
        }

        if (physThorns > 0 || elemThorns > 0)
        {
            var activation = MapThornsActivated.GetOrCreateValue(monster);
            var received = PlayerMapThornsReceived.GetOrCreateValue(player);
            if (physThorns > 0 && hit[DamageType.Physical].Min > 0
                && TryTriggerMonsterThorns(player, enemyId, monster, 2759, now, ref activation.PhysicalAt, ref received.PhysicalAt))
                rawPhys += physThorns;
            if (elemThorns > 0)
            {
                DamageType strongestType = default;
                double strongestMin = 0;
                foreach (var (type, range) in hit.Components)
                    if (DamageTypes.IsElemental(type) && range.Min > strongestMin)
                    {
                        strongestType = type;
                        strongestMin = range.Min;
                    }
                if (strongestMin > 0
                    && TryTriggerMonsterThorns(player, enemyId, monster, 2760, now, ref activation.ElementalAt, ref received.ElementalAt))
                {
                    rawElem = rawElem.Add(strongestType, new(elemThorns, elemThorns));
                    anyElem = true;
                }
            }
        }

        if (rawPhys > 0)
        {
            int preventPhys = PlayerReflectReductionPct(player, DamageType.Physical, playerStats, now, skillStats, critical);
            int finalPhys = preventPhys >= 100 ? 0 : (int)Math.Round(rawPhys * (100 - preventPhys) / 100d);
            if (finalPhys > 0)
                ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Physical, finalPhys, finalPhys), now,
                    "death from reflected physical damage", reflectedPhysical: true);
        }

        if (anyElem && player.PlayerLife > 0)
        {
            int takenPct = ActorScale.Saturate((long)playerStats.GetValueOrDefault(Stat.ReflectDamageTakenPlusPct)
                + playerStats.GetValueOrDefault(Stat.ElementalReflectDamageTakenPlusPct)
                + playerStats.GetValueOrDefault(Stat.ReflectDamageTakenAndMinionReflectDamageTakenPlusPct)
                + playerStats.GetValueOrDefault(Stat.ElementalReflectDamageTakenAndMinionElementalReflectDamageTakenPlusPct));
            double takenFactor = Math.Max(0, 1 + takenPct / 100d);
            var finalElem = DamagePacket.Empty;
            bool deliver = false;
            foreach (var (type, range) in rawElem.Components)
            {
                int preventElem = PlayerReflectReductionPct(player, type, playerStats, now, skillStats, critical);
                if (preventElem >= 100) continue;
                int amount = (int)Math.Round(range.Min * ((100 - preventElem) / 100d) * takenFactor);
                if (amount > 0)
                {
                    finalElem = finalElem.Add(type, new(amount, amount));
                    deliver = true;
                }
            }
            if (deliver)
                ApplyImmediateSelfHitLocked(player, finalElem, now,
                    "death from reflected elemental damage", reflectedPhysical: false);
        }
    }

    static bool TryTriggerMonsterThorns(Player player, uint enemyId, SpawnedMonster monster, ushort buffRow,
        double now, ref double activatedAt, ref double receivedAt)
    {
        var area = player.Area;
        if (now >= activatedAt + MapThornsCooldown && !monster.Dead)
        {
            activatedAt = now;
            area.Buffs.Set(enemyId, new(buffRow, enemyId, U68: Buff.Seconds(MapThornsDuration)));
            long frames = (long)Math.Ceiling(MapThornsDuration / FrameSeconds);
            area.Timers.After(area.Frame, frames, _ =>
            {
                if (ReferenceEquals(area.Monsters.GetValueOrDefault(enemyId), monster))
                    area.Buffs.Clear(enemyId, buffRow, enemyId);
            }, source: CombatLifetime);
        }
        if (now >= activatedAt + MapThornsDuration || now < receivedAt + MapThornsHitInterval)
            return false;
        receivedAt = now;
        return true;
    }
}
