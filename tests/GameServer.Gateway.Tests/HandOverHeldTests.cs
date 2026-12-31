using System.Reflection;

namespace GameServer.Gateway.Tests;

[Collection("Gateway")]
public sealed class HandOverHeldTests
{
    static string[] Held() =>
        (string[])typeof(MonsterModCatalog).GetField("_held", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;

    [Fact]
    public void Duplicate_registration_stays_held_until_second_handle_is_disposed()
    {
        string id = $"LD-5256-{Guid.NewGuid():N}";
        var first = MonsterModCatalog.HandOverHeld(id);
        var second = MonsterModCatalog.HandOverHeld(id);
        first.Dispose();
        first.Dispose();
        Assert.Contains(id, Held());
        second.Dispose();
        Assert.DoesNotContain(id, Held());
    }

    [Fact]
    public void Null_id_throws()
    {
        Assert.ThrowsAny<ArgumentException>(() => MonsterModCatalog.HandOverHeld(null!));
    }
}
