using GameServer.Core.World;

public static partial class Game
{
    const uint SpiderMin = Stat.MinimumAddedChaosDamagePerSpidersWebOnEnemy;
    const uint SpiderMax = Stat.MaximumAddedChaosDamagePerSpidersWebOnEnemy;
    const uint SpiderThree = Stat.HitAndAilmentDamagePlusPctVsEnemiesAffectedByAtLeast3SpidersWebs;
    static bool HasSpiderDamage(Func<uint, int> get) => get(SpiderMin) != 0 || get(SpiderMax) != 0 || get(SpiderThree) != 0;
    public static long SpiderDamageIncrease(Func<uint, int> get, int webs) => webs >= 3 ? get(SpiderThree) : 0;
    public static DamagePacket SpiderRawDamage(DamagePacket raw, Func<uint, int> get, int webs, double effectiveness = 1)
        => webs <= 0 ? raw : raw.Add(DamageType.Chaos,
            new(get(SpiderMin) * (double)webs * effectiveness, get(SpiderMax) * (double)webs * effectiveness));

    public static SpiderDamageSource? CaptureSpiderDamage(Player player, SupportedHitInputs inputs, double effectiveness,
        bool context = false, IReadOnlyDictionary<uint, int>? local = null, bool bow = false)
        => CaptureSpiderDamage(player, inputs, effectiveness, context, local, bow, offHand: false);

    static SpiderDamageSource? CaptureSpiderDamage(Player player, SupportedHitInputs inputs, double effectiveness,
        bool context, IReadOnlyDictionary<uint, int>? local, bool bow, bool offHand, bool required = false,
        long extraIncreased = 0, bool forMarkedTarget = false)
    {
        bool hasTargetStateMods = TargetStateModifiers.HasAnyHitModifier(inputs.Get, local);
        bool hasTargetConditions = required || inputs.Conversion.HasRandomElementGain
            || HasSpiderDamage(inputs.Get) || HasTypedTargetDamage(inputs.Get)
            || !inputs.Secondary && HasStormfireFlatDamage(inputs.Get)
            || inputs.Melee && inputs.Get(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) != 0
            || HasConditionalHitDamage(inputs) || HasLocalTargetDamage(local)
            || hasTargetStateMods;
        if (!hasTargetConditions && !forMarkedTarget) return null;
        int per = inputs.Get(Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinal);
        int cap = inputs.Get(Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinalMaximum);
        double igniteFactor = per > 0 ? Math.Max(0, 1 + Math.Min((long)per * RecentlyIgnitedCount(player,
            ProjectileWorldTime(player)), cap > 0 ? cap : long.MaxValue) / 100d) : 1;
        return new(inputs.Raw, inputs.Conversion,
            hasTargetConditions ? new Dictionary<uint, int>(inputs.FrozenStats) : inputs.FrozenStats,
            hasTargetConditions ? new Dictionary<uint, int>(inputs.Caster) : inputs.Caster,
            inputs.Attack, inputs.Melee, inputs.Area, inputs.Projectile,
            hasTargetConditions ? inputs.Modifiers.ToArray() : inputs.Modifiers,
            hasTargetConditions ? new HashSet<int>(inputs.Types) : inputs.Types, effectiveness, inputs.WieldingWand,
            Context: context, Secondary: inputs.Secondary,
            Local: hasTargetConditions && local is not null ? new Dictionary<uint, int>(local) : local,
            Bow: bow || inputs.WieldingBow, IgniteFactor: igniteFactor, WeaponIncreased: inputs.WeaponIncreased,
            WeaponTypedIncreases: inputs.WeaponTypedIncreases)
        {
            Armed = inputs.Armed, Claw = inputs.Claw, OffHand = offHand, HitIntensityMore = SupportedHitIntensityMore(inputs),
            BurningWeaponMeleeBonus = inputs.BurningWeaponMeleeBonus,
            ReleaseAilmentMore = inputs.ReleaseAilmentMore,
            ProjectileAttackHitIncrease = inputs.Attack && inputs.Projectile
                ? (long)inputs.Get(Stat.ProjectileDamagePlusPct) - inputs.FrozenStats.GetValueOrDefault(Stat.ProjectileDamagePlusPct) : 0,
            ExtraIncreased = extraIncreased,
            HasTargetConditions = hasTargetConditions,
            HasTargetStateModifiers = hasTargetStateMods,
            AddedDamageEffectiveness = inputs.AddedDamageEffectiveness,
            Owner = player,
        };
    }

    public static PlacedSkills.DamageProfile SpiderDamageProfile(SpiderDamageSource source, int webs, bool blinded,
        bool ignited = false, bool bleeding = false, bool lowLife = false)
        => SpiderDamageProfile(source, webs, blinded, ignited, bleeding, lowLife, maimed: false);

    // A volley hitting many monsters with the same target-state tuple has the same resolved
    // base hit and ailment rows on one frozen release. Keep a tiny per-source cache and still
    // apply every per-contact attack hook and ailment roll.
    readonly record struct SpiderCacheKey(TargetContact Contact, TargetStateEffects TargetEffects, int Webs,
        bool Blinded, bool Ignited, bool Bleeding, bool LowLife, bool Maimed, bool Close, int PhysicalAsExtraFire);
    sealed class SpiderProfileCache
    {
        // Most volleys hit at most 1–4 distinct target-state tuples (normal, ignited, low-life, etc.).
        public const int Capacity = 8;
        public readonly SpiderCacheKey[] Keys = new SpiderCacheKey[Capacity];
        public readonly DamagePacket[] Hits = new DamagePacket[Capacity];
        public readonly DamagePacket[] Raws = new DamagePacket[Capacity];
        public readonly List<(uint Stat, int Value)>?[] Rows = new List<(uint Stat, int Value)>[Capacity];
        public readonly PlacedSkills.DamageProfile[] FullProfiles = new PlacedSkills.DamageProfile[Capacity];
        public readonly bool[] HasFullProfile = new bool[Capacity];
        public int Count;
        public int NextSlot;

        public int Find(in SpiderCacheKey key)
        {
            int n = Count;
            for (int i = 0; i < n; i++)
                if (Keys[i] == key) return i;
            return -1;
        }

        public int Store(in SpiderCacheKey key, DamagePacket raw, DamagePacket baseHit, List<(uint Stat, int Value)>? rows,
            PlacedSkills.DamageProfile? fullProfile = null)
        {
            int idx = Find(in key);
            if (idx >= 0)
            {
                if (rows is not null) Rows[idx] = rows;
                if (fullProfile is { } fp) { FullProfiles[idx] = fp; HasFullProfile[idx] = true; }
                return idx;
            }
            if (Count < Capacity) idx = Count++;
            else { idx = NextSlot; NextSlot = (NextSlot + 1) % Capacity; }
            Keys[idx] = key;
            Raws[idx] = raw;
            Hits[idx] = baseHit;
            Rows[idx] = rows;
            if (fullProfile is { } full) { FullProfiles[idx] = full; HasFullProfile[idx] = true; }
            else HasFullProfile[idx] = false;
            return idx;
        }
    }
    static readonly RuleTable<SpiderDamageSource, SpiderProfileCache> SpiderProfiles = new();

    internal static PlacedSkills.DamageProfile SpiderDamageProfile(SpiderDamageSource source, int webs, bool blinded,
        bool ignited, bool bleeding, bool lowLife, bool maimed, bool close = false, TargetContact contact = default,
        bool hitOnly = false, TargetStateEffects? evaluatedEffects = null, Random? random = null,
        DamageType? ailmentSourceType = null, int physicalAsExtraFire = 0)
    {
        Func<uint, int> rawStat = key => source.Stats.GetValueOrDefault(key);
        bool attack = source.Attack && !source.Secondary;
        int Get(uint name) => TypedTargetDamageStat(rawStat, name, ignited, bleeding, lowLife, attack, blinded);
        var target = TargetModifiers(rawStat, lowLife, maimed && attack, close && source.Melee && !source.Secondary,
            claw: attack && source.Claw, contact: contact);
        long increased = SpiderDamageIncrease(Get, webs) + (blinded ? Get(PlayerHitDamage.VsBlindedDamageStat) : 0) + source.ExtraIncreased;
        var targetEffects = evaluatedEffects ?? (default(TargetStateEffects) with
        {
            AddedHitLightning = ignited && !source.Secondary ? StormfireFlatDamage(Get) : default,
        });
        var conversion = targetEffects.ApplyConversionGain(source.Conversion.WithAdditionalGain(DamageType.Cold, DamageType.Fire, contact.ColdAsFire));
        conversion = conversion.WithAdditionalGain(DamageType.Physical, DamageType.Fire, physicalAsExtraFire);
        bool reuse = !conversion.HasRandomElementGain && ailmentSourceType is null && !Quantities.HasOverrides;
        SpiderProfileCache? cache = null;
        SpiderCacheKey cacheKey = default;
        int cacheIndex = -1;
        if (reuse)
        {
            cacheKey = new(contact, targetEffects, webs, blinded, ignited, bleeding, lowLife, maimed, close, physicalAsExtraFire);
            if (SpiderProfiles.TryGetValue(source, out cache))
            {
                cacheIndex = cache.Find(in cacheKey);
                if (cacheIndex >= 0 && !hitOnly && cache.HasFullProfile[cacheIndex] && !GameEvents.AttackHit.Any)
                    return cache.FullProfiles[cacheIndex];
            }
        }
        DamagePacket raw;
        DamagePacket baseHit;
        if (cacheIndex >= 0)
        {
            raw = cache!.Raws[cacheIndex];
            baseHit = cache.Hits[cacheIndex];
        }
        else
        {
            raw = SpiderRawDamage(source.Raw, Get, webs, source.Effectiveness);
            if (!source.Secondary)
            {
                raw = targetEffects.AddBaseTo(raw, source.AddedDamageEffectiveness);
                if (contact.AilmentTargetFlatDamage is { } flat)
                    raw = raw.Add(flat.Scale(source.Effectiveness));
            }
            if (!contact.AddedFire.IsZero)
                raw = raw.Add(DamageType.Fire, contact.AddedFire.Scale(source.AddedDamageEffectiveness));
            var hitRaw = !source.Secondary
                ? targetEffects.AddHitOnlyTo(raw, source.AddedDamageEffectiveness)
                : raw;
            hitRaw = contact.AddedPhysical.IsZero ? hitRaw
                : hitRaw.Add(DamageType.Physical, contact.AddedPhysical.Scale(source.AddedDamageEffectiveness));
            int HitStat(uint name)
            {
                int value = TargetHitStat(name, Get(name), contact);
                return name == Stat.ProjectileDamagePlusPct ? ActorScale.Saturate(value + source.ProjectileAttackHitIncrease) : value;
            }
            if (conversion.HasRandomElementGain) conversion = conversion.ResolveRandomElement(random ?? Random.Shared);
            var hitGet = WeaponAttributeDamage.Read(source.Armed ?? (attack && WeaponAttributeDamage.Armed(
                Get(source.OffHand ? Stat.OffHandWeaponType : Stat.MainHandWeaponType))), HitStat);
            baseHit = PlayerHitDamage.Resolve(hitRaw, hitGet, conversion, spell: !source.Attack && !source.Secondary,
                melee: source.Melee, area: source.Area, projectile: source.Projectile, supportModifiers: source.Modifiers,
                skillTypes: source.Types, secondary: source.Secondary, wieldingWand: source.WieldingWand,
                retaliation: source.Attack && source.Types.Contains(120),
                additionalIncreased: increased + target.HitIncrease + targetEffects.HitIncreased + source.WeaponIncreased,
                wieldingBow: source.Attack && source.Bow, additional: targetEffects.CombineIncreases(source.WeaponTypedIncreases),
                trackPhysicalOrigin: source.Melee && !source.Secondary
                    && Get(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) != 0);
            if (reuse && hitOnly)
            {
                cache ??= SpiderProfiles.GetOrCreateValue(source);
                cacheIndex = cache.Store(in cacheKey, raw, baseHit, null);
            }
        }
        var hit = baseHit;
        if (source.Attack)
        {
            hit = RageStats.ApplyAttack(hit, Get);
            if (source.Volatile) hit = Volatility.Apply(hit, Get);
            hit = GameEvents.WithAttackHit(hit, Get);
        }
        if (!contact.AddedPhysical.IsZero && source.Melee && !source.Secondary)
            hit = WithVaalWarchiefBuff(hit, Get);
        if (source.HitIntensityMore != 1) hit = hit.Scale(source.HitIntensityMore);
        if (!contact.AddedPhysical.IsZero || !contact.AddedFire.IsZero) hit = ApplyRoilingTempest(hit, Get);
        if (source.BurningWeaponMeleeBonus != 0)
            hit = hit.Scale(DamageFactor(source.BurningWeaponMeleeBonus));
        if (source.Context)
            hit = new SkillDamageContext(source.Secondary ? SkillHitKind.Secondary
                : source.Attack ? SkillHitKind.Attack : SkillHitKind.Spell, source.Caster).Hit(hit);
        double hitMore = target.HitMore * targetEffects.GeneralMoreFactor;
        if (hitMore != 1) hit = hit.Scale(hitMore);
        hit = contact.ApplyTypedMore(hit);
        if (hitOnly) return new(hit, default, default, default);
        string hand = source.Secondary ? "secondary" : !source.Attack ? "spell" : source.OffHand ? "off_hand" : "main_hand";
        var context = new AilmentPanelStats.Context(hand, Spell: !source.Attack && !source.Secondary, source.Melee)
        {
            WeaponStats = source.Local,
            TargetBleeding = bleeding,
            CapturePoisonAgainstVines = true,
            AilmentSourceType = ailmentSourceType,
            PoisonOnlyIncrease = contact.PoisonOnlyIncrease,
            TargetIncreases = targetEffects.AilmentIncreases,
            BleedIncreased = targetEffects.BleedIncreased,
            BleedMorePct = targetEffects.BleedMorePct,
            BleedDotMultiplierPlus = targetEffects.BleedDotMultiplierPlus,
            IgniteIncreased = targetEffects.IgniteIncreased,
        };
        long ailmentIncreased = increased + target.AilmentIncrease + targetEffects.AilmentIncreased;
        // An attack hook can install a formula override between the hit and its ailments.
        bool keepRows = reuse && !Quantities.HasOverrides;
        var cachedRows = keepRows && cacheIndex >= 0 ? cache!.Rows[cacheIndex] : null;
        var rows = cachedRows ?? AilmentPanelStats.Compute(context, raw, conversion, Get, ailmentIncreased);
        if (keepRows && cachedRows is null)
        {
            cache ??= SpiderProfiles.GetOrCreateValue(source);
            cache.Store(in cacheKey, raw, baseHit, rows);
        }
        var owner = source.Owner ?? Program.ActingPlayer.Value;
        var ignite = WithIgniteSpread(IgniteWithTargetCondition(rows, context, raw, conversion, Get, Get,
            ailmentIncreased, player: owner), source.Stats, null, context.Spell, hand).ScaleDamage(source.IgniteFactor);
        var poison = PoisonSettingsFrom(rows, hand, Get, source.Local, projectileAttack: source.Attack && source.Projectile, player: owner);
        poison = poison.ScaleDamage(source.PoisonFactor);
        var bleed = source.Attack ? BleedSettings(rows, hand, Get, source.Local, source.Melee, source.Bow,
            projectileAttack: source.Projectile, player: owner) : MonsterIgnites.Settings.None;
        double ailmentMore = target.AilmentMore * source.ReleaseAilmentMore * targetEffects.GeneralMoreFactor;
        if (ailmentMore != 1)
        {
            ignite = RepeatAilment(ignite, ailmentMore);
            bleed = RepeatAilment(bleed, ailmentMore);
        }
        double poisonMore = ailmentMore * contact.ChaosFactor;
        if (poisonMore != 1) poison = RepeatAilment(poison, poisonMore);
        var resultProfile = new PlacedSkills.DamageProfile(hit, ignite, bleed, poison);
        if (keepRows && !GameEvents.AttackHit.Any)
        {
            cache ??= SpiderProfiles.GetOrCreateValue(source);
            cache.Store(in cacheKey, raw, baseHit, rows, resultProfile);
        }
        return resultProfile;
    }

    static IReadOnlyDictionary<uint, int> SpiderAttackStats(IReadOnlyDictionary<uint, int> player, int webs)
    {
        int Get(uint n) => GolemStat(player, n);
        if (webs <= 0 || !HasSpiderDamage(Get)) return player;
        var result = new Dictionary<uint, int>(player);
        foreach (var (name, value) in new[] { (Stat.AttackMinimumAddedChaosDamage, Get(SpiderMin)),
                     (Stat.AttackMaximumAddedChaosDamage, Get(SpiderMax)) })
            if (name is var key) result[key] = ActorScale.Saturate((long)result.GetValueOrDefault(key) + (long)value * webs);
        return result;
    }
}
