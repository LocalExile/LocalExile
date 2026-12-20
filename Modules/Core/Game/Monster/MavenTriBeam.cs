using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

/// <summary>
/// Tri-Beam Claws ("Stand still!"): GE 11739 MavenEASLaserBarrage is an EmptyActionSpell over TheCollector's
/// carpet_bomb_01 clip. Its damage is carried by GE 1872 MavenLaserBeamImpacts on the six InvisibleFire
/// MavenLaserBarrageTarget1..6 varieties (9030-9035), which GE 11742..11747 MoveDaemon helpers point at
/// (MoveDaemon rows 78..83). The client tables fix the impact damage (Fire 2270-3405 at Req 84, Fire 4827-7241 at
/// Req 85 with BuffDefinition 1786 for 10 s) and the impact radius (GeometryAttack Id 590/948, __col4=1 circle,
/// __col6=14). The helper path columns (MoveDaemon __col2/3/4/5/8/24/27/28) and the six source bone bindings are not
/// decoded; the two-group flight below is an explicitly labelled development approximation, never a claimed decoding.
/// See Agents/docs/re/maven.md section 8.2.
/// </summary>
sealed partial class MavenFight
{
    const double TriBeamClipSeconds = 5.5;          // TheCollector rig.amd: carpet_bomb_01 once / 5500 ms
    const double TriBeamCastRecordSeconds = 5.0;    // GrantedEffects[11739].CastTime
    const double TriBeamMarkerSeconds = 1.5;        // TheCollector.ao md1..md6, all at 1.5 s in the clip
    const double TriBeamSweepEndSeconds = 4.5;      // dev window: 3 s sweep after the marker (the clip has no end event)
    const double TriBeamHitInterval = .1;           // Lvanb BV1R142147ts measured 0.1 s spell hits
    const int TriBeamImpactEffect = 1872;           // MavenLaserBeamImpacts
    const ushort TriBeamArtRow = 422;               // MiscBeams MavenSweepBeam -> MiscAnimated 5247 MavenMassLaser
    const ushort TriBeamPunishmentBuff = 1786;      // GeometryAttack Id 948 BuffDefinition maven_cutter_beam_debuff
    const double TriBeamFallbackRadius = 14;        // GeometryAttack Id 590/948 __col6
    // Development motion values: the client's MoveDaemon rows 78-83 are not decoded yet.
    const double TriBeamStartLateral = 58;          // each three-ball group starts this far to its side of the aim line
    const double TriBeamLaneSpacing = 8;            // spacing between the three parallel balls inside one group
    const double TriBeamLineCells = 72;             // length of the line pulling each ball, ahead in its motion direction
    const double TriBeamLineHalfWidth = 3;          // hit half-width along the pulling line

    sealed class FlyingLasers(int generation, double started, (int X, int Y) origin,
        bool punish, double punishSeconds, ushort punishBuff, double radius, MonsterAttack hit)
    {
        public readonly int Generation = generation;
        public readonly double Starts = started + TriBeamMarkerSeconds;
        public readonly double Ends = started + TriBeamSweepEndSeconds;
        public readonly (int X, int Y) Origin = origin;
        public readonly bool Punish = punish;
        public readonly double PunishSeconds = punishSeconds;
        public readonly ushort PunishBuff = punishBuff;
        public readonly double Radius = radius;
        public readonly MonsterAttack Hit = hit;
        public readonly uint[] Balls = new uint[6], Beams = new uint[6];
        public double NextVisual, NextHit;
    }

    FlyingLasers? flyingLasers;
    FlyingLasers? pendingFlyingLasers;

    void BeginTriBeam(Player target)
    {
        var cast = Attack(target, AtlasBosses.MavenLaserBarrageEffect) with
        {
            Seconds = TriBeamCastRecordSeconds, NoContact = true, Damage = DamagePacket.Empty, Projectile = null,
        };
        SwingWith(target, cast, AtlasBosses.MavenLaserBarrageEffect, updateSkillRecord: true,
            actionStarted: (started, duration, _, generation) =>
            {
                var origin = boss.Walk.Position(started);
                var catalog = SkillsFor(target);
                // The level-84 row (GemLevel 1) is Fire 2270-3405; level 85 / Uber (GemLevel 2) is Fire 4827-7241.
                int monsterLevel = UberEncounter ? Math.Max(85, (int)boss.Level) : boss.Level;
                int rank = catalog.MonsterEffectLevel(TriBeamImpactEffect, monsterLevel);
                var stats = catalog.EffectStats(TriBeamImpactEffect, rank);
                var damage = catalog.HitDamage(TriBeamImpactEffect, rank);
                if (damage[DamageType.Fire].Max <= 0)
                    damage = DamagePacket.Of(DamageType.Fire, rank >= 2 ? new DamageRange(4827, 7241) : new DamageRange(2270, 3405));
                int variation = stats.FirstOrDefault(s => s.Item1 == Stat.SkillBehaviourVariation).Item2;
                var shape = ClientTables.TableOrNull("GeometryAttack")?.FirstOrDefault(r => r.IntOrNull("Id") == variation);
                double radius = shape?.IntOrNull("__col6") is > 0 and int r ? r : TriBeamFallbackRadius;
                double punishSeconds = stats.FirstOrDefault(s => s.Item1 == Stat.BaseSkillEffectDuration).Item2 / 1000d;
                if (punishSeconds <= 0 && rank >= 2) punishSeconds = 10; // per-level row 16132: 10000 ms
                ushort punishBuff = (ushort)(shape?.IntOrNull("BuffDefinition") ?? 0);
                bool punishes = punishBuff == TriBeamPunishmentBuff && punishSeconds > 0;
                // GE 1872 has SpellCritChance 0 and no forced ailments / cannot_be_blocked flags.
                var hit = new MonsterAttack(cast.SkillId, TriBeamClipSeconds, 45, damage)
                {
                    Spell = true, Scripted = true, NoContact = true,
                    Effect = TriBeamImpactEffect,
                    Ailments = NeverAilments,
                };
                pendingFlyingLasers = new(generation, started, origin, punishes, punishSeconds, punishBuff, radius, hit);
                busyUntil = Math.Max(busyUntil, started + TriBeamClipSeconds + .2);
                SendAfter(target, .01, async () =>
                {
                    if (!boss.Dead && boss.ActionGeneration == generation)
                        await PlayMavenClip(3, 1f); // carpet_bomb_01, natural 5500 ms
                });
                Console.WriteLine($"[MavenTriBeam] action={generation} record={duration:0.000}s clip={TriBeamClipSeconds:0.000}s"
                    + $" marker={TriBeamMarkerSeconds:0.000}s sweepEnd={TriBeamSweepEndSeconds:0.000}s rank={rank}"
                    + $" behaviour={variation} radius={radius:0.#} dmg=fire {damage[DamageType.Fire].Min}-{damage[DamageType.Fire].Max}"
                    + $" punish={(punishes ? $"{punishBuff}/{punishSeconds:0.###}s" : "none")} objects=6+6 hitInterval={TriBeamHitInterval:0.###}"
                    + " geometry=dev-two-group-parallel-pulled-balls");
            });
    }

    // Development geometry matching the observed layout: three parallel balls on the left side moving right
    // together and three on the right side moving left together. Each ball is pulled by its own long line ahead
    // of it in the motion direction; the three lanes inside one group are stacked along the world Y axis, so they
    // stay parallel and keep their order. The arena is not rotated by a cast (the reference's left/right groups
    // stay on the world's left and right), and the groups are anchored on the caster's arena centre rather than
    // on how far the player stood at cast. They sweep toward, across and past each other and swap sides. Not a
    // six-spoke fan around the caster, not six collinear blobs, and not a claimed decoding of the MoveDaemon
    // columns or the source-bone binding.
    static (int X, int Y) TriBeamPoint(FlyingLasers cast, double forward, double lateral) =>
        (cast.Origin.X + (int)Math.Round(lateral), cast.Origin.Y + (int)Math.Round(forward));

    static ((int X, int Y) Lead, (int X, int Y) Ball) TriBeamSegment(FlyingLasers cast, int lane, double progress)
    {
        int group = lane / 3, index = lane % 3;
        double side = group == 0 ? -1 : 1;
        // Group 0 starts on the world-left and moves right; group 1 starts on the world-right and moves left.
        double ballLateral = side * TriBeamStartLateral * (1 - 2 * progress);
        double motion = -side; // +1: rightward, -1: leftward
        double leadLateral = ballLateral + motion * TriBeamLineCells;
        double forward = (index - 1) * TriBeamLaneSpacing;
        return (TriBeamPoint(cast, forward, leadLateral), TriBeamPoint(cast, forward, ballLateral));
    }

    BeamEffectObject TriBeamObject(FlyingLasers cast, int lane, (int X, int Y) lead, (int X, int Y) ball) =>
        new(lead.X, lead.Y, 0, ball.X * BeamEffectObject.WorldPerCell, ball.Y * BeamEffectObject.WorldPerCell,
            cast.Balls[lane], TriBeamArtRow);

    async Task TickBeams(Player player, double now)
    {
        if (pendingFlyingLasers is { } queued)
        {
            pendingFlyingLasers = null;
            await ClearTriBeam();
            flyingLasers = queued;
        }
        if (flyingLasers is not { } cast) return;
        if (boss.Dead || boss.ActionGeneration != cast.Generation || now >= cast.Ends)
        {
            await ClearTriBeam();
            return;
        }
        if (now < cast.Starts) return;
        double progress = Math.Clamp((now - cast.Starts) / (cast.Ends - cast.Starts), 0, 1);
        if (now >= cast.NextVisual)
        {
            cast.NextVisual = now + .05;
            for (int lane = 0; lane < 6; lane++)
            {
                var (lead, ball) = TriBeamSegment(cast, lane, progress);
                if (cast.Balls[lane] == 0)
                {
                    cast.Balls[lane] = await Effect(player, ball, EyeLaserAoeArt, Math.Max(.1, cast.Ends - now) + 2);
                    if (!ReferenceEquals(cast, flyingLasers)) return;
                    uint beam = player.TakeObjectId();
                    cast.Beams[lane] = beam;
                    await All(InstanceEntities.CreateObject(beam, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
                        TriBeamObject(cast, lane, lead, ball).Blob()));
                    await All(InstanceProtocol.EnterWakeZone(beam));
                    effects.Add((beam, cast.Ends + 1));
                    // MoveTo's last parameter is the leg duration in seconds (not cells/second). Send each ball one
                    // linear leg to its end cell over the remaining sweep; repeating a slow-duration MoveTo on every
                    // visual tick left the balls crawling in place.
                    var endBall = TriBeamSegment(cast, lane, 1).Ball;
                    await All(InstanceProtocol.MoveTo(cast.Balls[lane], endBall.X, endBall.Y,
                        (float)Math.Max(.05, cast.Ends - now), InstanceProtocol.FollowTerrain));
                }
                else
                {
                    await All(InstanceEntities.BeamUpdate(cast.Beams[lane], TriBeamObject(cast, lane, lead, ball)));
                }
            }
        }
        if (now < cast.NextHit) return;
        cast.NextHit = now + TriBeamHitInterval; // No catch-up burst after a slow frame/pause.
        foreach (var peer in Watchers())
        {
            var at = peer.Walk.Position(now);
            bool covered = Enumerable.Range(0, 6).Any(lane =>
            {
                var (lead, ball) = TriBeamSegment(cast, lane, progress);
                return Distance(at, ball) <= cast.Radius
                    || MavenEncounter.PointSegmentDistance(at, lead, ball) <= TriBeamLineHalfWidth;
            });
            if (!covered) continue;
            await HitTraced(peer, cast.Hit, cast.Origin); // Normal spell block and suppression remain enabled.
            if (cast.Punish && !SuppressPlayerDamage && !InGracePeriod(peer) && peer.PlayerLife > 0)
            {
                var st = AtlasBosses.EffectsOf(peer);
                st.MavenNoRegenActive = true;
                st.MavenNoRegenUntil = Math.Max(st.MavenNoRegenUntil, now + cast.PunishSeconds);
                peer.Area.Buffs.Set(peer.Id, new(cast.PunishBuff, id, U68: Buff.Seconds(cast.PunishSeconds)));
                await RefreshPlayerStats(peer);
            }
        }
    }

    async Task ClearTriBeam()
    {
        var cast = flyingLasers;
        flyingLasers = null;
        if (cast is null) return;
        foreach (uint beam in cast.Beams) if (beam != 0) await RemoveEffect(beam);
        foreach (uint ball in cast.Balls) if (ball != 0) await RemoveEffect(ball);
    }
}
