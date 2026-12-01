using System.Text.Json;

namespace GameServer.Modules.Ultimatum;

/// <summary>The Trialmaster's next greeting remembers an early cash-out or a streak of finished trials.</summary>
public readonly record struct TrialmasterHistory(int Streak, int WithdrawnRound)
{
    const string SaveKey = "Ultimatum.TrialmasterHistory";

    static TrialmasterHistory Read(string? saved) =>
        saved is null ? default : JsonSerializer.Deserialize<TrialmasterHistory>(saved);

    public static TrialmasterHistory For(string character) => Read(CharacterSaves.ModuleData(character, SaveKey));

    public static void Withdraw(string character, int round) =>
        CharacterSaves.ChangeModuleData(character, SaveKey, _ => JsonSerializer.Serialize(new TrialmasterHistory(0, round)));

    public static int Finish(string character, bool won)
    {
        int previous = 0;
        CharacterSaves.ChangeModuleData(character, SaveKey, saved =>
        {
            previous = Read(saved).Streak;
            // All streaks of five or more in either direction have the same client lines.
            int next = won ? Math.Clamp(previous + 1, 1, 5) : Math.Clamp(previous - 1, -5, -1);
            return JsonSerializer.Serialize(new TrialmasterHistory(next, 0));
        });
        return previous;
    }
}
