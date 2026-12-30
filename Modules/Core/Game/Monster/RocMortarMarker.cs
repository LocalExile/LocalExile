using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class RocMortarMarker
{
    internal const int Mortar = 10720, Arrow = 10721;
    const int Blast = 10722, SpawnMarker = 10723;
    const double ArrowDelay = .303030, Impact = .576295;
    const string ObjectType = "Metadata/Projectiles/LegionSergeantMortarObject";

    internal static bool IsPayload(int effect) => effect is Arrow or Blast or SpawnMarker;

    internal static void Release(Player player, uint id, SpawnedMonster sentinel, MonsterAttack parent, int action,
        (int X, int Y)? aim, double releaseAt, ushort sequence, (int X, int Y)? origin)
    {
        var row = ClientTables.TableOrNull("MonsterMortar")?.Row(87);
        if (row is not { } mortar || mortar.Int("Id") != 87
            || ClientTables.TableOrNull("Projectiles")?.Row(mortar.Int("Projectile")) is not { } projectile
            || projectile.TextOrNull("Id") is not { } metadata) return;
        var arrow = new SkillCatalog.MonsterProjectileInfo(metadata, projectile.Int("ProjectileSpeed"), true,
            projectile.Int("CollisionRadius"));
        var attack = parent with { Effect = Arrow, Damage = DamagePacket.Empty, Projectile = arrow };
        LaunchMonsterProjectile(player, id, sentinel, attack, arrow, action, aim, releaseAt + ArrowDelay, sequence,
            releasedFrom: origin);
    }

    internal static async Task Land(Player player, GameArea area, uint id, SpawnedMonster sentinel,
        ProjectileVector stop,
        ProjectileVector released)
    {
        (int X, int Y) at = ((int)Math.Round(stop.X), (int)Math.Round(stop.Y));
        var spawn = ClientTables.TableOrNull("SpawnObject")?.Row(25);
        if (spawn is not { } definition || definition.Int("Id") != 27 || !definition.Ints("MiscObjects").Contains(305)
            || ClientTables.TableOrNull("MiscObjects")?.Row(305)?.TextOrNull("EffectVirtualPath") != ObjectType
            || ClientTables.TableOrNull("GeometryAttack")?.Row(264) is not { } shape
            || sentinel.Variety is not { } variety) return;
        var instance = player.Instance;
        if (StagedAttack.Viewer(player, instance, area) is not { } viewer || !MonsterPresent(viewer, id, sentinel)) return;

        var visuals = new List<CampaignBossHelpers.TimedEffect>();
        uint marker = 0;
        int transition = -1;
        if (QuestObjectTypes.Find(ObjectType) is { } type && QuestObject.CanSerialize(type.Components))
        {
            transition = QuestObject.TransitionableIndex(type.Components);
            uint entity = viewer.TakeObjectId();
            var body = new QuestObject(at.X, at.Y, type.Components);
            if (await SendWorldCreate(viewer, entity, () => InstanceEntities.CreateObject(entity,
                InstanceEntities.ObjectTypeHash(ObjectType), body.Blob()), null, wake: true, awaitBirth: false))
                marker = entity;
        }
        if (marker == 0)
            await CampaignBossHelpers.SpawnTimedEffect(viewer, visuals, at,
                "Metadata/Effects/Spells/monsters_effects/League_Legion/Maraketh/proj_combo_mortar.ao",
                AreaTime(viewer) + Impact);

        var hit = BossKits.TriggeredHit(viewer, sentinel, variety, Blast);
        double radius = shape.Int("__col6") * sentinel.Effects.AreaScaleFactor;
        var cleanup = new StagedAttack(area, world =>
        {
            if (marker != 0) ArenaHazards.RetireObjects(world, [marker]);
            ArenaHazards.RetireObjects(world, [.. visuals.Select(effect => effect.Id)]);
        });
        StagedAttack.After(viewer, Impact, async () =>
        {
            if (StagedAttack.Viewer(player, instance, area) is not { } observer || !MonsterPresent(observer, id, sentinel))
            {
                cleanup.Dispose();
                return;
            }
            cleanup.ExpireAfter(observer, .3);
            if (marker != 0 && transition is >= 0 and <= byte.MaxValue)
                await SendWorldRecord(observer, marker, InstanceEntities.TransitionableUpdate(marker, (byte)transition, 2), null);
            int animation = shape.Ints("Animation").FirstOrDefault();
            if (ClientTables.TableOrNull("MiscAnimated")?.Row(animation)?.TextOrNull("AOFile") is { } model)
                await CampaignBossHelpers.SpawnTimedEffect(observer, visuals, at, model, AreaTime(observer) + .3);
            var flight = stop - released;
            var from = LobbedBurstFrom(observer, stop, flight.Unit, flight.Length);
            await StagedAttack.HitPlayers(instance, id, sentinel, hit,
                point => ArenaHazards.Distance(point, at) <= radius && LobbedBurstReaches(observer, from, point),
                () => MonsterPresent(observer, id, sentinel));
        });
    }
}
