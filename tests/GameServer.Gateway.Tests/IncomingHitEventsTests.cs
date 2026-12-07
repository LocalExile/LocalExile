using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

public sealed class IncomingHitEventsTests
{
    [Fact]
    public void Defy_pain_stacks_expire_before_the_next_enemy_hit_recovers_life()
    {
        var clock = new AutomationTests.ManualClock(1);
        using var fixture = new TriggeredSummonTests.Fixture(clock);
        var player = fixture.Player;
        player.Character.Passives.Add(9271); // Defy Pain
        player.MarkStatsDirty(StatInput.Passives);
        var previous = Game.AreaUpdateContext.Value;
        Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        try
        {
            Game.SyntheticEnemyHit Hit(int amount = 200)
            {
                Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, amount,
                    block: false, spell: false, suppress: false, out var hit));
                return hit;
            }
            ushort? Stacks() => player.Area.Buffs.Get(player.Id, Game.DefianceBuffRow, player.Id)?.Stacks;

            var first = Hit();
            Assert.True(first.Damage > 0);
            Assert.Equal((ushort)1, Stacks());
            clock.At += 10;
            var second = Hit();
            Assert.Equal(first.Life - (uint)second.Damage, second.Life);
            Assert.Equal((ushort)1, Stacks());

            clock.At += 0.25;
            var insideCooldown = Hit();
            uint gained = (Game.LifeCap(player) - second.Life) * 3 / 100;
            Assert.Equal(second.Life + gained - (uint)insideCooldown.Damage, insideCooldown.Life);
            Assert.Equal((ushort)1, Stacks());
            clock.At += 0.25;
            Hit(0);
            Assert.Equal((ushort)1, Stacks());
            for (ushort count = 2; count <= 9; count++)
            {
                Hit();
                Assert.Equal(count, Stacks());
                clock.At += 0.5;
            }
            Hit();
            Assert.Null(Stacks());
        }
        finally { Game.AreaUpdateContext.Value = previous; }
    }

    sealed class LowRolls : Random
    {
        public override int Next(int maxValue) => 0;
        public override double NextDouble() => 0;
    }

    sealed class ArmourRoll(int value) : Random
    {
        public int Draws { get; private set; }

        public override int Next(int maxValue)
        {
            Draws++;
            return value * maxValue / 10_000;
        }
    }

    [Fact]
    public void Missing_energy_shield_uses_its_own_armour_multiplier()
    {
        var player = new Player(new(1, "armour-mastery-test", 100, 100, 10, 10, null, []), 1, 1)
        {
            Pools = new(1, 1000, 100, 0, 0, Armour: 1000),
        };
        const uint mastery = Stat.ChanceToDefendWith150PctArmourPctPer5PctMissingEnergyShield;
        var stats = new Dictionary<uint, int> { [mastery] = 2 };
        int Defend(int roll, int draws, bool relevant = true)
        {
            var random = new ArmourRoll(roll);
            player.IncomingHitRandom = random;
            int effectiveArmour = Game.IncomingArmourLocked(player, relevant, 0, stats).EffectiveArmour;
            Assert.Equal(draws, random.Draws);
            return effectiveArmour;
        }

        Assert.Equal(1000, Defend(0, 0));
        player.EnergyShield.SetMaximum(100, refill: true);
        Assert.Equal(1000, Defend(0, 0));
        player.EnergyShield.Damage(4, bypass: false, now: 0);
        Assert.Equal(1000, Defend(0, 0));
        player.EnergyShield.Damage(21, bypass: false, now: 0);
        Assert.Equal(1500, Defend(999, 1));
        Assert.Equal(1000, Defend(1000, 1));
        Assert.Equal(1000, Defend(0, 0, relevant: false));

        stats[RecentEnemyHits.GenericChance] = 5;
        Assert.Equal(2000, Defend(499, 1));
        Assert.Equal(1500, Defend(500, 1));
        Assert.Equal(1500, Defend(1449, 1));
        Assert.Equal(1000, Defend(1450, 1));
        stats.Remove(mastery);
        Assert.Equal(1000, Defend(500, 1));
    }

    [Fact]
    public async Task Real_and_synthetic_hits_record_the_same_block_suppression_and_recovery_events()
    {
        string path = Path.Combine(Path.GetTempPath(), $"incoming-hit-events-{Guid.NewGuid():N}.db");
        var previousLogic = Program.GameLogicOrNull;
        var previousLifetime = Game.CombatLifetime;
        var lifetime = new ModuleLifetime("Game");
        Saves.Open(path);
        Game.CombatLifetime = lifetime;
        Program.SetGameLogic(new GameServer.Modules.Game.GameLogic());
        try
        {
            using var wire = new PartyFollowerTests.Wire();
            var catalog = Program.Items;
            var flaskBase = Assert.IsType<ItemCatalog.BaseType>(catalog.Find("Quicksilver Flask"));
            var hitMod = catalog.Mods.All.First(m => m.GenerationType is 1 or 2 && m.WeightFor(flaskBase.Tags) > 0
                && m.Stats.Count == 1 && m.Stats[0].Id == Stat.LocalFlaskGainXChargesWhenHit && m.RangeAt(0).Max > 0);
            int chargesPerHit = Assert.Single(hitMod.MaxValues());
            Assert.InRange(chargesPerHit, 1, flaskBase.MaxCharges - 1);
            var rechargeFlask = ItemCatalog.Create(flaskBase) with
            {
                Charges = 0, Rarity = ItemRarity.Magic, Identified = true,
                Mods = [hitMod.With(ModSection.Explicit, hitMod.MaxValues(), new Random(1))],
            };
            foreach (bool synthetic in new[] { false, true })
            foreach (bool spell in new[] { false, true })
            foreach (bool block in new[] { false, true })
            {
                var player = new Player(new(1, "incoming-hit-events", 1000, 1000, 100, 100, null, []), 1, 1)
                {
                    Character = { Name = $"HitEvents{synthetic}{spell}{block}" },
                    PlayerLife = 1000,
                    PlayerMana = 100,
                    Instance = new(),
                    EvasionEntropy = 100,
                    IncomingHitRandom = new LowRolls(),
                    Pools = new(100, 1000, 100, 0, 0, BlockChance: block ? 100 : 0, SpellBlockChance: block ? 100 : 0,
                        SpellSuppressionChance: 100)
                };
                using var hitWire = new PartyFollowerTests.Wire();
                player.Connection.Session = new("incoming-hit-test", hitWire.Stream, hitWire.Ciphers);
                if (!synthetic) player.Clock.Stop();
                double now = player.Clock.Elapsed.TotalSeconds;
                try
                {
                    Game.MonsterHitOutcome? realHit = null;
                    var flask = !synthetic ? Game.ItemsOf(player).Add(PlayerInventories.Flask, 0, 0, rechargeFlask) : null;
                    var monster = new SpawnedMonster("hitter", new(0, 0, 0), 0, 0, 1000) { Level = 10 };
                    var attack = new MonsterAttack(0, 1, 10, DamagePacket.Of(DamageType.Physical, 400, 400)) { Spell = spell };
                    using (GameEvents.PlayerStatSources.Add("Game", (p, stats) => !ReferenceEquals(p, player)
                        ? stats : new Dictionary<uint, int>(stats)
                        {
                            [Stat.ChanceToGainEnduranceChargeWhenHitPct] = 100,
                            [Stat.ChanceToGainFrenzyChargeOnBlockAttackPct] = 100,
                            [Stat.PowerChargeOnSpellBlockPctChance] = 100,
                        }))
                    {
                        if (synthetic)
                        {
                            Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 400, block, spell,
                                suppress: spell, out var hit));
                            Assert.Equal(block, hit.Blocked);
                            Assert.Equal(spell, hit.Suppressed);
                            now = player.Clock.Elapsed.TotalSeconds;
                        }
                        else
                        {
                            // A missed contact must not create any accepted-hit bookkeeping.
                            Assert.Null(Game.CommitMonsterHitLocked(player, 1, monster, attack, now,
                                (1000, 1000), (0, 0), checkRange: true));
                            Assert.Empty(player.RecentEvents.Snapshot(now));
                            Assert.Equal(0, player.RecentEnemyHits.Count(now));
                            Assert.False(Game.ChargesOf(player).Pending);
                            realHit = Game.CommitMonsterHitLocked(player, 1, monster, attack, now,
                                (0, 0), (0, 0), checkRange: false);
                            Assert.NotNull(realHit);
                            Assert.Equal(block, realHit.Blocked);
                        }
                    }
                    Assert.Equal(1, player.RecentEnemyHits.Count(now));
                    Assert.True(player.RecentEvents.Happened(StatConditions.BeenHit, now));
                    Assert.Equal(block, player.RecentEvents.Happened(StatConditions.Blocked, now));
                    Assert.Equal(block && spell, player.RecentEvents.Happened(StatConditions.BlockedSpell, now));
                    Assert.Equal(block && !spell, player.RecentEvents.Happened(StatConditions.BlockedAttack, now));
                    Assert.Equal(spell, player.RecentEvents.Happened(StatConditions.SuppressedSpell, now));
                    Assert.Equal(!block, player.RecentEvents.Happened(StatConditions.TakenSavageHit, now));
                    Assert.Equal(new[] { block ? FlaskEnchantments.Trigger.Block : FlaskEnchantments.Trigger.SavageHit },
                        player.FlaskAutomation.Events.Select(e => e.Trigger));

                    // The source expired after contact. The eligible grants still resolve at the next charge step.
                    var drainStats = Game.PlayerStatValues(player);
                    Assert.Equal(0, drainStats.GetValueOrDefault(Stat.ChanceToGainEnduranceChargeWhenHitPct));
                    Assert.Equal(0, drainStats.GetValueOrDefault(Stat.ChanceToGainFrenzyChargeOnBlockAttackPct));
                    Assert.Equal(0, drainStats.GetValueOrDefault(Stat.PowerChargeOnSpellBlockPctChance));
                    var charges = Game.ChargesOf(player);
                    charges.Step(now, drainStats.GetValueOrDefault, () => default, alive: true, moving: false, inTown: false, new LowRolls());
                    Assert.Equal(1, charges.Effective(ChargeType.Endurance));
                    Assert.Equal(block && !spell ? 1 : 0, charges.Effective(ChargeType.Frenzy));
                    Assert.Equal(block && spell ? 1 : 0, charges.Effective(ChargeType.Power));
                    if (realHit is not null)
                    {
                        // Native recharge stays on the asynchronous flask transaction path. Blocking retains this
                        // defender's when-hit benefit, and presenting the hit must not enqueue its triggers twice.
                        Assert.NotNull(flask);
                        Assert.Equal(0, Game.ItemsOf(player).Items(PlayerInventories.Flask).Single(f => f.Id == flask.Id).Item.Charges);
                        var triggers = player.FlaskAutomation.Events.Select(e => e.Trigger).ToArray();
                        await Game.PresentMonsterHit(player, 1, realHit);
                        Assert.Equal(chargesPerHit,
                            Game.ItemsOf(player).Items(PlayerInventories.Flask).Single(f => f.Id == flask.Id).Item.Charges);
                        Assert.Equal(triggers, player.FlaskAutomation.Events.Select(e => e.Trigger));
                    }
                }
                finally
                {
                    PlayerInventories.Forget(player.Character.Name!);
                    Game.ChargeSessions.Remove(player);
                }
            }
            VerifySocketedSpellOnBlock();
        }
        finally
        {
            lifetime.Stop(ex => throw ex);
            Game.CombatLifetime = previousLifetime;
            Program.SetGameLogic(previousLogic!);
            TestEnvironment.ReleaseSaves(path);
        }
    }

    [Fact]
    public void Monster_hit_event_reports_mitigation_and_actual_pool_loss_for_direct_and_essence_hits()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        player.Clock.Start();
        var hitEvents = new List<MonsterHitTaken>();
        using var subscription = GameEvents.MonsterHitTaken.Add("Game", hitEvents.Add);
        double now = Game.AreaTime(player);
        Assert.True(Game.FortificationOf(player).State.GrantExplicitStacks(now, 20));
        player.Ward.SetMaximum(100);
        var attack = new MonsterAttack(0, 1, 10, DamagePacket.Of(DamageType.Physical, 100, 100)) { Secondary = true };
        Assert.NotNull(Game.CommitMonsterHitLocked(player, 200, battle.Enemy, attack, now, (100, 100), (100, 100), false));
        var warded = Assert.Single(hitEvents);
        Assert.Same(battle.Enemy, warded.Attacker);
        Assert.Equal(200u, warded.AttackerId);
        Assert.Equal(100, warded.Incoming[DamageType.Physical].Min);
        Assert.Equal(80, warded.Taken[DamageType.Physical].Min);
        Assert.Equal(0, warded.Damage);

        player.EnergyShield.SetMaximum(30, refill: true);
        uint before = player.PlayerLife;
        Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 100, block: false, spell: true, suppress: false,
            out _, battle.Enemy));
        Assert.Equal(2, hitEvents.Count);
        Assert.Same(battle.Enemy, hitEvents[1].Attacker);
        Assert.Equal(80, hitEvents[1].Taken[DamageType.Physical].Min);
        Assert.Equal(80, hitEvents[1].Damage);
        Assert.Equal(50u, before - player.PlayerLife);
        Assert.Equal(0u, player.EnergyShield.Current);
    }

    static void VerifySocketedSpellOnBlock()
    {
        using var battle = new ArrowRainAndMirageTests.Battle("Fireball");
        var player = battle.Player;
        player.Clock.Start();
        player.IncomingHitRandom = new LowRolls();
        var items = Game.ItemsOf(player);
        var weapon = Assert.Single(items.Items(PlayerInventories.Weapon1));
        items.Change(PlayerInventories.Weapon1, weapon.Id, bow => ItemCatalog.Create(Program.Items.Find("Driftwood Wand")!)
            with { Sockets = bow.Sockets, Links = bow.Links });
        var random = new Random(1375);
        ItemSocket Socket(string name)
        {
            var gem = Program.Items.FindGem(name)!.Value;
            return new(SocketColour.White, ItemCatalog.Create(gem.Type) with { GemVariant = gem.Variant.Index });
        }
        var shield = Assert.IsType<Item>(Game.Uniques.Create("Svalinn", random)) with
        {
            Sockets = [Socket("Fireball"), Socket("Ethereal Knives"), Socket("Freezing Pulse")], Links = [1, 1, 1]
        };
        var offhand = items.Add(PlayerInventories.Offhand1, 0, 0, shield);
        var sockets = Game.GemSkillEffects(player).Where(s => Game.SupportedSkill(player, s.Id).Host == offhand.Id).ToArray();
        var fire = Assert.Single(sockets, s => s.Name == "Fireball");
        var cold = Assert.Single(sockets, s => s.Name == "Freezing Pulse");
        int Cost(ushort id) => Game.SupportedStats(player, id)[Stat.ManaCost];
        var fireCost = Cost(fire.Id);
        var coldCost = Cost(cold.Id);
        Assert.True(fireCost > 0 && coldCost > 0);
        Assert.NotNull(Game.GemSkillInstanceDisabled(player, fire.Effect, fire.Id));
        var attack = new MonsterAttack(0, 1, 35, DamagePacket.Of(DamageType.Physical, 1, 1));
        void Block(double at, bool spell = false)
        {
            player.EvasionEntropy = 100;
            player.Pools = player.Pools with { BlockChance = 100, SpellBlockChance = 100 };
            var outcome = Game.CommitMonsterHitLocked(player, 200, battle.Enemy, attack with { Spell = spell }, at,
                (100, 100), (120, 100), checkRange: false);
            Assert.True(outcome?.Blocked);
        }
        uint mana = player.PlayerMana;
        Assert.True(Game.TrySyntheticEnemyHit(player, DamageType.Physical, 1, block: false, spell: false,
            suppress: false, out var unblocked));
        Assert.False(unblocked.Blocked);
        Assert.Equal(mana, player.PlayerMana);
        Block(1);
        Assert.Equal(mana - fireCost, player.PlayerMana);
        battle.Session.AdvanceTo(battle.Session.Runtime.Now);
        Assert.Contains(battle.Session.Runtime.Projectiles, p => p.Use.Payload is ProjectileOffense shot && shot.SourceSkill == fire.Id);
        Block(1.01, spell: true);
        Assert.Equal(mana - fireCost - coldCost, player.PlayerMana);
        Block(1.24);
        Assert.Equal(mana - fireCost - coldCost, player.PlayerMana);
        Block(1.25);
        Assert.Equal(mana - 2 * fireCost - coldCost, player.PlayerMana);
        var remaining = player.PlayerMana;
        battle.StatOverrides[Stat.YourSpellsAreDisabled] = 1;
        Block(2);
        Assert.Equal(remaining, player.PlayerMana);
        battle.StatOverrides.Remove(Stat.YourSpellsAreDisabled);
        player.PlayerMana = 0;
        Block(3);
        Assert.Equal(0u, player.PlayerMana);
        items.Change(PlayerInventories.Offhand1, offhand.Id, old => ItemCatalog.Create(Program.Items.ByHash(shield.TypeHash)!)
            with { Sockets = old.Sockets, Links = old.Links });
        player.PlayerMana = 100;
        Block(4);
        Assert.Equal(100u, player.PlayerMana);
    }
}
