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
        double Scale = 1, double AngleOffset = 0);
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
        /// <summary>A blob wall is created at `Transitionable` state 1, which plays nothing: this asks `CreateFx` to name
        /// the `loop` clip at creation so a late joiner sees the rock instead of an invisible wall.</summary>
        public bool WallLoop;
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
    sealed class Quad((int X, int Y) pivot, double from, double until, double angle, int arms = 4)
    {
        public readonly (int X, int Y) Pivot = pivot;
        public readonly double From = from, Until = until, Angle = angle;
        public readonly int Arms = arms;
        public uint CoreId;
        public readonly uint[] BeamIds = new uint[arms];
    }
    sealed class CloneActor(uint id, (int X, int Y) at)
    {
        public readonly uint Id = id;
        public readonly (int X, int Y) At = at;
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
        readonly List<CloneActor> cloneActors = [];
        double cloneTrackUntil;
        (int X, int Y) cloneLockedAim;
        readonly HashSet<(int, Player, uint)> struck = [];
        readonly Dictionary<(Player, uint), (ArenaHazards.GroundCarry Shielded, double BypassingChaos)> carry = [];
        int group, special, apparitionRotation;
        /// <summary>`Sirus_Trace=1` logs every decision and every gate that holds (the splitter lives here, in the
        /// server, not in the client: the client only plays the action it is sent).</summary>
        static readonly bool ProcessTrace = Environment.GetEnvironmentVariable("Sirus_Trace") == "1";
        bool traceEnabled;
        /// <summary>True from the moment a storm intermission starts until he is back in reach: the body carries a
        /// temporary cannot-be-damaged stat for that whole window (the wiki's "he becomes invulnerable").</summary>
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
        /// <summary>How long a formation storm takes to reach its real footprint. `GrantedEffects` 7074-7081 are the
        /// eight `AtlasOrionDeathZoneShockwave` stages that drive this growth and each carries `CastTime` 1000, so the
        /// live fight spends eight seconds on it. That is also the player's escape window: at 2.4 s the cloud closed
        /// on them before they could move (live 2026-12-11).</summary>
        const double StormFormSeconds = 8;
        /// <summary>How long the carpet bombing's burning ground stays. `volatile_idle` is a loop, so the patch
        /// lasts as long as the object does; the live cast leaves fire standing long enough to cut off a lane
        /// (player, 2026-12-11).</summary>
        const double CarpetGroundSeconds = 12;
        /// <summary>The beam bomb's rotation, from the client's own slot 35/36: state 4 adds `0.17453292` rad (10°) per
        /// second to `+0x384`. The server's geometry turned at 0.32 rad/s, nearly twice that, so the damage arms swept
        /// ahead of the beams the client drew — slowly at first, which is why it looked right on some casts and wrong on
        /// others (live 2026-12-06).</summary>
        const double QuadSpin = 0.17453292;
        /// <summary>How wide the exit lane is, in cells: `blocking_01.ao`'s Hull is ±9 cells wide (`proj_tri` x in
        /// `[-8.83, +9.12]`) plus a 4-cell walk-grid Chebyshev margin, so a wall centre closes up to ~13 cells along
        /// the tangent. 28 cells (`±14` from the gap centre) guarantees a clear 6-8 cell wide doorway on the client's
        /// own walk grid (`TriggerableBlockage`) even on the innermost ring.</summary>
        const double MazeGapCells = 28;
        /// <summary>The bearing of the way out. Every ring's gap sits on it, so the openings line up into one radial
        /// corridor from the centre to open ground instead of a zig-zag the ranks themselves block.</summary>
        const double MazeLane = .7;
        uint ringFx;
        (int X, int Y) ringAt;
        double specialUntil, lastGround, corridorOpenUntil;
        void CancelCombat() { hits.Clear(); deferred.Clear(); animations.Clear(); struck.Clear(); special = 0; corridorOpenUntil = 0; cloneActors.Clear(); cloneTrackUntil = 0; if (body is not null) { body.ActionGeneration++; body.SwingGeneration = null; } }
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
            // `"noStorms": true` in the debug profile retires every storm and stops new ones, so the apparition's
            // landing markers can actually be seen: the clouds are large enough to cover the whole screen, and with
            // one of them standing on the arena nothing else on the ground is visible.
            if (DebugControls.NoStorms)
            {
                if (storms.Count > 0)
                {
                    foreach (var s in storms.ToArray()) await Retire(c, s.Id);
                    storms.Clear();
                    Console.WriteLine("[Sirus] noStorms: every storm retired");
                }
                return;
            }
            if (now < stormPulseAt) return;
            stormPulseAt = now + .6;
            foreach (var s in storms.Where(s => s.Mobile).ToArray())
            {
                var at = s.Monster.Walk.Position(now);
                // The formation takes `StormFormSeconds`, not a couple of seconds. `GrantedEffects` 7074-7081 are the
                // eight `AtlasOrionDeathZoneShockwave` stages that carry this expansion and each has `CastTime` 1000,
                // so the live fight spends eight seconds growing the cloud — which is also the window the player is
                // meant to use to run out of it. Compressing that into 2.4 s left no escape at all (live 2026-12-11).
                double formed = Math.Clamp((now - s.Born) / StormFormSeconds, 0, 1);
                int step = (int)Math.Round(formed * 7);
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
                int swell = (int)Math.Round(-75 + formed * 75);
                if (swell != s.Swell) { s.Swell = swell; SetStats(c, s.Id, [(global::Stat.Of("actor_scale_+%"), swell)]); if (Trace) Console.WriteLine($"[Sirus] storm 0x{s.Id:x} swell {swell}% at {age:F2}s"); }
                foreach (var p in Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray())
                {
                    var pa = p.Walk.Position(now);
                    double d = Distance(pa, at);
                    if (d >= radius || formed >= 1) continue;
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
            { visuals.Remove(fx); await DropVisualAll(fx); }
        }
        async Task ClearTemporary(Player c)
        {
            hits.Clear(); patches.Clear(); quads.Clear(); cloneActors.Clear(); cloneTrackUntil = 0;
            foreach (var v in visuals.Where(v => v.Temporary).ToArray())
            { visuals.Remove(v); await DropVisualAll(v); }
        }
        async Task ClearHazards()
        {
            ClearAllExposure();
            foreach (var fx in visuals.ToArray()) await DropVisualAll(fx);
            visuals.Clear();
            foreach (var s in storms.ToArray()) await Retire(players[0], s.Id);
            storms.Clear(); patches.Clear(); quads.Clear(); cloneActors.Clear(); cloneTrackUntil = 0;
        }
        /// <summary>Anchors the safe-zone ring (`Orion_Arena.ao`) at `at` when Sirus descends from the throne for a
        /// new phase, and leaves it fixed there for the entire phase (teleports during combat never move it). During
        /// storm intermissions (`stage is 5 or 6`) and in the final awakened phase (`Round >= 3`) the ring is removed.</summary>
        async Task RemoveRing(Player c)
        {
            if (ringFx != 0 && visuals.FirstOrDefault(v => v.Id == ringFx) is { } old)
            { visuals.Remove(old); await DropVisualAll(old); }
            ringFx = 0;
        }
        async Task PlaceRing(Player c, (int X, int Y) at, double now)
        {
            await RemoveRing(c);
            ringAt = at;
            if (Round >= 3) return;
            ringFx = await Fx(c, ringAt, AtlasBosses.SirusArenaArt, now + 3600, clip: 0, temporary: false);
        }
        async Task KeepRing(Player c, double now)
        {
            if (Round >= 3 || stage is not (3 or 4))
            {
                await RemoveRing(c);
                return;
            }
            if (ringFx != 0) return;
            if (ringAt == default) ringAt = Position(now);
            ringFx = await Fx(c, ringAt, AtlasBosses.SirusArenaArt, now + 3600, clip: 0, temporary: false);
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
                if (stopped || !c.Area.Monsters.TryGetValue(actor, out var live) || live.ActionGeneration != generation) return;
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
        const byte WallCreated = 1, WallLoop = 2;
        /// <summary>The wall object's components in the client's order: a labyrinth door's, because those are the ones
        /// the `0x2bb` blob already writes, with `TriggerableBlockage` among them. The model is what makes it our wall:
        /// the client closes the cells of the model it is handed, so this blocks with the original `blocking_0x.ao` art
        /// instead of an effect object, which blocks nothing.</summary>
        static readonly string[] WallComponents =
            ["Positioned", "Pathfinding", "Stats", "Buffs", "Life", "Animated", "Transitionable", "StateMachine", "TriggerableBlockage", "Render"];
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
                WallLoop = true,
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
        /// <summary>The maze's rings, by their count: `MiscAnimated` 3779/3780/3781 `meteor_100/150/200.ao`. The ring
        /// art carries its own radius (the `.pet` names are `meteor_head_100`/`150`/`200`, so 10/15/20 cells), and the
        /// wall rank stands just outside it.</summary>
        static readonly string[] MazeRingArt =
            ["meteor/meteor_100.ao", "meteor/meteor_150.ao", "meteor/meteor_200.ao"];
        /// <summary>The ring's wall radius in cells. `blocking_01.ao`'s Hull extends 8.15 cells inward (`y = -8.15` to
        /// `+1.01`) plus the client's 4-cell walk-grid Chebyshev falloff (`0x141d8b430`), so a ring of walls at radius
        /// `R` blocks radial distances `[R - 11, R + 4]` (15 cells thick). Spacing the three rings 20 cells apart
        /// (`[20, 40, 60]` = 20 × N, matching `OrionCircleMazeBlast`'s `20 * N` radius in `0x141d1cb40` / `0x141d1c7d0`)
        /// leaves a clean walkable annular corridor between Ring 1 and Ring 2 (`r = 24..29`) and between Ring 2 and
        /// Ring 3 (`r = 44..49`), instead of `[16, 26, 47]` where Ring 1 (`[5, 20]`) and Ring 2 (`[15, 30]`) overlapped
        /// and sealed the corridor between them.</summary>
        static readonly double[] MazeRingRadius = [20, 40, 60];
        async Task Maze(Player c, double now)
        {
            // The client's `OrionCircleMazeBlast` runs a six-state machine (`+0x328`, 0 → 5) (`game/sirus-client.md`):
            // preparation reads the circle count (`10845 orion_circle_maze_number_of_circles`, N = 1/2/3) and computes
            // duration = (stat `0x168 skill_effect_duration` + N × stat `0xcb2 secondary_skill_effect_duration`) / 1000 s.
            // At level 84: 1 ring (`10949`) = 2.0 + 1.0 = 3.0 s; 2 rings (`10950`) = 4.0 + 2.0 = 6.0 s;
            // 3 rings (`10951`) = 6.0 + 3.0 = 9.0 s (level 85 Uber: 2.2 / 4.0 / 5.8 s).
            int effect = Round == 3 ? 10951 : Round == 2 ? 10950 : 10949;
            int rings = Math.Clamp(Stat(c, effect, body!.Level, global::Stat.OrionCircleMazeNumberOfCircles), 1, 3);
            double duration = (Stat(c, effect, body.Level, global::Stat.BaseSkillEffectDuration)
                + rings * Stat(c, effect, body.Level, global::Stat.BaseSecondarySkillEffectDuration)) / 1000d;
            double runSeconds = Math.Max(2.8, duration);
            special = 2; specialUntil = ready = now + runSeconds + 1.2;
            // In P4 (`Round == 3`) the apparition is merged (`apparition == 0`), so the centre is Sirus's own position;
            // in P1-P3 the apparition hovers at the throne (`ringAt`), so use Sirus's combat position inside the ring.
            mazeCentre = Position(now);
            await Teleport(c, id, mazeCentre, now);
            await Voice(5677);
            double started = await Cast(c, id, effect, mazeCentre, now, castMs: (int)Math.Round((runSeconds + 1.0) * 1000));
            // `AtlasExile5.act` binds `SpellBuffFire` (36) -> `(final_)meteor_maze_start_01` (1500 ms),
            // `SpellBuffCold` (37) -> `(final_)meteor_maze_01_hold` (2000 ms loop), and `SpellBuffLightning` (38) ->
            // `(final_)meteor_maze_end_01` (1500 ms, which also fires `onAct_meteor_slam.ao` in stance2).
            int generation = body.ActionGeneration;
            for (double holdAt = started + 1.5; holdAt < started + runSeconds - .8; holdAt += 1.8)
                animations.Add(new(holdAt, generation, 37, 2.0f));
            animations.Add(new(started + runSeconds - .35, generation, 38, 1.5f));
            // The teleport in: `MiscAnimated` 3777 `warp_down.ao` at his cell and 3778 `maze_warp.ao` where they land.
            await Fx(c, mazeCentre, Art + "warp_down.ao", now + 1, clip: 0);
            foreach (var p in Present.Where(p => p.PlayerLife > 0 && Distance(p.Walk.Position(now), mazeCentre) < 180).ToArray())
            {
                var at = p.Layout.Near((mazeCentre.X + 3, mazeCentre.Y + 3));
                var pulled = p;
                SendAfter(c, Math.Max(0, now + .15 - AreaTime(c)), async () =>
                {
                    if (stopped || pulled.Closed || pulled.LeavingArea) return;
                    await FadeTeleportPlayer(pulled, at, "Sirus meteor maze", freeze: false);
                });
            }
            // Each ring picks its own random exit bearing (`laneAngles[ring]`): in the original fight the 1/2/3 rings
            // each have an independent random exit gap (which may happen to align or require running around the ring
            // corridor between layers), marked by golden-blue `maze_warp.ao` flares.
            var laneAngles = new double[rings];
            for (int ring = 0; ring < rings; ring++)
            {
                double laneAngle = AreaRng(c).NextDouble() * Math.Tau;
                laneAngles[ring] = laneAngle;
                double radius = MazeRingRadius[Math.Min(ring, MazeRingRadius.Length - 1)];
                double ux = Math.Cos(laneAngle), uy = Math.Sin(laneAngle);
                // Step by ~7 cells of arc length (`7.0 / radius`) so adjacent 18-cell-wide wall segments overlap
                // cleanly into a solid ring without stacking 4 redundant walls per cell on the inner ring.
                double stepAngle = Math.Clamp(7.0 / radius, .11, .32);
                for (double a = 0; a < Math.Tau; a += stepAngle)
                {
                    var spot = (X: mazeCentre.X + (int)Math.Round(Math.Cos(a) * radius), Y: mazeCentre.Y + (int)Math.Round(Math.Sin(a) * radius));
                    double dx = spot.X - mazeCentre.X, dy = spot.Y - mazeCentre.Y;
                    double along = dx * ux + dy * uy, across = Math.Abs(dx * uy - dy * ux);
                    if (along > 0 && across < MazeGapCells / 2) continue;
                    await Wall(c, spot, Art + "blocking_01.ao", started + runSeconds, (float)(a + Math.PI / 2), MazeWallType);
                }
                var exit = (mazeCentre.X + (int)Math.Round(Math.Cos(laneAngle) * radius), mazeCentre.Y + (int)Math.Round(Math.Sin(laneAngle) * radius));
                // `ExitHere.ast`'s `axisBoxes` bone group (`aux_circle1` at `(0, -85.29)` -> `auxbox_01` -> `auxbox_02`
                // at `(-3.68, +84.16)`) emits `axisboxes.pet` (`velocity_along = +607.92`) along the model's local `+Y`
                // axis. Because the client's 2D transform (`0x141d94790`) maps local `(0, +1)` to world
                // `(-sin(angle), cos(angle))`, rotating by `laneAngle - Math.PI / 2` aligns both the spark orientation
                // and the particle movement velocity radially outward (`(cos(laneAngle), sin(laneAngle))`), whereas
                // `laneAngle + Math.PI / 2` made the sparks fly backward into the maze!
                float exitYaw = (float)(laneAngle - Math.PI / 2);
                await Fx(c, exit, Art + "maze_warp.ao", started + runSeconds, clip: 0, rotation: exitYaw, scale: 1.5f);
                await Fx(c, exit, AtlasBosses.SirusMazeExitArt, started + runSeconds, clip: 0, rotation: exitYaw, scale: 1.5f);
            }
            ClearMazeLanes(c, laneAngles);
            if (Trace) await ReportMaze(c, now, rings);
            // Complete 3-stage meteor visual sequence matching `OrionCircleMazeBlast`:
            // 1) `maze_meteor_incoming.ao` (clip 4 `meteor_incoming` loop) draws the rising golden-red sparks and ground
            //    marker while the player navigates the maze;
            // 2) `meteor/meteor_100|150|200.ao` (clip 0 `animate`, 1000 ms) + `maze_meteor.ao` (clip 3 `meteor_01`,
            //    1000 ms) drop the glowing meteor sphere from the sky during the last 1.0 s before impact;
            // 3) `maze_meteor_impact.ao` (clip 0 `impact`, 2000 ms) detonates at `started + runSeconds` across the maze.
            await Fx(c, mazeCentre, Art + "maze_meteor_incoming.ao", started + runSeconds, clip: 4, scale: rings * .65f);
            string ringMeteorArt = Art + MazeRingArt[Math.Clamp(rings - 1, 0, MazeRingArt.Length - 1)];
            FxAt(c, mazeCentre, ringMeteorArt, started + runSeconds - 1.0, 1.15, clip: 0);
            FxAt(c, mazeCentre, Art + "maze_meteor.ao", started + runSeconds - 1.0, 1.15, clip: 3);
            FxAt(c, mazeCentre, Art + "maze_meteor_impact.ao", started + runSeconds, 2.0, clip: 0, scale: .85f + rings * .25f);
            hits.Add(new(started + runSeconds, generation, ++group, effect,
                mazeCentre, mazeCentre, MazeRingRadius[Math.Clamp(rings - 1, 0, MazeRingRadius.Length - 1)]));
            // Uber's Desolation of the Awakener (`10945`, the same ground the apparition's meteors leave)
            // is not cleared by the maze: it keeps burning under the arena for the rest of the phase
            // (a phase cannot outlast this, and Ascend's ClearTemporary is what ends it).
            if (Uber(c)) patches.Add(new(mazeCentre, started + runSeconds + 600, 8, 10945));
        }
        /// <summary>Opens each ring's exit gap by removing barrier cells that protrude into that ring's radial exit
        /// window (`[rMin, rMax]` along `laneAngles[ring]`), so neighboring rings' walls never seal an inner or outer
        /// exit even when the three rings pick different random angles.</summary>
        void ClearMazeLanes(Player c, double[] laneAngles)
        {
            var lane = new HashSet<(int X, int Y)>();
            for (int ring = 0; ring < laneAngles.Length; ring++)
            {
                double angle = laneAngles[ring];
                double rMin = ring == 0 ? 0 : (MazeRingRadius[ring - 1] + MazeRingRadius[ring]) * .5 - 4;
                double rMax = ring == laneAngles.Length - 1
                    ? MazeRingRadius[ring] + 12
                    : (MazeRingRadius[ring] + MazeRingRadius[ring + 1]) * .5 + 4;
                for (double d = rMin; d <= rMax; d += .5)
                    for (double off = -MazeGapCells / 2; off <= MazeGapCells / 2; off += .5)
                    {
                        double a = angle + off / Math.Max(1, d);
                        lane.Add((mazeCentre.X + (int)Math.Round(Math.Cos(a) * d),
                            mazeCentre.Y + (int)Math.Round(Math.Sin(a) * d)));
                    }
            }
            // The cleared cells have to come out of each wall's own `Barrier` as well as out of the viewers' sets:
            // `CreateFx` rebuilds a viewer's `DoorBarriers` entry from `Barrier` when someone joins or re-enters, so
            // clearing only the present players left a late joiner with a sealed maze.
            foreach (var fx in visuals.Where(v => v.Barrier is { Count: > 0 }).ToArray())
                if (fx.Barrier is { } barrier && barrier.Any(lane.Contains))
                    fx.Barrier = new HashSet<(int X, int Y)>(barrier.Where(cell => !lane.Contains(cell)));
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
            // The rest of the corridor waits for the client's own teleport (the clip's 461 ms `create_corridor`
            // contact) and then builds the walls and throws the orbs. It is scheduled on the area clock instead of being
            // awaited here: `Step` runs under `Fight.Gate`, so a wall-clock `Task.Delay` would hold the gate and stall
            // maintenance, ground damage, phase transitions and newcomer `Bind` for the whole wait.
            SendAfter(c, Math.Max(0, started + .62 - AreaTime(c)), async () =>
            {
                await Gate.WaitAsync();
                try
                {
                    if (stopped || stage != 4 || body is not { Dead: false } || body.ActionGeneration != generation) return;
                    if (Present.FirstOrDefault() is not { } live) return;
                    await CorridorWalls(live, mouth, end, angle, sideX, sideY);
                    await CorridorOrbs(live, mouth, end, angle, sideX, sideY, generation, started);
                }
                finally { Gate.Release(); }
            });
        }
        /// <summary>The corridor's two wall ranks. `OrionBlockingWall1/2` are `server_only` and the action class creates
        /// no object, so the ranks of `blocking_02.ao` are the server's: its `TriggerableBlockage` closes the cells under
        /// the model it was handed.</summary>
        async Task CorridorWalls(Player c, (int X, int Y) mouth, (int X, int Y) end, double angle,
            double sideX, double sideY)
        {
            // `blocking_02.ao`'s Hull has `y in [-8.15, +1.01]` in local coordinates. Turning the wall by `(float)angle`
            // flips the `-8.15` slab toward `-side` on BOTH flanks, so the `flank = +1` wall extended 8.15 cells into the
            // corridor (`+7.85..+16`) while the `flank = -1` wall extended 8.15 cells outward (`-24.15..-15`), making the
            // right-hand orb at `+7` clip half into the rock. Turning `flank = 1` by `angle + PI` and `flank = -1` by
            // `angle` makes both walls' inner faces stand symmetrically at `±14` (`±15` centres) and their `-8.15` backs
            // face outward, leaving a clean 28-cell interior channel (`-14..+14`) for the two orb lanes at `±4.8`.
            for (double along = 5; along < Distance(mouth, end) - 1; along += 6)
                foreach (int flank in new[] { -1, 1 })
                {
                    var wall = (X: mouth.X + (int)Math.Round(Math.Cos(angle) * along + sideX * flank * 15),
                        Y: mouth.Y + (int)Math.Round(Math.Sin(angle) * along + sideY * flank * 15));
                    float wallYaw = (float)(flank > 0 ? angle + Math.PI : angle);
                    await Wall(c, wall, Art + "blocking_02.ao", specialUntil, wallYaw);
                }
        }
        /// <summary>Puts the players in the corridor's middle (where the client's own geometry leaves them once both ends
        /// are open), faces him down it, and throws the eight orbs along its two lanes.</summary>
        async Task CorridorOrbs(Player c, (int X, int Y) mouth, (int X, int Y) end, double angle,
            double sideX, double sideY, int generation, double started)
        {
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
            var middle = c.Layout.Near((mouth.X + (int)Math.Round(Math.Cos(angle) * Distance(mouth, end) / 2),
                mouth.Y + (int)Math.Round(Math.Sin(angle) * Distance(mouth, end) / 2)));
            foreach (var p in Present.Where(p => p.PlayerLife > 0).ToArray())
                _ = AreaFrames.Start(() => FadeTeleportPlayer(p, middle, "Sirus corridor", freeze: false));
            // `beam_barrage_01`'s eight contacts, one orb thrown from the mouth on each. This is the Shaper's
            // celestial-orb shape of problem and takes the same answer (`AtlasBosses.AcceleratingShot`): a
            // `Projectiles.dat` row handed to the projectile runtime, which owns the flight, the object the client
            // draws and the contact. The row is the corridor's own (`Projectiles` 857, 800 units/s); the hit is a
            // half share of the corridor's damage, so standing still eats all eight and running out is the answer.
            var orbAttack = Attack(c, body!.Variety!, body.Level, 10948);
            var shot = new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/AtlasOrionCorridorBlast", 800, false, 5.5);
            double length = Distance(mouth, end);
            // With symmetric inner wall faces at `±14` and the orb's visual radius ~5.5 cells, `lane = 4.8` places the
            // two alternating lanes cleanly inside the corridor (`[-10.3, +0.7]` and `[-0.7, +10.3]`), leaving ~4 cells
            // of clearance from both rock walls while still forcing the player to weave left and right.
            double lane = 4.8;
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
                // The wait is measured to where the players are, not to the corridor's far end: dividing the whole
                // leg by the orb's speed made the pause grow with the corridor, so the same phase lasted a second in a
                // short one and three in a long one (live 2026-12-06). The last orb is launched at 5.812 s and only
                // has to reach the players.
                double reach = Present.Where(p => p.PlayerLife > 0)
                    .Select(p => Distance(from, p.Walk.Position(AreaTime(c)))).DefaultIfEmpty(length).Max();
                specialUntil = ready = corridorOpenUntil = Math.Max(specialUntil, launched + reach / 80d + 1.2);
            }
            // The ground fire is the lava carpet: `death_carpeting_wave.ao`'s `wave` is the dark red sheet with the glow
            // through its cracks that the corridor shows (frame-checked against the client's own art).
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
            // `clone_beam_start_01` has 5 contacts (500, 567, 639, 728, 1450 ms): 4 clone spawns + 5th transitions
            // to state 2 (charge); at 3.0 s (`CastTime` 3000) the core (`beam_core.ao`) and rotating beams
            // (`orb_beam.ao`) spawn at `at` and rotate at `QuadSpin` (0.17453292 rad/s = 10 deg/s) for 13 s.
            double start = now + Attack(c, body!.Variety!, body.Level, effect).Seconds;
            double until = start + Stat(c, effect, body.Level, global::Stat.BaseSkillEffectDuration) / 1000d;
            var facing = Present.Where(p => p.PlayerLife > 0)
                .Select(p => p.Walk.Position(now))
                .OrderBy(p => Distance(at, p)).FirstOrDefault(at);
            double bearing = Math.Atan2(facing.Y - at.Y, facing.X - at.X);
            int arms = uber ? 6 : 4;
            var quad = new Quad(at, start, until, bearing, arms);
            quads.Add(quad);
            SendAfter(c, Math.Max(0, start - AreaTime(c)), async () =>
            {
                if (body is null || stopped || c.Closed || c.LeavingArea || !quads.Contains(quad)) return;
                await Fx(c, at, Art + "maze_meteor_impact.ao", AreaTime(c) + 1.5, clip: 0);
                // `beam_energy/rig.amd`: end(0), idle(1, loop), start(2, once 1250 ms).
                quad.CoreId = await Fx(c, at, Art + "beam_core.ao", until, clip: 2,
                    rotation: (float)(bearing + Math.PI / 2));
                Animate(c, quad.CoreId, 1, AreaTime(c) + 1.25);
                // `fusion_beam_02/rig.amd`: end(0), loop(1, loop), start(2, once 333 ms).
                for (int i = 0; i < arms; i++)
                {
                    double a = bearing + i * Math.Tau / arms;
                    quad.BeamIds[i] = await Fx(c, at, Art + "orb_beam.ao", until, clip: 2,
                        rotation: (float)(a + Math.PI / 2));
                    Animate(c, quad.BeamIds[i], 1, AreaTime(c) + .34);
                }
                // Wiki: "When the core expires, it leaves behind a permanent small area of degeneration (Desolation of
                // the Awakener)".
                SendAfter(c, Math.Max(0, until - AreaTime(c)), async () =>
                {
                    if (body is null || stopped || c.Closed || c.LeavingArea) return;
                    patches.Add(new(at, AreaTime(c) + 600, 8, 10945));
                    await Fx(c, at, Art + "destruction_assets/meteors/meteor_ground.ao", AreaTime(c) + 600, clip: 1);
                });
            });
            ready = start + .8;
        }
        async Task Clones(Player c, double now)
        {
            bool uber = Uber(c);
            int castEffect = uber ? 8101 : 8100;
            special = 3; specialUntil = ready = now + 5.33; var aim = c.Walk.Position(now);
            int real = AreaRng(c).Next(12);
            double angle = Math.Tau * real / 12;
            var at = c.Layout.Near((aim.X + (int)(Math.Cos(angle) * 35), aim.Y + (int)(Math.Sin(angle) * 35)));
            await Teleport(c, id, at, now);
            double started = await Cast(c, id, castEffect, aim, now); await Voice(5688);
            cloneActors.Clear();
            cloneActors.Add(new(id, at));
            cloneLockedAim = aim;
            // `trap_beam_01` has `StartFaceEventType` at 0.0 s and `EndFaceEventType` at 3.742 s (`identify`):
            // all 12 figures in the ring turn to face the player during the pre-aim window, and at 3.742 s (`end_face`)
            // the target position is locked (`cloneLockedAim`) and stops changing before the beam fires at 4.141 s.
            cloneTrackUntil = started + 3.742;
            for (int i = 0; i < 12; i++)
            {
                if (i == real) continue;
                double a = Math.Tau * i / 12;
                var clone = (aim.X + (int)(Math.Cos(a) * 35), aim.Y + (int)(Math.Sin(a) * 35));
                if (!c.Layout.WalkableFor(clone.Item1, clone.Item2, 1)) continue;
                // `AtlasExile5_BeamClone.ao` uses `TheOrion/Character/rig.amd`, where `trap_beam_01` is clip index 49
                // (not 14, which is `clone_beam_start_01` of the 4-clone BeamBomb).
                uint cid = await Fx(c, clone, Root + "AtlasExile5_BeamClone.ao", specialUntil, clip: 49,
                    rotation: (float)(Math.Atan2(aim.Y - clone.Item2, aim.X - clone.Item1) + Math.PI / 2));
                cloneActors.Add(new(cid, clone));
            }
            // The clone blast fires simultaneously along the locked direction (`cloneLockedAim`) at `clone_beam_blast`
            // (4.141 s) — three narrow-spread lightning beams (`7031 AtlasExileOrionCloneBeam`) that all lock onto the
            // pre-aim position and do not re-track the player while firing.
            double[] spreadAngles = [-.08, 0, .08];
            for (int i = 0; i < spreadAngles.Length; i++)
            {
                double offset = spreadAngles[i];
                var end = Extend(at, (at.X + (int)Math.Round(Math.Cos(Math.Atan2(aim.Y - at.Y, aim.X - at.X) + offset) * 180),
                    at.Y + (int)Math.Round(Math.Sin(Math.Atan2(aim.Y - at.Y, aim.X - at.X) + offset) * 180)), 180);
                hits.Add(new(started + 4.141, body!.ActionGeneration, ++group, 7031, at, end, 6,
                    Beam: true, ServerVisual: true, AngleOffset: offset));
            }
        }
        /// <summary>The cell the sweep's arms converge on. Slot 31 (`0x141d1ad80`) re-anchors the far end at
        /// caster + direction × L, where L comes from stat 348 `skill_art_variation` (0 → 70, 1 → 23, 2 → 46,
        /// 3 → 69 cells) and the direction is the cast's own, taken once, never re-read from the player. The stat is
        /// read from the skill's own row so the three variants keep their real lengths; the row's identity is only a
        /// fallback for a skill whose stat set does not carry it.
        /// </summary>
        (int X, int Y) Anchor(Player c, (int X, int Y) caster, (int X, int Y) target, int effect)
        {
            // `GrantedEffects` carries the number in `__col23` (`SkillCatalog.ArtVariation`), not in its
            // `GrantedEffectStatSets`, so reading the stat block always returned 0 and every sweep was anchored at 70
            // cells. 10967/10970 are the short (23), 10968/10971 the medium (46) and 10969/10972 the long (69) row.
            int variation = Game.SkillsFor(c).ArtVariation(effect);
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
            // In P1-P3 the giant projection hovers over the arena / throne (`ThronePosition`), not on top of the
            // ground body: teleporting it onto `Position(now)` every cast dragged its dark storm effects right into
            // the player's combat ring.
            var seen = c.Walk.Position(now); var from = ThronePosition(c, now);
            await Teleport(c, apparition, from, now);
            var apparitionDebug = DebugControls.Tuning;
            // The three casts run in a fixed order — the rain of stars, then the lava fountains, then the ground
            // fire — and the sweep is not part of that rotation at all: it fires on its own, off the beat, which is
            // how the live fight reads (player, 2026-12-11). `kind` therefore indexes the rotation only; the sweep
            // takes the next slot with a probability rather than a turn.
            // Fixed order: rain of stars -> lava fountains -> ground fire. The sweep is *not* in this rotation; it
            // fires on its own beat, which is what the live fight does.
            int kind = apparitionRotation++ % 3;
            // The JSON profile comes first: it is the live control, while `Sirus_TestApparition` is the older
            // process-level pin kept for compatibility with the scripts that already set it.
            if (apparitionDebug.ApparitionSkill is int selected) kind = selected;
            else if (TestApparition >= 0) kind = TestApparition;
            // The sweep is its own cast that interrupts the rotation roughly one time in three. It must not share a
            // turn with the ordered three: rolling it against the same `kind` made a "lava fountains" turn run the
            // sweep branch with `sweep = 10941`, so the fountains never fired and the sweep fired twice as often
            // (live 2026-12-11). When the roll wins, the rotation index does not advance, so the interrupted skill
            // still comes next.
            // The chance is a debug knob so one skill can be watched without the sweep interrupting it.
            double sweepChance = apparitionDebug.ApparitionSweepChance ?? .3;
            bool sweeping = AreaRng(c).NextDouble() < sweepChance;
            if (sweeping) apparitionRotation--;
            int pickName = sweeping ? 3 : kind;
            if (Trace) Console.WriteLine($"[Sirus] apparition pick: {new[] { "rain of stars", "lava fountains", "ground fire", "sweep" }[pickName]}");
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
            // The kit decides which rows exist for this actor, and it changed under us: 8379
            // (`...ApparitionDetached`) grants the no-blast sweeps `10967`-`10972` and the small geyser `10954`,
            // while 8378 (`...Apparition`) grants neither. It grants `10941 AtlasOrionBeamSweep` (the full sweep,
            // with the final blast), `10144 AtlasExilesOrionGeyserCascade` and `10140`'s carpet instead. Naming a row
            // the actor does not own plays nothing — the `0x1ab` went out with `awake=1` and the client simply had
            // no clip for it, which is why the sweep and the geyser both went silent after the switch to 8378
            // (live 2026-12-11).
            int sweep = sweeping ? 10941 : kind == 0 ? 10145 : kind == 1 ? 10144 : 10140;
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
            await Voice(sweeping ? (ushort)5665 : kind == 1 ? (ushort)5663 : (ushort)5664);
            if (sweeping)
            {
                // The class draws the arms itself: each arm's far end is the ground target (`+0x31c`/`+0x324`) and its
                // near end the caster's bone (`+0x358`/`+0x35c`), and slot 157 sweeps them about the caster by
                // ±75° × (1 − elapsed / rate) on a fixed 0.1 s step. Every arm ends on the **same** anchored cell, so
                // the five tips converge there.
                //
                // `AtlasExile5Apparition.ao`'s `double_beam_hands_01` fires `contact` at 0.910 s, `stop_beam` at
                // 2.729 s, and `blast` at 3.431 s (`0x141d1af20` transitions to state 3 on `blast` and detonates).
                // Spawning `nuke_beam_blast.ao` at 3.43 s matches the exact moment the two beams finish converging,
                // instead of waiting until the 4.2 s cast tail after the beams had already vanished.
                double arrive = 1.0, step = .35;
                for (int i = 0; i < 5; i++)
                    hits.Add(new(started + arrive + i * step, c.Area.Monsters[apparition].ActionGeneration, ++group,
                        sweep, from, aim, 9, Beam: true, ApparitionHit: true));
                double boom = started + 3.43;
                FxAt(c, aim, Art + "nuke_beam_blast.ao", boom, 1.2);
                hits.Add(new(boom, c.Area.Monsters[apparition].ActionGeneration, ++group, sweep, aim, aim,
                    35, ApparitionHit: true));
            }
            else if (kind == 2)
            {
                // The carpet bombing, and every asset here is the client's own: `10140
                // GeometryTriggerAtlasExileOrionCarpet` (cast 4000, `GeometryTrigger` row 67, Id 69) fires `16`
                // threads in a 90° cone (`__col3 = 16`, `__col7 = 120`, `__col8 = 60`, `__col9 = 90`), each flying
                // `death_carpeting_projectile.ao` (`projectile_01..03`, clips 1..3, which attach `death_soul.trl`
                // ribbon trails to `proj_trail`), landing with `death_carpet_proj_impact.ao` (`impact`) and leaving
                // `volatile_idle` (clip 5) burning ground.
                //
                // Moving each `death_carpeting_projectile.ao` object smoothly with `InstanceProtocol.MoveTo` (0x1ba)
                // from the apparition (`from`) to its landing cell (`at`) lets the client's `TrailsEffects` ribbon
                // (`death_soul.trl`, `segment_duration 0.6`, `segment_period 0.001`) draw a continuous glowing red
                // thread from his hands to the ground.
                int appGen = c.Area.Monsters[apparition].ActionGeneration;
                int lines = 16;
                double minReach = 24, maxReach = 62;
                double half = .72;
                double facing = Math.Atan2(seen.Y - from.Y, seen.X - from.X);
                string threadArt = Art + "death_carpeting_projectile.ao";
                string impactArt = Art + "death_carpet_proj_impact.ao";
                for (int i = 0; i < lines; i++)
                {
                    double t01 = lines <= 1 ? .5 : (double)i / (lines - 1);
                    double angle = facing + (t01 * 2 - 1) * half + (AreaRng(c).NextDouble() * 2 - 1) * .035;
                    double run = minReach + (maxReach - minReach) * (.35 + .65 * ((i % 3) / 2.0) * (.75 + AreaRng(c).NextDouble() * .25));
                    var at = c.Layout.Near((from.X + (int)Math.Round(Math.Cos(angle) * run),
                        from.Y + (int)Math.Round(Math.Sin(angle) * run)));
                    // `carpet_bomb_01` has 28 contacts from 0.973 s to 1.867 s: stagger the 16 threads across that
                    // release window and fly each for 0.65 s so the red ribbon stretches continuously across the fan.
                    double launched = started + .97 + i * .055;
                    double flight = .65;
                    double land = launched + flight;
                    float yaw = (float)(angle + Math.PI / 2);
                    uint projClip = (uint)(1 + i % 3);
                    SendAfter(c, Math.Max(0, launched - AreaTime(c)), async () =>
                    {
                        if (body is null || stopped || c.Closed || c.LeavingArea
                            || !c.Area.Monsters.TryGetValue(apparition, out var live) || live.ActionGeneration != appGen) return;
                        uint tid = await Fx(c, from, threadArt, AreaTime(c) + flight + .35, clip: projClip, rotation: yaw, scale: 1.35f);
                        await All(tid, [InstanceProtocol.MoveTo(tid, at.X, at.Y, (float)flight, InstanceProtocol.FollowTerrain)]);
                    });
                    FxAt(c, at, impactArt, land, 2.5, rotation: yaw, scale: 1.3f);
                    hits.Add(new(land, appGen, ++group, 7004, at, at, 10, ApparitionHit: true));
                    patches.Add(new(at, land + CarpetGroundSeconds, 10, 10945));
                    SendAfter(c, Math.Max(0, land - AreaTime(c)), async () =>
                    {
                        if (body is null || stopped || c.Closed || c.LeavingArea) return;
                        await Fx(c, at, threadArt, AreaTime(c) + CarpetGroundSeconds, clip: 5);
                    });
                }
            }
            else
            {
                // `10954` is `SpellAreaOfEffectFire` -> `Geyser_small_01` (contact 1146 ms, length 3500);
                // `10956` is `SpellAreaOfEffectLightning` -> `meteor_shower_small_01`. Its own `contact` (240 ms) is
                // when the cast lets the rain go, **not** when a meteor lands: each meteor is its own effect entity
                // whose `meteor_rain.ao` runs a 1.92 s fuse (`meteor_incoming.pet` warns at 0.000, `contact` at
                // 1.9200). The geysers erupt just over a second in; the meteors need their full fuse or the damage
                // lands while the rock is still in the air.
                // `10144 AtlasExilesOrionGeyserCascade` reports `CastTime` 3500 and `Animation` 32
                // (`SpellAreaOfEffectFire`), so its release contact is inside that clip rather than at the 1146 ms of
                // the old small geyser `10954`; `10145`'s `SpellAreaOfEffectLightning` clip releases the rain at 240.
                // Keeping the old 1146 for the cascade pushed every geyser past the end of its own cast, so the
                // client had already closed the action and nothing spawned (live 2026-12-11).
                // `clip` is the release contact *inside* the skill's own cast, not the cast length: `10145`'s
                // `SpellAreaOfEffectLightning` lets the rain go at 240 ms of its 2170 ms cast, and `10144`'s
                // `SpellAreaOfEffectFire` erupts at 3500 of its 3500. Using the whole cast as both the offset and the
                // fuse pushed the fountains to `started + 7 s`, long after the 4.2 s action had closed, so they were
                // never created (live 2026-12-11).
                int clip = kind == 1 ? 3500 : 240;
                // The fountains erupt at the clip's own contact, so their fuse is zero: the delay is already in
                // `spawn`. Only the meteors have a separate fall to wait out.
                double fuse = kind == 1 ? 0 : MeteorFuseSeconds;
                // The live cast lays at least a dozen fountains around him (player, 2026-12-11); five left the
                // ground almost empty. The meteors keep their own count.
                int count = kind == 1 ? 14 : 18;
                double step = kind == 1 ? .22 : .12;
                // Moderate 46-cell outer spread for Lava Fountains (between the old 70 and the too-tight 28), with a
                // minimum spacing check so two geysers never stack on top of each other.
                double spread = kind == 1 ? 46 : 34;
                double contactShift = 0;
                double radius = kind == 1 ? 10 : 12;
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
                // One ring, from him, as his arm comes up — before anything erupts, and it is the shockwave asset.
                //
                // Neither `area_wave.pet` (driven by the geysers' own `geyser_area_wave` clip) nor
                // `area_wave_detonate.pet` travels: both are `is_infinite 0` with `velocity_along 0`, i.e. a flash
                // that sits where it was placed. The expanding ring the player sees is
                // `death_zone/grd_shockwaves.pet` — `scale 1569`, 25 particles/s, `particle_duration 0.1`,
                // `velocity_along 10` — which is exactly a fast outward wavefront. That is the storm's ring asset, and
                // it is also what the geyser gesture reads as (player, 2026-12-11).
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
                            // Balanced two-ring layout around the caster (~20-26 cells inner ring, ~36-46 cells outer ring)
                            // with a minimum 11-cell separation check so geysers never clump on top of each other.
                            (int X, int Y) geyserCell = from;
                            for (int attempt = 0; attempt < 16; attempt++)
                            {
                                double ringAngle = Math.Tau * i / Math.Max(1, count) + (AreaRng(c).NextDouble() * 2 - 1) * .20 + attempt * .15;
                                double ringReach = reach * (i % 2 == 0 ? .50 : .92) * (.88 + AreaRng(c).NextDouble() * .22);
                                geyserCell = c.Layout.Near((from.X + (int)Math.Round(Math.Cos(ringAngle) * ringReach),
                                    from.Y + (int)Math.Round(Math.Sin(ringAngle) * ringReach)));
                                if (landings.All(prev => Distance(prev, geyserCell) >= 11)) break;
                            }
                            landings.Add(geyserCell);
                            continue;
                        }
                        // The rain is a **rectangle centred on the player**, not a fan about him: the live cast
                        // marks every landing at once across a box that reaches both in front of and behind them,
                        // then drops the rocks nearest-Sirus-first (player, 2026-12-11). A fan about the caster can
                        // only ever cover the half of the box that lies towards him, which is why the front read as
                        // a wedge instead of the grid the client draws.
                        //
                        // The box is built in the player's own frame: `along` runs along his facing, `side` across
                        // it, so the rectangle turns with him the way the client's markers do.
                        // Random points **inside** the box, not a grid across it: the live rain scatters its
                        // markers over the rectangle, so they never line up in rows and the gaps between them are
                        // uneven (player, 2026-12-11). A regular fill reads as a lattice, which is wrong.
                        // `spread` is the half-width across his facing; the box reaches `spread` behind the player
                        // and `Math.Min(line, spread * 2.2) + spread` in front, so they sit inside it.
                        double depth = Math.Min(line, spread * 2.2) + spread * 2;
                        double along = -spread + AreaRng(c).NextDouble() * depth;
                        double side = (AreaRng(c).NextDouble() * 2 - 1) * spread;
                        var cell = c.Layout.Near((seen.X + (int)Math.Round(Math.Cos(facing) * along - Math.Sin(facing) * side),
                            seen.Y + (int)Math.Round(Math.Sin(facing) * along + Math.Cos(facing) * side)));
                        // Two rocks snapping onto the same standable cell would stack their markers, so a duplicate
                        // is re-rolled inside the same box until it is clear of every earlier point.
                        for (int tries = 0; tries < 10 && landings.Any(q => Distance(q, cell) < 6); tries++)
                        {
                            double a2 = -spread + AreaRng(c).NextDouble() * depth;
                            double s2 = (AreaRng(c).NextDouble() * 2 - 1) * spread;
                            cell = c.Layout.Near((seen.X + (int)Math.Round(Math.Cos(facing) * a2 - Math.Sin(facing) * s2),
                                seen.Y + (int)Math.Round(Math.Sin(facing) * a2 + Math.Cos(facing) * s2)));
                        }
                        landings.Add(cell);
                    }
                    if (kind != 1 && landings.Count > 0) landings[^1] = seen;
                }
                // The rocks fall **nearest Sirus first**, not nearest the player: the client marks the whole box at
                // once and then walks the impacts outward from him, so the wave crosses the player rather than
                // closing on them (player, 2026-12-11). Sorting by the player's distance made the rain collapse
                // onto their feet, which is the wrong direction entirely.
                var ordered = kind == 1 ? landings : [.. landings.OrderBy(p => Distance(p, from))];
                if (Trace && kind != 1)
                    Console.WriteLine($"[Sirus] meteor rectangle: {ordered.Count} landings, " +
                        string.Join(" ", ordered.Select(p => $"{Distance(p, from):F0}")) + " cells from him");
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
                        // One object plays the whole sequence, in the rig's own clip order. `doom_geyser.ao`'s
                        // `geyser_area_wave` (clip 0) is the **only** place the spreading red ring exists: the
                        // apparition's `.act` binds `SpellAreaOfEffectFire` to `Geyser_01`, and that clip carries no
                        // ParticleEffects at all — only sounds. So the ring is not something the caster throws; it is
                        // the first stage of each fountain, which is why spawning a separate wave object never drew
                        // anything (live 2026-12-11).
                        //
                        // `death_geysers/rig.amd`: geyser_area_wave(0), geyser_end(1), geyser_explode(2),
                        // geyser_idle(3, loop), geyser_start(4), geyser_unstable(5, loop). Start on the wave, then
                        // the crack, the column, the idle, and the close.
                        uint geyser = await Fx(c, at, art, contact + 6, clip: 0);
                        Animate(c, geyser, 5, contact - .35);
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
            { visuals.Remove(fx); await DropVisualAll(fx); }
            patches.RemoveAll(p => p.Until <= now); quads.RemoveAll(q => q.Until <= now);
            if (stage is 7 or 8) return;
            await KeepRing(c, now);
            foreach (var animation in animations.Where(a => a.At <= now).ToArray())
            {
                animations.Remove(animation);
                if (stage == 4 && body?.ActionGeneration == animation.Generation)
                    await All(id, InstanceProtocol.ActorAnimation(id, animation.Seconds, animation.Animation), true);
            }
            // Patch 3.9.2 / 3.10.0e storm behavior: in regular Sirus (level 84), storms do NOT chase the player or
            // their minions; instead they maneuver organically around the outside of the combat area and are actively
            // repelled from the safe ring (`ringAt`, radius 70 -> kept >= 82 cells out) and from Sirus himself during
            // combat (`stage is 3 or 4`).
            var combatSafe = stage is 3 or 4 ? (ringAt == default ? Position(now) : ringAt) : ((int X, int Y)?)null;
            foreach (var s in storms.Where(s => s.Mobile && now > s.Born + StormFormSeconds && now >= s.Next).ToArray())
            {
                var at = s.Monster.Walk.Position(now);
                double a;
                if (combatSafe is { } safe && Distance(at, safe) < 82)
                {
                    // Repel outward from the active combat zone so storms never flood the safe ring.
                    a = Distance(at, safe) < .001 ? s.Angle : Math.Atan2(at.Y - safe.Y, at.X - safe.X);
                }
                else if (Uber(c) && Round < 3)
                {
                    // Wiki: in Uber Sirus's first three phases, the storm chases the player (while still respecting
                    // the 82-cell safe-ring boundary above).
                    var prey = Present.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p))
                        .Select(p => p.Walk.Position(now)).DefaultIfEmpty(at)
                        .MinBy(p => Distance(at, p));
                    a = Distance(at, prey) < .001 ? s.Angle : Math.Atan2(prey.Y - at.Y, prey.X - at.X);
                }
                else
                {
                    // Organic tangential drift around the outer arena (radius ~95-145 from `scene.Centre`), keeping
                    // clear of both the safe zone and the top-right entrance.
                    double radial = Math.Atan2(at.Y - scene.Centre.Y, at.X - scene.Centre.X);
                    double distCentre = Distance(at, scene.Centre);
                    a = distCentre < 90 ? radial : distCentre > 145 ? radial + Math.PI : radial + Math.PI * 0.5;
                }
                var to = (X: at.X + (int)Math.Round(Math.Cos(a) * 2), Y: at.Y + (int)Math.Round(Math.Sin(a) * 2));
                if (combatSafe is { } checkSafe && Distance(to, checkSafe) < Distance(at, checkSafe) && Distance(to, checkSafe) < 82)
                {
                    s.Next = now + .75;
                    continue;
                }
                if (c.Layout.WalkableFor(to.X, to.Y, 1)) await Teleport(c, s.Id, to, now);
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
            // Dynamic pre-aim rotation for the 12-clone ring (`trap_beam_01` `StartFaceEventType` .. `EndFaceEventType`).
            // Once `now > cloneTrackUntil` (3.742 s), `cloneLockedAim` stops updating and locks in the player's last
            // pre-aim position before the beam fires at 4.141 s.
            if (cloneActors.Count > 0 && now <= cloneTrackUntil)
            {
                cloneLockedAim = c.Walk.Position(now);
                foreach (var ca in cloneActors.ToArray())
                {
                    float yaw = (float)(Math.Atan2(cloneLockedAim.Y - ca.At.Y, cloneLockedAim.X - ca.At.X) + Math.PI / 2);
                    await All(ca.Id, [InstanceProtocol.Orientation(ca.Id, yaw)]);
                }
            }
            foreach (var hit in hits.Where(h => h.At <= now).ToArray())
            {
                hits.Remove(hit);
                bool stageAllows = stage == 4 || (stage is 5 or 6 && hit.ApparitionHit);
                if (body is null || !stageAllows || !c.Area.Monsters.TryGetValue(hit.ApparitionHit ? apparition : id, out var caster)
                    || hit.Generation != caster.ActionGeneration) continue;
                // Client-owned beam visuals are emitted by the GeometrySpell / Orion action classes and must
                // not be duplicated here. The DIE volley and Multi Clone Die Beam are the exceptions:
                // EmptyActionSpell / EmptyActionSpell2 only play the actor's clip, so their solid beam bodies
                // (`triple_beam_03_*.ao` / `clone_trap_beam.ao`) are emitted by ServerVisual below.
                // Multi Clone Die Beam (`7031`) aims at `cloneLockedAim`, locked when `end_face` fires at 3.742 s.
                var beamTo = hit.Effect == 7031
                    ? Extend(hit.From, (
                        hit.From.X + (int)Math.Round(Math.Cos(Math.Atan2(cloneLockedAim.Y - hit.From.Y, cloneLockedAim.X - hit.From.X) + hit.AngleOffset) * 180),
                        hit.From.Y + (int)Math.Round(Math.Sin(Math.Atan2(cloneLockedAim.Y - hit.From.Y, cloneLockedAim.X - hit.From.X) + hit.AngleOffset) * 180)), 180)
                    : hit.Track is { Closed: false, LeavingArea: false } tracked
                        ? Extend(hit.From, (
                            hit.From.X + (int)Math.Round(Math.Cos(Math.Atan2(tracked.Walk.Position(now).Y - hit.From.Y, tracked.Walk.Position(now).X - hit.From.X) + hit.AngleOffset) * 180),
                            hit.From.Y + (int)Math.Round(Math.Sin(Math.Atan2(tracked.Walk.Position(now).Y - hit.From.Y, tracked.Walk.Position(now).X - hit.From.X) + hit.AngleOffset) * 180)), 180)
                        : hit.To;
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
                double angle = q.Angle + (now - q.From) * QuadSpin;
                if (q.CoreId != 0)
                    await All(q.CoreId, [InstanceProtocol.Orientation(q.CoreId, (float)(angle + Math.PI / 2))]);
                for (int i = 0; i < q.Arms; i++)
                {
                    double a = angle + i * Math.Tau / q.Arms;
                    if (q.BeamIds[i] != 0)
                        await All(q.BeamIds[i], [InstanceProtocol.Orientation(q.BeamIds[i], (float)(a + Math.PI / 2))]);
                }
                if (now - lastGround < .25) continue;
                var pivot = q.Pivot;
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
                bool activeStage = stage == 4 || (stage is 5 or 6 && (hit.ApparitionHit || hit.Effect == 6833));
                if (stopped || !CurrentGameWork || !activeStage || p.Closed || p.LeavingArea || p.Paused || InGracePeriod(p)) return null;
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
            7031 => "clone_trap_beam.ao",
            _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "Unsupported Sirus DIE beam row"),
        };
        async Task Beam(Player c, Hit hit, (int X, int Y) aim, double now)
        {
            double angle = Math.Atan2(aim.Y - hit.From.Y, aim.X - hit.From.X);
            float yaw = (float)(angle + Math.PI / 2);
            if (hit.Effect == 7031)
            {
                // `clone_trap_beam/rig.amd` has a single clip `clonetrap_beam` (0, 1000 ms) on `beam_length`, plus
                // `TripleBeam/triple_beam_03_lightning.ao` (clip 4) for the solid lightning core mesh.
                await Fx(c, hit.From, Art + "clone_trap_beam.ao", now + 1.0, clip: 0, rotation: yaw);
                await Fx(c, hit.From, Art + "TripleBeam/triple_beam_03_lightning.ao", now + 1.0, clip: 4, rotation: yaw);
                return;
            }
            // Each elemental AO shares impact_beams/rig.amd. Its clip order is
            // beam_strike(0), final_beam_strike(1), tripleBeam_01(2), tripleBeam_02(3), tripleBeam_03(4).
            // PermanentServerEffect does not start the AO's default animation, so explicitly play clip 4.
            await Fx(c, hit.From, Art + BeamArt(hit.Effect), now + 1.0, clip: 4, rotation: yaw);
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
                await Gate.WaitAsync();
                try
                {
                    // The initiating player leaving must not stop the animation for the rest of the party, so the check
                    // is on the fight and on the object, not on `c`.
                    if (body is null || stopped) return;
                    if (visuals.All(v => v.Id != id)) return;
                    if (Present.FirstOrDefault() is not { } viewer) return;
                    await SendWorldRecord(viewer, id, () => InstanceProtocol.AnimationUpdate(id, 0, clip, 1));
                }
                finally { Gate.Release(); }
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
                await Gate.WaitAsync();
                try
                {
                    // `c` is only the clock's owner; it may have left while the party stayed, so the effect is built
                    // for whichever member is still present.
                    if (body is null || stopped)
                    {
                        if (Trace) Console.WriteLine($"[Sirus] FxAt skipped {model}: body={body is null} stopped={stopped}");
                        return;
                    }
                    if (Present.FirstOrDefault() is not { } live) return;
                    if (Trace) Console.WriteLine($"[Sirus] FxAt firing {model} scale {scale}");
                    await Fx(live, at, model, AreaTime(live) + seconds, clip, rotation, scale: scale);
                }
                finally { Gate.Release(); }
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
                // The object is created at `Transitionable` state 1, which runs no handler and draws nothing, so the
                // `loop` clip has to be named explicitly — otherwise a player who joins or re-enters later (`Bind`
                // replays every visual) sees an invisible wall.
                if (fx.WallLoop) await SendWorldRecord(p, fx.Id, () => InstanceProtocol.AnimationUpdate(fx.Id, 0, WallLoop, 1));
                return;
            }
            if (fx.Blocking) p.SetBlocker(fx.Id, fx.At.X, fx.At.Y, 2);
            var obj = new EffectObject(fx.At.X, fx.At.Y, fx.Model) { Rotation = fx.Rotation, Scale = fx.Scale };
            await SendWorldCreate(p, fx.Id, () => InstanceEntities.CreateObject(fx.Id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()));
            await SendWorldRecord(p, fx.Id, () => InstanceProtocol.EnterWakeZone(fx.Id));
            if (fx.Clip is uint clip) await SendWorldRecord(p, fx.Id, () => InstanceProtocol.AnimationUpdate(fx.Id, 0, clip, 1));
        }
        /// <summary>Takes one effect or wall off one player's view: its blocker and both barrier sets go, so a wall
        /// removed here cannot leave an entry behind that keeps `Player.UpdateBarrier` off its empty fast path. The
        /// object itself is removed once for the whole area by <see cref="DropVisualAll"/>.</summary>
        void DropVisual(Player p, Visual fx)
        {
            p.RemoveBlocker(fx.Id);
            bool changed = p.DoorBarriers.Remove(fx.Id);
            changed |= p.SightDoorBarriers.Remove(fx.Id);
            if (changed) p.UpdateBarrier();
        }
        /// <summary>Takes one effect or wall off the field for every viewer, with whatever it blocked. The `0x2bd`
        /// removal is sent once, not once per player: in co-op the old per-player loop put one duplicate removal on the
        /// wire for each extra member.</summary>
        async Task DropVisualAll(Visual fx)
        {
            foreach (var p in players.ToArray()) DropVisual(p, fx);
            await Remove(fx.Id);
        }
    }
}
