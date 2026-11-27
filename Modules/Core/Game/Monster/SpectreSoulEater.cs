using GameServer.Core.World;

public static partial class Game
{
    sealed class SpectreSoulEater(Player owner)
    {
        public Player Owner { get; } = owner;
        public SoulEaterState Souls { get; } = new();
        public double Until;
    }

    static readonly RuleTable<GameArea, Dictionary<GolemState.Golem, SpectreSoulEater>> SpectreSoulEaters = new();

    static void GainSpectreSoulEaterOnKillLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (fighter.Definition.Kind != "Spectre" || fighter.Monster.Dead || !GolemCurrent(player, fighter)) return;
        int chance = PlayerStatValues(player).GetValueOrDefault(Stat.SpectresGainSoulEaterFor20SecondsOnKillPctChance);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var active = SpectreSoulEaters.GetOrCreateValue(player.Area);
        lock (active)
        {
            if (!active.TryGetValue(fighter, out var effect) || now >= effect.Until)
                active[fighter] = effect = new(player);
            effect.Until = now + 20;
        }
        player.Area.Buffs.Set(fighter.Id, new(SoulEaterAuraRow, fighter.Id, U68: Buff.Seconds(20), AuraSource: true));
    }

    static void FeedSpectreSoulEatersLocked(GameArea area, (int X, int Y) deathAt, double now)
    {
        if (!SpectreSoulEaters.TryGetValue(area, out var active)) return;
        lock (active)
            foreach (var (fighter, effect) in active)
            {
                if (now >= effect.Until || fighter.Monster.Dead || !GolemCurrent(effect.Owner, fighter))
                {
                    active.Remove(fighter);
                    area.Buffs.Clear(fighter.Id, SoulEaterAuraRow, fighter.Id, auraSource: true);
                    continue;
                }
                if (Dist(fighter.Monster.Walk.Position(now), deathAt) <= SoulEaterRadius)
                    effect.Souls.Soul(now);
            }
    }

    static int SpectreSoulStacksLocked(Player player, GolemState.Golem fighter, double now)
    {
        if (fighter.Definition.Kind != "Spectre" || !SpectreSoulEaters.TryGetValue(player.Area, out var active)) return 0;
        lock (active)
        {
            if (!active.TryGetValue(fighter, out var effect)) return 0;
            if (now < effect.Until) return effect.Souls.Stacks(now);
            ClearSpectreSoulEaterLocked(player, fighter);
            return 0;
        }
    }

    static void ClearSpectreSoulEaterLocked(Player player, GolemState.Golem fighter)
    {
        if (!SpectreSoulEaters.TryGetValue(player.Area, out var active)) return;
        lock (active)
            if (active.Remove(fighter)) player.Area.Buffs.Clear(fighter.Id, SoulEaterAuraRow, fighter.Id, auraSource: true);
    }

    static int MinionSoulStacksLocked(Player player, GolemState.Golem fighter, double now) =>
        Math.Min(SoulEaterState.MaximumStacks, (fighter.DevouredSouls?.Stacks(now) ?? 0) + SpectreSoulStacksLocked(player, fighter, now));
}
