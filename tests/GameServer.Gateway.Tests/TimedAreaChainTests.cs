using GameServer.Core.Projectiles;

namespace GameServer.Gateway.Tests;

public sealed class TimedAreaChainTests
{
    [Fact]
    public async Task Timed_area_spells_chain_beyond_their_first_split_or_beam()
    {
        await Orb_of_Storms_chains_after_its_native_split();
        await Galvanic_Field_chains_past_the_first_beams_radius();
    }

    static async Task Orb_of_Storms_chains_after_its_native_split()
    {
        foreach (var (linked, intermediary) in new[] { (false, true), (true, false), (true, true) })
        {
            using var trial = new Trial();
            ushort id = Assert.Single(linked
                ? trial.Equip(("Orb of Storms", 1), ("Chain Support", 1))
                : trial.Equip(("Orb of Storms", 1)));
            var source = Game.SupportedSkill(trial.Player, id);
            Assert.Equal(3, source.Stats.GetValueOrDefault(Stat.ProjectileNumberToSplit));
            Assert.Equal(linked ? 2 : 0, source.Stats.GetValueOrDefault(Stat.NumberOfChains));
            int radius = Game.SkillRadius(trial.Player, source.Stats, spell: true, source.Effect);
            int split = Game.SkillRadius(trial.Player, source.Stats[Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius],
                source.Stats, spell: true, source.Effect);
            Assert.True(radius > 2 && split > 2);
            var primary = trial.Target(901, 100 + radius - 1);
            int secondX = 100 + radius + split - 2;
            var second = intermediary ? trial.Target(902, secondX) : null;
            var third = trial.Target(903, secondX + split - 1);

            await trial.Cast(id);
            await trial.AdvanceUntil(() => primary.Life < primary.MaxLife);
            if (second is not null) Assert.True(second.Life < second.MaxLife);
            Assert.Equal(linked && intermediary, third.Life < third.MaxLife);
        }
    }

    static async Task Galvanic_Field_chains_past_the_first_beams_radius()
    {
        foreach (bool linked in new[] { false, true })
        {
            using var trial = new Trial();
            trial.Equip(linked
                ? [("Galvanic Field", 1), ("Chain Support", 1), ("Shock Nova", 1)]
                : [("Galvanic Field", 1), ("Shock Nova", 1)]);
            ushort Id(string name) => Game.GemSkillEffects(trial.Player).Single(gem => gem.Name == name).Id;
            ushort id = Id("Galvanic Field");
            ushort shock = Id("Shock Nova");
            var source = Game.SupportedSkill(trial.Player, id);
            int Own(uint key) => source.Stats.GetValueOrDefault(key);
            Assert.Equal(linked ? 2 : 0, Own(Stat.NumberOfChains));

            var primary = trial.Target(901, 108);
            await trial.Cast(id);
            await trial.AdvanceUntil(() => trial.Player.Area.Buffs.Get(trial.Player.Id, 2091, trial.Player.Id) is not null);
            await trial.Cast(shock);
            double Magnitude() => primary.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, trial.Now);
            await trial.AdvanceUntil(() => Magnitude() > 0);
            Assert.Null(trial.Player.Area.Buffs.Get(trial.Player.Id, 2091, trial.Player.Id));

            int fieldRadius = Game.SkillRadius(trial.Player,
                37 + (int)(Magnitude() / 10) * Own(Stat.GalvanicFieldRadiusPlusPer10PctIncreasedDamageTakenFromShock),
                source.Stats, spell: true, source.Effect);
            Assert.True(fieldRadius > 6);
            uint lifeAfterShock = primary.Life;
            var second = trial.Target(902, 108 + fieldRadius - 2);
            var third = trial.Target(903, 108 + fieldRadius + 6);
            await trial.AdvanceUntil(() => primary.Life < lifeAfterShock);
            Assert.Equal(linked, second.Life < second.MaxLife);
            Assert.Equal(linked, third.Life < third.MaxLife);
        }
    }

    sealed class Trial : IDisposable
    {
        static readonly (int X, int Y) Origin = (100, 100);
        readonly ViperStrikeMambaTests.AttackClock clock = new();
        readonly TriggeredSummonTests.Fixture fixture;
        readonly PlayerUpdatesState? previous;
        readonly IDisposable stats;

        public Trial()
        {
            fixture = new(clock);
            Player.Use(new(1, "timed-chain-test", 400, 400, Origin.X, Origin.Y, (_, _) => true, []) { Sight = (_, _) => 2 });
            Player.Walk.Teleport(Origin.X, Origin.Y, Now);
            Player.Connection.LockstepClient = false;
            Player.Connection.PlayerSent = Player.Connection.PlayerObjectCreated = true;
            Player.ProjectileRuntimeState = fixture.Session;
            fixture.Session.AdvanceTo(ProjectileRuntime.Time(Now));
            stats = GameEvents.PlayerStatSources.Add("Game", (owner, values) =>
            {
                if (!ReferenceEquals(owner, Player)) return values;
                values[Stat.GlobalCannotCrit] = 1;
                values[Stat.AlwaysShock] = 1;
                values[Stat.SpellMinimumAddedLightningDamage] = values[Stat.SpellMaximumAddedLightningDamage] = 8000;
                return values;
            });
            previous = Game.AreaUpdateContext.Value;
            Game.AreaUpdateContext.Value = new(fixture.Lifetime, clock);
        }

        public Player Player => fixture.Player;
        public double Now => clock.At;

        public ushort[] Equip(params (string Name, int Level)[] gems) => fixture.Equip(gems);

        public async Task Cast(ushort id)
        {
            uint mana = Player.PlayerMana;
            CooldownUseTicket? ticket = null;
            if (Game.CooldownForSkill(Player, id) is { } cooldown)
            {
                int effect = Game.SupportedSkill(Player, id).Effect;
                Assert.True(Game.TryBeginSkillCooldownUse(Player, id, effect, cooldown, false, () => { }, out ticket));
            }
            Assert.True(await Game.CastGemSkill(Player, id, Origin, Origin,
                sequence: Player.NextActionSequence(), cooldownUse: ticket));
            Assert.True(Player.PlayerMana < mana);
        }

        public SpawnedMonster Target(uint id, int x)
        {
            var target = new SpawnedMonster("timed chain witness", new(x, Origin.Y, 0), 0, 0, 100_000)
                { ObjectId = id, Hostile = true, NoRewards = true, CannotBeStunned = true };
            Player.Area.Monsters[id] = target;
            Player.Area.Grid.Set(new(id), (x, Origin.Y));
            return target;
        }

        public async Task AdvanceUntil(Func<bool> observed)
        {
            for (int step = 0; step < 200 && !observed(); step++)
            {
                clock.At += .025;
                fixture.Session.AdvanceTo(ProjectileRuntime.Time(Now));
                var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.Session.Enqueue(() =>
                {
                    drained.SetResult();
                    return Task.CompletedTask;
                });
                await drained.Task;
            }
            Assert.True(observed(), "The expected contact must occur before the observation limit.");
        }

        public void Dispose()
        {
            stats.Dispose();
            Game.AreaUpdateContext.Value = previous;
            fixture.Dispose();
        }
    }
}
