using GameServer.Core.Projectiles;

public static partial class Game
{
    // Parameter rules do not require native projectile metadata or an executable release path.
    public sealed record ProjectileSkillParameters(
        Func<Func<uint, int>, double, bool, ProjectileProfile> Resolve)
    {
        public Action<ProjectileProfile, Dictionary<uint, int>>? PanelStats { get; init; }
    }

    // Executable definitions add resources and release/presentation policy to the shared parameter rules.
    public sealed record ProjectileSkillDefinition(string Metadata, ProjectileSkillParameters Parameters)
    {
        public bool RequiresTerrain { get; init; }
        public bool CancelWindupOnNewAction { get; init; }
        public Func<Player, string?>? Unavailable { get; init; }
        public Func<ProjectileReleaseContext, ProjectileUse, ProjectileUse>? SpecializeRelease { get; init; }
        public Func<ProjectileEntity, ProjectilePresentation>? Presentation { get; init; }
    }

    public sealed record ProjectileReleaseContext(Player Player, ProjectileSession Session, ushort SkillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem,
        int Variation, Func<uint, int> Get, Func<uint, int> PlayerStat, Func<uint, int> Own)
    {
        internal bool NotHandCast { get; init; }
        internal int SteelShardsSpent { get; init; }
        internal double SingleBowProjectileAreaMultiplier { get; init; } = 1;
        internal int RepeatAreaIncrease { get; init; }
        internal IReadOnlyDictionary<uint, int>? CapturedStats { get; init; }
    }

    public sealed record ProjectilePresentation
    {
        public string? FlightVisual { get; init; }
        public uint? FlightClip { get; init; }
        /// <summary>The flight clip's playback speed: a once-only flight clip is stretched over the flight
        /// (the mortar's 1 s <c>proj</c> over its 0.3 s arc, as the client scales its own mortars).</summary>
        public float FlightClipSpeed { get; init; } = 1;
        public uint? SecondFormClip { get; init; }
        public Func<ProjectileEvent, string?>? EventEffect { get; init; }
        /// <summary>An effect object attached to the event effect's bone (the native attachment record). Arrow Nova
        /// attaches its split-arrow art to the player's <c>aux_projectile_attach</c> bone.</summary>
        public (string Ao, string Bone)? AttachEffect { get; init; }
        /// <summary>The object id the attached effect rides on; zero uses the event effect's own object (Arrow Nova
        /// attaches its arrow art to the player, as the official server does).</summary>
        public uint AttachParent { get; init; }
        public long EffectLifetime { get; init; } = 60000;
        /// <summary>Animated flags for the event effect object (bit3 plays the AO's default animation; the rain rig
        /// uses 0x09). Zero uses the effect writer's path/attachment bits.</summary>
        public byte EffectAnimatedFlags { get; init; }
        /// <summary>The spawn (player-side) effect's Positioned flags0 and the 0x04 animation fields (the rain rig's
        /// up-cast uses flags 0x04, word 22 and value -172.0). Zero keeps the landing effect's plain layout.</summary>
        public byte SpawnFlags0 { get; init; }
        public uint SpawnAnimationWord { get; init; }
        public float SpawnAnimationValue { get; init; }
        /// <summary>The spawn effect's Animated bit3 animation id (0 is the .ao's default). The official Arrow Nova
        /// rain rig starts animation 6 at the caster and 0 at the target.</summary>
        public uint SpawnAnimatedId { get; init; }
        /// <summary>Place the spawn effect at the caster's own cell rather than the projectile's release point: the
        /// official Arrow Nova rain rig stands at the player while its payload leaves from the bow.</summary>
        public bool SpawnAtCaster { get; init; }
        /// <summary>A clip the projectile's own rig plays where a contact stops it (an ordinary wand bolt's impact, with its
        /// sound and particles); the object then stays for <see cref="ImpactLifetime"/> quanta of game time.</summary>
        public uint? ImpactClip { get; init; }
        public long ImpactLifetime { get; init; } = 60000;
        /// <summary>Keep the stopped object for <see cref="ImpactLifetime"/> without a clip: an arrow left in its target
        /// or a wall (DefaultArrow has stuck/bounce art the client plays only for its own arrows).</summary>
        public bool StayOnImpact { get; init; }
        public bool StayAtEndOfRange { get; init; }
        /// <summary>Percent chance for a stopped arrow to remain attached to terrain, computed from Projectiles.dat
        /// terrain stick chance and terrain_arrow_attachment_chance_reduction_+%. Null keeps the non-arrow behaviour.</summary>
        public int? TerrainArrowAttachmentChancePercent { get; init; }
        /// <summary>The release point's height above the ground in marker steps, from the releasing clip's contact
        /// keyframe (<see cref="ContactPoint.HeightSteps"/>: the Ranger's bow 16, the Sand Spitter's spit 9); null keeps
        /// <c>Game_PROJECTILE_HEIGHT</c> (<see cref="ProjectileHeight.DefaultSteps"/>).</summary>
        public int? LaunchHeight { get; init; }
    }

    static partial void RegisterProjectileSkillDefinitions(Dictionary<string, ProjectileSkillDefinition> definitions,
        ref bool requireExplicitProfiles);

    static partial void ConfigureCatalogProjectileDefinition(int effect, ref ProjectileSkillDefinition? definition);

    static partial void ConfigureCatalogProjectileParameters(int effect, string profileId,
        ref ProjectileSkillParameters parameters);

    const string UnseenStrikeBlade = "Metadata/Projectiles/HiddenBlade";
    static readonly ProjectileSkillDefinition UnseenStrikeProjectile = new(UnseenStrikeBlade,
        new((get, speed, _) => GatewayProjectileModifiers.Resolve(
            GatewayProjectileDefaults.Create(UnseenStrikeBlade, get, speed) with { Range = 55 }, get, attack: true)))
    {
        SpecializeRelease = (context, use) => use with
        {
            Profile = use.Profile with { ContactCells = SkillsFor(context.Player).ProjectileContactCells(use.Profile.Id) },
            // The triggered player action already draws the initial blade.
            Payload = ((ProjectileOffense)use.Payload!) with { ClientPredicted = true },
        },
    };

    static readonly (IReadOnlyDictionary<string, ProjectileSkillDefinition> Definitions, bool RequireExplicitProfiles) ProjectileDefinitions
        = BuildProjectileDefinitions();

    static (IReadOnlyDictionary<string, ProjectileSkillDefinition>, bool) BuildProjectileDefinitions()
    {
        var definitions = new Dictionary<string, ProjectileSkillDefinition>(StringComparer.Ordinal);
        bool requireExplicit = false;
        RegisterProjectileSkillDefinitions(definitions, ref requireExplicit);
        // Native TotemSnipe/TotemShotgun actions do not expose their projectile through the generic skill lookup.
        foreach (var (effect, metadata) in new[] {
            ("SiegeBallista", "Metadata/Projectiles/CrossbowSnipeProjectile"),
            ("ShrapnelBallista", "Metadata/Projectiles/CrossbowShotgunProjectile") })
            definitions.TryAdd(effect, new(metadata, new((get, speed, _) =>
                GatewayProjectileDefaults.Resolve(metadata, get, speed, attack: true, arrows: true))));
        return (definitions, requireExplicit);
    }

    public static ProjectileSkillDefinition? ProjectileDefinition(string effect) =>
        ProjectileDefinitions.Definitions.GetValueOrDefault(effect);

    // Catalog metadata permits only the basic approximation. Providers can require explicit recipes;
    // that is an admission policy, never a choice of simulator or production entry point.
    public static ProjectileSkillDefinition? CatalogProjectileDefinition(int effect)
    {
        if (!Skills.IsProjectile(effect) || Skills.ProjectileFor(effect) is not { } projectile) return null;
        ProjectileSkillDefinition? definition = new(projectile.Id, CatalogProjectileParameters(effect, projectile.Id));
        ConfigureCatalogProjectileDefinition(effect, ref definition);
        return definition;
    }

    // Recipes contain only immutable catalogue metadata and stat-reading delegates. Cache the recipe, never the
    // resolved flight/damage profile: every release still evaluates its current player and supported-skill stats.
    // Module reload replaces this dictionary together with the providers that define the recipes.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<int, ProjectileSkillDefinition?> ProjectileRecipes = new();
    public static ProjectileSkillDefinition? ResolveProjectileDefinition(int effect) =>
        ProjectileRecipes.GetOrAdd(effect, static row =>
        {
            string id = Skills.EffectId(row) ?? "";
            if (IsArtilleryBallista(id) || id is ThunderstormEffect or VoidstormEffect) return GroundArrow;
            if (id == ThunderburstEffect) return ThunderburstProjectile;
            if (id == WindburstEffect) return WindburstProjectile;
            if (id is "KineticFusillade" or KineticFusilladeDetonation) return KineticFusilladeProjectile;
            if (ConcoctionDefinition(id) is { } concoction) return concoction;
            if (IsKineticRain(id) || id is KineticAnomalyEffect or GreaterKineticFluxEffect or KineticFluxEffect) return GroundWandRain;
            if (ScourgeProjectileDefinition(id) is { } scourge) return scourge;
            if (id == SomaticShellEffect) return SomaticShellProjectile;
            if (id == UnseenStrikeEffect) return UnseenStrikeProjectile;
            if (IsWildStrike(id)) return WildStrikeProjectile;
            return ProjectileDefinition(id) ?? (ProjectileDefinitions.RequireExplicitProfiles ? null
                : CatalogProjectileDefinition(row) ?? WeaponProjectileDefinition(row));
        });

    static ProjectileSkillParameters CatalogProjectileParameters(int effect, string profileId)
    {
        var parameters = new ProjectileSkillParameters((get, speed, arrows) =>
            GatewayProjectileDefaults.Resolve(profileId, get, speed, Skills.IsAttack(effect), arrows));
        ConfigureCatalogProjectileParameters(effect, profileId, ref parameters);
        return parameters;
    }

    // Missing native art must not hide known stats or turn a panel calculation into an executable recipe.
    static ProjectileSkillParameters? ResolveProjectilePanelParameters(int effect) =>
        ResolveProjectileDefinition(effect)?.Parameters
        ?? (Skills.IsProjectile(effect) && Skills.EffectId(effect) is { } id
            ? CatalogProjectileParameters(effect, id) : null);

    static ProjectilePresentation PresentationFor(ProjectileEntity p) =>
        (p.Use.Payload as ProjectileOffense)?.Presentation
        ?? (p.Use.Payload as HostileProjectileOffense)?.Presentation
        ?? (p.Use.Payload as MinionProjectileOffense)?.Presentation
        ?? (p.Use.Payload as ObjectProjectileOffense)?.Presentation
        ?? (p.Use.Payload is ProjectileOffense shot && Skills.EffectId(shot.Effect) is { } effect
            ? ProjectileDefinition(effect)?.Presentation?.Invoke(p) : null)
        ?? new();
}
