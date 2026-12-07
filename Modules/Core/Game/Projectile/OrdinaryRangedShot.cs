using GameServer.Core.World;


/// <summary>An ordinary bow or wand's offensive inputs frozen at release. The target supplies evasion and impales
/// at contact. Direct hit and reflected impale damage are resolved separately.</summary>
public sealed record OrdinaryRangedShot(DamagePacket Hit, int Accuracy, int CriticalChance, int CriticalMultiplier, int ImpaleChance)
{
    public Penetration.PerType Penetration { get; init; }
    public HitResistances.Mods ResistanceMods { get; init; }
    public ImpaleStats.Settings? ImpaleSettings { get; init; }
    public AttackAccuracyProfile? AccuracyProfile { get; init; }
    public SkillCriticalRoll? CriticalRoll { get; init; }
    public LeechSources Leech { get; init; } = new(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty);
    public static OrdinaryRangedShot Capture(SkillCatalog.Unarmed weapon, IReadOnlyDictionary<uint, int> character,
        IEnumerable<(uint, int)> skillConversion, StatCatalog catalog, int accuracy, int criticalChance,
        int criticalMultiplier, long additionalIncreased = 0)
    {
        var own = skillConversion.ToDictionary(kv => kv.Item1, kv => kv.Item2);
        return Capture(weapon, character, own, catalog, accuracy, criticalChance, criticalMultiplier, null, additionalIncreased);
    }

    internal static OrdinaryRangedShot Capture(SkillCatalog.Unarmed weapon, IReadOnlyDictionary<uint, int> character,
        Dictionary<uint, int> own, StatCatalog catalog, int accuracy, int criticalChance, int criticalMultiplier,
        ImpaleStats.Settings? capturedImpale, long additionalIncreased = 0)
    {
        var Get = WeaponAttributeDamage.Read(WeaponAttributeDamage.Armed(weapon),
            name => name is var key ? character.GetValueOrDefault(key) : 0);
        var conversion = new Dictionary<uint, int>(character);
        foreach (var (key, value) in own) conversion.TryAdd(key, value);
        var damageConversion = SupportedAttackDamage.WithWeaponGains(DamageStats.Conversion(conversion, catalog, attack: true), weapon, Get);
        var hit = GameEvents.WithAttackHit(RageStats.ApplyAttack(PlayerHitDamage.Resolve(SupportedAttackDamage.Raw(weapon, Get, new(accuracy)),
            SupportedAttackDamage.HitModifiers(weapon, Get, accuracy),
            damageConversion, spell: false, projectile: true, wieldingBow: weapon.Bow,
            additionalIncreased: additionalIncreased + SupportedAttackDamage.WeaponIncrease(weapon, Get),
            additional: WeaponTypeDamage.Of(weapon, Get)), Get), Get);
        var impale = capturedImpale ?? Game.WeaponImpaleSettings(character, catalog, attack: true, own, weapon);
        return new(hit, accuracy, criticalChance, Game.CriticalHitMultiplier(criticalMultiplier, character, own), impale.Chance)
        { ImpaleSettings = impale,
            Leech = LeechSources.From(name => (int)Math.Clamp((long)Get(name) + Own(name), int.MinValue, int.MaxValue),
                attack: true, name => weapon.LocalSources?.GetValueOrDefault(name) ?? 0),
            AccuracyProfile = new AttackAccuracyProfile(accuracy,
                Get(Stat.AccuracyRatingPlusPctFinalVsUniqueEnemiesFromMastery),
                Get(Stat.AccuracyRatingPlusPctFinalVsEnemiesInCloseRangeFromMastery),
                Get(Stat.GlobalAlwaysHit) != 0 || Own(Stat.GlobalAlwaysHit) != 0
                    || (weapon.LocalSources?.GetValueOrDefault(Stat.LocalAlwaysHit) ?? 0) != 0)
            {
                CannotBeEvadedVsBlinded = Get(Stat.HitsCannotBeEvadedVsBlindedEnemies) != 0
                    || Own(Stat.HitsCannotBeEvadedVsBlindedEnemies) != 0,
            },
            Penetration = global::Penetration.Of(character, catalog, attack: true, own, weapon.LocalSources),
            ResistanceMods = Game.HitResistMods(character, own, weapon.LocalSources) };

        int Own(uint key) => own.GetValueOrDefault(key);
    }

    public (int Damage, bool Critical) Roll(ImpaleState impale, Random random,
        Func<DamagePacket, bool, int>? mitigate = null, int? criticalMultiplier = null,
        int extraCriticalRolls = 0, Random? criticalRandom = null, bool cannotCrit = false,
        double now = 0, Func<double, int>? reflect = null, int avoidImpale = 0,
        int hitChance = 100, Random? accuracyRandom = null, Action<int>? directHit = null)
    {
        var rolled = Hit.Roll(random);
        int chance = cannotCrit ? 0 : CriticalChance;
        bool critical = !cannotCrit && (CriticalRoll?.GuaranteedAttackCritical == true
            || (CriticalRoll?.Check(chance, criticalRandom ?? random)
                ?? CriticalStrikePolicy.Roll(chance, criticalRandom ?? random, extraCriticalRolls))
                && EvasionEntropy.ConfirmsCritical(hitChance, accuracyRandom ?? random));
        int damage = mitigate?.Invoke(rolled, critical) ?? (int)Math.Round(rolled.MinTotal);
        if (critical) damage = DamageModel.CriticalDamage(damage, criticalMultiplier ?? CriticalMultiplier);
        directHit?.Invoke(damage);
        double physical = rolled[DamageType.Physical].Min * (critical ? Math.Max(0, CriticalMultiplier) / 100.0 : 1);
        var (stored, _) = impale.OnHit(physical, now, ImpaleSettings ?? new(ImpaleChance), random, avoidImpale);
        int reflected = stored > 0 ? reflect?.Invoke(stored) ?? (int)Math.Round(stored) : 0;
        return (ImpaleStats.AddReflected(damage, reflected), critical);
    }
}
