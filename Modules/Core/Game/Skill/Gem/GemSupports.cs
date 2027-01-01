using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core;


/// <summary>Compatibility uses skill types, not the display tags printed on a gem.</summary>
public sealed class GemSupports
{
    const int CooldownSkillType = 89;

    readonly string folder;

    public GemSupports(string folder = "data")
    {
        this.folder = folder;
        _effects = Load(folder);
        _grantedLevels = LoadGrantedLevels();
        _levels = LoadLevels(out _levelsByEffect);
        _indexable = new("IndexableSupportGems");
        _nonActiveIndexable = new("IndexableNonActiveSupportGems");
    }

    public sealed record Effect(int Row, string Id, bool Support, int[] Allowed, int[] Excluded, int[] Added,
        int[] Types, int[] MinionTypes, int[] Weapons, int? Regular, bool CannotBeSupported, bool IgnoreMinions,
        bool SupportsGemsOnly)
    {
        public int[] AddedMinionTypes { get; init; } = [];
    }
    public sealed record Candidate(int Effect, int Level, int Quality, int Socket)
    {
        public string? ItemModifierId { get; init; }
    }
    public sealed record Applied(Candidate Gem, Effect Effect, uint PerLevel, int CostMultiplier,
        IReadOnlyList<(uint Key, int Value)> Stats);
    readonly Effect[] _effects;
    readonly (int Effect, int Level)[] _grantedLevels;

    (int Effect, int Level)[] LoadGrantedLevels() =>
        [.. Read("GrantedEffectsPerLevel").Select(row =>
            (row.Int("GrantedEffect"), row.Int("Level")))];
    readonly Dictionary<(int Effect, int Level), (uint Row, int Cost, int Speed)> _levels;
    readonly Dictionary<int, (int Level, uint Row, int Cost, int Speed)[]> _levelsByEffect;

    Dictionary<(int Effect, int Level), (uint Row, int Cost, int Speed)> LoadLevels(
        out Dictionary<int, (int Level, uint Row, int Cost, int Speed)[]> byEffect)
    {
        var result = new Dictionary<(int, int), (uint, int, int)>();
        var grouped = new Dictionary<int, List<(int Level, uint Row, int Cost, int Speed)>>();
        uint row = 0;
        foreach (var r in Read("GrantedEffectsPerLevel"))
        {
            int effect = r.Int("GrantedEffect");
            int level = r.Int("Level");
            int cost = r.Int("CostMultiplier");
            int speed = r.Int("AttackSpeedMultiplier");
            uint idx = row++;
            if (result.TryAdd((effect, level), (idx, cost, speed)))
            {
                if (!grouped.TryGetValue(effect, out var list)) grouped[effect] = list = [];
                list.Add((level, idx, cost, speed));
            }
        }
        byEffect = new Dictionary<int, (int, uint, int, int)[]>(grouped.Count);
        foreach (var (effect, list) in grouped) byEffect[effect] = [.. list];
        return result;
    }

    public IReadOnlyList<Effect> Effects => _effects;
    public Effect? Of(int effect) => effect >= 0 && effect < _effects.Length ? _effects[effect] : null;

    sealed record CachedItemCandidates(long ModRevision, long ExtraRevision, LeagueRuntime? League, Candidate[] Candidates);
    readonly RuleTable<ModCatalog, System.Runtime.CompilerServices.ConditionalWeakTable<Item, CachedItemCandidates>> _itemCandidateCache = new();

    /// <summary>Item supports apply to every compatible gem in this item, independently of links.
    /// Use the mod's actual granted effects, not a guessed effect based on its translated tooltip.</summary>
    public IEnumerable<Candidate> ItemCandidates(Item host, ModCatalog mods)
    {
        var byItem = _itemCandidateCache.GetOrCreateValue(mods);
        long modRev = mods.Revision;
        long extraRev = GameEvents.ItemExtraMods.Revision;
        LeagueRuntime? league = GameEvents.ItemExtraMods.Any
            ? ((Program.ViewOf.Value ?? Program.ActingPlayer.Value) is { } p ? Program.LeagueFor(p) : GameArea.Current?.League)
            : null;
        if (byItem.TryGetValue(host, out var cached) && cached.ModRevision == modRev
            && cached.ExtraRevision == extraRev && ReferenceEquals(cached.League, league))
            return cached.Candidates;
        var built = BuildItemCandidates(host, mods);
        byItem.AddOrUpdate(host, new CachedItemCandidates(modRev, extraRev, league, built));
        return built;
    }

    Candidate[] BuildItemCandidates(Item host, ModCatalog mods)
    {
        List<Candidate>? list = null;
        int source = host.Sockets.Count;
        foreach (var itemMod in ItemModStats.AllMods(host))
        {
            if (mods.ByHash(itemMod.Hash) is not { } mod) continue;
            if (mod.GrantedEffectLevels.Count > 0)
            {
                int grantCount = 0;
                int singleEffect = -1, singleLevel = 0;
                for (int i = 0; i < mod.GrantedEffectLevels.Count; i++)
                {
                    int row = mod.GrantedEffectLevels[i];
                    if (row >= 0 && row < _grantedLevels.Length && Of(_grantedLevels[row].Effect) is { Support: true })
                    {
                        grantCount++;
                        singleEffect = _grantedLevels[row].Effect;
                        singleLevel = _grantedLevels[row].Level;
                    }
                }
                if (grantCount > 0)
                {
                    int grantSocket = source++;
                    int varLevelStatIdx = -1, varLevelCount = 0;
                    if (grantCount == 1)
                    {
                        for (int s = 0; s < mod.Stats.Count && s < itemMod.Values.Count; s++)
                            if (IsVariableSupportLevel(Stats.Name(mod.Stats[s].Id)))
                            {
                                varLevelStatIdx = s;
                                varLevelCount++;
                            }
                    }
                    if (grantCount == 1)
                    {
                        int level = singleLevel;
                        if (varLevelCount == 1)
                        {
                            var stat = mod.Stats[varLevelStatIdx];
                            int value = itemMod.Values[varLevelStatIdx];
                            if (!(stat.Min == 1 && stat.Max == 1 && value == 1 && singleLevel > 1)) level = value;
                        }
                        if (level > 0) (list ??= []).Add(new(singleEffect, level, 0, grantSocket) { ItemModifierId = mod.Id });
                    }
                    else
                    {
                        for (int i = 0; i < mod.GrantedEffectLevels.Count; i++)
                        {
                            int row = mod.GrantedEffectLevels[i];
                            if (row < 0 || row >= _grantedLevels.Length) continue;
                            var grant = _grantedLevels[row];
                            if (Of(grant.Effect) is { Support: true } && grant.Level > 0)
                                (list ??= []).Add(new(grant.Effect, grant.Level, 0, grantSocket) { ItemModifierId = mod.Id });
                        }
                    }
                }
            }
            foreach (var (effects, level) in _indexable.Rolls(mod, itemMod.Values))
            {
                int socket = source++;
                foreach (int effect in effects)
                    if (Of(effect) is { Support: true })
                        (list ??= []).Add(new(effect, level, 0, socket) { ItemModifierId = mod.Id });
            }
        }
        return list is null ? [] : [.. list];
    }

    static bool IsVariableSupportLevel(string name)
    {
        if (!name.StartsWith("local_display_", StringComparison.Ordinal)
            || name.StartsWith("local_display_trigger_", StringComparison.Ordinal)
            || !name.Contains("level", StringComparison.Ordinal))
            return false;
        const string fixedMarker = "supported_by_level_";
        int marker = name.IndexOf(fixedMarker, StringComparison.Ordinal);
        return !(marker >= 0 && marker + fixedMarker.Length < name.Length
            && char.IsAsciiDigit(name[marker + fixedMarker.Length]));
    }

    /// <summary>The primary effect for an IndexableSupportGems index, or null for a missing index.</summary>
    public int? RandomSupportEffect(int index)
    {
        var effects = _indexable.Effects(index);
        return effects.Count > 0 ? effects[0] : null;
    }

    /// <summary>All support effects named by an IndexableSupportGems index.</summary>
    public IReadOnlyList<int> RandomSupportEffects(int index) => _indexable.Effects(index);

    /// <summary>The primary effect for an IndexableNonActiveSupportGems index, or null for a missing index.</summary>
    public int? NonActiveSupportEffect(int index)
    {
        var effects = _nonActiveIndexable.Effects(index);
        return effects.Count > 0 ? effects[0] : null;
    }

    /// <summary>All support effects named by an IndexableNonActiveSupportGems index.</summary>
    public IReadOnlyList<int> NonActiveSupportEffects(int index) => _nonActiveIndexable.Effects(index);

    readonly IndexedSupportGems _indexable, _nonActiveIndexable;

    // ActiveSkillType expressions are postfix; remaining terms are implicitly ORed (legacy table format).
    public static bool Matches(IReadOnlyList<int> expression, IReadOnlySet<int> types, bool empty)
    {
        int count = expression.Count;
        if (count == 0) return empty;
        Span<bool> stack = count <= 64 ? stackalloc bool[64] : new bool[count];
        int top = 0;
        for (int i = 0; i < count; i++)
        {
            int token = expression[i];
            if (token == 74) { if (top < 1) return false; stack[top - 1] = !stack[top - 1]; }
            else if (token is 72 or 73)
            {
                if (top < 2) return false;
                bool right = stack[--top];
                bool left = stack[top - 1];
                stack[top - 1] = token == 72 ? left || right : left && right;
            }
            else stack[top++] = types.Contains(token);
        }
        for (int i = 0; i < top; i++) if (stack[i]) return true;
        return false;
    }

    public IReadOnlyList<Applied> Resolve(int active, IEnumerable<Candidate> candidates, SkillCatalog skills,
        int? weaponClass = null, int activeLevel = 1, bool sourceIsGem = true) =>
        Resolve(active, candidates, skills, weaponClass, activeLevel, sourceIsGem, allOneHandMelee: false);

    internal IReadOnlyList<Applied> Resolve(int active, IEnumerable<Candidate> candidates, SkillCatalog skills,
        int? weaponClass, int activeLevel, bool sourceIsGem, bool allOneHandMelee,
        IReadOnlyList<int>? extraSkillTypes = null) =>
        Resolve(active, candidates, skills, weaponClass, activeLevel, sourceIsGem, allOneHandMelee,
            extraSkillTypes, extraMinionTypes: null);

    internal IReadOnlyList<Applied> Resolve(int active, IEnumerable<Candidate> candidates, SkillCatalog skills,
        int? weaponClass, int activeLevel, bool sourceIsGem, bool allOneHandMelee,
        IReadOnlyList<int>? extraSkillTypes, IReadOnlyList<int>? extraMinionTypes)
    {
        if (Of(active) is not { Support: false, CannotBeSupported: false } target) return [];
        var types = target.Types.ToHashSet();
        if (extraSkillTypes is { Count: > 0 }) types.UnionWith(extraSkillTypes);
        var minionTypes = target.MinionTypes.ToHashSet();
        if (extraMinionTypes is { Count: > 0 }) minionTypes.UnionWith(extraMinionTypes);
        // Determine whether a compatible hand exists in principle. Equipment gates use, not linking.
        var activeWeapons = skills.WeaponRestrictions(active);
        var all = candidates.Where(c => Of(c.Effect) is { Support: true } support
                && (sourceIsGem || !support.SupportsGemsOnly))
            .Where(c => Of(c.Effect)?.Id != "SupportCastWhenDamageTaken"
                || skills.PlayerLevelReq(active, activeLevel) <= skills.PlayerLevelReq(c.Effect, c.Level))
            .Select(c => (Gem: c, Effect: Of(c.Effect)!))
            .Where(c => activeWeapons is not { Count: > 0 } || c.Effect.Weapons.Length == 0
                || activeWeapons.Overlaps(c.Effect.Weapons))
            .GroupBy(c => Family(c.Effect))
            .Select(g => g.OrderByDescending(c => c.Effect.Regular is not null).ThenByDescending(c => c.Gem.Level)
                .ThenByDescending(c => c.Gem.Quality).ThenBy(c => c.Gem.Socket).First()).ToList();
        // Type-changing supports can enable other supports. Iterate to a fixed point, independent of socket order.
        bool changed;
        do
        {
            changed = false;
            foreach (var c in all)
                if (CompatibleTypes(c.Effect, types, minionTypes))
                {
                    foreach (int t in c.Effect.Added) changed |= types.Add(t);
                    foreach (int t in c.Effect.AddedMinionTypes) changed |= minionTypes.Add(t);
                }
        } while (changed);
        var result = new List<Applied>();
        foreach (var c in all.OrderBy(c => c.Gem.Socket))
            if (CompatibleTypes(c.Effect, types, minionTypes)
                && Level(c.Gem.Effect, c.Gem.Level) is { } level)
                result.Add(new(c.Gem, c.Effect, level.Row, level.Cost,
                    skills.EffectStats(c.Gem.Effect, c.Gem.Level, c.Gem.Quality)));
        return result;
    }

    int Family(Effect e)
    {
        if (e.Regular is null) return e.Row;
        HashSet<int>? seen = null;
        while (e.Regular is int row && Of(row) is { } regular && (seen ??= []).Add(row)) e = regular;
        return e.Row;
    }

    /// <summary>The game's support eligibility: the skill types (or its minions') must satisfy the support's allowed
    /// expression, must not match its excluded one, and the weapon restriction must fit.</summary>
    public static bool Compatible(Effect support, IReadOnlySet<int> types, int[] minionTypes, int? weapon) =>
        CompatibleTypes(support, types, minionTypes.ToHashSet()) && WeaponIdentity.Allows(support.Weapons, weapon);

    static bool CompatibleTypes(Effect support, IReadOnlySet<int> types, IReadOnlySet<int> minionTypes) =>
        (Matches(support.Allowed, types, true) || !support.IgnoreMinions && minionTypes.Count > 0
            && Matches(support.Allowed, minionTypes, false))
        && (support.Id != "SupportCrabTotem" || !types.Contains(CooldownSkillType))
        && !Matches(support.Excluded, types, false);

    (uint Row, int Cost, int Speed)? Level(int effect, int level)
    {
        if (_levels.TryGetValue((effect, level), out var exact)) return exact;
        if (!_levelsByEffect.TryGetValue(effect, out var rows) || rows.Length == 0) return null;
        int bestIdx = 0;
        int bestDiff = Math.Abs(rows[0].Level - level);
        for (int i = 1; i < rows.Length; i++)
        {
            int diff = Math.Abs(rows[i].Level - level);
            if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
        }
        var best = rows[bestIdx];
        return (best.Row, best.Cost, best.Speed);
    }

    public double AttackSpeedMultiplier(int effect, int level) =>
        Level(effect, level) is { } v ? Math.Max(.01, 1 + v.Speed / 100.0) : 1;

    public static int LinkGroup(Item host, int socket)
    {
        int start = 0, group = 0;
        foreach (int count in host.Links ?? [])
        {
            if (socket >= start && socket < start + count) return group;
            start += count;
            group++;
        }
        return group + socket - start; // sockets without explicit groups are separate, never all linked
    }

    static Effect[] Load(string folder)
    {
        var active = Read("ActiveSkills");
        return Read("GrantedEffects").Select((r, row) =>
        {
            ClientRow? skill = r.IntOrNull("ActiveSkill") is int key && key >= 0 && key < active.Count ? active[key] : null;
            return new Effect(row, r.Text("Id")!, r.Bool("IsSupport"),
                Ints(r, "AllowedActiveSkillTypes"), Ints(r, "ExcludedActiveSkillTypes"), Ints(r, "AddedActiveSkillTypes"),
                Ints(skill, "ActiveSkillTypes"), Ints(skill, "MinionActiveSkillTypes"), Ints(r, "SupportWeaponRestrictions"),
                r.IntOrNull("RegularVariant"),
                r.Bool("CannotBeSupported"), r.Bool("IgnoreMinionTypes"), r.Bool("SupportsGemsOnly")) { AddedMinionTypes = Ints(r, "AddedMinionActiveSkillTypes") };
        }).ToArray();
    }

    static int[] Ints(ClientRow? r, string name) => r?.Ints(name) ?? [];

    static IReadOnlyList<ClientRow> Read(string table) => ClientTables.TableOrNull(table) ?? (IReadOnlyList<ClientRow>)[];
}
