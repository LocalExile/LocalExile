using GameServer.Core.World;

public static partial class Game
{
    const ushort DraugurflameBuff = 2737, DraugurflameBurnBuff = 2720;
    const int DraugurflameRadius = 30;
    const double DraugurflameWindow = 8, DraugurflameIgniteShare = .15;

    sealed class DraugurflameState(GameArea area, int epoch)
    {
        public readonly GameArea Area = area;
        public readonly int Epoch = epoch;
        // A newer, stronger ignite always outlives and supersedes the older, weaker one.
        public readonly LinkedList<(double Until, double Damage)> Ignites = new();
        public int ShownDamagePerMinute = -1;
    }

    static readonly RuleTable<Player, DraugurflameState> Draugurflames = new();

    static void DraugurflameOnIgniteLocked(Player player, double now, double igniteDps,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        if (igniteDps <= 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || (playerStats ?? PlayerStatValues(player)).GetValueOrDefault(Stat.HasGhostFurnace) == 0) return;

        double until = now + DraugurflameWindow;
        if (Draugurflames.TryGetValue(player, out var current)
            && ReferenceEquals(current.Area, player.Area) && current.Epoch == player.ProjectileEpoch
            && current.Ignites.Last is { } last && last.Value.Until > now)
        {
            AddIgnite(current);
            Show(current, now);
            return;
        }

        var state = new DraugurflameState(player.Area, player.ProjectileEpoch);
        Draugurflames.AddOrUpdate(player, state);
        AddIgnite(state);
        Show(state, now);

        bool Running() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, state.Area) && player.ProjectileEpoch == state.Epoch
            && state.Ignites.Last is { } latest && latest.Value.Until > AreaTime(player);

        StartDamageAura(player, new DamageAura
        {
            Name = "Draugurflame",
            Radius = () => DraugurflameRadius,
            BuffRow = DraugurflameBurnBuff,
            FixedOutgoingDamage = true,
            AppliesBurning = true,
            IndependentCarry = [],
            Skill = 0,
            Marks = [],
            Running = Running,
            Valid = () =>
            {
                if (!Running()) return false;
                double time = AreaTime(player);
                int dpm = DamagePerMinute(Strongest(state, time));
                if (dpm != state.ShownDamagePerMinute)
                {
                    state.ShownDamagePerMinute = dpm;
                    state.Area.Buffs.Keep(player.Id, Presentation(player, state, time, dpm));
                }
                return true;
            },
            SourceCurrent = () => Running() && !InGracePeriod(player),
            Active = () => !InGracePeriod(player),
            Damage = seconds =>
            {
                double time = AreaTime(player);
                double dps = Strongest(state, time);
                return (new DamageOverTime(DamageType.Fire, dps, seconds), PlayerStatValues(player), default);
            },
            Stopped = () =>
            {
                if (Draugurflames.TryGetValue(player, out var active))
                {
                    if (ReferenceEquals(active, state)) Draugurflames.Remove(player);
                    else if (ReferenceEquals(active.Area, state.Area)) return;
                }
                state.Area.Buffs.Clear(player.Id, DraugurflameBuff, player.Id);
            },
        });

        void AddIgnite(DraugurflameState active)
        {
            while (active.Ignites.Last is { } last && last.Value.Damage <= igniteDps) active.Ignites.RemoveLast();
            active.Ignites.AddLast((until, igniteDps));
        }

        void Show(DraugurflameState active, double time)
        {
            int dpm = DamagePerMinute(Strongest(active, time));
            active.ShownDamagePerMinute = dpm;
            active.Area.Buffs.Set(player.Id, Presentation(player, active, time, dpm));
        }
    }

    static double Strongest(DraugurflameState state, double now)
    {
        while (state.Ignites.First is { } first && first.Value.Until <= now) state.Ignites.RemoveFirst();
        return (state.Ignites.First?.Value.Damage ?? 0) * DraugurflameIgniteShare;
    }

    static int DamagePerMinute(double dps) => (int)Math.Clamp(dps * 60, 0, int.MaxValue);

    static Buff Presentation(Player player, DraugurflameState state, double now, int damagePerMinute) =>
        BuffRows.Spec(DraugurflameBuff, player.Id, new Dictionary<uint, int>
        {
            [Stat.GhostFurnaceFireDamageToDealPerMinute] = damagePerMinute,
        }, (state.Ignites.Last?.Value.Until ?? now) - now);
}
