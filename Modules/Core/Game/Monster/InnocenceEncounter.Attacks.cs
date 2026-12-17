using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Game;
using static Program;

public static partial class InnocenceEncounter
{
    const int Fireball = 22, Cleave = 6284, Rapid = 6314, Slam = 6318, Raise = 6326,
        Orb = 6293, Blast = 2728, Call = 1466, Dash = 6568, DashSlam = 6569, Spark = 910, DivineFireball = 6286,
        BasicMelee = 406;
    static readonly int[] TemplarMoves = [Fireball, Rapid, 6287, Slam, 6289, Cleave];
    static readonly int[] DivineMoves = [Dash, DivineBeam, Call, Orb, DashSlam, Blast, DivineFireball];

    sealed partial class Fight
    {
        readonly Dictionary<int, double> cooldowns = [];
        readonly HashSet<ProjectileSession> flights = [];
        readonly List<ScheduledHit> impacts = [];
        readonly List<Cue> cues = [];
        int move;
        double nextRaise, nextChaseAt;
        sealed record Cue(double At, int Action, int Skill, (int X, int Y) Spot, int Index = 0, double Travel = 0);

        void ResetRotation()
        {
            move = 0;
            cooldowns.Clear();
            nextRaise = 0;
            nextChaseAt = 0;
        }

        Player ActionActor(Player runner)
        {
            if (runner.PlayerLife > 0 && !runner.Paused && !runner.Closed && !runner.LeavingArea) return runner;
            foreach (var p in ActivePlayers(runner))
                if (p.PlayerLife > 0 && !p.Paused) return p;
            return runner;
        }

        void CancelAttacks()
        {
            foreach (var session in flights)
                if (session.Active) session.Runtime.Discard(use => use.Payload is HostileProjectileOffense shot && shot.MonsterId == currentId);
            flights.Clear();
            impacts.Clear();
            cues.Clear();
        }

        static MonsterAttack Attack(Player runner, SpawnedMonster boss, int skill) =>
            BossKits.TriggeredHit(runner, boss, boss.Variety!, skill) with { SkillId = Skill(boss, skill), Use = null };

        async Task<(int Gen, ushort Seq)?> Cast(Player runner, SpawnedMonster boss, int skill, (int X, int Y) aim,
            double duration, double now, string label)
        {
            var actor = ActionActor(runner);
            var pos = boss.Walk.Position(now);
            boss.Walk.Order(pos.X, pos.Y, now);
            int gen = ++boss.ActionGeneration;
            boss.SwingGeneration = null;
            boss.BusyUntil = now + duration + actor.LockstepActionTail;
            ushort seq = boss.NextSequence();
            // The looping beam action can hold the client at the previous position through the next dash.
            // The spirit rig's divinebeam_all includes its windup, five-second channel and recovery.
            // Use the casting clips for server-drawn volleys so client prediction cannot add
            // extra impacts or keep emitting rings after a shield interrupts the cast.
            if (skill is DivineBeam or Orb or Call or DivineFireball)
            {
                var (clip, seconds) = skill switch
                {
                    DivineBeam => (11u, 6.5),
                    Orb => (40u, 4.666),
                    Call => (15u, 1.333),
                    _ => (37u, 1.5),
                };
                return await SendMonsterAction(actor, currentId, boss, gen, () =>
                    MonsterNativeCombatCues.StartRigClip(currentId, clip, (float)(seconds / duration), pos, aim), label)
                    ? (gen, seq) : null;
            }
            return await SendMonsterAction(actor, currentId, boss, gen, () =>
                [.. InstanceProtocol.ActionStarted(currentId, pos.X, pos.Y, aim.X, aim.Y, Skill(boss, skill), seq, actor.MonsterOrderFlags),
                 .. InstanceProtocol.ActionEnded(currentId)], label) ? (gen, seq) : null;
        }

        async Task ChooseAttack(Player runner, SpawnedMonster boss, Player target, bool divine, double now)
        {
            var pos = boss.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double distance = Distance(pos, aim);
            var moves = divine ? DivineMoves : TemplarMoves;
            int skill = 0;
            if (now >= nextRaise && (divine || (ulong)boss.Life * 4 <= (ulong)boss.MaxLife * 3)
                && statueEnds.Contains(0))
                skill = divine ? boss.LifePhases!.Completed switch { 1 => 6328, 2 => 6329, _ => Raise } : Raise;
            for (int i = 0; i < moves.Length && skill == 0; i++)
            {
                int candidate = moves[move];
                move = (move + 1) % moves.Length;
                if (now < cooldowns.GetValueOrDefault(candidate)) continue;
                if (candidate == Cleave && distance > 32) continue;
                if (candidate is Dash or DashSlam && boss.Walk.MovementBlocked(now)) continue;
                skill = candidate;
            }
            double reach = Math.Max(10, boss.Variety?.AttackRange ?? 12);
            if (skill == 0)
            {
                if (distance <= reach + 2 && now >= cooldowns.GetValueOrDefault(BasicMelee))
                    skill = BasicMelee;
                else
                {
                    // No special available: chase with the lockstep-correct monster move instead of standing idle.
                    if (now >= nextChaseAt)
                    {
                        nextChaseAt = now + 0.7;
                        await MoveToward(ActionActor(runner), currentId, boss, aim, now,
                            stopRange: Math.Max(4, reach - 2), requireArrival: true);
                    }
                    return;
                }
            }

            var catalog = SkillsFor(runner);
            var stats = GolemData.Skill(catalog, skill, boss.Level).Stats;
            double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
            double cast = catalog.CastTimeMs(skill) / 1000d;
            double hold = skill switch
            {
                DivineBeam => cast + duration + .5,
                Dash or DashSlam => .333 + duration + (skill == Dash ? .5 : 1.5),
                Blast => 2.2,
                _ => cast,
            };
            if (skill is Dash or DashSlam)
            {
                // Stop short of the target on a slam. The other dash can pass through it.
                double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                double travel = skill == DashSlam ? Math.Clamp(distance - 6, 0, 46) : Math.Clamp(distance + 14, 18, 46);
                var end = (pos.X + (int)Math.Round(Math.Cos(angle) * travel), pos.Y + (int)Math.Round(Math.Sin(angle) * travel));
                if (travel <= 0) return;
                aim = pos;
                foreach (var cell in ClientPathfinder.Line(pos, end))
                {
                    if (runner.Barrier.Contains(cell) || !boss.Walk.Floor(cell.X, cell.Y)) break;
                    aim = cell;
                }
                if (aim == pos) return;
            }
            if (await Cast(runner, boss, skill, aim, hold, now,
                skill == DivineBeam ? $"Innocence 0x{currentId:x} casts AvariusDivineBeam" : $"{boss.Label} casts {catalog.EffectId(skill)}")
                is not { } castId) return;
            var (gen, seq) = castId;
            double ready = now + catalog.CooldownMs(skill, catalog.MaxLevelAt(skill, boss.Level)) / 1000d;
            cooldowns[skill] = ready;
            switch (skill)
            {
                case BasicMelee:
                    cooldowns[skill] = now + Math.Max(0.6, hold);
                    impacts.Add(new(now + hold * 0.5, currentId, boss, aim, reach + 3, Attack(runner, boss, skill), gen));
                    break;
                case Raise or 6328 or 6329:
                    nextRaise = ready;
                    cues.Add(new(now + (divine ? .5 : .666), gen, Raise, aim));
                    break;
                case DivineBeam:
                    activeBeam = new(gen, now + cast, duration, Math.Atan2(aim.Y - pos.Y, aim.X - pos.X), target,
                        stats[Stat.BaseFireDamageToDealPerMinute], stats[Stat.BaseSecondarySkillEffectDuration] / 1000d,
                        ArenaHazards.Dot(runner, DivineBeam, boss.Level, minion: true));
                    activeBeam.SourceId = await BeamSource(runner, pos, activeBeam);
                    await SpawnTimedEffect(runner, effects, pos, Art + "beam/cuevisual.ao", now + cast,
                        rotation: (float)(activeBeam.Angle + Math.PI / 2));
                    break;
                case Dash or DashSlam:
                    cues.Add(new(now + .333, gen, skill, aim, Travel: duration));
                    if (skill == DashSlam)
                    {
                        // dash_endslam strikes in front of the feet, along the charge direction.
                        var slam = catalog.MonsterContact(Innocence, "ChannelAttackUnleash", seq);
                        double forward = slam?.Point?.ForwardCells ?? 0;
                        double facing = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                        var impact = (aim.X + (int)Math.Round(forward * Math.Cos(facing)),
                            aim.Y + (int)Math.Round(forward * Math.Sin(facing)));
                        impacts.Add(new(now + .333 + duration + (slam?.ContactMs ?? 966) / 1000d,
                            currentId, boss, impact, 18, Attack(runner, boss, skill), gen));
                    }
                    else
                        FireSparks(runner, boss, pos, aim, gen, seq, now + .333, duration);
                    break;
                case Blast:
                    // delayed_blast/rig.amd contacts 2033 ms after divineblast_delayed's release.
                    cues.Add(new(now + .166, gen, Blast, aim));
                    impacts.Add(new(now + .166 + 2.033, currentId, boss, aim, BossKits.AreaRadius(catalog, Blast, boss.Level) ?? 32,
                        Attack(runner, boss, skill), gen));
                    break;
                case Call:
                    double spread = 22 * Math.Sqrt(1 + stats[Stat.FirestormBaseAreaOfEffectPlusPct] / 100d);
                    var storm = new SkillCatalog.StormInfo(stats[Stat.BaseSkillEffectDuration],
                        stats[Stat.FireStormFireballDelayMs], spread, DamagePacket.Empty);
                    int index = 0;
                    foreach (var fall in StormFalls(storm, now + cast * 266 / 1333, aim, currentId, seq))
                        cues.Add(new(fall.At, gen, Call, fall.Cell, index++));
                    break;
                case Slam:
                    double contact = now + cast * 2099 / 3066;
                    for (int i = 0; i <= 5; i++)
                        cues.Add(new(contact + i * .09, gen, Slam, (pos.X + (aim.X - pos.X) * i / 5,
                            pos.Y + (aim.Y - pos.Y) * i / 5), i));
                    break;
                case Cleave:
                    impacts.Add(new(now + cast * 1033 / 2333, currentId, boss, pos, 30, Attack(runner, boss, skill), gen));
                    break;
                case Orb:
                    await SpawnTimedEffect(runner, effects, pos,
                        Art + "AvariusCasticusDivine/SS_projectile/channeling/channeling.ao", now + cast,
                        rotation: MathF.Atan2(aim.X - pos.X, pos.Y - aim.Y));
                    PurgingOrb(runner, boss, pos, aim, gen, seq, now, cast, 1 + stats[Stat.ThrownShieldNumAdditionalProjectiles]);
                    break;
                default:
                    if (skill == DivineFireball)
                        await SpawnTimedEffect(runner, effects, pos, Art + "AvariusCasticusDivine/spellcast/spellcast2.ao",
                            now + cast, rotation: MathF.Atan2(aim.X - pos.X, pos.Y - aim.Y));
                    FireVolley(runner, boss, pos, aim, skill, gen, seq, now, cast);
                    break;
            }
        }

        async Task StepAttacks(Player runner, SpawnedMonster boss, double now)
        {
            for (int i = 0; i < statueEnds.Length; i++)
            {
                if (statueEnds[i] == 0 || now < statueEnds[i]) continue;
                statueEnds[i] = 0;
                uint id = dormantStatueIds[i];
                if (!area.Monsters.TryGetValue(id, out var statue) || !Alive(statue)) continue;
                statue.ActionGeneration++;
                CancelMonsterAction(area, statue);
                statue.Walk.StopAt(now);
                statue.ScriptHeld = statue.EntranceGrace = true;
                statue.BusyUntil = double.PositiveInfinity;
                await SetMonsterTransition(runner, id, statue, 4, $"Guardian 0x{id:x} dormant");
                await SendWorldRecord(runner, id, [.. InstanceProtocol.StopMovement(id), .. InstanceProtocol.AnimationUpdate(id, 0, 4, 1)], null); // deactivate2
            }
            for (int i = 0; i < cues.Count;)
            {
                var cue = cues[i];
                if (cue.At > now) { i++; continue; }
                cues.RemoveAt(i);
                if (cue.Action != boss.ActionGeneration || MonsterActionFactor(boss, now) == 0) continue;
                switch (cue.Skill)
                {
                    case Raise:
                        await RaiseStatue(runner, now);
                        break;
                    case Dash or DashSlam:
                        boss.Walk.SlideToRoundedCell(boss.Walk.Position(now), cue.Spot, cue.Travel, cue.At);
                        await SendWorldRecord(runner, currentId, InstanceProtocol.MoveTo(currentId,
                            cue.Spot.X, cue.Spot.Y, (float)cue.Travel, InstanceProtocol.FollowTerrain), null);
                        break;
                    case Blast:
                        await SpawnTimedEffect(runner, effects, cue.Spot, Art + "delayed_blast/delayed_blast.ao", now + 4.9);
                        break;
                    case Orb:
                        await SpawnTimedEffect(runner, effects, cue.Spot,
                            Art + "SS_projectile/disperse/disperse_projectile.ao", now + .266);
                        break;
                    case Call:
                        await SpawnTimedEffect(runner, effects, cue.Spot, Art + $"firestorm/projectile{1 + cue.Index % 3}.ao", now + 3);
                        impacts.Add(new(cue.At + 2.133, currentId, boss, cue.Spot, 10, Attack(runner, boss, Call), null));
                        break;
                    case Slam:
                        bool end = cue.Index == 5;
                        await SpawnTimedEffect(runner, effects, cue.Spot, Art + (end ? "divine_slam/slam_explosion.ao" : "divine_slam/ground_hit.ao"), now + 1.2);
                        if (end)
                        {
                            var hit = Attack(runner, boss, Slam);
                            impacts.Add(new(now, currentId, boss, cue.Spot, 20, hit with { Damage = hit.Damage.Scale(1.5) }, cue.Action));
                        }
                        break;
                }
            }
            await ResolveHits(runner, impacts, effects, now, () => !stopped && !cleaned && Alive(boss));
        }

        async Task RaiseStatue(Player runner, double now)
        {
            int start = AreaRng(runner).Next(dormantStatueIds.Length);
            for (int i = 0; i < dormantStatueIds.Length; i++)
            {
                int slot = (start + i) % dormantStatueIds.Length;
                uint id = dormantStatueIds[slot];
                if (statueEnds[slot] > 0 || !area.Monsters.TryGetValue(id, out var statue) || !Alive(statue)) continue;
                statueEnds[slot] = now + 15;
                statue.EntranceGrace = statue.ScriptHeld = false;
                statue.BusyUntil = now + 1.5;
                statue.Aggro = true;
                await SetMonsterTransition(runner, id, statue, 3, $"Guardian 0x{id:x} raised");
                await SendWorldRecord(runner, id, InstanceProtocol.AnimationUpdate(id, 0, 6, 1), null); // emerge
                return;
            }
        }
    }
}
