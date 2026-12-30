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
    static readonly RuleTable<GameArea, HydraTurretSet> HydraTurrets = new();

    sealed class HydraTurretSet
    {
        public readonly Dictionary<(string Type, int X, int Y), HydraTurret> Placed = [];
        public bool Bound;
        public bool Active;
    }

    sealed class HydraTurret(SpawnedMonster source, (int X, int Y) from, (int X, int Y) aim)
    {
        public SpawnedMonster Source { get; } = source;
        public (int X, int Y) From { get; } = from;
        public (int X, int Y) Aim { get; } = aim;
        public double Next;
    }

    internal static async Task TickHydraTurrets(Player player)
    {
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == HydraVariety);
        if (guardian.Value is not { } boss) return;
        bool Current() => !guardianArenasUnloading && ReferenceEquals(player.Area, area) && MonsterPresent(player, guardian.Key, boss);

        if (!Current()) return;
        if (boss.Asleep)
        {
            if (HydraTurrets.TryGetValue(area, out var asleep)) asleep.Active = false;
            return;
        }
        double now = AreaTime(player);
        var catalog = SkillsFor(player);
        int level = catalog.MonsterEffectLevel(HydraTurretEffect, boss.Level);
        if (catalog.FindByRow(HydraTurretSkill, HydraTurretEffect, level) is not { } skill) return;

        var turrets = HydraTurrets.GetOrCreateValue(area);
        if (!turrets.Bound)
        {
            var placements = CampaignBossHelpers.AreaPlacements(player);
            foreach (var spot in placements.Of(HydraTurretType + "1").Concat(placements.Of(HydraTurretType + "2")))
            {
                if (!Current() || boss.Asleep) return;
                var key = (spot.Type, spot.X, spot.Y);
                if (turrets.Placed.ContainsKey(key)) continue;
                if (QuestObjectTypes.Find(spot.Type) is not { } type
                    || !MonsterObject.CanSerializeActor(type.Components, haveStateMachine: false)) continue;
                uint id = player.TakeObjectId();
                var actor = new MonsterObject(spot.X, spot.Y, 1, type.Components, Skills: [skill],
                    Stats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)])
                { Rotation = spot.Rotation, Scale = 1.5f, Blocking = false };
                var body = new SpawnedMonster("Hydra Ice Turret", new PlayerWalk(spot.X, spot.Y, 0), 0, 0, 1)
                { ObjectId = id, Scripted = true, Level = boss.Level };
                (int X, int Y) Along(int distance) => (
                    spot.X + (int)Math.Round(Math.Sin(spot.Rotation) * distance),
                    spot.Y - (int)Math.Round(Math.Cos(spot.Rotation) * distance));
                // Start the flight beyond the wall-mounted object's footprint.
                if (!await SendWorldCreate(player, id, () =>
                {
                    if (!Current() || boss.Asleep) return null;
                    var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(spot.Type), actor.Blob());
                    turrets.Placed.Add(key, new(body, Along(4), Along(HydraLaneLength)) { Next = now + 3 + turrets.Placed.Count * .5 });
                    return create;
                }, "[Hydra] wall turret", Current, wake: true, awaitBirth: false)) return;
            }
            turrets.Bound = true;
        }

        if (!Current() || boss.Asleep || !boss.Aggro || boss.EntranceGrace)
        {
            turrets.Active = false;
            return;
        }
        var bossAt = boss.Walk.Position(now);
        var peers = AreaPlayers(player).Where(peer =>
            ReferenceEquals(peer.Area, area) && peer.PlayerLife > 0 && !InGracePeriod(peer)
            && !peer.Closed && !peer.LeavingArea && InWakeZone(bossAt, peer.Walk.Position(now))).ToArray();
        if (peers.Length == 0)
        {
            turrets.Active = false;
            return;
        }
        if (!turrets.Active)
        {
            int index = 0;
            foreach (var turret in turrets.Placed.Values)
                turret.Next = now + 3 + index++ * .5;
            turrets.Active = true;
        }

        var projectile = catalog.MonsterProjectile(HydraTurretEffect)
            ?? new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/HydraTurretProjectile", 375, false, 4);
        double cast = catalog.CastTimeMs(HydraTurretEffect) / 1000d;
        var damage = catalog.HitDamage(HydraTurretEffect, level);
        var attack = new MonsterAttack(HydraTurretSkill, cast, HydraLaneLength, damage)
        { Effect = HydraTurretEffect, Spell = true, Ranged = true, Projectile = projectile };
        double interval = 3 + 3 * Math.Clamp((double)boss.Life / boss.MaxLife, 0, 1);
        var visualPeer = Array.IndexOf(peers, player) >= 0 ? player : peers[0];
        foreach (var turret in turrets.Placed.Values)
        {
            if (now < turret.Next || !Current() || boss.Asleep) continue;
            turret.Next = now + interval;
            var source = turret.Source;
            uint id = source.ObjectId;
            var at = source.Walk.Position(now);
            ushort sequence = source.NextSequence();
            if (!await SendWorldRecord(player, id, () => InstanceProtocol.ActionStarted(id, at.X, at.Y,
                turret.Aim.X, turret.Aim.Y, HydraTurretSkill, sequence, player.MonsterOrderFlags),
                "[Hydra] wall turret ice bolt", () => Current() && !boss.Asleep)) continue;

            var party = new PartyShot();
            foreach (var peer in peers)
            {
                bool hideVisual = !ReferenceEquals(peer, visualPeer);
                var session = ProjectilesFor(peer);
                session.Advance();
                session.Schedule(session.Runtime.Now + ProjectileRuntime.Time(cast * HydraTurretContact),
                    () => !guardianArenasUnloading && ReferenceEquals(peer.Area, area)
                        && MonsterPresent(peer, guardian.Key, boss) && !boss.Asleep,
                    () =>
                    {
                        var use = MonsterProjectileUse(session, id, source, party.For(attack, peer), projectile,
                            source.ActionGeneration,
                            orderedAim: turret.Aim, sequence: sequence, releasedFrom: turret.From, hideVisual: hideVisual);
                        return use with { Profile = use.Profile with { Range = HydraLaneLength - 4 } };
                    });
            }
        }
    }
}
