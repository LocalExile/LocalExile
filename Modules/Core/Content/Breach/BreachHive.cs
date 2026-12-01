using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageType = GameServer.Core.World.DamageType;
using GameServer.Data.Terrain.Generation;
using static GameServer.Modules.Breach.BreachTables;

namespace GameServer.Modules.Breach;

/// <summary>
/// In-map Established Breach Hive encounter (<c>BrequelHiveEncounter</c>, <c>brequel_established.arm</c>,
/// <c>Rulesets#165 EstablishedBrequelEncounterRules</c> &amp; <c>#166 BrequelBarrierRules</c>):
/// Ailith defense (<c>ChayulaFarmerWild</c> / <c>BrequelStabiliser</c>), destructible Hive walls (<c>BrequelBlocker</c>),
/// breakable spawners (<c>BrequelSpawner</c> + <c>BrequelSpawnerCover</c>), wave progression (<c>brequelfort-*</c>),
/// all 10 Ailith encounter skills (<c>BrequelEncounterSkills</c> + <c>BrequelSkillObject</c>), Hive chests,
/// Hiveblood/Wombgift/Hivebrain Gland rewards, and Breach Scarabs (Hive &amp; Incensed Swarm).
/// </summary>
public sealed class BreachHive
{
    const string StateKey = "Breach.Hive";
    const uint RollSalt = 0x48495645;
    /// <summary>A map Hive's waves: 6 to 8 (3.27 Keepers guides: "4-5 waves in Acts and 6-8 in maps"); Protracted Siege
    /// adds its waves on top. The roll inside the range is ESTIMATED (uniform).</summary>
    const int MapWavesMin = 6, MapWavesMax = 8;
    /// <summary>A campaign Hive's waves: 4 to 5 (the same guides). The roll inside the range is ESTIMATED.</summary>
    const int ActWavesMin = 4, ActWavesMax = 5;
    /// <summary>Ailith's health: 20 segments, one lost per hit (3.27 Keepers guides) [community data].</summary>
    public const int MaxAilithHits = 20;
    /// <summary>The waves advance on kills, not on time: a wave's kills before the next one starts. ESTIMATED.</summary>
    public static int KillsForWave(int wave) => 14 + 3 * Math.Max(1, wave);
    const double WaveSpawnInterval = 2.5;
    /// <summary>How long Ailith cannot lose another segment after losing one. ESTIMATED.</summary>
    public const double AilithImmuneSeconds = 1.5;
    /// <summary>How often a Hiveborn next to Ailith is looked for while she is not immune.</summary>
    const double AilithCheckInterval = 0.25;
    /// <summary>How long the final wave's stragglers may stay once its kills are made. ESTIMATED.</summary>
    const double StragglerSeconds = 20;
    /// <summary>SoundEffects rows: BreachBombSucceed (751), BreachBombFail (752) — parity with <see cref="BreachFortress"/>.</summary>
    const ushort BombSucceedSound = 751, BombFailSound = 752;
    /// <summary>MainHive_Breach_Portal.ao's clips: idle_01 (0), close_01 (1).</summary>
    const uint PortalCloseClip = 1;

    public const int PhaseIdle = 0, PhaseRunning = 1, PhaseSucceeded = 2, PhaseFailed = 3;

    public sealed class WallObj
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Destroyed { get; set; }
    }

    public sealed class SpawnerObj
    {
        public uint SpawnerId { get; set; }
        public uint CoverId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public bool Broken { get; set; }
    }

    public sealed class SkillPad
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int SkillRow { get; set; }
        public bool Ready { get; set; } = true;
        public bool Activated { get; set; }
        public double CooldownUntil { get; set; }
    }

    public sealed class HiveChest
    {
        public uint Id { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public float Rotation { get; set; }
        public string Model { get; set; } = BrequelChestModels[0];
        public bool Opened { get; set; }
    }

    public sealed class HiveState
    {
        public int CentreX { get; set; }
        public int CentreY { get; set; }
        public int AilithX { get; set; }
        public int AilithY { get; set; }
        public uint StabiliserId { get; set; }
        public uint AilithId { get; set; }
        public int Phase { get; set; }
        public int Wave { get; set; }
        public int TotalWaves { get; set; } = MapWavesMin;
        /// <summary>Kills of the current wave, and the members it has spawned: non-final waves keep spawning up to the
        /// alive cap until <see cref="WaveKills"/> meets the quota; the final wave stops at its quota.</summary>
        public int WaveKills { get; set; }
        public int WaveSpawned { get; set; }
        /// <summary>When the final wave's kills were made (stragglers go after <see cref="StragglerSeconds"/>).</summary>
        public double FinalKillsMetAt { get; set; }
        /// <summary>Hiveblood and Wombgifts the run has earned: paid only when Ailith survives every wave (3.29: a failed
        /// Hive keeps its monsters' loot but grants no Hiveblood or Wombgifts).</summary>
        public int PendingHiveblood { get; set; }
        public List<string> PendingWombgifts { get; set; } = [];
        public int HitsTaken { get; set; }
        public int MaxHits { get; set; } = MaxAilithHits;
        public int BrokenSpawners { get; set; }
        public int Kills { get; set; }
        public bool EnragedWave { get; set; }
        public double ShieldUntil { get; set; }
        public double AuraUntil { get; set; }
        public double DecoyUntil { get; set; }
        public int DecoyX { get; set; }
        public int DecoyY { get; set; }
        public double WaveStartedAt { get; set; }
        public double NextSpawnAt { get; set; }
        public double NextAilithHitAt { get; set; }
        public double NextAuraTickAt { get; set; }
        public bool EnvironmentOn { get; set; }
        public List<WallObj> Walls { get; set; } = [];
        public List<SpawnerObj> Spawners { get; set; } = [];
        public List<SkillPad> Skills { get; set; } = [];
        public List<HiveChest> Chests { get; set; } = [];
        public List<FlameWall> FlameWalls { get; set; } = [];
        public double NextFlameWallTickAt { get; set; }
        /// <summary>Bombard the Hiveborn's meteor shower: meteors fall until <see cref="BombardUntil"/>.</summary>
        public double BombardUntil { get; set; }
        public double NextMeteorAt { get; set; }
        public List<uint> Monsters { get; set; } = [];
        public HashSet<uint> CreditedDeaths { get; set; } = [];
        /// <summary>Monsters Ailith's skills killed under <see cref="Gate"/>, finished by <see cref="FinishKills"/> once it is
        /// free (Game.MonsterKilled runs OnMonsterKilled, which takes the Gate).</summary>
        [JsonIgnore] internal List<(uint Id, SpawnedMonster Monster)> PendingKills { get; } = [];
        [JsonIgnore] internal SemaphoreSlim Gate { get; } = new(1, 1);
        [JsonIgnore] internal BreachAtlas? Atlas;
        [JsonIgnore] internal bool ObjectsCreated;
        [JsonIgnore] internal HashSet<uint> AllMonsterIds { get; } = [];
        [JsonIgnore] internal HashSet<uint> SpottedPlayers { get; } = [];
        [JsonIgnore] internal HashSet<uint> CentreSpottedPlayers { get; } = [];
        [JsonIgnore] internal Dictionary<uint, uint> WildAilithByPlayer { get; } = [];
        [JsonIgnore] internal Dictionary<uint, uint> AilithNpcByPlayer { get; } = [];
    }

    readonly ConditionalWeakTable<InstanceState, HiveState> _hives = new();
    readonly ConditionalWeakTable<HiveState, bool[]?> _reach = new();
    readonly JsonSerializerOptions _json = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public void Clear() => _hives.Clear();

    public HiveState? Of(InstanceState instance)
    {
        if (_hives.TryGetValue(instance, out var known)) return known;
        if (!instance.ContentState.TryGetValue(StateKey, out var text)) return null;
        return _hives.GetValue(instance, _ =>
        {
            var restored = JsonSerializer.Deserialize<HiveState>(text, _json) ?? new();
            foreach (uint id in restored.Monsters) restored.AllMonsterIds.Add(id);
            return restored;
        });
    }

    public bool IsActivePause(Player player) =>
        player.Instance is { } instance && _hives.TryGetValue(instance, out var hive) && hive.Phase == PhaseRunning;

    void Save(InstanceState instance, HiveState hive) =>
        instance.ContentState[StateKey] = JsonSerializer.Serialize(hive, _json);

    static BreachAtlas AtlasOf(Player player, HiveState hive) => hive.Atlas ??= BreachAtlas.From(player);

    /// <summary>Whether this instance holds a Hive, or whether Populate places it. The 0x1d header is built
    /// before PopulateArea, so the header reader reads this answer without waiting for Populate. A placed state wins.
    /// The manual fallback when the record is absent does not place if EncounterSpot is not found (header and placement can drift).</summary>
    public bool HasHive(Player player)
    {
        if (player.Instance is not { } instance) return false;
        if (Of(instance) is not null) return true;
        var layout = player.Layout;
        if (layout.Id is FortressAreaId or BossAreaId or MonasteryAreaId) return false;
        if (!AllowsRandomLeagueEncounters(player) || !MapDevices.IsMapArea(layout.Hash)) return false;
        var level = layout.Level;
        if (level?.Records.Any(r => r.FeatureRow == HiveFeatureRow) == true) return true;
        // Manual fallback when the record is absent: only when the map explicitly forces a ground Hive (not an empty Fortress).
        // Dimensional Foothold (OnlyBreachHives) only turns a rolled Breach into a Hive; it adds none.
        if (level?.Records.Any(r => r.FeatureRow == SkyHiveFeatureRow) == true) return false;
        var atlas = BreachAtlas.From(player);
        return !atlas.HiveIsAlwaysSkyFortress && atlas.ContainsBreachHive;
    }

    public async Task Populate(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Instance is not { } instance || Of(instance) is not null) return;
        var layout = player.Layout;
        if (layout.Walkable is null || !HasHive(player)) return;

        var atlas = BreachAtlas.From(player);
        var level = layout.Level;
        DoodadRecord? hiveRecord = level?.Records.FirstOrDefault(r => r.FeatureRow == HiveFeatureRow);

        var rng = new Random(unchecked(area.Seed ^ (int)RollSalt));
        (int X, int Y) centre;
        (int X, int Y) ailithCell;

        if (hiveRecord is { } rec && level is not null)
        {
            int x0 = rec.X * 23, y0 = rec.Y * 23, x1 = (rec.X + rec.W) * 23, y1 = (rec.Y + rec.H) * 23;
            var stabObj = level.RoomObjects.FirstOrDefault(o =>
                (o.Type == StabiliserType || o.Type == StabiliserFortressType)
                && o.X >= x0 && o.X < x1 && o.Y >= y0 && o.Y < y1);
            var npcObj = level.RoomObjects.FirstOrDefault(o =>
                (o.Type == ChayulaFarmerWildMonsterId || o.Type == ChayulaFarmerNpcType)
                && o.X >= x0 && o.X < x1 && o.Y >= y0 && o.Y < y1);
            centre = stabObj is not null ? (stabObj.X, stabObj.Y) : layout.Near(((x0 + x1) / 2, (y0 + y1) / 2));
            ailithCell = npcObj is not null ? (npcObj.X, npcObj.Y) : layout.Near((centre.X, centre.Y + 12));
        }
        else
        {
            if (AreaPopulation.EncounterSpot(area, area.Taken.ToList(), rng) is not { } spot) return;
            centre = spot;
            ailithCell = layout.Near((spot.X, spot.Y + 12));
        }

        int totalWaves = MapDevices.IsMapArea(layout.Hash)
            ? Math.Clamp(rng.Next(MapWavesMin, MapWavesMax + 1) + atlas.HivesAdditionalWaves, 3, 14)
            : rng.Next(ActWavesMin, ActWavesMax + 1);
        var hive = new HiveState
        {
            CentreX = centre.X,
            CentreY = centre.Y,
            AilithX = ailithCell.X,
            AilithY = ailithCell.Y,
            StabiliserId = instance.World.TakeObjectId(),
            AilithId = instance.World.TakeObjectId(),
            TotalWaves = totalWaves,
            Atlas = atlas,
        };

        // Plan Hive walls (BrequelBlocker) around perimeter
        int wallCount = 10;
        for (int i = 0; i < wallCount; i++)
        {
            double angle = i * Math.Tau / wallCount + rng.NextDouble() * 0.15;
            double dist = 26 + rng.NextDouble() * 14;
            var at = layout.Near(((int)Math.Round(centre.X + Math.Cos(angle) * dist),
                (int)Math.Round(centre.Y + Math.Sin(angle) * dist)));
            hive.Walls.Add(new WallObj
            {
                Id = instance.World.TakeObjectId(),
                X = at.X,
                Y = at.Y,
                Rotation = (float)(angle + Math.PI / 2),
            });
        }

        // Plan Breakable Spawners (BrequelSpawner + BrequelSpawnerCover), scaled by map_breach_hive_number_of_breakable_spawners_+%
        int spawnerCount = Math.Clamp((int)Math.Round(4 * Math.Max(0.5, 1.0 + atlas.BreakableSpawnersPct / 100.0)), 3, 10);
        for (int i = 0; i < spawnerCount; i++)
        {
            double angle = (i + 0.5) * Math.Tau / spawnerCount;
            double dist = 42 + rng.NextDouble() * 18;
            var at = layout.Near(((int)Math.Round(centre.X + Math.Cos(angle) * dist),
                (int)Math.Round(centre.Y + Math.Sin(angle) * dist)));
            hive.Spawners.Add(new SpawnerObj
            {
                SpawnerId = instance.World.TakeObjectId(),
                CoverId = instance.World.TakeObjectId(),
                X = at.X,
                Y = at.Y,
                Rotation = (float)angle,
            });
        }

        // Plan Ailith encounter skill objects (BrequelSkillObject), scaled by Protracted Siege & Incensed Swarm
        int skillCount = Math.Clamp((int)Math.Round(4 * Math.Max(0.5, 1.0 + atlas.HiveNumberOfSkillsPct / 100.0)), 2, 10);
        var pool = EncounterSkills.Count > 0 ? EncounterSkills.Select(s => s.Row).ToList() : [.. Enumerable.Range(0, 10)];
        for (int i = 0; i < skillCount; i++)
        {
            double angle = i * Math.Tau / skillCount + 0.3;
            double dist = 16 + rng.NextDouble() * 10;
            var at = layout.Near(((int)Math.Round(centre.X + Math.Cos(angle) * dist),
                (int)Math.Round(centre.Y + Math.Sin(angle) * dist)));
            // ScarabBreachNew5 (Incensed Swarm): all Ailith skills become Enrage Hiveborn (row 9)
            int skillRow = atlas.HiveSkillsAreAllEnrageMonsters ? 9 : pool[rng.Next(pool.Count)];
            hive.Skills.Add(new SkillPad
            {
                Id = instance.World.TakeObjectId(),
                X = at.X,
                Y = at.Y,
                SkillRow = skillRow,
                Ready = true,
            });
        }

        _hives.AddOrUpdate(instance, hive);
        Save(instance, hive);
        await PresentHiveObjects(player, hive);
        Console.WriteLine($"[breach] Hive placed in {layout.Id} at ({centre.X}, {centre.Y}): {totalWaves} waves, {spawnerCount} spawners, {skillCount} Ailith skills");
    }

    public async Task Enter(Player player)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive) return;
        await hive.Gate.WaitAsync();
        try
        {
            if (!hive.ObjectsCreated) await PresentHiveObjects(player, hive);
            if (hive.Phase == PhaseRunning)
                await EnsureAilithNpcAsync(player, hive.AilithNpcByPlayer, (hive.AilithX, hive.AilithY));
            else if (hive.Phase == PhaseSucceeded)
                await EnsureWildAilithAsync(player, hive, portalIn: false);
            SyncBlockers(player, hive);
            if (hive.EnvironmentOn && EnvRow is { } env)
                AreaEnvironments.EnsureState(player, "breach", (env, (float)EnvSeconds));
            await AreaEnvironments.Sync(player, "0x00df Hive environment override");
            await SendHiveRulesetUpdate([player], hive);
        }
        finally { hive.Gate.Release(); }
    }

    static void SyncBlockers(Player player, HiveState hive)
    {
        if (hive.Phase < PhaseSucceeded && Spec(StabiliserType) is { Size: > 0 } stabSpec)
            player.SetObjectBlocker(hive.StabiliserId, hive.CentreX, hive.CentreY, stabSpec.Size, false);
        if (Spec(BlockerType) is { Size: > 0 } wallSpec)
            foreach (var wall in hive.Walls)
                if (!wall.Destroyed) player.SetObjectBlocker(wall.Id, wall.X, wall.Y, wallSpec.Size, false);
        if (Spec(SpawnerCoverType) is { Size: > 0 } coverSpec)
            foreach (var sp in hive.Spawners)
                if (!sp.Broken) player.SetObjectBlocker(sp.CoverId, sp.X, sp.Y, coverSpec.Size, false);
    }

    async Task PresentHiveObjects(Player player, HiveState hive)
    {
        hive.ObjectsCreated = true;
        var members = Members(player);
        if (!members.Contains(player)) members.Insert(0, player);

        await CreateWorldObject(player, hive.StabiliserId, StabiliserType, hive.CentreX, hive.CentreY,
            blocked: hive.Phase < PhaseSucceeded,
            log: $"0x02bb Hive Stabiliser 0x{hive.StabiliserId:x} at ({hive.CentreX}, {hive.CentreY})",
            states: [("interaction_state", hive.Phase == PhaseIdle ? 0 : 1), ("bomb_defence", hive.Phase)]);

        foreach (var wall in hive.Walls)
        {
            if (wall.Destroyed) continue;
            await CreateWorldObject(player, wall.Id, BlockerType, wall.X, wall.Y, wall.Rotation,
                blocked: true, states: [("destroyed", 0), ("breakable_by_players", 1)]);
        }

        foreach (var sp in hive.Spawners)
        {
            await CreateWorldObject(player, sp.SpawnerId, SpawnerType, sp.X, sp.Y, sp.Rotation,
                states: [("spawning", sp.Broken ? 2 : 1), ("spawned", 0)]);
            await CreateWorldObject(player, sp.CoverId, SpawnerCoverType, sp.X, sp.Y, sp.Rotation,
                blocked: !sp.Broken,
                states: [("destroyed", sp.Broken ? 2 : 0), ("minimap_icon_visible", 1)]);
        }

        foreach (var pad in hive.Skills)
        {
            await CreateWorldObject(player, pad.Id, SkillObjectType, pad.X, pad.Y,
                states: [
                    ("activated", pad.Activated ? 1 : 0),
                    ("brequel_skill_row_index_plus_one", pad.SkillRow + 1),
                    ("ready", pad.Ready && hive.Phase == PhaseRunning ? 1 : 0),
                ]);
        }

        await SendHiveRulesetUpdate(members, hive);
    }

    public async Task<bool> OnUse(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive) return false;

        bool isStabiliser = use.TargetId == hive.StabiliserId;
        var skillPad = hive.Skills.FirstOrDefault(s => s.Id == use.TargetId);
        var spawner = hive.Spawners.FirstOrDefault(s => s.CoverId == use.TargetId || s.SpawnerId == use.TargetId);
        var chest = hive.Chests.FirstOrDefault(c => c.Id == use.TargetId);
        var wall = hive.Walls.FirstOrDefault(w => w.Id == use.TargetId);
        if (!isStabiliser && skillPad is null && spawner is null && chest is null && wall is null) return false;
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;

        (int X, int Y) cell = isStabiliser ? (hive.CentreX, hive.CentreY)
            : skillPad is not null ? (skillPad.X, skillPad.Y)
            : spawner is not null ? (spawner.X, spawner.Y)
            : chest is not null ? (chest.X, chest.Y)
            : (wall!.X, wall.Y);
        int reach = isStabiliser ? 15 : 8;
        if (!TryBeginObjectWalk(player, requestedAt, cell.X, cell.Y, reach, out var walk)) return true;
        var (action, now, here, _, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, cell.X, cell.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), null,
                still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        await hive.Gate.WaitAsync();
        try
        {
            if (!PlayerActionCurrent(player, action) || player.PlayerLife == 0 || player.Closed || player.LeavingArea) return true;
            if (isStabiliser && hive.Phase == PhaseIdle)
                await StartDefense(player, hive);
            else if (skillPad is not null && hive.Phase == PhaseRunning)
                await ExecuteAilithSkill(player, hive, skillPad);
            else if (spawner is not null && !spawner.Broken)
                await BreakSpawner(player, hive, spawner, player.Id);
            else if (wall is not null && !wall.Destroyed)
                await DestroyWall(player, hive, wall, player.Id);
            else if (chest is not null && !chest.Opened)
                await OpenHiveChest(player, hive, chest);
            Save(instance, hive);
        }
        finally
        {
            pendingKills = DrainPendingKills(hive.PendingKills);
            hive.Gate.Release();
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null, still: () => PlayerActionCurrent(player, action));
        }
        await FinishKills(player, pendingKills);
        return true;
    }

    /// <summary>Handles C-&gt;S <c>BrequelActivateEncounterSkill</c> (ClientLeagueAction#44) when triggered via hotkey/UI.</summary>
    public async Task<bool> OnActivateEncounterSkill(Player player, uint targetOrIndex)
    {
        if (player.Instance is not { } instance || Of(instance) is not { } hive || hive.Phase != PhaseRunning) return false;
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        await hive.Gate.WaitAsync();
        try
        {
            // Only the pad the client named (its object id, or a skill row): another ready pad used to fire in its place,
            // so a key pressed during a cooldown spent the other skills one by one.
            var pad = hive.Skills.FirstOrDefault(s => s.Id == targetOrIndex)
                ?? hive.Skills.FirstOrDefault(s => s.Ready && (uint)s.SkillRow == targetOrIndex);
            if (pad is null) return false;
            if (!pad.Ready) return true;
            await ExecuteAilithSkill(player, hive, pad);
            Save(instance, hive);
        }
        finally
        {
            pendingKills = DrainPendingKills(hive.PendingKills);
            hive.Gate.Release();
        }
        await FinishKills(player, pendingKills);
        return true;
    }

    async Task StartDefense(Player player, HiveState hive)
    {
        double now = AreaTime(player);
        hive.Phase = PhaseRunning;
        hive.Wave = 1;
        hive.WaveKills = 0;
        hive.WaveSpawned = 0;
        hive.FinalKillsMetAt = 0;
        hive.WaveStartedAt = now;
        hive.NextSpawnAt = now + 0.5;
        hive.NextAilithHitAt = now + 2.0;

        var members = Members(player);
        if (!hive.EnvironmentOn && EnvRow is { } env)
        {
            await AreaEnvironments.Set(player, "breach", env, (float)EnvSeconds, "0x00df Hive environment override on");
            hive.EnvironmentOn = true;
        }

        await SetObjectStates(player, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", PhaseRunning));

        // Remove any idle wild Ailith NPC before spawning the combat ally monster at the same cell.
        await RemoveWildAilithsAsync(members, hive);

        // Spawn Ailith (ChayulaFarmerWild) as defendable ally at the Hive core
        if (Monsters.Find(ChayulaFarmerWildMonsterId) is { Supported: true } ailithVariety)
        {
            uint aid = await SpawnMonster(player, ailithVariety, AreaLevel(player), MonsterRarity.Unique,
                hive.AilithX, hive.AilithY, alone: false, friendly: true, scripted: true,
                owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
            if (aid != 0)
            {
                hive.AilithId = aid;
                foreach (var member in members)
                    await EnsureAilithNpcAsync(member, hive.AilithNpcByPlayer, (hive.AilithX, hive.AilithY));
                await SetMonsterStates(player, aid, ("exists", 1), ("bomb_defence", PhaseRunning),
                    ("number_of_hits", 0), ("total_number_of_hits", hive.MaxHits), ("shielded", 0));
            }
        }

        // Enable all Ailith encounter skill pads
        foreach (var pad in hive.Skills)
        {
            pad.Ready = true;
            pad.Activated = false;
            await SetObjectStates(player, pad.Id, SkillObjectType,
                ("activated", 0), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 1));
        }

        // Activate spawners visually
        foreach (var sp in hive.Spawners)
            await SetObjectStates(player, sp.SpawnerId, SpawnerType, ("spawning", 2), ("spawned", 1));

        await SendHiveRulesetUpdate(members, hive);
        foreach (var m in members)
        {
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialAilithCalledIn, on: true);
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: false);
            await PlayerOf(m).Tell($"Defend Ailith! Wave 1/{hive.TotalWaves} has begun.");
        }
        Console.WriteLine($"[breach] Hive defense started in {player.Layout.Id} ({hive.TotalWaves} waves)");
    }

    public async Task Step(Player runner, double seconds)
    {
        if (runner.Instance is not { } instance || Of(instance) is not { } hive || !Current(runner) || runner.Paused
            || !IsMonsterRunner(runner)) return;
        if (hive.Phase is PhaseSucceeded or PhaseFailed && !hive.EnvironmentOn) return;
        (uint Id, SpawnedMonster Monster)[]? pendingKills = null;
        if (!await hive.Gate.WaitAsync(0)) return;
        try
        {
            double now = AreaTime(runner);
            var members = Members(runner);
            var atlas = AtlasOf(runner, hive);
            bool dirty = false;

            // Track ChayulaTutorial Hive spotting and wild Ailith portal-in while idle
            if (hive.Phase == PhaseIdle)
            {
                foreach (var m in members)
                {
                    if (m.PlayerLife == 0) continue;
                    var (mx, my) = m.Walk.Position(now);
                    double dist = double.Hypot(hive.CentreX - mx, hive.CentreY - my);
                    if (dist <= 85 && hive.SpottedPlayers.Add(m.Id))
                    {
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfNpcSeen);
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialHiveSpotted);
                    }
                    if (dist <= 32 && hive.CentreSpottedPlayers.Add(m.Id))
                    {
                        await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialHiveCentreSpotted);
                        uint wildId = await EnsureWildAilithAsync(m, hive, portalIn: true);
                        if (wildId != 0 && !m.Character.LeagueQuestFlags.Contains(BreachHub.LqfTutorialEncounterComplete))
                            await CallNpcFunction(m, wildId, "BeforeFirstHiveDefeatedComment", FunctionArg.Objects(m.Id));
                    }
                }
            }

            // Allow players to burn walls & break spawner covers by walking right through them (matching 3.29 flare aura)
            if (hive.Phase is PhaseIdle or PhaseRunning)
            {
                foreach (var wall in hive.Walls)
                {
                    if (wall.Destroyed) continue;
                    var breaker = members.FirstOrDefault(m => { if (m.PlayerLife == 0) return false; var (mx, my) = m.Walk.Position(now); return double.Hypot(wall.X - mx, wall.Y - my) <= 8; });
                    if (breaker is not null)
                    {
                        await DestroyWall(runner, hive, wall, breaker.Id);
                        dirty = true;
                    }
                }
                foreach (var sp in hive.Spawners)
                {
                    if (sp.Broken) continue;
                    var breaker = members.FirstOrDefault(m => { if (m.PlayerLife == 0) return false; var (mx, my) = m.Walk.Position(now); return double.Hypot(sp.X - mx, sp.Y - my) <= 9; });
                    if (breaker is not null)
                    {
                        await BreakSpawner(runner, hive, sp, breaker.Id);
                        dirty = true;
                    }
                }
            }

            if (hive.Phase == PhaseRunning)
            {
                // Refresh skill pad cooldowns (except Wall Destruction which is permanently removed at Wave 4)
                foreach (var pad in hive.Skills)
                {
                    if (pad.SkillRow == 8 && hive.Wave >= 4)
                    {
                        if (pad.Ready)
                        {
                            pad.Ready = false;
                            await SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0));
                            dirty = true;
                        }
                        continue;
                    }
                    if (!pad.Ready && pad.CooldownUntil > 0 && now >= pad.CooldownUntil)
                    {
                        pad.Ready = true;
                        pad.Activated = false;
                        await SetObjectStates(runner, pad.Id, SkillObjectType,
                            ("activated", 0), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 1));
                        dirty = true;
                    }
                }

                // Clear Ailith shield when expired
                if (hive.ShieldUntil > 0 && now >= hive.ShieldUntil)
                {
                    hive.ShieldUntil = 0;
                    if (hive.AilithId != 0) await SetMonsterStates(runner, hive.AilithId, ("shielded", 0));
                    await SendHiveRulesetUpdate(members, hive);
                    dirty = true;
                }

                // Bombard the Hiveborn's meteor shower
                if (now < hive.BombardUntil && now >= hive.NextMeteorAt)
                {
                    hive.NextMeteorAt = now + MeteorInterval;
                    await DropMeteor(runner, hive.Monsters, hive.PendingKills, (hive.CentreX, hive.CentreY), AreaLevel(runner), atlas,
                        AreaRng(runner));
                }

                // The Dreamer's Flame walls burn what stands in them
                if (hive.FlameWalls.Count > 0 && now >= hive.NextFlameWallTickAt)
                {
                    hive.NextFlameWallTickAt = now + FlameWallTickSeconds;
                    await BurnFlameWalls(runner, hive.FlameWalls, hive.Monsters, hive.PendingKills,
                        FlameBurnHit(AreaLevel(runner), atlas), AreaRng(runner));
                }

                // Enhanced Flame Aura periodic burn around players
                if (hive.AuraUntil > now && now >= hive.NextAuraTickAt)
                {
                    hive.NextAuraTickAt = now + 1.0;
                    var burn = FlameBurnHit(AreaLevel(runner), atlas);
                    foreach (var m in members)
                    {
                        var at = m.Walk.Position(now);
                        await DamageHiveMonstersNear(runner, hive, at, 28, burn, AreaRng(runner));
                        // The Enhanced Flame burns the Hive walls near its bearer down too.
                        foreach (var wall in hive.Walls.Where(w => !w.Destroyed && double.Hypot(w.X - at.X, w.Y - at.Y) <= 28).ToList())
                        {
                            await DestroyWall(runner, hive, wall, m.Id);
                            dirty = true;
                        }
                    }
                }

                // Non-final waves keep spawning up to the alive cap until their kills are made; the final wave stops at its quota (refilling only if empty).
                bool lastWave = hive.Wave >= hive.TotalWaves;
                bool needFinalRefill = lastWave && hive.WaveKills < KillsForWave(hive.Wave)
                    && !hive.Monsters.Any(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
                if (now >= hive.NextSpawnAt && (!lastWave || hive.WaveSpawned < KillsForWave(hive.Wave) || needFinalRefill))
                {
                    hive.NextSpawnAt = now + WaveSpawnInterval;
                    await SpawnWavePack(runner, hive, atlas);
                    dirty = true;
                }

                // Check monsters hitting Ailith
                if (now >= hive.NextAilithHitAt)
                {
                    hive.NextAilithHitAt = now + AilithCheckInterval;
                    bool shielded = hive.ShieldUntil > now;
                    bool decoyActive = hive.DecoyUntil > now;
                    var defendTarget = decoyActive ? (hive.DecoyX, hive.DecoyY) : (hive.AilithX, hive.AilithY);
                    int attackers = 0;
                    foreach (uint id in hive.Monsters)
                    {
                        if (!runner.Area.Monsters.TryGetValue(id, out var mon) || mon.Dead || mon.Life == 0) continue;
                        var pos = mon.Walk.Position(now);
                        if (double.Hypot(pos.X - defendTarget.Item1, pos.Y - defendTarget.Item2) <= 10)
                            attackers++;
                    }
                    if (attackers > 0 && !shielded && !decoyActive)
                    {
                        // One segment per hit, then a short immunity before the next one can land.
                        hive.HitsTaken += 1;
                        hive.NextAilithHitAt = now + AilithImmuneSeconds;
                        if (hive.AilithId != 0)
                            await SetMonsterStates(runner, hive.AilithId, ("number_of_hits", hive.HitsTaken));
                        await SendHiveRulesetUpdate(members, hive);
                        dirty = true;
                        if (hive.HitsTaken >= hive.MaxHits)
                        {
                            await FailDefense(runner, members, hive);
                            dirty = true;
                        }
                    }
                }

                // Wave advancement: a wave ends when its kills are made
                if (hive.Phase == PhaseRunning && hive.WaveKills >= KillsForWave(hive.Wave))
                {
                    if (hive.Wave < hive.TotalWaves)
                    {
                        hive.Wave++;
                        hive.WaveStartedAt = now;
                        hive.WaveKills = 0;
                        hive.WaveSpawned = 0;
                        await SendHiveRulesetUpdate(members, hive);
                        foreach (var m in members)
                            await PlayerOf(m).Tell($"Breach Hive Wave {hive.Wave}/{hive.TotalWaves}");
                        dirty = true;
                    }
                    else
                    {
                        // The final wave is done once its kills are made and no Hiveborn is left standing; stragglers go after StragglerSeconds.
                        int alive = hive.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
                        if (hive.FinalKillsMetAt == 0) { hive.FinalKillsMetAt = now; dirty = true; }
                        if (alive > 0 && now - hive.FinalKillsMetAt >= StragglerSeconds)
                        {
                            await ClearMonsters(runner, hive.Monsters, hive.AllMonsterIds);
                            alive = 0;
                        }
                        if (alive == 0)
                        {
                            await SucceedDefense(runner, members, hive, atlas);
                            dirty = true;
                        }
                    }
                }
            }

            if (dirty) Save(instance, hive);
        }
        finally
        {
            pendingKills = DrainPendingKills(hive.PendingKills);
            hive.Gate.Release();
        }
        await FinishKills(runner, pendingKills);
    }

    public async Task OnMonsterKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Instance is not { } instance || Of(instance) is not { } hive) return;
        if (!hive.AllMonsterIds.Contains(kill.Monster.ObjectId)) return;
        await hive.Gate.WaitAsync();
        try
        {
            if (!hive.CreditedDeaths.Add(kill.Monster.ObjectId)) return;
            hive.Kills++;
            if (hive.Phase == PhaseRunning) hive.WaveKills++;
            var atlas = AtlasOf(player, hive);
            int baseBlood = kill.Monster.Rarity switch
            {
                MonsterRarity.Unique => 45,
                MonsterRarity.Rare => 18,
                MonsterRarity.Magic => 6,
                _ => 2,
            };
            // Banked, not paid: the run's Hiveblood and Wombgifts come only with a successful defence.
            hive.PendingHiveblood += atlas.ScaleHiveblood(player, baseBlood, hive.BrokenSpawners, hive.EnragedWave);
            var rng = AreaRng(player);
            double giftChance = (kill.Monster.Rarity == MonsterRarity.Rare ? 0.16 : kill.Monster.Rarity == MonsterRarity.Magic ? 0.03 : 0.004)
                * atlas.WombgiftChanceFactor(hive.BrokenSpawners, enragedBonus: hive.EnragedWave);
            if (rng.NextDouble() < Math.Min(0.95, giftChance))
                hive.PendingWombgifts.Add(atlas.RollWombgiftBaseId(player, rng));
            Save(instance, hive);
        }
        finally { hive.Gate.Release(); }
    }

    async Task SpawnWavePack(Player runner, HiveState hive, BreachAtlas atlas)
    {
        if (FortPacks.Count == 0 || hive.Spawners.Count == 0) return;
        int alive = hive.Monsters.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Life > 0);
        if (alive >= 42) return;
        var rng = AreaRng(runner);
        var spawner = hive.Spawners[rng.Next(hive.Spawners.Count)];
        var pack = FortPacks[rng.Next(FortPacks.Count)];
        var rarity = hive.Wave >= hive.TotalWaves && rng.Next(3) == 0 ? MonsterRarity.Rare : atlas.RollPackRarity(rng);
        byte level = AreaLevel(runner);
        var extra = atlas.BuildMonsterMods(level, isBoss: false, brokenSpawners: hive.BrokenSpawners, enraged: hive.EnragedWave);
        var layout = runner.Layout;
        var reach = _reach.GetValue(hive, _ => layout.Walkable is { } w
            ? AreaPopulation.Reachable(layout.GridW, layout.GridH, w, (hive.CentreX, hive.CentreY)) : null);
        bool Open(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH && layout.WalkableFor(x, y, 1)
            && (reach is null || reach[y * layout.GridW + x]);
        var anchor = Open(spawner.X, spawner.Y) ? (spawner.X, spawner.Y) : (hive.CentreX, hive.CentreY);
        var spawns = AreaPopulation.AtPacks([(pack, anchor.Item1, anchor.Item2, rarity)], Open,
            v => Monsters.Find(v.ToString()) is { Supported: true }, rng.Next(), MapModsOf(runner)?.PackSizeFactor ?? 1.0);
        using (HoldMonstersRemaining(runner))
        {
            foreach (var spawn in spawns)
            {
                if (Monsters.Find(spawn.Variety.ToString()) is not { Supported: true } variety) continue;
                // The Hiveborn come for the defence at once (aggressive from their spawn), with minimap_icon baked into 0x02bb.
                var risen = BreachEncounter.Risen(variety);
                uint id = await SpawnMonster(runner, risen, level, spawn.Rarity, spawn.X, spawn.Y,
                    alone: false, extraMods: extra, bulk: true, shape: o => WithMinimapIcon(risen, o));
                if (id == 0) continue;
                hive.Monsters.Add(id);
                hive.AllMonsterIds.Add(id);
                hive.WaveSpawned++;
                if (runner.Area.Monsters.TryGetValue(id, out var mon))
                {
                    mon.Aggro = true;
                    mon.SummonerId = hive.StabiliserId;
                }
            }
        }
        await SendRemainingMonsters(runner);
    }

    /// <summary>A wall of the Dreamer's Flame: it stands, burning the Hiveborn in it, until the encounter ends (3.27.0
    /// Hotfix 6: "Conjure a wall of the Dreamer's Flame is now removed when the Breach Hive encounter ends").</summary>
    public sealed class FlameWall
    {
        public uint Art { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
    }

    /// <summary>How far a flame wall's segment burns from its point, and how often. ESTIMATED (no numbers in the client data).</summary>
    const double FlameWallRadius = 9, FlameWallTickSeconds = 1.0;
    /// <summary>A wall's segments (ChayulaFlameWallSegment.ot, one flamewall.ao each), their spacing, and how far out from
    /// the centre it stands, across the Hiveborn's way in. ESTIMATED.</summary>
    const int FlameWallSegments = 9, FlameWallSpacing = 6, FlameWallOut = 30;
    /// <summary>flamewall.ao's clips are end, loop, start: the default (end) is its dissolve, so the wall showed nothing
    /// (live 2026-11-30); the segment's .ot plays loop while active.</summary>
    const uint FlameWallLoopClip = 1;

    /// <summary>Raises a flame wall across the way from <paramref name="centre"/> towards <paramref name="at"/>: a line of
    /// burning segments that stays until <see cref="ClearFlameWalls"/>.</summary>
    internal static async Task RaiseFlameWall(Player runner, List<FlameWall> walls, (int X, int Y) at, (int X, int Y) centre)
    {
        double dx = at.X - centre.X, dy = at.Y - centre.Y, len = Math.Max(1, double.Hypot(dx, dy));
        dx /= len; dy /= len;
        double mx = centre.X + dx * FlameWallOut, my = centre.Y + dy * FlameWallOut;
        float rotation = (float)Math.Atan2(dx, -dy);
        for (int i = 0; i < FlameWallSegments; i++)
        {
            double off = (i - (FlameWallSegments - 1) / 2.0) * FlameWallSpacing;
            var cell = ((int)Math.Round(mx - dy * off), (int)Math.Round(my + dx * off));
            uint id = runner.TakeObjectId();
            var blob = new EffectObject(cell.Item1, cell.Item2, FlameWallArt)
            {
                Flags0 = EffectObject.FixedRotation, Rotation = rotation, AnimatedFlags = 9, AnimationId = FlameWallLoopClip,
            }.Blob();
            await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
                i == 0 ? $"0x02bb Breach flame wall ({FlameWallSegments} segments) at ({(int)mx}, {(int)my})" : null, wake: true, awaitBirth: false);
            walls.Add(new FlameWall { Art = id, X = cell.Item1, Y = cell.Item2 });
        }
    }

    /// <summary>Each standing flame wall burns the encounter's monsters near it, once a <see cref="FlameWallTickSeconds"/>.</summary>
    internal static async Task BurnFlameWalls(Player runner, List<FlameWall> walls, List<uint> monsters,
        List<(uint Id, SpawnedMonster Monster)> pending, DamagePacket burn, Random rng)
    {
        foreach (var wall in walls.ToList())
            await DamageMonstersNear(runner, monsters, pending, (wall.X, wall.Y), FlameWallRadius, burn, rng);
    }

    /// <summary>Bakes <c>minimap_icon = 1</c> into a defence wave monster's initial <c>0x02bb</c> create blob while
    /// preserving <see cref="MonsterStates.DefaultVisibleStates"/> (so BrequelMonster.ot's red minimap dot shows without
    /// an extra <c>0x02bc</c> per monster).</summary>
    internal static MonsterObject WithMinimapIcon(MonsterCatalog.Variety variety, MonsterObject monster)
    {
        var sm = MonsterStates.DefaultVisibleStates(variety, monster.StateMachine);
        if (sm is not null && sm.IndexOf("minimap_icon") >= 0)
            sm = sm.Set("minimap_icon", 1);
        return ReferenceEquals(sm, monster.StateMachine) ? monster : monster with { StateMachine = sm };
    }

    /// <summary>Takes every flame wall down (the encounter ended).</summary>
    internal static async Task ClearFlameWalls(Player runner, List<FlameWall> walls)
    {
        var all = walls.ToList();
        walls.Clear();
        var members = Members(runner);
        foreach (var wall in all)
            await global::Game.SendToAreaMembers(members, member => SendWorldRemoval(member, wall.Art, null));
    }

    /// <summary>The Ailith the players see: the NPC (Metadata/NPC/League/Chayula/ChayulaFarmerWild, the Ailith the client draws
    /// in the Monastery), created already existing, at the defended monster's cell. The monster Ailith (ChayulaFarmer.ot) keeps
    /// the defence (hits, shield, states) while the per-player NPC renders her reliably.</summary>
    internal static async Task<uint> ShowAilithNpc(Player player, (int X, int Y) at, float rotation = 0)
    {
        if (Npcs.Find(ChayulaFarmerNpcType) is not { Supported: true } npc) return 0;
        // Through the NPC system (as a town NPC): she is clickable and her talks (Wild #771-773, BreachHub) answer.
        return await SpawnNpc(player, npc with { StateMachine = npc.StateMachine?.Set("exists", 1) }, at.X, at.Y, rotation);
    }

    /// <summary>Ensures a per-player Ailith NPC exists for <paramref name="member"/>, tracking its private object id.</summary>
    internal static async Task<uint> EnsureAilithNpcAsync(Player member, Dictionary<uint, uint> byPlayer, (int X, int Y) at, float rotation = 0)
    {
        if (member.Closed || member.LeavingArea) return 0;
        if (byPlayer.TryGetValue(member.Id, out uint existing) && existing != 0)
        {
            lock (member.Npcs)
                if (member.Npcs.ContainsKey(existing)) return existing;
        }
        uint npcId = await ShowAilithNpc(member, at, rotation);
        if (npcId != 0) byPlayer[member.Id] = npcId;
        return npcId;
    }

    /// <summary>Removes per-player private NPCs tracked in <paramref name="byPlayer"/> and clears their collision blockers.</summary>
    internal static async Task RemovePlayerNpcsAsync(IReadOnlyList<Player> members, Dictionary<uint, uint> byPlayer, string label)
    {
        if (byPlayer.Count == 0) return;
        foreach (var member in members)
        {
            if (!byPlayer.Remove(member.Id, out uint npcId) || npcId == 0) continue;
            bool had;
            lock (member.Npcs) had = member.Npcs.Remove(npcId);
            member.RemoveBlocker(npcId);
            bool wasTalking = member.TalkingTo == npcId;
            if (wasTalking)
            {
                member.TalkingTo = 0;
                member.InNpcTalk = false;
            }
            if ((!had && !wasTalking) || member.Closed || member.LeavingArea) continue;
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = member;
            try
            {
                if (wasTalking)
                    await Send(member, InstanceNpcs.Talk(0), $"0x0084 end {label} 0x{npcId:x} talk before removal");
                if (had)
                    await SendWorldRemoval(member, npcId, $"0x02bd remove {label} 0x{npcId:x}");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        byPlayer.Clear();
    }

    // ---- Ailith's skills on screen ----------------------------------------------------------------------------------

    /// <summary>The art each Ailith skill shows, from the client's own Chayula effects (MiscAnimated rows 7884-7945 and the
    /// League_Chayula folders): the skills used to deal their damage with nothing drawn.</summary>
    const string FlameWallArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/HiveEncounter/ChayulaSkills/PurpleFlameWall/flamewall.ao";
    const string FreezePulseArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/FreezePulse/freeze_pulse.ao";
    const string DecoyArt = "Metadata/NPC/League/Chayula/ChayulaFarmerClone.ao";
    const string HealArt = "Metadata/Effects/Spells/NPC/League/Chayula/ao/beamcontact.ao";
    const string ShieldArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/AilithShield/ailithshield_01.ao";
    const string EnhancedFlameArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/DoodadBurner/AOs/BreachRighteousFire.ao";
    const string GraspingHandArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/GraftSystem/Active_UulNetol_01/AOs/UG01_BreachArm.ao";
    const string BurnWaveArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/DoodadBurner/AOs/BreachBurn_Wave.ao";
    const string EnrageArt = "Metadata/Effects/Spells/monsters_effects/League_Chayula/Environment/Wave/AOs/Wave_Hard.ao";

    /// <summary>Draws <paramref name="ao"/> at <paramref name="at"/> (or on <paramref name="parent"/>) for
    /// <paramref name="seconds"/>.</summary>
    internal static async Task ShowArt(Player runner, (int X, int Y) at, string ao, double seconds, float scale = 1f, uint parent = 0)
    {
        if (runner.Closed || runner.LeavingArea) return;
        uint id = runner.TakeObjectId();
        var blob = new EffectObject(at.X, at.Y, ao) { Scale = scale, Flags0 = EffectObject.FixedRotation, Parent = parent }.Blob();
        await global::Game.SendToAreaMembers(Members(runner), member => SendWorldCreate(member, id,
            () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), blob),
            null, wake: true, awaitBirth: false));
        var instance = runner.Instance;
        SendAfter(runner, seconds, async () =>
        {
            if (instance is not null && global::Game.LiveAreaPlayer(runner, instance) is { } live)
                await global::Game.SendToAreaMembers(Members(live), member => SendWorldRemoval(member, id, null));
        });
    }

    /// <summary>Where the living <paramref name="monsters"/> within <paramref name="radius"/> of <paramref name="centre"/>
    /// stand, at most <paramref name="max"/> of them (where a skill's meteors or hands land).</summary>
    static List<(int X, int Y)> MonsterSpots(Player runner, List<uint> monsters, (int X, int Y) centre, double radius, int max)
    {
        double now = AreaTime(runner);
        var spots = new List<(int X, int Y)>();
        foreach (uint id in monsters)
        {
            if (spots.Count >= max) break;
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var p = m.Walk.Position(now);
            if (double.Hypot(p.X - centre.X, p.Y - centre.Y) <= radius) spots.Add(p);
        }
        return spots;
    }

    /// <summary>Shows Ailith's skill <paramref name="row"/> (BrequelEncounterSkills) used from the pad at
    /// <paramref name="pad"/>, the encounter's centre at <paramref name="centre"/>. Hive and Fortress share it.</summary>
    internal static async Task ShowAilithSkill(Player player, int row, (int X, int Y) centre, (int X, int Y) pad,
        (int X, int Y) ailithAt, uint ailithId, List<uint> monsters)
    {
        switch (row)
        {
            case 2: await ShowArt(player, centre, FreezePulseArt, 2.5); break;
            case 3:
                await ShowArt(player, pad, DecoyArt, 10.0);
                await ShowArt(player, pad, FreezePulseArt, 2.5, 0.4f);
                break;
            case 4: await ShowArt(player, ailithAt, HealArt, 2.0, parent: ailithId); break;
            case 5: await ShowArt(player, ailithAt, ShieldArt, 10.0, parent: ailithId); break;
            case 6: await ShowArt(player, player.Walk.Position(AreaTime(player)), EnhancedFlameArt, 12.0, parent: player.Id); break;
            case 7:
                foreach (var at in MonsterSpots(player, monsters, pad, 55, 6)) await ShowArt(player, at, GraspingHandArt, 3.0);
                break;
            case 8: await ShowArt(player, centre, BurnWaveArt, 3.0); break;
            case 9: await ShowArt(player, centre, EnrageArt, 2.5); break;
        }
    }

    async Task ExecuteAilithSkill(Player player, HiveState hive, SkillPad pad)
    {
        if (!pad.Ready) return;
        double now = AreaTime(player);
        var atlas = AtlasOf(player, hive);
        int level = AreaLevel(player);
        pad.Ready = false;
        pad.Activated = true;
        pad.CooldownUntil = now + 14.0;
        await SetObjectStates(player, pad.Id, SkillObjectType,
            ("activated", 1), ("brequel_skill_row_index_plus_one", pad.SkillRow + 1), ("ready", 0));

        var origin = (pad.X, pad.Y);
        var rng = AreaRng(player);
        await ShowAilithSkill(player, pad.SkillRow, (hive.CentreX, hive.CentreY), origin, (hive.AilithX, hive.AilithY), hive.AilithId, hive.Monsters);
        switch (pad.SkillRow)
        {
            case 0: // ChayulaFirestormDaemon: Bombard the Hiveborn, a shower of small meteors (Step drops them)
                hive.BombardUntil = now + BombardSeconds;
                hive.NextMeteorAt = now;
                await PlayerOf(player).Tell("Ailith bombards the Hiveborn with Chayula's Meteor Rain!");
                break;
            case 1: // ChayulaFlameWallDaemon: Conjure a wall of the Dreamer's Flame (stands until the encounter ends)
                await RaiseFlameWall(player, hive.FlameWalls, origin, (hive.CentreX, hive.CentreY));
                hive.NextFlameWallTickAt = now;
                await PlayerOf(player).Tell("Ailith conjures a wall of the Dreamer's Flame!");
                break;
            case 2: // ChayulaFreezePulseDaemon: Freeze and Hinder the Hiveborn (GSChayulaSkillFreezePulse: 40-60% cold + chaos)
                await DamageHiveMonstersNear(player, hive, (hive.CentreX, hive.CentreY), 65, AilithSkillHit(FreezePulseEffect, level, atlas), rng,
                    slowSeconds: 6.0);
                await PlayerOf(player).Tell("Ailith releases a Chaos Ice Pulse, hindering the Hiveborn!");
                break;
            case 3: // ChayulaDecoyTotemDaemon: Distract the Hiveborn with a Decoy (its daemon also has GSChayulaSkillFreezePulse)
                hive.DecoyX = pad.X;
                hive.DecoyY = pad.Y;
                hive.DecoyUntil = now + 10.0;
                await DamageHiveMonstersNear(player, hive, origin, 30, AilithSkillHit(FreezePulseEffect, level, atlas), rng, slowSeconds: 2.0);
                await PlayerOf(player).Tell("Ailith summons a Decoy to distract the Hiveborn!");
                break;
            case 4: // ChayulaAilithHealDaemon: Heal Ailith
                hive.HitsTaken = Math.Max(0, hive.HitsTaken - 6);
                if (hive.AilithId != 0)
                {
                    await SetMonsterStates(player, hive.AilithId, ("number_of_hits", hive.HitsTaken));
                    await CallMonsterFunction(player, hive.AilithId, "HealAilith");
                }
                await SendHiveRulesetUpdate(Members(player), hive);
                await PlayerOf(player).Tell("Ailith restores her vitality!");
                break;
            case 5: // ChayulaAilithShieldDaemon: Grant Ailith a Shield
                hive.ShieldUntil = now + 10.0;
                if (hive.AilithId != 0) await SetMonsterStates(player, hive.AilithId, ("shielded", 1));
                await SendHiveRulesetUpdate(Members(player), hive);
                await PlayerOf(player).Tell("Ailith raises a protective shield!");
                break;
            case 6: // ChayulaEnhancedFlameAuraDaemon: Gain an Enhanced Flame
                hive.AuraUntil = now + 12.0;
                hive.NextAuraTickAt = now + 0.5;
                await PlayerOf(player).Tell("Enhanced Flame surges around you!");
                break;
            case 7: // ChayulaMinefieldDaemon: Summons Grasping Hands (its daemon's skill is GSChayulaSkillFreezePulse)
                await DamageHiveMonstersNear(player, hive, origin, 55, AilithSkillHit(FreezePulseEffect, level, atlas), rng, slowSeconds: 4.0);
                await PlayerOf(player).Tell("Grasping Hands erupt beneath the Hiveborn!");
                break;
            case 8: // ChayulaWallDestructionDaemon: Destroy the Hive walls around Ailith
                uint wallSource = hive.AilithId != 0 ? hive.AilithId : player.Id;
                foreach (var w in hive.Walls.Where(w => !w.Destroyed))
                    await DestroyWall(player, hive, w, wallSource);
                pad.CooldownUntil = double.MaxValue;
                await PlayerOf(player).Tell("Ailith shatters the surrounding Hive walls!");
                break;
            case 9: // ChayulaEnrageHivebornDameon: Enrage the Hiveborn
                hive.EnragedWave = true;
                await PlayerOf(player).Tell("The Hiveborn become Enraged — increased ferocity and rewards!");
                break;
        }
    }

    async Task BreakSpawner(Player player, HiveState hive, SpawnerObj sp, uint sourceId)
    {
        if (sp.Broken) return;
        sp.Broken = true;
        hive.BrokenSpawners++;
        var atlas = AtlasOf(player, hive);
        await CallObjectFunction(player, sp.CoverId, SpawnerCoverType, "ExplodeOut", FunctionArg.Objects(sourceId));
        await SetObjectStates(player, sp.CoverId, SpawnerCoverType, ("destroyed", 1), ("minimap_icon_visible", 1));
        await SetObjectBlocked(player, sp.CoverId, SpawnerCoverType, blocked: false);
        await SetObjectStates(player, sp.SpawnerId, SpawnerType, ("spawning", 2), ("spawned", 1));
        await SetObjectStates(player, sp.CoverId, SpawnerCoverType, ("destroyed", 2), ("minimap_icon_visible", 1));

        // Explosive burn AoE on breaking a spawner (scaled by map_breach_hive_breakable_spawners_area_of_effect_+%)
        double radius = 25.0 * Math.Max(0.5, 1.0 + atlas.BreakableSpawnersAoePct / 100.0);
        int dmg = SkillDamage(AreaLevel(player), atlas, baseDmg: 300);
        await DamageHiveMonstersNear(player, hive, (sp.X, sp.Y), radius, dmg);
        await GiveHiveblood(player, atlas.ScaleHiveblood(player, 20, hive.BrokenSpawners));
    }

    async Task DestroyWall(Player player, HiveState hive, WallObj wall, uint sourceId)
    {
        if (wall.Destroyed) return;
        wall.Destroyed = true;
        await CallObjectFunction(player, wall.Id, BlockerType, "ExplodeOut", FunctionArg.Objects(sourceId));
        await SetObjectStates(player, wall.Id, BlockerType, ("destroyed", 1), ("breakable_by_players", 0));
        await SetObjectBlocked(player, wall.Id, BlockerType, blocked: false);
    }

    /// <summary>Takes the defence's Ailith NPC (<see cref="ShowAilithNpc"/>) away when the defence ends: the idle wild Ailith
    /// (<see cref="EnsureWildAilithAsync"/>) stands there after it.</summary>
    static Task RemoveAilithNpc(IReadOnlyList<Player> members, HiveState hive) =>
        RemovePlayerNpcsAsync(members, hive.AilithNpcByPlayer, "defence Ailith");

    static Task RemoveWildAilithsAsync(IReadOnlyList<Player> members, HiveState hive) =>
        RemovePlayerNpcsAsync(members, hive.WildAilithByPlayer, "idle wild Ailith");

    static async Task<uint> EnsureWildAilithAsync(Player member, HiveState hive, bool portalIn)
    {
        if (member.Closed || member.LeavingArea) return 0;
        if (hive.WildAilithByPlayer.TryGetValue(member.Id, out uint existing))
        {
            lock (member.Npcs)
                if (member.Npcs.ContainsKey(existing)) return existing;
        }
        if (global::Game.Npcs.Find(ChayulaFarmerNpcType) is not { Supported: true } baseNpc) return 0;
        // chayulafarmerwild.ot: create_state_exists_0 disables rendering (only PortalIn's on_emerge_portal_01 re-enables it),
        // so direct spawns without PortalIn must create with exists = 1 to remain visible.
        var npc = baseNpc.StateMachine is { } sm
            ? baseNpc with { StateMachine = sm.Set("exists", portalIn ? 0 : 1) }
            : baseNpc;
        uint npcId = await global::Game.SpawnNpc(member, npc, hive.AilithX, hive.AilithY, 0f);
        hive.WildAilithByPlayer[member.Id] = npcId;
        if (portalIn)
            await CallNpcFunction(member, npcId, "PortalIn");
        return npcId;
    }

    async Task SucceedDefense(Player runner, List<Player> members, HiveState hive, BreachAtlas atlas)
    {
        await RemoveAilithNpc(members, hive);
        await ClearFlameWalls(runner, hive.FlameWalls);
        hive.Phase = PhaseSucceeded;
        await SetObjectStates(runner, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", PhaseSucceeded));
        await SetObjectBlocked(runner, hive.StabiliserId, StabiliserType, blocked: false);
        if (hive.AilithId != 0)
            await SetMonsterStates(runner, hive.AilithId, ("bomb_defence", PhaseSucceeded), ("shielded", 0));

        // Explode all remaining walls and finish spawners
        uint explodeOrigin = hive.AilithId != 0 ? hive.AilithId : hive.StabiliserId;
        foreach (var w in hive.Walls.Where(w => !w.Destroyed))
        {
            w.Destroyed = true;
            await CallObjectFunction(runner, w.Id, BlockerType, "ExplodeOutFinal", FunctionArg.Objects(explodeOrigin));
            await SetObjectStates(runner, w.Id, BlockerType, ("destroyed", 2), ("breakable_by_players", 0));
            await SetObjectBlocked(runner, w.Id, BlockerType, blocked: false);
        }
        foreach (var sp in hive.Spawners)
        {
            if (!sp.Broken)
            {
                sp.Broken = true;
                await CallObjectFunction(runner, sp.CoverId, SpawnerCoverType, "ExplodeOut", FunctionArg.Objects(explodeOrigin));
                await SetObjectStates(runner, sp.CoverId, SpawnerCoverType, ("destroyed", 2), ("minimap_icon_visible", 1));
                await SetObjectBlocked(runner, sp.CoverId, SpawnerCoverType, blocked: false);
            }
            await SetObjectStates(runner, sp.SpawnerId, SpawnerType, ("spawning", 3));
        }
        foreach (var pad in hive.Skills)
        {
            pad.Ready = false;
            await SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0));
        }

        if (hive.EnvironmentOn)
        {
            await AreaEnvironments.Clear(runner, "breach", -1.0f, "0x00df Hive environment override cleared");
            hive.EnvironmentOn = false;
        }
        await SendWorldRecord(runner, hive.StabiliserId, InstanceProtocol.AnimationUpdate(hive.StabiliserId, 0, PortalCloseClip, 1f),
            "Breach Hive portal close_01");
        await Broadcast(members, InstanceProtocol.PlaySoundEffect(0, BombSucceedSound), "0x01c9 BreachBombSucceed");
        await SendHiveRulesetUpdate(members, hive);

        // No chests: a completed Hive pays out below. Grasping Coffers belong to the Hive Fortress's corridors (PoE Vault's
        // Keepers guide); 4 of them used to appear round the core here.
        var rng = AreaRng(runner);

        // Rewards: the run's banked kill rewards, then big Hiveblood, Wombgifts, Hivebrain Gland roll, quest body part roll
        byte level = AreaLevel(runner);
        await PayBankedRewards(runner, members, hive, (hive.CentreX, hive.CentreY), rng, level);
        int baseBlood = 140 + hive.Wave * 25 + hive.BrokenSpawners * 20;
        foreach (var m in members)
        {
            await BreachHub.UnlockMonasteryForAsync(m);
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: false);
            uint wildId = await EnsureWildAilithAsync(m, hive, portalIn: false);
            if (wildId != 0)
            {
                await CallNpcFunction(m, wildId, "BecomeInteractable");
                if (!m.Character.LeagueQuestFlags.Contains(BreachHub.LqfTutorialEncounterComplete))
                {
                    await CallNpcFunction(m, wildId, "AfterFirstHiveDefeatedComment", FunctionArg.Objects(m.Id));
                    await SetLeagueQuestFlags(m, [BreachHub.LqfTutorialEncounterComplete]);
                }
            }
            await GiveHiveblood(m, atlas.ScaleHiveblood(m, baseBlood, hive.BrokenSpawners, hive.EnragedWave));
            int gifts = rng.NextDouble() < 0.5 * atlas.WombgiftChanceFactor(hive.BrokenSpawners, enragedBonus: hive.EnragedWave) ? 2 : 1;
            for (int g = 0; g < gifts; g++)
            {
                string giftId = atlas.RollWombgiftBaseId(m, rng);
                if (MakeWombgift(m, giftId, level, rng) is { } gift)
                    await DropGroundItem(m, (hive.CentreX, hive.CentreY), gift, "Breach Hive completion Wombgift");
            }
            // Hivebrain Gland drop chance (30% in T1-T13, 50% in T14+)
            double glandChance = level >= 81 ? 0.50 : 0.30;
            if (rng.NextDouble() < glandChance && MakeHivebrainGland(m, level) is { } gland)
                await DropGroundItem(m, (hive.CentreX, hive.CentreY), gland, "Breach Hive Hivebrain Gland");
            if (BreachHub.TryRollBodyPart(m, level, rng) is { } bodyPart)
            {
                await DropGroundItem(m, (hive.CentreX, hive.CentreY), bodyPart, "Breach Hive quest body part");
                await BreachHub.NotifyBodyPartDroppedAsync(m, bodyPart);
            }
            await PlayerOf(m).Tell("Breach Hive Successfully Destroyed!");
        }
        Console.WriteLine($"[breach] Hive succeeded in {runner.Layout.Id} (kills={hive.Kills}, brokenSpawners={hive.BrokenSpawners})");
    }

    /// <summary>Pays the Hiveblood and Wombgifts the run's kills banked: the Hiveblood to every member, the Wombgifts once,
    /// on the ground at <paramref name="at"/>. Clears them, so a second completion pays nothing.</summary>
    internal static async Task PayBankedRewards(Player runner, List<Player> members, HiveState hive, (int X, int Y) at, Random rng, byte level)
    {
        int blood = hive.PendingHiveblood;
        var gifts = hive.PendingWombgifts.ToList();
        hive.PendingHiveblood = 0;
        hive.PendingWombgifts.Clear();
        if (blood > 0)
            foreach (var m in members) await GiveHiveblood(m, blood);
        foreach (string giftId in gifts)
            if (MakeWombgift(runner, giftId, level, rng) is { } gift)
                await DropGroundItem(runner, at, gift, "Breach Hive kill Wombgift");
    }

    async Task FailDefense(Player runner, List<Player> members, HiveState hive)
    {
        await RemoveAilithNpc(members, hive);
        await ClearFlameWalls(runner, hive.FlameWalls);
        hive.PendingKills.Clear();
        // 3.29: a failed Hive keeps the loot its monsters already dropped, but none of its Hiveblood or Wombgifts.
        if (hive.PendingHiveblood > 0 || hive.PendingWombgifts.Count > 0)
            Console.WriteLine($"[breach] Hive failed: {hive.PendingHiveblood} Hiveblood and {hive.PendingWombgifts.Count} Wombgift(s) forfeited");
        hive.PendingHiveblood = 0;
        hive.PendingWombgifts.Clear();
        hive.Phase = PhaseFailed;
        await SetObjectStates(runner, hive.StabiliserId, StabiliserType, ("interaction_state", 1), ("bomb_defence", PhaseFailed));
        if (hive.AilithId != 0)
            await SetMonsterStates(runner, hive.AilithId, ("bomb_defence", PhaseFailed), ("shielded", 0));
        foreach (var sp in hive.Spawners)
            await SetObjectStates(runner, sp.SpawnerId, SpawnerType, ("spawning", 3));
        foreach (var pad in hive.Skills)
        {
            pad.Ready = false;
            await SetObjectStates(runner, pad.Id, SkillObjectType, ("ready", 0));
        }
        if (hive.EnvironmentOn)
        {
            await AreaEnvironments.Clear(runner, "breach", -1.0f, "0x00df Hive environment override cleared");
            hive.EnvironmentOn = false;
        }
        await Broadcast(members, InstanceProtocol.PlaySoundEffect(0, BombFailSound), "0x01c9 BreachBombFail");
        await SendHiveRulesetUpdate(members, hive);
        await ClearMonsters(runner, hive.Monsters, hive.AllMonsterIds);
        foreach (var m in members)
        {
            await BreachHub.SetTutorialFlagAsync(m, BreachHub.QfTutorialFortFailed, on: true);
            await PlayerOf(m).Tell("Failed to Defend Ailith.");
        }
        Console.WriteLine($"[breach] Hive defense failed in {runner.Layout.Id} at wave {hive.Wave}/{hive.TotalWaves}");
    }

    async Task OpenHiveChest(Player player, HiveState hive, HiveChest chest)
    {
        if (chest.Opened) return;
        chest.Opened = true;
        chest.Id = await ShowChestOpened(player, chest.Id, chest.X, chest.Y, chest.Rotation, chest.Model);
        await DropBreachChestRewards(player, (chest.X, chest.Y), AreaLevel(player), AtlasOf(player, hive), AreaRng(player),
            brokenSpawners: hive.BrokenSpawners, isLarge: true);
    }

    /// <summary>The granted effects whose damage the client data gives: Ailith's meteors (Bombard) and the freeze pulse
    /// her Freeze, Decoy and Grasping Hands daemons cast.</summary>
    internal const string MeteorEffect = "GSChayulaSkillMeteorLarge", FreezePulseEffect = "GSChayulaSkillFreezePulse",
        SmallMeteorEffect = "GSChayulaSkillMeteorSmall";

    /// <summary>Bombard the Hiveborn is a meteor shower (its daemon's GTChayulaSkillMeteorShower drops
    /// GSChayulaSkillMeteorSmall again and again): one meteor a <see cref="MeteorInterval"/> for
    /// <see cref="BombardSeconds"/>, each on a Hiveborn in range. The length and rate are ESTIMATED.</summary>
    internal const double BombardSeconds = 5.0, MeteorInterval = 0.25;
    const double BombardRange = 75, MeteorRadius = 15;
    const string SmallMeteorArt = "Metadata/Effects/Spells/NPC/League/Chayula/spawnedskill_meteor/150_meteor.ao";

    /// <summary>One meteor of the shower: on a random living monster within <see cref="BombardRange"/> of
    /// <paramref name="centre"/> (a random point when none), hitting what stands within <see cref="MeteorRadius"/>.</summary>
    internal static async Task DropMeteor(Player runner, List<uint> monsters, List<(uint Id, SpawnedMonster Monster)> pending,
        (int X, int Y) centre, int level, BreachAtlas atlas, Random rng)
    {
        var spots = MonsterSpots(runner, monsters, centre, BombardRange, 64);
        (int X, int Y) at = spots.Count > 0 ? spots[rng.Next(spots.Count)]
            : runner.Layout.Near((centre.X + rng.Next(-40, 41), centre.Y + rng.Next(-40, 41)));
        await ShowArt(runner, at, SmallMeteorArt, 2.0);
        await DamageMonstersNear(runner, monsters, pending, at, MeteorRadius, AilithSkillHit(SmallMeteorEffect, level, atlas), rng);
    }

    /// <summary>A daemon skill's damage effectiveness at <paramref name="level"/>, as GolemCatalog computes monster skills:
    /// (SkillDamageBaseEffectiveness + SkillDamageIncrementalEffectiveness x (level - 1)) x the stat set's
    /// BaseEffectiveness x (1 + its IncrementalEffectiveness)^(level - 1) [data, preloaded in <see cref="BreachTables.LoadGameData"/>].</summary>
    static double Effectiveness(string effectId, int level)
    {
        if (!AilithSkillEffectiveness.TryGetValue(effectId, out var set)) return 0;
        int l = Math.Max(1, level) - 1;
        return (SkillDamageBaseEffectiveness + SkillDamageIncrementalEffectiveness * l)
            * set.Base * Math.Pow(1 + set.Incremental, l);
    }

    /// <summary>An Ailith skill's hit from its granted effect's float stats: the meteor's 80-120% chaos, the pulse's 40-60%
    /// cold and 40-60% chaos, of <see cref="Effectiveness"/>, raised by the Atlas's Hive skill damage.</summary>
    internal static DamagePacket AilithSkillHit(string effectId, int level, BreachAtlas atlas)
    {
        double e = Effectiveness(effectId, level) * Math.Max(0.25, 1.0 + atlas.HiveSkillDamagePct / 100.0);
        return effectId is MeteorEffect or SmallMeteorEffect
            ? DamagePacket.Of(DamageType.Chaos, 0.8 * e, 1.2 * e)
            : DamagePacket.Of(DamageType.Cold, 0.4 * e, 0.6 * e).Add(DamageType.Chaos, new(0.4 * e, 0.6 * e));
    }

    /// <summary>A second of the Dreamer's Flame (Enhanced Flame, the flame wall): "significant damage over time" (the
    /// guides) with no number in the client data, so half a small meteor's chaos hit (GSChayulaSkillMeteorSmall) a second:
    /// about 16-24 thousand at area level 83, a Hiveborn burnt down in a few seconds. ESTIMATED.</summary>
    internal static DamagePacket FlameBurnHit(int level, BreachAtlas atlas)
    {
        var meteor = AilithSkillHit(SmallMeteorEffect, level, atlas)[DamageType.Chaos];
        return DamagePacket.Of(DamageType.Chaos, meteor.Min / 2, meteor.Max / 2);
    }

    /// <summary>Hits the Hive's monsters within <paramref name="radius"/> with <paramref name="hit"/>, rolled for each and
    /// reduced by its resistances (a spell, not critical).</summary>
    static Task DamageHiveMonstersNear(Player runner, HiveState hive, (int X, int Y) centre, double radius, DamagePacket hit,
        Random rng, double slowSeconds = 0) =>
        DamageMonstersNear(runner, hive.Monsters, hive.PendingKills, centre, radius, hit, rng, slowSeconds);

    /// <summary>As <see cref="DamageHiveMonstersNear(Player, HiveState, (int X, int Y), double, DamagePacket, Random, double)"/>
    /// for any encounter's monsters (the Hive Fortress's too).</summary>
    internal static async Task DamageMonstersNear(Player runner, List<uint> monsters, List<(uint Id, SpawnedMonster Monster)> pending,
        (int X, int Y) centre, double radius, DamagePacket hit, Random rng, double slowSeconds = 0)
    {
        double now = AreaTime(runner);
        foreach (uint id in monsters.ToList())
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var pos = m.Walk.Position(now);
            if (double.Hypot(pos.X - centre.X, pos.Y - centre.Y) > radius) continue;
            int damage = MonsterDamage(m, hit.Roll(rng), critical: false, attack: false, default).Damage;
            await DamageMonster(runner, pending, id, m, damage, now, slowSeconds);
        }
    }

    /// <summary>As above with a fixed (ESTIMATED) amount, for the effects without numbers in the client data.</summary>
    internal static async Task DamageMonstersNear(Player runner, List<uint> monsters, List<(uint Id, SpawnedMonster Monster)> pending,
        (int X, int Y) centre, double radius, int damage, double slowSeconds = 0)
    {
        double now = AreaTime(runner);
        foreach (uint id in monsters.ToList())
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var pos = m.Walk.Position(now);
            if (double.Hypot(pos.X - centre.X, pos.Y - centre.Y) > radius) continue;
            await DamageMonster(runner, pending, id, m, damage, now, slowSeconds);
        }
    }

    static async Task DamageMonster(Player runner, List<(uint Id, SpawnedMonster Monster)> pending, uint id, SpawnedMonster m,
        int damage, double now, double slowSeconds)
    {
        if (slowSeconds > 0) m.BusyUntil = Math.Max(m.BusyUntil, now + slowSeconds * 0.5);
        uint dealt = (uint)Math.Min(m.Life, (uint)Math.Max(1, damage));
        m.Life -= dealt;
        await SendWorldRecord(runner, id, InstanceProtocol.LifeUpdate(id, m.Life), null);
        if (m.Life == 0)
        {
            m.Dead = true;
            m.Aggro = false;
            m.ActionGeneration++;
            CleanupDeadMonsterLocked(runner.Area, id, m);
            pending.Add((id, m));
        }
    }

    /// <summary>The damage of a breakable spawner's burst (no numbers in the client data). ESTIMATED.</summary>
    internal static int SkillDamage(int areaLevel, BreachAtlas atlas, int baseDmg)
    {
        double levelScale = 1.0 + Math.Max(0, areaLevel - 68) * 0.12;
        double atlasScale = Math.Max(0.25, 1.0 + atlas.HiveSkillDamagePct / 100.0);
        return Math.Max(1, (int)Math.Round(baseDmg * levelScale * atlasScale));
    }

    static async Task DamageHiveMonstersNear(Player runner, HiveState hive, (int X, int Y) centre, double radius, int damage, double slowSeconds = 0)
    {
        double now = AreaTime(runner);
        foreach (uint id in hive.Monsters.ToList())
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
            var pos = m.Walk.Position(now);
            if (double.Hypot(pos.X - centre.X, pos.Y - centre.Y) > radius) continue;
            await DamageMonster(runner, hive.PendingKills, id, m, damage, now, slowSeconds);
        }
    }

    /// <summary>The kills Ailith's skills made, through the normal kill path (rewards, experience, drops, the remaining
    /// count), as DamageAuras finishes its own. Call it with the encounter's Gate free.</summary>
    internal static (uint Id, SpawnedMonster Monster)[]? DrainPendingKills(List<(uint Id, SpawnedMonster Monster)> pending)
    {
        if (pending.Count == 0) return null;
        var kills = pending.ToArray();
        pending.Clear();
        return kills;
    }

    internal static async Task FinishKills(Player runner, (uint Id, SpawnedMonster Monster)[]? kills)
    {
        if (kills is null) return;
        foreach (var (id, m) in kills) await MonsterKilled(runner, id, m, byHit: false);
    }

    /// <summary>Removes the encounter's living monsters from the area (a failed defense) and forgets their ids.</summary>
    internal static async Task ClearMonsters(Player runner, List<uint> monsters, HashSet<uint> allIds)
    {
        var area = runner.Area;
        using (HoldMonstersRemaining(runner))
        {
            foreach (uint id in monsters)
            {
                if (!area.Monsters.TryGetValue(id, out var m) || m.Dead || m.Life == 0) continue;
                m.Life = 0;
                m.Dead = true;
                m.Aggro = false;
                m.ActionGeneration++;
                area.Monsters.Remove(id);
                runner.Instance.World.MonsterOrigins.TryRemove(id, out _);
                await SendWorldRemoval(runner, id, null);
            }
        }
        monsters.Clear();
        allIds.Clear();
        await SendRemainingMonsters(runner);
    }

    static async Task SendHiveRulesetUpdate(List<Player> members, HiveState hive)
    {
        uint wireState = hive.Phase switch
        {
            PhaseRunning => BreachRulesets.EstablishedActive,
            PhaseSucceeded => BreachRulesets.EstablishedSucceeded,
            PhaseFailed => BreachRulesets.EstablishedFailed,
            _ => BreachRulesets.EstablishedInactive,
        };
        if (BreachRulesets.EstablishedState(wireState, hive.CentreX, hive.CentreY, isSkyFortress: false) is { } st)
            await Broadcast(members, st, $"0x02c9 EstablishedBrequelEncounterRules state={wireState}");
        if (BreachRulesets.EstablishedWave(hive.Phase == PhaseRunning ? hive.Wave : 0, hive.Phase == PhaseRunning ? hive.TotalWaves : 0) is { } wv)
            await Broadcast(members, wv, null);
        int remaining = Math.Max(0, hive.MaxHits - hive.HitsTaken);
        bool shielded = members.Count > 0 && hive.ShieldUntil > AreaTime(members[0]);
        if (BreachRulesets.EstablishedHealth(remaining, hive.MaxHits, shielded) is { } hp)
            await Broadcast(members, hp, null);
        if (BreachRulesets.EstablishedOverlay(hive.Phase == PhaseRunning) is { } ov)
            await Broadcast(members, ov, null);
        if (hive.Phase == PhaseRunning)
        {
            if (BreachRulesets.BarrierRadius(hive.CentreX, hive.CentreY, 60f, 60f, 1f, 1f) is { } br)
                await Broadcast(members, br, null);
            if (BreachRulesets.BarrierActive(true) is { } ba)
                await Broadcast(members, ba, null);
        }
        else if (hive.Phase is PhaseSucceeded or PhaseFailed)
        {
            if (BreachRulesets.BarrierActive(false) is { } ba)
                await Broadcast(members, ba, null);
        }
    }
}
