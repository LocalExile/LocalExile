using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Deepwater;

/// <summary>The run's lanterns: the Lantern object with its <c>DeepwaterLantern</c> light task, the ruleset's anchor
/// (0x2c9 mode 0) and counter (mode 2), and the placement the client asks for (0x2ca op 0).</summary>
internal static class DeepwaterLanterns
{
    /// <summary>How far the server's check may stray from the client's snap: the client puts a lantern exactly
    /// <see cref="DeepwaterConstants.BaseLanternPlacementRange"/> from an anchor, but moves a cell that is not walkable
    /// up to 9 cells (<c>0x141fc5800</c>'s ring search), and the server's estimate of the player trails the client's.</summary>
    const int Slack = 10;
    /// <summary>The client's reach from the player to the new lantern (<c>|P − player|² &lt; 10001</c>).</summary>
    const int PlayerReach = 100;
    /// <summary>How far behind the player (away from the cursor) a lantern may still go (<c>|P − player|² &lt; 901</c>).</summary>
    const int Behind = 30;
    /// <summary>A candidate at least 60 cells from the cursor is dropped (<c>d2 &lt; 3601</c>).</summary>
    const long CursorReach = 3601;

    static StateMachineData? States;

    public static void LoadGameData() => States = ObjectTypes.All().Where(t => t.Type == DeepwaterConstants.Lantern)
        .Select(t => ObjectTypes.StateMachine(t.Row, ObjectTypes.SharedStates())).FirstOrDefault();

    /// <summary>The run's lantern count: a Chart's or a Voyage's, a Voyage 40 more once the league's first Voyage is done
    /// (league quest flag 1893; G that this flag is the one, the wiki gives 65), plus ship upgrade row 0
    /// (<c>LQF 1829</c>, <c>map_deepwater_max_lanterns +1</c>).</summary>
    public static int Total(Player player, bool voyage)
    {
        int extra = DeepwaterUpgrades.ExtraLanterns(player);
        if (!voyage) return DeepwaterConstants.BaseLanternCount1x1 + extra;
        bool more;
        lock (player.Character.LeagueQuestFlags)
            more = player.Character.LeagueQuestFlags.Contains(DeepwaterConstants.VoyagesEnabledLeagueFlag);
        return DeepwaterConstants.BaseLanternCountVoyage + (more ? DeepwaterConstants.VoyagesEnabledExtraLanterns : 0) + extra;
    }

    const string TransferType = "Metadata/Terrain/Leagues/Deepwater/Objects/TransferLanternControlObject";

    // A diver can drown again just reaching a handoff left in the dark. Prefer the
    // first light (beside the return point) when the original spot is unsafe.
    // The caller holds run.Gate so the lights and the single offer stay in sync.
    static DeepwaterRun.LanternTransfer TransferAt(DeepwaterRun run, AreaLayout layout,
        uint id, (int X, int Y) departure, double now)
    {
        var at = layout.Near(departure);
        if (run.InLight(at, now)) return new(id, at.X, at.Y, null);
        foreach (var light in run.Lanterns)
        {
            double radius = light.Radius(now);
            if (radius <= 0) continue;
            // Search rings around the light, including narrow diagonal openings.
            for (int d = 8; d <= Math.Min(32, radius); d++)
            for (int i = -d; i <= d; i++)
            {
                if (d * d + i * i > radius * radius) continue;
                foreach (var (dx, dy) in new[] { (-d, i), (d, i), (i, -d), (i, d) })
                {
                    int x = light.X + dx, y = light.Y + dy;
                    if (!layout.WalkableFor(x, y, 3)
                        || run.Devices.Any(o => Math.Abs(o.X - x) < 10 && Math.Abs(o.Y - y) < 10)
                        || run.Lanterns.Any(l => Math.Abs(l.X - x) < 6 && Math.Abs(l.Y - y) < 6)) continue;
                    return new(id, x, y, light.Order);
                }
            }
        }
        return new(id, at.X, at.Y, null);
    }

    // shortcut: offer remaining lanterns when the controller dies or leaves while companions can still explore,
    // until the native encounter's exact handoff triggers are confirmed.
    public static async Task<bool> ContinueAfterDeparture(Player player, DeepwaterRun run)
    {
        DeepwaterRun.LanternTransfer offer;
        lock (run.Gate)
        {
            if (run.Phase == DeepwaterRun.RunPhase.Ended) return false;
            if (!DeepwaterLoot.Members(player).Any(member => member != player && member.PlayerLife > 0
                && member.PendingTransfer is null)) return false;
            if (!run.ControlsLanterns(CharacterName(player))) return true;
            if (run.Phase != DeepwaterRun.RunPhase.Exploring || run.Placed >= run.Total) return true;
            double now = AreaTime(player);
            offer = TransferAt(run, player.Layout, player.TakeObjectId(), player.Walk.Position(now), now);
            run.PendingLanternTransfer = offer;
            run.Controller = null;
        }
        if (!player.Closed && !player.LeavingArea)
            await SetQuestFlags(player, [DeepwaterConstants.LanternController], on: false);
        var members = DeepwaterLoot.Members(player).ToArray();
        SetTransferBlockers(members, run);
        await global::Game.SendToAreaMembers(members, member => ShowTransfer(member, run));
        await NotifyTransfer(members, run, offer);
        return true;
    }

    public static async Task ShowTransfer(Player player, DeepwaterRun run)
    {
        if (run.PendingLanternTransfer is not { } offer || QuestObjectTypes.Find(TransferType) is not { } info) return;
        var obj = new QuestObject(offer.X, offer.Y, info.Components, 0, null, info.Model);
        if (!await global::Game.SendWorldCreate(player, offer.Id,
            InstanceEntities.CreateObject(offer.Id, InstanceEntities.ObjectTypeHash(TransferType), obj.Blob()),
            $"0x02bb Allflame remaining lanterns at ({offer.X}, {offer.Y})", still: () => run.PendingLanternTransfer == offer)) return;
        await global::Game.SendWorldRecord(player, offer.Id, InstanceProtocol.EnterWakeZone(offer.Id), null);
    }

    public static async Task<bool> ClaimTransfer(Player player, DeepwaterRun run, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (run.PendingLanternTransfer is not { } offer || offer.Id != use.TargetId) return false;
        int reach = QuestObjectTypes.Find(TransferType)?.Size ?? 1;
        var instance = player.Instance;
        bool Eligible() => InstancePresence.IsInGame(player) && player.PlayerLife > 0 && !player.Paused
            && player.PendingTransfer is null && ReferenceEquals(player.Instance, instance);
        if (!Eligible())
        {
            await DeepwaterLoot.EndAction(player);
            return true;
        }
        if (!TryBeginObjectWalk(player, requestedAt, offer.X, offer.Y, reach, out var walk)) return true;
        var (action, start, here, _, arrive) = walk;
        if (!use.Started)
            await global::Game.SendWorldRecord(player, player.Id, InstanceProtocol.ActionStarted(player.Id, here.X, here.Y,
                offer.X, offer.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: offer.Id), null);
        try
        {
            if (arrive > start) await AreaDelay(player, arrive - start);
            double now = AreaTime(player);
            if (!PlayerActionCurrent(player, action)
                || !PlayerWalk.InWalkUpRange(player.Walk.Position(now), (offer.X, offer.Y), reach)) return true;
            lock (run.Gate)
            {
                if (run.PendingLanternTransfer != offer || run.Phase != DeepwaterRun.RunPhase.Exploring
                    || run.Placed >= run.Total || !Eligible()) return true;
                run.Controller = CharacterName(player);
                run.PendingLanternTransfer = null;
            }
            // Removal belongs to the area even if the claimant disconnects while the flag is sent.
            await RemoveTransfer(DeepwaterLoot.Members(player).ToArray(), offer.Id);
            if (!player.Closed && !player.LeavingArea && run.ControlsLanterns(CharacterName(player)) && run.Phase != DeepwaterRun.RunPhase.Ended)
            {
                await SetQuestFlags(player, [DeepwaterConstants.LanternController]);
                await SendCount(player, run);
                await PlayerOf(player).Tell("Allflame: You now control the lanterns. Place the next one at the edge of the light.");
            }
        }
        finally { await DeepwaterLoot.EndAction(player, action); }
        return true;
    }

    // World records may be shared by a frame. Chat goes to each connection separately.
    static async Task NotifyTransfer(Player[] members, DeepwaterRun run, DeepwaterRun.LanternTransfer offer)
    {
        foreach (var member in members)
        {
            lock (run.Gate)
                if (run.PendingLanternTransfer != offer || run.Phase != DeepwaterRun.RunPhase.Exploring) return;
            if (member.Closed || member.LeavingArea || member.PendingTransfer is not null) continue;
            try { await PlayerOf(member).Tell($"Allflame: {offer.Hint}"); }
            catch (Exception e) when (e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
            {
                Console.WriteLine($"[deepwater] Lantern handoff notice failed for {member.Id}: {e.GetType().Name}");
            }
        }
    }

    static DeepwaterRun.LanternTransfer? TakeTransfer(DeepwaterRun run)
    {
        lock (run.Gate)
        {
            var offer = run.PendingLanternTransfer;
            run.PendingLanternTransfer = null;
            return offer;
        }
    }

    internal static void UnloadTransfer(InstanceState instance, DeepwaterRun run)
    {
        var offer = TakeTransfer(run);
        if (offer is null) return;
        var area = instance.World.Area;
        void Remove(GameArea world)
        {
            foreach (var member in instance.PlayersSnapshot)
                if (ReferenceEquals(member.Instance, instance)) member.RemoveBlocker(offer.Id);
            world.Delta.RemoveSharedObject(offer.Id, InstanceProtocol.RemoveObject(offer.Id));
        }
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }

    public static async Task ClearTransfer(DeepwaterRun run, IReadOnlyList<Player> members)
    {
        var offer = TakeTransfer(run);
        if (offer is not null) await RemoveTransfer(members, offer.Id);
    }

    static Task RemoveTransfer(IReadOnlyList<Player> members, uint id)
    {
        RemoveTransferBlockers(members, id);
        return global::Game.SendToAreaMembers(members,
            member => global::Game.SendWorldRemoval(member, id, "0x02bd Allflame lantern handoff ends"));
    }

    // Collision belongs to each member. Only the world records are shared by SendToAreaMembers.
    public static void SetTransferBlockers(IReadOnlyList<Player> members, DeepwaterRun run)
    {
        lock (run.Gate)
        {
            if (run.PendingLanternTransfer is not { } offer || QuestObjectTypes.Find(TransferType) is not { Blocking: true } info)
                return;
            foreach (var member in members)
                member.SetObjectBlocker(offer.Id, offer.X, offer.Y, info.Size, info.ActorOrChest,
                    collisionRadius: null, blocks: null, phased: true);
        }
    }

    static void RemoveTransferBlockers(IReadOnlyList<Player> members, uint id)
    {
        foreach (var member in members) member.RemoveBlocker(id);
    }

    static readonly ConditionalWeakTable<Player, StrongBox<double>> AutoCooldowns = new();
    const double AutoCooldownSeconds = 0.5;
    const int AutoEdgeMargin = 20;

    /// <summary>Clears any cached Auto-Lanterns cooldown when a connection leaves an area.</summary>
    public static void ForgetAuto(Player player) => AutoCooldowns.Remove(player);

    /// <summary>Clears cached Auto-Lanterns state on module unload.</summary>
    internal static void ClearCache() => AutoCooldowns.Clear();

    /// <summary>Server-side Auto-Lanterns (<c>LQF 1841</c>): when enabled, on a <c>0.5 s</c> cooldown while exploring,
    /// places a lantern automatically as the controller approaches the edge of light (<c>BaseLanternRadius − 20</c>),
    /// outside the deck and Velka's boss arena. Zero allocations when <c>LQF 1841</c> is off.</summary>
    public static (int X, int Y)? TryAutoLantern(Player player, DeepwaterRun run, double now, out string note)
    {
        note = "";
        if (run.Phase != DeepwaterRun.RunPhase.Exploring || player.PlayerLife == 0 || player.Closed || player.LeavingArea)
            return null;
        bool autoLanterns;
        lock (player.Character.LeagueQuestFlags)
            autoLanterns = player.Character.LeagueQuestFlags.Contains(DeepwaterConstants.AutoLanternsLeagueFlag);
        if (!autoLanterns) return null;
        if (!run.ControlsLanterns(CharacterName(player)) || !ClientHasQuestFlag(player, DeepwaterConstants.LanternController))
            return null;
        lock (run.Gate) if (run.Placed >= run.Total) return null;

        var gate = AutoCooldowns.GetValue(player, _ => new StrongBox<double>(0));
        if (now < gate.Value) return null;

        var pos = player.Walk.Position(now);
        if (run.Board.OnDeck(pos) || DeepwaterVelka.InArenaLight(run, pos)) return null;

        int threshold = Math.Max(DeepwaterConstants.MinimumLanternRadius, DeepwaterConstants.BaseLanternRadius - AutoEdgeMargin);
        long thresholdSq = (long)threshold * threshold;
        DeepwaterRun.Lantern[] anchors;
        lock (run.Gate)
        {
            if (run.Phase != DeepwaterRun.RunPhase.Exploring || run.Placed >= run.Total) return null;
            for (int i = 0; i < run.Lanterns.Count; i++)
            {
                var l = run.Lanterns[i];
                // A lantern still dropping counts as lit, or a second one would follow before the first lights.
                if (now >= l.LitAt && l.Radius(now) <= 0) continue;
                long dx = pos.X - l.X, dy = pos.Y - l.Y;
                if (dx * dx + dy * dy <= thresholdSq) return null;
            }
            anchors = [.. run.Lanterns];
        }

        gate.Value = now + AutoCooldownSeconds;
        if (Snap(player, run, pos, out note) is { } snapped) return snapped;

        // Fallback: project BaseLanternPlacementRange from the closest anchor toward the player when the player walked
        // slightly past Snap's cursor reach.
        int range = DeepwaterConstants.BaseLanternPlacementRange;
        long apart = (long)(range - 5) * (range - 5);
        long maxReach = (long)(PlayerReach + Slack) * (PlayerReach + Slack);
        (int X, int Y)? best = null;
        long bestDistSq = long.MaxValue;
        for (int i = 0; i < anchors.Length; i++)
        {
            var a = anchors[i];
            int vx = pos.X - a.X, vy = pos.Y - a.Y;
            float len = MathF.Sqrt((float)vx * vx + (float)vy * vy);
            if (len < 1f) continue;
            float s = range / len;
            var p = (X: a.X + (int)MathF.Floor(vx * s + 0.5f), Y: a.Y + (int)MathF.Floor(vy * s + 0.5f));
            long dx = p.X - pos.X, dy = p.Y - pos.Y;
            long d2 = dx * dx + dy * dy;
            if (d2 > maxReach || d2 >= bestDistSq) continue;
            bool tooClose = false;
            for (int j = 0; j < anchors.Length; j++)
            {
                long bx = anchors[j].X - p.X, by = anchors[j].Y - p.Y;
                if (bx * bx + by * by <= apart) { tooClose = true; break; }
            }
            if (!tooClose) (best, bestDistSq) = (p, d2);
        }
        if (best is not { } target) return null;
        if (player.Layout.WalkableFor(target.X, target.Y, 3)) return target;
        for (int r = 1; r <= 9; r++)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                    if (player.Layout.WalkableFor(target.X + dx, target.Y + dy, 3))
                        return (target.X + dx, target.Y + dy);
                }
        return null;
    }

    /// <summary>Creates a lantern on this connection: the object (StateMachine <c>drop</c> = the animation for a new one,
    /// with <c>dropped</c> 0; a lantern shown again has <c>drop</c> 0 and <c>dropped</c> = the animation, whose
    /// <c>create_state_dropped_N</c> goes straight to idle; its collapse states) with its light task as it stands now
    /// (none before its drop clip's <c>light</c> event or once it went out), then its anchor. A new lantern never carries
    /// both, as the client's order between <c>on_or_create_state_drop_N</c> (the drop clip) and
    /// <c>create_state_dropped_N</c> (idle) is untraced. False when the type is not written (its components or states
    /// are missing).</summary>
    public static async Task<bool> Show(IModuleContext module, Player player, DeepwaterRun run, DeepwaterRun.Lantern lantern, bool dropping)
    {
        if (!await ShowWorld(module, player, run, lantern, dropping)) return false;
        await BindForMember(player, lantern);
        return true;
    }

    /// <summary>Broadcasts a newly dropped lantern across <paramref name="members"/>: sends the shared world create/wake
    /// once through <see cref="Game.SendToAreaMembers"/>, then registers the blocker and sends the per-player
    /// <c>0x02c9</c> lantern anchor to every member.</summary>
    public static async Task BroadcastShow(IModuleContext module, IReadOnlyList<Player> members, DeepwaterRun run, DeepwaterRun.Lantern lantern, bool dropping)
    {
        bool created = false;
        await global::Game.SendToAreaMembers(members, async member =>
        {
            if (await ShowWorld(module, member, run, lantern, dropping)) created = true;
        });
        if (!created) return;
        foreach (var member in members)
            if (!member.Closed && !member.LeavingArea)
                await BindForMember(member, lantern);
    }

    static async Task<bool> ShowWorld(IModuleContext module, Player player, DeepwaterRun run, DeepwaterRun.Lantern lantern, bool dropping)
    {
        double now = AreaTime(player);
        lantern = lantern.Restated(now);
        bool shrinking, extinguished, collected;
        lock (run.Gate)
        {
            var shrink = run.Shrinks.GetValueOrDefault(lantern.Id);
            (shrinking, extinguished, collected) = (shrink?.Started == true, shrink?.Out == true, run.Flared.Contains(lantern.Id));
        }
        var modPlayer = PlayerOf(player);
        if (QuestObjectTypes.Find(DeepwaterConstants.Lantern) is not { } info || States is not { } states
            || !QuestObject.CanSerialize(info.Components, true))
        {
            module.Log($"{modPlayer.Character}: the Lantern's components are not written ({string.Join(", ", QuestObjectTypes.Find(DeepwaterConstants.Lantern)?.Components ?? [])})");
            return false;
        }
        var blob = new QuestObject(lantern.X, lantern.Y, info.Components, 0, null, info.Model)
        {
            StateMachine = states.Set("drop", dropping ? lantern.Drop : 0).Set("dropped", dropping ? 0 : lantern.Drop).Set("collected_resource", collected ? 1 : 0)
                .Set("shrinking", shrinking ? 1 : 0).Set("extinguished", extinguished ? 1 : 0),
            Tasks = extinguished ? [] : [(DeepwaterConstants.LanternTask, lantern.TaskData())],
        }.Blob();
        if (!await global::Game.SendWorldCreate(modPlayer, lantern.Id, InstanceEntities.CreateObject(lantern.Id, InstanceEntities.ObjectTypeHash(DeepwaterConstants.Lantern), blob),
            $"0x02bb Allflame lantern {lantern.Order} 0x{lantern.Id:x} at ({lantern.X}, {lantern.Y}){(dropping ? $", drop {lantern.Drop}" : "")}, "
            + (extinguished ? "out" : $"task (a {lantern.A}, {lantern.RateA}/s, b {lantern.B}, {lantern.RateB}/s)")))
            return false;
        await global::Game.SendWorldRecord(modPlayer, lantern.Id, InstanceProtocol.EnterWakeZone(lantern.Id));
        return true;
    }

    static async Task BindForMember(Player player, DeepwaterRun.Lantern lantern)
    {
        if (QuestObjectTypes.Find(DeepwaterConstants.Lantern) is { } info)
            player.SetObjectBlocker(lantern.Id, lantern.X, lantern.Y, Math.Max(1, info.Size), info.ActorOrChest,
                collisionRadius: null, blocks: null, phased: !StationaryCollision.StopsPhasing(DeepwaterConstants.Lantern));
        if (DeepwaterRuleset.Anchor(lantern.X, lantern.Y, lantern.Id) is { } anchor)
            await PlayerOf(player).Send(anchor, $"0x02c9 ruleset DeepwaterRules mode 0: lantern anchor ({lantern.X}, {lantern.Y}) 0x{lantern.Id:x}");
    }

    /// <summary>The lantern's <c>collected_resource</c> = 1 (0x2bc to its StateMachine): its collection flare (the beams
    /// to the Sulphur it gathered are DeepwaterLoot's).</summary>
    public static Task Flare(Player player, DeepwaterRun.Lantern lantern) =>
        SendStates(player, lantern, collected: true, shrinking: false, extinguished: false, "collected_resource = 1");

    /// <summary>The lantern's StateMachine (0x2bc) with every state the server sets: the collection flare and the
    /// collapse's <c>shrinking</c> (the flicker) and <c>extinguished</c>. <c>drop</c> goes as 0 and <c>dropped</c> as the
    /// animation: a change of <c>drop</c> to N would replay the drop clip (and its light-on event) on a connection that
    /// was shown the lantern again, and <c>drop_0</c> and <c>dropped</c> changes have no handler.</summary>
    public static async Task SendStates(Player player, DeepwaterRun.Lantern lantern, bool collected, bool shrinking, bool extinguished, string why)
    {
        if (QuestObjectTypes.Find(DeepwaterConstants.Lantern) is not { } info || States is not { } states) return;
        int index = info.Components.ToList().IndexOf("StateMachine");
        if (index < 0) return;
        var update = states.Set("drop", 0).Set("dropped", lantern.Drop).Set("collected_resource", collected ? 1 : 0)
            .Set("shrinking", shrinking ? 1 : 0).Set("extinguished", extinguished ? 1 : 0);
        await global::Game.SendWorldRecord(PlayerOf(player), lantern.Id, InstanceEntities.StateMachineUpdate(lantern.Id, (byte)index, update),
            $"0x02bc Allflame lantern {lantern.Order} 0x{lantern.Id:x} {why}");
    }

    /// <summary>S→C 0x2c3: the lantern's light task restarts from its new data (a, rate_a, b, rate_b).</summary>
    public static Task SendTask(Player player, DeepwaterRun.Lantern lantern, string why) =>
        global::Game.SendWorldRecord(PlayerOf(player), lantern.Id, InstanceEntities.UpdateTask(lantern.Id, DeepwaterConstants.LanternTask, lantern.TaskData()),
            $"0x02c3 Allflame lantern {lantern.Order} 0x{lantern.Id:x} task (a {lantern.A:0.###}, {lantern.RateA:0.###}/s, b {lantern.B:0.###}, {lantern.RateB:0.###}/s): {why}");

    /// <summary>S→C 0x2c5: the lantern's light task ends (it went out).</summary>
    public static Task RemoveTask(Player player, DeepwaterRun.Lantern lantern) =>
        global::Game.SendWorldRecord(PlayerOf(player), lantern.Id, InstanceEntities.RemoveTask(lantern.Id, DeepwaterConstants.LanternTask),
            $"0x02c5 Allflame lantern {lantern.Order} 0x{lantern.Id:x} task removed (extinguished)");

    public static async Task SendCount(Player player, DeepwaterRun run)
    {
        int placed, total;
        lock (run.Gate) (placed, total) = (run.Placed, run.Total);
        if (DeepwaterRuleset.Lanterns(placed, total) is { } count)
            await PlayerOf(player).Send(count, $"0x02c9 ruleset DeepwaterRules mode 2: lanterns {placed}/{total}");
    }

    /// <summary>Atomically adds a new lantern of the run at (x, y) under <c>run.Gate</c>, returning null if
    /// <paramref name="counts"/> is true and the run is no longer exploring or has no lanterns left (prevents concurrent
    /// manual + Auto-Lanterns races). Lit immediately at full radius (task (1, 0, 1, 0)) so the water barrier goes up
    /// as soon as the beacon is placed, with random drop animation 1-3 (G).</summary>
    public static DeepwaterRun.Lantern? TryAdd(Player player, DeepwaterRun run, int x, int y, bool counts, out int placed, out int total)
    {
        bool consume = counts && DeepwaterChartStats.ConsumesLantern(run.CellRules, run.CellIndex(x, y));
        lock (run.Gate)
        {
            if (counts && (run.Phase != DeepwaterRun.RunPhase.Exploring || run.Placed >= run.Total
                || !run.ControlsLanterns(CharacterName(player)) || player.PlayerLife == 0 || player.Closed || player.LeavingArea))
            {
                (placed, total) = (run.Placed, run.Total);
                return null;
            }
            double now = AreaTime(player);
            var lantern = new DeepwaterRun.Lantern(player.TakeObjectId(), x, y, 1, 0, 1, 0, now,
                AreaRng(player).Next(1, 4), run.Lanterns.Count) { LitAt = now };
            run.Lanterns.Add(lantern);
            if (consume) run.Placed++;
            (placed, total) = (run.Placed, run.Total);
            return lantern;
        }
    }

    /// <summary>Why the server refuses a lantern asked for by this player, or null to place it: the sender holds the
    /// lanterns (QuestFlags 3550), the run is still exploring and has lanterns left, the player is alive, and the
    /// client's snap (<see cref="Snap"/>) finds a cell for the cursor. The client does not ask for the player to stand in
    /// light, so neither does the server: a player who has just stepped into the dark may still place one to save
    /// themselves.</summary>
    public static string? Refusal(Player player, DeepwaterRun run, (int X, int Y) cursor, out (int X, int Y) at, out string note)
    {
        (at, note) = (cursor, "");
        if (!run.ControlsLanterns(CharacterName(player))
            || !ClientHasQuestFlag(player, DeepwaterConstants.LanternController)) return "not the lantern controller";
        if (run.Phase != DeepwaterRun.RunPhase.Exploring) return $"the run is {run.Phase}";
        lock (run.Gate) if (run.Placed >= run.Total) return $"no lanterns left ({run.Placed}/{run.Total})";
        if (player.PlayerLife == 0) return "dead";
        if (Snap(player, run, cursor, out string why) is not { } snapped) return why;
        (at, note) = (snapped, why);
        return null;
    }

    /// <summary>The cell the client puts a lantern at for the cursor cell its 0x2ca carries (the client sends the cursor,
    /// not its snap): <c>0x141fc5800</c> with its candidate filter <c>0x141fc5d00</c>. Each lantern of the run, lit or
    /// not (the client never removes an anchor), proposes the cell <see cref="DeepwaterConstants.BaseLanternPlacementRange"/>
    /// away towards the cursor (rounded as <c>0x140672360</c>); a candidate is dropped 60 or more cells from the cursor,
    /// 100 or more from the player, behind the player and 30 or more from them, or within range − 5 of any lantern. The
    /// nearest to the cursor wins (only it is tried); a cell that is not walkable (client layer 0 below 4,
    /// <c>0x141d888f0</c>) moves to the first walkable one of rings 1-9 around it. Null with the reason when none fits.
    /// The player-distance tests run with the client's limits, then, when no candidate fits, with <see cref="Slack"/>
    /// more, as the server's estimate of the player trails the client's.
    /// With a cell, <paramref name="why"/> is a note for the log (empty, or the blocked line).</summary>
    public static (int X, int Y)? Snap(Player player, DeepwaterRun run, (int X, int Y) cursor, out string why)
    {
        var pos = player.Walk.Position(AreaTime(player));
        int range = DeepwaterConstants.BaseLanternPlacementRange;
        long apart = (long)(range - 5) * (range - 5);
        var anchors = run.Snapshot();
        // The client's limits first, so the server picks the client's candidate whenever its estimate of the player is
        // close; the slackened ones only when that finds none (the estimate trails the client's).
        var best = Pick(PlayerReach, Behind) ?? Pick(PlayerReach + Slack, Behind + Slack);
        if (best is not { } at)
        {
            why = $"no lantern in reach of the cursor ({cursor.X}, {cursor.Y}) with the player at ({pos.X}, {pos.Y})";
            return null;
        }
        if (!Walkable(at.X, at.Y))
        {
            (int X, int Y)? found = null;
            for (int r = 1; r <= 9 && found is null; r++)
                for (int dy = -r; dy <= r && found is null; dy++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                        if (Walkable(at.X + dx, at.Y + dy)) { found = (at.X + dx, at.Y + dy); break; }
                    }
            if (found is not { } moved)
            {
                why = $"no walkable cell within 9 of ({at.X}, {at.Y})";
                return null;
            }
            at = moved;
        }
        // The client also refuses a line from the player crossing its layer 1 below 1 (0x141d8a7f0). G: with the
        // server's trailing estimate of the player that test would refuse lanterns the client allowed, so it is logged.
        why = player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(pos, at, sight, 1)
            ? $" (the line from the player's estimate ({pos.X}, {pos.Y}) is blocked; placed anyway)" : "";
        return at;

        (int X, int Y)? Pick(int reach, int back)
        {
            long far = (long)reach * reach + 1, behind = (long)back * back + 1;
            (int X, int Y)? best = null;
            long bestD2 = long.MaxValue;
            foreach (var a in anchors)
            {
                int vx = cursor.X - a.X, vy = cursor.Y - a.Y;
                float length = MathF.Sqrt((float)vx * vx + (float)vy * vy);
                float s = length > 0 ? range / length : 0;
                (int X, int Y) p = (a.X + (int)MathF.Floor(vx * s + 0.5f), a.Y + (int)MathF.Floor(vy * s + 0.5f));
                long d2 = Square(p.X - cursor.X, p.Y - cursor.Y);
                if (d2 >= CursorReach) continue;
                long wx = p.X - pos.X, wy = p.Y - pos.Y, w2 = wx * wx + wy * wy;
                if (w2 >= far) continue;
                if (wx * (cursor.X - pos.X) + wy * (cursor.Y - pos.Y) < 0 && w2 >= behind) continue;
                if (anchors.Any(b => Square(b.X - p.X, b.Y - p.Y) <= apart)) continue;
                // The client sorts by d2 ascending (0x141fd6240); the first kept of equals wins here (G for ties).
                if (d2 < bestD2) (best, bestD2) = (p, d2);
            }
            return best;
        }
        bool Walkable(int x, int y) => player.Layout.WalkableFor(x, y, 3);
        static long Square(long x, long y) => x * x + y * y;
    }
}
