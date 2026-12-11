// What the act tables name (Modules/Core/World/QuestObjects/Acts/Act2.cs), apart from the encounter's game code and free
// of its `using static Game` / `using static Program`: the offline exit audit (scripts/re/exits) compiles the act tables
// and this file without the module. One source of truth for both.
public static partial class VaalOversoul
{
    public const string Boss = "Metadata/Monsters/IncaShadowBoss/BossIncaShadow", Area = "1_2_14_3";
    public static readonly string AltarUsed = Quests.InstanceFlag("VaalAltarUsed"), Defeated = Quests.InstanceFlag("VaalOversoulDefeated");
}
