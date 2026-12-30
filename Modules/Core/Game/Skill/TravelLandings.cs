using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static async Task<(int X, int Y)?> CommitTravelLanding(Player player, (int X, int Y) landing, Func<bool> current)
    {
        (int X, int Y)? departure = null;
        await SendWorldRecord(player, player.Id, [], "travel skill landing", atGate: () =>
        {
            if (!current() || player.Closed || player.LeavingArea || player.PlayerLife == 0) return null;
            if (!player.Layout.WalkableFor(landing.X, landing.Y, 0) || player.Barrier.Contains(landing)) return null;
            double now = ProjectileWorldTime(player);
            departure = player.Walk.Position(now);
            player.Walk.TeleportForSkill(landing.X, landing.Y, now);
            return InstanceProtocol.Teleport(player.Id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ);
        });
        return departure;
    }

    public sealed partial class ProjectileSession
    {
        internal int WarpCount;
        internal long LastWarpTime;
        internal (int X, int Y) LastWarpDestination;
    }

    // Triggerbots cast together from the same travel leg and share its physical teleport.
    internal sealed class LightningWarpVolley
    {
        internal (int X, int Y)? Origin;
        internal (int X, int Y)? Departure;
        internal long Due;
    }

    const string VaalLightningWarpEffect = "VaalLightningWarpInstant";
    internal const int MercenaryLightningWarpTrap = 1250;

    sealed record MonsterWarpTrap((int X, int Y) Destination, double Delay, int Radius);

    static MonsterWarpTrap CaptureMonsterWarpTrap(Player player, MonsterPlacedObjects.Trap trap, (int X, int Y) aim)
    {
        var source = trap.Monster;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryLightningWarpTrap, source.Level).Stats;
        int Own(uint stat) => stats.GetValueOrDefault(stat);
        var effects = source.Effects;
        int Get(uint stat) => ActorScale.Saturate((long)Own(stat) + effects[stat]);
        var landing = MovementLanding(player, MercenaryLightningWarpTrap, trap.At, aim);
        double length = Dist(trap.At, landing);
        int walkMs = source.Walk.Speed > 0 ? (int)Math.Min(int.MaxValue, 1000 * length / source.Walk.Speed) : 0;
        double delay = .1 + SkillDurationModifiers.Seconds(walkMs, key => effects[key], Own);
        int radius = SkillArea.Radius(SkillArea.BaseRadius("LightningWarp", Own), Get, spell: true);
        return new(landing, delay, radius);
    }

    static void StartMonsterWarpTrap(Player player, MonsterPlacedObjects placed, MonsterPlacedObjects.Trap trap, MonsterWarpTrap warp, ushort sequence)
    {
        var area = player.Area;
        var instance = player.Instance;
        bool Current(Player peer) => CurrentGameWork && ReferenceEquals(peer.Area, area)
            && ReferenceEquals(area.Monsters.GetValueOrDefault(trap.Owner), trap.Monster)
            && placed.Traps.GetValueOrDefault(trap.Id) is { Spent: true }
            && (!trap.Monster.Dead || trap.Monster.Effects[Stat.KillTrapsMinesAndTotemsOnDeath] == 0);
        MonsterAreaAfter(player, area, warp.Delay, async () =>
        {
            if (instance is null || AreaViewer(player, instance, area) is not { } view) return;
            if (!Current(view) || !view.Layout.WalkableFor(warp.Destination.X, warp.Destination.Y, 0)
                || view.Barrier.Contains(warp.Destination)) return;
            await SendWorldRecord(view, trap.Id, InstanceProtocol.Teleport(trap.Id, warp.Destination.X, warp.Destination.Y),
                "mercenary Lightning Warp Trap");
            var peers = AreaPlayersIn(instance, area);
            Task Hit((int X, int Y) at) => Task.WhenAll(peers.Select(peer =>
                MonsterPeerAreaHit(peer, area, trap.Owner, trap.Monster, trap.Payload, at, warp.Radius,
                    sequence, current: () => Current(peer))));
            await Hit(trap.At);
            await Hit(warp.Destination);
        });
    }

    internal static bool IsLightningWarpEffect(string? effect) =>
        IsRegularLightningWarp(effect) || effect == VaalLightningWarpEffect;

    static bool IsRegularLightningWarp(string? effect) =>
        effect is "LightningWarp" or "LightningWarpHardMode" or "LightningWarpRoyale";

    internal enum WarpTrigger { PoetsPen, Spellslinger }

    static bool ScheduleLightningWarp(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        Func<bool> current, SkillCriticalRoll? critical, double vaalDamageMore = 1, bool triggered = false,
        LightningWarpVolley? volley = null,
        WarpTrigger? warpArtSource = null)
    {
        var session = ProjectilesFor(player);
        var source = SupportedSkill(player, gem.Id);
        bool vaal = SkillsFor(player).EffectId(gem.Effect) == VaalLightningWarpEffect;
        int Own(uint name) => GolemStat(source.Stats, name);
        int? cast = triggered ? 0 : CastMs(player, gem.Effect, gem.Id);
        if (cast is null) return false;
        var lifetime = CombatLifetime;
        var sourceLifetime = CaptureGemSourceLifetimeLocked(player, gem.Id, gem.Effect);
        double started = AreaTime(player);
        bool Active() => session.Active && ReferenceEquals(lifetime, CombatLifetime) && player.PlayerLife > 0
            && !player.LeavingArea && player.PendingTransfer is null;
        bool SourceCurrent() => Active() && (sourceLifetime is null || player.GemSourceLifetimes.IsCurrent(sourceLifetime))
            && SameTriggerSource(source, SupportedSkill(player, gem.Id));
        // At the cast clip's contact like every other spell, not at its end: the next action arrives about then
        // and would retire this one (current) with its cost already paid.
        double interval = cast.Value / 1000d;
        double windup = triggered ? 0 : interval
            * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
        int repeats = triggered || vaal ? 0 : SpellRepeats(player, gem.Id, gem.Effect);
        SacrificeUse? sacrifice = null;
        for (int repeat = 0; repeat <= repeats; repeat++)
        {
            int index = repeat;
            long release = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(started + windup + index * interval));
            session.Runtime.Schedule(release, () => Release(index));
        }
        return true;

        void Release(int repeat)
        {
            if (!SourceCurrent() || !current()
                || !vaal && session.WarpCount >= Own(Stat.MaxNumberOfLightningWarpMarkers)) return;
            double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            var origin = volley?.Origin
                ?? (vaal || session.WarpCount == 0 ? player.Walk.Position(now) : session.LastWarpDestination);
            var landing = MovementLanding(player, gem.Effect, origin, aim);
            // Repeats may use the exact destination of the preceding marker.
            if ((origin == landing && (repeat == 0 || aim != landing)) || player.Walk.Speed <= 0) return;
            var playerStats = CharacterPlayerStats(player);
            // Poet's Pen and Spellslinger markers time short warps as ten cells without moving the target.
            double distance = Dist(origin, landing);
            if (warpArtSource is not null && !vaal) distance = Math.Max(10, distance);
            int walkMs = (int)Math.Min(int.MaxValue, 1000 * distance / player.Walk.Speed);
            double delay = .1 + SkillDurationModifiers.Seconds(walkMs, n => GolemStat(playerStats, n), Own,
                vaal ? SkillDurationModifiers.Kinds.Vaal : SkillDurationModifiers.Kinds.None);
            if (vaal)
            {
                session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(delay), () =>
                {
                    if (SourceCurrent()) WarpEnemies(player, session, gem, origin, landing, source, critical, SourceCurrent, vaalDamageMore);
                });
                return;
            }
            var castSacrifice = sacrifice ??= new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem, triggered: triggered);
            castSacrifice.AddedChaos(() => session.Enqueue(() => SendPlayerMana(player, "Lightning Warp sacrifice")));
            bool firstWarp = volley?.Origin is null;
            long due = firstWarp ? Math.Max(session.Runtime.Now, session.LastWarpTime) + ProjectileRuntime.Time(delay) : volley!.Due;
            if (warpArtSource is not null && firstWarp)
            {
                bool lockstep = player.Connection.LockstepClient;
                ushort sequence = NextLockstepSequence(player);
                if (!lockstep) sequence &= 0x7fff;
                // Warp derives its base duration from distance. Publish increases and
                // the multiplicative part separately before the native action, since
                // network stat sets don't evaluate the virtual stat calculators.
                int increased = ActorScale.Saturate((long)GolemStat(playerStats, Stat.SkillEffectDurationPlusPct)
                    + Own(Stat.SkillEffectDurationPlusPct));
                double more = SkillDurationModifiers.Seconds(1000,
                    n => n == Stat.SkillEffectDurationPlusPct ? 0 : GolemStat(playerStats, n),
                    n => n == Stat.SkillEffectDurationPlusPct ? 0 : Own(n));
                int finalPct = (int)Math.Round(100 * (more - 1));
                session.World(player.Id, InstanceEntities.SkillStatsUpdate(player.Id, gem.Id, 0,
                    [(Stat.VirtualSkillEffectDurationPlusPct, increased),
                     (Stat.VirtualSkillEffectDurationPluspercentFinal, finalPct)]));
                session.World(player.Id, InstanceProtocol.InstantAction(player.Id, gem.Id, landing.X, landing.Y,
                    origin: origin, sequence: sequence, flags: lockstep ? (ushort)0x101 : (ushort)0, triggered: true));
            }
            if (firstWarp && volley is not null)
            {
                volley.Origin = origin;
                volley.Due = due;
            }
            session.WarpCount++;
            session.LastWarpTime = due;
            session.LastWarpDestination = landing;
            session.Runtime.Schedule(due, () =>
            {
                session.WarpCount--;
                if (!SourceCurrent()) return;
                session.Enqueue(async () =>
                {
                    var departure = firstWarp ? await CommitTravelLanding(player, landing, SourceCurrent) : volley!.Departure;
                    if (firstWarp && volley is not null) volley.Departure = departure;
                    if (departure is not { } from) return;
                    Task Hit((int X, int Y) at) => AreaSkillHit(player, gem.Id, gem, at, at,
                        immediate: true, criticalRoll: critical, repeat: repeat,
                        sacrifice: castSacrifice, triggeredCurrent: SourceCurrent);
                    await Hit(from);
                    if (departure != landing) await Hit(landing);
                });
            });
        }
    }

    static double ProxyLightningWarpDelay(Player player, SupportedGem source, IReadOnlyDictionary<uint, int> caster,
        (int X, int Y) origin, (int X, int Y) landing, bool vaal)
    {
        int walkMs = (int)Math.Min(int.MaxValue, 1000 * Dist(origin, landing) / player.Walk.Speed);
        return .1 + SkillDurationModifiers.Seconds(walkMs, n => GolemStat(caster, n),
            n => GolemStat(source.Stats, n), vaal ? SkillDurationModifiers.Kinds.Vaal : SkillDurationModifiers.Kinds.None);
    }

    internal static bool ReleaseProxyLightningWarp(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) origin, (int X, int Y) aim, Func<bool> current, IReadOnlyDictionary<uint, int> caster,
        out double delay, Action<(int X, int Y), double> hit,
        Action<(int X, int Y), double, IReadOnlyDictionary<uint, SpawnedMonster>>? hitTargets = null,
        Action<(int X, int Y)>? teleport = null, Action? completed = null)
    {
        delay = 0;
        if (!session.Active || !current()) return false;
        string? effect = SkillsFor(player).EffectId(gem.Effect);
        bool vaal = effect == VaalLightningWarpEffect;
        var landing = MovementLanding(player, gem.Effect, origin, aim, source.Stats, caster);
        if (landing == origin || player.Walk.Speed <= 0) return false;
        int radius = SkillRadius(player, SkillArea.BaseRadius(effect, source.Stats.GetValueOrDefault), source.Stats, spell: true, gem.Effect, caster);
        delay = ProxyLightningWarpDelay(player, source, caster, origin, landing, vaal);
        session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(delay),
            () => session.Active && current(), () =>
            {
                if (vaal)
                {
                    WarpEnemiesProxy(player, session, gem, source, origin, landing, radius, current, hitTargets);
                    completed?.Invoke();
                    return;
                }
                // A door can close after the warp was scheduled. A blocked landing still ends the cast.
                if (player.Layout.WalkableFor(landing.X, landing.Y, 0) && !player.Barrier.Contains(landing))
                {
                    teleport?.Invoke(landing);
                    hit(origin, radius);
                    hit(landing, radius);
                }
                completed?.Invoke();
            });
        return true;
    }

    static void WarpEnemiesProxy(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        SupportedGem source, (int X, int Y) origin, (int X, int Y) landing, int radius,
        Func<bool> inArea, Action<(int X, int Y), double, IReadOnlyDictionary<uint, SpawnedMonster>>? hitTargets)
    {
        bool Current() => inArea() && SameTriggerSource(source, SupportedSkill(player, gem.Id));
        if (!Current() || hitTargets is null) return;
        double now = ProjectileWorldTime(player);
        var targets = player.Area.MonstersNear(origin, radius).Where(entry =>
                entry.Value is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false, Invulnerable: false, OwnerId: null }
                && Dist(origin, entry.Value.Walk.Position(now)) <= radius).ToDictionary();
        if (targets.Count == 0) return;
        hitTargets(origin, radius, targets);
        if (!Current()) return;
        var arrivals = new Dictionary<uint, SpawnedMonster>();
        foreach (var (id, target) in targets)
        {
            if (!MonsterPresent(player, id, target) || target.Invulnerable || !target.Hostile
                || target.Rarity == MonsterRarity.Unique
                || target.Variety is { MovementSpeed: 0 } or { Immobile: true }
                || target.Variety is not null && target.Walk.Speed <= 0) continue;
            var at = target.Walk.Position(now);
            if (Dist(origin, at) > radius) continue;
            var destination = (X: landing.X + at.X - origin.X, Y: landing.Y + at.Y - origin.Y);
            int size = LivingCollision.Size(target);
            bool Walkable((int X, int Y) cell) => player.Layout.WalkableFor(cell.X, cell.Y, size) && !player.Barrier.Contains(cell);
            if (!Walkable(destination)) destination = landing;
            if (!Walkable(destination)) continue;
            target.Walk.Teleport(destination.X, destination.Y, now);
            player.Area.Grid.Set(new(id), destination);
            target.ActionGeneration++;
            Game.CancelMonsterAction(player.Area, target);
            target.LastTarget = null;
            session.World(id, InstanceProtocol.Teleport(id, destination.X, destination.Y, worldZ: InstanceProtocol.FollowTerrainZ), "Vaal Lightning Warp");
            arrivals.Add(id, target);
        }
        if (arrivals.Count > 0) hitTargets(landing, radius, arrivals);
    }

    static void WarpEnemies(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) origin, (int X, int Y) landing, SupportedGem source, SkillCriticalRoll? critical, Func<bool> inArea,
        double damageMore)
    {
        bool Current() => inArea() && SameTriggerSource(source, SupportedSkill(player, gem.Id));
        if (!Current()) return;
        int radius = SkillRadius(player, source.Stats, spell: true, gem.Effect);
        double now = ProjectileWorldTime(player);
        var targets = player.Area.MonstersNear(origin, radius).Where(entry =>
            entry.Value is { Hostile: true, Dead: false, Life: > 0, WorldHidden: false, Invulnerable: false, OwnerId: null }
            && Dist(origin, entry.Value.Walk.Position(now)) <= radius).ToDictionary();
        if (targets.Count == 0) return;

        var sacrifice = new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem);
        // Immediate hits with a scheduled session commit on this frame and queue their presentation.
        void Hit((int X, int Y) at, IReadOnlyDictionary<uint, SpawnedMonster> eligible) =>
            _ = AreaSkillHitForUse(null, player, gem.Id, gem, at, at, immediate: true, criticalRoll: critical, radiusOverride: radius,
                sacrifice: sacrifice, triggeredCurrent: Current, scheduledSession: session, hitAndAilmentMore: damageMore, targetFilter: (id, _) =>
                    eligible.TryGetValue(id, out var target) && ReferenceEquals(target, player.Area.Monsters.GetValueOrDefault(id)));
        Hit(origin, targets);
        if (!Current()) return;

        var arrivals = new Dictionary<uint, SpawnedMonster>();
        foreach (var (id, target) in targets)
        {
            if (!MonsterPresent(player, id, target) || target.Invulnerable || !target.Hostile
                || target.Rarity == MonsterRarity.Unique
                || target.Variety is { MovementSpeed: 0 } or { Immobile: true }
                || target.Variety is not null && target.Walk.Speed <= 0) continue;
            var at = target.Walk.Position(now);
            if (Dist(origin, at) > radius) continue;
            var destination = (X: landing.X + at.X - origin.X, Y: landing.Y + at.Y - origin.Y);
            int size = LivingCollision.Size(target);
            bool Walkable((int X, int Y) cell) => player.Layout.WalkableFor(cell.X, cell.Y, size) && !player.Barrier.Contains(cell);
            if (!Walkable(destination)) destination = landing;
            if (!Walkable(destination)) continue;
            target.Walk.Teleport(destination.X, destination.Y, now);
            player.Area.Grid.Set(new(id), destination);
            target.ActionGeneration++;
            Game.CancelMonsterAction(player.Area, target);
            target.LastTarget = null;
            session.World(id, InstanceProtocol.Teleport(id, destination.X, destination.Y, worldZ: InstanceProtocol.FollowTerrainZ), "Vaal Lightning Warp");
            arrivals.Add(id, target);
        }
        if (arrivals.Count > 0) Hit(landing, arrivals);
    }
}
