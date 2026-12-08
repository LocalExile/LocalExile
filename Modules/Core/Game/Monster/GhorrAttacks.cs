using GameServer.Core;
using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using static Game;
using static Program;

internal static class GhorrAttacks
{
    internal const int Grab = 8246, Field = 12158, FieldTrigger = 12162, FieldSummon = 12161;
    internal const int MortarCast = 12159, MortarShot = 12157;
    internal const double FieldSeconds = 4.680;
    const int TentacleSlam = 12079;
    const ushort GraspingHooks = 1964;
    const double NativeGrabSeconds = 1.5;
    const double FirstExtension = .408896, FullExtension = .706231, RetractionEnd = 1.339300;
    internal static double GrabReach => 496.087 / WorldUnits.PerCell;

    static readonly IReadOnlyDictionary<uint, int> HookSlow = new Dictionary<uint, int>
    {
        // The buff defines the final movement stat; its magnitude is not stored in the skill rows.
        [Stat.HellscapeTentacleGrabMovementSpeedPlusPctFinal] = -80,
    };

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 9398 && effect is Grab or Field or MortarCast;

    internal static MonsterAttack? MortarPayload(Player player, MonsterCatalog.Variety variety, byte level, ushort skillId)
    {
        const string art = "Metadata/Projectiles/HellscapeFleshBossMortar";
        if (SkillsFor(player).Projectile(art) is not { } projectile) return null;
        var shot = new SkillCatalog.MonsterProjectileInfo(art, projectile.Speed, true, 2) { AreaRadius = 11 };
        return MonsterDirectedAttacks.HellscapeProjectile(player, variety, level, MortarShot, skillId, shot, 75);
    }

    internal static async Task RunMortar(Player player, uint id, SpawnedMonster monster, int action, double startsAt,
        double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        var payload = monster.Kit.FirstOrDefault(skill => skill.Effect == MortarShot)?.Attack;
        if (payload?.Projectile is not { } shot) return;
        (double Time, ContactPoint Mouth)[] keys =
        [
            (2.07095, new(-.027f, -19.59f, -74.355f)), (2.08772, new(-.027f, -19.59f, -74.355f)),
            (2.10966, new(-.027f, -19.59f, -74.355f)), (2.12902, new(-.027f, -19.59f, -74.355f)),
            (2.15095, new(-.027f, -19.59f, -74.355f)), (2.17418, new(-.027f, -19.59f, -74.355f)),
            (2.19731, new(1.855f, -13.387f, -75.145f)), (2.22183, new(1.855f, -13.387f, -75.145f)),
            (2.24566, new(.88f, -19.306f, -84.658f)), (2.26760, new(.88f, -19.306f, -84.658f)),
            (2.29660, new(.957f, -17.686f, -83.33f)), (2.31466, new(.957f, -17.686f, -83.33f)),
        ];
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double direct = ArenaHazards.Distance(origin, aim);
        for (int index = 0; index < keys.Length; index++)
        {
            var (key, mouth) = keys[index];
            double fraction = key / 3;
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            double angle = facing + (-20 + 40.0 * (index % 4) / 3) * Math.PI / 180;
            double distance = Math.Clamp(direct + 15 * (index / 4 - 1), 15, payload.Range);
            var target = ((int)Math.Round(origin.X + Math.Cos(angle) * distance),
                (int)Math.Round(origin.Y + Math.Sin(angle) * distance));
            var lob = payload with { Release = new("vomit_01", fraction, mouth, false) };
            LaunchMonsterProjectile(player, id, monster, lob, shot, action, orderedAim: target, sequence: sequence);
        }
    }

    internal static async Task RunField(Player player, uint id, SpawnedMonster monster, int action,
        double startsAt, double duration, (int X, int Y) aim)
    {
        var recipe = MonsterSummonOf(SkillsFor(player), FieldSummon, monster.Level);
        if (recipe is not { Count: 1 } || Monsters.Find(recipe.Variety.ToString()) is not { Supported: true } variety) return;

        var instance = player.Instance;
        bool Current() => MonsterActionCurrent(player, id, monster, action) && ReferenceEquals(player.Instance, instance);
        var tentacles = new HashSet<uint>();
        var sites = new HashSet<(int X, int Y)>();
        var strikes = new List<Task>();
        var strike = BossKits.AttackFor(player, variety, monster.Level, TentacleSlam, SkillCatalog.FirstSkillId) with
        {
            Effect = TentacleSlam, Projectile = null, AreaHitsAllPlayers = true,
        };

        await SetMonsterStateAsync(player, id, monster, "tentacle_field", 1);
        try
        {
            const int pulses = 6;
            for (int pulse = 0; pulse < pulses; pulse++)
            {
                double time = startsAt + duration * (pulse + 1) / 8;
                if (!await WaitMonsterActionTime(player, id, monster, action, time)) return;
                double angle = pulse * Math.Tau / pulses;
                double radius = pulse % 2 == 0 ? 18 : 25;
                var contact = ((int)Math.Round(aim.X + Math.Cos(angle) * radius), (int)Math.Round(aim.Y + Math.Sin(angle) * radius));
                var at = CampaignBossHelpers.WalkableNear(player, contact);
                if (player.Barrier.Contains(at) || !sites.Add(at)) continue;
                SpawnedMonster? child = null;
                uint childId = await SpawnMonster(player, variety, monster.Level, MonsterRarity.Normal, at.X, at.Y,
                    log: false, instanceOwned: true, ownedCurrent: Current, extraKit: [new(TentacleSlam, strike, 0)],
                    owned: (objectId, tentacle) =>
                    {
                        tentacle.NoRewards = true;
                        tentacle.SummonerId = id;
                        tentacle.ScriptHeld = true;
                        tentacles.Add(objectId);
                        child = tentacle;
                    });
                if (childId != 0 && child is not null && Current())
                    strikes.Add(Strike(childId, child, at));
            }
            await WaitMonsterActionTime(player, id, monster, action, startsAt + duration);
        }
        finally
        {
            try { await Task.WhenAll(strikes); }
            finally
            {
                if (ReferenceEquals(player.Instance, instance))
                {
                    await SetMonsterStateAsync(player, id, monster, "tentacle_field", 0);
                    await CampaignBossHelpers.RetireMonsters(player, tentacles);
                }
            }
        }

        async Task Strike(uint childId, SpawnedMonster child, (int X, int Y) at)
        {
            bool Live() => Current() && !child.Dead && MonsterPresent(player, childId, child);
            if (!Live() || child.Kit.FirstOrDefault(entry => entry.Effect == TentacleSlam) is not { } entry) return;
            ushort sequence = player.NextActionSequence();
            await SendWorldRecord(player, childId, InstanceProtocol.ActionStartedNow(childId, at.X, at.Y, aim.X, aim.Y,
                entry.Attack.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: 0), null, still: Live);
            if (!await WaitMonsterActionTime(player, id, monster, action, AreaTime(player) + 1.03143) || !Live()) return;
            var direction = GroundSlamWave.Direction(at, aim);
            bool Inside((int X, int Y) spot)
            {
                double x = spot.X - at.X, y = spot.Y - at.Y;
                double along = x * direction.X + y * direction.Y;
                return along >= 0 && along <= 29 && Math.Abs(x * direction.Y - y * direction.X) <= 9;
            }
            var hit = strike with { Damage = child.Effects.Hit(strike.Damage, child.Level, strike.SkillPhysicalToCold) };
            await Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance))
                .Select(peer => ArenaHazards.Hit(peer, childId, child, hit, Inside, Live)));
        }
    }

    internal static async Task GrabWithHooks(Player player, uint id, SpawnedMonster monster, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim)
    {
        var instance = player.Instance;
        var direction = GroundSlamWave.Direction(origin, aim);
        var grabbed = new HashSet<Player>();
        object holder = new();
        double At(double key) => startsAt + duration * key / NativeGrabSeconds;
        int Floor(int x, int y) => x >= 0 && y >= 0 && x < player.Layout.GridW && y < player.Layout.GridH
            && player.Layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y)) ? 1 : 0;

        try
        {
            const int intervals = 5;
            for (int step = 1; step <= intervals; step++)
            {
                double progress = step / (double)intervals;
                if (!await WaitMonsterActionTime(player, id, monster, action, At(FirstExtension + (FullExtension - FirstExtension) * progress))) return;
                double reach = (23.0397 / WorldUnits.PerCell) * (1 - progress) + GrabReach * progress;
                foreach (var peer in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                {
                    if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)
                        || !ReferenceEquals(peer.Instance, instance) || grabbed.Contains(peer)) continue;
                    var point = peer.Walk.Position(AreaTime(peer));
                    double dx = point.X - origin.X, dy = point.Y - origin.Y;
                    double along = dx * direction.X + dy * direction.Y;
                    if (along < 0 || along > reach || Math.Abs(dx * direction.Y - dy * direction.X) > 3
                        || ClientPathfinder.LineBelow(origin, point, Floor, 1)) continue;
                    grabbed.Add(peer);
                    await HoldPlayerDebuff(peer, holder, GraspingHooks, id, HookSlow);
                }
            }
            await WaitMonsterActionTime(player, id, monster, action, At(RetractionEnd));
        }
        finally
        {
            await Task.WhenAll(grabbed.Select(peer => ReleasePlayerDebuff(peer, holder)));
        }
    }
}
