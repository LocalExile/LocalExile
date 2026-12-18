using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const string ForthcomingFrostBomb = "FrostBombAltY";
    static bool FrostBombEffect(string? effect) => effect is "FrostBomb" or "FrostBombAltX" or ForthcomingFrostBomb or "FrostBombRoyale";
    const int MercenaryFrostBombEffect = 5351;
    const ushort FrostBombDebuffRow = 473;
    sealed record FrostBombDebuff(double Started, double Until, int Regeneration);
    static readonly RuleTable<SpawnedMonster, FrostBombDebuff> FrostBombDebuffs = new();
    internal readonly record struct FrostBombImpact((int X, int Y) Centre, int Radius, double At, double HitMore, double AilmentMore);

    /// <summary>One Frost Bomb pulse on a monster in its area: its cold exposure (a negative
    /// <paramref name="exposure"/>) and its life regeneration debuff, for <paramref name="seconds"/>.</summary>
    public static void FrostBombPulse(Player player, uint id, SpawnedMonster monster, int exposure, int recovery,
        double now, double seconds)
    {
        if (exposure < 0 && monster.Mods.Effects[Stat.ImmuneToExposure] == 0)
            Expose(monster, 1, exposure, now, seconds);
        double began = FrostBombDebuffs.TryGetValue(monster, out var old) && old.Until > now ? old.Started : now;
        FrostBombDebuffs.AddOrUpdate(monster, new(began, now + seconds, recovery));
        player.Area.Buffs.Set(id, BuffRows.Spec(FrostBombDebuffRow, 0,
            new Dictionary<uint, int> { [Stat.LifeRegenerationRatePlusPct] = recovery }, seconds));
    }

    public sealed partial class ProjectileSession
    {
        internal void SchedulePlacedFrostBomb(PlacedAreaHit placement, Func<bool> current)
        {
            var mine = placement.Device;
            long start = Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player)));
            Runtime.Schedule(start, () =>
            {
                if (Active && current())
                    ReleaseFrostBomb(mine.Effect, mine.Own, mine.At, current,
                        impact => placement.Apply(Player, impact.Centre, impact.Radius, impact.At, impact.HitMore, impact.AilmentMore));
            });
        }

        readonly record struct FrostBombPattern(double Duration, double Debuff, double HitMore,
            double AilmentMore, int Radius, int Exposure, int Recovery);

        FrostBombPattern CaptureFrostBomb(int effect, IReadOnlyDictionary<uint, int> own,
            Func<uint, int> caster, int? radius = null)
        {
            int Own(uint key) => own.GetValueOrDefault(key);
            int Source(uint key) => caster(key);
            int Get(uint key) => ActorScale.Add(key, Own(key), Source(key));
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Source, Own);
            double debuff = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Source, Own,
                SkillDurationModifiers.Kinds.Secondary);
            double steps = Math.Floor(duration * 10 + 1e-9);
            double More(uint key) => Math.Max(0, 1 + Own(key) * steps / 100);
            return new(duration, debuff, More(Stat.ActiveSkillHitDamagePlusPctFinalPer100msDuration),
                More(Stat.ActiveSkillAilmentDamagePlusPctFinalPer100msDuration),
                radius ?? SkillRadius(Player, own, spell: true, effect),
                InflictedExposure(Get, DamageType.Cold, Own(Stat.BaseColdDamageResistancePct)),
                Own(Stat.LifeRegenerationRatePlusPct));
        }

        internal void ReleaseFrostBomb(int effect, IReadOnlyDictionary<uint, int> own, (int X, int Y) centre,
            Func<bool> current, Action<FrostBombImpact> hit) =>
            ReleaseFrostBomb(CaptureFrostBomb(effect, own, CharacterPlayerStats(Player).GetValueOrDefault), centre, current, hit);

        internal void ReleaseSpectreFrostBomb(GolemState.Golem spectre, GolemState.Ability ability, (int X, int Y) centre)
        {
            bool Current() => GolemCurrent(Player, spectre) && !spectre.Monster.Dead && !InGracePeriod(Player);
            var pattern = CaptureFrostBomb(ability.Effect, ability.Stats, key => spectre.Monster.Effects[key],
                Math.Max(1, (int)Math.Round(ability.Radius)));
            Runtime.Schedule(Math.Max(Runtime.Now, ProjectileRuntime.Time(AreaTime(Player))), () =>
            {
                if (!Active || !Current()) return;
                ReleaseFrostBomb(pattern, centre, Current, impact =>
                {
                    foreach (var (id, monster) in Player.Area.MonstersNear(centre, impact.Radius + 8).ToArray())
                        if (Dist(monster.Walk.Position(impact.At), centre) <= impact.Radius + LivingCollision.Size(monster))
                            GolemHitLocked(Player, spectre, ability, id, monster, impact.At);
                    Enqueue(() => PublishMinionOutcomes(Player));
                });
            });
        }

        internal void ReleaseMercenaryFrostBomb(uint caster, SpawnedMonster monster, MonsterAttack attack,
            (int X, int Y) centre, ushort sequence)
        {
            var stats = GolemData.Skill(SkillsFor(Player), MercenaryFrostBombEffect, monster.Level).Stats;
            int Own(uint key) => stats.GetValueOrDefault(key);
            int Source(uint key) => monster.Effects[key];
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Source, Own);
            double debuff = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Source, Own,
                SkillDurationModifiers.Kinds.Secondary);
            double areaScale = monster.Effects.AreaScaleFactor > 0 ? monster.Effects.AreaScaleFactor : 1;
            int radius = (int)Math.Round(SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), Own, spell: true) * areaScale);
            int exposure = InflictedExposure(key => Own(key) + Source(key), DamageType.Cold, Own(Stat.BaseColdDamageResistancePct));
            int recovery = Own(Stat.LifeRegenerationRatePlusPct);
            var exposureStats = new Dictionary<uint, int> { [Stat.BaseColdDamageResistancePct] = exposure };
            var recoveryStats = new Dictionary<uint, int> { [Stat.LifeRegenerationRatePlusPct] = recovery };
            System.Diagnostics.Debug.Assert(duration > 0 && radius > 0 && debuff > 0 && recovery < 0);
            var area = Player.Area;
            bool Current() => Active && ReferenceEquals(Player.Area, area) && MonsterAreaAlive(area, caster, monster) && monster.Hostile;
            bool Covers(Player target, double now) => !target.Closed && !target.LeavingArea && !target.Paused
                && !target.Immune && target.PendingTransfer is null
                && ReferenceEquals(target.Area, area) && target.PlayerLife > 0 && !InGracePeriod(target)
                && monster.CanFight(target) && Dist(centre, target.Walk.Position(now)) <= radius;

            ReleaseFrostBomb(new FrostBombPattern(duration, debuff, 1, 1, radius, exposure, recovery), centre, Current,
                impact =>
                {
                    var peers = AreaPlayers(Player).ToArray();
                    Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, caster, monster, attack,
                        impact.Centre, impact.Radius, sequence, current: Current))));
                }, now =>
                {
                    foreach (var target in AreaPlayers(Player))
                        if (Covers(target, now) && target.PlayerUpdatesState is PlayerUpdatesState updates)
                            Enqueue(() => AsPlayer(target, updates, async () =>
                            {
                                if (!Current() || !Covers(target, AreaTime(target))) return;
                                await AddPlayerDebuff(target, FrostBombDebuffRow, caster, recoveryStats, debuff, endsOnDeath: true);
                                if (exposure < 0 && ReferenceEquals(target.Area, area))
                                    await AddPlayerDebuff(target, ExposureBuffRows[1], caster, exposureStats, debuff, endsOnDeath: true);
                            }));
                });
        }

        long ReleaseFrostBomb(FrostBombPattern pattern, (int X, int Y) centre, Func<bool> current,
            Action<FrostBombImpact> hit, Action<double>? hostilePulse = null)
        {
            var (duration, debuff, hitMore, ailmentMore, radius, exposure, recovery) = pattern;
            if (duration <= 0) return Runtime.Now;
            long end = Runtime.Now + ProjectileRuntime.Time(duration);
            Effect(centre.X, centre.Y, "Metadata/Effects/Spells/frost_bomb/ice_crystal_loop.ao",
                ProjectileRuntime.Time(duration));
            // Only crystals with a secondary debuff pulse before their explosion.
            if (debuff > 0) Pulse();
            Runtime.Schedule(end, () =>
            {
                if (!Active || !current()) return;
                Effect(centre.X, centre.Y, "Metadata/Effects/Spells/frost_bomb/ice_discharge.ao",
                    ProjectileRuntime.Time(1.5), radius);
                hit(new(centre, radius, ProjectileWorldTime(Player), hitMore, ailmentMore));
            });
            return end;

            void Pulse()
            {
                if (!Active || !current()) return;
                double now = ProjectileWorldTime(Player);
                Effect(centre.X, centre.Y, "Metadata/Effects/Spells/frost_bomb/frostpulse.ao",
                    ProjectileRuntime.Time(.35), radius);
                if (hostilePulse is not null) hostilePulse(now);
                else
                    foreach (var (id, monster) in Player.Area.MonstersNear(centre, radius))
                    {
                        if (monster is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, Invulnerable: false }
                            || Dist(monster.Walk.Position(now), centre) > radius) continue;
                        FrostBombPulse(Player, id, monster, exposure, recovery, now, debuff);
                    }
                long next = Runtime.Now + ProjectileRuntime.Time(.5);
                if (next < end) Runtime.Schedule(next, Pulse);
            }
        }

        void SuspendFrostBomb((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas, FrostBombPattern pattern,
            double damageMore, double hitAndAilmentMore, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0) is not { } snapshot) return;
            var from = Player.Walk.Position(ProjectileWorldTime(Player));
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var saved = snapshot with { Actor = id, Origin = from };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                long end = Runtime.Now;
                foreach (var centre in extraAreas.Prepend(aim))
                    end = Math.Max(end, ReleaseFrostBomb(pattern, centre, Current, impact =>
                        ReplayDelayedMirageHit(gem, saved, impact.Centre, impact.Radius, critical, Current,
                            damageMore, hitAndAilmentMore * suspension.More, impact.HitMore, impact.AilmentMore)));
                return Task.FromResult(end);
            }, art: suspendedArt);
        }
    }
}
