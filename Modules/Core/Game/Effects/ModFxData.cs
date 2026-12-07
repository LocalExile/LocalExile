using System.Text.Json;
using GameServer.Storage;

/// <summary>
/// Data-driven mod rules loader: lets any mod (including pure data-only mods with zero C#) ship
/// <c>fx_rules.json</c> (or <c>fx_rules/*.json</c>) defining custom <c>fx_rules</c>, <c>fx_modifiers</c>,
/// <c>fx_quantities</c>, <c>fx_skill_stats</c>, <c>fx_aliases</c>, <c>fx_per_attribute</c>, and <c>fx_item_local</c>
/// entries. Every loaded bundle is owned under <see cref="GameEventOwners.Own"/> and removed cleanly on mod unload/reload.
/// </summary>
public static class ModFxData
{
    public const string DefaultFileName = "fx_rules.json";
    public const string DefaultFolderName = "fx_rules";

    internal static void Install(string owner)
    {
        GameEvents.ModLoaded.Add(owner, OnModLoaded);
    }

    static void OnModLoaded(string modId, string modFolder)
    {
        if (string.IsNullOrWhiteSpace(modFolder) || !Directory.Exists(modFolder)) return;
        var files = new List<string>();
        string rootFile = Path.Combine(modFolder, DefaultFileName);
        if (File.Exists(rootFile)) files.Add(rootFile);
        string subDir = Path.Combine(modFolder, DefaultFolderName);
        if (Directory.Exists(subDir))
            files.AddRange(Directory.GetFiles(subDir, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        if (files.Count == 0) return;

        var handles = new List<IDisposable>(files.Count);
        foreach (string file in files)
        {
            try
            {
                handles.Add(LoadFile(modId, file, ownHandle: false));
            }
            catch (Exception ex) when (ex is IOException or JsonException or FormatException or InvalidOperationException)
            {
                Console.WriteLine($"[rules] mod '{modId}' failed to load {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        if (handles.Count > 0)
            GameEventOwners.Own(modId, new CompositeDisposable(handles));
    }

    /// <summary>Loads data-driven fx rules/modifiers/formulas from a JSON file and binds their lifetime to <paramref name="owner"/>.</summary>
    public static IDisposable LoadFile(string owner, string path, bool ownHandle = true) =>
        LoadJson(owner, File.ReadAllText(path), ownHandle);

    /// <summary>Loads data-driven fx rules, modifiers, quantities, skill stats, aliases, per-attribute, and item-local rows
    /// from JSON text. Disposing the returned handle (or unloading <paramref name="owner"/>) removes every registered entry.</summary>
    public static IDisposable LoadJson(string owner, string json, bool ownHandle = true)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("fx_rules.json root must be a JSON object");

        var rules = new List<EffectRules.NewRule>();
        var disableRules = new List<string>();
        var modifiers = new List<GameDataStore.FxModifierRow>();
        var quantities = new Dictionary<string, string>(StringComparer.Ordinal);
        var skillStats = new List<GameDataStore.FxSkillStatRow>();
        var aliases = new List<GameDataStore.FxAliasRow>();
        var perAttribute = new List<GameDataStore.FxPerAttributeRow>();
        var itemLocal = new List<GameDataStore.FxItemLocalRow>();
        var auraEffects = new List<(string Family, string Stat)>();
        var readsAs = new List<GameDataStore.FxReadsAsRow>();
        var lines = new Dictionary<string, bool>(StringComparer.Ordinal);
        var effectSkills = new List<GameDataStore.EffectSkillRow>();
        var effectBuffs = new List<GameDataStore.EffectBuffRow>();

        if (root.TryGetProperty("rules", out var rulesEl) && rulesEl.ValueKind == JsonValueKind.Array)
            foreach (var r in rulesEl.EnumerateArray()) rules.Add(ParseRule(owner, r));

        if (root.TryGetProperty("disable_rules", out var drEl) && drEl.ValueKind == JsonValueKind.Array)
            foreach (var d in drEl.EnumerateArray())
                if (d.ValueKind == JsonValueKind.String && d.GetString() is { Length: > 0 } rid)
                    disableRules.Add(rid);

        if (root.TryGetProperty("modifiers", out var modsEl) && modsEl.ValueKind == JsonValueKind.Array)
            foreach (var m in modsEl.EnumerateArray())
            {
                string stat = RequiredString(m, "stat");
                int ord = m.TryGetProperty("ord", out var o) ? o.GetInt32() : 0;
                double scale = m.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0;
                string cond = m.TryGetProperty("conditions", out var c) ? AsRawJson(c, "[]") : "[]";
                string? countsAs = m.TryGetProperty("counts_as", out var ca) && ca.ValueKind == JsonValueKind.String ? ca.GetString() : null;
                modifiers.Add(new(stat, ord, scale, cond, countsAs));
            }

        if (root.TryGetProperty("quantities", out var qEl) && qEl.ValueKind == JsonValueKind.Object)
            foreach (var prop in qEl.EnumerateObject())
                if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } expr)
                    quantities[prop.Name] = expr.Trim();

        if (root.TryGetProperty("skill_stats", out var ssEl) && ssEl.ValueKind == JsonValueKind.Array)
            foreach (var s in ssEl.EnumerateArray())
                skillStats.Add(new(
                    RequiredString(s, "stat"),
                    RequiredString(s, "skill"),
                    RequiredString(s, "gives"),
                    s.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0));

        if (root.TryGetProperty("aliases", out var aEl) && aEl.ValueKind == JsonValueKind.Array)
            foreach (var a in aEl.EnumerateArray())
                aliases.Add(new(
                    RequiredString(a, "stat"),
                    RequiredString(a, "counts_as"),
                    a.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0));

        if (root.TryGetProperty("per_attribute", out var paEl) && paEl.ValueKind == JsonValueKind.Array)
            foreach (var p in paEl.EnumerateArray())
                perAttribute.Add(new(
                    RequiredString(p, "stat"),
                    RequiredString(p, "counts_as"),
                    RequiredString(p, "attribute"),
                    p.TryGetProperty("every", out var ev) ? ev.GetInt32() : 1,
                    p.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0));

        if (root.TryGetProperty("item_local", out var ilEl) && ilEl.ValueKind == JsonValueKind.Array)
            foreach (var l in ilEl.EnumerateArray())
                itemLocal.Add(new(
                    RequiredString(l, "stat"),
                    RequiredString(l, "slot"),
                    RequiredString(l, "counts_as"),
                    l.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0));

        if (root.TryGetProperty("aura_effects", out var aeEl) && aeEl.ValueKind == JsonValueKind.Array)
            foreach (var ae in aeEl.EnumerateArray())
                auraEffects.Add((RequiredString(ae, "family"), RequiredString(ae, "stat")));

        if (root.TryGetProperty("reads_as", out var raEl) && raEl.ValueKind == JsonValueKind.Array)
            foreach (var ra in raEl.EnumerateArray())
                readsAs.Add(new(
                    RequiredString(ra, "actor"),
                    RequiredString(ra, "stat"),
                    RequiredString(ra, "reads"),
                    ra.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0));

        if (root.TryGetProperty("lines", out var lnEl))
        {
            if (lnEl.ValueKind == JsonValueKind.Array)
                foreach (var ln in lnEl.EnumerateArray())
                    lines[RequiredString(ln, "mod")] = !ln.TryGetProperty("unscalable", out var u) || u.ValueKind == JsonValueKind.True || (u.ValueKind == JsonValueKind.Number && u.GetInt32() != 0);
            else if (lnEl.ValueKind == JsonValueKind.Object)
                foreach (var prop in lnEl.EnumerateObject())
                    lines[prop.Name] = prop.Value.ValueKind == JsonValueKind.True || (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.GetInt32() != 0);
        }

        if (root.TryGetProperty("effect_skills", out var esEl) && esEl.ValueKind == JsonValueKind.Array)
            foreach (var s in esEl.EnumerateArray())
                effectSkills.Add(new(
                    RequiredString(s, "effect"),
                    RequiredString(s, "how"),
                    s.TryGetProperty("art", out var art) && art.ValueKind == JsonValueKind.String ? art.GetString() : null,
                    s.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0,
                    s.TryGetProperty("seconds", out var sec) ? sec.GetDouble() : 2.0,
                    s.TryGetProperty("radius", out var rad) && rad.ValueKind == JsonValueKind.Number ? rad.GetInt32() : null,
                    s.TryGetProperty("hits", out var hits) ? hits.GetInt32() : 1,
                    s.TryGetProperty("every", out var ev) ? ev.GetDouble() : 0.0,
                    s.TryGetProperty("spread", out var spr) ? spr.GetInt32() : 0,
                    Checked: true));

        if (root.TryGetProperty("effect_buffs", out var ebEl) && ebEl.ValueKind == JsonValueKind.Array)
            foreach (var b in ebEl.EnumerateArray())
                effectBuffs.Add(new(
                    RequiredString(b, "effect"),
                    b.TryGetProperty("buff", out var bf) && bf.ValueKind == JsonValueKind.String ? bf.GetString() : null,
                    b.TryGetProperty("routine", out var rt) && rt.ValueKind == JsonValueKind.String ? rt.GetString() : null,
                    b.TryGetProperty("seconds", out var sec) && sec.ValueKind == JsonValueKind.Number ? sec.GetDouble() : null,
                    b.TryGetProperty("stats", out var st) ? AsRawJson(st, "{}") : "{}",
                    Checked: true));

        var handles = new List<IDisposable>();
        try
        {
            if (disableRules.Count > 0) handles.Add(EffectRules.Disable(disableRules));
            if (rules.Count > 0) handles.Add(EffectRules.Add(rules));
            if (modifiers.Count > 0) handles.Add(StatConditions.AddOverlay(modifiers));
            if (quantities.Count > 0) handles.Add(Quantities.SetScoped(quantities));
            if (skillStats.Count > 0 || aliases.Count > 0 || perAttribute.Count > 0 || itemLocal.Count > 0
                || auraEffects.Count > 0 || readsAs.Count > 0 || lines.Count > 0
                || effectSkills.Count > 0 || effectBuffs.Count > 0)
                handles.Add(GameData.AddFxTableOverlay(skillStats, aliases, perAttribute, itemLocal,
                    auraEffects, readsAs, lines, effectSkills, effectBuffs));
        }
        catch
        {
            foreach (var h in handles) h.Dispose();
            throw;
        }

        Console.WriteLine($"[rules] mod '{owner}' loaded data overlay: {rules.Count} rule(s), {disableRules.Count} disabled, " +
            $"{modifiers.Count} modifier(s), {quantities.Count} quantity formula(s), {skillStats.Count} skill stat(s), " +
            $"{aliases.Count} alias(es), {perAttribute.Count} per-attribute, {itemLocal.Count} item-local");

        var composite = new CompositeDisposable(handles);
        if (ownHandle && !string.IsNullOrWhiteSpace(owner))
            GameEventOwners.Own(owner, composite);
        return composite;
    }

    static EffectRules.NewRule ParseRule(string owner, JsonElement el)
    {
        string id = RequiredString(el, "id");
        if (!id.Contains(':', StringComparison.Ordinal)) id = $"{owner}:{id}";
        string title = el.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : id;

        var sources = new List<(string Kind, string Key)>();
        if (el.TryGetProperty("sources", out var sEl) && sEl.ValueKind == JsonValueKind.Array)
            foreach (var s in sEl.EnumerateArray())
                sources.Add((RequiredString(s, "kind"), RequiredString(s, "key")));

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
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String && prop.GetString() is { Length: > 0 } value
            ? value
            : throw new FormatException($"missing required string property '{name}'");

    static string AsRawJson(JsonElement el, string fallback) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => fallback,
        JsonValueKind.String => el.GetString() ?? fallback,
        _ => el.GetRawText(),
    };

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
