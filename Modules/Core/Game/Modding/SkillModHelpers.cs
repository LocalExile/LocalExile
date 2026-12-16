using GameServer.Core.World;

public static class SkillModHelpers
{
    /// <summary>Resolve the supported skill's hit at contact. A target restricts the hit to that actor.</summary>
    public static Task DealSkillHit(SkillExecution use, uint? target = null, int? radius = null, double damageMore = 1)
        => Game.ModAreaSkillHit(use, target, radius, damageMore);

    /// <summary>Apply outgoing damage per second before enemy mitigation. The strongest instance per player, effect and type ticks.</summary>
    public static bool ApplySkillDoT(SkillExecution use, uint target, DamageOverTime damage) =>
        Game.AddSkillDot(use, target, damage);

    public static bool ApplySkillDamageOverTime(SkillExecution use, uint target, DamageOverTime damage) =>
        ApplySkillDoT(use, target, damage);

    public static long SpawnSkillProjectile(SkillExecution use)
    {
        var player = use.Player;
        using var mutation = Game.ProjectileMutation(player);
        var gem = Game.GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId && g.Effect == use.Skill.Effect);
        if (gem.Name is null) return 0;
        var session = Game.ProjectilesFor(player);
        var totem = use.Delivery == SkillDelivery.Totem ? player.Totems.All.FirstOrDefault(t => t.Id == use.Emitter) : null;
        if (use.Delivery == SkillDelivery.Totem && totem is null) return 0;
        using var scope = new CombatSourceScope(use.ResolvedSource);
        var shot = Game.CaptureGemProjectile(player, session, use.SkillId, gem, use.Aim,
            use.CriticalRoll ?? Game.CaptureSkillCriticalRoll(player, use.SkillId), weaponHand: null, sequence: use.Sequence, repeat: use.Repeat,
            totem: totem, from: use.Delivery is SkillDelivery.Direct or SkillDelivery.Totem ? null : use.From,
            capturedSkill: use.Skill, reoccurrenceMore: use.DamageMore, playerAction: use.Delivery == SkillDelivery.Direct,
            placedMine: use.Delivery switch { SkillDelivery.Trap => false, SkillDelivery.Mine => true, _ => null });
        return session.Runtime.Release(shot);
    }

    /// <summary>Apply one row, or individual instances for a stacking row. Stat values are per stack.</summary>
    public static bool ApplyManagedBuff(string owner, Player player, string buffId, double seconds,
        IReadOnlyDictionary<uint, int>? stats = null, ushort stacks = 1, ushort sourceSkill = 0) =>
        Game.ApplyManagedBuff(owner, player, buffId, seconds, stats, stacks, sourceSkill);

    public static bool RemoveManagedBuff(string owner, Player player, string buffId) =>
        Game.RemoveManagedBuff(owner, player, buffId);
}

public static partial class Game
{
    internal static Task ModAreaSkillHit(SkillExecution use, uint? target, int? radius, double damageMore)
    {
        double totalMore = damageMore * use.DamageMore;
        if (!double.IsFinite(totalMore) || totalMore < 0) return Task.CompletedTask;
        var player = use.Player;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId && g.Effect == use.Skill.Effect);
        if (gem.Name is null) return Task.CompletedTask;
        return ExecuteAreaSkillHitAsync(new SkillCastContext
        {
            Player = player, SkillId = use.SkillId, Gem = gem, From = use.From, To = use.Aim, Source = use.ResolvedSource,
            TargetId = target ?? use.TargetId, Sequence = use.Sequence, Immediate = true, Repeat = use.Repeat,
            TriggeredCurrent = use.Delivery == SkillDelivery.Trigger ? () => !player.Closed && !player.LeavingArea : null,
            UseOverlay = new()
            {
                Delivery = use.Delivery, Emitter = use.Emitter, TriggeredSpellSource = use.Skill,
                DamageMore = totalMore, CriticalRoll = use.CriticalRoll,
                RadiusOverride = radius, SingleStrikeTarget = target,
            },
        });
    }

    sealed class SkillDotSet
    {
        public readonly HashSet<uint> Targets = [];
        public readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, MonsterIgnites> Damage = new();
    }

    static readonly RuleTable<GameArea, Dictionary<(uint Player, int Effect, DamageType Type), SkillDotSet>> SkillDots = new();

    internal static bool HasSkillDots(GameArea area)
    {
        if (!SkillDots.TryGetValue(area, out var sets)) return false;
        lock (sets) return sets.Count != 0;
    }

    internal static bool AddSkillDot(SkillExecution use, uint target, DamageOverTime damage)
    {
        var player = use.Player;
        using var mutation = ProjectileMutation(player);
        double dps = damage.DamagePerSecond * use.DamageMore;
        if (damage.Expired || damage.DamagePerSecond <= 0 || !double.IsFinite(damage.TotalRemainingDamage)
            || !double.IsFinite(dps) || dps <= 0
            || player.Area.Monsters.GetValueOrDefault(target) is not { Hostile: true, Dead: false, Life: > 0,
                Invulnerable: false, EntranceGrace: false } monster) return false;
        var sets = SkillDots.GetOrCreateValue(player.Area);
        var key = (player.Id, use.Skill.Effect, damage.Type);
        SkillDotSet set;
        lock (sets)
        {
            if (!sets.TryGetValue(key, out set!)) sets[key] = set = new();
        }
        var dots = set.Damage.GetOrCreateValue(monster);
        double now = ProjectileWorldTime(player);
        dots.SetExpiryRate(now, monster.RecipientDebuffRate);
        var dotSource = use.ResolvedSource;
        using var scope = new CombatSourceScope(dotSource.AsDot(dotSource.EffectId));
        if (!dots.Add(now, dps, damage.RemainingSeconds, default, player)) return false;
        lock (sets)
        {
            if (!sets.TryGetValue(key, out var active) || !ReferenceEquals(active, set)) sets[key] = set;
            set.Targets.Add(target);
        }
        return true;
    }

    internal static async Task TickSkillDots(Player player)
    {
        if (!SkillDots.TryGetValue(player.Area, out var sets)) return;
        KeyValuePair<(uint Player, int Effect, DamageType Type), SkillDotSet>[] snapshot;
        lock (sets) snapshot = [.. sets];
        foreach (var (key, set) in snapshot)
        {
            await TickStrongestDots(player, set.Targets, set.Damage.GetOrCreateValue,
                (monster, now) => MonsterDotTaken(monster, key.Type, now),
                $"killed by {SkillsFor(player).EffectId(key.Effect)}", key.Type);
            using (ProjectileMutation(player, advance: false))
                lock (sets)
                    if (set.Targets.Count == 0 && sets.TryGetValue(key, out var current) && ReferenceEquals(current, set))
                        sets.Remove(key);
        }
    }
}
