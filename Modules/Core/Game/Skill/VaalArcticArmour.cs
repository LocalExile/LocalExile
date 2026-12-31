
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryVaalArcticArmour = 12340;
    const string VaalArcticArmourEffect = "VaalArcticArmour";
    const ushort VaalArcticArmourIceRow = 2175;
    const ushort VaalArcticArmourRecoveryRow = 2178;

    sealed class VaalArcticArmourState(GameArea area, int epoch, double until, double castFinishes, ushort skill,
        int hits, int hitDamageChange, int manaRegen, int shieldRegen)
    {
        public readonly GameArea Area = area;
        public readonly int Epoch = epoch;
        public readonly double Until = until, CastFinishes = castFinishes;
        public readonly ushort Skill = skill;
        public int Hits = hits;
        public readonly int HitDamageChange = hitDamageChange, ManaRegen = manaRegen, ShieldRegen = shieldRegen;
        public bool RecoveryPresented;
    }

    static readonly RuleTable<Player, VaalArcticArmourState> VaalArcticArmours = new();

    const string MonsterArcticArmourEsRegenKey = "monster vaal arctic armour es regen";

    sealed class MonsterArcticArmour(double until, int hits, int damageChange, int shieldRegen)
    {
        public readonly double Until = until;
        public readonly int DamageChange = damageChange;
        public readonly int ShieldRegen = shieldRegen;
        public int Hits = hits;
        public AreaTimer? Timer;
    }

    static readonly RuleTable<SpawnedMonster, MonsterArcticArmour> MonsterArcticArmours = new();

    static bool MonsterArcticArmourActive(SpawnedMonster monster, double now) =>
        monster.HasMonsterArcticArmour && MonsterArcticArmours.TryGetValue(monster, out var state) && now < state.Until;

    internal static double MonsterArcticArmourFactor(SpawnedMonster monster, double now) =>
        !monster.Invulnerable && MonsterArcticArmourActive(monster, now) && MonsterArcticArmours.TryGetValue(monster, out var state)
            ? Math.Max(0, 100L + state.DamageChange) / 100d : 1;

    internal static int MonsterArcticInt(int value, double factor) =>
        factor == 1 ? value : (int)(value * factor);

    internal static DamagePacket MonsterArcticPacket(DamagePacket packet, double factor) =>
        factor == 1 ? packet : packet.Scale(factor);

    internal static void StartMonsterArcticArmour(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, MonsterSkillUse use)
    {
        var raw = GolemData.Skill(SkillsFor(player), MercenaryVaalArcticArmour, monster.Level).Stats;
        int Raw(uint key) => raw.GetValueOrDefault(key);
        int hits = Raw(Stat.VaalArcticArmourNumberOfHitsAbsorbed);
        int change = Raw(Stat.VaalArcticArmourDamageTakenPlusPctFinalFromHits);
        if (hits <= 0) hits = use.Stats.GetValueOrDefault(Stat.VaalArcticArmourNumberOfHitsAbsorbed);
        if (change >= 0) change = use.Stats.GetValueOrDefault(Stat.VaalArcticArmourDamageTakenPlusPctFinalFromHits);
        int baseMs = Raw(Stat.BaseSkillEffectDuration);
        if (baseMs <= 0) baseMs = (int)Math.Round(use.Seconds * 1000d);
        double seconds = SkillDurationModifiers.Seconds(baseMs, key => monster.Effects[key], Raw,
            SkillDurationModifiers.Kinds.Vaal);
        if (seconds <= 0) seconds = use.Seconds;
        System.Diagnostics.Debug.Assert(hits > 0 && change < 0);
        if (hits <= 0 || change >= 0 || seconds <= 0) return;
        int shieldRegen = Raw(Stat.BaseEnergyShieldRegenerationRatePerMinute);
        using var mutation = ProjectileMutation(player);
        if (!MonsterPresent(player, id, monster)) return;
        var area = player.Area;
        double now = AreaTime(player);
        ClearMonsterArcticArmourLocked(area, id, monster);
        var state = new MonsterArcticArmour(now + seconds, hits, change, shieldRegen);
        MonsterArcticArmours.AddOrUpdate(monster, state);
        monster.HasMonsterArcticArmour = true;
        if (shieldRegen > 0)
            monster.SetTemporaryStats(MonsterArcticArmourEsRegenKey, new Dictionary<uint, int>
            {
                [Stat.BaseEnergyShieldRegenerationRatePerMinute] = shieldRegen,
            });
        monster.Walk.Cancel(now);
        area.Buffs.Set(id, new(VaalArcticArmourIceRow, id, attack.SkillId,
            Values: [unchecked((uint)change)], U68: Buff.Seconds(seconds)));
        var timer = new AreaTimer
        {
            EndFrame = area.Frame + AreaDelayFrames(seconds),
            Owner = new EntityId(id),
            Source = CombatLifetime is { IsActive: true } lifetime ? lifetime : null,
            OnEnd = _ =>
            {
                if (MonsterArcticArmours.TryGetValue(monster, out var active) && ReferenceEquals(active, state))
                    ClearMonsterArcticArmourLocked(area, id, monster);
            },
            OnCancel = () =>
            {
                if (MonsterArcticArmours.TryGetValue(monster, out var active) && ReferenceEquals(active, state))
                    ClearMonsterArcticArmourLocked(area, id, monster);
            },
        };
        state.Timer = timer;
        area.Timers.Add(timer, area.Frame);
    }

    internal static void ClearMonsterArcticArmourLocked(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!MonsterArcticArmours.TryGetValue(monster, out var state)) return;
        MonsterArcticArmours.Remove(monster);
        monster.HasMonsterArcticArmour = false;
        monster.RemoveTemporaryStats(MonsterArcticArmourEsRegenKey);
        var timer = state.Timer;
        state.Timer = null;
        timer?.Cancel();
        if (ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster))
            area.Buffs.Clear(id, VaalArcticArmourIceRow, id);
    }

    static void EndMonsterArcticArmour(GameArea area, uint id, SpawnedMonster monster) =>
        ClearMonsterArcticArmourLocked(area, id, monster);

    internal static void RemoveMonsterArcticArmoursOnUnload()
    {
        List<(MonsterArcticArmour State, GameArea Area, uint Id)> all = [];
        foreach (var (monster, state) in MonsterArcticArmours)
        {
            monster.HasMonsterArcticArmour = false;
            monster.RemoveTemporaryStats(MonsterArcticArmourEsRegenKey);
            if (monster.ActiveArea is { } area && monster.ObjectId is var id && id != 0) all.Add((state, area, id));
        }
        MonsterArcticArmours.Clear();
        foreach (var (state, area, id) in all)
        {
            var timer = state.Timer;
            state.Timer = null;
            timer?.Cancel();
            void Remove(GameArea world) => world.Buffs.Clear(id, VaalArcticArmourIceRow, id);
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }

    static double MonsterArcticArmourHit(GameArea area, SpawnedMonster monster, int damage, double now)
    {
        if (damage <= 0 || monster.Invulnerable || !monster.HasMonsterArcticArmour
            || !MonsterArcticArmours.TryGetValue(monster, out var state)) return 1;
        if (now >= state.Until)
        {
            EndMonsterArcticArmour(area, monster.ObjectId, monster);
            return 1;
        }
        double factor;
        bool ended;
        lock (state)
        {
            factor = Math.Max(0, 100L + state.DamageChange) / 100d;
            ended = --state.Hits == 0;
        }
        if (ended) EndMonsterArcticArmour(area, monster.ObjectId, monster);
        return factor;
    }

    /// <summary>Clears kit-bound self-buffs and defensive state when a live monster is given a new kit.</summary>
    public static void ClearMonsterKitState(SpawnedMonster monster)
    {
        if (monster.ActiveArea is not { } area || monster.ObjectId is 0) return;
        MonsterSkills.ClearMonsterBuffsLocked(area, monster.ObjectId, monster);
    }

    static bool VaalArcticArmourCurrent(Player player, VaalArcticArmourState state, double at) =>
        state.Epoch == player.ProjectileEpoch && !player.Closed && !player.LeavingArea
        && player.PendingTransfer is null && player.PlayerLife > 0 && at < state.Until && state.Hits > 0;

    static bool VaalArcticArmourActive(Player player, double at) =>
        VaalArcticArmours.TryGetValue(player, out var state) && VaalArcticArmourCurrent(player, state, at);

    static void StartVaalArcticArmour(Player player, ushort skill, int castMs, double now)
    {
        var gem = SupportedSkill(player, skill);
        var stats = CharacterPlayerStats(player);
        int Own(uint key) => gem.Stats.GetValueOrDefault(key);
        int PlayerStat(uint key) => stats.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), PlayerStat, Own,
            DurationKinds(player, gem.Effect)) / RecipientEffectTime.Rate(1, PlayerStat);
        if (seconds <= 0 || Own(Stat.VaalArcticArmourNumberOfHitsAbsorbed) <= 0) return;
        EndVaalArcticArmour(player);
        var state = VaalArcticArmours.GetValue(player, _ => new(player.Area, player.ProjectileEpoch, now + seconds,
            now + castMs / 1000d, skill, Own(Stat.VaalArcticArmourNumberOfHitsAbsorbed),
            Own(Stat.VaalArcticArmourDamageTakenPlusPctFinalFromHits), Own(Stat.BaseManaRegenerationRatePerMinute),
            Own(Stat.BaseEnergyShieldRegenerationRatePerMinute)));
        player.Walk.Cancel(now);
        player.Area.Buffs.Set(player.Id, new(VaalArcticArmourIceRow, player.Id, skill,
            Values: [unchecked((uint)state.HitDamageChange)], U68: Buff.Seconds(seconds)));
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static void EndVaalArcticArmour(Player player)
    {
        if (!VaalArcticArmours.TryGetValue(player, out var state)) return;
        lock (state)
        {
            if (!VaalArcticArmours.TryGetValue(player, out var current) || !ReferenceEquals(current, state)) return;
            VaalArcticArmours.Remove(player);
            state.Area.Buffs.Clear(player.Id, VaalArcticArmourIceRow, player.Id);
            state.Area.Buffs.Clear(player.Id, VaalArcticArmourRecoveryRow, player.Id);
        }
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static void EndTimedSkillBuffs(Player player)
    {
        ClearBeheadBuff(player);
        ClearVaalCleaveBuffs(player);
        ClearLinkedPeerFlasks(player);
        EndVaalArcticArmour(player);
        EndVaalRighteousFire(player);
        ClearEnergyBlade(player, clearIntent: false);
        ClearAmbush(player);
        ClearConvergence(player);
        ClearRetributionConflux(player);
        ClearShapersPresence(player);
        ClearSteelworm(player);
        ClearWildSavagery(player);
        ClearInnervation(player);
        ClearShadeForm(player);
        ClearElementalAdaptation(player);
        ClearElementalWarding(player);
        ClearThirstForBlood(player);
        DissolutionOfTheFlesh.Reset(player);
        ClearCraftedAspects(player);
        ClearPetrificationStatue(player);
        ClearItemWalkTriggers(player);
        ClearItemShockedGrounds(player);
        ClearDancingDervishes(player);
        ClearDeepwaterItemSkills(player);
        ClearCrucibleBoneCorpses(player);
    }

    internal sealed class TimedSkillBuffCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, _) in BeheadBuffs) ClearBeheadBuff(player);
            foreach (var (player, _) in VaalCleaveExecutionerBuffs) ClearVaalCleaveExecutioner(player);
            foreach (var (player, _) in VaalCleaveStolenBuffs) ClearVaalCleaveStolen(player);
            foreach (var (player, _) in LinkedPeerFlasks) ClearLinkedPeerFlasks(player);
            foreach (var (player, _) in VaalArcticArmours) EndVaalArcticArmour(player);
            foreach (var (player, state) in VaalRighteousFires) EndVaalRighteousFire(player, state);
            foreach (var (player, _) in SelfBuffs)
                if (ClearEnergyBlade(player, clearIntent: false))
                {
                    EnergyBladeChanged(player);
                    _ = PublishEnergyBlade(player);
                }
            foreach (var (player, _) in ConvergenceWindows) ClearConvergence(player);
            foreach (var (player, _) in RetributionConflux) ClearRetributionConflux(player);
            foreach (var (player, _) in ShapersPresenceWindows) ClearShapersPresence(player);
            foreach (var (player, _) in AmbushBuffs) ClearAmbush(player);
            ClearAllSteelworms();
            // A ward granted before frames start uses the projectile clock, with no area timer to cancel.
            foreach (var (player, state) in SteelStates)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                if (state.WardOwner is { } owner) CancelSteelWards(player.Area, player.Id, state, owner);
            }
            foreach (var (player, _) in WildSavagery) ClearWildSavagery(player);
            foreach (var (player, _) in InnervationBuffs) ClearInnervation(player);
            foreach (var (player, _) in ShadeFormStates) ClearShadeForm(player);
            foreach (var (player, _) in ElementalAdaptation) ClearElementalAdaptation(player);
            ClearAllElementalWarding();
            ClearAllThirstForBlood();
            DissolutionOfTheFlesh.ResetAll();
            ClearAllGlimpseOfEternity();
            ClearAllCraftedAspects();
            ClearAllPetrificationStatues();
            ClearAllItemWalkTriggers();
            ClearAllItemShockedGrounds();
            ClearAllDancingDervishes();
            ClearAllDeepwaterItemSkills();
        }
    }

    public static Task VaalArcticArmourTick(Player player)
    {
        if (!VaalArcticArmours.TryGetValue(player, out var state)) return Task.CompletedTask;
        double now = AreaTime(player);
        bool end = false, presented = false;
        lock (state)
        {
            if (!VaalArcticArmours.TryGetValue(player, out var current) || !ReferenceEquals(current, state))
                return Task.CompletedTask;
            if (!VaalArcticArmourCurrent(player, state, now)) end = true;
            else if (!state.RecoveryPresented && now >= state.CastFinishes)
            {
                state.RecoveryPresented = true;
                presented = true;
                state.Area.Buffs.Set(player.Id, new(VaalArcticArmourRecoveryRow, player.Id, state.Skill,
                    Values: [(uint)state.ManaRegen, (uint)state.ShieldRegen], U68: Buff.Seconds(state.Until - now)));
            }
        }
        if (end) EndVaalArcticArmour(player);
        else if (presented) MarkPlayerStats(player, PlayerStatStep.Sources);
        return Task.CompletedTask;
    }

    static Dictionary<uint, int> WithVaalArcticArmour(Player player, Dictionary<uint, int> stats)
    {
        double now = AreaTime(player);
        if (!VaalArcticArmours.TryGetValue(player, out var state) || !VaalArcticArmourCurrent(player, state, now))
            return stats;
        StatsChangeIn((now < state.CastFinishes ? state.CastFinishes : state.Until) - now);
        stats[Stat.IsFrozen] = 1;
        stats[Stat.YouCountAsFrozen] = 1;
        if (now < state.CastFinishes) return stats;
        long effectiveness = Math.Max(0L, 100L + stats.GetValueOrDefault(Stat.BuffEffectOnSelfPlusPct));
        Add(Stat.BaseManaRegenerationRatePerMinute, state.ManaRegen * effectiveness / 100);
        Add(Stat.BaseEnergyShieldRegenerationRatePerMinute, state.ShieldRegen * effectiveness / 100);
        return stats;

        void Add(uint key, long amount) => stats[key] = ActorScale.Saturate(stats.GetValueOrDefault(key) + amount);
    }

    static (int Physical, int Other, int Chaos) VaalArcticArmourHit(Player player,
        int physical, int other, int chaos, double at)
    {
        if (((long)physical + other + chaos) <= 0 || !VaalArcticArmours.TryGetValue(player, out var state))
            return (physical, other, chaos);
        long percent;
        bool exhausted;
        lock (state)
        {
            if (!VaalArcticArmours.TryGetValue(player, out var current) || !ReferenceEquals(current, state)
                || !VaalArcticArmourCurrent(player, state, at))
                return (physical, other, chaos);
            percent = Math.Max(0, 100L + state.HitDamageChange);
            exhausted = --state.Hits == 0;
        }
        if (exhausted) EndVaalArcticArmour(player);
        int Kept(int value) => (int)Math.Clamp(value * percent / 100, 0, int.MaxValue);
        return (Kept(physical), Kept(other), Kept(chaos));
    }
}
