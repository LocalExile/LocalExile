using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Crushing Terror (Mods <c>MonsterAfflictionMagicRewardSlamma</c>): the apparition (<see cref="DeliriumApparitions"/>)
/// rises close to the player and slams the ground (GrantedEffects <c>AfflictionDaemonSlam</c>).
/// <para>The client's data: the spot is 5 to 10 cells from the target in any direction (GeometryTrigger 165). The
/// apparition has two skills, as the daemon of Vengeful Bones: an empty one that plays the clip (its 2170 ms are the clip's
/// length, and it has the cast speed), and the slam, which the clip's contact sets off at 1.404 s, 4 cells before the
/// apparition. The slam's GeometryAttack row is a circle of 20 cells. It faces the place of the cast's start.</para>
/// <para>Own choice: no recording shows this apparition, so its times after the beam are those of Spatial Distortion.</para>
/// </summary>
static class DeliriumSlam
{
    const string Slam = "AfflictionDaemonSlam";
    const int SpotMin = 5, SpotMax = 10;
    const double Contact = 1.404 / 2.166, Ahead = 45.514 * 23 / 250;

    public static readonly DeliriumApparitions.Kind Kind = new("Crushing Terror", "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonSlamma",
        ["AfflictionBeamMonsterGTSlamma", "AfflictionBeamMonsterTBGeneric", "AfflictionBeamMonsterSSMSlamma", "EmptyActionSpellAfflictionSkillDaemon"], 3,
        new(2, .95f, 0x9b8d, 0, 0, 0), "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonMonsterSlamma_", [Slam, "EASAfflictionSlamma"], 1,
        (player, _, aim) => DeliriumApparitions.Ring(player, aim, SpotMin, SpotMax), Crush);

    static async Task Crush(Player player, DeliriumDeathDaemon apparition, Player target, SpawnedMonster carrier, DeliriumApparitions.Run run)
    {
        if (await DeliriumApparitions.Cast(Kind, player, apparition, target) is not var (cast, _, start, aim, _)) return;
        if (!await apparition.Until(player, start + cast.Seconds * Contact, run.Stopping) || apparition.Viewer(player) is not { } there
            || apparition.Monster.Variety is not { } variety) return;
        var skills = SkillsFor(there);
        int slam = skills.EffectRow(Slam);
        if (slam < 0 || ClientTables.Table("GeometryAttack").By("Id")[skills.BehaviourVariation(slam)].SingleOrDefault() is not { Table: not null } shape) return;
        var stats = GolemData.Skill(skills, slam, apparition.Monster.Level).Stats;
        double radius = SkillArea.Radius(shape.Int("__col6"), key => stats.GetValueOrDefault(key), spell: false);
        var attack = BossKits.TriggeredHit(there, apparition.Monster, variety, slam, DeliriumDeathDaemon.FirstSkill) with { AreaRadius = radius };
        var (x, y) = GroundSlamWave.Direction(apparition.At, aim);
        (int X, int Y) centre = ((int)Math.Round(apparition.At.X + x * Ahead), (int)Math.Round(apparition.At.Y + y * Ahead));
        await SendWorldRecord(there, apparition.Id, InstanceProtocol.InstantAction(apparition.Id, DeliriumDeathDaemon.FirstSkill, centre.X, centre.Y,
            sequence: apparition.Monster.NextSequence(), triggered: true), $"0x01ce Crushing Terror 0x{apparition.Id:x} at ({centre.X}, {centre.Y})");
        await StagedAttack.HitPlayers(apparition.Instance, apparition.Id, apparition.Monster, attack, cell => Dist(centre, cell) <= radius,
            () => run.Current() && apparition.Viewer(player) is not null);
        await DeliriumApparitions.End(Kind, player, apparition, start + cast.Seconds, run);
    }
}
