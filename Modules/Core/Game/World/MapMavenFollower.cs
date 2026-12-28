using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;

public static partial class Game
{
    internal static class MapMavenFollower
    {
        const string Follower = "Metadata/Monsters/MavenBoss/TheMavenMapSupporter";
        const int Vines = 9722, Chill = 3574, Degen = 3575, Volatile = 3576, Beam = 3577;
        const int ChillGround = 5721, OrbFire = 749, Detonation = 2703, BeamContact = 9533;
        const ushort VineBuff = 1775, OrbFireBuff = 1780;
        const string MavenArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Maven/buffs/";
        static readonly int[] Casts = [Vines, Volatile, Chill, Degen, Beam];
        static readonly Store<InstanceState, Encounter> Encounters = new();

        internal static Func<Player, double, Task>? ForArea(Player p) =>
            MapModsOf(p)?.Get(Stat.MapSupporterMavenFollower) > 0 ? Encounters.GetValue(p.Instance, _ => new(p)).Tick : null;

        internal static Task Leaving(Player p) => Encounters.TryGetValue(p.Instance, out var encounter)
            ? encounter.Leave(p) : Task.CompletedTask;

        internal static IDisposable CleanupOnUnload() => new Cleanup();
        sealed class Cleanup : IDisposable
        {
            public void Dispose() { foreach (var entry in Encounters) entry.Value.Stop(); }
        }

        sealed record Actor(uint Id, SpawnedMonster Body);
        sealed class Orb(Actor actor, int cast, double spawned, (int X, int Y) at)
        {
            public readonly Actor Actor = actor;
            public readonly int Cast = cast;
            public readonly double Spawned = spawned;
            public readonly (int X, int Y) At = at;
            public readonly uint[] Beams = cast == Beam ? new uint[4] : [];
            public readonly Dictionary<Player, double> HitAfter = [];
            public double DetonateAt, MoveAfter;
            public (int X, int Y) DetonationPoint;
        }
        sealed class Tendrils((int X, int Y) at)
        {
            public (int X, int Y) Last = at;
            public int Stacks = 10;
            public double Travelled;
        }

        sealed class Encounter(Player first)
        {
            readonly GameArea area = first.Area;
            readonly InstanceState instance = first.Instance;
            readonly List<Orb> orbs = [];
            readonly List<TimedEffect> effects = [];
            readonly Dictionary<Player, Tendrils> vines = [];
            readonly SemaphoreSlim gate = new(1);
            readonly Dictionary<int, double> cooldown = [];
            Actor? maven;
            int castSlot;
            double nextStep, nextCast, nextMove, contactAt;
            Player? target;
            volatile bool stopped;
            bool retired;
            bool Current => CurrentGameWork && !stopped;

            Player[] Present(Player runner) => instance.PlayersExcept(runner.Id).Append(runner)
                .Where(p => !p.Closed && !p.LeavingArea && p.Connection.PlayerSent && ReferenceEquals(p.Area, area)).ToArray();
            static bool Active(Player p) => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p);

            static byte Level(Player p) => (byte)Math.Clamp(MapRunOf(p)?.Area.Level ?? 83, 1, 100);

            public async Task Tick(Player runner, double _)
            {
                if (!Current || runner.Paused || runner.Closed || runner.LeavingArea || !runner.Connection.PlayerSent
                    || !runner.AiEnabled || !IsMonsterRunner(runner)) return;
                await gate.WaitAsync();
                try
                {
                    double now = AreaTime(runner);
                    if (!Current || runner.LeavingArea || now < nextStep) return;
                    nextStep = now + .25;
                    var present = Present(runner);
                    await ExpireEffects(runner, effects, now);
                    await StepVines(present, now);
                    foreach (var orb in orbs.ToArray()) await StepOrb(runner, orb, present, now);
                    if (!Current || runner.LeavingArea || !present.Any(Active)) return;
                    if (maven is null || !MonsterPresent(runner, maven.Id, maven.Body))
                    {
                        if (Monsters.Find(Follower) is not { Supported: true } variety) return;
                        maven = await Spawn(runner, variety, Offset(runner, present.First(Active).Walk.Position(now), 16, Math.PI),
                            friendly: true);
                        nextCast = now + 3;
                        return;
                    }

                    if (target is not null)
                    {
                        if (now < contactAt) return;
                        var aimed = target;
                        target = null;
                        if (present.Contains(aimed) && Active(aimed))
                            await ResolveCast(runner, aimed, Casts[castSlot], now);
                        castSlot = (castSlot + 1) % Casts.Length;
                        return;
                    }
                    var here = maven.Body.Walk.Position(now);
                    var peer = present.Where(Active).MinBy(p => ArenaHazards.Distance(here, p.Walk.Position(now)))!;
                    var at = peer.Walk.Position(now);
                    double distance = ArenaHazards.Distance(here, at);
                    if (distance > 26 && now >= nextMove)
                    {
                        nextMove = now + 1;
                        await Move(runner, maven, ArenaHazards.Toward(at, here, 15), now);
                        return;
                    }
                    if (distance > 40 || now < nextCast || now < cooldown.GetValueOrDefault(Casts[castSlot])) return;
                    int effect = Casts[castSlot];
                    var catalog = SkillsFor(runner);
                    double seconds = catalog.CastMs(effect) / 1000d;
                    int? row = SkillCatalog.EffectAnimationRow(effect);
                    byte animation = row is >= 0 and <= byte.MaxValue ? (byte)row.Value : SummonAnimation;
                    byte? resolved = maven.Body.Variety is { } mavenVariety
                        ? ResolveMonsterSummonAnimation(catalog, mavenVariety.Id, animation)
                        : animation;
                    var actor = maven;
                    await SendWorldRecord(runner, actor.Id, [], null, atGate: () =>
                    {
                        if (!Current || !MonsterPresent(runner, actor.Id, actor.Body) || runner.Paused) return null;
                        double atGate = AreaTime(runner);
                        var stop = actor.Body.Walk.Position(atGate);
                        actor.Body.Walk.Order(stop.X, stop.Y, atGate);
                        return resolved is byte playAnim
                            ? [.. InstanceProtocol.ActionEnded(actor.Id),
                                .. InstanceProtocol.ActorAnimation(actor.Id, (float)seconds, playAnim)]
                            : InstanceProtocol.ActionEnded(actor.Id);
                    });
                    if (!Current || !MonsterPresent(runner, actor.Id, actor.Body)) return;
                    target = peer;
                    contactAt = AreaTime(runner) + seconds;
                    cooldown[effect] = now + catalog.CooldownMs(effect, 1) / 1000d;
                    // shortcut: the follower AI's idle gap is estimated; the cast times and skill cooldowns are native.
                    nextCast = contactAt + 2;
                }
                finally
                {
                    if (stopped && !retired) { retired = true; ClearStateLocked(null); }
                    gate.Release();
                }
            }

            async Task ResolveCast(Player runner, Player peer, int effect, double now)
            {
                var aim = peer.Walk.Position(now);
                if (effect == Vines)
                {
                    await SpawnTimedEffect(runner, effects, aim, MavenArt + "space_vines/aoe_grd.ao", now + 1.5);
                    foreach (var player in Present(runner).Where(p => Active(p) && ArenaHazards.Distance(aim, p.Walk.Position(now)) <= 20))
                    {
                        var at = player.Walk.Position(now);
                        if (!vines.TryGetValue(player, out var state)) vines[player] = state = new(at);
                        state.Last = at;
                        state.Stacks = 10;
                        state.Travelled = 0;
                        await UpdateTendrils(player, state);
                    }
                    return;
                }

                var catalog = SkillsFor(runner);
                if (MonsterSummonOf(catalog, effect, Level(runner)) is not { } summon
                    || Monsters.Find(summon.Variety) is not { Supported: true } variety) return;
                System.Diagnostics.Debug.Assert(summon.AtTarget && summon.Count > 0);
                double reach = 20 * (1 + (summon.PlacementRadiusPercent ?? 0) / 100d);
                double angle = AreaRng(runner).NextDouble() * Math.Tau;
                for (int i = 0; i < summon.Count && Current; i++)
                {
                    var at = Offset(runner, aim, reach, angle + Math.Tau * i / summon.Count);
                    if (await Spawn(runner, variety, at, friendly: false, summon) is { } actor)
                        orbs.Add(new(actor, effect, now, at));
                }
            }

            async Task<Actor?> Spawn(Player p, MonsterCatalog.Variety variety, (int X, int Y) at, bool friendly,
                SkillCatalog.MonsterSummonInfo? summon = null)
            {
                SpawnedMonster? body = null;
                uint id = await SpawnMonster(p, variety, Level(p), MonsterRarity.Normal, at.X, at.Y, friendly: friendly,
                    scripted: true, nonBlocking: true, extraStats: [(Stat.BaseCannotBeDamaged, 1)],
                    shape: obj => obj with { IsMinion = summon is not null },
                    ownedCurrent: () => Current,
                    owned: (_, m) =>
                    {
                        body = m;
                        m.NoRewards = m.DamageImmune = m.ExcludedFromRemaining = true;
                        if (summon is not null && maven is { } parent)
                            RegisterMonsterSummonLocked(m, parent.Id, parent.Body, summon);
                    });
                return id != 0 && body is not null ? new(id, body) : null;
            }

            static (int X, int Y) Offset(Player p, (int X, int Y) at, double distance, double angle)
            {
                var to = (X: at.X + (int)Math.Round(distance * Math.Cos(angle)), Y: at.Y + (int)Math.Round(distance * Math.Sin(angle)));
                return p.Layout.WalkableFor(to.X, to.Y, 0) ? to : p.Layout.Near(to);
            }

            Task Move(Player p, Actor actor, (int X, int Y) aim, double now)
            {
                var at = actor.Body.Walk.Position(now);
                if (!p.Layout.WalkableFor(aim.X, aim.Y, 0)) aim = p.Layout.Near(aim);
                if (!LockstepTakesMove(at, aim)) return Task.CompletedTask;
                return SendWorldRecord(p, actor.Id, [], null, atGate: () =>
                {
                    if (!Current || !MonsterPresent(p, actor.Id, actor.Body) || p.Paused) return null;
                    double atGate = AreaTime(p);
                    var here = actor.Body.Walk.Position(atGate);
                    if (!LockstepTakesMove(here, aim)) return null;
                    actor.Body.Walk.Order(aim.X, aim.Y, atGate);
                    ushort sequence = p.Connection.LockstepClient ? actor.Body.NextSequence() : p.NextActionSequence();
                    return InstanceProtocol.ActionStarted(actor.Id, here.X, here.Y, aim.X, aim.Y,
                        AtlasBosses.MoveSkill, sequence, p.MonsterOrderFlags);
                });
            }

            async Task StepVines(Player[] present, double now)
            {
                foreach (var (p, state) in vines.ToArray())
                {
                    if (!present.Contains(p) || p.PlayerLife == 0)
                    {
                        vines.Remove(p);
                        await ReleasePlayerDebuff(p, state);
                        continue;
                    }
                    var at = p.Walk.Position(now);
                    state.Travelled += ArenaHazards.Distance(state.Last, at);
                    state.Last = at;
                    // shortcut: use walking distance to break the native vines until the distance unit is measured.
                    int broken = (int)(state.Travelled / 3);
                    if (broken == 0) continue;
                    state.Travelled -= broken * 3;
                    state.Stacks -= broken;
                    if (state.Stacks > 0) await UpdateTendrils(p, state);
                    else
                    {
                        vines.Remove(p);
                        await ReleasePlayerDebuff(p, state);
                    }
                }
            }

            Task UpdateTendrils(Player p, Tendrils state) => HoldStackedPlayerDebuff(p, state, VineBuff, maven?.Id ?? p.Id,
                new Dictionary<uint, int>
                {
                    [Stat.GraspingVinesMovementSpeedPlusPctFinal] = -5 * state.Stacks,
                    [Stat.YourTravelSkillsAreDisabled] = 1,
                }, (ushort)state.Stacks);

            async Task StepOrb(Player runner, Orb orb, Player[] present, double now)
            {
                var body = orb.Actor.Body;
                // shortcut: cap orb lifetime until the native map AI's despawn timings are known.
                if (!Current || body.Dead || (orb.DetonateAt == 0 && now >= orb.Spawned + 9))
                {
                    await RemoveOrb(runner, orb, present);
                    return;
                }
                var at = body.Walk.Position(now);
                var target = present.Where(Active).MinBy(p => ArenaHazards.Distance(at, p.Walk.Position(now)));
                if (now < orb.Spawned + .7) return;
                var aim = target?.Walk.Position(now) ?? at;
                double reach = target is null ? double.PositiveInfinity : ArenaHazards.Distance(at, aim);
                switch (orb.Cast)
                {
                    case Volatile:
                        if (orb.DetonateAt == 0 && reach <= 7)
                        {
                            orb.DetonateAt = now + 1;
                            orb.DetonationPoint = at;
                            await SendWorldRecord(runner, orb.Actor.Id, [], null, atGate: () =>
                            {
                                if (!Current || !MonsterPresent(runner, orb.Actor.Id, body)) return null;
                                body.Walk.Teleport(at.X, at.Y, AreaTime(runner));
                                return [.. InstanceProtocol.ActionEnded(orb.Actor.Id),
                                    .. InstanceProtocol.Teleport(orb.Actor.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ)];
                            });
                        }
                        else if (orb.DetonateAt > 0 && now >= orb.DetonateAt)
                        {
                            var damage = SkillsFor(runner).HitDamage(Detonation, body.Level)
                                .Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Lightning, 100));
                            var point = orb.DetonationPoint;
                            await SpawnTimedEffect(runner, effects, point, MavenArt + "accelerating_volatiles/explode.ao", now + .5);
                            await HitOrb(runner, orb, Detonation, damage, p => ArenaHazards.Distance(p, point) <= 12);
                            await RemoveOrb(runner, orb, present);
                        }
                        break;
                    case Chill when reach <= 8:
                        if (GroundKindOf("Maelstorm", 8) is { } ground)
                        {
                            var catalog = SkillsFor(runner);
                            var stats = NativeMonsterSkillStats(catalog, ChillGround, body.Level);
                            int damage = NativeMonsterStat(stats, Stat.BaseColdDamageToDealPerMinute);
                            int duration = NativeMonsterStat(stats, Stat.BaseSkillEffectDuration);
                            await PlaceHostileGround(runner, orb.Actor.Id, ground,
                                new Dictionary<uint, int> { [Stat.BaseColdDamageTakenPerMinute] = damage }, at, ground.ArtCells, duration / 1000d);
                        }
                        await RemoveOrb(runner, orb, present);
                        break;
                    case Degen:
                        int dpm = NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(runner), OrbFire, body.Level), Stat.BaseFireDamageToDealPerMinute);
                        foreach (var peer in present)
                            if (Active(peer) && ArenaHazards.Distance(at, peer.Walk.Position(now)) <= 8)
                                await HoldPlayerDebuff(peer, orb, OrbFireBuff, orb.Actor.Id,
                                    new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = dpm });
                            else await ReleasePlayerDebuff(peer, orb);
                        break;
                    case Beam:
                        await StepBeams(runner, orb, present, now);
                        break;
                }

                if (target is not null && orb.Cast is (Volatile or Degen or Chill) && orb.DetonateAt == 0 && now >= orb.MoveAfter)
                {
                    orb.MoveAfter = now + .5;
                    await Move(runner, orb.Actor, aim, now);
                }
            }

            async Task HitOrb(Player runner, Orb orb, int effect, DamagePacket damage, Func<(int X, int Y), bool> inside)
            {
                var source = orb.Actor.Body;
                var attack = AtlasBosses.Attack(runner, source.Variety!, source.Level, effect) with { Damage = damage.Scale(.3) };
                await ArenaHazards.Hit(runner, orb.Actor.Id, source, attack, inside, () => Current && !source.Dead);
                foreach (var p in Present(runner).Where(p => !ReferenceEquals(p, runner)))
                    await ArenaHazards.Hit(p, orb.Actor.Id, source, attack, inside, () => Current && !source.Dead);
            }

            async Task StepBeams(Player runner, Orb orb, Player[] present, double now)
            {
                // shortcut: the native reach is 400 world units; use quarter-second samples until the orbit is measured.
                const double reach = 40;
                var ends = new (int X, int Y)[4];
                for (int i = 0; i < ends.Length; i++)
                {
                    double angle = (now - orb.Spawned) * Math.PI / 3 + i * Math.Tau / ends.Length;
                    ends[i] = (orb.At.X + (int)Math.Round(reach * Math.Cos(angle)), orb.At.Y + (int)Math.Round(reach * Math.Sin(angle)));
                    var beam = new BeamEffectObject(orb.At.X, orb.At.Y, orb.Actor.Id,
                        ends[i].X * BeamEffectObject.WorldPerCell, ends[i].Y * BeamEffectObject.WorldPerCell, 0, 424);
                    if (orb.Beams[i] == 0)
                    {
                        uint id = runner.TakeObjectId();
                        if (await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id,
                            InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), wake: true, awaitBirth: false))
                            orb.Beams[i] = id;
                    }
                    else
                    {
                        uint id = orb.Beams[i];
                        await SendWorldRecord(runner, id, InstanceEntities.BeamUpdate(id, beam), null);
                    }
                }
                bool Inside((int X, int Y) at) => ends.Any(end => AtlasBossFight.LineDistance(at, orb.At, end) <= 3);
                var body = orb.Actor.Body;
                var attack = AtlasBosses.Attack(runner, body.Variety!, body.Level, BeamContact);
                attack = attack with { Damage = attack.Damage.Scale(.3) };
                foreach (var p in present)
                {
                    if (!Active(p) || orb.HitAfter.GetValueOrDefault(p) > now || !Inside(p.Walk.Position(now))) continue;
                    orb.HitAfter[p] = now + 1;
                    await ArenaHazards.Hit(p, orb.Actor.Id, body, attack, Inside, () => Current && !body.Dead);
                }
            }

            async Task RemoveOrb(Player runner, Orb orb, Player[] present)
            {
                orbs.Remove(orb);
                orb.HitAfter.Clear();
                if (orb.Cast == Degen)
                    foreach (var p in present) await ReleasePlayerDebuff(p, orb);
                foreach (var beam in orb.Beams)
                    if (beam != 0) await SendWorldRemoval(runner, beam, null);
                await RetireMonsters(runner, [orb.Actor.Id]);
            }

            public async Task Leave(Player p)
            {
                await gate.WaitAsync();
                try
                {
                    if (vines.Remove(p, out var holder)) await ReleasePlayerDebuff(p, holder);
                    foreach (var orb in orbs)
                    {
                        orb.HitAfter.Remove(p);
                        if (orb.Cast == Degen) await ReleasePlayerDebuff(p, orb);
                    }
                    if (instance.PlayersExcept(p.Id).Any(q => !q.Closed && !q.LeavingArea && ReferenceEquals(q.Area, area))) return;
                    ClearStateLocked(p);
                }
                finally
                {
                    if (stopped && !retired) { retired = true; ClearStateLocked(null); }
                    gate.Release();
                }
            }

            public void Stop()
            {
                stopped = true;
                if (!gate.Wait(0)) return;
                try
                {
                    if (retired) return;
                    retired = true;
                    ClearStateLocked(null);
                }
                finally { gate.Release(); }
            }

            void ClearStateLocked(Player? fallback)
            {
                foreach (var (p, state) in vines.ToArray()) _ = ReleasePlayerDebuff(p, state);
                var peers = instance.PlayersExcept(0).ToArray();
                foreach (var orb in orbs.ToArray())
                    if (orb.Cast == Degen)
                        foreach (var p in peers) _ = ReleasePlayerDebuff(p, orb);
                var actors = orbs.Select(orb => orb.Actor).Concat(maven is { } actor ? [actor] : []).ToArray();
                var extraIds = effects.Select(fx => fx.Id)
                    .Concat(orbs.SelectMany(orb => orb.Beams))
                    .Where(id => id != 0).ToArray();
                vines.Clear();
                orbs.Clear();
                effects.Clear();
                maven = null;
                target = null;
                if (actors.Length == 0 && extraIds.Length == 0) return;
                if (area.Driven && !area.Owned) area.Defer(world => RetireEntities(world, actors, extraIds, fallback));
                else RetireEntities(area, actors, extraIds, fallback);
            }

            void RetireEntities(GameArea world, Actor[] actors, uint[] extraIds, Player? fallback)
            {
                foreach (var entry in actors)
                {
                    ForgetMonsterAction(world, entry.Body);
                    world.Monsters.Remove(entry.Id);
                    instance.World.MonsterOrigins.TryRemove(entry.Id, out _);
                    var remove = InstanceProtocol.RemoveObject(entry.Id);
                    if (world.Driven) world.Delta.RemoveSharedObject(entry.Id, remove);
                    else if (fallback is not null) world.Objects.RecordDirect(entry.Id, remove, AreaDelta.Kind.Remove, fallback);
                }
                foreach (uint id in extraIds)
                {
                    var remove = InstanceProtocol.RemoveObject(id);
                    if (world.Driven) world.Delta.RemoveSharedObject(id, remove);
                    else if (fallback is not null) world.Objects.RecordDirect(id, remove, AreaDelta.Kind.Remove, fallback);
                }
            }
        }
    }
}
