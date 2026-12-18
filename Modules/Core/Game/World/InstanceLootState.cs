public static partial class Game
{
    /// <summary>An instance's map loot state: the Eldritch Altars' area quantity and rarity (added to the map's), the
    /// Nightmare maps already dropped in it (their diminishing returns) and its map drop equity.</summary>
    public sealed class InstanceLootState
    {
        public int NightmareMapsDropped;
        public int AltarExperiencePct;
        public int AltarIiqPct;
        public int AltarIirPct;
        public MapDropEquity Equity { get; } = new();
    }

    static readonly Store<InstanceState, InstanceLootState> InstanceLoot = new();

    /// <summary>The instance's map loot state, made on first use.</summary>
    public static InstanceLootState LootStateOf(InstanceState instance) => InstanceLoot.GetOrCreateValue(instance);

    /// <summary>The instance's map loot state when it has one (no altar, no Nightmare map yet: none).</summary>
    internal static InstanceLootState? LootStateIfAny(InstanceState? instance) =>
        instance is not null && InstanceLoot.TryGetValue(instance, out var state) ? state : null;
}
