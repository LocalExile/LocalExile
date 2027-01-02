// What the act tables name (Modules/Core/World/QuestObjects/Acts/Act6.cs), apart from the encounter's game code and free
// of its `using static Game` / `using static Program`: the offline exit audit (scripts/re/exits) compiles the act tables
// and this file without the module. One source of truth for both.
public sealed partial class RyslathaEncounter
{
    public const string Area = "2_6_11";
    public const string Nest = "Metadata/Monsters/ParasiteNest/ParasiteNestRyslatha";         // MV 4939
    public const string Boss = "Metadata/Monsters/InsectSpawner/InsectSpawnerParasiteBoss";   // MV 1610
    public const string Egg = "Metadata/Monsters/SpiderlingEgg/RyslathaEgg";                  // MV 6083
    public const string PlatedParasite = "Metadata/Monsters/Parasite/ParasitePlatedRyslatha";     // MV 5103
    public const string SpittingParasite = "Metadata/Monsters/Parasite/ParasiteSpittingRyslatha"; // MV 5108
    public const string ViscousParasite = "Metadata/Monsters/Parasite/ParasiteViscousRyslatha";   // MV 5111
    public const string CausticDaemon = "Metadata/Monsters/Daemon/RyslathaCausticGroundDaemon";   // MV 3113
    public const string LayEggsDaemon = "Metadata/Monsters/Daemon/RyslathaLayEggsDaemon";         // MV 3114
}
