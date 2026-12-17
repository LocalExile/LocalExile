using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

namespace GameServer.Modules.Mercenary;

/// <summary>
/// Wire constants and helpers for Mercenaries of Trarthus (rulesets <c>0xa1</c> / <c>0xa2</c>, UI open <c>0x7b</c>
/// kinds <c>0x60</c> / <c>0x61</c>, StateMachine presets, and <see cref="InstanceMercenaries"/> record builders).
/// </summary>
public static class MercenaryWire
{
    /// <summary>S→C 0x7b kind 0x60: hired MercenaryLoadout (args: objectId, key 0..3).</summary>
    public const byte LoadoutPanelKind = InstanceWaypoints.MercenaryLoadoutUi;

    /// <summary>S→C 0x7b kind 0x61: EncounterMercenaryLoadout (arg: objectId).</summary>
    public const byte TalkPanelKind = InstanceWaypoints.EncounterMercenaryLoadoutUi;

    /// <summary>Manager-1 inventory IDs (<c>instance + 0xca10</c>) for an encounter mercenary's gear &amp; optional rucksack.</summary>
    public const uint EncounterGearInventoryId = 0x640, EncounterRucksackInventoryId = 0x641;

    /// <summary>QuestFlags Id whose HASH32 is <c>0xbd0b7d78</c> (row 2020): required on the encounter owner for Take/Rematch/Hire.</summary>
    public const string OwnerQuestFlag = "IsMapOwner";

    /// <summary>The mercenary's client Functions (S→C 0x285) called after the talk opens and the countdown starts.</summary>
    public const string TalkFunction = "merc_enemyinspect_dialogue", CountdownFunction = "merc_leaving_dialogue";

    /// <summary>The other voice Functions every class .ot (MercenaryWitch1.ot ...) defines; each picks its class's line (and the
    /// Mysterious Diver's and the Warpriest of the Ruckus's own voices by IsMercenaryBuild), rolls its own chance and plays the
    /// line from the mercenary. Mercenary.ot calls the state-driven ones itself (BattleStart at encounter_state 7, PlayerKill at
    /// 3, JoinParty at 4, TakeItem at 5, Banish at 6, Rehire at hired_state 5, Dismiss at 6); the server calls these.</summary>
    public const string ApproachFunction = "player_approaches", LeavingFunction = "merc_leaving_dialogue",
        FriendInspectFunction = "merc_friendinspect_dialogue", WinHireFunction = "merc_win_hire_dialogue",
        EnemyCombatFunction = "merc_enemycombat_dialogue", FriendCombatFunction = "merc_friendcombat_dialogue",
        KillUniqueFunction = "merc_killunique_dialogue", ChangeGearFunction = "merc_changegear_dialogue",
        ReserveFunction = "merc_reserve_dialogue", InviteFunction = "merc_invite_dialogue", RehireFunction = "merc_rehire_dialogue";

    /// <summary>Rematch with Should Recruit = 1, C→S 0x2ca payload for ruleset 0xa1.</summary>
    public static readonly byte[] DuelChoice = [0x01, 0x01, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00];

    /// <summary>Builds a wire <see cref="InstanceMercenaries.MercenaryBaseRecord"/> using verified HASH16/HASH32 lookups.</summary>
    public static InstanceMercenaries.MercenaryBaseRecord BaseRecord(
        ushort buildHash16, byte level, uint firstNameHash32, uint secondNameHash32, ushort flavourHash16,
        IReadOnlyList<MercenaryTables.RolledSkill> skills) =>
        new(buildHash16, level, firstNameHash32, secondNameHash32, flavourHash16,
            [.. skills.Select(s => new InstanceMercenaries.MercenarySkillWire(s.SkillHash16, s.SupportHashes16))]);

    /// <summary>The teams of a map mercenary's create (70) and of a hired/allied one (0: the 3.29 player's team, for the
    /// green overhead bar; Positioned adds the 0x8000 Is Minion bit to the allied team).</summary>
    public const ushort MercenaryTeam = 70, AlliedTeam = 0;

    /// <summary>BaseData key hash for <c>mercenary_owner</c> (paired with <see cref="MonsterObject.OwnerKey"/> on allied creates).</summary>
    public const uint MercenaryOwnerKey = 0x797100de;

    /// <summary>Retail's two player-owner links on an allied mercenary's create BaseData (both carry the owner's object id;
    /// <c>owner</c> and <c>mercenary_owner</c>).</summary>
    public static IReadOnlyList<(uint Key, byte Kind, uint Value)> AlliedBaseData(uint ownerId) =>
        [(MonsterObject.OwnerKey, 0, ownerId), (MercenaryOwnerKey, 0, ownerId)];

    /// <summary>The duel-start debuff: kitava_heart_damage_taken (3.29 BuffDefinitions row 919), duration 6 s, source 0.</summary>
    public const string DuelBuffId = "kitava_heart_damage_taken";
    public const double DuelBuffSeconds = 6.0;

    /// <summary>The four shared states of a Mercenaries type, in .ot order: encounter_state, hired_state, leavetalk_enabled, light.</summary>
    public static readonly int[] MetStates = [1, 0, 0, 1], TalkStates = [1, 0, 1, 1], CountdownStates = [7, 0, 1, 1],
        QuietStates = [7, 0, 0, 1], DuelStates = [2, 0, 0, 1], HiredStates = [0, 1, 0, 1],
        // encounter_state 8, "Party Member idle" in Mercenary.ot: the companions that wait beside the main Mercenary.
        PartyIdleStates = [8, 0, 0, 1],
        // hired_state 2, "Inactive follower e.g. town or hideout" in Mercenary.ot: a permanent Mercenary at its standard.
        WaitingStates = [0, 2, 0, 1],
        // encounter_state 3, "Duel failed": the client plays the Mercenary's beat-player line and hides its minimap icon.
        FailedStates = [3, 0, 0, 1];

    /// <summary>The actor skill id of a duel body's EASMercenaryPortalOut: above every kit (0x4000+) and combo child (0x4400+) id,
    /// since the client binary-searches the actor's skills by id.</summary>
    public const ushort PortalOutSkillId = 0x4ff0;
    internal const ushort LandingFireSlamSkillId = 0x4fef;

    /// <summary>The frames, counted from the duel choice, of the second mark, the quiet state and the switch to the duel.</summary>
    public static readonly int[] CountdownFrames = [18, 24, 54];

    /// <summary>One frame in seconds (30 fps).</summary>
    public const double FrameSeconds = 1.0 / 30;
}
