using GameServer.Core.Protocol.Instance;
using Rule = ChargeGains.Rule;
using Outcome = ChargeGains.Outcome;

// The original player charge mappings. Game_EFFECT_RULES=0 keeps these available while each family migrates.
internal static class LegacyChargeRules
{
    static bool RareOrUnique(MonsterRarity r) => r is MonsterRarity.Rare or MonsterRarity.Unique;

    static readonly Rule[] LegacyKillChances =
    [
        // On kill
        new(Stat.EnduranceChargeOnKillPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Kill),
        new(Stat.AddFrenzyChargeOnKillPctChance, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Kill),
        new(Stat.AddPowerChargeOnKillPctChance, ChargeType.Power, (e, _) => e is ChargeEvent.Kill),
    ];

    static readonly Rule[] AdditionalKillRules =
    [
        new(Stat.AddEnduranceChargeOnKill, ChargeType.Endurance, (e, _) => e is ChargeEvent.Kill, Flag: true),
        new(Stat.AddFrenzyChargeOnKill, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Kill, Flag: true),
        new(Stat.PowerFrenzyOrEnduranceChargeOnKillPct, null, (e, _) => e is ChargeEvent.Kill),
    ];

    static readonly Rule[] LegacyConditionalKillChances =
    [
        new(Stat.EnduranceChargeOnKillPercentChanceWhileHoldingShield, ChargeType.Endurance, (e, w) => e is ChargeEvent.Kill && w.Shield),
        new(Stat.AddFrenzyChargeOnKillPctChanceWhileDualWielding, ChargeType.Frenzy, (e, w) => e is ChargeEvent.Kill && w.DualWield),
        new(Stat.ChanceToGainPowerChargeOnKillingFrozenEnemyPct, ChargeType.Power, (e, _) => e is ChargeEvent.Kill { Frozen: true }),
        new(Stat.ChanceToGainFrenzyChargeOnKillingFrozenEnemyPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Kill { Frozen: true }),
        // On kill, by the poisons on the enemy (Maligaro's Cruelty)
        new(Stat.GainFrenzyChargeOnKillVsEnemiesWith5PlusPoisonsPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Kill { Poisons: >= 5 }),
        new(Stat.GainPowerChargeOnKillVsEnemiesWithLessThan5PoisonsPct, ChargeType.Power, (e, _) => e is ChargeEvent.Kill { Poisons: < 5 }),
    ];

    static readonly Rule[] LegacyHitChances =
    [
        // Once per skill use (primary hit only): Flicker Strike's 15% and other on-skill-hit frenzy chances
        // cannot grant multiple charges from one swing hitting several enemies (Ancestral Call + Melee Splash).
        new(Stat.AddFrenzyChargeOnSkillHitPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { Primary: true }),
        new(Stat.AddPowerChargeOnHitPct, ChargeType.Power, (e, _) => e is ChargeEvent.Hit),
        new(Stat.AddPowerChargeOnSkillHitPct, ChargeType.Power, (e, _) => e is ChargeEvent.Hit),
    ];

    static readonly IReadOnlyList<Rule> OtherRules =
    [
        new(Stat.GainFrenzyChargeOnHitWhileBleeding, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { SelfBleeding: true }, Flag: true),
        new(Stat.GainFrenzyChargeOnHittingRareOrUniqueEnemyPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit h && RareOrUnique(h.Rarity)),
        new(Stat.ChanceToGainPowerChargeOnRareOrUniqueEnemyHitPct, ChargeType.Power, (e, _) => e is ChargeEvent.Hit h && RareOrUnique(h.Rarity)),
        // On critical strike
        new(Stat.AddPowerChargeOnCriticalStrikePct, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { Critical: true }),
        new(Stat.ChanceToGainEnduranceChargeOnCritPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Hit { Critical: true }),
        new(Stat.ChanceToGainEnduranceChargeOnMeleeCritPct, ChargeType.Endurance, (e, w) => e is ChargeEvent.Hit { Critical: true } h && ChargeGains.Melee(h, w)),
        new(Stat.GainFrenzyChargeOnCriticalStrikePct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { Critical: true }),
        new(Stat.AddFrenzyChargeOnCriticalStrike, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { Critical: true }, Flag: true),
        new(Stat.GainFrenzyChargePerEnemyYouCritPctChance, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { Critical: true }),
        new(Stat.GainPowerChargePerEnemyYouCrit, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { Critical: true }, Flag: true),
        new(Stat.GainPowerChargeOnCriticalStrikeWithWandsPct, ChargeType.Power, (e, w) => e is ChargeEvent.Hit { Critical: true, Spell: false } && w.Wand),
        // On non-critical strike
        new(Stat.GainPowerChargeOnNonCriticalStrikePct, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { Critical: false }),
        new(Stat.UniqueGainPowerChargeOnNonCrit, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { Critical: false }, Flag: true),
        new(Stat.PowerChargeOnNonCriticalStrikePctChanceWithClawsDaggers, ChargeType.Power,
            (e, w) => e is ChargeEvent.Hit { Critical: false, Spell: false } && (w.Claw || w.Dagger)),
        // When hit
        new(Stat.ChanceToGainEnduranceChargeWhenHitPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.WhenHit),
        new(Stat.AddFrenzyChargeWhenHitPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.WhenHit),
        new(Stat.ChanceToGainEnduranceChargeWhenYouStunEnemyPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Stun),
        // On block
        new(Stat.ChanceToGainEnduranceChargeOnBlockPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Block),
        new(Stat.ChanceToGainFrenzyChargeOnBlockPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Block),
        new(Stat.ChanceToGainFrenzyChargeOnBlockAttackPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Block { Spell: false }),
        new(Stat.PowerChargeOnBlockPctChance, ChargeType.Power, (e, _) => e is ChargeEvent.Block),
        new(Stat.ChanceToGainPowerChargeWhenBlockPct, ChargeType.Power, (e, _) => e is ChargeEvent.Block),
        new(Stat.PowerChargeOnSpellBlockPctChance, ChargeType.Power, (e, _) => e is ChargeEvent.Block { Spell: true }),
        new(Stat.GainRandomChargeOnBlock, null, (e, _) => e is ChargeEvent.Block, Flag: true),
        // More on hit, by the target's or the player's state
        new(Stat.AddEnduranceChargeOnSkillHitPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Hit),
        new(Stat.GainFrenzyChargeOnHittingUniqueEnemyPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { Rarity: MonsterRarity.Unique }),
        new(Stat.GainPowerChargeOnHitPctChanceAgainstFrozenEnemy, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { Frozen: true }),
        new(Stat.ChanceToGainEnduranceChargeOnHitPctVsBleedingEnemy, ChargeType.Endurance, (e, _) => e is ChargeEvent.Hit { Bleeding: true }),
        new(Stat.EnduranceChargeOnHitPctVsNoArmour, ChargeType.Endurance, (e, _) => e is ChargeEvent.Hit { NoArmour: true }),
        new(Stat.FrenzyChargeOnHitPctVsNoEvasionRating, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { NoEvasion: true }),
        new(Stat.GainFrenzyChargeOnHittingMarkedEnemyPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Hit { Marked: true }),
        new(Stat.GainPowerChargeOnHitWhileBleeding, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { SelfBleeding: true }, Flag: true),
        new(Stat.AddPowerChargeOnHitWhilePoisonedPct, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { SelfPoisoned: true }),
        // One skill's own (the enchantments): Holy Sweep on hit, Ice Spear on critical strike, Power Siphon's
        // additional charge on kill and Frenzy's additional charge.
        new(Stat.SweepAddEnduranceChargeOnHitPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Hit { SkillEffect: "Sweep" }),
        new(Stat.IceSpearPctChanceToGainPowerChargeOnCriticalStrike, ChargeType.Power,
            (e, _) => e is ChargeEvent.Hit { Critical: true, SkillEffect: "IceSpear" }),
        new(Stat.PowerSiphonPctChanceToGainPowerChargeOnKill, ChargeType.Power,
            (e, _) => e is ChargeEvent.Hit { Killed: true, SkillEffect: "PowerSiphon" }),
        new(Stat.FrenzyPctChanceToGainAdditionalFrenzyCharge, ChargeType.Frenzy,
            (e, _) => e is ChargeEvent.Hit { Primary: true, SkillEffect: "Frenzy" }),
        // "Lose all Power Charges on Critical Strike" (Romira's Banquet)
        new(Stat.UniqueLoseAllPowerChargesOnCrit, ChargeType.Power, (e, _) => e is ChargeEvent.Hit { Critical: true }, Flag: true,
            Does: Outcome.LoseAll),
        // On stun: any hit, or a melee one; Endurance Charge on Melee Stun's flag is the support's own (Stun.Skill)
        new(Stat.ChanceToGainPowerChargeOnStunPct, ChargeType.Power, (e, _) => e is ChargeEvent.Stun),
        new(Stat.ChanceToGainFrenzyChargeOnStunPct, ChargeType.Frenzy, (e, _) => e is ChargeEvent.Stun),
        new(Stat.ChanceToGainPowerChargeOnMeleeStunPct, ChargeType.Power, (e, _) => e is ChargeEvent.Stun { Melee: true }),
        new(Stat.GroundSlamChanceToGainEnduranceChargePctOnStun, ChargeType.Endurance,
            (e, _) => e is ChargeEvent.Stun { SkillEffect: "GroundSlam" or "VaalGroundSlam" }),
        new(Stat.GainEnduranceChargeOnMeleeStunPct, ChargeType.Endurance, (e, _) => e is ChargeEvent.Stun { Melee: true }),
        new(Stat.GainEnduranceChargeOnMeleeStun, ChargeType.Endurance, (e, _) => e is ChargeEvent.Stun { Melee: true }, Flag: true),
        // When hit: Ambu's Charge on a critical strike taken, Daresso's Defiance and the power one's losses
        new(Stat.GainMaximumEnduranceChargesWhenCritChancePct, ChargeType.Endurance, (e, _) => e is ChargeEvent.WhenHit { Critical: true },
            Does: Outcome.ToMaximum),
        new(Stat.UniqueLoseAllEnduranceChargesWhenHit, ChargeType.Endurance, (e, _) => e is ChargeEvent.WhenHit, Flag: true,
            Does: Outcome.LoseAll),
        new(Stat.UniqueLoseAPowerChargeWhenHit, ChargeType.Power, (e, _) => e is ChargeEvent.WhenHit, Flag: true, Does: Outcome.LoseOne),
        // "Lose all Power Charges when you Block" (Willclash)
        new(Stat.LoseAllPowerChargesOnBlock, ChargeType.Power, (e, _) => e is ChargeEvent.Block, Flag: true, Does: Outcome.LoseAll),
        // On using a skill: a Vaal skill (Yaomac's Accord), a curse (Anathema), a trap (Jaws of Agony)
        new(Stat.GainFrenzyPowerEnduranceChargesOnVaalSkillUse, ChargeType.Endurance, (e, _) => e is ChargeEvent.SkillUse { Vaal: true }, Flag: true),
        new(Stat.GainFrenzyPowerEnduranceChargesOnVaalSkillUse, ChargeType.Frenzy, (e, _) => e is ChargeEvent.SkillUse { Vaal: true }, Flag: true),
        new(Stat.GainFrenzyPowerEnduranceChargesOnVaalSkillUse, ChargeType.Power, (e, _) => e is ChargeEvent.SkillUse { Vaal: true }, Flag: true),
        new(Stat.GainPowerChargeOnVaalSkillUsePct, ChargeType.Power, (e, _) => e is ChargeEvent.SkillUse { Vaal: true }),
        new(Stat.GainPowerChargeOnCurseCastPct, ChargeType.Power, (e, _) => e is ChargeEvent.SkillUse { Curse: true }),
        new(Stat.GainPowerChargeWhenThrowingTrapPct, ChargeType.Power, (e, _) => e is ChargeEvent.SkillUse { Trap: true }),
    ];

    static readonly IReadOnlyList<Rule> LegacyHitRules = [.. LegacyHitChances, .. OtherRules];
    internal static readonly IReadOnlyList<Rule> Rules = [.. LegacyKillChances, .. AdditionalKillRules, .. LegacyConditionalKillChances, .. LegacyHitRules];

    internal static IReadOnlyList<Rule> For(ChargeEvent e) => e switch
    {
        ChargeEvent.Kill => Rules,
        ChargeEvent.Hit => LegacyHitRules,
        ChargeEvent.Block or ChargeEvent.WhenHit or ChargeEvent.SkillUse or ChargeEvent.Stun => OtherRules,
        _ => [],
    };
}
