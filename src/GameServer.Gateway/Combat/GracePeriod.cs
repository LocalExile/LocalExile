using GameServer.Core.Protocol.Instance;

/// <summary>Per-entry protection. Never saved; the deadline uses the connection's game clock.</summary>
public sealed class GracePeriod
{
    public const ushort BuffRow = 6; // BuffDefinitions: grace_period; BuffVisuals 8 (invulnerability.dds).

    /// <summary>The current entry-protection duration; the system setting may change it without a restart.</summary>
    public static int Seconds => SystemSettings.Default.GracePeriodSeconds;

    /// <summary>The resurrect-protection duration: the official's measured 20 s after reviving at a checkpoint.</summary>
    public const int ResurrectSeconds = 20;
    readonly Lock _lock = new();
    ushort? _buff;
    bool _protecting;
    double _until;
    (int X, int Y) _origin;

    public ushort? CurrentBuff { get { lock (_lock) return _buff; } }

    public bool Start(double now, (int X, int Y) origin, ushort buff, bool town, bool hideout)
    {
        lock (_lock)
        {
            int seconds = Seconds;
            _buff = town || seconds <= 0 ? null : buff;
            _protecting = _buff is not null;
            _origin = origin;
            _until = now + seconds;
            return _buff is not null;
        }
    }

    /// <summary>Like <see cref="Start"/> but for a resurrect, with the official 20 s instead of the entry seconds.</summary>
    public bool StartResurrect(double now, (int X, int Y) origin, ushort buff, bool town, bool hideout)
    {
        lock (_lock)
        {
            _buff = town || hideout ? null : buff;
            _protecting = _buff is not null;
            _origin = origin;
            _until = now + ResurrectSeconds;
            return _buff is not null;
        }
    }

    public bool Protects(double now, (int X, int Y) position)
    {
        lock (_lock)
        {
            _protecting &= now < _until && position == _origin;
            return _protecting;
        }
    }

    /// <summary>The entry moved the player to another cell after the protection started (the collision push-out, which
    /// needs the area's stationary objects and so runs after the monsters are spawned): the protection follows the player
    /// to where it stands, keeping the deadline it was given. A protection that already ended is not revived.</summary>
    public void Reanchor((int X, int Y) position)
    {
        lock (_lock)
        {
            if (_protecting) _origin = position;
        }
    }

    // Expired/moved buffs still need one remove packet, even though protection already stopped.
    public ushort? End(double now, (int X, int Y) position, bool action = false)
    {
        lock (_lock)
        {
            if (!action && _protecting && now < _until && position == _origin) return null;
            var buff = _buff;
            _buff = null;
            _protecting = false;
            return buff;
        }
    }

    public static Buff Buff(uint player) => new(BuffRow, player, U68: global::Buff.Seconds(Seconds));

    public static Buff BeginResurrectPacket(uint player) =>
        new(BuffRow, player, U68: global::Buff.Seconds(ResurrectSeconds));
}
