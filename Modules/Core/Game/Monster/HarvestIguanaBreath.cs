using GameServer.Core.World;
using static Game;

internal static class HarvestIguanaBreath
{
    const int LeftToRight = 8746, RightToLeft = 8747;
    const double ClipSeconds = 4, First = .833, Last = 3;
    const double SweepHalfRadians = .85, ConeHalfDegrees = 20, Reach = 42;
    const double SampleSeconds = .05, ContactDelay = .4;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8620 && effect is LeftToRight or RightToLeft;

    internal static MonsterKitSkill Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Use = null, Spell = true, Ranged = true,
            Seconds = SkillsFor(player).CastTimeMs(effect) / 1000d, Range = Reach,
        };
        return new(effect, attack, MonsterKits.NativeCooldown(player, effect, level));
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        (int X, int Y) origin, (int X, int Y) aim, double start, double seconds)
    {
        if (player.Instance is not { } instance) return;
        var direction = GroundSlamWave.Direction(origin, aim);
        double center = Math.Atan2(direction.Y, direction.X);
        int sign = attack.Effect == LeftToRight ? 1 : -1;
        double startsAt = start + seconds * First / ClipSeconds;
        double endsAt = start + seconds * Last / ClipSeconds;
        double range = Reach * monster.Effects.AreaScaleFactor;
        var contacts = new Dictionary<uint, double>();
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);

        for (double at = startsAt; ; at = Math.Min(at + SampleSeconds, endsAt))
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, at)) return;
            double fraction = (at - startsAt) / (endsAt - startsAt);
            double angle = center + sign * (2 * fraction - 1) * SweepHalfRadians;
            var cone = (Math.Cos(angle), Math.Sin(angle));
            bool Inside((int X, int Y) point) => GroundSlamWave.Covers(cone, origin, point, ConeHalfDegrees, range)
                && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(origin, point, sight, 1));

            foreach (var peer in instance.PlayersExcept(player.Id).Prepend(player))
                if (ReferenceEquals(peer.Instance, instance))
                    await ArenaHazards.Hit(peer, id, monster, attack, Inside, Current,
                        1, true, true, target =>
                        {
                            if (at < contacts.GetValueOrDefault(target)) return false;
                            contacts[target] = at + ContactDelay;
                            return true;
                        });

            if (at >= endsAt) return;
        }
    }
}
