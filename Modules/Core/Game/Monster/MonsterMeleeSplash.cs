using GameServer.Core.World;

public static partial class Game
{
    // What a landed strike splashes, fixed when it lands: the attack as struck, the radius, the area and the cell.
    sealed record MeleeSplashStrike(GameArea Area, uint Id, SpawnedMonster Monster, MonsterAttack Attack, int Radius,
        (int X, int Y) Centre, uint Struck, ushort Sequence);

    // A monster's melee_splash (MonsterMeleeSplash1): its melee strike also hits what stands around the one it struck,
    // at the Melee Splash radius (MeleeSplash, 14 units grown by the monster's area stats). Null without the stat,
    // or for
    // an attack that is not a single-target melee strike. Build it before the strike is committed: thorns or reflection
    // can kill the attacker there, and a landed strike still splashes.
    static MeleeSplashStrike? MonsterSplashStrike(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        (int X, int Y) centre, uint struck, ushort sequence) =>
        a.Spell || a.Secondary || a.Ranged || a.Projectile is not null || a.AreaRadius > 0 || a.Damage.IsZero
            || MeleeSplash.Settings(key => m.Effects[key]) is not { } splash
            ? null
            : new(player.Area, id, m, a with { Ground = null, Damage = a.Damage.Scale(splash.More) }, splash.Radius,
                centre, struck, sequence);

    // A strike on a minion, companion or Rampage weapon lands inside its locked transition; the splash is sent
    // after it.
    // As on a player, a blocked strike does not splash, a partly blocked one included.
    static void QueueMonsterMeleeSplash(Player player, MeleeSplashStrike? strike)
    {
        if (strike is not null) ProjectilesFor(player).Enqueue(() => MonsterMeleeSplash(player, strike));
    }

    // Every player of the strike's area with their minions, but never the struck one again.
    static async Task MonsterMeleeSplash(Player player, MeleeSplashStrike? strike)
    {
        if (strike is not var (area, id, m, attack, radius, centre, struck, sequence)) return;
        bool Still() => CurrentGameWork && ReferenceEquals(player.Area, area)
            && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
        if (!Still()) return;
        bool Covers(object target, (int X, int Y) at) =>
            MeleeSplash.InRange(radius, Dist(at, centre),
                target is SpawnedMonster body ? LivingCollision.Size(body) : LivingCollision.PlayerSize)
            && MeleeArcSight(player, centre, at);
        foreach (var peer in AreaPlayers(player).ToArray())
        {
            bool minionHit = false;
            void Struck(uint target, (int X, int Y) at) => minionHit |= target != peer.Id;
            try
            {
                if (ReferenceEquals(peer, player) && !player.Closed && !player.LeavingArea)
                    await MonsterDetachedAreaHit(player, id, m, attack, centre, radius, sequence,
                        () => Still() && !player.Closed && !player.LeavingArea,
                        pathFrom: null, reaveFrom: null, hitOnce: [struck], covers: Covers, onTargetHit: Struck);
                else
                    await MonsterPeerAreaHit(peer, area, id, m, attack, centre, radius, sequence, hitOnce: [struck],
                        covers: Covers, onTargetHit: Struck,
                        current: () => CurrentGameWork && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m));
                if (minionHit) await PublishMinionOutcomes(peer);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException
                or InvalidOperationException or OperationCanceledException) { }
            catch (Exception ex) { Console.WriteLine($"[gateway] {peer.Connection.Remote} monster splash hit failed: "
                + GameServer.Core.Diagnostics.ServerLog.Describe(ex)); }
        }
    }
}
