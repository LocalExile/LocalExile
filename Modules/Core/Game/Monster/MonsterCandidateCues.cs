/// <summary>Native actor cues for specific skills whose independent cast has no client animation.</summary>
public static class MonsterCandidateCues
{
    const int AvariusHolySpark = 910;
    internal const int ViperCausticSpark = 913;
    const int SpellNovaKitava = 6900;
    const byte SpellProjectile = 20;
    const byte SpellProjectileChaos = 27;
    const byte SpellProjectileUpwardLightning = 30;
    const string ArchitectPath = "Metadata/Monsters/VaalArchitect/";
    const string Innocence = "Metadata/Monsters/AvariusCasticus/AvariusCasticusDivine";
    const string DerangedSlaver = "Metadata/Monsters/SlaveCatcher/SlaveCatcherKitava";
    const string VividSapsucker = "Metadata/Monsters/LeagueHarvest/Green/HarvestHuhuGrubT2";
    const int VividVolley = 8150;
    const int VividMortar = 4505;
    const int VividMortarVariation = 125;
    internal const int LyciaDashSlam = 10561, LyciaSlamImpact = 7430;
    const int RikerJump = 7972;
    internal const int RikerCarrier = 9979, RikerExplosion = 9980;
    const string Disgust = "Metadata/Monsters/LeagueAffliction/AfflictionMinion3";
    const string Malice = "Metadata/Monsters/LeagueAffliction/AfflictionMinion4";
    const int DisgustVomitMortar = 4497;
    internal const int DisgustVomit = 10169;
    internal const byte DisgustVomitAnimation = 45; // Snipe in AfflictionMinion3.act.
    internal const byte MaliceDeathStance = 1; // AfflictionMinion4.act's second stance overrides only the death clips.

    internal const int SewerCascade = 8434, SewerNova = 6896, SewerBurst = 6444;
    internal const int SirenCascade = 8437, SirenBurst = 6445; // The Sanguine Siren
    internal static bool IsBurstCascade(int effect) => effect is SewerCascade or SirenCascade;
    // Ralakesh's Greust, Oak and Alira archers: a trigger cascade that rains arrows once per spike.
    // Metadata/Monsters/Ralakesh/Oak/OakArcher (5732) grants TriggerCascadeOakArcher (8430) and OakRainOfArrows (8851);
    // Metadata/Monsters/Ralakesh/Alira/AliraArcher_ (5735) grants TriggerCascadeBanditArcher (8429) and
    // AliraRainOfArrows (8852).
    // Metadata/Monsters/Ralakesh/Greust/GreustArcher (5729) grants TriggerCascadeGreustArcher (8428) and
    // GreustArcherBlastRainTriggered (5290). Every rain has cast_on_trigger_cascade_event_% 100.
    internal const int OakCascade = 8430, AliraCascade = 8429, GreustCascade = 8428;
    internal const int OakRain = 8851, AliraRain = 8852, GreustRain = 5290;
    internal static bool IsArcherCascade(int effect) => effect is OakCascade or AliraCascade or GreustCascade;
    // A rain granted beside its cascade is the cascade's child. It is granted first, but is not the plain attack: that
    // would keep it in front of a unique's kit, cast on its own.
    internal static bool IsArcherRain(MonsterCatalog.Variety? variety, int effect) =>
        effect == OakRain && variety?.GrantedEffects?.Contains(OakCascade) == true
        || effect == AliraRain && variety?.GrantedEffects?.Contains(AliraCascade) == true
        || effect == GreustRain && variety?.GrantedEffects?.Contains(GreustCascade) == true;
    // The only skills of the Infernal and the Rime Sentinel: three ways to place the novas of one swing.
    internal const int SentinelRing = 8476, SentinelSweep = 8477, SentinelBackSweep = 8478;
    internal const int SentinelFireNova = 6897, SentinelColdNova = 6898;
    internal static bool IsSentinelCascade(int effect) => effect is SentinelRing or SentinelSweep or SentinelBackSweep;
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> LightningSlam =
        [
            new("contact", Game.LightningCascade, MonsterComboDispatch.TriggeredAction) { AlsoTrigger = [Game.LightningTrigger, Game.SparkDaemon] },
            new("lightning", Game.LightningCascade, MonsterComboDispatch.TriggeredAction) { AlsoTrigger = [Game.LightningTrigger, Game.SparkDaemon] },
        ];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> SewerSlam =
        [new("contact", SewerNova) { AlsoTrigger = [SewerBurst], AreaHitsAllPlayers = true }];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> SirenSwarm =
        [new("contact", SirenBurst) { AreaHitsAllPlayers = true }];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> SentinelFire =
        [new("contact", SentinelFireNova) { AreaHitsAllPlayers = true }];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> SentinelCold =
        [new("contact", SentinelColdNova) { AreaHitsAllPlayers = true }];

    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> VividVolleyBindings =
        [new("contact", VividMortar, MonsterComboDispatch.Projectile)];
    // Lycia's special_01 uses windtunnel and endtunnel to bracket the damage events.
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> LyciaWindTunnel =
        [new("small_wind", 7451) { AreaHitsAllPlayers = true }, new("big_wind", 7452) { AreaHitsAllPlayers = true }];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> RikerJumpBindings =
        [new("arrow_shot", RikerCarrier, MonsterComboDispatch.Projectile)];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> DisgustVomitBindings =
        [new("contact", DisgustVomitMortar, MonsterComboDispatch.Projectile)];
    internal const int TentacleSnipe = 8069, TentacleSnipeAhead = 8070;
    internal const int TentacleProjLeft = 1840, TentacleProjRight = 1841,
        TentacleProjLeftAhead = 1842, TentacleProjRightAhead = 1843;
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> TentacleSnipeBindings =
        [new("proj_left", TentacleProjLeft, MonsterComboDispatch.Projectile), new("proj_right", TentacleProjRight, MonsterComboDispatch.Projectile)];
    static readonly IReadOnlyList<MonsterKitHooks.ComboEventBinding> TentacleSnipeAheadBindings =
        [new("proj_left", TentacleProjLeftAhead, MonsterComboDispatch.Projectile), new("proj_right", TentacleProjRightAhead, MonsterComboDispatch.Projectile)];

    public readonly record struct Cue(byte Animation, SkillCatalog.MonsterClipContact Clip);

    public static Cue? For(SkillCatalog catalog, MonsterCatalog.Variety variety, int effect, ushort sequence)
    {
        (byte Animation, string Key, string Clip)? configured = effect switch
        {
            // LegionVaalSparkSnake.act has no SpellProjectileLightning. Its only attack clip contacts at 533/1066.
            ViperCausticSpark when variety.Row == 7817 => (1, "Melee", "low_attack"),
            ArchitectProjectiles.Nova when IsChaosArchitect(variety.Id) =>
                (SpellProjectileChaos, "SpellProjectileChaos", "spellcast_aoe_02"),
            AvariusHolySpark when variety.Id is Innocence or Innocence + "Map" or Innocence + "Standalone" or Innocence + "MapStandalone" =>
                (SpellProjectileUpwardLightning, "SpellProjectileUpwardLightning", "spellcast"),
            SpellNovaKitava when IsDerangedSlaver(variety.Id) =>
                (SpellProjectile, "SpellProjectile", "attack_ranged"),
            _ => null,
        };
        if (configured is not { } cue)
            return null;
        return catalog.MonsterContact(variety.Id, cue.Key, sequence) is { ContactMs: not null, LengthMs: > 0 } clip
            && clip.Animation == cue.Clip
            ? new Cue(cue.Animation, clip)
            : null;
    }

    internal static Cue? ForAttack(SkillCatalog catalog, MonsterCatalog.Variety variety, MonsterAttack attack, ushort sequence)
    {
        if (attack.Effect is not int effect)
            return null;
        bool serverProjectile = attack.Projectile is { Variation: 0 };
        bool slaverNova = effect == SpellNovaKitava && attack is { Projectile: null, AreaRadius: > 0 };
        return serverProjectile || slaverNova ? For(catalog, variety, effect, sequence) : null;
    }

    static bool IsDerangedSlaver(string id) => id is DerangedSlaver or DerangedSlaver + "AtlasUber" or DerangedSlaver + "Hellscape";

    public static IReadOnlyList<MonsterKitHooks.ComboEventBinding>? ComboBindings(MonsterCatalog.Variety variety, int parentEffect) =>
        (variety.Id == VividSapsucker && parentEffect == VividVolley) ? VividVolleyBindings
        : parentEffect == ArchitectProjectiles.Ruckus && variety.GrantedEffects?.Contains(Game.ChaosCascade) == true
            ? ArchitectProjectiles.Bindings(variety, new("cascade", Game.ChaosCascade, MonsterComboDispatch.TriggeredAction)
                { AlsoTrigger = [Game.ChaosUpheaval] })
        : parentEffect == Game.ArchitectLightning && variety.GrantedEffects?.Contains(Game.LightningCascade) == true
            ? LightningSlam
        : parentEffect == SewerCascade ? SewerSlam
        : parentEffect == SirenCascade ? SirenSwarm
        : parentEffect == OakCascade && variety.GrantedEffects?.Contains(OakRain) == true
            ? [new("contact", OakRain, MonsterComboDispatch.TriggeredAction) { AreaHitsAllPlayers = true }]
        : parentEffect == AliraCascade && variety.GrantedEffects?.Contains(AliraRain) == true
            ? [new("contact", AliraRain, MonsterComboDispatch.TriggeredAction) { AreaHitsAllPlayers = true }]
        : parentEffect == GreustCascade && variety.GrantedEffects?.Contains(GreustRain) == true
            ? [new("contact", GreustRain, MonsterComboDispatch.TriggeredAction) { AreaHitsAllPlayers = true }]
        : IsSentinelCascade(parentEffect) && variety.GrantedEffects?.Contains(SentinelFireNova) == true ? SentinelFire
        : IsSentinelCascade(parentEffect) && variety.GrantedEffects?.Contains(SentinelColdNova) == true ? SentinelCold
        : parentEffect == 8287 && IsLycia(variety) ? LyciaWindTunnel
        : parentEffect == RikerJump && IsRiker(variety) ? RikerJumpBindings
        : IsDisgustVomit(variety, parentEffect) ? DisgustVomitBindings
        : parentEffect == TentacleSnipe && variety.GrantedEffects?.Contains(TentacleProjLeft) == true
            && variety.GrantedEffects?.Contains(TentacleProjRight) == true ? TentacleSnipeBindings
        : parentEffect == TentacleSnipeAhead && variety.GrantedEffects?.Contains(TentacleProjLeftAhead) == true
            && variety.GrantedEffects?.Contains(TentacleProjRightAhead) == true ? TentacleSnipeAheadBindings
        : Game.ArchitectStomps.Bindings(variety, parentEffect);

    internal static bool IsDirectCombo(MonsterCatalog.Variety? variety, int effect) =>
        effect == 10061 || IsBurstCascade(effect) || IsSentinelCascade(effect) || IsDisgustVomit(variety, effect)
        // Kraityn's archers grant Alira's cascade too, with another child: theirs stays unbound.
        || (effect == OakCascade && variety?.GrantedEffects?.Contains(OakRain) == true)
        || (effect == AliraCascade && variety?.GrantedEffects?.Contains(AliraRain) == true)
        || (effect == GreustCascade && variety?.GrantedEffects?.Contains(GreustRain) == true);

    internal static bool IsDisgustVomit(MonsterCatalog.Variety? variety, int? effect) =>
        effect == DisgustVomit && variety?.Id == Disgust;

    internal static bool IsDisgustMortar(MonsterCatalog.Variety? variety, int? effect) =>
        effect == DisgustVomitMortar && variety?.Id == Disgust;

    internal static bool IsMalice(MonsterCatalog.Variety? variety) => variety?.Id == Malice;

    internal static bool IsMaliceDeathPayload(MonsterCatalog.Variety? variety, int? effect) =>
        effect == 4503 && IsMalice(variety);

    // HarvestHellionOnDeathGroundFire has no cast_on_death_% stat on either Wild Hellion grant.
    internal static bool IsHarvestHellionDeathGround(MonsterCatalog.Variety? variety, int? effect) =>
        effect == 11214 && variety?.Row is 8527 or 8528;

    internal static bool IsLycia(MonsterCatalog.Variety? variety) => variety?.Row is 9780 or 9782 or 9783;

    internal static bool IsInternalPayload(MonsterCatalog.Variety? variety, int? effect) =>
        // These contacts have no independent cast: the parent owns their timing and aim.
        (variety?.Row, effect) is (7696, 1906 or 1907 or 4480 or 9130 or 9266 or 9267)
            or (7699, 9249 or 9666) or (7726, 10423) or (7754, 10738) or (7783, 8993 or 6987)
            or (7723, Game.LioneyeFlareObject) or (7724, 10426) or (7725, 10427)
            or (8620, Game.HarvestChimeralSpikesHit) or (9600, Game.SprigganPodObject or Game.SprigganPodHit)
            or (6050 or 6053, ErebixCurtain.Payload) or (3818, Game.LightningReprisal)
            or (7816, Game.MonsterPulse.Viper or NapuatziSpectralVipers.Summon or (>= 8606 and <= 8611) or 9667)
        || effect == MonsterCombos.AtmohuaFirestorm && variety?.GrantedEffects?.Contains(MonsterCombos.AtmohuaArmour) == true
        || (variety?.Row, effect) is (7699, ValakoMoltenArrows.Rain or ValakoMoltenArrows.Snipe)
            or (7720, 9191 or 9193 or 9195 or 9197)
            or (>= 7750 and <= 7752, Game.RocDeceleratingShot or Game.RocDeceleratingBurst)
            or (7780, 1838) or (7783, 1839)
            or (9262, Game.ExpeditionIceQuakeAftershock)
            or (9276, Game.ExpeditionSnipePod or Game.ExpeditionSnipeBurst or Game.ExpeditionArrowFall or Game.ExpeditionRainCircle)
            or (9290, Game.ExpeditionOrbBurst or Game.ExpeditionEggBurst)
            or (9299, Game.ExpeditionScytheDashHit)
        || variety is not null && effect is int child
            && (Game.IsHayoxiGrenadeContinuation(variety, child) || Game.IsExpeditionBallChild(variety, child))
        || variety?.Row == 7738 && effect is int sand && ScoutQuicksand.IsPayload(sand)
        || variety?.Row == 7750 && effect is int arrow && RocMortarMarker.IsPayload(arrow)
        || variety?.Row == 7777 && effect is int beam && SinPurgerGroundBeams.IsPayload(beam)
        || IsDisgustMortar(variety, effect) || IsMaliceDeathPayload(variety, effect)
        || IsHarvestHellionDeathGround(variety, effect)
        || (variety?.Row, effect) is (6534, 1689 or 1691 or 1692)
            or (>= 6962 and <= 6964, Game.IncursionPipeGround)
            or (10450, 12732) or (10457, 12764 or 12765 or 12767)
            or (10468, 12779 or 12780) or (10470, 12781)
            or (10652, Game.PitAbominationZap)
            or (10658, Game.PitWalkerDeathMortar or Game.PitWalkerDeathImpact)
            or (10663, Game.PitSerpentCrystal or Game.PitSerpentBlast)
            or (10665, Game.FungoidImpact)
            or (10667, Game.PitStriderSpear or Game.PitStriderBolt or Game.PitStriderBlade
                or Game.PitStriderExplosion or Game.PitStriderBladeHit)
            or (10675, 7728 or 7729)
        || (effect == 11093 && IsMalice(variety)) // GeometryTrigger 166 dispatches the same death spike.
        // GASanctumVortexImpact and GASanctumVortexDash belong to the vortex.
        // An independent GeometryAttack would request GroundSlam, absent on Lycia.
        || (effect is 7432 or 7433 && IsLycia(variety))
        // CastOnTriggerCascadeEventPct = 100. Neither child is a second cast.
        || ArchitectProjectiles.Child(variety, effect ?? -1)
        || (effect is Game.ChaosCascade or Game.ChaosUpheaval && variety?.GrantedEffects?.Contains(ArchitectProjectiles.Ruckus) == true)
        || (effect is Game.LightningCascade or Game.LightningTrigger or Game.SparkDaemon
            && variety?.GrantedEffects?.Contains(Game.ArchitectLightning) == true)
        || (effect is SewerNova or SewerBurst && variety?.GrantedEffects?.Contains(SewerCascade) == true)
        || (effect == SirenBurst && variety?.GrantedEffects?.Contains(SirenCascade) == true)
        || (effect is SentinelFireNova or SentinelColdNova && variety?.GrantedEffects?.Any(IsSentinelCascade) == true)
        || (effect == RikerCarrier && IsRiker(variety))
        || (effect == VividMortar && variety?.Id == VividSapsucker)
        || BetrayalCombatCues.IsStandaloneForbidden(variety, effect);

    /// <summary>Keep these landing effects on the actor for their scaled damage and skill IDs,
    /// even when filtering for actions the rig can play independently.</summary>
    public static bool RequiresLandingPayload(MonsterCatalog.Variety? variety, int? effect) =>
        MonsterNativeCombatCues.IsHillockLeapPayload(variety, effect)
        || (effect == LyciaSlamImpact && IsLycia(variety))
        || (effect == RikerExplosion && IsRiker(variety));

    internal static bool IsPayloadOnly(MonsterCatalog.Variety? variety, int? effect) =>
        IsInternalPayload(variety, effect) || RequiresLandingPayload(variety, effect);

    // Both second-stance death clips fire geometryspikes at two seconds, after the buildup.
    internal const double MaliceDeathContactSeconds = 2.0;

    internal static MonsterAttack? RikerExplosionFor(SpawnedMonster monster, MonsterAttack attack) =>
        IsRikerJumpCarrier(monster.Variety, attack)
            ? monster.Kit.FirstOrDefault(k => k.Effect == RikerExplosion)?.Attack
            : null;

    internal static bool IsRikerJumpCarrier(MonsterCatalog.Variety? variety, MonsterAttack attack) =>
        attack.Effect == RikerCarrier && attack.SkillId >= MonsterCombos.ChildSkillIdBase && IsRiker(variety);

    static bool IsRiker(MonsterCatalog.Variety? variety) => variety?.Id is
        "Metadata/Monsters/LeagueBetrayal/BetrayalRiker" or "Metadata/Monsters/LeagueBetrayal/StandaloneRiker_";

    // The parent's clip owns the ten release events. Keep the mortar's native trajectory, with the server publishing each shot.
    public static bool IsVividComboMortar(MonsterCatalog.Variety? variety, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo projectile) =>
        variety?.Id == VividSapsucker && attack.Effect == VividMortar && attack.SkillId >= MonsterCombos.ChildSkillIdBase
        && projectile.Variation == VividMortarVariation && projectile.Metadata == "Metadata/Projectiles/HarvestGrubProjectile";

    static bool IsChaosArchitect(string id) => id is
        ArchitectPath + "VaalArchitect1" or ArchitectPath + "VaalArchitect8"
        or ArchitectPath + "VaalArchitect13" or ArchitectPath + "VaalArchitect20"
        or ArchitectPath + "VaalArchitect1Gauntlet" or ArchitectPath + "VaalArchitect8Gauntlet"
        or ArchitectPath + "VaalArchitect1MemoryLine" or ArchitectPath + "VaalArchitect8MemoryLine"
        or ArchitectPath + "VaalArchitect13MemoryLine" or ArchitectPath + "VaalArchitect20MemoryLine"
        or ArchitectPath + "TempleVaalArchitect1" or ArchitectPath + "TempleVaalArchitect8"
        or ArchitectPath + "TempleVaalArchitect13" or ArchitectPath + "TempleVaalArchitect20";
}
