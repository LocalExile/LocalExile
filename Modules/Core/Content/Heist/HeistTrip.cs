using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;

namespace GameServer.Modules.Heist;

/// <summary>A Heist instance. The ticket carries every signed wing and the original
/// mission slot; the owner commits payment only after reaching a generated, playable instance.</summary>
static class HeistTrip
{
    internal const string Paid = "Heist.signed";
    const string HardModeKey = "Heist.hardMode";
    const string StateKey = "Heist.contract", Portal = "Heist.portal";
    // The kept signature (HeistSignature) the owner's first arrival spends.
    const string Token = "Heist.token";
    static readonly ConditionalWeakTable<MapDevice.Run, HeistContractPlan> Plans = new();

    // Back through the heist's exit the player arrives outside the harbour's mission portal (GameEvents.ArrivalSpot).
    const byte ArrivalOutsideLaunch = 0x48;

    // The heist's way out: retail's MiscellaneousObjects/HeistPortalEffect (a MultiplexPortal registered by MiscObjects in every
    // area) drawn with AdiyahPortal/heist_exit_portal.ao. Heist/Objects/MissionExitPortalDisabled is placed only by the grand
    // heist boss-arena rooms, so a contract wing's client never registers it ("Unknown object type serialized by server").
    static readonly uint ExitTypeHash = InstanceEntities.ObjectTypeHash("Metadata/MiscellaneousObjects/HeistPortalEffect");
    const string ExitModel = "Metadata/Effects/Microtransactions/Town_Portals/AdiyahPortal/heist_exit_portal.ao";
    // The client draws a listed portal with its 0x008f entry's MicrotransactionPortalVariations row, over the create's model:
    // the Adiyah row (MiscObject 445 = HeistPortalEffect), or the player's own portal effect would show.
    static ushort? ExitVariation => (ushort?)Cosmetics.Portals.FirstOrDefault(c => c.Ao.Contains("/AdiyahPortal/"))?.Index;
    internal static HeistContractPlan? Plan(MapDevice.Run? run)
    {
        if (run?.ContentData?.GetValueOrDefault(StateKey) is not { } hex) return null;
        if (Plans.TryGetValue(run, out var existing)) return existing;
        byte[] state;
        try { state = Convert.FromHexString(hex); }
        catch (FormatException) { return null; }
        var plan = HeistContractPlan.Restore(run.Area.Id, (byte)run.Area.Level, state, run.ContentData.ContainsKey(HardModeKey));
        if (plan is not null) Plans.AddOrUpdate(run, plan);
        return plan;
    }

    public static bool IsOwner(Player player) =>
        string.Equals(MapRunOf(player)?.Owner, CharacterName(player), StringComparison.OrdinalIgnoreCase);

    public static HeistContractPlan? Current(Player player) =>
        player.Instance.HasState(Paid) ? Plan(MapRunOf(player)) : null;
    public static void MarkPaid(Player player) => HeistTravel.MarkPaid(player);

    // A Grand Heist has a shared entrance and may have additional escape corridors.
    // Only a wing record owns an alarm, guards and claims. Record indices follow
    // generation order, whereas WingIndex always names the slot on the blueprint.
    public static HeistContractPlan? WingAt(Player p) => WingAt(p, p.Walk.Position(AreaTime(p)));

    static bool InRecord(Player p, int index, (int X, int Y) pos)
    {
        if (p.Layout.Level is not { } layout || index <= 0 || index >= layout.Records.Count) return false;
        var record = layout.Records[index];
        return pos.X >= record.X * 23 && pos.X < (record.X + record.W) * 23
            && pos.Y >= record.Y * 23 && pos.Y < (record.Y + record.H) * 23;
    }

    public static bool AtEntrance(Player p, HeistContractPlan root) =>
        InRecord(p, root.BossRecord == 0 ? 1 : 2, p.Walk.Position(AreaTime(p)));

    public static HeistContractPlan? WingAt(Player p, (int X, int Y) pos)
    {
        if (Current(p) is not { } run) return null;
        foreach (var plan in run.Wings)
            if (InRecord(p, plan.Record, pos) || InRecord(p, plan.BossRecord, pos)) return plan;
        return null;
    }

    // Extra doorway overlays follow the wing rooms in e.g. the Laboratory and the Courts.
    public static IReadOnlyList<PlacedRoom> Rooms(Player player, HeistContractPlan plan)
    {
        if (player.Layout.Level?.Records.ElementAtOrDefault(plan.Record)?.Rooms is not { } rooms) return [];
        return rooms.Count == plan.Route.Rooms.Count ? rooms : rooms.Take(plan.Route.Rooms.Count).ToArray();
    }

    public static (int X, int Y)? Door(Player player, HeistContractPlan plan, int index)
    {
        var placed = Rooms(player, plan);
        if (index <= 0 || index >= plan.Route.Rooms.Count || index >= placed.Count) return null;
        var room = plan.Route.Rooms[index];
        if (room.Entry is not { } entry) return null;
        var origin = plan.Route.Rooms[room.Parent].Origin;
        int Tile(int c, int from, int parent, int width) =>
            3 + 6 * (c - from) + 3 * (Math.Clamp(c, parent, parent + (width - 1) / 6 - 1) - c);
        return ((placed[index].X + Tile(entry.X, room.Origin.X, origin.X, placed[room.Parent].Width)) * 23 + 11,
            (placed[index].Y + Tile(entry.Y, room.Origin.Y, origin.Y, placed[room.Parent].Height)) * 23 + 11);
    }

    static bool Ready(ServerLevels.Level? level, HeistContractPlan plan)
    {
        if (level?.Start is null || plan.Wings.Count == 0) return false;
        var gates = level.Exits.Where(e => e is { Kind: ExitKind.Teleport, Target: not null, Enabled: true })
            .Select(e => e.Number).ToHashSet();
        return plan.Wings.All(w => w.Record < level.Records.Count
            && level.Records[w.Record].Rooms.Count >= w.Route.Rooms.Count
            && gates.Contains(w.EntryPad) && gates.Contains(w.ReturnPad) && gates.Contains(w.EscapePad)
            && (w.BossRecord == 0 || gates.Contains(w.BossPad) && gates.Contains(w.BossPad + 1)));
    }

    internal static bool IsAnomaly(MapDevice.Run? run) =>
        run?.ContentData?.GetValueOrDefault("atlas.anomalyId") == HeistBlueprintRolls.AnomalyId && Plan(run) is { Blueprint: true };

    // The map device chooses an already plotted wing. Keep the rolled rooms and party on the
    // device run so everyone entering it, including after a reload, receives the same plugin state.
    static Dictionary<string, string>? PlanAnomaly(Player p, int worldArea, int level)
    {
        if (level is < 1 or > 83 || AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is not { } plugin
            || ClientTables.Table("WorldAreas").Row(worldArea)?.Text("Id") is not { } area) return null;
        bool hardMode = LeagueFor(p).HardMode;
        foreach (var biome in ClientTables.Table("HeistAreas"))
        {
            if (!biome.Ints("WorldAreasKeys").Contains(worldArea)) continue;
            if (HeistBlueprintRolls.Roll(biome, level, hardMode, AreaRng(p),
                    fullyRevealed: true, invited: true) is not { } wing
                || HeistContractPlan.Create(biome, wing.AreaLevel,
                    new HeistLayout(wing.Seed, HeistLayout.Blueprint, byte.MaxValue, wing.Wings)) is not { } plan
                || plan.Area != area) return null;
            var ticket = new Dictionary<string, string>();
            var state = SignLayout(p, plan, ticket);
            if (!LevelGenerator.ProvidesLayout(HeistTables.HeistPluginId, state)) return null;
            uint seed = ServerLevels.PlayableSeed(area, plan.Seed, level,
                AreaTransitionCatalog.HashOf(area) is { } hash ? HeistTables.WingAreaStats(hash) : null, 60, [(plugin, state)], hardMode);
            if (!Ready(ServerLevels.For(area, seed, level), plan)) return null;
            return ticket;
        }
        return null;
    }

    static byte[] SignLayout(Player p, HeistContractPlan plan, Dictionary<string, string> ticket)
    {
        var layout = plan.Layout with { Rogues = HeistCrew.Capture(p, plan, ticket) };
        var state = layout.State();
        ticket[StateKey] = Convert.ToHexString(state);
        return state;
    }

    // On the frame: the generation inputs read from the player and the Harbour. The returned work builds the level and
    // touches neither, so it runs off the message loop.
    static Func<uint?> Prepare(Player player, HeistContractPlan plan, MapMods mods, ushort plugin, byte[] state)
    {
        // A signing check must use the same generation inputs as the non-Atlas run. Even
        // a white contract gets map_device_type. Reserving an empty context forces a new
        // terrain seed at admission. Don't run instance hooks a second time at the Harbour.
        var stats = ComposeMapAreaStats(mods, 0, new Dictionary<uint, int>(), new HashSet<string>(), -1);
        // The league-wide flag and category are already frozen on the Harbour.
        if (player.Instance.KeptAreaStats?.GetValueOrDefault(Stat.MapDeepwaterLeague) is > 0 and var deepwater)
            stats[Stat.MapDeepwaterLeague] = deepwater;
        if (AreaTransitionCatalog.HashOf(plan.Area) is { } hash && HeistTables.WingAreaStats(hash) is { } own)
            foreach (var (stat, value) in own) stats[stat] = stats.GetValueOrDefault(stat) + value;
        int category = player.Instance.LeagueCategory(() => LeagueCategory.None);
        bool hardMode = LeagueFor(player).HardMode;
        return () =>
        {
            uint seed = ServerLevels.PlayableSeed(plan.Area, plan.Seed, plan.AreaLevel, stats, category, [(plugin, state)], hardMode);
            return Ready(ServerLevels.For(plan.Area, seed, plan.AreaLevel), plan) ? seed : null;
        };
    }

    public static async Task<bool> Start(IModuleContext module, Player player, HeistContractPlan plan,
        InventoryItem entry, int cost, IReadOnlyDictionary<uint, int> stats, byte[] crew)
    {
        if (player.PendingTransfer is not null || Layout(plan) is null) return false;
        byte row = plan.Blueprint ? HeistTables.BlueprintMissionRow : HeistTables.ContractMissionRow;
        // Retail takes the contract from Adiyah's slot as the portal opens; the save keeps it until the first arrival.
        if (await HeistSignature.Take(player, row, entry, cost, crew, LeagueFor(player).HardMode) is not { } token)
        {
            await PlayerOf(player).Tell("The contract or your Rogue's Markers changed. Nothing was taken.");
            return true;
        }
        int signing = await HeistTravel.Retire(player);
        Open(module, player, plan, entry.Item, stats, token, signing, $"{cost} Markers paid", opening: true);
        return true;
    }

    /// <summary>Plans a kept signature's Heist again (relog, restart, module reload) so its portal stands in the harbour.
    /// The contract stays spent; a signature that can no longer be planned is returned like a failed layout.</summary>
    static async Task Restore(IModuleContext module, Player player, HeistSignature.Signature kept)
    {
        var catalog = ItemsFor(player);
        bool grand = kept.Row == HeistTables.BlueprintMissionRow;
        var plan = catalog.ByHash(kept.Item.TypeHash) is not { } type ? null
            : grand ? HeistBlueprintPlan.Build(kept.Item, type.Row) : HeistContractPlan.Build(kept.Item, type.Row, kept.Crew, kept.HardMode);
        if (plan is null || Layout(plan) is null)
        {
            await HeistSignature.Refund(player, kept.Token, "That Heist layout is unavailable.");
            return;
        }
        var stats = ItemModStats.Sum([kept.Item], catalog.Mods);
        HeistQuest.ApplyModifiers(plan, stats);
        Open(module, player, plan, kept.Item, stats, kept.Token, await HeistTravel.Retire(player), "restored", opening: false);
    }

    static (ushort Plugin, ushort Area)? Layout(HeistContractPlan plan) =>
        plan.Seed != 0 && LevelGenerator.ProvidesLayout(HeistTables.HeistPluginId, plan.Layout.State())
        && AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is { } plugin
        && AreaTransitionCatalog.HashOf(plan.Area) is { } area
        && AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not null ? (plugin, area) : null;

    // Building the level takes hundreds of milliseconds: off the message loop, so the player keeps moving while the
    // old portal closes. The rest continues in the player's frame.
    static void Open(IModuleContext module, Player player, HeistContractPlan plan, Item item,
        IReadOnlyDictionary<uint, int> stats, string token, int signing, string paid, bool opening)
    {
        if (Layout(plan) is not var (plugin, area))
        {
            // The layout went away since the caller's check (a module reload): end the retired signing as a failed build does.
            _ = AreaFrames.Start(async () =>
            {
                await HeistTravel.Abandon(player, signing);
                await Unavailable(player, token);
            });
            return;
        }
        // The plugin bytes carry the rogues' stats; the client times their jobs from them.
        var ticket = new Dictionary<string, string> { [Token] = token };
        var state = SignLayout(player, plan, ticket);
        var mods = new MapMods(stats) { MapRarity = item.Rarity, Corrupted = item.Corrupted };
        var generate = Prepare(player, plan, mods, plugin, state);
        bool hardMode = !plan.Blueprint && LeagueFor(player).HardMode;
        _ = AreaFrames.Start(async () =>
        {
            uint? built;
            try { built = await Task.Run(generate); }
            catch (Exception ex)
            {
                module.Log($"{CharacterName(player)}: Heist layout failed: {ex.Message}");
                built = null;
            }
            if (built is not uint seed)
            {
                await HeistTravel.Abandon(player, signing);
                await Unavailable(player, token);
                return;
            }
            var destination = new MapDevice.MapArea(area, plan.Area, AreaTransitionCatalog.NameOf(area) ?? plan.Area, 0)
                { Level = plan.AreaLevel };
            // The plugin bytes carry no game mode. Keep the signer's mode with the ticket for
            // reloads. Existing tickets used the standard room pool in both leagues.
            if (hardMode) ticket[HardModeKey] = "1";
            HeistTravel.Invite(player, ticket);
            var run = new MapDevice.Run(CharacterName(player), destination, mods) { Atlas = false, ContentData = ticket };
            Plans.Add(run, plan);
            int crew = plan.Wings.SelectMany(w => w.Wing.Crew).Distinct().Count();
            module.Log($"{run.Owner}: signing Heist {plan.ContractRow} ({plan.Wings.Count} wings), {plan.Area} level {plan.AreaLevel}, "
                + $"layout seed {plan.Seed}, terrain seed {seed}, crew {crew}, objective {plan.Objective}, {paid}");
            var transfer = new PendingTransfer(area, 0, New: true, AtSpawn: true)
            {
                Map = run, Seed = seed, TransitionType = InstanceTransfer.TransitionMapPortal,
            };
            player.ModuleWindow = null;
            player.ModuleWindowAnchor = null;
            await PlayerOf(player).Send(InstanceHeist.HubTarget(HeistModule.HubRules, area), "Heist signed destination");
            await HeistTravel.Sign(player, transfer, signing, token, opening);
        });
    }

    // A signer who is leaving the area or the game gets the contract back on their next harbour arrival instead, where
    // Restore plans the kept signature again.
    static Task Unavailable(Player player, string token) => player.Closed || player.LeavingArea ? Task.CompletedTask
        : HeistSignature.Refund(player, token, "That Heist layout is unavailable.");

    // HeistHubRules (Rulesets row 106): the client's MissionEntryPortal reports itself to it (heist_portal_created) and
    // labels itself with the WorldAreas row the ruleset holds, else "Heist Location". 0x2c9 mode 1 (u16 WorldAreas hash)
    // sets that row and relabels the portal (reader 0x14168fdc0, label 0x14168fc60).
    static byte? hubRules;
    static byte? HubRules => hubRules ??= ClientTables.TableOrEmpty("Rulesets")
        .FirstOrDefault(r => r.Text("Id") == "HeistHubRules") is { Table: not null } row && row.Index <= byte.MaxValue ? (byte)row.Index : null;

    internal static async Task LabelPortal(Player player, ushort area)
    {
        if (HubRules is byte rules && HeistTables.IsRogueHarbour(player.Layout.Id))
            await Send(player, InstanceRulesets.Data(rules, [1, (byte)area, (byte)(area >> 8)]),
                $"0x02c9 HeistHubRules mission portal area {AreaTransitionCatalog.NameOf(area) ?? area.ToString()}");
    }

    public static void Register(IModuleContext module, HeistMissionController missions)
    {
        var id = module.Manifest.Id;
        var travel = new HeistTravel(missions);
        travel.Register(id);
        // A kept signature's portal stands in the harbour across visits; one planned in an earlier session or module load
        // is planned again on the owner's next harbour arrival.
        GameEvents.PlayerEntered.Add(id + ".signature", async player =>
        {
            if (HeistTables.IsRogueHarbour(player.Layout.Id) && HeistSignature.Kept(player) is { } kept
                && !HeistTravel.Keeps(player, kept.Token))
                await Restore(module, player, kept);
        });
        HeistContraband.Register(id);
        HeistBlueprintRolls.PlanAnomaly.Add(id, PlanAnomaly);
        InstanceEvents.TerrainPluginStates.Add(id, request => Plan(request.Map) is { } plan
            && request.Area == request.Map!.Area.Hash16 && AreaTerrainPlugins.IdOf(HeistTables.HeistPluginId) is { } plugin
            ? [(plugin, plan.Layout.State())] : null);
        GameEvents.AreaHeader.Add(id, p => MapRunOf(p) is { } run && p.Layout.Hash == run.Area.Hash16
            && Plan(run)?.WingStats() is { } groups ? new AreaHeader(null, null) { GroupedStats = groups } : null);
        GameEvents.PortalBlocked.Add(id, player => Plan(MapRunOf(player)) is not null);
        GameEvents.AreaRuleset.Add(id, player => HubRules is byte rules && HeistTables.IsRogueHarbour(player.Layout.Id) ? (rules, null) : null);
        GameEvents.ArrivalSpot.Add(id, (player, kind) => kind == ArrivalOutsideLaunch && HeistTables.IsRogueHarbour(player.Layout.Id)
            ? OutsideLaunch(player) : null);
        GameEvents.PlayerEntered.Add(id, async player =>
        {
            var run = MapRunOf(player);
            if (Plan(run) is not { } plan || run!.ContentData is not { } data
                || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } hub) return;
            // The device owns access, portal charges and the route home. Admit all its entrants
            // without charging markers or publishing the instance to the Rogue Harbour.
            if (IsAnomaly(run))
            {
                if (Ready(player.Layout.Level, plan) && plan.Wings.All(w => HeistWingEncounter.Supported(player, w)))
                    player.Instance.SetState(Paid);
                else await PlayerOf(player).Tell("This Blueprint Wing could not be prepared.");
                return;
            }
            bool returning = player.Instance.HasState(Paid);
            if (!Ready(player.Layout.Level, plan)
                || (returning ? !travel.Admit(player) : !IsOwner(player) || !plan.Wings.All(w => HeistWingEncounter.Supported(player, w)))
                || !await AddPortal(player, hub)
                || (!returning && !await HeistPlanning.Begin(player, plan, data.GetValueOrDefault(Token))))
            {
                module.Log($"{CharacterName(player)}: contract not admitted in {plan.Area} seed {player.Seed}");
                await PlayerOf(player).Tell(returning ? "That Heist is no longer available to you."
                    : "Unable to start that Heist.");
                // A refused first arrival would refuse again: give the signer the kept contract and Markers back
                // (HeistSignature). A full inventory keeps them for the next try.
                if (!returning && IsOwner(player) && data.GetValueOrDefault(Token) is { } token)
                    await HeistSignature.Refund(player, token, "The Heist was not started.");
                await Return(player, hub);
                return;
            }
            if (!returning) await HeistProgress.Admit(player, plan);
            await HeistWingGuards.Wayfinder(player, plan);
        });
        // The world create is queued for a frame. Repeat its standalone entry after the client finishes loading.
        GameEvents.MessagesHandled.Add(id, async (player, messages) =>
        {
            if (messages.Contains(InstanceProtocol.ClientLoadedId) && Current(player) is not null
                && player.Instance.ContentState.TryGetValue(Portal, out var value)
                && uint.TryParse(value, out uint portal) && AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is { } hub)
                await ListStandingPortal(player, portal, hub, "Heist extraction", variation: ExitVariation);
        });
        GameEvents.ObjectUse.Add(id, async (player, use, at) =>
        {
            if (Current(player) is null || !player.Instance.ContentState.TryGetValue(Portal, out var value)
                || value != use.TargetId.ToString()) return false;
            if (player.PlayerLife == 0 || player.LeavingArea || player.PendingTransfer is not null
                || AreaTransitionCatalog.HashOf(WaypointCatalog.HeistHub) is not { } hub) return true;
            var (x, y) = PortalAt(player);
            if (!await WorldOf(player).WalkUpTo(x, y, 10, at)) return true;
            if (Current(player) is not { } run || !await HeistExtraction.Collect(player, run, leaving: true))
            {
                await PlayerOf(player).Tell("Make room in your inventory for the reward before leaving.");
                return true;
            }
            await Return(player, hub);
            return true;
        });
    }

    static (int X, int Y) OutsideLaunch(Player player)
    {
        var placed = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == HeistTravel.MissionPortal);
        if (placed is null) return player.Layout.Near((player.Layout.SpawnX, player.Layout.SpawnY));
        int x = placed.X, y = placed.Y;
        double dx = player.Layout.SpawnX - x, dy = player.Layout.SpawnY - y, length = Math.Sqrt(dx * dx + dy * dy);
        return length < 1 ? player.Layout.Near((x, y))
            : player.Layout.Near((x + (int)Math.Round(dx / length * 10), y + (int)Math.Round(dy / length * 10)));
    }

    static (int X, int Y) PortalAt(Player player)
    {
        var (x, y, _) = player.Layout.Level!.Start!.Value;
        return player.Layout.Near((x + 8, y));
    }

    static async Task<bool> AddPortal(Player player, ushort hub)
    {
        var contents = player.Instance.ContentState;
        if (!contents.TryGetValue(Portal, out var saved) || !uint.TryParse(saved, out uint id)
            || !player.Area.Objects.Has(id))
        {
            var (x, y) = PortalAt(player);
            id = player.Instance.World.TakeObjectId();
            await ListStandingPortal(player, id, hub, "Heist extraction", variation: ExitVariation);
            if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, ExitTypeHash,
                new MapPortalObject(x, y, -1, MapPortalType, Open: 1, Rotation: player.PortalRotationRadians) { Model = ExitModel }.Blob()),
                $"0x02bb Heist extraction portal 0x{id:x} at ({x}, {y})", wake: true, awaitBirth: false)) return false;
            contents[Portal] = id.ToString();
        }
        return true;
    }

    static async Task Return(Player player, ushort hub) =>
        await ChangeArea(player, new PendingTransfer(hub, 0, false, AtSpawn: true)
            { TransitionType = InstanceTransfer.TransitionMapPortal, ArrivalKind = ArrivalOutsideLaunch }, "Heist extraction");
}
