using System.Globalization;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>The campaign Arakaali controller: full combat ownership, Silk transition with invulnerability,
/// native marker-targeted corner-to-corner relocation (<c>ArakaaliHide[6885]</c> targeting created
/// <c>TeleportMarkerSerialized1..4</c> scene objects, with server-hidden fallback when no markers are placed),
/// hatching spiderling eggs (<c>5567</c>/<c>5570</c>), and slowing web pools (<c>5221</c>/<c>5222</c>).</summary>
public static class Arakaali
{
    public const string Area = "2_7_12_2", Boss = "Metadata/Monsters/VaalSpiderGod/Arakaali";
    // Distinct from ArakaaliLasers' "Arakaali/" turret prefix so SceneObjects queries never overlap.
    internal const string MarkerPrefix = "ArakaaliMarker/";
    const string EggVariety = "Metadata/Monsters/SpiderlingEgg/SpiderlingEggArakaali",
        HatchVariety = "Metadata/Monsters/SpiderPlague/SpiderArakaaliHatch";
    const string WebBurstArt = "Metadata/Effects/Spells/summon_spider_arakaalisfang/summon_poof.ao",
        BeamNovaArt = "Metadata/Effects/Spells/monsters_effects/act7/Arakaali/beam/beam_nova/beamnova.ao";
    const string SilkArakaaliType = "Metadata/NPC/Act7/SilkArakaali",
        SinArakaaliType = "Metadata/NPC/Act7/SinArakaali",
        YeenaFoxVariety = "Metadata/Monsters/FireFox/YeenaFox",
        YeenaPositionMarkerType = "Metadata/QuestObjects/Act7/YeenaPositionMarker",
        BridgeType = "Metadata/Terrain/Act7/Area12Level2/Objects/Arakaali_Bridge",
        BridgeTransitionType = "Metadata/Terrain/Act7/Area12Level2/Objects/Arakaali_Bridge_Transition";
    const ushort SilkArakaaliNpcRowFallback = 231, SilkPreBossAudioRowFallback = 1566;
    const string SilkIdStateKey = "Arakaali/SilkId", BridgeUnlockUtcKey = "Arakaali/BridgeUnlockUtcMs";
    const double BridgeLowerSeconds = 1.8;
    public static readonly string SecondPhase = Quests.InstanceFlag("ArakaaliSecondPhase");
    public static readonly string YeenaArrivedFlag = Quests.InstanceFlag("ArakaaliYeenaArrived");
    static readonly string YeenaTransitionedFlag = Quests.InstanceFlag("ArakaaliYeenaTransitioned");
    static readonly string SilkSpokeFlag = Quests.InstanceFlag("ArakaaliSilkSpoke");
    static readonly string SilkConsumedFlag = Quests.InstanceFlag("ArakaaliSilkConsumed");
    static readonly string BridgeLoweringFlag = Quests.InstanceFlag("ArakaaliBridgeLowering");
    static readonly string PostFightRestoredFlag = Quests.InstanceFlag("ArakaaliPostFightRestored");
    static readonly RuleTable<InstanceState, YeenaOutroState> YeenaOutros = new();

    sealed class YeenaOutroState
    {
        public uint FoxId;
        public bool Walking;
        public bool Retired;
        public bool PlacementsLoaded;
        public bool BridgeRestored;
        public bool ArchRestored;
        public GlyphQuest.Placement? YeenaMarker;
        public double TransformAt = double.NaN;
        public double FinishAt = double.NaN;
        public (int X, int Y) Dest;
    }
    static bool HasYeenaFox(GameArea area)
    {
        foreach (var (_, monster) in area.Monsters)
            if (monster.Variety?.Id == YeenaFoxVariety)
                return true;
        return false;
    }
    // VaalSpiderGod/rig.amd: phase_01_transition_silk_01, index 10, 6333 ms.
    internal const uint SilkClip = 10;
    internal const double SilkSeconds = 6.333, HideSeconds = 1.4, EggHatchSeconds = 4.8;
    // Actor stances are zero-based ACT ordinals; this actor's named stance2 follows its base stance.
    internal const byte SecondStance = 1;
    // Native BuffDefinitions row 842: spider_god_spiders ("Covered in Webs", Stat 179 movement velocity).
    const ushort WebBuffRow = 842;
    static readonly IReadOnlyDictionary<uint, int> WebSlowStats =
        new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -40 };

    const int CleaveEffect = 208,
        TendrilsCenter = 4259, TendrilsLeft = 4260, TendrilsRight = 4261,
        MortarEffect = 4438,
        WebP1Effect = 5221, WebP2Effect = 5222,
        EggP1Effect = 5567, EggP2Effect = 5570,
        ComboEffect = 6545,
        LaserCenter = 6549, LaserLeft = 6550, LaserRight = 6551,
        RiptideEffect = 6555, SuperRiptideEffect = 6557,
        HideEffect = 6885;

    // ArakaaliHide[6885] (ActionType 724, vtable 0x143262830): OnStart (0x141b00f40) dereferences targetEntity+0x98
    // (Positioned) unchecked to copy target Rotation, OnHideContact (0x141b00f60) relocates & rotates the actor, and
    // OnAnimEnd (0x141b01000) plays Emerge. Only cast with a valid, client-bound TeleportMarkerSerialized1..4 id.
    // Silk transition variants 6886/6887 remain excluded (Silk transition uses SilkClip directly).
    static readonly int[] Effects =
    [
        CleaveEffect, TendrilsCenter, TendrilsLeft, TendrilsRight, MortarEffect,
        WebP1Effect, WebP2Effect, EggP1Effect, EggP2Effect,
        ComboEffect, LaserCenter, LaserLeft, LaserRight,
        RiptideEffect, SuperRiptideEffect, HideEffect,
    ];

    static ushort Skill(int effect) => (ushort)(0x4000 + Array.IndexOf(Effects, effect));
    static readonly Store<InstanceState, Fight> Fights = new();

    public static bool IsBoss(MonsterCatalog.Variety? variety) => variety?.Id == Boss;
    public static byte Stance(Player c, MonsterCatalog.Variety v) =>
        IsBoss(v) && c.Instance.HasState(SecondPhase) ? SecondStance : (byte)0;

    public static LifePhaseGate? Phases(Player c, MonsterCatalog.Variety v)
    {
        if (!IsBoss(v) || c.Layout.Id != Area) return null;
        var phases = new LifePhaseGate([50]);
        if (c.Instance.HasState(SecondPhase)) { phases.Begin(0, 1); phases.Finish(); }
        return phases;
    }

    public static bool Allowed(SpawnedMonster m, int effect)
    {
        if (!IsBoss(m.Variety) || m.LifePhases is null) return true;
        bool second = m.LifePhases?.Completed > 0;
        return effect switch
        {
            6555 or 6557 or 6545 or 6549 or 6550 or 6551 or 5570 or 5222 => second,
            4259 or 4260 or 4261 or 5567 or 5221 => !second,
            _ => true,
        };
    }

    public static IReadOnlyList<GrantedSkill>? SkillsFor(Player c, MonsterCatalog.Variety v, byte level)
    {
        if (!IsBoss(v) || c.Layout.Id != Area) return null;
        var catalog = Game.SkillsFor(c);
        return [.. Effects.Select(effect =>
        {
            int rank = catalog.MaxLevelAt(effect, level);
            var atk = Attack(c, v, level, effect);
            return catalog.FindByRow(Skill(effect), effect, rank, MonsterActionSkillStats(c, effect, rank, atk));
        }).OfType<GrantedSkill>()];
    }

    static MonsterAttack Attack(Player c, MonsterCatalog.Variety v, byte level, int effect)
    {
        var atk = BossKits.AttackFor(c, v, level, effect, Skill(effect));
        if (atk.Damage.IsZero && effect is not (EggP1Effect or EggP2Effect or WebP1Effect or WebP2Effect or HideEffect))
        {
            var (min, max) = Monsters.BaseDamage(v, level) ?? (15, 25);
            var type = effect is TendrilsCenter or TendrilsLeft or TendrilsRight ? DamageType.Lightning
                : effect is LaserCenter or LaserLeft or LaserRight or RiptideEffect or SuperRiptideEffect ? DamageType.Chaos
                : DamageType.Physical;
            return new(Skill(effect), Math.Max(0.8, atk.Seconds), 90, DamagePacket.Of(type, min, max))
            { Spell = effect is not (CleaveEffect or ComboEffect), Scripted = true };
        }
        return atk with { Scripted = true };
    }

    // A sleeping observer keeps its Actor; waking does not recreate it from the instance snapshot.
    // Commit its stance with the action at the send gate, under the monster lock.
    internal static byte[]? StanceUpdateLocked(Player c, uint id, double now)
    {
        if (c.Closed || c.LeavingArea || MonsterAsleep(c, id)
            || !c.Area.Monsters.TryGetValue(id, out var boss) || !IsBoss(boss.Variety)
            || StancesShown(c).Contains(id)
            || !c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) || origin.Object.ActorStance != SecondStance) return null;
        var at = boss.Walk.Position(now);
        StancesShown(c).Add(id);
        return InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y,
            5828, c.NextActionSequence(), 0x0800, id);
    }

    static void ReplaceGateCreate(GameArea area, CampaignBossHelpers.ArenaGate gate,
        byte? stateOverride = null, bool? blockedOverride = null)
    {
        bool blocked = blockedOverride ?? gate.Locked;
        byte state = stateOverride ?? (gate.Locked ? gate.LockedState : gate.UnlockedState);
        var blob = LabyrinthTrials.Blob(gate.Components, gate.Model ?? "", gate.X, gate.Y, gate.Rotation, gate.Scale,
            state, gate.Z, blockage: true, blocked: blocked, states: null, flipped: gate.Flipped);
        area.Objects.ReplaceCreate(gate.Id,
            InstanceEntities.CreateObject(gate.Id, InstanceEntities.ObjectTypeHash(gate.Type), blob));
    }

    static void SaveLoweringBridgeSceneObject(InstanceState instance, CampaignBossHelpers.ArenaGate bridgeGate) =>
        instance.World.SceneObjects[$"ArenaGate/{bridgeGate.Type}:{bridgeGate.X},{bridgeGate.Y}"] =
            (bridgeGate.Id, bridgeGate.Type, new QuestObject(
                bridgeGate.X, bridgeGate.Y, bridgeGate.Components, bridgeGate.Rotation, bridgeGate.Z, bridgeGate.Model,
                TransitionState: bridgeGate.UnlockedState, Blocked: true)
            {
                Flipped = bridgeGate.Flipped,
                Scale = bridgeGate.Scale,
            });

    static long ReadBridgeUnlockUtcMs(InstanceState instance) =>
        instance.ContentState.TryGetValue(BridgeUnlockUtcKey, out var text)
        && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)
            ? ms : 0;

    static async Task<bool> SendYeenaFoxWalk(Player c, GameArea area, uint foxId, SpawnedMonster fox,
        (int X, int Y) dest, double now, double walkSeconds, Func<bool> still)
    {
        var here = fox.Walk.Position(now);
        float yaw = MathF.Atan2(dest.X - here.X, here.Y - dest.Y);
        var savedWalk = fox.Walk.Save();
        fox.Walk.Order(dest.X, dest.Y, now);
        bool sent = await SendWorldRecordsResult(c, foxId, () =>
            still() && CurrentGameWork && area.Monsters.TryGetValue(foxId, out var liveFox)
            && CampaignBossHelpers.Alive(liveFox)
                ? [InstanceProtocol.Orientation(foxId, yaw),
                   InstanceProtocol.MoveTo(foxId, dest.X, dest.Y, (float)walkSeconds, InstanceProtocol.FollowTerrain)]
                : null, "[Arakaali] YeenaFox walks to YeenaPositionMarker");
        if (!sent)
        {
            fox.Walk.Restore(savedWalk);
            return false;
        }
        return true;
    }

    static async Task<bool> StepYeenaOutro(Player c, GameArea area, InstanceState instance, double now,
        GlyphQuest.Placement? yeenaMarkerPlacement, Func<bool> still)
    {
        var outro = YeenaOutros.GetOrCreateValue(instance);
        if (outro.Retired) return true;
        if (instance.HasState(YeenaArrivedFlag))
        {
            List<uint>? leftoverFoxes = null;
            foreach (var (mid, monster) in area.Monsters)
                if (monster.Variety?.Id == YeenaFoxVariety)
                    (leftoverFoxes ??= []).Add(mid);
            if (leftoverFoxes is not null)
                await CampaignBossHelpers.RetireMonsters(c, leftoverFoxes);
            outro.FoxId = 0;
            if (!HasYeenaFox(area)) outro.Retired = true;
            return outro.Retired;
        }

        bool sinDone = instance.HasState(SinEntranceCompletedFlag(SinArakaaliType));
        if (!sinDone)
        {
            if (HasPendingSinEntrance(instance, SinArakaaliType)) return false;
            if (double.IsNaN(outro.TransformAt)) outro.TransformAt = now + PantheonSinEntranceSeconds;
            if (now < outro.TransformAt) return false;
        }

        if (outro.FoxId == 0
            || !area.Monsters.TryGetValue(outro.FoxId, out var existingFox)
            || !CampaignBossHelpers.Alive(existingFox))
        {
            var foundFox = area.Monsters.FirstOrDefault(p => !p.Value.Dead && p.Value.Variety?.Id == YeenaFoxVariety);
            if (foundFox.Key != 0 && foundFox.Value is not null)
            {
                outro.FoxId = foundFox.Key;
                CampaignBossHelpers.SetInvulnerable(c, outro.FoxId, foundFox.Value, true, buffRow: null);
            }
            else
            {
                outro.FoxId = 0;
            }
        }

        if (!outro.Walking)
        {
            if (outro.FoxId != 0
                && area.Monsters.TryGetValue(outro.FoxId, out var fox)
                && CampaignBossHelpers.Alive(fox))
            {
                if (!instance.HasState(YeenaTransitionedFlag))
                {
                    if (!await CampaignBossHelpers.SetMonsterTransition(
                        c, outro.FoxId, fox, 2, "[Arakaali] YeenaFox transforms"))
                        return false;
                    instance.SetState(YeenaTransitionedFlag);
                    if (!still() || c.Closed || c.LeavingArea
                        || !ReferenceEquals(c.Area, area) || !ReferenceEquals(c.Instance, instance))
                        return false;
                }
                if (yeenaMarkerPlacement is { } marker)
                {
                    var dest = CampaignBossHelpers.WalkableNear(c, (marker.X, marker.Y));
                    outro.Dest = dest;
                    var here = fox.Walk.Position(now);
                    double dist = CampaignBossHelpers.Distance(here, dest);
                    if (dist > 4)
                    {
                        double speed = fox.Walk.Speed > 1 ? fox.Walk.Speed : 30.0;
                        double walkSeconds = Math.Clamp(dist / speed, 0.25, 10.0);
                        if (!await SendYeenaFoxWalk(c, area, outro.FoxId, fox, dest, now, walkSeconds, still))
                            return false;
                        outro.Walking = true;
                        outro.FinishAt = now + walkSeconds + 0.5;
                        return false;
                    }
                    outro.Walking = true;
                    outro.FinishAt = now + 0.5;
                    return false;
                }
                outro.Walking = true;
                outro.FinishAt = now + 0.5;
                return false;
            }
            outro.Walking = true;
            outro.FinishAt = now;
        }

        if (outro.FoxId != 0
            && area.Monsters.TryGetValue(outro.FoxId, out var walkingFox)
            && CampaignBossHelpers.Alive(walkingFox))
        {
            double dist = yeenaMarkerPlacement is not null
                ? CampaignBossHelpers.Distance(walkingFox.Walk.Position(now), outro.Dest) : 0;
            bool arrived = dist <= 4 || now >= outro.FinishAt;
            if (!arrived)
            {
                // A co-op runner swap rebuilds SharedMonsters walkers and clears walk orders; resume toward the marker
                // without extending the original FinishAt deadline.
                if (yeenaMarkerPlacement is not null && !walkingFox.Walk.Moving(now))
                {
                    double speed = walkingFox.Walk.Speed > 1 ? walkingFox.Walk.Speed : 30.0;
                    double remainingSeconds = Math.Clamp(dist / speed, 0.25, Math.Max(0.25, outro.FinishAt - now));
                    await SendYeenaFoxWalk(c, area, outro.FoxId, walkingFox, outro.Dest, now, remainingSeconds, still);
                }
                return false;
            }
        }

        List<uint>? retiringFoxes = null;
        foreach (var (mid, monster) in area.Monsters)
            if (monster.Variety?.Id == YeenaFoxVariety)
                (retiringFoxes ??= []).Add(mid);
        if (retiringFoxes is not null)
            await CampaignBossHelpers.RetireMonsters(c, retiringFoxes);
        outro.FoxId = 0;
        instance.SetState(YeenaArrivedFlag);
        foreach (var p in instance.PlayersSnapshot)
        {
            if (p.Closed || p.LeavingArea || !p.Connection.PlayerSent
                || !ReferenceEquals(p.Instance, instance) || !ReferenceEquals(p.Area, area))
                continue;
            try { await UpdateQuestNpcs(p, "Yeena transforms after Arakaali"); }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
        }
        if (!HasYeenaFox(area)) outro.Retired = true;
        return outro.Retired;
    }

    static async Task EnsurePostFightScene(Player c)
    {
        var area = c.Area;
        var instance = c.Instance;
        bool SameContext() => CurrentGameWork && !c.Closed && !c.LeavingArea
            && ReferenceEquals(c.Area, area) && ReferenceEquals(c.Instance, instance);
        if (!SameContext() || instance.HasState(PostFightRestoredFlag)) return;
        // Require affirmative instance-local defeat evidence: Tick can run before AreaPopulation spawns Arakaali.
        bool defeated = instance.RememberedPosition("quest-npc-kill:" + Boss) is not null
            || instance.HasState(SinEntranceCompletedFlag(SinArakaaliType))
            || instance.HasState(YeenaArrivedFlag);
        if (!defeated) return;

        var outro = YeenaOutros.GetOrCreateValue(instance);
        long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool bridgeLowering = instance.HasState(BridgeLoweringFlag);
        if (!outro.BridgeRestored && bridgeLowering && ReadBridgeUnlockUtcMs(instance) > nowUtcMs)
            return;

        QuestObjectTypes.AreaPlacements? placed = null;
        if (!outro.PlacementsLoaded || !outro.BridgeRestored || !outro.ArchRestored)
        {
            placed = CampaignBossHelpers.AreaPlacements(c);
            if (!outro.PlacementsLoaded)
            {
                outro.YeenaMarker = placed.Of(YeenaPositionMarkerType).FirstOrDefault();
                outro.PlacementsLoaded = true;
            }
        }

        if (!outro.BridgeRestored && placed is not null)
        {
            if (placed.Of(BridgeType).FirstOrDefault() is { } bp)
            {
                var bridge = await CampaignBossHelpers.CreateOrAdoptGate(c, BridgeType, bp,
                    startLocked: false, lockedState: 1, unlockedState: 2, oneWay: true);
                if (!SameContext()) return;
                if (bridge is not null && !bridge.Locked)
                {
                    ReplaceGateCreate(area, bridge);
                    if (bridgeLowering)
                    {
                        instance.ClearState(BridgeLoweringFlag);
                        instance.ContentState.TryRemove(BridgeUnlockUtcKey, out _);
                    }
                    outro.BridgeRestored = true;
                }
            }
            else
            {
                if (bridgeLowering)
                {
                    instance.ClearState(BridgeLoweringFlag);
                    instance.ContentState.TryRemove(BridgeUnlockUtcKey, out _);
                }
                outro.BridgeRestored = true;
            }
        }

        if (!outro.ArchRestored && placed is not null)
        {
            if (placed.Of(BridgeTransitionType).FirstOrDefault() is { } btp)
            {
                var arch = await CampaignBossHelpers.CreateOrAdoptGate(c, BridgeTransitionType, btp,
                    startLocked: false, lockedState: 2, unlockedState: 1, oneWay: false);
                if (!SameContext()) return;
                if (arch is not null && !arch.Locked)
                {
                    ReplaceGateCreate(area, arch);
                    outro.ArchRestored = true;
                }
            }
            else
            {
                outro.ArchRestored = true;
            }
        }

        if (!SameContext()) return;
        bool yeenaReady = await StepYeenaOutro(c, area, instance, AreaTime(c), outro.YeenaMarker, SameContext);
        if (!SameContext()) return;
        if (outro.BridgeRestored && outro.ArchRestored && yeenaReady)
            instance.SetState(PostFightRestoredFlag);
    }

    public static async Task Tick(Player c)
    {
        if (c.Layout.Id != Area || !CurrentGameWork || !c.Connection.PlayerSent || c.Closed || c.LeavingArea || c.Paused) return;
        if (!Fights.TryGetValue(c.Instance, out var fight))
        {
            var found = c.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && IsBoss(p.Value.Variety));
            if (found.Value is null)
            {
                if (IsMonsterRunner(c)) await EnsurePostFightScene(c);
                return;
            }
            fight = Fights.GetValue(c.Instance, _ => new(found.Key, found.Value, c));
        }
        await fight.Gate.WaitAsync();
        try { await fight.Bind(c); if (IsMonsterRunner(c)) await fight.Step(c, AreaTime(c)); }
        finally { fight.Gate.Release(); }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose() { foreach (var fight in Fights) fight.Value.Stop(); }
    }

    sealed record EggEntry(uint Id, (int X, int Y) At, double HatchAt);
    sealed record WebPool((int X, int Y) At, double Radius, double Until);
    sealed record PendingHit(double At, int Gen, int Effect, (int X, int Y) Spot, (int X, int Y)? Origin, double Radius, bool Cone);
    sealed record CornerPoint(int X, int Y, uint MarkerId);

    internal sealed class Fight
    {
        internal readonly SemaphoreSlim Gate = new(1);
        readonly uint id;
        readonly SpawnedMonster boss;
        readonly InstanceState instance;
        readonly GameArea area;
        readonly HashSet<Player> players = [];
        readonly HashSet<Player> webAffected = [];
        readonly object webHolder = new();
        readonly List<CampaignBossHelpers.ArenaMarker> markers;
        readonly List<CornerPoint> corners = [];
        readonly List<EggEntry> eggs = [];
        readonly HashSet<uint> spiders = [];
        readonly List<WebPool> webs = [];
        readonly List<CampaignBossHelpers.TimedEffect> effects = [];
        readonly List<PendingHit> hits = [];
        readonly GlyphQuest.Placement? silkPlacement;
        readonly GlyphQuest.Placement? yeenaFoxPlacement;
        readonly GlyphQuest.Placement? yeenaMarkerPlacement;
        readonly GlyphQuest.Placement? bridgePlacement;
        readonly GlyphQuest.Placement? bridgeTransitionPlacement;
        CampaignBossHelpers.ArenaGate? bridgeGate;
        CampaignBossHelpers.ArenaGate? bridgeTransitionGate;
        CampaignBossHelpers.ArenaGate[] activeGates = [];
        readonly HashSet<Player> gatesPresented = [];
        readonly HashSet<Player> markersBound = [];
        readonly List<Player> stalePlayers = [];
        uint silkId, yeenaFoxId;
        NpcCatalog.Npc? silkNpcInfo;
        bool silkDevourAnimSent, silkIconHidden, silkDevourSent, bridgeTransitionSent;
        long bridgeUnlockUtcMs;
        double silkDeadline = double.NaN;
        double hideDeadline = double.NaN;
        (int X, int Y) hideDestination;
        bool hideUsedNative;
        double nextRelocate, nextEgg, nextWeb, nextSpecial, nextWebCheck, nextBasic, nextChaseAt;
        int cornerIndex, castStep;
        bool engaged, stopped, cleaned, yeenaOutroDone;
        readonly Func<bool> fightAlive;

        public Fight(uint objectId, SpawnedMonster monster, Player owner)
        {
            id = objectId; boss = monster; instance = owner.Instance; area = owner.Area;
            fightAlive = () => !stopped;
            var placed = CampaignBossHelpers.AreaPlacements(owner);
            List<GlyphQuest.Placement> markerPlacements = [];
            for (int n = 1; n <= 4; n++)
                markerPlacements.AddRange(placed.Of($"Metadata/MiscellaneousObjects/TeleportMarkerSerialized{n}"));
            markers = CampaignBossHelpers.RegisterSceneMarkers(instance, MarkerPrefix, markerPlacements);
            foreach (var m in markers)
                corners.Add(new(m.X, m.Y, m.Id));
            if (corners.Count < 2)
            {
                var mid = placed.Of("Metadata/Terrain/Act7/Area12Level2/Objects/ArakaaliArenaMiddle").FirstOrDefault();
                var center = mid is not null ? (mid.X, mid.Y) : boss.Walk.Position(AreaTime(owner));
                corners.Clear();
                corners.Add(new(center.X - 32, center.Y - 32, 0));
                corners.Add(new(center.X + 32, center.Y - 32, 0));
                corners.Add(new(center.X + 32, center.Y + 32, 0));
                corners.Add(new(center.X - 32, center.Y + 32, 0));
            }
            var startAt = boss.Walk.Position(AreaTime(owner));
            cornerIndex = Enumerable.Range(0, corners.Count)
                .MinBy(i => CampaignBossHelpers.Distance(startAt, (corners[i].X, corners[i].Y)));
            silkPlacement = placed.Of(SilkArakaaliType).FirstOrDefault();
            yeenaFoxPlacement = placed.Of(YeenaFoxVariety).FirstOrDefault();
            yeenaMarkerPlacement = placed.Of(YeenaPositionMarkerType).FirstOrDefault();
            bridgePlacement = placed.Of(BridgeType).FirstOrDefault();
            bridgeTransitionPlacement = placed.Of(BridgeTransitionType).FirstOrDefault();
            bridgeTransitionSent = instance.HasState(BridgeLoweringFlag);
            bridgeUnlockUtcMs = bridgeTransitionSent ? ReadBridgeUnlockUtcMs(instance) : 0;
        }

        void RefreshActiveGates()
        {
            activeGates = (bridgeGate, bridgeTransitionGate) switch
            {
                ({ } b, { } bt) => [b, bt],
                ({ } b, null) => [b],
                (null, { } bt) => [bt],
                _ => [],
            };
            gatesPresented.Clear();
        }

        async Task EnsureSceneObjects(Player runner)
        {
            bool dead = boss.Dead || boss.Life == 0;
            bool gatesChanged = false;
            if (bridgeGate is null && bridgePlacement is { } bp)
            {
                bool bridgeStillLocked = !dead || bridgeTransitionSent;
                bridgeGate = await CampaignBossHelpers.CreateOrAdoptGate(runner, BridgeType, bp,
                    startLocked: bridgeStillLocked, lockedState: 1, unlockedState: 2, oneWay: true);
                if (bridgeGate is not null)
                {
                    if (bridgeTransitionSent && bridgeGate.Locked)
                        SaveLoweringBridgeSceneObject(instance, bridgeGate);
                    else if (!bridgeGate.Locked)
                        ReplaceGateCreate(area, bridgeGate);
                    gatesChanged = true;
                }
            }
            if (bridgeTransitionGate is null && bridgeTransitionPlacement is { } btp)
            {
                // Preserve an already-locked state-2 arch across mid-fight hot-reload (engaged starts false on reload).
                string archKey = $"ArenaGate/{BridgeTransitionType}:{btp.X},{btp.Y}";
                bool adoptedLocked = !dead
                    && instance.World.SceneObjects.TryGetValue(archKey, out var existingArch)
                    && existingArch.Id != 0
                    && (existingArch.Object.TransitionState == 2 || existingArch.Object.Blocked);
                bridgeTransitionGate = await CampaignBossHelpers.CreateOrAdoptGate(runner, BridgeTransitionType, btp,
                    startLocked: !dead && (engaged || adoptedLocked), lockedState: 2, unlockedState: 1, oneWay: false);
                if (bridgeTransitionGate is not null)
                {
                    if (!bridgeTransitionGate.Locked) ReplaceGateCreate(area, bridgeTransitionGate);
                    gatesChanged = true;
                }
            }
            if (gatesChanged) RefreshActiveGates();

            if (silkId == 0 && !dead && !instance.HasState(SecondPhase) && !instance.HasState(SilkConsumedFlag)
                && silkPlacement is { } sp)
            {
                silkNpcInfo ??= Npcs.Find(SilkArakaaliType);
                if (instance.ContentState.TryGetValue(SilkIdStateKey, out var raw)
                    && uint.TryParse(raw, out uint existingSilk) && area.Objects.Has(existingSilk))
                {
                    silkId = existingSilk;
                }
                else if (silkNpcInfo is { Supported: true, Components: not null } silkNpc)
                {
                    uint sid = instance.World.TakeObjectId();
                    var obj = new NpcObject(sp.X, sp.Y, silkNpc.Components, sp.Rotation,
                        silkNpc.StateMachine, TransitionState: 1, Model: null, Height: sp.Z);
                    var previousView = Program.ViewOf.Value;
                    Program.ViewOf.Value = null;
                    bool created;
                    try
                    {
                        uint silkHash = InstanceEntities.ObjectTypeHash(SilkArakaaliType);
                        created = await SendWorldCreate(runner, sid,
                            () => InstanceEntities.CreateObject(sid, silkHash, obj.Blob()),
                            $"0x02bb create SilkArakaali 0x{sid:x} at ({sp.X}, {sp.Y})", wake: true);
                    }
                    finally { Program.ViewOf.Value = previousView; }
                    if (created)
                    {
                        silkId = sid;
                        instance.ContentState[SilkIdStateKey] = sid.ToString();
                    }
                }
            }
            if (yeenaFoxId == 0 && !instance.HasState(YeenaArrivedFlag))
            {
                var existingFox = area.Monsters.FirstOrDefault(
                    p => !p.Value.Dead && p.Value.Variety?.Id == YeenaFoxVariety);
                if (existingFox.Key != 0 && existingFox.Value is not null)
                {
                    yeenaFoxId = existingFox.Key;
                    CampaignBossHelpers.SetInvulnerable(runner, yeenaFoxId, existingFox.Value, true, buffRow: null);
                }
                else if (!dead && yeenaFoxPlacement is { } yfp)
                {
                    yeenaFoxId = await CampaignBossHelpers.SpawnAdd(runner, YeenaFoxVariety, boss.Level,
                        (yfp.X, yfp.Y), id, track: null, friendly: true, entranceGrace: true,
                        rarity: MonsterRarity.Normal, ownedCurrent: () => !stopped, unrisen: null,
                        scripted: true, onAdmitted: null);
                    if (yeenaFoxId != 0 && area.Monsters.TryGetValue(yeenaFoxId, out var fox))
                        CampaignBossHelpers.SetInvulnerable(runner, yeenaFoxId, fox, true, buffRow: null);
                }
            }
        }

        async Task<bool> RemoveSilk(Player runner)
        {
            if (silkId == 0)
            {
                instance.SetState(SilkConsumedFlag);
                instance.ContentState.TryRemove(SilkIdStateKey, out _);
                return true;
            }
            uint removing = silkId;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            bool removed;
            try
            {
                if (!silkDevourSent && !silkIconHidden)
                {
                    var silkComponents = (silkNpcInfo ?? Npcs.Find(SilkArakaaliType))?.Components;
                    int miIdx = silkComponents?.ToList().IndexOf("MinimapIcon") ?? -1;
                    if (miIdx >= 0)
                    {
                        var hideIcon = InstanceEntities.HideMinimapIcon(removing, (byte)miIdx);
                        if (!await SendWorldRecord(runner, removing, () => hideIcon,
                            "[Arakaali] hide Silk minimap icon"))
                            return false;
                        silkIconHidden = true;
                    }
                }
                removed = await TrySendWorldRemoval(runner, removing,
                    $"0x02bd remove SilkArakaali 0x{removing:x}");
            }
            finally { Program.ViewOf.Value = previousView; }
            if (!removed) return false;
            silkId = 0;
            instance.SetState(SilkConsumedFlag);
            instance.ContentState.TryRemove(SilkIdStateKey, out _);
            return true;
        }

        async Task TrySendSilkDevour(Player c)
        {
            uint targetSilk = silkId;
            if (targetSilk == 0 || silkDevourSent) return;
            var silkComponents = (silkNpcInfo ?? Npcs.Find(SilkArakaaliType))?.Components;
            int miIdx = silkComponents?.ToList().IndexOf("MinimapIcon") ?? -1;
            int trIdx = silkComponents?.ToList().IndexOf("Transitionable") ?? -1;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = null;
            try
            {
                if (!silkDevourAnimSent)
                {
                    var animPacket = InstanceProtocol.AnimationUpdate(targetSilk, 0, 1, 1);
                    if (!await SendWorldRecord(c, targetSilk, () => animPacket,
                        "[Arakaali] Silk devour animation"))
                        return;
                    silkDevourAnimSent = true;
                }
                if (miIdx >= 0 && !silkIconHidden)
                {
                    var hideIcon = InstanceEntities.HideMinimapIcon(targetSilk, (byte)miIdx);
                    if (!await SendWorldRecord(c, targetSilk, () => hideIcon,
                        "[Arakaali] hide Silk minimap icon"))
                        return;
                    silkIconHidden = true;
                }
                if (trIdx >= 0)
                {
                    var trPacket = InstanceEntities.TransitionableUpdate(targetSilk, (byte)trIdx, 2);
                    if (!await SendWorldRecord(c, targetSilk, () => trPacket, "[Arakaali] Silk transitions"))
                        return;
                }
                silkDevourSent = true;
            }
            finally { Program.ViewOf.Value = previousView; }
        }

        async Task StepPostFight(Player c, double now)
        {
            if (silkId != 0) await RemoveSilk(c);
            if (bridgeTransitionGate is { Locked: true }
                && await CampaignBossHelpers.TrySetGateLocked(c, bridgeTransitionGate, false))
                ReplaceGateCreate(area, bridgeTransitionGate);

            if (bridgeGate is { Locked: true })
            {
                long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!bridgeTransitionSent)
                {
                    var trBytes = InstanceEntities.TransitionableUpdate(
                        bridgeGate.Id, (byte)bridgeGate.TransitionableIndex, 2);
                    if (await SendWorldRecord(c, bridgeGate.Id, () => trBytes, "[Arakaali] bridge lowers"))
                    {
                        bridgeTransitionSent = true;
                        bridgeUnlockUtcMs = nowUtcMs + (long)Math.Round(BridgeLowerSeconds * 1000);
                        instance.SetState(BridgeLoweringFlag);
                        instance.ContentState[BridgeUnlockUtcKey] =
                            bridgeUnlockUtcMs.ToString(CultureInfo.InvariantCulture);
                        SaveLoweringBridgeSceneObject(instance, bridgeGate);
                        ReplaceGateCreate(area, bridgeGate, stateOverride: 2, blockedOverride: true);
                    }
                }
                else if (nowUtcMs >= bridgeUnlockUtcMs)
                {
                    var blkBytes = InstanceEntities.BlockageUpdate(bridgeGate.Id, false);
                    if (await SendWorldRecord(c, bridgeGate.Id, () => blkBytes, "[Arakaali] bridge blockage open"))
                    {
                        bridgeGate.Locked = false;
                        bridgeTransitionSent = false;
                        bridgeUnlockUtcMs = 0;
                        instance.ClearState(BridgeLoweringFlag);
                        instance.ContentState.TryRemove(BridgeUnlockUtcKey, out _);
                        if (bridgePlacement is { } bp)
                            CampaignBossHelpers.RestoreGate(instance, bridgeGate.Id, BridgeType, bp, false, 1, 2);
                        ReplaceGateCreate(area, bridgeGate);
                        foreach (var p in CampaignBossHelpers.ActivePlayers(c))
                            CampaignBossHelpers.SyncGateForPlayer(p, bridgeGate);
                    }
                }
            }

            if (!yeenaOutroDone && await StepYeenaOutro(c, area, instance, now, yeenaMarkerPlacement, fightAlive))
            {
                yeenaFoxId = 0;
                yeenaOutroDone = true;
            }
        }

        public async Task Bind(Player c)
        {
            stalePlayers.Clear();
            foreach (var p in players)
                if (p.Closed || p.LeavingArea || !ReferenceEquals(p.Instance, instance))
                    stalePlayers.Add(p);
            if (stalePlayers.Count > 0)
            {
                foreach (var stale in stalePlayers)
                {
                    players.Remove(stale);
                    gatesPresented.Remove(stale);
                    markersBound.Remove(stale);
                    if (activeGates.Length > 0)
                        CampaignBossHelpers.ReleaseGatesForPlayer(stale, activeGates);
                }
                stalePlayers.Clear();
            }
            players.Add(c);
            await EnsureSceneObjects(c);
            if (stopped || c.Closed || c.LeavingArea || !ReferenceEquals(c.Area, area)) return;
            if (activeGates.Length > 0 && !gatesPresented.Contains(c))
            {
                await CampaignBossHelpers.PresentGatesForPlayer(c, activeGates);
                if (!stopped && !c.Closed && !c.LeavingArea && ReferenceEquals(c.Area, area))
                    gatesPresented.Add(c);
            }
            if (stopped || c.Closed || c.LeavingArea || !ReferenceEquals(c.Area, area)) return;
            if (markers.Count > 0 && !markersBound.Contains(c) && MonsterShown(c, id) && !MonsterAsleep(c, id))
            {
                if (await CampaignBossHelpers.BindSceneMarkers(c, markers, "[Arakaali] arena teleport marker"))
                    markersBound.Add(c);
            }
        }
        IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));

        async Task All(Func<Player, byte[]?> message)
        {
            var observers = Present.Concat(InGame.Keys.Where(p => ReferenceEquals(p.Instance, instance)
                && !p.Closed && !p.LeavingArea)).Distinct().ToArray();
            if (observers.FirstOrDefault(p => MonsterShown(p, id) && !MonsterAsleep(p, id)) is { } p)
            {
                await SendWorldRecord(p, id, [], null, atGate: () =>
                    !stopped && CurrentGameWork && !p.Closed && !p.LeavingArea
                        && MonsterShown(p, id) && !MonsterAsleep(p, id) ? message(p) : null);
            }
        }

        public async Task Step(Player c, double now)
        {
            if (stopped || !CurrentGameWork || c.Paused) return;
            await CampaignBossHelpers.ExpireEffects(c, effects, now);
            webs.RemoveAll(w => now >= w.Until);

            if (boss.Dead || boss.Life == 0)
            {
                if (!cleaned)
                {
                    cleaned = true;
                    hideDeadline = double.NaN;
                    CampaignBossHelpers.SetInvulnerable(c, id, boss, false);
                    await ClearWebDebuffs();
                    await CampaignBossHelpers.ClearAllEffects(c, effects);
                    await CampaignBossHelpers.RetireMonsters(c, eggs.Select(e => e.Id).Concat(spiders));
                    eggs.Clear(); spiders.Clear(); hits.Clear(); webs.Clear();
                    await RemoveSilk(c);
                }
                await StepPostFight(c, now);
                return;
            }

            await UpdateWebDebuffs(now);
            await TickEggs(c, now);
            await ResolveHits(c, now);

            boss.LifePhases ??= Phases(c, boss.Variety!)!;
            var phases = boss.LifePhases;

            // Handle Silk 50% phase transition with SetInvulnerable.
            if (phases.Completed == 0)
            {
                if (!double.IsNaN(silkDeadline))
                {
                    if (now < silkDeadline)
                    {
                        if (silkId != 0 && !silkDevourSent) await TrySendSilkDevour(c);
                        return;
                    }
                    c.Instance.SetState(SecondPhase);
                    boss.Life = Math.Max(boss.Life, (uint)((ulong)boss.MaxLife * 60 / 100));
                    if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                        c.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = SecondStance } };
                    await All(p => StanceUpdateLocked(p, id, now));
                    await SendWorldRecord(c, id, InstanceProtocol.LifeUpdate(id, boss.Life), "[Arakaali] heals on consuming Silk");
                    await RemoveSilk(c);
                    if (stopped || !CurrentGameWork) return;
                    CampaignBossHelpers.SetInvulnerable(c, id, boss, false);
                    phases.Finish();
                    silkDeadline = double.NaN;
                    boss.BusyUntil = now + 0.5;
                    nextRelocate = now + 10;
                    nextEgg = now + 4;
                    nextWeb = now + 3;
                    Console.WriteLine("[Arakaali] second stance ready");
                    return;
                }
                if (phases.Active || phases.Begin(boss.Life, boss.MaxLife))
                {
                    if (!Present.Any(p => p.PlayerLife > 0 && MonsterShown(p, id) && !MonsterAsleep(p, id))) return;
                    boss.ActionGeneration++; boss.SwingGeneration = null;
                    boss.FlinchUntil = 0; boss.StunSerial++;
                    hits.Clear();
                    CampaignBossHelpers.SetInvulnerable(c, id, boss, true);
                    boss.BusyUntil = silkDeadline = now + SilkSeconds;
                    await All(_ => InstanceProtocol.AnimationUpdate(id, 0, SilkClip, 1));
                    if (silkId != 0 && !silkDevourSent) await TrySendSilkDevour(c);
                    Console.WriteLine("[Arakaali] consumes Silk before the second stance");
                    return;
                }
            }
            else if (silkId != 0)
            {
                await RemoveSilk(c);
            }

            // Handle active corner-to-corner relocation.
            if (!double.IsNaN(hideDeadline))
            {
                if (now < hideDeadline) return;
                hideDeadline = double.NaN;
                boss.Walk.Teleport(hideDestination.X, hideDestination.Y, now);
                if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    c.Instance.World.MonsterOrigins[id] = origin with
                    {
                        Object = origin.Object with
                        {
                            GridX = hideDestination.X,
                            GridY = hideDestination.Y,
                            StateMachine = boss.States ?? origin.Object.StateMachine,
                        }
                    };
                if (!hideUsedNative)
                {
                    await SetWorldHidden(c, id, boss, false);
                    await CampaignBossHelpers.SpawnTimedEffect(c, effects, hideDestination, WebBurstArt, now + 1.2, scale: 1.3f);
                }
                hideUsedNative = false;
                CampaignBossHelpers.SetInvulnerable(c, id, boss, false);
                boss.BusyUntil = now + 0.6;
                Console.WriteLine($"[Arakaali] relocated to corner {hideDestination}");
                return;
            }

            var pos = boss.Walk.Position(now);
            var target = CampaignBossHelpers.NearestLivingTarget(c, pos, now, 240, id);
            if (target is null) return;
            boss.Target = target;
            boss.Aggro = true;
            if (!engaged)
            {
                engaged = true;
                nextRelocate = now + 18;
                nextEgg = now + 7;
                nextWeb = now + 5;
                nextSpecial = now + 1.5;
                nextBasic = 0;
                nextChaseAt = 0;
                if (bridgeTransitionGate is not null
                    && await CampaignBossHelpers.TrySetGateLocked(c, bridgeTransitionGate, true))
                    ReplaceGateCreate(area, bridgeTransitionGate);
                if (silkId != 0 && instance.SetState(SilkSpokeFlag))
                {
                    ushort npcRow = VoiceLines.NpcRow(SilkArakaaliType) ?? SilkArakaaliNpcRowFallback;
                    ushort audioRow = VoiceLines.Row("SilkPreBoss") ?? SilkPreBossAudioRowFallback;
                    foreach (var p in Present.ToArray())
                    {
                        try
                        {
                            await Send(p, InstanceNpcs.TextAudio(silkId, npcRow, audioRow, delayMs: 0, mode: 2),
                                $"0x01c7 SilkPreBoss 0x{silkId:x} (NPCs {npcRow}, NPCTextAudio {audioRow})");
                        }
                        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                    }
                }
            }
            if (!boss.BossBarShown && boss.Variety is { BossHealthBar: true })
            {
                boss.BossBarShown = true;
                foreach (var p in Present.Where(p => MonsterShown(p, id) && !MonsterAsleep(p, id) && BossBars(p).Add(id)))
                {
                    try { await ShowBossLifeBar(id, boss, p); }
                    catch (Exception ex) when (ErebixDarkness.IsOutputFailure(p, ex)) { }
                }
            }

            if (boss.Busy(now) || now < boss.FlinchUntil || MonsterActionFactor(boss, now) == 0) return;

            bool second = phases.Completed > 0;
            var aim = target.Walk.Position(now);
            double dist = CampaignBossHelpers.Distance(pos, aim);

            // Corner-to-corner relocation: use native ArakaaliHide[6885] targeting the created TeleportMarkerSerialized
            // scene object once bound on the area; fall back to server-hidden travel only if no placed markers exist.
            if (now >= nextRelocate && corners.Count >= 2)
            {
                nextRelocate = now + (second ? 16 : 21);
                int nextCorner = (cornerIndex + 1 + AreaRng(c).Next(corners.Count - 1)) % corners.Count;
                cornerIndex = nextCorner;
                var corner = corners[cornerIndex];
                if (corner.MarkerId != 0 && !Scenes(c).Contains(corner.MarkerId))
                    await CampaignBossHelpers.BindSceneMarkers(c, markers, "[Arakaali] arena teleport marker");
                // Do not emit 0x01ab (WorldOrder.First) targeting a marker created in the same lockstep frame (0x02bb WorldOrder.Last).
                bool nativeHide = corner.MarkerId != 0 && Scenes(c).Contains(corner.MarkerId)
                    && !c.Area.Delta.HasCreateFor(corner.MarkerId, c);
                boss.ActionGeneration++; boss.SwingGeneration = null;
                boss.FlinchUntil = 0; boss.StunSerial++;
                boss.Walk.Order(pos.X, pos.Y, now);
                if (nativeHide)
                {
                    hideDestination = (corner.X, corner.Y);
                    hideUsedNative = true;
                    CampaignBossHelpers.SetInvulnerable(c, id, boss, true);
                    var hideActor = CampaignBossHelpers.ActionActor(c);
                    ushort hideSeq = NextMonsterMoveSequence(hideActor, boss);
                    bool sent = await SendMonsterAction(hideActor, id, boss, boss.ActionGeneration, () =>
                        InstanceProtocol.ActionStarted(id, pos.X, pos.Y, corner.X, corner.Y,
                            Skill(HideEffect), hideSeq, hideActor.MonsterOrderFlags, targetObjectId: corner.MarkerId),
                        "[Arakaali] ArakaaliHide");
                    if (!sent)
                    {
                        hideUsedNative = false;
                        CampaignBossHelpers.SetInvulnerable(c, id, boss, false);
                        return;
                    }
                    hideDeadline = now + HideSeconds;
                    boss.BusyUntil = hideDeadline;
                    Console.WriteLine($"[Arakaali] native ArakaaliHide to corner {cornerIndex + 1} (marker 0x{corner.MarkerId:x}) at {hideDestination}");
                    return;
                }
                hideDestination = CampaignBossHelpers.WalkableNear(c, (corner.X, corner.Y));
                hideUsedNative = false;
                await CampaignBossHelpers.SpawnTimedEffect(c, effects, pos, WebBurstArt, now + 1.2, scale: 1.3f);
                CampaignBossHelpers.SetInvulnerable(c, id, boss, true);
                await SetWorldHidden(c, id, boss, true);
                hideDeadline = now + HideSeconds;
                boss.BusyUntil = hideDeadline;
                Console.WriteLine($"[Arakaali] hiding (fallback) to relocate to corner {cornerIndex + 1} at {hideDestination}");
                return;
            }

            // Hatching spiderling eggs (5567 P1 / 5570 P2).
            if (now >= nextEgg && eggs.Count < 4)
            {
                int eggEffect = second ? EggP2Effect : EggP1Effect;
                nextEgg = now + (second ? 15 : 11);
                if (await Cast(c, eggEffect, aim, now) is not null)
                {
                    int count = second ? 3 : 2;
                    for (int i = 0; i < count; i++)
                    {
                        double angle = AreaRng(c).NextDouble() * Math.Tau;
                        var spot = CampaignBossHelpers.RingSpot(c, aim, angle, 10 + AreaRng(c).Next(14));
                        uint eggId = await CampaignBossHelpers.SpawnAdd(c, EggVariety, boss.Level, spot, id,
                            entranceGrace: true, ownedCurrent: () => !stopped && !boss.Dead);
                        if (eggId != 0)
                            eggs.Add(new(eggId, spot, now + EggHatchSeconds));
                    }
                    return;
                }
            }

            // Slowing web pools (5221 P1 / 5222 P2).
            if (now >= nextWeb)
            {
                int webEffect = second ? WebP2Effect : WebP1Effect;
                nextWeb = now + (second ? 7 : 10);
                if (await Cast(c, webEffect, aim, now) is { } gen)
                {
                    int count = second ? 2 : 1;
                    for (int i = 0; i < count; i++)
                    {
                        var spot = i == 0 ? aim : CampaignBossHelpers.RingSpot(c, aim, AreaRng(c).NextDouble() * Math.Tau, 14);
                        webs.Add(new(spot, 11, now + 10));
                        await CampaignBossHelpers.SpawnTimedEffect(c, effects, spot, WebBurstArt, now + 10, scale: 1.3f);
                        hits.Add(new(now + 0.55, gen, webEffect, spot, pos, 10, false));
                    }
                    return;
                }
            }

            // Primary Phase 1 / Phase 2 combat rotation.
            if (now >= nextSpecial)
            {
                int step = castStep++;
                int chosen;
                if (!second)
                {
                    chosen = dist <= 18 && step % 3 == 0 ? CleaveEffect
                        : step % 2 == 0 ? (step % 6 == 0 ? TendrilsLeft : step % 6 == 2 ? TendrilsRight : TendrilsCenter)
                        : MortarEffect;
                }
                else
                {
                    chosen = dist <= 20 && step % 4 == 0 ? ComboEffect
                        : step % 3 == 0 ? (step % 6 == 0 ? SuperRiptideEffect : RiptideEffect)
                        : (step % 3 == 1 ? LaserCenter : AreaRng(c).Next(2) == 0 ? LaserLeft : LaserRight);
                }

                if (await Cast(c, chosen, aim, now) is { } actionGen)
                {
                    var atk = Attack(c, boss.Variety!, boss.Level, chosen);
                    nextSpecial = now + Math.Max(1.2, atk.Seconds * 0.8);
                    if (chosen is CleaveEffect or ComboEffect)
                    {
                        hits.Add(new(now + atk.Seconds * 0.45, actionGen, chosen, aim, pos, 20, true));
                    }
                    else if (chosen is TendrilsCenter or TendrilsLeft or TendrilsRight)
                    {
                        for (int pulse = 0; pulse < 3; pulse++)
                            hits.Add(new(now + 0.55 + pulse * 0.7, actionGen, chosen, aim, pos, 46, true));
                    }
                    else if (chosen is LaserCenter or LaserLeft or LaserRight)
                    {
                        await CampaignBossHelpers.SpawnTimedEffect(c, effects, aim, BeamNovaArt, now + atk.Seconds);
                        for (int pulse = 0; pulse < 4; pulse++)
                            hits.Add(new(now + 0.65 + pulse * 0.65, actionGen, chosen, aim, pos, 62, true));
                    }
                    else if (chosen is RiptideEffect or SuperRiptideEffect)
                    {
                        int waves = chosen == SuperRiptideEffect ? 3 : 1;
                        for (int w = 0; w < waves; w++)
                        {
                            var burst = CampaignBossHelpers.RingSpot(c, aim, w * 2.09, w == 0 ? 0 : 12);
                            await CampaignBossHelpers.SpawnTimedEffect(c, effects, burst, BeamNovaArt, now + 1.2 + w * 0.55);
                            hits.Add(new(now + 0.6 + w * 0.55, actionGen, chosen, burst, pos, 18, false));
                        }
                    }
                    else if (chosen == MortarEffect)
                    {
                        for (int m = 0; m < 3; m++)
                        {
                            var drop = m == 0 ? aim : CampaignBossHelpers.RingSpot(c, aim, m * Math.PI, 11);
                            await CampaignBossHelpers.SpawnTimedEffect(c, effects, drop, WebBurstArt, now + 1.2);
                            hits.Add(new(now + 0.75 + m * 0.15, actionGen, chosen, drop, pos, 11, false));
                        }
                    }
                }
                return;
            }

            // Basic melee/chase between specials so cooldown gaps never leave Arakaali idle.
            if (dist <= 20 && now >= nextBasic && hits.Count == 0)
            {
                nextBasic = now + 1.2;
                int basicEffect = second ? ComboEffect : CleaveEffect;
                if (await Cast(c, basicEffect, aim, now) is { } basicGen)
                {
                    var atk = Attack(c, boss.Variety!, boss.Level, basicEffect);
                    hits.Add(new(now + atk.Seconds * 0.45, basicGen, basicEffect, aim, pos, 20, true));
                }
                return;
            }
            if (now >= nextChaseAt)
            {
                nextChaseAt = now + 0.7;
                if (dist > 14)
                    await Act6To8Driver.MoveToward(c, id, boss, aim, now, stopRange: 12, requireArrival: true);
            }
        }

        async Task<int?> Cast(Player c, int effect, (int X, int Y) aim, double now)
        {
            var actor = CampaignBossHelpers.ActionActor(c);
            var atk = Attack(actor, boss.Variety!, boss.Level, effect);
            var pos = boss.Walk.Position(now);
            boss.Walk.Order(pos.X, pos.Y, now);
            int generation = ++boss.ActionGeneration;
            boss.SwingGeneration = null;
            boss.BusyUntil = now + Math.Max(0.7, atk.Seconds) + 0.15 + actor.LockstepActionTail;
            ushort seq = NextMonsterMoveSequence(actor, boss);
            bool sent = await SendMonsterAction(actor, id, boss, generation, () =>
                InstanceProtocol.ActionStarted(id, pos.X, pos.Y, aim.X, aim.Y, Skill(effect), seq, actor.MonsterOrderFlags),
                $"[Arakaali] {Game.SkillsFor(actor).EffectId(effect)}");
            return sent ? generation : null;
        }

        async Task TickEggs(Player c, double now)
        {
            spiders.RemoveWhere(sid => !c.Area.Monsters.TryGetValue(sid, out var m) || !CampaignBossHelpers.Alive(m));
            for (int i = eggs.Count - 1; i >= 0; i--)
            {
                var egg = eggs[i];
                if (!c.Area.Monsters.TryGetValue(egg.Id, out var m) || !CampaignBossHelpers.Alive(m))
                {
                    eggs.RemoveAt(i);
                    continue;
                }
                if (now < egg.HatchAt) continue;
                eggs.RemoveAt(i);
                var at = m.Walk.Position(now);
                await CampaignBossHelpers.RetireMonsters(c, [egg.Id]);
                int room = Math.Max(0, 12 - spiders.Count);
                int toSpawn = Math.Min(2, room);
                for (int k = 0; k < toSpawn; k++)
                {
                    var spot = CampaignBossHelpers.RingSpot(c, at, k * Math.PI, 4);
                    await CampaignBossHelpers.SpawnAdd(c, HatchVariety, boss.Level, spot, id, spiders,
                        ownedCurrent: () => !stopped && !boss.Dead);
                }
            }
        }

        async Task ResolveHits(Player c, double now)
        {
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                var h = hits[i];
                if (h.At > now) continue;
                hits.RemoveAt(i);
                if (h.Gen != boss.ActionGeneration || MonsterActionFactor(boss, now) == 0 || boss.WorldHidden) continue;
                var atk = Attack(c, boss.Variety!, boss.Level, h.Effect);
                if (atk.Damage.IsZero) continue;
                foreach (var p in Present.ToArray())
                    await ArenaHazards.Hit(p, id, boss, atk, at =>
                    {
                        if (!h.Cone || h.Origin is not { } origin)
                            return CampaignBossHelpers.Distance(at, h.Spot) <= h.Radius;
                        double d = CampaignBossHelpers.Distance(at, origin);
                        if (d > h.Radius) return false;
                        double facing = Math.Atan2(h.Spot.Y - origin.Y, h.Spot.X - origin.X);
                        double angle = Math.Atan2(at.Y - origin.Y, at.X - origin.X);
                        return Math.Abs(Math.IEEERemainder(angle - facing, Math.Tau)) <= 0.65;
                    }, () => !stopped && CampaignBossHelpers.Alive(boss));
            }
        }

        async Task UpdateWebDebuffs(double now)
        {
            if (now < nextWebCheck) return;
            nextWebCheck = now + 0.25;
            foreach (var p in Present.ToArray())
            {
                bool inWeb = p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)
                    && webs.Any(w => now < w.Until && CampaignBossHelpers.Distance(p.Walk.Position(now), w.At) <= w.Radius);
                if (inWeb)
                {
                    lock (webAffected)
                    {
                        if (stopped) return;
                        webAffected.Add(p);
                    }
                    await HoldPlayerDebuff(p, webHolder, WebBuffRow, id, WebSlowStats);
                    if (stopped) ClearHeldPlayerDebuffOnUnload(p, webHolder);
                }
                else
                {
                    bool removed;
                    lock (webAffected) removed = webAffected.Remove(p);
                    if (removed)
                        await ReleasePlayerDebuff(p, webHolder);
                }
            }
        }

        async Task ClearWebDebuffs()
        {
            Player[] held;
            lock (webAffected) { held = [.. webAffected]; webAffected.Clear(); }
            foreach (var p in held)
                await ReleasePlayerDebuff(p, webHolder);
        }

        public void Stop()
        {
            Player[] held;
            lock (webAffected)
            {
                stopped = true;
                held = [.. webAffected];
                webAffected.Clear();
            }
            foreach (var p in held)
                ClearHeldPlayerDebuffOnUnload(p, webHolder);
            int silkMinimapIconIdx = silkId != 0 && !silkDevourSent && !silkIconHidden
                ? (silkNpcInfo ?? Npcs.Find(SilkArakaaliType))?.Components?.ToList().IndexOf("MinimapIcon") ?? -1
                : -1;
            void Retire(GameArea current)
            {
                if (activeGates.Length > 0)
                    CampaignBossHelpers.ReleaseGatesForArea(current, activeGates);
                gatesPresented.Clear();
                markersBound.Clear();
                CampaignBossHelpers.ClearInvulnerableOnUnload(current, id, boss);
                hits.Clear(); webs.Clear();
                var retiring = eggs.Select(e => e.Id).Concat(spiders).ToList();
                // Keep instance-owned YeenaFox alive across hot-reload until YeenaArrivedFlag is set so either
                // the reloaded Fight or corpse-free EnsurePostFightScene can adopt and finish her walk.
                if (yeenaFoxId != 0 && instance.HasState(YeenaArrivedFlag))
                {
                    if (current.Monsters.TryGetValue(yeenaFoxId, out var fox))
                        CampaignBossHelpers.ClearInvulnerableOnUnload(current, yeenaFoxId, fox);
                    retiring.Add(yeenaFoxId);
                }
                yeenaFoxId = 0;
                eggs.Clear(); spiders.Clear();
                if (retiring.Count > 0)
                    CampaignBossHelpers.RetireMonsters(current, instance.World, retiring);
                if (silkId != 0)
                {
                    if (!silkDevourSent && !silkIconHidden && silkMinimapIconIdx >= 0)
                        current.Delta.Add(silkId,
                            InstanceEntities.HideMinimapIcon(silkId, (byte)silkMinimapIconIdx),
                            "[Arakaali] hide Silk minimap icon (unload)");
                    current.Delta.RemoveSharedObject(silkId, InstanceProtocol.RemoveObject(silkId));
                    instance.ContentState.TryRemove(SilkIdStateKey, out _);
                    silkId = 0;
                }
                foreach (var fx in effects)
                    current.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
                effects.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }
    }
}
