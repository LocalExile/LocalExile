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
}
