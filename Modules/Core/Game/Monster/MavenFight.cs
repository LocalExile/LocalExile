using System.Text.Json;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// The Maven encounter's shared state. The Maven and the Nucleus are two area bosses and therefore two
/// <see cref="AtlasBossFight"/> instances; this object is the single state machine both read, so the fight alternates
/// Maven → Brain Blast → Nucleus → Maven once per bar (client data: TheMaven + MavenBrainBoss are both
/// <c>Bosses_MonsterVarietiesKeys</c> of MavenBoss; the server's Rulesets row 112 MavenBossFightRules owns the sequence).
/// </summary>
static partial class MavenEncounter
{
    internal const string Area = "MavenBoss";
    // Geometry, from the arena's own placements (live log: centre (229,229), the two platform centres (131,230) and
    // (327,228)): the circular arena is about 90 cells in radius and the two outer platforms sit opposite each other
    // on its rim (~98 cells out).
    internal const int ArenaRadius = 90;              // dev value: main circular arena radius (cells)
    internal const int OrbitRadius = 102;             // dev value: where the Nucleus circles outside the arena
    // The client's ring spin (ruleset 112, FUN_141731710) settles at speed 0x3e490fdb = pi/16 rad/s (~32 s per
    // lap) and the Nucleus' two thin beams rotate at the same rate ("same speed as the outer ring"). Both turn
    // counter-clockwise on the +Y-down screen; see RingAngularSpeed for the sign.
    internal const double OrbitAngularSpeed = Math.PI / 16;
    // The client applies the ruleset 112 angle straight to the rings' Positioned rotation (+0x29c), and that
    // rotation grows clockwise on screen (0 faces north/-Y, +pi/2 faces east/+X). A negative rate therefore spins
    // the arena rings counter-clockwise.
    internal const double RingAngularSpeed = -OrbitAngularSpeed;
    // Volatile Orb chain (the frost orb mechanic). The Nucleus' frost volley (11729 MavenBrainSmallProjectileBarrage,
    // a cold projectile with always_pierce) fires 16 piercing projectiles about every 35 s, evenly spread around the
    // arena; a projectile that reaches the arena edge leaves an orb on one of two concentric tracks — even slots on
    // the outer track (clockwise), odd slots on the inner track (counter-clockwise), both at the arena rings'
    // angular speed. An orb never chases: when a player comes close it stops and explodes about 1 s later (cold +
    // chill). The video gives the cadence, the 16 projectiles, the two tracks and directions, the 1 s delay and the
    // "small cold damage + chill" qualitatively; every number marked dev is a development value.
    internal const double FrostVolleyIntervalSeconds = 35.0;   // video: about 35 s between frost volleys
    internal const int FrostVolleyProjectiles = 16;            // video: 16 projectiles per volley (8 per track)
    internal const double FrostVolleyFirstShotSeconds = 1.1;   // epic_barrage_01 contact (monster_contacts: 1100 ms)
    internal const double FrostVolleyShotInterval = 0.15;      // dev value: spacing of the 16 shots inside the cast
    internal const double OrbTrackAngularSpeed = OrbitAngularSpeed; // same angular speed as the rotating arena rings
    // Both tracks ride the walkable arena floor (the combat disc reaches r~84-90; beyond that the outer platform
    // ring starts, so 100/72 still looked too wide in game). Inner/outer ratio stays ~0.7 as in the reference shot.
    internal const int OrbOuterTrackRadius = 84;               // outer track at the floor edge
    internal const int OrbInnerTrackRadius = 58;               // inner track on the floor
    internal const double OrbDetonationDelay = 1.0;            // video: about 1 s after the player comes close
    internal const double OrbContactRadius = 6.0;              // inner track: how close a player arms the explosion
    internal const double OrbOuterContactRadius = 12.0;        // outer track: collision volume doubled (user request)
    internal const double OrbExplosionRadius = 7.0;            // dev value: blast radius of the orb explosion
    internal const int OrbMaxCount = 48;                       // safety cap: three volleys of 16
    internal const double OrbEdgeMinRadius = 50;               // dev value: ends nearer the centre are not the arena edge
    internal const int PlatformRadius = 20;           // dev value: the two outer platforms' safe radius
    internal const int MemoryMarkerRadius = 34;       // dev value: how far from centre the sector markers sit
    internal const double BlastSeconds = 4.0;         // 11726 CastTime 4000
    // A spawned monster's animated object starts on its default_animation; sml_projectile.ao defaults to "projectile"
    // (the blue comet), so the orb has to be told to play its idle clip (1-based rig order in
    // brain/mb/volatile_projectile/rig.amd: 1 death, 2 enraged_idle, 3 enraged_spellcast, 4 idle, 5 impact,
    // 6 projectile, 7 spellcast), which is the round volatile orb with crackling arcs shown in the reference.
    internal const uint OrbIdleClip = 4;
    // 0x1b2 clip of the awakened purple lightning orb: sml_projectile.ao ParticleEffects 1-based order is
    // 1 death, 2 enraged_idle, 3 enraged_spellcast, 4 idle, 5 impact, 6 projectile, 7 spellcast.
    internal const uint OrbEnragedClip = 2;
    // Collapse Volatiles ("Mine!" / 我的!): after a new frost volley lands the Maven wakes every orb on the field;
    // they chase (fast to slow) for 5 s, then self-destruct where they are (same lightning blast, no return to track).
    internal const double LightningOrbChaseSeconds = 5.0;
    internal const double LightningOrbChaseStartSpeed = 36.0;   // cells/s (the player's walk speed is 37)
    internal const double LightningOrbChaseEndSpeed = 14.0;
    internal const double LightningOrbContactRadius = 12.0;     // the big purple orb arms from further away
    internal const double LightningOrbDetonationDelay = 0.5;    // woken lightning orbs explode 0.5 s after arming (cold 1 s)
    internal const double NucleusResumeGraceSeconds = 2.5; // breather after the blast before the Nucleus attacks again
    // No added lead-in: the Brain Blast channel (11726, 4 s) starts on the tick the Maven's bar empties, with the
    // ring halting, the outer platforms opening/flashing golden and the Nucleus teleporting to the arena centre.
    internal const double BlastLeadSeconds = 0.0;
    internal const double MemoryChargeSeconds = 22.0; // dev value: circle fills the arena in this many seconds (mistakes shorten it)
    internal const double MemoryCorrectRetreat = 0.08; // dev value: each correct step pulls the circle back by 8% of arena progress
    // A wrong step must not be farmable: each mistake multiplies the expansion speed by x2.5 with no cap (consecutive
    // mistakes stack), while a correct step slows it by x0.8 and retreats the ring 8%.
    internal const double MemoryWrongSpeedup = 2.5;
    internal const double MemoryMinSpeed = 0.25;
    internal const double GravityWellLifetimeSeconds = 20.0; // dev value: wiki specifies phase cleanup, not a per-well duration.
    // The void_zone mesh spans +-242 units (~22.3 cells) and is drawn at scale 1.3, so the visible pool is ~29 cells
    // across the radius: the slow and DoT must cover the whole visible pool, not just a tiny 8-cell core.
    internal const int GravityWellRadius = 29;
    // Final phase: five beams from the centre (a pentagram/starfish), rotating counter-clockwise at the same
    // angular speed as the Nucleus phase's one-line thin beams (OrbitAngularSpeed = pi/16 rad/s).
    internal const double FinalBeamSpeed = OrbitAngularSpeed;
    internal const int FinalBeamCount = 5;            // wiki: five rotating beams
    internal const int FinalBeamHalfWidth = 3;        // dev value (cells)
    internal const double FinalGapHalfWidth = 6.5;    // dev value (cells)
    // Each beam has one safe gap that slides uniformly (linear, bouncing at both ends) between these radii; the
    // five gaps start at fixed phases a fifth of the cycle apart, so they are never at the same radius.
    internal const double FinalGapMinRadius = 14.0;
    internal const double FinalGapMaxRadius = 76.0;
    internal const double FinalGapSpeed = 8.0;        // cells/s along the beam (slower sweep)

    internal enum OrbPhase { Orbiting, Detonating }

    internal sealed class OrbState
    {
        public uint Id;
        public OrbPhase Phase = OrbPhase.Orbiting;
        /// <summary>&gt; 0: armed and no longer moving; the explosion lands at DetonateAt on BlastAt.</summary>
        public double DetonateAt;
        public (int X, int Y) BlastAt;
        /// <summary>Screen math angle on its track (atan2(y - cy, x - cx)).</summary>
        public double Angle;
        /// <summary>Outer track: clockwise; inner track: counter-clockwise.</summary>
        public bool OuterTrack;
        /// <summary>0x1b2 clip currently sent for this orb (0 none, else OrbIdleClip / OrbEnragedClip).</summary>
        public uint ClipSent;
        /// <summary>Awakened by the Maven's "Mine!" (Collapse Volatiles): purple lightning orb chasing the player.</summary>
        public bool Lightning;
        /// <summary>Area time the chase began (the 5 s chase clock and fast-to-slow speed both read it).</summary>
        public double ChaseStarted;
    }

    internal sealed class Well
    {
        public int X, Y, Radius;
        public double Until;
        public uint FxId;
    }

    internal sealed class Sync
    {
        /// <summary>0..2 = the Maven's three normal bars; 3 = the final bar.</summary>
        public int MavenBar;
        /// <summary>0..2 = the Nucleus' three bars (100→66, 66→33, 33→0).</summary>
        public int NucleusBar;
        public bool BlastRunning;
        public double BlastStart, BlastAt;
        public bool BlastHit;
        public bool NucleusActive;
        public bool NucleusDone;
        public bool Final;
        public bool FinalBeamsOn;
        public double FinalBeamsStart;
        public bool Uber;
        public bool UberClassified;
        public bool PlatformsKnown;
        public (int X, int Y) PlatformA, PlatformB;
        public readonly List<Well> Wells = [];
        /// <summary>Volatile Orbs by entity id: frost orbiting orbs, awakened chasers and armed detonations.</summary>
        public readonly Dictionary<uint, OrbState> Orbs = [];
        public readonly List<uint> Adds = [];
        public readonly Dictionary<uint, double> GameUntil = [];
        public readonly List<(int X, int Y, double At)> PendingWells = [];
        /// <summary>Frost volley projectiles that reached the arena edge; the next tick spawns the orb there.</summary>
        public readonly List<(int X, int Y)> PendingFrostOrbs = [];
        public double NextOrbAt, NextBallAt, NextDecelAt, NextIonAt, NextSummonAt;
        /// <summary>Area time the arena rings (re)started spinning (0 = not started yet).</summary>
        public double RingSpinStart;
        /// <summary>Angle the rings start from at RingSpinStart (latched when they halt for a Brain Blast).</summary>
        public double RingBaseAngle;
        /// <summary>Rings held still (Brain Blast transition): angle stays RingBaseAngle until StartRings.</summary>
        public bool RingFrozen;
        /// <summary>Area time the Nucleus resumes its attack rotation after a Brain Blast (players are still stepping
        /// off the outer safe platforms they hid on; its first Ion Cannon / frost volley used to freeze them there).</summary>
        public double NucleusAttackAt;
        /// <summary>The base angle of the current frost volley's 16 evenly spaced slots (orbs snap onto them).</summary>
        public double FrostVolleyBaseAngle;
        /// <summary>Frost volley shots still in flight; each landing (QueueFrostOrbAt) decrements it.</summary>
        public int FrostVolleyShotsInFlight;
        /// <summary>A frost volley is being tracked: when its last shot has landed the orbs are woken.</summary>
        public bool FrostVolleyAwakenPending;
        /// <summary>Set once a landed volley should trigger the Maven body's "Mine!" cast (handled by MavenFight).</summary>
        public bool AwakenRequested;
    }

    static readonly Store<InstanceState, Sync> States = new();
    const string StateKey = "MavenEncounter.state";

    // The module hot-reloads while the servers run; the static States table above is lost on reload, which used to
    // reset the shared phase machine (NucleusActive/NucleusDone/MavenBar) and leave the Nucleus stranded immune to
    // every hit including /kill. Persist the phase fields on the instance (it survives module reloads and saves).
    sealed record PersistedOrb(uint Id, int Phase, double DetonateAt, int X, int Y, double Angle, bool OuterTrack,
        bool Lightning, double ChaseStarted);

    sealed record PersistedWell(int X, int Y, int Radius, double Until);

    sealed record Persisted(
        int MavenBar, int NucleusBar, bool BlastRunning, double BlastStart, double BlastAt, bool BlastHit,
        bool NucleusActive, bool NucleusDone, bool Final, bool FinalBeamsOn, double FinalBeamsStart,
        bool Uber, bool UberClassified, bool PlatformsKnown, int Ax, int Ay, int Bx, int By,
        double RingSpinStart, double RingBaseAngle, bool RingFrozen, PersistedOrb[]? Orbs,
        uint[]? Adds = null, PersistedWell[]? Wells = null, double NucleusAttackAt = 0);

    internal static Sync Of(Player player) => States.GetValue(player.Instance, inst => Restore(inst));

    static Sync Restore(InstanceState inst)
    {
        var s = new Sync();
        if (!inst.ContentState.TryGetValue(StateKey, out var raw)) return s;
        try
        {
            if (JsonSerializer.Deserialize<Persisted>(raw) is not { } p) return s;
            s.MavenBar = Math.Clamp(p.MavenBar, 0, 3);
            s.NucleusBar = Math.Clamp(p.NucleusBar, 0, 2);
            s.BlastRunning = p.BlastRunning;
            s.BlastStart = Finite(p.BlastStart);
            s.BlastAt = Finite(p.BlastAt);
            s.BlastHit = p.BlastHit;
            s.NucleusActive = p.NucleusActive;
            s.NucleusDone = p.NucleusDone;
            s.Final = p.Final;
            s.FinalBeamsOn = p.FinalBeamsOn;
            s.FinalBeamsStart = Finite(p.FinalBeamsStart);
            s.Uber = p.Uber;
            s.UberClassified = p.UberClassified;
            s.PlatformsKnown = p.PlatformsKnown;
            s.PlatformA = (p.Ax, p.Ay);
            s.PlatformB = (p.Bx, p.By);
            s.RingSpinStart = Finite(p.RingSpinStart);
            s.RingBaseAngle = Finite(p.RingBaseAngle);
            s.RingFrozen = p.RingFrozen;
            // A channel that was mid-flight when the module reloaded lost its dome art: restart its clock so the
            // next tick rebuilds the dome and the full 4 s warning before any damage can land.
            if (s.BlastRunning && !s.BlastHit)
            {
                s.BlastStart = 0;
                s.BlastAt = 0;
            }
            // Final-phase beams are recreated by the next MavenFight tick when their effect ids are gone.
            if (p.Adds is { Length: > 0 }) s.Adds.AddRange(p.Adds);
            if (p.Wells is { Length: > 0 })
                foreach (var w in p.Wells)
                    s.Wells.Add(new Well
                    {
                        X = w.X, Y = w.Y, Radius = Math.Clamp(w.Radius, 1, 200), Until = Finite(w.Until), FxId = 0,
                    });
            s.NucleusAttackAt = Finite(p.NucleusAttackAt);
            // The orbs are monsters that outlive a module reload or save: adopt them by id (TickOrbs drops any whose
            // entity is gone).
            foreach (var o in p.Orbs ?? [])
                s.Orbs[o.Id] = new OrbState
                {
                    Id = o.Id, Phase = (OrbPhase)Math.Clamp(o.Phase, 0, 1), DetonateAt = Finite(o.DetonateAt),
                    BlastAt = (o.X, o.Y), Angle = Finite(o.Angle), OuterTrack = o.OuterTrack,
                    Lightning = o.Lightning, ChaseStarted = Finite(o.ChaseStarted),
                };
        }
        catch (JsonException) { }
        return s;
    }

    internal static void Save(Player player)
    {
        if (!States.TryGetValue(player.Instance, out var s)) return;
        try
        {
            player.Instance.ContentState[StateKey] = JsonSerializer.Serialize(new Persisted(
                s.MavenBar, s.NucleusBar, s.BlastRunning, s.BlastStart, s.BlastAt, s.BlastHit,
                s.NucleusActive, s.NucleusDone, s.Final, s.FinalBeamsOn, s.FinalBeamsStart,
                s.Uber, s.UberClassified, s.PlatformsKnown, s.PlatformA.X, s.PlatformA.Y,
                s.PlatformB.X, s.PlatformB.Y, s.RingSpinStart, s.RingBaseAngle, s.RingFrozen,
                [.. s.Orbs.Values.Select(o => new PersistedOrb(o.Id, (int)o.Phase, o.DetonateAt,
                    o.BlastAt.X, o.BlastAt.Y, o.Angle, o.OuterTrack, o.Lightning, o.ChaseStarted))],
                [.. s.Adds], [.. s.Wells.Select(w => new PersistedWell(w.X, w.Y, w.Radius, w.Until))],
                s.NucleusAttackAt));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
    }

    internal static Sync? For(Player player) => States.TryGetValue(player.Instance, out var s) ? s : null;
    internal static void Drop(Player player)
    {
        States.Remove(player.Instance);
        player.Instance.ContentState.TryRemove(StateKey, out _);
    }
    internal static bool IsUber(Player player) => player.Area.Monsters.Values.Any(m => m.Variety?.Id is
        AtlasBosses.MavenEnraged or AtlasBosses.MavenEnragedGauntlet or AtlasBosses.MavenBrainGauntlet);

    /// <summary>The Nucleus' decelerating shot creates its ground pool where the flight actually ends, not at a
    /// separately randomized aim cell. ProjectileHostile reports hit/terrain/range/lifetime endpoints here.</summary>
    internal static Task QueueGravityWell(Player player, (int X, int Y) at)
    {
        var s = Of(player);
        s.PendingWells.Add((at.X, at.Y, AreaTime(player)));
        return Task.CompletedTask;
    }

    /// <summary>A frost volley projectile reached its end (ProjectileHostile): the orb it leaves behind is spawned on
    /// the next MavenFight tick, because the projectile runtime must not create monsters.</summary>
    internal static void QueueFrostOrbAt(Player player, (int X, int Y) at)
    {
        var s = Of(player);
        if (s.FrostVolleyShotsInFlight > 0) s.FrostVolleyShotsInFlight--;
        if (s.Orbs.Count + s.PendingFrostOrbs.Count >= OrbMaxCount) return;
        s.PendingFrostOrbs.Add((at.X, at.Y));
    }

    /// <summary>0x2bc Positioned component 0 update (reader 0x141e33c50): mask 0x08 reads one LE float and writes the
    /// object's rotation (+0x29c). Used to spin the persistent beams.</summary>
    internal static byte[] EffectRotation(uint id, float rotation) =>
        InstanceEntities.ComponentUpdate(id, 0, new BlobWriter().U16(0x08).F32(rotation).ToArray());

    /// <summary>0x2bc Positioned component 0 update, mask 0x20: uniform scale + x/y stretch (local Y is along the
    /// beam for rotating_fbb/orb_beams.ao, so the y stretch shortens the beam without thinning it).</summary>
    internal static byte[] EffectShape(uint id, float scale, float stretchX, float stretchY) =>
        InstanceEntities.ComponentUpdate(id, 0,
            new BlobWriter().U16(0x20).F32(scale).F32(stretchX).F32(stretchY).ToArray());

    /// <summary>rotating_fbb beam mesh root-to-end length in cells (the SMD reaches -900.5 units along local -Y).</summary>
    internal const double FinalBeamLengthCells = 900.5 * 23.0 / 250.0;

    /// <summary>Retires every orb and pending orb of the fight (Brain Blast, phase changes, cleanup).</summary>
    internal static async Task ClearOrbs(Player player, Sync s)
    {
        s.PendingFrostOrbs.Clear();
        s.FrostVolleyShotsInFlight = 0;
        s.FrostVolleyAwakenPending = false;
        s.AwakenRequested = false;
        if (s.Orbs.Count == 0) return;
        uint[] ids = [.. s.Orbs.Keys];
        s.Orbs.Clear();
        await CampaignBossHelpers.RetireMonsters(player, ids);
    }

    /// <summary>The two outer platforms are opposite each other across the arena. The area's entry spawn is one of
    /// them (the player enters through the portal on a platform); the other is its mirror across the arena centre.
    /// When the spawn turns out to be inside the arena (deviation), fall back to a fixed diagonal.</summary>
    internal static void EnsurePlatforms(Player player, Sync s, (int X, int Y) centre)
    {
        if (s.PlatformsKnown) return;
        s.PlatformsKnown = true;
        (int X, int Y) a = (player.Layout.SpawnX, player.Layout.SpawnY);
        // A spawn inside the arena is not one of the two outer platforms; fall back to the centre of the east
        // safe wedge (r~98, 0 degrees), the position the live arena uses, so OnPlatform and the golden markers
        // match the protected wedges instead of a diagonal point at r~48 inside the arena.
        if (Dist(a, centre) < ArenaRadius * 0.7)
            a = (centre.X + 98, centre.Y);
        s.PlatformA = a;
        s.PlatformB = (2 * centre.X - a.X, 2 * centre.Y - a.Y);
        Console.WriteLine($"[Maven] platforms: A=({a.X},{a.Y}) B=({s.PlatformB.X},{s.PlatformB.Y}) centre=({centre.X},{centre.Y})");
    }

    /// <summary>Whether the player stands on an open outer safe platform. The two platforms are the east and west
    /// wedges of the arena ring (MavenPlatform_01.ao's walk hull leaves 161°..200° and 341°..21° open at r≈81..124,
    /// MavenPlatform_02.ao closes them); the test mirrors that wedge: radius 84..122 cells and within 18° of the
    /// platform's direction from the arena centre (the midpoint of PlatformA/PlatformB).</summary>
    internal static bool OnPlatform(Player player, Sync s, double now)
    {
        var pos = player.Walk.Position(now);
        var centre = ((s.PlatformA.X + s.PlatformB.X) / 2, (s.PlatformA.Y + s.PlatformB.Y) / 2);
        return InSafeWedge(pos, s.PlatformA, centre) || InSafeWedge(pos, s.PlatformB, centre);
    }

    static readonly double SafeWedgeCos = Math.Cos(18 * Math.PI / 180);

    static bool InSafeWedge((int X, int Y) pos, (int X, int Y) platform, (int X, int Y) centre)
    {
        double dx = pos.X - centre.X, dy = pos.Y - centre.Y;
        double r = Math.Sqrt(dx * dx + dy * dy);
        if (r < 84 || r > 122) return false;
        double px = platform.X - centre.X, py = platform.Y - centre.Y;
        double p = Math.Sqrt(px * px + py * py);
        if (p <= 0 || r <= 0) return false;
        return (dx * px + dy * py) / (r * p) >= SafeWedgeCos;
    }

    internal static int NucleusBarPercent(int bar) => bar switch { 0 => 100, 1 => 66, _ => 33 };

    /// <summary>A restored persisted double: non-finite values would stall deadlines forever, so fall back to 0.
    /// </summary>
    internal static double Finite(double value) => double.IsFinite(value) ? value : 0;

    /// <summary>Safety cap on live Gravity Wells; past it the oldest well (and its art) is evicted.</summary>
    internal const int WellMaxCount = 24;

    internal static double Dist((int X, int Y) a, (int X, int Y) b) =>
        Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    internal static double PointSegmentDistance((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq <= 0.0001) return Dist(p, a);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        double px = a.X + t * dx, py = a.Y + t * dy;
        return Math.Sqrt(Math.Pow(p.X - px, 2) + Math.Pow(p.Y - py, 2));
    }

    internal static string DamageTrace(DamagePacket damage) => string.Join("/", new[]
    {
        damage[DamageType.Physical], damage[DamageType.Fire], damage[DamageType.Cold], damage[DamageType.Lightning],
    }.Select(x => $"{x.Min:0}-{x.Max:0}"));

    internal static string SkillLabel(int effect) => effect switch
    {
        11748 => "basic", 11740 => "cascade", 11739 => "tri-beam", 11750 => "super-fire",
        11741 => "circle-slam", 11761 => "collapse", 11736 or 11737 or 11738 => "memory",
        11727 => "ball", 11728 => "large-barrage", 11729 => "small-barrage", 11752 or 11753 or 11754 => "decel",
        11724 => "ion", 11726 => "blast", _ => $"effect-{effect}",
    };

    /// <summary>The always-ignite/shock/freeze hit settings the Maven's slam/blast skills carry (GrantedEffect stat sets).</summary>
    internal static readonly PlayerElementalAilments.HitSettings AlwaysAilments =
        IncomingAilmentSettings(stat => stat is var s && (s == Stat.AlwaysIgnite || s == Stat.AlwaysFreeze || s == Stat.AlwaysShock) ? 1 : 0);

    /// <summary>Brain Blast reference damage card: level 84 is 72,371-108,098 lightning plus 72,371-108,098 cold with
    /// 5% elemental penetration; level 85 is about 7% higher with 20% penetration. 100% shock and freeze (no ignite),
    /// cannot be blocked, spell-suppressed or evaded.</summary>
    internal static DamagePacket BrainBlastDamage(bool higher)
    {
        double scale = higher ? 1.07 : 1.0;
        DamageRange R(int min, int max) => new((int)Math.Round(min * scale), (int)Math.Round(max * scale));
        return DamagePacket.Of(DamageType.Lightning, R(72371, 108098))
            .Add(DamageType.Cold, R(72371, 108098));
    }

    internal static readonly PlayerElementalAilments.HitSettings BlastAilments =
        IncomingAilmentSettings(stat => stat is var s && (s == Stat.AlwaysFreeze || s == Stat.AlwaysShock) ? 1 : 0);

    // Ruleset 112 (MavenBossFightRules) wire packets. FUN_141731a60 reads sub-id 0 as u8 state + four f32
    // (angle, speed, acceleration, elapsedSeconds) and FUN_141731710 integrates
    // angle + t*speed + 0.5*t^2*acceleration onto every arena ring (globals.rings) every frame. Sub-id 1
    // ("stop rings", also the maven_boss_stop_rings event) decelerates to rest over 5 s and sub-id 2
    // ("start rings", also maven_boss_start_rings) accelerates over 5 s to +pi/16 — both clockwise, so the server
    // never sends them; it sends state-1 snapshots with RingAngularSpeed (negative = counter-clockwise).
    internal static byte[] RingData(ReadOnlySpan<byte> payload) => InstanceRulesets.Data(112, payload);
    internal static byte[] RingState(byte state, float angle, float speed, float acceleration, float elapsed) =>
        RingData(new BlobWriter().U8(0).U8(state).F32(angle).F32(speed).F32(acceleration).F32(elapsed).ToArray());
    /// <summary>State-1 (constant spin) snapshot: the client keeps integrating from this angle at RingAngularSpeed.</summary>
    internal static byte[] RingSpin(float angle) => RingState(1, angle, (float)RingAngularSpeed, 0f, 0f);
    /// <summary>Holds the rings at <paramref name="angle"/> (state 1 with zero speed: the client keeps the angle).</summary>
    internal static byte[] RingHold(float angle) => RingState(1, angle, 0f, 0f, 0f);
    internal static float RingAngle(Sync s, double now) =>
        (float)(s.RingBaseAngle + (s.RingFrozen ? 0 : RingAngularSpeed * (now - s.RingSpinStart)));
}

/// <summary>
/// The Maven (<c>TheMaven</c> in <c>MavenBoss</c>). One controller for the whole encounter: three Maven bars, each
/// followed by a Brain Blast and a Nucleus bar (100→66, 66→33, 33→0); then the final bar with five rotating Brain
/// Beams. The Nucleus is driven by <see cref="MavenBrainFight"/> through <see cref="MavenEncounter.Sync"/>.
/// </summary>
sealed partial class MavenFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/";
    const string StasisPodArt = Art + "stasis_pod/stasis_pod.ao";
    const string StartFightArt = Art + "start_fight_01/rig.ao";
    const string EyeLaserAoeArt = Art + "carpet_bomb_01/eyelaser_aoe.ao";
    const string ExplosionArt = Art + "explosion/explosion.ao";
    const string VoidZoneArt = Art + "brain/void_zone/rig.ao";
    const string MemoryRevealArt = Art + "memory_game/arena_platform/reveal_platform.ao";
    const string MemoryDmgCircleArt = Art + "memory_game/dmg_circle/dmg_circle.ao";
    const string ArenaExplosionArt = Art + "brain/arena_wide_explosion/wideexplosion.ao";
    // Circle Slam's telegraph/explosion art: spellcast_aoe_01/aoe.ao (the purple cage + blast). It is the only
    // explosion visual now (the separate ExplosionArt spawn was the no-damage duplicate).
    const string CircleCageArt = Art + "spellcast_aoe_01/aoe.ao";
    // aoe.ao's `once` clip fires its boom particles at 1.866 s (boom_grdup) and 1.972 s (explode_cy); the 3 s
    // object lifetime only kept the object alive 1 s after the visible blast, so the hit landed after the cage
    // had already exploded and players who walked out in between took nothing.
    const double CircleSlamBoomSeconds = 1.97;

    MonsterAttack CircleSlamAttack(bool higher)
    {
        DamagePacket damage;
        if (higher)
            damage = DamagePacket.Of(DamageType.Physical, new DamageRange(634, 951))
                .Add(DamageType.Fire, new DamageRange(10352, 15527))
                .Add(DamageType.Cold, new DamageRange(10352, 15527))
                .Add(DamageType.Lightning, new DamageRange(10352, 15527));
        else
            damage = DamagePacket.Of(DamageType.Physical, new DamageRange(297, 446))
                .Add(DamageType.Fire, new DamageRange(4854, 7281))
                .Add(DamageType.Cold, new DamageRange(4854, 7281))
                .Add(DamageType.Lightning, new DamageRange(4854, 7281));
        return new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.MavenCircleSlamEffect), 1.0, 45, damage)
        {
            Spell = true, Scripted = true, NoContact = true, CannotBeBlockedDodgedOrSuppressed = true,
            CannotBeEvaded = true, Ailments = MavenEncounter.AlwaysAilments,
            ElementalPenetrationPct = higher ? 20 : 5,
        };
    }
    const string RotatingOrbArt = Art + "rotating_fbb/orb.ao";
    const string RotatingBeamsArt = Art + "rotating_fbb/orb_beams.ao";
    const string RotatingRingArt = Art + "rotating_fbb/orb_outer_ring.ao";

    protected override string Name => "[Maven]";
    protected override ushort ImmunityRow => AtlasBosses.MavenStasisBuffRow;
    protected override string ShieldArt => StasisPodArt;
    protected override string ShieldOffArt => StartFightArt;
    protected override bool SuppressPlayerDamage => MavenDebug.Read().PlayerGod;
    bool UberEncounter => Variety.Id is AtlasBosses.MavenEnraged or AtlasBosses.MavenEnragedGauntlet;

    MavenEncounter.Sync? sync;
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    // Skill rotation (normal Maven phase).
    double nextBasic, nextCascade, nextTriBeam, nextSuperFire, nextCircleSlam, nextTeleport, nextMemory;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];

    // Memory Game: three sectors (Left, Right, Top), sequence 3/5/6.
    enum Memory { None, Showing, Launching, Solving, Failing }
    Memory mem;
    int[] sequence = [];
    int showIndex;
    double memNextFlashAt, memChargeStart, memChargeSeconds = MavenEncounter.MemoryChargeSeconds, memNextCircleFxAt, memNextDamageTick;
    double memChargeProgress, memChargeSpeed = 1, memChargeLastAt;
    // Failure blast: started by FinishMemory, resolved once on the encounter clock by TickMemory (not by a
    // per-runner delay continuation, which a disconnect/transfer during the 4 s wait used to abandon).
    double memFailAt;
    (int X, int Y) memFailCentre;
    uint memRingFx, memCircleFx;
    bool memAngryPlayed;
    readonly Dictionary<uint, int> memProgress = [];
    readonly Dictionary<uint, int> memLastSector = [];
    readonly Dictionary<uint, double> memLastStepAt = [];
    readonly HashSet<uint> memSolved = [];
    readonly HashSet<uint> memDetonated = [];
    readonly Dictionary<Player, ArenaHazards.Exposure> memExposure = [];
    // After the Memory Game explosion: the tri-element Maven's Game DoT lingers briefly (dev 2 s; the exact
    // duration is not in the client tables).
    const double MemoryGameAfterDotSeconds = 2.0;
    double memoryBurnUntil, nextMemoryBurnTick;
    bool memoryBurnHigher;
    readonly Dictionary<Player, ArenaHazards.Exposure> memoryBurnExposure = [];

    // Final phase: five rotating beams with moving gaps.
    uint finalOrbFx, finalRingFx;
    uint[] finalBeamsFx = [];
    uint[] finalOuterBeamsFx = [];
    double nextFinalBeamTick;
    double nextAutoPhase;
    string? appliedForcePhase;
    int? appliedMavenBar, appliedNucleusBar;
    double testRequestAt = double.NegativeInfinity;

    // Ground DOT exposures.
    readonly Dictionary<Player, ArenaHazards.Exposure> wellExposure = [];
    double nextWellTick;
    double nextRingTick;

    MavenEncounter.Sync Sync(Player p)
    {
        sync ??= MavenEncounter.Of(p);
        if (MavenEncounter.IsUber(p)) sync.Uber = true;
        return sync;
    }

    protected override async Task OnBound(Player player)
    {
        // Re-sync a returning player: the ring's current spin angle (ruleset 112 state 1) and, while a Brain Blast is
        // running, the two open outer safe platforms. The phase clock and damage state remain owned by
        // MavenEncounter.Sync.
        var bound = MavenEncounter.For(player);
        if (bound is not null)
        {
            if (bound.RingSpinStart <= 0)
            {
                bound.RingSpinStart = AreaTime(player);
                MavenEncounter.Save(player);
            }
            float ringAngle = MavenEncounter.RingAngle(bound, AreaTime(player));
            await Send(player, bound.RingFrozen ? MavenEncounter.RingHold(ringAngle) : MavenEncounter.RingSpin(ringAngle),
                "0x02c9 MavenBossFightRules ring spin state");
            if (bound.BlastRunning && MavenArena.Of(player) is { } arena)
                await arena.SetOuterPlatforms(player, true);
            foreach (var orb in bound.Orbs.Values)
                await Send(player, InstanceProtocol.AnimationUpdate(orb.Id, 0,
                        orb.Lightning ? MavenEncounter.OrbEnragedClip : MavenEncounter.OrbIdleClip, 1),
                    $"0x1b2 frost orb {orb.Id:x} clip");
        }

        // The memory sequence belongs to this controller, so restore its visible progress without starting a second
        // memory game or resetting the shared sequence.
        if (mem != Memory.None && showIndex > 0)
        {
            string shown = string.Join(", ", sequence.Take(showIndex).Select(s => s switch
            {
                0 => "Left", 1 => "Right", _ => "Top",
            }));
            await Send(player, InstanceChat.ChatLine($"Memory Game — {shown}. Repeat the shown sectors."), null);
        }
    }

    internal static bool IsPinned(string pinned, string actor)
    {
        int colon = pinned.IndexOf(':');
        if (colon >= 0) return pinned[..colon] == actor;
        return actor == "maven"
            ? pinned is "basic" or "cascade" or "tri-beam" or "super-fire" or "circle-slam" or "collapse" or "memory" or "final-beams" or "teleport"
            : pinned is "ball" or "large-barrage" or "small-barrage" or "decel" or "ion" or "blast" or "beams" or "volatiles";
    }

    internal static string PinnedName(string pinned) => pinned.Contains(':') ? pinned[(pinned.IndexOf(':') + 1)..] : pinned;

    /// <summary>A cast whose clip only telegraphs: no contact hit at the clip's keyframe (the controller lands the hit
    /// on its own clock).</summary>
    void CastOnly(Player p, int effect) =>
        SwingWith(p, Attack(p, effect) with { NoContact = true, Damage = DamagePacket.Empty, Projectile = null }, effect);

    /// <summary>Play an explicit clip on the Maven's actor (0x1b2 AnimationUpdate). Needed where the skill's
    /// GrantedEffects.Animation is null or the client would not pick the ACT category on its own. Clip indexes are the
    /// actor's own (monster_contact_clips profile 1942 for TheMaven): 1 cannon_01, 2 cannon_super_01, 3 carpet_bomb_01,
    /// 6 detonate_01, 17 landed_teleport_01, 18 memory_channel_angry_01, 19 memory_channel_chill_01,
    /// 20 memory_chill_to_angry_01, 21 memory_finish_01, 22 memory_start_01, 24 spellcast_aoe_01,
    /// 25 spellcast_projectile_01, 29 teleport_01.</summary>
    async Task PlayMavenClip(ushort clip, float speed = 1f)
    {
        await All(InstanceProtocol.AnimationUpdate(id, 0, clip, speed));
    }

    /// <summary>Start an action and play its clip right after the 0x1ab went out (the action's own clip selection
    /// would otherwise override an AnimationUpdate sent before the order).</summary>
    void SwingClip(Player p, MonsterAttack attack, int effect, ushort clip) =>
        SwingWith(p, attack, effect, actionStarted: (_, _, _, generation) =>
            SendAfter(p, 0.01, async () =>
            {
                if (!boss.Dead && boss.ActionGeneration == generation) await PlayMavenClip(clip);
            }));

    void CastClip(Player p, int effect, ushort clip)
    {
        if (MavenDebug.Read().Trace) Console.WriteLine($"[Maven] skill={MavenEncounter.SkillLabel(effect)} effect={effect} clip={clip} t={AreaTime(p):0.000}");
        SwingClip(p, Attack(p, effect) with { NoContact = true, Damage = DamagePacket.Empty, Projectile = null }, effect, clip);
    }

    void ShootClip(Player p, int effect, ushort clip)
    {
        var debug = MavenDebug.Read();
        if (debug.Trace) Console.WriteLine($"[Maven] skill={MavenEncounter.SkillLabel(effect)} effect={effect} clip={clip} t={AreaTime(p):0.000}");
        var attack = Attack(p, effect);
        if (UberEncounter && effect == AtlasBosses.MavenSuperFireEffect && attack.Projectile is { } sun)
            attack = attack with { Projectile = sun with { Count = 5 } }; // Uber Sun: 4 additional projectiles.
        if (debug.PlayerGod) attack = attack with { NoPlayerDamage = true };
        SwingClip(p, attack, effect, clip);
    }

    async Task HitTraced(Player p, MonsterAttack attack, (int X, int Y) from)
    {
        if (MavenDebug.Read().Trace) Console.WriteLine($"[Maven] hit {SkillName(attack)} dmg={MavenEncounter.DamageTrace(attack.Damage)}");
        await Hit(p, attack, from);
    }

    /// <summary>The traced skill's name. The attack carries the actor's wire skill id (0x4000 + the effect's index in the
    /// variety's kit), not the GrantedEffects row, so the name comes from the actor's own skill list.</summary>
    string SkillName(MonsterAttack attack)
    {
        foreach (var (effect, id) in boss.SkillIds)
            if (id == attack.SkillId) return MavenEncounter.SkillLabel(effect);
        return $"skill-0x{attack.SkillId:x4}";
    }

    static int SectorOf((int X, int Y) pos, (int X, int Y) centre)
    {
        // Screen-space convention: +y down. Top = -y, Right = +x, Left = -x. Each sector spans 120°.
        double angle = Math.Atan2(pos.Y - centre.Y, pos.X - centre.X) * 180.0 / Math.PI;
        if (angle < -150) angle += 360;
        if (angle < -30) return 2;   // Top
        if (angle < 90) return 1;    // Right
        return 0;                    // Left
    }

    /// <summary>The arena rings spin counter-clockwise at OrbitAngularSpeed for the whole fight. The client
    /// integrates the ruleset 112 angle itself (FUN_141731710), so a state-1 snapshot every 0.5 s is enough to keep
    /// every viewer on the same angle (and to pick up players who joined late); the angle is derived from
    /// Sync.RingSpinStart so a resend never makes the rings jump.</summary>
    async Task TickRingSpin(Player player, double now, MavenEncounter.Sync s)
    {
        if (s.RingSpinStart <= 0)
        {
            s.RingSpinStart = now;
            MavenEncounter.Save(player);
        }
        if (s.RingFrozen || now < nextRingTick) return;
        nextRingTick = now + 0.5;
        var packet = MavenEncounter.RingSpin(MavenEncounter.RingAngle(s, now));
        foreach (var peer in Present())
            await Send(peer, packet, null);
    }

    /// <summary>Halts the outer platform ring for a Brain Blast. The frozen angle is snapped to the nearest half turn:
    /// the whole 6-piece ring is point-symmetric under a half turn (each platform object carries two opposite pieces),
    /// so the pose is visually identical while the two walled safe platforms stay at the fixed east/west wedges the
    /// open TriggerableBlockage hulls and MavenEncounter.OnPlatform use.</summary>
    async Task HaltRings(Player player, double now, MavenEncounter.Sync s)
    {
        if (s.RingFrozen) return;
        double live = s.RingBaseAngle + MavenEncounter.RingAngularSpeed * (now - s.RingSpinStart);
        s.RingBaseAngle = Math.Round(live / Math.PI) * Math.PI;
        s.RingFrozen = true;
        MavenEncounter.Save(player);
        var packet = MavenEncounter.RingHold((float)s.RingBaseAngle);
        foreach (var peer in Present())
            await Send(peer, packet, "0x02c9 MavenBossFightRules ring hold");
    }

    /// <summary>Resumes the ring from the angle it stopped at once the Brain Blast is over.</summary>
    async Task StartRings(Player player, double now, MavenEncounter.Sync s)
    {
        if (!s.RingFrozen) return;
        s.RingSpinStart = now;
        s.RingFrozen = false;
        MavenEncounter.Save(player);
        var packet = MavenEncounter.RingSpin((float)s.RingBaseAngle);
        foreach (var peer in Present())
            await Send(peer, packet, "0x02c9 MavenBossFightRules ring spin restart");
    }

    protected override async Task Ticks(Player player, double now)
    {
        var s = Sync(player);
        var centre = Stage(player);
        await TickRingSpin(player, now, s);
        // Final phase: (re)build the five spokes whenever their effect objects are missing — on entering the
        // final phase and after a module reload or effect teardown, where the persisted FinalBeamsOn flag alone
        // would otherwise deal invisible damage.
        if (s.Final && finalBeamsFx.Length != MavenEncounter.FinalBeamCount)
            await StartFinalBeams(player, centre);
        // The Brain Blast transition: the outer ring halts where it is and the two safe platforms open; both are
        // undone when ResolveBrainBlast lands. Idempotent, so every path that starts a blast (Intermission, the
        // debug phase switch or a debug skill request) lands in the same state.
        if (s.BlastRunning && !s.BlastHit && !s.RingFrozen)
        {
            await HaltRings(player, now, s);
            if (MavenArena.Of(player) is { } openArena) await openArena.SetOuterPlatforms(player, true);
        }

        // Dev-only test hook (MavenDebug): inert unless the process opted in with Game_MAVEN_DEBUG.
        var debug = MavenDebug.Read();
        if (debug.ForcePhase is null) appliedForcePhase = null;
        if (debug.ForceMavenBar is null) appliedMavenBar = null;
        if (debug.ForceNucleusBar is null) appliedNucleusBar = null;
        if (debug.ForceMavenBar is { } forcedMavenBar && forcedMavenBar != appliedMavenBar)
        {
            s.MavenBar = forcedMavenBar - 1;
            appliedMavenBar = forcedMavenBar;
            await RefreshFightBars(player);
        }
        if (debug.ForceNucleusBar is { } forcedNucleusBar && forcedNucleusBar != appliedNucleusBar)
        {
            s.NucleusBar = forcedNucleusBar - 1;
            appliedNucleusBar = forcedNucleusBar;
            uint brainId = FindBrain(player, out var forcedBrain);
            if (forcedBrain is not null)
            {
                uint pct = forcedNucleusBar switch { 1 => 100, 2 => 66, _ => 33 };
                forcedBrain.Life = (uint)Math.Max(1, (ulong)forcedBrain.MaxLife * pct / 100);
                await SendWorldRecord(player, brainId, InstanceProtocol.LifeUpdate(brainId, forcedBrain.Life), "[MavenBrain] forced bar");
            }
        }
        if (debug.ForcePhase is { } forcedPhase && forcedPhase != appliedForcePhase)
        {
            appliedForcePhase = forcedPhase;
            switch (forcedPhase)
            {
                case "maven":
                    s.BlastRunning = s.BlastHit = false;
                    s.NucleusActive = s.NucleusDone = false;
                    await StartRings(player, now, s);
                    if (MavenArena.Of(player) is { } mavenArena)
                    {
                        await mavenArena.SetOuterPlatforms(player, false);
                        await mavenArena.SetForcefieldVisual(player, true);
                    }
                    if (Phases is { Active: true }) EndIntermission();
                    boss.DamageImmune = false;
                    boss.Life = boss.MaxLife;
                    await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, boss.Life), "[Maven] forced Maven phase");
                    await RefreshFightBars(player);
                    break;
                case "nucleus":
                    s.BlastRunning = false; s.BlastHit = true;
                    s.NucleusActive = true; s.NucleusDone = false;
                    s.NucleusBar = Math.Clamp(s.NucleusBar, 0, 2);
                    await StartRings(player, now, s);
                    if (MavenArena.Of(player) is { } nucleusArena)
                    {
                        await nucleusArena.SetOuterPlatforms(player, false);
                        await nucleusArena.SetForcefieldVisual(player, false);
                    }
                    if (Phases is { Active: true }) EndIntermission();
                    boss.DamageImmune = true;
                    uint nucleusId = FindBrain(player, out var nucleus);
                    if (nucleus is not null)
                    {
                        CampaignBossHelpers.SetInvulnerable(player, nucleusId, nucleus, false, AtlasBosses.MavenStasisBuffRow);
                        nucleus.EntranceGrace = false;
                        nucleus.StageRunning = false;
                        uint pct = s.NucleusBar switch { 0 => 100, 1 => 66, _ => 33 };
                        nucleus.Life = Math.Min(nucleus.Life, (uint)Math.Max(1, (ulong)nucleus.MaxLife * pct / 100));
                        await SendWorldRecord(player, nucleusId, InstanceProtocol.LifeUpdate(nucleusId, nucleus.Life), "[MavenBrain] forced nucleus phase");
                    }
                    break;
                case "blast":
                    s.NucleusActive = false; s.NucleusDone = false;
                    s.BlastRunning = true; s.BlastHit = false;
                    s.BlastStart = now;
                    s.BlastAt = now + MavenEncounter.BlastLeadSeconds + MavenEncounter.BlastSeconds;
                    if (Phases is { Active: false })
                    {
                        boss.Life = Math.Min(boss.Life, (uint)Math.Max(1, (ulong)boss.MaxLife * (uint)Math.Max(1, Phases.NextPercent) / 100));
                        Phases.Begin(boss.Life, boss.MaxLife);
                    }
                    boss.DamageImmune = true;
                    await FlashSafePlatforms(player, s);
                    break;
                case "final":
                    s.BlastRunning = false; s.BlastHit = true;
                    s.NucleusActive = false; s.NucleusDone = false;
                    s.Final = true; s.MavenBar = 3;
                    await StartRings(player, now, s);
                    if (MavenArena.Of(player) is { } finalArena)
                    {
                        await finalArena.SetOuterPlatforms(player, false);
                        await finalArena.SetForcefieldVisual(player, false);
                    }
                    if (Phases is { Active: true }) EndIntermission();
                    boss.DamageImmune = false;
                    boss.Life = boss.MaxLife;
                    FindBrain(player, out var finalBrain);
                    if (finalBrain is not null) await CampaignBossHelpers.RetireMonsters(player, [finalBrain.ObjectId]);
                    await RefreshFightBars(player);
                    s.FinalBeamsStart = now;
                    await StartFinalBeams(player, centre);
                    break;
            }
        }
        if (Watchers().Length > 0 && MavenDebug.Consume("maven") is { } request)
        {
            testRequestAt = now;
            await RunTestSkill(player, now, centre, s, request);
            MavenDebug.Acknowledge(request);
        }
        if (debug.AutoPhase && now >= nextAutoPhase && !s.BlastRunning && !s.NucleusActive && !boss.Dead && boss.LifePhases is { Active: false })
        {
            nextAutoPhase = now + 4.0;
            uint floor = (uint)Math.Max(1, (ulong)boss.MaxLife * 1 / 100);
            if (boss.Life > floor)
            {
                boss.Life = floor;
                await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, boss.Life), "[Maven] autophase: bar to 1%");
            }
        }

        // The Brain Blast resolves here, not only in the intermission: a debug request (or the phase gate) can start it
        // while the Maven is not in an intermission, and the blast's own clock must still land.
        if (s.BlastRunning && !s.BlastHit && s.BlastAt > 0 && now >= s.BlastAt)
        {
            await ResolveBrainBlast(player, now, centre, s);
            return;
        }

        // Delayed detonations (Circle Slam, Tri-Beam follow-ups).
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            if (!string.IsNullOrEmpty(hit.ImpactArt))
                await Effect(player, hit.Where, hit.ImpactArt, 1.5, 1.3f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await HitTraced(peer, hit.Attack, hit.Where);
        }
        await TickBeams(player, now);

        // Memory Game state machine (runs whether or not the rotation is busy).
        if (mem != Memory.None)
            await TickMemory(player, now, centre);

        // The Memory Game explosion leaves its tri-element Maven's Game DoT on everyone briefly.
        if (memoryBurnUntil > 0)
        {
            if (now >= memoryBurnUntil)
            {
                memoryBurnUntil = 0;
                memoryBurnExposure.Clear();
            }
            else if (now >= nextMemoryBurnTick)
            {
                nextMemoryBurnTick = now + 0.5;
                var burnDot = MemoryGameDot(memoryBurnHigher);
                foreach (var peer in Watchers())
                {
                    if (peer.PlayerLife == 0) continue;
                    if (!memoryBurnExposure.TryGetValue(peer, out var exposure)) memoryBurnExposure[peer] = exposure = new();
                    await DamageOverTime(peer, exposure, burnDot, now, _ => true);
                    var st = AtlasBosses.EffectsOf(peer);
                    st.MavenGameUntil = Math.Max(st.MavenGameUntil, memoryBurnUntil);
                    await RefreshPlayerStats(peer);
                }
            }
        }

        // Cap the wells (Final/Uber wells never expire on their own): evict the oldest well and its effect.
        while (s.Wells.Count > MavenEncounter.WellMaxCount)
        {
            var oldest = s.Wells[0];
            // Dequeue before the await: Intermission/OnCleanup can clear s.Wells while RemoveEffect yields.
            s.Wells.RemoveAt(0);
            MavenEncounter.Save(player);
            await RemoveEffect(oldest.FxId);
        }
        // Gravity Wells belong to this controller for both damage and art. A well scheduled by the Nucleus arrives
        // with FxId == 0 (and a restored well after a reload too): create its effect here, with a lifetime that
        // outlives the fight so the visual never expires while the damage stays (AtlasBossFight.Expire owns the
        // effects, so the well's own removal below/cleanup is the only place that retires both).
        foreach (var well in s.Wells.Where(w => w.FxId == 0).ToArray())
        {
            well.FxId = await Effect(player, (well.X, well.Y), VoidZoneArt, 3600, 1.3f);
            MavenEncounter.Save(player);
        }
        // Expire Gravity Wells independently (20 s is a development lifetime; wiki only specifies phase cleanup).
        // Wiki: ordinary wells survive into the final Maven phase; Uber wells persist through every phase. The
        // per-well 20 s deadline remains a development bound only during ordinary pre-final phases.
        foreach (var well in s.Wells.Where(w => !s.Final && !s.Uber && !UberEncounter && now >= w.Until).ToArray())
        {
            await RemoveEffect(well.FxId);
            s.Wells.Remove(well);
            MavenEncounter.Save(player);
        }

        // Gravity Wells: cold DOT (dev value ~1/2 of the 2527-3791 cold explosion per second) plus the 50% action
        // speed slow in AtlasBosses.PlayerStats.
        if (!MavenDebug.Read().PlayerGod && s.Wells.Count > 0 && now >= nextWellTick)
        {
            nextWellTick = now + 0.5;
            var wellDot = DamagePacket.Of(DamageType.Cold, new DamageRange(1053, 1580));
            foreach (var peer in Watchers())
            {
                if (!InsideWell(s, peer.Walk.Position(now))) continue;
                if (!wellExposure.TryGetValue(peer, out var exposure)) wellExposure[peer] = exposure = new();
                await DamageOverTime(peer, exposure, wellDot, now, at => InsideWell(s, at));
                var st = AtlasBosses.EffectsOf(peer);
                st.GravityWellUntil = Math.Max(st.GravityWellUntil, now + 1.5);
                await RefreshPlayerStats(peer);
            }
        }

        // Debuff expiry refresh (Punishment -10% max res / no recovery; Maven's Game slow; Gravity Well slow).
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            bool changed = false;
            if (st.MavenNoRegenActive && now >= st.MavenNoRegenUntil)
            {
                st.MavenNoRegenActive = false;
                st.MavenNoRegenUntil = 0;
                peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenPunishmentRow);
                peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenCutterBeamRow);
                changed = true;
            }
            if (st.MavenGameUntil > 0 && now >= st.MavenGameUntil)
            {
                st.MavenGameUntil = 0;
                peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenMemoryGameDegenRow);
                changed = true;
            }
            if (st.GravityWellUntil > 0 && now >= st.GravityWellUntil)
            {
                st.GravityWellUntil = 0;
                changed = true;
            }
            if (changed) await RefreshPlayerStats(peer);
        }

        // Turn the five spokes counter-clockwise at the one-line beams' angular speed and slide each spoke's gap:
        // inner beam stretched from the centre to the gap's near edge, outer beam moved to the gap's far edge and
        // stretched to the rim (same 0.1 s packet cadence).
        if (s.Final && s.FinalBeamsOn && finalBeamsFx.Length == MavenEncounter.FinalBeamCount
            && finalOuterBeamsFx.Length == MavenEncounter.FinalBeamCount)
        {
            double forFx = now - s.FinalBeamsStart;
            for (int i = 0; i < finalBeamsFx.Length; i++)
            {
                double angle = FinalBeamAngle(forFx, i);
                double gap = FinalGapCentre(forFx, i);
                double innerR = Math.Clamp(gap - MavenEncounter.FinalGapHalfWidth, 2.0, MavenEncounter.ArenaRadius);
                double outerR = Math.Clamp(gap + MavenEncounter.FinalGapHalfWidth, 2.0, MavenEncounter.ArenaRadius);
                float rot = (float)(angle + Math.PI / 2);
                await All(MavenEncounter.EffectRotation(finalBeamsFx[i], rot));
                await All(MavenEncounter.EffectShape(finalBeamsFx[i], 1f, 1f,
                    (float)(innerR / MavenEncounter.FinalBeamLengthCells)));
                var outerCell = (centre.Item1 + (int)Math.Round(Math.Cos(angle) * outerR),
                    centre.Item2 + (int)Math.Round(Math.Sin(angle) * outerR));
                await All(MavenEncounter.EffectRotation(finalOuterBeamsFx[i], rot));
                await All(MavenEncounter.EffectShape(finalOuterBeamsFx[i], 1f, 1f,
                    (float)((MavenEncounter.ArenaRadius - outerR) / MavenEncounter.FinalBeamLengthCells)));
                // Instant position update: a 0x1ba move order made the outer segment wander across the arena.
                await All(InstanceProtocol.Teleport(finalOuterBeamsFx[i], outerCell.Item1, outerCell.Item2,
                    worldZ: InstanceProtocol.FollowTerrainZ));
            }
        }

        // Final phase: five rotating Brain Beams with moving safe gaps (off during the Memory Game).
        if (s.Final && s.FinalBeamsOn && now >= nextFinalBeamTick)
        {
            // Reference card (the final "Brain Beam 2" columns): 30 hits/s; level 84 each hit is 13-19 physical plus
            // 207-310 of fire, cold and lightning with 5% elemental penetration; level 85 about +7% and 20%
            // penetration; cannot ignite, shock or freeze; cannot be blocked, suppressed or evaded; each hit applies
            // Maven's Punishment (-10% maximum elemental resistances, no life/energy-shield recovery, 10 s).
            nextFinalBeamTick = now + 1.0 / 30.0;
            double t = now - s.FinalBeamsStart;
            bool beamHigher = sync?.Uber == true || boss.Level >= 85;
            var beamHit = FinalBeamDamage(beamHigher);
            var attack = new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.BrainChargeBeamEffect), 1.0, 45, beamHit)
            {
                Spell = true, Scripted = true, NoContact = true, CannotBeBlockedDodgedOrSuppressed = true,
                CannotBeEvaded = true, Ailments = NeverAilments,
                ElementalPenetrationPct = beamHigher ? 20 : 5,
            };
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                if (!InFinalBeam(pos, centre, t)) continue;
                var st = AtlasBosses.EffectsOf(peer);
                bool refresh = !st.MavenNoRegenActive || st.MavenNoRegenUntil < now + 9.0;
                st.MavenNoRegenActive = true;
                st.MavenNoRegenUntil = now + 10.0;
                if (refresh)
                {
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenPunishmentRow, id, U68: Buff.Seconds(10)));
                    await RefreshPlayerStats(peer);
                }
                await HitTraced(peer, attack, centre);
            }
        }
    }

    static readonly PlayerElementalAilments.HitSettings NeverAilments = IncomingAilmentSettings(_ => 0);


    static bool InsideWell(MavenEncounter.Sync s, (int X, int Y) at) =>
        s.Wells.Any(w => MavenEncounter.Dist(at, (w.X, w.Y)) <= w.Radius);

    /// <summary>Screen-math angle of final beam i at t seconds into the final phase: 72 degrees apart, turning
    /// counter-clockwise at FinalBeamSpeed (negative angle growth).</summary>
    static double FinalBeamAngle(double t, int i) =>
        -t * MavenEncounter.FinalBeamSpeed + i * Math.Tau / MavenEncounter.FinalBeamCount;

    /// <summary>Radius of beam i's safe gap at t: a uniform (linear) sweep from FinalGapMinRadius to FinalGapMaxRadius
    /// and back, bouncing at both ends; each beam starts at its own fixed phase (i/5 of the cycle).</summary>
    static double FinalGapCentre(double t, int i)
    {
        double length = MavenEncounter.FinalGapMaxRadius - MavenEncounter.FinalGapMinRadius;
        double period = 2 * length / MavenEncounter.FinalGapSpeed;
        double phase = i * period / MavenEncounter.FinalBeamCount;
        double s = (((t + phase) % period) + period) % period * MavenEncounter.FinalGapSpeed;
        if (s > length) s = 2 * length - s;
        return MavenEncounter.FinalGapMinRadius + s;
    }

    /// <summary>Five rotating beams: beam i sits at i*72° and turns counter-clockwise with the one-line beams' speed.
    /// Each beam has one safe radial gap sweeping uniformly up and down it (fixed phase per beam).</summary>
    static bool InFinalBeam((int X, int Y) pos, (int X, int Y) centre, double t)
    {
        double dx = pos.X - centre.X, dy = pos.Y - centre.Y;
        double r = Math.Sqrt(dx * dx + dy * dy);
        if (r < 4 || r > MavenEncounter.ArenaRadius + 4) return false;
        double angle = Math.Atan2(dy, dx);
        for (int i = 0; i < MavenEncounter.FinalBeamCount; i++)
        {
            double diff = angle - FinalBeamAngle(t, i);
            if (Math.Cos(diff) <= 0) continue;
            double perp = Math.Abs(r * Math.Sin(diff));
            if (perp > MavenEncounter.FinalBeamHalfWidth) continue;
            double gapCentre = FinalGapCentre(t, i);
            if (Math.Abs(r - gapCentre) <= MavenEncounter.FinalGapHalfWidth) return false;
            return true;
        }
        return false;
    }

    protected override async Task Act(Player player, double now)
    {
        var s = Sync(player);
        var centre = Stage(player);
        MavenEncounter.EnsurePlatforms(player, s, centre);
        var debug = MavenDebug.Read();
        if (testRequestAt == now) return;
        if (debug.PinnedSkill is { } pinned && IsPinned(pinned, "maven"))
        {
            await RunTestSkill(player, now, centre, s, new MavenDebug.SkillRequest { Actor = "maven", Skill = PinnedName(pinned) });
            return;
        }
        if (debug.PauseRotation) return;
        if (mem != Memory.None) return;

        // A new frost volley fired by the orbiting Nucleus has landed while orbs remain: cast "Mine!" first.
        if (s.AwakenRequested)
        {
            await AwakenVolatiles(player, now, s);
            busyUntil = Math.Max(busyUntil, now + 1.0);
            return;
        }

        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        // The simulation runner may not be the nearest co-op watcher; direct casts use the selected watcher below.
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        // Memory Game (phases 2, 3 and the final phase; 60 s cooldown).
        if (s.MavenBar >= 1 && now >= nextMemory)
        {
            await StartMemoryGame(player, now, centre, s);
            return;
        }

        // Tri-Beam Claws: "Stand still!" — two sets of three ground lasers sweeping in opposite directions.
        if (now >= nextTriBeam)
        {
            nextTriBeam = now + 12;
            if (SunFx != 0) { await RemoveEffect(SunFx); SunFx = 0; }
            BeginTriBeam(target);
            await Announce("Stand still!");
            return;
        }

        // Cascade of Pain: five sequential piercing cold projectiles from the cannon cast (clip cannon_01).
        if (now >= nextCascade)
        {
            nextCascade = now + 9;
            await CascadeCast(target);
            await Announce("A cascade of pain!");
            return;
        }

        // Super Fire Projectile ("Take this!"), phases 2+.
        if (s.MavenBar >= 1 && now >= nextSuperFire)
        {
            nextSuperFire = now + 16;
            ShootClip(target, AtlasBosses.MavenSuperFireEffect, 2);
            SunFx = await Effect(player, pos, Art + "sun/sun.ao", 3.0, 1.4f);
            await Announce("Take this!");
            // Hold the next skill ~1.2 s past the 3 s clip: the sun / impact visuals otherwise still show when
            // Tri-Beam Claws starts right on the busy expiry and looked like an extra fireball in the beams.
            busyUntil = Math.Max(busyUntil, now + 4.4);
            return;
        }

        // Circle Slam ("画圈为牢"): a cylindrical purple cage opens on the target and explodes once 3 s later.
        // Reference card: 84 = 297-446 physical plus 4854-7281 fire, cold and lightning each with 5% elemental
        // penetration; 85 = 634-951 physical plus 10352-15527 of each element with 20% penetration; 100% ignite,
        // shock and freeze; cannot be blocked, suppressed or evaded.
        if (s.MavenBar >= 1 && now >= nextCircleSlam && distance <= 95)
        {
            nextCircleSlam = now + 7;
            CastClip(target, AtlasBosses.MavenCircleSlamCastEffect, 24);
            await Announce("Do what I say!");
            bool slamHigher = sync?.Uber == true || boss.Level >= 85;
            var attack = CircleSlamAttack(slamHigher);
            var hitAt = player.Layout.Near(playerAt);
            await Effect(player, hitAt, CircleCageArt, 3.0, 1.2f);
            pending.Add((now + CircleSlamBoomSeconds, hitAt, 12, attack, ""));
            return;
        }

        // Teleport around the arena when the player is far; in the final phase she stays on the outer ring and does
        // not camp the centre outside her Memory Game.
        if (now >= nextTeleport && (distance > 28 || (s.Final && distance < 14)))
        {
            nextTeleport = now + 6;
            double a = AreaRng(player).NextDouble() * Math.Tau;
            double r = s.Final ? 44 + AreaRng(player).NextDouble() * 24 : 18 + AreaRng(player).NextDouble() * 18;
            var to = player.Layout.Near((centre.X + (int)(Math.Cos(a) * r), centre.Y + (int)(Math.Sin(a) * r)));
            await PlayMavenClip(29);
            await Teleport(player, to, now);
            await PlayMavenClip(17);
            return;
        }

        // Default autoattack: one lightning projectile (MavenProjectile).
        if (now >= nextBasic)
        {
            nextBasic = now + 1.8;
            ShootClip(target, AtlasBosses.MavenProjectileEffect, 25);
        }
    }

    uint SunFx;

    async Task CascadeCast(Player player)
    {
        // MavenEASCannon (11740, Animation 34 → cannon_01, 3.5 s, contact 999 ms) is the visible cast; the five cold
        // balls are the MavenCannonColdProjectile hits launched from it (BossMoves Barrages "MavenEASCannon").
        var attack = Attack(player, AtlasBosses.MavenCannonCastEffect) with
        {
            Seconds = 3.5,
            Damage = AtlasBosses.MavenBaseDamage(AtlasBosses.MavenColdCannonEffect),
            Projectile = AtlasBosses.MavenColdShot with { AnimationKey = "SpellAreaOfEffectLightning" },
            ReleaseEffect = AtlasBosses.MavenCannonCastEffect,
            Effect = AtlasBosses.MavenCannonCastEffect,
            NoContact = false,
        };
        var debug = MavenDebug.Read();
        if (debug.Trace) Console.WriteLine($"[Maven] skill=cascade effect={AtlasBosses.MavenCannonCastEffect} clip=1 t={AreaTime(player):0.000}");
        attack = attack with
        {
            NoPlayerDamage = debug.PlayerGod,
            // The verified Uber rule adds two sequential Cascade projectiles (5 → 7); keep the normal shared profile
            // for ordinary Maven fights and vary only this cast's barrage count.
            BarrageCountOverride = UberEncounter ? 7 : null,
        };
        SwingClip(player, attack, AtlasBosses.MavenCannonCastEffect, 1);
    }

    async Task RunTestSkill(Player player, double now, (int X, int Y) centre, MavenEncounter.Sync s, MavenDebug.SkillRequest request)
    {
        string skill = MavenDebug.Normalize(request.Skill) ?? "";
        Console.WriteLine($"[MavenDebug] request {request.Id}: maven/{skill}");
        switch (skill)
        {
            case "basic":
                ShootClip(player, AtlasBosses.MavenProjectileEffect, 25);
                break;
            case "cascade":
                await CascadeCast(player);
                break;
            case "tri-beam":
                if (SunFx != 0) { await RemoveEffect(SunFx); SunFx = 0; }
                BeginTriBeam(Watchers().MinBy(p => Distance(boss.Walk.Position(now), p.Walk.Position(now))) ?? player);
                await Announce("Stand still!");
                break;
            case "super-fire": case "sun":
                ShootClip(player, AtlasBosses.MavenSuperFireEffect, 2);
                SunFx = await Effect(player, boss.Walk.Position(now), Art + "sun/sun.ao", 3.0, 1.4f);
                busyUntil = Math.Max(busyUntil, now + 4.4);
                break;
            case "circle-slam": case "slam":
                CastClip(player, AtlasBosses.MavenCircleSlamCastEffect, 24);
                var slam = CircleSlamAttack(sync?.Uber == true || boss.Level >= 85);
                var slamTarget = Watchers().FirstOrDefault();
                var hitAt = player.Layout.Near(slamTarget is null ? centre : slamTarget.Walk.Position(now));
                await Effect(player, hitAt, CircleCageArt, 3.0, 1.2f);
                pending.Add((now + CircleSlamBoomSeconds, hitAt, 12, slam, ""));
                break;
            case "collapse": case "collapse-volatiles":
                CastClip(player, AtlasBosses.MavenCollapseVolatilesEffect, 6);
                await Announce("Mine!");
                break;
            case "memory": case "memory-game":
                if (mem == Memory.None) await StartMemoryGame(player, now, centre, s);
                break;
            case "final-beams":
                s.Final = true;
                s.FinalBeamsStart = now;
                await StartFinalBeams(player, centre);
                break;
            case "teleport":
                await PlayMavenClip(29);
                var to = player.Layout.Near((centre.X + 30, centre.Y));
                await Teleport(player, to, now);
                await PlayMavenClip(17);
                break;
            default:
                await Announce($"MavenDebug: unknown maven skill '{skill}'.");
                Console.WriteLine($"[MavenDebug] unknown maven skill '{skill}'");
                break;
        }
    }

    async Task StartFinalBeams(Player player, (int X, int Y) centre)
    {
        var s = Sync(player);
        // Replace any existing spokes (a repeated debug request or a reload) instead of stacking a second set.
        if (finalOrbFx != 0) { await RemoveEffect(finalOrbFx); finalOrbFx = 0; }
        foreach (uint oldFx in finalBeamsFx) await RemoveEffect(oldFx);
        finalBeamsFx = [];
        foreach (uint oldFx in finalOuterBeamsFx) await RemoveEffect(oldFx);
        finalOuterBeamsFx = [];
        if (finalRingFx != 0) { await RemoveEffect(finalRingFx); finalRingFx = 0; }
        s.FinalBeamsOn = true;
        s.FinalBeamsStart = AreaTime(player);
        MavenEncounter.Save(player);
        finalOrbFx = await Effect(player, centre, RotatingOrbArt, 600, 1.4f);
        finalRingFx = await Effect(player, centre, RotatingRingArt, 600, 1.8f);
        // Each spoke is two orb_beams.ao instances (the AO is a single root-to-82.8-cell beam whose start and end
        // carry the bright blue orb glow): an inner one from the centre to the moving gap and an outer one from the
        // gap's far side to the rim. The y-stretch shortens each to its segment, the outer one is moved along the
        // arm each tick, and both rotate with the 0x2bc rotation packet.
        finalBeamsFx = new uint[MavenEncounter.FinalBeamCount];
        finalOuterBeamsFx = new uint[MavenEncounter.FinalBeamCount];
        for (int i = 0; i < finalBeamsFx.Length; i++)
        {
            double angle = FinalBeamAngle(0, i);
            double gap = FinalGapCentre(0, i);
            double innerR = Math.Clamp(gap - MavenEncounter.FinalGapHalfWidth, 2.0, MavenEncounter.ArenaRadius);
            double outerR = Math.Clamp(gap + MavenEncounter.FinalGapHalfWidth, 2.0, MavenEncounter.ArenaRadius);
            float rot = (float)(angle + Math.PI / 2);
            finalBeamsFx[i] = await Effect(player, centre, RotatingBeamsArt, 600, 1f, rot);
            await All(InstanceProtocol.AnimationUpdate(finalBeamsFx[i], 0, 1, 1)); // loop clip (glow orbs at ends)
            var outerCell = (centre.X + (int)Math.Round(Math.Cos(angle) * outerR),
                centre.Y + (int)Math.Round(Math.Sin(angle) * outerR));
            finalOuterBeamsFx[i] = await Effect(player, outerCell, RotatingBeamsArt, 600, 1f, rot);
            await All(InstanceProtocol.AnimationUpdate(finalOuterBeamsFx[i], 0, 1, 1));
            await All(MavenEncounter.EffectShape(finalBeamsFx[i], 1f, 1f,
                (float)(innerR / MavenEncounter.FinalBeamLengthCells)));
            await All(MavenEncounter.EffectShape(finalOuterBeamsFx[i], 1f, 1f,
                (float)((MavenEncounter.ArenaRadius - outerR) / MavenEncounter.FinalBeamLengthCells)));
        }
        nextFinalBeamTick = 0;
    }

    bool MemoryGameHigherLevel => UberEncounter || boss.Level >= 85;

    // Level 84 / 85 figures from the reference damage card: the pink circle deals 18,846/s tri-element mixed DoT
    // (6,282 per element; about 7% more at 85), and the full-circle explosion is 1,447-2,171 physical plus
    // 23,641-35,462 of each element (about 7% more at 85). DoTs cannot be penetrated.
    static DamagePacket MemoryGameDot(bool higher)
    {
        int per = (int)Math.Round(18846 / 3.0 * (higher ? 1.07 : 1.0));
        return DamagePacket.Of(DamageType.Fire, new DamageRange(per, per))
            .Add(DamageType.Cold, new DamageRange(per, per))
            .Add(DamageType.Lightning, new DamageRange(per, per));
    }

    /// <summary>Final-phase rotating beam column card: 13-19 physical plus 207-310 of fire, cold and lightning per
    /// hit (30 hits/s); level 85 about +7%.</summary>
    static DamagePacket FinalBeamDamage(bool higher)
    {
        double scale = higher ? 1.07 : 1.0;
        DamageRange R(int min, int max) => new((int)Math.Round(min * scale), (int)Math.Round(max * scale));
        return DamagePacket.Of(DamageType.Physical, R(13, 19))
            .Add(DamageType.Fire, R(207, 310))
            .Add(DamageType.Cold, R(207, 310))
            .Add(DamageType.Lightning, R(207, 310));
    }

    static DamagePacket MemoryGameExplosion(bool higher)
    {
        double scale = higher ? 1.07 : 1.0;
        DamageRange R(int min, int max) => new((int)Math.Round(min * scale), (int)Math.Round(max * scale));
        return DamagePacket.Of(DamageType.Physical, R(1447, 2171))
            .Add(DamageType.Fire, R(23641, 35462))
            .Add(DamageType.Cold, R(23641, 35462))
            .Add(DamageType.Lightning, R(23641, 35462));
    }

    // ---- Memory Game -------------------------------------------------------------------------------------------

    /// <summary>The reveal_platform.ao effect object's clips (read from the client's AO,
    /// `.../maven/memory_game/arena_platform/reveal_platform.ao`, its ParticleEffects section, in order):
    /// AO order is appear, flash, flash_fail, flash_start, flash_success. The client's AnimationUpdate indices are
    /// 1-based, not 0-based: index 1 = appear, 2 = flash (pink/purple flash.epk), 3 = flash_fail (red),
    /// 4 = flash_start (unused warm flare), 5 = flash_success (green). The earlier 0-based constants were off by one
    /// and explain every live symptom: Showing sent `appear`, success sent `flash_start`, and red only appeared when
    /// index 3 was used. Do not shift these back. `disappear` is only a client event, not a clip of this object.</summary>
    const ushort MemoryClipAppear = 1, MemoryClipFlash = 2, MemoryClipFail = 3, MemoryClipSuccess = 5;
    /// <summary>Clip 4 `flash_start` plays flash_start.pet (sparks + fire_flare, warm golden) — used to mark the two
    /// outer safe platforms during the ~2 s lead-in before the Brain Blast channel.</summary>
    const ushort MemoryClipFlashStart = 4;
    /// <summary>wideexplosion.ao has one ParticleEffects animation, `once`; 1-based client index 1. Its boom
    /// particles and screen shake fire at t=4.0 s, which is also the EffectDrivenEvent impact time.</summary>
    const ushort ArenaExplosionClipOnce = 1;
    /// <summary>dmg_circle.ao's ParticleEffects clips are explode, loop; client indices are 1-based: 1 = explode,
    /// 2 = loop. The ring itself is authored with a forward socket 900 units (90 cells) from the centre, so
    /// scale == current radius / arena radius.</summary>
    const ushort MemoryDmgCircleClipExplode = 1, MemoryDmgCircleClipLoop = 2;

    /// <summary>The three floor sectors' reveal objects, so the flash of one sector can be re-coloured later.</summary>
    readonly Dictionary<int, uint> memSectorFx = [];

    async Task AnimateEffect(Player player, uint id, ushort clip)
    {
        foreach (var peer in Watchers())
            await Send(peer, InstanceProtocol.AnimationUpdate(id, 0, clip, 1), $"0x1b2 effect {id:x} clip {clip}");
    }

    /// <summary>0x2bc Positioned component 0 update (reader 0x141e33c50): mask 0x20 reads three LE floats and writes
    /// uniform scale, stretch X and stretch Y. This grows the one persistent dmg_circle instead of spawning objects.</summary>
    static byte[] EffectScale(uint id, float scale) =>
        InstanceEntities.ComponentUpdate(id, 0,
            new BlobWriter().U16(0x20).F32(scale).F32(1).F32(1).ToArray());

    // The three sectors are 120-degree wedges centred at the arena middle: Left (150 deg), Right (30 deg), Top (-90 deg).
    // EffectObject.Rotation uses the native Positioned convention (0 faces north/-Y, +pi/2 faces east/+X), i.e.
    // screen math angle (atan2(y, x), +Y down) + pi/2.
    static float MemorySectorRotation(int sector) =>
        (sector switch { 2 => -90f, 1 => 30f, _ => 150f }) * MathF.PI / 180f + MathF.PI / 2f;

    async Task<uint> CreateMemorySector(Player player, (int X, int Y) centre, int sector)
    {
        uint fx = await Effect(player, centre, MemoryRevealArt, 900, 1.8f, MemorySectorRotation(sector));
        memSectorFx[sector] = fx;
        await AnimateEffect(player, fx, MemoryClipAppear);
        return fx;
    }

    async Task StartMemoryGame(Player player, double now, (int X, int Y) centre, MavenEncounter.Sync s)
    {
        mem = Memory.Showing;
        showIndex = 0;
        memProgress.Clear(); memLastSector.Clear(); memLastStepAt.Clear(); memSolved.Clear(); memDetonated.Clear();
        memoryBurnUntil = 0; memoryBurnExposure.Clear();
        nextMemory = now + 60;
        // MavenBar 1/2/3 are Maven phases P3/P5/P7: rows 11736/11737/11738 carry
        // upheaval_number_of_spikes = 3/5/6 respectively (client table + wiki-summary.md §Memory Game).
        int length = s.MavenBar switch { 1 => 3, 2 => 5, 3 => 6, _ => 3 };
        sequence = new int[length];
        int prev = -1;
        for (int i = 0; i < length; i++)
        {
            // Native MavenMemoryGame sequence generation: first value is 0..2; later values are 0..1, then
            // incremented when they repeat the previous value (FUN_141bc1820 in the 3.29.3c client).
            int pick = i == 0 ? AreaRng(player).Next(3) : AreaRng(player).Next(2);
            if (i > 0 && pick == prev) pick++;
            sequence[i] = prev = pick;
        }
        memNextFlashAt = now + 2.4;
        memChargeSeconds = s.Uber ? MavenEncounter.MemoryChargeSeconds * 0.5 : MavenEncounter.MemoryChargeSeconds; // dev value: Uber memory accelerates.
        memNextCircleFxAt = 0;
        // The AO is authored as a large 3D sphere; keeping a 40-second instance at scale 0.2 wrapped the whole
        // arena in a bubble in the live client. Use only short, small rings below so the telegraph does not obscure
        // Maven/Nucleus or the three floor sectors.
        memRingFx = 0;
        memCircleFx = 0;
        await Teleport(player, centre, now);
        await PlayMavenClip(17);
        await PlayMavenClip(22); // memory_start_01 (7.5 s)
        boss.DamageImmune = true;
        // The final-phase beams are permanent: they keep rotating and hitting through every Maven skill,
        // including the Memory Game.
        await Announce("Death will not be an escape.");
        foreach (var fx in memSectorFx.Values) await RemoveEffect(fx);
        memSectorFx.Clear();
        for (int sector = 0; sector < 3; sector++)
            await CreateMemorySector(player, centre, sector);
        busyUntil = now + 2.0;
    }

    async Task TickMemory(Player player, double now, (int X, int Y) centre)
    {
        if (mem == Memory.Failing)
        {
            if (now < memFailAt) return;
            await ResolveMemoryFailure(player, now, memFailCentre);
            return;
        }
        if (mem == Memory.Showing)
        {
            if (now < memNextFlashAt) return;
            if (showIndex < sequence.Length)
            {
                int sector = sequence[showIndex++];
                // One pink flash per sequence item: `flash` carries flash.epk (pink/purple line + wisp). Do not
                // precede it with `flash_start`, whose fire-flare pack lingers 2 s and produced a second flash
                // overlapping the answer phase.
                if (!memSectorFx.TryGetValue(sector, out var fx) || fx == 0)
                    fx = await CreateMemorySector(player, centre, sector);
                await AnimateEffect(player, fx, MemoryClipFlash);
                memNextFlashAt = now + 1.0;
                return;
            }
            // Keep the answer clips gated behind Maven's take-off: wait for the last pink pack to fade and let
            // memory_chill_to_angry_01 play before the stepping judgement starts.
            mem = Memory.Launching;
            memNextFlashAt = now + 1.5;
            await PlayMavenClip(20); // memory_chill_to_angry_01
            return;
        }

        if (mem == Memory.Launching)
        {
            if (now < memNextFlashAt) return;
            mem = Memory.Solving;
            memChargeStart = now;
            memChargeProgress = 0;
            memChargeSpeed = 1;
            memChargeLastAt = now;
            memNextCircleFxAt = 0;
            memNextDamageTick = 0;
            memAngryPlayed = false;
            // Start neutral: wherever the player happened to stand when Solving begins is the baseline, not a
            // step. Any later sector transition is judged, including a wrong first step, which must flash red.
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                memLastSector[peer.Id] = Distance(pos, centre) < 4 ? -1 : SectorOf(pos, centre);
                memLastStepAt[peer.Id] = now;
            }
            await Announce("Scurry, scurry!");
            return;
        }

        // Solving: the blast circle expands from the centre; repeat the sequence before it fills the arena.
        // Correct steps slow the expansion (x0.8 each) and pull it back 8%; wrong steps multiply its speed by 2.5
        // (cap x6), so the player must fix the order quickly instead of farming green/red sectors. Anyone standing
        // inside the pink circle takes the Maven's Game tri-element DoT (18,846/s, no penetration) plus the slow.
        double dt = Math.Max(0, now - memChargeLastAt);
        memChargeLastAt = now;
        memChargeProgress = Math.Clamp(memChargeProgress + dt / Math.Max(4.0, memChargeSeconds) * memChargeSpeed, 0, 1);
        double progress = memChargeProgress;
        double radius = MavenEncounter.ArenaRadius * progress;
        if (!memAngryPlayed && now >= memChargeStart + 2.0)
        {
            memAngryPlayed = true;
            await PlayMavenClip(18); // memory_channel_angry_01
        }

        // One persistent ring, grown by 0x2bc Positioned updates (mask 0x20) every 100 ms. The authored art's
        // forward socket is 900 units (90 cells) from the centre, so scale == progress matches the damage radius.
        // Do not recreate the object per step: 0.15 s object churn stalled/crashed the client in the 09:54 run.
        if (memCircleFx == 0)
        {
            memCircleFx = await Effect(player, centre, MemoryDmgCircleArt, 600, 0.02f);
            await AnimateEffect(player, memCircleFx, MemoryDmgCircleClipLoop);
            memNextCircleFxAt = 0;
        }
        if (now >= memNextCircleFxAt)
        {
            memNextCircleFxAt = now + 0.1;
            float circleScale = (float)Math.Clamp(progress, 0.02, 1);
            var scalePacket = EffectScale(memCircleFx, circleScale);
            foreach (var peer in Watchers())
                await Send(peer, scalePacket, null);
            if (MavenDebug.Read().Trace)
                Console.WriteLine($"[MavenMemory] progress={progress:0.000} radius={radius:0.0} scale={circleScale:0.000}");
        }

        if (!MavenDebug.Read().PlayerGod && now >= memNextDamageTick)
        {
            memNextDamageTick = now + 0.5;
            // Maven's Game (BuffDefinitions 1784): 18,846/s tri-element DoT (6,282/s each type) and 50% less
            // Movement Speed; level 85 is about 7% more. DoTs cannot be penetrated.
            var gameDot = MemoryGameDot(MemoryGameHigherLevel);
            double nowRadius = radius;
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                if (Distance(pos, centre) > nowRadius) continue;
                var st = AtlasBosses.EffectsOf(peer);
                st.MavenGameUntil = now + 2.0;
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenMemoryGameDegenRow, id, U68: Buff.Seconds(2)));
                await RefreshPlayerStats(peer);
                if (!memExposure.TryGetValue(peer, out var exposure)) memExposure[peer] = exposure = new();
                await DamageOverTime(peer, exposure, gameDot, now, at => Distance(at, centre) <= nowRadius);
            }
        }

        // Per-player sector stepping.
        foreach (var peer in Watchers())
        {
            // A solved player no longer changes the shared charge speed or another player's sequence state.
            if (memSolved.Contains(peer.Id)) continue;
            var pos = peer.Walk.Position(now);
            if (Distance(pos, centre) < 4)
            {
                memLastSector[peer.Id] = -1;
                memLastStepAt[peer.Id] = now;
                continue;
            }
            int current = SectorOf(pos, centre);
            if (!memLastSector.TryGetValue(peer.Id, out int last))
            {
                // Late joiners / revived watchers must establish an origin before a sector transition can count.
                memLastSector[peer.Id] = current;
                memLastStepAt[peer.Id] = now;
                continue;
            }
            double lastAt = memLastStepAt.GetValueOrDefault(peer.Id, double.MinValue);
            if (current == last || now - lastAt < 0.25) continue;
            memLastSector[peer.Id] = current;
            memLastStepAt[peer.Id] = now;
            int cursor = memProgress.GetValueOrDefault(peer.Id, 0);
            if (current == sequence[Math.Min(cursor, sequence.Length - 1)])
            {
                cursor++;
                memProgress[peer.Id] = cursor;
                // A correct sector flashes green, slows the pink circle's expansion and pulls it back a little.
                memChargeSpeed = Math.Max(MavenEncounter.MemoryMinSpeed, memChargeSpeed * 0.8);
                memChargeProgress = Math.Max(0, memChargeProgress - MavenEncounter.MemoryCorrectRetreat);
                memNextCircleFxAt = 0; // apply the retreat to the ring scale on the next tick
                if (MavenDebug.Read().Trace)
                    Console.WriteLine($"[MavenMemory] correct step sector={current}, progress retreated to {memChargeProgress:0.000}");
                await MemoryFeedback(player, centre, current, success: true);
                if (cursor >= sequence.Length)
                {
                    memSolved.Add(peer.Id);
                    // Co-op progress is independent: one player's completed sequence cannot reset another player's run.
                    if (Watchers().All(w => memSolved.Contains(w.Id)))
                    {
                        await FinishMemory(player, now, centre, succeeded: true);
                        return;
                    }
                }
            }
            else
            {
                // Wrong step (including the first step): the section flashes red, the sequence resets and the
                // pink circle accelerates by x2.5. Consecutive mistakes STACK with no upper limit (user request):
                // the expansion keeps multiplying on every wrong step. Never swallowed at cursor == 0.
                memProgress[peer.Id] = 0;
                memChargeSpeed *= MavenEncounter.MemoryWrongSpeedup;
                memNextCircleFxAt = 0; // apply the speed change to the ring on the next tick
                var st = AtlasBosses.EffectsOf(peer);
                st.MavenGameUntil = now + 2.0;
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenMemoryGameDegenRow, id, U68: Buff.Seconds(2)));
                await RefreshPlayerStats(peer);
                if (MavenDebug.Read().Trace)
                    Console.WriteLine($"[MavenMemory] wrong step sector={current}, speed x{memChargeSpeed:0.00}, progress {memChargeProgress:0.000}");
                await MemoryFeedback(player, centre, current, success: false);
            }
        }

        // Completion is re-checked every tick: if one player solved the sequence and the other left or died,
        // the survivor must still finish the game even though no new step happened this tick.
        var live = Watchers();
        if (live.Length > 0 && live.All(w => memSolved.Contains(w.Id)))
        {
            await FinishMemory(player, now, centre, succeeded: true);
            return;
        }
        // Inside the expanding pink circle only the Maven's Game DoT/slow above applies; the blast itself fires
        // when the circle fills the whole arena (or the sequence is failed by its clock).
        if (memChargeProgress >= 1)
            await FinishMemory(player, now, centre, succeeded: false);
    }

    /// <summary>The green/red feedback of the memory game. The client owns it: 1-based index 5 is `flash_success`
    /// (green) and index 3 is `flash_fail` (red). The sector's object is created here when it does not exist yet.</summary>
    async Task MemoryFeedback(Player player, (int X, int Y) centre, int sector, bool success)
    {
        // Hard guard: red/green answer flashes belong only to the Solving phase. Nothing from a delayed callback,
        // a stale phase tick, or a hot-reload recovery may paint them over the pink reveal.
        if (mem != Memory.Solving) return;
        if (!memSectorFx.TryGetValue(sector, out var fx) || fx == 0)
            fx = await CreateMemorySector(player, centre, sector);
        await AnimateEffect(player, fx, success ? MemoryClipSuccess : MemoryClipFail);
    }

    async Task FinishMemory(Player player, double now, (int X, int Y) centre, bool succeeded)
    {
        if (mem == Memory.Failing) return; // failure already resolving
        // Set the whole failure state (mode + clock + centre) before the first await: a re-entrant TickMemory
        // during the teardown below must never see Failing with memFailAt 0/stale and fire the blast early.
        if (succeeded)
        {
            mem = Memory.None;
        }
        else
        {
            mem = Memory.Failing;
            memFailAt = now + 4.0;
            memFailCentre = centre;
        }
        await RemoveEffect(memRingFx);
        memRingFx = 0;
        foreach (var fx in memSectorFx.Values) await RemoveEffect(fx);
        memSectorFx.Clear();
        memExposure.Clear();
        if (succeeded)
        {
            await RemoveEffect(memCircleFx);
            memCircleFx = 0;
            memoryBurnUntil = 0;
            memoryBurnExposure.Clear();
            boss.DamageImmune = false;
            await TrySend(() => PlayMavenClip(21), "memory finish clip"); // memory_finish_01
            await TrySend(() => Announce("Memory Game solved!"), "memory solved announce");
            busyUntil = now + 1.0;
            // nextMemory was set at StartMemoryGame (60 s from the cast start); keep that cooldown rather than
            // adding the resolution time on top.
            if (Sync(player).Final) await Teleport(player, OuterArenaSpot(player, centre, 44, 68), now);
            return;
        }

        // Failure: keep the full ring visible while wideexplosion.ao's authored `once` clip plays. Its boom
        // particles and screen shake are at t=4.0 s, and PermanentServerEffect does not start the default clip on
        // its own, so play `once` (1-based index 1) explicitly and land damage exactly at that 4.0 s impact.
        // The impact itself resolves from TickMemory on the encounter clock, so losing the runner (disconnect,
        // transfer, pause) during the wait cannot skip the immunity removal, blast or beam restart.
        await TrySend(() => PlayMavenClip(21), "memory fail clip"); // memory_finish_01
        await TrySend(() => Announce("Memory Game failed!"), "memory fail announce");
        busyUntil = now + 4.6;
        var explosionFx = await Effect(player, centre, ArenaExplosionArt, 4.8, 2.4f);
        await AnimateEffect(player, explosionFx, ArenaExplosionClipOnce);
    }

    async Task ResolveMemoryFailure(Player player, double now, (int X, int Y) centre)
    {
        if (mem != Memory.Failing) return;
        mem = Memory.None;
        if (memCircleFx != 0)
        {
            var fullRing = memCircleFx;
            await AnimateEffect(player, fullRing, MemoryDmgCircleClipExplode);
            // Keep memCircleFx pointing at the ring until the retire callback so OnCleanup still owns it.
            SendAfter(player, 0.8, async () =>
            {
                if (memCircleFx == fullRing) memCircleFx = 0;
                await RemoveEffect(fullRing);
            });
        }
        boss.DamageImmune = false;
        bool higher = MemoryGameHigherLevel;
        var blast = MemoryGameExplosion(higher);
        // 5% elemental penetration at level 84, 20% at level 85; always ignite/shock/freeze; cannot be blocked,
        // dodged or suppressed.
        var attack = new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.MavenCircleSlamEffect), 1.0, 45, blast)
        {
            Spell = true, Scripted = true, NoContact = true, CannotBeBlockedDodgedOrSuppressed = true,
            Ailments = MavenEncounter.AlwaysAilments,
            ElementalPenetrationPct = higher ? 20 : 5,
        };
        memoryBurnUntil = now + MemoryGameAfterDotSeconds;
        memoryBurnHigher = higher;
        nextMemoryBurnTick = 0;
        memoryBurnExposure.Clear();
        foreach (var peer in Watchers())
        {
            await TrySend(() => HitTraced(peer, attack, centre), "memory blast hit");
            var st = AtlasBosses.EffectsOf(peer);
            st.MavenGameUntil = Math.Max(st.MavenGameUntil, memoryBurnUntil);
            peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenMemoryGameDegenRow, id, U68: Buff.Seconds(MemoryGameAfterDotSeconds)));
            await RefreshPlayerStats(peer);
        }
        busyUntil = Math.Max(busyUntil, now + 0.6);
        if (Sync(player).Final) await Teleport(player, OuterArenaSpot(player, centre, 44, 68), now);
    }

    /// <summary>Collapse Volatiles ("Mine!" / 我的!): when a new frost volley has landed and orbs are on the field,
    /// the Maven body casts (clip 6 detonate_01) and every orb that is not already detonating wakes as a purple
    /// lightning chaser (5 s, fast to slow). Orbited orbs already in their 1 s detonation countdown are left alone.</summary>
    async Task AwakenVolatiles(Player player, double now, MavenEncounter.Sync s)
    {
        s.AwakenRequested = false;
        if (s.Orbs.Count == 0) return;
        CastClip(player, AtlasBosses.MavenCollapseVolatilesEffect, 6);
        await Announce("Mine!");
        foreach (var orbState in s.Orbs.Values)
        {
            if (orbState.Phase == MavenEncounter.OrbPhase.Detonating) continue;
            orbState.Lightning = true;
            orbState.ChaseStarted = now;
        }
        MavenEncounter.Save(player);
    }

    /// <summary>A walkable cell on the outer ring of the arena (random angle, radius between minR and maxR cells).</summary>
    static (int X, int Y) OuterArenaSpot(Player player, (int X, int Y) centre, double minR, double maxR)
    {
        double angle = AreaRng(player).NextDouble() * Math.Tau;
        double r = minR + AreaRng(player).NextDouble() * (maxR - minR);
        return player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * r),
            centre.Y + (int)Math.Round(Math.Sin(angle) * r)));
    }

    // ---- Intermission: Maven bar depleted → Brain Blast → Nucleus bar ---------------------------------------------

    protected override async Task Intermission(Player player, double now)
    {
        var s = Sync(player);
        var centre = Stage(player);
        MavenEncounter.EnsurePlatforms(player, s, centre);

        if (!s.BlastRunning && !s.BlastHit)
        {
            s.BlastRunning = true;
            s.BlastStart = now;
            s.BlastAt = 0;
            s.BlastHit = false;
            MavenEncounter.Save(player);
            string line = s.MavenBar switch
            {
                0 => "Pain will be returned tenfold.", 1 => "Time contorts.", _ => "Reality bends.",
            };
            // Delivery is isolated from the transition: a failed send must not throw out of Intermission and
            // leave BlastRunning set with no channel. The next ticks retry the halt/open pieces from Ticks.
            await TrySend(() => Announce(line), "blast announce");
            await TrySend(() => HaltRings(player, now, s), "ring halt");
            if (MavenArena.Of(player) is { } arena)
                await TrySend(() => arena.SetOuterPlatforms(player, true), "open outer platforms");
            await TrySend(() => FlashSafePlatforms(player, s), "golden platform flash");
            busyUntil = now + 0.5;
            return;
        }

        if (s.BlastRunning && !s.BlastHit && s.BlastAt > 0 && now >= s.BlastAt)
        {
            await ResolveBrainBlast(player, now, centre, s);
            return;
        }

        if (!s.NucleusActive) return;

        // The Nucleus' new frost volley has fully landed while orbs are still on the field: the Maven body casts
        // "Mine!" and wakes every orb (the fresh ones included).
        if (s.AwakenRequested) await AwakenVolatiles(player, now, s);

        // Bars 0/1 end only through the Nucleus' own life gate (NucleusDone); the last bar (33% -> 0) ends by the
        // collapse threshold or a confirmed death. A missing roster entry is never a death: it is recreated at the
        // centre for the bar in progress so the phase cannot skip to the final bar or stall forever.
        FindBrain(player, out var brain);
        if (brain is null)
        {
            brain = await EnsureNucleus(player, s, centre, MavenEncounter.NucleusBarPercent(s.NucleusBar),
                retireDead: false);
            if (brain is null) return;
        }
        bool brainDead = brain.Dead || brain.Life == 0;
        // Last Nucleus bar (33% -> 0) collapses instead of dying: catch it before the killing blow (hits cap at 8%
        // max life, so 9% is above any single hit) and keep it alive as the stuck core at the arena centre.
        bool brainCollapsing = !brainDead && s.NucleusActive && !s.NucleusDone && s.NucleusBar >= 2
            && brain.Life <= Math.Max(1u, (uint)((ulong)brain.MaxLife * 9 / 100));
        if (s.NucleusBar >= 2)
        {
            if (!brainDead && !brainCollapsing) return;
        }
        else if (!s.NucleusDone && !brainDead) return;

        if (s.NucleusBar >= 2 && (brainDead || brainCollapsing))
        {
            if (brainCollapsing)
            {
                uint collapseId = FindBrain(player, out _);
                brain.DamageImmune = true;
                brain.Aggro = false;
                brain.LifePhases?.Finish();
                CampaignBossHelpers.SetInvulnerable(player, collapseId, brain, true, AtlasBosses.MavenStasisBuffRow);
                brain.Walk.Teleport(centre.X, centre.Y, now);
                await TrySend(() => SendWorldRecord(player, collapseId,
                    InstanceProtocol.Teleport(collapseId, centre.X, centre.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                    "[MavenBrain] collapsed into the final core at the arena centre"), "collapse teleport");
            }
            // Nucleus collapsed: final phase with five rotating Brain Beams.
            s.NucleusActive = false;
            s.NucleusDone = false;
            s.Final = true;
            s.MavenBar = 3;
            s.FinalBeamsOn = false;
            MavenEncounter.Save(player);
            // Wiki: Gravity Wells persist when the Nucleus falls into the final Maven phase.
            await TrySend(() => RefillMaven(player), "final refill");
            EndIntermission();
            // The Maven fights around the arena rim in the final phase (only her Memory Game goes to the centre).
            await TrySend(() => Teleport(player, OuterArenaSpot(player, centre, 44, 68), now), "final teleport");
            nextMemory = now + 4.0;
            nextTriBeam = nextCascade = nextSuperFire = nextCircleSlam = now + 1.0;
            await TrySend(() => Announce("Arrogant toy!"), "final announce");
            busyUntil = now + 1.0;
            return;
        }

        // Nucleus returned to orbit: next Maven phase (life refilled), clear Gravity Wells.
        s.NucleusActive = false;
        s.NucleusDone = false;
        s.BlastRunning = false;
        s.BlastHit = false;
        s.MavenBar++;
        s.NucleusBar++;
        MavenEncounter.Save(player);
        if (!s.Uber && !UberEncounter)
        {
            foreach (var well in s.Wells.ToArray()) await RemoveEffect(well.FxId);
            s.Wells.Clear();
            s.PendingWells.Clear();
            wellExposure.Clear();
        }
        await TrySend(() => RefillMaven(player), "maven refill");
        if (!brainDead)
        {
            brain.LifePhases?.Finish();
            brain.DamageImmune = true;
        }
        else
        {
            // A confirmed death on an early bar: retire the corpse so the next hand-off recreates a live Nucleus.
            uint deadId = FindBrain(player, out _);
            if (deadId != 0)
                await TrySend(() => CampaignBossHelpers.RetireMonsters(player, [deadId]), "retire dead nucleus");
        }
        // The Maven is back: the arena ring returns to its corrupted state (the next Brain Blast's golden switch
        // needs the corrupt state to be on again).
        if (MavenArena.Of(player) is { } corruptArena)
            await TrySend(() => corruptArena.SetForcefieldVisual(player, true), "restore forcefield");
        EndIntermission();
        nextMemory = Math.Max(nextMemory, now + 6.0);
        nextTriBeam = nextCascade = nextSuperFire = nextCircleSlam = now + 1.2;
        busyUntil = now + 1.0;
        await TrySend(() => Announce("The Maven returns!"), "return announce");
    }

    /// <summary>Runs one delivery step without letting a fault abort the encounter state machine.</summary>
    static async Task TrySend(Func<Task> work, string what)
    {
        try { await work(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException
            or OperationCanceledException or System.Net.Sockets.SocketException)
        {
            Console.WriteLine($"[Maven] {what} failed: {ex.Message}");
        }
    }

    /// <summary>Returns a live Nucleus, recreating it at the arena centre when its roster entry or body is gone
    /// (a missing entry must never be read as a death). The new body takes the life the bar starts at.</summary>
    async Task<SpawnedMonster?> EnsureNucleus(Player player, MavenEncounter.Sync s, (int X, int Y) centre,
        int lifePercent, bool retireDead)
    {
        uint existingId = FindBrain(player, out var existing);
        if (existingId != 0 && existing is not null)
        {
            if (!existing.Dead && existing.Life > 0) return existing;
            if (!retireDead && s.NucleusBar >= 2) return null; // let the final collapse/death path decide
            await TrySend(() => CampaignBossHelpers.RetireMonsters(player, [existingId]), "retire dead nucleus");
        }
        var gauntlet = s.Uber ? Monsters.Find(AtlasBosses.MavenBrainGauntlet) : null;
        var variety = gauntlet is { Supported: true } ? gauntlet : Monsters.Find(AtlasBosses.MavenBrain);
        if (variety is not { Supported: true }
            || variety.Id is not (AtlasBosses.MavenBrain or AtlasBosses.MavenBrainGauntlet)) return null;
        uint nid = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Unique, centre.X, centre.Y, log: true,
            alone: false, unrisen: false, owned: (_, m) =>
            {
                m.NoRewards = true;
                m.ExcludedFromRemaining = true;
                m.Aggro = true;
            });
        if (nid == 0 || !player.Area.Monsters.TryGetValue(nid, out var spawned)) return null;
        uint life = (uint)Math.Max(1, (ulong)spawned.MaxLife * (uint)Math.Clamp(lifePercent, 1, 100) / 100);
        spawned.Life = life;
        await TrySend(() => SendWorldRecord(player, nid, InstanceProtocol.LifeUpdate(nid, spawned.Life),
            "[MavenBrain] recovered nucleus"), "recovered nucleus life");
        Console.WriteLine($"[MavenBrain] 0x{nid:x} missing nucleus recreated at ({centre.X},{centre.Y})"
            + $" bar={s.NucleusBar} life={spawned.Life}/{spawned.MaxLife}");
        return spawned;
    }

    /// <summary>Golden platform flash for the Brain Blast: switching the ring's forcefield from corrupted (1) to
    /// uncorrupted (0) swaps the platform effect packs (corrupt.epk -> uncorrupt.epk) and washes the whole platform
    /// block in gold. The corrupt state is re-asserted first so the transition fires even if the arena never reached
    /// it, then the uncorrupt switch follows 0.6 s later (live: the golden wash appears on that switch).</summary>
    async Task FlashSafePlatforms(Player player, MavenEncounter.Sync s)
    {
        if (MavenArena.Of(player) is not { } arena) return;
        await arena.SetForcefieldVisual(player, true);
        SendAfter(player, 0.6, async () =>
        {
            // The delayed uncorrupt switch belongs to this Blast only: skip it once the fight stopped or the
            // blast already resolved (a retired effect / cancelled cast must not flip the forcefield afterwards).
            if (!Running || boss.Dead) return;
            var live = MavenEncounter.For(player);
            if (live is null || !live.BlastRunning || live.BlastHit) return;
            await arena.SetForcefieldVisual(player, false);
        });
    }

    /// <summary>The Brain Blast's arena-wide explosion: it lands after the 4 s channel (11726), hits everyone who is
    /// not on one of the two outer platforms, removes every remaining Volatile Orb, and closes the platforms again.
    /// Shared by the life-gate path and the debug request path.</summary>
    async Task ResolveBrainBlast(Player player, double now, (int X, int Y) centre, MavenEncounter.Sync s)
    {
        if (s.BlastHit) return;
        // Commit every state field and save before delivering anything: a fault during a send must not leave
        // BlastRunning/BlastHit committed with NucleusActive false (the old stall) nor repeat this hit later.
        s.BlastHit = true;
        s.BlastRunning = false;
        s.NucleusActive = true;
        s.NucleusDone = false;
        s.NucleusBar = s.MavenBar;
        s.NucleusAttackAt = now + MavenEncounter.NucleusResumeGraceSeconds;
        MavenEncounter.Save(player);
        await TrySend(() => Announce("Space aligns."), "blast announce");
        // Brain Blast ("脑袋爆炸"): reference damage card level 84 = 72,371-108,098 lightning PLUS 72,371-108,098
        // cold, 5% elemental penetration (85: about +7% and 20% penetration), 100% shock + freeze, cannot be blocked,
        // spell-suppressed or evaded. The 4 s dome (center_explosion/arena_explosion.ao) is spawned at the channel
        // start in MavenBrainFight.Ticks, so its own ~4.0 s impact lines up with this resolve.
        bool higher = UberEncounter || s.Uber || boss.Level >= 85;
        var blast = MavenEncounter.BrainBlastDamage(higher);
        var attack = new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.MavenCircleSlamEffect), 1.0, 45, blast)
        {
            Spell = true, Scripted = true, NoContact = true, CannotBeBlockedDodgedOrSuppressed = true,
            CannotBeEvaded = true, Ailments = MavenEncounter.BlastAilments,
            ElementalPenetrationPct = higher ? 20 : 5,
        };
        foreach (var peer in Watchers())
        {
            if (MavenEncounter.OnPlatform(peer, s, now)) continue;
            await TrySend(() => HitTraced(peer, attack, centre), "blast hit");
        }
        // The blast removes every remaining Volatile Orb (and any orb a volley had queued at the edge).
        await TrySend(() => MavenEncounter.ClearOrbs(player, s), "blast clear orbs");
        // Close the two outer safe platforms again and let the ring turn on from where it stopped.
        if (MavenArena.Of(player) is { } blastArena)
            await TrySend(() => blastArena.SetOuterPlatforms(player, false), "close outer platforms");
        await TrySend(() => StartRings(player, now, s), "restart rings");
        // Break phase: a Gravity Well stays under the Nucleus at the arena centre for the whole Nucleus phase
        // (same cold DoT and 50% action-speed slow as the other wells); it is removed when the Nucleus returns to
        // orbit (the existing Maven-phase well cleanup).
        if (!s.Wells.Any(w => MavenEncounter.Dist((w.X, w.Y), centre) <= 2))
        {
            uint centreWellFx = await Effect(player, centre, VoidZoneArt, 3600, 1.3f);
            s.Wells.Add(new MavenEncounter.Well
            {
                X = centre.X, Y = centre.Y, Radius = MavenEncounter.GravityWellRadius, Until = now + 3600, FxId = centreWellFx,
            });
        }
        // The arena spawns the Nucleus behind EntranceGrace while Maven's own bars are being fought. This Brain Blast
        // is the hand-off: from here the Nucleus must be a real target. Without clearing grace, Invulnerable stays
        // true even after MavenBrainFight clears DamageImmune, so both player hits and /kill do zero damage.
        var nucleus = await EnsureNucleus(player, s, centre, MavenEncounter.NucleusBarPercent(s.NucleusBar),
            retireDead: true);
        if (nucleus is not null)
        {
            uint brainId = FindBrain(player, out _);
            // Clear every server-side damage gate at the hand-off. DamageImmune alone is not enough: a stale
            // BaseCannotBeDamaged temporary stat makes ApplyMonsterHitCoreLocked return null before /kill can log a hit.
            CampaignBossHelpers.SetInvulnerable(player, brainId, nucleus, false, AtlasBosses.MavenStasisBuffRow);
            nucleus.EntranceGrace = false;
            nucleus.StageRunning = false;
            if (MavenDebug.Read().Trace)
                Console.WriteLine($"[MavenBrain] 0x{brainId:x} hand-off grace cleared, life={nucleus.Life}/{nucleus.MaxLife}");
        }
        MavenEncounter.Save(player);
        await TrySend(() => Announce("Nucleus of the Maven!"), "handoff announce");
    }

    async Task RefillMaven(Player player)
    {
        boss.Life = boss.MaxLife;
        await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, boss.Life), "[Maven] life bar refilled");
        await RefreshFightBars(player);
    }

    /// <summary>Re-publish the boss bar so a refilled life total is drawn on every viewer (bars are per-observer records).</summary>
    async Task RefreshFightBars(Player player)
    {
        foreach (var peer in Watchers())
        {
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = peer;
            try { await ShowBossLifeBar(id, boss, peer); }
            finally { Program.ViewOf.Value = previousView; }
        }
    }

    static uint FindBrain(Player player, out SpawnedMonster? brain)
    {
        foreach (var (mid, m) in player.Area.Monsters)
            if (m.Variety?.Id is AtlasBosses.MavenBrain or AtlasBosses.MavenBrainGauntlet)
            {
                brain = m;
                return mid;
            }
        brain = null;
        return 0;
    }

    protected override bool HoldsIntermissionWithoutWatchers => true;

    protected override async Task OnCleanup(Player player)
    {
        await ClearTriBeam();
        var s = MavenEncounter.For(player);
        if (s is not null)
        {
            s.FinalBeamsOn = false;
            await MavenEncounter.ClearOrbs(player, s);
            if (s.Adds.Count > 0) { await CampaignBossHelpers.RetireMonsters(player, s.Adds.ToArray()); s.Adds.Clear(); }
            foreach (var well in s.Wells.ToArray()) await RemoveEffect(well.FxId);
            s.Wells.Clear();
            s.PendingWells.Clear();
        }
        await RemoveEffect(memRingFx); memRingFx = 0;
        await RemoveEffect(memCircleFx); memCircleFx = 0;
        foreach (var fx in memSectorFx.Values) await RemoveEffect(fx);
        memSectorFx.Clear();
        boss.DamageImmune = false;
        memoryBurnUntil = 0; memoryBurnExposure.Clear();
        await RemoveEffect(finalOrbFx); finalOrbFx = 0;
        foreach (uint finalFx in finalBeamsFx) await RemoveEffect(finalFx);
        finalBeamsFx = [];
        foreach (uint finalOuterFx in finalOuterBeamsFx) await RemoveEffect(finalOuterFx);
        finalOuterBeamsFx = [];
        await RemoveEffect(finalRingFx); finalRingFx = 0;
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            st.MavenNoRegenActive = false;
            st.MavenNoRegenUntil = 0;
            st.MavenGameUntil = 0;
            st.GravityWellUntil = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenPunishmentRow);
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenCutterBeamRow);
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenMemoryGameDegenRow);
            await RefreshPlayerStats(peer);
        }
        MavenEncounter.Drop(player);
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        mem = Memory.None;
        memFailAt = 0;
        showIndex = 0;
        memProgress.Clear(); memLastSector.Clear(); memLastStepAt.Clear();
        memSolved.Clear(); memDetonated.Clear();
        await RemoveEffect(memRingFx); memRingFx = 0;
        await RemoveEffect(memCircleFx); memCircleFx = 0;
        foreach (var fx in memSectorFx.Values) await RemoveEffect(fx);
        memSectorFx.Clear();
        boss.DamageImmune = false;
        memoryBurnUntil = 0; memoryBurnExposure.Clear();
    }
}

/// <summary>
/// Nucleus of the Maven (<c>MavenBrainBoss</c>): orb skills during the Maven phases; after a Brain Blast it becomes the
/// target of its own bar (100→66, 66→33, 33→0), using two rotating Brain Beams and summoning map bosses. Its third
/// bar's death opens the final Maven phase.
/// </summary>
sealed class MavenBrainFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/brain/";
    const string ShieldBeamArt = Art + "beam_shield/brainbeamshield.ao";
    const string RectBeamArt = Art + "rectangle_beam/rectbeam.ao";
    // rectbeam2.ao: the ion cannon's own beam. Its mesh spans 2600 units (260 cells) one way — across the whole
    // arena — and its `once` clip fires its full-length fire burst and ScreenShake at t=1.7 (EffectDrivenEvent at
    // the same time, width 37 units). The old code placed the small centred rectangle_beam at the beam's far end.
    const string IonBeamArt = Art + "rectangle_beam2/rectbeam.ao";
    const string CenterExplodeArt = Art + "center_explosion/arena_explosion.ao";
    const string VoidZoneArt = Art + "void_zone/rig.ao";
    // Thin rotating beams of the Nucleus phase (orb_beams.ao: one beam from the root out to 900 units = 90 cells =
    // the arena radius; two objects rotated 180° apart make one straight line through the centre).
    const string ThinBeamArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/rotating_fbb/orb_beams.ao";

    protected override string Name => "[MavenBrain]";
    protected override ushort ImmunityRow => AtlasBosses.MavenStasisBuffRow;
    protected override string ShieldArt => ShieldBeamArt;
    protected override string ShieldOffArt => CenterExplodeArt;
    protected override bool SuppressPlayerDamage => MavenDebug.Read().PlayerGod;

    MavenEncounter.Sync? sync;
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    // Skill rotation timers (seconds, area time): map-boss summons, Ball Lightning, Decelerating Projectiles, Volatile
    // Orbs, the small-barrage filler, the Ion Cannon, and the thin beams' 30 hits/s clock and rotation updates.
    double nextBall, nextDecel, nextIon, nextSummon, nextFrostVolley, nextBeamTick, nextBeamFx, beamStartAt;
    // Five big slow lightning balls (11728 MavenBrainLargeProjectileBarrage): Maven-body phases only, 20 s.
    double nextLargeBarrage;
    uint beamFxA, beamFxB;
    readonly List<uint> ionBeams = [];
    (int X, int Y) ionOrigin;
    double ionHitAt, ionBeamFxAt, ionBeamUntil, ionAngle;
    bool ionActive, ionBeamAlive;

        MavenEncounter.Sync Sync(Player p)
        {
            sync ??= MavenEncounter.Of(p);
            if (MavenEncounter.IsUber(p)) sync.Uber = true;
            return sync;
        }

    void CastOnly(Player p, int effect) =>
        SwingWith(p, Attack(p, effect) with { NoContact = true, Damage = DamagePacket.Empty, Projectile = null }, effect);

    /// <summary>Explicit clip on the Nucleus' actor (clip indexes are the brain's own, profile 1943): 1 epic_barrage_01,
    /// 3 epic_beam_01, 4 epic_projectile_01, 11 ion_cannon_01, 12 land_01, 13 land_dying_01, 14 landed_death_01,
    /// 15 landed_idle_01, 16 run_01, 17 take_off_01.</summary>
    async Task PlayBrainClip(ushort clip, float speed = 1f)
    {
        await All(InstanceProtocol.AnimationUpdate(id, 0, clip, speed));
    }

    void BrainSwingClip(Player p, MonsterAttack attack, int effect, ushort clip) =>
        SwingWith(p, attack, effect, actionStarted: (_, _, _, generation) =>
            SendAfter(p, 0.01, async () =>
            {
                if (!boss.Dead && boss.ActionGeneration == generation) await PlayBrainClip(clip);
            }));

    void CastBlip(Player p, int effect, ushort clip)
    {
        if (MavenDebug.Read().Trace) Console.WriteLine($"[MavenBrain] skill={MavenEncounter.SkillLabel(effect)} effect={effect} clip={clip} t={AreaTime(p):0.000}");
        BrainSwingClip(p, Attack(p, effect) with { NoContact = true, Damage = DamagePacket.Empty, Projectile = null }, effect, clip);
    }

    /// <summary>Large Projectile Barrage (11728): five big slow lightning balls (projectile 1061 big_projectile.ao,
    /// now 750 speed), each shot 0.8 s apart re-aimed at the player; contact, terrain or range ends in the AoE
    /// explosion (shock, 84 = 3954-11863 / 5% pen; 85 = 4231-12693 / 20% pen).</summary>
    void ShootLargeBarrage(Player p)
    {
        bool higher = sync?.Uber == true || boss.Level >= 85;
        var attack = Attack(p, AtlasBosses.BrainLargeBarrageCastEffect) with
        {
            Damage = higher
                ? DamagePacket.Of(DamageType.Lightning, new DamageRange(4231, 12693))
                : DamagePacket.Of(DamageType.Lightning, new DamageRange(3954, 11863)),
            Ailments = ShockOnlyAilments,
            ElementalPenetrationPct = higher ? 20 : 5,
        };
        if (MavenDebug.Read().PlayerGod) attack = attack with { NoPlayerDamage = true };
        if (MavenDebug.Read().Trace)
            Console.WriteLine($"[MavenBrain] skill={MavenEncounter.SkillLabel(AtlasBosses.BrainLargeBarrageCastEffect)} t={AreaTime(p):0.000}");
        BrainSwingClip(p, attack, AtlasBosses.BrainLargeBarrageCastEffect, 1);
    }

    void ShootBlip(Player p, int effect, ushort clip)
    {
        var debug = MavenDebug.Read();
        if (debug.Trace) Console.WriteLine($"[MavenBrain] skill={MavenEncounter.SkillLabel(effect)} effect={effect} clip={clip} t={AreaTime(p):0.000}");
        var attack = Attack(p, effect);
        if (debug.PlayerGod) attack = attack with { NoPlayerDamage = true };
        BrainSwingClip(p, attack, effect, clip);
    }

    async Task HitTraced(Player p, MonsterAttack attack, (int X, int Y) from)
    {
        if (MavenDebug.Read().Trace) Console.WriteLine($"[MavenBrain] hit {SkillName(attack)} dmg={MavenEncounter.DamageTrace(attack.Damage)}");
        await Hit(p, attack, from);
    }

    /// <summary>The traced skill's name from the Nucleus' own skill list (the attack carries the wire skill id).</summary>
    string SkillName(MonsterAttack attack)
    {
        foreach (var (effect, id) in boss.SkillIds)
            if (id == attack.SkillId) return MavenEncounter.SkillLabel(effect);
        return $"skill-0x{attack.SkillId:x4}";
    }

    double nextAutoPhase;
    double nucleusArmedAt;
    bool blastCast;
    double testRequestAt = double.NegativeInfinity;
    bool brainAtCentre;
    bool damageEnabled;
    double orbitAngle, nextOrbit;
    double brainGlideUntil;
    // Volatile Orb movement step (the orbs move by small slide segments like the Nucleus' orbit glide).
    const double OrbStepSeconds = 0.25;
    double nextOrbStep, orbStepAt;

    protected override async Task Ticks(Player player, double now)
    {
        var s = Sync(player);
        var centre = Stage(player);
        if (s.Adds.Count > 0
            && s.Adds.RemoveAll(id => !player.Area.Monsters.TryGetValue(id, out var add)
                || add.Dead || add.Life == 0) > 0)
            MavenEncounter.Save(player);
        // A Brain Blast preempts every Nucleus cast in flight: in particular the Ion Cannon charge (which would
        // otherwise still burst at its own 6 s deadline after the blast) and the thin beams' rotation source.
        if (s.BlastRunning && !s.BlastHit)
        {
            beamStartAt = 0;
            if (beamFxA != 0)
            {
                await RemoveEffect(beamFxA); beamFxA = 0;
                await RemoveEffect(beamFxB); beamFxB = 0;
            }
            await CancelIonCannon();
        }
        // Brain Blast channel: owned by Ticks (runs even while the Nucleus is busy) so the dome, the Nucleus blink
        // to the centre and the 4 s timing can never be skipped. BlastAt is stamped when the channel really starts.
        if (!s.BlastRunning) blastCast = false;
        if (s.BlastRunning && !s.BlastHit && !blastCast && brainAtCentre)
        {
            blastCast = true;
            if (Distance(boss.Walk.Position(now), centre) > 2)
            {
                brainAtCentre = true;
                await Teleport(player, centre, now);
            }
            CastBlip(player, AtlasBosses.BrainBeamBlastEffect, 3);
            uint blastFx = await Effect(player, centre, CenterExplodeArt, MavenEncounter.BlastSeconds + 0.15, 1f);
            await All(InstanceProtocol.AnimationUpdate(blastFx, 0, 1, 1));
            s.BlastStart = now;
            s.BlastAt = now + MavenEncounter.BlastSeconds;
            MavenEncounter.Save(player);
        }
        bool fightable = s.NucleusActive && !s.NucleusDone;
        // The Nucleus is untouchable except while its own bar is being fought. MavenArena.Step used to clear the
        // spawn grace, but the Maven body stays alive at its life-gate floor, so that path never runs. Clear all
        // server-side damage gates here: a stale BaseCannotBeDamaged temporary stat also makes /kill return no hit
        // at all, while grace/stage flags simply zero the damage.
        boss.DamageImmune = !fightable;
        if (fightable)
        {
            if (!damageEnabled || boss.Effects[Stat.BaseCannotBeDamaged] != 0)
            {
                CampaignBossHelpers.SetInvulnerable(player, id, boss, false, AtlasBosses.MavenStasisBuffRow);
                damageEnabled = true;
            }
            if (boss.EntranceGrace || boss.StageRunning)
            {
                boss.EntranceGrace = false;
                boss.StageRunning = false;
            }
        }
        else
        {
            damageEnabled = false;
        }
        if (!s.NucleusActive) beamStartAt = 0;

        var debug = MavenDebug.Read();
        if (debug.Trace && fightable && boss.Invulnerable)
            Console.WriteLine($"[MavenBrain] 0x{id:x} fightable but invulnerable: grace={boss.EntranceGrace} " +
                $"phases={boss.LifePhases?.Active} stage={boss.StageRunning} " +
                $"cannotBeDamaged={boss.Effects[Stat.BaseCannotBeDamaged]} life={boss.Life}/{boss.MaxLife}");
        if (Watchers().FirstOrDefault() is { } requestTarget && MavenDebug.Consume("brain") is { } request)
        {
            testRequestAt = now;
            await RunBrainTestSkill(player, now, centre, requestTarget.Walk.Position(now), s, request);
            MavenDebug.Acknowledge(request);
        }
        if (debug.AutoPhase && s.NucleusActive && !s.NucleusDone && now >= nextAutoPhase)
        {
            nextAutoPhase = now + 4.0;
            if (s.NucleusBar >= 2)
            {
                await CampaignBossHelpers.RetireMonsters(player, [id]);
            }
            else
            {
                int pct = s.NucleusBar == 0 ? 66 : 33;
                uint floor = (uint)Math.Max(1, (ulong)boss.MaxLife * (uint)pct / 100);
                if (boss.Life > floor)
                {
                    boss.Life = floor;
                    await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, boss.Life), "[MavenBrain] autophase: bar to floor");
                }
            }
        }

        // The Nucleus moves to the centre for Brain Blast and its own phases, and circles outside the arena during
        // the Maven phases (Bilibili frames: it hovers at the rim while the Maven is fought).
        if ((s.NucleusActive || s.BlastRunning) && !s.NucleusDone)
        {
            if (!brainAtCentre)
            {
                if (brainGlideUntil <= 0)
                {
                    var fromPos = boss.Walk.Position(now);
                    if (Distance(fromPos, centre) <= 2)
                    {
                        brainAtCentre = true;
                        nextOrbit = 0;
                    }
                    else
                    {
                        // Transition buffer: the Nucleus glides from its orbit to the arena centre (about 1.5 s);
                        // the Brain Blast channel only starts once it has arrived.
                        double glide = 1.5;
                        boss.Walk.SlideToRoundedCell(fromPos, centre, glide, now);
                        await SendWorldRecord(player, id, InstanceProtocol.MoveTo(id, centre.X, centre.Y,
                            (float)glide, InstanceProtocol.FollowTerrain), "[MavenBrain] glide to arena centre");
                        brainGlideUntil = now + glide + 0.05;
                    }
                }
                else if (now >= brainGlideUntil)
                {
                    brainAtCentre = true;
                    brainGlideUntil = 0;
                    nextOrbit = 0;
                }
            }
        }
        else if (!s.NucleusDone && !s.Final)
        {
            if (brainAtCentre)
            {
                brainAtCentre = false;
                brainGlideUntil = 0;
                nextOrbit = now;
            }
            if (now >= nextOrbit)
            {
                var from = boss.Walk.Position(now);
                double fromCentre = Distance(from, centre);
                bool enteringOrbit = Math.Abs(fromCentre - MavenEncounter.OrbitRadius) > 8;
                if (enteringOrbit && fromCentre > 2)
                    orbitAngle = Math.Atan2(from.Y - centre.Y, from.X - centre.X);
                // Entering from the centre uses a longer first glide; on the rim use short 0.25 s chord
                // segments. Server Walk and client MoveTo share the same duration, so the old 0.6 s 0x1d4
                // teleports become a continuous slow slide around the arena.
                double seconds = enteringOrbit ? 1.5 : 0.25;
                nextOrbit = now + seconds;
                orbitAngle -= MavenEncounter.OrbitAngularSpeed * seconds; // same counter-clockwise direction as the beams/ring
                (int X, int Y) to = (centre.X + (int)Math.Round(Math.Cos(orbitAngle) * MavenEncounter.OrbitRadius),
                    centre.Y + (int)Math.Round(Math.Sin(orbitAngle) * MavenEncounter.OrbitRadius));
                boss.Walk.SlideToRoundedCell(from, to, seconds, now);
                await SendWorldRecord(player, id, InstanceProtocol.MoveTo(id, to.X, to.Y, (float)seconds,
                    InstanceProtocol.FollowTerrain), $"[MavenBrain] orbit glide to {to} over {seconds:0.00}s");
            }
        }

        // Nucleus phase Brain Charge Beam (11723): the Nucleus stays fixed at the arena centre and fires two thin
        // beams on one straight line, rotating counter-clockwise at the outer orbit's angular speed
        // (OrbitAngularSpeed). Reference card (level 84): 30 hits/s, each 13-19 physical plus 207-310 of each
        // element, 5% elemental penetration (85: about +7% and 20%), no ailments, cannot be blocked, spell-suppressed
        // or evaded; every hit applies Maven's Punishment (10 s: -10 max elemental resistances, no life/ES recovery).
        if (s.NucleusActive && !s.NucleusDone)
        {
            if (beamStartAt <= 0) beamStartAt = now;
            // Counter-clockwise on the +Y-down screen: the screen math angle decreases over time.
            double beamAngle = -(now - beamStartAt) * MavenEncounter.OrbitAngularSpeed;
            // Visual: two persistent thin beams (orb_beams.ao, 900 units = 90 cells = arena radius one way) on the
            // same line through the centre. Rotated smoothly through Positioned 0x2bc mask 0x08 (rotation f32).
            if (beamFxA == 0)
            {
                beamFxA = await Effect(player, centre, ThinBeamArt, 600, 1f, (float)(beamAngle + Math.PI / 2));
                beamFxB = await Effect(player, centre, ThinBeamArt, 600, 1f, (float)(beamAngle + Math.PI * 1.5));
                // orb_beams.ao: 1 loop (continuous beam + the bright orbs at both ends), 2 start (one-shot, no orbs).
                await All(InstanceProtocol.AnimationUpdate(beamFxA, 0, 1, 1));
                await All(InstanceProtocol.AnimationUpdate(beamFxB, 0, 1, 1));
                nextBeamFx = 0;
            }
            if (now >= nextBeamFx)
            {
                nextBeamFx = now + 0.1;
                await All(MavenEncounter.EffectRotation(beamFxA, (float)(beamAngle + Math.PI / 2)));
                await All(MavenEncounter.EffectRotation(beamFxB, (float)(beamAngle + Math.PI * 1.5)));
            }
            if (now >= nextBeamTick)
            {
                nextBeamTick = now + 1.0 / 30.0; // 30 damage applications per second
                bool higher = sync?.Uber == true || boss.Level >= 85;
                var attack = new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.BrainChargeBeamEffect), 1.0, 45,
                    BrainBeamDamage(higher))
                {
                    Spell = true, Scripted = true, NoContact = true,
                    CannotBeBlockedDodgedOrSuppressed = true, CannotBeEvaded = true,
                    Ailments = NeverAilments, ElementalPenetrationPct = higher ? 20 : 5,
                };
                foreach (var peer in Watchers())
                {
                    var pos = peer.Walk.Position(now);
                    double angle = Math.Atan2(pos.Y - centre.Y, pos.X - centre.X);
                    bool touched = false;
                    for (int i = 0; i < 2; i++)
                    {
                        double beam = beamAngle + i * Math.PI;
                        double diff = angle - beam;
                        double perp = Distance(pos, centre) * Math.Abs(Math.Sin(diff));
                        if (Math.Cos(diff) > 0 && perp <= 3.0) { touched = true; break; }
                    }
                    if (!touched) continue;
                    var st = AtlasBosses.EffectsOf(peer);
                    bool refresh = !st.MavenNoRegenActive || st.MavenNoRegenUntil < now + 9.0;
                    st.MavenNoRegenActive = true;
                    st.MavenNoRegenUntil = now + 10.0;
                    if (refresh)
                    {
                        peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenPunishmentRow, id, U68: Buff.Seconds(10)));
                        await RefreshPlayerStats(peer);
                    }
                    await HitTraced(peer, attack, centre);
                }
            }
        }
        else if (beamFxA != 0)
        {
            await RemoveEffect(beamFxA); beamFxA = 0;
            await RemoveEffect(beamFxB); beamFxB = 0;
            beamStartAt = 0;
        }

        // Ion Cannon: spawn the full-arena beams 4.3 s into the charge, resolve the damage at the 6 s cast end.
        await TickIonCannon(player, now);

        // Volatile Orbs: frost volley projectiles at the arena edge, the slow orbit, the player-contact detonation
        // (cold + chill) and the volley-awakened chase (lightning).
        await TickOrbs(player, now, centre, s);

        foreach (uint addId in s.Adds.ToArray())
            if (player.Area.Monsters.TryGetValue(addId, out var add)) add.Aggro = !MavenDebug.Read().PlayerGod;

        // Gravity Well placements scheduled by decelerating projectile hits. MavenFight owns the well's lifetime
        // for both the damage and its art (it creates the effect from FxId == 0), so this controller only records
        // the position and deadline: AtlasBossFight.Expire must never remove the art behind the damage's back.
        foreach (var (x, y, at) in s.PendingWells.Where(w => w.At <= now).ToArray())
        {
            s.PendingWells.Remove((x, y, at));
            s.Wells.Add(new MavenEncounter.Well
            {
                X = x, Y = y, Radius = MavenEncounter.GravityWellRadius,
                Until = now + MavenEncounter.GravityWellLifetimeSeconds, FxId = 0,
            });
            MavenEncounter.Save(player);
        }
    }

    static readonly PlayerElementalAilments.HitSettings NeverAilments = IncomingAilmentSettings(_ => 0);

    /// <summary>The five big lightning balls always shock, and never ignite, chill or freeze.</summary>
    internal static readonly PlayerElementalAilments.HitSettings ShockOnlyAilments =
        new(0, 0, 100, 0, 0, 0) { NeverIgnite = true, NeverChill = true, NeverFreeze = true };
    static readonly PlayerElementalAilments.HitSettings AlwaysAilments = MavenEncounter.AlwaysAilments;

    protected override async Task Act(Player player, double now)
    {
        var s = Sync(player);
        // Final phase: the collapsed Nucleus is a stuck core at the centre; MavenFight drives the beams.
        if (s.Final) return;
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var centre = Stage(player);
        var pos = boss.Walk.Position(now);
        // The simulation runner may not be the nearest co-op watcher; direct casts use the selected watcher below.
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        var debug = MavenDebug.Read();
        if (testRequestAt == now) return;
        if (debug.PinnedSkill is { } pinned && MavenFight.IsPinned(pinned, "brain"))
        {
            await RunBrainTestSkill(player, now, centre, playerAt, s, new MavenDebug.SkillRequest { Actor = "brain", Skill = MavenFight.PinnedName(pinned) });
            return;
        }
        if (debug.PauseRotation) return;

        if (s.NucleusActive && !s.NucleusDone)
        {
            // Break/toughness phase: the Nucleus sits still at the centre (inside a Gravity Well placed when the
            // Brain Blast resolves), keeps only its one-line thin beams (fired from Ticks) and attacks the players
            // solely by summoning map bosses. No frost volley, Ion Cannon, Ball Lightning or Decelerating
            // Projectiles are cast here.
            if (now < s.NucleusAttackAt) return;
            if (nucleusArmedAt < s.NucleusAttackAt)
            {
                nucleusArmedAt = s.NucleusAttackAt;
                nextSummon = now + 1.0;
                nextLargeBarrage = double.PositiveInfinity; // Maven-body phases only
            }
            if (now >= nextSummon)
            {
                nextSummon = now + 12;
                await AddSummonedBoss(player, s, centre);
            }
            return;
        }

        // Maven phase: the Nucleus is untouchable and uses orb skills from orbit.
        beamStartAt = 0;
        await CancelIonCannon();
        // The Brain Blast channel and its BlastAt stamp live in Ticks; no rotation skills while it runs.
        if (s.BlastRunning) return;
        blastCast = false;
        if (s.NucleusDone) return;

        // Maven bars: while the Nucleus rides the orbit it uses Ball Lightning, Decelerating Projectiles, the Ion
        // Cannon from the second Maven bar on, the Large Projectile Barrage and the frost volley (its 16 orbs ride
        // the two arena tracks).
        // Five big slow lightning balls (11728): only while the Maven body is the one being fought; 20 s cooldown,
        // 5 shots 0.8 s apart, each re-aimed at the player's live position (BossMoves release, orderedAim null).
        if (double.IsPositiveInfinity(nextLargeBarrage) || nextLargeBarrage <= 0) nextLargeBarrage = now + 4.0;
        if (now >= nextLargeBarrage)
        {
            nextLargeBarrage = now + 20;
            ShootLargeBarrage(target);
            return;
        }
        if (now >= nextBall)
        {
            nextBall = now + 8.5;
            ShootBlip(target, AtlasBosses.BrainProjBlastCastEffect, 4);
            return;
        }
        if (now >= nextDecel)
        {
            nextDecel = now + 20; // video observation: Decelerating Projectiles about every 20 s
            ShootBlip(target, AtlasBosses.BrainDecelProjEffect, 4);
            return;
        }
        if (s.MavenBar >= 1 && now >= nextIon)
        {
            nextIon = now + 16;
            await StartIonCannon(target, centre, playerAt, now);
            return;
        }
        if (now >= nextFrostVolley)
        {
            nextFrostVolley = now + MavenEncounter.FrostVolleyIntervalSeconds;
            await StartFrostVolley(target, centre, s, now);
        }
    }

    /// <summary>One of the Maven's map bosses joins the Nucleus phase: at most three at once, from a fixed pool,
    /// spawned Rare so they do not raise a second boss life bar.</summary>
    async Task AddSummonedBoss(Player player, MavenEncounter.Sync s, (int X, int Y) centre)
    {
        if (s.Adds.Count >= 3) return;
        string[] pool =
        [
            "Metadata/Monsters/Kaom/KaomMapBoss",
            "Metadata/Monsters/Goatman/GoatmanLeapSlamMapBoss",
            "Metadata/Monsters/GhostPirates/GhostPirateMapBoss1",
            "Metadata/Monsters/DemonFourLegged/BossFourLeggedDemonUniqueMap",
            "Metadata/Monsters/Bandits/FrostfireMageMapBoss",
        ];
        string variant = pool[AreaRng(player).Next(pool.Length)];
        if (Monsters.Find(variant) is not { Supported: true } v) return;
        double a = AreaRng(player).NextDouble() * Math.Tau;
        var at = player.Layout.Near((centre.X + (int)(Math.Cos(a) * 34), centre.Y + (int)(Math.Sin(a) * 34)));
        // Rare, not Unique: a Unique spawn raises a boss life bar of its own, and three summoned map bosses would
        // stack three extra bars beside the Maven's (live 2026-12-15, the arena showed 3 bars).
        uint aid = await SpawnMonster(player, v, boss.Level, MonsterRarity.Rare, at.X, at.Y, log: true,
            owned: (_, m) => { m.NoRewards = true; m.Aggro = !MavenDebug.Read().PlayerGod; m.ExcludedFromRemaining = true; });
        if (aid != 0) s.Adds.Add(aid);
    }

    async Task RunBrainTestSkill(Player player, double now, (int X, int Y) centre, (int X, int Y) playerAt,
        MavenEncounter.Sync s, MavenDebug.SkillRequest request)
    {
        string skill = MavenDebug.Normalize(request.Skill) ?? "";
        Console.WriteLine($"[MavenDebug] request {request.Id}: brain/{skill}");
        switch (skill)
        {
            case "ball": case "ball-lightning":
                ShootBlip(player, AtlasBosses.BrainProjBlastCastEffect, 4);
                break;
            case "large-barrage":
                ShootLargeBarrage(player);
                break;
            case "small-barrage":
                ShootBlip(player, AtlasBosses.BrainSmallBarrageCastEffect, 1);
                break;
            case "decel": case "decelerating-projectiles":
                ShootBlip(player, AtlasBosses.BrainDecelProjEffect, 4);
                break;
            case "ion": case "ion-cannon":
                await StartIonCannon(player, centre, playerAt, now);
                break;
            case "blast": case "brain-blast":
                s.BlastRunning = true;
                s.BlastHit = false;
                s.BlastStart = now;
                s.BlastAt = now + MavenEncounter.BlastSeconds;
                brainAtCentre = false;
                // Debug entry: the ring halt, platform opening and golden markers land through MavenFight.Ticks and
                // FlashSafePlatforms on the same state as the real Intermission.
                break;
            case "beams": case "brain-beams":
                s.NucleusActive = true;
                s.NucleusDone = false;
                s.NucleusBar = Math.Clamp(s.NucleusBar, 0, 2);
                brainAtCentre = false;
                break;
            case "volatiles": case "volatile-orbs":
                // One full volley layout (16 slots around the arena, base angle 0): even slots land on the outer
                // track, odd slots on the inner track.
                for (int i = 0; i < MavenEncounter.FrostVolleyProjectiles; i++)
                {
                    double a = i * Math.Tau / MavenEncounter.FrostVolleyProjectiles;
                    await SpawnFrostOrb(player, s, centre,
                        (centre.X + (int)Math.Round(Math.Cos(a) * MavenEncounter.OrbOuterTrackRadius),
                            centre.Y + (int)Math.Round(Math.Sin(a) * MavenEncounter.OrbOuterTrackRadius)));
                }
                break;
            case "frost-volley":
                await StartFrostVolley(player, centre, s, now);
                break;
            default:
                await Announce($"MavenDebug: unknown brain skill '{skill}'.");
                Console.WriteLine($"[MavenDebug] unknown brain skill '{skill}'");
                break;
        }
    }

    // Ion Cannon ("Death made real.", 11724): the live reference shows several parallel pink wide beams radiating
    // from the Nucleus across the whole arena, a huge blue fire burst at the far side, then a purple storm afterglow.
    // Damage card (level 84): 469-704 physical plus 7665-11497 of each element, 5% elemental penetration (20% at 85,
    // about +7% damage), always ignite/shock/freeze, cannot be blocked/suppressed/evaded. GE 11724 CastTime 6000.
    // The beam AO (rectangle_beam2) fires its full-length burst at t=1.7, so spawning it 4.3 s into the 6 s cast puts
    // the visual fire exactly on the cast end where the damage lands.
    const double IonCastSeconds = 6.0, IonBeamLeadSeconds = 4.3, IonBeamBurstSeconds = 1.7;
    static DamagePacket IonDamage(bool higher)
    {
        double scale = higher ? 1.07 : 1.0;
        DamageRange R(int min, int max) => new((int)Math.Round(min * scale), (int)Math.Round(max * scale));
        return DamagePacket.Of(DamageType.Physical, R(469, 704))
            .Add(DamageType.Fire, R(7665, 11497))
            .Add(DamageType.Cold, R(7665, 11497))
            .Add(DamageType.Lightning, R(7665, 11497));
    }

    // Brain Charge Beam ("Maven's Punishment" rotating beams, 11723): reference card (level 84) 30 hits/s, each hit
    // 13-19 physical plus 207-310 of each element, 5% elemental penetration; 85: about +7% and 20% penetration.
    static DamagePacket BrainBeamDamage(bool higher)
    {
        double scale = higher ? 1.07 : 1.0;
        DamageRange R(int min, int max) => new((int)Math.Round(min * scale), (int)Math.Round(max * scale));
        return DamagePacket.Of(DamageType.Physical, R(13, 19))
            .Add(DamageType.Fire, R(207, 310))
            .Add(DamageType.Cold, R(207, 310))
            .Add(DamageType.Lightning, R(207, 310));
    }

    async Task StartIonCannon(Player player, (int X, int Y) centre, (int X, int Y) playerAt, double now)
    {
        CastBlip(player, AtlasBosses.BrainIonCannonEffect, 11); // ion_cannon_01 (6 s charge on the brain)
        // The beams radiate from the Nucleus itself (live frames: parallel wide bands leaving the brain), aimed so the
        // selected target stays inside the swept band. The rectbeam2 mesh spans 2600 units along the aimed
        // direction, so no endpoint cell is tracked.
        ionOrigin = boss.Walk.Position(now);
        ionAngle = Math.Atan2(playerAt.Y - ionOrigin.Y, playerAt.X - ionOrigin.X);
        ionBeamAlive = false;
        ionBeamFxAt = now + IonBeamLeadSeconds; // spawn 4.3 s in so the clip's t=1.7 s burst lands on the cast end
        ionBeamUntil = now + IonCastSeconds + 1.2;               // aftermath stays 1.2 s past the burst
        ionActive = true;
        ionHitAt = now + IonCastSeconds;
        await Announce("Death made real.");
    }

    /// <summary>Spawns one full-arena rectbeam2 parallel to <paramref name="angle"/>. Every beam shares the same
    /// rotation — angular offsets made a cone, while the reference shows a rectangular group — and is instead
    /// translated perpendicular to the beam direction by <paramref name="lateralCells"/>, so the lines stay parallel
    /// for their whole length (video-measured: ~2.4 cell gaps between beams, ~8.6 cell core width).</summary>
    async Task SpawnIonBeam(Player player, double now, double angle, float lateralCells, float scale = 1)
    {
        // The beam mesh spans 2600 units one way from its origin (rectbeam2 sockets), so place the object near the
        // Nucleus and let the mesh cross the arena; rotation uses the native Positioned convention.
        float rotation = (float)(angle + Math.PI / 2);
        var at = ((int)Math.Round(ionOrigin.X - Math.Sin(angle) * lateralCells),
            (int)Math.Round(ionOrigin.Y + Math.Cos(angle) * lateralCells));
        uint fx = await Effect(player, at, IonBeamArt, IonBeamBurstSeconds + 1.5, scale, rotation);
        ionBeams.Add(fx);
        await All(InstanceProtocol.AnimationUpdate(fx, 0, 1, 1)); // `once`
    }

    async Task TickIonCannon(Player player, double now)
    {
        // Cleanup stays independent of hit admission: ionActive turns false at the hit, but the beam art still
        // lives until ionBeamUntil, so the method must keep ticking while either flag is set.
        if (!ionActive && !ionBeamAlive) return;
        if (ionActive && !ionBeamAlive && now >= ionBeamFxAt)
        {
            ionBeamAlive = true;
            // One full-width central beam plus two narrower parallels at ±2.5 cells: same rotation, perpendicular
            // offsets only — a rectangular band, not a fan.
            await SpawnIonBeam(player, now, ionAngle, 0, 1.0f);
            await SpawnIonBeam(player, now, ionAngle, 2.5f, 0.8f);
            await SpawnIonBeam(player, now, ionAngle, -2.5f, 0.8f);
        }
        if (ionBeamAlive && now >= ionBeamUntil)
        {
            ionBeamAlive = false;
            foreach (var beam in ionBeams) await RemoveEffect(beam);
            ionBeams.Clear();
        }
        if (!ionActive || now < ionHitAt) return;
        ionActive = false;
        var higher = sync?.Uber == true || boss.Level >= 85;
        var attack = new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.BrainIonCannonEffect), 1.0, 45, IonDamage(higher))
        {
            Spell = true, Scripted = true, NoContact = true, CannotBeBlockedDodgedOrSuppressed = true,
            CannotBeEvaded = true, Ailments = AlwaysAilments,
            ElementalPenetrationPct = higher ? 20 : 5,
        };
        // Rectangular band, matching the three-beam visual group: ±2.5 cell offsets plus the beam's own ~3.7 cell
        // width leaves a ±5 cell half-width that stays constant along the whole beam (no cone).
        const double HalfWidth = 5.0;
        foreach (var peer in Watchers())
        {
            var pos = peer.Walk.Position(now);
            double dx = pos.X - ionOrigin.X, dy = pos.Y - ionOrigin.Y;
            double along = dx * Math.Cos(ionAngle) + dy * Math.Sin(ionAngle);
            double perp = Math.Abs(-dx * Math.Sin(ionAngle) + dy * Math.Cos(ionAngle));
            if (along > 0 && perp <= HalfWidth)
                await HitTraced(peer, attack, ionOrigin);
        }
    }

    async Task CancelIonCannon()
    {
        if (!ionActive && !ionBeamAlive) return;
        ionActive = false;
        if (ionBeamAlive)
        {
            ionBeamAlive = false;
            foreach (var beam in ionBeams) await RemoveEffect(beam);
            ionBeams.Clear();
        }
    }

    /// <summary>The Nucleus' frost volley (11729 MavenBrainSmallProjectileBarrage): a cold projectile with
    /// <c>always_pierce</c> (the video's "unblockable frost projectiles"). The brain plays its 4 s SpellProjectile
    /// clip (epic_barrage_01) and fires 16 shots evenly spread around the arena, 0.15 s apart (dev spacing): even
    /// slots aim at the outer track and odd slots at the inner track. Each shot flies to the arena edge (piercing a
    /// player on the way for a small cold hit + chill) and leaves an orb where it ends at the edge
    /// (ProjectileHostile's end hook -> MavenEncounter.QueueFrostOrbAt).</summary>
    async Task StartFrostVolley(Player target, (int X, int Y) centre, MavenEncounter.Sync s, double now)
    {
        var debug = MavenDebug.Read();
        int n = MavenEncounter.FrostVolleyProjectiles;
        // The 16 slots are spread evenly around the arena; a random base angle turns each volley's layout. Even
        // slots ride the outer track, odd slots the inner track.
        double baseAngle = AreaRng(target).NextDouble() * Math.Tau;
        s.FrostVolleyBaseAngle = baseAngle;
        // Collapse Volatiles trigger: once every shot of this volley has landed, the Maven body wakes all orbs.
        s.FrostVolleyShotsInFlight = n;
        s.FrostVolleyAwakenPending = true;
        if (debug.Trace)
            Console.WriteLine($"[MavenBrain] frost volley: {n} shots around the arena, base={baseAngle:0.000} t={now:0.000}");
        // Range keeps the shot flying past its aim to the terrain's blocked cells, so its end is at the arena edge.
        var attack = Attack(target, AtlasBosses.BrainSmallBarrageCastEffect) with { Range = 140 };
        if (debug.PlayerGod) attack = attack with { NoPlayerDamage = true };
        var shot = AtlasBosses.BrainSmallShot;
        var cast = attack with { NoContact = true, Damage = DamagePacket.Empty, Projectile = null };
        SwingWith(target, cast, AtlasBosses.BrainSmallBarrageCastEffect,
            actionStarted: (started, duration, sequence, generation) =>
            {
                SendAfter(target, 0.01, async () =>
                {
                    if (!boss.Dead && boss.ActionGeneration == generation) await PlayBrainClip(1); // epic_barrage_01
                });
                for (int i = 0; i < n; i++)
                {
                    double a = baseAngle + i * Math.Tau / n;
                    int radius = i % 2 == 0 ? MavenEncounter.OrbOuterTrackRadius : MavenEncounter.OrbInnerTrackRadius;
                    (int X, int Y) aim = (centre.X + (int)Math.Round(Math.Cos(a) * radius),
                        centre.Y + (int)Math.Round(Math.Sin(a) * radius));
                    double releaseAt = started + MavenEncounter.FrostVolleyFirstShotSeconds
                        + i * MavenEncounter.FrostVolleyShotInterval;
                    LaunchMonsterProjectile(target, id, boss, attack, shot, generation, aim, releaseAt, sequence);
                }
            });
    }

    async Task SpawnFrostOrb(Player player, MavenEncounter.Sync s, (int X, int Y) centre, (int X, int Y) landing)
    {
        if (s.Orbs.Count >= MavenEncounter.OrbMaxCount) return;
        if (Monsters.Find(MavenNucleus.OrbVariety) is not { Supported: true } v) return;
        // The landing cell only gives the direction: the orb snaps onto the nearest of the volley's evenly spaced
        // slots (even slots on the outer track, odd slots on the inner track), so the orbs are evenly spread.
        int n = MavenEncounter.FrostVolleyProjectiles;
        double theta = Math.Atan2(landing.Y - centre.Y, landing.X - centre.X);
        int slot = (((int)Math.Round((theta - s.FrostVolleyBaseAngle) / Math.Tau * n) % n) + n) % n;
        double angle = s.FrostVolleyBaseAngle + slot * Math.Tau / n;
        bool outer = slot % 2 == 0;
        int radius = outer ? MavenEncounter.OrbOuterTrackRadius : MavenEncounter.OrbInnerTrackRadius;
        // Exact track cell: the orbs ride outside the walkable floor, so snapping to a walkable cell (Layout.Near)
        // would pull the outer track inward onto the floor edge. Established keeps the exact cell.
        var cell = (X: centre.X + (int)Math.Round(Math.Cos(angle) * radius),
            Y: centre.Y + (int)Math.Round(Math.Sin(angle) * radius));
        uint oid = 0;
        // Scripted: the orb monster runs no AI of its own (it neither chases nor uses its own explode skill);
        // TickOrbs drives its track slide and its approach detonation.
        await SpawnMonster(player, v, boss.Level, MonsterRarity.Normal, cell.X, cell.Y, log: true,
            scripted: true, placement: MonsterPlacement.Established,
            owned: (_, m) =>
            {
                m.NoRewards = true; m.Aggro = false;
                m.ExcludedFromRemaining = true; oid = m.ObjectId;
            });
        if (oid == 0) return;
        s.Orbs[oid] = new MavenEncounter.OrbState { Id = oid, Angle = angle, OuterTrack = outer };
        if (MavenDebug.Read().Trace)
            Console.WriteLine($"[MavenOrb] spawned 0x{oid:x} at {cell} track={(outer ? "outer" : "inner")} angle={angle:0.000}");
    }

    /// <summary>Volatile Orb state machine (the video's frost orbs): 16 orbs ride two concentric tracks evenly spread
    /// — the outer track clockwise, the inner track counter-clockwise, both at the arena rings' angular speed
    /// (OrbitAngularSpeed). An orb never chases: when a player comes within OrbContactRadius it stops where it is
    /// and explodes OrbDetonationDelay (1 s) later for cold + chill with the level's elemental penetration (5 % at
    /// 84, 20 % at 85). There is no time limit: an orb lives until it explodes or the fight clears it.</summary>
    async Task TickOrbs(Player player, double now, (int X, int Y) centre, MavenEncounter.Sync s)
    {
        // Frost volley projectiles that reached the arena edge leave an orb there.
        if (s.PendingFrostOrbs.Count > 0)
        {
            foreach (var (x, y) in s.PendingFrostOrbs.ToArray())
            {
                s.PendingFrostOrbs.Remove((x, y));
                if (MavenEncounter.Dist((x, y), centre) < MavenEncounter.OrbEdgeMinRadius) continue;
                await SpawnFrostOrb(player, s, centre, (x, y));
            }
            MavenEncounter.Save(player);
        }
        // The volley has fully landed: with any orb left on the field (the new ones included) the Maven body casts
        // "Mine!" and wakes them all; with no orb on the field nothing is cast.
        if (s.FrostVolleyAwakenPending && s.FrostVolleyShotsInFlight <= 0 && s.PendingFrostOrbs.Count == 0)
        {
            s.FrostVolleyAwakenPending = false;
            if (s.Orbs.Count > 0) s.AwakenRequested = true;
        }
        if (s.Orbs.Count == 0) return;

        bool god = MavenDebug.Read().PlayerGod;
        bool higher = (sync?.Uber == true) || boss.Level >= 85;
        double seconds = 0;
        if (now >= nextOrbStep)
        {
            seconds = Math.Clamp(now - orbStepAt, 0.05, 0.5);
            orbStepAt = now;
            nextOrbStep = now + OrbStepSeconds;
        }

        List<uint>? gone = null;
        var foes = Watchers();
        // Snapshot across the awaits below: ClearOrbs or a re-entrant tick can mutate s.Orbs while a send is
        // awaited. Membership is re-checked before every mutation so a cleared/finished orb is left alone.
        foreach (var (oid, orbState) in s.Orbs.ToArray())
        {
            if (!s.Orbs.TryGetValue(oid, out var liveOrb) || !ReferenceEquals(liveOrb, orbState)) continue;
            if (!player.Area.Monsters.TryGetValue(oid, out var orb) || orb.Dead || orb.Life == 0)
            {
                (gone ??= []).Add(oid);
                continue;
            }
            uint wantClip = orbState.Lightning ? MavenEncounter.OrbEnragedClip : MavenEncounter.OrbIdleClip;
            if (orbState.ClipSent != wantClip)
            {
                orbState.ClipSent = wantClip;
                foreach (var peer in Present())
                    await Send(peer, InstanceProtocol.AnimationUpdate(oid, 0, wantClip, 1),
                        $"0x1b2 frost orb {oid:x} clip {wantClip}");
            }
            var at = orb.Walk.Position(now);

            if (orbState.Phase == MavenEncounter.OrbPhase.Detonating)
            {
                if (now < orbState.DetonateAt) continue;
                if (!god)
                {
                    // Cold (frost orb): dev values 2600-3900 with a chill (the 11757/11759 stat sets expose no
                    // resolved numbers). Lightning (woken "Mine!" chaser): reference card 84 = 7908-11863 lightning,
                    // 5% penetration; 85 about +7% (8462-12693) and 20% penetration; no ailments (cannot shock).
                    var boom = orbState.Lightning
                        ? (higher ? DamagePacket.Of(DamageType.Lightning, new DamageRange(8462, 12693))
                            : DamagePacket.Of(DamageType.Lightning, new DamageRange(7908, 11863)))
                        : DamagePacket.Of(DamageType.Cold, new DamageRange(2600, 3900));
                    var attack = new MonsterAttack(
                        AtlasBosses.Skill(Variety, AtlasBosses.BrainSmallBarrageCastEffect), 1.0, 45, boom)
                    {
                        Spell = true, Scripted = true, NoContact = true,
                        Ailments = NeverAilments,
                        ElementalPenetrationPct = higher ? 20 : 5,
                    };
                    foreach (var peer in foes)
                        if (Distance(orbState.BlastAt, peer.Walk.Position(now)) <= MavenEncounter.OrbExplosionRadius)
                            await HitTraced(peer, attack, orbState.BlastAt);
                }
                await Effect(player, orbState.BlastAt,
                    Art + (orbState.Lightning ? "projectiles/enraged_volatile_explode.ao" : "projectiles/volatile_explode.ao"),
                    1.2, 1.4f);
                await CampaignBossHelpers.RetireMonsters(player, [oid]);
                if (s.Orbs.TryGetValue(oid, out var still) && ReferenceEquals(still, orbState))
                    (gone ??= []).Add(oid);
                if (MavenDebug.Read().Trace)
                    Console.WriteLine($"[MavenOrb] detonated 0x{oid:x} at {orbState.BlastAt} lightning={orbState.Lightning}");
                continue;
            }

            double contact = orbState.Lightning
                ? MavenEncounter.LightningOrbContactRadius
                : (orbState.OuterTrack ? MavenEncounter.OrbOuterContactRadius : MavenEncounter.OrbContactRadius);
            var target = foes.MinBy(p => Distance(at, p.Walk.Position(now)));
            if (target is not null && Distance(at, target.Walk.Position(now)) <= contact)
            {
                // Armed: the orb stops where it is (no slide is sent while it is armed) and explodes
                // OrbDetonationDelay later at this cell.
                orbState.Phase = MavenEncounter.OrbPhase.Detonating;
                orbState.BlastAt = at;
                orbState.DetonateAt = now + (orbState.Lightning
                    ? MavenEncounter.LightningOrbDetonationDelay : MavenEncounter.OrbDetonationDelay);
                MavenEncounter.Save(player);
                continue;
            }
            if (seconds <= 0) continue;

            if (orbState.Lightning)
            {
                // Woken chaser: home on the nearest player, fast to slow over LightningOrbChaseSeconds; terrain never
                // blocks it, so the player kites it in circles until the 5 s window runs out.
                double elapsed = now - orbState.ChaseStarted;
                if (elapsed >= MavenEncounter.LightningOrbChaseSeconds)
                {
                    // The 5 s chase window ran out: the orb self-destructs where it is (the same lightning blast).
                    orbState.Phase = MavenEncounter.OrbPhase.Detonating;
                    orbState.BlastAt = at;
                    orbState.DetonateAt = now;
                    MavenEncounter.Save(player);
                    continue;
                }
                if (target is not null)
                {
                    double progress = Math.Clamp(elapsed / MavenEncounter.LightningOrbChaseSeconds, 0, 1);
                    double speed = MavenEncounter.LightningOrbChaseStartSpeed
                        + (MavenEncounter.LightningOrbChaseEndSpeed - MavenEncounter.LightningOrbChaseStartSpeed) * progress;
                    var dest = target.Walk.Position(now);
                    int dx = dest.X - at.X, dy = dest.Y - at.Y;
                    double len = Math.Sqrt((double)dx * dx + (double)dy * dy);
                    if (len > 1e-3)
                    {
                        double step = Math.Min(len, speed * seconds);
                        var chaseTo = (X: at.X + (int)Math.Round(dx / len * step),
                            Y: at.Y + (int)Math.Round(dy / len * step));
                        if (chaseTo != at)
                        {
                            await SlideOrb(player, oid, orb, at, chaseTo, seconds, now);
                            if (!s.Orbs.TryGetValue(oid, out var chasing) || !ReferenceEquals(chasing, orbState))
                                continue;
                            // The move order's Run animation maps back to @Idle (the blue idle clip) on the client, so
                            // re-assert the purple enraged clip right after every slide or the orb turns blue again.
                            foreach (var peer in Present())
                                await Send(peer, InstanceProtocol.AnimationUpdate(oid, 0, MavenEncounter.OrbEnragedClip, 1),
                                    $"0x1b2 frost orb {oid:x} enraged clip");
                        }
                    }
                }
                continue;
            }

            // Two concentric tracks at the arena rings' speed: the outer track turns clockwise (the screen math
            // angle grows), the inner track counter-clockwise (it shrinks).
            double direction = orbState.OuterTrack ? 1 : -1;
            orbState.Angle += direction * MavenEncounter.OrbTrackAngularSpeed * seconds;
            int trackRadius = orbState.OuterTrack
                ? MavenEncounter.OrbOuterTrackRadius : MavenEncounter.OrbInnerTrackRadius;
            (int X, int Y) to = (centre.X + (int)Math.Round(Math.Cos(orbState.Angle) * trackRadius),
                centre.Y + (int)Math.Round(Math.Sin(orbState.Angle) * trackRadius));
            if (to != at)
            {
                // A cooled-down chaser may sit far off the rings: glide back toward its track point instead of
                // snapping across the arena in one 0.25 s step.
                double gap = MavenEncounter.Dist(at, to);
                if (gap > 4.0)
                {
                    double step = Math.Min(gap, 24.0 * seconds);
                    to = (at.X + (int)Math.Round((to.X - at.X) / gap * step),
                        at.Y + (int)Math.Round((to.Y - at.Y) / gap * step));
                }
                if (to != at) await SlideOrb(player, oid, orb, at, to, seconds, now);
            }
        }
        if (gone is not null)
        {
            foreach (uint oid in gone) s.Orbs.Remove(oid);
            MavenEncounter.Save(player);
        }
    }

    async Task SlideOrb(Player player, uint oid, SpawnedMonster orb, (int X, int Y) from, (int X, int Y) to,
        double seconds, double now)
    {
        orb.Walk.SlideToRoundedCell(from, to, seconds, now);
        await SendWorldRecord(player, oid, InstanceProtocol.MoveTo(oid, to.X, to.Y, (float)seconds,
            InstanceProtocol.FollowTerrain), null);
        if (MavenDebug.Read().Trace)
            Console.WriteLine($"[MavenOrb] slide 0x{oid:x} {from}->{to} in {seconds:0.00}s");
    }

    protected override async Task Intermission(Player player, double now)
    {
        var s = Sync(player);
        boss.DamageImmune = true;
        if (s.NucleusActive && !s.NucleusDone)
        {
            // Reached the bar's end (66%/33%): ask the Maven controller to end the phase.
            s.NucleusDone = true;
            await MavenEncounter.ClearOrbs(player, s);
            if (s.Adds.Count > 0)
            {
                await CampaignBossHelpers.RetireMonsters(player, s.Adds.ToArray());
                s.Adds.Clear();
            }
            s.PendingWells.Clear();
            MavenEncounter.Save(player);
        }
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        // Do not mark the Nucleus bar done here: an abort outside the normal life-gate hold (e.g. no watchers)
        // would skip the rest of the bar. The gate re-enters Intermission on resume and marks it then.
        return Task.CompletedTask;
    }

    protected override bool HoldsIntermissionWithoutWatchers => true;

    protected override async Task OnCleanup(Player player)
    {
        await CancelIonCannon();
        if (beamFxA != 0) { await RemoveEffect(beamFxA); beamFxA = 0; }
        if (beamFxB != 0) { await RemoveEffect(beamFxB); beamFxB = 0; }
        var s = MavenEncounter.For(player);
        if (s is not null)
        {
            if (s.Adds.Count > 0)
            {
                await CampaignBossHelpers.RetireMonsters(player, s.Adds.ToArray());
                s.Adds.Clear();
            }
            await MavenEncounter.ClearOrbs(player, s);
            s.PendingWells.Clear();
        }
    }
}
