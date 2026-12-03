namespace GameServer.Gateway.Tests;

public sealed class SplitArrowAndLightningArrowTests
{
    [Fact]
    public void SplitArrowAndLightningArrowResolveTheirProjectileProfiles()
    {
        var skills = new SkillCatalog();

        int splitArrow = skills.EffectRow("SplitArrow");
        Assert.True(splitArrow >= 0);
        var splitArrowProj = skills.ProjectileFor(splitArrow);
        Assert.NotNull(splitArrowProj);
        Assert.Equal("Metadata/Projectiles/SplitArrowDefault", splitArrowProj!.Value.Id);
        Assert.Equal(3260, splitArrowProj.Value.Speed);

        int lightningArrow = skills.EffectRow("LightningArrow");
        Assert.True(lightningArrow >= 0);
        var lightningArrowProj = skills.ProjectileFor(lightningArrow);
        Assert.NotNull(lightningArrowProj);

        var lightningArrowProfile = GatewayProjectileSkillProfiles.Resolve("LightningArrow", lightningArrowProj!.Value.Id,
            name => name == Stat.LightningArrowMaximumNumberOfExtraTargets ? 3 : 0, 3260, attack: true, arrows: true);
        Assert.NotNull(lightningArrowProfile.ContactTargets);
        Assert.Equal(3, lightningArrowProfile.ContactTargets!.Count);
        Assert.Equal(18, lightningArrowProfile.ContactTargets.Radius);

        var altProfile = GatewayProjectileSkillProfiles.Resolve("LightningArrowAltX", "Metadata/Projectiles/LightningArrow",
            _ => 0, 3260, attack: true, arrows: true);
        Assert.Null(altProfile.ContactTargets);
        VerifyDeadeyeBowBuild();
        VerifyDeadeyeDistanceContacts();
    }

    static void VerifyDeadeyeBowBuild()
    {
        using var f = new TriggeredSummonTests.Fixture();
        var player = f.Player;
        player.Use(new(1, "bow-build", 350, 350, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
        player.Walk.Teleport(100, 100, 0);
        player.ProjectileRuntimeState = f.Session;
        var items = Game.ItemsOf(player);
        var bow = new UniqueCatalog(Program.Items).Create("Windripper", new Random(392))!;
        items.Change(PlayerInventories.Weapon1, 1, _ => bow);
        f.Equip(("Lightning Arrow", 20), ("Greater Multiple Projectiles Support", 20),
            ("Chain Support", 20), ("Added Lightning Damage Support", 20));
        var quiver = new UniqueCatalog(Program.Items).Create("Hyrri's Bite", new Random(355))!;
        items.Put(PlayerInventories.Offhand1, new(2, 0, 0, quiver));
        using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
        {
            if (ReferenceEquals(owner, player))
            {
                stats[Stat.GlobalAlwaysHit] = 1;
                stats[Stat.GlobalCannotCrit] = 1;
            }
            return stats;
        });
        Game.RecomputePoolsAndSpeed(player);
        var quiverStats = ItemModStats.Sum([quiver], Program.Items.Mods);
        Assert.True(quiverStats.GetValueOrDefault(Stat.AttackSpeedPlusPct) > 0);
        int withQuiverSpeed = Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackSpeedPlusPct);
        var gem = Game.GemSkillEffects(player).Single();
        var linked = Game.SupportedSkill(player, gem.Id);
        Assert.Equal(3, linked.Supports.Count);
        var use = Game.CaptureGemProjectile(player, f.Session, gem.Id, gem, (150, 100), new(0));
        Assert.Equal(5, use.Profile.Count);
        Assert.Equal(2, use.Profile.Chain);
        Assert.Equal(3, use.Profile.ContactTargets!.Count);
        var shot = Assert.IsType<ProjectileOffense>(use.Payload);
        Assert.True(shot.Hit[GameServer.Core.World.DamageType.Lightning].Max > 0);
        var primary = Target(200, 120, 100, true);
        var secondary = Target(201, 120, 110, true);
        var ally = Target(202, 120, 102, false);
        f.Session.Runtime.Release(use with { Profile = use.Profile with { Count = 1 } });
        f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(1));
        Assert.True(primary.Life < primary.MaxLife);
        Assert.True(secondary.Life < secondary.MaxLife);
        Assert.Equal(ally.MaxLife, ally.Life);
        f.Equip(("Lightning Arrow", 20), ("Pierce Support", 20));
        gem = Game.GemSkillEffects(player).Single();
        var pierced = Game.CaptureGemProjectile(player, f.Session, gem.Id, gem, (150, 100), new(0));
        Assert.Equal(1, pierced.Profile.Count);
        Assert.Equal(0, pierced.Profile.Chain);
        Assert.True(pierced.Profile.Pierce > 0);
        Assert.Equal(5, use.Profile.Count); // An already released volley retains its source's supports.
        items.Remove(PlayerInventories.Offhand1, 2);
        Assert.Equal(withQuiverSpeed - quiverStats[Stat.AttackSpeedPlusPct],
            Game.CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackSpeedPlusPct));

        SpawnedMonster Target(uint id, int x, int y, bool hostile)
        {
            var target = new SpawnedMonster("bow target", new(x, y, 0), 0, 0, 1000000)
                { ObjectId = id, Hostile = hostile, NoRewards = true };
            player.Area.Monsters[id] = target;
            player.Area.Grid.Set(new(id), (x, y));
            return target;
        }
    }

    static void VerifyDeadeyeDistanceContacts()
    {
        var farShot = new AscendancyCatalog().Definitions.Single(d => d.Name == "Deadeye")
            .Nodes.Values.Single(n => n.Name == "Far Shot");
        int maximum = farShot.Stats.Single(s => s.Key == Stat.DeadeyeProjectileDamagePlusPctFinalMaxAsDistanceTravelledIncreases).Value;
        Assert.Equal(30, maximum);
        foreach (int distance in new[] { 20, 100 })
        foreach (bool allocated in new[] { false, true })
        {
            using var f = new TriggeredSummonTests.Fixture();
            var player = f.Player;
            player.Use(new(1, "far-shot-build", 350, 350, 100, 100, (_, _) => true, []) { Sight = (_, _) => 2 });
            player.Walk.Teleport(100, 100, 0); player.ProjectileRuntimeState = f.Session;
            using var source = GameEvents.PlayerStatSources.Add("Game", (owner, stats) =>
            {
                if (ReferenceEquals(owner, player))
                {
                    stats[Stat.GlobalAlwaysHit] = 1; stats[Stat.GlobalCannotCrit] = 1;
                    stats[Stat.BaseChanceToPoisonOnHitPct] = 100;
                    stats[Stat.DeadeyeProjectileDamagePlusPctFinalMaxAsDistanceTravelledIncreases] = allocated ? maximum : 0;
                }
                return stats;
            });
            Game.ItemsOf(player).Change(PlayerInventories.Weapon1, 1,
                _ => new UniqueCatalog(Program.Items).Create("Windripper", new Random(392))!);
            f.Equip(("Lightning Arrow", 20));
            var gem = Game.GemSkillEffects(player).Single();
            var use = Game.CaptureGemProjectile(player, f.Session, gem.Id, gem, (250, 100), new(0));
            var shot = Assert.IsType<ProjectileOffense>(use.Payload);
            var target = new SpawnedMonster("distance target", new(100 + distance, 100, 0), 0, 0, 1000000)
                { ObjectId = 200, Hostile = true, NoRewards = true };
            player.Area.Monsters[200] = target; player.Area.Grid.Set(new(200), (100 + distance, 100));
            f.Session.Runtime.Release(use with
            {
                Profile = use.Profile with { Count = 1, Chain = 0, Pierce = 0, ContactTargets = null },
                Payload = shot with
                {
                    Hit = GameServer.Core.World.DamagePacket.Of(GameServer.Core.World.DamageType.Physical, 1000, 1000),
                    Poison = new(100, 100, 100, 100, 100, 20)
                }
            });
            f.Session.AdvanceTo(GameServer.Core.Projectiles.ProjectileRuntime.Time(2));
            Assert.Equal(allocated && distance == 100 ? 1300u : 1000u, target.MaxLife - target.Life);
            Assert.Equal(allocated && distance == 100 ? 130d : 100d, target.Poisons.Strongest(2)!.Value.DamagePerSecond);
        }
    }

    [Fact]
    public void Skill_specific_helmet_enchant_adds_projectiles()
    {
        static Dictionary<uint, int> Stats(string effect, int helmet, bool arrowNova)
        {
            bool split = effect is "SplitArrow" or "SplitArrowAltX" or "SplitArrowAltY" or "VaalSplitArrow";
            bool splitting = effect == "SplitArrowAltX";
            bool spark = effect is "Spark" or "SparkAltX" or "SparkAltY" or "VaalSpark";
            return new Dictionary<uint, int>
            {
                [Stat.BaseNumberOfArrows] = split ? splitting ? 1 : 5 : 0,
                [Stat.BaseNumberOfProjectiles] = spark ? 4 : 0,
                [Stat.ProjectileNumberToSplit] = splitting ? 3 : 0,
                [Stat.ModifiersToNumberOfProjectilesInsteadApplyToSplitting] = splitting ? 1 : 0,
                [Stat.ProjectilesRain] = arrowNova ? 1 : 0,
                [Stat.NumberOfAdditionalProjectiles] = arrowNova ? 4 : 0,
                [Stat.SplitArrowNumOfAdditionalProjectiles] = split ? helmet : 0,
                [Stat.SparkNumOfAdditionalProjectiles] = spark ? helmet : 0,
            };
        }

        static GameServer.Core.Projectiles.ProjectileProfile Resolve(string effect, int helmet, bool arrowNova = false)
        {
            var stats = Stats(effect, helmet, arrowNova);
            bool arrows = stats[Stat.BaseNumberOfArrows] > 0;
            return GatewayProjectileSkillProfiles.Resolve(effect,
                arrows ? "Metadata/Projectiles/SplitArrowDefault" : "Metadata/Projectiles/Spark",
                name => stats.GetValueOrDefault(name), 3260, attack: arrows, arrows: arrows);
        }

        foreach (string effect in new[] { "SplitArrow", "SplitArrowAltY", "VaalSplitArrow" })
        {
            Assert.Equal(5, Resolve(effect, 0).Count);
            Assert.Equal(7, Resolve(effect, 2).Count);
        }
        var splittingPlain = Resolve("SplitArrowAltX", 0);
        Assert.Equal(1, splittingPlain.Count);
        Assert.Equal(3, splittingPlain.Split);
        var splittingHelmet = Resolve("SplitArrowAltX", 3);
        Assert.Equal(1, splittingHelmet.Count);
        Assert.Equal(6, splittingHelmet.Split);
        var nova = Resolve("SplitArrowAltX", 3, arrowNova: true);
        Assert.True(nova.CannotSplit);
        Assert.Equal(1, nova.EndEmission!.Child.Count);
        Assert.Equal(10, nova.EndEmission.Child.Split);
        var panel = Stats("SplitArrowAltX", 3, arrowNova: true);
        Game.ApplyProjectilePanelStats(Program.Skills.EffectRow("SplitArrowAltX"), panel);
        Assert.Equal(1, panel[Stat.TotalNumberOfArrowsToFire]);
        Assert.Equal(10, panel[Stat.VirtualArrowNumberToSplit]);

        Assert.Equal(4, Resolve("Spark", 0).Count);
        Assert.Equal(6, Resolve("Spark", 2).Count);
        Assert.Equal(7, Resolve("SparkAltX", 3).Count);
        Assert.Equal(6, Resolve("VaalSpark", 2).Count);
    }
}
