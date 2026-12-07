using Outcome = ChargeGains.Outcome;
using Gain = ChargeGains.Gain;

namespace GameServer.Gateway.Tests;

// Reference roll from main (#1668), independent of both the compiled world rows and their executor.
internal static class ChargeWorldRuleReference
{
    internal static readonly uint[] StatsUnderTest =
        [.. LegacyChargeRules.Rules.Select(rule => rule.Stat).Append(Stat.GainXPowerChargesOnCastingASpell).Distinct()];

    internal static List<Gain> Roll(ChargeEvent e, Func<uint, int> get, WeaponProfile weapon, Random rng)
    {
        var gains = new List<Gain>();
        var skill = e switch { ChargeEvent.Hit h => h.Skill, ChargeEvent.Kill k => k.Skill, ChargeEvent.Stun s => s.Skill, _ => null };
        foreach (var rule in LegacyChargeRules.Rules)
        {
            if (!rule.When(e, weapon)) continue;
            int value = get(rule.Stat) + (skill?.Invoke(rule.Stat) ?? 0);
            int chance = rule.Flag ? (value != 0 ? 100 : 0) : value;
            if (chance <= 0 || (chance < 100 && rng.Next(100) >= chance)) continue;
            var type = rule.Type ?? (ChargeType)rng.Next(3);
            string source = Program.Stats.Name(rule.Stat);
            gains.Add(rule.Does switch
            {
                Outcome.LoseAll => new(type, Gain.All, source),
                Outcome.LoseOne => new(type, -1, source),
                Outcome.ToMaximum => new(type, 1, source, ToMaximum: true),
                _ => new(type, 1, source),
            });
        }
        if (e is ChargeEvent.Hit { Primary: true, SkillEffect: "Frenzy" })
            gains.Add(new(ChargeType.Frenzy, 1, "Frenzy hit"));
        if (e is ChargeEvent.SkillUse { Spell: true } && get(Stat.GainXPowerChargesOnCastingASpell) is int count and > 0)
            gains.Add(new(ChargeType.Power, count, Program.Stats.Name(Stat.GainXPowerChargesOnCastingASpell)));
        return gains;
    }
}
