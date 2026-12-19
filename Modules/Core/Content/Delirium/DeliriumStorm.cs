using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Cascading Storm (Mods <c>MonsterAfflictionMagicRewardLightningBolt</c>): the apparition (<see cref="DeliriumApparitions"/>)
/// rises near the player and calls down a line of lightning strikes (GrantedEffects <c>AfflictionLightningStrike</c>).
/// <para>The client's data: the spot is 10 to 15 cells from the target in any direction (GeometryTrigger 151). The
/// apparition has three skills: the strike, the line that sets the strikes off (<c>AfflictionLightningStrikeGT</c>,
/// GeometryTrigger 156: 6 strikes in 800 ms over 60 cells) and an empty one that plays the clip (its 2500 ms are the clip's
/// length). The clip <c>spellcast_lightning_01</c> turns to the target until 1.76 s and has its contact at 1.964 s, 13.8
/// cells before the apparition. One strike's radius is the EffectDrivenSkill row of the strike (11 cells).</para>
/// <para>The line is read as that of Vengeful Bones (<see cref="DeliriumDeathBones"/>), whose recordings show the
/// GeometryTrigger row's eruptions an equal time and distance apart: here 133 ms and 10 cells.</para>
/// <para>Own choices: no recording shows this apparition. The line starts at the contact place and points the way the
/// apparition faces at the end of its turning; its times after the beam are those of Spatial Distortion.</para>
/// </summary>
static class DeliriumStorm
{
    const string Strike = "AfflictionLightningStrike", Line = "AfflictionLightningStrikeGT";
    const int SpotMin = 10, SpotMax = 15;
    const double ClipLength = 2.5, Contact = 1.964 / ClipLength, Facing = 1.76 / ClipLength, Ahead = 150.489 * 23 / 250;

    public static readonly DeliriumApparitions.Kind Kind = new("Cascading Storm", "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonLightningBolt",
        ["AfflictionBeamMonsterGTLightning", "AfflictionBeamMonsterTBLightning", "AfflictionBeamMonsterSSM1", "EmptyActionSpellAfflictionSkillDaemonLightning"], 3,
        new(2, .95f, 0x9b8d, 0, 0, 0), "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonMonsterLightningBolt",
        [Strike, Line, "EASAfflictionLightningModDemon"], 2,
        (player, _, aim) => DeliriumApparitions.Ring(player, aim, SpotMin, SpotMax), Storm);

    static async Task Storm(Player player, DeliriumDeathDaemon apparition, Player target, SpawnedMonster carrier, DeliriumApparitions.Run run)
    {
        if (await DeliriumApparitions.Cast(Kind, player, apparition, target) is not var (cast, _, start, aim, facingTarget)) return;
        double length = Math.Max(cast.Seconds, .001);
        // It keeps turning to its target until the clip's end of facing; the line goes that way.
        if (!await apparition.Until(player, start + length * Facing, run.Stopping)) return;
        if (StagedAttack.Eligible(facingTarget, apparition.Instance)) aim = facingTarget.Walk.Position(AreaTime(facingTarget));
        if (!await apparition.Until(player, start + length * Contact, run.Stopping) || apparition.Viewer(player) is not { } there
            || apparition.Monster.Variety is not { } variety) return;
        var skills = SkillsFor(there);
        int strike = skills.EffectRow(Strike), line = skills.EffectRow(Line);
        if (strike < 0 || line < 0
            || ClientTables.Table("GeometryTrigger").By("Id")[skills.BehaviourVariation(line)].SingleOrDefault() is not { Table: not null } row
            || ClientTables.Table("EffectDrivenSkill").By("__col0")[skills.BehaviourVariation(strike)].SingleOrDefault() is not { Table: not null } spell) return;
        int count = row.Int("__col3");
        if (count <= 0) return;
        double step = Math.Max(0, row.Int("__col4")) / 1000d / count, stride = row.Int("__col7") / (double)count;
        var stats = GolemData.Skill(skills, strike, apparition.Monster.Level).Stats;
        double radius = SkillArea.Radius(spell.Int("__col18"), key => stats.GetValueOrDefault(key), spell: true);
        var attack = BossKits.TriggeredHit(there, apparition.Monster, variety, strike, DeliriumDeathDaemon.FirstSkill) with { AreaRadius = radius };
        var (x, y) = GroundSlamWave.Direction(apparition.At, aim);
        double first = start + length * Contact;
        for (int i = 0; i < count; i++)
        {
            if (!await apparition.Until(player, first + i * step, run.Stopping) || apparition.Viewer(player) is not { } viewer) return;
            double far = Ahead + stride * i;
            (int X, int Y) cell = ((int)Math.Round(apparition.At.X + x * far), (int)Math.Round(apparition.At.Y + y * far));
            await SendWorldRecord(viewer, apparition.Id, InstanceProtocol.InstantAction(apparition.Id, DeliriumDeathDaemon.FirstSkill, cell.X, cell.Y,
                sequence: apparition.Monster.NextSequence(), triggered: true), $"0x01ce Cascading Storm 0x{apparition.Id:x} strike {i + 1} at ({cell.X}, {cell.Y})");
            await StagedAttack.HitPlayers(apparition.Instance, apparition.Id, apparition.Monster, attack, spot => Dist(cell, spot) <= radius,
                () => run.Current() && apparition.Viewer(player) is not null);
        }
        await DeliriumApparitions.End(Kind, player, apparition, Math.Max(start + length, first + (count - 1) * step), run);
    }
}
