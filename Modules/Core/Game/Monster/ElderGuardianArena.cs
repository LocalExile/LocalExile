using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

/// <summary>
/// An Elder Guardian's own area (<c>MapWorldsElder_*</c>, ElderBossArenas): three platforms, the dgr's arena_1_1,
/// arena_2_1 and arena_3_1, each a room <c>Arena_k_1.arm</c> with a <c>BossPlacementMarker</c> doodad (where the
/// guardian stands) and a <c>telepad</c> point (where the player lands). The Elder stages every step with the client's
/// own scene objects (MiscObjects 927-929, his model TheElder.ao, each playing its clip from its create):
/// <list type="bullet">
/// <item>entry: the guardian waits in its cocoon (ElderGuardians.ot create state 1: guardian_emerge.ao attached, its
/// emerge clip paused); <c>ElderCreateGuardian</c> comes through his portal and strikes it with tentacles (create_guardian
/// 8.833 s, createguardian.ao reaches it at 5.16 s); the cocoon goes in a burst and the guardian stands in its place,
/// then fights;</item>
/// <item>at 66 % and 33 %: the guardian kneels (its environment_change clip), <c>ElderMoveGuardian</c> comes out, strikes it
/// (palms at 3.87 s; the guardian is hidden from the world, moved to the next platform and shown again), roars, and his
/// own event fades the screen at 4.6 s (FadeToBlack 300/300/300): the players land on the next telepad;</item>
/// <item>death: <c>ElderKillGuardian</c> drains the falling guardian (destroy_guardian 9.166 s) and goes back through
/// his portal; the loot falls at the kill, as in the game.</item>
/// </list>
/// The thresholds are not in the client's data (the guardian's .ais is server side) nor readable online here (poewiki
/// and fandom refuse automated reads): 66 % and 33 %, one third of the life per platform.
/// </summary>
public static partial class Game
{
    const string ElderBossMarker = "Metadata/Monsters/AtlasBosses/TheElder/ArenaObjects/BossPlacementMarker";
    const string ElderCreateType = "Metadata/Monsters/ElderBosses/ElderCreateGuardian";
    const string ElderMoveType = "Metadata/Monsters/ElderBosses/ElderMoveGuardian";
    const string ElderKillType = "Metadata/Monsters/ElderBosses/ElderKillGuardian";
    const string ElderArenaPlatformKey = "ElderGuardianArena.Platform";
    // ElderGuardian1..4_ in ElderGuardians order: the Enslaver, the Eradicator, the Constrictor, the Purifier.
    static readonly int[] ElderGuardianRows = [6365, 6368, 6371, 6375];
    // Phase 0 is the entry (the cocoon, held at full life); the platform changes follow.
    static readonly int[] ElderGuardianThresholds = [100, 66, 33];
    // ElderGuardian rig (Art/Models/MONSTERS/ElderGuardian/rig.amd, shared by the four): environment_change clip indices
    // per guardian from the rig's clip names: obsidianenvironment_change=69, lightning_environment_change=53,
    // chaos_environment_change=17, holy_environment_change=31. (ElderGuardian1..4.ot create_state_1 names the emerge
    // clips emerge_01 / lightning_emerge_01 / chaos_emerge_01 / holy_emerge_01.)
    static readonly uint[] ElderGuardianKneelClips = [69, 53, 17, 31];
    // The guardian's cocoon burst: Eradicator's .ot preloads its own lightning teleport burst; the other three share
    // ElderGuardians.ot's guardian_emerge effect (attached for create state 1 and played on transition 2).
    const string GuardianLightningAppearArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/ElderGuardian/LightningGuardian/Teleport_skill/explo_small.ao";
    const string GuardianEmergeArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/create_guardian/guardian_emerge.ao";
    // The Elder's tentacle portal: destroyguardian.ao attaches destroy_guardian/portal.ao; createguardian.ao attaches
    // create_guardian/portal.ao. The death scene adds the destroy variant beside ElderKillGuardian.
    const string ElderPortalArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/destroy_guardian/portal.ao";
    // TheElder rig (Art/Models/MONSTERS/Elder/rig.amd): create_guardian 8.833 s, environment_change 5.833 s (palm
    // particles 3.87 s, Attack cry 4.33 s, fade 4.6 s), destroy_guardian 9.166 s.
    // The tentacles reach the cocoon at the effect's ping (createguardian.ao ping_midline 5.16 s; its first particles,
    // at 4.33 s, come too early).
    const double ElderCreateSeconds = 8.833, ElderCreateHitSeconds = 5.16;
    // After the cocoon breaks, the guardian stands at once (its emerge clip made it show late) and fights shortly after.
    const double GuardianStandSeconds = 1.5;
    const double ElderMoveSeconds = 5.833, ElderMoveStrikeSeconds = 3.87, ElderMoveFadeSeconds = 4.6;
    const double ElderKillSeconds = 9.166;
    // ElderGuardian rig: every death clip is 6.166 s and ends with the body curled up in the air; the corpse then goes.
    const double GuardianDeathSeconds = 6.166;
    static readonly Regex ElderArenaRoom = new(@"arena_(\d)_\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Monsters.SpawnPackMonster: a guardian in its own arena is created in its cocoon (state 1).</summary>
    internal static byte ElderGuardianStartState(Player player, MonsterCatalog.Variety variety, byte otherwise) =>
        Array.IndexOf(ElderGuardianRows, variety.Row) >= 0
        && !(player.Instance is { } instance && ElderArenaRuns.TryGetValue(instance, out var run) && run.Freed)
        && player.Layout?.Id?.StartsWith("MapWorldsElder_", StringComparison.Ordinal) == true ? (byte)1 : otherwise;

    /// <summary>Called as a guardian enters the arena's monster roster: give it its phase gate and hold its AI until the
    /// cocoon/phase scene releases it (the client shows a cocoon or kneeling guardian meanwhile).</summary>
    internal static void ElderGuardianSpawned(Player player, uint id, SpawnedMonster monster)
    {
        if (!player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal)) return;
        if (monster.Variety is not { } variety || Array.IndexOf(ElderGuardianRows, variety.Row) < 0) return;
        monster.LifePhases ??= new LifePhaseGate(ElderGuardianThresholds);
        HoldElderGuardian(monster);
    }

    sealed class ElderArenaRun
    {
        public uint GuardianId;
        public bool Busy;
        public bool Dying;
        // Index 0 is the first platform; null when the room was not found.
        public (int X, int Y)?[] Boss = new (int, int)?[3];
        public (int X, int Y)?[] Landing = new (int, int)?[3];
        public bool Mapped;
        public bool CorpseGone;
        // The cocoon is broken: a guardian made now stands (ElderGuardianStartState).
        public bool Freed;
        public int Platform;
        public bool PlatformLoaded;
        public long RetryTick;
        public bool ReturnChecked;
        public bool Moving;
        public int MovingTo;
        public (int X, int Y)? MoveFrom;
        public GameArea? Area;
        public readonly HashSet<uint> Objects = [];
    }

    static readonly RuleTable<InstanceState, ElderArenaRun> ElderArenaRuns = new();

    static ElderArenaRun ElderArenaRunOf(InstanceState instance)
    {
        var run = ElderArenaRuns.GetOrCreateValue(instance);
        lock (run)
        {
            if (!run.PlatformLoaded)
            {
                run.PlatformLoaded = true;
                if (instance.ContentState.TryGetValue(ElderArenaPlatformKey, out var text)
                    && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int platform)
                    && platform is >= 0 and <= 2)
                    run.Platform = platform;
            }
        }
        return run;
    }

    static void SaveArenaPlatform(InstanceState instance, int platform)
    {
        platform = Math.Clamp(platform, 0, 2);
        instance.ContentState[ElderArenaPlatformKey] = platform.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>GameEvents.AreaTick: a guardian's arena area (MapWorldsElder_*) runs the platform phases.</summary>
    internal static Func<Player, double, Task>? ElderArenaTick(Player player) =>
        !elderMapsUnloading && player.Instance is not null
        && player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal)
            ? (p, _) => TickElderArena(p) : null;

    static Task TickElderArena(Player player)
    {
        if (elderMapsUnloading || player.Instance is not { } instance) return Task.CompletedTask;
        var driver = ElderLivePlayer(instance, player);
        if (driver is null) return Task.CompletedTask;
        var run = ElderArenaRunOf(instance);
        lock (run)
        {
            if (run.Busy || Environment.TickCount64 < run.RetryTick) return Task.CompletedTask;
            if (run.Area is null) run.Area = driver.Area;
        }
        if (!run.Mapped) MapElderArena(driver, run);
        if (!run.ReturnChecked)
        {
            run.ReturnChecked = true;
            _ = EnsureCustomReturnPortal(driver, listExisting: false);
        }
        SpawnedMonster? guardian = null;
        lock (run)
        {
            if (run.GuardianId != 0) driver.Area.Monsters.TryGetValue(run.GuardianId, out guardian);
        }
        if (guardian is not null && (guardian.Dead || guardian.Life == 0))
        {
            if (!run.CorpseGone && !run.Dying)
            {
                lock (run)
                {
                    run.Dying = true;
                    run.Busy = true;
                }
                _ = ElderKillsGuardian(instance, run, driver, run.GuardianId, guardian);
            }
            return Task.CompletedTask;
        }
        if (guardian is null)
        {
            // After a reload the tracked id is gone: adopt a fallen guardian for the death scene, else an alive one.
            if (!run.CorpseGone)
                foreach (var (id, m) in driver.Area.Monsters)
                    if ((m.Dead || m.Life == 0) && m.Variety is { } deadVariety
                        && Array.IndexOf(ElderGuardianRows, deadVariety.Row) >= 0)
                    {
                        lock (run) run.GuardianId = id;
                        if (!run.Dying)
                        {
                            lock (run)
                            {
                                run.Dying = true;
                                run.Busy = true;
                            }
                            _ = ElderKillsGuardian(instance, run, driver, id, m);
                        }
                        return Task.CompletedTask;
                    }
            foreach (var (id, m) in driver.Area.Monsters)
                if (!m.Dead && m.Life > 0 && m.Variety is { } variety && Array.IndexOf(ElderGuardianRows, variety.Row) >= 0)
                {
                    lock (run) run.GuardianId = id;
                    guardian = m;
                    break;
                }
        }
        if (guardian is null || guardian.Dead || guardian.Life == 0) return Task.CompletedTask;
        var gate = guardian.LifePhases;
        if (gate is null)
        {
            gate = new LifePhaseGate(ElderGuardianThresholds);
            guardian.LifePhases = gate;
            Console.WriteLine($"[elder-arena] {driver.Layout.Id}: guardian 0x{run.GuardianId:x} {guardian.Variety!.Id}, platforms " +
                string.Join(", ", Enumerable.Range(0, 3).Select(i => $"{i + 1}: boss {run.Boss[i]?.ToString() ?? "?"} landing {run.Landing[i]?.ToString() ?? "?"}")));
        }
        // A gate left Active without a running scene (old module, exception) is recovered rather than freezing the boss.
        if (gate.Active && !run.Busy) gate.Cancel();
        if (!gate.Begin(guardian.Life, guardian.MaxLife)) return Task.CompletedTask;
        lock (run) run.Busy = true;
        HoldElderGuardian(guardian);
        if (gate.Completed == 0)
            _ = ElderCreatesGuardian(instance, run, driver, run.GuardianId, guardian, gate);
        else
            _ = ElderMovesGuardian(instance, run, driver, run.GuardianId, guardian, gate, gate.Completed);
        return Task.CompletedTask;
    }

    /// <summary>The three platforms of the arena's level: the rooms named arena_k_1 (tag or file), their boss marker
    /// (BossPlacementMarker*, else the mapboss point) and their telepad.</summary>
    static void MapElderArena(Player player, ElderArenaRun run)
    {
        run.Mapped = true;
        if (player.Layout.Level?.Records is not { } records)
        {
            Console.WriteLine($"[elder-arena] {player.Layout.Id}: no generated level records, platform moves stay on the current platform");
            return;
        }
        // A league layout can place a second copy of the three arena rooms (Allflame doubles the map width). Both
        // copies carry the same arena_k_1 name, so assigning Boss[i]/Landing[i] in the loop used to leave the last
        // copy: on entry the player stood on the left telepad while the cocoon was moved to the right copy. Group
        // the candidates by their generated record, anchor the first platform at the copy beside the entering
        // player, and take the other platforms from that same set.
        var choices = new List<((int X, int Y)? Boss, (int X, int Y)? Landing, int Record)>[3];
        for (int i = 0; i < choices.Length; i++) choices[i] = [];
        for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            foreach (var room in records[recordIndex].Rooms)
            {
                var match = ElderArenaRoom.Match(room.Room.Tag ?? "");
                if (!match.Success) match = ElderArenaRoom.Match(room.Room.Path);
                if (!match.Success || !int.TryParse(match.Groups[1].Value, out int k) || k is < 1 or > 3) continue;
                int i = k - 1;
                (int X, int Y)? boss = null, landing = null;
                foreach (var d in room.Room.Doodads)
                    if (d.Type.StartsWith(ElderBossMarker, StringComparison.Ordinal))
                    {
                        var (x, y, _) = AreaObjects.Place(room, d.X, d.Y, d.Angle);
                        boss = (x, y);
                    }
                foreach (var p in room.Room.Points)
                {
                    if (p.Name == "telepad" && landing is null)
                    {
                        var (x, y, _) = AreaObjects.Place(room, p.X, p.Y, p.Angle);
                        landing = (x, y);
                    }
                    else if (p.Name == "mapboss" && boss is null)
                    {
                        var (x, y, _) = AreaObjects.Place(room, p.X, p.Y, p.Angle);
                        boss = (x, y);
                    }
                }
                if (boss is not null || landing is not null) choices[i].Add((boss, landing, recordIndex));
            }
        long Distance((int X, int Y)? a, (int X, int Y)? b)
        {
            if (a is not { } p || b is not { } q) return long.MaxValue;
            long dx = p.X - q.X, dy = p.Y - q.Y;
            return dx * dx + dy * dy;
        }
        int anchorRecord = -1;
        var position = player.Walk.Position(AreaTime(player));
        if (choices[0].Count > 0)
        {
            var anchor = choices[0].OrderBy(c => Math.Min(Distance(c.Landing, position), Distance(c.Boss, position))).First();
            anchorRecord = anchor.Record;
            run.Boss[0] = anchor.Boss;
            run.Landing[0] = anchor.Landing;
        }
        for (int i = anchorRecord >= 0 ? 1 : 0; i < choices.Length; i++)
        {
            if (choices[i].Count == 0) continue;
            var same = choices[i].Where(c => c.Record == anchorRecord).ToList();
            var options = same.Count > 0 ? same : choices[i];
            var pick = options.Count > 1
                ? options.OrderBy(c => Math.Min(Distance(c.Landing, run.Landing[0]), Distance(c.Boss, run.Boss[0]))).First()
                : options[0];
            run.Boss[i] = pick.Boss;
            run.Landing[i] = pick.Landing;
        }
        if (run.Boss[0] is null && run.Landing[0] is null)
            Console.WriteLine($"[elder-arena] {player.Layout.Id}: no platform markers found");
        else
            Console.WriteLine($"[elder-arena] {player.Layout.Id}: platforms " + string.Join(", ",
                Enumerable.Range(0, 3).Select(i => $"{i + 1}: boss {run.Boss[i]?.ToString() ?? "?"} landing {run.Landing[i]?.ToString() ?? "?"}")));
    }

    /// <summary>One of the Elder's scene objects (ElderCreateGuardian, ElderMoveGuardian, ElderKillGuardian): ElderReach
    /// cells behind the guardian as seen from <paramref name="viewer"/>, facing it. It plays its clip from its create.</summary>
    static async Task<(Player? Player, uint Id, (int X, int Y) At)> ElderActor(InstanceState instance, ElderArenaRun run,
        Player player, string type, (int X, int Y) bossAt, (int X, int Y) viewer, string why)
    {
        if (QuestObjectTypes.Find(type) is not { } info)
        {
            Console.WriteLine($"[elder-arena] {player.Layout.Id}: {type} unknown, no Elder for {why}");
            return (player, 0, bossAt);
        }
        double dx = bossAt.X - viewer.X, dy = bossAt.Y - viewer.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) (dx, dy, length) = (0, 1, 1);
        var at = ElderSpot(player, (bossAt.X + (int)Math.Round(dx / length * ElderReach), bossAt.Y + (int)Math.Round(dy / length * ElderReach)));
        // Characters face -Y at rotation 0 (KingInMists.Facing).
        float facing = MathF.Atan2(bossAt.X - at.X, at.Y - bossAt.Y);
        uint id = instance.World.TakeObjectId();
        var states = ClientTables.TableOrNull("object_types")?.First("type", type) is { } typeRow
            ? ObjectTypes.StateMachine(typeRow, ObjectTypes.SharedStates()) : null;
        var obj = new QuestObject(at.X, at.Y, info.Components, Rotation: facing, TransitionState: 1)
        {
            Awake = true,
            StateMachine = states,
        };
        lock (run) run.Objects.Add(id);
        var sender = await ElderSendCreate(instance, player, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
            $"0x02bb create {type} 0x{id:x} at ({at.X}, {at.Y}) for {why}, guardian at ({bossAt.X}, {bossAt.Y})", wake: true);
        if (sender is null)
        {
            lock (run) run.Objects.Remove(id);
            return (null, 0, at);
        }
        return (sender, id, at);
    }

    static async Task<(Player? Player, uint Id)> ElderArenaEffect(InstanceState instance, ElderArenaRun run, Player player,
        (int X, int Y) at, string ao)
    {
        uint effect = instance.World.TakeObjectId();
        var obj = new EffectObject(at.X, at.Y, ao);
        lock (run) run.Objects.Add(effect);
        var sender = await ElderSendCreate(instance, player, effect,
            () => InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()),
            $"0x02bb effect {ao} 0x{effect:x} at ({at.X}, {at.Y})", wake: true);
        if (sender is null)
        {
            lock (run) run.Objects.Remove(effect);
            return (null, 0);
        }
        return (sender, effect);
    }

    static uint? GuardianKneelClip(SpawnedMonster guardian) =>
        guardian.Variety is { } v && Array.IndexOf(ElderGuardianRows, v.Row) is int i and >= 0 ? ElderGuardianKneelClips[i] : null;

    static string GuardianAppearArt(MonsterCatalog.Variety variety) =>
        variety.Row == 6368 ? GuardianLightningAppearArt : GuardianEmergeArt;

    static async Task RemoveElderActor(InstanceState instance, ElderArenaRun run, Player? preferred, uint id, double afterSeconds)
    {
        if (id == 0) return;
        try
        {
            var player = await ElderDelay(instance, preferred, afterSeconds);
            if (player is null) return;
            bool tracked;
            lock (run) tracked = run.Objects.Contains(id);
            if (!tracked) return;
            await ElderSendRemoval(instance, player, id);
            lock (run) run.Objects.Remove(id);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    static void CleanupElderArenaObjects(InstanceState instance, ElderArenaRun run, GameArea? area)
    {
        uint[] ids;
        lock (run)
        {
            ids = [.. run.Objects];
            run.Objects.Clear();
        }
        if (area is null) return;
        OnElderArea(area, a =>
        {
            foreach (uint id in ids) RemoveElderObject(a, id);
        });
    }

    /// <summary>Entry: the Elder frees the guardian from its cocoon, then leaves; the fight starts when it stands.</summary>
    static async Task ElderCreatesGuardian(InstanceState instance, ElderArenaRun run, Player initial,
        uint guardianId, SpawnedMonster guardian, LifePhaseGate gate)
    {
        string tag = $"[elder-arena] {initial.Layout.Id}";
        Player? player = initial;
        var activeGate = gate;
        SpawnedMonster cocoon = guardian;
        bool freed = false;
        bool completed = false;
        try
        {
            lock (run) run.Area ??= player.Area;
            // The cocoon hangs over the platform's marker (the population may have set it on the mapboss point).
            double now = AreaTime(player);
            var bossAt = run.Boss[0] is { } marker ? ElderSpot(player, marker) : cocoon.Walk.Position(now);
            if (run.Boss[0] is not null)
            {
                cocoon.Walk.Teleport(bossAt.X, bossAt.Y, now);
                player = await ElderSendRecord(instance, player, guardianId,
                    InstanceProtocol.Teleport(guardianId, bossAt.X, bossAt.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    $"0x01b7 cocoon 0x{guardianId:x} to the first marker ({bossAt.X}, {bossAt.Y})");
                if (player is null) return;
            }
            // The client builds the area first: the scene starts once the player stands in it.
            player = await ElderDelay(instance, player, 1.0);
            if (player is null) return;
            var viewer = run.Landing[0] ?? player.Walk.Position(AreaTime(player));
            var (afterActor, elder, _) = await ElderActor(instance, run, player, ElderCreateType, bossAt, viewer, "the guardian's creation");
            player = afterActor;
            if (player is null) return;
            // create_guardian ends with him gone through his portal.
            _ = RemoveElderActor(instance, run, player, elder, ElderCreateSeconds + 0.3);
            player = await ElderDelay(instance, player, ElderCreateHitSeconds);
            if (player is null) return;
            var (afterFree, freshGate, made) = await FreeGuardian(instance, run, player, guardianId, cocoon, bossAt, viewer);
            player = afterFree;
            freed = made;
            activeGate = freshGate ?? activeGate;
            if (!freed) return;
            if (player is not null) player = await ElderDelay(instance, player, GuardianStandSeconds);
            completed = player is not null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{tag}: Elder creation stopped: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            GameArea? area = run.Area;
            uint currentId;
            lock (run) currentId = run.GuardianId;
            SpawnedMonster? current = null;
            area?.Monsters.TryGetValue(currentId, out current);
            if (freed)
            {
                // The fresh guardian is already standing: release it and open the first platform's interval even if the
                // driver left during the stand wait.
                current ??= run.Area?.Monsters.Values.FirstOrDefault(m => m.Variety is { } v
                    && Array.IndexOf(ElderGuardianRows, v.Row) >= 0 && !m.Dead);
                if (current is not null) ReleaseElderGuardianHold(current, player);
                lock (run)
                {
                    if (activeGate is not null) activeGate.Finish();
                    run.Busy = false;
                }
                if (!completed && area is not null) CleanupElderArenaObjects(instance, run, area);
            }
            else
            {
                lock (run)
                {
                    activeGate?.Cancel();
                    run.Freed = false;
                    run.Busy = false;
                    run.RetryTick = Environment.TickCount64 + 1500;
                }
                if (area is not null) CleanupElderArenaObjects(instance, run, area);
            }
        }
    }

    /// <summary>The tentacles strike: the cocoon goes in a burst and the guardian stands in its place. The client keeps
    /// the cocoon (guardian_emerge.ao, attached at create state 1) on the creature, so a fresh creature is made standing
    /// (run.Freed), held until the stand delay ends; returns its gate and whether the fresh guardian exists.</summary>
    static async Task<(Player? Player, LifePhaseGate? Gate, bool Fresh)> FreeGuardian(InstanceState instance, ElderArenaRun run,
        Player initial, uint cocoonId, SpawnedMonster cocoon, (int X, int Y) at, (int X, int Y) viewer)
    {
        string tag = $"[elder-arena] {initial.Layout.Id}";
        Player? player = initial;
        if (cocoon.Variety is not { } variety) return (player, null, false);
        float facing = MathF.Atan2(viewer.X - at.X, at.Y - viewer.Y);
        lock (run) run.Freed = true;
        var gate = new LifePhaseGate(ElderGuardianThresholds);
        uint fresh = 0;
        for (int attempt = 0; attempt < 2 && fresh == 0; attempt++)
        {
            player = ElderLivePlayer(instance, player);
            if (player is null) break;
            fresh = await SpawnMonster(player, variety, cocoon.Level, cocoon.Rarity, at.X, at.Y, rotation: facing,
                owned: (_, m) =>
                {
                    m.LifePhases = gate;
                    gate.Begin(m.MaxLife, m.MaxLife);
                    HoldElderGuardian(m);
                });
        }
        GameArea? area = run.Area ?? player?.Area;
        SpawnedMonster? guardian = null;
        if (fresh == 0 || area is null || !area.Monsters.TryGetValue(fresh, out guardian))
        {
            lock (run) run.Freed = false;
            // Keep the cocoon: the next tick retries the creation scene rather than leaving a stale id behind.
            Console.WriteLine($"{tag}: the guardian could not be made anew");
            return (ElderLivePlayer(instance, player), null, false);
        }
        lock (run) run.GuardianId = fresh;
        // Burst, then cocoon gone; the fresh guardian is already held and invulnerable behind the burst.
        if (player is not null)
        {
            var (afterBurst, burst) = await ElderArenaEffect(instance, run, player, at, GuardianAppearArt(variety));
            player = afterBurst;
            if (player is not null && burst != 0) _ = RemoveElderActor(instance, run, player, burst, 3);
        }
        player = await ElderRetire(instance, area, player, cocoonId);
        Console.WriteLine($"{tag}: the Elder breaks the cocoon 0x{cocoonId:x}: guardian 0x{fresh:x} at ({at.X}, {at.Y})");
        return (player, gate, true);
    }

    /// <summary>66 % and 33 %: the guardian kneels, the Elder strikes it to the next platform and roars the players
    /// after it.</summary>
    static async Task ElderMovesGuardian(InstanceState instance, ElderArenaRun run, Player initial,
        uint guardianId, SpawnedMonster guardian, LifePhaseGate gate, int next)
    {
        string tag = $"[elder-arena] {initial.Layout.Id}";
        Player? player = initial;
        lock (run) run.Area ??= player.Area;
        bool hidden = false, moved = false, completed = false;
        int previousPlatform;
        lock (run) previousPlatform = run.Platform;
        try
        {
            if (run.Boss[next] is not { } bossTo || run.Landing[next] is not { } landing)
            {
                Console.WriteLine($"{tag}: platform {next + 1} marker not found; staying on the current platform");
                // Keep the fight on the current platform rather than getting stuck invulnerable; consume the phase.
                completed = true;
                return;
            }
            double now = AreaTime(player);
            var bossAt = guardian.Walk.Position(now);
            lock (run)
            {
                run.Moving = true;
                run.MovingTo = next;
                run.MoveFrom = bossAt;
            }
            Console.WriteLine($"{tag}: guardian at {guardian.Life}/{guardian.MaxLife}, the Elder takes it to platform {next + 1}");
            if (GuardianKneelClip(guardian) is { } kneel)
            {
                player = await ElderSendRecord(instance, player, guardianId,
                    InstanceProtocol.AnimationUpdate(guardianId, 0, kneel, 1f),
                    $"0x01b2 guardian 0x{guardianId:x} kneels");
                if (player is null) return;
            }
            var (afterActor, elder, _) = await ElderActor(instance, run, player, ElderMoveType, bossAt,
                player.Walk.Position(now), $"platform {next + 1}");
            player = afterActor;
            if (player is null) return;
            _ = RemoveElderActor(instance, run, player, elder, ElderMoveSeconds + 0.3);
            double start = AreaTime(player);

            // His palms strike: the guardian goes to the next marker, hidden from clients for the crossing.
            player = await ElderDelay(instance, player, ElderMoveStrikeSeconds);
            if (player is null) return;
            var sender = ElderLivePlayer(instance, player);
            if (sender is null) return;
            await SetWorldHidden(sender, guardianId, guardian, true);
            hidden = true;
            player = ElderLivePlayer(instance, sender);
            var to = ElderSpot(player ?? sender, bossTo);
            double teleportAt = player is not null ? AreaTime(player) : AreaTime(sender);
            guardian.Walk.Teleport(to.X, to.Y, teleportAt);
            moved = true;
            lock (run)
            {
                run.Platform = next;
                SaveArenaPlatform(instance, next);
            }

            // His roar: environment_change's own fade (4.6 s) covers the player's move.
            if (player is not null)
            {
                double wait = ElderMoveFadeSeconds - (AreaTime(player) - start);
                if (wait > 0) player = await ElderDelay(instance, player, wait);
            }
            var mover = player ?? ElderLivePlayer(instance, null);
            if (mover is not null)
            {
                var land = ElderSpot(mover, landing);
                var targets = instance.PlayersExcept(0)
                    .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance)).ToList();
                if (!targets.Contains(mover) && !mover.Closed && !mover.LeavingArea) targets.Add(mover);
                foreach (var other in targets)
                {
                    if (ReferenceEquals(other, mover)) continue;
                    var otherLand = ElderSpot(other, (land.X + 4, land.Y + 4));
                    _ = AreaFrames.Start(() => FadeTeleportPlayer(other, otherLand, $"the Elder's roar to platform {next + 1}",
                        () => !other.Closed && !other.LeavingArea && ReferenceEquals(other.Instance, instance)));
                }
                await FadeTeleportPlayer(mover, land, $"the Elder's roar to platform {next + 1}",
                    () => !mover.Closed && !mover.LeavingArea && ReferenceEquals(mover.Instance, instance));
                Console.WriteLine($"{tag}: platform {next + 1}: guardian at ({to.X}, {to.Y}), player landed at ({land.X}, {land.Y})");
            }
            completed = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{tag}: Elder platform change stopped: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            uint currentId = guardianId;
            SpawnedMonster current = guardian;
            if (!completed && moved && !guardian.Dead && guardian.Life > 0 && run.MoveFrom is { } from)
            {
                double back = player is not null ? AreaTime(player) : 0;
                guardian.Walk.Teleport(from.X, from.Y, back);
                lock (run)
                {
                    run.Platform = previousPlatform;
                    SaveArenaPlatform(instance, previousPlatform);
                }
            }
            if (hidden)
            {
                try
                {
                    var viewer = ElderLivePlayer(instance, player);
                    if (viewer is not null) await SetWorldHidden(viewer, currentId, current, false);
                    else SetWorldHiddenField(current, false);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
            lock (run)
            {
                if (completed) gate?.Finish();
                else gate?.Cancel();
                run.Moving = false;
                run.MoveFrom = null;
                run.Busy = false;
                if (!completed) run.RetryTick = Environment.TickCount64 + 1500;
            }
            var live = ElderLivePlayer(instance, player);
            if (current is { Dead: false } && current.Life > 0) ReleaseElderGuardianHold(current, live);
            if (!completed) CleanupElderArenaObjects(instance, run, run.Area);
        }
    }

    /// <summary>Death: the loot has fallen with the kill; the Elder drains the dying guardian and leaves, and the corpse
    /// goes once its death clip has played out.</summary>
    static async Task ElderKillsGuardian(InstanceState instance, ElderArenaRun run, Player initial, uint id, SpawnedMonster guardian)
    {
        string tag = $"[elder-arena] {initial.Layout.Id}";
        Player? player = initial;
        bool done = false;
        try
        {
            lock (run) run.Area ??= player.Area;
            player = ElderLivePlayer(instance, player);
            if (player is null) return;
            double now = AreaTime(player);
            var at = guardian.Walk.Position(now);
            var (afterActor, elder, elderAt) = await ElderActor(instance, run, player, ElderKillType, at,
                player.Walk.Position(now), "the guardian's death");
            player = afterActor;
            if (player is null) return;
            _ = RemoveElderActor(instance, run, player, elder, ElderKillSeconds + 0.3);
            // He comes and goes through his tentacle portal (its own once clip opens and closes it).
            if (elder != 0)
            {
                var (afterPortal, portal) = await ElderArenaEffect(instance, run, player, elderAt, ElderPortalArt);
                player = afterPortal;
                if (player is null) return;
                _ = RemoveElderActor(instance, run, player, portal, ElderKillSeconds + 1.0);
            }
            player = await ElderDelay(instance, player, GuardianDeathSeconds);
            if (player is null)
            {
                // No client remains: retire the corpse directly so the arena is clean when someone returns.
                if (run.Area is { } area && area.Monsters.ContainsKey(id))
                    await ElderRetire(instance, area, null, id);
                if (run.Area is { } emptyArea) CleanupElderArenaObjects(instance, run, emptyArea);
                done = true;
                return;
            }
            if (run.Area is { } currentArea && currentArea.Monsters.ContainsKey(id))
            {
                await ElderRetire(instance, currentArea, player, id);
                Console.WriteLine($"{tag}: guardian 0x{id:x} drained, corpse gone");
            }
            done = true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{tag}: Elder death scene stopped: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            lock (run)
            {
                if (done) run.CorpseGone = true;
                run.Dying = false;
                run.Busy = false;
                if (!done) run.RetryTick = Environment.TickCount64 + 1500;
            }
            if (!done) CleanupElderArenaObjects(instance, run, run.Area);
        }
    }

    /// <summary>GameEvents.PlayerEntered: a late joiner, party-travel entrant or returning player lands on the platform
    /// the fight is on, not platform 1.</summary>
    internal static Task ElderArenaEntered(Player player)
    {
        if (elderMapsUnloading || player.Instance is not { } instance
            || !player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal)) return Task.CompletedTask;
        var run = ElderArenaRunOf(instance);
        lock (run)
        {
            if (!run.Mapped) MapElderArena(player, run);
            if (run.Area is null) run.Area = player.Area;
        }
        int platform;
        (int X, int Y)? landing;
        lock (run)
        {
            platform = run.Platform;
            landing = platform is >= 0 and <= 2 ? run.Landing[platform] : null;
        }
        if (platform > 0 && landing is { } land)
        {
            var to = ElderSpot(player, land);
            _ = AreaFrames.Start(async () =>
            {
                try
                {
                    if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                        || !ReferenceEquals(player.Instance, instance)) return;
                    await FadeTeleportPlayer(player, to, "the Elder's arena platform",
                        () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
        return Task.CompletedTask;
    }

    /// <summary>GameEvents.Resurrected: a checkpoint revive in the arena is moved to the fight's current platform.</summary>
    internal static Task ElderArenaResurrected(Player player)
    {
        if (elderMapsUnloading || player.Instance is not { } instance
            || !player.Layout.Id.StartsWith("MapWorldsElder_", StringComparison.Ordinal)) return Task.CompletedTask;
        var run = ElderArenaRunOf(instance);
        lock (run)
        {
            if (!run.Mapped) MapElderArena(player, run);
            if (run.Area is null) run.Area = player.Area;
        }
        int platform;
        (int X, int Y)? landing;
        lock (run)
        {
            platform = run.Platform;
            landing = platform is >= 0 and <= 2 ? run.Landing[platform] : null;
        }
        if (platform > 0 && landing is { } land)
        {
            var to = ElderSpot(player, land);
            _ = AreaFrames.Start(async () =>
            {
                try
                {
                    if (player.Closed || player.LeavingArea || player.PendingTransfer is not null
                        || !ReferenceEquals(player.Instance, instance)) return;
                    await FadeTeleportPlayer(player, to, "the Elder's arena platform",
                        () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Instance, instance));
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
        return Task.CompletedTask;
    }

    /// <summary>Disposes the arena runs before the rule tables empty: removes scene actors/effects and the shared return
    /// portal, releases AI holds, clears active phase gates and restores hidden/rolled-back guardians so a reloaded
    /// module continues the fight cleanly.</summary>
    static void CleanupElderArenasOnUnload()
    {
        foreach (var (instance, run) in ElderArenaRuns.ToArray())
        {
            GameArea? area;
            bool moving, freed;
            (int X, int Y)? moveFrom;
            lock (run)
            {
                area = run.Area;
                moving = run.Moving;
                freed = run.Freed;
                moveFrom = run.MoveFrom;
            }
            if (area is null) continue;
            // Return portals and any other shared portals go with the old module; ContentState keeps the return origin.
            CleanupSharedCustomPortalsOnUnload(instance, area);
            CleanupElderArenaObjects(instance, run, area);
            Player? live = null;
            foreach (var peer in instance.PlayersExcept(0))
                if (!peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance))
                {
                    live = peer;
                    break;
                }
            foreach (var (id, guardian) in area.Monsters.ToArray())
            {
                if (guardian.Variety is not { } variety || Array.IndexOf(ElderGuardianRows, variety.Row) < 0) continue;
                var gate = guardian.LifePhases;
                if (gate is { Active: true })
                {
                    if (freed && gate.Completed == 0) gate.Finish();
                    else gate.Cancel();
                }
                if (moving && moveFrom is { } from && !guardian.Dead && guardian.Life > 0)
                {
                    double now = live is not null ? AreaTime(live) : 0;
                    guardian.Walk.Teleport(from.X, from.Y, now);
                    lock (run)
                    {
                        run.Platform = Math.Max(0, run.MovingTo - 1);
                        SaveArenaPlatform(instance, run.Platform);
                    }
                }
                if (guardian.WorldHidden)
                {
                    if (live is not null) _ = SetWorldHidden(live, id, guardian, false);
                    else SetWorldHiddenField(guardian, false);
                }
                ReleaseElderGuardianHold(guardian, live);
            }
            lock (run)
            {
                run.Busy = false;
                run.Moving = false;
                run.MoveFrom = null;
                run.Dying = false;
            }
        }
    }
}
