using GameServer.Core.World;

public static partial class Game
{
    const string HeraldHiveEffect = "HeraldOfTheBreach";
    const ushort HivePressureBuff = 349;
    const string HivePulseArt = "Metadata/Effects/Microtransactions/Misc/uniques/SovereignAmalgamate/AOs/SA_BreachPulse.ao";

    sealed class HeraldHiveState(ushort skill, ushort buff, int maximum, int frequencyPerStack, double interval, double now)
    {
        public readonly ushort Skill = skill, Buff = buff;
        public readonly int Maximum = maximum, FrequencyPerStack = frequencyPerStack;
        public readonly double Interval = interval;
        public double UpdatedAt = now, NextDecay, Progress;
        public int Pressure, ShownPressure;
        public ushort PressureBuff;
    }

    static readonly Store<Player, HeraldHiveState> HeraldHive = new();
    static volatile bool AnyHeraldHive;

    static void ClearHeraldHiveLocked(Player player)
    {
        if (!HeraldHive.TryGetValue(player, out var state)) return;
        ReservationStackBuffLocked(player, ref state.PressureBuff, ref state.ShownPressure, 0, HivePressureBuff);
        HeraldHive.Remove(player);
    }

    static void GainHeraldHivePressureLocked(Player player, int amount = 1)
    {
        if (!AnyHeraldHive || !HeraldHive.TryGetValue(player, out var state) || player.PlayerLife == 0) return;
        double now = AreaTime(player);
        UpdateHeraldHivePressure(state, now);
        if (state.Pressure >= state.Maximum) return;
        int pressure = Math.Min(state.Maximum, state.Pressure + amount);
        state.NextDecay = state.Pressure == 0 ? now + DecayInterval(pressure)
            : Math.Min(state.NextDecay, now + DecayInterval(pressure));
        state.Pressure = pressure;
    }

    static double DecayInterval(int pressure) => Math.Max(.05, 1d / Math.Max(1, pressure));

    static void UpdateHeraldHivePressure(HeraldHiveState state, double now)
    {
        void Advance(double to)
        {
            if (to <= state.UpdatedAt) return;
            double rate = 1 + state.Pressure * state.FrequencyPerStack / 100d;
            state.Progress += (to - state.UpdatedAt) * rate;
            state.UpdatedAt = to;
        }
        while (state.Pressure > 0 && now >= state.NextDecay)
        {
            Advance(state.NextDecay);
            state.Pressure--;
            // Use the increasing Virulence decay model until the retail server's exact curve is known.
            state.NextDecay += DecayInterval(state.Pressure);
        }
        Advance(now);
    }

    static void TickHeraldHiveLocked(Player player, double now)
    {
        if (player.PlayerLife == 0 || InTown(player)
            || player.Auras.Count == 0 || ReservationAura(player, HeraldHiveEffect) is not { AffectsSelf: true } aura)
        {
            ClearHeraldHiveLocked(player);
            return;
        }
        if (!HeraldHive.TryGetValue(player, out var state) || state.Skill != aura.SkillId || state.Buff != aura.Buff)
        {
            ClearHeraldHiveLocked(player);
            player.Area.Buffs.Clear(player.Id, HivePressureBuff, player.Id);
            int limit = ReservationStat(player, aura, Stat.MaximumOtherwordlyPressureStacks);
            int frequency = ReservationStat(player, aura, Stat.HeraldOfTheBreachPulseFrequencyPlusPctPerOtherworldlyPressure);
            int interval = ReservationStat(player, aura, Stat.BaseHeraldOfTheBreachPulseDelayMs);
            if (limit <= 0 || interval <= 0) return;
            state = new(aura.SkillId, aura.Buff, limit, frequency, interval / 1000d, now);
            HeraldHive.Add(player, state);
            AnyHeraldHive = true;
        }
        UpdateHeraldHivePressure(state, now);
        ReservationStackBuffLocked(player, ref state.PressureBuff, ref state.ShownPressure, state.Pressure, HivePressureBuff);
        if (state.Progress < state.Interval) return;
        state.Progress %= state.Interval;

        var at = player.Walk.Position(now);
        var skill = SupportedSkill(player, aura.SkillId);
        if (!skill.RequirementsMet || skill.Effect != aura.Effect) return;
        var stats = CharacterPlayerStats(player);
        int radius = (int)ReservationRadius(player, aura, 30, skill, stats);
        ShowReservationArtLocked(player, at, HivePulseArt, AreaArtScale(radius, HivePulseArt), .5);
        ReservationDamageLocked(player, aura, at, now);
        var session = ProjectilesFor(player);
        session.Enqueue(() => session.Active && !player.LeavingArea && player.PendingTransfer is null
            ? CampaignChests.OpenNear(player, at, radius, breakablesOnly: true) : Task.CompletedTask);
    }
}
