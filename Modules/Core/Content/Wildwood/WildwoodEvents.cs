namespace GameServer.Modules.Wildwood;

/// <summary>
/// Mod-agnostic hooks for the Viridian Wildwood so add-on mods (e.g. a 3.23 Affliction league mod) can
/// customize spawn eligibility, feature-room selection, clearing population, and wisp spending without
/// duplicating core terrain generation or <c>AzmeriRules</c> (<c>0x91</c>) wire handling.
/// </summary>
public static class WildwoodEvents
{
    public sealed class RollContext(AreaStatsRequest request, int areaLevel, bool isMap, int baseChancePct, bool eligible)
    {
        public AreaStatsRequest Request { get; } = request;
        public int AreaLevel { get; } = areaLevel;
        public bool IsMap { get; } = isMap;
        public int BaseChancePct { get; } = baseChancePct;
        /// <summary>Whether core 3.29 rules consider this area eligible to roll a Twisted Burrow.</summary>
        public bool Eligible { get; set; } = eligible;
        /// <summary>When set, forces spawn (true) or suppresses spawn (false).</summary>
        public bool? ForceSpawn { get; set; }
        /// <summary>When set, replaces the base percentage chance (0..100).</summary>
        public int? OverrideChancePct { get; set; }
        /// <summary>When true, requests <c>AzmeriLeagueIntroTunnel</c> (byte 4 of <c>AzmeriPlugin</c> state).</summary>
        public bool IncludeIntroTunnel { get; set; }
    }

    public sealed class RoomSelectionContext(AreaStatsRequest request, int areaLevel, Random rng, byte[] rooms, bool hasIntroTunnel)
    {
        public AreaStatsRequest Request { get; } = request;
        public int AreaLevel { get; } = areaLevel;
        public Random Rng { get; } = rng;
        /// <summary>Mutable 4-slot <c>AzmeriFeatureRooms</c> row indices emitted to <c>AzmeriPlugin</c>.</summary>
        public byte[] Rooms { get; } = rooms;
        public bool HasIntroTunnel { get; set; } = hasIntroTunnel;
    }

    public sealed class ClearingContext(Player player, byte featureRoomRow, string armPath, int dustColor, (int X, int Y) center, int areaLevel, Random rng)
    {
        public Player Player { get; } = player;
        public byte FeatureRoomRow { get; } = featureRoomRow;
        public string ArmPath { get; } = armPath;
        /// <summary>Feature room color affiliation (0 = neutral, 1 = Wild/Voodoo, 2 = Vivid/Warden, 3 = Primal/Primalist).</summary>
        public int DustColor { get; } = dustColor;
        public (int X, int Y) Center { get; } = center;
        public int AreaLevel { get; } = areaLevel;
        public Random Rng { get; } = rng;
        /// <summary>Set to true by a mod subscriber when it owns this clearing's spawns (skips core fallback population).</summary>
        public bool Handled { get; set; }
    }

    /// <summary>Allows a mod to widen or adjust Twisted Burrow spawn eligibility, chance, or intro-tunnel selection.</summary>
    public static readonly GameEvent<Action<RollContext>> RollOverride = new();

    /// <summary>Allows a mod to inspect or replace any of the 4 <c>AzmeriFeatureRooms</c> rows before terrain generation.</summary>
    public static readonly GameEvent<Action<RoomSelectionContext>> RoomSelection = new();

    /// <summary>Runs when each Wildwood clearing is populated; setting <see cref="ClearingContext.Handled"/> skips core spawns.</summary>
    public static readonly GameEvent<Func<ClearingContext, Task>> ClearingPopulated = new();

    /// <summary>Runs after Wildwood exit disperses <c>(wild, vivid, primal)</c> wisps into the parent map.</summary>
    public static readonly GameEvent<Func<Player, int, int, int, Task>> WispsDispersed = new();

    // Bound by WildwoodModule when loaded so external mods (and BuyAzmeriItems shops) can query or spend live wisps cleanly.
    internal static Func<Player, int, int, bool>? SpendWispsImpl;
    internal static Func<Player, (int Wild, int Vivid, int Primal)>? ReadWispsImpl;

    /// <summary>Returns the player's current instance wisp counts <c>(Wild, Vivid, Primal)</c>.</summary>
    public static (int Wild, int Vivid, int Primal) GetWisps(Player player) =>
        ReadWispsImpl?.Invoke(player) ?? (0, 0, 0);

    /// <summary>Atomically spends <paramref name="amount"/> wisps of wire type <paramref name="dustType"/>
    /// (<see cref="AzmeriRuleset.DustWild"/>, <see cref="AzmeriRuleset.DustVivid"/>, or <see cref="AzmeriRuleset.DustPrimal"/>)
    /// and updates the client Wisp HUD (Mode 2). Returns false when insufficient or no active Wildwood exists.</summary>
    public static bool TrySpendWisps(Player player, int dustType, int amount) =>
        SpendWispsImpl?.Invoke(player, dustType, amount) ?? false;
}
