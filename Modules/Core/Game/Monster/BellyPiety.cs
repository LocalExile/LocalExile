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
        public bool Initialized, SawPiety, PietyIntro, Cleaned;
    }

    static readonly RuleTable<InstanceState, State> States = new();

    sealed class SubAreaState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly HashSet<uint> Woken = [];
        public uint TasterId;
        public bool Done;
    }
    static readonly RuleTable<InstanceState, SubAreaState> SubAreaStates = new();

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || player.Instance is not { } instance
            || !CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        var state = States.GetOrCreateValue(instance);
        await state.Gate.WaitAsync();
        try
        {
            if (!state.Initialized)
            {
                state.Initialized = true;
                foreach (var (id, m) in player.Area.Monsters)
                {
                    if (m.Variety?.Id == EyeSpawner && Alive(m))
                    {
                        state.Hatcheries.Add(id);
                        m.Aggro = true;
                        m.EntranceGrace = false;
                        await SetMonsterTransition(player, id, m, 2, "[Belly] EyeSpawnerEmergePiety wakes");
                    }
                    else if (m.Variety?.Id == PietyBeast && Alive(m))
                    {
                        state.SawPiety = true;
                        state.PietyIntro = true;
                        await SetMonsterTransition(player, id, m, 2, "[Belly] PietyBeastBoss intro (PietyCorruptIntro1)");
                    }
                }
            }
            else
            {
                bool pietyAlive = false;
                foreach (var (id, m) in player.Area.Monsters)
                    if (m.Variety?.Id == PietyBeast && Alive(m))
                    {
                        pietyAlive = true;
                        state.SawPiety = true;
                        if (!state.PietyIntro)
                        {
                            state.PietyIntro = true;
                            await SetMonsterTransition(player, id, m, 2, "[Belly] PietyBeastBoss intro (PietyCorruptIntro1)");
                        }
                        break;
                    }
                foreach (var (id, m) in player.Area.Monsters)
                    if (m.Variety?.Id == EyeSpawner && Alive(m) && state.Hatcheries.Add(id))
                    {
                        m.Aggro = true;
                        m.EntranceGrace = false;
                        await SetMonsterTransition(player, id, m, 2, "[Belly] EyeSpawnerEmergePiety wakes");
                    }
                if (state.SawPiety && !pietyAlive && !state.Cleaned)
                {
                    state.Cleaned = true;
                    List<uint> remaining = [];
                    foreach (uint id in state.Hatcheries)
                        if (player.Area.Monsters.TryGetValue(id, out var m) && Alive(m)) remaining.Add(id);
                    if (remaining.Count > 0)
                    {
                        await RetireMonsters(player, remaining);
                        Console.WriteLine($"[gateway] Piety defeated: removed {remaining.Count} remaining EyeSpawnerEmergePiety hatcheries");
                    }
                    state.Hatcheries.Clear();
                }
            }
        }
        finally { state.Gate.Release(); }
    }


    /// <summary>Belly Level 1 (1_4_6_1) optional BeastHeartSubArea: on approach transition 1→2 and spawn TasterBeastHeart;
    /// when the Taster dies set BeastHeartSubAreaSlain (3.6.3 P2).</summary>
    public static async Task TickBelly1(Player player)
    {
        if (player.Layout.Id != Belly1 || player.Instance is not { } instance
            || !CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent)
            return;
        var state = SubAreaStates.GetOrCreateValue(instance);
        await state.Gate.WaitAsync();
        try
        {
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
                    if (Environment.GetEnvironmentVariable("CAMPAIGN_TRACE") == "1")
                        Console.WriteLine($"[gateway] BeastHeartSubArea 0x{id:x} woke; TasterBeastHeart 0x{tasterId:x} spawned at ({spot.X}, {spot.Y})");
                }
                state.Woken.Add(id);
                await SetMonsterTransition(player, id, m, 2, "[Belly1] BeastHeartSubArea wakes");
            }
            if (state.TasterId != 0 && !state.Done
                && player.Area.Monsters.TryGetValue(state.TasterId, out var taster) && !Alive(taster))
            {
                state.Done = true;
                if (!ClientHasQuestFlag(player, "BeastHeartSubAreaSlain"))
                    await SetQuestFlags(player, ["BeastHeartSubAreaSlain"]);
                foreach (var id in state.Woken)
                    if (player.Area.Monsters.TryGetValue(id, out var sub) && Alive(sub))
                        await SetMonsterTransition(player, id, sub, 3, "[Belly1] BeastHeartSubArea clears");
                Console.WriteLine("[gateway] BeastHeartSubArea: TasterBeastHeart defeated; BeastHeartSubAreaSlain set");
            }
        }
        finally { state.Gate.Release(); }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            States.Clear();
            SubAreaStates.Clear();
        }
    }
}
