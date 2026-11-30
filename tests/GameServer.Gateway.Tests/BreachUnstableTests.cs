using GameServer.Modules.Breach;

namespace GameServer.Gateway.Tests;

/// <summary>
/// An Unstable Breach's 3.29 lifecycle: the ring reaching its full radius does not stabilise it, only the kills do; a
/// stabilised Breach releases its final group at the hand and stays open until they are dead; then it pays out and
/// closes over the measured 5 s close.
/// </summary>
public sealed class BreachUnstableTests
{
    [Fact]
    public async Task Only_kills_stabilise_a_breach_and_it_completes_when_its_final_group_is_dead()
    {
        var saved = SystemSettings.Default.Values;
        SystemSettings.Default.Replace(new Dictionary<string, double>(saved, StringComparer.OrdinalIgnoreCase) { ["breach_enrage"] = 1 });
        try
        {
            await using var area = await BreachArea.Open();
            var encounter = new BreachEncounter();
            Assert.Null(await encounter.Populate(new AreaPopulated(area.A, area.Level, 7, [])));
            var breach = Assert.Single(encounter.Of(area.Instance)!.Breaches);
            area.A.Walk.Teleport(breach.X, breach.Y, Game.AreaTime(area.A));
            await encounter.Step(area.A);
            Assert.Equal(BreachTables.Expanding, breach.State);

            // Past the ramp's end (172 steps of 0.2 s) with no kill: still unstable, the ring at its full radius.
            breach.TouchedAt -= 40;
            await encounter.Step(area.A);
            Assert.Equal(BreachRulesets.Steps, breach.Ramp);
            Assert.Equal(BreachTables.Expanding, breach.State);
            Assert.Equal(0f, breach.LastProgress);

            // The kills stabilise it: the final group is released and nothing is paid yet.
            breach.Kills = 30;
            breach.KillScore = 965;
            await encounter.Step(area.A);
            Assert.Equal(BreachTables.Enraged, breach.State);
            Assert.True(breach.Stabilised);
            Assert.NotEmpty(breach.FinalMonsters);
            Assert.False(breach.CompletionAwarded);

            // It stays open (enraged) while its final group lives.
            breach.Since -= BreachTables.EnragedSeconds;
            await encounter.Step(area.A);
            Assert.Equal(BreachTables.Enraged, breach.State);
            Assert.All(breach.FinalMonsters, id => Assert.True(area.A.Area.Monsters.ContainsKey(id)));
            Assert.False(breach.CompletionAwarded);

            // The final group dies: the Breach pays out and closes, its hand going after the 5 s close.
            foreach (uint id in breach.FinalMonsters)
            {
                var m = area.A.Area.Monsters[id];
                m.Life = 0;
                m.Dead = true;
            }
            await encounter.Step(area.A);
            Assert.True(breach.CompletionAwarded);
            Assert.Equal(BreachTables.ClosingEnraged, breach.State);
            Assert.False(breach.Gone);
            breach.Since -= BreachTables.RemoveAfter;
            await encounter.Step(area.A);
            Assert.True(breach.Gone);
            Assert.False(area.A.Area.Objects.Has(breach.Initiator));
            // An Unstable Breach has no Hive stabiliser and no chests of its own.
            Assert.Empty(breach.Stabilisers);
            Assert.Empty(breach.Chests);
        }
        finally
        {
            SystemSettings.Default.Replace(saved);
        }
    }
}
