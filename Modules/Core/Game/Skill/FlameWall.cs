using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string FlameWallEffect = "FlameWall";
    const string FlameWallType = "Metadata/Monsters/Anomalies/Firewall";
    internal const int FlameWallHalfWidth = 4;

    static readonly StateMachineData FlameWallStates = new([0, 0, 0], 0,
        ["parent_gameobject_id", "firewall_action_id", "firewall_detach_id"]);

    static byte[] FlameWallObject(uint id, uint actor, (int X, int Y) at, ProjectileVector direction, int length)
    {
        var states = FlameWallStates.Set("parent_gameobject_id", unchecked((int)actor));
        var blob = new BlobWriter()
            .U8(0).U8(0)
            .Positioned(at.X, at.Y, (float)Math.Atan2(direction.Y, direction.X), blocking: false, blocksNoWalker: true)
            .Stats([(Stat.WallMaximumLength, length)]).U32(0).U32(0).U8(0)
            .U16(0) // Buffs.
            .U32(1).Zeros(51) // Life.
            .U8(0); // Animated uses the type's own rig.
        states.Write(blob);
        return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(FlameWallType), blob.U8(0).ToArray());
    }

    public sealed partial class ProjectileSession
    {
        sealed record FlameWall(GameArea Area, uint[] Objects, uint CapacityOwner, DamageGround Primary, DamageGround Secondary,
            ProjectileInteraction Surface)
        {
            public bool Ended;
        }

        sealed record FlameWallAugment(GameArea Area, DamageGround Secondary, DamageRange AddedFire);

        readonly List<FlameWall> flameWalls = [];

        internal static DamageRange FlameWallAddedFire(ProjectileEntity projectile) =>
            (projectile.Augmentation as FlameWallAugment)?.AddedFire ?? default;

        internal static void ApplyFlameWallBurn(ProjectileDamage contact, SpawnedMonster target, GameArea area)
        {
            if (contact.Projectile.Augmentation is not FlameWallAugment fire || !ReferenceEquals(fire.Area, area)
                || !fire.Secondary.Source.Active || fire.Secondary.Dps <= 0 || fire.Secondary.Linger <= 0
                || !DamageGroundTarget(target)) return;

            var ground = fire.Secondary;
            var state = DamageGroundsByArea.GetOrCreateValue(area);
            long at = Math.Max(contact.At, state.Previous);
            ground.Mark(contact.Target.Id, target, at);
            if (!ground.Registered)
                ground.Source.RegisterDamageGround(area, state, ground, at, at + ground.Linger);
        }

        readonly record struct FlameWallPattern(int Length, int Limit, double Duration, double SecondaryDuration,
            double PrimaryDps, double SecondaryDps, DamageRange AddedFire);

        FlameWallPattern? CaptureFlameWall(int effect, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster)
        {
            int length = own.GetValueOrDefault(Stat.WallMaximumLength);
            int limit = own.GetValueOrDefault(Stat.NumberOfAllowedFirewalls);
            var kinds = DurationKinds(Player, effect);
            double Seconds(uint stat) => SkillDurationModifiers.Seconds(own.GetValueOrDefault(stat),
                caster.GetValueOrDefault, own.GetValueOrDefault, kinds);

            double duration = Seconds(Stat.BaseSkillEffectDuration);
            if (length <= 0 || limit <= 0 || duration <= 0) return null;
            double secondaryDuration = Seconds(Stat.BaseSecondarySkillEffectDuration);
            var stats = SkillAreaStats(Player, own, effect, caster);
            double Burn(uint stat, double seconds) =>
                FireSpellGroundDps(Player, own, caster, stats, seconds, own.GetValueOrDefault(stat));
            var addedFire = new DamageRange(own.GetValueOrDefault(Stat.FlameWallMinimumAddedFireDamage),
                own.GetValueOrDefault(Stat.FlameWallMaximumAddedFireDamage)).Normalized.NonNegative;
            return new(length, limit, duration, secondaryDuration, Burn(Stat.BaseFireDamageToDealPerMinute, duration),
                Burn(Stat.SecondaryBaseFireDamageToDealPerMinute, secondaryDuration), addedFire);
        }

        public void ReleaseFlameWall(uint actor, int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, (int X, int Y) from, (int X, int Y) target, double more, uint limitSource = 0)
        {
            if (CaptureFlameWall(effect, own, caster) is { } pattern)
                ReleaseFlameWall(actor, limitSource == 0 ? Player.Id : limitSource, pattern, from, target, more);
        }

        long ReleaseFlameWall(uint actor, uint capacityOwner, FlameWallPattern pattern,
            (int X, int Y) from, (int X, int Y) target, double more)
        {
            var (length, limit, duration, secondaryDuration, primaryDps, secondaryDps, addedFire) = pattern;
            var at = Player.Layout.WalkableFor(target.X, target.Y, 0) ? target : Player.Layout.Near(target);
            var centre = Vector(at);
            var direction = (Vector(target) - Vector(from)).Unit;
            if (direction.Length == 0) direction = new(1, 0);
            var half = new ProjectileVector(-direction.Y, direction.X) * (length * .5);
            var area = Player.Area;
            long start = Runtime.Now;
            while (flameWalls.Count(wall => wall.CapacityOwner == capacityOwner) >= limit)
                EndFlameWall(flameWalls.First(wall => wall.CapacityOwner == capacityOwner), start);

            var primary = AddDamageGround(centre - half, FlameWallHalfWidth, duration, DamageType.Fire,
                primaryDps * more, start, segmentEnd: centre + half,
                wallBurn: FlameWallBurn.Primary);
            var secondary = AddDamageGround(centre - half, FlameWallHalfWidth, duration, DamageType.Fire,
                secondaryDps * more, start, segmentEnd: centre + half,
                linger: ProjectileRuntime.Time(secondaryDuration), wallBurn: FlameWallBurn.Secondary);
            uint id = Player.TakeObjectId();
            var augment = new FlameWallAugment(area, secondary, addedFire);
            var surface = new ProjectileInteraction(id, ProjectileInteractionKind.Augment, centre - half, centre + half)
            {
                Team = 1,
                StartsAt = primary.Start,
                EndsAt = primary.End,
                OnAugment = projectile =>
                {
                    // Passing additional walls refreshes the strongest augmentation instead of stacking base fire.
                    if (projectile.Augmentation is not FlameWallAugment current
                        || addedFire.Average > current.AddedFire.Average
                        || addedFire.Average == current.AddedFire.Average && secondary.Dps > current.Secondary.Dps)
                        projectile.Augmentation = augment;
                },
            };
            var surfaces = ProjectileSurfaces.GetOrCreateValue(area);
            lock (surfaces) surfaces.Add(surface);
            // Each Firewall rig covers one patch. Tile the single damage segment at its diameter.
            int count = Math.Clamp((int)Math.Ceiling(length / (2d * FlameWallHalfWidth)), 1, 32);
            var wall = new FlameWall(area, new uint[count], capacityOwner, primary, secondary, surface);
            flameWalls.Add(wall);

            for (int i = 0; i < count; i++)
            {
                var cell = RoundCell(centre + half * ((2d * i + 1) / count - 1));
                uint part = wall.Objects[i] = i == 0 ? id : Player.TakeObjectId();
                Player.TrackProjectileObject(part);
                Create(part, () => wall.Ended ? null : FlameWallObject(part, actor, cell, direction, length),
                    wake: true, log: "Flame Wall");
            }
            Runtime.Schedule(primary.End, () => EndFlameWall(wall, primary.End));
            return primary.End;
        }

        void SuspendFlameWall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas,
            double more, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension) return;
            var caster = new Dictionary<uint, int>(suspension.Owner);
            caster.Remove(Stat.KeystoneAncestralBond);
            caster.Remove(Stat.DealNoDamageYourself);
            if (CaptureFlameWall(gem.Effect, spell.Stats, caster) is not { } pattern) return;
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, _) =>
            {
                long end = Runtime.Now;
                foreach (var at in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseFlameWall(id, id, pattern, from, at, more * suspension.More));
                return Task.FromResult(end);
            }, art: suspendedArt);
        }

        void EndFlameWall(FlameWall wall, long at)
        {
            if (wall.Ended) return;
            wall.Ended = true;
            flameWalls.Remove(wall);
            if (ProjectileSurfaces.TryGetValue(wall.Area, out var surfaces))
                lock (surfaces) surfaces.Remove(wall.Surface);
            wall.Primary.End = Math.Min(wall.Primary.End, at);
            wall.Secondary.End = Math.Min(wall.Secondary.End, at);
            foreach (uint part in wall.Objects) RemoveTemporaryWallObject(wall.Area, part);
        }

        void ClearFlameWalls()
        {
            if (flameWalls.Count == 0) return;
            var area = flameWalls[0].Area;
            void Remove(GameArea _)
            {
                while (flameWalls.Count > 0) EndFlameWall(flameWalls[^1], Runtime.Now);
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}
