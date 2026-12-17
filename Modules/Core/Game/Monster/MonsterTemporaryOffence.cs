using GameServer.Core.World;

public static partial class Game
{
    static IReadOnlyDictionary<uint, int>? EldritchAltarAuraStats(Player victim, SpawnedMonster source,
        IReadOnlyDictionary<uint, int> playerStats, double now)
    {
        int fire = playerStats.GetValueOrDefault(Stat.DisplayAltarFireAura);
        int cold = playerStats.GetValueOrDefault(Stat.DisplayAltarColdAura);
        int lightning = playerStats.GetValueOrDefault(Stat.DisplayAltarLightningAura);
        int chaos = playerStats.GetValueOrDefault(Stat.DisplayAltarChaosAura);
        if ((fire | cold | lightning | chaos) == 0 || !source.Hostile || source.TemporaryAllyUntil > now) return null;

        // Each live player carries the same map altar penalties. Overlapping players do not repeat a choice.
        const double radius = 4 * CellsPerMetre;
        var position = source.Walk.Position(now);
        if (!Nearby(victim) && !victim.Frames.Players().Any(Nearby)) return null;
        return new Dictionary<uint, int>
        {
            [Stat.PhysicalDamagePctToAddAsFire] = fire,
            [Stat.PhysicalDamagePctToAddAsCold] = cold,
            [Stat.PhysicalDamagePctToAddAsLightning] = lightning,
            [Stat.PhysicalDamagePctToAddAsChaos] = chaos,
        };

        bool Nearby(Player player) => ReferenceEquals(player.Instance, victim.Instance) && !player.Closed
            && !player.LeavingArea && player.PlayerLife > 0 && Dist(player.Walk.Position(now), position) <= radius;
    }

    public static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, MonsterAttack attack, Random random) =>
        MonsterTemporaryHit(monster, attack, random, null);

    public static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, MonsterAttack attack, Random random, IReadOnlyDictionary<uint, int>? nearbyStats)
    {
        bool isAttack = !attack.Spell && !attack.Secondary;
        var hit = MonsterTemporaryHit(monster, attack.Damage, random, attack: isAttack,
            spell: attack.Spell && !attack.Secondary, nearbyStats: nearbyStats);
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
        Stat.PhysicalDamagePctToAddAsFire, Stat.PhysicalDamagePctToAddAsCold,
        Stat.PhysicalDamagePctToAddAsLightning, Stat.PhysicalDamagePctToAddAsChaos,
        Stat.NonChaosDamageToAddAsChaosDamagePct, Stat.ElementalDamagePctToAddAsChaos,
        Stat.BaseConvertPctPhysicalDamageToRandomElement, Stat.PhysicalDamagePctToAddAsRandomElement,
        Stat.SpellDamageAuraSpellDamagePlusPctFinal, Stat.WrathAuraSpellLightningDamagePlusPctFinal,
    ];

    /// <summary>Temporary offensive sources are added together, then converted once. The attack already includes
    /// its permanent monster modifiers; temporary type increases also apply to newly gained damage.</summary>
    public static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, DamagePacket hit, Random random, bool attack = false) =>
        MonsterTemporaryHit(monster, hit, random, attack, spell: false);

    static DamagePacket MonsterTemporaryHit(SpawnedMonster monster, DamagePacket hit, Random random, bool attack, bool spell, IReadOnlyDictionary<uint, int>? nearbyStats = null)
    {
        var buffs = monster.BuffStats;
        bool buffDamage = false;
        if (buffs is { Count: > 0 })
            for (int i = 0; i < TemporaryDamageStats.Length && !buffDamage; i++)
                buffDamage = buffs.GetValueOrDefault(TemporaryDamageStats[i]) != 0;
        int randomGain = monster.Mods.Effects[Stat.PhysicalDamagePctToAddAsRandomElement];
        int wrath = spell ? monster.Mods.Effects[Stat.WrathAuraSpellLightningDamagePlusPctFinal] : 0;
        if (wrath == 0 && randomGain <= 0 && monster.EncounterStats is null && !buffDamage && nearbyStats is null)
        {
            if (monster.TemporaryStats.Count == 0) return hit;
            if (monster.TemporaryStats.Count == 1)
                foreach (var only in monster.TemporaryStats.Values)
                    return TemporaryMonsterDamage(hit, only, random, attack, spell);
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
        return TemporaryMonsterDamage(hit, extra, random, attack, spell);
    }

    public static DamagePacket TemporaryMonsterDamage(DamagePacket hit, IReadOnlyDictionary<uint, int> extra, Random random,
        bool attack = false) => TemporaryMonsterDamage(hit, extra, random, attack, spell: false);

    static DamagePacket TemporaryMonsterDamage(DamagePacket hit, IReadOnlyDictionary<uint, int> extra, Random random,
        bool attack, bool spell)
    {
        int Get(uint key) => extra.GetValueOrDefault(key);
        void AddFlatDamage(DamageType type, uint minimum, uint maximum)
        {
            int min = Get(minimum), max = Get(maximum);
            if (max != 0 || min != 0) hit = hit.Add(type, new(min, Math.Max(min, max)));
        }
        if (attack)
        {
            AddFlatDamage(DamageType.Fire, Stat.AttackMinimumAddedFireDamage, Stat.AttackMaximumAddedFireDamage);
            AddFlatDamage(DamageType.Lightning, Stat.AttackMinimumAddedLightningDamage, Stat.AttackMaximumAddedLightningDamage);
        }
        if (spell)
            AddFlatDamage(DamageType.Fire, Stat.SpellMinimumAddedFireDamage, Stat.SpellMaximumAddedFireDamage);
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

    public static int MonsterPenetration(MonsterModEffects effects, DamageType type) => type switch
    {
        DamageType.Fire => effects[Stat.ReduceEnemyElementalResistancePct] + effects[Stat.BaseReduceEnemyFireResistancePct],
        DamageType.Cold => effects[Stat.ReduceEnemyElementalResistancePct] + effects[Stat.BaseReduceEnemyColdResistancePct],
        DamageType.Lightning => effects[Stat.ReduceEnemyElementalResistancePct] + effects[Stat.BaseReduceEnemyLightningResistancePct],
        DamageType.Chaos => effects[Stat.ReduceEnemyChaosResistancePct],
        _ => 0,
    };

    public static bool MonsterAvoidsProjectile(SpawnedMonster monster, Random random) =>
        RandomRolls.Chance(Math.Clamp(monster.Effects[Stat.BaseAvoidProjectilesPctChance]
            + monster.Effects[Stat.AvoidProjectilesPctChance], 0, 100), 100, random);
}
