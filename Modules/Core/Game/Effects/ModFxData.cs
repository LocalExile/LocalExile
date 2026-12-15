using System.Text.Json;
using GameServer.Storage;

/// <summary>
/// Data-driven mod rules loader: lets any mod (including pure data-only mods with zero C#) ship
/// <c>fx_rules.json</c> (or <c>fx_rules/*.json</c>) defining custom <c>fx_rules</c>, <c>disable_rules</c>,
/// <c>reads_as</c>, <c>effect_skills</c>, <c>effect_buffs</c>, <c>fx_quantities</c>, <c>fx_skill_stats</c>,
/// and <c>modifiers</c> (<c>fx_modifiers</c>) entries.
/// </summary>
public static class ModFxData
{
    public const string DefaultFileName = "fx_rules.json";
    public const string DefaultFolderName = "fx_rules";

    static readonly object Gate = new();
    static readonly Dictionary<(string ModId, int Rank), IDisposable> LoadedHandles = [];
    static readonly Dictionary<(string ModId, int Rank), long> Epochs = [];
    static bool _installed;
    static long _installEpoch;

    internal static IDisposable Install(string owner)
    {
        long installEpoch;
        lock (Gate)
        {
            _installed = true;
            installEpoch = ++_installEpoch;
        }
        IDisposable? probe = null, onLoaded = null, onUnloaded = null;
        try
        {
            probe = ModHost.RegisterDataModProbe(HasFxDataFiles);
            onLoaded = GameEvents.ModLoaded.Add(owner, OnModLoaded);
            onUnloaded = GameEvents.ModUnloaded.Add(owner, OnModUnloaded);
            foreach (var mod in ModHost.LoadedModContent())
                OnModLoaded(mod.Id, mod.Directory, mod.Rank);
            return new InstallHandle(installEpoch, probe, onLoaded, onUnloaded);
        }
        catch
        {
            onUnloaded?.Dispose();
            onLoaded?.Dispose();
            probe?.Dispose();
            throw;
        }
    }

    static bool HasFxDataFiles(string dir) =>
        File.Exists(Path.Combine(dir, DefaultFileName))
        || (Directory.Exists(Path.Combine(dir, DefaultFolderName))
            && Directory.EnumerateFiles(Path.Combine(dir, DefaultFolderName), "*.json").Any());

    static void OnModLoaded(string modId, string modFolder, int rank)
    {
        if (string.IsNullOrWhiteSpace(modFolder) || !Directory.Exists(modFolder)) return;
        long myEpoch;
        long myInstall;
        lock (Gate)
        {
            if (!_installed) return;
            myInstall = _installEpoch;
            myEpoch = Epochs.GetValueOrDefault((modId, rank)) + 1;
            Epochs[(modId, rank)] = myEpoch;
        }
        var files = new List<string>();
        string rootFile = Path.Combine(modFolder, DefaultFileName);
        if (File.Exists(rootFile)) files.Add(rootFile);
        string subDir = Path.Combine(modFolder, DefaultFolderName);
        if (Directory.Exists(subDir))
            files.AddRange(Directory.GetFiles(subDir, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        if (files.Count == 0) return;

        var handles = new List<IDisposable>(files.Count);
        try
        {
            foreach (string file in files)
            {
                try
                {
                    var loaded = LoadJson(modId, rank, File.ReadAllText(file), ownHandle: false);
                    if (!ReferenceEquals(loaded, NoopDisposable.Instance))
                        handles.Add(loaded);
                }
                catch (Exception ex) when (ex is IOException or JsonException or FormatException or InvalidOperationException or ArgumentException)
                {
                    Console.WriteLine($"[rules] mod '{modId}' failed to load {Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }
        catch
        {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }
        if (handles.Count == 0) return;

        IDisposable? previous;
        var composite = new CompositeDisposable(handles);
        bool keep;
        lock (Gate)
        {
            keep = _installed && _installEpoch == myInstall
                && Epochs.TryGetValue((modId, rank), out long currentEpoch) && currentEpoch == myEpoch;
            if (keep)
            {
                LoadedHandles.TryGetValue((modId, rank), out previous);
                LoadedHandles[(modId, rank)] = composite;
            }
            else previous = null;
        }
        if (!keep) { composite.Dispose(); return; }
        previous?.Dispose();
    }

    static void OnModUnloaded(string modId, int rank)
    {
        IDisposable? handle;
        lock (Gate)
        {
            Epochs[(modId, rank)] = Epochs.GetValueOrDefault((modId, rank)) + 1;
            if (!LoadedHandles.Remove((modId, rank), out handle)) return;
        }
        handle.Dispose();
    }

    /// <summary>Loads data-driven fx rules from a JSON file and binds their lifetime to <paramref name="owner"/>.</summary>
    public static IDisposable LoadFile(string owner, string path, bool ownHandle = true) =>
        LoadJson(owner, File.ReadAllText(path), ownHandle);

    /// <summary>Loads data-driven fx rules, disabled rule ids, <c>reads_as</c>, <c>effect_skills</c>,
    /// <c>effect_buffs</c>, <c>fx_quantities</c>, supporting fx tables, and <c>modifiers</c> rows from JSON text.
    /// Disposing the returned handle removes every registered entry.</summary>
    public static IDisposable LoadJson(string owner, string json, bool ownHandle = true) =>
        LoadJson(owner, null, json, ownHandle);

    static IDisposable LoadJson(string owner, int? rankOverride, string json, bool ownHandle)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("fx_rules.json root must be a JSON object");

        List<EffectRules.NewRule>? rules = null;
        List<string>? disableRules = null;
        List<GameDataStore.FxReadsAsRow>? readsAs = null;
        List<GameDataStore.EffectSkillRow>? effectSkills = null;
        List<GameDataStore.EffectBuffRow>? effectBuffs = null;
        Dictionary<string, string>? quantities = null;
        List<GameDataStore.FxAliasRow>? aliases = null;
        List<GameDataStore.FxItemLocalRow>? itemLocal = null;
        List<(string Family, string Stat)>? auraEffects = null;
        List<GameDataStore.FxPerAttributeRow>? perAttribute = null;
        List<GameDataStore.FxSkillStatRow>? skillStats = null;
        List<GameDataStore.FxModifierEntry>? modifiers = null;

        if (root.TryGetProperty("rules", out var rulesEl) && rulesEl.ValueKind == JsonValueKind.Array && rulesEl.GetArrayLength() > 0)
        {
            rules = [];
            foreach (var r in rulesEl.EnumerateArray())
            {
                try { rules.Add(ParseRule(owner, r)); }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid rule: {ex.Message}"); }
            }
        }

        if (GameData.Current.Revision != 0 && rules is { Count: > 0 })
            rules = EffectRules.FilterValidRules(owner, rules);

        if (root.TryGetProperty("disable_rules", out var drEl) && drEl.ValueKind == JsonValueKind.Array && drEl.GetArrayLength() > 0)
            foreach (var d in drEl.EnumerateArray())
                if (d.ValueKind == JsonValueKind.String && d.GetString() is { Length: > 0 } rid)
                    (disableRules ??= []).Add(rid);

        if (root.TryGetProperty("reads_as", out var raEl) && raEl.ValueKind == JsonValueKind.Array && raEl.GetArrayLength() > 0)
            foreach (var ra in raEl.EnumerateArray())
            {
                try
                {
                    string actor = RequiredString(ra, "actor");
                    if (actor is not ("monster" or "player"))
                        throw new FormatException($"invalid reads_as actor '{actor}'");
                    double scale = ra.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                    if (!double.IsFinite(scale))
                        throw new FormatException("reads_as scale must be finite");
                    (readsAs ??= []).Add(new(
                        actor,
                        RequiredString(ra, "stat"),
                        RequiredString(ra, "reads"),
                        scale));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid reads_as entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("effect_skills", out var esEl) && esEl.ValueKind == JsonValueKind.Array && esEl.GetArrayLength() > 0)
            foreach (var s in esEl.EnumerateArray())
            {
                try
                {
                    double scale = s.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                    double seconds = s.TryGetProperty("seconds", out var sec) ? sec.GetDouble() : 2.0;
                    int hits = s.TryGetProperty("hits", out var h) ? h.GetInt32() : 1;
                    double every = s.TryGetProperty("every", out var ev) ? ev.GetDouble() : 0.0;
                    int spread = s.TryGetProperty("spread", out var spr) ? spr.GetInt32() : 0;
                    if (!double.IsFinite(scale) || !double.IsFinite(seconds) || hits < 1 || !double.IsFinite(every) || every < 0 || spread < 0)
                        throw new FormatException("effect_skills bounds invalid");
                    (effectSkills ??= []).Add(new(
                        RequiredString(s, "effect"),
                        RequiredString(s, "how"),
                        s.TryGetProperty("art", out var art) && art.ValueKind == JsonValueKind.String ? art.GetString() : null,
                        scale,
                        seconds,
                        s.TryGetProperty("radius", out var rad) && rad.ValueKind == JsonValueKind.Number ? rad.GetInt32() : null,
                        hits,
                        every,
                        spread,
                        Checked: true));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid effect_skill entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("effect_buffs", out var ebEl) && ebEl.ValueKind == JsonValueKind.Array && ebEl.GetArrayLength() > 0)
            foreach (var b in ebEl.EnumerateArray())
            {
                try
                {
                    string? buff = b.TryGetProperty("buff", out var bf) && bf.ValueKind == JsonValueKind.String ? bf.GetString() : null;
                    string? routine = b.TryGetProperty("routine", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() : null;
                    double? seconds = b.TryGetProperty("seconds", out var sec) && sec.ValueKind == JsonValueKind.Number ? sec.GetDouble() : null;
                    if (buff is null && routine is null)
                        throw new FormatException("effect_buffs requires buff or routine");
                    if (seconds is double s && (!double.IsFinite(s) || s <= 0))
                        throw new FormatException("effect_buffs seconds must be > 0");
                    (effectBuffs ??= []).Add(new(
                        RequiredString(b, "effect"),
                        buff,
                        routine,
                        seconds,
                        b.TryGetProperty("stats", out var st) ? AsRawJson(st, "{}") : "{}",
                        Checked: true));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid effect_buff entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("fx_quantities", out var fqEl) && fqEl.ValueKind == JsonValueKind.Object)
            foreach (var prop in fqEl.EnumerateObject())
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(prop.Name))
                        throw new FormatException("fx_quantities key must be non-empty");
                    if (prop.Value.ValueKind != JsonValueKind.String)
                        throw new FormatException($"fx_quantities.{prop.Name} must be a string expression");
                    string expr = prop.Value.GetString()!;
                    if (!string.IsNullOrWhiteSpace(expr) && expr != "code")
                        Formula.ValidateSyntax(expr, prop.Name);
                    (quantities ??= new Dictionary<string, string>(StringComparer.Ordinal))[prop.Name] = expr;
                }
                catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid fx_quantities entry '{prop.Name}': {ex.Message}"); }
            }

        if (root.TryGetProperty("fx_aliases", out var faEl) && faEl.ValueKind == JsonValueKind.Array && faEl.GetArrayLength() > 0)
            foreach (var row in faEl.EnumerateArray())
            {
                try
                {
                    double scale = row.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                    if (!double.IsFinite(scale)) throw new FormatException("fx_aliases scale must be finite");
                    (aliases ??= []).Add(new(
                        RequiredString(row, "stat"),
                        RequiredString(row, "counts_as"),
                        scale));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid fx_aliases entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("fx_item_local", out var ilEl) && ilEl.ValueKind == JsonValueKind.Array && ilEl.GetArrayLength() > 0)
            foreach (var row in ilEl.EnumerateArray())
            {
                try
                {
                    string slot = row.TryGetProperty("slot", out var sl) && sl.ValueKind == JsonValueKind.String ? sl.GetString()! : "any";
                    if (slot is not ("any" or "left_ring" or "right_ring"))
                        throw new FormatException($"invalid fx_item_local slot '{slot}'");
                    double scale = row.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                    if (!double.IsFinite(scale)) throw new FormatException("fx_item_local scale must be finite");
                    (itemLocal ??= []).Add(new(
                        RequiredString(row, "stat"),
                        slot,
                        RequiredString(row, "counts_as"),
                        scale));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid fx_item_local entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("fx_aura_effects", out var aeEl) && aeEl.ValueKind == JsonValueKind.Array && aeEl.GetArrayLength() > 0)
            foreach (var row in aeEl.EnumerateArray())
            {
                try
                {
                    (auraEffects ??= []).Add((
                        RequiredString(row, "family"),
                        RequiredString(row, "stat")));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid fx_aura_effects entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("fx_per_attribute", out var paEl) && paEl.ValueKind == JsonValueKind.Array && paEl.GetArrayLength() > 0)
            foreach (var row in paEl.EnumerateArray())
            {
                try
                {
                    string attribute = RequiredString(row, "attribute");
                    if (attribute is not ("strength" or "dexterity" or "intelligence"))
                        throw new FormatException($"invalid fx_per_attribute attribute '{attribute}'");
                    int every = row.TryGetProperty("every", out var ev) ? ev.GetInt32() : 1;
                    if (every <= 0) throw new FormatException("fx_per_attribute every must be > 0");
                    double scale = row.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                    if (!double.IsFinite(scale)) throw new FormatException("fx_per_attribute scale must be finite");
                    (perAttribute ??= []).Add(new(
                        RequiredString(row, "stat"),
                        RequiredString(row, "counts_as"),
                        attribute,
                        every,
                        scale));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid fx_per_attribute entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("fx_skill_stats", out var ssEl) && ssEl.ValueKind == JsonValueKind.Array && ssEl.GetArrayLength() > 0)
            foreach (var row in ssEl.EnumerateArray())
            {
                try
                {
                    double scale = row.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                    if (!double.IsFinite(scale)) throw new FormatException("fx_skill_stats scale must be finite");
                    (skillStats ??= []).Add(new(
                        RequiredString(row, "stat"),
                        RequiredString(row, "skill"),
                        RequiredString(row, "gives"),
                        scale));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid fx_skill_stats entry: {ex.Message}"); }
            }

        if (root.TryGetProperty("modifiers", out var modEl) && modEl.ValueKind == JsonValueKind.Array && modEl.GetArrayLength() > 0)
            foreach (var m in modEl.EnumerateArray())
            {
                try
                {
                    (modifiers ??= []).Add(ParseModifier(m));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or ArgumentException)
                { Console.WriteLine($"[rules] mod '{owner}' skipped invalid modifiers entry: {ex.Message}"); }
            }

        int rulesCount = rules?.Count ?? 0;
        int disabledCount = disableRules?.Count ?? 0;
        int readsAsCount = readsAs?.Count ?? 0;
        int effectSkillsCount = effectSkills?.Count ?? 0;
        int effectBuffsCount = effectBuffs?.Count ?? 0;
        int quantitiesCount = quantities?.Count ?? 0;
        int aliasesCount = aliases?.Count ?? 0;
        int itemLocalCount = itemLocal?.Count ?? 0;
        int auraEffectsCount = auraEffects?.Count ?? 0;
        int perAttrCount = perAttribute?.Count ?? 0;
        int skillStatsCount = skillStats?.Count ?? 0;
        int modifiersCount = modifiers?.Count ?? 0;

        if (rulesCount == 0 && disabledCount == 0 && readsAsCount == 0 && effectSkillsCount == 0 && effectBuffsCount == 0
            && quantitiesCount == 0 && aliasesCount == 0 && itemLocalCount == 0 && auraEffectsCount == 0
            && perAttrCount == 0 && skillStatsCount == 0 && modifiersCount == 0)
            return NoopDisposable.Instance;

        IDisposable? overlay = null;
        IDisposable? quantitiesHandle = null;
        IDisposable? tablesOverlay = null;
        IDisposable? modifiersOverlay = null;
        if (rulesCount > 0 || disabledCount > 0 || readsAsCount > 0 || effectSkillsCount > 0 || effectBuffsCount > 0)
            overlay = EffectRules.ApplyOverlay(owner, rules ?? [], disableRules ?? [], register: null, rankOverride: rankOverride,
                readsAs: readsAs, effectSkills: effectSkills, effectBuffs: effectBuffs);
        try
        {
            if (quantitiesCount > 0)
                quantitiesHandle = Quantities.SetScoped(owner, quantities!, ownHandle: false);
            if (aliasesCount > 0 || perAttrCount > 0 || itemLocalCount > 0 || auraEffectsCount > 0 || skillStatsCount > 0)
                tablesOverlay = GameData.AddFxTableOverlay(
                    owner, aliases, perAttribute, itemLocal, auraEffects,
                    areaMonsterStats: null, areaPlayerStats: null, skillStats, ownHandle: false);
            if (modifiersCount > 0)
                modifiersOverlay = GameData.AddFxModifiers(owner, modifiers!, ownHandle: false);
        }
        catch
        {
            modifiersOverlay?.Dispose();
            tablesOverlay?.Dispose();
            quantitiesHandle?.Dispose();
            overlay?.Dispose();
            throw;
        }

        Console.WriteLine($"[rules] mod '{owner}' loaded data overlay: {rulesCount} rule(s), {disabledCount} disabled, " +
            $"{readsAsCount} reads_as, {effectSkillsCount} effect_skill(s), {effectBuffsCount} effect_buff(s), " +
            $"{quantitiesCount} fx_quantit{(quantitiesCount == 1 ? "y" : "ies")}, {aliasesCount} alias(es), " +
            $"{itemLocalCount} item_local, {auraEffectsCount} aura_effect(s), {perAttrCount} per_attribute, " +
            $"{skillStatsCount} skill_stat(s), {modifiersCount} modifier(s)");

        int handleCount = (overlay is not null ? 1 : 0) + (quantitiesHandle is not null ? 1 : 0)
            + (tablesOverlay is not null ? 1 : 0) + (modifiersOverlay is not null ? 1 : 0);
        IDisposable result;
        if (handleCount == 1)
        {
            result = overlay ?? quantitiesHandle ?? tablesOverlay ?? modifiersOverlay!;
        }
        else
        {
            var activeHandles = new List<IDisposable>(handleCount);
            if (overlay is not null) activeHandles.Add(overlay);
            if (quantitiesHandle is not null) activeHandles.Add(quantitiesHandle);
            if (tablesOverlay is not null) activeHandles.Add(tablesOverlay);
            if (modifiersOverlay is not null) activeHandles.Add(modifiersOverlay);
            result = new CompositeDisposable(activeHandles);
        }
        if (ownHandle && !string.IsNullOrWhiteSpace(owner))
            GameEventOwners.Own(owner, result);
        return result;
    }

    static GameDataStore.FxModifierEntry ParseModifier(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new FormatException("modifiers entry must be a JSON object");
        string stat = RequiredString(el, "stat");
        int ord = el.TryGetProperty("ord", out var oEl) && oEl.ValueKind != JsonValueKind.Null ? oEl.GetInt32() : 0;
        if (ord < 0) throw new FormatException($"modifiers {stat}: ord must be >= 0");
        string? OptionalString(string name)
        {
            if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null) return null;
            if (prop.ValueKind != JsonValueKind.String) throw new FormatException($"modifiers {stat}: '{name}' must be a string");
            return prop.GetString() is { Length: > 0 } v ? v : null;
        }
        string? quantity = OptionalString("quantity");
        string how = OptionalString("how") ?? "flat";
        if (how is not ("flat" or "increased" or "more" or "override" or "minimum" or "maximum" or "flag"))
            throw new FormatException($"modifiers {stat}: invalid how '{how}'");
        double scale = el.TryGetProperty("scale", out var sEl) && sEl.ValueKind != JsonValueKind.Null ? sEl.GetDouble() : 1.0;
        if (!double.IsFinite(scale))
            throw new FormatException($"modifiers {stat}: scale must be finite");
        string conditions = el.TryGetProperty("conditions", out var cEl) && cEl.ValueKind != JsonValueKind.Null
            ? AsRawJson(cEl, "[]") : "[]";
        using (var condDoc = JsonDocument.Parse(conditions))
        {
            if (condDoc.RootElement.ValueKind != JsonValueKind.Array)
                throw new FormatException($"modifiers {stat}: conditions must be a JSON array");
        }
        string target = OptionalString("target") ?? "self";
        if (target is not ("self" or "enemies_area" or "players_area"))
            throw new FormatException($"modifiers {stat}: unsupported target '{target}'");
        string? countsAs = OptionalString("counts_as");
        string? per = el.TryGetProperty("per", out var pEl) && pEl.ValueKind != JsonValueKind.Null
            ? AsRawJson(pEl, "{}") : null;
        if (per is not null)
        {
            using var perDoc = JsonDocument.Parse(per);
            if (perDoc.RootElement.ValueKind != JsonValueKind.Object)
                throw new FormatException($"modifiers {stat}: per must be a JSON object");
        }
        return new(stat, ord, quantity, how, scale, conditions, target, countsAs, per);
    }

    static EffectRules.NewRule ParseRule(string owner, JsonElement el)
    {
        string id = RequiredString(el, "id");
        if (!id.Contains(':', StringComparison.Ordinal)) id = $"{owner}:{id}";
        string title = el.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : id;

        var sources = new List<(string Kind, string Key)>();
        if (el.TryGetProperty("sources", out var sEl) && sEl.ValueKind == JsonValueKind.Array)
            foreach (var s in sEl.EnumerateArray())
            {
                string kind = RequiredString(s, "kind");
                string key = kind == "always"
                    ? (s.TryGetProperty("key", out var kEl) && kEl.ValueKind == JsonValueKind.String ? kEl.GetString() ?? "" : "")
                    : RequiredString(s, "key");
                sources.Add((kind, key));
            }

        var when = new List<(string Trigger, string Args)>();
        if (el.TryGetProperty("when", out var wEl) && wEl.ValueKind == JsonValueKind.Array)
            foreach (var w in wEl.EnumerateArray())
                when.Add((RequiredString(w, "trigger"), w.TryGetProperty("args", out var a) ? AsRawJson(a, "{}") : "{}"));

        var ifs = new List<(int Group, string Condition, bool Negate, string Args)>();
        if (el.TryGetProperty("if", out var iEl) && iEl.ValueKind == JsonValueKind.Array)
            foreach (var c in iEl.EnumerateArray())
                ifs.Add((
                    c.TryGetProperty("group", out var g) ? g.GetInt32() : 0,
                    RequiredString(c, "condition"),
                    c.TryGetProperty("negate", out var n) && n.ValueKind == JsonValueKind.True,
                    c.TryGetProperty("args", out var a) ? AsRawJson(a, "{}") : "{}"));

        var dos = new List<(string Action, string Args, string Target, string TargetArgs, string Value, string Timers)>();
        if (el.TryGetProperty("do", out var dEl) && dEl.ValueKind == JsonValueKind.Array)
            foreach (var d in dEl.EnumerateArray())
                dos.Add((
                    RequiredString(d, "action"),
                    d.TryGetProperty("args", out var a) ? AsRawJson(a, "{}") : "{}",
                    d.TryGetProperty("target", out var tgt) && tgt.ValueKind == JsonValueKind.String ? tgt.GetString()! : "self",
                    d.TryGetProperty("target_args", out var ta) ? AsRawJson(ta, "{}") : "{}",
                    d.TryGetProperty("value", out var v) ? AsRawJson(v, "{}") : "{}",
                    d.TryGetProperty("timers", out var tm) ? AsRawJson(tm, "[]") : "[]"));

        long? position = el.TryGetProperty("position", out var pos) && pos.ValueKind == JsonValueKind.Number ? pos.GetInt64() : null;
        return new(id, title, sources, when, ifs, dos) { Position = position };
    }

    static string RequiredString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
        && prop.GetString() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new FormatException($"missing required string property '{name}'");

    static string AsRawJson(JsonElement el, string fallback) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => fallback,
        JsonValueKind.String => el.GetString() ?? fallback,
        _ => el.GetRawText(),
    };

    sealed class InstallHandle(long installEpoch, IDisposable probe, IDisposable onLoaded, IDisposable onUnloaded) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            IDisposable[] handles;
            lock (Gate)
            {
                if (_installEpoch == installEpoch) _installed = false;
                _installEpoch++;
                handles = [.. LoadedHandles.Values];
                LoadedHandles.Clear();
                Epochs.Clear();
            }
            onUnloaded.Dispose();
            onLoaded.Dispose();
            probe.Dispose();
            foreach (var handle in handles) handle.Dispose();
        }
    }

    sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }

    sealed class CompositeDisposable(IReadOnlyList<IDisposable> items) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            for (int i = items.Count - 1; i >= 0; i--) items[i].Dispose();
        }
    }
}
