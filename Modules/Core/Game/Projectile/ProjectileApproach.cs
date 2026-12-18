using System.Collections.Concurrent;
using GameServer.Core;

public static partial class Game
{
    enum ApproachRange { None, Strike, Weapon, EitherWeapon, Fixed, SpectralThrow, ShieldThrow, Rain }
    readonly record struct ProjectileRangeRule(ApproachRange Kind, int Range = 0, int Precision = 3);

    static readonly ConcurrentDictionary<ushort, ProjectileRangeRule> ProjectileRangeRules = new();

    // 3.29.3d Actor::MoveTo calls the root action's +0x168. These actions forward it to +0x160.
    // Cache the named class's rule under its ActionTypes hash. A strike still has to reach its victim
    // before the projectiles it produces on contact can fly.
    static ProjectileRangeRule ProjectileRule(SkillCatalog skills, int effect)
    {
        if (!skills.IsAttack(effect) || skills.ActionHash(effect) is not ushort action
            || !skills.IsProjectile(effect) && !skills.HasType(effect, "Rain") && action != 0x5eea)
            return default;
        if (action == 0xcf7b) // Trarthus is a trap. The Vaal skill has its own executor requirements.
            return GatewayProjectileSkillProfiles.IsSelfThrownSpectralWeapon(skills.EffectId(effect))
                ? new(ApproachRange.SpectralThrow) : default;
        return ProjectileRangeRules.GetOrAdd(action, static (_, row) => SkillCatalog.ActionTypeId(row) switch
        {
            "VolcanicSlam" => new(ApproachRange.Fixed, 80, 1), // 0x14135d510, 0x1400ed220
            "ThrownShieldProjectile" => new(ApproachRange.ShieldThrow, 70, 4), // 0x1413072d0
            // The default and alternate projectile rows of these classes all have CollisionRadius 2.
            "VaalThrownWeapon" => new(ApproachRange.Fixed, 33, 4), // Spectral Helix, 0x141a89400
            "ImpactingSteel" => new(ApproachRange.Fixed, 45, 4), // Splitting Steel, 0x14130cf00
            "ShatteringSteel" => new(ApproachRange.Fixed, 50, 4), // 0x1409bdc90
            "LancingSteelNew_" => new(ApproachRange.Fixed, 128, 4), // 0x140e05420
            "CobraLash" => new(ApproachRange.Fixed, 100, 4), // 0x1412ff510
            "SnappingAdder" => new(ApproachRange.Fixed, 120, 4), // Venom Gyre, 0x140168470
            "ThrowFlask" or "ThrowFlaskPoison" => new(ApproachRange.Fixed, 90, 4), // 0x141249a80
            "IceStrike" or "LightningStrike" or "VaalNewLightningStrike" or "MoltenStrike" or "ElementalStrike"
                => new(ApproachRange.Strike),
            "ElementalHit" or "Frenzy" or "Puncture" or "Melee" => new(ApproachRange.EitherWeapon),
            "ExpandingRainOfArrows" or "BlastRain" or "PrismaticRain" or "RainOfSpores" or "NapalmArrows" or "KineticRain"
                => new(ApproachRange.Rain, Precision: 1),
            "Windstorm" => new(ApproachRange.Weapon, Precision: 1), // Thunderstorm uses the plain ground tolerance.
            "KineticFusillade" or "ShrapnelShot" or "SplitArrow" or "VirulentArrow" or "VaalCausticArrow"
                => new(ApproachRange.Weapon, Precision: 4),
            "Barrage" or "BurningArrow" or "CausticArrow" or "ClusterBurst" or "ExplosiveArrow" or "IceShot"
                or "KineticShell" or "LightningArrow" or "OilArrow" or "PowerShot" or "TetheringArrow" or "TornadoShot"
                or "ZigZagProjectile" or "VaalIceShot" or "VaalLightningArrow" => new(ApproachRange.Weapon),
            _ => default
        }, effect);
    }

    internal static bool HasProjectileApproach(SkillCatalog skills, int effect) =>
        ProjectileRule(skills, effect).Kind != ApproachRange.None;

    // +0x180 uses the monster's object size for a targeted attack. For a point, +0x188 is false
    // except on the rain actions: 0x1419ffd70 tests walk layer zero at that point for clearance >= 1.
    internal static int ProjectileGroundTolerance(Player player, int effect, (int X, int Y) aim) =>
        ProjectileRule(SkillsFor(player), effect).Kind == ApproachRange.Rain && player.Layout.WalkableFor(aim.X, aim.Y, 0)
            ? 1 : -1;

    static readonly ConcurrentDictionary<(int Effect, int Variation, int Slot, bool BowBarrage), int> ApproachArtPrecisions = new();

    internal static int OrdinaryRangedApproachRange(Player player, SkillCatalog.Unarmed weapon) =>
        RangedApproachRange(CharacterPlayerStats(player), weapon);

    static int RangedApproachRange(IReadOnlyDictionary<uint, int> stats, SkillCatalog.Unarmed weapon) =>
        ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.MainHandMaximumAttackDistance, weapon.Range)
            + stats.GetValueOrDefault(Stat.AttackMaximumActionDistancePlus));

    internal static (int Range, int Precision)? ProjectileApproach(Player player, ushort skill, int effect,
        SkillCatalog.Unarmed weapon, ushort sequence = 0)
    {
        var skills = SkillsFor(player);
        var rule = ProjectileRule(skills, effect);
        if (rule.Kind is ApproachRange.None or ApproachRange.Strike || rule.Kind == ApproachRange.EitherWeapon && weapon.Melee)
            return null;
        if (rule.Kind == ApproachRange.SpectralThrow) return SpectralThrowApproach(player, skill, effect, sequence);
        if (rule.Kind == ApproachRange.Fixed) return (rule.Range, rule.Precision);
        if (rule.Kind == ApproachRange.ShieldThrow)
        {
            // 0x141ab5b40: DawnShieldThrow (variation 1) has CollisionRadius 3; every other shield has 2.
            int art = ProjectileApproachArt(player, skills, skill, effect, SupportedStats(player, skill));
            return (rule.Range, art == 1 ? 5 : 4);
        }

        // 0x141b72380 reads the main hand even on a dual-wielded wand skill. The rain provider
        // (0x141b58670) also returns it whenever the character has a hand that can perform the action.
        var stats = SupportedStats(player, skill);
        int range = RangedApproachRange(stats, weapon);
        ushort? action = skills.ActionHash(effect);
        if (action is not (0x2131 or 0x8277 or 0x35a4 or 0xc83e or 0xb188))
            return (range, rule.Precision);

        // Barrage, Caustic Arrow, Split Arrow, Ensnaring Arrow and the ordinary attack have variants
        // with different collision widths. Split Arrow's wand fallback is always WandProjectile.
        if (!weapon.Bow && action is 0xb188 or 0x35a4) return (range, 3);
        int variation = ProjectileApproachArt(player, skills, skill, effect, stats);
        int slot = action == 0x35a4 && stats.GetValueOrDefault(Stat.ProjectilesForkAfterTravelingXUnitsDistance) != 0 ? 1 : 0;
        if (variation == 0 && slot == 0) return (range, rule.Precision);
        var key = (Effect: effect, Variation: variation, Slot: slot,
            BowBarrage: weapon.Bow && IsBarrageGem(skills.EffectId(effect)));
        var context = (Skills: skills, Action: action, BasePrecision: rule.Precision);
        // A contributed stat can be any integer; cache only indices in the named catalog range.
        int precision = variation >= 0 && variation < skills.ArtVariantCount(effect)
            ? ApproachArtPrecisions.GetOrAdd(key, ResolvePrecision, context)
            : ResolvePrecision(key, context);
        return (range, precision);

        static int ResolvePrecision((int Effect, int Variation, int Slot, bool BowBarrage) key,
            (SkillCatalog Skills, ushort? Action, int BasePrecision) context)
        {
            int? radius;
            if (key.BowBarrage)
            {
                var arrow = Art.BowBarrageProjectile(key.Variation);
                radius = arrow is null ? null : ClientTables.TableOrNull("Projectiles")?.First("Id", arrow)?.IntOrNull("CollisionRadius");
            }
            else if (context.Action == 0xc83e) // 0x141ab3d90 selects an Ensnaring Arrow row directly.
            {
                string metadata = ActionClasses.Of("TetheringArrow")!.Projectile!(_ => key.Variation);
                radius = ClientTables.TableOrNull("Projectiles")?.First("Id", metadata)?.IntOrNull("CollisionRadius");
            }
            else
            {
                var art = context.Skills.SkillArtProjectile(key.Effect, key.Slot, key.Variation);
                if (art is null && key.Slot != 0)
                    art = context.Skills.SkillArtProjectile(key.Effect, 0, key.Variation);
                radius = art?.CollisionRadius;
            }
            // +0x170 (0x141ba6fd0) adds 2. The reach test clamps the result to 1..5 at 0x141e819df.
            return radius is int cells ? Math.Clamp(cells, -1, 3) + 2 : context.BasePrecision;
        }
    }

    static int ProjectileApproachArt(Player player, SkillCatalog skills, ushort skill, int effect,
        IReadOnlyDictionary<uint, int> stats) =>
        SentSkillStat(player, skill, Stat.SkillArtVariation, effect)
        ?? SkillArtBase.Variation(skills, effect, WornSkillArt(player, SupportedSkill(player, skill).SourceGem?.TypeHash ?? 0),
            stats.GetValueOrDefault(Stat.SkillArtVariation));
}
