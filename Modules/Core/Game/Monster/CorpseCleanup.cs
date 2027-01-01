using System.Collections.Immutable;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public delegate bool CorpseCleanupGuard(Player player, uint id, SpawnedMonster monster);

    sealed class CorpseCleanupGuardToken(Action dispose) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0) dispose();
        }
    }

    static readonly object CorpseCleanupGuardGate = new();
    static ImmutableList<CorpseCleanupGuard> corpseCleanupGuards = [];

    /// <summary>Registers a module guard that exempts corpses managed by that encounter from shared cleanup.</summary>
    public static IDisposable AddCorpseCleanupGuard(CorpseCleanupGuard guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        lock (CorpseCleanupGuardGate)
            corpseCleanupGuards = corpseCleanupGuards.Add(guard);
        return new CorpseCleanupGuardToken(() =>
        {
            lock (CorpseCleanupGuardGate)
                corpseCleanupGuards = corpseCleanupGuards.Remove(guard, ReferenceEqualityComparer.Instance);
        });
    }

    static bool IsCorpseProtectedByGuard(
        ImmutableList<CorpseCleanupGuard> guards,
        Player player,
        uint id,
        SpawnedMonster monster)
    {
        for (int i = 0; i < guards.Count; i++)
            if (guards[i](player, id, monster)) return true;
        return false;
    }

    const double CorpseCleanupScanSeconds = 0.5;
    const double CorpseCleanupSettleLimitSeconds = 3.0;
    // Unusable corpses (e.g. AfflictionMinion1..6_ in Simulacrum and Delirium Mirror) cannot be targeted by any
    // corpse skill, so they only need enough time for their death animation and death skills to finish.
    const double UnusableCorpseRemoveSeconds = 2.5;
    // Matches the client's corpse sink cycle (corpse_sink_delay_ms 1 s + corpse_sink_time_ms 10 s + 1 s margin).
    const double UsableCorpseRemoveSeconds = 12.0;
    const double UsableCorpseMinAgeSeconds = 3.0;
    const int UsableCorpseSoftCap = 64;

    readonly record struct CorpseTrackEntry(double DeadAt, double SettledAt);

    internal readonly record struct CorpseCandidate(
        uint Id,
        bool Usable,
        bool Unique,
        bool RaisesAfterDeath,
        double SettledAt);

    sealed class CorpseCleanupState
    {
        public readonly object Sync = new();
        public readonly Dictionary<uint, CorpseTrackEntry> DeadSince = [];
        public double NextScan;
    }

    static readonly Store<GameArea, CorpseCleanupState> AreaCorpseCleanup = new();

    static int CorpseRevivalSeconds(Player player) =>
        Math.Max(10, MapModsOf(player)?.Get(Stat.MapUndeadMonstersGetUpAfterXSeconds) ?? 0);

    static bool IsCorpseCleanupEligible(SpawnedMonster monster) =>
        monster is { Dead: true, Life: 0, CorpseConsumed: false, OwnerId: null, CreatedAsCorpse: false }
        && !monster.Ailments.Shattered
        && !IsSpectreCorpse(monster)
        && monster.Variety?.LifeData.PreventCorpseSinking != true
        && monster.Effects[Stat.CorpseCannotBeDestroyed] == 0;

    internal static bool IsCorpseDeathUnseen(Player player, Player[] players, uint id)
    {
        if (player.CorpseAwaitsDeathOf(id)) return true;
        foreach (var peer in players)
            if (peer.CorpseAwaitsDeathOf(id)) return true;
        return false;
    }

    /// <summary>Selects settled corpse ids to prune using two-tier TTLs and the usable corpse soft cap.</summary>
    internal static List<uint> SelectCorpsesToPrune(
        IReadOnlyList<CorpseCandidate> candidates,
        double now,
        double revivalSeconds,
        double unusableTtl = UnusableCorpseRemoveSeconds,
        double usableTtl = UsableCorpseRemoveSeconds,
        double usableMinAge = UsableCorpseMinAgeSeconds,
        int usableSoftCap = UsableCorpseSoftCap)
    {
        List<uint> due = [];
        int usableRemaining = 0;
        List<CorpseCandidate>? evictable = null;

        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            if (c.Usable) usableRemaining++;
            if (double.IsNaN(c.SettledAt)) continue;

            double age = now - c.SettledAt;
            double ttl = c.Unique ? usableTtl : (c.Usable ? usableTtl : unusableTtl);
            if (c.RaisesAfterDeath && ttl < revivalSeconds) ttl = revivalSeconds;

            if (age >= ttl)
            {
                due.Add(c.Id);
                if (c.Usable) usableRemaining--;
                continue;
            }

            if (c.Usable && !c.Unique && age >= usableMinAge && (!c.RaisesAfterDeath || age >= revivalSeconds))
                (evictable ??= []).Add(c);
        }

        if (usableRemaining > usableSoftCap && evictable is { Count: > 0 })
        {
            evictable.Sort(static (a, b) =>
            {
                int cmp = a.SettledAt.CompareTo(b.SettledAt);
                return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
            });
            int toEvict = Math.Min(usableRemaining - usableSoftCap, evictable.Count);
            for (int i = 0; i < toEvict; i++)
                due.Add(evictable[i].Id);
        }

        return due;
    }

    internal static async Task TrimAreaCorpses(Player player, double seconds)
    {
        if (player.Closed || player.LeavingArea || !player.HasClient || !player.Connection.PlayerSent
            || player.Instance is not { } instance || !instance.World.Clock.IsRunning
            || !IsMonsterRunner(player))
            return;

        var area = player.Area;
        double now = AreaTime(player);
        var state = AreaCorpseCleanup.GetValue(area, static _ => new());
        if (now < Volatile.Read(ref state.NextScan)) return;

        area.SyncLivingMonsters();
        if (!area.HasDeadMonsters)
        {
            lock (state.Sync)
            {
                if (now < Volatile.Read(ref state.NextScan)) return;
                Volatile.Write(ref state.NextScan, now + CorpseCleanupScanSeconds);
                if (state.DeadSince.Count > 0) state.DeadSince.Clear();
            }
            return;
        }

        var players = player.Frames.Players();
        var guards = Volatile.Read(ref corpseCleanupGuards);
        double revivalSeconds = CorpseRevivalSeconds(player);
        List<CorpseCandidate> candidates;
        List<uint>? stale = null;
        List<uint> dueIds;

        lock (state.Sync)
        {
            if (now < Volatile.Read(ref state.NextScan)) return;
            Volatile.Write(ref state.NextScan, now + CorpseCleanupScanSeconds);

            var dead = area.SyncDeadMonsters(livingAlreadySynced: true);
            candidates = new(dead.Count);
            for (int i = 0; i < dead.Count; i++)
            {
                var (id, monster) = dead[i];
                if (!IsCorpseCleanupEligible(monster)) continue;

                if (!state.DeadSince.TryGetValue(id, out var entry))
                    entry = new(now, double.NaN);

                if (double.IsNaN(entry.SettledAt)
                    && (monster.DeathSkillsTriggered && !IsCorpseDeathUnseen(player, players, id)
                        || now - entry.DeadAt >= CorpseCleanupSettleLimitSeconds))
                {
                    entry = entry with { SettledAt = now };
                }

                state.DeadSince[id] = entry;
                candidates.Add(new(
                    id,
                    Usable: CorpseTypeAllowsUse(monster),
                    Unique: monster.Rarity == MonsterRarity.Unique,
                    RaisesAfterDeath: monster.Effects[Stat.MonsterRaisesAfterDeath] > 0,
                    SettledAt: entry.SettledAt));
            }

            if (state.DeadSince.Count > candidates.Count)
            {
                foreach (uint id in state.DeadSince.Keys)
                    if (!area.Monsters.TryGetValue(id, out var m) || !IsCorpseCleanupEligible(m))
                        (stale ??= []).Add(id);
                if (stale is not null)
                    foreach (uint id in stale)
                        state.DeadSince.Remove(id);
            }
        }

        if (!guards.IsEmpty && candidates.Count > 0)
        {
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                uint id = candidates[i].Id;
                if (area.Monsters.TryGetValue(id, out var monster)
                    && IsCorpseProtectedByGuard(guards, player, id, monster))
                    candidates.RemoveAt(i);
            }
        }

        dueIds = SelectCorpsesToPrune(candidates, now, revivalSeconds);
        if (dueIds.Count == 0) return;

        List<uint> removed = new(dueIds.Count);
        try
        {
            using (ProjectileMutation(player))
            {
                foreach (uint id in dueIds)
                {
                    if (!area.Monsters.TryGetValue(id, out var body) || body is null
                        || !IsCorpseCleanupEligible(body)
                        || (!guards.IsEmpty && IsCorpseProtectedByGuard(guards, player, id, body))) continue;
                    // Mark consumed before removal so any concurrent corpse skill sees the body gone.
                    body.CorpseConsumed = true;
                    removed.Add(id);
                    area.Monsters.Remove(id);
                    player.ReleaseCorpseBody(id, body);
                    foreach (var peer in players) peer.ReleaseCorpseBody(id, body);
                }
            }
        }
        finally
        {
            if (removed.Count > 0)
            {
                lock (state.Sync)
                    foreach (uint id in removed)
                        state.DeadSince.Remove(id);

                foreach (uint id in removed)
                    instance.World.MonsterOrigins.TryRemove(id, out _);

                bool[] sent = await Task.WhenAll(removed.Select(id => TrySinkAreaCorpse(player, instance, id)));
                List<uint>? left = null;
                for (int i = 0; i < removed.Count; i++)
                    if (!sent[i]) (left ??= []).Add(removed[i]);
                if (left is not null) RemoveAreaCorpseIdsDeferred(area, left);
            }
        }
    }

    static async Task<bool> TrySinkAreaCorpse(Player preferred, InstanceState instance, uint id)
    {
        if (!instance.World.Clock.IsRunning) return false;
        var sender = !preferred.Closed && !preferred.LeavingArea && preferred.HasClient
            && preferred.Connection.PlayerSent && ReferenceEquals(preferred.Instance, instance)
            ? preferred
            : preferred.Frames.Players().FirstOrDefault(p =>
                !p.Closed && !p.LeavingArea && p.HasClient && p.Connection.PlayerSent
                && ReferenceEquals(p.Instance, instance));
        if (sender is null) return false;

        try
        {
            return await TrySendWorldRemoval(sender, id, $"0x02bd corpse cleanup 0x{id:x}",
                still: () => !sender.Closed && !sender.LeavingArea && ReferenceEquals(sender.Instance, instance),
                atGate: null, onAdmitted: null, sendRemaining: false);
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
            || (Program.OutputEnded(sender) && e is OperationCanceledException or InvalidOperationException))
        {
            return false;
        }
        // Any other failure still leaves the body gone from the area, so the plain removal must reach the clients.
        catch (Exception e)
        {
            Console.WriteLine(
                $"[CorpseCleanup] 0x{id:x} removal failed: "
                + GameServer.Core.Diagnostics.ServerLog.Describe(e));
            return false;
        }
    }

    static void RemoveAreaCorpseIdsDeferred(GameArea area, IReadOnlyList<uint> ids)
    {
        const string label = "corpse cleanup";
        void Clear(GameArea world)
        {
            foreach (uint id in ids)
                world.Delta.RemoveSharedObject(id, InstanceProtocol.RemoveObject(id), label);
        }
        if (!area.Driven || area.Owned)
        {
            Clear(area);
            return;
        }
        area.Defer(Clear);
    }
}
