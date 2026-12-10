using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const string HydraTurretArea = "MapWorldsHydra";
    const string HydraTurretType = "Metadata/Monsters/Hydra/HydraTurret";
    const int HydraTurretEffect = 6012, HydraVariety = 5176, HydraLaneLength = 200;
    const ushort HydraTurretSkill = 0x4000;
    const double HydraTurretContact = 433d / 1166d; // cast_Hydra, DragonTotem/Gold/rig.amd
    static readonly RuleTable<GameArea, List<HydraTurret>> HydraTurrets = new();

    sealed class HydraTurret(SpawnedMonster source, (int X, int Y) from, (int X, int Y) aim)
    {
        public SpawnedMonster Source { get; } = source;
        public (int X, int Y) From { get; } = from;
        public (int X, int Y) Aim { get; } = aim;
        public double Next;
    }

    internal static async Task TickHydraTurrets(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == HydraVariety);
        if (guardian.Value is not { } boss) return;
        bool Current() => CurrentGameWork && ReferenceEquals(player.Area, area) && MonsterPresent(player, guardian.Key, boss);

        if (!Current()) return;
        double now = AreaTime(player);
        var catalog = SkillsFor(player);
        int level = catalog.MonsterEffectLevel(HydraTurretEffect, boss.Level);
        if (catalog.FindByRow(HydraTurretSkill, HydraTurretEffect, level) is not { } skill) return;

        if (!HydraTurrets.TryGetValue(area, out var turrets))
        {
            turrets = HydraTurrets.GetValue(area, _ => []);
            var placements = CampaignBossHelpers.AreaPlacements(player);
            foreach (var spot in placements.Of(HydraTurretType + "1").Concat(placements.Of(HydraTurretType + "2")))
            {
                if (QuestObjectTypes.Find(spot.Type) is not { } type
                    || !MonsterObject.CanSerializeActor(type.Components, haveStateMachine: false)) continue;
                uint id = player.TakeObjectId();
                var actor = new MonsterObject(spot.X, spot.Y, 1, type.Components, Skills: [skill],
                    Stats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)])
                { Rotation = spot.Rotation, Scale = 1.5f, Blocking = false };
                if (!await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(spot.Type), actor.Blob()), "[Hydra] wall turret",
                    Current, wake: true, awaitBirth: false)) continue;
                var body = new SpawnedMonster("Hydra Ice Turret", new PlayerWalk(spot.X, spot.Y, 0), 0, 0, 1)
                { ObjectId = id, Scripted = true, Level = boss.Level };
                (int X, int Y) Along(int distance) => (
                    spot.X + (int)Math.Round(Math.Sin(spot.Rotation) * distance),
                    spot.Y - (int)Math.Round(Math.Cos(spot.Rotation) * distance));
                // Start the flight beyond the wall-mounted object's footprint.
                turrets.Add(new(body, Along(4), Along(HydraLaneLength)) { Next = now + 3 + turrets.Count * .5 });
            }
        }

        if (!Current() || boss.EntranceGrace || !AreaPlayers(player).Any(peer =>
            ReferenceEquals(peer.Area, area) && peer.PlayerLife > 0 && !InGracePeriod(peer)
            && !peer.Closed && !peer.LeavingArea)) return;

        var projectile = catalog.MonsterProjectile(HydraTurretEffect)
            ?? new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/HydraTurretProjectile", 375, false, 4);
        double cast = catalog.CastTimeMs(HydraTurretEffect) / 1000d;
        var damage = catalog.HitDamage(HydraTurretEffect, level);
        var attack = new MonsterAttack(HydraTurretSkill, cast, HydraLaneLength, damage)
        { Effect = HydraTurretEffect, Spell = true, Ranged = true, Projectile = projectile };
        double interval = 3 + 3 * Math.Clamp((double)boss.Life / boss.MaxLife, 0, 1);
        foreach (var turret in turrets)
        {
            if (now < turret.Next || !Current()) continue;
            turret.Next = now + interval;
            var source = turret.Source;
            uint id = source.ObjectId;
            var at = source.Walk.Position(now);
            ushort sequence = source.NextSequence();
            if (!await SendWorldRecord(player, id, () => InstanceProtocol.ActionStarted(id, at.X, at.Y,
                turret.Aim.X, turret.Aim.Y, HydraTurretSkill, sequence, player.MonsterOrderFlags),
                "[Hydra] wall turret ice bolt", Current)) continue;

            var session = ProjectilesFor(player);
            session.Advance();
            session.Schedule(session.Runtime.Now + ProjectileRuntime.Time(cast * HydraTurretContact), Current, () =>
            {
                var use = MonsterProjectileUse(session, id, source, attack, projectile, source.ActionGeneration,
                    orderedAim: turret.Aim, sequence: sequence, releasedFrom: turret.From);
                return use with { Profile = use.Profile with { Range = HydraLaneLength - 4 } };
            });
        }
    }
}
