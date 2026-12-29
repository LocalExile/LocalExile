using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using GameServer.Core;
using GameServer.Core.Protocol;

/// <summary>Captures bounded, redacted diagnostics, area, and environment snapshots for bug reports.</summary>
public static class BugReportDiagnostics
{
    public const int DefaultPacketTailLines = 96;

    /// <summary>Captures the runtime environment metadata (versions, OS, active mods).</summary>
    public static BugReportEnvironment CaptureEnvironment()
    {
        (string version, string commit) = ReadServerVersion();
        string clientVersion = ClientBuilds.Allowed.Count > 0
            ? ClientBuilds.Allowed[^1].Version
            : "unknown";
        string os = BugReportRedactor.RedactOs(RuntimeInformation.OSDescription, 128);

        List<string> activeMods = [];
        try
        {
            if (Program.ServerMods is { } modHost)
            {
                foreach (var mod in modHost.Mods())
                    if (mod.Error is null && !string.IsNullOrWhiteSpace(mod.Id))
                        activeMods.Add(mod.Id);
            }
        }
        catch (Exception)
        {
            // Mod host may be uninitialized in standalone tools or tests.
        }

        return new BugReportEnvironment(version, commit, clientVersion, os, activeMods);
    }

    /// <summary>Captures current area coordinates, seed, and metadata for <paramref name="player"/>.</summary>
    public static BugReportArea CaptureArea(Player player)
    {
        ArgumentNullException.ThrowIfNull(player);
        string areaId = player.Layout.Id;
        (string areaName, int tableLevel) = LookupWorldArea(areaId);
        int level = player.Instance?.Map is { Area.Level: > 0 } map ? map.Area.Level : tableLevel;
        var pos = player.Walk.Position(player.Clock.Elapsed.TotalSeconds);
        return new BugReportArea(areaId, areaName, level, player.Seed, pos.X, pos.Y);
    }

    /// <summary>Captures bounded, redacted packet history tail and server context trace.</summary>
    public static BugReportDiagnosticsData CaptureDiagnostics(
        Player player,
        BugReportOptions? options = null,
        string extraLogs = "")
    {
        ArgumentNullException.ThrowIfNull(player);
        var opts = options ?? new BugReportOptions();

        PacketHistory? history = ResolvePacketHistory(player);
        string packetText = FormatPacketHistory(history, opts.MaxPacketHistoryLength);
        string traceText = BuildServerTrace(player, opts.MaxServerTraceLength);
        string extraText = BugReportRedactor.Redact(extraLogs, opts.MaxExtraLogsLength, keepTail: true);

        return new BugReportDiagnosticsData(packetText, traceText, extraText);
    }

    /// <summary>Formats a redacted tail of <paramref name="history"/> capped to <paramref name="maxLength"/>.</summary>
    public static string FormatPacketHistory(
        PacketHistory? history,
        int maxLength = BugReportOptions.DefaultMaxPacketHistoryLength,
        int tailLines = DefaultPacketTailLines)
    {
        if (history is null || history.Count == 0) return "";
        var lines = history.Lines(Math.Clamp(tailLines, 1, PacketHistory.Capacity));
        if (lines.Count == 0) return "";
        string joined = string.Join('\n', lines);
        return BugReportRedactor.Redact(joined, maxLength, keepTail: true);
    }

    /// <summary>Builds a bounded, redacted server context/trace summary for <paramref name="player"/>.</summary>
    public static string BuildServerTrace(
        Player player,
        int maxLength = BugReportOptions.DefaultMaxServerTraceLength)
    {
        var sb = new StringBuilder(512);
        var area = CaptureArea(player);
        sb.Append(CultureInfo.InvariantCulture,
            $"area={area.WorldAreaId} ({area.WorldAreaName}) hash=0x{player.Layout.Hash:x4} " +
            $"level={area.AreaLevel} seed={area.Seed} pos=({area.X},{area.Y})\n");

        string league = string.IsNullOrWhiteSpace(player.Character.League) ? "Standard" : player.Character.League;
        sb.Append(CultureInfo.InvariantCulture,
            $"league={league} hc={player.Character.Hardcore} ssf={player.Character.Ssf} " +
            $"charLevel={player.Pools.Level} life={player.PlayerLife}/{player.Pools.Life} " +
            $"mana={player.Pools.Mana} es={player.Pools.EnergyShield}\n");

        int monsters = player.Area.Monsters.Count;
        int peers = player.Frames.Players().Count();
        sb.Append(CultureInfo.InvariantCulture,
            $"peers={peers} monsters={monsters} paused={player.Paused} " +
            $"leaving={player.LeavingArea} lockstep={player.Connection.LockstepClient} " +
            $"clock={player.Clock.Elapsed.TotalSeconds:F1}s\n");

        if (player.Connection.Session.Packets is { Count: > 0 } packets)
            sb.Append(CultureInfo.InvariantCulture, $"packetHistoryCount={packets.Count}\n");

        return BugReportRedactor.Redact(sb.ToString(), maxLength, keepTail: true);
    }

    static PacketHistory? ResolvePacketHistory(Player player)
    {
        var session = player.Connection.Session;
        if (session.Packets.Count > 0) return session.Packets;
        if (session.Ciphers is { } ciphers)
        {
            var mapped = Program.HistoryFor(ciphers);
            if (mapped.Count > 0) return mapped;
        }
        return session.Packets;
    }

    static (string Version, string Commit) ReadServerVersion()
    {
        var asm = typeof(BugReportDiagnostics).Assembly;
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string version = "0.1.0";
        string commit = Environment.GetEnvironmentVariable(BugReportOptions.ServerCommitEnvVar)?.Trim() ?? "";

        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            if (plus >= 0)
            {
                version = info[..plus];
                if (string.IsNullOrEmpty(commit) && plus + 1 < info.Length)
                    commit = info[(plus + 1)..];
            }
            else
            {
                version = info;
            }
        }
        else if (asm.GetName().Version is { } v)
        {
            version = $"{v.Major}.{v.Minor}.{v.Build}";
        }

        if (commit.Length > 12) commit = commit[..12];
        if (string.IsNullOrEmpty(commit)) commit = "unknown";
        return (version, commit);
    }

    static (string Name, int AreaLevel) LookupWorldArea(string areaId)
    {
        if (ClientTables.TableOrNull("WorldAreas") is { } rows)
        {
            foreach (var row in rows)
            {
                if (!string.Equals(row.Text("Id"), areaId, StringComparison.OrdinalIgnoreCase))
                    continue;
                string name = row.Text("Name") ?? areaId;
                int level = row.IntOrNull("AreaLevel") ?? 0;
                return (name, level);
            }
        }
        return (areaId, 0);
    }
}
