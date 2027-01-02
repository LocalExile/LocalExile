using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Core.World;
using static GameServer.Modules.Breach.BreachTables;

namespace GameServer.Modules.Breach;

/// <summary>
/// Breach Boss controllers:
/// <list type="bullet">
/// <item><b>Wild Breach Boss</b>: Vruun, Marshal of Xesht (<c>Metadata/Monsters/Breach/WildBreachBoss</c>) with
/// <c>BellBreach</c> (Flesh Bell) and <c>HandPortal</c> (Titan Hand Slam daemon) combat mechanics.</item>
/// <item><b>Pinnacle Boss (Hive Colony, <c>ChayulaLeagueTowerBoss</c>)</b>: opened via <c>MapDeviceRecipes#72</c>
/// (Hivebrain Gland) — dual-boss controller for <b>It That Was Tul</b> (<c>FallenKnight</c>) and <b>It That Was Esh</b>
/// (<c>HandMage</c>) with <c>EshTulDialogueTimerController</c>, <c>BirthingSack</c>, <c>BossForceFieldDoor</c>,
/// <c>VolatileOrbChaos</c>/<c>VolatileOrbLightning</c>, <c>BreachBossLifeScalingPerLevel</c>,
/// <c>BreachlordDescensionObject</c> (Breachlord Bloodline), return exit portal (<c>BrequelPortalBoss</c>),
/// and <c>world.db</c> <c>drop_boss_items</c> + Wombgift/Hiveblood drops.</item>
/// </list>
/// </summary>
public sealed class BreachBosses
{
    const string PinnacleStateKey = "Breach.PinnacleBoss";
    const string WildStateKey = "Breach.WildBoss";
    const string DefeatedFlag = "ChayulaTowerBossDefeated";

    // ---- Wild Breach Boss (Vruun, Marshal of Xesht) ------------------------------------------------------------------

    public sealed class WildBossRecord
    {
        public uint BossId { get; set; }
        public int SpawnX { get; set; }
        public int SpawnY { get; set; }
        public byte Level { get; set; }
        public double NextMechanicAt { get; set; }
        /// <summary>When his Flesh Bells still to come rise (<see cref="BreachTables.BellDelays"/>), earliest first.</summary>
        public List<double> BellsAt { get; set; } = [];
        public List<uint> Adds { get; set; } = [];
        public bool Dead { get; set; }
    }

    public sealed class WildBossState
    {
        public List<WildBossRecord> Bosses { get; set; } = [];
        [JsonIgnore] internal SemaphoreSlim Gate { get; } = new(1, 1);
        // 0 = active, 1 = killed, 2 = retiring.
        [JsonIgnore] internal ConcurrentDictionary<uint, int> BossStates { get; } = new();
        // Tracks presetIds currently in SpawnWildBoss between allocation and Gate commit/cleanup.
        [JsonIgnore] internal ConcurrentDictionary<uint, byte> InFlightSpawns { get; } = new();
        [JsonIgnore] internal BreachAtlas? Atlas;
        [JsonIgnore] internal volatile bool Retired;
    }

    static readonly ConditionalWeakTable<InstanceState, WildBossState> WildStates = new();
    static readonly object WildStatesLock = new();
    static readonly JsonSerializerOptions Json = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    static WildBossState? WildOf(InstanceState instance)
    {
        if (WildStates.TryGetValue(instance, out var fast))
        {
            if (!fast.Retired) return fast;
            lock (WildStatesLock)
            {
                if (WildStates.TryGetValue(instance, out var known))
                {
                    if (!known.Retired) return known;
                    WildStates.Remove(instance);
                }
            }
        }
        if (!instance.ContentState.TryGetValue(WildStateKey, out var text)) return null;
        var parsed = JsonSerializer.Deserialize<WildBossState>(text, Json) ?? new();
        foreach (var rec in parsed.Bosses)
            if (!rec.Dead) parsed.BossStates.TryAdd(rec.BossId, 0);
        lock (WildStatesLock)
        {
            if (WildStates.TryGetValue(instance, out var known))
            {
                if (!known.Retired) return known;
                WildStates.Remove(instance);
            }
            WildStates.Add(instance, parsed);
            return parsed;
        }
    }

    static WildBossState GetOrCreateWild(InstanceState instance, BreachAtlas atlas)
    {
        if (WildOf(instance) is { } existing) return existing;
        lock (WildStatesLock)
        {
            if (WildStates.TryGetValue(instance, out var known))
            {
                if (!known.Retired) return known;
                WildStates.Remove(instance);
            }
            var created = new WildBossState { Atlas = atlas };
            WildStates.Add(instance, created);
            return created;
        }
    }

    internal static async Task RetireWildBossIfLoaded(InstanceState instance, GameArea area, uint bossId)
    {
        if (bossId == 0) return;
        if (!WildStates.TryGetValue(instance, out var state) || state.Retired) return;
        if (!state.BossStates.TryUpdate(bossId, 2, 0))
        {
            if (!state.BossStates.TryGetValue(bossId, out var existing) || existing != 2) return;
        }
        await state.Gate.WaitAsync();
        try
        {
            if (state.Retired) return;
            var rec = state.Bosses.FirstOrDefault(b => b.BossId == bossId && !b.Dead);
            if (rec is not null)
            {
                uint[] adds = [.. rec.Adds];
                rec.Adds.Clear();
                rec.Dead = true;
                state.BossStates.TryRemove(bossId, out _);
                TrySaveWild(instance, state, "dismiss-fallback");
                var liveMembers = instance.PlayersExcept(0)
                    .Where(p => Current(p) && ReferenceEquals(p.Instance, instance)
                        && ReferenceEquals(p.Area, area)).ToList();
                try { await RemoveWildBossAdds(instance, area, rec.BossId, adds, liveMembers); }
                catch (Exception e)
                {
                    Console.WriteLine($"[breach] Vruun 0x{bossId:x}: fallback add cleanup failed: {e.Message}");
                }
            }
            else if (!state.InFlightSpawns.ContainsKey(bossId))
            {
                // Prune orphaned sentinel only when no in-flight SpawnWildBoss can still enter state.Gate.
                state.BossStates.TryRemove(new KeyValuePair<uint, int>(bossId, 2));
            }
        }
        finally { state.Gate.Release(); }
    }

    static void SaveWild(InstanceState instance, WildBossState state)
    {
        if (state.Retired) return;
        instance.ContentState[WildStateKey] = JsonSerializer.Serialize(state, Json);
    }

    static void TrySaveWild(InstanceState instance, WildBossState state, string context)
    {
        try { SaveWild(instance, state); }
        catch (Exception e) { Console.WriteLine($"[breach] Vruun state save failed ({context}): {e.Message}"); }
    }

    internal static async Task SendRemovalToMembers(
        InstanceState instance, GameArea area, IReadOnlyList<Player> members, uint bossId, uint entityId)
    {
        bool framedSent = false;
        bool scoped = Program.ViewOf.Value is not null;
        foreach (var member in members)
        {
            if (member.Closed || member.LeavingArea || !ReferenceEquals(member.Instance, instance)
                || !ReferenceEquals(member.Area, area) || member.Connection.WorldOutput.Closed) continue;
            bool framed = !scoped && member.Area.Owned && member.Connection.WorldOutput.Started;
            if (framed && framedSent) continue;
            bool memberAdmitted = false;
            try
            {
                await TrySendWorldRemoval(
                    member, entityId, null, null, null,
                    onAdmitted: usedFramed =>
                    {
                        memberAdmitted = true;
                        if (usedFramed) framedSent = true;
                    },
                    sendRemaining: false);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[breach] Vruun 0x{bossId:x}: remove entity 0x{entityId:x} "
                    + $"for {member.Character} failed: {e.Message}");
            }
            if (memberAdmitted)
            {
                try { await SendRemainingMonsters(member); }
                catch (Exception e)
                {
                    Console.WriteLine($"[breach] Vruun 0x{bossId:x}: remaining monsters "
                        + $"for {member.Character} failed: {e.Message}");
                }
            }
        }
    }

    public static Task<uint> SpawnWildBoss(Player runner, (int X, int Y) at, byte level, BreachAtlas atlas, Random rng) =>
        SpawnWildBoss(runner, at, level, atlas, rng, bells: false);

    /// <summary>Spawns Vruun, Marshal of Xesht (<c>Metadata/Monsters/Breach/WildBreachBoss</c>) at <paramref name="at"/>.
    /// <paramref name="bells"/>: his three opening Flesh Bells (<see cref="BreachTables.BellDelays"/>), captured only for the
    /// stabilise Vruun; the chest and Fortress ones keep the plain bell-or-hand mechanic.</summary>
    public static async Task<uint> SpawnWildBoss(Player runner, (int X, int Y) at, byte level, BreachAtlas atlas, Random rng, bool bells)
    {
        if (runner.Instance is not { } instance) return 0;
        // Vruun belongs to Unstable Breaches only: never a Hive, a Hive Fortress or the Hive Colony. Beyond content in
        // the map is unaffected. Check the spawn point against embedded Hives/Fortresses so a map carrying both a Hive
        // and Scarab-added Unstable Breaches still lets Unstable Breaches spawn Vruun.
        if (runner.Layout.Id is FortressAreaId or BossAreaId
            || BreachWorldHost.Current is { } host
                && (host.Fortresses.BlocksContentAt(runner, at) || host.Hives.BlocksContentAt(runner, at))) return 0;
        if (Monsters.Find(WildBossId) is not { Supported: true } variety)
        {
            Console.WriteLine($"[breach] Wild boss {WildBossId} unsupported in catalog");
            return 0;
        }
        var extra = atlas.BuildMonsterMods(level, isBoss: true);
        var state = GetOrCreateWild(instance, atlas);
        var area = runner.Area;
        double spawnAt = area.Driven && area.Frame > 0 ? area.Time : AreaTime(runner);
        uint presetId = instance.World.NewMonsterId();
        state.InFlightSpawns.TryAdd(presetId, 0);
        state.BossStates.TryAdd(presetId, 0);
        bool admitted = false;
        uint id;
        void CleanOrphan()
        {
            state.InFlightSpawns.TryRemove(presetId, out _);
            state.BossStates.TryRemove(presetId, out _);
            if (area.Monsters.Remove(presetId, out var orphan)
                || area.DormantRoster.Remove(presetId, out orphan))
            {
                orphan.Dead = true;
                orphan.Life = 0;
                orphan.ActionGeneration++;
            }
            instance.World.MonsterOrigins.TryRemove(presetId, out _);
            area.Buffs.Removed(presetId);
        }
        try
        {
            id = await SpawnMonster(presetId, runner, BreachEncounter.Risen(variety), level, MonsterRarity.Unique,
                at.X, at.Y, alone: false, extraMods: extra,
                owned: (_, _) => { admitted = true; });
            if (id != 0) admitted = true;
        }
        catch
        {
            bool inArea = admitted || area.Monsters.ContainsKey(presetId) || area.DormantRoster.ContainsKey(presetId);
            if (inArea)
            {
                CleanOrphan();
                var liveMembers = instance.PlayersExcept(0)
                    .Where(p => Current(p) && ReferenceEquals(p.Instance, instance)
                        && ReferenceEquals(p.Area, area)).ToList();
                await SendRemovalToMembers(instance, area, liveMembers, presetId, presetId);
            }
            throw;
        }
        finally
        {
            if (!admitted) CleanOrphan();
        }
        if (id == 0) return 0;
        // map_breach_faridun_empowered_monsters (3.30 Mirage): Vruun is Astral-touched.
        if (atlas.FaridunEmpoweredMonsters && ReferenceEquals(runner.Area, area))
        {
            try { MakeAstralTouched(runner, id); }
            catch (Exception e)
            {
                Console.WriteLine($"[breach] Vruun 0x{id:x}: Astral-touched setup failed: {e.Message}");
            }
        }

        // Once he is up his id is returned whatever a send below does, so the Breach waits for him.
        bool retiringEarly = state.Retired
            || (state.BossStates.TryGetValue(id, out var preState) && preState == 2);
        if (!retiringEarly)
        {
            try
            {
                await SetMonsterStates(instance, area, id,
                    ("minimap_icon", 1), ("boss_life_bar", 1), ("spawned_in_breach", 1), ("breachenraged", 1));
            }
            catch (Exception e)
            {
                Console.WriteLine($"[breach] Vruun 0x{id:x}: his states failed to send: {e.Message}");
            }
        }
        bool retired = false;
        await state.Gate.WaitAsync();
        try
        {
            if (state.Retired || (state.BossStates.TryGetValue(id, out var curState) && curState == 2))
            {
                retired = true;
            }
            else
            {
                double now = area.Driven && area.Frame > 0 ? area.Time : spawnAt;
                state.Bosses.Add(new WildBossRecord
                {
                    BossId = id,
                    SpawnX = at.X,
                    SpawnY = at.Y,
                    Level = level,
                    NextMechanicAt = now + 6.0,
                    BellsAt = bells ? [.. BellDelays.Select(d => now + d)] : [],
                });
                state.InFlightSpawns.TryRemove(presetId, out _);
                TrySaveWild(instance, state, "spawn");
            }
        }
        finally { state.Gate.Release(); }
        if (retired)
        {
            CleanOrphan();
            var liveMembers = instance.PlayersExcept(0)
                .Where(p => Current(p) && ReferenceEquals(p.Instance, instance)
                    && ReferenceEquals(p.Area, area)).ToList();
            await SendRemovalToMembers(instance, area, liveMembers, id, id);
            return 0;
        }
        Console.WriteLine($"[breach] Spawned Vruun 0x{id:x} at ({at.X}, {at.Y}), level {level}");
        return id;
    }

    public async Task StepWild(Player runner, double seconds)
    {
        if (runner.Instance is not { } instance || !Current(runner) || runner.Paused || !IsMonsterRunner(runner)
            || WildOf(instance) is not { } state) return;
        var area = runner.Area;
        if (state.Retired || state.BossStates.IsEmpty) return;
        if (!await state.Gate.WaitAsync(0)) return;
        bool dirty = false;
        try
        {
            if (state.Retired) return;
            double now = AreaTime(runner);
            var rng = AreaRng(runner);
            bool stale = false;
            foreach (var rec in state.Bosses)
            {
                if (state.Retired) break;
                if (rec.Dead) continue;
                if (state.BossStates.TryGetValue(rec.BossId, out var curState) && curState == 2)
                {
                    var members = Members(runner);
                    uint[] adds = [.. rec.Adds];
                    rec.Adds.Clear();
                    rec.Dead = true;
                    state.BossStates.TryRemove(rec.BossId, out _);
                    TrySaveWild(instance, state, "step");
                    dirty = false;
                    try { await RemoveWildBossAdds(instance, area, rec.BossId, adds, members); }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[breach] Vruun 0x{rec.BossId:x}: retired cleanup failed: {e.Message}");
                    }
                    if (state.Retired || !Current(runner) || !ReferenceEquals(runner.Instance, instance)) break;
                    continue;
                }
                // A runner who walks out of range can leave Vruun dormant. He still owns his adds,
                // and a sleeping boss has neither been defeated nor earned his party payout.
                if (!area.Monsters.TryGetValue(rec.BossId, out var boss)
                    && area.DormantRoster.TryGetValue(rec.BossId, out boss) && !boss.Dead && boss.Life > 0) continue;
                if (boss is null || boss.Dead || boss.Life == 0)
                {
                    var members = Members(runner);
                    uint[] adds = [.. rec.Adds];
                    rec.Adds.Clear();
                    rec.Dead = true;
                    bool removedState = state.BossStates.TryRemove(rec.BossId, out var bossState);
                    TrySaveWild(instance, state, "step");
                    dirty = false;
                    if (removedState && bossState == 2)
                    {
                        try { await RemoveWildBossAdds(instance, area, rec.BossId, adds, members); }
                        catch (Exception e)
                        {
                            Console.WriteLine(
                                $"[breach] Vruun 0x{rec.BossId:x}: retired cleanup failed: {e.Message}");
                        }
                        if (state.Retired || !Current(runner) || !ReferenceEquals(runner.Instance, instance)) break;
                        continue;
                    }
                    try
                    {
                        await CleanupWildBoss(
                            runner, instance, area, rec, adds, members, state.Atlas ?? BreachAtlas.From(runner));
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[breach] Vruun 0x{rec.BossId:x}: cleanup failed: {e.Message}");
                    }
                    if (state.Retired || !Current(runner) || !ReferenceEquals(runner.Instance, instance)) break;
                    continue;
                }
                var pos = boss.Walk.Position(now);
                async Task SpawnAdd(string addId)
                {
                    if (Monsters.Find(addId) is not { Supported: true } addVar) return;
                    double a = rng.NextDouble() * Math.Tau;
                    var spot = runner.Layout.Near(((int)Math.Round(pos.X + Math.Cos(a) * 14),
                        (int)Math.Round(pos.Y + Math.Sin(a) * 14)));
                    uint aid = await SpawnMonster(runner, addVar, rec.Level, MonsterRarity.Normal, spot.X, spot.Y, alone: false,
                        owned: (_, m) => m.SummonerId = rec.BossId);
                    if (aid != 0) rec.Adds.Add(aid);
                }
                bool retiring = false;
                // His three bells right after he rises (retail 3.30); the bell-or-hand mechanic below after that.
                while (rec.BellsAt is { Count: > 0 } bells && now >= bells[0])
                {
                    if (state.Retired || !Current(runner) || !ReferenceEquals(runner.Instance, instance))
                    {
                        stale = true;
                        break;
                    }
                    if (state.BossStates.TryGetValue(rec.BossId, out var bellState) && bellState == 2)
                    {
                        retiring = true;
                        break;
                    }
                    rec.BellsAt.RemoveAt(0);
                    try { await SpawnAdd(WildBossBellId); }
                    catch (Exception e) { Console.WriteLine($"[breach] Vruun 0x{rec.BossId:x}: a bell failed to spawn: {e.Message}"); }
                    dirty = true;
                }
                // A runner gone during a bell's spawn steps nothing more (the next runner takes over).
                if (stale || state.Retired || !Current(runner) || !ReferenceEquals(runner.Instance, instance)) break;
                if (retiring || (state.BossStates.TryGetValue(rec.BossId, out var postBellState)
                    && postBellState == 2)) continue;
                if (now < rec.NextMechanicAt) continue;
                rec.NextMechanicAt = now + 7.5;
                dirty = true;
                rec.Adds.RemoveAll(id => !(area.Monsters.TryGetValue(id, out var m)
                    || area.DormantRoster.TryGetValue(id, out m)) || m.Dead || m.Life == 0);
                if (rec.Adds.Count >= 3) continue;
                try { await SpawnAdd(rng.Next(2) == 0 ? WildBossBellId : WildBossHandId); }
                catch (Exception e)
                {
                    Console.WriteLine($"[breach] Vruun 0x{rec.BossId:x}: an add failed to spawn: {e.Message}");
                }
                if (state.Retired || !Current(runner) || !ReferenceEquals(runner.Instance, instance)) break;
            }
        }
        finally
        {
            try
            {
                if (dirty) TrySaveWild(instance, state, "step");
            }
            finally { state.Gate.Release(); }
        }
    }

    static async Task RemoveWildBossAdds(
        InstanceState instance, GameArea area, uint bossId, IReadOnlyList<uint> adds, IReadOnlyList<Player> members)
    {
        foreach (uint addId in adds)
        {
            if (area.Monsters.Remove(addId, out var m) || area.DormantRoster.Remove(addId, out m))
            {
                m.Dead = true;
                m.Life = 0;
                m.ActionGeneration++;
            }
            instance.World.MonsterOrigins.TryRemove(addId, out _);
            area.Buffs.Removed(addId);
            await SendRemovalToMembers(instance, area, members, bossId, addId);
        }
    }

    static async Task CleanupWildBoss(
        Player runner, InstanceState instance, GameArea area,
        WildBossRecord rec, IReadOnlyList<uint> adds, List<Player> members, BreachAtlas atlas)
    {
        var rng = AreaRng(runner);
        await RemoveWildBossAdds(instance, area, rec.BossId, adds, members);

        int baseBlood = atlas.BossHivebloodInsteadOfGold ? 240 : 140;
        foreach (var member in members)
        {
            if (!Current(member) || !ReferenceEquals(member.Instance, instance)) continue;
            try
            {
                await GiveHiveblood(member, atlas.ScaleHiveblood(member, baseBlood));
                int gifts = atlas.RollWombgiftQuantity(1, rng);
                if (atlas.BossAdditionalWombgiftChancePct > 0 && rng.Next(100) < atlas.BossAdditionalWombgiftChancePct)
                    gifts++;
                for (int i = 0; i < gifts; i++)
                {
                    string? giftId = atlas.RollWombgiftBaseId(member, rec.Level, rng);
                    if (giftId is not null && MakeWombgift(member, giftId, rec.Level, rng) is { } gift)
                    {
                        bool held = BreachWorldHost.Current is { } host
                            && host.Unstable.TryHoldWombgift(member, rec.BossId, gift);
                        if (!held) await DropGroundItem(member, (rec.SpawnX, rec.SpawnY), gift, "Vruun Wombgift");
                    }
                }
                // Hivebrain Gland & Breach ring / gems drop via world.db drop_boss_items on Vruun's kill
                // (OnDrops upgrades RingB1..5 to Rare).
                if (BreachHub.TryRollBodyPart(member, rec.Level, rng, BreachHub.BodyPartSource.Vruun) is { } bodyPart)
                    await DropGroundItem(member, (rec.SpawnX, rec.SpawnY), bodyPart, "Vruun quest body part");
            }
            catch (Exception e)
            {
                Console.WriteLine(
                    $"[breach] Vruun 0x{rec.BossId:x}: payout for {member.Character} failed: {e.Message}");
            }
        }
    }

    /// <summary>Dismisses a wild boss without awarding kill rewards (e.g. when a Hive Fortress fails).</summary>
    public static Task DismissWildBoss(Player runner, uint bossId) =>
        runner.Instance is { } instance ? DismissWildBoss(instance, runner.Area, bossId) : Task.CompletedTask;

    internal static async Task DismissWildBoss(InstanceState instance, GameArea area, uint bossId)
    {
        if (bossId == 0 || WildOf(instance) is not { } state || state.Retired) return;
        if (!state.BossStates.TryUpdate(bossId, 2, 0))
        {
            if (!state.BossStates.TryGetValue(bossId, out var existing) || existing != 2) return;
        }
        await state.Gate.WaitAsync();
        try
        {
            if (state.Retired) return;
            var rec = state.Bosses.FirstOrDefault(b => b.BossId == bossId && !b.Dead);
            if (rec is null)
            {
                if (state.InFlightSpawns.ContainsKey(bossId)) return;
                state.BossStates.TryRemove(new KeyValuePair<uint, int>(bossId, 2));
                if (area.Monsters.Remove(bossId, out var residual)
                    || area.DormantRoster.Remove(bossId, out residual))
                {
                    residual.Dead = true;
                    residual.Life = 0;
                    residual.Aggro = false;
                    residual.ActionGeneration++;
                    instance.World.MonsterOrigins.TryRemove(bossId, out _);
                    area.Buffs.Removed(bossId);
                    var liveMembers = instance.PlayersExcept(0)
                        .Where(p => Current(p) && ReferenceEquals(p.Instance, instance)
                            && ReferenceEquals(p.Area, area)).ToList();
                    try { await SendRemovalToMembers(instance, area, liveMembers, bossId, bossId); }
                    catch (Exception e)
                    {
                        Console.WriteLine($"[breach] Vruun 0x{bossId:x}: dismiss cleanup failed: {e.Message}");
                    }
                }
                return;
            }
            uint[] adds = [.. rec.Adds];
            rec.Adds.Clear();
            rec.Dead = true;
            state.BossStates.TryRemove(rec.BossId, out _);
            TrySaveWild(instance, state, "dismiss");
            var members = instance.PlayersExcept(0)
                .Where(p => Current(p) && ReferenceEquals(p.Instance, instance)
                    && ReferenceEquals(p.Area, area)).ToList();
            try
            {
                await RemoveWildBossAdds(instance, area, rec.BossId, adds, members);
            }
            finally
            {
                try
                {
                    if (area.Monsters.Remove(bossId, out var boss)
                        || area.DormantRoster.Remove(bossId, out boss))
                    {
                        boss.Dead = true;
                        boss.Life = 0;
                        boss.Aggro = false;
                        boss.ActionGeneration++;
                    }
                    instance.World.MonsterOrigins.TryRemove(bossId, out _);
                    area.Buffs.Removed(bossId);
                    await SendRemovalToMembers(instance, area, members, bossId, bossId);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"[breach] Vruun 0x{bossId:x}: dismiss cleanup failed: {e.Message}");
                }
            }
        }
        finally { state.Gate.Release(); }
    }

    // ---- Pinnacle Boss: Hive Colony (ChayulaLeagueTowerBoss — It That Was Tul & It That Was Esh) ---------------------

    public sealed class PinnacleState
    {
        public byte Level { get; set; } = 83;
        public int ArenaX { get; set; }
        public int ArenaY { get; set; }
        public int SackX { get; set; }
        public int SackY { get; set; }
        public int DoorX { get; set; }
        public int DoorY { get; set; }
        public float DoorRot { get; set; }
        public int AltarX { get; set; }
        public int AltarY { get; set; }
        public float AltarRot { get; set; }
        public uint DialogueControllerId { get; set; }
        public uint BirthingSackId { get; set; }
        public uint DoorId { get; set; }
        public uint DescensionAltarId { get; set; }
        public uint ExitPortalId { get; set; }
        public uint TulId { get; set; }
        public uint EshId { get; set; }
        public bool Started { get; set; }
        public bool TulDead { get; set; }
        public bool EshDead { get; set; }
        public bool EnragedSurvivor { get; set; }
        public int LootRolled;
        public int Phase { get; set; } // 0=idle, 1=opening (100..70%), 2=mid (70..35%), 3=final (<35% or one dead), 4=victory
        public double NextOrbAt { get; set; }
        public double NextDialogueAt { get; set; }
        public List<uint> Orbs { get; set; } = [];
        public List<BreachFortress.FortressChest> Coffers { get; set; } = [];
        /// <summary>Wombgifts rolled by the corridor coffers before the encounter's end; dropped once the twins fall.</summary>
        public List<Item> HeldWombgifts { get; set; } = [];
        [JsonIgnore] internal SemaphoreSlim Gate { get; } = new(1, 1);
        [JsonIgnore] internal bool ObjectsCreated;
    }

    readonly ConditionalWeakTable<InstanceState, PinnacleState> _pinnacle = new();

    internal static void ClearWildStates()
    {
        lock (WildStatesLock)
        {
            foreach (var (_, state) in WildStates)
                state.Retired = true;
            WildStates.Clear();
        }
    }

    public void Clear()
    {
        _pinnacle.Clear();
        _warcryMarks.Clear();
    }

    PinnacleState? PinnacleOf(InstanceState instance)
    {
        if (_pinnacle.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(PinnacleStateKey, out var text)) return null;
        return _pinnacle.GetValue(instance, _ => JsonSerializer.Deserialize<PinnacleState>(text, Json) ?? new());
    }

    static void SavePinnacle(InstanceState instance, PinnacleState state) =>
        instance.ContentState[PinnacleStateKey] = JsonSerializer.Serialize(state, Json);

    // The arena is entered through BossForceFieldDoor. The tower's portal pad and its return portal sit on the outside
    // of the door (88 cells from ArenaMiddle in ChayulaLeagueTowerBoss, door at ~82), so the bare 95-cell arena radius
    // started the fight and closed the door before the player walked in. Bound the radius by the door so the fight only
    // starts once a player is on the arena side of it.
    static double PinnacleArenaRadius(PinnacleState state)
    {
        if (state.DoorId == 0) return 95;
        double toDoor = double.Hypot(state.DoorX - state.ArenaX, state.DoorY - state.ArenaY);
        return toDoor > 16 ? Math.Min(95, toDoor - 8) : 95;
    }

    static bool InPinnacleArena(Player player, PinnacleState state, double now)
    {
        var (x, y) = player.Walk.Position(now);
        return double.Hypot(x - state.ArenaX, y - state.ArenaY) <= PinnacleArenaRadius(state);
    }

    public async Task AreaGenerated(Player player)
    {
        if (player.Layout.Id != BossAreaId || player.Instance is not { } instance || PinnacleOf(instance) is not null) return;
        var level = player.Layout.Level;
        var roomObjs = level?.RoomObjects ?? [];

        var mid = roomObjs.FirstOrDefault(o => o.Type == "Metadata/MiscellaneousObjects/ArenaMiddle");
        var sack = roomObjs.FirstOrDefault(o => o.Type == BirthingSackType);
        var door = roomObjs.FirstOrDefault(o => o.Type == BossDoorType);
        var altar = roomObjs.FirstOrDefault(o => o.Type == DescensionObjectType);

        var arenaCentre = mid is not null ? (mid.X, mid.Y)
            : sack is not null ? (sack.X, sack.Y - 40)
            : player.Layout.Near((player.Layout.GridW / 2, player.Layout.GridH / 2));

        var state = new PinnacleState
        {
            Level = AreaLevel(player),
            ArenaX = arenaCentre.Item1,
            ArenaY = arenaCentre.Item2,
            SackX = sack?.X ?? arenaCentre.Item1,
            SackY = sack?.Y ?? (arenaCentre.Item2 + 40),
            DoorX = door?.X ?? (arenaCentre.Item1 + 40),
            DoorY = door?.Y ?? (arenaCentre.Item2 - 50),
            DoorRot = door?.Rotation ?? 0.76f,
            AltarX = altar?.X ?? (arenaCentre.Item1 - 45),
            AltarY = altar?.Y ?? (arenaCentre.Item2 + 30),
            AltarRot = altar?.Rotation ?? 0.99f,
            DialogueControllerId = instance.World.TakeObjectId(),
            BirthingSackId = instance.World.TakeObjectId(),
            DoorId = door is not null ? instance.World.TakeObjectId() : 0,
            DescensionAltarId = instance.World.TakeObjectId(),
        };

        // The Coffers follow the native Breachlord tower boss_corridor topology (boss_corridor_01..04.arm,
        // BreachTowerBoss_01); sampled generated room_points do not always list those corridor rooms, so this may place
        // fewer (or no) coffers there, but when the rooms exist each contributes one corridor coffer.
        foreach (var room in (level?.Records ?? []).SelectMany(record => record.Rooms).Distinct())
        {
            if (!room.Room.Path.Contains("/breachtower/rooms/boss_corridor_", StringComparison.OrdinalIgnoreCase)) continue;
            var spot = room.Room.Points.Take(room.Room.PointCount)
                .Select(point => AreaObjects.Place(room, point.X, point.Y, point.Angle))
                .FirstOrDefault(at => player.Layout.WalkableFor(at.X, at.Y, 1)
                    && !state.Coffers.Any(c => c.X == at.X && c.Y == at.Y), (X: -1, Y: -1, Angle: 0f));
            if (spot.X < 0) continue;
            // ESTIMATED: one coffer per native corridor until the per-seed server placement rule is known.
            state.Coffers.Add(new()
            {
                Id = instance.World.TakeObjectId(),
                X = spot.X,
                Y = spot.Y,
                Rotation = spot.Angle,
                Model = BrequelChestModels[state.Coffers.Count % BrequelChestModels.Length],
            });
        }

        _pinnacle.AddOrUpdate(instance, state);
        SavePinnacle(instance, state);
        await PresentPinnacleObjects(player, state);
        Console.WriteLine($"[breach] Hive Colony (ChayulaLeagueTowerBoss) ready at ({state.ArenaX}, {state.ArenaY}), level {state.Level}");
    }

    public async Task Enter(Player player)
    {
        if (player.Layout.Id != BossAreaId || player.Instance is not { } instance || PinnacleOf(instance) is not { } state) return;
        await state.Gate.WaitAsync();
        try
        {
            if (!state.ObjectsCreated) await PresentPinnacleObjects(player, state);
            // A player arriving at the portal pad is still outside the closed door; only block the door for players
            // already inside the arena, so re-entering a started instance does not lock them out.
            if (state.Started && state.Phase < 4 && state.DoorId != 0 && Spec(BossDoorType) is { Size: > 0 } doorSpec
                && InPinnacleArena(player, state, AreaTime(player)))
                player.SetObjectBlocker(state.DoorId, state.DoorX, state.DoorY, doorSpec.Size, false,
                    collisionRadius: null, blocks: null, phased: true);
            if (state.Phase == 4 && state.ExitPortalId != 0)
                await EnsureExitPortal(player, state);
        }
        finally { state.Gate.Release(); }
    }

    async Task PresentPinnacleObjects(Player player, PinnacleState state)
    {
        state.ObjectsCreated = true;
        await CreateWorldObject(player, state.DialogueControllerId, DialogueControllerType, state.ArenaX, state.ArenaY,
            log: $"0x02bb EshTulDialogueTimerController 0x{state.DialogueControllerId:x}",
            states: [("talk_cooldown", 0)]);
        await CreateWorldObject(player, state.BirthingSackId, BirthingSackType, state.SackX, state.SackY,
            log: $"0x02bb BirthingSack 0x{state.BirthingSackId:x}",
            states: [("emerge", state.Started ? 1 : 0)]);
        if (state.DoorId != 0)
            await CreateWorldObject(player, state.DoorId, BossDoorType, state.DoorX, state.DoorY, state.DoorRot,
                blocked: state.Started && state.Phase < 4,
                transitionState: (byte)(state.Started && state.Phase < 4 ? 2 : 1));
        await CreateWorldObject(player, state.DescensionAltarId, DescensionObjectType, state.AltarX, state.AltarY, state.AltarRot,
            log: $"0x02bb BreachlordDescensionObject 0x{state.DescensionAltarId:x}",
            states: [("visible", state.Phase == 4 ? 1 : 0), ("enabled", state.Phase == 4 ? 1 : 0)]);
        foreach (var coffer in state.Coffers)
            await CreateWorldObject(player, coffer.Id, ChestBaseType, coffer.X, coffer.Y, coffer.Rotation,
                model: coffer.Model, opened: coffer.Opened, states: [("open", coffer.Opened ? 1 : 0)]);
    }

    static readonly IReadOnlyDictionary<uint, int> TulHinderStats = new Dictionary<uint, int>
    {
        [Stat.BaseMovementVelocityPlusPct] = -50,
    };

    static async Task ApplyTulUltimateHinder(IReadOnlyList<Player> members, uint tulId, SpawnedMonster tul, double now)
    {
        const ushort hinderBuff = 505;
        // shortcut: use the ExecuteGEAL targeting distance until the retail selector is measured.
        const double radius = 30;
        var (x, y) = tul.Walk.Position(now);
        foreach (var member in members)
        {
            var (px, py) = member.Walk.Position(now);
            if (double.Hypot(px - x, py - y) <= radius)
                await AddPlayerDebuff(member, hinderBuff, tulId, TulHinderStats, 2);
        }
    }

    public async Task Step(Player runner, double seconds)
    {
        if (runner.Layout.Id != BossAreaId || runner.Instance is not { } instance || PinnacleOf(instance) is not { } state
            || !Current(runner) || runner.Paused || !IsMonsterRunner(runner)) return;
        if (state.Phase == 4) return;
        if (!await state.Gate.WaitAsync(0)) return;
        try
        {
            double now = AreaTime(runner);
            var members = Members(runner);
            bool dirty = false;

            // Trigger dual-boss fight when any living player enters the arena
            if (!state.Started)
            {
                bool inArena = members.Any(m => { if (m.PlayerLife == 0 || InGracePeriod(m)) return false; return InPinnacleArena(m, state, now); });
                if (!inArena) return;
                await StartPinnacleFight(runner, members, state);
                SavePinnacle(instance, state);
                return;
            }

            // Track Tul and Esh life & states
            SpawnedMonster? tul = null, esh = null;
            bool tulAlive = state.TulId != 0 && runner.Area.Monsters.TryGetValue(state.TulId, out tul) && !tul.Dead && tul.Life > 0;
            bool eshAlive = state.EshId != 0 && runner.Area.Monsters.TryGetValue(state.EshId, out esh) && !esh.Dead && esh.Life > 0;

            if (!tulAlive && !state.TulDead) { state.TulDead = true; dirty = true; }
            if (!eshAlive && !state.EshDead) { state.EshDead = true; dirty = true; }

            // Both defeated -> Victory!
            if (state.TulDead && state.EshDead)
            {
                await CompletePinnacleFight(runner, members, state);
                SavePinnacle(instance, state);
                return;
            }

            // Enrage surviving twin when the other falls first
            if ((state.TulDead ^ state.EshDead) && !state.EnragedSurvivor)
            {
                state.EnragedSurvivor = true;
                state.Phase = 3;
                uint survivorId = state.TulDead ? state.EshId : state.TulId;
                string survivorName = state.TulDead ? "It That Was Esh" : "It That Was Tul";
                await SetMonsterStates(runner, survivorId, ("finalphasedialogue", 1), ("epk", 1), ("ultimate", 1));
                if (tulAlive && tul is not null && survivorId == state.TulId)
                    await ApplyTulUltimateHinder(members, state.TulId, tul, now);
                if (runner.Area.Monsters.TryGetValue(survivorId, out var surv) && !surv.Dead)
                {
                    uint heal = surv.MaxLife / 7;
                    surv.Life = Math.Min(surv.MaxLife, surv.Life + heal);
                    await SendWorldRecord(runner, survivorId, InstanceProtocol.LifeUpdate(survivorId, surv.Life), null);
                }
                Console.WriteLine($"[breach] {survivorName} absorbs fallen twin's essence and becomes Enraged");
                dirty = true;
            }

            // Combined HP phase checks (70% -> Phase 2, 35% -> Phase 3)
            double tulPct = tulAlive && tul is not null ? (double)tul.Life / Math.Max(1u, tul.MaxLife) : 0;
            double eshPct = eshAlive && esh is not null ? (double)esh.Life / Math.Max(1u, esh.MaxLife) : 0;
            double avgPct = (tulPct + eshPct) * 0.5;
            if (state.Phase < 2 && avgPct <= 0.70)
            {
                state.Phase = 2;
                if (tulAlive && tul is not null)
                {
                    await SetMonsterStates(runner, state.TulId, ("epk", 1), ("ultimate", 1));
                    await ApplyTulUltimateHinder(members, state.TulId, tul, now);
                }
                if (eshAlive) await SetMonsterStates(runner, state.EshId, ("epk", 1), ("music_EnergyEruption", 1));
                dirty = true;
            }
            else if (state.Phase < 3 && avgPct <= 0.35)
            {
                state.Phase = 3;
                if (tulAlive && tul is not null)
                {
                    await SetMonsterStates(runner, state.TulId, ("finalphasedialogue", 1), ("ultimate", 1));
                    await ApplyTulUltimateHinder(members, state.TulId, tul, now);
                }
                if (eshAlive) await SetMonsterStates(runner, state.EshId, ("finalphasedialogue", 1), ("ultimate", 1));
                dirty = true;
            }

            // Dialogue controller cooldown pulse
            if (now >= state.NextDialogueAt)
            {
                state.NextDialogueAt = now + 15.0;
                await SetObjectStates(runner, state.DialogueControllerId, DialogueControllerType, ("talk_cooldown", 1));
                await SetObjectStates(runner, state.DialogueControllerId, DialogueControllerType, ("talk_cooldown", 0));
            }

            // Periodic Volatile Orbs (Chaos / Lightning) while Esh is alive
            if (eshAlive && now >= state.NextOrbAt)
            {
                state.NextOrbAt = now + (state.Phase >= 3 ? 6.5 : 10.0);
                state.Orbs.RemoveAll(id => !runner.Area.Monsters.TryGetValue(id, out var o) || o.Dead || o.Life == 0);
                if (state.Orbs.Count < 4)
                {
                    var rng = AreaRng(runner);
                    string orbId = rng.Next(2) == 0 ? VolatileOrbChaosId : VolatileOrbLightningId;
                    if (Monsters.Find(orbId) is { Supported: true } orbVar)
                    {
                        double a = rng.NextDouble() * Math.Tau;
                        var spot = runner.Layout.Near(((int)Math.Round(state.ArenaX + Math.Cos(a) * 28),
                            (int)Math.Round(state.ArenaY + Math.Sin(a) * 28)));
                        uint oid = await SpawnMonster(runner, orbVar, state.Level, MonsterRarity.Normal, spot.X, spot.Y, alone: false);
                        if (oid != 0) state.Orbs.Add(oid);
                    }
                    dirty = true;
                }
            }

            if (dirty) SavePinnacle(instance, state);
        }
        finally { state.Gate.Release(); }
    }

    async Task StartPinnacleFight(Player runner, List<Player> members, PinnacleState state)
    {
        double now = AreaTime(runner);
        state.Started = true;
        state.Phase = 1;
        state.NextOrbAt = now + 8.0;
        state.NextDialogueAt = now + 12.0;

        await SetObjectStates(runner, state.BirthingSackId, BirthingSackType, ("emerge", 1));
        if (state.DoorId != 0)
        {
            await SetObjectBlocked(runner, state.DoorId, BossDoorType, blocked: true, (state.DoorX, state.DoorY));
            await SetObjectTransition(runner, state.DoorId, BossDoorType, state: 2);
        }

        int bossScale = BossLifeScale(state.Level);
        var extra = bossScale > 0
            ? new MonsterModSet([], [], new MonsterModEffects(new Dictionary<uint, int> { [MonsterModCatalog.EncounterLifeStat] = bossScale }))
            : null;

        var tulSpot = runner.Layout.Near((state.ArenaX - 18, state.ArenaY + 14));
        var eshSpot = runner.Layout.Near((state.ArenaX + 18, state.ArenaY + 14));

        // Adopt the area's existing boss_01.arm Tul & Esh if already populated so we never duplicate the dual bosses.
        foreach (var (mid, m) in runner.Area.Monsters)
        {
            if (m.Dead) continue;
            if (state.TulId == 0 && m.Variety?.Id == FallenKnightId) state.TulId = mid;
            else if (state.EshId == 0 && m.Variety?.Id == HandMageId) state.EshId = mid;
        }

        if (state.TulId == 0 && Monsters.Find(FallenKnightId) is { Supported: true } tulVar)
            state.TulId = await SpawnMonster(runner, tulVar, state.Level, MonsterRarity.Unique, tulSpot.X, tulSpot.Y,
                alone: false, extraMods: extra);
        if (state.TulId != 0)
            await SetMonsterStates(runner, state.TulId, ("boss_life_bar", 1), ("global_first_aggro", 1), ("epk", 1));

        if (state.EshId == 0 && Monsters.Find(HandMageId) is { Supported: true } eshVar)
            state.EshId = await SpawnMonster(runner, eshVar, state.Level, MonsterRarity.Unique, eshSpot.X, eshSpot.Y,
                alone: false, extraMods: extra);
        if (state.EshId != 0)
            await SetMonsterStates(runner, state.EshId, ("boss_life_bar", 1), ("global_first_aggro", 1), ("epk", 1), ("music_state", 1));

        Console.WriteLine($"[breach] Pinnacle dual-boss started: Tul=0x{state.TulId:x}, Esh=0x{state.EshId:x} (level {state.Level}, scale=+{bossScale}%)");
    }

    async Task CompletePinnacleFight(Player runner, List<Player> members, PinnacleState state)
    {
        state.Phase = 4;
        // Remove leftover Volatile Orbs before the durable completion checkpoint; network removals happen after it.
        List<uint> orbIds = [.. state.Orbs];
        foreach (uint oid in orbIds)
        {
            if (runner.Area.Monsters.Remove(oid, out var m)) { m.Dead = true; m.Life = 0; m.ActionGeneration++; }
            runner.Instance.World.MonsterOrigins.TryRemove(oid, out _);
        }
        state.Orbs.Clear();

        // Admit every held gift to the ground and checkpoint the bank/phase before any network send. A gift consumed
        // by a claiming hook (Ground.Add returned 0) is still admitted, not retained for another payout.
        var recipient = members.FirstOrDefault(GameEvents.AllowsLoot) ?? members.FirstOrDefault();
        List<(uint Id, WorldItemObject Ground)> admitted = [];
        if (recipient is not null)
        {
            lock (state.HeldWombgifts)
            {
                foreach (var gift in state.HeldWombgifts)
                {
                    var at = recipient.Layout.Near((state.ArenaX, state.ArenaY));
                    var ground = new WorldItemObject(at.X, at.Y, gift);
                    uint id = recipient.Instance.Ground.Add(ground, recipient);
                    if (id != 0) admitted.Add((id, ground));
                }
                state.HeldWombgifts.Clear();
            }
        }
        SavePinnacle(runner.Instance, state);

        if (state.DoorId != 0)
        {
            await SetObjectBlocked(runner, state.DoorId, BossDoorType, blocked: false);
            await SetObjectTransition(runner, state.DoorId, BossDoorType, state: 1);
        }
        foreach (uint oid in orbIds)
            foreach (var member in members) await SendWorldRemoval(member, oid, null);

        // Reveal Breachlord Bloodline Descension Altar
        if (Descendancies.Find("Breachlord") is { } bloodline)
            RecordBloodlineDefeat(runner, bloodline.Index, members);
        await SetObjectStates(runner, state.DescensionAltarId, DescensionObjectType, ("visible", 1), ("enabled", 1));

        // Award Pinnacle Hiveblood, guaranteed Wombgifts (including Ancient), and quest/league flags
        // (set flags before spawning exit portal so UpdateShownTransitions never collides with it).
        var atlas = BreachAtlas.From(runner);
        var rng = AreaRng(runner);
        // ESTIMATED: use the observed payout range uniformly until its exact distribution is measured.
        int baseBlood = rng.Next(1500, 2301);
        foreach (var member in members)
        {
            await SetQuestFlags(member, [DefeatedFlag]);
            bool defeated;
            lock (member.Character.LeagueQuestFlags)
                defeated = member.Character.LeagueQuestFlags.Contains(BreachHub.LqfEshAndTulDefeated);
            if (!defeated)
                await SetLeagueQuestFlags(member, [BreachHub.LqfEshAndTulDefeated]);
            await GiveHiveblood(member, atlas.ScaleHiveblood(member, baseBlood));
            if (MakeWombgift(member, AncientWombgift, state.Level, rng) is { } ancient)
                await DropGroundItem(member, (state.ArenaX, state.ArenaY), ancient, "Hive Colony Ancient Wombgift");
            for (int i = 0; i < 2; i++)
            {
                string? giftId = atlas.RollWombgiftBaseId(member, state.Level, rng);
                if (giftId is not null && MakeWombgift(member, giftId, state.Level, rng) is { } gift)
                    await DropGroundItem(member, (state.ArenaX + (i == 0 ? 6 : -6), state.ArenaY), gift, "Hive Colony Wombgift");
            }
            if (BreachHub.TryRollBodyPart(member, state.Level, rng, BreachHub.BodyPartSource.Breachlords) is { } bodyPart)
            {
                await DropGroundItem(member, (state.ArenaX, state.ArenaY + 6), bodyPart, "Hive Colony quest body part");
                await BreachHub.NotifyBodyPartDroppedAsync(member, bodyPart);
            }
        }

        if (recipient is not null)
        {
            foreach (var (id, ground) in admitted)
            {
                try { await SendGroundItem(recipient, id, ground, "Hive Colony coffer Wombgift", justDropped: true); }
                catch (Exception e) { Console.WriteLine($"[breach] Hive Colony coffer Wombgift notification failed: {e.Message}"); }
            }
        }

        // Spawn exit portal (BrequelPortalBoss / AreaTransition return to hideout)
        state.ExitPortalId = runner.Instance.World.TakeObjectId();
        foreach (var member in members)
            await EnsureExitPortal(member, state);

        Console.WriteLine($"[breach] Hive Colony pinnacle encounter defeated!");
    }

    static async Task EnsureExitPortal(Player player, PinnacleState state)
    {
        if (state.ExitPortalId == 0) return;
        ushort dest = MapRunOf(player)?.ReturnTo?.Area
            ?? AreaTransitionCatalog.HashOf(MonasteryAreaId)
            ?? player.Layout.Hash;
        var (ax, ay) = player.Layout.Near((state.ArenaX, state.ArenaY - 16));
        var gate = new AreaTransitionObject(ax, ay, dest, "Metadata/Terrain/Leagues/Breach/Doodads/EntranceBeanStalk01.ao") { Kind = 3 };
        if (!player.Area.Objects.Has(state.ExitPortalId))
            await SendWorldCreate(player, state.ExitPortalId,
                () => InstanceEntities.CreateObject(state.ExitPortalId, InstanceEntities.ObjectTypeHash(AreaTransitionObject.MetadataPath), gate.Blob()),
                $"0x02bb BrequelPortalBoss exit 0x{state.ExitPortalId:x} at ({ax}, {ay})", wake: true, awaitBirth: false);
    }

    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != BossAreaId || player.Instance is not { } instance || PinnacleOf(instance) is not { } state) return false;
        bool isAltar = state.DescensionAltarId != 0 && use.TargetId == state.DescensionAltarId;
        bool isExit = state.ExitPortalId != 0 && use.TargetId == state.ExitPortalId;
        var coffer = state.Coffers.Find(c => c.Id == use.TargetId);
        if (!isAltar && !isExit && coffer is null) return false;
        if (coffer is { Opened: true } || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;

        (int X, int Y) cell = coffer is not null ? (coffer.X, coffer.Y)
            : isAltar ? (state.AltarX, state.AltarY) : (state.ArenaX, state.ArenaY - 16);
        int reach = coffer is not null ? 4 : isAltar ? 6 : 8;
        if (!TryBeginObjectWalk(player, requestedAt, cell.X, cell.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, cell.X, cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (coffer is not null)
            {
                await state.Gate.WaitAsync();
                try
                {
                    if (coffer.Opened || !PlayerActionCurrent(player, action)) return true;
                    coffer.Opened = true;
                    SavePinnacle(instance, state);
                }
                finally { state.Gate.Release(); }

                await ShowChestOpened(player, coffer.Id, coffer.X, coffer.Y, coffer.Rotation, coffer.Model);
                bool heldWombgift = false;
                var placed = await PlaceBreachChestRewards(player, cell, state.Level, BreachAtlas.From(player),
                    AreaRng(player), brokenSpawners: 0, isLarge: false, isFortress: true,
                    holdWombgift: gift =>
                    {
                        lock (state.HeldWombgifts)
                        {
                            if (state.Phase == 4) return false;
                            state.HeldWombgifts.Add(gift);
                        }
                        heldWombgift = true;
                        return true;
                    });
                if (heldWombgift)
                {
                    await state.Gate.WaitAsync();
                    try { SavePinnacle(instance, state); }
                    finally { state.Gate.Release(); }
                }
                if (placed.Count > 0)
                    await ChestAnimations.DropAfterOpen(player, ChestAnimations.ChestDropDelaySeconds,
                        viewer => PresentBreachChestRewards(viewer, placed));
            }
            else if (isAltar && state.Phase == 4 && Descendancies.Find("Breachlord") is { } bloodline)
                await TryOpenBloodlineAltar(player, bloodline.Index);
            else if (isExit && state.Phase == 4)
            {
                if (MapRunOf(player)?.ReturnTo is { } ret)
                    await ChangeArea(player, new PendingTransfer(ret.Area, ret.Instance, false, ArriveAt: (ret.X, ret.Y))
                    {
                        TransitionType = InstanceTransfer.TransitionMapPortal,
                    }, "BrequelPortalBoss return");
                else if (AreaTransitionCatalog.HashOf(MonasteryAreaId) is { } monastery)
                    await ChangeArea(player, new PendingTransfer(monastery, 0, true, AtSpawn: true)
                    {
                        TransitionType = InstanceTransfer.TransitionMapPortal,
                    }, "BrequelPortalBoss to Monastery");
            }
        }
        finally
        {
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        return true;
    }

    const int WildWarcry = 12799;
    const int WarcryMarkEffect = 12803;
    const int WarcryExplosion = 12804;
    const double WarcryMarkRadius = 45;
    const double WarcryExplosionRadius = 40;

    sealed record WarcryMark(SpawnedMonster Target, MonsterAttack Attack, double Radius);
    readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<uint, WarcryMark>> _warcryMarks = new();
    static readonly MonsterKitHooks.ComboEventBinding[] WarcryContact = [new("contact", WarcryMarkEffect)];

    internal static IReadOnlyList<MonsterKitHooks.ComboEventBinding>? WarcryBindings(MonsterCatalog.Variety variety, int effect) =>
        variety.Id == WildBossId && effect == WildWarcry ? WarcryContact : null;

    internal void MarkWarcryTargets(Player player, uint bossId, SpawnedMonster boss, int effect, string eventName, double now)
    {
        if (effect != WildWarcry || eventName != "contact" || boss.Variety is not { Id: WildBossId } variety
            || player.Instance is not { } instance
            || BreachWorldHost.Current?.Unstable.Of(instance)?.Breaches.FirstOrDefault(b => b.Bosses.Contains(bossId)) is not { } breach)
            return;

        var center = boss.Walk.Position(now);
        var attack = BossKits.AttackFor(player, variety, boss.Level, WarcryExplosion, SkillCatalog.FirstSkillId);
        var damage = attack.Damage;
        if (damage.IsZero && Monsters.BaseDamage(variety, boss.Level) is { } baseDamage)
            damage = DamagePacket.Of(DamageType.Physical, baseDamage.Item1, baseDamage.Item2)
                .Scale(GolemData.Skill(SkillsFor(player), WarcryExplosion, boss.Level).Multiplier);
        attack = attack with { Damage = boss.Effects.Hit(damage, boss.Level), Secondary = true, AreaAtSelf = true };
        var marks = _warcryMarks.GetOrCreateValue(instance);
        foreach (uint id in breach.Monsters.Concat(player.Area.Monsters.Where(pair => pair.Value.SummonerId == bossId).Select(pair => pair.Key)).Distinct())
        {
            if (!player.Area.Monsters.TryGetValue(id, out var target) || target.Dead || target.Life == 0
                || target.Rarity == MonsterRarity.Unique || !target.Hostile) continue;
            var at = target.Walk.Position(now);
            if (double.Hypot(at.X - center.X, at.Y - center.Y) <= WarcryMarkRadius * boss.Effects.AreaScaleFactor)
                marks[id] = new(target, attack, WarcryExplosionRadius * boss.Effects.AreaScaleFactor);
        }
    }

    internal bool TryMarkWildBossKilled(InstanceState instance, uint objectId)
    {
        if (!WildStates.TryGetValue(instance, out var wild) || wild.Retired) return false;
        if (!wild.BossStates.IsEmpty)
            wild.BossStates.TryUpdate(objectId, 1, 0);
        return true;
    }

    internal void MarkWildBossKilled(InstanceState instance, uint objectId)
    {
        if (TryMarkWildBossKilled(instance, objectId)) return;
        if (WildOf(instance) is not { } wild || wild.Retired || wild.BossStates.IsEmpty) return;
        wild.BossStates.TryUpdate(objectId, 1, 0);
    }

    public async Task OnMonsterKilled(MonsterKill kill)
    {
        var killer = kill.Player;
        if (killer.Instance is not { } instance) return;
        if (kill.Monster.VarietyId == WildBossId)
            MarkWildBossKilled(instance, kill.Monster.ObjectId);
        if (!_warcryMarks.TryGetValue(instance, out var marks)
            || !marks.TryRemove(kill.Monster.ObjectId, out var mark)) return;
        var at = (kill.Monster.X, kill.Monster.Y);
        await BreachHive.ShowArt(killer, at,
            "Metadata/Effects/Spells/monsters_effects/Breach/WildBreachBoss/ao/warcry_explosion.ao", 0.5);
        await Task.WhenAll(Members(killer).Select(member => ArenaHazards.Hit(member, kill.Monster.ObjectId, mark.Target, mark.Attack,
            p => double.Hypot(p.X - at.X, p.Y - at.Y) <= mark.Radius,
            () => ReferenceEquals(member.Instance, instance), actorSource: false)));
    }

    // ---- world.db drop_boss_items integration (Vruun, It That Was Tul, It That Was Esh) ------------------------------

    sealed record BossRewardTable(DropDataProvider.Snapshot Source, Dictionary<string, ((string Item, double Weight)[] Uniques, (string Item, string Kind, double Chance)[] Others)> ByBoss);
    static BossRewardTable? _rewards;
    static readonly string[] TrackedBossIds = [WildBossId, FallenKnightId, HandMageId];

    static BossRewardTable Rewards(DropDataProvider.Snapshot snapshot)
    {
        if (Volatile.Read(ref _rewards) is { } cached && ReferenceEquals(cached.Source, snapshot)) return cached;
        var map = new Dictionary<string, ((string, double)[], (string, string, double)[])>(StringComparer.Ordinal);
        foreach (string bossId in TrackedBossIds)
        {
            if (snapshot.Bosses.TryGetValue(bossId, out var row) && !row.Enabled) continue;
            var uniques = new List<(string, double)>();
            var others = new List<(string, string, double)>();
            foreach (var item in snapshot.BossItems.Values)
            {
                if (item.BossId != bossId || (item.OverrideChance ?? item.Chance) is not double chance || chance <= 0) continue;
                if (item.ItemKind == "unique") uniques.Add((item.ItemId, chance));
                else others.Add((item.ItemId, item.ItemKind, Math.Min(1.0, chance)));
            }
            if (uniques.Count > 0 || others.Count > 0)
                map[bossId] = ([.. uniques], [.. others]);
        }
        var built = new BossRewardTable(snapshot, map);
        Volatile.Write(ref _rewards, built);
        return built;
    }

    /// <summary>Aligns with <c>world.db</c> <c>drop_boss_items</c> for Vruun, It That Was Tul, and It That Was Esh:
    /// <list type="bullet">
    /// <item>Vruun (<c>WildBreachBoss</c>): lets <c>ItemDrops.BossDrops</c> roll his guaranteed Breach Ring (<c>RingB1..5</c>),
    /// Hivebrain Gland, and gems, and upgrades any dropped Breach Ring base to Rare via <c>drop.AddTransform</c>.</item>
    /// <item>Tul &amp; Esh (<c>FallenKnight</c> / <c>HandMage</c>): cancels generic + <c>EncounterJewels</c> drops on both
    /// kills so neither twin double-drops, and rolls <c>drop_boss_items</c> once when the second twin falls.</item>
    /// </list>
    /// </summary>
    public void OnDrops(DropRoll drop)
    {
        string bossId = drop.Monster.VarietyId;
        if (bossId == WildBossId)
        {
            var rolls = RollsFor(drop.Player);
            var rng = AreaRng(drop.Player);
            drop.AddTransform(list =>
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var d = list[i];
                    if (d.Type.Id.StartsWith("Metadata/Items/Rings/RingB", StringComparison.Ordinal)
                        && d.Item.Rarity == ItemRarity.Normal)
                    {
                        var rare = rolls.Roll(d.Item, ItemRarity.Rare, rng);
                        list[i] = new ItemDrops.Drop(rare, d.Type);
                    }
                }
            });
            return;
        }
        if (bossId is not (FallenKnightId or HandMageId)) return;

        // Dual-boss encounter: always suppress generic/EncounterJewels drops on both kills to prevent double-dropping.
        drop.Cancel = true;

        // Roll the shared pinnacle boss table once, on the final twin's death (when the other twin is already dead).
        if (drop.Player.Instance is { } instance && PinnacleOf(instance) is { } state)
        {
            uint otherId = drop.Monster.ObjectId == state.TulId ? state.EshId : state.TulId;
            bool otherStillAlive = otherId != 0
                && drop.Player.Area.Monsters.TryGetValue(otherId, out var other)
                && !other.Dead && other.Life > 0;
            if (otherStillAlive) return;
            if (Interlocked.Exchange(ref state.LootRolled, 1) != 0) return;
        }

        var table = Rewards(DropDataProvider.Default.Current);
        if (!table.ByBoss.TryGetValue(bossId, out var entry)) return;
        var bossRng = AreaRng(drop.Player);

        double total = 0;
        foreach (var (_, w) in entry.Uniques) total += w;
        if (total > 0)
        {
            double pick = bossRng.NextDouble() * total;
            string chosen = entry.Uniques[^1].Item;
            foreach (var (item, w) in entry.Uniques)
            {
                if (pick < w) { chosen = item; break; }
                pick -= w;
            }
            drop.Items.Add(chosen);
        }
        // It That Was Esh drops a guaranteed Foulborn Breach unique (poewiki "Foulborn unique item"). The twins share this
        // one roll, so it drops once, beside their own unique (none of the Breachlord uniques has a Foulborn version).
        if (BreachGenesisTree.FoulbornBreachUnique(drop.Player, drop.Monster.Level, bossRng) is { } foulbornUnique)
            drop.Made.Add(foulbornUnique);
        foreach (var (item, kind, chance) in entry.Others)
        {
            if (bossRng.NextDouble() >= chance) continue;
            if (kind == "currency") drop.Stacks.Add((item, 1));
            else drop.Items.Add(item);
        }
        Console.WriteLine($"[breach] Pinnacle boss final victory ({bossId}) drops: {string.Join(", ", drop.Items.Concat(drop.Stacks.Select(s => s.Item)))}");
    }
}
