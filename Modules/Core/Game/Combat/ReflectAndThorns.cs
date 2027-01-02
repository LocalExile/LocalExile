using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static readonly RuleTable<Player, MapThornsWindow> PlayerMapThornsReceived = new();
    static readonly string[] ReflectedHitDamageInputs = ["raw_damage", "prevent_pct", "taken_factor", "physical"];

    static readonly (DamageType Type, uint Flat, uint Min, uint Max)[] MeleeThornsStats =
    [
        (DamageType.Physical, Stat.PhysicalDamageToReturnToMeleeAttacker, Stat.MinimumPhysicalDamageToReturnToMeleeAttacker, Stat.MaximumPhysicalDamageToReturnToMeleeAttacker),
        (DamageType.Fire, Stat.FireDamageToReturnToMeleeAttacker, Stat.MinimumFireDamageToReturnToMeleeAttacker, Stat.MaximumFireDamageToReturnToMeleeAttacker),
        (DamageType.Cold, Stat.ColdDamageToReturnToMeleeAttacker, Stat.MinimumColdDamageToReturnToMeleeAttacker, Stat.MaximumColdDamageToReturnToMeleeAttacker),
        (DamageType.Lightning, Stat.LightningDamageToReturnToMeleeAttacker, Stat.MinimumLightningDamageToReturnToMeleeAttacker, Stat.MaximumLightningDamageToReturnToMeleeAttacker),
        (DamageType.Chaos, Stat.ChaosDamageToReturnToMeleeAttacker, Stat.MinimumChaosDamageToReturnToMeleeAttacker, Stat.MaximumChaosDamageToReturnToMeleeAttacker),
    ];

    /// <summary>Panel-resolved snapshots already contain flat thorns in both endpoints.</summary>
    public static DamagePacket BuildMeleeThornsPacket(IReadOnlyDictionary<uint, int> stats, Func<Random> rngFactory,
        bool panelResolved = false) => BuildMeleeThornsPacket(stats, panelResolved, null, rngFactory);

    static DamagePacket BuildMeleeThornsPacket(IReadOnlyDictionary<uint, int> stats, bool panelResolved,
        Player? player, Func<Random>? rngFactory)
    {
        var raw = DamagePacket.Empty;
        Random? rng = null;
        foreach (var (type, flatStat, minStat, maxStat) in MeleeThornsStats)
        {
            int lo = Math.Max(0, stats.GetValueOrDefault(minStat));
            int hi = Math.Max(lo, stats.GetValueOrDefault(maxStat));
            int rolled = lo;
            if (hi > lo)
            {
                rng ??= player is null ? rngFactory!() : AreaRng(player);
                rolled = hi - lo == int.MaxValue ? (int)rng.NextInt64(0, (long)hi + 1) : lo + rng.Next(hi - lo + 1);
            }
            int flat = panelResolved ? 0 : Math.Max(0, stats.GetValueOrDefault(flatStat));
            int damage = ActorScale.Saturate((long)flat + rolled);
            if (damage > 0) raw = raw.Add(type, new(damage, damage));
        }
        return raw;
    }

    static void ApplyMeleeThornsToMonsterLocked(Player player, uint id, SpawnedMonster m,
        IReadOnlyDictionary<uint, int> stats, double now, bool byMinion = false, int reflectedPhysical = 0)
    {
        if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable || m.NonTargetable
            || m.Effects[Stat.BaseCannotBeDamaged] > 0 || m.Effects[Stat.ImmuneToReflectedDamage] != 0)
            return;
        var raw = BuildMeleeThornsPacket(stats, panelResolved: !byMinion, player, null);
        if (reflectedPhysical > 0) raw = raw.Add(DamageType.Physical, new(reflectedPhysical, reflectedPhysical));
        if (!ReferenceEquals(raw, DamagePacket.Empty)) ApplyMeleeThornsDamageLocked(player, id, m, raw, now, byMinion);
    }

    static void ApplyMeleeThornsDamageLocked(Player player, uint id, SpawnedMonster m, DamagePacket raw, double now,
        bool byMinion = false)
    {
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
        // cannot crit, inflict ailments or re-reflect. Only explicit reflected damage leech applies.
        var resisted = MitigateMonsterHit(m, raw, now, default);
        int totalDamage = MonsterTakesMitigated(m, resisted, spell: false, now);
        if (totalDamage <= 0) return;
        int chaosDamage = MonsterHitChaosDamage(m, resisted, spell: false, now, totalDamage);
        int initialChaosDamage = chaosDamage;
        uint shieldBefore = CaptureMonsterShieldForHitLocked(player.Area, m);
        int beforeFrost = totalDamage;
        int afterFrostShield = AbsorbMercenaryFrostShieldLocked(player, m, totalDamage, ref chaosDamage, null, now);
        if (afterFrostShield != beforeFrost && beforeFrost > 0)
        {
            double ratio = AbsorbedHitRatio(beforeFrost, afterFrostShield);
            resisted = resisted.Scale(ratio);
            totalDamage = afterFrostShield;
            initialChaosDamage = Math.Min(totalDamage, chaosDamage);
        }
        int beforeMolten = afterFrostShield;
        int afterMoltenShell = AbsorbMercenaryMoltenShell(player.Area, m, afterFrostShield, ref chaosDamage, now);
        if (afterMoltenShell != beforeMolten && beforeMolten > 0)
        {
            double ratio = AbsorbedHitRatio(beforeMolten, afterMoltenShell);
            resisted = resisted.Scale(ratio);
            totalDamage = afterMoltenShell;
            initialChaosDamage = Math.Min(totalDamage, chaosDamage);
        }
        int beforeShell = afterMoltenShell;
        int afterShell = AbsorbSomaticShell(m, afterMoltenShell, ref chaosDamage, now, bypassesShell: false);
        if (afterShell != beforeShell && beforeShell > 0)
        {
            double ratio = AbsorbedHitRatio(beforeShell, afterShell);
            resisted = resisted.Scale(ratio);
            totalDamage = afterShell;
            initialChaosDamage = Math.Min(totalDamage, chaosDamage);
        }
        int beforeWard = afterShell;
        int afterWard = AbsorbMonsterWardLocked(player.Area, m, afterShell, ref chaosDamage, now);
        afterWard = ShareHitWithPackMinionsLocked(player, m, afterWard, ref chaosDamage, now, byMinion: byMinion);
        if (afterWard != beforeWard && beforeWard > 0)
        {
            double ratio = AbsorbedHitRatio(beforeWard, afterWard);
            resisted = resisted.Scale(ratio);
            totalDamage = afterWard;
            initialChaosDamage = Math.Min(totalDamage, chaosDamage);
        }
        int beforeEs = afterWard;
        int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, m, afterWard, chaosDamage, now);
        if (lifeDamage != beforeEs && beforeEs > 0)
        {
            double ratio = AbsorbedHitRatio(beforeEs, lifeDamage);
            resisted = resisted.Scale(ratio);
            totalDamage = lifeDamage;
            initialChaosDamage = ScaleAbsorbedDamage(initialChaosDamage, ratio, totalDamage);
        }
        uint before = m.Life;
        bool stageStarts = false;
        if (lifeDamage > 0)
            using (new FloorDamageScope(byMinion ? FloorDamageSource.Proxy(player) : FloorDamageSource.Direct(player)))
                (m.Life, stageStarts) = TakeOwnerDamageLocked(player, m, lifeDamage);
        long removed = (long)before - m.Life;
        if (shieldBefore > 0) removed += (long)shieldBefore - MonsterEnergyShieldOf(m).Current;
        if (removed > 0 && player.PlayerLife > 0 && m.Effects[Stat.CannotHaveLifeLeechedFrom] == 0
            && m.Effects[Stat.MapMonstersCannotBeLeechedFrom] == 0
            && PlayerStat(player, Stat.DamageReflectedToEnemiesPctGainedAsLife) is > 0 and var leechPct)
            LeechFromOwnedDamageLocked(player, m, removed * (leechPct / 100d), now);
        if (lifeDamage <= 0)
        {
            ReportMonsterHitLocked(player, id, m, totalDamage, 0, initialChaosDamage, before, shieldBefore,
                critical: false, directPlayerHit: true, reflected: true, now, breakdown: resisted);
            return;
        }
        if (m.Kit.Count > 0) BossKits.TakeDamage(m, (long)before - m.Life);
        if (stageStarts) CommitBossStage(player, id, m, now);
        if (byMinion)
            player.Minions.OutputQueue.Add(new([], "minion melee thorns", id, m, PlayerMinions.OutputKind.Life));
        if (m.Life == 0)
        {
            m.Overkill = (int)Math.Clamp((long)lifeDamage - before, 0, int.MaxValue);
            m.Aggro = false;
            m.Dead = true;
            CleanupDeadMonsterLocked(player.Area, id, m);
            CollectVaalSoulAtDeathLocked(player, m);
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            player.KillShares.Enqueue(_ => MonsterKilled(player, id, m, byMinion: byMinion, byHit: false));
        }
        ReportMonsterHitLocked(player, id, m, totalDamage, 0, initialChaosDamage, before, shieldBefore,
            critical: false, directPlayerHit: true, reflected: true, now, breakdown: resisted);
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

    // Effective player block chance against reflected damage (attack or spell), enforcing 3.29 cannot-block sources
    // without triggering any on-block effects or recovery.
    internal static int ReflectBlockChanceLocked(Player player, SpawnedMonster? monster, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int>? skillStats, MapMods? map, double now, bool spell, bool projectile = false)
    {
        int StatOf(uint key) => stats.GetValueOrDefault(key);
        if (StatOf(Stat.NeverBlock) != 0 || StatOf(Stat.VirtualCannotBlock) != 0
            || StatOf(spell ? Stat.CannotBlockSpells : Stat.CannotBlockAttacks) != 0
            || StatOf(spell ? Stat.VirtualCannotBlockSpells : Stat.VirtualCannotBlockAttacks) != 0
            || StatOf(Stat.CannotBlockWhileNoEnergyShield) != 0 && player.EnergyShield.Current == 0
            || StatOf(Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0
            || map is not null && (map.Get(Stat.MapPlayerCannotBlock) != 0
                || map.Get(spell ? Stat.MapPlayerCannotBlockSpells : Stat.MapPlayerCannotBlockAttacks) != 0)
            || (skillStats?.GetValueOrDefault(Stat.CannotBeBlockedOrDodgedOrSuppressed) ?? 0) != 0
            || monster is not null && monster.Effects[Stat.CannotBeBlockedOrDodgedOrSuppressed] != 0)
            return 0;
        return monster is not null
            ? PlayerBlockChanceAgainst(player, monster, stats, map, now, spell: spell, projectile: projectile, attackHit: !spell)
            : (spell ? player.Pools.SpellBlockChance : RecentFireBlock(player, stats, player.Pools.BlockChance, now));
    }

    static bool ReflectBlockedLocked(Player player, SpawnedMonster? monster, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int>? skillStats, MapMods? map, double now, bool spell, bool projectile = false)
    {
        int blockChance = ReflectBlockChanceLocked(player, monster, stats, skillStats, map, now, spell, projectile);
        if (blockChance <= 0) return false;
        if (!RollPlayerBlock(player, blockChance, stats, now, spell)) return false;
        player.RecentEvents.Record(StatConditions.Blocked, now);
        player.RecentEvents.Record(spell ? StatConditions.BlockedSpell : StatConditions.BlockedAttack, now);
        return true;
    }

    static void ReflectAttackSelfHitLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, double now,
        IReadOnlyDictionary<uint, int>? skillStats, bool critical, SpawnedMonster? monster = null, bool projectile = false)
    {
        if (player.PlayerLife == 0) return;
        int physical = playerStats.GetValueOrDefault(Stat.MinimumPhysicalDamageToReflectToSelfOnAttack);
        if (physical <= 0) return;
        int preventPct = PlayerReflectReductionPct(player, DamageType.Physical, playerStats, now, skillStats, critical);
        if (preventPct >= 100) return;
        double remaining = preventPct <= 0 ? physical : physical * (100 - preventPct) / 100d;
        if (ReflectBlockedLocked(player, monster, playerStats, skillStats, MapModsOf(player), now, spell: false, projectile: projectile))
            remaining *= PlayerDamageTaken.BlockedPct(DamageType.Physical, playerStats) / 100d;
        int finalDamage = (int)Math.Round(remaining);
        if (finalDamage <= 0) return;
        ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Physical, finalDamage, finalDamage), now,
            "death from reflected attack self-damage", reflectedPhysical: true, source: monster);
    }

    // One evade roll and one block roll for a map Thorns packet (poewiki Thorns: reflected Thorns damage can be mitigated by
    // Evasion and Block). ESTIMATED: no 3.29 source gives Thorns' accuracy or block type; it uses the Thorns monster's own
    // accuracy and the attack block chance, as that monster's melee attack hit does. Returns null when evaded, else the
    // share of the packet kept: 100, or the player's "% of damage taken from blocked hits" for the packet's type when
    // blocked. The block counts as a recent block, but no on-block recovery or triggers fire.
    static double? MapThornsKeptLocked(Player player, uint id, SpawnedMonster monster, DamageType type,
        IReadOnlyDictionary<uint, int> stats, MapMods? map, double now)
    {
        // Entropy's reset clock must not move backwards if the player's last evade roll is later than this frame.
        int hitChance = AttackHitChanceAgainstPlayer(player, id, monster, stats, now, projectile: false, melee: false,
            attackHit: true, out bool cannotEvade, out _, out _);
        if (!cannotEvade && EvadesLocked(player, hitChance, Math.Max(now, player.LastEvasionAt))) return null;
        int blockChance = ReflectBlockChanceLocked(player, monster, stats, null, map, now, spell: false);
        if (!RollPlayerBlock(player, blockChance, stats, now, spell: false)) return 100;
        player.RecentEvents.Record(StatConditions.Blocked, now);
        player.RecentEvents.Record(StatConditions.BlockedAttack, now);
        return PlayerDamageTaken.BlockedPct(type, stats);
    }

    static void ApplyMonsterReflectToPlayerLocked(Player player, uint enemyId, SpawnedMonster monster,
        DamagePacket hit, int dealt, bool critical, double now, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, HitTakenRules? takenRules = null, bool spell = false, bool secondary = false,
        bool projectile = false)
    {
        if (dealt <= 0 || !monster.Hostile || monster.Invulnerable || player.PlayerLife == 0 || player.Immune)
            return;

        var effects = monster.Effects;
        var mapMods = MapModsOf(player);
        if (effects.Ids.Count == 0 && mapMods is null) return;
        int physThorns = monster.Rarity == MonsterRarity.Rare ? effects[Stat.PhysicalThornsBaseDamage] : 0;
        int elemThorns = monster.Rarity == MonsterRarity.Rare ? effects[Stat.ElementalThornsBaseDamage] : 0;
        long physPct = Math.Max(0L, (long)(mapMods?.Get(Stat.MapMonstersReflectPctPhysicalDamage) ?? 0)
            + effects[Stat.MapMonstersReflectPctPhysicalDamage] + effects[Stat.PhysicalDamageTakenPctToDealToAttacker]);
        long elemPct = Math.Max(0L, (long)(mapMods?.Get(Stat.MapMonstersReflectPctElementalDamage) ?? 0)
            + effects[Stat.MapMonstersReflectPctElementalDamage] + effects[Stat.ElementalDamageTakenPctToDealToAttacker]);
        if (physThorns <= 0 && elemThorns <= 0 && physPct <= 0 && elemPct <= 0) return;
        if (playerStats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0) return;
        if (takenRules is { } rules) hit = MonsterTakenComponents(monster, hit, spell, now, rules);
        // Split the direct hit actually dealt across its types. Critical strikes and splash change
        // its size; released impales are a separate reflected hit and cannot themselves reflect.
        double hitScale = (physPct > 0 || elemPct > 0) && hit.MinTotal > 0 ? dealt / hit.MinTotal : 0;

        double pctPhys = 0;
        var pctElem = DamagePacket.Empty;
        bool anyPctElem = false;

        if (physPct > 0 && hit[DamageType.Physical].Min > 0)
            pctPhys = hit[DamageType.Physical].Min * hitScale * physPct / 100d;
        if (elemPct > 0)
        {
            foreach (var (type, range) in hit.Components)
                if (DamageTypes.IsElemental(type) && range.Min > 0)
                {
                    double part = range.Min * hitScale * elemPct / 100d;
                    if (part > 0) { pctElem = pctElem.Add(type, new(part, part)); anyPctElem = true; }
                }
        }

        // Percentage reflected attack/spell damage can be blocked (respecting Glancing Blows and cannot-block sources)
        // and counts as a recent block, but still fires no on-block effects or block recovery. Secondary reflected
        // damage cannot be blocked.
        if (!secondary && (pctPhys > 0 || anyPctElem)
            && ReflectBlockedLocked(player, monster, playerStats, skillStats, mapMods, now, spell, projectile))
        {
            if (pctPhys > 0)
                pctPhys *= PlayerDamageTaken.BlockedPct(DamageType.Physical, playerStats) / 100d;
            if (anyPctElem)
            {
                var keptElem = DamagePacket.Empty;
                anyPctElem = false;
                foreach (var (type, range) in pctElem.Components)
                {
                    double part = range.Min * PlayerDamageTaken.BlockedPct(type, playerStats) / 100d;
                    if (part > 0) { keptElem = keptElem.Add(type, new(part, part)); anyPctElem = true; }
                }
                pctElem = keptElem;
            }
        }

        double rawPhys = pctPhys;
        var rawElem = pctElem;
        bool anyElem = anyPctElem;

        if (physThorns > 0 || elemThorns > 0)
        {
            var activation = MapThornsActivated.GetOrCreateValue(monster);
            var received = PlayerMapThornsReceived.GetOrCreateValue(player);
            if (physThorns > 0 && hit[DamageType.Physical].Min > 0
                && MapThornsActiveLocked(player, enemyId, monster, 2759, now, ref activation.PhysicalAt, received.PhysicalAt))
            {
                if (MapThornsKeptLocked(player, enemyId, monster, DamageType.Physical, playerStats, mapMods, now) is { } kept)
                    rawPhys += physThorns * kept / 100d;
                received.PhysicalAt = now;
            }
            if (elemThorns > 0 && MapThornsElement(hit) is { } strongestType
                && MapThornsActiveLocked(player, enemyId, monster, 2760, now, ref activation.ElementalAt, received.ElementalAt))
            {
                if (MapThornsKeptLocked(player, enemyId, monster, strongestType, playerStats, mapMods, now) is { } kept)
                {
                    double part = elemThorns * kept / 100d;
                    rawElem = rawElem.Add(strongestType, new(part, part));
                    anyElem = part > 0 || anyElem;
                }
                received.ElementalAt = now;
            }
        }

        if (rawPhys > 0)
        {
            int preventPhys = PlayerReflectReductionPct(player, DamageType.Physical, playerStats, now, skillStats, critical);
            int finalPhys = preventPhys >= 100 ? 0 : (int)Math.Round(rawPhys * (100 - preventPhys) / 100d);
            if (preventPhys < 100 && Quantities.HasOverrides)
                finalPhys = (int)Math.Clamp(Quantities.OfDouble("reflected_hit_taken_damage", finalPhys,
                    ReflectedHitDamageInputs, [rawPhys, preventPhys, 1, 1], LeagueFor(player)), 0, int.MaxValue);
            if (finalPhys > 0)
                ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Physical, finalPhys, finalPhys), now,
                    "death from reflected physical damage", reflectedPhysical: true, source: monster);
        }

        if (anyElem && player.PlayerLife > 0)
        {
            var finalElem = DamagePacket.Empty;
            bool deliver = false;
            foreach (var (type, range) in rawElem.Components)
            {
                int preventElem = PlayerReflectReductionPct(player, type, playerStats, now, skillStats, critical);
                if (preventElem >= 100) continue;
                int amount = (int)Math.Round(range.Min * ((100 - preventElem) / 100d));
                if (Quantities.HasOverrides)
                    amount = (int)Math.Clamp(Quantities.OfDouble("reflected_hit_taken_damage", amount,
                        ReflectedHitDamageInputs, [range.Min, preventElem, 1, 0], LeagueFor(player)), 0, int.MaxValue);
                if (amount > 0)
                {
                    finalElem = finalElem.Add(type, new(amount, amount));
                    deliver = true;
                }
            }
            if (deliver)
                ApplyImmediateSelfHitLocked(player, finalElem, now,
                    "death from reflected elemental damage", reflectedElemental: true, source: monster);
        }
    }

    /// <summary>The Fulcrum (<c>elemental_ailments_reflected_to_self</c>): filters or retains non-damaging
    /// elemental ailments (Chill, Freeze, Shock) inflicted by an owned player hit for reflection onto self.</summary>
    public static bool FilterReflectedElementalAilments(List<MonsterElementalAilments.Effect> added,
        IReadOnlyDictionary<uint, int> playerStats, bool ownedHit)
    {
        if (!ownedHit || added.Count == 0) return false;
        if (playerStats.GetValueOrDefault(Stat.ElementalAilmentsReflectedToSelf) != 0
            || playerStats.GetValueOrDefault(Stat.NonDamagingAilmentsReflectedToSelf) != 0)
            return true;
        bool chill = playerStats.GetValueOrDefault(Stat.ChillReflectedToSelf) != 0;
        bool freeze = playerStats.GetValueOrDefault(Stat.FreezeReflectedToSelf) != 0;
        bool shock = playerStats.GetValueOrDefault(Stat.ShocksReflectedToSelf) != 0
            || playerStats.GetValueOrDefault(Stat.VirtualShocksReflectedToSelf) != 0;
        if (!chill && !freeze && !shock) return false;
        for (int i = added.Count - 1; i >= 0; i--)
        {
            bool reflect = added[i].Kind switch
            {
                MonsterElementalAilments.Kind.Chill => chill,
                MonsterElementalAilments.Kind.Freeze => freeze,
                MonsterElementalAilments.Kind.Shock => shock,
                _ => false,
            };
            if (!reflect) added.RemoveAt(i);
        }
        return added.Count > 0;
    }

    /// <summary>The Fulcrum (<c>elemental_ailments_reflected_to_self</c>) and Skysunder
    /// (<c>ignites_reflected_to_self</c>, Ignites only): reflects an Ignite inflicted on a
    /// hostile monster back onto the player, preserving base magnitude and duration through the player's own
    /// ailment immunity, avoidance, duration, and <c>UnaffectedBy</c> rules.</summary>
    public static void ReflectIgniteToSelfLocked(Player player, double dps, double seconds, double now,
        IReadOnlyDictionary<uint, int>? playerStats = null, Random? random = null)
    {
        if (dps <= 0 || seconds <= 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.Immune)
            return;
        var stats = playerStats ?? PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.ElementalAilmentsReflectedToSelf) == 0
            && stats.GetValueOrDefault(Stat.IgnitesReflectedToSelf) == 0
            && stats.GetValueOrDefault(Stat.VirtualIgnitesReflectedToSelf) == 0) return;
        var defences = PlayerElementalDefencesAt(player, now, stats.GetValueOrDefault);
        var rng = random ?? AreaRng(player);
        ApplyPlayerAilmentsLocked(player, now, ailments =>
            ailments.Inflict(PlayerElementalAilments.Kind.Ignite, dps, seconds, now, defences, rng, reflected: true));
    }

}
