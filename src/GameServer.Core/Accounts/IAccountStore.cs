namespace GameServer.Core.Accounts;

public interface IAccountStore
{
    Account? FindAccount(string name);
    /// <summary>Whether an account has this name under OrdinalIgnoreCase: a new name that differs from it only by case,
    /// also beyond A-Z, is refused.</summary>
    bool AccountNameTaken(string name);
    Account? GetAccount(Guid id);
    /// <summary>Every account, by name.</summary>
    IReadOnlyList<Account> Accounts();
    void AddAccount(Account account);
    void UpdateAccount(Account account);
    IReadOnlyList<Character> CharactersOf(Guid accountId);
    Character? FindCharacter(string name);
    /// <summary>Whether a character other than <paramref name="except"/> has this name, compared as
    /// <see cref="AccountNameTaken"/> does.</summary>
    bool CharacterNameTaken(string name, Guid? except = null);
    Character? GetCharacter(Guid id);
    void AddCharacter(Character character);
    void UpdateCharacter(Character character);
    bool RenameCharacter(Guid id, string newName);
    void DeleteCharacter(Guid id);
}
