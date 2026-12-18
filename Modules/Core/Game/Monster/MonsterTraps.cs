using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// A monster's traps, admitted by the skill type or its native trap flag: the same object, throw, landing,
/// arming and lifetime as the player's (PlacedSkills: PlacedObjectPath, PlacedFlightSeconds, PlacedDurationSeconds,
/// TrapTriggerRadius), on the monsters' team. Set off by the player or a minion of theirs within
/// its trigger radius, it plays its skill from where it lies (MonsterAttack.Trap), with its owner's stats, whatever its
/// owner does meanwhile: its storm, its projectiles or its area from where it lies, or, for a trap with none (Bear Trap),
/// a hit on whoever set it off. A trap whose own action draws the ground it leaves (Fire Trap's burning ground:
/// ActionClasses.GroundAt.Trap) stays, spent, for as long as that ground lasts.
/// </summary>
public static partial class Game
{
    /// <summary>Metadata/Monsters/Monster.ot: base_number_of_traps_allowed 3, every monster's.</summary>
    public const int MonsterTrapsAllowed = 3;
    // Hostile monster traps belong to the area's monsters rather than whichever player was targeted by the throw, so
    // they keep ticking and expiring across area exits and co-op joins instead of leaking in AreaObjectRecords.
    static readonly RuleTable<GameArea, MonsterPlacedObjects> SharedMonsterTraps = new();

    internal static void EndAreaMonsterTraps(Player player)
    {
        if (player.Area is not { } area) return;
        uint[] retired;
        lock (player.MonsterPlaced.Traps)
        {
            if (player.MonsterPlaced.Traps.Count == 0) return;
            retired = [.. player.MonsterPlaced.Traps.Keys];
            player.MonsterPlaced.Traps.Clear();
        }
        RetirePlacedObjects(player, area, retired);
    }

    internal static void RemoveSharedMonsterTrapsOnUnload()
    {
        foreach (var (area, placed) in SharedMonsterTraps)
        {
            void Remove(GameArea world)
            {
                ArenaHazards.RetireObjects(world, [.. placed.Traps.Keys]);
                placed.Traps.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }

    const int ExileDesecrateTrap = 3286;
    internal const int MercenaryDesecrate = 3255;
    const int FleshrendDesecrate = 3275;
    static readonly RuleTable<SpawnedMonster, Queue<uint>> DesecratedMonsterCorpses = new();

    // The trap's skill: its own stats with the trap flags cleared, as the player's proxy is (PlaceSkill), so the object
    // plays the skill rather than another throw.
    public static GrantedSkill? MonsterTrapSkill(Player player, uint owner, MonsterAttack a, int effect, byte level,
        IReadOnlyDictionary<uint, int> stats) =>
        MonsterTrapSkill(player, owner, a, effect, level, stats, source: null);

    public static GrantedSkill? MonsterTrapSkill(Player player, uint owner, MonsterAttack a, int effect, byte level,
        IReadOnlyDictionary<uint, int> stats, SpawnedMonster? source)
    {
        var payload = new Dictionary<uint, int>(stats);
        foreach (uint flag in new[] { Stat.IsTrap, Stat.IsRemoteMine, Stat.BaseSkillIsTrapped, Stat.BaseSkillIsMined })
            payload[flag] = 0;
        var catalog = SkillsFor(player);
        if (effect == MercenaryLightningSpireTrapEffect && source is not null)
        {
            var strikes = MonsterLightningSpirePattern(player, source, stats);
            payload[Stat.SkillBehaviourVariation] = strikes.Variation;
            payload[Stat.LightningTowerTrapNumberOfBeams] = strikes.Count;
            payload[Stat.LightningTowerTrapIntervalDurationMs] = strikes.IntervalMs;
            payload[Stat.SkillEffectDuration] = (int)Math.Round(strikes.Seconds * 1000);
            payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal] =
                (int)Math.Round((strikes.Radius / 12d - 1) * 100);
        }
        if (effect == MercenaryIceTrapEffect && source is not null) MonsterIceTrapRunes(source, payload);
        if (effect == MercenaryBladeTrap && source is not null)
        {
            var motion = MonsterBladeTrapMotion(source, stats);
            payload[Stat.WeaponTrapTotalRotationPct] = motion.Rotation;
            payload[Stat.WeaponTrapRotationSpeedPlusPct] = motion.Speed;
        }
        return catalog.FindByRow(0x4000, effect, catalog.MaxLevelAt(effect, level), [.. payload.Select(p => (p.Key, p.Value))]) is { } skill
            ? skill with { Parent = (owner, a.SkillId) } : null;
    }

    /// <summary>The throw at the action's contact: 1 + number_of_additional_traps_to_throw traps toward the aim, the oldest of
    /// the owner's beyond Monster.ot's three (plus number_of_additional_traps_allowed) taken away.</summary>
    static async Task ThrowMonsterTraps(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, MonsterAttack payload, (int X, int Y) aim,
        (GolemState.Golem Owner, GolemState.Ability Ability)? friendly = null)
    {
        if (a.Effect is not int effect) return;
        var area = player.Area;
        var placed = friendly is null
            ? SharedMonsterTraps.GetOrCreateValue(area) : player.MonsterPlaced;
        var stats = friendly?.Ability.Stats ?? GolemData.Skill(SkillsFor(player), effect, m.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = Math.Clamp(1 + Get(Stat.NumberOfAdditionalTrapsToThrow), 1, 20);
        int circle = Get(Stat.ThrowTrapsInCircleRadius);
        int limit = Math.Max(1, MonsterTrapsAllowed + Get(Stat.NumberOfAdditionalTrapsAllowed));
        double flight = PlacedFlightSeconds(false, Get);
        string path = PlacedObjectPath(false, Get);
        int powerChance = Get(Stat.GainPowerChargeWhenThrowingTrapPct);
        if (MonsterTrapSkill(player, id, a, effect, m.Level, stats, m) is not { } skill) return;
        var selected = circle > 0 && count > 1 ? new HashSet<(int X, int Y)>() : null;
        bool awardedThrow = false;
        for (int i = 0; i < count; i++)
        {
            uint born = 0;
            (int X, int Y) from = default;
            (int X, int Y) spot = aim;
            double landsAt = 0;
            await SendWorldBatch(player, [], admission =>
            {
                if (!ReferenceEquals(area, player.Area) || (friendly is { } ally
                    ? !GolemCurrent(player, ally.Owner) || m.Dead : !MonsterPresent(player, id, m))) return null;
                if (selected is not null)
                {
                    bool found = false;
                    for (int attempt = 0; attempt < 12 && !found; attempt++)
                    {
                        spot = PlacedThrowPoint(aim, count, circle, AreaRng(player));
                        found = player.Layout.WalkableFor(spot.X, spot.Y, 0) && selected.Add(spot);
                    }
                    if (!found) return null;
                }
                else if (!player.Layout.WalkableFor(spot.X, spot.Y, 0)) return null;
                double now = AreaTime(player);
                from = m.Walk.Position(now);
                var bytes = new WorldRecordBuilder(player, admission);
                var owned = placed.Traps.Values.Where(t => t.Owner == id && (friendly is null || !t.Spent)).OrderBy(t => t.Armed).ToList();
                for (int k = 0; k + limit <= owned.Count; k++)
                {
                    placed.Traps.Remove(owned[k].Id);
                    bytes.Remove(owned[k].Id);
                }
                uint trap = player.TakeObjectId();
                landsAt = now + flight;
                placed.Traps[trap] = new(trap, id, m, payload, spot, landsAt, landsAt,
                    landsAt + PlacedDurationSeconds(false, Get), TrapTriggerRadius(Get)) { Friendly = friendly };
                if (!awardedThrow)
                {
                    awardedThrow = true;
                    if (powerChance > 0 && RandomRolls.Chance(powerChance, 100, AreaRng(player)))
                        GrantMonsterChargeLocked(player.Area, id, m, ChargeType.Power, now);
                }
                area.Objects.RequireParent(trap, id);
                bytes.Create(trap, InstanceEntities.CreateObject(trap, InstanceEntities.ObjectTypeHash(path),
                    new TrapMineObject(from.X, from.Y, false, [skill], PlacedObjectStats(false, flight), Team: friendly is null ? (byte)1 : (byte)0).Blob()));
                bytes.Presentation(trap, InstanceProtocol.EnterWakeZone(trap));
                if (!player.Connection.LockstepClient)
                    foreach (var record in PlacedThrowRecords(player, trap, from, spot, flight)) bytes.Presentation(trap, record);
                born = trap;
                return bytes.Build();
            });
            if (born == 0)
            {
                if (selected is null) return;
                continue;
            }
            if (player.Connection.LockstepClient)
                await SendWorldRecords(player, born, () =>
                {
                    return placed.Traps.ContainsKey(born) && !player.Closed && !player.LeavingArea
                        ? [.. PlacedThrowRecords(player, born, from, spot, Math.Max(0, landsAt - AreaTime(player)))] : null;
                }, "throw a monster's trap after birth");
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) throws trap 0x{born:x} {path} to ({spot.X}, {spot.Y})");
        }
    }

    // Player traps all go off at their end; a monster's does only with traps_explode_on_timeout.
    static bool MonsterTrapExplodesOnTimeout(Player player, MonsterPlacedObjects.Trap trap) =>
        trap.Friendly is null && trap.Payload.Effect is int effect
        && GolemData.Skill(SkillsFor(player), effect, trap.Monster.Level).Stats.GetValueOrDefault(Stat.TrapsExplodeOnTimeout) != 0;

    /// <summary>Each tick: traps land and arm, go off when the player or one of their minions stands within the trigger
    /// radius, and leave when their owner is gone or their time is up, which sets off the skills with
    /// traps_explode_on_timeout where they lie.</summary>
    static async Task MonsterTrapsTick(Player player)
    {
        if (IsMonsterRunner(player))
        {
            await TickMercenarySkitterbots(player);
            await TickMercenarySmokeMines(player);
        }
        if (player.MonsterPlaced.Traps.Count > 0) await TickTraps(player, player.MonsterPlaced);
        if (SharedMonsterTraps.TryGetValue(player.Area, out var shared) && shared.Traps.Count > 0 && IsMonsterRunner(player))
            await TickTraps(player, shared);
    }

    static async Task TickTraps(Player player, MonsterPlacedObjects placed)
    {
        var area = player.Area;
        List<MonsterPlacedObjects.Trap> friendlyFired = [];
        List<(MonsterPlacedObjects.Trap Trap, Player Target, GolemState.Golem? Minion, ActiveCompanion? Companion, bool SingleTarget, (int X, int Y) Aim, LightningSpireStrikes? Spire, BladeTrapMotion? Blades, IceTrapRunes? Ice, MonsterWarpTrap? Warp)> fired = [];
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || !ReferenceEquals(player.Area, area) || player.Closed || player.LeavingArea || player.Paused) return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            var entrants = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, player.Area)
                && !peer.Closed && !peer.LeavingArea && !peer.Paused && peer.PendingTransfer is null
                && peer.Connection.PlayerSent && peer.PlayerLife > 0 && !InGracePeriod(peer)).ToArray();
            foreach (var original in placed.Traps.Values.ToArray())
            {
                var trap = original;
                if (player.Connection.LockstepClient && !player.Connection.WorldOutput.PublishedObject(trap.Id).IsReady) continue;
                bool owner = trap.Friendly is { } mine ? GolemCurrent(player, mine.Owner)
                    : ReferenceEquals(player.Area.Monsters.GetValueOrDefault(trap.Owner), trap.Monster);
                bool removeOnDeath = (trap.Monster.Dead || trap.Monster.Life == 0)
                    && (JeineiCloneArrows.IsTrap(trap.Monster.Variety, trap.Payload.Effect)
                        || trap.Monster.Effects[Stat.KillTrapsMinesAndTotemsOnDeath] != 0);
                // A spent trap draws its ground, which outlives its owner (Game.HostileGrounds).
                // With nobody in the area to take it, a trap at its end only leaves.
                var timeoutTarget = now >= trap.Until && !trap.Spent && owner && !removeOnDeath && MonsterTrapExplodesOnTimeout(player, trap)
                    ? entrants.Where(peer => trap.Monster.CanFight(peer)).MinBy(peer => Dist(peer.Walk.Position(now), trap.At)) : null;
                if ((!owner || removeOnDeath) && !trap.Spent || now >= trap.Until && timeoutTarget is null)
                {
                    placed.Traps.Remove(trap.Id);
                    bytes.Remove(trap.Id);
                    continue;
                }
                if (trap.Spent) continue;
                if (!trap.Landed && now >= trap.LandAt)
                {
                    trap.Landed = true;
                    PlacedLandRecords(trap.Id, trap.At, bytes);
                }
                if (now < trap.Armed) continue;
                if (trap.Friendly is { } friendly)
                {
                    if (!GolemCurrent(player, friendly.Owner) || friendly.Owner.Monster.Dead || InGracePeriod(player))
                        continue;
                    if (!player.Area.MonstersNear(trap.At, trap.TriggerRadius + 8).Any(pair =>
                        pair.Value is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, WorldHidden: false }
                        && !ArenaHazards.Untargetable(player, pair.Value)
                        && Dist(pair.Value.Walk.Position(now), trap.At) <= trap.TriggerRadius + LivingCollision.Size(pair.Value)))
                        continue;
                    PlacedActionRecords(bytes, trap.Id, trap.At, trap.At, 0x4000, 0xffff, player.MonsterOrderFlags);
                    trap.Spent = true;
                    double linger = trap.Payload.Ground?.Seconds ?? 2 * IceTrapRuneInterval;
                    placed.Traps[trap.Id] = trap with { Until = now + linger };
                    friendlyFired.Add(trap);
                    continue;
                }
                var target = timeoutTarget
                    ?? entrants.FirstOrDefault(peer => trap.Monster.CanFight(peer)
                        && Dist(peer.Walk.Position(now), trap.At) <= trap.TriggerRadius);
                GolemState.Golem? minion = null;
                ActiveCompanion? companion = null;
                if (target is null)
                    foreach (var peer in entrants)
                    {
                        if (!trap.Monster.CanFight(peer)) continue;
                        minion = peer.Golems.All.Values.Concat(peer.Reservations.Fighters.Values)
                            .Concat(peer.Summons.Fighters.Values).FirstOrDefault(g => !g.Monster.Dead && g.Monster.Life > 0
                                && Dist(g.Monster.Walk.Position(now), trap.At) <= trap.TriggerRadius);
                        if (minion is not null)
                        {
                            target = peer;
                            break;
                        }
                        if (peer.Companion is { } comp && CompanionAliveInArea(peer, comp)
                            && Dist(comp.Monster.Walk.Position(now), trap.At) <= trap.TriggerRadius)
                        {
                            companion = comp;
                            target = peer;
                            break;
                        }
                    }
                bool singleTarget = trap.Payload.Effect is int effect && SkillCatalog.ActionTypeId(effect) == "TrapBeartrap";
                if (target is null)
                {
                    if (!MercenarySkitterbots.TryGetValue(player.Area, out var bots) || bots.Count == 0) continue;
                    target = entrants.Where(peer => trap.Monster.CanFight(peer)
                            && Dist(peer.Walk.Position(now), trap.At) <= trap.TriggerRadius)
                        .MinBy(peer => Dist(peer.Walk.Position(now), trap.At));
                    if (target is null || !TriggerMercenarySkitterbot(player, bytes, trap.Owner, trap.Monster, trap.At, now)) continue;
                }
                double more = MercenarySkitterbotDamageFactor(player, player.Area, trap.Owner, trap.Monster);
                if (more != 1) trap = trap with { Payload = trap.Payload with { Damage = trap.Payload.Damage.Scale(more) } };
                var aim = minion?.Monster.Walk.Position(now) ?? companion?.Monster.Walk.Position(now) ?? target.Walk.Position(now);
                LightningSpireStrikes? spire = trap.Payload.Effect == MercenaryLightningSpireTrapEffect
                    ? MonsterLightningSpirePattern(player, trap.Monster,
                        GolemData.Skill(SkillsFor(player), MercenaryLightningSpireTrapEffect, trap.Monster.Level).Stats) : null;
                BladeTrapMotion? blades = trap.Payload.Effect == MercenaryBladeTrap
                    ? MonsterBladeTrapMotion(trap.Monster,
                        GolemData.Skill(SkillsFor(player), MercenaryBladeTrap, trap.Monster.Level).Stats) : null;
                IceTrapRunes? ice = trap.Payload.Effect == MercenaryIceTrapEffect
                    ? MonsterIceTrapRunes(trap.Monster, new(GolemData.Skill(SkillsFor(player),
                        MercenaryIceTrapEffect, trap.Monster.Level).Stats)) : null;
                MonsterWarpTrap? warp = trap.Payload.Effect == MercenaryLightningWarpTrap
                    ? CaptureMonsterWarpTrap(player, trap, aim) : null;
                var actionTarget = spire is null && blades is null && ice is null ? warp?.Destination ?? aim : trap.At;
                PlacedActionRecords(bytes, trap.Id, trap.At, actionTarget,
                    0x4000, 0xffff, player.MonsterOrderFlags,
                    targetObjectId: singleTarget ? minion?.Id ?? companion?.EntityId ?? target.Id : null);
                double activeSeconds = spire?.Seconds ?? blades?.Seconds
                    ?? (warp is not null ? warp.Delay + .35 : ice is not null ? 2 * IceTrapRuneInterval + FrameSeconds
                        : trap.Payload.Ground is { ClientDrawn: true } drawn ? drawn.Seconds : 0);
                if (spire is not null || blades is not null || ice is not null || warp is not null
                    || trap.Payload.Ground is { ClientDrawn: true })
                    placed.Traps[trap.Id] = trap with { Until = now + activeSeconds, Spent = true, Landed = true };
                else placed.Traps.Remove(trap.Id);
                fired.Add((trap, target, minion, companion, singleTarget, aim, spire, blades, ice, warp));
            }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        foreach (var trap in friendlyFired)
        {
            var (spectre, ability) = trap.Friendly!.Value;
            using (ProjectileMutation(player))
            {
                if (!GolemCurrent(player, spectre) || spectre.Monster.Dead || InGracePeriod(player)) continue;
                double now = AreaTime(player);
                foreach (var (id, target) in player.Area.MonstersNear(trap.At, ability.Radius + 8).ToArray())
                    if (Dist(target.Walk.Position(now), trap.At) <= ability.Radius + LivingCollision.Size(target))
                        GolemHitLocked(player, spectre, ability, id, target, now);
                if (ability.Effect == SpectreIceRuneTrap)
                    QueueSpectreIceRunes(player, spectre, ability, trap, now);
                if (trap.Payload.Ground is { } ground)
                {
                    var (dps, basis, increase) = GolemHazardDamage(player, spectre, now,
                        GolemStat(ability.Stats, Stat.BaseChaosDamageToDealPerMinute) / 60d, area: true);
                    if (dps > 0)
                        spectre.Hazards.Add(new(ability.Effect, trap.At, now + ground.Seconds, ability.Radius,
                            dps, DamageType.Chaos, UnitDamagePerSecond: basis, NormalDamageIncrease: increase) { LastAt = now });
                }
            }
            await PublishMinionOutcomes(player);
        }
        foreach (var (trap, target, minion, companion, singleTarget, aim, spire, blades, ice, warp) in fired)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} trap 0x{trap.Id:x} of monster 0x{trap.Owner:x} ({trap.Monster.Label}) is set off");
            bool Owner() => ReferenceEquals(target.Area, player.Area)
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(trap.Owner), trap.Monster);
            ushort sequence = target.NextActionSequence();
            if (spire is not null)
            {
                StartMonsterLightningSpireTrap(player, trap, spire, sequence);
                continue;
            }
            if (blades is not null)
            {
                StartMonsterBladeTrap(player, trap, blades, sequence);
                continue;
            }
            if (ice is not null)
            {
                StartMonsterIceTrap(player, trap, ice, sequence);
                continue;
            }
            if (warp is not null)
            {
                StartMonsterWarpTrap(player, placed, trap, warp, sequence);
                continue;
            }
            var payload = MonsterAttackForAllyHit(target, trap.Monster, trap.Payload, sequence, AreaTime(target));
            if (JeineiCloneArrows.IsTrap(trap.Monster.Variety, payload.Effect))
            {
                if (Owner()) await JeineiCloneArrows.Summon(player, trap.Owner, trap.Monster, JeineiCloneArrows.Trap, trap.At);
            }
            else if (singleTarget)
                await MonsterTrapContact(target, trap, payload, minion, companion, sequence, Owner);
            else if (payload.Storm is { } storm)
            {
                using (ProjectileMutation(target))
                    if (Owner())
                        MonsterFirestormStorm(target, trap.Owner, trap.Monster, payload, 0, storm, AreaTime(target), trap.At, sequence);
            }
            else if (payload.Projectile is { } projectile)
            {
                if (payload.Effect is MercenarySpectralThrowTrap or MercenarySpectralHelixTrap or MercenaryOrbitingBallTrap)
                {
                    var trapArea = player.Area;
                    foreach (var peer in AreaPlayers(player))
                        if (ReferenceEquals(peer.Area, trapArea) && !peer.Closed && !peer.LeavingArea
                            && peer.PendingTransfer is null && !peer.Paused && !peer.Immune && peer.PlayerLife > 0
                            && peer.Connection.PlayerSent && trap.Monster.CanFight(peer))
                            LaunchDetachedMonsterProjectile(peer, trap.Owner, trap.Monster, payload, projectile,
                                trap.At, () => ReferenceEquals(peer.Area, trapArea)
                                    && ReferenceEquals(trapArea.Monsters.GetValueOrDefault(trap.Owner), trap.Monster)
                                    && trap.Monster.Hostile, sequence, 0, aim);
                }
                else
                    LaunchDetachedMonsterProjectile(target, trap.Owner, trap.Monster, payload, projectile,
                        trap.At, Owner, sequence, 0, payload.Effect == MercenaryCreepingFrostTrap ? aim : null);
            }
            else
                await MonsterDetachedAreaHit(target, trap.Owner, trap.Monster, payload, trap.At,
                    payload.AreaRadius > 0 ? payload.AreaRadius : trap.TriggerRadius, sequence, Owner);
            if (payload.Effect == ExileDesecrateTrap)
                await DesecrateMonsterCorpses(player, trap.Monster, ExileDesecrateTrap, trap.At, Owner);
            if (trap.Payload.Ground is not { ClientDrawn: true })
                await SendWorldRemoval(player, trap.Id, $"0x0013 trap 0x{trap.Id:x} set off");
        }
    }

    static async Task MonsterTrapContact(Player player, MonsterPlacedObjects.Trap trap, MonsterAttack payload,
        GolemState.Golem? minion, ActiveCompanion? companion, ushort sequence, Func<bool> still)
    {
        MonsterHitOutcome? outcome = null;
        await SendWorldRecord(player, trap.Owner, [], $"monster trap 0x{trap.Id:x} contact",
            atGate: () =>
            {
                using var frame = ProjectileMutation(player, phase: "send");
                if (!still() || player.Paused || player.PlayerLife == 0 || InGracePeriod(player)) return null;
                double now = AreaTime(player);
                if (minion is not null)
                {
                    GolemTakeHitLocked(player, minion, trap.Owner, trap.Monster, payload, now,
                        area: false, reflectedPhysical: false, sequence: sequence);
                    return null;
                }
                if (companion is not null)
                {
                    CompanionTakeEnemyHitLocked(player, companion, trap.Owner, trap.Monster, payload, now,
                        sequence: sequence);
                    return null;
                }
                outcome = CommitMonsterHitLocked(player, trap.Owner, trap.Monster, payload, now,
                    player.Walk.Position(now), trap.At, checkRange: false, sequence: sequence);
                return outcome?.HitPacket;
            });
        if (outcome is not null) await PresentMonsterHit(player, trap.Owner, outcome);
    }

    static async Task DesecrateMonsterCorpses(Player player, SpawnedMonster owner, int effect, (int X, int Y) centre,
        Func<bool> ownerPresent)
    {
        var instance = player.Instance;
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea
            && ReferenceEquals(player.Instance, instance) && ownerPresent();
        if (!Current()) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, owner.Level).Stats;
        int count = stats.GetValueOrDefault(Stat.DesecrateNumberOfCorpsesToCreate);
        int maximum = Math.Max(count, stats.GetValueOrDefault(Stat.DesecrateMaximumNumberOfCorpses));
        int areaLevel = Packs.For(player.Layout.Id)?.AreaLevel ?? owner.Level;
        byte level = (byte)Math.Clamp(Math.Min(stats.GetValueOrDefault(Stat.DesecrateCorpseLevel), areaLevel), 1, 100);
        var pool = player.Area.Monsters.Values.Where(m => m.Hostile && m.Rarity != MonsterRarity.Unique
                && m.Variety is { Supported: true } v && v.LifeData.IsUsableAsCorpse(0) && !IsItemisedCorpseBody(v))
            .Select(m => m.Variety!).DistinctBy(v => v.Row).ToArray();
        if (pool.Length == 0 && Monsters.Find("Metadata/Monsters/Zombies/Zombie") is { Supported: true } fallback)
            pool = [fallback];
        if (pool.Length == 0) return;
        var corpses = DesecratedMonsterCorpses.GetOrCreateValue(owner);
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            // Consumed bodies no longer count against this caster's cap.
            for (int remaining = corpses.Count; remaining > 0; remaining--)
            {
                uint id = corpses.Dequeue();
                if (player.Area.Monsters.GetValueOrDefault(id) is { CorpseConsumed: false })
                    corpses.Enqueue(id);
            }
        }
        for (int i = 0; i < count && Current(); i++)
        {
            double angle = Math.Tau * i / count;
            var at = (centre.X + (int)(Math.Cos(angle) * 6), centre.Y + (int)(Math.Sin(angle) * 6));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0)) at = centre;
            await SpawnSkillCorpse(player, pool[AreaRng(player).Next(pool.Length)], level, at, corpses, maximum, Current,
                playerCreated: false);
        }
    }
}
