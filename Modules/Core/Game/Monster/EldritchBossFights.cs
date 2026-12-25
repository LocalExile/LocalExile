using System.Collections.Concurrent;
using GameServer.Core;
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
        Interlocked.Increment(ref peer.ActionCount);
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
        if (pending.Count > 0)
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
    // Searing Rune (REPAIR.md §2.8). Client: CleansingFireCell.ot/.ao is the rune-cell actor (MonsterVarieties 10308
    // UberMapExarchDaemon uses this AO with ModelSizeMultiplier 100 = scale 1.0); its rig.amd lists 0 idle_off,
    // 1 idle_on (loop 1250 ms), 2 off (once 2500 ms), 3 on (once 1250 ms), and an EffectObject only draws once an
    // AnimationId is sent (same as flame_wall.ao / maven_orb.ao). From the 2023-2025 fight videos (BV1fo4y1F7CD,
    // BV1VuJbzBEt7, BV1Lw411t7Ua): each rune is a circular sigil whose damaging region is a square (official forum
    // 3818910) about 1.1-1.7x the player's height. An EffectObject renders AO units 1:1 as world units, so rune_fx.sm
    // bounds +-266.8 units at Scale 1.0 filled ~49 cells (live 2026-12-23 22:50 "too big"), while Scale 0.1 shrank the
    // whole thing to a speck ("too small", 23:04). The visible sigil is ~1/4 of the mesh bounds, so Scale 0.42 gives a
    // ~5-6 cell sigil next to a ~3.2-cell player; the reference videos show isolated disks with wide floor gaps.
    // The current approximation is a sparse broad rectangle: 4 columns x 6 rows normal / 4 columns x 8 rows Uber.
    // It is stamped once on the floor and never chases or moves. Normal 84 unlocks it at 50% life; Uber 85 starts
    // with it.
    internal const string SnakeRuneArt = "Metadata/Monsters/CleansingFireCell/CleansingFireCell.ao";
    internal const uint RuneIdleClip = 1;  // rig.amd idle_on
    internal const uint RuneOnClip = 3;    // rig.amd on
    internal const float RuneScale = 0.42f;
    internal const double RuneSquareHalfCells = 2.45; // half of the 4.9-cell tile, the square damage region
    internal const double ExarchRuneAmbushSeconds = 14; // T17 UberMapExarchDaemon ambush rune (MapSearingRunes.cs)
    // Buff 2063 (Cauterised Flesh): -5% max Fire Res / Travel cooldown recovery -50%, persists 10 s after leaving.
    internal const double ExarchCauterisedSeconds = 10;
    // The live reference is a sparse broad rectangle of independent floor sigils, not a filled carpet or snake.
    const int ExarchRuneRectangleWidth = 4;
    const int ExarchRuneRectangleNormalLength = 6;
    const int ExarchRuneRectangleUberLength = 8; // 4x8 = 32 visible tiles; sparse enough to match video frames
    const double ExarchRuneTilePitchCells = 10.0; // wide gaps between independent floor sigils
    const double ExarchRuneSpawnRadius = 45;      // keep the whole rectangle inside the arena
    const double ExarchRuneUnlockLifeLost = 0.5;  // normal 84 unlocks at 50% life; Uber is active immediately
    const double ExarchRuneTileLifeSeconds = 3600;
    const int ExarchRuneMaxStack = 4;             // overlap damage cap (community: "standing between two or even four")
    // Placeholder LOW: the Fire tick per second has no client table; 0.43 of the flame-wall cast's fire damage per
    // tile.
    internal const double ExarchRuneDpsScaleOfFireWall = 0.43;
    const string MeteorImpactArt = Art + "bug_impact.ao";
    const string ArenaGlowArt = Art + "arena_glow.ao";
    const string TeleportArt = Art + "teleport.ao";

    // Incineration! (REPAIR.md §2.4). Cast 6.0 s / contact 5.112 s / CD 22 s are read-in-build.
    // Hit radius: 7396/7397 `SkillID` 939/949 select GeometryAttack rows 916/926, whose `__col6` is 83. That column is
    // the circle radius in cells (the same field AukunaLightningLine, ExpeditionEgg and HarvestLanternSporeBlast read
    // as
    // the hit radius, and the field live hit/miss distances confirmed for GeometryAttack 425). The earlier 13 came from
    // the generic `__col9`/`__col10` pair 13,13 that most rows carry, and left everyone past a few cells unharmed.
    const double ExarchLanternHitRadius = 83;
    // `voll_slam_damage_+%_final_at_centre` = 300 (x4): the engine's own centre rule is the inner third of the area
    // radius (Monsters.cs AreaHitLocked), which is what DamageMoreAtAreaCentre is scaled by elsewhere.
    const double ExarchLanternCentreRadius = ExarchLanternHitRadius / 3;
    const double ExarchLanternCooldownSeconds = 22;
    const double ExarchLanternContactSeconds = 5.112;
    // 7397 `base_skill_effect_duration = 10000` + 2026-11 breakdown ("leaves ten seconds of fire ground").
    const double ExarchLanternUberFireGroundSeconds = 10;
    // The 10 s fire ground shares the blast's footprint (V3 2026-11-18 "ten seconds lingering fire" schematic:
    // red zone covers the central arena); radius inferred from the same geometry row, DPS/frequency still LOW.
    const double ExarchLanternUberFireGroundRadius = ExarchLanternHitRadius;
    const double ExarchLanternUberFireGroundDpsScale = 0.10; // placeholder: 10%/s of hit max, not established

    // Annihilation! (8250 EASCleansingBossBugBarrage -> 4563 MMSCleansingBossBugBarrage, REPAIR.md §2.3).
    // 8250 is a 4.0 s zero-damage stance whose clip fires `contact` 42 times from 1.500 s every 50 ms (last 3.550 s);
    // each contact launches CleansingBossBugBomb projectiles (4563: 75% phys->fire, 20% ignite, 15% fire pen, speed
    // 750, flight clip 833 ms). 85/Uber row: number_of_projectiles_override 1 -> 3, spread 30 -> 40.
    const double ExarchBarrageCastSeconds = 4.0;
    const double ExarchBarrageFirstContactSeconds = 1.5;
    const double ExarchBarrageContactIntervalSeconds = 0.05;
    const int ExarchBarrageContacts = 42;
    const double ExarchBarrageCooldownSeconds = 10;
    const double ExarchBugBombFlightSeconds = 0.833;
    const double ExarchBugBombBlastRadius = 5.5; // placeholder LOW: bomb AoE radius not in the tables

    // Rolling Meteor phase (CleansingFireWall 1-5, REPAIR.md §2.6). A line = 20 orbs across the arena, 6-10 of them
    // destroyed by the Maven (zap VFX + gap), line spacing/delay/move_delay/repeat from the tier's own stats.
    // Orb radius, spacing, travel half-span and speed are LOW placeholders for live calibration.
    const int ExarchMeteorOrbsPerLine = 20;
    const double ExarchMeteorOrbSpacing = 9;
    const double ExarchMeteorOrbRadius = 5.5;
    const double ExarchMeteorTravelHalf = 95;
    const double ExarchMeteorSpeed = 30; // cells/s (user 2026-12-22: double the old 15)
    const uint MavenOrbIdleClip = 1; // orb_projectile rig.amd: 0 end, 1 idle (2000 ms loop), 2 impact

    // Flame Wall / Push Flame Wall (REPAIR.md §2.5). Times from the client tables and clips:
    // SummonMovingFlameWall 12182 = `summon_flame_wall_01` 2500 ms (contact 1.423 s, CD 15 s);
    // PushMovingFlameWall 12183 = `push_flame_wall_01` 2000 ms (contact 1.161 s, zero damage).
    // The .ot sets the wall's anchor at end_face: GetLocation() + RotateLocation([0, -25]) = 25 cells ahead of facing.
    // Speed/lifetime/band size are not in the tables: they stay explicit LOW placeholders for live calibration.
    const double ExarchFlameWallCooldownSeconds = 15;
    const double ExarchFlameWallSummonSeconds = 2.5;
    const double ExarchFlameWallPushContactSeconds = 1.161;
    const double ExarchFlameWallPlaceDistance = 25;
    const double ExarchFlameWallSpeed = 24;            // cells/s (user 2026-12-22: double the old 12)
    const double ExarchFlameWallMoveSeconds = 3;       // placeholder: 3 s at 24 cells/s = 72 cells
    const double ExarchFlameWallPauseSeconds = 0.5;    // extra stationary beat after push contact before gliding
    const double ExarchFlameWallHalfThickness = 3;     // along the push direction: 7 cells, placeholder
    const double ExarchFlameWallHalfLength = 42;       // across: 84 cells (3x the old 28)
    // The summon clip's only contact (1.423 s) is the wall's first area hit; inferred, switchable if live disagrees.
    const bool ExarchFlameWallContactHits = true;
    // Safety TTL for the wall pieces: the push callback can land later than the nominal schedule, and the pieces
    // must outlive EndAt (the wall is removed explicitly at EndAt; this only stops an early automatic expiry).
    const double ExarchFlameWallSegmentLifeSeconds = 30;

    // Molten Minotaur (REPAIR.md §2.7): SSMUberExarchMinotaur 3628 -> SummonedSpecificMonsters Id 610 ->
    // MonsterVarieties 9550 CleansingFodder2Uber, the level-85 Uber Exarch's only summoned minion. One comes at the
    // start of each Rolling Meteor phase and persists until killed (no rewards, dies with the boss).
    //
    // CleansingFodder2.act / .ao / rig.amd (VaalCultistBeast rig) give three combat loops:
    //  - stance 1: Melee = attack_01 then attack_02 (1666 + 1666 ms) -> two frontal cones (angle 2.3911 rad, length 210
    //    world units), damage windows 0.4432-0.5243 s and (after attack_01) 0.4420-0.5359 s;
    //  - ChangeToStance2 = rage_01 (2333 ms): enrage transition with two `slam` events at 1.7005 / 1.7675 s (Slam
    //    7378, GeometryAttack 922 radius 7); the .ot swaps in the enraged effect pack and only death removes it, so
    //    the enrage is one-way;
    //  - stance 2 (movement_speed 800 vs 200, Run chain_run_01 666 ms loop, Melee rage_attack_01 3133 ms): two quick
    //    cones (Left 0.1892-0.2216 s, Right 0.3904-0.4171 s) then the third hit, the `slam` event at 2.2670 s
    //    (SlamBigUber 7385, GeometryAttack 927 radius 16 x +100% final radius = 32, always hit, cannot be
    //    blocked/dodged/suppressed, +120% final damage), then ~0.87 s recovery to the end of the clip.
    // GrantedEffectsKeys [420,422,7378,7385] -> actor skill slots 0x4000..0x4003. The ordinary AI chases and starts
    // each melee swing on its own clock (kit slots 420/422, Attack.Seconds = the stance's Melee clip length);
    // OwnsMinotaurContact claims that swing's contact so the native single hit lands nothing, and StepMinotaurs lands
    // every cone/slam hit at the .ao times. No .ais ships for the variety, so the enrage trigger below is a
    // placeholder.
    const int ExarchMinotaurMeleeEffect = 420, ExarchMinotaurFireMeleeEffect = 422;
    const int ExarchMinotaurSlamEffect = 7378, ExarchMinotaurSlamBigUberEffect = 7385;
    const ushort ExarchMinotaurSlamSkill = 0x4002, ExarchMinotaurSlamBigSkill = 0x4003;
    const string ExarchMinotaurVariety = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2Uber";
    const int ExarchMinotaurVarietyRow = 9550;
    const string ExarchMinotaurRageAction = "ChangeToStance2";
    // CleansingFodder2.act clips (rig.amd), seconds.
    const double ExarchMinotaurMeleeClip = 3.332;        // stance 1 Melee: attack_01 + attack_02
    const double ExarchMinotaurRageClip = 2.333;         // rage_01 (ChangeToStance2)
    const double ExarchMinotaurRageAttackClip = 3.133;   // stance 2 Melee: rage_attack_01
    // CleansingFodder2.ao event times, seconds from the start of the clip that plays them.
    const double ExarchMinotaurAttack1Hit = 0.5243;      // attack_01 cone Left, window 0.4432-0.5243
    const double ExarchMinotaurAttack2Start = 1.666;     // attack_02 follows attack_01's 1666 ms
    const double ExarchMinotaurAttack2Hit = 0.5359;      // attack_02 cone Right, window 0.4420-0.5359
    const double ExarchMinotaurRageSlam1 = 1.70051, ExarchMinotaurRageSlam2 = 1.76746; // rage_01 slam events
    const double ExarchMinotaurRageSwipe1 = 0.22162, ExarchMinotaurRageSwipe2 = 0.41711; // rage_attack_01 cones
    const double ExarchMinotaurRageAttackSlam = 2.26701; // rage_attack_01 slam event (third hit)
    const double ExarchMinotaurConeAngle = 2.3911, ExarchMinotaurConeUnits = 210; // both cones of every melee pattern
    const double ExarchMinotaurConePad = 2;              // the +2 the native melee contact also allows
    const double ExarchMinotaurRageSpeedScale = 4;       // stance 2 movement_speed 800 vs root 200
    const int ExarchMinotaurEnrageCombos = 1;            // placeholder: enrage after the first stance 1 combo
    const double ExarchMinotaurEnrageTimeout = 8;        // placeholder: or this long after spawning
    const double ExarchMinotaurEnrageRange = 18;         // its MaximumAttackDistance
    const int ExarchMinotaurSlamRadius = 7;              // GeometryAttack 922 `__col6`
    const int ExarchMinotaurSlamBigRadius = 16;          // GeometryAttack 927 `__col6` (x2 from +100% final radius)
    const string ExarchMinotaurSlamArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/"
        + "CleansingFodder_Minions/ao/fodder2_rage_slam.ao";
    const string ExarchMinotaurSlamBigArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/"
        + "CleansingFodder_Minions/ao/fodder2_rage_slam_large.ao";

    protected override string Name => "[SearingExarch]";
    // Retail: logging out during Rolling Meteor usually restarts the phase; do not consume the life threshold when
    // the arena empties mid-phase.
    protected override bool RestartIntermissionWhenAbandoned => true;
    protected override ushort ImmunityRow => AtlasBosses.ShaperImmunityRow;
    protected override string ShieldArt => ArenaGlowArt;
    protected override string ShieldOffArt => TeleportArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextMelee, nextFlameWall, nextAnnihilation, nextBarrage, nextDashSlash, nextChase;
    double barrageStartAt;
    int barrageNext;
    bool barrageActive;
    sealed class BarrageBomb(uint fx, double at, (int X, int Y) where, MonsterAttack attack)
    {
        public uint Fx { get; } = fx;
        public double At { get; } = at;
        public (int X, int Y) Where { get; } = where;
        public MonsterAttack Attack { get; } = attack;
        public int Shot { get; set; }
    }
    readonly List<BarrageBomb> barrageBombs = [];
    readonly List<(double At, (int X, int Y) Where)> barrageImpacts = [];
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    sealed class RuneTile((int X, int Y) where, uint fx, double x, double y)
    {
        public (int X, int Y) Where { get; set; } = where;
        public uint Fx { get; } = fx;
        public double X { get; set; } = x;
        public double Y { get; set; } = y;
    }
    sealed class RuneRectangle(double x, double y, double dx, double dy, int width, int length)
    {
        public double X { get; set; } = x;
        public double Y { get; set; } = y;
        public double Dx { get; set; } = dx;
        public double Dy { get; set; } = dy;
        public int Width { get; } = width;
        public int Length { get; } = length;
        public List<RuneTile> Tiles { get; } = [];
    }
    readonly List<RuneTile> runes = [];
    readonly List<RuneRectangle> runeRectangles = [];
    ((int X, int Y) Where, MonsterAttack Attack, double At, bool Uber)? lantern;
    sealed class LanternFireGround((int X, int Y) where, double until, DamagePacket dps)
    {
        public (int X, int Y) Where { get; } = where;
        public double Until { get; } = until;
        public DamagePacket Dps { get; } = dps;
        public double NextTick { get; set; }
        public Dictionary<Player, ArenaHazards.Exposure> Exposure { get; } = [];
    }
    readonly List<LanternFireGround> lanternFires = [];
    double nextRuneTick;
    readonly Dictionary<Player, ArenaHazards.Exposure> runeExposure = [];
    readonly List<FlameWall> flameWalls = [];
    // Bumped whenever in-flight casts must be discarded (intermission start/abort, cleanup): SwingWith's
    // actionStarted callback runs asynchronously and must not re-arm walls/barrage/lantern after that.
    // The SwingWith callback can run on another continuation; it only enqueues onto castCallbacks, and the step loop
    // drains the queue in Ticks so every mutable field below is touched by one loop only.
    int castEpoch;
    readonly ConcurrentQueue<(int Epoch, Action Apply)> castCallbacks = new();
    // Set when the last living player leaves mid-intermission: no Step runs while the arena is empty, so the abort is
    // handled on the first Step after someone returns (restart the same life gate).
    bool abandonedIntermission;

    int CurrentCastEpoch => Volatile.Read(ref castEpoch);

    void QueueCastStarted(int epoch, Action apply)
    {
        if (epoch != CurrentCastEpoch) return;
        castCallbacks.Enqueue((epoch, apply));
    }

    void DrainCastCallbacks()
    {
        while (castCallbacks.TryDequeue(out var callback))
        {
            if (callback.Epoch != CurrentCastEpoch || !Running || boss.Dead || boss.Life == 0) continue;
            callback.Apply();
        }
    }

    void InvalidatePendingActions()
    {
        Interlocked.Increment(ref castEpoch);
        while (castCallbacks.TryDequeue(out _)) { }
        boss.ActionGeneration++;
        ExecutorFor(area).CancelOwned(boss);
    }

    protected override void OnUnbound(Player player)
    {
        if (!meteorPhase) return;
        lock (players)
            if (players.Any(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0)) return;
        abandonedIntermission = true;
    }

    protected override void OnStop()
    {
        Interlocked.Increment(ref castEpoch);
        while (castCallbacks.TryDequeue(out _)) { }
    }

    // The server-owned wall spans 84 cells (half length 42) with 37 flame_wall.ao pieces, keeping the old ~2.33-cell
    // spacing between pieces (the client's own action spawned 13 pieces for a 28-cell wall; the server uses the
    // longer band the fight was tuned around).
    const int ExarchFlameWallSegments = 37;

    sealed class FlameWall((int X, int Y) origin, (int X, int Y) direction, double summonAt)
    {
        public (int X, int Y) Origin { get; } = origin;
        public (int X, int Y) Direction { get; } = direction;
        public double SummonAt { get; } = summonAt;
        // The cast now plays push_flame_wall_01 for the windup too (12182's client action spawns unmanaged static
        // wall nodes that only its variant-3 wire fields move or delete; see 2026-12-22 memory capture), whose only
        // event is contact@1.161 s.
        public double ContactAt { get; } = summonAt + ExarchFlameWallPushContactSeconds;
        // Scheduled from the summon clip's start, so a dropped push order can never strand the wall on the field.
        public double MoveAt { get; set; } = summonAt + ExarchFlameWallSummonSeconds +
            ExarchFlameWallPushContactSeconds + ExarchFlameWallPauseSeconds;
        public double EndAt { get; set; } = summonAt + ExarchFlameWallSummonSeconds + ExarchFlameWallPushContactSeconds
            + ExarchFlameWallPauseSeconds + ExarchFlameWallMoveSeconds;
        public bool Raised { get; set; }
        public bool PushRequested { get; set; }
        public bool MoveSent { get; set; }
        public double NextStep { get; set; }
        public List<uint> Segments { get; } = [];
        public List<(int X, int Y)> SegmentAt { get; } = [];
        public HashSet<Player> Contacts { get; } = [];
    }

    // Rolling Meteor phase (tier-driven CleansingFireWall lines).
    bool meteorPhase;
    int meteorTierEffect, meteorLinesLeft, meteorMavenDestroy, meteorLastDir;
    double nextMeteorLineAt, meteorDelaySeconds, meteorMoveDelaySeconds, nextMeteorStep;
    sealed class MeteorOrb(uint fx, double x, double y, double vx, double vy, double moveAt, double endAt,
        MonsterAttack attack)
    {
        public uint Fx = fx;
        public double X = x, Y = y, Vx = vx, Vy = vy;
        public double MoveAt = moveAt, EndAt = endAt;
        public MonsterAttack Attack = attack;
        public bool MoveSent;
        public HashSet<Player> Hits = [];
    }
    readonly List<MeteorOrb> meteorOrbs = [];
    readonly List<(double At, int Count)> meteorZapTicks = [];
    uint meteorMavenFx, meteorGlowFx;
    (int X, int Y) meteorMavenAt;
    const string MavenModelArt = "Metadata/Monsters/TheCollector/TheCollector.ao";
    const float MavenHeight = -230;       // world units above ground (~21 cells): clearly above the boss, in frame
    readonly List<(uint Id, double Until)> meteorBeams = [];
    double mavenCastUntil;
    // Smooth Maven facing: a slow idle drift plus a capped-rate turn toward the orb she is about to zap
    // (MavenFight's own rotating beams use the slow 0.196 rad/s pace; never restart/spin per packet).
    float mavenYaw, mavenYawTarget;
    double nextMavenYawAt, lastMavenYawStep, mavenHoldYawUntil;
    const float MavenIdleTurnRate = 0.16f;    // rad/s (~39 s per full turn)
    const float MavenTurnRate = 1.6f;         // rad/s cap while aiming at a target
    const float MavenTurnHoldSeconds = 1.2f;
    // TheCollector rig.amd clip indices (0-based): 11 flying_idle_01 (loop), 13 flying_spellcast_projectile_01 (2500
    // ms)
    const uint MavenIdleClip = 11, MavenCastClip = 13;
    // center_rune rig.amd: 0 end, 1 idle (looping), 2 start (833 ms)
    const string ArenaRuneType = "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFireArenaRune";
    byte meteorRuneStateIndex;
    StateMachineData? arenaRuneStates;
    double meteorRuneActivateAt;

    // Molten Minotaurs alive on the field (Uber only): one is added at each Rolling Meteor phase start and stays
    // across phases until killed; the list is the script's handle for their hits, stance change and cleanup.
    enum ExarchMinotaurHitShape { Cone, Slam }
    sealed class ExarchMinotaurHit
    {
        public required double Due { get; init; }
        public required int Effect { get; init; }
        public required ushort SkillId { get; init; }
        public required ExarchMinotaurHitShape Shape { get; init; }
        // Monster cell and aimed cell when the clip began; a cone's wedge is from -from- toward -aim-.
        public required (int X, int Y) From { get; init; }
        public required (int X, int Y) Aim { get; init; }
        // Action generation the hit belongs to: a flinch or a newer order bumps it and the hit is dropped.
        public required int Generation { get; init; }
        public required string Label { get; init; }
    }
    sealed class Minotaur(uint id, double spawnedAt)
    {
        public uint Id { get; } = id;
        public double SpawnedAt { get; } = spawnedAt;
        // SwingOrderedAt of the last AI melee swing this script has read.
        public double SwingSeenAt { get; set; } = double.NaN;
        // Melee combos the AI has started (stance 1 combos feed the enrage trigger).
        public int SwingsDone { get; set; }
        // Start of the ChangeToStance2 (rage_01) clip; 0 outside the transition.
        public double EnrageAt { get; set; }
        // Stance 2 applied (one-way: the .ot keeps the enraged effect pack until death).
        public bool Enraged { get; set; }
        public bool EnrageUnavailable { get; set; }
        public List<ExarchMinotaurHit> Hits { get; } = [];
    }
    readonly List<Minotaur> minotaurs = [];

    protected override async Task Ticks(Player player, double now)
    {
        if (abandonedIntermission)
        {
            abandonedIntermission = false;
            if (meteorPhase || Phases is { Active: true })
            {
                // Retail: logging out during Rolling Meteor usually restarts the phase. Cancel the gate (do not
                // finish it), drop the stale phase effects and let the same threshold open the phase again.
                Phases?.Cancel();
                await TeardownAttackState(player, clearRunes: false);
                Console.WriteLine($"[gateway] {Name} 0x{id:x} RollingMeteor phase abandoned on leave; restarting");
            }
            return;
        }
        DrainCastCallbacks();
        // The Maven stays fixed in mid-air over the arena centre (user, live 2026-12-22): no orbit/glide; only her
        // beams move.
        if (barrageActive)
        {
            while (barrageNext < ExarchBarrageContacts
                && now >= barrageStartAt + ExarchBarrageFirstContactSeconds + ExarchBarrageContactIntervalSeconds *
                    barrageNext)
            {
                await FireBarrageContact(player, now, barrageNext++);
            }
            if (barrageNext >= ExarchBarrageContacts) barrageActive = false;
        }
        if (barrageBombs.Count > 0)
        {
            barrageImpacts.RemoveAll(x => now - x.At > 0.2);
            foreach (var bomb in barrageBombs.Where(b => now >= b.At).ToArray())
            {
                barrageBombs.Remove(bomb);
                await RemoveEffect(bomb.Fx);
                // One impact flash per cluster: 42 contacts x 3 Uber bombs landing on the same player stacked dozens
                // of bug_impact.ao into a screen-filling fireball (live 2026-12-22 21:28). Keep a modest flash,
                // deduplicated within 5 cells / 0.2 s.
                if (!barrageImpacts.Any(x => Distance(x.Where, bomb.Where) <= 5))
                {
                    barrageImpacts.Add((now, bomb.Where));
                    await Effect(player, bomb.Where, MeteorImpactArt, 0.45, 0.55f);
                }
                foreach (var peer in Watchers())
                {
                    var at = peer.Walk.Position(now);
                    double dist = Distance(at, bomb.Where);
                    if (dist > ExarchBugBombBlastRadius) continue;
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} Annihilation hit target=0x{peer.Id:x} shot="
                        + $"{bomb.Shot}"
                        + $" at={at} bomb={bomb.Where} dist={dist:0.0} damage={bomb.Attack.Damage.MaxTotal:0}");
                    await Hit(peer, bomb.Attack, bomb.Where);
                }
            }
        }
        if (pending.Count > 0)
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
            await Effect(player, explosion.Where, LanternExplodeArt, 1.8, 1.4f);
            var watchers = Watchers();
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Incineration blast at {explosion.Where} r="
                + $"{ExarchLanternHitRadius:0}"
                + $" centreR={ExarchLanternCentreRadius:0.0} watchers={watchers.Length}");
            foreach (var peer in watchers)
            {
                double distance = Distance(peer.Walk.Position(now), explosion.Where);
                if (distance > ExarchLanternHitRadius) continue;
                var attack = explosion.Attack;
                bool centre = distance <= ExarchLanternCentreRadius;
                if (centre)
                    attack = attack with { Damage = attack.Damage.Scale(1 + attack.DamageMoreAtAreaCentre / 100.0) };
                Console.WriteLine($"[gateway] {Name} 0x{id:x} Incineration hit target=0x{peer.Id:x} dist={distance:0.0}"
                    + $" centre={centre} damage={attack.Damage.MaxTotal:0}");
                await Hit(peer, attack, explosion.Where);
                if (explosion.Uber && peer.PlayerLife > 0)
                    await ApplyLanternCauterised(peer, now);
            }
            if (explosion.Uber)
            {
                double fireDps = explosion.Attack.Damage.MaxTotal * ExarchLanternUberFireGroundDpsScale;
                if (fireDps > 0)
                {
                    var ground = new LanternFireGround(explosion.Where, now + ExarchLanternUberFireGroundSeconds,
                        DamagePacket.Of(DamageType.Fire, new(fireDps, fireDps))) { NextTick = now + 0.5 };
                    lanternFires.Add(ground);
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} Uber Incineration fire ground "
                        + $"{ExarchLanternUberFireGroundSeconds:0} s"
                        + $" at {ground.Where} ({fireDps:0} fire/s placeholder)");
                }
            }
        }

        // Uber Incineration's lingered fire ground (7397): 10 s, independent of the boss's next action.
        if (lanternFires.Count > 0)
        {
            foreach (var ground in lanternFires.Where(g => now >= g.Until).ToArray())
            {
                lanternFires.Remove(ground);
                ground.Exposure.Clear();
            }
            foreach (var ground in lanternFires)
            {
                if (now < ground.NextTick) continue;
                ground.NextTick = now + 0.5;
                foreach (var peer in Present())
                {
                    if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || InGracePeriod(peer)) continue;
                    if (Distance(peer.Walk.Position(now), ground.Where) > ExarchLanternUberFireGroundRadius)
                    {
                        ground.Exposure.Remove(peer);
                        continue;
                    }
                    if (!ground.Exposure.TryGetValue(peer, out var exposure)) ground.Exposure[peer] = exposure = new();
                    await DamageOverTime(peer, exposure, ground.Dps, now,
                        at => Distance(at, ground.Where) <= ExarchLanternUberFireGroundRadius);
                }
            }
        }

        if (runeRectangles.Count > 0 || IsRuneFloorActive(player)) await StepRuneRectangles(player, now);
        bool runeTickDue = now >= nextRuneTick;
        if (runeTickDue) nextRuneTick = now + 0.5;
        foreach (var peer in Present())
        {
            var runeAt = peer.Walk.Position(now);
            int stack = peer.PlayerLife > 0 && !InGracePeriod(peer) ? RuneTilesAt(runeAt) : 0;
            bool inside = stack > 0;
            var runeState = AtlasBosses.EffectsOf(peer);
            bool wasInside = runeState.OnSearingRune;
            await UpdateRune(peer, id, inside, now, runeTickDue);
            if (inside != wasInside)
            {
                double cauterised = inside ? now + ExarchCauterisedSeconds : runeState.SearingRuneUntil;
                Console.WriteLine($"[gateway] {Name} 0x{id:x} SearingRune target=0x{peer.Id:x}"
                    + $" {(inside ? "entered" : "left")} at={runeAt} stack={stack}"
                    + $" rectangles={runeRectangles.Count} tiles={runes.Count} cauterisedUntil={cauterised:0.###}");
            }
            if (!inside) runeExposure.Remove(peer);
            if (inside && runeTickDue)
            {
                if (!runeExposure.TryGetValue(peer, out var exposure)) runeExposure[peer] = exposure = new();
                double firePerSecond = Attack(player, AtlasBosses.ExarchFireWallEffect).Damage.MaxTotal
                    * ExarchRuneDpsScaleOfFireWall * Math.Min(stack, ExarchRuneMaxStack);
                await DamageOverTime(peer, exposure, DamagePacket.Of(DamageType.Fire, new(firePerSecond, firePerSecond)), now, InsideRune);
            }
        }

        if (flameWalls.Count > 0)
            await StepFlameWalls(player, now);

        if (minotaurs.Count > 0)
            await StepMinotaurs(player, now);

        if (meteorBeams.Count > 0)
        {
            foreach (var b in meteorBeams.Where(x => now >= x.Until).ToArray())
            {
                meteorBeams.Remove(b);
                await RemoveEffect(b.Id);
            }
        }
        if (meteorMavenFx != 0 && meteorPhase)
        {
            double dt = Math.Clamp(now - lastMavenYawStep, 0, 0.5);
            lastMavenYawStep = now;
            if (now < mavenHoldYawUntil)
            {
                float diff = MathF.Atan2(MathF.Sin(mavenYawTarget - mavenYaw), MathF.Cos(mavenYawTarget - mavenYaw));
                float maxStep = MavenTurnRate * (float)dt;
                mavenYaw += Math.Clamp(diff, -maxStep, maxStep);
            }
            else
            {
                mavenYaw += MavenIdleTurnRate * (float)dt;
            }
            if (now >= nextMavenYawAt)
            {
                nextMavenYawAt = now + 0.15;
                float yaw = mavenYaw;
                await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, meteorMavenFx,
                    InstanceProtocol.Orientation(meteorMavenFx, yaw, locked: false), null));
            }
        }
        if (meteorGlowFx != 0 && arenaRuneStates is { } runeStates && meteorRuneActivateAt > 0
            && now >= meteorRuneActivateAt)
        {
            meteorRuneActivateAt = 0;
            byte[] update = InstanceEntities.StateMachineUpdate(meteorGlowFx, meteorRuneStateIndex,
                runeStates.Set("active", 1));
            await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, meteorGlowFx, update, null));
            if (Running) Console.WriteLine($"[gateway] {Name} 0x{id:x} arena rune activated id=0x{meteorGlowFx:x}");
        }
        if (meteorMavenFx != 0 && mavenCastUntil > 0 && now >= mavenCastUntil)
        {
            mavenCastUntil = 0;
            lastMavenYawStep = now;
            nextMavenYawAt = now;
            mavenHoldYawUntil = 0;
            await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, meteorMavenFx,
                InstanceProtocol.AnimationUpdate(meteorMavenFx, 0, MavenIdleClip, 1f), null));
        }
        // The Maven does not sweep around: at each tick she randomly picks a couple of orbs near the centre and
        // fires a point-to-point beam from her palm to each, breaking them (user, live 2026-12-22).
        if (meteorPhase && meteorMavenFx != 0 && meteorZapTicks.Count > 0)
        {
            int zapEpoch = CurrentCastEpoch;
            foreach (var tick in meteorZapTicks.Where(z => now >= z.At).ToArray())
            {
                if (zapEpoch != CurrentCastEpoch || !Running) return;
                meteorZapTicks.Remove(tick);
                if (meteorOrbs.Count == 0) continue;
                var candidates = meteorOrbs.Where(o =>
                {
                    var at = now >= o.MoveAt
                        ? ((int)Math.Round(o.X + o.Vx * (now - o.MoveAt)), (int)Math.Round(o.Y + o.Vy * (now -
                            o.MoveAt)))
                        : ((int)Math.Round(o.X), (int)Math.Round(o.Y));
                    return Distance(at, meteorMavenAt) <= 60;
                }).ToList();
                if (candidates.Count == 0) continue;
                bool zapped = false;
                for (int k = 0; k < tick.Count && candidates.Count > 0; k++)
                {
                    zapped = true;
                    var orb = candidates[AreaRng(player).Next(candidates.Count)];
                    candidates.Remove(orb);
                    meteorOrbs.Remove(orb);
                    var where = (X: (int)Math.Round(orb.X + orb.Vx * Math.Max(0, now - orb.MoveAt)),
                        Y: (int)Math.Round(orb.Y + orb.Vy * Math.Max(0, now - orb.MoveAt)));
                    await RemoveEffect(orb.Fx);
                    if (zapEpoch != CurrentCastEpoch || !Running) return;
                    await Effect(player, where, MeteorImpactArt, 0.55, 0.85f);
                    if (zapEpoch != CurrentCastEpoch || !Running) return;
                    string palm = (k & 1) == 0 ? "R_palm_tips" : "L_palm_tips";
                    uint beamId = player.TakeObjectId();
                    var beam = new BeamEffectObject(meteorMavenAt.X, meteorMavenAt.Y, meteorMavenFx,
                        where.X * BeamEffectObject.WorldPerCell, where.Y * BeamEffectObject.WorldPerCell, 0,
                        BeamRow: 505, StartBone: palm);
                    effects.Add((beamId, AreaTime(player) + 60));
                    await SendToAreaMembers(Present(), peer => SendWorldCreate(peer, beamId,
                        () => InstanceEntities.CreateObject(beamId,
                            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()),
                        still: () => Running, wake: true, awaitBirth: false));
                    if (zapEpoch != CurrentCastEpoch || !Running) return;
                    meteorBeams.Add((beamId, now + 0.14));
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} RollingMeteor maven zap target={where}"
                        + $" from={meteorMavenAt} palm={palm} remainingOrbs={meteorOrbs.Count}");
                }
                if (!zapped) continue;
                // Turn toward the first orb of this batch (Positioned convention: atan2(dx, -dy)).
                var first = meteorOrbs.FirstOrDefault();
                if (first is not null)
                {
                    var fpos = now >= first.MoveAt
                        ? (X: (int)Math.Round(first.X + first.Vx * (now - first.MoveAt)),
                           Y: (int)Math.Round(first.Y + first.Vy * (now - first.MoveAt)))
                        : (X: (int)Math.Round(first.X), Y: (int)Math.Round(first.Y));
                    mavenYawTarget = MathF.Atan2(fpos.X - meteorMavenAt.X, -(fpos.Y - meteorMavenAt.Y));
                    mavenHoldYawUntil = now + MavenTurnHoldSeconds;
                }
                if (meteorMavenFx != 0 && now >= mavenCastUntil)
                {
                    // Maven's arm-cast animation (flying_spellcast_projectile_01, 2500 ms). Only start it when she is
                    // not already casting: restarting it on every 0.2 s batch made the pose jerk in place.
                    await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, meteorMavenFx,
                        InstanceProtocol.AnimationUpdate(meteorMavenFx, 0, MavenCastClip, 1f), null));
                    if (zapEpoch != CurrentCastEpoch || !Running) return;
                    mavenCastUntil = now + 2.5;
                }
            }
        }
        if (meteorOrbs.Count > 0 && now >= nextMeteorStep)
        {
            nextMeteorStep = now + 0.1;
            foreach (var orb in meteorOrbs.ToArray())
            {
                if (now >= orb.EndAt)
                {
                    meteorOrbs.Remove(orb);
                    await RemoveEffect(orb.Fx);
                    continue;
                }
                if (now < orb.MoveAt) continue;
                if (!orb.MoveSent)
                {
                    orb.MoveSent = true;
                    var end = ((int)Math.Round(orb.X + orb.Vx * (orb.EndAt - orb.MoveAt)),
                        (int)Math.Round(orb.Y + orb.Vy * (orb.EndAt - orb.MoveAt)));
                    await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, orb.Fx,
                        InstanceProtocol.MoveTo(orb.Fx, end.Item1, end.Item2,
                            (float)(orb.EndAt - orb.MoveAt), InstanceProtocol.FollowTerrain), null));
                }
                var cell = ((int)Math.Round(orb.X + orb.Vx * (now - orb.MoveAt)),
                    (int)Math.Round(orb.Y + orb.Vy * (now - orb.MoveAt)));
                foreach (var peer in Watchers())
                {
                    if (orb.Hits.Contains(peer)) continue;
                    if (Distance(peer.Walk.Position(now), cell) > ExarchMeteorOrbRadius) continue;
                    orb.Hits.Add(peer);
                    meteorOrbs.Remove(orb);
                    await RemoveEffect(orb.Fx);
                    await Effect(player, cell, MeteorImpactArt, 0.5, 0.7f);
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} RollingMeteor hit target=0x{peer.Id:x} orb={cell}"
                        + $" damage={orb.Attack.Damage.MaxTotal:0} exploded=true");
                    await Hit(peer, orb.Attack, cell);
                    break;
                }
            }
        }
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        // Root the boss from the windup through the push until the wall actually starts advancing (MoveAt): the
        // windup clip is 2.0 s but the push is ordered at +2.5 s, so without this the rotation can squeeze a chase or
        // another cast into the 0.3 s gap and desync the wall (live 2026-12-22). Once the wall moves, the boss is free.
        if (flameWalls.Any(w => !w.PushRequested || now < w.MoveAt)) return;
        // The barrage runs on its own contact clock anchored at `barrageStartAt`; never let a drifted `busyUntil`
        // squeeze another cast into the middle of it.
        if (barrageActive) return;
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
        if (now >= nextFlameWall && distance <= 50)
        {
            nextFlameWall = now + ExarchFlameWallCooldownSeconds;
            // Do NOT cast 12182 SummonMovingFlameWall: its client action (0x1412cfac0) builds its own wall nodes
            // (Metadata/Effects/SleepableEffect, via 0x141494470) when the clip's end_face fires. Only wire variant 3
            // moves them (0x141494020 -> 0x141c4f0f0) and only variant 3/4 destroys them (0x141494940/0x1414943d0);
            // 0x01ab cannot carry the action's fields, so the client stays on variant 0 and every cast leaves a
            // permanent, motionless wall (Frida capture 2026-12-22: 41 SleepableEffect objects still alive, ids
            // 0xc0000072..). The damage-less 12183 clip (push_flame_wall_01) has an empty client action class and
            // leaves no nodes, so the windup uses it too and our own PermanentServerEffect flame_wall.ao (created
            // and destroyed correctly, verified in the same capture) is the only wall visual.
            var summon = Attack(player, AtlasBosses.ExarchPushFlameWallEffect);
            // .ot end_face: GetLocation() + RotateLocation([0, -25]) -> 25 cells ahead along the facing toward the
            // target.
            var origin = player.Layout.Near(ArenaHazards.Toward(pos, playerAt, ExarchFlameWallPlaceDistance));
            var direction = (playerAt.X - pos.X, playerAt.Y - pos.Y);
            if (direction == (0, 0)) direction = (0, -1);
            // Anchor on the real action start so the wall's timeline belongs to its clip, not to rotation time.
            int windupEpoch = CurrentCastEpoch;
            SwingWith(target, summon with { NoContact = true }, AtlasBosses.ExarchPushFlameWallEffect, actionStarted:
                (startedAt, seconds, _, _) => QueueCastStarted(windupEpoch, () =>
                {
                    flameWalls.Add(new FlameWall(origin, direction, startedAt));
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall windup started {startedAt:0.###} s"
                        + $" (clip {seconds:0.###} s) origin={origin} dir={direction}");
                }));
            return;
        }
        if (now >= nextBarrage && distance <= 55)
        {
            nextBarrage = now + ExarchBarrageCastSeconds + ExarchBarrageCooldownSeconds;
            bool uber = IsUberExarchFight(player);
            var cast = Attack(player, AtlasBosses.ExarchBugBarrageCastEffect);
            barrageActive = false;
            barrageNext = 0;
            int barrageEpoch = CurrentCastEpoch;
            SwingWith(target, cast with { NoContact = true }, AtlasBosses.ExarchBugBarrageCastEffect, actionStarted:
                (startedAt, seconds, _, _) => QueueCastStarted(barrageEpoch, () =>
                {
                    barrageStartAt = startedAt;
                    barrageNext = 0;
                    barrageActive = true;
                    double firstContact = startedAt + ExarchBarrageFirstContactSeconds;
                    double lastContact = firstContact
                        + ExarchBarrageContactIntervalSeconds * (ExarchBarrageContacts - 1);
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} Annihilation cast {startedAt:0.###} s"
                        + $" (clip {seconds:0.###} s), {ExarchBarrageContacts} contacts"
                        + $" {firstContact:0.###}-{lastContact:0.###} s uber={uber}");
                }));
            return;
        }
        if (now >= nextAnnihilation && distance <= 40)
        {
            nextAnnihilation = now + ExarchLanternCooldownSeconds;
            bool uber = IsUberExarchFight(player);
            int explosion = uber
                ? AtlasBosses.ExarchLanternExplosionUberEffect : AtlasBosses.ExarchLanternExplosionEffect;
            var slam = Attack(player, explosion);
            // CleansingBoss.act's `lantern_01` already runs on_act_lantern.ao; do not add the unrelated arena rune's
            // arena_glow.ao under the player (REPORT.md §5.5 / §9.3).
            int centreMore = ArenaHazards.Stat(player, explosion, boss.Level,
                Stat.VollSlamDamagePlusPctFinalAtCentre);
            bool unblockable = ArenaHazards.Stat(player, explosion, boss.Level,
                Stat.CannotBeBlockedOrDodgedOrSuppressed) != 0;
            // Contact lands at 5.112 s — `lantern_01`'s only event; CastTime 6000 ms == clip 6000 ms (REPORT §0/§20).
            // Anchor the detonation to the action's real start time on the client (onActionStarted.startedAt), not
            // to this pre-send `now`: if the action waits in the executor / send gate, a now+5.112 timer fires seconds
            // after the animation has already finished. LanternExplodeArt + damage then share the same action time.
            var windup = Attack(player, AtlasBosses.ExarchMurderLanternCastEffect);
            lantern = null;
            int lanternEpoch = CurrentCastEpoch;
            SwingWith(target, windup with { NoContact = true }, AtlasBosses.ExarchMurderLanternCastEffect,
                actionStarted:
                (startedAt, seconds, _, _) => QueueCastStarted(lanternEpoch, () =>
                {
                    double explosionAt = startedAt + ExarchLanternContactSeconds;
                    lantern = (playerAt, slam with
                    {
                        DamageMoreAtAreaCentre = centreMore,
                        CannotBeBlockedDodgedOrSuppressed = unblockable,
                    }, explosionAt, uber);
                    Console.WriteLine($"[gateway] {Name} 0x{id:x} Incineration action started {startedAt:0.###} s"
                        + $" (clip {seconds:0.###} s), explosion at {explosionAt:0.###} s");
                }));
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

    static bool IsUberExarchFight(Player player) =>
        MapRunOf(player) is { Area.Level: >= 85 } or { ItemRow: 4185 };

    /// <summary>Uber Incineration (7397) applies Cauterised Flesh (Buff 2063): -5% max Fire Res and Travel Skill
    /// cooldown recovery -50% for 10 s. The server stats come from <see cref="AtlasBosses.PlayerStats"/> reading
    /// <c>SearingRuneUntil</c>; the buff row carries the client icon. Normal 7396 does not apply it.</summary>
    async Task ApplyLanternCauterised(Player peer, double now)
    {
        var state = AtlasBosses.EffectsOf(peer);
        double until = now + ExarchCauterisedSeconds;
        if (state.SearingRuneUntil >= until) return;
        state.SearingRuneUntil = until;
        peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ExarchCauterisedRow, id,
            U68: Buff.Seconds(ExarchCauterisedSeconds)));
        await RefreshPlayerStats(peer);
    }

    bool IsRuneFloorActive(Player player)
    {
        if (IsUberExarchFight(player)) return true;
        double lost = 1.0 - (double)boss.Life / Math.Max(1u, boss.MaxLife);
        return lost >= ExarchRuneUnlockLifeLost;
    }

    /// <summary>Maintains the single sparse tiled rectangle seen in the live references. It is a rigid 4x6/4x8 set of
    /// independent sigils, stamped once on the floor; there is no head/tail snake and no movement after
    /// creation.</summary>
    async Task StepRuneRectangles(Player player, double now)
    {
        if (meteorPhase || IsShielding) return;
        if (IsRuneFloorActive(player) && runeRectangles.Count == 0)
            await SpawnRuneRectangle(player, now);
    }

    async Task SpawnRuneRectangle(Player player, double now)
    {
        var centre = Stage(player);
        bool uber = IsUberExarchFight(player);
        int length = uber ? ExarchRuneRectangleUberLength : ExarchRuneRectangleNormalLength;
        double angle = AreaRng(player).NextDouble() * Math.Tau;
        double radialX = Math.Cos(angle), radialY = Math.Sin(angle);
        double dx = -radialX, dy = -radialY; // from the rim toward the arena centre
        double px = -dy, py = dx;
        double x = centre.X + radialX * ExarchRuneSpawnRadius;
        double y = centre.Y + radialY * ExarchRuneSpawnRadius;
        var rectangle = new RuneRectangle(x, y, dx, dy, ExarchRuneRectangleWidth, length);
        runeRectangles.Add(rectangle);
        int epoch = CurrentCastEpoch;
        async Task AbortSpawn(uint pending)
        {
            runeRectangles.Remove(rectangle);
            foreach (var done in rectangle.Tiles.ToArray())
            {
                runes.Remove(done);
                await RemoveEffect(done.Fx);
            }
            rectangle.Tiles.Clear();
            if (pending != 0) await RemoveEffect(pending);
        }
        for (int row = 0; row < rectangle.Width; row++)
        for (int col = 0; col < rectangle.Length; col++)
        {
            double across = (row - (rectangle.Width - 1) / 2.0) * ExarchRuneTilePitchCells;
            double along = (col - (rectangle.Length - 1) / 2.0) * ExarchRuneTilePitchCells;
            double tx = x + dx * along + px * across;
            double ty = y + dy * along + py * across;
            var at = player.Layout.Near(((int)Math.Round(tx), (int)Math.Round(ty)));
            uint idle = await Effect(player, at, SnakeRuneArt, ExarchRuneTileLifeSeconds, RuneScale, 0, RuneIdleClip);
            if (epoch != CurrentCastEpoch || !Running)
            {
                await AbortSpawn(idle);
                return;
            }
            await Effect(player, at, SnakeRuneArt, 1.3, RuneScale, 0, RuneOnClip);
            if (epoch != CurrentCastEpoch || !Running)
            {
                await AbortSpawn(idle);
                return;
            }
            var tile = new RuneTile(at, idle, tx, ty);
            rectangle.Tiles.Add(tile);
            runes.Add(tile);
        }
        Console.WriteLine($"[gateway] {Name} 0x{id:x} SearingRune rectangle spawned at=({x:0},{y:0})"
            + $" grid={rectangle.Width}x{rectangle.Length} tiles={rectangle.Tiles.Count} heading="
                + $"{Math.Atan2(dy, dx):0.00} uber={uber}");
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
            // Never shorten a longer Cauterised Flesh (Uber Incineration's 10 s debuff): only extend it.
            double until = now + ExarchCauterisedSeconds;
            bool extended = until > state.SearingRuneUntil;
            statsChanged |= state.SearingRuneUntil <= now;
            if (extended) state.SearingRuneUntil = until;
            if (extended && (entered || runeTickDue))
                peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.ExarchCauterisedRow, id,
                    U68: Buff.Seconds(ExarchCauterisedSeconds)));
        }
        else if (state.SearingRuneUntil > 0 && now >= state.SearingRuneUntil)
        {
            state.SearingRuneUntil = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.ExarchCauterisedRow, id);
            statsChanged = true;
        }
        if (statsChanged) await RefreshPlayerStats(peer);
    }

    bool InsideRune((int X, int Y) at) => runes.Any(rune => OnRuneTile(at, rune.Where));
    int RuneTilesAt((int X, int Y) at)
    {
        int count = 0;
        foreach (var rune in runes) if (OnRuneTile(at, rune.Where)) count++;
        return count;
    }
    // The rune art is a circle but the damaging region is its square bounding tile (official forum 3818910).
    internal static bool OnRuneTile((int X, int Y) at, (int X, int Y) tile) =>
        Math.Abs(at.X - tile.X) <= RuneSquareHalfCells && Math.Abs(at.Y - tile.Y) <= RuneSquareHalfCells;

    async Task FireBarrageContact(Player player, double now, int index)
    {
        var pos = boss.Walk.Position(now);
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var aim = target.Walk.Position(now);
        int count = ArenaHazards.Stat(player, AtlasBosses.ExarchBugMortarEffect, boss.Level,
            Stat.NumberOfProjectilesOverride);
        if (count <= 0) count = 1;
        int spread = Math.Clamp(ArenaHazards.Stat(player, AtlasBosses.ExarchBugMortarEffect, boss.Level,
            Stat.ProjectileSpreadRadius), 0, 150);
        var attack = Attack(player, AtlasBosses.ExarchBugMortarEffect);
        double distance = Distance(pos, aim);
        double nx = distance > 0.001 ? (aim.X - pos.X) / distance : 0;
        double ny = distance > 0.001 ? (aim.Y - pos.Y) / distance : -1;
        int epoch = CurrentCastEpoch;
        for (int i = 0; i < count; i++)
        {
            if (epoch != CurrentCastEpoch || !Running) return;
            double lateral = 0;
            if (count > 1 && spread > 0)
            {
                double angle = (i - (count - 1) / 2.0) / (count - 1) * spread * Math.PI / 180.0;
                lateral = Math.Tan(angle) * distance;
            }
            var at = player.Layout.Near(((int)Math.Round(aim.X - ny * lateral), (int)Math.Round(aim.Y + nx * lateral)));
            string art = Art + $"bug_proj_{1 + (index + i) % 10:00}.ao";
            uint fx = await Effect(player, pos, art, 3, 1.0f);
            if (epoch != CurrentCastEpoch || !Running) return;
            // Glide the bomb to its cell in the projectile's flight clip time (833 ms); impact resolves in Ticks.
            await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, fx,
                InstanceProtocol.MoveTo(fx, at.X, at.Y, (float)ExarchBugBombFlightSeconds,
                    InstanceProtocol.FollowTerrain), null));
            if (epoch != CurrentCastEpoch || !Running) return;
            barrageBombs.Add(new BarrageBomb(fx, now + ExarchBugBombFlightSeconds, at, attack) { Shot = index });
        }
    }

    async Task StepFlameWalls(Player player, double now)
    {
        int stepEpoch = CurrentCastEpoch;
        foreach (var wall in flameWalls.ToArray())
        {
            if (stepEpoch != CurrentCastEpoch || !Running) return;
            // 1) The wall appears at the windup clip's contact (push_flame_wall_01 contact 1.161 s), 25 cells ahead.
            if (!wall.Raised && now >= wall.ContactAt)
            {
                wall.Raised = true;
                double rx = wall.Direction.X, ry = wall.Direction.Y;
                double rlen = Math.Sqrt(rx * rx + ry * ry);
                if (rlen <= 0) { rx = 0; ry = 1; rlen = 1; }
                double ux = rx / rlen, uy = ry / rlen;
                float rotation = FlameWallRotation(wall);
                double spacing = 2 * ExarchFlameWallHalfLength / (ExarchFlameWallSegments - 1);
                for (int i = 0; i < ExarchFlameWallSegments; i++)
                {
                    double off = (i - (ExarchFlameWallSegments - 1) / 2.0) * spacing;
                    var at = ((int)Math.Round(wall.Origin.X - uy * off), (int)Math.Round(wall.Origin.Y + ux * off));
                    // AnimationId 1 = flame_wall.ao's `loop` clip (0 is the rig preset and draws nothing).
                    uint fx = await Effect(player, at, FlameWallArt, ExarchFlameWallSegmentLifeSeconds, 1, rotation, 1);
                    if (stepEpoch != CurrentCastEpoch || !Running || !flameWalls.Contains(wall)) return;
                    wall.Segments.Add(fx);
                    wall.SegmentAt.Add(at);
                }
                Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall raised at {wall.Origin} segments="
                    + $"{wall.Segments.Count}"
                    + $" r={ExarchFlameWallHalfLength:0} (contact {wall.ContactAt:0.###} s)");
                if (ExarchFlameWallContactHits)
                {
                    await FlameWallHit(player, wall, wall.Origin, now, "contact");
                    if (stepEpoch != CurrentCastEpoch || !Running || !flameWalls.Contains(wall)) return;
                }
            }

            // 2) At +2.5 s (0.5 s after the 2.0 s push_flame_wall_01 windup clip), play the push clip again.
            if (!wall.PushRequested && now >= wall.SummonAt + ExarchFlameWallSummonSeconds + 0.02)
            {
                wall.PushRequested = true;
                var target = Watchers().MinBy(p => Distance(wall.Origin, p.Walk.Position(now))) ?? player;
                var push = Attack(player, AtlasBosses.ExarchPushFlameWallEffect);
                int pushEpoch = CurrentCastEpoch;
                SwingWith(target, push with { NoContact = true }, AtlasBosses.ExarchPushFlameWallEffect, actionStarted:
                    (startedAt, seconds, _, _) => QueueCastStarted(pushEpoch, () =>
                    {
                        if (!flameWalls.Contains(wall)) return;
                        // The push clip's only event is contact@1.161 s: the wall starts moving then.
                        wall.MoveAt = startedAt + ExarchFlameWallPushContactSeconds + ExarchFlameWallPauseSeconds;
                        wall.EndAt = wall.MoveAt + ExarchFlameWallMoveSeconds;
                        Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall push started {startedAt:0.###} s"
                            + $" (clip {seconds:0.###} s), wall moves {wall.MoveAt:0.###}-{wall.EndAt:0.###} s");
                    }));
                Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall push ordered at {now:0.###} s");
            }

            if (!wall.PushRequested || now < wall.MoveAt) continue;

            // 3) Sweep from the push contact until EndAt; always remove every segment and the wall at EndAt.
            if (now >= wall.EndAt)
            {
                foreach (var seg in wall.Segments)
                {
                    await RemoveEffect(seg);
                    if (stepEpoch != CurrentCastEpoch || !Running) return;
                }
                wall.Segments.Clear();
                flameWalls.Remove(wall);
                Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall expired at "
                    + $"{FlameWallCentre(wall, ExarchFlameWallMoveSeconds)}");
                continue;
            }
            if (!wall.MoveSent)
            {
                wall.MoveSent = true;
                double rx = wall.Direction.X, ry = wall.Direction.Y;
                double rlen = Math.Sqrt(rx * rx + ry * ry);
                if (rlen <= 0) { rx = 0; ry = 1; rlen = 1; }
                double ux = rx / rlen, uy = ry / rlen;
                int dx = (int)Math.Round(ux * ExarchFlameWallSpeed * ExarchFlameWallMoveSeconds);
                int dy = (int)Math.Round(uy * ExarchFlameWallSpeed * ExarchFlameWallMoveSeconds);
                for (int i = 0; i < wall.Segments.Count; i++)
                {
                    uint seg = wall.Segments[i];
                    var prev = wall.SegmentAt[i];
                    var end = (X: prev.Item1 + dx, Y: prev.Item2 + dy);
                    // One 0x1ba glide per piece for the whole 3 s sweep (24 cells/s) instead of recreating it at 10 Hz.
                    await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, seg,
                        InstanceProtocol.MoveTo(seg, end.X, end.Y, (float)ExarchFlameWallMoveSeconds,
                            InstanceProtocol.FollowTerrain), null));
                    if (stepEpoch != CurrentCastEpoch || !Running || !flameWalls.Contains(wall)) return;
                }
                Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall glides {wall.Segments.Count} segments by ({dx},"
                    + $"{dy})"
                    + $" in {ExarchFlameWallMoveSeconds:0.##} s");
            }
            if (now < wall.NextStep) continue;
            wall.NextStep = now + 0.1;
            var centre = FlameWallCentre(wall, now - wall.MoveAt);
            await FlameWallHit(player, wall, centre, now, "sweep");
            if (stepEpoch != CurrentCastEpoch || !Running || !flameWalls.Contains(wall)) return;
        }
    }

    // Positioned facing convention: atan2(dx, -dy) (0 faces north/-Y, +pi/2 faces east/+X); the wall's long
    // axis is across the push direction.
    static float FlameWallRotation(FlameWall wall)
    {
        double ux = wall.Direction.X, uy = wall.Direction.Y;
        double len = Math.Sqrt(ux * ux + uy * uy);
        if (len <= 0) return 0;
        return (float)Math.Atan2(ux / len, -uy / len);
    }

    static (int X, int Y) FlameWallCentre(FlameWall wall, double elapsed)
    {
        double len = Math.Sqrt((double)wall.Direction.X * wall.Direction.X + (double)wall.Direction.Y *
            wall.Direction.Y);
        if (len <= 0) return wall.Origin;
        double ux = wall.Direction.X / len, uy = wall.Direction.Y / len;
        return ((int)Math.Round(wall.Origin.X + ux * elapsed * ExarchFlameWallSpeed),
            (int)Math.Round(wall.Origin.Y + uy * elapsed * ExarchFlameWallSpeed));
    }

    async Task FlameWallHit(Player player, FlameWall wall, (int X, int Y) centre, double now, string phase)
    {
        double len = Math.Sqrt((double)wall.Direction.X * wall.Direction.X + (double)wall.Direction.Y *
            wall.Direction.Y);
        if (len <= 0) return;
        double ux = wall.Direction.X / len, uy = wall.Direction.Y / len;
        var attack = Attack(player, AtlasBosses.ExarchSummonFlameWallEffect);
        foreach (var peer in Watchers())
        {
            if (wall.Contacts.Contains(peer)) continue;
            var at = peer.Walk.Position(now);
            double x = at.X - centre.X, y = at.Y - centre.Y;
            double along = x * ux + y * uy;
            double perp = -x * uy + y * ux;
            if (Math.Abs(along) > ExarchFlameWallHalfThickness || Math.Abs(perp) > ExarchFlameWallHalfLength) continue;
            wall.Contacts.Add(peer);
            Console.WriteLine($"[gateway] {Name} 0x{id:x} FlameWall hit target=0x{peer.Id:x} phase={phase} at={at}"
                + $" centre={centre} along={along:0.0} perp={perp:0.0} damage={attack.Damage.MaxTotal:0}");
            await Hit(peer, attack, centre);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!meteorPhase)
        {
            meteorPhase = true;
            // The boss hides for the whole phase: stop every pre-intermission cast still in flight so barrage
            // contacts, a half-raised wall or a pending lantern do not fire on top of the Rolling Meteors.
            InvalidatePendingActions();
            barrageActive = false;
            barrageNext = ExarchBarrageContacts;
            lantern = null;
            pending.Clear();
            foreach (var bomb in barrageBombs.ToArray())
            {
                await RemoveEffect(bomb.Fx);
                barrageBombs.Remove(bomb);
            }
            barrageImpacts.Clear();
            foreach (var wall in flameWalls.ToArray())
            {
                foreach (var seg in wall.Segments) await RemoveEffect(seg);
                wall.Segments.Clear();
                flameWalls.Remove(wall);
            }
            bool uber = IsUberExarchFight(player);
            // Tier choice is not established (REPAIR.md §2.6): normal draws 1-3 (8/12/16 lines), Uber draws 3-5
            // (16/17/18 lines) to match "8~16 normal, 16~18 Uber"; logged for live calibration.
            int tier = uber ? 3 + AreaRng(player).Next(3) : 1 + AreaRng(player).Next(3);
            meteorTierEffect = AtlasBosses.ExarchMeteorEffects[tier - 1];
            double delayMs = ArenaHazards.Stat(player, meteorTierEffect, boss.Level,
                Stat.CleansingFireDelayBetweenSpawnsMs);
            int repeat = ArenaHazards.Stat(player, meteorTierEffect, boss.Level, Stat.BaseSpellRepeatCount);
            meteorMavenDestroy = ArenaHazards.Stat(player, meteorTierEffect, boss.Level,
                Stat.CleansingFireMavenProjectilesToDestroy);
            double moveDelayMs = ArenaHazards.Stat(player, meteorTierEffect, boss.Level,
                Stat.CleansingFireProjectileMoveDelayMs);
            meteorDelaySeconds = (delayMs > 0 ? delayMs : 1000) / 1000.0 + 0.25;
            meteorMoveDelaySeconds = (moveDelayMs > 0 ? moveDelayMs : 2000) / 1000.0;
            meteorLinesLeft = repeat > 0 ? repeat : 8;
            meteorLastDir = 0;
            nextMeteorLineAt = now + 1.2;
            await Shield(player, true);
            // The Exarch hides away for the whole Rolling Meteor cast and teleports back afterwards (user, live
            // 2026-12-22): there is no boss at the arena centre during the phase.
            await SetWorldHidden(player, id, boss, true);
            meteorMavenAt = Stage(player);
            // The Maven hovers over the arena centre for the phase (visual-only stand-in, TheCollector.ao model).
            meteorMavenFx = await Effect(player, meteorMavenAt, MavenModelArt, 600, 0.85f, 0, MavenIdleClip,
                MavenHeight);
            mavenCastUntil = 0;
            lastMavenYawStep = now;
            nextMavenYawAt = now;
            mavenHoldYawUntil = 0;
            // The carved floor runes glow red for the whole phase: spawn the real CleansingFireArenaRune object type
            // with its StateMachine active=1 (arena_glow.ao's glow is a skinned .amd animation that only runs through
            // the object type's .ot/StateMachine/Render setup, not as a bare PermanentServerEffect).
            meteorGlowFx = await SpawnArenaRune(player, meteorMavenAt);
            meteorRuneActivateAt = now + 0.25;
            // The Uber Exarch summons one Molten Minotaur at the start of every Rolling Meteor phase (§2.7); it
            // persists across phases until killed. Normal (84) never summons it.
            if (uber) await SummonMinotaur(player, now);
            await Announce("CLEANSING FIRE! Dodge through the safe lanes between the Rolling Meteors!");
            Console.WriteLine($"[gateway] {Name} 0x{id:x} RollingMeteor phase start tier={tier} effect="
                + $"{meteorTierEffect}"
                + $" repeat={meteorLinesLeft} delay={meteorDelaySeconds:0.##}s moveDelay={meteorMoveDelaySeconds:0.##}s"
                + $" mavenDestroy={meteorMavenDestroy} uber={uber}");
            busyUntil = now + 1.5;
            return;
        }

        if (now < nextMeteorLineAt) return;
        if (meteorLinesLeft > 0)
        {
            meteorLinesLeft--;
            await SpawnMeteorLine(player, now);
            nextMeteorLineAt = now + meteorDelaySeconds;
            busyUntil = now + 1.0;
            return;
        }
        if (meteorOrbs.Count == 0)
        {
            meteorPhase = false;
            if (meteorMavenFx != 0)
            {
                await RemoveEffect(meteorMavenFx);
                meteorMavenFx = 0;
            }
            if (meteorGlowFx != 0)
            {
                await RemoveEffect(meteorGlowFx);
                meteorGlowFx = 0;
                meteorRuneActivateAt = 0;
            }
            await Shield(player, false);
            // Teleport back to the centre and reappear where the boss was hidden.
            boss.Walk.Teleport(meteorMavenAt.X, meteorMavenAt.Y, now);
            await SetWorldHidden(player, id, boss, false);
            // Re-send the boss_life_bar/aggro StateMachine state to every viewer: the hidden->shown create alone
            // leaves the client without its boss bar (84 live 2026-12-25).
            foreach (var peer in Present()) await ShowBossLifeBar(id, boss, peer);
            EndIntermission();
            nextFlameWall = now + 3;
            nextBarrage = now + 3;
            nextAnnihilation = now + 3;
            busyUntil = now + 1.2;
        }
    }

    // MonsterKitHooks.ContactOwner: the minotaur's 420/422 swings are the multi-hit combos read from
    // CleansingFodder2.ao; the native single contact lands nothing and StepMinotaurs lands every hit on its own clock.
    internal static bool OwnsMinotaurContact(Player player, uint id, SpawnedMonster monster, MonsterAttack attack) =>
        attack.Effect is ExarchMinotaurMeleeEffect or ExarchMinotaurFireMeleeEffect
        && monster.Variety is { Row: ExarchMinotaurVarietyRow }
        && monster.SwingGeneration is int action && action == monster.ActionGeneration;

    // Molten Minotaur (Uber only, REPAIR.md §2.7). One is summoned at each Rolling Meteor phase start on a living
    // player (ActiveSkills 500 summon_specific_monsters_on_target; the client tables place it there), stays until
    // killed and dies with the Exarch. The ordinary AI chases and starts each melee swing with the two melee kit slots
    // (420/422, alternating physical and 75%-fire); its Attack.Seconds is the stance's Melee clip length, and
    // OwnsMinotaurContact above makes that swing's native contact a no-op so StepMinotaurs lands the cone/slam hits at
    // the .ao times. The slam GEs (7378/7385) never enter the kit: their GrantedEffects.Animation is null and their
    // client clip is the .act Melee pool itself (attack_01/attack_02 in stance 1, rage_attack_01 in stance 2).
    async Task SummonMinotaur(Player player, double now)
    {
        if (Monsters.Find(ExarchMinotaurVariety) is not { Supported: true } variety)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur variety {ExarchMinotaurVariety} unavailable");
            return;
        }
        var full = BossKits.SummonKit(player, variety, boss.Level);
        var kit = full.Where(k => k.Effect is ExarchMinotaurMeleeEffect or ExarchMinotaurFireMeleeEffect)
            .Select((k, i) => k with
            {
                Attack = k.Attack with
                {
                    SkillId = (ushort)(0x4000 + i),
                    Effect = k.Effect,
                    Seconds = ExarchMinotaurMeleeClip,
                },
            }).ToArray();
        if (kit.Length == 0)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur kit empty (SummonKit={full.Count} effects=["
                + $"{string.Join(',', full.Select(k => k.Effect))}])");
            return;
        }
        var targets = Present().Where(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0).ToArray();
        var target = targets.Length > 0 ? targets[AreaRng(player).Next(targets.Length)] : player;
        var at = player.Layout.Near(target.Walk.Position(now));
        var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, 1, 0, true, 1.0, 0)
        {
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
        };
        var area = player.Area;
        bool Current() => MonsterSummonerCurrentLocked(player, id, boss);
        uint spawned = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
            log: false, ownedAdmission: Current, extraKit: kit,
            owned: (_, child) =>
            {
                RegisterMonsterSummonLocked(child, id, boss, summon);
                child.ExpiresAt = double.PositiveInfinity;
                // SpawnMonster seeds a non-kit variety's kit with its default attack (effect 420) and merges extraKit
                // into it, so the 420 slot keeps the seed's attack record. Give every melee slot this script's Effect
                // and clip-length Seconds; the slot's skill id stays as the actor grant was built with it.
                if (child.Kit.Count > 0)
                {
                    var live = child.Kit.Select(k => k.Effect is ExarchMinotaurMeleeEffect or
                        ExarchMinotaurFireMeleeEffect
                        ? k with { Attack = k.Attack with { Effect = k.Effect, Seconds = ExarchMinotaurMeleeClip } }
                        : k).ToArray();
                    var current = child.Attack is { } a && a.Effect is ExarchMinotaurMeleeEffect or
                        ExarchMinotaurFireMeleeEffect
                        ? a with { Effect = a.Effect, Seconds = ExarchMinotaurMeleeClip } : null;
                    child.SetKit(live, current);
                }
            });
        if (spawned == 0)
        {
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur summon failed at={at}");
            return;
        }
        minotaurs.Add(new Minotaur(spawned, now));
        string kitText = area.Monsters.TryGetValue(spawned, out var body)
            ? string.Join(",", body.Kit.Select(k =>
                $"{k.Effect}:0x{k.Attack.SkillId:x4}/{k.Attack.Seconds:0.###}s/{k.Attack.Range:0}"))
            : "";
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur summoned 0x{spawned:x} at={at} level={boss.Level}"
            + $" target=0x{target.Id:x} kit=[{kitText}]");
    }

    async Task StepMinotaurs(Player player, double now)
    {
        var area = player.Area;
        foreach (var mino in minotaurs.ToArray())
        {
            if (!area.Monsters.TryGetValue(mino.Id, out var m) || m.Dead || m.Life == 0)
            {
                minotaurs.Remove(mino);
                mino.Hits.Clear();
                Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur 0x{mino.Id:x} gone");
                continue;
            }
            DetectMinotaurSwing(player, mino, m);
            foreach (var hit in mino.Hits.Where(h => h.Due <= now).OrderBy(h => h.Due).ToArray())
            {
                mino.Hits.Remove(hit);
                await ApplyMinotaurHit(player, mino, m, hit, now);
            }
            if (mino.EnrageAt > 0)
            {
                // rage_01 ends at 2.333 s; switch to stance 2 once its clip and the last slam have played.
                if (mino.Hits.Count == 0 && now >= mino.EnrageAt + ExarchMinotaurRageClip + .05)
                    await FinishMinotaurEnrage(player, mino, m, now);
                continue;
            }
            if (mino.Enraged || mino.EnrageUnavailable) continue;
            // Placeholder trigger (no .ais ships for the variety): enrage after the first stance 1 combo has finished,
            // or after ExarchMinotaurEnrageTimeout seconds, once a living player is within its attack reach and the AI
            // holds no action of its own (no swing, no chase order in flight).
            if (now < m.BusyUntil + .05 || mino.Hits.Count > 0) continue;
            if (mino.SwingsDone < ExarchMinotaurEnrageCombos && now - mino.SpawnedAt < ExarchMinotaurEnrageTimeout)
                continue;
            var from = m.Walk.Position(now);
            Player? target = null;
            double nearest = double.MaxValue;
            foreach (var peer in Present())
            {
                if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0) continue;
                double d = Distance(from, peer.Walk.Position(now));
                if (d < nearest) { nearest = d; target = peer; }
            }
            if (target is null || nearest > ExarchMinotaurEnrageRange) continue;
            await StartMinotaurEnrage(player, mino, m, target, from, now);
        }
    }

    // One new AI melee swing = one combo clip. The hit list is read from the clip that plays it: stance 1 Melee is
    // attack_01 then attack_02 (two cones), stance 2 Melee is rage_attack_01 (two cones then the SlamBigUber slam).
    // Hit times scale with the accepted swing duration so an action-speed change keeps them on the clip's frames.
    void DetectMinotaurSwing(Player player, Minotaur mino, SpawnedMonster m)
    {
        if (m.SwingGeneration is not int gen || gen != m.ActionGeneration) return;
        double start = m.SwingOrderedAt;
        if (!(start > 0) || start == mino.SwingSeenAt) return;
        if (m.Attack is not { } swung) return;
        int effect = swung.Effect ?? 0;
        if (effect is not (ExarchMinotaurMeleeEffect or ExarchMinotaurFireMeleeEffect))
            effect = m.Kit.FirstOrDefault(k => k.Attack.SkillId == swung.SkillId)?.Effect ?? 0;
        if (effect is not (ExarchMinotaurMeleeEffect or ExarchMinotaurFireMeleeEffect))
        {
            mino.SwingSeenAt = start;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur swing 0x{mino.Id:x} unrecognised attack"
                + $" effect={swung.Effect?.ToString() ?? "null"} skill=0x{swung.SkillId:x4} start={start:0.###}");
            return;
        }
        mino.SwingSeenAt = start;
        mino.SwingsDone++;
        var from = m.Walk.Position(start);
        var target = m.Target is { Closed: false, LeavingArea: false, PlayerLife: > 0 } aimed ? aimed
            : Present().Where(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0)
                .OrderBy(p => Distance(from, p.Walk.Position(start))).FirstOrDefault();
        var aim = target?.Walk.Position(start) ?? from;
        double clip = mino.Enraged ? ExarchMinotaurRageAttackClip : ExarchMinotaurMeleeClip;
        double span = m.BusyUntil - player.LockstepActionTail - start;
        double scale = span > .1 && double.IsFinite(span) ? Math.Clamp(span / clip, .25, 3) : 1;
        void Add(double offset, int hitEffect, ushort skillId, ExarchMinotaurHitShape shape, string label) =>
            mino.Hits.Add(new ExarchMinotaurHit
            {
                Due = start + offset * scale,
                Effect = hitEffect,
                SkillId = skillId,
                Shape = shape,
                From = from,
                Aim = aim,
                Generation = gen,
                Label = label,
            });
        if (!mino.Enraged)
        {
            Add(ExarchMinotaurAttack1Hit, effect, swung.SkillId, ExarchMinotaurHitShape.Cone, "attack_01");
            Add(ExarchMinotaurAttack2Start + ExarchMinotaurAttack2Hit, effect, swung.SkillId,
                ExarchMinotaurHitShape.Cone, "attack_02");
        }
        else
        {
            Add(ExarchMinotaurRageSwipe1, effect, swung.SkillId, ExarchMinotaurHitShape.Cone, "rage_attack_01.L");
            Add(ExarchMinotaurRageSwipe2, effect, swung.SkillId, ExarchMinotaurHitShape.Cone, "rage_attack_01.R");
            Add(ExarchMinotaurRageAttackSlam, ExarchMinotaurSlamBigUberEffect, ExarchMinotaurSlamBigSkill,
                ExarchMinotaurHitShape.Slam, "rage_attack_01.slam");
        }
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur swing 0x{mino.Id:x} stance={(mino.Enraged ? 2 : 1)}"
            + $" effect={effect} skill=0x{swung.SkillId:x4} start={start:0.###} from={from} aim={aim} scale="
                + $"{scale:0.###}"
            + $" hits=[{string.Join(",", mino.Hits.Where(h => h.Generation == gen).Select(h => $"{h.Label}@{h.Due -
                start:0.###}s"))}]");
    }

    MonsterAttack MinotaurAttack(Player player, SpawnedMonster m, int effect, ushort skillId) =>
        BossKits.ApplyNativeConversion(
            BossKits.AttackFor(player, m.Variety!, boss.Level, effect, skillId) with { Effect = effect }, boss.Level);

    async Task ApplyMinotaurHit(Player player, Minotaur mino, SpawnedMonster m, ExarchMinotaurHit hit, double now)
    {
        var area = player.Area;
        bool Current() => !m.Dead && m.Life > 0 && m.ActionGeneration == hit.Generation
            && ReferenceEquals(area.Monsters.GetValueOrDefault(mino.Id), m);
        if (!Current()) return;
        if (hit.Shape == ExarchMinotaurHitShape.Slam)
        {
            await MinotaurSlam(player, mino, m, hit, Current, now);
            return;
        }
        var attack = MinotaurAttack(player, m, hit.Effect, hit.SkillId);
        double length = ExarchMinotaurConeUnits / WorldUnits.PerCell + ExarchMinotaurConePad;
        double half = ExarchMinotaurConeAngle / 2;
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur cone 0x{mino.Id:x} {hit.Label} effect={hit.Effect}"
            + $" from={hit.From} aim={hit.Aim} len={length:0.#} angle={ExarchMinotaurConeAngle:0.###} damage="
                + $"{attack.Damage.MaxTotal:0}");
        foreach (var peer in Present())
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0) continue;
            if (!InMinotaurCone(peer.Walk.Position(now), hit.From, hit.Aim, length, half)) continue;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur cone hit target=0x{peer.Id:x} {hit.Label} damage="
                + $"{attack.Damage.MaxTotal:0}");
            await ArenaHazards.Hit(peer, mino.Id, m, attack,
                pos => InMinotaurCone(pos, hit.From, hit.Aim, length, half), Current);
        }
    }

    // A cone from the monster's cell toward the aim cell: |dot| test against cos(half angle), so no acos per check.
    static bool InMinotaurCone((int X, int Y) pos, (int X, int Y) from, (int X, int Y) aim, double length, double
        halfAngle)
    {
        double dx = pos.X - from.X, dy = pos.Y - from.Y;
        double d2 = dx * dx + dy * dy;
        if (d2 > length * length) return false;
        if (d2 <= 1e-6) return true;
        double fx = aim.X - from.X, fy = aim.Y - from.Y;
        double f2 = fx * fx + fy * fy;
        if (f2 <= 1e-6) return true;
        double dot = dx * fx + dy * fy;
        if (dot <= 0) return false;
        double cos = Math.Cos(halfAngle);
        return dot * dot >= d2 * f2 * cos * cos;
    }

    // ChangeToStance2 = rage_01 (2333 ms, slam events 1.7005 / 1.7675 s). The basic action is sent like the client's
    // own
    // cast (0x1ab + 0x1ac); the client swaps in the enraged effect pack (fodder2_enraged_idle.epk) on start and the two
    // slam events land with the Slam GE 7378 (GeometryAttack 922, radius 7).
    async Task StartMinotaurEnrage(Player player, Minotaur mino, SpawnedMonster m, Player target, (int X, int Y) from,
        double now)
    {
        if (SkillsFor(player).ActionSkillId(ExarchMinotaurRageAction) is not ushort skill)
        {
            mino.EnrageUnavailable = true;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur 0x{mino.Id:x} enrage: action "
                + $"{ExarchMinotaurRageAction} missing");
            return;
        }
        var aim = target.Walk.Position(now);
        ushort seq = player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence();
        m.Walk.Order(from.X, from.Y, now);
        int generation = ++m.ActionGeneration;
        m.SwingGeneration = null;
        m.BusyUntil = Math.Max(m.BusyUntil, now + ExarchMinotaurRageClip + .2);
        mino.EnrageAt = now;
        mino.Hits.Add(new ExarchMinotaurHit
        {
            Due = now + ExarchMinotaurRageSlam1, Effect = ExarchMinotaurSlamEffect, SkillId = ExarchMinotaurSlamSkill,
            Shape = ExarchMinotaurHitShape.Slam, From = from, Aim = aim, Generation = generation, Label =
                "rage_01.slam1",
        });
        mino.Hits.Add(new ExarchMinotaurHit
        {
            Due = now + ExarchMinotaurRageSlam2, Effect = ExarchMinotaurSlamEffect, SkillId = ExarchMinotaurSlamSkill,
            Shape = ExarchMinotaurHitShape.Slam, From = from, Aim = aim, Generation = generation, Label =
                "rage_01.slam2",
        });
        byte[] action = InstanceProtocol.ActionStartedNow(mino.Id, from.X, from.Y, aim.X, aim.Y, skill, seq,
            player.MonsterOrderFlags, targetObjectId: 0);
        await SendToAreaMembers(Present(), peer => SendWorldRecord(peer, mino.Id, action, null));
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur enrage 0x{mino.Id:x} at={from} aim={aim} action=0x"
            + $"{skill:x4}"
            + $" clip={ExarchMinotaurRageClip:0.###}s slams={ExarchMinotaurRageSlam1:0.####}/"
                + $"{ExarchMinotaurRageSlam2:0.####}s");
    }

    // After rage_01: Actor stance byte 1 (.act `stance stance2`), walk speed x4 (movement_speed 800 vs 200), and the
    // Melee clip retimed to rage_attack_01 (3133 ms). One-way: the .ot only removes the enraged effect pack on death.
    async Task FinishMinotaurEnrage(Player player, Minotaur mino, SpawnedMonster m, double now)
    {
        mino.EnrageAt = 0;
        mino.Enraged = true;
        var actor = Present().FirstOrDefault(p => !p.Closed && !p.LeavingArea) ?? player;
        await SetMonsterStanceAsync(actor, mino.Id, m, 1, log: $"{Name} Minotaur 0x{mino.Id:x} stance 2");
        if (!Running || m.Dead || m.Life == 0 || !ReferenceEquals(area.Monsters.GetValueOrDefault(mino.Id), m))
            return;
        m.Walk.SetSpeed(m.Walk.Speed * ExarchMinotaurRageSpeedScale, now);
        m.WalkSpeedAtZeroFactor *= ExarchMinotaurRageSpeedScale;
        var rageKit = m.Kit.Select(k => k.Effect is ExarchMinotaurMeleeEffect or ExarchMinotaurFireMeleeEffect
            ? k with { Attack = k.Attack with { Seconds = ExarchMinotaurRageAttackClip } } : k).ToArray();
        var current = m.Attack is { } a && a.Effect is ExarchMinotaurMeleeEffect or ExarchMinotaurFireMeleeEffect
            ? a with { Seconds = ExarchMinotaurRageAttackClip } : null;
        m.SetKit(rageKit, current);
        m.BusyUntil = Math.Max(m.BusyUntil, now + .1);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur 0x{mino.Id:x} enraged speed={m.Walk.Speed:0.#}"
            + $" meleeClip={ExarchMinotaurRageAttackClip:0.###}s");
    }

    async Task MinotaurSlam(Player player, Minotaur mino, SpawnedMonster m, ExarchMinotaurHit hit, Func<bool> current,
        double now)
    {
        bool big = hit.Effect == ExarchMinotaurSlamBigUberEffect;
        var at = m.Walk.Position(now);
        var attack = MinotaurAttack(player, m, hit.Effect, hit.SkillId);
        int radius = MinotaurSlamRadius(player, hit.Effect, big ? ExarchMinotaurSlamBigRadius :
            ExarchMinotaurSlamRadius);
        await Effect(player, at, big ? ExarchMinotaurSlamBigArt : ExarchMinotaurSlamArt, 1.2, 1f, 0, 0);
        Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur slam 0x{mino.Id:x} {hit.Label} effect={hit.Effect} at="
            + $"{at} r={radius}"
            + $" damage={attack.Damage.MaxTotal:0}");
        foreach (var peer in Present())
        {
            if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0) continue;
            double dist = Distance(peer.Walk.Position(now), at);
            if (dist > radius) continue;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaur slam hit target=0x{peer.Id:x} dist={dist:0.0} r="
                + $"{radius}"
                + $" damage={attack.Damage.MaxTotal:0}");
            await ArenaHazards.Hit(peer, mino.Id, m, attack, pos => Distance(pos, at) <= radius, current);
        }
    }

    int MinotaurSlamRadius(Player player, int effect, int fallback)
    {
        var catalog = SkillsFor(player);
        int radius = fallback;
        if (ClientTables.TableOrNull("GeometryAttack") is { } geometry
            && geometry.By("Id")[catalog.BehaviourVariation(effect)].SingleOrDefault() is { } row
            && row.IntOrNull("__col6") is int geometryRadius and > 0)
            radius = geometryRadius;
        var stats = catalog.EffectStats(effect, catalog.MaxLevelAt(effect, boss.Level));
        return SkillArea.Radius(radius, key => stats.FirstOrDefault(s => s.Item1 == key).Item2,
            catalog.IsSpell(effect));
    }

    async Task<uint> SpawnArenaRune(Player player, (int X, int Y) at)
    {
        foreach (var (type, row) in ObjectTypes.All())
        {
            if (!string.Equals(type, ArenaRuneType, StringComparison.OrdinalIgnoreCase)) continue;
            if (QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components, true)) return
                0;
            if (ObjectTypes.StateMachine(row, ObjectTypes.SharedStates()) is not { } states) return 0;
            int stateIdx = -1;
            for (int i = 0; i < info.Components.Count; i++)
                if (string.Equals(info.Components[i], "StateMachine", StringComparison.Ordinal)) { stateIdx = i; break;
                    }
            if (stateIdx < 0) return 0;
            uint runeId = player.TakeObjectId();
            // Same placement the arena room .arm line uses for the rune:
            // 138 137 -3.14159 ... -125.625 1 ".../ao/arena_glow.ao" "CleansingFireArenaRune": virtual model
            // arena_glow.ao, fixed height -125.625 (negative is up), rotation pi.
            var obj = new QuestObject(at.X, at.Y, info.Components, MathF.PI, -125.625f, ArenaGlowArt, 1)
            {
                Awake = true,
                StateMachine = states.Set("active", 0),
            };
            byte[] create = InstanceEntities.CreateObject(runeId, InstanceEntities.ObjectTypeHash(type), obj.Blob());
            effects.Add((runeId, AreaTime(player) + 600));
            // Broadcast to every viewer (the StateMachine update below already goes to the whole area) and track it
            // in `effects` so RemoveEffect/Stop retire it for co-op and forced stops.
            await SendToAreaMembers(Present(), peer => SendWorldCreate(peer, runeId, () => create,
                still: () => Running, wake: true, awaitBirth: false));
            meteorRuneStateIndex = (byte)stateIdx;
            arenaRuneStates = states;
            Console.WriteLine($"[gateway] {Name} 0x{id:x} arena rune created id=0x{runeId:x} at={at}"
                + $" stateIdx={meteorRuneStateIndex} comps={string.Join(',', info.Components)}");
            return runeId;
        }
        Console.WriteLine($"[gateway] {Name} 0x{id:x} arena rune type {ArenaRuneType} not found");
        return 0;
    }

    async Task SpawnMeteorLine(Player player, double now)
    {
        var centre = Stage(player);
        // Orthogonal lines only (user, live 2026-12-22): 4 cardinal directions, never repeating the previous one.
        int pick = (meteorLastDir + 1 + AreaRng(player).Next(3)) % 4;
        meteorLastDir = pick;
        double angle = pick * Math.PI / 2;
        double tx = Math.Cos(angle), ty = Math.Sin(angle);
        double px = -ty, py = tx;
        // Schedule `maven_projectiles_to_destroy` beam kills as batches of 2 while this line crosses the central
        // zone: each batch randomly picks its victims among the orbs currently near the centre (not a pre-made gap,
        // no rotating sweep).
        int destroyed = Math.Clamp(meteorMavenDestroy, 0, ExarchMeteorOrbsPerLine - 1);
        var mavenAt = meteorMavenAt != default ? meteorMavenAt : centre;
        var attack = Attack(player, meteorTierEffect);
        double travel = 2 * ExarchMeteorTravelHalf;
        double travelSeconds = travel / ExarchMeteorSpeed;
        double moveAt = now + meteorMoveDelaySeconds;
        int spawned = 0;
        int epoch = CurrentCastEpoch;
        for (int i = 0; i < ExarchMeteorOrbsPerLine; i++)
        {
            if (epoch != CurrentCastEpoch || !Running) return;
            double lateral = (i - (ExarchMeteorOrbsPerLine - 1) / 2.0) * ExarchMeteorOrbSpacing;
            var at = ((int)Math.Round(centre.X - tx * ExarchMeteorTravelHalf + px * lateral),
                (int)Math.Round(centre.Y - ty * ExarchMeteorTravelHalf + py * lateral));
            string orbArt = (i % 3) switch
            {
                0 => Art + "maven_orb.ao",
                1 => Art + "maven_orb_01.ao",
                _ => Art + "maven_orb_02.ao",
            };
            // orb_projectile rig.amd: 0 end, 1 idle (loopnoint 2000 ms), 2 impact. A PermanentServerEffect does not
            // start the .ao default_animation by itself, so without animationId=1 only the bare orb.sm mesh drew and
            // the idle particles / halo ring (sun_orb_idle.pet) never started (live 2026-12-22 22:38).
            uint fx = await Effect(player, at, orbArt, 20, 1.0f, 0, MavenOrbIdleClip);
            if (epoch != CurrentCastEpoch || !Running) return;
            var orb = new MeteorOrb(fx, at.Item1, at.Item2, tx * ExarchMeteorSpeed, ty * ExarchMeteorSpeed,
                moveAt, moveAt + travelSeconds, attack);
            meteorOrbs.Add(orb);
            spawned++;
        }
        int batches = (destroyed + 1) / 2;
        double windowStart = moveAt + (ExarchMeteorTravelHalf - 55) / ExarchMeteorSpeed; // first orbs reach r=60
        double windowEnd = moveAt + (ExarchMeteorTravelHalf + 25) / ExarchMeteorSpeed;   // last orbs leave r=60 (late)
        for (int b = 0; b < batches; b++)
        {
            double at = batches <= 1 ? windowStart
                : windowStart + (windowEnd - windowStart) * b / (batches - 1);
            meteorZapTicks.Add((at, Math.Min(2, destroyed - 2 * b)));
        }
        Console.WriteLine($"[gateway] {Name} 0x{id:x} RollingMeteor line dir={pick} ({tx:0.##},{ty:0.##})"
            + $" orbs={spawned} mavenDestroy={destroyed} batches={batches} moveAt={moveAt:0.###}s"
            + $" endAt={moveAt + travelSeconds:0.###}s damage={attack.Damage.MaxTotal:0}");
    }

    async Task TeardownAttackState(Player player, bool clearRunes)
    {
        abandonedIntermission = false;
        InvalidatePendingActions();
        meteorPhase = false;
        lantern = null;
        barrageActive = false;
        barrageNext = ExarchBarrageContacts;
        pending.Clear();
        foreach (var bomb in barrageBombs.ToArray())
        {
            await RemoveEffect(bomb.Fx);
            barrageBombs.Remove(bomb);
        }
        barrageImpacts.Clear();
        foreach (var ground in lanternFires) ground.Exposure.Clear();
        lanternFires.Clear();
        foreach (var wall in flameWalls.ToArray())
        {
            foreach (var seg in wall.Segments) await RemoveEffect(seg);
            wall.Segments.Clear();
            flameWalls.Remove(wall);
        }
        if (clearRunes)
        {
            foreach (var rune in runes.ToArray()) await RemoveEffect(rune.Fx);
            runes.Clear();
            runeRectangles.Clear();
            runeExposure.Clear();
        }
        meteorLinesLeft = 0;
        meteorZapTicks.Clear();
        foreach (var b in meteorBeams.ToArray())
        {
            meteorBeams.Remove(b);
            await RemoveEffect(b.Id);
        }
        if (meteorMavenFx != 0)
        {
            await RemoveEffect(meteorMavenFx);
            meteorMavenFx = 0;
        }
        if (meteorGlowFx != 0)
        {
            await RemoveEffect(meteorGlowFx);
            meteorGlowFx = 0;
            arenaRuneStates = null;
            meteorRuneActivateAt = 0;
        }
        if (boss.WorldHidden)
        {
            await SetWorldHidden(player, id, boss, false);
            foreach (var peer in Present()) await ShowBossLifeBar(id, boss, peer);
        }
        foreach (var orb in meteorOrbs.ToArray())
        {
            await RemoveEffect(orb.Fx);
            meteorOrbs.Remove(orb);
        }
    }

    protected override Task OnIntermissionAborted(Player player) => TeardownAttackState(player, clearRunes: false);

    protected override async Task OnCleanup(Player player)
    {
        await TeardownAttackState(player, clearRunes: true);
        if (minotaurs.Count > 0)
        {
            var retired = minotaurs.Select(x => x.Id).ToArray();
            minotaurs.Clear();
            await CampaignBossHelpers.RetireMonsters(player, retired);
            Console.WriteLine($"[gateway] {Name} 0x{id:x} Minotaurs retired count={retired.Length}");
        }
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
