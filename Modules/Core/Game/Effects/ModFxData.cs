using System.Text.Json;
using GameServer.Storage;

/// <summary>
/// Data-driven mod rules loader: lets any mod (including pure data-only mods with zero C#) ship
/// <c>fx_rules.json</c> (or <c>fx_rules/*.json</c>) defining custom <c>fx_rules</c>, <c>disable_rules</c>,
/// <c>reads_as</c>, <c>effect_skills</c>, and <c>effect_buffs</c> entries.
/// </summary>
public static class ModFxData
{
    public const string DefaultFileName = "fx_rules.json";
    public const string DefaultFolderName = "fx_rules";

    static readonly object Gate = new();
    static readonly Dictionary<(string ModId, int Rank), IDisposable> LoadedHandles = [];

    internal static IDisposable Install(string owner)
    {
        GameEvents.ModLoaded.Add(owner, OnModLoaded);
        GameEvents.ModUnloaded.Add(owner, OnModUnloaded);
        foreach (var mod in ModHost.LoadedModContent())
            OnModLoaded(mod.Id, mod.Directory, mod.Rank);
        return new InstallHandle();
    }

    static void OnModLoaded(string modId, string modFolder, int rank)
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
                handles.Add(LoadJson(modId, rank, File.ReadAllText(file), ownHandle: false));
            }
            catch (Exception ex) when (ex is IOException or JsonException or FormatException or InvalidOperationException)
            {
                Console.WriteLine($"[rules] mod '{modId}' failed to load {Path.GetFileName(file)}: {ex.Message}");
            }
        }
        if (handles.Count == 0) return;

        IDisposable? previous;
        var composite = new CompositeDisposable(handles);
        lock (Gate)
        {
            LoadedHandles.TryGetValue((modId, rank), out previous);
            LoadedHandles[(modId, rank)] = composite;
        }
        previous?.Dispose();
    }

    static void OnModUnloaded(string modId, int rank)
    {
        IDisposable? handle;
        lock (Gate)
        {
            if (!LoadedHandles.Remove((modId, rank), out handle)) return;
        }
        handle.Dispose();
    }

    /// <summary>Loads data-driven fx rules from a JSON file and binds their lifetime to <paramref name="owner"/>.</summary>
    public static IDisposable LoadFile(string owner, string path, bool ownHandle = true) =>
        LoadJson(owner, File.ReadAllText(path), ownHandle);

    /// <summary>Loads data-driven fx rules, disabled rule ids, <c>reads_as</c>, <c>effect_skills</c>, and
    /// <c>effect_buffs</c> rows from JSON text. Disposing the returned handle removes every registered entry.</summary>
    public static IDisposable LoadJson(string owner, string json, bool ownHandle = true) =>
        LoadJson(owner, null, json, ownHandle);

    static IDisposable LoadJson(string owner, int? rankOverride, string json, bool ownHandle)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("fx_rules.json root must be a JSON object");

        var rules = new List<EffectRules.NewRule>();
        var disableRules = new List<string>();
        var readsAs = new List<GameDataStore.FxReadsAsRow>();
        var effectSkills = new List<GameDataStore.EffectSkillRow>();
        var effectBuffs = new List<GameDataStore.EffectBuffRow>();

        if (root.TryGetProperty("rules", out var rulesEl) && rulesEl.ValueKind == JsonValueKind.Array)
            foreach (var r in rulesEl.EnumerateArray()) rules.Add(ParseRule(owner, r));

        if (root.TryGetProperty("disable_rules", out var drEl) && drEl.ValueKind == JsonValueKind.Array)
            foreach (var d in drEl.EnumerateArray())
                if (d.ValueKind == JsonValueKind.String && d.GetString() is { Length: > 0 } rid)
                    disableRules.Add(rid);

        if (root.TryGetProperty("reads_as", out var raEl) && raEl.ValueKind == JsonValueKind.Array)
            foreach (var ra in raEl.EnumerateArray())
                readsAs.Add(new(
                    RequiredString(ra, "actor"),
                    RequiredString(ra, "stat"),
                    RequiredString(ra, "reads"),
                    ra.TryGetProperty("scale", out var sc) ? sc.GetDouble() : 1.0));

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

        IDisposable? overlay = null;
        if (rules.Count > 0 || disableRules.Count > 0 || readsAs.Count > 0 || effectSkills.Count > 0 || effectBuffs.Count > 0)
            overlay = EffectRules.ApplyOverlay(owner, rules, disableRules, register: null, rankOverride: rankOverride,
                readsAs: readsAs, effectSkills: effectSkills, effectBuffs: effectBuffs);

        Console.WriteLine($"[rules] mod '{owner}' loaded data overlay: {rules.Count} rule(s), {disableRules.Count} disabled, " +
            $"{readsAs.Count} reads_as, {effectSkills.Count} effect_skill(s), {effectBuffs.Count} effect_buff(s)");

        IDisposable result = overlay ?? NoopDisposable.Instance;
        if (ownHandle && overlay is not null && !string.IsNullOrWhiteSpace(owner))
            GameEventOwners.Own(owner, result);
        return result;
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

    sealed class InstallHandle : IDisposable
    {
        public void Dispose()
        {
            IDisposable[] handles;
            lock (Gate)
            {
                handles = [.. LoadedHandles.Values];
                LoadedHandles.Clear();
            }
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
