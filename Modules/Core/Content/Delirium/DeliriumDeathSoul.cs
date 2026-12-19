using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Soul (Mods <c>MonsterAfflictionMagicRewardSoulMortarOnDeath</c>): a monster of the fog that carries it leaves
/// a daemon at its death (<c>AfflictionSoulMortarDaemon</c>), which lobs one Soul Mortar (GrantedEffects
/// <c>AfflictionSoulMortar</c>) at the nearest player.
/// <para>From the client's tables: the skill is the monsters' generic mortar (ActiveSkills <c>monster_mortar</c>, a
/// projectile with an impact area) with half its physical damage as cold, a spread of 8 and 40% less area; the daemon's
/// own skill <c>EASAfflictionSoulMortarDaemon</c> has one stored use. The mortar goes through the monsters' own path, which
/// owns its cast, flight, landing and hits.</para>
/// <para>Own choices: the official recordings hold no Vengeful Soul, so the time before the lob is that of Vengeful Blast
/// (6 frames of 33 ms after the death), the daemon throws once and waits three seconds for the shell to land before it
/// goes, and a daemon with no player in the area throws nothing.</para>
/// </summary>
static class DeliriumDeathSoul
{
    const string Daemon = "Metadata/Monsters/LeagueAffliction/AfflictionSoulMortarDaemon";
    const string Mortar = "AfflictionSoulMortar", Cast = "EASAfflictionSoulMortarDaemon";
    const ushort MortarSkill = DeliriumDeathDaemon.FirstSkill;
    const double UseAfter = 6 * .033, LandAfter = 3;

    public static Task Leave(Player player, DeliriumMirrorEncounter.MirrorState state, byte level, uint owner, (int X, int Y) at) =>
        DeliriumDeathDaemon.Leave(player, state, level, owner, at, Daemon, [Mortar, Cast], UseAfter, daemon => Lob(player, daemon));

    static async Task Lob(Player player, DeliriumDeathDaemon daemon)
    {
        if (daemon.Viewer(player) is not { } first || daemon.Monster.Variety is not { } variety || Nearest(daemon) is not { } target) return;
        var attack = BossKits.TriggeredHit(first, daemon.Monster, variety, SkillsFor(first).EffectRow(Mortar), MortarSkill);
        if (attack.Projectile is null) return;
        double start = AreaTime(first);
        await MonsterSwing(target, daemon.Id, daemon.Monster, ++daemon.Monster.ActionGeneration, use: attack);
        await daemon.Until(player, start + attack.Seconds + LandAfter);
    }

    static Player? Nearest(DeliriumDeathDaemon daemon)
    {
        Player? best = null;
        double least = double.MaxValue;
        foreach (var peer in daemon.Instance.PlayersSnapshot)
        {
            if (!StagedAttack.Eligible(peer, daemon.Instance)) continue;
            double far = Dist(daemon.At, peer.Walk.Position(AreaTime(peer)));
            if (far < least) (best, least) = (peer, far);
        }
        return best;
    }
}
