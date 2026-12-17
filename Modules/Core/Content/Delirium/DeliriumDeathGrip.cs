using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Grip (Mods <c>MonsterAfflictionAnomalyOnDeath</c>): a monster of the fog that carries it leaves a temporal
/// anomaly at its death, a ground that slows the players who stand in it. Its slow (by level), its time and its art are
/// those of GrantedEffects <c>AfflictionTemporalAnomaly</c>.
/// <para>In the official recordings (7 of them) the ground is there in the frame of the death, for 4.0 seconds, and its
/// art is drawn for 20 cells. The daemon that the official server puts under it does nothing that a client sees.</para>
/// </summary>
static class DeliriumDeathGrip
{
    const int Radius = 20;
    const byte FirstLevel = 1, LastLevel = 83;

    public static Task Leave(Player player, uint owner, byte level, (int X, int Y) at)
    {
        var skills = SkillsFor(player);
        int effect = skills.EffectRow("AfflictionTemporalAnomaly");
        if (effect < 0) return Task.CompletedTask;
        var stats = GolemData.Skill(skills, effect, level).Stats;
        // The skill has two rows, and its slow grows evenly from the one to the other.
        int At(byte row) => GolemData.Skill(skills, effect, row).Stats.GetValueOrDefault(Stat.ActionSpeedMinusPct);
        double grown = (Math.Clamp(level, FirstLevel, LastLevel) - FirstLevel) / (double)(LastLevel - FirstLevel);
        int slow = (int)Math.Round(double.Lerp(At(FirstLevel), At(LastLevel), grown));
        if (slow <= 0 || GroundKindOf("TemporalAnomaly", stats.GetValueOrDefault(Stat.GroundTemporalAnomalyArtVariation)) is not { } kind)
            return Task.CompletedTask;
        return PlaceHostileGround(player, owner, kind, new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = slow }, at, Radius,
            stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000.0);
    }
}
