using GameServer.Core.Protocol.Instance;

// The Delirious bloodline notables and Innsbury Edge (unique_insanity_do_weird_things): the character
// now and then gains one harmless, ominous insanity chat line in its own chat (PR 2490).
// Only the chat-line effects are in scope; the body double, the level-up animation, the death scream
// and corpse copy and the crab arm of Tide Caller are out of range, as the brief decides.
// One line every 5 to 15 minutes (uniform, the area's own seeded Random), one line per effect; the
// line goes to that player only, through its own outbox, never the area or the party.
public static partial class Game
{
    // The six InsaneMessage texts (ClientStrings rows 2265..2270), verbatim.
    static readonly string[] InsaneMessages =
    [
        "You feel a cool breath caressing your neck...",
        "You are being watched...",
        "You have left something of great value in the dust...",
        "Something moves in the shadows...",
        "It is waiting for you... beyond the Forbidden Door... in the Place That Must Not Be Looked Upon.",
        "You hear a sound in the distance.",
    ];

    // The ten InsaneWorldArea names (ClientStrings rows 2254..2263), verbatim. Ruthless is the fixed difficulty (row 2264).
    static readonly string[] InsaneAreas =
    [
        "Maw of Madness", "Brink of the Void", "Sea of Souls", "Hedge Maze Sewers", "The Coves",
        "Chamber of Sins (Level 3)", "The Pens", "Merveil's Dream", "The Ossuary", "The Fishyards",
    ];

    const double InsanityDelayMinSeconds = 300.0;
    const double InsanityDelayMaxSeconds = 900.0;

    static bool HasInsanityStat(Player player) =>
        CharacterPlayerStats(player).GetValueOrDefault(Stat.UniqueInsanityDoWeirdThings) != 0;

    // One wait per area stay, armed when the stat is on at the entry (the same call the area entry makes) or when the
    // stat comes on inside the area (a notable allocated, Innsbury Edge equipped: PlayerStatsUpdated reconciles).
    sealed class InsanityWait { public bool Armed; }
    static readonly RuleTable<PlayerUpdatesState, InsanityWait> InsanityWaits = new();

    // The first wait of a player entering an area with the stat on. The keep test (PlayerUpdatesCurrent)
    // retires the timer on area change, death and disconnect, exactly like the other per-area timers.
    static void StartInsanityEffects(Player player, PlayerUpdatesState state)
    {
        if (!HasInsanityStat(player)) return;
        var wait = InsanityWaits.GetOrCreateValue(state);
        if (wait.Armed) return;
        wait.Armed = true;
        ScheduleInsanityEffect(player, state, NextInsanityDelay(AreaRng(player)));
    }

    // The stat came on inside the area: the same first wait as at the entry, once.
    static void ReconcileInsanityEffects(Player player)
    {
        if (player.PlayerUpdatesState is PlayerUpdatesState state && PlayerUpdatesCurrent(player, state))
            StartInsanityEffects(player, state);
    }

    static double NextInsanityDelay(Random rng) => InsanityDelayMinSeconds + rng.NextDouble() * (InsanityDelayMaxSeconds - InsanityDelayMinSeconds);

    static void ScheduleInsanityEffect(Player player, PlayerUpdatesState state, double seconds)
    {
        AfterAsPlayer(player, seconds, async player =>
        {
            if (player.Closed || player.LeavingArea || player.Paused) return;
            if (!PlayerUpdatesCurrent(player, state)) return;
            if (!HasInsanityStat(player))                  // the stat went away (refund, item removed): no line, no reschedule
            {
                InsanityWaits.GetOrCreateValue(state).Armed = false;
                return;
            }
            await FireInsanityEffect(player);
            if (player.Closed || player.LeavingArea || !PlayerUpdatesCurrent(player, state)) return;
            ScheduleInsanityEffect(player, state, NextInsanityDelay(AreaRng(player)));
        });
    }

    static async Task FireInsanityEffect(Player player)
    {
        var rng = AreaRng(player);
        int pick = rng.Next(100);
        int level = GameServer.Core.World.Progression.LevelFor(player.Character.Experience, CharacterStats.LevelStarts);
        string name = CharacterName(player);
        if (pick < 60)
        {
            // (a) one of the six InsaneMessage texts: 60%
            string lineText = InsaneMessages[rng.Next(InsaneMessages.Length)];
            await Send(player, InstanceChat.ChatLine(lineText), $"insanity 0x0017 chat line \"{lineText}\"");
            return;
        }
        if (pick < 75)
        {
            if (level >= 2)
            {
                // (b) the fake level line, at level 2 or more: 15%
                string levelLine = $"{name} ({ClassDisplayName(player)}) is now level {level - 1}";
                await Send(player, InstanceChat.ChatLine(levelLine), $"insanity 0x0017 chat line \"{levelLine}\"");
                return;
            }
            // (b) would have been chosen at level 1: the level line is not chosen (no "is now level 0"); the player gets (a) instead.
            string fallbackLine = InsaneMessages[rng.Next(InsaneMessages.Length)];
            await Send(player, InstanceChat.ChatLine(fallbackLine), $"insanity 0x0017 chat line \"{fallbackLine}\"");
            return;
        }
        if (pick < 90)
        {
            // (c) the fake First-to-Enter line: 15%
            string area = InsaneAreas[rng.Next(InsaneAreas.Length)];
            string enterLine = rng.Next(2) == 0
                ? $"{name} is the first character to enter {area} in Ruthless!"
                : $"{name} is the first character to enter {area}!";
            await Send(player, InstanceChat.ChatLine(enterLine), $"insanity 0x0017 chat line \"{enterLine}\"");
            return;
        }
        // (d) the fake death line, through the same death message the real death uses: 10%
        await Send(player, InstanceProtocol.DeathMessage(name), $"insanity 0x0018 death line \"{name}\"");
    }
}
