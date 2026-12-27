/// <summary>
/// The area's Stats phase: once a frame, every entity a change marked has its stat graph stepped (StatGraph.cs), once,
/// for the frame that follows; reads in between see the last step. A monster's marks name the layer that changed (its
/// mods, encounter, buff, curse or a temporary source) and its world lists it (MonsterTable.TakeMarked), so only marked
/// monsters are touched; one the phase has stepped is stepped only here (StatsByFrame). A player's stats the same way
/// (PlayerStatsCache.cs: StepPlayerStats), with the character panel published once a frame.
/// </summary>
public static partial class Game
{
    /// <summary>Takes the framework's stat-change hand-over (Player.StatsChanged) for this module's lifetime.</summary>
    public static void LoadStats(GameServer.Modding.IModuleContext module)
    {
        Action<Player, StatInput> mark = PlayerStatInputChanged;
        Player.StatsChanged = mark;
        module.Lifetime.Own(new StatsHandOver(mark));
    }
    sealed class StatsHandOver(Action<Player, StatInput> mark) : IDisposable
    {
        public void Dispose() { if (Player.StatsChanged == mark) Player.StatsChanged = null; }
    }

    static bool UnframedServerDrivenInArea(Player peer, GameArea area, Player[] framed) =>
        !peer.HasClient && InstancePresence.IsInGame(peer) && !peer.Connection.WorldOutput.Closed
        && ReferenceEquals(peer.Frames.Area, area) && Array.IndexOf(framed, peer) < 0;

    public static void StartStats(GameArea area, Player player, object source)
    {
        var monsters = player.Area.Monsters;
        var frames = player.Frames;
        var instance = player.Instance;
        area.Events.On<StatBuffsChanged>(e =>
        {
            var framed = frames.Players();
            for (int i = 0; i < framed.Length; i++)
                if (framed[i].Id == e.Entity.Value) PlayerStatBuffsChanged(framed[i]);
            var peers = instance.PlayersSnapshot;
            for (int i = 0; i < peers.Length; i++)
            {
                var peer = peers[i];
                if (peer.Id == e.Entity.Value && UnframedServerDrivenInArea(peer, area, framed))
                    PlayerStatBuffsChanged(peer);
            }
        }, source);
        Dictionary<uint, WeakReference<Player>>? unframed = null;
        area.Systems.Add("stats", AreaPhase.Stats, _ =>
        {
            // Players first, in the order they joined; then server-driven players in this area; then the monsters.
            var framed = frames.Players();
            // An unframed peer can leave without a connection teardown. Detach its subscription even if a
            // mod keeps the player alive. A peer joining the frames keeps its own observer.
            if (unframed is { Count: > 0 })
                foreach (var (id, weak) in unframed)
                {
                    if (weak.TryGetTarget(out var previous) && Array.IndexOf(framed, previous) < 0)
                    {
                        if (ReferenceEquals(instance.Player(id), previous) && !previous.Connection.WorldOutput.Closed
                            && ReferenceEquals(previous.Frames.Area, area)) continue;
                        area.Buffs.StopObservingRows(id, previous);
                    }
                    unframed.Remove(id);
                }
            for (int i = 0; i < framed.Length; i++) StepPlayerStats(framed[i]);
            var peers = instance.PlayersSnapshot;
            for (int i = 0; i < peers.Length; i++)
            {
                var peer = peers[i];
                if (!UnframedServerDrivenInArea(peer, area, framed)) continue;
                unframed ??= [];
                if (!unframed.TryGetValue(peer.Id, out var weak) || !weak.TryGetTarget(out var current)
                    || !ReferenceEquals(current, peer)) unframed[peer.Id] = new(peer);
                StepPlayerStats(peer, area);
            }
            foreach (var m in monsters.TakeMarked())
            {
                m.StatsByFrame = true;
                if (m.StatsDirty) m.RebuildStats();
            }
        }, source: source);
    }
}
