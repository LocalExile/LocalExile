using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using WalkEstimator = GameServer.Core.World.WalkEstimator;
using PlayerWalk = GameServer.Core.World.PlayerWalk;
using ClientPathfinder = GameServer.Core.World.ClientPathfinder;
using Progression = GameServer.Core.World.Progression;
using DamageModel = GameServer.Core.World.DamageModel;
using DamageType = GameServer.Core.World.DamageType;
using SaveFiles = GameServer.Core.Saves.SaveFiles;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageRange = GameServer.Core.World.DamageRange;
using DamageOverTime = GameServer.Core.World.DamageOverTime;
using GameServer.Core.Diagnostics;

public static partial class Game
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadSettingsData()
    {
        Npcs = NpcCatalog.Load();
        GemSkillIdPool = [.. Skills.SkillIds().Skip(1).Where(Skills.IsGemSkill)];
        MapDevices = MapDevice.Load("data", row => Items.Row(row)?.Hash, Items);
    }

    // Game_LEAGUE=hardcore treats every character as hardcore; otherwise the character's league decides (Auth's resolve).
    public static readonly bool ForceHardcore = Environment.GetEnvironmentVariable("Game_LEAGUE")?.ToLowerInvariant() == "hardcore";
    // S→C 0x55 flags (11-skills.md §8): standard = bit2 (Resurrect at Checkpoint) + bit3 (Resurrect in Town); hardcore =
    // bit0 (a single Exit button, "Exit to the character selection screen", which sends C→S 0x153). Before the character
    // has a town (The Twilight Strand) only bit2, as in the real game.
    public static byte DeathScreenFlags(Player player) =>
        ForceHardcore || player.Character.Hardcore ? (byte)0x01
        : LabyrinthDay.DifficultyOf(player.Layout.Id) is not null || GameEvents.IsCheckpointResurrectBlocked(player) ? (byte)0x08
        : player.Character.LastTown == 0 ? (byte)0x04
        : (byte)0x0c;
    // PoB's "recently": the last 4 seconds.
    public const double RecentlySeconds = 4;
    // The Positioned size (object_size − 1) of area transitions and waypoints (AreaTransition.ot, Waypoint.ot
    // object_size 6): the player walks up to them as the client does (PlayerWalk.WalkUpTo).
    public const int AreaTransitionObjectSize = 5, WaypointObjectSize = 5;
    // How close a waypoint activates on its own (matches Quests.SightRange: ~2.6 tiles / ~6 m walk-by radius).
    public const double WaypointActivationRange = 60;
    // The affinity (StashTabAffinityId row 0, "UNUSED0": no item has it) that marks the account's last tab in the tab
    // list, so that S->C 0x7b kind 1 with it opens the stash on that tab.
    public const uint StashSelectAffinity = 0;
    // How long (s) after the first open's 0x7b the panel's requests belong to that open (the client sends one 0xc7 per
    // 200 ms, at most two then).
    public const double StashForcedWindow = 1.0;
    // The height u32 of S→C 0x1ba (+0x28, passed with the move to Positioned vtable +0xd8) and 0x1b7 (→ +0x290): the
    // fixed height, 0x7fffffff = none, follow the terrain. 0 pinned a moving projectile under the ground (live 2026-10-18).
    public const uint TerrainHeight = 0x7fffffff;
    // How close (cells, centre to centre) the player must be to pick an item up from the ground: WorldItem.ot's
    // InteractionAction interaction_distance_override = 20 grid cells. The client's MoveTo has max range 20 and the
    // item's size on the ground as its tolerance (BaseItemTypes SizeOnGround, 1 to 3: PickupToleranceOf), so the walk
    // ends on the first cell within 21, 22 or 23. Traced live 2026-11-10 with the path search hooked, eight base types:
    // a Scroll of Wisdom, an Iron Ring, a Driftwood Wand and Iron Greaves 1, a Rustic Sash and a Long Bow 2, a Plate
    // Vest and a Gnarled Branch 3, each the row's value; the inventory size is not it. The 2026-11-01 trace that gave
    // "tolerance 1" used a size 1 item.
    public const double PickupReach = 20;

    public static int PickupToleranceOf(Player player, Item item) => ItemsFor(player).ByHash(item.TypeHash)?.GroundSize ?? 1;
    // How close (cells, centre to centre) gold on the ground is picked up by itself (a nearby presentation): our own number, a
    // little inside a click's PickupReach.
    // A monster's second skill, after its attack (SkillCatalog.FirstSkillId): a boss's stage skill (BossFights). 0x0103
    // is free in 3.29.3b and 3.29.3c (SkillCatalog.SkillIds).
    public const ushort StageSkillId = 0x0103;
    // NPCs.dat with the NPC types' components; loaded with the first town.
    public static NpcCatalog Npcs = default!;
    // Shared by every connection; loaded on the first /spawn_mob.
    public static MonsterCatalog Monsters = null!;
    // MonsterPacks per area (MonsterPacks.cs); loaded with the first area that has monsters.
    public static PackCatalog Packs = null!;
    // The shop's portal effects the server can apply itself (/cosmetic): the visual of the player's own portals.
    public static CosmeticCatalog Cosmetics = null!;
    // Every MtxTypes row as an owned microtransaction (23-microtransactions.md); loaded with the first 0x1f2.
    public static MtxCatalog Mtx = null!;
    // What worn cosmetics do on the model and in the stats (ItemisedVisualEffect); loaded with the first equipment sent.
    public static CosmeticEffects MtxEffects = null!;
    // What a worn skill effect's skill_art_variation draws (MiscAnimated and BuffVisuals art variations).
    public static SkillArt Art = null!;
    // The Cosmetics tab's Portrait slot (MicrotransactionSlot 16).
    public const byte PortraitSlot = 16;
    // The Cosmetics tab's Social Frame slot (MicrotransactionSlot 17): the portrait frames.
    public const byte SocialFrameSlot = 17;
    // Per character: the ids of worn items whose requirements are not met (CharacterStatSources).
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<uint>> InactiveItems = CharacterEquipmentState.Inactive;
    // The character panel's Spell Suppression chance stats (the client reads the final value).
    public static readonly uint[] SuppressionChanceKeys = [.. new[] { Stat.SpellSuppressionChancePct,
        Stat.BaseSpellSuppressionChancePct, Stat.CombinedSpellSuppressionChancePct }.Select(n => (n)).OfType<uint>()];
    // Per character: the skill ids of the socketed gems (GemSkillIds), and the ids gem skills may use (after the default
    // attack, the ids below FirstSkillId + 64 that no basic action uses: SkillCatalog.IsGemSkill; 55 in 3.29.3c).
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, GemSkillIds> GemSkillIdsOf = GemSkillIds.ByCharacter;
    public static ushort[] GemSkillIdPool = default!;
    // Maps.dat: which area each map opens (MapDevice.cs); loaded with the first Activate.
    public static MapDevice MapDevices = default!;
    // The map device's portals are MultiplexPortals of the player type (1): the map device type (3) is only drawn after an
    // open transition, which hung or crashed the client (21-hideouts.md §5). Game_MAP_PORTAL_TYPE overrides it.
    public static readonly byte MapPortalType = byte.TryParse(Environment.GetEnvironmentVariable("Game_MAP_PORTAL_TYPE"), out byte t) ? t : MapPortalObject.PlayerPortal;
    // Map portal timing (ms): each portal's 0x8f after its create, the gap between portals, the first one after entering
    // the hideout (Game_MAP_PORTAL_LIST_MS, _GAP_MS, _ENTRY_MS).
    public static readonly int MapPortalListMs = EnvMs("Game_MAP_PORTAL_LIST_MS", 100), MapPortalGapMs = EnvMs("Game_MAP_PORTAL_GAP_MS", 150),
        MapPortalEntryMs = EnvMs("Game_MAP_PORTAL_ENTRY_MS", 1500),
        // A portal is listed once more this long after its first 0x8f (Game_MAP_PORTAL_RELIST_MS): Game.ListPortal.
        MapPortalRelistMs = EnvMs("Game_MAP_PORTAL_RELIST_MS", 600),
        // Portal Scroll uses its own list/relist delays (at least two lockstep frames so 0x8f lands after 0x02bb) without speeding up the 6-portal Map Device animation.
        PortalScrollListMs = EnvMs("Game_PORTAL_SCROLL_LIST_MS", 60),
        PortalScrollRelistMs = EnvMs("Game_PORTAL_SCROLL_RELIST_MS", 300);
    public static int EnvMs(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out int ms) && ms >= 0 ? ms : fallback;
    // Unique items the server can create (names/art from the client data, mods curated: UniqueCatalog).
    public static UniqueCatalog Uniques = null!;
    public static EssenceCrafting Essences = null!;
    public static ItemDrops Drops = null!;
    // The Atlas passive tree's atlas_* nodes (PassiveSkills.dat), used by the three S→C 0x3d presets.
    public static AtlasPassives AtlasPassiveNodes = null!;
    public static TimelessJewelEngine TimelessJewels = null!;
    public static OrdinaryPassiveRules OrdinaryPassives = null!;
    public static AscendancyCatalog Ascendancies = null!;
    // The Descendancy.dat rows (Affliction's Wildwood and 3.29's Bloodline second ascendancy layer).
    public static DescendancyCatalog Descendancies = null!;
    public static AscendancyRules AscendancyRules = null!;
    // How close (cells) the player must be to a dying monster to gain its experience. Game_XP_RANGE overrides it.
    public const int GodRegenPerSecond = 10_000;
    // /god regenerates 100% of maximum life per second (more than Righteous Fire's 90% burn).
    public const int GodLifeRegenPctPerSecond = 100;
    // S→C 0x1b1's pool byte for mana (0 life, 1 mana, 2 energy shield).
    public const byte ManaPool = 1;
    // When a spell's projectile leaves (the class's spell animation's contact keyframe).
    public static AnimationContacts Animations = null!;
    // BuffDefinitions rows: righteous_fire (on the caster) and righteous_fire_aura (on the enemies it burns).
    public const ushort RighteousFireBuffRow = 12, RighteousFireAuraBuffRow = 13;
    // The flask buffs' BuffDefinitions rows (flask_effect_life "Healing", flask_effect_mana "Regenerating Mana": invisible,
    // ended by death or a full pool). Game_FLASK_BUFFS=0 recovers without them.
    public const ushort FlaskEffectLifeBuffRow = 5, FlaskEffectManaBuffRow = 9;
    /// <summary>The quest books that give a passive skill point (BaseItemTypes Name; several Ids, one per quest).</summary>
    public const string SkillBook = "Book of Skill";
    /// <summary>The quest books that give two passive refund points (BaseItemTypes Name; Acts 1, 6, 9 and 10).</summary>
    public const string RegretBook = "Book of Regrets";
    public static readonly bool FlaskBuffs = Environment.GetEnvironmentVariable("Game_FLASK_BUFFS") != "0";
    internal static readonly string? CachedProjectileSpeedOverride = Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED");
    internal static readonly bool CachedDropsDisabled = Environment.GetEnvironmentVariable("Game_DROPS") == "0";
    // MiscAnimated RighteousFireRing: the big burning circle around a Righteous Fire caster.
    public const string RighteousFireRingAo = "Metadata/Effects/Spells/ri_fire/rifire.ao";
    // The projectiles' explosion (Fireball's, MiscAnimatedArtVariations fireball_standard variant 0).
    public const string DefaultProjectileImpactAo = "Metadata/Effects/Spells/fireball/explode_new2.ao";
    // Secondary KB explosion: kinetic_blast_small, distinct from the unscaled main-impact kinetic_blast_large art.
    public const string KineticBlastExplosionAo = "Metadata/Effects/Spells/cluster_burst/mini.ao";
    // The presentations check's cadence (Game_PRESENT_VERIFY=1, a debug tool).
    public const int PlayerTickMs = 250;
    public static readonly (uint Stat, int Value)[] GodStats =
    [
        (Stat.AttackSpeedPlusPct, 1000), (Stat.BaseCastSpeedPlusPct, 1000), (Stat.CastSpeedPlusPct, 1000),
        (Stat.LifeRegenerationRatePerMinutePct, GodLifeRegenPctPerSecond * 60),
        (Stat.BaseManaRegenerationRatePerMinute, GodRegenPerSecond * 60), (Stat.Of("mana_regeneration_rate_per_minute"), GodRegenPerSecond * 60),
        (Stat.BaseSkillAreaOfEffectPlusPct, 200),
    ];

    public static readonly double ExperienceRange =
        double.TryParse(Environment.GetEnvironmentVariable("Game_XP_RANGE"), System.Globalization.CultureInfo.InvariantCulture, out var xr) ? xr : 150;
}
