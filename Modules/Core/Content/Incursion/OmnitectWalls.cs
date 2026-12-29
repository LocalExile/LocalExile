using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Incursion;

/// <summary>BossLightningI–III trigger WallTurretInitiator, with Initiator2 crossing the first volley at tier III.
/// The wall actors have no MonsterVarieties row. Their Actor owns IncursionWallTurret (1710).</summary>
sealed class OmnitectWalls
{
    const string Wall = "Metadata/Monsters/LeagueIncursion/WallTurrets/WallTurret";
    const int Effect = 1710;
    const ushort Slot = 0x4000;
    sealed class Turret(SpawnedMonster source, string key, (int X, int Y) aim, double delay)
    {
        public readonly SpawnedMonster Source = source;
        public readonly string Key = key;
        public readonly (int X, int Y) Aim = aim;
        public readonly double Delay = delay;
        public double Next, ResetAt;
        public bool Charging;
    }

    readonly List<Turret> walls = [];
    MonsterAttack? attack;
    double lastActive = double.NegativeInfinity, checkAt;
    public int Count => walls.Count;

    public async Task Start(Player player, SpawnedMonster boss, int tier)
    {
        var catalog = SkillsFor(player);
        int rank = catalog.MonsterEffectLevel(Effect, boss.Level);
        if (player.Layout.Level is not { } level || catalog.FindByRow(Slot, Effect, rank) is not { } skill
            || catalog.MonsterProjectile(Effect) is not { } projectile) return;
        var damage = catalog.HitDamage(Effect, rank).Scale(tier >= 2 ? 1.1 : 1);
        attack = new(Slot, catalog.CastTimeMs(Effect) / 1000d, 205, damage)
            { Effect = Effect, Spell = true, Ranged = true, Projectile = projectile };
        var spots = level.RoomObjects.Where(s => s.Type is Wall + "1" or Wall + "Initiator" or Wall + "Initiator2").ToArray();
        foreach (var origin in spots.Where(s => s.Type == Wall + "Initiator" || tier == 3 && s.Type == Wall + "Initiator2"))
        {
            bool horizontal = origin.Type == Wall + "Initiator";
            // boss_main.arm has five paired lanes per axis. Derive each opposite muzzle from the placements.
            var bank = spots.Where(s => (horizontal ? Math.Abs(s.X - origin.X) : Math.Abs(s.Y - origin.Y)) < 10)
                .OrderBy(s => Math.Abs(s.X - origin.X) + Math.Abs(s.Y - origin.Y)).ToArray();
            int lane = 0;
            foreach (var start in bank)
            {
                var end = spots.FirstOrDefault(s => horizontal
                    ? Math.Abs(s.X - start.X) > 150 && Math.Abs(s.Y - start.Y) < 10
                    : Math.Abs(s.Y - start.Y) > 150 && Math.Abs(s.X - start.X) < 10);
                if (end == default) continue;
                foreach (var (from, to) in new[] { (start, end), (end, start) })
                {
                    if (QuestObjectTypes.Find(from.Type) is not { States: 2 } type
                        || !MonsterObject.CanSerializeActor(type.Components, haveStateMachine: true)) continue;
                    string key = $"Incursion.wall.{from.X}.{from.Y}";
                    if (!uint.TryParse(player.Instance.ContentState.GetValueOrDefault(key), out uint id) || !player.Area.Objects.Has(id))
                    {
                        var actor = new MonsterObject(from.X, from.Y, 1, type.Components,
                            StateMachine: new([0, 0], 0), Skills: [skill],
                            Stats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)])
                            { Rotation = from.Rotation, Blocking = false };
                        id = player.TakeObjectId();
                        var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(from.Type), actor.Blob());
                        if (!await SendWorldCreate(player, id, () => create, "Omnitect wall turret",
                            () => !boss.Dead, wake: true, awaitBirth: false)) continue;
                        player.Instance.ContentState[key] = id.ToString();
                    }
                    var source = new SpawnedMonster("Wall Turret", new PlayerWalk(from.X, from.Y, 0), 0, 0, 1)
                        { ObjectId = id, Scripted = true, Level = boss.Level };
                    // IncursionRoomBossFightEvents 8 transitions both initiators together.
                    // [ESTIMATE] Cascade down each bank, alternating opposite sides.
                    double delay = lane * .5 + (from == start ? 0 : 4);
                    walls.Add(new(source, key, (to.X, to.Y), delay));
                }
                lane++;
            }
        }
    }

    public async Task Tick(Player player, uint bossId, SpawnedMonster boss, double now)
    {
        if (attack?.Projectile is not { } projectile || now < checkAt) return;
        checkAt = now + .05;
        var target = boss.Walk.Position(now);
        bool InArena(Player peer)
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)) return false;
            var at = peer.Walk.Position(now);
            return Math.Max(Math.Abs(at.X - target.X), Math.Abs(at.Y - target.Y)) <= 120;
        }
        // A vacant arena must not save up simultaneous shots for the next portal user.
        if ((!boss.Aggro && !boss.ScriptHeld) || (!InArena(player) && !player.Instance.PlayersExcept(player.Id).Any(InArena)))
        {
            lastActive = double.NegativeInfinity;
            checkAt = now + .5;
            return;
        }
        bool restart = now - lastActive > 1;
        lastActive = now;
        foreach (var wall in walls)
        {
            var source = wall.Source;
            uint id = source.ObjectId;
            if (restart)
            {
                wall.Next = now + wall.Delay;
                if (wall.Charging || wall.ResetAt > 0)
                    await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 2, 1), "Omnitect wall reset");
                wall.Charging = false;
                wall.ResetAt = 0;
            }
            if (wall.ResetAt > 0 && now >= wall.ResetAt)
            {
                wall.ResetAt = 0;
                await SendWorldRecord(player, id, InstanceEntities.TransitionableUpdate(id, 2, 1), "Omnitect wall release");
            }
            if (wall.Next > now || boss.Dead) continue;
            if (!wall.Charging)
            {
                wall.Next = now + .5;
                if (!await SendWorldRecord(player, id, () => InstanceEntities.TransitionableUpdate(id, 2, 2),
                    "Omnitect wall charge", () => !boss.Dead)) continue;
                wall.Charging = true;
                // WallTurret.ot starts a 1.5 s timer. The cast's contact event follows 250 ms later.
                wall.Next = now + 1.75;
                continue;
            }
            wall.Charging = false;
            // WallTurret.ot untransitions on_end_cast. IncursionWallLightning/rig.amd
            // gives the 533 ms cast length, WallTurret.ao its 250 ms contact.
            wall.ResetAt = wall.Next + (.533 - .250);
            wall.Next = now + 6.25;
            var area = player.Area;
            var from = source.Walk.Position(now);
            int dx = wall.Aim.X - from.X, dy = wall.Aim.Y - from.Y;
            var muzzle = (from.X + Math.Sign(dx) * 4, from.Y + Math.Sign(dy) * 4);
            bool hide = false;
            ushort sequence = source.NextSequence();
            var party = new PartyShot();
            foreach (var peer in player.Instance.PlayersExcept(player.Id).Prepend(player))
            {
                if (peer.Area != area || !InArena(peer)) continue;
                var session = ProjectilesFor(peer);
                session.Advance();
                bool hideVisual = hide;
                hide = true;
                session.Schedule(session.Runtime.Now, () => peer.Area == area && MonsterPresent(peer, bossId, boss)
                    && !boss.Dead && area.Objects.Has(id), () =>
                {
                    var use = MonsterProjectileUse(session, id, source, party.For(attack, peer), projectile,
                        source.ActionGeneration,
                        orderedAim: wall.Aim, sequence: sequence, releasedFrom: muzzle, hideVisual: hideVisual);
                    return use with { Profile = use.Profile with { Range = Math.Max(Math.Abs(dx), Math.Abs(dy)) - 4 } };
                });
            }
        }
    }

    public async Task Clear(Player player)
    {
        foreach (var wall in walls)
        {
            player.Instance.ContentState.TryRemove(wall.Key, out _);
            await SendWorldRemoval(player, wall.Source.ObjectId, "Omnitect wall deactivated");
        }
        walls.Clear();
    }
}
