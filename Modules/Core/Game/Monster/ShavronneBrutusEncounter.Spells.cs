using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

internal sealed partial class ShavronneBrutusEncounter
{
    const int Bolt = 3804, Pulse = 6671, Warp = 5066, Storm = 5067, Levitate = 6673,
        Books = 6674, TargetBooks = 6675, Empower = 6691, Barrage = 6715, BookArc = 2322, Melee = 406;
    const string MarkerArt = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/teleport/shavteleport_book.ao";
    const string PulseChargeArt = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/ShavronneSlamSurge.ao";
    const string PulseArt = "Metadata/Effects/Spells/monsters_effects/act4/Shavronne/ShavronneSlam.ao";
    static readonly int[] BookEffects = [BookArc];

    sealed partial class Fight
    {
        readonly InstanceWorld world;
        readonly (int X, int Y)[] markerSpots;
        readonly List<TimedEffect> spellEffects = [];
        readonly Dictionary<uint, double> bookExpiry = [];
        readonly List<ArcContact> arcs = [];
        readonly HashSet<Game.ProjectileSession> flights = [];
        uint beamId;
        bool nextIsLevitation;
        Cast? pending;
        Volley? volley;

        sealed record ArcContact(double At, uint BookId, int Action, ushort Sequence, Player Target, MonsterAttack Attack);
        sealed record Cast(int Effect, int Generation, double At, (int X, int Y) Aim, bool Arriving = false);
        sealed record Volley(double Start, uint Target, int Generation, ushort Sequence, MonsterAttack Attack,
            SkillCatalog.MonsterClipContact Clip, (int X, int Y) Aim)
        {
            public int Released;
        }

        void RetireShots()
        {
            foreach (var session in flights)
                session.Runtime.Discard(use => use.Payload is HostileProjectileOffense shot && shot.MonsterId == shavId);
            flights.Clear();
        }

        async Task CancelSpells(Player runner)
        {
            RetireShots();
            arcs.Clear();
            pending = null;
            volley = null;
            beamEndsAt = 0;
            if (beamId != 0) await Game.SendWorldRemoval(runner, beamId, null);
            beamId = 0;
            await ClearAllEffects(runner, spellEffects);
        }

        static MonsterAttack Spell(Player runner, SpawnedMonster caster, int effect) =>
            BossKits.AttackFor(runner, caster.Variety!, caster.Level, effect, SkillIdFor(caster, effect))
                with { Effect = effect, Use = null };

        async Task StepShavronne(Player runner, SpawnedMonster shav, SpawnedMonster? brutus, Player target, double now)
        {
            shav.Target = target;
            if (pending != null || volley != null || !CanAct(shav, now)) return;
            var pos = shav.Walk.Position(now);
            var aim = target.Walk.Position(now);
            double distance = Distance(pos, aim);
            bool guarding = brutus is not null;

            if (brutus is not null && now >= nextEmpowerAt && Distance(pos, brutus.Walk.Position(now)) <= 85)
            {
                if (await CastAction(runner, shavId, shav, Empower, brutus.Walk.Position(now),
                    0.5 + runner.LockstepActionTail, now, "[Shavronne] Empower Beam", brutusId) is { } action)
                {
                    pending = new(Empower, action, now + 0.5, pos);
                    nextEmpowerAt = now + 20;
                    return;
                }
            }

            if (now >= nextTeleportAt)
            {
                // Both variants mark the floor. Only the unshielded caster leaves her position.
                int effect = guarding ? Storm : Warp;
                if (await CastAction(runner, shavId, shav, effect, aim, 2 + runner.LockstepActionTail, now,
                    guarding ? "[Shavronne] Lightning markers" : "[Shavronne] Teleport") is { } action)
                {
                    pending = new(effect, action, now + 1.166, aim);
                    nextTeleportAt = now + 12;
                    return;
                }
            }

            if (!guarding && now >= nextPulseAt && distance <= 36)
            {
                if (await CastAction(runner, shavId, shav, Pulse, aim, 3.2 + runner.LockstepActionTail, now,
                    "[Shavronne] Lightning Pulse", attackInPlace: true) is { } action)
                {
                    // The charge rig lasts to the spellcast_aoe_fast contact.
                    double impact = now + 2.233;
                    await SpawnTimedEffect(runner, spellEffects, pos, PulseChargeArt, impact);
                    var attack = Spell(runner, shav, Pulse);
                    double radius = BossKits.AreaRadius(Game.SkillsFor(runner), Pulse, shav.Level) ?? 32;
                    hits.Add(new(impact, shavId, shav, pos, radius, attack, action, PulseArt, 1));
                    nextPulseAt = now + 10;
                    return;
                }
            }

            if (now >= nextBookAt && books.Count <= 2)
            {
                int effect = guarding ? TargetBooks : Books;
                var centre = guarding ? aim : pos;
                if (await CastAction(runner, shavId, shav, effect, centre, 2 + runner.LockstepActionTail, now,
                    guarding ? "[Shavronne] Summon Tomes on target" : "[Shavronne] Summon Tomes",
                    targetObjectId: guarding ? target.Id : null) is { } action)
                {
                    pending = new(effect, action, now + 1.166, centre);
                    nextBookAt = now + 8;
                    return;
                }
            }

            if (!guarding && now >= nextBarrageAt && distance <= 80)
            {
                int effect = nextIsLevitation ? Levitate : Barrage;
                if (await StartVolley(runner, shav, target, effect, now))
                {
                    nextBarrageAt = now + 20;
                    nextIsLevitation = !nextIsLevitation;
                    return;
                }
            }
            if (distance <= 85 && await StartVolley(runner, shav, target, Bolt, now))
                return;

            // Basic melee/chase fallback when Shavronne is fighting directly (never while guarding Brutus in her circle).
            if (!guarding)
                nextShavChaseAt = await StepChaseOrMelee(runner, shavId, shav, target, now, nextShavChaseAt, hits, meleeScale: 1.0);
        }

        async Task<bool> StartVolley(Player runner, SpawnedMonster shav, Player target, int effect, double now)
        {
            var catalog = Game.SkillsFor(runner);
            var (key, label) = effect switch
            {
                Levitate => ("SpellProjectileUpward", "Levitating Projectile"),
                Barrage => ("Snipe", "Projectile Barrage"),
                _ => ("SpellProjectile", "Lightning Projectile"),
            };
            var shot = catalog.MonsterProjectile(Bolt);
            if (effect == Levitate)
            {
                if (catalog.Projectile("Metadata/Projectiles/ShavronneLevitatingProjectile") is not { } art) return false;
                shot = new(art.Id, art.Speed, true, 2)
                {
                    AreaRadius = BossKits.AreaRadius(catalog, effect, shav.Level) ?? 13,
                    LandingArt = ProjectileExplodeArt,
                };
            }
            if (shot is null) return false;
            var aim = target.Walk.Position(now);
            double duration = catalog.CastTimeMs(effect) / 1000d;
            ushort sequence = 0;
            if (await CastAction(runner, shavId, shav, effect, aim, duration + runner.LockstepActionTail, now,
                $"[Shavronne] {label}", target.Id, attackInPlace: true, onStarted: seq => sequence = seq) is not { } action)
                return false;
            var clip = catalog.MonsterContact(Shavronne, key, sequence);
            if (clip is not { ContactMs: not null, LengthMs: > 0 }) return true;
            var attack = Spell(runner, shav, effect) with
            {
                Projectile = shot, Seconds = duration, Range = 85, AreaRadius = shot.AreaRadius,
            };
            volley = new(now, target.Id, action, sequence, attack, clip, aim);
            return true;
        }

        // Re-aim the repeated shots on each hand contact. Once released, the projectile runtime
        // owns flight, terrain collision, damage and presentation to each player in the instance.
        void ReleaseShots(Player runner, SpawnedMonster shav, Volley cast, double now)
        {
            if (cast.Generation != shav.ActionGeneration)
            {
                volley = null;
                return;
            }
            var clip = cast.Clip;
            var contacts = clip.Contacts;
            int count = contacts?.Count ?? 1;
            while (cast.Released < count)
            {
                var (ms, point) = contacts?[cast.Released] ?? (clip.ContactMs!.Value, clip.Point);
                double fraction = ms / (double)clip.LengthMs;
                if (now < cast.Start + fraction * cast.Attack.Seconds) return;
                var players = ActivePlayers(runner);
                var target = players.FirstOrDefault(p => p.Id == cast.Target && p.PlayerLife > 0);
                if (target is null) break;
                var aim = cast.Attack.Effect == Bolt ? cast.Aim : target.Walk.Position(now);
                var attack = cast.Attack;
                if (attack.Effect == Barrage)
                    attack = attack with { Release = new(clip.Animation, fraction, point, false) };
                using (Game.ProjectileMutation(target))
                    Game.ReleaseSharedVolley(target, shavId, shav, attack, attack.Projectile!, cast.Generation, aim, cast.Sequence);
                foreach (var p in players)
                    if (p.ProjectileRuntime is Game.ProjectileSession session) flights.Add(session);
                cast.Released++;
            }
            volley = null;
        }

        async Task StepSpells(Player runner, SpawnedMonster shav, bool brutusAlive, double now)
        {
            await ExpireEffects(runner, spellEffects, now);
            if (beamId != 0 && (!brutusAlive || now >= beamEndsAt))
            {
                await Game.SendWorldRemoval(runner, beamId, null);
                beamId = 0;
            }
            if (volley is { } active) ReleaseShots(runner, shav, active, now);
            if (pending is not { } cast || now < cast.At) return;
            pending = null;
            if (shav.ActionGeneration != cast.Generation) return;
            if (cast.Effect == Empower)
            {
                if (!brutusAlive || !area.Monsters.TryGetValue(brutusId, out var partner)) return;
                beamEndsAt = now + 8;
                beamId = await UpdateBeam(runner, beamId, shavId, shav.Walk.Position(now), brutusId,
                    partner.Walk.Position(now), 47, () => !stopped && Alive(shav) && Alive(partner));
            }
            else if (cast.Effect is Books or TargetBooks)
            {
                double angle = Rng.NextDouble() * Math.Tau;
                for (int i = 0; i < 2; i++)
                {
                    var spot = RingSpot(runner, cast.Aim, angle + i * Math.PI, 12);
                    uint id = await SpawnAdd(runner, LightningBook, shav.Level, spot, shavId, books,
                        ownedCurrent: () => !stopped && !cleaned && Alive(shav));
                    if (id == 0 || !area.Monsters.TryGetValue(id, out var book)) continue;
                    await BindEffects(runner, id, book, BookEffects);
                    book.BusyUntil = now + 0.766;
                    bookExpiry[id] = now + 16;
                }
            }
            else if (cast.Arriving)
            {
                await Reposition(runner, shavId, shav, cast.Aim, now, "[Shavronne] Reposition");
                shav.BusyUntil = now + 0.249;
            }
            else if (cast.Effect is Warp or Storm)
                await MarkFloor(runner, shav, cast, now);
        }

        async Task MarkFloor(Player runner, SpawnedMonster shav, Cast cast, double now)
        {
            // Draw without replacement from the rooftop's TeleportMarker placements.
            const int markerCount = 14;
            var spots = markerSpots.Where(p => Distance(p, arenaCenter) <= 100).ToList();
            for (int i = spots.Count; i < markerCount; i++)
                spots.Add(RingSpot(runner, arenaCenter, i * Math.Tau / markerCount, i % 2 == 0 ? 25 : 50));
            for (int i = 0; i < markerCount; i++)
            {
                int pick = Rng.Next(i, spots.Count);
                (spots[i], spots[pick]) = (spots[pick], spots[i]);
            }

            double strike = now + 3;
            if (cast.Effect == Warp)
            {
                // Prefer an interior landing with clearance for the caster, away from the railing.
                var from = shav.Walk.Position(now);
                var dest = spots.Take(markerCount).FirstOrDefault(p => Distance(p, arenaCenter) <= 50
                    && Distance(p, from) > 15 && !runner.Barrier.Contains(p)
                    && runner.Layout.WalkableFor(p.X, p.Y, Math.Max(1, shav.Variety!.ObjectSize - 1)),
                    RingSpot(runner, arenaCenter, Rng.NextDouble() * Math.Tau, 24));
                pending = cast with { At = strike, Aim = dest, Arriving = true };
            }
            var attack = Spell(runner, shav, cast.Effect);
            for (int i = 0; i < markerCount; i++)
            {
                var at = spots[i];
                await SpawnTimedEffect(runner, spellEffects, at, MarkerArt, strike);
                // Reposition already plays the explosion at the destination.
                hits.Add(new(strike, shavId, shav, at, 12, attack, null,
                    pending?.Aim == at ? null : TeleportInArt, 1));
            }
        }

        async Task StepBooks(Player runner, double now)
        {
            for (int i = arcs.Count - 1; i >= 0; i--)
            {
                var arc = arcs[i];
                if (now < arc.At) continue;
                arcs.RemoveAt(i);
                if (arc.Target.Area == area && !arc.Target.LeavingArea && !arc.Target.Closed
                    && area.Monsters.TryGetValue(arc.BookId, out var caster) && Alive(caster))
                    await Game.MonsterContact(arc.Target, arc.BookId, caster, arc.Action, arc.Sequence, arc.Attack);
            }
            if (now < nextBookPulseAt || books.Count == 0) return;
            nextBookPulseAt = now + 1.5;
            foreach (uint id in books.ToArray())
            {
                if (!area.Monsters.TryGetValue(id, out var book) || !Alive(book) || now >= bookExpiry.GetValueOrDefault(id))
                {
                    if (Alive(book)) await RetireMonsters(runner, [id]);
                    books.Remove(id);
                    bookExpiry.Remove(id);
                    continue;
                }
                if (!CanAct(book!, now)) continue;
                var attack = Spell(runner, book!, BookArc);
                var nearby = NearestLivingTarget(runner, book!.Walk.Position(now), now, attack.Range, id);
                if (nearby is null) continue;
                ushort sequence = 0;
                if (await CastAction(runner, id, book, BookArc, nearby.Walk.Position(now), 0.5, now,
                    "[Tome of Thunder] Arc", nearby.Id, attackInPlace: true, onStarted: seq => sequence = seq) is { } action)
                    arcs.Add(new(now + 0.19, id, action, sequence, nearby, attack));
            }
        }
    }
}
