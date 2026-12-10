using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    /// <summary>Plays the effect <paramref name="art"/> (an <c>.ao</c> path, a game one or one a client mod ships) at
    /// <paramref name="at"/> for every player in <paramref name="player"/>'s area, and removes it after
    /// <paramref name="seconds"/> of the area's time, also when <paramref name="player"/> has left by then. A player
    /// who enters the area meanwhile sees it too. A Core module reload drops the pending removal (as it drops every
    /// area timer); the effect then lasts until the area ends.
    /// <paramref name="playClip"/> starts the effect's first clip, which also fires its SoundEvents.</summary>
    /// <returns>The effect object's id (a client that dropped during the send does not have it).</returns>
    /// <exception cref="ArgumentException"><paramref name="art"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seconds"/> or <paramref name="scale"/> is not a
    /// positive number.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="player"/> is not in an area.</exception>
    public static async Task<uint> PlayEffect(Player player, string art, (int X, int Y) at, double seconds,
        float scale = 1, bool playClip = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(art);
        if (!double.IsFinite(seconds) || seconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Expected a positive number of seconds.");
        if (!float.IsFinite(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "Expected a positive scale.");
        var instance = player.Instance ?? throw new InvalidOperationException("The player is not in an area.");
        var area = player.Area;
        uint id = player.TakeObjectId();
        byte[] create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            new EffectObject(at.X, at.Y, art) { Scale = scale }.Blob());
        string log = $"effect 0x{id:x} {art} at ({at.X}, {at.Y}) for {seconds}s";
        try
        {
            // One send per unframed member; framed members share one area frame record (SendToAreaMembers).
            await ToEffectViewers(player, instance, peer => SendWorldCreate(peer, id, () => create, log,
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
                await ToEffectViewers(player, instance, peer => SendWorldRemoval(peer, id, $"{log} removed"));
            });
        }
        return id;
    }

    // A member whose connection drops mid-send must not stop the others' send.
    static Task ToEffectViewers(Player player, InstanceState instance, Func<Player, Task> send) =>
        SendToAreaMembers(EffectViewers(player, instance), async peer =>
        {
            try { await send(peer); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });

    // The instance is the area: an SSF town's solo worlds each have their own InstanceState (so their own frames and
    // GameArea) and share only its presence, which PlayersExcept lists. The caster drops out once they left, so the
    // removal goes to whoever is still in the area.
    internal static IEnumerable<Player> EffectViewers(Player player, InstanceState instance) =>
        instance.PlayersExcept(player.Id).Prepend(player).Distinct()
            .Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance)
                && p.Connection.PlayerSent);
}
