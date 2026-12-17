using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryHolyHammers = 11074;

    static async Task ReleaseMercenaryHolyHammers(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        int action, ushort sequence, (int X, int Y) from, (int X, int Y) aim)
    {
        var area = player.Area;
        var layout = player.Layout;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryHolyHammers, source.Level).Stats;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + source.Effects[key]);
        double radius = attack.AreaRadius * source.Effects.AreaScaleFactor;
        if (radius <= 0) return;
        bool Present() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, source)
            && !MonsterDamageSuppressed(source, AreaTime(player));
        int Trace(int x, int y) => x < 0 || y < 0 || x >= layout.GridW || y >= layout.GridH
            || player.Barrier.Contains((x, y)) ? 0
            : layout.Sight?.Invoke(x, y) ?? (layout.WalkableFor(x, y, 0) ? 1 : 0);
        bool Clear((int X, int Y) a, (int X, int Y) b) => !ClientPathfinder.LineBelow(a, b, Trace, 1);

        var forward = GroundSlamWave.Direction(from, aim);
        if (forward == default)
            forward = (MathF.Sin(layout.SpawnRotation), -MathF.Cos(layout.SpawnRotation));
        double reach = Math.Max(0, radius - LivingCollision.PlayerSize - 2);
        var intended = (from.X + (int)Math.Floor(forward.X * reach + .5),
            from.Y + (int)Math.Floor(forward.Y * reach + .5));
        var centre = from;
        foreach (var cell in ClientPathfinder.Line(from, intended))
        {
            if (Trace(cell.X, cell.Y) == 0) break;
            centre = cell;
        }

        bool released = false, spent = false;
        await SendWorldRecord(player, id, () =>
        {
            if (Present() && MonsterActionCurrent(player, id, source, action))
            {
                released = true;
                spent = SpendMonsterChargeLocked(area, id, source, ChargeType.Power, AreaTime(player));
            }
            return null;
        });
        if (!released) return;

        int maxCascades = Math.Max(0, Get(Stat.HolyHammersMaximumNumberOfHammerslamCascades));
        int sideCount = spent ? Get(Stat.HolyHammersNumAdditionalHammerslamsIfConsumingPowerCharge) : 0;
        var normal = spent ? attack with
        {
            Damage = attack.Damage.Scale(DamageFactor(Get(Stat.HolyHammersDamagePlusPctFinalIfConsumingPowerCharge))),
        } : attack;
        var first = normal with
        {
            Damage = normal.Damage.Scale(DamageFactor(Get(Stat.HolyHammersDamagePlusPctFinalForInitialHammerInCascade))),
        };
        var step = (X: (int)Math.Floor(forward.X * radius * 1.4), Y: (int)Math.Floor(forward.Y * radius * 1.4));
        var side = (X: -(int)Math.Floor(forward.Y * radius * 1.6), Y: (int)Math.Floor(forward.X * radius * 1.6));

        async Task Cascade((int X, int Y) at, int remaining, MonsterAttack hammer)
        {
            if (!Present()) return;
            var peers = AreaPlayers(player).ToArray();
            var targets = MercenaryCombatTargets(peers, area, source, AreaTime(player)).Select(t => t.Id).ToHashSet();
            var struck = new HashSet<uint>();
            bool landed = false;
            bool Coverage((int X, int Y) position) => Clear(at, position);
            foreach (var peer in peers)
                await MonsterPeerAreaHit(peer, area, id, source, hammer with { AreaHitConfirmed = () => landed = true }, at, radius, sequence,
                    hitOnce: struck, coverage: Coverage, current: Present, targets: targets);
            if (landed && remaining > 0)
            {
                var next = (at.X + step.X, at.Y + step.Y);
                if (Clear(at, next))
                    SendAfter(player, HolyHammerFallSeconds, () => Cascade(next, remaining - 1, normal));
            }
        }

        for (int i = 0; i < sideCount; i++)
        {
            int offset = (i / 2 + 1) * (i % 2 == 0 ? 1 : -1);
            var at = (centre.X + side.X * offset, centre.Y + side.Y * offset);
            if (Clear(centre, at))
                SendAfter(player, HolyHammerFallSeconds, () => Cascade(at, maxCascades, first));
        }
        await Cascade(centre, maxCascades, first);
    }
}
