using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Act 4 Belly of the Beast Level 2 (1_4_6_2) Piety encounter bits (3.6.3): PietyBeastBoss starts in Transitionable 1
/// and steps to 2 for PietyCorruptIntro1; the room's pre-placed EyeSpawnerEmergePiety hatcheries wake (1 → 2) and are
/// retired when Piety falls.
/// </summary>
public static class BellyPiety
{
    public const string Area = "1_4_6_2";
    public const string Belly1 = "1_4_6_1";
    const string PietyBeast = "Metadata/Monsters/Axis/PietyBeastBoss";
    const string EyeSpawner = "Metadata/Monsters/EyeSpawner/EyeSpawnerEmergePiety";
    const string SubArea = "Metadata/Monsters/Malachai/BeastHeartSubArea";
    const string TasterHeart = "Metadata/Monsters/Taster/TasterBeastHeart";

    sealed class State
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<uint> Hatcheries = [];
        public SpawnedMonster? Piety;
        public uint PietyId;
        public bool PietyIntro, Cleaned;
    }

    static readonly RuleTable<InstanceState, State> States = new();

    sealed class SubAreaState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<uint> Woken = [];
        public GameArea? Area;
        public SpawnedMonster? Taster;
        public uint TasterId;
        public volatile bool Done;

        public void StopAndClear(InstanceState instance)
        {
            if (Area is { } area && TasterId != 0 && !Done
                && area.Monsters.TryGetValue(TasterId, out var taster) && Alive(taster))
            {
                RetireMonsters(area, instance.World, [TasterId]);
            }
            TasterId = 0;
            Taster = null;
        }
    }
    static readonly RuleTable<InstanceState, SubAreaState> SubAreaStates = new();

    static bool TraceEnabled => Environment.GetEnvironmentVariable("CAMPAIGN_TRACE") == "1";

    static bool ConfirmedDead(SpawnedMonster? monster) => monster is { Dead: true } or { Life: 0 };

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance
            || !CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        var state = States.GetOrCreateValue(instance);
        List<(uint Id, SpawnedMonster Monster)> wakeHatcheries = [];
        (uint Id, SpawnedMonster Monster)? introPiety = null;
        List<uint>? retireHatcheries = null;

        await state.Gate.WaitAsync();
        try
        {
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (m.Variety?.Id == EyeSpawner && Alive(m) && !state.Hatcheries.Contains(id))
                {
                    m.Aggro = true;
                    m.EntranceGrace = false;
                    wakeHatcheries.Add((id, m));
                }
                else if (m.Variety?.Id == PietyBeast)
                {
                    state.Piety = m;
                    state.PietyId = id;
                    if (Alive(m) && !state.PietyIntro)
                        introPiety = (id, m);
                }
            }

            if (state.Piety is not null && !state.Cleaned)
            {
                bool confirmedDead = ConfirmedDead(state.Piety);
                if (!confirmedDead && state.PietyId != 0
                    && player.Area.Monsters.TryGetValue(state.PietyId, out var current))
                {
                    state.Piety = current;
                    confirmedDead = ConfirmedDead(current);
                }
                if (confirmedDead)
                {
                    foreach (var (id, m) in player.Area.Monsters)
                        if (m.Variety?.Id == EyeSpawner && Alive(m))
                            (retireHatcheries ??= []).Add(id);
                    if (retireHatcheries is null) state.Cleaned = true;
                }
            }
        }
        finally { state.Gate.Release(); }

        foreach (var (id, m) in wakeHatcheries)
        {
            await SetMonsterTransition(player, id, m, 2, "[Belly] EyeSpawnerEmergePiety wakes");
            await state.Gate.WaitAsync();
            try { state.Hatcheries.Add(id); }
            finally { state.Gate.Release(); }
        }
        if (introPiety is { } p)
        {
            await SetMonsterTransition(player, p.Id, p.Monster, 2, "[Belly] PietyBeastBoss intro (PietyCorruptIntro1)");
            await state.Gate.WaitAsync();
            try { state.PietyIntro = true; }
            finally { state.Gate.Release(); }
        }
        if (retireHatcheries is { Count: > 0 })
        {
            await RetireMonsters(player, retireHatcheries);
            await state.Gate.WaitAsync();
            try
            {
                state.Hatcheries.ExceptWith(retireHatcheries);
                if (!player.Area.Monsters.Values.Any(m => m.Variety?.Id == EyeSpawner && Alive(m)))
                    state.Cleaned = true;
            }
            finally { state.Gate.Release(); }
            if (TraceEnabled)
                Console.WriteLine($"[gateway] Piety defeated: removed {retireHatcheries.Count} remaining EyeSpawnerEmergePiety hatcheries");
        }
    }


    /// <summary>Belly Level 1 (1_4_6_1) optional BeastHeartSubArea: on approach transition 1→2 and spawn TasterBeastHeart;
    /// when the Taster dies set BeastHeartSubAreaSlain (3.6.3 P2).</summary>
    public static async Task TickBelly1(Player player)
    {
        if (player.Layout.Id != Belly1 || player.Instance is not { } instance
            || !CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        var state = SubAreaStates.GetOrCreateValue(instance);
        List<(uint Id, SpawnedMonster Monster)> wokenNow = [];
        List<(uint Id, SpawnedMonster Monster)> clearedNow = [];
        bool completedNow = false;

        await state.Gate.WaitAsync();
        try
        {
            state.Area = player.Area;
            // Rebind a surviving TasterBeastHeart after hot-reload instead of spawning a duplicate.
            if (state.TasterId == 0 && !state.Done)
            {
                foreach (var (tid, tm) in player.Area.Monsters)
                {
                    if (tm.Variety?.Id == TasterHeart)
                    {
                        state.TasterId = tid;
                        state.Taster = tm;
                        break;
                    }
                }
            }
            double now = AreaTime(player);
            var at = player.Walk.Position(now);
            List<(uint Id, SpawnedMonster Monster)> candidates = [];
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (m.Variety?.Id != SubArea || !Alive(m) || state.Woken.Contains(id)) continue;
                if (Distance(at, m.Walk.Position(now)) <= 30) candidates.Add((id, m));
            }
            foreach (var (id, m) in candidates)
            {
                if (state.TasterId == 0)
                {
                    var spot = WalkableNear(player, m.Walk.Position(now));
                    uint tasterId = await SpawnAdd(player, TasterHeart, m.Level, spot, id, null,
                        rarity: MonsterRarity.Unique, ownedCurrent: () => !state.Done);
                    if (tasterId == 0) break;
                    state.TasterId = tasterId;
                    if (player.Area.Monsters.TryGetValue(tasterId, out var spawnedTaster))
                        state.Taster = spawnedTaster;
                    if (TraceEnabled)
                        Console.WriteLine($"[gateway] BeastHeartSubArea 0x{id:x} woke; TasterBeastHeart 0x{tasterId:x} spawned at ({spot.X}, {spot.Y})");
                }
                state.Woken.Add(id);
                wokenNow.Add((id, m));
            }
            if (state.TasterId != 0 && !state.Done)
            {
                if (player.Area.Monsters.TryGetValue(state.TasterId, out var currentTaster))
                    state.Taster = currentTaster;
                // Keep the SpawnedMonster reference across corpse consumption/removal so a Taster killed and removed
                // before the next poll still confirms death via Dead/Life == 0, while a live reference is never treated as dead.
                if (ConfirmedDead(state.Taster))
                {
                    state.Done = true;
                    completedNow = true;
                    foreach (var id in state.Woken)
                        if (player.Area.Monsters.TryGetValue(id, out var sub) && Alive(sub))
                            clearedNow.Add((id, sub));
                }
            }
        }
        finally { state.Gate.Release(); }

        foreach (var (id, m) in wokenNow)
            await SetMonsterTransition(player, id, m, 2, "[Belly1] BeastHeartSubArea wakes");
        foreach (var (id, sub) in clearedNow)
            await SetMonsterTransition(player, id, sub, 3, "[Belly1] BeastHeartSubArea clears");
        if (completedNow)
        {
            foreach (var p in ActivePlayers(player))
                if (!ClientHasQuestFlag(p, "BeastHeartSubAreaSlain"))
                    await SetQuestFlags(p, ["BeastHeartSubAreaSlain"]);
            if (TraceEnabled)
                Console.WriteLine("[gateway] BeastHeartSubArea: TasterBeastHeart defeated; BeastHeartSubAreaSlain set");
        }
        else if (state.Done && !ClientHasQuestFlag(player, "BeastHeartSubAreaSlain"))
        {
            await SetQuestFlags(player, ["BeastHeartSubAreaSlain"]);
        }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in SubAreaStates) pair.Value.StopAndClear(pair.Key);
            States.Clear();
            SubAreaStates.Clear();
        }
    }
}
