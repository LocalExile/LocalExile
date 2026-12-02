using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public class DefencesIncomingAuditTests
{
    sealed class NonCritRolls : Random
    {
        public override int Next(int maxValue) => Math.Max(0, maxValue - 1);
        public override int Next(int minValue, int maxValue) => minValue;
        public override double NextDouble() => 0.0;
    }

    static Player MakePlayer(string prefix)
    {
        var player = new Player(new(1, prefix, 100, 100, 100, 100, null, []), 1, 1)
        {
            Character = { Name = prefix + Guid.NewGuid().ToString("N"), ClassRow = 1 }, // Duelist
            PlayerLife = 1000,
            IncomingHitRandom = new NonCritRolls(),
        };
        player.Walk.Teleport(10, 10, 0);
        player.ApplyMovementSpeed();
        return player;
    }

    [Fact]
    public void Conditional_passive_armour_and_fortification_pools_update_live_with_zero_unchanged_item_sums()
    {
        var player = MakePlayer("CondPassives");
        try
        {
            var items = Program.Items;
            var tree = Game.PassivesFor(player);
            var inexorable = tree.FindById("armour_endurance_charge_notable2376")!; // Inexorable: 50% armour_+%_while_stationary
            var rampart = tree.FindById("fortify_notable2067")!; // Rampart: 30% armour_and_evasion_+%_while_fortified

            // Equip an armour + evasion chest so % armour and % armour/evasion passives visibly scale Pools.
            var body = ItemCatalog.Create(items.Find("Scale Vest") ?? items.Find("Plate Vest")!);
            Game.ItemsOf(player).Put(PlayerInventories.BodyArmour, new(101, 0, 0, body));
            player.Character.Passives = [inexorable.GraphId, rampart.GraphId];
            player.Pools = Game.PoolsFor(player, 60);
            player.PlayerLife = player.PlayerMaxLife;

            // Prime conditional-pool tracking while stationary and unfortified.
            Game.EnsureConditionalItemPools(player);
            int stationaryArmour = player.Pools.Armour;
            Assert.True(stationaryArmour > 0);

            // Moving drops Inexorable's armour_+%_while_stationary immediately via IncomingArmourLocked.
            double moveAt = Game.AreaTime(player);
            player.Walk.Order(90, 10, moveAt);
            Assert.True(player.Walk.Moving(Game.AreaTime(player)));
            var movingDecision = Game.IncomingArmourLocked(player, relevant: true, priorContacts: 0, Game.PlayerStatValues(player));
            Assert.True(player.Pools.Armour < stationaryArmour,
                $"Expected moving armour ({player.Pools.Armour}) < stationary armour ({stationaryArmour}).");
            Assert.Equal(player.Pools.Armour, movingDecision.EffectiveArmour);

            // Stopping restores Inexorable's stationary armour immediately.
            player.Walk.Cancel(Game.AreaTime(player));
            Assert.False(player.Walk.Moving(Game.AreaTime(player)));
            var stoppedDecision = Game.IncomingArmourLocked(player, relevant: true, priorContacts: 0, Game.PlayerStatValues(player));
            Assert.Equal(stationaryArmour, player.Pools.Armour);
            Assert.Equal(stationaryArmour, stoppedDecision.EffectiveArmour);

            // Unchanged lookup must perform zero ItemModStats.Sum calls (hot-path guard).
            long sumsBefore = ItemModStats.SumsOnThisThread;
            Assert.False(Game.EnsureConditionalItemPools(player));
            Assert.Equal(sumsBefore, ItemModStats.SumsOnThisThread);

            // Fortification 0 -> >0 immediately raises Armour & Evasion via Rampart (no 1-phase lag).
            int unfortifiedArmour = player.Pools.Armour;
            int unfortifiedEvasion = player.Pools.Evasion;
            var dummy = new SpawnedMonster("Hillock", new(105, 100, 0), 100, 6, 1) { Life = 100, MaxLife = 100 };
            var fortifyStats = new Dictionary<uint, int> { [FortificationSession.OnMeleeHit] = 1 };
            Assert.True(Game.FortificationOnHitLocked(player, dummy, rawDamage: 100m, melee: true, fortifyStats));
            Assert.True(player.Pools.Armour > unfortifiedArmour,
                $"Expected fortified armour ({player.Pools.Armour}) > unfortified ({unfortifiedArmour}).");
            Assert.True(player.Pools.Evasion > unfortifiedEvasion,
                $"Expected fortified evasion ({player.Pools.Evasion}) > unfortified ({unfortifiedEvasion}).");

            // Clearing fortification (>0 -> 0) drops Rampart's bonus promptly on EnsureConditionalItemPools.
            Game.FortificationOf(player).Clear();
            Assert.True(Game.EnsureConditionalItemPools(player));
            Assert.Equal(unfortifiedArmour, player.Pools.Armour);
            Assert.Equal(unfortifiedEvasion, player.Pools.Evasion);
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!);
        }
    }

    [Fact]
    public void Melee_thorns_incoming_stuns_with_es_avoidance_and_block_recovery_match_retail()
    {
        // 1. PlayerHitRecovery.Chance & BlockDuration formulas (ES 50% avoid, all hit types, Unwavering, Blade Barrier 50%).
        int Plain(uint _) => 0;
        int WithMaxEs(uint s) => s == Stat.MaximumEnergyShield ? 500 : 0;
        int Unwavering(uint s) => s == Stat.KeystoneUnwaveringStance ? 1 : 0;
        int BladeBarrier(uint s) => s == Stat.BlockRecoveryPlusPct ? 50 : 0;
        int BladeBarrierAndStun(uint s) => s == Stat.BlockRecoveryPlusPct ? 50 : s == Stat.BaseStunRecoveryPlusPct ? 50 : 0;

        // Having Max ES > 0 with 0 current ES does NOT disable stun; having current ES > 0 halves stun chance.
        double physMeleeNoEs = PlayerHitRecovery.Chance(200, 1000, WithMaxEs,
            new PlayerHitRecovery.HitContext(Melee: true, PhysicalShare: 1.0, HasCurrentEnergyShield: false));
        double physMeleeWithEs = PlayerHitRecovery.Chance(200, 1000, WithMaxEs,
            new PlayerHitRecovery.HitContext(Melee: true, PhysicalShare: 1.0, HasCurrentEnergyShield: true));
        Assert.Equal(50.0, physMeleeNoEs, 6);
        Assert.Equal(25.0, physMeleeWithEs, 6);

        // Elemental / spell / ranged hits can stun using Monster.ot multipliers (melee ele = 1.0x, spell ele = 0.5625x).
        double meleeEle = PlayerHitRecovery.Chance(200, 1000, Plain,
            new PlayerHitRecovery.HitContext(Melee: true, PhysicalShare: 0.0, Attack: true, Spell: false, OnlyPhysical: false));
        double spellEle = PlayerHitRecovery.Chance(200, 1000, Plain,
            new PlayerHitRecovery.HitContext(Melee: false, PhysicalShare: 0.0, Attack: false, Spell: true, OnlyPhysical: false));
        Assert.Equal(40.0, meleeEle, 6);
        Assert.Equal(22.5, spellEle, 6);
        Assert.Equal(0.0, PlayerHitRecovery.Chance(500, 1000, Unwavering,
            new PlayerHitRecovery.HitContext(Melee: true, PhysicalShare: 1.0, Blocked: true, AlwaysStun: true)));

        // Block recovery: base 350ms scaled by 1 / (1 + block_recovery_+% / 100), rounded to 33ms ticks.
        float baseBlock = PlayerHitRecovery.BlockDuration(Plain);
        float bladeBlock = PlayerHitRecovery.BlockDuration(BladeBarrier);
        float combinedBlock = PlayerHitRecovery.BlockDuration(BladeBarrierAndStun);
        Assert.Equal((float)(Math.Ceiling(0.35 / 0.033) * 0.033), baseBlock, 5);
        Assert.Equal((float)(Math.Ceiling(0.35 / 1.5 / 0.033) * 0.033), bladeBlock, 5);
        Assert.Equal((float)(Math.Ceiling(0.35 / 2.0 / 0.033) * 0.033), combinedBlock, 5);
        Assert.True(combinedBlock < bladeBlock && bladeBlock < baseBlock);

        // 2. End-to-end CommitMonsterHitLocked with real passive nodes:
        //    Spiked Bulwark (50 phys thorns), Blade Barrier (50% block recovery), Unfaltering (50% stun threshold, 10% life rec on stun).
        var previousLifetime = Game.CombatLifetime;
        var previousLogic = Program.GameLogicOrNull;
        var lifetime = new ModuleLifetime("defences-test");
        var player = MakePlayer("DefencesCombat");
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        try
        {
            player.Clock.Stop();
            var tree = Game.PassivesFor(player);
            var spikedBulwark = tree.FindById("armour_mastery89")!;
            var bladeBarrier = tree.FindById("blade_barrier693")!;
            var unfaltering = tree.FindById("warcry_damage_notable2719")!;
            player.Character.Passives = [spikedBulwark.GraphId, bladeBarrier.GraphId, unfaltering.GraphId];
            player.Pools = Game.PoolsFor(player, 20) with { Life = 1000, BlockChance = 100, SpellBlockChance = 0, Evasion = 0 };
            player.PlayerLife = 1000;

            var attacker = new SpawnedMonster("Zombie", new(102, 100, 0), 50, 6, 1) { Life = 50, MaxLife = 50, Hostile = true };
            player.EvasionEntropy = 100;
            player.LastEvasionAt = 10.0;
            player.Area.Monsters[701] = attacker;
            var meleeAttack = new MonsterAttack(1, 1.0, 15, DamagePacket.Of(DamageType.Physical, 800, 800))
            {
                Ranged = false,
                Spell = false,
            };

            // Blocked melee hit: deals 0 damage to player, triggers block recovery (Blade Barrier duration),
            // records LastStunnedOrBlockedStunAt + BlockedStun (NOT BeenStunned), does NOT trigger Unfaltering,
            // AND returns 50 physical thorns damage killing the 50-life attacker!
            var blockedHit = Game.CommitMonsterHitLocked(player, 701, attacker, meleeAttack, now: 10.0,
                here: (100, 100), from: (102, 100), checkRange: false);
            Assert.NotNull(blockedHit);
            Assert.True(blockedHit.Blocked);
            Assert.NotNull(blockedHit.Recovery);
            Assert.Equal(bladeBlock, blockedHit.Recovery.Seconds, 5);
            Assert.Equal(10.0, player.LastStunnedOrBlockedStunAt, 6);
            Assert.True(player.RecentEvents.Happened(StatConditions.BlockedStun, 10.0));
            Assert.False(player.RecentEvents.Happened(StatConditions.BeenStunned, 10.0));
            Assert.Equal(0u, attacker.Life);
            Assert.True(attacker.Dead);

            // Melee elemental fire hit (unblocked): triggers incoming stun on non-physical hit + Unfaltering 10% life recovery,
            // AND returns 50 physical melee thorns damage to the attacker!
            player.HitRecovery.Clear();
            player.EvasionEntropy = 100;
            player.LastEvasionAt = 20.0;
            var meleeFireAttacker = new SpawnedMonster("Flamebearer", new(102, 100, 0), 200, 6, 1) { Life = 200, MaxLife = 200, Hostile = true };
            player.Area.Monsters[702] = meleeFireAttacker;
            player.Pools = player.Pools with { BlockChance = 0 };
            var meleeFire = new MonsterAttack(1, 1.0, 15, DamagePacket.Of(DamageType.Fire, 800, 800))
            {
                Ranged = false,
                Spell = false,
            };
            var meleeFireHit = Game.CommitMonsterHitLocked(player, 702, meleeFireAttacker, meleeFire, now: 20.0,
                here: (100, 100), from: (102, 100), checkRange: false);
            Assert.NotNull(meleeFireHit);
            Assert.False(meleeFireHit.Blocked);
            Assert.NotNull(meleeFireHit.Recovery);
            Assert.True(player.RecentEvents.Happened(StatConditions.BeenStunned, 20.0));
            // Took 800 fire damage -> 200 life, Unfaltering recovered 10% of 800 (80) -> 280 life!
            Assert.Equal(280u, player.PlayerLife);
            // Melee attack hit ALSO returned 50 physical thorns damage (200 -> 150).
            Assert.Equal(150u, meleeFireAttacker.Life);

            // Ranged fire spell (no Unfaltering -> threshold 1000, 900 * 0.5625 = 506.25 -> 100% stun chance) stuns AND does NOT trigger melee thorns!
            player.HitRecovery.Clear();
            player.Character.Passives = [spikedBulwark.GraphId];
            player.Pools = Game.PoolsFor(player, 20) with { Life = 1000, BlockChance = 0, SpellBlockChance = 0, Evasion = 0 };
            player.PlayerLife = 1000;
            var caster = new SpawnedMonster("Witch", new(120, 100, 0), 200, 6, 1) { Life = 200, MaxLife = 200, Hostile = true };
            player.Area.Monsters[703] = caster;
            var fireSpell = new MonsterAttack(1, 1.0, 40, DamagePacket.Of(DamageType.Fire, 900, 900))
            {
                Ranged = true,
                Spell = true,
            };
            var spellHit = Game.CommitMonsterHitLocked(player, 703, caster, fireSpell, now: 30.0,
                here: (100, 100), from: (120, 100), checkRange: false);
            Assert.NotNull(spellHit);
            Assert.NotNull(spellHit.Recovery);
            Assert.Equal(100u, player.PlayerLife);
            Assert.Equal(200u, caster.Life); // spell does NOT trigger melee thorns
        }
        finally
        {
            PlayerInventories.Forget(player.Character.Name!);
            lifetime.Stop(_ => { });
            Game.CombatLifetime = previousLifetime;
            if (previousLogic is not null) Program.SetGameLogic(previousLogic);
        }
    }
}
