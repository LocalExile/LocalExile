using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

/// <summary>World rules bind a stat to an existing effect: charges on every charge event, recovery (unconditional,
/// conditional, losses, on-block) and buffs/debuffs/ailments on kill/hit/block, a worn skill's mark on hit and its
/// socketed spell on block, with per-actor compiled active-rule sets.</summary>
sealed partial class ItemEffectRules
{
    internal sealed record MarkRule(uint Stat, bool RareOrUnique, bool RequiresNoMark);
    sealed record OnslaughtRule(uint[] Stats, bool Roll, double Seconds, uint? DurationStat, bool FromRoll);
    internal enum RecoveryPoolKind : byte { Life, Mana, EnergyShield }
    internal enum KillCondition : byte { Ignited, Chilled, Shocked, Frozen, Cursed, Poisoned, PerPoisonPermyriad, PerWitherPct }
    internal sealed record ConditionalKillRule(uint Stat, RecoveryPoolKind Pool, KillCondition Condition, bool Percent);
    internal sealed record LossOnKillRule(uint Stat, RecoveryPoolKind Pool);

    internal enum BlockRecoveryKind : byte { LifePct, ManaPct, EnergyShieldPct, EnergyShieldPctOfArmour, EnergyShieldPctOfEvasion, StartEsRecharge, RestoreWard }
    internal sealed record BlockRecoveryRule(uint Stat, BlockRecoveryKind Kind, bool? RequiresAttack, bool RequiresStaff, bool ChanceRoll);
    internal enum BlockBuffKind : byte { UnholyMight, Elusive }
    internal sealed record BlockBuffRule(uint Stat, BlockBuffKind Buff, bool ChanceRoll, double Seconds, uint? DurationStat, bool RequiresDualWield);
    internal sealed record BlockDebuffRule(uint Stat, string Debuff, bool ChanceRoll, double Seconds, bool RequiresShield);
    internal sealed record NearbyEnemyBuffRule(uint Stat, string Buff, double Seconds);

    readonly List<OnslaughtRule> onKill = [];
    readonly List<uint> onHitOnslaughtMs = [];
    readonly List<uint> onTauntedKillOnslaughtMs = [];
    readonly List<NearbyEnemyBuffRule> nearbyEnemyKillBuffs = [];
    readonly RecoveryPool lifeOnKill = new(), manaOnKill = new(), shieldOnKill = new();
    readonly List<ConditionalKillRule> conditionalKillRecovery = [];
    readonly List<LossOnKillRule> lossOnKill = [];
    readonly List<BlockRecoveryRule> blockRecovery = [];
    readonly List<BlockBuffRule> blockBuffs = [];
    readonly List<BlockDebuffRule> blockDebuffs = [];
    readonly List<MarkRule> onHit = [];
    readonly HashSet<uint> blockSupportStats = [];
    readonly ConcurrentDictionary<(SkillCatalog Skills, int Effect, int Level), MarkRule[]> grantedMarks = new();
    readonly ChargeGains.Rule[] killCharges, hitCharges, whenHitCharges, blockCharges, stunCharges, skillUseCharges;
    internal readonly ChargeGains.Rule[] MinionKillCharges, MinionHitCharges;
    internal readonly ChargeGains.Rule[] TotemKillCharges, TotemHitCharges, TotemWhenHitCharges;
    internal readonly (uint Stat, ChargeType Type)[] MonsterHitCharges, MonsterWhenHitCharges;
    readonly ActorActiveRules emptyPlayer, emptyMinion, emptyTotem;
    internal readonly bool NeedsRareHit;
    internal readonly bool HasConditionalKillRecovery;
    internal readonly bool HasBlockRecoveryRules;
    internal readonly HashSet<string> ClaimedRuleIds = new(StringComparer.Ordinal);

    /// <summary>Whose event a rule listens to: the player's, a supported minion's, a totem's, or a hostile monster's.</summary>
    internal enum Actor { Player, Minion, Totem, Monster }

    /// <summary>Per-actor compiled active-rule set: holds only the rules whose stat is non-zero in the actor's
    /// snapshot so an actor with no active rules pays an O(1) length check.</summary>
    internal sealed class ActorActiveRules
    {
        internal readonly ItemEffectRules Rules;
        internal readonly Actor Actor;
        internal readonly ChargeGains.Rule[] Kill, Hit, WhenHit, Block, Stun, SkillUse;
        internal readonly bool AnyCharge;

        internal ActorActiveRules(ItemEffectRules rules, Actor actor,
            ChargeGains.Rule[] kill, ChargeGains.Rule[] hit, ChargeGains.Rule[] whenHit,
            ChargeGains.Rule[] block, ChargeGains.Rule[] stun, ChargeGains.Rule[] skillUse)
        {
            Rules = rules;
            Actor = actor;
            Kill = kill;
            Hit = hit;
            WhenHit = whenHit;
            Block = block;
            Stun = stun;
            SkillUse = skillUse;
            AnyCharge = kill.Length != 0 || hit.Length != 0 || whenHit.Length != 0
                || block.Length != 0 || stun.Length != 0 || skillUse.Length != 0;
        }

        internal ChargeGains.Rule[] For(ChargeEvent e) => e switch
        {
            ChargeEvent.Kill => Kill,
            ChargeEvent.Hit => Hit,
            ChargeEvent.WhenHit => WhenHit,
            ChargeEvent.Block => Block,
            ChargeEvent.Stun => Stun,
            ChargeEvent.SkillUse => SkillUse,
            _ => [],
        };

        /// <summary>Returns the active charge rules for <paramref name="e"/>, adding any skill-stat-only rules whose
        /// stat is non-zero in <paramref name="skill"/> in exact rule order. Returns <see cref="For"/> directly with
        /// zero allocation when <paramref name="skill"/> carries no extra charge rule stats.</summary>
        internal IReadOnlyList<ChargeGains.Rule> ForWithSkill(ChargeEvent e, Func<uint, int> skill, List<ChargeGains.Rule> scratch)
        {
            var active = For(e);
            var all = Rules.PlayerCharges(e);
            if (active.Length == all.Length) return active;
            bool anyExtra = false;
            int activeIdx = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var r = all[i];
                if (activeIdx < active.Length && ReferenceEquals(active[activeIdx], r))
                {
                    activeIdx++;
                    continue;
                }
                if (skill(r.Stat) != 0)
                {
                    anyExtra = true;
                    break;
                }
            }
            if (!anyExtra) return active;
            scratch.Clear();
            activeIdx = 0;
            for (int i = 0; i < all.Length; i++)
            {
                var r = all[i];
                if (activeIdx < active.Length && ReferenceEquals(active[activeIdx], r))
                {
                    scratch.Add(r);
                    activeIdx++;
                }
                else if (skill(r.Stat) != 0)
                    scratch.Add(r);
            }
            return scratch;
        }
    }

    sealed class ChargeRuleLists
    {
        internal readonly Dictionary<(string Event, Actor Actor), SortedDictionary<long, ChargeGains.Rule[]>> ByEvent = [];
        internal readonly HashSet<(string Event, Actor Actor, uint Stat)> Stats = [];

        internal ChargeGains.Rule[] Of(string trigger, Actor actor) =>
            ByEvent.TryGetValue((trigger, actor), out var rules) ? [.. rules.Values.SelectMany(r => r)] : [];
        internal (uint Stat, ChargeType Type)[] Pairs(string trigger, Actor actor) =>
            [.. Of(trigger, actor).Select(r => (r.Stat, r.Type!.Value))];
    }

    /// <summary>The player's charge rules for an event, in roll order.</summary>
    internal ChargeGains.Rule[] PlayerCharges(ChargeEvent e) => e switch
    {
        ChargeEvent.Kill => killCharges,
        ChargeEvent.Hit => hitCharges,
        ChargeEvent.WhenHit => whenHitCharges,
        ChargeEvent.Block => blockCharges,
        ChargeEvent.Stun => stunCharges,
        ChargeEvent.SkillUse => skillUseCharges,
        _ => [],
    };

    internal bool AnyHitChargeStat(Func<uint, int> stats, Func<uint, int> skill) =>
        AnyChargeStat(hitCharges, stats, skill);

    internal bool AnyStunChargeStat(Func<uint, int> stats, Func<uint, int> skill) =>
        AnyChargeStat(stunCharges, stats, skill);

    static bool AnyChargeStat(ChargeGains.Rule[] rules, Func<uint, int> stats, Func<uint, int> skill)
    {
        for (int i = 0; i < rules.Length; i++)
        {
            uint stat = rules[i].Stat;
            if (stats(stat) != 0 || skill(stat) != 0) return true;
        }
        return false;
    }

    internal bool MatchesPlayer(ActorActiveRules existing, StatMap stats)
    {
        if (!ReferenceEquals(existing.Rules, this) || existing.Actor != Actor.Player) return false;
        return MatchesBucket(killCharges, existing.Kill, stats)
            && MatchesBucket(hitCharges, existing.Hit, stats)
            && MatchesBucket(whenHitCharges, existing.WhenHit, stats)
            && MatchesBucket(blockCharges, existing.Block, stats)
            && MatchesBucket(stunCharges, existing.Stun, stats)
            && MatchesBucket(skillUseCharges, existing.SkillUse, stats);

        static bool MatchesBucket(ChargeGains.Rule[] all, ChargeGains.Rule[] active, StatMap stats)
        {
            int j = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (stats.GetValueOrDefault(all[i].Stat) != 0)
                {
                    if (j >= active.Length || !ReferenceEquals(active[j], all[i])) return false;
                    j++;
                }
            }
            return j == active.Length;
        }
    }

    /// <summary>Builds a compiled active-rule set for one actor from its current stat map (zero allocation when inactive).</summary>
    internal ActorActiveRules CompileActor(Actor actor, StatMap stats)
    {
        static ChargeGains.Rule[] Filter(ChargeGains.Rule[] source, StatMap stats)
        {
            if (source.Length == 0) return [];
            List<ChargeGains.Rule>? active = null;
            for (int i = 0; i < source.Length; i++)
                if (stats.GetValueOrDefault(source[i].Stat) != 0)
                    (active ??= []).Add(source[i]);
            return active is null ? [] : [.. active];
        }

        return actor switch
        {
            Actor.Player => Build(emptyPlayer,
                Filter(killCharges, stats), Filter(hitCharges, stats), Filter(whenHitCharges, stats),
                Filter(blockCharges, stats), Filter(stunCharges, stats), Filter(skillUseCharges, stats)),
            Actor.Minion => Build(emptyMinion,
                Filter(MinionKillCharges, stats), Filter(MinionHitCharges, stats), [], [], [], []),
            Actor.Totem => Build(emptyTotem,
                Filter(TotemKillCharges, stats), Filter(TotemHitCharges, stats), Filter(TotemWhenHitCharges, stats), [], [], []),
            _ => throw new ArgumentOutOfRangeException(nameof(actor), actor, "Per-actor active rules apply to Player, Minion, and Totem."),
        };

        ActorActiveRules Build(ActorActiveRules empty,
            ChargeGains.Rule[] kill, ChargeGains.Rule[] hit, ChargeGains.Rule[] whenHit,
            ChargeGains.Rule[] block, ChargeGains.Rule[] stun, ChargeGains.Rule[] skillUse) =>
            kill.Length == 0 && hit.Length == 0 && whenHit.Length == 0
                && block.Length == 0 && stun.Length == 0 && skillUse.Length == 0
                ? empty
                : new(this, actor, kill, hit, whenHit, block, stun, skillUse);
    }

    /// <summary>Builds a compiled active-rule set for one actor from its current stat snapshot.</summary>
    internal ActorActiveRules CompileActor(Actor actor, Func<uint, int> get)
    {
        static ChargeGains.Rule[] Filter(ChargeGains.Rule[] source, Func<uint, int> get)
        {
            if (source.Length == 0) return [];
            List<ChargeGains.Rule>? active = null;
            for (int i = 0; i < source.Length; i++)
                if (get(source[i].Stat) != 0)
                    (active ??= []).Add(source[i]);
            return active is null ? [] : [.. active];
        }

        return actor switch
        {
            Actor.Player => Build(emptyPlayer,
                Filter(killCharges, get), Filter(hitCharges, get), Filter(whenHitCharges, get),
                Filter(blockCharges, get), Filter(stunCharges, get), Filter(skillUseCharges, get)),
            Actor.Minion => Build(emptyMinion,
                Filter(MinionKillCharges, get), Filter(MinionHitCharges, get), [], [], [], []),
            Actor.Totem => Build(emptyTotem,
                Filter(TotemKillCharges, get), Filter(TotemHitCharges, get), Filter(TotemWhenHitCharges, get), [], [], []),
            _ => throw new ArgumentOutOfRangeException(nameof(actor), actor, "Per-actor active rules apply to Player, Minion, and Totem."),
        };

        ActorActiveRules Build(ActorActiveRules empty,
            ChargeGains.Rule[] kill, ChargeGains.Rule[] hit, ChargeGains.Rule[] whenHit,
            ChargeGains.Rule[] block, ChargeGains.Rule[] stun, ChargeGains.Rule[] skillUse) =>
            kill.Length == 0 && hit.Length == 0 && whenHit.Length == 0
                && block.Length == 0 && stun.Length == 0 && skillUse.Length == 0
                ? empty
                : new(this, actor, kill, hit, whenHit, block, stun, skillUse);
    }

    internal static ItemEffectRules Current => EffectRules.Fast;
    internal static ItemEffectRules For(Player? player) => EffectRules.FastFor(player);
    internal static ItemEffectRules For(LeagueRuntime? league) => EffectRules.FastFor(league);
    // Restart with Game_EFFECT_RULES=0 to use the original combat effect mappings.
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("Game_EFFECT_RULES") != "0";

    internal ItemEffectRules(GameData.Snapshot snapshot) : this(snapshot.FxRules) { }

    internal ItemEffectRules(IReadOnlyList<GameDataStore.FxRuleRow> rows, Action<string, string>? refused = null)
    {
        var charges = new ChargeRuleLists();
        foreach (var row in rows)
        {
            if (!IsFastPathCandidate(row)) continue;
            try
            {
                Compile(row, charges);
                ClaimedRuleIds.Add(row.Id);
            }
            catch (InvalidDataException ex) when (refused is not null)
            {
                refused(row.Id, ex.Message);
            }
        }
        lifeOnKill.Compile();
        manaOnKill.Compile();
        shieldOnKill.Compile();
        killCharges = charges.Of("kill", Actor.Player);
        hitCharges = charges.Of("hit", Actor.Player);
        whenHitCharges = charges.Of("when_hit", Actor.Player);
        blockCharges = charges.Of("block", Actor.Player);
        stunCharges = charges.Of("stun", Actor.Player);
        skillUseCharges = charges.Of("skill_use", Actor.Player);
        MinionKillCharges = charges.Of("kill", Actor.Minion);
        MinionHitCharges = charges.Of("hit", Actor.Minion);
        TotemKillCharges = charges.Of("kill", Actor.Totem);
        TotemHitCharges = charges.Of("hit", Actor.Totem);
        TotemWhenHitCharges = charges.Of("when_hit", Actor.Totem);
        MonsterHitCharges = charges.Pairs("hit", Actor.Monster);
        MonsterWhenHitCharges = charges.Pairs("when_hit", Actor.Monster);
        emptyPlayer = new(this, Actor.Player, [], [], [], [], [], []);
        emptyMinion = new(this, Actor.Minion, [], [], [], [], [], []);
        emptyTotem = new(this, Actor.Totem, [], [], [], [], [], []);
        NeedsRareHit = onHit.All(rule => rule.RareOrUnique);
        HasConditionalKillRecovery = conditionalKillRecovery.Count != 0 || lossOnKill.Count != 0;
        HasBlockRecoveryRules = blockRecovery.Count != 0;
    }

    internal static void Validate(GameData.Snapshot snapshot) => EffectRules.Validate(snapshot);

    internal bool HasBlockRules => blockSupportStats.Count != 0;
    internal bool TriggersOnBlock(IReadOnlyList<(uint Key, int Value)> stats) =>
        stats.Any(s => s.Value != 0 && (blockSupportStats.Contains(s.Key) || s.Key == Stat.TriggerEffectGroupOnBlock));

    internal IReadOnlyList<BlockRecoveryRule> BlockRecoveryRules => blockRecovery;
    internal IReadOnlyList<BlockBuffRule> BlockBuffRules => blockBuffs;
    internal IReadOnlyList<BlockDebuffRule> BlockDebuffRules => blockDebuffs;
    internal IReadOnlyList<NearbyEnemyBuffRule> NearbyEnemyKillBuffRules => nearbyEnemyKillBuffs;

    sealed class RecoveryPool
    {
        internal readonly HashSet<uint> Sources = [];
        internal readonly List<uint> Flat = [], PerLevel = [], Percent = [];
        (uint Flat, uint PerLevel, uint Percent)? primary;
        uint? secondPercent;

        internal void Compile()
        {
            // The shipped pools have one flat stat, one per-level stat, and one or two percentages.
            if (Flat is [var flat] && PerLevel is [var perLevel] && Percent.Count is 1 or 2)
            {
                primary = (flat, perLevel, Percent[0]);
                if (Percent.Count == 2) secondPercent = Percent[1];
            }
        }

        internal (long Flat, int Percent) AtLevel(Func<uint, int> get, int level, bool recoverPercent)
        {
            if (primary is not { } keys)
                return (ActorScale.Saturate(Sum(Flat, get)) + level * Sum(PerLevel, get),
                    recoverPercent ? (int)Sum(Percent, get) : 0);
            long flat = get(keys.Flat) + (long)level * get(keys.PerLevel);
            if (!recoverPercent) return (flat, 0);
            int percent = get(keys.Percent);
            if (secondPercent is uint second) percent += get(second);
            return (flat, percent);
        }
    }

    static long Sum(List<uint> keys, Func<uint, int> get)
    {
        long sum = 0;
        foreach (uint key in keys) sum += get(key);
        return sum;
    }

    // Cache signed amounts at stat build. The kill handler reads the current maximum and rounds once.
    internal (int Life, int LifePct, int Mana, int ManaPct, int EnergyShield, int EnergyShieldPct)
        RecoveryOnKill(Func<uint, int> get, int level, bool life, bool shield)
    {
        var (flatLife, lifePct) = lifeOnKill.AtLevel(get, level, life);
        var (flatMana, manaPct) = manaOnKill.AtLevel(get, level, true);
        var (flatShield, shieldPct) = shield ? shieldOnKill.AtLevel(get, level, true) : default;
        return (ActorScale.Saturate(flatLife), lifePct, (int)flatMana, manaPct, (int)flatShield, shieldPct);
    }

    internal (KillRecovery.Ailing When, int LifeLossPct, int EnergyShieldLossPct)
        ConditionalRecoveryOnKill(Func<uint, int> get, bool life, bool shield)
    {
        long ignitedLife = 0, chilledLifePct = 0, shockedEs = 0, frozenMana = 0;
        long poisonedLifePct = 0, lifePermyriadPerPoison = 0, cursedLifePct = 0, cursedEsPct = 0, lifePctPerWither = 0;
        for (int i = 0; i < conditionalKillRecovery.Count; i++)
        {
            var r = conditionalKillRecovery[i];
            if (r.Pool == RecoveryPoolKind.Life && !life) continue;
            if (r.Pool == RecoveryPoolKind.EnergyShield && !shield) continue;
            int value = get(r.Stat);
            if (value == 0) continue;
            switch (r.Pool, r.Condition, r.Percent)
            {
                case (RecoveryPoolKind.Life, KillCondition.Ignited, false): ignitedLife += value; break;
                case (RecoveryPoolKind.Life, KillCondition.Chilled, true): chilledLifePct += value; break;
                case (RecoveryPoolKind.EnergyShield, KillCondition.Shocked, false): shockedEs += value; break;
                case (RecoveryPoolKind.Mana, KillCondition.Frozen, false): frozenMana += value; break;
                case (RecoveryPoolKind.Life, KillCondition.Poisoned, true): poisonedLifePct += value; break;
                case (RecoveryPoolKind.Life, KillCondition.PerPoisonPermyriad, true): lifePermyriadPerPoison += value; break;
                case (RecoveryPoolKind.Life, KillCondition.Cursed, true): cursedLifePct += value; break;
                case (RecoveryPoolKind.EnergyShield, KillCondition.Cursed, true): cursedEsPct += value; break;
                case (RecoveryPoolKind.Life, KillCondition.PerWitherPct, true): lifePctPerWither += value; break;
            }
        }
        long lifeLoss = 0, esLoss = 0;
        for (int i = 0; i < lossOnKill.Count; i++)
        {
            var r = lossOnKill[i];
            int value = Math.Max(0, get(r.Stat));
            if (value == 0) continue;
            if (r.Pool == RecoveryPoolKind.Life) lifeLoss += value;
            else if (r.Pool == RecoveryPoolKind.EnergyShield) esLoss += value;
        }
        return (new KillRecovery.Ailing(ActorScale.Saturate(ignitedLife), ActorScale.Saturate(chilledLifePct),
                ActorScale.Saturate(shockedEs), ActorScale.Saturate(frozenMana))
            {
                PoisonedLifePct = ActorScale.Saturate(poisonedLifePct),
                LifePermyriadPerPoison = ActorScale.Saturate(lifePermyriadPerPoison),
                CursedLifePct = ActorScale.Saturate(cursedLifePct),
                CursedEnergyShieldPct = ActorScale.Saturate(cursedEsPct),
                LifePctPerWither = ActorScale.Saturate(lifePctPerWither),
            },
            ActorScale.Saturate(lifeLoss), ActorScale.Saturate(esLoss));
    }

    internal int OnslaughtHitMs(Func<uint, int> get)
    {
        if (onHitOnslaughtMs.Count == 0) return get(Stat.GainOnslaughtOnHitDurationMs);
        int max = 0;
        for (int i = 0; i < onHitOnslaughtMs.Count; i++) max = Math.Max(max, get(onHitOnslaughtMs[i]));
        return max;
    }

    internal int OnslaughtTauntedKillMs(Func<uint, int> get)
    {
        if (onTauntedKillOnslaughtMs.Count == 0) return get(Stat.OnslaughtBuffDurationOnKillingTauntedEnemyMs);
        int max = 0;
        for (int i = 0; i < onTauntedKillOnslaughtMs.Count; i++) max = Math.Max(max, get(onTauntedKillOnslaughtMs[i]));
        return max;
    }

    internal (int OnslaughtChance, int ChaoticMightChance) NearbyEnemyKillBuffChances(Func<uint, int> get)
    {
        if (nearbyEnemyKillBuffs.Count == 0)
            return (get(Stat.ChanceToGrantNearbyEnemiesOnslaughtOnKillPct),
                get(Stat.ChanceToGrantNearbyEnemiesOldUnholyMightOnKillPct));
        int onslaught = 0, chaotic = 0;
        for (int i = 0; i < nearbyEnemyKillBuffs.Count; i++)
        {
            var r = nearbyEnemyKillBuffs[i];
            int chance = get(r.Stat);
            if (chance <= 0) continue;
            if (r.Buff == "onslaught") onslaught = Math.Max(onslaught, chance);
            else if (r.Buff == "chaotic_might") chaotic = Math.Max(chaotic, chance);
        }
        return (onslaught, chaotic);
    }

    internal IReadOnlyList<(int Chance, double Seconds)> OnslaughtRolls(Func<uint, int> get)
    {
        List<(int, double)>? rolls = null;
        foreach (var rule in onKill)
        {
            int own = 0;
            foreach (uint stat in rule.Stats) own = Math.Max(own, get(stat));
            if (own <= 0) continue;
            int ms = rule.FromRoll ? own : rule.DurationStat is uint duration ? get(duration) : 0;
            (rolls ??= []).Add((rule.Roll ? own : 100, ms > 0 ? ms / 1000d : rule.Seconds));
        }
        return rolls is null ? [] : rolls;
    }

    internal MarkRule[] Marks(SkillCatalog skills, WornGrantedSkills.Grant grant)
    {
        if (MarkFamily(grant.EffectId) is null) return [];
        return grantedMarks.GetOrAdd((skills, grant.Effect, grant.Level), key =>
        {
            var stats = key.Skills.EffectStats(key.Effect, key.Level);
            return [.. onHit.Where(rule => stats.Any(s => s.Item1 == rule.Stat && s.Item2 != 0))];
        });
    }

    internal static string? MarkFamily(string effect)
    {
        const string suffix = "Triggered";
        if (!effect.EndsWith(suffix, StringComparison.Ordinal)) return null;
        string family = effect[..^suffix.Length];
        return CurseCatalog.All.TryGetValue(family, out var curse) && curse.Mark ? family : null;
    }
}

public static partial class Game
{
    sealed record ItemMarkSource(ushort Skill, WornGrantedSkills.Grant Grant, ItemEffectRules.MarkRule Rule);
    sealed record ItemMarks(PlayerInventories Items, long Changes, IReadOnlySet<uint>? Inactive, long HooksRevision,
        long ExecutableRevision, EnergyBladeState? Blade, LeagueRuntime League, ItemEffectRules Rules, ItemMarkSource[] Sources);
    static readonly RuleTable<Player, ItemMarks> ItemMarksByPlayer = new();
    static readonly RuleTable<Player, ItemEffectRules.ActorActiveRules> PlayerActiveEffectRules = new();

    internal static void RefreshPlayerActiveEffectRules(Player player, StatMap stats)
    {
        if (!ItemEffectRules.Enabled) return;
        var current = ItemEffectRules.For(player);
        if (PlayerActiveEffectRules.TryGetValue(player, out var existing) && current.MatchesPlayer(existing, stats)) return;
        PlayerActiveEffectRules.AddOrUpdate(player, current.CompileActor(ItemEffectRules.Actor.Player, stats));
    }

    internal static ItemEffectRules.ActorActiveRules? PlayerActiveEffectRulesOf(Player player) =>
        ItemEffectRules.Enabled && PlayerActiveEffectRules.TryGetValue(player, out var active)
            && ReferenceEquals(active.Rules, ItemEffectRules.For(player)) ? active : null;

    static ItemMarkSource[] MarksForHit(Player player, ItemEffectRules rules)
    {
        var items = ItemsOf(player);
        var league = LeagueFor(player);
        // Read before the build: a change that lands during it is seen by the next hit.
        long changes = items.Changes, hooks = GameHooks.SkillHooksRevision,
            executable = GameEvents.GrantedSkillExecutable.Revision;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        var blade = CurrentEnergyBlade(player); // Hides the skills its weapon grants.
        if (ItemMarksByPlayer.TryGetValue(player, out var known) && ReferenceEquals(items, known.Items)
            && changes == known.Changes && hooks == known.HooksRevision && executable == known.ExecutableRevision
            && SameInactiveItems(known.Inactive, inactive)
            && ReferenceEquals(blade, known.Blade) && ReferenceEquals(league, known.League) && rules == known.Rules)
            return known.Sources;
        var skills = SkillsFor(player);
        ItemMarkSource[] sources = [];
        if (AllWornGrantedSkillsOf(player).Any(g => rules.Marks(skills, g).Length != 0))
        {
            List<ItemMarkSource> equipped = [];
            foreach (var source in PlayerSkillSourcesNow(player))
                if (source.WornGrant is { } grant)
                    foreach (var rule in rules.Marks(skills, grant))
                        equipped.Add(new(source.Id, grant, rule));
            sources = [.. equipped];
        }
        ItemMarksByPlayer.AddOrUpdate(player, new(items, changes, inactive, hooks, executable, blade, league, rules, sources));
        return sources;
    }

    internal static bool ItemMarksOnHitPossible(Player player) =>
        ItemEffectRules.Enabled && MarksForHit(player, ItemEffectRules.For(player)).Length != 0;

    static void ItemMarksOnHitLocked(Player player, SpawnedMonster target, double now)
    {
        if (!ItemEffectRules.Enabled || target.Dead || target.Life == 0 || !target.Hostile
            || player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.Paused) return;
        var rules = ItemEffectRules.For(player);
        bool rare = target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique;
        if (rules.NeedsRareHit && !rare) return;
        foreach (var source in MarksForHit(player, rules))
        {
            int effect = source.Grant.Effect;
            if (RuleTriggeredGrant(player, source.Grant)) continue;
            if (source.Rule.RareOrUnique && !rare || now < player.SkillReadyAt.GetValueOrDefault(effect)) continue;
            if (source.Rule.RequiresNoMark && ActiveMarkTarget(player, now) is not null) continue;
            var gem = SupportedSkill(player, source.Skill);
            if (!gem.RequirementsMet || gem.WornGrant != source.Grant || GemSkillInstanceDisabled(player, effect, source.Skill, triggered: true) is not null)
                continue;
            var cooldown = CooldownForSkill(player, source.Skill);
            if (!PayMana(player, source.Skill, out uint mana, out uint life, 100, triggered: true)) continue;
            int ms = cooldown?.BaseMilliseconds ?? SkillsFor(player).CooldownMs(effect, gem.Level);
            double rate = cooldown?.RecoveryRate ?? TriggerRecoveryRate(player, CharacterPlayerStats(player));
            player.SkillReadyAt[effect] = ms == 0 ? now : rate > 0 ? now + ms / (1000d * rate) : double.PositiveInfinity;
            ApplyCurseDataLocked(player, target, source.Skill, ItemEffectRules.MarkFamily(source.Grant.EffectId)!,
                gem.Stats, now, false, null, 0, 1);
            if (mana != 0 || life != 0)
            {
                player.Frames.Area?.Life.Resend(player);
                if (player.ProjectileRuntime is { Active: true } session)
                    EnqueueMarkSkillCost(player, life, session);
            }
        }
    }

    static void EnqueueMarkSkillCost(Player player, uint life, ProjectileSession session) =>
        session.Enqueue(() => SendSkillCost(player, life, "item mark cost"));
}
