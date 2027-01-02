using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using static MonsterCandidateCues;

public static partial class Game
{
    // TriggerCascade variation 0. The first spike starts B * count + C cells
    // behind the centre. Every subsequent one advances A cells in its facing.
    internal static int BurstCascadeDistance(SkillCatalog catalog, int cascade, byte level)
    {
        var stats = NativeMonsterSkillStats(catalog, cascade, level);
        int count = NativeMonsterStat(stats, Stat.TriggerCascadeNumberOfSpikes);
        return (count - 1) * NativeMonsterStat(stats, Stat.TriggerCascadeA)
            - count * NativeMonsterStat(stats, Stat.TriggerCascadeB) - NativeMonsterStat(stats, Stat.TriggerCascadeC);
    }

    internal static (int X, int Y) CascadeCell((int X, int Y) centre, double x, double y, double distance) =>
        (centre.X + (int)Math.Floor(.5 + x * distance), centre.Y + (int)Math.Floor(.5 + y * distance));

    // The bubble burst skill (0x141a40070) scatters cluster_burst_spawn_amount bursts around the trigger: up to 10 cells
    // away in its art variation 2 (Sewer Goliath), 30 in variation 1 (The Sanguine Siren). A place behind a wall is
    // drawn again, three times at most. The first erupts after two seconds, each next one a tenth later.
    // The client uses the sequence of that trigger and the caster, with no half-cell offset.
    internal static List<(int X, int Y, double Seconds)> BubbleBursts((int X, int Y) at, int count, int scatter,
        uint id, ushort sequence, Func<(int X, int Y), bool> open)
    {
        var random = new AnimationVariantSelector.NativeRandom([sequence, id]);
        var bursts = new List<(int X, int Y, double Seconds)>(count);
        for (int i = 0; i < count; i++)
            for (int attempt = 0; attempt < 3; attempt++)
            {
                float angle = random.Range(0, 2 * MathF.PI);
                float distance = random.Range(0, (float)(scatter * WorldUnits.PerCell));
                (int X, int Y) cell = (at.X + (int)MathF.Floor(MathF.Sin(angle) * distance * .092f),
                    at.Y + (int)MathF.Floor(-MathF.Cos(angle) * distance * .092f));
                if (!open(cell)) continue;
                bursts.Add((cell.X, cell.Y, 2 + .1 * bursts.Count));
                break;
            }
        return bursts;
    }

    static Task<bool> TriggerAt(Player player, uint id, SpawnedMonster monster, int action, ushort seq,
        MonsterAttack child, (int X, int Y) origin, (int X, int Y) at, Action? building = null) =>
        SendMonsterAction(player, id, monster, action, () =>
            {
                building?.Invoke();
                return InstanceProtocol.InstantAction(id, child.SkillId, at.X, at.Y, origin, sequence: seq,
                    triggered: true);
            },
            ServerTrace.Combat || ServerTrace.Ai
                ? $"0x01ce monster 0x{id:x} ({monster.Label}) cascade {child.Effect} at {at}, sequence {seq}"
                : null);

    // The slam's contact is on the scaled animation clock. The spacing between
    // spikes stays in milliseconds. Each spike has delayed bursts, the Goliath's a nova too.
    internal static async Task RunBurstCascade(Player player, uint id, SpawnedMonster monster, int cascade, int action,
        ushort seq, double contact, (int X, int Y) from, (int X, int Y) aim, MonsterAttack? nova, MonsterAttack burst)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, cascade, monster.Level) is not { } stats
            || burst.Effect is not int effect) return;
        int bursts = NativeMonsterStat(NativeMonsterSkillStats(catalog, effect, monster.Level), Stat.ClusterBurstSpawnAmount);
        int scatter = catalog.ArtVariation(effect) == 1 ? 30 : 10;
        int count = stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes);
        int stride = stats.GetValueOrDefault(Stat.TriggerCascadeA);
        int last = BurstCascadeDistance(catalog, cascade, monster.Level);
        double interval = stats.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        var (dy, dx) = Math.SinCos(angle);
        var delayed = burst with { AreaRadius = burst.AreaRadius * monster.Effects.AreaScaleFactor };
        for (int i = 0; i < count; i++)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
                contact + i * interval))) return;
            var cell = CascadeCell(from, dx, dy, last - (count - i - 1) * stride);
            if (nova is not null)
            {
                if (!await TriggerAt(player, id, monster, action, seq, nova, cell, cell)) return;
                await MonsterAreaHit(player, id, monster, nova, action, cell, nova.AreaRadius * monster.Effects.AreaScaleFactor, seq);
            }
            if (!await TriggerAt(player, id, monster, action, seq, burst, cell, cell)) return;
            foreach (var (x, y, seconds) in BubbleBursts(cell, bursts, (int)(scatter * monster.Effects.AreaScaleFactor), id, seq,
                at => BonespireLineClear(player, cell, at)))
                await PlaceMonsterMarker(player, id, monster, delayed, new(seconds, null, null, 0, false), (x, y), action, seq);
        }
    }

    // TriggerCascade behaviour variation 1 (0x141c62002..0x141c62227) with target variation 1: a line through the aim.
    // It starts B cells per spike away, in a seeded random direction, and advances A cells towards the aim and past it.
    // A start off the ground is tried from the opposite end, over ten directions at most; the last one stays.
    internal static List<(int X, int Y)> SweepCascadeCells(IReadOnlyDictionary<uint, int> stats, uint id,
        ushort sequence, (int X, int Y) aim, Func<(int X, int Y), bool> open)
    {
        int count = Math.Clamp(stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes), 0, 64);
        int stride = stats.GetValueOrDefault(Stat.TriggerCascadeA);
        int radius = stats.GetValueOrDefault(Stat.TriggerCascadeB) * count;
        var random = new AnimationVariantSelector.NativeRandom([sequence, 0, id, 0, 0, 0, 0, 0]);
        double x = 0, y = 0;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            double direction = random.Range(0, 2 * MathF.PI);
            (x, y) = (Math.Sin(direction), -Math.Cos(direction));
            if (open(CascadeCell(aim, x, y, radius))) break;
            (x, y) = (-x, -y);
            if (open(CascadeCell(aim, x, y, radius))) break;
        }
        var cells = new List<(int X, int Y)>(count);
        for (int i = 0; i < count; i++) cells.Add(CascadeCell(aim, x, y, radius - i * stride));
        return cells;
    }

    // Ralakesh's Greust, Oak and Alira archers: the cascade rains arrows once per spike, ms_between_spikes apart, the
    // first one such interval after the contact of its clip, as the client places its spikes. In a kit that builds the
    // cascade the rain is its child and never a cast of its own; a summoned or raised archer (BossKits.SummonKit) still
    // casts the rain directly, without the cascade. These rains are sent no fall speed. The client's rain action lands
    // its arrows 0.8 / (1 + arrow_rain_fall_speed_+% / 100) seconds after the trigger (0x1419ff850): Oak's and Alira's
    // hit 0.8 s after. Greust's is a BlastRain (ActionTypes 404): a spike's first arrow lands at BlastRainFirstImpact
    // and each next one BlastRainInterval later (BlastRain.cs), as a monster's Blast Rain does.
    const double ArcherRainFallSeconds = .8;
    internal static async Task RunArcherCascade(Player player, uint id, SpawnedMonster monster, int cascade,
        int action, ushort seq, double contact, (int X, int Y) aim, MonsterAttack rain)
    {
        if (NativeMonsterSkillStats(SkillsFor(player), cascade, monster.Level) is not { } stats) return;
        double interval = stats.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        var cells = SweepCascadeCells(stats, id, seq, aim, at => player.Layout.WalkableFor(at.X, at.Y, 0));
        var scaled = rain with { AreaRadius = rain.AreaRadius * monster.Effects.AreaScaleFactor };
        var (instance, area) = (player.Instance, player.Area);
        // A rain with additional arrows (Greust's) scatters them around each spike as a monster's Blast Rain does.
        var rainStats = NativeMonsterSkillStats(SkillsFor(player), rain.Effect ?? -1, monster.Level);
        long extra = (long)NativeMonsterStat(rainStats, Stat.NumberOfAdditionalArrows)
            + monster.Effects.AdditionalProjectiles;
        // Bounded as the Artillery Ballista's arrows are (MonsterBlastRain.cs): each arrow of each spike is a marker.
        int perSpike = (int)Math.Clamp(1 + extra, 1, 256);
        double scatter = extra > 0 && ActionClasses.OfEffect(rain.Effect ?? -1)?.BaseRadius is int baseRadius and > 0
            ? scaled.AreaRadius / (double)baseRadius : 0;
        bool greust = rain.Effect == MonsterCandidateCues.GreustRain;
        double fall = greust ? BlastRainFirstImpact(0, rain.Seconds) : ArcherRainFallSeconds;
        double spacing = greust
            ? BlastRainInterval(NativeMonsterStat(rainStats, Stat.BlastRainArrowDelayMs)) : 0;
        for (int i = 0; i < cells.Count; i++)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
                contact + (i + 1) * interval))) return;
            bool built = false;
            while (true)
            {
                try
                {
                    if (await TriggerAt(player, id, monster, action, seq, scaled, cells[i], cells[i],
                            () => built = true))
                        break;
                }
                // Leaving cancels a wait that comes before the send; a trigger already built is never built again.
                catch (OperationCanceledException) when (!built
                    && AreaUpdateContext.Value?.Stop.IsCancellationRequested == true) { }
                // Not sent: send this spike once for another player, when the one it was for can no longer be sent to.
                var previous = player;
                if (built || instance is null || !ContinueAsLivingViewer(ref player, instance, area)
                    || ReferenceEquals(previous, player)) return;
            }
            // The others got the trigger even if this player left during its send: place the rain for one still there.
            if (instance is null ? !ReferenceEquals(player.Area, area)
                : !ContinueAsLivingViewer(ref player, instance, area)) return;
            // The arrows are in the air from here: a delayed strike, so a later action does not take it back.
            var arrows = scatter > 0
                ? BlastRainCells(player, cells[i], perSpike, scatter, seq, id).ToList()
                : [(cells[i], 0)];
            foreach (var (cell, step) in arrows)
            {
                // A send can outlast its player: the next arrow needs one that is still there.
                if (instance is null ? !ReferenceEquals(player.Area, area)
                    : !ContinueAsLivingViewer(ref player, instance, area)) return;
                await PlaceMonsterMarker(player, id, monster, scaled,
                    new(fall + step * spacing, null, null, 0, false), cell, sequence: seq);
            }
        }
    }

    // Go on as a living player the area's work can be sent to, the current one first; false when there is none, and
    // then no one is left for the rain to hit.
    static bool ContinueAsLivingViewer(ref Player player, InstanceState instance, GameArea area)
    {
        var current = player;
        foreach (var peer in AreaPlayersIn(instance, area).OrderBy(p => !ReferenceEquals(p, current)))
            if (peer.PlayerLife > 0 && AreaAiPlayerCurrent(peer, out _))
                return ContinueMonsterAction(ref player, peer);
        return false;
    }

    // Where the client puts nova number <paramref name="index"/> (from 0) of a sentinel's swing. The rows have
    // trigger_cascade_use_contact_points: the swing has one nova fewer than its clip has contacts.
    // Behaviour 3 (0x141c602d7..0x141c603bf): A + B x theta cells from the aim (theta = (index + 1) x the angle, in
    // radians), on a seeded random direction that turns by theta.
    // Behaviour 0 (0x141c5f39a): a line through the aim, turned by the angle from the facing, A cells per nova.
    // armTurn: the arm's angle.
    internal static (int X, int Y) SentinelNovaCell(IReadOnlyDictionary<uint, int> stats, int contacts, int index,
        uint id, ushort sequence, (int X, int Y) from, (int X, int Y) aim) =>
        SentinelNovaCell(stats, contacts, index, id, sequence, from, aim, armTurn: 0);

    internal static (int X, int Y) SentinelNovaCell(IReadOnlyDictionary<uint, int> stats, int contacts, int index,
        uint id, ushort sequence, (int X, int Y) from, (int X, int Y) aim, double armTurn)
    {
        int a = stats.GetValueOrDefault(Stat.TriggerCascadeA), b = stats.GetValueOrDefault(Stat.TriggerCascadeB);
        double turn = stats.GetValueOrDefault(Stat.TriggerCascadeAngle) * Math.PI / 180;
        if (stats.GetValueOrDefault(Stat.TriggerCascadeBehaviourVariation) == 3)
        {
            double direction = new AnimationVariantSelector.NativeRandom([sequence, 0, id, 0, 0, 0, 0, 0])
                .Range(0, 2 * MathF.PI) + (index + 1) * turn + armTurn;
            return CascadeCell(aim, Math.Sin(direction), -Math.Cos(direction), a + b * (index + 1) * turn);
        }
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X) + turn + armTurn;
        int first = -b * SentinelNovas(stats, contacts) - stats.GetValueOrDefault(Stat.TriggerCascadeC);
        return CascadeCell(aim, Math.Cos(angle), Math.Sin(angle), first + a * index);
    }

    internal static int SentinelNovas(IReadOnlyDictionary<uint, int> stats, int contacts) =>
        Math.Min(stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes), contacts - 1);

    // Each nova comes at its own contact of the clip, on the scaled animation clock.
    internal static async Task RunSentinelCascade(Player player, uint id, SpawnedMonster monster, int effect, int action, ushort seq,
        double startedAt, double seconds, (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<MonsterComboStep> contacts)
    {
        if (NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level) is not { } stats) return;
        int count = SentinelNovas(stats, contacts.Count);
        for (int i = 0; i < count; i++)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
                startedAt + seconds * contacts[i].Fraction))) return;
            var nova = contacts[i].ChildAttack;
            var cell = SentinelNovaCell(stats, contacts.Count, i, id, seq, from, aim);
            if (!await TriggerAt(player, id, monster, action, seq, nova, cell, cell)) return;
            await MonsterAreaHit(player, id, monster, nova, action, cell, nova.AreaRadius * monster.Effects.AreaScaleFactor, seq);
        }
    }
}
