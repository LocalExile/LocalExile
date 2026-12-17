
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

    sealed class MonsterArcticArmour(double until, int hits, int damageChange)
    {
        public readonly double Until = until;
        public readonly int DamageChange = damageChange;
        public int Hits = hits;
    }

    static readonly RuleTable<SpawnedMonster, MonsterArcticArmour> MonsterArcticArmours = new();

    static bool MonsterArcticArmourActive(SpawnedMonster monster, double now) =>
        MonsterArcticArmours.TryGetValue(monster, out var state) && now < state.Until;

    internal static void StartMonsterArcticArmour(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, MonsterSkillUse use)
    {
        int hits = use.Stats.GetValueOrDefault(Stat.VaalArcticArmourNumberOfHitsAbsorbed);
        int change = use.Stats.GetValueOrDefault(Stat.VaalArcticArmourDamageTakenPlusPctFinalFromHits);
        System.Diagnostics.Debug.Assert(hits > 0 && change < 0);
        if (hits <= 0 || use.Seconds <= 0) return;
        using var mutation = ProjectileMutation(player);
        if (!MonsterPresent(player, id, monster)) return;
        var area = player.Area;
        double now = AreaTime(player);
        MonsterArcticArmours.Remove(monster);
        var state = MonsterArcticArmours.GetValue(monster, _ => new(now + use.Seconds, hits, change));
        monster.Walk.Cancel(now);
        area.Buffs.Set(id, new(VaalArcticArmourIceRow, id, attack.SkillId,
            Values: [unchecked((uint)change)], U68: Buff.Seconds(use.Seconds)));
        area.Timers.Add(new AreaTimer
        {
            EndFrame = area.Frame + AreaDelayFrames(use.Seconds),
            Source = CombatLifetime,
            OnEnd = _ =>
            {
                if (MonsterArcticArmours.TryGetValue(monster, out var active) && ReferenceEquals(active, state))
                    EndMonsterArcticArmour(area, id, monster);
            },
        }, area.Frame);
    }

    static void EndMonsterArcticArmour(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!MonsterArcticArmours.Remove(monster)) return;
        if (ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster))
            area.Buffs.Clear(id, VaalArcticArmourIceRow, id);
    }

    static double MonsterArcticArmourHit(GameArea area, SpawnedMonster monster, int damage, double now)
    {
        if (damage <= 0 || monster.Invulnerable || !MonsterArcticArmours.TryGetValue(monster, out var state)
            || now >= state.Until) return 1;
        if (--state.Hits == 0) EndMonsterArcticArmour(area, monster.ObjectId, monster);
        return Math.Max(0, 100L + state.DamageChange) / 100d;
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
        ClearEnergyBlade(player);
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
                if (ClearEnergyBlade(player))
                {
                    EnergyBladeChanged(player);
                    _ = PublishEnergyBlade(player);
                }
            foreach (var (player, _) in ConvergenceWindows) ClearConvergence(player);
            foreach (var (player, _) in RetributionConflux) ClearRetributionConflux(player);
            foreach (var (player, _) in ShapersPresenceWindows) ClearShapersPresence(player);
            foreach (var (player, _) in AmbushBuffs) ClearAmbush(player);
            ClearAllSteelworms();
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
