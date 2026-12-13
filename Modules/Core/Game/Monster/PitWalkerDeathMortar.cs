using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int PitWalkerDeathMortar = 3947, PitWalkerDeathImpact = 7753;
    static readonly (double Time, float X, float Y)[] PitWalkerDeathReleases =
    [
        (1.007669, 10.8890f, 9.12575f), (1.099694, 10.8890f, 9.12575f), (1.159510, 10.8890f, 9.12575f),
        (1.228528, -10.0810f, 9.12575f), (1.311351, -10.0810f, 16.50938f),
    ];

    static bool PitWalkerCorpsePresent(Player player, uint id, SpawnedMonster walker) =>
        CurrentGameWork && !player.Closed && !player.LeavingArea && player.PendingTransfer is null
        && walker.Dead && !walker.CorpseConsumed && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), walker);

    internal static async Task LaunchPitWalkerDeathMortar(Player player, uint id, SpawnedMonster walker, (int X, int Y) at)
    {
        if (walker.Variety is not { Row: 10658 } variety
            || SkillsFor(player).Projectile("Metadata/Projectiles/PaleWalkerProjectile") is not { } art) return;
        var area = player.Area;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Area, area) && PitWalkerCorpsePresent(player, id, walker);
        if (!Current()) return;

        // The ACT lists both deaths at equal weight. Decide once for all recipients, then arm only the soul clip's events.
        bool soul = AreaRng(player).Next(2) == 0;
        double started = AreaTime(player);
        await SendWorldRecord(player, id, InstanceProtocol.AnimationUpdate(id, 0, soul ? 13u : 7u, 1), null, Current);
        if (!soul || !Current()) return;

        const string impactArt = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/PaleWalker01/abyss_crystal_explosion.ao";
        var shell = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, true, 2) { LandingArt = impactArt };
        var attack = BossKits.AttackFor(player, variety, walker.Level, PitWalkerDeathMortar, 0x4000)
            with { Effect = PitWalkerDeathMortar, Projectile = shell };
        ushort sequence = walker.NextSequence();
        for (int i = 0; i < PitWalkerDeathReleases.Length; ++i)
        {
            int slot = i;
            var beat = PitWalkerDeathReleases[i];
            double due = player.Connection.LockstepClient ? LockstepShotAt(started, beat.Time) : started + beat.Time;
            StagedAttack.After(player, Math.Max(0, due - AreaTime(player)), () =>
            {
                if (StagedAttack.Viewer(player, instance, area) is not { } viewer
                    || !PitWalkerCorpsePresent(viewer, id, walker)) return Task.CompletedTask;
                var session = ProjectilesFor(viewer);
                session.Advance();
                session.Schedule(ProjectileRuntime.Time(due), () => PitWalkerCorpsePresent(viewer, id, walker), () =>
                {
                    double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                    var target = at;
                    double nearest = double.PositiveInfinity;
                    foreach (var peer in instance.PlayersSnapshot)
                    {
                        if (!StagedAttack.Eligible(peer, instance) || !ReferenceEquals(peer.Area, area)) continue;
                        var position = peer.Walk.Position(now);
                        double distance = Dist(at, position);
                        if (distance >= nearest) continue;
                        nearest = distance;
                        target = position;
                    }
                    var forward = GroundSlamWave.Direction(at, target);
                    var point = new ContactPoint(beat.X, beat.Y, -286.99805f).Scaled(variety.ModelScale);
                    var muzzle = (at.X + (int)Math.Round(forward.X * point.ForwardCells - forward.Y * point.X / WorldUnits.PerCell),
                        at.Y + (int)Math.Round(forward.Y * point.ForwardCells + forward.X * point.X / WorldUnits.PerCell));
                    double fan = (slot - (PitWalkerDeathReleases.Length - 1) / 2d) * 4;
                    var aim = (target.X - (int)Math.Round(forward.Y * fan), target.Y + (int)Math.Round(forward.X * fan));
                    return MonsterProjectileUse(session, id, walker,
                        attack with { Release = new("death_soul_01", beat.Time / 3, point, false) },
                        shell, walker.ActionGeneration, orderedAim: aim, sequence: sequence, releasedFrom: muzzle);
                });
                return Task.CompletedTask;
            });
        }
    }
}
