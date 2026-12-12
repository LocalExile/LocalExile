using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using GameServer.Core;

namespace GameServer.Modules.Delve;

public sealed partial class DelveModule
{
    // Dedicated IDs make a module reload replace its own presentation rather than leave duplicate deposits/Nikos.
    const uint MineralFirstId = 0x0d100000, WildNikoId = MineralFirstId + 3;
    const int SulphiteGuardsPerDeposit = 8;
    const string Hatchling = "Metadata/Monsters/Spiders/DelveSpiderPacks";
    const string Skitterling = "Metadata/Monsters/Spiders/DelveSpiderPacksMedium";
    sealed record Deposit(uint Id, int Index, int X, int Y, string Type);
    sealed record NikoPlacement(int Index, int X, int Y);
    static string GuardRewardKey(uint id) => $"delve.sulphite.guard.{id}";
    sealed class SulphiteEncounter
    {
        public required int AreaLevel;
        /// <summary>The map mods the instance plays with (Game.MapModsOf: its area stats), or MapMods.None in the campaign.</summary>
        public required MapMods Mods;
        public required string Owner;
        public required Deposit[] Deposits;
        public readonly ConcurrentDictionary<uint, byte> Depleted = new();
        public readonly ConcurrentDictionary<uint, byte> Enraged = new();
        public int NikoAt = -1;
        public NikoPlacement? Niko;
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
        GameEvents.Kill.Add(module.Manifest.Id, RewardSulphiteGuard);
        GameEvents.PlayerLeaving.Add(module.Manifest.Id, (player, _) => { _playerSulphite.Remove(player); return Task.CompletedTask; });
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
            if (!ps.Joined) await EnsureSulphite(module, p);
            double now = AreaTime(player);
            if (now >= ps.GaugeAt)
            {
                // Outside a mine the native HUD times out its transient resource bar. A loss-side UI event refreshes
                // that timeout without a gain popup; its target is always the real saved balance, never a debit.
                ushort amount = Sulphite(player, WorldOf(p));
                await p.Send(InstanceDelve.SulphiteChanged(amount < ushort.MaxValue ? (ushort)(amount + 1) : amount, amount));
                ps.GaugeAt = now + 3;
            }
            if (!ps.DiscoveredAudioSent && !player.Closed && !player.LeavingArea && player.Connection.PlayerSent)
            {
                var pos = player.Walk.Position(now);
                bool nearUnmined = false;
                for (int i = 0; i < encounter.Deposits.Length; i++)
                {
                    var dep = encounter.Deposits[i];
                    if (!player.Instance.HasState(MinedKey(dep.Index))
                        && MapSulphite.Distance(pos, (dep.X, dep.Y)) <= Quests.SightRange)
                    {
                        nearUnmined = true;
                        break;
                    }
                }
                if (nearUnmined)
                {
                    ps.DiscoveredAudioSent = true;
                    if (!player.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite)
                        && NikoFindFirstOreAudio is var (npcRow, audioRow))
                        await p.Send(InstanceNpcs.TextAudio(0, npcRow, audioRow),
                            $"0x01c7 Niko NikoFindFirstOre (NPCs {npcRow}, NPCTextAudio {audioRow})");
                    else if (!player.Character.HasQuestFlag(NikoEnoughSulphiteFlag)
                        && NikoFirstOreFoundAudio is var (npcRow2, audioRow2))
                        await p.Send(InstanceNpcs.TextAudio(0, npcRow2, audioRow2),
                            $"0x01c7 Niko NikoFirstOreFound (NPCs {npcRow2}, NPCTextAudio {audioRow2})");
                }
            }
            foreach (var deposit in encounter.Deposits)
                if (player.Instance.HasState(MinedKey(deposit.Index)) && encounter.Depleted.TryAdd(deposit.Id, 0))
                {
                    await ShowDeposit(module, p, encounter, deposit, replace: true);
                    await MoveNiko(module, p, encounter, deposit);
                }
            // Shared monsters keep their encounter stats across a Delve module reload and a new observer joining.
            if (!MapSulphite.Fumes(encounter.Mods) || encounter.Depleted.IsEmpty) return;
            foreach (var (id, m) in player.Area.Monsters)
                if (!m.Dead && !m.Asleep && m.Life > 0 && !encounter.Enraged.ContainsKey(id)
                    && m.EncounterStats is { } stats && stats.ContainsKey(MapSulphite.EnragedQuantity)
                    && MapSulphite.Enraged(player.Instance, id) && encounter.Enraged.TryAdd(id, 0))
                    player.Area.Buffs.Set(id, new(2420));
        }));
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
        if (state.Checked && (state.Encounter is null || ps.Joined)) return;
        await state.Gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            if (!state.Checked)
            {
                if (!global::Game.AllowsRandomLeagueEncounters(player) || player.Layout.Walkable is null)
                {
                    state.Checked = true;
                    return;
                }
                var opened = global::Game.MapRunOf(player);
                string areaId = opened?.Area.Id ?? player.Layout.Id;
                int areaLevel = Math.Clamp(opened is { Area.Level: > 0 } ? opened.Area.Level : ServerLevels.AreaLevel(areaId), 1, 100);
                var mods = global::Game.MapModsOf(player) ?? opened?.Mods ?? MapMods.None;
                bool guaranteedMinesIntro = areaId == "1_4_3_1"
                    && !player.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
                if ((!guaranteedMinesIntro && !MapSulphite.Present(player, areaId, mods))
                    || !ClientTables.Has("DelveResourcePerLevel") || !ClientTables.Has("DelveUpgrades"))
                {
                    state.Checked = true;
                    return;
                }
                var positions = MapSulphite.Positions(player.Layout, player.Seed);
                var encounter = new SulphiteEncounter
                {
                    AreaLevel = areaLevel, Owner = opened?.Owner ?? CharacterName(player), Mods = mods,
                    Deposits = positions.Select((p, i) => new Deposit(MineralFirstId + (uint)i, i, p.X, p.Y, (player.Seed + i) % 3 == 0 ? MapSulphite.Chest : MapSulphite.Vein)).ToArray(),
                };
                state.Encounter = encounter;
                bool guardedHoards = mods.Get(Stat.MapSulphiteVeinsAreGuardedByDelveMonstersGrantingSulphiteOnDeath) > 0;
                foreach (var deposit in encounter.Deposits)
                {
                    await ShowDeposit(module, modPlayer, encounter, deposit, replace: true);
                    if (player.Instance.HasState(MinedKey(deposit.Index))) encounter.Depleted.TryAdd(deposit.Id, 0);
                    if ((guardedHoards || MapSulphite.Fumes(mods)) && !player.Instance.HasState(MinedKey(deposit.Index))
                        && player.Instance.SetState($"delve.sulphite.guards.{deposit.Index}"))
                        await SulphiteGuards(player, encounter, deposit, guardedHoards);
                }
                if (encounter.Deposits.Length > 0) await MoveNiko(module, modPlayer, encounter, encounter.Deposits[0]);
                state.Checked = true;
                await modPlayer.Send(DelveData(modPlayer), "Map sulphite and equipment");
                await SyncNikoMissionFlags(player, encounter);
                ps.Joined = true;
                module.Log($"Sulphite: {encounter.Deposits.Length} deposits in {player.Layout.Id}/{player.Seed}, owner {encounter.Owner}, level {encounter.AreaLevel}, quantity {encounter.Mods.Quantity}%, owner bonus {encounter.Mods.Get(Stat.MapOwnerSulphiteGainedPlusPct)}%");
                return;
            }
            if (state.Encounter is { } existing && !ps.Joined)
            {
                // Late joiner / party member: deposits and Wild Niko are already in AreaObjectRecords, so only attach
                // this player's walk blockers, NPC map entry, and delve resource data without recreating world objects.
                var world = WorldOf(modPlayer);
                foreach (var deposit in existing.Deposits)
                    world.SetBlocker(deposit.Id, deposit.X, deposit.Y, 4);
                var niko = Volatile.Read(ref existing.Niko);
                int nikoAt = niko?.Index ?? Volatile.Read(ref existing.NikoAt);
                if (nikoAt >= 0 && nikoAt < existing.Deposits.Length)
                {
                    var dep = existing.Deposits[nikoAt];
                    string type = "Metadata/NPC/League/Delve/DelveMinerWild" + (dep.Type == MapSulphite.Chest ? "Chest" : "Vein");
                    if (Npcs.Find(type) is { Supported: true } npc)
                    {
                        var at = niko is not null ? (niko.X, niko.Y) : NikoCell(player, dep);
                        lock (player.Npcs) player.Npcs[WildNikoId] = new SpawnedNpc(npc, at.X, at.Y);
                        world.SetBlocker(WildNikoId, at.X, at.Y, 2);
                    }
                }
                await modPlayer.Send(DelveData(modPlayer), "Map sulphite and equipment");
                await SyncNikoMissionFlags(player, existing);
                ps.Joined = true;
            }
        }
        finally { state.Gate.Release(); }
    }

    static async Task SyncNikoMissionFlags(Player player, SulphiteEncounter encounter)
    {
        if (encounter.Deposits.Length == 0 || player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        bool allMined = encounter.Deposits.All(d => player.Instance.HasState(MinedKey(d.Index)));
        if (allMined)
        {
            if (!ClientHasQuestFlag(player, NikoMissionCompleteFlag))
                await SetQuestFlags(player, [NikoMissionCompleteFlag]);
        }
        else if (!ClientHasQuestFlag(player, NikoMissionReceivedFlag))
            await SetQuestFlags(player, [NikoMissionReceivedFlag]);
    }

    static async Task ShowDeposit(IModuleContext module, IPlayer modPlayer, SulphiteEncounter encounter, Deposit deposit, bool replace)
    {
        var player = PlayerOf(modPlayer); var world = WorldOf(modPlayer);
        if (replace) await RemoveSceneObject(modPlayer, deposit.Id, minimapIconComponent: 4);
        bool mined = player.Instance.HasState(MinedKey(deposit.Index));
        await global::Game.SendWorldCreate(modPlayer, deposit.Id, InstanceEntities.CreateObject(deposit.Id, InstanceEntities.ObjectTypeHash(deposit.Type),
            MapSulphite.Blob(deposit.X, deposit.Y, player.Layout.GroundHeight(deposit.X, deposit.Y), mined, MapSulphite.Fumes(encounter.Mods))),
            $"Sulphite deposit {deposit.Index + 1} ({deposit.X}, {deposit.Y}), mined={mined}");
        await global::Game.SendWorldRecord(modPlayer, deposit.Id, InstanceProtocol.EnterWakeZone(deposit.Id));
        player.SetObjectBlocker(deposit.Id, deposit.X, deposit.Y, 4, QuestObjectTypes.Find(deposit.Type)?.ActorOrChest == true);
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

    static async Task MoveNiko(IModuleContext module, IPlayer modPlayer, SulphiteEncounter encounter, Deposit deposit)
    {
        if (Volatile.Read(ref encounter.NikoAt) == deposit.Index) return;
        var player = PlayerOf(modPlayer); var world = WorldOf(modPlayer);
        string type = "Metadata/NPC/League/Delve/DelveMinerWild" + (deposit.Type == MapSulphite.Chest ? "Chest" : "Vein");
        if (Npcs.Find(type) is not { Supported: true } npc) return;
        if (Interlocked.Exchange(ref encounter.NikoAt, deposit.Index) == deposit.Index) return;
        var at = NikoCell(player, deposit);
        Volatile.Write(ref encounter.Niko, new NikoPlacement(deposit.Index, at.X, at.Y));
        float rotation = MathF.Atan2(deposit.X - at.X, -(deposit.Y - at.Y));
        var peers = InGame.Keys.Where(p => ReferenceEquals(p.Instance, player.Instance) && !p.Closed && !p.LeavingArea).ToList();
        if (!peers.Contains(player) && !player.Closed && !player.LeavingArea) peers.Add(player);
        foreach (var peer in peers)
        {
            bool closeNiko = false;
            lock (peer.Npcs)
            {
                if (peer.TalkingTo == WildNikoId)
                {
                    peer.TalkingTo = 0;
                    peer.InNpcTalk = false;
                    closeNiko = true;
                }
            }
            if (closeNiko)
                await Send(peer, InstanceNpcs.Talk(0), "0x0084 close Wild Niko dialogue before move");
            peer.RemoveBlocker(WildNikoId);
        }
        byte? minimapIdx = null;
        if (npc.Components is { Count: > 0 } comps)
            for (int i = 0; i < comps.Count; i++)
                if (comps[i] == "MinimapIcon") { minimapIdx = (byte)i; break; }
        await RemoveSceneObject(modPlayer, WildNikoId, minimapIdx);
        // Let Positioned follow the client's ground, as town NPCs do; a fixed Z pins Wild Niko above uneven terrain.
        var obj = new NpcObject(at.X, at.Y, npc.Components!, rotation, npc.StateMachine, npc.TransitionState, npc.Model);
        await global::Game.SendWorldCreate(modPlayer, WildNikoId, InstanceEntities.CreateObject(WildNikoId, InstanceEntities.ObjectTypeHash(type), obj.Blob()), "Niko at sulphite deposit");
        await global::Game.SendWorldRecord(modPlayer, WildNikoId, InstanceProtocol.EnterWakeZone(WildNikoId));
        var spawnedNiko = new SpawnedNpc(npc, at.X, at.Y);
        bool actorNiko = npc.Components!.Contains("Actor");
        foreach (var peer in peers)
        {
            lock (peer.Npcs) peer.Npcs[WildNikoId] = spawnedNiko;
            peer.SetObjectBlocker(WildNikoId, at.X, at.Y, 2, actorNiko);
        }
    }

    async Task<bool> MineSulphite(IModuleContext module, Player player, uint objectId, double requestedAt)
    {
        if (player.Instance is null || !_sulphite.TryGetValue(player.Instance, out var state)
            || state.Encounter is not { } encounter
            || encounter.Deposits.FirstOrDefault(d => d.Id == objectId) is not { } deposit) return false;
        if (player.PlayerLife == 0 || player.LeavingArea || player.Closed || !module.Lifetime.IsActive) return true;
        var world = WorldOf(PlayerOf(player));
        if (!await world.WalkUpTo(deposit.X, deposit.Y, 4, requestedAt)) return true;
        List<(Player Player, ushort Before, ushort After)> awards = [];
        List<Player> oreIntercepted = [];
        // Serialize the claim even when uses arrive outside the normal instance message loop.
        await state.Gate.WaitAsync();
        try
        {
            if (!module.Lifetime.IsActive || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Instance.HasState(MinedKey(deposit.Index))) return true;
            var recipients = InGame.Keys.Where(p => ReferenceEquals(p.Instance, player.Instance) && p.Connection.PlayerSent && !p.LeavingArea && !p.Closed && p.PlayerLife > 0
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
            bool firstMine = !recipient.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
            var unlockFlags = new List<int>();
            if (firstMine)
                unlockFlags.Add(Quests.League.NikoHaveMinedSulphite);
            if (!recipient.Character.LeagueQuestFlags.Contains(Quests.League.DelveSulphiteUnlocked))
                unlockFlags.Add(Quests.League.DelveSulphiteUnlocked);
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
            bool firstMine = !recipient.Character.LeagueQuestFlags.Contains(Quests.League.NikoHaveMinedSulphite);
            var unlockFlags = new List<int>();
            if (firstMine)
                unlockFlags.Add(Quests.League.NikoHaveMinedSulphite);
            if (!recipient.Character.LeagueQuestFlags.Contains(Quests.League.DelveSulphiteUnlocked))
                unlockFlags.Add(Quests.League.DelveSulphiteUnlocked);
            if (unlockFlags.Count > 0)
                await SetLeagueQuestFlags(recipient, unlockFlags);
            var voice = firstMine ? NikoFirstOreFoundAudio : NikoClaimOreAudio;
            if (voice is var (npcRow, audioRow))
                await p.Send(InstanceNpcs.TextAudio(0, npcRow, audioRow),
                    $"0x01c7 Niko sulphite callout (ore-intercepted, NPCs {npcRow}, NPCTextAudio {audioRow})");
        }
        if (allMined)
        {
            foreach (var peer in InGame.Keys.Where(c => ReferenceEquals(c.Instance, player.Instance)
                && c.Connection.PlayerSent && !c.LeavingArea && !c.Closed).Distinct())
            {
                if (ClientHasQuestFlag(peer, NikoMissionFailedFlag))
                    await SetQuestFlags(peer, [NikoMissionFailedFlag], on: false);
                if (!ClientHasQuestFlag(peer, NikoMissionCompleteFlag))
                    await SetQuestFlags(peer, [NikoMissionCompleteFlag]);
            }
        }
        await global::Game.SendWorldRecord(PlayerOf(player), deposit.Id, InstanceEntities.StateMachineUpdate(deposit.Id, 5, MapSulphite.States(true, MapSulphite.Fumes(encounter.Mods))), "Mine sulphite deposit");
        await MoveNiko(module, PlayerOf(player), encounter, deposit);
        await global::Game.SendWorldRecord(PlayerOf(player), WildNikoId, InstanceProtocol.AnimationUpdate(WildNikoId, 0, deposit.Type == MapSulphite.Chest ? 7u : 2u, 1), "Niko mines the sulphite");
        return true;
    }

    static void RewardSulphiteGuard(KillContext kill)
    {
        if (kill.VarietyId is not (Hatchling or Skitterling) || kill.Player.Instance is not { } instance
            || !ReferenceEquals(kill.Player.Area.Monsters.GetValueOrDefault(kill.Monster.ObjectId), kill.Monster)) return;

        string key = GuardRewardKey(kill.Monster.ObjectId);
        if (!instance.ContentState.TryRemove(key, out var saved)
            || !int.TryParse(saved, CultureInfo.InvariantCulture, out int reward) || reward <= 0) return;

        // A transfer can discard projectile and minion output queues. Only the notification may wait.
        ushort before, after;
        try { (before, after) = CreditBonusSulphite(kill.Player, reward); }
        catch
        {
            instance.ContentState.TryAdd(key, saved);
            throw;
        }
        if (after <= before) return;
        var packet = InstanceDelve.SulphiteChanged(before, after);
        string log = $"Guarded Hoards: {before} -> {after}";
        if (kill.CommittedOutput is { } output) output.Add((packet, log));
        else kill.Later(() => PlayerOf(kill.Player).Send(packet, log));
    }

    static async Task SulphiteGuards(Player player, SulphiteEncounter encounter, Deposit deposit, bool guardedHoards)
    {
        int amount = guardedHoards ? MapSulphite.GuardYield(encounter.AreaLevel, SulphiteGuardsPerDeposit) : 0;
        string reward = amount.ToString(CultureInfo.InvariantCulture);
        var instance = player.Instance;
        // Authored mine inhabitants, not ordinary packs from the surrounding map.
        string[] varieties = [Hatchling, Skitterling];
        for (int i = 0; i < SulphiteGuardsPerDeposit && !player.Closed && !player.LeavingArea; i++)
            if (Monsters.Find(varieties[(i + deposit.Index) % varieties.Length]) is { Supported: true } variety)
            {
                double angle = i * Math.Tau / SulphiteGuardsPerDeposit;
                var at = player.Layout.Near((deposit.X + (int)(22 * Math.Cos(angle)), deposit.Y + (int)(22 * Math.Sin(angle))));
                if (amount <= 0)
                    await SpawnMonster(player, variety, (byte)encounter.AreaLevel, MonsterRarity.Normal, at.X, at.Y);
                else
                    await SpawnEncounterMonster(player, variety, (byte)encounter.AreaLevel, MonsterRarity.Normal, at.X, at.Y,
                        MonsterModSet.None, () => ReferenceEquals(player.Instance, instance),
                        id => instance.ContentState[GuardRewardKey(id)] = reward);
            }
    }
}
