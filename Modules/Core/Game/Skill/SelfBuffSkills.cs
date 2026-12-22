using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    const string JunBloodRageEffect = "JunTriggeredBloodRage";

    // Self buffs a player casts by hand (CastGemSkill): the guard skills start the triggered-guard buff (TriggeredGuards),
    // Phase Run and Blood Rage their own buffs below. Their stats join the character's sources while they last
    // (WithSelfBuffs), as the guard's do. Phase Run is a Movement skill that stays in place, so its instant use is
    // accepted as a self buff's.
    static bool InPlaceSelfBuff(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) is "PhaseRun" or "PhaseRunRoyale" or ApproachingFlamesEffect or WitheringStepEffect;

    // Refused before the cost: a guard is running, or the guards' shared recovery after the last one has not passed
    // (display_this_skill_cooldown_does_not_recover_during_buff), or a standalone instant buff's resource/state gate fails.
    public static string? SelfBuffRefused(Player player, int effect) => SelfBuffRefused(player, effect, null, triggered: false);

    public static string? SelfBuffRefused(Player player, int effect, ushort? skillId, bool triggered = false)
    {
        string? id = SkillsFor(player).EffectId(effect);
        double now = AreaTime(player);
        if (GuardSpellEffect(id))
        {
            if (!GuardReadyFor(player, id, now)) return "a guard skill is active or recovering";
            if (id == ArcaneCloakEffect)
            {
                if (player.PlayerMana == 0) return "no mana for Arcane Cloak";
                if (skillId is ushort sid)
                {
                    int consumePct = Math.Clamp(SupportedSkill(player, sid).Stats.GetValueOrDefault(Stat.ArcaneCloakConsumePctOfMana), 0, 100);
                    if ((long)player.PlayerMana * consumePct / 100 <= 0) return "not enough mana for Arcane Cloak";
                }
            }
            return null;
        }
        if (id == WitheringStepEffect)
            return skillId is ushort witheringStep && IsTotemSkill(player, witheringStep) || CanUseWitheringStepReadOnly(player)
                ? null : "cannot use Withering Step while Elusive";
        if (id == BerserkEffect)
            return CanStartBerserkReadOnly(player, skillId, effect) ? null : "not enough Rage or Berserk already active";
        if (id == PlagueBearerEffect)
            return CanUsePlagueBearerReadOnly(player, automated: triggered) ? null : "Plague Bearer cannot toggle in this state";
        if (id == FocusEffect && (triggered || FocusBuffs.TryGetValue(player, out _)))
            return "Focus must be used directly while its buff is inactive";
        return null;
    }

    // After the paid use: true when this was one of the self buffs (its effect has started).
    public static async Task<bool> CastSelfBuff(Player player, ushort skillId, int effect, bool cooldownReset = false)
    {
        string? id = SkillsFor(player).EffectId(effect);
        if (GuardSpellEffect(id))
        {
            var session = ProjectilesFor(player);
            StartTriggeredGuard(player, session, skillId, AreaTime(player), cooldownReset);
            return true;
        }
        if (id is "PhaseRun" or "PhaseRunRoyale") { await StartPhaseRun(player, skillId); return true; }
        if (id == "BloodRage") { await StartBloodRage(player, skillId); return true; }
        if (id == WitheringStepEffect) { using (ProjectileMutation(player)) return StartWitheringStepLocked(player, skillId, AreaTime(player)); }
        if (id == BerserkEffect) { using (ProjectileMutation(player, advance: false)) return StartBerserkLocked(player, skillId, AreaTime(player)); }
        if (id == CorruptingFeverEffect) { using (ProjectileMutation(player, advance: false)) return StartCorruptingFeverLocked(player, skillId, AreaTime(player)); }
        if (id == PlagueBearerEffect) { using (ProjectileMutation(player, advance: false)) return TogglePlagueBearerLocked(player, skillId, AreaTime(player), automated: false); }
        return false;
    }

    internal static async Task TickInstantBuffSkills(Player player, double now)
    {
        bool wsActive = WitheringSteps.TryGetValue(player, out var ws) && ws.Active;
        bool focusExpired = FocusBuffs.TryGetValue(player, out var focus) && now >= focus.Until;
        if (wsActive
            || Berserks.TryGetValue(player, out var bk) && bk.Active
            || CorruptingFevers.TryGetValue(player, out var cf) && cf.Active || focusExpired)
        {
            using (ProjectileMutation(player, advance: wsActive))
            {
                if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
                TickWitheringStepLocked(player, now);
                TickBerserkLocked(player, now);
                TickCorruptingFeverLocked(player, now);
                if (focusExpired && FocusBuffs.TryGetValue(player, out var active) && ReferenceEquals(focus, active))
                {
                    EndFocusLocked(player, active, now);
                    ProjectilesFor(player).Enqueue(() => SendNativeCooldownRefresh(player));
                }
            }
        }
        await TickPlagueBearer(player, now);
    }

    public static void ClearInstantBuffSkills(Player player)
    {
        var area = player.Area;
        void Cleanup(GameArea _)
        {
            using (ProjectileMutation(player, advance: false))
                ClearInstantBuffSkillsLocked(player);
        }
        if (area.Driven && !area.Owned) area.Defer(Cleanup);
        else Cleanup(area);
    }

    public static void ClearInstantBuffSkillsLocked(Player player, IReadOnlyCollection<ushort>? onlyIds = null)
    {
        ClearWitheringStepLocked(player, onlyIds);
        ClearBerserkLocked(player, onlyIds);
        ClearCorruptingFeverLocked(player, onlyIds);
        ClearPlagueBearerLocked(player, onlyIds);
        if (onlyIds is null && FocusBuffs.TryGetValue(player, out var focus))
            EndFocusLocked(player, focus, AreaTime(player));
    }

    sealed class SelfBuff
    {
        public ushort Buff, Skill;
        public int Token;
        public int Level;
        public int TriggerAction;
        public double Until, Seconds, TriggerUntil;
        public double LifeDegenPctPerMinute, ShieldDegenPctPerMinute;
        public readonly Dictionary<uint, int> Stats = [];

        public void Restart(double now, IReadOnlyDictionary<uint, int> stats) =>
            Until = now + Seconds / RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
    }
    sealed class SelfBuffSet
    {
        public SelfBuff? PhaseRun, PhaseRunDamage, BloodRage;
        public double PhaseRunSecondarySeconds;
        public EnergyBladeState? EnergyBlade;
    }
    static readonly RuleTable<Player, SelfBuffSet> SelfBuffs = new();

    static ushort BuffRow(string id, ushort fallback)
    {
        if (!ClientTables.Has("BuffDefinitions")) return fallback;
        foreach (var row in ClientTables.Table("BuffDefinitions"))
            if (row.Text("Id") == id) return (ushort)row.Index;
        return fallback;
    }
    static ushort PhaseRunBuffRow = 467;
    static ushort PhaseRunDamageBuffRow = 468;
    static ushort BloodRageBuffRow = 11;

    internal static void LoadSelfBuffSkillsData()
    {
        PhaseRunBuffRow = BuffRow("new_phase_run", 467);
        PhaseRunDamageBuffRow = BuffRow("new_phase_run_damage", 468);
        BloodRageBuffRow = BuffRow("blood_rage", 11);
        EnergyBladeBuffRow = BuffRow("storm_blade", 1942);
    }

    // Under the Monsters lock (WithSupportGemBuffs): the running self buffs' stats, from the accepted cast on.
    static Dictionary<uint, int> WithSelfBuffs(Player player, Dictionary<uint, int> stats)
    {
        // On the item-stat lookup's path (performance.md, "Hot paths"): no allocation, nothing read when none runs.
        if (player.PlayerLife <= 0) return stats;
        AddWitheringStepStats(player, stats);
        AddBerserkStats(player, stats);
        AddPlagueBearerStats(player, stats);
        if (!SelfBuffs.TryGetValue(player, out var set)) return stats;
        double now = AreaTime(player);
        if (set.EnergyBlade is { } blade)
        {
            stats[Stat.WieldingStormBlades] = 1;
            stats[Stat.StormBladeEnergyShieldPlusPctFinal] = blade.ShieldMore;
            stats[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.AttackSpeedPlusPct) + blade.AttackSpeed);
        }
        AddRunning(set.PhaseRun);
        AddRunning(set.PhaseRunDamage);
        if (AddRunning(set.BloodRage))
        {
            stats[Stat.AttackSpeedPlusPct] += stats.GetValueOrDefault(Stat.BloodRageGrantsAdditionalAttackSpeedPlusPct);
            stats[Stat.AddFrenzyChargeOnKillPctChance] += stats.GetValueOrDefault(Stat.BloodRageGrantsAdditionalPctChanceToGainFrenzyOnKill);
        }
        return stats;

        bool AddRunning(SelfBuff? buff)
        {
            if (buff is null) return false;
            // The stats phase can precede the frame that sends the removal. Recheck the ordinary
            // deadline first, then any remaining part of the attack that consumed Phase Run.
            if (now < buff.Until) StatsChangeIn(buff.Until - now);
            else if (buff.TriggerAction > 0 && player.ActionCount == buff.TriggerAction && now < buff.TriggerUntil)
                StatsChangeIn(buff.TriggerUntil - now);
            else return false;
            foreach (var (key, value) in buff.Stats)
                stats[key] = stats.GetValueOrDefault(key) + value;
            return true;
        }
    }

    // Shows a self buff (a new instance, so the client's timer restarts) with the pools its stats change, and removes
    // it when its time runs out unless a later start or refresh took it over (the token).
    static async Task ShowSelfBuff(Player player,
        SelfBuff buff, ushort row, string label, Action? ended = null, bool restat = true)
    {
        int token = ++buff.Token;
        using var fresh = new PlayerStatScope(player, fresh: true);
        await Send(player, [], $"0x01c1 {label} for {buff.Seconds:0.###} s", atGate: () =>
        {
            if (player.Closed || player.LeavingArea || player.RageRetired || buff.Token != token) return null;
            var bytes = new List<byte>();
            if (buff.Buff != 0) bytes.AddRange(InstanceEntities.RemoveBuff(player.Id, buff.Buff));
            buff.Buff = player.NextBuff++;
            bytes.AddRange(InstanceEntities.AddBuff(player.Id, buff.Buff, row, player.Id, sourceSkill: buff.Skill,
                u68: BitConverter.SingleToUInt32Bits((float)Math.Max(0, buff.Until - AreaTime(player)))));
            if (restat)
            {
                RecomputePoolsAndSpeed(player);
                bytes.AddRange(PlayerStatsOffFrames(player));
            }
            return [.. bytes];
        });
        SendAfter(player, Math.Max(0, buff.Until - AreaTime(player)), () => EndSelfBuff(player,
            buff, token, $"0x01c2 {label} ends", ended));
    }

    static async Task EndSelfBuff(Player player,
        SelfBuff buff, int token, string label, Action? ended = null)
    {
        using var fresh = new PlayerStatScope(player, fresh: true);
        await Send(player, [], label, atGate: () =>
        {
            if (buff.Token != token || buff.Buff == 0) return null;
            var bytes = new List<byte>(InstanceEntities.RemoveBuff(player.Id, buff.Buff));
            buff.Buff = 0;
            buff.Until = 0;
            ended?.Invoke();
            if (player.Closed || player.LeavingArea || player.RageRetired) return null;
            RecomputePoolsAndSpeed(player);
            bytes.AddRange(PlayerStatsOffFrames(player));
            return [.. bytes];
        });
    }

    // Phase Run (BuffDefinitions new_phase_run): base_movement_velocity_+% and Phasing for base_skill_effect_duration,
    // 100% increased per removable Frenzy Charge (skill_effect_duration_+%_per_removable_frenzy_charge), which it
    // consumes. Using any skill replaces it with new_phase_run_damage for base_secondary_skill_effect_duration:
    // phase_run_melee_physical_damage_+%_final on melee physical damage (PhaseRunOnSkillUse).
    static async Task StartPhaseRun(Player player, ushort skillId)
    {
        var own = SupportedSkill(player, skillId).Stats;
        var playerStats = CharacterPlayerStats(player);
        int PlayerStat(uint key) => GolemStat(playerStats, key);
        int Own(uint key) => GolemStat(own, key);
        var set = SelfBuffs.GetValue(player, _ => new());
        var charges = ChargesOf(player);
        int removable = charges.Converted(ChargeType.Frenzy) ? 0 : Math.Max(0,
            charges.Effective(ChargeType.Frenzy) - charges.Limits(ChargeType.Frenzy).Minimum);
        // Phase Run's duration uses removable charges even when the enchantment preserves them.
        int preserve = PlayerStat(Stat.PhaseRunPctChanceToNotConsumeFrenzyCharges)
            + Own(Stat.PhaseRunPctChanceToNotConsumeFrenzyCharges);
        int consumed = removable > 0 && preserve > 0 && RandomRolls.Chance(preserve, 100, AreaRng(player)) ? 0 : removable;
        if (consumed > 0) charges.State.Lose(ChargeType.Frenzy, consumed, charges.Limits(ChargeType.Frenzy));
        int perCharge = Own(Stat.SkillEffectDurationPlusPctPerRemovableFrenzyCharge);
        int WithFrenzy(uint key) => Own(key) + (key == SkillDurationModifiers.IncreasedDuration ? perCharge * removable : 0);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), PlayerStat, WithFrenzy);
        set.PhaseRunSecondarySeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration),
            PlayerStat, WithFrenzy, SkillDurationModifiers.Kinds.Secondary);
        var buff = set.PhaseRun ??= new();
        double now = AreaTime(player);
        buff.Skill = skillId;
        buff.Seconds = seconds;
        buff.Restart(now, playerStats);
        buff.Stats.Clear();
        buff.Stats[Stat.BaseMovementVelocityPlusPct] = Own(Stat.BaseMovementVelocityPlusPct);
        buff.Stats[Stat.StealthPlusPct] = Own(Stat.StealthPlusPct);
        buff.Stats[Stat.PhaseRunMeleePhysicalDamagePlusPctFinal] = Own(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal);
        player.PhaseRunPhasingUntil = Own(Stat.PhaseThroughObjects) != 0 ? buff.Until : 0;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.Phasing);
        if (consumed > 0) ProjectilesFor(player).PresentCharges();
        Console.WriteLine($"[gateway] {player.Connection.Remote} Phase Run: {seconds:0.###} s ({consumed} Frenzy Charges consumed), "
            + $"+{buff.Stats[Stat.BaseMovementVelocityPlusPct]}% movement speed, phasing");
        double endsAt = buff.Until;
        await ShowSelfBuff(player, buff, PhaseRunBuffRow, "Phase Run", ended: () =>
        {
            if (player.Closed || player.LeavingArea || player.RageRetired
                || AreaTime(player) >= endsAt + set.PhaseRunSecondarySeconds) return;
            var damage = BeginPhaseRunDamage(player, set, buff, endsAt, swing: 0);
            SendAfter(player, 0, () => ShowSelfBuff(player, damage, PhaseRunDamageBuffRow, "Phase Run damage"));
        });
    }

    // Any other skill the player uses while Phase Run lasts (CastGemSkill after its cost, the default attack's swing)
    // ends it and starts its damage buff. attackSeconds: the using attack's swing time (a gem attack's when null).
    // shortcut: hits resolve at contact, usually after the 0.2 s buff, so its more damage stays for the using attack's
    // swing too, longer than the buff icon shows.
    public static void PhaseRunOnSkillUse(Player player, ushort skillId, double? attackSeconds = null)
    {
        if (!SelfBuffs.TryGetValue(player, out var set) || set.PhaseRun is not { } run || run.Skill == skillId) return;
        double now = AreaTime(player);
        if (now >= run.Until) return;
        var used = SupportedSkill(player, skillId);
        bool meleeAttack = attackSeconds.HasValue
            || used.Effect >= 0 && SkillsFor(player).IsAttack(used.Effect)
                && (SkillsFor(player).IsMelee(used.Effect) || WeaponProfileFor(player, activeSet: true).Melee);
        double swing = !meleeAttack ? 0 : attackSeconds ?? SupportedAttackSeconds(player, skillId);
        var damage = BeginPhaseRunDamage(player, set, run, now, swing);
        run.Until = now;
        if (!player.Connection.Connected) return;
        _ = EndSelfBuff(player, run, run.Token, "0x01c2 Phase Run replaced by a skill use");
        _ = ShowSelfBuff(player, damage, PhaseRunDamageBuffRow, "Phase Run damage");
    }

    static SelfBuff BeginPhaseRunDamage(Player player, SelfBuffSet set, SelfBuff run, double now, double swing)
    {
        var damage = set.PhaseRunDamage ??= new();
        player.PhaseRunPhasingUntil = 0;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.Phasing);
        damage.Skill = run.Skill;
        damage.Seconds = set.PhaseRunSecondarySeconds;
        damage.Restart(now, PlayerStatValues(player));
        damage.TriggerAction = swing > 0 ? player.ActionCount : 0;
        damage.TriggerUntil = swing > 0 ? now + Math.Max(damage.Seconds, swing) : 0;
        damage.Stats.Clear();
        damage.Stats[Stat.PhaseRunMeleePhysicalDamagePlusPctFinal] = run.Stats.GetValueOrDefault(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal);
        return damage;
    }

    // Blood Rage (BuffDefinitions blood_rage): for base_skill_effect_duration, attack_speed_+%_granted_from_skill as
    // attack speed, its physical attack life leech and Frenzy Charge chance on kill, and physical degeneration of its
    // base_physical_damage_%_of_maximum_life/energy_shield_to_deal_per_minute (lethal, as the trial traps' is; energy
    // shield first). A kill while it lasts refreshes its duration (ActiveSkills blood_rage); a new cast restarts it.
    // Increased Buff Effect (skill_buff_effect_+% from the skill and character, buff_effect_on_self_+%) scales every
    // buff stat including the degeneration percentage, as PoB scales Blood Rage's buff mod list.
    internal static async Task StartBloodRage(Player player, ushort skillId)
    {
        var gem = SupportedSkill(player, skillId);
        var own = gem.Stats;
        var playerStats = CharacterPlayerStats(player);
        int Own(uint key) => GolemStat(own, key);
        long buffEffectPct = Math.Max(0L, 100L + GolemStat(own, Stat.SkillBuffEffectPlusPct)
            + GolemStat(playerStats, Stat.SkillBuffEffectPlusPct) + GolemStat(playerStats, Stat.BuffEffectOnSelfPlusPct));
        int Scaled(uint key) => ActorScale.Saturate(Own(key) * buffEffectPct / 100L);
        double ScaledFraction(uint key) => Own(key) * buffEffectPct / 100d;
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => GolemStat(playerStats, key), Own);
        var buff = SelfBuffs.GetValue(player, _ => new()).BloodRage ??= new();
        buff.Level = gem.Level;
        buff.Skill = skillId;
        buff.Seconds = seconds;
        buff.Restart(AreaTime(player), playerStats);
        buff.Stats.Clear();
        buff.Stats[Stat.AttackSpeedPlusPct] = Scaled(Stat.AttackSpeedPlusPctGrantedFromSkill);
        buff.Stats[Stat.LifeLeechFromPhysicalAttackDamagePermyriad] = Scaled(Stat.LifeLeechFromPhysicalAttackDamagePermyriad);
        buff.Stats[Stat.AddFrenzyChargeOnKillPctChance] = Scaled(Stat.AddFrenzyChargeOnKillPctChance);
        buff.LifeDegenPctPerMinute = ScaledFraction(Stat.BasePhysicalDamagePctOfMaximumLifeToDealPerMinute);
        buff.ShieldDegenPctPerMinute = ScaledFraction(Stat.BasePhysicalDamagePctOfMaximumEnergyShieldToDealPerMinute);
        UpdateBloodRageDegen(player, buff);
        Console.WriteLine($"[gateway] {player.Connection.Remote} Blood Rage: {seconds:0.###} s, +{buff.Stats[Stat.AttackSpeedPlusPct]}% attack speed, "
            + $"{player.Degens[buff]:0.#} physical damage per second");
        await ShowSelfBuff(player, buff, BloodRageBuffRow, "Blood Rage", () => player.Degens[buff] = 0);
    }

    static void RefreshBloodRageDegen(Player player)
    {
        if (SelfBuffs.TryGetValue(player, out var set) && set.BloodRage is { Until: > 0 } buff)
            UpdateBloodRageDegen(player, buff);
    }

    static void UpdateBloodRageDegen(Player player, SelfBuff buff)
    {
        var pools = player.Pools;
        double rate = AreaTime(player) < buff.Until
            ? (pools.Life * (double)buff.LifeDegenPctPerMinute + pools.EnergyShield * (double)buff.ShieldDegenPctPerMinute) / 6000
            : 0;
        player.Degens.Set(buff, DamageType.Physical, rate);
    }

    static double BloodRageDegen(Player player) =>
        SelfBuffs.TryGetValue(player, out var buffs) && buffs.BloodRage is { } rage ? player.Degens[rage] : 0;

    // The player's Blood Rage degeneration is physical damage over time. All % increased/reduced damage taken
    // modifiers sum in one additive bucket (including generic BaseDamageTakenPlusPct and DegenEffectPlusPct) before
    // applying physical DoT final taken; caller multiplies by final over-time taken multipliers only once.
    internal static double BloodRageTakenFactor(Player player, IReadOnlyDictionary<uint, int> stats, double now,
        Func<uint, int>? incomingStat = null)
    {
        int Get(uint key) => incomingStat is not null ? incomingStat(key) : stats.GetValueOrDefault(key);
        long increased = (long)Get(Stat.BaseDamageTakenPlusPct)
            + Get(Stat.DegenEffectPlusPct)
            + stats.GetValueOrDefault(Stat.PhysicalDamageTakenPlusPct)
            + stats.GetValueOrDefault(Stat.BasePhysicalDamageOverTimeTakenPlusPct)
            + stats.GetValueOrDefault(Stat.PhysicalDamageOverTimeTakenPlusPct)
            + (player.Walk.Moving(now) ? stats.GetValueOrDefault(Stat.PhysicalDamageOverTimeTakenPlusPctWhileMoving) : 0);
        double factor = Math.Max(0, 1 + increased / 100d);
        int final = stats.GetValueOrDefault(Stat.PhysicalDamageTakenOverTimePlusPctFinal);
        return final == 0 ? factor : factor * Math.Max(0, 1 + final / 100d);
    }
    static void QueueBloodRageOnKillLocked(Player player, SpawnedMonster victim, EquipmentKillSource[] sources)
    {
        if (sources.Length == 0 || KingInMists.IsFetish(victim.Variety)) return;
        int epoch = player.ProjectileEpoch;
        var lifetime = CombatLifetime;
        foreach (var source in sources)
        {
            if (!RandomRolls.Chance(source.Chance, 100, AreaRng(player))) continue;
            player.Area.Defer(_area =>
            {
                bool CanTrigger() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && player.ProjectileActive(epoch)
                    && player.PlayerLife > 0 && !player.Paused && !player.LeavingArea && player.PendingTransfer is null;
                if (!CanTrigger() || InTown(player)) return;
                var skill = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
                    && s.WornGrant is { EffectId: JunBloodRageEffect } grant && grant.Host == source.Host);
                if (skill?.WornGrant is not { } item) return;
                double now = AreaTime(player);
                if (!TriggerCooldownReadyLocked(player, skill.Effect, skill.Level, now)) return;
                var gem = SupportedSkill(player, skill.Id);
                if (!gem.RequirementsMet || gem.WornGrant != item || PlacedKind(gem) is not (false, false)
                    || IsTotemSkill(player, skill.Id) || gem.Supports.Any(s => s.Effect.Added.Contains(36))
                    || GemSkillInstanceDisabled(player, gem.Effect, skill.Id, triggered: true) is not null
                    || SelfBuffs.TryGetValue(player, out var set) && set.BloodRage is { } buff
                        && now < buff.Until && buff.Level > gem.Level) return;
                var session = ProjectilesFor(player);
                bool Current() => CanTrigger() && session.Active && SameTriggerSource(gem, SupportedSkill(player, skill.Id));
                TryReleaseAutomaticPayload(player, session, skill.Id, gem, null, player.Walk.Position(now), Current, now,
                    "Blood Rage on kill", out _, family: TriggerSourceFamily.ItemGrant);
            });
        }
    }

    // A hostile monster the player killed (ChargesOnKill): a running Blood Rage starts its duration again.
    public static void SelfBuffsOnKill(Player player)
    {
        if (!SelfBuffs.TryGetValue(player, out var set) || set.BloodRage is not { } rage) return;
        double now = AreaTime(player);
        if (now >= rage.Until) return;
        rage.Restart(now, PlayerStatValues(player));
        if (!player.Connection.Connected) return;
        // Per kill: the stats are the same while it runs, so only the buff's timer is shown again (no stat build).
        _ = ShowSelfBuff(player, rage, BloodRageBuffRow, "Blood Rage refreshed by a kill",
            () => player.Degens[rage] = 0, restat: false);
    }
}
