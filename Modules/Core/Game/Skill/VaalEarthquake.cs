using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const string VaalEarthquakeEffect = "VaalEarthquake";

    static void ScheduleVaalEarthquakeLocked(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem admitted,
        (int X, int Y) centre, ushort sequence, AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical,
        SkillCriticalRoll critical, double now, double radiusMore, double damageMore, RuthlessUse ruthlessUse, bool cryExerted,
        bool seismicExerted, int? rallyingDamage, IReadOnlyDictionary<uint, int>? areaStats,
        VaalUseReservation payment, int impactRadius)
    {
        var session = ProjectilesFor(player);
        var aftershockStats = EarthquakeAftershock(player, admitted, areaStats);
        int aftershockRadius = (int)Math.Round(aftershockStats.Radius * radiusMore);
        var source = CaptureExertedAreaAttack(player, skillId, admitted, hand, weapon, offCritical,
            aftershockStats.HitMore * damageMore, aftershockStats.AilmentMore * damageMore, "aftershock",
            cryExerted, (seismicExerted ? 1 : 0) + (MeleeWarcryTriggersFor(critical)?.Count ?? 0), rallyingDamage, critical);

        void Impact((int X, int Y) point, int radius, RetainedAreaAttack attack, Func<bool> current)
        {
            var hit = AreaSkillHitStrike(player, skillId, gem, point, point, immediate: true, sequence,
                actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0, critical,
                channelGeneration: null, targetId: 0, repeat: 0, radiusOverride: radius, once: null, repeatDelay: 0,
                radiusMore: 1, sacrifice: null, swingAt: null, triggeredCurrent: current, discharge: null, strikeIndex: 0,
                firstContactAt: null, ruthlessUse, priorTargets: null, scaledBlastChaos: 0,
                singleStrikeTarget: null, onHit: null, scheduledSession: session, cryExerted, prepaidRawExtra: 0,
                baseChaos: 0, hammer: null, retainedAttack: attack, seismicExerted: seismicExerted, rallyingDamage: rallyingDamage,
                savedVaalPayment: payment);
            if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Earthquake contact must not yield.");
            hit.GetAwaiter().GetResult();
        }

        bool Current() => session.Active && player.PlayerLife != 0
            && RetainedVaalPaymentCurrent(player, payment, skillId, gem.Effect);
        var lease = CaptureGemSourceLifetimeLocked(player, skillId, gem.Effect);
        bool VaalCurrent() => Current()
            && WeaponRestricted(player, gem.Effect) is null
            && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null
            && (lease is null
                ? SameTriggerSource(admitted, SupportedSkill(player, skillId))
                : GemSourceLifetimeCurrentLocked(player, skillId, gem.Effect, lease));
        int Own(uint key) => admitted.Stats.GetValueOrDefault(key);
        var caster = CharacterPlayerStats(player);
        double runSeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), caster.GetValueOrDefault,
            Own, SkillDurationModifiers.Kinds.Vaal | SkillDurationModifiers.Kinds.Secondary);
        var step = source with { HitMore = damageMore, AilmentMore = damageMore, Phase = "footstep" };

        session.StartVaalEarthquake(centre, skillId, now, aftershockStats.Seconds, runSeconds, Own(Stat.VaalEarthquakeMaximumAftershocks),
            VaalCurrent, at => Impact(at, impactRadius, step, VaalCurrent),
            at => Impact(at, aftershockRadius, source, VaalCurrent), aftershockRadius);
    }

    public sealed partial class ProjectileSession
    {
        const ushort VaalEarthquakeBuff = 1155;
        const ushort VaalEarthquakeStationary = 1156;
        const double VaalEarthquakeStepCooldownSeconds = 0.1;
        const string VaalEarthquakeCrack = "Metadata/Effects/Spells/quake_slam/lod/marker_animations.ao";
        const string VaalEarthquakeAftershock = "Metadata/Effects/Spells/quake_slam/lod/quakeslamshockwave.ao";

        sealed class VaalEarthquakeRun(GameArea area, ushort skill, double until, double delay, int remaining,
            Func<bool> current, Action<(int X, int Y)> step, Action<(int X, int Y)> aftershock, int radius,
            AnimationClip? runClip)
        {
            public readonly GameArea Area = area;
            public readonly ushort Skill = skill;
            public readonly double Until = until, Delay = delay;
            public readonly int Radius = radius;
            public readonly AnimationClip? RunClip = runClip;
            public readonly Func<bool> Current = current;
            public readonly Action<(int X, int Y)> Step = step, Aftershock = aftershock;
            public double Distance, Phase;
            public long NextStepAt = long.MinValue;
            public int Teleports, Remaining = remaining;
            public Action? RemoveCrack;
            public bool Pending, Walking, WalkingActive, BuffsActive;
        }

        VaalEarthquakeRun? vaalEarthquake;

        internal void StartVaalEarthquake((int X, int Y) point, ushort skill, double now, double delay,
            double duration, int maximum, Func<bool> current, Action<(int X, int Y)> step,
            Action<(int X, int Y)> aftershock, int radius)
        {
            if (!Active || !current()) return;
            ClearVaalEarthquake();
            long at = Math.Max(Runtime.Now, ProjectileRuntime.Time(now));
            if (Runtime.Now < at) Runtime.AdvanceTo(at);
            if (!Active || !current()) return;
            double runNow = Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO")
                ?? SkillsFor(Player).ClassFor(Player.Character.ClassRow).AnimatedObject;
            var runClip = Animations.RunClip(ao, AnimationWeaponProfileFor(Player));
            bool walkingActive = duration > 0 && maximum > 0;
            var run = new VaalEarthquakeRun(Player.Area, skill, runNow + duration, delay, Math.Max(0, maximum), current,
                step, aftershock, radius, runClip)
            {
                Distance = Player.Walk.TravelledCells(runNow),
                Teleports = Player.Walk.TeleportCount,
                WalkingActive = walkingActive,
            };

            vaalEarthquake = run;
            if (walkingActive)
            {
                run.BuffsActive = true;
                run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeBuff, Player.Id, skill,
                    U68: Buff.Seconds(duration), Stacks: (ushort)Math.Min(run.Remaining, ushort.MaxValue), KeepInstance: true));
                run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeStationary, Player.Id, skill,
                    U68: Buff.Seconds(duration)));
            }
            // The initial slam's ActionStarted already runs client FUN_141be9030 -> FUN_141be91e0 for its crack and
            // aftershock visuals, and native FUN_141be9390 starts the walking watcher with maximum=9 cracks after it.
            CrackVaalEarthquake(run, point, runNow, visual: false, countsTowardLimit: false);
        }

        void CrackVaalEarthquake(VaalEarthquakeRun run, (int X, int Y) point, double now, bool visual = true,
            bool countsTowardLimit = true)
        {
            long delay = ProjectileRuntime.Time(run.Delay);
            run.Pending = true;
            if (visual)
                Effect(point.X, point.Y, VaalEarthquakeCrack, delay, run.Radius,
                    captureRemoval: remove => run.RemoveCrack = remove);
            if (countsTowardLimit)
            {
                run.Remaining = Math.Max(0, run.Remaining - 1);
                if (run.Remaining == 0)
                {
                    run.WalkingActive = false;
                    ClearVaalEarthquakeBuffs(run);
                }
                else if (run.BuffsActive)
                {
                    run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeBuff, Player.Id, run.Skill,
                        U68: Buff.Seconds(Math.Max(0, run.Until - now)), Stacks: (ushort)Math.Min(run.Remaining, ushort.MaxValue), KeepInstance: true));
                }
            }
            Runtime.Schedule(Runtime.Now + delay, () =>
            {
                if (!ReferenceEquals(vaalEarthquake, run)) return;
                run.Pending = false;
                run.RemoveCrack?.Invoke();
                run.RemoveCrack = null;
                if (!run.Current()) { ClearVaalEarthquake(); return; }
                if (visual) Effect(point.X, point.Y, VaalEarthquakeAftershock, ProjectileRuntime.Time(.26), run.Radius);
                run.Aftershock(point);
                if (ReferenceEquals(vaalEarthquake, run) && !run.WalkingActive) ClearVaalEarthquake();
            });
        }

        void TickVaalEarthquake(double now)
        {
            if (vaalEarthquake is not { } run) return;
            if (!run.Current()) { ClearVaalEarthquake(); return; }
            if (!run.WalkingActive) return;
            if (now >= run.Until)
            {
                run.WalkingActive = false;
                ClearVaalEarthquakeBuffs(run);
                if (!run.Pending) ClearVaalEarthquake();
                return;
            }

            double distance = Player.Walk.TravelledCells(now);
            double walked = Math.Max(0, distance - run.Distance);
            run.Distance = distance;
            int teleports = Player.Walk.TeleportCount;
            if (teleports != run.Teleports)
            {
                run.Teleports = teleports;
                run.Phase = 0;
                return;
            }

            bool channelling = Player.ChannelSkill != 0;
            bool walking = Player.Walk.Moving(now) && Player.Walk.Speed > 0 && !channelling;
            if (walking != run.Walking)
            {
                run.Walking = walking;
                if (walking) run.Area.Buffs.Clear(Player.Id, VaalEarthquakeStationary, Player.Id);
                else run.Area.Buffs.Set(Player.Id, new(VaalEarthquakeStationary, Player.Id, run.Skill,
                    U68: Buff.Seconds(Math.Max(0, run.Until - now))));
            }
            if (channelling)
            {
                run.Phase = 0;
                return;
            }

            double before = run.Phase;
            double after = before + walked / WalkSpeed;
            run.Phase = walking ? after : 0;
            int steps = PassiveGrantedSkills.Footsteps(before, after, run.RunClip);
            if (steps == 0 || PlayerActionBlocked(Player, now, now) || Runtime.Now < run.NextStepAt) return;

            run.NextStepAt = Runtime.Now + ProjectileRuntime.Time(VaalEarthquakeStepCooldownSeconds);
            var point = Player.Walk.Position(now);
            run.Step(point);
            if (ReferenceEquals(vaalEarthquake, run) && run.WalkingActive && !run.Pending && run.Current())
                CrackVaalEarthquake(run, point, now, visual: true, countsTowardLimit: true);
        }

        void ClearVaalEarthquakeBuffs(VaalEarthquakeRun run)
        {
            if (!run.BuffsActive) return;
            run.BuffsActive = false;
            run.Area.Buffs.Clear(Player.Id, VaalEarthquakeBuff, Player.Id);
            run.Area.Buffs.Clear(Player.Id, VaalEarthquakeStationary, Player.Id);
        }

        void ClearVaalEarthquake()
        {
            if (vaalEarthquake is not { } run) return;
            vaalEarthquake = null;
            run.RemoveCrack?.Invoke();
            ClearVaalEarthquakeBuffs(run);
        }
    }
}
