using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryFlameWallEffect = 11464;
    const ushort WallPrimaryBurnBuff = 1615, WallSecondaryBurnBuff = 1616;

    sealed record MercenaryWallBurn(GameArea Area, uint WallId, uint Owner, SpawnedMonster Caster,
        int Damage, IReadOnlyDictionary<uint, int> Stats, double Seconds, DamageRange AddedFire);

    sealed record MercenaryWall(MercenaryWallBurn Burn, int PrimaryDamage, IReadOnlyDictionary<uint, int> PrimaryStats,
        ProjectileInteraction Surface, double Expires);

    sealed class MercenaryWallContact(GameArea area)
    {
        public readonly GameArea Area = area;
        public readonly object PrimaryHolder = new(), SecondaryHolder = new();
        public readonly Dictionary<uint, (MercenaryWallBurn Burn, double Expires)> Secondary = [];

        public void Touch(MercenaryWallBurn burn, double now)
        {
            if (burn.Damage > 0 && burn.Seconds > 0)
                Secondary[burn.WallId] = (burn, now + burn.Seconds);
        }
    }

    static readonly RuleTable<GameArea, List<MercenaryWall>> MercenaryWalls = new();
    static readonly RuleTable<Player, MercenaryWallContact> MercenaryWallContacts = new();

    internal static bool MercenaryWallCovers(ProjectileVector point, ProjectileVector start, ProjectileVector end)
    {
        var segment = end - start;
        var offset = point - start;
        double t = Math.Clamp(offset.Dot(segment) / segment.Dot(segment), 0, 1);
        return (offset - segment * t).Length <= FlameWallHalfWidth;
    }

    static Task PlaceMercenaryFlameWall(Player player, uint owner, SpawnedMonster monster,
        (int X, int Y) from, (int X, int Y) target, Func<bool> current)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenaryFlameWallEffect, monster.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int length = Get(Stat.WallMaximumLength), limit = Get(Stat.NumberOfAllowedFirewalls);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), k => monster.Effects[k], Get);
        if (length <= 0 || limit <= 0 || duration <= 0) return Task.CompletedTask;
        double linger = SkillDurationModifiers.Seconds(Get(Stat.BaseSecondarySkillEffectDuration),
            k => monster.Effects[k], Get, SkillDurationModifiers.Kinds.Secondary);
        int Burn(uint stat) => (int)Math.Clamp(monster.Effects.OverTime(Get(stat), DamageType.Fire), 0, int.MaxValue);
        var added = new DamageRange(Get(Stat.FlameWallMinimumAddedFireDamage), Get(Stat.FlameWallMaximumAddedFireDamage))
            .Normalized.NonNegative;
        return SendWorldBatch(player, [], admission =>
        {
            if (!current()) return null;
            var area = player.Area;
            double now = AreaTime(player);
            var at = player.Layout.WalkableFor(target.X, target.Y, 0) ? target : player.Layout.Near(target);
            var centre = ProjectileSession.Vector(at);
            var direction = (ProjectileSession.Vector(target) - ProjectileSession.Vector(from)).Unit;
            var half = new ProjectileVector(-direction.Y, direction.X) * (length * .5);
            uint id = player.TakeObjectId();
            bool suppressed = MonsterDamageSuppressed(monster, now);
            int primary = suppressed ? 0 : Burn(Stat.BaseFireDamageToDealPerMinute);
            int secondary = suppressed ? 0 : Burn(Stat.SecondaryBaseFireDamageToDealPerMinute);
            DamageRange fire = suppressed ? default : added;
            var burn = new MercenaryWallBurn(area, id, owner, monster, secondary,
                new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = secondary }, linger, fire);
            var surface = new ProjectileInteraction(id, ProjectileInteractionKind.Augment, centre - half, centre + half)
            {
                Team = 2,
                StartsAt = ProjectileRuntime.Time(now),
                EndsAt = ProjectileRuntime.Time(now + duration),
                OnAugment = projectile =>
                {
                    if (projectile.Augmentation is not MercenaryWallBurn other
                        || fire.Average > other.AddedFire.Average
                        || fire.Average == other.AddedFire.Average && secondary > other.Damage)
                        projectile.Augmentation = burn;
                },
            };
            var walls = MercenaryWalls.GetOrCreateValue(area);
            var bytes = new WorldRecordBuilder(player, admission);
            var existing = walls.Where(w => w.Burn.Owner == owner).ToArray();
            foreach (var old in existing.Take(Math.Max(0, existing.Length - limit + 1)))
            {
                walls.Remove(old);
                RemoveMercenaryWallSurface(area, old);
                bytes.Remove(old.Burn.WallId);
            }
            walls.Add(new(burn, primary, new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = primary },
                surface, now + duration));
            var surfaces = ProjectileSurfaces.GetOrCreateValue(area);
            lock (surfaces) surfaces.Add(surface);
            bytes.Create(id, FlameWallObject(id, owner, at, direction, length));
            bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
            return bytes.Build();
        });
    }

    static MercenaryWallBurn? HostileWallAugment(Player player, ProjectileEntity projectile) =>
        projectile.Augmentation is MercenaryWallBurn burn && ReferenceEquals(burn.Area, player.Area)
            && burn.Caster.CanFight(player) ? burn : null;

    static MercenaryWallContact WallContact(Player player)
    {
        if (!MercenaryWallContacts.TryGetValue(player, out var contact) || !ReferenceEquals(contact.Area, player.Area))
            MercenaryWallContacts.AddOrUpdate(player, contact = new(player.Area));
        return contact;
    }

    static async Task TickMercenaryFlameWalls(Player player)
    {
        var area = player.Area;
        MercenaryWalls.TryGetValue(area, out var walls);
        MercenaryWallContacts.TryGetValue(player, out var contact);
        if ((walls is null || walls.Count == 0) && (contact is null || !ReferenceEquals(contact.Area, area))) return;
        MercenaryWall? primary = null;
        MercenaryWallBurn? secondary = null;
        bool processed = false;
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
                || !ReferenceEquals(area, player.Area)) return null;
            processed = true;
            double now = AreaTime(player);
            bool exposed = player.PlayerLife > 0 && !InGracePeriod(player);
            var at = ProjectileSession.Vector(player.Walk.Position(now));
            var bytes = new WorldRecordBuilder(player, admission);
            if (walls is not null)
                foreach (var wall in walls.ToArray())
                {
                    if (wall.Expires <= now)
                    {
                        walls.Remove(wall);
                        RemoveMercenaryWallSurface(area, wall);
                        bytes.Remove(wall.Burn.WallId);
                        continue;
                    }
                    if (!exposed || !wall.Burn.Caster.CanFight(player)
                        || !MercenaryWallCovers(at, wall.Surface.Start, wall.Surface.End)) continue;
                    contact = WallContact(player);
                    contact.Touch(wall.Burn, now);
                    if (wall.PrimaryDamage > (primary?.PrimaryDamage ?? 0)) primary = wall;
                }

            if (contact is not null && ReferenceEquals(contact.Area, area))
                foreach (var (id, linger) in contact.Secondary.ToArray())
                {
                    if (!exposed || linger.Expires <= now || !linger.Burn.Caster.CanFight(player))
                        contact.Secondary.Remove(id);
                    else if (linger.Burn.Damage > (secondary?.Damage ?? 0)) secondary = linger.Burn;
                }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        if (!processed || contact is null || !ReferenceEquals(contact.Area, area) || !ReferenceEquals(area, player.Area)) return;
        if (primary is null) await ReleasePlayerDebuff(player, contact.PrimaryHolder);
        else await HoldPlayerDebuff(player, contact.PrimaryHolder, WallPrimaryBurnBuff, primary.Burn.Owner, primary.PrimaryStats);
        if (!ReferenceEquals(area, player.Area)) return;
        if (secondary is null) await ReleasePlayerDebuff(player, contact.SecondaryHolder);
        else await HoldPlayerDebuff(player, contact.SecondaryHolder, WallSecondaryBurnBuff, secondary.Owner, secondary.Stats);
        if (primary is null && contact.Secondary.Count == 0 && ReferenceEquals(area, player.Area)
            && MercenaryWallContacts.TryGetValue(player, out var current) && ReferenceEquals(contact, current))
            MercenaryWallContacts.Remove(player);
    }

    static void RemoveMercenaryWallSurface(GameArea area, MercenaryWall wall)
    {
        if (ProjectileSurfaces.TryGetValue(area, out var surfaces))
            lock (surfaces) surfaces.Remove(wall.Surface);
    }

    static void RemoveMercenaryFlameWallsOnUnload()
    {
        foreach (var (area, walls) in MercenaryWalls)
        {
            void Remove(GameArea world)
            {
                foreach (var wall in walls)
                {
                    RemoveMercenaryWallSurface(world, wall);
                    world.Delta.RemoveSharedObject(wall.Burn.WallId, InstanceProtocol.RemoveObject(wall.Burn.WallId));
                }
                walls.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}
