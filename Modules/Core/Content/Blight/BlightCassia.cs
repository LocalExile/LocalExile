using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Blight;

/// <summary>
/// Sister Cassia in Blight encounters (<c>Metadata/Monsters/Masters/BlightBuilderWild</c>, NPCs row 396) and in Hideouts
/// (<c>Metadata/NPC/League/Blight/BlightBuilderHideout</c>, NPCs row 397):
/// - Spawns wild Cassia beside the pump with <c>HasDialogue = true</c> and <c>InteractionFlags = 1</c> and registers her in
///   <c>player.Npcs</c> so players can talk to her to progress "Strange Growths" (Quest 122) and unlock Oil Anointing
///   (<c>QuestFlags 2058 CassiaOnAnointingOils</c>).
/// - Spawns Hideout Cassia via <c>GameEvents.ClientReady</c> with Hideout Editor persistence once unlocked (LQF 372).
/// - Plays her authentic <c>NPCTextAudio</c> voice lines (<c>0x01c7</c>) with a fresh packet buffer per party member.
/// </summary>
public static class BlightCassia
{
    public const string IntroVoice = "BlightBuilderIntroduction";
    public const string StartVoice = "BlightBuilderQuest";
    public const string VictoryVoice = "BlightBuilderQuestComplete";
    public const string FailureVoice = "BlightBuilderQuestFailed";

    const string HideoutEditorKey = "npc:" + BlightTables.CassiaHideoutNpcId;

    /// <summary>Spawns talkable Sister Cassia beside the pump once per defence and registers her in each member's <c>Npcs</c>.</summary>
    public static async Task SpawnNearPump(Player player, Defence d, Func<Player, IReadOnlyList<Player>> membersOf)
    {
        uint existingId;
        (int X, int Y) cell;
        lock (d)
        {
            existingId = d.CassiaId;
            cell = d.CassiaCell;
        }
        if (existingId != 0)
        {
            RegisterWildNpc(player, existingId, cell.X, cell.Y);
            return;
        }
        if (Monsters.Find(BlightTables.CassiaWildVariety) is not { Supported: true } variety) return;
        cell = player.Layout.Near((d.Cell.X + 8, d.Cell.Y - 4));
        uint id = await SpawnMonster(player, variety, d.Level, MonsterRarity.Normal, cell.X, cell.Y,
            friendly: true, log: false, alone: false, instanceOwned: true,
            shape: m => m with { HasDialogue = true, InteractionFlags = 1 },
            owned: (_, m) => { m.NonBlocking = true; m.NoRewards = true; m.DamageImmune = true; });
        if (id == 0) return;
        bool keep;
        lock (d)
        {
            keep = d.CassiaId == 0;
            if (keep) { d.CassiaId = id; d.CassiaCell = cell; }
        }
        if (!keep)
        {
            if (player.Area.Monsters.Remove(id, out var orphan)) { orphan.Dead = true; orphan.Life = 0; orphan.ActionGeneration++; }
            player.Instance?.World.MonsterOrigins.TryRemove(id, out _);
            await SendWorldRemoval(player, id, $"Duplicate Sister Cassia 0x{id:x} removed");
            return;
        }
        foreach (var member in membersOf(player))
            RegisterWildNpc(member, id, cell.X, cell.Y);
    }

    /// <summary>Registers the spawned wild Cassia entity in <paramref name="player"/>'s NPC table so clicks open her dialogue.</summary>
    public static void RegisterWildNpc(Player player, uint entityId, int x, int y)
    {
        if (entityId == 0) return;
        if (Npcs.Find(BlightTables.CassiaNpcRow.ToString()) is not { } npc) return;
        lock (player.Npcs) player.Npcs[entityId] = new SpawnedNpc(npc, x, y);
    }

    /// <summary>GameEvents.ClientReady: places Sister Cassia in the player's hideout once unlocked (LQF 372),
    /// using her saved Hideout Editor placement or a clear spot that avoids all reserved hideout NPCs and stations.</summary>
    public static async Task SpawnInHideout(Player player)
    {
        if (Npcs.Find(BlightTables.CassiaHideoutNpcId) is not { Supported: true } npc) return;
        if (HideoutFurniture(player) is not { } scene) return;
        await SyncAnointingMigration(player);
        if (!player.Character.LeagueQuestFlags.Contains(BlightTables.AnointingLeagueQuestFlag))
            return;
        lock (player.Npcs)
        {
            if (player.Npcs.Values.Any(n => n.Npc.Row == BlightTables.CassiaHideoutNpcRow))
                return;
        }
        int x, y;
        float rotation;
        if (scene.Saved?.TryGetValue(HideoutEditorKey, out var moved) == true)
        {
            x = moved.X;
            y = moved.Y;
            rotation = moved.Rotation;
        }
        else
        {
            // Place on walkable hideout floor clear of existing NPCs, stations, and stash.
            var occupied = new List<(int X, int Y)>
            {
                (scene.Stash.X, scene.Stash.Y),
                scene.Guild,
                (scene.Bench.X, scene.Bench.Y),
                (scene.Device.X, scene.Device.Y),
                scene.LargeStation,
                scene.SmallStation,
                scene.SmallStation2,
            };
            if (player.Layout.Waypoint is { } wp) occupied.Add((wp.GridX, wp.GridY));
            foreach (var reserved in scene.Npcs)
                occupied.Add((reserved.X, reserved.Y));
            foreach (var (_, entry) in player.HideoutEditor.All())
                occupied.Add((entry.Position.X, entry.Position.Y));
            if (scene.Saved is not null)
                foreach (var (key, pos) in scene.Saved)
                    if (key != HideoutEditorKey) occupied.Add((pos.X, pos.Y));
            lock (player.Npcs)
                foreach (var existing in player.Npcs.Values)
                    occupied.Add((existing.X, existing.Y));
            lock (player.QuestNpcs)
                foreach (var q in player.QuestNpcs)
                    occupied.Add((q.X, q.Y));
            var anchor = (X: scene.Stash.X + 8, Y: scene.Stash.Y - 12);
            var cell = FindClearHideoutCell(player, anchor, occupied);
            x = cell.X;
            y = cell.Y;
            rotation = 4.0f;
        }
        await SpawnNpc(player, npc, x, y, rotation);
    }

    static (int X, int Y) FindClearHideoutCell(Player player, (int X, int Y) anchor, List<(int X, int Y)> occupied)
    {
        bool IsClear(int px, int py)
        {
            if (px < 4 || py < 4) return false;
            if (player.Layout.GridW > 0 && (px >= player.Layout.GridW - 4 || py >= player.Layout.GridH - 4)) return false;
            if (player.Layout.Walkable?.Invoke(px, py) == false) return false;
            foreach (var (ox, oy) in occupied)
                if (Math.Abs(ox - px) < 9 && Math.Abs(oy - py) < 9) return false;
            return true;
        }
        for (int r = 0; r <= 64; r += 2)
            for (int dy = -r; dy <= r; dy += 2)
                foreach (int dx in r == 0 ? new[] { 0 } : new[] { -r, r })
                {
                    if (IsClear(anchor.X + dx, anchor.Y + dy)) return (anchor.X + dx, anchor.Y + dy);
                    if (IsClear(anchor.X + dy, anchor.Y + dx)) return (anchor.X + dy, anchor.Y + dx);
                }
        return player.Layout.Near(anchor);
    }

    /// <summary>GameEvents.NpcTalk: syncs LeagueQuestFlag 372 for legacy saves that already unlocked Oil Anointing,
    /// while letting "Strange Growths" (<c>NPCTalk#2183</c>) set LQF 373 naturally via <c>NpcUsesLeagueFlags</c>.</summary>
    public static async Task<bool> OnNpcTalk(Player player, uint id, SpawnedNpc npc)
    {
        if (npc.Npc.Row != BlightTables.CassiaNpcRow && npc.Npc.Row != BlightTables.CassiaHideoutNpcRow
            && !npc.Npc.Name.Contains("Cassia", StringComparison.OrdinalIgnoreCase))
            return false;
        await SyncAnointingMigration(player);
        return false; // Let standard NPCTalk dialogue and options open normally.
    }

    /// <summary>Migration check: if a character save already has <c>CassiaOnAnointingOils</c> or
    /// <c>BlightEncounterComplete</c>, ensures LeagueQuestFlag 372 (<c>BlightEncounterComplete</c>) is synced.</summary>
    public static async Task SyncAnointingMigration(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        if (!player.Character.LeagueQuestFlags.Contains(BlightTables.AnointingLeagueQuestFlag)
            && (ClientHasQuestFlag(player, BlightTables.QuestFlagIds.AnointingUnlocked)
                || ClientHasQuestFlag(player, BlightTables.QuestFlagIds.Complete)))
            await SetLeagueQuestFlags(player, [BlightTables.AnointingLeagueQuestFlag]);
    }

    /// <summary>Ensures LeagueQuestFlag 372 (<c>BlightEncounterComplete</c>) and 373 (<c>BlightQuestReceived</c>) are set
    /// when a Blight encounter is completed so Cassia's "Anoint Items" / "Invite to Hideout" options appear.</summary>
    public static async Task EnsureAnointingLeagueFlag(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        var toSet = new List<int>(2);
        if (!player.Character.LeagueQuestFlags.Contains(BlightTables.AnointingLeagueQuestFlag))
            toSet.Add(BlightTables.AnointingLeagueQuestFlag);
        if (!player.Character.LeagueQuestFlags.Contains(BlightTables.PumpTargetableLeagueQuestFlag))
            toSet.Add(BlightTables.PumpTargetableLeagueQuestFlag);
        if (toSet.Count > 0) await SetLeagueQuestFlags(player, toSet);
    }

    /// <summary>Ensures LeagueQuestFlag 373 (<c>BlightQuestReceived</c>) is set so <c>BlightPump.ot</c>'s
    /// <c>Targetable.required_league_quest_flag</c> enables clicking the Ichor Pump.</summary>
    public static async Task EnsurePumpLeagueFlag(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        if (!player.Character.LeagueQuestFlags.Contains(BlightTables.PumpTargetableLeagueQuestFlag))
            await SetLeagueQuestFlags(player, [BlightTables.PumpTargetableLeagueQuestFlag]);
    }

    /// <summary>Sets any unset Blight QuestFlags on <paramref name="player"/> (ignoring flags missing from QuestFlags.dat).</summary>
    public static async Task GrantFlags(Player player, IEnumerable<string> flags)
    {
        if (player.Closed || player.LeavingArea) return;
        var toAdd = new List<string>();
        foreach (string flag in flags)
        {
            if (string.IsNullOrEmpty(flag) || ClientHasQuestFlag(player, flag)) continue;
            if (BlightTables.ValidQuestFlags.Contains(flag)) toAdd.Add(flag);
        }
        if (toAdd.Count > 0) await SetQuestFlags(player, toAdd);
    }

    /// <summary>Sends a random Cassia NPCTextAudio line of <paramref name="voiceId"/> to every player in the instance.</summary>
    public static async Task Say(Player player, string voiceId, Func<Player, IReadOnlyList<Player>> membersOf, uint delayMs = 0)
    {
        if (!BlightTables.CassiaVoices.TryGetValue(voiceId, out var rows) || rows.Length == 0) return;
        ushort row = rows[Random.Shared.Next(rows.Length)];
        foreach (var member in membersOf(player))
            await Send(member, InstanceNpcs.TextAudio(0, BlightTables.CassiaNpcRow, row, delayMs),
                $"0x01c7 Sister Cassia {voiceId} (row {row})");
    }
}
