public static partial class Game
{
    internal const int MercenaryDivineRetribution = 12478;

    sealed class MercenaryRetributionWindow
    {
        public double Until;
    }

    static readonly RuleTable<SpawnedMonster, MercenaryRetributionWindow> MercenaryRetributionWindows = new();

    internal static bool MercenaryRetaliationReady(SpawnedMonster source, int? effect, double now) =>
        effect != MercenaryDivineRetribution || (source.Hostile && !source.Dead
            && MercenaryRetributionWindows.TryGetValue(source, out var window) && now < window.Until);

    public sealed partial class ProjectileSession
    {
        internal void ReleaseMercenaryDivineRetribution(uint id, SpawnedMonster source, MonsterAttack attack,
            (int X, int Y) from, (int X, int Y) aim, ushort sequence)
        {
            var player = Player;
            var area = player.Area;
            bool Current() => Active && ReferenceEquals(player.Area, area) && source.Hostile
                && MonsterPresent(player, id, source) && !MonsterDamageSuppressed(source, AreaTime(player));
            if (!Current()) return;

            var stats = GolemData.Skill(SkillsFor(player), MercenaryDivineRetribution, source.Level).Stats;
            int Scale(int radius) => (int)Math.Floor(radius * source.Effects.AreaScaleFactor);
            ScheduleDivineRetribution(from, aim, stats.GetValueOrDefault(Stat.DivineRetributionNumWaves),
                stats.GetValueOrDefault(Stat.DivineRetributionBlastsPerWave), Scale, (int)attack.AreaRadius,
                Current, (centre, radius) => Enqueue(() => Burst(centre, radius)));

            async Task Burst((int X, int Y) centre, int radius)
            {
                if (!Current()) return;
                var peers = AreaPlayers(player).ToArray();
                var targets = MercenaryCombatTargets(peers, area, source, AreaTime(player)).Select(victim => victim.Id).ToHashSet();
                var struck = new HashSet<uint>();
                foreach (var peer in peers)
                    await MonsterPeerAreaHit(peer, area, id, source, attack, centre, radius, sequence,
                        pathFrom: centre, hitOnce: struck, current: Current, targets: targets);
            }
        }
    }
}
