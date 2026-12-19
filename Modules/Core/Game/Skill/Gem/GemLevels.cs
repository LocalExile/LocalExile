
public static partial class Game
{
    // A support resolution is synchronous in the area's frame. Its level/quality lookups share raw sources;
    // the scope ends before any later hit, charge expiry, equipment change or aura reconciliation.
    sealed class GemSourceScope(Player player) : IDisposable
    {
        readonly GemSourceScope? outer = GemSources.Value;
        public readonly Player Player = player;
        public Dictionary<uint, int>? Sources;
        public SkillBuildScope? Build;
        public void Enter() => GemSources.Value = this;
        public void Dispose() => GemSources.Value = outer;
    }
    static readonly AsyncLocal<GemSourceScope?> GemSources = new();
    static readonly string[] EffectiveGemLevelInputs = ["total_level", "max_level"];
    static readonly string[] ActiveGemQualityBonusInputs = ["all_quality", "minion_quality"];
    // Read raw sources rather than CharacterPlayerStats: reservation/pool calculations can already be resolving
    // this skill. A native developer replacement wins over the aggregate source, without feeding a derived level back.
    public static int EffectiveGemLevel(Player player, GameServer.Core.Protocol.Instance.Item gem, int supportedBonus)
    {
        int intrinsic = ItemsFor(player).GemLevel(gem);
        var type = ItemsFor(player).ByHash(gem.TypeHash);
        if (type is null || ItemsFor(player).Gem(type) is not { Variants.Count: > 0 } info)
            return SkillGemLevel.Resolve(intrinsic, supportedBonus, []);
        var skills = SkillsFor(player);
        int variant = info.Variant(gem.GemVariant).Index;
        Dictionary<uint, int>? raw = null;
        int Get(uint stat) => (raw ??= RawGemStats(player)).GetValueOrDefault(stat);

        long bonus = (long)intrinsic + supportedBonus;
        if (info.IsSupport)
        {
            if (!skills.IsExceptional(type.Row, variant)) bonus += Get(SkillGemLevel.NonExceptionalSupports);
            if (skills.GemHasTag(type.Row, variant, "critical")) bonus += Get(Stat.CriticalSupportGemLevelPlus);
        }
        else
        {
            bonus += Get(SkillGemLevel.AllSkillGems);
            foreach (uint stat in SkillGemLevel.FamilyStats)
                if (skills.FamilyStatRaises(stat, type.Row, variant)) bonus += Get(stat);
            foreach (var (stat, tag) in SkillGemLevel.TaggedActiveLevelStats)
                if (skills.GemHasTag(type.Row, variant, tag)) bonus += Get(stat);
            foreach (var (stat, tag, requiredTag) in SkillGemLevel.DualTaggedActiveLevelStats)
                if (skills.GemHasTag(type.Row, variant, tag) && skills.GemHasTag(type.Row, variant, requiredTag))
                    bonus += Get(stat);
            if (Get(Stat.RandomSkillGemLevelPlusIndex) is int index and > 0
                && skills.IndexableGemMatches(index, type.Row))
                bonus += Get(Stat.RandomSkillGemLevelPlusLevel);
            if (AttributeStat(info.Colour) is { } attribute) bonus += Get(attribute);
        }
        if (SkillGemLevel.HasElementalTag(skills, type.Row, variant))
            bonus += Get(info.IsSupport ? SkillGemLevel.ElementalSupportGems : SkillGemLevel.ElementalSkillGems);
        int code = (int)Math.Clamp(bonus, 1, SkillGemLevel.MaxEffectiveLevel);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("effective_gem_level", code, EffectiveGemLevelInputs,
                [bonus, SkillGemLevel.MaxEffectiveLevel], LeagueFor(player)), 1, SkillGemLevel.MaxEffectiveLevel);
    }

    // The attribute gem-level stat for a SkillGems GemColour (Active gems only: support gems have their own).
    static uint? AttributeStat(int colour) => SkillGemLevel.AttributeStat(colour);

    // Global skill gem quality applies to active gems with the relevant native gem tag.
    public static int GemQualityBonus(Player player, GameServer.Core.Protocol.Instance.Item gem)
    {
        var items = ItemsFor(player);
        if (items.ByHash(gem.TypeHash) is not { } type || items.Gem(type) is not { IsSupport: false, Variants.Count: > 0 } info) return 0;
        int quality = RawGemStat(player, SkillGemLevel.AllSkillGemQuality);
        int variant = info.Variant(gem.GemVariant).Index;
        int minionQuality = !SkillsFor(player).FamilyStatRaises(Stat.LocalSocketedMinionGemLevelPlus, type.Row, variant)
            ? 0 : RawGemStat(player, Stat.MinionSkillGemQualityPlus);
        int code = ActorScale.Saturate((long)quality + minionQuality);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.Of("active_gem_quality_bonus", code, ActiveGemQualityBonusInputs,
                [quality, minionQuality], LeagueFor(player)), int.MinValue, int.MaxValue);
    }

    public static int RawGemStat(Player player, uint stat) => RawGemStats(player).GetValueOrDefault(stat);

    static Dictionary<uint, int> RawGemStats(Player player)
    {
        var scope = GemSources.Value;
        if (scope is null || !ReferenceEquals(scope.Player, player))
        {
            if (BuildScopeOf(player) is { } activeBuild)
            {
                long activeRuns = GameEventOwners.OutsideRuns;
                if (activeBuild.GemSources is { } cached && activeBuild.GemSourcesAt == activeRuns)
                    return cached;
                var fresh = CharacterStatSources(player).Stats;
                activeBuild.GemSources = fresh;
                activeBuild.GemSourcesAt = GameEventOwners.OutsideRuns;
                return fresh;
            }
            return CharacterStatSources(player).Stats;
        }
        if (scope.Sources is { } own) return own;
        if (scope.Build is not { } build) return scope.Sources = CharacterStatSources(player).Stats;
        // One skill-list build reads the character's sources once for all its skills, until a league's code or a mod
        // runs between skills: either can change them. Stamp OutsideRuns after CharacterStatSources so a mod
        // subscribed to PlayerStatSources itself does not force a full re-read on every gem of the same build.
        long runs = GameEventOwners.OutsideRuns;
        if (build.GemSources is not { } shared || build.GemSourcesAt != runs)
        {
            shared = CharacterStatSources(player).Stats;
            build.GemSources = shared;
            build.GemSourcesAt = GameEventOwners.OutsideRuns;
        }
        return scope.Sources = shared;
    }
}
