using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;

public static partial class Game
{
    const int PalaceDominus = 1684, FirstChillingBond = 2673, ChillingBondVariants = 4;
    const ushort ChillingBondSlow = 223, ChillingBondBeam = 17;
    const int ChillingBondWidth = 3;
    const double ChillingBondSampleSeconds = .10;
    static readonly RuleTable<GameArea, PalaceBond> PalaceBonds = new();

    sealed class PalaceBond(InstanceWorld world)
    {
        public readonly InstanceWorld World = world;
        public int NextVariant;
        public int PendingReach;
        public double Next, Ends, Sample;
        public List<uint> Totems { get; } = [];
        public List<BondLink> Links { get; } = [];
        public IReadOnlyDictionary<uint, int> Slow = new Dictionary<uint, int>();
    }

    sealed record BondLink(uint Id, uint From, uint To, (int X, int Y) Start, (int X, int Y) End);

    internal static bool UsesPalaceChillingBond(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == PalaceDominus && effect >= FirstChillingBond && effect < FirstChillingBond + ChillingBondVariants;

    internal static Task LeavePalaceBond(Player player) => PalaceBonds.TryGetValue(player.Area, out var state)
        ? ReleasePlayerDebuff(player, state) : Task.CompletedTask;

    static void CleanupPalaceBonds()
    {
        foreach (var (area, state) in PalaceBonds)
        {
            foreach (var peer in state.World.Frames.Players())
                if (ReferenceEquals(peer.Area, area) && !peer.Closed) _ = ReleasePlayerDebuff(peer, state);
            OnGuardianArea(area, world =>
            {
                foreach (var link in state.Links) RemoveGuardianObject(world, link.Id);
                RetireMonsters(world, state.World, state.Totems);
            });
        }
    }

    internal static async Task TickPalaceChillingBond(Player player)
    {
        var area = player.Area;
        var (id, boss) = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == PalaceDominus && !entry.Value.Dead);
        bool present = boss is not null && MonsterPresent(player, id, boss);
        if (!PalaceBonds.TryGetValue(area, out var state))
        {
            if (!present) return;
            state = PalaceBonds.GetValue(area, _ => new(player.Instance.World));
        }
        double now = AreaTime(player);
        if (!present || now >= state.Ends && state.Totems.Count > 0)
        {
            foreach (var link in state.Links) await SendWorldRemoval(player, link.Id, null);
            state.Links.Clear();
            state.PendingReach = 0;
            await RetireMonsters(player, state.Totems);
            state.Totems.Clear();
            foreach (var peer in AreaPlayers(player).Where(peer =>
                ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea).ToArray())
                await ReleasePlayerDebuff(peer, state);
            if (!present)
            {
                PalaceBonds.Remove(area);
                return;
            }
        }

        // Existing beams still lose endpoints and release their slow if Dominus drops aggro.
        bool canCast = player.AiEnabled && boss is { Aggro: true };
        if (canCast && state.Next == 0) state.Next = now + 5;
        if (canCast && boss is not null && now >= state.Next && now >= boss.BusyUntil && boss.ClientSwingAt is null)
        {
            await CreatePalaceBond(player, id, boss, state, now);
            return;
        }
        if (now < state.Sample) return;
        if (state.PendingReach > 0)
        {
            await LinkPalaceTotems(player, state, now);
            state.PendingReach = 0;
            // The client must receive the link before the contact debuff.
            state.Sample = now + ChillingBondSampleSeconds;
            return;
        }
        if (state.Links.Count == 0) return;
        state.Sample = now + ChillingBondSampleSeconds;
        foreach (var link in state.Links.ToArray())
        {
            if (LivingTotem(player, link.From) && LivingTotem(player, link.To)) continue;
            state.Links.Remove(link);
            await SendWorldRemoval(player, link.Id, null);
        }
        foreach (var peer in AreaPlayers(player).ToArray())
        {
            if (!ReferenceEquals(peer.Area, area) || peer.Closed || peer.LeavingArea)
                continue;
            var at = peer.Walk.Position(now);
            if (peer.PlayerLife > 0 && !InGracePeriod(peer)
                && state.Links.Any(link => InsideBondBeam(at, link.Start, link.End, ChillingBondWidth)))
                await HoldPlayerDebuff(peer, state, ChillingBondSlow, id, state.Slow);
            else await ReleasePlayerDebuff(peer, state);
        }
    }

    static async Task CreatePalaceBond(Player player, uint id, SpawnedMonster boss, PalaceBond state, double now)
    {
        int effect = FirstChillingBond + state.NextVariant++ % ChillingBondVariants;
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, effect, boss.Level).Stats;
        int count = stats.GetValueOrDefault(Stat.NumberOfTotemsSummonedInFormation);
        double duration = stats.GetValueOrDefault(Stat.BaseTotemDuration) / 1000d;
        int reach = stats.GetValueOrDefault(Stat.BaseTotemRange);
        state.Next = now + Math.Max(duration + 1, catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, boss.Level)) / 1000d);
        if (count < 2 || duration <= 0 || reach <= 0) return;
        state.Ends = now + duration;
        state.Slow = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = stats.GetValueOrDefault(Stat.ActionSpeedMinusPct) };
        var center = player.Walk.Position(now);
        for (int i = 0; i < count; i++)
        {
            var at = RingSpot(player, center, (i + .5) * Math.Tau / count, 13);
            uint totem = await SpawnPalaceBondTotem(player, boss.Level, at, id,
                ownedCurrent: () => MonsterPresent(player, id, boss));
            if (totem != 0) state.Totems.Add(totem);
        }
        // The client's cold beam attaches to both Actors after their create and wake frame.
        state.PendingReach = reach;
        state.Sample = now + ChillingBondSampleSeconds;
    }

    static Task<uint> SpawnPalaceBondTotem(Player player, byte level, (int X, int Y) at,
        uint summoner, Func<bool> ownedCurrent)
    {
        if (Monsters.Find(DominusEncounter.ChillingBondTotem) is not { Supported: true } variety)
            return Task.FromResult(0u);

        var spot = WalkableNear(player, at);
        // The encounter connects the totems itself. A bond skill on the actor can try to link to a missing entity.
        return SpawnMonster(player, variety, level, MonsterRarity.Normal, spot.X, spot.Y,
            scripted: true, instanceOwned: true, ownedSkills: [],
            owned: (id, monster) =>
            {
                monster.NoRewards = true;
                monster.SummonerId = summoner;
            }, ownedCurrent: ownedCurrent);
    }

    static async Task LinkPalaceTotems(Player player, PalaceBond state, double now)
    {
        for (int i = 1; i < state.Totems.Count; i++)
            await LinkTotems(state.Totems[i - 1], state.Totems[i]);
        if (state.Totems.Count > 2) await LinkTotems(state.Totems[^1], state.Totems[0]);

        async Task LinkTotems(uint first, uint second)
        {
            bool Current() => GuardianRunner(player) && ReferenceEquals(player.Instance.World, state.World)
                && LivingTotem(player, first) && LivingTotem(player, second);
            if (!Current() || !player.Area.Monsters.TryGetValue(first, out var start)
                || !player.Area.Monsters.TryGetValue(second, out var end)) return;
            var from = start.Walk.Position(now);
            var to = end.Walk.Position(now);
            if (from == to || Dist(from, to) > state.PendingReach) return;
            uint beamId = player.TakeObjectId();
            var beam = new BeamEffectObject(from.X, from.Y, first, to.X * BeamEffectObject.WorldPerCell,
                to.Y * BeamEffectObject.WorldPerCell, second, ChillingBondBeam);
            if (await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(beamId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), "[Palace] Chilling Bond",
                still: Current, wake: true, awaitBirth: false))
                state.Links.Add(new(beamId, first, second, from, to));
        }
    }

    static bool LivingTotem(Player player, uint id) =>
        player.Area.Monsters.GetValueOrDefault(id) is { Dead: false, Life: > 0 };
}
