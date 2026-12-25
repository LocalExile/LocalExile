using System.Buffers.Binary;
using System.Globalization;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using static GameServer.Modules.Betrayal.BetrayalBoard;
using static GameServer.Modules.Betrayal.BetrayalTables;

namespace GameServer.Modules.Betrayal;

internal static class Investigation
{
    public const ushort RequestId = 0x024c, ChooseId = 0x0249;
    const byte Window = 0x1f;
    internal const string Jun = "Metadata/Monsters/LeagueBetrayal/MasterNinjaCop";
    internal const string CatarinaJun = Jun + "Catarina";
    const string JunKey = "Betrayal.master";
    const string JunPendingPrefix = "pending:";
    const long JunPendingTimeoutMs = 30_000;
    const double JunRelocateMaxDistance = 120;
    const int SyndicateLeader = 593, Safehouse = 597;
    internal const int FirstFortInterrogated = 94, SeenJanus = 594, LeaderIntelligence = 596;

    // The board reader copies one fixed block. No counts or compact integers. Relationship order follows slots.
    internal static byte[] Packet(BetrayalBoard board)
    {
        byte[] data = new byte[InstanceBetrayal.BoardLength];
        for (int i = 0; i < 4; i++)
        {
            var job = (Job)(i + 1);
            int at = i * 6;
            data[at] = (byte)board.Intelligence.GetValueOrDefault(job);
            data[at + 1] = (byte)(board.Leaders.GetValueOrDefault(job) << 3);
            if (board.Areas.TryGetValue(job, out var progress))
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 2, 2),
                    (ushort)Math.Clamp(progress.Total, 0, ushort.MaxValue));
                data[at + 4] = (byte)Math.Clamp(progress.Count, 0, byte.MaxValue);
                data[at + 5] = (byte)Math.Clamp(progress.Highest, 0, byte.MaxValue);
            }
        }
        // Persistent 14-slot order: legacy boards migrate from sorted rows, and reserve replacements substitute in place
        // so unrelated members and the relationship triangle keep their slot positions.
        var rows = board.OrderedSlots();
        for (int i = 0; i < rows.Length; i++)
        {
            var member = board.Roster[rows[i]];
            int at = 0x18 + 9 * i;
            data[at] = (byte)rows[i];
            for (int k = 0; k < member.Equipment.Length; k++) data[at + 1 + k] = (byte)member.Equipment[k];
            data[at + 6] = (byte)((int)member.Job << 4 | member.Rank);
            data[at + 7] = (byte)(member.Known ? 1 : 0);
            for (int j = 0; j < i; j++)
            {
                int pair = i * (i - 1) / 2 + j;
                data[0xa1 + pair / 4] |= (byte)((int)board.Link(rows[i], rows[j]) << (pair % 4 * 2));
            }
        }
        for (int i = 0; i < board.Prison.Count; i++)
        {
            var p = board.Prison[i];
            data[0x96 + i * 2] = (byte)(p.Turns << 5 | p.Row);
            data[0x97 + i * 2] = (byte)((int)p.Job << 5 | p.Intelligence);
        }
        return InstanceBetrayal.Board(data);
    }

    internal static byte[] ChoicePacket(Offer offer) => new LoginWriter().U16(0x0248)
        .U8((byte)offer.Row).U8((byte)offer.Other).U8((byte)offer.Action).U8((byte)offer.Job).ToArray();

    internal static Choice? Reply(byte[] bytes, Offer offer) => bytes switch
    {
        [_, _, var row, 1, 0] when row == offer.Row && offer.Action == Choice.ExecuteSafehouse => Choice.ExecuteSafehouse,
        _ when offer.Action == Choice.ExecuteSafehouse => null,
        [_, _, var row, 1, 0] when row == offer.Row => Choice.Interrogate,
        [_, _, var row, 0, 1] when row == offer.Row => Choice.Release,
        [_, _, var row, 0, 0] when row == offer.Row => offer.Action,
        _ => null,
    };

    /// <summary>Automatic area-entry sync: sends 0x0252 safehouse availability once area ownership, quest flags
    /// and board progress have been restored.</summary>
    internal static async Task SyncEntry(Player player)
    {
        if (player.Closed || player.LeavingArea || Candidates.Count != Slots) return;
        var board = Load(player);
        if (board.Roster.Count != Slots) return;
        var access = InstanceBetrayal.Availability(await Safehouses.AvailabilityValues(player, board));
        if (player.Closed || player.LeavingArea) return;
        await Send(player, access, "0x0252 Safehouse access by division");
    }

    internal static async Task<bool> Show(Player player, BetrayalBoard? board = null)
    {
        if (player.Closed || player.LeavingArea || Candidates.Count != Slots) return false;
        board ??= Load(player);
        if (board.Roster.Count != Slots) return false;
        var access = InstanceBetrayal.Availability(await Safehouses.AvailabilityValues(player, board));
        if (player.Closed || player.LeavingArea) return false;
        await Send(player, Packet(board), $"0x024a Syndicate Investigation revision {board.Revision}");
        await Send(player, access, "0x0252 Safehouse access by division");
        return true;
    }

    public static async Task<bool> OnNpcOption(NpcOption talk)
    {
        var player = talk.Player;
        if (!talk.Script.Contains("BetrayalTraitorsWindow", StringComparison.Ordinal)) return false;
        // The tutorial replies to Jun with 0x0082 option 7 (NPCTalk 1916) as the board closes.
        // Keep the original conversation for its normal availability and finish-script checks.
        bool tutorial = talk.Row == 1915;
        var instance = player.Instance;
        if (!tutorial) await WorldOf(player).NpcClose("0x0084 close Jun dialogue for Investigation");
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return true;
        var board = Load(player);
        await Progress(player, board);
        if (await Show(player, board))
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return true;
            // A map that is gone still owes its choices: Jun presents the next one instead of the plain board.
            if (!tutorial && await BetrayalReceipts.Offer(player, board)) return true;
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)) return true;
            await Send(player, InstanceWaypoints.OpenUi(Window, tutorial ? 1u : 0u), "0x007b BetrayalTraitorsWindow");
        }
        return true;
    }

    internal static async Task<bool> OnRulesetEvent(Player player, uint id, SpawnedNpc npc, NpcCatalog.Talk talk, string name)
    {
        if (name != "jun_tutorial_complete" || npc.Npc.Id != Jun || talk.Row is not (1916 or 1918)) return false;
        if (!player.Character.LeagueQuestFlags.Contains(BetrayalEncounter.JunTutorialCompleteLeagueFlag))
            await SetLeagueQuestFlags(player, [BetrayalEncounter.JunTutorialCompleteLeagueFlag]);
        return true;
    }

    // LeagueQuestFlags: Defeated<Member>Rank1/2/3 in BetrayalTargets, and the four
    // CompletedBetrayal* flags. Job order differs from flag order for Research and Intervention.
    internal static int? DefeatFlag(Member member) => member.Rank is >= 1 and <= 3
        ? ClientTables.Table("BetrayalTargets").Row(member.Row)?.IntOrNull($"__col{12 + member.Rank}") : null;

    internal static int CompletedFlag(Job job) => job switch
    {
        Job.Transportation => 589, Job.Research => 590, Job.Intervention => 591, _ => 0,
    };

    // QuestStates 1132–1133 require the campaign fort. The Ruthless variant
    // (1134–1135, flag 989) accepts any Syndicate member in the desert.
    internal static bool CampaignCredit(string area, bool map, bool ruthless, Job job) =>
        !map && area is "2_9_3" or "2_9_5" && (job == Job.Fortification || ruthless);

    internal static Task MarkField(Player p, Job job) => Mark(p, CompletedFlag(job),
        CampaignCredit(p.Layout.Id, MapRunOf(p) != null, LeagueFor(p).HardMode, job)
            ? BetrayalEncounter.CampaignCompleteLeagueFlag : null);

    internal static Task Mark(Player player, params int?[] flags)
    {
        int[] add = [.. flags.OfType<int>().Where(f => f > 0 && !player.Character.LeagueQuestFlags.Contains(f)).Distinct()];
        return add.Length == 0 ? Task.CompletedTask : SetLeagueQuestFlags(player, add);
    }

    // NPCTalk itself writes the vault revelation (595) and the individual heard flags, including 96-102.
    internal static async Task Progress(Player player, BetrayalBoard board, bool safehouseCleared = false)
    {
        var flags = new List<int>();
        if (Targets.Any(m => m.Id == "Janus" && board.Roster.GetValueOrDefault(m.Row)?.Known == true)) flags.Add(SeenJanus);
        if (board.Intelligence.Values.Any(n => n >= 100)) flags.Add(Safehouse);
        if (safehouseCleared) flags.Add(LeaderIntelligence);
        if (player.Layout.Id == "BetrayalMastermindFight") flags.AddRange([LeaderIntelligence, SyndicateLeader]);
        flags.RemoveAll(player.Character.LeagueQuestFlags.Contains);
        if (flags.Count > 0) await SetLeagueQuestFlags(player, flags);
    }

    // Jun's gossip is filtered before opening the Investigation. Restore old boards on entry
    // and recognise a carried Syndicate Medallion (MapDeviceRecipes.MastermindsLair).
    internal static bool InTownOrHideout(Player player) => player.Layout.Hash is 0x23f3 or 0xf580 or 0xb4e7
        || HideoutCatalog.ByArea(player.Layout.Hash) != null;

    internal static bool InHub(Player player) => InTownOrHideout(player) || player.Layout.Id == "2_9_4";

    internal static async Task EnterHub(Player player)
    {
        if (!InHub(player)) return;
        var known = player.Character.LeagueQuestFlags;
        if (!known.Contains(SyndicateLeader) && ItemsFor(player).ById(BetrayalRewards.Key) is { } key
            && ItemsOf(player).Items(PlayerInventories.MainInventory).Any(i => i.Item.TypeHash == key.Hash))
            await Mark(player, SyndicateLeader);
        if (!known.Contains(SeenJanus) || !known.Contains(Safehouse))
            await Progress(player, Load(player));
    }

    internal static bool RegisterJun(Player player)
    {
        if (!player.Instance.ContentState.TryGetValue(JunKey, out var text)
            || !uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id)
            || !player.Area.Monsters.TryGetValue(id, out var body) || body.Dead
                || body.Variety?.Id is not (Jun or CatarinaJun)
            || Npcs.Find(body.Variety.Id) is not { } npc)
            return false;
        var at = body.Walk.Position(AreaTime(player));
        lock (player.Npcs) player.Npcs[id] = new SpawnedNpc(npc, at.X, at.Y)
            { MonsterBodySize = Math.Clamp(body.Variety.ObjectSize - 1, 0, 127) };
        return true;
    }

    static bool IsActivePending(string text)
    {
        if (!text.StartsWith(JunPendingPrefix, StringComparison.Ordinal)) return false;
        int sep = text.LastIndexOf(':');
        if (sep <= JunPendingPrefix.Length
            || !long.TryParse(text.AsSpan(sep + 1), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out long at))
            return false;
        long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - at;
        return age >= 0 && age < JunPendingTimeoutMs;
    }

    static string NewPendingToken() =>
        string.Create(CultureInfo.InvariantCulture,
            $"{JunPendingPrefix}{Guid.NewGuid():N}:{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");

    public static Task BringJun(Player player, BetrayalRun run) => TryBringJun(player, run);

    internal static async Task<bool> TryBringJun(Player player, BetrayalRun run)
    {
        string actor = run.Plan.MastermindStage == 2 ? CatarinaJun : Jun;
        if (Monsters.Find(actor) is not { Supported: true } variety) return true;
        if (player.Instance is not { } instance) return false;
        var area = instance.World.Area;
        if (area.Driven && !area.Owned) return false;
        var state = instance.ContentState;
        var cell = run.ChoiceCell ?? run.Plan.MemberCell;
        var at = player.Layout.Near((cell.X + 8, cell.Y - 4));
        string? token = null;
        uint replaceId = 0, relocateId = 0;
        double relocateDist = 0;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (!state.TryGetValue(JunKey, out var current))
            {
                string claim = NewPendingToken();
                if (state.TryAdd(JunKey, claim)) { token = claim; break; }
                continue;
            }
            if (IsActivePending(current)) return false;
            if (uint.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint existingId)
                && area.Monsters.TryGetValue(existingId, out var existing)
                && !existing.Dead && existing.Variety?.Id == actor)
            {
                var oldAt = existing.Walk.Position(AreaTime(player));
                double dist = double.Hypot(oldAt.X - at.X, oldAt.Y - at.Y);
                if (dist <= JunRelocateMaxDistance
                    && BetrayalEncounter.InLaboratory(player, oldAt)
                        == BetrayalEncounter.InLaboratory(player, at))
                {
                    string relocateClaim = NewPendingToken();
                    if (state.TryUpdate(JunKey, relocateClaim, current))
                    {
                        token = relocateClaim;
                        relocateId = existingId;
                        relocateDist = dist;
                        break;
                    }
                    continue;
                }
                string claim = NewPendingToken();
                if (state.TryUpdate(JunKey, claim, current)) { token = claim; replaceId = existingId; break; }
                continue;
            }
            // Stale reservation (empty, timed-out pending, dead/missing entity, or different variety): reclaim it.
            string reclaim = NewPendingToken();
            if (state.TryUpdate(JunKey, reclaim, current)) { token = reclaim; break; }
        }
        if (token is null) return false;

        if (relocateId != 0)
        {
            bool committed = false;
            bool missingOrDead = false;
            Player? teleportCarrier = null;
            try
            {
                if (relocateDist > 20)
                {
                    foreach (var member in BetrayalEncounter.Clients(player))
                    {
                        if (member.TalkingTo != relocateId) continue;
                        member.TalkingTo = 0;
                        member.InNpcTalk = false;
                        try
                        {
                            await Send(member, InstanceNpcs.Talk(0),
                                $"0x0084 close dialogue for relocating Jun 0x{relocateId:x}");
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException
                            or System.Net.Sockets.SocketException
                            && BetrayalEncounter.IsDisconnected(member))
                        { }
                    }
                }
                if (area.Driven && !area.Owned) return false;
                if (!area.Monsters.TryGetValue(relocateId, out var currentBody)
                    || currentBody.Dead || currentBody.Variety?.Id != actor)
                {
                    missingOrDead = true;
                    return false;
                }
                var carrier = LiveAreaPlayer(player, instance);
                if (carrier is null) return false;
                // Commit CAS before mutating live entity coordinates or emitting Teleport so a lost
                // race never desynchronizes the instance's live Jun entity.
                if (!state.TryUpdate(JunKey, relocateId.ToString(CultureInfo.InvariantCulture), token))
                    return false;
                committed = true;
                using (ProjectileMutation(carrier))
                    currentBody.Walk.Teleport(at.X, at.Y, ProjectileWorldTime(carrier));
                if (instance.World.MonsterOrigins.TryGetValue(relocateId, out var origin))
                    instance.World.MonsterOrigins[relocateId] = origin with
                    {
                        Object = origin.Object with { GridX = at.X, GridY = at.Y },
                    };
                RegisterJunSafe(player, instance, area);
                teleportCarrier = carrier;
            }
            finally
            {
                if (!committed)
                {
                    bool offFrame = area.Driven && !area.Owned;
                    if (missingOrDead)
                    {
                        state.TryRemove(new KeyValuePair<string, string>(JunKey, token));
                    }
                    else if (offFrame)
                    {
                        if (state.TryUpdate(
                            JunKey, relocateId.ToString(CultureInfo.InvariantCulture), token))
                            RegisterJunSafe(player, instance, area);
                    }
                    else if (!area.Monsters.TryGetValue(relocateId, out var stillAlive)
                        || stillAlive.Dead || stillAlive.Variety?.Id != actor)
                    {
                        state.TryRemove(new KeyValuePair<string, string>(JunKey, token));
                    }
                    else if (state.TryUpdate(
                        JunKey, relocateId.ToString(CultureInfo.InvariantCulture), token))
                    {
                        RegisterJunSafe(player, instance, area);
                    }
                }
            }
            if (committed && teleportCarrier is not null)
            {
                try
                {
                    await SendWorldRecord(teleportCarrier, relocateId,
                        InstanceProtocol.Teleport(
                            relocateId, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                        $"0x01b7 relocate Jun 0x{relocateId:x} to ({at.X}, {at.Y})");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException
                    or System.Net.Sockets.SocketException
                    && BetrayalEncounter.IsDisconnected(teleportCarrier))
                { }
            }
            return committed;
        }

        // Spawn and commit the replacement Jun BEFORE retiring replaceId so a failed/aborted spawn
        // never leaves the player without Jun in the area.
        uint id = 0;
        bool spawned = false;
        try
        {
            var spawnCarrier = LiveAreaPlayer(player, instance);
            if (spawnCarrier is null || (area.Driven && !area.Owned)) return false;
            await SpawnMonster(spawnCarrier, variety, run.Level, MonsterRarity.Normal, at.X, at.Y,
                friendly: true, alone: false, instanceOwned: true, scripted: actor == CatarinaJun,
                shape: m => m with { HasDialogue = true, InteractionFlags = 1 },
                owned: (admitted, m) =>
                {
                    id = admitted;
                    m.NonBlocking = true;
                    m.NoRewards = true;
                    m.DamageImmune = true;
                });
        }
        finally
        {
            bool offFrame = area.Driven && !area.Owned;
            if (id == 0)
            {
                if (replaceId != 0)
                {
                    if (offFrame)
                    {
                        if (state.TryUpdate(
                            JunKey, replaceId.ToString(CultureInfo.InvariantCulture), token))
                            RegisterJunSafe(player, instance, area);
                    }
                    else if (area.Monsters.TryGetValue(replaceId, out var stillOld)
                        && !stillOld.Dead && stillOld.Variety?.Id == actor)
                    {
                        if (state.TryUpdate(
                            JunKey, replaceId.ToString(CultureInfo.InvariantCulture), token))
                            RegisterJunSafe(player, instance, area);
                    }
                    else
                    {
                        state.TryRemove(new KeyValuePair<string, string>(JunKey, token));
                    }
                }
                else
                {
                    state.TryRemove(new KeyValuePair<string, string>(JunKey, token));
                }
            }
            else if (state.TryUpdate(JunKey, id.ToString(CultureInfo.InvariantCulture), token))
            {
                spawned = true;
                RegisterJunSafe(player, instance, area);
            }
            else
            {
                await RemoveJunEntityAsync(player, instance, area, id,
                    $"0x02bd remove orphaned Jun 0x{id:x}");
            }
        }
        if (spawned && replaceId != 0)
        {
            foreach (var member in BetrayalEncounter.Clients(player))
            {
                lock (member.Npcs) member.Npcs.Remove(replaceId);
                if (member.TalkingTo != replaceId) continue;
                member.TalkingTo = 0;
                member.InNpcTalk = false;
                try
                {
                    await Send(member, InstanceNpcs.Talk(0),
                        $"0x0084 close dialogue for replacing Jun 0x{replaceId:x}");
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException
                    or System.Net.Sockets.SocketException
                    && BetrayalEncounter.IsDisconnected(member))
                { }
            }
            await RemoveJunEntityAsync(player, instance, area, replaceId,
                $"0x02bd replace distant Jun 0x{replaceId:x}");
        }
        return spawned;
    }

    static async Task RemoveJunEntityAsync(
        Player player, InstanceState instance, GameArea area, uint entityId, string log)
    {
        void RemoveEntity(GameArea world)
        {
            if (world.Monsters.Remove(entityId, out var oldBody))
            {
                world.MonstersVersion++;
                oldBody.Dead = true;
                oldBody.Life = 0;
                oldBody.ActionGeneration++;
            }
        }
        async Task CleanOnFrameAsync()
        {
            var liveCarrier = LiveAreaPlayer(player, instance)
                ?? instance.World.Frames.Players().FirstOrDefault(p =>
                    !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));
            bool deferred = false;
            if (area.Driven && !area.Owned)
            {
                deferred = true;
                area.Defer(world =>
                {
                    RemoveEntity(world);
                    world.Delta.RemoveSharedObject(
                        entityId, InstanceProtocol.RemoveObject(entityId), log);
                });
            }
            else if (liveCarrier is not null)
                using (ProjectileMutation(liveCarrier)) RemoveEntity(liveCarrier.Area);
            else
                RemoveEntity(area);
            instance.World.MonsterOrigins.TryRemove(entityId, out _);
            if (!deferred && liveCarrier is not null)
            {
                try { await SendWorldRemoval(liveCarrier, entityId, log); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException
                    or System.Net.Sockets.SocketException
                    && BetrayalEncounter.IsDisconnected(liveCarrier))
                { }
            }
        }
        if (area.Driven && !area.Owned)
            await instance.World.Frames.Run(CleanOnFrameAsync);
        else
            await CleanOnFrameAsync();
    }

    static void RegisterJunSafe(Player player, InstanceState instance, GameArea area)
    {
        if (area.Driven && !area.Owned)
        {
            area.Defer(_ =>
            {
                if (LiveAreaPlayer(player, instance) is { } liveClient)
                    foreach (var client in BetrayalEncounter.Clients(liveClient)) RegisterJun(client);
            });
            return;
        }
        if (LiveAreaPlayer(player, instance) is { } live)
            foreach (var client in BetrayalEncounter.Clients(live)) RegisterJun(client);
    }

    public static async Task OnMapCompleted(Player player)
    {
        const string completed = "Betrayal.mapCompleted";
        if (MapRunOf(player) is not { Atlas: true } map || !string.Equals(map.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase)
            || MapModsOf(player)?.Get(Stat.MapBetrayalGainXIntelligenceForRandomSafehouseOnMapCompletion) is not int amount || amount <= 0
            || player.Instance.HasState(completed)) return;
        if (RecordProgress(player, map.Area.Level, Job.Unassigned, board =>
        {
            var instance = player.Instance;
            if (!instance.SetState(completed)) return false;
            Saves.Db.OnRollback(() => instance.ClearState(completed));
            var jobs = Enum.GetValues<Job>().Where(j => j != Job.Unassigned && board.Intelligence.GetValueOrDefault(j) < 100).ToArray();
            if (jobs.Length == 0) return false;
            board.AddIntel(jobs[new Random(unchecked((int)player.Seed)).Next(jobs.Length)], amount);
            return true;
        }))
        {
            var board = Load(player);
            await Progress(player, board);
            await Show(player, board);
        }
    }
}
