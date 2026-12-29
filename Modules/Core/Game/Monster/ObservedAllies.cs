using GameServer.Core.Projectiles;

public static partial class Game
{
    // The area does not own module delegates. A consumer keeps its token alive for the
    // interval in which this ally can be targeted. Combat reads a stable, usually empty
    // array. Only registration and removal replace it.
    static readonly Store<InstanceState, AllyObservers> AllyObserversByInstance = new();
    sealed class AllyObservers
    {
        public volatile WeakReference<AllyObserver>[] Entries = [];
    }

    /// <summary>Observe damaging hostile contacts with a friendly NPC without changing its life,
    /// immunity or player ownership. Keep the returned token until the actor stops participating.
    /// The callback runs synchronously at contact under the combat lock, with the attacker's id (0 when
    /// the client has no Actor for it) and the area seconds.
    /// A new registration for the same actor retires the preceding one.</summary>
    public static IDisposable ObserveAllyHits(Player owner, uint id, SpawnedMonster ally, Action<double> contact) =>
        ObserveAllyHits(owner, id, ally, (_, now) => contact(now));

    /// <inheritdoc cref="ObserveAllyHits(Player, uint, SpawnedMonster, Action{double})"/>
    public static IDisposable ObserveAllyHits(Player owner, uint id, SpawnedMonster ally, Action<uint, double> contact)
    {
        var observers = AllyObserversByInstance.GetOrCreateValue(owner.Instance);
        var token = new AllyObserver(observers, owner, id, ally, contact);
        lock (observers)
        {
            var next = new List<WeakReference<AllyObserver>>(observers.Entries.Length + 1);
            foreach (var entry in observers.Entries)
            {
                if (!entry.TryGetTarget(out var previous)) continue;
                if (previous.Id == id) previous.Retire();
                else next.Add(entry);
            }
            next.Add(new(token));
            observers.Entries = [.. next];
        }
        return token;
    }

    sealed class AllyObserver(AllyObservers observers, Player owner, uint id, SpawnedMonster ally, Action<uint, double> contact)
        : IDisposable
    {
        public readonly Player Owner = owner;
        public readonly uint Id = id;
        public readonly SpawnedMonster Body = ally;
        Action<uint, double>? callback = contact;
        readonly Dictionary<uint, long> lastShot = []; // by player: copies of one shot arrive interleaved

        public bool Current(Player player) =>
            Volatile.Read(ref callback) != null && ReferenceEquals(Owner.Instance, player.Instance)
            && !Owner.Closed && !Owner.LeavingArea && Owner.PlayerLife > 0
            && !Body.Hostile && !Body.Dead && Body.Life > 0 && !Body.WorldHidden
            && player.Area.Monsters.GetValueOrDefault(Id) == Body;

        public void Hit(uint attacker, double now, MonsterAttack? attack = null)
        {
            if (attack is null || SharedContactDue(attack, Body)) Volatile.Read(ref callback)?.Invoke(attacker, now);
        }

        public void Projectile(uint player, uint attacker, ProjectileDamage contact, MonsterAttack attack)
        {
            // Piercing the actor does not spend the runtime's enemy-hit allowance. Do not
            // also report a second direct or splash contact from the same emission.
            if (lastShot.TryGetValue(player, out long emission) && emission == contact.Projectile.EmissionId) return;
            lastShot[player] = contact.Projectile.EmissionId;
            Hit(attacker, contact.At / (double)ProjectileRuntime.QuantaPerSecond, attack);
        }

        public bool Retire() => Interlocked.Exchange(ref callback, null) != null;

        public void Dispose()
        {
            if (!Retire()) return;
            lock (observers)
                observers.Entries = observers.Entries.Where(w => w.TryGetTarget(out var other) && other != this).ToArray();
        }
    }

    static ReadOnlySpan<WeakReference<AllyObserver>> ObservedAllies(Player player) =>
        player.Instance is { } instance && AllyObserversByInstance.TryGetValue(instance, out var observers)
            ? observers.Entries : [];

    // A pending action may outlive the module that registered its target.
    readonly record struct AllyTarget(uint EntityId, SpawnedMonster Monster,
        ActiveCompanion? Companion, WeakReference<AllyObserver>? Observer)
    {
        public bool Current(Player player) => Companion != null ? CompanionAliveInArea(player, Companion)
            : Observer!.TryGetTarget(out var ally) && ally.Current(player) && !InGracePeriod(player);
    }

    static AllyTarget? ClosestObservedAlly(Player player, uint id, SpawnedMonster enemy, (int X, int Y) here,
        double now,
        ref double distance)
    {
        AllyTarget? nearest = null;
        foreach (var entry in ObservedAllies(player))
        {
            if (!entry.TryGetTarget(out var ally) || ally.Owner != player || !ally.Current(player)
                || !enemy.Hostile || enemy.Attack is not { Damage.IsZero: false }) continue;
            var allyAt = ally.Body.Walk.Position(now);
            double d = Dist(here, allyAt);
            if (d >= distance || d > enemy.AggroRange
                || !EnemyCanReachAlly(player, id, enemy, ally.Body, d, now)) continue;
            // A monster behind a closed door leaves the ally working at it alone, as it does the player.
            if (player.SightBarrier.Count > 0 && DoorSides.Apart(player, player.Walk.Position(now), here, allyAt)) continue;
            distance = d;
            nearest = new(ally.Id, ally.Body, null, entry);
        }
        return nearest;
    }

    internal static void ObserveHazardContacts(Player player, uint attacker, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, double now)
    {
        foreach (var entry in ObservedAllies(player))
            if (entry.TryGetTarget(out var ally) && ally.Owner == player && ally.Current(player)
                && source.Hostile && !attack.Damage.IsZero && MonsterAttackCanReach(ally.Body, attack) && inside(ally.Body.Walk.Position(now)))
                ally.Hit(attacker, now);
    }

    // Even after disposal a queued action needs one last tick to release the attacker.
    static bool HasPendingAllyHits(Player player)
    {
        if (CompanionIncomingHits.TryGetValue(player, out var pending))
            foreach (var hit in pending)
                if (hit.Target.Observer != null) return true;
        return false;
    }

    static void ObserveProjectileContact(ReadOnlySpan<WeakReference<AllyObserver>> observers,
        Player player, HostileProjectileOffense shot, ProjectileDamage contact)
    {
        foreach (var entry in observers)
            if (entry.TryGetTarget(out var ally) && ally.Id == contact.Target.Id && ally.Current(player)
                && shot.Monster.Hostile && !InGracePeriod(ally.Owner) && shot.ContactMultiplier(contact) > 0
                && !(contact.IsArea && shot.AreaDamage is { } area ? area : shot.Attack.Damage).IsZero)
                ally.Projectile(player.Id, shot.MonsterId, contact, shot.Attack);
    }
}
