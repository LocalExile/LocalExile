namespace GameServer.Modules.Betrayal;

internal sealed class BetrayalQuests : Quests.Act
{
    const string Jun = "Metadata/NPC/League/Betrayal/BetrayalNinjaCop";

    public override int Number => 9;
    public override IReadOnlyList<Quests.Quest> Table { get; } =
    [
        // The Forbidden Vault is a room in the Oasis. Its Jun offers the vault's lore (NPCTalk 1944–1950).
        new Quests.Quest("betrayal") { Quests.On.Npc("2_9_4", Jun + "VaultExterior", null) },
    ];

    // Use the same room transform and captured-seed fallback as each town's other NPCs.
    static readonly TownNpcs.Town Highgate = WithJun(0x23f3, new(Jun, 278, 197, 0f));
    static readonly TownNpcs.Town KaruiShores = WithJun(0xb4e7, new(Jun, 740, 658, 0.870983f));

    static TownNpcs.Town WithJun(ushort area, TownNpcs.Line line)
    {
        var town = TownNpcs.Of(area)!;
        return new(area, town.AreaId, town.Parts[0].Room, [line]);
    }

    internal static async Task PlaceTownJun(Player player)
    {
        var town = player.Layout.Hash switch { 0x23f3 => Highgate, 0xb4e7 => KaruiShores, _ => null };
        if (town is null || Environment.GetEnvironmentVariable("Game_NPCS") == "0") return;
        foreach (var placement in town.Placements(player.Seed, rooms: player.Layout.Level?.Rooms))
            if (Npcs.Place(placement) is { Supported: true } npc)
                await SpawnNpc(player, npc, placement.X, placement.Y, placement.Rotation);
    }
}
