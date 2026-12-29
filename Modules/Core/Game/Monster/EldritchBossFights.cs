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
/// The Eater of Worlds (<c>ConsumeBoss</c> in <c>MapWorldsPrimordialBoss4</c>): Hunger beam, tentacle slams, chasing
/// drown orbs, and the Inescapable Doom energized sphere phase (walk onto all spheres to disarm before detonation).
/// </summary>
internal sealed class EaterOfWorldsFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/thetangle/ao/";
    const string BeamBlastArt = Art + "beam_blast.ao";
    const string FocusBeamArt = Art + "focus_beam.ao";
    const string FusionChargeArt = Art + "fusion_charge_beam.ao";
    const string FusionExplodeArt = Art + "fusion_beam_explode.ao";
    const string EnergizedOrbArt = Art + "mega_beam_orb.ao";
    const string ChasingOrbArt = Art + "chasing_orb.ao";
    internal const string DrownArt = ChasingOrbArt;
    const string SlamArt = Art + "slam.ao";
    const string TentacleHoleArt = Art + "tentacle_hole.ao";
    const string TeleportInArt = Art + "teleport_in.ao";
    const string TeleportOutArt = Art + "teleport_out.ao";

    protected override string Name => "[EaterOfWorlds]";
    protected override ushort ImmunityRow => AtlasBosses.ElderImmunityRow;
    protected override string ShieldArt => FusionChargeArt;
    protected override string ShieldOffArt => TeleportInArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextBeam, nextTentacles, nextDashSlam, nextDrownOrb, nextChase;
    double nextDrownTick;
    readonly List<(double At, (int X, int Y) Where, MonsterAttack Attack)> tentacleEmerges = [];
    int tentaclePattern;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    // Chasing drown orbs.
    readonly List<DrownOrb> drownOrbs = [];
    sealed class DrownOrb(uint fx, (int X, int Y) at, double ends)
    {
        public uint Fx = fx;
        public (int X, int Y) At = at;
        public double Ends = ends;
        public double NextMove;
    }

    // Inescapable Doom energized sphere intermission.
    bool doomPhase;
    double doomDetonateAt, nextDoomPulse;
    (int X, int Y) doomOrigin;
    Player? doomTarget;
    uint doomBeamFx;
    readonly Dictionary<Player, int> doomStacks = [];
    readonly List<(uint Fx, (int X, int Y) At)> spheres = [];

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

        foreach (var tentacle in tentacleEmerges.Where(tentacle => tentacle.At <= now).ToArray())
        {
            tentacleEmerges.Remove(tentacle);
            await Effect(player, tentacle.Where, TentacleHoleArt, 1.6);
            pending.Add((now + 0.85, tentacle.Where, 6, tentacle.Attack, SlamArt));
        }

        if (doomPhase && now >= nextDoomPulse && now < doomDetonateAt)
            await DoomPulse(player, now);

        // Advance chasing drown orbs and track Drowning debuff independently per player.
        foreach (var orb in drownOrbs.ToArray())
        {
            if (orb.Ends <= now)
            {
                drownOrbs.Remove(orb);
                await RemoveEffect(orb.Fx);
                continue;
            }
            var target = Watchers().MinBy(p => Distance(orb.At, p.Walk.Position(now)));
            if (target is null) continue;
            if (now >= orb.NextMove)
            {
                orb.NextMove = now + DrownOrbs.ChaseInterval;
                orb.At = DrownOrbs.Chase(player, orb.At, target.Walk.Position(now));
                await RemoveEffect(orb.Fx);
                orb.Fx = await Effect(player, orb.At, ChasingOrbArt, Math.Max(0.8, orb.Ends - now), DrownOrbs.Scale);
            }
        }
        MonsterAttack? drownTick = null;
        // The drown hit ticks like the other ground degens (0.6 s), not every frame.
        bool drownTickDue = now >= nextDrownTick;
        foreach (var peer in Present())
        {
            var touching = peer.PlayerLife > 0
                ? drownOrbs.FirstOrDefault(orb => DrownOrbs.Touches(peer.Walk.Position(now), orb.At))
                : null;
            if (touching is not null)
            {
                await DrownOrbs.Touch(peer, id);
                if (drownTickDue)
                {
                    drownTick ??= Attack(player, AtlasBosses.EaterSlamEffect) with { Damage = Attack(player, AtlasBosses.EaterSlamEffect).Damage.Scale(0.25) };
                    await Hit(peer, drownTick, touching.At);
                }
            }
            else await DrownOrbs.Release(peer);
        }
        if (drownTick is not null) nextDrownTick = now + DrownOrbs.HitInterval;
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);
        double distance = Distance(pos, playerAt);

        if (distance <= Math.Min(18, Variety.AttackRange) && now >= nextMelee)
        {
            nextMelee = now + Variety.AttackMs / 1000.0 + 0.35;
            Swing(player, AtlasBosses.UniqueMeleeEffect);
            return;
        }
        if (now >= nextBeam && distance <= 65)
        {
            nextBeam = now + 11;
            var beam = Attack(player, AtlasBosses.EaterDisintegrateBeamEffect);
            Swing(player, AtlasBosses.EaterDisintegrateBeamEffect);
            await Effect(player, pos, FocusBeamArt, 2.2, 1.5f);
            await Effect(player, playerAt, BeamBlastArt, 2.2, 1.4f);
            pending.Add((now + 1.1, playerAt, 10, beam with { Damage = beam.Damage.Scale(1.35) }, BeamBlastArt));
            return;
        }
        if (now >= nextTentacles)
        {
            nextTentacles = now + 13;
            QueueTentacleWaves(player, target, pos, playerAt, now);
            return;
        }
        if (now >= nextDashSlam && distance is > 16 and < 65)
        {
            nextDashSlam = now + 15;
            await Effect(player, pos, TeleportOutArt, 1.0);
            Swing(player, AtlasBosses.EaterDashSlamCastEffect);
            var to = player.Layout.Near(playerAt);
            await Teleport(player, to, now);
            await Effect(player, to, TeleportInArt, 1.0);
            var dashSlam = Attack(player, AtlasBosses.EaterDashSlamEffect);
            pending.Add((now + 0.85, to, 11, dashSlam with { Damage = dashSlam.Damage.Scale(1.3) }, SlamArt));
            return;
        }
        if (now >= nextDrownOrb && drownOrbs.Count < 2)
        {
            nextDrownOrb = now + 16;
            var orbAt = player.Layout.Near((pos.X + (playerAt.X - pos.X) / 2, pos.Y + (playerAt.Y - pos.Y) / 2));
            uint fx = await Effect(player, orbAt, DrownArt, 10, 1.2f);
            drownOrbs.Add(new DrownOrb(fx, orbAt, now + 10));
            return;
        }
        if (distance > 18 && now >= nextChase)
        {
            nextChase = now + 0.75;
            double fraction = Math.Clamp((distance - 15) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    void QueueTentacleWaves(Player player, Player target, (int X, int Y) from, (int X, int Y) at, double now)
    {
        bool uber = MapRunOf(player) is { Area.Level: >= 85 } or { ItemRow: 4184 };
        int effect = uber ? AtlasBosses.EaterTentacleUberEffect : (tentaclePattern++ % 4) switch
        {
            0 => AtlasBosses.EaterTentacleCrossEffect,
            1 => AtlasBosses.EaterTentacleArcEffect,
            2 => AtlasBosses.EaterTentacleCrossAlternateEffect,
            _ => AtlasBosses.EaterTentacleArcAlternateEffect,
        };
        var windup = Attack(player, effect);
        var slam = Attack(player, AtlasBosses.EaterTentacleSlamEffect);
        SwingWith(target, windup with { NoContact = true }, effect);
        double heading = Math.Atan2(at.Y - from.Y, at.X - from.X);
        foreach (var (delay, x, y) in TentacleWaves(effect, heading))
        {
            var cell = (X: at.X + x, Y: at.Y + y);
            var where = player.Layout.Walkable?.Invoke(cell.X, cell.Y) == false ? player.Layout.Near(cell) : cell;
            tentacleEmerges.Add((now + windup.Seconds + delay, where, slam));
        }
    }

    // GeometryTrigger 300/301 have two groups at 100 ms, 303/304 sweep opposite arcs in four groups
    // at 300 ms, and 309 uses six separated pairs. The arena projects those patterns onto walkable cells.
    internal static IEnumerable<(double Delay, int X, int Y)> TentacleWaves(int effect, double heading)
    {
        bool arcs = effect is AtlasBosses.EaterTentacleArcEffect or AtlasBosses.EaterTentacleArcAlternateEffect;
        bool uber = effect == AtlasBosses.EaterTentacleUberEffect;
        bool reverse = effect is AtlasBosses.EaterTentacleCrossAlternateEffect or AtlasBosses.EaterTentacleArcAlternateEffect;
        int waves = uber ? 6 : arcs ? 4 : 2;
        int count = uber ? 2 : arcs ? 6 : 4;
        double interval = uber ? 1 : arcs ? 0.3 : 0.1;
        for (int wave = 0; wave < waves; wave++)
        for (int index = 0; index < count; index++)
        {
            double angle = heading + (arcs
                ? (reverse ? -1 : 1) * (Math.PI / 2 + wave * Math.Tau / 15) + index * Math.PI / count
                : (reverse ? 1 - wave : wave) * Math.PI / 4 + index * Math.Tau / count);
            double distance = arcs ? 16 + wave * 4 : 19;
            double x = uber ? Math.Cos(heading) * (wave * 12 - 30) - Math.Sin(heading) * (index * 14 - 7)
                : Math.Cos(angle) * distance;
            double y = uber ? Math.Sin(heading) * (wave * 12 - 30) + Math.Cos(heading) * (index * 14 - 7)
                : Math.Sin(angle) * distance;
            yield return (wave * interval, (int)Math.Round(x), (int)Math.Round(y));
        }
    }

    async Task DoomPulse(Player player, double now)
    {
        nextDoomPulse = now + 0.5;
        var watchers = Watchers();
        if (doomTarget is null || !watchers.Contains(doomTarget))
            doomTarget = watchers.MinBy(peer => Distance(doomOrigin, peer.Walk.Position(now)));
        if (doomTarget is null) return;
        var aim = doomTarget.Walk.Position(now);
        double dx = aim.X - doomOrigin.X, dy = aim.Y - doomOrigin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return;

        if (doomBeamFx != 0) await RemoveEffect(doomBeamFx);
        doomBeamFx = await Effect(player, aim, FocusBeamArt, 0.7);
        var attack = Attack(player, AtlasBosses.EaterDoomLaserEffect);
        foreach (var peer in watchers)
        {
            if (InGracePeriod(peer)) continue;
            var at = peer.Walk.Position(now);
            double x = at.X - doomOrigin.X, y = at.Y - doomOrigin.Y;
            double along = (x * dx + y * dy) / length;
            if (along < 0 || along > 65 || Math.Abs(x * dy - y * dx) / length > 4) continue;

            int old = doomStacks.GetValueOrDefault(peer);
            int stacks = Math.Min(10, old + 1);
            if (stacks != old)
            {
                doomStacks[peer] = stacks;
                AtlasBosses.EffectsOf(peer).InescapableDoomStacks = stacks;
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.EaterLaserRow, id, Stacks: (ushort)stacks));
                await RefreshPlayerStats(peer);
            }
            await Hit(peer, attack, doomOrigin);
        }
    }

    async Task EndDoomBeam()
    {
        if (doomBeamFx != 0) await RemoveEffect(doomBeamFx);
        doomBeamFx = 0;
        doomTarget = null;
        foreach (var peer in doomStacks.Keys)
        {
            if (!Present().Contains(peer)) continue;
            AtlasBosses.EffectsOf(peer).InescapableDoomStacks = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.EaterLaserRow, id);
            await RefreshPlayerStats(peer);
        }
        doomStacks.Clear();
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!doomPhase)
        {
            doomPhase = true;
            spheres.Clear();
            await Shield(player, true);
            var centre = Stage(player);
            await Teleport(player, centre, now);
            await Announce("INESCAPABLE DOOM! Step into all 6 energized spheres to disarm them before detonation!");
            var laser = Attack(player, AtlasBosses.EaterDoomLaserEffect);
            SwingWith(player, laser with { NoContact = true }, AtlasBosses.EaterDoomLaserEffect);
            doomOrigin = centre;
            nextDoomPulse = now + laser.Seconds;
            for (int i = 0; i < 6; i++)
            {
                double angle = Math.Tau * i / 6;
                var at = player.Layout.Near((centre.X + (int)(Math.Cos(angle) * 24), centre.Y + (int)(Math.Sin(angle) * 24)));
                uint fx = await Effect(player, at, EnergizedOrbArt, 16, 1.4f);
                spheres.Add((fx, at));
            }
            doomDetonateAt = now + 14;
            busyUntil = now + 1.5;
            return;
        }

        // Check if any player steps onto an energized sphere to disarm it.
        foreach (var sphere in spheres.ToArray())
        {
            foreach (var peer in Watchers())
            {
                if (Distance(peer.Walk.Position(now), sphere.At) <= 7.5)
                {
                    spheres.Remove(sphere);
                    await RemoveEffect(sphere.Fx);
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.EaterLivewireRow, id, U68: Buff.Seconds(3)));
                    break;
                }
            }
        }

        if (spheres.Count == 0)
        {
            // All spheres disarmed — interrupt Inescapable Doom!
            doomPhase = false;
            await EndDoomBeam();
            await Shield(player, false);
            Swing(player, AtlasBosses.EaterBonkedEffect);
            EndIntermission();
            nextBeam = now + 4;
            busyUntil = now + 2.5;
            await Announce("All energized spheres disarmed! The Eater of Worlds is staggered!");
            return;
        }

        if (now >= doomDetonateAt)
        {
            int remaining = spheres.Count;
            foreach (var sphere in spheres.ToArray()) await RemoveEffect(sphere.Fx);
            spheres.Clear();
            doomPhase = false;
            await Shield(player, false);
            var centre = Stage(player);
            await Effect(player, centre, FusionExplodeArt, 3.0, 2.5f);
            Swing(player, AtlasBosses.EaterUltimateNukeEffect);
            var nuke = Attack(player, AtlasBosses.EaterUltimateNukeEffect);
            var scaled = nuke with { Damage = nuke.Damage.Scale(1.8 + remaining * 0.35) };
            foreach (var peer in Watchers()) await Hit(peer, scaled, centre);
            await EndDoomBeam();
            EndIntermission();
            nextBeam = now + 3;
            busyUntil = now + 2.0;
        }
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        doomPhase = false;
        await EndDoomBeam();
        foreach (var sphere in spheres.ToArray()) await RemoveEffect(sphere.Fx);
        spheres.Clear();
    }

    protected override async Task OnCleanup(Player player)
    {
        await EndDoomBeam();
        foreach (var sphere in spheres.ToArray()) await RemoveEffect(sphere.Fx);
        spheres.Clear();
        foreach (var orb in drownOrbs.ToArray()) await RemoveEffect(orb.Fx);
        drownOrbs.Clear();
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            st.EaterDrowning = false;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.EaterDrowningRow);
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.EaterLivewireRow);
            await RefreshPlayerStats(peer);
        }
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

    // Rolling Meteor (ball) phase: each intermission releases the lines of its CleansingFireWall row.
    bool meteorPhase;
    int wallLines, wallProjectiles, wallDestroyed, linesReleased;
    double lineDelay, moveDelay, nextLineAt;
    readonly List<RollingBall> balls = [];
    // A meteor is the client's own projectile of the CleansingFireWall row, which the client flies at the row's speed.
    const double MeteorSpan = 64, MeteorReach = 5.5;
    static readonly double MeteorSpeed =
        ProjectileSpeed.CellsPerSecond(AtlasBosses.ExarchFireWallShot.Speed, _ => 0, _ => 0);
    // Meteors of one line share Struck: projectiles of one cast do not shotgun.
    sealed class RollingBall(uint orb, double x, double y, double vx, double vy, double starts, HashSet<Player> struck)
    {
        public readonly uint Id = orb;
        public readonly double FromX = x, FromY = y;
        public double X = x, Y = y, Vx = vx, Vy = vy, Starts = starts;
        public (int X, int Y) End => ((int)Math.Round(FromX + Vx * MeteorSpan / MeteorSpeed),
            (int)Math.Round(FromY + Vy * MeteorSpan / MeteorSpeed));
        // When the move left for the clients: their flight and the hit test run from the same instant.
        public double? MovedAt;
        public HashSet<Player> Struck = struck;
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
        if (balls.Count > 0) await StepMeteors(player, now);
    }

    async Task StepMeteors(Player player, double now)
    {
        var watchers = Watchers();
        foreach (var ball in balls.ToArray())
        {
            double lastX = ball.X, lastY = ball.Y;
            bool arrived = false;
            if (ball.MovedAt is double moved)
            {
                double flown = Math.Min(now - moved, MeteorSpan / MeteorSpeed);
                ball.X = ball.FromX + ball.Vx * flown;
                ball.Y = ball.FromY + ball.Vy * flown;
                arrived = now - moved >= MeteorSpan / MeteorSpeed;
            }
            else if (now >= ball.Starts)
            {
                ball.MovedAt = now;
                var move = ProjectileHeight.Terrain.MoveTo(ball.Id, ball.End.X, ball.End.Y,
                    (float)(MeteorSpan / MeteorSpeed));
                await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, ball.Id, move, null));
            }
            foreach (var peer in watchers)
            {
                var at = peer.Walk.Position(now);
                // The whole stretch flown since the last step: a step can be longer than the meteor is wide.
                var (miss, x, y) = MeteorPass(at, lastX, lastY, ball.X, ball.Y);
                // One who cannot be hit neither takes the meteor nor counts as struck: it flies on to those behind.
                // An earlier meteor of this step can have killed one of the watchers, or a send outlasted them.
                if (miss > MeteorReach || peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || peer.Paused
                    || peer.Immune || InGracePeriod(peer) || !ball.Struck.Add(peer)) continue;
                balls.Remove(ball);
                await RemoveEffect(ball.Id);
                var cell = ((int)Math.Round(x), (int)Math.Round(y));
                await Effect(player, cell, MeteorImpactArt, 1.4, 1.4f);
                if (GameServer.Core.Diagnostics.ServerTrace.Combat)
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} meteor 0x{ball.Id:x} hit at {cell} "
                        + $"after {now - ball.MovedAt ?? 0:0.00}s of flight");
                var attack = Attack(player, AtlasBosses.ExarchBugMortarEffect);
                await Hit(peer, attack with { Damage = attack.Damage.Scale(1.45) }, cell);
                break;
            }
            if (arrived && balls.Remove(ball)) await RemoveEffect(ball.Id);
        }
    }

    // How close a meteor flying from one point to the other passed, and where on that stretch.
    internal static (double Miss, double X, double Y) MeteorPass((int X, int Y) at, double fromX, double fromY,
        double toX, double toY)
    {
        double dx = toX - fromX, dy = toY - fromY, length = dx * dx + dy * dy;
        double share = length > 0 ? Math.Clamp(((at.X - fromX) * dx + (at.Y - fromY) * dy) / length, 0, 1) : 0;
        double x = fromX + dx * share, y = fromY + dy * share;
        return (Math.Sqrt((at.X - x) * (at.X - x) + (at.Y - y) * (at.Y - y)), x, y);
    }

    // A meteor's object is one of the fight's effects, so a stop (a module reload) retires it with the others.
    async Task ClearMeteors()
    {
        foreach (var ball in balls.ToArray()) await RemoveEffect(ball.Id);
        balls.Clear();
    }

    // Nothing steps an arena without players: the meteors in it go with its last one, so none sweeps the rest of its
    // flight at once over whoever comes back.
    protected override void OnUnbound(Player player)
    {
        if (players.Count > 0 || balls.Count == 0) return;
        uint[] orbs = [.. balls.Select(ball => ball.Id)];
        balls.Clear();
        effects.RemoveAll(effect => orbs.Contains(effect.Id));
        ArenaHazards.RetireObjects(area, orbs);
    }

    // The join replay is the create and the move from the launch point, so a client that arrives during a flight is
    // put where the meteor is now and given what is left of it.
    protected override Task OnBound(Player player)
    {
        player.Frames.AfterFirstFrame(player, () =>
        {
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) return;
            double now = AreaTime(player);
            foreach (var ball in balls)
            {
                if (ball.MovedAt is not double moved) continue;
                double flown = Math.Min(now - moved, MeteorSpan / MeteorSpeed);
                var stop = ProjectileHeight.Terrain.StopAt(ball.Id, (int)Math.Round(ball.FromX + ball.Vx * flown),
                    (int)Math.Round(ball.FromY + ball.Vy * flown));
                area.Delta.Add(ball.Id, stop, null, only: player);
                area.Delta.Add(ball.Id, ProjectileHeight.Terrain.MoveTo(ball.Id, ball.End.X, ball.End.Y,
                    (float)Math.Max(.05, MeteorSpan / MeteorSpeed - flown)), null, only: player);
            }
        });
        return Task.CompletedTask;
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
            linesReleased = 0;
            // Normal: 12177 / 12178 / 12179 for the three intermissions, uber: 12179 / 12180 / 12181. The uber is
            // the run (as for the Annihilation slam), not the monster's own level.
            bool uber = MapRunOf(player) is { Area.Level: >= 85 } or { ItemRow: 4185 };
            int row = AtlasBosses.ExarchFireWallEffect + (boss.LifePhases?.Completed ?? 0) + (uber ? 2 : 0);
            var stats = GolemData.Skill(Game.SkillsFor(player), row, boss.Level).Stats;
            // Bounded past the rows' own values (8-18 lines of 20, 6-10 destroyed, 0.8-2.5 s apart, 2 s to move):
            // a line needs two places for its spacing and one meteor left.
            wallLines = Math.Clamp(stats.GetValueOrDefault(Stat.BaseSpellRepeatCount), 0, 40);
            wallProjectiles = Math.Clamp(stats.GetValueOrDefault(Stat.NumberOfProjectilesOverride), 2, 64);
            wallDestroyed = Math.Clamp(stats.GetValueOrDefault(Stat.CleansingFireMavenProjectilesToDestroy), 0,
                wallProjectiles - 1);
            lineDelay = Math.Clamp(stats.GetValueOrDefault(Stat.CleansingFireDelayBetweenSpawnsMs), 0, 10_000) / 1000.0;
            moveDelay = Math.Clamp(stats.GetValueOrDefault(Stat.CleansingFireProjectileMoveDelayMs), 0, 10_000)
                / 1000.0;
            await Shield(player, true);
            await Teleport(player, Stage(player), now);
            await Announce("CLEANSING FIRE! Dodge through the safe lanes between the Rolling Meteors!");
            Swing(player, AtlasBosses.ExarchBugBarrageCastEffect);
            nextLineAt = now + 1.2;
            busyUntil = now + 1.5;
            return;
        }

        if (now < nextLineAt) return;
        if (linesReleased < wallLines)
        {
            await SpawnMeteorLine(player, now);
            // Late ticks do not add up over the lines, and lines missed while the fight was not stepped (an empty
            // arena, /ai off) do not come out together.
            nextLineAt = (now - nextLineAt < lineDelay ? nextLineAt : now) + lineDelay;
            return;
        }
        if (balls.Count > 0) return;
        meteorPhase = false;
        await Shield(player, false);
        EndIntermission();
        nextIncinerate = now + 3;
        busyUntil = now + 1.2;
    }

    // The destroyed meteors are adjacent: the first one left out, every place that keeps the gap inside the line.
    internal static int MeteorGap(Random rng, int meteors, int destroyed) => rng.Next(meteors - destroyed + 1);

    async Task SpawnMeteorLine(Player player, double now)
    {
        var centre = Stage(player);
        bool horizontal = ++linesReleased % 2 == 1;
        // The destroyed meteors are adjacent, one gap, drawn anew for each line.
        int gap = MeteorGap(AreaRng(player), wallProjectiles, wallDestroyed);
        var struck = new HashSet<Player>();
        for (int i = 0; i < wallProjectiles; i++)
        {
            if (i >= gap && i < gap + wallDestroyed) continue;
            double offset = -MeteorSpan / 2 + i * MeteorSpan / (wallProjectiles - 1);
            double sx = horizontal ? centre.X - MeteorSpan / 2 : centre.X + offset;
            double sy = horizontal ? centre.Y + offset : centre.Y - MeteorSpan / 2;
            double vx = horizontal ? MeteorSpeed : 0, vy = horizontal ? 0 : MeteorSpeed;
            uint orb = player.TakeObjectId();
            var create = CreateProjectileObject(orb, new ProjectileObject(AtlasBosses.ExarchFireWallShot.Metadata,
                (int)Math.Round(sx), (int)Math.Round(sy), (float)Math.Atan2(vx, -vy), Team: 1));
            balls.Add(new RollingBall(orb, sx, sy, vx, vy, now + moveDelay, struck));
            effects.Add((orb, double.MaxValue));
            await SendToAreaMembers(Present(), peer => SendWorldCreate(peer, orb, () => create,
                still: () => balls.Any(ball => ball.Id == orb), awaitBirth: false));
        }
        if (GameServer.Core.Diagnostics.ServerTrace.Combat)
            Console.WriteLine($"[gateway] {Name} 0x{id:x} meteor line {linesReleased} of {wallLines}: "
                + $"gap {gap}+{wallDestroyed} of {wallProjectiles}");
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        meteorPhase = false;
        await ClearMeteors();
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
        await ClearMeteors();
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
