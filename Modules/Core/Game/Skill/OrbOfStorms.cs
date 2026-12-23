using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // The mercenary orb expires after a fixed number of strikes instead of a duration.
    const int MercenaryOrbOfStorms = 5385;

    /// <summary>A monster's Orb of Storms, whoever casts it: the skills of the client's <c>StormCloud</c> action that stand
    /// for a time of their own.</summary>
    internal static bool MonsterStormOrb(int? effect) =>
        effect is int row && SkillCatalog.ActionTypeId(row) == "StormCloud";

    /// <summary>How many orbs one caster keeps: one, and what the skill adds (the Guardian of the North: eight).</summary>
    internal static int StormOrbLimit(IReadOnlyDictionary<uint, int> stats) =>
        1 + Math.Max(0, stats.GetValueOrDefault(Stat.NumberOfAdditionalStormCloudsAllowed));

    /// <summary>A monster's Orb of Storms recast floor: while all its orbs still stand a new one would evict the oldest,
    /// and one replaced sooner than its first bolt never strikes.</summary>
    internal static double MonsterStormOrbCooldown(int? effect, IReadOnlyDictionary<uint, int> stats)
    {
        if (!MonsterStormOrb(effect)) return 0;
        int duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (duration > 0) return duration / 1000d / StormOrbLimit(stats);
        int interval = stats.GetValueOrDefault(Stat.OrbOfStormsBaseBoltFrequencyMs);
        int hits = stats.GetValueOrDefault(Stat.OrbOfStormsMaximumNumberOfHits);
        return hits > 0 && interval > 0 ? hits * interval / 1000d : interval > 0 ? interval / 1000d : 0;
    }

    /// <summary>A monster that fights one of the player's allies casts its orb there. False when the attack is no orb.</summary>
    static bool ReleaseStormOrbAtAlly(Player player, uint id, SpawnedMonster monster, SpawnedMonster target,
        MonsterAttack attack, (int X, int Y) at, double now)
    {
        if (!MonsterStormOrb(attack.Effect)) return false;
        EncounterProjectiles(player).ReleaseHostileStormOrb(id, monster, attack, at);
        // An order against an ally repeats the attack last chosen, and a new orb would take this one away.
        // Cooldown was consumed at swing start in GolemIncomingPresentation / CompanionIncomingPresentation.
        if (monster.Kit.Count > 0)
        {
            var usable = MonsterFlight.IsMeleeReachable(target) ? AllyAttackExecutable : AllyNonMeleeAttackExecutable;
            if (MonsterAbilitySelection.Select(
                new(player, id, monster, AllyOrderReadyAt(player, now), Dist(monster.Walk.Position(now), at),
                    Usable: usable, CachedAreaLists: true)) is { } next)
            {
                if (monster.Attack?.SkillId != next.SkillId) monster.ClientChase = null;
                monster.Attack = next;
            }
        }
        return true;
    }

    static bool OrbOfStormsEffect(string? effect) => effect is "OrbOfStorms" or "OrbOfStormsAltX";

    public sealed partial class ProjectileSession
    {
        const string StormOrbArt = "Metadata/Effects/Spells/storm_cloud/rig.ao";
        const string StormOrbArea = "Metadata/Effects/Spells/storm_cloud/aoe_marker.ao";
        const string StormOrbTeleport = "Metadata/Effects/Spells/storm_cloud/storm_teleport_marker.ao";
        const int StormOrbBeamRow = 29;

        sealed class StormOrb(uint caster, uint id, uint areaId, (int X, int Y) at, int radius, int splitRadius,
            int splits, int chains, int chainRadius, int remaining, long channelInterval, bool squalls, Func<bool> current,
            Action<(int X, int Y), int, uint[], Action<uint>> hit, Func<uint, bool>? hitHydrosphere)
        {
            public readonly uint Caster = caster, Id = id, AreaId = areaId;
            public (int X, int Y) At = at;
            public readonly int Radius = radius, SplitRadius = splitRadius, Splits = splits, Chains = chains, ChainRadius = chainRadius;
            public readonly long ChannelInterval = channelInterval;
            public int Remaining = remaining;
            public readonly bool Squalls = squalls;
            public readonly Func<bool> Current = current;
            public readonly Action<(int X, int Y), int, uint[], Action<uint>> Hit = hit;
            public readonly Func<uint, bool>? HitHydrosphere = hitHydrosphere;
            public bool SuppressCasterVisual { get; init; }
        }

        readonly Dictionary<uint, StormOrb> stormOrbs = [];
        // Oldest first: a caster over its limit loses the first of its own.
        readonly List<HostileStormOrb> hostileStormOrbs = [];
        GameArea? stormOrbArea;
        // Gameplay can finish before the output queue admits the removal. Keep ownership
        // until then so disconnect and transfer can still retire the original area's copies.
        sealed class SuppressedOrbObject(uint id, GameArea area, (int X, int Y) at, string art, float scale)
        {
            public readonly uint Id = id;
            public readonly GameArea Area = area;
            public (int X, int Y) At = at;
            public readonly string Art = art;
            public readonly float Scale = scale;
            public readonly Dictionary<Player, (Task Task, long CreateStamp)> ViewerOps = [];
            public readonly Dictionary<Player, (Task Task, long Stamp)> PendingDestroys = [];
            public readonly HashSet<Player> CreatedViewers = [];
            public long NextCreateStamp;
            public bool Removed;

            public byte[] BuildCreate() => InstanceEntities.CreateObject(Id,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(At.X, At.Y, Art) { Scale = Scale }.Blob());
        }

        readonly HashSet<uint> stormOrbObjects = [];
        readonly Dictionary<uint, SuppressedOrbObject> suppressedStormOrbObjects = [];

        sealed class HostileStormOrb(uint caster, uint id, uint areaId, (int X, int Y) at, double radius, MonsterAttack hit,
            int chargeCount, double chargedDamageScale, bool diesWithCaster)
        {
            public readonly uint Caster = caster, Id = id, AreaId = areaId;
            public readonly (int X, int Y) At = at;
            public readonly double Radius = radius;
            public readonly MonsterAttack Hit = hit;
            public readonly int ChargeCount = chargeCount;
            public readonly double ChargedDamageScale = chargedDamageScale;
            public readonly bool DiesWithCaster = diesWithCaster;
            public int Charges;
            public bool Charged => ChargeCount > 0 && Charges >= ChargeCount;
            public MonsterAttack EffectiveHit => Charged && ChargedDamageScale != 1
                ? Hit with { Damage = Hit.Damage.Scale(ChargedDamageScale) } : Hit;
        }

        // The orb table and projectile schedule are owned by the area's mutation gate.
        internal bool HasStormOrb(uint caster) => stormOrbs.ContainsKey(caster);
        internal bool HasHostileStormOrb(uint caster) => hostileStormOrbs.Exists(o => o.Caster == caster);

        /// <summary>A lightning skill used by the casting monster while inside its own storm cloud's range charges the
        /// cloud (up to the skill's charge count); a charged cloud deals its final charged damage.</summary>
        internal void HostileStormOrbOnLightningUse(uint caster, SpawnedMonster monster, int effect)
        {
            if (hostileStormOrbs.Count == 0 || effect == 5385 || MonsterStormOrb(effect)
                || !SkillsFor(Player).HasType(effect, "Lightning")) return;
            var at = monster.Walk.Position(ProjectileWorldTime(Player));
            foreach (var orb in hostileStormOrbs)
                if (orb.Caster == caster && orb.ChargeCount > 0 && orb.Charges < orb.ChargeCount
                    && Dist(at, orb.At) <= orb.Radius)
                    orb.Charges++;
        }

        internal void ReleaseHostileStormOrb(uint caster, SpawnedMonster monster, MonsterAttack attack, (int X, int Y) at)
        {
            if (attack.Effect is not int skill) return;
            var stats = GolemData.Skill(SkillsFor(Player), skill, monster.Level).Stats;
            int Own(uint key) => stats.GetValueOrDefault(key);
            int duration = Own(Stat.BaseSkillEffectDuration);
            int interval = Own(Stat.OrbOfStormsBaseBoltFrequencyMs);
            bool mercenary = skill == MercenaryOrbOfStorms;
            int remaining = mercenary ? Own(Stat.OrbOfStormsMaximumNumberOfHits) : int.MaxValue;
            if (remaining <= 0) return;
            if (!Active || (!mercenary && duration <= 0) || interval <= 0 || attack.Damage.IsZero) return;
            System.Diagnostics.Debug.Assert(!mercenary || Own(Stat.ProjectileNumberToSplit) > 0);
            double areaScale = monster.Effects.AreaScaleFactor > 0 ? monster.Effects.AreaScaleFactor : 1;
            double radius = SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), Own, spell: true) * areaScale;
            double splitRadius = SkillArea.Radius(Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Own, spell: true) * areaScale;
            int splits = Math.Max(0, Own(Stat.ProjectileNumberToSplit));
            if (radius <= 0) return;

            // Corpse removal clears the binding. The cloud still belongs to the area where it was cast.
            var castArea = Player.Area;
            bool CloudPresent(Player p, HostileStormOrb o) =>
                MonsterPresent(p, caster, monster) ||
                (!o.DiesWithCaster && monster.Dead && ReferenceEquals(p.Area, castArea)
                    && CurrentGameWork && !p.Closed && !p.LeavingArea && !p.RageRetired && p.PendingTransfer is null);

            var standing = hostileStormOrbs.Where(o => o.Caster == caster).ToArray();
            foreach (var oldest in standing.Take(Math.Max(0, standing.Length + 1 - StormOrbLimit(stats)))) Remove(oldest.Id);
            uint orb = Player.TakeObjectId();
            uint area = Player.TakeObjectId();
            int chargedPct = Own(Stat.StormCloudChargedDamagePlusPctFinal);
            int chargeCount = chargedPct > 0 ? Math.Max(1, Own(Stat.StormCloudChargeCount)) : 0;
            double chargedScale = Math.Max(0, 1 + chargedPct / 100d);
            bool diesWithCaster = Own(Stat.StormCloudDestroyWhenCasterDies) != 0;
            var entry = new HostileStormOrb(caster, orb, area, at, radius,
                attack with { AreaRadius = 0 }, chargeCount, chargedScale, diesWithCaster);
            hostileStormOrbs.Add(entry);
            ShowStormOrbObjects(orb, area, at, radius);
            long expires = duration > 0 ? Runtime.Now + ProjectileRuntime.Time(duration / 1000d) : long.MaxValue;
            SchedulePulse();
            if (duration > 0) Runtime.Schedule(expires, () => Remove(orb));

            bool Standing() => hostileStormOrbs.Exists(o => o.Id == orb);

            void Remove(uint expected)
            {
                int index = hostileStormOrbs.FindIndex(o => o.Id == expected);
                if (index < 0) return;
                var removed = hostileStormOrbs[index];
                hostileStormOrbs.RemoveAt(index);
                RemoveStormOrbObject(removed.AreaId);
                RemoveStormOrbObject(removed.Id);
            }

            void SchedulePulse()
            {
                double speed = 1 + ((double)monster.Effects[Stat.BaseCastSpeedPlusPct]
                    + monster.Effects[Stat.CastSpeedPlusPct]) / 100;
                long start = mercenary ? Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player))) : Runtime.Now;
                long next = start + ProjectileRuntime.Time(Math.Max(TickSeconds, interval / (1000d * Math.Max(.1, speed))));
                if (next < expires) Runtime.Schedule(next, Pulse);
            }

            void Pulse()
            {
                if (!Standing()) return;
                if (!Active || remaining == 0 || !CloudPresent(Player, entry) || !monster.Hostile) { Remove(orb); return; }
                SchedulePulse();
                double now = Math.Max(AreaTime(Player), Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond);
                var hit = entry.EffectiveHit;
                List<HostileStormOrbTarget> targets = [];
                foreach (var owner in AreaPlayers(Player))
                {
                    if (!CanStrike(owner)) continue;
                    if (owner.PlayerLife > 0) targets.Add(new(owner, owner.Id, owner.Walk.Position(now), null));
                    foreach (var ally in StormOrbAllies(owner, now).DistinctBy(ally => ally.Id))
                        targets.Add(new(owner, ally.Id, ally.Body.Walk.Position(now), ally));
                }
                var primary = targets.Where(target => Dist(at, target.At) <= radius && MeleeArcSight(Player, at, target.At))
                    .OrderBy(target => Dist(at, target.At)).ThenBy(target => target.Id).FirstOrDefault();
                if (primary is null) return;
                if (mercenary && --remaining == 0)
                    Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(TickSeconds), () => Remove(orb));
                var branches = targets.Where(target => target.Id != primary.Id && Dist(primary.At, target.At) <= splitRadius
                    && MeleeArcSight(Player, primary.At, target.At))
                    .OrderBy(target => Dist(primary.At, target.At)).ThenBy(target => target.Id).Take(splits);
                ushort sequence = Player.NextActionSequence();
                ShowStormOrbBeam(at, orb, primary.At, primary.Id);
                Strike(primary, at);
                foreach (var branch in branches)
                {
                    ShowStormOrbBeam(primary.At, primary.Id, branch.At, branch.Id);
                    Strike(branch, primary.At);
                }
                Enqueue(() => PublishMinionOutcomes(Player));

                void Strike(HostileStormOrbTarget target, (int X, int Y) from)
                {
                    if (!ReferenceEquals(target.Owner, Player))
                    {
                        // A pulse runs under the casting connection's mutation gate. Resolve a peer hit
                        // only after leaving that gate and entering the peer's own send and mutation path.
                        Enqueue(() => target.Owner.Frames.Run(() => StrikePeer(target, from, sequence, hit)));
                        return;
                    }
                    if (target.Ally is { } ally)
                        ally.Hit(caster, monster, hit, now);
                    else if (CommitMonsterHitLocked(Player, caster, monster, hit, now, target.At, from,
                            checkRange: false, sequence: sequence) is { } outcome)
                    {
                        World(caster, outcome.HitPacket, "hostile Orb of Storms hit");
                        Enqueue(() => PresentMonsterHit(Player, caster, outcome));
                    }
                }
            }

            bool CanStrike(Player owner) => !owner.Closed && !owner.LeavingArea && !owner.Paused
                && ReferenceEquals(owner.Area, Player.Area) && (mercenary || ReferenceEquals(owner.Instance, Player.Instance))
                && (!mercenary || monster.CanFight(owner)) && !InGracePeriod(owner);

            async Task StrikePeer(HostileStormOrbTarget target, (int X, int Y) from, ushort sequence, MonsterAttack hit)
            {
                var owner = target.Owner;
                MonsterHitOutcome? outcome = null;
                bool minionHit = false;
                await SendWorldRecord(owner, caster, [], "hostile Orb of Storms hit", atGate: () =>
                {
                    using var mutation = ProjectileMutation(owner, advance: false);
                    if (!Active || !Standing()
                        || !CloudPresent(owner, entry) || !monster.Hostile || !CanStrike(owner)) return null;
                    double now = Math.Max(AreaTime(owner), ProjectileWorldTime(owner));
                    if (target.Ally is { } struck)
                    {
                        if (StormOrbAllies(owner, now).FirstOrDefault(ally => ally.Id == struck.Id) is { } ally)
                            minionHit = ally.Hit(caster, monster, hit, now);
                        return null;
                    }
                    if (owner.PlayerLife == 0) return null;
                    outcome = CommitMonsterHitLocked(owner, caster, monster, hit, now, target.At, from,
                        checkRange: false, sequence: sequence);
                    return outcome?.HitPacket;
                });
                if (outcome is not null) await PresentMonsterHit(owner, caster, outcome);
                if (minionHit) await PublishMinionOutcomes(owner);
            }
        }

        sealed record HostileStormOrbTarget(Player Owner, uint Id, (int X, int Y) At, StormOrbAlly? Ally);

        sealed record StormOrbAlly(uint Id, SpawnedMonster Body, Func<uint, SpawnedMonster, MonsterAttack, double, bool> Hit);

        // Whom a monster's area hit finds beside this player.
        static List<StormOrbAlly> StormOrbAllies(Player owner, double now)
        {
            List<StormOrbAlly> allies = [];
            foreach (var fighter in owner.Golems.All.Values.Concat(owner.Reservations.Fighters.Values).Concat(owner.Summons.Fighters.Values))
                if (!fighter.Monster.Dead && fighter.Monster.Life > 0)
                    allies.Add(new(fighter.Id, fighter.Monster, (caster, monster, hit, at) =>
                        GolemTakeHitLocked(owner, fighter, caster, monster, hit, at)));
            if (owner.Companion is { } companion && CompanionAliveInArea(owner, companion))
                allies.Add(new(companion.EntityId, companion.Monster, (caster, monster, hit, at) =>
                    CompanionTakeEnemyHitLocked(owner, companion, caster, monster, hit, at)));
            if (DarkEffigies.TryGetValue(owner, out var effigy) && DarkEffigyCurrent(effigy, now))
                allies.Add(new(effigy.Id, effigy.Body, (caster, monster, hit, at) =>
                    DarkEffigyEnemyHitLocked(effigy, caster, monster, hit, at)));
            foreach (var entry in ObservedAllies(owner))
                if (entry.TryGetTarget(out var ally) && ally.Owner == owner && ally.Current(owner))
                    allies.Add(new(ally.Id, ally.Body, (caster, _, _, at) =>
                    {
                        ally.Hit(caster, at);
                        return false;
                    }));
            return allies;
        }

        public void ReleaseStormOrb(uint caster, int effect, ushort skill, IReadOnlyDictionary<uint, int> own,
            (int X, int Y) at, Func<bool> current, Action<(int X, int Y), int, uint[], Action<uint>> hit,
            SpawnedMonster? companion = null) =>
            ReleaseStormOrb(caster, effect, skill, own, at, current, hit, companion, hitHydrosphere: null);

        public void ReleaseStormOrb(uint caster, int effect, ushort skill, IReadOnlyDictionary<uint, int> own,
            (int X, int Y) at, Func<bool> current, Action<(int X, int Y), int, uint[], Action<uint>> hit,
            SpawnedMonster? companion, Func<uint, bool>? hitHydrosphere) =>
            ReleaseStormOrb(caster, effect, skill, own, at, current, hit, companion, hitHydrosphere,
                suppressCasterVisual: false);

        internal void ReleaseStormOrb(uint caster, int effect, ushort skill, IReadOnlyDictionary<uint, int> own,
            (int X, int Y) at, Func<bool> current, Action<(int X, int Y), int, uint[], Action<uint>> hit,
            SpawnedMonster? companion, Func<uint, bool>? hitHydrosphere, bool suppressCasterVisual)
        {
            int Own(uint key) => own.GetValueOrDefault(key);
            int budget = Own(Stat.OrbOfStormsMaximumNumberOfHits);
            if (budget <= 0) return;
            if (stormOrbs.TryGetValue(caster, out var previous)) RemoveStormOrb(previous);
            bool squalls = SkillsFor(Player).EffectId(effect) == "OrbOfStormsAltX";
            var stats = companion?.Effects.Stats ?? PlayerStatValues(Player);
            var areaStats = companion is null ? null : NonPlayerSkillAreaStats(Player, own, effect, stats);
            int radius = areaStats is null ? SkillRadius(Player, own, spell: true, effect)
                : SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), areaStats.GetValueOrDefault, spell: true);
            int splitRadius = areaStats is null ? SkillRadius(Player, Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), own, spell: true, effect, stats)
                : SkillArea.Radius(Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), areaStats.GetValueOrDefault, spell: true);
            int splits = Math.Max(0, Own(Stat.ProjectileNumberToSplit));
            var (chains, chainRadius) = SpellChains(own, stats, splitRadius);
            int channelMs = Own(Stat.OrbOfStormsBaseChannellingBoltFrequencyMs);
            double rate = 1 + (Own(Stat.OrbOfStormStrikeRateWhileChannellingPlusPct)
                + (double)stats.GetValueOrDefault(Stat.OrbOfStormStrikeRateWhileChannellingPlusPct)) / 100;
            long channelInterval = channelMs <= 0 ? 0
                : ProjectileRuntime.Time(Math.Max(TickSeconds, channelMs / (1000 * Math.Max(.01, rate))));
            uint id = Player.TakeObjectId();
            uint areaId = Player.TakeObjectId();
            var orb = new StormOrb(caster, id, areaId, at, radius, splitRadius, splits, chains, chainRadius, budget, channelInterval,
                squalls, current, hit, hitHydrosphere)
            {
                SuppressCasterVisual = suppressCasterVisual,
            };
            stormOrbs[caster] = orb;
            ShowStormOrbObjects(id, areaId, at, radius, suppressCasterVisual);

            bool Alive() => Active && Player.PlayerLife > 0 && current()
                && stormOrbs.GetValueOrDefault(caster) == orb;
            void Pulse()
            {
                if (!Alive()) { RemoveStormOrb(orb); return; }
                if (!squalls) StrikeStormOrb(orb);
                if (!Alive()) return;
                SchedulePulse();
            }
            void SchedulePulse()
            {
                if (squalls)
                {
                    Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(1), Pulse);
                    return;
                }
                var timing = SpellTimingFor(Player, effect, skill);
                double speed = timing is { BaseMilliseconds: > 0, DurationSeconds: > 0 } value
                    ? value.DurationSeconds.Value * 1000 / value.BaseMilliseconds : 1;
                if (companion is not null)
                    speed = 1 / Math.Max(.1, 1 + ((double)companion.Effects[Stat.BaseCastSpeedPlusPct]
                        + companion.Effects[Stat.CastSpeedPlusPct]
                        + Own(Stat.BaseCastSpeedPlusPct) + Own(Stat.CastSpeedPlusPct)) / 100);
                int interval = Own(Stat.OrbOfStormsBaseBoltFrequencyMs);
                long delay = ProjectileRuntime.Time(Math.Max(TickSeconds, interval * speed / 1000d));
                Runtime.Schedule(Runtime.Now + delay, Pulse);
            }

            if (squalls) StrikeStormOrb(orb);
            if (Alive()) SchedulePulse();
        }

        void ShowStormOrbObjects(uint id, uint area, (int X, int Y) at, double radius,
            bool suppressCasterVisual = false)
        {
            var castArea = Player.Area;
            stormOrbArea = castArea;
            float areaScale = Art.ArtRadius(StormOrbArea) is int nativeRadius and > 0
                ? (float)(radius * (250d / 23) / nativeRadius) : 1;
            if (!suppressCasterVisual)
            {
                Show(id, StormOrbArt, 1);
                Show(area, StormOrbArea, areaScale);
                return;
            }
            // Self-cast Orb of Storms creates its own native StormCloud orb/ring on the caster's client.
            // Track the server-side effect objects separately and send them only to other live or late-joining
            // peers in the same area so the caster never sees duplicate or dangling objects.
            var orbEntry = new SuppressedOrbObject(id, castArea, at, StormOrbArt, 1);
            var areaEntry = new SuppressedOrbObject(area, castArea, at, StormOrbArea, areaScale);
            lock (stormOrbObjects)
            {
                suppressedStormOrbObjects[id] = orbEntry;
                suppressedStormOrbObjects[area] = areaEntry;
            }
            foreach (var peer in Player.Frames.Players())
            {
                if (ReferenceEquals(peer, Player) || peer.Closed || peer.LeavingArea
                    || !ReferenceEquals(peer.Area, castArea))
                    continue;
                QueueSuppressedCreate(orbEntry, peer);
                QueueSuppressedCreate(areaEntry, peer);
            }

            void Show(uint objectId, string art, float scale)
            {
                TrackStormOrbObject(objectId);
                Create(objectId, () => InstanceEntities.CreateObject(objectId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, art) { Scale = scale }.Blob()), wake: true);
            }
        }

        static bool IsSuppressedViewerGone(Player viewer, GameArea area) =>
            viewer.Closed || !ReferenceEquals(viewer.Area, area);

        static bool IsSuppressedViewerDeparted(Player viewer, GameArea area) =>
            viewer.Closed || viewer.LeavingArea || !ReferenceEquals(viewer.Area, area);

        static bool IsSuppressedViewerDisconnected(Player viewer) =>
            viewer.Closed
            || viewer.LeavingArea
            || viewer.Connection.WorldOutput.Closed
            || viewer.Connection.Ended.Task.IsCompleted;

        static void PruneInactiveSuppressedViewersLocked(SuppressedOrbObject entry)
        {
            // Only prune viewers that are closed or already in another area; LeavingArea teardown
            // is owned by PruneSuppressedStormOrbViewer so a cancelled transfer gets a tracked destroy.
            if (entry.ViewerOps.Count > 0)
            {
                List<Player>? gone = null;
                foreach (var viewer in entry.ViewerOps.Keys)
                {
                    if (IsSuppressedViewerGone(viewer, entry.Area))
                        (gone ??= []).Add(viewer);
                }
                if (gone is not null)
                {
                    foreach (var viewer in gone)
                    {
                        entry.ViewerOps.Remove(viewer);
                        entry.CreatedViewers.Remove(viewer);
                    }
                }
            }
            if (entry.PendingDestroys.Count > 0)
            {
                List<Player>? done = null;
                foreach (var (viewer, pending) in entry.PendingDestroys)
                {
                    if (pending.Task.IsCompleted)
                        (done ??= []).Add(viewer);
                }
                if (done is not null)
                {
                    foreach (var viewer in done)
                        entry.PendingDestroys.Remove(viewer);
                }
            }
        }

        internal void PruneSuppressedStormOrbViewer(Player viewer)
        {
            lock (stormOrbObjects)
            {
                if (suppressedStormOrbObjects.Count == 0) return;
                foreach (var entry in suppressedStormOrbObjects.Values)
                {
                    entry.ViewerOps.Remove(viewer, out var priorEntry);
                    bool hadCreate = entry.CreatedViewers.Remove(viewer);
                    if (!hadCreate || entry.Removed || viewer.Closed
                        || !ReferenceEquals(viewer.Area, entry.Area))
                        continue;
                    var prior = priorEntry.Task
                        ?? (entry.PendingDestroys.TryGetValue(viewer, out var pd)
                            ? pd.Task
                            : Task.CompletedTask);
                    long destroyStamp = ++entry.NextCreateStamp;
                    entry.PendingDestroys[viewer] = (Task.CompletedTask, destroyStamp);
                    var destroyTask = RunSuppressedViewerOp(prior, viewer, async () =>
                    {
                        try
                        {
                            if (viewer.Closed || !ReferenceEquals(viewer.Area, entry.Area)) return;
                            await SendWorldDestroy(viewer, entry.Id,
                                still: () => !viewer.Closed
                                    && ReferenceEquals(viewer.Area, entry.Area));
                        }
                        finally
                        {
                            lock (stormOrbObjects)
                            {
                                if (entry.PendingDestroys.TryGetValue(viewer, out var cur)
                                    && cur.Stamp == destroyStamp)
                                    entry.PendingDestroys.Remove(viewer);
                            }
                        }
                    });
                    if (entry.PendingDestroys.TryGetValue(viewer, out var latest)
                        && latest.Stamp == destroyStamp)
                        entry.PendingDestroys[viewer] = (destroyTask, destroyStamp);
                }
            }
        }

        internal void ReplaySuppressedStormOrbsTo(Player peer)
        {
            if (ReferenceEquals(peer, Player) || peer.Closed || peer.LeavingArea) return;
            List<SuppressedOrbObject>? missing = null;
            lock (stormOrbObjects)
            {
                if (suppressedStormOrbObjects.Count == 0) return;
                foreach (var entry in suppressedStormOrbObjects.Values)
                {
                    PruneInactiveSuppressedViewersLocked(entry);
                    if (!entry.Removed
                        && ReferenceEquals(entry.Area, peer.Area)
                        && !entry.ViewerOps.ContainsKey(peer))
                    {
                        (missing ??= []).Add(entry);
                    }
                }
            }
            if (missing is null) return;
            foreach (var entry in missing)
                QueueSuppressedCreate(entry, peer);
        }

        void QueueSuppressedCreate(SuppressedOrbObject entry, Player viewer)
        {
            lock (stormOrbObjects)
            {
                PruneInactiveSuppressedViewersLocked(entry);
                if (entry.Removed || entry.ViewerOps.ContainsKey(viewer)) return;
                var prior = entry.PendingDestroys.TryGetValue(viewer, out var pendingDestroy)
                    ? pendingDestroy.Task
                    : Task.CompletedTask;
                long createStamp = ++entry.NextCreateStamp;
                entry.ViewerOps[viewer] = (prior, createStamp);
                var opTask = RunSuppressedViewerOp(prior, viewer, async () =>
                {
                    bool admitted = false;
                    try
                    {
                        if (IsSuppressedViewerDeparted(viewer, entry.Area)) return;
                        admitted = await SendWorldCreate(viewer, entry.Id, () =>
                        {
                            lock (stormOrbObjects)
                            {
                                if (entry.Removed
                                    || IsSuppressedViewerDeparted(viewer, entry.Area)
                                    || !entry.ViewerOps.TryGetValue(viewer, out var cur)
                                    || cur.CreateStamp != createStamp)
                                    return null;
                                entry.CreatedViewers.Add(viewer);
                                return entry.BuildCreate();
                            }
                        }, wake: true, awaitBirth: false);
                    }
                    finally
                    {
                        if (!admitted)
                        {
                            lock (stormOrbObjects)
                            {
                                if (!entry.ViewerOps.TryGetValue(viewer, out var cur))
                                {
                                    entry.CreatedViewers.Remove(viewer);
                                }
                                else if (cur.CreateStamp == createStamp)
                                {
                                    entry.CreatedViewers.Remove(viewer);
                                    entry.ViewerOps.Remove(viewer);
                                }
                            }
                        }
                    }
                });
                if (entry.ViewerOps.TryGetValue(viewer, out var latest)
                    && latest.CreateStamp == createStamp)
                    entry.ViewerOps[viewer] = (opTask, createStamp);
            }
        }

        void TeleportSuppressedObject(uint objectId, (int X, int Y) next)
        {
            SuppressedOrbObject? entry;
            Player[]? viewers = null;
            lock (stormOrbObjects)
            {
                if (!suppressedStormOrbObjects.TryGetValue(objectId, out entry) || entry.Removed)
                    return;
                entry.At = next;
                PruneInactiveSuppressedViewersLocked(entry);
                if (entry.ViewerOps.Count == 0) return;
                viewers = [.. entry.ViewerOps.Keys];
            }
            foreach (var viewer in viewers)
            {
                lock (stormOrbObjects)
                {
                    if (entry.Removed || !entry.ViewerOps.TryGetValue(viewer, out var priorEntry))
                        continue;
                    long createStamp = priorEntry.CreateStamp;
                    var opTask = RunSuppressedViewerOp(priorEntry.Task, viewer, async () =>
                    {
                        lock (stormOrbObjects)
                            if (entry.Removed || !entry.CreatedViewers.Contains(viewer)) return;
                        if (IsSuppressedViewerDeparted(viewer, entry.Area)) return;
                        await SendWorldRecords(viewer, entry.Id, () =>
                        {
                            lock (stormOrbObjects)
                                if (entry.Removed || !entry.CreatedViewers.Contains(viewer))
                                    return null;
                            if (IsSuppressedViewerDeparted(viewer, entry.Area)) return null;
                            return [InstanceProtocol.Teleport(
                                entry.Id, next.X, next.Y, worldZ: InstanceProtocol.FollowTerrainZ)];
                        });
                    });
                    if (entry.ViewerOps.TryGetValue(viewer, out var latest)
                        && latest.CreateStamp == createStamp)
                        entry.ViewerOps[viewer] = (opTask, createStamp);
                }
            }
        }

        void DestroySuppressedObject(SuppressedOrbObject entry)
        {
            KeyValuePair<Player, (Task Task, long CreateStamp)>[] snapshot;
            lock (stormOrbObjects)
            {
                entry.Removed = true;
                if (entry.ViewerOps.Count == 0) return;
                snapshot = [.. entry.ViewerOps];
                entry.ViewerOps.Clear();
            }
            foreach (var (viewer, priorEntry) in snapshot)
            {
                _ = RunSuppressedViewerOp(priorEntry.Task, viewer, async () =>
                {
                    lock (stormOrbObjects)
                        if (!entry.CreatedViewers.Remove(viewer)) return;
                    if (IsSuppressedViewerGone(viewer, entry.Area)) return;
                    await SendWorldDestroy(viewer, entry.Id,
                        still: () => !IsSuppressedViewerGone(viewer, entry.Area));
                });
            }
        }

        static Task RunSuppressedViewerOp(Task prior, Player viewer, Func<Task> op) =>
            viewer.Frames.Run(async () =>
            {
                try { await prior; }
                catch { /* Prior per-viewer op already isolated its failure; continue lifecycle cleanup. */ }
                var previousView = Program.ViewOf.Value;
                var previousGuard = Program.ProjectileOutputGuard.Value;
                Program.ViewOf.Value = viewer;
                Program.ProjectileOutputGuard.Value = null;
                try { await op(); }
                catch (Exception ex) when (ex is IOException or SocketException
                    or ObjectDisposedException
                    || (ex is OperationCanceledException or InvalidOperationException
                        && IsSuppressedViewerDisconnected(viewer)))
                { }
                finally
                {
                    Program.ProjectileOutputGuard.Value = previousGuard;
                    Program.ViewOf.Value = previousView;
                }
            });

        void StrikeStormOrb(StormOrb orb)
        {
            if (stormOrbs.GetValueOrDefault(orb.Caster) != orb) return;
            if (Player.PlayerLife == 0 || !orb.Current()) { RemoveStormOrb(orb); return; }
            double now = ProjectileWorldTime(Player);
            IEnumerable<(uint Id, (int X, int Y) At)> Targets((int X, int Y) at, int radius, (int X, int Y)? sight = null) =>
                Player.Area.MonstersNear(at, radius)
                    .Where(entry => entry.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false,
                        Asleep: false, OwnerId: null, WorldHidden: false } && !MonsterAsleep(Player, entry.Key))
                    .Select(entry => (Id: entry.Key, At: entry.Value.Walk.Position(now)))
                    .Where(target => Dist(at, target.At) <= radius && MeleeArcSight(Player, sight ?? at, target.At))
                    .OrderBy(target => Dist(at, target.At)).ThenBy(target => target.Id);

            var primarySight = orb.Caster == Player.Id ? Player.Walk.Position(now) : orb.At;
            var primary = Targets(orb.At, orb.Radius, primarySight).FirstOrDefault();
            bool waterSphere = false;
            if (orb.HitHydrosphere is { } hitHydrosphere && ReadyHydrosphere() is { } sphere
                && Dist(orb.At, sphere.At) <= orb.Radius && MeleeArcSight(Player, primarySight, sphere.At)
                && (primary.Id == 0 || Dist(orb.At, sphere.At) < Dist(orb.At, primary.At))
                && hitHydrosphere(sphere.Id))
            {
                primary = (sphere.Id, sphere.At);
                waterSphere = true;
            }
            if (primary.Id == 0) return;
            var split = Targets(primary.At, orb.SplitRadius).Where(t => t.Id != primary.Id).Take(orb.Splits).ToArray();
            if (ServerTrace.Projectiles)
                Console.WriteLine($"[storm-orb] actor={orb.Id:x} caster={orb.Caster:x} strike={orb.Remaining} "
                    + $"centre={orb.At.X},{orb.At.Y} primary={primary.Id:x} splits={split.Length} at={now:F3}");
            ShowStormOrbBeam(orb.At, orb.SuppressCasterVisual ? 0u : orb.Id, primary.At, primary.Id);
            foreach (var secondary in split)
                ShowStormOrbBeam(primary.At, primary.Id, secondary.At, secondary.Id);
            int reach = orb.Radius + orb.SplitRadius;
            uint[] pulseTargets;
            if (orb.Chains > 0 && orb.ChainRadius > 0)
            {
                List<uint> chainedTargets = [primary.Id, .. split.Select(t => t.Id)];
                var seen = new HashSet<uint>(chainedTargets);
                if (split.Length == 0) ChainFrom(primary);
                else foreach (var secondary in split) ChainFrom(secondary);
                pulseTargets = [.. chainedTargets];

                void ChainFrom((uint Id, (int X, int Y) At) origin)
                {
                    for (int hop = 0; hop < orb.Chains; hop++)
                    {
                        var next = Targets(origin.At, orb.ChainRadius).FirstOrDefault(t => !seen.Contains(t.Id));
                        if (next.Id == 0) return;
                        seen.Add(next.Id);
                        chainedTargets.Add(next.Id);
                        reach = Math.Max(reach, (int)Math.Ceiling(Dist(orb.At, next.At)));
                        ShowStormOrbBeam(origin.At, origin.Id, next.At, next.Id);
                        origin = next;
                    }
                }
            }
            else pulseTargets = [primary.Id, .. split.Select(t => t.Id)];
            var struck = new List<uint>();
            if (waterSphere) pulseTargets = pulseTargets.Where(id => id != primary.Id).ToArray();
            if (pulseTargets.Length != 0) orb.Hit(orb.At, reach, pulseTargets, struck.Add);
            if (--orb.Remaining == 0) { RemoveStormOrb(orb); return; }
            if (orb.Squalls && struck.Count != 0 && stormOrbs.GetValueOrDefault(orb.Caster) == orb
                && Player.Area.Monsters.GetValueOrDefault(struck[AreaRng(Player).Next(struck.Count)]) is { } target)
            {
                var next = target.Walk.Position(now);
                if (next == orb.At) return;
                orb.At = next;
                if (orb.SuppressCasterVisual)
                {
                    TeleportSuppressedObject(orb.Id, next);
                    TeleportSuppressedObject(orb.AreaId, next);
                }
                else
                {
                    World(orb.Id,
                        InstanceProtocol.Teleport(orb.Id, next.X, next.Y, worldZ: InstanceProtocol.FollowTerrainZ));
                    World(orb.AreaId,
                        InstanceProtocol.Teleport(orb.AreaId, next.X, next.Y, worldZ: InstanceProtocol.FollowTerrainZ));
                }
                Effect(next.X, next.Y, StormOrbTeleport, ProjectileRuntime.Time(.35));
            }
        }

        public void CompanionStormOrbOnLightningUse(uint caster, SpawnedMonster actor, int effect, double at)
        {
            if (!stormOrbs.TryGetValue(caster, out var orb) || effect == 5385
                || !SkillsFor(Player).HasType(effect, "Lightning") || Dist(actor.Walk.Position(at), orb.At) > orb.Radius) return;
            StrikeStormOrb(orb);
        }

        internal void StormOrbOnLightningUse(int effect, double at)
        {
            if (!stormOrbs.TryGetValue(Player.Id, out var orb) || OrbOfStormsEffect(SkillsFor(Player).EffectId(effect))
                || !SkillsFor(Player).HasType(effect, "Lightning")) return;
            if (Player.PaidChannel is { } channel && channel.Effect == effect && PaidChannelCurrent(Player, channel))
            {
                if (orb.ChannelInterval > 0)
                    ScheduleChannel(Math.Max(Runtime.Now, ProjectileRuntime.Time(at)) + orb.ChannelInterval);
                return;

                void ScheduleChannel(long due) => ScheduleContact(due,
                    () => stormOrbs.GetValueOrDefault(Player.Id) == orb && Player.PaidChannel is { } latest
                        && latest.Action == channel.Action && latest.Generation == channel.Generation
                        && ChannelCurrent(Player, latest.Skill, latest.Action, latest.Generation),
                    () =>
                    {
                        // Each successful channel tick replaces its receipt. The action and generation outlive it.
                        if (Player.PaidChannel is { } latest && PaidChannelCurrent(Player, latest)) StrikeIfNear();
                        ScheduleChannel(due + orb.ChannelInterval);
                    });
            }
            ScheduleContact(ProjectileRuntime.Time(at), () => stormOrbs.GetValueOrDefault(Player.Id) == orb, StrikeIfNear);

            void StrikeIfNear()
            {
                if (Dist(Player.Walk.Position(ProjectileWorldTime(Player)), orb.At) <= orb.Radius) StrikeStormOrb(orb);
            }
        }

        void ShowStormOrbBeam((int X, int Y) from, uint source, (int X, int Y) to, uint target)
        {
            uint id = Player.TakeObjectId();
            var beam = new BeamEffectObject(from.X, from.Y, source, to.X * BeamEffectObject.WorldPerCell,
                to.Y * BeamEffectObject.WorldPerCell, target, StormOrbBeamRow);
            TrackStormOrbObject(id);
            Create(id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), wake: true);
            Runtime.Schedule(Runtime.Now + ProjectileRuntime.Time(.3), () => RemoveStormOrbObject(id));
        }

        public void RemoveStormOrbForCaster(uint caster)
        {
            if (stormOrbs.TryGetValue(caster, out var orb)) RemoveStormOrb(orb);
        }

        void RemoveStormOrb(StormOrb orb)
        {
            if (stormOrbs.GetValueOrDefault(orb.Caster) != orb) return;
            stormOrbs.Remove(orb.Caster);
            RemoveStormOrbObject(orb.AreaId, suppressCasterFallback: orb.SuppressCasterVisual);
            RemoveStormOrbObject(orb.Id, suppressCasterFallback: orb.SuppressCasterVisual);
        }

        void TrackStormOrbObject(uint id)
        {
            lock (stormOrbObjects) stormOrbObjects.Add(id);
            Player.TrackProjectileObject(id);
        }

        void RemoveStormOrbObject(uint id, bool suppressCasterFallback = false)
        {
            SuppressedOrbObject? suppressed;
            lock (stormOrbObjects)
                suppressedStormOrbObjects.Remove(id, out suppressed);
            if (suppressed is not null)
            {
                DestroySuppressedObject(suppressed);
                return;
            }
            if (suppressCasterFallback) return;
            Enqueue(async () =>
            {
                if (stormOrbArea is not { } area) return;
                await SendWorldRecordsNow(id, () => [InstanceProtocol.RemoveObject(id)], null,
                    create: false, remove: true, wake: false);
                // A cancelled admission leaves the create in the area's replay.
                if (area.Objects.Has(id)) return;
                lock (stormOrbObjects)
                    if (!stormOrbObjects.Remove(id)) return;
                Player.UntrackProjectileObject(id);
            });
        }

        void ClearStormOrbs()
        {
            hostileStormOrbs.Clear();
            stormOrbs.Clear();
            uint[] objects;
            SuppressedOrbObject[] suppressed;
            var area = stormOrbArea;
            lock (stormOrbObjects)
            {
                objects = [.. stormOrbObjects];
                stormOrbObjects.Clear();
                suppressed = suppressedStormOrbObjects.Count == 0 ? [] : [.. suppressedStormOrbObjects.Values];
                suppressedStormOrbObjects.Clear();
                foreach (var entry in suppressed) entry.Removed = true;
            }
            foreach (var entry in suppressed)
                DestroySuppressedObject(entry);
            foreach (uint id in objects) RetireSkillEffectObject(id);
            if ((Player.LeavingArea || Player.Closed) && area is not null)
                RetirePlacedObjects(Player, area, objects.Where(area.Objects.Has).ToArray());
            stormOrbArea = null;
        }
    }
}
