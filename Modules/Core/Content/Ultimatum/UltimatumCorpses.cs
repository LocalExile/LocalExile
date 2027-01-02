using System.Net.Sockets;
using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    // The client sinks a dead monster by itself (04-player-entity.md, Life): it waits corpse_sink_delay_ms (1 s, the
    // default; a sink variation stat, never sent here, adds to it) and sinks for corpse_sink_time_ms (10 s,
    // UltimatumMonsterBase.ot's and the default). A removal cuts the sink short, so it waits for the sink to end, plus
    // a second.
    const double CorpseRemoveSeconds = 1 + 10 + 1, CorpseScanSeconds = .25;
    // How long an unsettled death (its kill or death skills still queued, or no client shown it yet) can hold the delay
    // back. Combat's wait for a walking corpse's death message is 1 s and queued kill work yields for at most 2 s
    // (Projectiles' LaterYield); this bounds a wait that never ends (no Kill credit, or no death-skill pass at all).
    const double CorpseSettleLimitSeconds = 3;

    /// <summary>Removes trial corpses from the area and every client <see cref="CorpseRemoveSeconds"/> after each
    /// death settles, once the client's sink has ended. Every dead trial member the run no longer counts as
    /// living, and every dead monster that came from the trial, is a corpse, however it died and whatever stage the
    /// trial is in, so a death at the end of a round or before a reload is removed too. A corpse a skill consumed is
    /// already gone, and the final monster's corpse stays while its loot is pending.</summary>
    async Task TrimCorpses(Player p, Live live)
    {
        // Removed only while the removal can be sent at once, through a player whose client holds the area: a corpse
        // taken out of the area with no client told would stay on screen until re-entry. A stopped clock (a round's end
        // or a time stop) waits for the next tick that runs.
        // The trial must still be this module's run of the player's instance: Tick awaits before this, and the player
        // can change area or the module reload meanwhile (object ids repeat across instances).
        // An altar nobody has started has no trial monsters.
        if (p.Instance is not { } instance) return;
        double now = AreaTime(p);
        // Read first without the lock: every trial player's tick reaches here, a scan is due four times a second.
        if (now < Volatile.Read(ref live.NextCorpseScan)) return;
        // Members.IsEmpty takes every lock on an empty dictionary, so an unstarted altar checks it once per scan
        // period.
        if (live.Members.IsEmpty)
        {
            Volatile.Write(ref live.NextCorpseScan, now + CorpseScanSeconds);
            return;
        }
        if (!Current(p, instance, live)) return;
        var area = p.Area;
        List<(uint Id, SpawnedMonster Body)>? due = null, strays = null;
        var players = p.Frames.Players();
        lock (live.Checkpoint)
        {
            if (now < Volatile.Read(ref live.NextCorpseScan)) return;
            Volatile.Write(ref live.NextCorpseScan, now + CorpseScanSeconds);
            bool ended = live.Run.Current is UltimatumRun.Stage.Complete or UltimatumRun.Stage.Failed
                or UltimatumRun.Stage.Claimed;
            if (ended && double.IsNaN(live.OverSince)) live.OverSince = now;
            uint pending = live.FinalLootPending ? live.FinalLootMonster : 0;
            int related = live.Related.Count;
            NoteRelatedLocked(live, area, all: false);
            // The fighters are removed when a round or the trial ends (RemoveFighters); a monster that came from them
            // only after that (a death skill or revive still queued) is removed here: after the trial, or during a
            // later round once its source is from an earlier one. The reward choice pauses the clock, so no scan runs
            // then.
            bool over = ended;
            bool lingering = false;
            // Members is enumerated directly: its Keys property copies every key under all of its locks.
            foreach (var (id, _) in live.Members) Check(id);
            foreach (uint id in live.Related) Check(id);
            // A new link is saved soon (a deferred save), so a reload keeps it once its source has left the area.
            if (live.Related.Count != related) Keep(p, live, defer: true);
            void Check(uint id)
            {
                var body = BodyOf(area, id);
                if (body is { Dead: false, Life: > 0, OriginallyHostile: true } && !live.Members.ContainsKey(id))
                {
                    // A temporary ally waits until it turns back and keeps the scan from stopping meanwhile, but not
                    // past its own end (one whose expiry never runs stays allied) or for an endless one.
                    if (body.Hostile || double.IsFinite(body.TemporaryAllyUntil)
                        && now < body.TemporaryAllyUntil + TrialOverIdleSeconds)
                        lingering = true;
                    if (body.Hostile
                        && (over || live.RelatedRoot.TryGetValue(id, out uint root) && root < live.RoundFloor))
                        (strays ??= []).Add((id, body));
                }
                // A body the run still counts as living waits for the sweep to count it, or the round could never end.
                if (body is not { Dead: true, CorpseConsumed: false } || live.Run.Living.Contains(id))
                {
                    live.DeadSince.Remove(id);
                    if (body is null or { CorpseConsumed: true }) live.SinkCredited.Remove(id);
                    return;
                }
                // The delay starts once the death has settled: its Kill credit has run (a hit kill's shatter and
                // consumption come before it), its death skills have started (queued after the kill and its on-kill
                // explosion, and skipped for a consumed body; loot uses the monster and its position) and no lockstep
                // client still keeps the body for a death message after its walk. Short of the cap, the removal never
                // takes a body from its own kill or drops a death skill.
                // A corpse created as one (Desecrate) has no death and waits for the cap, so its caster can use it.
                if (!live.DeadSince.TryGetValue(id, out var since))
                {
                    since = (now, double.NaN);
                    live.LastDeathSeen = now;
                }
                if (double.IsNaN(since.Settled)
                    && (live.SinkCredited.Contains(id) && body.DeathSkillsTriggered && !DeathUnseen(p, players, id)
                        || now - since.Dead >= CorpseSettleLimitSeconds))
                    since.Settled = now;
                live.DeadSince[id] = since;
                if (!double.IsNaN(since.Settled) && now - since.Settled >= CorpseRemoveSeconds && id != pending)
                    (due ??= []).Add((id, body));
            }
            // Once the trial is over, its corpses and spawns are gone and no revival can still be due (map revivals
            // stand up a fixed time after a kill), the scan stops for good; a reload starts it again.
            if (ended && due is null && strays is null && !lingering && live.DeadSince.Count == 0
                && now - Math.Max(live.OverSince, live.LastDeathSeen) >= TrialOverIdleSeconds + RevivalSeconds(p))
                Volatile.Write(ref live.NextCorpseScan, double.PositiveInfinity);
        }
        // Under Gate, as the fight's end runs RemoveFighters, so the two never remove the same monster.
        if (strays is not null && await live.Gate.WaitAsync(0))
        {
            try { await RemoveStrays(p, instance, live, area, strays); }
            finally { live.Gate.Release(); }
            // The sends awaited: the player may have left, peers joined or left, or the module reloaded meanwhile.
            if (!Current(p, instance, live)) return;
            players = p.Frames.Players();
        }
        if (due is null) return;
        var removed = new List<uint>(due.Count);
        try
        {
            // Under the projectile lock and marked consumed, as Deepwater's swarm corpses are, so a corpse skill that
            // already chose the body sees it consumed.
            using (ProjectileMutation(p))
            {
                foreach (var (id, body) in due)
                {
                    if (!body.Dead || body.CorpseConsumed) continue;
                    bool active = ReferenceEquals(area.Monsters.GetValueOrDefault(id), body);
                    if (!active && !ReferenceEquals(area.DormantRoster.GetValueOrDefault(id), body)) continue;
                    // Marked first, so a throw in the removal below still sends the corpse's removal.
                    body.CorpseConsumed = true;
                    removed.Add(id);
                    if (active) area.Monsters.Remove(id);
                    else area.DormantRoster.Remove(id);
                    p.ReleaseCorpseBody(id, body);
                    foreach (var peer in players) peer.ReleaseCorpseBody(id, body);
                }
            }
        }
        finally
        {
            // Whatever left the area also leaves the clients, even if a step above threw.
            if (removed.Count > 0)
            {
                lock (live.Checkpoint)
                    foreach (uint id in removed)
                    {
                        live.DeadSince.Remove(id);
                        live.SinkCredited.Remove(id);
                    }
                foreach (uint id in removed) instance.World.MonsterOrigins.TryRemove(id, out _);
                // Sent as every corpse removal is (SendWorldRemoval, ordered after the object's queued records), all at
                // once so a fast clear does not wait a frame per corpse. The bodies are already out of the area, so a
                // pause starting now does not hold them back. A removal the player's output did not take, or that
                // failed on the connection, goes to every client as a plain removal (one taken before it failed may go
                // twice).
                bool[] sent = await Task.WhenAll(removed.Select(id => SinkFor(p, instance, id, "corpse", "sinks")));
                var left = removed.Where((_, i) => !sent[i]).ToList();
                if (left.Count > 0) RemoveSharedIdsDeferred(area, left, p, "Ultimatum corpse sinks");
            }
        }
    }

    // Whether the trial is still this module's run of the player's instance and its removals can be sent at once.
    bool Current(Player p, InstanceState instance, Live live) =>
        !stopped && !p.Closed && !p.LeavingArea && p.HasClient && p.Connection.PlayerSent
        && ReferenceEquals(p.Instance, instance) && instance.World.Clock.IsRunning
        && runs.TryGetValue(instance, out var current) && ReferenceEquals(current, live);

    // As RemoveFighters removes a living fighter: shown disintegrating, then taken out of the area and every client.
    // Stops once the player is no longer in the trial's instance; the rest wait for the next scan.
    async Task RemoveStrays(Player p, InstanceState instance, Live live, GameArea area,
        List<(uint Id, SpawnedMonster Body)> strays)
    {
        var removed = new List<uint>();
        try
        {
            foreach (var (id, body) in strays)
            {
                if (!body.Hostile) continue;
                if (!Current(p, instance, live)) break;
                if (await DisintegrateLiving(p, instance, area, id, body)) removed.Add(id);
            }
        }
        finally
        {
            // Whatever left the area also leaves the clients, even if a step above threw.
            await RemoveDisintegrated(p, instance, area, removed, "stray", "Ultimatum stray removed");
        }
    }

    // Shows a living trial monster disintegrating, then takes it out of the area (the clients follow through
    // RemoveDisintegrated). False when it is already dead or gone, or died or left the area during the send (a corpse
    // skill, a player's kill): its kill runs and the corpse scan removes it.
    static async Task<bool> DisintegrateLiving(Player p, InstanceState instance, GameArea area, uint id,
        SpawnedMonster body)
    {
        bool InArea() => ReferenceEquals(BodyOf(area, id), body) && !body.Dead && body.Life > 0;
        if (!InArea()) return false;
        // The last challenger can leave after their world output has closed; a cosmetic state change must not
        // interrupt authoritative cleanup. A buried monster has not risen on any client, so it only goes.
        if (!ReferenceEquals(area.DormantRoster.GetValueOrDefault(id), body)
            && LiveAreaPlayer(p, instance) is { } viewer)
        {
            try { await SetMonsterStateAsync(viewer, id, body, "disintegrated", 1); }
            catch (Exception e) when (IsOutputFailure(viewer, e)) { }
        }
        // Under the projectile lock, as a corpse removal is, so a hit resolving now sees it alive or gone, not both.
        // The send awaited: the lock is taken through a player still in the trial's area (it checks that area's frame);
        // with none left, no hit can resolve there.
        var owner = LiveAreaPlayer(p, instance) is { } inArea && ReferenceEquals(inArea.Area, area) ? inArea : null;
        using (owner is null ? null : ProjectileMutation(owner))
        {
            if (!InArea()) return false;
            body.NoRewards = true; body.Dead = true; body.Life = 0; body.ActionGeneration++;
            if (ReferenceEquals(area.Monsters.GetValueOrDefault(id), body)) area.Monsters.Remove(id);
            else area.DormantRoster.Remove(id);
            instance.World.MonsterOrigins.TryRemove(id, out _);
        }
        return true;
    }

    // Removes disintegrated monsters from every client as corpses are (TryRemoveSharedZone reports success for
    // any monster id, so a failed send would skip the fallback), all at once so a round's end does not wait a frame
    // per monster; those not sent go out as a plain shared removal.
    static async Task RemoveDisintegrated(Player p, InstanceState instance, GameArea area, List<uint> removed,
        string kind, string label)
    {
        if (removed.Count == 0) return;
        bool[] sent = await Task.WhenAll(removed.Select(id => SinkFor(p, instance, id, kind, "disintegrated")));
        var left = removed.Where((_, i) => !sent[i]).ToList();
        if (left.Count > 0) RemoveSharedIdsDeferred(area, left, p, label);
    }

    // Links followed from a monster back to a trial member (RootLocked).
    const int RelatedDepthLimit = 16;
    // How long after the trial is over and its last death the corpse scan keeps looking for late spawns, on top of
    // the longest map revival delay (queued death skills yield for at most 2 s).
    const double TrialOverIdleSeconds = 3;
    // Valdo's reviving packs stand up 10 s after their kill (only a linked monster of a reviving-pack type can be
    // one); undead in a map with the stat after its X seconds.
    static int RevivalSeconds(Player p) =>
        Math.Max(10, MapModsOf(p)?.Get(Stat.MapUndeadMonstersGetUpAfterXSeconds) ?? 0);
    // Passes RemoveFighters makes while removing fighters spawns more of them (a death skill or revive mid-removal).
    const int RemoveFightersPassLimit = 16;

    /// <summary>Records the area's monsters that came from the trial. The scan checks each monster on its first two
    /// walks after it enters the area, then never again (the second look is defensive: the trial's spawners make
    /// their monsters members during admission, as the summon, death-skill and revive paths set the source; the
    /// others, never buried, set it once the body is in the area); a kill checks its own monster, and each round's
    /// and the trial's end checks everything (<paramref name="all"/>).</summary>
    static void NoteRelatedLocked(Live live, GameArea area, bool all)
    {
        if (live.Members.IsEmpty) return;
        // The walk is skipped while neither monster table changed and no monster awaits its second check. Ids are
        // handed out before a spawn's sends, so monsters can enter out of id order: each is tracked by id.
        int monsters = area.MonstersVersion, dormant = area.DormantRoster.Version;
        if (!all && monsters == live.RelatedMonstersVersion && dormant == live.RelatedDormantVersion
            && !live.RelatedPending) return;
        bool pending = false;
        foreach (var (id, _) in area.Monsters) Note(id);
        foreach (var (id, _) in area.DormantRoster) Note(id);
        if (all) return;
        (live.RelatedMonstersVersion, live.RelatedDormantVersion, live.RelatedPending) = (monsters, dormant, pending);
        // Forget monsters that left the area once the record outgrows it.
        if (live.RelatedLooks.Count > 2 * (area.Monsters.Count + area.DormantRoster.Count) + 64)
            foreach (uint id in live.RelatedLooks.Keys.ToArray())
                if (!area.Monsters.ContainsKey(id) && !area.DormantRoster.ContainsKey(id)) live.RelatedLooks.Remove(id);

        void Note(uint id)
        {
            if (all) { FromTrialLocked(live, area, id, RelatedDepthLimit); return; }
            byte looks = live.RelatedLooks.GetValueOrDefault(id);
            if (looks >= 2 || FromTrialLocked(live, area, id, RelatedDepthLimit)) return;
            live.RelatedLooks[id] = ++looks;
            pending |= looks < 2;
        }
    }

    /// <summary>Creates a per-scan predicate for shared area corpse cleanup so <see cref="TrimCorpses"/> and the
    /// pending final-loot hold keep their corpses. Snapshots trial ids once per scan under Checkpoint.</summary>
    Func<uint, SpawnedMonster, bool>? ProtectsCorpse(Player p)
    {
        if (stopped || Of(p) is not { } live || live.Members.IsEmpty) return null;
        uint pendingLoot;
        HashSet<uint> tracked;
        lock (live.Checkpoint)
        {
            pendingLoot = live.FinalLootPending ? live.FinalLootMonster : 0;
            tracked = new HashSet<uint>(live.Members.Count + live.Related.Count);
            foreach (var (id, _) in live.Members) tracked.Add(id);
            foreach (uint id in live.Related) tracked.Add(id);
        }
        var area = p.Area;
        return (id, monster) => id == pendingLoot
            || IsFromTrialSnapshot(tracked, area, id, RelatedDepthLimit, monster);
    }

    static bool IsFromTrialSnapshot(
        HashSet<uint> tracked,
        GameArea area,
        uint id,
        int depth,
        SpawnedMonster? known = null)
    {
        if (tracked.Contains(id)) return true;
        if (depth <= 0
            || (BodyOf(area, id) ?? known) is not { OriginallyHostile: true } m
            || (m.SummonerId ?? m.SpawnedBy) is not uint parent || parent == id)
            return false;
        return IsFromTrialSnapshot(tracked, area, parent, depth - 1);
    }

    /// <summary>True for a trial member or a monster that came from one; records the latter in
    /// <see cref="Live.Related"/>. Callers hold Checkpoint.</summary>
    static bool FromTrialLocked(Live live, GameArea area, uint id, int depth, SpawnedMonster? known = null) =>
        RootLocked(live, area, id, depth, known) is not null;

    // The monster with this id in the area, live or dormant.
    static SpawnedMonster? BodyOf(GameArea area, uint id) =>
        area.Monsters.GetValueOrDefault(id) ?? area.DormantRoster.GetValueOrDefault(id);

    // The trial member a monster came from (itself for a member; 0 when not known, for one linked before a reload),
    // or null when it did not come from the trial. Allegiance counts as at spawn: a temporary ally still links.
    static uint? RootLocked(Live live, GameArea area, uint id, int depth, SpawnedMonster? known = null)
    {
        if (live.Members.ContainsKey(id)) return id;
        if (live.Related.Contains(id))
            return live.RelatedRoot.GetValueOrDefault(id);
        if (depth <= 0
            || (BodyOf(area, id) ?? known) is not { OriginallyHostile: true } m
            // A summoner wins over a spawner; no trial path sets both to different monsters.
            || (m.SummonerId ?? m.SpawnedBy) is not uint parent || parent == id
            || RootLocked(live, area, parent, depth - 1) is not uint root) return null;
        live.Related.Add(id);
        if (root != 0) live.RelatedRoot[id] = root;
        return root;
    }

    static bool DeathUnseen(Player p, Player[] players, uint id)
    {
        if (p.CorpseAwaitsDeathOf(id)) return true;
        foreach (var peer in players)
            if (peer.CorpseAwaitsDeathOf(id)) return true;
        return false;
    }

    static async Task<bool> SinkFor(Player p, InstanceState instance, uint id, string kind, string what)
    {
        // Sent through a player still in the area (a peer if p has left) and only while the clock runs, as the
        // module's other shared removals are; otherwise the caller's plain removal takes it.
        if (!instance.World.Clock.IsRunning || LiveAreaPlayer(p, instance) is not { } sender) return false;
        try
        {
            return await TrySendWorldRemoval(sender, id, $"0x02bd Ultimatum {kind} 0x{id:x} {what}",
                still: () => !sender.Closed && !sender.LeavingArea && ReferenceEquals(sender.Instance, instance));
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException
            or OperationCanceledException)
        {
            return false;
        }
        // Any other failure still leaves the body gone from the area, so the plain removal must reach the clients.
        catch (Exception e)
        {
            Console.WriteLine(
                $"[Ultimatum] {kind} 0x{id:x} {what} removal failed: "
                + GameServer.Core.Diagnostics.ServerLog.Describe(e));
            return false;
        }
    }
}
