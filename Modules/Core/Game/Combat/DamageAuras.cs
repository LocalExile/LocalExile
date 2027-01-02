using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// A damage-over-time aura: a zone (AreaZones) around its owner that marks each hostile monster inside with a buff and
/// deals it damage over time by the elapsed game time, every frame. Righteous Fire is one; any burning or degenerating
/// radius around a player is another. The zone keeps who is inside (from the walkers' moves); the aura sends the marks
/// as they come and go and the damage of each frame.
/// </summary>
public sealed class DamageAura
{
    /// <summary>The aura's name in the log ("burnt to death by ...").</summary>
    public required string Name { get; init; }
    /// <summary>The radius in cells (it may change while the aura runs).</summary>
    public required Func<int> Radius { get; init; }
    /// <summary>The buff each monster inside wears: its row, the granting skill and the visual (null: the row's own).</summary>
    public required ushort BuffRow { get; init; }
    internal bool ShowBuff { get; init; } = true;
    public required ushort Skill { get; init; }
    public ushort? Visual { get; init; }
    public bool AppliesBurning { get; init; }
    internal TotemState.Totem? Totem { get; init; }
    internal bool FixedOutgoingDamage { get; init; }
    internal Action? Stopped { get; init; }
    public Player? RighteousFireOwner { get; init; }
    /// <summary>The marks on the monsters inside: monster id → its buff id. The owner's end removes them.</summary>
    public required Dictionary<uint, ushort> Marks { get; init; }
    internal Buff? Mark;
    /// <summary>Whether the aura still runs (in the area's frame); once false the zone goes.</summary>
    public required Func<bool> Running { get; init; }
    /// <summary>In the area's frame, before a frame's damage: false skips it (the owner may retire the aura here).</summary>
    public Func<bool> Valid { get; init; } = () => true;
    /// <summary>Whether it deals damage this frame (the owner is alive, out of the grace period, ...).</summary>
    public Func<bool> Active { get; init; } = () => true;
    /// <summary>Whether its damage source is still present, without evaluating damage or rebuilding stats.</summary>
    public required Func<bool> SourceCurrent { get; init; }
    /// <summary>The damage over <paramref name="seconds"/> and the owner's stats it was made with, in the area's frame.</summary>
    public required Func<double, (DamageOverTime Damage, IReadOnlyDictionary<uint, int> Stats, KillLootSupport Loot)> Damage { get; init; }
    /// <summary>Damage per second for a rival comparison; must not consume timed support changes.</summary>
    public Func<double, double>? CompareDps { get; init; }
    /// <summary>Line of sight from the owner to a monster (null: none checked): false means a wall blocks this frame's damage.</summary>
    public Func<(int X, int Y), (int X, int Y), bool>? Sees { get; init; }

    internal readonly List<(uint Id, SpawnedMonster M, ushort Buff)> Entered = [];
    internal readonly List<(uint Id, ushort Buff)> Left = [];
    internal readonly Dictionary<uint, double> Applications = [];
    internal Dictionary<uint, double>? IndependentCarry { get; init; }
    internal KillLootSupport Loot;
}

public static partial class Game
{
    internal static readonly RuleTable<GameArea, HashSet<DamageAura>> AreaDamageAuras = new();

    static bool DamageAuraBurning(GameArea area, SpawnedMonster monster, double now) =>
        AreaDamageAuras.TryGetValue(area, out var auras)
        && area.Monsters.TryGetValue(monster.ObjectId, out var current) && ReferenceEquals(monster, current)
        && auras.Any(aura => aura.AppliesBurning && aura.Applications.TryGetValue(monster.ObjectId, out double start)
            && start <= now && aura.SourceCurrent() && aura.Active());

    static DegenLootSource? EarliestDamageAuraLootAt(GameArea area, SpawnedMonster monster, double at)
    {
        if (!AreaDamageAuras.TryGetValue(area, out var auras)) return null;
        DegenLootSource? earliest = null;
        foreach (var aura in auras)
            if (aura.Applications.TryGetValue(monster.ObjectId, out double start) && start <= at && aura.SourceCurrent())
                earliest = DegenLootSource.Earliest(earliest, new(start, aura.Loot));
        return earliest;
    }

    // Only a live connection can bring these sources back. An absent entity may still
    // have components in the area, so use the player itself as the weak key.
    sealed class InterruptedBurns(Player.AreaRegistration owner)
    {
        public readonly Player.AreaRegistration Owner = owner;
        public readonly HashSet<DamageAura> Auras = [];
        public RighteousFireState? Barrels;
    }

    static readonly RuleTable<Player, InterruptedBurns> PausedBurns = new();

    static InterruptedBurns? InterruptedBurn(Player player, Player.AreaRegistration owner)
    {
        if (player.HasClient || player.Closed || player.LeavingArea || player.CanPublishToArea
            || owner.EntityOwner != player || !CurrentGameRules) return null;
        if (!PausedBurns.TryGetValue(player, out var burns) || burns.Owner != owner)
            PausedBurns.AddOrUpdate(player, burns = new(owner));
        return burns;
    }

    static void ResumeBurns(Player player, PlayerUpdatesState state)
    {
        if (!PausedBurns.TryGetValue(player, out var burns)) return;
        InArea(player, _ =>
        {
            if (!PlayerUpdatesCurrent(player, state) || !player.CanPublishToArea
                || !PausedBurns.TryGetValue(player, out var current) || current != burns
                || !PausedBurns.Remove(player) || burns.Owner != state.Entity) return;
            foreach (var aura in burns.Auras)
                if (aura.Running()) StartDamageAura(player, aura);
            if (burns.Barrels is { } rf && RighteousFireOwnerCurrentLocked(player, rf))
                StartRighteousFireBarrels(player, rf);
        }, state.Entity);
    }

    /// <summary>Starts a damage aura around the player: its zone in the area and its step every frame while it runs.</summary>
    static void StartDamageAura(Player player, DamageAura aura)
    {
        var owner = player.Registration.Entity;
        uint sourceId = aura.Totem?.Id ?? player.Id;
        var zone = new Zone
        {
            Follows = new EntityId(sourceId),
            At = aura.Totem?.At ?? default,
            Radius = aura.Radius,
            Reach = ReachesHostileMonsters(player),
            Entered = id =>
            {
                if (!aura.Running() || aura.Marks.ContainsKey(id.Value) || player.Area.Monsters.GetValueOrDefault(id.Value) is not { } m
                    || m.NonTargetable) return;
                if (aura.ShowBuff)
                {
                    ushort buff = player.NextBuff++;
                    aura.Marks[id.Value] = buff;
                    aura.Entered.Add((id.Value, m, buff));
                }
                else aura.Marks[id.Value] = 0;
            },
            Left = id =>
            {
                aura.Applications.Remove(id.Value);
                aura.IndependentCarry?.Remove(id.Value);
                if (aura.Marks.Remove(id.Value, out ushort buff) && aura.ShowBuff) aura.Left.Add((id.Value, buff));
            },
        };
        InArea(player, a =>
        {
            if (owner.EntityOwner != player || !CurrentGameRules) return;
            a.Zones.Add(zone, CombatLifetime);
            var auras = AreaDamageAuras.GetOrCreateValue(a);
            auras.Add(aura);
            EveryFrameAsPlayer(player, aura.Running, player => StepDamageAura(player, aura, zone, FrameSeconds), stopped: () =>
            {
                a.Zones.Remove(zone);
                auras.Remove(aura);
                aura.Applications.Clear();
                if (aura.Mark is { } mark)
                {
                    foreach (uint id in aura.Marks.Keys) a.Buffs.ClearIfCurrent(id, mark);
                    foreach (var (id, _) in aura.Left) a.Buffs.ClearIfCurrent(id, mark);
                }
                aura.Marks.Clear();
                aura.Left.Clear();
                aura.Entered.Clear();
                aura.IndependentCarry?.Clear();
                if (aura.Stopped is { } stopped) stopped();
                else InterruptedBurn(player, owner)?.Auras.Add(aura);
            });
        }, owner);
    }

    // A custom aura (such as a ring with an empty centre) supplies its own targets and fractional tick carry.
    internal static async Task ApplyPlayerAuraDot(Player player, uint id, SpawnedMonster monster, int damage, DamageType type)
    {
        bool killed;
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            if (player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0 || player.Paused
                || monster.Dead || monster.Life == 0 || monster.Invulnerable || monster.EntranceGrace || monster.NonTargetable
                || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), monster)
                || monster.Effects[Stat.BaseCannotBeDamaged] > 0 || MapPlayerRadiusBlocksDamage(player, monster, now)) return;
            ApplyPlayerAuraDotLocked(player, id, monster, damage, type, now);
            killed = monster.Life == 0;
            if (killed) TriggerElementalRelicLocked(player, monster, hit: false, killed: true);
        }
        if (!killed) return;
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
        await MonsterKilled(player, id, monster, byHit: false);
    }

    static void ApplyPlayerAuraDotLocked(Player player, uint id, SpawnedMonster monster, int damage, DamageType type, double now)
    {
        if (monster.NonTargetable) return;
        uint lifeBefore = monster.Life;
        uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, monster);
        int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, monster, damage, chaos: type == DamageType.Chaos, AreaTime(player));
        bool stageStarts = false;
        if (lifeDamage > 0)
            using (new FloorDamageScope(FloorDamageSource.Direct(player)))
                (monster.Life, stageStarts) = TakeOwnerDamageLocked(player, monster, lifeDamage);
        if (!monster.EntranceGrace && !monster.NonTargetable) monster.Aggro = monster.Life > 0;
        if (monster.Life == 0)
        {
            RecordDegenLoot(player.Area, monster, now);
            monster.Dead = true;
            CleanupDeadMonsterLocked(player.Area, id, monster);
            CollectVaalSoulAtDeathLocked(player, monster);
        }
        ReportMonsterDotLocked(player, id, monster, type, damage, lifeBefore, shieldBefore, now);
        if (stageStarts) CommitBossStage(player, id, monster, now);
    }

    // One frame of a damage aura: the marks that came and went, then the damage to the monsters inside.
    static async Task StepDamageAura(Player player,
        DamageAura aura, Zone zone, double seconds)
    {
        if (!CurrentGameWork) return;
        var hits = new List<(uint Id, SpawnedMonster M, uint Life, int Damage)>();
        List<(uint Id, SpawnedMonster M, ushort Buff)> entered;
        List<(uint Id, ushort Buff)> left;
        using (ProjectileMutation(player))
        {
            if (!CurrentGameWork || !aura.Valid()) return;
            entered = [.. aura.Entered];
            aura.Entered.Clear();
            if (aura.Active() && zone.Inside.Count > 0)
            {
                double now = ProjectileWorldTime(player);
                var (damageOverTime, stats, loot) = aura.Damage(seconds);
                aura.Loot = loot;
                var origin = aura.Sees is null ? default : aura.Totem?.At ?? player.Walk.Position(AreaTime(player));
                var rivalFires = aura.RighteousFireOwner is not null && AreaDamageAuras.TryGetValue(player.Area, out var auras)
                    ? auras.Where(other => !ReferenceEquals(aura, other) && other.RighteousFireOwner is not null
                            && other.Marks.Count > 0 && other.SourceCurrent() && other.Active())
                        .Select(other => (Aura: other, Dps: other.CompareDps is { } compare
                            ? compare(seconds) : other.Damage(seconds).Damage.DamagePerSecond)).ToArray()
                    : [];
                foreach (var id in zone.Inside)
                {
                    if (damageOverTime.DamagePerSecond <= 0 || !aura.Marks.ContainsKey(id.Value)
                        || player.Area.Monsters.GetValueOrDefault(id.Value) is not { Dead: false, Life: > 0, NonTargetable: false } m
                        || aura.Sees is { } sees && !sees(origin, m.Walk.Position(AreaTime(player))))
                    {
                        aura.Applications.Remove(id.Value);
                        aura.IndependentCarry?.Remove(id.Value);
                        continue;
                    }
                    double dealt = damageOverTime.DamagePerSecond * (aura.FixedOutgoingDamage ? 1 : RavenousDealtFactor(player, m));
                    if (rivalFires.Any(other =>
                    {
                        if (!other.Aura.Marks.ContainsKey(id.Value)) return false;
                        var owner = other.Aura.RighteousFireOwner!;
                        double rival = other.Dps * RavenousDealtFactor(owner, m);
                        return rival > dealt || rival == dealt && owner.Id < player.Id;
                    }))
                    {
                        aura.Applications.Remove(id.Value);
                        continue;
                    }
                    aura.Applications.TryAdd(id.Value, now);
                    var (damage, carry) = MonsterBurn(m, damageOverTime with { DamagePerSecond = dealt }, seconds, now,
                        aura.IndependentCarry?.GetValueOrDefault(id.Value) ?? m.Burn);
                    if (aura.IndependentCarry is { } independent) independent[id.Value] = carry;
                    else m.Burn = carry;
                    if (damage == 0) continue;
                    ApplyPlayerAuraDotLocked(player, id.Value, m, damage, damageOverTime.Type, now);
                    if (m.Life == 0)
                    {
                        aura.Applications.Remove(id.Value);
                        ShockOnKillLocked(player, m, stats, now);
                        aura.IndependentCarry?.Remove(id.Value);
                        if (aura.Marks.Remove(id.Value, out ushort b) && aura.ShowBuff) aura.Left.Add((id.Value, b));
                        TriggerElementalRelicLocked(player, m, hit: false, killed: true);   // damage over time is no hit
                    }
                    hits.Add((id.Value, m, m.Life, damage));
                }
            }
            else
            {
                aura.Applications.Clear();
                aura.IndependentCarry?.Clear();
            }
            left = [.. aura.Left];
            aura.Left.Clear();
        }
        if (aura.ShowBuff)
        {
            ushort row = aura.BuffRow;
            uint sourceId = aura.Totem?.Id ?? player.Id;
            // While a kill handler awaited, the same monster may have left and returned.
            // Clear old marks before applying the entries that still match this cast.
            if (aura.Mark is { } mark)
                foreach (var (id, _) in left) player.Area.Buffs.ClearIfCurrent(id, mark);
            foreach (var (id, m, buff) in entered)
                if (aura.Running() && player.Area.Monsters.GetValueOrDefault(id) is { } current && ReferenceEquals(current, m)
                    && !current.Dead && current.Life > 0 && !current.NonTargetable
                    && aura.Marks.TryGetValue(id, out ushort currentBuff) && currentBuff == buff)
                    player.Area.Buffs.Set(id, aura.Mark ??= new(row, sourceId, aura.Skill, Visual: aura.Visual));
        }
        foreach (var (id, m, life, damage) in hits)
        {
            if (life == 0)
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) burnt to death by {aura.Name}" : null);
            if (life == 0) await MonsterKilled(player, id, m, byHit: false);
        }
    }
}
