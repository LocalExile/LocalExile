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
/// owner does meanwhile: its projectiles from the trap, its area around the trap, or, for a trap with neither (Bear Trap),
/// a hit on whoever set it off. A trap whose own action draws the ground it leaves (Fire Trap's burning ground:
/// ActionClasses.GroundAt.Trap) stays, spent, for as long as that ground lasts.
/// </summary>
public static partial class Game
{
    /// <summary>Metadata/Monsters/Monster.ot: base_number_of_traps_allowed 3, every monster's.</summary>
    public const int MonsterTrapsAllowed = 3;
    const int ExileDesecrateTrap = 3286;
    const int FleshrendDesecrate = 3275;
    static readonly RuleTable<SpawnedMonster, Queue<uint>> DesecratedMonsterCorpses = new();

    // The trap's skill: its own stats with the trap flags cleared, as the player's proxy is (PlaceSkill), so the object
    // plays the skill rather than another throw.
    static GrantedSkill? MonsterTrapSkill(Player player, uint owner, MonsterAttack a, int effect, byte level,
        IReadOnlyDictionary<uint, int> stats)
    {
        var payload = new Dictionary<uint, int>(stats);
        foreach (uint flag in new[] { Stat.IsTrap, Stat.IsRemoteMine, Stat.BaseSkillIsTrapped, Stat.BaseSkillIsMined })
            payload[flag] = 0;
        payload.Remove(Stat.CreateTrapAtTargetLocation);
        var catalog = SkillsFor(player);
        return catalog.FindByRow(0x4000, effect, catalog.MaxLevelAt(effect, level), [.. payload.Select(p => (p.Key, p.Value))]) is { } skill
            ? skill with { Parent = (owner, a.SkillId) } : null;
    }

    /// <summary>The throw at the action's contact: 1 + number_of_additional_traps_to_throw traps toward the aim, the oldest of
    /// the owner's beyond Monster.ot's three (plus number_of_additional_traps_allowed) taken away.</summary>
    static async Task ThrowMonsterTraps(Player player,
        uint id, SpawnedMonster m, MonsterAttack a, MonsterAttack payload, (int X, int Y) aim)
    {
        if (a.Effect is not int effect) return;
        var stats = GolemData.Skill(SkillsFor(player), effect, m.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int count = Math.Clamp(1 + Get(Stat.NumberOfAdditionalTrapsToThrow), 1, 20);
        int circle = Get(Stat.ThrowTrapsInCircleRadius);
        int limit = Math.Max(1, MonsterTrapsAllowed + Get(Stat.NumberOfAdditionalTrapsAllowed));
        bool directlyPlaced = Get(Stat.CreateTrapAtTargetLocation) != 0;
        double flight = directlyPlaced ? 0 : PlacedFlightSeconds(false, Get);
        string path = PlacedObjectPath(false, Get);
        int powerChance = Get(Stat.GainPowerChargeWhenThrowingTrapPct);
        if (MonsterTrapSkill(player, id, a, effect, m.Level, stats) is not { } skill) return;
        payload = payload with { FromTrapOrMine = true };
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
                if (!MonsterPresent(player, id, m)) return null;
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
                from = directlyPlaced ? spot : m.Walk.Position(now);
                var bytes = new WorldRecordBuilder(player, admission);
                var owned = player.MonsterPlaced.Traps.Values.Where(t => t.Owner == id).OrderBy(t => t.Armed).ToList();
                for (int k = 0; k + limit <= owned.Count; k++)
                {
                    player.MonsterPlaced.Traps.Remove(owned[k].Id);
                    bytes.Remove(owned[k].Id);
                }
                uint trap = player.TakeObjectId();
                landsAt = now + flight;
                player.MonsterPlaced.Traps[trap] = new(trap, id, m, payload, spot, landsAt, landsAt,
                    landsAt + PlacedDurationSeconds(false, Get), TrapTriggerRadius(Get))
                {
                    Landed = directlyPlaced,
                    InvulnerableUntil = m.Effects[Stat.TrapsInvulnerable] != 0 ? double.PositiveInfinity
                        : now + Math.Max(0, m.Effects[Stat.TrapsInvulnerableForDurationMs]) / 1000d,
                };
                if (!awardedThrow)
                {
                    awardedThrow = true;
                    if (powerChance > 0 && RandomRolls.Chance(powerChance, 100, AreaRng(player)))
                        GrantMonsterChargeLocked(player.Area, id, m, ChargeType.Power, now);
                }
                bytes.Create(trap, InstanceEntities.CreateObject(trap, InstanceEntities.ObjectTypeHash(path),
                    new TrapMineObject(from.X, from.Y, false, [skill], PlacedObjectStats(false, flight), Team: 1).Blob()));
                bytes.Presentation(trap, InstanceProtocol.EnterWakeZone(trap));
                if (!directlyPlaced && !player.Connection.LockstepClient)
                    foreach (var record in PlacedThrowRecords(player, trap, from, spot, flight)) bytes.Presentation(trap, record);
                born = trap;
                return bytes.Build();
            });
            if (born == 0)
            {
                if (selected is null) return;
                continue;
            }
            if (!directlyPlaced && player.Connection.LockstepClient)
                await SendWorldRecords(player, born, () =>
                {
                    return player.MonsterPlaced.Traps.ContainsKey(born) && !player.Closed && !player.LeavingArea
                        ? [.. PlacedThrowRecords(player, born, from, spot, Math.Max(0, landsAt - AreaTime(player)))] : null;
                }, "throw a monster's trap after birth");
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) throws trap 0x{born:x} {path} to ({spot.X}, {spot.Y})");
        }
    }

    /// <summary>Each tick: traps land and arm, leave when their time is up or their owner is gone, and go off when the
    /// player or one of their minions stands within the trigger radius.</summary>
    static async Task MonsterTrapsTick(Player player)
    {
        if (player.MonsterPlaced.Traps.Count == 0) return;
        List<(MonsterPlacedObjects.Trap Trap, Player Target, GolemState.Golem? Minion, bool SingleTarget)> fired = [];
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            var entrants = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, player.Area)
                && !peer.Closed && !peer.LeavingArea && !peer.Paused && peer.PendingTransfer is null
                && peer.Connection.PlayerSent && peer.PlayerLife > 0 && !InGracePeriod(peer)).ToArray();
            foreach (var trap in player.MonsterPlaced.Traps.Values.ToArray())
            {
                if (player.Connection.LockstepClient && !player.Connection.WorldOutput.PublishedObject(trap.Id).IsReady) continue;
                bool owner = ReferenceEquals(player.Area.Monsters.GetValueOrDefault(trap.Owner), trap.Monster);
                bool removeOnDeath = (trap.Monster.Dead || trap.Monster.Life == 0)
                    && trap.Monster.Effects[Stat.KillTrapsMinesAndTotemsOnDeath] != 0;
                // A spent trap draws its ground, which outlives its owner (Game.HostileGrounds).
                if ((!owner || removeOnDeath) && !trap.Spent || now >= trap.Until)
                {
                    player.MonsterPlaced.Traps.Remove(trap.Id);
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
                var target = entrants.FirstOrDefault(peer => Dist(peer.Walk.Position(now), trap.At) <= trap.TriggerRadius);
                GolemState.Golem? minion = null;
                if (target is null)
                    foreach (var peer in entrants)
                    {
                        minion = peer.Golems.All.Values.Concat(peer.Reservations.Fighters.Values)
                            .Concat(peer.Summons.Fighters.Values).FirstOrDefault(g => !g.Monster.Dead && g.Monster.Life > 0
                                && Dist(g.Monster.Walk.Position(now), trap.At) <= trap.TriggerRadius);
                        if (minion is null) continue;
                        target = peer;
                        break;
                    }
                if (target is null) continue;
                var aim = minion?.Monster.Walk.Position(now) ?? target.Walk.Position(now);
                bool singleTarget = trap.Payload.Effect is int effect && SkillCatalog.ActionTypeId(effect) == "TrapBeartrap";
                PlacedActionRecords(bytes, trap.Id, trap.At, aim, 0x4000, 0xffff, player.MonsterOrderFlags,
                    targetObjectId: singleTarget ? minion?.Id ?? target.Id : null);
                if (trap.Payload.Ground is { ClientDrawn: true } drawn)
                    player.MonsterPlaced.Traps[trap.Id] = trap with { Until = now + drawn.Seconds, Spent = true, Landed = true };
                else player.MonsterPlaced.Traps.Remove(trap.Id);
                fired.Add((trap, target, minion, singleTarget));
            }
            return bytes.Count > 0 ? bytes.Build() : null;
        });
        foreach (var (trap, target, minion, singleTarget) in fired)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} trap 0x{trap.Id:x} of monster 0x{trap.Owner:x} ({trap.Monster.Label}) is set off");
            bool Owner() => ReferenceEquals(target.Area, player.Area)
                && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(trap.Owner), trap.Monster);
            ushort sequence = target.NextActionSequence();
            if (trap.Payload.Effect == JeineiCloneArrows.Trap && Owner())
                await JeineiCloneArrows.Summon(target, trap.Owner, trap.Monster, JeineiCloneArrows.Trap, trap.At);
            else if (singleTarget)
                await MonsterTrapContact(target, trap, minion, sequence, Owner);
            else if (trap.Payload.Projectile is { } projectile)
                LaunchDetachedMonsterProjectile(target, trap.Owner, trap.Monster, trap.Payload, projectile,
                    trap.At, Owner, sequence);
            else
                await MonsterDetachedAreaHit(target, trap.Owner, trap.Monster, trap.Payload, trap.At,
                    trap.Payload.AreaRadius > 0 ? trap.Payload.AreaRadius : trap.TriggerRadius, sequence, Owner);
            if (trap.Payload.Effect == ExileDesecrateTrap)
                await DesecrateMonsterCorpses(player, trap.Monster, ExileDesecrateTrap, trap.At, Owner);
            if (trap.Payload.Ground is not { ClientDrawn: true })
                await SendWorldRemoval(player, trap.Id, $"0x0013 trap 0x{trap.Id:x} set off");
        }
    }

    internal static bool MonsterTrapTakesDamage(MonsterPlacedObjects.Trap trap, double now) =>
        trap.Landed && !trap.Spent && now >= trap.InvulnerableUntil && now < trap.Until;

    static IEnumerable<uint> HitMonsterTrapsLocked(Player player, double now, (int X, int Y) centre,
        double radius, DamagePacket damage)
    {
        foreach (var trap in player.MonsterPlaced.Traps.Values.ToArray())
            if (MonsterTrapTakesDamage(trap, now) && Dist(trap.At, centre) <= radius
                && damage.Roll(AreaRng(player)).MaxTotal >= 1 && player.MonsterPlaced.Traps.Remove(trap.Id))
                yield return trap.Id;
    }

    static async Task MonsterTrapContact(Player player, MonsterPlacedObjects.Trap trap, GolemState.Golem? minion,
        ushort sequence, Func<bool> still)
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
                    GolemTakeHitLocked(player, minion, trap.Owner, trap.Monster, trap.Payload, now);
                    return null;
                }
                outcome = CommitMonsterHitLocked(player, trap.Owner, trap.Monster, trap.Payload, now,
                    player.Walk.Position(now), trap.At, checkRange: false, sequence: sequence);
                if (trap.Payload.Effect == MapBossBearTrap && outcome is { Blocked: false, Life: > 0, Damage: > 0 })
                    BearTrapPlayerHitLocked(player, trap.Owner, trap.Monster.Level, outcome.Damage, now);
                return outcome?.HitPacket;
            });
        if (outcome is not null)
        {
            await UpdatePlayerBearTrap(player);
            await PresentMonsterHit(player, trap.Owner, outcome);
        }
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
            await SpawnSkillCorpse(player, pool[AreaRng(player).Next(pool.Length)], level, at, corpses, maximum, Current);
        }
    }
}
