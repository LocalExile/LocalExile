using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int KirmesCremation = 8812;
    static bool CremationEffect(string? effect) => effect is "Cremation" or "CremationAltX" or "CremationAltY" or "CremationRoyale";

    public sealed partial class ProjectileSession
    {
        const string GeyserArt = "Metadata/Effects/Spells/corpse_eruption/CorpseEruptionGroundFX.ao";
        const string GeyserImpactArt = "Metadata/Effects/Spells/corpse_eruption/CorpseEruptionMortarExplode_01.ao";
        const string GeyserProjectile = "Metadata/Projectiles/CorpseEruptionProjectile";
        const int GeyserSpread = 21;
        readonly LinkedList<(uint Id, ushort Skill)> cremationGeysers = new();
        // The first detached action of the unrepeated monster cast (0x141423e30, 0x1419433b0).
        const byte GeyserDetach = 1;
        const ushort CorpseErruption = 0x9f7f; // ExileCorpseEruption → ActiveSkills[1201] → ActionTypes[782].
        sealed record MonsterGeyser(SpawnedMonster Actor, ushort Skill, ushort Sequence);
        readonly Dictionary<uint, MonsterGeyser> monsterCremationGeysers = [];

        internal void ReleaseMonsterCremation(uint owner, SpawnedMonster monster, MonsterAttack attack,
            (int X, int Y) at, int action, ushort sequence)
        {
            bool Current() => Active && MonsterPresent(Player, owner, monster);
            if (!Current() || SkillsFor(Player).Projectile(GeyserProjectile) is not { } mortar) return;
            var stats = NativeMonsterSkillStats(SkillsFor(Player), KirmesCremation, monster.Level);
            int Own(uint key) => NativeMonsterStat(stats, key);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => monster.Effects[key], Own);
            double rate = 1 + (Own(Stat.CremationFiresProjectilesFasterPlusPctFinal)
                + monster.Effects[Stat.CremationFiresProjectilesFasterPlusPctFinal]) / 100d;
            int intervalMs = Own(Stat.CremationBaseFiresProjectileEveryXMs);
            if (duration <= 0 || rate <= 0 || intervalMs <= 0) return;
            int count = Math.Clamp(Math.Max(1, Own(Stat.BaseNumberOfProjectiles)) + Own(Stat.NumberOfAdditionalProjectiles)
                + monster.Effects.AdditionalProjectiles, 1, 32);
            double area = monster.Effects.AreaScaleFactor;
            double radius = SkillArea.Radius(SkillArea.BaseRadius("Cremation", Own), Own, spell: true) * area;
            double spread = SkillArea.Radius(GeyserSpread, Own, spell: true) * area;
            if (radius <= 0 || spread <= 0) return;
            var shot = new SkillCatalog.MonsterProjectileInfo(mortar.Id, mortar.Speed, true, 1) { AreaRadius = radius };

            Advance();
            // CorpseErruption +0x2a0 (0x141310a80) starts both ground art and client mortars.
            // Replacing it uses the existing action's +0x300 stop (0x141310c30). Natural expiry is native.
            if (monsterCremationGeysers.TryGetValue(owner, out var previous) && previous.Actor == monster)
                World(owner, InstanceProtocol.ActionUpdate(owner, CorpseErruption, previous.Skill, previous.Sequence, [], GeyserDetach));
            var geyser = new MonsterGeyser(monster, attack.SkillId, sequence);
            monsterCremationGeysers[owner] = geyser;
            // Use the cast defaults from 0x1419e5460 for this unrepeated monster spell. The payload ends in the corpse cell.
            var payload = new BlobWriter().U32(0).U8(0).U32(0).U32(0).I32(at.X).I32(at.Y).ToArray();
            World(owner, InstanceProtocol.DetachedActionUpdate(owner, CorpseErruption, attack.SkillId, sequence, GeyserDetach, payload));
            long end = Runtime.Now + ProjectileRuntime.Time(duration);
            long spacing = Math.Max(1, ProjectileRuntime.Time(intervalMs / (1000d * count * rate)));
            Runtime.Schedule(end, Remove);
            Runtime.Schedule(Runtime.Now, Fire);

            void Fire()
            {
                if (!ReferenceEquals(monsterCremationGeysers.GetValueOrDefault(owner), geyser)) return;
                if (!Current() || Runtime.Now >= end) { Remove(); return; }
                var random = AreaRng(Player);
                double angle = random.NextDouble() * Math.Tau;
                double distance = Math.Max(1, Math.Sqrt(random.NextDouble()) * spread);
                var destination = (at.X + (int)Math.Round(Math.Cos(angle) * distance), at.Y + (int)Math.Round(Math.Sin(angle) * distance));
                var use = MonsterProjectileUse(this, owner, monster, attack with { Projectile = shot }, shot, action,
                    orderedAim: destination, sequence: sequence, releasedFrom: at, hideVisual: true);
                Runtime.Release(use with { Profile = use.Profile with { Count = 1 }, ProjectileTargets = null });
                Runtime.Schedule(Runtime.Now + spacing, Fire);
            }

            void Remove()
            {
                if (ReferenceEquals(monsterCremationGeysers.GetValueOrDefault(owner), geyser))
                    monsterCremationGeysers.Remove(owner);
            }
        }

        internal void ReleaseCremation(ushort skill, (int X, int Y) aim, uint target, bool volcano, double now,
            Func<bool> current, Action<(int X, int Y), int, double> hit, double more,
            SupportedGem? capturedGem = null, IReadOnlyDictionary<uint, int>? casterStats = null,
            PlacedAreaHit? placement = null, bool totem = false)
        {
            var gem = capturedGem ?? SupportedSkill(Player, skill);
            var stats = casterStats ?? CharacterPlayerStats(Player);
            var combined = MergeSkillStats(stats, gem.Stats);
            int Own(uint key) => gem.Stats.GetValueOrDefault(key);
            int Owner(uint key) => stats.GetValueOrDefault(key);
            int Get(uint key) => combined.GetValueOrDefault(key);
            int limit = Math.Max(0, Get(Stat.CorpseErruptionBaseMaximumNumberOfGeyers));
            if (limit == 0) return;
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Owner, Own);
            double rate = 1 + Get(Stat.CremationFiresProjectilesFasterPlusPctFinal) / 100d;
            double interval = rate > 0 ? Own(Stat.CremationBaseFiresProjectileEveryXMs) / (1000 * rate) : 0;
            if (duration <= 0 || interval <= 0) return;

            var at = aim;
            int radius = SkillRadius(Player, gem.Stats, spell: true, gem.Effect, stats);
            if (!volcano)
            {
                var corpse = target == 0 ? PlacedSpellCorpses(aim, PlacedCorpseSearchRadius, now).FirstOrDefault()
                    : new(target, Player.Area.Monsters.GetValueOrDefault(target)!);
                if (corpse.Value is not { } victim || !IsCorpse(victim) || !victim.Hostile || victim.Ailments.Shattered) return;
                at = victim.Walk.Position(now);
                ConsumeSpellCorpse(corpse.Key, victim, now, playerConsumes: placement is null && !totem);
                Effect(at.X, at.Y, DetonateDeadArt, ProjectileRuntime.Time(.5), radius);
                ApplyCorpseExplosion(skill, victim.MaxLife, at, radius, now, placement: placement, more: more, totem: totem);
            }
            while (cremationGeysers.Count >= limit) RemoveCremationGeyser(cremationGeysers.First!);
            uint id = Player.TakeObjectId();
            var geyser = cremationGeysers.AddLast((id, skill));
            var art = new EffectObject(at.X, at.Y, GeyserArt);
            Player.TrackProjectileObject(id);
            Create(id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), art.Blob()), wake: true);

            int count = GatewayProjectileDefaults.Resolve(GeyserProjectile, Get, 1, attack: false).Count;
            count = Math.Clamp(count, 1, 32);
            int chance = Own(Stat.CremationChanceToExplodeNearbyCorpseWhenFiringProjectiles);
            int spread = SkillRadius(Player, GeyserSpread, gem.Stats, spell: true, gem.Effect, stats);
            double speed = Math.Max(1, ProjectileSpeed.Scale(90, Owner, Own));
            long end = Runtime.Now + ProjectileRuntime.Time(duration);
            long spacing = Math.Max(1, ProjectileRuntime.Time(interval / count));
            Runtime.Schedule(end, () => { if (geyser.List is not null) RemoveCremationGeyser(geyser); });
            Runtime.Schedule(Runtime.Now, Fire);

            void Fire()
            {
                if (geyser.List is null || !Active || Runtime.Now >= end) return;
                if (!current()) { RemoveCremationGeyser(geyser); return; }
                double shotAt = ProjectileWorldTime(Player);
                var random = AreaRng(Player);
                if (chance > 0 && random.Next(100) < chance)
                {
                    var fresh = PlacedSpellCorpses(at, spread, shotAt).FirstOrDefault();
                    if (fresh.Value is { } consumed)
                    {
                        var pos = consumed.Walk.Position(shotAt);
                        ConsumeSpellCorpse(fresh.Key, consumed, shotAt, playerConsumes: placement is null && !totem);
                        Effect(pos.X, pos.Y, DetonateDeadArt, ProjectileRuntime.Time(.5), radius);
                        ApplyCorpseExplosion(skill, consumed.MaxLife, pos, radius, shotAt, placement: placement, more: more, totem: totem);
                    }
                }
                double angle = random.NextDouble() * Math.Tau;
                double distance = Math.Sqrt(random.NextDouble()) * spread;
                var destination = (X: at.X + (int)Math.Round(Math.Cos(angle) * distance),
                    Y: at.Y + (int)Math.Round(Math.Sin(angle) * distance));
                Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(.17 + distance / speed), () =>
                {
                    if (!Active || !current()) return;
                    Effect(destination.X, destination.Y, GeyserImpactArt, ProjectileRuntime.Time(.5), radius);
                    hit(destination, radius, ProjectileWorldTime(Player));
                });
                Runtime.Schedule(Runtime.Now + spacing, Fire);
            }
        }

        void RemoveCremationGeyser(LinkedListNode<(uint Id, ushort Skill)> geyser)
        {
            uint id = geyser.Value.Id;
            cremationGeysers.Remove(geyser);
            Player.UntrackProjectileObject(id);
            WorldRecords(id, () => [InstanceProtocol.RemoveObject(id)], remove: true);
        }

        internal void RetireCremationGeysers(IReadOnlyCollection<ushort> skills)
        {
            for (var geyser = cremationGeysers.First; geyser is not null;)
            {
                var next = geyser.Next;
                if (skills.Contains(geyser.Value.Skill)) RemoveCremationGeyser(geyser);
                geyser = next;
            }
        }

        internal void SchedulePlacedCremation(PlacedSkills.Placed placed, PlacedAreaHit placement, double more, double now,
            Func<bool> current)
        {
            var lifetime = CombatLifetime;
            var source = SupportedSkill(Player, placed.Skill) with { Stats = placed.Own };
            var caster = placed.Offense?.Caster ?? PlacedCasterStats(CharacterPlayerStats(Player));
            bool volcano = SkillsFor(Player).EffectId(placed.Effect) == "CremationAltY";
            bool Current() => Active && ReferenceEquals(lifetime, CombatLifetime) && current()
                && !Player.Closed && !Player.LeavingArea && Player.PlayerLife > 0;
            ScheduleContact(ProjectileRuntime.Time(now), Current, () =>
                ReleaseCremation(placed.Skill, placed.At, 0, volcano, ProjectileWorldTime(Player), Current,
                    (at, radius, time) => placement.Apply(Player, at, radius, time), more,
                    capturedGem: source, casterStats: caster, placement: placement));
        }

        internal void ScheduleTotemCremation(TotemState.Totem totem, ushort sequence, (int X, int Y) aim,
            double now, Func<bool> current, Func<bool>? pending = null)
        {
            var lifetime = CombatLifetime;
            bool Current() => Active && ReferenceEquals(lifetime, CombatLifetime) && current()
                && SpellTotemCurrent(Player, totem);
            bool Pending() => Current() && (pending?.Invoke() ?? true);
            ScheduleContact(ProjectileRuntime.Time(now), Pending, () =>
            {
                if (!Current()) return;
                var source = SupportedSkill(Player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(Player));
                double totemMore = Math.Max(0, 1 + source.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d);
                bool volcano = SkillsFor(Player).EffectId(source.Effect) == "CremationAltY";
                // Corpse Cremation keeps its corpse search around the totem; corpse-free Volcano casts at the aimed point.
                var target = volcano ? aim : totem.At;
                ReleaseCremation(totem.SkillId, target, 0, volcano, ProjectileWorldTime(Player), Current,
                    (at, radius, time) => TotemNovaLocked(Player, this, totem, at, radius, sequence),
                    totemMore, capturedGem: source, casterStats: caster, totem: true);
            });
        }

        void ClearCremationGeysers()
        {
            foreach (var geyser in cremationGeysers) RetireSkillEffectObject(geyser.Id);
            cremationGeysers.Clear();
            monsterCremationGeysers.Clear();
        }
    }
}
