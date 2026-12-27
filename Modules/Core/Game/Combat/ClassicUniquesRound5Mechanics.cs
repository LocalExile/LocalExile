using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>Berek's Respite / Abberath's Hooves ignite proliferation radius in cells (2 m, unchanged by AoE).</summary>
    public const int BerekIgniteSpreadRadius = 20;

    /// <summary>Berek's Respite / Abberath's Hooves default copied ignite duration in seconds.</summary>
    public const double BerekIgniteDurationSeconds = 4.0;

    /// <summary>Tarred Ground movement speed slow percentage (BuffDefinitions <c>ground_tar_slow</c>).</summary>
    public const int BlockTarSlowMovementPct = 50;

    /// <summary>Strength threshold for The Nomad / The Tactician (<c>resist_all_elements_%_with_200_or_more_strength</c>).</summary>
    public const int NomadStrengthThreshold = 200;

    // Unconsumed curse_on_hit_%_* unique hex stats (Temporal Chains is already handled in Curses.cs).
    static readonly (uint Stat, string Effect)[] UniqueCurseOnHitPctTable =
    [
        (Stat.CurseOnHitPctFlammability, "Flammability"),
        (Stat.CurseOnHitPctVulnerability, "Vulnerability"),
        (Stat.CurseOnHitPctEnfeeble, "Enfeeble"),
        (Stat.CurseOnHitPctDespair, "Despair"),
        (Stat.CurseOnHitPctElementalWeakness, "ElementalWeakness"),
        (Stat.CurseOnHitPctConductivity, "Conductivity"),
        (Stat.CurseOnHitPctFrostbite, "Frostbite"),
        (Stat.CurseWithPunishmentOnHitPct, "Punishment"),
    ];

    sealed class CriticalKillMarker
    {
        public bool KilledByCriticalStrike;
    }

    sealed class BlockTarGroundPatch(uint objectId, uint ownerId, (int X, int Y) at, double radius, double until, int slow)
    {
        public int Slow { get; } = slow;
        public uint ObjectId { get; } = objectId;
        public uint OwnerId { get; } = ownerId;
        public (int X, int Y) At { get; } = at;
        public double Radius { get; } = radius;
        public double Until { get; } = until;
    }

    static readonly RuleTable<SpawnedMonster, CriticalKillMarker> CriticalKillMarkers = new();
    static readonly RuleTable<GameArea, List<BlockTarGroundPatch>> BlockTarGrounds = new();

    /// <summary>Loreweave / Replica Loreweave (<c>override_maximum_damage_resistance_%</c>): hard-overrides Fire,
    /// Cold, and Lightning maximum resistance bonuses before <see cref="ResistanceOvercap"/> and
    /// <see cref="CharacterStats.For"/>, ignoring all +max and -max resistance modifiers (Chaos is unaffected).</summary>
    internal static CharacterStats.Bonus ApplyLoreweaveMaxResistanceBonus(
        CharacterStats.Bonus bonus, IReadOnlyDictionary<uint, int> sources)
    {
        int overrideMax = sources.GetValueOrDefault(Stat.OverrideMaximumDamageResistancePct);
        if (overrideMax <= 0) return bonus;
        int clamped = Math.Clamp(overrideMax, 0, DamageModel.MaxResistCap);
        int delta = clamped - DamageModel.DefaultMaxResistance;
        return bonus with
        {
            FireMaxResistance = delta,
            ColdMaxResistance = delta,
            LightningMaxResistance = delta,
        };
    }

    /// <summary>The Nomad / The Tactician (<c>resist_all_elements_%_with_200_or_more_strength</c>): adds all-elemental
    /// resistance when total Strength is at least 200.</summary>
    internal static void ApplyStrengthThresholdElementalResistance(Dictionary<uint, int> sources, int strength)
    {
        if (strength < NomadStrengthThreshold) return;
        int bonus = sources.GetValueOrDefault(Stat.ResistAllElementsPctWith200OrMoreStrength);
        if (bonus == 0) return;
        sources[Stat.BaseResistAllElementsPct] = ActorScale.Saturate(
            (long)sources.GetValueOrDefault(Stat.BaseResistAllElementsPct) + bonus);
    }

    /// <summary>Maximum simultaneous block-created Tarred Ground patches per owner to prevent unbounded spawn spam.</summary>
    const int MaxBlockTarPatchesPerOwner = 3;

    /// <summary>Berek's Respite / Abberath's Hooves (<c>ignite_X_nearby_enemies_for_4_s_on_killing_ignited_enemy</c>):
    /// when killing an ignited enemy, inflicts an equivalent ignite (preserving remaining duration, loot attribution,
    /// and client burning visual) on nearby living hostile enemies within 2 m (20 cells).</summary>
    internal static int IgniteOnKillProliferateLocked(
        Player player, SpawnedMonster killed, IReadOnlyDictionary<uint, int> playerStats, double now,
        List<uint>? deferredIgniteIds = null, bool ownAilment = true, double? damageEnd = null)
    {
        if (playerStats.GetValueOrDefault(Stat.IgniteXNearbyEnemiesFor4SOnKillingIgnitedEnemy) <= 0) return 0;
        if (!double.IsFinite(now)) return 0;
        double sample = damageEnd is double end ? Math.BitDecrement(end) : now;
        var (dps, until, takenAsChaos) = killed.Ignites.StrongestIgniteAt(sample, damageEnd ?? now, out double rate);
        if (!double.IsFinite(dps) || dps <= 0) return 0;
        double remaining = (until - (damageEnd ?? now)) * rate;
        double duration = double.IsFinite(remaining) ? remaining : BerekIgniteDurationSeconds;
        if (duration <= 0) return 0;
        bool preventsWitherExpiry = playerStats.GetValueOrDefault(Stat.EnemiesYouIgniteWitherDoesNotExpire) != 0;
        var loot = killed.Ignites.EarliestLootAt(sample)?.Loot ?? default;

        var at = killed.Walk.Position(now);
        int ignited = 0;
        foreach (var (mid, other) in player.Area.Monsters)
        {
            if (ReferenceEquals(other, killed) || other.Dead || other.Life == 0 || !other.Hostile || other.Invulnerable)
                continue;
            if (Dist(other.Walk.Position(now), at) > BerekIgniteSpreadRadius) continue;
            if (CannotBeIgnited(other.Effects))
                continue;
            if (other.Ignites.Add(now, dps, duration, loot, spreadOwner: player))
            {
                other.Ignites.SetLastOwnAilment(ownAilment);
                if (takenAsChaos) other.Ignites.SetLastTakenAsChaos();
                if (preventsWitherExpiry)
                    ExtendWitherThroughIgniteLocked(other, now, now + duration / other.Ignites.ExpiryRate);
                other.LastHitBy ??= player;
                if (deferredIgniteIds is not null) deferredIgniteIds.Add(mid);
                else player.Area.ActiveIgniteMonsters.Add(mid);
                // Marked for the ignite just added (the deadline Add gave it), not the latest of all of them.
                InflictedLocked(player, other, AilmentType.Ignite, now + duration / other.Ignites.ExpiryRate,
                    countAsInflicted: true, ownAilment: ownAilment);
                ShowDotBuffLocked(player, mid, other.Ignites, IgnitedBuffRow, now);
                ignited++;
            }
        }
        return ignited;
    }

    internal static int TryProliferateIgniteOnDotKillLocked(
        Player runner, Player? owner, SpawnedMonster killed, double now, double damageEnd)
    {
        List<uint>? deferred = null;
        return TryProliferateIgniteOnDotKillLocked(runner, owner, killed, now, damageEnd, deferActiveSetAdd: false, ref deferred);
    }

    internal static int TryProliferateIgniteOnDotKillLocked(
        Player runner, Player? owner, SpawnedMonster killed, double now, double damageEnd,
        bool deferActiveSetAdd, ref List<uint>? deferredIgniteIds)
    {
        if (!killed.Hostile || !killed.Ignites.IgnitedAt(Math.BitDecrement(damageEnd))) return 0;
        var killer = OtherDotKillOwner(runner, killed) ?? owner;
        if (killer is null || killer.Closed || killer.LeavingArea || !ReferenceEquals(killer.Area, runner.Area))
            return 0;
        var stats = PlayerStatValues(killer);
        if (stats.GetValueOrDefault(Stat.IgniteXNearbyEnemiesFor4SOnKillingIgnitedEnemy) <= 0) return 0;
        return IgniteOnKillProliferateLocked(killer, killed, stats, now,
            deferActiveSetAdd ? (deferredIgniteIds ??= []) : null, damageEnd: damageEnd);
    }

    /// <summary>Badge of the Brotherhood (<c>lose_a_frenzy_charge_on_travel_skill_use_%_chance</c>): when the player
    /// uses a Travel skill, rolls the chance and enqueues a 1-Frenzy-Charge spend.</summary>
    internal static bool TryLoseFrenzyChargeOnTravelSkillUse(
        Player player, int effect, IReadOnlyDictionary<uint, int> stats, Random? rng = null)
    {
        if (!SkillsFor(player).IsTravel(effect)) return false;
        int chance = stats.GetValueOrDefault(Stat.LoseAFrenzyChargeOnTravelSkillUsePctChance);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, rng ?? AreaRng(player))) return false;
        ChargesOf(player).Enqueue(new ChargeEvent.Spend(
            ChargeType.Frenzy, 1, Stats.Name(Stat.LoseAFrenzyChargeOnTravelSkillUsePctChance)));
        return true;
    }

    /// <summary>Gifts from Above: records whether <paramref name="monster"/> was killed by a critical strike.</summary>
    internal static void RecordKilledByCriticalStrike(SpawnedMonster monster, bool critical)
    {
        if (critical)
            CriticalKillMarkers.GetOrCreateValue(monster).KilledByCriticalStrike = true;
        else if (CriticalKillMarkers.TryGetValue(monster, out var marker))
            marker.KilledByCriticalStrike = false;
    }

    /// <summary>Gifts from Above (<c>killed_monster_dropped_item_rarity_+%_on_crit</c>): returns the bonus IIR when
    /// <paramref name="monster"/> was killed by a critical strike.</summary>
    internal static int KilledByCritItemRarityBonusPct(
        SpawnedMonster? monster, IReadOnlyDictionary<uint, int> stats)
    {
        if (monster is null) return 0;
        if (!CriticalKillMarkers.TryGetValue(monster, out var marker) || !marker.KilledByCriticalStrike) return 0;
        return stats.GetValueOrDefault(Stat.KilledMonsterDroppedItemRarityPlusPctOnCrit);
    }

    internal static bool HasAnyUniqueCurseOnHitPct(IReadOnlyDictionary<uint, int> stats)
    {
        for (int i = 0; i < UniqueCurseOnHitPctTable.Length; i++)
            if (stats.GetValueOrDefault(UniqueCurseOnHitPctTable[i].Stat) > 0) return true;
        return false;
    }

    /// <summary>Dreadarc (<c>curse_on_hit_%_flammability</c>) and other unconsumed <c>curse_on_hit_%_*</c> unique hex
    /// stats: rolls each present hex chance on hit and applies a level 1 hex through the normal curse limit.</summary>
    internal static int ApplyUniqueCurseOnHitPctLocked(
        Player player, SpawnedMonster target, IReadOnlyDictionary<uint, int> hitStats, double now, Random? random = null)
    {
        if (target.Dead || target.Life == 0 || !double.IsFinite(now)) return 0;
        if (FrameStatsOf.TryGetValue(player, out var frame) && ReferenceEquals(frame.NoUniqueCurseOnHitPctFor, hitStats))
            return 0;
        Random? rng = random;
        int applied = 0;
        for (int i = 0; i < UniqueCurseOnHitPctTable.Length; i++)
        {
            var (stat, effect) = UniqueCurseOnHitPctTable[i];
            int chance = hitStats.GetValueOrDefault(stat);
            if (chance <= 0 || !RandomRolls.Chance(chance, 100, rng ??= AreaRng(player))) continue;
            ApplyItemCurseLocked(player, target, effect, 1, now, hitStats);
            applied++;
        }
        return applied;
    }

    /// <summary>Bramblejack / Wall of Brambles (<c>melee_physical_damage_taken_%_to_deal_to_attacker</c>): deals
    /// reflected melee physical damage back to the melee attacker.</summary>
    internal static void ApplyMeleePhysicalReflectToAttackerLocked(
        Player player, uint attackerId, SpawnedMonster attacker, int meleePhysicalDamageTaken,
        IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (meleePhysicalDamageTaken <= 0 || !attacker.Hostile || attacker.Dead || attacker.Life == 0
            || attacker.Invulnerable || attacker.Effects[Stat.BaseCannotBeDamaged] > 0
            || attacker.Effects[Stat.ImmuneToReflectedDamage] != 0)
            return;
        int pct = stats.GetValueOrDefault(Stat.MeleePhysicalDamageTakenPctToDealToAttacker);
        if (pct <= 0) return;
        double reflected = meleePhysicalDamageTaken * (pct / 100.0);
        if (!double.IsFinite(reflected) || reflected <= 0) return;
        int clamped = (int)Math.Min(int.MaxValue, Math.Round(reflected));
        if (clamped > 0)
            ApplyMeleeThornsDamageLocked(player, attackerId, attacker,
                DamagePacket.Of(DamageType.Physical, clamped, clamped), now);
    }

    /// <summary>Lightning damage returned on block (<c>minimum/maximum_lightning_damage_to_return_on_block</c>): rolls
    /// the reflected lightning damage packet from character stats and applies it to the blocked attacker.</summary>
    internal static void ApplyLightningReturnOnBlockLocked(
        Player player, uint attackerId, SpawnedMonster attacker, IReadOnlyDictionary<uint, int> stats,
        double now, Random? rng = null)
    {
        if (!attacker.Hostile || attacker.Dead || attacker.Life == 0 || attacker.Invulnerable
            || attacker.Effects[Stat.BaseCannotBeDamaged] > 0
            || attacker.Effects[Stat.ImmuneToReflectedDamage] != 0)
            return;
        int lo = Math.Max(0, stats.GetValueOrDefault(Stat.MinimumLightningDamageToReturnOnBlock));
        int hi = Math.Max(lo, stats.GetValueOrDefault(Stat.MaximumLightningDamageToReturnOnBlock));
        if (hi <= 0) return;
        var random = rng ?? AreaRng(player);
        int rolled = hi > lo
            ? (hi - lo == int.MaxValue ? (int)random.NextInt64(0, (long)hi + 1) : lo + random.Next(hi - lo + 1))
            : lo;
        if (rolled > 0)
            ApplyMeleeThornsDamageLocked(player, attackerId, attacker,
                DamagePacket.Of(DamageType.Lightning, rolled, rolled), now);
    }

    /// <summary>Matua Tupuna (<c>ground_tar_on_block_base_area_of_effect_radius</c> /
    /// <c>ground_tar_on_block_duration_ms</c>): creates a Tarred Ground patch at the player's position when blocking.</summary>
    internal static bool CreateTarGroundOnBlockLocked(
        Player player, IReadOnlyDictionary<uint, int> stats, double now) =>
        PlaceTarGroundLocked(player, stats, now, stats.GetValueOrDefault(Stat.GroundTarOnBlockBaseAreaOfEffectRadius),
            stats.GetValueOrDefault(Stat.GroundTarOnBlockDurationMs), BlockTarSlowMovementPct);

    static void CreateTarGroundWhenHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool critical)
    {
        // Both item triggers spread the same patch at the player's feet. A critical hit only needs one.
        if (critical && stats.GetValueOrDefault(Stat.GroundTarOnTakeCritBaseAreaOfEffectRadius) is > 0 and var radius
            && PlaceTarGroundLocked(player, stats, now, radius, stats.GetValueOrDefault(Stat.GroundTarOnTakeCritDurationMs),
                -stats.GetValueOrDefault(Stat.GroundTarOnTakeCritMonvementSpeedPluspercent))) return;
        if (RandomRolls.Chance(stats.GetValueOrDefault(Stat.GroundTarWhenHitPctChance), 100, player.IncomingHitRandom))
            PlaceTarGroundLocked(player, stats, now, stats.GetValueOrDefault(Stat.GroundTarWhenHitBaseAreaOfEffectRadius),
                stats.GetValueOrDefault(Stat.GroundTarWhenHitDurationMs), -stats.GetValueOrDefault(Stat.GroundTarWhenHitMovementSpeedPlusPct));
    }

    static bool PlaceTarGroundLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now,
        int baseRadius, int durationMs, int slow, (int X, int Y)? landing = null, uint? source = null)
    {
        if (!double.IsFinite(now) || baseRadius <= 0 || durationMs <= 0 || slow <= 0) return false;
        double seconds = durationMs / 1000.0;
        if (!double.IsFinite(seconds) || seconds <= 0) return false;
        double aoeFactor = Math.Sqrt(Math.Max(0.1, 1.0 + stats.GetValueOrDefault(Stat.SkillAreaOfEffectPlusPct) / 100.0));
        double radius = double.IsFinite(aoeFactor) ? Math.Max(1.0, baseRadius * aoeFactor) : baseRadius;

        var at = landing ?? player.Walk.Position(now);
        uint owner = source ?? player.Id;
        uint id = player.TakeObjectId();
        var list = BlockTarGrounds.GetValue(player.Area, static _ => []);
        PruneExpiredBlockTarLocked(player, list, now);
        // Replace an overlapping patch from the same owner or cap active patches per owner to prevent pack spam.
        int replaceIndex = -1, ownedCount = 0, oldestOwned = -1;
        double overlapDist = radius * 0.5;
        for (int i = 0; i < list.Count; i++)
        {
            var patch = list[i];
            if (patch.OwnerId != owner) continue;
            ownedCount++;
            if (oldestOwned < 0 || patch.Until < list[oldestOwned].Until) oldestOwned = i;
            if (replaceIndex < 0 && Dist(at, patch.At) <= overlapDist) replaceIndex = i;
        }
        if (replaceIndex < 0 && ownedCount >= MaxBlockTarPatchesPerOwner) replaceIndex = oldestOwned;
        if (replaceIndex >= 0)
        {
            var old = list[replaceIndex];
            list.RemoveAt(replaceIndex);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(old.ObjectId), null,
                WorldId: old.ObjectId, RemovesObject: true));
        }
        list.Add(new(id, owner, at, radius, now + seconds, slow));

        if (GroundTypes is not null && GroundKindOf("Tar") is { Art.Length: > 0 } tar)
        {
            float scale = tar.ArtCells > 0 ? (float)(radius / tar.ArtCells) : 1f;
            var art = new GroundEffectObject(at.X, at.Y, tar.ArtRow, tar.Art, (float)seconds)
            {
                Scale = double.IsFinite(scale) && scale > 0 ? scale : 1f,
                Team = 0,
            };
            player.Minions.OutputQueue.Add(new(
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), art.Blob()),
                null, WorldId: id, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
        }
        return true;
    }

    /// <summary>Only the strongest active Tarred Ground slow applies to a hostile monster.</summary>
    internal static int BlockTarSlowPct(GameArea area, SpawnedMonster monster, double now)
    {
        if (!monster.Hostile || monster.Dead || monster.Life == 0 || !double.IsFinite(now)) return 0;
        if (!BlockTarGrounds.TryGetValue(area, out var list) || list.Count == 0) return 0;
        var pos = monster.Walk.Position(now);
        int slow = 0;
        for (int i = 0; i < list.Count; i++)
        {
            var patch = list[i];
            if (now >= patch.Until) continue;
            if (Dist(pos, patch.At) <= patch.Radius) slow = Math.Max(slow, patch.Slow);
        }
        return slow;
    }

    /// <summary>Prunes expired block-created Tarred Ground patches in <paramref name="player"/>'s area and removes
    /// expired ground objects owned by <paramref name="player"/>.</summary>
    internal static void TickBlockTarGroundsLocked(Player player, double now)
    {
        if (!double.IsFinite(now) || !BlockTarGrounds.TryGetValue(player.Area, out var list) || list.Count == 0) return;
        PruneExpiredBlockTarLocked(player, list, now);
    }

    static void PruneExpiredBlockTarLocked(Player player, List<BlockTarGroundPatch> list, double now)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var patch = list[i];
            if (now < patch.Until) continue;
            list.RemoveAt(i);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(patch.ObjectId), null,
                WorldId: patch.ObjectId, RemovesObject: true));
        }
    }
}
