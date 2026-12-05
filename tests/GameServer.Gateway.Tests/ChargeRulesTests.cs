using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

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
    public void VollsDevotionSharesThreeConsumedPowerChargesWithNearbyPartyWithoutEcho()
    {
        var items = new ItemCatalog("data");
        var rng = new Random(1);
        var devotion = Assert.IsType<Item>(new UniqueCatalog(items).Create("Voll's Devotion", rng));
        var itemStats = ItemModStats.Sum([devotion], items.Mods);
        Assert.Equal(1, itemStats.GetValueOrDefault(Stat.GainEnduranceChargeOnPowerChargeExpiry));
        int WearerStats(uint key) => key == Stat.KeystoneConduit ? 1 : itemStats.GetValueOrDefault(key);
        int AllyStats(uint key) => key == Stat.KeystoneConduit ? 1 : 0;

        var layout = new AreaLayout(1, "conduit-charges", 400, 400, 10, 10, (_, _) => true, []);
        var instance = new InstanceState();
        Player PartyMember(uint ticket, int x)
        {
            var player = new Player(layout, ticket, 1)
            {
                Instance = instance, PlayerLife = 100, Connection = { PlayerSent = true },
            };
            player.Walk.Teleport(x, 10, 0);
            return player;
        }

        var wearer = PartyMember(1, 10);
        var nearby = PartyMember(2, 20);
        var distant = PartyMember(3, 250);
        using var party = Game.RegisterPartyMembers(_ => [wearer, nearby, distant]);
        var source = Game.ChargesOf(wearer);
        var near = Game.ChargesOf(nearby);
        var far = Game.ChargesOf(distant);

        source.Admit(0, [new ChargeEvent.Grant(ChargeType.Power, 3, "seed power charges")],
            key => itemStats.GetValueOrDefault(key), () => default, alive: true, rng);
        Assert.Equal(3, source.Spend(ChargeType.Power, 3, 1));
        source.Observe(WearerStats);
        source.Step(1, WearerStats, () => default, alive: true, moving: false, inTown: false, rng);
        Assert.Equal(0, source.Effective(ChargeType.Power));
        Assert.Equal(3, source.Effective(ChargeType.Endurance));
        Assert.True(near.Pending);
        Assert.False(far.Pending);

        near.Observe(AllyStats);
        near.Step(1, AllyStats, () => default, alive: true, moving: false, inTown: false, rng);
        Assert.Equal(3, near.Effective(ChargeType.Endurance));
        Assert.Equal(0, far.Effective(ChargeType.Endurance));
        Assert.False(source.Pending); // The nearby recipient also has Conduit and must not share back.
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
