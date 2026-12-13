using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static Game;
using static AtlasBosses;

/// <summary>
/// The Shaper (MonsterVarieties <c>Metadata/Monsters/AtlasBosses/TheShaperBoss</c>, The Shaper's Realm, level 84; and
/// <c>TheShaperBossUberElder</c> in the Uber Elder arena). His own GrantedEffectsKeys are the kit played here: the melee
/// (481), the Celestial Beam (6093, a three-second degen), the accelerating projectiles (6106), the flicker slam (6091),
/// the banish (6092), monster portal (6090) and bullet hell (6111-6114) behind his immunity shield.
/// <para>Damage comes from each effect's own stat set at the area's level (<see cref="AtlasBosses.Attack"/> and
/// <see cref="AtlasBosses.DamageOverTime"/>), so the numbers move with the fight's level instead of being written here.
/// The melee keeps the variety's own attack time and reach (1755 ms, 6-12 units); everything else uses the clip's cast
/// time, which is what keeps the fight paced like the original's.</para>
/// </summary>
sealed partial class ShaperFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    readonly InstanceWorld world = player.Instance.World;
    readonly bool realm = IsRealm(player);
    protected override bool PauseOnWipe => realm;
    protected override string Name => "[Shaper]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => AtlasBosses.ShaperShieldArt;
    protected override string ShieldOffArt => AtlasBosses.ShaperShieldOffArt;
    // The blink of an intermission goes to the arena's middle marker, not to the layout's spawn (the map entry, 1050
    // cells away from where he actually stands).
    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextVolley, nextFlicker, nextChase;
    // The beam keeps the line from the Shaper to the aim point for its three-second clip.
    double beamUntil, beamNextTick;
    (int X, int Y) beamStart, beamEnd;
    DamagePacket beamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> beamExposure = [];

    // The banish (50%, 25%): AtlasBossTeleportPlayer 6092 (shaper_banish_player), the player's and Zana's
    // release_projectile_player art (MiscAnimated ShaperRetreatPlayerTeleport).
    const string BanishArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/bullet_hell/release_projectile_player/release_projectile_player.ao";

    // Volatile Anomalies (ShaperSummonFragment 3429, summon_specific_monsters_on_self, the summon's art the bullet hell's
    // release_projectile): a slow grey ball seeks the nearest player; touching them leaves a vortex (Maelstorm ground,
    // art variation 3 = TheShaper super_blackhole; the Anomaly's AnomalyFrostboltNovaSpace 5824 cold degen) for 25 s
    // (fandom). Vortices go when a phase ends (the banish); balls stay. More often in phase 2, far more in phase 3
    // (Maxroll, fandom): the cadence per phase is chosen.
    const int VortexGroundEffect = 5824, VortexArtVariation = 3, MaxAnomalies = 10;
    const string AnomalyVariety = "Metadata/Monsters/Anomaly/Anomaly";
    const string AnomalySpawnArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/bullet_hell/release_projectile/release_projectile.ao";
    const double VortexSeconds = 25, VortexRadius = 12.8, AnomalyTouch = 3, AnomalySteerEvery = 0.5;
    readonly List<(uint Id, SpawnedMonster Monster)> anomalies = [];
    double nextVortex, nextAnomalySteer;
    bool anomalyMissingLogged;
    double VortexEvery() => Phases?.NextPercent switch { 25 => 7, 0 => 5, _ => 9 };

    // Monster Portal (AtlasBossPortalWarp 6090, shaper_open_portal, base_skill_effect_duration 25000): he blinks to the
    // arena's side and opens a portal (TheShaperMonsterSpawner: ZonePortal2/kaom_portal.ao), immune while it is open;
    // Shaped monsters (*ShaperMinion, AI Standard/SpecialAttackZana) come out one at a time (fandom). When it closes:
    // portal_explode. Zana (fandom): the monsters drain her; at none she retreats, slowly recovers, and makes no bubble
    // meanwhile. Not in the data, chosen: first portal 30 s into the fight, then every 60 s; a monster every 2.5 s; Zana
    // 100 health, 5 a second per shaped monster within 10 cells, 2 a second back.
    const string PortalArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/zoneportal2/kaom_portal.ao";
    const string PortalCloseArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/portal_explode/explode.ao";
    const double PortalSeconds = 25, PortalFirst = 30, PortalEvery = 60, PortalSpawnEvery = 2.5;
    // Live: the portal closes once Zana has been kept alive a few seconds (fandom): after PortalMaxMonsters have come
    // out and none is left for PortalQuietSeconds, or at PortalSeconds.
    const int PortalMaxMonsters = 6;
    const double PortalQuietSeconds = 3;
    // Live bullet hell: ~11 s of purple bullets across the arena (reference video 2:40-2:51): 12 rings, 0.9 s apart.
    const int BulletHellWaves = 12;
    const double ZanaBubbleRadius = 14;          // was 12: the art (scale 1.5) reads bigger than the safe zone
    const double BubbleLinger = 2.5;             // the bubble stays until the last ring's bullets are gone
    double bubbleEndAt;
    const int BulletHellHopMin = 22, BulletHellHopMax = 40;   // his blink between rings, cells from Zana's bubble
    const int PortalOffset = 16;                              // live: the portal stands beside him, not on him
    const float PortalScale = 0.7f;
    double portalQuietSince;

    void Immune(Player player, bool on)
    {
        if (Phases is { } gate) gate.DamageTakenPercent = on ? 0 : 100;
        CampaignBossHelpers.SetInvulnerable(player, id, boss, on);
    }
    const double ZanaReach = 10, ZanaDrainPerSecond = 5, ZanaRecoverPerSecond = 2;
    static readonly string[] ShapedMinions =
    [
        "Metadata/Monsters/KaomWarrior/KaomWarrior2ShaperMinion", "Metadata/Monsters/KaomWarrior/KaomWarrior3ShaperMinion",
        "Metadata/Monsters/KaomWarrior/KaomArcherShaperMinion", "Metadata/Monsters/Cockerel/CockerelShaperMinion",
        "Metadata/Monsters/Cockerel/CockerelBowShaperMinion", "Metadata/Monsters/Pitbull/PitbullShaperMinion",
        "Metadata/Monsters/Undying/CityStalkerMaleWorkerColdShaperMinion",
        "Metadata/Monsters/Undying/CityStalkerMaleFreezingPulse2ShaperMinion", "Metadata/Monsters/Grappler/GrapplerShaperMinion",
        "Metadata/Monsters/Spiders/SpiderThornShaperMinion", "Metadata/Monsters/Spiders/SpiderThornViperStrikeShaperMinion",
        "Metadata/Monsters/Spiders/SpiderThornFlickerStrikeShaperMinion", "Metadata/Monsters/Bandits/BanditMeleeMaulShaperMinion",
        "Metadata/Monsters/Bandits/BanditMeleePunctureShaperMinion", "Metadata/Monsters/Bandits/BanditMeleeSwordShaperMinion",
    ];
    double nextPortal, portalUntil, portalNextSpawn, zanaTickAt;
    (int X, int Y) portalAt;
    uint portalFx;
    int portalSpawned;
    readonly List<uint> portalMinions = [];
    double zanaHealth = 100;
    bool zanaRecovering;

    // Clones (phase 3, fandom/Maxroll): an invulnerable copy uses the skill he is casting at the same time, then goes.
    // The data's own copies: TheShaperBossBeamOnly (6094), ProjectilesOnly (6107), MeleeOnly (481). At most one every 5 s
    // (chosen); the beam copy stands across the player from him, the melee one beside the player.
    const string CloneBeamVariety = "Metadata/Monsters/AtlasBosses/TheShaperBossBeamOnly";
    const string CloneProjectileVariety = "Metadata/Monsters/AtlasBosses/TheShaperBossProjectilesOnly";
    const string CloneMeleeVariety = "Metadata/Monsters/AtlasBosses/TheShaperBossMeleeOnly";
    const int CloneBeamEffect = 6094, CloneProjectileEffect = 6107;
    const double CloneEvery = 5;
    double nextClone;
    readonly List<(uint Id, double Gone)> clones = [];
    double cloneBeamUntil, cloneBeamNextTick;
    (int X, int Y) cloneBeamStart, cloneBeamEnd;
    DamagePacket cloneBeamDamage = DamagePacket.Empty;
    readonly Dictionary<Player, ArenaHazards.Exposure> cloneBeamExposure = [];

    // The banish sends the players and Zana to the realm's own gauntlets (mapatlas_shaper.dgr _gauntlet_north, then
    // _gauntlet_south: Gauntlets/<theme>/Rooms/gauntlet_begin.arm with its telepad (telepad10/11), gauntlet_end.arm with
    // the ShaperGauntletBossMarker). The Uncreated / The Unshaped waits at the end; its death opens a portal
    // (shaper_portal/rig.ao) back to the arena. While away he heals, more the longer it takes (Maxroll): 0.5% a second,
    // at most +20% (chosen). No gauntlet found: the old stand-in beside the player.
    const string ReturnPortalArt = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theshaper/shaper_portal/rig.ao";
    const double AwayHealPctPerSecond = 0.5, AwayHealCapPct = 20, ReturnPortalWait = 90;
    readonly List<uint> gauntletPacks = [];
    readonly Dictionary<Player, object> fading = [];
    (int X, int Y)[]? gauntletStart, gauntletEnd;
    bool gauntletsFound, awayInGauntlet;
    (int X, int Y) standinAt, returnPortalAt;
    uint returnPortalFx, lifeAtBanish;
    double healAt, healCap;
    // A threshold's intermission: the shield, the blink to the middle, then bullet hell.
    bool intermission;
    int waves;
    double waveAt;
    // Zana arena presence (MapWorldsShapersRealm / MapAtlasShapersRealm / MapWorldsElderArenaUber): protective bubble
    // during Bullet Hell and Shaper fight dialogue.
    uint zanaId, zanaBubbleFx;
    bool zanaSpawned, ownsZana;

    // The realm's voice script (NPCTextAudio rows; speakers: NPCs 181 the Shaper, 323 Zana). The seconds are the client's
    // own .ogg lengths (Content.ggpk): the intro holds the fight for its whole line and the return lines follow each other.
    // The Sh01 "generic" intro/outro rows (1358-1368) belong to shaped maps, not to this fight.
    const ushort ShaperNpc = 181, ZanaNpc = 323;
    const ushort RealmEntryLine = 1294, IntroLine = 1337, PlayerDeathLine = 1183;
    const double IntroSeconds = 14.34;
    static readonly ushort[] BanishLines = [1369, 1370, 1371, 1372, 1373, 1374];
    readonly List<(double At, ushort Line, ushort Speaker, Player? Only)> lines = [];
    readonly HashSet<Player> fallen = [];
    // When the last line sent stops playing: a line that follows an event waits for it instead of talking over it.
    double voiceUntil;
    static double Seconds(ushort line) => line switch
    {
        1294 => 7.64, 1337 => 14.34, 1338 => 3.64, 1339 => 6.11, 1340 => 4.42, 1341 => 6.34,
        669 => 3.00, 670 => 4.00, 673 => 4.00, 674 => 4.23, 1183 => 7.01, _ => 2.0, // the banish cries are 1.5-2 s
    };
    double introUntil;
    bool introDone;
    // With no generated gauntlet the miniboss stands beside the player in the arena.
    int banishStep, banishNo;
    double banishAt;
    uint standinId;
    static readonly string[] StandinVarieties =
        ["Metadata/Monsters/Undying/CityStalkerFemaleShaperBoss1", "Metadata/Monsters/Undying/CityStalkerFemaleShaperBoss2"];
    const double StandinFallbackSeconds = 25;

    static bool IsRealm(Player player) => player.Layout.Id is "MapWorldsShapersRealm" or "MapAtlasShapersRealm";
    (int X, int Y) zanaBubbleAt;
    bool zanaBubbleActive;

    Player[] InArena(double now) => [.. Watchers().Where(p => !realm || InWakeZone(Stage(p), p.Walk.Position(now)))];

    static bool HasZanaArena(Player player) => player.Layout.Id is "MapWorldsShapersRealm" or "MapAtlasShapersRealm" or "MapWorldsElderArenaUber";

    async Task EnsureZana(Player player)
    {
        if (zanaSpawned || !HasZanaArena(player)) return;
        zanaSpawned = true;
        bool uberElder = player.Layout.Id == "MapWorldsElderArenaUber";
        string varietyId = uberElder ? AtlasBosses.ZanaUberElderVariety : AtlasBosses.ZanaShaperVariety;
        foreach (var (existingId, existing) in player.Area.Monsters)
            if (existing.Variety?.Id is AtlasBosses.ZanaShaperVariety or AtlasBosses.ZanaElderVariety or AtlasBosses.ZanaUberElderVariety && !existing.Dead)
            { zanaId = existingId; return; }
        if (Monsters.Find(varietyId) is not { Supported: true } zanaV || zanaV.Id != varietyId) return;
        var centre = Stage(player);
        var at = player.Layout.Near((centre.X - 12, centre.Y + 8));
        zanaId = await SpawnMonster(player, zanaV, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, scripted: true, instanceOwned: true, ownedCurrent: () => Running,
            owned: (_, m) => { m.NoRewards = true; m.EntranceGrace = true; });
        ownsZana = zanaId != 0;
        zanaSpawned = ownsZana;
    }

    async Task SetZanaBubble(Player player, bool active, double now)
    {
        if (active == zanaBubbleActive) return;
        zanaBubbleActive = active;
        if (active)
        {
            var centre = Stage(player);
            zanaBubbleAt = player.Layout.Near((centre.X, centre.Y + 12));
            await MoveZana(player, zanaBubbleAt, now);
            zanaBubbleFx = await Effect(player, zanaBubbleAt, AtlasBosses.ZanaBubbleArt, double.PositiveInfinity, 1.5f);
        }
        else
        {
            await RemoveEffect(zanaBubbleFx);
            zanaBubbleFx = 0;
            foreach (var peer in Present())
            {
                var st = AtlasBosses.EffectsOf(peer);
                if (st.ZanaBubble)
                {
                    st.ZanaBubble = false;
                    peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
            }
        }
    }

    protected override async Task Ticks(Player player, double now)
    {
        await StepFragment(player, now);
        await EnsureZana(player);
        await SpeakDue(now);
        if (realm)
            foreach (var peer in Present())
            {
                if (peer.PlayerLife > 0) { fallen.Remove(peer); continue; }
                if (fallen.Add(peer)) { Queue(now, PlayerDeathLine, ShaperNpc, peer); await SpeakDue(now); }
            }
        if (zanaBubbleActive)
        {
            foreach (var peer in Present())
            {
                bool inside = peer.PlayerLife > 0 && Distance(peer.Walk.Position(now), zanaBubbleAt) <= ZanaBubbleRadius;
                var st = AtlasBosses.EffectsOf(peer);
                if (inside != st.ZanaBubble)
                {
                    st.ZanaBubble = inside;
                    if (inside) peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ZanaBubbleBuffRow, zanaId, U68: Buff.Seconds(16)));
                    else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ZanaBubbleBuffRow);
                    await RefreshPlayerStats(peer);
                }
            }
        }
        if (realm)
        {
            ZanaHealthTick(player, now);
            if (awayInGauntlet && banishStep is 2 or 4)
            {
                // A returning player reaches the arena through the same Nexus gate as everyone else.
                if (banishStep == 2 && gauntletStart is { } starts)
                    foreach (var peer in InArena(now))
                        FadeTo(peer, player.Layout.Near(starts[banishNo]), true);
                if (Watchers().Any(p => InGauntlet(p, now)) || banishStep == 4 && InArena(now).Length > 0)
                    await Banish(player, now);
            }
            await PortalTicks(player, now);
            await SteerAnomalies(player, now);
            await CloneTicks(player, now);
        }
        if (beamDamage.IsZero || now >= beamUntil || now < beamNextTick) return;
        beamNextTick = now + 0.5;
        foreach (var peer in Watchers())
        {
            if (!beamExposure.TryGetValue(peer, out var exposure)) beamExposure[peer] = exposure = new();
            await DamageOverTime(peer, exposure, beamDamage, now, InsideBeam);
        }
    }

    bool InsideBeam((int X, int Y) at) => InsideBeam(at, beamStart, beamEnd);

    internal static bool InsideBeam((int X, int Y) at, (int X, int Y) beamStart, (int X, int Y) beamEnd)
    {
        double dx = beamEnd.X - beamStart.X, dy = beamEnd.Y - beamStart.Y;
        double x = at.X - beamStart.X, y = at.Y - beamStart.Y;
        double length = dx * dx + dy * dy;
        double t = length > 0 ? Math.Clamp((x * dx + y * dy) / length, 0, 1) : 0;
        x -= t * dx;
        y -= t * dy;
        return x * x + y * y <= 7 * 7;
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = InArena(now);
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);
        player = target;

        if (TrySummonFragment(target, now)) return;
        if (realm && now >= nextPortal)
        {
            nextPortal = now + PortalEvery;
            await OpenMonsterPortal(player, playerAt, now);
            return;
        }
        if (realm && now >= nextVortex)
        {
            nextVortex = now + VortexEvery();
            SwingWith(player, Attack(player, VortexEffect) with { NoContact = true }, VortexEffect);
            await SpawnAnomaly(player, playerAt, now);
            return;
        }
        if (distance <= Variety.AttackRange + 1 && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.4;
            Swing(player, AtlasBosses.ShaperMeleeEffect);
            Console.WriteLine($"[gateway] {Name} 0x{id:x} melee at {distance:0} cells");
            await Clone(player, playerAt, CloneMeleeVariety, AtlasBosses.ShaperMeleeEffect, now);
            return;
        }
        if (now >= nextBeam)
        {
            nextBeam = now + 15;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} beam at {playerAt} from {distance:0} cells");
            await Beam(target, playerAt, now);
            await Clone(player, playerAt, CloneBeamVariety, CloneBeamEffect, now);
            return;
        }
        if (now >= nextFlicker && distance is > 14 and < 70)
        {
            nextFlicker = now + 12;
            await FlickerSlam(player, playerAt, now);
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 8;
            Swing(player, AtlasBosses.AcceleratingProjectilesEffect);
            Console.WriteLine($"[gateway] {Name} 0x{id:x} volley at {distance:0} cells");
            await Clone(player, playerAt, CloneProjectileVariety, CloneProjectileEffect, now);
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

    /// <summary>Fixes the Celestial Beam's source and aim at cast time, then deals its typed degeneration along that line.</summary>
    async Task Beam(Player player, (int X, int Y) at, double now)
    {
        beamDamage = AtlasBosses.DamageOverTime(player, AtlasBosses.CelestialBeamEffect, boss.Level);
        beamStart = boss.Walk.Position(now);
        beamEnd = at;
        beamExposure.Clear();
        beamUntil = now + 3;
        beamNextTick = now + 0.6;
        SwingWith(player, Attack(player, AtlasBosses.CelestialBeamEffect) with { NoContact = true }, AtlasBosses.CelestialBeamEffect);
        await Effect(player, beamEnd, AtlasBosses.CelestialBeamArt, 3.6, 1.6f);
    }

    /// <summary>The slam uses the level 84 or 85 stat set of AtlasBossFlickerSlam.</summary>
    async Task FlickerSlam(Player player, (int X, int Y) playerAt, double now)
    {
        var pos = boss.Walk.Position(now);
        await Effect(player, pos, AtlasBosses.FlickerSlamDisappearArt, 1.2);
        var to = Landing(player, playerAt);
        await Teleport(player, to, now);
        await Effect(player, to, AtlasBosses.FlickerSlamAppearArt, 1.2);
        var slam = Attack(player, AtlasBosses.FlickerSlamEffect);
        await Effect(player, boss.Walk.Position(now), AtlasBosses.FlickerSlamArt, 2.5);
        int Get(uint stat) => ArenaHazards.Stat(player, FlickerSlamEffect, boss.Level, stat);
        double more = 1 + Get(Stat.ActiveSkillDamagePlusPctFinal) / 100d;
        double radius = 9 * (1 + Get(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
        SwingWith(player, slam with
        {
            Damage = slam.Damage.Scale(more),
            CannotBeBlockedDodgedOrSuppressed = Get(Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0,
        }, FlickerSlamEffect, area: true, radius: radius);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} teleport slam: x{more:0.00}, {slam.Damage.MaxTotal * more:0} max, radius {radius}, clip {slam.Seconds:0.00} s");
    }

    // A walkable cell next to the player, the distance the flicker slam's clip covers.
    (int X, int Y) Landing(Player player, (int X, int Y) playerAt)
    {
        for (int radius = 4; radius <= 10; radius += 2)
            for (int step = 0; step < 8; step++)
            {
                double angle = Math.Tau * step / 8;
                int x = playerAt.X + (int)Math.Round(Math.Cos(angle) * radius);
                int y = playerAt.Y + (int)Math.Round(Math.Sin(angle) * radius);
                if (player.Layout.WalkableFor(x, y, 0)) return (x, y);
            }
        return player.Layout.Near((playerAt.X, playerAt.Y));
    }

    void Queue(double at, ushort line, ushort speaker, Player? only = null) => lines.Add((at, line, speaker, only));

    async Task SpeakDue(double now)
    {
        if (lines.Count == 0) return;
        foreach (var due in lines.Where(l => l.At <= now).ToArray())
        {
            lines.Remove(due);
            Player[] to = due.Only is { } one ? [one] : Present();
            if (due.Only is { } recipient && (recipient.Closed || recipient.LeavingArea || recipient.Area != area)) continue;
            foreach (var peer in to)
                await Send(peer, InstanceNpcs.TextAudio(due.Speaker == ZanaNpc ? zanaId : 0, due.Speaker, due.Line),
                    $"{Name} NPCTextAudio {due.Line}");
            voiceUntil = Math.Max(voiceUntil, now + Seconds(due.Line));
            Console.WriteLine($"[gateway] {Name} 0x{id:x} line {due.Line} (npc {due.Speaker}, object 0x{(due.Speaker == ZanaNpc ? zanaId : 0):x}) to {to.Length} player(s)");
        }
    }

    // Every entry into the realm (live video 0:12, beside "You have entered The Shaper's Realm."), a second after the bind
    // so the client has the area first.
    protected override Task OnBound(Player player)
    {
        if (realm)
        {
            var now = AreaTime(player);
            Queue(now + 1, RealmEntryLine, ShaperNpc, player);
            FindGauntlets(player);
            // A module reload retires the interrupted gauntlet. Bring its occupants back to replay the pending gate.
            if (!awayInGauntlet && InGauntlet(player, now)) FadeTo(player, Home(player), false);
        }
        return Task.CompletedTask;
    }

    protected override void OnUnbound(Player player)
    {
        lines.RemoveAll(l => l.Only == player);
        fallen.Remove(player);
        beamExposure.Remove(player);
        cloneBeamExposure.Remove(player);
        fragmentBeamExposure.Remove(player);
        lock (fading) fading.Remove(player);
    }

    // Reaching him (his wake zone): the intro line, then the fight once it ends. He takes no damage meanwhile.
    protected override async Task<bool> HoldIntro(Player player, double now)
    {
        if (realm)
            lock (players)
                if (!players.Any(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && InWakeZone(Stage(p), p.Walk.Position(now))))
                    return true;
        if (introDone) return false;
        if (!realm) { introDone = true; return false; }
        if (introUntil == 0)
        {
            introUntil = now + IntroSeconds;
            Immune(player, true);
            Console.WriteLine($"[gateway] {Name} 0x{id:x} intro: line {IntroLine}, fight held {IntroSeconds:0.00} s (immune)");
            Queue(now, IntroLine, ShaperNpc);
            await SpeakDue(now);
            return true;
        }
        if (now < introUntil) return true;
        introDone = true;
        Immune(player, false);
        nextMelee = now + 0.5; // the beam opens the fight (live video 0:45)
        nextPortal = now + PortalFirst;
        nextVortex = now + 5;
        Console.WriteLine($"[gateway] {Name} 0x{id:x} intro over: fight starts");
        return false;
    }

    async Task StartBulletHell(Player player, double now)
    {
        await Effect(player, Stage(player), AtlasBosses.BulletHellCastArt, 2.4, 1.8f);
        if (HasZanaArena(player) && !zanaRecovering) await SetZanaBubble(player, true, now);
        else if (zanaRecovering)
            Console.WriteLine($"[gateway] {Name} 0x{id:x} bullet hell: Zana recovering ({zanaHealth:0}), no bubble");
        waveAt = now + 1;
        busyUntil = now + 1;
    }

    // banishStep 1: the cry, then the stand-in; 2: until it dies (or the fallback time); 3: back, return lines, then the
    // bullet hell once the second return line has ended, which closes the gate.
    async Task Banish(Player player, double now)
    {
        switch (banishStep)
        {
            case 1 when now >= banishAt:
                banishStep = 2;
                banishAt = now + StandinFallbackSeconds;
                standinId = 0;
                string variety = StandinVarieties[banishNo];
                FindGauntlets(player);
                (int X, int Y) at;
                if (gauntletStart is { Length: 2 } starts && gauntletEnd is { Length: 2 } ends)
                {
                    await SendAway(player, starts[banishNo], now);
                    at = player.Layout.Near(ends[banishNo]);
                }
                else
                {
                    var near = (InArena(now).FirstOrDefault() ?? player).Walk.Position(now);
                    at = player.Layout.Near((near.X + 14, near.Y));
                }
                standinAt = at;
                if (Monsters.Find(variety) is { Supported: true } v && v.Id == variety)
                    standinId = await SpawnMonster(player, v, boss.Level, MonsterRarity.Unique, at.X, at.Y,
                        friendly: false, placement: MonsterPlacement.Established, ownedCurrent: () => Running,
                        owned: (_, m) => { m.NoRewards = true; });
                Console.WriteLine(standinId != 0
                    ? $"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: stand-in {variety} 0x{standinId:x}, back when it dies"
                    : $"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: {variety} not supported, back in {StandinFallbackSeconds} s");
                return;
            case 2 or 4:
                if (!await AwayStep(player, now)) return;
                banishStep = 3;
                standinId = 0;
                await Effect(player, Stage(player), AtlasBosses.ShaperTeleportArt, 1.2);
                // A fast kill of the stand-in lands while Zana is still talking: the return lines start once she ends.
                double start = Math.Max(now, voiceUntil + 0.2);
                if (banishNo == 0) { Queue(start, 1338, ShaperNpc); Queue(start + 3.85, 669, ZanaNpc); Queue(start + 7.05, 1339, ShaperNpc); }
                else { Queue(start, 670, ZanaNpc); Queue(start + 4.2, 1341, ShaperNpc); }
                // The bullet hell follows the second return line's end (669 at 3.85 + 3.00 s, 1341 at 4.20 + 6.34 s),
                // which is where the live video has it (7 s and 10 s after each return).
                banishAt = start + (banishNo == 0 ? 3.85 + 3.00 : 4.20 + 6.34);
                Console.WriteLine($"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: back, bullet hell in {banishAt - now:0} s");
                await SpeakDue(now);
                return;
            case 3 when now >= banishAt:
                banishStep = 0;
                await StartBulletHell(player, now);
                return;
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            waves = 0; bubbleEndAt = 0;
            beamUntil = 0;
            boss.ActionGeneration++;
            ExecutorFor(area).CancelOwned(boss);
            await Teleport(player, Stage(player), now);
            await Shield(player, true);
            if (realm && Phases is { NextPercent: 50 or 25 } gate)
            {
                banishNo = gate.NextPercent == 50 ? 0 : 1;
                SwingWith(player, Attack(player, BanishPlayerEffect) with { NoContact = true }, BanishPlayerEffect);
                foreach (var peer in InArena(now)) await Effect(player, peer.Walk.Position(now), BanishArt, 2);
                if (zanaId != 0 && player.Area.Monsters.TryGetValue(zanaId, out var banished))
                    await Effect(player, banished.Walk.Position(now), BanishArt, 2);
                ExpireHostileGrounds(player, id);
                await RemoveClones(player);
                Console.WriteLine($"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: skill {BanishPlayerEffect}, vortices cleared, {anomalies.Count} anomalies stay");
                banishStep = 1;
                banishAt = now + 2;
                ushort cry = BanishLines[Random.Shared.Next(BanishLines.Length)];
                Queue(now, cry, ShaperNpc);
                Queue(now + 2.5, banishNo == 0 ? (ushort)673 : (ushort)674, ZanaNpc);
                Console.WriteLine($"[gateway] {Name} 0x{id:x} banish {banishNo + 1} at {gate.NextPercent}%: line {cry}");
                await SpeakDue(now);
                return;
            }
            await StartBulletHell(player, now);
            return;
        }
        if (banishStep != 0) { if (!awayInGauntlet) await Banish(player, now); return; }
        if (now < waveAt) return;
        if (waves == BulletHellWaves)
        {
            if (bubbleEndAt == 0) { bubbleEndAt = now + BubbleLinger; return; }
            if (now < bubbleEndAt) return;
            bubbleEndAt = 0;
            intermission = false;
            if (zanaBubbleActive) await SetZanaBubble(player, false, now);
            await Shield(player, false);
            EndIntermission();
            nextVolley = now + 2;
            busyUntil = now + 1;
            return;
        }
        waves++;
        var c = Stage(player);
        double hopAngle = Random.Shared.NextDouble() * Math.Tau;
        int hopRange = BulletHellHopMin + Random.Shared.Next(BulletHellHopMax - BulletHellHopMin + 1);
        var hop = player.Layout.Near((c.X + (int)Math.Round(Math.Cos(hopAngle) * hopRange),
            c.Y + 12 + (int)Math.Round(Math.Sin(hopAngle) * hopRange)));
        await Effect(player, boss.Walk.Position(now), AtlasBosses.ShaperTeleportArt, 1.2);
        await Teleport(player, hop, now);
        await MoveShield(player, hop);
        await Effect(player, hop, AtlasBosses.ShaperTeleportArt, 1.2);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} bullet hell ring {waves}/{BulletHellWaves} from {hop} ({hopRange} cells off the bubble)");
        int effect = realm && boss.Level >= 85
            ? UberBulletHellFirst + Math.Min(2, Phases?.Completed ?? 0) : BulletHellEffect;
        player = InArena(now).FirstOrDefault() ?? player;
        var ring = Attack(player, effect) with { Seconds = 1.6, Effect = effect };
        SwingWith(player, ring, effect);
        waveAt = now + 0.9;
        busyUntil = now + 0.8;
    }

    // Each projectile session tests its own player. All sessions use the cast's aim and only one draws the ring.
    internal static void ReleaseRing(Player target, uint actor, SpawnedMonster source, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, (int X, int Y) aim, ushort sequence)
    {
        var from = source.Walk.Position(AreaTime(target));
        LaunchMonsterProjectile(target, actor, source, attack, shot, action, aim, sequence: sequence);
        foreach (var peer in target.Instance.PlayersExcept(target.Id))
        {
            if (!ReferenceEquals(peer.Instance, target.Instance) || peer.PlayerLife == 0 ||
                !InWakeZone(from, peer.Walk.Position(AreaTime(peer)))) continue;
            LaunchMonsterProjectile(peer, actor, source, attack, shot, action, aim, sequence: sequence, hideVisual: true);
        }
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0; bubbleEndAt = 0;
        banishStep = 0;
        standinId = 0;
        awayInGauntlet = false;
        if (returnPortalFx != 0) { await RemoveEffect(returnPortalFx); returnPortalFx = 0; }
        if (zanaBubbleActive) await SetZanaBubble(player, false, AreaTime(player));
    }

    protected override async Task OnCleanup(Player player)
    {
        await RetireFragment(player);
        await CampaignBossHelpers.RetireMonsters(player, TemporaryMonsters());
        anomalies.Clear();
        clones.Clear();
        gauntletPacks.Clear();
        portalMinions.Clear();
        standinId = 0;
        if (portalFx != 0) { await RemoveEffect(portalFx); portalFx = 0; }
        portalUntil = 0;
        ExpireHostileGrounds(player, id);
        if (zanaBubbleActive) await SetZanaBubble(player, false, AreaTime(player));
        if (zanaId != 0 && HasZanaArena(player)) // "I'm so sorry father...", from her own object
            foreach (var peer in Present()) await Send(peer, InstanceNpcs.TextAudio(zanaId, ZanaNpc, 671), $"{Name} NPCTextAudio 671");
    }

    uint[] TemporaryMonsters() => [.. anomalies.Select(a => a.Id), .. clones.Select(c => c.Id),
        .. portalMinions, .. gauntletPacks, .. fragmentId == 0 ? Array.Empty<uint>() : new[] { fragmentId },
        .. standinId == 0 ? Array.Empty<uint>() : new[] { standinId }];

    protected override void OnStop()
    {
        lock (fading) fading.Clear();
        uint[] ids = ownsZana && realm && !boss.Dead && boss.Life > 0 ? [.. TemporaryMonsters(), zanaId] : TemporaryMonsters();
        if (awayInGauntlet && !boss.Dead && boss.Life > 0) boss.Life = lifeAtBanish;
        if (realm && !boss.Dead && boss.Life > 0)
        {
            var grounds = HostileGroundsIn(area).Where(g => g.Owner == id && g.Drawn).Select(g => g.Id);
            ArenaHazards.RetireObjects(area, [.. grounds]);
        }
        if (ids.Length == 0) return;
        void Retire(GameArea a) => CampaignBossHelpers.RetireMonsters(a, world, ids);
        if (area.Driven && !area.Owned) area.Defer(Retire);
        else Retire(area);
    }

    /// <summary>A Volatile Anomaly rises beside him, toward the player.</summary>
    async Task SpawnAnomaly(Player player, (int X, int Y) playerAt, double now)
    {
        anomalies.RemoveAll(a => a.Monster.Dead || !player.Area.Monsters.ContainsKey(a.Id));
        if (anomalies.Count >= MaxAnomalies) return;
        if (Monsters.Find(AnomalyVariety) is not { Supported: true } variety || variety.Id != AnomalyVariety)
        {
            if (!anomalyMissingLogged) Console.WriteLine($"[gateway] {Name} 0x{id:x} volatile anomaly: {AnomalyVariety} cannot be created");
            anomalyMissingLogged = true;
            return;
        }
        var from = boss.Walk.Position(now);
        double facing = Math.Atan2(playerAt.Y - from.Y, playerAt.X - from.X);
        var at = player.Layout.Near((from.X + (int)Math.Round(Math.Cos(facing) * 6), from.Y + (int)Math.Round(Math.Sin(facing) * 6)));
        await Effect(player, at, AnomalySpawnArt, 1.5);
        SpawnedMonster? spawned = null;
        // As Dread's volatile orbs: hostile and scripted (a friendly monster takes no orders), the server's own no-damage.
        uint ball = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, friendly: false,
            scripted: true, ownedCurrent: () => Running, extraStats: [(Stat.BaseCannotBeDamaged, 1)],
            owned: (_, m) => { m.NoRewards = true; m.DamageImmune = true; m.NonBlocking = true; spawned = m; });
        if (ball == 0 || spawned is null) return;
        anomalies.Add((ball, spawned));
        nextAnomalySteer = now;
        Console.WriteLine($"[gateway] {Name} 0x{id:x} volatile anomaly 0x{ball:x} at {at} ({anomalies.Count} up, phase {(Phases?.Completed ?? 0)}, next in {VortexEvery():0} s)");
    }

    /// <summary>The balls drift at the nearest player; one that touches them becomes a vortex. They wait out a banish.</summary>
    async Task SteerAnomalies(Player player, double now)
    {
        if (anomalies.Count == 0 || banishStep != 0) return;
        bool steer = now >= nextAnomalySteer;
        if (steer) nextAnomalySteer = now + AnomalySteerEvery;
        var targets = InArena(now);
        if (targets.Length == 0) return;
        foreach (var ball in anomalies.ToArray())
        {
            if (ball.Monster.Dead || !player.Area.Monsters.TryGetValue(ball.Id, out var present) || !ReferenceEquals(present, ball.Monster))
            {
                anomalies.Remove(ball);
                continue;
            }
            var at = ball.Monster.Walk.Position(now);
            var target = targets.MinBy(p => Distance(at, p.Walk.Position(now)));
            if (target is null) continue;
            var to = target.Walk.Position(now);
            if (Distance(at, to) <= AnomalyTouch)
            {
                await DetonateAnomaly(player, ball, at);
                continue;
            }
            if (!steer) continue;
            await Chase(player, ball.Id, ball.Monster, to);
        }
    }

    static Task Chase(Player player, uint actor, SpawnedMonster m, (int X, int Y) to) =>
        SendMonsterAction(player, actor, m, ++m.ActionGeneration, () =>
        {
            double t = AreaTime(player);
            var here = m.Walk.Position(t);
            if (player.Connection.LockstepClient && !LockstepTakesMove(here, to)) return null;
            m.Walk.Order(to.X, to.Y, t);
            ushort sequence = player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence();
            return InstanceProtocol.ActionStarted(actor, here.X, here.Y, to.X, to.Y, MoveSkill, sequence,
                player.MonsterOrderFlags);
        });

    async Task DetonateAnomaly(Player player, (uint Id, SpawnedMonster Monster) ball, (int X, int Y) at)
    {
        anomalies.Remove(ball);
        await CampaignBossHelpers.RetireMonsters(player, [ball.Id]);
        if (boss.Dead) return;
        var perSecond = AtlasBosses.DamageOverTime(player, VortexGroundEffect, boss.Level);
        int perMinute = (int)Math.Round(perSecond[DamageType.Cold].Max * 60);
        if (GroundKindOf("Maelstorm", VortexArtVariation) is not { } ground)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} vortex: no Maelstorm ground kind");
            return;
        }
        await PlaceHostileGround(player, id, ground,
            new Dictionary<uint, int> { [Stat.BaseColdDamageTakenPerMinute] = perMinute }, at, VortexRadius, VortexSeconds);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} vortex at {at}: {perMinute / 60} cold/s, radius {VortexRadius}, {VortexSeconds} s ({ground.Art})");
    }

    /// <summary>The Monster Portal: a blink to the arena's side away from the player, the portal between him and the
    /// middle, immune until it closes.</summary>
    async Task OpenMonsterPortal(Player player, (int X, int Y) playerAt, double now)
    {
        var centre = Stage(player);
        double angle = Math.Atan2(centre.Y - playerAt.Y, centre.X - playerAt.X);
        var side = player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * 30), centre.Y + (int)Math.Round(Math.Sin(angle) * 30)));
        portalUntil = now + PortalSeconds;
        Immune(player, true);
        await Effect(player, boss.Walk.Position(now), AtlasBosses.ShaperTeleportArt, 1.2);
        await Teleport(player, side, now);
        await Effect(player, side, AtlasBosses.ShaperTeleportArt, 1.2);
        var portalCast = Attack(player, PortalEffect) with { NoContact = true };
        SwingWith(player, portalCast, PortalEffect);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} portal cast clip {portalCast.Seconds:0.00} s");
        double toMiddle = Math.Atan2(centre.Y - side.Y, centre.X - side.X) + 0.6;
        portalAt = player.Layout.Near((side.X + (int)Math.Round(Math.Cos(toMiddle) * PortalOffset),
            side.Y + (int)Math.Round(Math.Sin(toMiddle) * PortalOffset)));
        portalFx = await Effect(player, portalAt, PortalArt, PortalSeconds + 0.5, PortalScale);
        portalNextSpawn = now + 2;
        portalSpawned = 0;
        busyUntil = portalUntil + 0.5;
        portalQuietSince = 0;
        Console.WriteLine($"[gateway] {Name} 0x{id:x} monster portal at {portalAt}, Shaper at {side} immune {PortalSeconds} s, Zana {zanaHealth:0}");
    }

    async Task PortalTicks(Player player, double now)
    {
        if (portalUntil == 0) return;
        if (portalSpawned >= PortalMaxMonsters && !boss.Dead)
        {
            bool anyLeft = portalMinions.Any(m => player.Area.Monsters.TryGetValue(m, out var pm) && !pm.Dead && pm.Life > 0);
            if (anyLeft) portalQuietSince = 0;
            else if (portalQuietSince == 0) portalQuietSince = now;
            else if (now - portalQuietSince >= PortalQuietSeconds && now < portalUntil)
            {
                Console.WriteLine($"[gateway] {Name} 0x{id:x} monster portal: Zana held for {PortalQuietSeconds:0} s, closing early");
                portalUntil = now;
                busyUntil = now + 0.5;
            }
        }
        if (now >= portalUntil || boss.Dead)
        {
            portalUntil = 0;
            Immune(player, false);
            await CampaignBossHelpers.RetireMonsters(player, portalMinions);
            portalMinions.Clear();
            if (portalFx != 0) { await RemoveEffect(portalFx); portalFx = 0; }
            await Effect(player, portalAt, PortalCloseArt, 2);
            nextBeam = Math.Min(nextBeam, now + 1);
            Console.WriteLine($"[gateway] {Name} 0x{id:x} monster portal closed: {portalSpawned} monsters, Zana {zanaHealth:0}{(zanaRecovering ? " (recovering)" : "")}");
            return;
        }
        if (now < portalNextSpawn || portalSpawned >= PortalMaxMonsters || InArena(now).Length == 0) return;
        portalNextSpawn = now + PortalSpawnEvery;
        var pool = new List<MonsterCatalog.Variety>();
        foreach (var name in ShapedMinions)
            if (Monsters.Find(name) is { Supported: true } v && v.Id == name) pool.Add(v);
        if (pool.Count == 0)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} monster portal: no shaped monster can be created");
            portalNextSpawn = portalUntil;
            return;
        }
        var pick = pool[Random.Shared.Next(pool.Count)];
        var at = player.Layout.Near((portalAt.X + Random.Shared.Next(-2, 3), portalAt.Y + Random.Shared.Next(-2, 3)));
        uint minion = await SpawnMonster(player, pick, boss.Level, MonsterRarity.Normal, at.X, at.Y, friendly: false,
            scripted: true, ownedCurrent: () => Running, owned: (_, m) => { m.NoRewards = true; });
        if (minion == 0) return;
        portalMinions.Add(minion);
        portalSpawned++;
        if (area.Monsters.TryGetValue(zanaId, out var zana) && area.Monsters.TryGetValue(minion, out var add))
            await Chase(player, minion, add, zana.Walk.Position(now));
        Console.WriteLine($"[gateway] {Name} 0x{id:x} monster portal: {pick.Id} 0x{minion:x} ({portalSpawned})");
    }

    /// <summary>Zana's health: shaped monsters near her drain it; at none she retreats and recovers, without a bubble.</summary>
    void ZanaHealthTick(Player player, double now)
    {
        double dt = zanaTickAt == 0 ? 0 : Math.Min(1, now - zanaTickAt);
        zanaTickAt = now;
        if (dt <= 0 || zanaId == 0 || !player.Area.Monsters.TryGetValue(zanaId, out var zana)) return;
        portalMinions.RemoveAll(m => !player.Area.Monsters.TryGetValue(m, out var alive) || alive.Dead);
        if (zanaRecovering)
        {
            zanaHealth = Math.Min(100, zanaHealth + ZanaRecoverPerSecond * dt);
            if (zanaHealth < 100) return;
            zanaRecovering = false;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Zana recovered: bubble back");
            return;
        }
        if (portalMinions.Count == 0) return;
        var at = zana.Walk.Position(now);
        int near = portalMinions.Count(m => player.Area.Monsters.TryGetValue(m, out var mm) && Distance(mm.Walk.Position(now), at) <= ZanaReach);
        if (near == 0) return;
        zanaHealth -= near * ZanaDrainPerSecond * dt;
        if (zanaHealth > 0) return;
        zanaHealth = 0;
        zanaRecovering = true;
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Zana down: retreats, no bubble until she recovers ({100 / ZanaRecoverPerSecond:0} s)");
    }

    /// <summary>Phase 3: a copy that casts what he casts, from across the player (beam, projectiles) or beside them
    /// (melee), then goes.</summary>
    async Task Clone(Player player, (int X, int Y) playerAt, string varietyId, int effect, double now)
    {
        if (!realm || Phases is not { NextPercent: 0 } || now < nextClone) return;
        nextClone = now + CloneEvery;
        if (Monsters.Find(varietyId) is not { Supported: true } variety || variety.Id != varietyId)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} clone: {varietyId} cannot be created");
            return;
        }
        var pos = boss.Walk.Position(now);
        (int X, int Y) at;
        if (effect == AtlasBosses.ShaperMeleeEffect) at = Landing(player, playerAt);
        else
        {
            double reach = Math.Clamp(Distance(pos, playerAt), 15, 35);
            double angle = Math.Atan2(playerAt.Y - pos.Y, playerAt.X - pos.X);
            at = player.Layout.Near((playerAt.X + (int)Math.Round(Math.Cos(angle) * reach), playerAt.Y + (int)Math.Round(Math.Sin(angle) * reach)));
        }
        SpawnedMonster? copy = null;
        uint cloneId = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, friendly: false,
            scripted: true, ownedCurrent: () => Running, extraStats: [(Stat.BaseCannotBeDamaged, 1)],
            owned: (_, m) => { m.NoRewards = true; m.DamageImmune = true; m.NonBlocking = true; copy = m; });
        if (cloneId == 0 || copy is null) return;
        var skill = copy.SkillIds.FirstOrDefault(skill => skill.Effect == effect);
        if (skill.Id == 0)
        {
            await CampaignBossHelpers.RetireMonsters(player, [cloneId]);
            return;
        }
        var attack = AtlasBosses.Attack(player, variety, boss.Level, effect, copy.Attack) with
        {
            SkillId = skill.Id,
            Effect = effect,
        };
        double lasts = attack.Seconds + 1;
        if (effect == CloneBeamEffect)
        {
            attack = attack with { NoContact = true };
            cloneBeamDamage = AtlasBosses.DamageOverTime(player, effect, boss.Level);
            cloneBeamStart = at;
            cloneBeamEnd = playerAt;
            cloneBeamExposure.Clear();
            cloneBeamUntil = now + 3;
            cloneBeamNextTick = now + 1.2;
            lasts = 3.6;
            await Effect(player, playerAt, AtlasBosses.CelestialBeamArt, 3.6, 1.6f);
        }
        int action = ++copy.ActionGeneration;
        _ = ExecutorFor(player.Area).Start(copy, action, () => MonsterSwingCore(player, cloneId, copy, action, attack));
        clones.Add((cloneId, now + lasts));
        Console.WriteLine($"[gateway] {Name} 0x{id:x} clone 0x{cloneId:x} ({varietyId[(varietyId.LastIndexOf('/') + 1)..]}) skill {effect} at {at}, gone in {lasts:0.0} s");
    }

    async Task CloneTicks(Player player, double now)
    {
        if (clones.Count == 0) return;
        foreach (var clone in clones.Where(c => now >= c.Gone).ToArray())
        {
            clones.Remove(clone);
            await CampaignBossHelpers.RetireMonsters(player, [clone.Id]);
        }
        if (cloneBeamDamage.IsZero || now >= cloneBeamUntil || now < cloneBeamNextTick) return;
        cloneBeamNextTick = now + 0.5;
        foreach (var peer in Watchers())
        {
            if (!cloneBeamExposure.TryGetValue(peer, out var exposure)) cloneBeamExposure[peer] = exposure = new();
            await DamageOverTime(peer, exposure, cloneBeamDamage, now,
                at => LineDistance(at, cloneBeamStart, cloneBeamEnd) <= 7);
        }
    }

    async Task RemoveClones(Player player)
    {
        await CampaignBossHelpers.RetireMonsters(player, clones.Select(c => c.Id));
        clones.Clear();
        cloneBeamUntil = 0;
    }

    /// <summary>The two gauntlets' arrival telepads and boss rooms, first banish first (north, telepad10).</summary>
    void FindGauntlets(Player player)
    {
        if (gauntletsFound) return;
        gauntletsFound = true;
        if (player.Layout.Level is not { } level) return;
        var rooms = level.Records.SelectMany(r => r.Rooms)
            .Where(r => r.Room.Path.Contains("/MapAtlasShaper/Gauntlets/", StringComparison.Ordinal)).ToArray();
        var begins = rooms.Where(r => r.Room.Path.EndsWith("/gauntlet_begin.arm", StringComparison.Ordinal))
            .OrderByDescending(r => r.Y).ToArray();
        var ends = rooms.Where(r => r.Room.Path.EndsWith("/gauntlet_end.arm", StringComparison.Ordinal)).ToArray();
        if (begins.Length != 2 || ends.Length != 2)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} gauntlets not found: {begins.Length} begin, {ends.Length} end rooms ({rooms.Length} gauntlet rooms)");
            return;
        }
        var starts = new (int X, int Y)[2];
        var bosses = new (int X, int Y)[2];
        for (int i = 0; i < 2; i++)
        {
            var b = begins[i];
            starts[i] = (b.X * 23 + b.Width * 23 / 2, b.Y * 23 + b.Height * 23 / 2);
            if (b.Room.Points.FirstOrDefault(p => p.Name == "telepad") is { } pad)
            {
                var (x, y) = Orientation.Map(b.Orientation, (int)pad.X, (int)pad.Y, b.Room.Width * 23, b.Room.Height * 23);
                starts[i] = (b.X * 23 + x, b.Y * 23 + y);
            }
            var e = ends.MinBy(r => Math.Abs(r.Y - b.Y))!;
            bosses[i] = (e.X * 23 + e.Width * 23 / 2, e.Y * 23 + e.Height * 23 / 2);
            if (e.Room.Points.FirstOrDefault(p => p.Name == "Metadata/QuestObjects/Shaper/ShaperGauntletBossMarker") is { } marker)
            {
                var (x, y) = Orientation.Map(e.Orientation, (int)marker.X, (int)marker.Y, e.Room.Width * 23, e.Room.Height * 23);
                bosses[i] = (e.X * 23 + x, e.Y * 23 + y);
            }
            Console.WriteLine($"[gateway] {Name} 0x{id:x} gauntlet {i + 1}: {b.Room.Path[(b.Room.Path.IndexOf("Gauntlets/") + 10)..]} arrival {starts[i]}, boss room {bosses[i]}");
        }
        gauntletStart = starts;
        gauntletEnd = bosses;
    }

    bool InGauntlet(Player peer, double now) => gauntletStart is { } starts &&
        starts.Any(start => Math.Abs(start.Y - peer.Walk.Position(now).Y) <= WakeZoneTileRadius * TileSize);

    (int X, int Y) Home(Player player)
    {
        var stage = Stage(player);
        return player.Layout.Near((stage.X, stage.Y + 25));
    }

    void FadeTo(Player peer, (int X, int Y) to, bool away)
    {
        object token = new();
        lock (fading) if (!fading.TryAdd(peer, token)) return;
        bool Current()
        {
            lock (fading) return fading.GetValueOrDefault(peer) == token && Running && peer.PlayerLife > 0
                && peer.Area == area && away == awayInGauntlet;
        }
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                if (Current()) await FadeTeleportPlayer(peer, to, away ? "the Shaper's banish" : "the Shaper's portal", Current);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            finally { lock (fading) if (fading.GetValueOrDefault(peer) == token) fading.Remove(peer); }
        });
    }

    async Task MoveZana(Player player, (int X, int Y) to, double now)
    {
        if (zanaId == 0 || !player.Area.Monsters.TryGetValue(zanaId, out var zana)) return;
        zana.Walk.Teleport(to.X, to.Y, now);
        await Blink(zanaId, to);
    }

    async Task SendAway(Player player, (int X, int Y) to, double now)
    {
        awayInGauntlet = true;
        lifeAtBanish = boss.Life;
        healAt = now;
        healCap = Math.Min(boss.MaxLife, boss.Life + boss.MaxLife * AwayHealCapPct / 100.0);
        var at = player.Layout.Near(to);
        foreach (var peer in InArena(now)) FadeTo(peer, at, true);
        if (gauntletEnd is { Length: 2 } ends) await FillGauntlet(player, at, player.Layout.Near(ends[banishNo]));
        await MoveZana(player, player.Layout.Near((at.X + 4, at.Y + 4)), now);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: sent to gauntlet {banishNo + 1} at {at}, life {boss.Life}/{boss.MaxLife}");
    }

    void HealWhileAway(double now)
    {
        double dt = Math.Min(1, now - healAt);
        healAt = now;
        if (dt <= 0 || boss.Dead || boss.Life >= healCap) return;
        boss.Life = (uint)Math.Min(healCap, boss.Life + boss.MaxLife * AwayHealPctPerSecond / 100.0 * dt);
    }

    /// <summary>Banish steps 2 (the boss is alive) and 4 (its portal is open): true once everyone is back.</summary>
    async Task<bool> AwayStep(Player player, double now)
    {
        if (awayInGauntlet) HealWhileAway(now);
        if (banishStep == 2)
        {
            if (standinId != 0 && area.Monsters.TryGetValue(standinId, out var standin))
            {
                standinAt = standin.Walk.Position(now);
                if (CampaignBossHelpers.Alive(standin)) return false;
            }
            else if (standinId == 0 && now < banishAt) return false;
            if (!awayInGauntlet) return true;
            returnPortalAt = player.Layout.Near(standinAt);
            returnPortalFx = await Effect(player, returnPortalAt, ReturnPortalArt, double.PositiveInfinity);
            banishStep = 4;
            banishAt = now + ReturnPortalWait;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: gauntlet boss down, portal back at {returnPortalAt}");
            return false;
        }
        var away = Watchers().Where(p => InGauntlet(p, now)).ToArray();
        bool through = away.Length == 0 || away.Any(p => Distance(p.Walk.Position(now), returnPortalAt) <= 5);
        if (!through && now < banishAt) return false;
        if (returnPortalFx != 0) { await RemoveEffect(returnPortalFx); returnPortalFx = 0; }
        var home = Home(player);
        awayInGauntlet = false;
        foreach (var peer in away) FadeTo(peer, home, false);
        await MoveZana(player, player.Layout.Near((home.X + 4, home.Y)), now);
        CampaignBossHelpers.RetireMonsters(area, world, gauntletPacks);
        gauntletPacks.Clear();
        Console.WriteLine($"[gateway] {Name} 0x{id:x} banish {banishNo + 1}: back through the portal{(through ? "" : " (timed out)")}, healed {lifeAtBanish} -> {boss.Life} of {boss.MaxLife}");
        return true;
    }

    // Live gauntlets are full of monsters (video 3:04-3:28). Chosen: 8 packs of 5 evenly from 15% to 90% of the way,
    // one magic each, every third pack led by a rare; the area's own scattered-pack varieties, else the Shaped minions.
    const int GauntletPacks = 8, GauntletPackSize = 5;

    async Task FillGauntlet(Player player, (int X, int Y) from, (int X, int Y) to)
    {
        var pool = Packs.For(player.Layout.Id)?.Scattered.SelectMany(p => p.Pack.Entries)
            .Select(e => Monsters.Find(e.Variety.ToString())).OfType<MonsterCatalog.Variety>()
            .Where(v => v.Supported).DistinctBy(v => v.Id).ToList() ?? [];
        if (pool.Count == 0)
            foreach (var name in ShapedMinions)
                if (Monsters.Find(name) is { Supported: true } v && v.Id == name) pool.Add(v);
        if (pool.Count == 0) return;
        int made = 0;
        for (int pack = 0; pack < GauntletPacks; pack++)
        {
            double f = 0.15 + 0.75 * pack / (GauntletPacks - 1);
            var centre = player.Layout.Near(((int)Math.Round(from.X + (to.X - from.X) * f), (int)Math.Round(from.Y + (to.Y - from.Y) * f)));
            var kind = pool[Random.Shared.Next(pool.Count)];
            for (int i = 0; i < GauntletPackSize; i++)
            {
                var at = player.Layout.Near((centre.X + Random.Shared.Next(-4, 5), centre.Y + Random.Shared.Next(-4, 5)));
                var rarity = i == 0 && pack % 3 == 2 ? MonsterRarity.Rare : i == 1 ? MonsterRarity.Magic : MonsterRarity.Normal;
                uint spawn = await SpawnMonster(player, kind, boss.Level, rarity, at.X, at.Y, friendly: false,
                    log: false, bulk: true, ownedCurrent: () => Running, owned: (mid, _) => gauntletPacks.Add(mid));
                if (spawn != 0) made++;
            }
        }
        Console.WriteLine($"[gateway] {Name} 0x{id:x} gauntlet {banishNo + 1}: {made} monsters in {GauntletPacks} packs from a pool of {pool.Count} ({string.Join(", ", pool.Take(4).Select(v => v.Id[(v.Id.LastIndexOf('/') + 1)..]))})");
    }
}
