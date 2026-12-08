public static partial class Game
{
    internal const string HybridWidowArea = "MapWorldsArachnidTomb";
    static readonly RuleTable<SpawnedMonster, WidowState> HybridWidowForms = new();

    sealed class WidowState
    {
        public double Until;
        public double SpeedFactor = 1;
    }

    internal static async Task BeginHybridWidowForm(Player player, uint id, SpawnedMonster boss, int action)
    {
        if (player.Layout.Id != HybridWidowArea) return;
        var stats = GolemData.Skill(SkillsFor(player), MonsterSkills.HybridWidowWeb, boss.Level).Stats;
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (duration <= 0) return;

        using (ProjectileMutation(player))
        {
            if (!MonsterActionCurrent(player, id, boss, action)) return;
            var state = HybridWidowForms.GetValue(boss, _ => new());
            double now = AreaTime(player);
            double factor = 1 + stats.GetValueOrDefault(Stat.MovementVelocityWhileSpiderPlusPct) / 100d;
            boss.Walk.SetSpeed(boss.Walk.Speed / state.SpeedFactor * factor, now);
            boss.FormPhasesThroughBodies = stats.GetValueOrDefault(Stat.PhaseThroughObjectsWhileSpider) != 0;
            state.SpeedFactor = factor;
            state.Until = now + duration;
            boss.LastTarget = null;
        }
        await CampaignBossHelpers.SetMonsterTransition(player, id, boss, 2, "[Hybrid Widow] spider form");
    }

    internal static async Task TickHybridWidow(Player player)
    {
        if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea || !IsMonsterRunner(player)) return;
        var found = player.Area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == 2606 && !entry.Value.Dead);
        if (found.Value is not { } boss || !MonsterPresent(player, found.Key, boss)) return;
        var state = HybridWidowForms.GetValue(boss, _ => new());
        double now = AreaTime(player);
        if (state.Until == 0 || now < state.Until) return;
        using (ProjectileMutation(player))
        {
            boss.FormPhasesThroughBodies = false;
            boss.Walk.SetSpeed(boss.Walk.Speed / state.SpeedFactor, now);
            boss.LastTarget = null;
            state.SpeedFactor = 1;
            state.Until = 0;
        }
        await CampaignBossHelpers.SetMonsterTransition(player, found.Key, boss, 1, "[Hybrid Widow] spider form ends");
    }
}

public static partial class MonsterSkills
{
    internal const int HybridWidowWeb = 6233;
}
