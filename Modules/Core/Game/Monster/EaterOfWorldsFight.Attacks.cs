using GameServer.Core.Protocol.Instance;
using static Game;

internal sealed partial class EaterOfWorldsFight
{
    const string TentacleArt = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossTentacle.ao";
    double nextMelee, nextBeam, nextTentacles, nextDashSlam, nextDrownOrb, nextVoice;
    double nextMajorAttack;

    (double At, Player Target)? tentacleRise;
    readonly List<(double At, (int X, int Y) From, (int X, int Y) End, bool Small)> tentacleEmerges = [];
    readonly List<(double At, (int X, int Y) From, (int X, int Y) End, double Radius, MonsterAttack Hit)> pending = [];

    sealed class Beam(Player target, (int X, int Y) from, (int X, int Y) aim, double start,
        bool uber, double scale, MonsterAttack hit, uint marker)
    {
        public readonly Player Target = target;
        public readonly (int X, int Y) From = from;
        public readonly double Start = start;
        public readonly bool Uber = uber;
        public readonly double Scale = scale;
        public readonly MonsterAttack Hit = hit;
        public readonly uint Marker = marker;
        public int Shot;
        public double Heading = Facing(from, aim);
        public double LastShotHeading;
        public double LastTurn = start;
        readonly (int X, int Y) forward = (aim.X - from.X, aim.Y - from.Y);

        public bool InFront((int X, int Y) at) =>
            (at.X - From.X) * forward.X + (at.Y - From.Y) * forward.Y >= 0;
    }

    async Task FaceDirection(float angle)
    {
        boss.Walk.Face(default, ((int)Math.Round(1000 * Math.Sin(angle)), -(int)Math.Round(1000 * Math.Cos(angle))));
        await SendVisual(Present().Where(Awake), peer => SendWorldRecord(peer, id,
            InstanceProtocol.Orientation(id, angle), null));
    }

    const double UberCorrection = 15 * Math.PI / 180;

    async Task TrackBeam(Beam cast, double now, bool firing)
    {
        if (!cast.Uber && now - cast.Start > BeamContacts[0].Time - BeamLock) return;
        double dt = Math.Clamp(now - cast.LastTurn, 0, 0.1);
        cast.LastTurn = now;
        if (!DrownOrbs.CanTarget(cast.Target) || !ReferenceEquals(cast.Target.Area, area)) return;
        var at = cast.Target.Walk.Position(now);
        if (at == cast.From || (!cast.Uber && !cast.InFront(at))) return;
        double aim = Facing(cast.From, at);
        // The first shot gets a final correction from the wind-up heading.
        // Each later shot has one 15-degree arc relative to the preceding ray,
        // shared by every tracking frame up to and including release.
        if (cast.Uber && (firing || cast.Shot > 0))
        {
            double basis = cast.Shot == 0 ? cast.Heading : cast.LastShotHeading;
            double offset = Math.IEEERemainder(aim - basis, Math.Tau);
            aim = basis + Math.Clamp(offset, -UberCorrection, UberCorrection);
        }
        double turn = Math.IEEERemainder(aim - cast.Heading, Math.Tau);
        if (Math.Abs(turn) < 0.0001) return;
        double limit = 165 * Math.PI / 180 * dt;
        cast.Heading += cast.Uber && firing ? turn : Math.Clamp(turn, -limit, limit);
        float angle = (float)cast.Heading;
        await FaceDirection(angle);
        if (cast.Marker == 0) return;
        await SendVisual(Present(), peer => SendWorldRecord(peer, cast.Marker,
            InstanceProtocol.Orientation(cast.Marker, angle), null));
    }

    Beam? beam;
    (double Start, Player Target)? dash;
    int hungerRemaining;
    readonly List<uint> telegraphs = [];

    async Task<uint> Telegraph(Player player, (int X, int Y) at, string art, double life,
        float scale = 1, float rotation = 0, uint? animation = null)
    {
        uint fx = await Effect(player, at, art, life, scale, rotation, animation);
        if (fx != 0) telegraphs.Add(fx);
        return fx;
    }

    // ConsumeBoss.ao contact events, in seconds and rig-local world units.
    readonly record struct BeamContact(double Time, double Forward, double Height);
    static readonly BeamContact[] BeamContacts = [new(1.838, 156.27, 283.238)];
    static readonly BeamContact[] UberContacts =
        [new(1.859, 99.809, 283.238), new(1.997, 105.75, 203.37), new(2.178, 103.165, 219.907)];
    const int BeamRange = 110;
    // A perpendicular walk covers about 11 cells during the ordinary beam's lock,
    // or 14 at +30%. Allow for the server frame rounding both lock and contact.
    const double BeamLock = 0.30, BeamHalfWidth = 13.5;

    static float Facing((int X, int Y) from, (int X, int Y) to) =>
        MathF.Atan2(to.X - from.X, from.Y - to.Y);

    double RadiusScale(Player player, int effect)
    {
        var skill = GolemData.Skill(SkillsFor(player), effect, boss.Level);
        int final = skill.Stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal);
        return boss.Effects.AreaScaleFactor * (1 + final / 100d);
    }

    Task EaterVoice(ushort line, bool includeDead = false) =>
        Voice(line, EaterSpeaker, fromBoss: true, includeDead: includeDead, mode: uberArena ? (byte)2 : (byte)1);

    Task AttackVoice(ushort line, double now)
    {
        if (now < nextVoice) return Task.CompletedTask;
        nextVoice = now + 3;
        return EaterVoice(line);
    }

    // The client plays the caster's animation. Contact belongs to the telegraphed area, never to the
    // player the caster faced when it started.
    void Cast(Player target, int effect) =>
        SwingWith(target, Attack(target, effect) with { NoContact = true }, effect);

    // Drive facing separately from the clip so the client obeys the server's lock time.
    async Task PlayAimedClip(uint clip, (int X, int Y) pos, (int X, int Y) at)
    {
        boss.Walk.Face(pos, at);
        foreach (var packet in MonsterNativeCombatCues.StartRigClipRecords(id, clip, 1, pos, at))
            await SendVisual(Present().Where(Awake), peer => SendWorldRecord(peer, id, [.. packet], null));
    }

    // Only major attacks wait. At normal speed the small tentacles can start
    // at 0, 1.85 and 3.70 s, and the last swing finishes before the next cast.
    bool returnToIdle;
    void SpaceMajorAttacks(double finishedAt)
    {
        nextMajorAttack = finishedAt + 5;
        returnToIdle = true;
    }

    protected override async Task Act(Player player, double now)
    {
        _ = Stage(player);
        telegraphs.RemoveAll(fx => !effects.Any(e => e.Id == fx));
        // A one-shot rig clip can stop on its last frame. Resume the idle loop once
        // when recovery ends, unless another attack takes over on this same tick.
        bool resume = returnToIdle;
        returnToIdle = false;
        var pos = boss.Walk.Position(now);
        var target = Watchers().Where(DrownOrbs.CanTarget).MinBy(p => Distance(pos, p.Walk.Position(now)));
        if (target is null)
        {
            hungerRemaining = 0;
            if (resume) await PlayBossClip(Idle);
            return;
        }
        // The remaining Hunger casts take priority over other attacks. Skip
        // the initial range check, but choose and call out each landing separately.
        if (hungerRemaining > 0)
        {
            hungerRemaining--;
            await WindUpSlam(target, pos, now);
            return;
        }
        var at = target.Walk.Position(now);
        double distance = Distance(pos, at);
        // The Eater targets its ordinary tentacle attack up to the variety's
        // full 50 cells. This does not change the reach of an individual arm.
        bool allowMelee = openingHit || mavenIntro == MavenIntro.None;
        double melee = allowMelee && distance <= Variety.AttackRange ? nextMelee : double.PositiveInfinity;
        bool ready = now >= nextMajorAttack;
        bool inBeamRange = distance <= BeamRange;
        double laser = ready && inBeamRange ? nextBeam : double.PositiveInfinity;
        double slam = ready && inBeamRange && now >= nextVoice ? nextDashSlam : double.PositiveInfinity;
        double tentacles = ready ? nextTentacles : double.PositiveInfinity;
        double summon = !uberArena && drownOrbs.Count < 2 ? nextDrownOrb : double.PositiveInfinity;
        double due = Math.Min(Math.Min(melee, laser), Math.Min(summon, Math.Min(slam, tentacles)));
        if (now >= due && melee == due)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Cast(target, AtlasBosses.UniqueMeleeEffect);
            QueueSmallTentacles(target, pos, at, now);
            return;
        }
        if (now >= due && laser == due)
        {
            nextBeam = now + 11;
            bool uber = IsUber(player);
            await AttackVoice(13028, now); // Perish!
            int effect = uber ? AtlasBosses.EaterBeamTriggeredEffect : AtlasBosses.EaterDisintegrateBeamEffect;
            if (at == pos) at = (pos.X, pos.Y - 1);
            // beam_uber_01 is a view of beam_01 (rig clip 2, 2733 ms).
            // The controller owns all contacts and facing for either view.
            boss.Walk.Teleport(pos.X, pos.Y, now);
            busyUntil = Math.Max(now + 2.733, nextVoice);
            await PlayAimedClip(2, pos, at);
            SpaceMajorAttacks(busyUntil);
            double scale = RadiusScale(player, effect);
            // This cue has a hand trajectory. Scaling it by the damage radius
            // moves the charge above the hands on the wider Uber beam.
            uint marker = await Telegraph(player, pos, Art + "on_act_beam_blast.ao", 2.87,
                rotation: Facing(pos, at));
            beam = new(target, pos, at, now, uber, scale, Attack(player, effect), marker);
            return;
        }
        if (now >= due && tentacles == due)
        {
            nextTentacles = now + 13;
            await AttackVoice(13078, now); // Writhing mass!
            boss.Walk.Teleport(pos.X, pos.Y, now);
            busyUntil = now + Attack(player, AtlasBosses.EaterOmegaTentaclesEffect).Seconds + 0.2;
            SpaceMajorAttacks(busyUntil);
            if (at == pos)
            {
                var facing = boss.Walk.Facing(now);
                at = (pos.X + facing.X, pos.Y + facing.Y);
            }
            await PlayAimedClip(8, pos, at); // epic_slam_01
            tentacleRise = (now + TentacleRise, target);
            return;
        }
        if (now >= due && slam == due)
        {
            nextDashSlam = now + 15;
            hungerRemaining = IsUber(player) ? 2 : 1;
            await WindUpSlam(target, pos, now);
            return;
        }
        // Remain at the last landing between attacks, even when the player
        // leaves melee range. Hunger and the Doom transition own all movement.
        if (resume) await PlayBossClip(Idle);
        if (now >= due && summon == due)
        {
            nextDrownOrb = now + 16;
            await SpawnDrownOrb(player, now);
        }
    }

    // The native slam clips grow the charge around the boss after landing.
    // Let them play through the impact. Only the pending area below deals damage.
    const double LiftOff = 0.267, Land = 1.200, DashImpact = 2.979;

    async Task WindUpSlam(Player target, (int X, int Y) from, double now)
    {
        await AttackVoice(uberArena ? (ushort)13041 : (ushort)13046, now); // Hunger!
        boss.Walk.Teleport(from.X, from.Y, now);
        var aim = target.Walk.Position(now);
        if (aim != from) await PlayAimedClip(4, from, aim); // dash_slam_01
        else await PlayBossClip(16); // slam_01
        dash = (now, target);
        busyUntil = now + 4;
        SpaceMajorAttacks(busyUntil);
    }

    async Task LaunchSlam(Player target, double start, double now)
    {
        // Lock the landing and the explosion together at lift-off.
        var from = boss.Walk.Position(now);
        var at = ArenaHazards.Landing(target, boss, from, target.Walk.Position(now));
        bool travel = at != from;
        double hit = start + (travel ? DashImpact : 2.972);
        if (now >= hit)
        {
            hungerRemaining = 0;
            return;
        }
        if (travel)
        {
            await FaceDirection(Facing(from, at));
            double duration = start + Land - now;
            if (duration <= 0) await Teleport(target, at, now);
            else
            {
                boss.Walk.Slide(at.X, at.Y, duration, now);
                await SendVisual(Present().Where(Awake), peer => SendWorldRecord(peer, id,
                    InstanceProtocol.MoveTo(id, at.X, at.Y, (float)duration, InstanceProtocol.FollowTerrain), null));
            }
        }
        // A blocked or point-blank landing changes the pose, but Uber Hunger
        // still needs the level-85 radius and damage row from the dash skill.
        int effect = travel || IsUber(target) ? AtlasBosses.EaterDashSlamEffect : AtlasBosses.EaterSlamEffect;
        double scale = RadiusScale(target, effect);
        pending.Add((hit, at, at, 46 * scale, Attack(target, effect)));
    }

    // Pin the blast to the release point. Attaching it to R_Weapon turns the beam
    // with the wrist, away from the damage line. The mesh extends 854.245 units.
    static EffectObject BeamBlast(Player player, (int X, int Y) from, (int X, int Y) end, BeamContact contact)
    {
        var hand = ArenaHazards.Toward(from, end, contact.Forward / WorldUnits.PerCell);
        int ground = player.SurfaceSteps(from.X, from.Y) ?? 0;
        var z = BlobWriter.FixedHeight((float)(-ground * WorldUnits.PerHeightStep - contact.Height));
        return new EffectObject(hand.X, hand.Y, BeamBlastArt)
        {
            Rotation = Facing(from, end), Scale = (float)((BeamRange * WorldUnits.PerCell - contact.Forward) / 854.245),
            Flags0 = 4, AnimationWord = unchecked((uint)z.I), AnimationValue = z.F, AnimatedFlags = 9
        };
    }

    async Task TickBeam(Player player, Beam cast, double now)
    {
        double elapsed = now - cast.Start;
        var contacts = cast.Uber ? UberContacts : BeamContacts;
        // A late frame has only one target sample. Never compound multiple
        // aim corrections when resolving overdue shots together.
        await TrackBeam(cast, now, elapsed >= contacts[cast.Shot].Time);
        while (elapsed >= contacts[cast.Shot].Time)
        {
            var from = cast.From;
            cast.LastShotHeading = cast.Heading;
            var end = Polar(from, cast.LastShotHeading - Math.PI / 2, BeamRange);
            await Effect(player, BeamBlast(player, from, end, contacts[cast.Shot]), 1);
            foreach (var peer in Watchers())
            {
                var at = peer.Walk.Position(now);
                // The geometry ends at the caster and at the visible tip. Rounded
                // end caps would damage players behind the boss on all three hits.
                double halfWidth = (cast.Uber ? 7.5 : BeamHalfWidth) * cast.Scale;
                if (InsideSweep(at, from, end, halfWidth)) await Hit(peer, cast.Hit, from);
            }
            if (++cast.Shot == contacts.Length)
            {
                beam = null;
                break;
            }
        }
    }

    static bool CanSpawnTentacle(Player player, (int X, int Y) root) =>
        player.Layout.WalkableFor(root.X, root.Y, 0) && !player.Barrier.Contains(root);

    // Uber summons the entire ring together. Only the normal attack staggers the arms.
    void QueueSmallTentacles(Player player, (int X, int Y) from, (int X, int Y) at, double now)
    {
        bool uber = IsUber(player);
        double heading = Math.Atan2(at.Y - from.Y, at.X - from.X);
        for (int i = 0; i < (uber ? 12 : 3); i++)
        {
            double angle = heading + i * Math.Tau / (uber ? 12 : 3);
            var root = Polar(at, angle, 19);
            if (!CanSpawnTentacle(player, root))
            {
                angle += Math.PI;
                root = Polar(at, angle, 19);
            }
            var tip = Polar(root, angle + Math.PI, 28);
            tentacleEmerges.Add((now + (uber ? 0 : 0.3 * i), root, tip, true));
        }
    }

    static (int X, int Y) Polar((int X, int Y) at, double angle, double radius) =>
        (at.X + (int)Math.Round(Math.Cos(angle) * radius), at.Y + (int)Math.Round(Math.Sin(angle) * radius));

    // epic_slam_01 emerges at 2.275, starts its downswing at 3.414 and reaches
    // the floor at line_slam_large. Seek just before emerge so the cue still fires.
    const double TentacleRise = 2.26, FloorHit = 3.655;

    // GeometryAttack 943 describes one 92-by-15 strip. The two banks sweep
    // across the boss-to-player line.
    const double TentacleLength = 92, TentacleWidth = 15, TentacleClearance = 10;
    double TentacleScale(bool uber) => boss.Effects.AreaScaleFactor * (uber ? 1.5 : 1);

    // The arena is wider than it is tall. An 80-cell hexagon angled ten degrees
    // keeps all six roots on its outer floor. If a barrier covers a root, move
    // the formation as a unit. The 92-cell arms still cross the middle.
    void QueueDoomStar(Player player, (int X, int Y) centre, double now)
    {
        bool Open((int X, int Y) p) => player.Layout.WalkableFor(p.X, p.Y, LivingCollision.PlayerSize)
            && !player.Barrier.Contains(p);
        Span<((int X, int Y) Root, (int X, int Y) Tip)> arms = stackalloc ((int, int), (int, int))[6];
        for (int radius = 80; radius >= 50; radius -= 2)
        for (int turn = -10; turn < 50; turn += 10)
        {
            int i = 0;
            for (; i < arms.Length; i++)
            {
                double angle = (turn + i * 60) * Math.PI / 180;
                var root = Polar(centre, angle, radius);
                var tip = Polar(centre, angle, radius - TentacleLength);
                if (!Open(root) || !Open(tip)) break;
                arms[i] = (root, tip);
            }
            if (i != arms.Length) continue;
            foreach (var arm in arms) tentacleEmerges.Add((now, arm.Root, arm.Tip, false));
            return;
        }
    }

    void QueueTentacleWaves(Player player, (int X, int Y) at, double now)
    {
        bool uber = IsUber(player);
        var from = boss.Walk.Position(now);
        (double x, double y) = at == from ? boss.Walk.Facing(now) : (at.X - from.X, at.Y - from.Y);
        double length = Math.Sqrt(x * x + y * y);
        var normal = (X: x / length, Y: y / length);

        // Leave room in front of the Eater for both the strike and the return.
        // The nearest edge includes half the width of the first arm.
        const int rows = 8;
        double width = TentacleWidth * TentacleScale(uber);
        double span = Math.Max(rows - 1, (uber ? 110 : TentacleLength / 1.5) - width);
        double minRange = TentacleClearance + (span + width) * 0.5;
        double range = Math.Max(at == from ? 0 : length, minRange);

        // Quantize a single tangent so the two banks stay parallel. Only the
        // root needs floor under it. Never move a neighbour to fit a missing arm.
        int dx = (int)Math.Round(TentacleLength * normal.Y);
        int dy = -(int)Math.Round(TentacleLength * normal.X);
        for (int row = 0; row < rows; row++)
        {
            double across = range + span * (row / (rows - 1d) - 0.5);
            int ax = from.X + (int)Math.Round(normal.X * across - dx * 0.5);
            int ay = from.Y + (int)Math.Round(normal.Y * across - dy * 0.5);
            var a = (ax, ay);
            var b = (ax + dx, ay + dy);
            bool left = row % 2 == 0;
            var root = left ? a : b;
            if (!CanSpawnTentacle(player, root)) continue;
            double delay = uber || left ? 0 : 0.1;
            tentacleEmerges.Add((now + delay, root, left ? b : a, false));
        }
    }

    // epic_slam_01 starts retracting at 4.460. At scale 2.25 the tip reaches
    // the 92-cell lane at ~4.61. Forward reach of vine_jntBnd_48 in cells,
    // sampled every 100 ms until the tip crosses the root (5.79).
    const double Retract = 4.6;
    static readonly double[] Reach = [92, 88.3, 83, 76.8, 69.9, 62.5, 54.4, 46.1, 36.8, 25.5, 14.9, 5.9, 0];

    // One return per bank. Test the relative motion across the whole tick
    // so neither a moving target nor a delayed frame can skip the contact.
    sealed class Withdrawal(double start, MonsterAttack hit)
    {
        public readonly double Start = start;
        public readonly double End = start + 0.1 * (Reach.Length - 1);
        public readonly MonsterAttack Hit = hit;
        public readonly List<((int X, int Y) Tip, (int X, int Y) Root, double Radius)> Lanes = [];
        public readonly HashSet<uint> Struck = [];
        public double Last = start;

        double Progress(double time)
        {
            double frame = (time - Start) / (End - Start) * (Reach.Length - 1);
            int i = Math.Min((int)frame, Reach.Length - 2);
            double remaining = Reach[i] + (Reach[i + 1] - Reach[i]) * (frame - i);
            return 1 - remaining / Reach[0];
        }

        public (int X, int Y)? Contact(Player peer, double until)
        {
            // A blink discards the old path. Never backdate its destination into
            // the portion of the lane the tip already passed before landing.
            double since = Math.Max(Last, peer.Walk.LastDisplacementAt);
            if (since > until) return null;
            // Retain the sampled acceleration when a late tick spans multiple keyframes.
            int key = (int)((since - Start) * 10) + 1;
            for (; key < Reach.Length - 1; key++)
            {
                double boundary = Start + key * 0.1;
                if (boundary >= until) break;
                if (boundary <= since) continue;
                if (Sweep(peer, since, boundary) is { } hitAt) return hitAt;
                since = boundary;
            }
            return Sweep(peer, since, until);
        }

        (int X, int Y)? Sweep(Player peer, double since, double until)
        {
            var a = peer.Walk.Position(since);
            var b = peer.Walk.Position(until);
            double t0 = Progress(since), t1 = Progress(until);
            foreach (var (tip, root, radius) in Lanes)
            {
                double dx = root.X - tip.X, dy = root.Y - tip.Y, length2 = dx * dx + dy * dy;
                double before = (a.X - tip.X) * dx + (a.Y - tip.Y) * dy - t0 * length2;
                double after = (b.X - tip.X) * dx + (b.Y - tip.Y) * dy - t1 * length2;
                if (before * after > 0) continue;
                double f = before == after ? 1 : before / (before - after);
                double across = (a.X - tip.X + f * (b.X - a.X)) * dy - (a.Y - tip.Y + f * (b.Y - a.Y)) * dx;
                if (across * across > radius * radius * length2) continue;
                double contact = t0 + f * (t1 - t0);
                return (tip.X + (int)Math.Round(dx * contact), tip.Y + (int)Math.Round(dy * contact));
            }
            return null;
        }
    }

    readonly List<Withdrawal> withdrawals = [];

    // Unlike a point-to-segment distance, this clips both ends at the straight edges of
    // the marker. A player standing behind a root is outside the strike.
    internal static bool InsideSweep((int X, int Y) pos, (int X, int Y) from, (int X, int Y) end, double halfWidth)
    {
        double dx = end.X - from.X, dy = end.Y - from.Y;
        double x = pos.X - from.X, y = pos.Y - from.Y;
        double along = x * dx + y * dy, length2 = dx * dx + dy * dy;
        double across = x * dy - y * dx;
        return length2 > 0 && along >= 0 && along <= length2 && across * across <= halfWidth * halfWidth * length2;
    }

    async Task Tentacle(Player player, (int X, int Y) root, (int X, int Y) tip, bool small, double start)
    {
        // A barrier may have closed while this arm waited for its bank to rise.
        if (!CanSpawnTentacle(player, root)) return;
        float angle = Facing(root, tip);
        double scale = TentacleScale(!small && IsUber(player));
        if (small)
        {
            if (!uberArena || !await SpawnTentacle(player, root, angle, true, 0, start))
                await Telegraph(player, root, TentacleArt, 1.34, rotation: angle, animation: 0);
            pending.Add((start + 0.681, root, tip, 6 * scale, Attack(player, AtlasBosses.EaterSmallTentacleEffect)));
            return;
        }

        // Writhing Mass already spent the buried part of the clip on the boss's
        // wind-up. Doom spawns its own waves without that wind-up. Both play at 1x.
        double offset = doomPhase ? 0 : TentacleRise;
        async Task Cue(string art, float size, uint clip)
        {
            var obj = new EffectObject(root.X, root.Y, art)
            {
                Scale = size, Flags0 = EffectObject.FixedRotation, Rotation = angle,
                AnimatedFlags = 9, AnimationId = clip
            };
            uint fx = await Effect(player, obj, 6 - offset);
            if (fx == 0) return;
            telegraphs.Add(fx);
            if (offset > 0)
                await SendVisual(Present(), peer => SendWorldRecord(peer, fx,
                    InstanceProtocol.AnimationUpdate(fx, 2, speed: (float)offset), null));
        }
        await Cue(Art + "on_act_tentacleslam.ao", (float)scale, 0);
        if (!uberArena || !await SpawnTentacle(player, root, angle, false, offset, start))
            await Cue(TentacleArt, 2.25f, 2);
        double origin = start - offset;
        double halfWidth = TentacleWidth * scale * 0.5;
        pending.Add((origin + FloorHit, root, tip, halfWidth, Attack(player, AtlasBosses.EaterTentacleSlamEffect)));
        pending.Add((origin + Retract, tip, root, halfWidth, Attack(player, AtlasBosses.EaterTentacleRetractEffect)));
    }

    // A scheduled follow-up is a new cast. Only work from an attack already
    // under way may delay the transition to Doom.
    bool AttackInFlight => pending.Count != 0 || tentacleEmerges.Count != 0 || tentacleRise is not null
        || withdrawals.Count != 0 || beam is not null || dash is not null;

    async Task TickAttacks(Player player, double now)
    {
        if (!AttackInFlight && hungerRemaining == 0) return;
        var watchers = Watchers();
        if (watchers.Length == 0)
        {
            await StopAttacks();
            return;
        }
        bool CanTarget(Player target) => DrownOrbs.CanTarget(target)
            && ReferenceEquals(target.Area, area) && watchers.Contains(target);
        if (!player.AiEnabled || now >= nextDashSlam) hungerRemaining = 0;
        if (dash is { } move)
        {
            if (!CanTarget(move.Target))
            {
                dash = null;
                hungerRemaining = 0;
            }
            else if (now >= move.Start + LiftOff)
            {
                dash = null;
                await LaunchSlam(move.Target, move.Start, now);
            }
        }
        if (beam is { } cast) await TickBeam(player, cast, now);
        if (tentacleRise is { } rise)
        {
            if (!CanTarget(rise.Target)) tentacleRise = null;
            else if (now >= rise.At)
            {
                tentacleRise = null;
                if (now - rise.At < FloorHit - TentacleRise)
                    QueueTentacleWaves(player, rise.Target.Walk.Position(now), now);
            }
        }
        if (tentacleEmerges.Count > 0)
        {
            // Start the cue and its damage clock together. A late frame must not merge
            // two volleys or land an overdue hit before its warning has played.
            tentacleEmerges.RemoveAll(t => now - t.At >= (t.Small ? 0.681 : 2.275));
            double first = tentacleEmerges.Count > 0 ? tentacleEmerges.Min(t => t.At) : double.PositiveInfinity;
            if (now >= first)
            {
                double shift = now - first;
                for (int i = tentacleEmerges.Count - 1; i >= 0; i--)
                {
                    var t = tentacleEmerges[i];
                    if (t.At > first)
                    {
                        if (shift >= 0.1) tentacleEmerges[i] = t with { At = t.At + shift };
                        continue;
                    }
                    tentacleEmerges.RemoveAt(i);
                    await Tentacle(player, t.From, t.End, t.Small, now);
                }
            }
        }
        // Large tentacles share a hit across the whole bank. Each overlapping
        // small arm has its own contact, even when the whole ring falls together.
        var due = pending.Where(hit => hit.At <= now).GroupBy(hit => (hit.At, hit.Hit.SkillId)).ToArray();
        foreach (var wave in due)
        {
            var strike = wave.First();
            bool overlap = strike.Hit.SkillId == AtlasBosses.Skill(Variety, AtlasBosses.EaterSmallTentacleEffect);
            foreach (var part in wave) pending.Remove(part);
            if (strike.Hit.SkillId == AtlasBosses.Skill(Variety, AtlasBosses.EaterTentacleRetractEffect))
            {
                var pull = new Withdrawal(strike.At, strike.Hit);
                foreach (var part in wave) pull.Lanes.Add((part.From, part.End, part.Radius));
                withdrawals.Add(pull);
                continue;
            }
            if (strike.Hit.SkillId == AtlasBosses.Skill(Variety, AtlasBosses.EaterDashSlamEffect)
                || strike.Hit.SkillId == AtlasBosses.Skill(Variety, AtlasBosses.EaterSlamEffect))
                await Effect(player, strike.From, SlamArt, 4, (float)(strike.Radius / 46));
            foreach (var peer in Watchers())
            {
                var at = peer.Walk.Position(now);
                foreach (var part in wave)
                {
                    bool inside = part.From == part.End
                        ? Distance(at, part.From) <= part.Radius
                        : InsideSweep(at, part.From, part.End, part.Radius);
                    if (!inside) continue;
                    await Hit(peer, part.Hit, part.From);
                    if (!overlap || peer.PlayerLife == 0) break;
                }
            }
        }
        for (int i = withdrawals.Count - 1; i >= 0; i--)
        {
            var pull = withdrawals[i];
            double until = Math.Min(now, pull.End);
            foreach (var peer in Watchers())
            {
                if (pull.Struck.Contains(peer.Id) || pull.Contact(peer, until) is not { } contact) continue;
                pull.Struck.Add(peer.Id);
                await Hit(peer, pull.Hit, contact);
            }
            pull.Last = until;
            if (now >= pull.End) withdrawals.RemoveAt(i);
        }
    }

    async Task StopAttacks()
    {
        dash = null;
        hungerRemaining = 0;
        beam = null;
        tentacleRise = null;
        withdrawals.Clear();
        tentacleEmerges.Clear();
        pending.Clear();
        foreach (uint fx in telegraphs) await RemoveEffect(fx);
        telegraphs.Clear();
    }
}
