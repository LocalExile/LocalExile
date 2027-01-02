using GameServer.Core.Projectiles;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;
using static Program;

public static partial class InnocenceEncounter
{
    sealed partial class Fight
    {
        static readonly int[] RapidContacts = [1666, 1732, 1799, 1866, 1932];
        static readonly int[] SpellContacts = [500, 566, 633], Spell2Contacts = [566, 700, 833], Spell3Contacts = [466, 533, 600];

        static SkillCatalog.MonsterProjectileInfo Shot(Player player, string name)
        {
            var catalog = SkillsFor(player);
            var row = catalog.Projectile("Metadata/Projectiles/" + name)!.Value;
            return new(row.Id, row.Speed, false, catalog.ProjectileContactCells(row.Id) ?? 2);
        }

        void FireVolley(Player runner, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) aim,
            int skill, int action, ushort seq, double now, double cast)
        {
            bool rapid = skill == Rapid;
            var key = skill switch
            {
                Rapid => "SpellProjectile",
                6287 => "SpellProjectileUpwardLightning",
                6289 => "SpellProjectileChaos",
                _ => "SpellProjectileFire",
            };
            var clip = SkillsFor(runner).MonsterContact(boss.Variety!.Id, key, seq);
            var frames = clip is { LengthMs: > 0, Contacts.Count: > 0 } ? clip.Contacts : null;
            // Older extracts can lack the individual contact frames.
            var fallback = skill switch { Rapid => RapidContacts, 6287 => Spell2Contacts, 6289 => Spell3Contacts, _ => SpellContacts };
            var shot = Shot(runner, rapid ? "AvariusRapidProjectile" : "AvariusCasticusFireball");
            var attack = Attack(runner, boss, skill) with { Projectile = shot, Ranged = true };
            double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
            var (sin, cos) = Math.SinCos(angle);
            double halfDistance = Distance(from, aim) / 2;
            int count = frames?.Count ?? fallback.Length;
            for (int i = 0; i < count; i++)
            {
                var point = frames?[i].Point;
                double fraction = frames is null ? fallback[i] / (rapid ? 2666d : 1500d) : frames[i].Ms / (double)clip!.LengthMs;
                double forward = Math.Min(point?.ForwardCells ?? 0, halfDistance);
                double side = point is { } contact ? contact.X / WorldUnits.PerCell : rapid ? 0 : (i - 1) * 5;
                var origin = (from.X + (int)Math.Round(forward * cos - side * sin),
                    from.Y + (int)Math.Round(forward * sin + side * cos));
                var end = aim;
                if (rapid)
                {
                    // The five points of the pentacle emit a piercing fan. Fireballs converge instead.
                    double a = angle + (i - (count - 1) / 2d) * Math.PI / 48;
                    end = (origin.Item1 + (int)Math.Round(100 * Math.Cos(a)), origin.Item2 + (int)Math.Round(100 * Math.Sin(a)));
                }
                var bolt = frames is null ? attack : attack with { Release = new(clip!.Animation, fraction, point, false) };
                Release(runner, boss, bolt, action, seq, origin, end, now + cast * fraction);
            }
        }

        void FireSparks(Player runner, SpawnedMonster boss, (int X, int Y) start, (int X, int Y) end,
            int action, ushort seq, double now, double duration)
        {
            var attack = Attack(runner, boss, Spark) with { Projectile = Shot(runner, "AvariusSpark"), Ranged = true };
            var stats = GolemData.Skill(SkillsFor(runner), Spark, boss.Level).Stats;
            int count = 1 + stats[Stat.NumberOfAdditionalProjectiles];
            for (int i = 0; i < count; i++)
            {
                var origin = (start.X + (end.X - start.X) * i / count, start.Y + (end.Y - start.Y) * i / count);
                var aim = RingSpot(runner, origin, AreaRng(runner).NextDouble() * Math.Tau, 36);
                Release(runner, boss, attack, action, seq, origin, aim, now + duration * i / count,
                    spark: (i, stats[Stat.BaseSkillEffectDuration] / 1000d, stats.GetValueOrDefault(Stat.SparkRandomDurationPct)));
            }
        }

        void PurgingOrb(Player runner, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) aim,
            int action, ushort seq, double now, double cast, int count)
        {
            var carrier = Shot(runner, "AvariusSuperProjectile");
            var attack = Attack(runner, boss, Orb) with { Projectile = carrier, Ranged = true };
            // supersuperprojectile has one delivery contact and five pairs 100 ms apart.
            double scale = cast / 4666;
            double angle = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
            double distance = Math.Min(22, Distance(from, aim));
            var centre = WalkableNear(runner, (from.X + (int)Math.Round(distance * Math.Cos(angle)),
                from.Y + (int)Math.Round(distance * Math.Sin(angle))));
            double flight = scale * (2166 - 1199);
            Release(runner, boss, attack, action, seq, from, centre, now + scale * 1199, flight: flight);
            attack = attack with { Projectile = Shot(runner, "AvariusSuperProjectileNova") };
            for (int ring = 0; ring < 10; ring++)
            {
                double at = now + scale * (2166 + ring / 2 * 500 + ring % 2 * 100);
                if (ring % 2 == 0) cues.Add(new(at, action, Orb, centre));
                Release(runner, boss, attack, action, seq, centre, aim, at, ringCount: count,
                    offset: angle + ring % 2 * Math.PI / count);
            }
        }

        void Release(Player runner, SpawnedMonster boss, MonsterAttack attack, int action, ushort seq,
            (int X, int Y) origin, (int X, int Y) aim, double at, double flight = 0, int ringCount = 0, double offset = 0,
            (int Index, double Life, int Variation)? spark = null)
        {
            uint id = currentId;
            flights.RemoveWhere(session => !session.Active);
            var actor = ActionActor(runner);
            var party = new PartyShot();
            foreach (var player in ActivePlayers(runner))
            {
                var session = ProjectilesFor(player);
                using var mutation = ProjectileMutation(player, advance: flights.Add(session));
                session.Schedule(ProjectileRuntime.Time(at),
                    () => !stopped && !cleaned && MonsterActionCurrent(player, id, boss, action) && !InGracePeriod(player),
                    () =>
                    {
                        var use = MonsterProjectileUse(session, id, boss, party.For(attack, player),
                            attack.Projectile!, action,
                            orderedAim: aim, sequence: seq, releasedFrom: origin, hideVisual: player != actor);
                        var profile = use.Profile;
                        if (flight > 0)
                        {
                            double range = Math.Max(1, Distance(origin, aim));
                            profile = profile with { Range = range, Speed = range / flight, DirectDamage = false, StopOnEnemy = false };
                        }
                        else if (ringCount > 0)
                        {
                            // A ring is one emission. Overlapping fireballs share the contact gate.
                            var ends = new ProjectileVector[ringCount];
                            for (int i = 0; i < ends.Length; i++)
                            {
                                double angle = offset + Math.Tau * i / ringCount;
                                double dx = Math.Cos(angle), dy = Math.Sin(angle);
                                double range = RangeToDormantStatue(origin, dx, dy, at, 120);
                                ends[i] = new(origin.X + range * dx, origin.Y + range * dy);
                            }
                            return use with { Profile = profile with { Count = ringCount }, ProjectileTargets = ends };
                        }
                        else if (attack.Effect == Rapid)
                            profile = profile with { Pierce = -1 };
                        else if (spark is { } leg)
                        {
                            var speed = profile.Speed;
                            profile = profile with
                            {
                                Legs = _ => new SparkLegs(seq, leg.Index, id, leg.Life, leg.Variation, speed),
                                LegLeash = 150,
                            };
                        }
                        return use with { Profile = profile };
                    });
            }
        }

        // AvariusStatue.ao has a square projectile hull extending four cells in each direction.
        double RangeToDormantStatue((int X, int Y) from, double dx, double dy, double at, double range)
        {
            for (int i = 0; i < dormantStatueIds.Length; i++)
            {
                if (statueEnds[i] != 0 || !area.Monsters.TryGetValue(dormantStatueIds[i], out var statue) || !Alive(statue)) continue;
                var pos = statue.Walk.Position(at);
                double near = 0, far = range;
                bool Crosses(double delta, double direction)
                {
                    if (Math.Abs(direction) < 1e-6) return Math.Abs(delta) <= 4;
                    double a = (delta - 4) / direction, b = (delta + 4) / direction;
                    near = Math.Max(near, Math.Min(a, b));
                    far = Math.Min(far, Math.Max(a, b));
                    return near <= far;
                }
                if (Crosses(pos.X - from.X, dx) && Crosses(pos.Y - from.Y, dy))
                    range = Math.Min(range, Math.Max(.1, near));
            }
            return range;
        }
    }
}
