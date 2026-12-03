using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ZoneKind MinionEnemyAuraZones = ZoneKind.MinionEnemyAura;

    // BuffDefinitions rows for Animated Guardian unique item auras & Garb of the Ephemeral's Divine Charges / Divinity.
    const ushort DivineChargeBuffRow = 34;              // divine_charge
    const ushort DivinityBuffRow = 1292;                // divinity
    const ushort LeerCastBuffRow = 221;                 // damage_aura
    const ushort DyingBreathCurseBuffRow = 291;         // unique_dying_breath_curse_aura
    const ushort DyingBreathDamageBuffRow = 292;        // unique_dying_breath_damage_aura
    const ushort SingularityBuffRow = 548;              // singularity_aura
    const ushort VictariosFlightBuffRow = 854;          // unique_victarios_flight_movement_velocity
    const ushort CrownTyrantFireBuffRow = 1182;         // unique_added_fire_damage_from_red_sockets
    const ushort CrownTyrantColdBuffRow = 1183;         // unique_added_cold_damage_from_green_sockets
    const ushort CrownTyrantLightningBuffRow = 1184;    // unique_added_lightning_damage_from_blue_sockets
    const ushort CrownTyrantChaosBuffRow = 1185;        // unique_added_chaos_damage_from_white_sockets
    const ushort CrownTyrantResistBuffRow = 1202;       // unique_reduced_enemy_all_resistance
    const ushort GarbCannotCritBuffRow = 1290;          // high_templar_unique_aura_cannot_crit
    const ushort GarbCannotBeSlowedBuffRow = 1291;      // high_templar_unique_aura_cannot_be_slowed
    const ushort DominanceDexBuffRow = 1295;            // dominance_aura_dexterity
    const ushort DominanceIntBuffRow = 1296;            // dominance_aura_intelligence
    const ushort SignOfSinEaterBuffRow = 1336;          // elemental_ailments_go_to_owner
    const ushort EyeOfMaliceBuffRow = 1459;             // eye_of_desire_increased_resistances
    const ushort DominanceStrBlockBuffRow = 1969;       // dominance_aura_strength_block
    const ushort LegacyOfFuryScorchBuffRow = 2090;      // unique_legacy_of_fury_scorched
    const ushort BloodPriceLifeReservedBuffRow = 2168;  // unique_life_reservation_aura

    // SpawnedMonster source-value keys for AG enemy auras.
    const string GuardianCannotCritKey = "ag_cannot_crit";
    const string GuardianAllResistKey = "ag_all_resist";
    const string GuardianCurseEffectKey = "ag_curse_effect";
    const string GuardianScorchResistKey = "ag_scorch_resist";
    const string GuardianEyeOfMaliceKey = "ag_eye_of_malice";
    const string GuardianLifeReservedKey = "ag_life_reserved";
    const string GuardianHinderKey = "ag_hinder";
    const string GuardianPrideKey = "minion_pride";
    const string GuardianLifeRegenKey = "minion_life_regen";

    // Garb of the Ephemeral: Divine Charges (1s cooldown, up to 10) -> Divinity (10s: +20% size, 75% more ele dmg, 25% less ele dmg taken, curse immune).
    const double DivineChargeCooldownSeconds = 1.0;
    const int DivinityActorScalePct = 20;
    const int DivinityMoreElementalDamagePct = 75;
    const int DivinityLessElementalDamageTakenPct = -25;

    sealed class GuardianDivinityState
    {
        public int Charges;
        public int ShownCharges;
        public double LastChargeAt = double.NegativeInfinity;
        public double DivinityUntil = double.NegativeInfinity;
        public bool DivinityShown;
    }

    sealed record GuardianEnemyAura(string Key, ushort BuffRow, int Radius, int Value, uint[]? BuffValues = null);

    sealed class GuardianEnemyAuraEmitter(Player owner, GolemState.Golem guardian)
    {
        public readonly Player Owner = owner;
        public readonly GolemState.Golem Guardian = guardian;
        public GuardianEnemyAura[] Auras = [];
        public double RadiusScale = 1;
    }

    static readonly RuleTable<GolemState.Golem, GuardianDivinityState> GuardianDivinityStates = new();
    static readonly RuleTable<GameArea, Dictionary<uint, GuardianEnemyAuraEmitter>> GuardianEnemyAuraEmitters = new();

    static int ScaleGuardianAuraStat(int value, int nonCurseEffectPct) =>
        nonCurseEffectPct == 0 ? value : (int)Math.Truncate(value * Math.Max(0, 1 + nonCurseEffectPct / 100d));

    static (PlayerMinions.Aura[] Ally, GuardianEnemyAura[] Enemy) BuildGuardianItemAuras(Player player, GolemState.Golem guardian)
    {
        var mods = ItemsFor(player).Mods;
        int leer = 0, dyingDamage = 0, dyingCurse = 0, victarioMove = 0;
        int crownAllResist = 0, crownFireMin = 0, crownFireMax = 0, crownColdMin = 0, crownColdMax = 0;
        int crownLightningMin = 0, crownLightningMax = 0, crownChaosMin = 0, crownChaosMax = 0;
        int eyeOfMalice = 0, bloodPrice = 0, singularityHinder = 0, scorchEffect = 0;
        bool garbNoSlow = false, garbNoCrit = false, legacyScorch = false, sinEater = false;
        int domBlockPer100 = 0, domCritPer100 = 0, domCastPer100 = 0;

        foreach (var item in guardian.Equipment.Values)
        {
            int red = 0, green = 0, blue = 0, white = 0;
            foreach (var socket in item.Sockets)
                switch (socket.Colour)
                {
                    case SocketColour.Red: red++; break;
                    case SocketColour.Green: green++; break;
                    case SocketColour.Blue: blue++; break;
                    case SocketColour.White: white++; break;
                }

            foreach (var mod in ItemModStats.AllMods(item))
            {
                if (mods.ByHash(mod.Hash) is not { } row) continue;
                for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                {
                    int v = mod.Values[s];
                    if (v == 0) continue;
                    switch (row.Stats[s].Id)
                    {
                        case Stat.LocalDisplayAuraDamagePlusPct: leer += v; break;
                        case Stat.LocalDisplayAuraDamagePlusPctAlliesOnly: dyingDamage += v; break;
                        case Stat.LocalDisplayAuraCurseEffectOnSelfPlusPct: dyingCurse += v; break;
                        case Stat.LocalDisplayMovementSpeedPlusPctForYouAndNearbyAllies: victarioMove += v; break;
                        case Stat.LocalDisplayNearbyAlliesActionSpeedCannotBeReducedBelowBase: garbNoSlow = true; break;
                        case Stat.LocalDisplayNearbyEnemiesCannotCrit: garbNoCrit = true; break;
                        case Stat.LocalDisplayNearbyEnemiesAllResistancesPct: crownAllResist += v; break;
                        case Stat.LocalGrantsAuraMinimumAddedFireDamagePerRedSocket: crownFireMin += v * red; break;
                        case Stat.LocalGrantsAuraMaximumAddedFireDamagePerRedSocket: crownFireMax += v * red; break;
                        case Stat.LocalGrantsAuraMinimumAddedColdDamagePerGreenSocket: crownColdMin += v * green; break;
                        case Stat.LocalGrantsAuraMaximumAddedColdDamagePerGreenSocket: crownColdMax += v * green; break;
                        case Stat.LocalGrantsAuraMinimumAddedLightningDamagePerBlueSocket: crownLightningMin += v * blue; break;
                        case Stat.LocalGrantsAuraMaximumAddedLightningDamagePerBlueSocket: crownLightningMax += v * blue; break;
                        case Stat.LocalGrantsAuraMinimumAddedChaosDamagePerWhiteSocket: crownChaosMin += v * white; break;
                        case Stat.LocalGrantsAuraMaximumAddedChaosDamagePerWhiteSocket: crownChaosMax += v * white; break;
                        case Stat.LocalDisplayNearbyEnemiesScorched: legacyScorch = true; break;
                        case Stat.ScorchEffectPlusPct: scorchEffect += v; break;
                        case Stat.LocalDisplayFireAndColdResistDebuff: eyeOfMalice += v; break;
                        case Stat.LocalDisplayNearbyEnemyLifeReservedByStatPct: bloodPrice += v; break;
                        case Stat.LocalDisplayNearbyEnemiesMovementSpeedPlusPct: singularityHinder = Math.Max(singularityHinder, Math.Abs(v)); break;
                        case Stat.LocalDisplayYouGetElementalAilmentsInsteadOfAllies: sinEater = true; break;
                        case Stat.DominanceAdditionalBlockPctOnNearbyAlliesPer100Strength: domBlockPer100 += v; break;
                        case Stat.DominanceCriticalStrikeMultiplierPlusOnNearbyAlliesPer100Dexterity: domCritPer100 += v; break;
                        case Stat.DominanceCastSpeedPlusPctOnNearbyAlliesPer100Intelligence: domCastPer100 += v; break;
                    }
                }
            }
        }

        int auraEffectPct = GolemStat(guardian.Gear, Stat.NonCurseAuraEffectPlusPct);
        var ally = new List<PlayerMinions.Aura>();
        if (leer > 0)
            ally.Add(NativeMinionAura("LeerCast", LeerCastBuffRow, GuardianItemAuraRadii.LeerCast,
                [(Stat.DamagePlusPct, ScaleGuardianAuraStat(leer, auraEffectPct))]));
        if (dyingDamage > 0)
            ally.Add(NativeMinionAura("DyingBreath", DyingBreathDamageBuffRow, GuardianItemAuraRadii.DyingBreath,
                [(Stat.DamagePlusPct, ScaleGuardianAuraStat(dyingDamage, auraEffectPct))]) with { AffectsSource = false });
        if (victarioMove > 0)
            ally.Add(NativeMinionAura("VictariosFlight", VictariosFlightBuffRow, 50,
                [(Stat.BaseMovementVelocityPlusPct, ScaleGuardianAuraStat(victarioMove, auraEffectPct))]));
        if (garbNoSlow)
            ally.Add(NativeMinionAura("GarbCannotBeSlowed", GarbCannotBeSlowedBuffRow, 50,
                [(Stat.ActionSpeedCannotBeReducedBelowBase, 1)]) with { AffectsSource = false });
        if (crownFireMin > 0 || crownFireMax > 0)
            ally.Add(NativeMinionAura("CrownOfTheTyrantFire", CrownTyrantFireBuffRow, 60,
                [(Stat.GlobalMinimumAddedFireDamage, ScaleGuardianAuraStat(crownFireMin, auraEffectPct)),
                 (Stat.GlobalMaximumAddedFireDamage, ScaleGuardianAuraStat(crownFireMax, auraEffectPct))]));
        if (crownColdMin > 0 || crownColdMax > 0)
            ally.Add(NativeMinionAura("CrownOfTheTyrantCold", CrownTyrantColdBuffRow, 60,
                [(Stat.GlobalMinimumAddedColdDamage, ScaleGuardianAuraStat(crownColdMin, auraEffectPct)),
                 (Stat.GlobalMaximumAddedColdDamage, ScaleGuardianAuraStat(crownColdMax, auraEffectPct))]));
        if (crownLightningMin > 0 || crownLightningMax > 0)
            ally.Add(NativeMinionAura("CrownOfTheTyrantLightning", CrownTyrantLightningBuffRow, 60,
                [(Stat.GlobalMinimumAddedLightningDamage, ScaleGuardianAuraStat(crownLightningMin, auraEffectPct)),
                 (Stat.GlobalMaximumAddedLightningDamage, ScaleGuardianAuraStat(crownLightningMax, auraEffectPct))]));
        if (crownChaosMin > 0 || crownChaosMax > 0)
            ally.Add(NativeMinionAura("CrownOfTheTyrantChaos", CrownTyrantChaosBuffRow, 60,
                [(Stat.GlobalMinimumAddedChaosDamage, ScaleGuardianAuraStat(crownChaosMin, auraEffectPct)),
                 (Stat.GlobalMaximumAddedChaosDamage, ScaleGuardianAuraStat(crownChaosMax, auraEffectPct))]));
        if (sinEater)
            ally.Add(NativeMinionAura("SignOfTheSinEater", SignOfSinEaterBuffRow, 60,
                [(Stat.RedirectElementalAilmentsToAuraOwner, 1)]) with { AffectsSource = false });

        if (domBlockPer100 > 0 || domCritPer100 > 0 || domCastPer100 > 0)
        {
            int allAttr = GolemStat(guardian.Gear, Stat.AdditionalAllAttributes);
            int str = GolemStat(guardian.Gear, Stat.AdditionalStrength) + GolemStat(guardian.Gear, Stat.AdditionalStrengthAndDexterity)
                + GolemStat(guardian.Gear, Stat.AdditionalStrengthAndIntelligence) + allAttr;
            int dex = GolemStat(guardian.Gear, Stat.AdditionalDexterity) + GolemStat(guardian.Gear, Stat.AdditionalStrengthAndDexterity)
                + GolemStat(guardian.Gear, Stat.AdditionalDexterityAndIntelligence) + allAttr;
            int intel = GolemStat(guardian.Gear, Stat.AdditionalIntelligence) + GolemStat(guardian.Gear, Stat.AdditionalStrengthAndIntelligence)
                + GolemStat(guardian.Gear, Stat.AdditionalDexterityAndIntelligence) + allAttr;
            if (domBlockPer100 > 0 && str >= 100)
                ally.Add(NativeMinionAura("MaskTribunalBlock", DominanceStrBlockBuffRow, 50,
                    [(Stat.AdditionalBlockPct, ScaleGuardianAuraStat(domBlockPer100 * (str / 100), auraEffectPct))]));
            if (domCritPer100 > 0 && dex >= 100)
                ally.Add(NativeMinionAura("MaskTribunalCrit", DominanceDexBuffRow, 50,
                    [(Stat.BaseCriticalStrikeMultiplierPlus, ScaleGuardianAuraStat(domCritPer100 * (dex / 100), auraEffectPct))]));
            if (domCastPer100 > 0 && intel >= 100)
                ally.Add(NativeMinionAura("MaskTribunalCast", DominanceIntBuffRow, 50,
                    [(Stat.BaseCastSpeedPlusPct, ScaleGuardianAuraStat(domCastPer100 * (intel / 100), auraEffectPct))]));
        }

        var enemy = new List<GuardianEnemyAura>();
        if (garbNoCrit)
            enemy.Add(new(GuardianCannotCritKey, GarbCannotCritBuffRow, 60, 1, [1]));
        if (crownAllResist != 0)
        {
            int scaled = ScaleGuardianAuraStat(crownAllResist, auraEffectPct);
            enemy.Add(new(GuardianAllResistKey, CrownTyrantResistBuffRow, 60, scaled, [unchecked((uint)scaled)]));
        }
        if (dyingCurse > 0)
        {
            int scaled = ScaleGuardianAuraStat(dyingCurse, auraEffectPct);
            enemy.Add(new(GuardianCurseEffectKey, DyingBreathCurseBuffRow, GuardianItemAuraRadii.DyingBreath, scaled, [unchecked((uint)scaled)]));
        }
        if (legacyScorch)
        {
            int scorchMag = -(int)Math.Clamp(Math.Truncate(15 * Math.Max(0, 1 + scorchEffect / 100d)), 1, 30);
            enemy.Add(new(GuardianScorchResistKey, LegacyOfFuryScorchBuffRow, 30, scorchMag, [unchecked((uint)scorchMag)]));
        }
        if (eyeOfMalice != 0)
        {
            int scaled = ScaleGuardianAuraStat(eyeOfMalice, auraEffectPct);
            enemy.Add(new(GuardianEyeOfMaliceKey, EyeOfMaliceBuffRow, 30, scaled, [unchecked((uint)scaled), unchecked((uint)scaled)]));
        }
        if (bloodPrice > 0)
        {
            int scaled = Math.Clamp(ScaleGuardianAuraStat(bloodPrice, auraEffectPct), 1, 99);
            enemy.Add(new(GuardianLifeReservedKey, BloodPriceLifeReservedBuffRow, 30, scaled, [unchecked((uint)scaled)]));
        }
        if (singularityHinder > 0)
            enemy.Add(new(GuardianHinderKey, SingularityBuffRow, 25, singularityHinder, [unchecked((uint)-singularityHinder), 1]));

        return ([.. ally], [.. enemy]);
    }

    static bool GuardianEnemyAuraActive(GuardianEnemyAuraEmitter emitter)
    {
        var owner = emitter.Owner;
        var g = emitter.Guardian;
        return owner.PlayerLife > 0 && !owner.Closed && !owner.LeavingArea
            && g.Monster is { Dead: false, Life: > 0 }
            && ReferenceEquals(owner.Area.Monsters.GetValueOrDefault(g.Id), g.Monster);
    }

    static void SyncGuardianEnemyAuras(Player player, GolemState.Golem guardian, GuardianEnemyAura[] auras, double now)
    {
        if (player.Frames.Area is not { } area) return;
        if (auras.Length == 0)
        {
            ClearGuardianEnemyAuras(player, guardian.Id);
            return;
        }
        var emitters = GuardianEnemyAuraEmitters.GetOrCreateValue(area);
        if (!emitters.TryGetValue(guardian.Id, out var emitter) || !ReferenceEquals(emitter.Guardian, guardian))
            emitters[guardian.Id] = emitter = new(player, guardian);
        if (!GuardianEnemyAuraActive(emitter))
        {
            ClearGuardianEnemyAuras(player, guardian.Id);
            return;
        }
        int aoePct = GolemStat(guardian.Gear, Stat.BaseAuraAreaOfEffectPlusPct)
            + guardian.Monster.Effects[Stat.BaseSkillAreaOfEffectPlusPct];
        double radiusScale = Math.Sqrt(Math.Max(0, 1 + aoePct / 100d));
        bool same = emitter.RadiusScale == radiusScale && emitter.Auras.Length == auras.Length
            && emitter.Auras.Zip(auras).All(p => p.First.Key == p.Second.Key && p.First.Value == p.Second.Value && p.First.Radius == p.Second.Radius);
        if (same) return;

        foreach (var old in emitter.Auras)
            if (!auras.Any(next => next.Key == old.Key && next.BuffRow == old.BuffRow))
                foreach (var id in ZoneMembers(player, guardian.Id, MinionEnemyAuraZones, old.BuffRow))
                    ClearGuardianEnemyAuraOn(player, guardian.Id, old, id.Value);

        emitter.Auras = auras;
        emitter.RadiusScale = radiusScale;
        var at = guardian.Monster.Walk.Position(now);
        SyncZones(player, guardian.Id, MinionEnemyAuraZones,
            auras.Select(aura => ((uint)aura.BuffRow, (int)Math.Round(aura.Radius * radiusScale), at)),
            new(ReachesHostileMonsters(player, body: false), new(guardian.Id),
                recipient => RefreshGuardianEnemyAuraRecipient(emitter, recipient.Value)));
    }

    static void RefreshGuardianEnemyAuraRecipient(GuardianEnemyAuraEmitter emitter, uint targetId)
    {
        var owner = emitter.Owner;
        if (!owner.Area.Monsters.TryGetValue(targetId, out var monster)) return;
        bool active = GuardianEnemyAuraActive(emitter) && !monster.Dead && monster.Life > 0 && monster.Hostile;
        uint sourceId = emitter.Guardian.Id;
        foreach (var aura in emitter.Auras)
        {
            bool inside = active && InZone(owner, sourceId, MinionEnemyAuraZones, aura.BuffRow, targetId);
            if (inside)
            {
                monster.SetSourceValue(sourceId, aura.Key, aura.Value);
                owner.Area.Buffs.Set(targetId, new(aura.BuffRow, sourceId, Values: aura.BuffValues));
                if (aura.Key == GuardianLifeReservedKey)
                    ApplyGuardianLifeReservationLocked(owner, targetId, monster);
            }
            else
            {
                monster.SetSourceValue(sourceId, aura.Key, 0);
                owner.Area.Buffs.Clear(targetId, aura.BuffRow, sourceId);
            }
        }
    }

    static void ClearGuardianEnemyAuraOn(Player owner, uint sourceId, GuardianEnemyAura aura, uint targetId)
    {
        if (owner.Area.Monsters.TryGetValue(targetId, out var monster))
            monster.SetSourceValue(sourceId, aura.Key, 0);
        owner.Area.Buffs.Clear(targetId, aura.BuffRow, sourceId);
    }

    static void ClearGuardianEnemyAuras(Player owner, uint sourceId)
    {
        if (owner.Frames.Area is not { } area || !GuardianEnemyAuraEmitters.TryGetValue(area, out var emitters)
            || !emitters.Remove(sourceId, out var emitter)) return;
        foreach (var aura in emitter.Auras)
            foreach (var id in ZoneMembers(owner, sourceId, MinionEnemyAuraZones, aura.BuffRow))
                ClearGuardianEnemyAuraOn(owner, sourceId, aura, id.Value);
        DropZones(owner, sourceId, MinionEnemyAuraZones);
    }

    static void ApplyGuardianLifeReservationLocked(Player owner, uint targetId, SpawnedMonster monster)
    {
        if (!monster.HasSourceValues || monster.Dead || monster.Life == 0 || monster.MaxLife <= 1) return;
        int reserved = 0;
        foreach (var (_, v) in monster.SourceValues(GuardianLifeReservedKey))
            if (v > reserved) reserved = v;
        if (reserved <= 0) return;
        uint cap = (uint)Math.Max(1L, monster.MaxLife * (100L - Math.Clamp(reserved, 0, 99)) / 100L);
        if (monster.Life > cap)
        {
            monster.Life = cap;
            owner.Minions.OutputQueue.Add(new([], "Blood Price life reservation", targetId, monster, PlayerMinions.OutputKind.Life));
        }
    }

    static bool GuardianEnemyCannotCrit(SpawnedMonster source) =>
        source.HasSourceValues && source.SourceValues(GuardianCannotCritKey).Any();

    static int GuardianEnemyAllResistPct(SpawnedMonster target)
    {
        if (!target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianAllResistKey))
            if (v < best) best = v;
        return best;
    }

    static int GuardianEnemyScorchResistPct(SpawnedMonster target, DamageType type)
    {
        if (!DamageTypes.IsElemental(type) || !target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianScorchResistKey))
            if (v < best) best = v;
        return best;
    }

    static int GuardianEnemyEyeOfMalicePct(SpawnedMonster target, DamageType type)
    {
        if (type is not (DamageType.Fire or DamageType.Cold) || !target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianEyeOfMaliceKey))
            if (v > best) best = v;
        return best;
    }

    static int GuardianEnemyCurseEffectPct(SpawnedMonster target)
    {
        if (!target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianCurseEffectKey))
            if (v > best) best = v;
        return best;
    }

    static int GuardianEnemyHinderPct(SpawnedMonster target)
    {
        if (!target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianHinderKey))
            if (v > best) best = v;
        return best;
    }

    static int GuardianEnemyPridePct(SpawnedMonster target)
    {
        if (!target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianPrideKey))
            if (v > best) best = v;
        return best;
    }

    static int GuardianEnemyLifeRegenPct(SpawnedMonster target)
    {
        if (!target.HasSourceValues) return 0;
        int best = 0;
        foreach (var (_, v) in target.SourceValues(GuardianLifeRegenKey))
            if (v < best) best = v;
        return best;
    }

    // --- Garb of the Ephemeral: Divine Charges & Divinity on the Animated Guardian ---

    static bool GuardianDivinityActive(GolemState.Golem golem, double now) =>
        golem.Definition.Kind == "AnimatedGuardian"
        && GuardianDivinityStates.TryGetValue(golem, out var state) && now < state.DivinityUntil;

    static void GuardianDivineChargeOnHitLocked(Player player, GolemState.Golem golem, double now)
    {
        if (golem.Definition.Kind != "AnimatedGuardian" || golem.Monster.Dead || golem.Monster.Life == 0) return;
        int chance = GolemStat(golem.Gear, Stat.GainDivineChargeOnHitPct);
        int maxCharges = GolemStat(golem.Gear, Stat.MaximumDivineCharges);
        if (chance <= 0 || maxCharges <= 0) return;
        var state = GuardianDivinityStates.GetOrCreateValue(golem);
        if (now < state.DivinityUntil) return; // cannot gain Divine Charges while Divinity is active
        if (now - state.LastChargeAt < DivineChargeCooldownSeconds) return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        state.LastChargeAt = now;
        state.Charges++;
        if (state.Charges >= maxCharges)
        {
            state.Charges = 0;
            if (state.ShownCharges > 0)
            {
                player.Area.Buffs.Clear(golem.Id, DivineChargeBuffRow, golem.Id);
                state.ShownCharges = 0;
            }
            SetStats(player, golem.Id, [(Stat.CurrentDivineCharges, 0)]);
            int durationMs = GolemStat(golem.Gear, Stat.GainDivinityMsWhenReachingMaximumDivineCharges);
            double duration = durationMs > 0 ? durationMs / 1000.0 : 10.0;
            state.DivinityUntil = now + duration;
            state.DivinityShown = true;
            player.Area.Buffs.Set(golem.Id, new(DivinityBuffRow, golem.Id,
                Values: [DivinityActorScalePct, DivinityMoreElementalDamagePct, unchecked((uint)DivinityLessElementalDamageTakenPct), 1, 1],
                U68: Buff.Seconds(duration)));
            // Refresh AG modifiers immediately so actor scale, curse immunity, and elemental damage/mitigation apply right away.
            RefreshGolemLocked(player, golem, CharacterPlayerStats(player), now);
        }
        else if (state.ShownCharges != state.Charges)
        {
            state.ShownCharges = state.Charges;
            SetStats(player, golem.Id, [(Stat.MaximumDivineCharges, maxCharges), (Stat.CurrentDivineCharges, state.Charges)]);
            player.Area.Buffs.Set(golem.Id, new(DivineChargeBuffRow, golem.Id,
                Stacks: (ushort)state.Charges, KeepInstance: true));
        }
    }

    static void TickGuardianDivinityLocked(Player player, GolemState.Golem golem, double now)
    {
        if (golem.Definition.Kind != "AnimatedGuardian"
            || !GuardianDivinityStates.TryGetValue(golem, out var state)) return;
        if (state.DivinityShown && now >= state.DivinityUntil)
        {
            state.DivinityShown = false;
            state.DivinityUntil = double.NegativeInfinity;
            player.Area.Buffs.Clear(golem.Id, DivinityBuffRow, golem.Id);
            RefreshGolemLocked(player, golem, CharacterPlayerStats(player), now);
        }
    }

    static void ClearGuardianDivinityLocked(Player player, GolemState.Golem golem)
    {
        if (!GuardianDivinityStates.TryGetValue(golem, out var state)) return;
        if (state.ShownCharges > 0) player.Area.Buffs.Clear(golem.Id, DivineChargeBuffRow, golem.Id);
        if (state.DivinityShown) player.Area.Buffs.Clear(golem.Id, DivinityBuffRow, golem.Id);
        GuardianDivinityStates.Remove(golem);
    }

    static void AddGuardianDivinityStats(GolemState.Golem golem, double now, Dictionary<uint, int> values)
    {
        if (!GuardianDivinityActive(golem, now)) return;
        values[Stat.BaseActorScalePlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseActorScalePlusPct) + DivinityActorScalePct);
        values[Stat.DivinityElementalDamagePlusPctFinal] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.DivinityElementalDamagePlusPctFinal) + DivinityMoreElementalDamagePct);
        values[Stat.DivinityElementalDamageTakenPlusPctFinal] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.DivinityElementalDamageTakenPlusPctFinal) + DivinityLessElementalDamageTakenPct);
        values[Stat.CannotGainDivineCharges] = 1;
        values[Stat.ImmuneToCurses] = 1;
    }

    // --- Gravebind on Animated Guardian ---

    static bool GuardianHasGravebind(Player player, GolemState.Golem guardian)
    {
        var mods = ItemsFor(player).Mods;
        foreach (var item in guardian.Equipment.Values)
            if (ItemModStats.LocalValue(item, mods, Stat.LocalDisplayEnemiesKilledNearbyCountAsBeingKilledByYou) != 0)
                return true;
        return false;
    }

    static void CreditGuardianGravebindKillLocked(Player player, (int X, int Y) deathAt, double now, GolemState.Golem? directKiller = null)
    {
        if (player.Summons.GuardianEquipment.Count == 0) return;
        foreach (var g in player.Summons.Fighters.Values)
        {
            if (g.Definition.Kind != "AnimatedGuardian" || ReferenceEquals(g, directKiller)
                || g.Monster.Dead || g.Monster.Life == 0 || !GolemCurrent(player, g)) continue;
            if (Dist(g.Monster.Walk.Position(now), deathAt) > GravebindRadius) continue;
            if (!GuardianHasGravebind(player, g)) continue;
            QueueGuardianWeaponOnKillLocked(player, g, deathAt, now);
            int lifeOnKill = GolemStat(g.Gear, Stat.BaseLifeGainedOnEnemyDeath);
            if (lifeOnKill > 0 && g.Monster.Life < g.Monster.MaxLife)
            {
                g.Monster.Life = (uint)Math.Min(g.Monster.MaxLife, (long)g.Monster.Life + lifeOnKill);
                player.Minions.OutputQueue.Add(new([], "AG life gained on Gravebind kill", g.Id, g.Monster, PlayerMinions.OutputKind.Life));
            }
            return;
        }
    }

    // --- Sign of the Sin Eater: redirect elemental ailments from nearby allies onto the AG ---

    static bool TryRedirectPlayerElementalAilmentToGuardianLocked(Player player, DamagePacket taken, bool critical, double now)
    {
        if (player.Summons.GuardianEquipment.Count == 0) return false;
        var here = player.Walk.Position(now);
        foreach (var g in player.Summons.Fighters.Values)
        {
            if (g.Definition.Kind != "AnimatedGuardian" || g.Monster.Dead || g.Monster.Life == 0
                || !GolemCurrent(player, g)) continue;
            if (Dist(here, g.Monster.Walk.Position(now)) > 60) continue;
            if (!GuardianHasSignOfTheSinEater(player, g)) continue;
            g.Monster.Ailments.Inflict(taken, critical, g.Monster.MaxLife, now, _ => 0, name => g.Monster.Effects[name], player.IncomingHitRandom);
            return true;
        }
        return false;
    }

    static bool GuardianHasSignOfTheSinEater(Player player, GolemState.Golem guardian)
    {
        var mods = ItemsFor(player).Mods;
        foreach (var item in guardian.Equipment.Values)
            foreach (var mod in ItemModStats.AllMods(item))
            {
                if (mods.ByHash(mod.Hash) is not { } row) continue;
                for (int s = 0; s < row.Stats.Count && s < mod.Values.Count; s++)
                    if (row.Stats[s].Id == Stat.LocalDisplayYouGetElementalAilmentsInsteadOfAllies && mod.Values[s] != 0)
                        return true;
            }
        return false;
    }
}
