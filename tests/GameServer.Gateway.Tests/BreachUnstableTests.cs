using GameServer.Modules.Breach;

namespace GameServer.Gateway.Tests;

/// <summary>
/// An Unstable Breach's 3.27 lifecycle: the time bar filling does not stabilise it, only the kills do; a stabilised
/// Breach that rolls its boss stays open until its final group is dead, one without closes at once; then it pays out and
/// closes over the measured 5 s close, taking its monsters still standing with it.
/// </summary>
public sealed class BreachUnstableTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task Extra_seconds_extend_only_the_end_of_an_unstable_breach(int extraSeconds)
    {
        await using var area = await BreachArea.Open();
        area.Instance.AreaStats(() => new Dictionary<uint, int> { [Stat.MapUnstableBreachAdditionalXSecondsBeforeCollapse] = extraSeconds });
        var encounter = new BreachEncounter();
        await encounter.Populate(new AreaPopulated(area.A, area.Level, 7, []));
        var breach = Assert.Single(encounter.Of(area.Instance)!.Breaches);
        area.A.Walk.Teleport(breach.X, breach.Y, Game.AreaTime(area.A));
        await encounter.Step(area.A);

        breach.TouchedAt = Game.AreaTime(area.A) - 17.2;
        await encounter.Step(area.A);
        Assert.InRange(breach.TimeBar, 0.49, 0.51);

        breach.TouchedAt = Game.AreaTime(area.A) - 60.5;
        await encounter.Step(area.A);
        Assert.Equal(extraSeconds == 0 ? BreachTables.Closing : BreachTables.Expanding, breach.State);
        if (extraSeconds > 0)
        {
            breach.TouchedAt = Game.AreaTime(area.A) - 65.5;
            await encounter.Step(area.A);
            Assert.Equal(BreachTables.Expanding, breach.State);
            breach.TouchedAt -= 1;
            await encounter.Step(area.A);
            Assert.Equal(BreachTables.Closing, breach.State);
        }
    }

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

            // The time bar full with no kill: still unstable, nothing on the kill bar.
            breach.TouchedAt -= 40;
            await encounter.Step(area.A);
            Assert.Equal(1.0, breach.TimeBar, 3);
            Assert.Equal(BreachTables.Expanding, breach.State);
            Assert.Equal(0f, breach.LastProgress);

            // The kills stabilise it; nothing is paid yet.
            breach.Kills = 30;
            breach.KillScore = 965;
            await encounter.Step(area.A);
            Assert.Equal(BreachTables.Enraged, breach.State);
            Assert.True(breach.Stabilised);
            Assert.False(breach.CompletionAwarded);

            // With its boss rolled, it stays open (enraged) while its final group lives.
            breach.Since -= BreachTables.EnragedSeconds;
            if (breach.FinalMonsters.Count > 0)
            {
                await encounter.Step(area.A);
                Assert.Equal(BreachTables.Enraged, breach.State);
                Assert.False(breach.CompletionAwarded);
                foreach (uint id in breach.FinalMonsters)
                {
                    var m = area.A.Area.Monsters[id];
                    m.Life = 0;
                    m.Dead = true;
                }
            }

            // It pays out and closes, its hand and its monsters going after the 5 s close.
            await encounter.Step(area.A);
            Assert.True(breach.CompletionAwarded);
            Assert.Equal(BreachTables.ClosingEnraged, breach.State);
            Assert.False(breach.Gone);
            breach.Since -= BreachTables.RemoveAfter;
            await encounter.Step(area.A);
            Assert.True(breach.Gone);
            Assert.False(area.A.Area.Objects.Has(breach.Initiator));
            Assert.Empty(breach.Monsters);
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
