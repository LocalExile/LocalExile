using System.Text.Json;

public sealed partial class AnimationContacts
{
    public sealed record ClipContacts(int LengthMs, int[] ContactsMs, float[][]? Positions = null,
        Dictionary<string, int[]>? Events = null, uint? Index = null, int? CancelMs = null);
    public sealed record ClipView(string Source, int BeginMs = 0, int? EndMs = null);
    public sealed record ActionEntry(string? Animation = null, string? Alias = null, double? BudgetSeconds = null);
    public sealed record RigContacts(Dictionary<string, ClipContacts>? Clips = null,
        Dictionary<string, ClipView>? Views = null,
        Dictionary<string, Dictionary<string, ActionEntry[]>>? Actions = null,
        Dictionary<string, double[][]>? MeleeWindows = null);
    public sealed record Overlay(int SchemaVersion, Dictionary<string, RigContacts> Rigs);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    static readonly GameEvent<Func<Overlay>> overlays = new();
    sealed record Snapshot(long Revision, Overlay? Merged, Dictionary<string, ActorAnimations> Actors);
    volatile Snapshot? snapshot;
    readonly Lock overlayGate = new();

    public static IDisposable RegisterClipContacts(string owner, string animatedObject, string clip,
        ClipContacts contacts, double[][]? meleeWindows = null) =>
        RegisterOverlay(owner, new(1, new()
        {
            [animatedObject] = new(new() { [clip] = contacts },
                MeleeWindows: meleeWindows is null ? null : new() { [clip] = meleeWindows })
        }));

    public static IDisposable RegisterOverlay(string owner, Overlay overlay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        // Freeze all nested arrays before publishing. Runtime edits and disk imports have the same validation.
        var owned = ReadOverlay(JsonSerializer.Serialize(overlay, Json));
        return GameEventOwners.Own(owner, overlays.Add(owner, () => owned));
    }

    internal static Overlay ReadOverlay(string json)
    {
        Overlay? overlay;
        try { overlay = JsonSerializer.Deserialize<Overlay>(json, Json); }
        catch (JsonException ex) { throw new InvalidDataException("Malformed animation-contacts.json", ex); }
        if (overlay is not { SchemaVersion: 1, Rigs: not null })
            throw new InvalidDataException("animation-contacts.json requires schemaVersion 1 and rigs");
        foreach (var (ao, rig) in overlay.Rigs)
        {
            if (string.IsNullOrWhiteSpace(ao) || rig is null) throw new InvalidDataException("Missing animation rig");
            foreach (var (name, clip) in rig.Clips ?? [])
            {
                if (clip is not { LengthMs: > 0, ContactsMs: not null } || string.IsNullOrWhiteSpace(name)
                    || clip.ContactsMs.Any(ms => ms < 0 || ms > clip.LengthMs)
                    || !clip.ContactsMs.SequenceEqual(clip.ContactsMs.Order())
                    || clip.Positions?.Any(p => p is not { Length: 3 } || !p.All(float.IsFinite)) == true
                    || clip.Events?.Keys.Any(string.IsNullOrWhiteSpace) == true
                    || clip.Events?.Values.Any(times => times is null || times.Any(ms => ms < 0 || ms > clip.LengthMs)) == true
                    || clip.Events?.GetValueOrDefault("contact") is { } contacts && !contacts.SequenceEqual(clip.ContactsMs)
                    || clip.CancelMs is int cancel && clip.Events?.GetValueOrDefault("lock_cancelling") is { } locks
                        && !locks.SequenceEqual([cancel])
                    || clip.CancelMs < 0 || clip.CancelMs > clip.LengthMs)
                    throw new InvalidDataException($"Invalid clip {ao}/{name}");
            }
            foreach (var (name, windows) in rig.MeleeWindows ?? [])
                if (windows is null || windows.Any(w => w is not { Length: 2 } || !w.All(double.IsFinite) || w[0] < 0 || w[1] < w[0]))
                    throw new InvalidDataException($"Invalid melee windows {ao}/{name}");
            foreach (var (name, view) in rig.Views ?? [])
                if (string.IsNullOrWhiteSpace(name) || view is null || string.IsNullOrWhiteSpace(view.Source) || view.BeginMs < 0 || view.EndMs <= view.BeginMs)
                    throw new InvalidDataException($"Invalid view {ao}/{name}");
            foreach (var (stance, actions) in rig.Actions ?? [])
                if (string.IsNullOrWhiteSpace(stance) || actions is null || actions.Keys.Any(string.IsNullOrWhiteSpace)
                    || actions.Values.Any(entries => entries is not { Length: > 0 }
                    || entries.Any(e => e is null || e.BudgetSeconds is double budget && (!double.IsFinite(budget) || budget <= 0)
                        || string.IsNullOrWhiteSpace(e.Animation) == string.IsNullOrWhiteSpace(e.Alias))))
                    throw new InvalidDataException($"Invalid actions {ao}/{stance}");
        }
        return overlay;
    }

    // One copy per registration change, including for a catalogue already used by a live area.
    Dictionary<string, ActorAnimations> _byAo
    {
        get
        {
            var merged = MergedContentSnapshot.Current?.Animations;
            long revision = overlays.Revision;
            if (snapshot is { } cached && cached.Revision == revision && ReferenceEquals(cached.Merged, merged))
                return cached.Actors;
            lock (overlayGate)
            {
                merged = MergedContentSnapshot.Current?.Animations;
                revision = overlays.Revision;
                if (snapshot is { } current && current.Revision == revision && ReferenceEquals(current.Merged, merged))
                    return current.Actors;
                var result = new Dictionary<string, ActorAnimations>(stock, stock.Comparer);
                if (merged is not null) Apply(result, merged);
                foreach (var read in overlays.All) Apply(result, read());
                snapshot = new(revision, merged, result);
                return result;
            }
        }
    }

    static void Apply(Dictionary<string, ActorAnimations> actors, Overlay overlay)
    {
        foreach (var (ao, rig) in overlay.Rigs)
        {
            var old = actors.GetValueOrDefault(ao) ?? new([], [], [], [], ActTables.Empty);
            var act = new ActTables(new(old.Act.StanceParents), new(old.Act.Actions),
                new(old.Act.Views, StringComparer.OrdinalIgnoreCase), new(old.Act.MeleeWindows, StringComparer.OrdinalIgnoreCase));
            var actor = new ActorAnimations(new(old.Clips, StringComparer.OrdinalIgnoreCase),
                new(old.AllClips, StringComparer.OrdinalIgnoreCase), new(old.AttackPools), old.SkillClips, act);
            foreach (var (name, data) in rig.Clips ?? [])
            {
                var events = (data.Events ?? []).ToDictionary(e => e.Key, e => (IReadOnlyList<int>)e.Value.Order().ToArray());
                if (data.ContactsMs.Length > 0) events["contact"] = data.ContactsMs;
                if (data.CancelMs is int cancel) events["lock_cancelling"] = [cancel];
                var pos = data.Positions?.FirstOrDefault();
                uint index = data.Index ?? (actor.AllClips.TryGetValue(name, out var previous) ? previous.Index : uint.MaxValue);
                var clip = new AnimationClip(data.LengthMs, data.ContactsMs.FirstOrDefault(),
                    pos is null ? null : new(pos[0], pos[1], pos[2]), index, data.CancelMs.HasValue,
                    data.CancelMs, data.ContactsMs, events);
                actor.AllClips[name] = clip;
                if (data.ContactsMs.Length > 0) actor.Clips[name] = clip;
                else actor.Clips.Remove(name);
            }
            foreach (var (name, view) in rig.Views ?? []) act.Views[name] = (view.Source, view.BeginMs, view.EndMs);
            foreach (var (stance, actions) in rig.Actions ?? [])
            {
                act.StanceParents.TryAdd(stance, null);
                foreach (var (action, entries) in actions)
                    act.Actions[(stance, action)] = [.. entries.Select(e => new ActEntry(e.Animation, e.Alias, e.BudgetSeconds))];
            }
            foreach (var (name, windows) in rig.MeleeWindows ?? []) act.MeleeWindows[name] = [.. windows.OrderBy(w => w[0])];
            var updatedClips = rig.Clips is { Count: > 0 }
                ? new HashSet<string>(rig.Clips.Keys, StringComparer.OrdinalIgnoreCase) : null;
            foreach (var (stance, pool) in old.AttackPools)
                actor.AttackPools[stance] = [.. pool.Select(entry =>
                {
                    if (updatedClips?.Contains(entry.Source) != true || !actor.Clips.TryGetValue(entry.Source, out var clip))
                        return entry;
                    int length = entry.Animation == entry.Source ? clip.Length : entry.LengthMs;
                    int? contact = FirstEventMs(clip, "contact", entry.BeginMs, entry.BeginMs + length);
                    return contact is null ? entry : entry with { LengthMs = length, ContactMs = contact.Value,
                        CancelMs = FirstEventMs(clip, "lock_cancelling", entry.BeginMs, entry.BeginMs + length), Point = clip.Point };
                })];
            actors[ao] = actor;
        }
    }
}
