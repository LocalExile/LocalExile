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
        public double Last = double.NaN, MinionLast = double.NaN, Started = double.NegativeInfinity, Carry, TakenCarry;
        public ushort? Buff;
        public ushort BuffRow;
        public uint Source;
        public bool Taking;
        public readonly Dictionary<uint, double> MinionCarry = [];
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

    sealed class AreaEssenceAuraCache
    {
        public int Count = -1;
        public int Version = -1;
        public readonly List<EssenceAuraSource> Sources = [];
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<World, AreaEssenceAuraCache> AreaEssenceAuras = new();

    // Companion cadence gathers sources once per area version; resource recovery examines only aura carriers.
    public static void RefreshEssenceAuraSourcesLocked(Player player)
    {
        var state = EssenceAuraExposures.GetOrCreateValue(player);
        if (EssenceDegenDefinition is null && SpeciesDegenDefinition is null) { state.Sources.Clear(); return; }
        var area = player.Area;
        var areaCache = AreaEssenceAuras.GetOrCreateValue(area);
        int count = area.Monsters.Count;
        int version = area.MonstersVersion;
        if (areaCache.Count != count || areaCache.Version != version)
        {
            areaCache.Sources.Clear();
            foreach (var (id, monster) in area.Monsters)
            {
                if (!monster.Hostile || monster.Dead || monster.Life == 0
                    || monster.Mods.Effects[Stat.BaseChaosDamagePctOfMaximumLifeTakenPerMinute] <= 0) continue;
                if (EssenceDegenDefinition is { } essence && HasMod(monster.Mods, essence.Mod))
                    areaCache.Sources.Add(new(id, monster, essence));
                if (SpeciesDegenDefinition is { } innate && monster.Mods.SpeciesApplied
                    && monster.Variety?.ActiveSpeciesModsOrEmpty.Contains(innate.ModRow) == true)
                    areaCache.Sources.Add(new(id, monster, innate));
            }
            areaCache.Count = count;
            areaCache.Version = version;
        }
        if (areaCache.Sources.Count == 0 && state.Sources.Count == 0) return;
        state.Sources.Clear();
        state.Sources.AddRange(areaCache.Sources);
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
        if (source is null) { state.Taking = false; state.Carry = state.TakenCarry = 0; return 0; }
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        if (player.Immune || chaosImmune || Get(Stat.BaseCannotBeDamaged) != 0)
        { state.Taking = false; state.Carry = state.TakenCarry = 0; return 0; }
        if (until <= from) return 0;
        if (!state.Taking) { state.Started = from; state.Taking = true; }
        double lethe = Get(Stat.KeystoneLetheShade) != 0 && until - Math.Max(otherDotStart, state.Started) < 1 ? .5 : 1;
        double raw = player.PlayerMaxLife * source.Aura.ChaosLifePerMinute / 6000d;
        double amount = raw * Math.Max(0, until - from)
            * DamageModel.Mitigate(1d, Resistance(player, DamageType.Chaos) + Get(Stat.AdditionalChaosResistanceAgainstDamageOverTimePct), MaxResistance(player, DamageType.Chaos))
            * PlayerAilmentDamageTakenFactor(player, until, 0) * lethe + state.Carry;
        int damage = (int)Math.Min(int.MaxValue, Math.Floor(amount));
        state.Carry = amount - damage;
        damage = PlayerTakenOverTime(player, damage, Get, ref state.TakenCarry,
            IncomingResourceDefences.LessTakenPct(player.Pools, Get), typedIncreasedPct: Get(Stat.ChaosDamageTakenPlusPct),
            finalTakenPct: Get(IncomingResourceDefences.UnhingedSaneDamageFinal));
        return DamagePlayerChaosOverTime(player, damage, until, playerStats);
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
                || g.Definition.Kind is "Agony" or "SkitterCold" or "SkitterLightning") continue;
            if (EssenceAuraAt(player, state, m.Walk.Position(now), now) is not { } source)
            { state.MinionCarry.Remove(g.Id); continue; }
            double raw = m.MaxLife * source.Aura.ChaosLifePerMinute / 6000d;
            double amount = raw * MonsterDotTaken(m, DamageType.Chaos, now)
                * seconds + state.MinionCarry.GetValueOrDefault(g.Id);
            int damage = (int)Math.Min(int.MaxValue, Math.Floor(amount));
            state.MinionCarry[g.Id] = amount - damage;
            bool bypass = m.Effects[Stat.ChaosDamageDoesNotBypassEnergyShield] == 0
                && m.Effects[Stat.VirtualChaosDamageDoesNotBypassEnergyShield] == 0;
            int life = g.ShieldPool.Damage(damage, bypass, now);
            m.Life = (uint)Math.Max(0, (long)m.Life - life);
            if (life > 0) MinionHeldAtOneLife(player, g, now);
            if (damage > 0) player.Minions.OutputQueue.Add(new([], "Essence aura damages minion", g.Id, m, PlayerMinions.OutputKind.Life));
            if (m.Life == 0) GolemDieLocked(player, g, now);
        }
    }
}
