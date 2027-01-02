using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// The Infinite Hunger (<c>DoomBoss_</c> in <c>MapWorldsPrimordialBoss1</c>): melee, corrosive vomit channel/mortars,
/// drill charge, slam, and the Drowning Mire submerge phase where players navigate mire pools to reach the escape
/// vortex before corrosive drowning stacks overwhelm them.
/// </summary>
internal sealed class InfiniteHungerFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/doompersonified/ao/";
    const string SlamArt = Art + "doom_slam.ao";
    const string VomitImpactArt = Art + "vomit_impact.ao";
    const string DrillLineArt = Art + "drill_line.ao";
    const string SubmergeArt = Art + "submerge_ground.ao";
    const string EmergeArt = Art + "submerge_emerge.ao";
    const string TarArt = Art + "tar_grd.ao";
    const string BubblesArt = Art + "bubbles_bursting.ao";
    internal const string EscapePortalArt = "Metadata/Effects/Spells/portal/portal2.ao";
    internal const string ShieldPhaseArt = Art + "submerge_ground_travel.ao";
    internal const string ShieldPhaseOffArt = EmergeArt;

    protected override string Name => "[InfiniteHunger]";
    protected override ushort ImmunityRow => AtlasBosses.ElderImmunityRow;
    protected override string ShieldArt => ShieldPhaseArt;
    protected override string ShieldOffArt => ShieldPhaseOffArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextSlam, nextVomit, nextDrill, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    readonly List<((int X, int Y) Where, double Radius, double Until)> mirePools = [];
    double nextPoolTick;

    // Drowning Mire submerge phase.
    bool submerged;
    double mireEnds, nextDrownStack;
    (int X, int Y) escapeAt;
    uint escapeFx;
    (int X, int Y)? returnAt;
    readonly HashSet<Player> inMire = [];
    const string MirePortal = "Metadata/Terrain/EndGame/MapAtlasPrimordial/PrimordialBoss1/Objects/SideArenaPortal";

    // Called by AtlasBossFight.Unbind under lock (players).
    protected override void OnUnbound(Player player) => inMire.Remove(player);

    // The generated side room has a one-way exit. Put the party on connected ground away from that exit.
    bool FindMire(Player player, out (int X, int Y) landing)
    {
        landing = default;
        returnAt = null;
        var layout = player.Layout;
        var portal = layout.AreaTransitions.Select(t => t.Transition)
            .FirstOrDefault(t => t.Type == MirePortal && t.TeleportTo.HasValue);
        if (portal?.TeleportTo is not { } home) return false;
        var exit = (X: portal.GridX, Y: portal.GridY);
        var goal = layout.Validated(exit);
        var back = layout.Validated(home);
        bool Open(int x, int y) => layout.WalkableFor(x, y, 0) && !player.Barrier.Contains((x, y));
        for (int i = 0; i < 8; i++)
        {
            double angle = Math.Tau * i / 8;
            var start = layout.Validated((exit.X + (int)(Math.Cos(angle) * 34), exit.Y + (int)(Math.Sin(angle) * 34)));
            if (Distance(start, exit) is < 24 or > 54 || Distance(start, exit) >= Distance(start, back)
                || !Open(start.X, start.Y)) continue;
            var path = ClientPathfinder.FindPath(start, goal, Open, layout.GridW, layout.GridH, maxRange: 5,
                limit: ClientPathfinder.SearchLimit.Expansions1000);
            if (path.Count == 0 || Distance(path[^1], exit) > 8) continue;
            landing = start;
            escapeAt = exit;
            returnAt = back;
            return true;
        }
        return false;
    }

    static async Task CrossMire(Player peer, (int X, int Y) at)
    {
        if (peer.Closed || peer.LeavingArea) return;
        BumpPlayerAction(peer);
        using (ProjectileMutation(peer))
            peer.Walk.Teleport(at.X, at.Y, ProjectileWorldTime(peer));
        try
        {
            await SendWorldRecord(peer, peer.Id,
                InstanceProtocol.Teleport(peer.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                $"[InfiniteHunger] Drowning Mire transfer to {at}");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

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

        // The boss goes to sleep while everyone is in the side room. Its regular action loop cannot advance the timer.
        if (submerged && player.AiEnabled) await TickMire(player, now);
        mirePools.RemoveAll(p => p.Until <= now);
        if (mirePools.Count > 0 && now >= nextPoolTick)
        {
            nextPoolTick = now + 0.6;
            var baseAttack = Attack(player, AtlasBosses.HungerGooEruptionEffect);
            var tickAttack = baseAttack with { Damage = baseAttack.Damage.Scale(0.28) };
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                if (mirePools.Any(pool => Distance(pos, pool.Where) <= pool.Radius))
                    await Hit(peer, tickAttack, pos);
            }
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
        if (now >= nextSlam && distance <= 28)
        {
            nextSlam = now + 10;
            var slam = Attack(player, AtlasBosses.HungerSumoSlamEffect);
            slam = slam with { Damage = slam.Damage.Scale(1.4) };
            Swing(player, AtlasBosses.HungerSlamCastEffect);
            await Effect(player, playerAt, SlamArt, 2.2, 1.4f);
            pending.Add((now + 1.3, playerAt, 10, slam, SlamArt));
            return;
        }
        if (now >= nextVomit && distance <= 55)
        {
            nextVomit = now + 13;
            var vomit = Attack(player, AtlasBosses.HungerVomitMortarEffect);
            Swing(player, AtlasBosses.HungerVomitChannelEffect);
            for (int i = 0; i < 4; i++)
            {
                double angle = Math.Tau * i / 4 + AreaRng(player).NextDouble() * 0.5;
                var where = player.Layout.Near((playerAt.X + (int)(Math.Cos(angle) * 8), playerAt.Y + (int)(Math.Sin(angle) * 8)));
                await Effect(player, where, TarArt, 8.0, 1.3f);
                mirePools.Add((where, 7, now + 8.0));
                pending.Add((now + 0.8 + i * 0.25, where, 6, vomit, VomitImpactArt));
            }
            return;
        }
        if (now >= nextDrill && distance is > 16 and < 65)
        {
            nextDrill = now + 15;
            await Effect(player, pos, DrillLineArt, 1.5);
            Swing(player, AtlasBosses.HungerDrillChargeEffect);
            var chargeTo = player.Layout.Near(playerAt);
            await Teleport(player, chargeTo, now);
            var stomp = Attack(player, AtlasBosses.HungerStompEffect);
            pending.Add((now + 0.6, chargeTo, 9, stomp, BubblesArt));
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
        if (submerged) return;
        submerged = true;
        await Shield(player, true);
        await Effect(player, boss.Walk.Position(now), SubmergeArt, 2.5, 1.6f);
        await Teleport(player, Stage(player), now);
        var centre = Stage(player);
        if (FindMire(player, out var landing))
        {
            centre = escapeAt;
            lock (players) inMire.Clear();
            foreach (var peer in Watchers())
            {
                if (peer.Closed || peer.LeavingArea) continue;
                await CrossMire(peer, landing);
                if (!peer.Closed && !peer.LeavingArea) lock (players) inMire.Add(peer);
            }
        }
        else
        {
            lock (players) inMire.Clear();
            // A fight spawned without the authored side room keeps its in-place escape vortex.
            double dir = AreaRng(player).NextDouble() * Math.Tau;
            escapeAt = player.Layout.Near((centre.X + (int)(Math.Cos(dir) * 34), centre.Y + (int)(Math.Sin(dir) * 34)));
            escapeFx = await Effect(player, escapeAt, EscapePortalArt, 16, 1.8f);
        }
        for (int i = 0; i < 6; i++)
        {
            double a = Math.Tau * i / 6;
            var poolAt = player.Layout.Near((centre.X + (int)(Math.Cos(a) * 18), centre.Y + (int)(Math.Sin(a) * 18)));
            await Effect(player, poolAt, TarArt, 14, 1.6f);
            mirePools.Add((poolAt, 9, now + 14));
        }
        mireEnds = now + 14;
        nextDrownStack = now + 1.5;
        busyUntil = now + 1.5;
        await Announce("The Infinite Hunger drags you into the Drowning Mire! Reach the escape vortex!");
    }

    async Task TickMire(Player player, double now)
    {
        // Check if any player reached the escape vortex to return immediately.
        var players = Watchers();
        if (players.Length == 0) return;
        bool InSideRoom(Player peer) => returnAt is { } home
            && Distance(peer.Walk.Position(now), escapeAt) < Distance(peer.Walk.Position(now), home);
        bool WasInMire(Player peer) { lock (this.players) return inMire.Contains(peer); }
        bool escaped = players.Any(p => Distance(p.Walk.Position(now), escapeAt) <= 8
            || returnAt is not null && WasInMire(p) && !InSideRoom(p));
        bool emptySideRoom = returnAt is not null && !players.Any(InSideRoom);
        if (escaped || emptySideRoom || now >= mireEnds)
        {
            submerged = false;
            if (returnAt is { } home)
                foreach (var peer in players)
                    if (InSideRoom(peer))
                        await CrossMire(peer, home);
            returnAt = null;
            lock (this.players) inMire.Clear();
            await RemoveEffect(escapeFx);
            escapeFx = 0;
            await ClearDrowningDebuffs();
            await Shield(player, false);
            await Effect(player, boss.Walk.Position(now), EmergeArt, 2.2, 1.6f);
            EndIntermission();
            nextSlam = now + 3;
            busyUntil = now + 1.5;
            if (escaped) await Announce("You escaped the Drowning Mire!");
            return;
        }

        if (now >= nextDrownStack)
        {
            nextDrownStack = now + 1.5;
            var mireDot = Attack(player, AtlasBosses.HungerGooEruptionEffect);
            var tick = mireDot with { Damage = mireDot.Damage.Scale(0.25) };
            foreach (var peer in players)
            {
                if (returnAt is not null && !InSideRoom(peer)) continue;
                var st = AtlasBosses.EffectsOf(peer);
                st.HungerDrowningStacks = Math.Min(20, st.HungerDrowningStacks + 1);
                // Drowning is the pre-submerge visual. Sending it here crashes 3.29.3d on the first tick.
                // The server applies the slow through PlayerStats and the damage through Hit.
                await RefreshPlayerStats(peer);
                await Hit(peer, tick, peer.Walk.Position(now));
            }
        }
    }

    async Task ClearDrowningDebuffs()
    {
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            if (st.HungerDrowningStacks > 0)
            {
                st.HungerDrowningStacks = 0;
                await RefreshPlayerStats(peer);
            }
        }
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        submerged = false;
        returnAt = null;
        lock (players) inMire.Clear();
        await RemoveEffect(escapeFx);
        escapeFx = 0;
        await ClearDrowningDebuffs();
    }

    protected override Task OnCleanup(Player player)
    {
        submerged = false;
        returnAt = null;
        lock (players) inMire.Clear();
        return ClearDrowningDebuffs();
    }

    protected override void OnStop() { lock (players) inMire.Clear(); }
}

/// <summary>
/// The Black Star (<c>BlackStarBoss</c> in <c>MapWorldsPrimordialBoss2</c>): Solar Flare / Astral Avalanche half-plane
/// stack mechanics, 4 protective arena pillars, fire leap / cold cascade / comet barrage / laser spears, and Divergent &amp;
/// Warped Reflection clones (<c>BlackStarBossCasterClone</c> / <c>BlackStarBossMeleeClone</c>).
/// </summary>
sealed class BlackStarFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/theblackstar/ao/";
    const string PillarArt = Art + "blackstarpillars.ao";
    const string FirePillarArt = Art + "fire_pillar_effect.ao";
    const string IcePillarArt = Art + "ice_pillar_effect.ao";
    const string FireSlamArt = Art + "fire_slam.ao";
    const string ColdCascadeArt = Art + "cold_cascade.ao";
    const string FireBeamArt = Art + "fire_beam.ao";
    const string IceBeamArt = Art + "ice_beam.ao";
    const string IceOrbSlamArt = Art + "ice_orb_slam.ao";

    protected override string Name => "[BlackStar]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => Art + "pillar_shield_fire.ao";
    protected override string ShieldOffArt => Art + "pillar_shield_cold.ao";

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextLeap, nextCascade, nextComet, nextSpears, nextChase, nextZoneTick;
    readonly List<((int X, int Y) At, uint Fx, bool Intact)> pillars = [];
    bool pillarsPlaced;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt, bool PillarBlocked)> pending = [];
    bool intermission;
    int waves;
    double waveAt;

    async Task EnsurePillars(Player player)
    {
        if (pillarsPlaced) return;
        pillarsPlaced = true;
        var centre = Stage(player);
        for (int i = 0; i < 4; i++)
        {
            double a = Math.PI / 4 + i * Math.PI / 2;
            var at = player.Layout.Near((centre.X + (int)(Math.Cos(a) * 20), centre.Y + (int)(Math.Sin(a) * 20)));
            uint fx = await Effect(player, at, PillarArt, 600, 1.2f);
            pillars.Add((at, fx, true));
        }
    }

    bool ShelteredByPillar((int X, int Y) playerAt, (int X, int Y) sourceAt)
    {
        foreach (var (at, _, intact) in pillars)
        {
            if (!intact) continue;
            if (Distance(playerAt, at) <= 7 && Distance(playerAt, sourceAt) > Distance(at, sourceAt) - 3)
                return true;
        }
        return false;
    }

    protected override async Task Ticks(Player player, double now)
    {
        await EnsurePillars(player);
        foreach (var strike in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(strike);
            await Effect(player, strike.Where, strike.ImpactArt, 1.6);
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                if (strike.PillarBlocked && ShelteredByPillar(pos, strike.Where)) continue;
                if (Distance(pos, strike.Where) <= strike.Radius) await Hit(peer, strike.Attack, strike.Where);
            }
        }

        // Solar Flare (east of centre) vs Astral Avalanche (west of centre) stacking zone mechanic.
        if (now >= nextZoneTick)
        {
            nextZoneTick = now + 2.0;
            var centre = Stage(player);
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                var st = AtlasBosses.EffectsOf(peer);
                bool solarSide = pos.X >= centre.X;
                if (solarSide)
                {
                    st.SolarFlareStacks = Math.Min(15, st.SolarFlareStacks + 1);
                    if (st.AstralAvalancheStacks > 0) st.AstralAvalancheStacks = Math.Max(0, st.AstralAvalancheStacks - 2);
                }
                else
                {
                    st.AstralAvalancheStacks = Math.Min(15, st.AstralAvalancheStacks + 1);
                    if (st.SolarFlareStacks > 0) st.SolarFlareStacks = Math.Max(0, st.SolarFlareStacks - 2);
                }
                if (st.SolarFlareStacks > 0)
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.BlackStarSunlightRow, id, Stacks: (ushort)st.SolarFlareStacks, U68: Buff.Seconds(8)));
                else
                    peer.Area.Buffs.Clear(peer.Id, AtlasBosses.BlackStarSunlightRow);
                if (st.AstralAvalancheStacks > 0)
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.BlackStarMoonlightRow, id, Stacks: (ushort)st.AstralAvalancheStacks, U68: Buff.Seconds(8)));
                else
                    peer.Area.Buffs.Clear(peer.Id, AtlasBosses.BlackStarMoonlightRow);
                await RefreshPlayerStats(peer);
            }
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
        if (now >= nextLeap && distance is > 14 and < 60)
        {
            nextLeap = now + 11;
            Swing(player, AtlasBosses.BlackStarFireLeapEffect);
            var to = player.Layout.Near(playerAt);
            await Teleport(player, to, now);
            var impact = Attack(player, AtlasBosses.BlackStarFireLeapImpactEffect);
            pending.Add((now + 0.7, to, 10, impact, FireSlamArt, false));
            return;
        }
        if (now >= nextCascade && distance <= 45)
        {
            nextCascade = now + 9;
            var cascade = Attack(player, AtlasBosses.BlackStarColdCascadeEffect);
            Swing(player, AtlasBosses.BlackStarColdCascadeEffect);
            await Effect(player, playerAt, ColdCascadeArt, 2.0, 1.3f);
            pending.Add((now + 0.9, playerAt, 9, cascade, IceOrbSlamArt, false));
            return;
        }
        if (now >= nextComet)
        {
            nextComet = now + 13;
            Swing(player, AtlasBosses.BlackStarCometBarrageEffect);
            var impact = Attack(player, AtlasBosses.BlackStarCometImpactEffect);
            for (int i = 0; i < 3; i++)
            {
                var at = player.Layout.Near((playerAt.X + AreaRng(player).Next(-12, 13), playerAt.Y + AreaRng(player).Next(-12, 13)));
                await Effect(player, at, IceBeamArt, 1.6);
                pending.Add((now + 1.1 + i * 0.3, at, 8, impact, IceOrbSlamArt, true));
            }
            return;
        }
        if (now >= nextSpears)
        {
            nextSpears = now + 15;
            Swing(player, AtlasBosses.BlackStarLaserSpearsEffect);
            var spear = Attack(player, AtlasBosses.BlackStarLaserSpearsEffect);
            await Effect(player, pos, FireBeamArt, 2.0, 1.5f);
            pending.Add((now + 1.0, playerAt, 8, spear, FireSlamArt, true));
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
            await Announce("The Black Star channels Solar Flare & Astral Avalanche! Take shelter behind a pillar!");
            await SpawnClone(player, AtlasBosses.BlackStarCasterClone, (centre.X - 14, centre.Y));
            await SpawnClone(player, AtlasBosses.BlackStarMeleeClone, (centre.X + 14, centre.Y));
            Swing(player, AtlasBosses.BlackStarSpawnCasterEffect);
            waveAt = now + 2.5;
            busyUntil = now + 2.5;
            return;
        }
        if (now < waveAt) return;
        if (waves >= 2)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
            nextComet = now + 3;
            busyUntil = now + 1.2;
            return;
        }
        waves++;
        var centre2 = Stage(player);
        bool solar = waves % 2 == 1;
        await Effect(player, centre2, solar ? FirePillarArt : IcePillarArt, 2.5, 2.2f);
        var blast = Attack(player, solar ? AtlasBosses.BlackStarFireLeapImpactEffect : AtlasBosses.BlackStarCometImpactEffect);
        pending.Add((now + 1.4, centre2, 55, blast with { Damage = blast.Damage.Scale(1.6) }, solar ? FireSlamArt : IceOrbSlamArt, true));
        waveAt = now + 3.2;
        busyUntil = now + 2.5;
    }

    async Task SpawnClone(Player player, string varietyId, (int X, int Y) near)
    {
        if (Monsters.Find(varietyId) is not { Supported: true } v || v.Id != varietyId) return;
        var at = player.Layout.Near(near);
        await SpawnMonster(player, v, boss.Level, MonsterRarity.Unique, at.X, at.Y,
            owned: (_, m) => { m.NoRewards = true; m.Aggro = true; });
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        waves = 0;
        return Task.CompletedTask;
    }

    protected override async Task OnCleanup(Player player)
    {
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            st.SolarFlareStacks = 0;
            st.AstralAvalancheStacks = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.BlackStarSunlightRow);
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.BlackStarMoonlightRow);
            await RefreshPlayerStats(peer);
        }
    }
}

/// <summary>
/// The Eater of Worlds (<c>ConsumeBoss</c> in <c>MapWorldsPrimordialBoss4</c>): Hunger slam, beam, tentacles, chasing
/// drown orbs, and the Inescapable Doom energized sphere phase (hold each circle to interrupt the slam).
/// </summary>
internal sealed partial class EaterOfWorldsFight(uint id, SpawnedMonster boss, Player player)
    : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/thetangle/ao/";
    const string BeamBlastArt = Art + "beam_blast.ao";
    const string DoomCircleArt = Art + "focus_beam_AoE.ao";
    const string DoomImpactArt = Art + "beam_hit_aoe.ao";
    const string FusionExplodeArt = Art + "fusion_beam_explode.ao";
    const string ChasingOrbArt = Art + "chasing_orb.ao";
    internal const string DrownArt = ChasingOrbArt;
    const string SlamArt = Art + "slam.ao";

    protected override string Name => "[EaterOfWorlds]";
    protected override bool ShowBarOnBind => !boss.EntranceGrace;
    const double EntranceDuration = 2.8, EntranceRange = 70;
    const uint EntranceIdle = 7, Entrance = 6, Idle = 10;
    double? emergeAt;

    // The authored mapboss marker is away from ArenaMiddle. Only Doom uses the middle.
    protected override async Task<bool> HoldIntro(Player player, double now)
    {
        if (!boss.EntranceGrace) return false;
        if (boss.Life == boss.MaxLife)
        {
            if (emergeAt is null)
            {
                var at = boss.Walk.Position(now);
                if (!Watchers().Any(p => Awake(p) && DrownOrbs.CanTarget(p)
                    && Distance(at, p.Walk.Position(now)) <= EntranceRange)) return true;
                emergeAt = now;
                await FaceDirection(Facing(at, Stage(player)));
                await SetMonsterStateAsync(player, id, boss, "emerge", 1);
                await PlayBossClip(Entrance);
                await BeginMavenIntro(player, now);
                return true;
            }
            if (now - emergeAt.Value < EntranceDuration) return true;
        }
        boss.EntranceGrace = false;
        boss.BossBarShown = true;
        await PlayBossClip(Idle);
        return false;
    }

    // Invisible cannot_be_damaged. Elder's buff would cover the caster in a crystal shell.
    protected override ushort ImmunityRow => 350;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    readonly DrownOrbs.Exposure drowning = new();
    List<DrownOrb> drownOrbs = [];
    // Provisional timing and distances. The chasing_orb end clip lasts 625 ms.
    const double DrownLifetime = 30, DrownFade = 0.625;
    sealed class DrownOrb(uint fx, (int X, int Y) at, double expires)
    {
        public readonly uint Fx = fx;
        public (int X, int Y) At = at;
        public double NextMove, Expires = expires, Travel = DrownOrbs.ChaseInterval;
        public bool Retiring, Shrinking;
        public (int X, int Y) From = at;
        public (int X, int Y) Position(double now)
        {
            double t = Math.Clamp((NextMove - now) / Travel, 0, 1);
            return (At.X + (int)Math.Round((From.X - At.X) * t), At.Y + (int)Math.Round((From.Y - At.Y) * t));
        }
    }

    // Inescapable Doom. ControlZone requires continuous occupancy, regardless of party size.
    // At unit scale the inner edge of the Maven ring is 119.65 world units, or 11 cells.
    const double DoomDuration = 20, ChargeTime = 0.5, SphereRadius = 11;
    const double ChannelDelay = 2.8, ChannelDuration = DoomDuration - ChannelDelay;
    const double InitialDoomRadius = 10, FinalDoomRadius = 40;
    const double PulseInterval = 0.5, LaserDebuffDuration = 2.5;
    const string MavenOrb = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven_orb/";
    const string SphereCore = "Metadata/Effects/Spells/monsters_effects/monster_mods/light/glowhand_light.ao";
    const double GlintInterval = 3.5, GlintDuration = 0.45;
    const ushort EaterSpeaker = 539, MavenSpeaker = 493;
    sealed class DoomSphere((int X, int Y) at, uint fx, uint ring, int surfaceSteps)
    {
        public readonly (int X, int Y) At = at;
        public readonly uint Fx = fx, Ring = ring;
        public uint Marker { get; init; }
        // ConsumeBossMavenOrbMarkers.ot renders the orb 50 units above the floor.
        // A standalone effect does not inherit that offset. Leave the ring on the floor.
        readonly (int I, float F) height =
            BlobWriter.FixedHeight((float)(-surfaceSteps * WorldUnits.PerHeightStep - 50));
        public double? Since;
        public bool Charged;
        public uint GlowFx, CoreFx, GlintFx;
        public double NextGlint;
        // rig.ao appends idle_on_01 to the six rig.amd clips. It keeps the orb visible
        // while drawing the inward sparks. The bare charging clip only plays the sound.
        public uint Clip => Since.HasValue ? 6u : 4u;

        public EffectObject Orb(string art, uint clip) => new(At.X, At.Y, art)
        {
            Scale = 0.5f, AnimatedFlags = 9, AnimationId = clip,
            Flags0 = 4, AnimationWord = unchecked((uint)height.I), AnimationValue = height.F
        };

        public byte[] Create()
        {
            var orb = Orb(MavenOrb + "rig.ao", Clip);
            return InstanceEntities.CreateObject(Fx, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                orb.Blob());
        }
    }

    const double FirstDoomCheck = 30;
    readonly bool uberArena = IsUber(player);
    int uberRounds;
    // Measured from the end of one channel to the start of the next, before attack recovery.
    double DoomInterval => uberArena ? 32.5 : 60;
    double? firstCheckAt, nextDoomAt;
    bool doomPhase;

    protected override bool IntermissionDue(double now)
    {
        if (doomPhase) return true;
        if (nextDoomAt is double due) return now >= due;

        // Sample life on the combat clock (30, 60, 90 ... seconds from the reveal).
        // Passing 75% between checks neither caps damage nor starts a shield.
        double check = firstCheckAt ??= now + FirstDoomCheck;
        if (now < check) return false;
        if ((ulong)boss.Life * 4 <= (ulong)boss.MaxLife * 3)
        {
            // Latch this check. While queued, Step still ticks the current attack
            // but cannot select another one, even if the Eater regains life.
            nextDoomAt = now;
            return true;
        }
        firstCheckAt = check + (Math.Floor((now - check) / FirstDoomCheck) + 1) * FirstDoomCheck;
        return false;
    }

    double doomDetonateAt, nextDoomPulse, orbAt, channelAt, mavenCueAt, consumeCueAt;
    int doomStarWave;
    (int X, int Y) doomAim, doomFrom;
    float? doomFacing;
    double doomRadius;
    Player? doomTarget;
    uint doomBeamFx, doomCircleFx, doomPulseFx, doomImpactFx;
    double beamLoopAt, nextBeamFlash;
    readonly System.Collections.Concurrent.ConcurrentDictionary<Player, double> doomExpires = new();
    List<DoomSphere> spheres = [];

    protected override async Task Ticks(Player player, double now)
    {
        if (uberArena && await TickUber(player, now)) return;
        await TickAttacks(player, now);
        if (mavenIntro != MavenIntro.None)
        {
            // An early hit unlocks small tentacles even if the Eater recovers.
            if (!openingHit && !boss.EntranceGrace) openingHit = TookOpeningDamage();
            await TickMavenIntro(now);
        }
        if (finale is not null) await TickFinale(player, now);
        var watchers = Watchers();
        if (uberArena)
        {
            if (!boss.EntranceGrace) await TickStalkers(player, now, watchers);
            return;
        }
        foreach (var orb in drownOrbs.ToArray())
        {
            if (watchers.Length == 0 || now >= orb.Expires)
            {
                drownOrbs.Remove(orb);
                await RemoveEffect(orb.Fx);
                continue;
            }
            if (now >= orb.Expires - DrownFade)
            {
                if (!orb.Shrinking)
                {
                    orb.Retiring = orb.Shrinking = true;
                    await ShrinkDrownOrb(orb, now);
                }
                continue;
            }
            if (now < orb.NextMove) continue;
            var target = watchers.Where(DrownOrbs.CanTarget).MinBy(p => Distance(orb.At, p.Walk.Position(now)));
            var to = target is null ? orb.At : DrownOrbs.Stalk(target, orb.At, now);
            await MoveDrownOrb(orb, orb.At, to, now, DrownOrbs.ChaseInterval);
        }
        foreach (var peer in Present())
        {
            var here = peer.Walk.Position(now);
            bool touching = drownOrbs.Any(o => !o.Retiring && DrownOrbs.InReach(here, o.Position(now)));
            await drowning.Step(peer, id, now, touching);
        }
    }

    async Task MoveDrownOrb(DrownOrb orb, (int X, int Y) from, (int X, int Y) to, double now, double travel)
    {
        orb.From = from;
        orb.At = to;
        orb.Travel = travel;
        orb.NextMove = now + travel;
        if (to == from) return;
        await SendVisual(Present(), peer => SendWorldRecord(peer, orb.Fx,
            InstanceProtocol.MoveTo(orb.Fx, to.X, to.Y, (float)travel, InstanceProtocol.FollowTerrain), null));
        // Keep the latest endpoint for returning viewers.
        area.Objects.ReplaceCreate(orb.Fx, InstanceEntities.CreateObject(orb.Fx,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), DrownOrbEffect(to).Blob()));
    }

    async Task ShrinkDrownOrb(DrownOrb orb, double now)
    {
        var end = DrownOrbEffect(orb.At) with { AnimationId = 0 };
        area.Objects.ReplaceCreate(orb.Fx, InstanceEntities.CreateObject(orb.Fx,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), end.Blob()));
        var data = ScaleOverTimeData(DrownOrbs.Scale, 0.01f,
            (float)(now - (orb.Expires - DrownFade)), (float)DrownFade);
        await SendVisual(Present(), async peer =>
        {
            await SendWorldRecord(peer, orb.Fx, InstanceProtocol.AnimationUpdate(orb.Fx, 0, 0), null);
            await SendWorldRecord(peer, orb.Fx, InstanceEntities.AddTask(orb.Fx, ScaleOverTimeTaskId, data), null);
        });
    }

    static EffectObject DrownOrbEffect((int X, int Y) at) => new(at.X, at.Y, DrownArt)
    {
        Scale = DrownOrbs.Scale, Flags0 = EffectObject.FixedRotation, AnimatedFlags = 9, AnimationId = 1
    };

    async Task SpawnDrownOrb(Player player, double now)
    {
        const string spawner = "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBossStalkerOrbSpawner";
        var points = CampaignBossHelpers.AreaPlacements(player).Of(spawner)
            .Where(p => player.Layout.WalkableFor(p.X, p.Y, 0) && !player.Barrier.Contains((p.X, p.Y)))
            .Where(p => !drownOrbs.Any(orb => DrownOrbs.InReach((p.X, p.Y), orb.Position(now))))
            .Select(p => (p.X, p.Y)).ToArray();
        if (points.Length == 0) return;
        var at = points[AreaRng(player).Next(points.Length)];
        uint fx = await Effect(player, DrownOrbEffect(at), DrownLifetime);
        lock (players)
            if (fx != 0 && Running) drownOrbs.Add(new DrownOrb(fx, at, now + DrownLifetime));
    }

    static bool IsUber(Player player) => MapRunOf(player) is { Area.Level: >= 85 } or { ItemRow: 4184 };

    List<(int X, int Y)> SphereSites(Player player, (int X, int Y) centre)
    {
        // PrimordialBoss4's room places 29 possible Maven orb markers across the arena.
        var rng = AreaRng(player);
        var markers = CampaignBossHelpers.AreaPlacements(player).Of(MarkerType).ToArray();
        rng.Shuffle(markers.AsSpan());
        // Three rounds were observed on Uber. Keep the last count for later rounds.
        int count = !uberArena || uberRounds == 0 ? 6 : uberRounds == 1 ? 7 : 9;
        List<(int X, int Y)> sites = [];
        void Attempt((int X, int Y) at)
        {
            if (player.Layout.WalkableFor(at.X, at.Y, 0) && !player.Barrier.Contains(at)
                && sites.All(p => Distance(at, p) > 2 * SphereRadius))
                sites.Add(at);
        }
        foreach (var point in markers)
        {
            Attempt((point.X, point.Y));
            if (sites.Count == count) return sites;
        }
        // A fight outside the authored arena can lack the marker layer.
        for (int i = 0; i < 128 && sites.Count < count; i++)
        {
            var at = (centre.X + rng.Next(-65, 66), centre.Y + rng.Next(-65, 66));
            if (Distance(at, centre) is >= 18 and <= 65) Attempt(at);
        }
        return sites;
    }

    // TangledBoss/rig.amd. The stagger is only an animation. Ordering Bonked as a spell in
    // the default stance requests a missing SpellBuff clip and can land a second hit.
    const uint SlamClip = 11, ChannelClip = 12, StartClip = 13, StaggerClip = 14;
    Task PlayBossClip(uint clip) => SendVisual(Present().Where(Awake), peer =>
        SendWorldRecord(peer, id, InstanceProtocol.AnimationUpdate(id, 0, clip), null));

    protected override void OnUnbound(Player player)
    {
        if (uberArena)
        {
            fallen.Remove(player);
            if (!boss.EntranceGrace && Watchers().Length == 0) pausedAt ??= lastActive;
        }
        drowning.Forget(player);
        doomExpires.TryRemove(player, out _);
        if (doomTarget == player) doomTarget = null;
    }

    async Task ChargeSpheres(Player player, Player[] watchers, double now)
    {
        foreach (var sphere in spheres)
        {
            if (sphere.Charged)
            {
                if (now >= sphere.NextGlint)
                {
                    sphere.NextGlint = now + GlintInterval;
                    sphere.GlintFx = await Effect(player, sphere.Orb(MavenOrb + "rig.ao", 0) with { Scale = 0.12f },
                        Math.Min(GlintDuration, doomDetonateAt - now));
                }
                continue;
            }
            bool occupied = watchers.Any(p =>
                Distance(p.Walk.Position(now), sphere.At) <= SphereRadius && !InGracePeriod(p));
            if (!occupied && !sphere.Since.HasValue) continue;
            if (!occupied) sphere.Since = null;
            else if (!sphere.Since.HasValue) sphere.Since = now;
            else if (now - sphere.Since.Value >= ChargeTime)
            {
                sphere.Charged = true;
                sphere.Since = null;
                await RemoveEffect(sphere.Ring);
                // The charged loop strobes. Keep a separate white centre between short glints.
                await Effect(player, sphere.Orb(MavenOrb + "charge_complete.ao", 2) with { Scale = 0.24f }, 0.65);
                sphere.NextGlint = now + GlintInterval;
                double life = doomDetonateAt - now + LinkLifetime;
                // Offset the second light so the animated shell cannot dim the whole core at once.
                var light = sphere.Orb(SphereCore, 1);
                sphere.GlowFx = await Effect(player, light with { Scale = 0.61f }, life);
                sphere.CoreFx = await Effect(player, light with { Scale = 0.53f, Rotation = MathF.PI / 2 }, life);
                if (sphere.Marker == 0)
                    await Effect(player, sphere.At, Art + "maven_orb_radius.ao", 0.5, animation: 0);
            }
            else continue;

            await UpdateSphere(sphere);
        }
    }

    async Task UpdateSphere(DoomSphere sphere)
    {
        if (sphere.Marker != 0) await SetMarker(sphere, true);
        area.Objects.ReplaceCreate(sphere.Fx, sphere.Create());
        await SendVisual(Present(), peer => SendWorldRecord(peer, sphere.Fx,
            InstanceProtocol.AnimationUpdate(sphere.Fx, 0, sphere.Clip), null));
    }

    async Task ClearDoom(Player peer)
    {
        if (!doomExpires.TryRemove(peer, out _)) return;
        AtlasBosses.EffectsOf(peer).InescapableDoomStacks = 0;
        peer.Area.Buffs.Clear(peer.Id, AtlasBosses.EaterLaserRow, id);
        await RefreshPlayerStats(peer);
    }

    async Task DoomPulse(Player player, Player[] watchers, double now)
    {
        // Use the same continuous radius the client displays at contact.
        doomRadius = DoomRadius(now);
        var attack = Attack(player, AtlasBosses.EaterDoomLaserEffect);
        foreach (var peer in watchers)
        {
            if (InGracePeriod(peer) || Distance(peer.Walk.Position(now), doomAim) > doomRadius) continue;
            bool changed;
            lock (players)
            {
                if (!players.Contains(peer) || peer.LeavingArea || !ReferenceEquals(peer.Area, area)) continue;
                doomExpires[peer] = now + LaserDebuffDuration;
                var state = AtlasBosses.EffectsOf(peer);
                int stacks = Math.Min(10, state.InescapableDoomStacks + 1);
                area.Buffs.Set(peer.Id, new(AtlasBosses.EaterLaserRow, id,
                    Stacks: (ushort)stacks, U68: Buff.Seconds(LaserDebuffDuration)));
                changed = stacks != state.InescapableDoomStacks;
                state.InescapableDoomStacks = stacks;
            }
            if (changed) await RefreshPlayerStats(peer);
            await Hit(peer, attack, doomAim);
        }

        // Resolve the visible circle before moving it. A running player can outrun the growing field.
        var from = doomAim;
        doomFrom = from;
        var target = doomTarget;
        if (target is null || !watchers.Contains(target) || !DrownOrbs.CanTarget(target))
            doomTarget = target = watchers.Where(DrownOrbs.CanTarget)
                .MinBy(p => Distance(doomAim, p.Walk.Position(now)));
        if (target is not null)
        {
            var aim = target.Walk.Position(now);
            double step = Math.Min(1, 6 / Math.Max(1, Distance(aim, doomAim)));
            doomAim = (doomAim.X + (int)Math.Round((aim.X - doomAim.X) * step),
                doomAim.Y + (int)Math.Round((aim.Y - doomAim.Y) * step));
        }
        nextDoomPulse = now + PulseInterval;
        if (doomBeamFx != 0 && now >= nextBeamFlash)
        {
            // The 1.25 s pulse has its own landing inside the moving ring. It is visual only.
            nextBeamFlash = now + 3 * PulseInterval;
            await SplashDoomBeam(player, now);
        }
        if (from != doomAim)
            await SendVisual(Present(), peer => SendWorldRecord(peer, doomCircleFx,
                InstanceProtocol.MoveTo(doomCircleFx, doomAim.X, doomAim.Y, (float)PulseInterval,
                    InstanceProtocol.FollowTerrain), null));

        // Retain the endpoint for late viewers. Existing viewers keep their animation and beam link.
        area.Objects.ReplaceCreate(doomCircleFx, InstanceEntities.CreateObject(doomCircleFx,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), DoomCircle(doomAim, doomRadius).Blob()));
    }

    double DoomElapsed(double now) => Math.Clamp(now - (doomDetonateAt - ChannelDuration), 0, ChannelDuration);
    double DoomRadius(double now) =>
        InitialDoomRadius + (FinalDoomRadius - InitialDoomRadius) * DoomElapsed(now) / ChannelDuration;

    static EffectObject DoomCircle((int X, int Y) at, double radius) => new(at.X, at.Y, DoomCircleArt)
    {
        Scale = AreaArtScale(radius, DoomCircleArt), Flags0 = EffectObject.FixedRotation
    };

    // The ring is also the channel's endpoint. One native scale task keeps both effects alive
    // while the Positioned component glides, without restarting the particles on each pulse.
    async Task GrowDoomCircle(Player viewer, double elapsed)
    {
        if (viewer.LeavingArea || Program.OutputEnded(viewer) || !ReferenceEquals(viewer.Area, area)) return;
        // A shared task is retained verbatim for entrants and would restart their growth at zero.
        // Give each viewer just one task, starting at their own entry time.
        var data = ScaleOverTimeData(AreaArtScale(InitialDoomRadius, DoomCircleArt),
            AreaArtScale(FinalDoomRadius, DoomCircleArt), (float)elapsed, (float)ChannelDuration);
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = viewer;
        try
        {
            await SendWorldRecord(viewer, doomCircleFx,
                InstanceEntities.AddTask(doomCircleFx, ScaleOverTimeTaskId, data), null);
            if (doomBeamFx != 0 && double.IsPositiveInfinity(beamLoopAt))
                await SendWorldRecord(viewer, doomBeamFx, InstanceProtocol.AnimationUpdate(doomBeamFx, 0, 1), null);
        }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex)) { }
        finally { Program.ViewOf.Value = previous; }
    }

    protected override async Task OnBound(Player viewer)
    {
        double now = AreaTime(viewer);
        if (boss.EntranceGrace)
        {
            DeferBar(viewer);
            if (!Awake(viewer)) return;
            var previous = Program.ViewOf.Value;
            Program.ViewOf.Value = viewer;
            try
            {
                if (emergeAt.HasValue)
                    await SendWorldRecord(viewer, id, InstanceProtocol.Orientation(id,
                        Facing(boss.Walk.Position(now), Stage(viewer))), null);
                await SendWorldRecord(viewer, id, InstanceProtocol.AnimationUpdate(id, 0,
                    emergeAt.HasValue ? Entrance : EntranceIdle), null);
                if (emergeAt is double start)
                    await SendWorldRecord(viewer, id, InstanceProtocol.AnimationUpdate(id, 2,
                        speed: (float)Math.Clamp(now - start, 0, EntranceDuration)), null);
            }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(viewer, ex)) { return; }
            finally { Program.ViewOf.Value = previous; }
        }
        bool paused;
        lock (players) paused = pausedAt.HasValue;
        if (!paused && doomPhase && doomCircleFx != 0 && now < doomDetonateAt)
            await GrowDoomCircle(viewer, DoomElapsed(now));
    }

    // MoveTo interpolates the ring over one pulse. Look at the visible endpoint,
    // independent of where the player has moved since the last pulse.
    async Task FaceDoom((int X, int Y) centre, double now)
    {
        double t = Math.Clamp(1 - (nextDoomPulse - now) / PulseInterval, 0, 1);
        double dx = doomFrom.X - centre.X + (doomAim.X - doomFrom.X) * t;
        double dy = doomFrom.Y - centre.Y + (doomAim.Y - doomFrom.Y) * t;
        if (dx * dx + dy * dy < 0.01) return;
        float angle = (float)Math.Atan2(dx, -dy);
        if (doomFacing is float last && Math.Abs(Math.IEEERemainder(angle - last, Math.Tau)) < 0.002) return;
        doomFacing = angle;
        await FaceDirection(angle);
    }

    // Publish the state snapshot once per shared frame and once per direct connection.
    Task SetBeamState(Player player, int state)
    {
        if (!MonsterStateMachine.TrySet(player, id, boss, "beam", state, out var packet) || packet is null)
            return Task.CompletedTask;
        return SendVisual(Present(), peer => SendWorldRecord(peer, id, [.. packet],
            $"0x02bc monster 0x{id:x} state beam={state}"));
    }

    async Task<uint> PublishBeam(Player player, BeamEffectObject beam, double until, Func<bool> current)
    {
        uint fx = player.TakeObjectId();
        byte[] Create() => InstanceEntities.CreateObject(fx,
            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob());
        return await PublishEffect(fx, Create, until, current) ? fx : 0;
    }

    async Task SplashDoomBeam(Player player, double now)
    {
        // Pick once per flash for the whole party. Keep the local impact in bounds
        // at both ends of this tick's glide, including when the ring changes direction.
        var rng = AreaRng(player);
        double size = doomRadius * 0.30;
        double limit = doomRadius - size;
        for (int attempt = 0; attempt < 12; attempt++)
        {
            double angle = rng.NextDouble() * Math.Tau;
            var at = Polar(doomFrom, angle, Math.Sqrt(rng.NextDouble()) * limit);
            double reach = Distance(doomFrom, at);
            if (reach < size || reach > limit || Distance(doomAim, at) > limit
                || !player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
            var beam = new BeamEffectObject(doomFrom.X, doomFrom.Y, 0,
                at.X * BeamEffectObject.WorldPerCell, at.Y * BeamEffectObject.WorldPerCell, 0, 510);
            doomPulseFx = await PublishBeam(player, beam, now + 1.25, () => doomPhase);
            if (doomPulseFx == 0) return;
            doomImpactFx = await Effect(player, at, DoomImpactArt, PulseInterval,
                AreaArtScale(size, DoomImpactArt), (float)angle);
            return;
        }
    }

    async Task LinkDoomBeam(Player player)
    {
        var origin = Stage(player);
        // SingleGroundLaser 10 uses the death_beam socket, not a standalone charge beam at the feet.
        var beam = new BeamEffectObject(origin.X, origin.Y, id, doomAim.X * BeamEffectObject.WorldPerCell,
            doomAim.Y * BeamEffectObject.WorldPerCell, doomCircleFx, 509, "death_beam");
        doomBeamFx = await PublishBeam(player, beam, doomDetonateAt, () => doomPhase);
    }

    // The observer and the endpoints belong to the area, so every viewer sees
    // the same connections, including players arriving partway through a channel.
    const string ObserverArt = "Metadata/NPC/Epilogue/MavenInfluenceIntro.ao";
    const double ReturnDelay = 0.10, ImpactDelay = 0.20, LinkLifetime = 0.70;
    const ushort MavenZap = 508;
    (int X, int Y) mavenAt;
    uint mavenFx, mavenHalo;

    const uint MavenFlash = 10, MavenIdle = 11, MavenCast = 12;
    // The longest English opener ends around 5.94s before reverb. Maven has 0.26s
    // of lead-in. Time the end of the flash to her last syllable, before the file ends.
    const double EaterIntroVoice = 6.0, MavenReplyDuration = 2.65, ExitFlash = 0.67;
    enum MavenIntro { None, Arriving, Waiting, Replying, Leaving }
    MavenIntro mavenIntro;
    bool openingHit;
    double mavenExitAt;

    async Task ShowMaven(Player player, (int X, int Y) at, (int X, int Y) facing, double life)
    {
        mavenAt = at;
        // New viewers get the looping pose even if they missed the short flash.
        // flying_idle_01 already lifts the rig above the floor. Keep the anchor and yaw fixed.
        mavenFx = await Effect(player, at, ObserverArt, life, doomPhase ? 0.8f : 0.75f, Facing(at, facing), MavenIdle);
        if (!doomPhase || mavenFx == 0) return;
        mavenHalo = await Effect(player, new EffectObject(mavenAt.X, mavenAt.Y, Art + "maven_idle.ao")
        {
            Parent = mavenFx, Bone = "hip_jntBnd", AttachKind = 4, Scale = 0.67f
        }, life);
    }

    async Task HideMaven()
    {
        await RemoveEffect(mavenHalo);
        await RemoveEffect(mavenFx);
        mavenFx = mavenHalo = 0;
    }

    Task PlayMavenClip(uint clip, float offset = 0)
    {
        uint fx = mavenFx;
        if (fx == 0) return Task.CompletedTask;
        return SendVisual(Present(), async peer =>
        {
            await SendWorldRecord(peer, fx, InstanceProtocol.AnimationUpdate(fx, 0, clip), null);
            if (offset > 0)
                await SendWorldRecord(peer, fx, InstanceProtocol.AnimationUpdate(fx, 2, speed: offset), null);
        });
    }

    async Task BeginMavenIntro(Player player, double now)
    {
        mavenIntro = MavenIntro.Arriving;
        openingHit = false;
        nextMajorAttack = nextVoice = now + EaterIntroVoice;
        await ShowMaven(player, Stage(player), boss.Walk.Position(now), double.PositiveInfinity);
        await PlayMavenClip(MavenFlash);
    }

    bool TookOpeningDamage()
    {
        // Reservation alone is not damage. Include hits absorbed entirely by ES.
        long fullLife = Math.Max(1L, (long)boss.MaxLife * (100 - boss.LifeReservedPct) / 100);
        var shield = MonsterEnergyShieldOf(boss);
        return boss.Life < fullLife || shield.Current < shield.Max;
    }

    async Task TickMavenIntro(double now)
    {
        if (Watchers().Length == 0 || (mavenIntro is MavenIntro.Replying or MavenIntro.Leaving
            && now >= mavenExitAt))
        {
            mavenIntro = MavenIntro.None;
            await HideMaven();
            return;
        }
        if (mavenIntro == MavenIntro.Arriving && now >= emergeAt + 1.50)
        {
            mavenIntro = MavenIntro.Waiting;
            await PlayMavenClip(MavenIdle);
        }
        // Maven follows the Eater's opening line even when nobody attacks.
        if (mavenIntro == MavenIntro.Waiting && now >= nextVoice && hungerRemaining == 0)
        {
            mavenIntro = MavenIntro.Replying;
            mavenExitAt = now + MavenReplyDuration;
            nextVoice = mavenExitAt;
            nextMajorAttack = Math.Max(nextMajorAttack, nextVoice);
            await Voice(12862, MavenSpeaker); // We will fight side by side!
        }
        double flashAt = mavenExitAt - ExitFlash;
        if (mavenIntro == MavenIntro.Replying && now >= flashAt)
        {
            mavenIntro = MavenIntro.Leaving;
            await PlayMavenClip(MavenFlash, (float)(now - flashAt));
        }
    }

    sealed class DoomFinale(double start, DoomSphere[] orbs)
    {
        public readonly double Start = start;
        public readonly DoomSphere[] Orbs = orbs;
        public bool Returned;
    }
    DoomFinale? finale;

    async Task Zap(Player player, uint source, (int X, int Y) from, string bone,
        uint target, (int X, int Y) to, double until)
    {
        // Unlike the ground splash, a Maven link requires two live object endpoints.
        if (source == 0 || target == 0) return;
        var beam = new BeamEffectObject(from.X, from.Y, source, to.X * BeamEffectObject.WorldPerCell,
            to.Y * BeamEffectObject.WorldPerCell, target, MavenZap, bone);
        await PublishBeam(player, beam, until, () => Running);
    }

    async Task StartFinale(Player player, double now)
    {
        // Retire these visuals together even when the last charge was just before
        // the deadline. The shield, damage and cooldown have no dependency on them.
        double until = now + LinkLifetime;
        DoomFinale show;
        lock (players)
        {
            // The last charge can lose the fight during Maven's voice packet.
            if (!Running || spheres.Count == 0) return;
            // Set every deadline before the first send, even if a viewer disconnects mid-cast.
            show = new DoomFinale(now, spheres.ToArray());
            EndEffectAt(mavenFx, until);
            EndEffectAt(mavenHalo, until);
            foreach (var sphere in show.Orbs)
            {
                EndEffectAt(sphere.Fx, until);
                EndEffectAt(sphere.GlowFx, until);
                EndEffectAt(sphere.CoreFx, until);
            }
            if (uberArena)
            {
                spentMarkers = show.Orbs.Where(s => s.Marker != 0).ToArray();
                markersOffAt = until;
            }
            finale = show;
        }
        if (mavenFx == 0) return;
        await PlayMavenClip(MavenCast, 1.4f);
        foreach (var sphere in show.Orbs)
            await Zap(player, mavenFx, mavenAt, "hip_jntBnd", sphere.Fx, sphere.At, until);
    }

    async Task TickFinale(Player player, double now)
    {
        if (finale is not { } show || now < show.Start + ReturnDelay) return;
        var centre = Stage(player);
        if (!show.Returned && now < show.Start + LinkLifetime)
        {
            show.Returned = true;
            foreach (var sphere in show.Orbs)
            {
                await Effect(player, sphere.Orb(Art + "beam_hit.ao", 0), 1);
                await Zap(player, sphere.Fx, sphere.At, "aux_mid", id, centre, show.Start + LinkLifetime);
            }
        }
        if (now < show.Start + ImpactDelay) return;
        finale = null;
        if (now < show.Start + ImpactDelay + 1)
            await Effect(player, new EffectObject(centre.X, centre.Y, Art + "maven_boss_explode.ao")
            {
                Parent = id, Bone = "chest_jntBnd", AttachKind = 4, Scale = 0.55f, AnimatedFlags = 9, AnimationId = 0
            }, 1);
    }

    async Task ClearDoomPhase(Player player, bool keepLinks = false)
    {
        if (doomPhase && !boss.Dead)
        {
            if (double.IsPositiveInfinity(orbAt)) await SetBeamState(player, 3);
            if (uberArena) await DoomStance(player, false);
        }
        doomPhase = false;
        doomTarget = null;
        await StopAttacks();
        var markers = spheres.ToArray();
        spheres.Clear();
        foreach (var peer in doomExpires.Keys.ToArray()) await ClearDoom(peer);
        await RemoveEffect(doomPulseFx);
        await RemoveEffect(doomImpactFx);
        doomPulseFx = doomImpactFx = 0;
        await RemoveEffect(doomBeamFx);
        await RemoveEffect(doomCircleFx);
        doomCircleFx = doomBeamFx = 0;
        if (!keepLinks)
        {
            finale = null;
            await HideMaven();
        }
        mavenFx = mavenHalo = 0;
        foreach (var sphere in markers)
        {
            await RemoveEffect(sphere.GlintFx);
            if (!keepLinks)
            {
                if (sphere.Marker != 0) await SetMarker(sphere, false);
                await RemoveEffect(sphere.Fx);
                await RemoveEffect(sphere.GlowFx);
                await RemoveEffect(sphere.CoreFx);
            }
            await RemoveEffect(sphere.Ring);
        }
    }

    async Task BeginDoom(Player player, double now)
    {
        var centre = Stage(player);
        var sites = SphereSites(player, centre);
        if (sites.Count == 0)
        {
            // An unauthored arena can lack even a single walkable fallback cell.
            // Leave the boss vulnerable and retry on the next round.
            nextDoomAt = now + DoomInterval;
            return;
        }
        // All contacts have resolved. Let the last frames of the arm effects
        // expire naturally instead of cutting them off at the transition.
        telegraphs.Clear();
        doomPhase = true;
        doomDetonateAt = now + DoomDuration;
        orbAt = now + 2.570; // pizza_spin_start_01 spawn_orb, then 233 ms of orb startup.
        channelAt = now + ChannelDelay;
        mavenCueAt = now + 3.6;
        consumeCueAt = now + 10;
        doomStarWave = 0;
        ExecutorFor(area).CancelOwned(boss);
        boss.ActionGeneration++;
        await Teleport(player, centre, now);
        if (!Running) return;
        await Shield(player, true);
        if (uberArena) await DoomStance(player, true);
        else await Voice(13095, EaterSpeaker, fromBoss: true); // Inescapable doom!
        await PlayBossClip(StartClip);
        doomFrom = doomAim = centre;
        doomFacing = null;
        nextDoomPulse = channelAt + PulseInterval;
        await ShowMaven(player, (centre.X - 30, centre.Y + 25), centre, DoomDuration + LinkLifetime);
        foreach (var at in sites)
        {
            int height = player.SurfaceSteps(at.X, at.Y) ?? 0;
            uint marker = markers.GetValueOrDefault(at);
            uint ring = marker != 0 ? 0 : await Effect(player, at, Art + "maven_orb_radius.ao", DoomDuration);
            var sphere = new DoomSphere(at, player.TakeObjectId(), ring, height) { Marker = marker };
            if ((marker == 0 && ring == 0)
                || !await PublishEffect(sphere.Fx, sphere.Create, doomDetonateAt + LinkLifetime))
            {
                await RemoveEffect(ring);
                await Shield(player, false);
                await OnIntermissionAborted(player);
                return;
            }
            lock (players)
            {
                if (!Running) return;
                spheres.Add(sphere);
            }
            if (marker != 0) await SetMarker(sphere, true);
        }
        if (uberArena) uberRounds++;
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Doom at {centre}, sphere sites {string.Join(" ", sites)}");
        await Announce("Stand in each purple circle until its sphere glows. "
            + $"Energise all {sites.Count} spheres in {DoomDuration} seconds!");
    }

    async Task ResolveDoom(Player player, double now, bool charged)
    {
        bool keepLinks = false;
        try
        {
            var centre = Stage(player);
            await PlayBossClip(charged ? StaggerClip : SlamClip);
            if (charged)
            {
                await Voice(12946, MavenSpeaker); // Begone!
                await StartFinale(player, now);
                keepLinks = true;
                await Announce("All spheres energised! The Eater of Worlds is staggered!");
            }
            else
            {
                await Effect(player, centre, FusionExplodeArt, 3, 2.5f);
                var attack = Attack(player, AtlasBosses.EaterUltimateNukeEffect);
                foreach (var peer in Watchers()) await Hit(peer, attack, centre);
            }
            nextBeam = Math.Max(nextBeam, now + (charged ? 4 : 3));
            busyUntil = now + (charged ? 2.5 : 2.133);
            SpaceMajorAttacks(busyUntil);
            // The slam animation plays the Eater's own line.
            nextVoice = charged ? busyUntil : now + 4.7;
        }
        finally
        {
            nextDoomAt = now + DoomInterval;
            try { await Shield(player, false); }
            finally { await ClearDoomPhase(player, keepLinks); }
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!doomPhase)
        {
            // Finish this Hunger, not the rest of its AI sequence. The current
            // cast owns its landing, damage and recovery until it is done.
            hungerRemaining = 0;
            if (now < busyUntil) return;
            if (AttackInFlight || mavenIntro != MavenIntro.None)
            {
                // Writhing Mass can still be retracting after the body clip ends.
                if (returnToIdle)
                {
                    returnToIdle = false;
                    await PlayBossClip(Idle);
                }
                return;
            }
            await BeginDoom(player, now);
            return;
        }

        foreach (var (peer, until) in doomExpires.ToArray())
            if (now >= until || peer.PlayerLife == 0) await ClearDoom(peer);

        // A late step must not let the final sphere cancel an already due slam.
        if (now >= doomDetonateAt)
        {
            await ResolveDoom(player, now, charged: false);
            return;
        }
        var watchers = Watchers();
        await ChargeSpheres(player, watchers, now);
        var active = spheres;
        if (!Running || active.Count == 0) return;
        if (active.All(s => s.Charged))
        {
            await ResolveDoom(player, now, charged: true);
            return;
        }

        if (now >= orbAt)
        {
            orbAt = double.PositiveInfinity;
            await SetBeamState(player, 1);
        }
        if (now >= channelAt)
        {
            channelAt = double.PositiveInfinity;
            await PlayBossClip(ChannelClip);
            await SetBeamState(player, 2);
            doomFacing = null;
            // The ring is the beam's endpoint. Birth and grow them on the same tick.
            doomRadius = DoomRadius(now);
            doomCircleFx = await Effect(player, DoomCircle(doomAim, doomRadius), doomDetonateAt - now);
            if (doomCircleFx == 0)
            {
                await Shield(player, false);
                await OnIntermissionAborted(player);
                return;
            }
            await LinkDoomBeam(player);
            nextBeamFlash = beamLoopAt = now + 0.333;
            foreach (var peer in Present()) await GrowDoomCircle(peer, DoomElapsed(now));
        }
        if (doomCircleFx == 0) return;
        if (doomBeamFx != 0 && now >= beamLoopAt)
        {
            // focus_beam.ao opens with start. Its sustained lightning and core live in loop.
            beamLoopAt = double.PositiveInfinity;
            await SendVisual(Present(), peer => SendWorldRecord(peer, doomBeamFx,
                InstanceProtocol.AnimationUpdate(doomBeamFx, 0, 1), null));
        }
        if (now >= mavenCueAt)
        {
            mavenCueAt = double.PositiveInfinity;
            await Voice(12944, MavenSpeaker); // Energise the spheres!
        }
        // Both difficulties call out ten seconds into an unfinished Doom.
        if (now >= consumeCueAt)
        {
            consumeCueAt = double.PositiveInfinity;
            await EaterVoice(13061); // Consume!
        }
        if (now >= nextDoomPulse) await DoomPulse(player, watchers, now);
        await FaceDoom(Stage(player), now);
        // A star needs 3.655 seconds to hit. Start at 4, 9 and 14 seconds,
        // skipping missed waves on late ticks.
        double elapsed = now - (doomDetonateAt - DoomDuration);
        int wave = elapsed >= 14 ? 3 : elapsed >= 9 ? 2 : elapsed >= 4 ? 1 : 0;
        if (wave > doomStarWave && IsUber(player) && now + FloorHit < doomDetonateAt)
        {
            doomStarWave = wave;
            // Only the laser follows its target. The six slams converge on
            // the arena centre while the party energises the spheres.
            QueueDoomStar(player, Stage(player), now);
        }
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        nextDoomAt = AreaTime(player) + DoomInterval;
        await ClearDoomPhase(player);
        await PlayBossClip(StaggerClip);
    }

    protected override void OnStop()
    {
        if (uberArena) StopStalkers();
        lock (players)
        {
            fallen.Clear();
            finale = null;
            spentMarkers = [];
            doomPhase = false;
            doomTarget = null;
            doomExpires.Clear();
            // A tick can still be enumerating these across a send. Detach the lists
            // without invalidating its enumerators. Stop already retired their ids.
            drownOrbs = [];
            spheres = [];
        }
    }

    protected override async Task OnCleanup(Player player)
    {
        await drowning.Clear(id);
        await ClearDoomPhase(player);
        if (uberArena) await ClearStalkers();
        foreach (var orb in drownOrbs.ToArray()) await RemoveEffect(orb.Fx);
        drownOrbs.Clear();
    }
}

/// <summary>
/// The Searing Exarch (<c>CleansingBoss</c> in <c>MapWorldsPrimordialBoss3</c>): Incineration flame wave, Annihilation
/// slam, Searing Runes ground hazards, and the Rolling Meteor (ball) intermission phase with guaranteed navigable safe lanes.
/// </summary>
sealed class SearingExarchFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/cleansingfire/ao/";
    const string FlameWallArt = Art + "flame_wall.ao";
    const string LanternExplodeArt = Art + "lantern_explode.ao";
    internal const string SnakeRuneArt = Art + "snake_rune.ao";
    const string MeteorBallArt = Art + "bug_proj_01.ao";
    const string MeteorImpactArt = Art + "bug_impact.ao";
    const string ArenaGlowArt = Art + "arena_glow.ao";
    const string TeleportArt = Art + "teleport.ao";

    protected override string Name => "[SearingExarch]";
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => ArenaGlowArt;
    protected override string ShieldOffArt => TeleportArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextIncinerate, nextAnnihilation, nextRunes, nextDashSlash, nextChase;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    readonly List<((int X, int Y) Where, uint Fx, double Until)> runes = [];
    ((int X, int Y) Where, MonsterAttack Attack, double At)? lantern;
    double nextRuneTick;
    readonly Dictionary<Player, ArenaHazards.Exposure> runeExposure = [];
    MovingFlameWall? flameWall;
    double nextWallStep;

    sealed class MovingFlameWall((int X, int Y) origin, (int X, int Y) direction, double createAt)
    {
        public (int X, int Y) Origin { get; } = origin;
        public (int X, int Y) Direction { get; } = direction;
        public double CreateAt { get; } = createAt;
        public double PushAt { get; set; }
        public uint EffectId { get; set; }
        public bool Created { get; set; }
        public HashSet<Player> Contacts { get; } = [];
    }

    // Rolling Meteor (ball) phase with navigable lanes.
    bool meteorPhase;
    int meteorWave;
    double nextWaveAt, nextBallStep;
    readonly List<RollingBall> balls = [];
    sealed class RollingBall(uint fx, double x, double y, double vx, double vy, double ends)
    {
        public uint Fx = fx;
        public double X = x, Y = y, Vx = vx, Vy = vy, Ends = ends;
    }

    protected override async Task Ticks(Player player, double now)
    {
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.8, 1.4f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }

        if (lantern is { } explosion && now >= explosion.At)
        {
            lantern = null;
            const double radius = 13;
            await Effect(player, explosion.Where, LanternExplodeArt, 1.8, 1.4f);
            foreach (var peer in Watchers())
            {
                double distance = Distance(peer.Walk.Position(now), explosion.Where);
                if (distance > radius) continue;
                var attack = explosion.Attack;
                if (distance <= radius / 3)
                    attack = attack with { Damage = attack.Damage.Scale(1 + attack.DamageMoreAtAreaCentre / 100.0) };
                await Hit(peer, attack, explosion.Where);
            }
        }

        foreach (var rune in runes.Where(r => r.Until <= now).ToArray())
        {
            runes.Remove(rune);
            await RemoveEffect(rune.Fx);
        }
        bool runeTickDue = now >= nextRuneTick;
        if (runeTickDue) nextRuneTick = now + 0.5;
        foreach (var peer in Present())
        {
            bool inside = peer.PlayerLife > 0 && !InGracePeriod(peer) && InsideRune(peer.Walk.Position(now));
            await UpdateRune(peer, id, inside, now, runeTickDue);
            if (!inside) runeExposure.Remove(peer);
            if (inside && runeTickDue)
            {
                if (!runeExposure.TryGetValue(peer, out var exposure)) runeExposure[peer] = exposure = new();
                double firePerSecond = Attack(player, AtlasBosses.ExarchFireWallEffect).Damage.MaxTotal * 0.43;
                await DamageOverTime(peer, exposure, DamagePacket.Of(DamageType.Fire, new(firePerSecond, firePerSecond)), now, InsideRune);
            }
        }

        if (flameWall is { } wall && now >= wall.CreateAt)
            await StepFlameWall(player, wall, now);

        // Step active Rolling Meteors across the arena.
        if (balls.Count > 0 && now >= nextBallStep)
        {
            nextBallStep = now + 0.35;
            var meteorAttack = Attack(player, AtlasBosses.ExarchBugMortarEffect);
            var hitAttack = meteorAttack with { Damage = meteorAttack.Damage.Scale(1.45) };
            foreach (var ball in balls.ToArray())
            {
                if (now >= ball.Ends)
                {
                    balls.Remove(ball);
                    await RemoveEffect(ball.Fx);
                    continue;
                }
                ball.X += ball.Vx * 0.35;
                ball.Y += ball.Vy * 0.35;
                var cell = ((int)Math.Round(ball.X), (int)Math.Round(ball.Y));
                await RemoveEffect(ball.Fx);
                ball.Fx = await Effect(player, cell, MeteorBallArt, 0.7, 1.35f);
                foreach (var peer in Watchers())
                {
                    if (Distance(peer.Walk.Position(now), cell) <= 5.5)
                    {
                        balls.Remove(ball);
                        await RemoveEffect(ball.Fx);
                        await Effect(player, cell, MeteorImpactArt, 1.4, 1.4f);
                        await Hit(peer, hitAttack, cell);
                        break;
                    }
                }
            }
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
        if (now >= nextIncinerate && distance <= 50 && flameWall is null)
        {
            nextIncinerate = now + 10;
            var summon = Attack(player, AtlasBosses.ExarchSummonFlameWallEffect);
            SwingWith(target, summon with { NoContact = true }, AtlasBosses.ExarchSummonFlameWallEffect);
            var origin = player.Layout.Near(ArenaHazards.Toward(pos, playerAt, 25));
            var direction = (playerAt.X - pos.X, playerAt.Y - pos.Y);
            flameWall = new(origin, direction == (0, 0) ? (0, -1) : direction, now + summon.Seconds);
            return;
        }
        if (now >= nextAnnihilation && distance <= 40)
        {
            nextAnnihilation = now + 15;
            int explosion = MapRunOf(player) is { Area.Level: >= 85 } or { ItemRow: 4185 }
                ? AtlasBosses.ExarchLanternExplosionUberEffect : AtlasBosses.ExarchLanternExplosionEffect;
            var slam = Attack(player, explosion);
            var windup = Attack(player, AtlasBosses.ExarchMurderLanternCastEffect);
            SwingWith(target, windup with { NoContact = true }, AtlasBosses.ExarchMurderLanternCastEffect);
            await Effect(player, playerAt, ArenaGlowArt, 1.8, 1.6f);
            int centreMore = ArenaHazards.Stat(player, explosion, boss.Level,
                Stat.VollSlamDamagePlusPctFinalAtCentre);
            lantern = (playerAt, slam with
            {
                DamageMoreAtAreaCentre = centreMore,
                CannotBeBlockedDodgedOrSuppressed = ArenaHazards.Stat(player, explosion, boss.Level,
                    Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0,
            }, now + 1.6);
            return;
        }
        if (now >= nextRunes && runes.Count < 8)
        {
            nextRunes = now + 12;
            for (int i = 0; i < 3; i++)
            {
                double a = AreaRng(player).NextDouble() * Math.Tau;
                var at = player.Layout.Near((playerAt.X + (int)(Math.Cos(a) * 12), playerAt.Y + (int)(Math.Sin(a) * 12)));
                uint fx = await Effect(player, at, SnakeRuneArt, 14, 1.2f);
                runes.Add((at, fx, now + 14));
            }
            return;
        }
        if (now >= nextDashSlash && distance is > 14 and < 55)
        {
            nextDashSlash = now + 13;
            Swing(player, AtlasBosses.ExarchDashSlashCastEffect);
            var to = player.Layout.Near(playerAt);
            await Teleport(player, to, now);
            var slash = Attack(player, AtlasBosses.ExarchDashSlashEffect);
            pending.Add((now + 0.65, to, 9, slash, FlameWallArt));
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

    internal static async Task UpdateRune(Player peer, uint id, bool inside, double now, bool runeTickDue)
    {
        var state = AtlasBosses.EffectsOf(peer);
        bool entered = inside && !state.OnSearingRune;
        bool statsChanged = inside != state.OnSearingRune;
        if (statsChanged)
        {
            state.OnSearingRune = inside;
            if (inside) peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ExarchSearingRuneRow, id));
            else peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ExarchSearingRuneRow, id);
        }
        if (inside)
        {
            statsChanged |= state.SearingRuneUntil <= now;
            state.SearingRuneUntil = now + 8;
            if (entered || runeTickDue)
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ExarchCauterisedRow, id, U68: Buff.Seconds(8)));
        }
        else if (state.SearingRuneUntil > 0 && now >= state.SearingRuneUntil)
        {
            state.SearingRuneUntil = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ExarchCauterisedRow, id);
            statsChanged = true;
        }
        if (statsChanged) await RefreshPlayerStats(peer);
    }

    bool InsideRune((int X, int Y) at) => runes.Any(rune => Distance(at, rune.Where) <= 6);

    async Task StepFlameWall(Player player, MovingFlameWall wall, double now)
    {
        if (now < nextWallStep) return;
        nextWallStep = now + 0.2;
        if (!wall.Created)
        {
            wall.Created = true;
            wall.EffectId = await Effect(player, wall.Origin, FlameWallArt, 6);
        }
        if (wall.PushAt == 0 && (IsShielding || now < wall.CreateAt + 0.8))
            return;
        if (wall.PushAt == 0)
        {
            var push = Attack(player, AtlasBosses.ExarchPushFlameWallEffect);
            var target = Watchers().MinBy(peer => Distance(wall.Origin, peer.Walk.Position(now)));
            if (target is null)
            {
                await RemoveEffect(wall.EffectId);
                flameWall = null;
                return;
            }
            SwingWith(target, push with { NoContact = true }, AtlasBosses.ExarchPushFlameWallEffect);
            wall.PushAt = now + push.Seconds;
        }
        if (now < wall.PushAt) return;
        double elapsed = now - wall.PushAt;
        await RemoveEffect(wall.EffectId);
        if (elapsed >= 3)
        {
            flameWall = null;
            return;
        }
        double length = Distance((0, 0), wall.Direction);
        double ux = wall.Direction.X / length, uy = wall.Direction.Y / length;
        var centre = ((int)Math.Round(wall.Origin.X + ux * elapsed * 12),
            (int)Math.Round(wall.Origin.Y + uy * elapsed * 12));
        wall.EffectId = await Effect(player, centre, FlameWallArt, 0.5);
        var attack = Attack(player, AtlasBosses.ExarchFireWallEffect);
        foreach (var peer in Watchers())
        {
            var at = peer.Walk.Position(now);
            int x = at.X - centre.Item1, y = at.Y - centre.Item2;
            if (Math.Abs(x * ux + y * uy) <= 3 && Math.Abs(x * uy - y * ux) <= 14 && wall.Contacts.Add(peer))
                await Hit(peer, attack, centre);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!meteorPhase)
        {
            meteorPhase = true;
            meteorWave = 0;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            await Announce("CLEANSING FIRE! Dodge through the safe lanes between the Rolling Meteors!");
            Swing(player, AtlasBosses.ExarchBugBarrageCastEffect);
            nextWaveAt = now + 1.2;
            busyUntil = now + 1.5;
            return;
        }

        if (now < nextWaveAt) return;
        if (meteorWave >= 4 && balls.Count == 0)
        {
            meteorPhase = false;
            await Shield(player, false);
            EndIntermission();
            nextIncinerate = now + 3;
            busyUntil = now + 1.2;
            return;
        }

        if (meteorWave < 4)
        {
            meteorWave++;
            await SpawnMeteorWave(player, now, horizontal: meteorWave % 2 == 1);
            nextWaveAt = now + 3.0;
            busyUntil = now + 2.5;
        }
    }

    async Task SpawnMeteorWave(Player player, double now, bool horizontal)
    {
        var centre = Stage(player);
        // 7 lanes spaced 9 cells apart; leave 2 guaranteed navigable safe lanes so the player always has clear paths!
        const int lanes = 7;
        int gap1 = AreaRng(player).Next(lanes);
        int gap2 = (gap1 + 2 + AreaRng(player).Next(lanes - 3)) % lanes;
        double speed = 15.0; // cells per second across the 64-cell span
        for (int i = 0; i < lanes; i++)
        {
            if (i == gap1 || i == gap2) continue;
            int offset = (i - lanes / 2) * 9;
            double sx = horizontal ? centre.X - 32 : centre.X + offset;
            double sy = horizontal ? centre.Y + offset : centre.Y - 32;
            double vx = horizontal ? speed : 0;
            double vy = horizontal ? 0 : speed;
            uint fx = await Effect(player, ((int)sx, (int)sy), MeteorBallArt, 1.0, 1.35f);
            balls.Add(new RollingBall(fx, sx, sy, vx, vy, now + 4.4));
        }
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        meteorPhase = false;
        meteorWave = 0;
        foreach (var ball in balls.ToArray()) await RemoveEffect(ball.Fx);
        balls.Clear();
    }

    protected override async Task OnCleanup(Player player)
    {
        if (flameWall is { } wall)
        {
            if (wall.EffectId != 0) await RemoveEffect(wall.EffectId);
            flameWall = null;
        }
        foreach (var rune in runes.ToArray()) await RemoveEffect(rune.Fx);
        runes.Clear();
        runeExposure.Clear();
        foreach (var ball in balls.ToArray()) await RemoveEffect(ball.Fx);
        balls.Clear();
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            st.OnSearingRune = false;
            st.SearingRuneUntil = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ExarchSearingRuneRow, id);
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ExarchCauterisedRow, id);
            await RefreshPlayerStats(peer);
        }
    }
}
