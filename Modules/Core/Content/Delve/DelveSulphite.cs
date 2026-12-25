using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Core;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    // AreaObjectRecords skips the shared-monster range (0x08000000..0x0fffffff).
    // Reuse the instance's object IDs across module reloads so replacements keep their identity.
    static uint SulphiteObjectId(InstanceState instance, string name) =>
        uint.Parse(instance.ContentState.GetOrAdd($"delve.sulphite.object.{name}", _ => instance.World.TakeObjectId().ToString()));
    sealed record Deposit(uint Id, int Index, int X, int Y, string Type);
    sealed record NikoPlacement(uint Id, int Index, int X, int Y);
    sealed class SulphiteEncounter
    {
        public required int AreaLevel;
        /// <summary>The map mods the instance plays with (Game.MapModsOf: its area stats), or MapMods.None in the campaign.</summary>
        public required MapMods Mods;
        public required string Owner;
        public required Deposit[] Deposits;
        public required uint NikoId;
        public readonly ConcurrentDictionary<uint, byte> Depleted = new();
        public readonly ConcurrentDictionary<uint, byte> Enraged = new();
        public int NikoAt = -1;
        public NikoPlacement? Niko;
        public long NikoGeneration;
    }
    sealed class SulphiteState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public volatile bool Checked;
        public SulphiteEncounter? Encounter;
    }
    sealed class PlayerSulphite
    {
        public bool Joined;
        public uint SeenNikoId;
        public double GaugeAt = double.NegativeInfinity;
        public bool DiscoveredAudioSent;
    }
    readonly RuleTable<InstanceState, SulphiteState> _sulphite = new();
    readonly RuleTable<Player, PlayerSulphite> _playerSulphite = new();

    void RegisterSulphite(IModuleContext module)
    {
        GameEvents.MapOpening.Add(module.Manifest.Id, request =>
        {
            if (!request.Campaign && request.Opening is { } opening
                && opening.Area.UsesAtlas && MapDevices.IsRandomLeagueMapArea(opening.Area.Hash16)
                && MapSulphite.Eligible(opening.Area.Id)
                && ClientTables.Has("DelveResourcePerLevel") && ClientTables.Has("DelveUpgrades"))
                request.HandledContent.Add(MapScarabContent.Sulphite);
        });
        GameEvents.AreaGenerated.Add(module.Manifest.Id, player => EnsureSulphite(module, PlayerOf(player)));
        GameEvents.PlayerEntered.Add(module.Manifest.Id, player => EnsureSulphite(module, PlayerOf(player)));
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, async (player, _) =>
        {
            _playerSulphite.Remove(player);
            await ClearNikoMissionFlags(player);
        });
        GameEvents.PlayerDied.Add(module.Manifest.Id, async (player, _) =>
        {
            if (player.Instance is null || !_sulphite.TryGetValue(player.Instance, out var state)
                || state.Encounter is not { } encounter) return;
            if (encounter.Deposits.Any(d => !player.Instance.HasState(MinedKey(d.Index)))
                && ClientHasQuestFlag(player, NikoMissionReceivedFlag)
                && !ClientHasQuestFlag(player, NikoMissionCompleteFlag)
                && !ClientHasQuestFlag(player, NikoMissionFailedFlag))
                await SetQuestFlags(player, [NikoMissionFailedFlag]);
        });
        GameEvents.AreaTick.Add(module.Manifest.Id, GameEvents.Always(async (player, _) =>
        {
            if (player.Instance is null) return;
            // Fast path: negative-cached non-Sulphite instances do zero work per tick.
            if (!_sulphite.TryGetValue(player.Instance, out var state) || !state.Checked)
            {
                await EnsureSulphite(module, PlayerOf(player));
                if (!_sulphite.TryGetValue(player.Instance, out state)) return;
            }
            if (state.Encounter is not { } encounter) return;
            var p = PlayerOf(player);
            var ps = _playerSulphite.GetOrCreateValue(player);
            if (!ps.Joined || (Volatile.Read(ref encounter.Niko) is { Id: > 0 } liveNiko && Volatile.Read(ref ps.SeenNikoId) != liveNiko.Id))
                await EnsureSulphite(module, p);
            double now = AreaTime(player);
            if (now >= ps.GaugeAt)
            {
                // Outside a mine the native HUD times out its transient resource bar. A loss-side UI event refreshes
                // that timeout without a gain popup; its target is always the real saved balance, never a debit.
                ushort amount = Sulphite(player, WorldOf(p));
                await p.Send(InstanceDelve.SulphiteChanged(amount < ushort.MaxValue ? (ushort)(amount + 1) : amount, amount));
                ps.GaugeAt = now + 3;
            }
            if (!player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                var pos = player.Walk.Position(now);
                Deposit? nearDeposit = null;
                double nearest = double.MaxValue;
                for (int i = 0; i < encounter.Deposits.Length; i++)
                {
                    var dep = encounter.Deposits[i];
                    if (player.Instance.HasState(MinedKey(dep.Index))) continue;
                    double distance = MapSulphite.Distance(pos, (dep.X, dep.Y));
                    if (distance <= Quests.SightRange && distance < nearest) { nearest = distance; nearDeposit = dep; }
                }
                if (nearDeposit is { } near && !ps.DiscoveredAudioSent)
                {
                    ps.DiscoveredAudioSent = true;
                    bool haveMined;
                    lock (player.Character.LeagueQuestFlags)
                        haveMined = player.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
                    if (!haveMined
                        && NikoFindFirstOreAudio is var (npcRow, audioRow))
                        await p.Send(InstanceNpcs.TextAudio(0, npcRow, audioRow),
                            $"0x01c7 Niko NikoFindFirstOre (NPCs {npcRow}, NPCTextAudio {audioRow})");
                    else if (!player.Character.HasQuestFlag(NikoEnoughSulphiteFlag)
                        && NikoFirstOreFoundAudio is var (npcRow2, audioRow2))
                        await p.Send(InstanceNpcs.TextAudio(0, npcRow2, audioRow2),
                            $"0x01c7 Niko NikoFirstOreFound (NPCs {npcRow2}, NPCTextAudio {audioRow2})");
                }
                // Wild Niko now appears as the player approaches (or clicks) the deposit rather than at area entry.
                if (nearDeposit is { } approach && Volatile.Read(ref encounter.NikoAt) < 0)
                    await MoveNikoGuarded(p, state, encounter, approach,
                        () => Volatile.Read(ref encounter.NikoAt) < 0 && !player.Closed && !player.LeavingArea);
            }
            // A different member may have left after committing the sulphite award.
            foreach (var deposit in encounter.Deposits)
                if (!encounter.Depleted.ContainsKey(deposit.Id) && player.Instance.HasState(MinedKey(deposit.Index)))
                    await ShowMined(p, state, encounter, deposit);
            // Shared monsters keep their encounter stats across a Delve module reload and a new observer joining.
            if (!MapSulphite.Fumes(encounter.Mods) || encounter.Depleted.IsEmpty) return;
            foreach (var (id, m) in player.Area.Monsters)
                if (!m.Dead && !m.Asleep && m.Life > 0 && !encounter.Enraged.ContainsKey(id)
                    && m.EncounterStats is { } stats && stats.ContainsKey(MapSulphite.EnragedQuantity)
                    && MapSulphite.Enraged(player.Instance, id) && encounter.Enraged.TryAdd(id, 0))
                    player.Area.Buffs.Set(id, new(2420));
        }));
        GameEvents.Kill.Add(module.Manifest.Id, GuardKilled);
        GameEvents.ObjectUse.Add(module.Manifest.Id, (player, use, at) => MineSulphite(module, player, use.TargetId, at));
        module.Lifetime.Own(GameEvents.StateBuilding.Add(module.Manifest.Id, (player, json) =>
        {
            if (player.Instance is null || !_sulphite.TryGetValue(player.Instance, out var state) || state.Encounter is not { } encounter) return;
            json["sulphite"] = new JsonObject
            {
                ["amount"] = Sulphite(player, WorldOf(PlayerOf(player))),
                ["capacity"] = Capacity(WorldOf(PlayerOf(player))),
                ["owner"] = encounter.Owner,
                ["yield"] = MapSulphite.Yield(encounter.AreaLevel, encounter.Mods, CharacterName(player).Equals(encounter.Owner, StringComparison.OrdinalIgnoreCase)),
                ["fumes"] = MapSulphite.Fumes(encounter.Mods),
                ["enraged"] = new JsonArray(player.Area.Monsters.Keys.Where(id => MapSulphite.Enraged(player.Instance, id))
                    .Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
                ["deposits"] = new JsonArray(encounter.Deposits.Select(d => (JsonNode)new JsonObject
                {
                    ["id"] = d.Id, ["x"] = d.X, ["y"] = d.Y, ["type"] = d.Type,
                    ["mined"] = player.Instance.HasState(MinedKey(d.Index)),
                }).ToArray()),
            };
        }));
    }

    static int Capacity(IPlayerWorld world) => Math.Clamp(DelveEquipment.Value(Equipment(world.AccountData), 0), 0, ushort.MaxValue);
    static string MinedKey(int index) => $"delve.sulphite.mined.{index}";

    async Task EnsureSulphite(IModuleContext module, IPlayer modPlayer)
    {
        var player = PlayerOf(modPlayer);
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Instance is null) return;
        var state = _sulphite.GetOrCreateValue(player.Instance);
        var ps = _playerSulphite.GetOrCreateValue(player);
        if (state.Checked && (state.Encounter is null || (ps.Joined
            && (Volatile.Read(ref state.Encounter.Niko) is not { Id: > 0 } currentNiko
                || Volatile.Read(ref ps.SeenNikoId) == currentNiko.Id))))
            return;
        await state.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            if (!state.Checked)
            {
                if (!global::Game.AllowsRandomLeagueEncounters(player) || player.Layout.Walkable is null)
                {
                    state.Checked = true;
                    await ClearNikoMissionFlags(player);
                    return;
                }
                var opened = global::Game.MapRunOf(player);
                string areaId = opened?.Area.Id ?? player.Layout.Id;
                int areaLevel = Math.Clamp(opened is { Area.Level: > 0 } ? opened.Area.Level : ServerLevels.AreaLevel(areaId), 1, 100);
                var mods = global::Game.MapModsOf(player) ?? opened?.Mods ?? MapMods.None;
                bool guaranteedMinesIntro = false;
                if (areaId == "1_4_3_1")
                    lock (player.Character.LeagueQuestFlags)
                        guaranteedMinesIntro = !player.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
                if ((!guaranteedMinesIntro && !MapSulphite.Present(player, areaId, mods))
                    || !ClientTables.Has("DelveResourcePerLevel") || !ClientTables.Has("DelveUpgrades"))
                {
                    state.Checked = true;
                    await ClearNikoMissionFlags(player);
                    return;
                }
                var positions = MapSulphite.Positions(player.Layout, player.Seed);
                var encounter = new SulphiteEncounter
                {
                    AreaLevel = areaLevel, Owner = opened?.Owner ?? CharacterName(player), Mods = mods,
                    NikoId = SulphiteObjectId(player.Instance, "niko"),
                    Deposits = positions.Select((p, i) => new Deposit(SulphiteObjectId(player.Instance, i.ToString()),
                        i, p.X, p.Y, (player.Seed + i) % 3 == 0 ? MapSulphite.Chest : MapSulphite.Vein)).ToArray(),
                };
                state.Encounter = encounter;
                foreach (var deposit in encounter.Deposits)
                {
                    await ShowDeposit(modPlayer, encounter, deposit);
                    if (player.Instance.HasState(MinedKey(deposit.Index)))
                    {
                        encounter.Depleted.TryAdd(deposit.Id, 0);
                        continue;
                    }
                    if (MapSulphite.Fumes(encounter.Mods)
                        && player.Instance.SetState($"delve.sulphite.guards.{deposit.Index}"))
                        await SulphiteGuards(player, encounter, deposit);
                    if (player.Instance.SetState($"delve.sulphite.hoards.{deposit.Index}"))
                    {
                        int packs = GuardianPacks(mods, AreaRng(player));
                        if (packs > 0) await SpawnHoard(player, encounter, deposit, packs);
                    }
                }
                state.Checked = true;
                await modPlayer.Send(DelveData(modPlayer), "Map sulphite and equipment");
                await SyncNikoMissionFlags(player, encounter);
                ps.Joined = true;
                module.Log($"Sulphite: {encounter.Deposits.Length} deposits in {player.Layout.Id}/{player.Seed}, owner {encounter.Owner}, level {encounter.AreaLevel}, quantity {encounter.Mods.Quantity}%, owner bonus {encounter.Mods.Get(Stat.MapOwnerSulphiteGainedPlusPct)}%");
                return;
            }
            if (state.Encounter is { } existing)
            {
                if (!ps.Joined)
                {
                    // Late joiner / party member: deposits and Wild Niko are already in AreaObjectRecords, so only attach
                    // this player's walk blockers, NPC map entry, and delve resource data without recreating world objects.
                    foreach (var deposit in existing.Deposits)
                        player.SetObjectBlocker(deposit.Id, deposit.X, deposit.Y, 4, QuestObjectTypes.Find(deposit.Type)?.ActorOrChest == true,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(deposit.Type));
                }
                var niko = existing.Niko;
                if (niko is { Id: > 0 } && niko.Index >= 0 && niko.Index < existing.Deposits.Length
                    && Volatile.Read(ref ps.SeenNikoId) != niko.Id)
                {
                    var dep = existing.Deposits[niko.Index];
                    string type = "Metadata/NPC/League/Delve/DelveMinerWild" + (dep.Type == MapSulphite.Chest ? "Chest" : "Vein");
                    if (Npcs.Find(type) is { Supported: true } npc)
                    {
                        RegisterNikoOnPeer(player, ps, niko.Id, new SpawnedNpc(npc, niko.X, niko.Y),
                            niko.X, niko.Y, npc.Components!.Contains("Actor"));
                    }
                }
                if (!ps.Joined)
                {
                    await modPlayer.Send(DelveData(modPlayer), "Map sulphite and equipment");
                    await SyncNikoMissionFlags(player, existing);
                    ps.Joined = true;
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    const string DelveMinerPortalType = "Metadata/NPC/League/Delve/DelveMinerPortal";
    static ushort NikoWildNpcRow() => MissionTrackers.NpcRow0Based("Metadata/NPC/League/Delve/DelveMinerWildVein");

    /// <summary>Clears transient <c>NikoMission-Received/Complete/Failed</c> (1940/1941/1942) flags and HUD tracker.</summary>
    static async Task ClearNikoMissionFlags(Player player)
    {
        List<string>? toClear = null;
        if (ClientHasQuestFlag(player, NikoMissionReceivedFlag)) (toClear ??= []).Add(NikoMissionReceivedFlag);
        if (ClientHasQuestFlag(player, NikoMissionCompleteFlag)) (toClear ??= []).Add(NikoMissionCompleteFlag);
        if (ClientHasQuestFlag(player, NikoMissionFailedFlag)) (toClear ??= []).Add(NikoMissionFailedFlag);
        if (toClear is { Count: > 0 })
            await SetQuestFlags(player, toClear, on: false);
        ushort npcRow = NikoWildNpcRow();
        if (npcRow != 0)
            await MissionTrackers.ClearTracker(player, npcRow, InstanceTimers.TrackerKind.MasterNpc,
                "0x015f clear Delve mission tracker");
    }

    static async Task SyncNikoMissionFlags(Player player, SulphiteEncounter encounter)
    {
        if (encounter.Deposits.Length == 0 || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        AtlasKeystoneMechanics.ShowPackedWithEnergy(player);
        int mined = encounter.Deposits.Count(d => player.Instance.HasState(MinedKey(d.Index)));
        int total = encounter.Deposits.Length;
        bool allMined = mined >= total;
        if (allMined)
        {
            if (!ClientHasQuestFlag(player, NikoMissionCompleteFlag))
                await SetQuestFlags(player, [NikoMissionCompleteFlag]);
        }
        else if (!ClientHasQuestFlag(player, NikoMissionReceivedFlag))
            await SetQuestFlags(player, [NikoMissionReceivedFlag]);
        await SyncNikoTracker(player, mined, total, allMined);
    }

    static Task SyncNikoTracker(Player player, int mined, int total, bool allMined)
    {
        ushort npcRow = NikoWildNpcRow();
        if (npcRow == 0) return Task.CompletedTask;
        if (allMined)
            return MissionTrackers.SendMasterTracker(player, npcRow, NikoMissionCompleteFlag, "DelveMissionComplete",
                log: "0x015f Delve mission complete");
        bool showProgress = mined > 0 && total > 0;
        return MissionTrackers.SendMasterTracker(player, npcRow, NikoMissionReceivedFlag,
            showProgress ? "DelveMissionReceivedN" : "DelveMissionReceived",
            mined, total, showProgress,
            $"0x015f Delve mission tracker ({mined}/{total})");
    }

    static async Task ShowDeposit(IPlayer modPlayer, SulphiteEncounter encounter, Deposit deposit)
    {
        var player = PlayerOf(modPlayer);
        bool mined = player.Instance.HasState(MinedKey(deposit.Index));
        if (!player.Area.Objects.Has(deposit.Id))
        {
            await global::Game.SendWorldCreate(modPlayer, deposit.Id, InstanceEntities.CreateObject(deposit.Id, InstanceEntities.ObjectTypeHash(deposit.Type),
                MapSulphite.Blob(deposit.X, deposit.Y, player.Layout.GroundHeight(deposit.X, deposit.Y), mined, MapSulphite.Fumes(encounter.Mods))),
                $"Sulphite deposit {deposit.Index + 1} ({deposit.X}, {deposit.Y}), mined={mined}");
            await global::Game.SendWorldRecord(modPlayer, deposit.Id, InstanceProtocol.EnterWakeZone(deposit.Id));
        }
        else if (mined) await Deplete(modPlayer, encounter, deposit);
        player.SetObjectBlocker(deposit.Id, deposit.X, deposit.Y, 4, QuestObjectTypes.Find(deposit.Type)?.ActorOrChest == true,
            collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(deposit.Type));
    }

    // Both component updates replay for late arrivals. Recreating an awake vein or chest
    // under its current ID makes the client replace the object during the mining animation.
    static async Task Deplete(IPlayer player, SulphiteEncounter encounter, Deposit deposit)
    {
        await global::Game.SendWorldRecord(player, deposit.Id, InstanceEntities.HideMinimapIcon(deposit.Id, 4));
        await global::Game.SendWorldRecord(player, deposit.Id, InstanceEntities.StateMachineUpdate(deposit.Id, 5,
            MapSulphite.States(true, MapSulphite.Fumes(encounter.Mods))), "Mine sulphite deposit");
    }

    async Task ShowMined(IPlayer miner, SulphiteState state, SulphiteEncounter encounter, Deposit deposit)
    {
        var player = PlayerOf(miner);
        if (player.Closed || player.LeavingArea || !encounter.Depleted.TryAdd(deposit.Id, 0)) return;
        bool completed = false;
        try
        {
            await CloseNikoDialoguePeers(player, encounter);
            if (player.Closed || player.LeavingArea) return;
            await Deplete(miner, encounter, deposit);
            await MoveNiko(miner, state, encounter, deposit);
            if (player.Closed || player.LeavingArea) return;
            uint nikoId = Volatile.Read(ref encounter.Niko) is { Index: int idx, Id: uint id } && idx == deposit.Index ? id : 0;
            if (nikoId != 0)
                await global::Game.SendWorldRecord(miner, nikoId, InstanceProtocol.AnimationUpdate(nikoId, 0,
                    deposit.Type == MapSulphite.Chest ? 7u : 2u, 1), "Niko mines the sulphite");
            completed = true;
        }
        finally
        {
            if (!completed) encounter.Depleted.TryRemove(deposit.Id, out _);
        }
    }

    async Task MoveNikoGuarded(IPlayer modPlayer, SulphiteState state, SulphiteEncounter encounter, Deposit deposit, Func<bool> stillValid)
    {
        var player = PlayerOf(modPlayer);
        if (!stillValid() || Volatile.Read(ref encounter.NikoAt) == deposit.Index) return;
        await CloseNikoDialoguePeers(player, encounter);
        if (!stillValid() || Volatile.Read(ref encounter.NikoAt) == deposit.Index) return;
        await MoveNiko(modPlayer, state, encounter, deposit, stillValid);
    }

    static async Task CloseNikoDialoguePeers(Player player, SulphiteEncounter encounter)
    {
        var instance = player.Instance;
        if (instance is null) return;
        var peers = InGame.Keys.Where(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea).ToList();
        if (!peers.Contains(player) && !player.Closed && !player.LeavingArea) peers.Add(player);
        List<Player>? closeTalkPeers = null;
        uint activeNikoId = Volatile.Read(ref encounter.Niko)?.Id ?? Volatile.Read(ref encounter.NikoId);
        if (activeNikoId == 0) return;
        foreach (var peer in peers)
        {
            lock (peer.Npcs)
            {
                if (peer.TalkingTo == activeNikoId)
                {
                    peer.TalkingTo = 0;
                    peer.InNpcTalk = false;
                    if (!peer.Closed && !peer.LeavingArea) (closeTalkPeers ??= []).Add(peer);
                }
            }
        }
        if (closeTalkPeers is null) return;
        foreach (var peer in closeTalkPeers)
        {
            if (peer.Closed || peer.LeavingArea) continue;
            try { await Send(peer, InstanceNpcs.Talk(0), "0x0084 close Wild Niko dialogue before move"); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException or OperationCanceledException) { }
        }
    }

    // Keep Wild Niko (blocker size 2) clear of the deposit's blocker (size 4), terrain walls, and nearby players so
    // his stationary blocker never seals a player into a 1-cell pocket next to the deposit.
    static (int X, int Y) NikoCell(Player player, Deposit deposit)
    {
        var layout = player.Layout;
        var walkable = layout.Walkable;
        if (walkable is not null)
        {
            var playerPositions = (player.Instance?.PlayersExcept(player.Id) ?? []).Prepend(player)
                .Where(p => !p.Closed && !p.LeavingArea)
                .Select(p => p.Walk.Position(AreaTime(p)))
                .ToList();
            bool OpenNeighbor((int X, int Y) c) =>
                c.X > 0 && c.Y > 0 && c.X + 1 < layout.GridW && c.Y + 1 < layout.GridH
                && walkable(c.X, c.Y)
                && walkable(c.X + 1, c.Y) && walkable(c.X - 1, c.Y) && walkable(c.X, c.Y + 1) && walkable(c.X, c.Y - 1);
            bool Clear((int X, int Y) c) =>
                OpenNeighbor(c)
                && Math.Max(Math.Abs(c.X - deposit.X), Math.Abs(c.Y - deposit.Y)) >= 8
                && playerPositions.All(p => Math.Max(Math.Abs(c.X - p.X), Math.Abs(c.Y - p.Y)) >= 5);
            for (int radius = 8; radius <= 16; radius += 2)
                for (int step = 0; step < 16; step++)
                {
                    double a = step * (Math.PI * 2 / 16);
                    var cand = ((int)Math.Round(deposit.X + Math.Cos(a) * radius), (int)Math.Round(deposit.Y + Math.Sin(a) * radius));
                    if (Clear(cand)) return cand;
                }
        }
        return layout.Near((deposit.X + 9, deposit.Y));
    }

    static void RegisterNikoOnPeer(Player peer, PlayerSulphite ps, uint nikoId, SpawnedNpc spawnedNiko, int x, int y, bool actorNiko)
    {
        uint previousId = Volatile.Read(ref ps.SeenNikoId);
        if (previousId != 0 && previousId != nikoId)
        {
            lock (peer.Npcs)
            {
                peer.Npcs.Remove(previousId);
                if (peer.TalkingTo == previousId)
                {
                    peer.TalkingTo = 0;
                    peer.InNpcTalk = false;
                }
            }
            peer.RemoveBlocker(previousId);
        }
        lock (peer.Npcs) peer.Npcs[nikoId] = spawnedNiko;
        peer.SetObjectBlocker(nikoId, x, y, 2, actorNiko, collisionRadius: null, blocks: null, phased: true);
        Volatile.Write(ref ps.SeenNikoId, nikoId);
    }

    async Task MoveNiko(IPlayer modPlayer, SulphiteState state, SulphiteEncounter encounter, Deposit deposit, Func<bool>? stillValid = null)
    {
        if (Volatile.Read(ref encounter.NikoAt) == deposit.Index) return;
        var player = PlayerOf(modPlayer);
        var instance = player.Instance;
        if (instance is null) return;
        string type = "Metadata/NPC/League/Delve/DelveMinerWild" + (deposit.Type == MapSulphite.Chest ? "Chest" : "Vein");
        if (Npcs.Find(type) is not { Supported: true } npc) return;

        byte? minimapIdx = null;
        if (npc.Components is { Count: > 0 } comps)
            for (int i = 0; i < comps.Count; i++)
                if (comps[i] == "MinimapIcon") { minimapIdx = (byte)i; break; }

        uint oldNikoId;
        uint nextNikoId;
        bool replace;
        long generation;
        // Increment NikoGeneration and invalidate the old placement under state.Gate without holding any lock across
        // network sends; only the winning generation may publish its newly created Niko.
        await state.Gate.WaitAsync();
        try
        {
            if (stillValid is not null && !stillValid()) return;
            if (encounter.NikoAt == deposit.Index) return;
            generation = ++encounter.NikoGeneration;
            oldNikoId = encounter.Niko?.Id ?? encounter.NikoId;
            replace = encounter.NikoAt >= 0 || (oldNikoId != 0 && player.Area.Objects.Has(oldNikoId));
            encounter.NikoAt = -1;
            Volatile.Write(ref encounter.Niko, null);
            if (replace || oldNikoId == 0)
            {
                nextNikoId = instance.World.TakeObjectId();
                instance.ContentState["delve.sulphite.object.niko"] = nextNikoId.ToString();
            }
            else
            {
                nextNikoId = oldNikoId;
            }
            encounter.NikoId = 0;
        }
        finally { state.Gate.Release(); }

        if (oldNikoId != 0)
        {
            var oldPeers = InGame.Keys.Where(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea).ToList();
            if (!oldPeers.Contains(player) && !player.Closed && !player.LeavingArea) oldPeers.Add(player);
            foreach (var peer in oldPeers)
            {
                lock (peer.Npcs)
                {
                    peer.Npcs.Remove(oldNikoId);
                    if (peer.TalkingTo == oldNikoId)
                    {
                        peer.TalkingTo = 0;
                        peer.InNpcTalk = false;
                    }
                }
                peer.RemoveBlocker(oldNikoId);
                if (_playerSulphite.TryGetValue(peer, out var peerState) && Volatile.Read(ref peerState.SeenNikoId) == oldNikoId)
                    Volatile.Write(ref peerState.SeenNikoId, 0);
            }
        }

        if (replace && oldNikoId != 0 && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance))
            await RemoveSceneObject(modPlayer, oldNikoId, minimapIdx);

        if (Volatile.Read(ref encounter.NikoGeneration) != generation
            || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance)
            || (stillValid is not null && !stillValid()))
            return;

        var at = NikoCell(player, deposit);
        float rotation = MathF.Atan2(deposit.X - at.X, -(deposit.Y - at.Y));
        // Spawn DelveMinerPortal (1 -> 2 -> 3) beside Wild Niko when he emerges at a deposit.
        if (QuestObjectTypes.Find(DelveMinerPortalType) is { } pInfo && QuestObject.CanSerialize(pInfo.Components, false))
        {
            uint portalId = instance.World.TakeObjectId();
            var pObj = new QuestObject(at.X, at.Y, pInfo.Components, rotation, Model: pInfo.AnimatedModel) { TransitionState = 1 };
            var pBlob = pObj.Blob();
            uint portalTypeHash = InstanceEntities.ObjectTypeHash(DelveMinerPortalType);
            var createdFor = new HashSet<Player>();
            foreach (var m in InGame.Keys.Where(c => ReferenceEquals(c.Instance, instance) && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed).ToList())
            {
                var prevView = Program.ViewOf.Value;
                Program.ViewOf.Value = m;
                try
                {
                    if (await global::Game.SendWorldCreate(PlayerOf(m), portalId,
                            InstanceEntities.CreateObject(portalId, portalTypeHash, pBlob),
                            $"0x02bb DelveMinerPortal 0x{portalId:x} at ({at.X}, {at.Y})"))
                        createdFor.Add(m);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
                finally { Program.ViewOf.Value = prevView; }
            }
            int transIdx = -1;
            for (int i = 0; i < pInfo.Components.Count; i++)
                if (pInfo.Components[i] == "Transitionable") { transIdx = i; break; }
            if (transIdx >= 0 && createdFor.Count > 0)
            {
                var capturedInstance = instance;
                IEnumerable<Player> LivePortalPeers() =>
                    createdFor.Where(c => ReferenceEquals(c.Instance, capturedInstance) && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed);
                Player? LivePortalPeer() => LivePortalPeers().FirstOrDefault();
                async Task SendPortalToCreatedPeers(Func<Player, Task> send)
                {
                    foreach (var m in LivePortalPeers().ToList())
                    {
                        var prevView = Program.ViewOf.Value;
                        Program.ViewOf.Value = m;
                        try { await send(m); }
                        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
                        finally { Program.ViewOf.Value = prevView; }
                    }
                }
                SendAfter(player, 0.25, async () =>
                {
                    if (LivePortalPeer() is not { } live) return;
                    await SendPortalToCreatedPeers(m => global::Game.SendWorldRecord(PlayerOf(m), portalId,
                        InstanceEntities.TransitionableUpdate(portalId, (byte)transIdx, 2),
                        $"DelveMinerPortal 0x{portalId:x} state 2"));
                    SendAfter(live, 2.5, async () =>
                    {
                        if (LivePortalPeer() is not { } liveClose) return;
                        await SendPortalToCreatedPeers(m => global::Game.SendWorldRecord(PlayerOf(m), portalId,
                            InstanceEntities.TransitionableUpdate(portalId, (byte)transIdx, 3),
                            $"DelveMinerPortal 0x{portalId:x} state 3"));
                        SendAfter(liveClose, 0.8, async () =>
                        {
                            if (LivePortalPeer() is null) return;
                            await SendPortalToCreatedPeers(m => global::Game.SendWorldRemoval(PlayerOf(m), portalId, null));
                        });
                    });
                });
            }
        }
        // Let Positioned follow the client's ground, as town NPCs do; a fixed Z pins Wild Niko above uneven terrain.
        var obj = new NpcObject(at.X, at.Y, npc.Components!, rotation, npc.StateMachine, npc.TransitionState, npc.Model);
        if (!await global::Game.SendWorldCreate(modPlayer, nextNikoId,
                InstanceEntities.CreateObject(nextNikoId, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
                "Niko at sulphite deposit"))
            return;
        await global::Game.SendWorldRecord(modPlayer, nextNikoId, InstanceProtocol.EnterWakeZone(nextNikoId));

        var placement = new NikoPlacement(nextNikoId, deposit.Index, at.X, at.Y);
        var spawnedNiko = new SpawnedNpc(npc, at.X, at.Y);
        bool actorNiko = npc.Components!.Contains("Actor");
        bool superseded = false;
        // Publish (NikoId, NikoAt, Niko) together under state.Gate ONLY if our generation still leads; otherwise retire
        // the superseded Niko outside the lock so no orphan actor remains in the instance.
        await state.Gate.WaitAsync();
        try
        {
            if (encounter.NikoGeneration != generation
                || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance))
            {
                superseded = true;
            }
            else
            {
                encounter.NikoId = nextNikoId;
                encounter.NikoAt = deposit.Index;
                Volatile.Write(ref encounter.Niko, placement);
                var activePeers = InGame.Keys.Where(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea).ToList();
                if (!activePeers.Contains(player) && !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance))
                    activePeers.Add(player);
                foreach (var peer in activePeers)
                {
                    if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance)) continue;
                    var peerState = _playerSulphite.GetOrCreateValue(peer);
                    RegisterNikoOnPeer(peer, peerState, nextNikoId, spawnedNiko, at.X, at.Y, actorNiko);
                }
            }
        }
        finally { state.Gate.Release(); }

        if (superseded)
        {
            var cleanupPeer = (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance))
                ? player
                : InGame.Keys.FirstOrDefault(p => ReferenceEquals(p.Instance, instance) && !p.Closed && !p.LeavingArea);
            if (cleanupPeer is not null)
                await RemoveSceneObject(PlayerOf(cleanupPeer), nextNikoId, minimapIdx);
        }
    }


    async Task<bool> MineSulphite(IModuleContext module, Player player, uint objectId, double requestedAt)
    {
        if (player.Instance is null || !_sulphite.TryGetValue(player.Instance, out var state)
            || state.Encounter is not { } encounter
            || encounter.Deposits.FirstOrDefault(d => d.Id == objectId) is not { } deposit) return false;
        if (player.PlayerLife == 0 || player.LeavingArea || player.Closed || !module.Lifetime.IsActive) return true;
        var instance = player.Instance;
        if (instance.HasState(MinedKey(deposit.Index))) return true;
        var world = WorldOf(PlayerOf(player));
        if (!await world.WalkUpTo(deposit.X, deposit.Y, 4, requestedAt) || player.Instance != instance) return true;
        List<(Player Player, ushort Before, ushort After)> awards = [];
        List<Player> oreIntercepted = [];
        bool ClaimValid() => module.Lifetime.IsActive && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Instance, instance) && ReferenceEquals(state.Encounter, encounter)
            && !instance.HasState(MinedKey(deposit.Index)) && !encounter.Depleted.ContainsKey(deposit.Id);

        if (!ClaimValid()) return true;
        // Move Wild Niko outside the claim semaphore (and close talking peers outside NikoGate) so slow peer sends
        // never block concurrent claims; re-check all claim preconditions after awaiting.
        if (Volatile.Read(ref encounter.NikoAt) != deposit.Index)
            await MoveNikoGuarded(PlayerOf(player), state, encounter, deposit, ClaimValid);
        if (!ClaimValid()) return true;

        // Serialize the claim even when uses arrive outside the normal instance message loop.
        await state.Gate.WaitAsync();
        try
        {
            if (!ClaimValid()) return true;
            var recipients = InGame.Keys.Where(p => ReferenceEquals(p.Instance, instance) && p.Connection.PlayerSent && !p.LeavingArea && !p.Closed && p.PlayerLife > 0
                && LeagueFor(p).Modules.Contains(module.Manifest.Id) && MapSulphite.Distance(p.Walk.Position(AreaTime(p)), (deposit.X, deposit.Y)) <= 150).ToList();
            if (!recipients.Contains(player)) recipients.Add(player);

            var accounts = recipients.GroupBy(PersonalStashOf).ToArray();
            List<(Player[] Account, int Gain)> intercepted = [];
            bool interceptSulphite = encounter.Mods.Get(Stat.MapSulphiteGrantsRandomOreInstead) > 0;
            bool doubleYield = GameServer.Core.World.RandomRolls.Chance(
                encounter.Mods.Get(Stat.MapDoubleSulphiteMinedChancePct), 100, AreaRng(player));
            Saves.Atomically(() =>
            {
                foreach (var account in accounts)
                {
                    var recipient = account.First();
                    var recipientWorld = WorldOf(PlayerOf(recipient));
                    int gain = MapSulphite.Yield(encounter.AreaLevel, encounter.Mods,
                        account.Any(member => CharacterName(member).Equals(encounter.Owner, StringComparison.OrdinalIgnoreCase)),
                        accounts.Length);
                    if (doubleYield) gain = (int)Math.Min(int.MaxValue, 2L * gain);
                    if (interceptSulphite)
                    {
                        intercepted.Add((account.ToArray(), gain));
                        continue;
                    }
                    ushort before = 0, after = 0;
                    SulphiteAccount(recipient, recipientWorld).Change(SulphiteKey, old =>
                    {
                        before = ushort.TryParse(old, out var n) ? n : (ushort)0;
                        after = MapSulphite.Credit(before, gain, Capacity(recipientWorld));
                        return after.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    });
                    foreach (var member in account) awards.Add((member, before, after));
                }
                return true;
            });
            foreach (var (account, gain) in intercepted)
            {
                var recipient = account[0];
                if (VillageResourceHooks.TryInterceptSulphite(recipient, gain, encounter.Mods))
                {
                    oreIntercepted.Add(recipient);
                }
                else
                {
                    var recipientWorld = WorldOf(PlayerOf(recipient));
                    ushort before = 0, after = 0;
                    Saves.Atomically(() =>
                    {
                        SulphiteAccount(recipient, recipientWorld).Change(SulphiteKey, old =>
                        {
                            before = ushort.TryParse(old, out var n) ? n : (ushort)0;
                            after = MapSulphite.Credit(before, gain, Capacity(recipientWorld));
                            return after.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        });
                        return true;
                    });
                    foreach (var member in account) awards.Add((member, before, after));
                }
            }
            player.Instance.SetState(MinedKey(deposit.Index));
            if (MapSulphite.Fumes(encounter.Mods))
                foreach (var (id, monster) in player.Area.Monsters)
                    if (monster.Hostile && monster.Life > 0 && !monster.Dead
                        && MapSulphite.Distance(monster.Walk.Position(AreaTime(player)), (deposit.X, deposit.Y)) <= MapSulphite.FumesRadius)
                        MapSulphite.Enrage(player.Instance, id, monster);
        }
        finally { state.Gate.Release(); }
        bool allMined = encounter.Deposits.All(d => player.Instance.HasState(MinedKey(d.Index)));
        bool hasPackedWithEnergy = encounter.Mods.Get(Stat.MapAdditionalMaximumAllElementalResistancesPctPerSulphiteVeinMined) != 0
            || encounter.Mods.Get(Stat.MapDamagePlusPctPerSulphiteVeinMined) != 0
            || encounter.Mods.Get(Stat.MapMovementVelocityPlusPctPerSulphiteVeinMined) != 0;
        foreach (var (recipient, before, after) in awards)
        {
            AtlasKeystoneMechanics.RecordSulphiteVeinMined(recipient);
            var p = PlayerOf(recipient);
            if (hasPackedWithEnergy) await WorldOf(p).RefreshStats();
            await p.Send(InstanceDelve.SulphiteChanged(before, after), $"Sulphite mined: {before} -> {after} (deposit {deposit.Index + 1})");
            bool firstMine;
            var unlockFlags = new List<int>();
            lock (recipient.Character.LeagueQuestFlags)
            {
                firstMine = !recipient.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
                if (firstMine)
                    unlockFlags.Add(Quests.League.NikoHaveMinedSulphite);
                if (!recipient.Character.LeagueQuestFlags.Contains(Quests.League.DelveSulphiteUnlocked))
                    unlockFlags.Add(Quests.League.DelveSulphiteUnlocked);
            }
            if (unlockFlags.Count > 0)
                await SetLeagueQuestFlags(recipient, unlockFlags);
            if (after >= DelveMine.FirstDepthCost && !recipient.Character.HasQuestFlag(NikoEnoughSulphiteFlag))
                await SetQuestFlags(recipient, [NikoEnoughSulphiteFlag]);
            var voice = firstMine ? NikoFirstOreFoundAudio
                : after >= Capacity(WorldOf(p)) ? NikoFullGeneratorAudio
                : NikoClaimOreAudio;
            if (voice is var (npcRow, audioRow))
                await p.Send(InstanceNpcs.TextAudio(0, npcRow, audioRow),
                    $"0x01c7 Niko sulphite callout (NPCs {npcRow}, NPCTextAudio {audioRow})");
        }
        foreach (var recipient in oreIntercepted)
        {
            AtlasKeystoneMechanics.RecordSulphiteVeinMined(recipient);
            var p = PlayerOf(recipient);
            if (hasPackedWithEnergy) await WorldOf(p).RefreshStats();
            bool firstMine;
            var unlockFlags = new List<int>();
            lock (recipient.Character.LeagueQuestFlags)
            {
                firstMine = !recipient.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
                if (firstMine)
                    unlockFlags.Add(Quests.League.NikoHaveMinedSulphite);
                if (!recipient.Character.LeagueQuestFlags.Contains(Quests.League.DelveSulphiteUnlocked))
                    unlockFlags.Add(Quests.League.DelveSulphiteUnlocked);
            }
            if (unlockFlags.Count > 0)
                await SetLeagueQuestFlags(recipient, unlockFlags);
            var voice = firstMine ? NikoFirstOreFoundAudio : NikoClaimOreAudio;
            if (voice is var (npcRow, audioRow))
                await p.Send(InstanceNpcs.TextAudio(0, npcRow, audioRow),
                    $"0x01c7 Niko sulphite callout (ore-intercepted, NPCs {npcRow}, NPCTextAudio {audioRow})");
        }
        int minedNow = encounter.Deposits.Count(d => player.Instance.HasState(MinedKey(d.Index)));
        int totalNow = encounter.Deposits.Length;
        foreach (var peer in InGame.Keys.Where(c => ReferenceEquals(c.Instance, player.Instance)
            && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed))
        {
            if (allMined)
            {
                if (ClientHasQuestFlag(peer, NikoMissionFailedFlag))
                    await SetQuestFlags(peer, [NikoMissionFailedFlag], on: false);
                if (!ClientHasQuestFlag(peer, NikoMissionCompleteFlag))
                    await SetQuestFlags(peer, [NikoMissionCompleteFlag]);
            }
            await SyncNikoTracker(peer, minedNow, totalNow, allMined);
        }
        if (player.Instance == instance && !player.Closed && !player.LeavingArea)
            await ShowMined(PlayerOf(player), state, encounter, deposit);
        // Only the winning claim reaches here, including when village ore replaced the sulphite.
        if (player.Instance == instance && !player.Closed && !player.LeavingArea)
            await ReleaseSpirits(player, encounter, deposit);
        return true;
    }

    static async Task SulphiteGuards(Player player, SulphiteEncounter encounter, Deposit deposit)
    {
        // Authored mine inhabitants, not ordinary packs from the surrounding map.
        string[] varieties = ["Metadata/Monsters/Spiders/DelveSpiderPacks", "Metadata/Monsters/Spiders/DelveSpiderPacksMedium"];
        for (int i = 0; i < 8 && !player.Closed && !player.LeavingArea; i++)
            if (Monsters.Find(varieties[(i + deposit.Index) % varieties.Length]) is { Supported: true } variety)
            {
                double angle = i * Math.Tau / 8;
                var at = player.Layout.Near((deposit.X + (int)(22 * Math.Cos(angle)), deposit.Y + (int)(22 * Math.Sin(angle))));
                await SpawnMonster(player, variety, (byte)encounter.AreaLevel, GameServer.Core.Protocol.Instance.MonsterRarity.Normal, at.X, at.Y);
            }
    }
}
