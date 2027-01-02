using System.Collections.Immutable;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>Creates a per-scan predicate for <paramref name="player"/>'s area, or returns <see langword="null"/>
    /// when the encounter has no corpses to protect right now.</summary>
    public delegate Func<uint, SpawnedMonster, bool>? CorpseCleanupGuard(Player player);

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
        var entry = (CorpseCleanupGuard)guard.Clone();
        lock (CorpseCleanupGuardGate)
            corpseCleanupGuards = corpseCleanupGuards.Add(entry);
        return new CorpseCleanupGuardToken(() =>
        {
            lock (CorpseCleanupGuardGate)
                corpseCleanupGuards = corpseCleanupGuards.Remove(entry, ReferenceEqualityComparer.Instance);
        });
    }

    internal static void ClearCorpseCleanupGuards()
    {
        lock (CorpseCleanupGuardGate)
            corpseCleanupGuards = [];
    }

    static List<Func<uint, SpawnedMonster, bool>>? BuildCorpseCleanupPredicates(
        ImmutableList<CorpseCleanupGuard> guards,
        Player player)
    {
        List<Func<uint, SpawnedMonster, bool>>? active = null;
        for (int i = 0; i < guards.Count; i++)
            if (guards[i](player) is { } predicate)
                (active ??= []).Add(predicate);
        return active;
    }

    static bool IsCorpseProtectedByPredicates(
        List<Func<uint, SpawnedMonster, bool>> predicates,
        uint id,
        SpawnedMonster monster)
    {
        for (int i = 0; i < predicates.Count; i++)
            if (predicates[i](id, monster)) return true;
        return false;
    }

    const double CorpseCleanupScanSeconds = 0.5;
    const double CorpseCleanupSettleLimitSeconds = 3.0;
    // Unusable corpses (e.g. AfflictionMinion1..6_ in Simulacrum and Delirium Mirror) cannot be targeted by any
    // corpse skill, so they only need enough time for their death animation and death skills to finish.
    const double UnusableCorpseRemoveSeconds = 2.5;
    // Matches the client's corpse sink cycle (corpse_sink_delay_ms 1 s + corpse_sink_time_ms 10 s + 1 s margin).
    const double UsableCorpseRemoveSeconds = 12.0;
    // Keep usable corpses through the full sink cycle so no corpse is evicted mid-sink.
    const double UsableCorpseMinAgeSeconds = UsableCorpseRemoveSeconds;
    const int UsableCorpseSoftCap = 128;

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
        public readonly List<CorpseCandidate> Candidates = [];
        public readonly List<uint> Stale = [];
        public readonly List<uint> Due = [];
        public readonly List<CorpseCandidate> Evictable = [];
        public readonly List<uint> Removed = [];
        public int Active;
        public double NextScan;
    }

    static readonly Store<GameArea, CorpseCleanupState> AreaCorpseCleanup = new();

    static int CorpseRevivalSeconds(Player player) =>
        Math.Max(10, MapModsOf(player)?.Get(Stat.MapUndeadMonstersGetUpAfterXSeconds) ?? 0);

    // Null CorpseUsable or CorpseUseVeto means unresolved metadata, not false; treat unresolved varieties as usable.
    internal static bool IsKnownUnusableCorpse(SpawnedMonster monster) =>
        !IsSpectreCorpse(monster)
        && monster.Variety?.LifeData is { } life
        && (life.CorpseUsable == false || life.CorpseUseVeto == true);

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
        List<CorpseCandidate> evictable = [];
        SelectCorpsesToPruneInto(candidates, now, revivalSeconds, due, evictable,
            unusableTtl, usableTtl, usableMinAge, usableSoftCap);
        return due;
    }

    static void SelectCorpsesToPruneInto(
        IReadOnlyList<CorpseCandidate> candidates,
        double now,
        double revivalSeconds,
        List<uint> due,
        List<CorpseCandidate> evictable,
        double unusableTtl = UnusableCorpseRemoveSeconds,
        double usableTtl = UsableCorpseRemoveSeconds,
        double usableMinAge = UsableCorpseMinAgeSeconds,
        int usableSoftCap = UsableCorpseSoftCap)
    {
        due.Clear();
        evictable.Clear();
        int usableRemaining = 0;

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
                evictable.Add(c);
        }

        if (usableRemaining > usableSoftCap && evictable.Count > 0)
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
    }

    internal static async Task TrimAreaCorpses(Player player, double seconds)
    {
        if (player.Closed || player.LeavingArea || !player.HasClient || !player.Connection.PlayerSent
            || player.Instance is not { } instance || !instance.World.Clock.IsRunning
            || !IsMonsterRunner(player)
            || (MapModsOf(player)?.Get(Stat.MapCorpseCannotBeDestroyed) ?? 0) != 0
            || MapStrongboxes.HasActiveEncounter(player))
            return;

        var area = player.Area;
        double now = AreaTime(player);
        var state = AreaCorpseCleanup.GetValue(area, static _ => new());
        if (now < Volatile.Read(ref state.NextScan)) return;
        if (Interlocked.CompareExchange(ref state.Active, 1, 0) != 0) return;

        try
        {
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
            var predicates = guards.IsEmpty ? null : BuildCorpseCleanupPredicates(guards, player);
            double revivalSeconds = CorpseRevivalSeconds(player);
            var candidates = state.Candidates;
            var stale = state.Stale;
            var dueIds = state.Due;
            candidates.Clear();
            stale.Clear();

            lock (state.Sync)
            {
                if (now < Volatile.Read(ref state.NextScan)) return;
                Volatile.Write(ref state.NextScan, now + CorpseCleanupScanSeconds);

                var dead = area.SyncDeadMonsters(livingAlreadySynced: true);
                for (int i = 0; i < dead.Count; i++)
                {
                    var (id, monster) = dead[i];
                    if (!IsCorpseCleanupEligible(monster) || HasPendingMapRevival(area, id)) continue;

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
                        Usable: !IsKnownUnusableCorpse(monster),
                        Unique: monster.Rarity == MonsterRarity.Unique,
                        RaisesAfterDeath: monster.Effects[Stat.MonsterRaisesAfterDeath] > 0,
                        SettledAt: entry.SettledAt));
                }

                if (state.DeadSince.Count > candidates.Count)
                {
                    foreach (uint id in state.DeadSince.Keys)
                        if (!area.Monsters.TryGetValue(id, out var m) || !IsCorpseCleanupEligible(m))
                            stale.Add(id);
                    foreach (uint id in stale)
                        state.DeadSince.Remove(id);
                }
            }

            if (predicates is not null && candidates.Count > 0)
            {
                for (int i = candidates.Count - 1; i >= 0; i--)
                {
                    uint id = candidates[i].Id;
                    if (area.Monsters.TryGetValue(id, out var monster)
                        && IsCorpseProtectedByPredicates(predicates, id, monster))
                        candidates.RemoveAt(i);
                }
            }

            SelectCorpsesToPruneInto(candidates, now, revivalSeconds, dueIds, state.Evictable);
            if (dueIds.Count == 0) return;

            // Re-snapshot guards once before mutation so newly tracked encounter bodies are protected.
            var commitPredicates = guards.IsEmpty ? null : BuildCorpseCleanupPredicates(guards, player);
            var removed = state.Removed;
            removed.Clear();
            try
            {
                using (ProjectileMutation(player))
                {
                    foreach (uint id in dueIds)
                    {
                        if (!area.Monsters.TryGetValue(id, out var body) || body is null
                            || !IsCorpseCleanupEligible(body)
                            || HasPendingMapRevival(area, id)
                            || (commitPredicates is not null
                                && IsCorpseProtectedByPredicates(commitPredicates, id, body)))
                            continue;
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

                    await RemoveAreaObjectsBatched(player, instance, area, removed, "corpse cleanup");
                }
            }
        }
        finally
        {
            Volatile.Write(ref state.Active, 0);
        }
    }

    internal static async Task RemoveAreaObjectsBatched(
        Player preferred,
        InstanceState instance,
        GameArea area,
        IReadOnlyList<uint> ids,
        string label,
        bool sendRemaining = false)
    {
        if (ids.Count == 0) return;
        var tasks = new Task<bool>[ids.Count];
        for (int i = 0; i < ids.Count; i++)
            tasks[i] = TrySinkAreaCorpse(preferred, instance, ids[i]);
        bool[] sent = await Task.WhenAll(tasks);
        List<uint>? left = null;
        for (int i = 0; i < ids.Count; i++)
            if (!sent[i]) (left ??= []).Add(ids[i]);
        if (left is not null) RemoveAreaCorpseIdsDeferred(area, left, preferred, label);
        if (sendRemaining && LiveInstanceSender(preferred, instance) is { } sender)
            await SendRemainingMonsters(sender);
    }

    static Player? LiveInstanceSender(Player preferred, InstanceState instance) =>
        !preferred.Closed && !preferred.LeavingArea && preferred.HasClient
            && preferred.Connection.PlayerSent && ReferenceEquals(preferred.Instance, instance)
            ? preferred
            : instance.World.Frames.Players().FirstOrDefault(p =>
                !p.Closed && !p.LeavingArea && p.HasClient && p.Connection.PlayerSent
                && ReferenceEquals(p.Instance, instance));

    static async Task<bool> TrySinkAreaCorpse(Player preferred, InstanceState instance, uint id)
    {
        if (!instance.World.Clock.IsRunning) return false;
        var sender = LiveInstanceSender(preferred, instance);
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

    static void RemoveAreaCorpseIdsDeferred(
        GameArea area,
        IReadOnlyList<uint> ids,
        Player? actor = null,
        string label = "corpse cleanup")
    {
        if (ids.Count == 0) return;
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
        if (actor is not null)
            foreach (uint id in ids)
                area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, actor, label);
        area.Defer(Clear);
    }
}
