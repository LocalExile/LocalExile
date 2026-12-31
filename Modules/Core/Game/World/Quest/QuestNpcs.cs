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

    internal const double PantheonSinEntranceSeconds = 13.02;
    const double UnholyTrioSinEntranceSeconds = 6.73;

    const string SilkSinsArea = "2_7_5_1";
    const string SilkSinsNpc = "Metadata/NPC/Act7/SilkSins";
    const ushort SilkSinsNpcRowFallback = 230;
    const ushort SilkSinsIntroAudioRowFallback = 1561;

    internal static string SinEntranceCompletedFlag(string npcType) =>
        Quests.InstanceFlag("sin-entrance-done:" + npcType);

    static (double ArriveDelaySeconds, double CompleteAfterCreateSeconds)? SinEntranceTiming(string npcType) => npcType switch
    {
        // Unholy Trio Sins (SinBossNoPantheon.ot: entrance_no_soul_01, 6.73 s after creation).
        "Metadata/NPC/Act6/SinShavronne" => (0.86, UnholyTrioSinEntranceSeconds),
        "Metadata/NPC/Act7/SinMaligaro" => (1.02, UnholyTrioSinEntranceSeconds),
        "Metadata/NPC/Act8/SinDoedre" => (1.02, UnholyTrioSinEntranceSeconds),
        // Pantheon god Sins (SinBossDeathParent.ot: entrance_01 + absorb.ao + SinFinisher1/2, 13.02 s after creation).
        "Metadata/NPC/Act6/SinTukohama"
            or "Metadata/NPC/Act6/SinAbberath"
            or "Metadata/NPC/Act6/SinRyslatha"
            or "Metadata/NPC/Act6/SinBrineKing"
            or "Metadata/NPC/Act7/SinRalakesh"
            or "Metadata/NPC/Act7/SinGruthkul"
            or "Metadata/NPC/Act7/SinArakaali"
            or "Metadata/NPC/Act8/SinYugul"
            or "Metadata/NPC/Act8/SinSolarisLunaris"
            or "Metadata/NPC/Act9/SinGarukhan"
            or "Metadata/NPC/Act9/SinShakari" => (0.0, PantheonSinEntranceSeconds),
        _ => null,
    };

    static string NpcAppearanceKey(string variety) => "quest-npc-kill:" + variety;

    static string SilkSinsIntroFlag(string characterName) =>
        Quests.InstanceFlag($"silk-sins-intro:{characterName}");

    /// <summary>Chamber of Sins Level 1 (2_7_5_1): plays Silk's greeting (<c>SilkIntro</c>, NPCTextAudio 1561) once per
    /// player per instance when Silk is present (<c>a7q3-SpawnSilk</c> and not <c>a7q1-UsedKey</c>) and within sight.</summary>
    internal static async Task CheckSilkSinsIntro(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        if (player.Layout.Id != SilkSinsArea || player.Instance is not { } instance || !HasQuestObjectsModule(player)) return;
        if (!ClientHasQuestFlag(player, "a7q3-SpawnSilk") || ClientHasQuestFlag(player, "a7q1-UsedKey")) return;
        string spokenFlag = SilkSinsIntroFlag(CharacterName(player));
        if (instance.HasState(spokenFlag)) return;
        uint silkId = 0;
        int sx = 0, sy = 0;
        lock (player.Npcs)
        {
            foreach (var (id, npc) in player.Npcs)
            {
                if (!string.Equals(npc.Npc.Id, SilkSinsNpc, StringComparison.Ordinal)) continue;
                silkId = id;
                sx = npc.X;
                sy = npc.Y;
                break;
            }
        }
        if (silkId == 0) return;
        var at = player.Walk.Position(AreaTime(player));
        if (Dist(at, (sx, sy)) > Quests.SightRange) return;
        if (!instance.SetState(spokenFlag)) return;
        ushort npcRow = VoiceLines.NpcRow(SilkSinsNpc) ?? SilkSinsNpcRowFallback;
        ushort audioRow = VoiceLines.Row("SilkIntro") ?? SilkSinsIntroAudioRowFallback;
        await Send(player, InstanceNpcs.TextAudio(silkId, npcRow, audioRow, delayMs: 0, mode: 2),
            $"0x01c7 SilkSins intro 0x{silkId:x} (NPCs {npcRow}, NPCTextAudio {audioRow})");
    }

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
    public static async Task UpdateQuestNpcs(Player player, string why)
    {
        List<QuestNpc> candidates;
        lock (player.QuestNpcs) candidates = [.. player.QuestNpcs];
        string area = player.Layout.Id;
        bool Has(string f) => ClientHasQuestFlag(player, f);
        bool HasLeague(int f) => player.Character.HasLeagueQuestFlag(f);
        var quests = QuestsOf(player);
        bool Wanted(QuestNpc c) => c.Present(quests, Has, HasLeague) && KitavaActTen.PreFightNpcShown(player, c.Npc.Id);
        (bool, byte) TransitionOf(QuestNpc c)
        {
            lock (player.QuestNpcs)
                return (quests.NpcTransitioned(area, c.Npc.Id, Has)
                        || quests.NpcFreed(area, c.Npc.Id, player.Character.KilledVarieties),
                    quests.Npcs(area).FirstOrDefault(r => r.NpcType == c.Npc.Id && r.TransitionedTo is not null
                        && (r.TransitionedBy is { } flag && Has(flag)
                            || r.FreedBy is { } boss && player.Character.KilledVarieties.Contains(boss)))
                        ?.TransitionedTo ?? NpcTransitionStates(c.Npc));
        }
        foreach (var c in candidates)
        {
            bool want = Wanted(c);
            var (transitioned, transitionState) = TransitionOf(c);
            bool transitionable = c.Npc.Components?.Contains("Transitionable") == true;
            if (want && c.Id == 0)
            {
                bool replayEntrance = transitioned && why != "entering the area"
                    && quests.Npcs(area).Any(r => r.NpcType == c.Npc.Id
                        && r.ShownBy is not null && r.ShownBy == r.TransitionedBy);
                var npc = !transitionable ? c.Npc
                    : replayEntrance ? c.Npc with { TransitionState = 1 }
                    : transitioned ? c.Npc with { TransitionState = transitionState }
                    : c.RoomState ? c.Npc with { TransitionState = 1 } : c.Npc;
                // Several runs of UpdateQuestNpcs can be under way at once (a kill's own publish, a peer's kill share,
                // a minion kill), with no lock held across their awaits, so two may both see a candidate missing: the
                // first claims it and the second skips it instead of creating it twice. The claim is on the candidate,
                // which a module reload keeps, and is taken in one step with the id check. A run that finds it no
                // longer wanted while it is created leaves it: the claiming run looks again once its id is set.
                lock (player.QuestNpcs)
                {
                    if (c.Id != 0 || c.Creating) continue;
                    c.Creating = true;
                }
                uint id;
                try
                {
                    id = await SpawnNpc(player, npc, c.X, c.Y, c.Angle);
                    lock (player.QuestNpcs) c.Id = id;
                }
                finally { lock (player.QuestNpcs) c.Creating = false; }
                if (player.Closed || player.LeavingArea) return;
                // Flags that took it away while it was created: their own refresh saw no id yet, or it removed it
                // already.
                if (!Wanted(c))
                {
                    await RemoveQuestNpc(player, c, why + " (gone while it was created)");
                    continue;
                }
                if (c.Appears?.AdvanceOnAppearance == true || replayEntrance)
                {
                    SpawnedNpc? spawned;
                    lock (player.Npcs) spawned = player.Npcs.GetValueOrDefault(id);
                    if (spawned is not null)
                        await StepNpcTransition(player, id, spawned, "quest NPC entrance");
                    if (player.Closed || player.LeavingArea) return;
                    // Flags that took it away during the entrance step.
                    if (!Wanted(c))
                    {
                        await RemoveQuestNpc(player, c, why + " (gone while it was created)");
                        continue;
                    }
                }
                else if (c.Appears is not null && SinEntranceTiming(c.Npc.Id) is not null
                    && npc.TransitionState >= NpcTransitionStates(c.Npc)
                    && c.Npc.Components?.ToList().IndexOf("InteractionAction") is int iaIdx and >= 0)
                {
                    await Private(player, () => SendWorldRecord(player, id,
                        InstanceEntities.ComponentUpdate(id, (byte)iaIdx, [1]),
                        $"0x02bc quest npc 0x{id:x} {c.Npc.Name} InteractionAction → 1 ({why})"));
                    if (player.Closed || player.LeavingArea) return;
                }
                Console.WriteLine($"[gateway] {player.Connection.Remote} quest npc {c.Npc.Name} ({c.Npc.Id}) appears at ({c.X}, {c.Y}): {why}");
                // Flags that transitioned it while it was created: their own refresh skipped the claimed candidate, so
                // it moves on here. Without such a flag it stays where its creation or its one entrance step put it.
                var now = TransitionOf(c);
                if (now == (transitioned, transitionState)) continue;
                (transitioned, transitionState) = now;
            }
            else if (!want)
            {
                await RemoveQuestNpc(player, c, why);
                continue;
            }
            if (want && transitioned && transitionable)
            {
                byte last = transitionState;
                bool advance = false;
                // The id as it is now: a removal that ran during an await above has cleared it (RemoveQuestNpc).
                uint id;
                lock (player.QuestNpcs) id = c.Id;
                lock (player.Npcs)
                {
                    if (id != 0 && player.Npcs.GetValueOrDefault(id) is { } spawned && spawned.State < last)
                    {
                        spawned.State = last;
                        advance = true;
                    }
                }
                if (advance)
                {
                    int component = c.Npc.Components!.ToList().IndexOf("Transitionable");
                    await Private(player, () => SendWorldRecord(player, id,
                        InstanceEntities.TransitionableUpdate(id, (byte)component, last),
                        $"0x02bc quest npc 0x{id:x} {c.Npc.Name} transitions to state {last}: {why}"));
                }
            }
        }
    }

    // Removes a quest NPC the player sees; the id is taken under the QuestNpcs lock, so two runs remove it once.
    static async Task RemoveQuestNpc(Player player, QuestNpc c, string why)
    {
        uint id;
        lock (player.QuestNpcs) { id = c.Id; c.Id = 0; }
        if (id == 0) return;
        lock (player.Npcs) player.Npcs.Remove(id);
        player.RemoveBlocker(id);
        if (EndNpcTalk(player, id))
        {
            await Send(player, InstanceNpcs.Talk(0),
                $"0x0084 close dialogue for despawning quest npc 0x{id:x} {c.Npc.Name}");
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

    static async Task CompleteSinNpcEntrance(Player viewer, uint sid, SpawnedNpc spawned, string why)
    {
        byte last = NpcTransitionStates(spawned.Npc);
        lock (viewer.Npcs)
        {
            if (spawned.State >= last) return;
            spawned.State = last;
        }
        int ia = spawned.Npc.Components?.ToList().IndexOf("InteractionAction") ?? -1;
        int tr = spawned.Npc.Components?.ToList().IndexOf("Transitionable") ?? -1;
        await Private(viewer, async () =>
        {
            if (ia >= 0)
                await SendWorldRecord(viewer, sid, InstanceEntities.ComponentUpdate(sid, (byte)ia, [1]),
                    $"0x02bc quest npc 0x{sid:x} {spawned.Npc.Name} InteractionAction → 1 ({why})");
            if (tr >= 0)
                await SendWorldRecord(viewer, sid, InstanceEntities.TransitionableUpdate(sid, (byte)tr, last),
                    $"0x02bc quest npc 0x{sid:x} {spawned.Npc.Name} transitions to state {last} ({why})");
        });
    }

    static async Task CompleteSinEntranceAfterDelay(Player viewer, InstanceState instance, string area,
        QuestNpc appearing, uint sid, double completeDelay)
    {
        bool SameSinContext() => CurrentGameWork && !viewer.Closed && !viewer.LeavingArea
            && ReferenceEquals(viewer.Instance, instance) && viewer.Layout.Id == area;
        try
        {
            await AreaDelay(viewer, completeDelay);
            if (!CurrentGameWork) return;
            instance.SetState(SinEntranceCompletedFlag(appearing.Npc.Id));
            if (!SameSinContext()) return;
            lock (viewer.QuestNpcs)
                if (appearing.Id != sid || !viewer.QuestNpcs.Contains(appearing)) return;
            SpawnedNpc? spawned;
            lock (viewer.Npcs) spawned = viewer.Npcs.GetValueOrDefault(sid);
            if (spawned is not null && spawned.Npc.Id == appearing.Npc.Id)
                await CompleteSinNpcEntrance(viewer, sid, spawned, "Sin entrance complete");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
            or SocketException or OperationCanceledException) { }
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
            List<(QuestNpc Appearing, double CompleteDelay)>? pendingSinCompletions = null;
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
                if (SinEntranceTiming(rule.NpcType) is var (arriveDelay, completeDelay))
                {
                    if (arriveDelay > 0)
                    {
                        // Unholy Trio Sins arrive ~1 s after boss death without delaying kill commit or loot.
                        bool SameSinContext() => CurrentGameWork && !viewer.Closed && !viewer.LeavingArea
                            && ReferenceEquals(viewer.Instance, instance) && viewer.Layout.Id == area;
                        _ = StageSinAppearance();
                        async Task StageSinAppearance()
                        {
                            try
                            {
                                await AreaDelay(viewer, arriveDelay);
                                if (!SameSinContext()) return;
                                bool completed = instance.HasState(SinEntranceCompletedFlag(rule.NpcType));
                                byte initialState = completed ? NpcTransitionStates(npc) : (byte)1;
                                var (x, y) = viewer.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? viewer.Layout.Near(at) : at;
                                var appearing = AppearingNpc(area, rule, npc with { TransitionState = initialState }, x, y);
                                lock (viewer.QuestNpcs)
                                {
                                    if (!SameSinContext() || viewer.QuestNpcs.Any(c => c.Npc.Id == rule.NpcType && (c.Appears is not null || c.Id != 0))) return;
                                    viewer.QuestNpcs.Add(appearing);
                                }
                                await UpdateQuestNpcs(viewer, $"{variety.Name} died ({npc.Name} arrives)");
                                uint sid;
                                lock (viewer.QuestNpcs) sid = appearing.Id;
                                if (sid == 0 || completed || !SameSinContext()) return;
                                await CompleteSinEntranceAfterDelay(viewer, instance, area, appearing, sid, completeDelay);
                            }
                            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
                                or SocketException or OperationCanceledException) { }
                        }
                        continue;
                    }
                    bool alreadyDone = instance.HasState(SinEntranceCompletedFlag(rule.NpcType));
                    byte startState = alreadyDone ? NpcTransitionStates(npc) : (byte)1;
                    lock (viewer.QuestNpcs)
                    {
                        if (viewer.QuestNpcs.Any(c => c.Npc.Id == rule.NpcType && (c.Appears is not null || c.Id != 0))) continue;
                        var (x, y) = viewer.Layout.Walkable is { } walks && !walks(at.X, at.Y) ? viewer.Layout.Near(at) : at;
                        var appearing = AppearingNpc(area, rule, npc with { TransitionState = startState }, x, y);
                        viewer.QuestNpcs.Add(appearing);
                        if (!alreadyDone) (pendingSinCompletions ??= []).Add((appearing, completeDelay));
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
            if (pendingSinCompletions is not null)
                foreach (var (appearing, completeDelay) in pendingSinCompletions)
                {
                    uint sid;
                    lock (viewer.QuestNpcs) sid = appearing.Id;
                    if (sid != 0) _ = CompleteSinEntranceAfterDelay(viewer, instance, area, appearing, sid, completeDelay);
                }
        }
    }
}
