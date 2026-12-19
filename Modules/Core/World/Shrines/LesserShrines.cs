using System.Diagnostics;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using static Game;
using static Program;

namespace GameServer.Modules.Shrines;

/// <summary>Create Lesser Shrine starts on cooldown; removing/replacing its granting item starts that cooldown again.</summary>
public sealed class LesserShrineTrigger
{
    public string Source { get; private set; } = "";
    double remaining, updatedAt, recoverySeconds, activeUntil;
    public double ReadyAt => remaining <= 0 ? updatedAt : Math.Max(updatedAt, activeUntil) + remaining * recoverySeconds;
    internal bool Ready => Source.Length != 0 && remaining <= 1e-9;

    void Settle(double now)
    {
        double elapsed = Math.Max(0, now - Math.Max(updatedAt, activeUntil));
        remaining = recoverySeconds > 0 ? Math.Max(0, remaining - elapsed / recoverySeconds) : 0;
        updatedAt = now;
    }

    public void Observe(string source, double now, double cooldown)
    {
        Settle(now);
        recoverySeconds = cooldown;
        if (source != Source)
        {
            remaining = source.Length == 0 ? 0 : 1;
            activeUntil = now;
        }
        Source = source;
    }
    public void Rebase(double before, double after)
    {
        Settle(before);
        activeUntil = after + Math.Max(0, activeUntil - before);
        updatedAt = after;
    }

    public void SetActiveUntil(double until) => activeUntil = Math.Max(updatedAt, until);
    public bool TryUse(double now, double cooldown)
    {
        Observe(Source, now, cooldown);
        if (!Ready) return false;
        remaining = 1;
        return true;
    }
}

/// <summary>The Gull grants an on-kill skill through its item's actual GrantedEffectsPerLevelKeys, not a display stat.</summary>
public static class LesserShrines
{
    sealed class State
    {
        public readonly LesserShrineTrigger Trigger = new();
        public Stopwatch? Clock;
        public Request? ActiveRequest;
        public ItemCatalog? CachedCatalog;
        public SkillCatalog? CachedSkills;
        public long CachedItemChanges = -1;
        public StatSourcesResult? CachedStatSources;
        public (uint Id, Item Item)[]? CachedActiveItems;
        public int CachedPassivesCount = -1, CachedAscendancyCount = -1, CachedDescendancyCount = -1, CachedNodeHash;
        public bool CachedHardMode;
        public Grant? CachedGrant;
    }
    sealed record Grant(string Source, int Effect, int Level);
    sealed record Request((int X, int Y) At, double Seconds, string Type, Stopwatch Clock);
    static readonly ConditionalWeakTable<PlayerInventories, State> States = new();
    static readonly ConditionalWeakTable<Player, List<Request>> Pending = new();

    static int PassiveNodeHash(Player player)
    {
        int hash = 0;
        foreach (ushort n in player.Character.Passives) hash ^= HashCode.Combine(1, n);
        foreach (ushort n in player.Character.MainAscendancy.Allocated) hash ^= HashCode.Combine(2, n);
        foreach (ushort n in player.Character.DescendancyNodes) hash ^= HashCode.Combine(3, n);
        return hash;
    }

    public static (int Effect, int Level)? ActiveGrant(Player player) =>
        Equipped(player, States.GetOrCreateValue(ItemsOf(player))) is { } g ? (g.Effect, g.Level) : null;

    static Grant? Equipped(Player player, State state)
    {
        var items = ItemsOf(player);
        var catalog = ItemsFor(player);
        var skills = SkillsFor(player);
        bool hardMode = LeagueFor(player).HardMode;
        long itemChanges = items.Changes;
        var statSources = player.StatSourcesCache;
        int passivesCount = player.Character.Passives.Count;
        int ascendancyCount = player.Character.MainAscendancy.Allocated.Count;
        int descendancyCount = player.Character.DescendancyNodes.Count;
        // O(1) lock-free fast path when equipment, item-activity snapshot, passives and catalogs are unchanged.
        if (state.CachedItemChanges == itemChanges && ReferenceEquals(state.CachedStatSources, statSources)
            && ReferenceEquals(state.CachedCatalog, catalog) && ReferenceEquals(state.CachedSkills, skills)
            && state.CachedHardMode == hardMode && state.CachedPassivesCount == passivesCount
            && state.CachedAscendancyCount == ascendancyCount && state.CachedDescendancyCount == descendancyCount
            && state.CachedActiveItems is not null)
            return state.CachedGrant;
        int nodeHash = PassiveNodeHash(player);
        // Fast check against the last scanned active equipment & passive snapshot; avoids rescanning on every kill/tick.
        lock (state)
        {
            if (ReferenceEquals(state.CachedCatalog, catalog) && ReferenceEquals(state.CachedSkills, skills)
                && state.CachedHardMode == hardMode && state.CachedPassivesCount == passivesCount
                && state.CachedAscendancyCount == ascendancyCount && state.CachedDescendancyCount == descendancyCount
                && state.CachedNodeHash == nodeHash && state.CachedActiveItems is { } prev)
            {
                int idx = 0;
                bool same = true;
                foreach (byte row in ItemModStats.EquipmentRows)
                {
                    foreach (var item in items.Items(row))
                    {
                        if (IsInactive(player, item.Id)) continue;
                        if (idx >= prev.Length || prev[idx].Id != item.Id || !ReferenceEquals(prev[idx].Item, item.Item))
                        { same = false; break; }
                        idx++;
                    }
                    if (!same) break;
                }
                if (same && idx == prev.Length)
                {
                    state.CachedItemChanges = itemChanges;
                    state.CachedStatSources = statSources;
                    return state.CachedGrant;
                }
            }
            var active = new List<(uint Id, Item Item)>();
            Grant? grant = null;
            foreach (byte row in ItemModStats.EquipmentRows)
            foreach (var item in items.Items(row))
            {
                if (IsInactive(player, item.Id)) continue;
                active.Add((item.Id, item.Item));
                foreach (var mod in item.Item.Mods)
                {
                    foreach (int levelRow in catalog.Mods.ByHash(mod.Hash)?.GrantedEffectLevels ?? [])
                        if (skills.EffectsPerLevel(levelRow) is { } level && skills.EffectId(level.Effect) == "TriggeredSummonLesserShrine"
                            && (grant is null || level.Level > grant.Level))
                            grant = new($"{item.Id}/{mod.Hash}/{levelRow}", level.Effect, level.Level);
                }
            }
            if (passivesCount + ascendancyCount + descendancyCount > 0)
            {
                ushort[] nodes = [.. player.Character.Passives, .. player.Character.MainAscendancy.Allocated, .. player.Character.DescendancyNodes];
                foreach (var passive in PassiveSkillGrants(player, nodes))
                    if (passive.EffectId == "TriggeredSummonLesserShrine" && (grant is null || passive.Level > grant.Level))
                        grant = new($"passive/{passive.Node}/{passive.Effect}/{passive.Level}", passive.Effect, passive.Level);
            }
            state.CachedCatalog = catalog;
            state.CachedSkills = skills;
            state.CachedItemChanges = itemChanges;
            state.CachedStatSources = statSources;
            state.CachedHardMode = hardMode;
            state.CachedPassivesCount = passivesCount;
            state.CachedAscendancyCount = ascendancyCount;
            state.CachedDescendancyCount = descendancyCount;
            state.CachedNodeHash = nodeHash;
            state.CachedActiveItems = [.. active];
            state.CachedGrant = grant;
            return grant;
        }
    }

    static double Cooldown(Player player, Grant? grant)
    {
        if (grant is null) return 0;
        var stats = PlayerStatValues(player);
        int recovery = Stat.VirtualCooldownSpeedPlusPct is var key ? stats.GetValueOrDefault(key) : 0;
        double rate = Math.Max(0, 1 + recovery / 100.0)
            * Math.Max(0, 1 + (MapModsOf(player)?.Get(Stat.MapPlayerCooldownSpeedPlusPctFinal) ?? 0) / 100.0);
        return rate > 0 ? SkillsFor(player).CooldownMs(grant.Effect, grant.Level) / 1000.0 / rate : double.PositiveInfinity;
    }

    static void Observe(State state, Player player, Grant? grant, double cooldown)
    {
        double now = AreaTime(player);
        if (state.Clock is { } old && !ReferenceEquals(old, player.Clock)) state.Trigger.Rebase(old.Elapsed.TotalSeconds, now);
        state.Clock = player.Clock;
        string source = grant?.Source ?? "";
        if (state.Trigger.Source != source) state.ActiveRequest = null;
        state.Trigger.Observe(source, now, cooldown);
    }

    public static void OnKill(KillContext kill)
    {
        if (!kill.PlayerKill || kill.Player.PlayerLife == 0) return;
        var player = kill.Player;
        var state = States.GetOrCreateValue(ItemsOf(player));
        var grant = Equipped(player, state);
        double cooldown = Cooldown(player, grant);
        lock (state)
        {
            Observe(state, player, grant, cooldown);
            if (grant is null || !state.Trigger.Ready) return;
        }
        var clock = player.Clock;
        var skills = SkillsFor(player);
        var stats = skills.EffectStats(grant.Effect, grant.Level).ToDictionary(s => s.Item1, s => s.Item2);
        var playerStats = PlayerStatValues(player);
        int Own(uint key) => stats.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            name => playerStats.GetValueOrDefault(name), Own);
        var choices = ShrineCatalog.All.Where(s => s.Lesser && !s.PvPOnly).ToArray();
        if (seconds <= 0 || choices.Length == 0) return;
        bool pausesCooldown = skills.CooldownPausesWhileActive(grant.Effect);
        lock (state)
        {
            double now = AreaTime(player);
            if (!ReferenceEquals(state.Clock, clock) || !ReferenceEquals(player.Clock, clock)
                || state.Trigger.Source != grant.Source || !state.Trigger.TryUse(now, cooldown)) return;
            // The tick publishes this request through the same instance gate as generated shrines and claims.
            var request = new Request(kill.At, seconds, choices[AreaRng(player).Next(choices.Length)].Id, clock);
            if (pausesCooldown)
            {
                state.ActiveRequest = request;
                state.Trigger.SetActiveUntil(now + seconds);
            }
            Pending.GetOrCreateValue(player).Add(request);
        }
    }

    public static void LeaveArea(Player player)
    {
        if (!States.TryGetValue(ItemsOf(player), out var state))
        {
            Pending.Remove(player);
            return;
        }
        lock (state)
        {
            if (!Pending.TryGetValue(player, out var pending)) return;
            bool clearedActive = false;
            for (int i = 0; i < pending.Count; i++)
                if (ReferenceEquals(pending[i], state.ActiveRequest)) { clearedActive = true; break; }
            pending.Clear();
            Pending.Remove(player);
            if (clearedActive)
            {
                double now = AreaTime(player);
                if (state.Clock is { } old && !ReferenceEquals(old, player.Clock))
                    state.Trigger.Rebase(old.Elapsed.TotalSeconds, now);
                state.Clock = player.Clock;
                state.ActiveRequest = null;
                state.Trigger.SetActiveUntil(now);
            }
        }
    }

    public static async Task Tick(Player player)
    {
        Request[] requests;
        var state = States.GetOrCreateValue(ItemsOf(player));
        var grant = Equipped(player, state);
        if (grant is null && state.Trigger.Source.Length == 0 && !Pending.TryGetValue(player, out _)) return;
        double cooldown = Cooldown(player, grant);
        lock (state)
        {
            Observe(state, player, grant, cooldown);
            if (!Pending.TryGetValue(player, out var pending) || pending.Count == 0) return;
            requests = [.. pending];
            pending.Clear();
        }
        foreach (var request in requests)
        {
            void SetActiveUntil(double until)
            {
                lock (state)
                {
                    if (!ReferenceEquals(state.ActiveRequest, request) || state.Clock is not { } current) return;
                    if (!ReferenceEquals(current, request.Clock))
                        until += current.Elapsed.TotalSeconds - request.Clock.Elapsed.TotalSeconds;
                    state.Trigger.SetActiveUntil(until);
                }
            }

            if (!await ShrineManager.SpawnLesser(player, request.At, request.Seconds, request.Type, SetActiveUntil))
                SetActiveUntil(AreaTime(player));
        }
    }
}
