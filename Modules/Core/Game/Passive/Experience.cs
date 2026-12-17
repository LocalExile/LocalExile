using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Modding;
using Progression = GameServer.Core.World.Progression;
using Rarity = GameServer.Core.Protocol.Instance.MonsterRarity;

public static partial class Game
{
    /// <summary>
    /// One kill's two experience values: the character's (with the level penalty) and the gems' base before that penalty
    /// (they gain 10% of it in <see cref="CommitGemExperience"/>). "Socketed gems gain 10% of the experience your
    /// character earns, before any level penalties"; items that increase experience gain reach both.
    /// </summary>
    public static (uint Character, uint Gems) KillExperience(IPlayer player, MonsterInfo monster, int baseExperience,
        int multiplierPercent, Rarity rarity, int playerLevel, int monsterLevel, double partyMultiplier = 1)
    {
        uint character = Progression.MonsterExperience(baseExperience, multiplierPercent, rarity, playerLevel, monsterLevel,
            partyMultiplier: partyMultiplier);
        uint beforePenalty = Progression.MonsterExperience(baseExperience, multiplierPercent, rarity, playerLevel,
            monsterLevel, levelPenalty: false, partyMultiplier: partyMultiplier);
        var owner = PlayerOf(player);
        // "Players gain no Experience" (map_no_experience_gain): a hard block, whatever increases experience gain.
        if (MapModsOf(owner)?.Get(Stat.MapNoExperienceGain) > 0) return (0, 0);
        // "#% increased Experience gain": one stat read per kill per player.
        if (PlayerStat(owner, Stat.ExperienceGainPlusPct) is int gain and not 0)
        {
            uint Scaled(uint xp) => (uint)Math.Clamp(xp * (100L + gain) / 100, 0, uint.MaxValue);
            (character, beforePenalty) = (Scaled(character), Scaled(beforePenalty));
        }
        return (GameEvents.RunExperience(owner, monster, character),
            GameEvents.RunExperience(owner, monster, beforePenalty));
    }

    public sealed class CharacterLevelUpdates
    {
        public readonly Lock Gate = new();
        public readonly SemaphoreSlim Auth = new(1, 1);
        public long Revision;
    }

    public static readonly ConcurrentDictionary<string, CharacterLevelUpdates> LevelUpdates = new(StringComparer.OrdinalIgnoreCase);
    sealed class LevelUpdatesSlot { public string Name = ""; public CharacterLevelUpdates Updates = null!; }
    static readonly RuleTable<Player, LevelUpdatesSlot> LevelUpdatesSlots = new();
    public static CharacterLevelUpdates LevelUpdatesFor(Player player)
    {
        string name = CharacterName(player);
        var slot = LevelUpdatesSlots.GetValue(player, static _ => new());
        if (StringComparer.OrdinalIgnoreCase.Equals(slot.Name, name) && slot.Updates is not null) return slot.Updates;
        slot.Name = name;
        slot.Updates = LevelUpdates.GetOrAdd(name, static _ => new());
        return slot.Updates;
    }

    public sealed record ExperienceChange(long Revision, uint Before, uint After, bool LevelChanged, bool Reset = false);

    // Call while holding the connection lock; an accepted death must not gain XP or publish a later level-up heal.
    public static bool HardcoreProgressBlocked(Player player) =>
        player.Character.Hardcore && (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded);

    // All production gains/resets serialize the shared XP ledger before publishing a connection copy.
    // Lock order is character XP -> connection -> database. No monitor is held across network waits.
    public static ExperienceChange? RecordExperienceGain(Player player, uint gain)
    {
        var updates = LevelUpdatesFor(player);
        lock (updates.Gate)
        {
            if (HardcoreProgressBlocked(player)) return null;
            var rules = LeagueFor(player).Rules;
            var (before, after) = CharacterSaves.AddExperience(CharacterName(player), player.Character.Experience,
                // An older area may have stale pools. Scale against the shared ledger's current level, not that copy.
                xp => Progression.AddExperience(xp, LeagueRules.Scale(gain,
                    rules.ExperienceMultiplier(Progression.LevelFor(xp, CharacterStats.LevelStarts))), CharacterStats.LevelStarts));
            if (after == before) return null;
            bool levelChanged = Progression.LevelFor(after, CharacterStats.LevelStarts) != player.Pools.Level;
            if (levelChanged) CharacterSaves.SaveExperience(CharacterName(player));
            player.Character.Experience = after;
            return new(++updates.Revision, before, after, levelChanged);
        }
    }

    public static (bool Spent, ExperienceChange? Change) ExchangeForExperience(Player player, uint gain, Func<bool> spend)
    {
        var updates = LevelUpdatesFor(player);
        lock (updates.Gate)
        {
            if (HardcoreProgressBlocked(player)) return (false, null);
            return Saves.Atomically<(bool, ExperienceChange?)>(() =>
            {
                if (!spend()) return (false, null);
                var change = RecordExperienceGain(player, gain);
                if (change is not null) CharacterSaves.SaveExperience(CharacterName(player));
                return (true, change);
            });
        }
    }

    public static uint CurrentExperience(Player player) =>
        CharacterSaves.Experience(CharacterName(player)) ?? player.Character.Experience;

    public static async Task<bool> PublishExperienceChange(Player player, ExperienceChange change, string why)
    {
        var updates = LevelUpdatesFor(player);
        await SendOwnWorldRecord(player, [], $"0x02bc current player experience ({why})", atGate: () =>
        {
            lock (updates.Gate)
            {
                if (HardcoreProgressBlocked(player)) return null;
                player.Character.Experience = CurrentExperience(player);
                return InstanceEntities.PlayerExperienceUpdate(player.Id, player.Character.Experience);
            }
        });
        int before, level;
        lock (updates.Gate)
        {
            if (HardcoreProgressBlocked(player)) return false;
            // Old-area gains share XP, not runtime pools. Even an obsolete event must reconcile this connection
            // from current XP; rejecting it outright could leave the live connection at an older level.
            player.Character.Experience = CurrentExperience(player);
            level = Progression.LevelFor(player.Character.Experience, CharacterStats.LevelStarts);
            bool currentReset = change.Reset && change.Revision == updates.Revision;
            if (!currentReset && level == player.Pools.Level) return false;
            before = CommitExperienceLevel(player, level);
        }
        await PublishLevelChange(player, before, level);
        return true;
    }

    public static async Task CompleteExperienceGain(Player player, ExperienceChange change, string why, Func<ControlRequest, Task<ControlResponse>>? control = null)
    {
        bool applied = await PublishExperienceChange(player, change, why);
        if (!change.LevelChanged && !applied) return;
        if (HardcoreProgressBlocked(player)) return;
        var result = await SynchronizeAccountLevel(player, control);
        if (!result.Ok) Console.WriteLine($"[gateway] {player.Connection.Remote} current level not saved to the account: {result.Error}");
    }

    /// <summary>Sets the character's level (<c>1..100</c>), persists its base experience, publishes 0x02bc/0x01b3/0x0033,
    /// fires <see cref="GameEvents.LevelUp"/> when raising level, and synchronizes Auth's <c>set_level</c>.</summary>
    public static async Task<bool> SetCharacterLevel(Player player, int level, string why = "level change",
        Func<ControlRequest, Task<ControlResponse>>? control = null)
    {
        if (level is < 1 or > 100) return false;
        var updates = LevelUpdatesFor(player);
        ExperienceChange? change;
        lock (updates.Gate)
        {
            if (HardcoreProgressBlocked(player)) return false;
            uint before = CurrentExperience(player), after = CharacterStats.ExperienceFor(level);
            CharacterSaves.SetExperience(CharacterName(player), after);
            player.Character.Experience = after;
            change = new(++updates.Revision, before, after, true, Reset: true);
        }
        await PublishExperienceChange(player, change, why);
        if (HardcoreProgressBlocked(player)) return false;
        if (player.Ticket != 0 || control is not null)
        {
            var result = await SynchronizeAccountLevel(player, control);
            if (!result.Ok) Console.WriteLine($"[gateway] {player.Connection.Remote} current level not saved to the account: {result.Error}");
        }
        return true;
    }

    // Auth has unconditional set_level writes. Serialize every Gateway producer for this character, including resets
    // and login repair, and correct an in-flight request if XP changed before its answer. Answers never apply a level.
    public static async Task<ControlResponse> SynchronizeAccountLevel(Player player,
        Func<ControlRequest, Task<ControlResponse>>? control = null)
    {
        var updates = LevelUpdatesFor(player);
        await updates.Auth.WaitAsync();
        try
        {
            while (true)
            {
                int level;
                lock (updates.Gate)
                {
                    CharacterSaves.SaveExperience(CharacterName(player));
                    level = Progression.LevelFor(CurrentExperience(player), CharacterStats.LevelStarts);
                }
                var request = new ControlRequest { Op = "set_level", Ticket = player.Ticket, Level = level };
                var result = await (control is null ? InstanceControl.CallAsync(request) : control(request));
                lock (updates.Gate)
                if (level == Progression.LevelFor(CurrentExperience(player), CharacterStats.LevelStarts)) return result;
            }
        }
        finally { updates.Auth.Release(); }
    }
}
