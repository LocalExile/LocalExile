/// <summary>
/// One continuous lifetime of a physical gem source on this connection. A local lease can observe a shared marker owned
/// by the character's actual <see cref="PlayerInventories"/>. Every local access is made under
/// <see cref="Player.Monsters"/>. A retired lifetime is irrevocable; a later source with the same key gets a new one.
/// </summary>
public sealed class GemSourceLifetimes
{
    static long GrantRevision => GameEvents.SkillGrants.Revision + GameEvents.GrantedSkills.Revision;

    /// <summary>The physical lifetimes shared by every connection using one loaded inventory. Socket mutations and owner
    /// replacement retire markers here; dictionary access uses only this short lock and never a connection's Monsters.</summary>
    public sealed class SourceStore
    {
        readonly Dictionary<GemSkillIds.Gem, SourceMarker> _current = [];
        readonly Dictionary<(string Namespace, ushort Skill), ActivationOwner> _writers = [];
        readonly Lock _lock = new();
        bool _retired;
        long _revision = GrantRevision;

        void PruneRevoked()
        {
            long revision = GrantRevision;
            if (_revision == revision) return;
            _revision = revision;
            foreach (var pair in _current.Where(p => p.Value.Key.Revoked).ToArray()) _current.Remove(pair.Key);
            foreach (var pair in _writers.Where(p => p.Value.Marker.Retired).ToArray()) _writers.Remove(pair.Key);
        }

        public readonly record struct ActivationOwner(SourceMarker Marker, Guid Owner);

        public bool Retired => Volatile.Read(ref _retired);

        public SourceMarker? Capture(GemSkillIds.Gem key)
        {
            lock (_lock)
            {
                PruneRevoked();
                if (_retired || key.Revoked) return null;
                if (_current.GetValueOrDefault(key) is { Retired: false } current) return current;
                _current[key] = current = new(key, this);
                return current;
            }
        }

        public void RetireSocket(uint host, int socket)
        {
            lock (_lock)
            {
                if (_retired) return;
                var retiring = _current.Where(pair =>
                    pair.Key.Source == GemSkillIds.SourceKind.SocketedGem
                    && pair.Key.Host == host && pair.Key.Socket == socket).Select(pair => pair.Value).ToArray();
                foreach (var marker in retiring)
                {
                    _current.Remove(marker.Key);
                    marker.Retire();
                }
                foreach (var entry in _writers.Where(pair => retiring.Contains(pair.Value.Marker)).ToArray())
                    _writers.Remove(entry.Key);
            }
        }

        /// <summary>Makes <paramref name="owner"/> the connection that owns this saved source's current activation.</summary>
        public bool ClaimActivation(string saveNamespace, ushort skill, SourceMarker marker, Guid owner)
        {
            lock (_lock)
            {
                if (_retired || !ReferenceEquals(marker.Owner, this) || marker.Retired) return false;
                _writers[(saveNamespace, skill)] = new(marker, owner);
                return true;
            }
        }

        /// <summary>The current activation writer, without constructing an inventory or entering a Saves transaction.</summary>
        public ActivationOwner? ActivationWriter(string saveNamespace, ushort skill)
        {
            lock (_lock)
            {
                PruneRevoked();
                if (_retired) return null;
                var key = (saveNamespace, skill);
                if (!_writers.TryGetValue(key, out var writer)) return null;
                if (!writer.Marker.Retired) return writer;
                _writers.Remove(key);
                return null;
            }
        }

        public void RetireOwner()
        {
            lock (_lock)
            {
                if (_retired) return;
                Volatile.Write(ref _retired, true);
                var retiring = _current.Values.ToArray();
                foreach (var marker in retiring) marker.Retire();
                _current.Clear();
                _writers.Clear();
            }
        }
    }

    public sealed class SourceMarker(GemSkillIds.Gem key, SourceStore owner)
    {
        public GemSkillIds.Gem Key { get; } = key;
        public SourceStore Owner { get; } = owner;
        bool _retired;
        public bool Retired => Volatile.Read(ref _retired) || Owner.Retired || Key.Revoked;
        public void Retire() => Volatile.Write(ref _retired, true);
    }

    public sealed class SourceLifetime(GemSkillIds.Gem key, SourceMarker? parent = null, bool retired = false)
    {
        public GemSkillIds.Gem Key { get; } = key;
        public SourceMarker? Parent { get; } = parent;
        bool _retired = retired;
        public bool Retired => Volatile.Read(ref _retired) || Parent is { Retired: true } || Key.Revoked;

        public void Retire() => Volatile.Write(ref _retired, true);
    }

    readonly Dictionary<GemSkillIds.Gem, SourceLifetime> _current = [];

    long _revision = GrantRevision;

    public void PruneRevoked()
    {
        long revision = GrantRevision;
        if (_revision == revision) return;
        _revision = revision;
        foreach (var pair in _current.Where(p => p.Value.Key.Revoked).ToArray()) _current.Remove(pair.Key);
    }

    public SourceLifetime Capture(GemSkillIds.Gem key)
    {
        PruneRevoked();
        if (key.Revoked) return CaptureRetired(key);
        if (_current.GetValueOrDefault(key) is not { Retired: false } current)
            _current[key] = current = new(key);
        return current;
    }

    public SourceLifetime Capture(GemSkillIds.Gem key, SourceMarker parent)
    {
        PruneRevoked();
        if (key.Revoked || parent.Retired) return CaptureRetired(key);
        if (parent.Key != key || parent.Key.GrantRegistration != key.GrantRegistration) throw new ArgumentException("the shared marker belongs to another gem source", nameof(parent));
        if (_current.GetValueOrDefault(key) is { Retired: false } current
            && ReferenceEquals(current.Parent, parent))
            return current;
        return _current[key] = new(key, parent);
    }

    public SourceLifetime CaptureRetired(GemSkillIds.Gem key) => new(key, retired: true);

    public SourceLifetime? Current(GemSkillIds.Gem key)
    {
        PruneRevoked();
        return key.Revoked ? null : _current.GetValueOrDefault(key);
    }

    public bool IsCurrent(SourceLifetime lifetime) =>
        Current(lifetime.Key) is { } current && !lifetime.Retired
        && ReferenceEquals(current, lifetime);

    public void Retire(GemSkillIds.Gem key)
    {
        if (!key.Revoked && _current.Remove(key, out var lifetime)) lifetime.Retire();
    }
}

public sealed partial class Player
{
    /// <summary>The connection's current physical gem-source lifetimes, under <see cref="Monsters"/>.</summary>
    public readonly GemSourceLifetimes GemSourceLifetimes = new();
}
