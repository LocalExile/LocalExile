using System.Runtime.CompilerServices;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

static partial class Sirus
{
    static readonly Store<Player, Exposure> Exposures = new();
    sealed class Exposure
    {
        public double Dps, BeamUntil, NextBeam;
        public int BeamStacks;
        public ushort BeamBuff;
        public readonly double[] DotCarry = new double[5];
    }
    static ushort[] ClearExposure(Player c)
    {
        if (!Exposures.TryGetValue(c, out var e)) return [];
        ClearCorruptedBlood(c);
        c.Degens[e] = 0;
        e.Dps = 0; e.BeamStacks = 0; e.BeamUntil = 0;
        // The beam's buff ends.
        c.Area.Buffs.ClearRow(c.Id, 1525);
        bool had = e.BeamBuff != 0; e.BeamBuff = 0;
        Array.Clear(e.DotCarry); return had ? [1] : [];
    }
    static async Task RemoveExposure(Player c)
    {
        ushort[] buffs = ClearExposure(c);
        if (buffs.Length == 0 || c.Closed || c.LeavingArea) return;
        await RefreshPlayerStats(c);
    }
    static async Task RefreshPlayerStats(Player c)
    {
        c.Pools = PoolsFor(c, c.Pools.Level); c.ApplyMovementSpeed();
        await SendPlayerStatSnapshot(c, () => PlayerStatsOffFrames(c), null);
    }
    internal static Dictionary<uint, int> PlayerStats(Player c, Dictionary<uint, int> stats)
    {
        if (Exposures.TryGetValue(c, out var e) && e.BeamUntil > AreaTime(c))
        {
            foreach (var (name, value) in new[] { (global::Stat.ActionSpeedMinusPct, e.BeamStacks * 6), (global::Stat.BaseDamageTakenPlusPct, e.BeamStacks * 10) })
                if (name is var key) stats[key] = stats.GetValueOrDefault(key) + value;
        }
        return stats;
    }
    sealed record Deferred(double At, int Generation, (int X, int Y) From, (int X, int Y) Aim);
    /// <summary>A child skill the parent action spawns at its own contact time (the Die volley's three
    /// GeometrySpell beams). Sent as its own 0x1ab so the client plays that child's clip and draws its art.
    /// It carries no action generation: the parent action has already been sent, so its blasts still play
    /// when the controller starts the next action.</summary>
    sealed record TimedAnimation(double At, int Generation, byte Animation, float Seconds);
    sealed record Hit(double At, int Generation, int Group, int Effect, (int X, int Y) From, (int X, int Y) To,
        double Radius, bool Beam = false, Player? Track = null, bool ApparitionHit = false, bool ServerVisual = false,
        double Scale = 1);
    sealed class Visual(uint id, (int X, int Y) at, string model, uint? clip, double until, float rotation,
        bool blocking, bool temporary, float scale = 1)
    {
        public readonly uint Id = id;
        public readonly (int X, int Y) At = at;
        public readonly string Model = model;
        public readonly uint? Clip = clip;
        public readonly double Until = until;
        public readonly float Rotation = rotation;
        public readonly bool Blocking = blocking;
        public readonly bool Temporary = temporary;
        /// <summary>The object's scale: `deathzone.ao` is authored for the whole arena's death zone and has to be
        /// shrunk to one burning pit.</summary>
        public readonly float Scale = scale;
        /// <summary>Set for a real object type (a wall) instead of a plain effect: its `0x2bb` blob.</summary>
        public Func<byte[]>? Blob;
        public uint BlobType;
        /// <summary>The cells the object's own hull covers, as the server's walk map holds them while it stands.</summary>
        public HashSet<(int X, int Y)>? Barrier;
    }
    sealed class StormState(uint id, SpawnedMonster monster, double born, double angle)
    {
        public readonly uint Id = id; public readonly SpawnedMonster Monster = monster;
        public double Born = born;
        public readonly double Angle = angle;
        /// <summary>The last `active_skill_area_of_effect_radius_+%_final` sent for this storm, so the swell is only
        /// pushed when it actually changes instead of every pulse.</summary>
        public int Swell = -1;
        public double Next;
        /// <summary>Set for the storm an intermission creates at his feet, so only that one swells and the arena's
        /// six standing storms keep their authored size.</summary>
        public bool Forming;
        public bool Mobile => Monster.Variety?.Id == Storm;
    }
    sealed record Patch((int X, int Y) At, double Until, double Radius, int Effect);
    sealed class Quad(double from, double until, double angle, int arms = 4)
    {
        public readonly double From = from, Until = until, Angle = angle;
        public readonly int Arms = arms;
    }
    internal sealed partial class Fight
    {
        readonly List<Hit> hits = [];
        readonly List<Deferred> deferred = [];
        readonly List<TimedAnimation> animations = [];
        readonly List<Visual> visuals = [];
        readonly List<StormState> storms = [];
        readonly List<Patch> patches = [];
        readonly List<Quad> quads = [];
        readonly HashSet<(int, Player, uint)> struck = [];
        readonly Dictionary<(Player, uint), (ArenaHazards.GroundCarry Shielded, double BypassingChaos)> carry = [];
        int group, special, apparitionRotation;
        /// <summary>`Sirus_Trace=1` logs every decision and every gate that holds (the splitter lives here, in the
        /// server, not in the client: the client only plays the action it is sent).</summary>
        static readonly bool ProcessTrace = Environment.GetEnvironmentVariable("Sirus_Trace") == "1";
        bool traceEnabled;
        /// <summary>True from the moment a storm intermission starts until he is back in reach: the body carries a
        /// temporary cannot-be-damaged stat for that whole window (the wiki's "he becomes invulnerable").</summary>
        bool intermissionInvulnerable;
        bool Trace => traceEnabled;
        double gateLogged;
        (int X, int Y) mazeCentre;
        /// <summary>When the maze ends: the meteor's own contact in `meteor_maze_01`, 2006 ms of its 3500 ms clip. The
        /// walls, the damage and the falling meteor are one moment — the client plays the descent on its own clock and
        /// the server cannot move it, so waiting longer only left the ring standing after the rock had already landed,
        /// which read as the meteor dropping too early (live 2026-12-06).</summary>
        const double MazeRunSeconds = 2.006;
        /// <summary>`meteor_rain.ao`'s own `contact`: a meteor spawns, warns on the ground at 0.000, and lands
        /// 1.9200 s later. The damage has to wait for that or it lands while the rock is still in the air.
        /// `meteor_shower_small_01`'s 240 ms contact is when the cast releases the rain, not a landing.</summary>
        const double MeteorFuseSeconds = 1.92;
        /// <summary>`10946`'s `base_skill_effect_duration`, in seconds. `10945` is the same ground fire with
        /// `infinite_skill_effect_duration`, and using it left a permanent firestorm under the arena.</summary>
        const double MeteorGroundSeconds = 6;
        /// <summary>The beam bomb's rotation, from the client's own slot 35/36: state 4 adds `0.17453292` rad (10°) per
        /// second to `+0x384`. The server's geometry turned at 0.32 rad/s, nearly twice that, so the damage arms swept
        /// ahead of the beams the client drew — slowly at first, which is why it looked right on some casts and wrong on
        /// others (live 2026-12-06).</summary>
        const double QuadSpin = 0.17453292;
        /// <summary>How wide the exit lane is, in cells: the distance from the lane's centre line within which no wall is
        /// built. A wall's hull closes a couple of cells around its centre, so the lane has to be wider than the walk
        /// gap the player needs. 20 leaves a corridor several bodies wide even after the hulls of the walls beside it
        /// reach in.</summary>
        const double MazeGapCells = 20;
        /// <summary>The bearing of the way out. Every ring's gap sits on it, so the openings line up into one radial
        /// corridor from the centre to open ground instead of a zig-zag the ranks themselves block.</summary>
        const double MazeLane = .7;
        readonly Dictionary<uint, (int X, int Y)> mazeReturn = new();
        uint ringFx;
        (int X, int Y) ringAt;
        double specialUntil, lastGround, corridorOpenUntil;
        void CancelCombat() { hits.Clear(); deferred.Clear(); animations.Clear(); struck.Clear(); special = 0; mazeReturn.Clear(); corridorOpenUntil = 0; if (body is not null) { body.ActionGeneration++; body.SwingGeneration = null; } }
        void RegisterStorm(uint key, SpawnedMonster m, double now, bool forming = false)
        {
            // Already tracked. `Initialize` re-scans every storm on every call, so `Born` must not be refreshed
            // here: it is when the storm actually appeared, and overwriting it made every storm look ancient and
            // skipped the swell window. Only a forming storm needs anything, and it takes the new time because the
            // intermission is what just created it.
            if (storms.FirstOrDefault(s => s.Id == key) is { } known)
            {
                if (forming) { known.Forming = true; known.Swell = -1; known.Born = now; }
                return;
            }
            var at = m.Walk.Position(now);
            double a = Math.Atan2(at.Y - scene.Centre.Y, at.X - scene.Centre.X);
            if (Distance(at, scene.Centre) < 10) a = Math.PI * -.3 + Round * .7;
            storms.Add(new(key, m, now, a) { Forming = forming });
        }
        async Task Retire(Player c, uint actor)
        {
            if (actor == 0) return;
            if (c.Area.Monsters.Remove(actor, out var m)) { m.NoRewards = true; m.Life = 0; m.Dead = true; m.ActionGeneration++; }
            c.Instance.World.MonsterOrigins.TryRemove(actor, out _);
            await Remove(actor);
        }
        /// <summary>The formation knockback. A storm charges for its first 3 s and pulses, shoving everyone
        /// inside the new storm's footprint outward (the wiki's "a pulsating knockback pushes players away
        /// until it reaches full size"); after that it drifts instead. Client side this is the eight
        /// `AtlasOrionDeathZoneShockwave` rows 7074-7081, one step of `active_skill_area_of_effect_radius_+%_final`
        /// per pulse, so the ring grows as it goes.
        ///
        /// The pulse is a hit, not a shove: it carries a small amount of damage, so it triggers leech, on-hit
        /// recovery and "when hit" effects the way the live game does. It is deliberately small — the storm's
        /// own degeneration is what kills — and it is sent as one `CommitMonsterHitLocked` per pulse so the
        /// client shows a hit rather than a silent teleport.</summary>
        async Task StormPulses(Player c, double now)
        {
            if (now < stormPulseAt) return;
            stormPulseAt = now + .6;
            foreach (var s in storms.Where(s => s.Mobile).ToArray())
            {
                var at = s.Monster.Walk.Position(now);
                int step = (int)Math.Clamp((now - s.Born) / 3d * 7, 0, 7);
                double radius = 14 + step * 3;
                // The storm does not simply appear at full size: it swells slowly while it charges, then snaps out
                // to its real footprint just before it starts drifting. Two different numbers matter here and mixing
                // them up is what made the cloud fill the screen: `AtlasExile5DeathZoneMobile.ot` authors
                // `base_actor_scale_+% = -80`, so the actor is already only a fifth of its model, and this stat is
                // an *additional* percentage on top of that. Values near 0 therefore mean "authored size", and the
                // swell has to run from a strongly negative value up to 0 — not from 0 upward.
                // `1972 actor_scale_+%` is what actually resizes the drawn model; the area-of-effect stat only
                // changes skill reach and left the cloud untouched. `AtlasExile5DeathZoneMobile.ot` authors
                // `base_actor_scale_+% = -80`, so this stacks on top of an already-fifth-size actor: -75 is a tiny
                // cloud and 0 is the authored one.
                double age = now - s.Born;
                int swell = age < 2.4 ? (int)Math.Round(-75 + age / 2.4 * 75) : 0;
                if (swell != s.Swell) { s.Swell = swell; SetStats(c, s.Id, [(global::Stat.Of("actor_scale_+%"), swell)]); if (Trace) Console.WriteLine($"[Sirus] storm 0x{s.Id:x} swell {swell}% at {age:F2}s"); }
                foreach (var p in Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray())
                {
                    var pa = p.Walk.Position(now);
                    double d = Distance(pa, at);
                    if (d >= radius) continue;
                    double a = d < .001 ? AreaRng(c).NextDouble() * Math.Tau : Math.Atan2(pa.Y - at.Y, pa.X - at.X);
                    var to = p.Layout.Near((at.X + (int)(Math.Cos(a) * radius), at.Y + (int)(Math.Sin(a) * radius)));
                    p.Walk.Teleport(to.X, to.Y, now);
                    await SendWorldRecord(p, p.Id, InstanceProtocol.Teleport(p.Id, to.X, to.Y), "[Sirus] storm formation knockback");
                    // The small hit that goes with the shove. `6833` is the storm's own degeneration row, so the
                    // pulse reads as part of the same hazard rather than as a separate spell.
                    var push = new Hit(now, s.Monster.ActionGeneration, ++group, 6833, at, pa, radius);
                    await Damage(p, push);
                }
            }
        }
        /// <summary>The safe zone does not delete the arena's storms: the wiki's ring pushes them out and
        /// holds them outside, so a storm that a descend finds inside is walked outwards instead of retired
        /// (which used to eat one of the six stationary storms the layout places for good).</summary>
        async Task PushStormsOut(Player c, (int X, int Y) at, double radius)
        {
            foreach (var s in storms.ToArray())
            {
                var stormAt = s.Monster.Walk.Position(AreaTime(c));
                double d = Distance(stormAt, at);
                if (d >= radius || d < .001) continue;
                double a = Math.Atan2(stormAt.Y - at.Y, stormAt.X - at.X);
                var to = (X: at.X + (int)(Math.Cos(a) * radius), Y: at.Y + (int)(Math.Sin(a) * radius));
                if (!c.Layout.WalkableFor(to.X, to.Y, 1)) continue;
                await Teleport(c, s.Id, to, AreaTime(c));
            }
        }
        async Task ClearWalls(Player c)
        {
            foreach (var fx in visuals.Where(v => v.Blocking).ToArray())
            { visuals.Remove(fx); foreach (var p in players) await DropVisual(p, fx); }
        }
        async Task ClearTemporary(Player c)
        {
            hits.Clear(); patches.Clear(); quads.Clear();
            foreach (var v in visuals.Where(v => v.Temporary).ToArray())
            { visuals.Remove(v); foreach (var p in players) await DropVisual(p, v); }
        }
        async Task ClearHazards()
        {
            ClearAllExposure();
            foreach (var p in players) foreach (var fx in visuals) await DropVisual(p, fx);
            visuals.Clear();
            foreach (var s in storms.ToArray()) await Retire(players[0], s.Id);
            storms.Clear(); patches.Clear(); quads.Clear();
        }
        /// <summary>The fight's safe zone: the arena band (`Orion_Arena.ao`) stood where he is, in every phase but the
        /// last. The band hangs off the arena's middle marker in the client, which this arena does not place, so it is
        /// re-stood whenever he moves (a blink, an emerge) and taken down for the final phase.</summary>
        async Task KeepRing(Player c, double now)
        {
            if (Round >= 3)
            {
                if (ringFx == 0) return;
                if (visuals.FirstOrDefault(v => v.Id == ringFx) is { } gone)
                { visuals.Remove(gone); foreach (var p in players) await DropVisual(p, gone); }
                ringFx = 0;
                return;
            }
            var at = Position(now);
            if (ringFx != 0 && Distance(at, ringAt) <= 6) return;
            if (ringFx != 0 && visuals.FirstOrDefault(v => v.Id == ringFx) is { } old)
            { visuals.Remove(old); foreach (var p in players) await DropVisual(p, old); }
            ringAt = at;
            ringFx = await Fx(c, at, AtlasBosses.SirusArenaArt, now + 600, clip: 0, temporary: false);
        }
        async Task<double> Cast(Player c, uint actor, int effect, (int X, int Y) aim, double now,
            int? animationEffect = null, int? castMs = null)
        {
            var m = c.Area.Monsters[actor]; var from = m.Walk.Position(now);
            var attack = Attack(c, m.Variety!, m.Level, effect);
            if (animationEffect is int visualEffect && visualEffect != effect)
            {
                var visual = Attack(c, m.Variety!, m.Level, visualEffect);
                attack = visual with { Damage = attack.Damage, Seconds = attack.Seconds };
            }
            if (castMs is int durationMs) attack = attack with { Seconds = durationMs / 1000d };
            int generation = ++m.ActionGeneration; m.SwingGeneration = null; m.BusyUntil = now + attack.Seconds;
            // `ActionStarted` and `ActionEnded` in one packet cancel the action before the client has played
            // any of it: `0x1ab` makes the client look up `GrantedEffects.Animation`, pick the `.act` entry and
            // start the clip, so the clip needs the action to stay open for its cast time. The Die volley is
            // the case that shows it — `8098` is `EmptyActionSpell` and draws nothing itself; its beams are
            // `beam_03`'s `on_act/beam_03/on_act_beam_03.ao` effect clause, which never plays if the action
            // ends immediately. `Monsters.MonsterSwingCore` ends actions the same way, with `SendAfter`.
            await All(actor, [InstanceProtocol.ActionStarted(actor, from.X, from.Y, aim.X, aim.Y, attack.SkillId,
                c.NextActionSequence(), 0x0408)], true);
            // The client starts the clip when the packet above arrives, which is later than `now`. Return that
            // later moment: a caller that schedules contacts off the clip's own event times has to measure them
            // from the client's start, or every blast lands a little early and the beam leaves the hand before
            // the cast pose reaches it.
            double started = Math.Max(now, AreaTime(c));
            SendAfter(c, attack.Seconds, async () =>
            {
                if (body is null || body.ActionGeneration != generation) return;
                await All(actor, [InstanceProtocol.ActionEnded(actor)], true);
            });
            return started;
        }
        async Task Combat(Player c, double now)
        {
            traceEnabled = ProcessTrace || DebugControls.Trace;
            // The corridor ends early only once its volley is over: the players are teleported into the corridor's
            // middle, which is a handful of cells from where he stands at its mouth, so testing the distance alone
            // cancelled the phase the moment someone walked toward him and made it last a second or two instead of
            // its six (live 2026-12-06). `corridorOpenUntil` is the volley's own end.
            if (special == 1 && now >= corridorOpenUntil && Distance(c.Walk.Position(now), Position(now)) < 10)
            {
                CancelCombat(); body!.LifePhases!.DamageTakenPercent = BaselineDamage(c);
                await Basic(c, id, "ChangeToStance" + (Round == 3 ? "2Immediate" : "1Immediate"), now, .1);
                await ClearWalls(c); ready = now + 1; return;
            }
            if (special != 0 && now >= specialUntil)
            { special = 0; body!.LifePhases!.DamageTakenPercent = BaselineDamage(c); }
            if (now < ready || special != 0 || InGracePeriod(c))
            {
                // `Sirus_Trace=1`: the gate is why a skill can be missing for minutes (a phase that never ends, or a
                // grace period), so it is reported while it holds, at most every 2 s.
                if (Trace && now >= gateLogged + 2)
                {
                    gateLogged = now;
                    Console.WriteLine($"[Sirus] gate: ready in {ready - now:F1}s, special={special}"
                        + $" ({specialUntil - now:F1}s left), grace={InGracePeriod(c)}");
                }
                return;
            }
            int[] cycle = Round == 3 ? [0, 1, 4, 0, 5, 1, 2, 0, 3, 1] : [0, 1, 0, 2, 0, 3, 1];
            var debug = DebugControls;
            int slot = rotation % cycle.Length;
            if (!debug.PauseRotation) rotation++;
            int kind = cycle[slot];
            DebugRequest? request = debug.Request;
            DebugTuning tuning = debug.Tuning;
            // An explicit localhost-only one-shot request takes precedence over the process-level pin and profile pin.
            // A profile tuning skill is also a pin, while null leaves the encounter rotation in control.
            int pin = TestSkill >= 0 ? TestSkill : debug.PinnedSkill ?? tuning.Skill ?? -1;
            int? animationEffect = null;
            int? castMs = null;
            if (request is not null)
            {
                kind = request.Skill ?? tuning.Skill ?? 0;
                animationEffect = request.AnimationEffect;
                castMs = TestSkill < 0 && tuning.Skill == kind ? tuning.CastMs : null;
            }
            else if (pin >= 0) kind = pin;
            bool tuningApplies = TestSkill < 0 && tuning.Skill == kind;
            if (tuningApplies)
            {
                animationEffect ??= tuning.AnimationEffect;
                castMs ??= tuning.CastMs;
            }
            // A pinned skill is the one to watch: the storm rule below would otherwise reroute a pinned corridor
            // or maze to DIE for good, because the arena's six stationary storms sit near every cast point.
            bool stormRerouted = pin < 0 && request is null && (kind is 2 or 3)
                && storms.Any(s => Distance(Position(now), s.Monster.Walk.Position(now)) < 90);
            if (stormRerouted) kind = 1;
            if (Trace)
                Console.WriteLine($"[Sirus] pick: round {Round + 1} slot {slot}/{cycle.Length} -> kind {kind}"
                    + $"{(stormRerouted ? " (storm reroute)" : "")}{(TestSkill >= 0 ? $" (pinned {TestSkill})" : "")}"
                    + $", storms {storms.Count}");
            if (request is not null)
                Console.WriteLine($"[Sirus debug] request {request.Id} -> kind {kind} ({new[] { "beam", "DIE", "meteor maze", "corridor", "rotating beams", "clone circle" }[kind]}) round {Round + 1}");
            var from = Position(now); var aim = c.Walk.Position(now);
            body!.LifePhases!.DamageTakenPercent = BaselineDamage(c);
            if (kind == 0)
            {
                // The client's own level-85 twins: `7013` is `AtlasExileOrionSpammableBeamBlastUber` and
                // `7014` its final-phase form, +50% final AoE radius and one stack of Corrupted Blood.
                int effect = Pick(c, Round == 3 ? 7012 : 7008, Round == 3 ? 7014 : 7013);
                var beamAim = aim;
                if (tuningApplies && (tuning.AngleDegrees is not null || tuning.DistanceCells is not null))
                {
                    double dx = aim.X - from.X, dy = aim.Y - from.Y;
                    double length = Math.Sqrt(dx * dx + dy * dy);
                    double angle = Math.Atan2(dy, dx) + (tuning.AngleDegrees ?? 0) * Math.PI / 180;
                    length = Math.Clamp(length + (tuning.DistanceCells ?? 0), 1, 200);
                    beamAim = (from.X + (int)Math.Round(Math.Cos(angle) * length),
                        from.Y + (int)Math.Round(Math.Sin(angle) * length));
                }
                double started = await Cast(c, id, effect, beamAim, now, animationEffect, castMs);
                double castSeconds = castMs is int duration ? duration / 1000d : Attack(c, body.Variety!, body.Level, effect).Seconds;
                var beamEnd = tuningApplies && (tuning.AngleDegrees is not null || tuning.DistanceCells is not null)
                    ? beamAim : Extend(from, beamAim, 150);
                hits.Add(new(started + .672 * castSeconds / 1.5, body.ActionGeneration, ++group,
                    effect, from, beamEnd, 3, Beam: true));
                ready = Math.Max(now, started) + castSeconds + .3;
            }
            else if (kind == 1)
            {
                var at = RingPoint(c, aim, 30 + AreaRng(c).Next(20), now);
                double blinkStarted = await Cast(c, id, 6809, at, now);
                await Teleport(c, id, at, now);
                // `6809` is a 1000 ms action. Sending the volley 0.5 s into it queues the new action behind the
                // teleport, so the client starts `beam_03` only when the teleport finishes — later than this
                // controller's clock. Start the volley from the end of the teleport action instead.
                double blinkSeconds = Attack(c, body.Variety!, body.Level, 6809).Seconds;
                deferred.Add(new(blinkStarted + blinkSeconds, body.ActionGeneration, at, aim));
                // Uber's Die Beam tracks in every phase and the final phase runs six shots instead of
                // three; both are the client's `8099` (`EmptyActionSpellOrionMultiBeam2`, 2.5 s).
                ready = blinkStarted + blinkSeconds + (Round == 3 || Uber(c) ? 2.5 : 2) + 1;
            }
            else if (kind == 2) await Maze(c, now);
            else if (kind == 3) await Corridor(c, now);
            else if (kind == 4) await QuadBeam(c, now);
            else await Clones(c, now);
            if (request is not null)
            {
                var consumed = request;
                SendAfter(c, 0, () =>
                {
                    ConsumeDebugRequest(consumed);
                    return Task.CompletedTask;
                });
            }
            // Pinned skills keep a slower cadence so their full cast and scheduled contacts finish before the next test.
            // Preserve the legacy process setting's four-second hold while allowing the JSON profile to tune its pin.
            if (pin >= 0) ready = Math.Max(ready, now + (TestSkill >= 0 ? 4 : debug.PinHoldSeconds));
            Console.WriteLine($"[Sirus] phase {Round + 1}: {new[] { "beam", "teleport / DIE", "meteor maze", "corridor", "rotating beams", "clone circle" }[kind]}");
        }
        static (int X, int Y) Extend((int X, int Y) from, (int X, int Y) to, double length)
        {
            double a = Math.Atan2(to.Y - from.Y, to.X - from.X);
            return (from.X + (int)(Math.Cos(a) * length), from.Y + (int)(Math.Sin(a) * length));
        }
        (int X, int Y) RingPoint(Player c, (int X, int Y) origin, int radius, double now)
        {
            for (int i = 0; i < 16; i++)
            {
                double a = AreaRng(c).NextDouble() * Math.Tau;
                var at = (X: origin.X + (int)(Math.Cos(a) * radius), Y: origin.Y + (int)(Math.Sin(a) * radius));
                if (c.Layout.WalkableFor(at.X, at.Y, 2) && Distance(at, scene.Centre) < 110
                    && storms.All(s => Distance(at, s.Monster.Walk.Position(now)) > 50)) return at;
            }
            return Position(now);
        }
        /// <summary>The wall's own `Transitionable` states (`OrionBlockingWall1/2.ot`, num_states 3): 1 is the created
        /// state and draws nothing, 2 plays `start` then queues `loop`, 3 plays `end` and `Animated.on_end_end` deletes
        /// the object. `blocking_slams/rig.amd`'s clips are detonate(0), end(1), loop(2), start(3), wait(4).</summary>
        const byte WallCreated = 1, WallLoop = 2, WallEnd = 3;
        /// <summary>The wall object's components in the client's order: a labyrinth door's, because those are the ones
        /// the `0x2bb` blob already writes, with `TriggerableBlockage` among them. The model is what makes it our wall:
        /// the client closes the cells of the model it is handed, so this blocks with the original `blocking_0x.ao` art
        /// instead of an effect object, which blocks nothing.</summary>
        static readonly string[] WallComponents =
            ["Positioned", "Pathfinding", "Stats", "Buffs", "Life", "Animated", "Transitionable", "StateMachine", "TriggerableBlockage", "Render"];
        const byte WallTransition = 6;
        /// <summary>The wall object types the corridor and the maze use (the ones the action's collector preloads,
        /// `MiscObjects` 352/353). They are the only wall types the client's own object-type register holds, because
        /// the register is built from its dat tables; a labyrinth door's path is not registered and the create throws
        /// "Unknown object type".</summary>
        const string CorridorWallType = "Metadata/Monsters/AtlasExiles/OrionArenaObjects/OrionBlockingWall2";
        const string MazeWallType = "Metadata/Monsters/AtlasExiles/OrionArenaObjects/OrionBlockingWall1";
        static readonly Dictionary<string, StateMachineData?> WallStates = new(StringComparer.Ordinal);
        /// <summary>The wall type's shared states. The client compares their count and throws "Number of shared states is
        /// different on client and server!" when the create does not carry the type's own list.</summary>
        static StateMachineData? StatesFor(string type)
        {
            lock (WallStates)
            {
                if (WallStates.TryGetValue(type, out var known)) return known;
                global::GameServer.Core.ClientRow? row = null;
                foreach (var (name, candidate) in ObjectTypes.All())
                    if (name == type) { row = candidate; break; }
                if (row is null) return WallStates[type] = null;
                return WallStates[type] = ObjectTypes.StateMachine(row.Value, ObjectTypes.SharedStates());
            }
        }
        async Task<uint> Wall(Player c, (int X, int Y) at, string art, double until, float rotation, string? type = null)
        {
            string kind = type ?? CorridorWallType;
            var fx = new Visual(c.Instance.World.NewMonsterId(), at, art, null, until, rotation, blocking: true, temporary: true)
            {
                Blob = () => LabyrinthTrials.Blob(WallComponents, art, at.X, at.Y, rotation, 1, WallCreated, null,
                    blockage: true, blocked: true, states: StatesFor(kind)),
                BlobType = InstanceEntities.ObjectTypeHash(kind),
                Barrier = ServerLevels.ModelWalkCells(art, at.X, at.Y, rotation),
            };
            visuals.Add(fx);
            foreach (var p in Present.ToArray()) await CreateFx(p, fx);
            // The wall's own `.ot` (`OrionBlockingWall1/2.ot`) is what draws it: `on_transition_to_2` plays `start` and
            // queues `loop`, and the rig (`blocking_slams/rig.amd`: detonate(0), end(1), loop(2), start(3), wait(4))
            // holds the rock and lava in `loop`. But `start` is the collapse — the wall comes up through a burst of
            // debris, which the original does not show (the original's walls simply stand and later vanish, live
            // 2026-12-05). So the object is created at 1 (which plays nothing) and its animation is set to `loop`
            // directly, skipping the `start` step.
            Animate(c, fx.Id, WallLoop, AreaTime(c));
            return fx.Id;
        }
        /// <summary>Steps a created object's Transitionable at a later moment (a wall's rise, its settle, its end).</summary>
        void Transition(Player c, uint id, byte state, double at)
        {
            double delay = Math.Max(0, at - AreaTime(c));
            SendAfter(c, delay, async () =>
            {
                if (body is null || stopped || c.Closed || c.LeavingArea) return;
                foreach (var p in Present.ToArray())
                    await SendWorldRecord(p, id, () => InstanceEntities.TransitionableUpdate(id, WallTransition, state));
            });
        }
        /// <summary>The maze's rings, by their count: `MiscAnimated` 3779/3780/3781 `meteor_100/150/200.ao`. The ring
        /// art carries its own radius (the `.pet` names are `meteor_head_100`/`150`/`200`, so 10/15/20 cells), and the
        /// wall rank stands just outside it.</summary>
        static readonly string[] MazeRingArt =
            ["meteor/meteor_100.ao", "meteor/meteor_150.ao", "meteor/meteor_200.ao"];
        /// <summary>The ring's wall radius in cells. The ring art's own shockwave (`meteor_wind_100/150/200.pet`)
        /// scales to 163/258/470 units, so 16, 26 and 47 cells: one ring every 15 cells.</summary>
        static readonly double[] MazeRingRadius = [16, 26, 47];
        async Task Maze(Player c, double now)
        {
            // The client's `OrionCircleMazeBlast` runs a six-state machine (`+0x328`, 0 → 5) and this follows it
            // (`game/sirus-client.md`): the preparation reads the circle count (client stat 10845) and the duration
            // (stat 360 + N × stat 3250), the centre is the apparition's cell, the rings are built one every 0.2 s,
            // the warning object is raised with radius 20 × N, the action clones itself for one more ring, and the
            // last thing that happens is the release.
            //
            // The circle count is the skill's own stat: the three maze skills (10949/10950/10951) carry it as 1, 2 and 3
            // (`GrantedEffectStatSets` 10910/10911/10912, `ConstantStats` 10844 → 1/2/3), so the phase picks the skill
            // and the skill carries the number.
            int effect = Round == 3 ? 10951 : Round == 2 ? 10950 : 10949;
            int rings = Math.Clamp(Stat(c, effect, body!.Level, global::Stat.OrionCircleMazeNumberOfCircles), 1, 3);
            double duration = (Stat(c, effect, body.Level, global::Stat.BaseSkillEffectDuration)
                + rings * Stat(c, effect, body.Level, global::Stat.BaseSecondarySkillEffectDuration)) / 1000d;
            // The phase holds for the run, not for the clip: `meteor_maze_01` is 3500 ms and the skill's stat duration
            // (stat 360 + N × stat 3250) is only N seconds, but the walls stand and the damage waits for
            // `MazeRunSeconds`, so the phase has to outlast that or he starts a new action with the maze still up.
            special = 2; specialUntil = ready = now + Math.Max(duration, MazeRunSeconds + .5);
            // The centre is the apparition's cell (the global `AtlasExile5ApparitionDetached.ot` sets it), or his own
            // position when there is none.
            mazeCentre = c.Area.Monsters.TryGetValue(apparition, out var app) && app is not null
                ? app.Walk.Position(now) : Position(now);
            // The action, not a pose: the client's `OrionCircleMazeBlast` class runs the maze — it plays
            // `meteor_maze_01` (3500 ms, `create_maze` at 461 ms) and builds the ring, the warning and the meteor
            // itself. Sending only the pose left him standing while the server drew everything, which doubled the
            // descent (the server's warning plus the client's meteor) and left fire everywhere (live 2026-12-05).
            await Voice(5677);
            await Cast(c, id, effect, mazeCentre, now);
            // The teleport in: `MiscAnimated` 3777 `warp_down.ao` at his cell and 3778 `maze_warp.ao` where they land.
            await Fx(c, Position(now), Art + "warp_down.ao", now + 1, clip: 0);
            // The players are pulled in with the maze, not after it: the walls are already standing by then, so the
            // first thing they see is the ring they have to run out of. Pulling them in at 1.0 s while the meteor
            // landed at 2.006 s left about a second to cross 16 to 47 cells, which is not a run, it is a coin flip
            // (live 2026-12-06). The meteor's own contact is moved out below to keep the gap.
            foreach (var p in Present.Where(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), mazeCentre) < 180).ToArray())
            {
                var at = p.Layout.Near((mazeCentre.X + 3, mazeCentre.Y + 3));
                mazeReturn[p.Id] = p.Walk.Position(now);
                var pulled = p;
                SendAfter(c, Math.Max(0, now + .15 - AreaTime(c)), async () =>
                {
                    if (stopped || pulled.Closed || pulled.LeavingArea) return;
                    await FadeTeleportPlayer(pulled, at, "Sirus meteor maze", freeze: false);
                });
            }
            // The wall ranks: the client's rings are visual, the walls are the server's (`OrionBlockingWall1` is a
            // real object with `TriggerableBlockage`). Each ring stands on the ring art's own circle, whose
            // shockwave scales to 163/258/470 units — 16, 26 and 47 cells.
            //
            // Every ring's gap is at the **same** angle: with the gaps spread around the circle, a ring's gap opened
            // into the next ring's wall and the way out was walled off (the gap was there to look at and could not be
            // walked through; live 2026-12-05).
            //
            // That shared angle is also why the only way out was the gate: a straight ray from the centre through one
            // gap leaves through the same bearing on every ring, so the player walks one straight line and the ring
            // walls are what stops them at the first rank. The gaps now step by 1.1 rad per ring, so the way out is a
            // zig-zag: out through the inner gap, round to the next bearing, out through the next. The step is under
            // the 2.6 rad the walls skip (2 × the .5 half-width below), so each gap stays reachable from the one
            // before it (live 2026-12-06).
            for (int ring = 0; ring < rings; ring++)
            {
                double radius = MazeRingRadius[Math.Min(ring, MazeRingRadius.Length - 1)];
                for (double a = 0; a < Math.Tau; a += .15)
                {
                    var spot = (X: mazeCentre.X + (int)(Math.Cos(a) * radius), Y: mazeCentre.Y + (int)(Math.Sin(a) * radius));
                    // The way out is decided by the wall's **distance to the exit lane**, not by an angle window. A
                    // wall's hull closes a couple of cells around its centre, so a wall standing just outside the arc
                    // still filled it, and no angle skip could ever clear it — the flood fill measured 261 barrier cells
                    // inside a lane that was supposed to be open (live 2026-12-06). The lane is a straight radial line
                    // at `MazeLane`; a wall whose centre lies within half the lane's width of that line is not built at
                    // all, on every ring, so the openings line up into one corridor from the centre out.
                    double ux = Math.Cos(MazeLane), uy = Math.Sin(MazeLane);
                    double dx = spot.X - mazeCentre.X, dy = spot.Y - mazeCentre.Y;
                    double along = dx * ux + dy * uy, across = Math.Abs(dx * uy - dy * ux);
                    if (along > 0 && across < MazeGapCells / 2) continue;
                    await Wall(c, spot, Art + "blocking_01.ao", now + MazeRunSeconds, (float)(a + Math.PI / 2), MazeWallType);
                }
                // The gap: the way out. `ExitHere.ao` (`MiscAnimated` 3733 `AtlasExileOrionCircleMazeGateway`) has no
                // skin mesh at all — only an `axisboxes.pet`, so it is a marker, not the flare the player sees. The
                // visible gate is `maze_warp.ao` (`MiscAnimated` 3778 `AtlasExileOrionCircleMazeTeleportTo`, the
                // `teleport.amd` rig), so it is the one that stands at the gap.
                // The gap is the way out, so nothing stands in it: the wall loop above skips this arc on every ring.
                // `ExitHere.ao` (`MiscAnimated` 3733 `AtlasExileOrionCircleMazeGateway`) has no skin mesh at all — only
                // an `axisboxes.pet`, so it is a marker, not the flare the player sees. The visible gate is
                // `maze_warp.ao` (`MiscAnimated` 3778 `AtlasExileOrionCircleMazeTeleportTo`), so it is the one that
                // stands at the gap. It is decoration: the player leaves by walking out, not by being teleported.
                // The gate stands at the lane's own bearing, on the ring's radius: the visible marker of the way out.
                var exit = (mazeCentre.X + (int)(Math.Cos(MazeLane) * radius), mazeCentre.Y + (int)(Math.Sin(MazeLane) * radius));
                await Fx(c, exit, Art + "maze_warp.ao", now + 2.5, clip: 0, scale: 1.5f);
                await Fx(c, exit, AtlasBosses.SirusMazeExitArt, now + 2.5, clip: 0, scale: 1.5f);
            }
            // The walls' hulls are not points: each one closes a couple of cells around its centre, and those cells
            // reached into the arc the loop above skipped, so the rank still came out closed — the flood fill measured
            // 1560 barrier cells and a reach of 14.4 against a ring at 16 (live 2026-12-06). Skipping angles can never
            // beat a hull, so the way out is opened directly: every barrier cell inside the lane is dropped.
            if (Trace)
            {
                // How much of the lane the hulls had actually taken, measured before it is cleared: a number well above
                // zero is the proof that skipping angles was never going to work.
                int before = 0;
                foreach (var p in Present.ToArray())
                    foreach (var cells in p.DoorBarriers.Values)
                        foreach (var cell in cells)
                        {
                            double d = Distance(cell, mazeCentre);
                            if (d > MazeRingRadius[Math.Min(rings, MazeRingRadius.Length) - 1] + 12 || d < 1) continue;
                            if (Math.Abs(Math.IEEERemainder(Math.Atan2(cell.Y - mazeCentre.Y, cell.X - mazeCentre.X) - MazeLane, Math.Tau)) < MazeGapCells / 2 / d) before++;
                        }
                Console.WriteLine($"[Sirus] maze lane: {before} barrier cell(s) stood inside the exit lane");
            }
            ClearMazeLane(c, rings);
            if (Trace) await ReportMaze(c, now, rings);
            if (Trace) await ReportMaze(c, now, rings);
            // The meteor lands at the clip's own contact (`meteor_maze_01`, 2006 ms of 3500 ms), and the damage is the
            // warning's radius (20 × N cells) at the centre. The contact is pushed out past the clip to leave a real
            // run: the rings stand 16 to 47 cells from the centre, so 2.0 s was not enough to reach the outermost gap
            // from the middle, and the phase read as "pulled in, immediately hit" (live 2026-12-06). The art still
            // lands at the clip's contact; only the damage waits for the player to have had the run.
            hits.Add(new(now + MazeRunSeconds, body.ActionGeneration, ++group, effect,
                mazeCentre, mazeCentre, 20 * rings));
            // Uber's Desolation of the Awakener (`10945`, the same ground the apparition's meteors leave)
            // is not cleared by the maze: it keeps burning under the arena for the rest of the phase
            // (a phase cannot outlast this, and Ascend's ClearTemporary is what ends it).
            if (Uber(c)) patches.Add(new(mazeCentre, now + duration + 600, 8, 10945));
        }
        /// <summary>`Sirus_Trace=1`: flood-fills the maze from the centre over the cells that are actually walkable once
        /// the walls' barriers are in place, and reports whether the outside is reachable. The first version tested
        /// only `Layout.WalkableFor`, which is the terrain and knows nothing about the walls' `DoorBarriers`, so it
        /// happily reported "WAY OUT OK" for a maze that was sealed — the barrier set has to be consulted too.</summary>
        /// <summary>Opens the way out of the maze by removing the barrier cells that stand in the exit lane. The walls
        /// are solid objects whose hull closes a couple of cells around each centre, so an arc skipped by angle is
        /// still partly filled by the hulls of the walls on either side; the only reliable way to guarantee a corridor
        /// is to take the cells back out. Every player's barrier set is rebuilt after this, so the client and the walk
        /// estimate agree.</summary>
        void ClearMazeLane(Player c, int rings)
        {
            double outer = MazeRingRadius[Math.Min(rings, MazeRingRadius.Length) - 1];
            double reach = outer + 12;
            var lane = new HashSet<(int X, int Y)>();
            for (double d = 0; d <= reach; d += .5)
                for (double off = -MazeGapCells / 2; off <= MazeGapCells / 2; off += .5)
                {
                    double a = MazeLane + off / Math.Max(1, d);
                    lane.Add((mazeCentre.X + (int)Math.Round(Math.Cos(a) * d),
                        mazeCentre.Y + (int)Math.Round(Math.Sin(a) * d)));
                }
            foreach (var p in Present.ToArray())
            {
                bool changed = false;
                foreach (var id in p.DoorBarriers.Keys.ToArray())
                {
                    var cells = p.DoorBarriers[id];
                    if (!cells.Any(lane.Contains)) continue;
                    p.DoorBarriers[id] = new HashSet<(int X, int Y)>(cells.Where(cell => !lane.Contains(cell)));
                    changed = true;
                }
                if (changed) p.UpdateBarrier();
            }
        }
        async Task ReportMaze(Player c, double now, int rings)
        {
            await Task.Yield();
            var barriers = c.Barrier;
            var walk = new HashSet<(int X, int Y)> { mazeCentre };
            var queue = new Queue<(int X, int Y)>();
            queue.Enqueue(mazeCentre);
            double furthest = 0;
            (int X, int Y) reached = mazeCentre;
            int walls = 0;
            while (queue.Count > 0 && walk.Count < 40000)
            {
                var at = queue.Dequeue();
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    var next = (X: at.X + dx, Y: at.Y + dy);
                    if (walk.Contains(next)) continue;
                    if (barriers.Contains(next)) { walls++; continue; }
                    if (!c.Layout.WalkableFor(next.X, next.Y, 1)) continue;
                    walk.Add(next); queue.Enqueue(next);
                    double d = Distance(next, mazeCentre);
                    if (d > furthest) { furthest = d; reached = next; }
                }
            }
            double outer = MazeRingRadius[Math.Min(rings, MazeRingRadius.Length) - 1];
            Console.WriteLine($"[Sirus] maze: rings={rings} outer={outer:F0} barrier cells {barriers.Count},"
                + $" reachable {walk.Count}, furthest {furthest:F1} at ({reached.X}, {reached.Y})"
                + $" -> {(furthest > outer + 4 ? "WAY OUT OK" : "WALLED IN")}");
        }
        async Task Corridor(Player c, double now)
        {
            // The client's own `OrionCorridorBlast` action builds this fight: its collector preloads the wall
            // objects (`MiscObjects` 352/353), the projectile (`Metadata/Projectiles/AtlasOrionCorridorBlast`)
            // and the burst (`MiscAnimated` 3814 `maze_meteor_impact.ao`), and its clip `beam_barrage_01`
            // drives everything through animation events — `create_corridor` (slot 158 derives the direction
            // and the length), the eight `beam_right`/`beam_left` (slot 161, a segment query that clones the
            // action at the corridor origin) and `finish`. Hand-spawning walls, or pushing orbs with `MoveTo`,
            // therefore drew a second copy on top of the client's own.
            //
            // Geometry, from slots 31 and 158 (`game/sirus-client.md`): the action's own position (`+0x130`,
            // the aim sent below) is the corridor origin. Slot 31 picks the cell he teleports to (`+0x318`,
            // within 60 cells of the origin and room-checked) and slot 158 teleports him there, sets the
            // direction to `origin - him` and the length to `|direction| + 75`. He therefore stands at the
            // corridor's mouth and the corridor runs from him, through the origin, 75 cells past it: the
            // player starts at that far end and has to run the corridor to reach him.
            var origin = c.Layout.Near(c.Walk.Position(now));
            // The landing cell cannot be sent: `0x1ab`'s reader (`0x141fe4290`) stops after the skill id and sequence
            // and never consumes a payload, so appending one tore the packet stream and crashed the client
            // (live 2026-12-05). The action class's own serialiser (`0x141d1ec20`) is only read for an action the client
            // builds itself (`+0x11e == 0`). Slot 31 therefore picks the cell and slot 158 teleports him to it.
            //
            // So the server picks its own cell and **overrides** the client's: the cast goes out first, the client moves
            // him on its `create_corridor` contact (461 ms), and the server teleports him to its own cell right after,
            // so the last position the client has is the one the walls and the orbs are built on.
            double start = AreaRng(c).NextDouble() * Math.Tau;
            // His cell: the first cell with body room (a 3 cell clearance) 20 to 40 cells from the player, clear of
            // the storms and inside the arena. The client's own cell is within 60 of the player and room-checked too
            // (slot 31), so this is the same kind of choice; the band starts at 20 because a mouth right next to the
            // player left the corridor only 15 cells long, the orbs reached him almost at once and burst on the wall
            // beside him (live 2026-12-05).
            var mouth = origin;
            for (double radius = 20; radius <= 40 && mouth == origin; radius += 4)
                for (int step = 0; step < 36; step++)
                {
                    double a = start + step * Math.PI / 18;
                    var at = (X: origin.X - (int)Math.Round(Math.Cos(a) * radius),
                        Y: origin.Y - (int)Math.Round(Math.Sin(a) * radius));
                    if (!c.Layout.WalkableFor(at.X, at.Y, 3) || Distance(at, scene.Centre) > 110) continue;
                    if (storms.Any(s => Distance(at, s.Monster.Walk.Position(now)) < 20)) continue;
                    mouth = at;
                    break;
                }
            double angle = Math.Atan2(origin.Y - mouth.Y, origin.X - mouth.X);
            double sideX = Math.Cos(angle + Math.PI / 2), sideY = Math.Sin(angle + Math.PI / 2);
            // Slot 158: `length = |direction| + 75`, so the corridor ends 75 cells past the origin, from the mouth. The
            // end is pulled back until it is inside the arena and off the storms: a corridor whose far end left the
            // arena put its walls (and the orbs that run the whole length) into the boundary, where the terrain stopped
            // them and they burst (live 2026-12-05).
            double span = Math.Sqrt(Math.Pow(origin.X - mouth.X, 2) + Math.Pow(origin.Y - mouth.Y, 2)) + 75;
            var end = origin;
            while (span > 40)
            {
                var at = c.Layout.Near((origin.X + (int)Math.Round(Math.Cos(angle) * span),
                    origin.Y + (int)Math.Round(Math.Sin(angle) * span)));
                if (c.Layout.WalkableFor(at.X, at.Y, 2) && Distance(at, scene.Centre) < 105
                    && storms.All(s => Distance(at, s.Monster.Walk.Position(now)) > 16)) { end = at; break; }
                span -= 5;
                end = c.Layout.Near((origin.X + (int)Math.Round(Math.Cos(angle) * span),
                    origin.Y + (int)Math.Round(Math.Sin(angle) * span)));
            }
            // The cast is held open for its own 7.5 s and the corridor's special flag keeps him from starting another
            // action while it runs. This is the ceiling, not the length: it is replaced below by the moment the last
            // orb's flight ends, which is what actually has to finish. Holding 60 s here left him standing still for
            // most of a minute after the corridor had ended, casting nothing (live 2026-12-06).
            special = 1;
            specialUntil = ready = corridorOpenUntil = now + 7.5;
            body!.LifePhases!.DamageTakenPercent = 20;
            double started = await Cast(c, id, 10948, origin, now);
            await Voice(5678);
            int generation = body.ActionGeneration;
            // Wait for the client's own teleport (the clip's 461 ms `create_corridor` contact), then put him on the
            // server's cell. The server's teleport is the last one the client sees.
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, started + .62 - AreaTime(c))));
            await Teleport(c, id, mouth, AreaTime(c));
            // He faces the players down the corridor: the client turns him with its own `create_corridor` handling,
            // but the server's teleport arrives after it, so the server sets the facing again (`atan2(dx, -dy)` is the
            // angle the protocol uses).
            foreach (var p in Present.Where(p => p.PlayerLife > 0).ToArray())
            {
                float facing = (float)Math.Atan2(p.Walk.Position(AreaTime(c)).X - mouth.X,
                    mouth.Y - p.Walk.Position(AreaTime(c)).Y);
                await All(id, [InstanceProtocol.Orientation(id, facing)], true);
            }
            // Players are put in the corridor's middle, which is where the client's own geometry leaves them once both
            // ends are open (corrected live 2026-12-05).
            var middle = c.Layout.Near((mouth.X + (int)Math.Round(Math.Cos(angle) * Distance(mouth, end) / 2),
                mouth.Y + (int)Math.Round(Math.Sin(angle) * Distance(mouth, end) / 2)));
            foreach (var p in Present.Where(p => p.PlayerLife > 0).ToArray())
                _ = AreaFrames.Start(() => FadeTeleportPlayer(p, middle, "Sirus corridor", freeze: false));
            // The corridor's walls: `OrionBlockingWall1/2` are `server_only` and the action class creates no
            // object, so the two ranks of `blocking_02.ao` are the server's (its `TriggerableBlockage` closes the
            // cells under the model and the beam is 7 cells wide, so they stand 8 out on each side).
            // The corridor's walls. `blocking_0x.ao`'s long axis is its local X, so along a corridor the wall has to be
            // turned to the corridor's own direction (`angle`): the maze's rings use `a + PI/2` because there the
            // tangent is the circumference, and using that here stood every wall across the channel, its rock face
            // eating into the walkable width. The hull is about 1.8 cells wide, so they stand every 2 cells. The lane is
            // 16 cells out on each side: the corridor's own orb is a big ball (its row's collision radius is 4) and a
            // narrower channel left no room to step around it (live 2026-12-05).
            // The wall rank is placed on the corridor's own geometry, **not** through `Layout.Near`. That helper spirals
            // out to the closest walkable cell (up to 20 cells away), so at radius 16 every cell that happened to be
            // unwalkable pulled its wall inward or outward and the rank came out ragged — and whenever it pulled one
            // inward the orb's lane ran into it, which is why the ball spawned inside the rock only some of the time
            // (live 2026-12-06). The rank is a wall: it is what makes the channel, so it does not ask the terrain where
            // it may stand.
            for (double along = 5; along < Distance(mouth, end) - 1; along += 2)
                foreach (int flank in new[] { -1, 1 })
                {
                    var wall = (X: mouth.X + (int)Math.Round(Math.Cos(angle) * along + sideX * flank * 16),
                        Y: mouth.Y + (int)Math.Round(Math.Sin(angle) * along + sideY * flank * 16));
                    await Wall(c, wall, Art + "blocking_02.ao", specialUntil, (float)angle);
                }
            // `beam_barrage_01`'s eight contacts, one orb thrown from the mouth on each. This is the Shaper's
            // celestial-orb shape of problem and takes the same answer (`AtlasBosses.AcceleratingShot`): a
            // `Projectiles.dat` row handed to the projectile runtime, which owns the flight, the object the client
            // draws and the contact. The row is the corridor's own (`Projectiles` 857, 800 units/s); the hit is a
            // half share of the corridor's damage, so standing still eats all eight and running out is the answer.
            var orbAttack = Attack(c, body!.Variety!, body.Level, 10948);
            // The row's own collision radius (4 cells). At 2.5 a player who stood a little to the side was never hit
            // (live 2026-12-05); the ball's look comes from the AO, not from this number.
            // The row's own collision radius is 4 cells, and a hit is counted against the player's own body radius on
            // top of it. At 4 the orb had to reach the player's centre before it counted, so a clear touch read as a
            // miss (live 2026-12-06); 6 makes the orb's body match the sphere the client draws.
            var shot = new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/AtlasOrionCorridorBlast", 800, false, 6);
            // The corridor's own length bounds every shot: `Range` is one leg's travel and the runtime caps it at
            // `ProjectileMaximumRangeCells` (15 cells), so a shot aimed 60 cells down the corridor used to burst at 15
            // and read as exploding in place. Same `Math.Max(default, distance + margin)` the golem and minion
            // projectiles use for their long shots.
            double length = Distance(mouth, end);
            double orbRange = Math.Max(SystemSettings.Default.ProjectileMaximumRangeCells, length + 10);
            // Each orb runs a **fixed route parallel to the walls**, down the corridor's own axis, and the routes
            // alternate between the two lanes: that is what the original's `beam_right`/`beam_left` events are, and
            // aiming at the player instead is not what the original does (live 2026-12-05). The route is the lane's own
            // line, so a shot never crosses a wall; the player has to leave that line to be safe.
            // The lane is wide enough to read as a dodge: at 6 cells the two routes sat almost on the corridor's axis
            // and the volley looked like one line of orbs down the middle. The corridor's half-width is 16 cells
            // (the walls stand at ±16), so 11 keeps each route inside its wall with room for the orb's own radius.
            // The lane keeps the ball's whole body off the rank: the walls stand at ±16 and the orb's collision radius
            // is 6, so anything past 10 puts its edge in the rock, and the hull reaches further in than its centre
            // suggests. 7 leaves four cells of clearance (live 2026-12-06).
            double lane = 7;
            for (int i = 0; i < 8; i++)
            {
                double contact = new[] { 1.173, 1.825, 2.485, 3.156, 3.818, 4.497, 5.167, 5.812 }[i];
                double launched = started + contact;
                int flank = i % 2 == 0 ? -1 : 1;
                // The orb runs the lane's own line from the first frame. Starting it on the corridor's centre line and
                // ending it on the lane made every shot a diagonal across the channel, so the ball was still near the
                // axis — and its 6-cell body inside the wall rank at ±16 — when it first appeared, and it read as
                // spawning inside the rock (live 2026-12-06).
                //
                // The lane is **not** snapped with `Near`: that helper spirals out to the closest walkable cell, and
                // the wall rank goes through it too, so snapping both moved them to different cells — which is why the
                // ball appeared inside the rock only some of the time. The lane is a straight line on the corridor's
                // own axis, the same axis the walls were built along, so it stays inside the channel.
                var from = (X: mouth.X + (int)Math.Round(Math.Cos(angle) * 6 + sideX * flank * lane),
                    Y: mouth.Y + (int)Math.Round(Math.Sin(angle) * 6 + sideY * flank * lane));
                var to = (X: mouth.X + (int)Math.Round(Math.Cos(angle) * length + sideX * flank * lane),
                    Y: mouth.Y + (int)Math.Round(Math.Sin(angle) * length + sideY * flank * lane));
                foreach (var p in Present.Where(p => p.PlayerLife > 0).ToArray())
                {
                    var session = ProjectilesFor(p);
                    session.Advance();
                    session.Schedule(ProjectileRuntime.Time(launched),
                        () => !stopped && stage == 4 && body is { } live && live.ActionGeneration == generation,
                        () =>
                        {
                            double flight = Math.Max(SystemSettings.Default.ProjectileMaximumRangeCells,
                                Distance(from, to) + 8);
                            var use = MonsterProjectileUse(session, id, body!, orbAttack with
                                { Projectile = shot, Damage = orbAttack.Damage.Scale(.5) }, shot with { Count = 1 },
                                generation, orderedAim: to, releasedFrom: from);
                            return use with { Profile = use.Profile with
                            {
                                Pierce = 0, Range = flight,
                                Lifetime = ProjectileRuntime.Time(flight / 80d + 1.0),
                            } };
                        });
                }
                // His next cast must not start while one of these is still in the air: a new action advances the
                // generation, and the still-test above then drops every shot scheduled under the old one. The floor is
                // the cast itself (the action stays open 7.5 s), so this only ever extends past it, never shortens it.
                //
                // The wait is measured to where the players are, not to the corridor's far end: `orbRange` is the whole
                // leg (the corridor's length + 10) and dividing that by the orb's speed made the pause grow with the
                // corridor, so the same phase lasted a second in a short one and three in a long one (live 2026-12-06).
                // The last orb is launched at 5.812 s and only has to reach the players.
                double reach = Present.Where(p => p.PlayerLife > 0)
                    .Select(p => Distance(from, p.Walk.Position(now))).DefaultIfEmpty(length).Max();
                specialUntil = ready = corridorOpenUntil = Math.Max(specialUntil, launched + reach / 80d + 1.2);
            }
            // The ground fire is the lava carpet: `death_carpeting_wave.ao`'s `wave` is the dark red sheet with the glow
            // through its cracks that the corridor shows (`Tools/re/out/sirus/HANDOFF.md`, frame-checked).
            // `death_carpeting.ao` is the carpet *bomb's* impact (one-shot), `doom_geyser.ao` the apparition's erupting
            // column, and `deathzone.ao` the arena-wide collapse storm — each of those was tried here and drew the
            // wrong thing (live 2026-12-05).
            for (int i = 0; i < 12; i++)
            {
                double along = AreaRng(c).NextDouble() * (Math.Max(8, Distance(mouth, end)) - 8) + 4;
                double across = AreaRng(c).Next(-7, 8);
                var spot = c.Layout.Near((mouth.X + (int)(Math.Cos(angle) * along + sideX * across),
                    mouth.Y + (int)(Math.Sin(angle) * along + sideY * across)));
                double erupt = started + .9 + AreaRng(c).NextDouble() * 4.5;
                await Fx(c, spot, Art + "death_carpeting_wave.ao", specialUntil, clip: 0);
                hits.Add(new(erupt, generation, ++group, 10948, spot, spot, 7, Scale: .35));
            }
        }
        async Task QuadBeam(Player c, double now)
        {
            // `10974` is `AtlasExileOrionBeamBombUber`: same cast and duration, six arms instead of four.
            bool uber = Uber(c); int effect = uber ? 10974 : 10973;
            await Voice(5667); var at = Position(now); await Cast(c, id, effect, at, now);
            double start = now + Attack(c, body!.Variety!, body.Level, effect).Seconds;
            double until = start + Stat(c, effect, body.Level, global::Stat.BaseSkillEffectDuration) / 1000d;
            // The OrionBeamBomb action class creates `OrionBeamBomb.ot`, its clones and SleepableBeamEffect
            // beams client-side. Keep only the server-side rotating hit geometry here; manually spawning the
            // same beam_core/clone/beam objects made the laser appear doubled and detached from the hands.
            //
            // The arms start on the action's own facing, not on a random angle: the class turns them from the
            // direction it was given, so a random start put the server's arms on a different bearing every cast and
            // the laser read as misaligned. `Cast` was sent `at` (his own cell), so the direction it carries is
            // meaningless — the facing has to come from where the players are, which is what the action turns toward.
            var facing = Present.Where(p => p.PlayerLife > 0)
                .Select(p => p.Walk.Position(now))
                .OrderBy(p => Distance(at, p)).FirstOrDefault(at);
            double bearing = Math.Atan2(facing.Y - at.Y, facing.X - at.X);
            quads.Add(new(start, until, bearing, uber ? 6 : 4));
            ready = start + .8;
        }
        async Task Clones(Player c, double now)
        {
            special = 3; specialUntil = ready = now + 5.33; var aim = c.Walk.Position(now);
            int real = AreaRng(c).Next(12);
            double angle = Math.Tau * real / 12;
            var at = c.Layout.Near((aim.X + (int)(Math.Cos(angle) * 35), aim.Y + (int)(Math.Sin(angle) * 35)));
            await Teleport(c, id, at, now);
            await Cast(c, id, 8100, aim, now); await Voice(5688);
            for (int i = 0; i < 12; i++)
            {
                if (i == real) continue;
                double a = Math.Tau * i / 12;
                var clone = (aim.X + (int)(Math.Cos(a) * 35), aim.Y + (int)(Math.Sin(a) * 35));
                if (!c.Layout.WalkableFor(clone.Item1, clone.Item2, 1)) continue;
                await Fx(c, clone, Root + "AtlasExile5_BeamClone.ao", specialUntil, clip: 14,
                    rotation: (float)(Math.Atan2(aim.Y - clone.Item2, aim.X - clone.Item1) + Math.PI / 2));
            }
            hits.Add(new(now + 4.7, body!.ActionGeneration, ++group, 7031, at, Extend(at, aim, 180), 6, Beam: true, Track: c));
        }
        /// <summary>The cell the sweep's arms converge on. Slot 31 (`0x141d1ad80`) re-anchors the far end at
        /// caster + direction × L, where L comes from stat 348 `skill_art_variation` (0 → 70, 1 → 23, 2 → 46,
        /// 3 → 69 cells) and the direction is the cast's own, taken once, never re-read from the player. The stat is
        /// read from the skill's own row so the three variants keep their real lengths; the row's identity is only a
        /// fallback for a skill whose stat set does not carry it.
        /// </summary>
        (int X, int Y) Anchor(Player c, (int X, int Y) caster, (int X, int Y) target, int effect)
        {
            int variation = Stat(c, effect, body?.Level ?? 84, global::Stat.Of("skill_art_variation"));
            int length = variation switch { 0 => 70, 1 => 23, 2 => 46, 3 => 69, _ => 0 };
            if (length == 0) length = effect switch { 10967 or 10970 => 23, 10968 or 10971 => 46, 10969 or 10972 => 69, _ => 0 };
            double dx = target.X - caster.X, dy = target.Y - caster.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (length == 0 || distance < 1e-6) return target;
            return (caster.X + (int)Math.Round(dx / distance * length), caster.Y + (int)Math.Round(dy / distance * length));
        }
        async Task ApparitionAttack(Player c, double now)
        {
            if (!c.Area.Monsters.ContainsKey(apparition)) return;
            var seen = c.Walk.Position(now); var from = Position(now);
            await Teleport(c, apparition, from, now);
            var apparitionDebug = DebugControls.Tuning;
            int kind = apparitionRotation++ % 3;
            // The JSON profile comes first: it is the live control, while `Sirus_TestApparition` is the older
            // process-level pin kept for compatibility with the scripts that already set it.
            if (apparitionDebug.ApparitionSkill is int selected) kind = selected;
            else if (TestApparition >= 0) kind = TestApparition;
            if (Trace) Console.WriteLine($"[Sirus] apparition pick: {new[] { "sweep", "geysers", "meteor shower" }[kind]}");
            // The sweep comes in seven rows and none of the ones this apparition owns explodes. `10941
            // AtlasOrionBeamSweep` is the full skill, but it is not in `MonsterVarieties` 8379's `GrantedEffectsKeys`,
            // so the client's actor does not own it and an action naming it plays nothing. What 8379 does grant is
            // `10967`/`10968`/`10969` (short/medium/long) and their Uber twins `10970`-`10972`, and all six are
            // `AtlasOrionBeamSweepNoFinalExplosion*` — the name is literal: their `GrantedEffectStatSets` carry
            // `is_area_damage` alone, while 10941 also carries the final-blast stat. So the detonation has to come from
            // the server, and it has to land when the class has finished: `CastTime` is 4200 ms for every one of them
            // and the arms run their second pass inside it (live 2026-12-06).
            // `10145 AtlasExilesOrionMeteorRectangle` is the full-size rain and the only one whose clip carries a
            // landing point: the apparition's `.act` binds `SpellAreaOfEffectLightning` (34) to `meteor_shower_01`,
            // whose `contact` event is `position [0, -401, 0]` — 401 client units in front of the caster. That
            // forward point is what lets the client walk the impacts outward; `10956`'s `meteor_shower_small_01`
            // has the same contact time but no position, so it can only land on the caster. 8379
            // (`...ApparitionDetached`) does not grant 10145 at all; 8378 does.
            int sweep = kind == 0 ? Pick(c, 10967, 10970) : kind == 1 ? 10954 : 10145;
            // `10956`'s `Animation` is 34 (`SpellAreaOfEffectLightning`), which the apparition's own `.act` binds
            // to `meteor_shower_small_01`, so casting it is what makes him play the "rain of stars" cast. The
            // individual meteors are effect entities placed below, not one skill each.
            // The client does not aim these arms at the player. Slot 31 (`0x141d1ad80`) reads `skill_art_variation` to
            // pick a length L — short 23, medium 46, long 69 cells — and **re-anchors the far end at caster +
            // direction × L**. The direction is the cast's own, taken once; the player's later position never enters
            // it. So the point the arms converge on, and therefore where the blast belongs, is that anchored cell and
            // not the player's cell: using the player's cell made the explosion follow the player, and it sat behind
            // the real meeting point whenever the player stood further away than L (live 2026-12-06).
            var aim = Anchor(c, from, seen, sweep);
            double started = await Cast(c, apparition, sweep, seen, now);
            await Voice(kind == 0 ? (ushort)5665 : kind == 1 ? (ushort)5663 : (ushort)5664);
            if (kind == 0)
            {
                // The class draws the arms itself: each arm's far end is the ground target (`+0x31c`/`+0x324`) and its
                // near end the caster's bone (`+0x358`/`+0x35c`), and slot 157 sweeps them about the caster by
                // ±75° × (1 − elapsed / rate) on a fixed 0.1 s step. Every arm ends on the **same** anchored cell, so
                // the five tips converge there. Offsetting each arm's far end along X put them on five parallel lines
                // that never met, which is why the detonation sat behind the meeting point.
                //
                // The sweep runs twice: the arms open, `stop_beam` turns the state over, and the second pass closes
                // them on the target. The blast belongs at the end of that second pass, so it is timed off the
                // skill's own 4200 ms cast rather than off a guess at where the first pass ended.
                double arrive = 1.0, step = .35;
                for (int i = 0; i < 5; i++)
                    hits.Add(new(started + arrive + i * step, c.Area.Monsters[apparition].ActionGeneration, ++group,
                        sweep, from, aim, 9, Beam: true, ApparitionHit: true));
                // The blast art is the class's own `nuke_beam_blast.ao`, spawned on the anchored cell when the second
                // pass finishes; the hit is the same cell at the same moment, so the number appears where the
                // explosion does.
                double boom = started + 4.2;
                FxAt(c, aim, Art + "nuke_beam_blast.ao", boom, 1.2);
                hits.Add(new(boom, c.Area.Monsters[apparition].ActionGeneration, ++group, sweep, aim, aim,
                    35, ApparitionHit: true));
            }
            else
            {
                // `10954` is `SpellAreaOfEffectFire` -> `Geyser_small_01` (contact 1146 ms, length 3500);
                // `10956` is `SpellAreaOfEffectLightning` -> `meteor_shower_small_01`. Its own `contact` (240 ms) is
                // when the cast lets the rain go, **not** when a meteor lands: each meteor is its own effect entity
                // whose `meteor_rain.ao` runs a 1.92 s fuse (`meteor_incoming.pet` warns at 0.000, `contact` at
                // 1.9200). The geysers erupt just over a second in; the meteors need their full fuse or the damage
                // lands while the rock is still in the air.
                int clip = kind == 1 ? 1146 : 240;
                double fuse = kind == 1 ? clip / 1000d : MeteorFuseSeconds;
                int count = kind == 1 ? 5 : 18;
                double step = kind == 1 ? .28 : .12;
                double spread = 70;
                double contactShift = 0;
                double radius = kind == 1 ? 9 : 12;
                if (apparitionDebug.ApparitionCount is int tunedCount) count = tunedCount;
                if (apparitionDebug.ApparitionSpreadCells is double tunedSpread) spread = tunedSpread;
                if (apparitionDebug.ApparitionIntervalMs is double tunedStep) step = tunedStep / 1000d;
                if (apparitionDebug.ApparitionClipMs is int tunedClip) contactShift = tunedClip / 1000d - clip / 1000d;
                if (apparitionDebug.ApparitionRadius is double tunedRadius) radius = tunedRadius;
                // The art each skill really uses: the geyser object's `doom_geyser.ao`
                // (`OrionGeyserObject.ot`, states geyser_unstable -> geyser_explode -> geyser_idle) and the
                // meteor rain's `meteors/meteor_rain.ao`. `maze_meteor_incoming.ao` belongs to the maze's
                // blocking slam, and reusing it here dropped a huge slam sphere on every spot.
                string art = kind == 1 ? Art + "doom_geyser.ao" : Art + "destruction_assets/meteors/meteor_rain.ao";
                // The rain is a ripple closing on the player: every landing cell is chosen first, then the order is
                // **farthest from the player to nearest**, so the impacts walk inward and the last one lands on
                // their feet. Laying them out by index instead made the order follow the geometry (him outward to
                // the target) rather than the player, so the front could pass them by and finish away from where
                // they were standing.
                var landings = new List<(int X, int Y)>(count);
                {
                    double dx = seen.X - from.X, dy = seen.Y - from.Y;
                    double line = Math.Sqrt(dx * dx + dy * dy);
                    if (line < 1) { dx = 0; dy = 1; line = 1; }
                    double facing = Math.Atan2(dy, dx);
                    int reach = (int)Math.Ceiling(spread);
                    for (int i = 0; i < count; i++)
                    {
                        if (kind == 1)
                        {
                            landings.Add(c.Layout.Near((aim.X + AreaRng(c).Next(-reach, reach + 1),
                                aim.Y + AreaRng(c).Next(-reach, reach + 1))));
                            continue;
                        }
                        // A spreading arc about him: the band widens with the radius, which is what makes the front
                        // read as a wavefront rather than eight independent rocks. `spread` is the lateral room in
                        // cells at the player's distance.
                        double t = count <= 1 ? 1 : (double)i / (count - 1);
                        double front = line * (0.12 + 0.88 * t);
                        // Wide fan: the front covers a good part of a half-circle around the player rather than a
                        // narrow cone, which is what makes it read as a spreading ripple instead of a beam of rocks.
                        double half = Math.Clamp(spread / Math.Max(1, front), .35, 1.5);
                        double angle = facing + (AreaRng(c).NextDouble() * 2 - 1) * half;
                        // The impacts have to stay apart or the whole rain lands as one clump: each one is pushed
                        // out by a per-meteor offset (not a shared jitter), so neighbouring rocks differ in radius
                        // as well as angle instead of sharing a ring.
                        double jitter = AreaRng(c).NextDouble() * 2 - 1;
                        double reachOut = front + jitter * Math.Max(1, spread * .5) + (i % 2 == 0 ? 1 : -1) * spread * .28;
                        var cell = c.Layout.Near((from.X + (int)Math.Round(Math.Cos(angle) * reachOut),
                            from.Y + (int)Math.Round(Math.Sin(angle) * reachOut)));
                        // Near the caster the arc is only a few cells wide, so several rocks snapped onto the same
                        // standable cell and the trace showed runs of "8 8 8". Nudge each one that lands on top of
                        // an earlier one until it is clear of it, so the impacts stay distinct all the way in.
                        for (int tries = 0; tries < 8 && landings.Any(p => Distance(p, cell) < 6); tries++)
                        {
                            double turn = facing + (AreaRng(c).NextDouble() * 2 - 1) * Math.Max(.6, half);
                            double out2 = reachOut + AreaRng(c).Next(4, 13);
                            cell = c.Layout.Near((from.X + (int)Math.Round(Math.Cos(turn) * out2),
                                from.Y + (int)Math.Round(Math.Sin(turn) * out2)));
                        }
                        // The client drops a meteor whose landing cell has no entity within 70 cells (its own cull
                        // predicate), so a point that far out would simply never be drawn.
                        landings.Add(Distance(cell, seen) > 65 ? c.Layout.Near(seen) : cell);
                    }
                    if (kind != 1 && landings.Count > 0) landings[^1] = seen;
                }
                // Farthest first, so the ripple arrives at the player and ends there.
                var ordered = kind == 1 ? landings : [.. landings.OrderByDescending(p => Distance(p, seen))];
                // The ripple has to close on the player, so the nearest impact is their own cell rather than
                // whatever the arc happened to pick: otherwise the wave stops a few cells short of their feet.
                // `seen` and not `Layout.Near(seen)` — the latter snaps to the nearest standable cell, which put
                // the last impact 8 cells away in the live trace instead of on the player.
                if (kind != 1 && ordered.Count > 0) ordered[^1] = seen;
                if (Trace && kind != 1)
                    Console.WriteLine($"[Sirus] meteor ripple: {ordered.Count} landings, " +
                        string.Join(" ", ordered.Select(p => $"{Distance(p, seen):F0}")) + " cells from the player");
                for (int i = 0; i < ordered.Count; i++)
                {
                    var at = ordered[i];
                    // Spawn the effect a whole fuse before it is due, so the client has its own warning window.
                    double spawn = started + clip / 1000d + contactShift + i * step;
                    double contact = spawn + fuse;
                    if (kind == 1)
                    {
                        // `OrionGeyserObject.ot` is a 5-state Transitionable and `doom_geyser.ao`'s default
                        // animation is only `geyser_start`. `death_geysers/rig.amd` lists six clips:
                        // geyser_area_wave(0), geyser_end(1), geyser_explode(2), geyser_idle(3, loop),
                        // geyser_start(4), geyser_unstable(5, loop). The two `crack`/`cyl_grd` clips are the
                        // red ground marks; the column is `geyser_explode` -> `geyser_idle`'s
                        // `geyser_beam_idle.pet` on the `line` group.
                        uint geyser = await Fx(c, at, art, contact + 6, clip: 5);
                        Animate(c, geyser, 2, contact);
                        Animate(c, geyser, 3, contact + .5);
                        Animate(c, geyser, 1, contact + 4.5);
                    }
                    // `meteor_rain/rig.amd` lists impact_large(0), impact_med(1), impact_small(2),
                    // meteor_01(3); the AO's default animation is `meteor_01` but PermanentServerEffect does
                    // not start it, so the clip has to be named or nothing is drawn. Its own timeline ends at
                    // the contact, so it has to outlive that moment or the falling rock is cut off mid-air.
                    // `FxAt`, not `Fx`: each meteor must appear at its own spawn or all eight drop as one volley
                    // instead of a rain, and the AO needs the whole fuse to play the fall.
                    else FxAt(c, at, art, spawn, fuse + .4, clip: 3);
                    // The damage row is `10942 AtlasOrionMeteor`, the only meteor effect that carries a damage
                    // curve (`GrantedEffectStatSets` 10903); `10145` and `10956` are pure triggers with empty stat
                    // sets. Its `Animation` is 0, so it is never cast — only read for the hit.
                    hits.Add(new(contact, c.Area.Monsters[apparition].ActionGeneration, ++group,
                        kind == 1 ? 7032 : 10942, at, at, radius, ApparitionHit: true));
                    // `10945` is the permanent ground fire (`infinite_skill_effect_duration`); `10946` is the same
                    // fire with `base_skill_effect_duration` 6000. Leaving 10945 on every landing cell put a
                    // permanent firestorm under the arena, which is why the ground has to be the timed row.
                    // 8378 grants `10945` (the permanent ground fire) but not `10946`, so the timed behaviour has to
                    // come from the patch's own `Until` rather than from the row's `base_skill_effect_duration`.
                    patches.Add(new(at, contact + MeteorGroundSeconds, Math.Max(8, radius), 10945));
                    // The patch is what the burn is read from, but it is only a record: without an object the
                    // client has nothing to draw and the player takes damage from an invisible floor. `fadein`
                    // (0) then `loop` (1) is the AO's own progression, and the lifetime is the timed row's 6 s.
                    if (kind != 1)
                    {
                        // `GroundEffects` 159 (type 17 `OrionMeteor`) names its own default clip: `["loop"]`, ending
                        // `fadeout`, and a `__col4` scale of 105. `loop` is index 1 in the AO, and starting it at
                        // `fadein` (0) only draws the ground marks with no fire column. Created through `SendAfter`
                        // rather than `FxAt` because the clip has to be named at creation, which `FxAt` cannot do.
                        string groundArt = Art + "destruction_assets/meteors/meteor_ground.ao";
                        SendAfter(c, Math.Max(0, contact - AreaTime(c)), async () =>
                        {
                            if (body is null || stopped || c.Closed || c.LeavingArea) return;
                            await Fx(c, at, groundArt, AreaTime(c) + MeteorGroundSeconds, clip: 1);
                        });
                    }
                }
            }
        }
        async Task Maintenance(Player c, double now)
        {
            foreach (var fx in visuals.Where(v => v.Until <= now).ToArray())
            { visuals.Remove(fx); foreach (var p in players) await DropVisual(p, fx); }
            patches.RemoveAll(p => p.Until <= now); quads.RemoveAll(q => q.Until <= now);
            if (stage is 7 or 8) return;
            await KeepRing(c, now);
            foreach (var animation in animations.Where(a => a.At <= now).ToArray())
            {
                animations.Remove(animation);
                if (stage == 4 && body?.ActionGeneration == animation.Generation)
                    await All(id, InstanceProtocol.ActorAnimation(id, animation.Seconds, animation.Animation), true);
            }
            // A mobile storm drifts toward whoever is nearest once it has finished forming (the wiki's
            // "the storms chase the player"; Uber Sirus is the one that chases hardest, and the 3 s grace
            // is the formation window during which the pulsating knockback holds instead).
            foreach (var s in storms.Where(s => s.Mobile && now > s.Born + 3 && now >= s.Next).ToArray())
            {
                var at = s.Monster.Walk.Position(now);
                var prey = Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p))
                    .Select(p => p.Walk.Position(now)).DefaultIfEmpty(at)
                    .MinBy(p => Distance(at, p));
                double a = Distance(at, prey) < .001 ? s.Angle : Math.Atan2(prey.Y - at.Y, prey.X - at.X);
                var to = (at.X + (int)(Math.Cos(a) * 2), at.Y + (int)(Math.Sin(a) * 2));
                if (c.Layout.WalkableFor(to.Item1, to.Item2, 1)) await Teleport(c, s.Id, to, now);
                s.Next = now + .75;
            }
            foreach (var cast in deferred.Where(d => now >= d.At).ToArray())
            {
                deferred.Remove(cast);
                if (body is null || stage != 4 || body.ActionGeneration != cast.Generation) continue;
                // Uber uses the six-shot form in every phase, not only the final one. Aim is sampled once
                // for this cast: the client fires the beam_03 clip along Sirus's facing/hand direction, so
                // subsequent player movement must not rotate the already-started beam toward the player.
                bool six = Round == 3 || Uber(c);
                double started = await Cast(c, id, six ? 8099 : 8098, cast.Aim, now);
                await Voice(Round == 3 ? (ushort)5673 : (ushort)5670);
                // The clip's own event times, measured from the client's start (`started`), not from the
                // controller's `now`: `beam_03` is 2000 ms in `monster_contact_clips` profile 1690 and equals
                // the 2000 ms cast time, so the client plays it unscaled and these are its real blast times.
                double[] contacts = six ? [.841, .991, 1.098, 1.241, 1.370, 1.516] : [.841, 1.098, 1.370];
                var beamEnd = Extend(cast.From, cast.Aim, 180);
                int beamGeneration = body.ActionGeneration;
                for (int i = 0; i < contacts.Length; i++)
                {
                    // One server-drawn beam body per blast. `8098`'s actor clip supplies the four hand trails,
                    // while these elemental AO objects supply the solid beam mesh. The AO must start its own
                    // rig clip (index 4 = `tripleBeam_03`) or the `beam_length` particle group stays in its
                    // static pose and only a broken segment is visible.
                    int child = 7024 + (i % 3) * 3;
                    hits.Add(new(started + contacts[i], beamGeneration, ++group, child,
                        cast.From, beamEnd, 4, Beam: true, ServerVisual: true));
                }
            }
            foreach (var hit in hits.Where(h => h.At <= now).ToArray())
            {
                hits.Remove(hit);
                if (body is null || stage != 4 || !c.Area.Monsters.TryGetValue(hit.ApparitionHit ? apparition : id, out var caster)
                    || hit.Generation != caster.ActionGeneration) continue;
                // Client-owned beam visuals are emitted by the GeometrySpell / Orion action classes and must
                // not be duplicated here. The DIE volley is the exception: EmptyActionSpell only plays the
                // actor's beam_03 trails, so its solid elemental AO body is emitted by ServerVisual below.
                // Track remains only on the clone-circle hit so its server-side hit test can follow the player.
                var beamTo = hit.Track is { Closed: false, LeavingArea: false } tracked
                    ? Extend(hit.From, tracked.Walk.Position(now), 180) : hit.To;
                if (hit.ServerVisual) await Beam(c, hit, beamTo, now);
                // No generic burst here: the maze's slam brings `maze_meteor_impact.ao` itself (`FxAt` below the
                // maze), the apparition's geyser and meteors bring their own impact, and reusing that same big slam
                // blast for every other hit planted a screen-filling explosion that nothing had thrown.
                foreach (var player in Present.ToArray()) await Damage(player, hit with { To = beamTo });
            }
            // The rotating arms continue while Sirus performs other final-phase attacks (four normal,
            // six on Uber — `AtlasExileOrionBeamBombUber`).
            foreach (var q in quads.Where(q => now >= q.From).ToArray())
            {
                if (now - lastGround < .25) continue;
                double angle = q.Angle + (now - q.From) * QuadSpin;
                // The arms turn about him, not about where he stood when the action started: the client's beams hang
                // off his own hand bones (`OrionBeamBomb` is the actor's, `orb_beam.ao`), so they travel with him. A
                // fixed pivot left the damage geometry where he used to be, and the visual and the hit drifted apart by
                // however far he had walked since the cast — which is why it was only sometimes visibly wrong (live
                // 2026-12-06).
                var pivot = Position(now);
                for (int i = 0; i < q.Arms; i++)
                {
                    double a = angle + i * Math.Tau / q.Arms;
                    var end = (pivot.X + (int)(Math.Cos(a) * 80), pivot.Y + (int)(Math.Sin(a) * 80));
                    foreach (var p in Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)
                        && KitavaActTen.LineDistance(p.Walk.Position(now), pivot, end) < 3))
                    {
                        var e = Exposures.GetValue(p, _ => new());
                        if (e.NextBeam > now) continue;
                        int duration = Stat(c, 10973, body!.Level, global::Stat.BaseSecondarySkillEffectDuration);
                        e.BeamStacks = e.BeamUntil > now ? Math.Min(8, e.BeamStacks + 1) : 1; e.BeamUntil = now + duration / 1000d; e.NextBeam = now + .5;
                        e.BeamBuff = 1;
                        p.Area.Buffs.Set(p.Id, new(1525, id, Values: [0, 0], U68: Buff.Seconds(duration / 1000d), Stacks: (ushort)e.BeamStacks));
                        await RefreshPlayerStats(p);
                    }
                }
            }
            foreach (var p in Present.ToArray())
                if (Exposures.TryGetValue(p, out var e) && e.BeamStacks > 0 && now >= e.BeamUntil)
                { e.BeamStacks = 0; if (e.BeamBuff != 0) { p.Area.Buffs.ClearRow(p.Id, 1525); e.BeamBuff = 0; } await RefreshPlayerStats(p); }
            await StormPulses(c, now);
            if (now - lastGround < .25) return;
            double seconds = Math.Clamp(now - lastGround, 0, 1); lastGround = now;
            foreach (var p in Present.ToArray()) await GroundDamage(p, now, seconds);
        }
        async Task Damage(Player p, Hit hit)
        {
            // `"playerGod": true` in the debug profile: the fight deals the player no damage at all, so a run can be
            // watched through every phase without a test belt. Minions still take theirs and nothing else changes.
            if (DebugControls.PlayerGod) return;
            uint actor = hit.ApparitionHit ? apparition : id;
            if (body is null || !p.Area.Monsters.TryGetValue(actor, out var caster)) return;
            MonsterHitOutcome? outcome = null;
            var attack = Attack(p, caster.Variety!, caster.Level, hit.Effect);
            // A corridor orb, a geyser or a storm tick hits for part of the skill's row rather than all of it.
            if (hit.Scale != 1) attack = attack with { Damage = attack.Damage.Scale(hit.Scale) };
            bool Inside((int X, int Y) at) => hit.Beam ? KitavaActTen.LineDistance(at, hit.From, hit.To) <= hit.Radius : Distance(at, hit.To) <= hit.Radius;
            await SendWorldRecord(p, actor, [], null, atGate: () =>
            {
                double now = Math.Max(AreaTime(p), ProjectileWorldTime(p));
                if (stopped || !CurrentGameWork || stage != 4 || p.Closed || p.LeavingArea || p.Paused || InGracePeriod(p)) return null;
                var ma = attack with { Damage = attack.Damage.Scale(Math.Max(0, 1 + Stat(p, hit.Effect, body.Level,
                    global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d)) };
                foreach (var g in p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray())
                    if (!g.Monster.Dead && Inside(g.Monster.Walk.Position(now)) && struck.Add((hit.Group, p, g.Id)))
                        GolemTakeHitLocked(p, g, actor, caster, ma, now, area: true);
                if (p.PlayerLife == 0 || !Inside(p.Walk.Position(now)) || !struck.Add((hit.Group, p, p.Id))) return null;
                outcome = CommitMonsterHitLocked(p, actor, caster, attack, now, p.Walk.Position(now), hit.To, false, p.NextActionSequence());
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(p, actor, outcome);
        }
        static string BeamArt(int effect) => effect switch
        {
            7024 => "TripleBeam/triple_beam_03_ice.ao",
            7027 => "TripleBeam/triple_beam_03_fire.ao",
            7030 => "TripleBeam/triple_beam_03_lightning.ao",
            _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "Unsupported Sirus DIE beam row"),
        };
        async Task Beam(Player c, Hit hit, (int X, int Y) aim, double now)
        {
            double angle = Math.Atan2(aim.Y - hit.From.Y, aim.X - hit.From.X);
            // Each elemental AO shares impact_beams/rig.amd. Its clip order is
            // beam_strike(0), final_beam_strike(1), tripleBeam_01(2), tripleBeam_02(3), tripleBeam_03(4).
            // PermanentServerEffect does not start the AO's default animation, so explicitly play clip 4.
            await Fx(c, hit.From, Art + BeamArt(hit.Effect), now + 1.0, clip: 4,
                rotation: (float)(angle + Math.PI / 2));
        }
        /// <summary>Play one of a server effect object's clips at a later moment. `OrionGeyserObject.ot` is a
        /// 5-state Transitionable whose states swap the object's animation (`geyser_start` -> `geyser_explode`
        /// -> `geyser_idle` -> `geyser_end`); a single `Fx` only starts the AO's default clip, so each state is
        /// sent as its own `0x1b2` at its own time. Scheduled with `SendAfter` rather than awaited: sleeping
        /// here blocks the controller's own loop, which stalls every other hit and beam for that long.</summary>
        void Animate(Player c, uint id, uint clip, double at)
        {
            double delay = Math.Max(0, at - AreaTime(c));
            SendAfter(c, delay, async () =>
            {
                if (body is null || stopped || c.Closed || c.LeavingArea) return;
                foreach (var p in Present.ToArray())
                    await SendWorldRecord(p, id, () => InstanceProtocol.AnimationUpdate(id, 0, clip, 1));
            });
        }
        /// <summary>Create an effect object at `at` and keep it for `seconds`. `Fx` builds its object as soon as
        /// it is called, so an effect that must appear later needs this: the delay is the spawn, and the
        /// lifetime is measured from it.</summary>
        void FxAt(Player c, (int X, int Y) at, string model, double when, double seconds,
            uint? clip = null, float rotation = 0, float scale = 1)
        {
            double delay = Math.Max(0, when - AreaTime(c));
            SendAfter(c, delay, async () =>
            {
                if (body is null || stopped || c.Closed || c.LeavingArea) return;
                await Fx(c, at, model, AreaTime(c) + seconds, clip, rotation, scale: scale);
            });
        }
        async Task<uint> Fx(Player c, (int X, int Y) at, string model, double until, uint? clip = null, float rotation = 0, bool blocking = false, bool temporary = true, float scale = 1)
        {
            var fx = new Visual(c.Instance.World.NewMonsterId(), at, model, clip, until, rotation, blocking, temporary, scale); visuals.Add(fx);
            foreach (var p in Present.ToArray()) await CreateFx(p, fx);
            return fx.Id;
        }
        static async Task CreateFx(Player p, Visual fx)
        {
            if (fx.Blob is { } blob)
            {
                // A real object type: the client reads its own components (the wall's `TriggerableBlockage` closes the
                // cells under the model it was given) and stamps nothing static.
                await SendWorldCreate(p, fx.Id,
                    () => InstanceEntities.CreateObject(fx.Id, fx.BlobType, blob()),
                    $"0x02bb {fx.Model} wall 0x{fx.Id:x} at ({fx.At.X}, {fx.At.Y})", wake: true, awaitBirth: false);
                if (fx.Barrier is { Count: > 0 } cells)
                {
                    p.RemoveBlocker(fx.Id);
                    p.DoorBarriers[fx.Id] = cells;
                    // The wall stops a walker but not a shot: `SightBarrier` is what the projectile runtime tests
                    // (`Player.SightBarrier.Contains(cell)`), and `UpdateBarrier` fills it from the same cells unless the
                    // object has its own sight set. An empty one keeps the wall out of the projectile's way, so the
                    // corridor's orbs fly their line instead of bursting on the rock they pass (live 2026-12-05).
                    p.SightDoorBarriers[fx.Id] = new HashSet<(int X, int Y)>();
                    p.UpdateBarrier();
                }
                else p.SetBlocker(fx.Id, fx.At.X, fx.At.Y, 2);
                return;
            }
            if (fx.Blocking) p.SetBlocker(fx.Id, fx.At.X, fx.At.Y, 2);
            var obj = new EffectObject(fx.At.X, fx.At.Y, fx.Model) { Rotation = fx.Rotation, Scale = fx.Scale };
            await SendWorldCreate(p, fx.Id, () => InstanceEntities.CreateObject(fx.Id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()));
            await SendWorldRecord(p, fx.Id, () => InstanceProtocol.EnterWakeZone(fx.Id));
            if (fx.Clip is uint clip) await SendWorldRecord(p, fx.Id, () => InstanceProtocol.AnimationUpdate(fx.Id, 0, clip, 1));
        }
        /// <summary>Takes one effect or wall off the field, with whatever it blocked.</summary>
        async Task DropVisual(Player p, Visual fx)
        {
            p.RemoveBlocker(fx.Id);
            if (p.DoorBarriers.Remove(fx.Id)) p.UpdateBarrier();
            await Remove(fx.Id);
        }
    }
}
