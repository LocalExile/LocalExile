using GameServer.Core;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    const string EnemyAuraSource = "Ultimatum/PlayerAuras";

    void EnemyAuras(Player p, Live live, double now)
    {
        if (now < live.NextAuras) return;
        live.NextAuras = now + .25;
        SweepEnemyAuras(p, Clients(p).Where(peer => peer.PlayerLife > 0 && Active(peer, live)
            && PlayerStatValues(peer).GetValueOrDefault(Stat.BaseAuraSkillsAffectingAlliesAlsoAffectEnemies) != 0),
            EnemyAuraSource, live.EnemyAuras, now);
    }

    static void ClearEnemyAuras(Player p, Live live) => ReleaseEnemyAuras(p.Area, EnemyAuraSource, live.EnemyAuras);
}
