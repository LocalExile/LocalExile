using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Core.Protocol.Login;

/// <summary>
/// Server-side state of one official-client login connection after the key exchange: decoded C→S messages in,
/// S→C replies out. No sockets or crypto here (GameServer.Auth does those).
/// </summary>
public sealed class LoginServerSession(AccountService accounts)
{
    /// <summary>The class byte from saved progression, including the main ascendancy.</summary>
    public Func<Character, byte> CharacterListClass { get; init; } = c => (byte)c.Class;
    /// <summary>0x04 result codes. 0 moves the client to logged-in state 3 (0x142145ae0 case 4). Non-zero codes are
    /// BackendErrors rows + 1: the client showed 5 as "The specified account does not exist." (row 4, live 2026-10-16),
    /// so 6 is row 5 InvalidPassword.</summary>
    public const ushort ResultOk = 0, ResultAccountDoesNotExist = 5, ResultInvalidPassword = 6;

    /// <summary>Set after a failed login. The client keeps the connection open and ignores Log In until the server closes
    /// it (live 2026-10-16), so the transport should disconnect once the reply is sent.</summary>
    public bool Failed { get; private set; }

    /// <summary>0x04 Flags0 bits (0x142145ae0 case 4).</summary>
    public const byte FlagScionUnlocked = 0x01, FlagEmailVerified = 0x20;

    /// <summary>The full Flags0 byte for a verified 3.29 account. Every account has Scion access.</summary>
    public const byte FlagVerified = FlagEmailVerified | FlagScionUnlocked;

    /// <summary>The leagues sent in 0x1b after login: the create screen offers them (with none its Create button stays
    /// disabled).</summary>
    public LeagueCatalog Leagues { get; init; } = LeagueCatalog.Startup;

    public Session? Session { get; private set; }
    public Account? Account { get; private set; }

    public IReadOnlyList<ILoginMessage> Handle(ILoginMessage message) => message switch
    {
        AccountLogin m => Login(m),
        // Sent when the character screen opens (0x140d13090, only in logged-in state 3). Answered with the character
        // list 0x15 (stored at login+0xe68 and shown by the character screen 0x140d125c0; live-tested).
        EmptyMessage { MessageId: 0x18 } => [CharacterList()],
        // Play on the character screen sends 0x0e (u8 0, u32 0: character index?; captured 2026-10-16). It waits
        // ("Contacting Server...") for the instance assignment 0x14.
        U8U32 m => EnterGame(m),
        CreateCharacter m => Create(m),
        // Delete on the character screen, after its confirmation (0x140cfaf60): the character's name and a byte (0 live).
        WStringU8Message { MessageId: DeleteCharacterId } m => Delete(m.Text),
        // Change password (0x140cf30c0): SHA-256(UTF-16LE old password), SHA-256(UTF-16LE new password) → S→C 0x0b.
        TwoDigests { MessageId: ChangePasswordId } m => ChangePassword(m),
        // Rename character (0x140d15c80 → 0x1406a6e00 → 0x140d26970 → 0x1421471e0): old name, new name, flag → 0x15 + 0x3e.
        // Note: Create Account on the login screen (new_account_button, 0x140d04b97) launches a browser URL via ShellExecuteW
        // and sends no login TCP message.
        TwoWStringsBool { MessageId: RenameCharacterId } m => Rename(m),
        // "Leagues with progress" (0x140d166d0 → 0x140cc82a0): consecutive (source, parent) league pairs a character
        // could migrate progress from. Empty shows "There are no available leagues to migrate progress from."
        EmptyMessage { MessageId: 0x19 } => Session is null ? [] : [new LeaguesWithProgress(0, LeaguesWithProgressList())],
        // Private / event league pagination (sender 0x1421473d0, caller 0x1408b4400): (limit, offset = login+0xe58) → S→C 0x1b (Append = true).
        TwoU16 { MessageId: LeaguePageRequestId } m => LeaguePage(m),
        // Single-character league migration (sender 0x1421476c0, caller 0x1408b4220): wstr characterName → 0x15 + 0x44.
        WStringMessage { MessageId: MigrateCharacterId } m => MigrateCharacter(m.Text),
        // Migrate All league progress & characters (sender 0x1421477b0, callers 0x1408b4220 / 0x140d26870): wstr leagueName → 0x15 + 0x44.
        WStringMessage { MessageId: MigrateLeagueAllId } m => MigrateAll(m.Text),
        _ => [],
    };

    /// <summary>Asynchronous message dispatch: awaits <see cref="CharacterCreatedAsync"/> on character creation before
    /// sending S→C 0x15 / 0x13 so initial town and level overrides take effect before the client enters the game.</summary>
    public async Task<IReadOnlyList<ILoginMessage>> HandleAsync(ILoginMessage message) => message switch
    {
        CreateCharacter m => await CreateAsync(m),
        _ => Handle(message),
    };

    /// <summary>Where 0x14 sends the client: the instance (game) server, GameServer.Gateway.</summary>
    public string InstanceHost { get; init; } = "127.0.0.1";
    public ushort InstancePort { get; init; } = 6112;

    /// <summary>Derives the 0x14 instance key from the ticket; GameServer.Gateway must use the same secret.</summary>
    public InstanceKeyring Keyring { get; init; } = InstanceKeyring.Random();

    /// <summary>
    /// 0x14 for the account's first character. The area hash is WorldAreas.HASH16 (Lioneye's Watch, 1_1_town = 0x235c
    /// in 3.29.3b); an unknown hash makes the client throw "Area reported by instance does not exist". +0x30 is the port
    /// (live-verified). The client echoes +0x34 (here the IPv4 address) in instance 0x0E and the ticket at +0x38 in
    /// instance 0x0F. The 64 key bytes become the instance connection's Salsa20 key material (Agents/docs/re/010). Data8 is
    /// derived per ticket via <see cref="InstanceKeyring.Data8"/> and verified against the client's 0x0E SipHash-2-4 digest.
    /// </summary>
    private ILoginMessage[] EnterGame(U8U32 play)
    {
        if (Session is null) return [];
        var characters = accounts.Characters(Session.AccountId);
        if (characters.Count == 0) return [];
        // The u32 is the character's index in the 0x15 list (official servers: the character that enters is that entry).
        var chosen = characters[(int)Math.Min(play.CharacterIndex, (uint)characters.Count - 1)];
        // Void characters are listed and cannot be entered, nor can those of a league that has ended or is not loaded.
        if (!HardcoreDeathRules.CanEnter(chosen) || !Leagues.CanEnter(chosen.League))
            return [CharacterList(), new U16Message(0x0f, ResultLeagueDoesNotExist)];
        // Last played now: the character screen selects it next time (CharacterList's LastPlayed).
        accounts.Touch(Session.AccountId, chosen.Id, chosen.AreaId);
        lock (_activeCharacterLock)
        {
            _characterName = chosen.Name;
            _characterId = chosen.Id;
            _selectionVersion++;
        }
        CharacterLeague = Leagues.ResolveSavedLeague(chosen.League);
        CharacterClass = chosen.Class;
        CharacterLevel = chosen.Level;
        CharacterPortraitFrame = chosen.PortraitFrame;
        CharacterLastTown = chosen.LastTown;
        if (Assign is not null)
        {
            var (area, assigned) = Assign(this);
            return [InstanceAssignment(area, assigned)];
        }
        return [InstanceAssignment(0x235c, Keyring.NewTicket())];
    }

    private readonly Lock _activeCharacterLock = new();
    private string? _characterName;
    private Guid? _characterId;
    private long _selectionVersion;

    /// <summary>The character chosen with Play (0x0e), once in game.</summary>
    public string? CharacterName { get { lock (_activeCharacterLock) return _characterName; } }
    public Guid? CharacterId { get { lock (_activeCharacterLock) return _characterId; } }
    public long SelectionVersion { get { lock (_activeCharacterLock) return _selectionVersion; } }

    /// <summary>Clears the active character once Auth confirms its latest instance connection left.</summary>
    public void ClearActiveCharacter(string name) => ClearActiveCharacter(name, null);

    /// <summary>A delayed disconnect or expiry only clears the Play selection it belonged to.</summary>
    public void ClearActiveCharacter(string name, long? selectionVersion)
    {
        lock (_activeCharacterLock)
        {
            if (selectionVersion is { } version && version != _selectionVersion
                || !string.Equals(_characterName, name, StringComparison.OrdinalIgnoreCase)) return;
            _characterName = null;
            _characterId = null;
        }
    }

    /// <summary>The chosen character's offered or historical league (null if neither catalog knows it).</summary>
    public League? CharacterLeague { get; private set; }

    /// <summary>The chosen character's class.</summary>
    public CharacterClass CharacterClass { get; private set; } = CharacterClass.Witch;

    /// <summary>The chosen character's level (the Auth server changes it for /set_level, so later tickets carry it).</summary>
    public int CharacterLevel { get; set; } = 1;

    /// <summary>The chosen character's portrait frame at login: a pick in game waits for the next Play.</summary>
    public ushort CharacterPortraitFrame { get; private set; }

    /// <summary>The chosen character's last town (WorldAreas Id, null = none yet): where Play puts it.</summary>
    public string? CharacterLastTown { get; private set; }

    /// <summary>Picks the area and ticket for Play (GameServer.Auth: the instance registry). Without it: Lioneye's
    /// Watch with a fresh ticket.</summary>
    public Func<LoginServerSession, (ushort Area, uint Ticket)>? Assign { get; init; }

    /// <summary>0x14 sending the client to <paramref name="areaHash16"/> on the instance server with
    /// <paramref name="ticket"/>. Only at character select: in game the client ignores login 0x14 and area changes use
    /// instance 0x27 (Agents/docs/protocol/09-area-change.md).</summary>
    public InstanceInfo InstanceAssignment(ushort areaHash16, uint ticket)
    {
        uint ip = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(System.Net.IPAddress.Parse(InstanceHost).GetAddressBytes());
        return new InstanceInfo(InstanceHost, InstancePort, ip, areaHash16, ticket, Keyring.Key(ticket), Keyring.Data8(ticket), 0);
    }

    private ILoginMessage[] Login(AccountLogin m)
    {
        var r = m.Flag95
            ? accounts.LoginWithSavedClientCredential(m.Account, m.PasswordDigest, m.MachineIdA, m.MachineIdB)
            : accounts.LoginWithClientDigest(m.Account, m.PasswordDigest);
        if (!r.Ok)
        {
            Failed = true;
            ushort code = r.Error == AuthError.NotFound ? ResultAccountDoesNotExist : ResultInvalidPassword;
            return [new LoginResult(code, "", new byte[32], 0, 0, [])];
        }
        Session = r.Value;
        Account = accounts.GetAccount(Session!.AccountId);
        // The wide string is shown to the player in a message box (live test 2026-10-16: sending the account name popped up
        // "devtester" with an OK button), so it stays empty. Digest is the 32-byte saved credential;
        // Flag94 requests remembering it; Flag95 identifies a subsequent login using it instead of a password digest.
        // The real client waits for a push after 0x04; an empty 0x1b moves it on to the character screen, which then
        // asks for the character list with 0x18 (captured 2026-10-16). What 0x1b's own entries are is still unknown.
        // Flags0 bit 5 → login+0xea8: the account's email is verified. With it clear the character screen builds the
        // "Your account is not verified" panel (0x140d19600) and chat/trade features are locked.
        byte[] remembered = m.Flag94 ? accounts.SavedClientCredential(Session.AccountId, m.MachineIdA, m.MachineIdB) : new byte[32];
        // Data (login+0xe30) is the account name in UTF-8: listener 0x140d0fd50 hands it to the item filter manager, which
        // needs it to fetch the online filter list when Options opens; that fetch is what rescans the local filter folder.
        byte[] accountName = System.Text.Encoding.UTF8.GetBytes(Account?.Name ?? m.Account);
        return [new LoginResult(ResultOk, "", remembered, FlagVerified, 0, accountName),
                new LeagueList(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Leagues.Entries(), false, false)];
    }

    /// <summary>0x15: the characters, then LastPlayed (→ character screen +0x280: the index of the character it selects, the
    /// last played one here; verified live 2026-10-22) and CharacterSlots, the character slots (login+0xe81 → character screen
    /// +0x281): its Create Character button is enabled only while the account has fewer characters than that
    /// (0x140d17cf0; 0 kept it greyed out, live 2026-10-18).</summary>
    private List15 CharacterList() => new(CharacterEntries(), LastPlayedIndex(), (byte)Math.Clamp(accounts.MaxCharacters, 0, 255), []);

    /// <summary>The list index of the account's most recently played character (Play updates LastPlayedUtc), 0 for none.</summary>
    private byte LastPlayedIndex()
    {
        if (Session is null) return 0;
        var characters = accounts.Characters(Session.AccountId);
        int best = 0;
        for (int i = 1; i < characters.Count; i++)
            if (characters[i].LastPlayedUtc > characters[best].LastPlayedUtc) best = i;
        return (byte)Math.Min(best, 255);
    }

    /// <summary>C→S 0x0a: change password (two UTF-16LE SHA-256 digests); answered with S→C 0x0b (u16 result).</summary>
    public const ushort ChangePasswordId = 0x0a, ChangePasswordResultId = 0x0b;

    /// <summary>C→S 0x0c: delete a character; answered with S→C 0x0d (u16 result).</summary>
    public const ushort DeleteCharacterId = 0x0c, DeleteCharacterResultId = 0x0d;

    /// <summary>C→S 0x3d: rename a character (old name, new name, bool flag); answered with S→C 0x3e (u16 result, bool flag).</summary>
    public const ushort RenameCharacterId = 0x3d, RenameCharacterResultId = 0x3e;

    /// <summary>C→S 0x1c: private/event league pagination (u16 limit, u16 offset = login+0xe58); answered with S→C 0x1b (Append = true).</summary>
    public const ushort LeaguePageRequestId = 0x1c;

    /// <summary>C→S 0x3f (single character) / 0x40 (Migrate All league) → S→C 0x15 + S→C 0x44 (u16 result; non-zero shows MigrationFailedTitle at 0x140d16fa0).</summary>
    public const ushort MigrateCharacterId = 0x3f, MigrateLeagueAllId = 0x40, MigrateResultId = 0x44;

    /// <summary>BackendErrors row 15 + 1 ("CharacterDoesNotExist"); the delete screen shows any non-zero code's text.</summary>
    public const ushort ResultCharacterDoesNotExist = 16;

    /// <summary>BackendErrors row 568 + 1 ("ActionTemporarilyDisabled": "This action has been temporarily disabled.").</summary>
    public const ushort ResultActionTemporarilyDisabled = 569;

    /// <summary>Called with the deleted character's name (GameServer.Auth: sets its save aside).</summary>
    public Action<string>? CharacterDeleted { get; init; }

    /// <summary>True when the named character currently has an active login link, ticket or instance and cannot be renamed, deleted or migrated.</summary>
    public Func<string, bool>? IsCharacterActive { get; init; }

    /// <summary>Called with (oldName, newName) after a character rename commits (GameServer.Auth: migrates any legacy JSON save).</summary>
    public Action<string, string>? CharacterRenamed { get; init; }

    /// <summary>Called with (characterName, sourceLeague, targetLeague) after a character league migration commits.</summary>
    public Action<string, string, string>? CharacterMigrated { get; init; }

    /// <summary>Optional overrides returned by the instance server after a character is created, applied before S→C 0x15 / 0x13.</summary>
    public sealed record CharacterCreatedEffects(string? StartingAreaId = null, int? StartingLevel = null, bool SuppressStartKit = false);

    /// <summary>Called after a new character commits to the account store and before S→C 0x15 / 0x13 are built.</summary>
    public Func<Character, League, IReadOnlyDictionary<string, string>, Task<CharacterCreatedEffects?>>? CharacterCreatedAsync { get; init; }

    /// <summary>Whether a <see cref="CharacterCreatedEffects.StartingAreaId"/> is a valid login town for <see cref="AccountService.SetLastTown"/>.</summary>
    public Func<string, bool>? IsValidStartingArea { get; init; }

    /// <summary>Change password (0x0a) → 0x0b result 0 (ChangePasswordScreen 0x140cf3650 clears saved password and
    /// succeeds), or BackendErrors code on invalid old password.</summary>
    private ILoginMessage[] ChangePassword(TwoDigests m)
    {
        if (Session is null) return [];
        var r = accounts.ChangePasswordWithClientDigest(Session.AccountId, m.DigestA, m.DigestB);
        if (!r.Ok) return [new U16Message(ChangePasswordResultId, ResultInvalidPassword)];
        Account = r.Value;
        return [new U16Message(ChangePasswordResultId, ResultOk)];
    }

    // The account's character of that name. An older account can have two names that differ only by case: the exact one first.
    private Character? OwnCharacter(string name)
    {
        var own = accounts.Characters(Session!.AccountId);
        return own.FirstOrDefault(c => c.Name == name)
            ?? own.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Rename character (0x3d) → updated character list (0x15) then 0x3e result 0 (handler 0x140d16a40), or
    /// 0x3e with a BackendErrors code on failure.</summary>
    private ILoginMessage[] Rename(TwoWStringsBool m)
    {
        if (Session is null) return [];
        var c = OwnCharacter(m.A.Trim());
        if (c is null) return [new U16Bool(ResultCharacterDoesNotExist, m.Flag)];
        if (string.Equals(CharacterName, c.Name, StringComparison.OrdinalIgnoreCase)
            || IsCharacterActive?.Invoke(c.Name) == true)
            return [new U16Bool(ResultCharacterNameInvalid, m.Flag)];
        string newName = m.B.Trim();
        if (newName.Length < 3) return [new U16Bool(ResultCharacterNameTooShort, m.Flag)];
        if (newName.Length > 23) return [new U16Bool(ResultCharacterNameTooLong, m.Flag)];
        var r = accounts.RenameCharacter(Session.AccountId, c.Id, newName);
        if (!r.Ok)
            return [new U16Bool(r.Error switch
            {
                AuthError.CharacterNameTaken => ResultCharacterNameTaken,
                AuthError.NotFound => ResultCharacterDoesNotExist,
                _ => ResultCharacterNameInvalid,
            }, m.Flag)];
        CharacterRenamed?.Invoke(c.Name, newName);
        return [CharacterList(), new U16Bool(ResultOk, m.Flag)];
    }

    /// <summary>
    /// Delete character (0x0c) → the new character list (0x15), then 0x0d result 0, on which the delete screen
    /// (0x140cfb5b0, listener at +0xa90) closes back to the list; non-zero shows the BackendErrors text.
    /// </summary>
    private ILoginMessage[] Delete(string name)
    {
        if (Session is null) return [];
        var c = OwnCharacter(name);
        if (c is null)
            return [new U16Message(DeleteCharacterResultId, ResultCharacterDoesNotExist)];
        if (string.Equals(CharacterName, c.Name, StringComparison.OrdinalIgnoreCase)
            || IsCharacterActive?.Invoke(c.Name) == true)
            return [new U16Message(DeleteCharacterResultId, ResultCharacterNameInvalid)];
        if (!accounts.DeleteCharacter(Session.AccountId, c.Id).Ok)
            return [new U16Message(DeleteCharacterResultId, ResultCharacterDoesNotExist)];
        CharacterDeleted?.Invoke(c.Name);
        return [CharacterList(), new U16Message(DeleteCharacterResultId, ResultOk)];
    }

    /// <summary>0x13 result codes: BackendErrors rows + 1, as for 0x04.</summary>
    public const ushort ResultCharacterNameTaken = 21, ResultCharacterNameInvalid = 22, ResultCharacterNameTooShort = 23,
        ResultCharacterNameTooLong = 24, ResultInvalidClass = 25, ResultLeagueDoesNotExist = 26, ResultTooManyCharacters = 49;

    /// <summary>
    /// Create character (0x12) → 0x13 with the result; on success the new character list (0x15) goes first, and the
    /// client then enters the game with the new character (Play, 0x0e). The class comes from <see cref="ClassOf"/>.
    /// </summary>
    private ILoginMessage[] Create(CreateCharacter m)
    {
        if (CreateCore(m) is not var (reply, _, _, _)) return [];
        return reply;
    }

    private async Task<ILoginMessage[]> CreateAsync(CreateCharacter m)
    {
        if (CreateCore(m) is not var (earlyReply, created, league, options)) return [];
        if (created is null || league is null) return earlyReply;
        if (CharacterCreatedAsync is not null)
        {
            var effects = await CharacterCreatedAsync(created, league, options);
            ApplyCreationEffects(created, effects);
        }
        // The list first: on 0 the create screen (0x140cf7fb0) looks the new character up by name in the character list
        // and sends Play (0x0e) with its index; with the list sent after 0x13 it was not there yet and the client waited
        // on "Contacting Server..." (live 2026-10-18).
        return [CharacterList(), new CreateCharacterResult(ResultOk, false)];
    }

    private (ILoginMessage[] Reply, Character? Created, League? League, IReadOnlyDictionary<string, string> Options)? CreateCore(CreateCharacter m)
    {
        if (Session is null) return null;
        var league = Leagues.Find(m.League);
        if (league is null) return ([new CreateCharacterResult(ResultLeagueDoesNotExist, false)], null, null, EmptyOptions);
        if (league.Private && !league.PasswordMatches(m.PasswordDigest))
            return ([new CreateCharacterResult(ResultInvalidPassword, false)], null, null, EmptyOptions);
        var (_, options) = ParseStartState(m.S78);
        if (ClassOf(m) is not { } cls) return ([new CreateCharacterResult(ResultInvalidClass, false)], null, null, options);
        string name = m.Name.Trim();
        if (name.Length < 3) return ([new CreateCharacterResult(ResultCharacterNameTooShort, false)], null, null, options);
        if (name.Length > 23) return ([new CreateCharacterResult(ResultCharacterNameTooLong, false)], null, null, options);
        var r = accounts.CreateCharacter(Session.AccountId, name, cls, league.Name);
        if (!r.Ok)
            return ([new CreateCharacterResult(r.Error switch
            {
                AuthError.CharacterNameTaken => ResultCharacterNameTaken,
                AuthError.LimitReached => ResultTooManyCharacters,
                AuthError.InvalidClass => ResultInvalidClass,
                _ => ResultCharacterNameInvalid,
            }, false)], null, null, options);
        return ([CharacterList(), new CreateCharacterResult(ResultOk, false)], r.Value, league, options);
    }

    private void ApplyCreationEffects(Character created, CharacterCreatedEffects? effects)
    {
        if (effects is null) return;
        if (effects.StartingLevel is int level and >= 1 and <= 100 && level != created.Level)
            accounts.SetLevel(created.Name, level);
        if (effects.StartingAreaId is { Length: > 0 } rawArea)
        {
            string areaId = rawArea.Trim();
            if (areaId.Length > 0 && (IsValidStartingArea is null || IsValidStartingArea(areaId)))
                accounts.SetLastTown(created.Name, areaId);
        }
    }

    private const string OptionDelimiter = "|nm:";
    private const int MaxOptionChars = 1024;
    private const int MaxOptionCount = 32;
    private static readonly IReadOnlyDictionary<string, string> EmptyOptions =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>Splits an optional <c>|nm:k=v&amp;...</c> suffix off <see cref="CreateCharacter.S78"/> into the base
    /// start-state identifier and structured key/value options. Returns an empty dictionary when no suffix is present.</summary>
    public static (string BaseState, IReadOnlyDictionary<string, string> Options) ParseStartState(string? s78)
    {
        if (string.IsNullOrEmpty(s78)) return ("", EmptyOptions);
        int idx = s78.IndexOf(OptionDelimiter, StringComparison.Ordinal);
        if (idx < 0) return (s78, EmptyOptions);
        string baseState = s78[..idx];
        string tail = s78[(idx + OptionDelimiter.Length)..];
        if (tail.Length == 0) return (baseState, EmptyOptions);
        if (tail.Length > MaxOptionChars) tail = tail[..MaxOptionChars];
        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in tail.Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (parsed.Count >= MaxOptionCount) break;
            int eq = part.IndexOf('=');
            string rawKey = eq >= 0 ? part[..eq].Trim() : part;
            if (rawKey.Length == 0) continue;
            string rawVal = eq >= 0 ? part[(eq + 1)..].Trim() : "";
            string key = SafeUnescape(rawKey);
            if (key.Length == 0) continue;
            parsed[key] = SafeUnescape(rawVal);
        }
        return (baseState, parsed.Count == 0 ? EmptyOptions : new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(parsed));
    }

    private static string SafeUnescape(string value)
    {
        if (!value.Contains('%')) return value;
        try { return Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return value; }
    }

    /// <summary>Characters.dat Id → class (CharacterClass is Characters.dat IntegerId).</summary>
    private static readonly Dictionary<string, CharacterClass> ClassIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Metadata/Characters/StrDexInt/StrDexInt"] = CharacterClass.Scion, ["Metadata/Characters/Str/Str"] = CharacterClass.Marauder,
        ["Metadata/Characters/Dex/Dex"] = CharacterClass.Ranger, ["Metadata/Characters/Int/Int"] = CharacterClass.Witch,
        ["Metadata/Characters/StrDex/StrDex"] = CharacterClass.Duelist, ["Metadata/Characters/StrInt/StrInt"] = CharacterClass.Templar,
        ["Metadata/Characters/DexInt/DexInt"] = CharacterClass.Shadow,
    };

    /// <summary>CharacterStartStates.dat Ids start with the class's attributes (DexDefault: the Ranger), longest first.</summary>
    private static readonly (string Prefix, CharacterClass Class)[] StartStatePrefixes =
    [
        ("StrDexInt", CharacterClass.Scion), ("StrDex", CharacterClass.Duelist), ("StrInt", CharacterClass.Templar),
        ("DexInt", CharacterClass.Shadow), ("Str", CharacterClass.Marauder), ("Dex", CharacterClass.Ranger), ("Int", CharacterClass.Witch),
    ];

    /// <summary>The class of a 0x12 request. S78 is the chosen CharacterStartStates.dat Id ("DexDefault" for a Ranger,
    /// live 2026-10-18; the u32s were 0), optionally followed by a <c>|nm:k=v&amp;...</c> suffix; a Characters.dat Id or
    /// class name is accepted too, then a class number.</summary>
    public static CharacterClass? ClassOf(CreateCharacter m)
    {
        var (baseState, _) = ParseStartState(m.S78);
        if (ClassIds.TryGetValue(baseState, out var c)) return c;
        if (Enum.TryParse<CharacterClass>(baseState, true, out c) && Enum.IsDefined(c)) return c;
        foreach (var (prefix, cls) in StartStatePrefixes)
            if (baseState.StartsWith(prefix, StringComparison.Ordinal)) return cls;
        foreach (uint v in (ReadOnlySpan<uint>)[m.U50, m.U54])
            if (v <= (uint)CharacterClass.Shadow) return (CharacterClass)v;
        return null;
    }

    private ILoginMessage[] LeaguePage(TwoU16 m)
    {
        if (Session is null) return [];
        var page = Leagues.PrivateEntries(offset: m.B, limit: m.A);
        return [new LeagueList(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), page, false, Append: true)];
    }

    private ILoginMessage[] MigrateCharacter(string rawName)
    {
        if (Session is null) return [];
        var c = OwnCharacter(rawName.Trim());
        if (c is null || c.HardcoreDeath?.PermanentlyDead == true)
            return [new U16Message(MigrateResultId, ResultCharacterDoesNotExist)];
        if (string.Equals(CharacterName, c.Name, StringComparison.OrdinalIgnoreCase) || IsCharacterActive?.Invoke(c.Name) == true)
            return [new U16Message(MigrateResultId, ResultLeagueDoesNotExist)];
        if (Leagues.FindLoaded(c.League) is not { Parent: { Length: > 0 } parentName } source
            || string.Equals(parentName, HardcoreDeathRules.VoidLeague, StringComparison.OrdinalIgnoreCase)
            || Leagues.FindLoaded(parentName) is not { } parent
            || source.Disabled || parent.Disabled
            || !SupportsManualProgressMigration(source, parent))
            return [new U16Message(MigrateResultId, ResultLeagueDoesNotExist)];
        var r = accounts.MigrateCharacterLeague(Session.AccountId, c.Id, parent.Name);
        if (r.Error == AuthError.MigrationUnavailable)
            return [new U16Message(MigrateResultId, ResultActionTemporarilyDisabled)];
        if (!r.Ok) return [new U16Message(MigrateResultId, ResultCharacterDoesNotExist)];
        CharacterMigrated?.Invoke(c.Name, source.Name, parent.Name);
        return [CharacterList(), new U16Message(MigrateResultId, ResultOk)];
    }

    // Bulk Migrate All (C→S 0x40) requires atomic league-stash, gold, Delve, quest-flag, and module-data transfer
    // across Auth and Gateway caches; refuse cleanly with ActionTemporarilyDisabled without moving any characters.
    private ILoginMessage[] MigrateAll(string rawLeague) =>
        Session is null ? [] : [new U16Message(MigrateResultId, ResultActionTemporarilyDisabled)];

    /// <summary>
    /// Builds the S→C 0x1a (<see cref="LeaguesWithProgress"/>) vector for C→S 0x19. The client migration panel
    /// (<c>0x140d171a0</c> → <c>0x140d166d0</c> → <c>0x140cc82a0</c>) iterates the vector in consecutive
    /// <c>(source, parent)</c> pairs (<c>r15 += 2</c>, row constructor <c>0x140cc72b0</c>), formatting the first entry
    /// with <c>LeaguesWithProgressEntryLabel</c> (<c>"League: {0}"</c>, ClientString <c>0x16ca</c>) and the second with
    /// <c>LeaguesWithProgressEntryParentLabel</c> (<c>"Parent League: {0}"</c>, ClientString <c>0x16cb</c>).
    /// </summary>
    private LeagueEntry[] LeaguesWithProgressList()
    {
        if (Session is null) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pairs = new List<(League Source, League Parent)>();
        foreach (var c in accounts.Characters(Session.AccountId))
        {
            if (c.HardcoreDeath?.PermanentlyDead == true) continue;
            if (Leagues.FindLoaded(c.League) is not { Parent: { Length: > 0 } parentName } source) continue;
            if (string.Equals(parentName, HardcoreDeathRules.VoidLeague, StringComparison.OrdinalIgnoreCase)) continue;
            if (Leagues.FindLoaded(parentName) is not { } parent) continue;
            // A league turned off is not offered, nor a way into or out of one.
            if (source.Disabled || parent.Disabled) continue;
            if (!SupportsManualProgressMigration(source, parent)) continue;
            if (!seen.Add(source.Name)) continue;
            pairs.Add((source, parent));
        }
        if (pairs.Count == 0) return [];
        pairs.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Source.Name, b.Source.Name));
        var entries = new LeagueEntry[pairs.Count * 2];
        for (int i = 0; i < pairs.Count; i++)
        {
            entries[i * 2] = pairs[i].Source.Entry();
            entries[i * 2 + 1] = pairs[i].Parent.Entry();
        }
        return entries;
    }

    static bool SupportsManualProgressMigration(League source, League parent)
    {
        if (source.Ended) return true;
        // Plain Hardcore -> Softcore moves characters on death, never via manual "Migrate All".
        if (source.Hardcore && !parent.Hardcore && !source.Ssf) return false;
        return source.Ssf
            || !string.IsNullOrEmpty(source.Form)
            || string.Equals(source.DataSet, "HardMode", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The account's characters as 0x15 entries. Mapped live (2026-10-16) with one probe character per field set to 3:
    /// +0x48 is the level ("Level 3"), +0x4a the class (3 showed "Witch"; our enum has the same order with Scion = 0),
    /// +0x44 is the portrait frame, +0x46 the portrait, +0x49 adds a red marker. The others showed no visible change.
    /// </summary>
    private ListEntry15[] CharacterEntries() =>
        Session is null ? [] :
        [.. accounts.Characters(Session.AccountId).Select(c =>
            // The character screen draws U46 (+0x46), the portrait variation, in U44 (+0x44), the frame (0x140841260 →
            // 0x14242d610, 0x1408406b0).
            new ListEntry15(c.Name, c.League, (byte)(c.HardcoreDeath?.PermanentlyDead == true || !HardcoreDeathRules.CanEnter(c) || !Leagues.CanEnter(c.League) ? 1 : 0), 0,
                (byte)Math.Clamp(c.Level, 0, 255), 0, CharacterListClass(c), c.PortraitFrame, c.Portrait, 0, 0))];
}
