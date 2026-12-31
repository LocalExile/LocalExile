using GameServer.Core.World;

public static partial class Game
{
    // What a landed strike splashes, fixed when it lands: the attack as struck, the radius, the area and the cell.
    sealed record MeleeSplashStrike(InstanceState? Instance, GameArea Area, uint Id, SpawnedMonster Monster,
        MonsterAttack Attack, int Radius, (int X, int Y) Centre, uint Struck, ushort Sequence)
    {
        public bool Blocked { get; private set; }
        public void MarkBlocked() => Blocked = true;
    }

    // Settings' own gate, asked without a lambda: the Settings call below allocates one, so it must
    // only run when the monster has one of these stats.
    static bool HasMonsterSplash(SpawnedMonster m) =>
        m.Effects[Stat.MeleeSplash] != 0
        || m.Effects[Stat.SupportMeleeSplashDamagePlusPctFinalForSplash] != 0
        || m.Effects[Stat.SlayerAscendancyMeleeSplashDamagePlusPctFinalForSplash] != 0
        || m.Effects[Stat.TinctureApplied] != 0 && m.Effects[Stat.MeleeSplashWithTincturedWeapons] != 0;

    // A monster's melee_splash (MonsterMeleeSplash1): its melee strike also hits what stands around the one it struck,
    // at the Melee Splash radius (MeleeSplash, 14 units grown by the monster's area stats). Null without the stat,
    // or for
    // an attack that is not a single-target melee strike. Build it before the strike is committed: thorns or reflection
    // can kill the attacker there, and a landed strike still splashes.
    static MeleeSplashStrike? MonsterSplashStrike(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        (int X, int Y) centre, uint struck, ushort sequence) =>
        a.Spell || a.Secondary || a.Ranged || a.Projectile is not null || a.AreaRadius > 0 || a.Damage.IsZero
            || !HasMonsterSplash(m)
            ? null
            : BuildMonsterSplashStrike(player, id, m, a, centre, struck, sequence);

    static MeleeSplashStrike? BuildMonsterSplashStrike(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        (int X, int Y) centre, uint struck, ushort sequence) =>
        MeleeSplash.Settings(key => m.Effects[key]) is { } splash
            ? new(player.Instance, player.Area, id, m, a with { Ground = null, Damage = a.Damage.Scale(splash.More) },
                splash.Radius, centre, struck, sequence)
            : null;

    // A strike on a minion, companion or Rampage weapon lands inside its locked transition; the splash is sent
    // after it.
    // As on a player, a blocked strike does not splash, a partly blocked one included.
    // The null strike is taken out here, capturing nothing; the lambda lives in the inner method.
    static void QueueMonsterMeleeSplash(Player player, MeleeSplashStrike? strike)
    {
        if (strike is not null) QueueMonsterMeleeSplashFor(player, strike);
    }

    static void QueueMonsterMeleeSplashFor(Player player, MeleeSplashStrike strike) =>
        MonsterAreaAfter(player, strike.Area, 0, () => SendMonsterMeleeSplash(player, strike));

    // The null strike is taken out here, capturing nothing; the lambdas live in the inner method.
    static async Task MonsterMeleeSplash(Player player, MeleeSplashStrike? strike)
    {
        if (strike is not null) await SendMonsterMeleeSplash(player, strike);
    }

    // Every player of the strike's area with their minions, but never the struck one again.
    static async Task SendMonsterMeleeSplash(Player player, MeleeSplashStrike strike)
    {
        var (instance, area, id, m, attack, radius, centre, struck, sequence) = strike;
        // Liveness from the captured instance/area/monster only: the striking player may have left.
        bool Still() => CurrentGameRules
            && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
        if (!Still() || instance is null) return;
        foreach (var peer in AreaPlayersIn(instance, area))
        {
            // Re-checked inside the loop: an earlier peer's await may have moved this one.
            if (peer.Closed || peer.LeavingArea || !ReferenceEquals(peer.Instance, instance)
                || !ReferenceEquals(peer.Area, area)) continue;
            bool Covers(object target, (int X, int Y) at) =>
                MeleeSplash.InRange(radius, Dist(at, centre),
                    target is SpawnedMonster body ? LivingCollision.Size(body) : LivingCollision.PlayerSize)
                && MeleeArcSight(peer, centre, at);
            bool minionHit = false;
            void Struck(uint target, (int X, int Y) at) => minionHit |= target != peer.Id;
            try
            {
                if (ReferenceEquals(peer, player) && !player.Closed && !player.LeavingArea)
                {
                    await MonsterDetachedAreaHit(player, id, m, attack, centre, radius, sequence,
                        () => Still() && !player.Closed && !player.LeavingArea
                            && ReferenceEquals(player.Instance, instance)
                            && ReferenceEquals(player.Area, area),
                        pathFrom: null, reaveFrom: null, hitOnce: [struck], covers: Covers, onTargetHit: Struck);
                    if (minionHit) await PublishMinionOutcomes(player);
                }
                else
                {
                    await MonsterPeerAreaHit(peer, area, id, m, attack, centre, radius, sequence, hitOnce: [struck],
                        covers: Covers, onTargetHit: Struck,
                        current: () => CurrentGameRules && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m));
                    if (minionHit && peer.PlayerUpdatesState is PlayerUpdatesState updates)
                        await AsPlayer(peer, updates, () => PublishMinionOutcomes(peer));
                }
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(peer, ex)) { }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Console.WriteLine($"[gateway] {peer.Connection.Remote} monster splash hit failed: "
                    + GameServer.Core.Diagnostics.ServerLog.Describe(ex));
            }
        }
    }
}
