using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int MercenaryVoidSphereEffect = 11443;
    static bool VoidSphereEffect(string? effect) => effect is "VoidSphere" or "VoidSphereAltX" or "VoidSphereRoyale"
        or GravitySphereTriggeredEffect;

    sealed record VoidSphere(ProjectileSession Source, uint Caster, uint Id, (int X, int Y) Centre,
        int Radius, int Hinder, int DamageTaken, HinderModifiers Modifiers, double Start, double End, Func<bool> Current, SpawnedMonster? HostileCaster)
    {
        public bool Hostile => HostileCaster is not null;
        public bool Active(double at) => at >= Start && at < End && Current()
            && (Hostile || Source.Active && Source.Player.PlayerLife > 0);
    }

    static readonly RuleTable<GameArea, Dictionary<uint, VoidSphere>> VoidSpheres = new();
    static volatile bool AnyVoidSpheres;

    static int VoidSphereHinder(GameArea area, SpawnedMonster target, double now)
    {
        if (!double.IsFinite(now)) return 0;
        if (!AnyVoidSpheres || !VoidSpheres.TryGetValue(area, out var spheres) || spheres.Count == 0
            || !target.Hostile || target.Dead || target.WorldHidden || target.OwnerId is not null
            || target.Effects[Stat.ImmuneToHinder] != 0 || target.Effects[Stat.YouCannotBeHindered] != 0) return 0;
        var at = target.Walk.Position(now);
        double slow = 0;
        foreach (var sphere in spheres.Values)
            if (sphere.HostileCaster is null && sphere.Active(now))
                slow = Math.Max(slow, sphere.Hinder * (1 - Dist(at, sphere.Centre) / sphere.Radius));
        return (int)Math.Round(slow * Math.Max(0, 1 + target.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d));
    }

    sealed class HostileVoidSphereHold
    {
        public readonly object Holder = new();
        public uint Caster;
        public int Slow;
    }

    static readonly RuleTable<Player, HostileVoidSphereHold> HostileVoidSphereHolders = new();

    internal static void RemoveHostileVoidSphereHindersOnUnload()
    {
        foreach (var (player, hold) in HostileVoidSphereHolders.ToArray())
        {
            HostileVoidSphereHolders.Remove(player);
            if (DebuffsOf.TryGetValue(player, out var set))
            {
                lock (set.BuffCommitGate)
                {
                    GameArea? area;
                    List<PlayerDebuff>? removed = null;
                    lock (set)
                    {
                        area = set.GameArea;
                        if (area is not null && ReferenceEquals(area, player.Area))
                        {
                            for (int i = set.Active.Count - 1; i >= 0; i--)
                            {
                                var debuff = set.Active[i];
                                if (!ReferenceEquals(debuff.Holder, hold.Holder)) continue;
                                set.Active.RemoveAt(i);
                                (removed ??= []).Add(debuff);
                            }
                            if (removed is not null) set.Revision++;
                        }
                    }
                    if (removed is not null && area is not null)
                        for (int i = 0; i < removed.Count; i++)
                            ClearPlayerDebuff(area, player, removed[i]);
                }
            }
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
        HostileVoidSphereHolders.Clear();
    }

    static async Task TickHostileVoidSphereHinder(Player player)
    {
        var area = player.Area;
        HostileVoidSphereHolders.TryGetValue(player, out var hold);
        if (!VoidSpheres.TryGetValue(area, out var spheres) && hold is null) return;
        double initialNow = AreaTime(player);
        if (hold is null && (spheres is null
            || !spheres.Values.Any(sphere => sphere.Hostile && sphere.Active(initialNow)))) return;
        uint caster = 0;
        int slow = 0;
        if (spheres is not null && spheres.Values.Any(sphere => sphere.Hostile && sphere.Active(initialNow)))
            await SendWorldBatch(player, [], _ =>
            {
                if (!ReferenceEquals(player.Area, area) || player.PlayerLife == 0 || player.Paused || InGracePeriod(player)) return null;
                double now = AreaTime(player);
                var at = player.Walk.Position(now);
                double strongest = 0;
                foreach (var sphere in spheres.Values)
                {
                    if (sphere.HostileCaster is not { } enemy || !enemy.CanFight(player)
                        || !sphere.Active(now) || !sphere.Current()) continue;
                    double magnitude = sphere.Hinder * (1 - Dist(at, sphere.Centre) / sphere.Radius);
                    if (magnitude <= strongest) continue;
                    strongest = magnitude;
                    caster = sphere.Caster;
                }
                if (strongest > 0 && PlayerStat(player, Stat.YouCannotBeHindered) == 0 && PlayerStat(player, Stat.ImmuneToHinder) == 0)
                    slow = (int)Math.Clamp(Math.Round(strongest * (1 + PlayerStat(player, Stat.HinderEffectOnSelfPlusPct) / 100d)), 0, 100);
                return null;
            });
        if (!ReferenceEquals(player.Area, area)) return;
        if (slow > 0)
        {
            if (hold is not null && hold.Slow == slow && hold.Caster == caster && HasPlayerDebuff(player, HinderedBuffRow)) return;
            hold ??= HostileVoidSphereHolders.GetValue(player, static _ => new HostileVoidSphereHold());
            hold.Slow = slow;
            hold.Caster = caster;
            await HoldPlayerDebuff(player, hold.Holder, HinderedBuffRow, caster,
                new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = -slow, [Stat.IsHindered] = 1 });
        }
        else if (hold is not null)
        {
            HostileVoidSphereHolders.Remove(player);
            await ReleasePlayerDebuff(player, hold.Holder);
        }
    }

    // The enchantment follows distance like the slow, but does not require the target to be hindered.
    static int VoidSphereDamageTaken(SpawnedMonster target, double now)
    {
        if (!double.IsFinite(now)) return 0;
        if (!AnyVoidSpheres || target.ActiveArea is not { } area || !VoidSpheres.TryGetValue(area, out var spheres) || spheres.Count == 0
            || target is not { Hostile: true, Dead: false, Life: > 0, WorldHidden: false, OwnerId: null }) return 0;
        double taken = 0;
        foreach (var sphere in spheres.Values)
            if (!sphere.Hostile && sphere.DamageTaken > 0 && sphere.Active(now) && sphere.Current())
                taken = Math.Max(taken, sphere.DamageTaken * (1 - Dist(target.Walk.Position(now), sphere.Centre) / sphere.Radius));
        return (int)Math.Round(taken);
    }

    static HinderModifiers VoidSphereHinderModifiers(GameArea area, SpawnedMonster target, double now)
    {
        HinderModifiers strongest = default;
        if (!double.IsFinite(now)) return strongest;
        if (!AnyVoidSpheres || !VoidSpheres.TryGetValue(area, out var spheres) || spheres.Count == 0
            || !target.Hostile || target.Dead || target.WorldHidden || target.OwnerId is not null) return strongest;
        double effect = Math.Max(0, 1 + target.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d);
        if (effect <= 0) return strongest;
        var at = target.Walk.Position(now);
        foreach (var sphere in spheres.Values)
            if (!sphere.Hostile && sphere.Hinder > 0 && sphere.Active(now) && Dist(at, sphere.Centre) is double distance && distance < sphere.Radius
                && (int)Math.Round(sphere.Hinder * (1 - distance / sphere.Radius) * effect) > 0)
                strongest = strongest.Strongest(sphere.Modifiers);
        return strongest;
    }

    // Run at death; a pre-existing corpse in the circle is not consumed.
    static bool ConsumeVoidSphereCorpseLocked(Player player, uint id, SpawnedMonster corpse, double now)
    {
        var area = player.Area;
        if (!VoidSpheres.TryGetValue(area, out var spheres) || spheres.Count == 0
            || !corpse.Hostile || corpse.OwnerId is not null || corpse.Ailments.Shattered || !IsCorpse(corpse)
            || area.Monsters.GetValueOrDefault(id) != corpse) return false;
        VoidSphere? consumer = null;
        var at = corpse.Walk.Position(now);
        foreach (var sphere in spheres.Values)
            if (sphere.HostileCaster is null && sphere.Active(now) && Dist(sphere.Centre, at) <= sphere.Radius && sphere.Current()
                && (consumer is null || sphere.Start > consumer.Start || sphere.Start == consumer.Start && sphere.Id < consumer.Id))
                consumer = sphere;
        if (consumer is null) return false;
        corpse.CorpseConsumed = true;
        area.Monsters.Remove(id);
        if (consumer.Caster == consumer.Source.Player.Id)
            NoteCorpseConsumedLocked(consumer.Source.Player, corpse);
        return true;
    }

    public sealed partial class ProjectileSession
    {
        const string VoidSphereArt = "Metadata/Effects/Spells/black_hole/void.ao";
        const string VoidSpherePulseArt = "Metadata/Effects/Spells/black_hole/void_shockwave.ao";
        GameArea? voidSphereArea;

        internal bool HasVoidSphere(uint caster) => VoidSpheres.TryGetValue(Player.Area, out var spheres)
            && spheres.ContainsKey(caster);

        readonly record struct VoidSpherePattern(double Duration, long Interval, int Radius, int Hinder, int DamageTaken,
            HinderModifiers Modifiers, bool Delayed);

        VoidSpherePattern? CaptureVoidSphere(int effect, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int>? caster = null)
        {
            var stats = caster ?? CharacterPlayerStats(Player);
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                stats.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(Player, effect));
            int milliseconds = own.GetValueOrDefault(Stat.BaseBlackholeTickRateMs);
            int baseRadius = own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
            int radius = caster is null
                ? (baseRadius > 0 ? SkillRadius(Player, own, spell: true, effect)
                    : SkillRadius(Player, 38, own, spell: true, effect))
                : NonPlayerSkillRadius(Player, baseRadius > 0 ? baseRadius : 38, own, spell: true, effect, caster);
            if (duration <= 0 || milliseconds <= 0 || radius <= 0) return null;
            double rate = 1 + ((double)stats.GetValueOrDefault(Stat.BlackholePulseFrequencyPlusPct)
                + own.GetValueOrDefault(Stat.BlackholePulseFrequencyPlusPct)) / 100;
            long interval = ProjectileRuntime.Time(Math.Max(TickSeconds, milliseconds / (1000 * Math.Max(.01, rate))));
            return new(duration, interval, radius, Math.Max(0, -own.GetValueOrDefault(Stat.BlackholeHinderPct)),
                ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.BlackholeDamageTakenPlusPct)
                    + own.GetValueOrDefault(Stat.BlackholeDamageTakenPlusPct)), HinderModifiers.Of(stats, own),
                SkillsFor(Player).EffectId(effect) == "VoidSphereAltX");
        }

        public void ReleaseVoidSphere(uint caster, int effect, IReadOnlyDictionary<uint, int> own,
            (int X, int Y) centre, Func<bool> current, Action<(int X, int Y), int, double> hit,
            IReadOnlyDictionary<uint, int>? casterStats = null)
        {
            if (CaptureVoidSphere(effect, own, casterStats) is { } pattern)
                ReleaseVoidSphere(caster, pattern, centre, current, hit);
        }

        internal void ReleaseMercenaryVoidSphere(uint caster, SpawnedMonster monster, MonsterAttack attack,
            (int X, int Y) centre, ushort sequence)
        {
            var stats = GolemData.Skill(SkillsFor(Player), MercenaryVoidSphereEffect, monster.Level).Stats;
            int Own(uint key) => stats.GetValueOrDefault(key);
            int Source(uint key) => monster.Effects[key];
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Source, Own);
            int milliseconds = Own(Stat.BaseBlackholeTickRateMs);
            double scale = monster.Effects.AreaScaleFactor > 0 ? monster.Effects.AreaScaleFactor : 1;
            int radius = (int)Math.Round(SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), Own, spell: true) * scale);
            int hinder = Math.Max(0, -Own(Stat.BlackholeHinderPct));
            System.Diagnostics.Debug.Assert(duration > 0 && milliseconds > 0 && radius > 0 && hinder > 0);
            if (duration <= 0 || milliseconds <= 0 || radius <= 0) return;
            double rate = 1 + ((double)Own(Stat.BlackholePulseFrequencyPlusPct) + Source(Stat.BlackholePulseFrequencyPlusPct)) / 100d;
            long interval = ProjectileRuntime.Time(Math.Max(TickSeconds, milliseconds / (1000 * Math.Max(.01, rate))));
            var area = Player.Area;
            bool Current() => Active && ReferenceEquals(Player.Area, area)
                && MonsterAreaAlive(area, caster, monster) && monster.Hostile;
            var hitAttack = attack with
            {
                Damage = MonsterModEffects.ConvertHit(attack.Damage,
                    new DamageConversion().AddSkill(DamageType.Physical,
                    DamageType.Chaos,
                    Own(Stat.SkillPhysicalDamagePctToConvertToChaos))),
            };
            ReleaseVoidSphere(caster, new VoidSpherePattern(duration, interval, radius, hinder, 0, default, false), centre, Current, (at, reach, _) =>
            {
                var peers = AreaPlayers(Player).Where(peer => !peer.Paused && peer.PlayerLife > 0).ToArray();
                Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, caster, monster, hitAttack,
                    at, reach, sequence, current: Current))));
            }, monster);
        }

        long ReleaseVoidSphere(uint caster, VoidSpherePattern pattern, (int X, int Y) centre, Func<bool> current,
            Action<(int X, int Y), int, double> hit, SpawnedMonster? hostileCaster = null)
        {
            var (duration, interval, radius, hinder, damageTaken, modifiers, delayed) = pattern;
            long end = Runtime.Now + ProjectileRuntime.Time(duration);
            uint id = Player.TakeObjectId();
            var area = Player.Area;
            AnyVoidSpheres = true;
            if (!VoidSpheres.TryGetValue(area, out var spheres)) VoidSpheres.AddOrUpdate(area, spheres = []);
            if (spheres.TryGetValue(caster, out var previous)) previous.Source.RemoveVoidSphere(spheres, previous, retire: false);
            var sphere = new VoidSphere(this, caster, id, centre, radius, hinder, damageTaken, modifiers, ProjectileWorldTime(Player),
                end / (double)ProjectileRuntime.QuantaPerSecond, current, hostileCaster);
            voidSphereArea = area;
            spheres.Add(caster, sphere);
            Player.TrackProjectileObject(id);
            Create(id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(centre.X, centre.Y, VoidSphereArt).Blob()), wake: true);
            Runtime.Schedule(end, () => RemoveVoidSphere(spheres, sphere, retire: false));
            int pulses = 0;
            if (delayed)
            {
                long first = Runtime.Now + interval;
                if (first < end) Runtime.Schedule(first, Pulse);
            }
            else Pulse();
            return end;

            void Pulse()
            {
                if (spheres.GetValueOrDefault(caster) != sphere) return;
                if (!Active || !current()) { RemoveVoidSphere(spheres, sphere, retire: false); return; }
                double now = ProjectileWorldTime(Player);
                if (ServerTrace.Projectiles)
                    Console.WriteLine($"[void-sphere] actor={id:x} caster={caster:x} at={now:F3} centre={centre.X},{centre.Y} pulse={pulses + 1}");
                // The first pulses draw enemies more strongly. Pull does not stagger or restart an enemy's attack.
                double pull = pulses++ < 3 ? 4 : 1;
                // shortcut: enemy spheres hinder players without pulling or consuming corpses until those paths are supported.
                foreach (var (targetId, monster) in hostileCaster is null ? area.MonstersNear(centre, radius)
                    : Enumerable.Empty<KeyValuePair<uint, SpawnedMonster>>())
                {
                    if (monster is not { Hostile: true, WorldHidden: false, Dead: false, Life: > 0, OwnerId: null,
                            Scripted: false, StageRunning: false, Asleep: false, Rarity: not MonsterRarity.Unique }
                        || monster.Variety is { MovementSpeed: 0 } or { Immobile: true }
                        || monster.Effects[Stat.CannotBeKnockedBack] != 0
                        || ArenaHazards.Untargetable(Player, monster)) continue;
                    var at = monster.Walk.Position(now);
                    if (Dist(at, centre) > radius) continue;
                    int size = LivingCollision.Size(monster);
                    if (KnockbackDestination(centre, at, pull, (x, y) => Player.Layout.WalkableFor(x, y, size)
                        && !Player.Barrier.Contains((x, y)), reversed: true, minSeparation: size) is not { } landing) continue;
                    monster.Walk.Teleport(landing.X, landing.Y, now);
                    World(targetId, InstanceProtocol.Teleport(targetId, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ));
                }
                Effect(centre.X, centre.Y, VoidSpherePulseArt, Math.Min(interval, ProjectileRuntime.Time(.35)), radius);
                hit(centre, radius, now);
                long next = Runtime.Now + interval;
                if (next < end) Runtime.Schedule(next, Pulse);
            }
        }

        void SuspendVoidSphere((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) from, (int X, int Y) aim, VoidSpherePattern pattern,
            double damageMore, double hitAndAilmentMore, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0) is not { } snapshot) return;
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var saved = snapshot with { Actor = id, Origin = from };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                long end = ReleaseVoidSphere(id, pattern, aim, Current, (at, radius, _) =>
                    ReplayDelayedMirageHit(gem, saved, at, radius, critical, Current,
                        damageMore, hitAndAilmentMore * suspension.More));
                return Task.FromResult(end);
            }, art: suspendedArt);
        }

        public void RemoveVoidSphereForCaster(uint caster)
        {
            if (VoidSpheres.TryGetValue(Player.Area, out var spheres)
                && spheres.TryGetValue(caster, out var sphere)
                && sphere.Source == this)
                RemoveVoidSphere(spheres, sphere, retire: false);
        }

        void RemoveVoidSphere(Dictionary<uint, VoidSphere> spheres, VoidSphere sphere, bool retire)
        {
            if (spheres.GetValueOrDefault(sphere.Caster) != sphere) return;
            spheres.Remove(sphere.Caster);
            if (retire) RetireSkillEffectObject(sphere.Id);
            else RemoveTrackedObject(sphere.Id);
        }

        void ClearVoidSpheres()
        {
            if (voidSphereArea is not { } area) return;
            voidSphereArea = null;
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
            void Remove(GameArea target)
            {
                if (!VoidSpheres.TryGetValue(target, out var spheres)) return;
                foreach (var sphere in spheres.Values.Where(sphere => sphere.Source == this).ToArray())
                    RemoveVoidSphere(spheres, sphere, retire: true);
            }
        }
    }
}
