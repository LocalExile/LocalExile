using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const int BladeVortexSizeReach = 16;   // the widest monster body a vortex hit looks past its radius for

    // A monster is hit when its body reaches into the vortex (radius plus its size, as the client
    // draws the blades at the full radius) and no wall stands between it and the caster.
    static bool BladeVortexReaches(Player player, (int X, int Y) origin, int radius, uint id, (int X, int Y) p) =>
        player.Area.Monsters.TryGetValue(id, out var m)
        && Dist(origin, p) <= radius + Math.Max(0, LivingCollision.Size(m))
        && MeleeArcSight(player, origin, p);

    static bool IsBladeVortex(string? effect) => effect is
        "BladeVortex" or "BladeVortexAltX" or "BladeVortexAltY" or "BladeVortexRoyale" or "NewNewBladeVortex";

    internal const int MercenaryBladeVortexEffect = 5324;
    internal const int MercenaryBladeVortexBaseRadius = 14;

    sealed class MercenaryBladeVortexRun(InstanceState instance, Player preferred, SpawnedMonster monster, ushort actorSkill,
        (ushort Id, ushort Action)? active, double duration, double radius, int cap, int hitRate, int damagePct, int baseInterval, uint art,
        MonsterAttack attack)
    {
        public readonly InstanceState Instance = instance;
        public readonly Player Preferred = preferred;
        public readonly SpawnedMonster Monster = monster;
        public readonly MonsterAttack Attack = attack;
        public readonly ushort ActorSkill = actorSkill;
        public readonly (ushort Id, ushort Action)? Active = active;
        public readonly double Duration = duration;
        public readonly double Radius = radius;
        public readonly int Cap = cap, HitRate = hitRate, DamagePct = damagePct, BaseInterval = baseInterval;
        public readonly uint Art = art;
        public readonly PriorityQueue<ushort, double> Blades = new();
        public readonly HashSet<ushort> SentTags = [];
        public double Spacing, NextHit, Wake = double.MaxValue, CounterEnd;
        public ushort NextTag;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryBladeVortexRun>> MercenaryBladeVortices = new();

    static void ReleaseMercenaryBladeVortex(Player player, uint actor, SpawnedMonster monster, MonsterAttack attack)
    {
        if (player.Instance is not { } instance) return;
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, MercenaryBladeVortexEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int cap = Get(Stat.MaximumNumberOfSpinningBlades);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => monster.Effects[key], Get);
        ushort row = BuffRows.Find("new_new_blade_vortex");
        if (cap <= 0 || duration <= 0 || row == 0 || attack.AreaRadius <= 0) return;

        var area = player.Area;
        double now = AreaTime(player);
        var runs = MercenaryBladeVortices.GetOrCreateValue(area);
        if (!runs.TryGetValue(actor, out var run) || !ReferenceEquals(run.Monster, monster) || run.Duration != duration)
        {
            if (run is not null) ClearMercenaryBladeVortex(area, actor, run);
            int interval = Get(Stat.BaseBladeVortexHitRateMs);
            var active = catalog.ActionHash(MercenaryBladeVortexEffect) is ushort action ? (attack.SkillId, action) : ((ushort, ushort)?)null;
            runs[actor] = run = new(instance, player, monster, attack.SkillId, active, duration,
                attack.AreaRadius, cap, Get(Stat.BladeVortexHitRatePlusPctPerBlade),
                Get(Stat.BladeVortexDamagePlusPctPerBladeFinal), interval > 0 ? interval : 600,
                (uint)Math.Max(0, catalog.ArtVariation(MercenaryBladeVortexEffect)), attack);
        }
        System.Diagnostics.Debug.Assert(attack.CorruptedBlood is not null);
        RemoveExpiredMercenaryBlades(area, actor, run, now);
        bool startsEmpty = run.Blades.Count == 0;
        if (startsEmpty) run.Spacing = 0;
        for (int i = 0; i < 1; i++)
        {
            while (run.Blades.Count >= run.Cap)
            {
                ushort dropped = run.Blades.Dequeue();
                if (run.SentTags.Remove(dropped)) area.Buffs.Clear(actor, row, actor, tag: dropped);
            }
            ushort tag = ++run.NextTag;
            if (tag == 0) tag = ++run.NextTag;
            run.Blades.Enqueue(tag, now + duration);
        }
        UpdateMercenaryBladeSpacing(run);
        if (startsEmpty)
        {
            run.NextHit = now + run.Spacing;
            if (catalog.EffectId(MercenaryBladeVortexEffect) == "BladeVortexAltX") run.NextHit = now;
        }
        SyncMercenaryBladeVortexBuffs(area, actor, run, now);
        ScheduleMercenaryBladeVortex(area, actor, run);
    }

    static void ScheduleMercenaryBladeVortex(GameArea area, uint actor, MercenaryBladeVortexRun run)
    {
        if (!run.Blades.TryPeek(out _, out double expiry)) return;
        double wake = Math.Min(expiry, run.NextHit);
        if (wake >= run.Wake) return;
        run.Wake = wake;
        double delay = Math.Max(0, wake - area.Time);
        MonsterAreaAfter(null, area, delay, async () =>
        {
            run.Wake = double.MaxValue;
            if (!MercenaryBladeVortices.TryGetValue(area, out var runs) || !ReferenceEquals(runs.GetValueOrDefault(actor), run)) return;
            if (!MonsterAreaAlive(area, actor, run.Monster) || !run.Monster.Hostile)
            {
                ClearMercenaryBladeVortex(area, actor, run);
                runs.Remove(actor);
                return;
            }
            var view = AreaViewer(run.Preferred, run.Instance, area);
            double now = view is not null ? AreaTime(view) : area.Time;
            int previous = run.Blades.Count;
            RemoveExpiredMercenaryBlades(area, actor, run, now);
            int count = run.Blades.Count;
            if (count == 0)
            {
                runs.Remove(actor);
                SyncMercenaryBladeVortexBuffs(area, actor, run, now);
                return;
            }
            if (count != previous) UpdateMercenaryBladeSpacing(run);
            SyncMercenaryBladeVortexBuffs(area, actor, run, now);
            if (now >= run.NextHit)
            {
                run.NextHit = now + run.Spacing;
                if (view is not null && !view.Paused && run.Radius > 0)
                {
                    ushort sequence = run.Monster.NextSequence();
                    var pulse = run.Attack;
                    double scale = Math.Max(0, 1 + (long)count * run.DamagePct / 100d);
                    pulse = pulse with { Damage = pulse.Damage.Scale(scale) };
                    double radius = run.Radius * run.Monster.Effects.AreaScaleFactor;
                    var at = run.Monster.Walk.Position(now);
                    bool Current() => MonsterAreaAlive(area, actor, run.Monster) && run.Monster.Hostile;
                    await Task.WhenAll(AreaPlayersIn(run.Instance, area).Select(peer => MonsterPeerAreaHit(peer, area, actor,
                        run.Monster, pulse, at, radius, sequence, current: Current)));
                }
            }
            if (runs.TryGetValue(actor, out var still) && ReferenceEquals(still, run))
                ScheduleMercenaryBladeVortex(area, actor, run);
        });
    }

    static void RemoveExpiredMercenaryBlades(GameArea area, uint actor, MercenaryBladeVortexRun run, double now)
    {
        ushort row = BuffRows.Find("new_new_blade_vortex");
        int before = run.Blades.Count;
        while (run.Blades.TryPeek(out _, out double expiry) && expiry <= now)
        {
            ushort dropped = run.Blades.Dequeue();
            if (row != 0 && run.SentTags.Remove(dropped)) area.Buffs.Clear(actor, row, actor, tag: dropped);
        }
        if (run.Blades.Count != before) SyncMercenaryBladeVortexBuffs(area, actor, run, now);
    }

    static void UpdateMercenaryBladeSpacing(MercenaryBladeVortexRun run)
    {
        double old = run.Spacing;
        double rate = Math.Max(.01, 1 + (long)run.Blades.Count * run.HitRate / 100d);
        run.Spacing = Math.Max(1.0 / ProjectileRuntime.QuantaPerSecond, run.BaseInterval / 1000d / rate);
        if (old != 0 && run.NextHit > 0 && old != run.Spacing) run.NextHit += (run.Spacing - old);
    }

    static void SyncMercenaryBladeVortexBuffs(GameArea area, uint actor, MercenaryBladeVortexRun run, double now)
    {
        ushort row = BuffRows.Find("new_new_blade_vortex"), counter = BuffRows.Find("blade_vortex_counter");
        int count = run.Blades.Count;
        area.Stats.Set(actor, Stat.CurrentNumberOfSpinningBlades, count);
        area.Stats.Set(actor, Stat.VirtualCurrentNumberOfSpinningBlades, count);
        if (count == 0)
        {
            if (row != 0)
                foreach (var tag in run.SentTags) area.Buffs.Clear(actor, row, actor, tag: tag);
            run.SentTags.Clear();
            if (counter != 0) area.Buffs.Clear(actor, counter, actor);
            run.CounterEnd = 0;
            return;
        }
        if (row != 0)
        {
            foreach (var item in run.Blades.UnorderedItems)
            {
                if (run.SentTags.Contains(item.Element)) continue;
                double left = item.Priority - now;
                if (left <= 0) continue;
                var buff = BuffRows.Spec(row, actor, null, left, item.Element) with
                {
                    SourceSkill = run.ActorSkill, ActiveSkill = run.Active, Stacks = 1, Values = [run.Art], List = [0],
                };
                if (area.Buffs.TrySet(actor, buff)) run.SentTags.Add(item.Element);
            }
        }
        if (counter == 0) return;
        double last = double.MinValue;
        foreach (var item in run.Blades.UnorderedItems) last = Math.Max(last, item.Priority);
        bool deadlineChanged = run.CounterEnd == 0 || last != run.CounterEnd;
        if (deadlineChanged) run.CounterEnd = last;
        double remaining = Math.Max(0, last - now);
        area.Buffs.Set(actor, BuffRows.Spec(counter, actor, null, remaining) with
        {
            SourceSkill = run.ActorSkill, ActiveSkill = run.Active, Stacks = (ushort)count,
            KeepInstance = !deadlineChanged,
        });
    }

    static void ClearMercenaryBladeVortex(GameArea area, uint actor, MercenaryBladeVortexRun run)
    {
        run.Blades.Clear();
        SyncMercenaryBladeVortexBuffs(area, actor, run, area.Time);
    }

    static void RemoveMercenaryBladeVorticesOnUnload()
    {
        foreach (var (area, runs) in MercenaryBladeVortices)
        {
            void Remove(GameArea world)
            {
                foreach (var (actor, run) in runs)
                {
                    run.Blades.Clear();
                    SyncMercenaryBladeVortexBuffs(world, actor, run, world.Time);
                }
                runs.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }

    public sealed partial class ProjectileSession
    {
        sealed class BladeVortexRun(ushort skill, SupportedGem source)
        {
            public readonly ushort Skill = skill;
            public readonly SupportedGem Source = source;
            public readonly PriorityQueue<ushort, long> Blades = new();
            public readonly HashSet<ushort> SentTags = [];
            public long NextHit, Spacing;
            public long Wake = long.MaxValue;
            public int Radius, HitRate, Damage, Critical, CritMultiplier, BaseInterval;
            public Func<bool> Current = null!;
            public Action<int, double, int, int> Hit = null!;
            // The buffs the client draws and counts (SyncBladeVortexBuffs).
            public uint Art;
            public ushort ActorSkill;
            public (ushort Id, ushort Action)? Active;
            public long CounterEnd;
        }

        readonly Dictionary<uint, BladeVortexRun> bladeVortices = [];
        ushort nextBladeVortexTag;

        readonly record struct BladeVortexPattern(int Cap, long Duration, int Radius, int HitRate,
            int Damage, int Critical, int CritMultiplier, int BaseInterval, int ExtraBladeChance, ushort Row);

        BladeVortexPattern? CaptureBladeVortex(SupportedGem source, IReadOnlyDictionary<uint, int> caster)
        {
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            int Caster(uint key) => caster.GetValueOrDefault(key);
            int cap = (int)Math.Clamp((long)Own(Stat.MaximumNumberOfSpinningBlades) + Caster(Stat.MaximumNumberOfSpinningBlades), 0, 256);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster,
                key => Own(key) + (key == SkillDurationModifiers.IncreasedDuration
                    ? Own(Stat.BladeVortexDurationPlusPct) + Caster(Stat.BladeVortexDurationPlusPct) : 0),
                DurationKinds(Player, source.Effect));
            ushort row = BuffRows.Find("new_new_blade_vortex");
            if (cap == 0 || duration <= 0 || row == 0) return null;

            var area = SkillAreaStats(Player, source.Stats, source.Effect, caster);
            int Get(uint stat) => area.GetValueOrDefault(stat);
            int baseRadius = Get(Stat.ActiveSkillBaseAreaOfEffectRadius);
            int radius = SkillArea.Radius(baseRadius > 0 ? baseRadius : 14,
                key => Get(key) + (key == Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal
                    ? Get(Stat.BladeVortexRadiusPlusPct) : 0), spell: true);
            int baseInterval = Own(Stat.BaseBladeVortexHitRateMs);
            return new(cap, ProjectileRuntime.Time(duration), radius,
                Combined(Stat.BladeVortexHitRatePlusPctPerBlade), Combined(Stat.BladeVortexDamagePlusPctPerBladeFinal),
                Combined(Stat.BladeVortexCriticalStrikeChancePlusPctPerBlade),
                Combined(Stat.CriticalStrikeMultiplierPlusPerBlade),
                baseInterval > 0 ? baseInterval : 600,
                Combined(Stat.BladeVortexAdditionalBladeChancePct), row);

            int Combined(uint stat) => ActorScale.Saturate((long)Own(stat) + Caster(stat));
        }

        int RollVortexBlades(BladeVortexPattern pattern) => RandomRolls.Chance(pattern.ExtraBladeChance, 100, AreaRng(Player)) ? 2 : 1;

        public void ReleaseBladeVortex(uint actor, ushort skill, int artVariation, SupportedGem source,
            IReadOnlyDictionary<uint, int> caster, Func<bool> current, Action<int, double, int, int> hit, int? actorEffect = null)
        {
            if (CaptureBladeVortex(source, caster) is { } pattern)
                ReleaseBladeVortex(actor, skill, artVariation, source, pattern, RollVortexBlades(pattern), current, hit, actorEffect);
        }

        internal bool BladeVortexAtCap(uint actor, int cap) =>
            cap > 0 && bladeVortices.TryGetValue(actor, out var run) && run.Blades.Count >= cap;

        internal void ReleaseSpectreBladeVortex(GolemState.Golem fighter, GolemState.Ability ability, double now)
        {
            int Own(uint key) => ability.Stats.GetValueOrDefault(key);
            var effects = fighter.Monster.Effects;
            int cap = Math.Clamp(Own(Stat.MaximumNumberOfSpinningBlades), 0, 256);
            ushort row = BuffRows.Find("new_new_blade_vortex");
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => effects[key], Own);
            if (cap == 0 || row == 0 || duration <= 0) return;
            int radius = (int)Math.Round(ability.Radius);
            int interval = Own(Stat.BaseBladeVortexHitRateMs);
            int gained = 1 + Math.Clamp(Own(Stat.SkillRepeatCount), 0, cap - 1);
            var pattern = new BladeVortexPattern(cap, ProjectileRuntime.Time(duration), radius,
                Own(Stat.BladeVortexHitRatePlusPctPerBlade), Own(Stat.BladeVortexDamagePlusPctPerBladeFinal),
                0, 0, interval > 0 ? interval : 600, 0, row);
            var source = SupportedSkill(Player, fighter.Source);
            Runtime.Schedule(Math.Max(Runtime.Now, ProjectileRuntime.Time(now)), () =>
            {
                if (!SpectreStrikeCurrent(fighter)) return;
                ReleaseBladeVortex(fighter.Id, ability.Skill, SkillsFor(Player).ArtVariation(ability.Effect), source, pattern,
                    gained, () => SpectreStrikeCurrent(fighter), (hitRadius, scale, _, _) =>
                    {
                        double at = ProjectileWorldTime(Player);
                        var centre = fighter.Monster.Walk.Position(at);
                        bool hit = false;
                        foreach (var (id, target) in Player.Area.MonstersNear(centre, hitRadius + BladeVortexSizeReach).ToArray())
                            if (BladeVortexReaches(Player, centre, hitRadius, id, target.Walk.Position(at)))
                                hit |= ResolveGolemHitLocked(Player, fighter, ability, id, target, at, scale, false);
                        if (hit) Enqueue(() => PublishMinionOutcomes(Player));
                    }, actorEffect: ability.Effect);
            });
        }

        long ReleaseBladeVortex(uint actor, ushort skill, int artVariation, SupportedGem source, BladeVortexPattern pattern,
            int gained, Func<bool> current, Action<int, double, int, int> hit, int? actorEffect = null)
        {
            ushort row = pattern.Row;
            if (!bladeVortices.TryGetValue(actor, out var run) || run.Skill != skill || !SameTriggerSource(run.Source, source))
            {
                ClearBladeVortex(actor, row);
                bladeVortices[actor] = run = new(skill, source);
            }

            run.Radius = pattern.Radius;
            run.HitRate = pattern.HitRate;
            run.Damage = pattern.Damage;
            run.Critical = pattern.Critical;
            run.CritMultiplier = pattern.CritMultiplier;
            run.BaseInterval = pattern.BaseInterval;
            run.Current = current;
            run.Hit = hit;

            RemoveExpiredBladeVortex(actor, run, row);
            bool startsEmpty = run.Blades.Count == 0;
            if (startsEmpty) run.Spacing = 0;
            ushort actorSkill = actor == Player.Id || actorEffect.HasValue ? skill : (ushort)0x4000;
            (ushort Id, ushort Action)? active = SkillsFor(Player).ActionHash(actorEffect ?? source.Effect) is ushort action
                ? (actorSkill, action) : null;
            long expiry = Runtime.Now + pattern.Duration;
            for (int i = 0; i < gained; i++)
            {
                while (run.Blades.Count >= pattern.Cap)
                {
                    ushort dropped = run.Blades.Dequeue();
                    if (run.SentTags.Remove(dropped)) Player.Area.Buffs.Clear(actor, row, actor, tag: dropped);
                }
                ushort tag = ++nextBladeVortexTag;
                if (tag == 0) tag = ++nextBladeVortexTag;
                run.Blades.Enqueue(tag, expiry);
            }
            run.Art = (uint)Math.Max(0, artVariation);
            run.ActorSkill = actorSkill;
            run.Active = active;
            SyncBladeVortexBuffs(actor, run);

            UpdateBladeVortexInterval(run);
            if (startsEmpty && SkillsFor(Player).EffectId(source.Effect) == "BladeVortexAltX")
                run.NextHit = Runtime.Now;
            ScheduleBladeVortex(actor, run, row);
            return expiry;
        }

        void SuspendBladeVortex((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            SupportedGem spell, (int X, int Y) from, (int X, int Y) aim,
            BladeVortexPattern pattern, SacrificeUse sacrifice, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension) return;
            int blades = RollVortexBlades(pattern);
            long increase = (long)Math.Min(blades, pattern.Cap) * pattern.Critical;
            if (CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos: 0, criticalIncrease: increase)
                is not { } snapshot) return;

            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (actor, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(actor), body);
                var saved = snapshot with
                {
                    Actor = actor,
                    Origin = from,
                    HitInputs = WithSuspendedChaos(snapshot.HitInputs, sacrifice.CapturedAddedChaos),
                };
                long expiry = ReleaseBladeVortex(actor, gem.Id, suspendedArt, spell, pattern, blades, Current,
                    (radius, scale, _, critMulti) => ReplayDelayedMirageHit(gem, saved, from, radius + BladeVortexSizeReach,
                        new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable), Current, 1, scale * suspension.More,
                        targetFilter: (id, at) => BladeVortexReaches(Player, from, radius, id, at),
                        extraCriticalMultiplier: critMulti));
                return Task.FromResult(expiry);
            }, art: suspendedArt);
        }

        void RemoveExpiredBladeVortex(uint actor, BladeVortexRun run, ushort row)
        {
            int before = run.Blades.Count;
            while (run.Blades.TryPeek(out _, out long expiry) && expiry <= Runtime.Now)
            {
                ushort dropped = run.Blades.Dequeue();
                if (run.SentTags.Remove(dropped)) Player.Area.Buffs.Clear(actor, row, actor, tag: dropped);
            }
            if (run.Blades.Count != before) SyncBladeVortexBuffs(actor, run);
        }

        void UpdateBladeVortexInterval(BladeVortexRun run)
        {
            long old = run.Spacing;
            double rate = Math.Max(.01, 1 + (long)run.Blades.Count * run.HitRate / 100d);
            run.Spacing = Math.Max(1, ProjectileRuntime.Time(run.BaseInterval / (1000 * rate)));
            if (old == 0) run.NextHit = Runtime.Now + run.Spacing;
            else if (run.NextHit > Runtime.Now && old != run.Spacing)
                run.NextHit = Runtime.Now + (long)Math.Ceiling((run.NextHit - Runtime.Now) * (double)run.Spacing / old);
        }

        void ScheduleBladeVortex(uint actor, BladeVortexRun run, ushort row)
        {
            if (!run.Blades.TryPeek(out _, out long expiry)) return;
            long wake = Math.Min(expiry, run.NextHit);
            if (wake >= run.Wake) return;
            run.Wake = wake;
            Runtime.Schedule(wake, () =>
            {
                if (!ReferenceEquals(bladeVortices.GetValueOrDefault(actor), run) || run.Wake != wake) return;
                run.Wake = long.MaxValue;
                if (!run.Current())
                {
                    ClearBladeVortex(actor, row);
                    return;
                }
                int previous = run.Blades.Count;
                RemoveExpiredBladeVortex(actor, run, row);
                int count = run.Blades.Count;
                if (count == 0)
                {
                    bladeVortices.Remove(actor);
                    return;
                }
                if (count != previous) UpdateBladeVortexInterval(run);
                if (Runtime.Now >= run.NextHit)
                {
                    run.NextHit = Runtime.Now + run.Spacing;
                    if (!Player.Paused && run.Radius > 0)
                        run.Hit(run.Radius, Math.Max(0, 1 + (long)count * run.Damage / 100d),
                            ActorScale.Saturate((long)count * run.Critical),
                            ActorScale.Saturate((long)count * run.CritMultiplier));
                }
                ScheduleBladeVortex(actor, run, row);
            });
        }

        bool DetonateBladeVortexBlade(uint actor, BladeVortexRun run, ushort tag, int retainChance)
        {
            if (!ReferenceEquals(bladeVortices.GetValueOrDefault(actor), run) || !run.Current()
                || !run.Blades.Remove(tag, out _, out long expiry)) return false;
            ushort row = BuffRows.Find("new_new_blade_vortex");
            bool unexpired = expiry > Runtime.Now;
            if (unexpired && retainChance > 0 && (retainChance >= 100 || AreaRng(Player).Next(100) < retainChance))
            {
                run.Blades.Enqueue(tag, expiry);
                return true;
            }
            if (run.SentTags.Remove(tag)) Player.Area.Buffs.Clear(actor, row, actor, tag: tag);
            SyncBladeVortexBuffs(actor, run);
            RemoveExpiredBladeVortex(actor, run, row);
            if (run.Blades.Count == 0)
                bladeVortices.Remove(actor);
            else
            {
                UpdateBladeVortexInterval(run);
                ScheduleBladeVortex(actor, run, row);
            }
            return unexpired;
        }

        void ClearBladeVortex(uint actor, ushort row)
        {
            if (!bladeVortices.Remove(actor, out var run)) return;
            run.Blades.Clear();
            SyncBladeVortexBuffs(actor, run);
        }

        // One new_new_blade_vortex instance per blade (distinct Tag, Stacks = 1, remaining duration): sending a single
        // stacked instance bunches every blade at one spot on the ring (verified live 2026-12-31). Each instance's
        // Values[0] is skill_art_variation; List[0] != 1 sizes the ring art to the vortex radius. blade_vortex_counter
        // is the single HUD icon: the total count and countdown to the last blade's end.
        void SyncBladeVortexBuffs(uint actor, BladeVortexRun run)
        {
            ushort row = BuffRows.Find("new_new_blade_vortex"), counter = BuffRows.Find("blade_vortex_counter");
            int count = run.Blades.Count;
            Player.Area.Stats.Set(actor, Stat.CurrentNumberOfSpinningBlades, count);
            Player.Area.Stats.Set(actor, Stat.VirtualCurrentNumberOfSpinningBlades, count);
            if (count == 0)
            {
                foreach (var tag in run.SentTags) Player.Area.Buffs.Clear(actor, row, actor, tag: tag);
                run.SentTags.Clear();
                if (counter != 0) Player.Area.Buffs.Clear(actor, counter, actor);
                run.CounterEnd = 0;
                return;
            }
            foreach (var item in run.Blades.UnorderedItems)
            {
                if (run.SentTags.Contains(item.Element)) continue;
                double left = (item.Priority - Runtime.Now) / (double)ProjectileRuntime.QuantaPerSecond;
                if (left <= 0) continue;
                var buff = BuffRows.Spec(row, actor, null, left, item.Element) with
                {
                    SourceSkill = run.ActorSkill, ActiveSkill = run.Active, Stacks = 1, Values = [run.Art], List = [0],
                };
                if (Player.Area.Buffs.TrySet(actor, buff)) run.SentTags.Add(item.Element);
            }
            if (counter == 0) return;
            long last = run.Blades.UnorderedItems.Max(b => b.Priority);
            bool deadlineChanged = run.CounterEnd == 0 || last != run.CounterEnd;
            if (deadlineChanged) run.CounterEnd = last;
            double remaining = Math.Max(0, (last - Runtime.Now) / (double)ProjectileRuntime.QuantaPerSecond);
            Player.Area.Buffs.Set(actor, BuffRows.Spec(counter, actor, null, remaining) with
            {
                SourceSkill = run.ActorSkill, ActiveSkill = run.Active, Stacks = (ushort)count,
                KeepInstance = !deadlineChanged,
            });
        }

        void ClearBladeVortices()
        {
            if (bladeVortices.Count == 0) return;
            ushort row = BuffRows.Find("new_new_blade_vortex");
            foreach (uint actor in bladeVortices.Keys.ToArray())
                ClearBladeVortex(actor, row);
        }
    }
}
