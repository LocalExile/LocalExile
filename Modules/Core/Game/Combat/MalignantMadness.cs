public static partial class Game
{
    const ushort MalignantMadnessBuff = 983;
    const int MaddeningPresenceRadius = 30;
    sealed record MaddeningPresence(GameArea Area, double Until);
    static readonly RuleTable<Player, MaddeningPresence> MaddeningPresenceOf = new();

    static void GainMaddeningPresenceOnKill(Player player, SpawnedMonster victim, double now)
    {
        if (victim.Rarity is not (GameServer.Core.Protocol.Instance.MonsterRarity.Rare or GameServer.Core.Protocol.Instance.MonsterRarity.Unique) || player.PlayerLife == 0) return;
        int durationMs = PlayerStatValues(player).GetValueOrDefault(Stat.GainDebilitatingPresenceMsOnKillVsRareOrUniqueEnemy);
        if (durationMs <= 0) return;
        MaddeningPresenceOf.AddOrUpdate(player, new(player.Area, now + durationMs / 1000d));
        PresentNearby(player);
    }

    static bool MaddeningPresenceActive(Player player, double now)
    {
        if (!MaddeningPresenceOf.TryGetValue(player, out var presence)) return false;
        if (player.PlayerLife > 0 && ReferenceEquals(player.Area, presence.Area) && now < presence.Until)
        {
            // A stationary pack may have no more zone changes. Re-arm after any earlier presentation or refresh.
            PresentIn(player, presence.Until - now);
            return true;
        }
        MaddeningPresenceOf.Remove(player);
        return false;
    }
    const string MalignantMadnessKey = "MalignantMadness";
    static readonly IReadOnlyDictionary<uint, int> MalignantMadnessStats = new Dictionary<uint, int>
    {
        [Stat.ActionSpeedMinusPct] = 10,
        [Stat.DamagePlusPct] = -10,
    };

    sealed class MalignantMadnessState(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly Dictionary<(Player Caster, ushort Skill), double> ReadyAt = [];
        public readonly HashSet<Player> NearbyPresence = [];
        public bool Applied;
        public AreaTimer? HitExpiry;

        public void Present(SpawnedMonster monster, bool active)
        {
            if (active == Applied) return;
            Applied = active;
            if (active)
            {
                monster.SetTemporaryStats(MalignantMadnessKey, MalignantMadnessStats);
                Area.Buffs.Set(monster.ObjectId, new(MalignantMadnessBuff, monster.ObjectId));
            }
            else if (monster.TemporaryStats.TryGetValue(MalignantMadnessKey, out var current)
                && ReferenceEquals(MalignantMadnessStats, current))
            {
                monster.RemoveTemporaryStats(MalignantMadnessKey);
                Area.Buffs.Clear(monster.ObjectId, MalignantMadnessBuff, monster.ObjectId);
            }
            monster.PresentationChanged?.Invoke();
        }
    }

    static readonly RuleTable<SpawnedMonster, MalignantMadnessState> MalignantMadness = new();

    static double StepMalignantMadnessLocked(Player player, SpawnedMonster monster, CurseAura[] auras, double now, bool living, bool presence)
    {
        MalignantMadness.TryGetValue(monster, out var state);
        if (presence)
        {
            state ??= MalignantMadness.GetValue(monster, _ => new(player.Area));
            state.NearbyPresence.Add(player);
        }
        else state?.NearbyPresence.Remove(player);
        if (state is null && auras.Length == 0) return double.PositiveInfinity;

        bool Covers(CurseAura aura) => living && aura.MadnessSeconds > 0
            && InZone(player, player.Id, EnemyAuraZones, CurseZone + aura.Aura.SkillId, monster.ObjectId);
        if (state is not null)
            foreach (var key in state.ReadyAt.Keys)
                if (key.Caster == player && !auras.Any(a => a.Aura.SkillId == key.Skill && Covers(a)))
                    state.ReadyAt.Remove(key);

        double wake = double.PositiveInfinity;
        foreach (var aura in auras)
        {
            if (!Covers(aura)) continue;
            state ??= MalignantMadness.GetValue(monster, _ => new(player.Area));
            var key = (player, aura.Aura.SkillId);
            if (!state.ReadyAt.TryGetValue(key, out double ready))
                state.ReadyAt.Add(key, ready = now + aura.MadnessSeconds);
            if (ready > now) wake = Math.Min(wake, ready);
        }
        if (state is not null) RefreshMalignantMadness(monster, state, now);
        return wake;
    }

    static void InflictMalignantMadness(GameArea area, SpawnedMonster monster, double now)
    {
        var state = MalignantMadness.GetValue(monster, _ => new(area));
        if (state.HitExpiry is null)
            state.HitExpiry = area.Timers.After(area.Frame, AreaDelayFrames(4), _ =>
            {
                state.HitExpiry = null;
                RefreshMalignantMadness(monster, state, area.Time);
            }, source: CombatLifetime);
        else state.HitExpiry.EndFrame = area.Frame + AreaDelayFrames(4);
        RefreshMalignantMadness(monster, state, now);
    }

    static void RefreshMalignantMadness(SpawnedMonster monster, MalignantMadnessState state, double now)
    {
        state.Present(monster, monster.Hostile && !monster.Dead && monster.Life > 0
            && (state.HitExpiry is not null || state.NearbyPresence.Count > 0 || state.ReadyAt.Values.Any(ready => ready <= now)));
        if (state.HitExpiry is null && state.ReadyAt.Count == 0 && state.NearbyPresence.Count == 0) MalignantMadness.Remove(monster);
    }

    static void ForgetMalignantMadnessSource(Player player, SpawnedMonster monster, double now)
    {
        if (!MalignantMadness.TryGetValue(monster, out var state)) return;
        state.NearbyPresence.Remove(player);
        foreach (var key in state.ReadyAt.Keys)
            if (key.Caster == player) state.ReadyAt.Remove(key);
        RefreshMalignantMadness(monster, state, now);
    }

    internal static IDisposable CleanupMalignantMadness() => new MalignantMadnessCleanup();

    sealed class MalignantMadnessCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (monster, state) in MalignantMadness)
                if (state.Area.Driven && !state.Area.Owned) state.Area.Defer(_ => state.Present(monster, false));
                else state.Present(monster, false);
        }
    }
}
