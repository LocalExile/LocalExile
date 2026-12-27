using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using ClientPathfinder = GameServer.Core.World.ClientPathfinder;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // How far around the player GGG lists monsters in a resync (23.4 cells at most).
    public const int ResyncRadius = 24;

    // The monsters around the player where the server has them, each by its own height-preserving teleport (S→C 0x1b7).
    // The player is not among them: the client's position is the truth and the server's walk only estimates it, so S→C
    // 0x128 (whose first record the client puts the player on) snapped the player back to the estimate at every stun,
    // freeze, movement skill and resync request. Called under conn.Monsters.
    //
    // A lockstep client gets none. GGG's resync is S→C 0x128, which that client skips (07 §6), and its monsters already
    // stand where the orders put them. A teleport there zeroes each walker's step accumulator (0x141e34b40) while the
    // server's walk keeps its fraction of a step, so every later order of those walks found the client a cell behind.
    public static byte[] ResyncPacketLocked(Player player, double now) => ResyncPacketLocked(player, now, false);

    static byte[] ResyncPacketLocked(Player player, double now, bool landing)
    {
        if (player.Connection.LockstepClient) return [];
        var playerAt = player.Walk.Position(now);
        var bytes = new List<byte>();
        // The next path queries beyond each step by the player's collision search radius
        // (see Step). A monster centred just outside the landing region can close its exit.
        int radius = landing ? ResyncRadius + player.Walk.Size + 4 : ResyncRadius;
        var candidates = landing ? player.Area.MonstersNear(playerAt, radius, includeNonTargetable: true) : player.Area.Monsters;
        foreach (var (id, m) in candidates)
        {
            if (m.Dead || m.Life <= 0 || m.Asleep || LivingCollision.PlayerPassesThrough(m)) continue;
            var at = m.Walk.Position(now);
            if (Dist(at, playerAt) > radius) continue;
            if (landing)
            {
                if (!m.Hostile || !LivingCollision.Blocks(m)
                    || (m.Walk.Slides && now < m.Walk.ArrivesAt) || m.Walk.ChargesThrough) continue;
                // A Positioned correction clears the client's current walk and partial step.
                // Keep the estimate on that same cell until the next monster order.
                m.Walk.Teleport(at.X, at.Y, now);
            }
            bytes.AddRange(MonsterPositionCorrection(id, m, at));
        }
        return [.. bytes];
    }


    // ActiveSkillType Movement also covers these, which leave the player where it stands when used: the estimate must stay
    // too, or a resync would teleport the client to the aimed cell.
    static readonly string[] MovementInPlace = ["MirrorArrow", "SmokeMine", "PhaseRun", "ChainHook", "WitheringStep", "Ambush"];

    /// <summary>Whether a skill immediately puts the player where it was aimed. A channelled one (Cyclone) reports its own way.</summary>
    public static bool LandsAtAim(Player player, int effect) =>
        SkillsFor(player).IsMovement(effect) && !SkillsFor(player).IsChannelled(effect)
        && !(SkillsFor(player).EffectId(effect) is { } id && (IsLightningWarpEffect(id)
            || id is "FrostblinkAltX" or IllusoryWarpEffect or CorpseBodyswapEffect or BodyswapSacrificeEffect
            || IsConsecratedPath(id) || id.StartsWith("BlinkArrow", StringComparison.Ordinal)
            || MovementInPlace.Any(name => id.StartsWith(name, StringComparison.Ordinal))));

    public static bool IsFlameDashEffect(string? effectId) =>
        effectId is "FlameDash" or "FlameDashAltX" or "FlameDashAltY" or "FlameDashHardMode" or "FlameDashRoyale";

    internal static double FlameDashGroundSeconds(Player player, ushort skillId, int effect,
        IReadOnlyDictionary<uint, int>? own = null, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        own ??= SupportedSkill(player, skillId).Stats;
        playerStats ??= CharacterPlayerStats(player);
        int baseMs = GolemStat(own, Stat.BaseSkillEffectDuration);
        return SkillDurationModifiers.Seconds(baseMs > 0 ? baseMs : 4000,
            k => GolemStat(playerStats, k), k => GolemStat(own, k), DurationKinds(player, effect));
    }

    /// <summary>Builds Flame Dash's S→C 0x2c8 burning-ground segment update (reader 0x141478930 → 0x1414786c0):
    /// four i32 LE grid coordinates (x1, y1, x2, y2) and f32 LE duration in seconds.</summary>
    public static byte[] FlameDashGroundSegment(Player player, ushort skillId, int effect, ushort sequence,
        (int X, int Y) from, (int X, int Y) to)
    {
        return FlameDashGroundSegment(player, player.Id, skillId, effect, sequence, from, to, FlameDashGroundSeconds(player, skillId, effect));
    }

    public static byte[] FlameDashGroundSegment(Player player, uint actor, ushort skillId, int effect, ushort sequence,
        (int X, int Y) from, (int X, int Y) to, double seconds)
    {
        ushort actionTypeHash = SkillsFor(player).ActionHash(effect) ?? 0x5ccd;
        byte[] tail = new BlobWriter().I32(from.X).I32(from.Y).I32(to.X).I32(to.Y).F32((float)seconds).ToArray();
        return InstanceProtocol.ActionUpdate(actor, actionTypeHash, skillId, sequence, tail);
    }

    public static (int X, int Y) MovementLanding(Player player, int effect, (int X, int Y) from, (int X, int Y) aim) =>
        MovementLanding(player, effect, from, aim, 0, 0);

    public static (int X, int Y) MovementLanding(Player player, int effect, (int X, int Y) from, (int X, int Y) aim,
        IReadOnlyDictionary<uint, int>? own, IReadOnlyDictionary<uint, int> caster) =>
        MovementLanding(player, effect, from, aim, 0, own, caster);

    /// <summary>Admits a travel skill inside the cooldown critical section only when its resolved landing moves the player
    /// at least five cells, as Flame Dash (0x141d39830) and Misty Reflection (0x141c08830) require before spending a
    /// charge, and hands the resolved timing and landing to <paramref name="onAccepted"/> so rejected casts never
    /// debit cooldowns, bump <c>ActionCount</c>, or acknowledge <c>0x01ab</c>/<c>0x02bc</c>.</summary>
    internal static bool TryBeginResolvedTravelUse(Player player, ushort skillId, int effect, ushort flags,
        double requestedAt, Func<double, (int X, int Y)> resolveAim,
        Action<double, (int X, int Y), (int X, int Y), (int X, int Y)> onAccepted, out CooldownUseTicket? ticket)
    {
        double acceptedAt = 0;
        (int X, int Y) from = default, aim = default, landing = default;
        return TryBeginSkillCooldownUse(player, skillId, effect, CooldownForSkill(player, skillId), false,
            () => onAccepted(acceptedAt, from, aim, landing), out ticket, requestedAt: requestedAt,
            admit: () =>
            {
                bool lockstep = player.Connection.LockstepClient;
                acceptedAt = lockstep && player.Connection.LockstepFrame is { } frame ? frame.Start
                    : Math.Max(requestedAt, ProjectileWorldTime(player));
                if (lockstep) StepWalkers(player, acceptedAt);
                from = player.Walk.Position(acceptedAt);
                aim = resolveAim(acceptedAt);
                landing = MovementLanding(player, effect, from, aim, skillId, flags);
                if (SkillsFor(player).EffectId(effect) == MistyReflectionEffect)
                {
                    long dx = (long)landing.X - from.X, dy = (long)landing.Y - from.Y;
                    if (dx * dx + dy * dy < 25) return false;
                }
                return landing != from;
            });
    }

    static (int X, int Y) MovementLanding(Player player, int effect, (int X, int Y) from, (int X, int Y) aim, ushort skill, ushort flags) =>
        MovementLanding(player, effect, from, aim, flags,
            skill != 0 ? SupportedSkill(player, skill).Stats : null, CharacterPlayerStats(player));

    static (int X, int Y) MovementLanding(Player player, int effect, (int X, int Y) from, (int X, int Y) aim,
        ushort flags, IReadOnlyDictionary<uint, int>? own, IReadOnlyDictionary<uint, int> caster)
    {
        string? id = SkillsFor(player).EffectId(effect);
        if (player.Layout.Walkable is not { } floor) return IsFlameDashEffect(id) || id == MistyReflectionEffect ? from : aim;
        bool walkable(int x, int y) => floor(x, y) && !player.Barrier.Contains((x, y));
        if (id == "FrostblinkAltX")
        {
            const uint distanceStat = Stat.SkillMaximumTravelDistancePlusPct;
            int travel = GolemStat(caster, distanceStat) + (own is null ? 0 : GolemStat(own, distanceStat));
            return InstantLocationSkill.TryResolveLanding(player, from, aim, travel, allowTerrainFallback: true, out var landing)
                ? landing : from;
        }
        if (IsFlameDashEffect(id))
        {
            // 3.29.3c 0x141d39ea0 / 0x141d39d10 / 0x141d399a0 / 0x141d3b790 / 0x141d39830: Flame Dash clamps to
            // [25, 60 * (100 + travel + maxTravel) / 100], checks layer-1 sight along direct travel, falls back with
            // the same layer-0-abort / layer-1-record trace as IceDash, and requires dx^2 + dy^2 >= 25.
            return FlameDashLanding(player, from, aim, own, caster, minRange: 25);
        }
        if (id == MistyReflectionEffect)
        {
            // Misty Reflection (3.29.3c 0x141c08dc0) projects 30 cells away from the aim and scales travel distance.
            if (from == aim)
            {
                var (x, y) = player.Walk.Facing(ProjectileWorldTime(player));
                aim = (from.X + x, from.Y + y);
            }
            const uint travelDistance = Stat.SkillTravelDistancePlusPct;
            int travel = GolemStat(caster, travelDistance) + (own is null ? 0 : GolemStat(own, travelDistance));
            return DashLanding(player.Layout, player.Barrier, from, aim, travel, reverse: true,
                size: 1, sightBarriers: player.SightBarrier);
        }
        if (id == QuickstepEffect)
            return QuickstepLanding(player, from, aim, (flags & 1) != 0);
        if (IsDashEffect(id))
        {
            const uint distanceStat = Stat.SkillTravelDistancePlusPct;
            int travel = GolemStat(caster, distanceStat) + (own is null ? 0 : GolemStat(own, distanceStat));
            return DashLanding(player.Layout, player.Barrier, from, aim, travel, (flags & 1) != 0,
                size: 1, sightBarriers: player.SightBarrier);
        }
        if (IsWhirlingBlades(id) && aim != from)
        {
            // Its class (ActionTypes BladeFlurry, setup 0x141b5cc70) travels the aim's distance clamped to 40..55 cells
            // (55..55 for skill_behaviour_variation 1, 25..25 for 2), scaling the offset by floor(x * f + 0.5)
            // (0x1406722c0), then 0x141b633f0 stops before the first cell on the line the player cannot stand on. Live
            // 2026-12-08: aims of 44 to 51 cells travelled exactly, 65 and more 55.6, 11 to 20 stretched to 40.
            int variation = SkillsFor(player).BehaviourVariation(effect);
            int least = variation switch { 1 => 55, 2 => 25, _ => 40 }, most = variation == 2 ? 25 : 55;
            int dx = aim.X - from.X, dy = aim.Y - from.Y, d2 = dx * dx + dy * dy;
            float length = MathF.Sqrt(d2);
            float f = d2 < least * least ? least / length : d2 > most * most ? most / length : 1f;
            var end = (from.X + (int)MathF.Floor(dx * f + 0.5f), from.Y + (int)MathF.Floor(dy * f + 0.5f));
            var last = from;
            bool hasGrid = player.Layout.GridW > 0 && player.Layout.GridH > 0;
            foreach (var cell in ClientPathfinder.Line(from, end).Skip(1))
            {
                if (hasGrid && (cell.X < 0 || cell.Y < 0 || cell.X >= player.Layout.GridW || cell.Y >= player.Layout.GridH
                    || !player.Layout.WalkableFor(cell.X, cell.Y, LivingCollision.PlayerSize))
                    || player.Barrier.Contains(cell)) break;
                last = cell;
            }
            return last;
        }
        var sight = player.Layout.Sight;
        var sightBarrier = player.SightBarrier;
        var landed = from;
        foreach (var cell in ClientPathfinder.Line(from, aim))
        {
            if (sightBarrier.Contains(cell) || sight is not null && sight(cell.X, cell.Y) < 1) break;
            if (sight is null && cell != from && !walkable(cell.X, cell.Y)) break;
            if (walkable(cell.X, cell.Y)) landed = cell;
        }
        return landed;
    }

    // Dash crosses open gaps. Only the landing needs walking clearance. If the direct landing fails,
    // the native fallback keeps the last standable cell until its stricter sight test fails (07 §5).
    // The thresholds are a size-1 player's (07 §5); a bigger walker (a size-2 Rogue Exile's Dash) needs its own size of
    // standing room at the end and along the line, and one more of clearance for the fallback: Ainsley Varrich's
    // stopped 4-5 cells short of the size-1 landing at both ends of an open line (sync trace 2026-11-17).
    public static (int X, int Y) DashLanding(AreaLayout layout, IReadOnlySet<(int X, int Y)> barriers,
        (int X, int Y) from, (int X, int Y) aim, int travelPercent, bool reverse, int size = 1) =>
        DashLanding(layout, barriers, from, aim, travelPercent, reverse, size, barriers);

    public static (int X, int Y) DashLanding(AreaLayout layout, IReadOnlySet<(int X, int Y)> barriers,
        (int X, int Y) from, (int X, int Y) aim, int travelPercent, bool reverse, int size,
        IReadOnlySet<(int X, int Y)> sightBarriers)
    {
        size = Math.Max(1, size);
        if (from == aim) return from;
        float dx = (float)aim.X - from.X, dy = (float)aim.Y - from.Y;
        long distance = Math.Max(0L, 30L * (100L + travelPercent) / 100);
        float scale = distance / MathF.Sqrt(dx * dx + dy * dy);
        int direction = reverse ? -1 : 1;
        var end = (X: from.X + direction * (int)MathF.Floor(dx * scale + .5f),
                   Y: from.Y + direction * (int)MathF.Floor(dy * scale + .5f));
        bool floor(int x, int y) => x >= 0 && y >= 0 && x < layout.GridW && y < layout.GridH
            && layout.WalkableFor(x, y, size) && !barriers.Contains((x, y));
        var last = from;
        if (layout.Sight is not { } sight)
        {
            foreach (var cell in ClientPathfinder.Line(from, end))
            {
                if (!floor(cell.X, cell.Y)) break;
                last = cell;
            }
            return last;
        }

        bool direct = floor(end.X, end.Y);
        bool fallback = true;
        foreach (var cell in ClientPathfinder.Line(from, end))
        {
            int clearance = sight(cell.X, cell.Y);
            if (clearance < size || sightBarriers.Contains(cell)) return last;
            fallback &= clearance >= size + 1;
            if (fallback && floor(cell.X, cell.Y)) last = cell;
            if (!fallback && !direct) break;
        }
        return direct ? end : last;
    }

    // HardQuickDodge 0x141ba12c0 projects a fixed 30 cells, independent of Dash's travel stat.
    // Its 0x141ba17b0 trace can cross terrain with layer-1 clearance but retains only standable cells.
    static (int X, int Y) QuickstepLanding(Player player, (int X, int Y) from, (int X, int Y) aim, bool reverse)
    {
        if (from == aim) return from;
        const int distance = 30;
        float dx = (float)aim.X - from.X, dy = (float)aim.Y - from.Y;
        float scale = distance / MathF.Sqrt(dx * dx + dy * dy);
        int direction = reverse ? -1 : 1;
        var end = (from.X + direction * (int)MathF.Floor(dx * scale + .5f),
            from.Y + direction * (int)MathF.Floor(dy * scale + .5f));
        double now = ProjectileWorldTime(player);
        var enemies = player.Area.MonstersNear(from, distance + 128)
            .Where(pair => QuickstepEnemy(pair.Value))
            .Select(pair => (At: pair.Value.Walk.Position(now), Size: LivingCollision.Size(pair.Value)))
            .ToArray();
        var layout = player.Layout;
        var sight = layout.Sight;
        var wall = player.SightBarrier;
        var last = from;
        foreach (var cell in ClientPathfinder.Line(from, end).Skip(1))
        {
            if (cell.X < 0 || cell.Y < 0 || cell.X >= layout.GridW || cell.Y >= layout.GridH
                || wall.Contains(cell) || sight is not null && sight(cell.X, cell.Y) < 1
                || enemies.Any(enemy => Math.Max(Math.Abs((long)cell.X - enemy.At.X),
                    Math.Abs((long)cell.Y - enemy.At.Y)) - enemy.Size < 2)) break;
            if (layout.WalkableFor(cell.X, cell.Y, 1) && !player.Barrier.Contains(cell)) last = cell;
            else if (sight is null) break;
        }
        // HardQuickDodge::CanExecute (0x141ba0f90) refuses displacements of fewer than five cells.
        int x = last.X - from.X, y = last.Y - from.Y;
        return x * x + y * y >= 25 ? last : from;
    }

    static bool QuickstepEnemy(SpawnedMonster enemy) =>
        enemy is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false, NonTargetable: false };

    // Resolve Dash through the current terrain-aware landing before payment and commit it in the same
    // admission transaction: a blocked endpoint or a stale action cannot displace the player without a paid use.
    public static bool TryDashLanding(Player player, int effect, (int X, int Y) aim,
        out (int X, int Y) from, out (int X, int Y) to, double? acceptedAt = null, ushort skill = 0, ushort flags = 0)
    {
        to = from = default;
        if (!IsDashMovementEffect(SkillsFor(player).EffectId(effect)) || !SkillsFor(player).IsTravel(effect)
            || !SkillsFor(player).IsMovement(effect) || !player.ProjectileActive(player.ProjectileEpoch)
            || !player.Connection.PlayerSent || player.PlayerLife == 0 || player.Paused || player.Closed || player.LeavingArea
            || player.RageRetired || player.PendingTransfer is not null || InTown(player)
            || player.Layout.Walkable is null || player.Layout.GridW <= 0 || player.Layout.GridH <= 0)
            return false;
        double now = acceptedAt ?? ProjectileWorldTime(player);
        from = player.Walk.Position(now);
        return TryDashLandingFrom(player, effect, from, aim, out to, skill, flags);
    }

    internal static bool TryDashLandingFrom(Player player, int effect, (int X, int Y) from, (int X, int Y) aim,
        out (int X, int Y) to, ushort skill = 0, ushort flags = 0)
    {
        to = default;
        if (!IsDashMovementEffect(SkillsFor(player).EffectId(effect)) || !SkillsFor(player).IsTravel(effect)
            || !SkillsFor(player).IsMovement(effect) || !player.ProjectileActive(player.ProjectileEpoch)
            || !player.Connection.PlayerSent || player.PlayerLife == 0 || player.Paused || player.Closed
                || player.LeavingArea
            || player.RageRetired || player.PendingTransfer is not null || InTown(player)
            || player.Layout.Walkable is not { } walkable || player.Layout.GridW <= 0 || player.Layout.GridH <= 0)
            return false;
        // Bound the raw client aim before MovementLanding subtracts coordinates or projects the native distance.
        if (aim == from || aim.X < 0 || aim.Y < 0 || aim.X >= player.Layout.GridW || aim.Y >= player.Layout.GridH
            || from.X < 0 || from.Y < 0 || from.X >= player.Layout.GridW || from.Y >= player.Layout.GridH
            || !walkable(from.X, from.Y) || player.Barrier.Contains(from)) return false;
        var landing = MovementLanding(player, effect, from, aim, skill, flags);
        to = landing;
        if (landing == from || landing.X < 0 || landing.Y < 0 || landing.X >= player.Layout.GridW
            || landing.Y >= player.Layout.GridH || !walkable(landing.X, landing.Y) || player.Barrier.Contains(landing))
            return false;
        return !ClientPathfinder.ObjectBlocks(player.Blockers, landing.X, landing.Y,
            LivingCollision.PlayerSize + 1, LivingCollision.PlayerSize + 4);
    }

    internal static (int X, int Y) DashRepeatAim(AreaLayout layout, (int X, int Y) from, (int X, int Y) origin,
        (int X, int Y) aim)
    {
        long dx = (long)aim.X - origin.X;
        long dy = (long)aim.Y - origin.Y;
        if (dx == 0 && dy == 0) return from;
        int maxX = layout.GridW - 1, maxY = layout.GridH - 1;
        if (maxX < 0 || maxY < 0) return from;
        double scale = 1.0;
        if (from.X + dx < 0) scale = Math.Min(scale, -(double)from.X / dx);
        else if (from.X + dx > maxX) scale = Math.Min(scale, (double)(maxX - from.X) / dx);
        if (from.Y + dy < 0) scale = Math.Min(scale, -(double)from.Y / dy);
        else if (from.Y + dy > maxY) scale = Math.Min(scale, (double)(maxY - from.Y) / dy);
        if (scale <= 0 || !double.IsFinite(scale)) return from;
        return (Math.Clamp(from.X + (int)Math.Round(dx * scale), 0, maxX),
            Math.Clamp(from.Y + (int)Math.Round(dy * scale), 0, maxY));
    }

    internal static double FlameDashPointToSegment((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, lenSq = dx * dx + dy * dy;
        if (lenSq <= 0) return Dist(p, a);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        double px = a.X + t * dx - p.X, py = a.Y + t * dy - p.Y;
        return Math.Sqrt(px * px + py * py);
    }

    internal static bool ReleaseProxyFlameDash(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) origin, (int X, int Y) aim, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster, double damageMore,
        Action<(int X, int Y), (int X, int Y), double> hit,
        Action<(int X, int Y)>? teleport = null, bool mine = false, bool trap = false,
        TotemState.Totem? totem = null)
    {
        if (!session.Active || !current()) return false;
        var landing = FlameDashLanding(player, origin, aim, source.Stats, caster, minRange: 25);
        if (landing == origin) return false;
        int radius = SkillRadius(player, SkillArea.BaseRadius(SkillsFor(player).EffectId(gem.Effect), source.Stats.GetValueOrDefault), source.Stats, spell: true, gem.Effect, caster);
        teleport?.Invoke(landing);
        PlaceFlameDashGround(player, origin, landing, gem.Id, gem.Effect, ProjectileWorldTime(player), caster, source.Stats,
            proxy: true, mine: mine, trap: trap, totem: totem, damageMore: damageMore);
        hit(origin, landing, radius);
        return true;
    }

    static (int X, int Y) FlameDashLanding(Player player, (int X, int Y) from, (int X, int Y) aim,
        ushort skill, int minRange)
    {
        var stats = CharacterPlayerStats(player);
        var own = skill != 0 ? SupportedSkill(player, skill).Stats : null;
        return FlameDashLanding(player, from, aim, own, stats, minRange);
    }

    static (int X, int Y) FlameDashLanding(Player player, (int X, int Y) from, (int X, int Y) aim,
        IReadOnlyDictionary<uint, int>? own, IReadOnlyDictionary<uint, int> caster, int minRange)
    {
        int travel = GolemStat(caster, Stat.SkillTravelDistancePlusPct) + GolemStat(caster, Stat.SkillMaximumTravelDistancePlusPct);
        if (own is not null)
            travel += GolemStat(own, Stat.SkillTravelDistancePlusPct) + GolemStat(own, Stat.SkillMaximumTravelDistancePlusPct);
        return InstantLocationSkill.TryResolveLanding(player, from, aim, travel, allowTerrainFallback: true,
            out var landing, minRange: minRange, baseMaxRange: 60) ? landing : from;
    }

    /// <summary>The least time after a movement spell before the resync goes out.</summary>
    const double MovementResyncSeconds = .5;

    /// <summary>How long a movement skill's action lasts on the client: its attack time, or its cast time.</summary>
    public static double MovementSeconds(Player player, int effect, int level, ushort skillId = 0)
    {
        var skills = SkillsFor(player);
        if (skills.IsAttack(effect))
            return skillId == 0 ? SkillAttackSeconds(player, effect, level) : SupportedAttackSeconds(player, skillId);
        double castSeconds = SpellCastTiming.IsCastTimeUnmodified(skills, effect)
            ? skills.CastTimeMs(effect) / 1000.0 / PlayerActionFactor(player)
            : skillId != 0 && CastMs(player, effect, skillId) is int castMs
                ? castMs / 1000.0
                : skills.CastTimeMs(effect) / 1000.0 / PlayerActionFactor(player);
        return Math.Max(MovementResyncSeconds, castSeconds);
    }

    // The server has the player landed while the client is on its way there, so nothing resyncs until the action is over.
    public static void ResyncAfter(Player player, double seconds, string why)
    {
        player.LandingUntil = Math.Max(player.LandingUntil, AreaTime(player) + seconds);
        SendAfter(player, seconds, () => SendResync(player, why));
    }

    // Something to send later, on its own: the connection may be gone by then.
    public static void SendAfter(Player player, double seconds, Func<Task> send) =>
        _ = AreaFrames.Start(async () =>
        {
            await AreaDelay(player, seconds);
            try { await send(); }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        });

    // Let the first movement update settle, as for the Shield Charge arrival hit. A
    // blocker one cell out of place can divert the next walk around the whole pack.
    static void SyncLandingBlockers(Player player, string why, int epoch, bool blink)
    {
        const double delay = 0.05;
        if (blink && player.Instance?.PlayersSnapshot.Length > 1) return;
        if (blink && player.Walk.Speed > 0) CheckBlinkExit(player, epoch);
        if (player.Connection.LockstepClient) return;
        var walk = player.Walk;
        int teleports = walk.TeleportCount;
        if (!blink) player.LandingUntil = Math.Max(player.LandingUntil, AreaTime(player) + delay);
        SendAfter(player, delay, () => Send(player, [], $"Landing blockers ({why})", atGate: () =>
        {
            double now = AreaTime(player);
            if (!CurrentGameWork || !player.ProjectileActive(epoch) || player.PlayerLife == 0 || player.Connection.LockstepClient
                || player.Walk != walk || walk.TeleportCount != teleports || walk.Slides || walk.ChargesThrough
                || now < Math.BitDecrement(player.LandingUntil)) return null;
            // Never restart shared walks for one observer. Preserve the ordinary charge resync.
            if (player.Instance?.PlayersSnapshot.Length > 1) return blink ? null : ResyncPacketLocked(player, now);
            StepWalkers(player, now);
            return ResyncPacketLocked(player, now, landing: true);
        }));
    }

    // A return into a pack can leave the two walks on opposite sides of an obstacle.
    // Allow time to cross the landing region. Only check a stopped walk that failed
    // to reach its goal. Native 0x128 ignores even persistent gaps under 20 cells (07 §6).
    static void CheckBlinkExit(Player player, int epoch)
    {
        var walk = player.Walk;
        int teleports = walk.TeleportCount, interruption = player.ActionInterruptionGeneration;
        bool lockstep = player.Connection.LockstepClient;
        double crossing = 2 * ResyncRadius / walk.Speed;
        SendAfter(player, crossing, () => Check(waitForWalk: true));

        Task Check(bool waitForWalk) =>
            Send(player, [], "0x01b7 blocked Frostblink exit", atGate: () =>
            {
                if (!CurrentGameWork || !player.ProjectileActive(epoch) || player.Connection.LockstepClient != lockstep || player.PlayerLife == 0
                    || player.Instance?.PlayersSnapshot.Length > 1 || player.ActionInterruptionGeneration != interruption
                    || player.Walk != walk || walk.TeleportCount != teleports || walk.Slides || walk.ChargesThrough) return null;
                double now = AreaTime(player);
                if (now < player.LandingUntil) return null;
                // Held input can replace the current order before ArrivesAt. Allow one
                // more crossing interval for the final order, then leave active walks alone.
                if (walk.ArrivesAt > now || !walk.Reached)
                {
                    if (waitForWalk) SendAfter(player, crossing, () => Check(waitForWalk: false));
                    return null;
                }
                if (walk.ReachedGoal || player.ChannelSkill != 0 || now < player.NextAttackAt) return null;
                var at = walk.Position(now);
                foreach (var (_, m) in player.Area.MonstersNear(at, ResyncRadius, includeNonTargetable: true))
                    if (m.Hostile && !m.Asleep && LivingCollision.Blocks(m) && !LivingCollision.PlayerPassesThrough(m)
                        && Dist(m.Walk.Position(now), at) <= ResyncRadius)
                        return InstanceProtocol.Teleport(player.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ);
                return null;
            });
    }

    public static Task SendResync(Player player, string why) =>
        Send(player, [], $"0x0128 resync ({why})", atGate: () =>
        {
            // A frame-derived clock and a deadline formed by addition can differ by one floating-point step.
            return player.Closed || player.LeavingArea || player.Connection.LockstepClient
                || AreaTime(player) < Math.BitDecrement(player.LandingUntil) ? null
                : ResyncPacketLocked(player, AreaTime(player));
        });
}
