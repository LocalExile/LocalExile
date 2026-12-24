using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>The four map-wide Eldritch altar elemental aura gains carried by a player; passed by value so a hit
    /// does not allocate a dictionary.</summary>
    readonly struct EldritchAltarAura(int fire, int cold, int lightning, int chaos)
    {
        public readonly int Fire = fire, Cold = cold, Lightning = lightning, Chaos = chaos;
        public bool Any => (Fire | Cold | Lightning | Chaos) != 0;
        public int Get(uint stat) => stat switch
        {
            Stat.PhysicalDamagePctToAddAsFire => Fire,
            Stat.PhysicalDamagePctToAddAsCold => Cold,
            Stat.PhysicalDamagePctToAddAsLightning => Lightning,
            Stat.PhysicalDamagePctToAddAsChaos => Chaos,
            _ => 0,
        };
    }

    static EldritchAltarAura EldritchAltarAuraStats(Player victim, SpawnedMonster source,
        IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int fire = playerStats.GetValueOrDefault(Stat.DisplayAltarFireAura);
        int cold = playerStats.GetValueOrDefault(Stat.DisplayAltarColdAura);
        int lightning = playerStats.GetValueOrDefault(Stat.DisplayAltarLightningAura);
        int chaos = playerStats.GetValueOrDefault(Stat.DisplayAltarChaosAura);
        if ((fire | cold | lightning | chaos) == 0 || !source.Hostile || source.TemporaryAllyUntil > now) return default;

        // Each live player carries the same map altar penalties. Overlapping players do not repeat a choice.
        const double radius = 4 * CellsPerMetre;
        var position = source.Walk.Position(now);
        if (!AltarAuraNearby(victim, victim.Instance, position, now, radius))
        {
            var peers = victim.Frames.Players();
            bool found = false;
            for (int i = 0; i < peers.Length; i++)
                if (AltarAuraNearby(peers[i], victim.Instance, position, now, radius)) { found = true; break; }
            if (!found) return default;
        }
        return new EldritchAltarAura(fire, cold, lightning, chaos);

        static bool AltarAuraNearby(Player player, InstanceState? instance, (int X, int Y) position, double now, double radius) =>
            ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && Dist(player.Walk.Position(now), position) <= radius;
    }

    // What a hit built from the monster's stats reads that TemporaryMonsterDamage reads again when it lands.
    static readonly uint[] LandingDamageStats =
    [
        Stat.DamagePlusPct, Stat.PhysicalDamagePlusPct,
        Stat.PhysicalDamagePctToAddAsFire, Stat.PhysicalDamagePctToAddAsCold,
        Stat.PhysicalDamagePctToAddAsLightning, Stat.PhysicalDamagePctToAddAsChaos,
    ];

    /// <summary>The stats to build a skill's hit from when the monster uses it, for a hit that then goes through
    /// <see cref="MonsterTemporaryHit(SpawnedMonster, MonsterAttack, Random)"/>: all it has now, except that the stats
    /// added when the hit lands come from its mods and curses only, so that each source counts once.</summary>
    public static MonsterModEffects MonsterCastEffects(SpawnedMonster monster)
    {
        if (monster.EncounterStats is null && monster.BuffStats is null && monster.TemporaryStats.Count == 0)
            return monster.Effects;
        var stats = new Dictionary<uint, int>(monster.Effects.Stats);
        foreach (uint key in LandingDamageStats)
            stats[key] = monster.Mods.Effects[key] + (monster.ExistingCurses?.Stats.GetValueOrDefault(key) ?? 0);
        return new MonsterModEffects(stats);
    }

    public static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, MonsterAttack attack, Random random) =>
        MonsterTemporaryHit(monster, attack, random, null, default);

    public static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, MonsterAttack attack, Random random,
        IReadOnlyDictionary<uint, int>? nearbyStats) =>
        MonsterTemporaryHit(monster, attack, random, nearbyStats, default);

    /// <summary>Public entry for separate modules (Ultimatum, etc.): applies the victim player's map-wide altar aura
    /// when the attacking monster is near that player or another live player in the instance.</summary>
    public static DamagePacket MonsterTemporaryHit(Player victim, SpawnedMonster monster, MonsterAttack attack, Random random) =>
        MonsterTemporaryHit(monster, attack, random, null,
            EldritchAltarAuraStats(victim, monster, PlayerStatValues(victim), AreaTime(victim)));

    static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, MonsterAttack attack, Random random,
        EldritchAltarAura altarAura) =>
        MonsterTemporaryHit(monster, attack, random, null, altarAura);

    static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, MonsterAttack attack, Random random,
        IReadOnlyDictionary<uint, int>? nearbyStats, EldritchAltarAura altarAura)
    {
        bool isAttack = !attack.Spell && !attack.Secondary;
        var hit = MonsterTemporaryHit(monster, attack.Damage, random, attack: isAttack,
            spell: attack.Spell && !attack.Secondary, nearbyStats: nearbyStats, altarAura: altarAura);
        // The active skill's final modifiers apply after conversion, including temporary gains as elements.
        var effects = monster.Mods.Effects;
        if (isAttack && effects[Stat.ActiveSkillAttackDamagePlusPctFinal] is int more and not 0)
            hit = hit.Scale(Math.Max(0, 1 + more / 100d));
        if (effects[Stat.ActiveSkillElementalDamagePlusPctFinal] is int elemental and not 0)
            hit = ScaleElements(hit, Math.Max(0, 1 + elemental / 100d));
        static DamagePacket ScaleElements(DamagePacket packet, double factor) =>
            packet.Select((type, range) => DamageTypes.IsElemental(type) ? range.Scale(factor) : range);
        return attack.OnlyDamageType is { } type && !ReferenceEquals(hit, attack.Damage)
            ? DamagePacket.Of(type, hit[type]) : hit;
    }

    // The stats TemporaryMonsterDamage reads from a source, so a self-buff that carries only speed or
    // on-hit stats does not force a per-hit conversion pass.
    static readonly uint[] TemporaryDamageStats =
    [
        Stat.DamagePlusPct, Stat.PhysicalDamagePlusPct, Stat.FireDamagePlusPct, Stat.ColdDamagePlusPct,
        Stat.LightningDamagePlusPct, Stat.ChaosDamagePlusPct,
        Stat.AttackMinimumAddedFireDamage, Stat.AttackMaximumAddedFireDamage,
        Stat.AttackMinimumAddedLightningDamage, Stat.AttackMaximumAddedLightningDamage,
        Stat.SpellMinimumAddedFireDamage, Stat.SpellMaximumAddedFireDamage,
        Stat.GlobalMinimumAddedFireDamage, Stat.GlobalMaximumAddedFireDamage,
        Stat.PhysicalDamagePctToAddAsFire, Stat.PhysicalDamagePctToAddAsCold,
        Stat.PhysicalDamagePctToAddAsLightning, Stat.PhysicalDamagePctToAddAsChaos,
        Stat.NonChaosDamageToAddAsChaosDamagePct, Stat.ElementalDamagePctToAddAsChaos,
        Stat.BaseConvertPctPhysicalDamageToRandomElement, Stat.PhysicalDamagePctToAddAsRandomElement,
        Stat.SpellDamageAuraSpellDamagePlusPctFinal, Stat.WrathAuraSpellLightningDamagePlusPctFinal,
    ];

    /// <summary>Temporary offensive sources are added together, then converted once. The attack already includes
    /// its permanent percentage modifiers; permanent flat attack added damage and auras (Wrath, Anger) are applied
    /// here once, alongside temporary sources.</summary>
    public static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, DamagePacket hit, Random random, bool attack = false) =>
        MonsterTemporaryHit(monster, hit, random, attack, spell: false);

    static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, DamagePacket hit, Random random, bool attack, bool spell,
        IReadOnlyDictionary<uint, int>? nearbyStats = null, EldritchAltarAura altarAura = default)
    {
        var effects = monster.Mods.Effects;
        var buffs = monster.BuffStats;
        bool buffDamage = false;
        if (buffs is { Count: > 0 })
            for (int i = 0; i < TemporaryDamageStats.Length && !buffDamage; i++)
                buffDamage = buffs.GetValueOrDefault(TemporaryDamageStats[i]) != 0;
        int randomGain = effects[Stat.PhysicalDamagePctToAddAsRandomElement];
        int wrath = spell ? effects[Stat.WrathAuraSpellLightningDamagePlusPctFinal] : 0;
        int permanentMinFire = attack ? effects[Stat.AttackMinimumAddedFireDamage] : 0;
        int permanentMaxFire = attack ? effects[Stat.AttackMaximumAddedFireDamage] : 0;
        int permanentMinLightning = attack ? effects[Stat.AttackMinimumAddedLightningDamage] : 0;
        int permanentMaxLightning = attack ? effects[Stat.AttackMaximumAddedLightningDamage] : 0;
        int permanentMinGlobalFire = effects[Stat.GlobalMinimumAddedFireDamage];
        int permanentMaxGlobalFire = effects[Stat.GlobalMaximumAddedFireDamage];
        bool permanentFlat = permanentMaxFire != 0 || permanentMinFire != 0
            || permanentMaxLightning != 0 || permanentMinLightning != 0
            || permanentMaxGlobalFire != 0 || permanentMinGlobalFire != 0;
        bool hasOther = wrath != 0 || randomGain > 0 || monster.EncounterStats is not null || buffDamage || nearbyStats is not null;
        if (!hasOther)
        {
            if (monster.TemporaryStats.Count == 0)
            {
                if (!altarAura.Any && !permanentFlat) return hit;
                return TemporaryMonsterDamage(hit, null, random, attack, spell, altarAura,
                    permanentMinFire, permanentMaxFire, permanentMinLightning, permanentMaxLightning,
                    permanentMinGlobalFire, permanentMaxGlobalFire);
            }
            if (monster.TemporaryStats.Count == 1)
                foreach (var only in monster.TemporaryStats.Values)
                    return TemporaryMonsterDamage(hit, only, random, attack, spell, altarAura,
                        permanentMinFire, permanentMaxFire, permanentMinLightning, permanentMaxLightning,
                        permanentMinGlobalFire, permanentMaxGlobalFire);
        }
        var extra = new Dictionary<uint, int>();
        if (wrath != 0) extra[Stat.WrathAuraSpellLightningDamagePlusPctFinal] = wrath;
        if (randomGain > 0) extra[Stat.PhysicalDamagePctToAddAsRandomElement] = randomGain;
        void Add(IReadOnlyDictionary<uint, int> source)
        {
            foreach (var (key, value) in source)
                if (value != 0) extra[key] = ActorScale.Saturate((long)extra.GetValueOrDefault(key) + value);
        }
        if (monster.EncounterStats is { } encounter) Add(encounter);
        foreach (var source in monster.TemporaryStats.Values) Add(source);
        if (buffs is not null) Add(buffs);
        if (nearbyStats is not null) Add(nearbyStats);
        return TemporaryMonsterDamage(hit, extra, random, attack, spell, altarAura,
            permanentMinFire, permanentMaxFire, permanentMinLightning, permanentMaxLightning,
            permanentMinGlobalFire, permanentMaxGlobalFire);
    }

    public static DamagePacket TemporaryMonsterDamage(DamagePacket hit, IReadOnlyDictionary<uint, int> extra, Random random,
        bool attack = false) => TemporaryMonsterDamage(hit, extra, random, attack, spell: false);

    static DamagePacket TemporaryMonsterDamage(DamagePacket hit, IReadOnlyDictionary<uint, int>? extra, Random random,
        bool attack, bool spell, EldritchAltarAura altarAura = default,
        int permanentMinFire = 0, int permanentMaxFire = 0,
        int permanentMinLightning = 0, int permanentMaxLightning = 0,
        int permanentMinGlobalFire = 0, int permanentMaxGlobalFire = 0)
    {
        int Get(uint key) => (extra?.GetValueOrDefault(key) ?? 0) + altarAura.Get(key);
        void AddFlatDamage(DamageType type, int minimum, int maximum)
        {
            if (maximum != 0 || minimum != 0) hit = hit.Add(type, new(minimum, Math.Max(minimum, maximum)));
        }
        if (attack)
        {
            AddFlatDamage(DamageType.Fire, Get(Stat.AttackMinimumAddedFireDamage) + permanentMinFire,
                Get(Stat.AttackMaximumAddedFireDamage) + permanentMaxFire);
            AddFlatDamage(DamageType.Lightning, Get(Stat.AttackMinimumAddedLightningDamage) + permanentMinLightning,
                Get(Stat.AttackMaximumAddedLightningDamage) + permanentMaxLightning);
        }
        if (spell) AddFlatDamage(DamageType.Fire, Get(Stat.SpellMinimumAddedFireDamage), Get(Stat.SpellMaximumAddedFireDamage));
        AddFlatDamage(DamageType.Fire, Get(Stat.GlobalMinimumAddedFireDamage) + permanentMinGlobalFire,
            Get(Stat.GlobalMaximumAddedFireDamage) + permanentMaxGlobalFire);
        var conversion = new DamageConversion()
            .AddGain(DamageType.Physical, DamageType.Fire, Get(Stat.PhysicalDamagePctToAddAsFire))
            .AddGain(DamageType.Physical, DamageType.Cold, Get(Stat.PhysicalDamagePctToAddAsCold))
            .AddGain(DamageType.Physical, DamageType.Lightning, Get(Stat.PhysicalDamagePctToAddAsLightning))
            .AddGain(DamageType.Physical, DamageType.Chaos, Get(Stat.PhysicalDamagePctToAddAsChaos) + Get(Stat.NonChaosDamageToAddAsChaosDamagePct));
        int elementalChaos = Get(Stat.ElementalDamagePctToAddAsChaos) + Get(Stat.NonChaosDamageToAddAsChaosDamagePct);
        foreach (var type in new[] { DamageType.Fire, DamageType.Cold, DamageType.Lightning })
            conversion.AddGain(type, DamageType.Chaos, elementalChaos);
        DamageType RandomElement() => random.Next(3) switch
        {
            0 => DamageType.Fire,
            1 => DamageType.Cold,
            _ => DamageType.Lightning,
        };
        int randomConversion = Get(Stat.BaseConvertPctPhysicalDamageToRandomElement);
        if (randomConversion > 0) conversion.Add(DamageType.Physical, RandomElement(), randomConversion);
        int randomGain = Get(Stat.PhysicalDamagePctToAddAsRandomElement);
        if (randomGain > 0 && hit[DamageType.Physical].Max > 0)
            conversion.AddGain(DamageType.Physical, RandomElement(), randomGain);
        var result = DamagePacket.Empty;
        double spellMore = spell ? Math.Max(0, 1 + Get(Stat.SpellDamageAuraSpellDamagePlusPctFinal) / 100d) : 1;
        double lightningSpellMore = spell ? Math.Max(0, 1 + Get(Stat.WrathAuraSpellLightningDamagePlusPctFinal) / 100d) : 1;
        foreach (var path in conversion.Trace(hit))
        {
            int increased = Get(Stat.DamagePlusPct);
            foreach (var type in DamageTypes.ConversionOrder)
                if ((path.History & DamageTypes.HistoryOf(type)) != 0)
                    increased += Get(type switch
                    {
                        DamageType.Physical => Stat.PhysicalDamagePlusPct, DamageType.Fire => Stat.FireDamagePlusPct,
                        DamageType.Cold => Stat.ColdDamagePlusPct, DamageType.Lightning => Stat.LightningDamagePlusPct,
                        _ => Stat.ChaosDamagePlusPct,
                    });
            double more = spellMore;
            if ((path.History & DamageTypeHistory.Lightning) != 0) more *= lightningSpellMore;
            result = result.Add(path.Type, path.Range.Scale(Math.Max(0, 1 + increased / 100d) * more));
        }
        return result.Round();
    }

    public static int MonsterPenetration(MonsterModEffects effects, DamageType type)
    {
        if (type == DamageType.Chaos) return effects[Stat.ReduceEnemyChaosResistancePct];
        if (!DamageTypes.IsElemental(type)) return 0;
        int specific = type switch
        {
            DamageType.Fire => effects[Stat.BaseReduceEnemyFireResistancePct],
            DamageType.Cold => effects[Stat.BaseReduceEnemyColdResistancePct],
            _ => effects[Stat.BaseReduceEnemyLightningResistancePct],
        };
        return ActorScale.Saturate((long)specific + effects[Stat.ReduceEnemyElementalResistancePct]
            + effects[Stat.BasePenetrateElementalResistancesPct]);
    }

    public static bool MonsterAvoidsProjectile(SpawnedMonster monster, Random random) =>
        RandomRolls.Chance(Math.Clamp(monster.Effects[Stat.BaseAvoidProjectilesPctChance]
            + monster.Effects[Stat.AvoidProjectilesPctChance], 0, 100), 100, random);
}
