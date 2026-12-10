using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const double MaxEffectSeconds = 86_400; // 24 hours; prevents AreaDelayFrames long / TimeSpan overflow

    /// <summary>Plays the effect <paramref name="art"/> (an <c>.ao</c> path, a game one or one a client mod ships) at
    /// <paramref name="at"/> for every player in <paramref name="player"/>'s area, and removes it after
    /// <paramref name="seconds"/> of the area's time, also when <paramref name="player"/> has left by then. A player
    /// who enters the area meanwhile sees it too. A Core module reload drops the pending removal (as it drops every
    /// area timer); the effect then lasts until the area ends.
    /// <paramref name="playClip"/> starts the effect's first clip, which also fires its SoundEvents.</summary>
    /// <returns>The effect object's id (0 when no viewer is in the area; a client that dropped during the send does not have it).</returns>
    /// <exception cref="ArgumentException"><paramref name="art"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seconds"/> or <paramref name="scale"/> is not a
    /// positive number within range.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="player"/> is not in an area.</exception>
    public static async Task<uint> PlayEffect(Player player, string art, (int X, int Y) at, double seconds,
        float scale = 1, bool playClip = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(art);
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > MaxEffectSeconds)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, $"Expected a finite duration in (0, {MaxEffectSeconds}].");
        if (!float.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Expected a positive scale.");
        var instance = player.Instance ?? throw new InvalidOperationException("The player is not in an area.");
        var viewers = EffectViewers(player, instance).ToList();
        if (viewers.Count == 0) return 0;
        var area = player.Area;
        uint id = player.TakeObjectId();
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, art) { Scale = scale }.Blob());
        string log = $"effect 0x{id:x} {art} at ({at.X}, {at.Y}) for {seconds}s";
        try
        {
            // One send per unframed member; framed members share one area frame record once a framed peer accepts it.
            await ToEffectViewers(viewers, peer => SendWorldCreate(peer, id, () => create, log,
                awaitBirth: false, afterCreation: () => playClip
                    ? [InstanceProtocol.EnterWakeZone(id), InstanceProtocol.AnimationUpdate(id, 0, 0, 1)]
                    : [InstanceProtocol.EnterWakeZone(id)]));
        }
        finally
        {
            // Also when a send above threw, so the effect cannot stay up. The area's timer, not the caller's: it runs
            // on when the caller leaves, and the area's end drops it with the effect.
            SendAfter(player, seconds, async () =>
            {
                // First, so the area never replays the effect to the next player who enters, also when nobody is left
                // to send the removal to or a send below throws. The removals' own records are then no-ops.
                area.Objects.RecordDirect(id, InstanceProtocol.RemoveObject(id), AreaDelta.Kind.Remove, player);
                await ToEffectViewers(EffectViewers(player, instance), peer => SendEffectRemoval(peer, id, $"{log} removed"));
            });
        }
        return id;
    }

    // Area-wide effect send: clears any ambient Private/ViewOf scope, isolates per-viewer send failures, and only stops
    // iterating framed peers once a framed peer's world output actually admits the shared record.
    static async Task ToEffectViewers(IEnumerable<Player> viewers, Func<Player, Task<bool>> send)
    {
        var savedView = Program.ViewOf.Value;
        Program.ViewOf.Value = null;
        try
        {
            bool framedSent = false;
            foreach (var peer in viewers)
            {
                if (peer.Closed || peer.LeavingArea) continue;
                bool framed = InAreaFrame(peer);
                if (framed && (framedSent || peer.Connection.WorldOutput.Closed)) continue;
                try
                {
                    bool ok = await send(peer);
                    if (framed && ok) framedSent = true;
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            }
        }
        finally
        {
            Program.ViewOf.Value = savedView;
        }
    }

    static async Task<bool> SendEffectRemoval(Player peer, uint id, string log)
    {
        if (InAreaFrame(peer))
        {
            if (peer.Connection.WorldOutput.Closed) return false;
            var target = peer.Connection.WorldOutput.PublishedObject(id);
            bool entered = false;
            await SendWorldRemoval(peer, id, log, atGate: () => { entered = true; return InstanceProtocol.RemoveObject(id); });
            return entered && target.State == WorldObject.BirthState.Retired;
        }
        await SendWorldRemoval(peer, id, log);
        return true;
    }

    // The instance is the area: an SSF town's solo worlds each have their own InstanceState (so their own frames and
    // GameArea) and share only its presence, which PlayersExcept lists. The caster drops out once they left, so the
    // removal goes to whoever is still in the area.
    internal static IEnumerable<Player> EffectViewers(Player player, InstanceState instance) =>
        instance.PlayersExcept(player.Id).Prepend(player).Distinct()
            .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance)
                && p.Connection.PlayerSent);
}
