using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string BloodlineEligiblePrefix = "Bloodline.Eligible.";
    const string ValidForBloodlineFlag = "ValidForBloodlineAscendancy";

    /// <summary>Snapshots every player present in <paramref name="triggerPlayer"/>'s instance/area when a Bloodline
    /// encounter completes so only those present may unlock or switch to that Bloodline at its altar.</summary>
    public static void RecordBloodlineDefeat(Player triggerPlayer, byte row, IEnumerable<Player>? extraPresent = null)
    {
        if (row == 0 || triggerPlayer.Instance is not { } instance) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (CharacterName(triggerPlayer) is { Length: > 0 } triggerName) names.Add(triggerName);
        foreach (var peer in AreaPlayers(triggerPlayer))
        {
            if (ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea
                && CharacterName(peer) is { Length: > 0 } name)
                names.Add(name);
        }
        if (extraPresent is not null)
        {
            foreach (var peer in extraPresent)
            {
                if (!peer.Closed && !peer.LeavingArea && CharacterName(peer) is { Length: > 0 } name)
                    names.Add(name);
            }
        }
        if (names.Count == 0) return;
        // First completion snapshots the eligible party; latecomers cannot join it afterwards.
        instance.ContentState.TryAdd(BloodlineEligiblePrefix + row, string.Join('\n', names));
    }

    /// <summary>Whether <paramref name="player"/> was present when the encounter for Bloodline <paramref name="row"/>
    /// was completed in the current instance.</summary>
    public static bool CanUseBloodlineAltar(Player player, byte row)
    {
        if (row == 0 || player.Instance is not { } instance) return false;
        if (!instance.ContentState.TryGetValue(BloodlineEligiblePrefix + row, out string? raw) || string.IsNullOrEmpty(raw))
            return false;
        string name = CharacterName(player);
        if (string.IsNullOrEmpty(name)) return false;
        foreach (string entry in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (string.Equals(entry, name, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Opens a Bloodline altar's Descendancy selector if <paramref name="player"/> was present at defeat,
    /// persisting the unlock on the character.</summary>
    public static async Task<bool> TryOpenBloodlineAltar(Player player, byte row)
    {
        if (!CanUseBloodlineAltar(player, row))
        {
            if (player.Connection.PlayerSent && !player.Closed)
                await Send(player, InstanceChat.ChatLine("You must be present when the encounter is completed to use this altar."),
                    "0x0017 bloodline altar refused");
            return false;
        }
        if (!string.IsNullOrEmpty(player.Character.Name))
        {
            CharacterSaves.UnlockDescendancy(CharacterName(player), row);
            player.Character.UnlockedDescendancies.Add(row);
            if (!ClientHasQuestFlag(player, ValidForBloodlineFlag))
                await SetQuestFlags(player, [ValidForBloodlineFlag]);
        }
        else
            player.Character.UnlockedDescendancies.Add(row);
        await OpenDescendancySelector(player, row);
        return true;
    }
}
