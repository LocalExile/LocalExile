using GameServer.Core;
using GameServer.Core.World;
using static Game;

static class OmniphobiaMelee
{
    const int Sweep = 8129, MultiSlam = 8130, GroundSlam = 8131;
    sealed record Contact(double Seconds, int Effect, int Geometry, double Right, double Forward);
    // Rig coordinates are right and forward in world units, with contact times in seconds.
    static readonly Contact[] SweepContacts = [new(.87659, 9299, 421, 0, 54.415)];
    static readonly Contact[] MultiContacts =
    [
        new(.677019, 9297, 417, 0, 338.730), new(1.504170, 9297, 417, 0, 338.730),
        new(2.769820, 9297, 417, 0, 338.730), new(3.022020, 9298, 418, 0, 338.730)
    ];
    static readonly Contact[] GroundContacts =
    [
        new(.834752, 9294, 414, 40.5624, 262.585), new(1.867660, 9295, 415, -14.7748, 310.491)
    ];

    public static bool IsCast(int effect) => effect is Sweep or MultiSlam or GroundSlam;
    public static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8444 && (IsCast(effect) || effect is 9294 or 9295 or 9297 or 9298 or 9299);

    public static async Task Play(Player player, uint id, SpawnedMonster boss, int action, int effect,
        (int X, int Y) origin, (int X, int Y) aim, double start, double duration, ushort sequence)
    {
        var catalog = SkillsFor(player);
        double clock = duration / Math.Max(.01, catalog.CastTimeMs(effect) / 1000d);
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double ux = Math.Cos(facing), uy = Math.Sin(facing);
        (int X, int Y) Offset((int X, int Y) from, double right, double forward) =>
            (from.X + (int)Math.Round((forward * ux + right * uy) / WorldUnits.PerCell),
             from.Y + (int)Math.Round((forward * uy - right * ux) / WorldUnits.PerCell));

        if (effect is Sweep or GroundSlam)
        {
            double moveStart = effect == Sweep ? .333 : .633;
            double moveEnd = effect == Sweep ? .833 : 1.699;
            if (!await WaitMonsterActionTime(player, id, boss, action, start + moveStart * clock)) return;
            await SendMonsterAction(player, id, boss, action, () =>
            {
                double now = AreaTime(player);
                var from = boss.Walk.Position(now);
                var to = from;
                int size = Math.Max(0, LivingCollision.Size(boss));
                foreach (var cell in ClientPathfinder.Line(from, Offset(from, 0, effect == Sweep ? 189.225 : 194.119)).Skip(1))
                {
                    if (!player.Layout.WalkableFor(cell.X, cell.Y, size) || player.Barrier.Contains(cell)) break;
                    to = cell;
                }
                if (to != from) boss.Walk.Slide(to.X, to.Y, (moveEnd - moveStart) * clock, now);
                return null;
            });
        }

        var contacts = effect == Sweep ? SweepContacts : effect == MultiSlam ? MultiContacts : GroundContacts;
        foreach (var contact in contacts)
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, start + contact.Seconds * clock)) return;
            if (boss.Kit.FirstOrDefault(skill => skill.Effect == contact.Effect) is not { } child
                || ClientTables.TableOrNull("GeometryAttack")?.Row(contact.Geometry) is not { } row) continue;
            var from = boss.Walk.Position(AreaTime(player));
            var at = Offset(from, contact.Right, contact.Forward);
            var hit = child.Attack;
            if (row.Ints("__col36").FirstOrDefault() is > 0 and var angle)
                hit = hit with { AreaCone = new(ux, uy, Math.Cos(angle * Math.PI / 360), Knockback: false) };
            double scale = boss.Effects.AreaScaleFactor;
            hit = hit with { AreaInnerRadius = row.Int("__col7") * scale };
            await MonsterAreaHit(player, id, boss, hit, action, at, row.Int("__col6") * scale, sequence);
        }
    }
}
