namespace GameServer.Core.Accounts;

public interface IAccountStore
{
    Account? FindAccount(string name);
    /// <summary>Whether an account has this name under OrdinalIgnoreCase: a new name that differs from it only by case,
    /// also beyond A-Z, is refused.</summary>
    bool AccountNameTaken(string name) =>
        Accounts().Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    Account? GetAccount(Guid id);
    /// <summary>Every account, by name.</summary>
    IReadOnlyList<Account> Accounts();
    void AddAccount(Account account);
    void UpdateAccount(Account account);
    IReadOnlyList<Character> CharactersOf(Guid accountId);
    Character? FindCharacter(string name);
    /// <summary>Whether a character other than <paramref name="except"/> has this name, compared as
    /// <see cref="AccountNameTaken"/> does.</summary>
    bool CharacterNameTaken(string name, Guid? except = null) => Accounts().SelectMany(a => CharactersOf(a.Id))
        .Any(c => c.Id != except && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    Character? GetCharacter(Guid id);
    void AddCharacter(Character character);
    void UpdateCharacter(Character character);
    bool RenameCharacter(Guid id, string newName);
    void DeleteCharacter(Guid id);
    /// <summary>Runs a check and the write that depends on it as one. A store that several processes share overrides it
    /// with a transaction.</summary>
    T Atomically<T>(Func<T> work) => work();
}
