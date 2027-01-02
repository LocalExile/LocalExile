using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryBlightEffect = 5853;
    internal const int BlightBaseRadius = 26;
    internal const int MercenaryBlightPulses = 4;
    const ushort BlightBuffRow = 813; // new_blight has no per-record recovery values.
    static readonly RuleTable<GameArea, BlightArea> BlightMonsters = new();
    static readonly RuleTable<SpawnedMonster, BlightDebuff> BlightDebuffs = new();

    static async Task RunMercenaryBlight(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double interval, (int X, int Y) origin, (int X, int Y) aim)
    {
        var own = GolemData.Skill(SkillsFor(player), MercenaryBlightEffect, monster.Level).Stats;
        int Own(uint key) => own.GetValueOrDefault(key);
        var effects = monster.Effects;
        var merged = MergeSkillStats(effects.Stats, own);
        int Get(uint key) => merged.GetValueOrDefault(key);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => effects[key], Own);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), key => effects[key],
            Own, SkillDurationModifiers.Kinds.Secondary);
        int limit = Own(Stat.DisplayMaxBlightStacks);
        double radius = attack.AreaRadius * effects.AreaScaleFactor;
        var direction = ((long)aim.X - origin.X, (long)aim.Y - origin.Y);
        var area = player.Area;
        int increased = (int)Math.Round(DamageStats.GlobalDamageIncrease(Own) + Own(Stat.ChaosDamagePlusPct)
            + Own(Stat.DamageOverTimePlusPct) + Own(Stat.ChaosDamageOverTimePlusPct)
            + (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0 ? DamageStats.SpellIncrease(Get) : 0)
            + Get(Stat.DamageOverTimePlusPctWithSpells));
        double perMinuteRaw = effects.OverTime(Own(Stat.BaseChaosDamageToDealPerMinute), DamageType.Chaos, increased)
            * OverTimeDotCorrection(effects, DamageType.Chaos,
                (double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells));
        perMinuteRaw = new SkillDamageContext(SkillHitKind.Spell, merged)
            .OverTime(new(DamageType.Chaos, perMinuteRaw, duration)).DamagePerSecond;
        int perMinute = (int)Math.Clamp(Math.Round(perMinuteRaw), 0, int.MaxValue);
        var damage = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute };
        var noDamage = new Dictionary<uint, int>();
        var slow = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = Own(Stat.BaseMovementVelocityPlusPct), [Stat.IsHindered] = 1 };
        System.Diagnostics.Debug.Assert(duration > 0 && hinder > 0 && limit > 0);

        for (int pulse = 1; pulse <= MercenaryBlightPulses; pulse++)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, startedAt + pulse * interval)) return;
            double now = AreaTime(player);
            origin = monster.Walk.Position(now);
            var targets = AreaPlayers(player).Where(target => !target.Closed && !target.LeavingArea && !target.Paused
                && ReferenceEquals(target.Area, area) && monster.CanFight(target) && target.PlayerLife > 0
                && !InGracePeriod(target) && Covers(target.Walk.Position(now))).ToArray();
            foreach (var target in targets)
                if (target.PlayerUpdatesState is PlayerUpdatesState updates)
                    await AsPlayer(target, updates, () => Apply(target));

            // shortcut: cap the hostile AI's hold at four pulses or until its target leaves the cone.
            if (!Covers(player.Walk.Position(AreaTime(player)))) break;
        }

        await SendMonsterAction(player, id, monster, action, () =>
        {
            monster.BusyUntil = AreaTime(player) + player.LockstepActionTail;
            return InstanceProtocol.ChannelFinished(id, sequence);
        });

        bool Covers((int X, int Y) at) =>
            AimedPulseChannel.InFront(origin, direction, at) && Dist(origin, at) <= radius
            && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(origin, at, sight, 1));

        async Task Apply(Player target)
        {
            if (limit <= 0 || !ReferenceEquals(target.Area, area) || !MonsterActionCurrent(player, id, monster, action)) return;
            double now = AreaTime(target);
            bool casterHinder = false;
            if (DebuffsOf.TryGetValue(target, out var set))
                lock (set)
                    casterHinder = ReferenceEquals(set.GameArea, target.Area)
                        && set.Active.Any(debuff => debuff.Row == HinderedBuffRow
                            && debuff.Caster == id && debuff.Until > now);
            if (!casterHinder)
                await AddPlayerDebuff(target, HinderedBuffRow, id, slow, hinder, endsOnDeath: true);
            if (!ReferenceEquals(target.Area, area) || !MonsterActionCurrent(player, id, monster, action)) return;
            await ApplyPlayerDebuff(target, BlightBuffRow, id,
                MonsterDamageSuppressed(monster, AreaTime(player)) ? noDamage : damage,
                duration, holder: null, stackLimit: limit);
        }
    }

    static void PresentPlayerBlight(Player player, PlayerDebuffSet set, double now)
    {
        lock (set.BuffCommitGate)
        {
            GameArea? area;
            uint? clearPrevious = null;
            uint keepCaster = 0;
            int count = 0;
            lock (set)
            {
                area = set.GameArea;
                if (area is null || !ReferenceEquals(area, player.Area)) return;
                foreach (var layer in set.Active)
                    if (layer.Row == BlightBuffRow && layer.Until > now)
                    {
                        if (count == 0) keepCaster = layer.Caster;
                        count++;
                    }
                if (count > 0)
                {
                    if (set.BlightShownSource is uint previous && previous != keepCaster)
                        clearPrevious = previous;
                    set.BlightShownSource = keepCaster;
                }
                else if (set.BlightShownSource is uint previous)
                {
                    clearPrevious = previous;
                    set.BlightShownSource = null;
                }
            }
            if (clearPrevious is uint oldCaster)
                area.Buffs.Clear(player.Id, BlightBuffRow, oldCaster);
            if (count > 0)
                area.Buffs.Keep(player.Id, new(BlightBuffRow, keepCaster, Stacks: (ushort)count));
        }
    }

    sealed class BlightArea
    {
        public readonly Dictionary<uint, SpawnedMonster> Monsters = [];
        public readonly List<KeyValuePair<uint, SpawnedMonster>> Tick = [];
    }

    sealed record BlightCast(Player Caster, double Dps, int Limit, bool Spreads, int ShieldedEnemyMore = 0, uint SourceId = 0)
    {
        public double DamagePerSecond(bool shielded) =>
            shielded ? Dps * Math.Max(0, 1 + ShieldedEnemyMore / 100d) : Dps;
    }
    readonly record struct BlightLayer(BlightCast Cast, double Until);
    sealed class BlightDebuff(double now)
    {
        public readonly List<BlightLayer> Layers = [];
        public double From = now;
        public double HinderFrom, HinderUntil;
        public int Slow, Regeneration, ShownCount;
        public double VaalHinderUntil;
        public int VaalSlow, VaalChaosTaken;
        public uint ShownSource;
        public PendingDotDamage Damage;

        public void Accrue(SpawnedMonster monster, double now)
        {
            if (now <= From) return;
            bool shielded = HasMonsterEnergyShield(monster);
            while (From < now && Layers.Count > 0)
            {
                double end = VaalHinderUntil > From ? Math.Min(now, VaalHinderUntil) : now;
                double total = 0, strongest = 0;
                Player? caster = null;
                for (int i = Layers.Count - 1; i >= 0; i--)
                {
                    var layer = Layers[i];
                    if (layer.Until <= From) continue;
                    end = Math.Min(end, layer.Until);
                    double dps = layer.Cast.DamagePerSecond(shielded);
                    if (dps <= 0) continue;
                    total += dps;
                    if (dps <= strongest) continue;
                    strongest = dps;
                    caster = layer.Cast.Caster;
                }
                if (total > 0)
                    Damage.Accrue(monster, From, end, DamageType.Chaos, total, caster);
                From = end;
            }
            From = now;
            for (int i = Layers.Count - 1; i >= 0; i--)
                if (Layers[i].Until <= now) Layers.RemoveAt(i);
        }

        public void Add(BlightLayer layer, SpawnedMonster monster)
        {
            int count = 0, replace = -1;
            bool shielded = HasMonsterEnergyShield(monster);
            double weakest = 0;
            for (int i = 0; i < Layers.Count; i++)
            {
                var current = Layers[i];
                if (ReferenceEquals(current.Cast, layer.Cast)) return;
                if (current.Cast.Spreads != layer.Cast.Spreads) continue;
                count++;
                double dps = current.Cast.DamagePerSecond(shielded);
                if (replace < 0 || dps < weakest || dps == weakest && current.Until < Layers[replace].Until)
                {
                    replace = i;
                    weakest = dps;
                }
            }
            double incoming = layer.Cast.DamagePerSecond(shielded);
            if (count < layer.Cast.Limit) Layers.Add(layer);
            else if (replace >= 0 && (incoming > weakest || incoming == weakest && layer.Until > Layers[replace].Until))
                Layers[replace] = layer;
        }
    }

    static bool IsBlightChannel(string? effect) => effect is "Blight" or "BlightAltX" or "BlightAltY" or "BlightRoyale";
    static bool HasBlightDamage(GameArea area) =>
        BlightMonsters.TryGetValue(area, out var monsters) && monsters.Monsters.Count != 0;

    static (double Until, int Slow) BlightHinder(SpawnedMonster monster, double now)
    {
        if (!BlightDebuffs.TryGetValue(monster, out var state)) return default;
        int slow = state.HinderUntil > now ? state.Slow : 0;
        int vaal = state.VaalHinderUntil > now ? state.VaalSlow : 0;
        return (Math.Max(slow == 0 ? 0 : state.HinderUntil, vaal == 0 ? 0 : state.VaalHinderUntil),
            Math.Max(slow, vaal));
    }

    static int VaalBlightChaosTaken(SpawnedMonster monster, double now) =>
        BlightDebuffs.TryGetValue(monster, out var state) && state.VaalHinderUntil > now ? state.VaalChaosTaken : 0;

    internal static void ScheduleVaalBlight(Player player, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, int castMs, double startedAt, VaalUseReservation vaalUse, Func<bool> current)
    {
        double spellAreaRelease = Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
        using var mutation = ProjectileMutation(player, advance: false);
        var source = SupportedSkill(player, gem.Id);
        double contact = startedAt + castMs / 1000d * spellAreaRelease;
        ProjectilesFor(player).ScheduleVaalBlight(gem.Id, source, aim, contact,
            () => current() && player.ActionInterruptionGeneration == vaalUse.RecoveryGeneration,
            () => CharacterPlayerStats(player), vaalUse.PactDamageMore,
            () => SpellCentre(player, source.Effect, player.Walk.Position(ProjectileWorldTime(player)), aim));
    }

    static double BlightRegenerationFactor(SpawnedMonster monster, double from, double to)
    {
        if (!BlightDebuffs.TryGetValue(monster, out var state) || state.Regeneration == 0 || to <= from) return 1;
        double overlap = Math.Max(0, Math.Min(to, state.HinderUntil) - Math.Max(from, state.HinderFrom));
        return 1 + overlap / (to - from) * Math.Clamp(state.Regeneration / 100d, -1, 0);
    }

    static BlightDebuff BlightOn(GameArea area, uint id, SpawnedMonster monster, double now)
    {
        BlightMonsters.GetOrCreateValue(area).Monsters[id] = monster;
        return BlightDebuffs.GetValue(monster, _ => new(now));
    }

    static void SpreadingRotLocked(SpawnedMonster target, Player caster, Func<uint, int> get, double now)
    {
        int ms = get(Stat.BlightTertiarySkillEffectDuration);
        if (ms > 0) ApplyWitherStacksLocked(target, 1, WitherDurationSeconds(ms / 1000d, get), get, now, caster.Id,
            random: null, applyResistances: true, reflectTo: caster);
    }

    static void PulseBlight(Player player, AimedPulseChannel channel, int effect, int action, double elapsed, double pact)
    {
        string? effectId = SkillsFor(player).EffectId(effect);
        var own = SupportedSkill(player, channel.Skill).Stats;
        var caster = CharacterPlayerStats(player);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => caster.GetValueOrDefault(k);
        int Get(uint k) => Own(k) + Player(k);
        int baseRadius = effectId == "BlightAltX" ? 28 : BlightBaseRadius;
        int radius = SkillRadius(player, baseRadius, own, spell: true, effect, caster);
        int maximum = Own(Stat.DisplayMaxBlightStacks);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Player,
            key => key == SkillDurationModifiers.IncreasedDuration
                ? ActorScale.Saturate((long)Own(key) + Get(Stat.BlightSecondarySkillEffectDurationPlusPct)) : Own(key),
            SkillDurationModifiers.Kinds.Secondary);
        if (maximum <= 0 || seconds <= 0 || radius <= 0) return;

        double dps = BlightDamage(Own, caster, seconds, pact
            * FocusedChannelMore(elapsed, Own(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct)));
        int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
        int regeneration = Get(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct);

        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            if (!ChannelCurrent(player, channel.Skill, action, channel.Generation) || PlayerActionBlocked(player, now, now))
                return;
            var cast = new BlightCast(player, dps, maximum, effectId == "BlightAltX", ShieldedEnemyChaosMore(Get));
            var origin = player.Walk.Position(now);
            var direction = channel.DirectionFrom(origin);
            foreach (var (id, monster) in player.Area.MonstersNear(origin, radius))
            {
                if (monster is not { Hostile: true, Dead: false, Invulnerable: false, Life: > 0, OwnerId: null, WorldHidden: false }
                    || ArenaHazards.Untargetable(player, monster)) continue;
                var at = monster.Walk.Position(now);
                if (!AimedPulseChannel.InFront(origin, direction, at) || Dist(origin, at) > radius) continue;
                SpreadingRotLocked(monster, player, Get, now);
                var state = BlightOn(player.Area, id, monster, now);
                state.Accrue(monster, now);
                double rate = Math.Max(.25, monster.RecipientDebuffRate);
                if (state.Layers.Count == 0 && state.HinderUntil <= now)
                    ApplyBlightHinderLocked(monster, state, slow, hinder / rate, regeneration, Get(Stat.HinderEnemyChaosDamageTakenPlusPct)
                        + Get(Stat.BlightHinderEnemyChaosDamageTakenPlusPct), now);
                state.Add(new(cast, now + seconds / rate), monster);
                PresentBlight(player.Area, id, state);
                if (ServerTrace.Skills)
                    Console.WriteLine($"[gateway] {effectId} pulse target 0x{id:x} layers={state.Layers.Count} " +
                        $"dps={dps:F2} duration={seconds / rate:F2} hinderUntil={state.HinderUntil:F3} now={now:F3}");
            }
        }
    }

    static double BlightDamage(Func<uint, int> own, IReadOnlyDictionary<uint, int> caster, double seconds, double more)
    {
        int Get(uint key) => own(key) + caster.GetValueOrDefault(key);
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.ChaosDamagePlusPct) + Get(Stat.AreaDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        if (own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
        {
            increased += DamageStats.SpellIncrease(Get);
            more *= PlayerHitDamage.SpellDamageMore(caster.GetValueOrDefault, DamageTypeHistory.Chaos);
            if (caster.GetValueOrDefault(Stat.HasArcaneSurge) != 0)
                more *= Math.Max(0, 1 + own(Stat.SupportArcaneSurgeSpellDamagePlusPctFinalWhileYouHaveArcaneSurge) / 100d);
        }
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d;
        foreach (uint stat in ChaosAreaDotSupportMore)
            more *= Math.Max(0, 1 + own(stat) / 100d);
        double dps = DamageStats.ProhibitedOverTime(DamageType.Chaos, Get) ? 0
            : own(Stat.BaseChaosDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100d) * Math.Max(0, multiplier) * more
                * Game.SupportedDotMore(DamageType.Chaos, Get);
        return new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Chaos, dps, seconds),
            channellingSpellModifiers: own(Stat.SpellDamageModifiersApplyToSkillDot) != 0).DamagePerSecond;
    }

    static void PulseSpectreBlight(Player player, GolemState.Golem fighter, GolemState.Action action, double now)
    {
        var ability = action.Ability;
        var effects = fighter.Monster.Effects;
        int Own(uint key) => GolemStat(ability.Stats, key);
        int Get(uint key) => effects[key];
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Get, Own);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Get, Own,
            SkillDurationModifiers.Kinds.Secondary);
        int limit = Own(Stat.DisplayMaxBlightStacks);
        if (seconds <= 0 || limit <= 0) return;
        var (_, unitDps, increase) = MinionHazardDamage(player, fighter, now,
            Own(Stat.BaseChaosDamageToDealPerMinute) / 60d, area: true);
        double increased = (double)increase + Get(Stat.ChaosDamagePlusPct) + Get(Stat.DamageOverTimePlusPct)
            + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0) increased += DamageStats.SpellIncrease(Get);
        double more = ChaosAreaDotSupportMore.Aggregate(1d, (factor, key) => factor * Math.Max(0, 1 + Get(key) / 100d));
        double dps = DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)
            || DamageStats.ProhibitedOverTime(DamageType.Chaos, Own) ? 0
            : unitDps * Math.Max(0, 1 + increased / 100d)
                * Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                    + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d)
                * more * DoedreSewers.MinionDamageFactor(player) * MapMinionDamageFactor(player);
        int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
        ApplyActorBlightPulse(player, fighter.Monster, action.Aim, ability.Radius, dps, limit, seconds, slow, hinder, now);
    }

    public static void ApplyActorBlightPulse(Player player, SpawnedMonster caster, (int X, int Y) aim,
        double radius, double dps, int limit, double seconds, int slow, double hinder, double now)
    {
        var cast = new BlightCast(player, dps, limit, Spreads: false, SourceId: caster.ObjectId);
        var origin = caster.Walk.Position(now);
        var direction = new AimedPulseChannel(0, caster.ActionGeneration, aim).DirectionFrom(origin);
        foreach (var (id, enemy) in player.Area.MonstersNear(origin, radius))
        {
            if (enemy is not { Hostile: true, Dead: false, Invulnerable: false, Life: > 0, OwnerId: null, WorldHidden: false }
                || ArenaHazards.Untargetable(player, enemy)) continue;
            var at = enemy.Walk.Position(now);
            if (!AimedPulseChannel.InFront(origin, direction, at) || Dist(origin, at) > radius) continue;
            var state = BlightOn(player.Area, id, enemy, now);
            state.Accrue(enemy, now);
            double rate = Math.Max(.25, enemy.RecipientDebuffRate);
            if (state.Layers.Count == 0 && state.HinderUntil <= now)
                ApplyBlightHinderLocked(enemy, state, slow, hinder / rate, 0, 0, now);
            state.Add(new(cast, now + seconds / rate), enemy);
            PresentBlight(player.Area, id, state);
        }
    }

    static void ApplyBlightHinderLocked(SpawnedMonster monster, BlightDebuff state, int slow, double duration,
        int regeneration, int chaosTaken, double now)
    {
        if (slow <= 0 || duration <= 0 || monster.Effects[Stat.ImmuneToHinder] != 0
            || monster.Effects[Stat.YouCannotBeHindered] != 0) return;
        int applied = Math.Clamp((int)Math.Round(slow * (1 + monster.Effects[Stat.HinderEffectOnSelfPlusPct] / 100d)), 0, 100);
        if (applied <= 0) return;
        bool active = state.HinderUntil > now;
        state.Slow = active ? Math.Max(state.Slow, applied) : applied;
        state.HinderFrom = now;
        state.HinderUntil = Math.Max(state.HinderUntil, now + duration);
        state.Regeneration = active ? Math.Min(state.Regeneration, regeneration) : regeneration;
        RecordHinderChaosTakenLocked(monster, now, duration, chaosTaken);
        monster.PresentationChanged?.Invoke();
    }

    static void SpreadBlightLocked(GameArea area, SpawnedMonster source, uint targetId, SpawnedMonster target, double now)
    {
        if (!BlightDebuffs.TryGetValue(source, out var origin)) return;
        BlightDebuff? recipient = null;
        foreach (var layer in origin.Layers)
        {
            if (!layer.Cast.Spreads || layer.Until <= now) continue;
            if (recipient is null)
            {
                recipient = BlightOn(area, targetId, target, now);
                recipient.Accrue(target, now);
            }
            double until = RecipientEffectTime.RetimedDeadline(layer.Until, now,
                source.RecipientDebuffRate, target.RecipientDebuffRate);
            recipient.Add(layer with { Until = until }, target);
        }
        if (recipient is not null) PresentBlight(area, targetId, recipient);
    }

    static void PresentBlight(GameArea area, uint id, BlightDebuff state, bool living = true)
    {
        int count = living ? state.Layers.Count : 0;
        if (count == state.ShownCount) return;
        if (count == 0) area.Buffs.Clear(id, BlightBuffRow, state.ShownSource);
        else
        {
            if (state.ShownCount == 0)
            {
                var cast = state.Layers[0].Cast;
                state.ShownSource = cast.SourceId != 0 ? cast.SourceId : cast.Caster.Id;
            }
            area.Buffs.Set(id, new(BlightBuffRow, state.ShownSource, Stacks: (ushort)count, KeepInstance: true));
        }
        state.ShownCount = count;
    }

    static void RetimeBlight(SpawnedMonster monster, double now, double oldRate, double rate)
    {
        if (!BlightDebuffs.TryGetValue(monster, out var state)) return;
        state.Accrue(monster, now);
        double scale = Math.Max(.25, oldRate) / Math.Max(.25, rate);
        for (int i = 0; i < state.Layers.Count; i++)
        {
            var layer = state.Layers[i];
            state.Layers[i] = layer with { Until = now + (layer.Until - now) * scale };
        }
        if (state.HinderUntil > now) state.HinderUntil = now + (state.HinderUntil - now) * scale;
        if (state.VaalHinderUntil > now) state.VaalHinderUntil = now + (state.VaalHinderUntil - now) * scale;
    }
}
