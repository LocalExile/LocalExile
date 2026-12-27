using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort ShapersPresenceRow = 1224;
    const double ShapersPresenceSeconds = 10;
    const int ShapersPresenceExpiry = -20;
    const int ShapersPresenceRadius = 60;

    sealed class ShapersPresenceWindow(GameArea area, Player.AreaRegistration owner)
    {
        public readonly GameArea Area = area;
        public readonly Player.AreaRegistration Owner = owner;
        public readonly Dictionary<EntityId, Buff> Recipients = [];
        public Zone? Zone;
        public int Refresh;
    }

    static readonly RuleTable<Player, ShapersPresenceWindow> ShapersPresenceWindows = new();
    static readonly RuleTable<GameArea, Dictionary<EntityId, int>> ShapersPresenceRecipients = new();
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

    static void ApplyShapersPresence(Player player, GameArea area)
    {
        var owner = player.Registration.Entity;
        if (!player.CanPublishToArea || !ReferenceEquals(player.Frames.Area, area)) return;
        var window = ShapersPresenceWindows.GetValue(player, _ => new(area, owner));
        if (window.Area != area || window.Owner != owner)
        {
            ClearShapersPresence(player);
            ShapersPresenceWindows.AddOrUpdate(player, window = new(area, owner));
        }
        var self = new EntityId(player.Id);
        if (window.Zone is null)
        {
            window.Zone = area.Zones.Add(new Zone
            {
                Follows = self,
                ReenterOnReplacement = true,
                At = player.Walk.Position(AreaTime(player)),
                Radius = () => ShapersPresenceRadius,
                Reach = ReachesAlliesBut(player, player.Id),
                Entered = id => SetShapersPresenceRecipient(player, window, id, true),
                Left = id => SetShapersPresenceRecipient(player, window, id, false),
                OwnerRemoved = () =>
                {
                    if (ShapersPresenceWindows.TryGetValue(player, out var current) && ReferenceEquals(current, window))
                        ClearShapersPresence(player);
                },
            }, CombatLifetime);
        }
        SetShapersPresenceRecipient(player, window, self, true);
        int refresh = ++window.Refresh;
        // An off-frame grant can lose ownership before its timer is installed.
        // Rejection and cancellation must release the same window as normal expiry.
        InArea(player, a => a.AddPlayerTimer(owner, new AreaTimer
        {
            Owner = self, Source = CombatLifetime,
            EndFrame = a.Frame + AreaDelayFrames(ShapersPresenceSeconds),
            OnEnd = _ => Expire(),
            OnCancel = () =>
            {
                if (area.Driven && !area.Owned) area.Defer(_ => Expire());
                else Expire();
            },
        }));

        void Expire()
        {
            if (ShapersPresenceWindows.TryGetValue(player, out var current) && ReferenceEquals(current, window)
                && window.Refresh == refresh) ClearShapersPresence(player);
        }
    }

    static void SetShapersPresenceRecipient(Player player, ShapersPresenceWindow window, EntityId entity, bool active)
    {
        var area = window.Area;
        bool self = entity.Value == player.Id;
        if (active)
        {
            var buff = BuffRows.Spec(ShapersPresenceRow, player.Id, ShapersPresenceStats,
                self ? ShapersPresenceSeconds : null);
            bool added = window.Recipients.TryAdd(entity, buff);
            if (self)
            {
                window.Recipients[entity] = buff;
                area.Buffs.SetForEntity(player, buff);
            }
            else if (added) area.Buffs.Set(entity.Value, buff);
            if (!added) return;
        }
        else
        {
            if (!window.Recipients.Remove(entity, out var old)) return;
            area.Buffs.ClearIfCurrent(entity.Value, old);
        }
        var recipients = ShapersPresenceRecipients.GetOrCreateValue(area);
        int count = recipients.GetValueOrDefault(entity) + (active ? 1 : -1);
        if (count > 0) recipients[entity] = count;
        else recipients.Remove(entity);
        // A new caster under the same id has an empty stat store even if removal
        // of the old caster's zone is still queued on the area frame.
        if (!(active && self) && count != (active ? 1 : 0)) return;
        if (IsPlayerId(entity.Value))
        {
            if (active && self) area.SetStatBuffForPlayer(player, ShapersPresenceStatOwner, ShapersPresenceStats);
            else if (active) area.SetStatBuff(entity, ShapersPresenceStatOwner, ShapersPresenceStats);
            else area.RemoveStatBuff(entity, ShapersPresenceStatOwner);
        }
        else if (area.Monsters.GetValueOrDefault(entity.Value) is { } minion)
            minion.PresentationChanged?.Invoke();
    }

    static int ShapersPresenceForAlly(GameArea area, uint id) =>
        ShapersPresenceRecipients.TryGetValue(area, out var recipients) && recipients.ContainsKey(new(id)) ? ShapersPresenceExpiry : 0;

    static void ClearShapersPresence(Player player)
    {
        if (!ShapersPresenceWindows.TryGetValue(player, out var window)) return;
        ShapersPresenceWindows.Remove(player);
        if (window.Zone is { } zone) window.Area.Zones.Remove(zone);
        foreach (var entity in window.Recipients.Keys.ToArray()) SetShapersPresenceRecipient(player, window, entity, false);
    }
}
