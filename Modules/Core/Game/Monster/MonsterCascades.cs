using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using static MonsterCandidateCues;

public static partial class Game
{
    // TriggerCascade variation 0. The first spike starts B * count + C cells
    // behind the centre. Every subsequent one advances A cells in its facing.
    internal static int SewerCascadeDistance(SkillCatalog catalog, byte level)
    {
        var stats = NativeMonsterSkillStats(catalog, SewerCascade, level);
        int count = NativeMonsterStat(stats, Stat.TriggerCascadeNumberOfSpikes);
        return (count - 1) * NativeMonsterStat(stats, Stat.TriggerCascadeA)
            - count * NativeMonsterStat(stats, Stat.TriggerCascadeB) - NativeMonsterStat(stats, Stat.TriggerCascadeC);
    }

    static (int X, int Y) CascadeCell((int X, int Y) centre, double x, double y, double distance) =>
        (centre.X + (int)Math.Floor(.5 + x * distance), centre.Y + (int)Math.Floor(.5 + y * distance));

    // DoedreBubbleBurstPusTriggered scatters once and erupts two seconds later.
    // The client uses the sequence of that trigger and the caster, with no half-cell offset.
    internal static (int X, int Y) SewerBurstCell((int X, int Y) at, uint id, ushort sequence)
    {
        var random = new AnimationVariantSelector.NativeRandom([sequence, id]);
        float angle = random.Range(0, 2 * MathF.PI);
        float distance = random.Range(0, (float)(10 * WorldUnits.PerCell));
        return (at.X + (int)MathF.Floor(MathF.Sin(angle) * distance * .092f),
            at.Y + (int)MathF.Floor(-MathF.Cos(angle) * distance * .092f));
    }

    static Task<bool> TriggerAt(Player player, uint id, SpawnedMonster monster, int action, ushort seq,
        MonsterAttack child, (int X, int Y) origin, (int X, int Y) at) =>
        SendMonsterAction(player, id, monster, action, () =>
            InstanceProtocol.InstantAction(id, child.SkillId, at.X, at.Y, origin, sequence: seq, triggered: true),
            ServerTrace.Combat || ServerTrace.Ai
                ? $"0x01ce monster 0x{id:x} ({monster.Label}) cascade {child.Effect} at {at}, sequence {seq}"
                : null);

    // The slam's contact is on the scaled animation clock. The spacing between
    // spikes stays in milliseconds. Each spike has a nova and a delayed burst.
    internal static async Task RunSewerCascade(Player player, uint id, SpawnedMonster monster, int action,
        ushort seq, double contact, (int X, int Y) from, (int X, int Y) aim, MonsterAttack nova, MonsterAttack burst)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, SewerCascade, monster.Level) is not { } stats) return;
        int count = stats.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes);
        int stride = stats.GetValueOrDefault(Stat.TriggerCascadeA);
        int last = SewerCascadeDistance(catalog, monster.Level);
        double interval = stats.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        var (dy, dx) = Math.SinCos(angle);
        var delayed = burst with { AreaRadius = burst.AreaRadius * monster.Effects.AreaScaleFactor };
        for (int i = 0; i < count; i++)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
                contact + i * interval))) return;
            var cell = CascadeCell(from, dx, dy, last - (count - i - 1) * stride);
            if (!await TriggerAt(player, id, monster, action, seq, nova, cell, cell)) return;
            await MonsterAreaHit(player, id, monster, nova, action, cell, nova.AreaRadius * monster.Effects.AreaScaleFactor, seq);
            if (!await TriggerAt(player, id, monster, action, seq, burst, cell, cell)) return;
            await PlaceMonsterMarker(player, id, monster, delayed, new(2, null, null, 0, false), SewerBurstCell(cell, id, seq), action, seq);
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
