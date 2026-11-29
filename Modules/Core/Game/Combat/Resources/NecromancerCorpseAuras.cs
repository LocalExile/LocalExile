using GameServer.Core.World;

public static partial class Game
{
    // Both Necromancer notables check six metres around the caster and count a maximum of ten corpses.
    const int NecromancerCorpseRadius = 60, NecromancerCorpseLimit = 10;
    const double CorpsePactRange = 30.0;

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
        public readonly List<((int X, int Y) At, double AtTime)> RecentSpawnedCorpses = [];

        public void SyncArea(Player player)
        {
            if (ReferenceEquals(Area, player.Area) && Epoch == player.ProjectileEpoch) return;
            Area = player.Area;
            Epoch = player.ProjectileEpoch;
            EssenceGluttonUntil = double.NegativeInfinity;
            RecentSpawnedCorpses.Clear();
        }
    }

    static readonly RuleTable<Player, CorpseAuraSample> CorpseAuraSamples = new();
    static readonly RuleTable<Player, NecromancerCorpseState> NecromancerCorpseStates = new();

    static NecromancerCorpseState SyncNecromancerCorpseState(Player player)
    {
        var state = NecromancerCorpseStates.GetOrCreateValue(player);
        state.SyncArea(player);
        return state;
    }

    internal static void NoteNecromancerCorpseConsumedLocked(Player player, double now)
    {
        var raw = StatSourceValues(player);
        if (raw.GetValueOrDefault(Stat.RegeneratePctMaximumManaOver2SecondsOnConsumingCorpse) == 0
            && raw.GetValueOrDefault(Stat.RegeneratePctMaximumEnergyShieldOver2SecondsOnConsumingCorpse) == 0)
            return;
        var state = SyncNecromancerCorpseState(player);
        state.EssenceGluttonUntil = Math.Max(state.EssenceGluttonUntil, now + 2.0);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static void NotePlayerSpawnedCorpseLocked(Player player, (int X, int Y) at, double now)
    {
        if (StatSourceValues(player).GetValueOrDefault(Stat.EnemiesNearCorpsesCreatedRecentlyAreShockedAndChilled) == 0)
            return;
        var state = SyncNecromancerCorpseState(player);
        PruneRecentSpawnedCorpses(state.RecentSpawnedCorpses, now);
        state.RecentSpawnedCorpses.Add((at, now));
    }

    static void PruneRecentSpawnedCorpses(List<((int X, int Y) At, double AtTime)> list, double now)
    {
        for (int i = list.Count - 1; i >= 0; i--)
            if (now - list[i].AtTime > RecentEvents.WindowSeconds)
                list.RemoveAt(i);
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

    static void AddPlayerNecromancerCorpseAuras(Player player, StatMap stats, double now)
    {
        if (NecromancerCorpseStates.TryGetValue(player, out var state))
        {
            state.SyncArea(player);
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

    internal static double PlaguebringerEnemyDamageFactorLocked(Player player, SpawnedMonster attacker, double now)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)) return 1.0;
        int best = 0;
        Check(player);
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id)) Check(peer);
        return best < 0 ? Math.Max(0, 1 + best / 100.0) : 1.0;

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

    internal static bool HasPendingCorpsePactAura(Player player) =>
        NecromancerCorpseStates.TryGetValue(player, out var state) && state.RecentSpawnedCorpses.Count > 0;

    internal static void CorpsePactAuraTickLocked(Player player, double now)
    {
        if (!NecromancerCorpseStates.TryGetValue(player, out var state)) return;
        state.SyncArea(player);
        var spawned = state.RecentSpawnedCorpses;
        if (spawned.Count == 0 || player.PlayerLife == 0 || InTown(player)) return;
        PruneRecentSpawnedCorpses(spawned, now);
        if (spawned.Count == 0) return;
        if (StatSourceValues(player).GetValueOrDefault(Stat.EnemiesNearCorpsesCreatedRecentlyAreShockedAndChilled) == 0) return;
        var playerStats = CharacterPlayerStats(player);
        int PlayerStat(uint n) => GolemStat(playerStats, n);
        foreach (var m in player.Area.Monsters.Values)
        {
            if (!m.Hostile || m.Dead || m.Life == 0 || m.Invulnerable) continue;
            var pos = m.Walk.Position(now);
            bool near = false;
            for (int i = 0; i < spawned.Count; i++)
                if (Dist(pos, spawned[i].At) <= CorpsePactRange) { near = true; break; }
            if (!near) continue;
            bool changed = false;
            if (m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) < 15
                && m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill, 1.0, now, PlayerStat, n => m.Effects[n], stated: 15) is { } chill)
            {
                InflictedLocked(player, m, AilmentType.Chill, chill.Until);
                changed = true;
            }
            if (m.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) < 15
                && m.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock, 1.0, now, PlayerStat, n => m.Effects[n], stated: 15) is { } shock)
            {
                InflictedLocked(player, m, AilmentType.Shock, shock.Until);
                changed = true;
            }
            if (changed) m.PresentationChanged?.Invoke();
        }
    }

    static void AddMinionNecromancerCorpseAuras(Player owner, GolemState.Golem minion,
        Dictionary<uint, int> received, double now)
    {
        var position = minion.Monster.Walk.Position(now);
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