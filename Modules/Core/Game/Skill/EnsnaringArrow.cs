using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int ExileEnsnaringArrow = 10877;
    const string SnareArrowAo = "Metadata/Effects/Spells/ensnaring_shot/arrow_tether.ao";
    const string DemonicSnareArrowAo = "Metadata/Effects/Microtransactions/Spells/ensnaring_shot/demonic/Ao/hand.ao";
    const string DemonicSnareProjectile = "Metadata/Projectiles/TetheringArrowDemonic";
    const ushort SnareBeamRow = 229, DemonicSnareBeamRow = 230;
    // MiscBeams rows 229 and 230 use a 300-world-unit tether.
    const int SnareBaseRadius = 28;
    const int MercenaryEnsnaringArrow = 10872;

    const int MeleeSpiderWebAttach = 6871, ExpeditionSpiderWebAttach = 6872;
    // MiscAnimated 5425 (WebEnsnaringArrowStuckInGround) and MiscBeams 446, a 300-unit tether like 229.
    const string WebSnareAo = "Metadata/Effects/Spells/monsters_effects/Act2_FOUR/MeleeSpider/snare_decal.ao";
    const ushort WebSnareBeamRow = 446;

    static bool IsWebSnare(int? effect) => effect is MeleeSpiderWebAttach or ExpeditionSpiderWebAttach;
    static bool TethersThePlayer(int? effect) => effect == ExileEnsnaringArrow || IsWebSnare(effect);

    static bool IsEnsnaringArrow(string? effect) =>
        effect is "EnsnaringArrow" or "EnsnaringArrowAltX" or "EnsnaringArrowAltY" or "EnsnaringArrowRoyale";

    public sealed record EnsnareSpec(int Limit, int Radius, int NormalSlow, int RareSlow, int UniqueSlow, int AttackTaken);

    static EnsnareSpec CaptureEnsnare(ProjectileReleaseContext context, Func<uint, int> area) =>
        CaptureEnsnare(context.Get, area);

    public static EnsnareSpec CaptureEnsnare(Func<uint, int> get, Func<uint, int> area)
    {
        double effect = Math.Max(0, 1 + ((long)get(Stat.EnsnaringArrowDebuffEffectPlusPct)
            + get(Stat.SkillBuffEffectPlusPct)) / 100d);
        int Scale(uint key) => (int)(get(key) * effect);
        int Area(uint key) => key == SkillArea.BaseIncreased
            ? area(key) + get(Stat.EnsnaringArrowAreaOfEffectPlusPct) : area(key);
        return new(Math.Clamp(get(Stat.TetheringArrowDisplayRopeLimit), 1, 3),
            SkillArea.Radius(SnareBaseRadius, Area, spell: false),
            Scale(Stat.TetheredMovementSpeedPlusPctFinalPerRope), Scale(Stat.TetheredMovementSpeedPlusPctFinalPerRopeVsRare),
            Scale(Stat.TetheredMovementSpeedPlusPctFinalPerRopeVsUnique),
            Scale(Stat.TetheredEnemiesTakeAttackProjectileDamageTakenPlusPct));
    }

    sealed class Snare(ProjectileSession session, SpawnedMonster? target, uint targetId, ProjectileVector anchor, double radius,
        int slow, int attackTaken, uint anchorId, uint beamId, uint sourceId, ushort buffRow, ushort buffTag)
    {
        public readonly ProjectileSession Session = session;
        public readonly SpawnedMonster? Target = target;
        public readonly uint TargetId = targetId;
        public readonly ProjectileVector Anchor = anchor;
        public readonly double Radius = radius;
        public readonly int Slow = slow;
        public readonly int AttackTaken = attackTaken;
        public readonly uint AnchorId = anchorId;
        public readonly uint BeamId = beamId;
        public readonly uint SourceId = sourceId;
        public readonly ushort BuffRow = buffRow;
        public readonly ushort BuffTag = buffTag;
        int ended, removed;
        public bool BeamCreated;

        public bool Ended => Volatile.Read(ref ended) != 0;
        public void End() => Interlocked.Exchange(ref ended, 1);
        public bool ClaimRemoval() => Interlocked.Exchange(ref removed, 1) == 0;

        public bool Holds(SpawnedMonster monster, ProjectileVector position) =>
            !Ended && Session.Active && !monster.Dead && monster.Life != 0 && (position - Anchor).Length <= Radius;
    }

    static readonly RuleTable<SpawnedMonster, List<Snare>> EnsnaredEnemies = new();

    public static bool IsEnsnared(SpawnedMonster monster, double now)
    {
        if (!EnsnaredEnemies.TryGetValue(monster, out var snares)) return false;
        var position = ProjectileSession.Vector(monster.Walk.Position(now));
        lock (snares)
        {
            for (int i = 0; i < snares.Count; i++)
                if (snares[i].Holds(monster, position)) return true;
        }
        return false;
    }

    public static double EnsnaredWalkFactor(SpawnedMonster monster, double now)
    {
        if (!EnsnaredEnemies.TryGetValue(monster, out var snares)) return 1;
        double factor = 1;
        var position = ProjectileSession.Vector(monster.Walk.Position(now));
        lock (snares)
        {
            for (int i = 0; i < snares.Count; i++)
                if (snares[i].Holds(monster, position)) factor *= Math.Clamp(1 + snares[i].Slow / 100d, .01, 1);
        }
        return Math.Max(.01, factor);
    }

    public static int EnsnaredProjectileAttackTaken(SpawnedMonster monster, double now)
    {
        if (!EnsnaredEnemies.TryGetValue(monster, out var snares)) return 0;
        int taken = 0;
        var position = ProjectileSession.Vector(monster.Walk.Position(now));
        lock (snares)
        {
            for (int i = 0; i < snares.Count; i++)
                if (snares[i].Holds(monster, position)) taken = Math.Max(taken, snares[i].AttackTaken);
        }
        return taken;
    }

    public sealed partial class ProjectileSession
    {
        readonly HashSet<Snare> activeSnares = new(ReferenceEqualityComparer.Instance);
        readonly List<Snare> hostilePlayerSnares = [];
        internal double HostileSnareMovementFactor { get; private set; } = 1;
        double snareSampleAt = double.NaN;
        ProjectileVector snareMoveDirection;

        sealed record HostileSnare(uint Anchor, uint Beam, (int X, int Y) At, bool Web)
        {
            public volatile bool Ended;
            public volatile bool Timed; // its debuff is on the player and ends by itself
        }
        readonly List<HostileSnare> hostileSnares = [];

        internal void AttachHostileSnare(ProjectileDamage contact, HostileProjectileOffense shot)
        {
            if (contact.IsArea || shot.Attack.Effect is not { } effect || !TethersThePlayer(effect)
                || Player.PlayerLife == 0)
                return;
            bool web = IsWebSnare(effect);
            ushort row = BuffRows.Find(web ? "spider_web_tether" : "tethered_debuff");
            if (row == 0 || NativeMonsterSkillStats(SkillsFor(Player), effect, shot.Monster.Level) is not { } own)
                return;
            // A web lasts its base_skill_effect_duration; the Exile's ballista rope has none.
            double seconds = web ? own.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d : 0;
            if (web && seconds <= 0) return;
            int limit = Math.Clamp(own.GetValueOrDefault(Stat.TetheringArrowDisplayRopeLimit), 1, 3);
            int slow = own.GetValueOrDefault(Stat.TetheredMovementSpeedPlusPctFinalPerRope);
            if (slow >= 0) return;
            int radius = SkillArea.Radius(SnareBaseRadius, own.GetValueOrDefault, spell: false);
            if (radius <= 0) return;

            double now = Math.Max(AreaTime(Player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            var lastEnd = Player.Walk.Position(now);
            var from = Vector(lastEnd);
            var offset = contact.Projectile.Direction * Math.Min(8, radius * .5);
            if (TraceTerrain(from, from + offset) is { } wall) offset *= Math.Max(0, wall.Fraction - .05);
            var point = from + offset;
            var at = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            while (hostileSnares.Count(old => old.Web == web) >= limit)
                RemoveHostileSnare(hostileSnares.First(old => old.Web == web));
            var rope = new HostileSnare(Player.TakeObjectId(), Player.TakeObjectId(), at, web);
            ushort beamRow = web ? WebSnareBeamRow : SnareBeamRow;
            hostileSnares.Add(rope);
            Player.TrackProjectileObject(rope.Anchor);
            Player.TrackProjectileObject(rope.Beam);
            Create(rope.Anchor, () =>
            {
                if (rope.Ended) return null;
                return InstanceEntities.CreateObject(rope.Anchor,
                    InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.Item1, at.Item2, web ? WebSnareAo : SnareArrowAo).Blob());
            }, wake: true);
            Create(rope.Beam, () =>
            {
                if (rope.Ended) return null;
                return InstanceEntities.CreateObject(rope.Beam,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath),
                    new BeamEffectObject(at.Item1, at.Item2, rope.Anchor,
                        (float)from.X * BeamEffectObject.WorldPerCell,
                        (float)from.Y * BeamEffectObject.WorldPerCell, Player.Id, beamRow).Blob());
            }, wake: true);
            Enqueue(async () =>
            {
                if (!Active || rope.Ended) return;
                var stats = new Dictionary<uint, int> { [Stat.TetheredMovementSpeedPlusPctFinal] = slow };
                if (!web)
                    await HoldPlayerDebuff(Player, rope, row, shot.MonsterId, stats);
                // Timed like any debuff on the player, so a faster expiry shortens it; the rope goes with it (Check).
                else if (await ApplyPlayerDebuff(Player, row, shot.MonsterId, stats, seconds, rope))
                {
                    rope.Timed = true;
                    if (rope.Ended)
                        await ReleasePlayerDebuff(Player, rope);
                }
                else if (Active && !rope.Ended)
                    RemoveHostileSnare(rope);
            });

            long interval = ProjectileRuntime.Time(.1);
            Runtime.Schedule(Runtime.Now + interval, Check);

            void Check()
            {
                if (rope.Ended) return;
                double time = Math.Max(AreaTime(Player), Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                var playerAt = Player.Walk.Position(time);
                double areaNow = AreaTime(Player);
                bool ropeHeld = !rope.Timed;
                if (rope.Timed && DebuffsOf.TryGetValue(Player, out var set))
                    lock (set)
                        ropeHeld = ReferenceEquals(set.GameArea, Player.Area)
                            && set.Active.Exists(held => ReferenceEquals(held.Holder, rope) && held.Until > areaNow);
                if (!Active || Player.PlayerLife == 0 ||
                    (Vector(playerAt) - Vector(rope.At)).Length > radius || !ropeHeld)
                {
                    RemoveHostileSnare(rope);
                    return;
                }
                if (playerAt != lastEnd)
                {
                    lastEnd = playerAt;
                    WorldRecords(rope.Beam, () => [InstanceEntities.BeamUpdate(rope.Beam,
                        new BeamEffectObject(rope.At.X, rope.At.Y, rope.Anchor,
                            playerAt.X * BeamEffectObject.WorldPerCell,
                            playerAt.Y * BeamEffectObject.WorldPerCell, Player.Id, beamRow))]);
                }
                Runtime.Schedule(Runtime.Now + interval, Check);
            }
        }

        void RemoveHostileSnare(HostileSnare rope)
        {
            // Serialize against Advance/Invalidate (both hold the gate); the Enqueue lambda reaches here off it.
            // Reentrant Lock: ClearEnsnares already holds it, so this nests safely. No await inside.
            lock (LevelUpdatesFor(Player).Gate)
            {
                if (rope.Ended) return;
                rope.Ended = true;
                hostileSnares.Remove(rope);
                if (!Active)
                {
                    _ = AreaFrames.Start(() => ReleasePlayerDebuff(Player, rope));
                    RetireSkillEffectObject(rope.Anchor);
                    RetireSkillEffectObject(rope.Beam);
                    return;
                }
                Enqueue(() => ReleasePlayerDebuff(Player, rope));
                RemoveTrackedObject(rope.Beam);
                RemoveTrackedObject(rope.Anchor);
            }
        }

        void ClearEnsnares()
        {
            while (hostileSnares.Count > 0) RemoveHostileSnare(hostileSnares[^1]);
            bool hadTethers = HostileSnareMovementFactor != 1 || hostilePlayerSnares.Count > 0;
            hostilePlayerSnares.Clear();
            HostileSnareMovementFactor = 1;
            snareSampleAt = double.NaN;
            snareMoveDirection = default;
            if (hadTethers)
            {
                if (Active) Enqueue(() => Active ? RefreshDebuffedPlayer(Player) : Task.CompletedTask);
                else _ = AreaFrames.Start(() => RefreshDebuffedPlayer(Player));
            }
            Snare[] owned;
            lock (activeSnares)
            {
                if (activeSnares.Count == 0) return;
                owned = [.. activeSnares];
                activeSnares.Clear();
            }
            foreach (var rope in owned)
            {
                rope.End();
                if (rope.Target is { } monster && EnsnaredEnemies.TryGetValue(monster, out var ropes))
                    lock (ropes) ropes.Remove(rope);
                if (rope.ClaimRemoval() && rope.BuffRow != 0)
                    Player.Area.Buffs.Clear(rope.TargetId, rope.BuffRow, rope.SourceId, tag: rope.BuffTag);
                RetireSkillEffectObject(rope.BeamId);
                RetireSkillEffectObject(rope.AnchorId);
            }
        }

        void EnsnaringArrowAtEnd(ProjectileEvent value)
        {
            if (value.HitTarget is not { } key) return;
            var projectile = value.Projectile;
            var spec = projectile.Use.Payload switch
            {
                ProjectileOffense playerShot => playerShot.Ensnare,
                ObjectProjectileOffense objectShot => objectShot.Ensnare,
                _ => null,
            };
            bool hitPlayer = false;
            if (projectile.Use.Payload is HostileProjectileOffense { Attack.Effect: MercenaryEnsnaringArrow } shot)
            {
                hitPlayer = key.Id == Player.Id;
                var stats = NativeMonsterSkillStats(SkillsFor(Player), MercenaryEnsnaringArrow, shot.Monster.Level);
                int Native(uint stat) => NativeMonsterStat(stats, stat);
                int Get(uint stat) => ActorScale.Saturate((long)Native(stat) + shot.Monster.Effects[stat]);
                spec = CaptureEnsnare(Get, Get);
            }
            if (spec is null) return;
            SpawnedMonster? monster = null;
            if (hitPlayer)
            {
                if (Player.PlayerLife == 0 || Actor(key, value.At) is null) return;
            }
            else if (!Player.Area.Monsters.TryGetValue(key.Id, out monster) || Key(key.Id, monster) != key
                || monster.Dead || monster.Life == 0 || monster.Invulnerable) return;

            double now = value.At / (double)ProjectileRuntime.QuantaPerSecond;
            var walker = monster?.Walk ?? Player.Walk;
            var centre = Vector(walker.Position(now));
            // Place the anchor on the far side of the victim, stopping short of intervening terrain.
            var anchor = centre + projectile.Direction * Math.Min(8, spec.Radius * .5);
            if (TraceTerrain(centre, anchor) is { } wall)
                anchor = centre + (anchor - centre) * Math.Max(0, wall.Fraction - .05);
            int x = (int)Math.Round(anchor.X), y = (int)Math.Round(anchor.Y);
            ushort row = BuffRows.Find("tethered_debuff");
            ushort tag = Player.NextBuff++;
            bool demonic = projectile.Profile.Id == DemonicSnareProjectile;
            int slow = monster?.Rarity switch
            {
                MonsterRarity.Unique => spec.UniqueSlow,
                MonsterRarity.Rare => spec.RareSlow,
                _ => spec.NormalSlow
            };
            uint anchorId = Player.TakeObjectId(), beamId = Player.TakeObjectId();
            var rope = new Snare(this, monster, key.Id, new(x, y), spec.Radius, slow, spec.AttackTaken,
                anchorId, beamId, projectile.Use.Emitter.Id, row, tag);
            if (monster is { Bleeds.Burning: true }) SettleBleeding(monster, now);
            var ropes = monster is null ? hostilePlayerSnares : EnsnaredEnemies.GetOrCreateValue(monster);
            bool Holds(Snare snare, ProjectileVector at) => monster is null
                ? !snare.Ended && Active && Player.PlayerLife > 0 && (at - snare.Anchor).Length <= snare.Radius
                : snare.Holds(monster, at);
            List<Snare>? evicted = null;
            lock (ropes)
            {
                for (int i = ropes.Count - 1; i >= 0; i--)
                {
                    if (Holds(ropes[i], centre)) continue;
                    var old = ropes[i];
                    old.End();
                    ropes.RemoveAt(i);
                    (evicted ??= []).Add(old);
                }
                while (ropes.Count >= spec.Limit)
                {
                    var old = ropes[0];
                    old.End();
                    ropes.RemoveAt(0);
                    (evicted ??= []).Add(old);
                }
                ropes.Add(rope);
            }
            lock (activeSnares) activeSnares.Add(rope);
            if (evicted is not null)
                foreach (var old in evicted)
                    // Only queue removal on our own session; another session's Check() cleans up its own ended rope.
                    if (ReferenceEquals(old.Session, this)) RemoveEnsnare(old);

            // The movement update already sends the combined walk modifier. The buff owns the icon; the beam follows
            // the moving target while its other end stays attached to the stationary ground arrow.
            if (row != 0) Player.Area.Buffs.Set(key.Id, BuffRows.Spec(row, rope.SourceId, null, tag: tag));
            Player.TrackProjectileObject(anchorId);
            Player.TrackProjectileObject(beamId);
            Create(anchorId, () =>
            {
                if (rope.Ended) return null;
                return InstanceEntities.CreateObject(anchorId,
                    InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(x, y, demonic ? DemonicSnareArrowAo : SnareArrowAo).Blob());
            }, wake: true);
            ushort beamRow = demonic ? DemonicSnareBeamRow : SnareBeamRow;
            var lastEnd = ((int)Math.Round(centre.X), (int)Math.Round(centre.Y));
            Create(beamId, () =>
            {
                if (rope.Ended) return null;
                rope.BeamCreated = true;
                return InstanceEntities.CreateObject(beamId,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), new BeamEffectObject(x, y, anchorId,
                        (float)centre.X * BeamEffectObject.WorldPerCell, (float)centre.Y * BeamEffectObject.WorldPerCell,
                        key.Id, beamRow).Blob());
            }, wake: true);

            if (hitPlayer) RefreshHostileSnareMovement(now, centre);
            long interval = ProjectileRuntime.Time(hitPlayer ? .033 : .1);
            Runtime.Schedule(value.At + interval, Check);
            void Check()
            {
                if (rope.Ended)
                {
                    RemoveEnsnare(rope);
                    return;
                }
                double at = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                var pos = walker.Position(at);
                if (!Holds(rope, Vector(pos)) || (monster is not null
                    && !ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(key.Id), monster)))
                {
                    if (monster is { Bleeds.Burning: true }) SettleBleeding(monster, at);
                    lock (ropes) ropes.Remove(rope);
                    RemoveEnsnare(rope);
                    if (hitPlayer) RefreshHostileSnareMovement(at, Vector(pos));
                    return;
                }
                if (hitPlayer) RefreshHostileSnareMovement(at, Vector(pos));
                if (rope.BeamCreated && pos != lastEnd)
                {
                    lastEnd = pos;
                    WorldRecords(beamId, () => !rope.Ended && rope.BeamCreated
                        ? [InstanceEntities.BeamUpdate(beamId, new BeamEffectObject(x, y, anchorId,
                            pos.X * BeamEffectObject.WorldPerCell, pos.Y * BeamEffectObject.WorldPerCell,
                            key.Id, beamRow))]
                        : null);
                }
                Runtime.Schedule(Runtime.Now + interval, Check);
            }
        }

        void RefreshHostileSnareMovement(double now, ProjectileVector position)
        {
            bool moving = Player.Walk.Moving(now);
            if (moving)
            {
                if (!double.IsFinite(snareSampleAt))
                    snareSampleAt = now;
                else if (now > snareSampleAt)
                {
                    var delta = position - snareSamplePosition;
                    if (delta.X != 0 || delta.Y != 0) snareMoveDirection = delta;
                    snareSampleAt = now;
                }
                snareSamplePosition = position;
            }
            else
            {
                snareMoveDirection = default;
                snareSampleAt = now;
                snareSamplePosition = position;
            }
            double factor = 1;
            if (moving && (snareMoveDirection.X != 0 || snareMoveDirection.Y != 0))
            {
                foreach (var rope in hostilePlayerSnares)
                {
                    var radial = position - rope.Anchor;
                    if (radial.Length <= rope.Radius
                        && radial.X * snareMoveDirection.X + radial.Y * snareMoveDirection.Y > 0)
                        factor *= Math.Clamp(1 + rope.Slow / 100d, .01, 1);
                }
            }
            if (factor == HostileSnareMovementFactor) return;
            HostileSnareMovementFactor = factor;
            Enqueue(() => Active ? RefreshDebuffedPlayer(Player) : Task.CompletedTask);
        }

        ProjectileVector snareSamplePosition;

        void RemoveEnsnare(Snare rope)
        {
            rope.End();
            if (!rope.ClaimRemoval()) return;
            if (rope.BuffRow != 0) Player.Area.Buffs.Clear(rope.TargetId, rope.BuffRow, rope.SourceId, tag: rope.BuffTag);
            lock (activeSnares) activeSnares.Remove(rope);
            RemoveTrackedObject(rope.BeamId);
            RemoveTrackedObject(rope.AnchorId);
        }
    }
}
