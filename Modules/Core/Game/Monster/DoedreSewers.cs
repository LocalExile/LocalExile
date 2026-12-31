using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>The campaign cauldron encounter; the map variants have independent scripts.</summary>
public static class DoedreSewers
{
    public const string Boss = "Metadata/Monsters/Doedre/DoedreSewers";
    internal const string Area = "2_8_2_2", Objects = "Metadata/Monsters/Doedre/DoedreSewer/";
    const string Art = "Metadata/Effects/Spells/monsters_effects/act8/Doedre/";
    const string PhaseKey = "DoedreSewers";
    const int Melee = 406, Wand = 6437, Burst = 6440, Warp = 6447, Emerge = 6742, Drain = 6743;
    static readonly int[] Effects = [Melee, Warp, Drain, Wand, Burst, Emerge];
    static readonly string[] Colours = ["Red", "Purple", "Green"];
    static readonly Store<InstanceState, Fight> Fights = new();
    static readonly Store<Player, Exposure> Exposures = new();
    static readonly RuleTable<InstanceState, CompletedRestore> RestoredCompleted = new();
    static string SavedPhaseFlag(int p) => Quests.InstanceFlag($"{PhaseKey}-colour-{p}");
    static readonly string FinishedFlag = Quests.InstanceFlag($"{PhaseKey}-finished");

    sealed class CompletedRestore { public bool Done; }
    static string SceneObjectKey(string type, int x, int y) => $"DoedreScene/{type}:{x},{y}";

    sealed class Exposure
    {
        public int Red, Green, Purple;
        public readonly ushort[] Buffs = new ushort[4];
        public double Dps, NextStack;
    }
    public static bool IsBoss(MonsterCatalog.Variety? v) => v?.Id == Boss;
    public static byte[] HazardAnimation(uint objectId, uint clip) => InstanceProtocol.AnimationUpdate(objectId, 0, clip, 1);
    public static StateMachineData? StartStates(MonsterCatalog.Variety v) => IsBoss(v)
        ? v.StateMachine?.Set("disable_life_bar", 1).Set("boss_life_bar", 0) : null;
    static ushort Skill(int effect) => (ushort)(0x4000 + Array.IndexOf(Effects, effect));
    public static Dictionary<uint, int> PlayerStats(Player c, Dictionary<uint, int> stats)
    {
        if (!Exposures.TryGetValue(c, out var e)) return stats;
        void Add(uint name, int value) { if (value != 0 && name is var k) stats[k] = stats.GetValueOrDefault(k) + value; }
        Add(Stat.BaseDamageTakenPlusPct, 10 * e.Red);
        Add(Stat.DoedreAuraDamagePlusPctFinal, -7 * e.Green);
        Add(Stat.ActionSpeedMinusPct, 7 * e.Purple);
        return stats;
    }
    public static double MinionDamageFactor(Player c) => Exposures.TryGetValue(c, out var e) ? Math.Max(0, 1 - .07 * e.Green) : 1;
    public static IReadOnlyList<GrantedSkill>? SkillsFor(Player c, MonsterCatalog.Variety v, byte level, int phase = 0)
    {
        if (!IsBoss(v)) return null;
        var catalog = Game.SkillsFor(c);
        return [.. Effects.Select(effect => catalog.FindByRow(Skill(effect), effect, catalog.MaxLevelAt(effect, level),
            WithBehaviourVariation(c, effect, Attack(c, v, level, effect, phase).InPlaceSkillStats()))).OfType<GrantedSkill>()];
    }
    static MonsterAttack Attack(Player c, MonsterCatalog.Variety v, byte level, int effect, int phase)
    {
        var catalog = Game.SkillsFor(c); int l = catalog.MaxLevelAt(effect, level);
        var (min, max) = Monsters.BaseDamage(v, level) ?? (1, 1);
        bool spell = effect != Melee;
        var damage = spell ? catalog.HitDamage(effect, l) : DamagePacket.Of(DamageType.Physical, min, max);
        double seconds = effect == Melee ? v.AttackMs / 1000d : catalog.CastTimeMs(effect) / 1000d;
        if (effect is not (Drain or Emerge)) { if (phase == 1) seconds /= 1.5; if (phase == 2) damage = damage.Scale(1.5); }
        return new(Skill(effect), Math.Max(.1, seconds), effect == Melee ? v.AttackRange : 85, damage) { Spell = spell, Scripted = true };
    }
    public static async Task Leaving(Player c) => await Clear(c);
    static async Task Refresh(Player c)
    {
        c.Pools = PoolsFor(c, c.Pools.Level); c.ApplyMovementSpeed();
        // The effluents' stacks reach stats through PlayerStatSources: without the mark a frame-built graph keeps the old values.
        MarkPlayerStats(c, PlayerStatStep.Sources);
        await SendPlayerStatSnapshot(c, () => PlayerStatsOffFrames(c), null);
    }
    static async Task Clear(Player c)
    {
        if (!Exposures.TryGetValue(c, out var e)) return;
        if (e.Red == 0 && e.Green == 0 && e.Purple == 0 && e.Dps == 0 && e.Buffs.All(b => b == 0)) return;
        c.Degens[e] = 0;
        e.Dps = 0; e.Red = e.Green = e.Purple = 0; e.NextStack = 0;
        for (int i = 0; i < e.Buffs.Length; i++)
            if (e.Buffs[i] != 0)
            {
                e.Buffs[i] = 0;
                c.Area.Buffs.Clear(c.Id, EffluentRow(i));
            }
        if (!c.Closed && !c.LeavingArea) await Refresh(c);
    }
    // The effluents' stack rows (832-834) and the cloud's (25), on the player.
    static ushort EffluentRow(int index) => index < 3 ? (ushort)(832 + index) : (ushort)25;

    static async Task Stack(Player c, int phase)
    {
        if (c.Closed || c.LeavingArea || c.Paused || c.PlayerLife == 0 || InGracePeriod(c)) return;
        var e = Exposures.GetValue(c, _ => new());
        int index = phase == 0 ? 0 : phase == 2 ? 1 : 2;
        int old = index == 0 ? e.Red : index == 1 ? e.Green : e.Purple;
        int count = Math.Min(10, old + 1); if (old == count) return;
        if (index == 0) e.Red = count; else if (index == 1) e.Green = count; else e.Purple = count;
        e.Buffs[index] = 1;
        c.Area.Buffs.Set(c.Id, new(EffluentRow(index), Stacks: (ushort)count));
        await Refresh(c);
    }
    static async Task RefreshObserved(Player c, GameArea expectedArea)
    {
        if (c.Closed || c.LeavingArea || !ReferenceEquals(c.Area, expectedArea)) return;
        c.Pools = PoolsFor(c, c.Pools.Level);
        c.ApplyMovementSpeed();
        MarkPlayerStats(c, PlayerStatStep.Sources);
        if (Program.OutputEnded(c)) return;
        try { await SendPlayerStatSnapshot(c, () => PlayerStatsOffFrames(c), null); }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(c, ex)) { }
    }

    static void ScheduleRefreshOffDispose(Player c, GameArea expectedArea)
    {
        if (expectedArea.Driven)
        {
            expectedArea.Defer(current => _ = RefreshObserved(c, current));
            return;
        }
        var frames = c.Frames;
        Func<Task> run = () =>
        {
            if (c.Closed || c.LeavingArea || !ReferenceEquals(c.Area, expectedArea))
                return Task.CompletedTask;
            if (expectedArea.Driven)
            {
                expectedArea.Defer(current => _ = RefreshObserved(c, current));
                return Task.CompletedTask;
            }
            if (ReferenceEquals(frames.Area, expectedArea))
            {
                frames.RunOrDefer(expectedArea, current => _ = RefreshObserved(c, current));
                return Task.CompletedTask;
            }
            return RefreshObserved(c, expectedArea);
        };
        if (ExecutionContext.IsFlowSuppressed())
            _ = Task.Run(run);
        else
            using (ExecutionContext.SuppressFlow())
                _ = Task.Run(run);
    }

    static void ClearOnUnload(Player c)
    {
        if (!Exposures.TryGetValue(c, out var e)) return;
        var area = c.Area;
        void ClearInFrame(GameArea current, bool fromDispose)
        {
            bool changed = e.Red != 0 || e.Green != 0 || e.Purple != 0 || e.Dps != 0;
            c.Degens[e] = 0;
            e.Dps = 0; e.Red = e.Green = e.Purple = 0; e.NextStack = 0;
            for (int i = 0; i < e.Buffs.Length; i++)
                if (e.Buffs[i] != 0)
                {
                    e.Buffs[i] = 0;
                    changed = true;
                    current.Buffs.Clear(c.Id, EffluentRow(i));
                }
            if (changed && !c.Closed && !c.LeavingArea && ReferenceEquals(c.Area, current))
            {
                if (fromDispose) ScheduleRefreshOffDispose(c, current);
                else _ = RefreshObserved(c, current);
            }
        }
        if (area.Driven && !area.Owned) area.Defer(current => ClearInFrame(current, fromDispose: false));
        else ClearInFrame(area, fromDispose: true);
    }
    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in Fights) pair.Value.Stop();
            foreach (var pair in Exposures) ClearOnUnload(pair.Key);
        }
    }
    static bool IsDefeated(InstanceState instance) =>
        instance.HasState(FinishedFlag)
        || BruteDeath.HasDoedreDeathEvidence(instance)
        || instance.RememberedPosition("quest-npc-kill:" + Boss) is not null;

    static async Task EnsureCompletedScene(Player c)
    {
        var area = c.Area;
        var instance = c.Instance;
        bool SameContext() => CurrentGameWork && !c.Closed && !c.LeavingArea
            && ReferenceEquals(c.Area, area) && ReferenceEquals(c.Instance, instance);
        if (!SameContext() || !IsDefeated(instance)) return;
        instance.SetState(FinishedFlag);
        var restore = RestoredCompleted.GetOrCreateValue(instance);
        if (restore.Done) return;
        var placements = CampaignBossHelpers.AreaPlacements(c);
        bool allRestored = true;
        foreach (string name in new[] { "DoedreCauldronValve", "DoedreSewersCauldron", "DoedreSewerFaceDoor" })
            foreach (var at in placements.Of(Objects + name))
            {
                if (!SameContext()) return;
                var info = QuestObjectTypes.Find(at.Type) ?? (name == "DoedreSewerFaceDoor"
                    ? new QuestObjectTypes.Info(at.Type,
                        ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"],
                        3, 3, false, null) { OwnModel = false }
                    : null);
                if (info is null || !QuestObject.CanSerialize(info.Components)) continue;
                var placed = at;
                if (name == "DoedreCauldronValve" && ServerLevels.For(Area, c.Seed)?.RoomObjects
                    .FirstOrDefault(o => o.Type == at.Type && o.X == at.X && o.Y == at.Y) is { } roomValve)
                    placed = at with { Z = roomValve.Z };
                uint typeHash = InstanceEntities.ObjectTypeHash(placed.Type);
                if (name == "DoedreSewerFaceDoor")
                {
                    // DoedreSewerFaceDoor is absent from object_types; build with fallback info (matching Fight).
                    string gateKey = $"ArenaGate/{placed.Type}:{placed.X},{placed.Y}";
                    string? doorModel = info.OwnModel
                        ? null : (string.IsNullOrEmpty(placed.Model) ? info.Model : placed.Model);
                    var openDoor = new QuestObject(placed.X, placed.Y, info.Components, placed.Rotation, placed.Z,
                        doorModel, TransitionState: 3, Blocked: false);
                    if (instance.World.SceneObjects.TryGetValue(gateKey, out var existingGate)
                        && existingGate.Id != 0 && area.Objects.Has(existingGate.Id))
                    {
                        if (existingGate.Object.TransitionState != 3 || existingGate.Object.Blocked)
                        {
                            int trIdx = QuestObject.TransitionableIndex(info.Components);
                            var previousViewDoor = Program.ViewOf.Value;
                            Program.ViewOf.Value = null;
                            bool doorOk = true;
                            try
                            {
                                if (trIdx >= 0 && existingGate.Object.TransitionState != 3)
                                {
                                    var trBytes = InstanceEntities.TransitionableUpdate(
                                        existingGate.Id, (byte)trIdx, 3);
                                    doorOk &= await SendWorldRecord(c, existingGate.Id,
                                        () => SameContext() ? trBytes : null,
                                        "[Doedre] restore FaceDoor open");
                                    if (!SameContext()) return;
                                }
                                if (doorOk && existingGate.Object.Blocked)
                                {
                                    var blkBytes = InstanceEntities.BlockageUpdate(existingGate.Id, false);
                                    doorOk &= await SendWorldRecord(c, existingGate.Id,
                                        () => SameContext() ? blkBytes : null,
                                        "[Doedre] restore FaceDoor unblocked");
                                    if (!SameContext()) return;
                                }
                            }
                            finally { Program.ViewOf.Value = previousViewDoor; }
                            if (doorOk)
                            {
                                instance.World.SceneObjects[gateKey] = (existingGate.Id, placed.Type, openDoor);
                                area.Objects.ReplaceCreate(existingGate.Id,
                                    InstanceEntities.CreateObject(existingGate.Id, typeHash, openDoor.Blob()));
                            }
                            else allRestored = false;
                        }
                        continue;
                    }
                    if (!SameContext()) return;
                    uint doorId = c.TakeObjectId();
                    var previousViewCreate = Program.ViewOf.Value;
                    Program.ViewOf.Value = null;
                    bool doorCreated;
                    try
                    {
                        doorCreated = await SendWorldCreate(c, doorId,
                            () => SameContext()
                                ? InstanceEntities.CreateObject(doorId, typeHash, openDoor.Blob()) : null,
                            "[Doedre] restore completed FaceDoor", wake: true, awaitBirth: false);
                    }
                    finally { Program.ViewOf.Value = previousViewCreate; }
                    if (!SameContext()) return;
                    if (doorCreated) instance.World.SceneObjects[gateKey] = (doorId, placed.Type, openDoor);
                    else allRestored = false;
                    continue;
                }
                string key = SceneObjectKey(placed.Type, placed.X, placed.Y);
                byte targetState = name == "DoedreCauldronValve" ? (byte)3 : (byte)1;
                string? model = info.OwnModel ? null : placed.Model ?? info.Model;
                var qo = new QuestObject(
                    placed.X, placed.Y, info.Components, placed.Rotation, placed.Z, model, targetState);
                if (instance.World.SceneObjects.TryGetValue(key, out var existing)
                    && existing.Id != 0 && area.Objects.Has(existing.Id))
                {
                    if (existing.Object.TransitionState != targetState)
                    {
                        int trIdx = QuestObject.TransitionableIndex(info.Components);
                        bool updated = true;
                        if (trIdx >= 0)
                        {
                            var previousViewUpdate = Program.ViewOf.Value;
                            Program.ViewOf.Value = null;
                            try
                            {
                                var trBytes = InstanceEntities.TransitionableUpdate(
                                    existing.Id, (byte)trIdx, targetState);
                                updated = await SendWorldRecord(c, existing.Id,
                                    () => SameContext() ? trBytes : null,
                                    $"[Doedre] restore completed {name} state {targetState}");
                            }
                            finally { Program.ViewOf.Value = previousViewUpdate; }
                            if (!SameContext()) return;
                        }
                        if (updated)
                        {
                            instance.World.SceneObjects[key] = (existing.Id, placed.Type, qo);
                            area.Objects.ReplaceCreate(existing.Id,
                                InstanceEntities.CreateObject(existing.Id, typeHash, qo.Blob()));
                        }
                        else allRestored = false;
                    }
                    continue;
                }
                if (!SameContext()) return;
                uint objId = c.TakeObjectId();
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = null;
                bool created;
                try
                {
                    created = await SendWorldCreate(c, objId,
                        () => SameContext() ? InstanceEntities.CreateObject(objId, typeHash, qo.Blob()) : null,
                        $"[Doedre] restore completed {name}", wake: true, awaitBirth: false);
                }
                finally { Program.ViewOf.Value = previousView; }
                if (!SameContext()) return;
                if (created) instance.World.SceneObjects[key] = (objId, placed.Type, qo);
                else allRestored = false;
            }
        if (allRestored && SameContext()) restore.Done = true;
    }

    public static async Task Tick(Player c)
    {
        if (c.Layout.Id != Area || !c.Connection.PlayerSent || c.Closed || c.LeavingArea) return;
        if (c.PlayerLife == 0) await Clear(c);
        if (!Fights.TryGetValue(c.Instance, out var fight))
        {
            var found = c.Area.Monsters.FirstOrDefault(p => IsBoss(p.Value.Variety));
            if (found.Value is null)
            {
                if (IsDefeated(c.Instance) && IsMonsterRunner(c))
                    await EnsureCompletedScene(c);
                return;
            }
            fight = Fights.GetValue(c.Instance, _ => new(found.Key, found.Value, c));
        }
        await fight.Gate.WaitAsync();
        try { await fight.Bind(c); if (IsMonsterRunner(c)) await fight.Step(c, AreaTime(c)); }
        finally { fight.Gate.Release(); }
    }
    public static async Task<bool> Use(Player c, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (c.Layout.Id != Area || !Fights.TryGetValue(c.Instance, out var f) || use.TargetId != f.ValveId) return false;
        if (!TryBeginObjectWalk(c, requestedAt, f.ValveAt.X, f.ValveAt.Y, 3, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started) await SendWorldRecord(c, c.Id,
            InstanceProtocol.ActionStarted(c.Id, here.X, here.Y, f.ValveAt.X, f.ValveAt.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
            still: () => PlayerActionCurrent(c, action));
        if (arrive > now) await AreaDelay(c, arrive - now);
        if (!PlayerActionCurrent(c, action)) return true;
        try
        {
            if (!PlayerWalk.InReach(stop, f.ValveAt, 3, c.Layout.Walkable)) return true;
            await f.Gate.WaitAsync();
            try { await f.Turn(c, AreaTime(c)); } finally { f.Gate.Release(); }
        }
        finally { await SendWorldRecord(c, c.Id, InstanceProtocol.ActionEnded(c.Id), null); }
        return true;
    }
    sealed record Scene(uint Id, string Type, GlyphQuest.Placement At, QuestObjectTypes.Info Info);
    sealed record Hazard(uint Id, (int X, int Y) At, double Ends, int Kind, string Model,
        (int X, int Y)? To = null, double Moved = 0, bool Loop = false)
    {
        public (int X, int Y) Position(double now)
        {
            if (To is not { } to) return At;
            double t = Math.Clamp(now - Moved, 0, 1);
            return ((int)Math.Round(At.X + (to.X - At.X) * t), (int)Math.Round(At.Y + (to.Y - At.Y) * t));
        }
    }
    sealed record Contact(double At, int Generation, int Effect, (int X, int Y) From, (int X, int Y) To, double Radius, bool Line = false);
    sealed class Fight
    {
        public readonly SemaphoreSlim Gate = new(1);
        readonly uint id; readonly SpawnedMonster boss;
        readonly InstanceState instance;
        readonly GameArea area;
        readonly List<Player> players = [];
        readonly HashSet<Player> bound = [], actors = [];
        readonly List<Scene> scene = [];
        readonly List<CampaignBossHelpers.ArenaGate> gates = [];
        readonly List<Hazard> hazards = [];
        readonly List<Contact> contacts = [];
        readonly HashSet<uint> adds = [];
        readonly (int X, int Y) centre;
        readonly double speed;
        readonly double cloudDps;
        public uint ValveId;
        public (int X, int Y) ValveAt;
        uint cauldronId;
        int phase = -1;
        bool started, draining, finished, finishStatesDone, stopped, sceneBroadcast;
        readonly HashSet<uint> finishSceneDone = [];
        double ready, nextHazard, nextWarp, nextBurst, nextGround, nextCloudMove, nextChase, lastNow;
        public Fight(uint objectId, SpawnedMonster monster, Player c)
        {
            id = objectId; boss = monster; instance = c.Instance; area = c.Area; speed = boss.Walk.Speed;
            var catalog = Game.SkillsFor(c);
            cloudDps = catalog.EffectStats(744, catalog.MaxLevelAt(744, boss.Level))
                .Where(s => s.Item1 == Stat.BaseChaosDamageToDealPerMinute).Sum(s => s.Item2) / 60d;
            var placements = CampaignBossHelpers.AreaPlacements(c);
            double now = AreaTime(c);
            lastNow = now;
            centre = boss.Walk.Position(now);
            boss.LifePhases ??= new([]);

            finished = boss.Dead || boss.Life == 0 || IsDefeated(c.Instance);
            bool restoredStarted = !finished && (CampaignBossHelpers.IsStarted(c.Instance, PhaseKey)
                || (boss.MaxLife > 0 && boss.Life > 0 && boss.Life < boss.MaxLife));
            if (restoredStarted)
            {
                started = true;
                phase = c.Instance.HasState(SavedPhaseFlag(2)) ? 2
                    : c.Instance.HasState(SavedPhaseFlag(1)) ? 1 : 0;
                boss.EntranceGrace = false;
                boss.Aggro = true;
                boss.BossBarShown = true;
                boss.LifePhases.DamageTakenPercent = phase == 0 ? 50 : 100;
                boss.Walk.SetSpeed(speed * (phase == 1 ? 1.5 : 1), now);
                boss.States = (boss.States ?? boss.Variety!.StateMachine)?.Set("disable_life_bar", 0).Set("boss_life_bar", 1).Set("aggro", 1);
                if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var restoredOrigin))
                    c.Instance.World.MonsterOrigins[id] = restoredOrigin with
                    {
                        Object = restoredOrigin.Object with
                        {
                            TransitionState = 2,
                            StateMachine = boss.States,
                            Stats = (restoredOrigin.Object.Stats ?? []).Where(s => s.Item1 != Stat.HideMiniLifeBar).Append((Stat.HideMiniLifeBar, 0)).ToList(),
                        }
                    };
                nextHazard = now + 1; nextWarp = now + 6; nextBurst = now + 3;
            }
            else if (!finished)
            {
                boss.EntranceGrace = true; boss.BossBarShown = false;
                boss.States = (boss.States ?? boss.Variety!.StateMachine)?.Set("disable_life_bar", 1).Set("boss_life_bar", 0);
                CampaignBossHelpers.SetInvulnerable(c, id, boss, true);
            }

            foreach (string name in new[] { "DoedreCauldronValve", "DoedreSewersCauldron", "DoedreSewerFaceDoor" })
                foreach (var at in placements.Of(Objects + name))
                {
                    // The tile-only face door is absent from older object catalogs; its native .ot has no parents.
                    var info = QuestObjectTypes.Find(at.Type) ?? (name == "DoedreSewerFaceDoor"
                        ? new QuestObjectTypes.Info(at.Type, ["Positioned", "BaseEvents", "Animated", "Transitionable", "TriggerableBlockage"], 3, 3, false, null) { OwnModel = false } : null);
                    if (info is not null && QuestObject.CanSerialize(info.Components))
                    {
                        uint obj = c.TakeObjectId();
                        var placed = at;
                        if (name == "DoedreCauldronValve" && ServerLevels.For(Area, c.Seed)?.RoomObjects
                            .FirstOrDefault(o => o.Type == at.Type && o.X == at.X && o.Y == at.Y) is { } roomValve)
                            placed = at with { Z = roomValve.Z };
                        scene.Add(new(obj, at.Type, placed, info));
                        if (name == "DoedreCauldronValve") { ValveId = obj; ValveAt = (at.X, at.Y); }
                        if (name != "DoedreSewerFaceDoor")
                        {
                            string? model = info.OwnModel ? null : placed.Model ?? info.Model;
                            byte initState = name == "DoedreCauldronValve" ? (byte)(finished ? 3 : 2) : (byte)1;
                            var initObj = new QuestObject(
                                placed.X, placed.Y, info.Components, placed.Rotation, placed.Z, model, initState);
                            c.Instance.World.SceneObjects[SceneObjectKey(at.Type, placed.X, placed.Y)] =
                                (obj, at.Type, initObj);
                        }
                        if (name == "DoedreSewerFaceDoor")
                        {
                            string? model = info.OwnModel ? null : (string.IsNullOrEmpty(placed.Model) ? info.Model : placed.Model);
                            int trIdx = QuestObject.TransitionableIndex(info.Components);
                            var gate = new CampaignBossHelpers.ArenaGate(obj, at.Type, model, placed.X, placed.Y, placed.Rotation, placed.Z,
                                trIdx, Math.Max(2, info.Size), info.Components.Contains("TriggerableBlockage"), 1, 3)
                            {
                                Locked = !finished,
                                Components = info.Components,
                            };
                            gates.Add(gate);
                            c.Instance.World.SceneObjects[$"ArenaGate/{at.Type}:{placed.X},{placed.Y}"] =
                                (obj, at.Type, new QuestObject(placed.X, placed.Y, info.Components, placed.Rotation, placed.Z, model,
                                    TransitionState: (byte)(finished ? 3 : 1), Blocked: gate.HasBlockage && !finished));
                        }
                    }
                }
            if (scene.FirstOrDefault(s => s.Type.EndsWith("Cauldron")) is { } cauldron)
            {
                cauldronId = cauldron.Id;
                centre = (cauldron.At.X, cauldron.At.Y);
                string colour = started && phase >= 0 ? Colours[phase].ToLowerInvariant() : "brown";
                hazards.Add(new(c.TakeObjectId(), centre, double.PositiveInfinity, 3, Art + $"cauldron/cauldron_{colour}.ao", Moved: now, Loop: started));
                hazards.Add(new(c.TakeObjectId(), centre, double.PositiveInfinity, 5, Art + $"pipe/pipe_{colour}.ao", Moved: now, Loop: started));
            }
            Console.WriteLine($"[gateway] Doedre controller: {scene.Count} arena objects, valve 0x{ValveId:x} at {ValveAt}, restored={restoredStarted} phase={phase}");
        }
        bool Awake(Player c) => MonsterShown(c, id) && !MonsterAsleep(c, id);
        IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea);
        byte State(Scene s) => s.Type.EndsWith("Valve") ? (byte)(finished ? 3 : draining ? 1 : 2)
            : s.Type.EndsWith("FaceDoor") ? (byte)(finished ? 3 : 1) : (byte)1;

        byte[] SceneCreateBlob(Scene s)
        {
            var a = s.At;
            string? model = s.Info.OwnModel ? null : a.Model ?? s.Info.Model;
            return new QuestObject(a.X, a.Y, s.Info.Components, a.Rotation, a.Z, model, State(s),
                Blocked: s.Type.EndsWith("FaceDoor") && !finished).Blob();
        }

        async Task BroadcastSceneCreate(Player c, Scene s)
        {
            var blob = SceneCreateBlob(s);
            await SendWorldCreate(c, s.Id, () => InstanceEntities.CreateObject(s.Id, InstanceEntities.ObjectTypeHash(s.Type), blob),
                "[Doedre] arena object", wake: true, awaitBirth: false);
        }

        public async Task Bind(Player c)
        {
            players.RemoveAll(p => p.Closed || p.LeavingArea);
            if (!players.Contains(c)) players.Add(c);
            if (bound.Add(c) && !sceneBroadcast)
            {
                sceneBroadcast = true;
                foreach (var s in scene)
                {
                    await BroadcastSceneCreate(c, s);
                    foreach (var p in Present) Scenes(p).Add(s.Id);
                }
                foreach (var h in hazards) await BroadcastHazardCreate(c, h with { At = h.Position(AreaTime(c)) });
            }
            await CampaignBossHelpers.PresentGatesForPlayer(c, gates);
            if (Awake(c) && !boss.Dead && actors.Add(c))
            {
                var skills = SkillsFor(c, boss.Variety!, boss.Level, Math.Max(0, phase))!;
                if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    c.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { Skills = skills } };
                await SendWorldRecord(c, id, InstanceEntities.PlayerSkillsChange(id, skills, []), "[Doedre] complete actor skill list");
                SetStats(c, id, [(Stat.HideMiniLifeBar, started ? 0 : 1)]);
                if (boss.States is { } states)
                    await SendWorldRecord(c, id, InstanceEntities.StateMachineUpdate(id,
                        (byte)boss.Variety!.ComponentsOrBase.ToList().IndexOf("StateMachine"), states), null);
                if (started && !draining && boss.Variety!.ComponentsOrBase.ToList().IndexOf("Transitionable") is int trIdx and >= 0)
                    await SendWorldRecord(c, id, InstanceEntities.TransitionableUpdate(id, (byte)trIdx, 2), null);
                if (phase >= 0) c.Area.Buffs.Set(id, new((ushort)(phase == 0 ? 835 : phase == 1 ? 837 : 836)));
            }
        }
        async Task<bool> AllRecord(uint targetId, byte[] packet, bool actor = false)
        {
            if (Present.FirstOrDefault(p => !actor || Awake(p)) is { } p)
                return await SendWorldRecord(p, targetId,
                    () => !stopped && !p.Closed && !p.LeavingArea ? [.. packet] : null, null);
            return false;
        }
        async Task AllRemove(uint targetId)
        {
            foreach (var peer in Present) Scenes(peer).Remove(targetId);
            if (Present.FirstOrDefault() is { } p)
                await SendWorldRemoval(p, targetId, null, still: () => !stopped && !p.Closed && !p.LeavingArea);
        }
        async Task<bool> States(Player runner)
        {
            bool allOk = true;
            foreach (var s in scene.Where(
                s => !s.Type.EndsWith("FaceDoor") && s.Info.Components.Contains("Transitionable")))
            {
                if (finished && finishSceneDone.Contains(s.Id)) continue;
                byte state = State(s);
                int trIdx = QuestObject.TransitionableIndex(s.Info.Components);
                bool ok = await AllRecord(s.Id, InstanceEntities.TransitionableUpdate(s.Id, (byte)trIdx, state));
                bool hasBlockage = s.Info.Components.Contains("TriggerableBlockage");
                if (ok && hasBlockage)
                    ok = await AllRecord(s.Id, InstanceEntities.BlockageUpdate(s.Id, !finished));
                if (ok)
                {
                    string? model = s.Info.OwnModel ? null : s.At.Model ?? s.Info.Model;
                    var qo = new QuestObject(s.At.X, s.At.Y, s.Info.Components, s.At.Rotation, s.At.Z, model, state,
                        Blocked: hasBlockage && !finished);
                    instance.World.SceneObjects[SceneObjectKey(s.Type, s.At.X, s.At.Y)] = (s.Id, s.Type, qo);
                    uint typeHash = InstanceEntities.ObjectTypeHash(s.Type);
                    area.Objects.ReplaceCreate(s.Id, InstanceEntities.CreateObject(s.Id, typeHash, qo.Blob()));
                    if (finished) finishSceneDone.Add(s.Id);
                }
                else
                {
                    allOk = false;
                }
            }
            foreach (var gate in gates)
            {
                if (finished && !gate.Locked) continue;
                if (await CampaignBossHelpers.TrySetGateLocked(runner, gate, !finished))
                {
                    var blob = new QuestObject(gate.X, gate.Y, gate.Components, gate.Rotation, gate.Z, gate.Model,
                        TransitionState: gate.Locked ? gate.LockedState : gate.UnlockedState,
                        Blocked: gate.HasBlockage && gate.Locked).Blob();
                    area.Objects.ReplaceCreate(gate.Id,
                        InstanceEntities.CreateObject(gate.Id, InstanceEntities.ObjectTypeHash(gate.Type), blob));
                }
                else
                {
                    allOk = false;
                }
            }
            return allOk;
        }
        void PersistPhase(InstanceState inst, int activePhase)
        {
            for (int i = 0; i < 3; i++)
                if (i == activePhase) inst.SetState(SavedPhaseFlag(i));
                else inst.ClearState(SavedPhaseFlag(i));
        }
        public async Task Turn(Player c, double now)
        {
            if (stopped || finished || draining || boss.Dead || boss.Life == 0 || ValveId == 0) return;
            await Begin(c, now);
        }
        async Task Begin(Player c, double now)
        {
            if (stopped || finished || draining || boss.Dead || boss.Life == 0) return;
            draining = true;
            boss.EntranceGrace = true; boss.ActionGeneration++; boss.SwingGeneration = null;
            CampaignBossHelpers.SetInvulnerable(c, id, boss, true);
            boss.Walk.Teleport(centre.X, centre.Y, now);
            contacts.Clear();
            await ClearHazards(c, drainLiquid: true);
            foreach (var p in Present) await Clear(p);
            foreach (ushort row in (ushort[])[835, 836, 837]) c.Area.Buffs.Clear(id, row);
            await AllRecord(id, InstanceProtocol.Teleport(id, centre.X, centre.Y, worldZ: InstanceProtocol.FollowTerrainZ), true);
            await Cast(c, started ? Drain : Emerge, now, centre);
            ready = now + Attack(c, boss.Variety!, boss.Level, started ? Drain : Emerge, Math.Max(0, phase)).Seconds;
            started = true;
            CampaignBossHelpers.MarkStarted(c.Instance, PhaseKey);
            boss.BossBarShown = true;
            boss.States = boss.States?.Set("disable_life_bar", 0).Set("boss_life_bar", 1).Set("aggro", 1);
            if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                c.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = boss.States,
                    Stats = (origin.Object.Stats ?? []).Where(s => s.Item1 != Stat.HideMiniLifeBar).Append((Stat.HideMiniLifeBar, 0)).ToList() } };
            SetStats(c, id, [(Stat.HideMiniLifeBar, 0)]);
            if (boss.States is { } states)
                await AllRecord(id, InstanceEntities.StateMachineUpdate(id, (byte)boss.Variety!.ComponentsOrBase.ToList().IndexOf("StateMachine"), states), true);
            await States(c);
            Console.WriteLine($"[gateway] Doedre: valve turned, cauldron drains until {ready:0.000}");
        }
        public async Task Step(Player c, double now)
        {
            if (stopped) return;
            lastNow = now;
            if (boss.Dead || boss.Life == 0)
            {
                if (!finished)
                {
                    finished = true; draining = false; contacts.Clear();
                    c.Instance.SetState(FinishedFlag);
                    CampaignBossHelpers.SetInvulnerable(c, id, boss, false);
                    await ClearHazards(c);
                    foreach (var p in Present) await Clear(p);
                    finishStatesDone = await States(c);
                    Console.WriteLine("[gateway] Doedre: defeated, valve disabled, FaceDoor opened, effluent cleared");
                }
                else if (!finishStatesDone)
                {
                    finishStatesDone = await States(c);
                }
                return;
            }
            if (!started)
            {
                // A missing valve placement must not leave Doedre permanently invulnerable and dormant.
                if (ValveId == 0 && Present.Any(p => p.PlayerLife > 0 && !p.Paused && Awake(p)))
                    await Begin(c, now);
                return;
            }
            if (draining)
            {
                if (now < ready) return;
                draining = false; phase = (phase + 1) % 3;
                PersistPhase(c.Instance, phase);
                boss.EntranceGrace = false;
                CampaignBossHelpers.SetInvulnerable(c, id, boss, false);
                boss.LifePhases!.DamageTakenPercent = phase == 0 ? 50 : 100;
                boss.Walk.SetSpeed(speed * (phase == 1 ? 1.5 : 1), now);
                foreach (ushort row in (ushort[])[835, 836, 837]) c.Area.Buffs.Clear(id, row);
                c.Area.Buffs.Set(id, new((ushort)(phase == 0 ? 835 : phase == 1 ? 837 : 836)));
                var skills = SkillsFor(c, boss.Variety!, boss.Level, phase)!;
                await AllRecord(id, InstanceEntities.PlayerSkillsChange(id, skills, []), true);
                byte tr = (byte)boss.Variety!.ComponentsOrBase.ToList().IndexOf("Transitionable");
                await AllRecord(id, InstanceEntities.TransitionableUpdate(id, tr, 2), true);
                if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    c.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { TransitionState = 2, Skills = skills } };
                await Liquid(c, now);
                await States(c); nextHazard = now; nextWarp = now + 6; nextBurst = now + 3;
                Console.WriteLine($"[gateway] Doedre: {Colours[phase]} effluent active");
            }
            await Hazards(c, now);
            await Contacts(c, now);
            if (boss.Busy(now) || now < boss.FlinchUntil || MonsterActionFactor(boss, now) == 0) return;
            var pos = boss.Walk.Position(now);
            var target = Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p) && Awake(p)).MinBy(p => Distance(pos, p.Walk.Position(now)));
            if (target is null) return;
            boss.Target = target; boss.Aggro = true;
            if (!boss.BossBarShown)
            { boss.BossBarShown = true; await ShowBossLifeBar(id, boss, target); }
            var targetPos = target.Walk.Position(now);
            double distance = Distance(pos, targetPos);
            if (distance > 110)
            {
                if (now >= nextChase)
                {
                    nextChase = now + 0.75;
                    await Act6To8Driver.MoveToward(c, id, boss, targetPos, now, stopRange: 30, requireArrival: true);
                }
                return;
            }
            int effect = now >= nextWarp ? Warp : now >= nextBurst ? Burst : distance < 10 && AreaRng(c).Next(3) == 0 ? Melee : Wand;
            if (effect == Warp) nextWarp = now + 9;
            if (effect == Burst) nextBurst = now + 5;
            await Cast(target, effect, now, targetPos);
        }
        async Task Cast(Player c, int effect, double now, (int X, int Y) aim)
        {
            var actor = CampaignBossHelpers.ActionActor(c);
            var attack = Attack(actor, boss.Variety!, boss.Level, effect, Math.Max(0, phase));
            var pos = boss.Walk.Position(now);
            int generation = ++boss.ActionGeneration; boss.SwingGeneration = null; boss.BusyUntil = now + attack.Seconds + .2 + actor.LockstepActionTail; boss.Walk.Order(pos.X, pos.Y, now);
            uint? targetObject = effect is Drain or Emerge && cauldronId != 0 ? cauldronId : null;
            ushort seq = NextMonsterMoveSequence(actor, boss);
            await SendMonsterAction(actor, id, boss, generation, () =>
                [.. InstanceProtocol.ActionStarted(id, pos.X, pos.Y, aim.X, aim.Y, Skill(effect), seq, actor.MonsterOrderFlags, targetObjectId: targetObject), .. InstanceProtocol.ActionEnded(id)],
                $"[Doedre] {Game.SkillsFor(actor).EffectId(effect)}");
            if (effect is Drain or Emerge) return;
            if (effect == Melee) contacts.Add(new(now + attack.Seconds * .4, generation, effect, pos, aim, 9));
            else if (effect == Warp)
            {
                contacts.Add(new(now + attack.Seconds * .4, generation, effect, pos, pos, 13));
                contacts.Add(new(now + attack.Seconds * .6132, generation, effect, pos, Floor(c, aim), 13));
                await Effect(c, aim, Art + "blood_teleport/teleport_appear.ao", now + attack.Seconds, 4);
            }
            else
            {
                var projectile = new SkillCatalog.MonsterProjectileInfo(effect == Wand ? "Metadata/Projectiles/DoedreBloodBall" : "Metadata/Projectiles/DoedreWandStrike", 750, false, 2)
                    { Count = effect == Wand ? 3 : 1, SpreadRadians = Math.PI / 9 };
                var party = new PartyShot();
                foreach (var p in Present.Where(Awake))
                {
                    var session = ProjectilesFor(p);
                    session.Advance();
                    session.Schedule(ProjectileRuntime.Time(now + attack.Seconds * (effect == Wand ? .4 : .5)),
                        () => !stopped && !draining && MonsterActionCurrent(p, id, boss, generation), () =>
                    {
                        var use = MonsterProjectileUse(session, id, boss,
                            party.For(attack, p) with { Projectile = projectile }, projectile, generation,
                            orderedAim: aim);
                        return use with { Profile = use.Profile with { Pierce = int.MaxValue,
                            ContactArea = effect == Burst ? new ProjectileAreaRecipe("Doedre bubble burst", 7, 5, 8) : null } };
                    });
                }
            }
        }
        async Task Contacts(Player c, double now)
        {
            foreach (var hit in contacts.Where(h => h.At <= now).ToArray())
            {
                contacts.Remove(hit);
                if (hit.Generation != boss.ActionGeneration || MonsterActionFactor(boss, now) == 0) continue;
                if (hit.Effect == Warp && hit.To != hit.From)
                { boss.Walk.Teleport(hit.To.X, hit.To.Y, now); await AllRecord(id, InstanceProtocol.Teleport(id, hit.To.X, hit.To.Y, worldZ: InstanceProtocol.FollowTerrainZ), true); }
                foreach (var p in Present) await Hit(p, Attack(c, boss.Variety!, boss.Level, hit.Effect, Math.Max(0, phase)), hit);
            }
        }
        async Task Hit(Player p, MonsterAttack attack, Contact hit)
        {
            MonsterHitOutcome? outcome = null;
            bool Contains((int X, int Y) at) => hit.Line ? LineDistance(at, hit.From, hit.To) <= hit.Radius : Distance(at, hit.To) <= hit.Radius;
            await SendWorldRecord(p, id, [], null, atGate: () =>
            {
                if (!CurrentGameWork || stopped || boss.Dead || draining || p.Closed || p.LeavingArea || p.Paused || InGracePeriod(p)) return null;
                double now = AreaTime(p);
                foreach (var g in p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray())
                    if (!g.Monster.Dead && Contains(g.Monster.Walk.Position(now))) GolemTakeHitLocked(p, g, id, boss, attack with { Damage = attack.Damage.Scale(.6) }, now, area: true);
                if (p.PlayerLife == 0 || !Contains(p.Walk.Position(now))) return null;
                if (hit.Effect == Warp) attack = attack with { AreaRadius = hit.Radius };
                outcome = CommitMonsterHitLocked(p, id, boss, attack, now, p.Walk.Position(now), hit.From, false, p.NextActionSequence(), areaHit: true);
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(p, id, outcome);
        }
        async Task Liquid(Player c, double now)
        {
            foreach (var h in hazards.Where(h => h.Kind is 3 or 5).ToArray()) { hazards.Remove(h); await AllRemove(h.Id); }
            var cauldron = scene.FirstOrDefault(s => s.Type.EndsWith("Cauldron"));
            var at = cauldron is null ? centre : (cauldron.At.X, cauldron.At.Y);
            await Effect(c, at, Art + $"cauldron/cauldron_{Colours[phase].ToLowerInvariant()}.ao", double.PositiveInfinity, 3);
            await Effect(c, at, Art + $"pipe/pipe_{Colours[phase].ToLowerInvariant()}.ao", double.PositiveInfinity, 5);
        }
        async Task<uint> Effect(Player c, (int X, int Y) at, string model, double ends, int kind)
        {
            uint fx = c.TakeObjectId(); var h = new Hazard(fx, at, ends, kind, model, Moved: AreaTime(c)); hazards.Add(h);
            await BroadcastHazardCreate(c, h, model);
            return fx;
        }
        async Task BroadcastHazardCreate(Player c, Hazard h, string? model = null)
        {
            model ??= h.Model;
            uint clip = h.Kind is 3 or 5 ? h.Loop ? 2u : 1u : 0u;
            if (h.Kind is 3 or 5 && QuestObjectTypes.Find(LiquidType(h)) is { } info && scene.FirstOrDefault(s => s.Type.EndsWith("Cauldron")) is { } cauldron)
            {
                var blob = SceneCreateBlob(new(h.Id, info.Type, cauldron.At with { Type = info.Type }, info));
                await SendWorldCreate(c, h.Id, () => InstanceEntities.CreateObject(h.Id, InstanceEntities.ObjectTypeHash(info.Type), blob),
                    "[Doedre] cauldron liquid", wake: true);
            }
            else
            {
                await SendWorldCreate(c, h.Id, () => InstanceEntities.CreateObject(h.Id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(h.At.X, h.At.Y, model).Blob()), null, wake: true);
            }
            await SendWorldRecord(c, h.Id, HazardAnimation(h.Id, clip), null);
            foreach (var p in Present) Scenes(p).Add(h.Id);
        }
        static string LiquidType(Hazard h) => Objects + (h.Kind == 5 ? "DoedreSewersPipeLiquid" : "DoedreSewersCauldronLiquid")
            + (h.Model.Contains("_red.") ? "Red" : h.Model.Contains("_purple.") ? "Purple" : h.Model.Contains("_green.") ? "Green" : "Neutral");
        async Task Hazards(Player c, double now)
        {
            foreach (var liquid in hazards.Where(h => h.Kind is 3 or 5 && !h.Loop && now >= h.Moved + 3).ToArray())
            {
                hazards[hazards.IndexOf(liquid)] = liquid with { Loop = true };
                await AllRecord(liquid.Id, HazardAnimation(liquid.Id, 2));
            }
            foreach (var h in hazards.Where(h => h.Ends <= now).ToArray())
            {
                hazards.Remove(h); await AllRemove(h.Id);
                if (h.Kind == 0)
                {
                    await Effect(c, h.At, Art + "room_red/explosion_aoe.ao", now + 1, 4);
                    foreach (var p in Present.Where(p => Distance(p.Walk.Position(now), h.At) <= 12)) await Stack(p, 0);
                }
            }
            foreach (uint add in adds.ToArray())
            {
                var m = c.Area.Monsters.GetValueOrDefault(add);
                if (m is null || !m.Dead && m.Life > 0) continue;
                adds.Remove(add);
                if (phase == 2 && m is not null)
                    foreach (var p in Present.Where(p => Distance(p.Walk.Position(now), m.Walk.Position(now)) <= 18)) await Stack(p, 2);
            }
            if (now >= nextHazard)
            {
                nextHazard = now + (phase == 2 ? 3 : 2);
                var target = Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).MinBy(p => Distance(p.Walk.Position(now), centre));
                if (target is not null)
                {
                    var aim = target.Walk.Position(now);
                    double angle = AreaRng(c).NextDouble() * Math.Tau;
                    var at = Floor(c, (aim.X + (int)(Math.Cos(angle) * 8), aim.Y + (int)(Math.Sin(angle) * 8)));
                    if (Distance(at, centre) <= 65)
                    {
                        if (phase == 2 && adds.Count < 8 && Monsters.Find("Metadata/Monsters/ZombieDismember/DoedreZombieMinionEmerge") is { Supported: true } v)
                        {
                            await SpawnMonster(c, v, boss.Level, MonsterRarity.Normal, at.Item1, at.Item2,
                                instanceOwned: true,
                                owned: (add, m) => { m.SummonerId = id; m.NoRewards = true; m.Aggro = true; adds.Add(add); },
                                ownedCurrent: () => !stopped && !boss.Dead && !draining);
                        }
                        else if (phase is 0 or 1) await Effect(c, at, Art + (phase == 0 ? "room_red/bubble1.ao" : "moving_smog/moving_smog.ao"), now + (phase == 0 ? 2 : 10), phase);
                    }
                }
            }
            if (now < nextGround) return;
            nextGround = now + .25;
            if (now >= nextCloudMove)
            {
                nextCloudMove = now + 1;
                foreach (var cloud in hazards.Where(h => h.Kind == 1).ToArray())
                {
                    var from = cloud.Position(now);
                    var target = Present.Where(p => p.PlayerLife > 0).MinBy(p => Distance(from, p.Walk.Position(now)));
                    if (target is null) continue;
                    var at = target.Walk.Position(now); double d = Math.Max(1, Distance(from, at));
                    var to = Floor(c, (from.X + (int)((at.X - from.X) / d * Math.Min(3, d)), from.Y + (int)((at.Y - from.Y) / d * Math.Min(3, d))));
                    hazards[hazards.IndexOf(cloud)] = cloud with { At = from, To = to, Moved = now };
                    await AllRecord(cloud.Id, InstanceProtocol.MoveTo(cloud.Id, to.X, to.Y, 1, InstanceProtocol.FollowTerrain));
                }
            }
            foreach (var p in Present)
            {
                var e = Exposures.GetValue(p, _ => new());
                bool InCloud((int X, int Y) at) => hazards.Any(h => h.Kind == 1 && Distance(at, h.Position(now)) <= 9);
                bool inside = phase == 1 && p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p) && InCloud(p.Walk.Position(now));
                if (inside && now >= e.NextStack) { e.NextStack = now + 1; await Stack(p, 1); }
                double raw = cloudDps;
                double dps = inside ? raw : 0;
                p.Degens.SetRawChaos(e, dps); e.Dps = dps;
                if (!p.Paused && !InGracePeriod(p))
                    DoedreCloudMinionsLocked(p, now, raw, at => phase == 1 && InCloud(at), minionDotCarry);
                if (inside == (e.Buffs[3] != 0)) continue;
                if (inside) { e.Buffs[3] = 1; p.Area.Buffs.Set(p.Id, new(25)); }
                else { p.Area.Buffs.Clear(p.Id, 25); e.Buffs[3] = 0; }
            }
        }
        readonly Dictionary<uint, double> minionDotCarry = [];
        async Task ClearHazards(Player c, bool drainLiquid = false)
        {
            foreach (var h in hazards.ToArray())
            {
                if (drainLiquid && h.Kind is 3 or 5) { await AllRecord(h.Id, HazardAnimation(h.Id, 0)); continue; }
                await AllRemove(h.Id); hazards.Remove(h);
            }
            if (adds.Count > 0)
            {
                await CampaignBossHelpers.RetireMonsters(c, adds);
                adds.Clear();
            }
        }
        public void Stop()
        {
            stopped = true;
            var gatesSnapshot = gates.ToArray();
            var addsSnapshot = adds.ToArray();
            adds.Clear();
            var sceneSnapshot = scene.Select(s => s.Id).ToArray();
            var hazardsSnapshot = hazards.Select(h => h.Id).ToArray();
            hazards.Clear();
            contacts.Clear();
            void Retire(GameArea current)
            {
                boss.EntranceGrace = false;
                double retireNow = current.Driven && current.Frame > 0 ? current.Time : lastNow;
                boss.Walk.SetSpeed(speed, retireNow);
                boss.LifePhases!.DamageTakenPercent = 100;
                CampaignBossHelpers.ClearInvulnerableOnUnload(current, id, boss);
                if (gatesSnapshot.Length > 0)
                    CampaignBossHelpers.ReleaseGatesForArea(current, gatesSnapshot);
                foreach (ushort row in (ushort[])[835, 836, 837]) current.Buffs.Clear(id, row);
                if (addsSnapshot.Length > 0)
                    CampaignBossHelpers.RetireMonsters(current, instance.World, addsSnapshot);
                foreach (uint sid in sceneSnapshot)
                    current.Delta.RemoveSharedObject(sid, InstanceProtocol.RemoveObject(sid));
                foreach (uint hid in hazardsSnapshot)
                    current.Delta.RemoveSharedObject(hid, InstanceProtocol.RemoveObject(hid));
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }
        static (int X, int Y) Floor(Player c, (int X, int Y) at) => c.Layout.Walkable is { } walk && !walk(at.X, at.Y) ? c.Layout.Near(at) : at;
        static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
        static double LineDistance((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / Math.Max(1, dx * dx + dy * dy), 0, 1);
            return Math.Sqrt(Math.Pow(p.X - a.X - t * dx, 2) + Math.Pow(p.Y - a.Y - t * dy, 2));
        }
    }
}

public static partial class Game
{
    public static void DoedreCloudMinionsLocked(Player c, double now, double rawDps,
        Func<(int X, int Y), bool> inside, Dictionary<uint, double> carry) =>
        ApplyCampaignMinionGroundLocked(c, now, .25, DamageType.Chaos,
            at => inside(at) ? rawDps : 0, carry, "Doedre sewage cloud damages minion");
}
