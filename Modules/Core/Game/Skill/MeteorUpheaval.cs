using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int MercenaryMeteorUpheavalEffect = 6747;

    public sealed partial class ProjectileSession
    {
        internal void ReleaseMercenaryMeteorUpheaval(uint id, SpawnedMonster source, MonsterAttack attack,
            (int X, int Y) from, (int X, int Y) aim, ushort sequence)
        {
            var own = GolemData.Skill(SkillsFor(Player), MercenaryMeteorUpheavalEffect, source.Level).Stats;
            int count = Math.Clamp(own.GetValueOrDefault(Stat.UpheavalNumberOfSpikes), 0, 32);
            double radius = attack.AreaRadius * source.Effects.AreaScaleFactor;
            var area = Player.Area;
            long start = Runtime.Now;
            bool Current() => Active && ReferenceEquals(Player.Area, area) && MonsterPresent(Player, id, source);
            for (int i = 1; i <= count; i++)
            {
                var centre = AbberathEncounter.UpheavalPosition(Player, from, aim, i);
                ScheduleContact(start + ProjectileRuntime.Time((i - 1) * AbberathEncounter.UpheavalInterval), Current, () =>
                {
                    PresentAreaImpact(Player, AbberathEncounter.CliffBombArt, from, centre, radius);
                    var peers = AreaPlayers(Player).ToArray();
                    Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, source,
                        attack, centre, radius, sequence, current: Current))));
                });
            }
        }
    }
}
