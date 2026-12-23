using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // The overlay counts enemies still in the area, including those waiting to emerge, never friendly summons.
    public static bool MonsterLiving(SpawnedMonster m) => m.Hostile && !m.ExcludedFromRemaining && !m.Dead && m.Life > 0;

    public static int LivingMonstersLocked(Player player)
    {
        var area = player.Area;
        var roster = Roster(area);
        var held = HeldBackLocked(player);
        if (roster.HeldCount != held.Count)
        {
            roster.HeldCount = held.Count;
            roster.HeldLiving = held.Count(static s => !MapLabyrinthTotems.IsTotem(s.Variety));
        }
        if (ConvertedMonsters.TryGetValue(area, out var converted)) roster.Changed.UnionWith(converted);
        foreach (uint id in roster.Changed)
        {
            if (area.Monsters.TryGetValue(id, out var m) && MonsterLiving(m)) roster.Counted.Add(id);
            else roster.Counted.Remove(id);
            if (area.DormantMonsters.Count > 0)
            {
                if (area.DormantMonsters.TryGetValue(id, out var dormant) && MonsterLiving(dormant)) roster.DormantLiving.Add(id);
                else roster.DormantLiving.Remove(id);
            }
        }
        roster.Changed.Clear();
        return roster.Counted.Count + roster.DormantLiving.Count + roster.HeldLiving;
    }

    sealed class RemainingDelivery
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int Holds;
        public long PublishedFrame = -1;
        public int PublishedValue = -1;
    }
    static readonly RuleTable<object, RemainingDelivery> RemainingDeliveries = new();
    static RemainingDelivery RemainingOf(Player player) =>
        RemainingDeliveries.GetValue((object?)player.Instance ?? player, _ => new());

    // Population is shared by the instance. A second entrant cannot force a partial count while it is being built.
    public static IDisposable HoldMonstersRemaining(Player player)
    {
        var delivery = RemainingOf(player);
        delivery.Holds++;
        return new RemainingHold(delivery);
    }

    sealed class RemainingHold(RemainingDelivery delivery) : IDisposable
    {
        bool disposed;
        public void Dispose()
        {
            if (!disposed) { disposed = true; delivery.Holds--; }
        }
    }

    public static async Task SendRemainingMonsters(Player player, bool force = false)
    {
        var delivery = RemainingOf(player);
        // Concurrent deaths and arrivals share this gate, so an older snapshot cannot overwrite a newer count
        // and countdown messages stay strictly ordered ("5" before "4" before "0").
        List<Player>? cleared = null;
        int totalLiving = -1;
        await delivery.Gate.WaitAsync();
        try
        {
            int living;
            Player[] recipients;
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.Connection.PlayerSent
                || delivery.Holds > 0 || IsNonCombatHub(player)) return;
            totalLiving = LivingMonstersLocked(player);
            living = Math.Min(InstanceProtocol.MonstersRemainingMoreThan50, totalLiving);
            // The overlay saturates above fifty. Avoid constructing party snapshots repeatedly in
            // a burst once the requesting player has the current value. Keep the exact Atlas total.
            bool repeated = !force && delivery.PublishedFrame == player.Area.Frame
                && player.SentMonstersRemaining == living && delivery.PublishedValue == living;
            delivery.PublishedFrame = player.Area.Frame;
            delivery.PublishedValue = living;
            recipients = repeated ? [] : [player, .. (player.Instance?.Presence.PlayersExcept(player.Id) ?? [])
                .Where(p => !ReferenceEquals(p, player))];
            foreach (var recipient in recipients)
            {
                bool own = ReferenceEquals(recipient, player);
                if (!CurrentGameWork || recipient.Closed || recipient.LeavingArea || !recipient.Connection.PlayerSent
                    || !ReferenceEquals(recipient.Instance, player.Instance)
                    || (!(force && own) && recipient.SentMonstersRemaining == living)) continue;
                int previousLiving = recipient.SentMonstersRemaining;
                // Encryption mutates the bytes. Construct plaintext independently for every recipient.
                byte[] bytes = InstanceProtocol.MonstersRemaining(living);
                if (own)
                {
                    try { await Send(player, bytes, $"0x01a0 monsters remaining {living}"); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { continue; }
                }
                else if (recipient.Connection.Outbox is { } outbox)
                {
                    try { await outbox(bytes, null); }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { continue; }
                }
                else continue;
                recipient.SentMonstersRemaining = living;
                // Retail clear areas (e.g. Fetid Pool) count down automatically through 0 when their clear flag is unset.
                if (previousLiving > living && living is >= 0 and <= 5
                    && !recipient.Closed && !recipient.LeavingArea && recipient.Connection.PlayerSent
                    && QuestsOf(recipient).WatchesClear(recipient.Layout.Id)
                    && QuestsOf(recipient).OnCleared(recipient.Layout.Id, f => ClientHasQuestFlag(recipient, f))
                        .Any(f => !ClientHasQuestFlag(recipient, f)))
                {
                    byte[] msg = living == 1
                        ? InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                            InstanceProtocol.BackendErrorId.MonsterRemaining1)
                        : InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                            InstanceProtocol.BackendErrorId.MonstersRemainingN, numericArgs: [(0, living)]);
                    string log = living == 1 ? "0x0018 1 monster remains" : $"0x0018 {living} monsters remain";
                    try
                    {
                        if (own)
                            await Send(recipient, msg, log);
                        else if (recipient.Connection.Outbox is { } outbox)
                            await outbox(msg, null);
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException) { }
                }
                if (previousLiving > 0 && living == 0) (cleared ??= []).Add(recipient);
            }
        }
        finally { delivery.Gate.Release(); }
        if (totalLiving >= 0)
            AtlasKeystoneMechanics.OnRemainingMonstersUpdated(player, totalLiving);
        if (cleared is not null)
            foreach (var recipient in cleared)
                await CheckFullClearAchievements(recipient);
    }
}
