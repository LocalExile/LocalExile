using GameServer.Core.World;

public static partial class Game
{
    // A monster's melee_splash (MonsterMeleeSplash1): its melee strike also hits what stands around the one it struck,
    // at the Melee Splash radius (MeleeSplash, 14 units grown by the monster's area stats). Null without the stat, or for
    // an attack that is not a single-target melee strike.
    static (int Radius, double More)? MonsterSplash(SpawnedMonster m, MonsterAttack a) =>
        a.Spell || a.Secondary || a.Ranged || a.Projectile is not null || a.AreaRadius > 0 || a.Damage.IsZero
            ? null : MeleeSplash.Settings(key => m.Effects[key]);

    // A strike on a minion or companion lands inside its locked transition; the splash is sent after it.
    static void QueueMonsterMeleeSplash(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        (int X, int Y) centre, uint struck, ushort sequence)
    {
        if (MonsterSplash(m, a) is null) return;
        var area = player.Area;
        ProjectilesFor(player).Enqueue(() => MonsterMeleeSplash(player, area, id, m, a, centre, struck, sequence));
    }

    // The splash of a landed, unblocked strike on `struck` standing at `centre` in `area`: every player of the area with
    // their minions, but never `struck` again.
    static async Task MonsterMeleeSplash(Player player, GameArea area, uint id, SpawnedMonster m, MonsterAttack a,
        (int X, int Y) centre, uint struck, ushort sequence)
    {
        if (MonsterSplash(m, a) is not { } splash || !ReferenceEquals(player.Area, area)) return;
        var attack = a with { Ground = null, Damage = a.Damage.Scale(splash.More) };
        bool Still() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, m);
        bool Covers(object target, (int X, int Y) at) =>
            MeleeSplash.InRange(splash.Radius, Dist(at, centre),
                target is SpawnedMonster body ? LivingCollision.Size(body) : LivingCollision.PlayerSize)
            && MeleeArcSight(player, centre, at);
        foreach (var peer in AreaPlayers(player).ToArray())
        {
            bool minionHit = false;
            void Struck(uint target, (int X, int Y) at) => minionHit |= target != peer.Id;
            if (ReferenceEquals(peer, player))
                await MonsterDetachedAreaHit(player, id, m, attack, centre, splash.Radius, sequence, Still,
                    pathFrom: null, reaveFrom: null, hitOnce: [struck], covers: Covers, onTargetHit: Struck);
            else
                await MonsterPeerAreaHit(peer, area, id, m, attack, centre, splash.Radius, sequence, hitOnce: [struck],
                    covers: Covers, onTargetHit: Struck, current: () => MonsterAreaAlive(area, id, m));
            if (minionHit) await PublishMinionOutcomes(peer);
        }
    }
}
