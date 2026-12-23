using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using DamagePacket = GameServer.Core.World.DamagePacket;

public static partial class Game
{
    #region 1. Unified Local Socketed Gem Level Bonuses

    enum SocketedGemRuleKind : byte
    {
        AnyGem,
        ActiveOnly,
        SupportOnly,
        SingleTag,
        AnyTag2,
        AnyTag3,
        NotTag,
        AttributeOrTag,
        PerFilledSocket,
        OnlySocketedGem,
        ActivePerXPlayerLevels,
        RedSocket,
    }

    readonly record struct SocketedGemLevelRule(
        uint Stat,
        SocketedGemRuleKind Kind,
        string? Tag1 = null,
        string? Tag2 = null,
        string? Tag3 = null,
        int Colour = 0);

    // Unified data-driven table of all local_socketed_*_gem_level* modifiers from Stat.g.cs.
    static readonly SocketedGemLevelRule[] SocketedGemLevelRules =
    [
        new(Stat.LocalSocketedGemLevelPlus, SocketedGemRuleKind.AnyGem),
        new(Stat.LocalSocketedActiveSkillGemLevelPlus, SocketedGemRuleKind.ActiveOnly),
        new(Stat.LocalSocketedSupportGemLevelPlus, SocketedGemRuleKind.SupportOnly),
        new(Stat.LocalSocketedFireGemLevelPlus, SocketedGemRuleKind.SingleTag, "fire"),
        new(Stat.LocalSocketedColdGemLevelPlus, SocketedGemRuleKind.SingleTag, "cold"),
        new(Stat.LocalSocketedLightningGemLevelPlus, SocketedGemRuleKind.SingleTag, "lightning"),
        new(Stat.LocalSocketedChaosGemLevelPlus, SocketedGemRuleKind.SingleTag, "chaos"),
        new(Stat.LocalSocketedPhysicalGemLevelPlus, SocketedGemRuleKind.SingleTag, "physical"),
        new(Stat.LocalSocketedProjectileGemLevelPlus, SocketedGemRuleKind.SingleTag, "projectile"),
        new(Stat.LocalSocketedSpellGemLevelPlus, SocketedGemRuleKind.SingleTag, "spell"),
        new(Stat.LocalSocketedMeleeGemLevelPlus, SocketedGemRuleKind.SingleTag, "melee"),
        new(Stat.LocalSocketedBowGemLevelPlus, SocketedGemRuleKind.SingleTag, "bow"),
        new(Stat.LocalSocketedMinionGemLevelPlus, SocketedGemRuleKind.SingleTag, "minion"),
        new(Stat.LocalSocketedStrengthGemLevelPlus, SocketedGemRuleKind.AttributeOrTag, "strength", Colour: 1),
        new(Stat.LocalSocketedDexterityGemLevelPlus, SocketedGemRuleKind.AttributeOrTag, "dexterity", Colour: 2),
        new(Stat.LocalSocketedIntelligenceGemLevelPlus, SocketedGemRuleKind.AttributeOrTag, "intelligence", Colour: 3),
        new(Stat.LocalSocketedAuraGemLevelPlus, SocketedGemRuleKind.SingleTag, "aura"),
        new(Stat.LocalSocketedMovementGemLevelPlus, SocketedGemRuleKind.SingleTag, "movement"),
        new(Stat.LocalSocketedElementalGemLevelPlus, SocketedGemRuleKind.AnyTag3, "fire", "cold", "lightning"),
        new(Stat.LocalSocketedCurseGemLevelPlus, SocketedGemRuleKind.SingleTag, "curse"),
        new(Stat.LocalSocketedVaalGemLevelPlus, SocketedGemRuleKind.SingleTag, "vaal"),
        new(Stat.LocalSocketedNonVaalGemLevelPlus, SocketedGemRuleKind.NotTag, "vaal"),
        new(Stat.LocalSocketedWarcryGemLevelPlus, SocketedGemRuleKind.SingleTag, "warcry"),
        new(Stat.LocalSocketedGolemGemLevelPlus, SocketedGemRuleKind.SingleTag, "golem"),
        new(Stat.LocalSocketedHeraldGemLevelPlus, SocketedGemRuleKind.SingleTag, "herald"),
        new(Stat.LocalSocketedTrapAndMineGemLevelPlus, SocketedGemRuleKind.AnyTag2, "trap", "mine"),
        new(Stat.LocalSocketedDurationGemLevelPlus, SocketedGemRuleKind.SingleTag, "duration"),
        new(Stat.LocalSocketedAreaOfEffectGemLevelPlus, SocketedGemRuleKind.SingleTag, "area"),
        new(Stat.LocalSocketedTrapGemLevelPlus, SocketedGemRuleKind.SingleTag, "trap"),
        new(Stat.LocalSocketedHexGemLevelPlus, SocketedGemRuleKind.SingleTag, "hex"),
        new(Stat.LocalSocketedGemLevelPlusPerFilledSocket, SocketedGemRuleKind.PerFilledSocket),
        new(Stat.LocalSocketedGemLevelPlusIfOnlySocketedGem, SocketedGemRuleKind.OnlySocketedGem),
        new(Stat.LocalSocketedSkillGemLevelPlus1PerXPlayerLevels, SocketedGemRuleKind.ActivePerXPlayerLevels),
        new(Stat.LocalSocketedGemsInRedSocketsGetLevelPlus, SocketedGemRuleKind.RedSocket),
    ];

    /// <summary>
    /// Resolves all local socketed gem level bonuses on <paramref name="host"/> for <paramref name="gem"/>
    /// in <paramref name="socket"/> using one unified data-driven rule table with zero LINQ and no global
    /// <c>Program.Stats</c> dependency.
    /// </summary>
    public static int ResolveLocalSocketedGemLevelBonus(Item host, int socket, Item gem, ItemCatalog items,
        SkillCatalog skills, IReadOnlyDictionary<uint, int> local, int playerLevel)
    {
        if (items.ByHash(gem.TypeHash) is not { } type || items.Gem(type) is not { Variants.Count: > 0 } info)
            return 0;

        int variant = info.Variant(gem.GemVariant).Index;
        int filled = 0;
        for (int i = 0; i < host.Sockets.Count; i++)
            if (host.Sockets[i].Gem is not null) filled++;

        bool inRedSocket = socket >= 0 && socket < host.Sockets.Count
            && host.Sockets[socket].Colour == SocketColour.Red;

        long total = 0;
        for (int i = 0; i < SocketedGemLevelRules.Length; i++)
        {
            var rule = SocketedGemLevelRules[i];
            if (!local.TryGetValue(rule.Stat, out int value) || value == 0) continue;

            switch (rule.Kind)
            {
                case SocketedGemRuleKind.AnyGem:
                    total += value;
                    break;
                case SocketedGemRuleKind.ActiveOnly:
                    if (!info.IsSupport) total += value;
                    break;
                case SocketedGemRuleKind.SupportOnly:
                    if (info.IsSupport) total += value;
                    break;
                case SocketedGemRuleKind.SingleTag:
                    if (skills.FamilyStatRaises(rule.Stat, type.Row, variant)
                        || skills.GemHasTag(type.Row, variant, rule.Tag1!))
                        total += value;
                    break;
                case SocketedGemRuleKind.AnyTag2:
                    if (skills.GemHasTag(type.Row, variant, rule.Tag1!)
                        || skills.GemHasTag(type.Row, variant, rule.Tag2!))
                        total += value;
                    break;
                case SocketedGemRuleKind.AnyTag3:
                    if (skills.GemHasTag(type.Row, variant, rule.Tag1!)
                        || skills.GemHasTag(type.Row, variant, rule.Tag2!)
                        || skills.GemHasTag(type.Row, variant, rule.Tag3!))
                        total += value;
                    break;
                case SocketedGemRuleKind.NotTag:
                    if (!skills.FamilyStatRaises(Stat.LocalSocketedVaalGemLevelPlus, type.Row, variant)
                        && !skills.GemHasTag(type.Row, variant, rule.Tag1!))
                        total += value;
                    break;
                case SocketedGemRuleKind.AttributeOrTag:
                    if (info.Colour == rule.Colour
                        || skills.FamilyStatRaises(rule.Stat, type.Row, variant)
                        || skills.GemHasTag(type.Row, variant, rule.Tag1!))
                        total += value;
                    break;
                case SocketedGemRuleKind.PerFilledSocket:
                    total += (long)filled * value;
                    break;
                case SocketedGemRuleKind.OnlySocketedGem:
                    if (filled == 1) total += value;
                    break;
                case SocketedGemRuleKind.ActivePerXPlayerLevels:
                    if (!info.IsSupport && value > 0 && playerLevel > 0)
                        total += playerLevel / value;
                    break;
                case SocketedGemRuleKind.RedSocket:
                    if (inRedSocket) total += value;
                    break;
            }
        }

        return (int)Math.Clamp(total, int.MinValue, int.MaxValue);
    }

    #endregion


    #region 6. Gem Quality Tail (Vaal Lightning Trap 6586 & Ancestral Warchief 9809)

    const int DefaultShockedGroundBaseMagnitude = 15;
    const double DefaultShockedGroundRadius = 14.0;
    const int MaxPlayerShockedGroundsPerArea = 48;

    sealed class PlayerShockedGround(uint objectId, uint ownerId, (int X, int Y) at, double radius, double until,
        int baseMagnitude, IReadOnlyDictionary<uint, int> attackerStats)
    {
        public readonly uint ObjectId = objectId;
        public readonly uint OwnerId = ownerId;
        public readonly (int X, int Y) At = at;
        public readonly double Radius = radius;
        public readonly double Until = until;
        public readonly int BaseMagnitude = baseMagnitude;
        public readonly IReadOnlyDictionary<uint, int> AttackerStats = attackerStats;
        public HashSet<SpawnedMonster> Contacts = [];
        public HashSet<SpawnedMonster> Scratch = [];
        public ulong AuraSource => (2UL << 32) | ObjectId;
    }

    sealed record TrapShockedGroundSpec(Player Player, double Radius, double DurationSeconds, int BaseMagnitude,
        IReadOnlyDictionary<uint, int> CasterStats);

    static readonly RuleTable<GameArea, List<PlayerShockedGround>> PlayerShockedGrounds = new();
    static readonly RuleTable<object, TrapShockedGroundSpec> TrapShockedGroundCallbacks = new();

    /// <summary>
    /// Resolves the base shock magnitude of Shocked Ground from <see cref="Stat.ShockedGroundBaseMagnitudeOverride"/>
    /// (stat 6586, e.g. Vaal Lightning Trap 15% base + 0.25% per 1% quality = 20% at 20% quality).
    /// </summary>
    static int ResolveShockedGroundBaseMagnitude(IReadOnlyDictionary<uint, int> skillStats) =>
        skillStats.TryGetValue(Stat.ShockedGroundBaseMagnitudeOverride, out int magnitude) && magnitude > 0
            ? magnitude : DefaultShockedGroundBaseMagnitude;

    /// <summary>
    /// Creates a player-owned Shocked Ground patch at <paramref name="at"/> that shocks living hostile monsters
    /// inside <paramref name="radius"/> using <paramref name="baseShockMagnitude"/> (from
    /// <see cref="Stat.ShockedGroundBaseMagnitudeOverride"/>).
    /// </summary>
    static void CreatePlayerShockedGroundLocked(Player player, (int X, int Y) at, double radius,
        double durationSeconds, int baseShockMagnitude, IReadOnlyDictionary<uint, int> attackerStats, double now)
    {
        if (!double.IsFinite(now) || !double.IsFinite(durationSeconds) || durationSeconds <= 0
            || !double.IsFinite(radius) || radius <= 0 || player.Closed || player.LeavingArea
            || GroundKindOf("Lightning") is not { ArtCells: > 0 } art)
            return;

        int magnitude = baseShockMagnitude > 0 ? baseShockMagnitude : DefaultShockedGroundBaseMagnitude;
        var grounds = PlayerShockedGrounds.GetValue(player.Area, _ => []);
        double minSpacing = radius * 0.5;
        foreach (var existing in grounds)
        {
            if (existing.OwnerId == player.Id && existing.Until > now
                && existing.BaseMagnitude >= magnitude
                && Dist(existing.At, at) <= minSpacing)
                return;
        }
        if (grounds.Count >= MaxPlayerShockedGroundsPerArea) return;

        uint id = player.TakeObjectId();
        var ground = new PlayerShockedGround(id, player.Id, at, radius, now + durationSeconds, magnitude, attackerStats);
        grounds.Add(ground);

        var effect = new GroundEffectObject(at.X, at.Y, art.ArtRow, art.Art, (float)durationSeconds) { Team = 0 };
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(id,
            InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), effect.Blob()),
            null, WorldId: id, CreatesObject: true));
        player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(id), null, WorldId: id));

        ApplyPlayerShockedGroundContactsLocked(player, ground, now);
    }

    /// <summary>
    /// Advances player-owned Shocked Ground patches (expiry cleanup and shock aura maintenance for
    /// Vaal Lightning Trap).
    /// </summary>
    public static void TickPlayerShockedGroundsLocked(Player player, double now)
    {
        if (!double.IsFinite(now) || !PlayerShockedGrounds.TryGetValue(player.Area, out var grounds)) return;
        for (int i = grounds.Count - 1; i >= 0; i--)
        {
            var ground = grounds[i];
            if (now >= ground.Until)
            {
                foreach (var m in ground.Contacts)
                    m.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, ground.AuraSource, now);
                ground.Contacts.Clear();
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(ground.ObjectId), null,
                    WorldId: ground.ObjectId, RemovesObject: true));
                grounds.RemoveAt(i);
                continue;
            }
            ApplyPlayerShockedGroundContactsLocked(player, ground, now);
        }
    }

    static void ApplyPlayerShockedGroundContactsLocked(Player player, PlayerShockedGround ground, double now)
    {
        double remaining = ground.Until - now;
        if (remaining <= 0) return;

        var standing = ground.Scratch;
        standing.Clear();
        foreach (var entry in player.Area.MonstersNear(ground.At, ground.Radius))
        {
            var monster = entry.Value;
            if (monster is not { Hostile: true, Dead: false, Life: > 0, EntranceGrace: false }
                || Dist(ground.At, monster.Walk.Position(now)) > ground.Radius)
                continue;

            int Target(uint stat) => monster.Effects[stat];
            if (MonsterElementalAilments.CannotInflict("shock", ground.AttackerStats.GetValueOrDefault)) continue;
            monster.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Shock, ground.AuraSource,
                remaining, now, ground.AttackerStats.GetValueOrDefault, Target, stated: ground.BaseMagnitude,
                coldTakenFromChill: false, owner: ground.OwnerId);
            standing.Add(monster);
        }

        foreach (var prior in ground.Contacts)
            if (!standing.Contains(prior))
                prior.Ailments.RemoveAura(MonsterElementalAilments.Kind.Shock, ground.AuraSource, now);
        ground.Contacts.Clear();
        (ground.Contacts, ground.Scratch) = (standing, ground.Contacts);
    }

    /// <summary>
    /// Attaches Shocked Ground creation to a player trap projectile carrying
    /// <see cref="Stat.LightningTrapProjectilesLeaveShockingGround"/> (Vaal Lightning Trap).
    /// </summary>
    public static ProjectileUse MaybeAttachTrapShockedGround(Player player, ProjectileUse use,
    public static ProjectileUse MaybeAttachTrapShockedGround(Player player, ProjectileUse use,
        IReadOnlyDictionary<uint, int> skillStats, IReadOnlyDictionary<uint, int> casterStats) =>
        MaybeAttachTrapShockedGround(player, use, skillStats, casterStats, SkillDurationModifiers.Kinds.None);

    public static ProjectileUse MaybeAttachTrapShockedGround(Player player, ProjectileUse use,
        IReadOnlyDictionary<uint, int> skillStats, IReadOnlyDictionary<uint, int> casterStats,
        SkillDurationModifiers.Kinds kinds)
    {
        if (use.Payload is null || skillStats.GetValueOrDefault(Stat.LightningTrapProjectilesLeaveShockingGround) == 0)
            return use;

        int baseMagnitude = ResolveShockedGroundBaseMagnitude(skillStats);
        int baseMs = skillStats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        double duration = baseMs > 0
            ? SkillDurationModifiers.Seconds(baseMs, casterStats.GetValueOrDefault, skillStats.GetValueOrDefault,
                kinds)
            : 4.0;
        double radius = GroundKindOf("Lightning") is { ArtCells: > 0 } shockGround
            ? shockGround.ArtCells : DefaultShockedGroundRadius;
        double speed = Math.Max(1.0, use.Profile.Speed);

        var spec = new TrapShockedGroundSpec(player, radius, duration, baseMagnitude, casterStats);
        TrapShockedGroundCallbacks.AddOrUpdate(use.Payload, spec);

        // Emit periodic ground markers along flight while keeping the primary projectile payload intact.
        var markerProfile = new ProjectileProfile(use.Profile.Id)
        {
            HideVisual = true,
            DirectDamage = false,
            Speed = 1,
            Range = 0.01,
        };
        var emission = new ProjectileEmissionRecipe(markerProfile,
            Interval: Math.Max(1, ProjectileRuntime.Time(radius / speed)))
        {
            ChildPayload = parent =>
            {
                var childMarker = new ProjectileOffense(DamagePacket.Empty, Spell: true, 0, 0, 100, "VaalLightningTrapGround")
                {
                    ClientPredicted = false,
                    FromTrapOrMine = true,
                };
                TrapShockedGroundCallbacks.AddOrUpdate(childMarker, spec);
                return childMarker;
            },
        };
        return use with { Profile = use.Profile with { TravelEmission = emission } };
    }

    /// <summary>
    /// Projectile end hook for <see cref="Projectiles"/> (<c>ProjectileEventKind.End</c>): spawns any
    /// registered Vaal Lightning Trap shocked ground patch at the projectile's stopping coordinates.
    /// </summary>
    public static void OnRound4ProjectileEndLocked(Player player, ProjectileEvent value)
    {
        if (value.Projectile.Use.Payload is not { } payload
            || !TrapShockedGroundCallbacks.TryGetValue(payload, out var spec))
            return;

        double now = ProjectileWorldTime(player);
        var at = ((int)Math.Round(value.Position.X), (int)Math.Round(value.Position.Y));
        CreatePlayerShockedGroundLocked(spec.Player, at, spec.Radius, spec.DurationSeconds,
            spec.BaseMagnitude, spec.CasterStats, now);
    }

    /// <summary>
    /// Resolves an Ancestor totem's parent activation range after applying
    /// <see cref="Stat.AncestorTotemParentActivationRangePlusPct"/> (stat 9809, Ancestral Warchief quality:
    /// +1.5% per 1% quality, +30% at 20% quality).
    /// </summary>
    public static int ResolveAncestorTotemActivationRange(IReadOnlyDictionary<uint, int> skillStats)
    {
        int baseRange = skillStats.GetValueOrDefault(Stat.AncestorTotemParentActiviationRange);
        if (baseRange <= 0) return 0;
        int pct = skillStats.GetValueOrDefault(Stat.AncestorTotemParentActivationRangePlusPct);
        double scaled = baseRange * Math.Max(0.0, 1.0 + pct / 100.0);
        return (int)Math.Clamp(Math.Round(scaled), 0, int.MaxValue);
    }

    #endregion
}
