using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int SpectreIceRuneTrap = 8464;
    const int SpectreCausticTrap = 2146;
    const int AstralProjectileCast = 12736, AstralProjectileImpact = 12737,
        AstralMineImpact = 12738, AstralMineCast = 12739, PustuleCast = 12743, PustuleImpact = 12744,
        DruidicFlaskCast = 3872, DruidicFlaskImpact = 7498;
    const int SpectreDelayedBlast = 2731, SpectreFrostBomb = 5362, SpectreSolarCannon = 8467;
    public sealed partial class ProjectileSession
    {
        const string SolarCannonArt = "Metadata/Effects/Spells/monsters_effects/act8/Special_Beam_Cannon/fire/";
        const double SolarBeamContact = .598517;

        internal void MarkSpectreSolarCannon(GolemState.Action action, double windup)
        {
            var at = action.Aim;
            Effect(at.X, at.Y, SolarCannonArt + "marker.ao", ProjectileRuntime.Time(windup + SolarBeamContact),
                action.Ability.Radius);
        }

        internal void ReleaseSpectreSolarCannon(GolemState.Golem spectre, GolemState.Action action, double now)
        {
            var at = action.Aim;
            bool Current() => SpectreStrikeCurrent(spectre) && spectre.Monster.ActionGeneration == action.Generation;
            Runtime.Schedule(Math.Max(Runtime.Now, ProjectileRuntime.Time(now)), () =>
            {
                if (!Current()) return;
                Effect(at.X, at.Y, SolarCannonArt + "fire_beam.ao", ProjectileRuntime.Time(1), action.Ability.Radius);
                Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(SolarBeamContact), () =>
                {
                    if (!SpectreStrikeCurrent(spectre)) return;
                    Effect(at.X, at.Y, SolarCannonArt + "firebeamnova.ao", ProjectileRuntime.Time(.75), action.Ability.Radius);
                    HitSpectreStrike(spectre, action.Ability, at);
                });
            });
        }

        internal void ReleaseTentacleSnipe(GolemState.Golem fighter, GolemState.Action action, double now)
        {
            if (fighter.Monster.Variety is not { } variety
                || SkillsFor(Player).MonsterContactPool(variety.Id, "Snipe")?.FirstOrDefault() is not { LengthMs: > 0 } clip
                || NamedProjectile(SkillsFor(Player), "Metadata/Projectiles/FemaleDemonRangedGeometryProjectile") is not { } shot)
                return;
            bool ahead = action.Ability.Effect == TentacleSnipeAhead;
            var events = MonsterCombos.DedupeEvents(clip.Events).Where(e => e.Name is "proj_left" or "proj_right").ToArray();
            if (events.Length == 0) return;
            var first = events.Min(e => e.Ms);
            double remainder = Math.Max(0, fighter.Monster.BusyUntil - now);
            foreach (var tick in events)
            {
                bool left = tick.Name == "proj_left";
                int effect = (ahead ? 1842 : 1840) + (left ? 0 : 1);
                double delay = remainder * Math.Max(0, tick.Ms - first) / Math.Max(1, clip.LengthMs - first);
                Runtime.Schedule(Math.Max(Runtime.Now, ProjectileRuntime.Time(now + delay)), () =>
                {
                    if (!SpectreStrikeCurrent(fighter) || fighter.Monster.ActionGeneration != action.Generation
                        || fighter.Abilities.FirstOrDefault(a => a.Effect == effect) is not { } payload) return;
                    double at = ProjectileWorldTime(Player);
                    if (MonsterActionFactor(fighter.Monster, at) <= 0) return;
                    var from = fighter.Monster.Walk.Position(at);
                    var aim = action.Victim is { Dead: false } victim ? victim.Walk.Position(at) : action.Aim;
                    double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
                    var origin = MonsterCombos.ComputeEventOrigin(from, tick.Point, facing);
                    // GeometryProjectiles[19/20] rotate the forward version by opposite 20-degree offsets.
                    double angle = facing + (ahead ? (left ? 20 : -20) * Math.PI / 180 : 0);
                    var destination = (origin.X + (int)Math.Round(40 * Math.Cos(angle)),
                        origin.Y + (int)Math.Round(40 * Math.Sin(angle)));
                    GolemLaunch(Player, fighter, payload with { Projectile = shot }, destination, at, releaseFrom: origin);
                });
            }
        }

        internal void ReleaseSpectreThicketSlam(GolemState.Golem fighter, GolemState.Action action, double now)
        {
            var ability = action.Ability;
            var origin = fighter.Monster.Walk.Position(now);
            var direction = GroundSlamWave.Direction(origin, action.Aim);
            int Get(uint key) => GolemStat(ability.Stats, key);
            double reach = GroundSlamWave.Length((int)Math.Round(ability.Radius), Get(Stat.ActiveSkillBaseRadiusPlus));
            double angle = GroundSlamWave.HalfAngle(Get);
            int bonus = Get(Stat.GroundslamDamageToCloseTargetsPlusPctFinal);
            if (reach <= 0) return;
            long start = Math.Max(Runtime.Now, ProjectileRuntime.Time(now));
            double last = -1;
            var attempted = new HashSet<uint>();
            Advance(start);

            void Advance(long time) => Runtime.Schedule(time, () =>
            {
                if (!SpectreStrikeCurrent(fighter)) return;
                var at = ProjectileWorldTime(Player);
                double front = Math.Min(reach, (Runtime.Now - start) / (double)ProjectileRuntime.QuantaPerSecond
                    * GroundSlamWave.CellsPerSecond);
                bool hit = false;
                foreach (var (id, target) in Player.Area.MonstersNear(origin, front).ToArray())
                {
                    var cell = target.Walk.Position(at);
                    double distance = Dist(origin, cell);
                    if (!target.Hostile || target.Dead || distance <= last
                        || !GroundSlamWave.Covers(direction, origin, cell, angle, front)
                        || TraceTerrain(Vector(origin), Vector(cell)) is not null || !attempted.Add(id)) continue;
                    hit |= ResolveGolemHitLocked(Player, fighter, ability, id, target, at,
                        GroundSlamWave.CloseHitMultiplier(distance, reach, bonus), false);
                }
                if (hit) Enqueue(() => PublishMinionOutcomes(Player));
                last = front;
                if (front < reach) Advance(Runtime.Now + ProjectileRuntime.Time(.025));
            });
        }


    }

    const int AstralMineMax = 3, NavalGeyserCount = 5;
    const double NavalGeyserContactInterval = .15, NavalGeyserArm = 1;
    const string CannibalGeyserArt = "Metadata/Effects/Spells/corpse_eruption/CorpseEruptionGroundFX.ao";
    const string CannibalGeyserProjectile = "Metadata/Projectiles/CorpseEruptionProjectile";
    const string NavalGeyserArt = "Metadata/Effects/Spells/monsters_effects/League_Heist/bosses/admiralDarnaw/geyser.ao";
    const double AstralMineArm = .35, AstralMineChainDelay = .18, PustuleGrowth = .8, MarkerLifetime = 4;
    const string MineMarker = "Metadata/Effects/Spells/barrage_mine/targetzone.ao";
    const string PustuleMarker = "Metadata/Effects/Spells/monsters_effects/League_Faridun/FaridunWarlock/SwarmPustules/pustule_explode.ao";

    sealed record SpectreTimedPayload(uint Id, int Effect, int Group, (int X, int Y) At, double Arm, double Until)
    {
        public GolemState.Ability? EchoImpact;
        public double Next = Arm;
        public double Spacing;
        public double ChainAt = double.PositiveInfinity;
    }
    sealed class SpectrePayloadSet
    {
        public readonly List<SpectreTimedPayload> Active = [];
        public int Group;
    }
    static readonly RuleTable<GolemState.Golem, SpectrePayloadSet> SpectreTimedPayloads = new();

    static bool ReleaseSpectreTimedPayloadLocked(Player player, GolemState.Golem spectre, GolemState.Action action, double now)
    {
        int effect = action.Ability.Effect;
        if (effect is 5276 or 5285)
        {
            var ability = action.Ability;
            int Own(uint key) => GolemStat(ability.Stats, key);
            int count = Math.Clamp(1 + Own(Stat.NumberOfAdditionalArrows)
                + spectre.Monster.Effects[Stat.NumberOfAdditionalArrows], 1, 16);
            double spacing = Math.Max(0, Own(Stat.BlastRainArrowDelayMs)) / 1000d;
            const double fallTime = .35;
            var points = RainLandings("BlastRain", ProjectileSession.Vector(action.Aim), count,
                Math.Max(0, ability.Radius - 1), [], AreaRng(player));
            for (int i = 0; i < points.Count; i++)
            {
                var cell = ((int)Math.Round(points[i].X), (int)Math.Round(points[i].Y));
                double due = now + fallTime + i * spacing;
                spectre.Pulses.Add(new(ability, cell, due, 1, Once: true) { Next = due });
            }
            return true;
        }
        if (effect == SpectreIceRuneTrap)
        {
            var ability = action.Ability;
            var attack = ability.Attack with { Effect = effect };
            ProjectilesFor(player).Enqueue(() => ThrowMonsterTraps(player, spectre.Id, spectre.Monster,
                attack, attack, action.Aim, (spectre, ability)));
            return true;
        }
        if (effect == SpectreCausticTrap)
        {
            var ability = action.Ability;
            double seconds = GolemStat(ability.Stats, Stat.BaseSkillEffectDuration) / 1000d;
            System.Diagnostics.Debug.Assert(seconds > 0 && GolemStat(ability.Stats, Stat.BaseTrapDuration) > 0);
            if (seconds <= 0) return true;
            var attack = ability.Attack with { Effect = effect };
            var ground = new MonsterGroundSpec("CausticCloud", GolemStat(ability.Stats, Stat.GroundCausticArtVariation),
                new Dictionary<uint, int>(), ability.Radius, seconds, ClientDrawn: true);
            ProjectilesFor(player).Enqueue(() => ThrowMonsterTraps(player, spectre.Id, spectre.Monster,
                attack, attack with { Ground = ground }, action.Aim, (spectre, ability)));
            return true;
        }
        if (effect is AstralProjectileCast or DruidicFlaskCast)
        {
            int impactEffect = effect == AstralProjectileCast ? AstralProjectileImpact : DruidicFlaskImpact;
            if (spectre.Abilities.FirstOrDefault(a => a.Effect == impactEffect) is { } impact
                && action.Ability.Projectile is { } flight)
                GolemLaunch(player, spectre, MinionEchoImpact(spectre, action, impact with { Projectile = flight }), action.Aim, now);
            return true;
        }
        if (effect == SpectreSolarCannon)
        {
            ProjectilesFor(player).ReleaseSpectreSolarCannon(spectre, action, now);
            return true;
        }
        if (effect == SpectreFrostBomb)
        {
            ProjectilesFor(player).ReleaseSpectreFrostBomb(spectre, action.Ability, action.Aim);
            return true;
        }
        bool stormCall = effect is 3062 or 3063;
        if (!stormCall && effect is not (AstralMineCast or PustuleCast or NavalGeyserCast or CannibalCremation or SpectreDelayedBlast)) return false;
        if (!GolemCurrent(player, spectre)) return true;
        var markers = SpectreTimedPayloads.GetOrCreateValue(spectre);
        int group = ++markers.Group;
        var at = action.Aim;
        if (stormCall)
        {
            int Own(uint key) => GolemStat(action.Ability.Stats, key);
            double delay = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => spectre.Monster.Effects[key], Own);
            var (loop, _) = StormCallArt(Own(Stat.SkillArtVariation));
            System.Diagnostics.Debug.Assert(Own(Stat.BaseSkillEffectDuration) == 1000);
            Place(at, effect, delay, loop ?? "Metadata/Effects/Spells/monsters_effects/storm_call/stormcall_idle.ao",
                duration: Math.Max(MarkerLifetime, delay + 1));
            return true;
        }
        if (effect == CannibalCremation)
        {
            var ability = action.Ability;
            if (!CannibalEmpowered(player, spectre, now) || action.Victim is not { } corpse
                || !ReferenceEquals(corpse, player.Area.Monsters.GetValueOrDefault(action.Target)) || !ScavengingCorpse(corpse)
                || Dist(spectre.Monster.Walk.Position(now), corpse.Walk.Position(now)) > ability.Attack.Range
                || NamedProjectile(SkillsFor(player), CannibalGeyserProjectile, lobbed: true) is null) return true;
            var stats = spectre.Monster.Effects;
            int Own(uint key) => GolemStat(ability.Stats, key);
            int limit = Own(Stat.CorpseErruptionBaseMaximumNumberOfGeyers);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => stats[key], Own);
            double rate = 1 + (Own(Stat.CremationFiresProjectilesFasterPlusPctFinal)
                + stats[Stat.CremationFiresProjectilesFasterPlusPctFinal]) / 100d;
            int interval = Own(Stat.CremationBaseFiresProjectileEveryXMs);
            if (limit <= 0 || duration <= 0 || rate <= 0 || interval <= 0) return true;
            int count = Math.Clamp(Math.Max(1, Own(Stat.BaseNumberOfProjectiles)) + Own(Stat.NumberOfAdditionalProjectiles)
                + stats.AdditionalProjectiles, 1, 32);
            at = corpse.Walk.Position(now);
            corpse.CorpseConsumed = true;
            corpse.Ignites.RetireCorpse();
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(action.Target), "spectre consumed corpse",
                WorldId: action.Target, RemovesObject: true));
            var geysers = markers.Active.Where(m => m.Effect == CannibalCremation).ToArray();
            foreach (var old in geysers.Take(Math.Max(0, geysers.Length - limit + 1))) RemoveSpectreMarker(player, markers, old);
            Place(at, CannibalCremation, 0, CannibalGeyserArt, duration, interval / (1000d * rate * count));
            System.Diagnostics.Debug.Assert(markers.Active.Count(m => m.Effect == CannibalCremation) <= limit);
            return true;
        }
        if (effect == NavalGeyserCast)
        {
            var random = AreaRng(player);
            Place(at, NavalGeyserImpact, NavalGeyserArm, NavalGeyserArt);
            for (int i = 1; i < NavalGeyserCount; i++)
            {
                double angle = random.NextDouble() * Math.Tau;
                double distance = 10 + random.NextDouble() * 30;
                var cell = (at.X + (int)Math.Round(distance * Math.Cos(angle)), at.Y + (int)Math.Round(distance * Math.Sin(angle)));
                if (player.Layout.WalkableFor(cell.Item1, cell.Item2, 0))
                    Place(cell, NavalGeyserImpact, NavalGeyserArm, NavalGeyserArt);
            }
            return true;
        }
        if (effect == PustuleCast)
        {
            Place(at, PustuleImpact, PustuleGrowth, PustuleMarker);
            return true;
        }
        if (effect == SpectreDelayedBlast && BossKits.DelayedBlastStrike is { MarkerArt: { } art } strike)
        {
            Place(at, effect, strike.Seconds, art);
            return true;
        }
        var origin = spectre.Monster.Walk.Position(now);
        double length = Math.Max(1, Dist(origin, at));
        double dx = (at.X - origin.X) / length, dy = (at.Y - origin.Y) / length;
        for (int offset = 0; offset < AstralMineMax; offset++)
        {
            int spacing = offset * 8;
            Place((at.X + (int)Math.Round(dx * spacing), at.Y + (int)Math.Round(dy * spacing)),
                AstralMineImpact, AstralMineArm, MineMarker);
        }
        return true;

        void Place((int X, int Y) cell, int impact, double arm, string animation,
            double duration = MarkerLifetime, double spacing = 0)
        {
            _ = ProjectilesFor(player);
            uint id = player.TakeObjectId();
            player.TrackProjectileObject(id);
            var visual = new EffectObject(cell.X, cell.Y, animation);
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob()), null, WorldId: id, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));
            var marker = new SpectreTimedPayload(id, impact, group, cell, now + arm, now + duration) { Spacing = spacing };
            if (action.RepeatCriticalRoll.HasValue && spectre.Abilities.FirstOrDefault(a => a.Effect == impact) is { } hit)
                marker.EchoImpact = MinionEchoImpact(spectre, action, hit);
            markers.Active.Add(marker);
        }
    }

    static void TickSpectreTimedPayloadsLocked(Player player, GolemState.Golem spectre, double now)
    {
        if (!SpectreTimedPayloads.TryGetValue(spectre, out var markers)) return;
        foreach (var marker in markers.Active.ToArray())
        {
            if (now >= marker.Until)
            {
                RemoveSpectreMarker(player, markers, marker);
                continue;
            }
            if (now < marker.Next || spectre.Abilities.FirstOrDefault(a => a.Effect == marker.Effect) is not { } impact) continue;
            impact = marker.EchoImpact ?? impact;
            if (marker.Effect == CannibalCremation)
            {
                if (NamedProjectile(SkillsFor(player), CannibalGeyserProjectile, lobbed: true) is not { } mortar) continue;
                int Own(uint key) => GolemStat(impact.Stats, key) + spectre.Monster.Effects[key];
                double spread = SkillArea.Radius(21, Own, spell: true);
                int radius = SkillArea.Radius(SkillArea.BaseRadius("Cremation", Own), Own, spell: true);
                var eruption = impact with { Projectile = mortar, Radius = radius };
                var random = AreaRng(player);
                while (marker.Next <= now)
                {
                    double angle = random.NextDouble() * Math.Tau;
                    double range = Math.Max(1, Math.Sqrt(random.NextDouble()) * spread);
                    var aim = (marker.At.X + (int)Math.Round(Math.Cos(angle) * range),
                        marker.At.Y + (int)Math.Round(Math.Sin(angle) * range));
                    GolemLaunch(player, spectre, eruption, aim, marker.Next, releaseFrom: marker.At);
                    marker.Next += marker.Spacing;
                }
                continue;
            }
            var victims = player.Area.MonstersNear(marker.At, impact.Radius + 8)
                .Where(pair => pair.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false }
                    && Dist(pair.Value.Walk.Position(now), marker.At) <= impact.Radius + LivingCollision.Size(pair.Value)).ToArray();
            if (marker.Effect == NavalGeyserImpact)
            {
                while (marker.Next <= now)
                {
                    foreach (var (id, monster) in victims) GolemHitLocked(player, spectre, impact, id, monster, marker.Next);
                    marker.Next += NavalGeyserContactInterval;
                }
                System.Diagnostics.Debug.Assert(marker.Next > now);
                continue;
            }
            bool mine = marker.Effect == AstralMineImpact;
            if (mine && (double.IsFinite(marker.ChainAt) ? now < marker.ChainAt : victims.Length == 0
                || markers.Active.Any(other => other.Group == marker.Group && double.IsFinite(other.ChainAt)))) continue;
            foreach (var (id, monster) in victims) GolemHitLocked(player, spectre, impact, id, monster, now);
            RemoveSpectreMarker(player, markers, marker);
            if (mine && markers.Active.Where(other => other.Group == marker.Group && other.Effect == AstralMineImpact
                    && !double.IsFinite(other.ChainAt))
                .OrderBy(other => Dist(other.At, marker.At)).FirstOrDefault() is { } next)
                next.ChainAt = now + AstralMineChainDelay;
        }
        if (markers.Active.Count == 0) SpectreTimedPayloads.Remove(spectre);
    }

    static void RemoveSpectreMarker(Player player, SpectrePayloadSet markers, SpectreTimedPayload marker)
    {
        markers.Active.Remove(marker);
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(marker.Id), null, WorldId: marker.Id, RemovesObject: true));
    }

    public sealed partial class ProjectileSession
    {
        internal void ReleaseSpectreCannonBarrage(GolemState.Golem spectre, GolemState.Ability impact,
            (int X, int Y) aim, double now)
        {
            const string art = "Metadata/Effects/Spells/monsters_effects/League_Heist/bosses/admiralDarnaw/cannonball_once.ao";
            // GeometryTrigger[394] fields 3, 4 and 7, with the GroundMarker[4886] animated contact at 1.2 s.
            const int count = 20;
            const double window = 6, spread = 40, contact = 1.2;
            long start = Math.Max(Runtime.Now, ProjectileRuntime.Time(now));
            var rng = AreaRng(Player);
            for (int i = 0; i < count; i++)
            {
                double angle = rng.NextDouble() * Math.Tau, distance = i == 0 ? 0 : spread * Math.Sqrt(rng.NextDouble());
                var at = (aim.X + (int)Math.Round(distance * Math.Cos(angle)),
                    aim.Y + (int)Math.Round(distance * Math.Sin(angle)));
                var centre = Player.Layout.Near(at);
                Runtime.Schedule(start + ProjectileRuntime.Time(i * window / count), () =>
                {
                    if (!SpectreStrikeCurrent(spectre)) return;
                    Effect(centre.X, centre.Y, art, ProjectileRuntime.Time(contact + .7), impact.Radius);
                    Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(contact),
                        () => HitSpectreStrike(spectre, impact, centre));
                });
            }
        }

        bool SpectreStrikeCurrent(GolemState.Golem spectre) =>
            Active && GolemCurrent(Player, spectre) && !spectre.Monster.Dead && !InGracePeriod(Player);

        void HitSpectreStrike(GolemState.Golem spectre, GolemState.Ability impact, (int X, int Y) at)
        {
            if (!SpectreStrikeCurrent(spectre)) return;
            bool hit = false;
            double now = ProjectileWorldTime(Player);
            foreach (var (id, target) in Player.Area.MonstersNear(at, impact.Radius + 8).ToArray())
                if (Dist(target.Walk.Position(now), at) <= impact.Radius + LivingCollision.Size(target))
                    hit |= GolemHitLocked(Player, spectre, impact, id, target, now);
            if (hit) Enqueue(() => PublishMinionOutcomes(Player));
        }

        internal void ReleaseSpectreTidalWave(GolemState.Golem spectre, GolemState.Ability impact,
            (int X, int Y) aim, double now)
        {
            // MoveDaemon[93] speed and travel. The wave rig repeats its geometry event every 150 ms, 325 units ahead.
            const double speed = 30, distance = 150, interval = .15, unitsPerCell = 250d / 23;
            const double depth = 60 / unitsPerCell, width = 140 / unitsPerCell;
            var at = spectre.Monster.Walk.Position(now);
            var origin = Vector(at);
            var direction = (Vector(aim) - origin).Unit;
            var perpendicular = new ProjectileVector(-direction.Y, direction.X);
            double reach = distance * (TraceTerrain(origin, origin + direction * distance)?.Fraction ?? 1);
            if (reach <= 0) return;
            var end = origin + direction * reach;
            double lifetime = reach / speed;
            long start = Math.Max(Runtime.Now, ProjectileRuntime.Time(now));
            Runtime.Schedule(start, () =>
            {
                if (!Current()) return;
                // MoveDaemon uses an actor with its own animation events and movement.
                var area = Player.Area;
                StagedAttack? wave = null;
                Enqueue(async () =>
                {
                    if (!Current() || Monsters.Find("10273") is not { Supported: true } kind) return;
                    uint daemon = await SpawnMonster(Player, kind, spectre.Monster.Level, MonsterRarity.Normal,
                        at.X, at.Y, friendly: true, scripted: true, nonBlocking: true, instanceOwned: true,
                        extraStats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)],
                        ownedAdmission: Current);
                    if (daemon == 0 || !area.Monsters.TryGetValue(daemon, out var body)) return;
                    var created = StagedAttack.Body(Player, daemon, body);
                    Volatile.Write(ref wave, created);
                    if (!Current()) { created.Dispose(); return; }
                    created.ExpireAfter(Player, lifetime);
                    var from = body.Walk.Position(AreaTime(Player));
                    int x = (int)Math.Round(end.X), y = (int)Math.Round(end.Y);
                    body.Walk.Slide(x, y, lifetime, AreaTime(Player));
                    await SendWorldRecord(Player, daemon, InstanceProtocol.ActionStarted(daemon, from.X, from.Y,
                        x, y, AtlasBosses.MoveSkill, Player.NextActionSequence(), Player.MonsterOrderFlags), null);
                });
                for (int i = 1; i * interval <= lifetime; i++)
                {
                    double elapsed = i * interval;
                    var centre = origin + direction * (speed * elapsed + 325 / unitsPerCell);
                    Runtime.Schedule(start + ProjectileRuntime.Time(elapsed), () =>
                    {
                        if (!Current()) { Volatile.Read(ref wave)?.Dispose(); return; }
                        double hitAt = ProjectileWorldTime(Player);
                        bool hit = false;
                        foreach (var (id, target) in Player.Area.MonstersNear((centre.X, centre.Y), width + 8).ToArray())
                        {
                            var offset = Vector(target.Walk.Position(hitAt)) - centre;
                            int size = LivingCollision.Size(target);
                            if (Math.Abs(offset.Dot(direction)) > depth * .5 + size
                                || Math.Abs(offset.Dot(perpendicular)) > width * .5 + size
                                || TraceTerrain(origin, Vector(target.Walk.Position(hitAt))) is not null) continue;
                            hit |= GolemHitLocked(Player, spectre, impact, id, target, hitAt);
                        }
                        if (hit) Enqueue(() => PublishMinionOutcomes(Player));
                    });
                }
            });

            bool Current() => Active && GolemCurrent(Player, spectre) && !spectre.Monster.Dead && !InGracePeriod(Player);
        }
    }

    static void ClearSpectreTimedPayloadsLocked(Player player, GolemState.Golem spectre)
    {
        if (!SpectreTimedPayloads.TryGetValue(spectre, out var markers)) return;
        foreach (var marker in markers.Active.ToArray()) RemoveSpectreMarker(player, markers, marker);
        SpectreTimedPayloads.Remove(spectre);
    }
}
