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
    internal bool FixedOutgoingDamage { get; init; }
    internal TotemState.Totem? Totem { get; init; }
    internal Action? Stopped { get; init; }
    /// <summary>The marks on the monsters inside: monster id → its buff id. The owner's end removes them.</summary>
    public required Dictionary<uint, ushort> Marks { get; init; }
    /// <summary>Whether the aura still runs (in the area's frame); once false the zone goes.</summary>
    public required Func<bool> Running { get; init; }
    /// <summary>In the area's frame, before a frame's damage: false skips it (the owner may retire the aura here).</summary>
    public Func<bool> Valid { get; init; } = () => true;
    /// <summary>Whether it deals damage this frame (the owner is alive, out of the grace period, ...).</summary>
    public Func<bool> Active { get; init; } = () => true;
    /// <summary>Whether its damage source is still present, without evaluating damage or rebuilding stats.</summary>
    public required Func<bool> SourceCurrent { get; init; }
    /// <summary>The damage over <paramref name="seconds"/> and the owner's stats it was made with, in the area's frame.</summary>
    public required Func<double, (DamageOverTime Damage, Dictionary<uint, int> Stats, KillLootSupport Loot)> Damage { get; init; }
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

    /// <summary>Starts a damage aura around the player: its zone in the area and its step every frame while it runs.</summary>
    static void StartDamageAura(Player player, DamageAura aura)
    {
        uint source = aura.Totem?.Id ?? player.Id;
        var zone = new Zone
        {
            Follows = new EntityId(source),
            At = aura.Totem?.At ?? default,
            Radius = aura.Radius,
            Reach = ReachesHostileMonsters(player),
            Entered = id =>
            {
                if (!aura.Running() || aura.Marks.ContainsKey(id.Value) || player.Area.Monsters.GetValueOrDefault(id.Value) is not { } m) return;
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
            a.Zones.Add(zone, CombatLifetime);
            var auras = AreaDamageAuras.GetOrCreateValue(a);
            auras.Add(aura);
            EveryFrameAsPlayer(player, aura.Running, player => StepDamageAura(player, aura, zone, FrameSeconds), stopped: () =>
            {
                a.Zones.Remove(zone);
                auras.Remove(aura);
                aura.Applications.Clear();
                aura.IndependentCarry?.Clear();
                if (aura.Totem is not null || aura.Stopped is not null)
                {
                    foreach (uint id in aura.Marks.Keys) a.Buffs.Clear(id, aura.BuffRow, source);
                    foreach (var (id, _) in aura.Left) a.Buffs.Clear(id, aura.BuffRow, source);
                    aura.Marks.Clear();
                    aura.Stopped?.Invoke();
                }
            });
        });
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
            if (aura.Totem is { } totem) zone.At = totem.At;
            entered = [.. aura.Entered];
            aura.Entered.Clear();
            if (aura.Active() && zone.Inside.Count > 0)
            {
                double now = ProjectileWorldTime(player);
                var (damageOverTime, stats, loot) = aura.Damage(seconds);
                aura.Loot = loot;
                var origin = aura.Sees is null ? default : player.Walk.Position(AreaTime(player));
                foreach (var id in zone.Inside)
                {
                    if (damageOverTime.DamagePerSecond <= 0 || !aura.Marks.ContainsKey(id.Value)
                        || player.Area.Monsters.GetValueOrDefault(id.Value) is not { Dead: false, Life: > 0 } m
                        || aura.Sees is { } sees && !sees(origin, m.Walk.Position(AreaTime(player))))
                    {
                        aura.Applications.Remove(id.Value);
                        aura.IndependentCarry?.Remove(id.Value);
                        continue;
                    }
                    aura.Applications.TryAdd(id.Value, now);
                    double dealt = damageOverTime.DamagePerSecond * RavenousDealtFactor(player, m);
                    var (damage, carry) = MonsterBurn(m, damageOverTime with { DamagePerSecond = dealt }, seconds, now,
                        aura.IndependentCarry?.GetValueOrDefault(id.Value) ?? m.Burn);
                    if (aura.IndependentCarry is { } independent) independent[id.Value] = carry;
                    else m.Burn = carry;
                    if (damage == 0) continue;
                    int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, m, damage, chaos: damageOverTime.Type == DamageType.Chaos, AreaTime(player));
                    bool stageStarts = false;
                    if (lifeDamage > 0) (m.Life, stageStarts) = TakeOwnerDamageLocked(player, m, lifeDamage);
                    m.Aggro = m.Life > 0;
                    if (m.Life == 0)
                    {
                        RecordDegenLoot(player.Area, m, now);
                        aura.Applications.Remove(id.Value);
                        m.Dead = true;
                        CleanupDeadMonsterLocked(player.Area, id.Value, m);
                        CollectVaalSoulAtDeathLocked(player, m);
                        ShockOnKillLocked(player, m, stats, now);
                        aura.IndependentCarry?.Remove(id.Value);
                        if (aura.Marks.Remove(id.Value, out ushort b) && aura.ShowBuff) aura.Left.Add((id.Value, b));
                        TriggerElementalRelicLocked(player, m, hit: false, killed: true);   // damage over time is no hit
                    }
                    hits.Add((id.Value, m, m.Life, damage));
                    if (stageStarts) CommitBossStage(player, id.Value, m, now);
                }
            }
            else
            {
                aura.Applications.Clear();
                aura.IndependentCarry?.Clear();
            }
            left = [.. aura.Left];
            if (aura.Totem is { } buffTotem)
            {
                PublishTotemAuraMarks(player.Area, aura, buffTotem.Id, entered, left);
                entered.Clear();
                left.Clear();
            }
            aura.Left.Clear();
        }
        if (aura.ShowBuff)
        {
            ushort row = aura.BuffRow;
            foreach (var (id, m, buff) in entered)
                if (aura.Running() && player.Area.Monsters.GetValueOrDefault(id) is { } current && ReferenceEquals(current, m)
                    && !current.Dead && current.Life > 0 && aura.Marks.TryGetValue(id, out ushort currentBuff) && currentBuff == buff)
                    player.Area.Buffs.Set(id, new(row, player.Id, aura.Skill, Visual: aura.Visual));
            foreach (var (id, _) in left) player.Area.Buffs.Clear(id, row, player.Id);
        }
        foreach (var (id, m, life, damage) in hits)
        {
            if (life == 0)
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) burnt to death by {aura.Name}" : null);
            if (life == 0) await MonsterKilled(player, id, m, byMinion: aura.Totem is not null, byHit: false);
        }

        // Fixed damage belongs to the totem. Player auras inherit the owner's outgoing modifiers.
        double RavenousDealtFactor(Player owner, SpawnedMonster target) =>
            aura.FixedOutgoingDamage ? 1 : Game.RavenousDealtFactor(owner, target);

        void ShockOnKillLocked(Player owner, SpawnedMonster target, IReadOnlyDictionary<uint, int> stats, double now)
        {
            if (aura.Totem is null) Game.ShockOnKillLocked(owner, target, stats, now);
        }

        void TriggerElementalRelicLocked(Player owner, SpawnedMonster target, bool hit, bool killed)
        {
            if (aura.Totem is null) Game.TriggerElementalRelicLocked(owner, target, hit, killed);
            else TotemKillLocked(target, target.Life);
        }
    }

    static void PublishTotemAuraMarks(GameArea area, DamageAura aura, uint source,
        List<(uint Id, SpawnedMonster M, ushort Buff)> entered, List<(uint Id, ushort Buff)> left)
    {
        if (!aura.ShowBuff) return;
        foreach (var (id, m, buff) in entered)
            if (aura.Running() && area.Monsters.GetValueOrDefault(id) is { } current && ReferenceEquals(current, m)
                && !current.Dead && current.Life > 0 && aura.Marks.TryGetValue(id, out ushort currentBuff) && currentBuff == buff)
                area.Buffs.Set(id, new(aura.BuffRow, source, aura.Skill, Visual: aura.Visual));
        foreach (var (id, _) in left) area.Buffs.Clear(id, aura.BuffRow, source);
    }
}
