using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

public static partial class Game
{
    // Account-wide module data lives under the account's unqualified stash key, independently of league stash contents.
    const string AccountHideoutKey = "game.account-hideout.v1";
    // Display-case items are strictly league-scoped in PersonalStashOf(player) so characters in different leagues
    // (Standard / Hardcore / SSF / Ruthless / Challenge) can never transfer items through a shared hideout.
    const string LeagueDisplayCasesKey = "game.hideout-display-cases.v1";
    // Guild hideout display-case items are stored per league inside the guild hideout container so guild editing checks
    // guild storage (never the officer's personal hideout) while preserving strict league isolation.
    const string GuildDisplayCasesKey = "game.guild-hideout-display-cases.v1";
    public const int MaxHideoutDecorations = 750;
    public sealed record SavedHideoutDecoration(string Key, uint Hash, int X, int Y, float Rotation,
        byte Variation = 0, bool Mirrored = false);
    public sealed record SavedHideoutAppearance(byte Variation = 0, bool Mirrored = false);
    public sealed record AccountHideoutProfile(string Area, string Founder,
        Dictionary<string, Dictionary<string, HideoutPlacement>> Placements,
        Dictionary<string, List<CharacterSaves.SavedMonsterStatue>> Statues,
        Dictionary<string, List<SavedHideoutDecoration>>? Decorations = null,
        Dictionary<string, ushort>? Music = null,
        Dictionary<string, SavedHideoutDecoration>? MapDevices = null,
        List<string>? UnlockedAreas = null)
    {
        public Dictionary<string, Dictionary<string, SavedHideoutAppearance>>? StationAppearances { get; init; }
    }
    public sealed class HideoutMigrationSettings
    {
        public string? LegacySourceCharacter { get; set; }
    }

    // Auth assigns the login destination before the first Gateway connection. Migrate existing homes when
    // the Game module loads, so that first login also reads the shared selection through its existing fields.
    public static void InitializeAccountHideouts(string? preferredSource = null)
    {
        if (!Saves.IsOpen) return;
        if (!string.IsNullOrWhiteSpace(preferredSource)) InitializeAccountHideout(preferredSource);
        var store = new SqliteAccountStore(Saves.Db);
        foreach (var account in store.Accounts())
            Saves.Atomically(() =>
            {
                if (Saves.LoadStash(account.Name)?.ModuleData?.ContainsKey(AccountHideoutKey) == true) return;
                var source = store.CharactersOf(account.Id)
                    .FirstOrDefault(c => CharacterHome.SelectedHideout(Saves.Db, c.Name) is not null);
                if (source is not null) InitializeAccountHideout(source.Name);
            });
    }

    // The shared profile and Auth compatibility fields must commit or roll back together.
    public static void InitializeAccountHideout(string character) => Saves.Atomically(() =>
    {
        var store = new SqliteAccountStore(Saves.Db);
        if (store.FindCharacter(character) is not { } owner || store.GetAccount(owner.AccountId) is not { } account
            || CharacterSaves.Load(owner.Name) is not { SelectedHideout: not null } save) return;
        var stash = AccountStash.For(account.Name, Items);
        if (stash.ModuleData(AccountHideoutKey) is not null) return;
        stash.ChangeModuleData(AccountHideoutKey, prior => prior ?? JsonSerializer.Serialize(FromLegacyHideout(owner.Name, save)));
        SynchronizeHomeSelection(account.Name, save.SelectedHideout);
        Console.WriteLine($"[hideout] initialized shared account home from {owner.Name}: {save.SelectedHideout}");
    });

    /// <summary>Whether <paramref name="player"/> is currently inside a shared guild hideout instance.</summary>
    public static bool IsGuildHideoutInstance(Player player) =>
        !player.Character.Ssf
        && HideoutCatalog.ByArea(player.Layout.Hash) is not null
        && player.InstanceOwner is { Length: > 0 } owner
        && owner.StartsWith("guild:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="player"/> belongs to the guild that owns the guild hideout they are in.</summary>
    public static bool SameGuildHideoutOwner(Player player) =>
        IsGuildHideoutInstance(player)
        && GameEvents.ResolveGuildStorageKey(player) is { Length: > 2 } key
        && key.StartsWith("g:", StringComparison.OrdinalIgnoreCase)
        && string.Equals(player.InstanceOwner, "guild:" + key[2..], StringComparison.OrdinalIgnoreCase);

    static string? HideoutAccount(Player player, bool instanceOwner)
    {
        if (instanceOwner && IsGuildHideoutInstance(player)) return null;
        string character = instanceOwner ? player.InstanceOwner ?? CharacterName(player) : CharacterName(player);
        if (string.Equals(character, CharacterName(player), StringComparison.OrdinalIgnoreCase)) return player.Character.Account;
        var store = new SqliteAccountStore(Saves.Db);
        return store.FindCharacter(character) is { } owner ? store.GetAccount(owner.AccountId)?.Name : null;
    }

    /// <summary>Resolves the personal hideout owner's account, league, and character name for the current instance.
    /// Returns null for guild hideouts or when saves are closed. Always resolves <see cref="Player.InstanceOwner"/>'s
    /// own league when visiting another character's hideout, even on the same account.</summary>
    public static (string Account, string League, string CharacterName)? HideoutOwnerIdentity(Player player)
    {
        if (IsGuildHideoutInstance(player) || !Saves.IsOpen) return null;
        string self = CharacterName(player);
        if (player.InstanceOwner is not { Length: > 0 } ownerChar
            || string.Equals(ownerChar, self, StringComparison.OrdinalIgnoreCase))
            return player.Character.Account is { Length: > 0 } ownAcc
                ? (ownAcc, player.Character.League ?? "", self)
                : null;
        var summary = CharacterSaves.LookupCharacter(ownerChar);
        var store = new SqliteAccountStore(Saves.Db);
        if (store.FindCharacter(ownerChar) is not { } owner || store.GetAccount(owner.AccountId) is not { } acc)
            return null;
        string league = summary?.League is { Length: > 0 } l ? l : "";
        return (acc.Name, league, ownerChar);
    }

    /// <summary>Lists all character names belonging to the same account and league as <paramref name="characterName"/>
    /// (empty when saves are closed or the account/league cannot be resolved).</summary>
    public static IReadOnlyList<string> SameLeagueAccountCharacters(string characterName, string? fallbackLeague = null)
    {
        if (!Saves.IsOpen || CharacterSaves.AccountOf(characterName) is not { Length: > 0 } account)
            return [];
        string targetLeague = CharacterSaves.LookupCharacter(characterName)?.League is { Length: > 0 } ol
            ? ol
            : fallbackLeague ?? "";
        if (targetLeague.Length == 0) return [];
        var store = new SqliteAccountStore(Saves.Db);
        if (store.FindAccount(account) is not { } acc) return [];
        var result = new List<string>();
        foreach (var ch in store.CharactersOf(acc.Id))
            if (string.Equals(ch.League, targetLeague, StringComparison.OrdinalIgnoreCase))
                result.Add(ch.Name);
        return result;
    }

    internal sealed record AreaHideoutProjections(
        GameArea? Area,
        ulong Instance,
        bool InOwnHideout,
        bool SameOwnerLeague,
        bool OwnerHasFaustus,
        bool HasClaimableHideout);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, AreaHideoutProjections> HideoutProjectionCache = new();

    /// <summary>Returns the item catalog matching <paramref name="league"/>'s dataset (HardMode vs default) so
    /// cross-league <see cref="AccountStash.For"/> reads never bind the wrong catalog to a cached stash.</summary>
    public static ItemCatalog ItemsForLeague(string? league)
    {
        if (league is { Length: > 0 } && GameServer.Core.Accounts.LeagueCatalog.Startup.ResolveSavedLeague(league)?.DataSet == "HardMode")
        {
            LoadHardModeData();
            return HardModeItems;
        }
        return Items;
    }

    /// <summary>Refreshes the immutable cached per-instance hideout projection flags read by <see cref="PlayerQuestFlags"/>
    /// so the pure projection never performs SQLite or JSON I/O inside the cipher gate or combat lock.</summary>
    public static void RefreshAreaHideoutProjections(Player player)
    {
        var area = player.Area;
        var layout = player.Layout;
        ulong instance = player.InstanceNumber;
        bool inHideout = HideoutCatalog.ByArea(layout.Hash) is not null;
        bool isGuildHideout = inHideout && IsGuildHideoutInstance(player);
        bool inOwnHideout = inHideout && !isGuildHideout && OwnHideout(player);
        bool sameOwnerLeague = inOwnHideout;
        bool ownerHasFaustus = false;
        if (inHideout && !isGuildHideout)
        {
            var owner = HideoutOwnerIdentity(player);
            if (owner is { Account: var ownerAcc, League: { Length: > 0 } ownerLeague })
            {
                sameOwnerLeague = string.Equals(ownerAcc, player.Character.Account, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ownerLeague, player.Character.League, StringComparison.OrdinalIgnoreCase);
                if (!sameOwnerLeague)
                    ownerHasFaustus = AccountStash.For(AccountStash.Key(ownerAcc, ownerLeague),
                        ItemsForLeague(ownerLeague))
                        .LeagueQuestFlags.Contains(Quests.League.VillageFaustusMet);
            }
            else if (owner is null && string.IsNullOrEmpty(player.InstanceOwner))
            {
                // Virtual/local non-guild hideout with no owning character: project Faustus from the
                // visitor's league without granting ownership flags, while failing closed for unresolved
                // non-empty foreign owners (deleted/renamed/missing saves).
                lock (player.Character.LeagueQuestFlags)
                    ownerHasFaustus = player.Character.LeagueQuestFlags.Contains(
                        Quests.League.VillageFaustusMet);
            }
        }
        bool hasClaimable = HideoutCatalog.ClaimForSpawnArea(layout.Id) is { } claimable
            && Saves.IsOpen
            && AccountUnlockedHideouts(player).Contains(claimable.AreaId);
        HideoutProjectionCache.AddOrUpdate(player,
            new AreaHideoutProjections(area, instance, inOwnHideout, sameOwnerLeague, ownerHasFaustus, hasClaimable));
    }

    static AreaHideoutProjections? CachedHideoutProjection(Player player) =>
        HideoutProjectionCache.TryGetValue(player, out var state)
        && ReferenceEquals(state.Area, player.Area)
        && state.Instance == player.InstanceNumber
            ? state
            : null;

    static AccountHideoutProfile FromLegacyHideout(string character, CharacterSaves.Save save, string? area = null)
    {
        string chosen = area ?? save.SelectedHideout ?? "";
        List<string> unlocked = !string.IsNullOrWhiteSpace(chosen) && HideoutCatalog.ByAreaId(chosen) is { } h && !HideoutCatalog.IsMtx(h.Row)
            ? [chosen]
            : !string.IsNullOrWhiteSpace(chosen) ? [HideoutCatalog.DefaultArea] : [];
        return new(chosen, character,
            save.HideoutPlacements is null ? [] : new(save.HideoutPlacements),
            save.MonsterStatues is null ? [] : new(save.MonsterStatues),
            UnlockedAreas: unlocked);
    }

    static AccountHideoutProfile? SharedHideout(Player player, bool instanceOwner = false, bool create = false) => Saves.Atomically<AccountHideoutProfile?>(() =>
    {
        if (instanceOwner && IsGuildHideoutInstance(player))
        {
            string guildOwner = player.InstanceOwner!;
            var guildStore = AccountStash.ForGuildData(guildOwner, ItemsFor(player));
            string? guildText = guildStore.ModuleData(AccountHideoutKey);
            if (guildText is null)
            {
                var initial = new AccountHideoutProfile(player.Layout.Id, guildOwner, [], [], UnlockedAreas: []);
                guildStore.ChangeModuleData(AccountHideoutKey, prior => prior ?? JsonSerializer.Serialize(initial));
                guildText = guildStore.ModuleData(AccountHideoutKey);
            }
            return JsonSerializer.Deserialize<AccountHideoutProfile>(guildText!)
                ?? throw new InvalidDataException("The guild hideout profile is empty.");
        }
        if (HideoutAccount(player, instanceOwner) is not { } account) return null;
        var stash = AccountStash.For(account, Items ?? ItemsFor(player));
        string? text = stash.ModuleData(AccountHideoutKey);
        if (text is null)
        {
            var store = new SqliteAccountStore(Saves.Db);
            var identity = store.FindAccount(account);
            (string Name, CharacterSaves.Save? Save)? first = identity is null ? null : store.CharactersOf(identity.Id)
                .Select(c => (c.Name, Save: CharacterSaves.Load(c.Name)))
                .FirstOrDefault(c => c.Save?.SelectedHideout is not null);
            AccountHideoutProfile? initial = first is { Save: { } legacy }
                ? FromLegacyHideout(first.Value.Name, legacy)
                : create ? new("", CharacterName(player), [], [], UnlockedAreas: []) : null;
            if (initial is null) return null;
            stash.ChangeModuleData(AccountHideoutKey, prior => prior ?? JsonSerializer.Serialize(initial));
            text = stash.ModuleData(AccountHideoutKey);
            if (!string.IsNullOrWhiteSpace(initial.Area))
                SynchronizeHomeSelection(account, initial.Area);
        }
        var profile = JsonSerializer.Deserialize<AccountHideoutProfile>(text!)
            ?? throw new InvalidDataException("The account hideout profile is empty.");
        // Only a character that has entered the world is given the account's home (see EnteredWorld): writing it for one
        // that has not would create its save before the start kit.
        if (!instanceOwner && !string.IsNullOrWhiteSpace(profile.Area)
            && CharacterSaves.Load(CharacterName(player)) is { } own && EnteredWorld(own) && own.SelectedHideout != profile.Area)
            CharacterSaves.SetSelectedHideout(CharacterName(player), profile.Area);
        return profile;
    });

    /// <summary>Account-wide unlocked non-MTX hideout area IDs (shared across all leagues, matching retail PoE).</summary>
    public static HashSet<string> AccountUnlockedHideouts(Player player)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (SharedHideout(player) is { } profile)
        {
            if (profile.UnlockedAreas is not null)
                foreach (string a in profile.UnlockedAreas)
                    if (!string.IsNullOrWhiteSpace(a)) result.Add(a);
            // Legacy profiles saved before UnlockedAreas existed always have their selected area (and Lush if MTX) unlocked.
            if (profile.UnlockedAreas is null && !string.IsNullOrWhiteSpace(profile.Area))
            {
                if (HideoutCatalog.ByAreaId(profile.Area) is { } h && !HideoutCatalog.IsMtx(h.Row))
                    result.Add(profile.Area);
                else
                    result.Add(HideoutCatalog.DefaultArea);
            }
        }
        else if (CharacterSaves.Load(CharacterName(player))?.SelectedHideout is { Length: > 0 } legacyArea)
        {
            if (HideoutCatalog.ByAreaId(legacyArea) is { } h && !HideoutCatalog.IsMtx(h.Row))
                result.Add(legacyArea);
            else
                result.Add(HideoutCatalog.DefaultArea);
        }
        return result;
    }

    /// <summary>True when the account has unlocked at least one gameplay hideout template (e.g. via Act 2 "Safe and Sound").</summary>
    public static bool HasUnlockedAnyHideout(Player player)
    {
        if (AccountUnlockedHideouts(player).Count > 0) return true;
        lock (player.Character.LeagueQuestFlags)
            return player.Character.LeagueQuestFlags.Contains(Quests.League.UnlockedHideouts)
                || player.Character.LeagueQuestFlags.Contains(Quests.League.HaveHideout);
    }

    /// <summary>True when the player has a personal hideout available to visit.</summary>
    public static bool HasPersonalHideout(Player player)
    {
        if (HomeHideout(player) is null) return false;
        lock (player.Character.LeagueQuestFlags)
            return player.Character.LeagueQuestFlags.Contains(Quests.League.HaveHideout);
    }

    /// <summary>Rows (&lt; 128) for S→C 0x01f6 campaign hideout unlock bitmask.</summary>
    public static int[] AccountCampaignHideoutRows(Player player)
    {
        var unlocked = AccountUnlockedHideouts(player);
        if (unlocked.Count == 0) return [];
        return [.. HideoutCatalog.Hideouts
            .Where(h => h.Row is >= 0 and < 128 && unlocked.Contains(h.AreaId))
            .Select(h => h.Row).Distinct().Order()];
    }

    /// <summary>Rows for S→C 0x01f5 personal owned hideouts: empty before Act 2 unlock; unlocked gameplay + MTX rows once unlocked.</summary>
    public static byte[] AccountSelectableHideoutRows(Player player)
    {
        if (!HasUnlockedAnyHideout(player)) return [];
        var unlocked = AccountUnlockedHideouts(player);
        return HideoutCatalog.SelectableRows(HideoutCatalog.Hideouts.Where(h =>
            unlocked.Contains(h.AreaId) || HideoutCatalog.IsMtx(h.Row)));
    }

    /// <summary>Whether <paramref name="player"/> is allowed to select <paramref name="hideout"/> via Helena (C→S 0x0254).</summary>
    public static bool AccountCanSelectHideout(Player player, HideoutCatalog.Hideout hideout) =>
        HasUnlockedAnyHideout(player) && (AccountUnlockedHideouts(player).Contains(hideout.AreaId) || HideoutCatalog.IsMtx(hideout.Row));

    /// <summary>Unlocks a discoverable hideout area account-wide (persisted in <see cref="AccountHideoutProfile.UnlockedAreas"/>).
    /// Returns true if newly added.</summary>
    public static bool UnlockAccountHideout(Player player, string areaId)
    {
        if (string.IsNullOrWhiteSpace(areaId)) return false;
        if (player.Character.Account is null) return true;
        bool added = false;
        ChangeSharedHideout(player, p =>
        {
            var list = p.UnlockedAreas is null ? new List<string>() : new List<string>(p.UnlockedAreas);
            if (!string.IsNullOrWhiteSpace(p.Area) && p.UnlockedAreas is null
                && HideoutCatalog.ByAreaId(p.Area) is { } cur && !HideoutCatalog.IsMtx(cur.Row))
                list.Add(p.Area);
            if (list.Any(a => string.Equals(a, areaId, StringComparison.OrdinalIgnoreCase))) return p;
            list.Add(areaId);
            added = true;
            return p with { UnlockedAreas = list };
        });
        if (added)
        {
            string account = player.Character.Account;
            foreach (var peer in InGame.Keys)
                if (!peer.Closed && !peer.LeavingArea
                    && string.Equals(peer.Character.Account, account, StringComparison.OrdinalIgnoreCase)
                    && HideoutCatalog.ClaimForSpawnArea(peer.Layout.Id) is { } claimable
                    && string.Equals(claimable.AreaId, areaId, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        RefreshAreaHideoutProjections(peer);
                        if (peer.Connection.PlayerSent)
                            _ = SendPlayerQuestFlags(peer, "0x02bc HaveThisHideout refresh").ContinueWith(t =>
                            {
                                if (t.Exception is not null)
                                    foreach (var ex in t.Exception.Flatten().InnerExceptions)
                                        if (ex is not (System.IO.IOException or ObjectDisposedException or System.Net.Sockets.SocketException))
                                            Console.WriteLine($"[gateway] {peer.Connection.Remote} HaveThisHideout refresh failed: {ex.Message}");
                            }, TaskContinuationOptions.OnlyOnFaulted);
                    }
                    catch (Exception ex) when (ex is System.IO.IOException or ObjectDisposedException or System.Net.Sockets.SocketException) { }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Console.WriteLine($"[gateway] {peer.Connection.Remote} HaveThisHideout refresh failed: {ex.Message}");
                    }
                }
        }
        return added;
    }

    /// <summary>Creates/activates the account's personal hideout from its unlocked templates, returning the chosen area ID or null.</summary>
    public static string? CreateAccountHideout(Player player, string? preferredArea = null)
    {
        var unlocked = AccountUnlockedHideouts(player);
        string? area = !string.IsNullOrWhiteSpace(preferredArea) && HideoutCatalog.ByAreaId(preferredArea) is not null
            ? preferredArea
            : unlocked.Contains(HideoutCatalog.DefaultArea) ? HideoutCatalog.DefaultArea
            : unlocked.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(area)) return null;
        if (player.Character.Account is not null) UnlockAccountHideout(player, area);
        SelectAccountHideout(player, area);
        return area;
    }

    /// <summary>Backfills a legacy character's default hideout when <c>SelectedHideout</c> was never saved, migrating
    /// any character-scoped <c>HideoutPlacements</c> and <c>MonsterStatues</c> into the shared account profile so
    /// existing furniture and statue layouts are preserved.</summary>
    static string? BackfillLegacyAccountHideout(Player player, CharacterSaves.Save save, string defaultArea) => Saves.Atomically(() =>
    {
        if (HideoutCatalog.ByAreaId(defaultArea) is null) return null;
        if (player.Character.Account is not null && (save.HideoutPlacements is { Count: > 0 } || save.MonsterStatues is { Count: > 0 }))
        {
            ChangeSharedHideout(player, p =>
            {
                var placements = p.Placements.Count == 0 && save.HideoutPlacements is { Count: > 0 }
                    ? new Dictionary<string, Dictionary<string, HideoutPlacement>>(save.HideoutPlacements)
                    : p.Placements;
                var statues = p.Statues.Count == 0 && save.MonsterStatues is { Count: > 0 }
                    ? new Dictionary<string, List<CharacterSaves.SavedMonsterStatue>>(save.MonsterStatues)
                    : p.Statues;
                return ReferenceEquals(placements, p.Placements) && ReferenceEquals(statues, p.Statues)
                    ? p
                    : p with { Placements = placements, Statues = statues };
            });
        }
        return CreateAccountHideout(player, defaultArea);
    });

    // Whether a character has reached a town and activated at least one waypoint, so it can leave a hideout again.
    // Auth starts a character in the hideout its own save names (InstanceDirectory.AssignStart), so neither a
    // never-logged-in alt nor a Twilight Strand alt with only its start kit / Strand visit may be given SelectedHideout.
    static bool EnteredWorld(CharacterSaves.Save save) =>
        save.Waypoints is { Count: > 0 };

    static void SynchronizeHomeSelection(string account, string area)
    {
        var store = new SqliteAccountStore(Saves.Db);
        if (store.FindAccount(account) is not { } identity) return;
        // Auth's existing home lookup remains compatible, including logins before a Game connection exists.
        foreach (var character in store.CharactersOf(identity.Id))
            if (CharacterSaves.Load(character.Name) is { } save && EnteredWorld(save) && save.SelectedHideout != area)
                CharacterSaves.SetSelectedHideout(character.Name, area);
        foreach (var player in InGame.Keys.Where(c => string.Equals(c.Character.Account, account, StringComparison.OrdinalIgnoreCase)))
            player.Furniture = null;
    }

    static void ChangeSharedHideout(Player player, Func<AccountHideoutProfile, AccountHideoutProfile> change, bool instanceOwner = false) => Saves.Atomically(() =>
    {
        if (instanceOwner && IsGuildHideoutInstance(player))
        {
            string guildOwner = player.InstanceOwner!;
            var guildProfile = SharedHideout(player, instanceOwner: true, create: true);
            if (guildProfile is null) return;
            AccountStash.ForGuildData(guildOwner, ItemsFor(player)).ChangeModuleData(AccountHideoutKey, text =>
                JsonSerializer.Serialize(change(text is null ? guildProfile : JsonSerializer.Deserialize<AccountHideoutProfile>(text)!)));
            foreach (var peer in InGame.Keys.Where(c => string.Equals(c.InstanceOwner, guildOwner, StringComparison.OrdinalIgnoreCase)))
                peer.Furniture = null;
            return;
        }
        var profile = SharedHideout(player, create: true);
        if (profile is null || player.Character.Account is not { } account) return;
        AccountStash.For(account, Items ?? ItemsFor(player)).ChangeModuleData(AccountHideoutKey, text =>
            JsonSerializer.Serialize(change(text is null ? profile : JsonSerializer.Deserialize<AccountHideoutProfile>(text)!)));
        foreach (var peer in InGame.Keys.Where(c => string.Equals(c.Character.Account, account, StringComparison.OrdinalIgnoreCase)))
            peer.Furniture = null;
    });

    public static void SelectAccountHideout(Player player, string area) => Saves.Atomically(() =>
    {
        if (player.Character.Account is null) { CharacterSaves.SetSelectedHideout(CharacterName(player), area); return; }
        ChangeSharedHideout(player, p =>
        {
            var unlocked = p.UnlockedAreas is null ? new List<string>() : new List<string>(p.UnlockedAreas);
            if (HideoutCatalog.ByAreaId(area) is { } h && !HideoutCatalog.IsMtx(h.Row)
                && !unlocked.Any(a => string.Equals(a, area, StringComparison.OrdinalIgnoreCase)))
                unlocked.Add(area);
            return p with { Area = area, UnlockedAreas = unlocked };
        });
        SynchronizeHomeSelection(player.Character.Account, area);
    });

    public static IReadOnlyDictionary<string, SavedHideoutAppearance>? SavedHideoutAppearances(Player player) =>
        SharedHideout(player, instanceOwner: true)?.StationAppearances?.GetValueOrDefault(player.Layout.Id);

    public static void SetAccountHideoutAppearance(Player player, string area, string key,
        SavedHideoutAppearance appearance)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return;
        ChangeSharedHideout(player, p =>
        {
            var areas = p.StationAppearances is null
                ? new Dictionary<string, Dictionary<string, SavedHideoutAppearance>>()
                : new(p.StationAppearances);
            var map = areas.TryGetValue(area, out var old)
                ? new Dictionary<string, SavedHideoutAppearance>(old)
                : [];
            map[key] = appearance;
            areas[area] = map;
            return p with { StationAppearances = areas };
        }, instanceOwner: true);
    }

    public static void SetAccountHideoutPlacement(Player player, string area, string key, HideoutPlacement position)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null)
        {
            CharacterSaves.SetHideoutPlacement(CharacterName(player), area, key, position);
            return;
        }
        ChangeSharedHideout(player, p =>
        {
            var areas = new Dictionary<string, Dictionary<string, HideoutPlacement>>(p.Placements);
            var positions = areas.TryGetValue(area, out var old) ? new Dictionary<string, HideoutPlacement>(old) : [];
            positions[key] = position; areas[area] = positions;
            return p with { Placements = areas };
        }, instanceOwner: true);
    }

    public static IReadOnlyList<CharacterSaves.SavedMonsterStatue> AccountMonsterStatues(Player player) =>
        SharedHideout(player, instanceOwner: true) is { } shared
            ? shared.Statues.GetValueOrDefault(player.Layout.Id) ?? []
            : CharacterSaves.MonsterStatues(player.InstanceOwner ?? CharacterName(player), player.Layout.Id);

    public static void AddAccountMonsterStatue(Player player, CharacterSaves.SavedMonsterStatue statue)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null)
        {
            CharacterSaves.AddMonsterStatue(CharacterName(player), player.Layout.Id, statue);
            return;
        }
        ChangeSharedHideout(player, p =>
        {
            var areas = new Dictionary<string, List<CharacterSaves.SavedMonsterStatue>>(p.Statues);
            var list = areas.TryGetValue(player.Layout.Id, out var old) ? new List<CharacterSaves.SavedMonsterStatue>(old) : [];
            list.Add(statue); areas[player.Layout.Id] = list;
            return p with { Statues = areas };
        }, instanceOwner: true);
    }

    public static IReadOnlyList<SavedHideoutDecoration> AccountHideoutDecorations(Player player) =>
        SharedHideout(player, instanceOwner: true)?.Decorations?.GetValueOrDefault(player.Layout.Id) ?? [];

    public static bool AddAccountHideoutDecoration(Player player, string area, SavedHideoutDecoration decoration)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return false;
        bool added = false;
        ChangeSharedHideout(player, p =>
        {
            var areas = p.Decorations is null ? new Dictionary<string, List<SavedHideoutDecoration>>() : new(p.Decorations);
            var list = areas.TryGetValue(area, out var old) ? new List<SavedHideoutDecoration>(old) : [];
            if (list.Count >= MaxHideoutDecorations) return p;
            list.Add(decoration);
            areas[area] = list;
            added = true;
            return p with { Decorations = areas };
        }, instanceOwner: true);
        return added;
    }

    /// <summary>Atomically removes <paramref name="replacedKeys"/> and adds <paramref name="decoration"/> while
    /// enforcing <see cref="MaxHideoutDecorations"/> against the net count.</summary>
    public static bool ReplaceAccountHideoutDecorations(Player player, string area,
        IReadOnlyCollection<string> replacedKeys, SavedHideoutDecoration decoration)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return false;
        bool replaced = false;
        ChangeSharedHideout(player, p =>
        {
            var areas = p.Decorations is null
                ? new Dictionary<string, List<SavedHideoutDecoration>>()
                : new(p.Decorations);
            var old = areas.TryGetValue(area, out var existing) ? existing : [];
            var list = replacedKeys.Count == 0
                ? new List<SavedHideoutDecoration>(old)
                : old.Where(d => !replacedKeys.Contains(d.Key)).ToList();
            if (list.Count >= MaxHideoutDecorations) return p;
            list.Add(decoration);
            areas[area] = list;
            replaced = true;
            return p with { Decorations = areas };
        }, instanceOwner: true);
        return replaced;
    }

    public static bool UpdateAccountHideoutDecoration(Player player, string area, string key, HideoutPlacement position,
        byte variation, bool mirrored)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return false;
        bool updated = false;
        ChangeSharedHideout(player, p =>
        {
            if (p.Decorations is null || !p.Decorations.TryGetValue(area, out var old)) return p;
            int idx = old.FindIndex(d => d.Key == key);
            if (idx < 0) return p;
            var areas = new Dictionary<string, List<SavedHideoutDecoration>>(p.Decorations);
            var list = new List<SavedHideoutDecoration>(old);
            list[idx] = list[idx] with { X = position.X, Y = position.Y, Rotation = position.Rotation, Variation = variation, Mirrored = mirrored };
            areas[area] = list;
            updated = true;
            return p with { Decorations = areas };
        }, instanceOwner: true);
        return updated;
    }

    public static bool RemoveAccountHideoutDecoration(Player player, string area, string key)
    {
        if ((!IsGuildHideoutInstance(player) && player.Character.Account is null) || DisplayCaseHasStoredItem(player, area, key)) return false;
        bool removed = false;
        ChangeSharedHideout(player, p =>
        {
            if (p.Decorations is null || !p.Decorations.TryGetValue(area, out var old)) return p;
            var list = old.Where(d => d.Key != key).ToList();
            if (list.Count == old.Count) return p;
            removed = true;
            var areas = new Dictionary<string, List<SavedHideoutDecoration>>(p.Decorations) { [area] = list };
            return p with { Decorations = areas };
        }, instanceOwner: true);
        return removed;
    }

    public static bool ClearAccountHideoutDecorations(Player player, string area, bool resetPlacements)
    {
        if ((!IsGuildHideoutInstance(player) && player.Character.Account is null) || HideoutHasStoredDisplayCaseItems(player, area)) return false;
        ChangeSharedHideout(player, p =>
        {
            var decorations = p.Decorations is null ? new Dictionary<string, List<SavedHideoutDecoration>>() : new(p.Decorations);
            decorations.Remove(area);
            var placements = p.Placements;
            var devices = p.MapDevices;
            var appearances = p.StationAppearances;
            if (resetPlacements)
            {
                placements = new Dictionary<string, Dictionary<string, HideoutPlacement>>(p.Placements);
                placements.Remove(area);
                devices = devices is null ? null : new(devices);
                devices?.Remove(area);
                appearances = appearances is null ? null : new(appearances);
                appearances?.Remove(area);
            }
            return p with
            {
                Placements = placements,
                Decorations = decorations,
                MapDevices = devices,
                StationAppearances = appearances,
            };
        }, instanceOwner: true);
        return true;
    }

    public const string MapDeviceKey = "map-device";

    /// <summary>The map device variant placed in this hideout instead of its template's device, or null.</summary>
    public static SavedHideoutDecoration? AccountMapDevice(Player player) =>
        SharedHideout(player, instanceOwner: true)?.MapDevices?.GetValueOrDefault(player.Layout.Id);

    /// <summary>Atomically updates the hideout map device's position and appearance (updating <c>MapDevices</c> when a
    /// variant is placed, or <c>StationAppearances</c> for the template device).</summary>
    public static void UpdateAccountMapDevice(Player player, HideoutPlacement position, byte variation, bool mirrored)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return;
        ChangeSharedHideout(player, p =>
        {
            string area = player.Layout.Id;
            var placements = new Dictionary<string, Dictionary<string, HideoutPlacement>>(p.Placements);
            placements[area] = new(placements.GetValueOrDefault(area) ?? []) { [MapDeviceKey] = position };
            if (p.MapDevices is not null && p.MapDevices.TryGetValue(area, out var existing))
            {
                var devices = new Dictionary<string, SavedHideoutDecoration>(p.MapDevices)
                {
                    [area] = existing with
                    {
                        X = position.X, Y = position.Y, Rotation = position.Rotation,
                        Variation = variation, Mirrored = mirrored,
                    }
                };
                return p with { Placements = placements, MapDevices = devices };
            }
            var appearances = p.StationAppearances is null
                ? new Dictionary<string, Dictionary<string, SavedHideoutAppearance>>()
                : new(p.StationAppearances);
            var areaApps = appearances.TryGetValue(area, out var oldApps)
                ? new Dictionary<string, SavedHideoutAppearance>(oldApps)
                : [];
            areaApps[MapDeviceKey] = new(variation, mirrored);
            appearances[area] = areaApps;
            return p with { Placements = placements, StationAppearances = appearances };
        }, instanceOwner: true);
    }

    /// <summary>Saves the hideout's map device variant (null: back to the template's) and where the device stands.</summary>
    public static void SetAccountMapDevice(Player player, SavedHideoutDecoration? device, HideoutPlacement? at)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return;
        ChangeSharedHideout(player, p =>
        {
            var devices = p.MapDevices is null ? new Dictionary<string, SavedHideoutDecoration>() : new(p.MapDevices);
            if (device is null) devices.Remove(player.Layout.Id); else devices[player.Layout.Id] = device;
            var placements = new Dictionary<string, Dictionary<string, HideoutPlacement>>(p.Placements);
            if (at is not null)
                placements[player.Layout.Id] = new(placements.GetValueOrDefault(player.Layout.Id) ?? []) { [MapDeviceKey] = at };
            return p with { MapDevices = devices, Placements = placements };
        }, instanceOwner: true);
    }

    public static ushort? AccountHideoutMusic(Player player, string? area = null)
    {
        string key = area ?? player.Layout.Id;
        var map = SharedHideout(player, instanceOwner: true)?.Music;
        return map is not null && map.TryGetValue(key, out ushort row) ? row : null;
    }

    public static void SetAccountHideoutMusic(Player player, string area, ushort musicRow)
    {
        if (!IsGuildHideoutInstance(player) && player.Character.Account is null) return;
        ChangeSharedHideout(player, p =>
        {
            var music = p.Music is null ? new Dictionary<string, ushort>() : new(p.Music);
            if (musicRow == InstanceHideoutEditing.DefaultMusicRow) music.Remove(area);
            else music[area] = musicRow;
            return p with { Music = music };
        }, instanceOwner: true);
    }

    /// <summary>Atomically replaces an area's saved custom decorations, functional placements and optional music row
    /// for C→S 0x0213 template import. Refuses if any Item Display Case in this area holds a stored item.</summary>
    public static bool ReplaceAccountHideoutLayout(Player player, string area,
        IReadOnlyDictionary<string, HideoutPlacement> placements,
        IReadOnlyList<SavedHideoutDecoration> decorations, ushort? musicRow) =>
        ReplaceAccountHideoutLayout(player, area, placements, decorations, musicRow, null, null);

    public static bool ReplaceAccountHideoutLayout(Player player, string area,
        IReadOnlyDictionary<string, HideoutPlacement> placements,
        IReadOnlyList<SavedHideoutDecoration> decorations, ushort? musicRow, SavedHideoutDecoration? device) =>
        ReplaceAccountHideoutLayout(player, area, placements, decorations, musicRow, device, null);

    public static bool ReplaceAccountHideoutLayout(Player player, string area,
        IReadOnlyDictionary<string, HideoutPlacement> placements,
        IReadOnlyList<SavedHideoutDecoration> decorations, ushort? musicRow, SavedHideoutDecoration? device,
        IReadOnlyDictionary<string, SavedHideoutAppearance>? appearances) => Saves.Atomically(() =>
    {
        if ((!IsGuildHideoutInstance(player) && player.Character.Account is null) || HideoutHasStoredDisplayCaseItems(player, area)) return false;
        if (decorations.Count > MaxHideoutDecorations) return false;
        ChangeSharedHideout(player, p =>
        {
            var nextPlacements = new Dictionary<string, Dictionary<string, HideoutPlacement>>(p.Placements);
            if (placements.Count > 0)
            {
                var merged = nextPlacements.TryGetValue(area, out var old)
                    ? new Dictionary<string, HideoutPlacement>(old) : [];
                foreach (var (k, v) in placements) merged[k] = v;
                nextPlacements[area] = merged;
            }
            var nextDecorations = p.Decorations is null
                ? new Dictionary<string, List<SavedHideoutDecoration>>() : new(p.Decorations);
            if (decorations.Count > 0) nextDecorations[area] = [.. decorations];
            else nextDecorations.Remove(area);
            var nextMusic = p.Music is null ? new Dictionary<string, ushort>() : new(p.Music);
            if (musicRow is ushort row)
            {
                if (row == InstanceHideoutEditing.DefaultMusicRow) nextMusic.Remove(area);
                else nextMusic[area] = row;
            }
            var devices = p.MapDevices;
            if (device is not null)
                devices = new Dictionary<string, SavedHideoutDecoration>(devices ?? []) { [area] = device };
            else if (devices is not null && devices.ContainsKey(area))
            {
                devices = new Dictionary<string, SavedHideoutDecoration>(devices);
                devices.Remove(area);
            }
            var nextAppearances = p.StationAppearances;
            if (appearances is { Count: > 0 })
            {
                nextAppearances = nextAppearances is null
                    ? new Dictionary<string, Dictionary<string, SavedHideoutAppearance>>()
                    : new(nextAppearances);
                nextAppearances[area] = new Dictionary<string, SavedHideoutAppearance>(appearances);
            }
            else if (nextAppearances is not null && nextAppearances.ContainsKey(area))
            {
                nextAppearances = new Dictionary<string, Dictionary<string, SavedHideoutAppearance>>(nextAppearances);
                nextAppearances.Remove(area);
            }
            return p with
            {
                Placements = nextPlacements,
                Decorations = nextDecorations,
                Music = nextMusic,
                MapDevices = devices,
                StationAppearances = nextAppearances,
            };
        }, instanceOwner: true);
        return true;
    });

    static Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>? ReadDisplayCaseMap(AccountStash stash) =>
        stash.ModuleData(LeagueDisplayCasesKey) is { } text
            ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>(text)
            : null;

    static Dictionary<string, Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>? ReadGuildDisplayCaseMap(AccountStash guildStore) =>
        guildStore.ModuleData(GuildDisplayCasesKey) is { } text
            ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>>(text)
            : null;

    static string GuildDisplayCaseLeague(Player player) =>
        string.IsNullOrWhiteSpace(player.Character.League) ? "Standard" : player.Character.League.Trim();

    // The account's league stashes, the player's current league first. For the hideout owner's account (a visitor's
    // view: instanceOwner), only stashes already saved are read; none is made.
    static IEnumerable<(AccountStash Stash, bool OtherLeague)> AccountLeagueStashes(Player player, bool instanceOwner = false)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? account = instanceOwner ? HideoutAccount(player, instanceOwner: true) : player.Character.Account;
        if (string.Equals(account, player.Character.Account, StringComparison.OrdinalIgnoreCase))
        {
            seen.Add(AccountStash.Key(player.Character.Account ?? CharacterName(player), player.Character.League));
            yield return (PersonalStashOf(player), false);
        }
        else if (account is not null && Saves.IsOpen)
        {
            string key = AccountStash.Key(account, player.Character.League);
            seen.Add(key);
            if (Saves.LoadStash(key) is not null) yield return (AccountStash.For(key, ItemsFor(player)), false);
        }
        if (account is null || !Saves.IsOpen) yield break;
        var store = new SqliteAccountStore(Saves.Db);
        if (store.FindAccount(account) is not { } identity) yield break;
        foreach (var ch in store.CharactersOf(identity.Id))
        {
            string key = AccountStash.Key(account, ch.League);
            if (seen.Add(key) && Saves.LoadStash(key) is not null)
                yield return (AccountStash.For(key, ItemsForLeague(ch.League)), true);
        }
    }

    /// <summary>What an Item Display Case holds, as the game keeps it: one item per case, in the league it was placed in.
    /// The hideout owner's stashes (or the guild's cases) are read, the current league's first; <c>OtherLeague</c> marks
    /// an item placed in another league (the case shows it, and offers only to destroy it).</summary>
    public static (CharacterSaves.SavedItem Item, bool OtherLeague)? DisplayCaseContents(Player player, string area, string key)
    {
        if (IsGuildHideoutInstance(player))
        {
            var guildMap = ReadGuildDisplayCaseMap(AccountStash.ForGuildData(player.InstanceOwner!, ItemsFor(player)));
            if (guildMap is null) return null;
            string league = GuildDisplayCaseLeague(player);
            (CharacterSaves.SavedItem, bool)? other = null;
            foreach (var (savedLeague, areas) in guildMap)
                if (areas.GetValueOrDefault(area)?.GetValueOrDefault(key) is { } saved)
                {
                    if (string.Equals(savedLeague, league, StringComparison.OrdinalIgnoreCase)) return (saved, false);
                    other ??= (saved, true);
                }
            return other;
        }
        if (player.Character.Account is null) return null;
        foreach (var (stash, otherLeague) in AccountLeagueStashes(player, instanceOwner: true))
            if (ReadDisplayCaseMap(stash)?.GetValueOrDefault(area)?.GetValueOrDefault(key) is { } item)
                return (item, otherLeague);
        return null;
    }

    /// <summary>Destroys the item another league placed in a case of this hideout (the case's "Destroy Item", C→S 0x69).
    /// The current league's item is never destroyed here: it is taken back instead.</summary>
    internal static bool DestroyOtherLeagueDisplayCaseItem(Player player, string area, string key) => Saves.Atomically(() =>
    {
        // Older saves may contain the same case in multiple leagues. Never delete an item hidden behind a local one.
        if (AccountDisplayCaseItem(player, area, key) is not null) return false;
        if (IsGuildHideoutInstance(player))
        {
            string league = GuildDisplayCaseLeague(player);
            return AccountStash.ForGuildData(player.InstanceOwner!, ItemsFor(player)).ChangeModuleData(GuildDisplayCasesKey, text =>
            {
                var byLeague = text is null ? null
                    : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>>(text);
                if (byLeague is null) return null;
                foreach (var (savedLeague, areas) in byLeague)
                {
                    if (string.Equals(savedLeague, league, StringComparison.OrdinalIgnoreCase)
                        || areas.GetValueOrDefault(area) is not { } cases || !cases.Remove(key)) continue;
                    if (cases.Count == 0) areas.Remove(area);
                    if (areas.Count == 0) byLeague.Remove(savedLeague);
                    return JsonSerializer.Serialize(byLeague);
                }
                return null;
            });
        }
        if (player.Character.Account is null) return false;
        foreach (var (stash, otherLeague) in AccountLeagueStashes(player))
            if (otherLeague && ReadDisplayCaseMap(stash)?.GetValueOrDefault(area)?.ContainsKey(key) == true)
                return SetDisplayCaseItem(stash, area, key, null);
        return false;
    });

    public static bool DisplayCaseHasStoredItem(Player player, string area, string key)
    {
        if (IsGuildHideoutInstance(player))
        {
            var guildMap = ReadGuildDisplayCaseMap(AccountStash.ForGuildData(player.InstanceOwner!, ItemsFor(player)));
            return guildMap?.Values.Any(areas => areas.GetValueOrDefault(area)?.ContainsKey(key) == true) == true;
        }
        if (player.Character.Account is null) return false;
        foreach (var (stash, _) in AccountLeagueStashes(player))
            if (ReadDisplayCaseMap(stash)?.GetValueOrDefault(area)?.ContainsKey(key) == true) return true;
        return false;
    }

    public static bool HideoutHasStoredDisplayCaseItems(Player player, string area)
    {
        if (IsGuildHideoutInstance(player))
        {
            var guildMap = ReadGuildDisplayCaseMap(AccountStash.ForGuildData(player.InstanceOwner!, ItemsFor(player)));
            return guildMap?.Values.Any(areas => areas.GetValueOrDefault(area) is { Count: > 0 }) == true;
        }
        if (player.Character.Account is null) return false;
        foreach (var (stash, _) in AccountLeagueStashes(player))
            if (ReadDisplayCaseMap(stash)?.GetValueOrDefault(area) is { Count: > 0 }) return true;
        return false;
    }

    public static CharacterSaves.SavedItem? AccountDisplayCaseItem(Player player, string area, string key)
    {
        if (IsGuildHideoutInstance(player))
        {
            var guildMap = ReadGuildDisplayCaseMap(AccountStash.ForGuildData(player.InstanceOwner!, ItemsFor(player)));
            if (guildMap is null) return null;
            string league = GuildDisplayCaseLeague(player);
            foreach (var (savedLeague, areas) in guildMap)
                if (string.Equals(savedLeague, league, StringComparison.OrdinalIgnoreCase))
                    return areas.GetValueOrDefault(area)?.GetValueOrDefault(key);
            return null;
        }
        return player.Character.Account is null ? null
            : ReadDisplayCaseMap(PersonalStashOf(player))?.GetValueOrDefault(area)?.GetValueOrDefault(key);
    }

    public static bool SetAccountDisplayCaseItem(Player player, string area, string key, CharacterSaves.SavedItem? item)
    {
        if (IsGuildHideoutInstance(player))
        {
            string league = GuildDisplayCaseLeague(player);
            return AccountStash.ForGuildData(player.InstanceOwner!, ItemsFor(player)).ChangeModuleData(GuildDisplayCasesKey, text =>
            {
                var byLeague = text is null
                    ? new Dictionary<string, Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>(
                        JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>>(text) ?? [],
                        StringComparer.OrdinalIgnoreCase);
                var cases = byLeague.TryGetValue(league, out var existingLeague)
                    ? new Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>(existingLeague)
                    : [];
                var areaCases = cases.TryGetValue(area, out var old) ? new Dictionary<string, CharacterSaves.SavedItem>(old) : [];
                if (item is null) areaCases.Remove(key); else areaCases[key] = item;
                if (areaCases.Count == 0) cases.Remove(area); else cases[area] = areaCases;
                if (cases.Count == 0) byLeague.Remove(league); else byLeague[league] = cases;
                return JsonSerializer.Serialize(byLeague);
            });
        }
        return player.Character.Account is not null && SetDisplayCaseItem(PersonalStashOf(player), area, key, item);
    }

    static bool SetDisplayCaseItem(AccountStash stash, string area, string key, CharacterSaves.SavedItem? item) =>
        stash.ChangeModuleData(LeagueDisplayCasesKey, text =>
        {
            var cases = text is null
                ? new Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>()
                : JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, CharacterSaves.SavedItem>>>(text) ?? [];
            var areaCases = cases.TryGetValue(area, out var old) ? new Dictionary<string, CharacterSaves.SavedItem>(old) : [];
            if (item is null) areaCases.Remove(key); else areaCases[key] = item;
            if (areaCases.Count == 0) cases.Remove(area); else cases[area] = areaCases;
            return JsonSerializer.Serialize(cases);
        });

    public static (string AreaName, int Placements, int Decorations, int Statues, ushort? Music) HideoutLayoutSummary(Player player)
    {
        var hideout = HideoutCatalog.ByArea(player.Layout.Hash);
        string name = hideout?.Name ?? player.Layout.Id;
        var profile = SharedHideout(player, instanceOwner: true, create: OwnHideout(player));
        int placements = profile?.Placements.GetValueOrDefault(player.Layout.Id)?.Count ?? 0;
        int decorations = profile?.Decorations?.GetValueOrDefault(player.Layout.Id)?.Count ?? 0;
        int statues = profile?.Statues.GetValueOrDefault(player.Layout.Id)?.Count ?? 0;
        ushort? music = profile?.Music is { } m && m.TryGetValue(player.Layout.Id, out ushort row) ? row : null;
        return (name, placements, decorations, statues, music);
    }
}
