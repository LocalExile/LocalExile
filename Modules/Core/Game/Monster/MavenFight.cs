using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

abstract class MavenEncounterFight(uint id, SpawnedMonster boss, Player player) : AtlasBossFight(id, boss, player)
{
    internal const string CoreVariety = "Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon";
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/";
    static readonly RuleTable<SpawnedMonster, CoreReaction> CoreStates = new();
    internal sealed record CoreReaction(string State, int BurstEffect, double Delay, double Radius);
    readonly List<(double At, int Effect, (int X, int Y) Origin, (int X, int Y) Aim)> triggers = [];
    readonly List<(double At, uint Id, SpawnedMonster Core, CoreReaction Reaction)> bursts = [];

    internal static CoreReaction? ReactionFor(int effect) => effect switch
    {
        AtlasBosses.MavenCollapseVolatilesEffect => new("collapse", 11758, .75, 8.75),
        AtlasBosses.BrainBeamVolatileEffect or AtlasBosses.BrainIonCannonVolatileEffect =>
            new("explode_without_animation", 11759, 0, 7),
        _ => null,
    };

    internal static bool CoreCovered(int effect, (int X, int Y) origin, (int X, int Y) aim, (int X, int Y) at) =>
        effect switch
        {
            AtlasBosses.MavenCollapseVolatilesEffect => Distance(at, origin) <= 20,
            AtlasBosses.BrainBeamVolatileEffect => LineDistance(at, origin, aim) <= 3.7,
            AtlasBosses.BrainIonCannonVolatileEffect => Distance(at, aim) <= 8.5,
            _ => false,
        };

    static bool ClaimedCore(SpawnedMonster core) => CoreStates.TryGetValue(core, out _);

    protected bool HasCoreToTrigger(Player player, int effect, (int X, int Y) origin, (int X, int Y) aim, double now)
    {
        if (player.Layout.Id != MavenNucleus.Area || Variety.Id is not (MavenNucleus.Maven or MavenNucleus.Nucleus)) return false;
        using var mutation = ProjectileMutation(player, advance: false);
        return player.Area.Monsters.Values.Any(core => !core.Dead && core.Life > 0 && core.Variety?.Id == CoreVariety
            && !ClaimedCore(core) && CoreCovered(effect, origin, aim, core.Walk.Position(now)));
    }

    protected override async Task OnCleanup(Player player)
    {
        triggers.Clear();
        foreach (var burst in bursts)
            await RetireCore(player, burst.Id, burst.Core);
        bursts.Clear();
    }

    static async Task<bool> RetireCore(Player player, uint coreId, SpawnedMonster core)
    {
        using (ProjectileMutation(player, advance: false))
        {
            if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(coreId), core) || core.Dead || core.Life == 0)
                return false;
            player.Area.Monsters.Remove(coreId);
            player.Instance.World.MonsterOrigins.TryRemove(coreId, out _);
        }
        await SendWorldRemoval(player, coreId, "[Maven] Volatile Core ends");
        return true;
    }

    protected void QueueCoreReaction(double at, int effect, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (Variety.Id is MavenNucleus.Maven or MavenNucleus.Nucleus)
            triggers.Add((at, effect, origin, aim));
    }

    protected async Task ResolveCoreReactions(Player player, double now)
    {
        if (player.Layout.Id != MavenNucleus.Area) return;
        foreach (var trigger in triggers.Where(trigger => trigger.At <= now).ToArray())
        {
            triggers.Remove(trigger);
            if (ReactionFor(trigger.Effect) is not { } reaction) continue;
            var selected = new List<(uint Id, SpawnedMonster Core)>();
            using (ProjectileMutation(player, advance: false))
            {
                foreach (var (coreId, core) in player.Area.Monsters)
                {
                    if (core.Dead || core.Life == 0 || core.Variety?.Id != CoreVariety || ClaimedCore(core)
                        || !CoreCovered(trigger.Effect, trigger.Origin, trigger.Aim, core.Walk.Position(now))) continue;
                    CoreStates.Add(core, reaction);
                    core.ActionGeneration++;
                    var at = core.Walk.Position(now);
                    core.Walk.Order(at.X, at.Y, now);
                    selected.Add((coreId, core));
                }
            }
            foreach (var (coreId, core) in selected)
            {
                await SetMonsterStateAsync(player, coreId, core, reaction.State, 1);
                if (reaction.Delay > 0)
                    await Effect(player, core.Walk.Position(now), Art + "volatile_pulse/ao/rig.ao", reaction.Delay, 1);
                bursts.Add((now + reaction.Delay, coreId, core, reaction));
            }
        }
        foreach (var burst in bursts.Where(burst => burst.At <= now).ToArray())
        {
            bursts.Remove(burst);
            var core = burst.Core;
            if (!await RetireCore(player, burst.Id, core)) continue;
            var at = core.Walk.Position(now);
            string art = burst.Reaction.Delay > 0 ? "enraged_volatile_explode.ao" : "volatile_explode.ao";
            await Effect(player, at, Art + "brain/projectiles/" + art, 1, 1);
            var damage = SkillsFor(player).HitDamage(burst.Reaction.BurstEffect, core.Level);
            if (damage.MaxTotal <= 0 && Monsters.BaseDamage(core.Variety!, core.Level) is { } fallback)
                damage = DamagePacket.Of(DamageType.Physical, fallback.Item1, fallback.Item2);
            var explosion = Attack(player, burst.Reaction.BurstEffect) with { Damage = damage, Spell = true };
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), at) <= burst.Reaction.Radius)
                    await Hit(peer, explosion, at);
        }
    }
}

/// <summary>
/// The Maven (<c>TheMaven</c> / <c>TheMavenEnraged_</c> in <c>MavenBoss</c>): multi-phase Maven ↔ Nucleus cycling
/// with life gates at 75% / 50% / 25%, Cascade of Pain, Stand Still laser barrage, Take This cold/fire cannons,
/// Circle Slam, Volatile/Degen Orbs, interactive 3-sector Memory Game with lethal arena explosion on failure, and
/// rotating no-regen beams (<c>Maven's Punishment</c>) in the final phase!
/// </summary>
sealed class MavenFight(uint id, SpawnedMonster boss, Player player) : MavenEncounterFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/";
    const string StasisPodArt = Art + "stasis_pod/stasis_pod.ao";
    const string StartFightArt = Art + "start_fight_01/rig.ao";
    const string EyeLaserArt = Art + "carpet_bomb_01/eyelaser.ao";
    const string EyeLaserAoeArt = Art + "carpet_bomb_01/eyelaser_aoe.ao";
    const string ExplosionArt = Art + "explosion/explosion.ao";
    const string VoidZoneArt = Art + "brain/void_zone/rig.ao";
    const string MemoryRevealArt = Art + "memory_game/arena_platform/reveal_platform.ao";
    const string MemoryDmgCircleArt = Art + "memory_game/dmg_circle/dmg_circle.ao";
    const string ArenaExplosionArt = Art + "brain/arena_wide_explosion/wideexplosion.ao";
    const string RotatingOrbArt = Art + "rotating_fbb/orb.ao";
    const string RotatingBeamsArt = Art + "rotating_fbb/orb_beams.ao";
    const string RotatingRingArt = Art + "rotating_fbb/orb_outer_ring.ao";

    protected override string Name => "[Maven]";
    protected override ushort ImmunityRow => AtlasBosses.MavenStasisBuffRow;
    protected override string ShieldArt => StasisPodArt;
    protected override string ShieldOffArt => StartFightArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextCascade, nextLaser, nextCannon, nextCircleSlam, nextOrb, nextChase, nextCollapse;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    readonly List<((int X, int Y) Where, double Radius, double Until)> voidZones = [];
    double nextVoidTick;

    // Memory Game state (3 sectors: 0 = NE, 1 = NW, 2 = South).
    enum MemoryStage { None, Showing, Solving }
    MemoryStage memoryStage;
    int[] sequence = [];
    int showIndex, solveIndex;
    double nextFlashAt, solveDeadline, lastStepAt;
    int lastSector = -1;
    uint memoryRingFx;

    // Final-phase rotating no-regen beams (<25% life / after 3rd intermission).
    bool rotatingBeamsActive;
    double beamsStartAt, nextBeamTick;
    uint beamOrbFx, beamSpokesFx, beamRingFx;

    static int SectorOf((int X, int Y) pos, (int X, int Y) centre)
    {
        double angle = Math.Atan2(pos.Y - centre.Y, pos.X - centre.X);
        // Normalize [-pi, pi] -> [0, 2pi), split into 3 equal 120-degree slices.
        if (angle < 0) angle += Math.Tau;
        return Math.Clamp((int)(angle / (Math.Tau / 3.0)), 0, 2);
    }

    static (int X, int Y) SectorMarker((int X, int Y) centre, int sector, int radius = 18)
    {
        double midAngle = (sector + 0.5) * (Math.Tau / 3.0);
        return (centre.X + (int)Math.Round(Math.Cos(midAngle) * radius),
            centre.Y + (int)Math.Round(Math.Sin(midAngle) * radius));
    }

    static string SectorLabel(int sector) => sector switch
    {
        0 => "South-East",
        1 => "South-West",
        _ => "North",
    };

    protected override async Task Ticks(Player player, double now)
    {
        await ResolveCoreReactions(player, now);
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.5, 1.3f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }

        voidZones.RemoveAll(v => v.Until <= now);
        if (voidZones.Count > 0 && now >= nextVoidTick)
        {
            nextVoidTick = now + 0.6;
            var dot = Attack(player, AtlasBosses.MavenCircleSlamEffect);
            var tick = dot with { Damage = dot.Damage.Scale(0.25) };
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                if (voidZones.Any(v => Distance(pos, v.Where) <= v.Radius))
                    await Hit(peer, tick, pos);
            }
        }

        // Refresh stats once Maven's Punishment (no-regen) expires so pools do not stay stuck at -100% recovery.
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            if (st.MavenNoRegenActive && now >= st.MavenNoRegenUntil)
            {
                st.MavenNoRegenActive = false;
                st.MavenNoRegenUntil = 0;
                peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenPunishmentRow);
                await RefreshPlayerStats(peer);
            }
        }

        // Final-phase rotating no-regen beams (3 spokes rotating at 0.35 rad/s around arena centre).
        if (rotatingBeamsActive && now >= nextBeamTick)
        {
            nextBeamTick = now + 0.35;
            var centre = Stage(player);
            double baseAngle = (now - beamsStartAt) * 0.35;
            var beamHit = Attack(player, AtlasBosses.MavenCircleSlamEffect);
            var tick = beamHit with { Damage = beamHit.Damage.Scale(0.35) };
            foreach (var peer in Watchers())
            {
                var pos = peer.Walk.Position(now);
                bool touched = false;
                for (int s = 0; s < 3; s++)
                {
                    double a = baseAngle + s * (Math.Tau / 3.0);
                    var tip = (centre.X + (int)(Math.Cos(a) * 45), centre.Y + (int)(Math.Sin(a) * 45));
                    if (LineDistance(pos, centre, tip) <= 3.5) { touched = true; break; }
                }
                if (touched)
                {
                    var st = AtlasBosses.EffectsOf(peer);
                    st.MavenNoRegenActive = true;
                    st.MavenNoRegenUntil = now + 6.0;
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenPunishmentRow, id, U68: Buff.Seconds(6)));
                    await RefreshPlayerStats(peer);
                    await Hit(peer, tick, centre);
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

        // Activate rotating no-regen beams once below 25% life (final phase).
        if (!rotatingBeamsActive && boss.Life * 4 <= boss.MaxLife)
            await StartRotatingBeams(player, now);

        if (now >= nextCollapse && HasCoreToTrigger(player, AtlasBosses.MavenCollapseVolatilesEffect, pos, playerAt, now))
        {
            int effect = AtlasBosses.MavenCollapseVolatilesEffect;
            var collapse = Attack(player, effect);
            nextCollapse = now + 10;
            SwingWith(player, collapse with { Damage = DamagePacket.Empty }, effect);
            QueueCoreReaction(now + collapse.Seconds, effect, pos, playerAt);
            return;
        }

        if (now >= nextLaser && distance <= 60)
        {
            nextLaser = now + 13;
            Swing(player, AtlasBosses.MavenLaserBarrageEffect);
            await Effect(player, pos, EyeLaserArt, 2.0, 1.4f);
            await Effect(player, playerAt, EyeLaserAoeArt, 2.0, 1.4f);
            var blast = Attack(player, AtlasBosses.MavenCircleSlamEffect);
            pending.Add((now + 1.0, playerAt, 10, blast with { Damage = blast.Damage.Scale(1.3) }, EyeLaserAoeArt));
            return;
        }
        if (now >= nextCircleSlam && distance <= 40)
        {
            nextCircleSlam = now + 15;
            Swing(player, AtlasBosses.MavenCircleSlamCastEffect);
            var slam = Attack(player, AtlasBosses.MavenCircleSlamEffect);
            await Effect(player, playerAt, ExplosionArt, 2.0, 1.5f);
            pending.Add((now + 1.25, playerAt, 12, slam with { Damage = slam.Damage.Scale(1.5) }, ExplosionArt));
            return;
        }
        if (now >= nextCannon)
        {
            nextCannon = now + 9;
            bool fire = AreaRng(player).Next(2) == 0;
            Swing(player, fire ? AtlasBosses.MavenSuperFireEffect : AtlasBosses.MavenColdCannonEffect);
            return;
        }
        if (now >= nextOrb && voidZones.Count < 4)
        {
            nextOrb = now + 14;
            var at = player.Layout.Near((playerAt.X + AreaRng(player).Next(-8, 9), playerAt.Y + AreaRng(player).Next(-8, 9)));
            await Effect(player, at, VoidZoneArt, 14, 1.3f);
            voidZones.Add((at, 7, now + 14));
            if (Monsters.Find(MavenNucleus.Phase1Orbs[AreaRng(player).Next(MavenNucleus.Phase1Orbs.Length)]) is { Supported: true } orbV)
                await SpawnMonster(player, orbV, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                    owned: (_, m) => { m.NoRewards = true; m.Aggro = true; });
            return;
        }
        if (now >= nextCascade)
        {
            nextCascade = now + 4.5;
            Swing(player, AtlasBosses.MavenProjectileEffect);
            return;
        }
        if (distance > 28 && now >= nextChase)
        {
            nextChase = now + 0.9;
            double fraction = Math.Clamp((distance - 22) / distance, 0, 1);
            var chase = ((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction),
                (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction));
            await Move(player, player.Layout.Near(chase), now);
        }
    }

    async Task StartRotatingBeams(Player player, double now)
    {
        rotatingBeamsActive = true;
        beamsStartAt = now;
        var centre = Stage(player);
        beamOrbFx = await Effect(player, centre, RotatingOrbArt, 600, 1.4f);
        beamSpokesFx = await Effect(player, centre, RotatingBeamsArt, 600, 1.8f);
        beamRingFx = await Effect(player, centre, RotatingRingArt, 600, 1.8f);
        await Announce("The Maven's rotating beams activate — touching them disables all Life and Energy Shield recovery!");
    }

    protected override async Task Intermission(Player player, double now)
    {
        var centre = Stage(player);
        if (memoryStage == MemoryStage.None)
        {
            memoryStage = MemoryStage.Showing;
            int completed = Phases?.Completed ?? 0;
            int length = Math.Clamp(3 + completed, 3, 5);
            sequence = new int[length];
            int prev = -1;
            for (int i = 0; i < length; i++)
            {
                int pick = AreaRng(player).Next(3);
                if (pick == prev) pick = (pick + 1 + AreaRng(player).Next(2)) % 3;
                sequence[i] = prev = pick;
            }
            showIndex = 0;
            solveIndex = 0;
            lastSector = -1;
            await Shield(player, true);
            await Teleport(player, centre, now);
            // Do not emit ActionTypes 1100 (MavenMemoryGame, GrantedEffects 11736): the client's start handler
            // (0x141bc1820) searches the area entity map for a networked Metadata/MiscellaneousObjects/ArenaMiddle
            // entity and dereferences null at 0x141bc1b21 when absent. The server already drives all Memory Game
            // visuals (MemoryDmgCircleArt, MemoryRevealArt, ArenaExplosionArt) and sector rules.
            memoryRingFx = await Effect(player, centre, MemoryDmgCircleArt, 30, 1.8f);
            await Announce($"MEMORY GAME ({length} steps)! Watch the glowing floor sectors and repeat the order!");
            nextFlashAt = now + 1.0;
            busyUntil = now + 2.0;
            return;
        }

        if (memoryStage == MemoryStage.Showing)
        {
            if (now < nextFlashAt) return;
            if (showIndex < sequence.Length)
            {
                int sector = sequence[showIndex++];
                var spot = player.Layout.Near(SectorMarker(centre, sector));
                await Effect(player, spot, MemoryRevealArt, 1.15, 1.8f);
                await Announce($"Memory Game step {showIndex}/{sequence.Length}: {SectorLabel(sector)}");
                nextFlashAt = now + 1.35;
                return;
            }
            memoryStage = MemoryStage.Solving;
            solveDeadline = now + 12.0;
            lastStepAt = now;
            await Announce("Now step through the sectors in order before the explosion!");
            return;
        }

        // Solving phase: track player moving into each sector in sequence.
        foreach (var peer in Watchers())
        {
            var pos = peer.Walk.Position(now);
            if (Distance(pos, centre) < 5) continue; // Ignore dead-center ambiguity.
            int current = SectorOf(pos, centre);
            if (current != lastSector && now - lastStepAt >= 0.35)
            {
                lastSector = current;
                lastStepAt = now;
                if (current == sequence[solveIndex])
                {
                    solveIndex++;
                    var spot = player.Layout.Near(SectorMarker(centre, current));
                    await Effect(player, spot, MemoryRevealArt, 0.8, 1.4f);
                    if (solveIndex >= sequence.Length)
                    {
                        await FinishMemoryGame(player, now, succeeded: true);
                        return;
                    }
                }
                else
                {
                    solveIndex = 0;
                    peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.MavenMemoryGameDegenRow, id, U68: Buff.Seconds(2)));
                }
            }
        }

        if (now >= solveDeadline)
            await FinishMemoryGame(player, now, succeeded: false);
    }

    async Task FinishMemoryGame(Player player, double now, bool succeeded)
    {
        memoryStage = MemoryStage.None;
        await RemoveEffect(memoryRingFx);
        memoryRingFx = 0;
        var centre = Stage(player);
        if (succeeded)
        {
            await Announce("Memory Game solved! The Maven's shield drops!");
        }
        else
        {
            await Announce("Memory Game failed! The Maven unleashes a lethal detonation!");
            await Effect(player, centre, ArenaExplosionArt, 2.8, 2.4f);
            var nuke = Attack(player, AtlasBosses.MavenCircleSlamEffect);
            var lethal = nuke with { Damage = nuke.Damage.Scale(3.5) };
            foreach (var peer in Watchers()) await Hit(peer, lethal, centre);
        }
        await Shield(player, false);
        EndIntermission();
        if (!rotatingBeamsActive && (Phases?.Completed ?? 0) >= 2)
            await StartRotatingBeams(player, now);
        nextCascade = now + 2.0;
        busyUntil = now + 1.5;
    }

    protected override async Task OnIntermissionAborted(Player player)
    {
        memoryStage = MemoryStage.None;
        showIndex = 0;
        solveIndex = 0;
        lastSector = -1;
        await RemoveEffect(memoryRingFx);
        memoryRingFx = 0;
    }

    protected override async Task OnCleanup(Player player)
    {
        await base.OnCleanup(player);
        await RemoveEffect(memoryRingFx);
        await RemoveEffect(beamOrbFx);
        await RemoveEffect(beamSpokesFx);
        await RemoveEffect(beamRingFx);
        foreach (var peer in Present())
        {
            var st = AtlasBosses.EffectsOf(peer);
            st.MavenNoRegenActive = false;
            st.MavenNoRegenUntil = 0;
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenPunishmentRow);
            peer.Area.Buffs.Clear(peer.Id, AtlasBosses.MavenMemoryGameDegenRow);
            await RefreshPlayerStats(peer);
        }
    }
}

/// <summary>
/// Nucleus of the Maven (<c>MavenBrainBoss</c> in <c>MavenBoss</c>): drives the brain's full GrantedEffects kit
/// (Charge Beam, Ion Cannon, Beam Blast, Large/Small Projectile Barrages, Decelerating Projectiles) with boss life bar
/// and a 50% life stasis intermission spawning Volatile Cores.
/// </summary>
sealed class MavenBrainFight(uint id, SpawnedMonster boss, Player player) : MavenEncounterFight(id, boss, player)
{
    const string Art = "Metadata/Effects/Spells/monsters_effects/atlasofworldsbosses/maven/brain/";
    const string ShieldBeamArt = Art + "beam_shield/brainbeamshield.ao";
    const string ChargeBeamArt = Art + "beam_down_phase/rig.ao";
    const string RectBeamArt = Art + "rectangle_beam/rectbeam.ao";
    const string CenterExplodeArt = Art + "center_explosion/arena_explosion.ao";
    const string VoidZoneArt = Art + "void_zone/rig.ao";

    protected override string Name => "[MavenBrain]";
    protected override ushort ImmunityRow => AtlasBosses.MavenStasisBuffRow;
    protected override string ShieldArt => ShieldBeamArt;
    protected override string ShieldOffArt => CenterExplodeArt;

    (int X, int Y)? stage;
    protected override (int X, int Y) Stage(Player player) => stage ??= ArenaCentre(player, boss);

    double nextBlast, nextLargeBarrage, nextBeam, nextDecel, nextCoreBeam, nextCharge;
    ChargeBeam? charge;
    readonly HashSet<Player> chargeVictims = [];
    internal const double ChargeDuration = 3;
    internal const double BeamDuration = 10;
    internal sealed record ChargeBeam((int X, int Y) From, (int X, int Y) To, double Release)
    {
        public double Ends => Release + BeamDuration;
        public bool Covers((int X, int Y) at, double now)
        {
            if (now < Release || now >= Ends) return false;
            int dx = To.X - From.X, dy = To.Y - From.Y;
            long along = (long)(at.X - From.X) * dx + (long)(at.Y - From.Y) * dy;
            return along >= 0 && along <= dx * dx + dy * dy && LineDistance(at, From, To) <= 3.5;
        }
        public float Rotation => (float)Math.Atan2(To.Y - From.Y, To.X - From.X);

        public static ChargeBeam Aim((int X, int Y) origin, (int X, int Y) target, double now)
        {
            double facing = Math.Atan2(target.Y - origin.Y, target.X - origin.X);
            return new(origin, (origin.X + (int)Math.Round(Math.Cos(facing) * 45),
                origin.Y + (int)Math.Round(Math.Sin(facing) * 45)), now + ChargeDuration);
        }
    }
    bool chargeReleased;
    readonly List<(double At, (int X, int Y) Where, double Radius, MonsterAttack Attack, string ImpactArt)> pending = [];
    bool intermission;
    double intermissionEnds;

    protected override async Task Ticks(Player player, double now)
    {
        await ResolveCoreReactions(player, now);
        await TickCharge(player, now);
        foreach (var hit in pending.Where(p => p.At <= now).ToArray())
        {
            pending.Remove(hit);
            await Effect(player, hit.Where, hit.ImpactArt, 1.8, 1.5f);
            foreach (var peer in Watchers())
                if (Distance(peer.Walk.Position(now), hit.Where) <= hit.Radius)
                    await Hit(peer, hit.Attack, hit.Where);
        }
    }

    async Task TickCharge(Player player, double now)
    {
        foreach (var peer in Present())
        {
            var effects = AtlasBosses.EffectsOf(peer);
            if (effects.NucleusChargeBeamUntil > 0 && effects.NucleusChargeBeamUntil <= now)
                await ClearChargeDebuff(peer);
        }
        if (charge is not { } beam || now < beam.Release) return;
        if (!chargeReleased)
        {
            chargeReleased = true;
            await SetMonsterStateAsync(player, id, boss, [("pause_orbit", 0), ("fast_turning", 0), ("shield", 2)]);
            if (now < beam.Ends)
                await Effect(player, beam.From, ChargeBeamArt, beam.Ends - now, rotation: beam.Rotation);
        }
        if (now >= beam.Ends)
        {
            charge = null;
            chargeVictims.Clear();
            await SetMonsterStateAsync(player, id, boss, "shield", 0);
            return;
        }
        var attack = Attack(player, AtlasBosses.BrainChargeBeamEffect);
        var physical = attack.Damage[DamageType.Physical].Scale(1d / 3);
        var damage = DamagePacket.Of(DamageType.Fire, physical).Add(DamageType.Cold, physical)
            .Add(DamageType.Lightning, physical);
        attack = attack with { Damage = damage, Spell = true, CannotBeBlockedDodgedOrSuppressed = true };
        foreach (var peer in Watchers())
        {
            if (InGracePeriod(peer) || !beam.Covers(peer.Walk.Position(now), now) || !chargeVictims.Add(peer)) continue;
            var effects = AtlasBosses.EffectsOf(peer);
            effects.NucleusChargeBeamUntil = now + BeamDuration;
            peer.Area.Buffs.Set(peer.Id, new(AtlasBosses.NucleusChargeBeamDebuffRow, id,
                Values: [unchecked((uint)-10), 1, 1], U68: Buff.Seconds(BeamDuration)));
            await RefreshPlayerStats(peer);
            if (damage.MaxTotal > 0) await Hit(peer, attack, beam.From);
        }
    }

    async Task ClearChargeDebuff(Player peer)
    {
        AtlasBosses.EffectsOf(peer).NucleusChargeBeamUntil = 0;
        peer.Area.Buffs.Clear(peer.Id, AtlasBosses.NucleusChargeBeamDebuffRow, id);
        await RefreshPlayerStats(peer);
    }

    protected override async Task OnCleanup(Player player)
    {
        await base.OnCleanup(player);
        foreach (var peer in Present())
            if (AtlasBosses.EffectsOf(peer).NucleusChargeBeamUntil > 0) await ClearChargeDebuff(peer);
        charge = null;
        chargeVictims.Clear();
    }

    protected override async Task Act(Player player, double now)
    {
        var watchers = Watchers();
        if (watchers.Length == 0) return;
        var pos = boss.Walk.Position(now);
        var target = watchers.MinBy(p => Distance(pos, p.Walk.Position(now)))!;
        var playerAt = target.Walk.Position(now);

        if (now >= nextCharge && charge is null
            && player.Layout.Id == MavenNucleus.Area && Variety.Id == MavenNucleus.Nucleus)
        {
            charge = ChargeBeam.Aim(pos, playerAt, now);
            chargeReleased = false;
            nextCharge = charge.Ends + 3;
            await SetMonsterStateAsync(player, id, boss, [("pause_orbit", 1), ("fast_turning", 1), ("shield", 1)]);
            int effect = AtlasBosses.BrainChargeBeamEffect;
            SwingWith(player, Attack(player, effect) with { Damage = DamagePacket.Empty }, effect);
            return;
        }
        if (now >= nextBeam)
        {
            nextBeam = now + 11;
            var cannon = Attack(player, AtlasBosses.BrainIonCannonEffect);
            SwingWith(player, cannon with { Damage = DamagePacket.Empty }, AtlasBosses.BrainIonCannonEffect);
            await Effect(player, playerAt, RectBeamArt, 2.2, 1.5f);
            pending.Add((now + 1.3, playerAt, 11, cannon with { Damage = cannon.Damage.Scale(1.4) }, CenterExplodeArt));
            QueueCoreReaction(now + 1.3, AtlasBosses.BrainIonCannonVolatileEffect, pos, playerAt);
            return;
        }
        if (now >= nextCoreBeam && HasCoreToTrigger(player, AtlasBosses.BrainBeamVolatileEffect, pos, playerAt, now))
        {
            nextCoreBeam = now + 10;
            var beam = Attack(player, AtlasBosses.BrainBeamBlastEffect);
            SwingWith(player, beam, AtlasBosses.BrainBeamBlastEffect);
            QueueCoreReaction(now + beam.Seconds, AtlasBosses.BrainBeamVolatileEffect, pos, playerAt);
            return;
        }
        if (now >= nextLargeBarrage)
        {
            nextLargeBarrage = now + 9;
            Swing(player, AtlasBosses.BrainLargeBarrageEffect);
            return;
        }
        if (now >= nextDecel)
        {
            nextDecel = now + 13;
            Swing(player, AtlasBosses.BrainDecelProjEffect);
            await Effect(player, playerAt, VoidZoneArt, 4.0, 1.2f);
            return;
        }
        if (now >= nextBlast)
        {
            nextBlast = now + 4.0;
            Swing(player, AtlasBosses.BrainProjBlastEffect);
        }
    }

    protected override async Task Intermission(Player player, double now)
    {
        if (!intermission)
        {
            intermission = true;
            if (charge is not null && !chargeReleased)
            {
                charge = null;
                chargeVictims.Clear();
                await SetMonsterStateAsync(player, id, boss, [("pause_orbit", 0), ("fast_turning", 0), ("shield", 0)]);
            }
            await Shield(player, true);
            var centre = Stage(player);
            await Announce("Nucleus of the Maven surges with Volatile Cores!");
            foreach (var (orbId, ox, oy) in MavenNucleus.Around(MavenNucleus.Phase2Cores, centre, MavenNucleus.Phase2Radius))
            {
                if (Monsters.Find(orbId) is { Supported: true } v)
                    await SpawnMonster(player, v, boss.Level, MonsterRarity.Normal, ox, oy,
                        owned: (_, m) => { m.NoRewards = true; m.Aggro = true; });
            }
            Swing(player, AtlasBosses.BrainSmallBarrageEffect);
            intermissionEnds = now + 5.0;
            busyUntil = now + 2.0;
            return;
        }
        if (now >= intermissionEnds)
        {
            intermission = false;
            await Shield(player, false);
            EndIntermission();
            nextBeam = now + 2.5;
            busyUntil = now + 1.0;
        }
    }

    protected override Task OnIntermissionAborted(Player player)
    {
        intermission = false;
        return Task.CompletedTask;
    }
}
