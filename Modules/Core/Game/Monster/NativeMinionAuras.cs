using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class NativeMinionAuraState
    {
        public PlayerMinions.Aura[] Auras = [];
        public PlayerMinions.Aura[] PassiveAuras = [];
        public PlayerMinions.Aura[] CastAuras = [];
        public PlayerMinions.Aura[] TempAuras = [];
        public GuardianEnemyAura[] EnemyAuras = [];
        public GuardianEnemyAura[] CastEnemyAuras = [];
        public double Until = double.PositiveInfinity;
        public double TempUntil = double.NegativeInfinity;
        public Dictionary<byte, Item>? GuardianItems;
        public bool SpectrePassiveSynced;
    }

    static readonly RuleTable<GolemState.Golem, NativeMinionAuraState> NativeMinionAuraStates = new();
    static (int LeerCast, int DyingBreath) GuardianItemAuraRadii = (75, 75);

    static void LoadGuardianItemAuraRadii()
    {
        var templates = ClientTables.TableOrEmpty("BuffTemplates");
        int Radius(string id)
        {
            foreach (var row in templates)
                if (row.Text("Id") == id && row.Int("AuraRadius") is > 0 and var radius) return radius;
            return 75;
        }
        GuardianItemAuraRadii = (Radius("DamageAuraUniqueHelmetDexInt2"), Radius("UndyingBreathDamageAuraUniqueStaff5"));
    }

    static bool SpectreAuraEffect(int effect) => effect is
        1962 or 2001 or 2002 or 2022 or 2034
        or 3013 or 3018 or 3022
        or 1984 or 2012 or 1975 or 2055 or 1991 or 1992
        or 10488 or 10500 or 10596 or 10687;

    static bool HasSpectreAura(GolemState.Golem fighter, double now) =>
        NativeMinionAuraStates.TryGetValue(fighter, out var state)
        && ((state.CastAuras.Length > 0 || state.CastEnemyAuras.Length > 0) && now < state.Until);

    static bool HasSpectreTempAura(GolemState.Golem fighter, double now) =>
        NativeMinionAuraStates.TryGetValue(fighter, out var state)
        && state.TempAuras.Length > 0 && now < state.TempUntil;

    static PlayerMinions.Aura NativeMinionAura(string skill, ushort row, int radius,
        (uint Key, int Value)[] stats, bool displayAura = false)
    {
        var granted = ClientTables.Table("BuffDefinitions")[row].Ints("StatsKeys");
        var values = new uint[granted.Length];
        for (int i = 0; i < values.Length; i++)
        {
            uint key = (uint)granted[i] + 1;
            values[i] = displayAura && i == 0 ? 1 : unchecked((uint)Array.Find(stats, value => value.Key == key).Value);
        }
        return new(skill, row, radius, stats) { SharesWithAllies = true, BuffValues = values };
    }

    static PlayerMinions.Aura[] CombineNativeMinionAuras(NativeMinionAuraState state, double now)
    {
        bool hasCast = state.CastAuras.Length > 0 && now < state.Until;
        bool hasTemp = state.TempAuras.Length > 0 && now < state.TempUntil;
        if (state.Auras.Length == 0 && state.PassiveAuras.Length == 0 && !hasCast && !hasTemp) return [];
        if (state.Auras.Length > 0 && state.PassiveAuras.Length == 0 && !hasCast && !hasTemp) return state.Auras;
        if (state.Auras.Length == 0 && state.PassiveAuras.Length == 0 && hasCast && !hasTemp) return state.CastAuras;
        var list = new List<PlayerMinions.Aura>(state.Auras.Length + state.PassiveAuras.Length
            + (hasCast ? state.CastAuras.Length : 0) + (hasTemp ? state.TempAuras.Length : 0));
        list.AddRange(state.Auras);
        list.AddRange(state.PassiveAuras);
        if (hasCast) list.AddRange(state.CastAuras);
        if (hasTemp) list.AddRange(state.TempAuras);
        return [.. list];
    }

    static GuardianEnemyAura[] CombineNativeEnemyAuras(NativeMinionAuraState state, double now)
    {
        bool hasCast = state.CastEnemyAuras.Length > 0 && now < state.Until;
        if (state.EnemyAuras.Length == 0 && !hasCast) return [];
        if (state.EnemyAuras.Length == 0) return state.CastEnemyAuras;
        if (!hasCast) return state.EnemyAuras;
        return [.. state.EnemyAuras, .. state.CastEnemyAuras];
    }

    static bool ActivateNativeMinionAuraLocked(Player player, GolemState.Golem fighter, GolemState.Ability ability, double now)
    {
        if (ability.Effect != 5906 && (fighter.Definition.Kind != "Spectre" || !SpectreAuraEffect(ability.Effect))) return false;
        int Get(uint key) => GolemStat(ability.Stats, key);
        int baseRadius = 60 + Get(Stat.ActiveSkillBaseRadiusPlus);
        int radius = Math.Max(20, baseRadius + baseRadius * Get(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100);
        var state = NativeMinionAuraStates.GetOrCreateValue(fighter);

        // Perfect Blood Demon's Pride (10687): enemy aura increasing physical damage taken by nearby enemies.
        if (ability.Effect == 10687)
        {
            int pridePct = Math.Max(Get(Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct), 15);
            state.CastEnemyAuras = [new(GuardianPrideKey, AuraCatalog.PrideBuffRow, radius, pridePct, [unchecked((uint)pridePct), 0, 0])];
            state.Until = double.PositiveInfinity;
            SyncGuardianEnemyAuras(player, fighter, CombineNativeEnemyAuras(state, now), now);
            return true;
        }

        var aura = ability.Effect switch
        {
            1962 => NativeMinionAura("Haste", 152, radius,
                [(Stat.AttackSpeedPlusPct, Get(Stat.AttackSpeedPlusPctGrantedFromSkill)),
                 (Stat.BaseCastSpeedPlusPct, Get(Stat.CastSpeedPlusPctGrantedFromSkill)),
                 (Stat.BaseMovementVelocityPlusPct, Get(Stat.BaseMovementVelocityPlusPct))], displayAura: true),
            2001 or 2002 => NativeMinionAura("Determination", 142, radius,
                [(Stat.BasePhysicalDamageReductionRating, Get(Stat.BasePhysicalDamageReductionRating)),
                 (Stat.DeterminationAuraArmourPlusPctFinal, Get(Stat.DeterminationAuraArmourPlusPctFinal))], displayAura: true),
            2022 => NativeMinionAura("Hatred", 150, radius,
                [(Stat.PhysicalDamagePctToAddAsCold, Get(Stat.PhysicalDamagePctToAddAsCold)),
                 (Stat.HatredAuraColdDamagePlusPctFinal, Get(Stat.HatredAuraColdDamagePlusPctFinal))], displayAura: true),
            2034 => NativeMinionAura("Wrath", 151, radius,
                [(Stat.AttackMinimumAddedLightningDamage, Get(Stat.AttackMinimumAddedLightningDamage)),
                 (Stat.AttackMaximumAddedLightningDamage, Get(Stat.AttackMaximumAddedLightningDamage)),
                 (Stat.WrathAuraSpellLightningDamagePlusPctFinal, Get(Stat.WrathAuraSpellLightningDamagePlusPctFinal))], displayAura: true),
            1991 or 1992 => NativeMinionAura("Grace", 143, radius,
                [(Stat.BaseEvasionRating, Get(Stat.BaseEvasionRating)),
                 (Stat.GraceAuraEvasionRatingPlusPctFinal, Get(Stat.GraceAuraEvasionRatingPlusPctFinal))], displayAura: true),
            3013 => NativeMinionAura("PurityOfFire", 145, radius,
                [(Stat.BaseFireDamageResistancePct, Get(Stat.BaseFireDamageResistancePct)),
                 (Stat.BaseMaximumFireDamageResistancePct, Get(Stat.BaseMaximumFireDamageResistancePct))], displayAura: true),
            3018 => NativeMinionAura("PurityOfIce", 146, radius,
                [(Stat.BaseColdDamageResistancePct, Get(Stat.BaseColdDamageResistancePct)),
                 (Stat.BaseMaximumColdDamageResistancePct, Get(Stat.BaseMaximumColdDamageResistancePct))], displayAura: true),
            3022 => NativeMinionAura("PurityOfLightning", 147, radius,
                [(Stat.BaseLightningDamageResistancePct, Get(Stat.BaseLightningDamageResistancePct)),
                 (Stat.BaseMaximumLightningDamageResistancePct, Get(Stat.BaseMaximumLightningDamageResistancePct))], displayAura: true),
            1984 => NativeMinionAura("Discipline", 148, radius,
                [(Stat.BaseMaximumEnergyShield, Get(Stat.BaseMaximumEnergyShield)),
                 (Stat.EnergyShieldRechargeRatePlusPct, Get(Stat.EnergyShieldRechargeRatePlusPct))], displayAura: true),
            2012 => NativeMinionAura("Anger", 149, radius,
                [(Stat.AttackMinimumAddedFireDamage, Get(Stat.AttackMinimumAddedFireDamage)),
                 (Stat.AttackMaximumAddedFireDamage, Get(Stat.AttackMaximumAddedFireDamage)),
                 (Stat.SpellMinimumAddedFireDamage, Get(Stat.SpellMinimumAddedFireDamage)),
                 (Stat.SpellMaximumAddedFireDamage, Get(Stat.SpellMaximumAddedFireDamage))], displayAura: true),
            1975 => NativeMinionAura("Vitality", 153, radius,
                [(Stat.BaseLifeRegenerationRatePerMinute, Get(Stat.BaseLifeRegenerationRatePerMinute))], displayAura: true),
            2055 => NativeMinionAura("Clarity", 155, radius,
                [(Stat.BaseManaRegenerationRatePerMinute, Get(Stat.BaseManaRegenerationRatePerMinute))], displayAura: true),
            10488 => NativeMinionAura("Zealotry", 1272, radius,
                [(Stat.SpellDamageAuraSpellDamagePlusPctFinal, Get(Stat.SpellDamageAuraSpellDamagePlusPctFinal)),
                 (Stat.SpellCriticalStrikeChancePlusPct, Get(Stat.SpellCriticalStrikeChancePlusPct)),
                 (Stat.CreateConsecratedGroundOnHitPctVsRareOrUniqueEnemy, Get(Stat.CreateConsecratedGroundOnHitPctVsRareOrUniqueEnemy))], displayAura: true),
            10500 => NativeMinionAura("Malevolence", 1274, radius,
                [(Stat.DeliriumAuraDamageOverTimePlusPctFinal, Get(Stat.DeliriumAuraDamageOverTimePlusPctFinal)),
                 (Stat.MalevolenceSkillEffectDurationPlusPct, Get(Stat.DeliriumSkillEffectDurationPlusPct))], displayAura: true),
            10596 => NativeMinionAura("Precision", 1293, radius,
                [(Stat.AccuracyRating, Get(Stat.AccuracyRating)),
                 (Stat.CriticalStrikeChancePlusPct, Get(Stat.SkillBuffGrantsCriticalStrikeChancePlusPct))], displayAura: true),
            _ => NativeMinionAura("LightningGolemWrath", 676, radius,
                [(Stat.AttackMinimumAddedLightningDamage, Get(Stat.AttackMinimumAddedLightningDamage)),
                 (Stat.AttackMaximumAddedLightningDamage, Get(Stat.AttackMaximumAddedLightningDamage)),
                 (Stat.SpellMinimumAddedLightningDamage, Get(Stat.SpellMinimumAddedLightningDamage)),
                 (Stat.SpellMaximumAddedLightningDamage, Get(Stat.SpellMaximumAddedLightningDamage))]),
        };
        if (fighter.Definition.Kind == "Spectre") SyncSpectrePassiveAuras(fighter, state);
        state.CastAuras = [aura];
        state.Until = ability.Effect == 5906 ? now + Get(Stat.BaseSkillEffectDuration) / 1000.0 : double.PositiveInfinity;
        if (ability.Effect == 5906) fighter.WrathUntil = state.Until;
        if (player.Minions.All.FirstOrDefault(minion => minion.Id == fighter.Id) is { } source)
            SyncSharedMinionAuras(player, source, CombineNativeMinionAuras(state, now), now, double.PositiveInfinity);
        return true;
    }

    static void GrantSpectreTempAuraLocked(Player player, GolemState.Golem spectre, PlayerMinions.Aura aura, double duration, double now)
    {
        var state = NativeMinionAuraStates.GetOrCreateValue(spectre);
        SyncSpectrePassiveAuras(spectre, state);
        state.TempAuras = [aura];
        state.TempUntil = now + duration;
        if (player.Minions.All.FirstOrDefault(minion => minion.Id == spectre.Id) is { } source)
            SyncSharedMinionAuras(player, source, CombineNativeMinionAuras(state, now), now, double.PositiveInfinity);
    }

    static void SyncSpectrePassiveAuras(GolemState.Golem spectre, NativeMinionAuraState state)
    {
        if (state.SpectrePassiveSynced) return;
        state.SpectrePassiveSynced = true;
        int row = spectre.Monster.Variety?.Row ?? -1;
        var passive = new List<PlayerMinions.Aura>();
        var enemy = new List<GuardianEnemyAura>();
        switch (row)
        {
            case 10221 or 10222: // Pain Artist / Perfect Pain Artist: +30% Crit Multi
                passive.Add(NativeMinionAura("SpectrePainArtistCritMulti", 2381, 60,
                    [(Stat.BaseCriticalStrikeMultiplierPlus, 30)]));
                break;
            case 10236: // Perfect Spirit of Fortune: Lucky Lightning Damage
                passive.Add(NativeMinionAura("SpectreLuckyLightning", 2403, 60,
                    [(Stat.ExtraDamageRollsWithLightningDamage, 1)]));
                break;
            case 10238: // Hulking Miscreation: Construct Overcharge (+100% Damage, +30% Attack & Cast Speed)
                passive.Add(NativeMinionAura("SpectreHulkingOvercharge", 1645, 60,
                    [(Stat.DamagePlusPct, 100), (Stat.AttackAndCastSpeedPlusPct, 30)]));
                break;
            case 10239: // Perfect Hulking Miscreation: Construct Overcharge + 30% Phys as Extra Lightning
                passive.Add(NativeMinionAura("SpectreHulkingOvercharge", 1645, 60,
                    [(Stat.DamagePlusPct, 100), (Stat.AttackAndCastSpeedPlusPct, 30)]));
                passive.Add(NativeMinionAura("SpectreHulkingPhysAsLightning", 2402, 60,
                    [(Stat.PhysicalDamagePctToAddAsLightning, 30)]));
                break;
            case 10244 or 10245: // Dark Reaper / Perfect Dark Reaper: Nearby enemies have 50% reduced Life Regen
                enemy.Add(new(GuardianLifeRegenKey, 632, 60, -50, [0, unchecked((uint)-50), 0]));
                break;
            case 10269: // Perfect Forest Warrior: Nearby allies have Onslaught
                passive.Add(NativeMinionAura("SpectreOnslaught", 215, 60,
                    [(Stat.AttackSpeedPlusPct, 20), (Stat.BaseCastSpeedPlusPct, 20), (Stat.BaseMovementVelocityPlusPct, 20)]));
                break;
            case 10272: // Perfect Naval Officer: Aegis of the Sea (-5% Cold Damage Taken)
                passive.Add(NativeMinionAura("SpectreAegisOfTheSea", 2493, 30,
                    [(Stat.ColdDamageTakenPlusPct, -5)]));
                break;
            case 10281: // Dancing Sword: Nearby allies have 20% chance to Impale with Attacks
                passive.Add(NativeMinionAura("SpectreDancingSwordImpaleChance", 2406, 60,
                    [(Stat.AttacksImpaleOnHitPctChance, 20)]));
                break;
            case 10282: // Perfect Dancing Sword: 20% Impale Chance + 30% Impale Effect
                passive.Add(NativeMinionAura("SpectreDancingSwordImpaleChance", 2406, 60,
                    [(Stat.AttacksImpaleOnHitPctChance, 20)]));
                passive.Add(NativeMinionAura("SpectreDancingSwordImpaleEffect", 2404, 60,
                    [(Stat.ImpaleDebuffEffectPlusPct, 30)]));
                break;
        }
        state.PassiveAuras = [.. passive];
        state.EnemyAuras = [.. enemy];
    }

    static void SyncNativeMinionAuras(Player player, PlayerMinions.Minion source, double now)
    {
        if (source.Kind is not ("Spectre" or "AnimatedGuardian" or "Lightning")
            || OwnedFighter(player, source.Id) is not { } fighter) return;
        if (source.Kind == "AnimatedGuardian") SyncGuardianItemAuras(player, fighter);
        else if (source.Kind == "Spectre") SyncSpectrePassiveAuras(fighter, NativeMinionAuraStates.GetOrCreateValue(fighter));
        if (!NativeMinionAuraStates.TryGetValue(fighter, out var state)) return;
        SyncSharedMinionAuras(player, source, CombineNativeMinionAuras(state, now), now, double.PositiveInfinity);
        if (source.Kind is "AnimatedGuardian" or "Spectre")
            SyncGuardianEnemyAuras(player, fighter, CombineNativeEnemyAuras(state, now), now);
    }

    static void SyncGuardianItemAuras(Player player, GolemState.Golem guardian)
    {
        var state = NativeMinionAuraStates.GetOrCreateValue(guardian);
        if (ReferenceEquals(state.GuardianItems, guardian.Equipment)) return;
        state.GuardianItems = guardian.Equipment;
        (state.Auras, state.EnemyAuras) = BuildGuardianItemAuras(player, guardian);
    }
}
