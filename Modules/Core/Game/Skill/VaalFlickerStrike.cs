using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;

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

    /// <summary>What a stored cut applies when the wounds open. A release the target survives applies all of each cut
    /// at once. A killing one is one kill by all of them: every cut's elemental ailments first, the last also resolving
    /// the kill (shatter, on-kill gains) once, then every cut's poison, ignite and bleed on the corpse that is left.</summary>
    enum CutPart { Survived, KillElemental, KillResolve, KillDamaging }

    sealed class VaalFlickerCuts(Player player, ushort skill, int action)
    {
        readonly ushort tag = unchecked((ushort)action);
        bool cleared;
        public readonly GameArea Area = player.Area;
        public readonly Dictionary<SpawnedMonster, Wounds> Targets = [];
        public List<Task>? CritFlasks;   // critical cuts' flask charges still waiting for the flask bar

        public sealed class Wounds(uint id)
        {
            public readonly uint Id = id;
            public int Damage, Chaos;
            public byte HitCode;
            public bool Critical;
            /// <summary>The release is one hit: its cuts inflict one Hallowing Flame between them.</summary>
            public bool Hallowed;
            /// <summary>The Hallowing Flame the one cut that gained from one used:
            /// the released hit removes one.</summary>
            public HallowingFlameEntry? Flame;
            public Cull Cull;
            /// <summary>The cuts' physical damage before reduction: what the released hit's one impale stores a share of.</summary>
            public double ImpalePhysical;
            public ImpaleRules Impale;
            public readonly List<Action<double, CutPart, ulong>> Effects = [];
        }

        public void Add(uint id, SpawnedMonster target, int damage, int chaos, bool critical, byte hitCode,
            Cull cull, double impalePhysical, ImpaleRules impale, HallowingFlameEntry? flame,
            Action<double, CutPart, ulong> effects)
        {
            if (!Targets.TryGetValue(target, out var wound)) Targets.Add(target, wound = new(id));
            wound.Damage = ActorScale.Saturate((long)wound.Damage + damage);
            wound.Chaos = ActorScale.Saturate((long)wound.Chaos + chaos);
            wound.HitCode = hitCode;
            wound.Flame = flame ?? wound.Flame;
            wound.ImpalePhysical += impalePhysical;
            // The release is critical when any cut was, so it impales as a critical cut would.
            if (critical || !wound.Critical) wound.Impale = impale;
            wound.Critical |= critical;
            if (wound.Effects.Count == 0 || cull.Threshold > wound.Cull.Threshold) wound.Cull = cull;
            wound.Effects.Add(effects);
            Area.Buffs.Set(id, new(VaalFlickerCutBuff, player.Id, skill,
                Stacks: (ushort)wound.Effects.Count, Tag: tag));
        }

        public void ClearTarget(uint id) => Area.Buffs.Clear(id, VaalFlickerCutBuff, player.Id, tag: tag);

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
        if (!current() || repeats <= 0) return false;
        double hold = VaalFlickerDuration(player, gem.Id, sequence);
        var run = new VaalFlickerRun(paid.Action, player.ProjectileEpoch,
            player.ActionInterruptionGeneration, firstAt + hold);
        VaalFlickerRuns.AddOrUpdate(player, run);
        _ = RunVaalFlickerStrike(player, gem, source, aim, targetId, sequence, firstAt, paid, firstHopCommitted, repeats, run);
        return true;
    }

    static async Task RunVaalFlickerStrike(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) aim, uint targetId, ushort sequence, double firstAt, VaalUseReservation paid, bool firstHopCommitted,
        int repeats, VaalFlickerRun run)
    {
        var cuts = new VaalFlickerCuts(player, gem.Id, paid.Action);
        var world = ProjectilesFor(player);
        int interruption = player.ActionInterruptionGeneration;
        bool SourceCurrent() => world.Active && player.PlayerLife > 0
            && ReferenceEquals(player.Area, cuts.Area) && player.ProjectileEpoch == paid.Epoch
            && SameTriggerSource(source, SupportedSkill(player, gem.Id));
        bool CanRepeat() => SourceCurrent() && PlayerActionCurrent(player, paid.Action)
            && player.ActionInterruptionGeneration == interruption;

        bool unwinding = false;
        try
        {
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
                        flickerCuts: cuts);
                    start += seconds;
                }
                if (CanRepeat() && start > AreaTime(player)) await AreaDelay(player, start - AreaTime(player));
                await WhilePaused(player);
                if (SourceCurrent()) await SettleVaalFlickerCuts(player, world, gem, source, cuts, sequence, SourceCurrent);
            }
            catch
            {
                unwinding = true;
                throw;
            }
            finally
            {
                var critFlasks = cuts.CritFlasks;
                cuts.CritFlasks = null;
                ReleaseVaalFlickerRun(player, run);
                cuts.Clear();
                // After the release: a busy or failing flask bar must not cost the damage the cuts have stored.
                await AwaitCritFlasksAsync(critFlasks, unwinding);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} Vaal Flicker Strike failed: {ex}");
        }
    }

    // What the skill's own killing blow records before the death path, for a cut's kill and for the release's.
    static void VaalFlickerKillLocked(Player player, ushort skill, SpawnedMonster target,
        IReadOnlyDictionary<uint, int> skillStats, bool critical, double now)
    {
        RecordKilledByCriticalStrike(target, critical);
        ReleaseMeleeKillTrigger(player, ProjectilesFor(player), CaptureMeleeKillTriggerSource(player, skill),
            true, target.Hostile, target.Walk.Position(now), now);
        DevourOnKill(player, target, skillStats);
        KillLootSupport.Read(skillStats).Record(target);
    }

    // The flame the cuts used or, once it has been replaced or has run out, the one an ordinary hit would remove now.
    static void ConsumeVaalFlickerFlameLocked(Player player, SpawnedMonster target,
        HallowingFlameEntry used, double now)
    {
        var chosen = used.Until > now && HallowingFlameStacks.TryGetValue(target, out var list) && list.Contains(used)
            ? used : SelectHallowingFlameLocked(target, player, false, now);
        if (chosen is not null) ConsumeHallowingFlameLocked(player, target, chosen, now);
    }

    static async Task SettleVaalFlickerCuts(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        VaalFlickerCuts cuts, ushort sequence, Func<bool> current)
    {
        List<(uint Id, SpawnedMonster Monster, MonsterHit Hit, int Damage, VaalFlickerCuts.Wounds Wound, bool ImpaleReflected)> hits = [];
        using (ProjectileMutation(player))
        {
            if (!current()) return;
            using var scope = new PlayerStatScope(player, fresh: true);
            var stats = CharacterPlayerStats(player);
            double now = ProjectileWorldTime(player);
            cuts.Clear();
            foreach (var (target, wound) in cuts.Targets)
            {
                if (!cuts.Area.Monsters.TryGetValue(wound.Id, out var live) || !ReferenceEquals(live, target)
                    || target is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, EntranceGrace: false }) continue;
                var impaled = ApplyPlayerImpaleContact(player, target, wound.Damage, wound.ImpalePhysical, AreaTime(player), now,
                    wound.Impale, AreaRng(player));
                ulong impaleToken = impaled.Applied ? target.Impale.LastStoredToken : 0;
                if (impaled.Applied) player.RecentEvents.Record("impaled", now);
                var hit = ApplyMonsterHitCoreLocked(player, target, impaled.Damage,
                    RampageOnMeleeHitLocked(player, target, true, stats), stats, allyAt: null,
                    cull: wound.Cull, cullPlayer: stats, chaosDamage: wound.Chaos,
                    ignoresProximityShield: true, critical: wound.Critical, hitAvoidanceResolved: true,
                    impaleBonus: impaled.Damage - wound.Damage,
                    onAccepted: wound.Flame is null ? null
                        : () => ConsumeVaalFlickerFlameLocked(player, target, wound.Flame, now));
                if (hit is not { } applied) continue;
                if (applied.StageStarts)
                {
                    CommitBossStage(player, wound.Id, target, now);
                    applied = applied with { StageStarts = false };
                }
                if (applied.Life > 0)
                    foreach (var effect in wound.Effects) effect(now, CutPart.Survived, impaleToken);
                else
                {
                    for (int i = 0; i < wound.Effects.Count; i++)
                        wound.Effects[i](now, i < wound.Effects.Count - 1 ? CutPart.KillElemental : CutPart.KillResolve, impaleToken);
                    foreach (var effect in wound.Effects) effect(now, CutPart.KillDamaging, impaleToken);
                    // The release is one hit, critical when any cut was: not as the last cut alone resolved it.
                    VaalFlickerKillLocked(player, gem.Id, target, source.Stats, wound.Critical, now);
                }
                hits.Add((wound.Id, target, applied, impaled.Damage, wound, impaled.Reflected > 0));
            }
        }

        List<(uint Id, SpawnedMonster M)> deaths = [];
        foreach (var (id, target, hit, damage, wound, impaleReflected) in hits)
            await NotifyMonsterHitCore(player, id, target, hit, damage, $"{gem.Name} (wounds)",
                melee: false, sequence: sequence, deaths: deaths, hitCode: wound.HitCode, critical: wound.Critical,
                skillStats: source.Stats, impaleReflected: impaleReflected);
        // Preserve melee: false on wound release: NotifyMonsterHitCore uses it for the 0x01af presentation,
        // and its own single-target kill fallback calls MonsterKilled(player, id, m, skillStats: skillStats).
        foreach (var (id, target) in deaths)
            await MonsterKilled(player, id, target, skillStats: source.Stats);
    }
}
