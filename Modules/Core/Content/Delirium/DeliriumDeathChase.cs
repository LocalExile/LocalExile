using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Chase (Mods <c>MonsterAfflictionVolatileOnDeath</c>): a monster of the fog that carries it leaves a daemon at
/// its death, which summons one volatile core (GrantedEffects <c>AfflictionDaemonSummonVolatile</c>: one monster, the
/// summoned volatile 474) beside it. The core is the fog's own: it chases the player and bursts.
/// <para>Measured in the official recording map_T9_magic_01 (15 daemons, frames of 33 ms): the daemon is created where the
/// monster died, in the frame of its death, and names it as its parent; one frame later it uses its skill and the core is
/// there in that frame, 1 to 4 cells from it (3 cells west and 1 south in most); the daemon's end 29 frames after the use.
/// Every daemon brought exactly one core.</para>
/// </summary>
static class DeliriumDeathChase
{
    const string Daemon = "Metadata/Monsters/Daemon/AfflictionSummonVolatileOnDeathDaemon";
    const string SkillEffect = "AfflictionDaemonSummonVolatile";
    const ushort SkillId = DeliriumDeathDaemon.FirstSkill;
    const double UseAfter = .033, EndAfter = 29 * .033;
    static readonly (int X, int Y) CoreOffset = (-3, 1);

    public static Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at) =>
        DeliriumDeathDaemon.Leave(player, state, level, owner, at, Daemon, [SkillEffect], UseAfter, daemon => Summon(player, state, level, daemon));

    static async Task Summon(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, DeliriumDeathDaemon daemon)
    {
        if (daemon.Viewer(player) is not { } viewer) return;
        var (id, at) = (daemon.Id, daemon.At);
        double start = AreaTime(viewer);
        var cell = CampaignBossHelpers.WalkableNear(viewer, (at.X + CoreOffset.X, at.Y + CoreOffset.Y));
        await SendWorldRecord(viewer, id, InstanceProtocol.InstantAction(id, SkillId, cell.X, cell.Y,
            sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce Vengeful Chase 0x{id:x}");
        await DeliriumVolatiles.SpawnVolatileCoreAt(viewer, state, cell.X, cell.Y, level, start, summoner: id);
        await daemon.Until(player, start + EndAfter);
    }
}
