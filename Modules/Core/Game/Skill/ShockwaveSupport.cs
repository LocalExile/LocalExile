using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string ShockwaveEffect = "SupportBluntWeaponShockwave";
    const string VoidShockwaveEffect = "TriggeredSupportVoidShockwave";
    const string GoreShockwaveEffect = "GoreShockwave";
    const string VoidShockwaveArt = "Metadata/Effects/Spells/supports/void_shockwave/void_shockwave.ao";
    const double VoidShockwaveChainDelay = 0.10;

    static void TriggerShockwaveLocked(Player player, ushort drivingSkill, SupportedGem parent,
        AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical, (int X, int Y) at, double now,
        uint triggerTargetId = 0)
    {
        const uint chance = Stat.SupportBluntChanceToTriggerShockwaveOnHitPct;
        if (parent.Supports.FirstOrDefault(s => SupportHas(s, chance)) is not { } support
            || !SameTriggerSource(parent, SupportedSkill(player, drivingSkill))) return;
        bool isVoid = support.Effect.Id == "SupportVoidShockwave";
        string effect = isVoid ? VoidShockwaveEffect : ShockwaveEffect;
        var source = SupportCompanionSourceLocked(player, parent, support, effect,
            isVoid ? "HungryLoopSupportedByVoidShockwave" : "HungryLoopSupportedByShockwave_");
        if (source is null && !isVoid)
            source = PlayerSkillSourcesLocked(player).FirstOrDefault(row => row.Active && row.Level == support.Gem.Level
                && row.WornGrant is { } grant && grant.Host == (parent.WornGrant?.Host ?? parent.Host)
                && grant.EffectId == ShockwaveEffect && grant.ModId.StartsWith("WeaponTreeSupportShockwave", StringComparison.Ordinal));
        ScheduleShockwaveLocked(player, source, parent.Stats.GetValueOrDefault(chance), hand, weapon, offCritical, at, now,
            triggerTargetId);
    }

    static PlayerSkillSource? GoreShockwaveForHit(Player player, IReadOnlyDictionary<uint, int> playerStats) =>
        playerStats.GetValueOrDefault(Stat.LocalDisplayTriggerLevelXGoreShockwaveOnMeleeHitWithAtleast150Strength) > 0
            ? PlayerSkillSourcesLocked(player).FirstOrDefault(row => row.Active && row.WornGrant is { EffectId: GoreShockwaveEffect })
            : null;

    static void TriggerGoreShockwaveLocked(Player player, PlayerSkillSource source, (int X, int Y) at, double now)
    {
        if (player.Pools.Strength < 150) return;
        int chance = SupportedSkill(player, source.Id).Stats.GetValueOrDefault(Stat.AttackTriggerOnMeleeHitWithAtleast150StrengthPct);
        ScheduleShockwaveLocked(player, source, chance, AttackHand.Main, HandWeapon(player, AttackHand.Main), null, at, now);
    }

    static void ScheduleShockwaveLocked(Player player, PlayerSkillSource? source, int chance,
        AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical, (int X, int Y) at, double now,
        uint triggerTargetId = 0)
    {
        if (source is null || chance <= 0 || GemSkillInstanceDisabled(player, source.Effect, source.Id, triggered: true) is not null
            || CooldownForSkill(player, source.Id) is not { } cooldown) return;

        var session = ProjectilesFor(player);
        if (!session.Active || player.PlayerLife == 0 || player.Paused || player.Closed || player.LeavingArea) return;
        int key = CooldownKey(player, source.Effect, source.Id);
        var state = CooldownStateLocked(player, key, cooldown, now);
        if (!state.Ready || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        bool preventsCooldown = CooldownResetTriggered(player, source.Effect, source.Id, AreaRng(player));
        if (!preventsCooldown && !state.TryUse(now, cooldown)) return;

        var gem = SupportedSkill(player, source.Id);
        string label = source.Name;
        var attack = CaptureAreaAttack(player, source.Id, gem, hand, weapon, offCritical, 1, 1, label);
        var lifetime = CaptureGemSourceLifetimeLocked(player, source);
        var critical = CaptureSkillCriticalRoll(player, source.Id);
        int epoch = player.ProjectileEpoch;
        bool lockstep = player.Connection.LockstepClient;
        ushort sequence = NextLockstepSequence(player);
        if (!lockstep) sequence &= 0x7fff;
        player.CooldownSources[source.Effect] = source.Id;
        player.SkillReadyAt[key] = now + state.RemainingSeconds;
        if (preventsCooldown) state.SynchronizeNativeReset(source.Id, cooldown.BaseMilliseconds);
        else state.ConfirmNativeUse(state.UseVersion, source.Id, synchronizeProgress: !lockstep);
        bool Current() => CurrentGameWork && player.ProjectileActive(epoch) && player.PlayerLife > 0 && !player.Paused
            && GemSourceLifetimeCurrentLocked(player, source.Id, source.Effect, lifetime);
        session.ScheduleContact(ProjectileRuntime.Time(now), Current, () =>
        {
            session.World(player.Id, InstanceProtocol.InstantAction(player.Id, source.Id, at.X, at.Y,
                sequence: sequence, flags: lockstep ? (ushort)0x101 : (ushort)0, triggered: true),
                $"0x01ce {label} at {at}");
            if (preventsCooldown || !lockstep) session.Enqueue(() => SendNativeCooldownRefresh(player));
            var use = (source.Id, source.Effect, Name: label, gem.Level, gem.Quality, source.Gem);
            int radius = SkillRadius(player, gem.Stats, spell: false, source.Effect);
            int chains = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.VoidShockwaveChainsXTimes), 0, 10);

            void Hit((int X, int Y) centre, RetainedAreaAttack damage, Action<uint>? onHit, ISet<uint>? once)
            {
                var hit = AreaSkillHitForUse(null, player, source.Id, use, centre, centre, immediate: true,
                    sequence: sequence, melee: true, criticalRoll: critical, radiusOverride: radius, once: once,
                    onHit: onHit, triggeredCurrent: Current, scheduledSession: session, cryExerted: false,
                    allowMeleeSplash: false, nearbyOnly: true, retainedAttack: damage);
                if (!hit.IsCompleted) throw new InvalidOperationException("A scheduled Shockwave must not yield.");
                hit.GetAwaiter().GetResult();
            }

            if (chains <= 0)
            {
                Hit(at, attack, null, null);
                return;
            }

            var chainedOrigins = new HashSet<uint>();
            if (triggerTargetId != 0) chainedOrigins.Add(triggerTargetId);
            var queuedIds = new HashSet<uint>();
            var repeatHits = new HashSet<uint>();
            // Prefer chaining outward from enemies hit by the latest wave; fall back to earlier waves on a dead end.
            var stack = new Stack<(uint Id, (int X, int Y) Pos)>();

            void EnqueueWaveHits((int X, int Y) waveCentre, List<(uint Id, (int X, int Y) Pos)> hits)
            {
                // Push closer targets first so further (non-origin) targets sit on top and chain forward across a pack.
                hits.Sort((a, b) => Dist(waveCentre, a.Pos).CompareTo(Dist(waveCentre, b.Pos)));
                foreach (var entry in hits)
                    if (!chainedOrigins.Contains(entry.Id) && queuedIds.Add(entry.Id))
                        stack.Push(entry);
            }

            List<(uint Id, (int X, int Y) Pos)> initialHits = [];
            Hit(at, attack, id =>
            {
                if (player.Area.Monsters.TryGetValue(id, out var enemy))
                    initialHits.Add((id, enemy.Walk.Position(ProjectileWorldTime(player))));
            }, null);
            EnqueueWaveHits(at, initialHits);
            if (stack.Count == 0) return;

            double more = Math.Max(0, 1 + gem.Stats.GetValueOrDefault(Stat.ShockwaveChainedDamagePlusPctFinal) / 100d);
            var repeated = attack with { HitMore = more, AilmentMore = more, Phase = "repeat" };
            long delayQuanta = ProjectileRuntime.Time(VoidShockwaveChainDelay);

            void Step(int hop)
            {
                (uint Id, (int X, int Y) Pos) next = default;
                bool found = false;
                while (stack.Count > 0)
                {
                    var candidate = stack.Pop();
                    if (chainedOrigins.Add(candidate.Id))
                    {
                        next = candidate;
                        found = true;
                        break;
                    }
                }
                if (!found) return;
                double stepNow = ProjectileWorldTime(player);
                var origin = player.Area.Monsters.TryGetValue(next.Id, out var mob)
                    ? mob.Walk.Position(stepNow) : next.Pos;
                session.ShowVoidShockwaveRepeat(origin, radius);
                List<(uint Id, (int X, int Y) Pos)> hopHits = [];
                Hit(origin, repeated, id =>
                {
                    if (!chainedOrigins.Contains(id) && player.Area.Monsters.TryGetValue(id, out var enemy))
                        hopHits.Add((id, enemy.Walk.Position(stepNow)));
                }, repeatHits);
                EnqueueWaveHits(origin, hopHits);
                if (hop < chains && stack.Count > 0)
                    session.ScheduleContact(session.Runtime.Now + delayQuanta, Current, () => Step(hop + 1));
            }

            session.ScheduleContact(session.Runtime.Now + delayQuanta, Current, () => Step(1));
        });
    }

    public sealed partial class ProjectileSession
    {
        internal void ShowVoidShockwaveRepeat((int X, int Y) at, int radius)
        {
            if (Player.Connection.Connected)
                Effect(at.X, at.Y, VoidShockwaveArt, ProjectileRuntime.Time(1), radius);
        }
    }
}
