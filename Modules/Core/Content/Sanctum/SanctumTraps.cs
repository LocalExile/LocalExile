using GameServer.Core.Protocol.Instance;

using static GameServer.Modules.Sanctum.SanctumTasks;

namespace GameServer.Modules.Sanctum;

/// <summary>
/// Sanctum room hazards (<c>Metadata/Monsters/LeagueSanctum/Hazards/*</c>), placed where each room's <c>.arm</c> puts
/// them (level.RoomObjects). The hazard types are server-only actors (HazardBase: no MonsterVarieties row, no Monster
/// component), so the server runs them and shows their art as effect objects.
/// <para>What a hazard costs is its skill's own <c>base_sanctum_damage</c> (GrantedEffectStatSets; its life damage is
/// a token 1-5): ProxTrap_Frost (SanctumProxTrapFrostHazard) 25 Resolve, DamageZone (SanctumDamageZoneHazard) 10, the corridor projectile
/// (GASanctumCorridorProjectileImpact) and the wall laser (GASanctumWallLaserImpact) 30, beams
/// (SanctumToxicBeamHazard) 25, and Lycia's blood floor (CGESanctumLyciaArenaGround,
/// <c>base_sanctum_damage_to_deal_per_minute</c> 3000, infinite duration) 50 Resolve a second while standing in it. It
/// goes through <see cref="SanctumCombat.ApplyTrapResolveDamage"/> (no hit packet: an effect object as a hit's source
/// crashed the client, live 2026-11-29), so Deadly Snare, Dark Pit, Black Pearl, the Resolve-lost modifiers and
/// Inspiration apply. Imperial Seal disables traps, Rapid Quicksand / Lustrous Pearl make them faster / slower
/// (HazardBase <c>trap_speed</c>), Anomaly Attractor adds Volatile spawners. Traps go quiet when the room is
/// completed (HazardBase "sanctum_completed").</para>
/// </summary>
/// <para>Lycia's blood floor: encounter_boss_1_1.arm lays its BloodMist on the corridor from the entrance (where the
/// player arrives, on a pool) to the stairs, so it is not live on arrival. It shuts the first area in
/// (<see cref="LockArena"/>: a band of pools across the corridor just past her) for the first half of her fight and
/// drains when she flees (<see cref="ReleaseArena"/>). Standing in it is a degeneration (<paramref name="resolveDegen"/>),
/// not a trap's impact: Deadly Snare and Dark Pit do not reach it.</para>
public sealed class SanctumTraps(Func<Player, int, bool, Task> resolveHit, Func<Player, int, Task> resolveDegen)
{
    const string HazardPrefix = "Metadata/Monsters/LeagueSanctum/Hazards/";
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Sanctum/hazards/";
    const string TrapPlate = Art + "trap_base.ao";
    const string FrostBurst = "Metadata/Effects/Spells/monsters_effects/League_Sanctum/monsters/fodder/wraith_ice_nova.ao";
    const string ZoneArt = HazardPrefix + "DamageZone.ao";
    const string BloodPool = "Metadata/Effects/Spells/monsters_effects/League_Sanctum/thesentinels/bloodpool1.ao";
    const string Emitter = Art + "pyramidhead.ao";
    const string WallTurret = "Metadata/Monsters/LeagueIncursion/WallTurrets/WallTurret.ao";
    const string ProjectileArt = Art + "corridorprojectile.ao";
    const string LaserArt = Art + "reaper_wall_laser.ao";
    const string VolatileVariety = HazardPrefix + "SanctumVolatile";
    const string MeteorWarnArt = Art + "hazard_meteor_aoe_01.ao";
    const string MeteorArt = Art + "hazard_meteor_01.ao";
    const string TrackingTotemArt = HazardPrefix + "TrackingLaserTotem.ao";
    const string GroundLaserArt = Art + "totem_holy_beam_impact.ao";

    /// <summary>Traps farther than this from the player do nothing.</summary>
    const int ActiveRange = 100;

    // Retail base_sanctum_damage per hazard skill: SanctumProxTrapFrostHazard 25, SanctumDamageZoneHazard 10,
    // GASanctumCorridorProjectileImpact 30, GASanctumWallLaserImpact 30, SanctumToxicBeamHazard 25,
    // SanctumHellscapeMeteor 25, SanctumHazardTrackingGroundLaser 5 (a hit each half second it stays on the player).
    const int FrostResolve = 25, ZoneResolve = 10, ProjectileResolve = 30, LaserResolve = 30, BeamResolve = 25,
        MeteorResolve = 25, GroundLaserResolve = 5;
    const double MistResolvePerSecond = 3000 / 60.0;
    // encounter_boss_1_1.arm sets the BloodMist points on a staggered grid (32 cells along a row, rows 16 apart: the
    // nearest pools 22.6 cells apart), a checkerboard of pools with lanes to weave through. Each pool reaches
    // MistRadius cells; its art (GroundEffects "Sanctum" row 197, bloodpool1.ao, drawn for 180 world units = 16.6
    // cells) is scaled to it, leaving about 8 cells between diagonal neighbours.
    const double MistRadius = 7;
    const float MistArtScale = (float)(MistRadius / (180 / 10.869565));

    // MeteorStorm and TrackingLaserTotem extend HazardBase (server_only): the client has no such monster to create
    // (their create threw "unsupported components"), so the server runs them as the hazards they are.
    enum Kind { Frost, Zone, Mist, Projectile, Laser, Spawner, Meteor, GroundLaser }

    sealed class Trap(Kind kind, string type, int x, int y, double phase)
    {
        public Kind Kind { get; } = kind;
        public string Type { get; } = type;
        public int X { get; } = x;
        public int Y { get; } = y;
        public double Phase { get; } = phase;
        public uint ModelId;
        public double Next = double.NaN;
        public int Step;
        public uint BurstId;
        public string? SpawnVariety;
        public int Spawned;
        public int Resolve;
        public double LaserX = double.NaN, LaserY;
        public uint LaserId;
        /// <summary>A blood pool's wave along the corridor (0 at the entrance), and whether the tide has reached it.</summary>
        public int Wave;
        public bool Active;
    }

    sealed class Bolt
    {
        public uint Id;
        public double X0, Y0, Dx, Dy, Start, Speed, Range;
        public int Resolve;
        public bool Done;
    }

    sealed class Room
    {
        public readonly List<Trap> Traps = [];
        public readonly List<Trap> Mists = [];
        public readonly List<Bolt> Bolts = [];
        public byte Level;
        public bool Quiet;
        /// <summary>Trap speed: periods are divided by it (Rapid Quicksand 1.5, Lustrous Pearl 1/1.5).</summary>
        public double Speed = 1;
        /// <summary>Each player's Resolve owed to the blood not yet taken (it is taken 10 at a time).</summary>
        public readonly Dictionary<uint, double> MistCarry = [];
        public double MistLast = double.NaN;
        public float MistRotation;
        /// <summary>When the blood started to rise (NaN: dormant), and the last wave it may reach.</summary>
        public double TideStart = double.NaN;
        public int TideLimit = int.MaxValue;
        public int MaxWave;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<InstanceState, Room> _rooms = new();

    /// <summary>Module unload: every room's hazards are let go.</summary>
    public void Clear() => _rooms.Clear();

    /// <summary>Places the room's hazards (once per instance). <paramref name="extraSpots"/>: where Anomaly Attractor
    /// puts its Volatile spawners.</summary>
    public async Task Populate(Player player, SanctumRun run, int level, IReadOnlyList<(int X, int Y)> extraSpots, (int X, int Y) entrance)
    {
        if (player.Layout.Level is not { } layoutLevel || _rooms.TryGetValue(player.Instance, out _)) return;
        var room = _rooms.GetOrCreateValue(player.Instance);
        room.Level = (byte)Math.Clamp(level, 1, 100);
        if (run.HasEffect("BoonDisableTraps"))
        {
            room.Quiet = true;
            Console.WriteLine($"[sanctum] traps in {player.Layout.Id}: disabled (Imperial Seal)");
            return;
        }
        if (run.HasEffect("AfflictionTrapSpeed")) room.Speed *= 1.5;
        if (run.HasEffect("BoonTrapSpeed")) room.Speed /= 1.5;

        var placed = layoutLevel.RoomObjects
            .Where(o => o.Type.StartsWith(HazardPrefix, StringComparison.Ordinal) && !o.Type.EndsWith(".ao", StringComparison.OrdinalIgnoreCase))
            .DistinctBy(o => (o.X, o.Y, o.Type))
            .Select(o => (o.Type, o.X, o.Y, o.Rotation))
            .ToList();
        if (run.HasEffect("AfflictionTrapVolatiles"))
            foreach (var spot in extraSpots.OrderBy(_ => Random.Shared.Next()).Take(3))
                placed.Add((HazardPrefix + "VolatileSpawner", spot.X, spot.Y, 0f));

        foreach (var (type, x, y, rotation) in placed)
        {
            string name = type[HazardPrefix.Length..];
            Kind? kind = name switch
            {
                "ProxTrap_Frost" => Kind.Frost,
                "DamageZone" => Kind.Zone,
                "BloodMist" => Kind.Mist,
                "ProjectileSource" or "ProjectileSourceCorridor" => Kind.Projectile,
                "BeamSource" or "BeamSource_Spin" or "WallLaser" => Kind.Laser,
                "VolatileSpawner" or "VolatileSpawnerProjectile" or "FireBeamTotemSpawner" or "FireBeamTotem" => Kind.Spawner,
                "MeteorStormSpawner" or "MeteorStorm" => Kind.Meteor,
                "TrackingLaserTotemSpawner" or "TrackingLaserTotem" => Kind.GroundLaser,
                _ => null,
            };
            if (kind is not { } k) continue;
            double phase = ((x * 7 + y * 13) % 100) / 100.0 * 2.0;
            var trap = new Trap(k, name, x, y, phase)
            {
                Resolve = k switch
                {
                    Kind.Frost => FrostResolve,
                    Kind.Zone => ZoneResolve,
                    Kind.Projectile => ProjectileResolve,
                    Kind.Laser => name == "WallLaser" ? LaserResolve : BeamResolve,
                    Kind.Meteor => MeteorResolve,
                    Kind.GroundLaser => GroundLaserResolve,
                    _ => 0,
                },
                SpawnVariety = name switch
                {
                    "VolatileSpawner" or "VolatileSpawnerProjectile" => VolatileVariety,
                    "FireBeamTotemSpawner" or "FireBeamTotem" => HazardPrefix + "FireBeamTotem",
                    _ => null,
                },
            };
            string? model = k switch
            {
                Kind.Frost => TrapPlate,
                Kind.Projectile => Emitter,
                Kind.Laser => name == "WallLaser" ? WallTurret : Emitter,
                Kind.Mist => BloodPool,   // the blood floor is permanent (infinite_skill_effect_duration)
                Kind.GroundLaser => TrackingTotemArt,
                _ => null,
            };
            if (k == Kind.Mist)
            {
                room.Mists.Add(trap);   // drawn when the tide reaches it
                room.MistRotation = rotation;
                continue;
            }
            if (model is not null) trap.ModelId = await Effect(player, x, y, model, rotation);
            room.Traps.Add(trap);
        }
        AssignTideWaves(room, entrance);
        Console.WriteLine($"[sanctum] traps in {player.Layout.Id}: " +
            string.Join(", ", room.Traps.Concat(room.Mists).GroupBy(t => t.Type).Select(g => $"{g.Count()} {g.Key}")) +
            (room.Speed != 1 ? $" (speed x{room.Speed:0.##})" : ""));
    }

    const double ZonePeriod = 4.5, ZoneWarn = 0.8, ZoneOn = 1.6;
    // SanctumProxTrapFrostHazard cast time 500 ms.
    const double FrostTrigger = 11, FrostArm = 0.5, FrostRearm = 3.0, FrostRadius = 14;
    const double ProjectilePeriod = 2.6, LaserPeriod = 3.6;

    /// <summary>A player in the room this tick and where they stand.</summary>
    readonly record struct Target(Player Player, (int X, int Y) At);

    /// <summary>Runs the room's traps once per tick for the whole room: the first player of the instance (lowest id)
    /// drives them, and every player in range is hit. Quiet once the room is completed.</summary>
    public void Tick(Player player, double now, bool roomCompleted)
    {
        if (!_rooms.TryGetValue(player.Instance, out var room) || room.Quiet) return;
        var others = player.Instance.PlayersExcept(player.Id);
        if (others.Any(o => o.Id < player.Id && !o.Closed && !o.LeavingArea)) return;
        if (roomCompleted)
        {
            room.Quiet = true;
            foreach (var bolt in room.Bolts) if (bolt.Id != 0) Observe(SendWorldRemoval(player, bolt.Id, null), "SendWorldRemoval");
            room.Bolts.Clear();
            foreach (var t in room.Traps)
                if (t.LaserId is not 0 and not uint.MaxValue) { Observe(SendWorldRemoval(player, t.LaserId, null), "SendWorldRemoval"); t.LaserId = 0; }
            return;
        }
        var targets = new List<Target>(1 + others.Length);
        if (player.PlayerLife > 0) targets.Add(new(player, player.Walk.Position(now)));
        foreach (var o in others)
            if (!o.Closed && !o.LeavingArea && o.PlayerLife > 0) targets.Add(new(o, o.Walk.Position(AreaTime(o))));
        if (targets.Count == 0) return;

        // Lycia's blood floor: the tide rises wave by wave; each player loses Resolve every moment spent in a risen pool.
        if (room.Mists.Count > 0)
        {
            double dt = double.IsNaN(room.MistLast) ? 0 : Math.Clamp(now - room.MistLast, 0, 0.5);
            room.MistLast = now;
            foreach (var t in targets)
            {
                if (!room.Mists.Any(m => m.Active && Dist(t.At, (m.X, m.Y)) <= MistRadius)) continue;
                double carry = room.MistCarry.GetValueOrDefault(t.Player.Id) + dt * MistResolvePerSecond;
                if (carry >= 10)
                {
                    int loss = (int)carry;
                    carry -= loss;
                    Observe(resolveDegen(t.Player, loss), "resolveDegen");
                }
                room.MistCarry[t.Player.Id] = carry;
            }
        }

        foreach (var trap in room.Traps)
        {
            if (Nearest(targets, (trap.X, trap.Y)) is not { } near || Dist(near.At, (trap.X, trap.Y)) > ActiveRange) continue;
            if (double.IsNaN(trap.Next)) trap.Next = now + trap.Phase / room.Speed;
            if (now < trap.Next) continue;
            switch (trap.Kind)
            {
                case Kind.Zone: StepZone(player, room, trap, now, targets); break;
                case Kind.Frost: StepFrost(player, room, trap, now, targets); break;
                case Kind.Projectile: Fire(player, room, trap, now, near.At, ProjectilePeriod, 45, 110, ProjectileArt); break;
                case Kind.Laser: Fire(player, room, trap, now, near.At, LaserPeriod, 85, 120, LaserArt); break;
                case Kind.Spawner: StepSpawner(player, room, trap, now, near.At); break;
                case Kind.Meteor: StepMeteor(player, room, trap, now, near); break;
                case Kind.GroundLaser: StepGroundLaser(player, room, trap, now, targets, near.At); break;
            }
        }

        // Bolts: they cost the first player they pass within 5 cells; removed at the end of their range.
        for (int i = room.Bolts.Count - 1; i >= 0; i--)
        {
            var b = room.Bolts[i];
            if (b.Id == 0 && !b.Done) continue;   // still being created
            double travelled = (now - b.Start) * b.Speed;
            var at = ((int)Math.Round(b.X0 + b.Dx * travelled), (int)Math.Round(b.Y0 + b.Dy * travelled));
            if (!b.Done && targets.FirstOrDefault(t => Dist(t.At, at) <= 5) is { Player: not null } struck)
            {
                b.Done = true;
                Observe(resolveHit(struck.Player, b.Resolve, false), "resolveHit");
            }
            if (travelled >= b.Range || b.Done)
            {
                room.Bolts.RemoveAt(i);
                if (b.Id != 0) Observe(SendWorldRemoval(player, b.Id, null), "SendWorldRemoval");
            }
        }
    }

    static Target? Nearest(List<Target> targets, (int X, int Y) from)
    {
        Target? best = null;
        double bestDist = double.MaxValue;
        foreach (var t in targets)
        {
            double d = Dist(t.At, from);
            if (d < bestDist) { bestDist = d; best = t; }
        }
        return best;
    }

    /// <summary>Every player within <paramref name="radius"/> of <paramref name="at"/> pays the hazard's Resolve.</summary>
    void HitAround(List<Target> targets, (int X, int Y) at, double radius, int resolve, bool degen)
    {
        foreach (var t in targets)
            if (Dist(t.At, at) <= radius) Observe(resolveHit(t.Player, resolve, degen), "resolveHit");
    }

    void StepZone(Player player, Room room, Trap trap, double now, List<Target> targets)
    {
        switch (trap.Step)
        {
            case 0: // prime: the zone shows
                trap.Step = 1;
                trap.Next = now + ZoneWarn / room.Speed;
                Observe(Show(player, trap, ZoneArt), "Show");
                break;
            case 1: // on
                trap.Step = 2;
                trap.Next = now + (ZoneOn - ZoneWarn) / room.Speed;
                HitAround(targets, (trap.X, trap.Y), 12, trap.Resolve, false);
                break;
            default: // rest
                trap.Step = 0;
                trap.Next = now + (ZonePeriod - ZoneOn) / room.Speed;
                if (trap.BurstId != 0) { Observe(SendWorldRemoval(player, trap.BurstId, null), "SendWorldRemoval"); trap.BurstId = 0; }
                break;
        }
    }

    void StepFrost(Player player, Room room, Trap trap, double now, List<Target> targets)
    {
        if (trap.Step == 0)
        {
            if (!targets.Any(t => Dist(t.At, (trap.X, trap.Y)) <= FrostTrigger)) return;
            trap.Step = 1;                     // stepped on: arms (its cast time)
            trap.Next = now + FrostArm / room.Speed;
            return;
        }
        trap.Step = 0;
        trap.Next = now + FrostRearm / room.Speed;
        HitAround(targets, (trap.X, trap.Y), FrostRadius, trap.Resolve, false);
        Observe(Flash(player, trap.X, trap.Y, FrostBurst, 1.0), "Flash");
    }

    void Fire(Player player, Room room, Trap trap, double now, (int X, int Y) here, double period, double speed, double range, string art)
    {
        trap.Next = now + period / room.Speed;
        double d = Dist(here, (trap.X, trap.Y));
        if (d > range || d < 1) return;
        var bolt = new Bolt
        {
            X0 = trap.X, Y0 = trap.Y, Dx = (here.X - trap.X) / d, Dy = (here.Y - trap.Y) / d,
            Start = now, Speed = speed * room.Speed, Range = range, Resolve = trap.Resolve,
        };
        room.Bolts.Add(bolt);
        Observe(Launch(player, bolt, art), "Launch");
    }

    static async Task Launch(Player player, Bolt bolt, string art)
    {
        uint id = await Effect(player, (int)bolt.X0, (int)bolt.Y0, art, (float)Math.Atan2(bolt.Dy, bolt.Dx));
        if (id == 0) { bolt.Done = true; return; }
        int x1 = (int)Math.Round(bolt.X0 + bolt.Dx * bolt.Range), y1 = (int)Math.Round(bolt.Y0 + bolt.Dy * bolt.Range);
        await SendWorldRecord(player, id, InstanceProtocol.MoveTo(id, x1, y1, (float)(bolt.Range / bolt.Speed), InstanceProtocol.FollowTerrain), null);
        bolt.Id = id;
    }

    void StepSpawner(Player player, Room room, Trap trap, double now, (int X, int Y) here)
    {
        int limit = trap.SpawnVariety == VolatileVariety ? 3 : 1;
        if (trap.SpawnVariety is null || trap.Spawned >= limit) { trap.Next = double.PositiveInfinity; return; }
        if (Dist(here, (trap.X, trap.Y)) > 45) { trap.Next = now + 0.5; return; }
        trap.Spawned++;
        trap.Next = now + 10 / room.Speed;
        if (Monsters.Find(trap.SpawnVariety) is not { } variety) { trap.Next = double.PositiveInfinity; return; }
        Observe(SpawnMonster(player, variety, room.Level, MonsterRarity.Normal, trap.X, trap.Y, log: false,
            owned: (_, m) => m.NoRewards = true), "SpawnMonster");
    }

    // SanctumHellscapeMeteor: radius 10 with 100% more area (radius x1.41); 500 ms between the mark and the impact.
    const double MeteorPeriod = 3.0, MeteorDelay = 0.5, MeteorRadius = 14, MeteorRange = 60;

    /// <summary>A meteor storm: the ground is marked under the nearest player, and the meteor lands there a moment later.</summary>
    void StepMeteor(Player player, Room room, Trap trap, double now, Target near)
    {
        if (Dist(near.At, (trap.X, trap.Y)) > MeteorRange) { trap.Next = now + 0.5; return; }
        trap.Next = now + MeteorPeriod / room.Speed;
        Observe(Meteor(player, room, near.At, trap.Resolve), "Meteor");
    }

    async Task Meteor(Player player, Room room, (int X, int Y) at, int resolve)
    {
        Observe(Flash(player, at.X, at.Y, MeteorWarnArt, MeteorDelay / room.Speed + 0.3), "Flash");
        await AreaDelay(player, MeteorDelay / room.Speed);
        if (room.Quiet) return;
        Observe(Flash(player, at.X, at.Y, MeteorArt, 1.2), "Flash");
        // Whoever stands in the impact when it lands (positions read now, not when it was marked).
        foreach (var p in player.Instance.PlayersExcept(0))
            if (!p.Closed && !p.LeavingArea && p.PlayerLife > 0 && Dist(p.Walk.Position(AreaTime(p)), at) <= MeteorRadius)
                await resolveHit(p, resolve, false);
    }

    // SanctumHazardTrackingGroundLaser: the beam's spot creeps after the nearest player.
    const double GroundLaserStep = 0.5, GroundLaserSpeed = 12, GroundLaserRadius = 6, GroundLaserRange = 70;

    /// <summary>A tracking laser totem: its beam's spot follows the nearest player across the ground, costing Resolve
    /// to anyone it is on each half second.</summary>
    void StepGroundLaser(Player player, Room room, Trap trap, double now, List<Target> targets, (int X, int Y) here)
    {
        trap.Next = now + GroundLaserStep;
        if (Dist(here, (trap.X, trap.Y)) > GroundLaserRange)
        {
            if (trap.LaserId is not 0 and not uint.MaxValue) { Observe(SendWorldRemoval(player, trap.LaserId, null), "SendWorldRemoval"); trap.LaserId = 0; trap.LaserX = double.NaN; }
            return;
        }
        if (double.IsNaN(trap.LaserX)) { trap.LaserX = trap.X; trap.LaserY = trap.Y; }
        double dx = here.X - trap.LaserX, dy = here.Y - trap.LaserY, d = Math.Sqrt(dx * dx + dy * dy);
        double step = GroundLaserSpeed * room.Speed * GroundLaserStep;
        if (d > step) { trap.LaserX += dx / d * step; trap.LaserY += dy / d * step; }
        else { trap.LaserX = here.X; trap.LaserY = here.Y; }
        var spot = ((int)Math.Round(trap.LaserX), (int)Math.Round(trap.LaserY));
        if (trap.LaserId == 0) Observe(StartGroundLaser(player, trap, spot), "StartGroundLaser");
        else if (trap.LaserId != uint.MaxValue) Observe(SendWorldRecord(player, trap.LaserId, InstanceProtocol.MoveTo(trap.LaserId, spot.Item1, spot.Item2,
            (float)GroundLaserStep, InstanceProtocol.FollowTerrain), null), "SendWorldRecord");
        HitAround(targets, spot, GroundLaserRadius, trap.Resolve, true);
    }

    static async Task StartGroundLaser(Player player, Trap trap, (int X, int Y) at)
    {
        trap.LaserId = uint.MaxValue;   // being created
        uint id = await Effect(player, at.X, at.Y, GroundLaserArt);
        trap.LaserId = id;
    }

    /// <summary>The barrier's depth in waves (a wave is the next ring of pools, 16-23 cells on), and how far past the
    /// fight's own pools it starts.</summary>
    const int BarrierWaves = 3, BarrierGap = 2;

    /// <summary>Each pool's wave: its hops from the pools at the entrance across the pool lattice (neighbours within 26
    /// cells, the lattice's nearest being 22.6 apart), so the tide follows the corridor rather than crossing its bends.</summary>
    static void AssignTideWaves(Room room, (int X, int Y) entrance)
    {
        var pools = room.Mists;
        if (pools.Count == 0) return;
        foreach (var p in pools) p.Wave = int.MaxValue;
        double nearest = pools.Min(p => Dist(entrance, (p.X, p.Y)));
        var queue = new Queue<Trap>();
        foreach (var p in pools.Where(p => Dist(entrance, (p.X, p.Y)) <= nearest + 12)) { p.Wave = 0; queue.Enqueue(p); }
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            foreach (var q in pools)
                if (q.Wave == int.MaxValue && Dist((p.X, p.Y), (q.X, q.Y)) <= 26) { q.Wave = p.Wave + 1; queue.Enqueue(q); }
        }
        // A pool off the lattice: by its straight distance.
        foreach (var p in pools.Where(p => p.Wave == int.MaxValue)) p.Wave = (int)(Dist(entrance, (p.X, p.Y)) / 22);
        room.MaxWave = pools.Max(p => p.Wave);
    }

    async Task DrawPool(Player player, Trap pool, float rotation) =>
        pool.ModelId = await Effect(player, pool.X, pool.Y, BloodPool, rotation, MistArtScale);

    /// <summary>Shuts the fight in: the pools <see cref="BarrierGap"/> to <see cref="BarrierGap"/> + <see cref="BarrierWaves"/>
    /// waves past the farthest pool within <paramref name="radius"/> cells of <paramref name="fight"/> rise.</summary>
    public void LockArena(Player player, (int X, int Y) fight, double radius)
    {
        if (!_rooms.TryGetValue(player.Instance, out var room) || room.Mists.Count == 0) return;
        var inside = room.Mists.Where(p => Dist(fight, (p.X, p.Y)) <= radius).ToList();
        int edge = (inside.Count > 0 ? inside.Max(p => p.Wave) : 0) + BarrierGap;
        foreach (var pool in room.Mists)
            if (!pool.Active && pool.Wave >= edge && pool.Wave < edge + BarrierWaves)
            {
                pool.Active = true;
                Observe(DrawPool(player, pool, room.MistRotation), "DrawPool");
            }
    }

    /// <summary>The blood drains: every risen pool goes.</summary>
    public void ReleaseArena(Player player)
    {
        if (!_rooms.TryGetValue(player.Instance, out var room)) return;
        foreach (var pool in room.Mists.Where(p => p.Active))
        {
            pool.Active = false;
            if (pool.ModelId != 0) { Observe(SendWorldRemoval(player, pool.ModelId, null), "SendWorldRemoval"); pool.ModelId = 0; }
        }
    }

    /// <summary>The corridor's far end: the deepest pool nearest <paramref name="near"/>.</summary>
    public (int X, int Y)? CorridorEnd(Player player, (int X, int Y) near)
    {
        if (!_rooms.TryGetValue(player.Instance, out var room) || room.Mists.Count == 0) return null;
        int deep = room.MaxWave - 2;
        var pool = room.Mists.Where(p => p.Wave >= deep).MinBy(p => Dist(near, (p.X, p.Y)))!;
        return (pool.X, pool.Y);
    }

    static async Task Show(Player player, Trap trap, string art) => trap.BurstId = await Effect(player, trap.X, trap.Y, art);

    static async Task Flash(Player player, int x, int y, string art, double seconds)
    {
        uint id = await Effect(player, x, y, art);
        if (id == 0) return;
        await AreaDelay(player, seconds);
        await SendWorldRemoval(player, id, null);
    }

    static async Task<uint> Effect(Player player, int x, int y, string art, float rotation = 0, float scale = 1)
    {
        uint id = player.TakeObjectId();
        var obj = new EffectObject(x, y, art) { Awake = true, Rotation = rotation, Scale = scale };
        byte[] blob = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob());
        // Awake in its create (object flags 0x02): no separate wake (a second one is the client's CRIT
        // "ObjectInWakeZone ... already in the wake zone").
        return await SendWorldCreate(player, id, () => blob, null, wake: false, awaitBirth: false) ? id : 0;
    }

    static double Dist((int X, int Y) a, (int X, int Y) b) => Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));
}
