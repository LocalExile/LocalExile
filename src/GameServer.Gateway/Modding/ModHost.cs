using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.Json;
using GameServer.Modding;

/// <summary>
/// The mods in <c>Mods/Binaries/&lt;id&gt;/</c> (Agents/docs/dev/modding.md): each one's <c>mod.json</c> and assembly, in a load
/// context of its own per version (<see cref="ModLoadContext"/>), loaded after the mods it depends on. A change in a mod's folder
/// (a build, a new or deleted folder) reloads that mod and the mods that depend on it; a reload starts their state over.
/// </summary>
/// <remarks>
/// Every hook a mod registers is held here, in the host's lists, and nowhere else in the server: unloading a mod removes
/// them all, so nothing of the server calls an unloaded version again.
/// </remarks>
public sealed class ModHost(string folder, Action<string> log, bool modules = false, bool leagues = false) : IDisposable
{
    /// <summary>A change was applied (a mod loaded, unloaded or failed): the line it logged.</summary>
    public event Action<string>? Changed;

    /// <summary>The mods' folder, relative to the working directory (the repository root) unless absolute.</summary>
    public string Folder { get; } = folder;

    /// <summary>The users' values of the settings, one <c>&lt;id&gt;.json</c> each (<see cref="ModSettings"/>): <c>data/mods</c>,
    /// <c>data/modules</c> or <c>data/leagues</c>. A change to one reloads its mod.</summary>
    public string SettingsFolder { get; init; } = Path.Combine("data", (leagues ? "league" : modules ? "module" : "mod") + "s");

    /// <summary>The game's values of a kind, for a setting's <c>source</c>.</summary>
    public ModSettings.Values? GameValues { get; init; }

    readonly Lock _gate = new();
    volatile TaskCompletionSource? _replacing;
    readonly AsyncLocal<TaskCompletionSource?> _loader = new();
    internal volatile bool ReplacingRules;
    int _reloads;
    static long _reloadGeneration;

    // Start under _gate immediately before the first unload. Include dependent hosts,
    // whose Reloaded handlers must run outside _gate. Batches can nest or overlap there.
    sealed class ReloadBatch(ModHost host) : IDisposable
    {
        TaskCompletionSource? previous;
        bool started;

        public void Begin(IReadOnlyList<LoadedMod> before)
        {
            if (!started)
            {
                Interlocked.Increment(ref _reloadGeneration);
                previous = host._loader.Value;
                host._loader.Value = host._replacing ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                host._reloads++;
                started = true;
            }
            // Reloading ordinary content should not stall input to the rest of the game.
            if (Program.GameLogicOrNull is { } rules
                && before.Any(m => ReferenceEquals(m.Lifetime, rules.Lifetime)
                    || m.Entries.Any(entry => ReferenceEquals(entry, rules))))
                host.ReplacingRules = true;
        }

        public void Dispose()
        {
            if (!started) return;
            host._loader.Value = previous;
            lock (host._gate)
            {
                if (--host._reloads != 0) return;
                host.ReplacingRules = false;
                Interlocked.Increment(ref _reloadGeneration);
                Interlocked.Exchange(ref host._replacing, null)!.SetResult();
            }
        }
    }

    /// <summary>Wait for a module replacement, including rollback and dependent registration.
    /// No host lock is acquired and cancellation affects only this caller.</summary>
    public async Task WaitForReloadAsync(CancellationToken cancellation = default)
    {
        // Load or Dispose can re-enter synchronously or dispatch its own work.
        while (_replacing is { } done && _loader.Value != done)
            await done.Task.WaitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Whether this host is currently executing a hot reload batch (as opposed to an explicit disable).</summary>
    public bool IsReloading => _replacing is not null;

    /// <summary>Monotonic counter incremented whenever any reload batch starts or completes, for race-free stability checks.</summary>
    public static long ReloadGeneration => Volatile.Read(ref _reloadGeneration);

    /// <summary>Whether any active mod, league, or module host is currently executing a hot reload batch.</summary>
    public static bool AnyReloading
    {
        get
        {
            foreach (var host in _hosts)
                if (host.IsReloading) return true;
            return false;
        }
    }

    /// <summary>Waits until every currently active reload batch across all hosts completes.</summary>
    public static async Task WaitForAllReloadsAsync(CancellationToken cancellation = default)
    {
        while (true)
        {
            bool waited = false;
            foreach (var host in _hosts)
            {
                if (host._replacing is { } done)
                {
                    if (host._loader.Value == done)
                    {
                        await Task.Yield();
                        if (host._replacing == done) return;
                    }
                    else
                    {
                        await done.Task.WaitAsync(cancellation).ConfigureAwait(false);
                    }
                    waited = true;
                }
            }
            if (!waited) return;
        }
    }

    readonly Dictionary<string, LoadedMod> _loaded = new(StringComparer.Ordinal);
    // Why a folder's mod is not loaded, as last logged (logged again only when it changes).
    readonly Dictionary<string, string> _failed = new(StringComparer.Ordinal);
    readonly Dictionary<string, (Timer Timer, int Busy)> _pending = new(StringComparer.Ordinal);
    // /mod_enable and /mod_disable's choices (StateFile), over each manifest's "enabled"; the folders turned off by either.
    readonly Dictionary<string, bool> _choices = new(StringComparer.Ordinal);
    readonly HashSet<string> _off = new(StringComparer.Ordinal);
    FileSystemWatcher? _watcher, _settingsWatcher;

    /// <summary>Folders that hold a <c>mod.json</c>, and how long a change waits for the rest of a build's files.</summary>
    public const string ManifestFile = "mod.json";
    /// <summary>The choices of /mod_enable and /mod_disable, in the mods' folder: an "id on" or "id off" per line.</summary>
    public const string StateFile = "mod-state.txt";
    /// <summary>A module's manifest. Modules have no state file: deleting a module's folder is what turns it off.</summary>
    public const string ModuleManifestFile = "module.json";

    /// <summary>A league's manifest, in a host of leagues' code (<c>modules</c> as well).</summary>
    public const string LeagueManifestFile = "league.json";

    string Manifest => leagues ? LeagueManifestFile : modules ? ModuleManifestFile : ManifestFile;
    // What its lines start with.
    string Tag => leagues ? "[leagues]" : modules ? "[modules]" : "[mods]";
    string Noun => leagues ? "league" : modules ? "module" : "mod";
    // A mod of the leagues that list it comes before the mods of every league.
    int RankFor(ModManifest manifest) => leagues ? GameEventOwners.LeagueRank : modules ? GameEventOwners.ModuleRank
        : manifest.Listed ? GameEventOwners.LeagueModRank : GameEventOwners.ModRank;

    // Every host that loaded something, for an owner's rank (GameEventOwners.RankOf): which kind of host runs it.
    static ImmutableHashSet<ModHost> _hosts = ImmutableHashSet<ModHost>.Empty;

    /// <summary>The rank of what runs this id: a module's when a host of modules does (a league of the same name loses), else a
    /// league's, else its mod's; null when no host runs it.</summary>
    public static int? RankOf(string id)
    {
        int? rank = null;
        foreach (var host in _hosts)
            if (host._running.TryGetValue(id, out int own)
                && (rank is null || own == GameEventOwners.ModuleRank || (own == GameEventOwners.LeagueRank && rank > GameEventOwners.ModuleRank)))
                rank = own;
        return rank;
    }

    /// <summary>Snapshot of loaded non-module, non-league mods and their folders/ranks, for data-only mod asset loaders.</summary>
    public readonly record struct LoadedModContentInfo(string Id, string Directory, int Rank);

    public static IReadOnlyList<LoadedModContentInfo> LoadedModContent()
    {
        var result = new List<LoadedModContentInfo>();
        foreach (var host in _hosts)
        {
            if (host.IsHostOfModules || host.IsHostOfLeagues) continue;
            foreach (var info in host._loadedContent.Values)
                result.Add(info);
        }
        return result;
    }
    /// <summary>What the leagues list, by id. A host of modules loads only these: a module lives in a league. A host of mods
    /// loads a mod of the leagues that list it (<see cref="ModManifest.Listed"/>) only when it is one of these. Null: all.</summary>
    public Func<IReadOnlySet<string>>? Wanted { get; init; }

    /// <summary>The modules a mod may depend on beside other mods (a host of mods): a mod uses a module's assembly as a module
    /// that depends on it does, and reloads when that module does.</summary>
    public ModHost? Modules { get; init; }

    /// <summary>The host of the leagues' code (a host of mods): a change in a mod's Leagues/ is its.</summary>
    public ModHost? Leagues { get; init; }

    /// <summary>The mods' folders of this kind (<c>ModFolders.Roots</c>), read after <see cref="Folder"/>: fixed once read, as
    /// the leagues are.</summary>
    public Func<IReadOnlyList<string>>? More { get; init; }
    IReadOnlyList<string>? _more;
    IEnumerable<string> Roots => [Folder, .. _more ??= More?.Invoke() ?? []];

    /// <summary>The ids of the folders that may hold one of this host's, loaded or not.</summary>
    public IReadOnlySet<string> Ids() => Dirs().Select(d => Path.GetFileName(d)!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>A module of <see cref="Modules"/> reloaded, with the ids it took along: the mods that depend on one reload too.</summary>
    public event Action<IReadOnlyList<string>>? Reloaded;

    // The ids loaded or loading with their ranks, read without the lock when a game event takes a subscriber (RankOf).
    ImmutableDictionary<string, int> _running = ImmutableDictionary.Create<string, int>(StringComparer.Ordinal);
    // Snapshot of loaded non-module, non-league mods for lock-free reads (LoadedModContent).
    ImmutableDictionary<string, LoadedModContentInfo> _loadedContent = ImmutableDictionary.Create<string, LoadedModContentInfo>(StringComparer.Ordinal);

    // A mod's dependency: another of this host's, or one of the modules.
    LoadedMod? Dependency(string id) => _loaded.GetValueOrDefault(id) ?? Modules?.LoadedModule(id);

    LoadedMod? LoadedModule(string id)
    {
        lock (_gate) return _loaded.GetValueOrDefault(id);
    }

    /// <summary>Reloads the mods that depend on one of these modules, with their dependents.</summary>
    public void ReloadUsersOf(IReadOnlyList<string> modules)
    {
        List<string> users;
        lock (_gate) users = [.. _loaded.Values.Where(m => m.Manifest.Depends.Any(modules.Contains)).Select(m => m.Manifest.Id)];
        foreach (string id in users) Reload(id);
    }

    bool IsHostOfModules => modules;
    bool IsHostOfLeagues => leagues;

    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(400);
    const int BusyRetries = 5;

    /// <summary>Loads every mod there is, then watches the folder (created when missing).</summary>
    public void Start(bool watch = true)
    {
        Directory.CreateDirectory(Folder);
        List<Action> notifications = [];
        lock (_gate)
        {
            if (!modules) ReadChoices();
            LoadMissing(preload: modules && !leagues && Environment.ProcessorCount > 1, notifications: notifications);
        }
        Notify(notifications);
        if (!watch) return;
        _watcher = new FileSystemWatcher(Path.GetFullPath(Folder))
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Changed += (_, e) =>
        {
            // Windows also reports the parent directory's timestamp when a module writes a new file.
            // Creation, deletion and rename of directories still use their respective notifications.
            if (!modules || leagues || !Directory.Exists(e.FullPath)) Touched(e.FullPath);
        };
        _watcher.Created += (_, e) => Touched(e.FullPath);
        _watcher.Deleted += (_, e) => Touched(e.FullPath);
        _watcher.Renamed += (_, e) => { Touched(e.OldFullPath); Touched(e.FullPath); };
        _watcher.EnableRaisingEvents = true;
        Directory.CreateDirectory(SettingsFolder);
        _settingsWatcher = new FileSystemWatcher(Path.GetFullPath(SettingsFolder), "*.json")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _settingsWatcher.Changed += (_, e) => SettingsTouched(e.FullPath);
        _settingsWatcher.Created += (_, e) => SettingsTouched(e.FullPath);
        _settingsWatcher.Deleted += (_, e) => SettingsTouched(e.FullPath);
        _settingsWatcher.Renamed += (_, e) => { SettingsTouched(e.OldFullPath); SettingsTouched(e.FullPath); };
        _settingsWatcher.EnableRaisingEvents = true;
    }

    // A module that became a mod keeps its user's values: data/modules/<Id>.json moves to data/mods/<id>.json, once.
    void MoveModuleSettings(IReadOnlySet<string> moduleIds)
    {
        if (!Directory.Exists(Modules!.SettingsFolder)) return;
        foreach (string old in Directory.GetFiles(Modules.SettingsFolder, "*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(old);
            if (moduleIds.Contains(name) || Dirs().Where(IsMod).Select(Path.GetFileName).FirstOrDefault(d => name.Equals(d, StringComparison.OrdinalIgnoreCase)) is not { } id) continue;
            string values = Path.Combine(SettingsFolder, id + ".json");
            if (File.Exists(values)) continue;
            try
            {
                Directory.CreateDirectory(SettingsFolder);
                File.Move(old, values);
                log($"{Tag} {id}: its settings moved from {old} to {values}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log($"{Tag} {id}: its settings stay in {old}: {ex.Message}"); }
        }
    }

    // A user's values: the mod of that id (as its folder spells it) reloads.
    void SettingsTouched(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string? id;
        lock (_gate) id = _loaded.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        id ??= Dirs().Select(Path.GetFileName).FirstOrDefault(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase));
        if (id is not null) Later(id, busy: 0);
    }

    /// <summary>Whether a mod of this id is loaded.</summary>
    public bool IsLoaded(string id)
    {
        lock (_gate) return _loaded.ContainsKey(id);
    }

    public void Dispose()
    {
        ImmutableInterlocked.Update(ref _hosts, h => h.Remove(this));
        _watcher?.Dispose();
        _settingsWatcher?.Dispose();
        List<Action> notifications = [];
        lock (_gate)
        {
            foreach (var (timer, _) in _pending.Values) timer.Dispose();
            _pending.Clear();
            foreach (string id in UnloadOrder([.. _loaded.Keys])) Unload(id, notifications);
        }
        Notify(notifications);
    }

    /// <summary>A loaded mod's id, version, kind and hooks, or a folder's error.</summary>
    public sealed record Status(string Id, string? Version, ModKind? Kind, int Hooks, string? Error);

    public IReadOnlyList<Status> Mods()
    {
        lock (_gate)
            return [.. _loaded.Values.Select(m => new Status(m.Manifest.Id, m.Manifest.Version, m.Manifest.Kind, GameEventOwners.Count(m.Manifest.Id), null))
                .Concat(_failed.Select(f => new Status(f.Key, null, null, 0, f.Value)))
                .Concat(_off.Select(id => new Status(id, null, null, 0, "disabled"))).OrderBy(s => s.Id, StringComparer.Ordinal)];
    }

    /// <summary>Reloads a mod (and the mods that depend on it) from its folder now; every mod when id is null.</summary>
    public void Reload(string? id = null)
    {
        using var batch = new ReloadBatch(this);
        List<string>? reloaded = null;
        List<Action> notifications = [];
        lock (_gate)
        {
            if (modules)
            {
                foreach (string one in id is null ? [.. _loaded.Keys] : new[] { id })
                {
                    HotReload(one, out var affected, notifications, batch);
                    if (affected is null) continue;
                    reloaded ??= [];
                    foreach (string item in affected)
                        if (!reloaded.Contains(item)) reloaded.Add(item);
                }
            }
            else
            {
                batch.Begin([.. _loaded.Values]);
                if (id is null) foreach (string all in UnloadOrder([.. _loaded.Keys])) Unload(all, notifications);
                else foreach (string affected in UnloadOrder(Dependents(id))) Unload(affected, notifications);
                if (id is null) _failed.Clear(); else _failed.Remove(id);
                LoadMissing(notifications: notifications);
            }
        }
        Notify(notifications);
        // Notify dependent hosts after releasing _gate so ServerMods -> ServerModules.LoadedModule cannot AB-BA deadlock.
        if (reloaded is { Count: > 0 }) Reloaded?.Invoke(reloaded);
    }

    /// <summary>Turns a mod on or off, now and at every start; off also unloads the mods that depend on it, and on loads
    /// them again. False when the folder has no such mod.</summary>
    public bool SetEnabled(string id, bool enabled)
    {
        if (modules) throw new InvalidOperationException("a module is turned off by deleting its folder");
        List<Action> notifications = [];
        lock (_gate)
        {
            if (id != Path.GetFileName(id) || (DirOf(id) is not { } dir || !IsMod(dir))) return false;
            _choices[id] = enabled;
            File.WriteAllLines(Path.Combine(Folder, StateFile), _choices.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {(c.Value ? "on" : "off")}"));
            if (!enabled) foreach (string affected in UnloadOrder(Dependents(id))) Unload(affected, notifications);
            _failed.Remove(id);
            LoadMissing(notifications: notifications);
        }
        Notify(notifications);
        return true;
    }

    // The state file again: the mods it now turns off unload (with their dependents), the ones it turns on load.
    // False when the file could not be read yet.
    bool ChoicesChanged(List<Action>? notifications = null)
    {
        var before = new Dictionary<string, bool>(_choices, StringComparer.Ordinal);
        _choices.Clear();
        try { ReadChoices(); }
        catch (IOException) { foreach (var choice in before) _choices[choice.Key] = choice.Value; return false; }
        if (before.Count == _choices.Count && !before.Except(_choices).Any()) return true;
        foreach (var mod in _loaded.Values.ToList())
            if (!_choices.GetValueOrDefault(mod.Manifest.Id, mod.Manifest.Enabled) && _loaded.ContainsKey(mod.Manifest.Id))
                foreach (string affected in UnloadOrder(Dependents(mod.Manifest.Id))) Unload(affected, notifications);
        foreach (string id in before.Keys.Union(_choices.Keys)) _failed.Remove(id);
        LoadMissing(notifications: notifications);
        return true;
    }

    void ReadChoices()
    {
        string path = Path.Combine(Folder, StateFile);
        if (!File.Exists(path)) return;
        foreach (string line in File.ReadAllLines(path))
            if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var id, var state and ("on" or "off")]) _choices[id] = state == "on";
    }

    async Task<bool> Guard(LoadedMod mod, string hook, Func<Task> run)
    {
        if (mod.Unloaded || !mod.Lifetime.IsActive) return true;
        try { await run(); return true; }
        catch (Exception ex) { Failed(mod, hook, ex); return false; }
    }

    bool Guard(LoadedMod mod, string hook, Action run, bool allowUnloaded = false)
    {
        if (!allowUnloaded && (mod.Unloaded || !mod.Lifetime.IsActive)) return true;
        try { run(); return true; }
        catch (Exception ex) { Failed(mod, hook, ex); return false; }
    }

    void Failed(LoadedMod mod, string hook, Exception ex) =>
        log($"{Tag} {mod.Manifest.Id} {hook} failed (skipped): {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    // ---- Loading ----------------------------------------------------------------------------------------------------

    void Touched(string path)
    {
        string root = Roots.Select(Path.GetFullPath).FirstOrDefault(r => path.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            ?? Path.GetFullPath(Folder);
        string relative = Path.GetRelativePath(root, path);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // A mod's leagues are the leagues' host's, not the mod's: a change to one does not reload the mod.
        if (!modules && parts is [_, "Leagues", _, ..]) { Leagues?.Touched(path); return; }
        // A module's folder may be at any depth: what follows it is what changed.
        if (modules && !leagues && Dirs().FirstOrDefault(d => (path + Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(d) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) is { } moduleDir)
            parts = [Path.GetFileName(moduleDir), .. Path.GetRelativePath(moduleDir, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)];
        string id = parts[0];
        if (id is "" or "." or ".." || relative.StartsWith("..", StringComparison.Ordinal)) return;
        // Choices written by another program (a launcher's switch) apply like /mod_enable and /mod_disable.
        if (id == StateFile) { if (!modules && parts.Length == 1) Later(StateFile, busy: 0); return; }
        // A module's source and its build's scratch are not the module: its build's output is.
        // A league's own compile writes its Binaries/.
        if (leagues && parts is [_, "Binaries", ..]) return;
        if (modules && parts is [_, var part, ..]
            && (part == "obj" || (part != "bin" && part != Manifest && part != ModSettings.FileName && HasProject(DirOf(id) ?? "")))) return;
        if (modules && !leagues && parts.Length > 1 && LoadedModule(id) is { } loaded
            && !IsModuleInput(loaded.Folder, loaded.Manifest.Assembly, path)) return;
        Later(id, busy: 0);
    }

    // A published module can keep its own state beside its assembly. Watch the inputs ReadImages
    // actually opens, including a renamed parent directory of the configured assembly.
    internal static bool IsModuleInput(string folder, string assembly, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string relative = Path.GetRelativePath(folder, path);
        if (Path.GetDirectoryName(relative) is "" or null)
        {
            if (relative.Equals(ModuleManifestFile, comparison) || relative.Equals(ModSettings.FileName, comparison)
                || Path.GetExtension(relative).Equals(".cs", comparison) || Path.GetExtension(relative).Equals(".csproj", comparison))
                return true;
        }
        string dll = Path.GetFullPath(Path.Combine(folder, assembly));
        string changed = Path.GetFullPath(path);
        return dll.Equals(changed, comparison) || Path.ChangeExtension(dll, ".pdb").Equals(changed, comparison)
            || dll.StartsWith(changed + Path.DirectorySeparatorChar, comparison);
    }

    // One reload for a burst of changes (a build writes the dll, the pdb and the manifest one after another).
    void Later(string id, int busy)
    {
        lock (_gate)
        {
            if (_pending.TryGetValue(id, out var pending)) { pending.Timer.Change(Settle, Timeout.InfiniteTimeSpan); return; }
            var timer = new Timer(_ => Apply(id), null, Timeout.Infinite, Timeout.Infinite);
            _pending[id] = (timer, busy);
            timer.Change(Settle, Timeout.InfiniteTimeSpan);
        }
    }

    void Apply(string id)
    {
        bool busy;
        int tries;
        using var batch = new ReloadBatch(this);
        List<string>? reloaded = null;
        List<Action> notifications = [];
        lock (_gate)
        {
            if (!_pending.Remove(id, out var pending)) return;
            pending.Timer.Dispose();
            tries = pending.Busy;
            if (modules) busy = HotReload(id, out reloaded, notifications, batch);
            else if (id == StateFile) busy = !ChoicesChanged(notifications);
            else
            {
                batch.Begin([.. _loaded.Values]);
                foreach (string affected in UnloadOrder(Dependents(id))) Unload(affected, notifications);
                _failed.Remove(id);
                LoadMissing(notifications: notifications);
                busy = _failed.TryGetValue(id, out string? error) && error.StartsWith("busy:", StringComparison.Ordinal);
            }
        }
        Notify(notifications);
        if (reloaded is { Count: > 0 }) Reloaded?.Invoke(reloaded);
        // A file still being written: try again a few times before leaving the error.
        if (busy && tries < BusyRetries) Later(id, tries + 1);
    }

    // A loaded module's new files, with the modules that depend on it. A module stays while the Gateway runs: what is wrong
    // with the new files (a failed compile, a half-written build, a deleted folder) leaves the running one as it is, and one
    // that throws while loading goes back to the assemblies it had. A folder that was not loaded at start waits for the next.
    // True when a file was still being written.
    bool HotReload(string id, out List<string>? reloaded, List<Action> notifications, ReloadBatch batch)
    {
        reloaded = null;
        if (!_loaded.TryGetValue(id, out var old) || old.Context is null) return false;
        if (!Directory.Exists(old.Folder))
        {
            Tell($"{Tag} {id}'s folder is gone: it stays loaded until the Gateway restarts");
            return false;
        }
        ModManifest manifest;
        Images images;
        ModLoadContext? nextContext = null;
        try
        {
            string manifestPath = Path.Combine(old.Folder, Manifest);
            // Scripts need no manifest.
            manifest = File.Exists(manifestPath) ? ReadManifest(id, File.ReadAllText(manifestPath)) : old.Manifest;
            nextContext = NewContext(manifest, old.Folder);
            images = ReadImages(manifest, old.Folder, nextContext);
        }
        catch (Exception ex) when (ex is IOException and not FileNotFoundException or UnauthorizedAccessException)
        {
            nextContext?.ReleaseUnusedCopy();
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or FileNotFoundException or ModScripts.CompileException)
        {
            nextContext?.ReleaseUnusedCopy();
            Tell($"{Tag} {id} keeps running, the new files are not usable: {ex.Message}");
            return false;
        }
        var affected = UnloadOrder(Dependents(id));
        var before = affected.Select(a => _loaded[a]).ToList();
        batch.Begin(before);
        foreach (string a in affected) Unload(a, notifications);
        if (!Load(manifest, old.Folder, images, notifications: notifications, existingContext: nextContext))
        {
            string why = _failed.GetValueOrDefault(id, "");
            Load(old.Manifest, old.Folder, old.Images, notifications: notifications);
            Tell($"{Tag} {id} keeps running as it was, the new build did not load: {why}");
        }
        foreach (var dependent in before.Where(m => m != old).Reverse()) Load(dependent.Manifest, dependent.Folder, dependent.Images, notifications: notifications);
        reloaded = affected;
        return false;
    }

    // Every folder whose mod is not loaded, each after the mods it depends on; what cannot load keeps its reason.
    void LoadMissing(bool preload = false, List<Action>? notifications = null)
    {
        var waiting = new Dictionary<string, (ModManifest Manifest, string Folder)>(StringComparer.Ordinal);
        _off.Clear();
        var wanted = Wanted?.Invoke();
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        var moduleIds = modules ? null : Modules?.Ids();
        if (moduleIds is not null) MoveModuleSettings(moduleIds);
        foreach (string dir in Dirs())
        {
            string id = Path.GetFileName(dir);
            if (modules && wanted?.Contains(id) == false) continue;   // in no league
            // Ids are unique: the first folder of an id is it (the repository's own before a mod's), and a second is said.
            if (IsMod(dir) && !seen.TryAdd(id, dir))
            {
                log($"{Tag} {id}: {dir} is not loaded, {seen[id]} has that id");
                continue;
            }
            if (_loaded.ContainsKey(id)) continue;
            string manifestPath = Path.Combine(dir, Manifest);
            if (!IsMod(dir)) { _failed.Remove(id); continue; }   // not a mod (yet)
            try
            {
                // Scripts need no manifest.
                var manifest = File.Exists(manifestPath) ? ReadManifest(id, File.ReadAllText(manifestPath))
                    : new ModManifest(id, "0", ModKind.Script, [], id + ".dll");
                if (!leagues && manifest.Kind == ModKind.League) throw new FormatException("a league belongs in Leagues/, with a league.json");
                if (modules) waiting[id] = (manifest, dir);
                else if (!_choices.GetValueOrDefault(id, manifest.Enabled)) { _off.Add(id); _failed.Remove(id); }
                // A module's id in any case: a league's list could not tell the two apart.
                else if (moduleIds?.Contains(id) == true) Fail(id, "LocalExile has a module of that id");
                // A league's folder of the very same name: events rank an owner by its id, and would take the mod for the league.
                else if (Leagues?.DirOf(id) is not null) Fail(id, "a league's folder is named exactly that");
                else if (manifest.Listed && wanted?.Contains(id) == false) Fail(id, "no league lists it (the leagues are read when the servers start)");
                else waiting[id] = (manifest, dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(id, $"busy: {ex.Message}"); }
            catch (Exception ex) when (ex is JsonException or FormatException) { Fail(id, $"{Manifest}: {ex.Message}"); }
        }
        foreach (string gone in _failed.Keys.Where(id => DirOf(id) is null).ToList()) _failed.Remove(gone);
        bool progress = true;
        while (progress && waiting.Count > 0)
        {
            progress = false;
            var candidates = waiting.Values.ToArray();
            Preparation? next = null;
            for (int i = 0; i < candidates.Length; i++)
            {
                var (manifest, dir) = candidates[i];
                var current = next;
                next = null;
                if (!manifest.Depends.All(d => Dependency(d) is not null)) continue;
                if (preload && i + 1 < candidates.Length)
                {
                    var following = candidates[i + 1];
                    if (following.Manifest.Preload && following.Manifest.Depends.All(d => Dependency(d) is not null))
                        next = PreloadBinary(following.Manifest, following.Folder);
                }
                waiting.Remove(manifest.Id);
                progress |= Load(manifest, dir, pending: current, following: next, notifications: notifications);
            }
        }
        foreach (var (id, (manifest, _)) in waiting)
        {
            var missing = manifest.Depends.Where(d => Dependency(d) is null).ToList();
            Fail(id, $"needs {string.Join(", ", missing.Select(d => _off.Contains(d) ? $"{d} (disabled)" : _failed.ContainsKey(d) || waiting.ContainsKey(d) ? $"{d} (not loaded)" : $"{d} (no such mod)"))}");
        }
    }

    // A module or mod with a project is built by it; only a folder of loose files is compiled here.
    static bool HasProject(string dir) => Directory.Exists(dir)
        && (Directory.GetFiles(dir, "*.csproj").Length > 0
            || (Directory.Exists(Path.Combine(dir, "Server")) && Directory.GetFiles(Path.Combine(dir, "Server"), "*.csproj").Length > 0));

    // What a mod is made of, stored as immutable disk copies in its ModLoadContext.CopyDirectory (no retained byte[]s).
    sealed record Images(IReadOnlyList<(string DllPath, string? PdbPath)> Assemblies, string? ScriptDllPath);

    static ImmutableArray<Func<string, bool>> _dataModProbes = [];

    /// <summary>Registers a probe that identifies data-only mod folders (mods without assemblies or scripts whose content
    /// is loaded by a module hook). Disposing the returned handle unregisters the probe.</summary>
    public static IDisposable RegisterDataModProbe(Func<string, bool> probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ImmutableInterlocked.Update(ref _dataModProbes, p => p.Add(probe));
        return new DataModProbeHandle(probe);
    }

    static bool HasDataModContent(string dir)
    {
        // A mod of areas or game files only: the servers read them at start (ModAreas, GamePack).
        if (Directory.Exists(Path.Combine(dir, "files")) || GameServer.Core.Accounts.ModAreas.Read([dir]).Count > 0) return true;
        foreach (var probe in _dataModProbes)
            if (probe(dir)) return true;
        return false;
    }

    sealed class DataModProbeHandle(Func<string, bool> probe) : IDisposable
    {
        Func<string, bool>? _probe = probe;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _probe, null) is { } target)
                ImmutableInterlocked.Update(ref _dataModProbes, p => p.Remove(target));
        }
    }

    Images ReadImages(ModManifest manifest, string dir, ModLoadContext context)
    {
        if (leagues) return ReadLeagueImages(manifest, dir, context);
        string path = Path.Combine(dir, manifest.Assembly);
        string[] scripts = modules && HasProject(dir) ? [] : ModScripts.Sources(dir);
        if (!File.Exists(path) && scripts.Length == 0)
        {
            if (!modules && HasDataModContent(dir)) return new([], null);
            throw new FileNotFoundException($"no {manifest.Assembly} in the {Noun}'s folder (built yet?)");
        }
        List<(string DllPath, string? PdbPath)> assemblies = [];
        if (File.Exists(path)) assemblies.Add(context.CopyBinary(path));
        if (scripts.Length == 0) return new(assemblies, null);
        var copiedScript = ModScripts.LoadOrCompile(manifest.Id, scripts, ScriptReferencePaths(manifest, dir), context);
        assemblies.Add(copiedScript);
        return new(assemblies, copiedScript.DllPath);
    }

    // A league's Source/ compiles into its Binaries/ (reused when unchanged without initializing Roslyn);
    // with no Source, its Binaries/ are what it is.
    Images ReadLeagueImages(ModManifest manifest, string dir, ModLoadContext context)
    {
        string source = Path.Combine(dir, "Source"), binaries = Path.Combine(dir, "Binaries"), dll = Path.Combine(binaries, "league.dll"), pdb = Path.ChangeExtension(dll, ".pdb");
        string[] scripts = Directory.Exists(source) ? ModScripts.Sources(source) : [];
        if (scripts.Length > 0)
        {
            string assemblyId = manifest.Id.Replace(' ', '_');
            string cacheFile = Path.Combine(binaries, "league.cache");
            var sources = ModScripts.ReadSources(scripts);
            string fingerprint = ModScripts.Fingerprint(assemblyId, sources, []);
            if (File.Exists(dll) && File.Exists(cacheFile))
            {
                try
                {
                    if (string.Equals(File.ReadAllText(cacheFile).Trim(), fingerprint, StringComparison.Ordinal))
                    {
                        if (!ModScripts.HasValidPeMetadata(dll))
                            throw new BadImageFormatException("Cached league assembly has no valid PE metadata.");
                        var cached = context.CopyBinary(dll, File.Exists(pdb) ? pdb : null);
                        return new([cached], cached.DllPath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException) { }
            }
            var compiled = ModScripts.CompileFromSources(assemblyId, sources, []);
            try
            {
                Directory.CreateDirectory(binaries);
                ModScripts.WriteAtomic(pdb, compiled.Pdb);
                ModScripts.WriteAtomic(dll, compiled.Dll);
                ModScripts.WriteAtomic(cacheFile, System.Text.Encoding.UTF8.GetBytes(fingerprint));
                var copied = context.CopyBinary(dll, pdb);
                return new([copied], copied.DllPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                string fallbackDll = context.CopyImage(compiled.Dll, compiled.Pdb);
                string fallbackPdb = Path.ChangeExtension(fallbackDll, ".pdb");
                return new([(fallbackDll, File.Exists(fallbackPdb) ? fallbackPdb : null)], fallbackDll);
            }
        }
        if (!File.Exists(dll)) throw new FileNotFoundException($"no Source or Binaries in the league's folder");
        return new([context.CopyBinary(dll, File.Exists(pdb) ? pdb : null)], null);
    }

    sealed record Preloaded(Images Images, List<Assembly> Assemblies, (int Methods, TimeSpan Took)? Compiled);

    ModLoadContext NewContext(ModManifest manifest, string dir) => new(manifest.Id, Path.GetFullPath(dir),
        [.. manifest.Depends.Select(d => Dependency(d)?.Context).OfType<ModLoadContext>()]);

    Preparation PreloadBinary(ModManifest manifest, string dir)
    {
        var context = NewContext(manifest, dir);
        var copy = Task.Run<Images?>(() =>
        {
            if (!HasProject(dir) && ModScripts.Sources(dir).Length != 0) return null;
            string path = Path.Combine(dir, manifest.Assembly);
            if (!File.Exists(path)) return null;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var pe = new PEReader(stream, PEStreamOptions.LeaveOpen))
            {
                // PrepareMethod can execute a module initializer. Leave global methods to the ordered loader.
                if (pe.GetMetadataReader().GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(1)).GetMethods().Count != 0) return null;
            }
            var copied = context.CopyBinary(path);
            return new Images([copied], null);
        });
        return new(context, copy);
    }

    sealed class Preparation(ModLoadContext context, Task<Images?> copy)
    {
        public ModLoadContext Context => context;
        Task<Preloaded?>? warmup;

        // Only the host thread starts or joins a preparation. Any failure reaches the normal Load for its owner.
        public Task<Preloaded?> StartWarmup() => warmup ??= Warm();

        async Task<Preloaded?> Warm()
        {
            // Keep assembly binding and resolver callbacks on the host thread, including on a slow file copy.
            if (copy.GetAwaiter().GetResult() is not { Assemblies: [var file] } images) return null;
            var assembly = context.LoadFromAssemblyPath(file.DllPath);
            var binary = new Preloaded(images, [assembly], null);
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                try
                {
                    if (AssemblyLoadContext.GetLoadContext(context.LoadFromAssemblyName(reference)) == context) return binary;
                }
                catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
                {
                    return binary; // Private and optional dependencies use the ordinary warmup at registration.
                }
            }
            var compiled = await Task.Run(() => ModLoadContext.Precompile(binary.Assemblies)).ConfigureAwait(false);
            return binary with { Compiled = compiled };
        }
    }

    bool Load(ModManifest manifest, string dir, Images? images = null, Preparation? pending = null, Preparation? following = null, List<Action>? notifications = null, ModLoadContext? existingContext = null)
    {
        string id = manifest.Id;
        var context = pending?.Context ?? existingContext ?? NewContext(manifest, dir);
        var mod = new LoadedMod(manifest, Path.GetFullPath(dir), context);
        ImmutableInterlocked.Update(ref _hosts, h => h.Add(this));
        ImmutableInterlocked.Update(ref _running, r => r.SetItem(id, RankFor(manifest)));
        bool anyAssemblyLoaded = false;
        try
        {
            var preloaded = pending?.StartWarmup().GetAwaiter().GetResult();
            Images loadedImages;
            List<Assembly> assemblies;
            if (preloaded is not null)
            {
                loadedImages = preloaded.Images;
                assemblies = preloaded.Assemblies;
                anyAssemblyLoaded = assemblies.Count > 0;
            }
            else if (images is not null)
            {
                if (existingContext is not null)
                {
                    loadedImages = images;
                }
                else
                {
                    var copiedAssemblies = new List<(string DllPath, string? PdbPath)>(images.Assemblies.Count);
                    string? copiedScript = null;
                    foreach (var (dllPath, pdbPath) in images.Assemblies)
                    {
                        var copied = context.CopyBinary(dllPath, pdbPath);
                        copiedAssemblies.Add(copied);
                        if (images.ScriptDllPath is not null && string.Equals(dllPath, images.ScriptDllPath, StringComparison.Ordinal))
                            copiedScript = copied.DllPath;
                    }
                    loadedImages = new Images(copiedAssemblies, copiedScript);
                }
                assemblies = new List<Assembly>(loadedImages.Assemblies.Count);
                foreach (var a in loadedImages.Assemblies)
                {
                    assemblies.Add(context.LoadFromAssemblyPath(a.DllPath));
                    anyAssemblyLoaded = true;
                }
            }
            else
            {
                loadedImages = ReadImages(manifest, mod.Folder, context);
                assemblies = new List<Assembly>(loadedImages.Assemblies.Count);
                foreach (var a in loadedImages.Assemblies)
                {
                    assemblies.Add(context.LoadFromAssemblyPath(a.DllPath));
                    anyAssemblyLoaded = true;
                }
            }
            mod.Images = loadedImages;
            mod.ScriptDllPath = loadedImages.ScriptDllPath;
            var (methods, took) = preloaded?.Compiled ?? ModLoadContext.Precompile(assemblies);
            log($"{Tag} {id}: {methods} methods compiled in {took.TotalMilliseconds:0} ms");
            _ = following?.StartWarmup();
            // A mod's entry class may be a module's: a module that became a mod keeps its sources. Not a league's code, which is
            // the leagues' host's.
            var entries = assemblies.SelectMany(a => a.GetExportedTypes())
                .Where(t => (leagues ? typeof(League).IsAssignableFrom(t) : modules ? typeof(IModule).IsAssignableFrom(t)
                    : typeof(IMod).IsAssignableFrom(t) || (typeof(IModule).IsAssignableFrom(t) && !typeof(League).IsAssignableFrom(t)))
                    && t is { IsClass: true, IsAbstract: false }).ToList();
            if (entries.Count == 0 && (modules || leagues || !HasDataModContent(mod.Folder)))
                throw new InvalidOperationException($"{(mod.Images.ScriptDllPath is not null ? "the scripts have" : manifest.Assembly + " has")} no public class that implements {(modules ? nameof(IModule) : nameof(IMod))}");
            var api = new Context(this, mod);
            foreach (var type in entries)
            {
                var entry = Activator.CreateInstance(type)!;
                if (entry is League code) ServerLeagues.SetCode(id, code);
                mod.Entries.Add(entry);
                if (entry is IModule module) module.Load(api); else ((IMod)entry).Load(api);
            }
        }
        catch (Exception ex)
        {
            if (!anyAssemblyLoaded) context.ReleaseUnusedCopy();
            ImmutableInterlocked.Update(ref _running, r => r.Remove(id));
            mod.Unloaded = true;
            mod.Lifetime.Stop(error => Failed(mod, "Stop", error));
            Remove(mod, notifyUnloaded: false);
            foreach (var disposable in mod.Entries.OfType<IDisposable>()) Guard(mod, "Dispose", disposable.Dispose, allowUnloaded: true);
            mod.Entries.Clear();
            if (ex is TypeInitializationException or System.Reflection.TargetInvocationException && ex.InnerException is { } inner) ex = inner;
            Fail(id, ex is IOException and not FileNotFoundException ? $"busy: {ex.Message}"
                : ex is ModScripts.CompileException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
        int rank = RankFor(manifest);
        _loaded[id] = mod;
        _failed.Remove(id);
        if (!modules && !leagues)
        {
            ImmutableInterlocked.Update(ref _loadedContent, c => c.SetItem(id, new(id, mod.Folder, rank)));
            string modFolder = mod.Folder;
            Queue(notifications, () => GameEvents.RunModLoaded(id, modFolder, rank));
        }
        Tell($"{Tag} loaded {id} {manifest.Version} ({manifest.Kind.ToString().ToLowerInvariant()}, {GameEventOwners.Count(id)} hook(s))");
        return true;
    }

    // The folders that may hold one: in a host of modules, at any depth (Modules/Core/NPC/vendors/). A folder that holds a module's
    // manifest is that module, and is not looked into; a module's id is its folder's name.
    IEnumerable<string> Dirs()
    {
        foreach (string root in Roots)
        {
            if (!Directory.Exists(root)) continue;
            if (!modules || leagues)
            {
                foreach (string dir in Directory.GetDirectories(root)) yield return dir;
                continue;
            }
            var folders = new Stack<string>(Directory.GetDirectories(root));
            while (folders.TryPop(out string? dir))
            {
                if (File.Exists(Path.Combine(dir, Manifest)) || ModScripts.Sources(dir).Length > 0) { yield return dir; continue; }
                foreach (string inside in Directory.GetDirectories(dir))
                    if (Path.GetFileName(inside) is not ("bin" or "obj")) folders.Push(inside);
            }
        }
    }

    string? DirOf(string id) => Dirs().FirstOrDefault(d => Path.GetFileName(d) == id);

    bool IsMod(string dir) => File.Exists(Path.Combine(dir, Manifest)) || (Directory.Exists(dir) && ModScripts.Sources(dir).Length > 0);

    // What a mod's scripts compile against, beyond the framework: its folder's assemblies and its dependencies'.
    List<string> ScriptReferencePaths(ModManifest manifest, string folder)
    {
        var paths = new List<string>();
        var localDlls = Directory.GetFiles(folder, "*.dll");
        Array.Sort(localDlls, StringComparer.Ordinal);
        paths.AddRange(localDlls);
        foreach (string dependency in manifest.Depends)
        {
            if (Dependency(dependency) is not { } loaded) continue;
            if (loaded.Images is { } depImages)
            {
                foreach (var (dllPath, _) in depImages.Assemblies)
                    if (File.Exists(dllPath)) paths.Add(dllPath);
            }
            else
            {
                string path = Path.Combine(loaded.Folder, loaded.Manifest.Assembly);
                if (File.Exists(path)) paths.Add(path);
                if (loaded.ScriptDllPath is { } scriptPath && File.Exists(scriptPath)) paths.Add(scriptPath);
            }
        }
        return paths;
    }

    void Unload(string id, List<Action>? notifications = null)
    {
        if (!_loaded.Remove(id, out var mod)) return;
        ImmutableInterlocked.Update(ref _running, r => r.Remove(id));
        ImmutableInterlocked.Update(ref _loadedContent, c => c.Remove(id));
        mod.Unloaded = true;
        mod.Lifetime.Stop(error => Failed(mod, "Stop", error));
        Remove(mod, notifyUnloaded: true, notifications);
        foreach (var disposable in mod.Entries.OfType<IDisposable>())
            Guard(mod, "Dispose", disposable.Dispose, allowUnloaded: true);
        mod.Entries.Clear();
        Tell($"{Tag} unloaded {id}");
    }

    void Remove(LoadedMod mod, bool notifyUnloaded = true, List<Action>? notifications = null)
    {
        // What it subscribed to and the server switches it set, whether or not it kept the handles.
        int rank = RankFor(mod.Manifest);
        string id = mod.Manifest.Id;
        GameEventOwners.Release(id, rank);
        if (notifyUnloaded && !modules && !leagues)
            Queue(notifications, () => GameEvents.RunModUnloaded(id, rank));
        if (mod.ProvidesRules) ServerLeagues.RemoveRules(id);
        if (leagues) ServerLeagues.RemoveCode(id);
        Program.ForgetCommands();
    }

    static void Queue(List<Action>? notifications, Action action)
    {
        if (notifications is not null) notifications.Add(action);
        else action();
    }

    static void Notify(List<Action>? notifications)
    {
        if (notifications is null) return;
        foreach (var notify in notifications) notify();
    }

    void Fail(string id, string error)
    {
        if (_failed.TryGetValue(id, out string? last) && last == error) return;
        _failed[id] = error;
        if (!error.StartsWith("busy:", StringComparison.Ordinal)) Tell($"{Tag} {id} not loaded: {error}");
    }

    void Write(string line) => log(line);

    void Tell(string line)
    {
        log(line);
        Changed?.Invoke(line);
    }

    // The mod and every loaded mod that depends on it, directly or not.
    List<string> Dependents(string id)
    {
        var all = new List<string> { id };
        for (int i = 0; i < all.Count; i++)
            foreach (var m in _loaded.Values)
                if (m.Manifest.Depends.Contains(all[i]) && !all.Contains(m.Manifest.Id)) all.Add(m.Manifest.Id);
        return all;
    }

    // Dependents before the mods they depend on.
    List<string> UnloadOrder(List<string> ids)
    {
        var order = new List<string>();
        void Visit(string id)
        {
            if (order.Contains(id)) return;
            foreach (var m in _loaded.Values)
                if (ids.Contains(m.Manifest.Id) && m.Manifest.Depends.Contains(id)) Visit(m.Manifest.Id);
            order.Add(id);
        }
        foreach (string id in ids) Visit(id);
        return order;
    }

    /// <summary>Reads a <c>mod.json</c>: <c>{"id", "version", "kind", "depends", "assembly", "enabled", "leagues"}</c>, all optional;
    /// the id, when given, must be the folder's name.</summary>
    public static ModManifest ReadManifest(string folderName, string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("not a JSON object");
        string? Text(string name) => doc.RootElement.EnumerateObject()
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: not JsonValueKind.Undefined } p
            ? p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : throw new FormatException($"\"{name}\" is not a string")
            : null;
        string id = Text("id") ?? folderName;
        if (!id.Equals(folderName, StringComparison.Ordinal)) throw new FormatException($"id \"{id}\" is not the folder's name \"{folderName}\"");
        string kindText = Text("kind") ?? nameof(ModKind.Feature);
        if (!Enum.TryParse<ModKind>(kindText, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            throw new FormatException($"kind \"{kindText}\" is not feature or script");
        var depends = new List<string>();
        if (doc.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals("depends", StringComparison.OrdinalIgnoreCase)) is
            { Value.ValueKind: not JsonValueKind.Undefined } d)
        {
            if (d.Value.ValueKind != JsonValueKind.Array) throw new FormatException("\"depends\" is not a list of ids");
            foreach (var e in d.Value.EnumerateArray())
                depends.Add(e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new FormatException("\"depends\" is not a list of ids"));
        }
        if (depends.Contains(id)) throw new FormatException("a mod cannot depend on itself");
        bool Flag(string name, bool fallback) => doc.RootElement.EnumerateObject()
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value.ValueKind switch
            {
                JsonValueKind.Undefined => fallback,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new FormatException($"\"{name}\" is not true or false"),
            };
        bool listed = (Text("leagues") ?? "all") switch
        {
            "all" => false,
            "listed" => true,
            var other => throw new FormatException($"\"leagues\" is \"{other}\", not \"all\" or \"listed\""),
        };
        return new ModManifest(id, Text("version") ?? "0", kind, depends, Text("assembly") ?? id + ".dll", Flag("enabled", true))
            { Listed = listed, Preload = Flag("preload", false) };
    }

    sealed class LoadedMod(ModManifest manifest, string folder, ModLoadContext? context)
    {
        public ModManifest Manifest { get; } = manifest;
        public ModuleLifetime Lifetime { get; } = new(manifest.Id);
        public string Folder { get; } = folder;
        /// <summary>Null for a built-in.</summary>
        public ModLoadContext? Context { get; } = context;
        public List<object> Entries { get; } = [];
        public bool ProvidesRules;
        /// <summary>The compiled scripts' immutable copy path, for the scripts of the mods that depend on this one.</summary>
        public string? ScriptDllPath;
        /// <summary>The immutable disk copy paths it was loaded from, to go back to when a module's new build does not load.</summary>
        public Images? Images;
        public volatile bool Unloaded;
    }

    // What a mod's Load gets: who it is, its files, settings and log. What it hooks into is GameEvents, with its id as the owner.
    sealed class Context(ModHost host, LoadedMod mod) : IModuleContext
    {
        public ModManifest Manifest => mod.Manifest;
        public IModuleLifetime Lifetime => mod.Lifetime;
        public string Folder => mod.Folder;
        public void Log(string message) => host.Write($"{host.Tag} {mod.Manifest.Id}: {message}");

        public void ProvideLeagueRules(Func<LeagueRules> rules)
        {
            if (!host.IsHostOfModules && !mod.Manifest.Listed)
                throw new InvalidOperationException("only a module, or a mod of the leagues that list it (mod.json \"leagues\": \"listed\"), gives a league rules");
            lock (host._gate)
            {
                if (mod.Unloaded) throw new InvalidOperationException($"mod {mod.Manifest.Id} is unloaded");
                mod.ProvidesRules = true;
                if (host.IsHostOfModules) ServerLeagues.AddRules(mod.Manifest.Id, rules);
                else ServerLeagues.AddOutsideRules(mod.Manifest.Id, rules);
            }
        }

        string ValuesPath => Path.Combine(host.SettingsFolder, mod.Manifest.Id + ".json");

        ModSettings.Schema Schema()
        {
            string path = Path.Combine(mod.Folder, ModSettings.FileName);
            if (!File.Exists(path)) throw new FormatException($"no {ModSettings.FileName} in the {host.Noun}'s folder");
            try { return ModSettings.Parse(File.ReadAllText(path), host.GameValues); }
            catch (FormatException e) { throw new FormatException($"{ModSettings.FileName}: {e.Message}"); }
        }

        public T Settings<T>()
        {
            var schema = Schema();
            string? values = File.Exists(ValuesPath) ? File.ReadAllText(ValuesPath) : null;
            return ModSettings.Bound<T>(ModSettings.Merge(schema, values, Log, host.GameValues));
        }

        public void SaveSettings<T>(T settings)
        {
            string json = ModSettings.Saved(Schema(), settings, File.Exists(ValuesPath) ? File.ReadAllText(ValuesPath) : null, host.GameValues);
            Directory.CreateDirectory(host.SettingsFolder);
            File.WriteAllText(ValuesPath + ".tmp", json);
            File.Move(ValuesPath + ".tmp", ValuesPath, overwrite: true);
        }
    }
}
