using System.Buffers.Binary;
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
    const int SyndicateLeader = 593, Safehouse = 597;
    internal const int FirstFortInterrogated = 94, SeenJanus = 594, LeaderIntelligence = 596;

    const string BoardActiveKey = "Betrayal.boardActive";

    // 3.29 0x141eb4750 / 0x1421bad10: the 0x024b active state is five raw 8-byte records (40 bytes), never the
    // 3.30 44-byte 0x001d terrain extension. The observed open-board block leaves its flags bytes 8/9 clear.
    static byte[] ActiveStateBlock()
    {
        var state = new byte[InstanceBetrayal.ActiveStateLength];
        state[0] = 0x01;
        state[1] = 0x31;
        state[2] = 0x0e;
        state[6] = 0x18;
        return state;
    }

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
        // Stable slot order across saves and reserve replacements: sorted target rows keep every slot and the
        // relationship triangle in the same order.
        var rows = board.Roster.Keys.Order().ToArray();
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

    static uint[] DivisionStates(BetrayalBoard board)
    {
        // 0x024e's five-entry vector: the four divisions' safehouse state (1 ready, 3 not ready) plus the
        // trailing unassigned slot observed as 1 in 3.29. Its first u32 is the same count (5).
        uint[] values = new uint[5];
        for (var job = Job.Fortification; job <= Job.Research; job++)
            values[(int)job - 1] = board.Intelligence.GetValueOrDefault(job) >= 100
                && board.Free(board.Leaders.GetValueOrDefault(job)) ? 1u : 3u;
        values[4] = 1;
        return values;
    }

    /// <summary>Automatic area-entry sync: 0x024e/0x0250/0x0251 (and the 0x024b active state once the board was opened)
    /// in maps, then the 0x0252 availability in every area.</summary>
    internal static async Task SyncEntry(Player player)
    {
        if (player.Closed || player.LeavingArea || Candidates.Count != Slots) return;
        var board = Load(player);
        if (board.Roster.Count != Slots) return;
        if (MapDevices.IsMapArea(player.Layout.Hash))
        {
            var states = DivisionStates(board);
            await Send(player, InstanceBetrayal.StateList((uint)states.Length, states), "0x024e Betrayal division states");
            await Send(player, InstanceBetrayal.State250(0), "0x0250 Betrayal state 250");
            await Send(player, InstanceBetrayal.State251(0), "0x0251 Betrayal state 251");
            await Send(player, InstanceBetrayal.ActiveState(ActiveStateBlock()), "0x024b Betrayal active state");
        }
        await Send(player, InstanceBetrayal.Availability(await Safehouses.AvailabilityValues(player, board)),
            "0x0252 Safehouse access by division");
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
        player.Instance.ContentState[BoardActiveKey] = "1";
        await Send(player, InstanceBetrayal.ActiveState(ActiveStateBlock()), "0x024b Betrayal active state");
        return true;
    }

    public static async Task<bool> OnNpcOption(NpcOption talk)
    {
        var player = talk.Player;
        if (!talk.Script.Contains("BetrayalTraitorsWindow", StringComparison.Ordinal)) return false;
        // The tutorial replies to Jun with 0x0082 option 7 (NPCTalk 1916) as the board closes.
        // Keep the original conversation for its normal availability and finish-script checks.
        bool tutorial = talk.Row == 1915;
        if (!tutorial) await WorldOf(player).NpcClose("0x0084 close Jun dialogue for Investigation");
        var board = Load(player);
        await Progress(player, board);
        if (await Show(player, board))
            await Send(player, InstanceWaypoints.OpenUi(Window, tutorial ? 1u : 0u), "0x007b BetrayalTraitorsWindow");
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
    internal static async Task EnterHub(Player player)
    {
        if (player.Layout.Hash is not (0x23f3 or 0xf580 or 0xb4e7) && player.Layout.Id != "2_9_4"
            && HideoutCatalog.ByArea(player.Layout.Hash) == null) return;
        var known = player.Character.LeagueQuestFlags;
        if (!known.Contains(SyndicateLeader) && ItemsFor(player).ById(BetrayalRewards.Key) is { } key
            && ItemsOf(player).Items(PlayerInventories.MainInventory).Any(i => i.Item.TypeHash == key.Hash))
            await Mark(player, SyndicateLeader);
        if (!known.Contains(SeenJanus) || !known.Contains(Safehouse))
            await Progress(player, Load(player));
    }

    internal static bool RegisterJun(Player player)
    {
        if (!player.Instance.ContentState.TryGetValue(JunKey, out var text) || !uint.TryParse(text, out uint id)
            || !player.Area.Monsters.TryGetValue(id, out var body) || body.Variety?.Id is not (Jun or CatarinaJun)
            || Npcs.Find(body.Variety.Id) is not { } npc)
            return false;
        var at = body.Walk.Position(AreaTime(player));
        lock (player.Npcs) player.Npcs[id] = new SpawnedNpc(npc, at.X, at.Y)
            { MonsterBodySize = Math.Clamp(body.Variety.ObjectSize - 1, 0, 127) };
        return true;
    }

    public static async Task BringJun(Player player, BetrayalRun run)
    {
        string actor = run.Plan.MastermindStage == 2 ? CatarinaJun : Jun;
        if (Monsters.Find(actor) is not { Supported: true } variety || !player.Instance.ContentState.TryAdd(JunKey, "")) return;
        var cell = run.ChoiceCell ?? run.Plan.MemberCell;
        var at = player.Layout.Near((cell.X + 8, cell.Y - 4));
        // The runner may leave before spawn admission or during publication.
        // Release an empty reservation, but retain a Jun already in the instance.
        uint id = 0;
        try
        {
            await SpawnMonster(player, variety, run.Level, MonsterRarity.Normal, at.X, at.Y,
                friendly: true, alone: false, instanceOwned: true, scripted: actor == CatarinaJun,
                shape: m => m with { HasDialogue = true, InteractionFlags = 1 },
                owned: (admitted, m) => { id = admitted; m.NonBlocking = true; m.NoRewards = true; m.DamageImmune = true; });
        }
        finally
        {
            if (id == 0) player.Instance.ContentState.TryRemove(JunKey, out _);
            else
            {
                player.Instance.ContentState[JunKey] = id.ToString();
                foreach (var client in BetrayalEncounter.Clients(player)) RegisterJun(client);
            }
        }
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
