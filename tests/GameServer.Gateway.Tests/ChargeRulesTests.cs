using GameServer.Core.Protocol.Instance;

namespace GameServer.Gateway.Tests;

public sealed class ChargeRulesTests
{
    [Fact]
    public void ChargeGainsFollowEquipmentOnTheNextKill()
    {
        int conditionalChance(uint stat) => stat is Stat.EnduranceChargeOnKillPercentChanceWhileHoldingShield
            or Stat.AddFrenzyChargeOnKillPctChanceWhileDualWielding ? 100 : 0;
        var session = new ChargeSession();
        session.Observe(conditionalChance);
        var rng = new Random(1);
        void Kill(int tick, WeaponProfile weapon, int endurance, int frenzy, Func<uint, int>? skill = null)
        {
            session.Admit(tick, [new ChargeEvent.Kill(MonsterRarity.Normal, Skill: skill)],
                conditionalChance, () => weapon, alive: true, rng);
            Assert.Equal(endurance, session.Effective(ChargeType.Endurance));
            Assert.Equal(frenzy, session.Effective(ChargeType.Frenzy));
        }

        WeaponProfile shield = new() { Shield = true };
        Kill(1, shield, 1, 0);
        Kill(2, new() { DualWield = true }, 1, 1);
        Kill(3, new() { TwoHand = true }, 1, 1);
        Kill(4, shield, 3, 1, stat => stat == Stat.EnduranceChargeOnKillPct ? 100 : 0);
        CheckDeferredContacts();
    }

    static void CheckDeferredContacts()
    {
        using var fixture = new TriggeredSummonTests.Fixture(waiveRequirements: false);
        var player = fixture.Player;
        player.God = true;
        player.Clock.Stop();
        var target = new SpawnedMonster("target", new(105, 100, 0), 0, 0, 100) { Hostile = true };
        var items = Game.ItemsOf(player);
        var shield = ItemCatalog.Create(Program.Items.Find("Splintered Tower Shield")!);
        items.Put(PlayerInventories.Offhand2, new(2, 0, 0, shield));
        items.SwapWeaponSets();
        int chance = 100, periodic = 0;
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
        {
            if (ReferenceEquals(owner, player))
            {
                values[Stat.EnduranceChargeOnKillPercentChanceWhileHoldingShield] = chance;
                values[Stat.GainXRandomChargesEvery6Seconds] = periodic;
            }
            return values;
        });
        var skill = new Dictionary<uint, int> { [Stat.AddPowerChargeOnKillPctChance] = 50 };
        // Outside a cast, opaque hooks may change without a stat mark or a clock tick.
        Assert.Equal(100, Game.ChargeInputsAtContact(player).Values.GetValueOrDefault(Stat.EnduranceChargeOnKillPercentChanceWhileHoldingShield));
        chance = 19;
        Assert.Equal(19, Game.ChargeInputsAtContact(player).Values.GetValueOrDefault(Stat.EnduranceChargeOnKillPercentChanceWhileHoldingShield));
        chance = 100;
        using var cast = new Game.PlayerStatScope(player, fresh: true);
        _ = Game.CharacterPlayerStats(player);
        var session = Game.ChargesOf(player);
        var expected = new Random(1);
        var actual = new Random(1);

        // Guaranteed Endurance needs the shield, and the skill contributes one 50% Power roll.
        Game.ChargesOnKill(player, target, skill);
        items.SwapWeaponSets();
        chance = 0;
        skill.Clear();
        Game.ChargesOnKill(player, target, skill);
        // A command between the two eligible kills makes their execution order observable.
        session.Enqueue(new ChargeEvent.Set(ChargeType.Power, 0));
        skill[Stat.AddPowerChargeOnKillPctChance] = 50;
        Game.ChargesOnKill(player, target, skill);
        skill.Clear();

        var step = session.Step(1, _ => 0, () => default, alive: true, moving: false, inTown: true, actual);
        Assert.True(expected.Next(100) < 50);
        int last = expected.Next(100) < 50 ? 1 : 0;
        Assert.Equal(1, session.Effective(ChargeType.Endurance));
        Assert.Equal(last, session.Effective(ChargeType.Power));
        var powerLog = step.Log.Where(s => s.Contains("power", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Equal(2 + last, powerLog.Length);
        Assert.Contains("set to 0", powerLog[1]);
        Assert.Equal(expected.Next(), actual.Next());

        // Projectile reactions settle whenever a contact was queued, even when it grants no charge of
        // its own. A due random-type timer must draw from this contact's RNG at that boundary.
        session.Die();
        cast.Dispose();
        periodic = 1;
        Game.RaiseCombatEvent(player, new ChargeEvent.Hit(false, true, false, MonsterRarity.Normal)
            { PlayerStats = new Dictionary<uint, int>() });
        Assert.True(session.Pending);
        var atContact = Game.CharacterPlayerStats(player);
        session.Observe(atContact.GetValueOrDefault);
        session.Step(7, atContact.GetValueOrDefault, () => default, alive: true, moving: false, inTown: false, actual);
        var timed = Charges.Types[expected.Next(Charges.Types.Length)];
        Assert.Equal(1, session.Effective(timed));
        Assert.Equal(expected.Next(), actual.Next());

        // Bare contacts without an external stat provider may reuse the real timed gear snapshot
        // while the clock advances. Malachai's Mark changes the charge it grants exactly at six seconds.
        source.Dispose();
        const string moduleId = "charge-clock-passive-skills";
        player.LeagueModule = new(new("charge-clock", "Standard", false, false), new HashSet<string>([moduleId]));
        using var shippedPassives = GameEvents.PlayerStatSources.Add(moduleId, Game.WithPassiveGrantedSkillStats);
        Assert.Contains(GameEvents.PlayerStatSources.For(player), provider => provider == Game.WithPassiveGrantedSkillStats);
        var gloves = Game.Uniques.Create("Malachai's Mark", new Random(1))!;
        items.Add(PlayerInventories.Gloves, 0, 0, gloves);
        var clock = new AutomationTests.ManualClock(100);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            var first = Game.ChargeInputsAtContact(player);
            Assert.Equal(10, first.Values.GetValueOrDefault(Stat.AddEnduranceChargeOnSkillHitPct));
            clock.At += 0.5;
            var before = Game.ChargeInputsAtContact(player);
            Assert.Same(first.Values, before.Values);
            clock.At += 5.5;
            var after = Game.ChargeInputsAtContact(player);
            Assert.Equal(0, after.Values.GetValueOrDefault(Stat.AddEnduranceChargeOnSkillHitPct));
            Assert.Equal(10, after.Values.GetValueOrDefault(Stat.AddFrenzyChargeOnSkillHitPct));
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    [Fact]
    public void ChargesOnHitWhileBleedingNeedTheCharacterToBleed()
    {
        // "Gain a Frenzy Charge on Hit while Bleeding" and its Power twin.
        int Actor(uint stat) => stat is Stat.GainFrenzyChargeOnHitWhileBleeding or Stat.GainPowerChargeOnHitWhileBleeding ? 1 : 0;
        var session = new ChargeSession();
        session.Observe(Actor);
        var rng = new Random(1);
        void Hit(int tick, bool selfBleeding, int charges)
        {
            session.Admit(tick, [new ChargeEvent.Hit(false, false, true, MonsterRarity.Normal, SelfBleeding: selfBleeding)],
                Actor, () => default, alive: true, rng);
            Assert.Equal(charges, session.Effective(ChargeType.Frenzy));
            Assert.Equal(charges, session.Effective(ChargeType.Power));
        }

        Hit(1, selfBleeding: false, 0);
        Hit(2, selfBleeding: true, 1);
        Hit(3, selfBleeding: false, 1);
    }

    [Fact]
    public void KillChanceRulesCombineActorAndSkillStatsOnceAndRespectCaps()
    {
        var session = new ChargeSession();
        int Actor(uint stat) => stat switch
        {
            Stat.EnduranceChargeOnKillPct => 100,
            Stat.AddFrenzyChargeOnKillPctChance => 60,
            _ => 0
        };
        var kill = new ChargeEvent.Kill(MonsterRarity.Normal, Skill: stat =>
            stat == Stat.AddFrenzyChargeOnKillPctChance ? 40 : 0);
        var rng = new Random(1);
        session.Observe(Actor);
        for (int i = 1; i <= 4; i++)
        {
            session.Admit(i, [kill], Actor, () => default, alive: true, rng);
            Assert.Equal(Math.Min(i, 3), session.Effective(ChargeType.Endurance));
            Assert.Equal(Math.Min(i, 3), session.Effective(ChargeType.Frenzy));
            Assert.Equal(0, session.Effective(ChargeType.Power));
        }
    }

    [Fact]
    public void CoreChargesGainRefreshExpireAndTriggerAtTheirLimits()
    {
        // Tulfall (+1 maximum, a Frenzy Charge and then the loss of every Power Charge on reaching the maximum), Voll's
        // Devotion (an Endurance Charge per Power Charge lost), Kingsguard (Life per Endurance Charge lost) and a 100%
        // Power Charge on kill; Frenzy Charges cannot be gained.
        var stats = new Dictionary<uint, int>
        {
            [Stat.MaxPowerCharges] = 1, [Stat.AddPowerChargeOnKillPctChance] = 100,
            [Stat.GainFrenzyChargeOnReachingMaximumPowerCharges] = 1,
            [Stat.LoseAllPowerChargesOnReachingMaximumPowerCharges] = 1,
            [Stat.GainEnduranceChargeOnPowerChargeExpiry] = 1, [Stat.GainXLifeWhenEnduranceChargeExpiresOrConsumed] = 50,
            [Stat.CannotGainFrenzyCharges] = 1, [Stat.EnduranceOnlyConduit] = 1,
        };
        int Get(uint name) => stats.GetValueOrDefault(name);
        var shared = new List<(ChargeType Type, int Count)>();
        var session = new ChargeSession { ShareCharges = (type, count, _) => shared.Add((type, count)) };
        session.Observe(Get);
        var rng = new Random(1);
        void Kill(double at) => session.Admit(at, [new ChargeEvent.Kill(MonsterRarity.Normal)], Get, () => default, alive: true, rng);

        // Each kill gains one and starts the duration of all of them again: 10 s from the last gain.
        Kill(0); Kill(5); Kill(8);
        Assert.Equal(3, session.Effective(ChargeType.Power));
        Assert.Equal(18, session.State.ExpiresAt(ChargeType.Power), 6);
        // Reaching the maximum of 4: no Frenzy Charge (cannot gain), every Power Charge lost, one Endurance Charge each.
        Kill(9);
        Assert.Equal(0, session.Effective(ChargeType.Power));
        Assert.Equal(0, session.Effective(ChargeType.Frenzy));
        Assert.Equal(3, session.Effective(ChargeType.Endurance));   // the maximum of 3 caps the four lost
        Assert.Equal((ChargeType.Endurance, 3), Assert.Single(shared));
        Assert.Equal(9, session.LastLost(ChargeType.Power));
        // The Endurance Charges expire all at once 10 s later; Kingsguard's Life is 50 per charge lost.
        session.Step(19.5, Get, () => default, alive: true, moving: false, inTown: false, rng);
        Assert.Equal(0, session.Effective(ChargeType.Endurance));
        Assert.Equal(150, session.TakeLifeGained());
        // A lower maximum (Eternal Damnation) removes what is held above it; death is not a loss.
        stats.Remove(Stat.CannotGainFrenzyCharges);
        session.Observe(Get);
        session.Admit(20, [new ChargeEvent.Grant(ChargeType.Frenzy, 2, "test")], Get, () => default, alive: true, rng);
        Assert.Equal(2, session.Effective(ChargeType.Frenzy));
        stats[Stat.MaximumEnduranceFrenzyPowerChargesIs0] = 1;
        session.Observe(Get);
        Assert.Equal(0, ChargeMaxima.Of(ChargeType.Power, Get));
        session.Step(20.1, Get, () => default, alive: true, moving: false, inTown: false, rng);
        Assert.Equal(0, session.Effective(ChargeType.Frenzy));
        Assert.Equal(20.1, session.LastLost(ChargeType.Frenzy), 6);
    }

    [Fact]
    public void PerChargeStatsScaleWithTheChargesHeldOrTheMaximum()
    {
        // 5% reduced extra damage taken from critical strikes per Endurance Charge and Deathmarked's 10% Mark effect per
        // maximum Power Charge.
        var raw = new Dictionary<uint, int>
        {
            [Stat.SelfCriticalStrikeMultiplierMinusPctPerEnduranceCharge] = 5,
            [Stat.MarkSkillsCurseEffectPlusPctPerMaximumPowerCharge] = 10,
        };
        // power: the Endurance and Power Charges held.
        Dictionary<uint, int> Expand(int power, int maximum) => ChargeEffects.Expand(name => raw.GetValueOrDefault(name),
            t => t == ChargeType.Frenzy ? 0 : power, null, ChargeScaling.Rules,
            t => t == ChargeType.Power ? maximum : 3);
        var held = Expand(power: 3, maximum: 4);
        Assert.Equal(15, held[Stat.BaseSelfCriticalStrikeMultiplierMinusPct]);
        Assert.Equal(40, held[Stat.MarkSkillsCurseEffectPlusPct]);
        var none = Expand(power: 0, maximum: 4);
        Assert.Equal(40, none[Stat.MarkSkillsCurseEffectPlusPct]);
        Assert.False(none.ContainsKey(Stat.BaseSelfCriticalStrikeMultiplierMinusPct));
        // Badge of the Brotherhood: the Frenzy maximum is the Power one; with Masterful Form the Endurance one follows.
        var badge = new Dictionary<uint, int>
        {
            [Stat.MaxPowerCharges] = 2, [Stat.MaximumFrenzyChargesIsEqualToMaximumPowerCharges] = 1,
            [ChargePanelStats.EnduranceEqualsFrenzy] = 1,
        };
        Assert.Equal(new[] { 5, 5, 5 }, ChargeMaxima.Compute(name => badge.GetValueOrDefault(name)).Select(r => r.Value));
        // Ralakesh's Impatience counts as the maximum; Endurance Charge on Melee Stun's flag is the stunning skill's own.
        Assert.True(ChargeScaling.CountsAsMaximum(ChargeType.Power, n => n == Stat.CountAsHavingMaxPowerCharges ? 1 : 0));
        Func<uint, int> support = n => n == Stat.GainEnduranceChargeOnMeleeStun ? 1 : 0;
        Assert.Equal(ChargeType.Endurance, Assert.Single(ChargeGains.Roll(new ChargeEvent.Stun(Melee: true, support), _ => 0,
            default, new Random(1))).Type);
        Assert.Empty(ChargeGains.Roll(new ChargeEvent.Stun(Melee: false, support), _ => 0, default, new Random(1)));
    }
}
