using GameServer.Core.World;
using GameServer.Core;
using static Game;

static class OmniphobiaVomit
{
    public const int Cast = 10161, Mortar = 4496;
    const int Impact = 7082;
    static readonly double[] Contacts = [2.195730, 2.259280, 2.329400, 2.388570, 2.452120, 2.520050, 2.581400];

    public static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8444 && effect is Cast or Mortar or Impact;

    public static async Task Play(Player player, uint id, SpawnedMonster boss, int action, (int X, int Y) from,
        (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var geometry = ClientTables.TableOrNull("GeometryTrigger")?.Row(137);
        if (geometry is not { } values || values.Int("Id") != 155 || values.Int("GrantedEffect") != Mortar
            || boss.Kit.FirstOrDefault(skill => skill.Effect == Mortar)?.Attack is not { Projectile: { } shot } payload) return;
        int count = Math.Clamp(values.Int("__col3"), 1, Contacts.Length);
        double range = Math.Max(15, values.Int("__col7")), spread = values.Int("__col8") * Math.PI / 180;
        double clock = seconds / 3, facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double length = Math.Clamp(Dist(from, aim), 15, range);
        for (int i = 0; i < count; i++)
        {
            double release = start + Contacts[i] * clock;
            if (!await WaitMonsterActionTime(player, id, boss, action, release)) return;
            double offset = count == 1 ? 0 : (i / (count - 1d) - .5) * spread;
            double dx = Math.Cos(facing + offset), dy = Math.Sin(facing + offset);
            var at = boss.Walk.Position(release);
            double right = -6.42958 / WorldUnits.PerCell, forward = 30.9408 / WorldUnits.PerCell;
            var muzzle = (X: at.X + (int)Math.Round(forward * dx + right * dy),
                Y: at.Y + (int)Math.Round(forward * dy - right * dx));
            var target = (X: muzzle.X + (int)Math.Round(dx * length), Y: muzzle.Y + (int)Math.Round(dy * length));
            var wave = payload with { Release = new("vomit_01", Contacts[i] / 3, new ContactPoint(0, 0, -132.625f), false) };
            LaunchMonsterProjectile(player, id, boss, wave, shot, action, target, sequence: sequence, releasedFrom: muzzle);
        }
    }

    public static async Task Land(Player player, uint id, SpawnedMonster boss, MonsterAttack projectile, (int X, int Y) at, ushort sequence)
    {
        var instance = player.Instance;
        if (!instance.World.MonsterOrigins.ContainsKey(id) || boss.Dead) return;
        var geometry = ClientTables.TableOrNull("GeometryAttack")?.Row(413);
        if (geometry is not { } values) return;
        int row = values.Int("BuffDefinition"), slow = values.Ints("BuffValues").FirstOrDefault();
        if (row <= 0 || slow <= 0) return;
        double duration = GolemData.Skill(SkillsFor(player), Impact, boss.Level).Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        var debuff = new MonsterDebuffSpec((ushort)row, new Dictionary<uint, int> { [Stat.MovementVelocityPlusPct] = -slow }, duration);
        var impact = projectile with
        {
            Effect = Impact, Damage = DamagePacket.Empty, Projectile = null, Debuffs = [debuff], Ground = null
        };
        foreach (var peer in player.Frames.Players())
            await MonsterDetachedAreaHit(peer, id, boss, impact, at, values.Int("__col6") * boss.Effects.AreaScaleFactor,
                sequence, () => ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea && peer.Connection.PlayerSent);
    }
}
