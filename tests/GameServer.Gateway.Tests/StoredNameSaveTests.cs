using GameServer.Core.Accounts;
using GameServer.Storage;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class StoredNameSaveTests : IDisposable
{
    public StoredNameSaveTests() => TestEnvironment.OpenOwnSaves("stored-names");
    public void Dispose() => TestEnvironment.ReleaseOwnSaves();

    [Fact]
    public void Saves_are_told_apart_beyond_ascii_case()
    {
        CharacterSaves.ChangeModuleData("Éva", "test", _ => "upper");
        Assert.True(CharacterSaves.EverSaved("ÉVA"));
        Assert.False(CharacterSaves.EverSaved("éva"));
        Assert.Null(CharacterSaves.ModuleData("éva", "test"));

        CharacterSaves.ChangeModuleData("éva", "test", _ => "lower");
        Assert.Equal("upper", CharacterSaves.ModuleData("Éva", "test"));
        Assert.Equal("lower", CharacterSaves.ModuleData("éva", "test"));
    }

    [Theory]
    [InlineData("Éva", true, false)]
    [InlineData("éva", false, true)]
    [InlineData("éVA", false, true)]    // A-Z in any case
    [InlineData("ÉVa", true, false)]
    [InlineData("éвa", false, false)]
    public void Typed_name_of_a_stored_character_means_only_that_one(string typed, bool upper, bool lower)
    {
        var account = Store("Owner", "Éva", "éva");
        var names = Saves.TypedNames(typed);
        Assert.Equal((upper, lower), (names.Equals("Éva", typed), names.Equals("éva", typed)));
        Assert.True(Saves.TypedNames("лада").Equals("Лада", "лада"));    // nobody has that spelling: any case

        new SqliteAccountStore(Saves.Db).UpdateAccount(account with { Name = "лада" });
        Assert.True(Saves.TypedNames("лада").Equals("Лада", "лада"));    // an account has it, a character is meant
        Assert.False(Saves.TypedNames("лада", orAccount: true).Equals("Лада", "лада"));
    }

    static Account Store(string name, params string[] characters)
    {
        var store = new SqliteAccountStore(Saves.Db);
        var account = new Account(Guid.NewGuid(), name, "hash", "salt", DateTimeOffset.UnixEpoch);
        store.AddAccount(account);
        foreach (string c in characters)
            store.AddCharacter(new(Guid.NewGuid(), account.Id, c, CharacterClass.Witch, 1, "Standard", "1_1_1",
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));
        return account;
    }
}
