using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

// The NPCs a quest decides (campaign-quests.md E4, E6, E7): room NPCs outside towns (Quests.NpcRule), the stage of a town
// NPC its room lists (DiallaTown / DiallaTownWithered), objects that exist only from or until a flag (Quests.ExistsRule:
// Lilly on the rooftop) and NPCs that appear where a boss dies (Quests.AppearsRule: the god Sins). Each is a candidate of
// the instance (conn.QuestNpcs) with the place it stands; UpdateQuestNpcs creates, removes and transitions them as the
// character's flags change.
public static partial class Game
{
    // The instance's quest NPCs, from the town's placements or where the area's rooms place them (entering the area).
    public static List<QuestNpc> QuestNpcCandidates(Player player, QuestObjectTypes.AreaPlacements placed)
    {
        string area = player.Layout.Id;
        var found = new List<QuestNpc>();
        if (Npcs.Error is not null) return found;
        if (TownNpcs.Of(player.Layout.Hash) is not null)
        {
            foreach (var p in NpcCatalog.In(player.Layout.Hash, player.Seed, rooms: player.Layout.Level?.Rooms))
                if ((QuestsOf(player).ManagesNpc(area, p.Id) || p.ShownBy is not null || p.GoneWith is not null) && Npcs.Place(p) is { Supported: true } npc)
                    found.Add(new(npc, p.X, p.Y, p.Rotation, area, p.Id, null, roomState: false, p.ShownBy, p.GoneWith));
            return found;
        }
        foreach (string type in QuestsOf(player).PlacedNpcTypes(area))
        {
            // An NPC no room line places takes another object's place (Quests.NpcRule.AtObject: Dialla on the tower top).
            string where = QuestsOf(player).Npcs(area).FirstOrDefault(r => r.NpcType == type && r.AtObject is not null)?.AtObject ?? type;
            var at = placed.Of(where);
            // Or a named room point of the generated level (AtObject "mapboss": where the area's boss stands).
            if (at.Count == 0 && where != type && player.Layout.Level?.Records is { Count: > 0 } records)
                at = [.. AreaPopulation.LayoutRoomPoints(records).MonsterPoints.Where(p => p.Name == where)
                    .Select(p => new GlyphQuest.Placement(where, "", p.X, p.Y, p.Angle, null, 0))];
            if (at.Count == 0)
            {
                if (QuestsOf(player).Npcs(area).Any(r => r.NpcType == type)) Console.WriteLine($"[gateway] {player.Connection.Remote} {type}: no room places {(where == type ? "it" : where)}");
                continue;
            }
            if (Npcs.Find(type) is not { Supported: true } npc || npc.Id != type)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {type}: unknown or unsupported NPC");
                continue;
            }
            foreach (var o in at.DistinctBy(o => (o.X, o.Y)))
                found.Add(new(o.Z is float z && !float.IsNaN(z) ? npc with { Height = z } : npc, o.X, o.Y, o.Rotation, area, type, null, roomState: true));
        }
        return found;
    }

    static string NpcAppearanceKey(string variety) => "quest-npc-kill:" + variety;

    // A character's old kill flags do not mean a new instance's boss has died. Keep the death site in the instance;
    // corpses are omitted from its saved monster list. When a rule names a fallback room object (AtObject) for a
    // story-critical hand-off (SinInnocence giving a5q6), a fresh instance still places the NPC there until GoneWith
    // is set. A later visit uses the NPC's completed entrance state.
    public static IEnumerable<QuestNpc> AppearedBefore(Player player, QuestObjectTypes.AreaPlacements? placed = null)
    {
        string area = player.Layout.Id;
        var yielded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in QuestsOf(player).Appearing(area).Where(r => r.GoneWith is not null))
        {
            // The death the rule follows is a plain kill, a multi-boss fight's last kill or a quest threshold: Shavronne
            // and Brutus in Act 6's tower have only Seen and KilledAll, so OnMonsterKilled alone never re-appeared Sin.
            if (!QuestsOf(player).SpawnEncounterFinished(area, rule.Variety, f => ClientHasQuestFlag(player, f))) continue;
            var pos = player.Instance.RememberedPosition(NpcAppearanceKey(rule.Variety));
            if (pos is null && rule.AtObject is { } fallback && placed is not null && !ClientHasQuestFlag(player, rule.GoneWith!)
                && placed.Of(fallback).FirstOrDefault() is { } spot)
                pos = (spot.X, spot.Y);
            if (pos is not { } at
                || Npcs.Find(rule.NpcType) is not { Supported: true } npc || npc.Id != rule.NpcType) continue;
            if (!yielded.Add(rule.NpcType)) continue;
            var (x, y) = player.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? player.Layout.Near(at) : at;
            if (npc.Components?.Contains("Transitionable") == true)
                npc = npc with { TransitionState = NpcTransitionStates(npc) };
            yield return AppearingNpc(area, rule, npc, x, y);
        }
    }

    public static QuestNpc AppearingNpc(string area, Quests.AppearsRule rule, NpcCatalog.Npc npc, int x, int y) =>
        new(npc, x, y, 0, area, rule.NpcType, rule, roomState: false);

    // The quest NPCs as the flags have them: created when they stand there now, removed when they no longer do, moved to
    // their configured Transitionable state (the last state by default) when a flag transitions them.
    // The candidates being created right now. UpdateQuestNpcs runs from several frames without one lock held across its
    // awaits (a kill's own publish, a peer's kill share, a minion kill), so two runs may both see a candidate missing:
    // the first claims it, a second skips it and marks the claim, and the claiming run looks at it again once its spawn
    // ends: it removes the NPC if a flag change took it away meanwhile, or tries once more if the spawn failed.
    sealed class NpcClaim { public bool Recheck; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<QuestNpc, NpcClaim> SpawningNpcs = new();

    public static async Task UpdateQuestNpcs(Player player, string why)
    {
        List<QuestNpc> candidates;
        lock (player.QuestNpcs) candidates = [.. player.QuestNpcs];
        string area = player.Layout.Id;
        bool Has(string f) => ClientHasQuestFlag(player, f);
        bool HasLeague(int f) => player.Character.HasLeagueQuestFlag(f);
        var quests = QuestsOf(player);
        bool Wanted(QuestNpc c) => c.Present(quests, Has, HasLeague) && KitavaActTen.PreFightNpcShown(player, c.Npc.Id);
        foreach (var c in candidates)
        {
            bool want = Wanted(c);
            bool transitioned;
            byte transitionState;
            lock (player.QuestNpcs)
            {
                transitioned = quests.NpcTransitioned(area, c.Npc.Id, Has) || quests.NpcFreed(area, c.Npc.Id, player.Character.KilledVarieties);
                transitionState = quests.Npcs(area).FirstOrDefault(r => r.NpcType == c.Npc.Id && r.TransitionedTo is not null
                    && (r.TransitionedBy is { } flag && Has(flag) || r.FreedBy is { } boss && player.Character.KilledVarieties.Contains(boss)))
                    ?.TransitionedTo ?? NpcTransitionStates(c.Npc);
            }
            bool transitionable = c.Npc.Components?.Contains("Transitionable") == true;
            if (want && c.Id == 0)
            {
                if (!ClaimSpawn(player, c, out var claim)) continue;
                bool replayEntrance = transitioned && why != "entering the area"
                    && quests.Npcs(area).Any(r => r.NpcType == c.Npc.Id
                        && r.ShownBy is not null && r.ShownBy == r.TransitionedBy);
                var npc = !transitionable ? c.Npc
                    : replayEntrance ? c.Npc with { TransitionState = 1 }
                    : transitioned ? c.Npc with { TransitionState = transitionState }
                    : c.RoomState ? c.Npc with { TransitionState = 1 } : c.Npc;
                var (failure, recheck) = await SpawnClaimed(player, c, npc, claim);
                if (failure is not null)
                {
                    // Another run skipped it while this spawn ran: for a player still here, remove what the failed spawn
                    // left if it is no longer wanted, or try once more so it is not missing until the next refresh. The
                    // first failure still propagates.
                    if (recheck && !player.Closed && !player.LeavingArea && !Wanted(c))
                        await RemoveQuestNpc(player, c, why + " (gone while it was created)");
                    else if (recheck && c.Id == 0 && !player.Closed && !player.LeavingArea && ClaimSpawn(player, c, out claim))
                    {
                        var (retryFailure, retryRecheck) = await SpawnClaimed(player, c, npc, claim);
                        if (retryFailure is not null)
                            Console.WriteLine($"[gateway] {player.Connection.Remote} quest npc {c.Npc.Name} ({c.Npc.Id}) failed again: {retryFailure.SourceException.Message}");
                        else if (retryRecheck && !player.Closed && !player.LeavingArea && !Wanted(c))
                            await RemoveQuestNpc(player, c, why + " (gone while it was created)");
                    }
                    failure.Throw();
                }
                if (player.Closed || player.LeavingArea) return;
                if (recheck && !Wanted(c))
                {
                    await RemoveQuestNpc(player, c, why + " (gone while it was created)");
                    continue;
                }
                if (c.Appears?.AdvanceOnAppearance == true || replayEntrance)
                {
                    SpawnedNpc? spawned;
                    lock (player.Npcs) spawned = player.Npcs.GetValueOrDefault(c.Id);
                    if (spawned is not null)
                        await StepNpcTransition(player, c.Id, spawned, "quest NPC entrance");
                }
                Console.WriteLine($"[gateway] {player.Connection.Remote} quest npc {c.Npc.Name} ({c.Npc.Id}) appears at ({c.X}, {c.Y}): {why}");
            }
            else if (!want && c.Id != 0) await RemoveQuestNpc(player, c, why);
            else if (!want) ClaimSpawn(player, c, out _, markOnly: true);
            else if (want && transitioned && transitionable)
            {
                byte last = transitionState;
                bool advance = false;
                lock (player.Npcs)
                {
                    if (player.Npcs.GetValueOrDefault(c.Id) is { } spawned && spawned.State < last)
                    {
                        spawned.State = last;
                        advance = true;
                    }
                }
                if (advance)
                {
                    int component = c.Npc.Components!.ToList().IndexOf("Transitionable");
                    await Private(player, () => SendWorldRecord(player, c.Id, InstanceEntities.TransitionableUpdate(c.Id, (byte)component, last),
                        $"0x02bc quest npc 0x{c.Id:x} {c.Npc.Name} transitions to state {last}: {why}"));
                }
            }
        }
    }

    // Claims c for this run's spawn, or, if another run is creating it, marks that run's claim and returns false
    // (markOnly only marks). The claim is taken and read under the candidates' lock, so a mark is never lost.
    static bool ClaimSpawn(Player player, QuestNpc c, out NpcClaim claim, bool markOnly = false)
    {
        lock (player.QuestNpcs)
        {
            if (SpawningNpcs.TryGetValue(c, out var other))
            {
                other.Recheck = true;
                claim = other;
                return false;
            }
            claim = new();
            if (markOnly || c.Id != 0) return false;
            SpawningNpcs.Add(c, claim);
            return true;
        }
    }

    // Spawns a claimed candidate and releases the claim, returning the spawn's failure (not thrown here) and whether
    // another run marked it meanwhile. A spawn that failed after it put the NPC in player.Npcs (RegisterPlayerCollision)
    // left it on the client: the candidate keeps that id, so a retry or a later refresh makes no second copy.
    static async Task<(System.Runtime.ExceptionServices.ExceptionDispatchInfo? Failure, bool Recheck)> SpawnClaimed(
        Player player, QuestNpc c, NpcCatalog.Npc npc, NpcClaim claim)
    {
        uint id;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        try { id = await SpawnNpc(player, npc, c.X, c.Y, c.Angle); }
        catch (Exception e)
        {
            failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e);
            HashSet<uint> owned;
            lock (player.QuestNpcs) owned = [.. player.QuestNpcs.Select(q => q.Id)];
            lock (player.Npcs)
                id = player.Npcs.FirstOrDefault(p => ReferenceEquals(p.Value.Npc, npc) && p.Value.X == c.X && p.Value.Y == c.Y
                    && !owned.Contains(p.Key)).Key;
        }
        lock (player.QuestNpcs)
        {
            SpawningNpcs.Remove(c);
            c.Id = id;
            return (failure, claim.Recheck);
        }
    }

    static async Task RemoveQuestNpc(Player player, QuestNpc c, string why)
    {
        uint id;
        lock (player.QuestNpcs) { id = c.Id; c.Id = 0; }
        if (id == 0) return;
        lock (player.Npcs) player.Npcs.Remove(id);
        player.RemoveBlocker(id);
        if (player.TalkingTo == id)
        {
            player.TalkingTo = 0;
            player.InNpcTalk = false;
            await Send(player, InstanceNpcs.Talk(0), $"0x0084 close dialogue for despawning quest npc 0x{id:x} {c.Npc.Name}");
        }
        await Private(player, async () =>
        {
            if (c.Npc.Components?.ToList().IndexOf("MinimapIcon") is int miIdx and >= 0)
                await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx), null);
            await Game.SendWorldRemoval(player, id, $"0x02bd quest npc 0x{id:x} {c.Npc.Name} goes: {why}");
        });
    }

    // The boss turned into the NPC that appeared (Quests.AppearsRule.ReplacesBody: Piety, the Abomination): its body leaves
    // instead of lying under her, as BossForms.Finish removes a form's body.
    static async Task RemoveReplacedBody(Player player, GameArea area, InstanceState? instance, AreaFrames frames, SpawnedMonster m)
    {
        uint id = area.Monsters.FirstOrDefault(p => ReferenceEquals(p.Value, m)).Key;
        if (id == 0 || !m.Dead) return;
        m.CorpseConsumed = true;
        area.Monsters.Remove(id);
        instance?.World?.MonsterOrigins.TryRemove(id, out _);
        if (ReferenceEquals(player.Area, area)) player.ReleaseCorpseBody(id, m);
        foreach (var peer in frames.Players())
            if (ReferenceEquals(peer.Area, area)) peer.ReleaseCorpseBody(id, m);
        Player? viewer = !player.Closed && !player.LeavingArea && !player.Connection.WorldOutput.Closed
            && ReferenceEquals(player.Area, area)
            ? player
            : instance is not null && LiveAreaPlayer(player, instance) is { } live
                && ReferenceEquals(live.Area, area) && !live.Connection.WorldOutput.Closed
                ? live : null;
        if (CurrentGameWork && viewer is not null)
            await SendWorldRemoval(viewer, id, $"0x02bd {m.Label}'s body leaves: the NPC it turned into stands there");
        else
            area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
    }

    // A monster died: the NPCs that appear where it fell (Quests.AppearsRule: Sin beside each god).
    public static async Task QuestNpcsAppear(Player player,
        MonsterCatalog.Variety variety, (int X, int Y) at)
    {
        var instance = player.Instance;
        instance.RememberPosition(NpcAppearanceKey(variety.Id), at);
        await Show(player);
        foreach (var peer in instance.Presence.PlayersExcept(player.Id))
            if (peer is { Closed: false, LeavingArea: false, Connection.PlayerSent: true } other
                && ReferenceEquals(other.Instance, instance))
                other.KillShares.Enqueue(_ =>
                    !other.Closed && !other.LeavingArea && ReferenceEquals(other.Instance, instance)
                        ? Show(other) : Task.CompletedTask);

        async Task Show(Player viewer)
        {
            string area = viewer.Layout.Id;
            foreach (var rule in QuestsOf(viewer).AppearOnKill(area, variety.Id))
            {
                if (Npcs.Find(rule.NpcType) is not { Supported: true } npc || npc.Id != rule.NpcType)
                {
                    Console.WriteLine($"[gateway] {viewer.Connection.Remote} {rule.NpcType}: unknown or unsupported NPC");
                    continue;
                }
                if (rule.NpcType == "Metadata/NPC/Act4/PietyBelly" && variety.Id == "Metadata/Monsters/Axis/PietyBeastBoss")
                {
                    // 3.6.3: Piety reappears 2.1 s after the beast falls in Transitionable state 1 (untransform_defeated),
                    // stepping 1 -> 2 (PietyCorruptUntransform1) about 5.8 s later.
                    bool SamePietyContext() => CurrentGameWork && !viewer.Closed && !viewer.LeavingArea
                        && ReferenceEquals(viewer.Instance, instance) && viewer.Layout.Id == area;
                    _ = RestorePiety();
                    async Task RestorePiety()
                    {
                        try
                        {
                            await AreaDelay(viewer, 2.1);
                            if (!SamePietyContext()) return;
                            var (x, y) = viewer.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? viewer.Layout.Near(at) : at;
                            var appearing = AppearingNpc(area, rule, npc with { TransitionState = 1 }, x, y);
                            lock (viewer.QuestNpcs)
                            {
                                if (!SamePietyContext() || viewer.QuestNpcs.Any(c => c.Npc.Id == rule.NpcType && (c.Appears is not null || c.Id != 0))) return;
                                viewer.QuestNpcs.Add(appearing);
                            }
                            await UpdateQuestNpcs(viewer, $"{variety.Name} died (Piety Belly)");
                            uint pid = appearing.Id;
                            if (pid == 0 || !SamePietyContext()) return;
                            await AreaDelay(viewer, 5.8);
                            // A later visit or respawn can put another Piety in the same instance.
                            if (!SamePietyContext()) return;
                            lock (viewer.QuestNpcs)
                                if (appearing.Id != pid || !viewer.QuestNpcs.Contains(appearing)) return;
                            SpawnedNpc? spawned;
                            lock (viewer.Npcs) spawned = viewer.Npcs.GetValueOrDefault(pid);
                            if (spawned is not null && spawned.Npc.Id == rule.NpcType)
                                await StepNpcTransition(viewer, pid, spawned, "Piety untransform (PietyCorruptUntransform1)");
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                            or SocketException or OperationCanceledException) { }
                    }
                    continue;
                }
                lock (viewer.QuestNpcs)
                {
                    if (viewer.QuestNpcs.Any(c => c.Npc.Id == rule.NpcType && (c.Appears is not null || c.Id != 0))) continue;
                    var (x, y) = viewer.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? viewer.Layout.Near(at) : at;
                    viewer.QuestNpcs.Add(AppearingNpc(area, rule, npc, x, y));
                }
            }
            await UpdateQuestNpcs(viewer, $"{variety.Name} died");
        }
    }
}
