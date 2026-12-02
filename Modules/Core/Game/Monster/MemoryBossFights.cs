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
    const string ColdBeamArt = Art + "cold_beam.ao";
    const string LightningBeamArt = Art + "lightning_beam.ao";
    const string MeteorDropArt = Art + "meteor_drop.ao";
    const string EyeLaserArt = Art + "eyelaser.ao";

    protected override string Name => "[IncarnationOfNeglect]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => ShieldFx;
    protected override string ShieldOffArt => IceWaveArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextProj, nextNova, nextBigBlast, nextBeam, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    int waves;
    double waveAt;

    protected override async Task Ticks(Player player, double now)
    {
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
            var beam = Attack(player, cold ? AtlasBosses.NeglectLaserBeamEffect : AtlasBosses.NeglectLaserBeam2Effect);
            Swing(player, cold ? AtlasBosses.NeglectLaserBeamEffect : AtlasBosses.NeglectLaserBeam2Effect);
            await Effect(player, playerAt, cold ? ColdBeamArt : LightningBeamArt, 2.0, 1.5f);
            pending.Add((now + 1.0, playerAt, 10, beam with { Damage = beam.Damage.Scale(1.3) }, EyeLaserArt));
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
        var beam = Attack(player, AtlasBosses.NeglectBeamDamageEffect);
        foreach (var peer in Watchers())
        {
            var at = peer.Walk.Position(now);
            await Effect(player, at, LargeMarkerArt, 1.3, 1.2f);
            pending.Add((now + 1.1, at, 9, beam with { Damage = beam.Damage.Scale(1.3) }, MeteorDropArt));
        }
        waveAt = now + 2.0;
        busyUntil = now + 1.6;
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0;
        return Task.CompletedTask;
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
    readonly List<(double At, uint Id, bool Shattered)> orbRemovals = [];
    readonly List<((int X, int Y) At, double Until)> burning = [];
    /// <summary>The combo's strikes: each homes on the nearest player when it lands.</summary>
    readonly List<(double At, MonsterAttack Attack)> homing = [];
    /// <summary>A thrown spear: released at <c>At</c> from <c>From</c> toward where its target stands then.</summary>
    readonly List<(double At, (int X, int Y) From)> spears = [];
    double beamFrom, beamUntil, beamAngle, beamTickAt;
    MonsterAttack? beamTick;
    readonly Dictionary<Player, ArenaHazards.Exposure> exposures = [];

    protected override async Task Ticks(Player player, double now)
    {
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
        foreach (var gone in orbRemovals.Where(r => r.At <= now).ToArray())
        {
            orbRemovals.Remove(gone);
            if (gone.Shattered) { await RemoveOrb(player, gone.Id); continue; }
            // Its death in stance 2 is the shatter clip; the object goes once the clip has played.
            await All(InstanceProtocol.LifeUpdate(gone.Id, 0));
            orbRemovals.Add((now + 1.5, gone.Id, true));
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
            await Beam(player, pos, playerAt, now, barrages: 3);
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
            Swing(player, throwEffect);
            await Say(SpearLines, now);
            // Released at charged_spear_throw_01's contact (4692 of 6400 ms), as the swing releases it.
            spears.Add((now + spear.Seconds * (AtlasBosses.ContactFraction(player, Variety, throwEffect) ?? 0.5), pos));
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
            SwingWith(player, combo with { NoContact = true, Seconds = Math.Max(combo.Seconds, ComboStrikes[^1] + 0.3) },
                AtlasBosses.FearFissureCastEffect);
            await Say(ComboLines, now);
            var strike = Attack(player, AtlasBosses.FearFissureSlamEffect);
            foreach (double t in ComboStrikes) homing.Add((now + t + HomingFlight, strike));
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
                    foreach (var peer in Present()) await ShowBossLifeBar(id, boss, peer);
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

    /// <summary>Rapture Beam: <c>AngerBossGigaBeam</c>'s clip (the client draws the beam) charges for
    /// <see cref="BeamCharge"/>, then the beam sweeps for its 3 s duration, turning after the nearest player at
    /// <see cref="BeamTurn"/> radians a second; whoever stands in it takes Anger's Intensity's fire each half second.
    /// <c>GTAngerBossBarrageLeft</c>/<c>Right</c> drop <c>MMSAngerBossBeamBarrage</c> salvos in front of it.</summary>
    async Task Beam(Player player, (int X, int Y) pos, (int X, int Y) playerAt, double now, int barrages)
    {
        var dot = AtlasBosses.DamageOverTime(player, AtlasBosses.FearGigaBeamEffect, boss.Level);
        var beam = dot.MaxTotal > 0
            ? new MonsterAttack(AtlasBosses.Skill(Variety, AtlasBosses.FearGigaBeamEffect), 1.5, 60, dot.Scale(0.5)) { Spell = true, Scripted = true }
            : Attack(player, AtlasBosses.FearBeamBarrageEffect);
        // The boss stays in tendril_attack_02 (7866 ms) until it ends: an order sooner is dropped by the client.
        // AngerBossGigaBeam carries no uses_animation_length stat, so its cast time (1 s) is not the clip's: the client
        // dropped the orders sent 4.2 s in (live 2026-12-02, 16:58:43).
        double clip = AtlasBosses.ClipSeconds(player, Variety, AtlasBosses.FearGigaBeamEffect) ?? 0;
        SwingWith(player, beam with { NoContact = true, Seconds = Math.Max(BeamCharge + BeamSeconds, clip) }, AtlasBosses.FearGigaBeamEffect);
        await Effect(player, pos, AimBeamArt, BeamCharge, 1.3f);
        beamTick = beam;
        beamFrom = now + BeamCharge;
        beamUntil = beamFrom + BeamSeconds;
        beamTickAt = beamFrom;
        beamAngle = Math.Atan2(playerAt.Y - pos.Y, playerAt.X - pos.X);
        var mortar = Attack(player, AtlasBosses.FearBeamBarrageEffect);
        var rng = AreaRng(player);
        for (int i = 0; i < barrages * 2; i++)
        {
            double angle = beamAngle + (i % 2 == 0 ? -1 : 1) * (0.25 + 0.15 * (i / 2));
            double reach = 12 + rng.Next(22);
            var at = player.Layout.Near(((int)(pos.X + Math.Cos(angle) * reach), (int)(pos.Y + Math.Sin(angle) * reach)));
            double lands = beamFrom + 0.4 + 0.5 * (i / 2);
            await Effect(player, at, AimBeamArt, lands - now, 0.8f);
            pending.Add((lands, at, 7, mortar, SolarPulseArt));
        }
    }

    const double BeamCharge = 1.0, BeamSeconds = 3.0, BeamTurn = 0.6, BeamLength = 70, BeamWidth = 5;

    const double BeamDebuffSeconds = 3;

    async Task BeamSweep(Player player, double now)
    {
        if (beamTick is not { } tick || now < beamFrom) return;
        if (now >= beamUntil) { beamTick = null; return; }
        var from = boss.Walk.Position(now);
        if (Watchers().MinBy(p => Distance(from, p.Walk.Position(now))) is { } prey)
        {
            var at = prey.Walk.Position(now);
            double want = Math.Atan2(at.Y - from.Y, at.X - from.X);
            double turn = Math.IEEERemainder(want - beamAngle, Math.Tau);
            double step = BeamTurn * 0.1;   // the fight steps about ten times a second
            beamAngle += Math.Clamp(turn, -step, step);
        }
        if (now < beamTickAt) return;
        beamTickAt = now + 0.5;
        var end = ((int)(from.X + Math.Cos(beamAngle) * BeamLength), (int)(from.Y + Math.Sin(beamAngle) * BeamLength));
        foreach (var peer in Watchers())
            if (LineDistance(peer.Walk.Position(now), from, end) <= BeamWidth)
            {
                // Anger's Intensity (anger_boss_beam) for AngerBossGigaBeam's base_skill_effect_duration (3000 ms); its
                // fire per minute is not in the client's tables, so the damage stays the beam's own ticks.
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.FearBeamDebuffRow, id, U68: Buff.Seconds(BeamDebuffSeconds)));
                await Hit(peer, tick, from);
            }
    }

    /// <summary>How long a combo fissure travels before it lands under its target.</summary>
    const double HomingFlight = 0.5;

    async Task HomingStrikes(Player player, double now)
    {
        foreach (var strike in homing.Where(h => h.At <= now).ToArray())
        {
            homing.Remove(strike);
            var from = boss.Walk.Position(now);
            if (Watchers().MinBy(p => Distance(from, p.Walk.Position(now))) is not { } prey) continue;
            var at = prey.Walk.Position(now);
            await Effect(player, at, FissureArt, 1.4, 1.2f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), at) <= 7)
                    await Hit(peer, strike.Attack, at);
        }
    }

    /// <summary>A spear released: it flies to where its target stood at release. An orb on its line beyond that point
    /// is destroyed when the target has dodged (stands off the line by then).</summary>
    async Task SpearImpacts(Player player, double now)
    {
        foreach (var spear in spears.Where(s => s.At <= now).ToArray())
        {
            spears.Remove(spear);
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
        if (Monsters.Find(OrbDaemon) is not { Supported: true } orbVariety || orbVariety.Id != OrbDaemon) return;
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
            uint orb = await SpawnMonster(player, orbVariety, boss.Level, MonsterRarity.Normal, at.X, at.Y, friendly: true,
                scripted: true, extraStats: [(Stat.BaseCannotBeDamaged, 1)], owned: (_, m) => m.NoRewards = true);
            if (orb == 0) continue;
            orbs.Add((orb, at));
            await PlayBasic(player, orb, at, "Emerge");
        }
    }

    /// <summary>GSAngerBossOrbShatter at the orb, after the hit that broke it lands; the orb plays its detonation and goes.</summary>
    async Task Detonate(Player player, (uint Id, (int X, int Y) At) orb, double at)
    {
        orbs.Remove(orb);
        if (player.Area.Monsters.TryGetValue(orb.Id, out var monster))
            await SetMonsterStateAsync(player, orb.Id, monster, "detonate", 1);
        await PlayBasic(player, orb.Id, orb.At, "ChangeToStance2");
        orbRemovals.Add((at, orb.Id, false));
        pending.Add((at, orb.At, 11, Attack(player, AtlasBosses.FearOrbShatterEffect), SolarPulseArt));
    }

    static async Task RemoveOrb(Player player, uint id)
    {
        if (player.Area.Monsters.Remove(id, out var orb)) orb.Dead = true;
        await SendWorldRemoval(player, id, $"0x02bd Fear solar orb 0x{id:x} removed");
    }

    static (int X, int Y) Lerp((int X, int Y) a, (int X, int Y) b, double t) =>
        ((int)Math.Round(a.X + (b.X - a.X) * t), (int)Math.Round(a.Y + (b.Y - a.Y) * t));

    static (int X, int Y) Beyond((int X, int Y) from, (int X, int Y) to, double length)
    {
        double d = Math.Max(1, Distance(from, to));
        return ((int)Math.Round(from.X + (to.X - from.X) / d * length), (int)Math.Round(from.Y + (to.Y - from.Y) / d * length));
    }

    /// <summary>Fear has no phase gate (<see cref="AtlasBosses.Phases"/>): never entered.</summary>
    protected override Task Intermission(Player player, double now) => Task.CompletedTask;


    protected override async Task OnCleanup(Player player)
    {
        if (boss.Dead || boss.Life == 0) await Speak(id, FearDeath, FearSpeaker);
        await arena.Clear(player, all: true);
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
            else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.FearOrbFireRow);
            await RefreshPlayerStats(peer);
        }
    }

    async Task ClearArena(Player player)
    {
        foreach (var orb in orbs.ToArray()) await RemoveOrb(player, orb.Id);
        foreach (var gone in orbRemovals.ToArray()) await RemoveOrb(player, gone.Id);   // shattering or not
        orbs.Clear();
        orbRemovals.Clear();
        burning.Clear();
        pending.Clear();
        homing.Clear();
        spears.Clear();
        beamTick = null;
        exposures.Clear();
        await OrbFire(AreaTime(player));
    }
}

/// <summary>
/// Incarnation of Dread (<c>BenevolenceBoss</c> / <c>BenevolenceBossUBER</c> in <c>MapWorldsMemoryBoss3*</c>):
/// Cascade Slam, Double Front Slam, Elemental Portal Volleys, Celestial Eyebeam, Shrinking Fire Nova, and Bullet Hell
/// elemental barrage intermissions.
/// </summary>
sealed class DreadFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/memories_zana/benevolence/";
    const string ChaosBlastTelegraphArt = Art + "chaos_blast_telegraph.ao";
    const string ChaosBlastArt = Art + "chaos_blast.ao";
    const string EyebeamArt = Art + "eyebeam_laser.ao";
    const string ColdBeamBlastArt = Art + "cold_beam_blast.ao";
    const string ShrinkArt = Art + "shrink.ao";
    const string RoseExplodeArt = Art + "rose_comb_explode.ao";
    const string PortalChaosArt = Art + "portal_chaos.ao";
    const string PortalFireArt = Art + "portal_fire.ao";
    const string PortalIceArt = Art + "portal_ice.ao";
    const string PortalLightningArt = Art + "portal_lightning.ao";

    protected override string Name => "[IncarnationOfDread]";
    protected override ushort ImmunityRow => AtlasBosses.ElderImmunityRow;
    protected override string ShieldArt => PortalChaosArt;
    protected override string ShieldOffArt => RoseExplodeArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextCascade, nextEyebeam, nextVolley, nextShrink, nextTeleSlam, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    int waves;
    double waveAt;

    protected override async Task Ticks(Player player, double now)
    {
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

        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Swing(player, AtlasBosses.UniqueMeleeEffect);
            return;
        }
        if (now >= nextEyebeam && distance <= 60)
        {
            nextEyebeam = now + 11;
            var beam = Attack(player, AtlasBosses.DreadCelestialBeamEffect);
            Swing(player, AtlasBosses.DreadEyebeamEffect);
            await Effect(player, pos, EyebeamArt, 2.0, 1.5f);
            pending.Add((now + 1.0, playerAt, 10, beam with { Damage = beam.Damage.Scale(1.35) }, ColdBeamBlastArt));
            return;
        }
        if (now >= nextTeleSlam && distance is > 16 and < 60)
        {
            nextTeleSlam = now + 15;
            var to = player.Layout.Near(playerAt);
            await Teleport(player, to, now);
            var slam = Attack(player, AtlasBosses.DreadTeleSlamEffect);
            Swing(player, AtlasBosses.DreadDoubleFrontSlamEffect);
            await Effect(player, to, ChaosBlastTelegraphArt, 1.3, 1.4f);
            pending.Add((now + 1.1, to, 12, slam with { Damage = slam.Damage.Scale(1.5) }, ChaosBlastArt));
            return;
        }
        if (now >= nextShrink && distance <= 32)
        {
            nextShrink = now + 14;
            var nova = Attack(player, AtlasBosses.DreadShrinkingNovaEffect);
            Swing(player, AtlasBosses.DreadShrinkingNovaEffect);
            await Effect(player, pos, ShrinkArt, 2.2, 1.8f);
            pending.Add((now + 1.4, pos, 20, nova with { Damage = nova.Damage.Scale(1.4) }, RoseExplodeArt));
            return;
        }
        if (now >= nextCascade && distance <= 36)
        {
            nextCascade = now + 9;
            var cascade = Attack(player, AtlasBosses.DreadCascadeSlamEffect);
            Swing(player, AtlasBosses.DreadCascadeSlamEffect);
            await Effect(player, playerAt, ChaosBlastTelegraphArt, 1.2);
            pending.Add((now + 0.9, playerAt, 9, cascade, ChaosBlastArt));
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 6.5;
            int[] volleys = [AtlasBosses.DreadCentipedeEffect, AtlasBosses.DreadLightningProjEffect, AtlasBosses.DreadColdProjEffect];
            Swing(player, volleys[AreaRng(player).Next(volleys.Length)]);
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
            var centre = Stage(player);
            await Teleport(player, centre, now);
            Swing(player, AtlasBosses.DreadBulletHellStartEffect);
            string[] portals = [PortalFireArt, PortalIceArt, PortalLightningArt, PortalChaosArt];
            for (int i = 0; i < 4; i++)
            {
                double a = Math.PI / 4 + i * Math.PI / 2;
                var at = player.Layout.Near((centre.X + (int)(Math.Cos(a) * 18), centre.Y + (int)(Math.Sin(a) * 18)));
                await Effect(player, at, portals[i], 6.5, 1.3f);
            }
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
            nextVolley = now + 2;
            busyUntil = now + 1;
            return;
        }
        waves++;
        int effect = waves % 2 == 1 ? AtlasBosses.DreadFireProjEffect : AtlasBosses.DreadChaosProjEffect;
        Swing(player, effect);
        waveAt = now + 1.8;
        busyUntil = now + 1.4;
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0;
        return Task.CompletedTask;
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
