using GameServer.Core.Diagnostics;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static FlaskAutomationState Automation(Player player) => player.FlaskAutomation;

    public static void QueueFlaskTrigger(Player player, FlaskEnchantments.Trigger trigger, uint item = 0, byte slot = 0)
    {
        if (CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
        {
            Automation(player).Enqueue(new(trigger, item, slot));
            PresentStats(player);
        }
    }

    public static Task<bool> UseUtilityFlask(Player player, uint slot, InventoryItem flask, ItemCatalog.BaseType type, UtilityFlasks.Utility utility)
        => UseUtilityFlaskForSignal(player, slot, flask, type, utility, null);

    static async Task<bool> UseUtilityFlaskForSignal(Player player, uint slot, InventoryItem flask, ItemCatalog.BaseType type, UtilityFlasks.Utility utility,
        FlaskAutomationStep? signal)
    {
        var state = Automation(player);
        var owner = CombatLifetime;
        await state.UseGate.WaitAsync();
        try
        {
            // Re-read after waiting: a move or earlier automatic/manual use may have changed the flask.
            var current = ItemsOf(player).Items(PlayerInventories.Flask).FirstOrDefault(i => i.Id == flask.Id && i.X == slot);
            if (!CurrentGameWork || !ReferenceEquals(owner, CombatLifetime) || current is null) return false;
            return await UseUtilityFlaskCore(player, slot, current, type, utility, signal);
        }
        finally { state.UseGate.Release(); }
    }

    // "Used when Charges reach full" (local_flask_use_on_full_charges) is event-driven on positive charge-gain events
    // (including clamped gains while already at max charges, e.g. kills or Pathfinder Nature's Boon), never polled.
    static bool ShouldTriggerFullFlask(Player player, InventoryItem flask, IReadOnlyDictionary<uint, int> local,
        ref IReadOnlyDictionary<uint, int>? stats)
    {
        if (player.PlayerLife == 0 || InTown(player) || InGracePeriod(player)
            || HideoutCatalog.ByArea(player.Layout.Hash) is not null) return false;
        if (!FlaskEnchantments.Matches(local, FlaskEnchantments.Trigger.Full, flask.X, flask.X, active: false))
            return false;
        var catalog = ItemsFor(player);
        if (catalog.ByHash(flask.Item.TypeHash) is not { } type
            || catalog.UtilityFlaskOf(type) is not { } utility) return false;
        var resolved = stats ??= CharacterPlayerStats(player);
        if (resolved.GetValueOrDefault(Stat.DisableUtilityFlasks) != 0) return false;
        var charges = FlaskCharges.Of(utility.Charges, local, key => resolved.GetValueOrDefault(key));
        return charges.ChargesPerUse > 0 && charges.ChargesPerUse <= flask.Item.Charges
            && flask.Item.Charges >= charges.MaxCharges
            && !MagebloodBlocksFlaskUse(player, flask.Item, key => resolved.GetValueOrDefault(key))
            && !IsFlaskSlotBlockedByAffix((uint)flask.X, key => resolved.GetValueOrDefault(key));
    }

    static void QueueFullFlaskIfMatching(Player player, InventoryItem flask, IReadOnlyDictionary<uint, int> local,
        ref IReadOnlyDictionary<uint, int>? stats)
    {
        if (ShouldTriggerFullFlask(player, flask, local, ref stats))
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Full, flask.Id, flask.X);
    }

    // Retained for Game.dll ABI compatibility; delegates to usability-checked full-charge queueing.
    [Obsolete("Full-charge triggers are now event-driven on charge gain.")]
    public static void QueueFullFlasks(Player player)
    {
        if (player.PlayerLife == 0 || InTown(player) || InGracePeriod(player)
            || HideoutCatalog.ByArea(player.Layout.Hash) is not null) return;
        IReadOnlyDictionary<uint, int>? stats = null;
        var flasks = Flasks.OrderedBar(ItemsOf(player));
        for (int i = 0; i < flasks.Count; i++)
            QueueFullFlaskIfMatching(player, flasks[i], FlaskLocalStats(player, flasks[i].Item), ref stats);
    }

    // Runs as a stat presentation after a trigger was queued (QueueFlaskTrigger), outside combat/inventory locks.
    // Each flask is used at most once per event chain, preventing adjacent enchanted flasks from emptying one another.
    public static async Task DrainFlaskTriggers(Player player)
    {
        var state = Automation(player);
        if (!CurrentGameWork || player.Paused || player.LeavingArea) return;
        if (!CurrentGameWork) return;
        if (player.PlayerLife == 0 || InTown(player) || InGracePeriod(player))
        { state.Discard(); return; }
        while (CurrentGameWork && state.Events.TryPeek(out var signal))
        {
            foreach (var flask in ItemsOf(player).Items(PlayerInventories.Flask).OrderBy(i => i.X))
            {
                if (!CurrentGameWork || !state.CanAccept(signal, flask.Id)) continue;
                if (signal.Trigger is FlaskEnchantments.Trigger.End or FlaskEnchantments.Trigger.Full
                    && signal.Item != flask.Id) continue;
                if (!EndSignalCurrent(player, flask, signal)) continue;
                if (ItemsFor(player).ByHash(flask.Item.TypeHash) is not { } type || ItemsFor(player).UtilityFlaskOf(type) is not { } utility) continue;
                bool active = player.UtilityFlaskEffects.ActiveAt(flask.Id, AreaTime(player));
                var local = FlaskLocalStats(player, flask.Item);
                if (!FlaskEnchantments.Matches(local, signal.Trigger, flask.X, signal.Slot, active)) continue;
                // Current charges are authoritative; an event cannot conjure charges or bypass Mageblood/death checks.
                if (signal.Trigger == FlaskEnchantments.Trigger.Full
                    && flask.Item.Charges < FlaskCharges.Of(utility.Charges, local).MaxCharges) continue;
                await UseUtilityFlaskForSignal(player, flask.X, flask, type, utility, signal);
                if (!CurrentGameWork) return; // Leave an unfinished edge for the replacement drainer.
            }
            if (!CurrentGameWork) return;
            state.Complete(signal);
        }
    }

    static bool EndSignalCurrent(Player player, InventoryItem flask, FlaskAutomationStep? signal) =>
        signal is not { Signal: { Trigger: FlaskEnchantments.Trigger.End } end }
        || flask.Id == end.Item && flask.X == end.Slot && player.UtilityFlaskEffects.IsLatest(end.Item, end.Activation)
            && player.UtilityFlaskEffects.Of(end.Item) is null
            && FlaskEnchantments.Matches(ItemModStats.Local(flask.Item, ItemsFor(player).Mods), end.Trigger,
                flask.X, end.Slot, active: false);

    public static void QueueFlaskAilmentChanges(Player player,
        (bool Ignite, int Chill, bool Freeze, int Shock) before, (bool Ignite, int Chill, bool Freeze, int Shock) after)
    {
        if (!before.Ignite && after.Ignite) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Ignite);
        if (before.Chill == 0 && after.Chill > 0) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Chill);
        if (!before.Freeze && after.Freeze) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Freeze);
        if (before.Shock == 0 && after.Shock > 0) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Shock);
    }
}
