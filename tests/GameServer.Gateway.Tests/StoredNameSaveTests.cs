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
        Assert.Null(CharacterSaves.ModuleData("éva", "test"));

        CharacterSaves.ChangeModuleData("éva", "test", _ => "lower");
        Assert.Equal("upper", CharacterSaves.ModuleData("Éva", "test"));
        Assert.Equal("lower", CharacterSaves.ModuleData("éva", "test"));
    }

    [Theory]
    [InlineData("éva", "éva")]          // stored but not here: not the other one
    [InlineData("éVA", "éVA")]          // A-Z in any case
    [InlineData("лада", "Лада")]        // nobody has that spelling: any case
    [InlineData("МАРК", "МАРК")]        // fits two characters
    [InlineData("НИНА", "НИНА")]        // an account has that spelling
    [InlineData("НИНА", "Нина", false)] // but a character is meant
    [InlineData("ЕВА", "ЕВА")]          // fits a character and an account
    [InlineData("ОЛЬГА", "Ольга")]      // both have the same spelling
    [InlineData("ИВАН", "ИВАН")]        // fits two that are here and not stored
    [InlineData("ОЛЕГ", "ОЛЕГ")]        // fits one here that is not stored and another that is
    [InlineData("anna", "anna")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void Typed_name_never_means_the_wrong_one_of_a_pair(string? typed, string? meant, bool orAccount = true)
    {
        Store("НИНА", "Éva", "éva", "Лада", "Марк", "марк", "Нина");
        Store("ева", "Ева");
        Store("Ольга", "Ольга", "Anna", "олег");
        string?[] here = ["Éva", "Лада", "Марк", "Нина", "Ева", "Ольга", "Иван", "иван", "Олег", "Anna", null];
        Assert.Equal(meant, Saves.TypedName(typed!, here, orAccount));
    }

    static void Store(string name, params string[] characters)
    {
        var store = new SqliteAccountStore(Saves.Db);
        var account = new Account(Guid.NewGuid(), name, "hash", "salt", DateTimeOffset.UnixEpoch);
        store.AddAccount(account);
        foreach (string c in characters)
            store.AddCharacter(new(Guid.NewGuid(), account.Id, c, CharacterClass.Witch, 1, "Standard", "1_1_1",
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch));
    }
}
