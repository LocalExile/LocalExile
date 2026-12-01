using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

public sealed class CharacterIdentityCacheTests
{
    static Player MakePlayer(AreaLayout layout, InstanceState instance, string account, GameServer.Core.Accounts.Character character, string league, bool hardcore, bool ssf) =>
        new(layout, 1, 1)
        {
            Instance = instance,
            Character =
            {
                Account = account,
                Name = character.Name,
                Id = character.Id,
                ClassRow = Program.Skills.RowOfClass((int)character.Class),
                League = league,
                Hardcore = hardcore,
                Ssf = ssf,
            },
        };

    [Fact]
    public void Character_rename_and_delete_name_reuse_evicts_stale_inventory_and_equipment_caches()
    {
        TestEnvironment.OpenOwnSaves("char-identity-cache");
        string suffix = Guid.NewGuid().ToString("N")[..6];
        string heroName = $"Hero{suffix}";
        string heroRenamed = $"HeroB{suffix}";
        string muleName = $"Mule{suffix}";
        string oldMuleName = $"OldM{suffix}";
        string finalName = $"Final{suffix}";
        var usedNames = new[] { heroName, heroRenamed, muleName, oldMuleName, finalName };
        try
        {
            var store = new SqliteAccountStore(Saves.Db);
            var accounts = new AccountService(store);
            var account = accounts.Register("ident" + suffix, "pw1234").Value!;
            var hero = accounts.CreateCharacter(account.Id, heroName, CharacterClass.Witch, "Standard").Value!;
            var mule = accounts.CreateCharacter(account.Id, muleName, CharacterClass.Ranger, "SSF Hardcore").Value!;
            var oldMule = accounts.CreateCharacter(account.Id, oldMuleName, CharacterClass.Marauder, "Standard").Value!;

            var layout = new AreaLayout(0x235c, "1_1_town", 300, 300, 100, 100, null, []);
            var instance = new InstanceState();
            var ringType = Program.Items.Find("Iron Ring")!;

            // 1. Rich Standard character logs in, acquires an Iron Ring, and populates per-name Gateway caches.
            var heroPlayer = MakePlayer(layout, instance, account.Name, hero, "Standard", hardcore: false, ssf: false);
            Game.PrepareCharacterForArea(heroPlayer, 1);
            var heroInv = PlayerInventories.For(heroName, Program.Items);
            heroInv.Add(PlayerInventories.MainInventory, 4, 0, ItemCatalog.Create(ringType));
            CharacterSaves.AddExperience(heroName, 0, _ => 99_999u);
            CharacterEquipmentState.Inactive[heroName] = [42u];
            var staleGemSkills = new GemSkillIds();
            GemSkillIds.ByCharacter[heroName] = staleGemSkills;

            // 2. SSF Hardcore mule logs in so it has its own live character_saves row without the ring.
            var mulePlayer = MakePlayer(layout, instance, account.Name, mule, "SSF Hardcore", hardcore: true, ssf: true);
            Game.PrepareCharacterForArea(mulePlayer, 1);
            Assert.DoesNotContain(PlayerInventories.For(muleName, Program.Items).Items(PlayerInventories.MainInventory),
                i => i.Item.TypeHash == ringType.Hash);

            // 3. Exploit path: rename RichHero -> RichHero2, rename SsfMule -> RichHero, then log in as SsfMule under RichHero's old name.
            Assert.True(accounts.RenameCharacter(account.Id, hero.Id, heroRenamed).Ok);
            Assert.True(accounts.RenameCharacter(account.Id, mule.Id, heroName).Ok);

            var renamedMulePlayer = MakePlayer(layout, instance, account.Name, mule with { Name = heroName }, "SSF Hardcore", hardcore: true, ssf: true);
            Game.PrepareCharacterForArea(renamedMulePlayer, 1);
            var renamedMuleInv = PlayerInventories.For(heroName, Program.Items);
            Assert.DoesNotContain(renamedMuleInv.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ringType.Hash);
            Assert.DoesNotContain(42u, CharacterEquipmentState.Inactive.GetValueOrDefault(heroName) ?? []);
            Assert.NotSame(staleGemSkills, GemSkillIds.ByCharacter.GetValueOrDefault(heroName));
            Assert.NotEqual(99_999u, CharacterSaves.Experience(heroName));

            // 4. Legitimate data-loss path: play OldMule (populates stale starter cache), delete OldMule, rename RichHero2 -> OldMule, log in.
            var oldMulePlayer = MakePlayer(layout, instance, account.Name, oldMule, "Standard", hardcore: false, ssf: false);
            Game.PrepareCharacterForArea(oldMulePlayer, 1);
            Assert.True(accounts.DeleteCharacter(account.Id, oldMule.Id).Ok);
            Assert.True(accounts.RenameCharacter(account.Id, hero.Id, oldMuleName).Ok);

            var heroAsOldMule = MakePlayer(layout, instance, account.Name, hero with { Name = oldMuleName }, "Standard", hardcore: false, ssf: false);
            Game.PrepareCharacterForArea(heroAsOldMule, 1);
            var restoredHeroInv = PlayerInventories.For(oldMuleName, Program.Items);
            Assert.Contains(restoredHeroInv.Items(PlayerInventories.MainInventory), i => i.Item.TypeHash == ringType.Hash);

            // 5. Nearest legitimate behavior: re-entering as the same character keeps its inventory, and a normal rename survives reload.
            Game.PrepareCharacterForArea(heroAsOldMule, 1);
            Assert.Same(restoredHeroInv, PlayerInventories.For(oldMuleName, Program.Items));
            Assert.True(accounts.RenameCharacter(account.Id, hero.Id, finalName).Ok);
            PlayerInventories.Forget(finalName);
            var finalPlayer = MakePlayer(layout, instance, account.Name, hero with { Name = finalName }, "Standard", hardcore: false, ssf: false);
            Game.PrepareCharacterForArea(finalPlayer, 1);
            Assert.Contains(PlayerInventories.For(finalName, Program.Items).Items(PlayerInventories.MainInventory),
                i => i.Item.TypeHash == ringType.Hash);
        }
        finally
        {
            foreach (string name in usedNames)
            {
                PlayerInventories.Forget(name);
                CharacterSaves.ForgetExperience(name);
                CharacterEquipmentState.Replaced(name);
            }
            TestEnvironment.ReleaseOwnSaves();
        }
    }
}
