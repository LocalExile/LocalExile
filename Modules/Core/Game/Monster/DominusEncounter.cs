using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Act 3 — The Upper Sceptre of God (<c>1_3_18_2</c>) client-native Dominus &amp; Scion Cage controller:
/// <list type="bullet">
/// <item><b>Rooftop staging, environments &amp; props</b>: Drives <c>Pope.ot</c>'s 6-state <c>Transitionable</c>
/// balcony machine (<c>State 1</c> untargetable → <c>State 2</c> jump-up/greeting → <c>State 3</c> taunt +
/// <c>TowerSpawnerLoop</c> glass shatter → <c>State 4</c> fight line + <c>jump_down</c> clip 7 → <c>State 6</c>
/// death line + <c>DominusDeathTeleport</c> to <c>DeathPortalLocator</c>), <c>AreaEnvironments</c> rows 114–118
/// (<c>S→C 0x00df</c>), and P2 <c>TowerSpawnerPortals</c> floor circles.</item>
/// <item><b>Phase 1 (<c>Pope</c>, High Templar Dominus)</b>: Native <c>Actions::Dominus*</c> casts for Touch of God
/// (<c>DominusLightningSlam</c>, radius 25), <c>DominusChillingBond</c> 1–4 with <c>BeamEffectObject</c> links
/// (<c>MiscBeams[17]</c>, width 3), <c>DominusLightningSouls</c> projectile stream, <c>DominusDash</c> + Shocked
/// Ground trail, <c>DominusMark</c> (buff 225) + <c>DemonModularTowerLoop</c> suicide adds (buff 266 /
/// <c>DominusDemonSuicideExplosion</c>), and <c>DominusDeathTeleport</c> into <c>Dominusdemon</c>.</item>
/// <item><b>Phase 2 (<c>Dominusdemon</c>, Dominus, Ascendant)</b>: Native <c>DominusBloodRain</c> (client splash ring
/// 34..228 cells) paired with stationary <c>MiscObjects[29]</c> <c>DominusBloodRainShield</c>, <c>3_18_3_demon_rain</c>
/// weather, and table Corrupted Blood DPS (buff 238) outside radius 34; plus native <c>DominusDemonCleave</c> (radius 35),
/// 5-ball <c>DominusDemonProjectile</c> mortar volley, <c>DominusDemonCharge</c>, <c>DominusGrab</c> (1.16 s pull),
/// <c>Melee</c>, and <c>TowerSpawnerPortals</c> adds.</item>
/// <item><b>Upper Sceptre Scion Cage</b>: Per-instance cage object unlocking <c>ScionUnlocked</c> and audio row 484.</item>
/// </list>
/// </summary>
public static partial class DominusEncounter
{
    public const string Area = "1_3_18_2";
    public const string DominusP1 = "Metadata/Monsters/Pope/Pope";
    public const string DominusP2 = "Metadata/Monsters/Dominusdemon/Dominusdemon";
    public const string ChillingBondTotem = "Metadata/Monsters/Totems/ChillingBondTotem";
    public const string MiscreationLoop = "Metadata/Monsters/DemonModular/DemonModularTowerLoop";

    static readonly string[] PortalAddVarieties =
    [
        "Metadata/Monsters/DemonModular/DemonModularTowerPortal",
        "Metadata/Monsters/DemonFemale/DemonFemalePortal",
        "Metadata/Monsters/DemonModular/DemonFemaleRangedPortal",
    ];

    static readonly string[] Wave1Legionnaires =
    [
        "Metadata/Monsters/Axis/AxisEliteSoldierBoss1",
        "Metadata/Monsters/Axis/AxisEliteSoldierBoss2",
        "Metadata/Monsters/Axis/AxisCasterBoss1",
    ];

    static readonly string[] Wave2Miscreations =
    [
        "Metadata/Monsters/DemonFemale/DemonFemaleBoss1",
        "Metadata/Monsters/DemonModular/DemonFemaleRangedBoss1",
        "Metadata/Monsters/DemonModular/DemonModularBoss1",
    ];

    public const string ScionNpcType = "Metadata/NPC/Act3/Scion";
    public const string ScionCageType = "Metadata/NPC/Act3/ScionCage";
    public const string ScionUnlockedFlag = "ScionUnlocked";
    const ushort ScionUnlockedAudioRow = 484; // NPCTextAudio 484 ScionUnlocked
    const ushort ScionFallbackNpcRow = 58;    // NPCs row 58 Metadata/NPC/Act3/Scion

    const string DeathPortalLocatorType = "Metadata/Monsters/Pope/DeathPortalLocator";
    const string TowerSpawnerLoopType = "Metadata/Monsters/Demonmodular/TowerSpawners/TowerSpawnerLoop";
    const string TowerSpawnerPortalsType = "Metadata/Monsters/Demonmodular/TowerSpawners/TowerSpawnerPortals";
    const string BloodRainShieldType = "Metadata/Effects/Spells/monsters_effects/act3/dominus/sheild/Shield";

    const string EnvKey = "dominus";
    const ushort EnvRooftop = 114;     // 3_18_3
    const ushort EnvBossMusic = 115;   // 3_18_3_bossmusic
    const ushort EnvDemon = 116;       // 3_18_3_demon
    const ushort EnvDemonRain = 117;   // 3_18_3_demon_rain (blood_rain.pet)
    const ushort EnvSilent = 118;      // 3_18_3_silent

    const ushort ColdBeamBuffRow = 223;       // chilling_bond_in_beam
    const ushort DominusMarkBuffRow = 225;    // dominus_mark
    const ushort CorruptedBloodBuffRow = 238; // corrupted_blood
    const ushort TowerDemonExplodeBuff = 266; // tower_demon_explode
    const ushort ChillingBondBeamRow = 17;    // MiscBeams[17] ChillingBondBeam (icebeam.ao)
    const ushort ChillingBondStartSfx = 198;  // MiscAnimated[198] ChillingBondStartSound
    const ushort ChillingBondStopSfx = 199;   // MiscAnimated[199] ChillingBondStopSound
    const ushort DominusGrabEndSfx = 274;     // MiscAnimated[274] DominusGrabEnd

    // Exact inner radius of client DominusBloodRain splash annulus (3.29.3c 0x14129b820: sqrt(1156.0) = 34 cells).
    const int SafeBubbleRadius = 34;
    // Matches PalaceChillingBond.ChillingBondWidth.
    const double BeamHalfWidth = 3.0;
    const double ChillingBondLinkDelay = 0.10;
    const uint PopeJumpDownClip = 7;          // Pope.act Emerge = jump_down (4000 ms)
    const uint PopeSpellRaiseClip = 16;       // Pope.act SpellAreaOfEffect = spell_raise (1933 ms)
    const double PopeJumpDownSeconds = 4.0;
    const double PopeDeathTeleportSeconds = 4.0;
    const string P1StartedKey = "dominus-p1";
    static readonly string P1DyingFlag = Quests.InstanceFlag("dominus-p1-dying");

    // Native GrantedEffects rows for Pope (MV 1678) and Dominusdemon (MV 1688).
    const int FirstChillingBond = 2673, ChillingBondVariants = 4;
    const int LightningSoulsSkill = 2677;
    const int LightningSlamSkill = 2679;
    const int DominusMarkSkill = 2682;
    const int DemonSuicideExplosionSkill = 2683;
    const int DominusDashSkill = 2744;
    const int DeathTeleportSkill = 2941;

    const int DemonMeleeSkill = 406;
    const int DemonCleaveSkill = 2717;
    const int DemonProjectileSkill = 2722;
    const int DemonChargeSkill = 2743;
    const int BloodRainSkill = 2858;
    const int DominusGrabSkill = 2928;

    static readonly int[] PopeSkills =
    [
        FirstChillingBond, FirstChillingBond + 1, FirstChillingBond + 2, FirstChillingBond + 3,
        LightningSoulsSkill, LightningSlamSkill, DominusMarkSkill, DominusDashSkill, DeathTeleportSkill,
        // Zero-cooldown basic melee slot (0x4009) so P1 is never idle between rotation cooldowns.
        DemonMeleeSkill,
    ];

    static readonly int[] DemonSkills =
    [
        DemonMeleeSkill, DemonCleaveSkill, DemonProjectileSkill, DemonChargeSkill, BloodRainSkill, DominusGrabSkill,
    ];

    static readonly IReadOnlyDictionary<uint, int> EmptyDebuffStats = new Dictionary<uint, int>();

    const string BirdcageModel = "Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/birdcage.ao";
    const float ParagonCageLocalX = 189f;
    const float ParagonCageLocalY = 67f;
    const float ParagonCageLocalAngle = -0.987783f;
    const string CageWireType = "Metadata/MiscellaneousObjects/Door";

    static readonly RuleTable<InstanceState, Fight> Fights = new();
    static readonly RuleTable<Player, Fight> PresentedCages = new();
    static readonly RuleTable<Player, BloodRainExposure> BloodExposures = new();

    sealed class BloodRainExposure
    {
        public readonly ArenaHazards.Exposure Ground = new();
        public int Stacks;
        public double NextStackAt;
        public bool BuffShown;
    }

    sealed record PropHandle(uint Id, string Type, int TransitionableIndex, (int X, int Y) At, byte State);
    sealed record BondLink(uint Id, uint From, uint To, (int X, int Y) Start, (int X, int Y) End);

    /// <summary>Registers native projectile art for Dominus and Act 3 rooftop guardians whose skills have no
    /// <c>MonsterProjectile*</c> / <c>MonsterMortar</c> table row.</summary>
    public static void LoadProjectileOverrides()
    {
        SkillCatalog.MonsterProjectileOverrides[LightningSoulsSkill] =
            new("Metadata/Projectiles/LightningSoul", 1000, Lobbed: false, 2) { AnimationKey = "CastFast" };
        SkillCatalog.MonsterProjectileOverrides[DemonProjectileSkill] =
            new("Metadata/Projectiles/DominusBloodBall", 750, Lobbed: true, 2) { AnimationKey = "SpellProjectile" };
        // Draconarius Wilhelm Flamebrand's DragonFireballStrike (GrantedEffectStatSets[1542]: 4 additional projectiles, 70° spread).
        SkillCatalog.MonsterProjectileOverrides[1530] =
            new("Metadata/Projectiles/DragonFireball", 1040, Lobbed: false, 1)
            {
                AnimationKey = "SpellAreaOfEffectFire",
                Count = 5,
                SpreadRadians = 70 * Math.PI / 180,
            };
    }

    static int[] EffectsFor(bool demon) => demon ? DemonSkills : PopeSkills;

    static ushort SkillIdOf(SpawnedMonster boss, int effect) =>
        (ushort)(DefaultAttackSkillId + Array.IndexOf(EffectsFor(boss.Variety!.Id == DominusP2), effect));

    internal static bool IsP1Started(Player player) =>
        player.Instance is { } instance && IsStarted(instance, P1StartedKey);

    internal static byte StartState(Player player, MonsterCatalog.Variety variety, byte otherwise)
    {
        if (player.Layout.Id != Area || variety.Id != DominusP1) return otherwise;
        return IsP1Started(player) ? (byte)4 : (byte)1;
    }

    internal static IReadOnlyList<GrantedSkill>? Granted(Player player, MonsterCatalog.Variety variety, byte level)
    {
        if (variety.Id is not (DominusP1 or DominusP2)) return null;
        var catalog = SkillsFor(player);
        var effects = EffectsFor(variety.Id == DominusP2);
        List<GrantedSkill> skills = [];
        for (int i = 0; i < effects.Length; i++)
        {
            int effect = effects[i], rank = catalog.MonsterEffectLevel(effect, level);
            ushort id = (ushort)(DefaultAttackSkillId + i);
            var attack = BossKits.AttackFor(player, variety, level, effect, id);
            // Non-travel controlled skills start immediately on 0x01ab in Predictive without waiting for 0x01ac walk-up.
            if (effect is not (DominusDashSkill or DemonChargeSkill))
                attack = attack with { Scripted = true };
            var stats = MonsterActionSkillStats(player, effect, rank, attack).ToList();
            var seen = stats.Select(pair => pair.Item1).ToHashSet();
            foreach (var pair in catalog.EffectStats(effect, rank))
                if (seen.Add(pair.Item1)) stats.Add(pair);
            if (seen.Add(Stat.SkillEffectDuration)
                && stats.FirstOrDefault(x => x.Item1 == Stat.BaseSkillEffectDuration).Item2 is > 0 and var ms)
                stats.Add((Stat.SkillEffectDuration, ms));
            if (catalog.FindByRow(id, effect, rank, stats) is { } granted) skills.Add(granted);
        }
        return skills;
    }

    public static async Task OnPlayerEntered(Player player)
    {
        if (player.Layout.Id != Area || !CurrentGameWork || player.Closed || player.LeavingArea) return;
        var fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Seed));
        await fight.Gate.WaitAsync();
        try { await fight.EnsureScionCageCreated(player); }
        finally { fight.Gate.Release(); }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != Area || !Fights.TryGetValue(player.Instance, out var fight) || fight.CageId == 0 || use.TargetId != fight.CageId)
            return false;
        var at = fight.CageAt;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, 6, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        try
        {
            if (!PlayerWalk.InReach(stop, at, 7, player.Layout.Walkable)) return true;
            await fight.Gate.WaitAsync();
            try { await fight.OpenScionCage(player); }
            finally { fight.Gate.Release(); }
        }
        finally { await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null); }
        return true;
    }

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || !CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused)
            return;
        if (player.PlayerLife == 0) ClearBloodRain(player);
        var fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Seed));
        await fight.Gate.WaitAsync();
        try
        {
            await fight.EnsureScionCageCreated(player);
            await fight.SyncViewerBossBar(player);
            if (IsMonsterRunner(player))
                await fight.Step(player, AreaTime(player));
        }
        finally { fight.Gate.Release(); }
    }

    public static async Task Leaving(Player player)
    {
        if (player.Layout.Id != Area) return;
        ClearBloodRain(player);
        if (!Fights.TryGetValue(player.Instance, out var fight)) return;
        fight.DropViewer(player);
        await fight.Gate.WaitAsync();
        try
        {
            await fight.ReleaseColdBeam(player);
            await fight.ReleaseMark(player);
        }
        finally { fight.Gate.Release(); }
    }

    internal static int BloodRainStacks(Player player)
    {
        if (player.Layout.Id != Area || player.PlayerLife == 0 || !BloodExposures.TryGetValue(player, out var exp)) return 0;
        lock (exp) return exp.Stacks;
    }

    internal static void ClearBloodRain(Player player, bool resetInterval = true)
    {
        if (!BloodExposures.TryGetValue(player, out var exp)) return;
        lock (exp) ClearBloodRainLocked(player, exp, resetInterval);
    }

    static void ClearBloodRainLocked(Player player, BloodRainExposure exp, bool resetInterval)
    {
        if (!resetInterval && exp.Stacks == 0) return;
        if (exp.Stacks > 0) Array.Clear(exp.Ground.Carry);
        exp.Stacks = 0;
        if (resetInterval) exp.NextStackAt = 0;
        exp.Ground.Last = double.NaN;
        if (exp.BuffShown && !player.Closed)
        {
            exp.BuffShown = false;
            player.Area.Buffs.Clear(player.Id, CorruptedBloodBuffRow, player.Id);
        }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (instance, fight) in Fights) fight.StopAndClear(instance.World);
            foreach (var pair in BloodExposures) ClearBloodRain(pair.Key);
        }
    }

    sealed partial class Fight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly GameArea area;
        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> impacts = [];
        readonly HashSet<ProjectileSession> flights = [];
        readonly Dictionary<int, double> cooldowns = [];
        readonly HashSet<uint> totems = [];
        readonly List<BondLink> bondLinks = [];
        readonly HashSet<Player> beamFailed = [];
        readonly HashSet<uint> p1Adds = [];
        readonly HashSet<uint> p2Adds = [];
        readonly HashSet<Player> barViewers = [];
        readonly (int X, int Y, float Rotation)? cagePlacement;
        readonly List<GlyphQuest.Placement> loopSpawnerPlacements;
        readonly List<GlyphQuest.Placement> portalSpawnerPlacements;
        readonly List<GlyphQuest.Placement> deathLocatorPlacements;
        readonly List<PropHandle> loopSpawners = [];
        readonly List<PropHandle> portalSpawners = [];

        public uint CageId;
        public (int X, int Y) CageAt;
        float cageRotation;
        int cageTransitionIdx = -1;

        bool propsSpawned;
        ushort activeEnv;
        uint barBossId;

        // Pope balcony staging (States 1 -> 2 -> 3 -> 4 -> 6)
        byte popeStage;
        bool wave1Seen, wave2Seen;
        double wave1ClearedAt, jumpDownEndsAt;
        (int X, int Y) popeLandSpot;
        uint p1BossId;
        SpawnedMonster? p1BossRef;
        bool p1CombatActive, p1Cleaned, p1DeathTeleportStarted;
        volatile bool p1DeathPending;
        uint p1KillerId;
        double p1DeathCommitAt;
        readonly Dictionary<int, double> skillBaseSeconds = [];

        // P1 Chilling Bond & Mark state
        int nextBondVariant;
        int pendingBondReach;
        double totemsEndAt, bondLinkAt, nextP1AddAt, nextChaseAt;
        readonly object beamHolder = new();
        readonly HashSet<Player> beamed = [];
        IReadOnlyDictionary<uint, int> beamStats = new Dictionary<uint, int>();
        readonly object markHolder = new();
        Player? markedPlayer;
        double markEndsAt;

        // P2 Ascendant & Blood Rain state
        bool p2Initialized, p2Cleaned, bloodRainActive;
        uint p2BossId;
        SpawnedMonster? p2BossRef;
        double nextBloodRainAt, bloodRainEndsAt, nextP2AddAt, bloodRainPerStackDps, p2EntranceGraceUntil;
        (int X, int Y) bloodRainCenter;
        uint bloodRainShieldId;
        int bloodRainShieldTrIdx = -1;
        double bloodRainShieldRemoveAt;

        volatile bool stopped;

        public Fight(GameArea area, uint seed)
        {
            this.area = area;
            var placements = LoadAreaPlacements(Area, seed);
            cagePlacement = placements.Of(ScionCageType).FirstOrDefault() is { } c
                ? (c.X, c.Y, c.Rotation)
                : ResolveParagonCagePlacement(seed);
            loopSpawnerPlacements = [.. placements.Of(TowerSpawnerLoopType)];
            portalSpawnerPlacements = [.. placements.Of(TowerSpawnerPortalsType)];
            deathLocatorPlacements = [.. placements.Of(DeathPortalLocatorType)];
        }

        static (int X, int Y, float Rotation)? ResolveParagonCagePlacement(uint seed)
        {
            if (ServerLevels.For(Area, seed) is not { } level) return null;
            foreach (var record in level.Records)
                foreach (var room in record.Rooms)
                {
                    if (room.Orientation is < 0 or > 7) continue;
                    string path = room.Room.Path ?? "";
                    if (!path.EndsWith("/brasstube_paragon_1.arm", StringComparison.OrdinalIgnoreCase)
                        && !path.EndsWith("/brasstube_paragon_2.arm", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var doodad = room.Room.Doodads.FirstOrDefault(d =>
                        d.Model.EndsWith("/birdcage_open.ao", StringComparison.OrdinalIgnoreCase));
                    var (x, y, angle) = doodad is not null
                        ? AreaObjects.Place(room, doodad.X, doodad.Y, doodad.Angle)
                        : AreaObjects.Place(room, ParagonCageLocalX, ParagonCageLocalY, ParagonCageLocalAngle);
                    return (x, y, angle);
                }
            return null;
        }

        static (int X, int Y) FallbackCageSpot(Player player)
        {
            var candidates = player.Layout.AreaTransitions
                .Select(t => t.Transition)
                .Where(t => !string.Equals(AreaTransitionCatalog.IdOf(t.DestinationHash16), "1_3_18_1", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var stairs = candidates
                .Where(t => t.TeleportTo.HasValue)
                .OrderByDescending(t => Distance((t.GridX, t.GridY), (player.Layout.SpawnX, player.Layout.SpawnY)))
                .FirstOrDefault()
                ?? candidates
                    .OrderByDescending(t => Distance((t.GridX, t.GridY), (player.Layout.SpawnX, player.Layout.SpawnY)))
                    .FirstOrDefault();
            return stairs is not null
                ? WalkableNear(player, (stairs.GridX, stairs.GridY))
                : WalkableNear(player, (player.Layout.SpawnX + 12, player.Layout.SpawnY + 8));
        }

        public void DropViewer(Player player)
        {
            lock (barViewers) barViewers.Remove(player);
        }

        public async Task SyncViewerBossBar(Player viewer)
        {
            if (stopped || !CurrentGameWork || viewer.Closed || viewer.LeavingArea) return;
            uint bossId = 0;
            SpawnedMonster? boss = null;
            if (p2BossId != 0 && area.Monsters.TryGetValue(p2BossId, out var p2) && Alive(p2) && !p2.EntranceGrace)
                (bossId, boss) = (p2BossId, p2);
            else if (p1CombatActive && p1BossId != 0 && area.Monsters.TryGetValue(p1BossId, out var p1) && Alive(p1) && !p1.EntranceGrace)
                (bossId, boss) = (p1BossId, p1);
            if (boss is null || boss.Variety is not { BossHealthBar: true } v || boss.States is not { } states) return;
            int smIdx = v.StateMachineComponentIndex;
            int barIdx = states.IndexOf("boss_life_bar");
            if (barIdx < 0 || smIdx < 0 || !MonsterShown(viewer, bossId) || MonsterAsleep(viewer, bossId)) return;
            bool alreadyShown = states.TryGet("boss_life_bar", out int barValue) && barValue == 1
                && states.Overridden.Contains(barIdx);
            StateMachineData next = alreadyShown ? states : states.Set("boss_life_bar", 1).Set("aggro", 1);
            if (!alreadyShown) boss.States = next;
            boss.BossBarShown = true;
            BossBars(viewer).Add(bossId);
            bool send;
            lock (barViewers)
            {
                if (barBossId != bossId)
                {
                    barBossId = bossId;
                    barViewers.Clear();
                }
                barViewers.RemoveWhere(p => p.Closed || p.LeavingArea || p.Layout.Id != Area);
                send = barViewers.Add(viewer);
            }
            if (!send) return;
            if (viewer.Instance.World.MonsterOrigins.TryGetValue(bossId, out var origin)
                && !ReferenceEquals(origin.Object.StateMachine, next))
                viewer.Instance.World.MonsterOrigins[bossId] = origin with { Object = origin.Object with { StateMachine = next } };
            await Private(viewer, () => SendWorldRecord(viewer, bossId,
                InstanceEntities.StateMachineUpdate(bossId, (byte)smIdx, next),
                $"0x02bc {boss.Label} 0x{bossId:x} StateMachine: boss_life_bar 1, aggro 1"));
        }

        public void StopAndClear(InstanceWorld world)
        {
            stopped = true;
            Player[] held;
            lock (beamed) { held = [.. beamed]; beamed.Clear(); beamFailed.Clear(); }
            foreach (var p in held) _ = p.Frames.Run(() => ReleaseOnUnload(p, beamHolder));
            if (markedPlayer is { } marked)
            {
                markedPlayer = null;
                _ = marked.Frames.Run(() => ReleaseOnUnload(marked, markHolder));
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);

            void Retire(GameArea current)
            {
                // Off the gate the unload only sets stopped; a tick may still be mutating these lists.
                CancelPendingAttacks();
                foreach (var link in bondLinks)
                    current.Delta.RemoveSharedObject(link.Id, InstanceProtocol.RemoveObject(link.Id));
                bondLinks.Clear();
                if (bloodRainShieldId != 0)
                {
                    current.Delta.RemoveSharedObject(bloodRainShieldId, InstanceProtocol.RemoveObject(bloodRainShieldId));
                    bloodRainShieldId = 0;
                }
                foreach (var prop in loopSpawners)
                    current.Delta.RemoveSharedObject(prop.Id, InstanceProtocol.RemoveObject(prop.Id));
                loopSpawners.Clear();
                foreach (var prop in portalSpawners)
                    current.Delta.RemoveSharedObject(prop.Id, InstanceProtocol.RemoveObject(prop.Id));
                portalSpawners.Clear();
                foreach (var fx in effects)
                    current.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
                effects.Clear();
                RetireMonsters(current, world, totems);
                totems.Clear();
                RetireMonsters(current, world, p1Adds);
                p1Adds.Clear();
                RetireMonsters(current, world, p2Adds);
                p2Adds.Clear();
                if (p1BossRef is { } p1)
                {
                    p1.OnFirstLethal = null;
                    if (!p1.Dead)
                    {
                        p1.ScriptHeld = false;
                        p1.EntranceGrace = false;
                        p1.BusyUntil = 0;
                        ClearInvulnerableOnUnload(current, p1BossId, p1, CannotBeDamagedBuff);
                        ClearBossBarProtection(current, p1BossId);
                    }
                }
                bloodRainActive = false;
            }
        }

        internal static async Task ReleaseOnUnload(Player p, object holder)
        {
            try { await ReleasePlayerDebuff(p, holder); }
            catch (Exception ex) { Console.WriteLine($"[gateway] Dominus: debuff release on unload failed: {ex.Message}"); }
        }

        public async Task EnsureScionCageCreated(Player player)
        {
            if (PresentedCages.TryGetValue(player, out var seen) && ReferenceEquals(seen, this)) return;
            var info = QuestObjectTypes.Find(CageWireType);
            if (info is null || !QuestObject.CanSerialize(info.Components))
                return;
            if (CageId == 0)
            {
                cageTransitionIdx = QuestObject.TransitionableIndex(info.Components);
                if (cagePlacement is { } placed)
                {
                    CageAt = (placed.X, placed.Y);
                    cageRotation = placed.Rotation;
                }
                else
                {
                    CageAt = FallbackCageSpot(player);
                    cageRotation = 0f;
                }
                CageId = player.TakeObjectId();
            }
            // Retail 3.29 projects ScionUnlocked unconditionally onto every character's Player +0x1b8 flags, so match
            // the client's projected cage state here using the character's saved flag only if opening the cage itself.
            bool opened = true;
            var model = QuestObjectTypes.Find(ScionCageType)?.AnimatedModel ?? BirdcageModel;
            var blob = new QuestObject(CageAt.X, CageAt.Y, info.Components, Rotation: cageRotation, Model: model, TransitionState: (byte)(opened ? 2 : 1)).Blob();
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                if (await SendWorldCreate(player, CageId,
                    () => InstanceEntities.CreateObject(CageId, InstanceEntities.ObjectTypeHash(CageWireType), blob),
                    $"0x02bb ScionCage 0x{CageId:x} at ({CageAt.X}, {CageAt.Y}), opened={opened}", wake: true, awaitBirth: false))
                    PresentedCages.AddOrUpdate(player, this);
            }
            finally { Program.ViewOf.Value = previousView; }
        }

        public async Task OpenScionCage(Player player)
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
                || player.Character.HasQuestFlag(ScionUnlockedFlag)) return;
            await SetQuestFlags(player, [ScionUnlockedFlag]);
            UnlockAccountScion(player);
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                if (cageTransitionIdx >= 0)
                    await SendWorldRecord(player, CageId, InstanceEntities.TransitionableUpdate(CageId, (byte)cageTransitionIdx, 2),
                        $"0x02bc ScionCage 0x{CageId:x} opened");
            }
            finally { Program.ViewOf.Value = previousView; }
            ushort scionRow = Npcs.Find(ScionNpcType) is { } npc ? (ushort)npc.Row : ScionFallbackNpcRow;
            await Send(player, InstanceNpcs.TextAudio(0, scionRow, ScionUnlockedAudioRow), "0x01c7 Scion unlocked dialogue");
            await Send(player, InstanceChat.ChatLine("You have freed the Scion!"), null);
        }

        async Task SetEnvironment(Player runner, ushort envRow, float seconds)
        {
            if (activeEnv == envRow) return;
            activeEnv = envRow;
            await AreaEnvironments.Set(runner, EnvKey, envRow, seconds, $"0x00df Dominus environment {envRow}");
        }

        async Task EnsureArenaProps(Player runner)
        {
            if (propsSpawned) return;
            propsSpawned = true;
            await SpawnPropList(runner, loopSpawnerPlacements, TowerSpawnerLoopType, initialState: 2, loopSpawners);
            await SpawnPropList(runner, portalSpawnerPlacements, TowerSpawnerPortalsType, initialState: 1, portalSpawners);
        }

        static async Task SpawnPropList(Player runner, List<GlyphQuest.Placement> placements, string type, byte initialState,
            List<PropHandle> target)
        {
            if (placements.Count == 0 || QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components))
                return;
            int trIdx = QuestObject.TransitionableIndex(info.Components);
            foreach (var p in placements)
            {
                uint id = runner.TakeObjectId();
                float? z = p.Z is float zv && !float.IsNaN(zv) ? zv : null;
                string? model = info.OwnModel ? null : (string.IsNullOrEmpty(p.Model) ? info.AnimatedModel ?? info.Model : p.Model);
                var obj = new QuestObject(p.X, p.Y, info.Components, p.Rotation, z, model, TransitionState: initialState)
                {
                    Scale = p.Scale > 0 ? p.Scale : 1f,
                };
                if (await SendWorldCreate(runner, id,
                    () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), obj.Blob()),
                    null, wake: true, awaitBirth: false))
                    target.Add(new(id, type, trIdx, (p.X, p.Y), initialState));
            }
        }

        static async Task SetPropsState(Player runner, List<PropHandle> props, byte state, string logLabel)
        {
            for (int i = 0; i < props.Count; i++)
            {
                var prop = props[i];
                if (prop.State == state || prop.TransitionableIndex < 0) continue;
                props[i] = prop with { State = state };
                await SendWorldRecord(runner, prop.Id,
                    InstanceEntities.TransitionableUpdate(prop.Id, (byte)prop.TransitionableIndex, state),
                    $"0x02bc {logLabel} 0x{prop.Id:x} -> state {state}");
            }
        }

        (int X, int Y) DeathPortalCell((int X, int Y) fallback) =>
            deathLocatorPlacements.Count > 0 ? (deathLocatorPlacements[0].X, deathLocatorPlacements[0].Y)
            : fallback;

        public async Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await StepShieldExpiry(runner, now);
            await StepPendingGrab(runner, now);

            // Find P1 / P2 / wave bosses in one zero-LINQ pass over area.Monsters.
            uint p1Id = 0, p2Id = 0;
            SpawnedMonster? p1 = null, p2 = null;
            bool wave1Alive = false, wave2Alive = false, wave1Engaged = false;
            foreach (var (id, m) in area.Monsters)
            {
                string? vid = m.Variety?.Id;
                if (vid is null) continue;
                if (vid == DominusP1) { p1Id = id; p1 = m; continue; }
                if (vid == DominusP2) { p2Id = id; p2 = m; continue; }
                if (IsWave1(vid))
                {
                    wave1Seen = true;
                    if (Alive(m))
                    {
                        wave1Alive = true;
                        if (m.Aggro || m.Life < m.MaxLife) wave1Engaged = true;
                    }
                    continue;
                }
                if (IsWave2(vid))
                {
                    wave2Seen = true;
                    if (Alive(m)) wave2Alive = true;
                }
            }

            // Rooftop weather activates once any player reaches the rooftop arena.
            if (activeEnv == 0 && (p1 is not null || p2 is not null))
            {
                var anchor = DeathPortalCell(p1 is not null ? p1.Walk.Position(now) : p2!.Walk.Position(now));
                if (NearestLivingTarget(runner, anchor, now, maxRange: 195) is not null)
                    await SetEnvironment(runner, EnvRooftop, 2.0f);
            }

            if (p1 is not null && Alive(p1))
            {
                await EnsureArenaProps(runner);
                await StepPhase1(runner, p1Id, p1, wave1Alive, wave2Alive, wave1Engaged, now);
            }
            else if ((p1CombatActive || p1DeathTeleportStarted) && !p1Cleaned)
            {
                await CleanupPhase1(runner);
            }

            if (p2 is not null)
            {
                if (Alive(p2))
                {
                    await EnsureArenaProps(runner);
                    await StepPhase2(runner, p2Id, p2, now);
                }
                else if (!p2Cleaned)
                {
                    await CleanupPhase2(runner);
                }
            }
        }

        static bool IsWave1(string id) => id == Wave1Legionnaires[0] || id == Wave1Legionnaires[1] || id == Wave1Legionnaires[2];
        static bool IsWave2(string id) => id == Wave2Miscreations[0] || id == Wave2Miscreations[1] || id == Wave2Miscreations[2];

        async Task StepShieldExpiry(Player runner, double now)
        {
            if (bloodRainShieldId != 0 && bloodRainShieldRemoveAt > 0 && now >= bloodRainShieldRemoveAt)
            {
                uint id = bloodRainShieldId;
                bloodRainShieldId = 0;
                bloodRainShieldRemoveAt = 0;
                await SendWorldRemoval(runner, id, "0x02bd DominusBloodRainShield removed");
            }
        }

        public Task ReleaseColdBeam(Player p)
        {
            bool was;
            lock (beamed) { was = beamed.Remove(p); beamFailed.Remove(p); }
            return was ? ReleasePlayerDebuff(p, beamHolder) : Task.CompletedTask;
        }

        public Task ReleaseMark(Player p)
        {
            if (!ReferenceEquals(markedPlayer, p)) return Task.CompletedTask;
            markedPlayer = null;
            markEndsAt = 0;
            return ReleasePlayerDebuff(p, markHolder);
        }

        internal async Task ReleaseUnlisted(Player[] listed, uint bossId)
        {
            Player[] unlisted;
            lock (beamed)
            {
                if (beamed.Count == 0 && beamFailed.Count == 0) return;
                List<Player>? drop = null;
                foreach (var p in beamed)
                    if (Array.IndexOf(listed, p) < 0) (drop ??= []).Add(p);
                unlisted = drop is null ? [] : [.. drop];
            }
            foreach (var p in unlisted) await UpdateColdBeam(p, false, bossId);
            lock (beamed) beamFailed.RemoveWhere(p => Array.IndexOf(listed, p) < 0 && !beamed.Contains(p));
        }

        internal async Task ReleaseIfStopped(Player p)
        {
            if (!stopped) return;
            lock (beamed) beamed.Remove(p);
            await ReleasePlayerDebuff(p, beamHolder);
        }

        internal async Task UpdateColdBeam(Player p, bool inBeam, uint bossId)
        {
            try
            {
                if (inBeam && !stopped && !p.Closed && !p.LeavingArea)
                {
                    lock (beamed) beamed.Add(p);
                    await HoldPlayerDebuff(p, beamHolder, ColdBeamBuffRow, bossId, beamStats);
                    await ReleaseIfStopped(p);
                }
                else await ReleaseColdBeam(p);
                lock (beamed) beamFailed.Remove(p);
            }
            catch (Exception ex)
            {
                bool first;
                lock (beamed) first = beamFailed.Add(p);
                if (first) Console.WriteLine($"[gateway] Dominus 0x{bossId:x}: Cold Beam update failed: {ex.Message}");
            }
        }

        async Task CleanupPhase1(Player runner)
        {
            p1Cleaned = true;
            CancelPendingAttacks();
            if (p1BossRef is not null) p1BossRef.OnFirstLethal = null;
            Player[] held;
            lock (beamed) held = [.. beamed];
            foreach (var p in held) await UpdateColdBeam(p, false, p1BossId);
            if (markedPlayer is { } marked) await ReleaseMark(marked);
            await ClearBondTotemsAndBeams(runner);
            await RetireMonsters(runner, p1Adds);
            p1Adds.Clear();
        }

        async Task ClearBondTotemsAndBeams(Player runner)
        {
            bool hadLinks = bondLinks.Count > 0;
            foreach (var link in bondLinks)
                await SendWorldRemoval(runner, link.Id, null);
            bondLinks.Clear();
            pendingBondReach = 0;
            Player[] held;
            lock (beamed) held = [.. beamed];
            foreach (var p in held) await UpdateColdBeam(p, false, p1BossId);
            if (hadLinks && p1BossRef is { } p1)
            {
                var pos = p1.Walk.Position(AreaTime(runner));
                await BroadcastMiscAnimated(runner, ChillingBondStopSfx, pos);
            }
            if (totems.Count > 0)
            {
                await RetireMonsters(runner, totems);
                totems.Clear();
            }
        }

        async Task CleanupPhase2(Player runner)
        {
            p2Cleaned = true;
            CancelPendingAttacks();
            if (bloodRainActive) await EndBloodRain(runner, p2BossId);
            else foreach (var p in ActivePlayers(runner)) ClearBloodRain(p);
            await SetPropsState(runner, portalSpawners, 1, "TowerSpawnerPortals");
            await RetireMonsters(runner, p2Adds);
            p2Adds.Clear();
            await ClearAllEffects(runner, effects);
            await SetEnvironment(runner, EnvSilent, 3.0f);
            Console.WriteLine("[gateway] Dominus Ascendant defeated; Blood Rain, portals, and adds cleared");
        }

        async Task BroadcastMiscAnimated(Player runner, ushort row, (int X, int Y) coords)
        {
            byte[] packet = InstanceEntities.MiscObjectSpawn(row, miscAnimated: true, coords: coords);
            foreach (var p in ActivePlayers(runner))
                await Send(p, (byte[])packet.Clone(), null);
        }
    }

    /// <summary>The bond one cast raises: how many totems, duration (seconds), totem link range, and Cold Beam stats.</summary>
    internal sealed record Bond(int Count, double Seconds, int Range, IReadOnlyDictionary<uint, int> BeamStats);

    internal static Bond ChillingBond(SkillCatalog catalog, int monsterLevel, int variant = 0)
    {
        int effect = FirstChillingBond + Math.Clamp(variant, 0, ChillingBondVariants - 1);
        if (catalog.EffectId(effect) is null) effect = catalog.EffectRow("DominusChillingBond");
        if (effect < 0) return new(0, 0, 0, new Dictionary<uint, int>());
        var stats = new Dictionary<uint, int>();
        foreach (var (id, value) in catalog.EffectStats(effect, catalog.MonsterEffectLevel(effect, monsterLevel)))
            stats[id] = value;
        var (count, seconds) = BondSize(stats.GetValueOrDefault(Stat.NumberOfTotemsSummonedInFormation, 3),
            stats.GetValueOrDefault(Stat.BaseTotemDuration, 10000));
        int range = Math.Clamp(stats.GetValueOrDefault(Stat.BaseTotemRange, 100), 20, 200);
        return new(count, seconds, range, ActionClasses.BuffStats(ColdBeamBuffRow, id => stats.GetValueOrDefault(id)));
    }

    internal static (int Count, double Seconds) BondSize(int count, int ms) =>
        (Math.Clamp(count, 2, 8), Math.Clamp(ms, 1000, 60000) / 1000d);

    /// <summary>Whether a spot is on a beam between any two totems.</summary>
    internal static bool OnBeam((int X, int Y) at, IReadOnlyList<(int X, int Y)> totems)
    {
        for (int i = 0; i < totems.Count; i++)
            for (int j = i + 1; j < totems.Count; j++)
                if (DistanceToSegment(at, totems[i], totems[j]) <= BeamHalfWidth) return true;
        return false;
    }

    static double DistanceToSegment((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double len2 = vx * vx + vy * vy;
        if (len2 <= 1e-6) return Distance(p, a);
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2, 0, 1);
        double px = a.X + t * vx, py = a.Y + t * vy;
        double dx = p.X - px, dy = p.Y - py;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
