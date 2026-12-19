using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int MercenaryStaticBallEffect = 2457;

    public sealed partial class ProjectileSession
    {
        const string StaticBallLightningArt = "Metadata/Effects/Spells/lightning_orb/lightning_orb_orb.ao";
        const double BallLightningLifetime = 2.0;

        internal void SchedulePlacedStaticBall(PlacedAreaHit placement, Func<bool> current)
        {
            var device = placement.Device;
            Runtime.Schedule(Runtime.Now, () =>
            {
                if (Active && current())
                    ReleaseStaticBall(device.Effect, device.Own, device.At, current,
                        (at, radius, now) => placement.Apply(Player, at, radius, now));
            });
        }

        internal void ReleaseMercenaryStaticBall(uint id, SpawnedMonster monster, MonsterAttack attack, (int X, int Y) at)
        {
            var player = Player;
            if (player.Instance is not { } instance) return;
            var stats = GolemData.Skill(SkillsFor(player), MercenaryStaticBallEffect, monster.Level).Stats;
            long gap = BallLightningHitGap(stats.GetValueOrDefault(Stat.BallLightningTimeBetweenHitsMs),
                stats.GetValueOrDefault(Stat.BallLightningProjectileSpeedAndHitFrequencyPlusPctFinal));
            double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
            var area = player.Area;
            double startedAt = AreaTime(player);
            bool Current() => MonsterAreaAlive(area, id, monster) && monster.Hostile;
            System.Diagnostics.Debug.Assert(gap > 0 && radius > 0);
            // Area-owned: pulses and visual survive the initiating connection leaving the area.
            MonsterAreaAfter(player, area, 0, async () =>
            {
                if (!Current()) return;
                await SpawnMonsterEffectObject(player, instance, area, at, StaticBallLightningArt, BallLightningLifetime);
                double gapSeconds = gap / (double)ProjectileRuntime.QuantaPerSecond;
                for (double due = startedAt + gapSeconds; due <= startedAt + BallLightningLifetime; due += gapSeconds)
                {
                    var view = AreaViewer(player, instance, area);
                    if (view is null) return;
                    double wait = due - AreaTime(view);
                    if (wait > 0) await AreaClockDelay(area, wait);
                    if (!Current()) return;
                    ushort sequence = monster.NextSequence();
                    await Task.WhenAll(AreaPlayersIn(instance, area).Select(peer => MonsterPeerAreaHit(peer, area, id, monster,
                        attack, at, radius, sequence, coverage: target => MeleeArcSight(peer, at, target), current: Current)));
                }
            });
        }

        readonly record struct StaticBallPattern(long Gap, int Radius);

        StaticBallPattern CaptureStaticBall(int effect, IReadOnlyDictionary<uint, int> own)
        {
            var owner = CharacterPlayerStats(Player);
            int Get(uint key) => ActorScale.Saturate((long)own.GetValueOrDefault(key) + owner.GetValueOrDefault(key));
            long gap = BallLightningHitGap(Get(Stat.BallLightningTimeBetweenHitsMs),
                Get(Stat.BallLightningProjectileSpeedAndHitFrequencyPlusPctFinal));
            return new(gap, SkillRadius(Player, own, spell: true, effect));
        }

        void ReleaseStaticBall(int effect, IReadOnlyDictionary<uint, int> own, (int X, int Y) at, Func<bool> current,
            Action<(int X, int Y), int, double> hit) => ReleaseStaticBall(CaptureStaticBall(effect, own), at, current, hit);

        long ReleaseStaticBall(StaticBallPattern pattern, (int X, int Y) at, Func<bool> current,
            Action<(int X, int Y), int, double> hit)
        {
            var (gap, radius) = pattern;
            long life = ProjectileRuntime.Time(BallLightningLifetime);
            Effect(at.X, at.Y, StaticBallLightningArt, life);
            long end = Runtime.Now + life;
            PulseAt(Runtime.Now + gap);
            return end;

            void PulseAt(long due)
            {
                if (due > end) return;
                Runtime.Schedule(due, () =>
                {
                    if (!Active || !current()) return;
                    hit(at, radius, ProjectileWorldTime(Player));
                    PulseAt(due + gap);
                });
            }
        }

        void SuspendStaticBall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas,
            StaticBallPattern pattern, SacrificeUse sacrifice, double damageMore, double hitAndAilmentMore, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0) is not { } snapshot) return;
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var saved = snapshot with
                {
                    Actor = id,
                    Origin = from,
                    HitInputs = WithSuspendedChaos(snapshot.HitInputs, sacrifice.CapturedAddedChaos),
                };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                long end = Runtime.Now;
                foreach (var centre in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseStaticBall(pattern, centre, Current, (at, radius, _) =>
                        ReplayDelayedMirageHit(gem, saved, at, radius, critical, Current,
                            damageMore, hitAndAilmentMore * suspension.More)));
                return Task.FromResult(end);
            }, art: suspendedArt);
        }
    }
}
