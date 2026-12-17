using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    internal sealed record TemporaryAura(AuraCatalog.Aura Aura, double Until, SupportedGem Source, bool Blessing);
    internal sealed class TemporaryAuraState
    {
        public readonly Dictionary<ushort, TemporaryAura> Active = [];
        public readonly HashSet<(ushort Row, ushort Tag)> PendingRenewals = [];
        public bool StatsPending;
    }
    internal static readonly RuleTable<Player, TemporaryAuraState> TemporaryAuraStates = new();
    const string GluttonyOfElementsEffect = "GluttonyOfElements";
    internal const ushort SmiteBuffRow = 1171;
    static readonly Dictionary<string, ushort> TimedVaalAuraBuffRows = new(StringComparer.Ordinal)
    {
        [GluttonyOfElementsEffect] = 404,
        ["VaalClarity"] = 158,
        ["VaalGrace"] = 159,
        ["VaalDiscipline"] = 160,
        ["VaalHaste"] = 161,
        ["VaalImpurityOfFire"] = 971,
        ["VaalImpurityOfIce"] = 972,
        ["VaalImpurityOfLightning"] = 973,
    };

    static readonly HashSet<ushort> TemporaryAuraBuffRows = [SmiteBuffRow, .. TimedVaalAuraBuffRows.Values];

    static bool IsTemporaryAuraEffect(string effect) => effect == "Smite" || TimedVaalAuraBuffRows.ContainsKey(effect);
    static bool IsTemporaryAuraBuffRow(ushort row) => TemporaryAuraBuffRows.Contains(row);
    static IReadOnlyList<(uint Key, int Value)> TemporaryAuraEffectStats(AuraCatalog.Aura aura) =>
        aura.SkillStats ?? Skills.EffectStats(aura.Effect, aura.Level, aura.Quality);

    // Flags granted by a temporary/Vaal aura, read from its data-driven SkillStats (not scaled by aura effect).
    // This is the single table used for the player, allies, minions and enemy recipients, so a received Vaal Grace
    // supplies the suppressed-hit unlucky flag everywhere and not only on the caster's own Auras dictionary.
    static readonly (uint Source, uint Target)[] TemporaryAuraFlagStats =
    [
        (Stat.DamageTakenFromSuppressedHitsIsUnlucky, Stat.DamageTakenFromSuppressedHitsIsUnlucky),
        (Stat.BaseElementalDamageHeals, Stat.BaseElementalDamageHeals),
        (Stat.CannotGainSouls, Stat.CannotGainSouls),
        (Stat.ImmuneToCurses, Stat.ImmuneToCurses),
        (Stat.NoManaCost, Stat.NoManaCost),
        (Stat.EnergyShieldRechargeNotDelayedByDamage, Stat.EnergyShieldRechargeNotDelayedByDamage),
        (Stat.BaseImmuneToIgnite, Stat.BaseImmuneToIgnite),
        (Stat.BaseImmuneToIgnite, Stat.ImmuneToIgnite),
        (Stat.BaseImmuneToFreeze, Stat.BaseImmuneToFreeze),
        (Stat.BaseImmuneToFreeze, Stat.ImmuneToFreeze),
        (Stat.BaseImmuneToChill, Stat.BaseImmuneToChill),
        (Stat.BaseImmuneToChill, Stat.ImmuneToChill),
        (Stat.BaseImmuneToShock, Stat.BaseImmuneToShock),
        (Stat.BaseImmuneToShock, Stat.ImmuneToShock),
    ];

    static readonly Dictionary<uint, uint[]> TemporaryAuraFlagTargets =
        TemporaryAuraFlagStats.GroupBy(p => p.Source).ToDictionary(g => g.Key, g => g.Select(p => p.Target).ToArray());

    internal static bool IsBlessing(SupportedGem skill) => IsBlessingSkill(skill)
        && GolemStat(skill.Stats, Stat.SupportAuraDurationBaseBuffDuration) > 0;

    internal static uint BlessingBaseCost(uint maximumMana, int flat, int percent, int added, decimal multiplier) =>
        (uint)Math.Clamp(decimal.Floor((flat + maximumMana * percent / 10000m + added) * multiplier), 0, uint.MaxValue);

    static IReadOnlyDictionary<uint, int> WithBlessingCost(Player player, SupportedGem skill)
    {
        if (!IsBlessing(skill) || SkillsFor(player).Reservation(skill.Effect, skill.Level) is not { } reserve) return skill.Stats;
        var own = new Dictionary<uint, int>(skill.Stats);
        decimal factor = skill.Supports.Aggregate(1m, (v, s) => v * s.CostMultiplier / 100m);
        int cost = (int)Math.Min(int.MaxValue, BlessingBaseCost(player.Pools.Mana, reserve.ManaFlat, reserve.ManaPercent,
            GolemStat(skill.Stats, Stat.BaseManaCostPlus), factor));
        own[Stat.BaseManaCost] = cost;
        own[Stat.ManaCost] = cost;
        return own;
    }

    internal static bool IsTemporaryAura(Player player, AuraCatalog.Aura aura) =>
        TemporaryAuraStates.TryGetValue(player, out var state) && state.Active.TryGetValue(aura.SkillId, out var current)
        && current.Aura.Buff == aura.Buff;

    static void RemoveTemporaryAura(Player player, TemporaryAuraState state, ushort id)
    {
        if (!state.Active.Remove(id, out var old)) return;
        if (player.Auras.TryGetValue(id, out var aura) && aura.Buff == old.Aura.Buff) player.Auras.Remove(id);
        state.StatsPending = true;
        player.AuraStatsDirty = true;
    }

    // Called by the existing aura/tick lifecycle, including while idle. No per-aura worker or timer.
    internal static void ExpireTemporaryAuras(Player player)
    {
        if (!TemporaryAuraStates.TryGetValue(player, out var state)) return;
        int before = state.Active.Count;
        foreach (var (id, value) in state.Active.ToArray())
            if (player.PlayerLife == 0 || InTown(player) || AreaTime(player) >= value.Until
                || value.Blessing && BlessingsDisabled(player)
                || !player.Auras.TryGetValue(id, out var aura) || aura.Buff != value.Aura.Buff
                || !SameTriggerSource(value.Source, SupportedSkill(player, id)))
                RemoveTemporaryAura(player, state, id);
        if (before != state.Active.Count)
        {
            player.Pools = BuildPoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
        }
    }

    static double? TemporaryAuraSecondsLeft(Player player, AuraCatalog.Aura aura) =>
        TemporaryAuraStates.TryGetValue(player, out var state) && state.Active.TryGetValue(aura.SkillId, out var value)
            && value.Aura.Buff == aura.Buff ? Math.Max(0, value.Until - AreaTime(player)) : null;

    internal static AuraCatalog.Aura StartTemporaryAuraLocked(Player player, ushort id, string family, ushort row,
        double seconds, bool blessing)
    {
        var source = SupportedSkill(player, id);
        var state = TemporaryAuraStates.GetOrCreateValue(player);
        bool renewingSameRow = state.Active.Values.Any(entry => entry.Aura.BuffRow == row);
        var support = AuraSupport(player, id);
        if (blessing) EndOtherBlessingsLocked(player);
        foreach (var (other, entry) in state.Active.ToArray())
            if (other == id || blessing && entry.Blessing || entry.Aura.EffectId == family
                && (family != "Smite" || entry.Aura.AffectsSelf == support.AffectsSelf))
                RemoveTemporaryAura(player, state, other);
        var (artVariation, hideVisual, sourceVisual, buffVisual) =
            ReservationCosmeticVisuals(player, id, family, hasSource: true);
        if (family == "VaalDiscipline")
        {
            sourceVisual ??= 329; // BuffDefinitions 160 uses BuffVisuals 329.
            buffVisual ??= 329;
        }
        var aura = new AuraCatalog.Aura(id, source.Effect, family, family,
            player.NextBuff++, row, 0, 0, source.Level, source.Quality, SourceBuff: player.NextBuff++,
            SkillStats: [.. source.Stats.Select(p => (p.Key, p.Value))],
            SupportEffectPct: support.EffectPct, AffectsSelf: support.AffectsSelf,
            ArtVariation: artVariation, HideVisual: hideVisual, SourceVisual: sourceVisual, BuffVisual: buffVisual);
        aura = WithCasterAuraStamps(player, aura, CharacterStatSources(player).Stats);
        // A recast/renewal of the same row must send a fresh 0x1c1 (replace=true) so the client restarts the
        // countdown; AreaBuffs.Replace/Keep ignore duration-only changes for a running buff. Defer the Clear until
        // WithOwnAuraRecords runs synchronously before Replace so no frame boundary emits a remove-only flicker.
        if (renewingSameRow)
            state.PendingRenewals.Add((row, OwnAuraBuffTag(aura)));
        state.Active[id] = new(aura, AreaTime(player) + seconds, source, blessing);
        state.StatsPending = false; // The activation publishes its new character snapshot itself.
        player.Auras[id] = aura;
        player.AuraStatsDirty = true;
        return aura;
    }

    internal static void FlushTemporaryAuraRenewalsLocked(Player player)
    {
        if (!TemporaryAuraStates.TryGetValue(player, out var state) || state.PendingRenewals.Count == 0) return;
        foreach (var (row, tag) in state.PendingRenewals)
            player.Area.Buffs.Clear(player.Id, row, player.Id, auraSource: false, tag);
        state.PendingRenewals.Clear();
    }

    static async Task SendTemporaryAuraExpiry(Player player)
    {
        if (!TemporaryAuraStates.TryGetValue(player, out var state)) return;
        ExpireTemporaryAuras(player);
        if (!state.StatsPending || player.PlayerLife == 0) return;
        state.StatsPending = false;
        await SendOwnAuraChanges(player);
        await SendCharacterStats(player, PlayerStatChange.Auras);
    }

    static async Task<bool> ActivateBlessing(Player player, ushort id, Func<bool> current)
    {
        if (!current()) return false;
        var skill = SupportedSkill(player, id);
        string effect = SkillsFor(player).EffectId(skill.Effect) ?? "";
        if (!IsBlessing(skill) || !AuraCatalog.Supported(effect) || BlessingsDisabled(player)) return false;
        double seconds = TemporaryAuraSeconds(GolemStat(skill.Stats, Stat.SupportAuraDurationBaseBuffDuration),
            CharacterPlayerStats(player), skill.Stats, SkillsFor(player).IsVaal(skill.Effect));
        if (seconds <= 0) return false;
        StartTemporaryAuraLocked(player, id, effect, AuraCatalog.BuffRow(effect), seconds, blessing: true);
        await SendOwnAuraChanges(player);
        await SendCharacterStats(player, PlayerStatChange.Auras);
        return true;
    }

    static bool ScheduleBlessing(Player player, ushort id, int recovery, Func<bool> current)
    {
        var source = SupportedSkill(player, id);
        if (CastMs(player, source.Effect, id) is not int cast) return false;
        var session = ProjectilesFor(player);
        bool Valid() => session.Active && current() && player.ActionInterruptionGeneration == recovery
            && PlayerStateAllowsAction(player) && SameTriggerSource(source, SupportedSkill(player, id));
        session.Runtime.Schedule(ProjectileRuntime.Time(AreaTime(player) + cast / 1000d), () =>
        {
            if (Valid()) session.Enqueue(async () => { await ActivateBlessing(player, id, Valid); });
        });
        return true;
    }

    internal static IDisposable CleanupTemporaryAuras() => new TemporaryAuraCleanup();

    static async Task<bool> ActivateTimedVaalAura(Player player, ushort id, string effect, ushort row, Func<bool> current)
    {
        if (!current()) return false;
        var skill = SupportedSkill(player, id);
        double duration = TemporaryAuraSeconds(GolemStat(skill.Stats, Stat.BaseSkillEffectDuration),
            CharacterPlayerStats(player), skill.Stats, vaal: true);
        if (duration <= 0) return false;
        // These Vaal aura buff rows are category 1. The map modifier is shared by every player in aura range.
        int mapRate = MapModsOf(player)?.Get(Stat.MapPlayerBuffTimePassedPlusPctOnlyBuffCategory) ?? 0;
        duration /= RecipientEffectTime.Rate(1, stat => stat == Stat.BuffTimePassedPlusPctOnlyBuffCategory ? mapRate : 0);
        StartTemporaryAuraLocked(player, id, effect, row, duration, blessing: false);
        await SendOwnAuraChanges(player);
        await SendCharacterStats(player, PlayerStatChange.Auras);
        return true;
    }

    // A Vaal aura's buff: buff_duration_+% and the Vaal skills' increased duration add to its increased duration
    // (kinds); its soul gain prevention takes the buff duration modifiers only (VaalUses).
    static double TemporaryAuraSeconds(int baseMilliseconds, IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own,
        bool vaal) =>
        SkillDurationModifiers.Seconds(baseMilliseconds, n => GolemStat(player, n), n => GolemStat(own, n),
            SkillDurationModifiers.Kinds.Buff | (vaal ? SkillDurationModifiers.Kinds.Vaal : 0));

    static bool SharedPlayerAura(string effect) => AuraCatalog.Shared(effect) || effect == "Smite" || TimedVaalAuraBuffRows.ContainsKey(effect);

    static int TemporaryAuraValue(AuraCatalog.Aura aura, uint stat, int effect)
    {
        int value = TemporaryAuraEffectStats(aura).FirstOrDefault(s => s.Item1 == stat).Item2;
        return (int)Math.Clamp(decimal.Truncate(value * (100m + Math.Max(-100,
            (aura.ExternalEffectPct ?? effect + aura.SupportEffectPct) + aura.PerAuraEffectPct)) / 100m), int.MinValue, int.MaxValue);
    }

    static CharacterStats.Bonus WithTemporaryAuraBonus(IEnumerable<AuraCatalog.Aura> auras, int effect, CharacterStats.Bonus bonus)
    {
        int attackSpeed = 0, movementSpeed = 0, fireMaximum = 0, coldMaximum = 0, lightningMaximum = 0;
        foreach (var aura in auras)
        {
            if (!aura.AffectsSelf) continue;
            int Value(uint stat) => TemporaryAuraValue(aura, stat, effect);
            switch (aura.EffectId)
            {
                case "VaalHaste":
                    attackSpeed = Math.Max(attackSpeed, Value(Stat.AttackSpeedPlusPctGrantedFromSkill));
                    movementSpeed = Math.Max(movementSpeed, Value(Stat.BaseMovementVelocityPlusPct));
                    break;
                case "VaalImpurityOfFire":
                    fireMaximum = Math.Max(fireMaximum, Value(Stat.BaseMaximumFireDamageResistancePct));
                    break;
                case "VaalImpurityOfIce":
                    coldMaximum = Math.Max(coldMaximum, Value(Stat.BaseMaximumColdDamageResistancePct));
                    break;
                case "VaalImpurityOfLightning":
                    lightningMaximum = Math.Max(lightningMaximum, Value(Stat.BaseMaximumLightningDamageResistancePct));
                    break;
            }
        }
        return bonus with
        {
            AttackSpeedPct = bonus.AttackSpeedPct + attackSpeed,
            MovementVelocityPct = bonus.MovementVelocityPct + movementSpeed,
            FireMaxResistance = bonus.FireMaxResistance + fireMaximum,
            ColdMaxResistance = bonus.ColdMaxResistance + coldMaximum,
            LightningMaxResistance = bonus.LightningMaxResistance + lightningMaximum,
        };
    }

    static void WithTemporaryAuraStats(Player player, IDictionary<uint, int> stats)
    {
        static bool Temporary(AuraCatalog.Aura aura) => IsTemporaryAuraEffect(aura.EffectId);
        if (!player.Auras.Values.Any(Temporary) && !player.ReceivedAuras.Values.Any(Temporary)) return;
        WithTemporaryAuraStats(AffectingAuras(player), player.Pools.AuraEffectPct, stats);
    }

    static void WithTemporaryAuraStats(IEnumerable<AuraCatalog.Aura> auras, int effect, IDictionary<uint, int> stats)
    {
        int minLight = 0, maxLight = 0, shock = 0, extra = 0, castSpeed = 0, evade = 0;
        bool any = false;
        foreach (var aura in auras)
        {
            if (!aura.AffectsSelf || !IsTemporaryAuraEffect(aura.EffectId)) continue;
            any = true;
            switch (aura.EffectId)
            {
                case "Smite":
                    minLight = Math.Max(minLight, TemporaryAuraValue(aura, Stat.MinimumAddedLightningDamageFromSkill, effect));
                    maxLight = Math.Max(maxLight, TemporaryAuraValue(aura, Stat.MaximumAddedLightningDamageFromSkill, effect));
                    shock = Math.Max(shock, TemporaryAuraValue(aura, Stat.BaseChanceToShockPctFromSkill, effect));
                    extra = Math.Max(extra, TemporaryAuraEffectStats(aura).FirstOrDefault(p =>
                        p.Item1 == Stat.BuffGrantsSmiteAdditionalLightningTargets).Item2);
                    break;
                case "VaalHaste":
                    castSpeed = Math.Max(castSpeed, TemporaryAuraValue(aura, Stat.CastSpeedPlusPctGrantedFromSkill, effect));
                    break;
                case "VaalGrace":
                    evade = Math.Max(evade, TemporaryAuraValue(aura, Stat.ChanceToEvadeAttacksPct, effect));
                    break;
            }
            foreach (var (stat, value) in TemporaryAuraEffectStats(aura))
                if (value != 0 && TemporaryAuraFlagTargets.TryGetValue(stat, out var targets))
                    foreach (uint target in targets) stats[target] = 1;
        }
        if (!any) return;
        static void AddStat(IDictionary<uint, int> dst, uint key, int value)
        {
            if (value != 0) dst[key] = (dst.TryGetValue(key, out int cur) ? cur : 0) + value;
        }
        AddStat(stats, Stat.AttackMinimumAddedLightningDamage, minLight);
        AddStat(stats, Stat.AttackMaximumAddedLightningDamage, maxLight);
        AddStat(stats, Stat.SpellMinimumAddedLightningDamage, minLight);
        AddStat(stats, Stat.SpellMaximumAddedLightningDamage, maxLight);
        AddStat(stats, Stat.BaseChanceToShockPct, shock);
        AddStat(stats, Stat.BaseSmiteNumberOfTargets, extra);
        AddStat(stats, Stat.CastSpeedPlusPct, castSpeed);
        AddStat(stats, Stat.ChanceToEvadeAttacksPct, evade);
    }

    sealed class TemporaryAuraCleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (player, state) in TemporaryAuraStates)
            {
                foreach (ushort id in state.Active.Keys.ToArray()) RemoveTemporaryAura(player, state, id);
                player.Pools = BuildPoolsFor(player, player.Pools.Level);
                player.ApplyMovementSpeed();
            }
        }
    }
}
