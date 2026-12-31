using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Delirium Mirror ground volatile pods (<c>DoodadDaemonBloodBagVolatile1..3</c>), pack spawner pods
/// (<c>DoodadDaemonEggFodderSpawner1..2</c> + Magic, <c>DoodadDaemonGlobSpawnPack</c> + Magic/Rare),
/// ambient non-proximity ground doodads (<c>DoodadDaemonEyes1..3</c>, <c>DoodadDaemonPimple1</c>,
/// <c>DoodadDaemonSpikes</c>, <c>DoodadDaemonSpikes2</c>), and chasing <c>AfflictionVolatile</c> cores
/// (<c>AfflictionVolatileSuicideExplosion</c>).
/// </summary>
public static class DeliriumVolatiles
{
    public const string VolatilePath = "Metadata/Monsters/LeagueAffliction/Volatile/AfflictionVolatile";
    public static readonly string[] BloodBagPodPaths =
    [
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonBloodBagVolatile1",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonBloodBagVolatile2",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonBloodBagVolatile3",
    ];
    public static readonly string[] PackPodPaths =
    [
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEggFodderSpawner1",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEggFodderSpawner2",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEggFodderSpawner1Magic",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEggFodderSpawner2Magic",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGlobSpawnPack",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGlobSpawnPackMagic",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGlobSpawnPackRare",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGlobSpawnFaridunPack",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGlobSpawnFaridunPackMagic",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGlobSpawnFaridunPackRare",
    ];
    public static readonly string[] AmbientDoodadPaths =
    [
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEyes1",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEyes2",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonEyes3",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonPimple1",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonSpikes",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonSpikes2",
    ];
    public static readonly string[] VanishDoodadPaths =
    [
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGoatFillet1Vanish",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGoatFillet2Vanish",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGoatRhoa1Vanish",
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonGoatBone1Vanish",
    ];
    static readonly int[] PackPodWeights = [18, 18, 10, 10, 14, 9, 6, 12, 8, 5];
    public const string SpawnNovaEffectId = "AfflictionMinionSpawnNova";
    public const string ExplosionEffectId = "AfflictionVolatileSuicideExplosion";

    public const double PodTriggerRadius = 14.0;
    public const double VanishTriggerRadius = 18.0;
    public const double VolatileContactRadius = 7.0;
    public const double VolatileFuseSeconds = 6.0;
    public const double VolatileArmSeconds = 0.25;
    public const double PodSpawnIntervalSeconds = 3.5;
    public const double PodRemoveDelaySeconds = 0.9;
    public const int PackPodChancePct = 60;
    public const int MaxActivePods = 24;
    public const int MaxTotalPods = 96;
    /// <summary>Most Astral spawners the Mirage's stat adds in one encounter (our cap).</summary>
    public const int MaxFaridunPods = 24;
    public const int MaxActiveAmbient = 32;
    public const int MaxTotalAmbient = 128;
    public const int MaxActiveVanishes = 16;
    public const int MaxTotalVanishes = 64;
    public const int MaxActiveVolatiles = 10;

    internal static readonly Dictionary<uint, int> InvulnerableStats = new() { [Stat.BaseCannotBeDamaged] = 1 };

    public sealed class PodEntry(uint id, int x, int y, string path, int coreCount, bool isPack, ushort? novaSkillId)
    {
        public uint Id { get; } = id;
        public int X { get; } = x;
        public int Y { get; } = y;
        public string Path { get; } = path;
        public int CoreCount { get; } = coreCount;
        public bool IsPack { get; } = isPack;
        public ushort? NovaSkillId { get; } = novaSkillId;
        public bool Popped { get; set; }
        public double RemoveAt { get; set; }
    }

    public sealed class CoreEntry(uint id, double speed, double armAt, double fuseAt)
    {
        public uint Id { get; } = id;
        public double Speed { get; } = speed;
        public double ArmAt { get; set; } = armAt;
        public double FuseAt { get; set; } = fuseAt;
        public double NextMoveAt { get; set; }
    }

    public sealed class VanishEntry(uint id, int x, int y, string path)
    {
        public uint Id { get; } = id;
        public int X { get; } = x;
        public int Y { get; } = y;
        public string Path { get; } = path;
        public bool Vanished { get; set; }
        public double RemoveAt { get; set; }
    }

    public sealed class VolatileState
    {
        public List<PodEntry> Pods { get; init; } = [];
        public List<CoreEntry> Cores { get; init; } = [];
        public List<uint> AmbientIds { get; init; } = [];
        public List<VanishEntry> Vanishes { get; init; } = [];
        public double NextPodSpawnAt { get; set; }
        public int TotalPodsSpawned { get; set; }
        /// <summary>The Astral spawners map_delirium_faridun_additional_monster_spawners added: the pod caps grow by as many.</summary>
        public int FaridunPods { get; set; }
        public int TotalAmbientSpawned { get; set; }
        public int TotalVanishesSpawned { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public bool Spawning { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] internal bool Ticking;
        [System.Text.Json.Serialization.JsonIgnore] internal readonly List<PodEntry> PodsScratch = [];
        [System.Text.Json.Serialization.JsonIgnore] internal readonly List<VanishEntry> VanishesScratch = [];
        [System.Text.Json.Serialization.JsonIgnore] internal readonly List<CoreEntry> CoresScratch = [];
        [System.Text.Json.Serialization.JsonIgnore] internal readonly List<(Player Player, (int X, int Y) Pos)> AliveScratch = [];
        [System.Text.Json.Serialization.JsonIgnore] internal readonly List<(int X, int Y)> AnchorsScratch = [];
    }

    internal static VolatileState Snapshot(VolatileState source) => new()
    {
        Pods = [.. source.Pods.Select(p => new PodEntry(p.Id, p.X, p.Y, p.Path, p.CoreCount, p.IsPack, p.NovaSkillId) { Popped = p.Popped, RemoveAt = p.RemoveAt })],
        Cores = [.. source.Cores.Select(c => new CoreEntry(c.Id, c.Speed, c.ArmAt, c.FuseAt) { NextMoveAt = c.NextMoveAt })],
        AmbientIds = [.. source.AmbientIds],
        Vanishes = [.. source.Vanishes.Select(v => new VanishEntry(v.Id, v.X, v.Y, v.Path) { Vanished = v.Vanished, RemoveAt = v.RemoveAt })],
        NextPodSpawnAt = source.NextPodSpawnAt,
        TotalPodsSpawned = source.TotalPodsSpawned,
        FaridunPods = source.FaridunPods,
        TotalAmbientSpawned = source.TotalAmbientSpawned,
        TotalVanishesSpawned = source.TotalVanishesSpawned,
    };

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static bool Here(Player player, GameArea area, InstanceState instance) =>
        Current(player) && ReferenceEquals(player.Area, area) && ReferenceEquals(player.Instance, instance);

    static IEnumerable<Player> AliveClients(Player player) =>
        InGame.Keys.Where(c => c.HasClient && ReferenceEquals(c.Instance, player.Instance)
            && Current(c) && c.PlayerLife > 0 && !InGracePeriod(c));

    static StateMachineData? PodStates(StateMachineData? states)
    {
        if (states is null) return null;
        var next = states;
        if (next.IndexOf("visible") >= 0) next = next.Set("visible", 1);
        if (next.IndexOf("blocking") >= 0) next = next.Set("blocking", 0);
        return next;
    }

    internal static (uint Key, int Value)[] InvulnerableClientStats()
    {
        var list = new List<(uint, int)>(2) { (Stat.HideMiniLifeBar, 1) };
        if (StatCatalog.IsClientId(Stat.BaseCannotBeDamaged)) list.Add((Stat.BaseCannotBeDamaged, 1));
        return [.. list];
    }

    public sealed record PodSummonSpec(int EffectRow, int Count, MonsterRarity Rarity, int AlternateMinion, int RadiusPct);

    const int VolatileSpecificMonsterId = 474;

    /// <summary>Reads a Delirium pod's summon <c>GrantedEffects</c> stats (<c>NumberOfMonstersToSummon</c>,
    /// <c>SummonedMonsterRarity</c>, <c>AlternateMinion</c>, <c>SummonSpecificMonstersRadiusPlusPct</c>).</summary>
    public static IReadOnlyList<PodSummonSpec> PodSummonSpecs(SkillCatalog catalog, string podPath, byte level)
    {
        if (Monsters.Find(podPath) is not { GrantedEffects.Count: > 0 } variety) return [];
        var specs = new List<PodSummonSpec>();
        foreach (int effectRow in variety.GrantedEffects)
        {
            if (catalog.EffectId(effectRow) == SpawnNovaEffectId) continue;
            var stats = catalog.EffectStats(effectRow, level);
            int Get(uint key)
            {
                for (int i = 0; i < stats.Count; i++)
                    if (stats[i].Item1 == key) return stats[i].Item2;
                return 0;
            }
            int count = Get(Stat.NumberOfMonstersToSummon);
            int alt = Get(Stat.AlternateMinion);
            if (count <= 0 && alt <= 0) continue;
            var rarity = Get(Stat.SummonedMonsterRarity) switch
            {
                >= 2 => MonsterRarity.Rare,
                1 => MonsterRarity.Magic,
                _ => MonsterRarity.Normal,
            };
            specs.Add(new(effectRow, Math.Max(1, count), rarity, alt, Get(Stat.SummonSpecificMonstersRadiusPlusPct)));
        }
        return specs;
    }

    static int CoreCountForPod(string path) => path switch
    {
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonBloodBagVolatile1" => 1,
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonBloodBagVolatile2" => 3,
        "Metadata/Monsters/LeagueAffliction/DoodadDaemons/DoodadDaemonBloodBagVolatile3" => 6,
        _ => 0,
    };

    static double Distance((int X, int Y) a, (int X, int Y) b) =>
        Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));

    static (int X, int Y) Toward(AreaLayout layout, (int X, int Y) from, (int X, int Y) to, double stepDist)
    {
        double d = Distance(from, to);
        var raw = d <= stepDist
            ? to
            : ((int)Math.Round(from.X + (to.X - from.X) * stepDist / d),
               (int)Math.Round(from.Y + (to.Y - from.Y) * stepDist / d));
        if (layout.WalkableFor(raw.Item1, raw.Item2, 0)) return raw;
        var near = layout.Near(raw);
        return layout.WalkableFor(near.X, near.Y, 0) ? near : from;
    }

    /// <summary>Builds the level-scaled <c>AfflictionVolatileSuicideExplosion</c> attack (50% physical converted to fire).</summary>
    public static (MonsterAttack Attack, double Radius) BuildVolatileAttack(Player player, MonsterCatalog.Variety variety,
        byte level, MonsterModEffects? modEffects = null)
    {
        var catalog = SkillsFor(player);
        int effect = catalog.EffectRow(ExplosionEffectId);
        var effects = modEffects ?? MonsterModEffects.None;
        if (effect >= 0)
        {
            var baseAttack = BossKits.AttackFor(player, variety, level, effect, SkillCatalog.FirstSkillId) with
            {
                Effect = effect,
                Spell = true,
                Secondary = true,
                AreaAtSelf = true,
            };
            var stats = GolemData.Skill(catalog, effect, level).Stats;
            double fireShare = Math.Clamp(stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire), 0, 100) / 100.0;
            var dmg = baseAttack.Damage;
            if (fireShare > 0 && !dmg[DamageType.Physical].IsZero)
            {
                var phys = dmg[DamageType.Physical];
                var converted = DamagePacket.Empty;
                foreach (var type in DamageTypes.ConversionOrder)
                {
                    if (type == DamageType.Physical)
                        converted = converted.Add(DamageType.Physical, new(phys.Min * (1 - fireShare), phys.Max * (1 - fireShare)));
                    else if (type == DamageType.Fire)
                        converted = converted.Add(DamageType.Fire, dmg[DamageType.Fire].Add(phys.Scale(fireShare)));
                    else if (!dmg[type].IsZero)
                        converted = converted.Add(type, dmg[type]);
                }
                dmg = converted;
            }
            dmg = effects.Hit(dmg, level);
            double radius = BossKits.AreaRadius(catalog, effect, level) is > 0 and var r ? r : 10.0;
            return (baseAttack with { Damage = dmg, AreaRadius = radius }, radius);
        }

        var (min, max) = Monsters.BaseDamage(variety, level) ?? (20, 30);
        var fallback = effects.Hit(DamagePacket.Of(DamageType.Physical, min * 0.5, max * 0.5)
            .Add(DamageType.Fire, new(min * 0.5, max * 0.5)), level);
        return (new MonsterAttack(SkillCatalog.FirstSkillId, 1.0, 10.0, fallback)
        {
            Spell = true,
            Secondary = true,
            AreaAtSelf = true,
            AreaRadius = 10.0,
        }, 10.0);
    }

    static string PickPackPodPath(Random rng)
    {
        int total = 0;
        for (int i = 0; i < PackPodWeights.Length; i++) total += PackPodWeights[i];
        int roll = rng.Next(total);
        for (int i = 0; i < PackPodPaths.Length; i++)
        {
            roll -= PackPodWeights[i];
            if (roll < 0) return PackPodPaths[i];
        }
        return PackPodPaths[0];
    }

    const int FaridunPackPodStart = 7;

    static string PickFaridunPodPath(Random rng)
    {
        int total = 0;
        for (int i = FaridunPackPodStart; i < PackPodPaths.Length; i++) total += PackPodWeights[i];
        int roll = rng.Next(total);
        for (int i = FaridunPackPodStart; i < PackPodPaths.Length; i++)
        {
            roll -= PackPodWeights[i];
            if (roll < 0) return PackPodPaths[i];
        }
        return PackPodPaths[FaridunPackPodStart];
    }

    static string PickPodPath(Random rng) => rng.Next(100) < PackPodChancePct
        ? PickPackPodPath(rng)
        : BloodBagPodPaths[rng.Next(BloodBagPodPaths.Length)];

    static Task<uint> SpawnDoodadMonster(Player player, DeliriumMirrorEncounter.MirrorState state, string path,
        int x, int y, byte level, GrantedSkill[]? ownedSkills, Action<uint, SpawnedMonster> onSpawn)
    {
        var area = player.Area;
        var instance = player.Instance;
        // Established placement bypasses the monster placement solver. Near returns the
        // probe unchanged when no floor exists around it, even outside the map.
        if (!Current(player) || !player.Layout.WalkableFor(x, y, 1) || player.Barrier.Contains((x, y))
            || Monsters.Find(path) is not { Supported: true } rawVariety) return Task.FromResult(0u);
        var variety = rawVariety with { StateMachine = PodStates(rawVariety.StateMachine) };
        // friendly: true + instanceOwned: true marks scenery Hostile=false (excluded from /remaining)
        // while keeping IsMinion=false and recording origins on Instance.World.MonsterOrigins for re-entry replay.
        return SpawnMonster(player, variety, level, MonsterRarity.Normal, x, y,
            friendly: true, unrisen: false, scripted: true, nonBlocking: true, instanceOwned: true, bulk: true, log: false,
            extraStats: InvulnerableClientStats(), ownedSkills: ownedSkills,
            placement: MonsterPlacement.Established,
            // The Faridun OT reads both numbers before its visible state. Keep the terrain height and
            // choose one of the eight attached anomalies once, without consuming the pack RNG.
            shape: o => o with
            {
                Blocking = false,
                Variables = variety.Row is 8512 or 8513 or 8514
                    ? [EntityVariable.Int("RandomHeightOffset", 0), EntityVariable.Int("RandomNumber", o.AnimationSeed % 8)]
                    : o.Variables,
            },
            ownedCurrent: () => Here(player, area, instance)
                && state.Stage == DeliriumMirrorEncounter.MirrorStage.Active,
            owned: (id, m) =>
            {
                m.NoRewards = true;
                m.Attack = null;
                m.Aggro = false;
                m.EntranceGrace = true;
                m.EncounterStats = InvulnerableStats;
                onSpawn(id, m);
            });
    }

    /// <summary>Spawns a Delirium volatile or pack pod at <paramref name="x"/>, <paramref name="y"/> with <c>visible = 1</c> and <c>blocking = 0</c>.</summary>
    public static Task<uint> SpawnPodAt(Player player, DeliriumMirrorEncounter.MirrorState state, string podPath,
        int x, int y, byte level, double now)
    {
        var catalog = SkillsFor(player);
        int novaEffect = catalog.EffectRow(SpawnNovaEffectId);
        const ushort novaSkillId = 0x4000;
        GrantedSkill[]? ownedSkills = null;
        ushort? novaId = null;
        if (novaEffect >= 0 && catalog.FindByRow(novaSkillId, novaEffect, level,
            [(Stat.SkillBehaviourVariation, catalog.BehaviourVariation(novaEffect))]) is { } novaSkill)
        {
            ownedSkills = [novaSkill];
            novaId = novaSkillId;
        }
        var specs = PodSummonSpecs(catalog, podPath, level);
        int coreCount = 0;
        bool isPack;
        if (specs.Count > 0)
        {
            bool spawnsVolatiles = specs[0].AlternateMinion == VolatileSpecificMonsterId;
            isPack = !spawnsVolatiles;
            if (spawnsVolatiles) coreCount = specs[0].Count;
        }
        else
        {
            coreCount = CoreCountForPod(podPath);
            isPack = coreCount == 0;
        }
        return SpawnDoodadMonster(player, state, podPath, x, y, level, ownedSkills, (id, _) =>
        {
            lock (state)
            {
                if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
                state.Volatiles.Pods.Add(new(id, x, y, podPath, coreCount, isPack, novaId));
                state.Volatiles.TotalPodsSpawned++;
            }
        });
    }

    /// <summary>Spawns an ambient non-proximity Delirium ground doodad at <paramref name="x"/>, <paramref name="y"/> with <c>visible = 1</c> and <c>blocking = 0</c>.</summary>
    public static Task<uint> SpawnAmbientDoodadAt(Player player, DeliriumMirrorEncounter.MirrorState state, string path,
        int x, int y, byte level) =>
        SpawnDoodadMonster(player, state, path, x, y, level, null, (id, _) =>
        {
            lock (state)
            {
                if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
                state.Volatiles.AmbientIds.Add(id);
                state.Volatiles.TotalAmbientSpawned++;
            }
        });

    /// <summary>Spawns a proximity-vanishing Delirium hallucination doodad at <paramref name="x"/>, <paramref name="y"/>.</summary>
    public static Task<uint> SpawnVanishDoodadAt(Player player, DeliriumMirrorEncounter.MirrorState state, string path,
        int x, int y, byte level) =>
        SpawnDoodadMonster(player, state, path, x, y, level, null, (id, _) =>
        {
            lock (state)
            {
                if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
                state.Volatiles.Vanishes.Add(new(id, x, y, path));
                state.Volatiles.TotalVanishesSpawned++;
            }
        });

    // Kept with its earlier signature for independently compiled modules and mods.
    public static Task PrepopulateClusters(Player player, DeliriumMirrorEncounter.MirrorState state,
        IReadOnlyList<(int X, int Y)> anchors, byte level, double now, int clusterCount, int podsPerCluster, int ambientPerCluster) =>
        PrepopulateClusters(player, state, anchors, level, now, clusterCount, podsPerCluster, ambientPerCluster, 0);

    /// <summary>Pre-populates clusters of Delirium pack/volatile pods and ambient/vanish ground doodads inside active fog.</summary>
    public static async Task PrepopulateClusters(Player player, DeliriumMirrorEncounter.MirrorState state,
        IReadOnlyList<(int X, int Y)> anchors, byte level, double now, int clusterCount, int podsPerCluster, int ambientPerCluster,
        int extraFaridunPods)
    {
        var area = player.Area;
        var instance = player.Instance;
        if (anchors.Count == 0 || !Here(player, area, instance)) return;
        var rng = AreaRng(player);
        for (int c = 0; c < clusterCount; c++)
        {
            var anchor = anchors[rng.Next(anchors.Count)];
            double angle = rng.NextDouble() * Math.Tau;
            int radius = 18 + rng.Next(26);
            var center = player.Layout.Near((anchor.X + (int)Math.Round(Math.Cos(angle) * radius),
                anchor.Y + (int)Math.Round(Math.Sin(angle) * radius)));
            if (!player.Layout.WalkableFor(center.X, center.Y, 1) || !state.IsCellInFog(center.X, center.Y)) continue;

            // map_delirium_faridun_additional_monster_spawners: extra Astral (Faridun) pack spawners per cluster.
            // They have their own budget (FaridunPods raises the pod caps by as many), so they take no room from the others.
            for (int p = 0; p < podsPerCluster + extraFaridunPods; p++)
            {
                bool extra = p >= podsPerCluster, canPod;
                lock (state)
                {
                    if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
                    int room = state.Volatiles.FaridunPods;
                    canPod = extra
                        ? room < MaxFaridunPods
                        : state.Volatiles.Pods.Count(x => !x.Popped) < MaxActivePods + room && state.Volatiles.TotalPodsSpawned < MaxTotalPods + room;
                }
                if (!canPod)
                {
                    if (extra) break;
                    p = podsPerCluster - 1; // the cluster's own pods are full: on to its Astral spawners
                    continue;
                }
                double pa = rng.NextDouble() * Math.Tau;
                int pr = p == 0 ? 0 : 3 + rng.Next(9);
                var at = player.Layout.Near((center.X + (int)Math.Round(Math.Cos(pa) * pr),
                    center.Y + (int)Math.Round(Math.Sin(pa) * pr)));
                if (!state.IsCellInFog(at.X, at.Y)) continue;
                // A transfer during the previous spawn's await must not place pods in the new area.
                if (!Here(player, area, instance)) return;
                // Reserved before the spawn so the next check sees it; a spawn that fails gives the room back.
                if (extra) lock (state) state.Volatiles.FaridunPods++;
                uint pod = await SpawnPodAt(player, state, extra ? PickFaridunPodPath(rng) : PickPodPath(rng), at.X, at.Y, level, now);
                if (extra && pod == 0) lock (state) state.Volatiles.FaridunPods--;
            }

            for (int a = 0; a < ambientPerCluster; a++)
            {
                bool spawnVanish = rng.Next(100) < 35;
                bool canAmbient, canVanish;
                lock (state)
                {
                    if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
                    canAmbient = state.Volatiles.AmbientIds.Count < MaxActiveAmbient && state.Volatiles.TotalAmbientSpawned < MaxTotalAmbient;
                    canVanish = state.Volatiles.Vanishes.Count(v => !v.Vanished) < MaxActiveVanishes && state.Volatiles.TotalVanishesSpawned < MaxTotalVanishes;
                }
                if (spawnVanish && !canVanish) spawnVanish = false;
                if (!spawnVanish && !canAmbient)
                {
                    if (canVanish) spawnVanish = true;
                    else break;
                }
                double aa = rng.NextDouble() * Math.Tau;
                int ar = 3 + rng.Next(12);
                var at = player.Layout.Near((center.X + (int)Math.Round(Math.Cos(aa) * ar),
                    center.Y + (int)Math.Round(Math.Sin(aa) * ar)));
                if (state.IsCellInFog(at.X, at.Y))
                {
                    if (!Here(player, area, instance)) return;
                    if (spawnVanish)
                        await SpawnVanishDoodadAt(player, state, VanishDoodadPaths[rng.Next(VanishDoodadPaths.Length)], at.X, at.Y, level);
                    else
                        await SpawnAmbientDoodadAt(player, state, AmbientDoodadPaths[rng.Next(AmbientDoodadPaths.Length)], at.X, at.Y, level);
                }
            }
        }
    }

    /// <summary>Spawns a chasing <c>AfflictionVolatile</c> core at <paramref name="x"/>, <paramref name="y"/>.</summary>
    public static Task<uint> SpawnVolatileCoreAt(Player player, DeliriumMirrorEncounter.MirrorState state,
        int x, int y, byte level, double now) => SpawnVolatileCoreAt(player, state, x, y, level, now, summoner: 0);

    internal static async Task<uint> SpawnVolatileCoreAt(Player player, DeliriumMirrorEncounter.MirrorState state,
        int x, int y, byte level, double now, uint summoner)
    {
        var area = player.Area;
        var instance = player.Instance;
        if (!Current(player) || !player.Layout.WalkableFor(x, y, 0)
            || Monsters.Find(VolatilePath) is not { Supported: true } rawVariety) return 0;
        var states = rawVariety.StateMachine;
        if (states is not null && states.IndexOf("invisible") >= 0) states = states.Set("invisible", 0);
        var variety = rawVariety with { StateMachine = states, AggroRange = Math.Max(135, rawVariety.AggroRange) };
        double speed = variety.MovementSpeed > 0 ? variety.MovementSpeed : 24.0;
        uint spawnedId = await SpawnMonster(player, variety, level, MonsterRarity.Normal, x, y,
            unrisen: false, scripted: true, nonBlocking: true, bulk: true, log: false,
            extraStats: InvulnerableClientStats(),
            placement: MonsterPlacement.Established,
            shape: o => o with { Blocking = false },
            ownedCurrent: () => Here(player, area, instance)
                && state.Stage == DeliriumMirrorEncounter.MirrorStage.Active,
            owned: (id, m) =>
            {
                m.NoRewards = true;
                if (summoner != 0) m.SummonerId = summoner;
                m.Attack = null;
                m.Aggro = true;
                m.EntranceGrace = true;
                m.EncounterStats = InvulnerableStats;
                m.Walk.SetSpeed(speed, now);
                lock (state)
                {
                    if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
                    state.Volatiles.Cores.Add(new(id, speed, now + VolatileArmSeconds, now + VolatileFuseSeconds));
                }
            });
        return spawnedId;
    }

    /// <summary>Advances pod cluster spawning, proximity pod triggers, hallucination vanishes, volatile core chasing, and detonations.</summary>
    public static async Task Tick(Player player, DeliriumMirrorEncounter.MirrorState state, double now, float step,
        bool activeLifetime, Func<int, int, string, Task>? spawnPackAt = null)
    {
        if (!activeLifetime || !Current(player)) return;
        lock (state)
        {
            if (state.Volatiles.Ticking || state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
            state.Volatiles.Ticking = true;
        }
        try
        {
            await TickCore(player, state, now, step, spawnPackAt);
        }
        finally
        {
            var vs = state.Volatiles;
            vs.AliveScratch.Clear();
            vs.PodsScratch.Clear();
            vs.VanishesScratch.Clear();
            vs.CoresScratch.Clear();
            vs.AnchorsScratch.Clear();
            lock (state) vs.Ticking = false;
        }
    }

    static async Task TickCore(Player player, DeliriumMirrorEncounter.MirrorState state, double now, float step,
        Func<int, int, string, Task>? spawnPackAt)
    {
        var area = player.Area;
        var instance = player.Instance;
        var alive = state.Volatiles.AliveScratch;
        alive.Clear();
        if (player.Instance is { } inst)
        {
            var snap = inst.Presence.PlayersSnapshot;
            for (int i = 0; i < snap.Length; i++)
            {
                var c = snap[i];
                if (c.HasClient && ReferenceEquals(c.Instance, inst) && Current(c) && c.PlayerLife > 0 && !InGracePeriod(c))
                    alive.Add((c, c.Walk.Position(now)));
            }
        }
        else
        {
            foreach (var c in AliveClients(player)) alive.Add((c, c.Walk.Position(now)));
        }
        if (alive.Count == 0 && state.Volatiles.Cores.Count == 0 && state.Volatiles.Pods.Count == 0 && state.Volatiles.AmbientIds.Count == 0 && state.Volatiles.Vanishes.Count == 0) return;

        bool fogPaused;
        byte level;
        bool shouldSpawnCluster = false;
        bool initialCluster = false;
        bool deliriousMap = false;
        var podsSnapshot = state.Volatiles.PodsScratch;
        var vanishesSnapshot = state.Volatiles.VanishesScratch;
        var coresSnapshot = state.Volatiles.CoresScratch;
        lock (state)
        {
            if (state.Stage != DeliriumMirrorEncounter.MirrorStage.Active) return;
            fogPaused = state.FogPaused;
            deliriousMap = state.IsDeliriousMap;
            level = state.Level > 0 ? state.Level : (byte)Math.Clamp(ServerLevels.AreaLevel(player.Layout.Id), 68, 84);
            var vs = state.Volatiles;
            int activePods = 0;
            for (int i = 0; i < vs.Pods.Count; i++) if (!vs.Pods[i].Popped) activePods++;
            int activeVanishes = 0;
            for (int i = 0; i < vs.Vanishes.Count; i++) if (!vs.Vanishes[i].Vanished) activeVanishes++;
            bool hasPodRoom = activePods < MaxActivePods + vs.FaridunPods && vs.TotalPodsSpawned < MaxTotalPods + vs.FaridunPods;
            bool hasAmbientRoom = vs.AmbientIds.Count < MaxActiveAmbient && vs.TotalAmbientSpawned < MaxTotalAmbient;
            bool hasVanishRoom = activeVanishes < MaxActiveVanishes && vs.TotalVanishesSpawned < MaxTotalVanishes;
            if (!fogPaused && !vs.Spawning && now >= vs.NextPodSpawnAt && (hasPodRoom || hasAmbientRoom || hasVanishRoom))
            {
                bool anyInFog = false;
                for (int i = 0; i < alive.Count; i++)
                    if (state.IsCellInFog(alive[i].Pos.X, alive[i].Pos.Y)) { anyInFog = true; break; }
                if (anyInFog)
                {
                    initialCluster = vs.TotalPodsSpawned == 0 && vs.TotalAmbientSpawned == 0;
                    vs.NextPodSpawnAt = now + PodSpawnIntervalSeconds;
                    vs.Spawning = true;
                    shouldSpawnCluster = true;
                }
            }
            podsSnapshot.Clear();
            for (int i = 0; i < vs.Pods.Count; i++) podsSnapshot.Add(vs.Pods[i]);
            vanishesSnapshot.Clear();
            for (int i = 0; i < vs.Vanishes.Count; i++) vanishesSnapshot.Add(vs.Vanishes[i]);
            coresSnapshot.Clear();
            for (int i = 0; i < vs.Cores.Count; i++) coresSnapshot.Add(vs.Cores[i]);
        }

        if (shouldSpawnCluster)
        {
            try
            {
                var anchors = state.Volatiles.AnchorsScratch;
                anchors.Clear();
                for (int i = 0; i < alive.Count; i++)
                    if (state.IsCellInFog(alive[i].Pos.X, alive[i].Pos.Y)) anchors.Add(alive[i].Pos);
                if (anchors.Count > 0)
                {
                    int clusters = initialCluster ? 3 : (deliriousMap ? 2 : 1);
                    int podsPerCluster = initialCluster ? 3 : 2;
                    int ambientPerCluster = 2;
                    int extraFaridun = Math.Clamp(player.Instance.AreaStats(() => AreaLeagueStats(player))
                        .GetValueOrDefault(Stat.MapDeliriumFaridunAdditionalMonsterSpawners), 0, 4);
                    await PrepopulateClusters(player, state, anchors, level, now, clusters, podsPerCluster, ambientPerCluster,
                        extraFaridun);
                }
            }
            finally
            {
                lock (state) state.Volatiles.Spawning = false;
            }
        }

        // 1. Check pod proximity triggers & popped pod removals.
        for (int pi = 0; pi < podsSnapshot.Count; pi++)
        {
            if (!Here(player, area, instance)) return;
            var pod = podsSnapshot[pi];
            if (!pod.Popped)
            {
                if (!player.Area.Monsters.TryGetValue(pod.Id, out var pm) || pm.Dead || pm.Life == 0)
                {
                    lock (state) state.Volatiles.Pods.Remove(pod);
                    continue;
                }
                if (fogPaused) continue;
                bool triggered = false;
                for (int ai = 0; ai < alive.Count; ai++)
                    if (Distance(alive[ai].Pos, (pod.X, pod.Y)) <= PodTriggerRadius) { triggered = true; break; }
                if (triggered)
                    await TriggerPod(player, state, pod, pm, level, now, spawnPackAt);
            }
            else if (now >= pod.RemoveAt)
            {
                RemoveEntity(player, pod.Id);
                await SendWorldRemoval(player, pod.Id, $"0x02bd Delirium pod 0x{pod.Id:x} popped");
                lock (state) state.Volatiles.Pods.Remove(pod);
            }
        }

        // 1b. Check proximity-vanishing hallucination doodads.
        for (int vi = 0; vi < vanishesSnapshot.Count; vi++)
        {
            if (!Here(player, area, instance)) return;
            var vanish = vanishesSnapshot[vi];
            if (!vanish.Vanished)
            {
                if (!player.Area.Monsters.TryGetValue(vanish.Id, out var vm) || vm.Dead || vm.Life == 0)
                {
                    lock (state) state.Volatiles.Vanishes.Remove(vanish);
                    continue;
                }
                if (fogPaused) continue;
                bool near = false;
                for (int ai = 0; ai < alive.Count; ai++)
                    if (Distance(alive[ai].Pos, (vanish.X, vanish.Y)) <= VanishTriggerRadius) { near = true; break; }
                if (near)
                {
                    byte[]? hidePacket = null;
                    bool triggered = false;
                    using (ProjectileMutation(player, advance: false))
                    {
                        if (!player.Area.Monsters.TryGetValue(vanish.Id, out var currentVm) || !ReferenceEquals(currentVm, vm) || vm.Dead || vm.Life == 0)
                            continue;
                        triggered = true;
                        vm.Dead = true;
                        vm.Life = 0;
                        vm.NoRewards = true;
                        MonsterStateMachine.TrySet(player, vanish.Id, vm, "visible", 0, out hidePacket);
                    }
                    if (triggered)
                        lock (state)
                        {
                            vanish.Vanished = true;
                            vanish.RemoveAt = now + PodRemoveDelaySeconds;
                        }
                    if (hidePacket is not null)
                        await SendWorldRecord(player, vanish.Id, hidePacket, null);
                }
            }
            else if (now >= vanish.RemoveAt)
            {
                RemoveEntity(player, vanish.Id);
                await SendWorldRemoval(player, vanish.Id, $"0x02bd Delirium vanish doodad 0x{vanish.Id:x} disappeared");
                lock (state) state.Volatiles.Vanishes.Remove(vanish);
            }
        }

        // 2. Drive chasing AfflictionVolatile cores & detonate on contact or fuse timeout.
        for (int ci = 0; ci < coresSnapshot.Count; ci++)
        {
            if (!Here(player, area, instance)) return;
            var core = coresSnapshot[ci];
            if (!player.Area.Monsters.TryGetValue(core.Id, out var cm) || cm.Dead || cm.Life == 0)
            {
                lock (state) state.Volatiles.Cores.Remove(core);
                continue;
            }
            if (fogPaused)
            {
                lock (state)
                {
                    core.ArmAt += step;
                    core.FuseAt += step;
                }
                continue;
            }
            var from = cm.Walk.Position(now);
            Player? target = null;
            (int X, int Y) targetPos = default;
            double bestDist = double.MaxValue;
            double maxRange = Math.Max(135, cm.AggroRange);
            for (int ai = 0; ai < alive.Count; ai++)
            {
                var (p, pos) = alive[ai];
                double d = Distance(from, pos);
                if (d <= maxRange && d < bestDist)
                {
                    bestDist = d;
                    target = p;
                    targetPos = pos;
                }
            }

            if ((now >= core.ArmAt && target is not null && bestDist <= VolatileContactRadius) || now >= core.FuseAt)
            {
                await DetonateCore(player, state, core, cm, from, now);
                continue;
            }

            if (target is not null && now >= core.NextMoveAt)
            {
                lock (state) core.NextMoveAt = now + 0.2;
                var to = Toward(player.Layout, from, targetPos, core.Speed * 0.5);
                cm.Walk.SetSpeed(core.Speed, now);
                cm.Walk.Order(to.X, to.Y, now);
                await SendWorldRecord(player, core.Id,
                    InstanceProtocol.MoveTo(core.Id, to.X, to.Y, (float)core.Speed, InstanceProtocol.FollowTerrain),
                    null);
            }
        }
    }

    static async Task TriggerPod(Player player, DeliriumMirrorEncounter.MirrorState state, PodEntry pod,
        SpawnedMonster pm, byte level, double now, Func<int, int, string, Task>? spawnPackAt)
    {
        var area = player.Area;
        var instance = player.Instance;
        byte[]? hidePacket = null;
        lock (state)
        {
            pod.Popped = true;
            pod.RemoveAt = now + PodRemoveDelaySeconds;
        }
        using (ProjectileMutation(player, advance: false))
        {
            pm.Dead = true;
            pm.Life = 0;
            pm.NoRewards = true;
            pm.ActionGeneration++;
            MonsterStateMachine.TrySet(player, pod.Id, pm, "visible", 0, out hidePacket);
        }

        if (pod.NovaSkillId is ushort novaSkill)
            await SendWorldRecord(player, pod.Id,
                InstanceProtocol.ActionStarted(pod.Id, pod.X, pod.Y, pod.X, pod.Y, novaSkill, pm.NextSequence(), player.MonsterOrderFlags),
                $"0x01ab Delirium pod 0x{pod.Id:x} AfflictionMinionSpawnNova");

        if (hidePacket is not null)
            await SendWorldRecord(player, pod.Id, hidePacket, null);

        // A runner that is leaving or gone cannot spawn the pack or cores.
        if (!Here(player, area, instance)) return;

        if (pod.IsPack)
        {
            if (spawnPackAt is not null) await spawnPackAt(pod.X, pod.Y, pod.Path);
            return;
        }

        int spawnCount;
        lock (state)
            spawnCount = Math.Min(pod.CoreCount, Math.Max(0, MaxActiveVolatiles - state.Volatiles.Cores.Count));
        for (int i = 0; i < spawnCount; i++)
        {
            if (!Here(player, area, instance)) return;
            int ox = spawnCount == 1 ? 0 : (i == 0 ? -2 : 2);
            (int X, int Y) raw = (pod.X + ox, pod.Y);
            var spot = player.Layout.WalkableFor(raw.X, raw.Y, 0) ? raw : player.Layout.Near(raw);
            if (!player.Layout.WalkableFor(spot.X, spot.Y, 0)) spot = (pod.X, pod.Y);
            await SpawnVolatileCoreAt(player, state, spot.X, spot.Y, level, now);
        }
    }

    static async Task DetonateCore(Player player, DeliriumMirrorEncounter.MirrorState state, CoreEntry core,
        SpawnedMonster cm, (int X, int Y) at, double now)
    {
        cm.Life = 0;
        cm.Dead = true;
        cm.NoRewards = true;
        cm.Aggro = false;
        cm.ActionGeneration++;
        cm.Walk.Teleport(at.X, at.Y, now);
        using (ProjectileMutation(player, advance: false)) MonsterSoulEaterDeathLocked(player.Area, core.Id, cm, now);

        // The runner can leave during either await: the blast and the cleanup belong to where the core stood.
        var area = player.Area;
        var instance = player.Instance;

        try
        {
            // Built before any await: the runner may be somewhere else afterwards.
            (MonsterAttack Attack, double Radius)? blast = cm.Variety is { } variety
                ? BuildVolatileAttack(player, variety, cm.Level) : null;

            // The announcement is its own: a failure here must not skip the blast on every member.
            try
            {
                await SendWorldRecords(player, core.Id,
                    () => [
                        InstanceProtocol.ActionEnded(core.Id),
                        InstanceEntities.StatsUpdate(core.Id, [(Stat.HideMiniLifeBar, 1)]),
                        InstanceProtocol.LifeUpdate(core.Id, 0),
                    ],
                    $"0x01b1 AfflictionVolatile 0x{core.Id:x} detonates");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[delirium] volatile 0x{core.Id:x} detonation announcement failed: "
                    + ServerLog.Describe(ex));
            }

            // Only the fuse and movement clocks cross a reload. The blast stays with the area the core stood in.
            if (blast is { } b)
            {
                var members = InGame.Keys.Where(c => c.HasClient
                    && ReferenceEquals(c.Area, area) && ReferenceEquals(c.Instance, instance)
                    && Current(c) && c.PlayerLife > 0 && !InGracePeriod(c)).ToArray();
                foreach (var member in members)
                {
                    try
                    {
                        await MonsterDetachedAreaHit(member, core.Id, cm, b.Attack, at, b.Radius, cm.NextSequence(),
                            () => CurrentGameWork && ReferenceEquals(member.Area, area)
                                && ReferenceEquals(member.Instance, instance)
                                && !member.Closed && !member.LeavingArea);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Console.WriteLine($"[delirium] volatile 0x{core.Id:x} blast on "
                            + $"{Program.CharacterName(member)} failed: {ServerLog.Describe(ex)}");
                    }
                }
            }
        }
        finally
        {
            try
            {
                // The server's records go whether or not the runner stayed; the clients need one player who did.
                if (area.Monsters.TryGetValue(core.Id, out var held) && ReferenceEquals(held, cm))
                {
                    if (Here(player, area, instance)) RemoveEntity(player, core.Id);
                    else
                    {
                        area.Monsters.Remove(core.Id, out _);
                        instance.World.MonsterOrigins.TryRemove(core.Id, out _);
                    }
                }
                // Booked on a player still in the area: the delay runs on the clock of the area that player is in.
                var booker = Here(player, area, instance) ? player
                    : InGame.Keys.FirstOrDefault(c => c.HasClient && Here(c, area, instance));
                if (booker is not null)
                    StagedAttack.After(booker, 0.75, async () =>
                    {
                        var viewer = Here(booker, area, instance) ? booker
                            : InGame.Keys.FirstOrDefault(c => c.HasClient && Here(c, area, instance));
                        if (viewer is null) return;
                        try
                        {
                            await SendWorldRemoval(viewer, core.Id,
                                $"0x02bd AfflictionVolatile 0x{core.Id:x} removed after detonation",
                                still: () => CurrentGameWork && Here(viewer, area, instance));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            Console.WriteLine($"[delirium] volatile 0x{core.Id:x} removal send failed: "
                                + ServerLog.Describe(ex));
                        }
                    });
            }
            finally
            {
                lock (state) state.Volatiles.Cores.Remove(core);
            }
        }
    }

    /// <summary>Removes all remaining pods, ambient doodads, and volatile cores when the Delirium Mirror encounter ends.</summary>
    public static async Task Clear(Player player, DeliriumMirrorEncounter.MirrorState state)
    {
        uint[] ids;
        lock (state)
        {
            ids = [.. state.Volatiles.Pods.Select(p => p.Id), .. state.Volatiles.Vanishes.Select(v => v.Id), .. state.Volatiles.Cores.Select(c => c.Id), .. state.Volatiles.AmbientIds];
            state.Volatiles.Pods.Clear();
            state.Volatiles.Vanishes.Clear();
            state.Volatiles.Cores.Clear();
            state.Volatiles.AmbientIds.Clear();
        }
        // The server records go from the area captured at entry whether or not the runner stayed; the removal
        // packets go to a player still in that area and instance, picked per id the way DetonateCore's cleanup
        // picks its viewer. Nobody there: nothing is sent.
        var area = player.Area;
        var instance = player.Instance;
        foreach (uint id in ids)
        {
            if (!Here(player, area, instance))
            {
                if (area.Monsters.Remove(id, out var monster))
                {
                    monster.Dead = true;
                    monster.Life = 0;
                    monster.NoRewards = true;
                    monster.ActionGeneration++;
                }
                instance.World.MonsterOrigins.TryRemove(id, out _);
                var viewer = InGame.Keys.FirstOrDefault(c => c.HasClient && Here(c, area, instance));
                if (viewer is not null)
                {
                    try
                    {
                        await SendWorldRemoval(viewer, id, $"0x02bd Delirium volatile/pod 0x{id:x} cleared",
                            still: () => CurrentGameWork && Here(viewer, area, instance));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Console.WriteLine($"[delirium] volatile/pod 0x{id:x} cleared removal send failed: "
                            + ServerLog.Describe(ex));
                    }
                }
                continue;
            }
            RemoveEntity(player, id);
            await SendWorldRemoval(player, id, $"0x02bd Delirium volatile/pod 0x{id:x} cleared");
        }
    }

    static void RemoveEntity(Player player, uint id)
    {
        using (ProjectileMutation(player, advance: false))
        {
            if (player.Area.Monsters.Remove(id, out var monster))
            {
                monster.Dead = true;
                monster.Life = 0;
                monster.NoRewards = true;
                monster.ActionGeneration++;
            }
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        }
    }
}
