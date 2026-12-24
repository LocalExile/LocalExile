using GameServer.Core;

/// <summary>
/// What the client's action classes (ActiveSkills.ActionType → ActionTypes Id) do on their own that the tables do not
/// say, for any skill of the class, monster's or player's: the radius the class adds to the skill's base area, the
/// projectile it creates, the ground it leaves and the debuffs it puts on what it hits. A skill's own stats size and time
/// each of them; this table only says which the class has. A class that is not here adds nothing.
/// <para>Client evidence (3.29.3c, the class's factory from <c>FUN_141947300("Name", factory)</c>, its vtable's own
/// functions): each radius is the constant its area scaler call adds, <c>FUN_14193efd0</c>/<c>FUN_14193f1f0</c>
/// computing pct × (active_skill_base_area_of_effect_radius + base_radius_+ + constant) / 100:
/// ColdSnap FUN_14130bc40 +15, CorpseErruption FUN_141adbae0 +15, StormCall FUN_1414d2b80 +20, LightningWarp
/// FUN_14138f120 +16, RainOfArrows FUN_141439820/FUN_141bd7150 +24, BlastRain FUN_141b5faf0 24, TrapGroundFire
/// FUN_141ce4510 +16, Wither FUN_141412ee0 18, VaalColdSnap FUN_141cc33b0 60, TeleportExplodeKill +20 (from the
/// Delirium Vengeful Stalker recording's action-class inspection; no 3.29.3c factory address recorded yet), PackTeleport
/// +30 (from the Delirium Spatial Distortion recording's action-class inspection; no 3.29.3c factory address recorded
/// yet); CausticArrow FUN_1412e1450 reads
/// caustic_arrow_explode_on_hit_base_area_of_effect_radius instead. The projectile resolvers: TetheringArrow
/// FUN_141ab3dc0 (skill_art_variation), TotemSnipe FUN_141a85c90 (totem_art_variation 12), Flamethrower FUN_141b85f40
/// (skill_art_variation, the first stage). The farthest a spell class acts (its vtable +0x160, which the player's click
/// and a monster's cast both stop at): the spell base FUN_1419e9eb0 is the class's +0x4b8 constant (120 for nearly every
/// class: FUN_140168470; Skeletal Chains' 80) × (100 + spell_maximum_action_distance_+%) / 100; the projectile spells'
/// FUN_141ba6f90 128 × the same; Bone Lance's FUN_141249a80 a flat 90; Ethereal Knives' FUN_1419f57f0
/// 45 × (100 + projectile_speed_+%) / 100.</para>
/// <para>The grounds and debuffs are the BuffDefinitions rows whose GrantedStats are the skill's own stats
/// (<see cref="BuffStats"/>): Fire Trap's base_fire_damage_to_deal_per_minute is ground_fire_burn's
/// base_fire_damage_taken_per_minute, Bear Trap's no_movement_speed is beartrap_debuff's, Wither's
/// base_movement_velocity_+% and chaos_damage_taken_+% are hinder's and withered's, Ensnaring Arrow's
/// tethered_movement_speed_+%_final_per_rope is tethered_debuff's.</para>
/// </summary>
public static class ActionClasses
{
    /// <summary>Where a class's ground lies: where its area landed, where its projectile ended, or under the trap that
    /// went off (whose action draws it: the server sends no ground object of its own).</summary>
    public enum GroundAt { Landing, ProjectileEnd, Trap }

    /// <summary>A ground a class leaves: its GroundEffectTypes Id, the stat naming its GroundEffects variation, where it
    /// lies, and the stat its time comes from.</summary>
    public sealed record GroundSpec(string Type, uint? VariationStat, GroundAt At, uint DurationStat = Stat.BaseSkillEffectDuration);

    /// <summary>A debuff a class puts on what it hits: its BuffDefinitions Id and the stat its time comes from.</summary>
    public sealed record DebuffSpec(string Buff, uint DurationStat);

    /// <summary>One action class: see <see cref="ActionClasses"/>.</summary>
    public sealed record ActionClass(string Id)
    {
        /// <summary>Added to active_skill_base_area_of_effect_radius before the area modifiers scale it.</summary>
        public int? BaseRadius { get; init; }
        /// <summary>A stat the class reads as its base radius in place of active_skill_base_area_of_effect_radius.</summary>
        public uint? RadiusStat { get; init; }
        /// <summary>The projectile the class creates, from the skill's stats (by name); null when it names its own row
        /// through the art tables.</summary>
        public Func<Func<uint, int>, string>? Projectile { get; init; }
        /// <summary>The farthest the class acts (cells), from the skill's stats; null keeps the spell base's.</summary>
        public Func<Func<uint, int>, int>? ActionDistance { get; init; }
        /// <summary>The farthest an attack class acts (cells, its vtable +0x160; the walk-up stops one inside it); null
        /// keeps the weapon's (the attack base FUN_141b58670 and the strikes' FUN_141c9d280:
        /// main_hand_maximum_attack_distance + attack_maximum_action_distance_+).</summary>
        public Func<AttackReach, int>? AttackDistance { get; init; }
        public GroundSpec? Ground { get; init; }
        public IReadOnlyList<DebuffSpec> Debuffs { get; init; } = [];
        /// <summary>A class that acts on its user: the BuffDefinitions Id it puts on it, by the skill. Such a skill is a
        /// buff on its user (MonsterSkills.ShapeOf), whatever else its types say.</summary>
        public Func<SkillCatalog, int, string>? SelfBuff { get; init; }
    }

    static readonly string[] DeceleratingProjectiles =
    [
        "DeceleratingProjectilesKitava", "ZanaRoseSpectralThrow", "ToraDeceleratingArrow",
        "BetrayalBlackguardDeceleratingProjectile", "BetrayalRinDeceleratingProjectile", "LegionTemplarDeceleratingShield",
        "LegionTemplarDeceleratingShieldEpic", "LegionKaruiHyrriSplitting", "LegionKaruiHyrriSplittingSmall",
        "LegionKaruiHyrriSplittingSmall2", "LegionKaruiHyrriSplittingSmall3", "LegionMarakethSergeantDecelerating",
        "AtlasExilesBlackguardDeceleratingProjectile", "AfflictionMinionDeceleratingProjectile",
        "MavenBrainDeceleratingProjectile", "MavenBrainDeceleratingProjectile2", "MavenBrainDeceleratingProjectile3",
        "UltimatumGuardDeceleratingProjectile", "UltimatumGuardDeceleratingProjectileRuin",
        "AzmeriCasterDemonDeceleratingProjectile", "MercDeceleratingArrow",
    ];

    // The classes on the projectile spell base (their +0x160 is FUN_141ba6f90).
    static readonly string[] ProjectileSpellClasses =
        ["BallLightning", "Fireball", "FrostBolt", "IceSpear", "LightningProjectileTrap", "Spark", "ArcticBreath",
            "ColdProjectileMine", "ElementalProjectiles", "FlameTotemChannelled", "FreezingPulse", "FrozenSphere",
            "GraftSkillTulIceMortar", "GraftTulTornadoProjectile", "MortarBarrageMine", "ShadowBlades", "Soulrend",
            "StaticTether"];

    /// <summary>What an attack class's distance reads: the skill's stats (with the user's area stats), whether it is
    /// used on an object (the action's +0x128) or at a point, its area radius in cells, whether the off hand swings, and
    /// the client's radius percentage (0x1591 through FUN_14193efd0) with an extra increased area.</summary>
    public readonly record struct AttackReach(Func<uint, int> Get, bool Targeted, int Radius, bool OffHand,
        Func<int, int> RadiusPercent)
    {
        /// <summary>100 + the radius percentage, never below 0 (FUN_14193efd0 with no extra area).</summary>
        public int Percent => Math.Max(0, 100 + RadiusPercent(0));
        /// <summary>(active_skill_base_radius_+ + <paramref name="constant"/>) scaled by <see cref="Percent"/>.</summary>
        public int Scaled(int constant) => (Get(Stat.ActiveSkillBaseRadiusPlus) + constant) * Percent / 100;
    }

    // The user's Positioned +0x1e3 (object_size - 1), which the area classes take off their reach: the player's 1.
    const int UserSize = 1;

    // A sweep at a point acts anywhere within 120 cells: only one used on an object takes its area.
    const int PointDistance = 120;

    // The attack classes' distances (+0x160, 3.29.3c), each the class's own function: Ground Slam FUN_141ccc820,
    // Cleave FUN_1419fcaa0, Infernal Sweep FUN_141ceb200, Holy Sweep FUN_141b19470, Bladestorm FUN_141b5ec40,
    // Rage Vortex FUN_141bd6d00, Holy Sweep of Hammerfalls and Vaal Cyclone FUN_140168470, Sunder FUN_141a75350,
    // Tectonic Slam FUN_141385dd0, Shield Crush FUN_141c1ef80, Lacerate FUN_141c2b0c0, Reave FUN_141bd95d0, the shield
    // counterattacks FUN_141bdb120, Holy Hammers FUN_141c58b90, Doryani's Touch FUN_141c95130, Ice Crash FUN_141cea770,
    // Lancing Steel FUN_140e05420.
    static readonly ActionClass[] AttackClasses =
    [
        new("DistanceScaledGroundSlam") { AttackDistance = r => r.Scaled(37) - 2 - UserSize },
        // Its radius is Cleave's own (20, the nearby enemies' and rage's bonus), stretched by the spell distance stat. The
        // client's bonus terms are not all read: the server's CleaveRadius stands in for them.
        new("Cleave")
        {
            AttackDistance = r => (int)((r.Radius - 6 - UserSize)
                * (Math.Max(0, 100 + r.Get(Stat.SpellMaximumActionDistancePlusPct)) / 100f)),
        },
        new("InfernalSweep") { AttackDistance = r => r.Targeted ? r.Scaled(20) - 6 : PointDistance },
        new("Sweep")
        {
            AttackDistance = r => r.Targeted
                ? ((r.Get(Stat.ActiveSkillBaseAreaOfEffectRadius) is not 0 and var b ? b : 24)
                    + r.Get(Stat.ActiveSkillBaseRadiusPlus)) * r.Percent / 100 - 6
                : PointDistance,
        },
        new("Bladestorm") { AttackDistance = r => r.Targeted ? r.Scaled(24) - 6 : PointDistance },
        new("RageSlash") { AttackDistance = r => r.Targeted ? r.Scaled(18) - 6 : PointDistance },
        new("SweepAltX") { AttackDistance = _ => PointDistance },
        new("VaalCyclone") { AttackDistance = _ => PointDistance },
        // The first wave's reach: 10 cells a step, sunder_wave_area_of_effect_+% added to the area (the client reads it
        // through the conditional-radius branch of FUN_14193efd0; added to the increase here). A repeat's is 27.
        new("NewSunder")
        {
            AttackDistance = r => (int)(Math.Max(0, 100 + r.RadiusPercent(r.Get(Stat.SunderWaveAreaOfEffectPlusPct))) / 100f
                * (10 * Math.Max(1, r.Get(Stat.SunderWaveMinSteps)))),
        },
        new("EnduranceChargeSlam") { AttackDistance = r => r.Get(Stat.SkillArtVariation) == 1 ? 46 : 26 },
        new("ShieldWaves") { AttackDistance = r => r.Scaled(29) - 10 - UserSize },
        new("DoubleSlash") { AttackDistance = r => r.Scaled(38) - 2 - UserSize },
        new("Reave") { AttackDistance = r => (int)((r.Scaled(22) - UserSize - 2) / 1.414f) },
        new("RetaliationShieldEvisceration") { AttackDistance = r => r.Radius - 10 - UserSize },
        new("RetaliationIceWave") { AttackDistance = r => r.Radius - 10 - UserSize },
        new("RetaliationLightningWave") { AttackDistance = r => r.Radius - 10 - UserSize },
        new("HolyHammers") { AttackDistance = r => r.Radius - 2 - UserSize },
        new("LightningSlam") { AttackDistance = r => 24 * r.Percent / 100 - 2 - UserSize },
        // Ice Crash of Cadence (behaviour 1) reaches with its second ring from the main hand; else the first ring.
        new("IceCrash_")
        {
            AttackDistance = r => r.Get(Stat.SkillBehaviourVariation) == 1 && !r.OffHand
                ? SkillArea.Radius(r.Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius) is > 0 and var b ? b : 21,
                    r.Get, spell: false)
                : r.Radius,
        },
        new("LancingSteel") { AttackDistance = _ => 128 },
    ];

    // Player spell classes with their own distance (+0x160, 3.29.3c, read 2026-12-08): Flame Dash FUN_141d39d10, Flame
    // Wall FUN_1401ee6f0, Bladefall FUN_141756fd0, the brands FUN_14130dfb0, Crackling Lance, Blazing Salvo and Forbidden
    // Rite FUN_141249a80 (Unearth's BoneLance is above), Glacial Cascade FUN_141b9ba40, Riptide FUN_140168470. Unlike the
    // spell base, none of these reads spell_maximum_action_distance_+%.
    static readonly ActionClass[] SpellClasses =
    [
        new("FlameDash")
        {
            ActionDistance = get => 60 + (get(Stat.SkillTravelDistancePlusPct) + get(Stat.SkillMaximumTravelDistancePlusPct)) * 60 / 100,
        },
        new("Firewall") { ActionDistance = _ => 40 },
        new("RainOfBlades") { ActionDistance = _ => 65 },
        new("CataclysmSigil") { ActionDistance = _ => 55 },
        new("MagmaSigil") { ActionDistance = _ => 55 },
        new("TriggerSigil") { ActionDistance = _ => 55 },
        new("ConduitSigil") { ActionDistance = _ => 55 },
        new("ImmolationSigil") { ActionDistance = _ => 55 },
        new("Disintegrate") { ActionDistance = _ => 90 },
        new("Ember") { ActionDistance = _ => 90 },
        new("Soulfeast") { ActionDistance = _ => 90 },
        new("GlacialCascadeNew") { ActionDistance = get => get(Stat.UpheavalNumberOfSpikes) * 14 },
        new("Riptide") { ActionDistance = _ => 120 },
    ];

    static readonly Dictionary<string, ActionClass> Table = new ActionClass[]
    {
        new("ColdSnap") { BaseRadius = 15 },
        new("Siphon") { ActionDistance = get => SpellDistance(128, get),
            Debuffs = [new("siphon_damage", Stat.BaseSkillEffectDuration)] },
        new("Contagion") { BaseRadius = 20, Debuffs = [new("contagion", Stat.BaseSkillEffectDuration)] },
        new("SeawitchScreech") { Debuffs = [new("sea_witch_screech_debuff", Stat.BaseSkillEffectDuration)] },
        new("GroundEffectSlam") { Ground = new("Maelstorm", Stat.GroundMaelstromArtVariation, GroundAt.Landing) },
        new("Flamebreath") { Ground = new("Fire", Stat.GroundFireArtVariation, GroundAt.ProjectileEnd) },
        new("MinerThrowFire") { Ground = new("Fire", Stat.GroundFireArtVariation, GroundAt.ProjectileEnd) },
        // Molten Shell: the Guard skill's shield is molten_shell_shield; the older threshold form (a Rogue Exile's
        // molten_shell_monster, fire_shield_damage_threshold) is fire_shield. Both grant the skill's armour stats.
        new("FireShield") { SelfBuff = (skills, effect) => skills.HasType(effect, "Guard") ? "molten_shell_shield" : "fire_shield" },
        // A monster enrages itself. The client's table marks the skills as spells only, not as buffs.
        new("Enrage") { SelfBuff = (_, _) => "enrage_buff" },
        new("FireEnrage") { SelfBuff = (_, _) => "fire_enrage" },
        new("RalakeshBlessing") { SelfBuff = (_, _) => "ralakesh_buff" },
        new("CorpseErruption") { BaseRadius = 15 },
        new("StormCall") { BaseRadius = 20 },
        new("LightningWarp") { BaseRadius = 16 },
        new("TeleportExplodeKill") { BaseRadius = 20 },
        new("PackTeleport") { BaseRadius = 30 },
        new("RainOfArrows") { BaseRadius = 24 },
        new("BlastRain") { BaseRadius = 24 },
        // Ralakesh's archers (3.29.3c, 0x1419ffd10): (active_skill_base_radius_+ + 24) scaled by the radius percentage.
        new("OakRainOfArrows") { BaseRadius = 24 },
        new("AliraRainOfArrows") { BaseRadius = 24 },
        new("VaalColdSnap") { BaseRadius = 60 },
        new("RigwaldWolfBarrage") { Projectile = _ => "Metadata/Projectiles/GreustBarrageSpear" },
        new("CurseNova") { Projectile = _ => "Metadata/Projectiles/CurseNovaFire" },
        new("TrapGroundFire") { BaseRadius = 16, Ground = new("Fire", null, GroundAt.Trap) },
        new("TrapGroundCausticCloud") { BaseRadius = 16, Ground = new("CausticCloud", Stat.GroundCausticArtVariation, GroundAt.Trap) },
        new("TrapGroundIce") { BaseRadius = 16, Ground = new("Ice", Stat.GroundIceArtVariation, GroundAt.Trap) },
        new("TrapGroundSmoke") { BaseRadius = 16, Ground = new("Smoke", null, GroundAt.Trap) },
        new("TrapBeartrap") { Debuffs = [new("beartrap_debuff", Stat.BaseSkillEffectDuration)] },
        new("Wither")
        {
            BaseRadius = 18,
            Debuffs = [new("hinder", Stat.BaseSkillEffectDuration), new("withered", Stat.BaseSecondarySkillEffectDuration)],
        },
        new("Puncture") { Projectile = _ => "Metadata/Projectiles/PunctureArrow" },
        new("CausticArrow")
        {
            RadiusStat = Stat.CausticArrowExplodeOnHitBaseAreaOfEffectRadius,
            Ground = new("CausticCloud", Stat.GroundCausticArtVariation, GroundAt.ProjectileEnd),
        },
        new("Desecrate") { Ground = new("Desecration", null, GroundAt.Landing) },
        // 3.29.3c (0x141acc6f0): skill_art_variation 1-21 index the client's table, anything else the default.
        new("DeceleratingProjectile")
        {
            Projectile = get => "Metadata/Projectiles/" + (get(Stat.SkillArtVariation) is >= 1 and <= 21 and var art
                ? DeceleratingProjectiles[art - 1] : "DeceleratingProjectilesTriggerNova"),
        },
        new("TetheringArrow")
        {
            Projectile = get => get(Stat.SkillArtVariation) switch
            {
                1 => "Metadata/Projectiles/HeistThugEnsnaringTotemArrow",
                2 or 4 => "Metadata/Projectiles/WebTetheringArrow",
                3 => "Metadata/Projectiles/TetheringArrowDemonic",
                5 => "Metadata/Projectiles/AncestralSpearProjectile",
                _ => "Metadata/Projectiles/TetheringArrow",
            },
            Debuffs = [new("tethered_debuff", Stat.BaseSkillEffectDuration)],
        },
        new("TotemSnipe")
        {
            Projectile = get => get(Stat.TotemArtVariation) == 12
                ? "Metadata/Projectiles/CrossbowSnipeDemonicArcticProjectile" : "Metadata/Projectiles/CrossbowSnipeProjectile",
        },
        new("Flamethrower")
        {
            ActionDistance = get => SpellDistance(128, get),
            Projectile = get => get(Stat.SkillArtVariation) switch
            {
                1 => "Metadata/Projectiles/FlamethrowerBlue1",
                2 => "Metadata/Projectiles/IncinerateHoly",
                3 => "Metadata/Projectiles/GhostProjectile",
                4 => "Metadata/Projectiles/IncinerateKitavaMinion",
                _ => "Metadata/Projectiles/Flamethrower1",
            },
        },
        new("TotemFireSpray")
        {
            ActionDistance = get => SpellDistance(128, get),
            Projectile = get => get(Stat.SkillArtVariation) switch
            {
                1 => "Metadata/Projectiles/FlameBearerFireSprayGold",
                _ => "Metadata/Projectiles/FlameBearerFireSpray",
            },
        },
        new("BoneLance") { ActionDistance = _ => 90 },
        // Flame Surge strikes the enemies in front of its caster: a monster uses it from its own attack distance
        // (MonsterVarieties MaximumAttackDistance), not a spell's 120 cells (Fire Fury whipped from 60 cells away).
        new("FlameWhip") { ActionDistance = _ => 0 },
        new("ShadowProjectiles") { ActionDistance = get => 45 * (100 + get(Stat.ProjectileSpeedPlusPct)) / 100 },
        new("SkeletalChains") { ActionDistance = get => SpellDistance(80, get) },
        // SuicideExplosion::execute (3.29.3d, 0x141a462cc): base action distance 6 cells scaled by spell_maximum_action_distance_+%.
        new("SuicideExplosion") { ActionDistance = get => SpellDistance(6, get) },
        new("SuicideExplosionSelf") { ActionDistance = get => SpellDistance(6, get) },
    }.Concat(ProjectileSpellClasses.Select(id => new ActionClass(id) { ActionDistance = get => SpellDistance(128, get) }))
        .Concat(AttackClasses)
        .Concat(SpellClasses)
        .ToDictionary(c => c.Id, StringComparer.Ordinal);

    static int SpellDistance(int basis, Func<uint, int> get) => basis * Math.Max(0, 100 + get(Stat.SpellMaximumActionDistancePlusPct)) / 100;

    /// <summary>The farthest a spell acts, in cells: its class's distance, else the spell base's 120, each scaled by
    /// the skill's stats (see <see cref="ActionClasses"/>).</summary>
    public static int SpellActionDistance(int effect, Func<uint, int> get) =>
        OfEffect(effect)?.ActionDistance?.Invoke(get) ?? SpellDistance(120, get);

    /// <summary>The default spell action distance (120 cells scaled by spell maximum action distance).</summary>
    public static int DefaultSpellActionDistance(Func<uint, int> get) => SpellDistance(120, get);

    /// <summary>The class by its ActionTypes Id; null for one that adds nothing.</summary>
    public static ActionClass? Of(string? actionType) => actionType is not null ? Table.GetValueOrDefault(actionType) : null;

    /// <summary>The class of a GrantedEffects row (its ActiveSkills ActionType).</summary>
    public static ActionClass? OfEffect(int effect) => Of(SkillCatalog.ActionTypeId(effect));

    /// <summary>The stats a buff row's GrantedStats take from a skill's (by name): the stat itself; else its per-unit
    /// form (<c>X_per_rope</c>: tethered_movement_speed_+%_final); a <c>base_{type}_damage_taken_per_minute</c> the
    /// skill's <c>base_{type}_damage_to_deal_per_minute</c>; a flag (is_, on_, no_) 1. A stat the skill gives none of
    /// is left out. Empty for a row the tables do not have.</summary>
    public static Dictionary<uint, int> BuffStats(ushort row, Func<uint, int> skill, IEnumerable<string>? skillStats = null)
    {
        Dictionary<uint, int> result = new();
        if (BuffRows.Of(row) is not { } info) return result;
        foreach (uint id in info.GrantedStats)
        {
            // is_moving is the player's own state, which the client keeps: the buff reads it, it grants none.
            if (id == Stat.IsMoving) continue;
            string name = Stats.Name(id);
            int value = skill(id);
            if (value == 0 && skillStats is not null
                && skillStats.FirstOrDefault(s => s.StartsWith(name + "_per_", StringComparison.Ordinal)) is { } perUnit)
                value = skill(Stat.Of(perUnit));
            if (value == 0 && name.EndsWith("_damage_taken_per_minute", StringComparison.Ordinal))
                value = skill(Stat.Of(name.Replace("_damage_taken_per_minute", "_damage_to_deal_per_minute", StringComparison.Ordinal)));
            if (value == 0 && (name.StartsWith("is_", StringComparison.Ordinal) || name.StartsWith("on_", StringComparison.Ordinal)
                || name.StartsWith("no_", StringComparison.Ordinal)))
                value = 1;
            if (value != 0) result[id] = value;
        }
        return result;
    }
}
