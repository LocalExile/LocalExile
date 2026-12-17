using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Bones (Mods <c>MonsterAfflictionMagicRewardSpineCascadeOnDeath</c>): a monster of the fog that carries it leaves
/// a daemon at its death, from which spikes of bone erupt in a line towards the nearest player. How many, how far and how
/// fast is the GeometryTrigger row of <c>AfflictionTriggerCascade</c>, the size of one eruption the GeometryAttack row of
/// <c>AfflictionCascade</c>.
/// <para>In the official recordings (8 of them, frames of 33 ms) the daemon uses its skill one frame after the death, the
/// first spikes come 29 frames later on its own cell, the others each 10 frames and 12.5 cells on. The line points at where
/// the player stands at the first spikes and does not turn after that. The daemon goes 11 frames after the last ones. One
/// target can be hit by several eruptions, and minions and totems are hit too.</para>
/// </summary>
static class DeliriumDeathBones
{
    const string Eruption = "AfflictionCascade", Line = "AfflictionTriggerCascade", Cast = "EASAfflictionCascadeDaemon";
    const ushort EruptionSkill = DeliriumDeathDaemon.FirstSkill, CastSkill = DeliriumDeathDaemon.FirstSkill + 2;
    const double UseAfter = .033, FirstAfter = 29 * .033, EndAfter = 11 * .033;

    public static Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at) =>
        DeliriumDeathDaemon.Leave(player, state, level, owner, at, "Metadata/Monsters/Daemon/AfflictionCascadeDaemon",
            [Eruption, Line, Cast], UseAfter, daemon => Erupt(player, daemon));

    static async Task Erupt(Player player, DeliriumDeathDaemon daemon)
    {
        if (daemon.Viewer(player) is not { } first || daemon.Monster.Variety is not { } variety || Nearest(daemon) is not { } aim) return;
        var skills = SkillsFor(first);
        int eruption = skills.EffectRow(Eruption);
        if (Row("GeometryTrigger", skills.EffectRow(Line)) is not { } line || Row("GeometryAttack", eruption) is not { } shape) return;
        int count = line.Int("__col3");
        if (count <= 0) return;
        double step = line.Int("__col4") / 1000d / count, stride = line.Int("__col7") / (double)count;
        var stats = GolemData.Skill(skills, eruption, daemon.Monster.Level).Stats;
        double radius = SkillArea.Radius(shape.Int("__col6"), key => stats.GetValueOrDefault(key), spell: true);
        var attack = BossKits.TriggeredHit(first, daemon.Monster, variety, eruption, EruptionSkill);

        var at = daemon.At;
        double start = AreaTime(first);
        await SendWorldRecord(first, daemon.Id, InstanceProtocol.ActionStartedNow(daemon.Id, at.X, at.Y, aim.At.X, aim.At.Y, CastSkill,
            daemon.Monster.NextSequence(), first.MonsterOrderFlags, aim.Id), $"0x01ab Vengeful Bones 0x{daemon.Id:x}");
        (double X, double Y) way = default;
        for (int i = 0; i < count; i++)
        {
            if (!await daemon.Until(player, start + FirstAfter + i * step) || daemon.Viewer(player) is not { } viewer) return;
            if (i == 0)
            {
                // With nobody left to aim at, the line goes to the place the daemon used its skill on.
                if (Nearest(daemon) is { } now) aim = now;
                double x = aim.At.X - at.X, y = aim.At.Y - at.Y, length = Math.Sqrt(x * x + y * y);
                way = length > 0 ? (x / length, y / length) : (1, 0);
            }
            (int X, int Y) cell = ((int)Math.Round(at.X + way.X * stride * i), (int)Math.Round(at.Y + way.Y * stride * i));
            await SendWorldRecord(viewer, daemon.Id, InstanceProtocol.InstantAction(daemon.Id, EruptionSkill, cell.X, cell.Y,
                sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce Vengeful Bones 0x{daemon.Id:x} eruption {i + 1}");
            await StagedAttack.HitPlayers(daemon.Instance, daemon.Id, daemon.Monster, attack, target => Dist(cell, target) <= radius,
                () => daemon.Viewer(player) is not null);
        }
        await daemon.Until(player, start + FirstAfter + (count - 1) * step + EndAfter);

        ClientRow? Row(string table, int effect) => effect < 0 ? null
            : ClientTables.Table(table).By("Id")[skills.BehaviourVariation(effect)].SingleOrDefault() is { Table: not null } row ? row : null;
    }

    static (uint Id, (int X, int Y) At)? Nearest(DeliriumDeathDaemon daemon)
    {
        (uint, (int, int))? best = null;
        double least = double.MaxValue;
        foreach (var peer in daemon.Instance.PlayersSnapshot)
        {
            if (!StagedAttack.Eligible(peer, daemon.Instance)) continue;
            var cell = peer.Walk.Position(AreaTime(peer));
            double far = Dist(daemon.At, cell);
            if (far < least) (best, least) = ((peer.Id, cell), far);
        }
        return best;
    }
}
