using GameServer.Core.Accounts;
using GameServer.Core.Chat;
using GameServer.Storage;

namespace GameServer.Core.Tests;

// SQLite's NOCASE folds only A-Z: "Éva" and "éva" can both be stored, and no new name may make such a pair.
public sealed class StoredNameTests : IDisposable
{
    readonly string _folder = Path.Combine(Path.GetTempPath(), $"storednames-{Guid.NewGuid():N}");
    string DbPath => Path.Combine(_folder, "saves.db");

    public StoredNameTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    static Account NewAccount(string name) => new(Guid.NewGuid(), name, "hash", "salt", DateTimeOffset.UnixEpoch);
    static Character NewCharacter(Account a, string name) => new(Guid.NewGuid(), a.Id, name, CharacterClass.Witch, 1,
        "Standard", "1_1_1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    [Theory]
    [InlineData("Eva", "EVA", true)]
    [InlineData("Éva", "ÉVA", true)]
    [InlineData("Éva", "éva", false)]
    [InlineData("Лада", "лада", false)]
    [InlineData("Eva", "Evan", false)]
    public void Comparer_and_key_fold_only_ascii(string a, string b, bool same)
    {
        var names = SaveNameComparer.Instance;
        Assert.Equal(same, names.Equals(a, b));
        Assert.Equal(same, names.Key(a) == names.Key(b));
        if (same) Assert.Equal(names.GetHashCode(a), names.GetHashCode(b));
    }

    // Why an ASCII name needs no search for other spellings.
    [Fact]
    public void No_other_letter_folds_to_an_ascii_one()
    {
        string ascii = string.Concat(Enumerable.Range(0, 128).Select(i => (char)i));
        for (int c = 128; c <= char.MaxValue; c++)
            Assert.False(ascii.Contains((char)c, StringComparison.OrdinalIgnoreCase), $"U+{c:X4}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void New_name_differing_only_by_case_is_taken(bool sqlite)
    {
        using var db = sqlite ? new SaveDatabase(DbPath) : null;
        IAccountStore store = db is null ? new JsonAccountStore() : new SqliteAccountStore(db);
        var service = new AccountService(store);
        var a = service.Register("Éva", "password").Value!;
        var c = service.CreateCharacter(a.Id, "Лада", CharacterClass.Witch).Value!;
        var d = service.CreateCharacter(a.Id, "Other", CharacterClass.Witch).Value!;

        Assert.Equal(AuthError.NameTaken, service.Register("éva", "password").Error);
        Assert.Equal(AuthError.CharacterNameTaken,
            service.CreateCharacter(a.Id, "лада", CharacterClass.Witch).Error);
        Assert.Equal(AuthError.CharacterNameTaken, service.RenameCharacter(a.Id, d.Id, "ЛАДА").Error);
        Assert.False(store.CharacterNameTaken("лада", except: c.Id));
        Assert.True(service.RenameCharacter(a.Id, c.Id, "лада").Ok);   // its own name in another case
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Existing_pair_is_told_apart(bool sqlite)
    {
        using var db = sqlite ? new SaveDatabase(DbPath) : null;
        IAccountStore store = db is null ? new JsonAccountStore() : new SqliteAccountStore(db);
        Account a = NewAccount("Éva"), b = NewAccount("éva");
        store.AddAccount(a);
        store.AddAccount(b);
        Character upper = NewCharacter(a, "Éva"), lower = NewCharacter(b, "éva");
        store.AddCharacter(upper);
        store.AddCharacter(lower);

        var service = new AccountService(store);
        Assert.Equal(b.Id, store.FindAccount("éva")!.Id);
        Assert.Equal(upper.Id, service.CharacterOf(a.Id, "Éva")?.Id);
        Assert.Equal(lower.Id, service.CharacterOf(b.Id, "éVA")?.Id);   // A-Z in any case
        Assert.Null(service.CharacterOf(a.Id, "éva"));                  // another account's
    }

    [Fact]
    public void Save_rename_moves_only_the_named_save()
    {
        using var db = new SaveDatabase(DbPath);
        void Save(string name) => db.Atomically(() =>
        {
            using var c = db.Command("INSERT INTO character_saves (name, has_inventories) VALUES ($name, 0)",
                ("$name", name));
            c.ExecuteNonQuery();
        });
        Save("Éva");
        Save("éva");
        Assert.False(db.RenameCharacterSave("Éva", "éva"));   // the other one's save is there
        Assert.True(db.RenameCharacterSave("Éva", "ÉVA"));    // its own name in another case
        Assert.True(db.RenameCharacterSave("éva", "Evelyn"));
        Assert.Equal("ÉVA,Evelyn", db.Read(() =>
        {
            using var c = db.Command(
                "SELECT group_concat(name, ',') FROM (SELECT name FROM character_saves ORDER BY id)");
            return c.ExecuteScalar();
        }));
    }

    [Fact]
    public void Whisper_reaches_only_the_named_member()
    {
        var hub = new ChatHub();
        var got = new List<string>();
        ChatMember Enter(string name) => hub.Enter(name, f => got.Add($"{name}: {f.Type} {f.Name}"))!;
        ChatMember upper = Enter("Лада"), lower = Enter("лада"), from = Enter("Third");
        Assert.Equal(("Лада", "лада"), (upper.Name, lower.Name));

        hub.Handle(from, new ChatFrame(ChatFrame.Whisper, "лада", Text: "hi"));
        Assert.Equal([$"лада: {ChatFrame.Whisper} Third", $"Third: {ChatFrame.Whispered} лада"], got);
        got.Clear();
        hub.Leave(lower);
        hub.Handle(from, new ChatFrame(ChatFrame.Whisper, "лада", Text: "hi"));
        Assert.Equal([$"Third: {ChatFrame.Offline} лада"], got);
    }

    // Auth and the dev host can have the file open at once. Each round releases both requests together.
    [Theory]
    [InlineData("register")]
    [InlineData("create")]
    [InlineData("rename")]
    public async Task Two_open_databases_cannot_both_take_a_name(string how)
    {
        using var one = new SaveDatabase(DbPath);
        using var two = new SaveDatabase(DbPath);
        var store = new SqliteAccountStore(one);
        AccountService[] services = [new(store), new(new SqliteAccountStore(two))];
        for (int i = 0; i < 10; i++)
        {
            string tail = "va" + (char)('a' + i);
            string[] names = ["É" + tail, "é" + tail];
            var owners = how == "register" ? [] : new[] { "one", "two" }
                .Select(n => services[0].Register(n + tail, "password").Value!).ToArray();
            var ids = how != "rename" ? null : owners.Select(o =>
                services[0].CreateCharacter(o.Id, o.Name, CharacterClass.Witch).Value!.Id).ToArray();
            using var start = new Barrier(2);
            var errors = await Task.WhenAll(new[] { 0, 1 }.Select(k => Task.Run(() =>
            {
                start.SignalAndWait();
                return ids is not null ? services[k].RenameCharacter(owners[k].Id, ids[k], names[k]).Error
                    : how == "create"
                        ? services[k].CreateCharacter(owners[k].Id, names[k], CharacterClass.Witch).Error
                        : services[k].Register(names[k], "password").Error;
            })));
            Assert.Equal([AuthError.None, how == "register" ? AuthError.NameTaken : AuthError.CharacterNameTaken],
                errors.Order());
            Assert.Single(names, n => how == "register" ? store.FindAccount(n) is not null
                : store.FindCharacter(n) is not null);
        }
    }
}
