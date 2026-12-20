using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string VaalFlickerStrikeEffect = "VaalFlickerStrike";
    const ushort VaalFlickerCutBuff = 2140;

    sealed class VaalFlickerRun(int action, int epoch, int interruption, double end)
    {
        public readonly int Action = action;
        public readonly int Epoch = epoch;
        public readonly int Interruption = interruption;
        public double End = end;
    }
    static readonly RuleTable<Player, VaalFlickerRun> VaalFlickerRuns = new();

    // 3.29 FlickerStrike::CanCancel (0x141a605f0) refuses Move cancellation for the whole multi-strike sequence
    // (*(action+0x128) == 0). LockstepPlayerFree and LockstepActionHold hold the action for its full duration.
    static bool VaalFlickerHolds(Player player, double at) =>
        VaalFlickerRuns.TryGetValue(player, out var run)
        && at < Volatile.Read(ref run.End) && run.Epoch == player.ProjectileEpoch && player.PlayerLife > 0
        && run.Action == player.ActionCount && run.Interruption == player.ActionInterruptionGeneration
        && !player.Closed && !player.LeavingArea;

    static void ReleaseVaalFlickerRun(Player player, VaalFlickerRun run)
    {
        if (VaalFlickerRuns.TryGetValue(player, out var current) && ReferenceEquals(current, run))
            VaalFlickerRuns.Remove(player);
        // If Vaal Flicker exited early (e.g. last target died), clear the full-sequence NonInstantUntil
        // weapon-swap gate when no newer action has superseded this run.
        ClearNonInstantSkillBusyForActionLocked(player, run.Action, run.Interruption, run.Epoch);
    }

    internal static double VaalFlickerDuration(Player player, ushort skill, ushort sequence)
    {
        double attack = SupportedAttackSeconds(player, skill, sequence);
        int repeats = Math.Clamp(SupportedSkill(player, skill).Stats.GetValueOrDefault(Stat.BaseMeleeAttackRepeatCount), 0, 25);
        return Math.Max(TickSeconds, attack * (repeats + 1));
    }

    sealed class VaalFlickerCuts(Player player, ushort skill, int action)
    {
        readonly ushort tag = unchecked((ushort)action);
        bool cleared;
        public readonly GameArea Area = player.Area;
        public readonly Dictionary<SpawnedMonster, Wounds> Targets = [];

        public sealed class Wounds(uint id)
        {
            public readonly uint Id = id;
            public int Damage, Chaos;
            public byte HitCode;
            public bool Critical;
            public Cull Cull;
            public StunHit Stun;
            public DamagePacket AilmentHit = DamagePacket.Empty;
            public double ImpalePhysical;
            public ImpaleRules Impale;
            public MonsterIgnites.Settings Ignite;
            public double IgniteDps;
            public bool IgniteCritical;
            public readonly List<Action> Leech = [];
            public DamagePacket Mitigated = DamagePacket.Empty;
            public int Multiplier;
            public IReadOnlyDictionary<uint, int>? AilmentStats;
            public MonsterPoisons.Settings Poison;
            public double PoisonDps;
            public MonsterIgnites.Settings Bleed;
            public double BleedDps;
            public bool BleedCritical;

            public void AddBleed(Player player, SpawnedMonster target, MonsterIgnites.Settings settings, bool physical,
                bool critical, double at, IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> skill)
            {
                critical &= !settings.NeverFromCrit;
                if (!RollBleedOnHit(player, target, settings, critical, at, true, stats, skill, null, physical, true, 0))
                {
                    if (BleedDps == 0 && CanAggravateBleed(settings)) Bleed = settings;
                    return;
                }
                var (min, max) = critical ? (settings.CriticalMin, settings.CriticalMax) : (settings.Min, settings.Max);
                if (BleedDps == 0) Bleed = settings;
                BleedDps += min + (Math.Max(min, max) - min) * player.IgniteRandom.NextDouble();
                BleedCritical |= critical;
            }

            public void AddIgnite(Player player, SpawnedMonster target, DamagePacket rolled, MonsterIgnites.Settings settings,
                bool critical, double at, IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> skill)
            {
                bool chilled = settings.ChilledTarget is not null
                    && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at) > 0;
                if (!TryIgniteContribution(target, rolled, settings, critical, chilled, at, true, stats, skill,
                    player.IgniteRandom, out double min, out double max, out bool igniteCrit)) return;
                if (IgniteDps <= 0) Ignite = settings;
                IgniteDps += min + (Math.Max(min, max) - min) * player.IgniteRandom.NextDouble();
                IgniteCritical |= igniteCrit;
            }
        }

        public Wounds ForTarget(uint id, SpawnedMonster target)
        {
            if (!Targets.TryGetValue(target, out var wound)) Targets.Add(target, wound = new(id));
            return wound;
        }

        public void Add(Wounds wound, int damage, int chaos, bool critical, byte hitCode, Cull cull, Action leech)
        {
            wound.Damage = ActorScale.Saturate((long)wound.Damage + damage);
            wound.Chaos = ActorScale.Saturate((long)wound.Chaos + chaos);
            wound.HitCode = hitCode;
            wound.Critical |= critical;
            if (wound.Leech.Count == 0 || cull.Threshold > wound.Cull.Threshold) wound.Cull = cull;
            wound.Leech.Add(leech);
            Area.Buffs.Set(wound.Id, new(VaalFlickerCutBuff, player.Id, skill,
                Stacks: (ushort)wound.Leech.Count, Tag: tag));
        }

        public void Discard(SpawnedMonster target)
        {
            if (Targets.Remove(target, out var wound))
                Area.Buffs.Clear(wound.Id, VaalFlickerCutBuff, player.Id, tag: tag);
        }

        public void Clear()
        {
            if (cleared) return;
            cleared = true;
            foreach (var wound in Targets.Values) Area.Buffs.Clear(wound.Id, VaalFlickerCutBuff, player.Id, tag: tag);
        }
    }

    static bool StartVaalFlickerStrike(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, uint targetId, ushort sequence, double firstAt, VaalUseReservation paid,
        bool firstHopCommitted, Func<bool> current)
    {
        var source = SupportedSkill(player, gem.Id);
        int repeats = Math.Clamp(source.Stats.GetValueOrDefault(Stat.BaseMeleeAttackRepeatCount), 0, 25);
        double overheat;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!current() || repeats <= 0) return false;
            overheat = ConsumeOverheatAilmentMore(player, source.Stats.GetValueOrDefault, AreaTime(player));
        }
        double hold = VaalFlickerDuration(player, gem.Id, sequence);
        var run = new VaalFlickerRun(paid.Action, player.ProjectileEpoch,
            player.ActionInterruptionGeneration, firstAt + hold);
        VaalFlickerRuns.AddOrUpdate(player, run);
        _ = RunVaalFlickerStrike(player, gem, source, aim, targetId, sequence, firstAt, paid, firstHopCommitted, repeats, run, overheat);
        return true;
    }

    static async Task RunVaalFlickerStrike(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) aim, uint targetId, ushort sequence, double firstAt, VaalUseReservation paid, bool firstHopCommitted,
        int repeats, VaalFlickerRun run, double overheat)
    {
        var cuts = new VaalFlickerCuts(player, gem.Id, paid.Action);
        var world = ProjectilesFor(player);
        int interruption = player.ActionInterruptionGeneration;
        bool SourceCurrent() => world.Active && player.PlayerLife > 0
            && ReferenceEquals(player.Area, cuts.Area) && player.ProjectileEpoch == paid.Epoch
            && SameTriggerSource(source, SupportedSkill(player, gem.Id));
        bool CanRepeat() => SourceCurrent() && PlayerActionCurrent(player, paid.Action)
            && player.ActionInterruptionGeneration == interruption;

        try
        {
            double start = firstAt;
            for (int swing = 0; swing <= repeats; swing++)
            {
                double wait = start - AreaTime(player);
                if (wait > 0) await AreaDelay(player, wait);
                await WhilePaused(player);
                if (!CanRepeat()) break;
                double seconds, contact;
                (int X, int Y) landing, victimAt;
                uint victimId;
                using (ProjectileMutation(player))
                {
                    if (!CanRepeat()) break;
                    using var stats = new PlayerStatScope(player, fresh: true);
                    double now = ProjectileWorldTime(player);
                    var from = player.Walk.Position(now);
                    if (FlickerDestination(player, gem.Effect, gem.Id, from, aim, swing == 0 ? targetId : 0, now) is not { } target)
                        break;
                    (victimId, victimAt, landing) = target;
                    if (swing == 0 && firstHopCommitted) landing = from;
                    if (landing != from)
                    {
                        player.Walk.TeleportForSkill(landing.X, landing.Y, now);
                        var next = landing;
                        world.Enqueue(() => FlickerArt(player, gem.Gem, from, next));
                        world.World(player.Id, InstanceProtocol.Teleport(player.Id, next.X, next.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                            $"0x01b7 Vaal Flicker Strike repeat to ({next.X}, {next.Y})");
                    }
                    player.Walk.Face(landing, victimAt);
                    seconds = SupportedAttackSeconds(player, gem.Id, sequence);
                    contact = GemAttackContactDelay(player, gem.Effect, seconds, out _, out _);
                    if (seconds <= 0) break;
                    double swingEnd = start + seconds;
                    player.NextAttackAt = Math.Max(player.NextAttackAt, swingEnd);
                    Volatile.Write(ref run.End, Math.Max(Volatile.Read(ref run.End), swingEnd));
                }

                double windup = start + contact - AreaTime(player);
                if (windup > 0) await AreaDelay(player, windup);
                await WhilePaused(player);
                if (!CanRepeat()) break;
                await AreaSkillHitForUse(RuthlessUse.None, player, gem.Id, gem, landing, victimAt,
                    immediate: true, sequence: sequence, targetId: victimId, triggeredCurrent: CanRepeat,
                    hitAndAilmentMore: paid.PactDamageMore, criticalRoll: paid.CriticalRoll, savedVaalPayment: paid,
                    flickerCuts: cuts, ailmentMore: overheat);
                start += seconds;
            }
            if (CanRepeat() && start > AreaTime(player)) await AreaDelay(player, start - AreaTime(player));
            await WhilePaused(player);
            if (SourceCurrent()) await SettleVaalFlickerCuts(player, world, gem, source, cuts, sequence, SourceCurrent);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            ReleaseVaalFlickerRun(player, run);
            cuts.Clear();
        }
    }

    // A reflected hit can kill or phase the target before the accumulated strike lands.
    static bool ResolveWoundImpaleLocked(Player player, SpawnedMonster target, uint id, double now, ImpaleRules rules,
        IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> skillStats)
    {
        if (target.Impale.Stacks == 0) return true;
        var reflected = ApplyPlayerImpaleContact(player, target, 0, 0, now, now, rules, AreaRng(player));
        if (reflected.Damage <= 0 || ApplyMonsterIndirectDamageLocked(player, target, reflected.Damage,
            playerStats: stats, reflected: true, singleType: DamageType.Physical) is not { } hit) return true;
        var session = ProjectilesFor(player);
        var origin = player.Walk.Position(now);
        var at = target.Walk.Position(now);
        var order = HitOrder(player, player.Id);
        if (hit.Life == 0) SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        session.World(player.Id, SecondaryHitFeedback(player.Id, id,
            HitAngle(at.X - origin.X, at.Y - origin.Y), killingBlow: hit.Life == 0,
            orderKey: order.Key, checkpoint: order.Hit));
        session.World(id, InstanceProtocol.LifeUpdate(id, hit.Life, orderKey: order.Key, checkpoint: order.Life),
            "Vaal Flicker Strike wound impale");
        long quanta = ProjectileRuntime.Time(now);
        if (hit.StageStarts) CommitProjectileBossStage(session, id, target, quanta);
        if (hit.Life == 0)
            CommitProjectileKill(session, id, target, quanta, AreaRng(player), playerKill: true, skillStats: skillStats);
        return hit.Life > 0 && !hit.StageStarts;
    }

    static async Task SettleVaalFlickerCuts(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        VaalFlickerCuts cuts, ushort sequence, Func<bool> current)
    {
        List<(uint Id, SpawnedMonster Monster, MonsterHit Hit, byte[]? Packet, byte[]? Secondary)> hits = [];
        bool OutputCurrent() => session.Active && ReferenceEquals(player.ProjectileRuntime, session)
            && ReferenceEquals(player.Area, cuts.Area);
        using (ProjectileMutation(player))
        {
            if (!current()) return;
            using var scope = new PlayerStatScope(player, fresh: true);
            var stats = CharacterPlayerStats(player);
            var weapon = WeaponFor(player);
            double now = ProjectileWorldTime(player);
            cuts.Clear();
            foreach (var (target, wound) in cuts.Targets)
            {
                if (!cuts.Area.Monsters.TryGetValue(wound.Id, out var live) || !ReferenceEquals(live, target)
                    || target is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, EntranceGrace: false }) continue;
                if (MonsterBlocks(target, AreaRng(player), spell: false, now, source.Stats, attacker: stats,
                    playerId: player.Id, weaponClass: weapon.ItemClass, weaponLocal: weapon.LocalSources))
                {
                    QueueMonsterTempestShieldLocked(player, target, now);
                    if (MonsterBlockedDamagePct(target) is > 0 and var blockedPct)
                        ApplyMonsterBlockedDamageLocked(player, target, blockedPct, wound.Damage, wound.Chaos, now,
                            ignoresProximityShield: true, cannotKill: wound.Cull.PreventsKill(target, now),
                            skillStats: source.Stats, meleeKill: true);
                    continue;
                }
                if (AvoidsMonsterHit(target)) continue;
                CursesOnHitLocked(player, target, gem.Id, false, now, source.Stats, stats,
                    playerHit: true, ownHit: true, AreaRng(player), meleeStrike: true);
                ChargesOnHit(player, target, wound.Critical, false, criticalUse: null, gem.Effect, gem.Level, gem.Quality,
                    melee: true, skillStats: source.Stats, deferRareHit: true);
                var impale = ApplyPlayerImpaleContact(player, target, wound.Damage, wound.ImpalePhysical,
                    now, now, wound.Impale, AreaRng(player));
                if (impale.Applied) player.RecentEvents.Record("impaled", now);
                var hit = ApplyMonsterHitCoreLocked(player, target, impale.Damage,
                    RampageOnMeleeHitLocked(player, target, true, stats), stats, allyAt: null,
                    cull: wound.Cull, cullPlayer: stats, chaosDamage: wound.Chaos,
                    ignoresProximityShield: true, critical: wound.Critical, hitAvoidanceResolved: true,
                    impaleBonus: (int)impale.Reflected, breakdown: wound.AilmentHit);
                if (hit is not { } applied)
                {
                    QueueRareHitFlask(player, target, null);
                    continue;
                }
                if (applied.StageStarts)
                {
                    CommitBossStage(player, wound.Id, target, now);
                    applied = applied with { StageStarts = false };
                }
                foreach (var leech in wound.Leech) leech();
                var gains = AttackAilmentGains.Capture(stats, attack: true);
                AilmentsOnHitLocked(player, wound.Id, target, wound.Mitigated, false, wound.Critical, wound.Multiplier,
                    stats, wound.AilmentStats, now, AreaRng(player), sourceEffect: gem.Effect, poison: wound.Poison,
                    sourceSkill: gem.Id, attackGains: gains, projectileDamage: false, projectileFreezeChance: 0,
                    meleeStrike: true, cursesAlreadyApplied: true, elementalHitOverride: (wound.AilmentHit, wound.Critical),
                    mergedPoisonDps: wound.PoisonDps);
                if (applied.Life > 0 && (wound.BleedDps > 0 || CanAggravateBleed(wound.Bleed)))
                {
                    double total = wound.BleedDps;
                    var bleed = wound.Bleed.WithRanges(new(total, total, total, total));
                    if (BleedOnHitLocked(player, wound.Id, target, bleed, wound.BleedCritical, now, BleedReflected(stats),
                        playerOwned: true, playerStats: stats, skillStats: source.Stats, physicalHit: total > 0,
                        attackHit: true, chanceRolled: total > 0) is { } bleeding)
                        foreach (var record in bleeding) session.Packet(record, null);
                }
                FlaskIgniteLeech? igniteLeech = null;
                if (wound.IgniteDps > 0)
                {
                    double dps = wound.IgniteDps;
                    var ignite = wound.Ignite.WithRanges(new(dps, dps, dps, dps)) with
                    {
                        Chance = int.MaxValue, ChilledTarget = null, NeverFromCrit = false, OnlyFromCrit = false,
                    };
                    if (applied.Life == 0)
                        KillIgnitedLocked(player, target, ignite, wound.IgniteCritical, now, playerStats: stats, skillStats: source.Stats);
                    else
                        igniteLeech = IgniteOnHitLocked(session, wound.Id, target, ignite, wound.IgniteCritical, now,
                            gains, playerIgnite: true, ownIgnite: true,
                            playerStats: stats, skillStats: source.Stats);
                }
                QueueRareHitFlask(player, target, igniteLeech);
                if (applied.Life == 0)
                {
                    ReleaseMeleeKillTrigger(player, session, CaptureMeleeKillTriggerSource(player, gem.Id),
                        true, target.Hostile, target.Walk.Position(now), now);
                    DevourOnKill(player, target, source.Stats);
                    var loot = KillLootSupport.Read(source.Stats);
                    loot.Record(target);
                }
                // Resolve recovery and freeze the hit while the victim still belongs to this area.
                byte[]? packet = null, secondary = null;
                if (impale.Damage > 0)
                {
                    var feedback = AreaHitFeedbackLocked(player, wound.Id, target, applied.Life,
                        impale.Damage, sequence, wound.HitCode, wound.Stun, wound.Critical, log: true);
                    packet = feedback.Packet;
                    if (impale.Reflected > 0)
                        secondary = SecondaryHitFeedback(player.Id, wound.Id, feedback.BaseAngle,
                            killingBlow: applied.Life == 0, feedback.Order.Key, feedback.Order.Hit);
                }
                hits.Add((wound.Id, target, applied, packet, secondary));
            }
            // Finish the whole damage batch before death effects, still under the original area's gate.
            foreach (var (id, target, hit, _, _) in hits)
            {
                if (hit.Life == 0)
                {
                    EndDot(player, id, ref target.Poisons.Buff, target.Poisons.BuffSource);
                    CommitProjectileKill(session, id, target, ProjectileRuntime.Time(now), AreaRng(player),
                        playerKill: true, skillStats: source.Stats, meleeKill: true);
                }
                else if (target.ThresholdReached)
                    session.Enqueue(() => OutputCurrent() ? QuestThreshold(player, id, target) : Task.CompletedTask);
            }
        }

        // A transfer can retire the session during any send. Never look up the old victim in the new area.
        foreach (var (id, _, _, packet, secondary) in hits)
        {
            if (!OutputCurrent()) break;
            if (packet is not null)
                await SendFreshWorldRecord(player, player.Id, packet,
                    GameServer.Core.Diagnostics.ServerTrace.Hits ? $"0x01af Vaal Flicker Strike wound on 0x{id:x}" : null,
                    still: OutputCurrent);
            if (secondary is not null && OutputCurrent())
                await SendFreshWorldRecord(player, player.Id, secondary,
                    GameServer.Core.Diagnostics.ServerTrace.Hits ? $"0x01af Vaal Flicker Strike reflected hit on 0x{id:x}" : null,
                    still: OutputCurrent);
        }
    }
}
