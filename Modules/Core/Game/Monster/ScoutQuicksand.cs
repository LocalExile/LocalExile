using GameServer.Core;
using static Game;

internal static class ScoutQuicksand
{
    const int Snipe = 10081, Sand = 8840, Explosion = 9253;
    const double Contact = 1.350540;
    static readonly Dictionary<uint, int> Slow = new() { [Stat.BaseMovementVelocityPlusPct] = -38 };

    internal static bool IsPayload(int effect) => effect is Sand or Explosion;

    internal static bool Handles(SpawnedMonster monster, int? effect) =>
        monster.Variety?.Row == 7738 && effect == Snipe;

    internal static async Task Play(Player player, uint id, SpawnedMonster scout, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo projectile, int action, (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var kind = GroundKindOf("Quicksand");
        var catalog = SkillsFor(player);
        double duration = GolemData.Skill(catalog, Sand, scout.Level).Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        var at = player.Layout.Near(aim);
        if (kind is { ArtCells: > 0 } && duration > 0)
            await PlaceHostileGround(player, id, kind with { BuffRow = 946 }, Slow, at, kind.ArtCells, duration);
        var clip = catalog.MonsterContactPool(scout.Variety!.Id, "snipe")?
            .FirstOrDefault(entry => entry.Animation == "snipe_01");
        double nominal = (clip?.LengthMs ?? 0) / 1000d;
        double release = nominal >= Contact ? seconds * Contact / nominal : Math.Min(Contact, seconds);
        if (await WaitMonsterActionTime(player, id, scout, action, start + release))
            LaunchMonsterProjectile(player, id, scout, attack, projectile, action, orderedAim: at, sequence: sequence);
    }

    internal static async Task Land(Player player, GameArea area, uint id, SpawnedMonster scout,
        (int X, int Y) at, (int X, int Y) target)
    {
        if (ArenaHazards.Distance(at, target) > 2 || scout.Variety is not { } variety
            || ClientTables.TableOrNull("GeometryAttack")?.Row(222) is not { } shape
            || shape.Int("Id") != 222) return;
        var instance = player.Instance;
        bool Present(Player peer) => !peer.Closed && !peer.LeavingArea
            && ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area);
        IEnumerable<Player> Viewers() => instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present);
        if (Viewers().FirstOrDefault() is not { } viewer || !MonsterPresent(viewer, id, scout)) return;

        var hit = BossKits.AttackFor(viewer, variety, scout.Level, Explosion, 0) with { Effect = Explosion };
        double radius = shape.Int("__col6") * scout.Effects.AreaScaleFactor;
        foreach (var peer in Viewers())
            await ArenaHazards.Hit(peer, id, scout, hit, point => ArenaHazards.Distance(point, at) <= radius,
                () => MonsterPresent(viewer, id, scout));

        int art = shape.Ints("Animation").FirstOrDefault();
        if (ClientTables.TableOrNull("MiscAnimated")?.Row(art)?.TextOrNull("AOFile") is not { } model) return;
        var effects = new List<CampaignBossHelpers.TimedEffect>();
        const double visualSeconds = .4;
        await CampaignBossHelpers.SpawnTimedEffect(viewer, effects, at, model, AreaTime(viewer) + visualSeconds);
        SendAfter(viewer, visualSeconds, () => Viewers().FirstOrDefault() is { } observer
            ? CampaignBossHelpers.ClearAllEffects(observer, effects) : Task.CompletedTask);
    }
}
