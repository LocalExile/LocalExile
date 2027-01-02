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
    static int ActiveMercenaryFlameWallCount, ActiveMercenaryFlameWallContactCount;
    internal static bool HasMercenaryFlameWallState =>
        Volatile.Read(ref ActiveMercenaryFlameWallCount) > 0 || Volatile.Read(ref ActiveMercenaryFlameWallContactCount) > 0;

    internal static bool MercenaryWallCovers(ProjectileVector point, ProjectileVector start, ProjectileVector end)
    {
        var segment = end - start;
        var offset = point - start;
        double lengthSq = segment.Dot(segment);
        if (!(lengthSq > 0)) return offset.Length <= FlameWallHalfWidth;
        double t = Math.Clamp(offset.Dot(segment) / lengthSq, 0, 1);
        return (offset - segment * t).Length <= FlameWallHalfWidth;
    }

    static Task PlaceMercenaryFlameWall(Player player, uint owner, SpawnedMonster monster,
        (int X, int Y) from, (int X, int Y) target, Func<bool> current)
    {
        var own = GolemData.Skill(SkillsFor(player), MercenaryFlameWallEffect, monster.Level).Stats;
        int Own(uint stat) => own.GetValueOrDefault(stat);
        var effects = monster.Effects;
        var areaStats = NonPlayerSkillAreaStats(player, own, MercenaryFlameWallEffect, effects.Stats);
        int Get(uint stat) => areaStats.GetValueOrDefault(stat);
        int length = Own(Stat.WallMaximumLength), limit = Own(Stat.NumberOfAllowedFirewalls);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), k => effects[k], Own);
        if (length <= 0 || limit <= 0 || duration <= 0) return Task.CompletedTask;
        double linger = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration),
            k => effects[k], Own, SkillDurationModifiers.Kinds.Secondary);
        // The ground's fire density is a spell DoT on an area skill: OverTime supplies the monster's global,
        // fire, elemental, DoT and DoT-multiplier scaling; the area and spell increases and the support more
        // multipliers are added here like FireSpellGroundDps.
        int ownIncrease = (int)Math.Round(DamageStats.GlobalDamageIncrease(Own)
            + Own(Stat.FireDamagePlusPct) + Own(Stat.ElementalDamagePlusPct)
            + Own(Stat.DamageOverTimePlusPct) + Own(Stat.FireDamageOverTimePlusPct) + Own(Stat.BurnDamagePlusPct));
        int extraIncrease = ownIncrease + (int)Math.Round((double)Get(Stat.AreaDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPctWithSpells)
            + (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0 ? DamageStats.SpellIncrease(Get) : 0));
        int Burn(uint stat)
        {
            int basis = Own(stat);
            if (basis <= 0) return 0;
            double dps = effects.OverTime(basis, DamageType.Fire, extraIncrease)
                * OverTimeDotCorrection(effects, DamageType.Fire,
                    (double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)
                    + Get(Stat.DamageOverTimeMultiplierPlusWithSpells));
            double more = DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal));
            foreach (uint key in FireGroundMore)
                more *= Math.Max(0, 1 + Own(key) / 100d);
            double dotMore = Game.SupportedDotMore(DamageType.Fire, Get);
            double duplicate = Math.Max(0, 1 + Get(Stat.DeliriumAuraDamageOverTimePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Get(Stat.TricksterDamageOverTimePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Get(Stat.DamagePlusPctFinalPerEquippedItemFromSupporterMap) / 100d);
            if (duplicate > 0) dotMore /= duplicate; else dotMore = 0;
            dps *= more * dotMore;
            dps = new SkillDamageContext(SkillHitKind.Spell, effects.Stats)
                .OverTime(new(DamageType.Fire, dps, duration)).DamagePerSecond;
            return (int)Math.Clamp(Math.Round(dps), 0, int.MaxValue);
        }
        var rawAdded = new DamageRange(Own(Stat.FlameWallMinimumAddedFireDamage), Own(Stat.FlameWallMaximumAddedFireDamage))
            .Normalized.NonNegative;
        // The projectile crossing gets hit damage: scale its added fire the same way as the monster's attack hit.
        DamageRange added = rawAdded.IsZero ? default : effects.Hit(
            DamagePacket.Of(DamageType.Fire, rawAdded.Min, rawAdded.Max), monster.Level)[DamageType.Fire];
        return SendWorldBatch(player, [], admission =>
        {
            if (!current()) return null;
            var area = player.Area;
            double now = AreaTime(player);
            var at = player.Layout.WalkableFor(target.X, target.Y, 0) ? target : player.Layout.Near(target);
            var centre = ProjectileSession.Vector(at);
            var direction = (ProjectileSession.Vector(target) - ProjectileSession.Vector(from)).Unit;
            if (!(direction.Length > 0) || !double.IsFinite(direction.X) || !double.IsFinite(direction.Y))
                direction = new ProjectileVector(1, 0);
            var half = new ProjectileVector(-direction.Y, direction.X) * (length * .5);
            if (!(half.Dot(half) > 0)) return null;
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
                if (walls.Remove(old)) Interlocked.Decrement(ref ActiveMercenaryFlameWallCount);
                RemoveMercenaryWallSurface(area, old);
                bytes.Remove(old.Burn.WallId);
            }
            walls.Add(new(burn, primary, new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = primary },
                surface, now + duration));
            Interlocked.Increment(ref ActiveMercenaryFlameWallCount);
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
        if (MercenaryWallContacts.TryGetValue(player, out var contact))
        {
            if (ReferenceEquals(contact.Area, player.Area)) return contact;
            // A stale contact from another area is replaced in place; its old holder layers are cleared by area
            // change/Tick and the table already counts this player as one contact.
            MercenaryWallContacts.AddOrUpdate(player, contact = new(player.Area));
            return contact;
        }
        MercenaryWallContacts.AddOrUpdate(player, contact = new(player.Area));
        Interlocked.Increment(ref ActiveMercenaryFlameWallContactCount);
        return contact;
    }

    static async Task TickMercenaryFlameWalls(Player player)
    {
        var area = player.Area;
        MercenaryWalls.TryGetValue(area, out var walls);
        MercenaryWallContacts.TryGetValue(player, out var contact);
        if (contact is not null && !ReferenceEquals(contact.Area, area))
        {
            var stale = contact;
            if (MercenaryWallContacts.Remove(player)) Interlocked.Decrement(ref ActiveMercenaryFlameWallContactCount);
            await ReleasePlayerDebuff(player, stale.PrimaryHolder);
            await ReleasePlayerDebuff(player, stale.SecondaryHolder);
            contact = null;
            if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)) return;
        }
        if ((walls is null || walls.Count == 0) && contact is null) return;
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
                        if (walls.Remove(wall)) Interlocked.Decrement(ref ActiveMercenaryFlameWallCount);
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
            && MercenaryWallContacts.TryGetValue(player, out var current) && ReferenceEquals(contact, current)
            && MercenaryWallContacts.Remove(player))
            Interlocked.Decrement(ref ActiveMercenaryFlameWallContactCount);
    }

    static void RemoveMercenaryWallSurface(GameArea area, MercenaryWall wall)
    {
        if (ProjectileSurfaces.TryGetValue(area, out var surfaces))
            lock (surfaces) surfaces.Remove(wall.Surface);
    }

    static void RemoveMercenaryFlameWallsOnUnload()
    {
        foreach (var (player, contact) in MercenaryWallContacts)
        {
            if (!DebuffsOf.TryGetValue(player, out var set)) continue;
            bool changed = false;
            lock (set.BuffCommitGate)
            {
                GameArea? area;
                List<PlayerDebuff>? removed = null;
                lock (set)
                {
                    area = set.GameArea;
                    if (area is null || !ReferenceEquals(area, player.Area)) continue;
                    for (int i = set.Active.Count - 1; i >= 0; i--)
                    {
                        var debuff = set.Active[i];
                        if (debuff.Holder is null
                            || (!ReferenceEquals(debuff.Holder, contact.PrimaryHolder)
                                && !ReferenceEquals(debuff.Holder, contact.SecondaryHolder))) continue;
                        set.Active.RemoveAt(i);
                        (removed ??= []).Add(debuff);
                    }
                    if (removed is not null) set.Revision++;
                }
                if (removed is null) continue;
                for (int i = 0; i < removed.Count; i++)
                    ClearPlayerDebuff(area, player, removed[i]);
                changed = true;
            }
            if (!changed) continue;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            ReconcileActiveHostileGrounds(player, set, AreaTime(player));
            RefreshDebuffDegenerationLocked(player, set);
        }
        MercenaryWallContacts.Clear();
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
        Interlocked.Exchange(ref ActiveMercenaryFlameWallCount, 0);
        Interlocked.Exchange(ref ActiveMercenaryFlameWallContactCount, 0);
    }
}
