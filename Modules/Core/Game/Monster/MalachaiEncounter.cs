using System.Globalization;
using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Act 4 — The Harvest (<c>1_4_6_3</c>) and Core map (<c>MapWorldsCore</c> / <c>MapAtlasCore</c>) Malachai encounter controller:
/// <list type="bullet">
/// <item><b>Core Map Organ Unlock (<c>organ_1..3.arm</c> -&gt; <c>map_core_entrance.arm</c>)</b>: Spawns the three organ
/// guardians (<c>DoedreMapBoss</c>, <c>MaligaroMapBoss</c>, <c>ShavronneMapBoss</c>) in their organ rooms when present
/// and keeps <c>CoreTransition</c> (<c>MalachaiArenaName1</c>) locked until all present organ guardians are defeated
/// (or absent).</item>
/// <item><b>Phase 1 (<c>boss_1.arm</c> / <c>map_boss_1.arm</c>)</b>: In <c>1_4_6_3</c>, Malachai starts shielded
/// until allied Piety beams him. At 75% and 50% she turns hostile and his shield returns until she is cleansed.
/// The second cleanse opens the Black Core. In <c>MapWorldsCore</c>/<c>MapAtlasCore</c>,
/// <c>MapPietyMalachaiAlly</c> assists as a friendly ally with her beam without permanently shielding
/// <c>MalachaiMapBoss</c>; at 70% HP, <c>MalachaiMapBoss</c> retires, unlocks the <c>MalachaiArenaName2</c> transition
/// into <c>boss_2.arm</c>, and spawns <c>MalachaiMapBoss2</c> at <c>mapboss2</c>.</item>
/// <item><b>Phase 2 (Black Core, <c>boss_2.arm</c>)</b>: Hearts open at 70/40/20% in Act 4 and 75/50/25% in maps,
/// activating <c>BeastHeart1</c>, <c>BeastHeart2</c>, and <c>BeastHeart3</c> in order; destroying the active Heart
/// drops Malachai's invulnerability and advances the fight, alongside rune circle traps, tri-bomb telegraphs, Flayed
/// adds, and teleport slams. Survives portal re-entry by re-syncing <c>LifePhases</c> and uncompleted Hearts.</item>
/// </list>
/// </summary>
public static class MalachaiEncounter
{
    // The map's mapmalachai2.ot extends Monster, not the campaign's eight-state malachai2.ot.
    // Transitionable defaults to two states; sending 3+ indexes beyond the native event table.
    internal static byte Phase2VisualState(byte declaredStates, int phaseState) =>
        (byte)Math.Clamp(phaseState, 1, Math.Clamp((int)declaredStates, 2, 127));

    public const string Area = "1_4_6_3";
    public const string MapWorldsCore = "MapWorldsCore";
    public const string MapAtlasCore = "MapAtlasCore";
    public static readonly string[] Areas = [Area, MapWorldsCore, MapAtlasCore];

    public const string MalachaiP1 = "Metadata/Monsters/Malachai/MalachaiBoss";
    public const string MalachaiP2 = "Metadata/Monsters/Malachai/MalachaiBoss2";
    public const string MalachaiMapP1 = "Metadata/Monsters/Malachai/MalachaiMapBoss";
    public const string MalachaiMapP2 = "Metadata/Monsters/Malachai/MalachaiMapBoss2";

    public const string PietyCorrupted = "Metadata/Monsters/Axis/PietyMalachaiConverted";
    public const string PietyAlly = "Metadata/Monsters/Axis/PietyMalachaiAlly";
    public const string MapPietyAlly = "Metadata/Monsters/Axis/MapPietyMalachaiAlly";

    public const string DoedreOrgan = "Metadata/Monsters/Doedre/DoedreMapBoss";
    public const string MaligaroOrgan = "Metadata/Monsters/Maligaro/MaligaroMapBoss";
    public const string ShavronneOrgan = "Metadata/Monsters/Shavronne/ShavronneMapBoss";

    public const string CoreTransitionType = "Metadata/QuestObjects/Act4/CoreTransition";
    public const string CoreTransitionMapType = "Metadata/QuestObjects/Act4/CoreTransitionMap";
    public const string CoreMouthType = "Metadata/QuestObjects/Act4/CoreMouth";
    public const string MalachaiGroundHoleType = "Metadata/QuestObjects/Act4/MalachaiGroundHole";
    public const string MalachaiTriBombDaemonType = "Metadata/Monsters/Daemon/MalachaiTriBombDaemon";
    public const string MalachaiDeathPortalType = "Metadata/QuestObjects/Act4/MalachaiDeathPortal";
    public const string MalachaiDepthsReturnType = "Metadata/QuestObjects/Act4/MalachaiDepthsReturn";
    public const string DeathPortalReadyFlagName = "act4-malachai-death-portal-ready";
    public static readonly string DeathPortalReadyFlag = Quests.InstanceFlag(DeathPortalReadyFlagName);
    const string DeathPortalDeadlineKey = "act4-malachai-death-portal-deadline";
    public const double DeathPortalDelaySeconds = 18.0;

    public static readonly string[] BeastHearts =
    [
        "Metadata/Monsters/Malachai/BeastHeart1",
        "Metadata/Monsters/Malachai/BeastHeart2",
        "Metadata/Monsters/Malachai/BeastHeart3",
    ];
    public const string BloodWorm = "Metadata/Monsters/BloodWorm/BloodWorm";
    public const string FlayedMale = "Metadata/Monsters/Flayed/FlayedMale";
    public const string FlayedFemale = "Metadata/Monsters/Flayed/FlayedFemale";

    const ushort MalachaiInvulnBuff = 435; // malachai_invulnerable
    const ushort PietyAllyBeamBuff = 436;  // piety_ally_beam

    const string RuneTrapArt = "Metadata/Effects/Spells/monsters_effects/act4/Malachai/rune_circle/trap.ao";
    const string RuneExplosionArt = "Metadata/Effects/Spells/monsters_effects/act4/Malachai/rune_circle/explosion.ao";
    const string TriBombChargeArt = "Metadata/Effects/Spells/monsters_effects/act4/Malachai/tribomb/tribombchargeup_attachhere.ao";
    const string TriBombExplosionArt = "Metadata/Effects/Spells/monsters_effects/act4/Malachai/tribomb/tribombexplosion.ao";
    const string GroundSlamArt = "Metadata/Effects/Spells/monsters_effects/act4/Malachai/ground_slam/groundslam.ao";

    static readonly string CoreUnlockedFlag = Quests.InstanceFlag("core-map-unlocked");
    static readonly string CoreP1DoneFlag = Quests.InstanceFlag("core-map-p1-done");
    static readonly string CoreP1ThresholdFlag = Quests.InstanceFlag("core-map-p1-threshold");
    static readonly string CoreOrgansSpawnedFlag = Quests.InstanceFlag("core-map-organs-spawned");
    /// <summary>The Harvest: Malachai's first form left after the second cleanse (Quests.QuestThreshold), so the
    /// gate into the Black Core (boss_2.arm) stands and his second form has a place to form in.</summary>
    public static readonly string Act4P1DoneFlag = Quests.InstanceFlag("act4-malachai-p1-done");
    static string OrganDeadFlag(string varietyId) => Quests.InstanceFlag($"core-map-organ-dead:{varietyId}");

    sealed class MouthBox(uint id) { public uint Id { get; } = id; }
    sealed class BossScanStamp { public int Count = -1; public int Version = -1; public bool Found; }

    sealed class CoreMalachaiQuests : Quests.Act
    {
        public override int Number => 100;
        public override IReadOnlyList<Quests.Quest> Table { get; } =
        [
            new Quests.Quest("CoreMapMalachai")
            {
                Quests.On.Threshold(MapWorldsCore, MalachaiMapP1, 70, CoreP1ThresholdFlag),
                Quests.On.Threshold(MapAtlasCore, MalachaiMapP1, 70, CoreP1ThresholdFlag),
            },
        ];
    }

    static readonly RuleTable<InstanceState, Fight> Fights = new();
    static readonly RuleTable<InstanceState, BossScanStamp> Act4BossScans = new();
    static readonly RuleTable<Player, MouthBox> MouthIds = new();
    static object? labelCacheKey;
    static uint? arena1LabelHash;
    static uint? arena2LabelHash;
    static IDisposable? coreQuestRegistration;

    public static bool IsEncounterArea(string? areaId) => areaId is Area or MapWorldsCore or MapAtlasCore;
    public static bool IsCoreMapArea(string? areaId) => areaId is MapWorldsCore or MapAtlasCore;

    // Armed on spawn so damage before the first encounter tick cannot skip a phase.
    public static LifePhaseGate? Phases(string area, string variety) => (area, variety) switch
    {
        (Area, MalachaiP1) => new([75, 50]) { DamageTakenPercent = 0 },
        (Area, MalachaiP2) => new([75, 50, 25]),
        _ => null,
    };

    static bool IsP1Variety(string? id) => id is MalachaiP1 or MalachaiMapP1;
    static bool IsP2Variety(string? id) => id is MalachaiP2 or MalachaiMapP2;
    static bool IsOrganVariety(string? id) => id is DoedreOrgan or MaligaroOrgan or ShavronneOrgan;

    static uint? LabelHashOf(string key)
    {
        if (!ReferenceEquals(labelCacheKey, ClientTables.CacheKey)) LoadLabelHashes();
        return key switch
        {
            "MalachaiArenaName1" => arena1LabelHash,
            "MalachaiArenaName2" => arena2LabelHash,
            _ => null,
        };
    }

    static void LoadLabelHashes()
    {
        labelCacheKey = ClientTables.CacheKey;
        arena1LabelHash = AreaTransitionCatalog.LabelHash("MalachaiArenaName1");
        arena2LabelHash = AreaTransitionCatalog.LabelHash("MalachaiArenaName2");
        if (arena1LabelHash.HasValue && arena2LabelHash.HasValue) return;
        if (!ClientTables.Has("ClientStrings")) return;
        foreach (var r in ClientTables.Table("ClientStrings"))
        {
            if (r.Text("Id") is not { Length: > 0 } id) continue;
            if (id == "MalachaiArenaName1")
            {
                if (!arena1LabelHash.HasValue && r.LongOrNull("HASH32") is long h) arena1LabelHash = (uint)h;
            }
            else if (id == "MalachaiArenaName2")
            {
                if (!arena2LabelHash.HasValue && r.LongOrNull("HASH32") is long h) arena2LabelHash = (uint)h;
            }
            else continue;
            if (arena1LabelHash.HasValue && arena2LabelHash.HasValue) break;
        }
    }

    public static void LoadGameData()
    {
        LoadLabelHashes();
        var prev = Interlocked.Exchange(ref coreQuestRegistration, Quests.Register("Game", [new CoreMalachaiQuests()]));
        prev?.Dispose();
    }

    static string? RoomFileAt(AreaLayout layout, (int X, int Y)? at)
    {
        if (at is not { } p || layout.Level is not { } level) return null;
        foreach (var record in level.Records)
            foreach (var room in record.Rooms)
            {
                if (p.X >= room.X * 23 && p.X < (room.X + room.Width) * 23
                    && p.Y >= room.Y * 23 && p.Y < (room.Y + room.Height) * 23)
                    return Path.GetFileName(room.Room.Path);
            }
        return null;
    }

    static bool IsCoreEntranceGate(AreaLayout layout, AreaTransitionObject transition)
    {
        if (!IsCoreMapArea(layout.Id)) return false;
        if (transition.SourceType is CoreTransitionType or CoreTransitionMapType) return true;
        if (LabelHashOf("MalachaiArenaName1") is uint h && transition.Label == h)
        {
            string? fromFile = RoomFileAt(layout, (transition.GridX, transition.GridY));
            string? toFile = RoomFileAt(layout, transition.TeleportTo);
            if (string.Equals(fromFile, "boss_2.arm", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(toFile, "map_boss_1.arm", StringComparison.OrdinalIgnoreCase)) return true;
            return string.Equals(fromFile, "map_core_entrance.arm", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    static bool IsCorePhase2Gate(AreaLayout layout, AreaTransitionObject transition) =>
        IsCoreMapArea(layout.Id) && LabelHashOf("MalachaiArenaName2") is uint h && transition.Label == h;

    public static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Instance is null) return null;
        if (!IsCoreMapArea(player.Layout.Id))
        {
            if (player.Layout.Id != Area) return null;
            // P2 locks the in-arena return to Malachai's Depths until the fight is over.
            if (transition.SourceType == MalachaiDepthsReturnType
                && player.Area.Monsters.Values.Any(m => IsP2Variety(m.Variety?.Id) && m.Hostile && !m.Dead && m.Life > 0))
                return false;
            // The Harvest (1_4_6_3): the way into the Black Core (boss_2.arm, teleport9-MalachaiArenaName2 at boss1)
            // stands only once Malachai's first form left the fight; before that the arena behind it is empty and his
            // second form forms there only later (Quests.QuestThreshold sets Act4P1DoneFlag).
            return LabelHashOf("MalachaiArenaName2") is uint act4 && transition.Label == act4
                ? player.Instance.HasState(Act4P1DoneFlag) : null;
        }
        if (IsCoreEntranceGate(player.Layout, transition))
            return player.Instance.HasState(CoreUnlockedFlag);
        if (IsCorePhase2Gate(player.Layout, transition))
            return player.Instance.HasState(CoreP1DoneFlag);
        return null;
    }

    public static bool IsGateLocked(Player player, AreaTransitionObject transition) =>
        GateShown(player, transition) == false;

    public static bool AllowCoreGate(Player player, AreaTransitionObject transition) =>
        player.Instance is not null
        && IsCoreMapArea(player.Layout.Id)
        && IsCoreEntranceGate(player.Layout, transition)
        && player.Instance.HasState(CoreUnlockedFlag);

    public static async Task OnPlayerEntered(Player player)
    {
        if (player.Instance is null) return;
        if (player.Layout.Id == Area) await ReconcileDeathPortalViewer(player);
        if (!IsCoreMapArea(player.Layout.Id)) return;
        var fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Layout.Id, player.Seed, player.Layout.Level));
        await fight.Gate.WaitAsync();
        try
        {
            fight.BindPlayer(player);
            await fight.EnsureCoreOrgansAndState(player);
            fight.ArmCorePhase1Bosses(player);
        }
        finally { fight.Gate.Release(); }
        await SyncCoreTransitions(player);
    }

    public static void OnKill(KillContext kill)
    {
        var player = kill.Player;
        if (player.Instance is null || !IsP2Variety(kill.VarietyId)) return;
        if (player.Layout.Id == Area)
            RecordDeathPortalDeadline(player.Instance, AreaTime(player));
        if (Fights.TryGetValue(player.Instance, out var p2Fight))
            p2Fight.MarkP2ConfirmedDead(kill.Monster.ObjectId);
    }

    public static async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Instance is null) return;
        string varietyId = kill.Monster.VarietyId;
        if (IsP2Variety(varietyId))
        {
            if (player.Layout.Id == Area)
                RecordDeathPortalDeadline(player.Instance, AreaTime(player));
            if (Fights.TryGetValue(player.Instance, out var p2Fight))
                p2Fight.MarkP2ConfirmedDead(kill.Monster.ObjectId);
        }
        if (!IsCoreMapArea(player.Layout.Id)) return;
        if (IsOrganVariety(varietyId))
        {
            player.Instance.SetState(OrganDeadFlag(varietyId));
            if (!Fights.TryGetValue(player.Instance, out var organFight)) return;
            await organFight.Gate.WaitAsync();
            try
            {
                await organFight.CheckOrgansUnlocked(player);
            }
            finally { organFight.Gate.Release(); }
            return;
        }
        if (IsP1Variety(varietyId))
        {
            var fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Layout.Id, player.Seed, player.Layout.Level));
            await fight.Gate.WaitAsync();
            try
            {
                await fight.OnCoreP1Killed(player, kill.Monster.ObjectId, (kill.Monster.X, kill.Monster.Y),
                    kill.Monster.Level > 0 ? (byte)Math.Clamp(kill.Monster.Level, 1, 100) : (byte)0);
            }
            finally { fight.Gate.Release(); }
        }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (!IsCoreMapArea(player.Layout.Id)) return false;
        AreaTransitionObject? transition = null;
        foreach (var entry in player.Layout.AreaTransitions)
            if (entry.Id == use.TargetId) { transition = entry.Transition; break; }
        if (transition is null || !IsGateLocked(player, transition)) return false;
        int current = player.ActionCount;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, current));
        return true;
    }

    public static async Task Tick(Player player)
    {
        if (!IsEncounterArea(player.Layout.Id) || !CurrentGameWork || !player.Connection.PlayerSent
            || player.Closed || player.LeavingArea || player.Instance is null)
            return;
        if (player.Layout.Id == Area)
        {
            if (IsMonsterRunner(player)) await ReconcileDeathPortalForAll(player);
            else await ReconcileDeathPortalViewer(player);
        }
        if (player.Paused || !IsMonsterRunner(player))
            return;

        bool isCoreMap = IsCoreMapArea(player.Layout.Id);
        if (!Fights.TryGetValue(player.Instance, out var fight))
        {
            if (!isCoreMap && !HasAct4Malachai(player.Instance, player.Area))
                return;
            fight = GetOrCreateFight(player);
        }
        await RunFightStep(fight, player);
    }

    static void RecordDeathPortalDeadline(InstanceState instance, double now)
    {
        if (!instance.ContentState.ContainsKey(DeathPortalDeadlineKey))
            instance.ContentState[DeathPortalDeadlineKey] =
                (now + DeathPortalDelaySeconds).ToString("R", CultureInfo.InvariantCulture);
    }

    static bool TryReadDeathPortalDeadline(InstanceState instance, out double deadline)
    {
        deadline = 0;
        return instance.ContentState.TryGetValue(DeathPortalDeadlineKey, out string? text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out deadline);
    }

    static bool NeedsDeathPortalSync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return false;
        foreach (var (id, transition) in player.Layout.AreaTransitions)
        {
            if (transition.SourceType != MalachaiDeathPortalType) continue;
            if (!TransitionShown(player, id, transition)) continue;
            bool shown;
            lock (player.Connection.ShownTransitions) shown = player.Connection.ShownTransitions.Contains(id);
            if (!shown || CampaignTransitionStateOf(player, id, transition) < 2) return true;
        }
        return false;
    }

    static async Task SyncDeathPortalViewer(Player player)
    {
        if (!NeedsDeathPortalSync(player)) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            foreach (var (id, transition) in player.Layout.AreaTransitions)
            {
                if (transition.SourceType != MalachaiDeathPortalType) continue;
                bool shown;
                lock (player.Connection.ShownTransitions) shown = player.Connection.ShownTransitions.Contains(id);
                if (!shown)
                    await SetCampaignTransitionState(player, id, 2, "Malachai death portal ready (area time)", syncClient: false);
            }
            await UpdateShownTransitions(player, "Malachai death portal ready (area time)");
            foreach (var (id, transition) in player.Layout.AreaTransitions)
            {
                if (transition.SourceType != MalachaiDeathPortalType) continue;
                bool shown;
                lock (player.Connection.ShownTransitions) shown = player.Connection.ShownTransitions.Contains(id);
                if (!shown) continue;
                if (CampaignTransitionStateOf(player, id, transition) < 2)
                    await SetCampaignTransitionState(player, id, 2, "Malachai death portal ready (area time)");
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            if (ServerTrace.Packets) Console.WriteLine($"[gateway] Malachai death portal for {player.Connection.Remote}: {ex.Message}");
        }
        finally { Program.ViewOf.Value = previous; }
    }

    static async Task ReconcileDeathPortalViewer(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance
            || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        if (!instance.HasState(DeathPortalReadyFlag))
        {
            if (!TryReadDeathPortalDeadline(instance, out double deadline) || AreaTime(player) < deadline) return;
            instance.SetState(DeathPortalReadyFlag);
        }
        if (!NeedsDeathPortalSync(player)) return;
        await SyncDeathPortalViewer(player);
    }

    static async Task ReconcileDeathPortalForAll(Player runner)
    {
        if (runner.Instance is not { } instance) return;
        if (!instance.HasState(DeathPortalReadyFlag))
        {
            if (!TryReadDeathPortalDeadline(instance, out double deadline) || AreaTime(runner) < deadline) return;
            instance.SetState(DeathPortalReadyFlag);
        }
        foreach (var member in instance.PlayersSnapshot)
        {
            if (member.Layout.Id != Area || !NeedsDeathPortalSync(member)) continue;
            try { await SyncDeathPortalViewer(member); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                if (ServerTrace.Packets) Console.WriteLine($"[gateway] Malachai death portal reconcile: {ex.Message}");
            }
        }
    }

    static Fight GetOrCreateFight(Player player) =>
        Fights.GetValue(player.Instance!, _ => new Fight(player.Area, player.Layout.Id, player.Seed, player.Layout.Level));

    static bool HasAct4Malachai(InstanceState instance, GameArea area)
    {
        var stamp = Act4BossScans.GetValue(instance, static _ => new BossScanStamp());
        int count = area.Monsters.Count;
        int version = area.MonstersVersion;
        if (stamp.Count == count && stamp.Version == version)
            return stamp.Found;
        bool found = false;
        foreach (var pair in area.Monsters)
        {
            string? id = pair.Value.Variety?.Id;
            if (IsP1Variety(id) || IsP2Variety(id))
            {
                found = true;
                break;
            }
        }
        stamp.Count = count;
        stamp.Version = version;
        stamp.Found = found;
        return found;
    }

    static Task RunFightStep(Fight fight, Player player)
    {
        if (!fight.Gate.Wait(0))
            return WaitAndRunFightStepAsync(fight, player);
        bool handedOff = false;
        try
        {
            var stepTask = fight.Step(player, AreaTime(player));
            if (stepTask.IsCompleted)
                return stepTask;
            handedOff = true;
            return ReleaseAfterStepAsync(fight, stepTask);
        }
        finally
        {
            if (!handedOff)
                fight.Gate.Release();
        }
    }

    static async Task ReleaseAfterStepAsync(Fight fight, Task stepTask)
    {
        try
        {
            await stepTask;
        }
        finally
        {
            fight.Gate.Release();
        }
    }

    static async Task WaitAndRunFightStepAsync(Fight fight, Player player)
    {
        await fight.Gate.WaitAsync();
        try
        {
            await fight.Step(player, AreaTime(player));
        }
        finally
        {
            fight.Gate.Release();
        }
    }

    public static Task Leaving(Player player)
    {
        MouthIds.Remove(player);
        if (player.Instance is { } instance && Fights.TryGetValue(instance, out var fight))
            fight.UnbindPlayer(player);
        return Task.CompletedTask;
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            Interlocked.Exchange(ref coreQuestRegistration, null)?.Dispose();
            foreach (var pair in Fights) pair.Value.StopAndClear(pair.Key);
            MouthIds.Clear();
            Act4BossScans.Clear();
        }
    }

    static async Task SyncCoreTransitions(Player player)
    {
        if (!IsCoreMapArea(player.Layout.Id) || !player.Connection.PlayerSent || player.Closed || player.LeavingArea)
            return;
        List<(uint Id, AreaTransitionObject Transition, bool ShouldShow)>? updates = null;
        lock (player.Connection.ShownTransitions)
        {
            foreach (var (id, transition) in player.Layout.AreaTransitions)
            {
                bool isEntrance = IsCoreEntranceGate(player.Layout, transition);
                bool isP2 = IsCorePhase2Gate(player.Layout, transition);
                if (!isEntrance && !isP2) continue;
                bool unlocked = !IsGateLocked(player, transition);
                bool shown = player.Connection.ShownTransitions.Contains(id);
                if (unlocked == shown) continue;
                if (unlocked)
                {
                    player.Connection.ShownTransitions.Add(id);
                    player.Connection.ScriptShownTransitions.Add(id);
                }
                else
                {
                    player.Connection.ShownTransitions.Remove(id);
                }
                (updates ??= []).Add((id, transition, unlocked));
            }
        }
        var previousView = Program.ViewOf.Value;
        Program.ViewOf.Value = player;
        try
        {
            if (updates is not null)
            {
                foreach (var (id, transition, shouldShow) in updates)
                {
                    if (shouldShow)
                    {
                        await SendWorldCreate(player, id,
                            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(transition.Type), transition.Blob()),
                            $"0x02bb unlock Core gate 0x{id:x}", wake: true, awaitBirth: false);
                    }
                    else
                    {
                        int miIdx = QuestObjectTypes.Find(transition.Type)?.Components.ToList().IndexOf("MinimapIcon") ?? -1;
                        if (miIdx >= 0)
                            await SendWorldRecord(player, id, InstanceEntities.HideMinimapIcon(id, (byte)miIdx), null);
                        await Game.SendWorldRemoval(player, id, $"0x02bd lock Core gate 0x{id:x}");
                    }
                }
            }

            if (player.Layout.Level is { } level)
            {
                bool entranceOpen = player.Instance.HasState(CoreUnlockedFlag);
                byte mouthState = (byte)(entranceOpen ? 2 : 1);
                PlacedTileObject? mouth = null;
                foreach (var o in level.TileQuestObjects)
                    if (o.Type == CoreMouthType) { mouth = o; break; }
                if (mouth is not null && QuestObjectTypes.Find(CoreMouthType) is { } info && QuestObject.CanSerialize(info.Components))
                {
                    int trIdx = QuestObject.TransitionableIndex(info.Components);
                    uint mouthId;
                    if (!MouthIds.TryGetValue(player, out var mouthBox))
                    {
                        mouthId = player.TakeObjectId();
                        MouthIds.AddOrUpdate(player, new MouthBox(mouthId));
                        var model = string.IsNullOrEmpty(mouth.Model) ? info.Model : mouth.Model;
                        var blob = new QuestObject(mouth.X, mouth.Y, info.Components, mouth.Rotation,
                            float.IsNaN(mouth.Z) ? null : mouth.Z, model, TransitionState: mouthState).Blob();
                        await SendWorldCreate(player, mouthId,
                            () => InstanceEntities.CreateObject(mouthId, InstanceEntities.ObjectTypeHash(CoreMouthType), blob),
                            $"0x02bb CoreMouth 0x{mouthId:x} state={mouthState}", wake: true, awaitBirth: false);
                    }
                    else if (trIdx >= 0)
                    {
                        mouthId = mouthBox.Id;
                        await SendWorldRecord(player, mouthId,
                            InstanceEntities.TransitionableUpdate(mouthId, (byte)trIdx, mouthState), null);
                    }
                }
            }
        }
        finally { Program.ViewOf.Value = previousView; }
    }

    sealed record RuneTrap(uint EffectId, (int X, int Y) At, double ArmedAt, double ExpiresAt);
    sealed record DelayedBurst(double At, (int X, int Y) Spot, double Radius, string BurstAo, DamageType Element, double Scale, uint SourceId, SpawnedMonster Source, uint DaemonId = 0);

    sealed class Fight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly GameArea area;
        readonly string areaId;
        readonly bool isCoreMap;
        readonly List<TimedEffect> effects = [];
        readonly List<RuneTrap> runes = [];
        readonly HashSet<uint> triBombDaemons = [];
        readonly List<DelayedBurst> bursts = [];
        readonly HashSet<uint> p1Adds = [];
        readonly HashSet<uint> p2Adds = [];
        readonly uint[] heartIds = new uint[3];
        readonly bool[] heartExposed = new bool[3];
        readonly bool[] heartAddsSpawned = new bool[3];
        readonly int[] heartAddsSpawnedCount = new int[3];
        readonly (int X, int Y)? pietyPlacement;
        readonly (int X, int Y)? mapBoss2Placement;
        readonly (int X, int Y)?[] heartPlacements = new (int X, int Y)?[3];
        GlyphQuest.Placement? groundHolePlacement;
        uint groundHoleId;
        int p1TransitionState, p1PendingTransitionState, p2TransitionState, p2PendingTransitionState;
        readonly List<(string VarietyId, int X, int Y)> organPlacements = [];
        readonly List<(int X, int Y)> bloodWormSpawners = [];
        readonly List<(int X, int Y)> flayedSpawners = [];
        readonly List<Player> trackedPlayers = [];
        readonly List<Player> activePlayersBuf = [];
        readonly uint[] organIds = new uint[3];
        int organIdCount;
        int checkedOrganCount = -1, checkedOrganVersion = -1;
        int scannedMonsterCount = -1, scannedMonsterVersion = -1;

        bool p1ShieldApplied, p1Initialized, p1ProgressionCommitted, p1Cleaned, p1Seen, p2SpawnTriggered;
        int p1Cleanses;
        uint p1BossId, p1PietyCorruptedId, p1PietyAllyId;
        byte lastP1Level;
        (int X, int Y) lastP1Pos;
        double nextRuneAt, nextTriBombAt, nextTeleportSlamAt, nextAddAt;
        double p1PietySpawnFailedSince = double.NaN, p1AllySpawnFailedSince = double.NaN;

        bool p2Initialized, p2Cleaned, p2ConfirmedDead;
        uint p2BossId, syncedP2BossId;
        SpawnedMonster? trackedP2Boss;
        int p2HeartsCompleted;
        int activeHeartIndex = -1;
        double p2HeartSpawnFailedSince = double.NaN;
        bool stopped;
        const double PhaseSpawnWatchdogSeconds = 5.0;

        public Fight(GameArea area, string areaId, uint seed, ServerLevels.Level? existingLevel = null)
        {
            this.area = area;
            this.areaId = areaId;
            isCoreMap = IsCoreMapArea(areaId);
            int defaultLevel = ServerLevels.AreaLevel(areaId);
            lastP1Level = (byte)Math.Clamp(defaultLevel > 0 ? defaultLevel : 75, 1, 100);

            if ((existingLevel ?? ServerLevels.For(areaId, seed)) is { } level)
            {
                var seenRooms = new HashSet<(string, int, int, int)>();
                foreach (var record in level.Records)
                    foreach (var room in record.Rooms)
                    {
                        if (room.Orientation is < 0 or > 7) continue;
                        if (!seenRooms.Add((room.Room.Path.ToLowerInvariant(), room.X, room.Y, room.Orientation))) continue;
                        foreach (var p in room.Room.Points)
                        {
                            if (string.IsNullOrEmpty(p.Name)) continue;
                            var (px, py, _) = AreaObjects.Place(room, p.X, p.Y, p.Angle);
                            if (p.Name == PietyAlly || p.Name == MapPietyAlly)
                                pietyPlacement ??= (px, py);
                            else if (p.Name == "mapboss2")
                                mapBoss2Placement ??= (px, py);
                            else if (IsOrganVariety(p.Name))
                                organPlacements.Add((p.Name, px, py));
                            else if (p.Name == "Metadata/Monsters/BloodWorm/BloodWormSpawnerMalachai")
                                bloodWormSpawners.Add((px, py));
                            else if (p.Name == "Metadata/Monsters/Flayed/FlayedSpawnerMalachai")
                                flayedSpawners.Add((px, py));
                            else
                            {
                                for (int i = 0; i < 3; i++)
                                    if (p.Name == BeastHearts[i])
                                        heartPlacements[i] ??= (px, py);
                            }
                        }
                        foreach (var d in room.Room.Doodads)
                        {
                            if (d.Type == "Metadata/Monsters/BloodWorm/BloodWormSpawnerMalachai")
                            {
                                var (dx, dy, _) = AreaObjects.Place(room, d.X, d.Y, d.Angle);
                                bloodWormSpawners.Add((dx, dy));
                            }
                            else if (d.Type == "Metadata/Monsters/Flayed/FlayedSpawnerMalachai")
                            {
                                var (dx, dy, _) = AreaObjects.Place(room, d.X, d.Y, d.Angle);
                                flayedSpawners.Add((dx, dy));
                            }
                        }
                    }
            }

            // Always resolve the GroundHole placement: normal fitted room records do not carry the room object, so the
            // previous fallback-only lookup never ran when every other placement came from room records.
            var groundHolePlacements = LoadAreaPlacements(areaId, seed);
            groundHolePlacement ??= groundHolePlacements.Of(MalachaiGroundHoleType).FirstOrDefault();
            if (pietyPlacement is null || heartPlacements.Any(h => h is null) || bloodWormSpawners.Count == 0 || flayedSpawners.Count == 0)
            {
                pietyPlacement ??= groundHolePlacements.Of(isCoreMap ? MapPietyAlly : PietyAlly).FirstOrDefault() is { } p ? (p.X, p.Y) : null;
                for (int i = 0; i < 3; i++)
                    heartPlacements[i] ??= groundHolePlacements.Of(BeastHearts[i]).FirstOrDefault() is { } h ? (h.X, h.Y) : null;
                if (bloodWormSpawners.Count == 0)
                    bloodWormSpawners.AddRange(groundHolePlacements.Of("Metadata/Monsters/BloodWorm/BloodWormSpawnerMalachai").Select(s => (s.X, s.Y)));
                if (flayedSpawners.Count == 0)
                    flayedSpawners.AddRange(groundHolePlacements.Of("Metadata/Monsters/Flayed/FlayedSpawnerMalachai").Select(s => (s.X, s.Y)));
            }
        }

        public void MarkP2ConfirmedDead(uint monsterId)
        {
            if (monsterId == 0 || p2BossId == 0 || monsterId == p2BossId)
                Volatile.Write(ref p2ConfirmedDead, true);
        }

        public void StopAndClear(InstanceState instance)
        {
            stopped = true;
            if (p1BossId != 0 && area.Monsters.TryGetValue(p1BossId, out var b1))
                ClearInvulnerableOnUnload(area, p1BossId, b1, MalachaiInvulnBuff);
            if (p2BossId != 0 && area.Monsters.TryGetValue(p2BossId, out var b2))
                ClearInvulnerableOnUnload(area, p2BossId, b2, MalachaiInvulnBuff);
            foreach (uint hid in heartIds)
                if (hid != 0 && area.Monsters.TryGetValue(hid, out var hm))
                    ClearInvulnerableOnUnload(area, hid, hm, MalachaiInvulnBuff);
            if (p1PietyAllyId != 0 && area.Monsters.TryGetValue(p1PietyAllyId, out var ally))
            {
                ClearInvulnerableOnUnload(area, p1PietyAllyId, ally);
                area.Buffs.Clear(p1PietyAllyId, PietyAllyBeamBuff, p1PietyAllyId);
            }
            if (triBombDaemons.Count > 0)
            {
                RetireMonsters(area, instance.World, triBombDaemons);
                triBombDaemons.Clear();
            }
            foreach (var fx in effects)
                area.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
            runes.Clear();
            bursts.Clear();
            effects.Clear();
        }

        public void BindPlayer(Player player)
        {
            lock (trackedPlayers)
            {
                if (!trackedPlayers.Contains(player))
                    trackedPlayers.Add(player);
            }
        }

        public void UnbindPlayer(Player player)
        {
            lock (trackedPlayers)
                trackedPlayers.Remove(player);
        }

        public void ArmCorePhase1Bosses(Player runner)
        {
            if (!isCoreMap) return;
            if (MapRunOf(runner) is { Area.Level: > 0 } run)
                lastP1Level = (byte)Math.Clamp(run.Area.Level, 1, 100);
            double now = AreaTime(runner);
            foreach (var pair in area.Monsters)
            {
                var m = pair.Value;
                if (!IsP1Variety(m.Variety?.Id)) continue;
                p1Seen = true;
                lastP1Level = m.Level;
                lastP1Pos = m.Walk.Position(now);
                if (Alive(m))
                {
                    ArmCoreP1Boss(m);
                    if (p1BossId == 0) p1BossId = pair.Key;
                }
            }
            scannedMonsterCount = area.Monsters.Count;
            scannedMonsterVersion = area.MonstersVersion;
        }

        static void ArmCoreP1Boss(SpawnedMonster boss)
        {
            boss.NoRewards = true;
            if (boss.Threshold is null)
                boss.LifePhases ??= new([70]);
        }

        public async Task OnCoreP1Killed(Player runner, uint monsterId, (int X, int Y) pos, byte level = 0)
        {
            if (!isCoreMap || runner.Instance is null) return;
            p1Seen = true;
            lastP1Pos = pos;
            if (level > 0)
                lastP1Level = level;
            else if (MapRunOf(runner) is { Area.Level: > 0 } run)
                lastP1Level = (byte)Math.Clamp(run.Area.Level, 1, 100);
            if (p1BossId == monsterId) p1BossId = 0;
            if (HasLivingP1Boss(runner.Area) || p2SpawnTriggered) return;
            await CompleteCoreP1ToP2(runner, lastP1Level, lastP1Pos);
        }

        public async Task EnsureCoreOrgansAndState(Player runner)
        {
            if (!isCoreMap || runner.Instance is null) return;
            if (runner.Instance.SetState(CoreOrgansSpawnedFlag) && organPlacements.Count > 0)
            {
                byte level = (byte)Math.Clamp(MapRunOf(runner) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(areaId), 1, 100);
                lastP1Level = level;
                foreach (var (varietyId, ox, oy) in organPlacements)
                {
                    if (runner.Instance.HasState(OrganDeadFlag(varietyId))) continue;
                    bool alreadyPresent = HasLivingMonsterVariety(area, varietyId)
                        || HasLivingHeldBackVariety(runner.Instance.World.HeldBackMonsters, varietyId);
                    if (alreadyPresent) continue;
                    if (Monsters.Find(varietyId) is not { Supported: true } v || v.Id != varietyId) continue;
                    var spot = WalkableNear(runner, (ox, oy));
                    await SpawnMonster(runner, v, level, MonsterRarity.Unique, spot.X, spot.Y,
                        instanceOwned: true, ownedCurrent: () => !stopped);
                }
            }
            await CheckOrgansUnlocked(runner);
        }

        bool NeedsOrganCheck(GameArea currentArea)
        {
            if (organPlacements.Count == 0) return true;
            if (organIdCount > 0)
            {
                for (int i = 0; i < organIdCount; i++)
                {
                    uint oid = organIds[i];
                    if (oid != 0 && currentArea.Monsters.TryGetValue(oid, out var om) && Alive(om))
                        return false;
                }
                return true;
            }
            return currentArea.Monsters.Count != checkedOrganCount || currentArea.MonstersVersion != checkedOrganVersion;
        }

        public async Task CheckOrgansUnlocked(Player runner)
        {
            if (!isCoreMap || runner.Instance is null || runner.Instance.HasState(CoreUnlockedFlag)) return;
            bool anyAlive = false;
            organIdCount = 0;
            foreach (var pair in area.Monsters)
            {
                var m = pair.Value;
                string? vid = m.Variety?.Id;
                if (!IsOrganVariety(vid)) continue;
                if (Alive(m))
                {
                    anyAlive = true;
                    if (organIdCount < organIds.Length)
                        organIds[organIdCount++] = pair.Key;
                }
                else
                {
                    runner.Instance.SetState(OrganDeadFlag(vid!));
                }
            }
            checkedOrganCount = area.Monsters.Count;
            checkedOrganVersion = area.MonstersVersion;
            if (!anyAlive && runner.Instance.World.HeldBackMonsters is { Count: > 0 } held)
            {
                for (int i = 0; i < held.Count; i++)
                {
                    var h = held[i];
                    var v = Monsters.Find(h.Variety.ToString());
                    if (IsOrganVariety(v?.Id) && h.Life > 0) { anyAlive = true; break; }
                }
            }
            if (anyAlive) return;
            for (int i = 0; i < organPlacements.Count; i++)
                if (!runner.Instance.HasState(OrganDeadFlag(organPlacements[i].VarietyId))) return;

            if (runner.Instance.SetState(CoreUnlockedFlag))
            {
                Console.WriteLine($"[gateway] Malachai Core map: organ guardians defeated; Core arena entrance unlocked");
                foreach (var p in runner.Instance.PlayersExcept(runner.Id).Prepend(runner))
                    await SyncCoreTransitions(p);
            }
        }

        public Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return Task.CompletedTask;

            bool needOrgans = isCoreMap
                && (!runner.Instance.HasState(CoreOrgansSpawnedFlag)
                    || (!runner.Instance.HasState(CoreUnlockedFlag) && NeedsOrganCheck(runner.Area)));
            if (needOrgans || effects.Count > 0 || runes.Count > 0 || bursts.Count > 0)
                return StepSlowAsync(runner, now, needOrgans);

            return StepEncounters(runner, now);
        }

        async Task StepSlowAsync(Player runner, double now, bool needOrgans)
        {
            if (needOrgans)
                await EnsureCoreOrgansAndState(runner);
            if (effects.Count > 0)
                await ExpireEffects(runner, effects, now);
            if (runes.Count > 0 || bursts.Count > 0)
                await StepRunesAndBursts(runner, now);
            await StepEncounters(runner, now);
        }

        Task StepEncounters(Player runner, double now)
        {
            RefreshBossIds(now, out var p1, out var p2);
            if (p1 is not null)
            {
                lastP1Level = p1.Level;
                lastP1Pos = p1.Walk.Position(now);
                if (isCoreMap && CoreThresholdReached(p1))
                    return TriggerCoreP1ToP2AndStepP2Async(runner, p1BossId, p1, now);
                return StepPhase1Fast(runner, p1BossId, p1, now);
            }
            if (!p1Cleaned && (p1Initialized || (isCoreMap && !p2SpawnTriggered && (p1Seen || runner.Instance.HasState(CoreP1ThresholdFlag)))))
            {
                if (isCoreMap && !p2SpawnTriggered)
                    return CompleteCoreP1ToP2AndStepP2Async(runner, lastP1Level, lastP1Pos, now);
                return CleanupPhase1AndStepP2Async(runner, p2, now);
            }

            if (!isCoreMap && p1Cleaned && !p1ProgressionCommitted)
                return RetryProgressionAndStepP2Async(runner, p2, now);

            return StepPhase2IfPresent(runner, p2, now);
        }

        Task StepPhase2IfPresent(Player runner, SpawnedMonster? p2, double now)
        {
            if (p2 is not null)
            {
                trackedP2Boss = p2;
                if (Alive(p2))
                    return StepPhase2(runner, p2BossId, p2, now);
                p2ConfirmedDead = true;
                if (!p2Cleaned)
                    return CleanupPhase2(runner);
            }
            else if (!p2Cleaned && IsP2ConfirmedDead(runner.Instance))
            {
                return CleanupPhase2(runner);
            }
            return Task.CompletedTask;
        }

        async Task CleanupPhase1AndStepP2Async(Player runner, SpawnedMonster? p2, double now)
        {
            await CleanupPhase1(runner);
            await StepPhase2IfPresent(runner, p2, now);
        }

        async Task RetryProgressionAndStepP2Async(Player runner, SpawnedMonster? p2, double now)
        {
            await CommitPhase1Progression(runner);
            await StepPhase2IfPresent(runner, p2, now);
        }

        bool IsP2ConfirmedDead(InstanceState instance) =>
            Volatile.Read(ref p2ConfirmedDead)
            || trackedP2Boss is { Dead: true } or { Life: 0 }
            || (!isCoreMap && TryReadDeathPortalDeadline(instance, out _));

        async Task TriggerCoreP1ToP2AndStepP2Async(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            await TriggerCoreP1ToP2(runner, bossId, boss, now);
            RefreshBossIds(now, out _, out var p2);
            if (p2 is not null)
            {
                if (Alive(p2))
                    await StepPhase2(runner, p2BossId, p2, now);
                else if (!p2Cleaned)
                    await CleanupPhase2(runner);
            }
        }

        async Task CompleteCoreP1ToP2AndStepP2Async(Player runner, byte level, (int X, int Y) fallbackPos, double now)
        {
            await CompleteCoreP1ToP2(runner, level, fallbackPos);
            RefreshBossIds(now, out _, out var p2);
            if (p2 is not null)
            {
                if (Alive(p2))
                    await StepPhase2(runner, p2BossId, p2, now);
                else if (!p2Cleaned)
                    await CleanupPhase2(runner);
            }
        }

        void RefreshBossIds(double now, out SpawnedMonster? p1, out SpawnedMonster? p2)
        {
            p1 = null;
            if (p1BossId != 0)
            {
                if (area.Monsters.TryGetValue(p1BossId, out var cachedP1)
                    && IsP1Variety(cachedP1.Variety?.Id) && Alive(cachedP1))
                    p1 = cachedP1;
                else
                {
                    p1BossId = 0;
                    scannedMonsterVersion = -1;
                }
            }

            p2 = null;
            if (p2BossId != 0 && area.Monsters.TryGetValue(p2BossId, out var cachedP2)
                && IsP2Variety(cachedP2.Variety?.Id))
            {
                p2 = cachedP2;
                trackedP2Boss = cachedP2;
            }
            else
                p2BossId = 0;

            int count = area.Monsters.Count;
            int version = area.MonstersVersion;
            if (count == scannedMonsterCount && version == scannedMonsterVersion)
                return;

            foreach (var pair in area.Monsters)
            {
                var m = pair.Value;
                string? vid = m.Variety?.Id;
                if (IsP1Variety(vid))
                {
                    p1Seen = true;
                    lastP1Level = m.Level;
                    lastP1Pos = m.Walk.Position(now);
                    if (Alive(m))
                    {
                        if (isCoreMap) ArmCoreP1Boss(m);
                        if (p1 is null)
                        {
                            p1 = m;
                            p1BossId = pair.Key;
                        }
                    }
                }
                else if (IsP2Variety(vid))
                {
                    if (p2 is null || (Alive(m) && !Alive(p2)))
                    {
                        p2 = m;
                        p2BossId = pair.Key;
                        trackedP2Boss = m;
                    }
                }
            }
            scannedMonsterCount = count;
            scannedMonsterVersion = version;
        }

        static bool HasLivingMonsterVariety(GameArea area, string varietyId)
        {
            foreach (var pair in area.Monsters)
                if (pair.Value.Variety?.Id == varietyId && Alive(pair.Value))
                    return true;
            return false;
        }

        static bool HasLivingHeldBackVariety(List<SavedMonster> held, string varietyId)
        {
            for (int i = 0; i < held.Count; i++)
                if (held[i].Life > 0 && Monsters.Find(held[i].Variety.ToString())?.Id == varietyId)
                    return true;
            return false;
        }

        static bool HasLivingP1Boss(GameArea area)
        {
            foreach (var pair in area.Monsters)
                if (IsP1Variety(pair.Value.Variety?.Id) && Alive(pair.Value))
                    return true;
            return false;
        }

        static bool HasP2Boss(GameArea area)
        {
            foreach (var pair in area.Monsters)
                if (IsP2Variety(pair.Value.Variety?.Id))
                    return true;
            return false;
        }

        static bool CoreThresholdReached(SpawnedMonster boss) =>
            boss.ThresholdReached || (boss.MaxLife > 0 && (ulong)boss.Life * 100 <= (ulong)boss.MaxLife * 70);

        async Task TriggerCoreP1ToP2(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            byte level = boss.Level;
            var pos = boss.Walk.Position(now);
            await RetireMonsters(runner, [bossId]);
            if (p1BossId == bossId) p1BossId = 0;
            // Support twinned MalachaiMapBoss: wait until all living P1 bosses have retreated before spawning P2.
            if (HasLivingP1Boss(runner.Area))
                return;
            await CompleteCoreP1ToP2(runner, level, pos);
        }

        async Task CompleteCoreP1ToP2(Player runner, byte level, (int X, int Y) fallbackPos)
        {
            if (p2SpawnTriggered) return;
            p2SpawnTriggered = true;
            await CleanupPhase1(runner);
            runner.Instance.SetState(CoreP1DoneFlag);
            foreach (var p in runner.Instance.PlayersExcept(runner.Id).Prepend(runner))
                await SyncCoreTransitions(p);

            bool hasP2 = HasP2Boss(runner.Area);
            if (!hasP2 && Monsters.Find(MalachaiMapP2) is { Supported: true } p2Variety && p2Variety.Id == MalachaiMapP2)
            {
                var where = runner.LaterFormPoints.TryGetValue(MalachaiMapP2, out var formPt)
                    ? WalkableNear(runner, formPt)
                    : (mapBoss2Placement is { } pt ? WalkableNear(runner, pt) : fallbackPos);
                await SpawnMonster(runner, p2Variety, level, MonsterRarity.Unique, where.X, where.Y);
                Console.WriteLine($"[gateway] Malachai Core map P1->P2: spawned {MalachaiMapP2} at ({where.X}, {where.Y})");
            }
        }

        async Task StepPhase1Fast(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            p1BossId = bossId;
            boss.NoRewards = true;
            var pos = boss.Walk.Position(now);
            if (!isCoreMap && p1TransitionState < 2)
            {
                if (await SetMonsterTransition(runner, bossId, boss, 2, "[Malachai] P1 Transitionable → 2 (intro)"))
                    p1TransitionState = 2;
                await EnsureMalachaiGroundHole(runner);
            }

            if (isCoreMap)
            {
                ArmCoreP1Boss(boss);
                if (p1ShieldApplied || boss.Effects[Stat.BaseCannotBeDamaged] > 0)
                {
                    p1ShieldApplied = false;
                    SetInvulnerable(runner, bossId, boss, false, MalachaiInvulnBuff);
                }
                if (p1PietyAllyId == 0 || !runner.Area.Monsters.ContainsKey(p1PietyAllyId))
                {
                    await StepPhase1ActiveAsync(runner, bossId, boss, pos, now, target: null);
                    return;
                }
            }
            else
            {
                if (boss.LifePhases is null)
                    boss.LifePhases = Phases(Area, MalachaiP1)!;
                var phases = boss.LifePhases;
                AdvancePhases(phases, p1Cleanses);
                if (phases.Begin(boss.Life, boss.MaxLife) || phases.Active || phases.DamageTakenPercent == 0)
                {
                    if (!p1ShieldApplied || !boss.DamageImmune)
                        SetInvulnerable(runner, bossId, boss, true, MalachaiInvulnBuff);
                    p1ShieldApplied = true;
                }
            }

            var target = FindNearestTarget(runner, pos, now, maxRange: 120, awakeId: bossId);
            await StepPhase1ActiveAsync(runner, bossId, boss, pos, now, target);
        }

        async Task StepPhase1ActiveAsync(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) pos, double now, Player? target)
        {
            if (isCoreMap)
                await EnsurePietyAlly(runner, bossId, boss.Level, pos);

            if (!isCoreMap && p1PendingTransitionState > p1TransitionState)
            {
                int targetState = p1PendingTransitionState;
                if (await SetMonsterTransition(runner, bossId, boss, (byte)targetState,
                    $"[Malachai] P1 Transitionable → {targetState} (cleanse {p1Cleanses})"))
                    p1TransitionState = targetState;
            }

            // Phase cleanup and spawn watchdogs run before the target gate: kiting, death or sleep must not freeze
            // an active Piety scan/heart interval or leave Malachai invulnerable.
            if (!isCoreMap && boss.LifePhases is { } phases)
            {
                if (phases.NextPercent == 0 && !phases.Active && boss.ThresholdReached)
                {
                    await QuestThreshold(runner, bossId, boss);
                    await CleanupPhase1(runner);
                    return;
                }
                if (phases.Active)
                {
                    p1AllySpawnFailedSince = double.NaN;
                    if (p1PietyAllyId != 0)
                    {
                        runner.Area.Buffs.Clear(p1PietyAllyId, PietyAllyBeamBuff, p1PietyAllyId);
                        await RetireMonsters(runner, [p1PietyAllyId]);
                        p1Adds.Remove(p1PietyAllyId);
                        p1PietyAllyId = 0;
                    }
                    if (p1PietyCorruptedId == 0)
                    {
                        foreach (var pair in area.Monsters)
                        {
                            if (pair.Value.Variety?.Id == PietyCorrupted && Alive(pair.Value))
                            {
                                p1PietyCorruptedId = pair.Key;
                                p1Adds.Add(p1PietyCorruptedId);
                                p1PietySpawnFailedSince = double.NaN;
                                break;
                            }
                        }
                    }
                    if (p1PietyCorruptedId == 0)
                    {
                        var spot = pietyPlacement ?? RingSpot(runner, pos, 0.5, 16);
                        p1PietyCorruptedId = await SpawnAdd(runner, PietyCorrupted, boss.Level, spot, bossId, p1Adds,
                            rarity: MonsterRarity.Unique, ownedCurrent: () => !stopped && !p1Cleaned);
                        if (p1PietyCorruptedId != 0)
                            p1PietySpawnFailedSince = double.NaN;
                        else
                        {
                            if (double.IsNaN(p1PietySpawnFailedSince)) p1PietySpawnFailedSince = now;
                            else if (now - p1PietySpawnFailedSince >= PhaseSpawnWatchdogSeconds)
                            {
                                p1PietySpawnFailedSince = double.NaN;
                                phases.Finish();
                                p1Cleanses = phases.Completed;
                                Console.WriteLine($"[gateway] Malachai P1: corrupted Piety spawn failed; phase {p1Cleanses} skipped");
                                if (phases.NextPercent == 0)
                                {
                                    boss.ThresholdReached = true;
                                    await QuestThreshold(runner, bossId, boss);
                                    await CleanupPhase1(runner);
                                    return;
                                }
                            }
                        }
                    }
                    if (p1PietyCorruptedId != 0
                        && (!area.Monsters.TryGetValue(p1PietyCorruptedId, out var cp)
                            || !Alive(cp) || (ulong)cp.Life * 5 <= cp.MaxLife))
                    {
                        uint corruptedId = p1PietyCorruptedId;
                        p1Adds.Remove(corruptedId);
                        p1PietyCorruptedId = 0;
                        p1PietySpawnFailedSince = double.NaN;
                        phases.Finish();
                        p1Cleanses = phases.Completed;
                        bool p1FinalCleanse = phases.NextPercent == 0;
                        if (p1FinalCleanse)
                            boss.ThresholdReached = true;
                        if (!isCoreMap && p1PendingTransitionState < 3 + p1Cleanses)
                            p1PendingTransitionState = 3 + p1Cleanses;

                        await RetireMonsters(runner, [corruptedId]);
                        if (!isCoreMap && p1PendingTransitionState > p1TransitionState)
                        {
                            int targetState = p1PendingTransitionState;
                            if (await SetMonsterTransition(runner, bossId, boss, (byte)targetState,
                                $"[Malachai] P1 Transitionable → {targetState} (cleanse {p1Cleanses})"))
                                p1TransitionState = targetState;
                        }
                        if (p1FinalCleanse)
                        {
                            // QuestThreshold owns the shared gate, retirement and second form.
                            await QuestThreshold(runner, bossId, boss);
                            await CleanupPhase1(runner);
                            return;
                        }
                    }
                }
                if (!phases.Active)
                {
                    await EnsurePietyAlly(runner, bossId, boss.Level, pos);
                    if (p1ShieldApplied)
                    {
                        if (p1PietyAllyId != 0)
                        {
                            phases.DamageTakenPercent = 100;
                            SetInvulnerable(runner, bossId, boss, false, MalachaiInvulnBuff);
                            p1ShieldApplied = false;
                            p1AllySpawnFailedSince = double.NaN;
                        }
                        else
                        {
                            if (double.IsNaN(p1AllySpawnFailedSince)) p1AllySpawnFailedSince = now;
                            else if (now - p1AllySpawnFailedSince >= PhaseSpawnWatchdogSeconds)
                            {
                                p1AllySpawnFailedSince = double.NaN;
                                phases.DamageTakenPercent = 100;
                                SetInvulnerable(runner, bossId, boss, false, MalachaiInvulnBuff);
                                p1ShieldApplied = false;
                                Console.WriteLine($"[gateway] Malachai P1: Piety ally spawn failed; shield cleared");
                            }
                        }
                    }
                    else p1AllySpawnFailedSince = double.NaN;
                }
            }

            target ??= FindNearestTarget(runner, pos, now, maxRange: 120, awakeId: bossId);
            if (target is null) return;

            if (!isCoreMap && p1TransitionState < 3)
            {
                if (await SetMonsterTransition(runner, bossId, boss, 3, "[Malachai] P1 Transitionable → 3 (emerge)"))
                    p1TransitionState = 3;
            }
            if (!p1Initialized)
            {
                p1Initialized = true;
                nextRuneAt = now + 5;
                nextTriBombAt = now + 9;
                nextTeleportSlamAt = now + 13;
                nextAddAt = now + 11;
            }

            if (now >= nextRuneAt)
            {
                nextRuneAt = now + 9;
                await CastRuneCluster(runner, target.Walk.Position(now), count: 3, now);
            }
            if (now >= nextTriBombAt)
            {
                nextTriBombAt = now + 11;
                await CastTriBomb(runner, bossId, boss, target.Walk.Position(now), now);
            }
            if (!p1ShieldApplied && now >= nextTeleportSlamAt)
            {
                nextTeleportSlamAt = now + 13;
                await CastTeleportSlam(runner, bossId, boss, target.Walk.Position(now), now);
            }
            if (now >= nextAddAt)
            {
                nextAddAt = now + 14;
                int livingWorms = 0;
                foreach (uint id in p1Adds)
                    if (id != p1PietyCorruptedId && id != p1PietyAllyId
                        && runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m))
                        livingWorms++;
                if (livingWorms < 5)
                {
                    var rng = AreaRng(runner);
                    var spot = bloodWormSpawners.Count > 0
                        ? bloodWormSpawners[rng.Next(bloodWormSpawners.Count)]
                        : RingSpot(runner, pos, rng.NextDouble() * Math.Tau, 18);
                    await SpawnAdd(runner, BloodWorm, boss.Level, spot, bossId, p1Adds,
                        ownedCurrent: () => !stopped && !p1Cleaned);
                }
            }
        }

        async Task EnsurePietyAlly(Player runner, uint bossId, byte level, (int X, int Y) pos)
        {
            if (p1PietyAllyId != 0 && runner.Area.Monsters.ContainsKey(p1PietyAllyId)) return;
            string variety = isCoreMap ? MapPietyAlly : PietyAlly;
            uint existingId = 0;
            SpawnedMonster? preplaced = null;
            foreach (var pair in runner.Area.Monsters)
            {
                if (pair.Value.Variety?.Id == variety && Alive(pair.Value))
                {
                    existingId = pair.Key;
                    preplaced = pair.Value;
                    break;
                }
            }
            if (preplaced is not null)
            {
                p1PietyAllyId = existingId;
                p1Adds.Add(p1PietyAllyId);
                SetInvulnerable(runner, p1PietyAllyId, preplaced, true);
                runner.Area.Buffs.Set(p1PietyAllyId, new(PietyAllyBeamBuff, p1PietyAllyId));
                await SetMonsterTransition(runner, p1PietyAllyId, preplaced, 2, "[Malachai] PietyMalachaiAlly Transitionable → 2");
                return;
            }
            var allySpot = pietyPlacement ?? RingSpot(runner, pos, 0.5, 16);
            p1PietyAllyId = await SpawnAdd(runner, variety, level, allySpot, bossId, p1Adds,
                friendly: true, rarity: MonsterRarity.Unique, ownedCurrent: () => !stopped && !p1Cleaned);
            if (p1PietyAllyId != 0 && runner.Area.Monsters.TryGetValue(p1PietyAllyId, out var ally))
            {
                SetInvulnerable(runner, p1PietyAllyId, ally, true);
                runner.Area.Buffs.Set(p1PietyAllyId, new(PietyAllyBeamBuff, p1PietyAllyId));
                await SetMonsterTransition(runner, p1PietyAllyId, ally, 2, "[Malachai] PietyMalachaiAlly Transitionable → 2");
            }
        }


        async Task EnsureMalachaiGroundHole(Player runner)
        {
            if (isCoreMap || groundHoleId != 0 || groundHolePlacement is not { } at) return;
            if (QuestObjectTypes.Find(MalachaiGroundHoleType) is not { } info || !QuestObject.CanSerialize(info.Components)) return;
            string key = $"MalachaiProp/{MalachaiGroundHoleType}:{at.X},{at.Y}";
            var scenes = runner.Instance.World.SceneObjects;
            if (scenes.TryGetValue(key, out var existing) && existing.Id != 0
                && string.Equals(existing.Type, MalachaiGroundHoleType, StringComparison.Ordinal))
            {
                groundHoleId = existing.Id;
                return;
            }
            uint id = runner.TakeObjectId();
            string? model = info.OwnModel ? null : (string.IsNullOrEmpty(at.Model) ? info.Model : at.Model);
            var obj = new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, model, TransitionState: 1);
            byte[] blob = obj.Blob();
            if (await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(MalachaiGroundHoleType), blob),
                $"0x02bb MalachaiGroundHole 0x{id:x} state=1 at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
            {
                groundHoleId = id;
                scenes[key] = (id, MalachaiGroundHoleType, obj);
            }
        }

        async Task AdvanceP2Transition(Player runner, uint bossId, SpawnedMonster boss, int state, string what)
        {
            if (state > p2PendingTransitionState)
                p2PendingTransitionState = state;
            if (boss.Variety is not { } variety) return;
            int target = p2PendingTransitionState;
            if (target <= p2TransitionState) return;
            byte declaredStates = variety.TransitionStates;
            byte visual = Phase2VisualState(declaredStates, Math.Min(8, target));
            // Hearts still advance the encounter's logical state when this variant has no corresponding visual.
            if (p2TransitionState > 0 && Phase2VisualState(declaredStates, Math.Min(8, p2TransitionState)) == visual)
            {
                p2TransitionState = target;
                return;
            }
            if (await SetMonsterTransition(runner, bossId, boss, visual, $"[Malachai] P2 Transitionable → {visual} ({what})"))
                p2TransitionState = target;
        }

        async Task CommitPhase1Progression(Player runner)
        {
            if (isCoreMap || p1ProgressionCommitted) return;
            bool allCommitted = true;
            foreach (var member in ActivePlayers(runner))
            {
                if (!CanReceiveQuestProgress(member)) continue;
                if (ClientHasQuestFlag(member, "a4q1-PietySacrifice")) continue;
                try
                {
                    await SetQuestFlags(member, ["a4q1-PietySacrifice"]);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    allCommitted = false;
                    if (ServerTrace.Packets) Console.WriteLine($"[gateway] Malachai P1 PietySacrifice for {member.Connection.Remote}: {ex.Message}");
                }
                if (CanReceiveQuestProgress(member) && !ClientHasQuestFlag(member, "a4q1-PietySacrifice"))
                    allCommitted = false;
            }
            if (allCommitted) p1ProgressionCommitted = true;
        }

        async Task CleanupPhase1(Player runner)
        {
            // Commit progression for every eligible player in the area before and independently of fallible visual sends.
            await CommitPhase1Progression(runner);

            bool visualsOk = true;
            try
            {
                if (p1BossId != 0 && runner.Area.Monsters.TryGetValue(p1BossId, out var b))
                {
                    if (!isCoreMap && p1TransitionState < 5)
                    {
                        if (await SetMonsterTransition(runner, p1BossId, b, 5, "[Malachai] P1 Transitionable → 5 (retreat)"))
                            p1TransitionState = 5;
                    }
                    SetInvulnerable(runner, p1BossId, b, false, MalachaiInvulnBuff);
                }
                bool playedPietyAudio = false;
                if (p1PietyAllyId != 0)
                {
                    if (runner.Area.Monsters.TryGetValue(p1PietyAllyId, out var ally) && Alive(ally))
                    {
                        await SetMonsterTransition(runner, p1PietyAllyId, ally, 3, "[Malachai] PietyMalachaiAlly Transitionable → 3 (impaled)");
                        await Send(runner, InstanceNpcs.TextAudio(p1PietyAllyId, 108, 583),
                            "0x01c7 PietyMalachaiDeath1 (NPCTextAudio 583) on P1 retreat");
                        playedPietyAudio = true;
                    }
                    runner.Area.Buffs.Clear(p1PietyAllyId, PietyAllyBeamBuff, p1PietyAllyId);
                }
                if (!isCoreMap && !playedPietyAudio)
                    await Send(runner, InstanceNpcs.TextAudio(p1BossId != 0 ? p1BossId : runner.Id, 108, 583),
                        "0x01c7 PietyMalachaiDeath1 (NPCTextAudio 583) on P1 retreat");
                if (groundHoleId != 0 && QuestObjectTypes.Find(MalachaiGroundHoleType) is { } ghInfo && QuestObject.TransitionableIndex(ghInfo.Components) is int ghIdx and >= 0)
                    await SendWorldRecord(runner, groundHoleId, InstanceEntities.TransitionableUpdate(groundHoleId, (byte)ghIdx, 2),
                        "[Malachai] MalachaiGroundHole Transitionable → 2");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                visualsOk = false;
                if (ServerTrace.Packets) Console.WriteLine($"[gateway] Malachai P1 cleanup visuals: {ex.Message}");
            }

            if (triBombDaemons.Count > 0)
            {
                await RetireMonsters(runner, triBombDaemons);
                triBombDaemons.Clear();
            }
            await RetireMonsters(runner, p1Adds);
            p1Adds.Clear();
            p1PietyCorruptedId = 0;
            p1PietyAllyId = 0;
            p1PietySpawnFailedSince = double.NaN;
            p1AllySpawnFailedSince = double.NaN;
            await ClearRunes(runner);
            bursts.RemoveAll(b => b.SourceId == p1BossId);
            if (visualsOk)
            {
                p1Cleaned = true;
                Console.WriteLine("[gateway] Malachai P1: retreated into the Black Core");
            }
        }

        async Task StepPhase2(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            bool bossRebound = syncedP2BossId != bossId;
            p2BossId = bossId;
            syncedP2BossId = bossId;
            var phases = boss.LifePhases ??= Phases(areaId, MalachaiP2) ?? new([75, 50, 25]);
            var pos = boss.Walk.Position(now);

            // Re-sync from the persisted gate after a reload/re-entry: an active heart phase must keep its
            // completed count and active index so a missing heart cannot leave the boss immune forever.
            if (p2HeartsCompleted > phases.Completed)
            {
                // A replacement can still be gated on a heart this fight has already finished.
                phases.Cancel();
                AdvancePhases(phases, p2HeartsCompleted);
            }
            p2HeartsCompleted = phases.Completed;
            if (phases.Active) activeHeartIndex = phases.Completed;
            else if (activeHeartIndex < phases.Completed) activeHeartIndex = -1;

            if (!p2Initialized || bossRebound)
            {
                // Both the displayed state and any failed send belonged to the old object. Derive the new
                // target from the encounter: emerge (3), then expose (4/6/8) and destroy (5/7/9) each heart.
                p2TransitionState = p2PendingTransitionState = 0;
                if (activeHeartIndex is >= 0 and < 3)
                    heartExposed[activeHeartIndex] = false;
                if (!p2Initialized)
                {
                    p2Initialized = true;
                    if (p2HeartsCompleted == 0 && activeHeartIndex < 0)
                        await AdvanceP2Transition(runner, bossId, boss, 2, "intro");
                    nextRuneAt = now + 4.5;
                    nextTriBombAt = now + 8;
                    nextTeleportSlamAt = now + 11;
                    nextAddAt = now + 10;
                }
                int targetState = activeHeartIndex >= 0 ? 4 + activeHeartIndex * 2 : 3 + p2HeartsCompleted * 2;
                await AdvanceP2Transition(runner, bossId, boss, targetState, "sync");
                // Keep a known active heart's id until the death check below, even if its corpse
                // has already left the area. Only a never-spawned active heart needs replacement.
                await EnsureRemainingHearts(runner, bossId, boss, pos, keepActive: true);
                if (activeHeartIndex is >= 0 and < 3)
                {
                    if (!boss.LifePhases.Active)
                        boss.LifePhases.Begin(0, 1);
                    SetInvulnerable(runner, bossId, boss, true, MalachaiInvulnBuff);
                    await ActivateHeart(runner, bossId, boss, activeHeartIndex, pos);
                }
                else
                {
                    SetInvulnerable(runner, bossId, boss, false, MalachaiInvulnBuff);
                }
                Console.WriteLine($"[gateway] Malachai P2: Black Core synced for 0x{bossId:x} ({p2HeartsCompleted}/3 hearts done)");
            }
            else if (p2PendingTransitionState > p2TransitionState)
                await AdvanceP2Transition(runner, bossId, boss, p2PendingTransitionState, "pending retry");

            if (phases.Active && activeHeartIndex is >= 0 and < 3)
            {
                uint hid = heartIds[activeHeartIndex];
                if (hid == 0)
                {
                    if (double.IsNaN(p2HeartSpawnFailedSince)) p2HeartSpawnFailedSince = now;
                    if (now - p2HeartSpawnFailedSince >= PhaseSpawnWatchdogSeconds)
                    {
                        p2HeartSpawnFailedSince = double.NaN;
                        activeHeartIndex = -1;
                        SetInvulnerable(runner, bossId, boss, false, MalachaiInvulnBuff);
                        phases.Finish();
                        p2HeartsCompleted = phases.Completed;
                        Console.WriteLine($"[gateway] Malachai P2: BeastHeart spawn failed; phase {p2HeartsCompleted}/3 skipped; Malachai vulnerable");
                        return;
                    }
                    await EnsureRemainingHearts(runner, bossId, boss, pos);
                    await ActivateHeart(runner, bossId, boss, activeHeartIndex, pos);
                    if (heartIds[activeHeartIndex] != 0) p2HeartSpawnFailedSince = double.NaN;
                    return;
                }
                else
                {
                    p2HeartSpawnFailedSince = double.NaN;
                    if (!runner.Area.Monsters.TryGetValue(hid, out var hm) || !Alive(hm))
                    {
                        int finishedIndex = activeHeartIndex;
                        heartIds[finishedIndex] = 0;
                        heartExposed[finishedIndex] = false;
                        heartAddsSpawned[finishedIndex] = false;
                        heartAddsSpawnedCount[finishedIndex] = 0;
                        activeHeartIndex = -1;
                        SetInvulnerable(runner, bossId, boss, false, MalachaiInvulnBuff);
                        phases.Finish();
                        p2HeartsCompleted = phases.Completed;
                        if (runner.Area.Monsters.TryGetValue(hid, out var deadHeart))
                            await SetMonsterTransition(runner, hid, deadHeart, 3, $"[Malachai] BeastHeart{finishedIndex + 1} destroyed");
                        await AdvanceP2Transition(runner, bossId, boss, 5 + finishedIndex * 2, $"Heart {finishedIndex + 1} destroyed");
                        Console.WriteLine($"[gateway] Malachai P2: Heart {p2HeartsCompleted}/3 destroyed; Malachai vulnerable");
                    }
                    else if (!heartExposed[activeHeartIndex] || !heartAddsSpawned[activeHeartIndex])
                    {
                        await ActivateHeart(runner, bossId, boss, activeHeartIndex, pos);
                    }
                }
            }

            uint beforeHeal = boss.Life;
            if (BeginHeart(boss, phases, isCoreMap))
            {
                activeHeartIndex = phases.Completed;
                heartExposed[activeHeartIndex] = false;
                heartAddsSpawned[activeHeartIndex] = false;
                heartAddsSpawnedCount[activeHeartIndex] = 0;
                p2HeartSpawnFailedSince = double.NaN;
                SetInvulnerable(runner, bossId, boss, true, MalachaiInvulnBuff);
                if (boss.Life != beforeHeal)
                    await SendWorldRecord(runner, bossId, InstanceProtocol.LifeUpdate(bossId, boss.Life),
                        $"[Malachai] BeastHeart{activeHeartIndex + 1} restores life to {boss.Life}/{boss.MaxLife}");
                await EnsureRemainingHearts(runner, bossId, boss, pos);
                await ActivateHeart(runner, bossId, boss, activeHeartIndex, pos);
            }

            var target = FindNearestTarget(runner, pos, now, maxRange: 135, awakeId: bossId);
            if (target is null) return;

            if (now >= nextRuneAt)
            {
                nextRuneAt = now + 7.5;
                await CastRuneCluster(runner, target.Walk.Position(now), count: 4, now);
            }
            if (now >= nextTriBombAt)
            {
                nextTriBombAt = now + 10;
                await CastTriBomb(runner, bossId, boss, target.Walk.Position(now), now);
            }
            if (!phases.Active && now >= nextTeleportSlamAt)
            {
                nextTeleportSlamAt = now + 12;
                await CastTeleportSlam(runner, bossId, boss, target.Walk.Position(now), now);
            }
        }

        // Campaign HP thresholds 75/50/25% heal Malachai to 100/75/50% when each BeastHeart phase opens.
        // Rebinding an already active heart must not pay it twice.
        static bool BeginHeart(SpawnedMonster boss, LifePhaseGate phases, bool coreMap)
        {
            if (!phases.Begin(boss.Life, boss.MaxLife)) return false;
            if (!coreMap)
            {
                int pct = phases.Completed switch { 0 => 100, 1 => 75, _ => 50 };
                uint target = (uint)Math.Min(boss.MaxLife, (ulong)boss.MaxLife * (uint)pct / 100);
                if (target > boss.Life) boss.Life = target;
            }
            return true;
        }

        async Task EnsureRemainingHearts(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) center,
            bool keepActive = false)
        {
            for (int i = p2HeartsCompleted; i < 3; i++)
            {
                if (heartIds[i] != 0 && (keepActive && i == activeHeartIndex
                    || runner.Area.Monsters.TryGetValue(heartIds[i], out var existing) && Alive(existing)))
                    continue;
                uint adopted = 0;
                foreach (var pair in runner.Area.Monsters)
                {
                    if (pair.Value.Variety?.Id == BeastHearts[i] && Alive(pair.Value) && Array.IndexOf(heartIds, pair.Key) < 0)
                    {
                        adopted = pair.Key;
                        break;
                    }
                }
                if (adopted != 0)
                {
                    heartIds[i] = adopted;
                    continue;
                }
                var spot = heartPlacements[i] ?? RingSpot(runner, center, i * (Math.Tau / 3.0), 32);
                uint hid = await SpawnAdd(runner, BeastHearts[i], boss.Level, spot, bossId,
                    entranceGrace: true, rarity: MonsterRarity.Unique, ownedCurrent: () => !stopped && !p2Cleaned);
                heartIds[i] = hid;
                if (hid != 0 && runner.Area.Monsters.TryGetValue(hid, out var hm))
                {
                    SetInvulnerable(runner, hid, hm, true, MalachaiInvulnBuff);
                    await SetMonsterTransition(runner, hid, hm, 1);
                }
            }
        }

        async Task ActivateHeart(Player runner, uint bossId, SpawnedMonster boss, int index, (int X, int Y) center)
        {
            uint hid = heartIds[index];
            if (hid == 0) return;
            if (!runner.Area.Monsters.TryGetValue(hid, out var hm) || !Alive(hm))
                return;

            if (!heartExposed[index])
            {
                hm.EntranceGrace = false;
                SetInvulnerable(runner, hid, hm, false, MalachaiInvulnBuff);
                bool heartTransitioned = await SetMonsterTransition(runner, hid, hm, 2, $"[Malachai] BeastHeart{index + 1} exposed");
                await AdvanceP2Transition(runner, bossId, boss, 4 + index * 2, $"Heart {index + 1} exposed");
                if (heartTransitioned)
                {
                    heartExposed[index] = true;
                    Console.WriteLine($"[gateway] Malachai P2: Heart {index + 1}/3 (0x{hid:x}) activated; Malachai shielded");
                }
            }

            if (heartAddsSpawned[index]) return;
            var rng = AreaRng(runner);
            int living = 0;
            foreach (uint id in p2Adds)
                if (runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m))
                    living++;
            int remaining = Math.Min(2 - heartAddsSpawnedCount[index], 6 - living);
            if (remaining <= 0)
            {
                heartAddsSpawned[index] = true;
                return;
            }
            int spawnedNow = 0;
            for (int i = 0; i < remaining; i++)
            {
                var spot = flayedSpawners.Count > 0
                    ? flayedSpawners[rng.Next(flayedSpawners.Count)]
                    : RingSpot(runner, center, rng.NextDouble() * Math.Tau, 24);
                string addType = ((heartAddsSpawnedCount[index] + spawnedNow) & 1) == 0 ? FlayedMale : FlayedFemale;
                if (await SpawnAdd(runner, addType, boss.Level, spot, bossId, p2Adds,
                    ownedCurrent: () => !stopped && !p2Cleaned) != 0)
                    spawnedNow++;
            }
            heartAddsSpawnedCount[index] += spawnedNow;
            if (heartAddsSpawnedCount[index] >= 2 || living + spawnedNow >= 6)
                heartAddsSpawned[index] = true;
        }

        async Task CastRuneCluster(Player runner, (int X, int Y) aim, int count, double now)
        {
            if (runes.Count >= 12) return;
            var rng = AreaRng(runner);
            for (int i = 0; i < count; i++)
            {
                double angle = rng.NextDouble() * Math.Tau;
                double dist = 4 + rng.NextDouble() * 16;
                var spot = RingSpot(runner, aim, angle, dist);
                bool tooClose = false;
                for (int r = 0; r < runes.Count; r++)
                    if (Distance(runes[r].At, spot) < 4) { tooClose = true; break; }
                if (tooClose) continue;
                uint fx = await SpawnTimedEffect(runner, effects, spot, RuneTrapArt, now + 9.0, scale: 1.0f);
                runes.Add(new(fx, spot, now + 0.7, now + 8.5));
            }
        }

        async Task CastTriBomb(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) aim, double now)
        {
            var rng = AreaRng(runner);
            double baseAngle = rng.NextDouble() * Math.Tau;
            for (int i = 0; i < 3; i++)
            {
                var spot = RingSpot(runner, aim, baseAngle + i * (Math.Tau / 3.0), 10);
                await SpawnTimedEffect(runner, effects, spot, TriBombChargeArt, now + 2.0, scale: 1.1f);
                uint daemonId = await SpawnAdd(runner, MalachaiTriBombDaemonType, boss.Level, spot, bossId, triBombDaemons,
                    friendly: false, entranceGrace: false, MonsterRarity.Normal,
                    ownedCurrent: () => !stopped && !p2Cleaned, unrisen: null, scripted: true, onAdmitted: null);
                bursts.Add(new(now + 1.9, spot, 13, TriBombExplosionArt, DamageType.Fire, 1.45, bossId, boss, daemonId));
            }
        }

        async Task CastTeleportSlam(Player runner, uint bossId, SpawnedMonster boss, (int X, int Y) aim, double now)
        {
            var dest = WalkableNear(runner, aim);
            boss.Walk.Teleport(dest.X, dest.Y, now);
            await SendWorldRecord(runner, bossId, InstanceProtocol.Teleport(bossId, dest.X, dest.Y, worldZ: InstanceProtocol.FollowTerrainZ), null);
            await SpawnTimedEffect(runner, effects, dest, GroundSlamArt, now + 2.2, scale: 1.2f);
            bursts.Add(new(now + 1.4, dest, 15, GroundSlamArt, DamageType.Physical, 1.75, bossId, boss));
        }

        Player? FindNearestTarget(Player runner, (int X, int Y) origin, double now, double maxRange, uint? awakeId)
        {
            int memberCount = runner.Frames.MemberCount;
            if (memberCount <= 0) return null;
            if (memberCount == 1)
            {
                var single = runner.Frames.View;
                return IsValidTarget(single, runner.Instance, origin, now, maxRange, awakeId) ? single : null;
            }
            lock (trackedPlayers)
            {
                RefreshTrackedPlayersLocked(runner, memberCount);
                Player? best = null;
                double bestDist = maxRange;
                for (int i = 0; i < trackedPlayers.Count; i++)
                {
                    var p = trackedPlayers[i];
                    if (!IsValidTarget(p, runner.Instance, origin, now, maxRange, awakeId)) continue;
                    double d = Distance(origin, p.Walk.Position(now));
                    if (d <= bestDist)
                    {
                        bestDist = d;
                        best = p;
                    }
                }
                return best;
            }
        }

        void RefreshTrackedPlayersLocked(Player runner, int memberCount)
        {
            bool valid = trackedPlayers.Count == memberCount;
            if (valid)
            {
                var instance = runner.Instance;
                for (int i = 0; i < trackedPlayers.Count; i++)
                {
                    var p = trackedPlayers[i];
                    if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent || !ReferenceEquals(p.Instance, instance))
                    {
                        valid = false;
                        break;
                    }
                }
            }
            if (valid) return;
            trackedPlayers.Clear();
            foreach (var p in runner.Frames.Players())
                trackedPlayers.Add(p);
        }

        static bool IsValidTarget(Player? p, InstanceState instance, (int X, int Y) origin, double now, double maxRange, uint? awakeId)
        {
            if (p is null || p.Closed || p.LeavingArea || !p.Connection.PlayerSent || !ReferenceEquals(p.Instance, instance))
                return false;
            if (p.PlayerLife == 0 || p.Paused || InGracePeriod(p))
                return false;
            if (awakeId is uint mid && (!MonsterShown(p, mid) || MonsterAsleep(p, mid)))
                return false;
            return Distance(origin, p.Walk.Position(now)) <= maxRange;
        }

        void FillActiveHazardPlayers(Player runner)
        {
            activePlayersBuf.Clear();
            int memberCount = runner.Frames.MemberCount;
            if (memberCount <= 0) return;
            if (memberCount == 1)
            {
                var single = runner.Frames.View;
                if (single is not null && !single.Closed && !single.LeavingArea && single.Connection.PlayerSent
                    && ReferenceEquals(single.Instance, runner.Instance)
                    && single.PlayerLife > 0 && !single.Paused && !InGracePeriod(single))
                    activePlayersBuf.Add(single);
                return;
            }
            lock (trackedPlayers)
            {
                RefreshTrackedPlayersLocked(runner, memberCount);
                for (int i = 0; i < trackedPlayers.Count; i++)
                {
                    var p = trackedPlayers[i];
                    if (!p.Closed && !p.LeavingArea && p.Connection.PlayerSent
                        && ReferenceEquals(p.Instance, runner.Instance)
                        && p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p))
                        activePlayersBuf.Add(p);
                }
            }
        }

        async Task StepRunesAndBursts(Player runner, double now)
        {
            FillActiveHazardPlayers(runner);
            for (int i = runes.Count - 1; i >= 0; i--)
            {
                var r = runes[i];
                bool expired = now >= r.ExpiresAt;
                bool stepped = false;
                if (now >= r.ArmedAt)
                {
                    for (int j = 0; j < activePlayersBuf.Count; j++)
                        if (Distance(activePlayersBuf[j].Walk.Position(now), r.At) <= 6) { stepped = true; break; }
                }
                if (!expired && !stepped) continue;
                runes.RemoveAt(i);
                for (int e = effects.Count - 1; e >= 0; e--)
                    if (effects[e].Id == r.EffectId) effects.RemoveAt(e);
                await SendWorldRemoval(runner, r.EffectId, null);
                if (stepped)
                {
                    await SpawnTimedEffect(runner, effects, r.At, RuneExplosionArt, now + 1.1, scale: 1.3f);
                    uint srcId = p2BossId != 0 && runner.Area.Monsters.ContainsKey(p2BossId) ? p2BossId : p1BossId;
                    if (srcId != 0 && runner.Area.Monsters.TryGetValue(srcId, out var src))
                    {
                        var atk = ElementalSpellAttack(src, DamageType.Fire, 1.25, radius: 11);
                        for (int j = 0; j < activePlayersBuf.Count; j++)
                            await ArenaHazards.Hit(activePlayersBuf[j], srcId, src, atk, at => Distance(at, r.At) <= 11, () => !stopped);
                    }
                }
            }

            for (int i = bursts.Count - 1; i >= 0; i--)
            {
                var b = bursts[i];
                if (now < b.At) continue;
                bursts.RemoveAt(i);
                if (b.DaemonId != 0 && triBombDaemons.Remove(b.DaemonId))
                    await RetireMonsters(runner, [b.DaemonId]);
                if (!Alive(b.Source)) continue;
                await SpawnTimedEffect(runner, effects, b.Spot, b.BurstAo, now + 1.2, scale: 1.2f);
                var atk = b.Element == DamageType.Physical
                    ? PhysicalAttack(b.Source, b.Scale, b.Radius)
                    : ElementalSpellAttack(b.Source, b.Element, b.Scale, b.Radius);
                for (int j = 0; j < activePlayersBuf.Count; j++)
                    await ArenaHazards.Hit(activePlayersBuf[j], b.SourceId, b.Source, atk, at => Distance(at, b.Spot) <= b.Radius, () => !stopped);
            }
        }

        async Task ClearRunes(Player runner)
        {
            for (int i = runes.Count - 1; i >= 0; i--)
            {
                uint effectId = runes[i].EffectId;
                for (int e = effects.Count - 1; e >= 0; e--)
                    if (effects[e].Id == effectId) effects.RemoveAt(e);
                await SendWorldRemoval(runner, effectId, null);
            }
            runes.Clear();
        }


        // The campaign's exit portal (MalachaiDeathPortal) appears about 18 s of area time after P2 falls. The
        // deadline is instance-owned so cleanup failures, re-entry or wall-clock pauses cannot strand the party;
        // each viewer is reconciled independently on tick and entry.
        async Task CleanupPhase2(Player runner)
        {
            InstanceState? instance = runner.Instance;
            if (instance is not null && !isCoreMap) RecordDeathPortalDeadline(instance, AreaTime(runner));
            p2HeartSpawnFailedSince = double.NaN;
            activeHeartIndex = -1;
            if (p2BossId != 0 && runner.Area.Monsters.TryGetValue(p2BossId, out var b))
                SetInvulnerable(runner, p2BossId, b, false, MalachaiInvulnBuff);
            uint[] activeHearts = heartIds.Where(id => id != 0).ToArray();
            if (activeHearts.Length > 0)
            {
                await RetireMonsters(runner, activeHearts);
                Array.Clear(heartIds);
                Array.Clear(heartExposed);
                Array.Clear(heartAddsSpawned);
                Array.Clear(heartAddsSpawnedCount);
            }
            if (p2Adds.Count > 0)
            {
                await RetireMonsters(runner, p2Adds);
                p2Adds.Clear();
            }
            if (triBombDaemons.Count > 0)
            {
                await RetireMonsters(runner, triBombDaemons);
                triBombDaemons.Clear();
            }
            await ClearRunes(runner);
            bursts.Clear();
            await ClearAllEffects(runner, effects);
            if (instance is not null && !isCoreMap) RecordDeathPortalDeadline(instance, AreaTime(runner));
            p2Cleaned = true;
            if (ServerTrace.Packets) Console.WriteLine("[gateway] Malachai P2: defeated; Black Core hearts and hazards cleared");
        }
    }
}
