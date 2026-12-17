using static Quests;
using static Act11Areas;

/// <summary>WorldAreas Ids of the Epilogue (Karui Shores).</summary>
static class Act11Areas
{
    public const string KaruiShores = "2_11_endgame_town";
    public const string CaerBlaidd = "MapWorldsUndergroundRiverUnique";
}

/// <summary>NPCs.dat / .ot Ids of the Epilogue's quest NPCs.</summary>
static class Act11Objects
{
    public const string Helena = "Metadata/NPC/Epilogue/Helena";
    public const string HelenaIntro = "Metadata/NPC/Epilogue/HelenaIntro";
    public const string Kirac = "Metadata/NPC/Epilogue/Kirac";
    public const string CaerBlaiddColdGate = "Metadata/Terrain/EndGame/MapWolf/Objects/Gate_Boss1";
    public const string CaerBlaiddLightningGate = "Metadata/Terrain/EndGame/MapWolf/Objects/Gate_Boss2";

    // Both native gate .ot files extend nothing; Render is client-side.
    internal static IDisposable RegisterCaerBlaiddGate(string owner, string type) =>
        ObjectTypes.RegisterOverlay(owner, new(type,
            ["Positioned", "BaseEvents", "Animated", "TriggerableBlockage", "Transitionable"], ObjectSize: 4));
}

/// <summary>
/// Epilogue quest rules (Act 11): <c>a11q1</c> ("A Call to Arms"), Commander Kirac's Atlas and Map Device
/// introduction in Karui Shores (<c>2_11_endgame_town</c>). Helena's tunnel intro trigger hides once the Map Device
/// has been activated (<c>MapDeviceActive</c>), while Helena's NPCTalk 1970 (league flag 1055) and Kirac's NPCTalk
/// 2258/2297/2259 (league flags 1036/217/1038) plus <c>MapDeviceActive</c> / <c>InMapArea</c> / league flag 1037
/// advance the quest tracker through defeating the first Map Boss.
/// </summary>
sealed class Act11 : Act
{
    public override int Number => 11;

    public override IReadOnlyList<Quest> Table =>
        [
            new Quest("a11q1")
            {
                // HelenaIntro hides once Kirac's introduction has been seen (LQF 1035) or the Map Device is activated;
                // Epilogue/Helena stands by Kirac only after the intro completes so the two Helenas never coexist.
                On.Npc(KaruiShores, Act11Objects.HelenaIntro, "MapDeviceActive", goneWithLeagueFlag: 1035),
                On.Npc(KaruiShores, Act11Objects.Helena, null, shownByLeagueFlag: 1035),
            },
            // Unravelling Horror sheds one shell per death. SecondForm also holds each successor out of population.
            new Quest("Port")
            {
                On.SecondForm(BossForms.PortArea, BossForms.PortFirst, BossForms.PortSecond),
                On.SecondForm(BossForms.PortArea, BossForms.PortSecond, BossForms.PortThird),
                On.SecondForm(BossForms.PortArea, BossForms.PortThird, BossForms.PortFourth),
                On.SecondForm(BossForms.PortArea, BossForms.PortFourth, BossForms.PortLast),
            },
            new Quest("CaerBlaidd")
            {
                new PlacedDoorRule(Act11Areas.CaerBlaidd, Act11Objects.CaerBlaiddColdGate,
                    Monster: "Metadata/Monsters/Lion/LionMapWolfColdBoss"),
                new PlacedDoorRule(Act11Areas.CaerBlaidd, Act11Objects.CaerBlaiddLightningGate,
                    Monster: "Metadata/Monsters/Lion/LionMapWolfLightningBoss"),
            },
        ];
}
