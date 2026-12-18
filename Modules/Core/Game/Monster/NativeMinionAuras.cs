using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class NativeMinionAuraState
    {
        public PlayerMinions.Aura[] Auras = [];
        public double Until = double.PositiveInfinity;
        public Dictionary<byte, Item>? GuardianItems;
        public int EnemyCurseEffect;
    }

    static readonly RuleTable<GolemState.Golem, NativeMinionAuraState> NativeMinionAuraStates = new();
    const ushort DyingBreathCurseBuff = 291;
    const string DyingBreathCurseSource = "dying_breath_curse_aura";
    static (int LeerCast, int DyingBreath, int DyingBreathCurse) GuardianItemAuraRadii = (75, 75, 75);

    static void LoadGuardianItemAuraRadii()
    {
        var templates = ClientTables.TableOrEmpty("BuffTemplates");
        int Radius(string id)
        {
            foreach (var row in templates)
                if (row.Text("Id") == id && row.Int("AuraRadius") is > 0 and var radius) return radius;
            return 75;
        }
        GuardianItemAuraRadii = (Radius("DamageAuraUniqueHelmetDexInt2"), Radius("UndyingBreathDamageAuraUniqueStaff5"),
            Radius("UndyingBreathCurseAuraUniqueStaff5"));
    }

    // GrantedEffects rows for the itemised corpses' shared auras, including the Ruthless variants.
    static string? SpectreAuraFamily(int effect) => effect switch
    {
        1962 => "Haste",
        1975 => "Vitality",
        1984 => "Discipline",
        1991 or 1992 => "Grace",
        2001 or 2002 => "Determination",
        2012 => "Anger",
        2022 => "Hatred",
        2034 => "Wrath",
        2055 => "Clarity",
        3013 => "PurityOfFire",
        3018 => "PurityOfIce",
        3022 => "PurityOfLightning",
        10488 => "Zealotry",
        10500 => "Malevolence",
        10596 => "Precision",
        _ => null,
    };

    static bool HasSpectreAura(GolemState.Golem fighter, double now) =>
        NativeMinionAuraStates.TryGetValue(fighter, out var state) && state.Auras.Length > 0 && now < state.Until;

    static PlayerMinions.Aura NativeMinionAura(string skill, ushort row, int radius,
        (uint Key, int Value)[] stats)
    {
        var granted = ClientTables.Table("BuffDefinitions")[row].Ints("StatsKeys");
        var values = new uint[granted.Length];
        for (int i = 0; i < values.Length; i++)
        {
            uint key = (uint)granted[i] + 1;
            values[i] = unchecked((uint)Array.Find(stats, value => value.Key == key).Value);
        }
        return new(skill, row, radius, stats) { SharesWithAllies = true, BuffValues = values };
    }

    static PlayerMinions.Aura NativeSpectreAura(Player player, GolemState.Ability ability, string family, int radius)
    {
        ushort row = AuraCatalog.BuffRow(family);
        var skills = SkillsFor(player);
        AuraCatalog.Aura[] auras = [new(ability.Skill, ability.Effect, family, family, 0, row, 0, 0,
            SkillStats: [.. ability.Stats.Select(stat => (stat.Key, stat.Value))])];
        var stats = AuraCatalog.RawStats(auras, 0, skills, Stats).ToList();
        // Older Hatred effects can still carry this stat in addition to physical damage gained as cold.
        if (family == "Hatred" && GolemStat(ability.Stats, Stat.HatredAuraColdDamagePlusPctFinal) is not 0 and var coldMore)
            stats.Add((Stat.HatredAuraColdDamagePlusPctFinal, coldMore));

        var keys = ClientTables.Table("BuffDefinitions")[row].Ints("StatsKeys");
        var values = new uint[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            uint source = ((uint)keys[i] + 1) switch
            {
                Stat.AttackSpeedPlusPct when family == "Haste" => Stat.AttackSpeedPlusPctGrantedFromSkill,
                Stat.BaseCastSpeedPlusPct when family == "Haste" => Stat.CastSpeedPlusPctGrantedFromSkill,
                Stat.CriticalStrikeChancePlusPct when family == "Precision" => Stat.SkillBuffGrantsCriticalStrikeChancePlusPct,
                Stat.MalevolenceSkillEffectDurationPlusPct => Stat.DeliriumSkillEffectDurationPlusPct,
                var key => key,
            };
            values[i] = i == 0 ? 1 : unchecked((uint)GolemStat(ability.Stats, source));
        }
        return new(family, row, radius, [.. stats])
        {
            SharesWithAllies = true,
            PoolBonus = AuraCatalog.Bonus(auras, 0, skills, Stats),
            BuffValues = values,
        };
    }

    static bool ActivateNativeMinionAuraLocked(Player player, GolemState.Golem fighter, GolemState.Ability ability, double now)
    {
        string? family = fighter.Definition.Kind == "Spectre" ? SpectreAuraFamily(ability.Effect) : null;
        if (ability.Effect != 5906 && family is null) return false;
        int Get(uint key) => GolemStat(ability.Stats, key);
        int basis = 60 + Get(Stat.ActiveSkillBaseRadiusPlus);
        int radius = Math.Max(0, basis + basis * Get(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100);
        if (ability.Effect == 5906)
            radius = (int)Math.Round(radius * SkillArea.RadiusMultiplier(
                GolemStat(fighter.Own, Stat.SupportConcentratedEffectSkillAreaOfEffectPlusPctFinal)));
        var aura = family is not null ? NativeSpectreAura(player, ability, family, radius)
            : NativeMinionAura("LightningGolemWrath", 676, radius,
                [(Stat.AttackMinimumAddedLightningDamage, Get(Stat.AttackMinimumAddedLightningDamage)),
                 (Stat.AttackMaximumAddedLightningDamage, Get(Stat.AttackMaximumAddedLightningDamage)),
                 (Stat.SpellMinimumAddedLightningDamage, Get(Stat.SpellMinimumAddedLightningDamage)),
                 (Stat.SpellMaximumAddedLightningDamage, Get(Stat.SpellMaximumAddedLightningDamage))]);
        var state = NativeMinionAuraStates.GetOrCreateValue(fighter);
        state.Auras = [aura];
        state.Until = ability.Effect == 5906 ? now + SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
            _ => 0, key => Get(key) + GolemStat(fighter.Own, key), DurationKinds(player, ability.Effect)) : double.PositiveInfinity;
        if (ability.Effect == 5906) fighter.WrathUntil = state.Until;
        if (player.Minions.All.FirstOrDefault(minion => minion.Id == fighter.Id) is { } source)
        {
            SyncNativeMinionAuras(player, source, now);
            if (ability.Effect == 5906 && SharedMinionAuraEmitters.TryGetValue(player.Area, out var emitters)
                && emitters.TryGetValue(source.Id, out var emitter)
                && CancelledLightningGolemWrath.TryGetValue(emitter, out var cancelled))
            {
                CancelledLightningGolemWrath.Remove(emitter);
                foreach (uint recipient in cancelled) RefreshMinionAuraRecipient(emitter, recipient);
            }
        }
        return true;
    }

    static void SyncNativeMinionAuras(Player player, PlayerMinions.Minion source, double now)
    {
        if (source.Kind is not ("Spectre" or "AnimatedGuardian" or "Lightning")
            || OwnedFighter(player, source.Id) is not { } fighter) return;
        if (source.Kind == "AnimatedGuardian") SyncGuardianItemAuras(player, fighter, now);
        if (source.Kind == "Spectre") SyncSpectreEnemyAuras(player, fighter, now);
        NativeMinionAuraStates.TryGetValue(fighter, out var state);
        var auras = state?.Auras ?? [];
        if (source.Kind == "Spectre") auras = WithSpectrePassiveAuras(player, fighter, auras);
        if (state is null && auras.Length == 0)
        {
            ClearSharedMinionAuras(player, source.Id);
            return;
        }
        SyncSharedMinionAuras(player, source, auras, now, state?.Until ?? double.PositiveInfinity);
        if (source.Kind == "AnimatedGuardian" && state is not null
            && SharedMinionAuraEmitters.TryGetValue(player.Area, out var emitters)
            && emitters.TryGetValue(source.Id, out var emitter))
            SyncGuardianCurseAura(emitter, state.EnemyCurseEffect, now);
    }

    static void SyncGuardianItemAuras(Player player, GolemState.Golem guardian, double now)
    {
        var state = NativeMinionAuraStates.GetOrCreateValue(guardian);
        if (ReferenceEquals(state.GuardianItems, guardian.Equipment)) return;
        state.GuardianItems = guardian.Equipment;
        var local = ItemModStats.Sum(guardian.Equipment.Values, ItemsFor(player).Mods, local: true);
        state.EnemyCurseEffect = GolemStat(local, Stat.LocalDisplayAuraCurseEffectOnSelfPlusPct);
        var auras = new List<PlayerMinions.Aura>(3);
        int resistances = 0;
        if (guardian.Equipment.GetValueOrDefault(PlayerInventories.Helmet) is { } helmet)
        {
            var damage = new Dictionary<uint, int>();
            var mods = ItemsFor(player).Mods;
            EmptySocketPools.ApplyItemSocketScaling([helmet], mods, damage);
            resistances = ItemModStats.ModifierStatValue(helmet, mods, Stat.LocalDisplayNearbyEnemiesAllResistancesPct);
            if (damage.Count > 0)
                auras.Add(new(AuraCatalog.TyrantCrownAlly, 0, UniqueNearbyAuraRadius,
                    [.. damage.Select(stat => (stat.Key, stat.Value))]) { SharesWithAllies = true, RadiusIncludesSourceArea = true, IsItemAura = true });
        }
        auras.AddRange(ItemDamageAuras(local));
        state.Auras = [.. auras];
        SyncGuardianTyrantResistance(player, guardian, resistances, now);
        SyncGuardianEquipmentEnemyAuras(player, guardian);
    }

    public static IEnumerable<PlayerMinions.Aura> ItemDamageAuras(IReadOnlyDictionary<uint, int> local)
    {
        int leer = GolemStat(local, Stat.LocalDisplayAuraDamagePlusPct);
        int dyingBreath = GolemStat(local, Stat.LocalDisplayAuraDamagePlusPctAlliesOnly);
        if (leer > 0) yield return NativeMinionAura("LeerCast", 221, GuardianItemAuraRadii.LeerCast, [(Stat.DamagePlusPct, leer)]) with { IsItemAura = true };
        if (dyingBreath > 0)
            yield return NativeMinionAura("DyingBreath", 292, GuardianItemAuraRadii.DyingBreath,
                [(Stat.DamagePlusPct, dyingBreath)]) with { AffectsSource = false, IsItemAura = true };
    }

    const string EyeOfMaliceResistance = "eye_of_malice_resistance";

    public static void SyncCompanionResistanceAuras(Player player, uint entity, int tyrant, int eye)
    {
        Sync(ZoneKind.CompanionTyrantCrown, 1202, UniqueNearbyAuraRadius, TyrantCrownResistance, tyrant);
        Sync(ZoneKind.CompanionEyeOfMalice, 1459, 30, EyeOfMaliceResistance, eye);

        void Sync(ZoneKind kind, ushort buff, int radius, string stat, int value)
        {
            uint key = unchecked((uint)value);
            void Refresh(EntityId id)
            {
                if (player.Area.Monsters.GetValueOrDefault(id.Value) is not { } target) return;
                int applied = InZone(player, entity, kind, key, id.Value) ? value : 0;
                target.SetSourceValue(entity, stat, applied);
                if (applied == 0) player.Area.Buffs.Clear(id.Value, buff, entity);
                else
                {
                    uint wire = unchecked((uint)applied);
                    player.Area.Buffs.Set(id.Value, new(buff, entity,
                        Values: kind == ZoneKind.CompanionEyeOfMalice ? [wire, wire] : [wire]));
                }
            }
            var rules = new ZoneRules(ReachesHostileMonsters(player, body: false), new(entity), Refresh);
            SyncZones(player, entity, kind, value == 0 ? [] : [(key, radius, default)], rules);
        }
    }

    static void SyncGuardianTyrantResistance(Player player, GolemState.Golem guardian, int resistance, double now)
    {
        const ushort buff = 1202;
        const ZoneKind kind = ZoneKind.GuardianTyrantCrown;
        if (guardian.Definition.Kind != "AnimatedGuardian") return;
        void Refresh(EntityId id)
        {
            if (player.Area.Monsters.GetValueOrDefault(id.Value) is not { } target) return;
            int value = InZone(player, guardian.Id, kind, buff, id.Value) ? resistance : 0;
            target.SetSourceValue(guardian.Id, TyrantCrownResistance, value);
            if (value < 0) player.Area.Buffs.Set(id.Value, new(buff, guardian.Id, Values: [unchecked((uint)value)]));
            else player.Area.Buffs.Clear(id.Value, buff, guardian.Id);
        }
        // Recreate on an equipment change so subsequent movement events use that item's value.
        if (resistance < 0)
            SyncZones(player, guardian.Id, kind, [], new(ReachesHostileMonsters(player, body: false), new(guardian.Id), Refresh));
        SyncZones(player, guardian.Id, kind,
            resistance < 0 ? [(buff, UniqueNearbyAuraRadius, guardian.Monster.Walk.Position(now))] : [],
            new(ReachesHostileMonsters(player, body: false), new(guardian.Id), Refresh));
    }

    static void SyncGuardianCurseAura(MinionAuraEmitter emitter, int effect, double now)
    {
        var (owner, source, _) = emitter;
        int radius = (int)Math.Round(GuardianItemAuraRadii.DyingBreathCurse * emitter.RadiusScale);
        bool strengthChanged = emitter.EnemyCurseEffect != effect;
        if (!strengthChanged && (effect == 0 || emitter.EnemyCurseRadius == radius)) return;
        emitter.EnemyCurseEffect = effect;
        emitter.EnemyCurseRadius = radius;
        void Refresh(EntityId id)
        {
            if (owner.Area.Monsters.GetValueOrDefault(id.Value) is not { } target) return;
            int value = InZone(owner, source.Id, ZoneKind.MinionEnemyAura, DyingBreathCurseBuff, id.Value)
                ? emitter.EnemyCurseEffect : 0;
            target.SetSourceValue(source.Id, DyingBreathCurseSource, value);
            if (value > 0) owner.Area.Buffs.Set(id.Value, BuffRows.Spec(DyingBreathCurseBuff, source.Id, null, null));
            else owner.Area.Buffs.Clear(id.Value, DyingBreathCurseBuff, source.Id);
            if (!target.HasCurses) return;
            target.Curses.SetReceivedCurseEffect(DyingBreathCurseEffect(target));
            target.PresentationChanged?.Invoke();
        }
        SyncZones(owner, source.Id, ZoneKind.MinionEnemyAura,
            effect > 0 ? [(DyingBreathCurseBuff, radius, source.Monster.Walk.Position(now))] : [],
            new(ReachesHostileMonsters(owner, body: false), new(source.Id), Refresh));
        if (strengthChanged && effect > 0)
            foreach (var id in ZoneMembers(owner, source.Id, ZoneKind.MinionEnemyAura, DyingBreathCurseBuff)) Refresh(id);
    }

    static int DyingBreathCurseEffect(SpawnedMonster monster) => !monster.HasSourceValues ? 0
        : monster.SourceValues(DyingBreathCurseSource).Select(source => source.Value).DefaultIfEmpty().Max();
}
