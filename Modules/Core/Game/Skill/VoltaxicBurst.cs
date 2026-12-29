using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal static bool IsVoltaxicBurst(string? effect) =>
        effect is "VoltaxicBurst" or "VoltaxicBurstAltX" or "VoltaxicBurstAltY";

    const int MercenaryVoltaxicBurstEffect = 11977;
    public const string VoltaxicBurstAo = "Metadata/Effects/Spells/void_burst/explosion.ao";
    public const double VoltaxicBurstArtSeconds = 1.5;
    const double VoltaxicBurstDebuffSeconds = 0.5;
    const int VoltaxicBurstBaseRadius = 26;

    sealed class VoltaxicBurstActorState
    {
        public readonly HashSet<ulong> CastIds = [];
        public long LastExpiry;
    }

    sealed class VoltaxicBurstPlayerState
    {
        public readonly Lock Gate = new();
        public readonly Dictionary<uint, VoltaxicBurstActorState> Actors = [];
        public GameArea? Area;
        public long NextCastId;
    }

    public sealed record VoltaxicBurstMark(ProjectileSession Owner, double Until, int Radius, int LifePercent,
        IReadOnlyDictionary<uint, int> Stats, IReadOnlyList<GemSupports.Applied> Supports, double DamageMore = 1,
        ushort SkillId = 0, int Effect = -1, int BaseCriticalChance = 0, bool PlayerOwned = true)
    {
        public Action<VoltaxicBurstDeath, double>? CompanionBlast { get; init; }
        // Kept from the hit: the gem's socket setup may differ by the time the enemy dies.
        public bool FromTotem { get; init; }
    }

    public sealed record VoltaxicBurstDeath(VoltaxicBurstMark Mark, uint Entity, SpawnedMonster Corpse,
        (int X, int Y) At, long Time);

    static readonly Store<Player, VoltaxicBurstPlayerState> VoltaxicBursts = new();
    static readonly RuleTable<SpawnedMonster, VoltaxicBurstMark> VoltaxicBurstMarks = new();

    public static double VoltaxicBurstDelaySeconds(Player player, int effect, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> caster)
    {
        int baseDurationMs = own.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        return SkillDurationModifiers.Seconds(baseDurationMs > 0 ? baseDurationMs : 2500,
            caster.GetValueOrDefault, own.GetValueOrDefault, DurationKinds(player, effect));
    }

    static bool VoltaxicBurstTargetsCursor(IReadOnlyDictionary<uint, int> caster) =>
        caster.GetValueOrDefault(Stat.DischargeAndVoltaxicBurstNovaSpellsCastAtTargetLocation) != 0
        || caster.GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0;

    public static int VoltaxicBurstRadius(Player player, int effect, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> caster, bool playerCaster = true)
    {
        int baseRadius = own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
        int basis = baseRadius > 0 ? baseRadius : VoltaxicBurstBaseRadius;
        return playerCaster
            ? SkillRadius(player, basis, own, spell: true, effect, caster)
            : NonPlayerSkillRadius(player, basis, own, spell: true, effect, caster);
    }

    public static double VoltaxicBurstStackMore(int waitingStacks, IReadOnlyDictionary<uint, int> own) =>
        StackMultiplier(waitingStacks, own.GetValueOrDefault(Stat.VoltaxicBurstHitAndAilmentDamagePlusPctFinalPerStack));

    static double StackMultiplier(int waitingStacks, double pct) => 1 + Math.Max(0, waitingStacks) * Math.Max(0, pct) / 100d;

    static double VoltaxicBurstStackMore(Player player, int waitingStacks, int effect, int quality, IReadOnlyDictionary<uint, int> own)
    {
        if (waitingStacks <= 0) return 1;
        const uint stat = Stat.VoltaxicBurstHitAndAilmentDamagePlusPctFinalPerStack;
        double perStackPct = own.GetValueOrDefault(stat) + SkillsFor(player).FractionalQualityStat(effect, quality, stat);
        return StackMultiplier(waitingStacks, perStackPct);
    }

    public static ulong RegisterVoltaxicBurstCast(Player player, uint actorId, ushort skillId, int effect,
        long nowQuanta, long dueQuanta, bool syncClient) =>
        RegisterVoltaxicBurstCast(player, actorId, skillId, effect, nowQuanta, dueQuanta, syncClient, nativeSkill: false);

    public static ulong RegisterVoltaxicBurstCast(Player player, uint actorId, ushort skillId, int effect,
        long nowQuanta, long dueQuanta, bool syncClient, bool nativeSkill)
    {
        var state = VoltaxicBursts.GetOrCreateValue(player);
        ulong castId;
        int count;
        long lastExpiry;
        lock (state.Gate)
        {
            if (!ReferenceEquals(state.Area, player.Area))
            {
                state.Area = player.Area;
                state.Actors.Clear();
            }
            if (!state.Actors.TryGetValue(actorId, out var actor))
                state.Actors[actorId] = actor = new();
            castId = (ulong)Interlocked.Increment(ref state.NextCastId);
            actor.CastIds.Add(castId);
            if (dueQuanta > actor.LastExpiry) actor.LastExpiry = dueQuanta;
            count = actor.CastIds.Count;
            lastExpiry = actor.LastExpiry;
        }
        SyncVoltaxicBurstBuff(player, actorId, skillId, effect, count, lastExpiry, nowQuanta, syncClient, nativeSkill);
        return castId;
    }

    public static bool TryConsumeVoltaxicBurstCast(Player player, uint actorId, ushort skillId, int effect, ulong castId,
        long nowQuanta, bool syncClient, out int remainingStacks) =>
        TryConsumeVoltaxicBurstCast(player, actorId, skillId, effect, castId, nowQuanta, syncClient, out remainingStacks,
            nativeSkill: false);

    public static bool TryConsumeVoltaxicBurstCast(Player player, uint actorId, ushort skillId, int effect, ulong castId,
        long nowQuanta, bool syncClient, out int remainingStacks, bool nativeSkill)
    {
        remainingStacks = 0;
        if (!VoltaxicBursts.TryGetValue(player, out var state)) return false;
        long lastExpiry;
        lock (state.Gate)
        {
            if (!ReferenceEquals(state.Area, player.Area)) return false;
            if (!state.Actors.TryGetValue(actorId, out var actor) || !actor.CastIds.Remove(castId))
                return false;
            remainingStacks = actor.CastIds.Count;
            lastExpiry = actor.LastExpiry;
            if (remainingStacks == 0) state.Actors.Remove(actorId);
        }
        SyncVoltaxicBurstBuff(player, actorId, skillId, effect, remainingStacks, lastExpiry, nowQuanta, syncClient, nativeSkill);
        return true;
    }

    static void SyncVoltaxicBurstBuff(Player player, uint actorId, ushort skillId, int effect,
        int count, long lastExpiry, long nowQuanta, bool syncClient, bool nativeSkill)
    {
        if (!syncClient || player.Closed || player.LeavingArea) return;
        player.Area.Stats.Set(actorId, Stat.VoltaxicBurstStackCount, count);
        ushort row = BuffRows.Find("voidburst_delayed_explosion");
        if (row == 0) return;
        if (count == 0)
        {
            player.Area.Buffs.Clear(actorId, row, actorId);
            return;
        }
        ushort sourceSkill = nativeSkill || actorId == player.Id ? skillId : (ushort)0x4000;
        (ushort Id, ushort Action)? active = SkillsFor(player).ActionHash(effect) is ushort action
            ? (sourceSkill, action) : null;
        double remaining = Math.Max(0, (lastExpiry - nowQuanta) / (double)ProjectileRuntime.QuantaPerSecond);
        player.Area.Buffs.Set(actorId, BuffRows.Spec(row, actorId, null, remaining) with
        {
            SourceSkill = sourceSkill,
            ActiveSkill = active,
            Stacks = (ushort)Math.Min(count, ushort.MaxValue),
        });
    }

    /// <summary>Clears waiting Voltaxic Burst casts and buff state for one actor (e.g. a mercenary companion).</summary>
    public static void ClearVoltaxicBurstActor(Player player, uint actorId)
    {
        if (!VoltaxicBursts.TryGetValue(player, out var state)) return;
        bool removed = false;
        lock (state.Gate)
        {
            if (ReferenceEquals(state.Area, player.Area))
                removed = state.Actors.Remove(actorId);
        }
        if (!removed) return;
        player.Area.Stats.Set(actorId, Stat.VoltaxicBurstStackCount, 0);
        ushort row = BuffRows.Find("voidburst_delayed_explosion");
        if (row != 0) player.Area.Buffs.Clear(actorId, row, actorId);
    }

    /// <summary>Clears waiting Voltaxic Burst casts and buff state when leaving an area.</summary>
    internal static void EndAreaVoltaxicBurst(Player player)
    {
        if (!VoltaxicBursts.TryGetValue(player, out var state)) return;
        uint[]? actorIds = null;
        GameArea? area;
        lock (state.Gate)
        {
            area = state.Area;
            if (ReferenceEquals(area, player.Area) && state.Actors.Count > 0)
                actorIds = [.. state.Actors.Keys];
            state.Actors.Clear();
            state.Area = null;
        }
        VoltaxicBursts.Remove(player);
        if (actorIds is not null && area is not null)
        {
            ushort row = BuffRows.Find("voidburst_delayed_explosion");
            foreach (uint actorId in actorIds)
            {
                area.Stats.Set(actorId, Stat.VoltaxicBurstStackCount, 0);
                if (row != 0) area.Buffs.Clear(actorId, row, actorId);
            }
        }
    }

    public static void MarkVoltaxicBurstHit(Player player, uint monsterId, ushort skillId, int effect, IReadOnlyDictionary<uint, int> own,
        IReadOnlyList<GemSupports.Applied> supports, double now, int radius, double damageMore = 1, bool playerOwned = true,
        Action<VoltaxicBurstDeath, double>? companionBlast = null) =>
        AddVoltaxicBurstMark(player, monsterId, skillId, effect, own, supports, now, radius, damageMore, playerOwned,
            companionBlast, fromTotem: false);

    static void AddVoltaxicBurstMark(Player player, uint monsterId, ushort skillId, int effect,
        IReadOnlyDictionary<uint, int> own,
        IReadOnlyList<GemSupports.Applied> supports, double now, int radius, double damageMore, bool playerOwned,
        Action<VoltaxicBurstDeath, double>? companionBlast, bool fromTotem)
    {
        int percent = own.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePctLightning);
        if (percent <= 0 || !player.Area.Monsters.TryGetValue(monsterId, out var monster)) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        var supported = skillId == 0 ? null : SupportedSkill(player, skillId);
        int baseCrit = effect >= 0 ? SkillsFor(player).SpellCritChance(effect, supported?.Level ?? 1) ?? 0 : 0;
        VoltaxicBurstMarks.AddOrUpdate(monster, new(session, now + VoltaxicBurstDebuffSeconds, radius, percent, own, supports,
            damageMore, skillId, effect, baseCrit, playerOwned)
        {
            CompanionBlast = companionBlast,
            FromTotem = fromTotem,
        });
        if (companionBlast is not null && monster.Dead) QueueVoltaxicBurstDeath(monsterId, monster, now, session);
    }

    /// <summary>Queues Voltaxic Burst's corpse explosion when an enemy killed by or shortly after its hit dies.</summary>
    internal static void QueueVoltaxicBurstDeath(uint id, SpawnedMonster monster, double now, ProjectileSession? current = null)
    {
        if (!VoltaxicBurstMarks.TryGetValue(monster, out var mark) || !VoltaxicBurstMarks.Remove(monster)) return;
        var owner = mark.Owner;
        if (!owner.Active || now > mark.Until) return;
        var death = new VoltaxicBurstDeath(mark, id, monster, monster.Walk.Position(now), ProjectileRuntime.Time(now));
        if (ReferenceEquals(current, owner))
            owner.ScheduleVoltaxicBurstDeath(death);
        else
            owner.EnqueueLater(() =>
            {
                if (!owner.Active) return Task.CompletedTask;
                using (ProjectileMutation(owner.Player, advance: false))
                    owner.ReleaseVoltaxicBurstCorpseNow(death);
                return Task.CompletedTask;
            });
    }

    public sealed partial class ProjectileSession
    {
        internal void ScheduleVoltaxicBurst((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster,
            SkillCriticalRoll? critical, SacrificeUse sacrifice, Func<bool> current, ushort sequence, int repeat,
            double damageMore, SpawnedMonster? brandedTarget, double beidatMore, (int X, int Y)? triggeredOrigin)
        {
            if (!Active || !current()) return;
            double delay = VoltaxicBurstDelaySeconds(Player, gem.Effect, own, caster);
            long due = Runtime.Now + ProjectileRuntime.Time(delay);
            ulong castId = RegisterVoltaxicBurstCast(Player, Player.Id, gem.Id, gem.Effect, Runtime.Now, due, syncClient: true);
            Runtime.Schedule(due, () =>
            {
                if (!TryConsumeVoltaxicBurstCast(Player, Player.Id, gem.Id, gem.Effect, castId, Runtime.Now,
                        syncClient: true, out int remainingStacks))
                    return;
                if (!Active || !current()) return;
                var liveCaster = CharacterPlayerStats(Player);
                var liveSource = SupportedSkill(Player, gem.Id);
                double now = ProjectileWorldTime(Player);
                var centre = VoltaxicBurstTargetsCursor(liveCaster) ? aim : Player.Walk.Position(now);
                int RepeatAreaStat(uint stat) => liveSource.Stats.GetValueOrDefault(stat)
                    + (stat == Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct ? liveCaster.GetValueOrDefault(stat) : 0);
                int repeatArea = RepeatSpellAreaIncrease(RepeatAreaStat, repeat, repeat == SpellRepeats(Player, gem.Id, gem.Effect));
                IReadOnlyDictionary<uint, int> areaStats = liveSource.Stats;
                if (repeatArea != 0)
                    areaStats = new Dictionary<uint, int>(areaStats)
                    { [SkillArea.BaseIncreased] = ActorScale.Saturate((long)areaStats.GetValueOrDefault(SkillArea.BaseIncreased) + repeatArea) };
                int radius = VoltaxicBurstRadius(Player, gem.Effect, areaStats, liveCaster);
                double stackMore = VoltaxicBurstStackMore(remainingStacks, liveSource.Stats);
                if (triggeredOrigin is { } origin && !VoltaxicBurstTargetsCursor(liveCaster)) centre = origin;
                if (remainingStacks > 0 && liveSource.Quality > 0)
                    stackMore = VoltaxicBurstStackMore(Player, remainingStacks, liveSource.Effect, liveSource.Quality, liveSource.Stats);
                Effect(centre.X, centre.Y, VoltaxicBurstAo, ProjectileRuntime.Time(VoltaxicBurstArtSeconds), radius);
                Enqueue(() => AreaSkillHitForUse(null, Player, gem.Id, gem, centre, centre, immediate: true,
                    sequence: sequence, repeat: repeat, damageMore: damageMore, radiusOverride: radius,
                    criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: current, brandedTarget: brandedTarget,
                    hitAndAilmentMore: beidatMore * stackMore,
                    onHit: id => MarkVoltaxicBurstHit(Player, id, gem.Id, gem.Effect, liveSource.Stats, liveSource.Supports,
                        ProjectileWorldTime(Player), radius)));
            });
        }

        internal void ReleaseMercenaryVoltaxicBurst(uint id, SpawnedMonster source, MonsterAttack attack, ushort sequence)
        {
            var own = GolemData.Skill(SkillsFor(Player), MercenaryVoltaxicBurstEffect, source.Level).Stats;
            int Own(uint key) => own.GetValueOrDefault(key);
            double delay = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => source.Effects[key], Own);
            double scale = source.Effects.AreaScaleFactor > 0 ? source.Effects.AreaScaleFactor : 1;
            int baseRadius = Own(Stat.ActiveSkillBaseAreaOfEffectRadius);
            double radius = SkillArea.Radius(baseRadius > 0 ? baseRadius : VoltaxicBurstBaseRadius, Own, spell: true) * scale;
            System.Diagnostics.Debug.Assert(delay > 0 && radius > 0);
            if (delay <= 0 || radius <= 0) return;

            var area = Player.Area;
            bool Current() => Active && ReferenceEquals(Player.Area, area) && MonsterPresent(Player, id, source) && source.Hostile;
            long due = Runtime.Now + ProjectileRuntime.Time(delay);
            // shortcut: pending casts are tied to this combat session until monster timers are area-owned.
            ulong cast = RegisterVoltaxicBurstCast(Player, id, attack.SkillId, MercenaryVoltaxicBurstEffect,
                Runtime.Now, due, syncClient: true, nativeSkill: true);
            Runtime.Schedule(due, () =>
            {
                if (!TryConsumeVoltaxicBurstCast(Player, id, attack.SkillId, MercenaryVoltaxicBurstEffect, cast,
                        Runtime.Now, syncClient: true, out int waiting, nativeSkill: true) || !Current()) return;
                var centre = source.Walk.Position(ProjectileWorldTime(Player));
                var explosion = attack with { Damage = attack.Damage.Scale(VoltaxicBurstStackMore(waiting, own)) };
                Effect(centre.X, centre.Y, VoltaxicBurstAo, ProjectileRuntime.Time(VoltaxicBurstArtSeconds), radius);
                var peers = AreaPlayers(Player).ToArray();
                Enqueue(() => Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, id, source,
                    explosion, centre, radius, sequence, current: Current))));
            });
        }

        internal void ReleaseTotemVoltaxicBurst(TotemState.Totem totem,
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
            ushort sequence, Func<bool> current)
        {
            if (!Active || !current()) return;
            var initialSpell = SupportedSkill(Player, totem.SkillId);
            var initialCaster = TotemCasterStats(CharacterPlayerStats(Player));
            var lifetime = CombatLifetime;
            double delay = VoltaxicBurstDelaySeconds(Player, gem.Effect, initialSpell.Stats, initialCaster);
            long due = Runtime.Now + ProjectileRuntime.Time(delay);
            ulong castId = RegisterVoltaxicBurstCast(Player, totem.Id, gem.Id, gem.Effect, Runtime.Now, due, syncClient: true);
            Runtime.Schedule(due, () =>
            {
                if (!TryConsumeVoltaxicBurstCast(Player, totem.Id, gem.Id, gem.Effect, castId, Runtime.Now,
                        syncClient: true, out int remainingStacks))
                    return;
                // A finished cast still bursts from the totem's last position after the body dies.
                if (!Active || !ReferenceEquals(lifetime, CombatLifetime)
                    || !SpellTotemSourceCurrent(Player, totem, requireLivingTotem: false)) return;
                var spell = SupportedSkill(Player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(Player));
                var centre = VoltaxicBurstTargetsCursor(caster) ? aim : totem.At;
                int radius = VoltaxicBurstRadius(Player, gem.Effect, spell.Stats, caster);
                double stackMore = VoltaxicBurstStackMore(Player, remainingStacks, spell.Effect, spell.Quality, spell.Stats);
                Effect(centre.X, centre.Y, VoltaxicBurstAo, ProjectileRuntime.Time(VoltaxicBurstArtSeconds), radius);
                double now = ProjectileWorldTime(Player);
                double corpseMore = Math.Max(0, 1 + caster.GetValueOrDefault(Stat.StygianSpireTotemDamagePlusPctFinalPerMaximumTotem)
                    * (double)TotemAllowance(Player, gem.Effect, spell.Stats, caster) / 100);
                TotemNovaLocked(Player, this, totem, centre, radius, sequence, damageMore: stackMore,
                    ailmentDamageMore: stackMore,
                    onHit: id => AddVoltaxicBurstMark(Player, id, totem.SkillId, gem.Effect, spell.Stats,
                        spell.Supports, now, radius,
                        damageMore: corpseMore * Math.Max(0, 1 + spell.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d),
                        playerOwned: false, companionBlast: null, fromTotem: true));
            });
        }

        internal void SchedulePlacedVoltaxicBurst(PlacedAreaHit placement, (int X, int Y) aim, Func<bool> current)
        {
            if (!Active || !current()) return;
            var placed = placement.Device;
            var initialCaster = placed.Offense?.Caster ?? CharacterPlayerStats(Player);
            double delay = VoltaxicBurstDelaySeconds(Player, placed.Effect, placed.Own, initialCaster);
            long due = Runtime.Now + ProjectileRuntime.Time(delay);
            ulong castId = RegisterVoltaxicBurstCast(Player, placed.Id, placed.Skill, placed.Effect, Runtime.Now, due, syncClient: false);
            Runtime.Schedule(due, () =>
            {
                if (!TryConsumeVoltaxicBurstCast(Player, placed.Id, placed.Skill, placed.Effect, castId, Runtime.Now,
                        syncClient: false, out int remainingStacks))
                    return;
                if (!Active || !current()) return;
                var caster = placed.Offense?.Caster ?? CharacterPlayerStats(Player);
                var centre = VoltaxicBurstTargetsCursor(caster) ? aim : placed.At;
                int radius = VoltaxicBurstRadius(Player, placed.Effect, placed.Own, caster);
                var gem = SupportedSkill(Player, placed.Skill);
                double totalMore = placement.DamageMore * VoltaxicBurstStackMore(Player, remainingStacks,
                    placed.Effect, gem.Quality, placed.Own);
                Effect(centre.X, centre.Y, VoltaxicBurstAo, ProjectileRuntime.Time(VoltaxicBurstArtSeconds), radius);
                double now = ProjectileWorldTime(Player);
                var supports = gem.Supports;
                PlacedAreaDamageLocked(Player, placed, centre, radius, now, totalMore, currentSkill: true,
                    spellDamage: true, spatialSpell: true,
                    onHit: id => MarkVoltaxicBurstHit(Player, id, placed.Skill, placed.Effect, placed.Own, supports, now, radius,
                        damageMore: placement.DamageMore, playerOwned: false),
                    ailmentDamageMore: totalMore);
            });
        }

        internal void ScheduleVoltaxicBurstDeath(VoltaxicBurstDeath death)
        {
            bool Current() => Player.PlayerLife > 0 && !Player.Closed && !Player.LeavingArea;
            ScheduleContact(death.Time, Current, () => ReleaseVoltaxicBurstCorpseNow(death));
        }

        internal void ReleaseVoltaxicBurstCorpseNow(VoltaxicBurstDeath death)
        {
            if (!Active || Player.PlayerLife == 0 || Player.Closed || Player.LeavingArea) return;
            var corpse = death.Corpse;
            var current = Player.Area.Monsters.GetValueOrDefault(death.Entity);
            if (current != corpse || corpse.CorpseConsumed) return;
            var mark = death.Mark;
            double now = ProjectileWorldTime(Player);
            if (Player.Connection.Connected && TakeExplosionArt(Player, now))
                Effect(death.At.X, death.At.Y, VoltaxicBurstAo, ProjectileRuntime.Time(VoltaxicBurstArtSeconds), mark.Radius);
            if (mark.CompanionBlast is { } blast)
            {
                blast(death, now);
                return;
            }
            var stats = mark.PlayerOwned ? CharacterPlayerStats(Player)
                : mark.FromTotem ? TotemCasterStats(CharacterPlayerStats(Player))
                : PlacedCasterStats(CharacterPlayerStats(Player));
            int StatValue(uint key) => ActorScale.Add(key, stats.GetValueOrDefault(key), mark.Stats.GetValueOrDefault(key));
            double raw = (corpse.MaxLifeWithoutParty ?? corpse.MaxLife) * (double)mark.LifePercent / 100;
            var conversionStats = new Dictionary<uint, int>(stats);
            foreach (var (k, v) in mark.Stats)
                conversionStats[k] = ActorScale.Add(k, conversionStats.GetValueOrDefault(k), v);
            var conversion = DamageStats.Conversion(conversionStats, Stats, attack: null);
            var supports = mark.Supports.SelectMany(s => s.Stats).Select(s => (s.Key, s.Value));
            var damage = new WarcryCorpseDamage(StatValue, conversion, supports, reusePhysicalOrigin: false);
            var basis = damage.Raw(DamageType.Lightning, new DamageRange(raw, raw));
            DamagePacket Resolve(DamagePacket rawPacket) => ApplyRoilingTempest(damage.Resolve(rawPacket), StatValue).Scale(mark.DamageMore);
            ReleaseSkillCorpseExplosion(this, death.Entity, corpse, death.At, now, mark.Radius,
                basis, Resolve, stats,
                Penetration.Of(stats, Stats, attack: false, skill: mark.Stats),
                StatValue(Stat.CannotPenetrateOrIgnoreElementalResistances), "Voltaxic Burst",
                source: mark.SkillId == 0 ? null : new(mark.Effect, stats, mark.Stats, mark.PlayerOwned, mark.SkillId),
                playerOwned: mark.PlayerOwned, conversion: conversion, baseCriticalChance: mark.BaseCriticalChance,
                ailmentMore: mark.DamageMore);
        }
    }
}
