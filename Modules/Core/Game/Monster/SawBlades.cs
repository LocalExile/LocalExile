using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>A patch of blood a sawblade left on the ground: its art object, centre, radius, end time and the physical
/// damage per second it deals to whoever stands in it.</summary>
public sealed record BladeGround(uint Art, int X, int Y, double Radius, double Until, double PhysicalPerSecond);

/// <summary>The flight of a MoveDaemon sawblade (Ultimatum rank 4, Nightmare "Bloodstained Sawblades"): the order that
/// sends it past its target, the swept hit with Corrupted Blood, and the blood ground it leaves. The caller owns the
/// blade's state, its list of blood patches and who it may hurt; the numbers come from the blade variety's skills
/// (GE index 0 the geometry spell, index 1 the blood ground).</summary>
public static class SawBlades
{
    public const double Speed = 40, StepSeconds = .5, PatchSpacing = 7;
    const int MaxPatches = 256;

    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>The reach of the blade's first skill (geometry row field, checked against the native art).</summary>
    public static double Radius(Player p, MonsterCatalog.Variety variety, byte level)
    {
        int effect = variety.GrantedEffects![0];
        int behaviour = ClientTables.Table("GrantedEffects")[effect].Int("SkillID");
        var geometry = ClientTables.Table("GeometryAttack").FirstOrDefault(r => r.Int("Id") == behaviour);
        var stats = GolemData.Skill(SkillsFor(p), effect, level).Stats;
        return SkillArea.Radius(Math.Max(1, geometry.IntOrNull("__col6") ?? 16), stats.GetValueOrDefault, true);
    }

    /// <summary>The monster attack of the variety's first skill, at the area level.</summary>
    public static MonsterAttack Attack(Player p, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        int effect = variety.GrantedEffects![0];
        var stats = GolemData.Skill(SkillsFor(p), effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        return BossKits.AttackFor(p, variety, level, effect, skill) with
        { NoContact = false, Effect = effect, Ailments = IncomingAilmentSettings(Get) };
    }

    // The blade's attack and reach by level and skill, for the skill catalog they were worked out from: a sweep asks every
    // half second per blade, and both read client tables (a linear GeometryAttack scan among them).
    sealed class Shapes
    {
        public readonly Dictionary<(byte Level, ushort Skill), (SkillCatalog Catalog, MonsterAttack Attack, double Radius)> ByLevel = [];
    }
    static readonly RuleTable<MonsterCatalog.Variety, Shapes> Cache = new();

    static (MonsterAttack Attack, double Radius) Shape(Player p, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        var catalog = SkillsFor(p);
        var shapes = Cache.GetValue(variety, _ => new());
        lock (shapes)
            if (shapes.ByLevel.TryGetValue((level, skill), out var known) && ReferenceEquals(known.Catalog, catalog))
                return (known.Attack, known.Radius);
        var attack = Attack(p, variety, level, skill);
        double radius = Radius(p, variety, level);
        lock (shapes) shapes.ByLevel[(level, skill)] = (catalog, attack, radius);
        return (attack, radius);
    }

    /// <summary>Starts the blade: fast, from <paramref name="here"/> to three times as far past <paramref name="aim"/>.</summary>
    public static Task Launch(Player p, uint id, SpawnedMonster body, (int X, int Y) here, (int X, int Y) aim, double now, string log)
    {
        body.Walk.SetSpeed(Speed, now);
        var far = p.Layout.Near((aim.X + (aim.X - here.X) * 3, aim.Y + (aim.Y - here.Y) * 3));
        body.Walk.Order(far.X, far.Y, now);
        return SendWorldRecord(p, id, InstanceProtocol.ActionStarted(id, here.X, here.Y, far.X, far.Y,
            0x2909, body.NextSequence(), p.MonsterOrderFlags), log);
    }

    /// <summary>One swept hit along the blade's last step on every target, with one stack of Corrupted Blood lasting 5 s
    /// at <paramref name="bloodPerStack"/> percent of the average hit per minute. Returns where the swept step began.</summary>
    public static Task<(int X, int Y)> Sweep(Player p, uint id, SpawnedMonster body, MonsterCatalog.Variety variety, byte level,
        int bloodPerStack, bool started, (int X, int Y) here, double now, IEnumerable<Player> targets, Func<bool> current) =>
        Sweep(p, id, body, variety, level, bloodPerStack, started, here, now, targets, current, 1);

    // The cache is shared across areas. Only the current sweep carries the encounter's multiplier.
    public static async Task<(int X, int Y)> Sweep(Player p, uint id, SpawnedMonster body, MonsterCatalog.Variety variety, byte level,
        int bloodPerStack, bool started, (int X, int Y) here, double now, IEnumerable<Player> targets, Func<bool> current, double damageFactor)
    {
        var (blade, radius) = Shape(p, variety, level, body.Kit[0].Attack.SkillId);
        var attack = blade with
        {
            CorruptedBlood = new(1, 5, 0, bloodPerStack),
            Damage = damageFactor == 1 ? blade.Damage : blade.Damage.Scale(damageFactor),
        };
        var previous = started ? body.Walk.Position(Math.Max(0, now - StepSeconds)) : here;
        bool Swept((int X, int Y) at)
        {
            double dx = here.X - previous.X, dy = here.Y - previous.Y;
            double length = dx * dx + dy * dy;
            double t = length > 0 ? Math.Clamp(((at.X - previous.X) * dx + (at.Y - previous.Y) * dy) / length, 0, 1) : 0;
            double x = at.X - previous.X - t * dx, y = at.Y - previous.Y - t * dy;
            return x * x + y * y <= radius * radius;
        }
        foreach (var peer in targets) await ArenaHazards.Hit(peer, id, body, attack, Swept, current);
        return previous;
    }

    /// <summary>Blood ground along the step from the blade's last position to <paramref name="here"/>, one patch about every
    /// <see cref="PatchSpacing"/> units. <paramref name="created"/> hears of each patch once it exists;
    /// a false <paramref name="still"/> (the caller was unloaded) ends the trail.</summary>
    // Original ten-argument overload: keep this exact CLR signature for already compiled callers.
    public static Task Trail(Player p, SpawnedMonster blade, byte level, List<BladeGround> grounds,
        (int X, int Y) previous, (int X, int Y) here, double now, string log,
        Action<BladeGround>? created = null, Func<bool>? still = null) =>
        Trail(p, blade, level, grounds, previous, here, now, log, created, still, null);

    public static async Task Trail(Player p, SpawnedMonster blade, byte level, List<BladeGround> grounds,
        (int X, int Y) previous, (int X, int Y) here, double now, string log, Action<BladeGround>? created,
        Func<bool>? still, object? sync)
    {
        int patches = Math.Max(1, (int)Math.Ceiling(Distance(previous, here) / PatchSpacing));
        for (int n = 1; n <= patches; n++)
            if (!await LeaveBlood(p, blade, level, grounds,
                ((int)(previous.X + (here.X - previous.X) * n / (double)patches),
                 (int)(previous.Y + (here.Y - previous.Y) * n / (double)patches)), now, log, created, still, sync)) return;
    }

    static async Task<bool> LeaveBlood(Player p, SpawnedMonster source, byte level, List<BladeGround> grounds, (int X, int Y) at, double now,
        string log, Action<BladeGround>? created, Func<bool>? still, object? sync)
    {
        if (still is not null && !still()) return false;
        if (GroundKindOf("Blood") is not { } kind) return true;
        bool full;
        if (sync is null) full = grounds.Count >= MaxPatches;
        else lock (sync) full = grounds.Count >= MaxPatches;
        if (full) return true;
        var native = GolemData.Skill(SkillsFor(p), source.Variety!.GrantedEffects![1], level).Stats;
        double radius = SkillArea.Radius((int)Math.Ceiling(kind.ArtCells), native.GetValueOrDefault, true);
        double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        uint art = p.TakeObjectId();
        if (!await SendWorldCreate(p, art, () => InstanceEntities.CreateObject(art, InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath),
            new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds)
                { Team = 1, Scale = (float)(radius / Math.Max(.1, kind.ArtCells)) }.Blob()), log,
            still: still, afterCreation: () => [InstanceProtocol.EnterWakeZone(art)]) || still is not null && !still()) return false;
        var ground = new BladeGround(art, at.X, at.Y, radius, now + seconds,
            native.GetValueOrDefault(Stat.BasePhysicalDamageToDealPerMinute) / 60d);
        if (sync is null) grounds.Add(ground);
        else lock (sync) grounds.Add(ground);
        created?.Invoke(ground);
        return true;
    }

    /// <summary>The strongest blood damage per second at a position (0 outside all patches).</summary>
    public static double BloodAt(IReadOnlyList<BladeGround> grounds, (int X, int Y) position)
    {
        double best = 0;
        for (int i = 0; i < grounds.Count; i++)
            if (Distance(position, (grounds[i].X, grounds[i].Y)) <= grounds[i].Radius && grounds[i].PhysicalPerSecond > best)
                best = grounds[i].PhysicalPerSecond;
        return best;
    }
}
