using GameServer.Core.Protocol.Instance;

/// <summary>
/// Per-instance coordinator for S→C <c>0x00df</c> (<see cref="InstanceEnvironments"/>) area environment overrides.
/// Because <c>0x00df</c> replaces the client's entire override list on every packet, independent league encounters
/// (<c>"delirium"</c>, <c>"breach"</c>, <c>"ritual"</c>, <c>"legion"</c>) register and clear their own keyed layers
/// here so one encounter finishing never wipes another active encounter's environment (e.g. Breach or Ritual ending
/// never clears Delirium's <c>LeagueAfflictionEncounter</c> fog).
/// </summary>
public static class AreaEnvironments
{
    sealed class EnvironmentStack
    {
        public readonly object Gate = new();
        public readonly List<(string Key, (ushort Row, byte Slot, float Seconds)[] Entries)> Layers = [];
    }

    static readonly RuleTable<InstanceState, EnvironmentStack> Stacks = new();
    static readonly RuleTable<Player, (ushort Row, byte Slot)[]> EntryOverrideRows = new();

    static (ushort Row, byte Slot, float Seconds)[] WithSlotZero(IReadOnlyList<(ushort Row, float Seconds)> entries)
    {
        var result = new (ushort Row, byte Slot, float Seconds)[entries.Count];
        for (int i = 0; i < entries.Count; i++)
            result[i] = (entries[i].Row, 0, entries[i].Seconds);
        return result;
    }

    /// <summary>Updates <paramref name="key"/> in the instance's environment stack without broadcasting (used on
    /// entry/hot-reload before <see cref="Sync"/>).</summary>
    public static void EnsureState(Player player, string key, params (ushort Row, float Seconds)[] entries) =>
        EnsureState(player, key, (IReadOnlyList<(ushort Row, byte Slot, float Seconds)>)WithSlotZero(entries));

    /// <summary>Updates <paramref name="key"/> in the instance's environment stack with explicit slots without
    /// broadcasting (used on entry/hot-reload before <see cref="Sync"/>).</summary>
    public static void EnsureState(Player player, string key,
        IReadOnlyList<(ushort Row, byte Slot, float Seconds)> entries)
    {
        if (player.Instance is not { } instance) return;
        var stack = Stacks.GetOrCreateValue(instance);
        lock (stack.Gate) SetLocked(stack, key, entries);
    }

    /// <summary>Sets a single environment override for <paramref name="key"/> and broadcasts the combined <c>0x00df</c>
    /// packet to all active players in the instance.</summary>
    public static Task Set(Player player, string key, ushort environmentRow, float transitionSeconds, string? log = null) =>
        Update(player, key, [(environmentRow, (byte)0, transitionSeconds)], null, log);

    /// <summary>Sets a single environment override on <paramref name="slot"/> for <paramref name="key"/> and broadcasts
    /// the combined <c>0x00df</c> packet to all active players in the instance.</summary>
    public static Task Set(Player player, string key, ushort environmentRow, byte slot, float transitionSeconds,
        string? log = null) =>
        Update(player, key, [(environmentRow, slot, transitionSeconds)], null, log);

    /// <summary>Sets multiple environment overrides for <paramref name="key"/> and broadcasts the combined
    /// <c>0x00df</c> packet to all active players in the instance.</summary>
    public static Task SetMany(Player player, string key, IReadOnlyList<(ushort Row, float Seconds)> entries,
        string? log = null) =>
        Update(player, key, WithSlotZero(entries), null, log);

    /// <summary>Sets multiple slot-tagged environment overrides for <paramref name="key"/> and broadcasts the combined
    /// <c>0x00df</c> packet to all active players in the instance.</summary>
    public static Task SetMany(Player player, string key, IReadOnlyList<(ushort Row, byte Slot, float Seconds)> entries,
        string? log = null) =>
        Update(player, key, entries, null, log);

    /// <summary>Updates <paramref name="key"/>'s persistent active layers and broadcasts all active layers plus any
    /// one-shot <paramref name="fadeOut"/> entries (whose rows are not active in another layer).</summary>
    public static Task Update(Player player, string key, IReadOnlyList<(ushort Row, float Seconds)> active,
        IReadOnlyList<(ushort Row, float Seconds)>? fadeOut = null, string? log = null) =>
        Update(player, key, WithSlotZero(active), fadeOut is null ? null : WithSlotZero(fadeOut), log);

    /// <summary>Updates <paramref name="key"/>'s persistent slot-tagged active layers and broadcasts all active layers
    /// plus any one-shot <paramref name="fadeOut"/> entries not active in another layer.</summary>
    public static Task Update(Player player, string key, IReadOnlyList<(ushort Row, byte Slot, float Seconds)> active,
        IReadOnlyList<(ushort Row, byte Slot, float Seconds)>? fadeOut = null, string? log = null)
    {
        if (player.Instance is not { } instance) return Task.CompletedTask;
        byte[] packet;
        var stack = Stacks.GetOrCreateValue(instance);
        lock (stack.Gate)
        {
            SetLocked(stack, key, active);
            packet = BuildPacketLocked(stack, fadeOut);
        }
        return Broadcast(player, packet, log ?? $"0x00df area environments ({key})");
    }

    /// <summary>Removes <paramref name="key"/> from the instance's active environment stack and broadcasts the
    /// remaining active layers (optionally including a one-shot <paramref name="fadeOutSeconds"/> transition for the
    /// removed rows, falling back to <paramref name="fallbackRows"/> on slot 0 after a module reload).</summary>
    public static Task Clear(Player player, string key, float? fadeOutSeconds = null, string? log = null,
        IReadOnlyList<ushort>? fallbackRows = null) =>
        player.Instance is { } instance
            ? Clear(instance, key, fadeOutSeconds, log, fallbackRows, preferred: player)
            : Task.CompletedTask;

    /// <summary>Removes <paramref name="key"/> from the instance's active environment stack and broadcasts the
    /// remaining active layers (using slot-tagged <paramref name="fallbackEntries"/> after a reload).</summary>
    public static Task Clear(Player player, string key, float? fadeOutSeconds, string? log,
        IReadOnlyList<(ushort Row, byte Slot)>? fallbackEntries) =>
        player.Instance is { } instance
            ? Clear(instance, key, fadeOutSeconds, log, fallbackEntries, preferred: player)
            : Task.CompletedTask;

    /// <summary>Removes <paramref name="key"/> from <paramref name="instance"/>'s active environment stack and
    /// broadcasts to live players still in <paramref name="instance"/> (safe after caller leaves).</summary>
    public static Task Clear(InstanceState instance, string key, float? fadeOutSeconds = null, string? log = null,
        IReadOnlyList<ushort>? fallbackRows = null, Player? preferred = null)
    {
        (ushort Row, byte Slot)[]? entries = null;
        if (fallbackRows is { Count: > 0 })
        {
            entries = new (ushort Row, byte Slot)[fallbackRows.Count];
            for (int i = 0; i < fallbackRows.Count; i++) entries[i] = (fallbackRows[i], 0);
        }
        return Clear(instance, key, fadeOutSeconds, log, entries, preferred);
    }

    /// <summary>Removes <paramref name="key"/> from <paramref name="instance"/>'s active environment stack and
    /// broadcasts to live players in <paramref name="instance"/>, preserving explicit slots on fallback.</summary>
    public static Task Clear(InstanceState instance, string key, float? fadeOutSeconds, string? log,
        IReadOnlyList<(ushort Row, byte Slot)>? fallbackEntries, Player? preferred = null)
    {
        byte[]? packet = null;
        var stack = Stacks.GetOrCreateValue(instance);
        lock (stack.Gate)
        {
            (ushort Row, byte Slot, float Seconds)[]? removed = null;
            for (int i = 0; i < stack.Layers.Count; i++)
            {
                if (!string.Equals(stack.Layers[i].Key, key, StringComparison.Ordinal)) continue;
                removed = stack.Layers[i].Entries;
                stack.Layers.RemoveAt(i);
                break;
            }
            (ushort Row, byte Slot, float Seconds)[]? fade = null;
            if (fadeOutSeconds is float fadeSecs)
            {
                if (removed is { Length: > 0 })
                    fade = removed.Select(e => (e.Row, e.Slot, fadeSecs)).ToArray();
                else if (fallbackEntries is { Count: > 0 })
                    fade = fallbackEntries.Where(e => e.Row != 0).Select(e => (e.Row, e.Slot, fadeSecs)).ToArray();
                if (fade is not { Length: > 0 }) return Task.CompletedTask;
            }
            packet = BuildPacketLocked(stack, fade);
        }
        return Broadcast(instance, packet, log ?? $"0x00df clear area environment ({key})", preferred);
    }

    /// <summary>Sends the combined active environment stack (when non-empty) to a single entering player.</summary>
    public static Task Sync(Player player, string? log = null)
    {
        if (player.Instance is not { } instance) return Task.CompletedTask;
        byte[]? packet = null;
        if (Stacks.TryGetValue(instance, out var stack))
        {
            lock (stack.Gate)
            {
                if (HasActiveLocked(stack))
                    packet = BuildPacketLocked(stack, null);
            }
        }
        if (packet is null) return Task.CompletedTask;
        EntryOverrideRows.Remove(player);
        return Program.Send(player, packet, log ?? "0x00df sync area environments");
    }

    /// <summary>Sends one atomic <c>0x00df</c> packet to a single entering player combining all currently active layers
    /// with <paramref name="fadeOutSeconds"/> clears for any row in <paramref name="fadeOutRows"/> embedded in this
    /// player's <c>0x001d</c> snapshot before being cleared from the instance (preserving each entry's slot).</summary>
    public static Task SyncWithFadeOut(Player player, IReadOnlyList<ushort> fadeOutRows, float fadeOutSeconds,
        string? log = null)
    {
        List<(ushort Row, byte Slot)>? entries = null;
        if (fadeOutRows is { Count: > 0 }
            && EntryOverrideRows.TryGetValue(player, out var entryPairs) && entryPairs.Length > 0)
        {
            for (int i = 0; i < fadeOutRows.Count; i++)
            {
                ushort row = fadeOutRows[i];
                if (row == 0) continue;
                for (int j = 0; j < entryPairs.Length; j++)
                    if (entryPairs[j].Row == row)
                        (entries ??= []).Add(entryPairs[j]);
            }
        }
        return SyncWithFadeOut(player, (IReadOnlyList<(ushort Row, byte Slot)>)(entries ?? []), fadeOutSeconds, log);
    }

    /// <summary>Sends one atomic <c>0x00df</c> packet to a single entering player combining all currently active layers
    /// with <paramref name="fadeOutSeconds"/> clears for any <c>(Row, Slot)</c> in <paramref name="fadeOutEntries"/>
    /// that was embedded into this player's <c>0x001d</c> snapshot before being cleared from the instance.</summary>
    public static Task SyncWithFadeOut(Player player, IReadOnlyList<(ushort Row, byte Slot)> fadeOutEntries,
        float fadeOutSeconds, string? log = null)
    {
        if (player.Instance is not { } instance) return Task.CompletedTask;
        EntryOverrideRows.TryGetValue(player, out var entryPairs);
        bool hasStack = Stacks.TryGetValue(instance, out var stack);
        if (entryPairs is not { Length: > 0 } && !hasStack) return Task.CompletedTask;
        byte[]? packet = null;
        if (hasStack)
        {
            lock (stack!.Gate)
            {
                List<(ushort Row, byte Slot, float Seconds)>? stale = null;
                if (entryPairs is { Length: > 0 } && fadeOutEntries is { Count: > 0 })
                {
                    for (int i = 0; i < fadeOutEntries.Count; i++)
                    {
                        var (row, slot) = fadeOutEntries[i];
                        if (row == 0 || Array.IndexOf(entryPairs, (row, slot)) < 0
                            || HasActiveEntryLocked(stack, row, slot)) continue;
                        (stale ??= []).Add((row, slot, fadeOutSeconds));
                    }
                }
                if (stale is { Count: > 0 })
                    packet = BuildPacketLocked(stack, stale);
                else if (HasActiveLocked(stack))
                    packet = BuildPacketLocked(stack, null);
            }
        }
        else if (entryPairs is { Length: > 0 } && fadeOutEntries is { Count: > 0 })
        {
            List<(ushort Row, byte Slot, double Seconds)>? stale = null;
            HashSet<(ushort Row, byte Slot)>? seen = null;
            for (int i = 0; i < fadeOutEntries.Count; i++)
            {
                var pair = fadeOutEntries[i];
                if (pair.Row == 0 || Array.IndexOf(entryPairs, pair) < 0 || !(seen ??= []).Add(pair)) continue;
                (stale ??= []).Add((pair.Row, pair.Slot, fadeOutSeconds));
                if (stale.Count == byte.MaxValue) break;
            }
            if (stale is { Count: > 0 })
                packet = InstanceEnvironments.Data(stale);
        }
        if (packet is null) return Task.CompletedTask;
        EntryOverrideRows.Remove(player);
        return Program.Send(player, packet, log ?? "0x00df sync area environments");
    }

    /// <summary>Snapshots active environment overrides for S→C <c>0x001d</c> (<see cref="AreaInstance.EnvironmentOverrides"/>)
    /// so active overrides (e.g. Delirium fog, Breach, Ritual) survive area re-entry and party join.</summary>
    public static IReadOnlyList<(ushort Row, byte Slot, float Seconds)> SnapshotOverrides(Player player)
    {
        if (player.Instance is not { } instance || !Stacks.TryGetValue(instance, out var stack))
        {
            EntryOverrideRows.Remove(player);
            return [];
        }
        lock (stack.Gate)
        {
            if (!HasActiveLocked(stack))
            {
                EntryOverrideRows.Remove(player);
                return [];
            }
            var result = new List<(ushort Row, byte Slot, float Seconds)>();
            var activeKeys = new HashSet<(ushort Row, byte Slot)>();
            for (int i = 0; i < stack.Layers.Count; i++)
            {
                foreach (var (row, slot, seconds) in stack.Layers[i].Entries)
                {
                    if (row == 0 || !activeKeys.Add((row, slot))) continue;
                    result.Add((row, slot, seconds));
                    if (result.Count == byte.MaxValue) break;
                }
                if (result.Count == byte.MaxValue) break;
            }
            if (result.Count > 0) EntryOverrideRows.AddOrUpdate(player, result.Select(e => (e.Row, e.Slot)).ToArray());
            else EntryOverrideRows.Remove(player);
            return result;
        }
    }

    /// <summary>Builds the combined <c>0x00df</c> packet for the instance's currently active layers.</summary>
    public static byte[] BuildPacket(Player player)
    {
        if (player.Instance is not { } instance || !Stacks.TryGetValue(instance, out var stack))
            return InstanceEnvironments.Data();
        lock (stack.Gate) return BuildPacketLocked(stack, null);
    }

    static bool HasActiveLocked(EnvironmentStack stack)
    {
        for (int i = 0; i < stack.Layers.Count; i++)
            if (stack.Layers[i].Entries.Length > 0) return true;
        return false;
    }

    static bool HasActiveEntryLocked(EnvironmentStack stack, ushort row, byte slot)
    {
        for (int i = 0; i < stack.Layers.Count; i++)
            foreach (var entry in stack.Layers[i].Entries)
                if (entry.Row == row && entry.Slot == slot) return true;
        return false;
    }

    static void SetLocked(EnvironmentStack stack, string key,
        IReadOnlyList<(ushort Row, byte Slot, float Seconds)> entries)
    {
        var copy = entries.Where(e => e.Row != 0).ToArray();
        for (int i = 0; i < stack.Layers.Count; i++)
        {
            if (!string.Equals(stack.Layers[i].Key, key, StringComparison.Ordinal)) continue;
            if (copy.Length == 0) stack.Layers.RemoveAt(i);
            else stack.Layers[i] = (key, copy);
            return;
        }
        if (copy.Length > 0) stack.Layers.Add((key, copy));
    }

    static byte[] BuildPacketLocked(EnvironmentStack stack,
        IReadOnlyList<(ushort Row, byte Slot, float Seconds)>? fadeOut)
    {
        var combined = new List<(ushort Row, byte Slot, double Seconds)>();
        var activeKeys = new HashSet<(ushort Row, byte Slot)>();
        for (int i = 0; i < stack.Layers.Count; i++)
        {
            foreach (var (row, slot, seconds) in stack.Layers[i].Entries)
            {
                if (row == 0 || !activeKeys.Add((row, slot))) continue;
                combined.Add((row, slot, seconds));
            }
        }
        if (fadeOut is { Count: > 0 })
        {
            foreach (var (row, slot, seconds) in fadeOut)
            {
                if (row == 0 || !activeKeys.Add((row, slot))) continue;
                combined.Add((row, slot, seconds));
            }
        }
        if (combined.Count > byte.MaxValue) combined.RemoveRange(byte.MaxValue, combined.Count - byte.MaxValue);
        return InstanceEnvironments.Data(combined);
    }

    static Task Broadcast(Player player, byte[] packet, string log) =>
        player.Instance is { } instance
            ? Broadcast(instance, packet, log, preferred: player)
            : BroadcastToMembers(Current(player) ? [player] : [], packet, log);

    static Task Broadcast(InstanceState instance, byte[] packet, string log, Player? preferred = null) =>
        BroadcastToMembers(Clients(instance, preferred), packet, log);

    static async Task BroadcastToMembers(List<Player> members, byte[] packet, string log)
    {
        for (int i = 0; i < members.Count; i++)
        {
            var peer = members[i];
            EntryOverrideRows.Remove(peer);
            try { await Program.Send(peer, (byte[])packet.Clone(), i == 0 ? log : null); }
            catch (Exception ex) when (IsOutputFailure(peer, ex)) { }
        }
    }

    static bool IsOutputFailure(Player peer, Exception ex) =>
        ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
        || ((ex is OperationCanceledException or InvalidOperationException) && Program.OutputEnded(peer));

    static bool Current(Player player) => player.Connection.PlayerSent && !player.LeavingArea && !player.Closed;

    static List<Player> Clients(InstanceState instance, Player? preferred = null)
    {
        var members = new List<Player>();
        if (preferred is not null && Current(preferred) && ReferenceEquals(preferred.Instance, instance))
            members.Add(preferred);
        foreach (var p in instance.PlayersExcept(preferred?.Id ?? 0))
            if (Current(p) && ReferenceEquals(p.Instance, instance) && !members.Contains(p))
                members.Add(p);
        foreach (var p in Program.InGame.Keys)
            if (p.HasClient && Current(p) && ReferenceEquals(p.Instance, instance) && !members.Contains(p))
                members.Add(p);
        return members;
    }
}
