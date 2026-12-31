using GameServer.Core.World;

public static partial class Game
{
    // All three Necromancer corpse notables use six metres; Essence Glutton counts up to ten corpses.
    const int NecromancerCorpseRadius = 60, NecromancerCorpseLimit = 10;

    sealed class CorpseAuraSample
    {
        public GameArea? Area;
        public double At = double.NegativeInfinity;
        public (int X, int Y) Position;
        public int Count;
    }

    sealed class NecromancerCorpseState
    {
        public GameArea? Area;
        public int Epoch;
        public double EssenceGluttonUntil = double.NegativeInfinity;
        public readonly List<(uint Id, (int X, int Y) At, double AtTime)> RecentSpawnedCorpses = [];
        public HashSet<SpawnedMonster> Covered = [];
        public HashSet<SpawnedMonster> Current = [];
        public readonly HashSet<uint> SeenIds = [];

        public void SyncArea(Player player, double now)
        {
            if (ReferenceEquals(Area, player.Area) && Epoch == player.ProjectileEpoch) return;
            ClearCovered(player, now);
            Area = player.Area;
            Epoch = player.ProjectileEpoch;
            EssenceGluttonUntil = double.NegativeInfinity;
            RecentSpawnedCorpses.Clear();
        }

        public void ClearCovered(Player player, double now)
        {
            if (Covered.Count == 0) return;
            ulong source = CorpsePactAuraSource(player);
            foreach (var monster in Covered) RemoveCorpsePactAura(player, monster, source, now);
            Covered.Clear();
            Current.Clear();
        }
    }

    static readonly RuleTable<Player, CorpseAuraSample> CorpseAuraSamples = new();
    static readonly RuleTable<Player, NecromancerCorpseState> NecromancerCorpseStates = new();

    static ulong CorpsePactAuraSource(Player player) => (1UL << 62) | player.Id;

    static NecromancerCorpseState SyncNecromancerCorpseState(Player player, double now)
    {
        var state = NecromancerCorpseStates.GetOrCreateValue(player);
        state.SyncArea(player, now);
        return state;
    }

    internal static void NoteNecromancerCorpseConsumedLocked(Player player, double now)
    {
        var raw = StatSourceValues(player);
        if (raw.GetValueOrDefault(Stat.RegeneratePctMaximumManaOver2SecondsOnConsumingCorpse) == 0
            && raw.GetValueOrDefault(Stat.RegeneratePctMaximumEnergyShieldOver2SecondsOnConsumingCorpse) == 0)
            return;
        var state = SyncNecromancerCorpseState(player, now);
        state.EssenceGluttonUntil = Math.Max(state.EssenceGluttonUntil, now + 2.0);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static void NotePlayerSpawnedCorpseLocked(Player player, uint corpseId, (int X, int Y) at, double now)
    {
        if (StatSourceValues(player).GetValueOrDefault(Stat.EnemiesNearCorpsesCreatedRecentlyAreShockedAndChilled) == 0)
            return;
        var state = SyncNecromancerCorpseState(player, now);
        PruneRecentSpawnedCorpses(state.RecentSpawnedCorpses, player.Area, now);
        state.RecentSpawnedCorpses.Add((corpseId, at, now));
    }

    static void PruneRecentSpawnedCorpses(List<(uint Id, (int X, int Y) At, double AtTime)> list, GameArea area, double now)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var entry = list[i];
            if (now - entry.AtTime > RecentEvents.WindowSeconds
                || !area.Monsters.TryGetValue(entry.Id, out var corpse)
                || !IsCorpse(corpse) || corpse.Ailments.Shattered)
                list.RemoveAt(i);
        }
    }

    static int NearbyNecromancerCorpses(Player caster, (int X, int Y) position, double now)
    {
        var sample = CorpseAuraSamples.GetOrCreateValue(caster);
        if (sample.Area == caster.Area && sample.At == now && sample.Position == position) return sample.Count;
        // Corpses stop blocking movement and can be absent from the living-monster grid.
        int count = 0;
        foreach (var corpse in caster.Area.Monsters.Values)
            if (IsCorpse(corpse) && !corpse.Ailments.Shattered
                && Dist(corpse.Walk.Position(now), position) <= NecromancerCorpseRadius && ++count == NecromancerCorpseLimit)
                break;
        sample.Area = caster.Area;
        sample.At = now;
        sample.Position = position;
        return sample.Count = count;
    }

    sealed class CorpsewalkerCount
    {
        public GameArea? Area;
        public int Nearby;
    }

    static readonly RuleTable<Player, CorpsewalkerCount> CorpsewalkerCounts = new();

    public static async Task TickCorpsewalker(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        var stats = player.StatSourcesCache?.Sources;
        int count = 0;
        if (stats is not null && player.PlayerLife > 0 && !InTown(player)
            && (stats.GetValueOrDefault(Stat.MovementSpeedPlusPctPerNearbyCorpse) != 0
                || stats.GetValueOrDefault(Stat.LifeRegenerationPerMinutePerNearbyCorpse) != 0))
        {
            double now = AreaTime(player);
            var here = player.Walk.Position(now);
            count = NearbyCorpsewalkerCorpses(player, here, now);
        }
        if (count == 0 && !CorpsewalkerCounts.TryGetValue(player, out _)) return;
        var state = CorpsewalkerCounts.GetOrCreateValue(player);
        if (state.Area == player.Area && state.Nearby == count) return;
        state.Area = player.Area;
        state.Nearby = count;
        MarkPlayerStats(player, PlayerStatStep.Sources);
        RecomputePoolsAndSpeed(player);
        await SendCharacterStats(player, PlayerStatChange.Sources);
    }

    public static int NearbyCorpsewalkerCorpses(Player player, (int X, int Y) at, double now) =>
        player.Area.Monsters.Values.Count(corpse => IsCorpse(corpse) && !corpse.Ailments.Shattered
            && Dist(corpse.Walk.Position(now), at) <= NecromancerCorpseRadius);

    static void AddCorpsewalkerStats(Player player, Dictionary<uint, int> stats)
    {
        if (!CorpsewalkerCounts.TryGetValue(player, out var state) || state.Area != player.Area || state.Nearby == 0) return;
        Add(Stat.MovementSpeedPlusPctPerNearbyCorpse, Stat.BaseMovementVelocityPlusPct);
        Add(Stat.LifeRegenerationPerMinutePerNearbyCorpse, Stat.BaseLifeRegenerationRatePerMinute);

        void Add(uint input, uint output)
        {
            if (stats.GetValueOrDefault(input) is var perCorpse and not 0)
                stats[output] = ActorScale.Saturate((long)stats.GetValueOrDefault(output) + (long)perCorpse * state.Nearby);
        }
    }

    static void AddPlayerNecromancerCorpseAuras(Player player, StatMap stats, double now)
    {
        if (NecromancerCorpseStates.TryGetValue(player, out var state))
        {
            state.SyncArea(player, now);
            if (now < state.EssenceGluttonUntil)
            {
                int mana2s = stats.GetValueOrDefault(Stat.RegeneratePctMaximumManaOver2SecondsOnConsumingCorpse);
                int es2s = stats.GetValueOrDefault(Stat.RegeneratePctMaximumEnergyShieldOver2SecondsOnConsumingCorpse);
                if (mana2s != 0)
                    stats[Stat.ManaRegenerationRatePerMinutePct] = ActorScale.Saturate(
                        (long)stats.GetValueOrDefault(Stat.ManaRegenerationRatePerMinutePct) + mana2s * 30L);
                if (es2s != 0)
                    stats[Stat.BaseEnergyShieldRegenerationRatePerMinutePct] = ActorScale.Saturate(
                        (long)stats.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinutePct) + es2s * 30L);
                if (mana2s != 0 || es2s != 0) StatsChangeIn(state.EssenceGluttonUntil - now);
            }
        }
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)) return;
        var position = player.Walk.Position(now);
        int damage = 0, energyShield = 0, mana = 0;
        bool hasAura = false;
        Apply(player);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id)) Apply(peer);
        if (hasAura) StatsChangeIn(0.5);
        if (damage > 0)
            stats[Stat.DamagePlusPctFinalFromNecromancerAura] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.DamagePlusPctFinalFromNecromancerAura) + damage);
        if (energyShield > 0)
            stats[Stat.BaseEnergyShieldRegenerationRatePerMinutePct] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinutePct) + energyShield);
        if (mana > 0)
            stats[Stat.BaseManaRegenerationRatePerMinute] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.BaseManaRegenerationRatePerMinute) + mana);

        void Apply(Player caster)
        {
            if (caster.Closed || caster.LeavingArea || caster.PlayerLife == 0 || InTown(caster)) return;
            var casterStats = ReferenceEquals(caster, player) ? stats : StatSourceValues(caster);
            int more = casterStats.GetValueOrDefault(Stat.NecromancerDamagePlusPctFinalForYouAndAlliesWithNearbyCorpse);
            int perCorpse = casterStats.GetValueOrDefault(Stat.DamagePlusPctFinalToYouAndNearbyAlliesPerNearbyCorpsesUpTo10Pct);
            int shield = casterStats.GetValueOrDefault(Stat.NecromancerEnergyShieldRegenerationRatePerMinutePctForYouAndAlliesPerNearbyCorpse);
            int manaRate = casterStats.GetValueOrDefault(Stat.NecromancerManaRegenerationRatePerMinuteForYouAndAlliesPerNearbyCorpse);
            if (more == 0 && perCorpse == 0 && shield == 0 && manaRate == 0) return;
            hasAura = true;
            var from = caster.Walk.Position(now);
            if (Dist(from, position) > NecromancerCorpseRadius) return;
            int count = NearbyNecromancerCorpses(caster, from, now);
            if (count == 0) return;
            damage = Math.Max(damage, Math.Max(more, (int)Math.Clamp((long)perCorpse * count, 0, 10)));
            energyShield = Math.Max(energyShield, ActorScale.Saturate((long)shield * count));
            mana = Math.Max(mana, ActorScale.Saturate((long)manaRate * count));
        }
    }

    internal static int PlaguebringerEnemyDamageReducedLocked(Player player, SpawnedMonster attacker, double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)) return 0;
        int best = 0;
        Check(player);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id)) Check(peer);
        return best;

        void Check(Player caster)
        {
            if (caster.Closed || caster.LeavingArea || caster.PlayerLife == 0 || InTown(caster)) return;
            int pct = StatSourceValues(caster).GetValueOrDefault(Stat.NecromancerDamagePlusPctForNearbyEnemiesWithNearbyCorpse);
            if (pct >= best) return;
            var from = caster.Walk.Position(now);
            if (Dist(attacker.Walk.Position(now), from) <= NecromancerCorpseRadius
                && NearbyNecromancerCorpses(caster, from, now) > 0)
                best = pct;
        }
    }

    static DamagePacket ApplyPlaguebringerEnemyDamageLocked(Player player, SpawnedMonster attacker, DamagePacket hit, double now)
    {
        int reduced = PlaguebringerEnemyDamageReducedLocked(player, attacker, now);
        if (reduced == 0) return hit;
        var effects = attacker.Effects;
        return hit.Select((type, range) =>
        {
            double basis = 100d + effects[Stat.DamagePlusPct] + effects[MonsterModEffects.FightDamagePlusPct] +
                effects[type switch
            {
                DamageType.Physical => Stat.PhysicalDamagePlusPct,
                DamageType.Fire => Stat.FireDamagePlusPct,
                DamageType.Cold => Stat.ColdDamagePlusPct,
                DamageType.Lightning => Stat.LightningDamagePlusPct,
                _ => Stat.ChaosDamagePlusPct,
            }];
            return range.Scale(basis > 0 ? Math.Max(0, basis + reduced) / basis : 0);
        });
    }

    internal static bool HasPendingCorpsePactAura(Player player) =>
        NecromancerCorpseStates.TryGetValue(player, out var state)
        && (state.RecentSpawnedCorpses.Count > 0 || state.Covered.Count > 0);

    static void RemoveCorpsePactAura(Player player, SpawnedMonster monster, ulong source, double now)
    {
        double beforeChill = monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now);
        double beforeShock = monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
        monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Chill, source);
        monster.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, source, now);
        EndGlacialCageAuraChill(monster, player.Id, source, now);
        if (beforeChill != monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now)
            || beforeShock != monster.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now))
            monster.PresentationChanged?.Invoke();
    }

    internal static void CorpsePactAuraTickLocked(Player player, double now)
    {
        if (!NecromancerCorpseStates.TryGetValue(player, out var state)) return;
        state.SyncArea(player, now);
        var spawned = state.RecentSpawnedCorpses;
        if (spawned.Count == 0 && state.Covered.Count == 0) return;
        PruneRecentSpawnedCorpses(spawned, player.Area, now);
        if (spawned.Count == 0 || player.PlayerLife == 0 || InTown(player)
            || StatSourceValues(player).GetValueOrDefault(Stat.EnemiesNearCorpsesCreatedRecentlyAreShockedAndChilled) == 0)
        {
            state.ClearCovered(player, now);
            return;
        }
        var playerStats = CharacterPlayerStats(player);
        int AilmentStat(uint n) => PanelStats.Of(n, playerStats.GetValueOrDefault);
        bool coldTaken = AilmentStat(Stat.SupportChillsAlsoGrantColdDamageTakenPlusPctEqualToSlowAmount) != 0;
        int glacialCage = playerStats.GetValueOrDefault(Stat.PermanentDamagePlusPctPerSecondOfChill);
        ulong source = CorpsePactAuraSource(player);
        state.Current.Clear();
        var seen = state.SeenIds;
        seen.Clear();
        int maxRadius = AreaMaxMonsterRadius(player.Area);
        for (int ci = 0; ci < spawned.Count; ci++)
        {
            var corpseAt = spawned[ci].At;
            foreach (var (id, m) in player.Area.MonstersNear(corpseAt, NecromancerCorpseRadius + maxRadius, now,
                includeNonTargetable: true))
            {
                if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable) continue;
                if (Dist(m.Walk.Position(now), corpseAt) > NecromancerCorpseRadius) continue;
                if (!seen.Add(id)) continue;
                double beforeChill = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now);
                double beforeShock = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now);
                var chill = m.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Chill, source, 0.5, now,
                    AilmentStat, n => m.Effects[n], stated: null, coldTakenFromChill: coldTaken, owner: player.Id);
                if (chill is not null)
                {
                    InflictedLocked(player, m, AilmentType.Chill, chill.Until, countAsInflicted: true,
                        playerStats: playerStats);
                    if (!state.Covered.Contains(m)) RecoverLifeOnNewChillLocked(player, m, chill, playerStats);
                    player.RecentEvents.Record(StatConditions.ChilledEnemy, now);
                }
                RecordGlacialCageAuraChill(m, player.Id, source, now, chill?.Until ?? now, glacialCage);
                var shock = m.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Shock, source, 0.5, now,
                    AilmentStat, n => m.Effects[n], stated: null, coldTakenFromChill: false, owner: player.Id);
                if (shock is not null)
                {
                    InflictedLocked(player, m, AilmentType.Shock, shock.Until);
                    player.ProjectileRuntime?.GalvanicOnShock(m, now);
                }
                if (chill is not null || shock is not null) state.Current.Add(m);
                if (beforeChill != m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now)
                    || beforeShock != m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now))
                    m.PresentationChanged?.Invoke();
            }
        }
        foreach (var monster in state.Covered)
            if (!state.Current.Contains(monster)) RemoveCorpsePactAura(player, monster, source, now);
        (state.Covered, state.Current) = (state.Current, state.Covered);
        state.Current.Clear();
    }

    static void AddMinionNecromancerCorpseAuras(Player owner, SpawnedMonster ally,
        Dictionary<uint, int> received, double now)
    {
        var position = ally.Walk.Position(now);
        int damage = 0, energyShield = 0, mana = 0;
        Apply(owner);
        if (owner.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(owner.Id)) Apply(peer);
        Add(Stat.DamagePlusPctFinalFromNecromancerAura, damage);
        Add(Stat.BaseEnergyShieldRegenerationRatePerMinutePct, energyShield);
        Add(Stat.BaseManaRegenerationRatePerMinute, mana);

        void Apply(Player caster)
        {
            if (caster.Closed || caster.LeavingArea || caster.PlayerLife == 0 || InTown(caster)) return;
            var from = caster.Walk.Position(now);
            if (Dist(from, position) > NecromancerCorpseRadius) return;
            var stats = StatSourceValues(caster);
            int more = stats.GetValueOrDefault(Stat.NecromancerDamagePlusPctFinalForYouAndAlliesWithNearbyCorpse);
            int perCorpse = stats.GetValueOrDefault(Stat.DamagePlusPctFinalToYouAndNearbyAlliesPerNearbyCorpsesUpTo10Pct);
            int shield = stats.GetValueOrDefault(Stat.NecromancerEnergyShieldRegenerationRatePerMinutePctForYouAndAlliesPerNearbyCorpse);
            int manaRate = stats.GetValueOrDefault(Stat.NecromancerManaRegenerationRatePerMinuteForYouAndAlliesPerNearbyCorpse);
            if (more == 0 && perCorpse == 0 && shield == 0 && manaRate == 0) return;
            int count = NearbyNecromancerCorpses(caster, from, now);
            if (count == 0) return;
            damage = Math.Max(damage, Math.Max(more, (int)Math.Clamp((long)perCorpse * count, 0, 10)));
            energyShield = Math.Max(energyShield, ActorScale.Saturate((long)shield * count));
            mana = Math.Max(mana, ActorScale.Saturate((long)manaRate * count));
        }

        void Add(uint stat, int value)
        {
            if (value > 0) received[stat] = ActorScale.Saturate((long)received.GetValueOrDefault(stat) + value);
        }
    }

    static double MinionNecromancerCorpseDamage(MonsterModEffects effects) =>
        Math.Max(0, 1 + effects[Stat.DamagePlusPctFinalFromNecromancerAura] / 100d);
}
