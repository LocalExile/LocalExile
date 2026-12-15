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
}
