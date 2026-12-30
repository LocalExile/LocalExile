using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

/// <summary>Shaper/Elder fragment flags, influenced packs and the standalone Interference companion.</summary>
public static class MapInfluence
{
    public const string Shaper = "Influence.Shaper", Elder = "Influence.Elder";
    public const string ElevatedVoidstoneQuadrant = "Atlas.VoidstoneQuadrant";
    public const string CeremonialVoidstoneRewards = "Atlas.CeremonialVoidstone";
    public const string OriginatorVoidstoneRewards = "Atlas.OriginatorVoidstone";
    public const int LqfNeglectDefeated = 704;
    public const int LqfFearDefeated = 1488;
    public const int LqfDreadDefeated = 703;

    internal static bool CanDropMemoryMaps(Player player)
    {
        if (Game.MapRunOf(player) is not { Atlas: true, Area.UsesAtlas: true }) return false;
        var flags = player.Character.LeagueQuestFlags;
        return flags.Contains(LqfNeglectDefeated) && flags.Contains(LqfFearDefeated) && flags.Contains(LqfDreadDefeated);
    }

    /// <summary>The map-base roll for a dropped map: applies Originator influence only after the three Incarnations
    /// have been defeated in an Atlas map, so every map-drop path shares the same gate.</summary>
    public static ItemDrops.MapBaseRoll? MapRollFor(Player player) =>
        CanDropMemoryMaps(player) ? Game.RollMapInfluence : null;

    // Density is server calibration; the client describes packs and sizes, but does not publish a total.
    const int BasePacks = 10;
    const string ShaperTimeStopEnvKey = "shaper.timestop";
    const string ShaperTimeStopDone = "Shaper.BossTimeStopDone";
    const string ShaperTimeStopGenKey = "Shaper.BossTimeStopGen";
    const string ShaperApparitionId = "Metadata/Monsters/Undying/CityStalkerFemaleShaperQuest2";
    const string ShaperAnomalyDaemonId = "Metadata/Monsters/Daemon/ShaperQuestDaemonSummonAnomaly_";
    const string ShaperNpcId = "Metadata/NPC/Shaper";
    const ushort DefaultShaperNpcRow = 181;
    const uint ShaperTimeStopVoiceDelayMs = 1000;
    static readonly string[] ShaperTimeStopVoiceIds =
    [
        "ShaperIntroGenericRandom",
        "ShaperIntroGeneric2",
        "ShaperIntroGeneric3",
        "ShaperIntroGeneric4",
        "ShaperIntroGeneric5",
        "ShaperIntroGeneric6",
    ];
    const ushort DefaultTimeStopEnvRow = 0x0496;
    const double ShaperTimeStopDuration = 5.083;
    const float ShaperTimeStopFade = 0.05f;
    const int ShaperBossEngageRadiusSq = 55 * 55;

    sealed class ShaperBossState
    {
        public readonly object Gate = new();
        public int Stage; // 0 = waiting, 1 = freezing, 2 = done
        public WeakReference<GameArea>? Area;
        public uint BossId;
        public int BossX, BossY;
        public byte BossLevel;
        public double FreezeEndsAt;
        public bool PrevDamageImmune;
        public long EnvGeneration;
    }

    static readonly RuleTable<InstanceState, ShaperBossState> BossStates = new();
    static readonly ConditionalWeakTable<InstanceState, ShaperBossState> ActiveFreezes = new();
    static readonly object FreezeLifecycleGate = new();
    static ushort TimeStopEnvRow = DefaultTimeStopEnvRow;
    static ushort ShaperNpcRow = DefaultShaperNpcRow;
    static ushort[] ShaperTimeStopVoiceRows = [];
    static volatile bool unloading;
    static IReadOnlyDictionary<int, string[]> FragmentFlags = FrozenDictionary<int, string[]>.Empty;
    static IReadOnlyDictionary<uint, IReadOnlyList<PackCatalog.Pack>> Pools = FrozenDictionary<uint, IReadOnlyList<PackCatalog.Pack>>.Empty;
    static IReadOnlyDictionary<int, IReadOnlyList<PackCatalog.Pack>> ConquerorPools = FrozenDictionary<int, IReadOnlyList<PackCatalog.Pack>>.Empty;
    static readonly (int Citadel, string[] PackIds)[] ConquerorPackDefs =
    [
        (1, ["atlasexileinfluence-crusader1", "atlasexileinfluence-crusader2", "atlasexileinfluence-crusader3", "atlasexileinfluence-crusader4"]),
        (2, ["atlasexileinfluence-eyrie1", "atlasexileinfluence-eyrie2", "atlasexileinfluence-eyrie3", "atlasexileinfluence-eyrie4", "atlasexileinfluence-eyrie5"]),
        (3, ["atlasexileinfluence-basilisk1", "atlasexileinfluence-basilisk2", "atlasexileinfluence-basilisk3", "atlasexileinfluence-basilisk4", "atlasexileinfluence-basilisk5"]),
        (4, ["atlasexileinfluence-adjudicator1", "atlasexileinfluence-adjudicator2", "atlasexileinfluence-adjudicator3"]),
    ];
    static IReadOnlyDictionary<string, (ItemInfluence Influence, int Quantity)> Loot = FrozenDictionary<string, (ItemInfluence, int)>.Empty;
    static IReadOnlyDictionary<string, HashSet<int>> AreaBosses = FrozenDictionary<string, HashSet<int>>.Empty;
    static IReadOnlyDictionary<int, int> PackInfluences = FrozenDictionary<int, int>.Empty;
    static IReadOnlyDictionary<int, MonsterModEffects> DropEffects = FrozenDictionary<int, MonsterModEffects>.Empty;
    static ItemMod? OriginatorPackMod;
    static MonsterModEffects OriginatorPackEffects = MonsterModEffects.None;
    public static IReadOnlyList<MonsterCatalog.Variety> Companions { get; private set; } = [];

    public static void LoadGameData()
    {
        FragmentFlags = ClientTables.Table("MapFragmentMods").Where(r => r.IntOrNull("BaseItemTypesKey") is not null)
            .ToFrozenDictionary(r => r.Int("BaseItemTypesKey"), r => new[] { r.BoolOrNull("__col5") == true ? Shaper : "", r.BoolOrNull("__col6") == true ? Elder : "" }.Where(s => s.Length > 0).ToArray());
        var packs = ClientTables.Table("MonsterPacks");
        Pools = new[] { Stat.MapShaperInfluenceAdditionalPacksOfSpaceMonsters, Stat.MapElderInfluenceAdditionalPacksOfElderMonsters }
            .ToFrozenDictionary(s => s, s => (IReadOnlyList<PackCatalog.Pack>)[.. ClientTables.Table("AdditionalMonsterPacksFromStats")
                .Where(r => r.IntOrNull("StatsKey") == (int)s - 1 && r.IntOrNull("AdditionalMonsterPacksStatMode") == 0)
                .SelectMany(r => r.Ints("MonsterPacksKeys")).Distinct().Select(k => Game.Packs.Find(packs[k].Text("Id") ?? ""))
                .OfType<PackCatalog.Pack>()]);
        ConquerorPools = ConquerorPackDefs.ToFrozenDictionary(
            d => d.Citadel,
            d => (IReadOnlyList<PackCatalog.Pack>)[.. d.PackIds.Select(id => Game.Packs.Find(id)).OfType<PackCatalog.Pack>().Where(p => p.Entries.Count > 0)]);
        PackInfluences = Pools.SelectMany(p => p.Value.SelectMany(pack => pack.Entries.Select(e => e.Variety).Concat(pack.BossVarieties))
            .Select(row => (Row: row, Influence: p.Key == Stat.MapShaperInfluenceAdditionalPacksOfSpaceMonsters ? 1 : 2)))
            .DistinctBy(p => p.Row).ToFrozenDictionary(p => p.Row, p => p.Influence);
        DropEffects = new[] { (1, "MonsterDroppedItemsInfluenceShaper"), (2, "MonsterDroppedItemsInfluenceElder") }
            .ToFrozenDictionary(p => p.Item1, p => new MonsterModEffects(Program.Items.Mods.All.Single(m => m.Id == p.Item2).Stats.ToDictionary(s => s.Id, s => s.Min)));
        if (Program.Items.Mods.ById("MonsterZanaInfluenced") is { } originator)
        {
            OriginatorPackMod = new(ModSection.Implicit, originator.Hash, originator.Stats.Select(s => s.Min).ToArray());
            OriginatorPackEffects = new(originator.Stats.ToDictionary(s => s.Id, s => s.Min));
        }
        Loot = ClientTables.Table("MonsterVarieties").Select(r =>
        {
            var stats = new Dictionary<uint, int>();
            foreach (int key in r.Ints("ModsKeys").Concat(r.Ints("Special_ModsKeys")))
                foreach (var s in Program.Items.Mods.Row(key)?.Stats ?? []) stats[s.Id] = stats.GetValueOrDefault(s.Id) + s.Min;
            var influence = stats.GetValueOrDefault(Stat.DroppedItemsHaveInfluenceType) switch { 1 => ItemInfluence.Shaper, 2 => ItemInfluence.Elder, _ => ItemInfluence.None };
            return (Id: r.Text("Id") ?? "", Influence: influence, Quantity: stats.GetValueOrDefault(Stat.MonsterDroppedItemQuantityPlusPctFinalForInfluencedMonster));
        }).Where(v => v.Influence != ItemInfluence.None).ToFrozenDictionary(v => v.Id, v => (v.Influence, v.Quantity));
        AreaBosses = ClientTables.Table("WorldAreas").ToFrozenDictionary(r => r.Text("Id") ?? "", r => r.Ints("Bosses_MonsterVarietiesKeys").ToHashSet());
        Companions = [.. Game.Monsters.All.Where(v => v.Supported && v.Id.EndsWith("StandaloneScarab", StringComparison.Ordinal)).OrderBy(v => v.Id, StringComparer.Ordinal)];
        TimeStopEnvRow = (ushort)(ClientTables.TableOrNull("Environments")
            ?.First("Id", "TimeStop")?.Index ?? DefaultTimeStopEnvRow);
        ShaperNpcRow = ClientTables.TableOrNull("NPCs")?.First("Id", ShaperNpcId)?.Index is int npcRow
            and >= 0 and <= ushort.MaxValue ? (ushort)npcRow : DefaultShaperNpcRow;
        if (ClientTables.TableOrNull("NPCTextAudio") is { } audioTable)
        {
            var voiceRows = new List<ushort>(ShaperTimeStopVoiceIds.Length);
            foreach (string id in ShaperTimeStopVoiceIds)
                if (audioTable.First("Id", id)?.Index is int row and >= 0 and <= ushort.MaxValue)
                    voiceRows.Add((ushort)row);
            ShaperTimeStopVoiceRows = [.. voiceRows];
        }
        else
            ShaperTimeStopVoiceRows = [];
        unloading = false;
    }

    static bool IsShaperInfluenced(MapMods? mods) =>
        mods is not null && (mods.ContentFlags.Contains(Shaper)
            || mods.Get(Stat.MapShaperInfluenceAdditionalPacksOfSpaceMonsters) > 0);

    static long NextTimeStopGeneration(InstanceState instance)
    {
        string updated = instance.ContentState.AddOrUpdate(ShaperTimeStopGenKey,
            static _ => "1",
            static (_, current) =>
            {
                long parsed = long.TryParse(current, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out long v) ? v : 0;
                return (parsed + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            });
        return long.TryParse(updated, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out long result) ? result : 1;
    }

    static long CurrentTimeStopGeneration(InstanceState instance) =>
        instance.ContentState.TryGetValue(ShaperTimeStopGenKey, out var raw)
        && long.TryParse(raw, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out long v)
            ? v : 0;

    public static IDisposable CleanupOnUnload() => new ShaperUnloadCleanup();

    sealed class ShaperUnloadCleanup : IDisposable
    {
        public void Dispose()
        {
            KeyValuePair<InstanceState, ShaperBossState>[] snapshot;
            lock (FreezeLifecycleGate)
            {
                unloading = true;
                snapshot = [.. ActiveFreezes];
                ActiveFreezes.Clear();
            }
            foreach (var (instance, state) in snapshot)
            {
                bool restored = false;
                GameArea? area = null;
                uint bossId = 0;
                bool prevImmune = false;
                long expectedGen = 0;
                lock (state.Gate)
                {
                    if (state.Stage != 1) continue;
                    state.Stage = 2;
                    restored = true;
                    state.Area?.TryGetTarget(out area);
                    bossId = state.BossId;
                    prevImmune = state.PrevDamageImmune;
                    expectedGen = state.EnvGeneration;
                }
                if (restored)
                {
                    if (area is not null)
                    {
                        uint id = bossId;
                        bool immune = prevImmune;
                        void Restore(GameArea world)
                        {
                            if (world.Monsters.TryGetValue(id, out var boss))
                                boss.DamageImmune = immune;
                        }
                        if (area.Driven && !area.Owned) area.Defer(Restore);
                        else Restore(area);
                    }
                    instance.SetState(ShaperTimeStopDone);
                    var inst = instance;
                    ushort envRow = TimeStopEnvRow;
                    long gen = expectedGen;
                    Func<Task> clear = async () =>
                    {
                        try
                        {
                            if (CurrentTimeStopGeneration(inst) != gen) return;
                            await AreaEnvironments.Clear(inst, ShaperTimeStopEnvKey, -ShaperTimeStopFade,
                                "0x00df Shaper TimeStop unload clear", [envRow]);
                        }
                        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException
                            or ObjectDisposedException or OperationCanceledException)
                        { }
                        catch (Exception ex)
                        {
                            Console.WriteLine(
                                $"[map-influence] Shaper TimeStop unload clear failed: "
                                + $"{ex.GetType().Name}: {ex.Message}");
                        }
                    };
                    if (ExecutionContext.IsFlowSuppressed())
                        _ = Task.Run(clear);
                    else
                        using (ExecutionContext.SuppressFlow())
                            _ = Task.Run(clear);
                }
            }
        }
    }

    static bool IsOutputFailure(Player peer, Exception ex) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException) && Program.OutputEnded(peer));

    static Player? ActiveRunner(Player preferred, InstanceState instance, GameArea area)
    {
        if (unloading) return null;
        if (!preferred.Closed && !preferred.LeavingArea
            && ReferenceEquals(preferred.Instance, instance) && ReferenceEquals(preferred.Area, area))
            return preferred;
        foreach (var p in instance.PlayersExcept(preferred.Id))
            if (!p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area))
                return p;
        foreach (var p in Program.InGame.Keys)
            if (p.HasClient && !p.Closed && !p.LeavingArea
                && ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area))
                return p;
        return null;
    }

    /// <summary>GameEvents.AreaTick: triggers the 5.083s Shaper TimeStop freeze and spawns the apparition +
    /// anomaly daemon once per Shaper-influenced map when the player engages the area boss.</summary>
    public static Func<Player, double, Task>? BossTick(Player player) =>
        !unloading && player.Instance is { } instance && !instance.HasState(ShaperTimeStopDone)
        && IsShaperInfluenced(Game.MapModsOf(player))
        && AreaBosses.ContainsKey(player.Layout.Id)
            ? TickShaperBoss : null;

    static async Task TickShaperBoss(Player player, double now)
    {
        if (unloading || player.Instance is not { } instance || instance.HasState(ShaperTimeStopDone)) return;
        if (!AreaBosses.TryGetValue(player.Layout.Id, out var bosses) || bosses.Count == 0) return;
        var area = player.Area;
        var state = BossStates.GetOrCreateValue(instance);

        bool startFreeze = false;
        bool finishFreeze = false;
        uint bossId = 0;
        int bossX = 0, bossY = 0;
        byte bossLevel = 0;
        bool prevImmune = false;
        long envGen = 0;

        lock (state.Gate)
        {
            if (state.Stage == 0)
            {
                var pPos = player.Walk.Position(now);
                uint engagedId = 0;
                SpawnedMonster? engaged = null;
                (int X, int Y) engagedPos = default;
                foreach (var (id, m) in area.Monsters)
                {
                    if (m.Dead || !m.Hostile || m.Life == 0
                        || m.Variety is not { } v || !bosses.Contains(v.Row)) continue;
                    var mPos = m.Walk.Position(now);
                    long dx = (long)mPos.X - pPos.X, dy = (long)mPos.Y - pPos.Y;
                    if (m.Life < m.MaxLife || dx * dx + dy * dy <= ShaperBossEngageRadiusSq)
                    {
                        engagedId = id;
                        engaged = m;
                        engagedPos = mPos;
                        break;
                    }
                }
                if (engaged is null) return;
                lock (FreezeLifecycleGate)
                {
                    if (unloading) return;
                    ActiveFreezes.AddOrUpdate(instance, state);
                }
                state.Stage = 1;
                state.Area = new WeakReference<GameArea>(area);
                state.BossId = engagedId;
                state.BossX = engagedPos.X;
                state.BossY = engagedPos.Y;
                state.BossLevel = engaged.Level;
                state.FreezeEndsAt = now + ShaperTimeStopDuration;
                state.PrevDamageImmune = engaged.DamageImmune;
                state.EnvGeneration = envGen = NextTimeStopGeneration(instance);
                engaged.DamageImmune = true;
                startFreeze = true;
            }
            else if (state.Stage == 1)
            {
                bool bossAlive = area.Monsters.TryGetValue(state.BossId, out var frozen)
                    && !frozen.Dead && frozen.Life > 0;
                if (bossAlive && now < state.FreezeEndsAt) return;
                state.Stage = 2;
                bossId = state.BossId;
                bossX = state.BossX;
                bossY = state.BossY;
                bossLevel = state.BossLevel;
                prevImmune = state.PrevDamageImmune;
                envGen = state.EnvGeneration;
                finishFreeze = true;
            }
            else return;
        }

        if (startFreeze)
        {
            if (ActiveRunner(player, instance, area) is not { } startRunner) return;
            await AreaEnvironments.Set(startRunner, ShaperTimeStopEnvKey, TimeStopEnvRow, ShaperTimeStopFade,
                "0x00df Shaper TimeStop start");
            bool unloadedDuringStart;
            lock (FreezeLifecycleGate) unloadedDuringStart = unloading;
            if (unloadedDuringStart)
            {
                if (CurrentTimeStopGeneration(instance) == envGen)
                    await AreaEnvironments.Clear(instance, ShaperTimeStopEnvKey, -ShaperTimeStopFade,
                        "0x00df Shaper TimeStop unload clear", [TimeStopEnvRow]);
                return;
            }
            if (ShaperTimeStopVoiceRows.Length > 0 && ActiveRunner(startRunner, instance, area) is { } voRunner)
            {
                ushort voiceRow = ShaperTimeStopVoiceRows[Random.Shared.Next(ShaperTimeStopVoiceRows.Length)];
                foreach (var peer in CampaignBossHelpers.ActivePlayers(voRunner))
                {
                    if (unloading || peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance))
                        continue;
                    try
                    {
                        var vo = InstanceNpcs.TextAudio(0, ShaperNpcRow, voiceRow, ShaperTimeStopVoiceDelayMs);
                        await Program.Send(peer, vo,
                            $"0x01c7 Shaper TimeStop VO (NPCs {ShaperNpcRow}, NPCTextAudio {voiceRow})");
                    }
                    catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
                }
            }
            return;
        }

        if (!finishFreeze) return;
        lock (FreezeLifecycleGate) ActiveFreezes.Remove(instance);
        instance.SetState(ShaperTimeStopDone);
        if (area.Monsters.TryGetValue(bossId, out var boss))
            boss.DamageImmune = prevImmune;

        bool SameAreaFor(Player p) => !unloading && !p.Closed && !p.LeavingArea
            && ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area);

        try
        {
            byte level = bossLevel > 0 ? bossLevel : (byte)68;
            if (ActiveRunner(player, instance, area) is { } appRunner
                && Game.Monsters.Find(ShaperApparitionId) is { Supported: true } apparition)
            {
                var at = appRunner.Layout.Near((bossX + 6, bossY));
                await Game.SpawnMonster(appRunner, apparition, level, MonsterRarity.Unique, at.X, at.Y,
                    placement: Game.MonsterPlacement.Established, log: false,
                    ownedCurrent: () => SameAreaFor(appRunner), ownedAdmission: () => SameAreaFor(appRunner));
            }
            if (ActiveRunner(player, instance, area) is { } anomRunner
                && Game.Monsters.Find(ShaperAnomalyDaemonId) is { Supported: true } anomaly)
            {
                var at = anomRunner.Layout.Near((bossX, bossY));
                await Game.SpawnMonster(anomRunner, anomaly, level, MonsterRarity.Normal, at.X, at.Y,
                    placement: Game.MonsterPlacement.Established, log: false,
                    ownedCurrent: () => SameAreaFor(anomRunner), ownedAdmission: () => SameAreaFor(anomRunner));
            }
        }
        finally
        {
            if (CurrentTimeStopGeneration(instance) == envGen)
                await AreaEnvironments.Clear(instance, ShaperTimeStopEnvKey, -ShaperTimeStopFade,
                    "0x00df Shaper TimeStop end", [TimeStopEnvRow]);
        }
    }

    public static void Opening(MapOpening request)
    {
        if (request.Campaign || request.Opening is not { } opening) return;
        bool influenceDataReady = Pools.Count == 2 && Pools.Values.All(p => p.Count > 0) && Companions.Count == 16;
        var flags = influenceDataReady
            ? request.Slots.Where(s => !s.IsMap).SelectMany(s => FragmentFlags.GetValueOrDefault(s.BaseRow) ?? []).ToList()
            : new List<string>();
        var mods = opening.Mods;
        if (opening.Area.UsesAtlas && Game.MapDevices?.Atlas?.ByHash16(opening.Area.Hash16) is { Region: >= 0 } layout)
        {
            int stones = Game.SocketedVoidstoneMask(request.Player);
            if ((stones & 1) != 0) flags.Add(CeremonialVoidstoneRewards);
            if ((stones & (1 << 2)) != 0)
            {
                const uint altarBonus = Stat.MapPrimordialAlterExtraUpsideOfOtherTypeAndDownsideOfSameTypeChance;
                mods = mods.WithFragmentStat(altarBonus, mods.Fragments.GetValueOrDefault(altarBonus) + 25);
            }
            if ((stones & (1 << 3)) != 0) flags.Add(OriginatorVoidstoneRewards);
            for (int slot = 0; slot < 4; slot++)
                if ((stones & (1 << slot)) != 0 && AtlasCatalog.VoidstoneRegion(slot) == layout.Region)
                    flags.Add(ElevatedVoidstoneQuadrant);
            bool inherentInfluence = opening.Mods.ContentFlags.Contains(Shaper) || opening.Mods.ContentFlags.Contains(Elder)
                || opening.Mods.Get(Stat.MapShaperInfluenceAdditionalPacksOfSpaceMonsters) > 0
                || opening.Mods.Get(Stat.MapElderInfluenceAdditionalPacksOfElderMonsters) > 0;
            if (influenceDataReady && (stones & (1 << 1)) != 0 && !inherentInfluence && !flags.Contains(Shaper) && !flags.Contains(Elder))
            {
                var random = Game.AreaRng(request.Player);
                if (random.Next(4) == 0) flags.Add(random.Next(2) == 0 ? Shaper : Elder);
            }
        }
        if (flags.Count > 0) mods = mods.WithContentFlags(flags);
        if (!ReferenceEquals(mods, opening.Mods)) request.Opening = opening with { Mods = mods };
        if (influenceDataReady) request.HandledContent.UnionWith(["ShaperPacks", "ElderPacks", "InfluencedPacks"]);
    }

    public static IReadOnlyList<AreaPopulation.AdditionalPacks> Requests(MapMods? mods)
    {
        if (mods is null) return [];
        var result = new List<AreaPopulation.AdditionalPacks>();
        void Add(string flag, uint countStat, uint sizeStat)
        {
            int count = Math.Max(0, mods.Get(countStat)) + (mods.ContentFlags.Contains(flag) ? BasePacks : 0);
            if (count <= 0 || !Pools.TryGetValue(countStat, out var pool)) return;
            int size = mods.Get(sizeStat);
            if (size == 0) size = mods.Get(Stat.MapInfluencePackSizePlusPct);
            result.Add(new(flag, pool, count, mods.PackSizeFactor * Math.Max(0, 1 + size / 100d)));
        }
        Add(Shaper, Stat.MapShaperInfluenceAdditionalPacksOfSpaceMonsters, Stat.MapShaperInfluencePackSizePlusPct);
        Add(Elder, Stat.MapElderInfluenceAdditionalPacksOfElderMonsters, Stat.MapElderInfluencePackSizePlusPct);
        if (mods.Get(Stat.MapContainsCitadel) is int citadel and >= 1 and <= 4
            && ConquerorPools.TryGetValue(citadel, out var conqPool) && conqPool.Count > 0)
        {
            int size = mods.Get(Stat.MapConquerorInfluencePackSizePlusPct);
            if (size == 0) size = mods.Get(Stat.MapInfluencePackSizePlusPct);
            result.Add(new($"Influence.Conqueror{citadel}", conqPool, BasePacks, mods.PackSizeFactor * Math.Max(0, 1 + size / 100d)));
        }
        return result;
    }

    public static IReadOnlyList<AreaPopulation.Spawn> Accompany(Player player, AreaLayout layout, IReadOnlyList<AreaPopulation.Spawn> spawns)
    {
        if (Game.MapModsOf(player)?.Get(Stat.MapBossSpawnStandaloneGuardian) is not > 0 || Companions.Count == 0
            || !AreaBosses.TryGetValue(layout.Id, out var bosses)) return [];
        var random = new Random(unchecked((int)player.Seed ^ 0x494e464c));
        var targets = spawns.Where(s => bosses.Contains(s.Variety)).ToArray();
        if (targets.Length == 0) return [];
        var target = targets[random.Next(targets.Length)];
        var companion = Companions[random.Next(Companions.Count)];
        var pack = new PackCatalog.Pack(-1, "Scarab/Interference", 1, 1, 0, 0, [], [(companion.Row, 1)], new Dictionary<int, int>());
        return AreaPopulation.AtPacks([(pack, target.X + 8, target.Y, MonsterRarity.Unique)],
            (x, y) => layout.WalkableFor(x, y, Math.Clamp(companion.ObjectSize - 1, 0, 4)) && !layout.InFeatureArea(x, y),
            row => row == companion.Row, random.Next(), occupied: spawns.Select(s => (s.X, s.Y)));
    }

    public static MonsterModSet MonsterMods(MonsterCatalog.Variety variety, MonsterModSet mods, MapMods? map)
    {
        if (mods.Effects[Stat.DroppedItemsHaveInfluenceType] != 0 || map is null || !PackInfluences.TryGetValue(variety.Row, out int influence)) return mods;
        string flag = influence == 1 ? Shaper : Elder;
        uint count = influence == 1 ? Stat.MapShaperInfluenceAdditionalPacksOfSpaceMonsters : Stat.MapElderInfluenceAdditionalPacksOfElderMonsters;
        return map.ContentFlags.Contains(flag) || map.Get(count) > 0 ? mods with { Effects = mods.Effects.Plus(DropEffects[influence]) } : mods;
    }

    public static MonsterModSet OriginatorMonsterMods(Player player, MonsterModSet mods, MapMods? map, int packId)
    {
        if (OriginatorPackMod is not { } marker || map is null || packId <= 0
            || map.Get(Stat.MapZanaInfluence) <= 0 || map.Get(Stat.DropZanaInfluencePetalsOnDeath) <= 0
            || Game.MapRunOf(player) is not { Atlas: true, Area.UsesAtlas: true }
            || mods.Effects[Stat.DropZanaInfluencePetalsOnDeath] > 0) return mods;
        // shortcut: one pack in five until an original map establishes the encounter density.
        if ((player.Seed + (ulong)packId) % 5 != 0) return mods;
        return mods with { Mods = [.. mods.Mods, marker], Effects = mods.Effects.Plus(OriginatorPackEffects) };
    }

    public static void Drops(DropRoll roll)
    {
        var mods = Game.MapModsOf(roll.Player);
        bool species = Loot.TryGetValue(roll.Monster.VarietyId, out var source);
        if (roll.Monster.ObjectId != 0 && roll.Player.Area.Monsters.TryGetValue(roll.Monster.ObjectId, out var monster))
        {
            var effects = monster.Effects;
            var influence = effects[Stat.DroppedItemsHaveInfluenceType] switch { 1 => ItemInfluence.Shaper, 2 => ItemInfluence.Elder, _ => ItemInfluence.None };
            if (influence != ItemInfluence.None) { source = (influence, effects[Stat.MonsterDroppedItemQuantityPlusPctFinalForInfluencedMonster]); species = true; }
        }
        int shaper = Math.Max(0, mods?.Get(Stat.MapShaperRareChancePlusPct) ?? 0), elder = Math.Max(0, mods?.Get(Stat.MapElderRareChancePlusPct) ?? 0);
        if (!species && shaper == 0 && elder == 0) return;
        if (species) roll.Quantity *= Math.Max(0, 1 + source.Quantity / 100d);
        roll.Changes.Add((drop, rng) =>
        {
            if (!drop.Type.CanBeMirrored || drop.Item.Rarity == ItemRarity.Unique || drop.Item.FracturedCount > 0 || drop.Item.Synthesised
                || drop.Item.Corrupted || drop.Item.Mirrored) return [drop];
            Item Roll(ItemInfluence influence)
            {
                var (sockets, links) = Program.Items.DropSockets(drop.Type, drop.Item.ItemLevel, rng);
                return InfluencedItems.WithInfluencedAffix(Program.Rolls, drop.Type, Program.Rolls.Roll(
                    ItemCatalog.Create(drop.Type, sockets, links, random: rng) with
                    {
                        ItemLevel = drop.Item.ItemLevel, Influences = influence, Identified = drop.Item.Identified,
                    }, drop.Item.Rarity, rng), rng);
            }
            var item = species ? InfluencedItems.WithInfluencedAffix(Program.Rolls, drop.Type,
                Program.Rolls.Roll(drop.Item with { Influences = source.Influence }, drop.Item.Rarity, rng), rng) : drop.Item;
            var result = new List<ItemDrops.Drop> { drop with { Item = item } };
            int more = item.Rarity != ItemRarity.Rare ? 0 : item.Influences.HasFlag(ItemInfluence.Shaper) ? shaper : item.Influences.HasFlag(ItemInfluence.Elder) ? elder : 0;
            int extra = more / 100 + (rng.Next(100) < more % 100 ? 1 : 0);
            for (int i = 0; i < extra; i++) result.Add(drop with { Item = Roll(item.Influences) });
            return result;
        });
    }
}
