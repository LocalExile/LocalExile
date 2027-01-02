namespace GameServer.Modules.Atlas;

/// <summary>The Voidborn Reliquary's former entry points, for mods: <see cref="ReliquaryVaults"/> runs
/// every vault.</summary>
public static class VoidbornReliquary
{
    public const string AreaId = "ClassicTreasury_Cosmic";

    public static void LoadData() => ReliquaryVaults.LoadData();

    public static void Register(string owner) => ReliquaryVaults.Register(owner);
}
