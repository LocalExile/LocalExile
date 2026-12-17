using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Blast (Mods <c>MonsterAfflictionFlameblastOnDeath</c>): a monster of the fog that carries it leaves a daemon
/// at its death, which charges a Flameblast (GrantedEffects <c>AfflictionOnDeathFlameblast</c>) on the spot and bursts once.
/// <para>Measured in the official recordings (18 blasts in two areas, all alike, frames of 33 ms): the use 6 frames
/// after the death, the ten stages 4.5 frames apart from the frame after it, the burst 49 frames after the use, the
/// daemon's end 12 frames later. The burst also hits the player's minions and totems.</para>
/// </summary>
static class DeliriumDeathBlast
{
    const string SkillEffect = "AfflictionOnDeathFlameblast";
    const ushort SkillId = DeliriumDeathDaemon.FirstSkill;
    const int Stages = 10;
    const double UseAfter = 6 * .033, FirstStageAfter = .033, StageSeconds = 4.5 * .033, BurstAfter = 49 * .033, EndAfter = 12 * .033;

    public static Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at) =>
        DeliriumDeathDaemon.Leave(player, state, level, owner, at, "Metadata/Monsters/Daemon/AfflictionFlameblastOnDeathDaemon",
            [SkillEffect], UseAfter, daemon => Charge(player, daemon));

    static async Task Charge(Player player, DeliriumDeathDaemon daemon)
    {
        if (daemon.Viewer(player) is not { } first) return;
        var (id, at, area) = (daemon.Id, daemon.At, first.Area);
        double start = AreaTime(first);
        await SendWorldRecord(first, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, SkillId, daemon.Monster.NextSequence(),
            first.MonsterOrderFlags, targetObjectId: 0), $"0x01ab Vengeful Blast 0x{id:x}");
        // The client draws the growing circle from the count on the daemon.
        ushort counter = BuffRows.Find("charged_blast_counter");
        for (int stage = 1; stage <= Stages; stage++)
        {
            if (!await daemon.Until(player, start + FirstStageAfter + (stage - 1) * StageSeconds)) return;
            if (counter != 0) area.Buffs.Set(id, new(counter, id, Stacks: stage > 1 ? (ushort)stage : null));
        }
        if (!await daemon.Until(player, start + BurstAfter) || daemon.Viewer(player) is not { } viewer || daemon.Monster.Variety is not { } variety) return;
        if (counter != 0) area.Buffs.ClearRow(id, counter);
        var skills = SkillsFor(viewer);
        int effect = skills.EffectRow(SkillEffect);
        var attack = BossKits.TriggeredHit(viewer, daemon.Monster, variety, effect, SkillId);
        var stats = GolemData.Skill(skills, effect, daemon.Monster.Level).Stats;
        double radius = BossKits.AreaRadius(skills, effect, daemon.Monster.Level) ?? SkillArea.Radius(20, key => stats.GetValueOrDefault(key), spell: true);
        await StagedAttack.HitPlayers(daemon.Instance, id, daemon.Monster, attack, cell => Dist(at, cell) <= radius, () => daemon.Viewer(player) is not null);
        if (daemon.Viewer(player) is { } last) await AreaDelay(last, EndAfter);
    }
}
