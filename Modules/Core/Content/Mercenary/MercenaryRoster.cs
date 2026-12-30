using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Mercenary;

public sealed partial class MercenaryModule
{
    /// <summary>Persistent character roster stored in <c>character_module_data</c> under <see cref="RosterSaveKey"/>.</summary>
    public sealed class RosterState
    {
        public Dictionary<byte, HiredMercenary> Slots { get; set; } = [];
        public byte? InvitedKey { get; set; }
        /// <summary>The permanent follower a temporary recruit (key 3) replaced: it follows again when the recruit leaves.</summary>
        public byte? InvitedBeforeTemporary { get; set; }
        public List<byte[]> ExiledPairs { get; set; } = [];
    }

    /// <summary>The temporary recruit left (expired or dismissed): the follower it replaced follows again, if still hired.</summary>
    static void TemporaryLeft(RosterState r)
    {
        if (r.InvitedKey == 3)
            r.InvitedKey = r.InvitedBeforeTemporary is byte back && r.Slots.TryGetValue(back, out var m) && !m.Dead ? back : null;
        r.InvitedBeforeTemporary = null;
    }

    /// <summary>One hired mercenary (keys <c>0..2</c> permanent in <c>Mercenary1..3</c>; key <c>3</c> temporary in <c>MercenaryTemporary</c>).</summary>
    public sealed class HiredMercenary
    {
        public byte Key { get; set; }
        public int ClassRow { get; set; }
        public int BuildRow { get; set; }
        public byte Level { get; set; }
        public int Seed { get; set; }
        public uint FirstNameHash32 { get; set; }
        public uint SecondNameHash32 { get; set; }
        public ushort FlavourHash16 { get; set; }
        public List<MercenaryTables.RolledSkill> Skills { get; set; } = [];
        public bool Dead { get; set; }
        public uint ReviveCost { get; set; }
        /// <summary>Remaining combat areas for a temporary mercenary (key 3): 3 in campaign, 0 (current map only) in maps.</summary>
        public int RemainingAreas { get; set; }
        public bool TemporaryMapOnly { get; set; }
        /// <summary>Last combat instance area id + seed visited with this temporary mercenary, so re-entering the same map/zone after visiting town/hideout does not burn a charge or expire it.</summary>
        public string? LastAreaId { get; set; }
        public uint LastAreaSeed { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsPermanent => Key <= 2;

        public InstanceMercenaries.MercenaryRosterRecord ToWireRecord()
        {
            var build = MercenaryTables.BuildOf(BuildRow);
            var baseRec = MercenaryWire.BaseRecord(build?.Hash16 ?? 0, Level, FirstNameHash32, SecondNameHash32, FlavourHash16, Skills);
            return new InstanceMercenaries.MercenaryRosterRecord(baseRec, Key, ReviveCost, Dead);
        }
    }

    // ---- Roster Persistence ---------------------------------------------------------------------------------------------------

    public static RosterState LoadRoster(Player player)
    {
        string name = CharacterName(player);
        string? json = CharacterSaves.ModuleData(name, RosterSaveKey);
        if (string.IsNullOrWhiteSpace(json)) return new RosterState();
        try { return JsonSerializer.Deserialize<RosterState>(json) ?? new RosterState(); }
        catch (JsonException) { return new RosterState(); }
    }

    static RosterState MutateRoster(Player player, Action<RosterState> mutate)
    {
        string name = CharacterName(player);
        RosterState latest = new();
        CharacterSaves.ChangeModuleData(name, RosterSaveKey, existing =>
        {
            RosterState state;
            if (string.IsNullOrWhiteSpace(existing)) state = new RosterState();
            else
            {
                try { state = JsonSerializer.Deserialize<RosterState>(existing) ?? new RosterState(); }
                catch (JsonException) { state = new RosterState(); }
            }
            mutate(state);
            latest = state;
            // Unchanged (or still empty) writes nothing: this runs on every area entry for every character.
            string next = JsonSerializer.Serialize(state);
            return next == (string.IsNullOrWhiteSpace(existing) ? JsonSerializer.Serialize(new RosterState()) : existing) ? null : next;
        });
        return latest;
    }

    static byte? FirstFreePermanentKey(RosterState roster)
    {
        for (byte k = 0; k <= 2; k++)
            if (!roster.Slots.ContainsKey(k)) return k;
        return null;
    }

    static byte? EffectiveInvitedKey(Player player, RosterState roster)
    {
        if (roster.InvitedKey is byte k && roster.Slots.TryGetValue(k, out var rec))
        {
            if (rec.IsPermanent && !CanHavePermanentFollower(player)) return null;
            if (!MercenaryTables.UsableBy(rec.Level, player.Pools.Level)) return null;
            return k;
        }
        return null;
    }

    byte? ActiveCompanionKey(Player player, RosterState roster)
    {
        if (player.PlayerLife <= 0 || player.Character.HardcoreDeathRecorded) return null;
        if (EffectiveInvitedKey(player, roster) is not byte key) return null;
        if (!roster.Slots.TryGetValue(key, out var rec) || rec.Dead) return null;
        if (rec.IsPermanent && withdrawnMercenaries.TryGetValue(player, out var withdrawn)
            && withdrawn.TryGetValue(key, out int seed) && seed == rec.Seed) return null;
        return key;
    }

    // ---- Area Ruleset (0xa2) Synchronization ----------------------------------------------------------------------------------

    async Task EnsureAreaRulesSent(Player player, Func<bool>? still = null)
    {
        if (MercenaryTables.AreaRulesRow is not { } areaRow) return;
        object? token = null;
        lock (toldAreaRules)
        {
            if (!toldAreaRules.TryGetValue(player, out _))
            {
                token = new object();
                toldAreaRules.Add(player, token);
            }
        }
        if (token is null) return;
        bool completed = false;
        try
        {
            await Send(player, InstanceProtocol.AddRuleset(areaRow),
                $"0x001f ruleset MercenaryAreaRules (row {areaRow})",
                still: still);
            completed = still is null || still();
        }
        finally
        {
            if (!completed)
            {
                lock (toldAreaRules)
                {
                    if (toldAreaRules.TryGetValue(player, out var current) && ReferenceEquals(current, token))
                        toldAreaRules.Remove(player);
                }
            }
        }
    }

    async Task SendAreaRosterSnapshot(Player player, RosterState roster, Func<bool>? still = null)
    {
        if (MercenaryTables.AreaRulesRow is null) return;
        await EnsureAreaRulesSent(player, still);
        if (still is not null && !still()) return;
        var records = roster.Slots.Values.OrderBy(r => r.Key).Select(r => r.ToWireRecord()).ToArray();
        var pairs = roster.ExiledPairs.Where(p => p.Length >= 2).Select(p => (p[0], p[1])).ToArray();
        byte? invited = EffectiveInvitedKey(player, roster);
        await Send(player, InstanceMercenaries.AreaRosterSnapshot(records, pairs),
            $"0x02c9 ruleset 0xa2 sub 0 ({records.Length} mercenaries)", still: still);
        if (still is not null && !still()) return;
        await Send(player, InstanceMercenaries.AreaSetInvited(invited),
            $"0x02c9 ruleset 0xa2 sub 6 (invited={invited?.ToString() ?? "none"})", still: still);
    }

    IReadOnlyList<MercenaryExiledAttribute>? ReadExiledAttributes(Player player)
    {
        var roster = LoadRoster(player);
        if (roster.ExiledPairs.Count == 0) return [];
        return [.. roster.ExiledPairs
            .Where(p => p.Length >= 2 && p[1] > 0)
            .Select(p => new MercenaryExiledAttribute(p[0], p[1]))];
    }

    async Task<bool> WriteExiledAttributes(Player player, IReadOnlyList<MercenaryExiledAttribute> exiled)
    {
        var area = player.Area;
        long epoch = CurrentAreaEpoch(player);
        var updated = MutateRoster(player, r =>
        {
            r.ExiledPairs = [.. exiled
                .Where(e => e.RemainingEncounters > 0)
                .Select(e => new[] { e.AttributeMask, e.RemainingEncounters })];
        });
        if (SameOpenArea(player, area, epoch))
            await SendAreaRosterSnapshot(player, updated, still: () => SameOpenArea(player, area, epoch));
        return true;
    }

    /// <summary>Called on every <see cref="GameEvents.PlayerEntered"/>: syncs <c>0xa2</c> roster, handles temporary
    /// mercenary area expiration, spawns reserved NPCs in Town/Hideout, or spawns active companion in combat areas.</summary>
    async Task EnterRoster(Player player)
    {
        var area = player.Area;
        long epoch = BumpAreaEpoch(player);
        bool townOrHideout = IsTownOrHideout(player);
        bool isMap = MapDevices.IsMapArea(player.Layout.Hash);

        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (!SameOpenArea(player, area, epoch)) return;
            withdrawnMercenaries.Remove(player);
            // Expire temporary mercenary when transitioning to a DIFFERENT combat area if its duration ended.
            bool clearedTemp = false;
            IReadOnlyList<uint> removedTempIds = [];
            string areaId = player.Layout.Id;
            uint areaSeed = player.Seed;
            var inv = ItemsOf(player);
            RosterState roster = new();
            Saves.Atomically(() =>
            {
                roster = MutateRoster(player, r =>
                {
                    if (!r.Slots.TryGetValue(3, out var temp)) return;
                    if (townOrHideout) return; // Keep temporary counter untouched while visiting town/hideout
                    bool sameInstance = string.Equals(temp.LastAreaId, areaId, StringComparison.OrdinalIgnoreCase)
                        && temp.LastAreaSeed == areaSeed;
                    if (sameInstance) return; // Re-entering the same map/zone never burns a charge or expires it

                    if (temp.TemporaryMapOnly || temp.RemainingAreas <= 0)
                    {
                        r.Slots.Remove(3);
                        TemporaryLeft(r);
                        clearedTemp = true;
                    }
                    else
                    {
                        temp.RemainingAreas--;
                        temp.LastAreaId = areaId;
                        temp.LastAreaSeed = areaSeed;
                    }
                });
                if (clearedTemp)
                    removedTempIds = inv.ClearRow(PlayerInventories.MercenaryTemporary);
            });
            if (clearedTemp && removedTempIds.Count > 0)
            {
                await Send(player, InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(PlayerInventories.MercenaryTemporary),
                    inv.NextRevision(PlayerInventories.MercenaryTemporary), removedTempIds, []),
                    "0x0041 clear expired MercenaryTemporary inventory",
                    still: () => SameOpenArea(player, area, epoch));
                if (!SameOpenArea(player, area, epoch)) return;
            }

            if (!SameOpenArea(player, area, epoch)) return;
            roster = LoadRoster(player);
            await SendAreaRosterSnapshot(player, roster, still: () => SameOpenArea(player, area, epoch));
            if (!SameOpenArea(player, area, epoch)) return;

            if (IsHideout(player))
            {
                var expectedInstance = player.Instance;
                byte? skipNpcKey = ActiveCompanionKey(player, roster);
                await SpawnTownMercenaries(player, roster, skipNpcKey, area, epoch);
                if (!SameOpenArea(player, area, epoch) || !IsHideout(player)) return;
                bool spawned = await SpawnActiveCompanionIfEligible(
                    player, roster, expectedArea: area, expectedEpoch: epoch);
                if (spawned)
                {
                    if (companions.TryGetValue(player, out var active)
                        && (skipNpcKey is null || active.Mercenary.Key != skipNpcKey.Value))
                    {
                        await DespawnLoadoutNpcForKey(player, area, expectedInstance, active.Mercenary.Key);
                        if (skipNpcKey is byte skippedKey && SameOpenArea(player, area, epoch)
                            && IsHideout(player) && IsOwnPersonalHideout(player)
                            && roster.Slots.TryGetValue(skippedKey, out var skippedMerc) && skippedMerc.IsPermanent)
                            await SpawnHideoutWaitingNpcForKey(player, roster, skippedKey, area, epoch);
                    }
                }
                else if (skipNpcKey is byte k && SameOpenArea(player, area, epoch)
                    && IsHideout(player) && IsOwnPersonalHideout(player)
                    && roster.Slots.TryGetValue(k, out var merc) && merc.IsPermanent)
                    await SpawnHideoutWaitingNpcForKey(player, roster, k, area, epoch);
            }
            else if (townOrHideout)
                await SpawnTownMercenaries(player, roster, expectedArea: area, expectedEpoch: epoch);
            else
                await SpawnActiveCompanionIfEligible(player, roster, expectedArea: area, expectedEpoch: epoch);
        }
        finally { gate.Release(); }
    }

    // ---- Town / Hideout Reserved & Hired NPCs ---------------------------------------------------------------------------------

    async Task SpawnTownMercenaries(Player player, RosterState roster, byte? skipNpcKey = null,
        GameArea? expectedArea = null, long? expectedEpoch = null)
    {
        var area = expectedArea ?? player.Area;
        var expectedInstance = player.Instance;
        long epoch = expectedEpoch ?? CurrentAreaEpoch(player);
        // Clean up any stale town mercenary NPCs from an earlier visit before spawning fresh ones
        if (loadoutNpcs.TryGetValue(player, out var existing))
        {
            uint[] oldIds;
            lock (existing) { oldIds = [.. existing.Keys]; existing.Clear(); }
            if (oldIds.Length > 0)
            {
                void ClearStale(GameArea a)
                {
                    foreach (uint oldId in oldIds)
                    {
                        a.Monsters.Remove(oldId);
                        a.Stats.Removed(oldId);
                    }
                }
                if (!area.Driven || area.Owned) ClearStale(area);
                else area.Defer(ClearStale);
                foreach (uint oldId in oldIds)
                {
                    player.MinionOrigins.TryRemove(oldId, out _);
                    RemoveEntitySync(player, oldId);
                    lock (player.Npcs) player.Npcs.Remove(oldId);
                }
            }
        }
        // A visitor's entry or guild hideout leaves banners alone (and puts no Mercenaries of its own at them).
        var hideout = HideoutCatalog.ByAreaId(player.Layout.Id);
        if (hideout is not null && !IsOwnPersonalHideout(player)) return;
        // 3.29 (wiki, Mercenary): a temporary Mercenary leaves with its area; only permanent ones wait here, each at its spot.
        var spots = MercenarySpots(player);
        await ForgetBattleStandards(player, spots, area, epoch);
        if (!SameOpenArea(player, area, epoch)) return;
        var banners = hideoutBanners.GetValue(player, _ => []);
        lock (banners) banners.Clear();
        var standards = townStandards.GetValue(player, _ => []);
        lock (standards) standards.Clear();
        if (spots.Count == 0) return;
        var map = loadoutNpcs.GetOrCreateValue(player);
        var spawnedNpcs = new List<(uint Id, byte Key)>();
        var spawnedStandards = new List<(uint Id, byte Key)>();
        var spawnedBanners = new List<(uint Id, byte Key)>();
        async Task RollbackSpawned()
        {
            foreach (var (id, k) in spawnedNpcs)
                await DespawnLoadoutNpcInArea(player, area, expectedInstance, id, k);
            foreach (var (id, k) in spawnedStandards)
                await CleanupAbortedTownStandardSpawn(player, area, expectedInstance, id, k);
            foreach (var (id, k) in spawnedBanners)
                await CleanupAbortedBannerSpawn(player, area, expectedInstance, id, k);
            if (spawnedStandards.Count > 0)
                lock (standards)
                    foreach (var (id, _) in spawnedStandards) standards.Remove(id);
            if (spawnedBanners.Count > 0)
                lock (banners)
                    foreach (var (id, _) in spawnedBanners) banners.Remove(id);
        }
        try
        {
            foreach (var merc in roster.Slots.Values
                .Where(m => m.IsPermanent && m.Key < spots.Count)
                .OrderBy(m => m.Key))
            {
                if (MercenaryTables.ClassOf(merc.ClassRow) is not { } kind
                    || MercenaryTables.BuildOf(merc.BuildRow) is not { } build) continue;
                if (Monsters.Find(kind.AlliedPath) is not { Supported: true } allied) continue;
                if (hideout is null)
                {
                    var at = player.Layout.Near(spots[merc.Key]);
                    uint spawnedTownId = await SpawnTownMercenaryOne(player, merc, kind, build, allied, at, map,
                        area, epoch);
                    if (spawnedTownId != 0)
                        spawnedNpcs.Add((spawnedTownId, merc.Key));
                    if (!SameOpenArea(player, area, epoch))
                    {
                        await RollbackSpawned();
                        return;
                    }
                    uint? stdId = await SpawnBattleStandard(player, merc.Key, StandardCell(at), area, epoch);
                    if (stdId is uint spawnedStd)
                    {
                        spawnedStandards.Add((spawnedStd, merc.Key));
                        lock (standards) standards[spawnedStd] = merc.Key;
                    }
                    if (!SameOpenArea(player, area, epoch))
                    {
                        await RollbackSpawned();
                        return;
                    }
                    continue;
                }
                // A hideout's banner is its MercenaryBanner decoration, moved in the editor like the stash.
                // Reserved mercenaries stand in front of their banner; the active follower walks with the player.
                var place = HideoutBannerPlacement(player, hideout, merc.Key);
                uint? bannerId = await SpawnHideoutBanner(player, merc.Key, place, area, epoch);
                if (bannerId is uint spawnedBanner)
                {
                    spawnedBanners.Add((spawnedBanner, merc.Key));
                    lock (banners) banners[spawnedBanner] = merc.Key;
                }
                if (!SameOpenArea(player, area, epoch))
                {
                    await RollbackSpawned();
                    return;
                }
                if (merc.Key != skipNpcKey)
                {
                    uint spawnedId = await SpawnTownMercenaryOne(
                        player, merc, kind, build, allied, InFrontOf(place), map, area, epoch, place.Rotation);
                    if (spawnedId != 0)
                        spawnedNpcs.Add((spawnedId, merc.Key));
                    if (!SameOpenArea(player, area, epoch))
                    {
                        await RollbackSpawned();
                        return;
                    }
                }
            }
        }
        catch
        {
            await RollbackSpawned();
            throw;
        }
        RecordPlayerSnapshot(player);
    }

    /// <summary>The hideout banners this player's entry created, by object id: the Mercenary key standing at each.</summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<uint, byte>> hideoutBanners = new();

    /// <summary>The town battle standards this player's entry created, by object id: the Mercenary key standing at each.</summary>
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, Dictionary<uint, byte>> townStandards = new();

    static string BannerEditorKey(byte key) => $"mercenary-banner-{key + 1}";

    /// <summary>Where a hideout banner stands: where the character moved it (its editor key's saved placement), else the
    /// layout's "First/Second/Third Mercenary".</summary>
    static HideoutPlacement HideoutBannerPlacement(Player player, HideoutCatalog.Hideout hideout, byte key)
    {
        if (SavedHideoutPlacements(player)?.GetValueOrDefault(BannerEditorKey(key)) is { } moved) return moved;
        var d = hideout.Doodads.First(d => d.Name == HideoutBanners[key]);
        return new HideoutPlacement(d.X, d.Y, d.Rotation);
    }

    // 3 cells ahead of the banner along its facing (Positioned's atan2(dx, −dy): rotation θ faces (sin θ, −cos θ)), the town's
    // spacing. Not snapped to a walkable cell: the pair is rigid, and the editor already keeps the banner inside the hideout.
    static (int X, int Y) InFrontOf(HideoutPlacement banner) =>
        (banner.X + (int)MathF.Round(3 * MathF.Sin(banner.Rotation)), banner.Y - (int)MathF.Round(3 * MathF.Cos(banner.Rotation)));

    /// <summary>A hideout's Mercenary banner as the decoration itself (MercenaryBannerOne/Two/Three, HideoutDoodad), registered
    /// with the hideout editor under its own key so the character can move it inside the hideout.</summary>
    async Task<uint?> SpawnHideoutBanner(Player player, byte key, HideoutPlacement at,
        GameArea expectedArea, long expectedEpoch)
    {
        var expectedInstance = player.Instance;
        var banner = (HideoutCatalog.ByAreaId(player.Layout.Id) ?? HideoutCatalog.Default)
            ?.Doodads.FirstOrDefault(d => d.Name == HideoutBanners[key]);
        if (banner is null || HideoutCatalog.DoodadByHash(banner.Hash) is not ({ } type, { Length: > 0 } models)
            || HideoutCatalog.TypeOf(type) is not var (components, states) || !HideoutObject.CanSerialize(components)) return null;
        if (!SameOpenArea(player, expectedArea, expectedEpoch)) return null;
        string editorKey = BannerEditorKey(key);
        var app = SavedHideoutAppearances(player)?.GetValueOrDefault(editorKey);
        byte variation = app is not null ? HideoutCatalog.ClampVariation(banner.Hash, app.Variation) : (byte)0;
        bool mirrored = app?.Mirrored ?? false;
        string model = HideoutCatalog.ModelForVariation(banner.Hash, variation) ?? models[0];
        uint id = player.TakeObjectId();
        // One value per shared state: the client refuses a StateMachine whose count differs from its type's.
        var obj = new HideoutObject(at.X, at.Y, at.Rotation, components, new HideoutDoodad(banner.Hash, variation),
            [.. states.Select(s => s == "variation" ? (int)variation : 0)], model)
        {
            SharedTimers = HideoutCatalog.SharedTimers(type),
            Mirrored = mirrored,
        };
        try
        {
            if (!await SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
                    $"0x02bb mercenary banner 0x{id:x} (key {key}) at ({at.X}, {at.Y})",
                    still: () => SameOpenArea(player, expectedArea, expectedEpoch)))
                return null;
            if (!SameOpenArea(player, expectedArea, expectedEpoch))
            {
                await CleanupAbortedBannerSpawn(player, expectedArea, expectedInstance, id, key);
                return null;
            }
            await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
                $"0x01a9 mercenary banner 0x{id:x} enters wake zone",
                still: () => SameOpenArea(player, expectedArea, expectedEpoch));
            if (!SameOpenArea(player, expectedArea, expectedEpoch))
            {
                await CleanupAbortedBannerSpawn(player, expectedArea, expectedInstance, id, key);
                return null;
            }
            await RegisterStationaryCollision(player, id, type, at.X, at.Y, at.Rotation,
                editorKey, model, mirrored);
            if (!SameOpenArea(player, expectedArea, expectedEpoch))
            {
                await CleanupAbortedBannerSpawn(player, expectedArea, expectedInstance, id, key);
                return null;
            }
            return id;
        }
        catch
        {
            await CleanupAbortedBannerSpawn(player, expectedArea, expectedInstance, id, key);
            throw;
        }
    }

    static Task CleanupAbortedBannerSpawn(Player player, GameArea expectedArea, InstanceState? expectedInstance,
        uint id, byte key) =>
        RemoveHideoutBannerInArea(player, expectedArea, expectedInstance, id,
            $"0x02bd remove aborted mercenary hideout banner 0x{id:x} (key {key})");

    static Task CleanupAbortedTownStandardSpawn(Player player, GameArea expectedArea, InstanceState? expectedInstance,
        uint id, byte key) =>
        RemoveWorldObjectInArea(player, expectedArea, expectedInstance, id,
            removeBlocker: false, unregisterHideoutEditor: false,
            $"0x02bd remove aborted mercenary battle standard 0x{id:x} (key {key})");

    static Task RemoveHideoutBannerInArea(Player player, GameArea expectedArea, InstanceState? expectedInstance,
        uint id, string log) =>
        RemoveWorldObjectInArea(player, expectedArea, expectedInstance, id,
            removeBlocker: true, unregisterHideoutEditor: true, log);

    static async Task RemoveWorldObjectInArea(Player player, GameArea expectedArea, InstanceState? expectedInstance,
        uint id, bool removeBlocker, bool unregisterHideoutEditor, string? log)
    {
        if (removeBlocker)
            ForgetStationaryCollision(expectedArea, id);
        var targets = new List<Player>();
        var seen = new HashSet<Player>();
        if (expectedInstance is not null)
        {
            foreach (var peer in expectedInstance.PlayersExcept(0))
                if (ReferenceEquals(peer.Area, expectedArea) && !peer.Closed && !peer.LeavingArea && seen.Add(peer))
                    targets.Add(peer);
        }
        if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, expectedArea) && seen.Add(player))
            targets.Add(player);
        bool removed = false;
        foreach (var member in targets)
        {
            if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Area, expectedArea))
                continue;
            if (removeBlocker)
                member.RemoveBlocker(id);
            if (unregisterHideoutEditor)
                member.HideoutEditor.Unregister(id);
            try
            {
                bool sent = await TrySendWorldRemoval(
                    member, id, ReferenceEquals(member, player) ? log : null,
                    still: () => !member.Closed && !member.LeavingArea && ReferenceEquals(member.Area, expectedArea));
                if (sent)
                    removed = true;
            }
            catch (Exception ex) when (IsOutputFailure(member, ex))
            {
                // Continue notifying remaining co-op peers in expectedArea.
            }
        }
        if (!removed)
            expectedArea.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
        else if (expectedInstance is not null)
        {
            foreach (var peer in expectedInstance.PlayersExcept(0))
            {
                if (seen.Contains(peer) || peer.Closed || peer.LeavingArea
                    || !ReferenceEquals(peer.Area, expectedArea))
                    continue;
                try
                {
                    await TrySendWorldRemoval(peer, id, log: null,
                        still: () => !peer.Closed && !peer.LeavingArea
                            && ReferenceEquals(peer.Area, expectedArea));
                }
                catch (Exception ex) when (IsOutputFailure(peer, ex))
                {
                    // Continue notifying any remaining late-joining peers.
                }
            }
        }
    }

    static bool OutputEnded(Player player) =>
        player.Closed || player.LeavingArea || player.Connection.WorldOutput.Closed;

    static bool IsOutputFailure(Player player, Exception ex) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || (ex is OperationCanceledException or InvalidOperationException && OutputEnded(player));

    /// <summary>GameEvents.HideoutObjectMoved: a banner moved or turned in the editor takes its Mercenary along rigidly: in front of
    /// it at the same distance, facing the same way (the editor's Positioned rotation update, sent to the Mercenary too).</summary>
    async Task BannerMoved(Player player, uint objectId, HideoutPlacement at)
    {
        if (!hideoutBanners.TryGetValue(player, out var banners)) return;
        byte key;
        lock (banners) if (!banners.TryGetValue(objectId, out key)) return;
        uint? mercId = null;
        if (loadoutNpcs.TryGetValue(player, out var map))
            lock (map) foreach (var (id, k) in map) if (k == key) { mercId = id; break; }
        if (mercId is not uint mid || !player.Area.Monsters.TryGetValue(mid, out var m)) return;
        var to = InFrontOf(at);
        using (ProjectileMutation(player, advance: false))
        {
            if (!player.Area.Monsters.TryGetValue(mid, out var current) || !ReferenceEquals(current, m)) return;
            m.Walk = player.NewMonsterWalk(mid, to.X, to.Y, m.Walk.Speed, LivingCollision.Size(m), false);
            m.ActionGeneration++;
        }
        lock (player.Npcs)
            if (player.Npcs.TryGetValue(mid, out var npc)) player.Npcs[mid] = npc with { X = to.X, Y = to.Y };
        await SendWorldRecord(player, mid, InstanceProtocol.Teleport(mid, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
            $"mercenary key {key} 0x{mid:x} follows its banner to ({to.X}, {to.Y})");
        await SendWorldRecord(player, mid, InstanceHideoutEditing.Rotation(mid, at.Rotation),
            $"mercenary key {key} 0x{mid:x} turns with its banner to {at.Rotation:0.###}");
    }

    static readonly string[] HideoutBanners = ["First Mercenary", "Second Mercenary", "Third Mercenary"];

    /// <summary>Puts a Mercenary's battle standard (the 3.29 banner decoration MercenaryBannerOne/Two/Three's art: BannerBase_0N.ao
    /// carrying MercBanner_0N.ao) straight behind it, facing the same way.
    /// The art goes on a PermanentServerEffect: the decoration's own HideoutDoodad object closes a town client with
    /// "Number of shared states is different on client and server" (live 2026-11-29, The Forest Encampment).</summary>
    async Task<uint?> SpawnBattleStandard(Player player, byte key, (int X, int Y) cell,
        GameArea expectedArea, long expectedEpoch)
    {
        var expectedInstance = player.Instance;
        var banner = (HideoutCatalog.ByAreaId(player.Layout.Id) ?? HideoutCatalog.Default)
            ?.Doodads.FirstOrDefault(d => d.Name == HideoutBanners[key]);
        if (banner is null || HideoutCatalog.DoodadByHash(banner.Hash) is not (_, { Length: > 0 } models)) return null;
        if (!SameOpenArea(player, expectedArea, expectedEpoch)) return null;
        var (x, y) = cell;
        uint id = player.TakeObjectId();
        var blob = new EffectObject(x, y, models[0]) { Flags0 = EffectObject.FixedRotation }.Blob();
        try
        {
            if (!await SendWorldCreate(player, id,
                    () => InstanceEntities.CreateObject(
                        id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                    $"0x02bb mercenary battle standard 0x{id:x} (key {key}, {models[0]}) at ({x}, {y})",
                    still: () => SameOpenArea(player, expectedArea, expectedEpoch)))
                return null;
            if (!SameOpenArea(player, expectedArea, expectedEpoch))
            {
                await CleanupAbortedTownStandardSpawn(player, expectedArea, expectedInstance, id, key);
                return null;
            }
            await SendWorldRecord(player, id, InstanceProtocol.EnterWakeZone(id),
                $"0x01a9 mercenary battle standard 0x{id:x} enters wake zone",
                still: () => SameOpenArea(player, expectedArea, expectedEpoch));
            if (!SameOpenArea(player, expectedArea, expectedEpoch))
            {
                await CleanupAbortedTownStandardSpawn(player, expectedArea, expectedInstance, id, key);
                return null;
            }
            return id;
        }
        catch
        {
            await CleanupAbortedTownStandardSpawn(player, expectedArea, expectedInstance, id, key);
            throw;
        }
    }
    // A town Mercenary is spawned at rotation 0, which faces grid −y (Positioned's atan2(dx, −dy)): straight behind it is +y.
    static (int X, int Y) StandardCell((int X, int Y) at) => (at.X, at.Y + 3);

    static readonly uint StandardType = InstanceEntities.ObjectTypeHash(EffectObject.TypePath);
    static readonly uint DecorationType = InstanceEntities.ObjectTypeHash("Metadata/MiscellaneousObjects/HideoutDoodad");
    static readonly byte[] BannerArt = System.Text.Encoding.Unicode.GetBytes("Hideout/Mercenaries/BannerBase_");

    /// <summary>Removes replaced hideout banners from clients and editor collision, and drops earlier town standards from
    /// what the area re-sends to joiners without disturbing other Luminaries' active town standards.</summary>
    async Task ForgetBattleStandards(Player player, IReadOnlyList<(int X, int Y)> spots,
        GameArea expectedArea, long expectedEpoch)
    {
        var expectedInstance = player.Instance;
        bool hideout = HideoutCatalog.ByAreaId(player.Layout.Id) is not null;
        var near = spots.Select(s => player.Layout.Near(s)).ToArray();
        foreach (var (id, type, blob) in expectedArea.Objects.SnapshotCreates())
        {
            if ((type != StandardType && type != DecorationType) || blob.Length < 10 || blob.AsSpan().IndexOf(BannerArt) < 0) continue;
            var at = (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(2)),
                System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(6)));
            // MercenaryBannerOne/Two/Three are fixed hideout furniture, not in the decorations panel: every one is this module's.
            bool forget = hideout ? type == DecorationType
                : type == StandardType && near.Any(n => Math.Abs(n.X - at.Item1) <= 6 && Math.Abs(n.Y - at.Item2) <= 6);
            if (!forget) continue;
            if (hideout)
            {
                await RemoveHideoutBannerInArea(player, expectedArea, expectedInstance, id,
                    $"[mercenary] {player.Layout.Id}: removed earlier hideout banner 0x{id:x} at {at}");
                if (!SameOpenArea(player, expectedArea, expectedEpoch)) return;
            }
            else
            {
                expectedArea.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
                Console.WriteLine($"[mercenary] {player.Layout.Id}: forgot an earlier battle standard 0x{id:x} at {at}");
            }
        }
    }

    const string TownStandard = "Metadata/MiscellaneousObjects/MercenaryMarker";

    /// <summary>Where permanent Mercenaries keys 0–2 stand: a hideout's MercenaryBannerOne/Two/Three (its layout's
    /// "First/Second/Third Mercenary"), or, for a Luminary only, the town room's three battle standards (MercenaryMarker).</summary>
    static IReadOnlyList<(int X, int Y)> MercenarySpots(Player player)
    {
        if (HideoutCatalog.ByAreaId(player.Layout.Id) is { } hideout)
        {
            var banners = HideoutBanners.Select(n => hideout.Doodads.FirstOrDefault(d => d.Name == n)).ToArray();
            return banners.All(b => b is not null) ? [.. banners.Select(b => (b!.X, b.Y))] : [];
        }
        if (!CanHavePermanentFollower(player)) return [];
        return [.. (player.Layout.Level?.RoomObjects ?? []).Where(o => o.Type == TownStandard).Select(o => (o.X, o.Y))];
    }

    async Task<uint> SpawnTownMercenaryOne(Player player, HiredMercenary merc, MercenaryTables.Class kind,
        MercenaryTables.Build build, MonsterCatalog.Variety allied, (int X, int Y) at,
        Dictionary<uint, byte> map, GameArea expectedArea, long expectedEpoch, float rotation = 0)
    {
        if (!SameOpenArea(player, expectedArea, expectedEpoch)) return 0;
        if (States(allied, MercenaryWire.WaitingStates) is not { } hired) return 0;
        var invRow = PlayerInventories.MercenaryRowForKey(merc.Key);
        var items = invRow is byte row ? ItemsOf(player).Items(row) : [];
        var looks = MercenaryEquipment.VisualsFromItems(kind, build, items);
        var computed = MercenaryEquipment.ComputeStats(player, kind, build, merc.Level, AreaLevelOf(player), items, merc.IsPermanent, merc.Skills);
        string displayName = MercenaryTables.FormatName(merc.FirstNameHash32, merc.SecondNameHash32) ?? build.Name;
        var actorSkills = MercenaryActorSkills.Build(player, allied, merc.Level, merc.Skills, encounter: false);
        var expectedInstance = player.Instance;
        uint id = await SpawnMonster(player, allied, merc.Level, MonsterRarity.Unique, at.X, at.Y, animationSeedFromId: true,
            rotation: rotation, friendly: true, instanceOwned: false, scripted: true, ownedLooks: looks,
            extraStats: computed.ClientStats, ownedSkills: WithPortalOut(player, allied, merc.Level, actorSkills),
            owned: (_, _) => { },
            ownedCurrent: () => SameOpenArea(player, expectedArea, expectedEpoch),
            ownedAdmission: () => SameOpenArea(player, expectedArea, expectedEpoch),
            ownedBaseData: _ => MercenaryWire.AlliedBaseData(player.Id),
            ownedMaximumLife: computed.MaxLife,
            ownedMaximumEnergyShield: computed.MaxEnergyShield, ownedEnergyShield: computed.MaxEnergyShield,
            shape: m => m with
            {
                Name = displayName,
                Team = MercenaryWire.AlliedTeam,
                // Town/hideout waiting mercenaries must stay selectable for dialogue/loadout (client 0x140166320 and
                // 0x1415e08f0 reject mouse targeting and hide interaction labels when Positioned+0x1e0 bit 15 is set).
                StateMachine = hired,
                MercenaryBuild = build.Hash16,
                HasDialogue = true,
                NpcFlags = 1,
                InteractionFlags = 1,
                Stats = computed.ClientStats,
            });
        if (id == 0) return 0;
        if (!SameOpenArea(player, expectedArea, expectedEpoch))
        {
            await DespawnLoadoutNpcInArea(player, expectedArea, expectedInstance, id, merc.Key);
            return 0;
        }
        lock (map) map[id] = merc.Key;
        expectedArea.Stats.Created(id, computed.ClientStats);
        if (expectedArea.Monsters.TryGetValue(id, out var body))
        {
            body.States = hired;
            RecordEntitySync(player, id, looks, computed.ClientStats, body.Life);
        }
        RegisterLoadoutNpc(player, id, merc.Key, kind, at);
        return id;
    }

    void RegisterLoadoutNpc(Player player, uint entityId, byte key, MercenaryTables.Class kind, (int X, int Y) at)
    {
        var npc = Npcs.Find(kind.AlliedPath) ?? Npcs.Find(kind.Path);
        var variety = Monsters.Find(kind.AlliedPath) ?? Monsters.Find(kind.Path);
        if (npc is null || variety is null) return;
        lock (player.Npcs)
        {
            player.Npcs[entityId] = new SpawnedNpc(npc, at.X, at.Y)
            {
                MonsterBodySize = Math.Clamp(variety.ObjectSize - 1, 0, 127),
            };
        }
        var map = loadoutNpcs.GetOrCreateValue(player);
        lock (map) map[entityId] = key;
    }

    async Task DespawnLoadoutNpcForKey(Player player, GameArea expectedArea, InstanceState? expectedInstance, byte key)
    {
        uint? found = null;
        if (loadoutNpcs.TryGetValue(player, out var map))
        {
            lock (map)
            {
                foreach (var (id, k) in map)
                    if (k == key) { found = id; break; }
                if (found is uint fid) map.Remove(fid);
            }
        }
        if (found is uint entityId)
            await DespawnLoadoutNpcInArea(player, expectedArea, expectedInstance, entityId, key);
    }

    async Task DespawnLoadoutNpcInArea(Player player, GameArea area, InstanceState? expectedInstance,
        uint entityId, byte key)
    {
        bool sameArea = ReferenceEquals(player.Area, area);
        int miIdx = -1;
        if (area.Monsters.TryGetValue(entityId, out var existing) && existing.Variety is { } ev)
            miIdx = IndexOf(ev.ComponentsOrBase, "MinimapIcon");
        else if (sameArea && player.MinionOrigins.TryGetValue(entityId, out var origin))
            miIdx = IndexOf(origin.Object.Components, "MinimapIcon");
        void ClearArea(GameArea a)
        {
            a.Monsters.Remove(entityId);
            a.Stats.Removed(entityId);
        }
        if (!area.Driven || area.Owned) ClearArea(area);
        else area.Defer(ClearArea);
        if (loadoutNpcs.TryGetValue(player, out var map))
            lock (map)
                if (sameArea)
                    map.Remove(entityId);
        if (ReferenceEquals(player.Area, area))
        {
            player.MinionOrigins.TryRemove(entityId, out _);
            RemoveEntitySync(player, entityId);
        }
        if (sameArea)
            lock (player.Npcs) player.Npcs.Remove(entityId);
        if (sameArea && EndNpcTalk(player, entityId))
        {
            if (!player.Closed && !player.LeavingArea)
            {
                try
                {
                    await Send(player, InstanceNpcs.Talk(0),
                        $"0x0084 close dialogue for dismissed mercenary 0x{entityId:x}",
                        still: () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area));
                }
                catch (Exception ex) when (IsOutputFailure(player, ex))
                {
                    // Continue removing the NPC for co-op peers in area.
                }
            }
        }
        if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area))
        {
            await RemoveWorldObjectInArea(player, area, expectedInstance, entityId,
                removeBlocker: false, unregisterHideoutEditor: false, log: null);
            return;
        }
        if (miIdx >= 0)
        {
            try
            {
                await SendWorldRecord(player, entityId, InstanceEntities.HideMinimapIcon(entityId, (byte)miIdx),
                    $"0x02bc hide mercenary npc 0x{entityId:x} minimap icon (key {key})",
                    still: () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area));
            }
            catch (Exception ex) when (IsOutputFailure(player, ex))
            {
                // Continue removing the NPC for co-op peers in area.
            }
        }
        await RemoveWorldObjectInArea(player, area, expectedInstance, entityId,
            removeBlocker: false, unregisterHideoutEditor: false,
            log: $"0x02bd remove mercenary npc 0x{entityId:x} (key {key})");
    }

    async Task DespawnBannerForKey(Player player, GameArea area, InstanceState? expectedInstance, byte key)
    {
        if (hideoutBanners.TryGetValue(player, out var banners))
        {
            List<uint> removeBanners = [];
            lock (banners)
            {
                foreach (var (id, k) in banners)
                    if (k == key) removeBanners.Add(id);
                foreach (uint id in removeBanners) banners.Remove(id);
            }
            foreach (uint id in removeBanners)
                await RemoveHideoutBannerInArea(player, area, expectedInstance, id,
                    $"0x02bd remove dismissed mercenary hideout banner 0x{id:x} (key {key})");
        }
        if (townStandards.TryGetValue(player, out var standards))
        {
            List<uint> removeStandards = [];
            lock (standards)
            {
                foreach (var (id, k) in standards)
                    if (k == key) removeStandards.Add(id);
                foreach (uint id in removeStandards) standards.Remove(id);
            }
            foreach (uint id in removeStandards)
                await RemoveWorldObjectInArea(player, area, expectedInstance, id,
                    removeBlocker: false, unregisterHideoutEditor: false,
                    $"0x02bd remove dismissed mercenary battle standard 0x{id:x} (key {key})");
        }
    }

    // ---- C->S 0x2ca Ruleset 0xa2 (MercenaryAreaRules) Actions -----------------------------------------------------------------

    async Task<bool> HandleRulesetAction(Player player, byte[] message)
    {
        byte row;
        byte[] payload;
        try { (row, payload) = InstanceRulesets.ReadAction(message); }
        catch (InvalidDataException) { return false; }

        if (row == MercenaryTables.EncounterRulesRow)
            return await Choose(player, payload);
        if (row == MercenaryTables.AreaRulesRow)
            return await HandleAreaAction(player, payload);
        return false;
    }

    async Task<bool> HandleAreaAction(Player player, byte[] payload)
    {
        if (!InstanceMercenaries.TryReadAreaAction(payload, out var action)) return false;
        switch (action.Kind)
        {
            case InstanceMercenaries.AreaActionKind.Invite:
                return await HandleInvite(player, action.Key);
            case InstanceMercenaries.AreaActionKind.Reserve:
                return await HandleReserve(player);
            case InstanceMercenaries.AreaActionKind.Revive:
                return await HandleRevive(player, action.Key);
            case InstanceMercenaries.AreaActionKind.Dismiss:
                return await HandleDismiss(player, action.Key);
            case InstanceMercenaries.AreaActionKind.ShowCurrent:
                return await HandleShowMercenary(player, temporary: false);
            case InstanceMercenaries.AreaActionKind.ShowTemporary:
                return await HandleShowMercenary(player, temporary: true);
            default:
                return false;
        }
    }

    async Task<bool> HandleShowMercenary(Player player, bool temporary)
    {
        var roster = LoadRoster(player);
        byte? key = temporary
            ? (roster.Slots.ContainsKey(3) ? (byte)3 : null)
            : EffectiveInvitedKey(player, roster);
        if (key is not byte slotKey) return true;

        uint entityId = FindSpawnedEntityForKey(player, slotKey);
        if (entityId == 0) return true;
        await Send(player, InstanceWaypoints.OpenUi(MercenaryWire.LoadoutPanelKind, entityId, slotKey),
            $"0x007b show {(temporary ? "temporary" : "current")} mercenary loadout 0x{entityId:x} key {slotKey}");
        await CallVoice(player, entityId, MercenaryWire.FriendInspectFunction, "its loadout was opened");
        return true;
    }

    uint FindSpawnedEntityForKey(Player player, byte key)
    {
        if (companions.TryGetValue(player, out var comp) && comp.Mercenary.Key == key
            && player.Area.Monsters.ContainsKey(comp.EntityId))
            return comp.EntityId;
        if (loadoutNpcs.TryGetValue(player, out var map))
        {
            lock (map)
            {
                foreach (var (id, k) in map)
                    if (k == key && player.Area.Monsters.ContainsKey(id)) return id;
            }
        }
        return 0;
    }

    static bool IsOwnPersonalHideout(Player player) => !IsGuildHideoutInstance(player) && OwnHideout(player);

    bool IsWithdrawn(Player player, HiredMercenary merc) =>
        merc.IsPermanent && withdrawnMercenaries.TryGetValue(player, out var withdrawn)
        && withdrawn.TryGetValue(merc.Key, out int seed) && seed == merc.Seed;

    async Task<bool> HandleInvite(Player player, byte key)
    {
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !IsTownOrHideout(player)) return true;
            var area = player.Area;
            var expectedInstance = player.Instance;
            long epoch = CurrentAreaEpoch(player);
            var roster = LoadRoster(player);
            if (!roster.Slots.TryGetValue(key, out var merc) || merc.Dead || IsWithdrawn(player, merc)) return true;
            if (!MercenaryTables.UsableBy(merc.Level, player.Pools.Level)) return true;
            if (merc.IsPermanent && !CanHavePermanentFollower(player)) return true;

            byte? previousKey = EffectiveInvitedKey(player, roster);
            int expectedSeed = merc.Seed;
            bool hideoutSwap = false;
            if (IsHideout(player))
            {
                bool alreadyActive = previousKey == key
                    && companions.TryGetValue(player, out var active)
                    && !active.Closed && active.Mercenary.Key == key
                    && area.Monsters.ContainsKey(active.EntityId);
                if (!alreadyActive)
                {
                    hideoutSwap = true;
                    var candidate = new RosterState
                    {
                        Slots = roster.Slots,
                        InvitedKey = key,
                        InvitedBeforeTemporary = null,
                        ExiledPairs = roster.ExiledPairs,
                    };
                    bool spawned = await SpawnActiveCompanionIfEligible(
                        player, candidate, expectedArea: area, expectedEpoch: epoch);
                    if (!SameOpenArea(player, area, epoch)) return true;
                    if (!spawned)
                    {
                        if (previousKey is byte prev)
                            await RestoreHideoutCompanionOrNpc(
                                player, prev, area, epoch, skipCompanionRetry: prev == key);
                        return true;
                    }
                }
            }
            bool canHavePermanent = CanHavePermanentFollower(player);
            bool committed = false;
            roster = MutateRoster(player, r =>
            {
                if (SameOpenArea(player, area, epoch)
                    && r.Slots.TryGetValue(key, out var m) && m.Seed == expectedSeed
                    && !m.Dead && !IsWithdrawn(player, m)
                    && MercenaryTables.UsableBy(m.Level, player.Pools.Level)
                    && (!m.IsPermanent || canHavePermanent))
                {
                    r.InvitedKey = key;
                    r.InvitedBeforeTemporary = null; // the player's own choice stands
                    committed = true;
                }
            });
            if (hideoutSwap && !committed)
            {
                if (companions.TryGetValue(player, out var spawnedComp) && spawnedComp.Mercenary.Key == key)
                    await DespawnCompanion(player);
                if (EffectiveInvitedKey(player, roster) is byte restoredKey)
                {
                    await RestoreHideoutCompanionOrNpc(player, restoredKey, area, epoch);
                    if (previousKey is byte prev && prev != restoredKey
                        && SameOpenArea(player, area, epoch) && IsOwnPersonalHideout(player)
                        && roster.Slots.TryGetValue(prev, out var prevMerc) && prevMerc.IsPermanent)
                        await SpawnHideoutWaitingNpcForKey(player, roster, prev, area, epoch);
                }
                else if (previousKey is byte prev && SameOpenArea(player, area, epoch)
                    && IsOwnPersonalHideout(player)
                    && roster.Slots.TryGetValue(prev, out var fb) && fb.IsPermanent)
                    await SpawnHideoutWaitingNpcForKey(player, roster, prev, area, epoch);
                if (!SameOpenArea(player, area, epoch)) return true;
            }
            if (!SameOpenArea(player, area, epoch)) return true;
            byte? effectiveInvited = EffectiveInvitedKey(player, roster);
            bool sendFailed = false;
            bool hasUnhandled = false;
            try
            {
                await Send(player, InstanceMercenaries.AreaSetInvited(effectiveInvited),
                    committed
                        ? $"0x02c9 ruleset 0xa2 sub 6 invite key {key}"
                        : $"0x02c9 ruleset 0xa2 sub 6 invite key {key} rejected "
                            + $"(invited={effectiveInvited?.ToString() ?? "none"})",
                    still: () => SameOpenArea(player, area, epoch));
            }
            catch (Exception ex) when (IsOutputFailure(player, ex))
            {
                sendFailed = true;
            }
            catch
            {
                hasUnhandled = true;
                throw;
            }
            finally
            {
                if (committed)
                {
                    if (hideoutSwap && SameOpenArea(player, area, epoch))
                    {
                        try
                        {
                            await DespawnLoadoutNpcForKey(player, area, expectedInstance, key);
                        }
                        catch (Exception ex) when (hasUnhandled || IsOutputFailure(player, ex))
                        {
                        }
                        if (previousKey is byte prev && prev != key
                            && IsOwnPersonalHideout(player) && SameOpenArea(player, area, epoch))
                        {
                            try
                            {
                                await SpawnHideoutWaitingNpcForKey(player, roster, prev, area, epoch);
                            }
                            catch (Exception ex) when (hasUnhandled || IsOutputFailure(player, ex))
                            {
                            }
                        }
                    }
                }
            }
            if (committed && !sendFailed && SameOpenArea(player, area, epoch))
                await VoiceForKey(player, key, MercenaryWire.InviteFunction, "Rehire", "invited");
            return true;
        }
        finally { gate.Release(); }
    }

    async Task RestoreHideoutCompanionOrNpc(Player player, byte key, GameArea area, long epoch,
        bool skipCompanionRetry = false)
    {
        if (!SameOpenArea(player, area, epoch) || companions.TryGetValue(player, out _)) return;
        var expectedInstance = player.Instance;
        var fresh = LoadRoster(player);
        bool restored = false;
        if (!skipCompanionRetry && CanHaveCompanionInArea(player) && EffectiveInvitedKey(player, fresh) == key)
            restored = await SpawnActiveCompanionIfEligible(
                player, fresh, expectedArea: area, expectedEpoch: epoch);
        if (restored)
        {
            await DespawnLoadoutNpcForKey(player, area, expectedInstance, key);
            return;
        }
        if (SameOpenArea(player, area, epoch) && IsOwnPersonalHideout(player)
            && !companions.TryGetValue(player, out _))
            await SpawnHideoutWaitingNpcForKey(player, fresh, key, area, epoch);
    }

    async Task SpawnHideoutWaitingNpcForKey(Player player, RosterState roster, byte key,
        GameArea area, long epoch)
    {
        if (!SameOpenArea(player, area, epoch) || !IsHideout(player) || !IsOwnPersonalHideout(player)) return;
        if (!roster.Slots.TryGetValue(key, out var merc) || !merc.IsPermanent) return;
        bool hasBanner = false;
        if (hideoutBanners.TryGetValue(player, out var banners))
            lock (banners) hasBanner = banners.ContainsValue(key);
        if (!hasBanner) return;
        if (HideoutCatalog.ByAreaId(player.Layout.Id) is not { } hideout) return;
        var spots = MercenarySpots(player);
        if (merc.Key >= spots.Count) return;
        if (MercenaryTables.ClassOf(merc.ClassRow) is not { } kind
            || MercenaryTables.BuildOf(merc.BuildRow) is not { } build) return;
        if (Monsters.Find(kind.AlliedPath) is not { Supported: true } allied) return;
        var place = HideoutBannerPlacement(player, hideout, merc.Key);
        var map = loadoutNpcs.GetOrCreateValue(player);
        lock (map)
            if (map.ContainsValue(key)) return;
        var expectedInstance = player.Instance;
        uint spawnedId = await SpawnTownMercenaryOne(
            player, merc, kind, build, allied, InFrontOf(place), map, area, epoch, place.Rotation);
        if (spawnedId != 0 && (!SameOpenArea(player, area, epoch) || !IsOwnPersonalHideout(player)))
            await DespawnLoadoutNpcInArea(player, area, expectedInstance, spawnedId, key);
    }

    async Task<bool> HandleReserve(Player player)
    {
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !IsTownOrHideout(player)) return true;
            var area = player.Area;
            long epoch = CurrentAreaEpoch(player);
            byte? wasInvited = EffectiveInvitedKey(player, LoadRoster(player));
            // A companion leaves at once, so its line comes from no object; one waiting at its standard says it there.
            if (companions.TryGetValue(player, out var leaving) && !leaving.Closed)
                await SayVoice(player, leaving.Kind, leaving.Build, "SetToReserve", "sent to the reserve");
            else if (wasInvited is byte reserved && SameOpenArea(player, area, epoch))
                await VoiceForKey(player, reserved, MercenaryWire.ReserveFunction,
                    "SetToReserve", "sent to the reserve");
            var roster = MutateRoster(player, r => r.InvitedKey = r.InvitedBeforeTemporary = null);
            await DespawnCompanion(player);
            if (wasInvited is byte prev && SameOpenArea(player, area, epoch)
                && IsHideout(player) && IsOwnPersonalHideout(player))
                await SpawnHideoutWaitingNpcForKey(player, roster, prev, area, epoch);
            if (SameOpenArea(player, area, epoch))
            {
                try
                {
                    await Send(player, InstanceMercenaries.AreaSetInvited(null),
                        "0x02c9 ruleset 0xa2 sub 6 reserve (none invited)",
                        still: () => SameOpenArea(player, area, epoch));
                }
                catch (Exception ex) when (IsOutputFailure(player, ex))
                {
                    // Roster state is already committed; swallow disconnected output error.
                }
            }
            return true;
        }
        finally { gate.Release(); }
    }

    async Task<bool> HandleRevive(Player player, byte key)
    {
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !IsTownOrHideout(player)) return true;
            var area = player.Area;
            var expectedInstance = player.Instance;
            long epoch = CurrentAreaEpoch(player);
            uint? remainingGold = null;
            bool revived = false;
            Saves.Atomically(() =>
            {
                MutateRoster(player, r =>
                {
                    if (!r.Slots.TryGetValue(key, out var m) || !m.Dead) return;
                    var stash = PersonalStashOf(player);
                    if (m.ReviveCost > 0)
                    {
                        remainingGold = stash.TrySpendGold(m.ReviveCost);
                        if (remainingGold is null) return;
                    }
                    else remainingGold = stash.Gold;

                    m.Dead = false;
                    revived = true;
                });
            });
            if (!revived) return true;
            try
            {
                if (remainingGold is uint gold)
                    await Send(player, InstanceEntities.Gold(gold),
                        $"0x026e gold {gold} after reviving mercenary key {key}",
                        still: () => SameOpenArea(player, area, epoch));
                await Send(player, InstanceMercenaries.AreaSetAlive(key),
                    $"0x02c9 ruleset 0xa2 sub 2 revive key {key}",
                    still: () => SameOpenArea(player, area, epoch));
            }
            catch (Exception ex) when (IsOutputFailure(player, ex))
            {
                return true;
            }
            if (SameOpenArea(player, area, epoch) && CanHaveCompanionInArea(player))
            {
                var roster = LoadRoster(player);
                if (EffectiveInvitedKey(player, roster) == key)
                {
                    bool spawned = await SpawnActiveCompanionIfEligible(
                        player, roster, expectedArea: area, expectedEpoch: epoch);
                    if (!SameOpenArea(player, area, epoch)) return true;
                    if (spawned && IsHideout(player))
                        await DespawnLoadoutNpcForKey(player, area, expectedInstance, key);
                }
            }
            if (!SameOpenArea(player, area, epoch)) return true;
            await VoiceForKey(player, key, MercenaryWire.RehireFunction, "Rehire", "revived");
            return true;
        }
        finally { gate.Release(); }
    }

    async Task<bool> HandleDismiss(Player player, byte key)
    {
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || !IsTownOrHideout(player)) return true;
            var area = player.Area;
            var expectedInstance = player.Instance;
            long epoch = CurrentAreaEpoch(player);
            bool wasInvited = false;
            bool removed = false;
            IReadOnlyList<uint> clearedIds = [];
            byte? invRow = PlayerInventories.MercenaryRowForKey(key);
            RosterState roster = new();
            HiredMercenary? dismissed = null;

            Saves.Atomically(() =>
            {
                roster = MutateRoster(player, r =>
                {
                    if (!r.Slots.Remove(key, out dismissed)) return;
                    removed = true;
                    if (r.InvitedBeforeTemporary == key) r.InvitedBeforeTemporary = null;
                    if (r.InvitedKey == key)
                    {
                        wasInvited = true;
                        if (key == 3) TemporaryLeft(r);
                        else r.InvitedKey = null;
                    }
                    else if (key == 3) r.InvitedBeforeTemporary = null;
                });
                if (removed && invRow is byte row)
                    clearedIds = ItemsOf(player).ClearRow(row);
            });

            if (!removed) return true;

            // It leaves at once, so its parting line comes from no object.
            if (dismissed is not null && MercenaryTables.ClassOf(dismissed.ClassRow) is { } dismissedKind
                && MercenaryTables.BuildOf(dismissed.BuildRow) is { } dismissedBuild)
                await SayVoice(player, dismissedKind, dismissedBuild, "Dismiss", "dismissed");
            if (wasInvited)
                await DespawnCompanion(player);
            await DespawnLoadoutNpcForKey(player, area, expectedInstance, key);
            await DespawnBannerForKey(player, area, expectedInstance, key);
            if (!SameOpenArea(player, area, epoch)) return true;

            if (invRow is byte rRow && clearedIds.Count > 0)
            {
                var inv = ItemsOf(player);
                try
                {
                    await Send(player, InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(rRow), inv.NextRevision(rRow), clearedIds, []),
                        $"0x0041 clear dismissed mercenary inventory row {rRow}",
                        still: () => SameOpenArea(player, area, epoch));
                }
                catch (Exception ex) when (IsOutputFailure(player, ex))
                {
                    return true;
                }
            }

            try
            {
                await Send(player, InstanceMercenaries.AreaRemove(key),
                    $"0x02c9 ruleset 0xa2 sub 1 dismiss key {key}",
                    still: () => SameOpenArea(player, area, epoch));
            }
            catch (Exception ex) when (IsOutputFailure(player, ex))
            {
                return true;
            }
            if (wasInvited)
            {
                byte? invited = EffectiveInvitedKey(player, roster);
                try
                {
                    await Send(player, InstanceMercenaries.AreaSetInvited(invited),
                        invited is byte back
                            ? $"0x02c9 ruleset 0xa2 sub 6 key {back} follows again"
                            : "0x02c9 ruleset 0xa2 sub 6 invited cleared on dismiss",
                        still: () => SameOpenArea(player, area, epoch));
                }
                catch (Exception ex) when (IsOutputFailure(player, ex))
                {
                    return true;
                }
                if (invited is byte nextInvited && SameOpenArea(player, area, epoch)
                    && CanHaveCompanionInArea(player))
                {
                    bool spawned = await SpawnActiveCompanionIfEligible(
                        player, roster, expectedArea: area, expectedEpoch: epoch);
                    if (!SameOpenArea(player, area, epoch)) return true;
                    if (spawned && IsHideout(player))
                        await DespawnLoadoutNpcForKey(player, area, expectedInstance, nextInvited);
                }
            }
            return true;
        }
        finally { gate.Release(); }
    }

    // ---- Equipment Placement Validation, 0x4a Swap, C->S 0x010c Quick-Move & Live Refresh -------------------------------------

    string? ValidateMercenaryPlacement(InventoryPlacement placement)
    {
        if (!PlayerInventories.IsMercenaryRow(placement.Row)) return null;
        if (!PlayerInventories.IsPermanentMercenaryRow(placement.Row))
            return "temporary mercenary gear is locked";
        if (PlayerInventories.MercenaryKeyForRow(placement.Row) is not byte key)
            return "invalid mercenary inventory row";
        if (PlayerInventories.MercenarySlotAtX(placement.X) is not { } spec)
            return $"no mercenary equipment slot at x={placement.X}";

        var roster = LoadRoster(placement.Player);
        if (!roster.Slots.TryGetValue(key, out var merc))
            return $"no mercenary in slot {key}";
        if (!IsTownOrHideout(placement.Player) && roster.InvitedKey != key)
            return "reserved mercenary gear can only be changed in town or hideout";
        if (MercenaryTables.ClassOf(merc.ClassRow) is not { } kind || MercenaryTables.BuildOf(merc.BuildRow) is not { } build)
            return "unknown mercenary class or build";

        var currentItems = ItemsOf(placement.Player).Items(placement.Row);
        return MercenaryEquipment.CanEquip(placement.Player, kind, build, merc.Level, merc.IsPermanent,
            spec.EquipmentRow, placement.Item, currentItems);
    }

    async Task<bool> HandleMercenaryItemAction(Player player, InstanceItems.ItemAction action)
    {
        if (PlayerInventories.Row(action.InventoryId) is not byte row || !PlayerInventories.IsMercenaryRow(row))
            return false;
        if (!PlayerInventories.IsPermanentMercenaryRow(row))
            return true; // Swallow silently on locked temporary mercenary inventory

        var items = ItemsOf(player);
        var held = items.Items(PlayerInventories.Cursor).FirstOrDefault();
        var target = items.Items(row).FirstOrDefault(i => i.Id == action.ItemId);
        if (held is null || target is null) return true;

        // Treat clicking a held equippable item onto an occupied mercenary slot as a slot swap (same as PlaceItem).
        if (GameEvents.FirstInventoryRefusal(player, row, held.Item, target, target.X, target.Y) is not null)
            return true;

        var shapeOf = ShapeOf(player);
        var placed = items.Place(row, target.X, target.Y, shapeOf, out _, player: player);
        if (placed is null) return true;

        uint[] mercRemoved = placed.Displaced is { } swapped ? [swapped.Id]
            : placed.DestroyedId is uint destroyed ? [destroyed] : [];
        await Send(player, InstanceItems.InventoryChange(action.InventoryId, items.NextRevision(row),
            mercRemoved, [placed.Placed]),
            $"0x00bf mercenary slot {(placed.DestroyedId is not null ? "replace" : "swap")} in row {row}");
        await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.Cursor),
            items.NextRevision(PlayerInventories.Cursor), [held.Id],
            placed.Displaced is { } outItem ? [outItem with { X = 0, Y = 0 }] : []),
            "0x00bf cursor after mercenary swap");
        await GameEvents.RunInventoryChanged(player, row);
        return true;
    }

    async Task<bool> HandleQuickMove(Player player, byte[] message)
    {
        InstanceItems.MercenaryQuickMove req;
        try { req = InstanceItems.ReadMercenaryQuickMove(message); }
        catch (InvalidDataException) { return false; }

        if (PlayerInventories.MercenaryKeyForTarget(req.Target) is not byte key
            || PlayerInventories.MercenaryRowForKey(key) is not byte mercRow)
            return true;
        if (!PlayerInventories.IsPermanentMercenaryRow(mercRow))
            return true;

        var roster = LoadRoster(player);
        if (!roster.Slots.TryGetValue(key, out var merc)) return true;
        if (!IsTownOrHideout(player) && roster.InvitedKey != key) return true;
        if (MercenaryTables.ClassOf(merc.ClassRow) is not { } kind || MercenaryTables.BuildOf(merc.BuildRow) is not { } build)
            return true;

        var items = ItemsOf(player);
        bool expandedAllowed = ExpandedInventoryGranted(player);
        var currentItems = items.Items(mercRow);
        var moved = ItemMoves.MoveMercenaryEquipment(items, req.Target, req.ItemId, req.ToMercenary,
            req.FromExpanded, expandedAllowed, ShapeOf(player),
            canEquip: (equipRow, item) => MercenaryEquipment.CanEquip(player, kind, build, merc.Level, merc.IsPermanent,
                equipRow, item, currentItems) is null);
        if (moved is null) return true;

        // Publish source removal, destination placement, and optional swapped-out item
        if (moved.SwappedOut is { } swapped)
        {
            if (moved.From == moved.SwappedToRow)
            {
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
                    items.NextRevision(moved.From), [req.ItemId], [swapped]),
                    $"0x0041 mercenary quick-move swap in row {moved.From}");
            }
            else
            {
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
                    items.NextRevision(moved.From), [req.ItemId], []),
                    $"0x0041 mercenary quick-move remove from row {moved.From}");
                await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.SwappedToRow),
                    items.NextRevision(moved.SwappedToRow), [], [swapped]),
                    $"0x0041 mercenary quick-move swapped item to row {moved.SwappedToRow}");
            }
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
                items.NextRevision(moved.To), [swapped.Id], [moved.Placed]),
                $"0x0041 mercenary quick-move place in row {moved.To}");
        }
        else
        {
            uint[] toRemoved = moved.DestroyedId is uint destroyed ? [destroyed] : [];
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.From),
                items.NextRevision(moved.From), [req.ItemId], []),
                $"0x00bf mercenary quick-move remove from row {moved.From}");
            await Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(moved.To),
                items.NextRevision(moved.To), toRemoved, [moved.Placed]),
                $"0x00bf mercenary quick-move place in row {moved.To}");
        }

        await GameEvents.RunInventoryChanged(player, mercRow);
        return true;
    }

    PlayerMercenarySnapshot CurrentPlayerSnapshot(Player player)
    {
        var bonuses = LuminaryBonusesOf(player);
        var rules = GameEvents.ResolveCompanionRules(player, bonuses.CanHavePermanentFollower);
        return new PlayerMercenarySnapshot(rules.CanHavePermanentFollower, rules.AllowAllUniqueSlots, bonuses);
    }

    void RecordPlayerSnapshot(Player player) =>
        lastPlayerSnapshot.AddOrUpdate(player, CurrentPlayerSnapshot(player));

    void RecordEntitySync(Player player, uint entityId, IReadOnlyList<VisibleItem> looks,
        IReadOnlyList<(uint Key, int Value)> clientStats, uint life)
    {
        var map = lastEntitySync.GetOrCreateValue(player);
        lock (map) map[entityId] = new EntitySyncSnapshot(looks, clientStats, life);
    }

    void RemoveEntitySync(Player player, uint entityId)
    {
        if (lastEntitySync.TryGetValue(player, out var map))
            lock (map) map.Remove(entityId);
    }

    async Task OnInventoryChanged(Player player, byte row)
    {
        if (!PlayerInventories.IsPermanentMercenaryRow(row)) return;
        if (PlayerInventories.MercenaryKeyForRow(row) is not byte key) return;
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            await RefreshMercenaryAppearanceAndStats(player, key, equipmentChanged: true);
        }
        finally { gate.Release(); }
        await GearChangedVoice(player, key);
    }

    async Task OnPlayerStatsChanged(Player player)
    {
        // Guard against re-entrancy when SyncCompanionSharedAuras updates player aura buffs and re-fires PlayerStatsChanged
        lock (refreshingPlayer)
            if (refreshingPlayer.TryGetValue(player, out _)) return;

        for (int attempt = 0; ; attempt++)
        {
            long genBefore = ModHost.ReloadGeneration;
            bool reloadingBefore = ModHost.AnyReloading;
            if (CurrentPlayerSnapshot(player).CanHaveFollower) break;
            if (!reloadingBefore && !ModHost.AnyReloading && ModHost.ReloadGeneration == genBefore) break;
            if (attempt >= 8) return; // Defer destructive revocation until a stable post-reload sample is observed.
            try { await ModHost.WaitForAllReloadsAsync(); }
            catch (OperationCanceledException) { return; }
            if (player.Closed || player.LeavingArea) return;
        }
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea) return;
            long genBefore = ModHost.ReloadGeneration;
            bool reloadingBefore = ModHost.AnyReloading;
            var current = CurrentPlayerSnapshot(player);
            if (!current.CanHaveFollower
                && (reloadingBefore || ModHost.AnyReloading || ModHost.ReloadGeneration != genBefore))
                return; // Defer destructive revocation if a reload started while waiting for the gate.
            var area = player.Area;
            long epoch = CurrentAreaEpoch(player);
            if (lastPlayerSnapshot.TryGetValue(player, out var previous) && previous == current)
                return;
            lastPlayerSnapshot.AddOrUpdate(player, current);

            // Only act if this player has an active permanent companion or town/hideout permanent mercenary NPCs
            var roster = LoadRoster(player);
            if (companions.TryGetValue(player, out var comp) && comp.Mercenary.IsPermanent)
            {
                if (!current.CanHaveFollower)
                {
                    byte lostKey = comp.Mercenary.Key;
                    roster = MutateRoster(player, r =>
                    {
                        if (r.InvitedKey is byte ik && ik <= 2) r.InvitedKey = null;
                    });
                    await DespawnCompanion(player);
                    if (SameOpenArea(player, area, epoch) && IsHideout(player) && IsOwnPersonalHideout(player))
                        await SpawnHideoutWaitingNpcForKey(player, roster, lostKey, area, epoch);
                    if (SameOpenArea(player, area, epoch))
                        await Send(player, InstanceMercenaries.AreaSetInvited(null),
                            "0x02c9 ruleset 0xa2 sub 6 follower lost",
                            still: () => SameOpenArea(player, area, epoch));
                    return;
                }
                await RefreshMercenaryAppearanceAndStats(player, comp.Mercenary.Key, equipmentChanged: false);
            }
            else if (IsTownOrHideout(player) && loadoutNpcs.TryGetValue(player, out var map))
            {
                if (!current.CanHaveFollower && roster.InvitedKey is byte ik && ik <= 2)
                {
                    roster = MutateRoster(player, r =>
                    {
                        if (r.InvitedKey is byte k && k <= 2) r.InvitedKey = null;
                    });
                    if (SameOpenArea(player, area, epoch))
                        await Send(player, InstanceMercenaries.AreaSetInvited(null),
                            "0x02c9 ruleset 0xa2 sub 6 follower lost",
                            still: () => SameOpenArea(player, area, epoch));
                }
                byte[] keys;
                lock (map) keys = [.. map.Values.Distinct()];
                foreach (byte key in keys)
                    if (roster.Slots.TryGetValue(key, out var m) && m.IsPermanent)
                        await RefreshMercenaryAppearanceAndStats(player, key, equipmentChanged: false);
            }
        }
        finally { gate.Release(); }
    }

    async Task RefreshMercenaryAppearanceAndStats(Player player, byte key, bool equipmentChanged)
    {
        lock (refreshingPlayer) refreshingPlayer.AddOrUpdate(player, new object());
        try
        {
            var roster = LoadRoster(player);
            if (!roster.Slots.TryGetValue(key, out var merc)) return;
            if (MercenaryTables.ClassOf(merc.ClassRow) is not { } kind || MercenaryTables.BuildOf(merc.BuildRow) is not { } build) return;
            var invRow = PlayerInventories.MercenaryRowForKey(key);
            var items = invRow is byte r ? ItemsOf(player).Items(r) : [];
            var looks = MercenaryEquipment.VisualsFromItems(kind, build, items);
            Dictionary<uint, int>? received = null;
            bool esRecharging = false;
            var nearby = MercenaryEquipment.Presence.None;
            (int Endurance, int Frenzy, int Power) charges = default;
            IReadOnlySet<string> recent = new HashSet<string>();
            var wearer = MercenaryEquipment.Wearer.None;
            Func<ushort, bool>? activeBuffRow = null;
            using (ProjectileMutation(player))
                if (companions.TryGetValue(player, out var reached) && reached.Mercenary.Key == key)
                {
                    received = ReceivedStats(reached);
                    charges = MonsterChargesOf(reached.Monster);
                    recent = reached.HitRecovery.Recent.Snapshot(AreaTime(player));
                    wearer = ReadCompanionWearer(player, reached, AreaTime(player));
                    esRecharging = reached.ShieldPool.Recharging;
                    if (reached.ActiveSelfBuffs.Count > 0)
                    {
                        var buffRows = new HashSet<ushort>(reached.ActiveSelfBuffs.Count);
                        foreach (var b in reached.ActiveSelfBuffs)
                            if (b.BuffRow != 0) buffRows.Add(b.BuffRow);
                        if (buffRows.Count > 0) activeBuffRow = buffRows.Contains;
                    }
                    var watched = equipmentChanged
                        ? MercenaryEquipment.Presence.Unique | MercenaryEquipment.Presence.Pinnacle
                        : reached.Computed.Watched;
                    if (watched != MercenaryEquipment.Presence.None)
                    {
                        double now = AreaTime(player);
                        nearby = PresenceAtLocked(player, reached.Monster.Walk.Position(now), now, watched);
                    }
                }
            var computed = MercenaryEquipment.ComputeInCombat(player, kind, build, merc.Level, AreaLevelOf(player), items, merc.IsPermanent,
                merc.Skills, received, esRecharging, nearby, charges, recent, wearer, activeBuffRow);

            uint entityId = 0;
            IReadOnlyList<GrantedSkill>? updatedSkills = null;
            bool skillsChanged = false;
            ushort[] removedSkillIds = [];
            uint life = 0, maxLife = 0;
            uint? updatedEs = null;
            MonsterCatalog.Variety? variety = null;
            uint syncBuffsEntityId = 0;
            HashSet<ushort>? syncBuffsExisting = null;
            long buffEffectsRev = GameEvents.CompanionBuffEffects.Revision;
            using (ProjectileMutation(player))
            {
                // Find spawned entity (either active companion in combat area, or town/hideout NPC)
                CompanionRuntime? activeComp = null;
                if (companions.TryGetValue(player, out var comp) && comp.Mercenary.Key == key)
                {
                    entityId = comp.EntityId;
                    activeComp = comp;
                }
                else if (loadoutNpcs.TryGetValue(player, out var map))
                {
                    lock (map)
                    {
                        foreach (var (id, k) in map)
                            if (k == key) { entityId = id; break; }
                    }
                }
                if (entityId == 0 || !player.Area.Monsters.TryGetValue(entityId, out var monster) || monster.Dead) return;

                // Update monster's server-side mods, MaxLife, MaxES, Kit, Actor.Skills, and ActiveCompanion unique count
                if (activeComp is not null && monster.Variety is { MovementSpeed: > 0 } movingVariety)
                {
                    double before = monster.Mods.Effects.MovementSpeed(movingVariety.MovementSpeed);
                    double after = computed.Mods.Effects.MovementSpeed(movingVariety.MovementSpeed);
                    if (before > 0 && before != after)
                    {
                        monster.Walk.SetSpeed(monster.Walk.Speed * after / before, AreaTime(player));
                        if (monster.Ailments.WalkFactor <= 0) monster.WalkSpeedAtZeroFactor *= after / before;
                    }
                }
                monster.Mods = computed.Mods;
                RefreshMonsterChargeStatsLocked(player.Area, entityId, monster, AreaTime(player));
                monster.MaxLife = computed.MaxLife;
                if (monster.Life > monster.MaxLife) monster.Life = monster.MaxLife;
                life = monster.Life;
                maxLife = monster.MaxLife;
                if (activeComp is not null && activeComp.Computed.Feast != computed.Feast)
                    activeComp.FeastReadyAt = AreaTime(player) + FeastOfFleshIntervalMs / 1000d;
                variety = monster.Variety;
                if (activeComp is not null)
                {
                    bool emptyShield = computed.StartsWithEmptyShield && !activeComp.Computed.StartsWithEmptyShield;
                    activeComp.Computed = computed;
                    bool rebuiltOnslaught = false;
                    for (int i = 0; i < activeComp.ActiveSelfBuffs.Count; i++)
                        if (activeComp.ActiveSelfBuffs[i].Effect == CompanionOnslaughtKey)
                        {
                            activeComp.ActiveSelfBuffs[i] = activeComp.ActiveSelfBuffs[i] with
                            {
                                Stats = BuildCompanionOnslaughtBuffStats(computed.Mods.Effects),
                            };
                            rebuiltOnslaught = true;
                        }
                    if (rebuiltOnslaught)
                        RebuildCompanionBuffStatsLocked(activeComp);
                    activeComp.LastBuffEffectsRevision = buffEffectsRev;
                    activeComp.LastBuffEffectsStats = computed.StatValues;
                    syncBuffsEntityId = entityId;
                    syncBuffsExisting = SnapshotCompanionShrineRowsLocked(activeComp);
                    activeComp.Avatar.Reconcile(null, 0, computed.AvatarHosts, AreaTime(player));
                    uint esBefore = activeComp.ShieldPool.Current;
                    activeComp.ShieldPool.SetMaximum(computed.MaxEnergyShield);
                    if (emptyShield) activeComp.ShieldPool.Empty();
                    activeComp.HitRecovery.PoolsChanged(monster, activeComp.ShieldPool, AreaTime(player));
                    activeComp.LastSentEsRecharging = activeComp.ShieldPool.Recharging;
                    if (activeComp.ShieldPool.Current != esBefore || activeComp.ShieldPool.Current != activeComp.LastSentEs)
                    {
                        activeComp.LastSentEs = activeComp.ShieldPool.Current;
                        player.Area.Life.Set(entityId, AreaLife.EnergyShieldPool, activeComp.ShieldPool.Current);
                        updatedEs = activeComp.ShieldPool.Current;
                    }
                    if (player.Companion is { } ac && ac.EntityId == entityId)
                    {
                        ac.EquippedUniqueCount = computed.EquippedUniqueCount;
                        ac.Ward.SetMaximum(computed.MaxWard);
                        bool floorChanged = ac.ActionSpeedFloorAura != computed.HasActionSpeedFloorAura;
                        bool perquilsChanged = ac.PerquilsToeAura != computed.HasPerquilsToeAura;
                        bool kingmakerChanged = ac.KingmakerAura != computed.KingmakerAura;
                        if (floorChanged || perquilsChanged || kingmakerChanged)
                        {
                            ac.ActionSpeedFloorAura = computed.HasActionSpeedFloorAura;
                            ac.PerquilsToeAura = computed.HasPerquilsToeAura;
                            ac.KingmakerAura = computed.KingmakerAura;
                            NotifyCompanionAllyAurasChanged(player, kingmakerChanged);
                        }
                    }
                    var oldKit = activeComp.Kit;
                    (updatedSkills, removedSkillIds) = RebuildCompanionKitAndAuras(player, activeComp, kind, build);
                    // The client times each action from its skill record, so a speed change (Haste) sends the records again.
                    skillsChanged = !oldKit.Select(k => (k.Effect, k.Attack.Seconds, k.Attack.Projectile?.Count))
                        .SequenceEqual(activeComp.Kit.Select(k => (k.Effect, k.Attack.Seconds, k.Attack.Projectile?.Count)));
                }
            }
            if (syncBuffsEntityId != 0)
                SyncCompanionBuffEffectsOutsideLock(player, syncBuffsEntityId, computed.StatValues, syncBuffsExisting);

            // Diff against last sent snapshot so unchanged equipment/stats/life do not spam the wire
            EntitySyncSnapshot? prev = null;
            if (lastEntitySync.TryGetValue(player, out var syncMap))
                lock (syncMap) syncMap.TryGetValue(entityId, out prev);

            bool looksChanged = equipmentChanged || prev is null || !LooksEqual(prev.Looks, looks);
            bool statsChanged = prev is null || !StatsEqual(prev.ClientStats, computed.ClientStats);
            bool lifeChanged = prev is null || prev.Life != life;

            RecordEntitySync(player, entityId, looks, computed.ClientStats, life);

            // Keep the origin snapshot in sync (looks, skills AND stats) for late joiners and hot-reload resumptions.
            IReadOnlyList<(uint Key, int Value)>? originPrevStats = null;
            if (player.MinionOrigins.TryGetValue(entityId, out var origin))
            {
                originPrevStats = origin.Object.Stats;
                if (looksChanged || statsChanged || skillsChanged || removedSkillIds.Length > 0)
                    player.MinionOrigins.TryUpdate(entityId, origin with
                    {
                        Object = origin.Object with
                        {
                            Equipped = looks,
                            Skills = updatedSkills ?? origin.Object.Skills,
                            Stats = computed.ClientStats,
                        },
                    }, origin);
            }

            if (looksChanged && variety is not null)
            {
                var dummyObj = new MonsterObject(0, 0, life, variety.ComponentsOrBase) { Equipped = looks };
                if (InstanceEntities.MonsterEquipmentUpdate(entityId, dummyObj) is { } equipUpdate)
                    await SendWorldRecord(player, entityId, equipUpdate, $"0x02bc mercenary 0x{entityId:x} equipment update");
            }

            if (updatedSkills is { Count: > 0 } && (equipmentChanged || statsChanged || skillsChanged || removedSkillIds.Length > 0))
            {
                await SendWorldRecord(player, entityId,
                    InstanceEntities.PlayerSkillsChange(entityId, updatedSkills, removedSkillIds),
                    $"0x02bc mercenary 0x{entityId:x} skills update ({updatedSkills.Count} skills)");
            }

            if (statsChanged)
            {
                // AreaStats.SetAll publishes one 0x01b3 delta and automatically zeroes departed equipment/aura keys.
                if (!player.Area.Stats.HasWritten(entityId))
                {
                    var baseline = prev?.ClientStats ?? originPrevStats;
                    if (baseline is { Count: > 0 }) player.Area.Stats.Created(entityId, baseline);
                }
                player.Area.Stats.SetAll(entityId, computed.ClientStats);
            }

            if (lifeChanged)
            {
                await SendWorldRecord(player, entityId, InstanceProtocol.LifeUpdate(entityId, life),
                    $"0x01b1 mercenary 0x{entityId:x} life {life}/{maxLife}");
            }

            if (updatedEs is uint currentEs)
            {
                await SendWorldRecord(player, entityId,
                    InstanceProtocol.LifeUpdate(entityId, currentEs, 0, AreaLife.EnergyShieldPool),
                    $"0x01b1 mercenary 0x{entityId:x} es {currentEs}/{computed.MaxEnergyShield}");
            }
        }
        finally
        {
            lock (refreshingPlayer) refreshingPlayer.Remove(player);
        }
    }

    static bool LooksEqual(IReadOnlyList<VisibleItem> a, IReadOnlyList<VisibleItem> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (!a[i].Equals(b[i])) return false;
        return true;
    }

    static bool StatsEqual(IReadOnlyList<(uint Key, int Value)> a, IReadOnlyList<(uint Key, int Value)> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    static Func<Item, PlayerInventories.Shape?> ShapeOf(Player player)
    {
        var catalog = ItemsFor(player);
        return item => catalog.ByHash(item.TypeHash) is { } bt
            ? new PlayerInventories.Shape(bt.Width, bt.Height, bt.Class, bt.MaxStack)
            : null;
    }
}
