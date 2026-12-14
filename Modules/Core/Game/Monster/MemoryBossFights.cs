using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// Incarnation of Neglect (<c>IgnoranceBoss</c> / <c>IgnoranceBossUBER</c> in <c>MapWorldsMemoryBoss2*</c>):
/// accelerating cold/lightning projectiles, Ice Nova Slam, Big Blast, Skyfall meteor strikes, and phase shields with
/// sweeping cold &amp; lightning beams.
/// </summary>
sealed class NeglectFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/memories_zana/neglect/";
    const string ShieldFx = Art + "statue_shield.ao";
    const string IceWaveArt = Art + "ice_wave_primary.ao";
    const string LargeMarkerArt = Art + "large_marker.ao";
    const string LargeAoeArt = Art + "large_aoe.ao";
    const string SkyFallArt = Art + "meteor_drop.ao";
    internal const double SkyFallFlight = 1.95;
    sealed record SkyFall(double ShowAt, (int X, int Y) At, bool Shown = false);
    const double BeamWidth = 4;
    const double BeamTrackingDelay = .35, BeamLockDelay = .95, BeamFireDelay = 1.4;

    protected override string Name => "[IncarnationOfNeglect]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => ShieldFx;
    protected override string ShieldOffArt => IceWaveArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextProj, nextNova, nextBigBlast, nextBeam, nextChase, nextSkyFall;
    readonly List<SkyFall> skyFalls = [];
    int? skyFallWindup;
    double nextDodge;
    int dodgeChoice;
    (int Action, double Ends, (int X, int Y) Facing, (int X, int Y) End)? dodge;
    static readonly int[] DodgeCycle = [AtlasBosses.NeglectDodgeBackward, AtlasBosses.NeglectDodgeLeft,
        AtlasBosses.NeglectDodgeForward, AtlasBosses.NeglectDodgeRight];
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    int waves;
    double waveAt;
    readonly List<ArenaBeam> beams = [];

    internal sealed class BeamAim((int X, int Y) initial, double start)
    {
        public (int X, int Y) At { get; private set; } = initial;
        public double TrackAt => start + BeamTrackingDelay;
        public double LockAt => start + BeamLockDelay;
        public bool Locked { get; private set; }

        public void Update(double now, Func<double, (int X, int Y)>? target)
        {
            if (Locked || now < TrackAt) return;
            if (target is not null) At = target(Math.Min(now, LockAt));
            Locked = now >= LockAt;
        }
    }

    sealed record ArenaBeam(Player Target, BeamAim Aim, (int X, int Y) Source, uint SourceObject,
        uint Visual, bool Cold, double FireAt, MonsterAttack Attack)
    {
        public bool LinkedToTarget { get; set; }
        public bool LockShown { get; set; }

        public BeamEffectObject VisualAt(ushort row, uint target = 0) =>
            new(Source.X, Source.Y, SourceObject, Aim.At.X * BeamEffectObject.WorldPerCell,
                Aim.At.Y * BeamEffectObject.WorldPerCell, target, row);
    }

    protected override async Task Ticks(Player player, double now)
    {
        if (dodge is { } cancelled && cancelled.Action != boss.ActionGeneration) dodge = null;
        if (dodge is { } slide && now >= slide.Ends)
        {
            dodge = null;
            // Finish at the cell sent in the dodge order even if a previous walk stopped mid-slide.
            boss.Walk.Teleport(slide.End.X, slide.End.Y, now);
            boss.Walk.Face((0, 0), slide.Facing);
        }

        // Once the first warning drops the pattern runs independently of the next boss action.
        if (skyFallWindup is int cast && cast != boss.ActionGeneration)
        {
            skyFalls.Clear();
            skyFallWindup = null;
        }
        for (int i = skyFalls.Count - 1; i >= 0; i--)
        {
            var fall = skyFalls[i];
            if (now < fall.ShowAt) continue;
            if (!fall.Shown)
            {
                skyFallWindup = null;
                await Effect(player, fall.At, SkyFallArt, SkyFallFlight + .65);
                skyFalls[i] = fall with { ShowAt = now + SkyFallFlight, Shown = true };
                continue;
            }
            skyFalls.RemoveAt(i);
            int skill = AtlasBosses.IsNeglectUber(Variety) ? AtlasBosses.NeglectSkyFallUberHitEffect : AtlasBosses.NeglectSkyFallHitEffect;
            var impact = AtlasBosses.MemorySpell(player, boss, skill);
            double radius = (ClientTables.TableOrNull("GeometryAttack")?.Row(1178)?.Int("__col6") ?? 15)
                * boss.Effects.AreaScaleFactor;
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), fall.At) <= radius)
                    await Hit(peer, impact, fall.At);
        }

        foreach (var beam in beams.ToArray())
        {
            var target = beam.Target;
            bool targetPresent = !target.Closed && !target.LeavingArea && target.PlayerLife > 0
                && ReferenceEquals(target.Area, player.Area);
            beam.Aim.Update(now, targetPresent ? target.Walk.Position : null);
            ushort preview = beam.Cold ? (ushort)597 : (ushort)596;
            if (beam.Aim.Locked && !beam.LockShown)
            {
                beam.LockShown = true;
                await All(InstanceEntities.BeamUpdate(beam.Visual, beam.VisualAt(preview)));
            }
            else if (!beam.Aim.Locked && now >= beam.Aim.TrackAt
                && targetPresent != beam.LinkedToTarget)
            {
                beam.LinkedToTarget = targetPresent;
                await All(InstanceEntities.BeamUpdate(beam.Visual, beam.VisualAt(preview, targetPresent ? target.Id : 0)));
            }
            if (now < beam.FireAt) continue;
            beams.Remove(beam);
            await All(InstanceEntities.BeamUpdate(beam.Visual, beam.VisualAt(beam.Cold ? (ushort)613 : (ushort)612)));
            foreach (var peer in Watchers())
                if (BeamCovers(peer.Walk.Position(now), beam.Source, beam.Aim.At))
                    await Hit(peer, beam.Attack, beam.Source);
        }
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.6, 1.4f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (now >= nextDodge && distance <= 42)
        {
            nextDodge = now + 9;
            if (await TryDodge(player, now, pos)) return;
        }

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Swing(player, AtlasBosses.BossMeleeEffect);
            return;
        }
        if (now >= nextBeam && distance <= 55)
        {
            nextBeam = now + 11;
            bool cold = AreaRng(player).Next(2) == 0;
            int cast = cold ? AtlasBosses.NeglectLaserBeam2Effect : AtlasBosses.NeglectLaserBeamEffect;
            SwingWith(player, Attack(player, cast) with { Damage = DamagePacket.Empty }, cast);
            await StartBeam(player, target, now, cold, pos);
            return;
        }
        if (now >= nextNova && distance <= 26)
        {
            nextNova = now + 12;
            var nova = Attack(player, AtlasBosses.NeglectIceNovaSlamEffect);
            Swing(player, AtlasBosses.NeglectIceNovaSlamEffect);
            await Effect(player, pos, IceWaveArt, 2.0, 1.6f);
            pending.Add((now + 1.1, pos, 18, nova with { Damage = nova.Damage.Scale(1.35) }, IceWaveArt));
            return;
        }
        if (now >= nextSkyFall && distance <= 72)
        {
            nextSkyFall = now + 17;
            int cast = AtlasBosses.IsNeglectUber(Variety) ? AtlasBosses.NeglectSkyFallUberEffect : AtlasBosses.NeglectSkyFallEffect;
            SwingWith(target, Attack(player, cast) with { Damage = DamagePacket.Empty, NoContact = true }, cast);
            skyFallWindup = boss.ActionGeneration;
            var pattern = ClientTables.TableOrNull("GeometryTrigger")?.Row(449);
            double span = (pattern?.Int("__col4") ?? 7000) / 1000d;
            int count = Math.Clamp(pattern?.Int("__col3") ?? 14, 2, 32);
            double outer = pattern?.Int("__col7") ?? 72;
            double inner = pattern?.Int("__col6") ?? 4;
            double rotation = AreaRng(player).NextDouble() * Math.Tau;
            var cells = new HashSet<(int X, int Y)>();
            for (int i = 0; i < count; i++)
            {
                var at = player.Layout.Near(SkyFallCell(playerAt, i, count, inner, outer, rotation));
                if (cells.Add(at)) skyFalls.Add(new(now + .45 + span * i / count, at));
            }
            return;
        }
        if (now >= nextBigBlast)
        {
            nextBigBlast = now + 15;
            var blast = Attack(player, AtlasBosses.NeglectBigBlastEffect);
            Swing(player, AtlasBosses.NeglectBigBlastEffect);
            await Effect(player, playerAt, LargeMarkerArt, 1.6, 1.5f);
            pending.Add((now + 1.5, playerAt, 14, blast with { Damage = blast.Damage.Scale(1.6) }, LargeAoeArt));
            return;
        }
        if (now >= nextProj)
        {
            nextProj = now + 6.5;
            Swing(player, AtlasBosses.NeglectAccelProjEffect);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            waves = 0;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            Swing(player, AtlasBosses.NeglectSpawnLasersEffect);
            waveAt = now + 1.4;
            busyUntil = now + 1.4;
            return;
        }
        if (now < waveAt) return;
        if (waves >= 3)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
            nextProj = now + 2;
            busyUntil = now + 1;
            return;
        }
        waves++;
        foreach (var peer in Watchers())
            await StartBeam(player, peer, now, (waves & 1) != 0, Stage(player));
        waveAt = now + 2.0;
        busyUntil = now + 1.6;
    }

    async Task<bool> TryDodge(Player player, double now, (int X, int Y) from)
    {
        const double seconds = .65;
        int effect = DodgeCycle[dodgeChoice++ % DodgeCycle.Length];
        var stats = GolemData.Skill(SkillsFor(player), effect, boss.Level).Stats;
        int direction = stats.GetValueOrDefault(Stat.MonsterDodgeDirection);
        int distance = Math.Max(0, stats.GetValueOrDefault(Stat.MonsterDodgeDistance));
        var facing = boss.Walk.Facing(now);
        if (facing == (0, 0)) facing = (0, -1);
        var end = from;
        for (int step = 1; step <= distance; step++)
        {
            var cell = ArenaHazards.DodgeCell(from, facing, direction, step);
            if (!player.Layout.WalkableFor(cell.X, cell.Y, 0)) break;
            end = cell;
        }
        if (end == from) return false;

        ++boss.ActionGeneration;
        boss.Walk.Slide(end.X, end.Y, seconds, now);
        dodge = (boss.ActionGeneration, now + seconds, facing, end);
        busyUntil = now + seconds;
        await All(InstanceProtocol.Orientation(id, MathF.Atan2(facing.X, -facing.Y), locked: false));
        await All(InstanceProtocol.ActionStarted(id, from.X, from.Y, end.X, end.Y,
            AtlasBosses.Skill(Variety, effect), player.Connection.LockstepClient ? boss.NextSequence() : player.NextActionSequence(),
            player.MonsterOrderFlags));
        return true;
    }

    internal static (int X, int Y) SkyFallCell((int X, int Y) around, int index, int count,
        double inner, double outer, double rotation)
    {
        if (index == 0) return around;
        double radius = inner + (outer - inner) * Math.Sqrt((double)index / count);
        double angle = rotation + index * Math.PI * (3 - Math.Sqrt(5));
        return (around.X + (int)Math.Round(radius * Math.Cos(angle)),
            around.Y + (int)Math.Round(radius * Math.Sin(angle)));
    }

    internal static bool BeamCovers((int X, int Y) player, (int X, int Y) source, (int X, int Y) aim) =>
        LineDistance(player, source, aim) <= BeamWidth;

    async Task StartBeam(Player player, Player target, double now, bool cold, (int X, int Y) centre)
    {
        var initial = target.Walk.Position(now);
        var source = player.Layout.Near((centre.X + (cold ? -12 : 12), centre.Y));
        double life = BeamFireDelay + .45;
        uint cube = await Effect(player, source, Art + (cold ? "cold_cube_conjure.ao" : "lightning_cube_conjure.ao"), life);
        uint visual = player.Instance.World.TakeObjectId();
        var attack = Attack(player, AtlasBosses.NeglectBeamDamageEffect);
        var damage = DamagePacket.Of(cold ? DamageType.Cold : DamageType.Lightning, attack.Damage.MinTotal, attack.Damage.MaxTotal);
        var beam = new ArenaBeam(target, new(initial, now), source, cube, visual, cold, now + BeamFireDelay,
            attack with { Damage = damage, Spell = true });
        beams.Add(beam);
        var link = beam.VisualAt(cold ? (ushort)597 : (ushort)596);
        effects.Add((visual, now + life));
        await All(InstanceEntities.CreateObject(visual, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), link.Blob()));
        await All(InstanceProtocol.EnterWakeZone(visual));
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0;
        foreach (var beam in beams.ToArray())
        {
            await RemoveEffect(beam.Visual);
            await RemoveEffect(beam.SourceObject);
        }
        beams.Clear();
    }

    protected override void OnStop()
    {
        beams.Clear();
        skyFalls.Clear();
        dodge = null;
    }
}

/// <summary>
/// Incarnation of Fear (<c>AngerBoss</c> / <c>AngerBossUBER</c> in <c>MapWorldsMemoryBoss1*</c>), its moves as poewiki
/// lists them. Every move plays the clip the client owns for it (<c>GrantedEffects.Animation</c> through
/// <c>PrisonerBoss.act</c>), so the client's own clip events draw its fissures, spear and beam:
/// <list type="bullet">
/// <item>intro (<see cref="MemoryArena"/>): Valdo's furnished study, young Zana's and Valdo's lines, and the cinematic in
/// which Valdo becomes the boss (see <see cref="Intro"/>);</item>
/// <item>Melee Swipe; Fist Slam "Acceptance!" (<c>groundslam_01</c>); Stomp "Vulnerable!" (<c>stomp_01</c>, Crush);
/// Staff Slam "Lingering pain!" (<c>spear_groundslam_01</c>, Burning Ground); Leap "Beware!" (<c>leapslam_01</c>);</item>
/// <item>Melee Combo "Fear!"/"Wrath!"/"Scar!" (<c>MDAngerFissureSlam</c>: <c>ice_groundpound_01</c>): three strikes,
/// each a fissure that homes on the player;</item>
/// <item>Create Orb Fire "Overwhelming terror!" (<c>GTZAngerSolarOrbNova*</c>: <c>regen_03</c>): up to three
/// <c>AngerBossOrbDaemon</c> orbs (<c>AngerBossSolarOrb.ot</c>, size 10) on the arena's edge markers, burning whoever
/// stands in them. <c>Daemon.act</c>: an orb rises with <c>Emerge</c> (<c>start</c>, out of the invisible
/// <c>pre_start</c>), locks (<c>ChangeToStance2</c>: <c>lock</c>) and shatters on its death in stance 2;</item>
/// <item>Spear Throw "Fear made her who she is." (<c>charged_spear_throw_01</c>): aims along a tracking line, then
/// throws; an orb behind a player who dodged it is destroyed;</item>
/// <item>Rapture Beam "Rupture of the mind!" (<c>AngerBossGigaBeam</c>: <c>tendril_attack_02</c>): charges, then a
/// fire beam that turns after the player with salvos in front of it.</item>
/// </list>
/// It speaks the <c>FearBoss_*</c> lines (NPCs 754) with its moves and <c>FearBoss_Death_1</c> when it dies.
/// It has no shielded phase.
/// </summary>
sealed class FearFight(uint id, SpawnedMonster boss, Player player) : MemoryBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/memories_zana/anger/";
    const string AimBeamArt = Art + "aim_beam.ao";
    const string CoreBeamArt = Art + "corebeam.ao";
    const string BurningGroundArt = Art + "burning_ground.ao";
    const string SolarOrbArt = Art + "solar_orb.ao";
    const string SolarPulseArt = Art + "solar_pulse.ao";
    const string NovaArt = Art + "nova.ao";
    const string FissureArt = Art + "fissure_crater.ao";

    const double IntroRange = 55;
    // The live fight keeps one or two orbs at the arena's edge (the video: one at 0:22, two by 0:36), never a field of them.
    const int MaxOrbs = 3;
    /// <summary>arena.arm's outer marker ring is about 60 cells from ArenaMiddle (206, 264); the four inner ones (18-29)
    /// would fill the fighting space.</summary>
    const double OrbMarkerMinRing = 45;
    const string OrbDaemon = "Metadata/Monsters/AtlasMemory/AngerBossOrbDaemon";
    const string OrbMarker = "Metadata/Monsters/AtlasMemories/AngerBoss/Objects/AngerBossSolarOrbsMarkers";
    const double OrbRadius = 10, OrbRingMin = 55, OrbRingMax = 62;
    const double BurningGroundSeconds = 9, BurningGroundRadius = 9;
    /// <summary>The live boss fights at the player's side (both videos); the spear is for a player who keeps away, the
    /// leap closes a gap and the combo starts close. Nearer than these it walks up and uses its melee moves.</summary>
    const double SpearMinRange = 25, LeapMinRange = 30, ComboRange = 16;
    /// <summary>ice_groundpound_01's onact_fissure events (PrisonerBoss's ShaperBossTheSecondMemoryOfZana.ao).</summary>
    static readonly double[] ComboStrikes = [2.1, 2.63, 3.06];
    /// <summary>DTTAngerLeap's spell_maximum_action_distance_+% −40 keeps the dash short; farther, the spear or the walk.</summary>
    const double LeapMaxRange = 42;
    double lastSpearAt = double.MinValue;
    /// <summary>Where a leap lands and when: the walk estimate is put there then.</summary>
    readonly List<(double At, (int X, int Y) To)> landings = [];

    // NPCTextAudio rows and their speakers (NPCs: 754 PrisonerBoss, 759 ChildZana, 760 Valdo).
    const ushort FearSpeaker = 754, ZanaSpeaker = 759, ValdoSpeaker = 760;
    const ushort ZanaWhatAreYouDoing = 21096, ZanaAhh = 21097, ValdoFoolishGirl = 21102, FearDeath = 21195;
    static readonly ushort[] EmergeLines = [21169, 21170, 21171];
    // poewiki's Incarnation of Fear: "Acceptance!" Fist Slam, "Vulnerable!" Stomp, "Fear!"/"Wrath!"/"Scar!" Melee Combo;
    // NPCTextAudio files the first three under FearBoss_Leap_*, so the leap keeps "Beware!".
    static readonly ushort[] LeapLines = [21172, 21173];
    static readonly ushort[] FistSlamLines = [21174, 21175];
    static readonly ushort[] StompLines = [21176];
    static readonly ushort[] ComboLines = [21177, 21178, 21180];
    static readonly ushort[] BurningSlamLines = [21182, 21184, 21186];
    static readonly ushort[] BeamLines = [21187, 21189];
    static readonly ushort[] OrbLines = [21190, 21191];
    static readonly ushort[] SpearLines = [21193, 21194];
    const double VoiceGap = 7;

    const string BarrageImpact = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/bug_impact.ao";
    const string BarrageProjectile = "Metadata/Projectiles/AngerBossBeamBarrage";
    const string FissureDaemon = "Metadata/Monsters/InvisibleFire/InvisibleFireMoveDaemonAngerSlam";

    sealed record FissureTravel(uint Id, SpawnedMonster Body, (int X, int Y) End, double Arrives,
        MonsterAttack Trail, double Interval)
    {
        public double Next { get; set; }
    }

    readonly List<FissureTravel> fissures = [];

    protected override string Name => "[IncarnationOfFear]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => SolarOrbArt;
    protected override string ShieldOffArt => SolarPulseArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    int introStep;
    readonly MemoryArena arena = new(MemoryScene.Trauma);
    /// <summary><c>stance3</c> of <c>PrisonerBoss.act</c> (index 2): Idle <c>boss_cine_01_idle</c>, ChangeToStance1
    /// <c>boss_cine_01</c>.</summary>
    protected override byte CineStance => 2;
    /// <summary><c>PrisonerBoss.ot</c>: the shapeshift-in pack (<c>emerge_epk</c>) and its burning body (<c>body_epk</c>:
    /// <c>ambient_body_FX.epk</c>).</summary>
    protected override string[] RevealFunctions => ["emerge_epk", "body_epk"];
    double arenaClearAt = double.MaxValue;
    double introAt, nextVoice;
    double nextMelee, nextSlam, nextBurning, nextStomp, nextFissure, nextLeap, nextSpear, nextBeam, nextOrbs, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string? ImpactArt)> pending = [];
    readonly List<(uint Id, (int X, int Y) At)> orbs = [];
    readonly List<((int X, int Y) At, double Until)> burning = [];
    /// <summary>The combo's strikes: each homes on the nearest player when it lands.</summary>
    readonly List<(int Action, double At)> homing = [];
    /// <summary>A thrown spear: released at <c>At</c> from <c>From</c> toward where its target stands then.</summary>
    readonly List<(int Action, double At, (int X, int Y) From)> spears = [];
    double beamFrom, beamUntil, beamAngle, beamTickAt;
    Player? beamTarget;
    DamagePacket beamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> beamExposures = [];
    readonly Dictionary<Player, ArenaHazards.Exposure> exposures = [];

    int beamAction;
    bool barrageLeft = true;
    readonly List<SolarOrb> solarOrbs = [];

    internal enum SolarOrbPhase { Dormant, Aimed, Primed, Detonated }

    internal sealed class SolarOrbTiming
    {
        public double AimedAt { get; private set; } = double.PositiveInfinity;
        public void Aim(double now) => AimedAt = Math.Min(AimedAt, now);
        public SolarOrbPhase At(double now) => now < AimedAt ? SolarOrbPhase.Dormant
            : now >= AimedAt + 1.2 ? SolarOrbPhase.Detonated
            : now >= AimedAt + .45 ? SolarOrbPhase.Primed
            : SolarOrbPhase.Aimed;
    }

    sealed record SolarOrb(uint Id, SpawnedMonster Body, (int X, int Y) At, SolarOrbTiming Timing)
    {
        public SolarOrbPhase Phase { get; set; }
        public double RemoveAt { get; set; } = double.PositiveInfinity;
    }

    protected override async Task Ticks(Player player, double now)
    {
        await TickFissure(player, now);
        foreach (var orb in solarOrbs.ToArray())
        {
            if (now >= orb.RemoveAt || orb.Body.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(orb.Id), orb.Body))
            {
                await RemoveSolarOrb(player, orb);
                continue;
            }
            var phase = orb.Timing.At(now);
            if (phase == orb.Phase) continue;
            orb.Phase = phase;
            await SetMonsterStateAsync(player, orb.Id, orb.Body,
                [("anger_dormant", 0), ("aimed", phase == SolarOrbPhase.Aimed ? 1 : 0),
                    ("primed", phase == SolarOrbPhase.Primed ? 1 : 0), ("detonate", phase == SolarOrbPhase.Detonated ? 1 : 0)]);
            if (phase != SolarOrbPhase.Detonated) continue;
            orb.RemoveAt = now + .35;
            var shatter = AtlasBosses.MemorySpell(player, boss, AtlasBosses.FearOrbShatterEffect);
            await Effect(player, orb.At, SolarPulseArt, 1.2);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), orb.At) <= OrbRadius)
                    await Hit(peer, shatter, orb.At);
        }
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            if (hit.ImpactArt is not null) await Effect(player, hit.Where, hit.ImpactArt, 1.6, 1.4f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }
        foreach (var land in landings.Where(l => l.At <= now).ToArray())
        {
            landings.Remove(land);
            boss.Walk.Teleport(land.To.X, land.To.Y, now);
        }
        await HomingStrikes(player, now);
        await SpearImpacts(player, now);
        await BeamSweep(player, now);
        if (now >= arenaClearAt)
        {
            arenaClearAt = double.MaxValue;
            await arena.Clear(player);
        }
        burning.RemoveAll(b => b.Until <= now);
        await OrbFire(now);
        if (burning.Count == 0 && orbs.Count == 0) return;
        // The slams' burning ground and the orbs' heat: CGEAngerSlamBurningGround's fire per second.
        var perSecond = AtlasBosses.DamageOverTime(player, AtlasBosses.FearBurningGroundEffect, boss.Level);
        if (perSecond.MaxTotal <= 0) return;
        foreach (var peer in Watchers())
        {
            if (!exposures.TryGetValue(peer, out var exposure)) exposures[peer] = exposure = new();
            await DamageOverTime(peer, exposure, perSecond, now, at =>
                burning.Any(b => Distance(at, b.At) <= BurningGroundRadius) || orbs.Any(o => Distance(at, o.At) <= OrbRadius));
        }
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (introStep < 6)
        {
            await Intro(player, now, distance);
            return;
        }
        if (Settling(now)) return;

        // Rapture Beam ("Rupture of the mind!"/"Explosive rapture!"): charges, then a fire beam that turns after the
        // player while salvos land in front of it.
        if (now >= nextBeam && distance <= 60)
        {
            nextBeam = now + 23;
            await Say(BeamLines, now);
            await AimBeam(player, target, pos, now);
            return;
        }
        // Create Orb Fire ("Overwhelming terror!"/"Consumed by fear!"): up to three orbs at the arena's edge.
        if (now >= nextOrbs && orbs.Count < MaxOrbs)
        {
            nextOrbs = now + 25;
            int effect = LifeFraction > 0.66 ? AtlasBosses.FearSolarOrbsFewEffect
                : LifeFraction > 0.33 ? AtlasBosses.FearSolarOrbsEffect : AtlasBosses.FearSolarOrbsManyEffect;
            int count = effect == AtlasBosses.FearSolarOrbsFewEffect ? 2 : 3;   // the second video: three at once by 0:24
            NoContact(player, effect);
            await Say(OrbLines, now);
            await Effect(player, pos, NovaArt, 1.6, 1.4f);
            await SpawnOrbs(player, Math.Min(count, MaxOrbs - orbs.Count));
            return;
        }
        // Spear Throw ("Fear made her who she is."): aims along a tracking line for its 2.6 s clip, then throws; an orb
        // behind a player who dodged it is destroyed where the spear lands (SpearImpacts).
        // Not twice without a walk between: the 6.4 s throw against its 8.5 s cooldown (GrantedEffectsPerLevel) kept
        // a boss whose player stayed away throwing from one spot (live 2026-12-02, 16:50).
        if (now >= nextSpear && distance is > SpearMinRange and <= 70 && LastMoveAt > lastSpearAt)
        {
            bool low = LifeFraction <= 0.5;
            nextSpear = now + (low ? 13 : 8.5);   // MPWZAngerBossSpearThrowOrb 8500 ms, LowLife 13000 ms
            lastSpearAt = now;
            int throwEffect = AtlasBosses.FearSpearThrow(Variety, low);
            var spear = Attack(player, throwEffect);
            Swing(target, throwEffect);
            await Say(SpearLines, now);
            // Released at charged_spear_throw_01's contact (4692 of 6400 ms), as the swing releases it.
            spears.Add((boss.ActionGeneration, now + spear.Seconds * (AtlasBosses.ContactFraction(player, Variety, throwEffect) ?? 0.5), pos));
            return;
        }
        if (now >= nextLeap && distance is > LeapMinRange and <= LeapMaxRange)
        {
            nextLeap = now + 5;   // no cooldown in GrantedEffectsPerLevel; 5 s chosen by the user
            // DTTAngerLeap (DashToTarget, leapslam_01): the client carries the actor to the aim within its action, so the
            // server's estimate is put there when it lands (Ticks). Following it at walking speed (Walk.Order) left the
            // estimate seconds behind: every order meanwhile carried that stale position, the client pulled the boss back
            // to it, and it stood or ran on the spot while its skills landed elsewhere (live 2026-12-02).
            var leap = Attack(player, AtlasBosses.FearLeapEffect);
            var to = player.Layout.Near(Beyond(pos, playerAt, Math.Max(0, distance - 4)));
            SwingWith(player, leap with { NoContact = true }, AtlasBosses.FearLeapEffect);
            await Say(LeapLines, now);
            landings.Add((now + leap.Seconds, to));
            var slam = Attack(player, AtlasBosses.FearLeapAttackEffect);
            pending.Add((now + leap.Seconds, to, 12, slam with { Damage = slam.Damage.Scale(1.25) }, null));
            return;
        }
        // Melee Combo ("Fear!"/"Wrath!"/"Scar!"): ice_groundpound_01 infuses its fists and strikes the ground three times
        // (onact_fissure at 2.10, 2.63, 3.06 s), each strike sending a fissure that homes on the player.
        if (now >= nextFissure && distance <= ComboRange)
        {
            nextFissure = now + 13;
            // The boss stays in the clip (3.93 s) past its last strike: a move sent sooner broke off the combo after
            // "Wrath!" (live 2026-12-02, 16:44:55).
            var combo = Attack(player, AtlasBosses.FearFissureCastEffect);
            SwingWith(target, combo with { NoContact = true, Seconds = Math.Max(combo.Seconds, ComboStrikes[^1] + 0.3) },
                AtlasBosses.FearFissureCastEffect);
            await Say(ComboLines, now);
            foreach (double t in ComboStrikes) homing.Add((boss.ActionGeneration, now + t));
            return;
        }
        // Staff Slam ("Lingering pain!"/"Blinding agony!"): the spear into the ground, leaving Burning Ground.
        if (distance <= 14 && now >= nextBurning)
        {
            nextBurning = now + 8.5;
            var slam = Attack(player, AtlasBosses.FearBurningSlamEffect);
            SwingWith(player, slam with { NoContact = true }, AtlasBosses.FearBurningSlamEffect);
            await Say(BurningSlamLines, now);
            var at = player.Layout.Near(Lerp(pos, playerAt, Math.Min(1, 14 / Math.Max(1, distance))));
            pending.Add((now + 1.4, at, 10, slam, null));
            burning.Add((at, now + 1.4 + BurningGroundSeconds));
            await Effect(player, at, BurningGroundArt, 1.4 + BurningGroundSeconds, 1.6f);
            return;
        }
        // Fist Slam ("Acceptance!"): groundslam_01.
        if (distance <= 12 && now >= nextSlam)
        {
            nextSlam = now + 8.5;
            var slam = Attack(player, AtlasBosses.FearGroundSlamEffect);
            SwingWith(player, slam with { Damage = slam.Damage.Scale(1.4) }, AtlasBosses.FearGroundSlamEffect, area: true, radius: 14);
            await Say(FistSlamLines, now);
            return;
        }
        // Stomp ("Vulnerable!"): stomp_01; GAZAngerStomp's hit Crushes.
        if (distance <= MeleeRange && now >= nextStomp)
        {
            nextStomp = now + 8.5;
            Swing(player, AtlasBosses.FearStompEffect, area: true, radius: 12);
            await Say(StompLines, now);
            return;
        }
        if (distance <= MeleeRange && now >= nextMelee)
        {
            nextMelee = now + 5;   // no cooldown in GrantedEffectsPerLevel; 5 s chosen by the user
            Swing(player, AtlasBosses.UniqueMeleeEffect);
            return;
        }
        if (distance > MeleeRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            // In reach on the boss's side; a point inside an orb's body (AngerBossSolarOrb.ot blocks, size 10)
            // falls back to the player's cell, which the walk paths around.
            await Move(player, ChaseTarget(player, pos, playerAt, at => orbs.Any(o => Distance(at, o.At) <= OrbRadius)), now);
        }
    }

    void NextAfterIntro(double at)
    {
        nextMelee = nextSlam = nextStomp = at;
        nextBurning = at + 2;
        nextSpear = at + 3;
        nextFissure = at + 6;
        nextLeap = at + 8;
        nextOrbs = at + 10;
        nextBeam = at + 18;
    }

    /// <summary>The memory before the fight, as the live client plays it (<see cref="MemoryArena"/>):
    /// <list type="number">
    /// <item>until a player comes near, the boss is out of the world (<c>SetWorldHidden</c>): nothing targets or hits
    /// it;</item>
    /// <item>then it returns in its intro stance (<c>stance3</c> of <c>PrisonerBoss.act</c>, <c>boss_cine_01_idle</c>),
    /// still at <c>render = 1</c> and immune, and the cinematic starts with young Zana's first line: Valdo, young Zana,
    /// the candle and the boss (<c>ChangeToStance1</c>) play their <c>boss_cine_01</c> together, and the lines follow at
    /// <see cref="ValdoLineAt"/> and <see cref="ZanaCryAt"/>, each from its speaker;</item>
    /// <item>at the clips' <c>transform</c> event (5.3 s) the boss is shown, the study dissolves and Valdo goes;</item>
    /// <item>when the study and the memory's figures are gone, the immunity ends, the boss bar shows and it fights.</item>
    /// </list></summary>
    async Task Intro(Player player, double now, double distance)
    {
        switch (introStep)
        {
            case 0:
                // A controller rebuilt for a boss already in its fight (a module reload), or one outside its memory,
                // shows the boss and skips the memory.
                if (boss.Life < boss.MaxLife || !arena.IsArena(player))
                {
                    introStep = 6;
                    await Reveal(player);
                    await SendToAreaMembers(Present(), peer => ShowBossLifeBar(id, boss, peer));
                    NextAfterIntro(now);
                    return;
                }
                await arena.Place(player);
                await SetWorldHidden(player, id, boss, true);
                if (distance > IntroRange) return;
                introStep = 1;
                introAt = now + CreateGap;
                // No busyUntil here: the base step calls Act only once busyUntil has passed, and introStep alone orders
                // the memory (the rotation does not run before it ends).
                await ReturnForCine(player);
                return;
            case 1:
                // The return is a create in the area's frame; the cinematic goes out once the client has the boss.
                if (now < introAt) return;
                introStep = 2;
                cineAt = now;
                await arena.Cine(player);
                await PlayBasic(player, id, boss.Walk.Position(now), "ChangeToStance1");
                await Speak(arena.YoungZana, ZanaWhatAreYouDoing, ZanaSpeaker);
                return;
            case 2:
                if (now < cineAt + ValdoLineAt) return;
                introStep = 3;
                await Speak(arena.Valdo, ValdoFoolishGirl, ValdoSpeaker);
                return;
            case 3:
                if (now < cineAt + ZanaCryAt) return;
                introStep = 4;
                await Speak(arena.YoungZana, ZanaAhh, ZanaSpeaker);
                return;
            case 4:
                if (now < cineAt + arena.Scene.TransformSeconds) return;
                introStep = 5;
                await Reveal(player);
                await arena.Transform(player);
                arenaClearAt = now + ClearAfterTransform;
                await Say(EmergeLines, now, force: true);
                return;
            case 5:
                // The study and the memory's figures are gone (Ticks cleared them at arenaClearAt): the fight begins.
                if (now < arenaClearAt && arenaClearAt != double.MaxValue) return;
                introStep = 6;
                await StartFight(player);
                NextAfterIntro(now);
                return;
        }
    }

    /// <summary>The lines after the cinematic starts, as the live client spaces them (young Zana's cry just before the
    /// 5.3 s transform).</summary>
    const double ValdoLineAt = 2.6, ZanaCryAt = 5.0, ClearAfterTransform = 2.5;
    double cineAt;

    /// <summary>One of the boss's lines for a move, at most one every <see cref="VoiceGap"/> seconds.</summary>
    async Task Say(ushort[] lines, double now, bool force = false)
    {
        if (!force && now < nextVoice) return;
        nextVoice = now + VoiceGap;
        await Speak(id, lines[Random.Shared.Next(lines.Length)], FearSpeaker);   // which line is flavour, not a roll
    }

    async Task AimBeam(Player player, Player target, (int X, int Y) pos, double now)
    {
        beamTarget = target;
        beamFrom = now + BeamCharge;
        var aim = Attack(player, AtlasBosses.FearAimBeamEffect);
        SwingWith(target, aim with { NoContact = true }, AtlasBosses.FearAimBeamEffect);
        beamAction = boss.ActionGeneration;
        busyUntil = Math.Max(busyUntil, beamFrom);
        await Effect(player, pos, AimBeamArt, BeamCharge, 1.3f);
    }

    async Task StartBeam(Player player, Player target, (int X, int Y) pos, double now)
    {
        var playerAt = target.Walk.Position(now);
        var beam = Attack(player, AtlasBosses.FearGigaBeamEffect);
        double clip = AtlasBosses.ClipSeconds(player, Variety, AtlasBosses.FearGigaBeamEffect) ?? 0;
        SwingWith(target, beam with { NoContact = true, Seconds = Math.Max(BeamSeconds, clip) },
            AtlasBosses.FearGigaBeamEffect);
        beamAction = boss.ActionGeneration;
        beamDamage = AtlasBosses.DamageOverTime(player, AtlasBosses.FearGigaBeamEffect, boss.Level);
        beamExposures.Clear();
        beamUntil = now + BeamSeconds;
        beamTickAt = now;
        beamAngle = Math.Atan2(playerAt.Y - pos.Y, playerAt.X - pos.X);
        const int barrages = 3;
        for (int i = 0; i < barrages; i++)
            StartBarrage(target, pos, playerAt, 0.4 + 0.5 * i);
    }

    const double BeamCharge = 1.0, BeamSeconds = 3.0, BeamLength = 70, BeamWidth = 5;

    const double BeamDebuffSeconds = 3;

    async Task BeamSweep(Player player, double now)
    {
        if (beamAction != boss.ActionGeneration)
        {
            beamTarget = null;
            beamUntil = 0;
            return;
        }
        var from = boss.Walk.Position(now);
        var watchers = Watchers();
        if (beamTarget is { } target && now >= beamFrom)
        {
            beamTarget = null;
            var prey = watchers.Contains(target)
                ? target : watchers.MinBy(peer => Distance(from, peer.Walk.Position(now)));
            if (prey is not null) await StartBeam(player, prey, from, now);
        }
        if (now >= beamUntil || now < beamTickAt) return;
        beamTickAt = now + 0.5;
        var end = ((int)(from.X + Math.Cos(beamAngle) * BeamLength), (int)(from.Y + Math.Sin(beamAngle) * BeamLength));
        bool Inside((int X, int Y) at) => LineDistance(at, from, end) <= BeamWidth;
        foreach (var peer in watchers)
        {
            if (Inside(peer.Walk.Position(now)))
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.FearBeamDebuffRow, id, U68: Buff.Seconds(BeamDebuffSeconds)));
            if (beamDamage.IsZero) continue;
            if (!beamExposures.TryGetValue(peer, out var exposure)) beamExposures[peer] = exposure = new();
            await DamageOverTime(peer, exposure, beamDamage, now, Inside);
        }
    }

    async Task HomingStrikes(Player player, double now)
    {
        foreach (var strike in homing.Where(h => h.At <= now).ToArray())
        {
            homing.Remove(strike);
            if (strike.Action != boss.ActionGeneration) continue;
            var from = boss.Walk.Position(now);
            if (Watchers().MinBy(p => Distance(from, p.Walk.Position(now))) is not { } prey) continue;
            await StartFissure(player, from, prey.Walk.Position(now), now);
        }
    }

    /// <summary>A spear released: it flies to where its target stood at release. An orb on its line beyond that point
    /// is destroyed when the target has dodged (stands off the line by then).</summary>
    async Task SpearImpacts(Player player, double now)
    {
        foreach (var spear in spears.Where(s => s.At <= now).ToArray())
        {
            spears.Remove(spear);
            if (spear.Action != boss.ActionGeneration) continue;
            if (Watchers().MinBy(p => Distance(spear.From, p.Walk.Position(now))) is not { } prey) continue;
            var aim = prey.Walk.Position(now);
            var end = Beyond(spear.From, aim, 90);
            foreach (var orb in orbs.Where(o => LineDistance(o.At, spear.From, end) <= OrbRadius
                         && Distance(o.At, spear.From) > Distance(aim, spear.From)).ToArray())
                await Detonate(player, orb, now + 0.6);
        }
    }

    /// <summary>The orbs rise on the room's <c>AngerBossSolarOrbsMarkers</c> (arena.arm: fourteen around the compass),
    /// free ones away from the players first, else on a ring around the arena centre. They are friendly scripted objects
    /// (like Zana in the Elder's arena): nobody targets them, they are not counted as monsters remaining, and only the
    /// boss's spear breaks them.</summary>
    async Task SpawnOrbs(Player player, int count)
    {
        string daemon = AtlasBosses.IsFearUber(Variety) ? OrbDaemon + "UBER" : OrbDaemon;
        if (Monsters.Find(daemon) is not { Supported: true } orbVariety || orbVariety.Id != daemon) return;
        var rng = AreaRng(player);
        double now = AreaTime(player);
        var watchers = Watchers().Select(p => p.Walk.Position(now)).ToArray();
        var markers = (player.Layout.Level?.RoomObjects ?? [])
            .Where(o => o.Type == OrbMarker && Distance((o.X, o.Y), Stage(player)) >= OrbMarkerMinRing)
            .Select(o => (o.X, o.Y))
            .Where(m => !orbs.Any(o => Distance(o.At, m) < OrbRadius * 1.6))
            .OrderByDescending(m => watchers.Length == 0 ? 0 : watchers.Min(w => Distance(w, m)) >= OrbRadius + 4 ? 1 : 0)
            .ThenBy(_ => rng.Next())
            .ToList();
        var centre = Stage(player);
        for (int i = 0; i < count; i++)
        {
            (int X, int Y) at;
            if (i < markers.Count) at = markers[i];
            else
            {
                double a = rng.NextDouble() * Math.Tau, r = OrbRingMin + rng.NextDouble() * (OrbRingMax - OrbRingMin);
                at = player.Layout.Near(((int)(centre.X + Math.Cos(a) * r), (int)(centre.Y + Math.Sin(a) * r)));
                if (orbs.Any(o => Distance(o.At, at) < OrbRadius * 1.6)) continue;
            }
            if (await SpawnSolarOrb(player, orbVariety, at) is not { } orb) continue;
            orbs.Add((orb.Id, orb.At));
            await PlayBasic(player, orb.Id, at, "Emerge");
        }
    }

    internal static (int X, int Y) BarrageCell((int X, int Y) from, (int X, int Y) aim,
        bool left, int index, int count, double widthDegrees, double near, double far)
    {
        double fraction = count > 1 ? (double)index / (count - 1) : .5;
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double turn = (left ? -1 : 1) * (fraction + .25) / 1.25 * widthDegrees * Math.PI / 180;
        double radius = near + (far - near) * fraction;
        return (from.X + (int)Math.Round(Math.Cos(facing + turn) * radius),
            from.Y + (int)Math.Round(Math.Sin(facing + turn) * radius));
    }

    void StartBarrage(Player player, (int X, int Y) from, (int X, int Y) aim, double delay)
    {
        bool left = barrageLeft;
        barrageLeft = !barrageLeft;
        var pattern = ClientTables.TableOrNull("GeometryTrigger")?.Row(left ? 453 : 454);
        int count = Math.Clamp(pattern?.Int("__col11") ?? 4, 1, 16);
        double width = pattern?.Int("__col9") ?? 60;
        double near = pattern?.Int("__col6") ?? 12;
        double far = pattern?.Int("__col7") ?? 25;
        int speed = SkillsFor(player).Projectile(BarrageProjectile) is (_, int nativeSpeed) ? nativeSpeed : 750;
        int radius = ClientTables.TableOrNull("MonsterMortar")?.Row(221)?.Int("__col10") ?? 10;
        var missile = new SkillCatalog.MonsterProjectileInfo(BarrageProjectile, speed, Lobbed: true, 2)
            { Count = 1, AreaRadius = radius };
        const int effect = AtlasBosses.FearBeamBarrageEffect;
        var hit = AtlasBosses.MemorySpell(player, boss, effect);
        int action = boss.ActionGeneration;
        var session = ProjectilesFor(player);
        session.Advance();
        long start = session.Runtime.Now;
        var instance = player.Instance;
        for (int shot = 0; shot < count; shot++)
        {
            var aimCell = player.Layout.Near(BarrageCell(from, aim, left, shot, count, width, near, far));
            ushort sequence = player.NextActionSequence();
            session.Schedule(start + ProjectileRuntime.Time(delay + shot * .14),
                () => MonsterActionCurrent(player, id, boss, action),
                () =>
                {
                    var use = MonsterProjectileUse(session, id, boss, hit, missile, action,
                        orderedAim: aimCell, sequence: sequence, releasedFrom: from);
                    return use.Payload is HostileProjectileOffense offense
                        ? use with { Payload = offense with { OnEnd = at =>
                            LiveAreaPlayer(player, instance) is { } runner && !boss.Dead
                                ? Effect(runner, at, BarrageImpact, .8) : Task.CompletedTask } }
                        : use;
                });
        }
    }

    internal static (int X, int Y) FissureEnd((int X, int Y) from, (int X, int Y) aim, double range)
    {
        double distance = Distance(from, aim);
        if (distance <= 0) return from;
        return (from.X + (int)Math.Round((aim.X - from.X) * range / distance),
            from.Y + (int)Math.Round((aim.Y - from.Y) * range / distance));
    }

    async Task StartFissure(Player player, (int X, int Y) origin, (int X, int Y) target, double now)
    {
        var move = ClientTables.TableOrNull("MoveDaemon")?.Row(100);
        double duration = Math.Max(.1, (move?.Int("__col33") ?? 150) / 100d);
        var end = player.Layout.Near(FissureEnd(origin, target, move?.Int("__col2") ?? 60));
        var initial = FissureAttack(player, AtlasBosses.FearFissureSlamEffect);
        int radius = ClientTables.TableOrNull("GeometryAttack")?.Row(1172)?.Int("__col6") ?? 18;
        await Effect(player, origin, FissureArt, 1.1);
        foreach (var peer in Watchers())
            if (Distance(peer.Walk.Position(now), origin) <= radius)
                await Hit(peer, initial, origin);

        if (Monsters.Find(FissureDaemon) is { Supported: true } shape)
        {
            uint daemon = await SpawnMonster(player, shape, boss.Level, MonsterRarity.Normal,
                origin.X, origin.Y, friendly: true, scripted: true, nonBlocking: true, instanceOwned: true,
                extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1), (Stat.IsHiddenMonster, 1)]);
            if (daemon != 0 && player.Area.Monsters.GetValueOrDefault(daemon) is { } body)
            {
                var from = body.Walk.Position(now);
                body.Walk.Slide(end.X, end.Y, duration, now);
                await SendWorldRecord(player, daemon, InstanceProtocol.ActionStarted(daemon,
                    from.X, from.Y, end.X, end.Y, AtlasBosses.MoveSkill,
                    player.Connection.LockstepClient ? body.NextSequence() : player.NextActionSequence(),
                    player.MonsterOrderFlags), null);
                var trail = FissureAttack(player, AtlasBosses.FearFissureTrailEffect);
                double interval = Math.Max(.05, (ClientTables.TableOrNull("GeometryAttack")?.Row(1173)?.Int("__col3") ?? 150) / 1000d);
                fissures.Add(new(daemon, body, end, now + duration, trail, interval) { Next = now + interval });
            }
        }
    }

    async Task TickFissure(Player player, double now)
    {
        for (int index = fissures.Count - 1; index >= 0; index--)
        {
            var active = fissures[index];
            if (active.Body.Dead || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(active.Id), active.Body))
                await RemoveFissure(player, active);
            else if (now >= active.Next) await AdvanceFissure(player, active, now);
        }
    }

    async Task AdvanceFissure(Player player, FissureTravel active, double now)
    {
        var at = now >= active.Arrives ? active.End : active.Body.Walk.Position(now);
        active.Next = Math.Min(active.Arrives, now + active.Interval);
        double reach = ClientTables.TableOrNull("GeometryAttack")?.Row(1173)?.Int("__col6") ?? 5;
        await Effect(player, at, BurningGroundArt, .4, .6f);
        foreach (var peer in Watchers())
            if (Distance(peer.Walk.Position(now), at) <= reach)
                await Hit(peer, active.Trail, at);
        if (now >= active.Arrives) await RemoveFissure(player, active);
    }

    MonsterAttack FissureAttack(Player player, int effect)
    {
        // Attack applies the skill's physical-to-fire conversion before the trail multiplier.
        var attack = Attack(player, effect);
        var native = GolemData.Skill(SkillsFor(player), effect, boss.Level);
        return attack with { Effect = effect, Damage = attack.Damage.Scale(native.Multiplier) };
    }

    async Task RemoveFissure(Player player, FissureTravel active)
    {
        fissures.Remove(active);
        using (ProjectileMutation(player, advance: false))
        {
            if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(active.Id), active.Body)) return;
            player.Area.Monsters.Remove(active.Id);
            player.Instance.World.MonsterOrigins.TryRemove(active.Id, out _);
        }
        await SendWorldRemoval(player, active.Id, "[IncarnationOfFear] fissure ends");
    }

    async Task<SolarOrb?> SpawnSolarOrb(Player player, MonsterCatalog.Variety variety, (int X, int Y) at)
    {
        uint orbId = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, scripted: true, instanceOwned: true, extraStats: [(Stat.BaseCannotBeDamaged, 1)],
            owned: (_, m) => m.NoRewards = true);
        if (orbId == 0 || player.Area.Monsters.GetValueOrDefault(orbId) is not { } body) return null;
        var orb = new SolarOrb(orbId, body, body.Walk.Position(AreaTime(player)), new());
        solarOrbs.Add(orb);
        await SetMonsterStateAsync(player, orbId, body, "anger_dormant", 1);
        return orb;
    }

    async Task RemoveSolarOrb(Player player, SolarOrb orb)
    {
        solarOrbs.Remove(orb);
        orbs.Remove((orb.Id, orb.At));
        using (ProjectileMutation(player, advance: false))
        {
            if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(orb.Id), orb.Body)) return;
            player.Area.Monsters.Remove(orb.Id);
            player.Instance.World.MonsterOrigins.TryRemove(orb.Id, out _);
        }
        await SendWorldRemoval(player, orb.Id, "[IncarnationOfFear] solar orb ends");
    }

    /// <summary>GSAngerBossOrbShatter at the orb, after the hit that broke it lands; the orb plays its detonation and goes.</summary>
    Task Detonate(Player player, (uint Id, (int X, int Y) At) orb, double at)
    {
        orbs.Remove(orb);
        solarOrbs.Find(o => o.Id == orb.Id)?.Timing.Aim(at);
        return Task.CompletedTask;
    }

    static (int X, int Y) Lerp((int X, int Y) a, (int X, int Y) b, double t) =>
        ((int)Math.Round(a.X + (b.X - a.X) * t), (int)Math.Round(a.Y + (b.Y - a.Y) * t));

    /// <summary>Fear has no phase gate (<see cref="AtlasBosses.Phases"/>): never entered.</summary>
    protected override Task Intermission(Player player, double now) => Task.CompletedTask;


    protected override void OnStop()
    {
        // Reload stops encounters synchronously, without the death path's awaited cleanup.
        if (solarOrbs.Count == 0 && fissures.Count == 0) return;
        var world = fightWorld;
        var bodies = solarOrbs.Select(o => (o.Id, o.Body)).Concat(fissures.Select(f => (f.Id, f.Body))).ToArray();
        solarOrbs.Clear();
        orbs.Clear();
        fissures.Clear();
        void Remove(GameArea area)
        {
            foreach (var (objectId, body) in bodies)
            {
                if (!ReferenceEquals(area.Monsters.GetValueOrDefault(objectId), body)) continue;
                area.Monsters.Remove(objectId);
                world.MonsterOrigins.TryRemove(objectId, out _);
                area.Delta.RemoveSharedObject(objectId, InstanceProtocol.RemoveObject(objectId));
            }
        }
        if (world.Area.Driven && !world.Area.Owned) world.Area.Defer(Remove);
        else Remove(world.Area);
    }

    protected override async Task OnCleanup(Player player)
    {
        if (boss.Dead || boss.Life == 0) await Speak(id, FearDeath, FearSpeaker);
        await arena.Clear(player, all: true);
        foreach (var active in fissures.ToArray()) await RemoveFissure(player, active);
        foreach (var orb in solarOrbs.ToArray()) await RemoveSolarOrb(player, orb);
        await ClearArena(player);
    }

    /// <summary>Orb Fire (zangerboss_orb_degen) on a player standing in an orb, off when they leave it or it goes: its
    /// cannot_recover_life and no_energy_shield_recovery. The buff's fire per minute and maximum-resistance values are not
    /// in the client's tables, so the heat stays the burning ground's (Ticks) and no resistance is taken.</summary>
    async Task OrbFire(double now)
    {
        foreach (var peer in Present())
        {
            bool inside = peer.PlayerLife > 0 && orbs.Any(o => Distance(peer.Walk.Position(now), o.At) <= OrbRadius);
            var state = AtlasBosses.EffectsOf(peer);
            if (state.FearOrbFire == inside) continue;
            state.FearOrbFire = inside;
            if (inside) peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.FearOrbFireRow, id));
            else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.FearOrbFireRow, id);
            await RefreshPlayerStats(peer);
        }
    }

    async Task ClearArena(Player player)
    {
        burning.Clear();
        pending.Clear();
        homing.Clear();
        spears.Clear();
        beamTarget = null;
        beamUntil = 0;
        beamExposures.Clear();
        exposures.Clear();
        await OrbFire(AreaTime(player));
    }
}

/// <summary>
/// Incarnation of Dread (<c>BenevolenceBoss</c> / <c>BenevolenceBossUBER</c> in <c>MapWorldsMemoryBoss3*</c>, the Moment of
/// Reverence):
/// <list type="bullet">
/// <item>intro (<see cref="MemoryArena"/>, <see cref="MemoryScene.Reverence"/>): Valdo's speech to the crowd; the boss
/// plays <c>boss_cine_03</c> from its <c>stance2</c>, the crowd and railings dissolve at its <c>dissolve</c> event, and the
/// fight starts when the 13 s clip ends;</item>
/// <item>kit (SpectacularDemonBoss.act clips, cooldowns from GrantedEffectsPerLevel): Melee, Cascade Slam (Alt Melee),
/// Teleport Slam, Eyebeam Blast, Harness Memory (tentacle wave and eruption), Double Front Slam with its Fusion Blast,
/// Centipede Barrage and the portals' projectile volleys.</item>
/// </list>
/// <item>rose phases (<see cref="Intermission"/>, <see cref="StartPortalPhase"/>) at 75/50/25% life (uber 90/60/30,
/// <see cref="AtlasBosses.Phases"/>): it teleport-slams to the middle and channels, immune, while a triangle of super
/// portals and the phase's rotating marker portals fire; both roses (MemoryTears) brought to it knock it down and end
/// the phase;</item>
/// <item>its music: the arena's environment (Environments 1371, EndGameAtlasMemoryBoss3_Arena.env, music
/// AtlasSecrets_Benevolence) from the fight's start, the post-fight one (1374) after its death.</item>
/// </summary>
sealed class DreadFight(uint id, SpawnedMonster boss, Player player) : MemoryBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/memories_zana/benevolence/";
    /// <summary>Teleport Slam's shadow where it will land (preloaded by SpectacularDemonBoss.ot).</summary>
    const string CometMarkerArt = Art + "comet_marker.ao";
    const string RoseExplodeArt = Art + "rose_comb_explode.ao";
    const string PortalChaosArt = Art + "portal_chaos.ao";
    const string IceCascadeArt = Art + "cascade_iceorb.ao", IceNovaArt = Art + "ice_nova.ao";
    const string IceSpikeType = "Metadata/Monsters/AtlasMemories/BenevolenceBoss/Projectiles/IceOrb";
    /// <summary>ice_nova.ao's reach at scale 1 (unread: chosen), to scale it to the burst's radius.</summary>
    const double IceNovaArtCells = 18;

    // NPCTextAudio rows and their speakers (NPCs: 751 Valdo, 752 SpectacularDemonBoss).
    const ushort DreadSpeaker = 752, ValdoSpeaker = 751;
    const ushort ValdoSpeech = 21103, EmergeLine = 21113, DeathLine = 21129;
    static readonly ushort[] BarrageLines = [21104, 21105, 21106];
    static readonly ushort[] VolleyLines = [21107, 21108];
    static readonly ushort[] DoubleSlamLines = [21109, 21110, 21111, 21112];
    static readonly ushort[] EyebeamLines = [21114, 21115, 21116, 21117, 21118];
    static readonly ushort[] HarnessLines = [21119];
    static readonly ushort[] TeleportLines = [23734, 23735];
    static readonly ushort[] KnockdownLines = [21120, 21121];
    /// <summary>Zana_BenevolenceCallouts (23698-23719), the floating Zana's (NPCs row 716, "Zana, the Originator") lines
    /// through each portal phase (live 3.30 recording: two or three a phase).</summary>
    static readonly ushort[] ZanaCallouts = [.. Enumerable.Range(23698, 22).Select(r => (ushort)r)];
    const ushort FloatingZanaSpeaker = 716;
    /// <summary>The instance states this fight and the roses (MemoryTears.DreadRosePhase/DreadRosesReturned, Atlas module,
    /// which this module cannot see: the same names) share.</summary>
    static string RosePhase(int phase) => Quests.InstanceFlag($"IncarnationOfDread-Roses-{phase}");
    static string RosesReturned(int phase) => Quests.InstanceFlag($"IncarnationOfDread-RosesReturned-{phase}");
    static string RosesEnded(int phase) => Quests.InstanceFlag($"IncarnationOfDread-RosesEnded-{phase}");
    const double VoiceGap = 7;
    /// <summary>The arena's environments (Environments.dat): its fight (music AtlasSecrets_Benevolence, BossArena 1) and
    /// after it (no music). The base area's (754) plays AtlasSecrets_Base.</summary>
    const ushort FightEnvironment = 1371, PostFightEnvironment = 1374;
    const string EnvironmentKey = "IncarnationOfDread";
    const float EnvironmentFade = 2f;
    bool musicOn;
    readonly HashSet<Player> musicSynced = [];

    protected override string Name => "[IncarnationOfDread]";
    /// <summary>BuffDefinitions 350 <c>cannot_be_damaged</c>: invisible, no art. The Elder's row (1027) it borrowed drew
    /// the Uber Elder's crystal immune_shield.epk round the boss through every rose phase and its Teleport Slam, which
    /// hid the slam's sink and fall: the boss seemed to stand in a bubble while the impact landed (live 2026-12-05,
    /// 15:55). The Incarnation has no shield of its own; the life gate and phased keep it from harm.</summary>
    protected override ushort ImmunityRow => DreadImmunityRow;
    const ushort DreadImmunityRow = 350;
    protected override string ShieldArt => PortalChaosArt;
    protected override string ShieldOffArt => RoseExplodeArt;
    /// <summary><c>stance2</c> of <c>SpectacularDemonBoss.act</c> (index 1): Idle <c>boss_cine_03_idle</c>, ChangeToStance1
    /// <c>boss_cine_03</c>.</summary>
    protected override byte CineStance => 1;
    /// <summary>SpectacularDemonBoss.ot has no render state or reveal function: the boss stands in its cine pose.</summary>
    protected override string[] RevealFunctions => [];

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    const string TendrilObject = "Metadata/Monsters/AtlasMemories/BenevolenceBoss/Projectiles/EmberTendrils";
    internal const double TendrilLifetime = 6;
    internal const double TendrilRetractTime = 1;
    readonly List<EmberTendril> tendrils = [];
    bool singleCentipede = true;
    readonly List<CentipedeLane> centipede = [];
    readonly HashSet<uint> centipedeHit = [];
    sealed record CentipedeLane((int X, int Y) From, (int X, int Y) End, double At, ushort Row, double Width)
    {
        public uint Visual { get; set; }
        public double RemoveAt { get; set; }
    }
    (int Action, (int X, int Y) From, (int X, int Y) Aim, double At)? tendrilStart;
    sealed record EmberTendril(uint Id, double RetractAt, byte StateComponent)
    {
        public double RemoveAt { get; set; } = double.PositiveInfinity;
    }

    double nextTendrils;
    const double IntroRange = 55;
    /// <summary>boss_cine_03's length in the boss's, Valdo's and young Zana's rig.amd (13000 ms each).</summary>
    const double CineSeconds = 13;
    readonly MemoryArena arena = new(MemoryScene.Reverence);
    int introStep;
    double introAt, cineAt, nextVoice;

    // Cooldowns (GrantedEffectsPerLevel): Teleport Slam 15 s, Eyebeam 26 s, Centipede Barrage 26 s, Harness Memory 33 s,
    // Double Front Slam 40 s. The volleys' MPS rows have none: VolleyGap is chosen.
    const double TeleSlamCooldown = 15, EyebeamCooldown = 26, BarrageCooldown = 26,
        HarnessCooldown = 33, DoubleSlamCooldown = 40, VolleyGap = 12;
    // Tuned live (2026-12-10/11, solo, 21 kills); each value replaces a chosen one or one the client does not give.
    /// <summary>Teleport Slam: the landing's radius (cells; its art is about this wide), and when the body sinks out of
    /// sight in teleport_slam_01 (it is back at 1.95 s).</summary>
    const double TeleSlamRadius = 67, TeleSlamHideAt = 1.59;
    /// <summary>Its rhythm: after each big skill a short rest (it walks or swings) and up to two basic attacks if the
    /// player stays close; it barely ever swung before (live). The headbutt's and the paw's cooldowns (2 s: Alt Melee's
    /// 5 s data cooldown left no room for both in a rest).</summary>
    const double SkillRest = 5, HeadbuttCooldown = 2, CascadeCooldown = 2;
    const int BasicsBetweenSkills = 2;
    /// <summary>Volatile Orbs: born in its neck, a little faster at once and gaining speed in flight, they stop to charge
    /// a second on reaching the player, then burst.</summary>
    const double OrbMouth = 0, OrbExtraFuse = 0, OrbChargeSeconds = 1, OrbStartSpeedPct = 60;
    /// <summary>Double Front Slam's ice spike: where it rises ahead of the boss (at the crack's end, wherever the player
    /// is), the crack art's turn onto that line, and the cold burst when the beam meets it.</summary>
    const double IceSpikeAhead = 50, IceCrackTurnDegrees = 90, IceSpikeBlastRadius = 15;
    /// <summary>Eyebeam: three lasers straight ahead after a 3.4 s charge, 0.5 s apart; the first sends out a ring of
    /// 24 orbs with three gaps to slip through.</summary>
    const int EyebeamShots = 3, EyebeamRingOrbs = 24, EyebeamRingGaps = 3;
    const double EyebeamFirstShot = 3.4, EyebeamShotGap = 0.5;
    /// <summary>The rose phases: the portals' gap to the walls, their orbs' reach, how long a wave stands (the channel's
    /// own loop), and the super portals' 14 shots a volley.</summary>
    const double PortalEdgeGap = 6, PortalOrbRange = 115, PortalLoopSeconds = 2.4;
    const int PortalSphereShots = 14;
    /// <summary>Its walk to the middle at a phase's start: the way it faces on arrival (180: toward the entrance, so it
    /// does not turn round as the channel begins), how long it may walk, and from how far it goes by Teleport Slam.</summary>
    const double PhaseFacingDegrees = 180, PhaseWalkMax = 8, PhaseSlamFrom = 50;
    /// <summary>The fire phase: each wave's beams stand this long once grown, and burn whoever stays in them this often;
    /// the tendril art's turn onto the beam's line.</summary>
    const double FireHold = 5.1, FireHitEvery = 0.5, EmberTurnDegrees = 90;
    /// <summary>
    /// The chaos phase's shots (MPSBenevolenceBossChaosProjectileTargeted, GE 3921). In the fight the portal hurls its
    /// chaos spheres all round almost at once, and the big sphere's own pulse shows them. The client's small projectile
    /// flew late (well after the pulse), slow (one could walk onto it after the mechanic was over), in the wrong
    /// direction and with a hitbox smaller than the sphere drawn: one hidden, fast shot each way at the pulse, as wide as
    /// the sphere, hurts whoever stands in the pulse's reach, and nobody in the portal's middle. What the player sees
    /// is the same sphere; the hit matches it.
    /// </summary>
    const int ChaosShotCount = 1;
    const bool ChaosShotHidden = true;
    const double ChaosShotHitScale = 2, ChaosShotDelay = 1, ChaosShotSpeedPct = 1500, ChaosShotReach = 200;
    const double TeleSlamMinRange = 22, DoubleSlamRange = 18, AltMeleeRange = MeleeRange + 8;
    /// <summary>The circle round the boss the shrinking nova spares (shrink.ao's end size is unread: chosen, and widened
    /// from 16 live, 2026-12-10, to match the ring the art closes to).</summary>
    const double HarnessSafeRadius = 30;
    /// <summary>tentacle_wing_beat_02's erupt event, and shrink.ao's own blast (aoe_blast.pet) from its start.</summary>
    const double HarnessErupt = 5.55, ShrinkBlastAt = 4.30;
    const double ColdBeamLength = 60, ColdBeamWidth = 6, EyebeamLength = 70, EyebeamWidth = 7;

    // Volatile Orbs: the BenevolenceBossChaosBall (MonsterVarieties: speed 10, size 4, chaos_orb.ao) flies at the nearest
    // player and bursts on reaching them (BenevolenceBossChaosBallSpawnSuicideExplosion), leaving Benevolent Ground
    // (CGEBenevolenceBossChaosBallChaosGround: caustic art 22, radius −25%). The fuse, the burst's reach and how long
    // the ground lasts (its 300 s would cover the hall) are chosen.
    const string ChaosBallVariety = "Metadata/Monsters/AtlasMemory/BenevolenceBossChaosBall";
    /// <summary>The orbs' acceleration: +40% movement speed a second of flight, to +200% (chosen: the data has no rate).</summary>
    const int OrbAccelPctPerSecond = 40, OrbMaxAccelPct = 200;
    const string OrbAccelKey = "dread-orb-acceleration";
    const double OrbSteerEvery = 0.4, OrbFuse = 9, OrbBurstAt = 5, OrbBurstRadius = 9,
        OrbGroundSeconds = 20;
    const int OrbGroundArt = 22;
    const double OrbGroundSizeFactor = 2;
    /// <summary>The explode clip's length (chaos_orb.ao, unread: chosen) before the server drops the orb.</summary>
    const double OrbExplodeClip = 0.8;
    const string SteadyKey = "dread-steady";
    int basicsOwed;
    bool restOwed, lastWasDoubleSlam;
    double restUntil;
    /// <summary>The chaos phase's stance index (stance3 of SpectacularDemonBoss.act), whose ChangeToStance1 is a loop.</summary>
    const byte ChaosStance = 2;
    /// <summary>The last stretch of the walk into a rose phase (cells), long enough for the lockstep client to take it.</summary>
    const double ApproachRun = 8;
    int approachLeg;
    double approachFrom;
    readonly List<(uint Id, SpawnedMonster Monster, double Fuse)> orbs = [];
    double nextOrbSteer;

    // Rose phase 2's fire portals: three beams across the hall, away from their row (GSBenevolenceBossEmberTendrilTrigger:
    // ignite, scorch), drawn as a short burning trail; rose phase 3's chaos portals: shots both ways along their axis
    // (MPSBenevolenceBossChaosProjectileTargeted) with Hinder (poewiki). Their timing and reach are chosen.
    const double EmberWidth = 4.5, ChaosShotGap = 0.15;

    double nextMelee, nextAltMelee, nextTeleSlam, nextEyebeam, nextHarness, nextDoubleSlam, nextBarrage, nextVolley, nextChase;
    /// <summary>A rose phase ended: the fight phase after it opens with Harness Memory, before anything else and before
    /// the next rose phase (see <see cref="Intermission"/>).</summary>
    bool harnessOwed;
    /// <summary>The client's copy may stand off the server's cell (<see cref="ResyncFirst"/>).</summary>
    bool resyncOwed;
    /// <summary>How long a cast waits after the copy is put back, and the rose phase's start after the slam's end: a few
    /// lockstep frames (chosen).</summary>
    const double ResyncSettle = 0.25;

    // The uber (BenevolenceBossUBER, MapWorldsMemoryBoss3_Uber; spec from poewiki/PoEDB, user 2026-12-05): eight
    // Eyebeam lasers 45 degrees apart; each rose phase's roses carried by a lesser Incarnation of Neglect (blue) and of
    // Fear (red), dropped where they die; the cold and fire portals' hazards coming back for the rest of the fight once
    // their phase has been; roses growing at random outside the rose phases; the orbs' ground staying for the fight.
    bool Uber => Variety.Id is AtlasBosses.DreadBossUber or AtlasBosses.DreadBossUberGauntlet;
    /// <summary>The lesser Incarnations (MonsterVarieties: BenevolenceBossBlue 600% life, BenevolenceBossRed 520%; their
    /// own .ais under BenevolenceBoss/UBER/Minions).</summary>
    const string NeglectBearerVariety = "Metadata/Monsters/AtlasMemory/IgnoranceBoss/BenevolenceBossBlue",
        FearBearerVariety = "Metadata/Monsters/AtlasMemory/AngerBoss/BenevolenceBossRed";
    /// <summary>The instance's ContentState entries this fight and the roses (MemoryTears, Atlas module: the same
    /// strings) share: a phase whose roses its bearers carry, where each bearer fell, the random rose to grow, and a
    /// burst of two roses held at once.</summary>
    static string UberRoses(int phase) => $"IncarnationOfDread-UberRoses-{phase}";
    static string RoseDrop(int phase, bool blue) => $"IncarnationOfDread-RoseDrop-{phase}-{(blue ? "blue" : "red")}";
    const string StrayRoseKey = "IncarnationOfDread-StrayRose", RoseBurstKey = "IncarnationOfDread-RoseBurst";
    // All chosen (the data has none): where the bearers rise, how often a hazard comes back and a random rose grows,
    // the orbs' ground's "whole fight", the burst's reach.
    const double BearerDistance = 30, UberHazardGap = 9, StrayRoseFirst = 30, StrayRoseGap = 40,
        UberGroundSeconds = 3600, RoseBurstRadius = 8;
    const int UberLasers = 8;
    readonly List<(uint Id, SpawnedMonster Monster, bool Blue, int Phase)> bearers = [];
    double nextHazard, nextStrayRose;
    int hazardTurn, strayRoses;

    /// <summary>What a cast clip still owes at its events (SpectacularDemonBoss.ao), run by <see cref="Ticks"/>.</summary>
    readonly List<(double At, Func<Player, double, Task> Run)> scheduled = [];

    void At(double at, Func<Player, double, Task> run) => scheduled.Add((at, run));

    /// <summary>A cast's events, timed from when the client's clip really starts and at the speed it plays. The order
    /// goes out at the send gate, its start is the lockstep frame it lands in (LockstepOrderStart), and a chilled or
    /// slowed boss plays the clip longer (MonsterBuffedSkillSeconds): timed from the decision at the clip's own pace,
    /// the teleport slam's blink and blast ran ahead of its jump (live 2026-12-05).</summary>
    sealed class ClipTimer(int action, double decided, double clipSeconds, int effect)
    {
        public readonly List<(double At, Func<Player, double, Task> Run)> Events = [];
        public int Action => action;
        public double Decided => decided;
        public double ClipSeconds => clipSeconds;
        public int Effect => effect;
        public void At(double at, Func<Player, double, Task> run) => Events.Add((at, run));
    }

    readonly List<ClipTimer> clips = [];
    /// <summary>How long a cast's order may wait at the send gate before its events run on the decision's clock
    /// (an order never sent: a flinch, a dropped action).</summary>
    const double ClipSendWait = 1.0;

    /// <summary>The events of the cast just ordered (Swing/NoContact, which took the boss's next action number).</summary>
    ClipTimer Clip(Player player, int effect, double now)
    {
        var clip = new ClipTimer(boss.ActionGeneration, now, Attack(player, effect).Seconds, effect);
        clips.Add(clip);
        return clip;
    }

    /// <summary>Each cast whose order has gone out (or never will) hands its events to the schedule.</summary>
    void PlaceClips(Player player, double now)
    {
        foreach (var clip in clips.ToArray())
        {
            double start = clip.Decided, scale = 1;
            if (boss.SwingGeneration == clip.Action && boss.SwingOrderedAt >= clip.Decided - 0.05)
            {
                start = boss.SwingOrderedAt;
                double seconds = boss.BusyUntil - player.LockstepActionTail - start;
                if (seconds > 0 && clip.ClipSeconds > 0) scale = seconds / clip.ClipSeconds;
                Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} skill {clip.Effect} clip starts at {start:0.###}"
                    + $" (decided {clip.Decided:0.###}), {seconds:0.##} s of {clip.ClipSeconds:0.##}");
            }
            else if (now < clip.Decided + ClipSendWait) continue;
            else Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} skill {clip.Effect} order not taken: its events run from the decision");
            clips.Remove(clip);
            foreach (var (at, run) in clip.Events) At(start + at * scale, run);
        }
    }

    /// <summary>A portal phase: its start skill (the clip, SpectacularDemonBoss.act), the stance the boss channels in (its
    /// Idle is the portal_open_epic_loop_01 view), the portals the room's markers take, the projectile its portals fire
    /// and the boss's lines. The element of each start follows its Animation (SpellProjectileCold → cold,
    /// SpellProjectileFire → fire, SpellAreaOfEffect → chaos); the order follows the lines PortalPhase1-3 ("Frozen…",
    /// "Burning…", "Power absolute.").</summary>
    sealed record PortalPhase(string Name, int StartEffect, byte Stance, string PortalType, string LocationType, int ShotEffect,
        ushort[] Lines, string TriangleType, int TriangleShot, int BlastEffect = 0);

    const string PortalArena = "Metadata/Monsters/AtlasMemories/BenevolenceBoss/Arena/";
    /// <summary>The three rose phases (poewiki): a triangle of lightning super portals with the cold pairs (two
    /// portals, the next pair 45 degrees on: ColdPortalLocation1-4); cold super portals with the fire rows (three portals
    /// on one side, FirePortalLocation1-4); fire super portals with the chaos pairs (ChaosPortalLocation1-4). The marker
    /// portals are the plain Arena/*portal objects, the triangle the BulletHellSuperPortals ones.</summary>
    static readonly PortalPhase[] PortalPhases =
    [
        new("cold", AtlasBosses.DreadBulletHellStartColdEffect, 4, PortalArena + "coldportal",
            PortalArena + "ColdPortalLocations/ColdPortalLocation", AtlasBosses.DreadColdProjEffect, [21122, 21123],
            PortalArena + "BulletHellSuperPortals/superlightningportal", AtlasBosses.DreadLightningProjEffect),
        new("fire", AtlasBosses.DreadBulletHellStartFireEffect, 5, PortalArena + "fireportal",
            PortalArena + "FirePortalLocations/FirePortalLocation", AtlasBosses.DreadFireProjEffect, [21124, 21125, 21126],
            PortalArena + "BulletHellSuperPortals/supercoldportal", AtlasBosses.DreadColdProjEffect),
        // chaosportal.ot's pulse plays chaos_blast_telegraph.ao; GSBenevolenceBossEyebeamBlastBulletHellVariant (its fire
        // converted to chaos) lands under it.
        new("chaos", AtlasBosses.DreadBulletHellStartEffect, 2, PortalArena + "chaosportal",
            PortalArena + "ChaosPortalLocations/ChaosPortalLocation", AtlasBosses.DreadChaosProjEffect, [21127, 21128],
            PortalArena + "BulletHellSuperPortals/superfireportal", AtlasBosses.DreadFireProjEffect, BlastEffect: 7641),
    ];
    /// <summary>The super portals' triangle around the middle: no marker places them (arena.arm has none), so their
    /// distance and turn are chosen. Out towards the hall's edge, as live: the edge is 73-82 cells from the middle there
    /// (the fire rows, FirePortalLocation1-4); at 24 cells they stood packed round the boss (live 2026-12-10).</summary>
    const double TriangleRadius = 50, TriangleMaxRadius = 120, TriangleEdgeGap = 6, TriangleTurn = Math.PI / 4;

    /// <summary>portal_open_epic_start_01 (1333 ms, hideboss at 1.17 s), portal_open_epic_loop_01 (2400 ms, summon_check
    /// at its start), portal_open_epic_end_01 (1366 ms) in the boss's rig.amd; four marker sets (*PortalLocation1-4).</summary>
    const double PortalStartClip = 1.333, PortalHideAt = 1.17, PortalEndClip = 1.366;
    const int PortalWaves = 4;
    // GrantedEffect 3903's stat set 3915: ground_ice_art_variation 9, base_skill_effect_duration 4000; chill 10% base
    // with chill_effect_+% 200.
    // Its chill: 25% (poewiki; chill 10% with chill_effect_+% 200 would be 30%).
    const int ColdGroundArt = 9, ColdGroundChill = 25;
    /// <summary>The starts' 30 s cooldown (GrantedEffectsPerLevel) after a phase ends; the first one 20 s into the
    /// fight (live 3.30 recording: cold at 20 s, fire and chaos 24-39 s after the knockdowns); the pulse after the portals
    /// open and the chaos blast after it (chosen). A phase lasts until both its roses are back (18-21 s there), at most
    /// <see cref="PortalPhaseMax"/>.</summary>
    const double PulseAfter = 0.8, ChaosBlastAfter = 1.0, ChaosBlastRadius = 9,
        PortalPhaseMax = 120, ZanaCalloutFirst = 3, ZanaCalloutGap = 12;
    /// <summary>teleport_slam_01's length (4.47 s): the slam to the middle that opens a rose phase.</summary>
    const double TeleSlamClip = 4.47;
    /// <summary>knockdown_bwd_01 (ChangeToStance4, 5.17 s; its knockdown event at 0.92 s, when <c>stunned</c> 1 plays
    /// comb_explosion_01.epk).</summary>
    const double KnockdownClip = 5.17, KnockdownAt = 0.92;
    int portalGeneration, portalPhaseNumber;
    bool inPortalPhase, phaseOpening;
    double portalPhaseStart;
    /// <summary>The open portals and their types; those closing until their removal.</summary>
    readonly List<(uint Id, string Type)> portals = [];
    readonly List<uint> closing = [];

    protected override async Task Ticks(Player player, double now)
    {
        await SealArena(player, now);
        await TickTendrils(player, now);
        await TickCentipede(player, now);
        // A player who came in after the music began hears it too.
        if (musicOn)
            foreach (var peer in Present())
                if (musicSynced.Add(peer)) await AreaEnvironments.Sync(peer, "0x00df Incarnation of Dread music (joined)");
        // Nobody left to fight (dead, gone, disconnected): the phase ends, so a returning player finds the boss fighting.
        if (inPortalPhase && Watchers().Length == 0) await EndPortalPhase(player, aborted: true);
        // Both of the phase's roses brought to it (MemoryTears, Atlas module) knock it down and end the phase; without
        // them the phase ends on its own.
        else if (inPortalPhase && player.Instance.HasState(RosesReturned(portalPhaseNumber)))
        {
            // The two roses together burst on it (rose_comb_explode.ao, the roses' combination): nothing showed the
            // moment (live 2026-12-10).
            await Effect(player, boss.Walk.Position(now), RoseExplodeArt, 2.5, 1);
            await EndPortalPhase(player, aborted: false, knockdown: true);
        }
        else if (inPortalPhase && now >= portalPhaseStart + PortalPhaseMax)
            await EndPortalPhase(player, aborted: false);
        PlaceClips(player, now);
        foreach (var due in scheduled.Where(s => s.At <= now).ToArray())
        {
            scheduled.Remove(due);
            await due.Run(player, now);
        }
        await SteerChaosOrbs(player, now);
        if (Uber && introStep >= 4 && !boss.Dead)
        {
            TickBearers(player, now);
            await UberHazards(player, now);
            StrayRose(player, now);
            await RoseBurst(player);
        }
    }

    /// <summary>The uber's rose bearers: a lesser Incarnation of Neglect (the blue rose) and of Fear (the red), across
    /// the middle from each other. Each drops its rose where it dies (MemoryTears grows it there). One that cannot be
    /// made leaves its rose at once, so the phase can still end.</summary>
    async Task SpawnRoseBearers(Player player, int phase)
    {
        var middle = Stage(player);
        double angle = Random.Shared.NextDouble() * Math.Tau;
        foreach (var (path, blue, turn) in new[] { (NeglectBearerVariety, true, 0.0), (FearBearerVariety, false, Math.PI) })
        {
            var at = player.Layout.Near((middle.X + (int)Math.Round(Math.Cos(angle + turn) * BearerDistance),
                middle.Y + (int)Math.Round(Math.Sin(angle + turn) * BearerDistance)));
            SpawnedMonster? spawned = null;
            uint bearer = 0;
            if (Monsters.Find(path) is { Supported: true } variety && variety.Id == path)
                bearer = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Unique, at.X, at.Y, friendly: false,
                    owned: (_, m) => { m.NoRewards = true; spawned = m; });
            if (bearer == 0 || spawned is null)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} rose bearer {path} cannot be created: its rose grows at ({at.X}, {at.Y})");
                player.Instance.ContentState[RoseDrop(phase, blue)] = $"{at.X},{at.Y}";
                continue;
            }
            bearers.Add((bearer, spawned, blue, phase));
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} rose bearer 0x{bearer:x} ({(blue ? "Neglect, blue" : "Fear, red")}) at ({at.X}, {at.Y})");
        }
    }

    void TickBearers(Player player, double now)
    {
        foreach (var bearer in bearers.ToArray())
        {
            bool here = player.Area.Monsters.TryGetValue(bearer.Id, out var present) && ReferenceEquals(present, bearer.Monster);
            if (here && !bearer.Monster.Dead && bearer.Monster.Life > 0) continue;
            bearers.Remove(bearer);
            var at = player.Layout.Near(bearer.Monster.Walk.Position(now));
            player.Instance.ContentState[RoseDrop(bearer.Phase, bearer.Blue)] = $"{at.X},{at.Y}";
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} rose bearer 0x{bearer.Id:x} fell: {(bearer.Blue ? "blue" : "red")} rose at ({at.X}, {at.Y})");
        }
    }

    /// <summary>The bearers still standing go with their phase (it ended without them, or the fight did).</summary>
    async Task RemoveBearers(Player player)
    {
        foreach (var bearer in bearers.ToArray())
        {
            bearers.Remove(bearer);
            if (player.Area.Monsters.Remove(bearer.Id, out var m)) m.Dead = true;
            await SendWorldRemoval(player, bearer.Id, $"0x02bd Dread rose bearer 0x{bearer.Id:x} removed");
        }
    }

    /// <summary>The uber's hazards add up: once the cold rose phase has been, its portals open again every few seconds
    /// for the rest of the fight (chilled ground), and the fire phase's too once it has been (the beams), taking turns;
    /// through a later rose phase as well.</summary>
    async Task UberHazards(Player player, double now)
    {
        int been = Math.Min(2, inPortalPhase ? portalPhaseNumber - 1 : portalPhaseNumber);
        if (been <= 0 || now < nextHazard) return;
        nextHazard = now + UberHazardGap;
        var phase = PortalPhases[hazardTurn++ % been];
        await PortalWave(player, phase, Random.Shared.Next(1, PortalWaves + 1), portalGeneration, now, repeat: false);
    }

    /// <summary>Outside the rose phases a rose grows now and then (MemoryTears grows it, of either colour): picked up, it
    /// weighs on its bearer as the phase roses do; one held while touching another bursts.</summary>
    void StrayRose(Player player, double now)
    {
        if (inPortalPhase || phaseOpening || now < nextStrayRose) return;
        nextStrayRose = now + StrayRoseGap;
        bool blue = Random.Shared.Next(2) == 0;
        player.Instance.ContentState[StrayRoseKey] = $"{++strayRoses},{(blue ? "blue" : "red")}";
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} random {(blue ? "blue" : "red")} rose {strayRoses}");
    }

    /// <summary>Two roses at once (MemoryTears names where): they burst on their bearer (rose_comb_explode.ao), with
    /// Scorch, Sap, Brittle and Hinder, Ignite, Chill and Shock (poewiki; their lengths are the ailments' own).</summary>
    async Task RoseBurst(Player player)
    {
        if (!player.Instance.ContentState.TryRemove(RoseBurstKey, out var burst)) return;
        var v = burst.Split(',');
        if (v.Length < 3 || !int.TryParse(v[1], out int x) || !int.TryParse(v[2], out int y)) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} two roses burst at ({x}, {y})");
        await Effect(player, (x, y), RoseExplodeArt, 2);
        // The boss's own hit (GSBenevolenceBossShrinkingFireNova deals none: Attack's fallback), a third each of fire,
        // cold and lightning so that each of its ailments can land.
        var hit = Attack(player, AtlasBosses.DreadShrinkingNovaEffect);
        var elemental = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, 34)
            .AddSkill(DamageType.Physical, DamageType.Cold, 33).AddSkill(DamageType.Physical, DamageType.Lightning, 33);
        hit = hit with
        {
            Damage = hit.Damage.Convert(elemental),
            Ailments = new(100, 0, 100, 0, 0, 0) { SourceStats = k => k == Stat.ChanceToInflictScorchBrittleSapPct ? 100 : 0 },
            HitDebuffs = [.. hit.HitDebuffs.Where(d => d != AtlasBosses.HinderOnHit), AtlasBosses.HinderOnHit],
        };
        await Blast(player, (x, y), RoseBurstRadius, hit, draw: false);
    }

    /// <summary>A Volatile Orb rises ahead of the boss, fanned out by its contact (<paramref name="slot"/>).</summary>
    async Task SpawnChaosOrb(Player player, int slot, double now)
    {
        if (inPortalPhase || phaseOpening || boss.Dead || NearestPlayerAt(now) is not { } aim) return;
        if (Monsters.Find(ChaosBallVariety) is not { Supported: true } variety || variety.Id != ChaosBallVariety)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} volatile orb: {ChaosBallVariety} cannot be created");
            return;
        }
        var from = boss.Walk.Position(now);
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X) + (slot - 1.5) * Math.PI / 6;
        // Out of its mouth (the portal in its body), small, then swelling to its size before it flies (live 2026-12-10):
        // it rose 8 cells ahead at full size before. Layout.Near looks 6-20 cells off: the cell itself when walkable.
        var mouth = (X: from.X + (int)Math.Round(Math.Cos(facing) * OrbMouth), Y: from.Y + (int)Math.Round(Math.Sin(facing) * OrbMouth));
        var at = player.Layout.Walkable?.Invoke(mouth.X, mouth.Y) != false ? mouth : player.Layout.Near(mouth);
        SpawnedMonster? spawned = null;
        // Hostile, as the boss's minion is: a friendly monster takes no orders (MonsterActionCurrent), and the orbs stood
        // where they rose until their fuse ran out (live 2026-12-05, 14:45). Scripted: the monster AI leaves it to this.
        uint orb = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, friendly: false,
            scripted: true, extraStats: [(Stat.BaseCannotBeDamaged, 1)],
            // The client's stat alone left it killable here: the player's Vaal Ice Shot killed all four (kill effects,
            // Herald of Purity sentinels), and the dead orbs burst where they fell when their fuse ran out (live
            // 2026-12-05, 15:02). DamageImmune is the server's own no-damage; NonBlocking lets players and the boss through.
            owned: (_, m) => { m.NoRewards = true; m.DamageImmune = true; m.NonBlocking = true; spawned = m; });
        if (orb == 0 || spawned is null) return;
        // It forms out of the portal (ChaosBallVolatile.act: Emerge2 = form_portal, small to its size), then flies: an
        // actor_scale write never showed on the client (live 2026-12-10, twice).
        await PlayBasic(player, orb, at, "Emerge2");
        orbs.Add((orb, spawned, now + OrbExtraFuse + OrbFuse));
        // It rushes the player the moment it is out (live 2026-12-10: it waited for its form clip).
        nextOrbSteer = now;
    }

    /// <summary>The orbs fly at the nearest player; one that reaches them, or whose fuse runs out, bursts.</summary>
    async Task SteerChaosOrbs(Player player, double now)
    {
        if (orbs.Count == 0) return;
        bool steer = now >= nextOrbSteer;
        if (steer) nextOrbSteer = now + OrbSteerEvery;
        foreach (var orb in orbs.ToArray())
        {
            // One that is no longer in the area (killed, removed) goes without bursting.
            if (orb.Monster.Dead || !player.Area.Monsters.TryGetValue(orb.Id, out var present) || !ReferenceEquals(present, orb.Monster))
            {
                orbs.Remove(orb);
                continue;
            }
            var at = orb.Monster.Walk.Position(now);
            var target = Watchers().MinBy(p => Distance(at, p.Walk.Position(now)));
            if (target is null || now >= orb.Fuse || Distance(at, target.Walk.Position(now)) <= OrbBurstAt)
            {
                await BurstChaosOrb(player, orb, now);
                continue;
            }
            if (!steer) continue;
            var to = target.Walk.Position(now);
            uint orbId = orb.Id;
            var m = orb.Monster;
            // They speed up as they fly (poewiki: "accelerating towards the player"): movement_velocity_+% rises with
            // their age; the ailment pass carries it to the server's walk and the client's actor (temporary stats).
            int faster = (int)Math.Min(OrbMaxAccelPct, OrbStartSpeedPct + Math.Max(0, now - (orb.Fuse - OrbFuse)) * OrbAccelPctPerSecond);
            faster -= faster % 10;
            if (!m.TemporaryStats.TryGetValue(OrbAccelKey, out var held) || held.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) != faster)
                m.SetTemporaryStats(OrbAccelKey, new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = faster });
            int generation = ++m.ActionGeneration;
            await SendMonsterAction(player, orbId, m, generation, () =>
            {
                double t = AreaTime(player);
                var here = m.Walk.Position(t);
                if (player.Connection.LockstepClient && !LockstepTakesMove(here, to)) return null;
                m.Walk.Order(to.X, to.Y, t);
                ushort sequence = player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence();
                return InstanceProtocol.ActionStarted(orbId, here.X, here.Y, to.X, to.Y, AtlasBosses.MoveSkill, sequence,
                    player.MonsterOrderFlags);
            }, $"Dread volatile orb 0x{orbId:x} flies to {to}");
        }
    }

    async Task BurstChaosOrb(Player player, (uint Id, SpawnedMonster Monster, double Fuse) orb, double now)
    {
        orbs.Remove(orb);
        bursting.Add(orb.Id);
        var at = orb.Monster.Walk.Position(now);
        // Live the orb swells, then bursts: it plays its own BenevolenceBossChaosBallSpawnSuicideExplosion (ChaosBallVolatile
        // .act) where it stops, and the burst lands at the clip's end; it burst on contact before (live 2026-12-10).
        // Live it stops, charges (ChaosBallVolatile.act ChangeToStance2 = charge: its colour deepens, the warning) for
        // OrbChargeSeconds, then explodes (its own BenevolenceBossChaosBallSpawnSuicideExplosion, the explode clip) and
        // the ground is there at once (live 2026-12-10). Its hit and ground land with the explode order.
        var m = orb.Monster;
        if (!boss.Dead && m.SkillIds.FirstOrDefault(s => s.Effect == AtlasBosses.DreadChaosOrbExplosionEffect) is { Id: > 0 } own)
        {
            m.Walk.Teleport(at.X, at.Y, now);
            ++m.ActionGeneration;
            await PlayBasic(player, orb.Id, at, "ChangeToStance2");
            At(now + OrbChargeSeconds, async (player, t) =>
            {
                // A phase change or the cleanup can take the charging orb away first.
                if (!bursting.Contains(orb.Id)) return;
                if (boss.Dead) { await RemoveChaosOrb(player, orb.Id); return; }
                var aim = NearestPlayerAt(t) ?? at;
                int generation = ++m.ActionGeneration;
                await SendMonsterAction(player, orb.Id, m, generation, () =>
                {
                    ushort sequence = player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence();
                    return InstanceProtocol.ActionStarted(orb.Id, at.X, at.Y, aim.X, aim.Y, own.Id, sequence, player.MonsterOrderFlags);
                }, $"Dread volatile orb 0x{orb.Id:x} explodes");
                // The orb's own clip draws the burst: drawn again as the boss's skill it went off on the boss.
                await BurstAt(player, at, draw: false);
                // Its .ot deletes it at the clip's end; the server's record goes then too.
                At(t + OrbExplodeClip, (player, _) => RemoveChaosOrb(player, orb.Id));
            });
            return;
        }
        await RemoveChaosOrb(player, orb.Id);
        if (!boss.Dead) await BurstAt(player, at);
    }

    async Task BurstAt(Player player, (int X, int Y) at, bool draw = true)
    {
        await Blast(player, at, OrbBurstRadius, Attack(player, AtlasBosses.DreadChaosOrbExplosionEffect), draw);
        var perSecond = AtlasBosses.DamageOverTime(player, AtlasBosses.DreadChaosOrbGroundEffect, boss.Level);
        if (GroundKindOf("CausticCloud", OrbGroundArt) is { ArtCells: > 0 } ground)
            await PlaceHostileGround(player, id, ground,
                new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = (int)Math.Round(perSecond[DamageType.Chaos].Max * 60) },
                // Twice the size it had: live it is at least twice as big (2026-12-10).
                at, ground.ArtCells * 0.75 * OrbGroundSizeFactor, Uber ? UberGroundSeconds : OrbGroundSeconds);
    }

    async Task RemoveChaosOrb(Player player, uint id)
    {
        bool tracked = bursting.Remove(id);
        bool present = player.Area.Monsters.Remove(id, out var orb);
        if (present) orb.Dead = true;
        if (!tracked && !present) return;
        await SendWorldRemoval(player, id, $"0x02bd Dread volatile orb 0x{id:x} removed");
    }

    /// <summary>The orbs go without bursting (a rose phase, the fight's end).</summary>
    async Task ClearChaosOrbs(Player player)
    {
        foreach (var orb in orbs.ToArray()) await RemoveChaosOrb(player, orb.Id);
        orbs.Clear();
        foreach (uint orb in bursting.ToArray()) await RemoveChaosOrb(player, orb);
        foreach (uint spike in iceSpikes) await SendWorldRemoval(player, spike, $"0x02bd Dread ice spike 0x{spike:x}");
        iceSpikes.Clear();
    }

    /// <summary>What the timed callbacks remove (At): an orb charging its burst, once out of <see cref="orbs"/>, and the
    /// Double Front Slam's ice spike. The fight's end or stop removes them too, when it comes first.</summary>
    readonly HashSet<uint> bursting = [], iceSpikes = [];

    /// <summary>The fight stopped (a module reload, the instance closing) before their callbacks ran.</summary>
    void RetireLooseObjects()
    {
        uint[] orbIds = [.. orbs.Select(o => o.Id), .. bursting], spikes = [.. iceSpikes];
        orbs.Clear(); bursting.Clear(); iceSpikes.Clear();
        if (orbIds.Length == 0 && spikes.Length == 0) return;
        var area = fightWorld.Area;
        void Drop(GameArea world)
        {
            foreach (uint orb in orbIds)
                if (world.Monsters.Remove(orb, out var monster)) monster.Dead = true;
        }
        if (area.Driven && !area.Owned) area.Defer(Drop);
        else Drop(area);
        ArenaHazards.RetireObjects(area, [.. orbIds, .. spikes]);
    }

    /// <summary>A beam from <paramref name="from"/> toward <paramref name="toward"/>: the client draws the skill there and
    /// every watcher within <paramref name="width"/> of the line is hit.</summary>
    async Task LineBlast(Player player, (int X, int Y) from, (int X, int Y) toward, double length, double width,
        MonsterAttack attack)
    {
        var end = player.Layout.Near(Beyond(from, toward, length));
        await Draw(attack, end);
        double now = AreaTime(player);
        foreach (var peer in Watchers())
            if (LineDistance(peer.Walk.Position(now), from, end) <= width) await Hit(peer, attack, from);
    }

    protected override async Task Act(Player player, double now)
    {
        // Nothing the player does shoves or stuns it out of its clips: a warcry moved it and broke its animation, and a
        // Leap Slam landing on it pushed it aside in its rose phase (live 2026-12-10; KnockbackAllowed reads the stat).
        // A temporary stat, as the orbs' speed, so the stats graph keeps it; its knockdown is scripted, not a stun.
        if (!boss.Dead && !boss.TemporaryStats.ContainsKey(SteadyKey))
            boss.SetTemporaryStats(SteadyKey, new Dictionary<uint, int> { [Stat.CannotBeKnockedBack] = 1, [Stat.BaseCannotBeStunned] = 1 });
        if (inPortalPhase) boss.KnockbackPending = null;
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (introStep < 4)
        {
            // Measured from the pulpit where Valdo speaks (the boss waits there, hidden): the memory plays once the
            // player has come up to the stairs and sees it, not while they are still crossing the hall.
            await Intro(player, now, distance);
            return;
        }
        // The boss bar at the top of the screen (SpectacularDemonBoss.ot boss_life_bar): StartFight's went nowhere, as the
        // boss, hidden through its memory, was still asleep to the wake zone when it was revealed (no bar after the
        // memory, live 2026-12-05). Sent again until the boss's state carries it.
        if (boss.States?.TryGet("boss_life_bar", out int bar) == true && bar == 0 && !boss.Asleep)
        {
            boss.BossBarShown = true;
            await SendToAreaMembers(Present(), peer => ShowBossLifeBar(id, boss, peer));
        }
        if (Settling(now)) return;

        // Its basic attacks come between its skills: with a skill nearly always ready they came last and never played
        // (no melee in a whole fight, live 2026-12-10, 17:33). After a skill it owes BasicsBetweenSkills of them while
        // the player stays within its reach (AltMeleeRange); one who keeps away frees it.
        if (basicsOwed > 0 && distance > AltMeleeRange + 4) basicsOwed = 0;
        // A rest after each big skill (SkillRest, from the moment its clip is over): with none they ran back to back,
        // a Teleport Slam 0.2 s after a Double Slam's end with no dive seen (live 2026-12-10, 18:27: 12 of 14 such
        // pairs under 0.6 s apart). The first free moment after a big skill starts the rest.
        if (restOwed) { restOwed = false; restUntil = now + SkillRest; }
        bool skills = basicsOwed == 0 && now >= restUntil;
        // Teleport Slam (teleport_slam_01, 4.47 s): the telegraph at 1.09 s where the player stood, gone at 1.59 s,
        // back there at 1.95 s, GABenevolenceTeleSlam at tele_in 2.79 s.
        if (skills && now >= nextTeleSlam && distance is > TeleSlamMinRange and <= 70)
        {
            if (await ResyncFirst(player, now)) return;
            nextTeleSlam = now + TeleSlamCooldown; basicsOwed = BasicsBetweenSkills; restOwed = true; lastWasDoubleSlam = false;
            await TeleSlam(player, player.Layout.Near(playerAt), now, target);
            return;
        }
        // Eyebeam Blast ("Awaken."/"Unmake."; eyebeam_blast_01, 5.67 s): the beam follows the player through its contacts
        // (1.3-1.9 s) and GSBenevolenceBossEyebeamBlast lands where it ends at 3.55 s; the uber adds four ice blasts
        // (uber_blast 3.7-4.15 s).
        if (skills && SecondPhase && now >= nextEyebeam && distance <= 60)
        {
            if (await ResyncFirst(player, now)) return;
            nextEyebeam = now + EyebeamCooldown; basicsOwed = BasicsBetweenSkills; restOwed = true; lastWasDoubleSlam = false;
            NoContact(player, AtlasBosses.DreadEyebeamCastEffect);
            var clip = Clip(player, AtlasBosses.DreadEyebeamCastEffect, now);
            await Say(EyebeamLines, now);
            // Live (2026-12-10): it faces one way and charges (the clip's blue build-up), a ring of lightning orbs round it
            // with a few gaps; then its laser fires straight ahead eyebeam.shots times and the ring's orbs fly out. The
            // orbs are MPSBenevolenceBossLightningProjectile's, the laser BenevolenceBossCelestialBeam's art with
            // MPSBenevolenceBossEyebeamBlast's lightning; it fired once, following the player, before.
            var nova = Attack(player, AtlasBosses.DreadLightningProjEffect);
            var laser = Attack(player, AtlasBosses.DreadCelestialBeamEffect);
            var lightning = Attack(player, AtlasBosses.DreadEyebeamCastEffect);
            var facing = playerAt;
            int shots = Math.Max(1, EyebeamShots);
            double first = EyebeamFirstShot, gap = EyebeamShotGap;
            for (int i = 0; i < shots; i++)
            {
                bool opening = i == 0;
                clip.At(first + i * gap, async (player, t) =>
                {
                    var origin = boss.Walk.Position(t);
                    var ends = EyebeamEnds(player, origin, facing);
                    foreach (var end in ends) await Draw(laser, end);
                    foreach (var peer in Watchers())
                        if (ends.Any(end => LineDistance(peer.Walk.Position(t), origin, end) <= EyebeamWidth))
                            await Hit(peer, lightning, origin);
                    // The first shot sends the ring out: EyebeamRingOrbs directions round it, EyebeamRingGaps of them
                    // left empty (spread round the ring, never the same) so there is a way through.
                    if (!opening || nova.Projectile is not { } shot) return;
                    int count = Math.Max(4, EyebeamRingOrbs), holes = Math.Clamp(EyebeamRingGaps, 0, count - 1);
                    var skipped = new HashSet<int>();
                    int start = AreaRng(player).Next(count);
                    for (int h = 0; h < holes; h++) skipped.Add((start + h * count / Math.Max(1, holes)) % count);
                    var ring = new List<(double, double)>();
                    for (int k = 0; k < count; k++) if (!skipped.Contains(k)) ring.Add((0, k * Math.Tau / count));
                    int action = boss.ActionGeneration;
                    foreach (var peer in Watchers())
                        LaunchMonsterProjectileSweep(peer, id, boss, nova with { Range = EyebeamLength }, shot, action, facing, boss.NextSequence(), ring);
                });
            }
            return;
        }
        if (SecondPhase && (harnessOwed || skills && now >= nextHarness && distance <= 45))
        {
            if (await ResyncFirst(player, now)) return;
            await Harness(player, now);
            return;
        }
        // Double Front Slam ("Unbridled reverie."/"Consequence."; double_front_slam_02, 5.83 s): the Ice Crash lands at
        // the clip's contact (1.76 s; 50% of it cold); at its beam event (4.46 s) GSBenevolenceBossEyebeamIceBlast
        // (cold_beam_blast.ao, GeometryAttack 1207; base_chance_to_freeze_% 50) fires the cold beam ahead of it, the
        // way it faced at end_face (1.66 s).
        // Never two in a row: the second one's ice spike and beam did not show on the client (live 2026-12-10).
        if (skills && !lastWasDoubleSlam && now >= nextDoubleSlam && distance <= DoubleSlamRange)
        {
            if (await ResyncFirst(player, now)) return;
            nextDoubleSlam = now + DoubleSlamCooldown; basicsOwed = BasicsBetweenSkills; restOwed = true; lastWasDoubleSlam = true;
            Swing(player, AtlasBosses.DreadDoubleFrontSlamEffect, area: true, radius: 14);
            var clip = Clip(player, AtlasBosses.DreadDoubleFrontSlamEffect, now);
            await Say(DoubleSlamLines, now);
            var beam = Attack(player, AtlasBosses.DreadEyebeamIceEffect);
            (int X, int Y) faced = playerAt;
            clip.At(1.66, (player, t) => { if (NearestPlayerAt(t) is { } aim) faced = aim; return Task.CompletedTask; });
            // The slam cracks the ground ahead (BenevolenceBossIceCascadeSlam, cascade_iceorb.ao) and raises an ice spike
            // at its end (BenevolenceBossIceOrb, ice_orb.ao); the cold beam then sets it off (its explode state) in a
            // burst of cold round it (ice_nova.ao, BenevolenceBossIceNovaSlam). Neither was there (live 2026-12-10).
            uint spike = 0;
            (int X, int Y) spikeAt = default;
            clip.At(1.76, async (player, t) =>
            {
                var from = boss.Walk.Position(t);
                // At the crack's end, a fixed reach ahead of it: it is there for those who keep away. Aimed at the
                // player's own cell (IceSpikeAhead from the boss, whoever stood there) it fell on a melee player (live
                // 2026-12-10, 16:00 and 16:02); a faced point too close gives no way, so the boss's own facing stands.
                if (Distance(from, faced) < 1) faced = Beyond(from, (from.X + 1, from.Y), 1);
                var end = Beyond(from, faced, IceSpikeAhead);
                spikeAt = player.Layout.Walkable?.Invoke(end.X, end.Y) == true ? end : player.Layout.Near(end);
                // The crack's art runs along its local −Y, as the fire tendril's (IceCrackTurnDegrees lines it up with the slam).
                await Effect(player, from, IceCascadeArt, 1.5, 1, (float)(Math.Atan2(faced.Y - from.Y, faced.X - from.X) + IceCrackTurnDegrees * Math.PI / 180));
                if (MemoryArena.Points(player, ArenaDoorType).FirstOrDefault() is { } template)
                    spike = await MemoryArena.Spawn(player, template with { X = spikeAt.X, Y = spikeAt.Y, Type = IceSpikeType, Model = "", Rotation = 0 });
                if (spike != 0) iceSpikes.Add(spike);
            });
            clip.At(4.46, async (player, t) =>
            {
                await LineBlast(player, boss.Walk.Position(t), faced, ColdBeamLength, ColdBeamWidth, beam);
                // Cleared by a rose phase or the cleanup before the beam met it.
                if (spike == 0 || !iceSpikes.Contains(spike)) return;
                await MemoryArena.SetState(player, spike, IceSpikeType, "explode", 1);
                await Effect(player, spikeAt, IceNovaArt, 1.5, (float)(IceSpikeBlastRadius / IceNovaArtCells));
                await Blast(player, spikeAt, IceSpikeBlastRadius, beam, draw: false);
                uint gone = spike;
                At(t + 1.2, (player, _) => iceSpikes.Remove(gone)
                    ? SendWorldRemoval(player, gone, $"0x02bd Dread ice spike 0x{gone:x}") : Task.CompletedTask);
            });
            return;
        }
        // Centipede Barrage ("Hubris unyielding."/"Influence and power."; centipede_barage_01, 5.87 s): released at the
        // clip's contact.
        // The single and array triggers both use the same 9543 hit, once per target per cast.
        if (skills && now >= nextBarrage && distance <= 60)
        {
            if (await ResyncFirst(player, now)) return;
            nextBarrage = now + BarrageCooldown; basicsOwed = BasicsBetweenSkills; restOwed = true; lastWasDoubleSlam = false;
            Swing(target, AtlasBosses.DreadCentipedeEffect);
            var clip = Clip(player, AtlasBosses.DreadCentipedeEffect, now);
            clip.At(1.7, (runner, at) =>
            {
                if (clip.Action == boss.ActionGeneration) StartCentipede(boss.Walk.Position(at), playerAt, at);
                return Task.CompletedTask;
            });
            await Say(BarrageLines, now);
            return;
        }
        // Volatile Orbs ("In the depths of her mind…"/"In the darkest part of your mind…"; portal_open_01, 5.53 s):
        // SSMBenevolenceBossChaosProjectile summons a BenevolenceBossChaosBall at each of the clip's four contacts
        // (1.85, 2.55, 3.25, 3.95 s), which flies at the nearest player (poewiki).
        if (skills && now >= nextVolley && distance > MeleeRange && distance <= 60 && orbs.Count == 0)
        {
            if (await ResyncFirst(player, now)) return;
            nextVolley = now + VolleyGap; basicsOwed = BasicsBetweenSkills; restOwed = true; lastWasDoubleSlam = false;
            NoContact(player, AtlasBosses.DreadChaosOrbSummonEffect);
            var clip = Clip(player, AtlasBosses.DreadChaosOrbSummonEffect, now);
            await Say(VolleyLines, now);
            double[] contacts = [1.85, 2.55, 3.25, 3.95];
            for (int i = 0; i < contacts.Length; i++)
            {
                int slot = i;
                clip.At(contacts[i], (player, t) => SpawnChaosOrb(player, slot, t));
            }
            return;
        }
        // Alt Melee (attack_01, 3.53 s): its cascadeslam event (1.91 s) sends GABenevolenceBossCascadeSlam down a line
        // toward the player.
        if (now >= nextAltMelee && distance <= AltMeleeRange)
        {
            if (await ResyncFirst(player, now)) return;
            nextAltMelee = now + CascadeCooldown;
            if (basicsOwed > 0) basicsOwed--;
            NoContact(player, AtlasBosses.DreadAltMeleeEffect);
            var clip = Clip(player, AtlasBosses.DreadAltMeleeEffect, now);
            var cascade = Attack(player, AtlasBosses.DreadCascadeSlamEffect);
            // GABenevolenceBossCascadeSlam draws its own line (cascade_phys.ao, GeometryAttack 1176) toward the player;
            // its hits land along it.
            clip.At(1.91, (player, _) => Draw(cascade, playerAt));
            for (int i = 0; i < 4; i++)
            {
                var at = player.Layout.Near(Beyond(pos, playerAt, 6.5 + 6 * i));
                clip.At(1.91 + 0.12 * i, (player, _) => Blast(player, at, 6, cascade, draw: false));
            }
            return;
        }
        if (distance <= MeleeRange && now >= nextMelee)
        {
            if (await ResyncFirst(player, now)) return;
            nextMelee = now + HeadbuttCooldown;
            if (basicsOwed > 0) basicsOwed--;
            Swing(player, AtlasBosses.UniqueMeleeEffect);
            return;
        }
        if (now >= nextTendrils && distance <= 65)
        {
            nextTendrils = now + 14;
            const int cast = AtlasBosses.DreadEmberTendrilsEffect;
            SwingWith(target, Attack(player, cast) with { NoContact = true, Damage = DamagePacket.Empty }, cast);
            tendrilStart = (boss.ActionGeneration, pos, playerAt, now + .6);
            return;
        }
        if (distance > MeleeRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            await Move(player, ChaseTarget(player, pos, playerAt), now);
            walkResyncOwed = true;
        }
    }

    /// <summary>The client's copy of the boss and the server's can stand apart after a walk (the client's own steps) or
    /// Teleport Slam (its 0x1b7 in the middle of the clip): the next order then names a cell the copy is not on, and the
    /// copy walks there first, running on the spot with no clip, as long as the order lasts (live 2026-12-05, 16:43:
    /// Centipede Barrage after a Teleport Slam, and each rose phase's start after the slam to the middle; 16:22: the
    /// nova after one). Before the next cast the copy is put on the server's cell (0x1b7, framed), and the cast waits
    /// a moment so that it reaches the client in a later frame than the move.</summary>

    bool walkResyncOwed;
    double walkWaitFrom = -1;
    const double WalkSettleMax = 2;

    async Task<bool> ResyncFirst(Player player, double now)
    {
        // After a walk the next cast waits for the walk's end (both copies end it on the same cell) instead of blinking
        // the body over: the blinks looked like teleports (live 2026-12-10, "qu'il marche tranquillement"). One that
        // has not stopped after WalkSettleMax is put right as before.
        if (walkResyncOwed && !resyncOwed)
        {
            if (boss.Walk.Moving(now))
            {
                if (walkWaitFrom < 0) walkWaitFrom = now;
                if (now - walkWaitFrom < WalkSettleMax) return true;
                resyncOwed = true;
            }
            walkResyncOwed = false;
            walkWaitFrom = -1;
        }
        if (!resyncOwed) return false;
        walkResyncOwed = false;
        walkWaitFrom = -1;
        resyncOwed = false;
        await FramedTeleport(player, boss.Walk.Position(now), now);
        busyUntil = Math.Max(busyUntil, now + ResyncSettle);
        return true;
    }

    void NextAfterIntro(double at)
    {
        nextMelee = nextAltMelee = at;
        nextVolley = at + 3;
        nextDoubleSlam = at + 4;
        nextTeleSlam = at + 6;
        nextBarrage = at + 8;
        nextEyebeam = at + 12;
        nextHarness = at + 18;
        harnessOwed = false;
        nextStrayRose = at + StrayRoseFirst;
        nextHazard = at;
        // Its rose phases: the life gate (a controller rebuilt by a module reload finds the boss spawned before it).
        boss.LifePhases ??= AtlasBosses.Phases(Variety!);

    }

    /// <summary>Harness Memory (tentacle_wing_beat_02, 6.67 s): GSBenevolenceBossTantacleWave along its front at contact
    /// 1.25 s, GSBenevolenceBossShrinkingFireNova around it at erupt 5.55 s.</summary>
    async Task Harness(Player player, double now)
    {
        harnessOwed = false;
        nextHarness = now + HarnessCooldown; basicsOwed = BasicsBetweenSkills; restOwed = true; lastWasDoubleSlam = false;
        var pos = boss.Walk.Position(now);
        var target = Watchers().MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        NoContact(player, AtlasBosses.DreadHarnessMemoryEffect);
        var clip = Clip(player, AtlasBosses.DreadHarnessMemoryEffect, now);
        // It cannot be stunned while using this skill (poewiki): no stun lands until the clip is over.
        boss.StunImmuneUntil = Math.Max(boss.StunImmuneUntil, now + Attack(player, AtlasBosses.DreadHarnessMemoryEffect).Seconds);
        await Say(HarnessLines, now);
        var wave = Attack(player, AtlasBosses.DreadTentacleWaveEffect);
        // GSBenevolenceBossShrinkingFireNova has base_deal_no_damage (its art only), so Attack falls back to the boss's
        // own hit: that hit is the eruption's, all fire, and it cannot be blocked, dodged or suppressed (poewiki).
        var novaArt = Attack(player, AtlasBosses.DreadShrinkingNovaEffect);
        var nova = novaArt with
        {
            Damage = novaArt.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, 100)),
            CannotBeBlockedDodgedOrSuppressed = true,
        };
        var end = Beyond(pos, playerAt, 50);
        clip.At(1.25, async (player, t) =>
        {
            foreach (var peer in Watchers())
                if (LineDistance(peer.Walk.Position(t), pos, end) <= 8)
                    await Hit(peer, wave, pos);
        });
        // GSBenevolenceBossShrinkingFireNova: shrink.ao (GeometryAttack 1206) closes its ring on the boss from its start
        // (aoe_midline.pet at 0) and erupts at 4.30 s (aoe_blast.pet; FireShrink_Impact 4.25, its big shake 4.35). Drawn
        // at the erupt event, as it was, the ring began closing as the hit landed and burst 4.3 s after it: drawn
        // ShrinkBlastAt before erupt, its burst is the hit. Everyone still outside the safe circle then burns (poewiki).
        clip.At(HarnessErupt - ShrinkBlastAt, (player, t) => Draw(nova, boss.Walk.Position(t)));
        clip.At(HarnessErupt, async (player, t) =>
        {
            var centre = boss.Walk.Position(t);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(t), centre) > HarnessSafeRadius) await Hit(peer, nova, centre);
        });
    }

    /// <summary>Eyebeam Blast and Harness Memory join its kit after the first rose phase (poewiki).</summary>
    bool SecondPhase => Phases is { Completed: > 0 };

    /// <summary>Where Eyebeam's lasers end: one at the player; the uber's eight, 45 degrees apart, turning with it.</summary>
    (int X, int Y)[] EyebeamEnds(Player player, (int X, int Y) from, (int X, int Y) aim)
    {
        if (!Uber) return [Beyond(from, aim, EyebeamLength)];
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        return [.. Enumerable.Range(0, UberLasers).Select(i =>
        {
            double a = facing + i * Math.Tau / UberLasers;
            return player.Layout.Near((from.X + (int)Math.Round(Math.Cos(a) * EyebeamLength),
                from.Y + (int)Math.Round(Math.Sin(a) * EyebeamLength)));
        })];
    }

    /// <summary>Teleport Slam to <paramref name="to"/>: the clip itself sinks the body into its portal (FadeFloat: gone
    /// from 1.77 s), drops it from the sky with comet trails (2.46-2.83 s) and lands it: the body is moved while it is
    /// unseen, tele_hide (the .ot: no collision, the on_death light) for that while; GABenevolenceTeleSlam's own art
    /// (GeometryAttack 1226, comet_impact.ao) lands at tele_in.</summary>
    /// <remarks>With <paramref name="follow"/>, the marker goes where that player stands when it appears (1.09 s), not
    /// where they stood when the boss chose the slam: a player still running then was 16 cells off the slam and never hit
    /// (live 2026-12-10, 12:36). The slam's radius is GABenevolenceTeleSlam's own, at least 12.</remarks>
    async Task<ClipTimer> TeleSlam(Player player, (int X, int Y) to, double now, Player? follow = null)
    {
        NoContact(player, AtlasBosses.DreadTeleSlamCastEffect);
        var clip = Clip(player, AtlasBosses.DreadTeleSlamCastEffect, now);
        await Say(TeleportLines, now);
        // GABenevolenceTeleSlam's BaseMultiplier 9600 (196%) is its own, the hall's centrepiece: it cannot be blocked, dodged,
        // evaded or suppressed (a spell's hit here) — it hit for about 2000 and was evaded at times (live 2026-12-10).
        var plainSlam = Attack(player, AtlasBosses.DreadTeleSlamEffect);
        var slam = plainSlam with { Spell = true, CannotBeBlockedDodgedOrSuppressed = true };
        // Its zone as drawn: GABenevolenceTeleSlam's own radius (12) is far smaller than its art, and at the art's edge
        // nothing landed (live 2026-12-10); TeleSlamRadius covers the art.
        double radius = TeleSlamRadius;
        clip.At(1.09, async (player, t) =>
        {
            if (follow is { Closed: false, LeavingArea: false, PlayerLife: > 0 } aimed)
                to = player.Layout.Near(aimed.Walk.Position(t));
            await Effect(player, to, CometMarkerArt, 1.75, 1);
        });
        // Hidden once it is in the ground: the dive is the players' cue (live 2026-12-10), so the moment is a setting.
        clip.At(TeleSlamHideAt, (player, _) => SetMonsterStateAsync(player, id, boss, "tele_hide", 1));
        clip.At(1.95, async (player, t) => { await FramedTeleport(player, to, t); resyncOwed = true; });
        clip.At(2.79, async (player, t) =>
        {
            await SetMonsterStateAsync(player, id, boss, "tele_hide", 0);
            await Blast(player, to, radius, slam);
        });
        return clip;
    }

    /// <summary>Moves the boss's body (0x1b7) as a world record in each watcher's lockstep frame, the way other scripted
    /// monsters are moved (Abberath's leap, Einhar). The fight's own Teleport sends it bare, outside the frames: the
    /// lockstep client lost it under the slam's clip, the body stood where it had been and the slam landed without it
    /// (live 2026-12-05, 15:49).</summary>
    async Task FramedTeleport(Player player, (int X, int Y) to, double now)
    {
        boss.Walk.Teleport(to.X, to.Y, now);
        // One shared record for a framed party (SendToAreaMembers), each unframed viewer its own.
        await SendToAreaMembers(Watchers(), peer => SendWorldRecord(peer, id, InstanceProtocol.Teleport(id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
            $"0x01b7 {Name} 0x{id:x} teleports to ({to.X}, {to.Y})"));
    }

    /// <summary>The arena's entrance (arena.arm: <c>BossForceFieldDoor</c>, <c>force_wall.ao</c> at (151, 275), between the
    /// corridor and the hall).</summary>
    const string ArenaDoorType = "Metadata/MiscellaneousObjects/BossForceFieldDoor";
    /// <summary>BossForceFieldDoor's Transitionable states: 2 closed, 1 open (as the Breach and Settlers bosses).</summary>
    const byte ArenaDoorClosed = 2, ArenaDoorOpen = 1;
    /// <summary>How far past the door every living player must be before it closes (cells): never on someone in it.</summary>
    const double ArenaDoorClearance = 8;
    CampaignBossHelpers.ArenaGate? arenaDoor;
    /// <summary>One piece of a hall barrier (<see cref="ArenaBarriers"/>): an invisible door the client stamps while
    /// blocked, and the cells the server closes with it.</summary>
    sealed class HallPiece(uint id, HashSet<(int X, int Y)> cells, ArenaBarriers.Opens opens, bool locked)
    {
        public uint Id => id;
        public HashSet<(int X, int Y)> Cells => cells;
        public ArenaBarriers.Opens Opens => opens;
        public bool Locked = locked;
    }
    readonly List<HallPiece> hallPieces = [];
    bool hallRaised;
    double hallSyncAt;
    readonly InstanceState hallInstance = player.Instance;
    /// <summary>The players given the barriers' cells: taken back when they leave (the cells would follow them).</summary>
    readonly HashSet<Player> barred = [];

    /// <summary>A player joining gets the barriers and the door the fight already has, at once.</summary>
    protected override Task OnBound(Player player)
    {
        SyncHallBarriers();
        return Task.CompletedTask;
    }

    /// <summary>A player leaving gives the fight's cells and door back now: the instance can outlive its players, and the
    /// next step may not run.</summary>
    protected override void OnUnbound(Player player)
    {
        barred.Remove(player);
        bool dirty = false;
        foreach (var piece in hallPieces)
        {
            ArenaBarriers.TakeBack(player, piece.Id);
            if (player.DoorBarriers.Remove(piece.Id)) dirty = true;
        }
        if (arenaDoor is not null) CampaignBossHelpers.ReleaseGatesForPlayer(player, [arenaDoor]);
        if (dirty) player.UpdateBarrier();
    }

    /// <summary>The entrance, the doorway and the corridor close once the fight is on and every living player is in the
    /// hall, and open when the boss is dead, the fight is over, or a living player is on the corridor's side (back from
    /// a death): the player walked out of the arena mid-fight (live 2026-12-10).</summary>
    async Task SealArena(Player player, double now)
    {
        await RaiseHallBarriers(player);
        // A player who came in or went: once a second (the door's changes sync at once).
        if (now >= hallSyncAt) { hallSyncAt = now + 1; SyncHallBarriers(); }
        bool fighting = introStep >= 4 && !boss.Dead && boss.Life > 0;
        Player[] watchers = fighting ? Watchers() : [];
        if (arenaDoor is null)
        {
            if (!fighting || watchers.Length == 0) return;
            if (MemoryArena.Points(player, ArenaDoorType).FirstOrDefault() is not { } at) return;
            if (!watchers.All(p => Inside(p, at.X, at.Y))) return;
            arenaDoor = await CampaignBossHelpers.CreateGate(player, ArenaDoorType, Placement(at, at.Model),
                startLocked: true, ArenaDoorClosed, ArenaDoorOpen);
            if (arenaDoor is not null) await LockDoorSegments(player, true);
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} arena door "
                + (arenaDoor is null ? "could not be created" : $"0x{arenaDoor.Id:x} closes at ({at.X}, {at.Y}), "
                    + $"barrier {(player.DoorBarriers.TryGetValue(arenaDoor.Id, out var door) ? door.Count : 0)} cell(s)"));
            return;
        }
        bool close = fighting && watchers.Length > 0 && watchers.All(p => Inside(p, arenaDoor.X, arenaDoor.Y));
        if (close == arenaDoor.Locked) return;
        await SetArenaClosed(player, close);
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} arena door 0x{arenaDoor.Id:x} {(close ? "closes" : "opens")}");

        // On the hall's side of the door, past its clearance (measured along the line from the door to the middle).
        bool Inside(Player p, int x, int y)
        {
            var middle = Stage(player);
            double dx = middle.X - x, dy = middle.Y - y, length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1) return true;
            var at = p.Walk.Position(now);
            return ((at.X - x) * dx + (at.Y - y) * dy) / length >= ArenaDoorClearance;
        }

        static GlyphQuest.Placement Placement(GameServer.Data.Terrain.Generation.PlacedTileObject at, string model) =>
            new(at.Type, model, at.X, at.Y, at.Rotation, float.IsNaN(at.Z) ? null : at.Z, at.Code);
    }

    async Task SetArenaClosed(Player player, bool closed)
    {
        if (arenaDoor is not null) await CampaignBossHelpers.SetGateLocked(player, arenaDoor, closed);
        await LockDoorSegments(player, closed);
    }

    /// <summary>The doorway's and the corridor's segments (<see cref="ArenaBarriers.Opens.WithDoor"/>) follow the door.</summary>
    async Task LockDoorSegments(Player player, bool closed)
    {
        foreach (var piece in hallPieces.Where(p => p.Opens == ArenaBarriers.Opens.WithDoor && p.Locked != closed))
        {
            piece.Locked = closed;
            await SendWorldRecord(player, piece.Id, InstanceEntities.BlockageUpdate(piece.Id, closed), null);
        }
        SyncHallBarriers();
    }

    /// <summary>The hall's barriers go up once, at the player's arrival, the boss alive or not: the outer walls for good
    /// (<see cref="ArenaBarriers.Tick"/> gives their cells to every player in the area, the fight over or not), the
    /// openings while the boss lives (<see cref="DropBossBarriers"/>), the doorway and the corridor with the door.</summary>
    async Task RaiseHallBarriers(Player player)
    {
        if (hallRaised || Present().Length == 0) return;
        hallRaised = true;
        if (QuestObjectTypes.Find(ArenaDoorType)?.Components is not { Count: > 0 } components) return;
        var barriers = ArenaBarriers.For(player.Layout.Id, player.Layout.Level?.RoomObjects ?? []);
        foreach (var barrier in barriers)
            foreach (var piece in ArenaBarriers.Pieces(barrier))
            {
                // The door's segments start open: the door closes them once every player is in the hall.
                bool locked = barrier.Opens != ArenaBarriers.Opens.WithDoor;
                uint pieceId = player.TakeObjectId();
                var blob = new QuestObject(piece.X, piece.Y, components, piece.Angle, null, ArenaBarriers.PieceModel,
                    TransitionState: locked ? ArenaDoorClosed : ArenaDoorOpen, Blocked: locked) { Scale = piece.Scale }.Blob();
                if (!await SendWorldCreate(player, pieceId,
                    () => InstanceEntities.CreateObject(pieceId, InstanceEntities.ObjectTypeHash(ArenaDoorType), blob), null,
                    wake: true, awaitBirth: false)) continue;
                hallPieces.Add(new(pieceId, ArenaBarriers.Cells(piece), barrier.Opens, locked));
            }
        if (hallPieces.FirstOrDefault(p => p.Opens == ArenaBarriers.Opens.Never) is { } standing)
            player.Instance.ContentState[ArenaBarriers.StandingKey] = standing.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} hall barriers up: {barriers.Count} barrier(s), "
            + string.Join(", ", Enum.GetValues<ArenaBarriers.Opens>().Select(o => $"{hallPieces.Count(p => p.Opens == o)} {o}"))
            + " piece(s)" + (ArenaBarriers.UsesHallWalls(player.Layout.Id) ? " (the hall's walls)" : " (the room's rope openings)"));
    }

    /// <summary>The boss is dead: the barriers that stood only while it lived open.</summary>
    async Task DropBossBarriers(Player player)
    {
        foreach (var piece in hallPieces.Where(p => p.Opens != ArenaBarriers.Opens.Never && p.Locked))
        {
            piece.Locked = false;
            await SendWorldRecord(player, piece.Id, InstanceEntities.BlockageUpdate(piece.Id, false), null);
        }
        SyncHallBarriers();
    }

    /// <summary>Each player in the instance has the closed pieces' cells, and only those; a player gone has none. The
    /// standing walls are <see cref="ArenaBarriers.Tick"/>'s.</summary>
    void SyncHallBarriers()
    {
        var present = Present().ToHashSet();
        foreach (var peer in barred.Concat(present).ToArray())
        {
            bool here = present.Contains(peer), dirty = false;
            foreach (var piece in hallPieces.Where(p => p.Opens != ArenaBarriers.Opens.Never))
                if (here && piece.Locked)
                {
                    if (peer.DoorBarriers.TryAdd(piece.Id, piece.Cells)) { ArenaBarriers.Give(peer, piece.Id, piece.Cells); dirty = true; }
                }
                else if (peer.DoorBarriers.Remove(piece.Id)) { ArenaBarriers.TakeBack(peer, piece.Id); dirty = true; }
            if (arenaDoor is not null)
            {
                if (here) CampaignBossHelpers.SyncGateForPlayer(peer, arenaDoor);
                else CampaignBossHelpers.ReleaseGatesForPlayer(peer, [arenaDoor]);
            }
            if (dirty) peer.UpdateBarrier();
            if (here) barred.Add(peer); else barred.Remove(peer);
        }
    }

    /// <summary>The fight stops without the boss's death (a module reload, the instance closing): its barriers go, from
    /// the clients and from every player's cells; a reloaded fight raises them again.</summary>
    void RetireHallBarriers()
    {
        if (boss.Dead || boss.Life == 0)
        {
            hallPieces.Clear();
            barred.Clear();
            return;
        }
        var pieces = hallPieces.ToArray();
        hallPieces.Clear();
        hallRaised = false;
        hallInstance.ContentState.TryRemove(ArenaBarriers.StandingKey, out _);
        var door = arenaDoor;
        arenaDoor = null;
        var gone = new List<uint>(pieces.Length + 1);
        foreach (var piece in pieces) gone.Add(piece.Id);
        if (door is not null) gone.Add(door.Id);
        ArenaHazards.RetireObjects(fightWorld.Area, [.. gone]);
        uint[] pieceIds = [.. pieces.Select(p => p.Id)];
        var players = barred.ToArray();
        barred.Clear();
        void Strip(GameArea _)
        {
            ArenaBarriers.Retire(pieceIds);
            if (door is not null) CampaignBossHelpers.ReleaseGatesForArea(fightWorld.Area, [door]);
            foreach (var peer in players)
            {
                bool dirty = false;
                foreach (uint piece in pieceIds) dirty |= peer.DoorBarriers.Remove(piece);
                if (door is not null) CampaignBossHelpers.ReleaseGatesForPlayer(peer, [door]);
                if (dirty) peer.UpdateBarrier();
            }
        }
        if (fightWorld.Area.Driven && !fightWorld.Area.Owned) fightWorld.Area.Defer(Strip);
        else Strip(fightWorld.Area);
    }
    /// <summary>The fight's music (and the arena's fight lighting) on, for everyone in the instance.</summary>
    async Task MusicOn(Player player)
    {
        if (musicOn) return;
        musicOn = true;
        await AreaEnvironments.Set(player, EnvironmentKey, FightEnvironment, EnvironmentFade,
            "0x00df Incarnation of Dread fight environment (music AtlasSecrets_Benevolence)");
        foreach (var peer in Present()) musicSynced.Add(peer);
    }

    /// <summary>A portal phase: the boss blinks to the arena's middle, is immune and plays its start clip; at its
    /// <c>hideboss</c> event it is <c>phased</c> (SpectacularDemonBoss.ot: the camera draws back) and channels in the
    /// phase's stance. Each loop of the channel opens the next marker set's portals, which pulse and fire the phase's
    /// projectiles at every player, then close. After four loops it plays its end clip (the stance's ChangeToStance1)
    /// and fights again.</summary>
    async Task StartPortalPhase(Player player, double now)
    {
        phaseOpening = false;
        int generation = ++portalGeneration;
        inPortalPhase = true;
        portalPhaseStart = now;
        // The phase's roses (MemoryTears): "Collect the Roses".
        // (A controller rebuilt by a module reload counts on from the phases this instance has had.)
        while (player.Instance.HasState(RosePhase(portalPhaseNumber + 1))) portalPhaseNumber++;
        // The uber's roses come from its bearers: said before the phase, so the roses never grow on their own.
        if (Uber) player.Instance.ContentState[UberRoses(portalPhaseNumber + 1)] = "1";
        player.Instance.SetState(RosePhase(++portalPhaseNumber));
        var phase = PortalPhases[(portalPhaseNumber - 1) % PortalPhases.Length];
        // The Volatile Orbs are gone through a rose phase (poewiki); the uber's fly on.
        if (!Uber) await ClearChaosOrbs(player);
        else await SpawnRoseBearers(player, portalPhaseNumber);
        // On the middle since the slam's end (Intermission): not moved again in the frame of the phase's clip.
        if (Distance(boss.Walk.Position(now), Stage(player)) > 1) await FramedTeleport(player, Stage(player), now);
        resyncOwed = walkResyncOwed = false;
        player.Area.Buffs.Set(id, new(ImmunityRow, id));
        // Its channel starts turned PhaseFacingDegrees: the start clip's order aims there, as the orbs' own
        // explode order is aimed. A swing aimed at the player turned it toward them (live 2026-12-10).
        if (!await FacedStart(player, phase.StartEffect, now)) NoContact(player, phase.StartEffect);
        var clip = Clip(player, phase.StartEffect, now);
        await Say(phase.Lines, now, force: true);
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} portal phase {phase.Name}");
        clip.At(PortalHideAt, async (player, _) =>
        {
            if (generation != portalGeneration) return;
            await SetMonsterStateAsync(player, id, boss, "phased", 1);
            await EnterStance(player, phase.Stance);
        });
        clip.At(PortalStartClip, async (player, t) =>
        {
            await OpenTriangle(player, phase, generation);
            await PortalWave(player, phase, 1, generation, t);
        });
        At(now + ZanaCalloutFirst, (player, t) => ZanaCallout(player, generation, t));
        // It acts again when the phase ends (EndPortalPhase).
        busyUntil = Math.Max(busyUntil, now + PortalPhaseMax + KnockdownClip + PortalEndClip + 1);
    }

    async Task ZanaCallout(Player player, int generation, double now)
    {
        if (generation != portalGeneration || arena.FloatingZana == 0) return;
        await Speak(arena.FloatingZana, ZanaCallouts[Random.Shared.Next(ZanaCallouts.Length)], FloatingZanaSpeaker);
        At(now + ZanaCalloutGap, (player, t) => ZanaCallout(player, generation, t));
    }

    /// <summary>One marker set's portals open, pulse and close: a loop of the rose phase's channel (which opens the next
    /// set on the next loop), or one of the uber's hazards come back (<paramref name="repeat"/> false: no triangle).</summary>
    async Task PortalWave(Player player, PortalPhase phase, int set, int generation, double now, bool repeat = true)
    {
        if (generation != portalGeneration) return;
        // Each loop opens the next set's portals, round the sets, until the phase ends; a set stays PortalLoopSeconds
        // (the channel's own loop). The fire phase's sources are the hall's placed ones (HallPlacements): its sets are
        // their waves. Each fire wave opens, its beams grow (EmberReach, 3 s: the art's own pace, which nothing sent can
        // change) and stand FireHold more, then the next wave opens; after the last the first comes round again.
        double loop = phase.Name == "fire"
            ? PulseAfter + EmberReach[^1].At + Math.Max(0, FireHold)
            : PortalLoopSeconds;
        var custom = HallPlacements.GetValueOrDefault(phase.Name);
        int sets = custom is { Length: > 0 } ? Math.Max(1, custom.Max(e => e.Wave)) : PortalWaves;
        if (set > sets) set = 1;
        if (repeat) At(now + loop, (player, t) => PortalWave(player, phase, set % sets + 1, generation, t));
        var opened = new List<(uint Id, (int X, int Y) At)>();
        var turns = new Dictionary<uint, double>();
        if (custom is { Length: > 0 })
        {
            var template = MemoryArena.Points(player, phase.LocationType + 1).FirstOrDefault();
            if (template is not null)
                foreach (var e in custom.Where(e => e.Wave == set))
                {
                    var at = ((int)Math.Round(e.X), (int)Math.Round(e.Y));
                    if (await MemoryArena.Spawn(player, template with { X = at.Item1, Y = at.Item2, Type = phase.PortalType, Model = "" })
                        is var portal and not 0)
                    {
                        portals.Add((portal, phase.PortalType));
                        opened.Add((portal, at));
                        turns[portal] = e.Angle * Math.PI / 180;
                    }
                }
        }
        else
            foreach (var marker in MemoryArena.Points(player, phase.LocationType + set))
                if (await MemoryArena.Spawn(player, marker with { Type = phase.PortalType, Model = "" }) is var portal and not 0)
                {
                    portals.Add((portal, phase.PortalType));
                    opened.Add((portal, (marker.X, marker.Y)));
                }
        // The triangle stands through the phase: its portals pulse and fire with each wave.
        // The orbs cross the whole hall (live recording), whoever they leave behind: their flight is not cut at the
        // player's distance.
        var triangleShot = Attack(player, phase.TriangleShot) with { Range = PortalOrbRange };
        if (triangleShot.Projectile is { } info)
            triangleShot = triangleShot with { Projectile = info with { Count = PortalSphereShots } };
        var turned = TrianglePointsFor(player, phase);
        int corner = 0;
        foreach (var (portal, _) in portals.Where(p => repeat && p.Type == phase.TriangleType).ToArray())
        {
            var at = turned[corner++ % turned.Length];
            At(now + PulseAfter, async (player, _) =>
            {
                if (generation != portalGeneration) return;
                await SendWorldRecord(player, portal, InstanceEntities.CallFunction(portal, "pulse"), null);
                if (triangleShot.Projectile is { } aimed)
                    foreach (var peer in Watchers())
                        SpreadToWalls(peer, triangleShot, aimed, at, () => generation == portalGeneration && !boss.Dead);
            });
        }
        if (opened.Count == 0) return;
        // The marker portals fire no orbs: only the triangle does (live recording). The cold pair leaves chilled
        // ground under itself (BenevolenceBossColdGroundEffectLocation: Ice art 9, 4 s, radius +15%, chill_effect +200%).
        MonsterAttack? blast = phase.BlastEffect != 0 ? Attack(player, phase.BlastEffect) : null;
        var ice = phase.Name == "cold" ? GroundKindOf("Ice", ColdGroundArt) : null;
        At(now + PulseAfter, async (player, t) =>
        {
            if (generation != portalGeneration) return;
            foreach (var (portal, at) in opened)
            {
                // The portals are the fight's connection's server-only objects (MemoryArena.Spawn), like the room's.
                await SendWorldRecord(player, portal, InstanceEntities.CallFunction(portal, "pulse"), null);
                if (ice is { ArtCells: > 0 } ground)
                {
                    var stats = new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = ColdGroundChill };
                    // As long as its portal stands, not its data's 4 s: it lingered after the portal (live 2026-12-10).
                    double lasts = Math.Max(0.3, loop - 0.2 - PulseAfter);
                    await PlaceHostileGround(player, id, ground, stats, at, ground.ArtCells * 1.15, lasts);
                }
                if (blast is { } chaos)
                    At(t + ChaosBlastAfter, (player, _) => generation == portalGeneration
                        ? Blast(player, at, ChaosBlastRadius, chaos) : Task.CompletedTask);
            }
            if (phase.Name == "fire") await EmberBeams(player, [.. opened.Select(o => o.At)], [.. opened.Select(o => turns.TryGetValue(o.Id, out var a) ? a : double.NaN)], generation, t);
            if (phase.Name == "chaos") ChaosShots(player, [.. opened.Select(o => (o.At, turns.TryGetValue(o.Id, out double r) ? r : double.NaN))], generation, t);
        });
        // The portals close (activated 0 plays their close clip) as the next loop begins, and go.
        At(now + loop - 0.2, async (player, _) =>
        {
            foreach (var (portal, _) in opened) await ClosePortal(player, portal);
        });
    }

    /// <summary>Rose phase 2's fire portals (one row on a side of the hall): each sends a beam across the hall, square to
    /// their row, toward the far side. A burning trail shows it as it fires; whoever stands in one when it lands is hit
    /// (GSBenevolenceBossEmberTendrilTrigger: always_ignite, chance_to_scorch_% 20).</summary>
    async Task EmberBeams(Player player, (int X, int Y)[] from, double[] angles, int generation, double now)
    {
        if (from.Length == 0) return;
        var middle = Stage(player);
        double cx = from.Average(p => p.X), cy = from.Average(p => p.Y);
        double rowX = middle.X - cx, rowY = middle.Y - cy, length = Math.Sqrt(rowX * rowX + rowY * rowY);
        if (length < 1) return;
        double rowTurn = Math.Atan2(rowY, rowX);
        // Each source's way: its placed one, else square to its row toward the far side.
        var turn = from.Select((_, i) => double.IsNaN(angles[i]) ? rowTurn : angles[i]).ToArray();
        // The boss's own tendril (ember_tendrils.ao, the neuron rig's "reach"): it grows from the portal along its local
        // −Y and its 24 "spawn" events are where GSBenevolenceBossEmberTendrilTrigger lands, EmberReach. A generic burning
        // ground stood in for it (live 2026-12-10: "pas le bon effet"). EmberTurnDegrees lines the art up with the beam.
        for (int i = 0; i < from.Length; i++)
            await Effect(player, from[i], EmberTendrilArt, EmberReach[^1].At + Math.Max(0, FireHold), 1,
                (float)(turn[i] + EmberTurnDegrees * Math.PI / 180));
        // The beam burns along all it has grown, and on while it stands (FireHold): whoever is in it is hit every
        // FireHitEvery seconds (GSBenevolenceBossEmberTendrilTrigger: always_ignite). It hit only at its growing tip,
        // so one standing in a grown beam took nothing (live 2026-12-10, 17:36).
        var ember = Attack(player, AtlasBosses.DreadEmberTendrilEffect);
        var lastHit = new Dictionary<Player, double>();
        double grown = EmberReach[^1].At, stands = grown + Math.Max(0, FireHold), every = Math.Max(0.2, FireHitEvery);
        var ticks = EmberReach.Select(r => (r.At, r.Cells)).ToList();
        for (double tick = grown + every; tick <= stands + 0.01; tick += every) ticks.Add((tick, EmberReach[^1].Cells));
        foreach (var (time, cells) in ticks)
            At(now + time, async (player, t) =>
            {
                if (generation != portalGeneration || boss.Dead) return;
                foreach (var peer in Watchers())
                {
                    if (lastHit.TryGetValue(peer, out double last) && t - last < every - 0.05) continue;
                    var at = peer.Walk.Position(t);
                    for (int k = 0; k < from.Length; k++)
                    {
                        var start = from[k];
                        var tip = (X: start.X + (int)Math.Round(Math.Cos(turn[k]) * cells), Y: start.Y + (int)Math.Round(Math.Sin(turn[k]) * cells));
                        if (LineDistance(at, start, tip) > EmberWidth) continue;
                        lastHit[peer] = t;
                        await Hit(peer, ember, at);
                        break;
                    }
                }
            });
    }

    const string EmberTendrilArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Memories_Zana/Benevolence/ember_tendrils.ao";
    /// <summary>ember_tendrils.ao's spawn events: (seconds, cells from the portal; its units / 10.87).</summary>
    static readonly (double At, double Cells)[] EmberReach =
    [
        (0.70, 5.7), (0.80, 9.1), (0.90, 13.2), (1.00, 17.9), (1.10, 23.1), (1.20, 28.9), (1.30, 35.1), (1.40, 41.8),
        (1.50, 48.8), (1.60, 56.1), (1.70, 63.8), (1.80, 71.6), (1.90, 79.5), (2.00, 87.6), (2.10, 95.8), (2.20, 104.0),
        (2.30, 112.1), (2.40, 120.1), (2.50, 128.0), (2.60, 135.6), (2.70, 143.1), (2.80, 150.2), (2.90, 156.9), (3.00, 163.3),
    ];

    /// <summary>Rose phase 3's chaos portals: quick shots outward, away from the middle, with Hinder.</summary>
    void ChaosShots(Player player, ((int X, int Y) At, double Turn)[] from, int generation, double now)
    {
        var shot = Attack(player, AtlasBosses.DreadChaosShotEffect);
        if (shot.Projectile is not { } projectile) return;
        // The fight's pattern: ChaosShotCount each way along the portal's axis through the middle, ChaosShotGap apart,
        // ChaosShotDelay after the pulse; the other values are the constants above.
        double reach = ChaosShotReach;
        shot = shot with { Range = reach, HitDebuffs = [.. shot.HitDebuffs, AtlasBosses.HinderOnHit],
            Projectile = projectile with { Speed = Math.Max(1, (int)Math.Round(projectile.Speed * ChaosShotSpeedPct / 100)),
                // ChaosShotHitScale: its hitbox matched to the portal's big orb it rides with.
                CollisionRadius = projectile.CollisionRadius * ChaosShotHitScale } };
        projectile = shot.Projectile!;
        bool hidden = ChaosShotHidden;
        var middle = Stage(player);
        foreach (var (portal, placedTurn) in from)
        {
            // A placed portal (HallPlacements) shoots along its placed angle.
            double dx = double.IsNaN(placedTurn) ? portal.X - middle.X : Math.Cos(placedTurn),
                dy = double.IsNaN(placedTurn) ? portal.Y - middle.Y : Math.Sin(placedTurn), length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 1e-6) continue;
            (int X, int Y)[] aims =
            [
                player.Layout.Near((portal.X + (int)Math.Round(dx / length * reach), portal.Y + (int)Math.Round(dy / length * reach))),
                player.Layout.Near((portal.X - (int)Math.Round(dx / length * reach), portal.Y - (int)Math.Round(dy / length * reach))),
            ];
            for (int i = 0; i < Math.Max(0, ChaosShotCount); i++)
                foreach (var aim in aims)
                    At(now + ChaosShotDelay + i * ChaosShotGap, (player, _) =>
                    {
                        if (generation != portalGeneration || boss.Dead) return Task.CompletedTask;
                        foreach (var peer in Watchers())
                            LaunchMonsterProjectile(peer, id, boss, shot, projectile, boss.ActionGeneration,
                                orderedAim: aim, sequence: boss.NextSequence(), releasedFrom: portal, hideVisual: hidden);
                        return Task.CompletedTask;
                    });
        }
    }

    /// <summary>The phase's three super portals round the middle, open for the whole phase.</summary>
    async Task OpenTriangle(Player player, PortalPhase phase, int generation)
    {
        if (generation != portalGeneration) return;
        var template = MemoryArena.Points(player, phase.LocationType + 1).FirstOrDefault();
        if (template is null) return;
        foreach (var at in TrianglePointsFor(player, phase))
            if (await MemoryArena.Spawn(player, template with { X = at.X, Y = at.Y, Type = phase.TriangleType, Model = "" })
                is var portal and not 0)
                portals.Add((portal, phase.TriangleType));
    }

    /// <summary>The phase's super portals: the hall's placed ones ("tri-" + the phase), else round the middle.</summary>
    (int X, int Y)[] TrianglePointsFor(Player player, PortalPhase phase) =>
        HallPlacements.GetValueOrDefault("tri-" + phase.Name) is { } placed
            ? [.. placed.Select(e => ((int)Math.Round(e.X), (int)Math.Round(e.Y)))]
            : TrianglePoints(player);

    /// <summary>A source placed in the hall: where, which way (degrees, 0 = east, 90 = south) and in which wave.</summary>
    sealed record Placed(double X, double Y, double Angle, int Wave);

    /// <summary>The hall's placements (placed and played live, 2026-12-10): the fire phase's sources in four waves, along
    /// the walls and aimed across the hall (the room's markers put them in the walls), and each phase's three super
    /// portals, clear of the walls and of each other. The cold and chaos phases' wave portals keep the room's markers.</summary>
    static readonly Dictionary<string, Placed[]> HallPlacements = new()
    {
        ["fire"] =
        [
            new(320, 243, 180, 2), new(157, 305, 0, 2), new(317, 360, -153, 3), new(162, 193, 27, 3),
            new(316, 194, 146, 4), new(163, 358, -33, 4), new(274, 191, 90, 1), new(211, 356, -91, 1),
        ],
        ["tri-cold"] = [new(290, 215, 0, 1), new(194, 325, 0, 1), new(295, 329, 0, 1)],
        ["tri-fire"] = [new(182, 213, 0, 1), new(299, 274, 0, 1), new(185, 335, 0, 1)],
        ["tri-chaos"] = [new(295, 210, 0, 1), new(178, 338, 0, 1), new(185, 218, 0, 1)],
    };

    (int X, int Y)[] TrianglePoints(Player player)
    {
        var middle = Stage(player);
        double turn = TriangleTurn - Math.PI / 2;
        // Each goes out along its angle to TriangleEdgeGap cells short of the hall's edge (a wall, or one of the hall's
        // barriers): live they stand at the edge, nearly on the ropes (live 2026-12-10).
        var walkable = player.Layout.Walkable;
        var closed = hallPieces.SelectMany(p => p.Cells).ToHashSet();
        bool Open(double x, double y)
        {
            var c = ((int)Math.Round(x), (int)Math.Round(y));
            return (walkable is null || walkable(c.Item1, c.Item2)) && !closed.Contains(c);
        }
        return [.. Enumerable.Range(0, 3).Select(i =>
        {
            double a = turn + i * 2 * Math.PI / 3, cos = Math.Cos(a), sin = Math.Sin(a);
            double r = TriangleRadius;
            while (r < TriangleMaxRadius && Open(middle.X + cos * (r + 1 + PortalEdgeGap), middle.Y + sin * (r + 1 + PortalEdgeGap))) r++;
            return ((int)Math.Round(middle.X + cos * r), (int)Math.Round(middle.Y + sin * r));
        })];
    }

    async Task ClosePortal(Player player, uint portal, bool now = false)
    {
        int i = portals.FindIndex(p => p.Id == portal);
        if (i < 0) return;
        var type = portals[i].Type;
        portals.RemoveAt(i);
        if (now) { await SendWorldRemoval(player, portal); return; }
        await MemoryArena.SetState(player, portal, type, "activated", 0);
        closing.Add(portal);
        At(AreaTime(player) + 1.0, async (player, _) =>
        {
            if (closing.Remove(portal)) await SendWorldRemoval(player, portal, $"0x02bd Dread portal 0x{portal:x} closed");
        });
    }

    /// <summary>Switches the boss's <c>.act</c> stance in place via <c>S→C 0x01b5</c> (<see cref="InstanceProtocol.SetStance"/>)
    /// and records the stance on <c>MonsterOrigins</c> for late joiners.</summary>
    async Task EnterStance(Player player, byte stance, bool emitWhenZero = false)
    {
        if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
            player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = stance } };
        if (stance == 0 && !emitWhenZero) return;
        await SendWorldRecord(player, id,
            InstanceProtocol.SetStance(id, stance, InstanceProtocol.WorldOrderKey(id), 0xa001),
            $"0x01b5 {Name} 0x{id:x} stance {stance}");
    }

    /// <summary>The phase ends: the end clip (the stance's ChangeToStance1) unless it was cut short, the stance record
    /// back to the fighting one, <c>phased</c> 0, the immunity gone and every portal closed; with both roses back it is
    /// then knocked down (ChangeToStance4, <c>stunned</c> at the clip's knockdown event) and says so.</summary>
    async Task EndPortalPhase(Player player, bool aborted, bool knockdown = false)
    {
        phaseOpening = false;
        if (!inPortalPhase) return;
        inPortalPhase = false;
        // Without both roses brought back (aborted, or out of time) the phase's roses go (MemoryTears, Atlas module).
        if (!knockdown) player.Instance.SetState(RosesEnded(portalPhaseNumber));
        // The life gate opens again: it takes damage down to the next threshold.
        EndIntermission();
        portalGeneration++;
        double now = AreaTime(player);
        // The chaos phase's stance (stance3) has no end clip: its ChangeToStance1 is its own loop
        // (portal_open_epic_loop_01a, SpectacularDemonBoss.act), so the actor stayed in it and never took the knockdown
        // (live 2026-12-10, 25%). It is brought back to the fighting stance at once instead.
        bool noEndClip = PortalPhases[(portalPhaseNumber - 1) % PortalPhases.Length].Stance == ChaosStance;
        if (!aborted && !boss.Dead && !noEndClip) await PlayBasic(player, id, boss.Walk.Position(now), "ChangeToStance1");
        await EnterStance(player, 0, emitWhenZero: aborted);
        if (noEndClip && !boss.Dead)
        {
            await SetWorldHidden(player, id, boss, true);
            await SetWorldHidden(player, id, boss, false);
            await SendToAreaMembers(Present(), peer => ShowBossLifeBar(id, boss, peer));
        }
        await SetMonsterStateAsync(player, id, boss, "phased", 0);
        player.Area.Buffs.Clear(id, ImmunityRow, id);
        foreach (var (portal, _) in portals.ToArray()) await ClosePortal(player, portal, now: aborted);
        await RemoveBearers(player);
        double free = aborted ? now : noEndClip ? now + ResyncSettle : now + PortalEndClip;
        if (knockdown && !boss.Dead)
        {
            double at = free;
            At(at, async (player, t) =>
            {
                if (boss.Dead) return;
                await PlayBasic(player, id, boss.Walk.Position(t), "ChangeToStance4");
                await Say(KnockdownLines, t, force: true);
            });
            At(at + KnockdownAt, (player, _) => boss.Dead ? Task.CompletedTask : SetMonsterStateAsync(player, id, boss, "stunned", 1));
            At(at + KnockdownClip, async (player, t) =>
            {
                if (boss.Dead) return;
                await SetMonsterStateAsync(player, id, boss, "stunned", 0);
                // ChangeToStance4 leaves the client's actor in the knockdown stance: after the last rose phase nothing
                // recreated it and it fought on in the roses' pose (live 2026-12-10, 25%). It comes back in the fighting
                // stance, as EnterStance brings it back in a phase's.
                await SetWorldHidden(player, id, boss, true);
                await SetWorldHidden(player, id, boss, false);
                await SendToAreaMembers(Present(), peer => ShowBossLifeBar(id, boss, peer));
            });
            free += KnockdownClip;
        }
        busyUntil = free + 0.2;
        // Each fight phase after a rose phase opens with Engulfing Fire Nova (it joins the kit there, poewiki): a phase
        // is often over in seconds, and behind Teleport Slam and Eyebeam the nova had come once in seven fights (live
        // 2026-12-05). Eyebeam waits a little after it.
        if (!aborted && !boss.Dead)
        {
            harnessOwed = true;
            nextEyebeam = Math.Max(nextEyebeam, busyUntil + 8);
        }
    }

    /// <summary>The memory before the fight:
    /// <list type="number">
    /// <item>until a player comes near, the boss is out of the world; the crowd, Valdo and young Zana stand in the
    /// room;</item>
    /// <item>then it returns in <c>stance2</c> (<c>boss_cine_03_idle</c>), immune and without its bar, with
    /// <c>activated = 1</c> (SpectacularDemonBoss.ot: no collision, the cinematic camera); Valdo, young Zana and the boss
    /// play <c>boss_cine_03</c> and Valdo speaks;</item>
    /// <item>at the boss clip's <c>dissolve</c> event (7.19 s) the crowd and railings dissolve and Valdo goes;</item>
    /// <item>when the clip ends (13 s): <c>activated = 2</c> (collision, its idle effects, the camera back), the bar shows
    /// and it fights.</item>
    /// </list></summary>
    async Task Intro(Player player, double now, double distance)
    {
        switch (introStep)
        {
            case 0:
                // A controller rebuilt for a boss already in its fight (a module reload), or one outside its memory,
                // skips the memory.
                if (boss.Life < boss.MaxLife || !arena.IsArena(player))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} skips its memory");
                    introStep = 4;
                    boss.EntranceGrace = false;
                    await Reveal(player);
                    await SetMonsterStateAsync(player, id, boss, "boss_lights", 1);
                    await SetMonsterStateAsync(player, id, boss, "activated", 2);
                    await SendToAreaMembers(Present(), peer => ShowBossLifeBar(id, boss, peer));
                    await MusicOn(player);
                    NextAfterIntro(now);
                    return;
                }
                // Untouchable through the memory (no hits, no ailments): from the transform on it stands in the hall,
                // and a player and their minions brought it to its first rose gate before the fight began, which the
                // memory never got past (live 2026-12-05).
                boss.EntranceGrace = true;
                await arena.Place(player);
                await SetWorldHidden(player, id, boss, true);
                // Valdo, young Zana and the boss stand on one spot at the foot of the stairs (their room lines and
                // mapboss1, 304 276); boss_cine_03 itself carries each model from there (Valdo to the pulpit, Zana onto
                // the stairs, the Incarnation down them again). Monsters are created facing 0, which turned that a
                // quarter away (the boss rose at the side of the arena, live 2026-12-03): it faces as Valdo does.
                if (arena.ValdoAt is not null && player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { Rotation = arena.ValdoFacing } };
                if (distance > IntroRange) return;
                introStep = 1;
                introAt = now + CreateGap;
                await ReturnForCine(player);
                return;
            case 1:
                if (now < introAt) return;
                introStep = 2;
                cineAt = now;
                Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} memory plays at {now:0.###}: transform at {now + arena.Scene.TransformSeconds:0.###}, fight at {now + CineSeconds:0.###}");
                // The hall lights up as Valdo begins (SpectacularDemonBoss.ot: boss_lights 1 → SetLightState(on, 2); live
                // 3.30 recording: dark until his first words, lit through the fight).
                await SetMonsterStateAsync(player, id, boss, "boss_lights", 1);
                await SetMonsterStateAsync(player, id, boss, "activated", 1);
                await arena.Cine(player);
                await PlayBasic(player, id, boss.Walk.Position(now), "ChangeToStance1");
                await Speak(arena.Valdo, ValdoSpeech, ValdoSpeaker);
                return;
            case 2:
                if (now < cineAt + arena.Scene.TransformSeconds) return;
                introStep = 3;
                Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} memory transforms at {now:0.###}");
                await arena.Transform(player);
                await Say([EmergeLine], now, force: true);
                return;
            case 3:
                if (now < cineAt + CineSeconds) return;
                introStep = 4;
                boss.EntranceGrace = false;
                await Reveal(player);
                await SetMonsterStateAsync(player, id, boss, "activated", 2);
                await arena.Clear(player);
                await StartFight(player);
                await MusicOn(player);
                NextAfterIntro(now);
                // The client's actor is still in boss_cine_03's last frames: a walk ordered 33 ms after the reveal left
                // it running on the spot by the stairs while the server's walk crossed the hall, and its next skills
                // (the cascade, the teleport slam) played from where the client had it (live 2026-12-05, 14:22:21).
                busyUntil = now + PostMemorySettle;
                return;
        }
    }

    /// <summary>How long the boss stands after its memory before its first order.</summary>
    const double PostMemorySettle = 1;

    /// <summary>One of the boss's lines for a move, at most one every <see cref="VoiceGap"/> seconds.</summary>
    async Task Say(ushort[] lines, double now, bool force = false)
    {
        if (!force && now < nextVoice) return;
        nextVoice = now + VoiceGap;
        ushort line = lines[Random.Shared.Next(lines.Length)];   // which line is flavour, not a roll
        await Speak(id, line, DreadSpeaker);
    }

    (int X, int Y)? NearestPlayerAt(double now)
    {
        var from = boss.Walk.Position(now);
        return Watchers().MinBy(p => Distance(from, p.Walk.Position(now)))?.Walk.Position(now);
    }

    /// <summary>The boss's triggered sub-skill at <paramref name="at"/> (S→C 0x1ce, triggered): the client runs it beside
    /// the clip that is playing, without cutting it, and draws its own art (a geometry skill's GeometryAttack row →
    /// MiscAnimated). The sub-skills are in the boss's skill list (AtlasBosses.DreadEffects), which the client needs to
    /// run them. The hits are the server's.</summary>
    Task Draw(MonsterAttack attack, (int X, int Y) at) =>
        All(InstanceProtocol.InstantAction(id, attack.SkillId, at.X, at.Y, triggered: true));

    /// <summary>A sub-skill landing at <paramref name="at"/>: the client draws it (<see cref="Draw"/>), then every watcher
    /// within the radius is hit.</summary>
    async Task Blast(Player player, (int X, int Y) at, double radius, MonsterAttack attack, bool draw = true)
    {
        if (draw) await Draw(attack, at);
        double now = AreaTime(player);
        // A slam stronger at its centre (DamageMoreAtAreaCentre, as Monsters' AreaHitLocked reads it): the inner third.
        var centre = attack.DamageMoreAtAreaCentre != 0
            ? attack with { Damage = attack.Damage.Scale(Math.Max(0, 1 + attack.DamageMoreAtAreaCentre / 100d)) } : attack;
        foreach (var peer in Watchers())
        {
            double distance = Distance(peer.Walk.Position(now), at);
            if (distance <= radius) await Hit(peer, distance <= radius / 3 ? centre : attack, at);
        }
    }

    /// <summary>A rose phase's gate is crossed (<see cref="AtlasBosses.Phases"/>; the gate keeps its life there and it
    /// takes no damage until the phase ends): once the clip it is in has played, it teleport-slams to the middle and
    /// opens the phase as it lands.</summary>
    protected override async Task Intermission(Player player, double now)
    {
        // Not while the hit that crossed the gate still has it flinching: an order then is never sent
        // (MonsterActionCurrent), and the slam's timed marker and blast went on without its clip.
        // A gate crossed before the fight began (a boss rebuilt by a module reload mid-memory): the step calls this
        // instead of Act while the gate is up, so the memory goes on from here and the phase opens after it.
        if (introStep < 4) { await Act(player, now); return; }
        if (inPortalPhase || now < busyUntil || now < boss.FlinchUntil) return;
        if (phaseOpening) { if (approachLeg < 3) await WalkToPhase(player, now); return; }
        // The nova owed since the last rose phase plays first: the hits during the knockdown often take the boss past the
        // next gate, and the gate, stepped before Act, then opened the next rose phase as the boss stood up (no nova in
        // seven fights, live 2026-12-05).
        if (harnessOwed && Watchers().Length > 0)
        {
            if (!await ResyncFirst(player, now)) await Harness(player, now);
            return;
        }
        // The walk to the middle starts from the cell the client's copy is on (its clip is over: busyUntil).
        if (await ResyncFirst(player, now)) return;
        phaseOpening = true;
        approachLeg = 0;
        approachFrom = now;
        player.Area.Buffs.Set(id, new(ImmunityRow, id));
        Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} rose phase gate at {boss.Life}/{boss.MaxLife} life");
        // Far from the middle (PhaseSlamFrom) it goes there by Teleport Slam, its whole clip, as before; else it walks.
        if (Distance(boss.Walk.Position(now), Stage(player)) > PhaseSlamFrom)
        {
            approachLeg = 3;
            var slam = await TeleSlam(player, Stage(player), now);
            busyUntil = now + TeleSlamClip + PortalStartClip + 1;
            slam.At(TeleSlamClip, (player, t) => phaseOpening && !boss.Dead && Distance(boss.Walk.Position(t), Stage(player)) > 1
                ? FramedTeleport(player, Stage(player), t) : Task.CompletedTask);
            slam.At(TeleSlamClip + ResyncSettle, (player, t) => phaseOpening && !boss.Dead ? StartPortalPhase(player, t) : Task.CompletedTask);
            return;
        }
        await WalkToPhase(player, now);
    }

    /// <summary>Into a rose phase it walks, immune, to the middle (live: no Teleport Slam, and nothing cut short; live
    /// 2026-12-10): first to a cell <see cref="ApproachRun"/> short of it, then the last stretch along PhaseFacingDegrees, so
    /// it arrives already turned the way it channels (the phase's stance rebuilds its actor, which then faces its own
    /// way; arriving turned otherwise it snapped round). Past PhaseWalkMax seconds it is put there.</summary>
    async Task WalkToPhase(Player player, double now)
    {
        var stage = Stage(player);
        double turn = PhaseFacingDegrees * Math.PI / 180;
        var before = player.Layout.Near(((int)Math.Round(stage.X - Math.Cos(turn) * ApproachRun), (int)Math.Round(stage.Y - Math.Sin(turn) * ApproachRun)));
        var here = boss.Walk.Position(now);
        if (now - approachFrom > PhaseWalkMax)
        {
            if (Distance(here, stage) > 1) await FramedTeleport(player, stage, now);
            await BeginPhaseHere(player, now);
            return;
        }
        if (boss.Walk.Moving(now)) return;
        if (approachLeg == 0)
        {
            approachLeg = 1;
            if (Distance(here, before) > 3) { await Move(player, before, now); return; }
        }
        if (approachLeg == 1)
        {
            approachLeg = 2;
            await Move(player, stage, now);
            return;
        }
        if (Distance(here, stage) > 1.5) { await Move(player, stage, now); return; }
        await BeginPhaseHere(player, now);
    }

    /// <summary>A spread volley sent one shot at a time, each one's reach cut at the first wall on its way: the client
    /// knows none of the arena's barriers and drew a whole volley flying on past them (live
    /// 2026-12-10, twelve shots round each super portal).</summary>
    void SpreadToWalls(Player peer, MonsterAttack shot, SkillCatalog.MonsterProjectileInfo info, (int X, int Y) from, Func<bool> still)
    {
        var target = peer.Walk.Position(AreaTime(peer));
        double first = Math.Atan2(target.Y - from.Y, target.X - from.X);
        int count = Math.Max(1, info.Count);
        double step = count > 1 ? (info.SpreadRadians >= Math.Tau - 1e-3 ? Math.Tau / count : info.SpreadRadians / (count - 1)) : 0;
        double start = count > 1 && info.SpreadRadians < Math.Tau - 1e-3 ? first - info.SpreadRadians / 2 : first;
        var single = info with { Count = 1, SpreadRadians = 0 };
        // MonsterProjectileUse flies a straight shot 1.5 times its Range plus 5 cells: cut the flight at the wall and
        // convert that distance back to the Range that ends there.
        var grid = ProjectileGrid.Of(peer.Layout.Id, peer.Seed);
        var sight = peer.SightBarrier;
        var walls = peer.ProjectileWalls;
        double flight = shot.Range * 1.5 + 5;
        for (int k = 0; k < count; k++)
        {
            double angle = start + k * step;
            double reach = Math.Max(1, (WallFlight(sight, walls, grid, from, angle, flight) - 5) / 1.5);
            if (reach < 2) continue;
            var aim = ((int)Math.Round(from.X + Math.Cos(angle) * reach), (int)Math.Round(from.Y + Math.Sin(angle) * reach));
            LaunchDetachedMonsterProjectile(peer, id, boss, shot with { Range = reach, Projectile = single }, single, from,
                still, boss.NextSequence(), 0, orderedAim: aim);
        }
    }

    static double WallFlight(IReadOnlySet<(int X, int Y)> sight, HashSet<(int X, int Y)> walls, ProjectileGrid.Area? grid,
        (int X, int Y) from, double angle, double max)
    {
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        for (double d = 2; d < max; d += 1)
        {
            int x = (int)Math.Round(from.X + cos * d), y = (int)Math.Round(from.Y + sin * d);
            if (sight.Contains((x, y)) || walls.Contains((x, y)) || grid?.Blocks(x, y, 1) == true) return d;
        }
        return max;
    }

    async Task<bool> FacedStart(Player player, int effect, double now)
    {
        if (boss.SkillIds.FirstOrDefault(s => s.Effect == effect) is not { Id: > 0 } own) return false;
        var at = boss.Walk.Position(now);
        double turn = PhaseFacingDegrees * Math.PI / 180;
        var aim = ((int)Math.Round(at.X + Math.Cos(turn) * 20), (int)Math.Round(at.Y + Math.Sin(turn) * 20));
        int generation = ++boss.ActionGeneration;
        boss.Walk.Teleport(at.X, at.Y, now);
        return await SendMonsterAction(player, id, boss, generation, () =>
        {
            ushort sequence = player.Connection.LockstepClient ? boss.NextSequence() : player.NextActionSequence();
            return InstanceProtocol.ActionStarted(id, at.X, at.Y, aim.Item1, aim.Item2, own.Id, sequence, player.MonsterOrderFlags);
        }, $"{Name} 0x{id:x} channel start faced {PhaseFacingDegrees:0}°");
    }

    async Task BeginPhaseHere(Player player, double now)
    {
        approachLeg = 3;
        busyUntil = now + PortalStartClip + 1;
        // Both copies ended the walk on the middle: no teleport onto its own cell (it restarted the actor, a jump).
        At(now + ResyncSettle, (player, t) => phaseOpening && !boss.Dead ? StartPortalPhase(player, t) : Task.CompletedTask);
    }

    internal static ((int X, int Y) From, (int X, int Y) End) CentipedeRay((int X, int Y) from,
        (int X, int Y) aim, double spacing, double length)
    {
        double direction = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double x = from.X - Math.Sin(direction) * spacing, y = from.Y + Math.Cos(direction) * spacing;
        return (((int)Math.Round(x), (int)Math.Round(y)),
            ((int)Math.Round(x + Math.Cos(direction) * length), (int)Math.Round(y + Math.Sin(direction) * length)));
    }

    void StartCentipede((int X, int Y) from, (int X, int Y) aim, double now)
    {
        bool single = singleCentipede;
        singleCentipede = !singleCentipede;
        var trigger = ClientTables.TableOrNull("GeometryTrigger")?.Row(single ? 452 : 451);
        var beam = ClientTables.TableOrNull("TriggerBeam")?.Row(32);
        int count = single ? 1 : Math.Clamp(trigger?.Int("__col11") ?? 6, 2, 16);
        double span = (trigger?.Int("__col4") ?? 1000) / 1000d;
        double width = beam?.Int("__col12") ?? 10;
        double length = beam?.Int("__col8") ?? 120;
        double sourceWidth = trigger?.Int("__col7") ?? 70;
        ushort row = (ushort)(beam?.Ints("__col2").FirstOrDefault() ?? 625);
        centipedeHit.Clear();
        for (int i = 0; i < count; i++)
        {
            double offset = single ? 0 : sourceWidth * ((double)i / (count - 1) - .5);
            var line = CentipedeRay(from, aim, offset, length);
            centipede.Add(new(line.From, line.End, now + .6 + span * i / count, row, width / 2));
        }
    }

    async Task TickCentipede(Player player, double now)
    {
        foreach (var lane in centipede.ToArray())
        {
            if (lane.Visual != 0)
            {
                if (now < lane.RemoveAt) continue;
                centipede.Remove(lane);
                await SendWorldRemoval(player, lane.Visual, null);
                continue;
            }
            if (now < lane.At) continue;

            lane.Visual = player.TakeObjectId();
            lane.RemoveAt = now + .65;
            var beam = new BeamEffectObject(lane.From.X, lane.From.Y, 0, lane.End.X * BeamEffectObject.WorldPerCell,
                lane.End.Y * BeamEffectObject.WorldPerCell, 0, lane.Row);
            if (!await SendWorldCreate(player, lane.Visual,
                () => InstanceEntities.CreateObject(lane.Visual, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()),
                null, wake: true, awaitBirth: false))
            {
                centipede.Remove(lane);
                continue;
            }
            var hit = AtlasBosses.MemorySpell(player, boss, AtlasBosses.DreadCentipedeTendrilEffect);
            foreach (var peer in Watchers())
                if (LineDistance(peer.Walk.Position(now), lane.From, lane.End) <= lane.Width && centipedeHit.Add(peer.Id))
                    await Hit(peer, hit, lane.From);
        }
    }

    internal static StateMachineData TendrilState(bool retracted)
    {
        var initial = new StateMachineData([0], 0, ["retracted"]);
        return retracted ? initial.Set("retracted", 1) : initial;
    }

    async Task TickTendrils(Player player, double now)
    {
        if (tendrilStart is { } start && now >= start.At)
        {
            tendrilStart = null;
            if (start.Action == boss.ActionGeneration && QuestObjectTypes.Find(TendrilObject) is { } type
                && QuestObject.CanSerialize(type.Components, haveStateMachine: true))
            {
                int state = type.Components.ToList().IndexOf("StateMachine");
                int count = Math.Clamp(ClientTables.TableOrNull("SpawnObject")?.Row(128)?.Int("__col3") ?? 12, 1, 24);
                double facing = Math.Atan2(start.Aim.Y - start.From.Y, start.Aim.X - start.From.X);
                for (int i = 0; state >= 0 && i < count; i++)
                {
                    double angle = facing + (i - (count - 1) / 2d) * Math.PI / count;
                    var at = player.Layout.Near((start.From.X + (int)Math.Round(Math.Cos(angle) * 6),
                        start.From.Y + (int)Math.Round(Math.Sin(angle) * 6)));
                    uint tendril = player.TakeObjectId();
                    var obj = new QuestObject(at.X, at.Y, type.Components, (float)(angle + Math.PI / 2))
                        { StateMachine = TendrilState(false) };
                    if (await SendWorldCreate(player, tendril,
                        () => InstanceEntities.CreateObject(tendril, InstanceEntities.ObjectTypeHash(TendrilObject), obj.Blob()),
                        null, wake: true, awaitBirth: false))
                        tendrils.Add(new(tendril, now + TendrilLifetime, (byte)state));
                }
            }
        }

        foreach (var tendril in tendrils.ToArray())
        {
            if (now >= tendril.RemoveAt)
            {
                tendrils.Remove(tendril);
                await SendWorldRemoval(player, tendril.Id, null);
            }
            else if (double.IsPositiveInfinity(tendril.RemoveAt) && now >= tendril.RetractAt)
            {
                tendril.RemoveAt = now + TendrilRetractTime;
                await SendWorldRecord(player, tendril.Id,
                    InstanceEntities.StateMachineUpdate(tendril.Id, tendril.StateComponent, TendrilState(true)), null);
            }
        }
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        // Nobody left: the phase that was opening is dropped with its gate (AtlasBossFight.Step).
        phaseOpening = false;
        player.Area.Buffs.Clear(id, ImmunityRow, id);
        return Task.CompletedTask;
    }

    const string MemoryTearTelepad = "Metadata/MiscellaneousObjects/Memories_of_Zana/MemoryTearTelepad";
    static readonly string Defeated = Quests.InstanceFlag("IncarnationOfDread-Defeated");

    /// <summary>The Memory Tear rift beside the pulpit (an AreaTransitionToggleable, teleport1 to the MemoryTear room)
    /// opens once the Incarnation of Dread of the instance is dead; before, a player rushing up the stairs walked into
    /// it in the middle of the memory (live 2026-12-03).</summary>
    internal static bool? GateShown(Player player, AreaTransitionObject transition) =>
        MemoryScene.Reverence.Area == player.Layout.Id || MemoryScene.Reverence.UberArea == player.Layout.Id
            ? transition.SourceType != MemoryTearTelepad || player.Instance.HasState(Defeated)
            : null;

    protected override void OnStop()
    {
        RetireHallBarriers();
        RetireLooseObjects();
        ArenaHazards.RetireObjects(fightWorld.Area, [.. tendrils.Select(t => t.Id), .. centipede.Where(l => l.Visual != 0).Select(l => l.Visual)]);
        tendrils.Clear();
        centipede.Clear();
        centipedeHit.Clear();
        tendrilStart = null;
    }

    protected override async Task OnCleanup(Player player)
    {
        tendrilStart = null;
        foreach (var tendril in tendrils)
            await SendWorldRemoval(player, tendril.Id);
        tendrils.Clear();
        foreach (var lane in centipede)
            if (lane.Visual != 0) await SendWorldRemoval(player, lane.Visual);
        centipede.Clear();
        centipedeHit.Clear();

        if (boss.Dead || boss.Life == 0)
        {
            await Speak(id, DeathLine, DreadSpeaker);
            if (player.Instance.SetState(Defeated))
                foreach (var peer in Present()) await UpdateShownTransitions(peer, "the Incarnation of Dread is dead");
            // The music stops with it: the post-fight environment.
            await AreaEnvironments.Update(player, EnvironmentKey, [(PostFightEnvironment, EnvironmentFade)],
                [(FightEnvironment, EnvironmentFade)], "0x00df Incarnation of Dread post-fight environment");
        }
        else if (musicOn)
            await AreaEnvironments.Clear(player, EnvironmentKey, EnvironmentFade, "0x00df Incarnation of Dread music off");
        musicOn = false;
        if (boss.Dead || boss.Life == 0) await DropBossBarriers(player);
        if (arenaDoor is { Locked: true } door)
        {
            await SetArenaClosed(player, false);
            Console.WriteLine($"[gateway] {player.Connection.Remote} {Name} 0x{id:x} arena door 0x{door.Id:x} opens (fight over)");
        }
        // The fight's steps end here: the open barriers' cells go; the standing walls' stay (ArenaBarriers.Tick).
        SyncHallBarriers();
        await EndPortalPhase(player, aborted: true);
        await ClearChaosOrbs(player);
        await RemoveBearers(player);
        // The uber's lasting ground goes with the fight, and its random rose (MemoryTears clears it).
        ExpireHostileGrounds(player, id);
        player.Instance.ContentState.TryRemove(StrayRoseKey, out _);
        foreach (uint portal in closing) await SendWorldRemoval(player, portal);
        closing.Clear();
        scheduled.Clear();
        clips.Clear();
        await arena.Clear(player, all: true);
    }
}

/// <summary>
/// The Neglected Flame (<c>FragmentOfIgnorance__</c> in <c>MapWorldsCourtyardOfWasting</c>): Memory Thread miniboss
/// casting beam blasts, corridor blasts, circle mazes, beam bombs, and Rain of Stars.
/// </summary>
sealed class FragmentOfNeglectFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    protected override string Name => "[NeglectedFlame]";
    protected override ushort ImmunityRow => AtlasBosses.SirusImmunityRow;
    protected override string ShieldArt => AtlasBosses.SirusShieldArt;
    protected override string ShieldOffArt => AtlasBosses.SirusShieldOffArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextCorridor, nextRain, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    double intermissionEnds;

    protected override async Task Ticks(Player player, double now)
    {
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.5);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Swing(player, AtlasBosses.BossMeleeEffect);
            return;
        }
        if (now >= nextCorridor && distance <= 55)
        {
            nextCorridor = now + 12;
            var blast = Attack(player, AtlasBosses.FragNeglectCorridorEffect);
            Swing(player, AtlasBosses.FragNeglectCorridorEffect);
            await Effect(player, playerAt, AtlasBosses.SirusCorridorArt, 2.0, 1.2f);
            pending.Add((now + 1.1, playerAt, 10, blast with { Damage = blast.Damage.Scale(1.3) }, AtlasBosses.SirusNukeBeamArt));
            return;
        }
        if (now >= nextRain)
        {
            nextRain = now + 10;
            var bomb = Attack(player, AtlasBosses.FragNeglectBeamBombEffect);
            Swing(player, AtlasBosses.FragNeglectRainOfStarsEffect);
            for (int i = 0; i < 3; i++)
            {
                var at = player.Layout.Near((playerAt.X + AreaRng(player).Next(-10, 11), playerAt.Y + AreaRng(player).Next(-10, 11)));
                await Effect(player, at, AtlasBosses.SirusMeteorArt, 1.4);
                pending.Add((now + 1.1 + i * 0.25, at, 8, bomb, AtlasBosses.SirusMeteorImpactArt));
            }
            return;
        }
        if (now >= nextBeam)
        {
            nextBeam = now + 6;
            Swing(player, AtlasBosses.FragNeglectDeathProjEffect);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            Swing(player, AtlasBosses.FragNeglectCircleMazeEffect);
            intermissionEnds = now + 3.5;
            busyUntil = now + 2.0;
            return;
        }
        if (now >= intermissionEnds)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
        }
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        return Task.CompletedTask;
    }
}

/// <summary>
/// The Cardinal of Fear (<c>FragmentOfAnger</c> in <c>MapWorldsChambersOfImpurity</c>): Memory Thread miniboss
/// casting Shield Shards, Holy Blast Beam, Dash Slam, Net Mortar, Explosive Arrow, and Flameblast Ultimate.
/// </summary>
sealed class FragmentOfFearFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/memories_zana/cardinal_sanctus_vox/";
    const string CoreBeamArt = Art + "corebeam.ao";
    const string FlameblastChargeArt = Art + "flameblast_charge.ao";
    const string FlameblastExplodeArt = Art + "flameblast_explode.ao";
    const string GroundSlamArt = Art + "ground_slam.ao";
    const string ExplodeImpactArt = Art + "exploding_impact.ao";

    protected override string Name => "[CardinalOfFear]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => FlameblastChargeArt;
    protected override string ShieldOffArt => FlameblastExplodeArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextSlam, nextShards, nextArrow, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    double intermissionEnds;

    protected override async Task Ticks(Player player, double now)
    {
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.5);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Swing(player, AtlasBosses.FireUniqueMeleeEffect);
            return;
        }
        if (now >= nextBeam && distance <= 55)
        {
            nextBeam = now + 11;
            var beam = Attack(player, AtlasBosses.FragFearHolyBeamEffect);
            Swing(player, AtlasBosses.FragFearHolyBeamEffect);
            await Effect(player, playerAt, CoreBeamArt, 1.8, 1.3f);
            pending.Add((now + 1.0, playerAt, 9, beam with { Damage = beam.Damage.Scale(1.3) }, ExplodeImpactArt));
            return;
        }
        if (now >= nextSlam && distance <= 32)
        {
            nextSlam = now + 10;
            var slam = Attack(player, AtlasBosses.FragFearSlamEffect);
            Swing(player, AtlasBosses.FragFearSlamEffect);
            await Effect(player, playerAt, GroundSlamArt, 1.6);
            pending.Add((now + 0.85, playerAt, 9, slam, GroundSlamArt));
            return;
        }
        if (now >= nextArrow)
        {
            nextArrow = now + 8;
            Swing(player, AtlasBosses.FragFearExplosiveArrowEffect);
            return;
        }
        if (now >= nextShards)
        {
            nextShards = now + 6;
            Swing(player, AtlasBosses.FragFearShieldShardsEffect);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            await Shield(player, true);
            var centre = Stage(player);
            await Teleport(player, centre, now);
            var ult = Attack(player, AtlasBosses.FragFearUltimateEffect);
            Swing(player, AtlasBosses.FragFearUltimateEffect);
            pending.Add((now + 2.5, centre, 22, ult with { Damage = ult.Damage.Scale(1.6) }, FlameblastExplodeArt));
            intermissionEnds = now + 3.2;
            busyUntil = now + 2.0;
            return;
        }
        if (now >= intermissionEnds)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
        }
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        return Task.CompletedTask;
    }
}

/// <summary>
/// The Deceitful God (<c>FragmentOfBenevolence</c> in <c>MapWorldsTheatreOfLies</c>): Memory Thread miniboss
/// casting Super Projectiles, Delayed Blasts, Divine Charge, Corrupted Ball Lightning, and Divine Beam.
/// </summary>
sealed class FragmentOfDreadFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/memories_zana/innocence/";
    const string CoreBeamArt = Art + "core_beam.ao";
    const string DelayedBlastArt = Art + "delayed_blast.ao";
    const string BeamHitArt = Art + "beam_hit.ao";
    const string WaveArt = Art + "wave.ao";

    protected override string Name => "[DeceitfulGod]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => WaveArt;
    protected override string ShieldOffArt => BeamHitArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextBlast, nextProj, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    double intermissionEnds;

    protected override async Task Ticks(Player player, double now)
    {
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.5);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Swing(player, AtlasBosses.UniqueMeleeEffect);
            return;
        }
        if (now >= nextBeam && distance <= 55)
        {
            nextBeam = now + 11;
            var beam = Attack(player, AtlasBosses.FragDreadDivineBeamEffect);
            Swing(player, AtlasBosses.FragDreadDivineBeamEffect);
            await Effect(player, playerAt, CoreBeamArt, 1.8, 1.3f);
            pending.Add((now + 1.0, playerAt, 10, beam with { Damage = beam.Damage.Scale(1.3) }, BeamHitArt));
            return;
        }
        if (now >= nextBlast)
        {
            nextBlast = now + 9;
            var blast = Attack(player, AtlasBosses.FragDreadGreaterBlastEffect);
            Swing(player, AtlasBosses.FragDreadGreaterBlastEffect);
            await Effect(player, playerAt, DelayedBlastArt, 1.6, 1.4f);
            pending.Add((now + 1.2, playerAt, 11, blast with { Damage = blast.Damage.Scale(1.35) }, BeamHitArt));
            return;
        }
        if (now >= nextProj)
        {
            nextProj = now + 6;
            Swing(player, AtlasBosses.FragDreadOffsetProjEffect);
            return;
        }
        if (distance > Variety.AttackRange && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - Variety.AttackRange + 1) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            Swing(player, AtlasBosses.FragDreadSuperProjEffect);
            intermissionEnds = now + 3.5;
            busyUntil = now + 2.0;
            return;
        }
        if (now >= intermissionEnds)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
        }
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        return Task.CompletedTask;
    }
}
