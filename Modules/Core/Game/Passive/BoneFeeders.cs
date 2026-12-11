using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort BoneFeedersNode = 16287;
    const string BoneFeedersEffect = "SummonAbyssalConstructs";
    static readonly string[] BoneFeederVarieties =
    [
        "Metadata/Monsters/Skitterbot/AbyssCurseBot",
        "Metadata/Monsters/Skitterbot/AbyssDebuffBot",
    ];

    sealed record BoneFeeder(uint Id, SpawnedMonster Body)
    {
        public double NextOrder;
        public double NextScan;
        public double AuraUntil;
        public int Eaten;
        public (int X, int Y)? LastFeedingPosition;
        public BoneFeederHex? Hex;
        public HashSet<SpawnedMonster> Covered = [];
        public HashSet<SpawnedMonster> Seen = [];
    }

    sealed class BoneFeedersState
    {
        public readonly BoneFeeder?[] Feeders = new BoneFeeder?[BoneFeederVarieties.Length];
        public bool Spawning;
        public int AuraRadius;
        public double AuraSeconds;
    }

    static readonly RuleTable<Player, BoneFeedersState> BoneFeederStates = new();

    static bool WantsBoneFeeders(Player player) =>
        player.PlayerLife > 0 && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
        && player.Character.DescendancyNodes.Contains(BoneFeedersNode) && !InTown(player)
        && LeagueFor(player).Rules.AllowsGemEffect(BoneFeedersEffect);

    static async Task TickBoneFeeders(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !player.Connection.PlayerSent) return;
        if (!WantsBoneFeeders(player) && !BoneFeederStates.TryGetValue(player, out _)) return;
        List<uint>? removed = null;
        List<(uint Id, byte[] Packet)>? movement = null;
        var state = BoneFeederStates.GetOrCreateValue(player);
        bool summon;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
            bool want = WantsBoneFeeders(player);
            var ownerAt = player.Walk.Position(now);
            for (int slot = 0; slot < state.Feeders.Length; slot++)
            {
                if (state.Feeders[slot] is not { } feeder) continue;
                if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(feeder.Id), feeder.Body))
                {
                    EndBoneFeederAura(player, feeder);
                    state.Feeders[slot] = null;
                    continue;
                }
                if (!want || feeder.Body.Dead || feeder.Body.Life == 0)
                {
                    ForgetBoneFeeder(player, feeder);
                    state.Feeders[slot] = null;
                    (removed ??= []).Add(feeder.Id);
                    continue;
                }
                TickBoneFeederFeeding(player, state, feeder, slot, ownerAt, now);
                if (MoveBoneFeeder(player, feeder, slot, ownerAt, now) is { } packet)
                    (movement ??= []).Add((feeder.Id, packet));
            }
            summon = want && !state.Spawning && Array.IndexOf(state.Feeders, null) >= 0;
            if (summon) state.Spawning = true;
            else if (!want && !state.Spawning) BoneFeederStates.Remove(player);
        }

        if (removed is not null)
            foreach (uint id in removed)
                await SendWorldRemoval(player, id, "Bone Feeder removed");
        if (movement is not null)
            foreach (var (id, packet) in movement)
                await SendWorldRecord(player, id, packet, null);
        if (summon) await SummonBoneFeeders(player, state);
    }

    static byte[]? MoveBoneFeeder(Player player, BoneFeeder feeder, int slot, (int X, int Y) ownerAt, double now)
    {
        var here = feeder.Body.Walk.Position(now);
        if (Dist(here, ownerAt) > 110)
        {
            var (x, y) = NextToPlayer(player, 0, feeder.Id);
            feeder.Body.Walk = player.NewMonsterWalk(feeder.Id, x, y, feeder.Body.Walk.Speed, 0, false);
            feeder.LastFeedingPosition = null;
            feeder.NextOrder = now + .25;
            return InstanceProtocol.Teleport(feeder.Id, x, y, worldZ: InstanceProtocol.FollowTerrainZ);
        }
        if (now < feeder.NextOrder) return null;
        var goal = slot == 0 ? (X: ownerAt.X - 8, Y: ownerAt.Y + 6) : (X: ownerAt.X + 8, Y: ownerAt.Y - 6);
        if (!player.Layout.WalkableFor(goal.X, goal.Y, 0)) goal = ownerAt;
        if (Dist(here, goal) <= 6) return null;
        feeder.NextOrder = now + .25;
        feeder.Body.Walk.Order(goal.X, goal.Y, now);
        return InstanceProtocol.ActionStarted(feeder.Id, here.X, here.Y, goal.X, goal.Y, 0x2909, 0xffff, player.MonsterOrderFlags);
    }

    static async Task SummonBoneFeeders(Player player, BoneFeedersState state)
    {
        var rules = CombatLifetime;
        var area = player.Area;
        bool Current() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules) && ReferenceEquals(player.Area, area)
            && !player.Paused && WantsBoneFeeders(player);
        try
        {
            var grant = PassiveSkillGrants(player, player.Character.DescendancyNodes)
                .FirstOrDefault(grant => grant.EffectId == BoneFeedersEffect);
            if (grant.Node == 0) return;
            var stats = SkillsFor(player).EffectStats(grant.Effect, grant.Level);
            state.AuraRadius = stats.FirstOrDefault(stat => stat.Item1 == Stat.ActiveSkillBaseAreaOfEffectRadius).Item2;
            state.AuraSeconds = stats.FirstOrDefault(stat => stat.Item1 == Stat.BaseSkillEffectDuration).Item2 / 1000d;
            byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
            for (int slot = 0; slot < state.Feeders.Length && Current(); slot++)
            {
                int index = slot;
                if (state.Feeders[index] is not null || Monsters.Find(BoneFeederVarieties[index]) is not { Supported: true } variety)
                    continue;
                var at = NextToPlayer(player, 0);
                await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
                    friendly: true, nonBlocking: true, placement: MonsterPlacement.Established,
                    extraStats: SkitterMinionStats, ownedMaximumLife: 1, ownedCurrent: Current,
                    owned: (id, monster) =>
                    {
                        monster.NoRewards = true;
                        monster.EntranceGrace = true;
                        monster.Attack = null;
                        state.Feeders[index] = new(id, monster);
                    });
            }
        }
        finally
        {
            using (ProjectileMutation(player, advance: false)) state.Spawning = false;
        }
    }

    static void ForgetBoneFeeder(Player player, BoneFeeder feeder)
    {
        EndBoneFeederAura(player, feeder);
        if (player.Area is { } area && ReferenceEquals(area.Monsters.GetValueOrDefault(feeder.Id), feeder.Body))
        {
            area.Monsters.Remove(feeder.Id);
            player.MinionOrigins.TryRemove(feeder.Id, out _);
        }
    }

    static void ClearBoneFeeders(Player player)
    {
        if (!BoneFeederStates.TryGetValue(player, out var state)) return;
        foreach (var feeder in state.Feeders)
            if (feeder is not null)
            {
                ForgetBoneFeeder(player, feeder);
                player.RetiredCombatObjects.Add(feeder.Id);
            }
        Array.Clear(state.Feeders);
        BoneFeederStates.Remove(player);
    }
}
