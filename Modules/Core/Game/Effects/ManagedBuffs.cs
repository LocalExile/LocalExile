public static partial class Game
{
    sealed class BuffOwner(string owner) : IDisposable
    {
        public void Dispose()
        {
            lock (ManagedOwners) ManagedOwners.Remove(owner);
            foreach (var (player, _) in TimedBuffs) RemoveManagedBuff(owner, player, null);
        }
    }

    static readonly Dictionary<string, BuffOwner> ManagedOwners = [];

    internal static bool ApplyManagedBuff(string owner, Player player, string id, double seconds,
        IReadOnlyDictionary<uint, int>? stats, ushort stacks, ushort skill)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (seconds <= 0 || !double.IsFinite(seconds) || seconds > float.MaxValue || stacks == 0
            || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || BuffRows.Of(BuffRows.Find(id)) is not { } row || row.Id != id) return false;
        lock (ManagedOwners)
            if (!ManagedOwners.ContainsKey(owner)) ManagedOwners.Add(owner, GameEventOwners.Own(owner, new BuffOwner(owner)));
        double now = AreaTime(player);
        var set = TimedBuffs.GetOrCreateValue(player);
        var values = row.GrantedStats.Distinct().ToDictionary(key => key, key => stats?.GetValueOrDefault(key) ?? 0);
        var origin = CombatSourceScope.Current;
        if (skill != 0 && origin.SkillId != skill)
            origin = SkillSource(player, skill, SupportedSkill(player, skill).Effect);
        bool refreshed;
        int activeStacks;
        List<TimedBuff>? removed = null;
        TimedBuff? gained = null;
        int limit = row.Limit > 0 ? Math.Min(row.Limit, 256) : 256;
        int count = Math.Min(stacks, limit);
        lock (set)
        {
            var active = set.ById.Values.Where(b => b.Owner == owner && b.Managed?.Row == row.Index)
                .OrderBy(b => b.AppliedOrder).ToList();
            activeStacks = active.Count(b => b.Until > now);
            refreshed = activeStacks > 0;
            int keep = row.Stacks ? limit - count : 0;
            foreach (var old in active)
            {
                if (old.Until > now)
                {
                    if (activeStacks <= keep) continue;
                    activeStacks--;
                }
                if (GameEvents.BuffRemoved.Any && (row.Stacks || old.Until <= now)) (removed ??= []).Add(old);
                set.ById.Remove(old.Spec.Id);
                player.Area.Buffs.Clear(player.Id, row.Index, player.Id, tag: old.Managed!.Tag);
            }
            // The wire key has no owner field. Allocate distinct tags even for two non-stacking owners.
            int next = row.Stacks ? 1 : 0;
            string prefix = $"managed/{Uri.EscapeDataString(owner)}/{row.Index}/";
            for (int i = 0; i < (row.Stacks ? count : 1); i++)
            {
                while (next <= ushort.MaxValue && player.Area.Buffs.Get(player.Id, row.Index, player.Id, tag: (ushort)next) is not null)
                    next++;
                if (next > ushort.MaxValue) break;
                ushort tag = (ushort)next++;
                string key = prefix + tag;
                var wire = BuffRows.Spec(row.Index, player.Id, values, seconds, tag) with
                {
                    SourceSkill = skill,
                    Visual = row.BuffVisualsKey is int visual and >= 0 and <= ushort.MaxValue ? (ushort)visual : null,
                    Stacks = row.Stacks ? null : (ushort)count,
                };
                gained = set.ById[key] = new()
                {
                    Spec = new(key, row.Index, [.. values.Select(p => (p.Key, p.Value))]),
                    Until = now + seconds, SentUntil = now + seconds, Effect = row.Stacks ? 1 : count,
                    Source = origin, Stacks = row.Stacks ? 1 : count, DurationMs = DurationMs(seconds),
                    AppliedOrder = ++set.NextOrder, Managed = wire, Owner = owner, CancelOnDeath = row.CancelOnDeath, BuffId = id,
                };
                activeStacks += gained.Stacks;
                player.Area.Buffs.Set(player.Id, wire);
            }
        }
        MarkPlayerStats(player, PlayerStatStep.Sources);
        if (removed is not null)
            foreach (var old in removed) ReportBuffEnd(player, old, old.Until <= now ? "expired" : "evicted");
        if (gained is not null && GameEvents.BuffApplied.Any)
            GameEvents.RunBuffApplied(new(player, owner, id, row.Index, activeStacks, gained.DurationMs, refreshed, origin, now));
        PresentIn(player, seconds);
        return true;
    }

    internal static bool RemoveManagedBuff(string owner, Player player, string? id)
    {
        if (!TimedBuffs.TryGetValue(player, out var set)) return false;
        TimedBuff[] remove;
        lock (set)
        {
            remove = set.ById.Values.Where(b => b.Owner == owner && (id is null || b.BuffId == id)).ToArray();
            if (remove.Length == 0) return false;
            foreach (var buff in remove)
            {
                set.ById.Remove(buff.Spec.Id);
                if (!player.Closed && !player.LeavingArea)
                    player.Area.Buffs.Clear(player.Id, buff.Spec.Row, player.Id, tag: buff.Managed!.Tag);
            }
        }
        MarkPlayerStats(player, PlayerStatStep.Sources);
        foreach (var buff in remove) ReportBuffEnd(player, buff, id is null ? "unload" : "removed");
        return true;
    }
}
