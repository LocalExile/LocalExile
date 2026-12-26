/// <summary>Map areas whose "teleportNdisabled" gates open once the map's bosses are all dead.</summary>
public sealed class MapGates : Quests.Act
{
    static readonly string BossGate = Quests.InstanceFlag("maps:boss-gate");

    public override int Number => 100;

    public override IReadOnlyList<Quests.Quest> Table { get; } =
    [
        // Patch 3.2.0: "Defeating the boss now enables portals into and out of the boss room."
        new Quests.Quest("map-desert-spring-gates")
        {
            Quests.On.KilledAll("MapWorldsDesertSpring",
                ["Metadata/Monsters/Shakari/ShakariMap", "Metadata/Monsters/Shakari/Shakari2Map"], BossGate),
            new Quests.DisabledTeleportRule("MapWorldsDesertSpring", BossGate),
            Quests.On.KilledAll("MapAtlasOasis",
                ["Metadata/Monsters/Shakari/ShakariMap", "Metadata/Monsters/Shakari/Shakari2Map"], BossGate),
            new Quests.DisabledTeleportRule("MapAtlasOasis", BossGate),
        },
    ];
}
