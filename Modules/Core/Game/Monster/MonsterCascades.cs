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

    static (int X, int Y) CascadeCell((int X, int Y) centre, double x, double y, double distance) =>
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
        MonsterAttack child, (int X, int Y) origin, (int X, int Y) at) =>
        SendMonsterAction(player, id, monster, action, () =>
            InstanceProtocol.InstantAction(id, child.SkillId, at.X, at.Y, origin, sequence: seq, triggered: true),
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

    // Ralakesh's Oak and Alira archers: trigger_cascade_behaviour_variation 1, no clip contacts of their own.
    // The cascade casts its rain once per spike: count spikes, ms_between_spikes apart, along the aim line
    // (A cells per spike, the first at -(count * B + C) cells behind the caster). The cascade owns their timing
    // and aim via the 0x01ce trigger; the rain is a child and never a standalone cast.
    internal static async Task RunArcherCascade(Player player, uint id, SpawnedMonster monster, int cascade, int action, ushort seq,
        double startedAt, (int X, int Y) from, (int X, int Y) aim, MonsterAttack rain)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, cascade, monster.Level) is not { } stats) return;
        int count = stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes);
        int stride = stats.GetValueOrDefault(Stat.TriggerCascadeA);
        int last = BurstCascadeDistance(catalog, cascade, monster.Level);
        double interval = stats.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        var (dy, dx) = Math.SinCos(angle);
        var delayed = rain with { AreaRadius = rain.AreaRadius * monster.Effects.AreaScaleFactor };
        for (int i = 0; i < count; i++)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
                startedAt + i * interval))) return;
            var cell = CascadeCell(from, dx, dy, last - (count - i - 1) * stride);
            if (!await TriggerAt(player, id, monster, action, seq, delayed, cell, cell)) return;
            await MonsterAreaHit(player, id, monster, delayed, action, cell, delayed.AreaRadius, seq);
        }
    }

    // Where the client puts nova number <paramref name="index"/> (from 0) of a sentinel's swing. The rows have
    // trigger_cascade_use_contact_points: the swing has one nova fewer than its clip has contacts.
    // Behaviour 3 (0x141c602d7): A cells from the aim, a seeded random direction that turns by the angle per nova.
    // Behaviour 0 (0x141c5f39a): a line through the aim, turned by the angle from the facing, A cells per nova.
    internal static (int X, int Y) SentinelNovaCell(IReadOnlyDictionary<uint, int> stats, int contacts, int index,
        uint id, ushort sequence, (int X, int Y) from, (int X, int Y) aim)
    {
        int a = stats.GetValueOrDefault(Stat.TriggerCascadeA), b = stats.GetValueOrDefault(Stat.TriggerCascadeB);
        double turn = stats.GetValueOrDefault(Stat.TriggerCascadeAngle) * Math.PI / 180;
        if (stats.GetValueOrDefault(Stat.TriggerCascadeBehaviourVariation) == 3)
        {
            var random = new AnimationVariantSelector.NativeRandom([sequence, 0, id, 0, 0, 0, 0, 0]);
            double direction = random.Range(0, 2 * MathF.PI) + (index + 1) * turn;
            return CascadeCell(aim, Math.Sin(direction), -Math.Cos(direction), a + b * (index + 1));
        }
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X) + turn;
        int first = -b * SentinelNovas(stats, contacts) - stats.GetValueOrDefault(Stat.TriggerCascadeC);
        return CascadeCell(aim, Math.Cos(angle), Math.Sin(angle), first + a * index);
    }

    internal static int SentinelNovas(IReadOnlyDictionary<uint, int> stats, int contacts) =>
        Math.Min(stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes), contacts - 1);

    // Each nova comes at its own contact of the clip, on the scaled animation clock.
    // The map Lunaris (and her celestial map form): a behaviour-3 trigger cascade. Each of the N spikes is a triggered
    // child barrage cast at its own behaviour-3 cell, ms_between_spikes apart, one TriggerAt per spike.
    internal static async Task RunCascade(Player player, uint id, SpawnedMonster monster, int cascade, int action,
        ushort seq, double startedAt, (int X, int Y) from, (int X, int Y) aim, MonsterAttack child)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, cascade, monster.Level) is not { } stats) return;
        int count = stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes);
        double interval = stats.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        for (int i = 0; i < count; i++)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action, startedAt + i * interval))) return;
            var cell = SentinelNovaCell(stats, 1, i, id, seq, from, aim);
            if (!await TriggerAt(player, id, monster, action, seq, child, cell, cell)) return;
            await MonsterAreaHit(player, id, monster, child, action, cell, child.AreaRadius * monster.Effects.AreaScaleFactor, seq);
        }
    }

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
