using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Remnant of Corruption's degeneration and slow aura: the RemnantOfCorruptionMonsterAura mod (BuffTemplates 237,
// radius 30, BuffDefinitions 768 remnant_of_corruption_aura), −30% movement speed and physical damage per minute equal
// to 360% of maximum life plus 180% of maximum energy shield (6%/s life + 3%/s ES). Kept in its own file beside
// EssenceAuras.cs so tuning either aura touches nothing the other reads.
public static partial class Game
{
    public const string RemnantAuraMod = "RemnantOfCorruptionMonsterAura";
    sealed record RemnantAura(double Radius, ushort Buff, ushort Mod, int MoveSpeedPct, int PhysLifePerMinute, int PhysEsPerMinute);
    sealed record RemnantAuraSource(uint Id, SpawnedMonster Monster, RemnantAura Aura);
    sealed class RemnantAuraExposure
    {
        public readonly List<RemnantAuraSource> Sources = [];
        public double Last = double.NaN, MinionLast = double.NaN, Started = double.NegativeInfinity;
        public readonly double[] Carry = new double[5];
        public ushort? Buff;
        public uint Source;
        public int SlowPct;
        public bool Taking;
        public readonly Dictionary<uint, double[]> MinionCarry = [];
        public readonly List<GolemState.Golem> MinionScratch = [];
    }
    sealed class AreaRemnantRoster
    {
        public int Version = -1;
        public readonly List<RemnantAuraSource> Candidates = [];
        public readonly List<RemnantAuraSource> Sources = [];
    }
    static readonly RuleTable<Player, RemnantAuraExposure> RemnantAuraExposures = new();
    static readonly RuleTable<GameArea, AreaRemnantRoster> AreaRemnantRosters = new();
    static RemnantAura? RemnantAuraDefinition;

    /// <summary>Invalidates the cached Remnant of Corruption monster roster for <paramref name="area"/> after in-place
    /// monster mod or allegiance mutations.</summary>
    public static void InvalidateRemnantAuraRoster(GameArea area)
    {
        if (AreaRemnantRosters.TryGetValue(area, out var roster))
            roster.Version = -1;
    }
    internal static void LoadRemnantAuraData()
    {
        var mod = Items.Mods.ById(RemnantAuraMod);
        if (mod?.BuffTemplate is not int row || ClientTables.Table("BuffTemplates").Row(row) is not { } template
            || template.IntOrNull("BuffDefinitionsKey") is not int buff) { RemnantAuraDefinition = null; return; }
        int StatValue(uint id) => mod.Stats.FirstOrDefault(s => s.Id == id)?.Min ?? 0;
        RemnantAuraDefinition = new(template.Int("AuraRadius"), checked((ushort)buff), mod.Hash,
            StatValue(Stat.BaseMovementVelocityPlusPct),
            StatValue(Stat.BasePhysicalDamagePctOfMaximumLifeTakenPerMinute),
            StatValue(Stat.BasePhysicalDamagePctOfMaximumEnergyShieldTakenPerMinute));
    }

    static List<RemnantAuraSource> SyncAreaRemnantRosterLocked(GameArea area, bool force)
    {
        var roster = AreaRemnantRosters.GetOrCreateValue(area);
        int ver = area.MonstersVersion;
        if (force || roster.Version != ver)
        {
            roster.Version = ver;
            roster.Candidates.Clear();
            if (RemnantAuraDefinition is { } aura)
            {
                var living = area.SyncLivingMonsters();
                for (int i = 0; i < living.Count; i++)
                {
                    var (id, monster) = living[i];
                    if (!monster.Dead && monster.Life > 0 && HasMod(monster.Mods, aura.Mod))
                        roster.Candidates.Add(new(id, monster, aura));
                }
            }
        }
        roster.Sources.Clear();
        if (roster.Candidates.Count == 0) return roster.Sources;
        int write = 0;
        for (int i = 0; i < roster.Candidates.Count; i++)
        {
            var s = roster.Candidates[i];
            if (!s.Monster.Dead && s.Monster.Life > 0 && HasMod(s.Monster.Mods, s.Aura.Mod))
            {
                if (write != i) roster.Candidates[write] = s;
                write++;
                if (s.Monster.Hostile) roster.Sources.Add(s);
            }
        }
        if (write < roster.Candidates.Count)
            roster.Candidates.RemoveRange(write, roster.Candidates.Count - write);
        return roster.Sources;
    }

    public static void RefreshRemnantAuraSourcesLocked(Player conn)
    {
        var sources = SyncAreaRemnantRosterLocked(conn.Area, force: true);
        if (sources.Count == 0 && !RemnantAuraExposures.TryGetValue(conn, out _)) return;
        var state = RemnantAuraExposures.GetOrCreateValue(conn);
        state.Sources.Clear();
        for (int i = 0; i < sources.Count; i++) state.Sources.Add(sources[i]);
    }

    // No LINQ on the per-frame path: this runs over every monster of the area each tick.
    static bool HasMod(MonsterModSet set, ushort hash)
    {
        var mods = set.Mods;
        for (int i = 0; i < mods.Count; i++) if (mods[i].Hash == hash) return true;
        return false;
    }

    static RemnantAuraSource? RemnantAuraAt(Player conn, RemnantAuraExposure state, (int X, int Y) at, double now)
    {
        foreach (var source in state.Sources)
        {
            var m = source.Monster;
            if (m.Dead || m.Life == 0 || m.WorldHidden || !m.Hostile
                || !conn.Area.Monsters.TryGetValue(source.Id, out var held) || !ReferenceEquals(m, held)) continue;
            var from = m.Walk.Position(now);
            double dx = (double)from.X - at.X, dy = (double)from.Y - at.Y;
            if (dx * dx + dy * dy <= source.Aura.Radius * source.Aura.Radius) return source;
        }
        return null;
    }

    static void RemnantAuraIcon(Player conn, RemnantAuraExposure state, RemnantAuraSource? source)
    {
        int newSlow = source?.Aura.MoveSpeedPct ?? 0;
        bool slowChanged = state.SlowPct != newSlow;
        state.SlowPct = newSlow;
        if (state.Source != (source?.Id ?? 0))
        {
            if (state.Buff is ushort old)
                conn.Minions.OutputQueue.Add(new(InstanceEntities.RemoveBuff(conn.Id, old), "Remnant of Corruption aura ends", WorldId: conn.Id));
            state.Buff = null;
            state.Source = source?.Id ?? 0;
            if (source is not null)
            {
                ushort buff = conn.NextBuff++;
                state.Buff = buff;
                conn.Minions.OutputQueue.Add(new(InstanceEntities.AddBuff(conn.Id, buff, source.Aura.Buff, source.Id),
                    "Remnant of Corruption aura", WorldId: conn.Id));
            }
        }
        if (slowChanged && !conn.Closed)
        {
            MarkPlayerStats(conn, PlayerStatStep.Sources);
            conn.Pools = PoolsFor(conn, conn.Pools.Level);
            conn.ApplyMovementSpeed();
        }
    }

    /// <summary>GameEvents.PlayerStatSources: the −30% movement velocity slow while inside a Remnant of Corruption aura.
    /// Zero work when the player is not exposed.</summary>
    public static Dictionary<uint, int> RemnantAuraStats(Player conn, Dictionary<uint, int> stats)
    {
        if (!RemnantAuraExposures.TryGetValue(conn, out var state) || state.SlowPct == 0) return stats;
        uint key = Stat.BaseMovementVelocityPlusPct;
        stats[key] = (int)Math.Clamp((long)stats.GetValueOrDefault(key) + state.SlowPct, int.MinValue, int.MaxValue);
        return stats;
    }

    public static double PlayerRemnantAuraStarted(Player conn) =>
        RemnantAuraExposures.TryGetValue(conn, out var state) ? state.Started : double.NegativeInfinity;

    public static void ClearRemnantAuraExposure(Player conn)
    {
        if (!RemnantAuraExposures.TryGetValue(conn, out var state)) return;
        RemnantAuraIcon(conn, state, null);
        RemnantAuraExposures.Remove(conn);
    }

    public static IDisposable CleanupRemnantAuras() => new RemnantAuraCleanup();
    sealed class RemnantAuraCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (conn, _) in RemnantAuraExposures)
                ClearRemnantAuraExposure(conn);
            AreaRemnantRosters.Clear();
        }
    }

    public static int AdvanceRemnantAuraLocked(Player conn, double from, double until,
        IReadOnlyDictionary<uint, int> player, bool physicalImmune, double otherDotStart)
    {
        if (!RemnantAuraExposures.TryGetValue(conn, out var state)) return 0;
        if (conn.Paused) { state.Last = until; return 0; }
        from = Math.Max(from, double.IsNaN(state.Last) ? from : state.Last);
        state.Last = Math.Max(from, until);
        var source = conn.Closed || conn.LeavingArea || conn.PlayerLife == 0 || InGracePeriod(conn)
            ? null : RemnantAuraAt(conn, state, conn.Walk.Position(until), until);
        RemnantAuraIcon(conn, state, source);
        int Get(uint key) => player.GetValueOrDefault(key);
        if (source is null || conn.Immune || Get(Stat.BaseCannotBeDamaged) != 0)
        {
            state.Taking = false;
            Array.Clear(state.Carry);
            return 0;
        }
        var immune = PlayerImmunities(conn, player);
        if (physicalImmune) immune.Add(DamageType.Physical);
        var split = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(DamageType.Physical, 1, 1), Get);
        if (!split.Components.Any(part => !immune.Contains(part.Item1)))
        {
            state.Taking = false;
            Array.Clear(state.Carry);
            return 0;
        }
        if (until <= from) return 0;
        if (!state.Taking) { state.Started = from; state.Taking = true; }
        double lethe = Get(Stat.KeystoneLetheShade) != 0 && until - Math.Max(otherDotStart, state.Started) < 1 ? .5 : 1;
        double raw = conn.PlayerMaxLife * source.Aura.PhysLifePerMinute / 6000d
            + conn.EnergyShield.Maximum * source.Aura.PhysEsPerMinute / 6000d;
        return ApplyPlayerHazard(conn, split.Scale(raw * lethe), player, immune, until, until - from,
            state.Carry, monsterAura: true);
    }

    public static void TickRemnantAurasLocked(Player conn, double now)
    {
        if (conn.Closed) return;
        var sources = SyncAreaRemnantRosterLocked(conn.Area, force: false);
        if (sources.Count == 0)
        {
            if (RemnantAuraExposures.TryGetValue(conn, out var existing))
            {
                existing.Sources.Clear();
                existing.MinionLast = now;
                if (existing.MinionCarry.Count > 0) existing.MinionCarry.Clear();
            }
            return;
        }
        var state = RemnantAuraExposures.GetOrCreateValue(conn);
        state.Sources.Clear();
        for (int i = 0; i < sources.Count; i++) state.Sources.Add(sources[i]);
        double seconds = double.IsNaN(state.MinionLast) ? 0 : Math.Max(0, now - state.MinionLast);
        state.MinionLast = now;
        if (seconds <= 0 || conn.Paused || conn.Closed || conn.LeavingArea || InGracePeriod(conn)) return;
        if (conn.Golems.All.Count == 0 && conn.Reservations.Fighters.Count == 0 && conn.Summons.Fighters.Count == 0)
        {
            if (state.MinionCarry.Count > 0) state.MinionCarry.Clear();
            return;
        }
        var scratch = state.MinionScratch;
        scratch.Clear();
        try
        {
            foreach (var g in conn.Golems.All.Values) scratch.Add(g);
            foreach (var g in conn.Reservations.Fighters.Values) scratch.Add(g);
            foreach (var g in conn.Summons.Fighters.Values) scratch.Add(g);
            for (int i = 0; i < scratch.Count; i++)
            {
                var g = scratch[i];
                var m = g.Monster;
                if (m.Dead || m.Life == 0 || m.Invulnerable || m.Effects[Stat.BaseCannotBeDamaged] != 0
                    || g.Definition.Kind is "Agony" or "SkitterCold" or "SkitterLightning" or "SkitterFire") continue;
                if (RemnantAuraAt(conn, state, m.Walk.Position(now), now) is not { } source)
                { state.MinionCarry.Remove(g.Id); continue; }
                double raw = m.MaxLife * source.Aura.PhysLifePerMinute / 6000d
                    + g.ShieldPool.Maximum * source.Aura.PhysEsPerMinute / 6000d;
                if (!state.MinionCarry.TryGetValue(g.Id, out var carry))
                    state.MinionCarry[g.Id] = carry = new double[5];
                var packet = DamagePacket.Of(DamageType.Physical, raw, raw);
                var (life, healed, damaged) = ApplyMinionGroundPacket(conn, g, packet, seconds, now, carry);
                if (damaged) PublishEnergyShieldLocked(conn, g);
                m.Life = (uint)Math.Max(0, (long)m.Life - life);
                if (life > 0) MinionHeldAtOneLife(conn, g, now);
                if (damaged || healed)
                    conn.Minions.OutputQueue.Add(new([], "Remnant aura changes minion life", g.Id, m, PlayerMinions.OutputKind.Life));
                if (m.Life == 0)
                {
                    state.MinionCarry.Remove(g.Id);
                    GolemDieLocked(conn, g, now);
                }
            }
        }
        finally { scratch.Clear(); }
    }
}
