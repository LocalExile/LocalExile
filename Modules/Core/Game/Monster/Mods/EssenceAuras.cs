using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Core;

public static partial class Game
{
    public const string EssenceLifeDegen = "MonsterAuraEssenceEnemyLifeDegen1";
    sealed record EssenceAura(double Radius, ushort Buff, ushort Mod, int ModRow, int ChaosLifePerMinute);
    sealed record EssenceAuraSource(uint Id, SpawnedMonster Monster, EssenceAura Aura);
    sealed class EssenceAuraExposure
    {
        public readonly List<EssenceAuraSource> Sources = [];
        public double Last = double.NaN, MinionLast = double.NaN, Started = double.NegativeInfinity;
        public readonly double[] Carry = new double[5];
        public ushort? Buff;
        public ushort BuffRow;
        public uint Source;
        public bool Taking;
        public readonly Dictionary<uint, double[]> MinionCarry = [];
    }
    static readonly RuleTable<Player, EssenceAuraExposure> EssenceAuraExposures = new();
    static EssenceAura? EssenceDegenDefinition;
    static EssenceAura? SpeciesDegenDefinition;
    internal static void LoadEssenceAurasData()
    {
        EssenceDegenDefinition = LifeDegenAura(EssenceLifeDegen);
        SpeciesDegenDefinition = LifeDegenAura("MonsterAuraEnemyLifeDegen2_");
    }

    static EssenceAura? LifeDegenAura(string id)
    {
        var mod = Items.Mods.ById(id);
        if (mod?.BuffTemplate is not int row || ClientTables.Table("BuffTemplates").Row(row) is not { } template
            || template.IntOrNull("BuffDefinitionsKey") is not int buff) return null;
        int value = mod.Stats.FirstOrDefault(s => s.Id == Stat.BaseChaosDamagePctOfMaximumLifeTakenPerMinute)?.Min ?? 0;
        return value > 0 ? new(template.Int("AuraRadius"), checked((ushort)buff), mod.Hash, mod.Row, value) : null;
    }

    // Companion cadence gathers sources once; resource recovery examines only aura carriers, with its prepared stats.
    // Rebuilding also admits retained monsters after module replacement and notices changed mod sets.
    public static void RefreshEssenceAuraSourcesLocked(Player player)
    {
        var state = EssenceAuraExposures.GetOrCreateValue(player);
        state.Sources.Clear();
        if (EssenceDegenDefinition is null && SpeciesDegenDefinition is null) return;
        foreach (var (id, monster) in Roster(player.Area).Degen)
        {
            if (!monster.Hostile || monster.Dead || monster.Life == 0
                || monster.Mods.Effects[Stat.BaseChaosDamagePctOfMaximumLifeTakenPerMinute] <= 0) continue;
            if (EssenceDegenDefinition is { } essence && HasMod(monster.Mods, essence.Mod))
                state.Sources.Add(new(id, monster, essence));
            if (SpeciesDegenDefinition is { } innate && monster.Mods.SpeciesApplied
                && monster.Variety?.ActiveSpeciesModsOrEmpty.Contains(innate.ModRow) == true)
                state.Sources.Add(new(id, monster, innate));
        }
    }

    static EssenceAuraSource? EssenceAuraAt(Player player, EssenceAuraExposure state, (int X, int Y) at, double now)
    {
        EssenceAuraSource? strongest = null;
        foreach (var source in state.Sources)
        {
            var m = source.Monster;
            if (m.Dead || m.Life == 0 || m.WorldHidden || !m.Hostile || MonsterDamageSuppressed(m, now)
                || !player.Area.Monsters.TryGetValue(source.Id, out var held) || !ReferenceEquals(m, held)) continue;
            var from = m.Walk.Position(now);
            double dx = (double)from.X - at.X, dy = (double)from.Y - at.Y;
            if (dx * dx + dy * dy <= source.Aura.Radius * source.Aura.Radius
                && (strongest is null || strongest.Aura.ChaosLifePerMinute < source.Aura.ChaosLifePerMinute)) strongest = source;
        }
        return strongest;
    }

    static void EssenceAuraIcon(Player player, EssenceAuraExposure state, EssenceAuraSource? source)
    {
        if (state.Source == (source?.Id ?? 0) && state.BuffRow == (source?.Aura.Buff ?? 0)) return;
        if (state.Buff is ushort old)
            player.Minions.OutputQueue.Add(new(InstanceEntities.RemoveBuff(player.Id, old), "Essence degeneration aura ends", WorldId: player.Id));
        state.Buff = null;
        state.Source = source?.Id ?? 0;
        state.BuffRow = source?.Aura.Buff ?? 0;
        if (source is null) return;
        ushort buff = player.NextBuff++;
        state.Buff = buff;
        player.Minions.OutputQueue.Add(new(InstanceEntities.AddBuff(player.Id, buff, source.Aura.Buff, source.Id),
            "Essence degeneration aura", WorldId: player.Id));
    }

    public static double PlayerEssenceAuraStarted(Player player) =>
        EssenceAuraExposures.TryGetValue(player, out var state) ? state.Started : double.NegativeInfinity;

    public static void ClearEssenceAuraExposure(Player player)
    {
        if (!EssenceAuraExposures.TryGetValue(player, out var state)) return;
        EssenceAuraIcon(player, state, null);
        EssenceAuraExposures.Remove(player);
    }

    public static IDisposable CleanupEssenceAuras() => new EssenceAuraCleanup();
    sealed class EssenceAuraCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, _) in EssenceAuraExposures)
                ClearEssenceAuraExposure(player);
        }
    }

    public static int AdvanceEssenceAuraLocked(Player player, double from, double until,
        IReadOnlyDictionary<uint, int> playerStats, bool chaosImmune, double otherDotStart)
    {
        if (!EssenceAuraExposures.TryGetValue(player, out var state)) return 0;
        if (player.Paused) { state.Last = until; return 0; }
        from = Math.Max(from, double.IsNaN(state.Last) ? from : state.Last);
        state.Last = Math.Max(from, until);
        var source = player.Closed || player.LeavingArea || player.PlayerLife == 0 || InGracePeriod(player)
            ? null : EssenceAuraAt(player, state, player.Walk.Position(until), until);
        EssenceAuraIcon(player, state, source);
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        if (source is null || player.Immune || Get(Stat.BaseCannotBeDamaged) != 0)
        {
            state.Taking = false;
            Array.Clear(state.Carry);
            return 0;
        }
        var immune = PlayerImmunities(player, playerStats);
        if (chaosImmune) immune.Add(DamageType.Chaos);
        var split = PlayerDamageTaken.ShiftOverTime(DamagePacket.Of(DamageType.Chaos, 1, 1), Get);
        if (!split.Components.Any(part => !immune.Contains(part.Item1)))
        {
            state.Taking = false;
            Array.Clear(state.Carry);
            return 0;
        }
        if (until <= from) return 0;
        if (!state.Taking) { state.Started = from; state.Taking = true; }
        double lethe = Get(Stat.KeystoneLetheShade) != 0 && until - Math.Max(otherDotStart, state.Started) < 1 ? .5 : 1;
        double raw = player.PlayerMaxLife * source.Aura.ChaosLifePerMinute / 6000d
            * source.Monster.Ailments.ChillDamageDealtFactor(until);
        return ApplyPlayerHazard(player, split.Scale(raw * lethe), playerStats, immune, until, until - from,
            state.Carry, monsterAura: true);
    }

    public static void TickEssenceAurasLocked(Player player, double now)
    {
        if (player.Closed) return;
        RefreshEssenceAuraSourcesLocked(player);
        var state = EssenceAuraExposures.GetOrCreateValue(player);
        double seconds = double.IsNaN(state.MinionLast) ? 0 : Math.Max(0, now - state.MinionLast);
        state.MinionLast = now;
        if (seconds <= 0 || player.Paused || player.Closed || player.LeavingArea || InGracePeriod(player)) return;
        if (state.Sources.Count == 0) { state.MinionCarry.Clear(); return; }
        foreach (var g in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values).ToArray())
        {
            var m = g.Monster;
            if (m.Dead || m.Life == 0 || m.Invulnerable || m.Effects[Stat.BaseCannotBeDamaged] != 0
                || g.Definition.Kind is "Agony" or "SkitterCold" or "SkitterLightning" or "SkitterFire") continue;
            if (EssenceAuraAt(player, state, m.Walk.Position(now), now) is not { } source)
            { state.MinionCarry.Remove(g.Id); continue; }
            double raw = m.MaxLife * source.Aura.ChaosLifePerMinute / 6000d;
            if (!state.MinionCarry.TryGetValue(g.Id, out var carry))
                state.MinionCarry[g.Id] = carry = new double[5];
            var packet = DamagePacket.Of(DamageType.Chaos, raw, raw);
            var (life, healed, damaged) = ApplyMinionGroundPacket(player, g, packet, seconds, now, carry);
            if (damaged) PublishEnergyShieldLocked(player, g);
            m.Life = (uint)Math.Max(0, (long)m.Life - life);
            if (life > 0) MinionHeldAtOneLife(player, g, now);
            if (damaged || healed)
                player.Minions.OutputQueue.Add(new([], "Essence aura changes minion life", g.Id, m, PlayerMinions.OutputKind.Life));
            if (m.Life == 0)
            {
                state.MinionCarry.Remove(g.Id);
                GolemDieLocked(player, g, now);
            }
        }
    }
}
