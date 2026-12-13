using GameServer.Core;
using GameServer.Core.World;
using static Game;

static class NapuatziSpectralVipers
{
    const int Cast = 10114;
    internal const int Summon = 10743;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7816 && effect == Cast;

    internal static MonsterAttack? Build(Player player, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        var catalog = SkillsFor(player);
        var summon = catalog.MonsterSummon(Summon, catalog.MaxLevelAt(Summon, level));
        if (summon is null) return null;
        return BossKits.AttackFor(player, variety, level, Cast, skill) with
        {
            Effect = Cast, Damage = DamagePacket.Empty, Seconds = 1.67, Range = 55,
            Spell = true, CannotBeStunnedDuringAction = true, Summon = summon with { KeepsAttack = true },
        };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, SkillCatalog.MonsterSummonInfo vipers,
        int action, (int X, int Y) aim, double start, double seconds)
    {
        if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * (.920193 / 1.67))) return;
        var trigger = ClientTables.TableOrNull("GeometryTrigger")?.Row(27);
        if (trigger?.Int("Id") != 29 || trigger?.Int("GrantedEffect") != Summon) return;
        var instance = player.Instance;
        var area = player.Area;
        var center = boss.Walk.Position(AreaTime(player));
        double heading = Math.Atan2(aim.Y - center.Y, aim.X - center.X);
        int count = Math.Clamp(trigger?.Int("__col5") ?? 4, 1, 8);
        double radius = trigger?.Int("__col7") ?? 30;
        double interval = (trigger?.Int("__col4") ?? 500) / 1000d;
        for (int i = 0; i < count; i++)
        {
            double angle = heading + i * Math.Tau / count;
            var at = (X: center.X + (int)Math.Round(radius * Math.Cos(angle)),
                Y: center.Y + (int)Math.Round(radius * Math.Sin(angle)));
            if (i == 0) await Spawn(at);
            else StagedAttack.After(player, i * interval, () => Spawn(at));
        }

        Task Spawn((int X, int Y) at)
        {
            bool Present(Player p) => ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area)
                && MonsterPresent(p, id, boss) && !StagedAttack.HeldGeneral(boss);
            var viewer = Present(player) ? player : instance.PlayersExcept(player.Id).FirstOrDefault(Present);
            return viewer is not null && viewer.Layout.WalkableFor(at.X, at.Y, 0) && !viewer.Barrier.Contains(at)
                ? MonsterSummon(viewer, id, boss, vipers, at, onSpawn: null, exactAim: true) : Task.CompletedTask;
        }
    }
}
