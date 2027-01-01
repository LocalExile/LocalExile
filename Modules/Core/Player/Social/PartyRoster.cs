using GameServer.Core.Chat;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.Social;

/// <summary>A connected party's additional actor, supplied by another module. No controller or AI is retained here.</summary>
public sealed record PartyCompanion(string Account, string Character, byte[] KnownPlayer);

/// <summary>One authoritative party for socket players and module-owned actors. The first human leads.</summary>
public static class PartyRoster
{
    public const int Capacity = 6;
    const int MaxDescriptionLength = 120;
    static readonly TimeSpan TransferGrace = TimeSpan.FromSeconds(60);
    // How often a deferred cleanup looks for the character coming back on its next connection.
    static readonly TimeSpan TransferPoll = TimeSpan.FromSeconds(5);
    // How long an arrival can still come after Auth accepted the move (capped so a client that crashes mid-load does
    // not linger in the party as a multi-minute ghost).
    static readonly TimeSpan TransferFlight = TimeSpan.FromSeconds(60);
    // BCL-only values survive a collectible Social reload without retaining the old module's types.
    static T Keep<T>(string name, Func<T> create) where T : class
    {
        string key = "LocalExile.Social." + name;
        if (AppContext.GetData(key) is T old) return old;
        var value = create();
        AppContext.SetData(key, value);
        return value;
    }
    static readonly object Gate = Keep("Gate", () => new object());
    static readonly SemaphoreSlim Output = Keep("Output", () => new SemaphoreSlim(1));
    static readonly Dictionary<uint, List<Player>> Humans = Keep("Humans", () => new Dictionary<uint, List<Player>>());
    static readonly Dictionary<uint, List<(string Account, string Character, byte[] Known)>> Companions =
        Keep("Companions", () => new Dictionary<uint, List<(string, string, byte[])>>());
    static readonly Dictionary<(uint Party, string Character), (Player From, Player To)> Invites =
        Keep("Invites", () => new Dictionary<(uint, string), (Player, Player)>());
    static readonly Dictionary<uint, HashSet<Player>> Removed = Keep("Removed", () => new Dictionary<uint, HashSet<Player>>());
    static readonly Dictionary<uint, string> PublicDescriptions = Keep("PublicDescriptions", () => new Dictionary<uint, string>());
    // The party's item allocation mode and level scaling (C→S 0x99 from its leader), and what each player last asked for:
    // a new party starts with its leader's preference. BCL-only types, so they survive a Social reload.
    static readonly Dictionary<uint, (byte Mode, byte Scaling)> Options = Keep("Options", () => new Dictionary<uint, (byte, byte)>());
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, byte[]> Preferences =
        Keep("Preferences", () => new System.Runtime.CompilerServices.ConditionalWeakTable<Player, byte[]>());
    static readonly object[] SnapshotBox = Keep("SnapshotBox",
        () => new object[] { Array.Empty<KeyValuePair<uint, Player[]>>() });
    static uint nextId = 0x100;

    static readonly ImmutableRosterSnapshot EmptySnapshot = new(Array.Empty<KeyValuePair<uint, Player[]>>());
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        KeyValuePair<uint, Player[]>[], ImmutableRosterSnapshot> CachedSnapshots = new();

    static void RebuildSnapshot()
    {
        if (Humans.Count == 0)
        {
            Volatile.Write(ref SnapshotBox[0], Array.Empty<KeyValuePair<uint, Player[]>>());
            return;
        }
        var next = new KeyValuePair<uint, Player[]>[Humans.Count];
        int i = 0;
        foreach (var (id, members) in Humans) next[i++] = new(id, [.. members]);
        CachedSnapshots.AddOrUpdate(next, new ImmutableRosterSnapshot(next));
        Volatile.Write(ref SnapshotBox[0], next);
    }

    static bool Same(Player a, Player b) => ReferenceEquals(a, b)
        || a.Character.Account is not null && Saves.SaveNames.Equals(a.Character.Account, b.Character.Account)
            && Saves.SaveNames.Equals(CharacterName(a), CharacterName(b));
    static bool Available(Player c) => c.Listed && !c.Closed && !c.LeavingArea && c.PendingTransfer is null && !c.Character.Ssf;
    static bool SameLeague(Player a, Player b) => a.Character.Hardcore == b.Character.Hardcore && a.Character.LeagueForm == b.Character.LeagueForm
        && string.Equals(a.Character.League, b.Character.League, StringComparison.OrdinalIgnoreCase);
    static bool Compatible(Player a, Player b) => Available(a) && Available(b) && SameLeague(a, b);
    static uint Find(Player c) => Humans.FirstOrDefault(p => p.Value.Any(m => Same(m, c))).Key;
    static int Count(uint id) => (Humans.GetValueOrDefault(id)?.Count ?? 0) + (Companions.GetValueOrDefault(id)?.Count ?? 0);
    static uint Allocate()
    {
        do { nextId++; } while (nextId == 0 || Humans.ContainsKey(nextId) || Invites.Keys.Any(k => k.Party == nextId) || Removed.ContainsKey(nextId));
        return nextId;
    }
    static void Forget(uint id, Player c)
    {
        if (!Removed.TryGetValue(id, out var pending)) Removed[id] = pending = [];
        pending.Add(c);
    }
    static void Normalize(uint id)
    {
        if (!Humans.TryGetValue(id, out var members)) return;
        if (members.Count != 0 && (Count(id) >= 2 || Invites.Keys.Any(k => k.Party == id) || PublicDescriptions.ContainsKey(id))) return;
        foreach (var c in members) Forget(id, c);
        Humans.Remove(id);
        RebuildSnapshot();
        Companions.Remove(id);
        PublicDescriptions.Remove(id);
        Options.Remove(id);
        foreach (var key in Invites.Keys.Where(k => k.Party == id).ToArray())
        {
            Forget(id, Invites[key].To);
            Invites.Remove(key);
        }
    }

    /// <summary>The party's allocation mode and level scaling (call under <see cref="Gate"/>).</summary>
    static (byte Mode, byte Scaling) OptionsOf(uint party)
    {
        if (Options.TryGetValue(party, out var set)) return set;
        var leader = Humans.GetValueOrDefault(party)?.FirstOrDefault();
        var derived = leader is not null && Preferences.TryGetValue(leader, out var asked) ? (asked[0], asked[1]) : ((byte)0, (byte)0);
        // Pinned on first use, so a later Promote cannot change the party's mode without a 0x99 from its leader.
        if (leader is not null) Options[party] = derived;
        return derived;
    }

    /// <summary>C→S 0x0099: the player's loot allocation mode and level scaling. As the party's leader (bit 7) it changes the
    /// party now, and every member hears it (0xa9); otherwise it is only the preference for a party the player will lead.
    /// Ruthless is always free for all: a mode other than 0 is refused with BackendErrors 590.</summary>
    public static async Task SetPartyOptions(Player player, bool leader, byte mode, byte scaling)
    {
        if (mode > 2) mode = 1; // the client shows anything above 2 as Short
        if (scaling > 1) scaling = 1;
        if (LeagueFor(player).HardMode && mode != 0)
        {
            // The client sends its stored mode on every area entry; only a leader's change in a party is refused out loud.
            if (leader && PartyOf(player) != 0)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0099 allocation mode {mode} refused: Ruthless is free for all");
                await Send(player, InstanceProtocol.GameMessage(InstanceProtocol.GameMessageSource.BackendError,
                    InstanceProtocol.BackendErrorId.LootAllocationOptionDisabledInHardMode));
            }
            mode = 0;
        }
        Preferences.AddOrUpdate(player, [mode, scaling]);
        if (!leader) return;
        uint party;
        lock (Gate)
        {
            party = Find(player);
            if (party == 0 || !Available(player) || !ReferenceEquals(Humans[party][0], player)
                || OptionsOf(party) == (mode, scaling)) return;
            Options[party] = (mode, scaling);
        }
        Console.WriteLine($"[gateway] <= 0x0099 {CharacterName(player)} sets party 0x{party:x} allocation mode {mode}, level scaling {scaling}");
        await Publish(party);
    }

    sealed class ImmutableRosterSnapshot(KeyValuePair<uint, Player[]>[] parties) : GameEvents.IPartyRosterSnapshot
    {
        public uint PartyOf(Player player)
        {
            for (int i = 0; i < parties.Length; i++)
            {
                var members = parties[i].Value;
                for (int j = 0; j < members.Length; j++)
                    if (Same(members[j], player)) return parties[i].Key;
            }
            return 0;
        }
    }

    // A reload from a module without snapshots can already have populated the shared roster.
    static PartyRoster()
    {
        lock (Gate) RebuildSnapshot();
    }

    public static GameEvents.IPartyRosterSnapshot Snapshot()
    {
        var raw = (KeyValuePair<uint, Player[]>[])Volatile.Read(ref SnapshotBox[0]);
        if (raw.Length == 0) return EmptySnapshot;
        return CachedSnapshots.GetValue(raw, static r => new ImmutableRosterSnapshot(r));
    }
    public static GameEvents.IPartyRosterSnapshot SnapshotFor(Player _) => Snapshot();
    public static uint PartyOf(Player c) { lock (Gate) return Find(c); }
    public static bool SameParty(Player a, Player b)
    {
        lock (Gate)
        {
            uint party = Find(a);
            return party != 0 && party == Find(b);
        }
    }
    public static Player? Leader(uint id) { lock (Gate) return Humans.GetValueOrDefault(id)?.FirstOrDefault(); }
    public static Player[] Players(uint id) { lock (Gate) return Humans.TryGetValue(id, out var members) ? [.. members] : []; }
    public static string? PublicDescription(uint id) { lock (Gate) return PublicDescriptions.GetValueOrDefault(id); }
    internal static Player? TravelMember(Player actor, string name)
    {
        lock (Gate)
        {
            if (!Available(actor) || !actor.Connection.PlayerSent || actor.PlayerLife == 0 || actor.Character.HardcoreDeathRecorded
                || !InGame.ContainsKey(actor) || !Humans.TryGetValue(Find(actor), out var members)
                || !members.Any(c => ReferenceEquals(c, actor))) return null;
            return members.FirstOrDefault(c => !ReferenceEquals(c, actor) && Available(c) && SameLeague(actor, c)
                && c.Connection.PlayerSent && c.PlayerLife > 0 && !c.Character.HardcoreDeathRecorded && InGame.ContainsKey(c)
                && Saves.SaveNames.Equals(CharacterName(c), name));
        }
    }

    public static int Size(uint id) { lock (Gate) return Math.Max(1, Count(id)); }
    public static bool ContainsCompanion(uint id, string account)
    {
        lock (Gate) return Companions.GetValueOrDefault(id)?.Any(m => m.Account == account) == true;
    }
    public static bool IsLeader(Player c, uint id)
    {
        lock (Gate) return Humans.GetValueOrDefault(id)?.FirstOrDefault() is { } first && Same(first, c);
    }

    /// <summary>Admission is atomic with human acceptance, including the shared six-player capacity.</summary>
    public static bool TryAddCompanion(Player inviter, PartyCompanion member, out uint party, uint restore = 0)
    {
        lock (Gate)
        {
            party = Find(inviter);
            uint currentParty = party;
            if (!Available(inviter)
                || Companions.Any(p => p.Key != currentParty && p.Value.Any(m => m.Account == member.Account))) return false;
            if (party == 0)
            {
                party = restore != 0 && !Humans.ContainsKey(restore) && !Invites.Keys.Any(k => k.Party == restore) ? restore : Allocate();
                Humans[party] = [inviter];
                RebuildSnapshot();
            }
            else if (!Compatible(Humans[party][0], inviter)) return false;
            if (!Companions.TryGetValue(party, out var guests)) Companions[party] = guests = [];
            int existing = guests.FindIndex(m => m.Account == member.Account);
            if (existing < 0 && Count(party) >= Capacity) return false;
            var entry = (member.Account, member.Character, member.KnownPlayer);
            if (existing >= 0) guests[existing] = entry; else guests.Add(entry);
            return true;
        }
    }

    public static void UpdateCompanion(uint party, PartyCompanion member)
    {
        lock (Gate)
            if (Companions.TryGetValue(party, out var guests))
            {
                int i = guests.FindIndex(m => m.Account == member.Account);
                if (i >= 0) guests[i] = (member.Account, member.Character, member.KnownPlayer);
            }
    }

    public static bool RemoveCompanion(uint party, string account)
    {
        lock (Gate)
        {
            if (!Companions.TryGetValue(party, out var guests) || guests.RemoveAll(m => m.Account == account) == 0) return false;
            Normalize(party);
            RebuildSnapshot();
            return true;
        }
    }

    // The wire encrypts a packet in place (Program.Write), so a kept one (a companion's Known) is sent as a copy:
    // sent again as it was, it reached the client as noise and ended its stream ("Unable to deserialise packet").
    static Task Send(Player c, byte[] packet) => !c.Closed && c.Connection.Outbox is { } send
        ? send(packet, null) : Task.CompletedTask;
    static byte LevelOf(Player c) => (byte)Math.Clamp(GameServer.Core.World.Progression.LevelFor(c.Character.Experience, CharacterStats.LevelStarts), 1, 100);

    // The third field is the player's own area as a WorldAreas HASH16 (0xa7 +0xa8), not their level: the party panel's row
    // resolves it for the member's area name and offers the travel button only for an area, so a level shows
    // "Travelling..." with the button disabled (#715).
    static byte[] Known(Player c) => InstanceSocial.KnownPlayer(c.Character.Account ?? CharacterName(c), CharacterName(c),
        c.Layout.Hash, PackedClass(c), c.Character.PortraitFrame, WornPortrait(c), FriendsFeature.StatusOf(c.Character.Account), LevelOf(c));

    /// <summary>Builds the noticeboard listing (S→C 0x00ad) of public parties in the same league as <paramref name="viewer"/>.</summary>
    public static List<InstanceSocial.PublicPartyEntry> PublicParties(Player viewer)
    {
        var candidates = new List<(string? LeaderAccount, InstanceSocial.PublicPartyEntry Entry)>();
        lock (Gate)
        {
            if (!Available(viewer)) return [];
            foreach (var (partyId, description) in PublicDescriptions)
            {
                if (!Humans.TryGetValue(partyId, out var members) || members.Count == 0) continue;
                if (!Available(members[0]) || !Compatible(members[0], viewer)) continue;
                byte minLevel = byte.MaxValue, maxLevel = 0;
                foreach (var member in members)
                {
                    byte lv = LevelOf(member);
                    if (lv < minLevel) minLevel = lv;
                    if (lv > maxLevel) maxLevel = lv;
                }
                if (minLevel == byte.MaxValue) { minLevel = 1; maxLevel = 1; }
                candidates.Add((members[0].Character.Account,
                    new InstanceSocial.PublicPartyEntry(partyId, description, (byte)Math.Clamp(Count(partyId), 1, Capacity), minLevel, maxLevel, FlagsA: OptionsOf(partyId).Mode)));
            }
        }
        // Check ignore lists outside Gate: cache misses read AccountStash/SQLite.
        string viewerKey = viewer.Character.Account ?? CharacterName(viewer);
        var entries = new List<InstanceSocial.PublicPartyEntry>(candidates.Count);
        foreach (var (leaderAccount, entry) in candidates)
            if (!FriendsFeature.IsIgnoring(leaderAccount, viewerKey))
                entries.Add(entry);
        entries.Sort((a, b) => a.PartyId.CompareTo(b.PartyId));
        return entries;
    }

    /// <summary>C→S 0x00ac: send the public party noticeboard (S→C 0x00ad) to <paramref name="viewer"/>.</summary>
    public static async Task SendPublicParties(Player viewer, byte filter)
    {
        var list = PublicParties(viewer);
        await Deliver(viewer, () => Send(viewer, InstanceSocial.PublicParties(list)));
        Console.WriteLine($"[gateway] <= 0x00ac public parties refresh (filter {filter}) for {CharacterName(viewer)}: {list.Count} party(ies)");
    }

    /// <summary>C→S 0x00a2: inspect a public party on the noticeboard (0 unsubscribes). Sends member 0x00a7 rows and 0x00a9 details.</summary>
    public static async Task InspectPublicParty(Player viewer, uint partyId)
    {
        if (partyId == 0 || !Available(viewer)) return;
        string? leaderAccount;
        lock (Gate)
        {
            if (!PublicDescriptions.ContainsKey(partyId)
                || !Humans.TryGetValue(partyId, out var list) || list.Count == 0
                || !Available(list[0]) || !Compatible(list[0], viewer))
                return;
            leaderAccount = list[0].Character.Account;
        }
        string viewerKey = viewer.Character.Account ?? CharacterName(viewer);
        if (FriendsFeature.IsIgnoring(leaderAccount, viewerKey)) return;

        await Output.WaitAsync();
        try
        {
            Player[] humans;
            (string Account, string Character, byte[] Known)[] guests;
            string? description;
            lock (Gate)
            {
                if (!PublicDescriptions.TryGetValue(partyId, out description)
                    || !Humans.TryGetValue(partyId, out var list) || list.Count == 0
                    || !Available(list[0]) || !Compatible(list[0], viewer)
                    || !Saves.SaveNames.Equals(list[0].Character.Account, leaderAccount))
                    return;
                humans = [.. list];
                guests = Companions.TryGetValue(partyId, out var extra) ? [.. extra] : [];
            }
            var leader = humans[0];
            (string, byte)[] entries = [.. humans.Select((c, i) => (c.Character.Account ?? CharacterName(c), i == 0 ? (byte)2 : (byte)1)),
                .. guests.Select(m => (m.Account, (byte)1))];
            int own = Array.FindIndex(humans, c => Same(c, viewer));
            await Deliver(viewer, async () =>
            {
                foreach (var human in humans) await Send(viewer, Known(human));
                foreach (var guest in guests) await Send(viewer, [.. guest.Known]);
                await Send(viewer, InstanceSocial.PartyInfo(partyId, description!, leader.Character.Account ?? CharacterName(leader),
                    own >= 0 ? (byte)own : byte.MaxValue, 0, 0, 0, entries));
            });
        }
        finally { Output.Release(); }
    }

    /// <summary>Serialize roster output: a leave/kick cannot be followed by an older in-flight roster.</summary>
    public static async Task Publish(uint party)
    {
        await Output.WaitAsync();
        try
        {
            Player[] removed, humans;
            (string Account, string Character, byte[] Known)[] guests;
            string? description;
            (byte Mode, byte Scaling) options;
            lock (Gate)
            {
                options = OptionsOf(party);
                removed = Removed.Remove(party, out var pending) ? [.. pending] : [];
                humans = Humans.TryGetValue(party, out var list) ? [.. list] : [];
                guests = Companions.TryGetValue(party, out var extra) ? [.. extra] : [];
                description = PublicDescriptions.GetValueOrDefault(party);
            }
            // Only the visitor's view is temporary. Leaving the party does not close the owner's run.
            if (removed.Length != 0)
                foreach (var c in removed.Concat(humans))
                    if (c.MapPortalRun is { Entrance.Personal: true } run
                        && !Saves.SaveNames.Equals(CharacterName(c), run.Owner)
                        && (!humans.Contains(c)
                            || !humans.Any(m => Saves.SaveNames.Equals(CharacterName(m), run.Owner))))
                        await Deliver(c, () => global::Game.RemoveMapPortals(c, run));
            foreach (var c in removed)
                await Deliver(c, async () =>
                {
                    await Send(c, InstanceSocial.PartyRemove(party));
                    if (c.PartyId != party) return;
                    c.PartyId = 0;
                    c.PartyAllocationMode = 0;
                    c.PartyLevelDownscaling = false;
                    await SetPartySize(c, 1);
                });
            if (humans.Length == 0) return;
            var leader = humans[0];
            string title = description ?? CharacterName(leader);
            (string, byte)[] entries = [.. humans.Select((c, i) => (c.Character.Account ?? CharacterName(c), i == 0 ? (byte)2 : (byte)1)),
                .. guests.Select(m => (m.Account, (byte)1))];
            for (int i = 0; i < humans.Length; i++)
            {
                var to = humans[i];
                byte ownIndex = (byte)i;
                await Deliver(to, async () =>
                {
                    foreach (var human in humans) await Send(to, Known(human));
                    foreach (var guest in guests) await Send(to, [.. guest.Known]);
                    to.PartyId = party;
                    to.PartyAllocationMode = options.Mode;
                    to.PartyLevelDownscaling = options.Scaling == 0;
                    await SetPartySize(to, entries.Length);
                    await Send(to, InstanceSocial.PartyInfo(party, title, leader.Character.Account ?? CharacterName(leader),
                        ownIndex, options.Mode, options.Scaling, 0, entries));
                });
            }
        }
        finally { Output.Release(); }
    }
    static async Task Deliver(Player c, Func<Task> action)
    {
        if (c.Closed) return;
        try { await action(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { /* Other members still receive their roster. */ }
    }

    public static async Task<bool> InviteHuman(Player from, string name)
    {
        name = OnlineName(name, orAccount: true);
        var to = InGame.Keys.FirstOrDefault(c => c.Listed && !ReferenceEquals(c, from) && !c.Closed && !c.LeavingArea
            && (Saves.SaveNames.Equals(CharacterName(c), name)
                || Saves.SaveNames.Equals(c.Character.Account, name)));
        if (to is null) return false; // Another module may own this character's name.
        if (FriendsFeature.IsIgnoring(to.Character.Account, from.Character.Account ?? CharacterName(from))) return true;
        uint party;
        string toName = CharacterName(to);
        lock (Gate)
        {
            party = Find(from);
            if (Same(from, to) || !Compatible(from, to) || Find(to) != 0
                || party != 0 && (!Humans[party].Contains(from) || Count(party) >= Capacity)) return true;
            if (party == 0) { Humans[party = Allocate()] = [from]; RebuildSnapshot(); }
            Invites[(party, toName)] = (from, to);
        }
        await Output.WaitAsync();
        try
        {
            Player[] humans;
            (string Account, string Character, byte[] Known)[] guests;
            string title;
            lock (Gate)
            {
                if (!Invites.TryGetValue((party, toName), out var pending) || !ReferenceEquals(pending.To, to)
                    || !Humans.TryGetValue(party, out var list) || list.Count == 0)
                    return true;
                humans = [.. list];
                guests = Companions.TryGetValue(party, out var extra) ? [.. extra] : [];
                title = PublicDescriptions.GetValueOrDefault(party) ?? CharacterName(from);
            }
            // Clear only the invitee's old knowledge of this id: the native notification requires an unknown party.
            // The party id itself stays stable for its existing members and module-owned actors.
            await Deliver(to, async () =>
            {
                await Send(to, InstanceSocial.PartyRemove(party));
                foreach (var human in humans) await Send(to, Known(human));
                foreach (var guest in guests) await Send(to, [.. guest.Known]);
                await Send(to, Known(to));
                (string, byte)[] entries = [.. humans.Select((c, i) => (c.Character.Account ?? CharacterName(c), i == 0 ? (byte)2 : (byte)1)),
                    .. guests.Select(m => (m.Account, (byte)1)), (to.Character.Account ?? toName, (byte)0)];
                await Send(to, InstanceSocial.PartyInfo(party, title, from.Character.Account ?? CharacterName(from),
                    (byte)(entries.Length - 1), 0, 1, 0, entries));
            });
        }
        finally { Output.Release(); }
        return true;
    }

    public static async Task AcceptHuman(Player to, uint party)
    {
        bool changed = false;
        string? publicLeaderAccount = null;
        bool tryPublicJoin = false;
        lock (Gate)
        {
            var key = (party, CharacterName(to));
            if (!Available(to)) return;
            if (Invites.TryGetValue(key, out var invite))
            {
                if (!ReferenceEquals(invite.To, to)) return;
                Invites.Remove(key);
                if (InGame.ContainsKey(invite.From) && Compatible(invite.From, to) && Find(to) == 0
                    && Humans.TryGetValue(party, out var roster) && roster.Contains(invite.From) && Count(party) < Capacity)
                {
                    roster.Add(to);
                    RebuildSnapshot();
                }
                else
                {
                    // The inviter disconnected or became unavailable before acceptance: clean up an orphaned party.
                    Forget(party, to);
                    Normalize(party);
                }
                changed = true;
            }
            else if (Available(to) && PublicDescriptions.ContainsKey(party)
                && Humans.TryGetValue(party, out var members) && members.Count > 0
                && Available(members[0]) && Compatible(members[0], to)
                && Find(to) == 0 && Count(party) < Capacity)
            {
                publicLeaderAccount = members[0].Character.Account;
                tryPublicJoin = true;
            }
        }
        if (tryPublicJoin && !FriendsFeature.IsIgnoring(publicLeaderAccount, to.Character.Account ?? CharacterName(to)))
        {
            lock (Gate)
            {
                if (Available(to) && PublicDescriptions.ContainsKey(party)
                    && Humans.TryGetValue(party, out var members) && members.Count > 0
                    && Available(members[0]) && Compatible(members[0], to)
                    && Saves.SaveNames.Equals(members[0].Character.Account, publicLeaderAccount)
                    && Find(to) == 0 && Count(party) < Capacity)
                {
                    // Noticeboard "Join" sends C→S 0x0095 with the public party's id directly (no prior invite).
                    members.Add(to);
                    RebuildSnapshot();
                    changed = true;
                }
            }
        }
        if (changed) await Publish(party);
    }

    /// <summary>C→S 0x0098: create or rename a public party (empty description makes the party private).</summary>
    public static async Task SetPublicParty(Player actor, string rawDescription, byte flag)
    {
        if (!Available(actor)) return;
        string desc = ChatWire.Clean(rawDescription).Trim();
        if (desc.Length > MaxDescriptionLength) desc = desc[..MaxDescriptionLength];
        uint party;
        lock (Gate)
        {
            if (!Available(actor)) return;
            party = Find(actor);
            if (desc.Length == 0)
            {
                if (party == 0 || !ReferenceEquals(Humans[party][0], actor)) return;
                PublicDescriptions.Remove(party);
                Normalize(party);
            }
            else
            {
                if (party == 0) { Humans[party = Allocate()] = [actor]; RebuildSnapshot(); }
                else if (!ReferenceEquals(Humans[party][0], actor)) return;
                PublicDescriptions[party] = desc;
            }
        }
        Console.WriteLine($"[gateway] <= 0x0098 public party 0x{party:x} from {CharacterName(actor)}: \"{desc}\" (u8 {flag})");
        await Publish(party);
    }

    /// <summary>Cleans up party membership and pending invitations when a human player actually disconnects.
    /// An area change defers cleanup (<see cref="DisconnectIfNotRebound"/>) so a member that comes back on its next
    /// connection keeps its place via <see cref="Rebind"/>, and one that never does is still evicted.</summary>
    public static async Task DisconnectHuman(Player c, string why)
    {
        // An area change runs the leaving event once, with the area change's own reason (ChangeArea): its connection's
        // end does not run it a second time.
        if (why != "disconnected" && why != "left the area") return;
        if (c.LeavingArea || c.PendingTransfer is not null)
        {
            bool hasPartyOrInvite;
            lock (Gate)
                hasPartyOrInvite = Find(c) != 0 || Invites.Values.Any(inv => Same(inv.From, c) || Same(inv.To, c));
            if (!hasPartyOrInvite) return;
            if (ExecutionContext.IsFlowSuppressed()) _ = DisconnectIfNotRebound(c);
            else using (ExecutionContext.SuppressFlow()) _ = DisconnectIfNotRebound(c);
            return;
        }
        await RemoveDisconnectedHuman(c);
    }

    static async Task DisconnectIfNotRebound(Player c)
    {
        try
        {
            // The area change is still running on this connection (the client's acknowledgement, Auth's move, the
            // destination's generation): the character has not left yet, and a refused move resumes it here.
            while (!c.Closed && (c.LeavingArea || c.PendingTransfer is not null)) await Task.Delay(TransferPoll);
            if (!c.Closed) return;
            if (c.TransferAccepted)
            {
                // Auth accepted the move and the client was told to connect to its destination: poll until it arrives
                // or TransferFlight elapses (do not sleep an additional TransferGrace afterwards).
                DateTime flightUntil = DateTime.UtcNow + TransferFlight;
                while (!InGameNow(c) && DateTime.UtcNow < flightUntil) await Task.Delay(TransferPoll);
            }
            else
            {
                // Mid-transfer disconnect without acceptance: CharacterAtRest prunes immediately once save finishes;
                // bounded fallback grace covers disconnects where CharacterAtRest does not fire.
                DateTime graceUntil = DateTime.UtcNow + TransferGrace;
                while (!InGameNow(c) && DateTime.UtcNow < graceUntil && PartyOf(c) != 0) await Task.Delay(TransferPoll);
            }
            await RemoveDisconnectedHuman(c, requireOffline: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[gateway] party disconnect grace cleanup failed: {ex.Message}");
        }
    }

    /// <summary>Immediately prunes a character from its party when the Gateway confirms it is at rest (logout,
    /// character selection, or a mid-transfer disconnect whose transfer was never accepted).</summary>
    public static Task CharacterAtRest(Player c) => RemoveDisconnectedHuman(c, requireOffline: true);

    /// <summary>The character is in game on some connection: this one resumed after a refused area change, or the next
    /// one arrived (the old <see cref="Player"/> is replaced in the roster by <see cref="Rebind"/>).</summary>
    static bool InGameNow(Player c) => !c.Closed || InGame.Keys.Any(p => !ReferenceEquals(p, c) && !p.Closed && Same(p, c));

    static async Task RemoveDisconnectedHuman(Player c, bool requireOffline = false)
    {
        HashSet<uint> affected = [];
        lock (Gate)
        {
            if (requireOffline && InGameNow(c)) return;
            if (!requireOffline && InGame.Keys.Any(p => !ReferenceEquals(p, c) && !p.Closed && Same(p, c))) return;
            uint party = Find(c);
            if (party != 0 && RemoveHuman(c, party)) affected.Add(party);
            foreach (var key in Invites.Keys.Where(k => Same(Invites[k].From, c) || Same(Invites[k].To, c)).ToArray())
            {
                var invite = Invites[key];
                Invites.Remove(key);
                if (!Same(invite.To, c)) Forget(key.Party, invite.To);
                Normalize(key.Party);
                affected.Add(key.Party);
            }
        }
        foreach (uint id in affected) await Publish(id);
    }

    public static bool RemoveHuman(Player c, uint party)
    {
        lock (Gate)
        {
            if (!Humans.TryGetValue(party, out var members) || members.RemoveAll(m => Same(m, c)) == 0) return false;
            Forget(party, c);
            foreach (var key in Invites.Keys.Where(k => k.Party == party && Same(Invites[k].From, c)).ToArray())
            {
                Forget(party, Invites[key].To);
                Invites.Remove(key);
            }
            Normalize(party);
            RebuildSnapshot();
            return true;
        }
    }

    public static async Task<bool> LeaveHuman(Player c, uint party)
    {
        bool left;
        lock (Gate)
        {
            if (!Available(c)) return false;
            if (Humans.TryGetValue(party, out var members) && members.Any(m => Same(m, c) && !ReferenceEquals(m, c)))
                return false;
            left = RemoveHuman(c, party);
            if (!left)
            {
                var key = (party, CharacterName(c));
                if (!Invites.TryGetValue(key, out var invite) || !ReferenceEquals(invite.To, c)) return false;
                Invites.Remove(key);
                Forget(party, c);
                Normalize(party);
            }
        }
        await Publish(party);
        if (left) await BanditChoices.OnPartyChanged(c);
        return true;
    }

    public static async Task<bool> Promote(Player actor, string name)
    {
        name = OnlineName(name);   // /promote sends the same message as the panel
        uint party;
        lock (Gate)
        {
            party = Find(actor);
            if (party == 0) return false;
            var members = Humans[party];
            if (!ReferenceEquals(members[0], actor) || !Available(actor)) return true;
            int target = members.FindIndex(1, member => Available(member) && InGame.ContainsKey(member)
                && Saves.SaveNames.Equals(CharacterName(member), name));
            if (target < 0) return true;
            var leader = members[target];
            members.RemoveAt(target);
            members.Insert(0, leader);
            RebuildSnapshot();
        }
        await Publish(party);
        return true;
    }

    // Everyone a kick can mean: members still changing area and companions are not in InGame.
    static IEnumerable<string?> KickNames(Player actor)
    {
        List<Player> people;
        List<(string Account, string Character, byte[] Known)> companions;
        lock (Gate)
        {
            uint party = Find(actor);
            people = [.. Humans.GetValueOrDefault(party, []),
                .. Invites.Values.Where(i => ReferenceEquals(i.From, actor)).Select(i => i.To)];
            companions = [.. Companions.GetValueOrDefault(party, [])];
        }
        foreach (var c in people) { yield return CharacterName(c); yield return c.Character.Account; }
        foreach (var m in companions) { yield return m.Account; yield return m.Character; }
    }

    public static async Task<bool> Kick(Player actor, string name)
    {
        // /kick sends the same message as the panel. Outside Gate: telling a pair apart reads the database.
        name = Saves.TypedName(name, KickNames(actor), orAccount: true);
        uint party;
        Player? kickedHuman = null;
        lock (Gate)
        {
            if (!Available(actor)) return true;
            // 0x94 also cancels an invitation this participant sent; the target has not joined yet.
            var pending = Invites.FirstOrDefault(p => ReferenceEquals(p.Value.From, actor)
                && (Saves.SaveNames.Equals(CharacterName(p.Value.To), name)
                    || Saves.SaveNames.Equals(p.Value.To.Character.Account, name)));
            if (pending.Key.Party != 0)
            {
                party = pending.Key.Party;
                Invites.Remove(pending.Key);
                Forget(party, pending.Value.To);
                Normalize(party);
            }
            else
            {
                party = Find(actor);
                if (party == 0) return false;
                if (!ReferenceEquals(Humans[party][0], actor)) return true;
                var human = Humans[party].Skip(1).FirstOrDefault(c =>
                    Saves.SaveNames.Equals(c.Character.Account, name)
                        || Saves.SaveNames.Equals(CharacterName(c), name));
                if (human is not null)
                {
                    RemoveHuman(human, party);
                    kickedHuman = human;
                }
                else if (Companions.GetValueOrDefault(party)?.RemoveAll(m =>
                    Saves.SaveNames.Equals(m.Account, name)
                        || Saves.SaveNames.Equals(m.Character, name)) != 1) return true;
                Normalize(party);
            }
        }
        await Publish(party);
        if (kickedHuman is not null) await BanditChoices.OnPartyChanged(kickedHuman);
        return true;
    }

    public static async Task Rebind(Player c)
    {
        uint party;
        lock (Gate)
        {
            if (c.Closed || c.LeavingArea) return;
            // An outstanding invitation can outlive either endpoint's area connection.
            foreach (var (key, invite) in Invites)
            {
                bool from = Same(invite.From, c), to = Same(invite.To, c);
                if (from || to) Invites[key] = (from ? c : invite.From, to ? c : invite.To);
            }
            party = Find(c);
            if (party == 0) return;
            var list = Humans[party];
            int i = list.FindIndex(m => Same(m, c));
            list[i] = c;
            RebuildSnapshot();
        }
        await Publish(party);
    }

    public static ulong SharedInstance(Player c, PendingTransfer transfer)
    {
        // Personal homes use their owner, and a map can only be entered through its finite portal pool.
        // Explicit party travel already pins its destination; ordinary travel must not redirect to these members.
        if (HideoutCatalog.ByArea(transfer.Area) is not null || MapDevices.IsMapArea(transfer.Area)) return 0;
        Player[] members;
        lock (Gate) members = Humans.TryGetValue(Find(c), out var list) ? [.. list] : [];
        foreach (var member in members)
        {
            if (Same(member, c)) continue;
            if (member.TransferredTo is { } going && going.Area == transfer.Area) return going.Instance;
            if (!member.Closed && !member.LeavingArea && member.Layout.Hash == transfer.Area && InGame.ContainsKey(member))
                return member.InstanceNumber;
        }
        return 0;
    }
}
