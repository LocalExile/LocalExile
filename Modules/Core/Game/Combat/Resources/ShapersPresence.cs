using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort ShapersPresenceRow = 1224;
    const double ShapersPresenceSeconds = 10;
    const int ShapersPresenceExpiry = -20;
    const int ShapersPresenceRadius = 60;

    sealed class ShapersPresenceWindow(World area)
    {
        public readonly World Area = area;
        public readonly HashSet<EntityId> Recipients = [];
        public ProximityZone? Zone;
        public int Refresh;
    }

    static readonly RuleTable<Player, ShapersPresenceWindow> ShapersPresenceWindows = new();
    static readonly RuleTable<World, Dictionary<EntityId, int>> ShapersPresenceRecipients = new();
    static readonly object ShapersPresenceStatOwner = new();
    static readonly IReadOnlyDictionary<uint, int> ShapersPresenceStats =
        new Dictionary<uint, int> { [Stat.BuffTimePassedPlusPct] = ShapersPresenceExpiry };

    public static void GrantShapersPresence(KillContext kill)
    {
        var player = kill.Player;
        if (!kill.PlayerKill || !kill.Monster.Hostile || kill.Monster.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)
            || player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Frames.Area is not { } area
            || PlayerStat(player, Stat.GainShapersPresenceFor10SecondsOnKillingRareOrUniqueMonster) == 0) return;

        ApplyShapersPresence(player, area);
    }

    static void ApplyShapersPresence(Player player, World area)
    {
        var window = ShapersPresenceWindows.GetValue(player, _ => new(area));
        if (!ReferenceEquals(window.Area, area))
        {
            ClearShapersPresence(player);
            ShapersPresenceWindows.AddOrUpdate(player, window = new(area));
        }
        var self = new EntityId(player.Id);
        if (window.Zone is null)
        {
            window.Zone = area.Proximity.Add(new ProximityZone
            {
                Follows = self,
                At = player.Walk.Position(AreaTime(player)),
                Radius = () => ShapersPresenceRadius,
                Reach = ReachesAlliesBut(player, player.Id),
                Entered = id => SetShapersPresenceRecipient(player, window, id, true),
                Left = id => SetShapersPresenceRecipient(player, window, id, false),
            }, CombatLifetime);
            SetShapersPresenceRecipient(player, window, self, true);
        }
        area.Buffs.Set(player.Id, BuffRows.Spec(ShapersPresenceRow, player.Id, ShapersPresenceStats, ShapersPresenceSeconds));
        int refresh = ++window.Refresh;
        AfterSeconds(player, ShapersPresenceSeconds, () =>
        {
            if (ShapersPresenceWindows.TryGetValue(player, out var current) && ReferenceEquals(current, window)
                && window.Refresh == refresh) ClearShapersPresence(player);
        });
    }

    static void SetShapersPresenceRecipient(Player player, ShapersPresenceWindow window, EntityId entity, bool active)
    {
        if (!(active ? window.Recipients.Add(entity) : window.Recipients.Remove(entity))) return;
        var area = window.Area;
        var recipients = ShapersPresenceRecipients.GetOrCreateValue(area);
        int count = recipients.GetValueOrDefault(entity) + (active ? 1 : -1);
        if (count > 0) recipients[entity] = count;
        else recipients.Remove(entity);
        if (entity.Value != player.Id && active)
            area.Buffs.Set(entity.Value, BuffRows.Spec(ShapersPresenceRow, player.Id, ShapersPresenceStats));
        if (!active) area.Buffs.Clear(entity.Value, ShapersPresenceRow, player.Id);
        if (count != (active ? 1 : 0)) return;
        if (IsPlayerId(entity.Value))
        {
            if (active) area.SetStatBuff(entity, ShapersPresenceStatOwner, ShapersPresenceStats);
            else area.RemoveStatBuff(entity, ShapersPresenceStatOwner);
        }
        else if (area.Monsters.GetValueOrDefault(entity.Value) is { } minion)
            minion.PresentationChanged?.Invoke();
    }

    static int ShapersPresenceForAlly(World area, uint id) =>
        ShapersPresenceRecipients.TryGetValue(area, out var recipients) && recipients.ContainsKey(new(id)) ? ShapersPresenceExpiry : 0;

    static void ClearShapersPresence(Player player)
    {
        if (!ShapersPresenceWindows.TryGetValue(player, out var window)) return;
        ShapersPresenceWindows.Remove(player);
        if (window.Zone is { } zone) window.Area.Proximity.Remove(zone);
        foreach (var entity in window.Recipients.ToArray()) SetShapersPresenceRecipient(player, window, entity, false);
    }
}
