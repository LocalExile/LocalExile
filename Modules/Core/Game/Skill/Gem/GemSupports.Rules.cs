using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public static GemSupports Supports = null!;

    /// <summary>Fills the item-granted skills at startup (the world loader, before the Gateway listens); the Ruthless
    /// set is built with the HardMode data (LoadHardModeData).</summary>
    public static void LoadWornGrantedSkillsData() =>
        WornGrantedSkillCatalog = new(Skills, Items.Mods, QueensHungerLinkedGrants,
            ruthless: false, folder: "data", legacyGrantMods: LegacyWornGrantMods, statGrantRows: WornGrantStatsFor(Skills));

    // Older and generated items can carry only the display mod. The native grant owns the exact trigger level.
    static readonly Dictionary<string, string> LegacyWornGrantMods = new()
    {
        ["LocalDisplayGrantLevelXSpiritBurstUnique__1"] = "SpiritBurstOnSkillUseUnique",
        ["CurseOnHitCriticalWeaknessUnique__1"] = "CurseOnHitCriticalWeaknessUniqueNewUnique__1",
    };

    static WornGrantedSkills WornGrantedSkillCatalog = default!;
    static WornGrantedSkills RuthlessWornGrantedSkillCatalog = default!;
    // The grant stat points to the active skill; the helmet mod's explicit GEPL is its trigger support.
    static Dictionary<uint, int> WornGrantStatsFor(SkillCatalog skills) =>
        skills.Find(0, FocusEffect, 1) is { } focus
            ? new() { [Stat.GrantFocusSkill] = (int)focus.EffectsPerLevelRow }
            : [];
    public sealed record SupportedGem(int Effect, int Level, int Quality, IReadOnlyList<GemSupports.Applied> Supports,
        IReadOnlyDictionary<uint, int> Stats, Item? SourceGem = null, bool RequirementsMet = true, bool Granted = false,
        WornGrantedSkills.Grant? WornGrant = null, uint Host = 0, int Group = -1)
    {
        internal IReadOnlyList<GemSupports.Applied> LivingLightningSupports { get; init; } = [];
        internal GameServer.Core.World.DamageType? WildStrikeFollowupElement { get; init; }
        internal GameServer.Core.World.DamageType? PrismaticBurstElement { get; init; }
        internal DamagePacket? CapturedSpellBase { get; init; }
        internal int? AppliedCruelty { get; init; }
        internal int? BladestormBaseBleedMore { get; init; }
    }

    public sealed record PlayerSkillSource(ushort Id, int Effect, string Name, int Level, int Quality, uint Gem,
        GemSkillIds.Gem Identity, Item? SourceGem, WornGrantedSkills.Grant? WornGrant,
        PassiveGrantedSkills.Grant? PassiveGrant, bool Active);

    /// <summary>
    /// Source-identity owner for item grants in this connection's data mode. Later trigger, minion, aspect and
    /// temporary-state owners should resolve their sources through this (and <see cref="AllWornGrantedSkillsOf"/>)
    /// and validate retained work with <see cref="WornGrantedSkills.StillWorn"/>, never from a translated mod name.
    /// </summary>
    public static WornGrantedSkills WornGrantedSkillOwner(Player player) =>
        LeagueFor(player).HardMode ? RuthlessWornGrantedSkillCatalog : WornGrantedSkillCatalog;

    /// <summary>Every item-granted source currently present on the supplied equipment, including unsupported/triggered rows.</summary>
    public static IReadOnlyList<WornGrantedSkills.Grant> AllWornGrantedSkillsOf(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null) =>
        WornGrantsFor(player, EnergyBladeEquipment(player, equipment ?? ItemsOf(player).EquipmentSnapshot()));

    /// <summary>
    /// Item-granted active skills with an executor. Twister and Spirit Burst have Actor rows for their
    /// built-in triggers. Unsupported grants remain
    /// available from <see cref="AllWornGrantedSkillsOf"/> but are not presented as usable Actor skills.
    /// </summary>
    public static IReadOnlyList<WornGrantedSkills.Grant> WornGrantedSkillsOf(Player player,
        IReadOnlyList<(byte Row, InventoryItem Item)>? equipment = null)
    {
        equipment ??= ItemsOf(player).EquipmentSnapshot();
        var worn = AllWornGrantedSkillsOf(player, equipment);
        var focus = worn.FirstOrDefault(g => g.EffectId == FocusEffect && !IsInactive(player, g.Host));
        return [.. worn.Where(g => (g.EffectId != FocusEffect || g == focus) && !g.Support
            && (g.ManuallyCast || HasInbuiltTriggerType(g.Effect) || EffectRules.Enabled && RuleTriggeredGrant(player, g)
                || g.EffectId is JunBloodRageEffect or JorrhastAnimateWeaponEffect
                    or RainOfArrowsTriggeredEffect or ToxicRainTriggeredEffect
                    or VoidShotEffect or TentacleSmashEffect or GlimpseOfEternityEffect or ElementalWardingEffect or FieryImpactEffect
                    or StalkingPustuleEffect or TriggeredMoltenStrikeEffect
                    or DarktongueKissEffect or VoidGazeEffect or ShadeFormEffect or TriggeredIntimidatingCryEffect
                    or "RepeatingShockwave"
                || IsJudgementPayload(g.EffectId) || IsMoonbenderWarp(g) || IsConsecrateGrant(g) || TriggeredItemMinion(g) is not null
                || IsGloveEnchantEffect(g.EffectId) || IsItemElementalTriggerEffect(g.EffectId)
                || g.EffectId == FeastOfFleshEffect || IsItemWalkOrUtilityTriggerEffect(g.EffectId)
                || IsDeepwaterItemSkillEffect(g.EffectId)
                || IsCrucibleWeaponTriggerEffect(g.EffectId)
                || g.EffectId is UniqueMirageWarriorsEffect or ManifestDancingDervishesEffect or DeathAuraEffect)
            && LeagueFor(player).Rules.AllowsGemEffect(g.EffectId)
            && (EffectRules.Enabled && RuleTriggeredGrant(player, g) || ItemEffectRules.Enabled && ItemEffectRules.For(player).Marks(SkillsFor(player), g).Length != 0
                || IsQueensHungerOffering(g) || IsMoonbenderGrant(g) || IsStormCascadeGrant(g) || IsConsecrateGrant(g)
                || g.EffectId is UnhingeEffect or MadnessEffect or FocusEffect or IllusoryWarpEffect or IcestormEffect
                    or DeathAuraEffect || IsDashEffect(g.EffectId)
                || SkillsFor(player).IsWarcry(g.Effect)
                || IsSummonBeastialCompanionEffect(g.EffectId) || g.EffectId == TwisterEffect || g.EffectId == CatStealthCryEffect
                || g.EffectId is SnipeEffect or SpiritBurstEffect or FoulgraspEffect or PrismaticBurstEffect or HextoadEffect
                    or BreachHandTrapEffect
                    or AvengingFlameEffect or SummonSacredWispEffect or ShockwaveEffect or VoidShockwaveEffect
                    or DoomBlastEffect or RoyaleDoomBlastEffect
                    or GoreShockwaveEffect or HydrosphereTriggeredEffect or TornadoTriggeredEffect or JunBloodRageEffect or JorrhastAnimateWeaponEffect
                    or RainOfArrowsTriggeredEffect or ToxicRainTriggeredEffect
                    or VoidShotEffect or TentacleSmashEffect or GlimpseOfEternityEffect or ElementalWardingEffect or FieryImpactEffect
                    or StalkingPustuleEffect or TriggeredMoltenStrikeEffect
                    or DarktongueKissEffect or VoidGazeEffect or ShadeFormEffect or "RepeatingShockwave"
                    or "DoryanisTouch" or ApproachingFlamesEffect or BloodSacramentEffect or DeathWishEffect or ThirstForBloodEffect
                    or "ScorchingRayDivineUnique"
                    or "BearTrap" or "WintertideBrand" or "DecoyTotem" or "Smite" or "Frostblink" or CallOfSteelEffect or PenanceMarkEffect or PacifyEffect
                    or "SummonStoneGolem" or "Convocation" or BloodOfferingEffect or GuardianWeaponEffect
                || TriggeredItemMinion(g) is not null
                || g.EffectId is ShaperMemoryEffect or GluttonyOfElementsEffect or AfflictionEffect or RavenousEffect or "SignalPrey"
                    or PetrificationStatueEffect || IsCraftedAspectEffect(g.EffectId) || IsGloveEnchantEffect(g.EffectId)
                    || IsItemElementalTriggerEffect(g.EffectId) || g.EffectId == FeastOfFleshEffect
                    || IsItemWalkOrUtilityTriggerEffect(g.EffectId) || IsDeepwaterItemSkillEffect(g.EffectId)
                    || IsCrucibleWeaponTriggerEffect(g.EffectId)
                    || g.EffectId is UniqueMirageWarriorsEffect or ManifestDancingDervishesEffect
                || IsSocketedFlameDashGrant(g)
                || g.EffectId == QueensDemandEffect || IsJudgementPayload(g.EffectId)
                || SummonData.Find(g.EffectId) is { Family: "DoedresEffigy" or ItemHarbingerFamily }
                || AuraCatalog.Supported(g.EffectId)
                || GameEvents.GrantedSkillExecutable.For(player).Any(accept => accept(player, g.EffectId))))];
    }

    public static bool IsDashEffect(string? effectId) => effectId is "Dash" or "DashHardMode" or "DashArborix" or "DashArborixHardMode" or "DashRoyale";

    const string QuickstepEffect = "QuickstepHardMode";

    static bool IsDashMovementEffect(string? effectId) => IsDashEffect(effectId) || effectId == QuickstepEffect;
    public static SupportedGem SupportedSkill(Player player, ushort skillId) =>
        ProjectSupportedSkill(player, skillId, BaseSupportedSkill(player, skillId));

    static SupportedGem ProjectSupportedSkill(Player player, ushort skillId, SupportedGem gem)
    {
        if (gem.AppliedCruelty is int applied && CrueltyActivePct(player, skillId) is int pct && pct != applied)
        {
            var stats = new Dictionary<uint, int>(gem.Stats);
            int value = stats.GetValueOrDefault(CrueltyDotStat) + pct - applied;
            if (value == 0) stats.Remove(CrueltyDotStat);
            else stats[CrueltyDotStat] = value;
            gem = gem with { Stats = stats, AppliedCruelty = pct };
        }
        return ApplyCurrentCelestialAttack(player, skillId, ApplyCurrentMasterDistiller(player, skillId,
            ApplyCurrentMomentum(player, skillId, ApplyCurrentIntensity(player, skillId, gem))));
    }

    static SupportedGem BaseSupportedSkill(Player player, ushort skillId)
    {
        var scope = BuildScopeOf(player);
        // Outside the skill build, the skills it left (ActiveSkills) while current: a use reads its skill's state.
        if (scope is not { Building: true } && CurrentActiveSkills(player) is { } current)
        {
            if (!current.Supported.TryGetValue(skillId, out var kept))
                current.Supported[skillId] = kept = SupportedSkillAt(player, skillId, null);
            return kept;
        }
        if (scope is null)
            return SupportedSkillAt(player, skillId, null);
        if (!scope.Building)
        {
            scope.CheckGemInputs(ItemsOf(player), InactiveItems.GetValueOrDefault(CharacterName(player)));
            if (!scope.Supported.TryGetValue(skillId, out var kept))
                scope.Supported[skillId] = kept = ResolveSupportedSkill(player, skillId, null, null);
            return kept;
        }
        // Within one PlayerSkills build each gem's resolution records the stats it reads into the tracker of the gem
        // being built: a resolution shared from another gem's tracker would miss this gem's dependencies.
        var key = (skillId, scope.CurrentTracker);
        if (!scope.BuildSupported.TryGetValue(key, out var gem))
            scope.BuildSupported[key] = gem = ResolveSupportedSkill(player, skillId, null, scope);
        return gem;
    }

    public static SupportedGem SupportedSkillAt(Player player, ushort skillId, GemRequirementSnapshot? requirements) =>
        ResolveSupportedSkill(player, skillId, requirements, null);

    static bool IndependentGemSources => GameHooks.SkillTypes.Any || GameHooks.Supports.Any || GameHooks.SkillStats.Any
        || GameEvents.GemLevelStats.Any;

    static SupportedGem ResolveSupportedSkill(Player player, ushort skillId, GemRequirementSnapshot? requirements,
        SkillBuildScope? build)
    {
        using var leagueScope = new GameEvents.ItemLeagueScope(player);
        using var rawSources = new GemSourceScope(player);
        rawSources.Enter();
        // Mods can change the inputs of the next skill from these callbacks. Resolve them independently.
        if (build is not null && IndependentGemSources) build = null;
        rawSources.Build = build;
        var snapshot = SkillSourcesFor(player, requirements, build);
        var equipment = snapshot.Equipment;
        var inactive = snapshot.Inactive;
        var source = snapshot.Sources.FirstOrDefault(s => s.Id == skillId);
        if (source is null) return new(-1, 1, 0, [], new Dictionary<uint, int>());
        if (source.PassiveGrant is { } passive) return GrantedSupportedSkill(player, passive, source.Id, equipment, inactive);
        if (source.WornGrant is { } itemGrant)
            return WornSupportedSkill(player, itemGrant, equipment, requirements);
        var places = snapshot.Places;
        var selected = (Place: places.Single(p => p.ItemId == source.Identity.Host && p.Socket == source.Identity.Socket),
            Effect: source.Effect);
        // Vaal source/support eligibility must not inherit an earlier equipment notification's cached pools.
        if (requirements is null && SkillsFor(player).VaalBudget(selected.Effect, ItemsFor(player).GemLevel(selected.Place.Gem)) is not null)
            requirements = CurrentGemRequirements(player, equipment);
        var host = equipment.Single(e => e.Item.Id == selected.Place.ItemId).Item.Item;
        var local = ItemModStats.Local(host, ItemsFor(player).Mods);
        (int Level, int Quality) LocalBonus(int socket, Item gem) =>
            SocketedGemBonuses.For(host, socket, gem, ItemsFor(player), SkillsFor(player), local, player.Pools.Level);
        int group = GemSupports.LinkGroup(host, selected.Place.Socket);
        int Quality(int socket, Item gem)
        {
            return gem.Quality + LocalBonus(socket, gem).Quality
                + SocketedGemBonuses.ColourQuality(host.Sockets[socket].Colour, gem, ItemsFor(player), local);
        }
        var candidates = new List<GemSupports.Candidate>();
        int donor = ImbuedDonorSocket(host);
        Item? linkedDonor = null;
        foreach (var p in places.Where(p => p.ItemId == selected.Place.ItemId
            && GemSupports.LinkGroup(host, p.Socket) == group && GemRequirementsUnmetAt(player, p.Gem, requirements) is null))
            if (ItemsFor(player).ByHash(p.Gem.TypeHash) is { } type && ItemsFor(player).Gem(type) is { } gem
                && IsPlayableGemVariant(type, gem, p.Gem.GemVariant)
                && LeagueFor(player).Rules.AllowsGemBase(type.Id))
            {
                var variant = gem.Variants[p.Gem.GemVariant];
                if (gem.IsSupport)
                    foreach (int effect in new[] { variant.Effect, variant.Effect2 }
                        .Where(e => e >= 0 && LeagueFor(player).Rules.AllowsGemEffect(SkillsFor(player).EffectId(e))))
                        candidates.Add(new(effect, EffectiveGemLevel(player, p.Gem, LocalBonus(p.Socket, p.Gem).Level),
                            Quality(p.Socket, p.Gem), p.Socket));
                else if (variant.Effect2 >= 0
                    && Supports.Of(variant.Effect2) is { Support: true, Id: SnipeSupportEffect or GeneralsCrySupportEffect
                        or ArcanistBrandSupportEffect or "SupportIntuitiveLink" or BattlemagesCrySupport or AutomationSupport or AutoexertionSupport or SpellslingerSupport })
                    candidates.Add(new(variant.Effect2, EffectiveGemLevel(player, p.Gem, LocalBonus(p.Socket, p.Gem).Level),
                        Quality(p.Socket, p.Gem), p.Socket));
                if (p.Socket == donor && p.Socket != selected.Place.Socket)
                    linkedDonor = p.Gem;
            }
        candidates.AddRange(Supports.ItemCandidates(host, ItemsFor(player).Mods));
        // The item's imbued support: of the skill gem itself, or of the usable skill gem linked to it.
        if (donor == selected.Place.Socket)
            AddImbuedSupport(player, selected.Place.Gem, selected.Place.Socket, candidates);
        else if (linkedDonor is not null)
            AddImbuedSupport(player, linkedDonor, donor, candidates);
        AddAscendancyItemSupports(player, selected.Place.Row, host, candidates);
        candidates.AddRange(OffhandSupportsForMainHand(player, skillId, selected.Place.ItemId, equipment, places, requirements));
        if (PearlSlotOf(selected.Place.Row) is int pearlSlot)
            candidates.AddRange(PearlSupports(player, skillId, pearlSlot, equipment, requirements?.Inactive ?? inactive));
        var extraTypes = GameHooks.ResolveSkillTypes(player, selected.Place.Gem);
        var supports = ResolveEquippedSupports(player, selected.Effect, ItemsFor(player).GemLevel(selected.Place.Gem),
            candidates, equipment, requirements?.Inactive ?? inactive, sourceIsGem: true, extraTypes);
        supports = GameHooks.ResolveSupports(player, host, supports);
        int Value(uint k) => supports.Sum(s => s.Stats.Where(v => v.Key == k).Sum(v => v.Value));
        // "+1 to Supported <type> Skill Gems" (Awakened supports): active skill gem bonuses apply unconditionally,
        // while typed bonuses require the active skill gem to carry the matching GemTags entry (or any element for elemental).
        var selectedType = ItemsFor(player).ByHash(selected.Place.Gem.TypeHash);
        var selectedGemInfo = selectedType is not null ? ItemsFor(player).Gem(selectedType) : null;
        int selectedVariant = selectedGemInfo is { Variants.Count: > 0 }
            ? selectedGemInfo.Variant(selected.Place.Gem.GemVariant).Index : 0;
        var gemSkills = SkillsFor(player);
        int level = EffectiveGemLevel(player, selected.Place.Gem,
            ResolveSupportedSkillGemLevelBonus(supports, gemSkills, selectedType?.Row ?? -1, selectedVariant)
            + LocalBonus(selected.Place.Socket, selected.Place.Gem).Level);
        int quality = Quality(selected.Place.Socket, selected.Place.Gem) + Value(Stat.SupportedActiveSkillGemQualityPct)
            + GemQualityBonus(player, selected.Place.Gem);
        var own = SkillsFor(player).EffectStats(selected.Effect, level, quality).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        ApplySupportStats(player, own, supports);
        if (own.GetValueOrDefault(Stat.SupportVertexManaCostPlusPctFinal) == 0
            && local.GetValueOrDefault(Stat.LocalDisplaySocketedGemsManaCostMinusPct) is var manaLess and not 0)
            own[Stat.SupportVertexManaCostPlusPctFinal] = ActorScale.Saturate(-(long)manaLess);
        if (gemSkills.IsMovement(selected.Effect)
            && local.GetValueOrDefault(Stat.LocalDisplaySocketedMovementSkillsHaveNoManaCost) != 0)
            own[Stat.NoManaCost] = 1;
        if (local.GetValueOrDefault(Stat.LocalDisplaySpendEnergyShieldForCostsBeforeManaForSocketedSkills) != 0)
            own[Stat.SpendEnergyShieldForCostsBeforeMana] = 1;
        ApplySocketedDamageModifiers(local, own);
        ApplySkillSpecificStats(player, selected.Effect, own);
        // The gem level/quality lookup above has already qualified this player's equipment, including for a skill
        // captured immediately after a gear change.
        ApplyHelmetProjectileEnchant(player, gemSkills.EffectId(selected.Effect), equipment, own,
            () => requirements?.Inactive ?? player.StatSourcesCache?.Inactive
                ?? CurrentGemRequirements(player, equipment).Inactive);
        GameHooks.RunSkillStats(player, skillId, selected.Effect, level, quality, selected.Place.Gem, host, own);
        ApplySocketedGolemEquipment(player, selected.Effect, host, local, own);
        if (local.GetValueOrDefault(Stat.LocalDisplaySocketedSkillsDealDoubleDamage) != 0)
            own[Stat.AlwaysDealDoubleDamage] = 1;
        AddIntensityBaseStats(player, selected.Effect, own);
        int? cruelty = MasteryMechanics.GrantsCruelty(own) ? CrueltyActivePct(player, skillId) : null;
        if (cruelty is int pct and > 0) own[CrueltyDotStat] = own.GetValueOrDefault(CrueltyDotStat) + pct;
        MasteryMechanics.ApplyTaggedSkillStats(player, selected.Effect, own, supports);
        ApplyBloodAndSandMeleeStats(player, selected.Effect, own);
        int? bladestormBaseBleedMore = IsBladestorm(SkillsFor(player).EffectId(selected.Effect))
            && own.GetValueOrDefault(Stat.ActiveSkillBleedingDamagePlusPctFinalInBloodStance) != 0
            ? own.GetValueOrDefault(Stat.ActiveSkillBleedingDamagePlusPctFinal) : null;
        ApplyStanceMeleeBleed(player, selected.Effect, own);
        if (SkillsFor(player).IsAura(selected.Effect, supports.Select(s => s.Effect.Row)))
            own[OwnAuraRestriction.BaseAura] = 1;
        own[OwnAuraRestriction.Aura] = OwnAuraRestriction.IsAura(own) ? 1 : 0;
        MasteryMechanics.ApplyNonCurseAuraDuration(player, selected.Effect, own);
        if (SkillsFor(player).IsAura(selected.Effect) && ItemsFor(player).ByHash(host.TypeHash)?.Class == "Ring"
            && PlainItemSum(host, ItemsFor(player).Mods).GetValueOrDefault(
                Stat.DisableBlessingSkillsAndDisplaySocketedAuraGemsReserveNoMana) != 0)
            own[Stat.BaseSkillNoReservation] = 1;
        return new(selected.Effect, level, quality, supports, own, selected.Place.Gem,
            inactive?.Contains(selected.Place.ItemId) != true
                && GemRequirementsUnmetAt(player, selected.Place.Gem, requirements) is null,
            Host: selected.Place.ItemId, Group: group)
        {
            BladestormBaseBleedMore = bladestormBaseBleedMore,
            AppliedCruelty = cruelty,
            LivingLightningSupports = ResolveLivingLightningSupports(player, supports, candidates, equipment,
                requirements?.Inactive ?? inactive),
        };
    }

    /// <summary>
    /// The one ordered source list used by Actor publication, id assignment, support resolution, admission and restore:
    /// socketed gems, worn-item grants, then passive grants.
    /// </summary>
    // Filter out [DNT]/WIP/hidden placeholder gem variants and out-of-range variant indices restored from saves,
    // while keeping every creatable variant and valid Awakened/Exceptional gems.
    internal static bool IsPlayableGemVariant(ItemCatalog.BaseType type, ItemCatalog.GemType gem, int variantIndex)
    {
        if (variantIndex < 0 || variantIndex >= gem.Variants.Count) return false;
        var variant = gem.Variants[variantIndex];
        if (variant.Creatable) return true;
        return gem.IsAwakened
            && !type.Name.StartsWith('[')
            && !type.Name.StartsWith("WIP", StringComparison.OrdinalIgnoreCase)
            && !variant.Name.StartsWith("[DNT]", StringComparison.OrdinalIgnoreCase);
    }

    // The socket positions and assigned IDs used by one PlayerSkills build. A direct resolution uses fresh inputs.
    internal sealed record SkillSourceSnapshot(IReadOnlyList<(byte Row, InventoryItem Item)> Equipment,
        IReadOnlySet<uint>? Inactive, LeagueRuntime League, IReadOnlyList<PassiveGrantedSkills.Grant> Granted,
        IReadOnlyList<WornGrantedSkills.Grant> Worn, IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> Places,
        IReadOnlyList<PlayerSkillSource> Sources)
    {
        public (ItemCatalog Items, SkillCatalog Skills, long CatalogRevision, long SocketModRevision, long ExtraModRevision) Catalogs;
        public string[] UnavailableBases = [], UnavailableEffects = [];
    }

    static SkillSourceSnapshot SkillSourcesFor(Player player, GemRequirementSnapshot? requirements, SkillBuildScope? build)
    {
        string name = CharacterName(player);
        // The inventory returns the same snapshot until a worn item changes, so its identity is the reuse key.
        var equipment = requirements?.Equipment ?? ItemsOf(player).EquipmentSnapshot();
        var previous = build?.SkillSources is { } kept && ReferenceEquals(kept.Equipment, equipment) ? kept : null;
        var granted = GrantedSkillsOf(player);
        var worn = WornGrantedSkillsOf(player, equipment);
        var inactive = requirements?.Inactive ?? InactiveItems.GetValueOrDefault(name);
        var league = LeagueFor(player);
        var catalog = league.HardMode ? HardModeItems : Items;
        var catalogs = build is null ? default : (catalog, league.HardMode ? HardModeSkills : Skills,
            catalog.Revision, Items.Mods.Revision, GameEvents.ItemExtraMods.Revision);
        var rules = build is null ? GameServer.Modding.LeagueRules.Standard : league.Rules;
        // CharacterStatSources can replace the inactive set with an equal copy while resolving gem levels.
        if (previous is not null && (previous.Inactive is null ? inactive is null : inactive is not null && previous.Inactive.SetEquals(inactive))
            && ReferenceEquals(league, previous.League) && previous.Catalogs == catalogs
            && previous.UnavailableBases.SequenceEqual(rules.UnavailableGemBases)
            && previous.UnavailableEffects.SequenceEqual(rules.UnavailableGemEffects)
            && granted.SequenceEqual(previous.Granted) && worn.SequenceEqual(previous.Worn)) return previous;
        var places = GemRequirementSnapshot.PlacesIn(equipment);
        var sources = SkillSourcesFromPlaces(name, places, inactive, league, granted, worn);
        var snapshot = new SkillSourceSnapshot(equipment, build is null || inactive is null ? inactive : new HashSet<uint>(inactive),
            league, granted, worn, places, sources);
        if (build is not null)
        {
            // Unique items can restrict sockets, and a league can change which gem bases or effects it admits.
            snapshot.Catalogs = catalogs;
            snapshot.UnavailableBases = [.. rules.UnavailableGemBases];
            snapshot.UnavailableEffects = [.. rules.UnavailableGemEffects];
            build.SkillSources = snapshot;
        }
        return snapshot;
    }

    public static IReadOnlyList<PlayerSkillSource> PlayerSkillSourcesAt(string? character,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, IReadOnlySet<uint>? inactive, LeagueRuntime league,
        IReadOnlyList<PassiveGrantedSkills.Grant> granted, IReadOnlyList<WornGrantedSkills.Grant> worn) =>
        SkillSourcesFromPlaces(character, GemRequirementSnapshot.PlacesIn(equipment), inactive, league, granted, worn);

    static IReadOnlyList<PlayerSkillSource> SkillSourcesFromPlaces(string? character,
        IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> places, IReadOnlySet<uint>? inactive, LeagueRuntime league,
        IReadOnlyList<PassiveGrantedSkills.Grant> granted, IReadOnlyList<WornGrantedSkills.Grant> worn)
    {
        string name = string.IsNullOrEmpty(character) ? "Exile" : character;
        var catalog = league.HardMode ? HardModeItems : Items;
        var skills = league.HardMode ? HardModeSkills : Skills;
        var gems = places
            .Where(p => catalog.ByHash(p.Gem.TypeHash) is not { } type
                ? !league.HardMode
                : league.Rules.AllowsGemBase(type.Id)
                    && (catalog.Gem(type) is not { } gemType || IsPlayableGemVariant(type, gemType, p.Gem.GemVariant)))
            .SelectMany(p => catalog.GemEffects(p.Gem)
                .Where(effect => league.Rules.AllowsGemEffect(skills.EffectId(effect)))
                .Select(effect => (Place: p, Effect: effect))).ToList();
        var identities = new List<GemSkillIds.Gem>(gems.Count + worn.Count + granted.Count);
        identities.AddRange(gems.Select(g => new GemSkillIds.Gem(g.Place.ItemId, g.Place.Socket, g.Effect)));
        identities.AddRange(worn.Select(g => new GemSkillIds.Gem(g.Host, g.Socket, g.Effect, GemSkillIds.SourceKind.WornGrant)));
        identities.AddRange(granted.Select(g => new GemSkillIds.Gem(g.Host, 0, g.Effect, GemSkillIds.SourceKind.PassiveGrant)));
        var ids = GemSkillIdsOf.GetOrAdd(name, _ => new GemSkillIds()).Assign(identities, GemSkillIdPool);
        var result = new List<PlayerSkillSource>(identities.Count);
        for (int i = 0; i < identities.Count; i++)
        {
            if (ids[i] is not ushort id) continue;
            if (i < gems.Count)
            {
                var g = gems[i];
                result.Add(new(id, g.Effect, catalog.GemName(g.Place.Gem), catalog.GemLevel(g.Place.Gem),
                    g.Place.Gem.Quality, g.Place.Gem.TypeHash, identities[i], g.Place.Gem, null, null,
                    inactive?.Contains(g.Place.ItemId) != true));
            }
            else if (i < gems.Count + worn.Count)
            {
                var g = worn[i - gems.Count];
                result.Add(new(id, g.Effect, g.EffectId, g.Level, 0, 0, identities[i], null, g, null,
                    inactive?.Contains(g.Host) != true));
            }
            else
            {
                var g = granted[i - gems.Count - worn.Count];
                result.Add(new(id, g.Effect, g.EffectId, g.Level, 0, 0, identities[i], null, null, g, true));
            }
        }
        return result;
    }

    // Stats.dat marks these enchants local to the helmet; they add to every skill the stat belongs to.
    static void ApplyHelmetProjectileEnchant(Player player, string? effectId,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, Dictionary<uint, int> own,
        Func<IReadOnlySet<uint>> inactive)
    {
        uint stat = GatewayProjectileSkillProfiles.IsSpark(effectId) ? Stat.SparkNumOfAdditionalProjectiles
            : IsToxicRain(effectId) ? Stat.ToxicRainNumOfAdditionalProjectiles : 0;
        if (stat != 0
            && equipment.FirstOrDefault(e => e.Row == PlayerInventories.Helmet).Item is { } helmet
            && ItemModStats.LocalValue(helmet.Item, ItemsFor(player).Mods, stat) is int bonus and not 0
            && !inactive().Contains(helmet.Id))
            own[stat] = own.GetValueOrDefault(stat) + bonus;
    }

    static SupportedGem WornSupportedSkill(Player player, WornGrantedSkills.Grant grant,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
        GemRequirementSnapshot? requirements, int? supportTarget = null)
    {
        // The accepted-use path cannot trust the last panel publication: requirements and support eligibility must
        // come from the current equipment/attribute snapshot even when no stat update announced the change.
        requirements ??= CurrentGemRequirements(player, equipment);
        var (hostRow, hostItem) = equipment.Single(e => e.Item.Id == grant.Host);
        var host = hostItem.Item;
        var local = ItemModStats.Local(host, ItemsFor(player).Mods);
        (int Level, int Quality) LocalBonus(int socket, Item gem) =>
            SocketedGemBonuses.For(host, socket, gem, ItemsFor(player), SkillsFor(player), local, player.Pools.Level);
        int Quality(int socket, Item gem)
        {
            return gem.Quality + LocalBonus(socket, gem).Quality
                + SocketedGemBonuses.ColourQuality(host.Sockets[socket].Colour, gem, ItemsFor(player), local);
        }
        var candidates = new List<GemSupports.Candidate>();
        AddAscendancyItemSupports(player, hostRow, host, candidates);
        // Supports socketed in the granting host apply without link groups; an item-granted active is not a gem link.
        int donor = ImbuedDonorSocket(host);
        foreach (var place in GemRequirementSnapshot.PlacesIn(equipment).Where(p => p.ItemId == grant.Host
            && GemRequirementsUnmetAt(player, p.Gem, requirements) is null))
            if (ItemsFor(player).ByHash(place.Gem.TypeHash) is { } type && ItemsFor(player).Gem(type) is { } gem
                && IsPlayableGemVariant(type, gem, place.Gem.GemVariant))
            {
                var variant = gem.Variants[place.Gem.GemVariant];
                if (gem.IsSupport)
                    foreach (int effect in new[] { variant.Effect, variant.Effect2 }.Where(e => e >= 0))
                        candidates.Add(new(effect, EffectiveGemLevel(player, place.Gem, LocalBonus(place.Socket, place.Gem).Level),
                            Quality(place.Socket, place.Gem), place.Socket));
                else if (Supports.Of(variant.Effect2) is { Support: true, Id: ArcanistBrandSupportEffect }
                    && LeagueFor(player).Rules.AllowsGemBase(type.Id)
                    && LeagueFor(player).Rules.AllowsGemEffect(ArcanistBrandSupportEffect))
                    candidates.Add(new(variant.Effect2, EffectiveGemLevel(player, place.Gem, LocalBonus(place.Socket, place.Gem).Level),
                        Quality(place.Socket, place.Gem), place.Socket));
                // The host's imbued skill gem supports its granted skill with its imbued support too.
                if (place.Socket == donor && LeagueFor(player).Rules.AllowsGemBase(type.Id))
                    AddImbuedSupport(player, place.Gem, place.Socket, candidates);
            }
        var itemSupports = Supports.ItemCandidates(host, ItemsFor(player).Mods);
        var skills = SkillsFor(player);
        if (IsSocketedFlameDashGrant(grant))
            candidates.AddRange(itemSupports.Where(candidate => skills.EffectId(candidate.Effect) != "ModSocketedSkillsTriggerGrantedSkill"));
        else candidates.AddRange(itemSupports);
        // This local modifier supports only the skill granted by the weapon, never a gem socketed in it.
        int triggerLevel = local.GetValueOrDefault(Stat.LocalSkillsGrantedByItemAreSupportedByLevelXUniqueTriggerSupport);
        if ((IsSocketedFlameDashGrant(grant) || IsMoonbenderWarp(grant)) && triggerLevel > 0
            && skills.EffectRow(UniqueWeaponTriggerSupport) is int trigger and >= 0)
            candidates.Add(new(trigger, triggerLevel, 0, host.Sockets.Count));
        // Queen's Demand can repeat, but cannot be converted to a proxy or triggered by another skill.
        if (grant.EffectId == QueensDemandEffect)
            candidates.RemoveAll(c => Supports.Of(c.Effect)?.Added.Any(type => type is 25 or 32 or 35 or 36) == true);
        if (grant.EffectId == BloodSacramentEffect)
            candidates.RemoveAll(candidate => Supports.Of(candidate.Effect)?.Added.Contains(25) == true);
        var supports = ResolveEquippedSupports(player, supportTarget ?? grant.Effect, grant.Level, candidates, equipment,
            requirements.Inactive, sourceIsGem: false);
        var own = SkillsFor(player).EffectStats(grant.Effect, grant.Level).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        // The triggered row omits the actor level explicitly listed on the regular Animate Weapon row.
        if (grant.EffectId == JorrhastAnimateWeaponEffect)
            own.TryAdd(Stat.BaseDisplayMinionActorLevel, SkillsFor(player).PlayerLevelReq(grant.Effect, grant.Level));
        ApplySupportStats(player, own, supports);
        ApplySkillSpecificStats(player, grant.Effect, own);
        // Stats.dat ties toxic_rain_num_of_additional_projectiles to toxic_rain_triggered too (Replica Lioneye's Paws).
        ApplyHelmetProjectileEnchant(player, grant.EffectId, equipment, own, () => requirements.Inactive);
        if (grant.EffectId == IcestormEffect) own[Stat.FirestormUseServerEffects] = 1;
        if (grant.EffectId == BreachHandTrapEffect) ApplyBreachHandSocketDamage(host, own);
        AddIntensityBaseStats(player, grant.Effect, own);
        int? cruelty = MasteryMechanics.GrantsCruelty(own) ? CrueltyActivePct(player, 0) : null;
        if (cruelty is int pct and > 0) own[CrueltyDotStat] = own.GetValueOrDefault(CrueltyDotStat) + pct;
        MasteryMechanics.ApplyTaggedSkillStats(player, grant.Effect, own, supports);
        if (SkillsFor(player).IsAura(grant.Effect, supports.Select(s => s.Effect.Row)))
            own[OwnAuraRestriction.BaseAura] = 1;
        own[OwnAuraRestriction.Aura] = OwnAuraRestriction.IsAura(own) ? 1 : 0;
        MasteryMechanics.ApplyNonCurseAuraDuration(player, grant.Effect, own);
        return new(grant.Effect, grant.Level, 0, supports, own,
            RequirementsMet: !requirements.Inactive.Contains(grant.Host), WornGrant: grant)
        {
            AppliedCruelty = cruelty,
            LivingLightningSupports = ResolveLivingLightningSupports(player, supports, candidates, equipment, requirements.Inactive),
        };
    }

    internal static long TotemLivingToken(Player player, double now)
    {
        long token = TokenSeed;
        int count = 0;
        foreach (var totem in player.Totems.Living(now))
        {
            token = TokenMix(token, (uint)totem.Id);
            token = TokenMix(token, (uint)totem.EffectRow);
            count++;
        }
        return TokenMix(token, count);
    }

    internal static long BloodAndSandToken(Player player)
    {
        var owner = player.Auras.Values.FirstOrDefault(a => a.AffectsSelf
            && StanceCatalog.SourceFamily(a.EffectId) == StanceCatalog.BloodAndSand);
        return owner is null ? (player.Stance == StanceCatalog.SandSelection ? -1 : 0)
            : ((long)owner.SkillId << 33) | ((long)(uint)owner.Effect << 1)
              | (StanceCatalog.SelectionOf(owner) == StanceCatalog.BloodSelection ? 1L : 0L);
    }

    /// <summary>Ascendancy and Bloodline stats that support every skill from one equipped item: the Chieftain's body
    /// armour supports and Bitter Lash's Cruelty for the main hand (<paramref name="row"/> is the host's equipment row;
    /// the weapon swap moves the active set into Weapon1).</summary>
    static void AddAscendancyItemSupports(Player player, byte row, Item host, List<GemSupports.Candidate> candidates)
    {
        // The description reads "level 1" for the stat's only value, 1.
        if (row == PlayerInventories.Weapon1)
            Add(Stat.SareshBloodlineMainHandSupportedByCruelty, "SupportCruelty");
        if (ItemsFor(player).ByHash(host.TypeHash)?.Class != "Body Armour") return;
        Add(Stat.ChieftainBodyArmourSupportedByLevelXAncestralCall, "SupportAncestralCall");
        Add(Stat.ChieftainBodyArmourSupportedByLevelXFistOfWar, "SupportFistofWar");

        void Add(uint stat, string id)
        {
            int level = RawGemStat(player, stat);
            if (level > 0 && SkillsFor(player).EffectRow(id) is >= 0 and var effect)
                candidates.Add(new(effect, level, Quality: 0, Socket: host.Sockets.Count));
        }
    }

    static IReadOnlyList<GemSupports.Applied> ResolveEquippedSupports(Player player, int effect, int level,
        List<GemSupports.Candidate> candidates, IReadOnlyList<(byte Row, InventoryItem Item)> equipment,
        IReadOnlySet<uint>? inactive, bool sourceIsGem, IReadOnlyList<int>? extraSkillTypes = null)
    {
        // An empty or inactive main hand attacks with the Unarmed class.
        int? weaponClass = UnarmedClassRow;
        bool allOneHandMelee = false;
        if (candidates.Exists(c => Supports.Of(c.Effect) is { Weapons.Length: > 0 }))
        {
            var catalog = ItemsFor(player);
            foreach (var (row, item) in equipment)
            {
                if (row != PlayerInventories.Weapon1 || inactive?.Contains(item.Id) == true) continue;
                weaponClass = catalog.ByHash(item.Item.TypeHash)?.ClassRow;
                allOneHandMelee = WeaponIdentity.AllOneHandMelee(item.Item, catalog.Mods);
                break;
            }
        }
        // Summon Skeletons turned mage by NumberOfMeleeSkeletonsToSummonAsMageSkeletons summons spellcasters
        // (Summons.cs mage check), whose minion types carry Projectile (2) and Iron Will's allowed types (1, 6)
        // unlike the base effect's. Resolve once, against the mage effect's minion types, so projectile supports
        // and Iron Will apply on every path that resolves supports.
        IReadOnlyList<int>? extraMinionTypes = Supports.Of(effect)?.Id == "SummonSkeletons"
            && PlayerStat(player, Stat.NumberOfMeleeSkeletonsToSummonAsMageSkeletons) > 0
            ? Supports.Of(SkillsFor(player).EffectRow("SummonSkeletonsAltY"))?.MinionTypes : null;
        return Supports.Resolve(effect, candidates, SkillsFor(player), weaponClass, level,
            sourceIsGem, allOneHandMelee, extraSkillTypes, extraMinionTypes);
    }

    static void ApplySocketedDamageModifiers(IReadOnlyDictionary<uint, int> local, Dictionary<uint, int> own)
    {
        // Item mods can also grant a native support that delivers the same effect.
        CopyFallback(Stat.LocalDisplaySocketedGemsElementalDamagePlusPctFinal, Stat.EssenceSupportElementalDamagePlusPctFinal);
        CopyFallback(Stat.LocalDisplaySocketedGemsDamageOverTimePlusPctFinal, Stat.EssenceSupportDamageOverTimePlusPctFinal);
        CopyFallback(Stat.LocalDisplaySocketedGemsDamagePlusPctFinalWhileOnLowLife, Stat.EssenceHysteriaBootsDamagePlusPctFinalWhileOnLowLife);

        void CopyFallback(uint localKey, uint supportKey)
        {
            if (own.GetValueOrDefault(supportKey) == 0 && local.GetValueOrDefault(localKey) is var percent and not 0)
                own[supportKey] = percent;
        }
    }

    static void ApplySupportStats(Player player, Dictionary<uint, int> own, IReadOnlyList<GemSupports.Applied> supports)
    {
        foreach (var support in supports)
            foreach (var (key, value) in support.Stats)
            {
                uint stat = key;
                if (stat is Stat.BaseSpellCastTimeMs or Stat.VirtualBaseSpellCastTimeMs or Stat.HundredTimesCastsPerSecond
                    or Stat.CastingSpell or Stat.BaseLifeCost or Stat.LifeCost or Stat.BaseEsCost or Stat.EsCost or Stat.BaseManaCost or Stat.ManaCost
                    or Stat.BaseManaCostPerMinute or Stat.ManaCostPerMinute) continue;
                own[key] = Stats.Name(stat).EndsWith("_final", StringComparison.Ordinal) && own.TryGetValue(key, out int previous)
                    ? (int)Math.Round(100 * ((1 + previous / 100.0) * (1 + value / 100.0) - 1))
                    : own.GetValueOrDefault(key) + value;
            }
        // Machinations: its "per Keystone" stats count the character's allocated keystones. The chaos gain feeds the
        // plain stats read by damage conversion and resource costs, scoped to this supported skill.
        int? keystones = null;
        foreach (uint stat in new[] { Stat.SkillCostPlusPctPerKeystone, Stat.PhysicalDamagePctToAddAsChaosPerKeystone })
            if (stat is var perKey && own.TryGetValue(perKey, out int per))
            {
                own[perKey] = per * (keystones ??= KeystoneCount(player));
                if (stat == Stat.PhysicalDamagePctToAddAsChaosPerKeystone && own[perKey] != 0
                    && Stat.PhysicalDamagePctToAddAsChaos is var plain)
                    own[plain] = own.GetValueOrDefault(plain) + own[perKey];
                if (stat == Stat.SkillCostPlusPctPerKeystone && Stat.BaseCostPlusPct is var costKey)
                    own[costKey] = own.GetValueOrDefault(costKey) + own[perKey];
            }
        int warcryMana = GolemStat(own, Stat.SupportAutoexertionBaseManaCostOverride);
        if (warcryMana > 0) own[Stat.ManaCost] = own[Stat.BaseManaCost] = warcryMana;
        double costMultiplier = supports.Aggregate(1.0, (v, s) => v * s.CostMultiplier / 100.0);
        if (GolemStat(own, Stat.SkillIsBlessingSkill) != 0 && GolemStat(own, Stat.SupportAuraDurationBaseBuffDuration) > 0)
            foreach (uint instant in new[] { Stat.BaseSkillIsInstant, Stat.SkillIsInstant })
                own[instant] = 0;
        foreach (uint stat in new[] { Stat.ManaCost, Stat.BaseManaCost, Stat.LifeCost, Stat.BaseLifeCost, Stat.EsCost, Stat.BaseEsCost,
            Stat.ManaCostPerMinute, Stat.BaseManaCostPerMinute, Stat.BaseManaCostPctPerMinute, Stat.BaseRageCost, Stat.TotalBaseRageCost })
            if (stat is var k && own.TryGetValue(k, out int cost)) own[k] = (int)Math.Floor(cost * costMultiplier);
    }

    // The Squire ("Socketed Support Gems can also Support Skills from your Main Hand"): every support gem in an active
    // off-hand with that mod also supports the gems in the main hand, linked or not. Off-hand sockets are numbered from
    // OffhandSocketBase so they never collide with the main hand's own sockets.
    public const uint OffhandSupportsMainHandStat = Stat.SupportGemsSocketedInOffHandAlsoSupportMainHandSkills;
    public const int OffhandSocketBase = 100;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, ushort), string> OffhandSupportLog = new();

    static List<GemSupports.Candidate> OffhandSupportsForMainHand(Player player, ushort skillId, uint selectedItem,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, IReadOnlyList<(byte Row, uint ItemId, int Socket, Item Gem)> places,
        GemRequirementSnapshot? requirements)
    {
        var result = new List<GemSupports.Candidate>();
        if (equipment.FirstOrDefault(e => e.Row == PlayerInventories.Weapon1).Item?.Id != selectedItem
            || equipment.FirstOrDefault(e => e.Row == PlayerInventories.Offhand1).Item is not { } offhand
            || !HasModStat(player, offhand.Item, OffhandSupportsMainHandStat)
            || (requirements is not null ? requirements.Inactive.Contains(offhand.Id) : IsInactive(player, offhand.Id)))
            return result;
        var local = ItemModStats.Local(offhand.Item, ItemsFor(player).Mods);
        foreach (var p in places.Where(p => p.ItemId == offhand.Id && GemRequirementsUnmetAt(player, p.Gem, requirements) is null))
            if (ItemsFor(player).ByHash(p.Gem.TypeHash) is { } type && ItemsFor(player).Gem(type) is { IsSupport: true } gem
                && IsPlayableGemVariant(type, gem, p.Gem.GemVariant))
            {
                var bonus = SocketedGemBonuses.For(offhand.Item, p.Socket, p.Gem, ItemsFor(player), SkillsFor(player), local, player.Pools.Level);
                int quality = p.Gem.Quality + bonus.Quality
                    + (gem.Colour is >= 1 and <= 3 && (int)offhand.Item.Sockets[p.Socket].Colour == gem.Colour ? 10 : 0);
                var variant = gem.Variants[p.Gem.GemVariant];
                foreach (int effect in new[] { variant.Effect, variant.Effect2 }.Where(e => e >= 0))
                    result.Add(new(effect, EffectiveGemLevel(player, p.Gem, bonus.Level), quality, OffhandSocketBase + p.Socket));
            }
        string summary = string.Join(", ", result.Select(c => $"{Supports.Of(c.Effect)?.Id} L{c.Level} Q{c.Quality}"));
        if (OffhandSupportLog.TryGetValue((CharacterName(player), skillId), out var last) is false || last != summary)
        {
            OffhandSupportLog[(CharacterName(player), skillId)] = summary;
            Console.WriteLine($"[gateway] {CharacterName(player)}: off-hand {offhand.Id} supports main-hand skill {skillId}: {(summary.Length > 0 ? summary : "none")}");
        }
        return result;
    }

    // Pearl of Tsoatha (UniquePearlSupportOne/Two): each mod rolls a slot (1 Helmet, 2 Gloves, 3 Boots, 4 skills granted
    // by the Passive Tree, per the client's stat description), an IndexableNonActiveSupportGems Index and a level. Every
    // worn, active Pearl supports the skills of its rolled slot; duplicate supports resolve as usual. Candidates use
    // sockets from PearlSocketBase so they never collide with gem or off-hand sockets.
    public const int PearlSocketBase = 200, PearlPassiveTree = 4;

    /// <summary>Where an imbued support stands among a skill's candidates: past the off-hand and Pearl ones, one per socket.</summary>
    public const int ImbuedSocketBase = 300;

    /// <summary>The level an imbued support supports at. ESTIMATED: Path of Building writes a 3.28 (Mirage) imbued support as a
    /// level 1, quality 0 gem.</summary>
    public const int ImbuedSupportLevel = 1;

    /// <summary>A skill gem's imbued support (<see cref="Item.SupportGemIndex"/>, an IndexableSupportGems index; the client
    /// draws it on the gem). It supports the gem it is imbued into and, as in 3.28, every other skill linked to it in the same
    /// item, and a skill the item grants, at <see cref="ImbuedSupportLevel"/> (the callers pick the gems). Imbuing ended with
    /// its league, but an imbued gem keeps its support. A row can name
    /// two support effects (Hextouch, the Cast on/while triggers, Guardian's Blessing); both apply. Only an active skill gem
    /// is supported, and only by effects its league allows. A support that grants a skill (Impending Doom's Doom Blast,
    /// Predator, Shockwave, Flamewood, Windburst...) supports nothing: 3.28 never imbued one (poewiki Imbued gem: "Imbued
    /// gems cannot roll hybrid support gems"), and its companion skill would have no gem to come from.</summary>
    static void AddImbuedSupport(Player player, Item gem, int socket, List<GemSupports.Candidate> candidates)
    {
        if (gem.SupportGemIndex == 0 || ItemsFor(player).ByHash(gem.TypeHash) is not { } type
            || ItemsFor(player).Gem(type) is not { IsSupport: false }) return;
        var effects = Supports.RandomSupportEffects(gem.SupportGemIndex);
        if (effects.Any(effect => Supports.Of(effect) is not { Support: true })) return;
        foreach (int effect in effects)
            if (LeagueFor(player).Rules.AllowsGemEffect(SkillsFor(player).EffectId(effect)))
                candidates.Add(new(effect, ImbuedSupportLevel, 0, ImbuedSocketBase + socket));
    }
    /// <summary>The socket whose gem lends the item its imbued support: the first holding an imbued gem, or -1. An item takes
    /// one such gem (ClientStrings SocketErrorAlreadyContainsGemWithBuiltInSupport, enforced when socketing), but a save
    /// restores its sockets one by one; a host restored with more keeps them all, and only this one supports.</summary>
    static int ImbuedDonorSocket(Item host)
    {
        for (int i = 0; i < host.Sockets.Count; i++)
            if (host.Sockets[i].Gem is { SupportGemIndex: > 0 }) return i;
        return -1;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, ushort), string> PearlSupportLog = new();
    static readonly (uint Slot, uint Index, uint Level)[] PearlRolls =
    [
        (Stat.LocalPearlRandomSupportGem1SlotIndex, Stat.LocalPearlRandomSupportGem1Index, Stat.LocalPearlRandomSupportGem1Level),
        (Stat.LocalPearlRandomSupportGem2SlotIndex, Stat.LocalPearlRandomSupportGem2Index, Stat.LocalPearlRandomSupportGem2Level),
    ];

    static int? PearlSlotOf(byte row) => row switch
    {
        PlayerInventories.Helmet => 1,
        PlayerInventories.Gloves => 2,
        PlayerInventories.Boots => 3,
        _ => null,
    };

    static IReadOnlyList<GemSupports.Candidate> PearlSupports(Player player, ushort skillId, int slot,
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, IReadOnlySet<uint>? inactive)
    {
        List<GemSupports.Candidate>? result = null;
        var mods = ItemsFor(player).Mods;
        foreach (var (row, worn) in equipment)
        {
            if (row is not (PlayerInventories.Ring1 or PlayerInventories.Ring2 or PlayerInventories.Ring3)
                || inactive?.Contains(worn.Id) == true)
                continue;
            for (int n = 0; n < PearlRolls.Length; n++)
            {
                var (slotKey, indexKey, levelKey) = PearlRolls[n];
                if (ItemModStats.LocalValue(worn.Item, mods, slotKey) != slot) continue;
                int level = ItemModStats.LocalValue(worn.Item, mods, levelKey);
                if (level <= 0) continue;
                var effects = Supports.NonActiveSupportEffects(ItemModStats.LocalValue(worn.Item, mods, indexKey));
                if (effects.Count == 0) continue;
                int ringOffset = row switch
                {
                    PlayerInventories.Ring2 => 2,
                    PlayerInventories.Ring3 => 4,
                    _ => 0,
                };
                int socket = PearlSocketBase + ringOffset + n + 1;
                result ??= [];
                for (int i = 0; i < effects.Count; i++)
                    result.Add(new(effects[i], level, 0, socket));
            }
        }
        var key = (CharacterName(player), skillId);
        if (result is null)
        {
            if (PearlSupportLog.TryRemove(key, out _))
                Console.WriteLine($"[gateway] {key.Item1}: Pearl of Tsoatha slot {slot} supports skill {skillId}: none");
            return [];
        }
        string summary = string.Join(", ", result.Select(c => $"{Supports.Of(c.Effect)?.Id} L{c.Level}"));
        if (PearlSupportLog.TryGetValue(key, out var last) is false || last != summary)
        {
            PearlSupportLog[key] = summary;
            Console.WriteLine($"[gateway] {key.Item1}: Pearl of Tsoatha slot {slot} supports skill {skillId}: {summary}");
        }
        return result;
    }

    internal static PlayerSkillSource? SupportCompanionSourceLocked(Player player, SupportedGem parent,
        GemSupports.Applied support, string effectId, string hungryLoopSupport)
    {
        uint host = parent.WornGrant?.Host ?? parent.Host;
        int socket = support.Gem.Socket;
        if (socket >= PearlSocketBase) return null;
        if (socket >= OffhandSocketBase)
        {
            var offhand = ItemsOf(player).EquipmentSnapshot().FirstOrDefault(item => item.Row == PlayerInventories.Offhand1).Item;
            if (offhand is null) return null;
            host = offhand.Id;
            socket -= OffhandSocketBase;
        }
        var skills = SkillsFor(player);
        PlayerSkillSource? first = null;
        foreach (var source in PlayerSkillSourcesLocked(player))
        {
            if (!(source.Active && source.Identity.Host == host
                && skills.EffectId(source.Effect) == effectId
                && (source.Identity.Socket == socket
                    || support.Gem.ItemModifierId is { } modifier && source.WornGrant?.ModId == modifier
                    || source.WornGrant?.ModId == hungryLoopSupport && source.Level == support.Gem.Level)))
                continue;
            if (source.Level == support.Gem.Level) return source;
            first ??= source;
        }
        return first;
    }

    static bool HasModStat(Player player, Item item, uint stat)
    {
        var mods = ItemsFor(player).Mods;
        foreach (var m in ItemModStats.AllMods(item))
            if (mods.ByHash(m.Hash) is { } row)
                for (int i = 0; i < row.Stats.Count; i++)
                    if (row.Stats[i].Id == stat) return true;
        return false;
    }

    /// <summary>The skill's final stats (the player's with its own laid over), not to be changed: kept with the skills
    /// (ActiveSkills) by skill and Blood Charge cost, the stats its use reads (cost, area, speed).</summary>
    public static IReadOnlyDictionary<uint, int> SupportedStats(Player player, ushort skillId)
    {
        if (BuildScopeOf(player) is not { Building: true } && CurrentActiveSkills(player) is { } current)
        {
            return current.SkillGraphOf(player, skillId, SupportedSkill(player, skillId)).Stats;
        }
        return SupportedStatsNow(player, skillId);
    }

    static IReadOnlyDictionary<uint, int> SupportedStatsNow(Player player, ushort skillId)
    {
        if (BuildScopeOf(player) is { Building: true, CurrentTracker: { } tracker, FinalDictionary: { } final } scope)
        {
            if (scope.CachedSupportedStats.Stats is { } cached && scope.CachedSupportedStats.SkillId == skillId
                && ReferenceEquals(scope.CachedSupportedStats.Tracker, tracker))
                return cached;
            var tracked = new SkillStatMap(final, tracker);
            FillSupportedStats(player, skillId, tracked, tracked.Set, tracked.GetValueOrDefault);
            scope.CachedSupportedStats = (skillId, tracker, tracked);
            return tracked;
        }
        var playerStats = FinalPlayerStats(player).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        FillSupportedStats(player, skillId, playerStats, (key, value) => playerStats[key] = value,
            playerStats.GetValueOrDefault);
        return playerStats;
    }

    static SkillStatMap SupportedStatsMap(Player player, ushort skillId, SkillStatTracker tracker)
    {
        IReadOnlyDictionary<uint, int> final = BuildScopeOf(player) is { Building: true, FinalDictionary: { } dictionary }
            ? dictionary
            : FinalPlayerStats(player).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        var stats = new SkillStatMap(final, tracker);
        FillSupportedStats(player, skillId, stats, stats.Set, stats.GetValueOrDefault);
        return stats;
    }

    // The player's current final stats with a kept skill's own laid over, for an effect that outlives its gem's socket.
    static Dictionary<uint, int> SupportedStatsWith(Player player, SupportedGem source)
    {
        var stats = CurrentActiveSkills(player) is { } current
            ? new Dictionary<uint, int>(FinalPlayerStatMap(player, current))
            : FinalPlayerStats(player).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        FillSupportedStats(player, source, stats, (key, value) => stats[key] = value, stats.GetValueOrDefault);
        return stats;
    }

    static void FillSupportedStats(Player player, ushort skillId, IReadOnlyDictionary<uint, int> stats,
        Action<uint, int> set, Func<uint, int> get) =>
        FillSupportedStats(player, SupportedSkill(player, skillId), stats, set, get);

    static void FillSupportedStats(Player player, SupportedGem skill, IReadOnlyDictionary<uint, int> stats,
        Action<uint, int> set, Func<uint, int> get)
    {
        var skills = SkillsFor(player);
        var scope = SkillCostScopeFor(skills, skill);
        var costStats = WithResourcePoolCosts(player, skill, WithBlessingCost(player, skill), ManaCostPool(player, skill),
            AdditionalLifeCostPercent(scope, stats, skill.Stats));
        bool? shocked = LightningCostShock(player, scope, stats, costStats);
        MergeSkillStatsInto(get, set, costStats, skills.IsChannelled(skill.Effect), SkillCostMore(player, skill.Stats), scope, shocked);
        if (get(Stat.HasSoulGainPrevention) != 0)
        {
            int bonus = get(Stat.DamagePlusPctWithNonVaalSkillsDuringSoulGainPrevention);
            if (bonus != 0 && !skills.HasType(skill.Effect, "Vaal") && skills.VaalBudget(skill.Effect, skill.Level) is null)
                set(Stat.DamagePlusPct, ActorScale.Saturate((long)get(Stat.DamagePlusPct) + bonus));
        }
    }

    // Frostmage is a variant of Archmage. Support resolution keeps only one member of that family.
    static int ManaCostPool(Player player, SupportedGem skill)
    {
        if (skill.Stats.GetValueOrDefault(Stat.FrostmageCostEqualsPctReservedMana) > 0)
            return SkillDynamic.RecordInt(SkillDynamicKey.ReservedMana, ReservedMana(player));
        return skill.Stats.GetValueOrDefault(Stat.ManaweaveCostEqualsPctUnreservedMana) > 0
            ? SkillDynamic.RecordInt(SkillDynamicKey.UnreservedMana, UnreservedMana(player)) : -1;
    }

    static int AdditionalLifeCostPercent(SkillCostScope scope, IReadOnlyDictionary<uint, int> character,
        IReadOnlyDictionary<uint, int> own)
    {
        long percent = (scope & SkillCostScope.Spell) != 0 ? character.GetValueOrDefault(Stat.SpellBaseLifeCostPct) : 0;
        if ((scope & SkillCostScope.Warcry) != 0)
            percent += Math.Max(0, (long)character.GetValueOrDefault(Stat.WarcriesCostPctOfLife)
                + own.GetValueOrDefault(Stat.WarcriesCostPctOfLife));
        return ActorScale.Saturate(percent);
    }

    // Native percentage costs use maximum resources, before reservations.
    static IReadOnlyDictionary<uint, int> WithResourcePoolCosts(Player player, SupportedGem skill,
        IReadOnlyDictionary<uint, int> own, int manaPool, int extraLifePercent)
    {
        long lifePercent = (long)own.GetValueOrDefault(Stat.BaseLifeCostPct) + extraLifePercent;
        var manaCosts = WithManaPoolCost(player, skill, own, manaPool);
        if (lifePercent <= 0) return manaCosts;
        int flatLife = 0;
        foreach (var (key, value) in SkillsFor(player).EffectStats(skill.Effect, skill.Level, skill.Quality))
            if (key == Stat.LifeCost) { flatLife = value; break; }
        decimal nativeLife = flatLife + player.Pools.Life * (decimal)lifePercent / 100m;
        decimal factor = skill.Supports.Aggregate(1m, (value, support) => value * support.CostMultiplier / 100m);
        int cost = (int)Math.Clamp(decimal.Floor(nativeLife * factor), 0, int.MaxValue);
        return new Dictionary<uint, int>(manaCosts) { [Stat.BaseLifeCost] = cost, [Stat.LifeCost] = cost };
    }

    static IReadOnlyDictionary<uint, int> WithManaPoolCost(Player player, SupportedGem skill,
        IReadOnlyDictionary<uint, int> own, int pool)
    {
        int nativePercent = own.GetValueOrDefault(Stat.BaseManaCostPct);
        if (pool < 0 && nativePercent <= 0) return own;
        int percent = Math.Max(own.GetValueOrDefault(Stat.ManaweaveCostEqualsPctUnreservedMana),
            own.GetValueOrDefault(Stat.FrostmageCostEqualsPctReservedMana));
        decimal native = ManaCost(Stats, SkillsFor(player), skill.Effect, skill.Level, skill.Quality)
            + player.Pools.Mana * (decimal)nativePercent / 100m;
        decimal factor = skill.Supports.Aggregate(1m, (value, support) => value * support.CostMultiplier / 100m);
        // The added base cost and the gem's own base are charged by the same support multipliers, with one floor.
        int cost = (int)Math.Clamp(decimal.Floor((native + Math.Max(0, pool) * (decimal)percent / 100m) * factor), 0, int.MaxValue);
        return new Dictionary<uint, int>(own) { [Stat.BaseManaCost] = cost, [Stat.ManaCost] = cost };
    }

    [Flags]
    enum SkillCostScope { None = 0, Spell = 1, Curse = 2, Spectre = 4, Minion = 8, Trap = 16, Mark = 32, Lightning = 64, Mine = 128, Attack = 256, Retaliation = 512, Warcry = 1024, TotemAura = 2048, Movement = 4096 }

    static SkillCostScope SkillCostScopeFor(SkillCatalog skills, SupportedGem skill)
    {
        var placed = PlacedKind(skill);
        return (skills.IsSpell(skill.Effect) ? SkillCostScope.Spell : SkillCostScope.None)
            | (skills.IsAttack(skill.Effect) ? SkillCostScope.Attack : SkillCostScope.None)
            | (skills.IsMovement(skill.Effect) ? SkillCostScope.Movement : SkillCostScope.None)
            | (skills.HasType(skill.Effect, "AppliesCurse") ? SkillCostScope.Curse : SkillCostScope.None)
            | (skills.HasType(skill.Effect, "Mark") ? SkillCostScope.Mark : SkillCostScope.None)
            | (skills.IsRetaliation(skill.Effect) ? SkillCostScope.Retaliation : SkillCostScope.None)
            | (skills.IsWarcry(skill.Effect) ? SkillCostScope.Warcry : SkillCostScope.None)
            | ((skill.Stats.GetValueOrDefault(Stat.IsTotem) != 0 || skills.HasType(skill.Effect, TotemSkillType))
                && (skills.IsAura(skill.Effect) || OwnAuraRestriction.IsAura(skill.Stats))
                ? SkillCostScope.TotemAura : SkillCostScope.None)
            | (skills.EffectId(skill.Effect) is "RaiseSpectre" or "RaiseSpectreAltX" ? SkillCostScope.Spectre : SkillCostScope.None)
            | (skills.HasType(skill.Effect, "Minion") ? SkillCostScope.Minion : SkillCostScope.None)
            | (placed.Trap ? SkillCostScope.Trap : SkillCostScope.None)
            | (placed.Mine ? SkillCostScope.Mine : SkillCostScope.None)
            | (skills.HasType(skill.Effect, "Lightning") ? SkillCostScope.Lightning : SkillCostScope.None);
    }

    static double SkillCostMore(Player player, IReadOnlyDictionary<uint, int> own)
    {
        int Get(uint key) => own.GetValueOrDefault(key);
        if (!BloodCharges.Uses(Get)) return 1;
        int bloodCharges = SkillDynamic.RecordInt(SkillDynamicKey.BloodCharges, player.BloodCharges);
        return BloodCharges.More(Get(BloodCharges.CostPerCharge), bloodCharges);
    }

    static bool? LightningCostShock(Player player, SkillCostScope scope, IReadOnlyDictionary<uint, int> character,
        IReadOnlyDictionary<uint, int> skill) => (scope & SkillCostScope.Lightning) != 0
        && (long)character.GetValueOrDefault(Stat.LightningSkillManaCostPlusPctFinalWhileShocked)
            + skill.GetValueOrDefault(Stat.LightningSkillManaCostPlusPctFinalWhileShocked) != 0
        ? ShockedForSkillCost(player) : null;

    static bool ShockedForSkillCost(Player player)
    {
        bool shocked = player.ElementalAilments.Magnitude(PlayerElementalAilments.Kind.Shock, ProjectileWorldTime(player)) > 0;
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.RecordBool(SkillDynamicKey.ShockForCost, shocked);
        return shocked;
    }

    static double ScopedManaCostMore(double more, bool lightning, Func<uint, int> read, bool? shocked = null) =>
        lightning && (shocked ?? (read(Stat.IsShocked) != 0))
            ? more * Math.Max(0, 1 + read(Stat.LightningSkillManaCostPlusPctFinalWhileShocked) / 100d)
            : more;

    static double ScopedManaCostMore(Player player, double more, bool lightning, Func<uint, int> read) =>
        ScopedManaCostMore(more, lightning, read, lightning
            && read(Stat.LightningSkillManaCostPlusPctFinalWhileShocked) != 0 && ShockedForSkillCost(player));

    static int LowLifeSkillCost(int cost, int lowLifeCost) =>
        (int)Math.Clamp((long)cost * Math.Max(0L, 100L + lowLifeCost) / 100, 0, int.MaxValue);

    // Generosity: the increased effect a support gives the aura it supports, and whether the aura may affect the player
    // ("Supported Auras do not affect you", aura_cannot_affect_self).
    public static (int EffectPct, bool AffectsSelf) AuraSupport(Player player, ushort skillId) =>
        AuraSupport(SupportedSkill(player, skillId));

    internal static (int EffectPct, bool AffectsSelf) AuraSupport(SupportedGem gem)
    {
        var stats = gem.Stats;
        int Stat(uint key) => stats.GetValueOrDefault(key);
        bool affectsSelf = Stat(global::Stat.AuraCannotAffectSelf) == 0 && Stat(global::Stat.HeraldNoBuffEffect) == 0;
        return (Stat(global::Stat.NonCurseAuraEffectPlusPct) + Stat(global::Stat.AuraEffectPlusPct), affectsSelf);
    }

    public static Dictionary<uint, int> MergeSkillStats(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own,
        bool? channelled = null, double costMore = 1) =>
        MergeSkillStats(player, own, channelled, costMore, SkillCostScope.None);

    static Dictionary<uint, int> MergeSkillStats(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int> own,
        bool? channelled, double costMore, SkillCostScope scope, bool? shocked = null)
    {
        var result = new Dictionary<uint, int>(player);
        MergeSkillStatsInto(result.GetValueOrDefault, (key, value) => result[key] = value, own, channelled, costMore, scope, shocked);
        return result;
    }

    /// <summary>A skill's own stats over the player's: <paramref name="read"/> gives a stat as merged so far (the player's
    /// until the skill's wrote it), <paramref name="write"/> sets one. Only the skill's own stats and its costs are written.</summary>
    public static void MergeSkillStatsInto(Func<uint, int> read, Action<uint, int> write, IReadOnlyDictionary<uint, int> own,
        bool? channelled = null, double costMore = 1) =>
        MergeSkillStatsInto(read, write, own, channelled, costMore, SkillCostScope.None);

    static void MergeSkillStatsInto(Func<uint, int> read, Action<uint, int> write, IReadOnlyDictionary<uint, int> own,
        bool? channelled, double costMore, SkillCostScope scope, bool? shocked = null)
    {
        foreach (var (key, value) in own)
        {
            uint stat = key;
            string name = Stats.Name(key);
            bool replace = stat is Stat.BaseLifeCost or Stat.LifeCost or Stat.BaseEsCost or Stat.EsCost or Stat.ManaCost or Stat.BaseManaCost
                or Stat.CastingSpell or Stat.VirtualBaseSpellCastTimeMs
                or Stat.BaseSpellCastTimeMs or Stat.HundredTimesCastsPerSecond || name.Contains("_base_", StringComparison.Ordinal)
                && (name.StartsWith("spell_minimum", StringComparison.Ordinal) || name.StartsWith("spell_maximum", StringComparison.Ordinal));
            write(key, replace ? value : ArcaneMight.IsGrant(key)
                ? ArcaneMight.Combine(key, read(key), value) : read(key) + value);
        }
        if ((scope & SkillCostScope.Trap) != 0 && read(Stat.TrapThrowSkillsHaveBloodMagic) > 0)
            write(Stat.SkillCostLifeInsteadOfMana, 1);
        if ((scope & SkillCostScope.Curse) != 0 && read(Stat.CurseSkillsCostLifeInsteadOfMana) > 0)
            write(Stat.SkillCostLifeInsteadOfMana, 1);
        if ((scope & SkillCostScope.Attack) != 0 && read(Stat.AttacksUseLifeInPlaceOfMana) != 0)
            write(Stat.SkillCostLifeInsteadOfMana, 1);
        if (((scope & SkillCostScope.Attack) != 0 && read(Stat.AttacksDoNotCostMana) != 0)
            || ((scope & SkillCostScope.Movement) != 0 && read(Stat.MovementSkillsCostNoMana) != 0))
            write(Stat.NoManaCost, 1);
        if ((scope & SkillCostScope.TotemAura) != 0 && read(Stat.ManaCostPlusPctOnTotemifiedAuraSkills) is int auraCost and not 0)
            write(Stat.BaseCostPlusPct, ActorScale.Saturate((long)read(Stat.BaseCostPlusPct) + auraCost));
        long conditionalEfficiency = ((scope & SkillCostScope.Spell) != 0 ? (long)read(Stat.BaseSpellManaCostEfficiencyPlusPct) : 0)
            + ((scope & SkillCostScope.Curse) != 0 ? read(Stat.BaseManaCostEfficiencyPlusPctOfCurseSkills) : 0)
            + ((scope & SkillCostScope.Mark) != 0 ? read(Stat.BaseManaCostEfficiencyPlusPctOfMarkSkills) : 0)
            + ((scope & SkillCostScope.Minion) != 0 ? read(Stat.BaseManaCostEfficiencyPlusPctOfMinionSkills) : 0)
            + ((scope & SkillCostScope.Retaliation) != 0 ? read(Stat.BaseManaCostEfficiencyPlusPctOfRetaliationSkills) : 0)
            + ((scope & (SkillCostScope.Trap | SkillCostScope.Mine)) != 0 ? read(Stat.BaseManaCostEfficiencyPlusPctOfTrapAndMineSkills) : 0);
        if (conditionalEfficiency != 0)
            write(ItemChargeCosts.ManaEfficiency, ActorScale.Saturate(read(ItemChargeCosts.ManaEfficiency) + conditionalEfficiency));
        long conditionalSkillEfficiency = ((scope & SkillCostScope.Attack) != 0 ? (long)read(Stat.BaseAttackSkillCostEfficiencyPlusPct) : 0)
            + ((scope & SkillCostScope.Spell) != 0 ? read(Stat.BaseSpellSkillCostEfficiencyPlusPct) : 0)
            + ((scope & SkillCostScope.Retaliation) != 0 ? read(Stat.BaseCostEfficiencyPlusPctOfRetaliationSkills) : 0);
        if (conditionalSkillEfficiency != 0)
            write(Stat.BaseSkillCostEfficiencyPlusPct,
                ActorScale.Saturate(read(Stat.BaseSkillCostEfficiencyPlusPct) + conditionalSkillEfficiency));
        // Sanguine Bargain (Reclaimed Malevolence): "Attack Skills cost Life instead of Mana". Set before cost scaling
        // so Life cost efficiency and final Life cost multipliers apply instead of Mana ones.
        if ((scope & SkillCostScope.Attack) != 0 && read(Stat.ReclaimedMalevolenceNotableAbyssMurderous) != 0)
            write(Stat.SkillCostLifeInsteadOfMana, 1);
        if (Stat.ManaCost is var mana && own.TryGetValue(mana, out int baseCost))
        {
            // Split payments and Focused Channelling recalculate from these merged inputs.
            long scopedCost = ((scope & SkillCostScope.Spectre) != 0 ? (long)read(Stat.RaiseSpectreManaCostPlusPct) : 0)
                + ((scope & SkillCostScope.Minion) != 0 ? read(Stat.MinionSkillManaCostPlusPct) : 0)
                + ((scope & SkillCostScope.Attack) != 0 ? read(Stat.AttackManaCostPlusPct) : 0)
                + ((scope & SkillCostScope.Movement) != 0 ? read(Stat.MovementSkillsManaCostPlusPct) : 0)
                + ((scope & SkillCostScope.Mark) != 0 ? read(Stat.MarkSkillManaCostPlusPct) : 0);
            if (scopedCost != 0)
                write(Stat.ManaCostPlusPct, ActorScale.Saturate(read(Stat.ManaCostPlusPct) + scopedCost));
            double manaMore = ScopedManaCostMore(costMore, (scope & SkillCostScope.Lightning) != 0, read, shocked);
            write(mana, ManaRecoveryRules.Cost(baseCost, read, channelled, manaMore));
        }
        // "Socketed Movement Skills Cost no Mana": the item's support grants no_mana_cost to the skills it supports.
        if (own.GetValueOrDefault(Stat.NoManaCost) != 0) write(Stat.ManaCost, 0);
        long nativeLife = own.GetValueOrDefault(Stat.LifeCost);
        int additiveLife = read(Stat.BaseSkillGainLifeCostPctOfManaCost);
        if (additiveLife > 0 && !ManaRecoveryRules.ConvertsManaToLife(read))
            nativeLife += (long)Math.Max(0, own.GetValueOrDefault(Stat.ManaCost)) * additiveLife / 100;
        if (nativeLife != 0 || own.ContainsKey(Stat.LifeCost))
            write(Stat.LifeCost, ManaRecoveryRules.LifeCost(nativeLife, read));
        // An Energy Shield cost: the skill's own (CostTypes 2) plus "Skills gain a Base Energy Shield Cost equal to X% of
        // Base Mana Cost" (Replica Covenant), taken from the supported base mana cost, then the increased cost of skills.
        if (Stat.EsCost is var esKey)
        {
            long baseEs = own.GetValueOrDefault(esKey);
            int gain = read(Stat.BaseSkillGainEsCostPctOfManaCost);
            if (gain > 0 && Stat.ManaCost is var manaKey && own.TryGetValue(manaKey, out int baseMana))
                baseEs += (long)Math.Floor(Math.Max(0, baseMana) * gain / 100.0);
            if (baseEs > 0)
                write(esKey, ManaRecoveryRules.EnergyShieldCost(baseEs, read));
        }
    }

    public static double SupportedAttackSeconds(Player player, ushort skillId) => SupportedAttackSecondsFor(player, skillId, null);

    // Multistrike: "Supported Skills Repeat an additional X times" (base_melee_attack_repeat_count). The repeats are
    // swings of one paid use, one full attack time apart. Each repeat's more damage is relative to the initial hit.
    public static int MeleeAttackRepeats(Player player, ushort skillId)
    {
        var gem = SupportedSkill(player, skillId);
        var skills = SkillsFor(player);
        return skills.IsMelee(gem.Effect) ? AttackRepeatCount(skills, gem, CharacterPlayerStats(player)) : 0;
    }

    // Fatal Flourish ("Non-Travel Attack Skills Repeat an additional Time") repeats a ranged attack too: the bow base
    // (0x141b6eb70) reads attack_repeat_count as the melee one does. Only the attacks ScheduleGemProjectile repeats
    // count; Barrage's sequential shots and the rain, totem, trap and mine uses keep their own releases.
    // shortcut: those uses are non-travel attacks too, so retail probably repeats them; they keep one use until their own
    // release paths repeat (check Barrage and Rain of Arrows live with Fatal Flourish).
    public static int RangedAttackRepeats(Player player, ushort skillId)
    {
        var playerStats = CharacterPlayerStats(player);
        if (playerStats.GetValueOrDefault(Stat.NonTravelAttackSkillRepeatCount) <= 0
            && playerStats.GetValueOrDefault(Stat.SkillRepeatCount) <= 0
            && SelfAttackRepeats(playerStats) == 0) return 0;
        var gem = SupportedSkill(player, skillId);
        var skills = SkillsFor(player);
        return skills.IsMelee(gem.Effect) ? 0 : AttackRepeatCount(skills, gem, playerStats);
    }

    /// <summary>The repeat count shared by the paid attack and its published skill record.</summary>
    public static int AttackRepeats(Player player, ushort skillId) =>
        AttackRepeatCount(SkillsFor(player), SupportedSkill(player, skillId), CharacterPlayerStats(player));

    static int SelfAttackRepeats(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.DisableAttackRepeats) != 0 || stats.GetValueOrDefault(Stat.DisableSkillRepeats) != 0
            ? 0 : Math.Clamp(stats.GetValueOrDefault(Stat.AttacksYouUseYourselfRepeatCount), 0, 4);

    static int DefaultRangedAttackRepeats(IReadOnlyDictionary<uint, int> stats) =>
        stats.GetValueOrDefault(Stat.DisableAttackRepeats) != 0
            || stats.GetValueOrDefault(Stat.DisableSkillRepeats) != 0
            ? 0
            : (int)Math.Clamp((long)Math.Max(0, stats.GetValueOrDefault(Stat.AttacksYouUseYourselfRepeatCount))
                + Math.Max(0, stats.GetValueOrDefault(Stat.SkillRepeatCount)), 0, 4);

    static int AttackRepeatCount(SkillCatalog skills, SupportedGem gem, IReadOnlyDictionary<uint, int> playerStats)
    {
        long Combined(uint key) => (long)gem.Stats.GetValueOrDefault(key) + playerStats.GetValueOrDefault(key);
        int repeats = Math.Max(0, playerStats.GetValueOrDefault(Stat.NonTravelAttackSkillRepeatCount));
        int genericRepeats = !skills.IsVaal(gem.Effect) && !skills.IsInstant(gem.Effect)
            ? Math.Max(0, playerStats.GetValueOrDefault(Stat.SkillRepeatCount)) : 0;
        bool melee = skills.IsMelee(gem.Effect);
        int self = SelfAttackRepeats(playerStats);
        if (!melee && repeats == 0 && genericRepeats == 0 && self == 0) return 0;
        if (!skills.IsAttack(gem.Effect) || skills.IsChannelled(gem.Effect)
            || Combined(Stat.DisableAttackRepeats) != 0 || Combined(Stat.DisableSkillRepeats) != 0) return 0;
        if (gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0 || PlacedKind(gem) is not { Trap: false, Mine: false })
            return 0;
        if (skills.IsTravel(gem.Effect)) { repeats = 0; genericRepeats = 0; }
        string? effect = skills.EffectId(gem.Effect);
        if (melee)
        {
            if (effect is "VaalSweep" or VaalReaveEffect)
                return Math.Clamp(gem.Stats.GetValueOrDefault(Stat.BaseAttackRepeatCount), 0, 64);
            return (int)Math.Clamp((long)gem.Stats.GetValueOrDefault(Stat.BaseMeleeAttackRepeatCount) + repeats
                + genericRepeats, 0, 4);
        }
        long total = repeats;
        if (!skills.IsVaal(gem.Effect)) total += (long)self + genericRepeats;
        if (total == 0 || !UsesProjectileRuntime(gem.Effect)
            || IsBarrageGem(effect) || ArrowRain(effect) || effect == VaalVenomGyreEffect) return 0;
        // shortcut: a release spends a concoction's flask charges and a steel skill's shards (CaptureGemProjectile), so
        // these keep one release until a repeat's spending is checked live.
        if (IsConcoction(effect) || gem.Stats.GetValueOrDefault(global::Stat.SteelAmmoConsumedPerUse) > 0) return 0;
        return (int)Math.Clamp(total, 0, 4);
    }

    // A ranged repeat has no Multistrike stage bonus; only Fatal Flourish's final-repeat more.
    public static double RangedRepeatDamageMore(Player player, int repeat, int repeats) =>
        repeat > 0 && repeat == repeats
            ? Math.Max(0, 1 + CharacterPlayerStats(player).GetValueOrDefault(Stat.DuelistHiddenAscendancyAttackSkillFinalRepeatDamagePlusPctFinal) / 100.0)
            : 1;

    public static double MeleeRepeatDamageMore(Player player, ushort skillId, int repeat)
    {
        if (repeat <= 0) return 1;
        var gem = SupportedSkill(player, skillId);
        // Multistrike names its first three repeats only; a fourth (Fatal Flourish's extra repeat) has no Multistrike more.
        uint? stat = repeat switch
        {
            1 => Stat.MultistrikeDamagePlusPctFinalOnFirstRepeat,
            2 => Stat.MultistrikeDamagePlusPctFinalOnSecondRepeat,
            3 => Stat.MultistrikeDamagePlusPctFinalOnThirdRepeat,
            _ => null,
        };
        double more = stat is uint key ? Math.Max(0, 1 + gem.Stats.GetValueOrDefault(key) / 100.0) : 1;
        var playerStats = CharacterPlayerStats(player);
        int finalRepeatBonus = playerStats.GetValueOrDefault(Stat.DuelistHiddenAscendancyAttackSkillFinalRepeatDamagePlusPctFinal);
        var skills = SkillsFor(player);
        if (finalRepeatBonus != 0 && skills.IsMelee(gem.Effect) && repeat == AttackRepeatCount(skills, gem, playerStats))
            more *= Math.Max(0, 1 + finalRepeatBonus / 100.0);
        return more;
    }

    const ushort HallowingFlameBuffRow = 2689;
    // CountsConsumption: the inflictor has Marshal of Divinity's per-consumed-flame stat when it inflicted the flame.
    sealed record HallowingFlameEntry(Player Inflictor, uint Actor, double Until, double Pct, bool CountsConsumption);
    static readonly RuleTable<SpawnedMonster, List<HallowingFlameEntry>> HallowingFlameStacks = new();

    static void SyncHallowingFlameFieldsLocked(SpawnedMonster m, List<HallowingFlameEntry> list, double now)
    {
        list.RemoveAll(e => e.Until <= now);
        if (list.Count == 0)
        {
            m.HallowingFlameUntil = 0;
            m.HallowingFlamePct = 0;
            return;
        }
        double maxUntil = 0, maxPct = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Until > maxUntil) maxUntil = list[i].Until;
            if (list[i].Pct > maxPct) maxPct = list[i].Pct;
        }
        m.HallowingFlameUntil = maxUntil;
        m.HallowingFlamePct = maxPct;
    }

    // Publishes the strongest remaining Hallowing Flame as the monster's debuff, or clears it once none is left.
    // <paramref name="hitter"/> is the player whose hit (or whose minion's hit) touched the monster, so its area holds it.
    static void PublishHallowingFlameBuffLocked(Player hitter, SpawnedMonster m, double now)
    {
        if (m.ObjectId == 0) return;
        if (m.HallowingFlameUntil <= now)
        {
            hitter.Area.Buffs.Clear(m.ObjectId, HallowingFlameBuffRow, 0);
            return;
        }
        hitter.Area.Buffs.Set(m.ObjectId, BuffRows.Spec(HallowingFlameBuffRow, 0,
            new Dictionary<uint, int>
            {
                [Stat.Of("self_attack_physical_damage_%_to_add_as_fire")] = (int)Math.Round(m.HallowingFlamePct),
            }, m.HallowingFlameUntil - now));
    }

    // Hallow Support, Guardian Marshal of Divinity and The Supreme Truth's local_inflict_hallowing_flame_on_hit: melee
    // hits inflict Hallowing Flame; an attack by another attacker (another player or a minion) against that enemy gains
    // its share of physical damage as extra fire and removes it. The inflictor's own attacks never consume its flames.
    // All melee sources combine into one infliction per hit (Hallow Support + Marshal of Divinity + the weapon), so a
    // Guardian with Marshal of Divinity (cap 2) still gets one flame from one hit.
    public static void HallowOnMeleeHit(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skill, double now) =>
        HallowOnMeleeHit(player, m, skill, now, null);

    public static void HallowOnMeleeHit(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skill, double now,
        IReadOnlyDictionary<uint, int>? playerStats) =>
        HallowOnMeleeHit(player, m, skill, now, playerStats, actor: null);

    public static void HallowOnMeleeHit(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skill, double now,
        IReadOnlyDictionary<uint, int>? playerStats, uint? actor)
    {
        playerStats ??= CharacterPlayerStats(player);
        bool fromSupport = skill is not null && skill.GetValueOrDefault(Stat.SupportHallowInflictHallowingFlameOnMeleeHit) != 0;
        bool fromWeapon = skill is not null && skill.GetValueOrDefault(Stat.LocalInflictHallowingFlameOnHit) != 0;
        int ascendancyChance = playerStats.GetValueOrDefault(Stat.InflictHallowingFlameOnMeleeHitChancePct);
        bool fromAscendancy = ascendancyChance > 0 && RandomRolls.Chance(ascendancyChance, 100, AreaRng(player));
        if (!fromSupport && !fromAscendancy && !fromWeapon) return;

        int durationMs = fromSupport ? skill!.GetValueOrDefault(Stat.HallowingFlameDurationMs) : 0;
        double seconds = durationMs > 0 ? durationMs / 1000.0 : 6.0;
        InflictHallowingFlameLocked(player, m, playerStats, skill, now, seconds, actor);
    }

    /// <summary>The flame owner a player's traps and mines share, so their flames count against one cap.</summary>
    const uint PlacedFlameActor = uint.MaxValue;

    /// <summary>The Supreme Truth (local_inflict_hallowing_flame_on_hit) on a non-melee attack hit (the melee path
    /// combines it with Hallow Support and Marshal of Divinity in HallowOnMeleeHit). On-hit can land on a killing hit,
    /// like Hallow Support's.</summary>
    static void HallowOnWeaponHitLocked(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skill, double now,
        IReadOnlyDictionary<uint, int> playerStats, uint? actor = null)
    {
        if (skill is null || skill.GetValueOrDefault(Stat.LocalInflictHallowingFlameOnHit) == 0
            || m is not { Hostile: true, Invulnerable: false }) return;
        InflictHallowingFlameLocked(player, m, playerStats, skill, now, actor: actor);
    }

    static readonly string[] s_hallowingFlameAddedFirePctInputs = ["magnitude_pct"];

    internal static void InflictHallowingFlameLocked(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skill, double now, double seconds = 6.0, uint? actor = null)
    {
        long magnitude = ClusterNotableMechanics.HallowingFlameMagnitudePct(playerStats, skill, player.Pools.BlockChance);
        SetHallowingFlameLocked(player, m, now, seconds, magnitude, playerStats, actor ?? player.Id);
    }

    static void ReplicaHallowOnHitLocked(Player player, SpawnedMonster m, double now, IReadOnlyDictionary<uint, int>? stats)
    {
        if (player.PlayerLife == 0 || m is not { Hostile: true, Dead: false, Invulnerable: false, Life: > 0 }) return;
        if (!player.FlaskGrounds.Consecrated) return;
        stats ??= PlayerStatValues(player);
        if (stats.GetValueOrDefault(Stat.InflictHallowingFlameOnHitWhileOnConsecratedGround) == 0) return;
        InflictHallowingFlameLocked(player, m, stats, null, now);
    }

    static void SetHallowingFlameLocked(Player player, SpawnedMonster m, double now, double seconds, long magnitude,
        IReadOnlyDictionary<uint, int> playerStats, uint actorId)
    {
        double pct = 25 * Math.Max(0, 1 + magnitude / 100.0);
        if (Quantities.HasOverrides)
            pct = Quantities.OfDouble("hallowing_flame_added_fire_pct", pct, s_hallowingFlameAddedFirePctInputs, [magnitude]);
        double until = now + seconds;
        int cap = 1 + Math.Max(0, playerStats.GetValueOrDefault(Stat.NumberOfAdditionalHallowingFlameAllowed));

        var list = HallowingFlameStacks.GetOrCreateValue(m);
        list.RemoveAll(e => e.Until <= now);
        int owned = 0, earliestIdx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (!ReferenceEquals(list[i].Inflictor, player) || list[i].Actor != actorId) continue;
            owned++;
            if (earliestIdx < 0 || list[i].Until < list[earliestIdx].Until) earliestIdx = i;
        }
        var entry = new HallowingFlameEntry(player, actorId, until, pct, CountsConsumption: playerStats.GetValueOrDefault(
            Stat.PhysicalDamagePctToAddAsLightningDamagePerHallowingFlameConsumedByAllyUpTo80Pct) > 0);
        if (owned >= cap && earliestIdx >= 0) list[earliestIdx] = entry;
        else list.Add(entry);
        SyncHallowingFlameFieldsLocked(m, list, now);
        PublishHallowingFlameBuffLocked(player, m, now);
    }

    /// <summary>Consumes one eligible Hallowing Flame debuff on <paramref name="m"/> for an attack by
    /// <paramref name="attackingPlayer"/> (or one of its minions when <paramref name="isMinion"/> is true). Returns the
    /// physical as extra fire percentage, or 0 if none is eligible.</summary>
    public static double ConsumeHallowingFlamePctLocked(SpawnedMonster m, Player attackingPlayer, bool isMinion, double now)
    {
        var chosen = SelectHallowingFlameLocked(m, attackingPlayer, isMinion, now);
        if (chosen is null) return 0;
        ConsumeHallowingFlameLocked(attackingPlayer, m, chosen, now);
        return chosen.Pct;
    }

    static HallowingFlameEntry? SelectHallowingFlameLocked(SpawnedMonster m, Player attackingPlayer, bool isMinion, double now,
        uint? actor = null)
    {
        if (m.Invulnerable || !HallowingFlameStacks.TryGetValue(m, out var list)) return null;
        list.RemoveAll(e => e.Until <= now);
        int bestIdx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            if (!isMinion && ReferenceEquals(e.Inflictor, attackingPlayer) && e.Actor == (actor ?? attackingPlayer.Id)) continue;
            if (bestIdx < 0 || e.Pct > list[bestIdx].Pct || (e.Pct == list[bestIdx].Pct && e.Until < list[bestIdx].Until))
                bestIdx = i;
        }
        if (bestIdx < 0)
        {
            SyncHallowingFlameFieldsLocked(m, list, now);
            return null;
        }
        return list[bestIdx];
    }

    static void ConsumeHallowingFlameLocked(Player attackingPlayer, SpawnedMonster m, HallowingFlameEntry chosen, double now)
    {
        if (!HallowingFlameStacks.TryGetValue(m, out var list) || !list.Remove(chosen)) return;
        SyncHallowingFlameFieldsLocked(m, list, now);
        PublishHallowingFlameBuffLocked(attackingPlayer, m, now);
        // Marshal of Divinity counts flames allies consume; an inflictor who has since left the area gains nothing, and
        // one without the stat is not rebuilt per ally hit.
        if (chosen.CountsConsumption && ReferenceEquals(chosen.Inflictor.Area, attackingPlayer.Area))
        {
            chosen.Inflictor.RecentEvents.RecordAmount(HallowingFlameConsumedEvent, now);
            MarkPlayerStats(chosen.Inflictor, PlayerStatStep.Sources);
        }
    }

    /// <summary>Adds and immediately consumes an eligible Hallowing Flame for callers with a confirmed attack.</summary>
    internal static bool TryConsumeHallowingFlameLocked(Player attacker, SpawnedMonster m,
        ref DamagePacket rolled, double now, bool isMinion = false)
    {
        var chosen = AddHallowingFlameDamageLocked(attacker, m, ref rolled, now, isMinion);
        if (chosen is null) return false;
        ConsumeHallowingFlameLocked(attacker, m, chosen, now);
        return true;
    }

    static HallowingFlameEntry? AddHallowingFlameDamageLocked(Player attacker, SpawnedMonster m,
        ref DamagePacket rolled, double now, bool isMinion = false, uint? actor = null)
    {
        if (m.HallowingFlameUntil <= now || rolled[DamageType.Physical].Min is not (> 0 and var flamePhys))
            return null;
        var chosen = SelectHallowingFlameLocked(m, attacker, isMinion, now, actor);
        if (chosen is null || chosen.Pct <= 0) return null;
        double flameFire = flamePhys * chosen.Pct / 100.0;
        rolled = rolled.Add(DamageType.Fire, new(flameFire, flameFire));
        return chosen;
    }

    // Excommunicate Support: melee hits excommunicate the enemy for its listed duration; an excommunicated monster's
    // chaos damage is suppressed (the support's physical-as-extra gains already use the conversion stats).
    public static void ExcommunicateOnMeleeHit(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skill, double now) =>
        ExcommunicateOnMeleeHit(player, m, skill, now, null);

    static void ExcommunicateOnMeleeHit(Player player, SpawnedMonster m, IReadOnlyDictionary<uint, int>? skill, double now,
        IReadOnlyDictionary<uint, int>? playerStats)
    {
        playerStats ??= CharacterPlayerStats(player);
        double duration = playerStats.GetValueOrDefault(Stat.ExcommunicateOnMeleeAttackHitForXMs) / 1000d;
        if (skill?.GetValueOrDefault(Stat.SupportExcommunicateOnMeleeAttackHitForXMs) is > 0 and var milliseconds)
            duration = Math.Max(duration, SkillDurationModifiers.Seconds(milliseconds, playerStats.GetValueOrDefault, skill.GetValueOrDefault));
        if (duration > 0) m.ExcommunicatedUntil = Math.Max(m.ExcommunicatedUntil, now + duration);
    }

    // Record the killing blow's support before the death path decides whether the corpse can be consumed.
    public static void DevourOnKill(Player player, SpawnedMonster corpse, IReadOnlyDictionary<uint, int>? skill)
    {
        if (skill is null) return;
        int life = skill.GetValueOrDefault(Stat.KillingBlowConsumesCorpseRestoreXLife);
        if (skill.GetValueOrDefault(Stat.KillingBlowConsumesCorpseRestorePctLife) is > 0 and var percent)
            life = ActorScale.Saturate(life + (long)player.PlayerMaxLife * percent / 100);
        int mana = skill.GetValueOrDefault(Stat.KillingBlowConsumesCorpseRestoreXMana);
        if (life <= 0 && mana <= 0 || corpse.Ailments.Shattered || !IsCorpse(corpse)) return;
        corpse.DevourCorpse = true;
        corpse.DevourLife = life;
        corpse.DevourMana = mana;
        corpse.DevourSoulChancePerPower = skill.GetValueOrDefault(Stat.KillingBlowConsumesCorpseChanceToGainSoulPerPowerPermillage);
    }

    // FireBeam's duration slot (0x1419ea070) uses base cast time / cast speed, including fractional milliseconds.
    // Channel repeats do not start new actions, so neither spell nor attack channels use the new-action frame cap.
    // A channelled attack swings on its weapon's attack time (Cyclone); a channelled spell pays and stages on its cast
    // time (Winter Orb's 0.25 s, not the caster's weapon).
    public static double? SupportedChannelSeconds(Player player, ushort skillId)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gem.Name is not null && SkillsFor(player).IsSpell(gem.Effect) && !SkillsFor(player).IsAttack(gem.Effect))
        {
            if (SpellTimingFor(player, gem.Effect, skillId)?.DurationSeconds is not double duration || duration <= 0)
                return null;
            double seconds = duration / PlayerActionFactor(player);
            return double.IsFinite(seconds) && seconds > 0 ? seconds : null;
        }
        return SupportedAttackSecondsFor(player, skillId, null, clampToTick: false);
    }

    // The supported attack's swing time with the off-hand weapon of a dual-wielded pair: its own duration at the
    // off-hand increased speed (the main weapon's local speed taken back out), with the same supports.
    public static double SupportedOffHandAttackSeconds(Player player, ushort skillId, SkillCatalog.Unarmed offHand) =>
        SupportedAttackSecondsFor(player, skillId, offHand);

    static int BarrageTimingProjectileCount(int effect, Func<uint, int> get)
    {
        if (ResolveProjectilePanelParameters(effect) is not { } parameters) return 0;
        var projectiles = parameters.Resolve(get, 1,
            FiresArrows(effect, get(Stat.MainHandWeaponType), get(Stat.SkillCanFireArrows)));
        return get(Stat.ProjectilesRain) != 0 && projectiles.EndEmission is { } rain ? rain.Child.Count : projectiles.Count;
    }

    public static double SupportedAttackSecondsFor(Player player, ushort skillId, SkillCatalog.Unarmed? offHand,
        bool clampToTick = true, bool proxy = false, bool selfUsed = true) =>
        SupportedAttackTiming(player, skillId, offHand, clampToTick, proxy, selfUsed: selfUsed).Seconds;

    /// <summary>The supported off-hand attack's duration and speed components: increased % (combined_off_hand_attack_speed_+%),
    /// more/less % (combined_off_hand_attack_speed_+%_final) and final % (off_hand_attack_speed_+%, 0x127).</summary>
    public static (double Seconds, int IncreasedPct, int MorePct, int FinalPct) SupportedOffHandAttackSpeed(
        Player player, ushort skillId, SkillCatalog.Unarmed offHand)
    {
        var (seconds, increased, more) = SupportedAttackTiming(player, skillId, offHand, clampToTick: true, proxy: false);
        int morePct = (int)MathF.Round(((float)more - 1f) * 100f, MidpointRounding.AwayFromZero);
        int finalPct = SkillAttackTiming.FinalSpeedPercent(increased, more);
        return (seconds, increased, morePct, finalPct);
    }

    /// <summary>The supported attack's main-hand increased attack speed, the increase its swing time divides by before
    /// any more multiplier: what the client reads as the skill's <c>combined_main_hand_attack_speed_+%</c>.</summary>
    public static int SupportedMainHandAttackSpeedPct(Player player, ushort skillId) =>
        SupportedAttackTiming(player, skillId, null, clampToTick: true, proxy: false).Increased;

    static (double Seconds, int Increased, double More) SupportedAttackTiming(Player player, ushort skillId, SkillCatalog.Unarmed? offHand,
        bool clampToTick, bool proxy, int? doubleStrikeStages = null, bool startingPair = false, bool selfUsed = true, bool includeActionSpeed = true,
        SupportedGem? source = null)
    {
        double actionSpeed = !proxy && includeActionSpeed ? PlayerActionFactor(player) : 1;
        IReadOnlyDictionary<uint, int> stats;
        Action<uint, int> set;
        if (source is null && BuildScopeOf(player) is { Building: true, CurrentTracker: { } tracker })
        {
            var tracked = SupportedStatsMap(player, skillId, tracker);
            stats = tracked;
            set = tracked.Set;
        }
        else
        {
            var copy = source is null ? new Dictionary<uint, int>(SupportedStats(player, skillId)) : SupportedStatsWith(player, source);
            stats = copy;
            set = (key, value) => copy[key] = value;
        }
        int Get(uint k) => stats.GetValueOrDefault(k);
        var gem = source ?? SupportedSkill(player, skillId);
        var skills = SkillsFor(player);
        var profile = WeaponProfileFor(player);
        bool unarmedMelee = (offHand is null || !WeaponAttributeDamage.Armed(offHand))
            && profile.Unarmed && skills.IsMelee(gem.Effect) && !skills.RequiresShield(gem.Effect);
        if (Stat.AttackSpeedPlusPct is var raw && Stat.MainHandAttackSpeedPlusPct is var final)
        {
            double factor = 1 + InherentAttackSpeedMore(profile, Get) / 100d;
            int skillSpeed = gem.Stats.GetValueOrDefault(raw) + TaggedAttackAndCastSpeedPct(skills, gem.Effect, Get);
            if (profile.DualWield && !skills.RequiresShield(gem.Effect))
            {
                var mainWeapon = WeaponFor(player);
                var selected = AttackWeaponProfile(profile, offHand ?? mainWeapon);
                var actor = CharacterPlayerStats(player);
                // FinalPlayerStats already scoped MainHandAttackSpeedPlusPct to the main hand; restore the combined
                // baseline before applying this skill's selected hand family and Undeniable accuracy deltas.
                int combinedSpeed = actor.GetValueOrDefault(final);
                int mainScopedSpeed = DefaultMainHandFamilySpeedPct(player, profile, mainWeapon, actor, combinedSpeed);
                if (mainScopedSpeed != combinedSpeed)
                    set(final, ActorScale.Saturate((long)Get(final) - (mainScopedSpeed - combinedSpeed)));
                skillSpeed = ActorScale.Saturate((long)skillSpeed
                    + AttackFamilySpeed(selected, Get) - AttackFamilySpeed(profile, actor.GetValueOrDefault));
            }
            if (profile.Claw && IsDualStrike(skills.EffectId(gem.Effect)))
                skillSpeed += Get(Stat.DualStrikeAttackSpeedPlusPctWhileWieldingClaw);
            if (offHand is not null && skills.RequiresShield(gem.Effect)
                && (Get(Stat.TinctureAppliedToMainHand) != 0 || Get(Stat.TinctureAppliedToOffHand) != 0))
                skillSpeed = ActorScale.Saturate((long)skillSpeed - Get(Stat.AttackSpeedPlusPctWithTincturedWeapons));
            if (offHand is not null)
                skillSpeed = ActorScale.Saturate((long)skillSpeed + OffHandAttackSpeedBonus(profile, Get));
            if (Get(Stat.AttackSpeedPlusPctWithMovementSkills) is int movementSpeed and not 0
                && SkillsFor(player).IsMovement(gem.Effect))
                skillSpeed = ActorScale.Saturate((long)skillSpeed + movementSpeed);
            if (gem.Stats.GetValueOrDefault(Stat.AttackSpeedPlusPctIfChangedStanceRecently) is int stanceSpeed and not 0
                && SkillDynamic.RecordBool(SkillDynamicKey.RecentChangedStance,
                    player.RecentEvents.Happened(StatConditions.ChangedStance, AreaTime(player))))
                skillSpeed += stanceSpeed;
            // Undeniable counts this skill's accuracy with this hand, not only the character's (the pools).
            if (Get(Stat.AttackSpeedPlusPctPer200AccuracyRating) != 0)
                skillSpeed = ActorScale.Saturate((long)skillSpeed
                    + AccuracyAttackSpeedDelta(player, CharacterPlayerStats(player), offHand, gem.Stats, gem.Effect));
            if (Supports.Of(gem.Effect)?.Types.Contains(120) == true)
                skillSpeed += Get(Stat.RetaliationSkillSpeedPlusPct);
            int skillSpeedAfterMore = (int)Math.Round(skillSpeed * factor);
            long increase = unarmedMelee
                ? ResolvedUnarmedAttackSpeedIncrease(player.Pools, Get, skillSpeed, skillSpeedAfterMore) : skillSpeedAfterMore;
            set(final, ActorScale.Saturate(Get(final) + increase));
            // "Chain Hook and Shield Charge have X% increased Attack Speed per 10 Rampage Kills".
            if (SkillsFor(player).EffectId(gem.Effect) is { } effectId
                && (effectId.StartsWith("ChainHook", StringComparison.Ordinal)
                    || effectId.StartsWith("ShieldCharge", StringComparison.Ordinal))
                && Stat.ChainHookAndShieldChargeAttackSpeedPlusPctPer10RampageStacks is var rampageSpeed
                && stats.GetValueOrDefault(rampageSpeed) is int perTen and > 0)
            {
                int stacks = SkillDynamic.RecordInt(SkillDynamicKey.RampageStacks, player.Rampage.Current.Stacks);
                set(final, Get(final) + stacks / 10 * perTen);
            }
            if (IsSnipe(gem.Effect) && stats.GetValueOrDefault(Stat.SnipeAttackSpeedPlusPct) is int snipeInc and not 0)
                set(final, Get(final) + snipeInc);
        }
        if (proxy && Stat.MainHandAttackSpeedPlusPct is var proxySpeed)
        {
            double totemNow = AreaTime(player);
            int perActive = Get(Stat.TotemsAttackSpeedPlusPctPerActiveTotem);
            int siege = stats.GetValueOrDefault(Stat.TotemsFromThisSkillGrantSiegeBallistaAttackSpeedMinusPct);
            int shrapnel = stats.GetValueOrDefault(Stat.TotemsFromThisSkillGrantShrapnelBallistaAttackSpeedMinusPct);
            bool trackTotems = SkillDynamic.Tracker is not null;
            int livingTotems = 0;
            long totemToken = TokenSeed;
            long ballistaTotal = 0;
            if (trackTotems || perActive != 0 || siege != 0 || shrapnel != 0)
                foreach (var totem in player.Totems.Living(totemNow))
                {
                    livingTotems++;
                    if (trackTotems)
                    {
                        totemToken = TokenMix(totemToken, (uint)totem.Id);
                        totemToken = TokenMix(totemToken, (uint)totem.EffectRow);
                    }
                    if ((siege != 0 || shrapnel != 0) && totem.EffectRow >= 0)
                        ballistaTotal += SkillsFor(player).EffectId(totem.EffectRow) switch
                        {
                            "SiegeBallista" or "SiegeBallistaAltX" or "SiegeBallistaAltY" or "SiegeBallistaRoyale" => siege,
                            "ShrapnelBallista" or SteelShrapnelBallistaEffect or "ShrapnelBallistaAltY" => shrapnel,
                            _ => 0
                        };
                }
            if (trackTotems) SkillDynamic.Record(SkillDynamicKey.TotemLiving, TokenMix(totemToken, livingTotems));
            set(proxySpeed, Get(proxySpeed) + Get(Stat.TotemSkillAttackSpeedPlusPct)
                + perActive * livingTotems
                + Get(Stat.AttackSpeedPlusPctPerMaximumTotem) * TotemAllowance(player, gem.Effect, gem.Stats, CharacterPlayerStats(player))
                - ActorScale.Saturate(ballistaTotal));
        }
        double more = Supports.AttackSpeedMultiplier(gem.Effect, gem.Level)
            * Math.Max(.01, 1 + Get(Stat.EssenceSupportAttackAndCastSpeedPlusPctFinal) / 100d)
            * Math.Max(.01, 1 + Get(Stat.EchoingShrineAttackSpeedPlusPctFinal) / 100d)
            // Covered in Spiders is on the player: an attack totem (the proxy) keeps its speed.
            * (proxy ? 1.0 : Math.Max(.01, 1 + Get(Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal) / 100d))
            * Math.Max(.01, 1 + Get(Stat.SupportMeleePhysicalDamageAttackSpeedPlusPctFinal) / 100.0)
            * Math.Max(.01, 1 + Get(Stat.SupportMultipleAttacksMeleeAttackSpeedPlusPctFinal) / 100.0)
            // Pulverise: "15% less Attack Speed".
            * Math.Max(.01, 1 + Get(Stat.SupportPulveriseAttackSpeedPlusPctFinal) / 100.0)
            // Vicious Projectiles: "10% less Attack Speed".
            * Math.Max(.01, 1 + Get(Stat.SupportProjectileAttackSpeedPlusPctFinal) / 100.0)
            * (proxy ? Math.Max(.01, 1 + Get(Stat.SupportAncestorSlamTotemAttackSpeedPlusPctFinal) / 100.0) : 1.0);
        if (offHand is not null) more *= OffHandRunegraftSpeedMultiplier(stats);
        bool usedYourself = selfUsed && gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0
            && PlacedKind(gem) == default && TriggerOnlyReason(player, gem) is null;
        if (!proxy && skills.IsAttack(gem.Effect))
            more *= usedYourself ? SkillAttackTiming.SelfUsedAttackFactor(skills.IsMelee(gem.Effect), stats)
                : SkillAttackTiming.SuppressingFireAttackFactor(skills.IsMelee(gem.Effect), stats);
        if (unarmedMelee)
            more *= UnarmedMeleeAttackSpeedMultiplier(Get);
        if (proxy)
            more *= Math.Max(.01, 1 + Get(Stat.SupportAttackTotemAttackSpeedPlusPctFinal) / 100d)
                * Math.Max(.01, 1 + Get(Stat.SupportFocusedBallistaTotemAttackSpeedPlusPctFinal) / 100d);
        if (!proxy && Get(Stat.CycloneAttackSpeedPlusPctFinalPerStage) is int cycloneSpeed and not 0)
            more *= Math.Max(.01, 1 + cycloneSpeed * (double)CycloneStageCount(player, skillId) / 100);
        if (!proxy && gem.Stats.GetValueOrDefault(Stat.DoubleStrikeAttackSpeedPlusPctFinalPerStage) is int stageSpeed and not 0)
        {
            int stages = doubleStrikeStages ?? DoubleStrikeStageCount(player, AreaTime(player));
            int maximum = gem.Stats.GetValueOrDefault(Stat.DoubleStrikeMaxStages);
            more *= Math.Max(.01, 1 + (double)stageSpeed * Math.Clamp(stages + (startingPair ? 1 : 0), 0, Math.Max(0, maximum)) / 100);
        }
        int barrageTime = Get(Stat.SupportBarrageAttackTimePlusPctPerProjectileFired);
        if (barrageTime > 0)
        {
            int extraArrows = !proxy && usedYourself ? BowArrowsFor(player, gem.Effect) + MinionArrowsFor(player, gem.Effect) : 0;
            Func<uint, int> barrageGet = extraArrows == 0 ? Get
                : k => k == Stat.NumberOfAdditionalArrows ? ActorScale.Saturate((long)Get(k) + extraArrows) : Get(k);
            // The native final-speed consumer divides by 1 + the per-projectile time penalty before rounding.
            more /= 1 + (double)barrageTime * BarrageTimingProjectileCount(gem.Effect, barrageGet) / 100;
        }
        // Rage Support: "19% increased Attack Speed with at least 10 Rage" (the rage stat set carries current_rage).
        if (Get(Stat.CurrentRage) >= 10 && Get(Stat.AttackSpeedPlusPctWithAtLeast10Rage) is int rageSpeed and > 0
            && Stat.MainHandAttackSpeedPlusPct is var rageBucket)
            set(rageBucket, Get(rageBucket) + rageSpeed);
        // A skill's own increased Attack Speed per Frenzy Charge (Flicker Strike's 10%): the character's per-charge stats
        // are in its stats already (ChargeEffects), this one only on the skill. Without it the client swung faster than
        // the server's timer allowed and some uses were ignored (live 2026-11-09, 5-6 charges).
        if (Stat.BaseAttackSpeedPlusPctPerFrenzyCharge is var perFrenzy
            && gem.Stats.GetValueOrDefault(perFrenzy) is int skillPerFrenzy and not 0
            && Stat.MainHandAttackSpeedPlusPct is var frenzyBucket)
        {
            int frenzy = StandardChargeCount(player, ChargeType.Frenzy);
            set(frenzyBucket, Get(frenzyBucket) + skillPerFrenzy * frenzy);
        }
        // The Frenzy gem's own "5% more Attack Speed per Frenzy Charge" (a more multiplier of value x charges).
        if (Get(Stat.FrenzySkillAttackSpeedPlusPctFinalPerFrenzyCharge) is int frenzyMore and not 0)
        {
            int frenzy = StandardChargeCount(player, ChargeType.Frenzy);
            more *= Math.Max(.01, 1 + (double)frenzyMore * frenzy / 100);
        }
        // The bloodstorm buff supplies the condition. The attack speed multiplier belongs to the skill.
        if (!proxy && gem.Stats.GetValueOrDefault(Stat.BladestormAttackSpeedPlusPctFinalWhileInBloodstorm) is > 0 and var stormSpeed
            && BladestormBonuses(player).Blood)
            more *= 1 + stormSpeed / 100d;
        if (offHand is null && !SkillsFor(player).RequiresShield(gem.Effect))
            more *= Math.Max(.01, 1 + Get(Stat.MainHandAttackSpeedPlusPctFinal) / 100d);
        // Close Combat's Combat Rush: more Attack Speed for a travel skill it does not support.
        more *= CombatRushMore(player, skillId, gem, AreaTime(player));
        // Supports.AttackSpeedMultiplier reads the skill's own GEPL row too: its inherent -20 on Tornado Shot is
        // already part of this factor. Do not apply the same GEPL value again.
        int additional = SkillAttackTiming.AdditionalMilliseconds(stats);
        if (SkillsFor(player).EffectId(gem.Effect) == "VaalSweep"
            && gem.Stats.GetValueOrDefault(Stat.CastTimeOverridesAttackDuration) != 0
            && SkillsFor(player).CastMs(gem.Effect) is > 0 and var swingMilliseconds)
        {
            int speed = (offHand ?? WeaponFor(player)).IncreasedAttackSpeed(stats);
            more *= Math.Max(.01, 1 + gem.Stats.GetValueOrDefault(Stat.ActiveSkillAttackSpeedPlusPctFinal) / 100d);
            return (SkillAttackTiming.Seconds(swingMilliseconds, speed, more, additional,
                actionSpeed, clampToTick), speed, more);
        }
        if (additional != 0)
        {
            var weapon = offHand ?? WeaponFor(player);
            // ItemWeaponStats already includes each hand's local speed in AttackMs. The character bucket is shared
            // (Progression's attackSpeedMore), so neither hand strips a local multiplier from it here.
            int speed = weapon.IncreasedAttackSpeed(stats);
            return (SkillAttackTiming.Seconds(weapon.AttackMs, speed, more, additional,
                actionSpeed, clampToTick), speed, more);
        }
        // ItemWeaponStats already includes each hand's local speed in AttackMs; MainHandAttackSpeedPlusPct never
        // carries LocalAttackSpeedPct, so the off hand must not divide it back out.
        int baseSpeed = (offHand ?? WeaponFor(player)).IncreasedAttackSpeed(stats);
        if (!clampToTick && offHand is not null)
            return (SkillAttackTiming.Seconds(offHand.AttackMs, baseSpeed, more,
                actionSpeed: actionSpeed, clampToTick: false), baseSpeed, more);
        double seconds = offHand is null ? WeaponFor(player).AttackSeconds(stats) : DualWieldPanel.OffHandSeconds(offHand, baseSpeed);
        // Preserve the zero-additional-time path's existing minimum and integer final-speed rounding.
        double paced = seconds * Math.Max(.01, 1 + baseSpeed / 100.0)
            / (1 + SkillAttackTiming.FinalSpeedPercent(baseSpeed, more) / 100.0) / actionSpeed;
        return (clampToTick ? Math.Max(TickSeconds, paced) : Math.Max(.001, paced), baseSpeed, more);
    }

    public static GameServer.Core.World.DamagePacket SupportedHit(Player player, ushort skillId)
        => SupportedHitFor(player, skillId, suppress: true);

    // The allocated keystones a "per Keystone" stat counts: the character's own, and the ones a tattoo turns a node
    // into (the node itself is not a keystone then).
    static int KeystoneCount(Player player)
    {
        int count = 0;
        foreach (ushort node in player.Character.Passives)
            if (Program.Passives.Find(node) is { IsKeystone: true }) count++;
        foreach (var (node, chosen) in player.Character.TattooKeystones)
            if (Program.Passives.Find(node) is not { IsKeystone: true } && Program.Passives.Find(chosen) is { IsKeystone: true })
                count++;
        if (player.Character.ClusterPassives.Count == 0) return count;
        var tree = PassivesFor(player);
        foreach (var jewel in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
        {
            if (tree.IsAtlasJewelSlot(jewel.X)) continue;
            if (ClusterJewelLayout.For(jewel.X, jewel.Item) is not { } layout
                || !(tree.JewelNodeForSlot(jewel.X) is { } socket && player.Character.Passives.Contains(socket)
                    || ClusterSlotOpen(player, jewel.X))
                || ClusterJewelStats.Keystone(jewel.Item, tree) is null) continue;
            foreach (ushort id in player.Character.ClusterPassives)
                if (layout.ByOffset.GetValueOrDefault(id - layout.Base) == ClusterJewelLayout.Kind.Keystone)
                    count++;
        }
        return count;
    }

    // Close Combat: a supported melee hit grants Combat Rush, which speeds up travel skills the support does not
    // support. A paid travel use consumes it, retaining the speed only for that use's action.
    public static void CombatRushOnHit(Player player, IReadOnlyDictionary<uint, int>? skill, double now) =>
        CombatRushOnHit(player, skill, now, playerStats: null);

    public static void CombatRushOnHit(Player player, IReadOnlyDictionary<uint, int>? skill, double now,
        IReadOnlyDictionary<uint, int>? playerStats)
    {
        int Get(uint name) => skill is not null && name is var k ? skill.GetValueOrDefault(k) : 0;
        if (Get(Stat.SupportedBySlashing) == 0) return;
        int milliseconds = Get(Stat.SupportSlashingBuffBaseDurationMs);
        int speed = Get(Stat.SupportSlashingBuffAttackSpeedPlusPctFinalToGrant);
        if (milliseconds <= 0 || speed <= 0) return;
        double duration = SkillDurationModifiers.Seconds(milliseconds,
            name => playerStats?.GetValueOrDefault(name) ?? 0, Get, SkillDurationModifiers.Kinds.Buff);
        if (duration <= 0) return;
        double until = now + duration;
        bool changed = until > player.CombatRushUntil || speed > player.CombatRushAttackSpeed;
        player.CombatRushUntil = Math.Max(player.CombatRushUntil, until);
        player.CombatRushAttackSpeed = Math.Max(player.CombatRushAttackSpeed, speed);
        if (changed) SkillDynamic.MarkChanged(player, SkillDynamicKey.CombatRush);
    }

    public static double CombatRushMore(Player player, ushort skillId, SupportedGem gem, double now)
    {
        if (!SkillsFor(player).IsTravel(gem.Effect) || gem.Supports.Any(s => s.Effect.Id == "SupportCloseCombat")) return 1;
        if (SkillDynamic.Tracker is not null) SkillDynamic.Record(SkillDynamicKey.CombatRush, CombatRushToken(player, now));
        int speed = player.CombatRushUse is { } use && use.Action == player.ActionCount && use.Skill == skillId
            ? use.Speed : player.CombatRushUntil > now ? player.CombatRushAttackSpeed : 0;
        return Math.Max(.01, 1 + speed / 100.0);
    }

    internal static long CombatRushToken(Player player, double now)
    {
        long token = player.CombatRushUntil > now ? player.CombatRushAttackSpeed : 0;
        if (player.CombatRushUse is { } use && use.Action == player.ActionCount)
            token ^= (1L << 62) ^ ((long)use.Skill << 32) ^ ((long)use.Action * 2654435761L) ^ ((long)use.Speed << 16);
        return token;
    }

    public static void ConsumeCombatRush(Player player, ushort skillId, SupportedGem gem, double now)
    {
        if (!SkillsFor(player).IsTravel(gem.Effect) || player.CombatRushUntil <= now) return;
        player.CombatRushUse = (player.ActionCount, skillId,
            gem.Supports.Any(s => s.Effect.Id == "SupportCloseCombat") ? 0 : player.CombatRushAttackSpeed);
        player.CombatRushUntil = 0;
        player.CombatRushAttackSpeed = 0;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.CombatRush);
    }

    public static GameServer.Core.World.DamagePacket SupportedProjectileHit(Player player, ushort skillId, bool area,
        long additionalIncreased = 0, int addedChaos = 0)
        => SupportedHitFor(player, skillId, suppress: false, area, additionalIncreased: additionalIncreased, projectile: true, addedChaos: addedChaos);

    // The same supported attack swung with the off-hand weapon of a dual-wielded attack (the Offence tab's Off Hand rows).
    public static GameServer.Core.World.DamagePacket SupportedOffHandHit(Player player, ushort skillId, SkillCatalog.Unarmed offHand)
        => SupportedHitFor(player, skillId, suppress: true, weapon: offHand);

    // A supported skill's hit inputs before conversion and modifiers, shared by the hit itself and the panel's ailment
    // rows, which apply their own buckets to the same raw packet and conversion. Null when the skill cannot hit.
    static int BurningWeaponMeleeBonusAt(Player player, int modifier)
    {
        if (modifier == 0) return 0;
        bool burning = PlayerBurningAt(player, ProjectileWorldTime(player));
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.RecordBool(SkillDynamicKey.PlayerBurning, burning);
        return burning ? modifier : 0;
    }

    public sealed record SupportedHitInputs(GameServer.Core.World.DamagePacket Raw, Func<uint, int> Get,
        GameServer.Core.World.DamageConversion Conversion, bool Attack, bool Melee, bool Area, bool Projectile,
        List<(uint Id, int Value)> Modifiers, HashSet<int> Types, SkillHitPlan Plan, Dictionary<uint, int> Caster,
        bool WieldingWand = false, bool WieldingBow = false, bool Secondary = false, string? ActiveSkill = null)
    {
        public IReadOnlyDictionary<uint, int> FrozenStats { get; init; } = new Dictionary<uint, int>();
        internal IReadOnlyDictionary<uint, int>? TrackedCaster { get; init; }
        public int WeaponIncreased { get; init; }
        public int BurningWeaponMeleeModifier { get; init; }
        public int BurningWeaponMeleeBonus { get; init; }
        public HitIncreases WeaponTypedIncreases { get; init; }
        public IReadOnlyDictionary<uint, int>? WeaponStats { get; init; }
        public string? WeaponClass { get; init; }
        public bool Armed { get; init; }
        public bool Claw { get; init; }
        public bool Dead { get; init; }
        internal bool ApplyTriggeredSpellPoison { get; init; }
        internal DamageType? AilmentSourceType { get; init; }
        public double ReleaseAilmentMore { get; init; } = 1;
        public double AddedDamageEffectiveness { get; init; } = 1;
    }

    static readonly string[] UnlightSilhouetteAddedChaosInputs = ["life_cost", "pct"];

    static int PayableLifeCostDamage(Player player, int effect, IReadOnlyDictionary<uint, int> ownCostStats,
        IReadOnlyDictionary<uint, int> mergedStats, uint modifier)
    {
        int pct = mergedStats.GetValueOrDefault(modifier);
        if (pct <= 0) return 0;
        SkillCostLocked(player, effect, ownCostStats, mergedStats, out _, out int lifeCost, out _, out _, out _, allowDead: true, quoteOnly: true);
        if (lifeCost <= 0) return 0;
        uint maxUnreservedLife = (uint)Math.Max(0, SkillDynamic.RecordInt(SkillDynamicKey.UnreservedLife,
            LifeReservationFor(player, player.Auras.Values).Unreserved));
        // Paying a life cost cannot reduce life to 0, so the maximum payable life cost is maxUnreservedLife - 1.
        if ((uint)lifeCost >= maxUnreservedLife) return 0;
        int code = (int)Math.Clamp((long)lifeCost * pct / 100, 0, int.MaxValue);
        return modifier != Stat.AddedChaosDamagePctLifeCostIfPayable || !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("unlight_silhouette_added_chaos", code,
                UnlightSilhouetteAddedChaosInputs, [lifeCost, pct], LeagueFor(player)), 0, int.MaxValue);
    }

    static int PlayerMinionDamageShare(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(stats.GetValueOrDefault(Stat.AdditiveMinionDamageModifiersApplyToYouAtPctValue),
            stats.GetValueOrDefault(Stat.AdditiveMinionDamageModifiersApplyToYouAt150PctValue) != 0 ? 150
            : stats.GetValueOrDefault(Stat.MinionDamageIncreasesAndReductionsAlsoAffectsYou) != 0 ? 100 : 0);

    // Sanguine Bargain (Reclaimed Malevolence): "Attacks gain 1% more damage for each 2% of your Maximum Life they cost
    // if Life Cost is not higher than the maximum you could spend".
    static double SanguineBargainMore(Player player, int effect, IReadOnlyDictionary<uint, int> ownCostStats,
        IReadOnlyDictionary<uint, int> mergedStats, bool attack)
    {
        if (!attack || mergedStats.GetValueOrDefault(Stat.ReclaimedMalevolenceNotableAbyssMurderous) == 0) return 1;
        SkillCostLocked(player, effect, ownCostStats, mergedStats, out _, out int lifeCost, out _, out _, out _,
            allowDead: true, quoteOnly: true);
        uint maxLife = player.PlayerMaxLife;
        uint maxUnreservedLife = (uint)Math.Max(0, SkillDynamic.RecordInt(SkillDynamicKey.UnreservedLife,
            LifeReservationFor(player, player.Auras.Values).Unreserved));
        if (lifeCost <= 0 || maxLife == 0 || (uint)lifeCost >= maxUnreservedLife) return 1;
        return 1 + (50L * lifeCost / maxLife) / 100d;
    }

    // Whether the skill's cost includes Life: a Life cost, or a Mana cost paid as Life (Blood Magic, Lifetap, a Life share,
    // Petrified Blood). A cost paid with Energy Shield instead costs no Life.
    static bool SkillCostsLife(Player player, SupportedGem gem, IReadOnlyDictionary<uint, int> stats, bool attack)
    {
        if (stats.GetValueOrDefault(Stat.BaseSkillsCostEsInsteadOfManaLife) != 0) return false;
        if (stats.GetValueOrDefault(Stat.LifeCost) > 0) return true;
        if (stats.GetValueOrDefault(Stat.ManaCost) is var manaCost && manaCost <= 0) return false;
        return Lifetap.ConvertsCostToLife(gem.Stats, stats, attack)
            || ManaRecoveryRules.LifeCostSplitPct(stats.GetValueOrDefault, attack) > 0
            || (!NoManaCostFor(player, stats.GetValueOrDefault(Stat.NoManaCost))
                && !CriticalOnLowLife(player, stats)
                && PetrifiedBloodLifeCost(player, manaCost) > 0);
    }

    internal static long PetrifiedBloodDynamicToken(Player player)
    {
        var state = player.PetrifiedBlood;
        return (state.Active ? 1L : 0L)
            | ((long)state.LifeCostPct << 1)
            | ((long)state.LowLifeThresholdPct << 17)
            | ((PetrifiedBlood.OnLowLife(player) ? 1L : 0L) << 33);
    }

    // Records the direct Petrified Blood state a skill's cost reads, outside the stat graph.
    internal static int PetrifiedBloodLifeCost(Player player, int manaCost)
    {
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.Record(SkillDynamicKey.PetrifiedBlood, PetrifiedBloodDynamicToken(player));
        return PetrifiedBlood.LifeCost(player, manaCost);
    }

    public static SupportedHitInputs? SupportedHitInputsFor(Player player, ushort skillId, bool? area = null,
        SkillCatalog.Unarmed? weapon = null, IReadOnlyDictionary<ChargeType, int>? charges = null, SupportedGem? capturedGem = null,
        bool projectile = false, int addedChaos = 0, bool totem = false, uint? projectileTotemLife = null) =>
        SupportedHitInputsFor(player, skillId, area, weapon, charges, capturedGem, projectile, addedChaos, totem,
            projectileTotemLife, baseExtra: null, meleeSplash: false);

    internal static SupportedHitInputs? SupportedHitInputsFor(Player player, ushort skillId, bool? area,
        SkillCatalog.Unarmed? weapon, IReadOnlyDictionary<ChargeType, int>? charges, SupportedGem? capturedGem,
        bool projectile, int addedChaos, bool totem, uint? projectileTotemLife,
        GameServer.Core.World.DamagePacket? baseExtra = null, bool meleeSplash = false, int nonProjectileStatSet = -1)
    {
        var gem = capturedGem ?? SupportedSkill(player, skillId);
        bool wildStrike = IsWildStrike(gem.Effect);
        bool strikeFollowup = gem.WildStrikeFollowupElement is not null;
        if (strikeFollowup) projectile = gem.WildStrikeFollowupElement == GameServer.Core.World.DamageType.Cold;
        if (wildStrike && !strikeFollowup) area ??= false;
        var buildScope = BuildScopeOf(player);
        var tracker = buildScope?.CurrentTracker;
        Dictionary<uint, int> caster;
        bool dead = player.PlayerLife == 0;
        int whileDead = dead ? MapModsOf(player)?.Get(Stat.MapPlayerDamageWhileDeadPlusPct) ?? 0 : 0;
        if (whileDead == 0)
        {
            if (buildScope is { Building: true, FinalDictionary: Dictionary<uint, int> buildingFinal })
                caster = buildingFinal;
            else if (buildScope is not { Building: true } && CurrentActiveSkills(player) is { } activeSet
                && FinalPlayerStatMap(player, activeSet) is Dictionary<uint, int> cachedFinal)
                caster = cachedFinal;
            else
                caster = FinalStatsCopyUntracked(player);
        }
        else
        {
            var copy = FinalStatsCopyUntracked(player);
            copy[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, copy.GetValueOrDefault(Stat.DamagePlusPct), whileDead);
            caster = copy;
        }
        IReadOnlyDictionary<uint, int> casterReads = tracker is null ? caster : new TrackedStatMap(caster, tracker);
        // Covered in Spiders is on the player: a totem skill's hit and ailments take none of its less damage.
        if (casterReads.GetValueOrDefault(Stat.CoveredInSpidersDamagePlusPctFinal) != 0
            && (totem || gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0))
        {
            caster = new(caster);
            caster.Remove(Stat.CoveredInSpidersDamagePlusPctFinal);
            casterReads = tracker is null ? caster : new TrackedStatMap(caster, tracker);
        }
        var skills = SkillsFor(player);
        bool iceShot = GatewayProjectileSkillProfiles.IsIceShot(skills.EffectId(gem.Effect));
        int manaPool = ManaCostPool(player, gem);
        var scope = SkillCostScopeFor(skills, gem);
        var ownCostStats = WithResourcePoolCosts(player, gem, gem.Stats, manaPool,
            AdditionalLifeCostPercent(scope, casterReads, gem.Stats));
        var stats = new SkillStatMap(caster, tracker);
        MergeSkillStatsInto(stats.GetValueOrDefault, stats.Set, ownCostStats, skills.IsChannelled(gem.Effect),
            SkillCostMore(player, gem.Stats), scope, LightningCostShock(player, scope, casterReads, ownCostStats));
        if (skills.IsMovement(gem.Effect) && stats.GetValueOrDefault(Stat.DamagePlusPctWithMovementSkills) is int movementDamage and not 0)
            stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, stats.GetValueOrDefault(Stat.DamagePlusPct), movementDamage);
        if (gem.Stats.Count > 0 && ExpandSkillChargeStats(player, casterReads, gem.Stats) is { Count: > 0 } expanded)
            foreach (var (stat, bonus) in expanded)
                stats[stat] = ActorScale.Saturate((long)stats.GetValueOrDefault(stat) + bonus);
        int per450 = gem.Stats.GetValueOrDefault(ArmourAttackDamage.Per450Armour);
        int per700 = gem.Stats.GetValueOrDefault(Stat.AttackDamagePlusPctPer700PhysicalDamageReductionRating);
        if (per450 != 0 || per700 != 0)
        {
            int armour = Math.Max(0, casterReads.GetValueOrDefault(Stat.PhysicalDamageReductionRating));
            stats[Stat.AttackDamagePlusPct] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.AttackDamagePlusPct)
                + armour / 450 * (long)per450 + armour / 700 * (long)per700);
        }
        if (gem.Stats.GetValueOrDefault(Stat.DamagePlusPctPer100msDuration) is int perStep and not 0)
        {
            double seconds = IsVoltaxicBurst(skills.EffectId(gem.Effect))
                ? VoltaxicBurstDelaySeconds(player, gem.Effect, gem.Stats, casterReads)
                : SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    casterReads.GetValueOrDefault, gem.Stats.GetValueOrDefault, DurationKinds(player, gem.Effect));
            long steps = (long)Math.Floor(seconds * 10 + 1e-9);
            stats[Stat.DamagePlusPct] = ActorScale.Saturate(stats.GetValueOrDefault(Stat.DamagePlusPct) + steps * perStep);
        }
        if (manaPool >= 0)
        {
            AddManaPoolDamage(Stat.ArchmageGainLightningDamagePctOfMaxUnreservedMana,
                Stat.SpellMinimumAddedLightningDamage, Stat.SpellMaximumAddedLightningDamage);
            AddManaPoolDamage(Stat.FrostmageGainColdDamagePctOfMaxReservedMana,
                Stat.SpellMinimumAddedColdDamage, Stat.SpellMaximumAddedColdDamage);
        }
        void AddManaPoolDamage(uint percent, uint min, uint max)
        {
            int added = (int)Math.Clamp((long)manaPool * gem.Stats.GetValueOrDefault(percent) / 100, 0, int.MaxValue);
            if (added == 0) return;
            stats[min] = ActorScale.Add(min, stats.GetValueOrDefault(min), added);
            stats[max] = ActorScale.Add(max, stats.GetValueOrDefault(max), added);
        }
        int lifeCostChaos = PayableLifeCostDamage(player, gem.Effect, ownCostStats, stats, Stat.AddedChaosDamagePctLifeCostIfPayable);
        if (lifeCostChaos > 0)
        {
            stats[Stat.GlobalMinimumAddedChaosDamage] = ActorScale.Add(Stat.GlobalMinimumAddedChaosDamage,
                stats.GetValueOrDefault(Stat.GlobalMinimumAddedChaosDamage), lifeCostChaos);
            stats[Stat.GlobalMaximumAddedChaosDamage] = ActorScale.Add(Stat.GlobalMaximumAddedChaosDamage,
                stats.GetValueOrDefault(Stat.GlobalMaximumAddedChaosDamage), lifeCostChaos);
        }
        int shatteredPulse = stats.GetValueOrDefault(Stat.FreezingPulseDamagePlusPctIfEnemyShatteredRecently);
        if (shatteredPulse != 0 && skills.EffectId(gem.Effect) is ("FreezingPulse" or "FreezingPulseAltX" or "FreezingPulseAltY" or "FreezingPulseRoyale")
            && SkillDynamic.RecordBool(SkillDynamicKey.RecentShatteredEnemy,
                player.RecentEvents.Happened(StatConditions.ShatteredEnemy, AreaTime(player))))
            stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, stats.GetValueOrDefault(Stat.DamagePlusPct), shatteredPulse);
        int corpseDamage = GolemStat(gem.Stats, Stat.DamagePlusPctIfYouHaveConsumedACorpseRecently);
        if (corpseDamage != 0 && SkillDynamic.RecordBool(SkillDynamicKey.RecentConsumedCorpse,
                player.RecentEvents.Happened(StatConditions.ConsumedCorpse, AreaTime(player))))
            stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, stats.GetValueOrDefault(Stat.DamagePlusPct), corpseDamage);
        int globalMinionShare = PlayerMinionDamageShare(casterReads);
        int skillMinionShare = Math.Max(gem.Stats.GetValueOrDefault(Stat.ActiveSkillAdditiveMinionDamageModifiersApplyToAllDamageAtPctValue),
            casterReads.GetValueOrDefault(Stat.DominatingBlowAndAbsolutionAdditiveMinionDamageModifiersApplyToYouAt150PctValue) != 0
                && skills.EffectId(gem.Effect) is { } effect && (effect.StartsWith("Absolution", StringComparison.Ordinal)
                    || effect.StartsWith("DominatingBlow", StringComparison.Ordinal)) ? 150 : 0);
        if (skillMinionShare > 0)
        {
            // Only the strongest transfer applies. The character snapshot already carries the global share.
            long increased = (long)stats.GetValueOrDefault(Stat.MinionDamagePlusPct) * Math.Max(globalMinionShare, skillMinionShare) / 100
                - (long)casterReads.GetValueOrDefault(Stat.MinionDamagePlusPct) * globalMinionShare / 100;
            stats[Stat.DamagePlusPct] = ActorScale.Saturate(stats.GetValueOrDefault(Stat.DamagePlusPct) + increased);
        }
        if (skills.IsVaal(gem.Effect) && stats.GetValueOrDefault(Stat.VaalSkillDamagePlusPct) is int vaalDamage and not 0)
            stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, stats.GetValueOrDefault(Stat.DamagePlusPct), vaalDamage);
        if (charges is not null)
            foreach (var (type, count) in charges)
                if (Stats.Key($"current_removable_{Charges.Name(type)}_charges") is uint removable) stats[removable] = count;
        if (stats.GetValueOrDefault(Stat.ElementalHitNoPhysicalChaosDamage) != 0)
            ApplyElementalHitDamageStats(stats);
        if (totem && Stat.DamagePlusPct is var damage)
            stats[damage] = stats.GetValueOrDefault(damage) + GolemStat(stats, Stat.TotemDamagePlusPct);
        var placed = PlacedKind(gem);
        if (placed is { Trap: true } or { Mine: true })
        {
            uint placedDamage = placed.Mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct;
            long increased = (long)GolemStat(stats, placedDamage) + GolemStat(stats, Stat.TrapOrMineDamagePlusPct);
            if (increased != 0) stats[Stat.DamagePlusPct] = ActorScale.Saturate(stats.GetValueOrDefault(Stat.DamagePlusPct) + increased);
            if (GolemStat(stats, Stat.TrapAndMineMinimumAddedPhysicalDamage) is int physicalMin and not 0)
                stats[Stat.GlobalMinimumAddedPhysicalDamage] = ActorScale.Add(Stat.GlobalMinimumAddedPhysicalDamage,
                    GolemStat(stats, Stat.GlobalMinimumAddedPhysicalDamage), physicalMin);
            if (GolemStat(stats, Stat.TrapAndMineMaximumAddedPhysicalDamage) is int physicalMax and not 0)
                stats[Stat.GlobalMaximumAddedPhysicalDamage] = ActorScale.Add(Stat.GlobalMaximumAddedPhysicalDamage,
                    GolemStat(stats, Stat.GlobalMaximumAddedPhysicalDamage), physicalMax);
            if (placed.Mine && GolemStat(stats, Stat.MineAreaDamagePlusPctIfDetonatedMineRecently) is int recentArea and not 0
                && SkillDynamic.RecordBool(SkillDynamicKey.RecentDetonatedMine,
                    player.RecentEvents.Happened(StatConditions.DetonatedMine, AreaTime(player))))
                stats[Stat.AreaDamagePlusPct] = ActorScale.Add(Stat.AreaDamagePlusPct, GolemStat(stats, Stat.AreaDamagePlusPct), recentArea);
        }
        int Get(uint name) => name == Stat.IsAreaDamage && area is bool isArea ? isArea ? 1 : 0
            : name is var k ? stats.GetValueOrDefault(k) : 0;
        bool attack = SkillsFor(player).IsAttack(gem.Effect);
        var types = Supports.Of(gem.Effect)?.Types.ToHashSet() ?? [];
        // Union support-added skill types (e.g. Triggered, Duration) while keeping Area (7) off primary single-target
        // hits from supports such as Melee Splash unless the caller explicitly resolves an area/splash hit (area == true).
        foreach (var support in gem.Supports)
            foreach (int addedType in support.Effect.Added)
                if (addedType != 7 || area is true)
                    types.Add(addedType);
        // Trigger supports add Triggered to the spell and disallow direct casts. Placed skills use their own execution.
        bool applyTriggeredSpellPoison = !attack && !totem && placed is (false, false)
            && (Get(Stat.TriggeredSpellsPoisonOnHit) != 0 || Get(Stat.TriggeredSpellsAllDamageCanPoison) != 0)
            && skills.IsSpell(gem.Effect)
            && (types.Contains(36) || gem.Supports.Any(support => support.Effect.Added.Contains(36)));
        // Rain attacks have separate projectile-speed/number support tags, but their landing hits are projectiles.
        if (attack && Get(Stat.BaseIsProjectile) != 0
            && (ArrowRain(skills.EffectId(gem.Effect)) || skills.EffectId(gem.Effect) == VaalRainOfArrowsEffect))
            types.Add(2);
        if (IsStormRain(skills.EffectId(gem.Effect)) && Get(Stat.StormRainDamagePlusPct) is int stormRain and not 0)
            stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, Get(Stat.DamagePlusPct), stormRain);
        // Support-converted traps and mines receive the same hit modifiers as native placed skills.
        if (placed.Trap) types.Add(32);
        if (placed.Mine) types.Add(35);
        if (skills.IsRetaliation(gem.Effect))
        {
            if (Get(Stat.RetaliationSkillDamagePlusPct) is int retaliation and not 0)
                stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, Get(Stat.DamagePlusPct), retaliation);
            if (Get(Stat.RetaliationSkillsAllAilmentDurationPlusPct) is int retaliationDuration and not 0)
                stats[Stat.BaseAllAilmentDurationPlusPct] = ActorScale.Add(Stat.BaseAllAilmentDurationPlusPct,
                    Get(Stat.BaseAllAilmentDurationPlusPct), retaliationDuration);
            if (Get(Stat.CounterAttacksMinimumAddedColdDamage) is int coldMin and not 0)
                stats[Stat.GlobalMinimumAddedColdDamage] =
                    ActorScale.Saturate((long)Get(Stat.GlobalMinimumAddedColdDamage) + coldMin);
            if (Get(Stat.CounterAttacksMaximumAddedColdDamage) is int coldMax and not 0)
                stats[Stat.GlobalMaximumAddedColdDamage] =
                    ActorScale.Saturate((long)Get(Stat.GlobalMaximumAddedColdDamage) + coldMax);
        }
        // Physical Mastery: increased Physical Damage with skills whose cost includes Life (native, converted or split).
        if (Get(Stat.PhysicalDamagePlusPctIfSkillCostsLife) is int lifeCostPhysical and not 0 && SkillCostsLife(player, gem, stats, attack: skills.IsAttack(gem.Effect)))
            stats[Stat.PhysicalDamagePlusPct] = ActorScale.Add(Stat.PhysicalDamagePlusPct, Get(Stat.PhysicalDamagePlusPct), lifeCostPhysical);
        // A strike and the projectiles it releases each use their own damage modifiers.
        bool projectileStrike = IsLightningStrike(gem.Effect) || IsFrostBlades(gem.Effect);
        if (projectileStrike) types.Remove(projectile ? 19 : 2);
        if (wildStrike)
        {
            if (strikeFollowup) types.Remove(19);
            if (!projectile) types.Remove(2);
        }
        bool volcanicFissure = IsVolcanicFissure(gem.Effect);
        if (volcanicFissure) types.Remove(projectile ? 19 : 2);
        if (area is true) types.Add(7);
        else if (area is false) types.Remove(7);
        if (nonProjectileStatSet >= 0) types.Remove(2);
        if (area is true && IsGalvanicArrow(SkillsFor(player).EffectId(gem.Effect))
            && Get(Stat.GalvanicArrowAreaDamagePlusPct) is int galvanic and not 0)
            stats[Stat.AreaDamagePlusPct] = ActorScale.Saturate((long)Get(Stat.AreaDamagePlusPct) + galvanic);
        if (IsSmite(gem.Effect) && area is true && !meleeSplash) types.Remove(19);
        bool molten = GatewayProjectileSkillProfiles.IsMoltenStrike(SkillsFor(player).EffectId(gem.Effect));
        if (molten)
        {
            if (projectile) { types.Remove(19); types.Add(2); }
            else { types.Remove(2); if (area is not true) types.Remove(7); }
        }
        var plan = ManaStaffHitPlan(player, SkillHitPlan.ForSkill(skills, gem.Effect, gem.Level, gem.Quality), gem.Stats);
        if (gem.CapturedSpellBase is { } capturedBase && plan.Kind == SkillHitKind.Spell)
            plan = plan with { SpellBase = capturedBase };
        if (totem && projectileTotemLife is uint totemLife && plan.Kind == SkillHitKind.Spell
            && gem.Stats.GetValueOrDefault(Stat.InfernalBoltBaseFireDamagePctMaximumLife) is > 0 and var firePercent)
        {
            double fire = totemLife * (double)firePercent / 100;
            plan = plan with { SpellBase = plan.SpellBase.Add(DamageType.Fire, new(fire, fire)) };
        }
        if (plan.Kind == SkillHitKind.Spell
            && gem.Stats.GetValueOrDefault(Stat.ManaVoidGainPctMissingUnreservedManaAsBaseLightningDamage) is > 0 and var manaDamage
            && !totem && gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0 && !placed.Trap && !placed.Mine)
        {
            int unreservedMana = SkillDynamic.RecordInt(SkillDynamicKey.UnreservedMana, UnreservedMana(player));
            long currentMana = SkillDynamic.Record(SkillDynamicKey.PlayerMana, player.PlayerMana);
            long missing = Math.Max(0, (long)unreservedMana - currentMana);
            double lightning = Math.Floor(missing * (double)manaDamage / 100);
            plan = plan with { SpellBase = plan.SpellBase.Add(GameServer.Core.World.DamageType.Lightning, new(lightning, lightning)) };
        }
        bool extraBase = baseExtra is not null && plan.Kind == SkillHitKind.Spell;
        if (!plan.CanHit && !extraBase) return null;
        if (plan.Kind == SkillHitKind.Spell
            && gem.Stats.TryGetValue(Stat.SpellMinimumAddedPhysicalDamagePerActivePermanentMinion, out int communionMinimum)
            && casterReads.GetValueOrDefault(Stat.NumberOfActivePermanentMinions) is > 0 and var permanentMinions)
        {
            int communionMaximum = gem.Stats.GetValueOrDefault(Stat.SpellMaximumAddedPhysicalDamagePerActivePermanentMinion);
            stats[Stat.SpellMinimumAddedPhysicalDamage] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.SpellMinimumAddedPhysicalDamage) + (long)communionMinimum * permanentMinions);
            stats[Stat.SpellMaximumAddedPhysicalDamage] = ActorScale.Saturate(
                (long)stats.GetValueOrDefault(Stat.SpellMaximumAddedPhysicalDamage) + (long)communionMaximum * permanentMinions);
        }
        bool secondary = plan.Kind == SkillHitKind.Secondary;
        if (!attack && !totem && !secondary && placed is (false, false)
            && Get(Stat.SpellsYouCastGainAddedPhysicalDamagePctLifeCostIfPayable) > 0
            && skills.IsSpell(gem.Effect) && Get(Stat.IsTotem) == 0 && TriggerOnlyReason(player, gem) is null)
        {
            int physical = PayableLifeCostDamage(player, gem.Effect, ownCostStats, stats,
                Stat.SpellsYouCastGainAddedPhysicalDamagePctLifeCostIfPayable);
            if (physical > 0)
            {
                stats[Stat.GlobalMinimumAddedPhysicalDamage] = ActorScale.Add(Stat.GlobalMinimumAddedPhysicalDamage,
                    Get(Stat.GlobalMinimumAddedPhysicalDamage), physical);
                stats[Stat.GlobalMaximumAddedPhysicalDamage] = ActorScale.Add(Stat.GlobalMaximumAddedPhysicalDamage,
                    Get(Stat.GlobalMaximumAddedPhysicalDamage), physical);
            }
        }
        var attackWeapon = attack ? weapon ?? WeaponFor(player) : null;
        var coefficients = skills.DamageCoefficients(gem.Effect, gem.Level, nonProjectileStatSet);
        double addedDamageEffectiveness = attackWeapon is not null && !secondary ? coefficients.Added / 10000d
            : AddedEffectiveness(player, gem.Effect, gem.Level);
        int attackAccuracy = attackWeapon is null || secondary ? 0 : WeaponAccuracyFor(player, weapon, casterReads, gem.Stats, gem.Effect);
        var spellBase = secondary || attackWeapon is null
            ? plan.SpellBaseWith(Get) : GameServer.Core.World.DamagePacket.Empty;
        if (GatewayProjectileSkillProfiles.IsForbiddenRite(skills.EffectId(gem.Effect)))
        {
            var (life, shield) = ForbiddenRitePools(player, projectileTotemLife, placed.Trap || placed.Mine);
            double chaos = (life * (double)Get(Stat.SkillBaseChaosDamagePctMaximumLife)
                + shield * (double)Get(Stat.SkillBaseChaosDamagePctMaximumEnergyShield)) / 100d;
            spellBase = spellBase.Add(GameServer.Core.World.DamageType.Chaos, new(chaos, chaos));
            stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, Get(Stat.DamagePlusPct),
                Get(Stat.ForbiddenRiteDamagePlusPct));
        }
        int traumaMeleeMore = 0;
        int traumaStacks = 0;
        if (attackWeapon is not null && !secondary && WeaponAttributeDamage.Armed(attackWeapon))
        {
            int traumaMin = stats.GetValueOrDefault(Stat.AttackMinimumAddedPhysicalDamageWithWeaponsPerTrauma);
            int traumaMax = stats.GetValueOrDefault(Stat.AttackMaximumAddedPhysicalDamageWithWeaponsPerTrauma);
            traumaMeleeMore = types.Contains(19) ? stats.GetValueOrDefault(Stat.SupportTraumaMeleeDamagePlusPctFinalPerTrauma) : 0;
            if (traumaMin != 0 || traumaMax != 0 || traumaMeleeMore != 0)
            {
                traumaStacks = CurrentTraumaCount(player, ProjectileWorldTime(player));
                if (SkillDynamic.Tracker is not null)
                    SkillDynamic.RecordInt(SkillDynamicKey.TraumaStacks, traumaStacks);
                if (traumaStacks > 0)
                {
                    if (traumaMin != 0)
                        stats[Stat.AttackMinimumAddedPhysicalDamage] = ActorScale.Saturate(
                            (long)stats.GetValueOrDefault(Stat.AttackMinimumAddedPhysicalDamage) + (long)traumaMin * traumaStacks);
                    if (traumaMax != 0)
                        stats[Stat.AttackMaximumAddedPhysicalDamage] = ActorScale.Saturate(
                            (long)stats.GetValueOrDefault(Stat.AttackMaximumAddedPhysicalDamage) + (long)traumaMax * traumaStacks);
                }
            }
        }
        var raw = secondary ? SecondaryRawHit(player, gem, spellBase, Get)
            : attackWeapon is not null
            ? SupportedAttackDamage.Raw(attackWeapon, Get, new(attackAccuracy),
                coefficients.Base, coefficients.Added, melee: types.Contains(19) && !SkillsFor(player).RequiresShield(gem.Effect))
            : DamageStats.RawAdded(extraBase ? spellBase.Add(baseExtra!) : spellBase, Get, spell: true, addedDamageEffectiveness);
        int chaosPerManaCost = Get(Stat.AddedChaosDamagePctManaCostIfPayable);
        int coldPerManaCost = Get(Stat.AddedColdDamagePctManaCostIfPayable);
        if ((chaosPerManaCost > 0 || coldPerManaCost > 0) && !secondary
            && SkillCostLocked(player, gem.Effect, ownCostStats, stats, out uint quotedManaCost,
                out _, out uint shieldCost, out _, out _, quoteOnly: true))
        {
            ulong capacity = (uint)SkillDynamic.RecordInt(SkillDynamicKey.UnreservedMana, UnreservedMana(player));
            if (Get(Stat.SpendEnergyShieldForCostsBeforeMana) != 0
                || Get(Stat.VirtualSpendEnergyShieldForCostsBeforeMana) != 0 || Get(Stat.KeystoneEldritchBattery) != 0)
            {
                long maximumEnergyShield = SkillDynamic.Record(SkillDynamicKey.EnergyShieldMaximum, player.EnergyShield.Maximum);
                capacity += (uint)Math.Max(0L, maximumEnergyShield - shieldCost);
            }
            if (quotedManaCost > 0 && quotedManaCost <= capacity)
            {
                if (chaosPerManaCost > 0)
                {
                    double chaos = (long)quotedManaCost * chaosPerManaCost / 100d * addedDamageEffectiveness;
                    raw = raw.Add(DamageType.Chaos, new(chaos, chaos));
                }
                if (coldPerManaCost > 0)
                {
                    double cold = (long)quotedManaCost * coldPerManaCost / 100d * addedDamageEffectiveness;
                    raw = raw.Add(DamageType.Cold, new(cold, cold));
                }
            }
        }
        if (attackWeapon is not null && !secondary
            && gem.Stats.GetValueOrDefault(Stat.BloodPriceGainPctMaximumLifeAsAddedPhysicalDamageWithWeaponsWhileOnLowLife)
                is > 0 and var bloodthirst
            && !totem && !placed.Trap && !placed.Mine && CriticalOnLowLife(player, casterReads))
        {
            if (WeaponAttributeDamage.Armed(attackWeapon) && !skills.RequiresShield(gem.Effect) && player.PlayerMaxLife > 0)
            {
                double physical = (long)player.PlayerMaxLife * bloodthirst / 100d * addedDamageEffectiveness;
                raw = raw.Add(DamageType.Physical, new(physical, physical));
            }
            int qualityDamage = gem.Stats.GetValueOrDefault(Stat.DamagePlusPctWhenOnLowLife);
            if (qualityDamage != 0)
                stats[Stat.DamagePlusPct] = ActorScale.Add(Stat.DamagePlusPct, Get(Stat.DamagePlusPct), qualityDamage);
        }
        if (traumaMeleeMore != 0 && traumaStacks > 0)
            raw = raw.Scale(Math.Max(0, 1 + (long)traumaMeleeMore * traumaStacks / 100d));
        if (!attack && !secondary && gem.Stats.GetValueOrDefault(Stat.SpellBaseFireDamagePctMaximumLife) is int lifePct and > 0)
        {
            uint life = skills.EffectId(gem.Effect) is CorpseBodyswapEffect or BodyswapSacrificeEffect or BodyswapTriggeredEffect
                ? projectileTotemLife ?? (placed.Trap || placed.Mine ? 1u : player.PlayerMaxLife)
                : player.PlayerMaxLife;
            double fire = (long)life * lifePct / 100d;
            raw = raw.Add(GameServer.Core.World.DamageType.Fire, new(fire, fire));
        }
        if (!attack && !secondary && gem.Stats.GetValueOrDefault(Stat.GainPctOfBaseWandDamageAsAddedSpellDamage) is > 0 and var wandPct)
            raw = AddSpellslingerWandDamage(player, raw, wandPct * AddedEffectiveness(player, gem.Effect, gem.Level) / 100d);
        if (!attack && !secondary && Get(Stat.KeystoneBattlemage) != 0
            && WeaponIn(player, ActiveMainHand(player))?.LocalDamage is { } mainHandDamage)
            raw = raw.Add(mainHandDamage.Scale(AddedEffectiveness(player, gem.Effect, gem.Level)));
        if (!attack && !secondary && Get(Stat.GainPctOfTwoHandWeaponPhysicalDamageAsAddedSpellDamage) is > 0 and var spellbound
            && ActiveMainHand(player) is { } spellboundWeapon && WeaponTypeDamage.TwoHanded(spellboundWeapon.Type?.Class)
            && WeaponIn(player, spellboundWeapon)?.LocalDamage is { } weaponDamage)
            raw = raw.Add(DamageType.Physical,
                weaponDamage[DamageType.Physical].Scale(spellbound * addedDamageEffectiveness / 100d));
        if (!attack && !secondary && addedChaos > 0)
            raw = raw.Add(GameServer.Core.World.DamageType.Chaos,
                new GameServer.Core.World.DamageRange(addedChaos, addedChaos).Scale(AddedEffectiveness(player, gem.Effect, gem.Level)));
        if ((projectileStrike || volcanicFissure) && projectile)
            raw = raw.Scale(Math.Max(0, 1 + Get(Stat.ActiveSkillHitAilmentDamageWithProjectilePlusPctFinal) / 100.0));
        // Spellblade: a supported spell gains a share of the one-hand melee weapon's damage as added spell damage,
        // scaled by the spell's damage effectiveness like any other added damage.
        if (!attack && !secondary && Get(Stat.SupportSpellWeaponDamageGainPctOfOneHandMeleeWeaponDamageAsAddedSpellDamage) is int bladeGain and > 0)
        {
            if (ActiveMainHand(player) is { Type: { } bladeType } bladeHand && OneHandMelee(bladeType))
            {
                var offHand = ActiveOffHand(player);
                var offWeapon = WeaponIn(player, offHand);
                long gain = (long)bladeGain * (offWeapon is null ? 100 : 60);
                double effectiveness = AddedEffectiveness(player, gem.Effect, gem.Level);
                // Only the item's damage transfers; global additions and attack-only grants are not weapon damage.
                // Floor each hand's transfer before spell effectiveness. Keep the percentage numerator integral
                // until division so a floating-point multiplier cannot move a whole-number endpoint below its floor.
                void AddWeapon(SkillCatalog.Unarmed blade)
                {
                    foreach (var (type, range) in blade.LocalDamage!.Components)
                        raw = raw.Add(type, new GameServer.Core.World.DamageRange(
                            Math.Floor(range.Min * gain / 10_000d),
                            Math.Floor(range.Max * gain / 10_000d)).Scale(effectiveness));
                }
                AddWeapon(WeaponIn(player, bladeHand)!);
                if (offHand is { Type: { } offType } && OneHandMelee(offType))
                    AddWeapon(offWeapon!);
            }
        }
        if (!attack && !secondary && gem.Stats.GetValueOrDefault(Stat.GainPctOfBaseDaggerDamageAsAddedSpellDamage) is > 0 and var daggerGain)
            raw = raw.Add(BladeBlastDaggerDamage(player, daggerGain).Scale(AddedEffectiveness(player, gem.Effect, gem.Level)));
        if (molten && projectile && Get(Stat.ActiveSkillHitAilmentDamageWithProjectilePlusPctFinal) is int projFinal and not 0)
            raw = raw.Scale(Math.Max(0, 1 + projFinal / 100.0));
        if (totem && Get(Stat.SupportTotemDamagePlusPctFinal) is int supportTotemMore and not 0)
            raw = raw.Scale(Math.Max(0, 1 + supportTotemMore / 100d));
        if (totem && Get(Stat.SupportAncestorSlamTotemDamagePlusPctFinal) is int earthbreakerMore and not 0)
            raw = raw.Scale(Math.Max(0, 1 + earthbreakerMore / 100d));
        if (totem && Get(Stat.StygianSpireTotemDamagePlusPctFinalPerMaximumTotem) is int totemMore and not 0)
            raw = raw.Scale(TotemDamageMorePerAllowance(player, gem.Effect, gem.Stats, stats, totemMore));
        // Phase Run's damage buff: more physical damage for the player's own melee attacks (a totem's are not its own).
        if (attack && !totem && types.Contains(19) && Get(Stat.PhaseRunMeleePhysicalDamagePlusPctFinal) is int phase and not 0)
            raw = raw.Add(GameServer.Core.World.DamageType.Physical,
                raw[GameServer.Core.World.DamageType.Physical].Scale(Math.Max(-1, phase / 100.0)));
        // The Frenzy gem's "5% more Attack Damage per Frenzy Charge": its hit and the ailments from it.
        if (attack && Get(Stat.FrenzySkillAttackDamagePlusPctFinalPerFrenzyCharge) is int frenzyMore and not 0)
            raw = raw.Scale(Math.Max(0, 1 + (double)frenzyMore * Get(Stat.CurrentFrenzyCharges) / 100));
        // Manaforged Arrows: "Supported Skills deal 1% more Damage with Hits and Ailments per 1 Mana Cost".
        if (Get(Stat.SupportManaforgedArrowsDamagePlusPctFinalPerManaSpent) is int manaforgedPerMana and not 0
            && !Lifetap.ConvertsCostToLife(gem.Stats, stats, attack)
            && !NoManaCostFor(player, Get(Stat.NoManaCost)))
        {
            int manaCost = Math.Max(0, Get(Stat.ManaCost));
            int split = Math.Clamp(Get(Stat.BaseSkillCostLifeInsteadOfManaPct)
                + (attack ? Get(Stat.BaseAttackSkillCostLifeInsteadOfManaPct) : 0), 0, 100);
            if (split > 0 && gem.Stats.TryGetValue(Stat.ManaCost, out int baseMana))
                (manaCost, _, _) = ManaRecoveryRules.SplitCostToLife(baseMana, Get, skills.IsChannelled(gem.Effect),
                    ScopedManaCostMore(player, SkillCostMore(player, gem.Stats), skills.HasType(gem.Effect, "Lightning"), Get), split);
            if (manaCost > 0)
                raw = raw.Scale(Math.Max(0, 1 + (double)manaforgedPerMana * manaCost / 100.0));
        }
        if (SanguineBargainMore(player, gem.Effect, ownCostStats, stats, attack) is var sanguineMore && sanguineMore != 1)
            raw = raw.Scale(sanguineMore);
        if (IsDischarge(skills.EffectId(gem.Effect)) && Get(Stat.DischargeDamagePlusPctFinal) is int dischargeMore and not 0)
            raw = raw.Scale(Math.Max(0, 1 + dischargeMore / 100d));
        if (skills.EffectId(gem.Effect) is "RollingMagma" or "RollingMagmaAltX" or "RollingMagmaAltY" or "RollingMagmaRoyale"
            && Get(Stat.ThresholdJewelMagmaOrbDamagePlusPctFinal) is int magmaMore and not 0)
            raw = raw.Scale(Math.Max(0, 1 + magmaMore / 100d));
        if (gem.Stats.GetValueOrDefault(Stat.ActiveSkillDamagePlusPctFinal) is int skillDamage and not 0)
            raw = raw.Scale(Math.Max(0, 1 + skillDamage / 100d));
        if (skills.IsVaal(gem.Effect) && Get(Stat.SoulRipperVaalSkillDamagePlusPctFinal) is int vaalMore and not 0)
            raw = raw.Scale(Math.Max(0, 1 + vaalMore / 100d));
        var modifiers = new List<(uint Id, int Value)>();
        foreach (var support in gem.Supports)
            foreach (var s in support.Stats)
                if (dead || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
                    modifiers.Add((s.Key, s.Value));
        if (gem.Stats.TryGetValue(Stat.BloodSandStanceMeleeSkillsAreaDamagePlusPctFinal, out int sand))
            modifiers.Add((Stat.BloodSandStanceMeleeSkillsAreaDamagePlusPctFinal, sand));
        // Elemental Overload's per-skill window (see WithElementalOverload): this skill's hits and ailments, including a
        // totem's or a trap's use of it, gain the bonus while its own eight-second crit window is open.
        if (HasElementalOverload(stats) && SkillsFor(player).EffectId(gem.Effect) is { } overloadEffect)
        {
            double overloadNow = AreaTime(player);
            if (SkillDynamic.Tracker is not null)
                SkillDynamic.Record(SkillDynamicKey.ElementalOverloadWindows,
                    player.RecentEvents.ActiveSkillCritFingerprint(overloadNow));
            if (player.RecentEvents.SkillCritRecently(overloadEffect, overloadNow))
                stats[Stat.KeystoneElementalOverloadDamagePlusPctFinal] = 40;
        }
        if (gem.PrismaticBurstElement is { } burstElement
            && gem.Stats.GetValueOrDefault(Stat.PrismaticBurstUnchosenTypeDamageMinus100PctFinal) != 0)
            raw = raw.Select((type, range) => type == burstElement ? range : default);
        Func<uint, int> hitStats = attackWeapon is null || secondary ? Get : SupportedAttackDamage.HitModifiers(attackWeapon, Get, attackAccuracy);
        if (iceShot && area is true) stats[Stat.SkillPhysicalDamagePctToConvertToCold] = 100;
        var conversion = DamageStats.Conversion(stats, Stats, secondary ? null : attack);
        if (attackWeapon is not null && !secondary)
            SupportedAttackDamage.WithWeaponGains(conversion, attackWeapon, Get);
        bool meleeWeaponHit = attack && types.Contains(19) && !projectile && !SkillsFor(player).RequiresShield(gem.Effect);
        int burningWeaponModifier = attackWeapon is not null && !secondary && types.Contains(19) && !projectile
            && !totem && !placed.Trap && !placed.Mine && !skills.RequiresShield(gem.Effect)
            ? BurningWeaponMeleeModifier(attackWeapon) : 0;
        return new(raw, hitStats, conversion, attack,
            Melee: attack && types.Contains(19), Area: attack ? (iceShot && area is bool iceArea ? iceArea : types.Contains(7))
                : Get(Stat.IsAreaDamage) != 0,
            Projectile: attack ? types.Contains(2) : Get(Stat.BaseIsProjectile) != 0, modifiers, types, plan, caster,
            WieldingWand: attackWeapon?.WieldingWand == true, WieldingBow: attackWeapon?.Bow == true, Secondary: secondary, ActiveSkill: SkillPoisonStats.ActiveSkillId(gem.Effect))
        {
            FrozenStats = stats.ToDictionaryUntracked(),
            TrackedCaster = tracker is null ? null : casterReads,
            ApplyTriggeredSpellPoison = applyTriggeredSpellPoison,
            AddedDamageEffectiveness = addedDamageEffectiveness,
            WeaponIncreased = attackWeapon is not null && !secondary ? SupportedAttackDamage.WeaponIncrease(attackWeapon, Get,
                gem.Stats.GetValueOrDefault(Stat.BaseProjectileSpeedPlusPct), meleeWeaponHit)
                : !attack && !secondary && Get(Stat.SpellStaffDamagePlusPct) is int staff and not 0
                    && WeaponTypeDamage.FamilyOf(WeaponFor(player).ItemClass) == "staff" ? staff : 0,
            WeaponTypedIncreases = attackWeapon is null || secondary ? default : WeaponTypeDamage.Of(attackWeapon, Get, meleeWeaponHit),
            WeaponStats = secondary ? null : attackWeapon?.LocalSources,
            WeaponClass = secondary ? null : attackWeapon?.ItemClass,
            BurningWeaponMeleeModifier = burningWeaponModifier,
            BurningWeaponMeleeBonus = BurningWeaponMeleeBonusAt(player, burningWeaponModifier),
            Armed = attackWeapon is not null && !secondary && WeaponAttributeDamage.Armed(attackWeapon),
            ReleaseAilmentMore = gem.Stats.ContainsKey(Stat.SupportOverheatAilmentDamagePlusPctFinalPer3FortificationConsumed)
                ? OverheatAilmentMore(player, skillId) : 1,
            Claw = attackWeapon is not null && !secondary
                && WeaponIdentity.CountsAs(attackWeapon.ItemClass, attackWeapon.LocalSources, "Claw"),
            Dead = dead,
        };
    }

    public static GameServer.Core.World.DamagePacket SupportedHitFor(Player player, ushort skillId, bool suppress, bool? area = null,
        SkillCatalog.Unarmed? weapon = null, IReadOnlyDictionary<ChargeType, int>? charges = null, long additionalIncreased = 0, bool projectile = false, int addedChaos = 0)
        => SupportedHitInputsFor(player, skillId, area, weapon, charges, projectile: projectile, addedChaos: addedChaos) is { } inputs
            ? SupportedHitFrom(inputs, suppress, additionalIncreased) : GameServer.Core.World.DamagePacket.Empty;

    // The supported hit from inputs already worked out (GemSkills reads one gem's inputs once for its hit and ailment rows).
    public static GameServer.Core.World.DamagePacket SupportedHitFrom(SupportedHitInputs inputs, bool suppress,
        long additionalIncreased = 0) => SupportedHitFrom(inputs, suppress, default(DamageRange), additionalIncreased);

    // A failed chance-only roll resolves to the same conversion; returning the same inputs keeps the callers'
    // ReferenceEquals shortcut, so the hit is not rebuilt for that target.
    internal static SupportedHitInputs ResolveRandomElementInputs(SupportedHitInputs inputs, Random random) =>
        inputs.Conversion.HasRandomElementGain
        && inputs.Conversion.ResolveRandomElement(random) is var resolved
        && !ReferenceEquals(resolved, inputs.Conversion)
            ? inputs with { Conversion = resolved }
            : inputs;

    static DamagePacket SupportedHitFrom(SupportedHitInputs inputs, bool suppress,
        DamageRange addedPhysical, long additionalIncreased = 0, TargetContact contact = default)
    {
        var raw = addedPhysical.IsZero ? inputs.Raw : AddRetyped(inputs.Raw, DamageType.Physical,
            addedPhysical.Scale(inputs.AddedDamageEffectiveness), inputs.Get);
        int HitStat(uint key) => TargetHitStat(key, inputs.Get(key), contact);
        var hit = PlayerHitDamage.Resolve(raw, WeaponAttributeDamage.Read(inputs.Armed, HitStat), inputs.Conversion, spell: !inputs.Attack && !inputs.Secondary,
            melee: inputs.Melee, area: inputs.Area, projectile: inputs.Projectile,
            supportModifiers: inputs.Modifiers, skillTypes: inputs.Types,
            wieldingBow: inputs.WieldingBow, wieldingWand: inputs.WieldingWand, retaliation: inputs.Attack && inputs.Types.Contains(120),
            secondary: inputs.Secondary, additionalIncreased: additionalIncreased + inputs.WeaponIncreased,
            additional: inputs.WeaponTypedIncreases, trackPhysicalOrigin: inputs.Melee && !inputs.Secondary
                && inputs.Get(Stat.SupportBloodlustMeleePhysicalDamagePlusPctFinalVsBleedingEnemies) != 0,
            typedMore: inputs.Types.Contains(101) ? types => CombatFocusMore(types, inputs.Get) : null);
        if (inputs.Attack) hit = GameEvents.WithAttackHit(Volatility.Apply(RageStats.ApplyAttack(hit, inputs.Get), inputs.Get), inputs.Get);
        if (inputs.Melee && !inputs.Secondary)
        {
            hit = WithVaalWarchiefBuff(hit, inputs.Get);
            if (inputs.BurningWeaponMeleeBonus != 0)
                hit = hit.Scale(Math.Max(0, 1 + inputs.BurningWeaponMeleeBonus / 100d));
        }
        double intensityMore = SupportedHitIntensityMore(inputs);
        if (intensityMore != 1) hit = hit.Scale(intensityMore);
        hit = ApplyRoilingTempest(hit, inputs.Get);
        hit = contact.ApplyTypedMore(hit);
        return suppress ? new SkillDamageContext(inputs.Plan.Kind, inputs.TrackedCaster ?? inputs.Caster).Hit(hit) : hit;
    }

    static DamagePacket ApplyRoilingTempest(DamagePacket hit, Func<uint, int> get)
        => get(Stat.KeystoneLightningPurist) == 0 ? hit : hit.Select((type, range) =>
            type == DamageType.Lightning ? new DamageRange(range.Min * .5, range.Max * 1.25) : range);

    static double SupportedHitIntensityMore(SupportedHitInputs inputs)
    {
        double intensityMore = 1;
        if (inputs.Projectile)
            intensityMore *= Math.Max(0, 1 + inputs.Get(Stat.SupportGreaterProjectileIntensityProjectileDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + inputs.Get(Stat.SupportGreaterProjectileIntensityProjectileDamagePlusPctFinalFromIntensity) / 100d);
        if (inputs.Area)
            intensityMore *= Math.Max(0, 1 + inputs.Get(Stat.AreaDamagePlusPctFinalFromSpellBoostCharges) / 100d);
        return intensityMore;
    }

    // The damaging-ailment rows of a supported skill's hit in one context (AilmentPanelStats): the main or off hand of
    // an attack with that hand's weapon, or a spell's / secondary-damage skill's hit.
    public static List<(uint Stat, int Value)> SupportedAilmentRows(Player player, ushort skillId, string hand,
        SkillCatalog.Unarmed? weapon = null, long additionalIncreased = 0, bool projectile = false, int addedChaos = 0)
        => SupportedHitInputsFor(player, skillId, weapon: weapon, projectile: projectile, addedChaos: addedChaos) is { } inputs
            ? SupportedAilmentRowsFrom(inputs, hand, additionalIncreased) : [];

    public static List<(uint Stat, int Value)> SupportedAilmentRowsFrom(SupportedHitInputs inputs, string hand,
        long additionalIncreased = 0) =>
        SupportedAilmentRowsFrom(inputs, hand, additionalIncreased, capturePoisonAgainstVines: false);

    internal static List<(uint Stat, int Value)> SupportedAilmentRowsFrom(SupportedHitInputs inputs, string hand,
        long additionalIncreased, bool capturePoisonAgainstVines)
    {
        return AilmentPanelStats.Compute(AilmentContext(inputs, hand) with { CapturePoisonAgainstVines = capturePoisonAgainstVines },
            inputs.Raw, inputs.Conversion, inputs.Get,
            additionalIncreased);
    }

    static AilmentPanelStats.Context AilmentContext(SupportedHitInputs inputs, string hand) =>
        new(inputs.Secondary ? "secondary" : hand, Spell: !inputs.Attack && !inputs.Secondary, inputs.Melee, inputs.ActiveSkill)
        {
            WeaponStats = inputs.WeaponStats,
            Dead = inputs.Dead,
            AilmentSourceType = inputs.AilmentSourceType,
            Prismatic = inputs.Types.Contains(101),
            TriggeredSpell = !inputs.Attack && !inputs.Secondary && inputs.Types.Contains(36),
            AllDamageWithTriggeredSpell = inputs.ApplyTriggeredSpellPoison && inputs.Get(Stat.TriggeredSpellsAllDamageCanPoison) != 0,
        };
    public static AttackAccuracyProfile SupportedAccuracy(Player player, ushort skillId) =>
        SupportedAccuracy(player, skillId, extraIncreased: 0);

    internal static AttackAccuracyProfile SupportedAccuracy(Player player, ushort skillId, long extraIncreased)
    {
        var gem = SupportedSkill(player, skillId);
        var playerStats = CharacterPlayerStats(player);
        var local = UsesShieldAccuracy(SkillsFor(player), gem.Effect) ? null : MainHandLocalSources(player);
        return AttackAccuracyProfile.From(player.Pools, playerStats, Stats, gem.Stats, local)
            with { Rating = WeaponAccuracyFor(player, null, playerStats, gem.Stats, gem.Effect, extraIncreased) };
    }

    public static int SupportedCriticalChance(Player player, ushort skillId) => SupportedCriticalChanceFor(player, skillId, false);

    // A release retains the unprohibited offensive chance; the hit evaluates current owner prohibitions separately.
    public static int SupportedReleaseCriticalChance(Player player, ushort skillId) => SupportedCriticalChanceFor(player, skillId, true);

    // extraIncrease: a target condition's increase (critical_strike_chance_+%_vs_blinded_enemies, Game's Blind.cs).
    // weaponCritical: the swinging hand's weapon base (AttackHands' off hand) in the main hand's place.
    public static int SupportedCriticalChanceFor(Player player, ushort skillId, bool release, long extraIncrease = 0,
        int? weaponCritical = null) =>
        SupportedCriticalChanceFor(player, skillId, release, extraIncrease, weaponCritical, extraBaseCrit: 0);

    internal static int SupportedCriticalChanceFor(Player player, ushort skillId, bool release, long extraIncrease,
        int? weaponCritical, int extraBaseCrit, bool projectileContact = false) =>
        SupportedCriticalChanceFor(player, SupportedSkill(player, skillId), release, extraIncrease, weaponCritical,
            extraBaseCrit, null, projectileContact);

    static long SkillTypeCriticalIncrease(Player player, SupportedGem gem, Func<uint, int> Player, Func<uint, int> Own)
    {
        long extraIncrease = 0;
        // Inspiration: "Supported Skills have (6-11)% increased Critical Strike Chance per Inspiration Charge".
        int inspirationCharges = SkillDynamic.RecordInt(SkillDynamicKey.InspirationCharges, player.SupportGems.InspirationCharges);
        if (inspirationCharges > 0
            && Stat.CriticalStrikeChancePlusPctPerRighteousCharge is var chargeCrit)
            extraIncrease += (long)gem.Stats.GetValueOrDefault(chargeCrit) * inspirationCharges;
        var skills = SkillsFor(player);
        var placed = PlacedKind(gem);
        if (skills.IsVaal(gem.Effect))
            extraIncrease += (long)Own(Stat.VaalSkillCriticalStrikeChancePlusPct) + Player(Stat.VaalSkillCriticalStrikeChancePlusPct);
        // The per-use critical chance families read the skill's own tags, not the hit: a totem skill by its
        // resolved is_totem, a mine/trap by PlacedKind. They join extraIncrease, which both branches fold in.
        if (gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0)
            extraIncrease += (long)Player(Stat.TotemCriticalStrikeChancePlusPct) + Own(Stat.TotemCriticalStrikeChancePlusPct);
        if (placed.Mine)
        {
            extraIncrease += (long)Player(Stat.MineCriticalStrikeChancePlusPct) + Own(Stat.MineCriticalStrikeChancePlusPct);
            if (Own(Stat.MineCriticalStrikeChancePlusPctPerPowerCharge) is int minePerPower and not 0)
                extraIncrease += (long)minePerPower * Player(Stat.CurrentPowerCharges);
        }
        else if (placed.Trap)
            extraIncrease += (long)Player(Stat.TrapCriticalStrikeChancePlusPct) + Own(Stat.TrapCriticalStrikeChancePlusPct);
        // The per-type critical chance families join the same extraIncrease, before the attack branch so attacks
        // take them too (the sigil line below sits on the spell path only). "with elemental skills" counts once
        // whenever Fire, Cold or Lightning is present, matching SupportedCriticalMultiplier.
        bool fire = skills.HasType(gem.Effect, "Fire");
        bool cold = skills.HasType(gem.Effect, "Cold");
        bool lightning = skills.HasType(gem.Effect, "Lightning");
        if (fire) extraIncrease += (long)Player(Stat.FireCriticalStrikeChancePlusPct) + Own(Stat.FireCriticalStrikeChancePlusPct);
        if (cold) extraIncrease += (long)Player(Stat.ColdCriticalStrikeChancePlusPct) + Own(Stat.ColdCriticalStrikeChancePlusPct);
        if (lightning) extraIncrease += (long)Player(Stat.LightningCriticalStrikeChancePlusPct) + Own(Stat.LightningCriticalStrikeChancePlusPct);
        if (skills.HasType(gem.Effect, "Chaos"))
            extraIncrease += (long)Player(Stat.ChaosCriticalStrikeChancePlusPct) + Own(Stat.ChaosCriticalStrikeChancePlusPct);
        if (fire || cold || lightning)
            extraIncrease += (long)Player(Stat.ElementalCriticalStrikeChancePlusPct) + Own(Stat.ElementalCriticalStrikeChancePlusPct);
        return extraIncrease;
    }

    static readonly RuleTable<SkillCatalog, System.Collections.Concurrent.ConcurrentDictionary<int, bool>> SecondaryCriticalEffects = new();

    static bool IsSecondaryCriticalSkill(SkillCatalog skills, int effect, SkillHitPlan hitPlan) =>
        hitPlan.Kind == SkillHitKind.Secondary || skills.EffectId(effect) == "DetonateDeadAltX";

    static bool IsSecondaryCriticalEffect(SkillCatalog skills, int effect) =>
        SecondaryCriticalEffects.GetValue(skills, static _ => new()).GetOrAdd(effect,
            static (row, catalog) => catalog.EffectId(row) == "DetonateDeadAltX"
                || SkillHitPlan.ForSkill(catalog, row, 1).Kind == SkillHitKind.Secondary,
            skills);

    static int SupportedCriticalChanceFor(Player player, SupportedGem gem, bool release, long extraIncrease,
        int? weaponCritical, int extraBaseCrit, IReadOnlyDictionary<uint, int>? caster, bool projectileContact = false,
        Action<Func<long, int>>? captureAttackChance = null)
    {
        var skills = SkillsFor(player);
        var hitPlan = SkillHitPlan.ForSkill(skills, gem.Effect, gem.Level, gem.Quality);
        bool secondary = IsSecondaryCriticalSkill(skills, gem.Effect, hitPlan);
        // Scavenging rolls a secondary hit from corpse life instead of a fixed damage range.
        if (!hitPlan.CanHit && gem.Stats.GetValueOrDefault(Stat.InfernalBoltBaseFireDamagePctMaximumLife) <= 0
            && !secondary) return 0;
        var playerStats = caster ?? FinalStatView(player, BuildScopeOf(player)?.CurrentTracker);
        int Own(uint name) => release && IsCriticalProhibition(name) ? 0
            : gem.Stats.GetValueOrDefault(name);
        int Player(uint name) => release && IsCriticalProhibition(name) ? 0
            : playerStats.GetValueOrDefault(name);
        Int128 totalExtra = (Int128)extraIncrease + SkillTypeCriticalIncrease(player, gem, Player, Own);
        bool isAttack = skills.IsAttack(gem.Effect);
        if (!release && CriticalProhibitedBy(playerStats, isAttack, gem.Stats)) return 0;
        if (isAttack)
        {
            if (Own(Stat.CriticalStrikeChancePlusPctPerEnduranceCharge) is int perEndurance and not 0)
                totalExtra += (Int128)perEndurance * Player(Stat.CurrentEnduranceCharges);
            if (weaponCritical is null && !skills.RequiresShield(gem.Effect) && Player(Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance) != 0)
                return DisplayedCriticalChance(player, Player(Stat.OverrideMainHandCriticalStrikeChancePctFromCriticalLink), Player);
            var weapon = WeaponProfileFor(player, activeSet: true);
            int basis;
            if (skills.RequiresShield(gem.Effect) && skills.AttackCritChance(gem.Effect, gem.Level) is int shieldCritical)
            {
                basis = shieldCritical;
                int per10 = Own(Stat.OffHandCriticalStrikeChancePlusPer10EsOnShield)
                    + Player(Stat.OffHandCriticalStrikeChancePlusPer10EsOnShield);
                if (per10 != 0 && ActiveShieldDefences(player) is { EnergyShield: > 0 } shield)
                    basis = ActorScale.Saturate((long)basis + (shield.EnergyShield / 10) * (long)per10);
            }
            else
            {
                basis = weapon.Unarmed && (!skills.IsMelee(gem.Effect) || skills.IsSpell(gem.Effect)) ? 0
                    : AttackBaseCriticalStrike.OfMainHand(!weapon.Unarmed, weaponCritical ?? weapon.Critical, Player);
                if (weapon.Unarmed && weaponCritical is int offUnarmedBase
                    && skills.IsMelee(gem.Effect) && !skills.IsSpell(gem.Effect))
                    basis = ActorScale.Saturate((long)basis + offUnarmedBase);
            }
            if (Own(Stat.AdditionalCriticalStrikeChancePermyriadWhileAffectedByElusive) is int elusiveBase and not 0
                && SkillDynamic.RecordBool(SkillDynamicKey.ElusiveActive, ElusiveFactor(player) > 0))
                basis = ActorScale.Saturate((long)basis + elusiveBase);
            if (extraBaseCrit != 0)
                basis = ActorScale.Saturate((long)basis + extraBaseCrit);
            long attackIncrease = player.Pools.CriticalStrikeChancePct;
            int perAccuracy = Player(Stat.AttackCriticalStrikeChancePlusPctPer200AccuracyRating);
            if (perAccuracy != 0)
            {
                // SwingWeaponCritical supplies an override for the off hand only. Reuse that hand for local accuracy.
                var offHand = weaponCritical is null ? null : EquippedOffhandWeaponFor(player);
                int rating = WeaponAccuracyFor(player, offHand, playerStats, gem.Stats, gem.Effect);
                attackIncrease = AttackCriticalIncreaseForAccuracy(player.Pools, perAccuracy, rating);
            }
            var selected = skills.RequiresShield(gem.Effect) ? weapon : AttackWeaponProfile(weapon,
                weaponCritical is null ? WeaponFor(player) : HandWeapon(player, AttackHand.Off));
            long familyIncrease = selected == weapon ? 0 : AttackBaseCriticalStrike.IncreasedSum(selected, key => Player(key))
                - AttackBaseCriticalStrike.IncreasedSum(weapon, key => Player(key));
            Int128 increased = (Int128)attackIncrease + totalExtra + familyIncrease
                + AttackBaseCriticalStrike.IncreasedSum(selected, name => Own(name))
                + (weaponCritical is null && !skills.RequiresShield(gem.Effect)
                    ? JewelRound5AttackCriticalChanceBonusPct(playerStats, AttackHand.Main) : 0);
            if (skills.IsProjectile(gem.Effect))
                increased += (Int128)Player(Stat.ProjectileAttackSkillCriticalStrikeChancePlusPct)
                    + Own(Stat.ProjectileAttackSkillCriticalStrikeChancePlusPct);
            int meleeMore = SecondSightCriticalMore(player, playerStats, !projectileContact && skills.IsMelee(gem.Effect));
            int siphonPerCharge = Own(Stat.CriticalStrikeChancePlusPctFinalPerPowerChargeFromPowerSiphon);
            double siphonFactor = siphonPerCharge == 0 ? 1
                : 1 + (double)siphonPerCharge * StandardChargeCount(player, ChargeType.Power) / 100;
            if (captureAttackChance is not null)
            {
                captureAttackChance(additional =>
                {
                    int captured = AttackBaseCriticalStrike.ChanceOfBase(basis, ClampLong(increased + additional), Player, Own, meleeMore);
                    return siphonPerCharge == 0 ? captured : (int)Math.Clamp(captured * siphonFactor, 0, 10_000);
                });
            }
            int chance = AttackBaseCriticalStrike.ChanceOfBase(basis, ClampLong(increased), Player, Own, meleeMore);
            // Power Siphon's "10% more Critical Strike Chance per Power Charge".
            if (siphonPerCharge != 0)
                chance = (int)Math.Clamp(chance * siphonFactor, 0, 10_000);
            return DisplayedCriticalChance(player, chance, Player);
        }
        if (secondary)
        {
            bool herald = skills.EffectId(gem.Effect) is { } effectId && IsHeraldAura(effectId);
            int? baseCrit = skills.SpellCritChance(gem.Effect, gem.Level);
            var weapons = WeaponProfileFor(player, activeSet: true);
            int chance = SecondaryCriticalChance(baseCrit, weapons, Player, Own, herald: herald,
                extraIncrease: totalExtra, extraBaseCrit: extraBaseCrit);
            return DisplayedCriticalChance(player, chance, Player);
        }
        if (SkillsFor(player).IsBrand(gem.Effect) || Own(Stat.SkillGetsBrandDamageCritModifiers) != 0)
            totalExtra += (Int128)Player(Stat.SigilCriticalStrikeChancePlusPct) + Own(Stat.SigilCriticalStrikeChancePlusPct);
        if (Player(Stat.SpellCriticalStrikeChancePlusPctPerRaisedSpectre) is int perSpectre and not 0)
        {
            int livingSpectres = LivingSummons(player, "Spectre", AreaTime(player));
            if (SkillDynamic.Tracker is not null)
                SkillDynamic.RecordInt(SkillDynamicKey.LivingSpectres, livingSpectres);
            totalExtra += (Int128)perSpectre * livingSpectres;
        }
        int? spellBase = SpellBaseCritical(player, skills.SpellCritChance(gem.Effect, gem.Level), Player, Own);
        return DisplayedCriticalChance(player, SpellCriticalStrike.Chance(spellBase,
            Player, Own, ClampLong((Int128)player.Pools.SpellCriticalStrikeChancePct + totalExtra), extraBaseCrit), Player);
    }

    // "<Curse> has no Reservation if Cast as an Aura" (Impresence's despair_no_reservation, the other hex uniques and
    // tree nodes): the hex's own <curse>_no_reservation stat.
    static uint? CurseNoReservationStat(string effectId) => effectId switch
    {
        "TemporalChains" => Stat.TemporalChainsNoReservation,
        "Despair" => Stat.DespairNoReservation,
        "Vulnerability" => Stat.VulnerabilityNoReservation,
        "Conductivity" => Stat.ConductivityNoReservation,
        "Frostbite" => Stat.FrostbiteNoReservation,
        "Flammability" => Stat.FlammabilityNoReservation,
        "Enfeeble" => Stat.EnfeebleNoReservation,
        "Punishment" or "NewPunishment" => Stat.PunishmentNoReservation,
        "ElementalWeakness" => Stat.ElementalWeaknessNoReservation,
        _ => null,
    };

    public static SkillCatalog.ReservationCost? SupportedReservationCost(Player player, ushort skillId) =>
        SupportedReservationCost(player, skillId, SupportedSkill(player, skillId), StatSourceValues(player));

    internal static SkillCatalog.ReservationCost? SupportedReservationCost(Player player, ushort skillId, SupportedGem gem,
        IReadOnlyDictionary<uint, int> sources)
    {
        var skills = SkillsFor(player);
        if (skills.EffectId(gem.Effect) is not { } effectId) return null;
        if (effectId == SpellslingerEffect) return SpellslingerReservation(player, skillId);
        if (IsBlessing(gem)) return null;
        var convertedMineReservation = ConvertedMineBaseReservation(skills, gem);
        var sourceReservation = skills.Reservation(gem.Effect, gem.Level) ?? convertedMineReservation;
        if (convertedMineReservation is null && (CurseCatalog.Hex(effectId) || effectId == "TemporalChains"))
        {
            var blasphemy = gem.Supports.FirstOrDefault(s => IsBlasphemySupport(s.Effect.Id));
            if (blasphemy is null) return null;
            sourceReservation = skills.Reservation(blasphemy.Effect.Row, blasphemy.Gem.Level);
        }
        if (sourceReservation is not { } reservation) return null;
        if (effectId == ManaInfusedStaffEffect && gem.Stats.GetValueOrDefault(
                Stat.ActiveSkillAlwaysReservesUnmodifiableXPctOfMana) is > 0 and var fixedMana)
            return new(0, fixedMana * 100, 0, 0) { FixedMana = true };
        if (gem.Stats.GetValueOrDefault(Stat.BaseSkillNoReservation) != 0
            || gem.Stats.GetValueOrDefault(Stat.AuraSkillNoReservation) != 0)
            return new(0, 0, 0, 0);
        int Own(uint name) => GolemStat(gem.Stats, name);
        int Get(uint name) => Own(name) + (name is var key
            ? sources.GetValueOrDefault(key) : 0);
        int manaFlat = reservation.ManaFlat, manaPercent = reservation.ManaPercent;
        int lifeFlat = reservation.LifeFlat, lifePercent = reservation.LifePercent;
        bool curse = gem.Supports.Any(s => IsBlasphemySupport(s.Effect.Id));
        bool lifeInstead = ReservesLifeInstead(player, gem, curse, Get, convertedMineReservation);
        if (lifeInstead)
        {
            lifeFlat += manaFlat;
            lifePercent += manaPercent;
            manaFlat = manaPercent = 0;
        }
        if (Get(Stat.BaseSkillNoLifeReservation) != 0 || Get(Stat.SkillNoLifeReservation) != 0)
            lifeFlat = lifePercent = 0;
        if (AuraCatalog.Supported(effectId))
        {
            if (convertedMineReservation is null && skills.ReservationExemptionInput(gem.Effect) is uint input && Get(input) != 0)
                return new(0, 0, 0, 0);
            if (AuraCatalog.RegisteredManaExemption(effectId) is uint legacy && Get(legacy) != 0)
                manaFlat = manaPercent = 0;
        }
        if (curse && convertedMineReservation is null
            && CurseNoReservationStat(effectId) is uint noReservation && Get(noReservation) != 0)
            manaFlat = manaPercent = 0;
        decimal factor = gem.Supports.Aggregate(1m, (v, support) => v * support.CostMultiplier / 100m);
        // The paired output is base_reservation_+%, including after the reservation moves to life.
        // Apply before rounding and leave efficiency and fixed reservation to their own paths.
        if (skills.ReservationIncreaseInput(gem.Effect) is uint increase)
            factor *= Math.Max(0m, 1m + Get(increase) / 100m);
        if (!lifeInstead && (manaFlat != 0 || manaPercent != 0) && HasFixedManaReservation(effectId, Get))
            return new(0, 4500, (int)Math.Floor(lifeFlat * factor), (int)Math.Floor(lifePercent * factor))
                { FixedMana = true };
        decimal manaFactor = Get(Stat.KeystoneSupremeEgo) != 0
            && skills.IsAura(gem.Effect, gem.Supports.Select(s => s.Effect.Row)) ? factor * 1.4m : factor;
        if (!lifeInstead) manaFactor *= BannerManaFactor(effectId, Get);
        return new((int)Math.Min(int.MaxValue, Math.Floor(manaFlat * manaFactor)),
            (int)Math.Min(int.MaxValue, Math.Floor(manaPercent * manaFactor)),
            (int)Math.Floor(lifeFlat * factor), (int)Math.Floor(lifePercent * factor));
    }

    // Compatibility view for one-pool callers: select the resource the caller's context will use, never a Mana-only
    // projection that would erase a Life cost. Full callers use SupportedReservationCost's four raw slots.
    public static (int Flat, int Percent)? SupportedReservation(Player player, ushort skillId)
    {
        if (SupportedReservationCost(player, skillId) is not { } cost) return null;
        var context = ReservationContext(player, skillId);
        bool explicitLife = cost.LifeFlat != 0 || cost.LifePercent != 0;
        return context.Life
            ? (explicitLife ? cost.LifeFlat : cost.ManaFlat, explicitLife ? cost.LifePercent : cost.ManaPercent)
            : (cost.ManaFlat, cost.ManaPercent);
    }

    internal static bool PaidChannelBonusActive(Player player)
    {
        if (player.PaidChannel is not { } channel || !ReferenceEquals(channel.Rules, CombatLifetime) || !channel.Rules.IsActive
            || !double.IsFinite(channel.StartedAt) || !ChannelCurrent(player, channel.Skill, channel.Action, channel.Generation))
            return false;
        double remaining = channel.StartedAt + 1 - AreaTime(player);
        if (remaining <= 0) return true;
        StatsChangeIn(remaining);
        return false;
    }

    internal static long PaidChannelBucket(Player player) => PaidChannelBonusActive(player) ? 1 : 0;

    public static int SupportedCriticalMultiplier(Player player, ushort skillId) =>
        SupportedCriticalMultiplier(player, skillId, hitWeapon: null);

    static int SupportedCriticalMultiplier(Player player, ushort skillId, SkillCatalog.Unarmed? hitWeapon, AttackHand? hand = null) =>
        SupportedCriticalMultiplier(player, SupportedSkill(player, skillId), hitWeapon, CharacterPlayerStats(player), hand);

    static int SupportedCriticalMultiplier(Player player, SupportedGem gem, SkillCatalog.Unarmed? hitWeapon,
        IReadOnlyDictionary<uint, int> playerStats, AttackHand? hand = null, WeaponProfile? weapons = null, bool forceSecondary = false)
    {
        long extra = (long)gem.Stats.GetValueOrDefault(Stat.BaseCriticalStrikeMultiplierPlus) + NightbladeCriticalMultiplier(player, gem.Stats);
        long Sum(uint key) => (long)playerStats.GetValueOrDefault(key) + gem.Stats.GetValueOrDefault(key);
        if (IsDualStrike(SkillsFor(player).EffectId(gem.Effect)) && WeaponProfileFor(player).Dagger)
            extra += Sum(Stat.DualStrikeCriticalStrikeMultiplierPlusWhileWieldingDagger);
        if (Sum(Stat.CriticalStrikeMultiplierPlusIfYouveBeenChannellingForAtLeast1Second) is long channelBonus and not 0
            && SkillDynamic.RecordBool(SkillDynamicKey.PaidChannel, PaidChannelBonusActive(player)))
            extra += channelBonus;
        var skills = SkillsFor(player);
        var placed = PlacedKind(gem);
        if (placed.Trap) extra += Sum(Stat.TrapCriticalStrikeMultiplierPlus);
        if (placed.Mine) extra += Sum(Stat.MineCriticalStrikeMultiplierPlus);
        if (gem.Stats.GetValueOrDefault(Stat.IsTotem) != 0) extra += Sum(Stat.TotemCriticalStrikeMultiplierPlus);
        bool lightning = skills.HasType(gem.Effect, "Lightning");
        bool fire = skills.HasType(gem.Effect, "Fire");
        bool cold = skills.HasType(gem.Effect, "Cold");
        if (lightning) extra += Sum(Stat.LightningCriticalStrikeMultiplierPlus);
        if (fire) extra += Sum(Stat.FireCriticalStrikeMultiplierPlus);
        if (cold) extra += Sum(Stat.ColdCriticalStrikeMultiplierPlus);
        if (skills.HasType(gem.Effect, "Chaos")) extra += Sum(Stat.ChaosCriticalStrikeMultiplierPlus);
        // "with elemental skills" is one value with three flags set and keyword flags match any of them, so it
        // counts once for the skill, never once per element dealt.
        if (fire || cold || lightning) extra += Sum(Stat.ElementalCriticalStrikeMultiplierPlus);
        // The skill's own "+X% to Critical Strike Multiplier per Power Charge" (Power Siphon): the character's own
        // per-charge stats are already in its stats (ChargeEffects), this one only on the skill.
        if (GolemStat(gem.Stats, Stat.CriticalStrikeMultiplierPlusPerPowerCharge) is int perPower and not 0)
            extra += perPower * GolemStat(playerStats, Stat.CurrentPowerCharges);
        if (GolemStat(gem.Stats, Stat.TrapCriticalStrikeMultiplierPlusPerPowerCharge) is int trapPerPower and not 0
            && PlacedKind(gem) is (true, false))
            extra += trapPerPower * GolemStat(playerStats, Stat.CurrentPowerCharges);
        bool attack = skills.IsAttack(gem.Effect);
        bool secondary = forceSecondary || (!attack && IsSecondaryCriticalEffect(skills, gem.Effect));
        if (!secondary && (SkillsFor(player).IsBrand(gem.Effect) || GolemStat(gem.Stats, Stat.SkillGetsBrandDamageCritModifiers) != 0))
            extra += GolemStat(playerStats, Stat.SigilCriticalStrikeMultiplierPlus) + GolemStat(gem.Stats, Stat.SigilCriticalStrikeMultiplierPlus);
        if (attack && skills.IsProjectile(gem.Effect)) extra += Sum(Stat.ProjectileAttackSkillCriticalStrikeMultiplierPlus);
        if (attack && skills.RequiresShield(gem.Effect)
            && Sum(Stat.OffHandCriticalStrikeMultiplierPlusPer10EsOnShield) is long per10Shield and not 0
            && ActiveShieldDefences(player) is { EnergyShield: > 0 } shield)
            extra += shield.EnergyShield / 10 * per10Shield;
        if (attack && Sum(Stat.CriticalStrikeMultiplierPlusPctWithClawsDaggers) != 0)
            extra += ClawDaggerCriticalBonus(hitWeapon ?? WeaponFor(player), playerStats, gem.Stats);
        var activeHand = hand ?? (hitWeapon?.OffHand == true ? AttackHand.Off : AttackHand.Main);
        var equipped = weapons ?? WeaponProfileFor(player, activeSet: true);
        if (attack && equipped.DualWield && !skills.RequiresShield(gem.Effect))
        {
            var selected = AttackWeaponProfile(equipped, hitWeapon ?? HandWeapon(player, activeHand));
            extra += AttackFamilyCriticalMultiplier(selected, playerStats.GetValueOrDefault)
                - AttackFamilyCriticalMultiplier(equipped, playerStats.GetValueOrDefault);
        }
        extra += JewelRound5SkillCriticalMultiplierBonus(skills, gem.Effect, equipped, activeHand,
            k => ActorScale.Saturate(Sum(k)));
        long baseMultiplier = attack ? AttackCriticalMultiplier(player, playerStats, gem.Effect, gem.Stats)
            : secondary ? DamageModel.BaseCriticalStrikeMultiplier + GlobalCriticalMultiplierBonus(equipped, playerStats.GetValueOrDefault)
            : player.Pools.SpellCriticalStrikeMultiplier;
        return CriticalHitMultiplier(baseMultiplier + extra, playerStats, gem.Stats);
    }
}
