using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Chat;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;
using static Program;

namespace GameServer.Modules.Social;

/// <summary>Persistent guild membership, lifecycle (<c>C→S 0x0140</c>–<c>0x014f</c> / <c>S→C 0x0146</c>–<c>0x014c</c>),
/// <c>&amp;</c> guild chat, shared guild hideouts and online guild peer lookup.</summary>
public static class GuildFeature
{
    const string StoreAccountKey = "__guilds__";
    const string StoreDataKey = "social.guilds.v1";
    const int MaxNameLength = 30;
    const int MinTagLength = 3;
    const int MaxTagLength = 6;
    const int MaxStatusLength = 200;
    const int MaxMembers = 250;
    const int MaxInvitesPerTarget = 20;
    const int MaxInvitesPerGuild = 50;
    const string RecombinatorWindowPrefix = "settlers.recombinator:";

    internal static void ClearRecombinatorModuleWindow(Player player)
    {
        string? current = Volatile.Read(ref player.ModuleWindow);
        while (current is not null && current.StartsWith(RecombinatorWindowPrefix, StringComparison.Ordinal))
        {
            string? observed = Interlocked.CompareExchange(ref player.ModuleWindow, null, current);
            if (ReferenceEquals(observed, current)) return;
            current = observed;
        }
    }

    sealed record SavedMember(string Account, ulong JoinedAt, byte Rank, Guid? AccountId = null);
    sealed record SavedGuild(ulong Id, string Name, string Tag, string Status, ulong CreatedAt, string? HideoutArea, List<SavedMember> Members);
    sealed record SavedRegistry(ulong NextGuildId, List<SavedGuild> Guilds);
    sealed record PendingInvite(
        ushort Index, ulong GuildId, string TargetKey, string TargetAccount, string InviterAccount);

    sealed class GuildState
    {
        public ulong Id;
        public string Name = "";
        public string Tag = "";
        public string Status = "";
        public ulong CreatedAt;
        public string? HideoutArea;
        public Dictionary<string, SavedMember> Members { get; } = new(Saves.SaveNames);
    }

    sealed record PlayerIdentity(string Key, Guid? AccountId, string Account);

    sealed class GuildDbCache
    {
        public readonly object Gate = new();
        public volatile bool Loaded;
        public ulong NextGuildId = 1;
        public ushort NextInviteIndex = 1;
        public Dictionary<ulong, GuildState> Guilds { get; } = [];
        public Dictionary<string, ulong> AccountGuild { get; } = new(Saves.SaveNames);
        public Dictionary<ushort, PendingInvite> Invites { get; } = [];
        public ConditionalWeakTable<Player, PlayerIdentity> Identities { get; } = new();
    }

    static readonly ConditionalWeakTable<SaveDatabase, GuildDbCache> DbCaches = new();
    static readonly ConcurrentDictionary<string, Player> Online = new(StringComparer.OrdinalIgnoreCase);

    static GuildDbCache Cache => DbCaches.GetOrCreateValue(Saves.Db);
    static SqliteAccountStore Accounts => new(Saves.Db);

    static string AccountOf(Player player) => player.Character.Account ?? CharacterName(player);
    static string AccountKey(Guid id) => $"id:{id:N}";
    static string NameKey(string account) => $"name:{account}";
    static string OrphanKey(ulong guildId, ulong joinedAt, string account) => $"orphan:{guildId}:{joinedAt}:{account}";
    static bool IsOrphanKey(string key) => key.StartsWith("orphan:", StringComparison.Ordinal);

    static GameServer.Core.Accounts.Account? FindAccountByName(SqliteAccountStore accounts, string name) =>
        accounts.FindAccount(name)
        ?? accounts.Accounts().FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    static Guid? ResolveAccountId(Player player)
    {
        if (!Saves.IsOpen) return null;
        var accounts = Accounts;
        if (player.Character.Id is { } charId && accounts.GetCharacter(charId) is { } ch)
            return ch.AccountId;
        if (player.Character.Account is { Length: > 0 } name && FindAccountByName(accounts, name) is { } acc)
            return acc.Id;
        return null;
    }

    static PlayerIdentity IdentityOf(Player player)
    {
        if (Saves.IsOpen)
        {
            var identities = Cache.Identities;
            if (identities.TryGetValue(player, out var cached)) return cached;
            string acc = AccountOf(player);
            PlayerIdentity resolved = ResolveAccountId(player) is { } id
                ? new(AccountKey(id), id, Accounts.GetAccount(id)?.Name ?? acc)
                : new(NameKey(acc), null, acc);
            identities.AddOrUpdate(player, resolved);
            return resolved;
        }
        string account = AccountOf(player);
        return new(NameKey(account), null, account);
    }

    static string CachedKeyOf(GuildDbCache cache, Player player) =>
        cache.Identities.TryGetValue(player, out var id) ? id.Key : NameKey(AccountOf(player));

    static void Register(Player player)
    {
        if (!player.Closed && !player.LeavingArea && player.Listed)
            Online[IdentityOf(player).Key] = player;
    }

    static Player? FindOnlineByKey(GuildDbCache cache, string key)
    {
        if (Online.TryGetValue(key, out var p) && !p.Closed && !p.LeavingArea && p.Listed) return p;
        foreach (var c in InGame.Keys)
        {
            if (c.Listed && !c.Closed && !c.LeavingArea
                && string.Equals(CachedKeyOf(cache, c), key, StringComparison.OrdinalIgnoreCase))
                return c;
        }
        return null;
    }

    static Player? FindOnlineByNameOrAccount(string name) =>
        InGame.Keys.FirstOrDefault(c => c.Listed && !c.Closed && !c.LeavingArea
            && (string.Equals(CharacterName(c), name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(AccountOf(c), name, StringComparison.OrdinalIgnoreCase)))
        ?? (Online.TryGetValue(NameKey(name), out var p) && !p.Closed && !p.LeavingArea && p.Listed ? p : null);

    // The client sends the member's exact name. A typed one may differ in case, so that is tried last.
    static bool TryFindMemberLocked(GuildState guild, string target, out string key, out SavedMember member) =>
        TryFindMemberLocked(guild, target, Saves.SaveNames, out key, out member)
        || TryFindMemberLocked(guild, target, StringComparer.OrdinalIgnoreCase, out key, out member);

    static bool TryFindMemberLocked(GuildState guild, string target, IEqualityComparer<string> names, out string key, out SavedMember member)
    {
        if (guild.Members.TryGetValue(target, out var exact))
        {
            key = target;
            member = exact;
            return true;
        }
        string? orphanKey = null;
        SavedMember? orphanMember = null;
        foreach (var (k, m) in guild.Members)
        {
            if (!names.Equals(m.Account, target)) continue;
            if (!IsOrphanKey(k))
            {
                key = k;
                member = m;
                return true;
            }
            orphanKey ??= k;
            orphanMember ??= m;
        }
        if (orphanKey is not null)
        {
            key = orphanKey;
            member = orphanMember!;
            return true;
        }
        key = "";
        member = null!;
        return false;
    }

    static void RefreshMemberNameLocked(GuildState guild, string key, string currentAccount)
    {
        if (guild.Members.TryGetValue(key, out var m)
            && m.AccountId is not null
            && !string.Equals(m.Account, currentAccount, StringComparison.Ordinal))
            guild.Members[key] = m with { Account = currentAccount };
    }

    static bool CanAct(Player player) =>
        Saves.IsOpen && !player.Closed && !player.LeavingArea && player.Listed;

    /// <summary>Clears in-memory runtime caches on module unload/hot-reload.</summary>
    public static void ResetRuntime()
    {
        Online.Clear();
        DbCaches.Clear();
    }

    /// <summary>Warms online guild lookups and cached identities for connected players on module load.</summary>
    public static void WarmOnline()
    {
        if (!Saves.IsOpen) return;
        foreach (var player in InGame.Keys)
            Register(player);
    }

    /// <summary>Whether <paramref name="player"/> may manage shared guild stash tabs (Officer/Leader, or solo when not in a guild).</summary>
    public static bool CanManageStash(Player player)
    {
        if (player.Character.Ssf || !player.Listed) return false;
        if (!Saves.IsOpen) return true;
        var (key, _, _) = IdentityOf(player);
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return true; // Not in a guild: solo per-account guild stash fallback.
            return guild.Members.TryGetValue(key, out var member)
                && member.Rank is InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer;
        }
    }

    static void EnsureLoadedLocked(GuildDbCache cache)
    {
        if (cache.Loaded) return;
        cache.Guilds.Clear();
        cache.AccountGuild.Clear();
        cache.NextGuildId = 1;
        bool migrated = false;
        if (Saves.IsOpen && AccountStash.For(StoreAccountKey, Items).ModuleData(StoreDataKey) is { Length: > 0 } json)
        {
            var accounts = Accounts;
            try
            {
                if (JsonSerializer.Deserialize<SavedRegistry>(json) is { } saved)
                {
                    cache.NextGuildId = Math.Max(1UL, saved.NextGuildId);
                    foreach (var sg in saved.Guilds ?? [])
                    {
                        if (sg.Id == 0 || string.IsNullOrWhiteSpace(sg.Name) || sg.Members is not { Count: > 0 }) continue;
                        var g = new GuildState
                        {
                            Id = sg.Id,
                            Name = sg.Name,
                            Tag = sg.Tag ?? "",
                            Status = sg.Status ?? "",
                            CreatedAt = sg.CreatedAt,
                            HideoutArea = sg.HideoutArea,
                        };
                        foreach (var m in sg.Members)
                        {
                            if (string.IsNullOrWhiteSpace(m.Account)) continue;
                            if (m.AccountId is { } savedId)
                            {
                                string key = AccountKey(savedId);
                                var resolved = m;
                                if (accounts.GetAccount(savedId) is { } live
                                    && !string.Equals(live.Name, m.Account, StringComparison.Ordinal))
                                {
                                    resolved = m with { Account = live.Name };
                                    migrated = true;
                                }
                                g.Members[key] = resolved;
                                cache.AccountGuild[key] = g.Id;
                            }
                            else if (FindAccountByName(accounts, m.Account) is { } live)
                            {
                                // Refuse to bind a legacy login-name entry to a newer account created after JoinedAt.
                                if (m.JoinedAt > 0 && live.CreatedUtc.ToUnixTimeSeconds() > (long)m.JoinedAt)
                                {
                                    g.Members[OrphanKey(g.Id, m.JoinedAt, m.Account)] = m;
                                }
                                else
                                {
                                    string key = AccountKey(live.Id);
                                    g.Members[key] = m with { AccountId = live.Id, Account = live.Name };
                                    cache.AccountGuild[key] = g.Id;
                                    migrated = true;
                                }
                            }
                            else
                            {
                                string key = NameKey(m.Account);
                                g.Members[key] = m;
                                cache.AccountGuild[key] = g.Id;
                            }
                        }
                        if (g.Members.Count > 0)
                        {
                            cache.Guilds[g.Id] = g;
                            if (g.Id >= cache.NextGuildId) cache.NextGuildId = g.Id + 1;
                        }
                    }
                }
            }
            catch (JsonException) { }
        }
        cache.Loaded = true;
        if (migrated && Saves.IsOpen) PersistLocked(cache);
    }

    static void PersistLocked(GuildDbCache cache)
    {
        if (!Saves.IsOpen) return;
        var snapshot = new SavedRegistry(cache.NextGuildId, [.. cache.Guilds.Values.OrderBy(g => g.Id).Select(g =>
            new SavedGuild(g.Id, g.Name, g.Tag, g.Status, g.CreatedAt, g.HideoutArea,
                [.. g.Members.Values.OrderBy(m => m.JoinedAt).ThenBy(m => m.Account, StringComparer.OrdinalIgnoreCase)]))]);
        string serialized = JsonSerializer.Serialize(snapshot);
        Saves.Atomically(() =>
        {
            Saves.Db.OnRollback(() => cache.Loaded = false);
            AccountStash.For(StoreAccountKey, Items).ChangeModuleData(StoreDataKey, _ => serialized);
        });
    }

    static List<(string Key, InstanceGuilds.Member Wire)> SnapshotMembersLocked(GuildState guild, GuildDbCache cache)
    {
        var list = new List<(string Key, InstanceGuilds.Member Wire)>(guild.Members.Count);
        foreach (var (key, m) in guild.Members
            .OrderBy(kv => kv.Value.JoinedAt)
            .ThenBy(kv => kv.Value.Account, StringComparer.OrdinalIgnoreCase))
            list.Add((key, new InstanceGuilds.Member(m.Account, m.JoinedAt, m.Rank)));
        foreach (var inv in cache.Invites.Values.Where(i => i.GuildId == guild.Id))
            if (!guild.Members.ContainsKey(inv.TargetKey))
                list.Add((inv.TargetKey, new InstanceGuilds.Member(inv.TargetAccount, 0, InstanceGuilds.RankInvited)));
        return list;
    }

    static List<Player> OnlineMembersLocked(GuildDbCache cache, GuildState guild, Player? exclude = null)
    {
        var result = new List<Player>();
        foreach (string key in guild.Members.Keys)
            if (FindOnlineByKey(cache, key) is { } peer && !ReferenceEquals(peer, exclude))
                result.Add(peer);
        return result;
    }

    static byte[] MemberKnownPacket(string key, string account)
    {
        string status = FriendsFeature.StatusOf(account);
        return (Saves.IsOpen ? FindOnlineByKey(Cache, key) : null) is { } online
            ? InstanceSocial.KnownPlayer(account, CharacterName(online), online.Layout.Hash, PackedClass(online),
                online.Character.PortraitFrame, WornPortrait(online), status)
            : InstanceSocial.OfflinePlayer(account, status);
    }

    static async Task SendSafely(Player player, byte[] packet, string label)
    {
        if (player.Closed || player.LeavingArea || player.Connection.Outbox is not { } outbox) return;
        try { await outbox(packet, label); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    static async Task Reply(Player player, string message)
    {
        if (player.Commands is { } commands) await commands.Reply(message);
        else await SendSafely(player, InstanceChat.ChatLine(message), $"0x0017 guild reply: {message}");
    }

    public static IEnumerable<(string Log, byte[] Message)> BeforeEnter(Player player)
    {
        Register(player);
        if (!Saves.IsOpen || !player.Listed) yield break;
        var (key, _, account) = IdentityOf(player);
        (string Name, string Tag, string Status, ulong CreatedAt,
            List<(string Key, InstanceGuilds.Member Wire)> Members)? guildInfo = null;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (cache.AccountGuild.TryGetValue(key, out ulong gid) && cache.Guilds.TryGetValue(gid, out var guild))
            {
                RefreshMemberNameLocked(guild, key, account);
                guildInfo = (guild.Name, guild.Tag, guild.Status, guild.CreatedAt, SnapshotMembersLocked(guild, cache));
            }
        }
        if (guildInfo is { } info)
        {
            foreach (var (mKey, m) in info.Members)
                yield return ($"0x00a7 guild member {m.Account}", MemberKnownPacket(mKey, m.Account));
            yield return ($"0x0148 guild info \"{info.Name}\" ({info.Members.Count} member(s))",
                InstanceGuilds.GuildInfo(info.Name, info.Tag, info.Status, info.CreatedAt,
                    [.. info.Members.Select(x => x.Wire)]));
        }
    }

    public static IEnumerable<(string Log, byte[] Message)> Enter(Player player)
    {
        Register(player);
        if (!Saves.IsOpen || !player.Listed) yield break;
        var (key, _, _) = IdentityOf(player);
        List<(ushort Index, string Name, string Tag, string Status, ulong CreatedAt, string Inviter)> pendingInvites = [];
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            foreach (var inv in cache.Invites.Values
                .Where(i => string.Equals(i.TargetKey, key, StringComparison.OrdinalIgnoreCase)))
                if (cache.Guilds.TryGetValue(inv.GuildId, out var g))
                    pendingInvites.Add((inv.Index, g.Name, g.Tag, g.Status, g.CreatedAt, inv.InviterAccount));
        }
        foreach (var inv in pendingInvites)
            yield return ($"0x0146 pending guild invite #{inv.Index} from \"{inv.Name}\"",
                InstanceGuilds.InviteNotify(inv.Index, inv.Name, inv.Tag, inv.Status, inv.CreatedAt, inv.Inviter));
    }

    public static async Task AfterEntry(Player player)
    {
        if (!CanAct(player) || !Saves.IsOpen) return;
        Register(player);
        var (key, _, account) = IdentityOf(player);
        List<Player> peers;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return;
            RefreshMemberNameLocked(guild, key, account);
            peers = OnlineMembersLocked(cache, guild, exclude: player);
        }
        foreach (var peer in peers)
            await SendSafely(peer, MemberKnownPacket(key, account), $"0x00a7 guild member online {account}");
    }

    public static async Task Leaving(Player player)
    {
        var (key, _, account) = IdentityOf(player);
        Online.TryRemove(new KeyValuePair<string, Player>(key, player));
        if (player.LeavingArea || player.TransferAccepted || !Saves.IsOpen) return;
        List<Player> peers;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return;
            peers = OnlineMembersLocked(cache, guild, exclude: player);
        }
        string status = FriendsFeature.StatusOf(account);
        foreach (var peer in peers)
            await SendSafely(peer, InstanceSocial.OfflinePlayer(account, status), $"0x00a7 guild member offline {account}");
    }

    public static Task OnTransferFailed(Player player)
    {
        Register(player);
        return Task.CompletedTask;
    }

    public static async Task CharacterAtRest(Player player)
    {
        var (key, _, account) = IdentityOf(player);
        Online.TryRemove(new KeyValuePair<string, Player>(key, player));
        if (!player.LeavingArea || !Saves.IsOpen || FindOnlineByKey(Cache, key) is not null) return;
        List<Player> peers;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return;
            peers = OnlineMembersLocked(cache, guild, exclude: player);
        }
        string status = FriendsFeature.StatusOf(account);
        foreach (var peer in peers)
            await SendSafely(peer, InstanceSocial.OfflinePlayer(account, status), $"0x00a7 guild member offline {account}");
    }

    /// <summary>C→S 0x0140: create a new guild with the sender as Leader.</summary>
    public static async Task Create(Player player, string rawName)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (key, accountId, account) = IdentityOf(player);
        string name = ChatWire.Clean(rawName).Trim();
        if (name.Length == 0) { await Reply(player, "Guild name cannot be empty."); return; }
        if (name.Length > MaxNameLength) { await Reply(player, "The guild name is too long."); return; }

        GuildState? created = null;
        List<(string Key, InstanceGuilds.Member Wire)> members = [];
        string? error = null;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (cache.AccountGuild.ContainsKey(key))
                error = "This account is already in a guild.";
            else if (cache.Guilds.Values.Any(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)))
                error = "A guild with that name already exists.";
            else
            {
                ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                created = new GuildState
                {
                    Id = cache.NextGuildId++,
                    Name = name,
                    Tag = "",
                    Status = "",
                    CreatedAt = now,
                    HideoutArea = null,
                };
                created.Members[key] = new SavedMember(account, now, InstanceGuilds.RankLeader, accountId);
                cache.Guilds[created.Id] = created;
                cache.AccountGuild[key] = created.Id;
                PersistLocked(cache);
                members = SnapshotMembersLocked(created, cache);
            }
        }
        if (error is not null || created is null) { await Reply(player, error ?? "Failed to create guild."); return; }

        Console.WriteLine($"[gateway] <= 0x0140 guild create: {account} created \"{created.Name}\" (id {created.Id})");
        await SendSafely(player, MemberKnownPacket(key, account), $"0x00a7 guild creator {account}");
        await SendSafely(player,
            InstanceGuilds.GuildInfo(created.Name, created.Tag, created.Status, created.CreatedAt,
                [.. members.Select(x => x.Wire)]),
            $"0x0148 guild info \"{created.Name}\"");
        await PushGuildLeagueFlags(player);
    }

    /// <summary>C→S 0x0141: invite another online player to the sender's guild (Officer or Leader).</summary>
    public static async Task Invite(Player player, string rawTarget)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (inviterKey, _, inviter) = IdentityOf(player);
        string targetName = rawTarget.Trim();
        var target = FindOnlineByNameOrAccount(targetName);
        if (target is null) { await Reply(player, "Player not found."); return; }
        var (targetKey, _, targetAccount) = IdentityOf(target);
        if (string.Equals(inviterKey, targetKey, StringComparison.OrdinalIgnoreCase))
        {
            await Reply(player, "You cannot invite yourself to a guild.");
            return;
        }
        if (FriendsFeature.IsIgnoring(target.Character.Account, inviter)) return;

        ushort inviteIndex;
        string gName, gTag, gStatus;
        ulong gCreatedAt;
        List<Player> guildPeers;
        string? error = null;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(inviterKey, out ulong gid)
                || !cache.Guilds.TryGetValue(gid, out var guild)
                || !guild.Members.TryGetValue(inviterKey, out var senderMember))
                error = "Account is not a member of this guild.";
            else if (senderMember.Rank is not (InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer))
                error = "You must be a guild officer or leader to perform this action.";
            else if (cache.AccountGuild.ContainsKey(targetKey))
                error = "This account is already in a guild.";
            else if (guild.Members.Count >= MaxMembers)
                error = "The guild is full and can not have any more members added.";
            else if (cache.Invites.Values.Any(i => i.GuildId == gid
                && string.Equals(i.TargetKey, targetKey, StringComparison.OrdinalIgnoreCase)))
                error = "That player has already been invited to your guild.";
            else if (cache.Invites.Values.Count(i =>
                string.Equals(i.TargetKey, targetKey, StringComparison.OrdinalIgnoreCase)) >= MaxInvitesPerTarget)
                error = "This character is already invited to too many guilds.";
            else if (cache.Invites.Values.Count(i => i.GuildId == gid) >= MaxInvitesPerGuild)
                error = "The guild has too many pending invitations.";
            if (error is not null)
            {
                inviteIndex = 0; gName = gTag = gStatus = ""; gCreatedAt = 0; guildPeers = [];
            }
            else
            {
                var targetGuild = cache.Guilds[cache.AccountGuild[inviterKey]];
                inviteIndex = cache.NextInviteIndex++;
                if (cache.NextInviteIndex == 0) cache.NextInviteIndex = 1;
                while (cache.Invites.ContainsKey(inviteIndex))
                {
                    inviteIndex++;
                    if (inviteIndex == 0) inviteIndex = 1;
                }
                cache.Invites[inviteIndex] = new PendingInvite(inviteIndex, targetGuild.Id, targetKey, targetAccount,
                    inviter);
                gName = targetGuild.Name; gTag = targetGuild.Tag; gStatus = targetGuild.Status;
                gCreatedAt = targetGuild.CreatedAt;
                guildPeers = OnlineMembersLocked(cache, targetGuild);
            }
        }
        if (error is not null) { await Reply(player, error); return; }

        Console.WriteLine($"[gateway] <= 0x0141 guild invite #{inviteIndex}: {inviter} -> {targetAccount} (\"{gName}\")");
        await SendSafely(target, InstanceGuilds.InviteNotify(inviteIndex, gName, gTag, gStatus, gCreatedAt, inviter),
            $"0x0146 guild invite #{inviteIndex} from \"{gName}\"");
        foreach (var peer in guildPeers)
        {
            await SendSafely(peer, MemberKnownPacket(targetKey, targetAccount),
                $"0x00a7 invited guild member {targetAccount}");
            await SendSafely(peer, InstanceGuilds.MemberUpsert(targetAccount, 0, InstanceGuilds.RankInvited),
                $"0x014a guild invitee {targetAccount}");
        }
    }

    /// <summary>C→S 0x0142: accept a pending guild invite by index.</summary>
    public static async Task AcceptInvite(Player player, ushort inviteIndex)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (key, accountId, account) = IdentityOf(player);
        string gName = "", gTag = "", gStatus = "";
        ulong gCreatedAt = 0, joinedAt = 0;
        List<(string Key, InstanceGuilds.Member Wire)> members = [];
        List<Player> existingPeers = [];
        List<ushort> expiredOwnInvites = [];
        string? error = null;

        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.Invites.TryGetValue(inviteIndex, out var invite)
                || !string.Equals(invite.TargetKey, key, StringComparison.OrdinalIgnoreCase))
                error = "The guild invitation is no longer valid.";
            else if (cache.AccountGuild.ContainsKey(key))
                error = "This account is already in a guild.";
            else if (!cache.Guilds.TryGetValue(invite.GuildId, out var guild))
            {
                cache.Invites.Remove(inviteIndex);
                error = "The specified guild was not found.";
            }
            else if (guild.Members.Count >= MaxMembers)
                error = "The guild is full and can not have any more members added.";
            else
            {
                cache.Invites.Remove(inviteIndex);
                foreach (var otherInv in cache.Invites.Values
                    .Where(i => string.Equals(i.TargetKey, key, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    cache.Invites.Remove(otherInv.Index);
                    expiredOwnInvites.Add(otherInv.Index);
                }
                joinedAt = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                guild.Members[key] = new SavedMember(account, joinedAt, InstanceGuilds.RankMember, accountId);
                cache.AccountGuild[key] = guild.Id;
                PersistLocked(cache);
                gName = guild.Name; gTag = guild.Tag; gStatus = guild.Status; gCreatedAt = guild.CreatedAt;
                members = SnapshotMembersLocked(guild, cache);
                existingPeers = OnlineMembersLocked(cache, guild, exclude: player);
            }
        }
        if (error is not null) { await Reply(player, error); return; }

        Console.WriteLine($"[gateway] <= 0x0142 guild accept #{inviteIndex}: {account} joined \"{gName}\"");
        foreach (ushort expired in expiredOwnInvites)
            await SendSafely(player, InstanceGuilds.InviteExpired(expired), $"0x0147 expire guild invite #{expired}");
        foreach (var (mKey, m) in members)
            await SendSafely(player, MemberKnownPacket(mKey, m.Account), $"0x00a7 guild member {m.Account}");
        await SendSafely(player,
            InstanceGuilds.GuildInfo(gName, gTag, gStatus, gCreatedAt, [.. members.Select(x => x.Wire)]),
            $"0x0148 guild info \"{gName}\"");
        await PushGuildLeagueFlags(player);
        foreach (var peer in existingPeers)
        {
            await SendSafely(peer, MemberKnownPacket(key, account), $"0x00a7 new guild member {account}");
            await SendSafely(peer, InstanceGuilds.MemberUpsert(account, joinedAt, InstanceGuilds.RankMember),
                $"0x014a guild member joined {account}");
        }
    }

    /// <summary>C→S 0x0143: decline a pending guild invite by index.</summary>
    public static async Task DeclineInvite(Player player, ushort inviteIndex)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (key, _, account) = IdentityOf(player);
        List<Player> guildPeers = [];
        bool removed = false;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (cache.Invites.TryGetValue(inviteIndex, out var invite)
                && string.Equals(invite.TargetKey, key, StringComparison.OrdinalIgnoreCase))
            {
                cache.Invites.Remove(inviteIndex);
                removed = true;
                if (cache.Guilds.TryGetValue(invite.GuildId, out var guild))
                    guildPeers = OnlineMembersLocked(cache, guild);
            }
        }
        if (!removed) return;
        Console.WriteLine($"[gateway] <= 0x0143 guild decline #{inviteIndex}: {account}");
        await SendSafely(player, InstanceGuilds.InviteExpired(inviteIndex), $"0x0147 declined guild invite #{inviteIndex}");
        foreach (var peer in guildPeers)
            await SendSafely(peer, InstanceGuilds.MemberRemove(account), $"0x014b guild invite declined {account}");
    }

    /// <summary>C→S 0x0144: change a guild member's rank (Initiate/Member/Officer/Leader).</summary>
    public static async Task SetMemberRank(Player player, string rawTarget, byte newRank)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (actorKey, _, actor) = IdentityOf(player);
        string targetName = rawTarget.Trim();
        if (newRank is not (InstanceGuilds.RankMember or InstanceGuilds.RankOfficer or InstanceGuilds.RankLeader or InstanceGuilds.RankInitiate))
            return;

        List<(string Account, ulong JoinedAt, byte Rank)> updates = [];
        List<Player> guildPeers = [];
        ulong guildId = 0;
        string targetKey = "";
        string targetAccount = targetName;
        string? error = null;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(actorKey, out ulong gid)
                || !cache.Guilds.TryGetValue(gid, out var guild)
                || !guild.Members.TryGetValue(actorKey, out var actorMember))
                error = "Account is not a member of this guild.";
            else if (!TryFindMemberLocked(guild, targetName, out targetKey, out var targetMember))
                error = "Account is not a member of this guild.";
            else if (string.Equals(actorKey, targetKey, StringComparison.OrdinalIgnoreCase))
                error = "You cannot change your own guild rank.";
            else
            {
                guildId = gid;
                targetAccount = targetMember.Account;
                if (newRank == InstanceGuilds.RankLeader)
                {
                    if (actorMember.Rank != InstanceGuilds.RankLeader)
                        error = "You must be the guild leader to perform this action.";
                    else if (IsOrphanKey(targetKey))
                        error = "Account is not a member of this guild.";
                    else
                    {
                        var promoted = targetMember with { Rank = InstanceGuilds.RankLeader };
                        var demoted = actorMember with { Rank = InstanceGuilds.RankOfficer };
                        guild.Members[targetKey] = promoted;
                        guild.Members[actorKey] = demoted;
                        PersistLocked(cache);
                        updates.Add((promoted.Account, promoted.JoinedAt, promoted.Rank));
                        updates.Add((demoted.Account, demoted.JoinedAt, demoted.Rank));
                        guildPeers = OnlineMembersLocked(cache, guild);
                    }
                }
                else if (actorMember.Rank == InstanceGuilds.RankLeader)
                {
                    var updated = targetMember with { Rank = newRank };
                    guild.Members[targetKey] = updated;
                    PersistLocked(cache);
                    updates.Add((updated.Account, updated.JoinedAt, updated.Rank));
                    guildPeers = OnlineMembersLocked(cache, guild);
                }
                else if (actorMember.Rank == InstanceGuilds.RankOfficer)
                {
                    bool targetManageable = targetMember.Rank is InstanceGuilds.RankMember or InstanceGuilds.RankInitiate;
                    bool rankAllowed = newRank is InstanceGuilds.RankMember or InstanceGuilds.RankInitiate;
                    if (!targetManageable || !rankAllowed)
                        error = "You must be the guild leader to perform this action.";
                    else
                    {
                        var updated = targetMember with { Rank = newRank };
                        guild.Members[targetKey] = updated;
                        PersistLocked(cache);
                        updates.Add((updated.Account, updated.JoinedAt, updated.Rank));
                        guildPeers = OnlineMembersLocked(cache, guild);
                    }
                }
                else
                    error = "You must be a guild officer or leader to perform this action.";
            }
            if (error is null && guildId != 0 && newRank is not (InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer))
            {
                string owner = GuildHideoutOwner(guildId);
                Interlocked.MemoryBarrier();
                foreach (var peer in guildPeers)
                {
                    if (string.Equals(CachedKeyOf(cache, peer), targetKey, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(peer.InstanceOwner, owner, StringComparison.OrdinalIgnoreCase))
                        ClearRecombinatorModuleWindow(peer);
                }
            }
        }
        if (error is not null) { await Reply(player, error); return; }

        Console.WriteLine($"[gateway] <= 0x0144 guild rank: {actor} set {targetAccount} -> {newRank}");
        foreach (var peer in guildPeers)
        {
            foreach (var (acc, joined, rank) in updates)
                await SendSafely(peer, InstanceGuilds.MemberUpsert(acc, joined, rank),
                    $"0x014a guild rank {acc}={rank}");
            await PushGuildLeagueFlags(peer);
        }
    }

    /// <summary>C→S 0x0145: leave the guild (empty or self) or kick a member / cancel an invite.</summary>
    public static async Task LeaveOrKick(Player player, string rawTarget)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (actorKey, _, actor) = IdentityOf(player);
        string targetName = rawTarget.Trim();
        bool isSelf = targetName.Length == 0
            || Saves.SaveNames.Equals(targetName, actor)
            || Saves.SaveNames.Equals(targetName, CharacterName(player));

        Player? kickedOnline = null;
        string removedAccount = "";
        SavedMember? promotedLeader = null;
        List<Player> remainingPeers = [];
        List<(Player Target, ushort InviteIndex)> expiredInvites = [];
        bool wasMember = false;
        ulong guildId = 0;
        string? error = null;

        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(actorKey, out ulong gid)
                || !cache.Guilds.TryGetValue(gid, out var guild)
                || !guild.Members.TryGetValue(actorKey, out var actorMember))
            {
                error = "Account is not a member of this guild.";
            }
            else if (isSelf |= TryFindMemberLocked(guild, targetName, out string found, out _) && found == actorKey)
            {
                guildId = gid;
                wasMember = true;
                removedAccount = actorMember.Account;
                guild.Members.Remove(actorKey);
                cache.AccountGuild.Remove(actorKey);
                if (guild.Members.Count == 0 || guild.Members.Keys.All(IsOrphanKey))
                {
                    guild.Members.Clear();
                    cache.Guilds.Remove(gid);
                    foreach (var inv in cache.Invites.Values.Where(i => i.GuildId == gid).ToList())
                    {
                        cache.Invites.Remove(inv.Index);
                        if (FindOnlineByKey(cache, inv.TargetKey) is { } invPeer)
                            expiredInvites.Add((invPeer, inv.Index));
                    }
                }
                else
                {
                    if (actorMember.Rank == InstanceGuilds.RankLeader)
                    {
                        var successor = guild.Members
                            .Where(kv => !IsOrphanKey(kv.Key))
                            .OrderBy(kv => kv.Value.Rank == InstanceGuilds.RankOfficer ? 0
                                : kv.Value.Rank == InstanceGuilds.RankMember ? 1 : 2)
                            .ThenBy(kv => kv.Value.JoinedAt)
                            .FirstOrDefault();
                        if (successor.Value is not null)
                        {
                            promotedLeader = successor.Value with { Rank = InstanceGuilds.RankLeader };
                            guild.Members[successor.Key] = promotedLeader;
                        }
                    }
                    remainingPeers = OnlineMembersLocked(cache, guild);
                }
                PersistLocked(cache);
                kickedOnline = player;
            }
            else
            {
                if (actorMember.Rank is not (InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer))
                {
                    error = "You must be a guild officer or leader to perform this action.";
                }
                else if (TryFindMemberLocked(guild, targetName, out string targetKey, out var targetMember))
                {
                    bool officerForbidden = actorMember.Rank == InstanceGuilds.RankOfficer
                        && targetMember.Rank is InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer;
                    if (officerForbidden)
                        error = "You must be the guild leader to perform this action.";
                    else
                    {
                        guildId = gid;
                        wasMember = true;
                        removedAccount = targetMember.Account;
                        guild.Members.Remove(targetKey);
                        cache.AccountGuild.Remove(targetKey);
                        PersistLocked(cache);
                        kickedOnline = FindOnlineByKey(cache, targetKey);
                        remainingPeers = OnlineMembersLocked(cache, guild);
                    }
                }
                else if (cache.Invites.Values.FirstOrDefault(i => i.GuildId == gid
                    && (string.Equals(i.TargetKey, targetName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(i.TargetAccount, targetName,
                            StringComparison.OrdinalIgnoreCase))) is { } pending)
                {
                    cache.Invites.Remove(pending.Index);
                    removedAccount = pending.TargetAccount;
                    if (FindOnlineByKey(cache, pending.TargetKey) is { } invPeer)
                        expiredInvites.Add((invPeer, pending.Index));
                    remainingPeers = OnlineMembersLocked(cache, guild);
                }
                else
                {
                    error = "Account is not a member of this guild.";
                }
            }
            if (error is null && wasMember && kickedOnline is not null && guildId != 0
                && string.Equals(kickedOnline.InstanceOwner, GuildHideoutOwner(guildId), StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.MemoryBarrier();
                ClearRecombinatorModuleWindow(kickedOnline);
            }
        }
        if (error is not null) { await Reply(player, error); return; }

        Console.WriteLine($"[gateway] <= 0x0145 guild {(isSelf ? "leave" : "kick")}: {actor} removed {removedAccount}");
        foreach (var (invPeer, idx) in expiredInvites)
            await SendSafely(invPeer, InstanceGuilds.InviteExpired(idx), $"0x0147 guild invite #{idx} cancelled");
        if (wasMember && kickedOnline is not null)
        {
            await SendSafely(kickedOnline, InstanceGuilds.GuildLeft(), $"0x0149 guild left ({removedAccount})");
            await PushGuildLeagueFlags(kickedOnline);
        }
        foreach (var peer in remainingPeers)
        {
            await SendSafely(peer, InstanceGuilds.MemberRemove(removedAccount), $"0x014b guild member removed {removedAccount}");
            if (promotedLeader is { } next)
            {
                await SendSafely(peer, InstanceGuilds.MemberUpsert(next.Account, next.JoinedAt, next.Rank),
                    $"0x014a guild leader promoted {next.Account}");
                await PushGuildLeagueFlags(peer);
            }
        }
    }

    /// <summary>C→S 0x014d: update guild status message (Officer or Leader).</summary>
    public static Task SetStatus(Player player, string rawStatus) =>
        UpdateDetails(player, rawStatus, requireLeader: false, field: "status");

    /// <summary>C→S 0x014e: rename guild (Leader only).</summary>
    public static Task Rename(Player player, string rawName) =>
        UpdateDetails(player, rawName, requireLeader: true, field: "name");

    /// <summary>C→S 0x014f: set or clear guild tag (Leader only).</summary>
    public static Task SetTag(Player player, string rawTag) =>
        UpdateDetails(player, rawTag, requireLeader: true, field: "tag");

    static async Task UpdateDetails(Player player, string rawValue, bool requireLeader, string field)
    {
        if (!CanAct(player)) return;
        Register(player);
        var (actorKey, _, actor) = IdentityOf(player);
        string value = ChatWire.Clean(rawValue).Trim();
        if (field == "name" && value.Length is 0 or > MaxNameLength)
        {
            await Reply(player, value.Length == 0 ? "Guild name cannot be empty." : "The guild name is too long.");
            return;
        }
        if (field == "tag" && value.Length != 0 && (value.Length < MinTagLength || value.Length > MaxTagLength))
        {
            await Reply(player, value.Length < MinTagLength ? "Guild tag must be a minimum of 3 characters." : "The guild tag is too long.");
            return;
        }
        if (field == "status" && value.Length > MaxStatusLength)
        {
            await Reply(player, "This guild status message is too long.");
            return;
        }

        string gName = "", gTag = "", gStatus = "";
        ulong gCreatedAt = 0;
        List<Player> guildPeers = [];
        string? error = null;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(actorKey, out ulong gid)
                || !cache.Guilds.TryGetValue(gid, out var guild)
                || !guild.Members.TryGetValue(actorKey, out var actorMember))
                error = "Account is not a member of this guild.";
            else if (requireLeader && actorMember.Rank != InstanceGuilds.RankLeader)
                error = "You must be the guild leader to perform this action.";
            else if (!requireLeader && actorMember.Rank is not (InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer))
                error = "You must be a guild officer or leader to perform this action.";
            else if (field == "name" && cache.Guilds.Values.Any(g => g.Id != gid && string.Equals(g.Name, value, StringComparison.OrdinalIgnoreCase)))
                error = "A guild with that name already exists.";
            else if (field == "tag" && value.Length > 0 && cache.Guilds.Values.Any(g => g.Id != gid && string.Equals(g.Tag, value, StringComparison.OrdinalIgnoreCase)))
                error = "That guild tag is already in use.";
            else
            {
                if (field == "name") guild.Name = value;
                else if (field == "tag") guild.Tag = value;
                else guild.Status = value;
                PersistLocked(cache);
                gName = guild.Name; gTag = guild.Tag; gStatus = guild.Status; gCreatedAt = guild.CreatedAt;
                guildPeers = OnlineMembersLocked(cache, guild);
            }
        }
        if (error is not null) { await Reply(player, error); return; }

        Console.WriteLine($"[gateway] guild {field} updated by {actor}: \"{value}\"");
        foreach (var peer in guildPeers)
            await SendSafely(peer, InstanceGuilds.DetailsChanged(gName, gTag, gStatus, gCreatedAt),
                $"0x014c guild details changed ({field})");
    }

    /// <summary>Deliver a <c>&amp;</c> guild chat line to every online member of the sender's guild.</summary>
    public static async Task<bool> DeliverChat(Player player, string text, IReadOnlyList<ChatLineItem>? items)
    {
        if (!Saves.IsOpen) return false;
        Register(player);
        var (key, _, account) = IdentityOf(player);
        string tag;
        List<Player> peers;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return false;
            tag = guild.Tag;
            peers = OnlineMembersLocked(cache, guild);
        }
        string name = CharacterName(player);
        string sender = InstanceChat.Sender(TypedChannel.Guild, name);
        bool delivered = false;
        foreach (var peer in peers)
        {
            if (peer is not { HasClient: true, Closed: false, Connection.Outbox: { } outbox }) continue;
            if (GameEvents.GetChatAvailability(peer).Dnd) continue;
            if (!ReferenceEquals(peer, player) && FriendsFeature.IsIgnoring(peer.Character.Account, account)) continue;
            try
            {
                await outbox(InstanceChat.ChatLine(text, sender, items: items, guildTag: tag),
                    $"0x0017 guild chat line from {name}");
                delivered = true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
        return delivered;
    }

    public static string? StorageKeyOf(Player player)
    {
        if (!Saves.IsOpen || player.Character.Ssf) return null;
        var (key, _, _) = IdentityOf(player);
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            return cache.AccountGuild.TryGetValue(key, out ulong gid) ? $"g:{gid}" : null;
        }
    }

    public static string? TagOf(Player player)
    {
        if (!Saves.IsOpen) return null;
        var (key, _, _) = IdentityOf(player);
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            return cache.AccountGuild.TryGetValue(key, out ulong gid) && cache.Guilds.TryGetValue(gid, out var guild)
                ? guild.Tag : null;
        }
    }

    public static IReadOnlyList<Player> PeersOf(Player player)
    {
        if (!Saves.IsOpen) return [];
        var (key, _, _) = IdentityOf(player);
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return [];
            return OnlineMembersLocked(cache, guild, exclude: player);
        }
    }

    public static bool SameGuild(Player a, Player b)
    {
        if (!Saves.IsOpen) return false;
        string keyA = IdentityOf(a).Key;
        string keyB = IdentityOf(b).Key;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            return cache.AccountGuild.TryGetValue(keyA, out ulong ga)
                && cache.AccountGuild.TryGetValue(keyB, out ulong gb) && ga == gb;
        }
    }

    public static ushort? HideoutHashOf(Player player)
    {
        if (!Saves.IsOpen) return null;
        var (key, _, _) = IdentityOf(player);
        string? areaId;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild))
                return null;
            areaId = guild.HideoutArea;
        }
        return HideoutCatalog.ByAreaId(areaId)?.Hash16;
    }

    /// <summary>Synchronizes in-memory guild league quest flags (<c>HaveGuild</c> 2, <c>HaveGuildHideout</c> 1033,
    /// <c>IsGuildLeader</c> 1034) onto <paramref name="player"/> before Player creation.</summary>
    public static bool SyncGuildLeagueFlagsInMemory(Player player)
    {
        bool inGuild = false, hasGuildHideout = false, isLeaderOrOfficer = false;
        if (Saves.IsOpen)
        {
            var (key, _, _) = IdentityOf(player);
            var cache = Cache;
            lock (cache.Gate)
            {
                EnsureLoadedLocked(cache);
                if (cache.AccountGuild.TryGetValue(key, out ulong gid)
                    && cache.Guilds.TryGetValue(gid, out var guild)
                    && guild.Members.TryGetValue(key, out var member))
                {
                    inGuild = true;
                    hasGuildHideout = HideoutCatalog.ByAreaId(guild.HideoutArea) is not null;
                    isLeaderOrOfficer = member.Rank is InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer;
                }
            }
        }
        bool changed = false;
        void Set(int flag, bool on)
        {
            if (on) changed |= player.Character.LeagueQuestFlags.Add(flag);
            else changed |= player.Character.LeagueQuestFlags.Remove(flag);
        }
        lock (player.Character.LeagueQuestFlags)
        {
            Set(Quests.League.HaveGuild, inGuild);
            Set(Quests.League.HaveGuildHideout, hasGuildHideout);
            Set(Quests.League.IsGuildLeader, isLeaderOrOfficer);
        }
        return changed;
    }

    public static async Task PushGuildLeagueFlags(Player player)
    {
        if (!SyncGuildLeagueFlagsInMemory(player)) return;
        player.RefreshBlockers();
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        int[] bits;
        lock (player.Character.LeagueQuestFlags)
            bits = [.. Quests.League.Bits(player.Character.LeagueQuestFlags)];
        await global::Game.SendWorldRecord(player, player.Id,
            InstanceEntities.PlayerLeagueQuestFlagsUpdate(player.Id, bits),
            "0x02bc guild league quest flags");
        await global::Game.UpdateQuestNpcs(player, "guild league quest flags");
    }

    /// <summary>Canonical Auth instance owner key for a guild's shared hideout instance.</summary>
    public static string GuildHideoutOwner(ulong guildId) => $"guild:{guildId}";

    /// <summary>C→S 0x0185 / <c>/guild</c>: travel to the guild's hideout when the account is in a guild that has created one.</summary>
    public static async Task VisitGuildHideout(Player player, string why)
    {
        if (!CanAct(player) || player.PendingTransfer is not null || !Saves.IsOpen) return;
        if (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return;
        if (player.Character.Ssf)
        {
            await Reply(player, "Guild Hideouts are unavailable in Solo Self-Found.");
            return;
        }
        var (key, _, _) = IdentityOf(player);
        string? areaId = null;
        ulong guildId = 0;
        bool inGuild = false, isLeaderOrOfficer = false;
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (cache.AccountGuild.TryGetValue(key, out ulong gid)
                && cache.Guilds.TryGetValue(gid, out var guild)
                && guild.Members.TryGetValue(key, out var member))
            {
                inGuild = true;
                guildId = guild.Id;
                areaId = guild.HideoutArea;
                isLeaderOrOfficer = member.Rank is InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer;
            }
        }
        if (!inGuild)
        {
            await Reply(player, "You are not a member of a guild.");
            return;
        }
        if (HideoutCatalog.ByAreaId(areaId) is not { } hideout)
        {
            await Reply(player, isLeaderOrOfficer
                ? (global::Game.HasPersonalHideout(player)
                    ? "Talk to Helena to create a Guild Hideout."
                    : "You must first unlock a personal Hideout before you can create a Guild Hideout.")
                : "The Guild Leader has not yet created a Guild Hideout.");
            return;
        }
        string guildOwner = GuildHideoutOwner(guildId);
        if (player.Layout.Hash == hideout.AreaHash16 && string.Equals(player.InstanceOwner, guildOwner, StringComparison.OrdinalIgnoreCase))
            return;
        await global::Game.ChangeArea(player, new PendingTransfer(hideout.AreaHash16, 0, false, AtWaypoint: true)
            {
                TransitionType = InstanceTransfer.TransitionWaypoint,
                // Key the shared guild hideout instance on the canonical guild owner token so every guild member
                // joins one shared instance distinct from any member's personal hideout.
                InstanceOwner = guildOwner,
            },
            $"{why}: Guild Hideout ({hideout.Name})");
    }

    /// <summary>C→S 0x0254 (bit 15 set): select the guild's hideout template (Officer or Leader).</summary>
    public static async Task<bool> SelectGuildHideout(Player player, int row)
    {
        if (!CanAct(player) || player.PendingTransfer is not null || !Saves.IsOpen) return false;
        if (player.PlayerLife == 0 || player.Character.HardcoreDeathRecorded) return false;
        if (player.Character.Ssf)
        {
            await Reply(player, "Guild Hideouts are unavailable in Solo Self-Found.");
            return true;
        }
        Register(player);
        var hideout = HideoutCatalog.Hideouts.FirstOrDefault(h => h.Row == row);
        if (hideout is null) return false;
        if (!global::Game.AccountCanSelectHideout(player, hideout))
        {
            await Reply(player, global::Game.HasUnlockedAnyHideout(player)
                ? "You have not unlocked that Hideout."
                : "You must first unlock a personal Hideout before you can create a Guild Hideout.");
            return true;
        }

        var (key, _, _) = IdentityOf(player);
        string? error = null;
        ulong guildId = 0;
        List<Player> onlinePeers = [];
        var cache = Cache;
        lock (cache.Gate)
        {
            EnsureLoadedLocked(cache);
            if (!cache.AccountGuild.TryGetValue(key, out ulong gid) || !cache.Guilds.TryGetValue(gid, out var guild)
                || !guild.Members.TryGetValue(key, out var member))
                error = "Account is not a member of this guild.";
            else if (member.Rank is not (InstanceGuilds.RankLeader or InstanceGuilds.RankOfficer))
                error = "You do not have permission to modify the Guild Hideout.";
            else
            {
                guildId = guild.Id;
                guild.HideoutArea = hideout.AreaId;
                PersistLocked(cache);
                onlinePeers = OnlineMembersLocked(cache, guild, exclude: player);
            }
        }
        if (error is not null) { await Reply(player, error); return true; }

        EndNpcTalk(player);
        ushort personalHash = global::Game.HomeHideout(player)?.Hash16 ?? 0;
        await SendSafely(player, InstanceNpcs.Talk(0), "0x0084 close guild hideout dialogue");
        await PushGuildLeagueFlags(player);
        await global::Game.SendWorldRecord(player, player.Id, InstanceEntities.PlayerHideoutsUpdate(player.Id, personalHash, hideout.Hash16),
            $"0x02bc selected guild hideout: {hideout.Name}");
        foreach (var peer in onlinePeers)
        {
            await PushGuildLeagueFlags(peer);
            await global::Game.SendWorldRecord(peer, peer.Id,
                InstanceEntities.PlayerHideoutsUpdate(peer.Id, global::Game.HomeHideout(peer)?.Hash16 ?? 0, hideout.Hash16),
                $"0x02bc guild hideout updated: {hideout.Name}");
        }
        Console.WriteLine($"[gateway] {CharacterName(player)} selected guild hideout row {hideout.Row}: {hideout.AreaId}");
        await global::Game.ChangeArea(player, new PendingTransfer(hideout.AreaHash16, 0, false, AtWaypoint: true)
            {
                TransitionType = InstanceTransfer.TransitionWaypoint,
                InstanceOwner = GuildHideoutOwner(guildId),
            },
            $"Helena: Select Guild Hideout ({hideout.Name})");
        return true;
    }
}
