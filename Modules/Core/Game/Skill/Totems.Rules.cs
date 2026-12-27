using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;
using DamageModel = GameServer.Core.World.DamageModel;

public static partial class Game
{
    const string TotemPlacementCriticalEvent = "totem_placement_critical";
    const int TotemPlacementCriticalIncrease = 40;

    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadTotemsRulesData()
    {
        TotemVarieties = LoadTotemVarieties();
        TotemBuffStats = LoadTotemBuffStats();
    }

    /// <summary>"X% of Damage from Hits is taken from your nearest Totem's Life before you": Forest of Ancestors' 20 and
    /// Kaom's Leadership's 25 add.</summary>
    public const uint TotemRedirectStat = Stat.DamageRemovedFromYourNearestTotemBeforeLifeOrEsPct;

    /// <summary>Metadata/Characters/Character.ot: base_number_of_totems_allowed 1 and base_presence_radius 80 (the wiki's
    /// fixed 8 metres "in your presence"). The client has both from the .ot; the server's stats do not carry them.</summary>
    public const int BaseTotemsAllowed = 1, PresenceRadius = 80;

    /// <summary>The MinionType.dat row (TotemMinion) a placed totem is listed under in its owner's minion roster.</summary>
    const ushort TotemMinionType = 5;

    /// <summary>The totem skills that also carry an aura: Rejuvenation Totem's (BuffDefinitions 172
    /// totem_aura_life_regen, base radius 10, wiki Rejuvenation Totem) regenerates the player's Life. A totem skill that
    /// is not here still places its totem and uses its own skill (TotemUseLocked), or casts that skill through the
    /// ordinary projectile runtime when it is an adopted projectile spell (SpellTotems.cs); only the aura is special.</summary>
    const string VaalRejuvenationTotemEffect = "VaalRejuvenationTotem";
    static readonly Dictionary<string, (ushort Buff, int Radius)> TotemAuras = new()
    {
        ["RejuvenationTotem"] = (172, 10),
        ["RejuvenationTotemRoyale"] = (172, 10),
        [VaalRejuvenationTotemEffect] = (2201, 10),
    };

    /// <summary>The ActiveSkillType a dedicated totem skill's own ActiveSkills row carries. SkillTotemId cannot serve as
    /// the marker: every one of the 1941 rows has it, and 1906 share the default 22, so it names the sprite a
    /// Totem-Support conversion would use rather than "this skill summons a totem". SummonsTotem is what only the
    /// totem skills themselves carry (shockwave_totem, holy_flame_totem, ancestor_totem_slash, ...). A skill that Spell
    /// Totem Support totemifies is NOT one of these rows — it carries the `is_totem` stat on its instance instead, which
    /// is what <see cref="IsTotemSkill"/> reads; the two are complements, not alternatives.</summary>
    internal const string TotemSkillType = "SummonsTotem";

    /// <summary>The granted-skill id a totem's object carries for the action the client plays, the id a placed trap or
    /// mine uses for its proxy skill.</summary>
    internal const ushort TotemActionSkill = 0x4000;

    // GrantedEffects row → ActiveSkills.SkillTotemId and __col23; SkillTotemVariations (SkillTotemsKey, TotemSkinId)
    // → MonsterVarieties row (3.29.3c FUN_141b0e3f0).
    const int GenericSkillTotemId = 22, SnipeBallistaTotemId = 12, ShotgunBallistaTotemId = 18,
        MortarBallistaTotemId = 19, SlamAncestorTotemId = 20;
    static (Dictionary<int, (int SkillTotemId, bool KeepNonProjectileBallista)> Effects,
        Dictionary<(int Key, int Skin), int> Skins) TotemVarieties = default!;

    // The totem auras' BuffDefinitions stats (172: base_life_regeneration_rate_per_minute and five more); the totem's
    // skill gives their values.
    static Dictionary<ushort, uint[]> TotemBuffStats = default!;

    static Dictionary<ushort, uint[]> LoadTotemBuffStats()
    {
        var result = new Dictionary<ushort, uint[]>();
        if (!ClientTables.Has("BuffDefinitions")) return result;
        var definitions = ClientTables.Table("BuffDefinitions");
        foreach (var (row, _) in TotemAuras.Values)
            if (row < definitions.Count && !definitions[row].IsNull("StatsKeys"))
                result[row] = [.. definitions[row].Ints("StatsKeys").Select(k => (uint)(k + 1))];
        return result;
    }

    static (Dictionary<int, (int SkillTotemId, bool KeepNonProjectileBallista)> Effects,
        Dictionary<(int Key, int Skin), int> Skins) LoadTotemVarieties()
    {
        var result = new Dictionary<int, (int, bool)>();
        var skins = new Dictionary<(int, int), int>();
        if (!ClientTables.Has("GrantedEffects") || !ClientTables.Has("ActiveSkills") || !ClientTables.Has("SkillTotemVariations")) return (result, skins);
        foreach (var v in ClientTables.Table("SkillTotemVariations"))
            if (v.IntOrNull("MonsterVarietiesKey") is int row)
                skins.TryAdd((v.Int("SkillTotemsKey"), v.Int("TotemSkinId")), row);
        var skills = ClientTables.Table("ActiveSkills");
        foreach (var e in ClientTables.Table("GrantedEffects"))
            if (e.IntOrNull("ActiveSkill") is int a && a < skills.Count
                && skills[a].IntOrNull("SkillTotemId") is int totem)
            {
                bool keepNonProjectile = skills[a].Has("__col23") && skills[a].BoolOrNull("__col23") == true;
                result[e.Index] = (totem, keepNonProjectile);
            }
        return (result, skins);
    }

    /// <summary>Whether this skill is one that summons a totem: a dedicated totem skill or a skill Spell Totem Support
    /// totemified, both of which carry the `is_totem` stat on the instance.</summary>
    public static bool IsTotemSkill(Player player, ushort skill) =>
        SupportedSkill(player, skill).Stats.GetValueOrDefault(Stat.IsTotem) != 0;

    /// <summary>The totem variety a gem skill summons, or null. Follows 3.29.3c <c>FUN_141b0e3f0</c>: dedicated totem
    /// skills use their <c>ActiveSkills.SkillTotemId</c> (overridden to <c>MortarTotem</c> 19 when
    /// <c>is_ranged_attack_totem</c> is set without <c>Projectile</c> or with <c>projectiles_rain</c>); generic
    /// <c>SkillTotemId == 22</c> skills select <c>SupportAncestorSlamTotem</c> (20) on slam override,
    /// <c>Strength/Dexterity/IntelligenceTotem</c> (1/2/3) by <c>GrantedEffects.Attribute</c> for spell totems, and
    /// <c>SnipeTotem</c> (12, <c>Channel</c>) / <c>ShotgunTotem</c> (18, <c>Projectile</c> and not <c>projectiles_rain</c>)
    /// / <c>MortarTotem</c> (19) for ballistas, with <c>totem_art_variation</c> skin fallback to 0.</summary>
    public static MonsterCatalog.Variety? TotemVariety(Player player, int effect) =>
        TotemVarietyWithSkin(player, effect, null, skinOverride: null);

    public static MonsterCatalog.Variety? TotemVariety(Player player, int effect, IReadOnlyDictionary<uint,
        int>? stats) =>
        TotemVarietyWithSkin(player, effect, stats, skinOverride: null);

    public static MonsterCatalog.Variety? TotemVariety(Player player, ushort skillId, int effect,
        IReadOnlyDictionary<uint, int>? stats) =>
        TotemVarietyWithSkin(player, effect, stats, ResolveTotemArtVariation(player, skillId, stats));

    static int? ResolveTotemArtVariation(Player player, ushort skillId, IReadOnlyDictionary<uint, int>? stats)
    {
        if (stats is not null && GolemStat(stats, Stat.TotemArtVariation) is int explicitSkin and not 0)
            return explicitSkin;
        string character = CharacterName(player);
        var skillCosmetics = CharacterSaves.SkillCosmetics(string.IsNullOrEmpty(character) ? "Exile" : character);
        if (skillCosmetics.Count == 0) return null;
        uint activeGem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId).Gem;
        if (activeGem != 0)
        {
            foreach (var (key, worn) in skillCosmetics)
                if (CharacterSaves.SkillCosmeticGem(key) == activeGem
                    && Mtx.Resolve(worn) is { } record
                    && SavedSkillEffect(player, activeGem, key, record.MtxTypeHash) is { } fx)
                    foreach (var (k, v) in fx.Stats)
                        if (k == Stat.TotemArtVariation && v != 0)
                            return v;
        }
        int supportSkin = LinkedTotemCosmeticStats(player, SupportedSkill(player, skillId), skillCosmetics).TotemArt;
        return supportSkin != 0 ? supportSkin : null;
    }

    static (int TotemArt, int SkillEffectArt) LinkedTotemCosmeticStats(Player player, SupportedGem supported,
        IReadOnlyDictionary<string, CharacterSaves.SavedCosmetic> skillCosmetics)
    {
        if (skillCosmetics.Count == 0 || supported.Host == 0 || supported.Supports.Count == 0) return (0, 0);
        var sockets = ItemsOf(player).SocketHost(supported.Host)?.Sockets;
        if (sockets is null) return (0, 0);
        foreach (var support in supported.Supports)
        {
            if (support.Gem.ItemModifierId is not null || (uint)support.Gem.Socket >= (uint)sockets.Count) continue;
            var entry = sockets[support.Gem.Socket];
            if (entry.Colour is SocketColour.Abyss or SocketColour.Delve
                || entry.Gem is not { TypeHash: > 0 } supportGem)
                continue;
            uint supportHash = supportGem.TypeHash;
            foreach (var (key, worn) in skillCosmetics)
                if (CharacterSaves.SkillCosmeticGem(key) == supportHash
                    && Mtx.Resolve(worn) is { } record
                    && SavedSkillEffect(player, supportHash, key, record.MtxTypeHash) is { } fx)
                {
                    int totemArt = 0, skillEffectArt = 0;
                    foreach (var (k, v) in fx.Stats)
                    {
                        if (v == 0) continue;
                        if (k == Stat.TotemArtVariation && totemArt == 0) totemArt = v;
                        else if (k == Stat.SkillEffectArtVariationFromTotem && skillEffectArt == 0) skillEffectArt = v;
                    }
                    if (totemArt != 0) return (totemArt, skillEffectArt);
                }
        }
        return (0, 0);
    }

    static MonsterCatalog.Variety? TotemVarietyWithSkin(Player player, int effect, IReadOnlyDictionary<uint,
        int>? stats, int? skinOverride)
    {
        var catalog = SkillsFor(player);
        bool dedicated = catalog.HasType(effect, TotemSkillType)
            || catalog.EffectId(effect) is { } id && (TotemAuras.ContainsKey(id) || NativeProjectileTotem(player, effect));
        bool proxy = stats is not null && GolemStat(stats, Stat.IsTotem) != 0
            || SpellTotemEffect(player, effect) || BallistaEffect(player, effect);
        if (!dedicated && !proxy) return null;

        int skillTotemId;
        bool keepNonProjectileBallista;
        if (TotemVarieties.Effects.TryGetValue(effect, out var info))
            (skillTotemId, keepNonProjectileBallista) = info;
        else if (dedicated) return null;
        else (skillTotemId, keepNonProjectileBallista) = (GenericSkillTotemId, false);

        bool isRangedAttackTotem = stats is not null
            ? GolemStat(stats, Stat.IsRangedAttackTotem) != 0
            : !dedicated && BallistaEffect(player, effect) && !SpellTotemEffect(player, effect);
        bool projectilesRain = stats is not null && GolemStat(stats, Stat.ProjectilesRain) != 0;
        bool slamOverride = stats is not null && GolemStat(stats, Stat.SupportTotemTypeOverrideToSupportSlamAncestor) != 0;

        int resolvedKey;
        if (skillTotemId == GenericSkillTotemId)
        {
            if (slamOverride) resolvedKey = SlamAncestorTotemId;
            else if (!isRangedAttackTotem)
                resolvedKey = catalog.EffectAttribute(effect) switch { 2 => 2, 3 => 3, _ => 1 };
            else if (catalog.HasType(effect, "Channel")) resolvedKey = SnipeBallistaTotemId;
            else if (catalog.HasType(effect, "Projectile") && !projectilesRain) resolvedKey = ShotgunBallistaTotemId;
            else resolvedKey = MortarBallistaTotemId;
        }
        else
        {
            resolvedKey = isRangedAttackTotem && !keepNonProjectileBallista
                && (!catalog.HasType(effect, "Projectile") || projectilesRain)
                ? MortarBallistaTotemId : skillTotemId;
        }

        int skin = skinOverride ?? (stats is not null ? GolemStat(stats, Stat.TotemArtVariation) : 0);
        if (!TotemVarieties.Skins.TryGetValue((resolvedKey, skin), out int varietyRow)
            && (skin == 0 || !TotemVarieties.Skins.TryGetValue((resolvedKey, 0), out varietyRow)))
            return null;
        return Monsters.Find(varietyRow.ToString()) is { Supported: true } found ? found : null;
    }

    /// <summary>Whether the totem this use would place can be placed at all. A dedicated totem skill places through the
    /// local path (TotemUseLocked) and its payload is supported; an aura executor places; a totemified projectile spell
    /// places when it has a cast time, and a native ranged ballista when its path is available (SpellTotems.cs,
    /// BallistaTotems.cs). Only a totemified skill with no executor of its own is refused, before action or cost
    /// admission.</summary>
    public static bool TotemPathAvailable(Player player, ushort skill, int effect)
    {
        var supported = SupportedSkill(player, skill);
        if (supported.Stats.GetValueOrDefault(Stat.IsTotem) == 0) return true;
        bool searingBond = IsSearingBond(player, effect);
        if (PlacedKind(supported) is not (false, false) && !searingBond) return false;
        return TotemVariety(player, effect, supported.Stats) is not null && TotemLimit(player, skill) > 0
            && (TotemAuras.ContainsKey(SkillsFor(player).EffectId(effect) ?? "")
                || NativeProjectileTotem(player, effect) && ResolveProjectileDefinition(effect) is not null
                // A dedicated totem skill the local path runs (TotemUseLocked): its own hit, the corpse meal or the taunt.
                // A ranged attack totem is a ballista and Holy Flame Totem flies its own projectile: both place only
                // through their own clause, so what that clause refuses (a ballista off a bow) stays refused, and
                // the hit lookup below is never paid on SpellTotemCurrent's per-tick check for them.
                || SkillsFor(player).HasType(effect, TotemSkillType) && !NativeProjectileTotem(player, effect)
                    && GolemStat(supported.Stats, Stat.IsRangedAttackTotem) == 0
                    && (TotemDoesSomething(player, effect) || searingBond)
                || SpellTotemEffect(player, effect) && TotemCastSeconds(player, skill) is not null
                || BallistaPathAvailable(player, skill)
                || EarthbreakerPathAvailable(player, skill));
    }

    public static bool EarthbreakerPathAvailable(Player player, ushort skill)
    {
        var gem = SupportedSkill(player, skill);
        return GolemStat(gem.Stats, Stat.SupportTotemTypeOverrideToSupportSlamAncestor) != 0
            && SkillsFor(player).IsAttack(gem.Effect)
            && WeaponRestricted(player, gem.Effect) is null;
    }

    /// <summary>Whether a dedicated totem skill has something this module runs behind it: an aura
    /// (<see cref="TotemAuras"/>), Devouring Totem's corpse meal, or a nova spell that hits around the totem
    /// (Shockwave Totem: ActiveSkillType Nova). Read from the skill data so Ancestral Bond admits it.
    /// This also admits Decoy Totem's taunt.</summary>
    static bool TotemDoesSomething(Player player, int effect) =>
        TotemAuras.ContainsKey(SkillsFor(player).EffectId(effect) ?? "")
        || SkillsFor(player).EffectId(effect) is "DevouringTotem" or "DecoyTotem" or VaalAncestralWarchiefEffect
        || TotemNova(player, effect);

    static bool TotemNova(Player player, int effect) => SkillsFor(player).HasType(effect, "Nova")
        && !SkillsFor(player).IsAttack(effect) && SkillHitPlan.ForSkill(SkillsFor(player), effect, 1).CanHit;

    // After placement pays its cost, the totem rises at the aimed point. Placement speed and owner action speed
    // scale this delay; the proxy's spell/weapon speed only controls its subsequent attacks (GrantedEffects CastTime,
    // 0.6 s, over totem placement speed and action speed; wiki Totem: cast speed does not apply). The wait is gated on
    // the caller's `current` predicate and on the placement skill's own source still being the same one, and it polls
    // instead of sleeping, so death, an area change, a closed connection, a re-socketed gem and the combat lifetime
    // ending all cancel it.
    // The predicate the caller passes is deliberately NOT the ordinary cast gate: that one carries the action token, and
    // live 2026-11-09 gating this wait on it dropped six of seven casts while their mana stayed paid, because the client
    // lets the player act long before a 1.0 s wait is over (it walked 0.38 s after the cast). Combat.cs passes a gate
    // that keeps the skill's own cooldown ticket and the Vaal/channel admission but not the token; what still stops a
    // stray placement is everything below. A live round should measure casts attempted against totems actually placed
    // (Agents/docs/protocol/11-skills.md §10g).
    static readonly string[] s_totemPlacementSecondsInputs = ["base_seconds", "speed_increased", "action_factor"];
    static readonly string[] s_totemDurationFactorInputs = ["increased"];

    static double TotemPlacementSeconds(Player player, ushort skillId, int effect)
    {
        double factor = player.ElementalAilments.ActionFactor(AreaTime(player));
        double speed = SupportedStats(player, skillId).GetValueOrDefault(Stat.SummonTotemCastSpeedPlusPct);
        // 3.28 changed ranged totem placement from 0.35 to 0.5 seconds (PoEDB version notes); all other placed totems
        // share a 0.6 s base placement time (Decoy/Devouring Totem's 1000 ms CastTime is their proxy action, not placement).
        bool ballista = BallistaEffect(player, effect)
            && GolemStat(SupportedSkill(player, skillId).Stats, Stat.IsRangedAttackTotem) != 0;
        double basis = SkillsFor(player).EffectId(effect) == VaalRejuvenationTotemEffect
            ? SkillsFor(player).CastTimeMs(effect) / 1000d : ballista ? .5 : .6;
        double code = basis / Math.Max(.01, 1 + speed / 100) / Math.Max(.01, factor);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("totem_placement_seconds", code, s_totemPlacementSecondsInputs, [basis, speed, factor]);
    }

    static double TotemDurationFactor(int increased)
    {
        double code = Math.Max(0, 1 + increased / 100d);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("totem_duration_factor", code, s_totemDurationFactorInputs, [increased]);
    }

    static async Task PlaceTotem(Player player,
        ushort skillId, int effect, int level, MonsterCatalog.Variety variety, (int X, int Y) at, Func<bool> current, int count)
    {
        double seconds = TotemPlacementSeconds(player, skillId, effect);
        // The cast-time origin, taken before the placement wait: the two-totem formation is laid across the line
        // from here to the aim point, so it must not follow where the player walks during the wait.
        (int X, int Y) from = player.Walk.Position(AreaTime(player));
        var lifetime = CombatLifetime;
        var source = SupportedSkill(player, skillId);
        bool SourceCurrent() => SupportedSkill(player, skillId) is var live && live.Host == source.Host
            && SameLinkedSkillSource(source, live) && IsTotemSkill(player, skillId);
        bool Valid() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && current() && SourceCurrent()
            && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;
        double start = AreaTime(player), placedAt = start + seconds;
        async Task<bool> WaitUntil(double until)
        {
            while (true)
            {
                if (!Valid()) return false;
                double remaining = until - AreaTime(player);
                if (!player.Paused && remaining <= 0) return true;
                int waitMs = player.Paused ? 25
                    : Math.Clamp((int)Math.Ceiling(Math.Min(0.025, remaining) * 1000), 1, 25);
                await AreaWait(PlayerUpdateRole.Minions, waitMs);
            }
        }
        int ringCount = GolemStat(source.Stats, Stat.ActiveSkillSummonXTotemsInRingOverride);
        if (ringCount > 0 && GolemStat(source.Stats, Stat.TotemFireInFormation) != 0)
        {
            int radiusPerTotem = GolemStat(source.Stats, Stat.TotemFormationRadiusOverride);
            if (await WaitUntil(placedAt))
                await CreateTotems(player, skillId, effect, level, variety, at, Valid, finishPlacement: null,
                    count: ringCount, formationRadius: radiusPerTotem > 0 ? radiusPerTotem : 8);
            return;
        }
        if (count == 2)
        {
            if (await WaitUntil(placedAt))
                // One call for both spots, so the send gate runs once and re-checks the limit for the whole use.
                await CreateTotems(player, skillId, effect, level, variety, at, Valid, finishPlacement: null,
                    count: 2, spots: TotemSpots(from, at, 2, variety.ObjectSize));
            return;
        }
        bool twoStage = seconds > 0
            && (SpellTotemEffect(player, effect) || NativeProjectileTotem(player, effect)
                || SkillsFor(player).HasType(effect, TotemSkillType) || BallistaEffect(player, effect));
        double contact = twoStage
            ? start + seconds * Animations.SpellRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject)
            : placedAt;
        if (await WaitUntil(contact))
            await CreateTotem(player, skillId, effect, level, variety, at, Valid,
                twoStage ? () => WaitUntil(placedAt) : null);
    }

    const int TotemPlacementSearchRadius = 20;

    static int OrdinaryTotemLimit(IReadOnlyDictionary<uint, int> playerStats) =>
        (int)Math.Clamp((long)BaseTotemsAllowed + GolemStat(playerStats, Stat.NumberOfAdditionalTotemsAllowed)
            + (GolemStat(playerStats, Stat.KeystoneAncestralBond) != 0 ? 1 : 0)
            - (GolemStat(playerStats, Stat.KeystoneRunebinder) != 0 ? 1 : 0), 0, int.MaxValue);

    /// <summary>Total bonus elemental resistance granted to the player's totems
    /// (<c>totem_elemental_resistance_%</c> + <c>totem_elemental_resistances_%</c>).</summary>
    public static int TotemElementalResistanceBonus(IReadOnlyDictionary<uint, int> stats) =>
        ActorScale.Saturate((long)GolemStat(stats, Stat.TotemElementalResistancePct)
            + GolemStat(stats, Stat.TotemElementalResistancesPct));

    static int TotemUncappedResistance(MonsterCatalog.Variety? variety, int level, DamageType type, int elementalBonus) =>
        ActorScale.Saturate((variety is null ? 0L : Monsters.BaseResistance(variety, level, type) ?? 0)
            + (DamageTypes.IsElemental(type) ? elementalBonus : 0));

    /// <summary>Ancestral Guidance / Totem1 Mastery: enforces a 1.0 floor on a totem's action speed factor when
    /// <c>totems_action_speed_cannot_be_modified_below_base</c> is active.</summary>
    public static double TotemActionSpeedFactor(double factor, IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.TotemsActionSpeedCannotBeModifiedBelowBase) != 0 ? Math.Max(1.0, factor) : factor;

    /// <summary>Whether the player's totems are immune to stun (<c>totems_cannot_be_stunned</c>).</summary>
    public static bool TotemCannotBeStunned(IReadOnlyDictionary<uint, int> stats) =>
        GolemStat(stats, Stat.TotemsCannotBeStunned) != 0;

    /// <summary>Bonus critical strike multiplier for totem skills (<c>totem_critical_strike_multiplier_+</c>).</summary>
    public static int TotemCriticalMultiplierBonus(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> skillStats) =>
        ActorScale.Saturate((long)GolemStat(playerStats, Stat.TotemCriticalStrikeMultiplierPlus)
            + GolemStat(skillStats, Stat.TotemCriticalStrikeMultiplierPlus));

    internal sealed class TotemVitalityState
    {
        public double LastAt = double.NaN;
        public double LifeCarry, Burning;
        public readonly LeechRecoveryState LifeLeech = new();
        public double LifeLeechCarry;
        public readonly LeechRecoveryState ShieldLeech = new();
        public readonly EnergyShield Shield = new();
        public bool ShieldInitialized;
        public bool ShieldPublished;
        public int EsRechargeRatePct;
        public readonly Func<uint, int> ShieldStatLookup;

        public TotemVitalityState() =>
            ShieldStatLookup = stat => stat == Stat.EnergyShieldRechargeRatePlusPct ? EsRechargeRatePct : 0;
    }
    internal static readonly RuleTable<TotemState.Totem, TotemVitalityState> TotemVitality = new();

    internal static void SyncTotemShieldMaximum(TotemVitalityState vitality, uint maxShield, bool refill = false)
    {
        if (!vitality.ShieldInitialized)
        {
            vitality.ShieldInitialized = true;
            vitality.Shield.SetMaximum(maxShield, refill: refill && maxShield > 0);
        }
        else if (vitality.Shield.Maximum != maxShield)
        {
            vitality.Shield.SetMaximum(maxShield, refill: false);
        }
    }

    internal static TotemState.Totem? FindTotemById(Player player, uint id)
    {
        var all = player.Totems.All;
        for (int i = 0; i < all.Count; i++)
            if (all[i].Id == id) return all[i];
        return null;
    }

    /// <summary>Grants self-leech (Life and Energy Shield) directly to a totem when its hit damages a hostile enemy,
    /// matching minion self-leech limits (2% pool/s per instance, 10% max per instance, 20%/s life &amp; 10%/s ES cap).</summary>
    internal static void GrantTotemSelfLeechLocked(Player player, TotemState.Totem? totem, SpawnedMonster target,
        DamagePacket taken, int directDamage, uint targetLifeBefore, bool critical, LeechSources sources, double now)
    {
        if (totem is null || !totem.Alive(now) || directDamage <= 0 || !target.Hostile || target.Invulnerable
            || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0)
            return;
        var (extraLife, _, extraEs) = sources.TargetBonuses(target, now);
        if (sources.Attack && target.HasCurses)
            extraLife += Math.Max(0, target.Curses.StatsAt(now).GetValueOrDefault(Stat.LifeLeechOnAnyDamageWhenHitByAttackPermyriad));
        var amounts = sources.TargetAmounts(target, now, taken, directDamage, extraLife + sources.TotemLifeLeech, 0, extraEs);
        if (critical && taken.MinTotal > 0)
            amounts.Life += directDamage * (((long)sources.LifeLeechOnAttackCritical + sources.LifeLeechOnCritical) / 10000d);
        amounts.Life += sources.OverkillLife(directDamage, targetLifeBefore);
        if (critical && sources.NoLifeLeechOnCritical || target.Effects[Stat.CannotHaveLifeLeechedFrom] != 0)
            amounts.Life = 0;
        if (target.Effects[Stat.CannotHaveEnergyShieldLeechedFrom] != 0) amounts.EnergyShield = 0;
        ScaleTargetLeech(target.Effects, false, ref amounts.Life, ref amounts.EnergyShield);
        if (amounts.Life <= 0 && amounts.EnergyShield <= 0) return;

        var vitality = TotemVitality.GetOrCreateValue(totem);
        if (amounts.Life > 0 && totem.Life < totem.MaxLife)
        {
            vitality.LifeLeech.Configure(now, new(1, totem.MaxLife * LeechLimits.BaseLifeManaRatePercentPerMinute / 6000d, 1));
            vitality.LifeLeech.Grant(now, amounts.Life, totem.MaxLife, totem.MaxLife * LeechLimits.BaseInstancePercent / 100d);
        }
        if (amounts.EnergyShield > 0)
        {
            var snapshot = player.Instance?.PlayersSnapshot ?? [];
            if (HasAnyTotemRegenOrShieldSharedAura(player, snapshot))
                SyncTotemShieldMaximum(vitality, TotemRegenAndShieldAuras(player, snapshot, totem.At, now).MaxEnergyShield, refill: false);
            uint maxShield = vitality.Shield.Maximum;
            if (maxShield > 0 && !vitality.Shield.Full)
            {
                vitality.ShieldLeech.Configure(now, new(1, maxShield * LeechLimits.BaseEnergyShieldRatePercentPerMinute / 6000d, 1));
                vitality.ShieldLeech.Grant(now, amounts.EnergyShield, maxShield, maxShield * LeechLimits.BaseInstancePercent / 100d);
            }
        }
    }

    /// <summary>Advances passive totem life regeneration, defensive aura regeneration/ES recharge (Vitality, Discipline),
    /// and totem self-leech recovery for all living totems.</summary>
    public static void TickTotemRegenLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || player.Totems.All.Count == 0) return;
        var sources = StatSourceValues(player);
        int pctPerMin = sources.GetValueOrDefault(Stat.TotemsRegeneratePctLifePerMinute);
        int flatPerMin = sources.GetValueOrDefault(Stat.TotemsRegenerateLifePerMinute);
        var burningGrounds = BurningGroundsForTotems.TryGetValue(player, out var exposure)
            && exposure.Area.TryGetTarget(out var currentArea) && ReferenceEquals(currentArea, player.Area) ? exposure.Grounds : null;
        int damagedTotemsDied = 0;
        var snapshot = player.Instance?.PlayersSnapshot ?? [];
        bool hasRegenOrShieldAuras = HasAnyTotemRegenOrShieldSharedAura(player, snapshot);
        bool hasPassiveRegen = pctPerMin > 0 || flatPerMin > 0;
        foreach (var totem in player.Totems.Living(now))
        {
            bool hasVitality = TotemVitality.TryGetValue(totem, out var vitality);
            if (totem.IncomingPoisons is { Poisoned: true } poisons)
            {
                var variety = Monsters.Find(totem.VarietyId);
                int baseChaos = variety is null ? 0 : Monsters.BaseResistance(variety, totem.Level, DamageType.Chaos) ?? 0;
                int resistance = DamageModel.Capped(baseChaos + PlayerStat(player, Stat.TotemChaosResistancePct),
                    DamageModel.DefaultMaxResistance);
                double factor = PlayerStat(player, Stat.TotemChaosImmunity) == 0
                    ? .2 * (1 - resistance / 100d) : 0;
                uint damage = (uint)poisons.Advance(now, factor, totem.Life);
                totem.Life -= Math.Min(totem.Life, damage);
                if (totem.Life == 0)
                {
                    totem.DiedAt = now;
                    damagedTotemsDied++;
                    continue;
                }
            }
            if (burningGrounds is not { Count: > 0 } && !hasPassiveRegen && !hasRegenOrShieldAuras && !hasVitality) continue;
            var (maxShield, esRechargeRate, auraLifeRegen) = hasRegenOrShieldAuras
                ? TotemRegenAndShieldAuras(player, snapshot, totem.At, now) : default;
            if (burningGrounds is not { Count: > 0 } && !hasPassiveRegen && !hasVitality && auraLifeRegen <= 0 && maxShield == 0)
                continue;
            vitality ??= TotemVitality.GetOrCreateValue(totem);
            double prevAt = vitality.LastAt;
            double elapsed = double.IsNaN(prevAt) || player.Paused ? 0 : Math.Max(0, now - prevAt);
            vitality.LastAt = now;
            SyncTotemShieldMaximum(vitality, maxShield, refill: false);
            if (elapsed > 0)
            {
                double groundDamage = 0;
                if (burningGrounds is not null) foreach (var ground in burningGrounds)
                {
                    if (Dist(totem.At, ground.At) > ground.Radius) continue;
                    double seconds = Math.Max(0, Math.Min(now, ground.Until) - Math.Max(now - elapsed, GroundStarts.TryGetValue(ground, out var start) ? start.Time : 0));
                    groundDamage = Math.Max(groundDamage, seconds * ground.Stats.GetValueOrDefault(Stat.BaseFireDamageTakenPerMinute) / 60d);
                }
                if (groundDamage > 0)
                {
                    var variety = Monsters.Find(totem.VarietyId);
                    int resistance = variety is null ? 0 : Monsters.BaseResistance(variety, totem.Level, DamageType.Fire) ?? 0;
                    var aura = TotemDefensiveAuras(player, totem.At, now, snapshot);
                    resistance += TotemElementalResistanceBonus(CharacterPlayerStats(player)) + aura.FireResistance;
                    int maximum = DamageModel.DefaultMaxResistance + aura.FireMaxResistance;
                    vitality.Burning += groundDamage * .2 * (1 - DamageModel.Capped(resistance, maximum) / 100d);
                    int damage = (int)Math.Min(int.MaxValue, Math.Floor(vitality.Burning));
                    vitality.Burning -= damage;
                    if (damage > 0) damage = vitality.Shield.Damage(damage, bypass: false, now);
                    totem.Life -= Math.Min(totem.Life, (uint)damage);
                    if (totem.Life == 0)
                    {
                        totem.DiedAt = now;
                        damagedTotemsDied++;
                        continue;
                    }
                }
                else vitality.Burning = 0;
            }
            if (elapsed > 0)
            {
                long totalFlatPerMin = Math.Max(0L, flatPerMin) + Math.Max(0L, auraLifeRegen);
                if ((pctPerMin > 0 || totalFlatPerMin > 0) && totem.Life < totem.MaxLife)
                {
                    double perSecond = (totem.MaxLife * Math.Max(0, pctPerMin) / 100.0 + totalFlatPerMin) / 60.0;
                    vitality.LifeCarry += perSecond * elapsed;
                    uint whole = (uint)Math.Min(totem.MaxLife - totem.Life, Math.Floor(vitality.LifeCarry));
                    if (whole > 0)
                    {
                        totem.Life += whole;
                        vitality.LifeCarry -= whole;
                    }
                }
                if (vitality.LifeLeech.Count > 0)
                {
                    if (totem.Life >= totem.MaxLife)
                    {
                        vitality.LifeLeech.Clear(now);
                        vitality.LifeLeechCarry = 0;
                    }
                    else
                    {
                        double leeched = vitality.LifeLeechCarry + vitality.LifeLeech.TakeRecovery(now);
                        uint whole = (uint)Math.Min(totem.MaxLife - totem.Life, Math.Floor(leeched));
                        if (whole > 0) totem.Life += whole;
                        vitality.LifeLeechCarry = totem.Life >= totem.MaxLife ? 0 : leeched - whole;
                        if (totem.Life >= totem.MaxLife) vitality.LifeLeech.Clear(now);
                    }
                }
                if (totem.Life >= totem.MaxLife) vitality.LifeCarry = 0;
                if (vitality.Shield.Maximum > 0)
                {
                    if (!vitality.Shield.Full)
                    {
                        vitality.EsRechargeRatePct = esRechargeRate;
                        vitality.Shield.Advance(prevAt, now, vitality.ShieldStatLookup, alive: true);
                    }
                    if (vitality.ShieldLeech.Count > 0)
                    {
                        if (vitality.Shield.Full) vitality.ShieldLeech.Clear(now);
                        else
                        {
                            vitality.Shield.Gain(vitality.ShieldLeech.TakeRecovery(now));
                            if (vitality.Shield.Full) vitality.ShieldLeech.Clear(now);
                        }
                    }
                }
                else if (vitality.ShieldLeech.Count > 0)
                {
                    vitality.ShieldLeech.Clear(now);
                }
            }
            else if (totem.Life >= totem.MaxLife)
            {
                vitality.LifeCarry = 0;
                vitality.LifeLeechCarry = 0;
                if (vitality.LifeLeech.Count > 0) vitality.LifeLeech.Clear(now);
            }
        }
        if (damagedTotemsDied > 0)
        {
            SkillDynamic.MarkChanged(player, SkillDynamicKey.TotemLiving);
            TotemsDiedLocked(player, now, CharacterPlayerStats(player), damagedTotemsDied);
        }
    }

    static IReadOnlyList<GameServer.Core.World.ClientPathfinder.Blocker> TotemPlacementBlockers(Player player,
        uint objectId, bool ballista, int group, int bonusSlots, int limit, int? ordinaryLimit, double now,
        (int Effect, int Limit)? effectCap)
    {
        var blockers = player.MonsterPlacementBlockers(objectId);
        List<GameServer.Core.World.ClientPathfinder.Blocker>? skip = null;
        foreach (var t in player.Totems.All)
            if (t.DiedAt is null && !t.Alive(now))
                (skip ??= []).Add(new(t.At.X, t.At.Y, t.BodySize));
        foreach (var t in player.Totems.Replacements(limit, now, ordinaryLimit, ballista, group, bonusSlots, effectCap))
            if (t.DiedAt is null)
                (skip ??= []).Add(new(t.At.X, t.At.Y, t.BodySize));
        if (skip is null) return blockers;
        var filtered = new List<GameServer.Core.World.ClientPathfinder.Blocker>(blockers.Count);
        for (int i = 0; i < blockers.Count; i++)
        {
            int match = skip.IndexOf(blockers[i]);
            if (match >= 0) skip.RemoveAt(match);
            else filtered.Add(blockers[i]);
        }
        return new GameServer.Core.World.BlockerSet(filtered);
    }

    /// <summary>
    /// Summons one totem of a skill at a point: Life from the variety's base at the gem's level requirement (PoB's totem
    /// level; the MinionLife column, as the client derives it) with totem_life_+%, duration base_totem_duration with
    /// totem_duration_+% only (wiki Totem), limit Character.ot's 1 plus number_of_additional_totems_allowed (the player's
    /// and the skill's), replacing the oldest. Its aura's stats and radius are the skill's at this moment. Null when the
    /// limit is below one (the client refuses the use itself then) or the player is gone.
    /// </summary>
    public static Task<uint?> CreateTotem(Player player,
        ushort skillId, int effect, int gemLevel, MonsterCatalog.Variety variety, (int X, int Y) at, Func<bool>? current = null) =>
        CreateTotem(player, skillId, effect, gemLevel, variety, at, current, null);

    internal static Task<uint?> CreateTotem(Player player,
        ushort skillId, int effect, int gemLevel, MonsterCatalog.Variety variety, (int X, int Y) at, Func<bool>? current,
        Func<Task<bool>>? finishPlacement)
        => CreateTotems(player, skillId, effect, gemLevel, variety, at, current, finishPlacement, count: 1);

    // The local contribution to uncapped fire resistance minus the effective cap.
    static long TotemFireMargin(TotemDefences defences) =>
        (long)defences.FireResistance - Math.Min(DamageModel.MaxResistCap, DamageModel.DefaultMaxResistance + defences.FireMaxResistance);

    static (byte Level, int BaseLife, uint Life, int Resistance) TotemPlacementStats(Player player, int effect,
        int gemLevel, MonsterCatalog.Variety variety, (int X, int Y) requested, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> stats, TotemDefences? preview = null)
    {
        int Get(uint k) => stats.GetValueOrDefault(k);
        byte level = (byte)Math.Clamp(Get(Stat.TotemSupportGemLevel) is > 0 and var supportLevel
            ? supportLevel : SkillsFor(player).PlayerLevelReq(effect, gemLevel), 1, 100);
        int baseLife = Monsters.BaseLife(variety, level) ?? 1;
        int moreLifePerTotem = Get(Stat.StygianSpireTotemLifePlusPctFinalPerMaximumTotem);
        double moreLife = (moreLifePerTotem == 0 ? 1
            : Math.Max(0, 1 + moreLifePerTotem * (double)TotemAllowance(player, effect, own, stats) / 100))
            * Math.Max(0, 1 + Get(Stat.TotemLifePlusPctFinal) / 100d);
        int elementalResistance = TotemElementalResistanceBonus(stats);
        long increasedLife = Get(Stat.TotemLifePlusPct);
        if (Get(Stat.TotemLifeIncreasedByOvercappedFireResistance) != 0)
        {
            var defences = preview ?? (HasAnyDefensiveSharedAura(player) ? TotemDefensiveAuras(player, requested, AreaTime(player)) : default);
            int fire = TotemUncappedResistance(variety, level, DamageType.Fire, elementalResistance);
            increasedLife += Math.Max(0L, fire + TotemFireMargin(defences));
        }
        uint life = (uint)Math.Clamp(baseLife * (100d + increasedLife) / 100d * moreLife, 1, int.MaxValue);
        return (level, baseLife, life, elementalResistance);
    }

    static async Task<uint?> CreateTotems(Player player,
        ushort skillId, int effect, int gemLevel, MonsterCatalog.Variety variety, (int X, int Y) at, Func<bool>? current,
        Func<Task<bool>>? finishPlacement, int count, int? formationRadius = null,
        IReadOnlyList<(int X, int Y)>? spots = null)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return null;
        var stats = SupportedStats(player, skillId);
        var own = SupportedSkill(player, skillId).Stats;
        int Get(uint k) => stats.GetValueOrDefault(k);
        int limit = TotemLimit(player, skillId);
        if (limit < 1) return null;
        bool decoy = SkillsFor(player).EffectId(effect) == "DecoyTotem";
        (int X, int Y) requested = (Math.Clamp(at.X, 0, Math.Max(0, player.Layout.GridW - 1)),
            Math.Clamp(at.Y, 0, Math.Max(0, player.Layout.GridH - 1)));
        var (level, baseLife, life, elementalResistance) = TotemPlacementStats(player, effect, gemLevel, variety, requested, own, stats);
        double seconds = Get(Stat.BaseTotemDuration) / 1000d * TotemDurationFactor(Get(Stat.TotemDurationPlusPct));
        TotemState.Aura? aura = null;
        if (SkillsFor(player).EffectId(effect) is { } id && TotemAuras.TryGetValue(id, out var source))
        {
            var area = SkillAreaStats(player, own, effect, CharacterPlayerStats(player));
            int Area(uint name) => (name == Stat.SkillAreaOfEffectPlusPct ? player.Pools.AuraAreaPct : 0)
                + area.GetValueOrDefault(name);
            var buffStats = TotemBuffStats.GetValueOrDefault(source.Buff) ?? [];
            aura = new(source.Buff, SkillArea.Radius(source.Radius, Area, spell: true),
                RejuvenationAuraStats(buffStats, own, Get(Stat.RejuvenationTotemPctLifeRegenerationAddedAsManaRegeneration)))
            {
                HitRedirectPercent = own.GetValueOrDefault(Stat.VaalRejuvenationTotemPctDamageTakenAppliedToTotemInstead),
                SkillAuraEffectPct = own.GetValueOrDefault(Stat.AuraEffectPlusPct),
            };
        }
        int bodySize = Math.Clamp(variety.ObjectSize - 1, -1, 127);
        bool searingBond = IsSearingBond(player, effect);
        int placementGroup = searingBond ? SearingBondPlacementGroup : 0;
        var place = requested;
        var playerStats = CharacterPlayerStats(player);
        bool SingleTotem() => GolemStat(playerStats, Stat.Maximum1TotemAtATime) != 0;
        int? SharedOrdinaryLimit() => SingleTotem() ? null : OrdinaryTotemLimit(playerStats);
        int? perEffectLimit = playerStats.GetValueOrDefault(Stat.Maximum2OfSameTotem) != 0 ? 2 : null;
        bool ballista = BallistaEffect(player, effect) && GolemStat(own, Stat.IsRangedAttackTotem) != 0;
        bool earthbreaker = EarthbreakerPathAvailable(player, skillId);
        bool spellTotem = (SpellTotemEffect(player, effect) || ballista || earthbreaker || NativeProjectileTotem(player, effect)
            || SkillsFor(player).EffectId(effect) == VaalAncestralWarchiefEffect) && IsTotemSkill(player, skillId);
        var sourceGem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId).Gem;
        var proxy = spellTotem ? TotemProxy(player, skillId) : null;
        if (spellTotem && proxy is null) return null;
        int BonusSlots(int ordinary, bool singleTotem) =>
            (ballista || searingBond) && !singleTotem ? Math.Max(0, limit - ordinary) : 0;
        // A totem that places its own skill (everything except an adopted projectile spell) carries the granted proxy
        // its object names for the action, with the skill's stats and area radius and no pathing, so the client can play
        // what it does. A dedicated nova hits at the end of each cast (TotemNovaLocked).
        // A spell totem runs through SpellTotems.cs (Effect >= 0).
        int radius = decoy
            ? SkillRadius(player, (int)TotemTargetRange(player, skillId), own, spell: true, effect, playerStats)
            : SkillRadius(player, own, spell: true, effect);
        GrantedSkill? action = proxy;
        TotemState.Strike? strike = null;
        if (!spellTotem && TotemProxy(player, skillId) is { } granted)
        {
            // The spell totems' proxy (totem flags cleared, cast time and speed its own): with the gem's own stats
            // (is_totem, base_skill_is_totemified) the client takes the action for a totem placement and plays nothing.
            var payload = (granted.Stats ?? []).ToList();
            if (Stat.ActiveSkillAreaOfEffectRadius is var radiusKey) payload.Add((radiusKey, radius));
            payload.Add((Stat.SkillIsNonPathing, 1));
            action = granted with { Stats = payload };
            if (TotemNova(player, effect)) strike = new(TotemActionSkill, radius);
        }
        ushort grantedId = action is null ? (ushort)0 : TotemActionSkill;
        var flamewood = TotemFlamewood(player, skillId);
        GrantedSkill[] totemSkills = (action, flamewood) switch
        {
            ({ } primary, { } flame) => [primary, flame.Grant],
            ({ } primary, null) => [primary],
            (null, { } flame) => [flame.Grant],
            _ => [],
        };
        // Devouring Totem's effect is not a hit: it eats the corpses near it (TotemDevourLocked).
        int Perk(uint name) => Get(name) is var value && value != 0 ? value : GolemStat(own, name);
        TotemState.Devour? devour = SkillsFor(player).EffectId(effect) == "DevouringTotem"
            ? new(Perk(Stat.CorpseConsumptionLifeToGain), Perk(Stat.CorpseConsumptionManaToGain)) : null;
        bool Valid() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && current?.Invoke() != false;
        (int X, int Y)? ClearPosition(uint objectId)
        {
            if (bodySize < 0) return place;
            int width = player.Layout.GridW, height = player.Layout.GridH;
            if (width <= 0 || height <= 0) return place;
            double now = AreaTime(player);
            bool Floor(int x, int y) => player.Layout.WalkableFor(x, y, bodySize) && !player.Barrier.Contains((x, y));
            int ordinary = OrdinaryTotemLimit(playerStats);
            bool singleTotem = SingleTotem();
            var blockers = TotemPlacementBlockers(player, objectId, ballista, placementGroup,
                BonusSlots(ordinary, singleTotem), limit, singleTotem ? null : ordinary, now,
                perEffectLimit is int cap ? (effect, cap) : null);
            if (formationRadius is int radius)
            {
                int slots = Math.Min(count, limit);
                // The native formation samples the circumference at (actual count + 1) times the radius stat.
                // If a cell is blocked, search inward toward the requested centre before trying another angle.
                double distance = (slots + 1d) * radius;
                var rng = AreaRng(player);
                bool InFormation((int X, int Y) cell) => Floor(cell.X, cell.Y)
                    && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(requested, cell, sight, 1))
                    && (player.Barrier.Count == 0 || ClientPathfinder.Line(requested, cell).All(p => !player.Barrier.Contains(p)));
                for (int attempt = 0; attempt < slots; attempt++)
                {
                    var (y, x) = Math.SinCos(rng.Next(1024) * (Math.Tau / 1024));
                    var edge = (X: Math.Clamp(requested.X + (int)(distance * x), 0, width - 1),
                        Y: Math.Clamp(requested.Y - (int)(distance * y), 0, height - 1));
                    foreach (var cell in ClientPathfinder.Line(edge, requested))
                        if (InFormation(cell) && CollisionEscape.Clear(cell, width, height, Floor, blockers, moverSize: bodySize))
                            return cell;
                }
                return CollisionEscape.Find(requested, width, height, (x, y) => InFormation((x, y)), blockers,
                    maxRadius: TotemPlacementSearchRadius, moverSize: bodySize);
            }
            if (CollisionEscape.Clear(place, width, height, Floor, blockers, moverSize: bodySize)) return place;
            if (CollisionEscape.Find(place, width, height, Floor, blockers,
                maxRadius: TotemPlacementSearchRadius, moverSize: bodySize) is { } nearAim) return nearAim;
            var around = player.Walk.Position(now);
            around = (Math.Clamp(around.X, 0, width - 1), Math.Clamp(around.Y, 0, height - 1));
            if (CollisionEscape.Clear(around, width, height, Floor, blockers, moverSize: bodySize)) return around;
            return CollisionEscape.Find(around, width, height, Floor, blockers,
                maxRadius: TotemPlacementSearchRadius, moverSize: bodySize) ?? around;
        }
        bool walkingCrab = spellTotem && variety.Id == "Metadata/Monsters/Totems/CrabTotem";
        int movementPct = walkingCrab ? GolemStat(stats, Stat.TotemMovementSpeedPlusPct) : 0;
        bool onslaughtChanged = false;
        void Activate(uint objectId, WorldRecordBuilder bytes)
        {
            double now = AreaTime(player);
            var ownStrike = strike is null ? null : new TotemState.Strike(strike.GrantedId, strike.Radius);
            var ownDevour = devour is null ? null : new TotemState.Devour(devour.Life, devour.Mana);
            var placed = new TotemState.Totem(objectId, skillId, place, life, now + seconds, aura, ownStrike, grantedId, ownDevour,
                row: variety.Row, varietyId: variety.Id, level: level, effectRow: effect)
            { Effect = spellTotem ? effect : -1, SourceGem = sourceGem,
                PhysicalDamageReductionPct = Get(Stat.TotemAdditionalPhysicalDamageReductionPct),
                SkillElementalResistancePct = TotemElementalResistanceBonus(own),
                SkillFireBurstPct = own.GetValueOrDefault(Stat.TotemPctMaximumLifeInflictedAsAoeFireDamageWhenHit),
                SourceHost = SupportedSkill(player, skillId).Host, SourceItem = SupportedSkill(player, skillId).SourceGem,
                DecoyRadius = decoy && grantedId != 0 ? radius : 0, BodySize = Math.Max(0, bodySize),
                PlacementGroup = placementGroup,
                Movement = walkingCrab ? new(player.NewMonsterWalk(objectId, place.X, place.Y,
                    variety.MovementSpeed * Math.Max(0, 1 + movementPct / 100d), bodySize, unique: false),
                    () => AreaTime(player), variety.AggroRange) : null };
            int ordinaryLimit = OrdinaryTotemLimit(playerStats);
            bool singleTotem = SingleTotem();
            if (searingBond) SearingBondSources.AddOrUpdate(placed, new(own));
            placed.Ballista = ballista;
            placed.BonusSlots = BonusSlots(ordinaryLimit, singleTotem);
            if (spellTotem) BindTotemSource(player, placed);
            if (formationRadius is not null) FormationTargets.Add(placed, new(requested));
            BindFocusedBallista(player, placed);
            if (flamewood is not null) FlamewoodTotems.Add(placed, flamewood with { });
            if (CastingMasterDistiller(player, skillId) is { } distiller) TotemDistillers.Add(placed, distiller);
            if (HasAnyDefensiveSharedAura(player)
                && TotemDefensiveAuras(player, placed.At, now).MaxEnergyShield is uint initialShield and > 0)
                SyncTotemShieldMaximum(TotemVitality.GetOrCreateValue(placed), initialShield, refill: true);
            var replaced = player.Totems.Place(placed, limit, now, singleTotem ? null : ordinaryLimit, perEffectLimit);
            if (replaced.Count == 0 && playerStats.GetValueOrDefault(Stat.TotemsNearbyEnemiesDamageTakenPlusPct) != 0)
                PresentNearby(player);
            // The owner's minion roster lists a placed totem, as the official servers do; the client's totem counter counts
            // these. Written where the totem enters its state, so a cancelled placement never lists one, and in the same
            // batch as the removal of a replaced one (TotemRecords).
            bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id, [new(objectId, skillId, TotemMinionType)],
                CanDetonateMines(player)));
            onslaughtChanged |= TotemSummonedLocked(player, placed.At, now, playerStats);
            if (playerStats.GetValueOrDefault(Stat.TotemsTauntEnemiesAroundThemForXSecondsWhenSummoned) is > 0 and var tauntSeconds)
                TauntFromTotemLocked(player, placed, 30, tauntSeconds, now);
            StartTotemTimer(player);
            if (replaced.Count > 0)
            {
                foreach (var old in replaced)
                {
                    player.RemoveBlocker(old.Id);
                    StopTotemChannel(player, old, bytes);
                    StopSearingBond(old, bytes);
                    TotemChannels.Remove(old);
                    CrabWalkTracks.Remove(old);
                    player.ProjectileRuntime?.RetireTotemStormCall(old);
                    TotemVitality.Remove(old);
                    player.Area.Buffs.Clear(old.Id, TrarthanRuin, old.Id);
                }
                PresentNearby(player);
                TotemsDiedLocked(player, now, playerStats, replaced.Count);
            }
            // A player totem blocks enemy monsters while players pass through it (Positioned +0x1e0 bit 15).
            if (bodySize >= 0 && !walkingCrab)
                player.SetObjectBlocker(objectId, place.X, place.Y, bodySize, true, null, blocksPlayer: false);
            if (NativeProjectileTotem(player, effect) && seconds > 0)
            {
                var groundStats = SkillAreaStats(player, own, effect, playerStats);
                int bonusArea = groundStats.GetValueOrDefault(Stat.HolyFlameTotemConsecratedGroundAreaPlusPct);
                if (bonusArea != 0)
                    groundStats[SkillArea.Increase] = groundStats.GetValueOrDefault(SkillArea.Increase) + bonusArea;
                int groundRadius = SkillArea.Radius(16, key => groundStats.GetValueOrDefault(key), spell: true);
                var ground = CreateOwnConsecratedGroundLocked(player, place, groundRadius, now + seconds, playerStats,
                    groundStats.GetValueOrDefault(Stat.FlameTotemConsecratedGroundEnemyDamageTakenPlusPct));
                player.FlaskGrounds.Add(ground with
                {
                    SourceAlive = placed.Alive,
                    GrantsCurseImmunity = ground.Kind == FlaskGrounds.Kind.ConsecratedGround
                        && Get(Stat.ConsecratedGroundImmuneToCurses) != 0,
                });
                PresentNearby(player);
            }
            Console.WriteLine($"[gateway] {CharacterName(player)}: totem 0x{objectId:x} {variety}@{level} at ({place.X}, {place.Y}), "
                + $"life {life}, {seconds:0.##} s, limit {limit}, {replaced.Count} replaced"
                + (aura is null ? "" : $", aura {aura.Row} radius {aura.Radius}")
                + (spellTotem ? ", flies its spell" : grantedId == 0 ? ", no action skill" : $", action 0x{grantedId:x}")
                + (strike is null ? "" : $", nova radius {strike.Radius}")
                + (devour is null ? "" : $", devours {devour.Life} life / {devour.Mana} mana a corpse"));
        }

        await EnsureMonsterTypeSent(player, variety, level, Valid);
        uint? created = null;
        bool threeTotems = false;
        // The objects are registered and created at the send gate, so the tick's presentation never sends a totem the client lacks.
        await SendWorldBatch(player, [], admission =>
        {
            if (!Valid()) return null;
            if (count > 1)
            {
                limit = TotemLimit(player, skillId);
                if (limit < 1) return null;
                playerStats = CharacterPlayerStats(player);
            }
            var bytes = new WorldRecordBuilder(player, admission);
            var objectStats = new List<(uint, int)>();
            if (life != baseLife) objectStats.Add((Stat.MaximumLife, (int)life));
            if (spellTotem && Stat.UsesNoMana is var noMana) objectStats.Add((noMana, 1));
            if (movementPct != 0) objectStats.Add((Stat.MovementVelocityPlusPct, movementPct));
            if (elementalResistance != 0)
                objectStats.Add((Stat.BaseResistAllElementsPct, elementalResistance));
            if (GolemStat(stats, Stat.TotemsActionSpeedCannotBeModifiedBelowBase) != 0)
                objectStats.Add((Stat.ActionSpeedCannotBeReducedBelowBase, 1));
            if (TotemCannotBeStunned(stats))
                objectStats.Add((Stat.BaseCannotBeStunned, 1));
            int toPlace = Math.Min(count, limit);
            for (int i = 0; i < toPlace; i++)
            {
                uint objectId = player.TakeObjectId();
                // A caller-supplied spot per totem when placing multiple; a single totem starts at the aimed point.
                place = toPlace > 1 && spots is { Count: var n } && i < n
                    ? (Math.Clamp(spots[i].X, 0, Math.Max(0, player.Layout.GridW - 1)),
                        Math.Clamp(spots[i].Y, 0, Math.Max(0, player.Layout.GridH - 1)))
                    : requested;
                if (ClearPosition(objectId) is not { } point) continue;
                place = point;
                var blob = new MonsterObject(place.X, place.Y, life, variety.ComponentsOrBase, StateMachine: variety.StateMachine,
                    TransitionState: variety.TransitionStates, Team: 0, Skills: totemSkills.Length == 0 ? null : totemSkills,
                    Stats: objectStats) { LifeData = variety.LifeData, Chain = variety.Chain, IsMinion = true };
                bytes.Create(objectId, InstanceEntities.CreateObject(objectId,
                    InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level)), blob.Blob()));
                bytes.Presentation(objectId, InstanceProtocol.EnterWakeZone(objectId));
                // The Emerge action needs neither a Transitionable component nor a granted actor skill.
                if (Emerges.SkillId is ushort emerge)
                    bytes.Presentation(objectId, InstanceProtocol.ActionStartedNow(objectId, place.X, place.Y, place.X, place.Y,
                        emerge, player.NextActionSequence(), 0x0800, objectId));
                if (finishPlacement is null) Activate(objectId, bytes);
                else player.Totems.PendingPlacements.Add(objectId);
                created ??= objectId;
            }
            if (finishPlacement is null)
            {
                DetonateSearingBondsLocked(player, playerStats, limit, SharedOrdinaryLimit(), bytes);
                TotemRecords(player, bytes);
                threeTotems = created is not null && player.Totems.Living(AreaTime(player)).Take(3).Count() == 3;
            }
            return bytes.Build();
        });
        if (onslaughtChanged) await SendKillOnslaught(player);
        if (threeTotems) await AwardAchievementItem(player, "HaveThreeTotems");
        if (created is not uint pendingId || finishPlacement is null) return created;
        bool active = false;
        try
        {
            while (await finishPlacement())
            {
                bool paused = false;
                await SendWorldBatch(player, [player.Connection.WorldOutput.PublishedObject(pendingId)], admission =>
                {
                    if (!Valid()) return null;
                    if (player.Paused) { paused = true; return null; }
                    limit = TotemLimit(player, skillId);
                    if (limit < 1) return null;
                    playerStats = CharacterPlayerStats(player);
                    var bytes = new WorldRecordBuilder(player, admission);
                    var clear = ClearPosition(pendingId) ?? place;
                    if (clear != place)
                    {
                        place = clear;
                        bytes.World(pendingId, InstanceProtocol.Teleport(pendingId, place.X, place.Y, worldZ: InstanceProtocol.FollowTerrainZ));
                    }
                    if (!player.Totems.PendingPlacements.Remove(pendingId)) return null;
                    Activate(pendingId, bytes);
                    DetonateSearingBondsLocked(player, playerStats, limit, SharedOrdinaryLimit(), bytes);
                    TotemRecords(player, bytes);
                    threeTotems = player.Totems.Living(AreaTime(player)).Take(3).Count() == 3;
                    active = true;
                    return bytes.Build();
                });
                if (!paused) break;
            }
            if (onslaughtChanged) await SendKillOnslaught(player);
            if (threeTotems) await AwardAchievementItem(player, "HaveThreeTotems");
            return active ? pendingId : null;
        }
        finally
        {
            bool removePending = false;
            if (!active && !player.Closed && !player.LeavingArea)
                using (ProjectileMutation(player, advance: false))
                    removePending = player.Totems.PendingPlacements.Remove(pendingId);
            if (removePending)
                await SendWorldRemoval(player, pendingId, "cancelled totem placement");
        }
    }

    /// <summary>The potential placements per action. A skill with a cooldown spends one stored use per totem.</summary>
    public static int TotemsPerUse(Player player, ushort skillId) =>
        CooldownForSkill(player, skillId) is not { Uses: 1 } && WantsTwoTotems(player, skillId) ? 2 : 1;

    static bool WantsTwoTotems(Player player, ushort skillId)
    {
        var own = SupportedSkill(player, skillId);
        return GolemStat(own.Stats, Stat.Summon2Totems) != 0
            || own.Supports.Any(s => s.Effect.Id is "SupportMultipleTotems" or "SupportMultipleTotemsRoyale")
            || Random.Shared.Next(100) < GolemStat(SupportedStats(player, skillId), Stat.ChanceToSummonTwoTotemsPct);
    }

    /// <summary>Where one use's totems stand: side by side across the line from the caster to the aimed point, centred
    /// on that point, a body and a gap apart. The spacing is the server's own; the client is not told a formation.</summary>
    public static (int X, int Y)[] TotemSpots((int X, int Y) from, (int X, int Y) at, int count, int objectSize)
    {
        if (count <= 1) return [at];
        double dx = at.X - from.X, dy = at.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
        // Across the cast line; a totem placed on the caster's own cell has none, so the row lies along X.
        var (acrossX, acrossY) = length < 1 ? (1d, 0d) : (-dy / length, dx / length);
        double step = Math.Max(6, objectSize * 2 + 2);
        return [.. Enumerable.Range(0, count).Select(i => (i - (count - 1) / 2d) * step)
            .Select(offset => ((int)Math.Round(at.X + acrossX * offset), (int)Math.Round(at.Y + acrossY * offset)))];
    }

    const string TotemSummonedInPastTwoSeconds = "Totem.SummonedInPastTwoSeconds";

    static bool TotemSummonedLocked(Player player, (int X, int Y) at, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        player.RecentEvents.Record(StatConditions.SummonedTotem, now);
        player.RecentEvents.Record(TotemSummonedInPastTwoSeconds, now, seconds: 2);
        int criticalDuration = stats.GetValueOrDefault(Stat.IncreasedCriticalStrikeChanceBuffForXMillisecondsOnPlacingATotem);
        if (criticalDuration > 0)
        {
            player.RecentEvents.Record(TotemPlacementCriticalEvent, now, criticalDuration / 1000d);
            EnsureConditionalItemPools(player);
        }
        if (criticalDuration > 0 || stats.GetValueOrDefault(Stat.AttackAndCastSpeedPlusPctOnPlacingTotem) != 0)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            PresentStats(player);
        }
        if (stats.GetValueOrDefault(Stat.GainArcaneSurgeWhenYouSummonATotem) != 0)
            GainArcaneSurgeLocked(player, now);

        const int hinderRadius = 30;
        if (stats.GetValueOrDefault(Stat.TotemHinderNearbyEnemiesWhenSummonedWith25PctReducedMovementSpeed) != 0)
            foreach (var (_, enemy) in player.Area.MonstersNear(at, hinderRadius))
                if (enemy.Hostile && !enemy.Dead && enemy.Life > 0 && !enemy.Invulnerable
                    && Dist(enemy.Walk.Position(now), at) <= hinderRadius)
                    ApplyHinderLocked(enemy, now, fromTotem: true,
                        regeneration: stats.GetValueOrDefault(Stat.EnemiesYouHinderHaveLifeRegenerationRatePlusPct),
                        chaosTaken: stats.GetValueOrDefault(Stat.HinderEnemyChaosDamageTakenPlusPct));

        return stats.GetValueOrDefault(Stat.HasOnslaughtIfTotemSummonedRecently) != 0
            && KillOnslaughtOf(player).Gain(now, RecentlySeconds) && Marked(player, PlayerStatStep.Onslaught);
    }

    /// <summary>
    /// Before Ward, Energy Shield and Life take a hit (DamagePlayerHit, in the area's frame): the redirect stat's share of
    /// each part goes to the nearest living totem's Life, capped by it (PoB ModParser "taken from your nearest totem's life
    /// before you", HaveTotem; reducePoolsByDamage). No distance limit applies. What the player still takes.
    /// </summary>
    public static (int NonChaos, int Chaos) TotemsTakeHitLocked(Player player, int nonChaos, int chaos, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        int pct = TotemRedirectStat is var key ? Math.Clamp(stats.GetValueOrDefault(key), 0, 100) : 0;
        // The totems live on the connection clock; the hit's world time places the player.
        double clock = AreaTime(player);
        var at = player.Walk.Position(now);
        var rejuvenation = RejuvenationTotemAt(player, at);
        int vrtPct = rejuvenation is { } src ? RejuvenationRedirectPct(src.Owner, src.Totem.Aura!) : 0;
        var nearest = pct > 0 ? player.Totems.Nearest(at, clock) : null;
        if (rejuvenation is { } source && vrtPct > 0)
        {
            if (nearest is not null && ReferenceEquals(nearest, source.Totem))
                return RedirectTotemHitLocked(source.Owner, source.Totem, nonChaos, chaos,
                    Math.Min(100, vrtPct + pct), AreaTime(source.Owner), source.Owner == player ? stats : null);
            var afterVrt = RedirectTotemHitLocked(source.Owner, source.Totem, nonChaos, chaos,
                vrtPct, AreaTime(source.Owner), source.Owner == player ? stats : null);
            int remainingPct = Math.Min(pct, Math.Max(0, 100 - vrtPct));
            if (nearest is null || remainingPct <= 0) return afterVrt;
            var afterNearest = RedirectTotemHitLocked(player, nearest, nonChaos, chaos, remainingPct, clock, stats);
            int takenNonChaos = (nonChaos - afterVrt.NonChaos) + (nonChaos - afterNearest.NonChaos);
            int takenChaos = (chaos - afterVrt.Chaos) + (chaos - afterNearest.Chaos);
            return (Math.Max(0, nonChaos - takenNonChaos), Math.Max(0, chaos - takenChaos));
        }
        return nearest is not null
            ? RedirectTotemHitLocked(player, nearest, nonChaos, chaos, pct, clock, stats) : (nonChaos, chaos);
    }

    static (int NonChaos, int Chaos) RedirectTotemHitLocked(Player player, TotemState.Totem totem,
        int nonChaos, int chaos, int pct, double clock, IReadOnlyDictionary<uint, int>? stats)
    {
        uint before = totem.Life;
        var (keptNonChaos, life) = TotemState.Redirect(nonChaos, pct, before);
        var (keptChaos, left) = TotemState.Redirect(chaos, pct, life);
        totem.Life = left;
        RecoupTotemHitLocked(player, before - left, clock, stats);
        if (left == 0)
        {
            totem.DiedAt = clock;
            EndStormBurstTotem(player, totem, clock);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.TotemLiving);
            player.RemoveBlocker(totem.Id);
            MarkPlayerStats(player, PlayerStatStep.TotemAura);
            PresentNearby(player);
            SyncRejuvenationAllyZones(player, clock);
            TotemsDiedLocked(player, clock, stats ?? PlayerStatValues(player));
        }
        return (keptNonChaos, keptChaos);
    }

    // Totems died: with a living Unique enemy within the player's presence, Spirit of Kaom triggers (its node's
    // has_trigger_on_totem_death_in_presence_of_unique; the shared Spirit cooldown decides).
    static void TotemsDiedLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats, int count = 1)
    {
        if (player.PlayerLife == 0) return;
        int hexLevel = stats.GetValueOrDefault(Stat.RandomlyCursedWhenTotemsDieCurseLevel);
        for (int i = 0; hexLevel > 0 && i < count; i++)
            InflictTotemDeathHexLocked(player, hexLevel);
        if (UniqueInPresenceLocked(player, now))
            TriggerSpiritChieftainLocked(player, TotemDeathInPresenceOfUniqueTrigger, stats);
    }

    // The zones of the totems' auras (one per totem, at it) reaching the player; the strongest covering him applies.
    const ZoneKind TotemAuraZones = ZoneKind.TotemAuras;

    static TotemState.Totem? TotemAuraCovering(Player player, double now) => player.Totems.Living(now)
        .Where(t => t.Aura is not null && InZone(player, player.Id, TotemAuraZones, t.Id, player.Id))
        .OrderByDescending(t => t.Aura!.Stats.Sum(s => (long)s.Value)).FirstOrDefault();

    // The aura of the totem covering the living player joins his stats (CharacterPlayerStatsCore), with his aura effect.
    static void AddTotemAuraStats(Player player, StatMap stats)
    {
        double now = AreaTime(player);
        var covering = ReceivedTotemAura(player, now);
        // The player walking in or out of an aura is its zone's event; a totem's end is timed.
        double? next = null;
        double lastExpiry = now;
        foreach (var totem in player.Totems.Living(now))
        {
            lastExpiry = Math.Max(lastExpiry, totem.Until);
            if (totem.Aura is not null) next = Math.Min(next ?? double.PositiveInfinity, totem.Until);
        }
        const uint spire = Stat.DamageTakenPlusPctFinalIfYouHaveAnActiveTotemFromAbyssBloodline;
        if (stats.GetValueOrDefault(spire) != 0)
        {
            if (lastExpiry <= now || player.PlayerLife == 0) stats[spire] = 0;
            else next = Math.Min(next ?? double.PositiveInfinity, lastExpiry);
        }
        if (next is double changes) StatsChangeIn(changes - now);
        if (VaalWarchiefMeleeBonus(player, now) is > 0 and var melee)
            stats[Stat.SlamAncestorTotemGrantedMeleeDamagePlusPctFinal] = melee;
        if (SlashAncestorTotemPhysicalAddedAsFirePct(player, stats, now) is > 0 and var addedFire)
            stats[Stat.PhysicalDamagePctToAddAsFire] = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsFire) + addedFire);
        if (player.PlayerLife == 0 || covering is not { Totem.Aura: { } aura } source) return;
        if (source.Owner != player) StatsChangeIn(Math.Max(0, source.Totem.Until - AreaTime(source.Owner)));
        foreach (var (key, value) in aura.Stats)
            stats[key] = (int)Math.Clamp(stats.GetValueOrDefault(key)
                + TotemAuraStat(source.Owner, aura, value), int.MinValue, int.MaxValue);
    }

    // The totems as the client should see them, from the totems' timer and after a placement: expired ones die, their Life
    // (0x1b1), the dead ones' roster removal (0x2bc) and body removal (0x2bd), and the aura buff on the player (0x1c1 from
    // the totem, 0x1c2) with his stats.
    public static byte[]? TotemPresentation(Player player) => TotemRecords(player, new(player, null)) is { } batch
        ? [.. batch.Records.SelectMany(r => r.CopyBytes())] : null;

    static readonly RuleTable<TotemState.Totem, MonsterPoisons> BallistaReflectedPoisons = new();

    static void ReflectBallistaPoisonLocked(Player player, TotemState.Totem totem, double now,
        double dps, double duration, int count)
    {
        if (count <= 0 || !totem.Alive(now) || PlayerStat(player, Stat.TotemChaosImmunity) != 0) return;
        var poisons = BallistaReflectedPoisons.GetOrCreateValue(totem);
        int remaining = Math.Min(count, 100 - poisons.Stacks(now));
        for (int i = 0; i < remaining; i++) poisons.Add(now, dps, duration);
        if (remaining > 0)
            ShowDot(player, totem.Id, ref poisons.Buff, ref poisons.BuffSource, new(PoisonBuffRow, totem.Id,
                Stacks: (ushort)poisons.Stacks(now), U68: Buff.Seconds(poisons.Until - now)));
    }

    static bool TickBallistaPoisonLocked(Player player, TotemState.Totem totem, double now)
    {
        if (!BallistaReflectedPoisons.TryGetValue(totem, out var poisons)) return false;
        bool wasAlive = totem.Alive(now);
        if (wasAlive)
        {
            int baseChaos = Monsters.Find(totem.VarietyId) is { } variety
                ? Monsters.BaseResistance(variety, totem.Level, DamageType.Chaos) ?? 0 : 0;
            int resistance = DamageModel.Capped(baseChaos + PlayerStat(player, Stat.TotemChaosResistancePct), 75);
            double factor = PlayerStat(player, Stat.TotemChaosImmunity) == 0 ? 1 - resistance / 100d : 0;
            totem.Life -= (uint)poisons.Advance(now, factor, totem.Life);
            if (totem.Life == 0) totem.DiedAt = now;
        }
        if (totem.DiedAt is not null || poisons.Idle)
        {
            EndDot(player, totem.Id, ref poisons.Buff, poisons.BuffSource);
            BallistaReflectedPoisons.Remove(totem);
        }
        return wasAlive && totem.Life == 0;
    }

    static OutputBatch? TotemRecords(Player player, WorldRecordBuilder bytes)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea) return null;
        var totems = player.Totems;
        double now = AreaTime(player);
        var expired = totems.Expire(now);
        if (expired.Count > 0)
        {
            SkillDynamic.MarkChanged(player, SkillDynamicKey.TotemLiving);
            foreach (var t in expired) player.RemoveBlocker(t.Id);
            PresentNearby(player);
            int owned = expired.Count(t => t.MercenaryOwner is null);
            if (owned > 0) TotemsDiedLocked(player, now, CharacterPlayerStats(player), owned);
        }
        TickTotemRegenLocked(player, now);
        int poisonDeaths = 0;
        foreach (var t in totems.All)
        {
            if (TickBallistaPoisonLocked(player, t, now)) poisonDeaths++;
            if (t.DiedAt is not null)
            {
                player.RemoveBlocker(t.Id);
                StopTotemChannel(player, t, bytes);
                StopSearingBond(t, bytes);
                TotemChannels.Remove(t);
                CrabWalkTracks.Remove(t);
                RetireWinterOrbTotem(player, t);
                player.ProjectileRuntime?.RetireTotemStormCall(t);
                TotemVitality.Remove(t);
                player.Area.Buffs.Clear(t.Id, TrarthanRuin, t.Id);
                player.Area.Buffs.Clear(t.Id, IncinerateStagesBuff, t.Id);
                // Source 0 takes it off the roster; once, in the batch that carries its death.
                if (!t.RosterRemovalSent)
                {
                    t.RosterRemovalSent = true;
                    bytes.World(player.Id, InstanceEntities.PlayerMinionsChange(player.Id, [new(t.Id, 0, TotemMinionType)],
                        CanDetonateMines(player)));
                }
            }
            player.Area.Life.Set(t.Id, AreaLife.LifePool, t.DiedAt is null ? t.Life : 0);
            if (TotemVitality.TryGetValue(t, out var tv) && (tv.Shield.Maximum > 0 || tv.ShieldPublished))
            {
                player.Area.Life.Set(t.Id, AreaLife.EnergyShieldPool, t.DiedAt is null ? tv.Shield.Current : 0);
                tv.ShieldPublished = t.DiedAt is null && tv.Shield.Maximum > 0;
            }
        }
        if (poisonDeaths > 0)
        {
            SkillDynamic.MarkChanged(player, SkillDynamicKey.TotemLiving);
            MarkPlayerStats(player, PlayerStatStep.TotemAura);
            PresentNearby(player);
            SyncRejuvenationAllyZones(player, now);
            TotemsDiedLocked(player, now, CharacterPlayerStats(player), poisonDeaths);
        }
        foreach (var t in totems.Remove(now))
        {
            player.RemoveBlocker(t.Id);
            bytes.Remove(t.Id);
        }
        SyncZones(player, player.Id, TotemAuraZones, totems.Living(now)
                .Select(t => (t.Id, Radius: t.Aura?.Radius ?? VaalWarchiefActivationRange(player, t), t.At))
                .Where(t => t.Radius > 0),
            new(ReachesOnly(player.Id), Changed: _ => MarkPlayerStats(player, PlayerStatStep.TotemAura)));
        SyncRejuvenationAllyZones(player, now);
        SyncReceivedTotemAuraLocked(player, now, bytes);
        SyncVaalWarchiefBuff(player, now, bytes);
        return bytes.Count == 0 ? null : bytes.Build();
    }

    internal static void EndAreaTotems(Player player)
    {
        GameArea area;
        var retired = new List<uint>();
        MinionOwnershipChange[] rosterChanges;
        bool canDetonateMines = false;
        // Area exit can retire owner-local objects off-frame; shared delta changes are deferred below.
        using (LevelUpdatesFor(player).Gate.EnterScope())
        {
            var totems = player.Totems;
            if (totems.All.Count == 0 && totems.PendingPlacements.Count == 0) return;
            area = player.Area;
            double now = AreaTime(player);
            totems.KillAll(now);
            foreach (uint pending in totems.PendingPlacements)
                retired.Add(pending);
            foreach (var totem in totems.All)
            {
                player.RemoveBlocker(totem.Id);
                TotemChannels.Remove(totem);
                CrabWalkTracks.Remove(totem);
                RetireWinterOrbTotem(player, totem);
                player.ProjectileRuntime?.RetireTotemStormCall(totem);
                TotemVitality.Remove(totem);
                player.Area.Buffs.Clear(totem.Id, TrarthanRuin, totem.Id);
                player.Area.Buffs.Clear(totem.Id, IncinerateStagesBuff, totem.Id);
                if (SearingBondSources.TryGetValue(totem, out var source))
                {
                    foreach (uint beam in source.Beams.Values) retired.Add(beam);
                    SearingBondSources.Remove(totem);
                }
                retired.Add(totem.Id);
            }
            rosterChanges = player.Closed
                ? []
                : totems.All.Where(t => !t.RosterRemovalSent)
                    .Select(t => new MinionOwnershipChange(t.Id, 0, TotemMinionType)).ToArray();
            if (rosterChanges.Length > 0) canDetonateMines = CanDetonateMines(player);
            totems.Clear();
            foreach (var ground in player.FlaskGrounds.Expire(now))
                if (ground.Object is uint groundObject) retired.Add(groundObject);
        }

        static byte[] RemoveBytes(uint id)
        {
            var remove = InstanceProtocol.RemoveObject(id);
            BinaryPrimitives.WriteUInt32BigEndian(remove.AsSpan(6), uint.MaxValue);
            return remove;
        }

        if (area.Owned)
        {
            foreach (uint id in retired)
                area.Delta.RemoveSharedObject(id, RemoveBytes(id), $"0x02bd area exit removes totem object 0x{id:x}");
            if (rosterChanges.Length > 0 && !player.Closed)
                area.Delta.Add(player.Id, InstanceEntities.PlayerMinionsChange(player.Id, rosterChanges,
                    canDetonateMines), only: player);
            return;
        }

        // Purge AreaObjectRecords immediately (thread-safe) so returning/joining players never see ghost totems even if
        // this was the last player in the area and the frame driver stops before any deferred callback runs.
        foreach (uint id in retired)
            area.Objects.RecordDirect(id, RemoveBytes(id), AreaDelta.Kind.Remove, player);
        if (area.Driven)
            area.Defer(a =>
            {
                foreach (uint id in retired)
                    a.Delta.RemoveSharedObject(id, RemoveBytes(id), $"0x02bd area exit removes totem object 0x{id:x}");
                if (rosterChanges.Length > 0 && !player.Closed && ReferenceEquals(player.Area, a))
                    a.Delta.Add(player.Id, InstanceEntities.PlayerMinionsChange(player.Id, rosterChanges,
                        canDetonateMines), only: player);
            });
    }

    static void SyncReceivedTotemAuraLocked(Player player, double now, WorldRecordBuilder bytes)
    {
        var totems = player.Totems;
        var auraSource = player.PlayerLife > 0 ? ReceivedTotemAura(player, now) : null;
        uint source = auraSource?.Totem.Id ?? 0;
        if (source == totems.SentAuraTotem) return;
        if (totems.SentAuraInstance != 0)
            player.Area.Buffs.Clear(player.Id, totems.SentAuraInstance, player.Id, tag: (ushort)BuffTag.TotemAura);
        totems.SentAuraInstance = 0;
        // shortcut: the buff names the player as its source (the shape every server buff uses), not the totem and its
        // skill; send the totem once a live check shows the client takes a monster source for a player buff.
        if (auraSource is { Totem.Aura: { } aura })
        {
            // The aura's row is kept to end it (SentAuraInstance).
            totems.SentAuraInstance = aura.Row;
            player.Area.Buffs.Set(player.Id, new(aura.Row, player.Id, Tag: (ushort)BuffTag.TotemAura));
        }
        totems.SentAuraTotem = source;
        MarkPlayerStats(player, PlayerStatStep.TotemAura);
        bytes.World(player.Id, PlayerStatsOffFrames(player));
    }

    // A dedicated nova starts while a hostile the spell totems can target (SpellTotemTargetable) is within its base_totem_range.
    // Devouring Totem eats a corpse. An adopted projectile spell totem is ticked by SpellTotems.cs.
    // The nova's contact is scheduled on the projectile runtime, as the Arc totem's release is: a hit can kill, and a kill
    // takes the XP gate, which goes before the area's frame (ProjectileMutationScope). This tick holds only the Monsters
    // lock, so a kill committed here deadlocked against any scope waiting on it (live 2026-11-17).
    static void TotemUseLocked(Player player,
        TotemState.Totem totem, double now, WorldRecordBuilder bytes)
    {
        if (player.PlayerLife == 0) return;
        if (totem.DecoyRadius > 0) { DecoyTotemUseLocked(player, totem, now, bytes); return; }
        if (totem.Devour is { } devour) { TotemDevourLocked(player, totem, devour, now, bytes); return; }
        if (SearingBondSources.TryGetValue(totem, out var source))
        {
            SearingBondUseLocked(player, totem, source, now, bytes);
            return;
        }
        if (totem.Strike is not { } strike || now < strike.NextCast) return;
        double range = TotemTargetRange(player, totem.SkillId);
        var target = PickSpellTotemTarget(player, totem, range, now, preferSight: false);
        if (target.Monster is null) return;
        if (TotemCastSeconds(player, totem, now) is not double seconds) return;
        var session = ProjectilesFor(player);
        bool ownerCentred = SkillsFor(player).EffectId(totem.EffectRow) == "ShockwaveTotemAltX";
        // nova_spells_cast_at_target_location (Astral Projector): the nova goes off on the nearest hostile in range, as a
        // placed nova does (PlacedSkills.cs); the proxy already carries the client's target-location stat (TotemProxy).
        bool projected = !ownerCentred && SkillsFor(player).IsNova(totem.EffectRow)
            && CharacterPlayerStats(player).GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0;
        var targetAt = projected ? target.Pos : totem.At;
        var aim = ownerCentred ? player.Walk.Position(now) : targetAt;
        ushort sequence = ++totem.Sequence;
        strike.NextCast = now + seconds;
        bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, aim.X, aim.Y,
            strike.GrantedId, sequence, player.MonsterOrderFlags, targetObjectId: ownerCentred ? player.Id : null));
        var lifetime = CombatLifetime;
        session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(strike.NextCast)), () =>
        {
            double at = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            if (session.Active && ReferenceEquals(lifetime, CombatLifetime) && !player.Closed && totem.Alive(at))
            {
                using var distillerScope = TotemDistillers.TryGetValue(totem, out var distiller) ? new MasterDistillerScope(distiller) : null;
                var centre = ownerCentred ? player.Walk.Position(at) : targetAt;
                TotemNovaLocked(player, session, totem, centre, strike.Radius, sequence);
            }
        });
    }

    static bool TotemTargetable(SpawnedMonster m) =>
        m is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, OwnerId: null, Asleep: false } && MinionMayTarget(m);

    // Devouring Totem eats the nearest corpse and can roll one extra meal on the same cast.
    // Each meal gives the gem's own life and mana. The corpse is the totem's, not the
    // player's: as for a totem's summon (SpellTotems.cs, playerConsumesCorpse: false) it meets no "consumed a corpse"
    // condition of his. The corpse the client holds goes with 0x2bd, and the totem plays its action at it.
    static void TotemDevourLocked(Player player, TotemState.Totem totem, TotemState.Devour devour, double now,
        WorldRecordBuilder bytes)
    {
        if (now < devour.NextUse) return;
        var leech = LeechOf(player);
        bool life = devour.Life > 0 && (leech.ConvertsLifeToEnergyShield
            ? player.EnergyShield.Current < player.EnergyShield.Maximum
            : player.PlayerLife < LifeCap(player));
        bool mana = devour.Mana > 0 && player.PlayerMana < UnreservedMana(player);
        if (!life && !mana) return;
        var playerStats = CharacterPlayerStats(player);
        life &= leech.ConvertsLifeToEnergyShield || GolemStat(playerStats, Stat.CannotRecoverLife) == 0;
        mana &= GolemStat(playerStats, Stat.Of("cannot_recover_mana")) == 0;
        if (!life && !mana) return;
        double range = TotemTargetRange(player, totem.SkillId);
        int extra = GolemStat(playerStats, Stat.DevouringTotemPctChanceToConsumeAdditionalCorpse);
        int recovery = GolemStat(playerStats, Stat.DevouringTotemLeechPerSecondPlusPct);
        for (int meal = 0; meal < 2; meal++)
        {
            uint corpseId = 0; SpawnedMonster? corpse = null; (int X, int Y) at = totem.At; double nearest = double.MaxValue;
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (!IsCorpse(m)) continue;
                var cell = m.Walk.Position(now);
                double distance = Dist(cell, totem.At);
                if (distance > range || distance >= nearest) continue;
                nearest = distance; corpseId = id; corpse = m; at = cell;
            }
            if (corpse is null) break;
            ConsumeSummonCorpseLocked(player, corpse, playerConsumesCorpse: false);
            player.Area.Monsters.Remove(corpseId);
            ApplyOwnedLeechLocked(player, leech, life ? devour.Life : 0, mana ? devour.Mana : 0,
                ProjectileWorldTime(player), increasedPerSecond: recovery);
            if (meal == 0 && totem.GrantedId != 0)
                bytes.Presentation(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, at.X, at.Y,
                    totem.GrantedId, ++totem.Sequence, 0x0408));
            if (!corpse.CreatedAsCorpse) bytes.Remove(corpseId);
            Console.WriteLine($"[gateway] totem 0x{totem.Id:x} devours corpse 0x{corpseId:x} at ({at.X}, {at.Y}): "
                + $"leech {(life ? devour.Life : 0)} life, {(mana ? devour.Mana : 0)} mana");
            if (meal != 0) break;
            devour.NextUse = now + (TotemCastSeconds(player, totem, now) ?? 1);
            if (extra <= 0 || !RandomRolls.Chance(extra, 100, AreaRng(player))) break;
        }
    }

    // A nova's contact, on the projectile runtime (under the XP gate and the area's frame): every targetable hostile
    // within its radius of the release centre takes the spell's hit, worked out now from the owner's stats as a totem's
    // (TotemCasterStats: Ancestral Bond's "no damage yourself" is the owner's, not the totem's), in the Arc totem's steps
    // (ArcTotems.cs): block, crit, penetration, the 0x1af, ailments. The totem's kills give the player their experience
    // but are not his for his on-kill effects.
    static void ReleaseTotemNova(Player player, ProjectileSession session, TotemState.Totem totem, int radius,
        ushort sequence, int? ringArt = null) =>
        TotemNovaLocked(player, session, totem, totem.At, radius, sequence, ringArt: ringArt);

    static void TotemNovaLocked(Player player, ProjectileSession session, TotemState.Totem totem,
        (int X, int Y) centre, double radius, ushort sequence, bool hitSummon = false, int? ringArt = null,
        Func<(int X, int Y), bool>? covers = null, double damageMore = 1, bool spellImpale = false, int extraCriticalIncrease = 0,
        int extraShockChance = 0, CascadePulse? cascade = null, long baseChaos = 0,
        Func<uint, (int X, int Y), bool>? targetFilter = null, Action<uint>? onHit = null, SkillCriticalRoll? sharedCritical = null,
        SupportedGem? capturedGem = null,
        uint hexblastTarget = 0, double? ailmentDamageMore = null,
        IReadOnlyList<KeyValuePair<uint, SpawnedMonster>>? selected = null, IncinerateWave? incinerateWave = null, bool forceCritical = false,
        int extraCriticalMultiplier = 0, long extraDamageIncreased = 0, double decayMore = 1)
    {
        using var distillerScope = TotemDistillers.TryGetValue(totem, out var distiller) ? new MasterDistillerScope(distiller) : null;
        var skill = capturedGem ?? SupportedSkill(player, totem.SkillId);
        uint? sourceLife = SkillsFor(player).EffectId(skill.Effect) is CorpseBodyswapEffect or BodyswapSacrificeEffect or BodyswapTriggeredEffect ? totem.MaxLife : null;
        // Sacrificed-life chaos is base damage like the spell's own base, so it must go in before the totem
        // support's less-damage scaling (and so reach ailments and poison with the same scaling).
        var baseExtra = baseChaos > 0
            ? DamagePacket.Of(DamageType.Chaos, baseChaos, baseChaos)
            : (DamagePacket?)null;
        if (SupportedHitInputsFor(player, totem.SkillId, area: true, weapon: null, charges: null,
                capturedGem: capturedGem, projectile: false, addedChaos: 0, totem: true,
                projectileTotemLife: sourceLife, baseExtra: baseExtra) is not { } inputs) return;
        if (baseChaos > 0 && !SkillsFor(player).IsSpell(skill.Effect))
            inputs = inputs with { Raw = inputs.Raw.Add(DamageType.Chaos, new(baseChaos, baseChaos)) };
        var ownerStats = CharacterPlayerStats(player);
        var caster = TotemCasterStats(ownerStats);
        bool attack = SkillsFor(player).IsAttack(skill.Effect);
        var damageContext = new SkillDamageContext(attack ? SkillHitKind.Attack : SkillHitKind.Spell, caster);
        var hit = damageContext.Hit(SupportedHitFrom(inputs, suppress: false, additionalIncreased: extraDamageIncreased));
        if (damageMore != 1) hit = hit.Scale(damageMore);
        if (hit.IsZero) return;
        var accuracy = attack ? SupportedAccuracy(player, totem.SkillId) : default;
        var criticalRoll = sharedCritical ?? CaptureSkillCriticalRoll(player, totem.SkillId);
        var penetration = WithLowManaLightningPenetration(player, caster, skill.Stats,
            Penetration.Of(caster, Stats, attack, skill.Stats));
        var weapon = attack && !SkillsFor(player).RequiresShield(skill.Effect)
            ? HandWeapon(player, AttackHand.Main) : null;
        var weaponLocal = weapon?.LocalSources;
        var resistance = HitResistMods(caster, skill.Stats, weaponLocal);
        var blind = BlindHitInput.Capture(caster, skill.Stats, weaponLocal);
        // As the player's area hits: the weapon hand's debuffs need a weapon (not a shield attack or an unarmed hit).
        var ailmentSkillStats = weapon?.ItemClass is not null
            ? WithWeaponHandDebuffStats(skill.Stats, caster, weaponLocal, weaponClass: weapon.ItemClass) ?? skill.Stats
            : WithWeaponAilmentStats(skill.Stats, weaponLocal);
        var hitRolls = HitRollsFor(caster).ForSkill(skill.Stats.GetValueOrDefault, spell: !attack,
            elementalSkill: IsElementalSkill(player, skill.Effect), area: SkillsFor(player).IsArea(skill.Effect))
            .ForWeapon(weaponLocal);
        bool hexblast = hexblastTarget != 0;
        string? effect = SkillsFor(player).EffectId(skill.Effect);
        bool shockConduit = ConsumesConduitShock(effect);
        bool reap = IsReap(effect);
        BloodSpellCast? bloodDebuff = null;
        if (!attack && IsBloodSpell(effect))
        {
            uint perTotem = Stat.StygianSpireTotemDamagePlusPctFinalPerMaximumTotem;
            double bloodMore = damageMore * TotemDamageMorePerAllowance(player, skill.Effect, skill.Stats, ownerStats,
                ActorScale.Add(perTotem, caster.GetValueOrDefault(perTotem), skill.Stats.GetValueOrDefault(perTotem)));
            if (reap) bloodMore *= BloodChargeDamageMore(player, skill.Stats.GetValueOrDefault);
            bloodDebuff = CaptureBloodSpell(player, totem.SkillId, reap, caster, skill.Stats,
                bloodMore, ProjectileWorldTime(player), totem: true);
        }
        ushort feedbackSequence = ConduitFeedbackSequence(effect, sequence);
        int conduitHitPct = shockConduit ? skill.Stats.GetValueOrDefault(Stat.EnergyReleaseDamagePlusPctFinalPer5PctIncreasedDamageTakenFromShockOnTarget) : 0;
        bool splash = false;
        int flameSurgeBurningMore = effect == "FlameSurge" ? skill.Stats.GetValueOrDefault(Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies) : 0;
        int flameSurgeExistingIgnite = effect == "FlameSurge" ? skill.Stats.GetValueOrDefault(Stat.FlameSurgeIgniteDamageAsBurningGroundDamagePct) : 0;
        int flameSurgeNewIgnite = effect == "FlameSurgeAltX" ? skill.Stats.GetValueOrDefault(Stat.FlameSurgeBurningGroundOnIgniteDamagePct) : 0;
        var ignite = SupportedIgnite(player, totem.SkillId, spell: !attack, caster, additionalIncreased: extraDamageIncreased, capturedInputs: inputs);
        var poison = SupportedPoison(player, totem.SkillId, spell: !attack, caster, additionalIncreased: extraDamageIncreased, capturedInputs: inputs);
        var bleed = attack
            ? SupportedBleed(player, totem.SkillId, spell: false, caster, melee: inputs.Melee, additionalIncreased: extraDamageIncreased, capturedInputs: inputs)
            : default;
        var totemLeech = HitLeechSources(caster, attack, skill.Stats, weaponLocal, melee: inputs.Melee);
        void Contact(uint id, SpawnedMonster m)
        {
            double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
            var targetAt = m.Walk.Position(now);
            if (!TotemTargetable(m) || inputs.Melee && !MonsterFlight.IsMeleeReachable(m)
                || cascade is not null && m.WorldHidden || MonsterAsleep(player, id)
                || selected is null && Dist(targetAt, centre) > radius
                || hexblast && !SpellTotemTargetable(player, id, m)
                || covers?.Invoke(targetAt) == false || targetFilter?.Invoke(id, targetAt) == false) return;
            double conduitShock = shockConduit ? m.Ailments.Magnitude(ConduitShock, now) : 0;
            if (shockConduit && (conduitShock <= 0 || !ConduitTarget(player, id, m))) return;
            // The hit chance is worked out once and shared by the hit roll and the critical confirmation below:
            // an attack that rolled to hit confirms its critical against the same chance with
            // EvasionEntropy.ConfirmsCritical, as the projectile path does (Projectiles.cs). A spell always hits, and
            // CannotBeEvaded rolls no hit, so both keep hitChance 100, which ConfirmsCritical passes without a draw.
            int hitChance = 100;
            var effectiveAccuracy = AccuracyAgainst(player, id, now, accuracy);
            if (attack && !effectiveAccuracy.CannotBeEvaded)
            {
                hitChance = AttackHitChanceAt(player, id, m, now, effectiveAccuracy, caster, ownerAttack: false);
                if (!m.AttackEvasion.Hits(hitChance, now, player.AttackAccuracyRandom)) return;
            }
            int blockedPct = MonsterBlocks(m, AreaRng(player), spell: !attack, now, skill.Stats, caster,
                playerId: player.Id, weapon: weapon) ? MonsterBlockedDamagePct(m) : -1;
            if (blockedPct == 0) return;
            var addedPhysical = PoachersAddedPhysical(m, now);
            var hitInputs = ResolveRandomElementInputs(inputs, AreaRng(player));
            var immolateFire = ImmolateAddedFire(player, skill.Stats, m, now);
            if (!immolateFire.IsZero)
                hitInputs = hitInputs with { Raw = hitInputs.Raw.Add(DamageType.Fire,
                    immolateFire.Scale(hitInputs.AddedDamageEffectiveness)) };
            var contactHit = hit;
            if (!addedPhysical.IsZero || !ReferenceEquals(hitInputs, inputs))
            {
                contactHit = damageContext.Hit(SupportedHitFrom(hitInputs, suppress: false, addedPhysical: addedPhysical, additionalIncreased: extraDamageIncreased));
                if (damageMore != 1) contactHit = contactHit.Scale(damageMore);
            }
            var rolled = WithConditionalSupportDamageLocked(player, skill.Stats, attack, m,
                GameEvents.WithOutgoingDamage(player, caster, m, hitRolls.RollWithExtraRolls(contactHit, AreaRng(player), 0)), now,
                immolateResolved: true, controlledBlaze: ignite.ControlledBlaze);
            if (shockConduit) rolled = rolled.Scale(ConduitHitMore(conduitShock, conduitHitPct));
            if (flameSurgeBurningMore != 0 && BurningTarget(player, m, now))
                rolled = rolled.Scale(Math.Max(0, 1 + flameSurgeBurningMore / 100d));
            var hex = hexblast ? HexblastHex(m, now) : null;
            if (hex is not null)
                rolled = rolled.Scale(Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.HexblastHitDamagePlusPctFinalIfHexed) / 100d));
            uint lifeBefore = m.Life;
            int chance = CriticalChanceOn(player, id,
                SupportedCriticalChanceFor(player, totem.SkillId, release: false, extraIncrease: extraCriticalIncrease),
                SupportedCriticalChanceVsBlinded(player, totem.SkillId, false), SupportedCriticalChanceVsGround(player, totem.SkillId, false));
            bool twiceCritical = false;
            bool crit = CanCritTarget(m, caster, now)
                && RollCriticalStrike(player, forceCritical ? 10_000 : chance, out twiceCritical, skill.Stats,
                    attack, skillRoll: criticalRoll, playerStats: caster, forced: forceCritical)
                && (!attack || EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom));
            rolled = hitRolls.Against(m, now).ForCriticalStrike(crit, caster, skill.Stats).ApplyDamageMultiplier(rolled, AreaRng(player));
            rolled = HitRollModifiers.ApplyStrikeDamage(rolled, crit, caster);
            var (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, crit, attack, now, resistance,
                PenetrationAgainst(player, id, now, penetration),
                hitRolls.InvertsResistance(AreaRng(player)), AreaRng(player),
                cannotSuppress: TargetStateModifiers.CannotSuppressSpell(m, now, player.Id, caster, skill.Stats));
            int sourceMultiplier = crit ? ActorScale.Saturate((long)SupportedCriticalMultiplier(player, totem.SkillId) + extraCriticalMultiplier) : 100;
            int criticalMultiplier = crit ? CriticalMultiplierOn(m, sourceMultiplier, now, caster, skill.Stats, player, weaponLocal) : 100;
            if (crit) damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(criticalMultiplier, twiceCritical));
            int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: !attack, now, damage, takenRules);
            bool shockwave = SkillsFor(player).EffectId(skill.Effect) is "ShockwaveTotem" or "ShockwaveTotemAltX";
            bool cannotKill = skill.Stats.GetValueOrDefault(Stat.HitsCannotKillEnemies) != 0;
            bool onlyKillsFrozen = caster.GetValueOrDefault(Stat.HitsCanOnlyKillFrozenEnemies) > 0;
            var cull = shockwave
                ? Cull.Of(null, skill.Stats, crit, spell: true) with { RecoverLifePct = 0, CannotKill = cannotKill, OnlyKillsFrozen = onlyKillsFrozen }
                : new Cull(0, 0, CannotKill: cannotKill) { OnlyKillsFrozen = onlyKillsFrozen };
            if (blockedPct > 0)
            {
                ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now, allyAt: totem.At,
                    cannotKill: cull.PreventsKill(m, now), byMinion: true, byTotem: true, skillStats: skill.Stats);
                return;
            }
            int directDamage = damage;
            bool canLeech = skill.Stats.GetValueOrDefault(Stat.DamageCannotBeReflectedOrLeechIfUsedByOtherObject) == 0;
            DamagePacket? takenForLeech = canLeech && directDamage > 0
                ? MonsterTakenComponents(m, mitigated, spell: !attack, now, takenRules) : null;
            double totemPhysicalLeech = canLeech && directDamage > 0
                ? TotemPhysicalAttackLeechRate(m, mitigated, attack, now, takenRules, ownerStats) : 0;
            if (spellImpale)
            {
                var settings = WithRingImpaleDuration(ImpaleStats.From(caster, Stats, attack: false, skill.Stats, critical: crit), caster);
                damage = WithImpaleHitLocked(player, m, damage, rolled, crit,
                    BifurcatedCriticalMultiplier(sourceMultiplier + ImpaleCriticalBonus(m, caster, skill.Stats, now, player), twiceCritical), settings).Damage;
            }
            double flameSurgeGroundDps = flameSurgeExistingIgnite > 0 ? m.Ignites.PerSecond(now) * flameSurgeExistingIgnite / 100d : 0;
            // Before the hit is applied: its stun can give it Culling Strike.
            StunHit stun = OwnerStun(player, skill.Effect, m, StunDamage(player, m, shockwave ? directDamage : damage), mitigated,
                melee: attack && SkillsFor(player).HasType(skill.Effect, "Melee"), spell: shockwave || !attack, crit, caster,
                skill.Stats,
                localStunReduction: weaponLocal?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0)
                // Not the player's stun: none of their on-stun gains, bleed aggravation or chill.
                .NotThePlayers();
            cull = StunCullsLocked(ref stun, cull, m, caster, skill.Stats, now, AreaRng(player));
            if (ApplyTypedMonsterHitLocked(player, m, damage, chaosDamage, allyAt: totem.At, cull: cull,
                critical: crit, breakdown: mitigated, impaleBonus: damage - directDamage) is not { } accepted) return;
            if (ElementalOverloadCritLocked(player, totem.SkillId, SkillsFor(player).EffectId(skill.Effect), ownerStats, crit)
                is { } overload)
                session.Packet(overload);
            if (flameSurgeGroundDps > 0)
                session.PlaceFlameSurgeGround(m, skill.Effect, combusting: false, now,
                    flameSurgeGroundDps, skill.Stats, caster, totem);
            if (bloodDebuff is not null) ApplyBloodSpellLocked(player.Area, id, m, bloodDebuff, now);
            onHit?.Invoke(id);
            if (!attack) ArcaneSurgeOnSpellHitLocked(player, ownerStats, m);
            if (canLeech)
            {
                LeechFromTotemHitLocked(player, m, directDamage, now, ownerStats, crit, totemPhysicalLeech,
                    SkillsFor(player).EffectId(skill.Effect));
                if (takenForLeech is { } leechTaken)
                    GrantTotemSelfLeechLocked(player, totem, m, leechTaken, directDamage, lifeBefore, crit, totemLeech, now);
            }
            if (accepted.StageStarts) { CommitProjectileBossStage(session, id, m, session.Runtime.Now); accepted = accepted with { StageStarts = false }; }
            if (hitSummon)
                HitSummonsOnHitLocked(player, m, skill.Stats, totem.SkillId, now, AreaRng(player), playerConsumesCorpse: false);
            double ailmentMore = ailmentDamageMore ?? (hex is null ? damageMore
                : damageMore * Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.HexblastAilmentDamagePlusPctFinalIfHexed) / 100d));
            // A slam totem's melee hit (Vaal Ancestral Warchief, Earthbreaker) inflicts
            // Hallowing Flame like the player's. A non-melee attack totem keeps the weapon's own flame.
            if (!m.Invulnerable && attack && SkillsFor(player).HasType(skill.Effect, "Melee"))
                HallowOnMeleeHit(player, m, ailmentSkillStats, now, caster, actor: totem.Id);
            else if (!m.Invulnerable && attack && !inputs.Secondary)
                HallowOnWeaponHitLocked(player, m, ailmentSkillStats, now, caster, totem.Id);
            if (damage > 0)   // a killing hit inflicts its ailments too
            {
                AilmentsOnHitLocked(player, id, m, mitigated, !attack, crit, criticalMultiplier, caster, ailmentSkillStats, now, AreaRng(player),
                    attackGains: default, projectileDamage: false, projectileFreezeChance: 0,
                    sourceEffect: skill.Effect, blind: blind, hitOrigin: cascade?.HitOrigin(targetAt, totem.At) ?? totem.At,
                    playerHit: false, attackerSize: totem.BodySize, attackerHasReversedStat: false,
                    poison: RepeatAilment(poison, ailmentMore),
                    weaponWitherChance: !inputs.Secondary && weapon?.ItemClass is not null
                        ? weaponLocal?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0 : 0,
                    weaponAllDamageChills: !inputs.Secondary
                        && MasteryMechanics.WeaponAllDamageCanChill(caster, skill.Stats, spell: !attack, weapon),
                    extraShockChance: extraShockChance, cascadeBurst: cascade?.Burst ?? CascadeBurst.None,
                    decay: new(DecayActor.Totem, totem.Id, More: decayMore), who: CombatActors.Totem);
                var hitIgnite = !ReferenceEquals(hitInputs, inputs)
                    ? SupportedIgnite(player, totem.SkillId, spell: !attack, caster, capturedInputs: hitInputs)
                    : ignite;
                if (incinerateWave is { AlwaysIgnites: true }) hitIgnite = hitIgnite with { Chance = 100 };
                if ((crit ? hitIgnite.CriticalMax : hitIgnite.Max) > 0
                    && IgniteOnHitLocked(player, id, m, RepeatAilment(hitIgnite,
                        ailmentMore * (incinerateWave?.IgniteMore ?? 1)),
                        crit, now, default, out double igniteDps, playerIgnite: false) is { } ignitePackets)
                {
                    foreach (var packet in ignitePackets) session.World(id, packet);
                    if (flameSurgeNewIgnite > 0)
                        session.PlaceFlameSurgeGround(m, skill.Effect, combusting: true, now,
                            igniteDps * flameSurgeNewIgnite / 100d, skill.Stats, caster, totem);
                }
                if (attack && rolled[GameServer.Core.World.DamageType.Physical].Max > 0 && !m.Ailments.Shattered)
                    foreach (var packet in BleedOnHitLocked(player, id, m, RepeatAilment(bleed, ailmentMore), crit, now) ?? [])
                        session.World(id, packet);
            }
            if (hex is not null && id == hexblastTarget)
            {
                splash = true;
                TryConsumeHexblastHex(player, id, m, hex, caster, skill.Stats, now);
            }
            if (shockConduit) m.Ailments.RemoveActive(ConduitShock, now);
            byte hitCode = HitCode(mitigated, damage, m.MaxLife, crit || accepted.Life == 0);
            ushort hitFlags = (ushort)(0x4200 | HitTypeFlag(hitCode) | (crit ? 0x0020 : 0));
            byte hitKind = 3, hitAngle = HitAngle(targetAt.X - totem.At.X, targetAt.Y - totem.At.Y);
            ConsumeNativeKnockbackLocked(m, ref hitFlags, ref hitKind, ref hitAngle, out ushort u3c, out ushort u3e);
            session.World(totem.Id, InstanceProtocol.ActionHit(totem.Id, feedbackSequence, id, flags: hitFlags,
                kind: hitKind, code: hitCode, angle: hitAngle, u3c: u3c, u3e: u3e));
            TotemKillLocked(m, accepted.Life);
            CommitAcceptedHitLocked(player, id, m, accepted, damage, now, "totem", playerKill: false,
                stun: stun, skill: skill.Stats, killerId: totem.Id);
            if (accepted.Life == 0)
            {
                TotemDevourOnKillLocked(m, skill.Stats);
                if (ConsumeDevouredCorpseLocked(player, id, m, now, playerConsumes: false))
                    session.Enqueue(() => SendWorldRemoval(player, id,
                        $"0x02bd corpse 0x{id:x} ({m.Label}) devoured by the supported skill"));
                else if (m.Hostile)
                    ReleasePlacedAnnihilationLocked(player, id, m, skill.Effect, skill.Stats, caster, now);
            }
        }

        long release = session.Runtime.Now;
        double releasedAt = release / (double)ProjectileRuntime.QuantaPerSecond;
        var lifetime = CombatLifetime;
        if (hexblast)
        {
            if (!player.Area.Monsters.TryGetValue(hexblastTarget, out var primary)) return;
            Contact(hexblastTarget, primary);
            if (!splash) return;
        }
        foreach (var (id, target) in selected ?? player.Area.MonstersNear(centre, radius).ToArray())
        {
            if (id == hexblastTarget) continue;
            if (ringArt is not int variation) { Contact(id, target); continue; }
            double distance = Dist(target.Walk.Position(releasedAt), centre);
            if (!TotemTargetable(target) || distance > radius) continue;
            session.Runtime.Schedule(release + ProjectileRuntime.Time(IceNovaRing.Reach(distance, (int)Math.Round(radius), variation)), () =>
            {
                if (session.Active && ReferenceEquals(lifetime, CombatLifetime) && player.PlayerLife != 0
                    && player.Area.Monsters.GetValueOrDefault(id) == target)
                    Contact(id, target);
            });
        }
    }

    // The totems as the client should see them, from the totems' timer and after a placement: the living ones with a
    // skill of their own use it, the expired ones die, their Life (0x1b1), the dead ones' removal (0x2bd), and the aura
    // buff on the player (0x1c1 from the totem, 0x1c2) with his stats. An adopted projectile spell totem uses nothing
    // here: it has no Strike and SendTotems ticks its cast first (SpellTotems.cs).

    /// <summary>A dedicated totem skill novas or devours; a totemified spell flies through
    /// <see cref="TickSpellTotemsLocked"/> instead, which keys on <c>Effect >= 0</c>, so neither double-casts the other's
    /// totems.</summary>
    static void TickTotemUsesLocked(Player player, WorldRecordBuilder bytes)
    {
        double now = AreaTime(player);
        foreach (var t in player.Totems.All.Where(t => t.Effect < 0 && t.Alive(now)).ToArray())
            TotemUseLocked(player, t, now, bytes);
    }

    /// <summary>The same tick, taking the lock and dropping the records: what each totem's own use does to the world.</summary>
    public static void TickTotemUses(Player player)
    {
        TickTotemUsesLocked(player, new WorldRecordBuilder(player, null));
    }

    // While the player has totems, every frame: their casts and uses, expiry, removal, life and aura.
    static readonly RuleTable<PlayerUpdatesState, object> TotemTimers = new();

    static void StartTotemTimer(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates) return;
        if (TotemTimers.TryGetValue(updates, out _)) return;
        TotemTimers.AddOrUpdate(updates, new());
        EveryFrameAsPlayer(player, () =>
        {
            if (player.Totems.All.Count > 0 && PlayerUpdatesCurrent(player, updates)) return true;
            TotemTimers.Remove(updates);
            return false;
        }, SendTotems);
    }

    static Task SendTotems(Player player) =>
        SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea) return null;
            var bytes = new WorldRecordBuilder(player, admission);
            TickSpellTotemsLocked(player, bytes);
            TickTotemUsesLocked(player, bytes);
            return TotemRecords(player, bytes);
        });
}
