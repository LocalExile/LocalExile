public static partial class Game
{
    const string ConduitOfTheHeavens = "LightningConduitAltX";
    const MonsterElementalAilments.Kind ConduitShock = MonsterElementalAilments.Kind.Shock;

    static bool ConsumesConduitShock(string? effect) => effect is "LightningConduit" or "LightningConduitAltY";

    static bool IsLightningConduit(string? effect) => effect == ConduitOfTheHeavens || ConsumesConduitShock(effect);

    // ShockEnergyRelease's action hit callback assumes its local target list has already been built. The
    // server's hit can arrive before that list exists, so present the hit without an owning action sequence.
    static ushort ConduitFeedbackSequence(string? effect, ushort sequence) =>
        IsLightningConduit(effect) ? ushort.MaxValue : sequence;

    static double ConduitHitMore(double shock, int morePerFive) =>
        Math.Max(0, 1 + Math.Floor(shock / 5) * morePerFive / 100d);

    static bool ConduitTarget(Player player, uint id, SpawnedMonster monster) =>
        monster is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, Invulnerable: false, Asleep: false, WorldHidden: false }
        && !MonsterAsleep(player, id) && !ArenaHazards.Untargetable(player, monster);

    static HashSet<uint> HeavensTargets(Player player, (int X, int Y) centre, double radius, int limit, double now) =>
        player.Area.MonstersNear(centre, radius)
            .Where(p => ConduitTarget(player, p.Key, p.Value))
            .Select(p => (Id: p.Key, Distance: Dist(p.Value.Walk.Position(now), centre)))
            .Where(p => p.Distance <= radius).OrderBy(p => p.Distance).ThenBy(p => p.Id)
            .Take(limit).Select(p => p.Id).ToHashSet();

    // The action can end between two area frames. Retain only the watched action's transition,
    // so the next action (or a second cancellation) cannot change a historical Shock query.
    sealed class WatchedAction(int action)
    {
        public readonly int Action = action;
        public double Until = double.PositiveInfinity;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, WatchedAction> ConduitActions = new();

    static readonly RuleTable<TotemState.Totem, WatchedAction> ConduitTotemActions = new();

    public static int BumpPlayerAction(Player player)
    {
        int action = Interlocked.Increment(ref player.ActionCount);
        if (ConduitActions.TryGetValue(player, out var watched) && watched.Action != action
            && double.IsPositiveInfinity(Volatile.Read(ref watched.Until)))
            Interlocked.CompareExchange(ref watched.Until, AreaTime(player), double.PositiveInfinity);
        return action;
    }

    public static void NotifyConduitTargetChanged(SpawnedMonster monster, double at) =>
        monster.Ailments.EndExpiryHolds(ConduitShock, at);

    sealed class ConduitCast(Player player, (int X, int Y) centre, int radius, Func<bool> current,
        int? expectedAction = null) : IDisposable
    {
        readonly GameArea area = player.Area;
        readonly object? lifetime = CombatLifetime;
        readonly int epoch = player.ProjectileEpoch;
        readonly Dictionary<uint, MonsterElementalAilments> recipients = [];
        WatchedAction? watched;
        TotemState.Totem? castingTotem;
        Zone? zone;
        double disposedAt = double.PositiveInfinity;
        double lastValidAt = double.NegativeInfinity;

        public void WatchTotem(TotemState.Totem totem)
        {
            castingTotem = totem;
            if (!ConduitTotemActions.TryGetValue(totem, out watched) || watched.Action != totem.CastInterruption)
                ConduitTotemActions.AddOrUpdate(totem, watched = new(totem.CastInterruption));
        }

        double Deadline()
        {
            double end = Volatile.Read(ref disposedAt);
            if (watched is not null) end = Math.Min(end, Volatile.Read(ref watched.Until));
            if (castingTotem is { } totem)
            {
                if (totem.DiedAt is double death) end = Math.Min(end, death);
                if (totem.Until <= AreaTime(player)) end = Math.Min(end, totem.Until);
            }
            if (player.PlayerLife == 0 && player.LastLifeEndedAt is double died) end = Math.Min(end, died);
            return end;
        }

        bool Current() => double.IsPositiveInfinity(Deadline()) && ReferenceEquals(lifetime, CombatLifetime)
            && ReferenceEquals(player.Area, area) && player.ProjectileActive(epoch) && player.PlayerLife > 0 && current();

        void Enter(uint id, SpawnedMonster monster, double now)
        {
            if (!Current() || !recipients.TryAdd(id, monster.Ailments)) return;
            double targetEnd = double.PositiveInfinity;
            monster.Ailments.HoldExpiry(this, ConduitShock, now, at =>
            {
                double stop = Deadline();
                if (monster.Life == 0 && monster.LastLifeEndedAt is double died) stop = Math.Min(stop, died);
                if (at >= stop) return false;
                // A timestamped transition describes the next action, not its predecessor. Remember
                // an observed loss of eligibility too, in case a mod changed the target between zone updates.
                if (!double.IsFinite(stop))
                {
                    if (!Current()) return false;
                    if (!double.IsFinite(targetEnd) && !ConduitTarget(player, id, monster)) targetEnd = at;
                }
                if (at >= targetEnd || Dist(monster.Walk.Position(at), centre) > radius) return false;
                if (at > Volatile.Read(ref lastValidAt)) Volatile.Write(ref lastValidAt, at);
                return true;
            });
        }

        public void Begin(double seconds)
        {
            if (!Current()) return;
            if (expectedAction is int action)
            {
                if (!ConduitActions.TryGetValue(player, out watched) || watched.Action != action)
                    ConduitActions.AddOrUpdate(player, watched = new(action));
                if (player.ActionCount != action) return;
            }
            double now = ProjectileWorldTime(player);
            Volatile.Write(ref lastValidAt, now);
            foreach (var (id, monster) in area.MonstersNear(centre, radius))
                if (ConduitTarget(player, id, monster) && Dist(monster.Walk.Position(now), centre) <= radius)
                    Enter(id, monster, now);
            zone = area.Zones.Add(new Zone
            {
                At = centre,
                Radius = () => radius,
                Reach = id => Current() && area.Monsters.TryGetValue(id.Value, out var m) && ConduitTarget(player, id.Value, m) ? 0 : null,
                Entered = id =>
                {
                    if (area.Monsters.TryGetValue(id.Value, out var m)) Enter(id.Value, m, ProjectileWorldTime(player));
                },
                Left = id =>
                {
                    if (recipients.Remove(id.Value, out var ailments))
                        ailments.ReleaseExpiry(this, ProjectileWorldTime(player));
                },
            }, lifetime);
            long frames = Math.Max(1, (long)Math.Ceiling((seconds + 1) / FrameSeconds));
            area.Timers.After(area.Frame, frames, _ => Dispose());
        }

        public void Dispose()
        {
            // Only publish the end time off-frame. The owning frame serializes cleanup with
            // Entered and Left. The fallback timer can retry a deferred or interrupted cleanup.
            if (double.IsPositiveInfinity(Volatile.Read(ref disposedAt)))
            {
                double at = ProjectileWorldTime(player);
                if ((!area.Driven || area.Owned) && !Current() && double.IsPositiveInfinity(Deadline()))
                    at = Math.Min(at, Volatile.Read(ref lastValidAt));
                Interlocked.CompareExchange(ref disposedAt, at, double.PositiveInfinity);
            }
            if (area.Driven && !area.Owned) area.Defer(Clear);
            else Clear(area);
        }

        void Clear(GameArea owner)
        {
            if (zone is not null)
            {
                owner.Zones.Remove(zone);
                zone = null;
            }
            double end = Deadline();
            foreach (var ailments in recipients.Values) ailments.ReleaseExpiry(this, end);
            recipients.Clear();
        }
    }

    static ConduitCast HoldConduitShocks(Player player, (int X, int Y) centre, int radius, double seconds, Func<bool> current,
        int? expectedAction = null, TotemState.Totem? totem = null)
    {
        var cast = new ConduitCast(player, centre, radius, current, expectedAction);
        if (totem is not null) cast.WatchTotem(totem);
        InArea(player, _ => cast.Begin(seconds));
        return cast;
    }
}
