using GameServer.Core.World;

public static partial class Game
{
    const string VaalReaveEffect = "VaalReave";
    const ushort ReaveCounterRow = 222;
    const double ReaveIdleSeconds = 3;
    const double ReaveDecaySeconds = 1;
    const double ReaveHalfAngle = 67.5 * Math.PI / 180;
    static readonly double ReaveEdge = Math.Cos(ReaveHalfAngle);
    static readonly PlayerEffectTable<ReaveCounter> ReaveCounters = new();

    sealed class ReaveCounter(GameArea area)
    {
        public readonly GameArea Area = area;
        public int Stages;
        public AreaTimer? Timer;
        public Buff? Display;
    }

    readonly record struct ReaveArc((int X, int Y) Origin, double X, double Y, int Radius)
    {
        public bool Covers((int X, int Y) at, int size)
        {
            if (Radius == 0) return false;
            double x = at.X - Origin.X, y = at.Y - Origin.Y;
            double square = x * x + y * y;
            double reach = Radius + Math.Max(0, size);
            return square <= reach * reach && x * X + y * Y >= Math.Sqrt(square) * ReaveEdge;
        }
    }

    internal const int BoarBanditReaveEffect = 2671;
    static readonly RuleTable<SpawnedMonster, MonsterReaveCounter> MonsterReaveCounters = new();

    static int BoarReaveRepeats(SkillCatalog catalog, int level)
    {
        var stats = NativeMonsterSkillStats(catalog, BoarBanditReaveEffect, (byte)level);
        return NativeMonsterStat(stats, Stat.DisableAttackRepeats) != 0
            || NativeMonsterStat(stats, Stat.DisableSkillRepeats) != 0
            ? 0 : Math.Max(0, NativeMonsterStat(stats, Stat.SkillRepeatCount));
    }

    sealed class MonsterReaveCounter
    {
        public int Stages;
        public double LastHit;
    }

    static int MonsterReaveStages(SpawnedMonster monster, double now)
    {
        if (!MonsterReaveCounters.TryGetValue(monster, out var counter)) return 0;
        double decay = now - counter.LastHit - ReaveIdleSeconds;
        return decay < 0 ? counter.Stages
            : decay >= counter.Stages * ReaveDecaySeconds ? 0
            : Math.Max(0, counter.Stages - 1 - (int)(decay / ReaveDecaySeconds));
    }

    static void GainMonsterReaveStage(SpawnedMonster monster, double now, int stages, int cap)
    {
        var counter = MonsterReaveCounters.GetValue(monster, _ => new());
        counter.LastHit = now;
        counter.Stages = Math.Min(cap, stages + 1);
    }

    static bool IsReave(string? effect) => effect is "Reave" or "ReaveAltX" or "ReaveAltY" or VaalReaveEffect;

    public static int ReaveStages(Player player) => ReaveCounters.TryGetValue(player, out var counter)
        && ReferenceEquals(counter.Area, player.Area) && counter.Timer is { Cancelled: false } ? counter.Stages : 0;

    static ReaveArc ReaveArea((int X, int Y) from, (int X, int Y) to, int radius, int rotation, int repeat)
    {
        double x = (double)to.X - from.X, y = (double)to.Y - from.Y;
        if (x == 0 && y == 0)
            (x, y) = rotation == 0 ? (0, -1) : (1, 0);
        double length = Math.Sqrt(x * x + y * y);
        x /= length;
        y /= length;
        if (rotation != 0)
        {
            // Vaal Reave rotates a 30-cell aim vector before each contact (3.29.3c FUN_141bd91e0).
            x = (int)(x * 30);
            y = (int)(y * 30);
            double angle = repeat * rotation * Math.PI / 180;
            var (sin, cos) = Math.SinCos(angle);
            (x, y) = ((int)(x * cos - y * sin), (int)(x * sin + y * cos));
            length = Math.Sqrt(x * x + y * y);
            x /= length;
            y /= length;
        }
        var origin = (from.X - (int)(x * LivingCollision.PlayerSize), from.Y - (int)(y * LivingCollision.PlayerSize));
        return new(origin, x, y, radius);
    }

    static int ReaveCap(Func<uint, int> get) => (int)Math.Clamp(4L + get(Stat.ReaveAdditionalMaxStacks), 1L, short.MaxValue);

    static void GainReaveStage(Player player, Func<uint, int> get) => UpdateReaveStages(player, ReaveCap(get));

    static void StartVaalReave(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int cap = ReaveCap(Get);
        int start = Math.Min(cap, Get(Stat.ReaveAdditionalStartingStacks));
        if (start > 0) UpdateReaveStages(player, cap, start);
    }

    static void UpdateReaveStages(Player player, int cap, int minimum = 0)
    {
        var owner = player.Registration.Entity;
        InArea(player, area =>
        {
            if (!CurrentGameWork || player.Registration.Entity != owner || !player.CanPublishToArea || player.PlayerLife == 0) return;
            var counter = ReaveCounters.GetValue(player, _ => new(area));
            if (!ReferenceEquals(counter.Area, area) || counter.Timer is { Cancelled: true })
            {
                ClearReaveStages(player);
                ReaveCounters.AddOrUpdate(player, counter = new(area));
            }
            if (minimum > 0) counter.Stages = Math.Max(counter.Stages, minimum);
            else if (counter.Stages < cap) counter.Stages++;
            if (counter.Timer is { } timer)
                timer.EndFrame = area.Frame + Frames(ReaveIdleSeconds);
            else
                counter.Timer = Schedule(ReaveIdleSeconds);
            PresentReave(player);

            long Frames(double seconds) => (long)Math.Ceiling(seconds / FrameSeconds);
            AreaTimer Schedule(double seconds) =>
                area.AddPlayerTimer(owner, new AreaTimer
                {
                    EndFrame = area.Frame + Frames(seconds), OnEnd = Decay,
                    Owner = new EntityId(player.Id), Source = CombatLifetime,
                });
            void Decay(AreaTimer timer)
            {
                if (player.Registration.Entity != owner || counter.Timer != timer) return;
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                    || --counter.Stages == 0)
                {
                    ClearReaveStages(player);
                    return;
                }
                counter.Timer = Schedule(ReaveDecaySeconds);
                PresentReave(player);
            }
        });
    }

    static void PresentReave(Player player)
    {
        if (!ReaveCounters.TryGetValue(player, out var counter) || counter.Area != player.Area
            || counter.Timer is not { Cancelled: false } || counter.Stages <= 0) return;
        var buffs = counter.Area.Buffs;
        var display = new Buff(ReaveCounterRow, player.Id, Stacks: (ushort)counter.Stages);
        // The last published instance may still be visible while the player is off the roster.
        if (counter.Display is not { } previous || !buffs.TryReplaceIfCurrent(player.Id, previous, display))
            buffs.SetForEntity(player, display);
        counter.Display = display;
    }

    internal static void ClearReaveStages(Player player)
    {
        if (!ReaveCounters.TryGetValue(player, out var counter)) return;
        counter.Timer?.Cancel();
        if (counter.Display is { } display) counter.Area.Buffs.ClearIfCurrent(player.Id, display);
        ReaveCounters.Remove(player);
    }

    internal static void ClearReaveCounters()
    {
        foreach (var (player, _) in ReaveCounters) ClearReaveStages(player);
    }

    static SupportedGem ReaveConversion(Player player, SupportedGem gem, int conversion)
    {
        uint key = AreaRng(player).Next(3) switch
        {
            0 => Stat.SkillPhysicalDamagePctToConvertToFire,
            1 => Stat.SkillPhysicalDamagePctToConvertToCold,
            _ => Stat.SkillPhysicalDamagePctToConvertToLightning
        };
        return gem with { Stats = new Dictionary<uint, int>(gem.Stats)
        {
            [key] = ActorScale.Saturate((long)gem.Stats.GetValueOrDefault(key) + conversion),
        } };
    }
}
