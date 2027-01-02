using GameServer.Core.Protocol.Instance;

// What the official servers send when a buff, an aura or a flask changes what a skill costs or how fast it swings: one S->C
// 0x1b4 per affected skill, carrying only that skill's changed stats (11-skills.md 3.1). Ours resent the whole skill list
// (0x2bc, about 32 KB) at every such change.
//
// The gate below compares what PlayerSkills produced (the stat lists its stat graph built) against what was last sent
// (SentSkillList.Skills, which keeps those lists by reference): it reads no stat sheet and computes no stat itself. It
// answers null whenever the whole list must go out, and the caller then runs the unchanged whole-list path.
public static partial class Game
{
    /// <summary>
    /// The changed skill stats as per-skill 0x1b4 records (empty: the client is already up to date), or null when the
    /// whole list has to go out. A record goes out only when all of these hold; each other case is null:
    /// (1) something was sent before; (2) the skill id set equals the one last sent; (3) every skill's record shape is
    /// unchanged; (4) the mine-detonation flag is unchanged; (5) no guard skill is held; (6) only stat values changed
    /// (a stat leaving a skill's set is cleared to 0 in 0x1b4); (7) Momentum is
    /// not deferring. The caller records what it sends with <see cref="RecordSkillDeltas"/> once it has the records.
    /// </summary>
    static byte[][]? SkillStatDeltasAtGate(Player player, IReadOnlyList<GrantedSkill> skills, out bool detonate)
    {
        detonate = false;
        if (!SentSkillLists.TryGetValue(player, out var sent)) return null;                 // 1
        if (TriggeredGuards.TryGetValue(player, out var heldGuard) && !heldGuard.Ended) return null; // 5
        detonate = CanDetonateMines(player);
        List<byte[]>? records = null;
        lock (sent)
        {
            if (sent.Skills is not { } last || sent.Detonate != detonate) return null;        // 1, 4
            if (ReferenceEquals(last, skills)) return [];                                     // the same lists: nothing changed
            if (last.Count != skills.Count) return null;                                      // 2
            for (int i = 0; i < skills.Count; i++)
            {
                var before = last[i];
                var now = skills[i];
                if (before.Id != now.Id) return null;                                         // 2 (and an order we do not match)
                if (!SameSkillShape(before, now)) return null;                                // 3
                for (int set = 0; set <= now.ExtraStatSets.Count; set++)
                {
                    var was = set == 0 ? before.Stats : before.ExtraStatSets[set - 1].Stats;
                    var then = set == 0 ? now.Stats : now.ExtraStatSets[set - 1].Stats;
                    if (ReferenceEquals(was, then)) continue;
                    var changed = ChangedStatPairs(was, then);                                // 6
                    if (changed is null) continue;
                    // Native 0x141eeddd0 caches the selected soul multiplier (19748/19749, picked by 15801) at
                    // skill+0xf0; forcing 0x20 updates 0x141eeef80 / the tooltip counter, while VaalSoulInput also
                    // projects 14270 = 1 when mult <= -100 to clear the separate [Not enough souls] check (#2792).
                    if (set == 0 && now.VaalResourcesEnabled && HasVaalSoulMultiplierChange(then, changed)) return null;
                    (records ??= []).Add(InstanceEntities.SkillStatsUpdate(player.Id, now.Id, (byte)set, changed));
                }
            }
        }
        if (records is null) return [];
        if (DeferMomentumChannelSkills(player)) return null;                                 // 7
        return [.. records];
    }

    /// <summary>Records that the client now has these skills (and the detonation flag) after the deltas were built. The
    /// list is kept by reference, as the whole-list path keeps it; the whole-list bytes are no longer what the client
    /// has, so they are dropped.</summary>
    static void RecordSkillDeltas(Player player, IReadOnlyList<GrantedSkill> skills, bool detonate)
    {
        var sent = SentSkillLists.GetOrCreateValue(player);
        lock (sent) (sent.Bytes, sent.Skills, sent.Detonate) = (null, skills, detonate);
    }

    // Everything a skill record carries except its stat lists (InstanceEntities WriteSkillRecord): what a 0x1b4 cannot say.
    static bool SameSkillShape(GrantedSkill a, GrantedSkill b)
    {
        if (a.Id != b.Id || a.EffectsPerLevelRow != b.EffectsPerLevelRow || a.StatSetsPerLevelRow != b.StatSetsPerLevelRow
            || a.CooldownMs != b.CooldownMs || a.CooldownBypassType != b.CooldownBypassType
            || a.VaalResourcesEnabled != b.VaalResourcesEnabled || a.Parent != b.Parent
            || a.ExtraStatSets.Count != b.ExtraStatSets.Count || a.Supports.Count != b.Supports.Count) return false;
        for (int i = 0; i < a.ExtraStatSets.Count; i++)
            if (a.ExtraStatSets[i].Row != b.ExtraStatSets[i].Row) return false;
        if (ReferenceEquals(a.Supports, b.Supports)) return true;
        for (int i = 0; i < a.Supports.Count; i++)
        {
            var x = a.Supports[i];
            var y = b.Supports[i];
            if (x.EffectsPerLevelRow != y.EffectsPerLevelRow || x.StatSetsPerLevelRow != y.StatSetsPerLevelRow
                || x.Source != y.Source || !x.ExtraStatSets.SequenceEqual(y.ExtraStatSets)) return false;
        }
        return true;
    }

    static bool HasVaalSoulMultiplierChange(IReadOnlyList<(uint Key, int Value)>? stats,
        List<(uint Stat, int Value)> changed)
    {
        bool nonAuraChanged = false, auraChanged = false;
        for (int i = 0; i < changed.Count; i++)
        {
            uint stat = changed[i].Stat;
            if (stat == VaalSoulCost.Aura) return true;
            if (stat == VaalSoulCost.NonAuraMultiplier) nonAuraChanged = true;
            else if (stat == VaalSoulCost.AuraMultiplier) auraChanged = true;
        }
        if (!nonAuraChanged && !auraChanged) return false;
        if (nonAuraChanged && auraChanged) return true;
        bool aura = false;
        if (stats is OverlaySkillStats ov)
            aura = ov.TryGetEffective(VaalSoulCost.Aura, out int v) && v != 0;
        else if (stats is not null)
            for (int i = 0; i < stats.Count; i++)
                if (stats[i].Key == VaalSoulCost.Aura) { aura = stats[i].Value != 0; break; }
        return aura ? auraChanged : nonAuraChanged;
    }

    // The pairs of one stat list whose value changed, ordered by key (null: none). A stat that left the list is cleared
    // to 0 in the 0x1b4 update (matching retail servers, where client 0x1424d65c0 overwrites the key's value in place).
    static List<(uint Stat, int Value)>? ChangedStatPairs(IReadOnlyList<(uint Key, int Value)>? before,
        IReadOnlyList<(uint Key, int Value)>? now)
    {
        if (before is OverlaySkillStats prev && now is OverlaySkillStats cur)
            return ChangedOverlayStatPairs(prev, cur);
        List<(uint Stat, int Value)>? changed = null;
        var was = before ?? [];
        var then = now ?? [];
        bool aligned = was.Count == then.Count;
        for (int i = 0; aligned && i < was.Count; i++) aligned = was[i].Key == then[i].Key;
        if (aligned)
        {
            for (int i = 0; i < then.Count; i++)
                if (was[i].Value != then[i].Value) (changed ??= []).Add((then[i].Key, then[i].Value));
            changed?.Sort((x, y) => x.Stat.CompareTo(y.Stat));
            return changed;
        }
        if (IsStrictlyAscending(was) && IsStrictlyAscending(then))
        {
            int i = 0, j = 0;
            while (i < was.Count && j < then.Count)
            {
                var (wk, wv) = was[i];
                var (tk, tv) = then[j];
                if (wk == tk)
                {
                    if (wv != tv) (changed ??= []).Add((tk, tv));
                    i++;
                    j++;
                }
                else if (wk < tk)
                {
                    if (wv != 0) (changed ??= []).Add((wk, 0));
                    i++;
                }
                else
                {
                    (changed ??= []).Add((tk, tv));
                    j++;
                }
            }
            for (; i < was.Count; i++)
                if (was[i].Value != 0) (changed ??= []).Add((was[i].Key, 0));
            for (; j < then.Count; j++)
                (changed ??= []).Add((then[j].Key, then[j].Value));
            return changed;
        }
        var old = new Dictionary<uint, int>(was.Count);
        foreach (var (key, value) in was) old[key] = value;
        var keys = new HashSet<uint>(then.Count);
        foreach (var (key, value) in then)
        {
            keys.Add(key);
            if (!old.TryGetValue(key, out int had) || had != value) (changed ??= []).Add((key, value));
        }
        foreach (var (key, had) in old)
            if (!keys.Contains(key) && had != 0) (changed ??= []).Add((key, 0));
        changed?.Sort((x, y) => x.Stat.CompareTo(y.Stat));
        return changed;
    }

    static List<(uint Stat, int Value)>? ChangedOverlayStatPairs(OverlaySkillStats prev, OverlaySkillStats cur)
    {
        List<(uint Stat, int Value)>? changed = null;
        bool sameOverlay = ReferenceEquals(prev.Overlay, cur.Overlay);
        bool sameBase = ReferenceEquals(prev.Base.Map, cur.Base.Map);
        if (sameOverlay && sameBase) return null;
        if (sameOverlay)
        {
            var overlay = cur.Overlay;
            if (ReferenceEquals(cur.Base.PrevMap, prev.Base.Map) && cur.Base.ChangedKeys is { } keys)
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    uint k = keys[i];
                    if (overlay.ContainsLocal(k)) continue;
                    bool had = prev.Base.Map.TryGetValue(k, out int oldVal);
                    bool has = cur.Base.Map.TryGetValue(k, out int newVal);
                    if (has) { if (!had || oldVal != newVal) (changed ??= []).Add((k, newVal)); }
                    else if (had && oldVal != 0) (changed ??= []).Add((k, 0));
                }
                changed?.Sort((x, y) => x.Stat.CompareTo(y.Stat));
                return changed;
            }
            var curPairs = cur.Base.Pairs;
            for (int i = 0; i < curPairs.Length; i++)
            {
                var (k, newVal) = curPairs[i];
                if (overlay.ContainsLocal(k)) continue;
                if (!prev.Base.Map.TryGetValue(k, out int oldVal) || oldVal != newVal)
                    (changed ??= []).Add((k, newVal));
            }
            var prevPairs = prev.Base.Pairs;
            for (int i = 0; i < prevPairs.Length; i++)
            {
                var (k, oldVal) = prevPairs[i];
                if (oldVal == 0 || overlay.ContainsLocal(k) || cur.Base.Map.ContainsKey(k)) continue;
                (changed ??= []).Add((k, 0));
            }
            changed?.Sort((x, y) => x.Stat.CompareTo(y.Stat));
            return changed;
        }
        // Different overlays (this skill was recomputed): check only candidate keys (changed base keys + both overlays).
        if (sameBase || (ReferenceEquals(cur.Base.PrevMap, prev.Base.Map) && cur.Base.ChangedKeys is not null))
        {
            var seen = new HashSet<uint>(prev.Overlay.Written.Count + cur.Overlay.Written.Count + 16);
            void Check(uint k)
            {
                if (!seen.Add(k)) return;
                bool had = prev.TryGetEffective(k, out int oldVal);
                bool has = cur.TryGetEffective(k, out int newVal);
                if (has) { if (!had || oldVal != newVal) (changed ??= []).Add((k, newVal)); }
                else if (had && oldVal != 0) (changed ??= []).Add((k, 0));
            }
            if (!sameBase && cur.Base.ChangedKeys is { } baseKeys)
                for (int i = 0; i < baseKeys.Length; i++) Check(baseKeys[i]);
            var po = prev.Overlay.WrittenOrder;
            for (int i = 0; i < po.Length; i++) Check(po[i].Key);
            if (prev.Overlay.Removed is { Count: > 0 } prem) foreach (uint k in prem) Check(k);
            var co = cur.Overlay.WrittenOrder;
            for (int i = 0; i < co.Length; i++) Check(co[i].Key);
            if (cur.Overlay.Removed is { Count: > 0 } crem) foreach (uint k in crem) Check(k);
            changed?.Sort((x, y) => x.Stat.CompareTo(y.Stat));
            return changed;
        }
        // General fallback (multi-tick jump + recomputed overlay): scan both base maps and both overlays without extra dict copies.
        var checkedKeys = new HashSet<uint>(cur.Base.Pairs.Length + cur.Overlay.WrittenOrder.Length);
        void CheckGeneral(uint k)
        {
            if (!checkedKeys.Add(k)) return;
            bool had = prev.TryGetEffective(k, out int oldVal);
            bool has = cur.TryGetEffective(k, out int newVal);
            if (has) { if (!had || oldVal != newVal) (changed ??= []).Add((k, newVal)); }
            else if (had && oldVal != 0) (changed ??= []).Add((k, 0));
        }
        var cp = cur.Base.Pairs;
        for (int i = 0; i < cp.Length; i++) CheckGeneral(cp[i].Key);
        var cw = cur.Overlay.WrittenOrder;
        for (int i = 0; i < cw.Length; i++) CheckGeneral(cw[i].Key);
        var pp = prev.Base.Pairs;
        for (int i = 0; i < pp.Length; i++) CheckGeneral(pp[i].Key);
        var pw = prev.Overlay.WrittenOrder;
        for (int i = 0; i < pw.Length; i++) CheckGeneral(pw[i].Key);
        changed?.Sort((x, y) => x.Stat.CompareTo(y.Stat));
        return changed;
    }

    static bool IsStrictlyAscending(IReadOnlyList<(uint Key, int Value)> stats)
    {
        for (int i = 1; i < stats.Count; i++)
            if (stats[i].Key <= stats[i - 1].Key) return false;
        return true;
    }

    // The soul budgets alone, for a refresh that publishes the skills as 0x1b4 records: those carry no budget, and
    // VaalSoulChanges must be consumed exactly once per refresh because it records what was sent.
    public static byte[]? VaalSoulRecordAtGate(Player player)
    {
        var changes = VaalSoulChanges(player);
        return changes.Seeds.Length == 0 && changes.Updates.Length == 0 ? null
            : InstanceEntities.PlayerSkillsChange(player.Id, [], [], changes.Seeds, changes.Updates, CanDetonateMines(player));
    }
}
