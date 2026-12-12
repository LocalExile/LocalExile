using GameServer.Core;
using static Game;

/// <summary>The Labyrinth hazard pop-up totems of the Nightmare mod <c>map_contains_x_labyrinth_hazards</c> (spawned by
/// <see cref="MapStatMonsters"/>): 4781 Endless Pain, 4782 Endless Hazard, 4786 Unending Lethargy. Client data (client.db):
/// MonsterVarieties 4781/4782/4786 carry GrantedEffects 5531 ReviveAfterDuration (cast on death 100%,
/// <c>base_skill_effect_duration</c> 6000, no limit on the number of revivals) plus 5961 AuraIncreasedDamageTaken, 4181
/// (summons the movement-skill daemon, variety 3061 with GE 5962) and 1162 PopupTrapTemporalChains.
/// <list type="bullet">
/// <item>The auras on players are <c>MonsterAuras</c>' sweep: 4786 as the Temporal Chains totem (GE 1162: -40% action speed,
/// -25% buff time, radius +56% of 22), 4781 as a held damage-taken debuff (GE 5961: +50% damage taken, aura area +10% of the base
/// aura radius 40).</item>
/// <item>Revive: each totem is kept in a per-area list; the area tick (monster runner, <see cref="GameEvents.AreaTick"/>) sees a dead one,
/// waits 6 s and creates a fresh one at the same cell, at full life. No detached task: a module unload empties the table.
/// A totem gives no rewards (ESTIMATED, a server choice: the client data only has mod 4231, no flask charges) and is out of the remaining count (<see cref="SpawnedMonster.ExcludedFromRemaining"/>).</item>
/// <item>4782's daemon is not a monster object here: its aura (GE 5962: 20% of life and 12% of energy shield as damage on using a
/// movement skill, aura area -64%, so radius 40 x 0.6 = 24) is the totem's own, alive-only. <see cref="MovementDamage"/> is read on
/// the movement-skill hook and the total goes through the player's self-hit path.</item>
/// </list>
/// ESTIMATED: that the "% of life" is of maximum life, the damage type (physical), the daemon following its totem's life, and the
/// pop-up's own rise animation (the totem is created risen).</summary>
public static class MapLabyrinthTotems
{
    public const int EndlessPain = 4781, EndlessHazard = 4782, UnendingLethargy = 4786;
    /// <summary>GE 5962 AuraDamageTakenOnMovementSkillUse.</summary>
    public const int MovementEffect = 5962;
    /// <summary>GE 5531's base_skill_effect_duration (6000 ms).</summary>
    const double ReviveDelay = 6;
    const double TickEvery = .25;

    // The shield variants have the same aura and revival skill plus PopUpTotemProximityShield (7565).
    public static int? BaseRow(int? row) => row switch
    {
        4793 => EndlessPain,
        4794 => EndlessHazard,
        4798 => UnendingLethargy,
        _ => row,
    };

    public static bool IsTotem(int row) => BaseRow(row) is EndlessPain or EndlessHazard or UnendingLethargy;

    sealed class Entry(uint id, SpawnedMonster monster, MonsterCatalog.Variety variety, (int X, int Y) at)
    {
        public readonly uint Id = id;
        public readonly SpawnedMonster Monster = monster;
        public readonly MonsterCatalog.Variety Variety = variety;
        public readonly (int X, int Y) At = at;
        public double ReviveAt = double.NaN;
        public int LifePct, EnergyShieldPct, Radius;
    }

    sealed class AreaTotems
    {
        public readonly List<Entry> Entries = [];
        public double Next;
        public bool Movement;
    }

    sealed class Radius(int value) { public readonly int Value = value; }

    static readonly RuleTable<GameArea, AreaTotems> Areas = new();
    static readonly RuleTable<IReadOnlyDictionary<uint, int>, Radius> Radii = new();

    /// <summary>An aura skill's radius in cells from its stats: the base aura radius 40, its <c>base_aura_area_of_effect_+%</c> as the base
    /// increased area (as <see cref="global::AuraRadius"/> does for a player's aura). Cached per stat set.</summary>
    public static int AuraRadius(IReadOnlyDictionary<uint, int> stats) =>
        Radii.GetValue(stats, static s => new(SkillArea.Radius(AuraCatalog.BaseRadius,
            k => k == SkillArea.BaseIncreased ? s.GetValueOrDefault(Stat.BaseAuraAreaOfEffectPlusPct) : s.GetValueOrDefault(k),
            spell: false))).Value;

    /// <summary>A pop-up totem was created (any path: the population, a held-back one coming near, a revival): no rewards, out of the
    /// remaining count, kept for its revival. <paramref name="daemon"/> is GE 5962's stats for 4782.</summary>
    public static void Register(GameArea area, uint id, SpawnedMonster monster, MonsterCatalog.Variety variety, IReadOnlyDictionary<uint, int>? daemon)
    {
        monster.NoRewards = true;
        monster.ExcludedFromRemaining = true;
        // Daemon 2950 grants GE 2838 with infinite_skill_effect_duration, tied to this living source.
        if (BaseRow(variety.Row) != variety.Row)
            StartMonsterCastProximityShieldLocked(area, id, monster, area.Time, double.PositiveInfinity);
        var entry = new Entry(id, monster, variety, monster.Walk.Position(area.Time));
        if (daemon is not null)
        {
            entry.LifePct = daemon.GetValueOrDefault(Stat.PctOfLifeToDealAsDamageOnUsingAMovementSkill);
            entry.EnergyShieldPct = daemon.GetValueOrDefault(Stat.PctOfEnergyShieldToDealAsDamageOnUsingAMovementSkill);
            entry.Radius = AuraRadius(daemon);
        }
        var state = Areas.GetValue(area, _ => new());
        lock (state.Entries)
        {
            state.Entries.Add(entry);
            state.Movement |= entry.Radius > 0;
        }
    }

    public static Func<Player, double, Task>? ForArea(Player player) =>
        MapModsOf(player)?.Get(Stat.MapContainsXLabyrinthHazards) > 0 ? Tick : null;

    /// <summary>The damage a movement skill used at <paramref name="at"/> costs the player in the aura of a living Endless Hazard
    /// totem: its share of maximum life and of maximum energy shield (GE 5962). Zero where the area has none.</summary>
    internal static int MovementDamage(Player player, double at)
    {
        if (!Areas.TryGetValue(player.Area, out var state) || !state.Movement) return 0;
        var here = player.Walk.Position(at);
        long total = 0;
        lock (state.Entries)
            foreach (var e in state.Entries)
            {
                if (e.Radius == 0 || e.Monster.Dead || e.Monster.Life == 0) continue;
                double dx = here.X - e.At.X, dy = here.Y - e.At.Y;
                if (dx * dx + dy * dy > (double)e.Radius * e.Radius) continue;
                total += (long)player.PlayerMaxLife * e.LifePct / 100 + (long)player.EnergyShield.Maximum * e.EnergyShieldPct / 100;
            }
        return (int)Math.Min(total, int.MaxValue);
    }

    static async Task Tick(Player player, double seconds)
    {
        var area = player.Area;
        if (!IsMonsterRunner(player) || player.Paused || player.Closed || player.LeavingArea) return;
        if (!Areas.TryGetValue(area, out var state)) state = Rebuild(player, area);
        double now = area.Time;
        if (now < state.Next) return;
        state.Next = now + TickEvery;
        List<Entry>? due = null;
        lock (state.Entries)
            for (int i = state.Entries.Count - 1; i >= 0; i--)
            {
                var e = state.Entries[i];
                if (!e.Monster.Dead && e.Monster.Life > 0) continue;
                if (double.IsNaN(e.ReviveAt)) e.ReviveAt = now + ReviveDelay;
                if (now < e.ReviveAt) continue;
                state.Entries.RemoveAt(i);
                (due ??= []).Add(e);
            }
        if (due is null) return;
        for (int i = 0; i < due.Count; i++)
        {
            var e = due[i];
            uint made = 0;
            if (CurrentGameWork && ReferenceEquals(player.Area, area))
            {
                // The dead body goes first (as an expired ambush body does), then a fresh totem takes its cell.
                if (area.Monsters.TryGetValue(e.Id, out var old) && ReferenceEquals(old, e.Monster))
                {
                    area.Monsters.Remove(e.Id);
                    player.Instance.World.MonsterOrigins.TryRemove(e.Id, out _);
                    area.MonstersVersion++;
                    await SendWorldRemoval(player, e.Id, "Labyrinth totem revives");
                }
                made = await SpawnMonster(player, e.Variety, e.Monster.Level, e.Monster.Rarity, e.At.X, e.At.Y, log: false, alone: false,
                    unrisen: false, placement: MonsterPlacement.Established);
            }
            if (made == 0)
            {
                // Not revived (the frame ended, or the spawn failed): this one and the rest wait for the next tick.
                lock (state.Entries) for (int j = i; j < due.Count; j++) state.Entries.Add(due[j]);
                return;
            }
            Console.WriteLine($"[map-content] labyrinth hazard: {e.Variety.Name} revived at ({e.At.X}, {e.At.Y})");
        }
    }

    // After a hot reload the table is new while the totems stand: take them up again from the area, once.
    static AreaTotems Rebuild(Player player, GameArea area)
    {
        var state = Areas.GetValue(area, _ => new());
        foreach (var (id, m) in area.Monsters.ToArray())
            if (m.Hostile && m.Variety is { } v && IsTotem(v.Row))
                Register(area, id, m, v, BaseRow(v.Row) == EndlessHazard ? NativeMonsterSkillStats(SkillsFor(player), MovementEffect, m.Level) : null);
        return state;
    }
}
