using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Skyfire (Mods <c>MonsterAfflictionFirestormOnDeath</c>): a monster of the fog that carries it leaves a daemon
/// at its death, which casts a fire storm (GrantedEffects <c>AfflictionOnDeathFirestorm</c>, action <c>FireStorm</c>) on
/// the spot.
/// <para>The client's data: the cast takes 2400 ms; the storm lasts 900 ms (<c>base_skill_effect_duration</c>) over a
/// base radius of 10 cells with <c>firestorm_base_area_of_effect_+%</c> -75, so its falls land within 5 cells of the
/// daemon and each burns 5 cells (the rule of <see cref="SkillCatalog.MonsterStorm(int, int)"/>); 75% of the physical
/// damage is taken as fire. The skill carries <c>firestorm_use_server_effects</c>: the server sets off each fall.</para>
/// <para>Own choices: no official recording shows this daemon. The use comes 6 frames after the death and the daemon's
/// end 12 frames after the last fall, as with Vengeful Blast (<see cref="DeliriumDeathBlast"/>); the falls begin when the
/// cast ends. The skill has no <c>fire_storm_fireball_delay_ms</c>, so a fall comes every 100 ms (9 falls), scattered
/// as a monster's Firestorm is (<see cref="Game.StormFalls"/>), each a 0x1ce of the skill on its cell, as the strikes of
/// Cascading Storm are.</para>
/// </summary>
static class DeliriumDeathSkyfire
{
    const string Daemon = "Metadata/Monsters/Daemon/AfflictionFirestormOnDeathDaemon_";
    const string SkillEffect = "AfflictionOnDeathFirestorm";
    const ushort SkillId = DeliriumDeathDaemon.FirstSkill;
    const int FallMs = 100;
    const double UseAfter = 6 * .033, EndAfter = 12 * .033;

    public static Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at) =>
        DeliriumDeathDaemon.Leave(player, state, level, owner, at, Daemon, [SkillEffect], UseAfter, daemon => Cast(player, daemon));

    static async Task Cast(Player player, DeliriumDeathDaemon daemon)
    {
        if (daemon.Viewer(player) is not { } first || daemon.Monster.Variety is not { } variety) return;
        var (id, at) = (daemon.Id, daemon.At);
        var skills = SkillsFor(first);
        int effect = skills.EffectRow(SkillEffect);
        if (effect < 0) return;
        var stats = GolemData.Skill(skills, effect, daemon.Monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int duration = Get(Stat.BaseSkillEffectDuration), baseRadius = Get(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (duration <= 0 || baseRadius <= 0) return;
        double radius = baseRadius * Math.Sqrt(Math.Max(0, 1 + Get(Stat.FirestormBaseAreaOfEffectPlusPct) / 100d));
        var attack = BossKits.TriggeredHit(first, daemon.Monster, variety, effect, SkillId);
        double start = AreaTime(first);
        ushort sequence = daemon.Monster.NextSequence();
        await SendWorldRecord(first, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, SkillId, sequence,
            first.MonsterOrderFlags, targetObjectId: 0), $"0x01ab Vengeful Skyfire 0x{id:x}");
        var storm = new SkillCatalog.StormInfo(duration, FallMs, radius, attack.Damage) { ImpactRadius = Math.Min(baseRadius, radius) };
        var falls = StormFalls(storm, start + Math.Max(attack.Seconds, 0), at, id, sequence);
        foreach (var (time, cell) in falls)
        {
            if (!await daemon.Until(player, time) || daemon.Viewer(player) is not { } viewer) return;
            await SendWorldRecord(viewer, id, InstanceProtocol.InstantAction(id, SkillId, cell.X, cell.Y,
                sequence: daemon.Monster.NextSequence(), triggered: true), $"0x01ce Vengeful Skyfire 0x{id:x} fall at ({cell.X}, {cell.Y})");
            await StagedAttack.HitPlayers(daemon.Instance, id, daemon.Monster, attack, spot => Dist(cell, spot) <= storm.ImpactRadius,
                () => daemon.Viewer(player) is not null);
        }
        await daemon.Until(player, falls[^1].At + EndAfter);
    }
}
