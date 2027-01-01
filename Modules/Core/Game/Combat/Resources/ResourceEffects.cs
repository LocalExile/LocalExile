using System.Collections.Concurrent;
using GameServer.Core.World;
using GameServer.Modding;

/// <summary>Rule-owned resources, separate from the animated-actor runtime and its worker.</summary>
public sealed class ResourceEffectsState(IModuleLifetime? rules, IModuleLifetime? source, Player? player = null) : ITransferCombatState
{
    public IModuleLifetime? Rules { get; } = rules;
    public IModuleLifetime? Source { get; } = source;
    public long Generation;
    public readonly ManaRecoupState Mana = new(player?.UtilityFlaskEffects);
    internal readonly PriorityQueue<uint, double> DelayedHitLifeLoss = new();
    public readonly TimedBlind PlayerBlind = new();
    internal FlameTouchedState? FlameTouched;
    internal VaalTemptationState? Temptation;
    internal Dictionary<GemSourceLifetimes.SourceLifetime, double>? VaalTailwindUses;
    internal double MinionLifeLossCarry, MinionShieldLossCarry;
    internal int TawhanukuPaidSpells;
    public readonly Dictionary<uint, (SpawnedMonster Target, TimedBlind Blind)> Targets = [];
    readonly HashSet<(uint Actor, ushort Buff)> retired = [];
    internal struct KalisaState
    {
        internal uint Mana;
        internal double Until;
        internal readonly bool Started => Mana != 0 || Until > 0;
        internal readonly (uint Mana, double Remaining) Capture(double at) => (Mana, Math.Max(0, Until - at));
        internal void Restore((uint Mana, double Remaining) value, double at)
        {
            Mana = value.Mana;
            Until = value.Remaining > 0 ? at + value.Remaining : 0;
        }
    }
    internal KalisaState Kalisa, ReplicaKalisa, FoulbornKalisa;
    public sealed record Snapshot(ManaRecoupState.Carried Mana, (double Seconds, int Less)[] Blind,
        PhysicalAegisState.Carried? Aegis, Game.CarriedSiphoning? Siphoning, Game.CarriedAvatar? Avatar = null,
        Game.CarriedHerEmbrace? HerEmbrace = null, Game.CarriedElusive? Elusive = null,
        Game.CarriedChargeDegeneration? ChargeDegeneration = null,
        Game.CarriedRecentHitLifeLoss? RecentHitLifeLoss = null, ReservationState.PausedCatCycle? Cat = null)
    {
        internal (uint Mana, double Remaining) Kalisa { get; init; }
        internal (uint Mana, double Remaining) ReplicaKalisa { get; init; }
        internal (uint Mana, double Remaining) FoulbornKalisa { get; init; }
        public (uint Amount, double Remaining)[] DelayedHitLifeLoss { get; init; } = [];
        internal WornGrantedSkills.Grant[] CraftedAspects { get; init; } = [];
        internal VaalTemptationState.Snapshot? Temptation { get; init; }
        internal int TawhanukuPaidSpells { get; init; }
    }
    public Snapshot? TransferCheckpoint;
    public bool Loading;
    public IReadOnlyCollection<(uint Actor, ushort Buff)> RetiredBuffs => retired;

    public TimedBlind TargetBlind(uint id, SpawnedMonster target)
    {
        if (Targets.TryGetValue(id, out var old) && ReferenceEquals(old.Target, target)) return old.Blind;
        if (old.Blind is { Buff: > 0 } blind) retired.Add((id, blind.Buff));
        var value = new TimedBlind(keepHistory: true); Targets[id] = (target, value); return value;
    }
    public Snapshot Capture(double at) => new(Mana.Capture(at), PlayerBlind.Capture(at),
        player?.PhysicalAegis.Capture(at), player is null ? null : Game.CaptureSiphoning(player, at),
        player is null ? null : Game.CaptureAvatarOfFire(player, at),
        player is null ? null : Game.CaptureHerEmbrace(player, at),
        player is null ? null : Game.CaptureElusive(player, at),
        player is null ? null : Game.CaptureChargeDegeneration(player, at),
        player is null ? null : Game.CaptureRecentHitLifeLoss(player, at),
        player is null ? null : Game.CaptureCatCycle(player, at))
    {
        DelayedHitLifeLoss = [.. DelayedHitLifeLoss.UnorderedItems.Select(loss =>
            (loss.Element, Math.Max(0, loss.Priority - at)))],
        Kalisa = Kalisa.Capture(at),
        ReplicaKalisa = ReplicaKalisa.Capture(at),
        FoulbornKalisa = FoulbornKalisa.Capture(at),
        CraftedAspects = player is null ? [] : Game.CaptureCraftedAspects(player),
        Temptation = Temptation?.Capture(at),
        TawhanukuPaidSpells = TawhanukuPaidSpells,
    };
    public void CollectRetiredTargets(Player player)
    {
        foreach (var (id, value) in Targets.ToArray())
            if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), value.Target))
            {
                if (value.Blind.Buff != 0) retired.Add((id, value.Blind.Buff));
                Targets.Remove(id);
            }
        player.RetiredResourceBuffs.UnionWith(retired); retired.Clear();
    }
    public void Freeze(double at)
    {
        TransferCheckpoint = Capture(at);
        if (player is not null) Game.PauseRecentHitLifeLoss(player, at);
    }
    public void Resume(double at)
    {
        // A refused transfer resumes the live draft, discarding loading earnings rather than paying catch-up.
        if (player is not null && TransferCheckpoint?.Siphoning is { } siphoning)
            Game.RestoreSiphoning(player, siphoning, at);
        if (player is not null && TransferCheckpoint?.Avatar is { } avatar)
            Game.RestoreAvatarOfFire(player, avatar, at);
        if (player is not null && TransferCheckpoint?.HerEmbrace is { } embrace)
            Game.RestoreHerEmbrace(player, embrace, at);
        if (player is not null && TransferCheckpoint?.Elusive is { } elusive)
            Game.RestoreElusive(player, elusive, at);
        if (player is not null && TransferCheckpoint?.ChargeDegeneration is { } degeneration)
            Game.RestoreChargeDegeneration(player, degeneration, at);
        if (player is not null) Game.RestoreRecentHitLifeLoss(player, TransferCheckpoint?.RecentHitLifeLoss, at);
        if (player is not null) Game.RestoreCatCycle(player, TransferCheckpoint?.Cat);
        if (TransferCheckpoint is { } snapshot)
        {
            TawhanukuPaidSpells = snapshot.TawhanukuPaidSpells;
            if (player is not null) Game.RestoreCraftedAspects(player, snapshot.CraftedAspects);
            RestoreDelayedHitLifeLoss(snapshot, at);
            RestoreKalisa(snapshot, at);
        }
        RestoreTemptation(TransferCheckpoint?.Temptation, at);
        Mana.Take(at); Mana.DiscardRecoveryFraction(); PlayerBlind.Read(at); TransferCheckpoint = null;
    }
    public void Restore(Snapshot value, double at)
    {
        Mana.Restore(value.Mana, at); PlayerBlind.Restore(value.Blind, at);
        TawhanukuPaidSpells = value.TawhanukuPaidSpells;
        if (player is not null && value.Aegis is { } aegis) player.PhysicalAegis.Restore(aegis, this, at);
        if (player is not null && value.Siphoning is { } siphoning) Game.RestoreSiphoning(player, siphoning, at);
        if (player is not null && value.Avatar is { } avatar) Game.RestoreAvatarOfFire(player, avatar, at);
        if (player is not null && value.HerEmbrace is { } embrace) Game.RestoreHerEmbrace(player, embrace, at);
        if (player is not null && value.Elusive is { } elusive) Game.RestoreElusive(player, elusive, at);
        if (player is not null && value.ChargeDegeneration is { } degeneration) Game.RestoreChargeDegeneration(player, degeneration, at);
        if (player is not null) Game.RestoreRecentHitLifeLoss(player, value.RecentHitLifeLoss, at);
        if (player is not null) Game.RestoreCatCycle(player, value.Cat);
        if (player is not null) Game.RestoreCraftedAspects(player, value.CraftedAspects);
        RestoreDelayedHitLifeLoss(value, at);
        RestoreKalisa(value, at);
        RestoreTemptation(value.Temptation, at);
    }

    void RestoreKalisa(Snapshot value, double at)
    {
        Kalisa.Restore(value.Kalisa, at);
        ReplicaKalisa.Restore(value.ReplicaKalisa, at);
        FoulbornKalisa.Restore(value.FoulbornKalisa, at);
    }

    void RestoreDelayedHitLifeLoss(Snapshot value, double at)
    {
        DelayedHitLifeLoss.Clear();
        foreach (var (amount, remaining) in value.DelayedHitLifeLoss) DelayedHitLifeLoss.Enqueue(amount, at + remaining);
    }

    void RestoreTemptation(VaalTemptationState.Snapshot? value, double at)
    {
        if (player is null) return;
        Temptation?.Clear(player);
        Temptation = value is null ? null : new VaalTemptationState(player, value, at);
    }
    public void Clear()
    {
        MinionLifeLossCarry = MinionShieldLossCarry = 0;
        TawhanukuPaidSpells = 0;
        VaalTailwindUses = null;
        Kalisa = ReplicaKalisa = FoulbornKalisa = default;
        if (player is not null)
        {
            if (player.Frames.Area?.Buffs.Has(player.Id, Game.KalisaBuffRow, player.Id) == true)
                player.Area.Buffs.Clear(player.Id, Game.KalisaBuffRow, player.Id);
            if (player.Frames.Area?.Buffs.Has(player.Id, Game.ReplicaKalisaBuffRow, player.Id) == true)
                player.Area.Buffs.Clear(player.Id, Game.ReplicaKalisaBuffRow, player.Id);
            Temptation?.Clear(player);
            Temptation = null;
            Game.RetireNotableEffects(player);
            Game.RetireAvatarOfFire(player);
            Game.RetireHerEmbrace(player);
            Game.RetireFlameTouched(player, this);
            Game.RetireRecentHitLifeLoss(player);
            Game.RetireElusive(player);
            if (Game.ChargeSessions.TryGetValue(player, out var charges)) charges.Degeneration.Clear(Game.ResourceEffectsTime(player));
            player.RetiredPhysicalAegisBuffs.UnionWith(player.PhysicalAegis.Retire());
            if (player.Unhinged.Retire() is ushort unhingedBuff and not 0)
                player.RetiredUnhingedBuffs.Add(unhingedBuff);
        }
        if (PlayerBlind.Buff != 0 && player is not null) retired.Add((player.Id, PlayerBlind.Buff));
        foreach (var (id, value) in Targets)
        {
            if (value.Blind.Buff == 0 && value.Blind.Sent.Less <= 0) continue;
            // A departing connection has no later presentation pass. Aura-only sources have no timed buff.
            if (player is not null && (player.Closed || player.LeavingArea || player.RageRetired))
                Game.RetireBlind(player, id);
            else retired.Add((id, value.Blind.Buff));
        }
        // Accepted flask records contain only Gateway data. Game retirement hands them to the next writer;
        // explicit/source/death/connection retirement keeps the existing copied-effect cleanup policy.
        if (player is not null && (Rules is not { IsActive: false } || Source is { IsActive: false }
            || player.Closed || player.RageRetired))
        {
            foreach (var effect in player.FlaskEffects.End(e => e.CopyManaToLife))
                if (effect.Buff != 0) retired.Add((player.Id, effect.Buff));
            // A recovery unique flask's own icon goes with the last of its use's effects.
            if (player.Frames.Area is not null) Game.EndRecoveryUniqueFlaskBuffs(player);
        }
        Mana.Clear(); PlayerBlind.Clear(); Targets.Clear(); DelayedHitLifeLoss.Clear(); TransferCheckpoint = null;
    }
}

public static partial class Game
{
    static readonly string[] ChaosSelfLossInputs = ["pool", "pct"];

    static long ComputeChaosSkillSelfLoss(uint pool, int pct)
    {
        long code = (long)pool * Math.Min(pct, 100) / 100;
        return !Quantities.HasOverrides ? code
            : (long)Math.Clamp(Quantities.Of("wave12_chaos_skill_self_loss", code, ChaosSelfLossInputs, [pool, pct]), 0, pool);
    }

    static readonly ResourceEffectsState RetiredResourceEffects = new(null, null);
    public static ResourceEffectsState ResourceEffectsOf(Player player)
    {
        if (!CurrentGameRules || player.Closed || player.RageRetired || player.PlayerLife == 0) return RetiredResourceEffects;
        var owner = CombatLifetime!;
        var source = AscendancyPolicies.SourceOwner(player);
        if (player.ResourceEffectsState is ResourceEffectsState state && ReferenceEquals(state.Rules, owner)
            && ReferenceEquals(state.Source, source) && player.ResourceEffectsLease.Current(owner, source, state, state.Generation))
            return state;
        player.RetireResourceEffects();
        state = new(owner, source, player); player.ResourceEffectsState = state;
        if (player.ResourceEffectsLease.Bind(player, owner, source, state, out long generation))
        { state.Generation = generation; return state; }
        player.RetireResourceEffects(); return RetiredResourceEffects;
    }
    public static bool ResourceEffectsCurrent(Player player, ResourceEffectsState state) => CurrentGameRules
        && !player.Closed && !player.RageRetired && ReferenceEquals(player.ResourceEffectsState, state)
        && ReferenceEquals(state.Source, AscendancyPolicies.SourceOwner(player)) && state.Rules is { IsActive: true } owner
        && player.ResourceEffectsLease.Current(owner, state.Source, state, state.Generation);

    public static double ResourceEffectsTime(Player player)
    {
        if (player.ResourceEffectsState is ResourceEffectsState { Loading: true }) return 0;
        return player.LeavingArea && player.RampageTransferAt is double at ? at
            : player.ProjectileRuntimeState is { Active: true } runtime ? runtime.NowTicks / 120000d : AreaTime(player);
    }
    static void TawhanukuOnPaidSpellLocked(Player player, int effect, long total, IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.GainSpellCostAsEnergyShieldEveryFifthCast) <= 0)
        {
            if (player.ResourceEffectsState is ResourceEffectsState { TawhanukuPaidSpells: > 0 } old
                && ResourceEffectsCurrent(player, old)) old.TawhanukuPaidSpells = 0;
            return;
        }
        if (total <= 0 || !SkillsFor(player).IsSpell(effect)) return;
        var state = ResourceEffectsOf(player);
        // The current client description specifies every third paid spell.
        if (!ResourceEffectsCurrent(player, state) || ++state.TawhanukuPaidSpells < 3) return;
        state.TawhanukuPaidSpells = 0;
        uint before = player.EnergyShield.Current;
        player.EnergyShield.Recover((uint)Math.Min(uint.MaxValue, total), EnergyShieldGainCeiling(player));
        if (player.EnergyShield.Current != before) player.Frames.Area?.Life.Resend(player);
    }

    static void LifeSpentForArcaneSurge(Player player, uint amount, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (amount == 0 || player.LeavingArea || player.PlayerLife == 0 || !CurrentGameRules) return;
        var state = ResourceEffectsOf(player);
        if (ResourceEffectsCurrent(player, state) && state.Mana.LifeForArcaneSurge(amount, stats.GetValueOrDefault(Stat.GainArcaneSurgeOn200LifeSpent)))
            GainArcaneSurgeLocked(player, now);
    }

    public static void ManaSpentLocked(Player player, uint amount, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (amount == 0 || player.LeavingArea || player.PlayerLife == 0 || !CurrentGameRules) return;
        player.RecentEvents.RecordAmount(StatConditions.SpentMana, ResourceEffectsTime(player), amount);
        SigilManaSpent(player, amount, AreaTime(player));
        RecordArcaneWakeManaSpentLocked(player, amount, AreaTime(player));
        RecordZerphiManaSpentLocked(player, amount, AreaTime(player));
        var state = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, state)) return;
        int Get(uint key) => playerStats.GetValueOrDefault(key);
        RecordKalisaMana(player, ref state.Kalisa, amount, Get(Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana), KalisaBuffRow);
        StepHierophantArcaneSurgeManaSpendLocked(player, playerStats, amount, ResourceEffectsTime(player));
        RecordKalisaMana(player, ref state.ReplicaKalisa, amount, Get(Stat.GainAreaOfEffectPlusPctFor2SecondsWhenYouSpend800Mana), ReplicaKalisaBuffRow);
        bool reducedCost = Get(Stat.BaseManaCostEfficiencyPlusPctFor2SecondsWhenYouSpend800Mana) != 0
            || Get(Stat.ManaCostPlusPctFor2SecondsWhenYouSpend800Mana) != 0;
        RecordKalisaMana(player, ref state.FoulbornKalisa, amount, reducedCost ? 1 : 0, 0);
        if (state.Mana.ManaForOnslaught(amount, Get(Stat.GainOnslaughtOn200ManaSpent))
            && KillOnslaughtOf(player).Gain(AreaTime(player), RecentlySeconds))
            MarkPlayerStats(player, PlayerStatStep.Onslaught);
        long gain = state.Mana.Spent(amount, Get(ManaRecoveryRules.RagePer200));
        if (gain > 0) player.Rage.Gain(gain, ResourceEffectsTime(player), RageStats.Inputs(player, Get), Get(Stat.HasSoulGainPrevention) != 0);
        var (frenzy, power) = state.Mana.SpentForCharges(amount, Get(Stat.GainXFrenzyChargesAfterSpending200Mana),
            Get(Stat.LocalDisplayGainPowerChargeOnSpendingMana) > 0 ? 1 : 0);
        if (frenzy > 0) ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, frenzy, "mana spent"));
        if (power > 0) ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Power, power, "mana spent"));
    }
    internal const ushort KalisaBuffRow = 975, ReplicaKalisaBuffRow = 1625;

    static void RecordKalisaMana(Player player, ref ResourceEffectsState.KalisaState counter, uint amount, int bonus, ushort row)
    {
        if (bonus <= 0)
        {
            if (row != 0 && counter.Until > 0) player.Area.Buffs.Clear(player.Id, row, player.Id);
            counter = default;
            return;
        }
        ulong spent = (ulong)counter.Mana + amount;
        counter.Mana = (uint)(spent % 800);
        if (spent < 800) return;
        counter.Until = ResourceEffectsTime(player) + 2;
        if (row != 0) player.Area.Buffs.Set(player.Id, new(row, player.Id, Values: [(uint)bonus], U68: Buff.Seconds(2)));
        InvalidatePlayerStatSources(player);
    }

    static double KalisaRemaining(Player player, ref ResourceEffectsState.KalisaState counter, int bonus)
    {
        if (bonus <= 0 || player.PlayerLife == 0)
        {
            counter = default;
            return 0;
        }
        double remaining = counter.Until - ResourceEffectsTime(player);
        if (remaining > 0) return remaining;
        counter.Until = 0;
        return 0;
    }

    static void PresentKalisa(Player player)
    {
        var state = player.ResourceEffectsState as ResourceEffectsState;
        if (state is not null && (state.Kalisa.Until > 0 || state.ReplicaKalisa.Until > 0) && ResourceEffectsCurrent(player, state))
        {
            var stats = StatSourceValues(player);
            Present(ref state.Kalisa, KalisaBuffRow, stats.GetValueOrDefault(Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana));
            Present(ref state.ReplicaKalisa, ReplicaKalisaBuffRow, stats.GetValueOrDefault(Stat.GainAreaOfEffectPlusPctFor2SecondsWhenYouSpend800Mana));
        }
        else
        {
            Clear(KalisaBuffRow);
            Clear(ReplicaKalisaBuffRow);
        }

        void Present(ref ResourceEffectsState.KalisaState counter, ushort row, int bonus)
        {
            double remaining = KalisaRemaining(player, ref counter, bonus);
            if (remaining > 0)
                player.Area.Buffs.Keep(player.Id, new(row, player.Id, Values: [(uint)bonus], U68: Buff.Seconds(remaining)));
            else Clear(row);
        }

        void Clear(ushort row)
        {
            if (player.Area.Buffs.Has(player.Id, row, player.Id))
                player.Area.Buffs.Clear(player.Id, row, player.Id);
        }
    }

    public static void SettleFullManaLocked(Player player, double at)
    {
        if (player.ResourceEffectsState is ResourceEffectsState state && ResourceEffectsCurrent(player, state)
            && player.PlayerMana >= UnreservedMana(player))
        { state.Mana.Take(at); state.Mana.DiscardRecoveryFraction(); }
    }
    static void RecordUsedSkillLocked(Player player, double now, int effect = -1, bool activated = true, ushort? manualSkill = null,
        bool triggered = false, uint manaCost = 0)
    {
        bool affectsSpeed = MapSkillActionSpeedPerUse(player) != 0;
        bool affectsCost = MapSkillCostPerUse(player) != 0;
        if (affectsSpeed || affectsCost)
        {
            player.RecentEvents.RecordAmount(StatConditions.UsedSkill, now);
            if (affectsSpeed && (!player.Connection.LockstepClient || !player.Frames.Running))
            {
                player.ApplyMovementSpeedAt(now);
                if (player.Frames is { Running: true, Area: { } area })
                    AfterSeconds(player, RecentEvents.WindowSeconds, () =>
                    {
                        if (!player.LeavingArea && ReferenceEquals(player.Frames.Area, area))
                            player.ApplyMovementSpeedAt(AreaTime(player));
                    });
            }
        }
        else player.RecentEvents.Record(StatConditions.UsedSkill, now);
        if (activated && effect >= 0)
        {
            var skills = SkillsFor(player);
            if (skills.IsAttack(effect)) player.RecentEvents.Record(StatConditions.UsedAttack, now);
            if (skills.IsSpell(effect) && !skills.IsAttack(effect)) player.RecentEvents.Record(StatConditions.CastSpell, now);
        }
        var raw = StatSourceValues(player);
        if (activated && effect >= 0)
        {
            if (raw.GetValueOrDefault(Stat.SelfFireDamageOnSkillUse) is > 0 and var selfFire)
            {
                ApplyImmediateSelfHitLocked(player, DamagePacket.Of(DamageType.Fire, selfFire, selfFire), now,
                    "death from fire damage on skill use");
                if (player.PlayerLife == 0) return;
            }
            if (raw.GetValueOrDefault(Stat.EnergyShieldRechargesOnSkillUseChancePct) is > 0 and var recharge
                && RandomRolls.Chance(recharge, 100, AreaRng(player)))
                player.EnergyShield.StartRecharge(now, raw.GetValueOrDefault);
        }
        // Caster Mastery: "25% chance to open nearby Chests when you Cast a Spell" (direct spell casts only; not totems, traps or mines).
        if (activated && effect >= 0 && manualSkill is ushort castSkill
            && raw.GetValueOrDefault(Stat.OpenNearbyChestsOnCastChancePct) is > 0 and var chestChance)
        {
            var skills = SkillsFor(player);
            if (skills.IsSpell(effect) && !skills.IsAttack(effect)
                && !skills.HasType(effect, "SummonsTotem") && !skills.HasType(effect, "Trapped") && !skills.HasType(effect, "RemoteMined")
                && !skills.HasType(effect, "Triggered") && !skills.HasType(effect, "InbuiltTrigger"))
            {
                var supported = SupportedSkill(player, castSkill);
                if (supported.Stats.GetValueOrDefault(Stat.IsTotem) == 0 && PlacedKind(supported) is (false, false)
                    && !supported.Supports.Any(s => s.Effect.Added.Contains(36))
                    && GameServer.Core.World.RandomRolls.Chance(chestChance, 100, AreaRng(player)))
                {
                    var chestAt = player.Walk.Position(now);
                    ProjectilesFor(player).Enqueue(async () =>
                    {
                        if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0)
                            await GameEvents.RunChestsOpened(player, chestAt, Slayer.NearbyRadius);
                    });
                }
            }
        }
        if (activated && effect >= 0) BlindOnElementalSkillUseLocked(player, effect, now, raw);
        if (activated && !triggered && effect >= 0 && player.PlayerLife > 0)
        {
            // The ongoing toggle only has a paid mana press when the first drain actually
            // took mana. Preserve other spells' existing manual-cast rules.
            if (manualSkill is ushort manual && (manaCost > 0 || !IsBladefallTrarthus(effect)))
                OnManualSpellCastLocked(player, manual, effect, raw, now);
            OnUniqueHitSkillUseLocked(player, manaCost, raw, now);
        }
        ApplySiphoningSkillUseLocked(player, now, raw);
        if (activated && effect >= 0
            && raw.GetValueOrDefault(Stat.RecoverPctOfMaximumManaOver1SecondOnGuardSkillUse) is > 0 and var manaPercent
            && SkillsFor(player).IsGuard(effect))
        {
            var state = ResourceEffectsOf(player);
            if (ResourceEffectsCurrent(player, state))
                state.Mana.RecoverOver(ResourceEffectsTime(player),
                    player.Pools.Mana * (decimal)manaPercent / 100m, 1, ManaRecoupRate(PlayerStatValues(player).GetValueOrDefault));
        }
        // Chaos Mastery: "Lose 10% of Life and Energy Shield when you use a Chaos Skill" (of maximum; Life stays at 1 or more).
        if (activated && effect >= 0
            && raw.GetValueOrDefault(Stat.LosePctOfLifeAndEnergyShieldWhenYouUseAChaosSkill) is > 0 and var lifeShieldPct
            && player.PlayerLife > 0 && SkillsFor(player).HasType(effect, "Chaos"))
        {
            long lifeLoss = ComputeChaosSkillSelfLoss(player.PlayerMaxLife, lifeShieldPct);
            player.PlayerLife -= (uint)Math.Min(player.PlayerLife - 1L, lifeLoss);
            double shieldCarry = 0;
            player.EnergyShield.Lose(ComputeChaosSkillSelfLoss(player.EnergyShield.Maximum, lifeShieldPct), ref shieldCarry);
            player.Frames.Area?.Life.Resend(player);
        }
        long loss = activated ? Math.Max(0, raw.GetValueOrDefault(Stat.LoseXManaWhenYouUseSkill)) : 0;
        if (activated && raw.GetValueOrDefault(Stat.LosePctOfManaWhenYouUseAnAttackSkill) is > 0 and var percent
            && (effect < 0 || SkillsFor(player).IsAttack(effect)))
            loss += (long)player.Pools.Mana * Math.Min(percent, 100) / 100;
        if (activated && raw.GetValueOrDefault(Stat.Lose10PctOfMaximumManaOnSkillUsePctChance) is > 0 and var lose10Chance
            && RandomRolls.Chance(lose10Chance, 100, AreaRng(player)))
            loss += ComputeLose10PctMaxMana(player.Pools.Mana, LeagueFor(player));
        if (loss > 0 && player.PlayerMana != 0)
        {
            uint before = player.PlayerMana, maximum = player.Pools.Mana;
            uint after = before - (uint)Math.Min(before, loss);
            player.PlayerMana = after;
            if (maximum > 0 && (before >= maximum && after < maximum
                || (long)before * 2 > maximum && (long)after * 2 <= maximum))
            {
                EnsureConditionalItemPools(player);
                player.AuraStatsDirty = true;
            }
            player.Frames.Area?.Life.Resend(player);
        }
        int chance = raw.GetValueOrDefault(Stat.Recover10PctOfMaximumManaOnSkillUsePct);
        if (raw.GetValueOrDefault(Stat.Recover10PctManaOnSkillUsePctChanceWhileAffectedByClarity) is int clarity and not 0
            && AffectingAuras(player).Any(a => a.AffectsSelf && a.EffectId == "Clarity"))
            chance = ActorScale.Saturate((long)chance + clarity);
        if (chance <= 0 || ManaRecoveryBlocked(player, now)) return;

        uint cap = (uint)UnreservedMana(player);
        if (player.PlayerMana < cap && RandomRolls.Chance(chance, 100, AreaRng(player)))
            player.PlayerMana = (uint)Math.Min(cap, (ulong)player.PlayerMana + (ulong)player.Pools.Mana / 10);
    }

    public static void DiscardResourceLoadingRecovery(Player player, double now)
    {
        if (player.ResourceEffectsState is ResourceEffectsState state && ResourceEffectsCurrent(player, state))
        { state.Mana.Take(now); state.Mana.DiscardRecoveryFraction(); }
    }
    public static bool CompleteResourceRecoveryLocked(Player player, double from, double now,
        IReadOnlyDictionary<uint, int> stats, double earnedMana, uint manaBefore, uint manaCap, ref double manaCarry) =>
        CompleteResourceRecoveryLocked(player, from, now, stats, earnedMana, manaBefore, manaCap, ref manaCarry, 0,
            manaRegen: earnedMana);

    static bool CompleteResourceRecoveryLocked(Player player, double from, double now,
        IReadOnlyDictionary<uint, int> stats, double earnedMana, uint manaBefore, uint manaCap, ref double manaCarry,
        double manaSpent, bool manaIntegratedBySource = false, double bladefallMana = 0,
        System.Runtime.CompilerServices.StrongBox<double>? lifeRecoveryCover = null,
        double manaRegen = 0, double manaLeech = 0, double manaFlask = 0)
    {
        if (player.WitchbaneImmunityUntil is > 0 and var expiry && now >= expiry)
        {
            player.WitchbaneImmunityUntil = 0;
            if (HasMapHexes(MapModsOf(player))) RecomputePoolsAndSpeed(player);
            MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
        }
        AdvanceWardLocked(player, now);
        AdvancePlayerAilmentsLocked(player, from, now, stats, lifeRecoveryCover);
        uint lifeBeforeResourceDamage = player.PlayerLife;
        if (player.PlayerLife > 0) AdvanceSiphoningDamageLocked(player, now, stats);
        if (player.PlayerLife > 0) AdvanceHerEmbraceDamageLocked(player, now, stats);
        if (player.PlayerLife > 0) AdvanceFlameTouchedDamage(player, now, stats);
        if (player.PlayerLife > 0) AdvanceUtilityFlaskChaosDamageLocked(player, now, stats);
        if (player.PlayerLife > 0) AdvanceChargeDegenerationLocked(player, now, stats);
        RecordRechargeLifeDamage(player, (long)lifeBeforeResourceDamage - player.PlayerLife, now, stats);
        if (player.PlayerLife > 0) AdvanceRageLifeLossLocked(player, stats, now);
        if (player.PlayerLife > 0) AdvanceVaalTemptationLocked(player, from, now, stats);
        if (player.PlayerLife > 0) AdvanceRecentHitLifeLossLocked(player, now);
        if (player.PlayerLife > 0) AdvanceDelayedHitLifeLossLocked(player, now);
        if (player.PlayerLife > 0) AdvanceMinionPoolLossLocked(player, from, now, stats);
        if (player.PlayerLife > 0) AdvanceUniqueTriggerDegenAndRegenLocked(player, from, now, stats);
        if (player.PlayerLife > 0) AdvanceUniqueHitEffectsLocked(player, from, now, stats);
        if (player.PlayerLife > 0) AdvanceKalandraDegenLocked(player, from, now, stats);
        if (player.PlayerLife > 0) AdvanceUniqueKeystoneEffectsLocked(player, from, now, stats);
        if (player.PlayerLife == 0)
        {
            manaCarry = 0; LeechOf(player).Clear(now); FortificationOf(player).Clear();
            player.EnergyShield.Empty(); ClearWardBreakOnDeath(player); return false;
        }
        var state = ResourceEffectsOf(player);
        double recoup = ResourceEffectsCurrent(player, state) ? state.Mana.Take(now)
            * PanelStats.FinalRecoverySpeedMultiplier(stats.GetValueOrDefault, Stat.ManaRecoverySpeedPlusPctFinalFromMap) : 0;
        if ((manaIntegratedBySource ? SiphonBlocksManaRecovery(player) : NonStatManaRecoveryBlocked(player, now))
            || stats.GetValueOrDefault(Stat.NoManaRecovery) != 0)
        {
            recoup = 0;
            earnedMana = Math.Min(earnedMana, 0);
            manaRegen = manaLeech = manaFlask = 0;
            manaCarry = Math.Min(manaCarry, 0);
        }
        // Decide exhaustion before clamping to zero, including fractional recovery, recoup
        // and concurrent drains. A pool already at zero need not cause a stat transition.
        if (bladefallMana > 0 && player.BladefallTrarthus is { PaysLife: false } blades)
        {
            double available = player.PlayerMana + manaCarry + earnedMana + recoup;
            blades.OutOfMana = available + 1e-9 < manaSpent;
            // Keep fractional notifications separate from the press credit and shield payment.
            double paid = blades.ManaNotificationCarry + Math.Clamp(available - (manaSpent - bladefallMana), 0, bladefallMana);
            uint whole = (uint)Math.Min(Math.Floor(paid), uint.MaxValue);
            blades.ManaNotificationCarry = paid - whole;
            if (whole > 0)
            {
                ManaSpentLocked(player, whole, stats);
                SupportManaSpentLocked(player, blades.Skill, SupportedSkill(player, blades.Skill).Stats, whole, now);
            }
        }
        // Advance from live PlayerMana so Chaos DoT Mana-before-Life drain applied above is preserved.
        uint manaBeforeTick = player.PlayerMana;
        double manaCarryBefore = manaCarry;
        player.PlayerMana = RecoveryPool.Advance(manaBeforeTick, manaCap, earnedMana + recoup - manaSpent,
            ref manaCarry);
        RecoveryReport.Split(player, "mana", manaBeforeTick, player.PlayerMana, manaCap, manaSpent,
            [("regen", manaRegen), ("leech", manaLeech), ("recoup", recoup), ("flask", manaFlask)], manaCarryBefore,
                manaCarry);
        if (player.PlayerMana >= manaCap && ResourceEffectsCurrent(player, state)) state.Mana.DiscardRecoveryFraction();
        return true;
    }

    static void AdvanceDelayedHitLifeLossLocked(Player player, double now)
    {
        if (player.ResourceEffectsState is not ResourceEffectsState state || !ResourceEffectsCurrent(player, state)
            || state.Loading || player.LeavingArea) return;
        while (state.DelayedHitLifeLoss.TryPeek(out uint amount, out double due) && due <= now)
        {
            state.DelayedHitLifeLoss.Dequeue();
            uint life = VaalImmortalCallLife(player, player.PlayerLife - Math.Min(player.PlayerLife, amount), due);
            if (life == 0 && GameEvents.PreventsDeferredDeath(player, due))
                life = 1;
            player.PlayerLife = life;
            if (player.PlayerLife > 0) continue;
            state.DelayedHitLifeLoss.Clear();
            player.InvalidateIncomingHits();
            RecordHardcoreDeath(player);
            break;
        }
    }

    static void AdvanceMinionPoolLossLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int shieldRate = Math.Max(0, stats.GetValueOrDefault(Stat.LifeAndEnergyShieldDegenerationPermyriadPerMinutePerMinion));
        long lifeRate = shieldRate + (long)Math.Max(0, stats.GetValueOrDefault(Stat.LifeDegenerationPermyriadPerMinutePerMinion));
        if (lifeRate == 0)
        {
            if (player.ResourceEffectsState is ResourceEffectsState inactive)
                inactive.MinionLifeLossCarry = inactive.MinionShieldLossCarry = 0;
            return;
        }
        if (now <= from || InTown(player) || player.Immune || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) > 0
            || HardcoreProgressBlocked(player) || InGracePeriod(player)) return;
        var state = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, state)) return;
        int count = player.Minions.All.Count(minion => minion.Until > now && !minion.Monster.Dead && minion.Monster.Life > 0
            && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(minion.Id), minion.Monster));
        if (count == 0)
        {
            state.MinionLifeLossCarry = state.MinionShieldLossCarry = 0;
            return;
        }
        double time = (now - from) * count / 600_000;
        uint life = RecoveryPool.Advance(player.PlayerLife, player.PlayerMaxLife,
            -time * lifeRate * player.PlayerMaxLife, ref state.MinionLifeLossCarry);
        player.PlayerLife = VaalImmortalCallLife(player, life, now);
        player.EnergyShield.Lose(time * shieldRate * player.EnergyShield.Maximum, ref state.MinionShieldLossCarry);
        if (player.PlayerLife != 0) return;
        player.InvalidateIncomingHits();
        RecordHardcoreDeath(player);
    }

    sealed record ResourceTransfer(string Character, DateTime At, IModuleLifetime Rules, IModuleLifetime? Source,
        ResourceEffectsState.Snapshot State);
    static readonly ConcurrentDictionary<uint, ResourceTransfer> CarriedResourceEffects = new();
    public static void CarryResourceEffects(Player player, uint ticket)
    {
        if (player.PlayerLife == 0 || player.Closed || player.RageRetired
            || player.ResourceEffectsState is not ResourceEffectsState state || !ResourceEffectsCurrent(player, state)) return;
        foreach (var (key, entry) in CarriedResourceEffects)
            if (!entry.Rules.IsActive || entry.Source is { IsActive: false }
                || DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedResourceEffects.TryRemove(key, out _);
        var checkpoint = state.TransferCheckpoint ?? state.Capture(ResourceEffectsTime(player));
        CarriedResourceEffects.TryAdd(ticket, new(CharacterName(player), DateTime.UtcNow, state.Rules!, state.Source, checkpoint));
        state.Clear();
    }
    public static void RestoreResourceEffects(Player player)
    {
        if (!CarriedResourceEffects.TryGetValue(player.Ticket, out var entry) || entry.Character != CharacterName(player)) return;
        if (!CarriedResourceEffects.TryRemove(new KeyValuePair<uint, ResourceTransfer>(player.Ticket, entry))) return;
        if (player.PlayerLife == 0 || !ReferenceEquals(entry.Rules, CombatLifetime) || !entry.Rules.IsActive
            || !ReferenceEquals(entry.Source, AscendancyPolicies.SourceOwner(player)) || entry.Source is { IsActive: false }
            || DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) return;
        var state = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, state)) return;
        // Initial player publication reads restored state at zero; loading cannot consume its remaining duration.
        state.Restore(entry.State, 0); state.Loading = true;
    }
    static void PrimeCatTransfer(Player player)
    {
        if (!CarriedResourceEffects.TryGetValue(player.Ticket, out var entry)
            || entry.Character != CharacterName(player) || entry.State.Cat is not { } cat
            || !ReferenceEquals(entry.Rules, CombatLifetime) || !entry.Rules.IsActive
            || !ReferenceEquals(entry.Source, AscendancyPolicies.SourceOwner(player))
            || entry.Source is { IsActive: false } || DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) return;
        // Saved aura restoration can build pools before SpawnPlayer restores the full resource snapshot.
        player.Reservations.PausedCat = cat;
        player.Reservations.CatTransferLoading = true;
    }

    public static void ActivateResourceEffects(Player player, double at)
    {
        if (player.ResourceEffectsState is ResourceEffectsState { Loading: true } state && ResourceEffectsCurrent(player, state))
        {
            state.Restore(state.Capture(0), at);
            state.Loading = false;
            player.Reservations.CatTransferLoading = false;
        }
    }
}
