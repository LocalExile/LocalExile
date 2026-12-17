using static Game;

/// <summary>
/// A boss that dies into its next form (Quests' SecondForm: Merveil, Dominus, Avarius into Innocence). The new form
/// stands where the old one fell: for the change's length it cannot be hurt, and when the change is done the old form's
/// body leaves instead of lying under the new one.
/// </summary>
public static class BossForms
{
    internal const string MaelstromArea = "MapWorldsAtollUnique";
    internal const string MaelstromFirst = "Metadata/Monsters/seawitchillusion/MapBossMerveilMaelstrom";
    internal const string MaelstromSecond = "Metadata/Monsters/Seawitch/MapBossMerveilMaelstrom";

    internal const string PortArea = "MapWorldsPort";
    internal const string PortFirst = "Metadata/Monsters/MassSkeleton/MassSkeletonMapBoss";
    internal const string PortSecond = PortFirst + "2";
    internal const string PortThird = PortFirst + "3";
    internal const string PortFourth = PortFirst + "4";
    internal const string PortLast = PortFirst + "5";

    internal static bool IsPortShell(string? id) => id is PortFirst or PortSecond or PortThird or PortFourth;

    // Killed shells waiting for their successor to spawn. Tracking the transition instead of dead bodies keeps
    // a Twinned Port from completing in the gap after a corpse is removed early (shatter, devour, Void Sphere),
    // and keeps a stale dead shell after a hot reload from blocking completion forever.
    static readonly RuleTable<GameArea, HashSet<uint>> PendingPortShells = new();

    internal static void RecordPortShellKill(GameArea area, uint shellObjectId)
    {
        var pending = PendingPortShells.GetOrCreateValue(area);
        lock (pending) pending.Add(shellObjectId);
    }

    internal static void ClearPortShellKill(GameArea area, uint shellObjectId)
    {
        if (!PendingPortShells.TryGetValue(area, out var pending)) return;
        lock (pending)
        {
            pending.Remove(shellObjectId);
            if (pending.Count == 0) PendingPortShells.Remove(area);
        }
    }

    internal static bool PortShellRemaining(GameArea area)
    {
        foreach (var m in area.Monsters.Values)
            if (m.Hostile && !m.Dead && m.Life > 0 && IsPortShell(m.Variety?.Id)) return true;
        foreach (var m in area.DormantMonsters.Values)
            if (m.Hostile && !m.Dead && m.Life > 0 && IsPortShell(m.Variety?.Id)) return true;
        if (PendingPortShells.TryGetValue(area, out var pending))
            lock (pending) return pending.Count > 0;
        return false;
    }

    /// <summary>How long the change takes (seconds, fallback when a form has no emerged/transform clip length).</summary>
    public static double TransformSeconds = 2;

    /// <summary>How long Merveil, the Siren holds her <c>speech_intro</c> ("This is love's true face!") before acting.</summary>
    public const double MerveilIntroSeconds = 3.0;

    /// <summary>Client buff row for <c>cannot_be_damaged</c>, matching <c>CampaignBossHelpers</c> and Act 5–10 controllers.</summary>
    public const ushort CannotBeDamagedBuff = 350;

    /// <summary>Starts a boss's invulnerable intro hold immediately and schedules <see cref="FinishIntro"/> before any
    /// awaited packet send so disconnects or aborted sends can never leak <c>EntranceGrace</c> or
    /// <see cref="CannotBeDamagedBuff"/>.</summary>
    public static void BeginIntro(Player player, uint bossId, SpawnedMonster boss, double seconds)
    {
        boss.EntranceGrace = true;
        double now = AreaTime(player);
        boss.BusyUntil = Math.Max(boss.BusyUntil, now + seconds);
        // She stands for the intro: a walk already under way kept moving her while the client played speech_intro, and
        // the speech and scream read as a slide toward the player.
        var at = boss.Walk.Position(now);
        boss.Walk.Order(at.X, at.Y, now);
        boss.LastTarget = null;
        CampaignBossHelpers.SetInvulnerable(player, bossId, boss, true, CannotBeDamagedBuff);
        _ = FinishIntro(player, bossId, boss, seconds);
    }

    /// <summary>Holds a boss invulnerable during its intro animation (e.g. Merveil's <c>speech_intro</c>) on the area
    /// game clock so neither AI orders nor player attacks interrupt the intro.</summary>
    public static async Task FinishIntro(Player player, uint bossId, SpawnedMonster boss, double seconds)
    {
        var area = player.Area;
        var frames = player.Frames;
        double until = AreaTime(player) + seconds;
        try
        {
            while (true)
            {
                var active = frames.View ?? player;
                bool activeInArea = !active.Closed && !active.LeavingArea && ReferenceEquals(active.Area, area);
                if (!CurrentGameWork || !activeInArea || boss.Dead || boss.Life == 0) break;
                if (AreaTime(active) >= until && !active.Paused) break;
                await AreaWait(PlayerUpdateRole.MonsterAction, 50);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            boss.EntranceGrace = false;
            CampaignBossHelpers.ClearInvulnerableOnUnload(area, bossId, boss, CannotBeDamagedBuff);
            if (area.Monsters.TryGetValue(bossId, out var current) && ReferenceEquals(current, boss))
                current.EntranceGrace = false;
        }
    }

    /// <summary>Ends the change: the new form can be hurt, the old form's body leaves.</summary>
    public static Task Finish(Player player, uint beforeId, SpawnedMonster before, uint formedId, SpawnedMonster formed) =>
        Finish(player, beforeId, before, formedId, formed, transformSeconds: null);

    /// <summary>Ends the change after <paramref name="transformSeconds"/> (or <see cref="TransformSeconds"/> when null):
    /// the new form can be hurt, the old form's body leaves.</summary>
    public static async Task Finish(Player player, uint beforeId, SpawnedMonster before, uint formedId, SpawnedMonster formed,
        double? transformSeconds)
    {
        var area = player.Area;
        var frames = player.Frames;
        var world = player.Instance?.World;
        double until = AreaTime(player) + (transformSeconds ?? TransformSeconds);
        try
        {
            while (true)
            {
                var active = frames.View ?? player;
                bool activeInArea = !active.Closed && !active.LeavingArea && ReferenceEquals(active.Area, area);
                if (!CurrentGameWork || !activeInArea) break;
                if (AreaTime(active) >= until && !active.Paused) break;
                await AreaWait(PlayerUpdateRole.MonsterAction, 50);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            formed.EntranceGrace = false;
            CampaignBossHelpers.ClearInvulnerableOnUnload(area, formedId, formed, CannotBeDamagedBuff);
            if (area.Monsters.TryGetValue(formedId, out var current) && ReferenceEquals(current, formed))
                current.EntranceGrace = false;
        }
        if (!CurrentGameWork) return;
        if (beforeId == 0 || !area.Monsters.TryGetValue(beforeId, out var body) || !ReferenceEquals(body, before)) return;
        body.CorpseConsumed = true;
        area.Monsters.Remove(beforeId);
        world?.MonsterOrigins.TryRemove(beforeId, out _);
        player.ReleaseCorpseBody(beforeId, body);
        foreach (var peer in frames.Players()) peer.ReleaseCorpseBody(beforeId, body);
        var view = frames.View ?? player;
        if (view.Closed || view.LeavingArea || !ReferenceEquals(view.Area, area)) return;
        view.ReleaseCorpseBody(beforeId, body);
        await SendWorldRemoval(view, beforeId, $"0x02bd {before.Label}'s body leaves: its next form has taken shape");
    }
}
