using System.Net.Sockets;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using ClientPathfinder = GameServer.Core.World.ClientPathfinder;

public static partial class Game
{
    // The client's Flicker Strike action selects these MiscAnimated resources by skill_art_variation.
    // In is the departure effect and Out is the arrival effect (their sound events confirm the direction).
    internal static async Task FlickerArt(Player player,
        uint gem, (int X, int Y) from, (int X, int Y) to)
    {
        int variation = SkillArtVariation(player, gem);
        var (departure, arrival) = variation switch
        {
            1 => ("Metadata/Effects/Microtransactions/Spells/flicker_strike/ninja_smoke/rig_in.ao", "Metadata/Effects/Microtransactions/Spells/flicker_strike/ninja_smoke/rig_out.ao"),
            2 => ("Metadata/Effects/Microtransactions/Spells/flicker_strike/necro_smoke/rig_in.ao", "Metadata/Effects/Microtransactions/Spells/flicker_strike/necro_smoke/rig_out.ao"),
            4 => ("Metadata/Effects/Spells/monsters_effects/act10/Kitava/unique_minion/flicker_strike/disappear.ao", "Metadata/Effects/Spells/monsters_effects/act10/Kitava/unique_minion/flicker_strike/appear.ao"),
            _ => ("Metadata/Effects/Spells/flicker_strike_new/Flicker_In.ao", "Metadata/Effects/Spells/flicker_strike_new/Flicker_Out.ao")
        };
        uint first, second;
        if (player.Closed || player.LeavingArea) return;
        first = player.TakeObjectId();
        second = player.TakeObjectId();
        await Send(player,
            [.. InstanceEntities.CreateObject(first, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(from.X, from.Y, departure).Blob()),
             .. InstanceProtocol.EnterWakeZone(first),
             .. InstanceEntities.CreateObject(second, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(to.X, to.Y, arrival).Blob()),
             .. InstanceProtocol.EnterWakeZone(second)],
            $"Flicker Strike art variation {variation}: departure ({from.X}, {from.Y}), arrival ({to.X}, {to.Y})");
        SendAfter(player, 2, async () =>
        {
            if (player.Closed || player.LeavingArea) return;
            await Send(player, [.. InstanceProtocol.RemoveObject(first), .. InstanceProtocol.RemoveObject(second)], null);
        });
    }

    /// <summary>Where Flicker Strike takes the player: a reachable monster in range (nearest to aim / clicked on initial
    /// cast, or uniformly random on Multistrike repeats) and a random reachable landing beside it. Null when no
    /// reachable monster is in range: the use is then refused (FlickerRefused) without spending mana or charges.</summary>
    public static (uint Id, (int X, int Y) At, (int X, int Y) Landing)? FlickerDestination(Player player, int effect,
        ushort skillId, (int X, int Y) playerAt, (int X, int Y) aim, uint clicked, double now, bool randomTarget = false)
    {
        var stats = SupportedSkill(player, skillId).Stats;
        int range = FlickerStrike.Range(GolemStat(stats, Stat.FlickerStrikeTeleportRangePlusPct),
            GolemStat(stats, Stat.ApplyCutDebuffOnHit) != 0);
        // Borrow only the storage. Each swing needs fresh positions, in object-id order for aim ties and repeat rolls.
        var search = FlickerSearches.GetOrCreateValue(player);
        var monsters = Interlocked.Exchange(ref search.Candidates, null) ?? [];
        foreach (var (id, m) in player.Area.SyncLivingMonsters())
        {
            if (m.OwnerId is not null || m.WorldHidden || m.Asleep || m.NonTargetable) continue;
            var effects = m.Effects;
            if (effects[Stat.BaseCannotBeDamaged] > 0
                || effects[Stat.IgnoredByEnemyTargetSelection] != 0
                || effects[Stat.IsTrapObject] != 0
                || effects[Stat.IsRemoteMine] != 0
                || effects[Stat.IsWaterSphereOwnerId] != 0) continue;
            monsters.Add((id, m.Walk.Position(now), Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, -1, 127), m.Hostile));
        }
        var rng = AreaRng(player);
        var chosen = SelectFlickerCandidate(monsters, playerAt, aim, range, clicked, randomTarget, rng,
            (uint id, (int X, int Y) at, ref int detourBudget) =>
            {
                var direct = MovementLanding(player, effect, playerAt, at);
                return TryFlickerLandingAround(player, effect, stats, playerAt, id, at, direct, range, rng, ref detourBudget);
            }, out int blocked);
        if (chosen is null && !randomTarget)
        {
            double nearest = double.PositiveInfinity;
            foreach (var entry in monsters)
            {
                if (!entry.Hostile) continue;
                double d = Math.Max(0, Dist(playerAt, entry.At) - Math.Max(0, entry.Size));
                if (d < nearest) nearest = d;
            }
            search.Refusal = blocked > 0 ? $" ({blocked} in-range blocked by obstacle)"
                : double.IsFinite(nearest) ? $" (nearest {nearest:0.0} > {range})" : " (no awake hostile)";
        }
        monsters.Clear();
        search.Candidates = monsters;
        return chosen;
    }

    internal const int FlickerMaxDetourSearches = 2;

    internal delegate (int X, int Y)? FlickerLandingResolver(uint id, (int X, int Y) at, ref int detourBudget);

    // A held skill can be refused every frame. Register the player with the store once, not once per refusal.
    sealed class FlickerSearch
    {
        public List<(uint Id, (int X, int Y) At, int Size, bool Hostile)>? Candidates;
        public string? Refusal;
    }
    static readonly Store<Player, FlickerSearch> FlickerSearches = new();

    /// <summary>A uniformly random hostile monster in range (for Multistrike repeat auto-targeting), or null when none is in range.</summary>
    internal static (uint Id, (int X, int Y) At)? PickRandomFlickerTarget(
        IReadOnlyList<(uint Id, (int X, int Y) At, int Size, bool Hostile)> monsters,
        (int X, int Y) player, int range, Random rng)
    {
        (uint Id, (int X, int Y) At)? picked = null;
        int seen = 0;
        for (int i = 0; i < monsters.Count; i++)
        {
            var (id, at, size, hostile) = monsters[i];
            if (!hostile || !FlickerStrike.InRange(player, at, size, range)) continue;
            seen++;
            if (rng.Next(seen) == 0) picked = (id, at);
        }
        return picked;
    }

    /// <summary>Preferred outer radius around a monster of <paramref name="monsterSize"/> for Flicker Strike's landing ring.</summary>
    internal static int FlickerLandingOuterRadius(int monsterSize)
    {
        int size = Math.Max(0, monsterSize);
        int minDist = Math.Max(2, size + 1);
        return Math.Max(minDist + 2, size + 3);
    }

    /// <summary>Picks a random reachable cell around <paramref name="target"/> instead of stacking on its center,
    /// preferring positions away from <paramref name="playerAt"/> so repeated strikes on a single target flicker around it.</summary>
    internal static (int X, int Y) PickFlickerLanding((int X, int Y) playerAt, (int X, int Y) target, int monsterSize,
        (int X, int Y) fallback, Func<int, int, bool> canStand, Random rng)
    {
        int size = Math.Max(0, monsterSize);
        int minDist = Math.Max(2, size + 1);
        int maxDist = FlickerLandingOuterRadius(size);
        int minDistSq = minDist * minDist;
        int maxDistSq = maxDist * maxDist;
        int minStep = Math.Max(3, minDist);
        int minStepSq = minStep * minStep;

        (int X, int Y) preferred = fallback, ringOther = fallback, innerOther = fallback;
        int preferredCount = 0, ringOtherCount = 0, innerOtherCount = 0;

        for (int dy = -maxDist; dy <= maxDist; dy++)
        {
            int dySq = dy * dy;
            int y = target.Y + dy;
            for (int dx = -maxDist; dx <= maxDist; dx++)
            {
                int dSq = dx * dx + dySq;
                if (dSq == 0 || dSq > maxDistSq) continue;
                int x = target.X + dx;
                if (x == playerAt.X && y == playerAt.Y) continue;

                bool inRing = dSq >= minDistSq;
                if (preferredCount > 0)
                {
                    if (!inRing) continue;
                    int sdx = x - playerAt.X, sdy = y - playerAt.Y;
                    if (sdx * sdx + sdy * sdy < minStepSq) continue;
                    if (!canStand(x, y)) continue;
                    preferredCount++;
                    if (rng.Next(preferredCount) == 0) preferred = (x, y);
                    continue;
                }

                if (ringOtherCount > 0 && !inRing) continue;
                if (!canStand(x, y)) continue;

                if (inRing)
                {
                    int sdx = x - playerAt.X, sdy = y - playerAt.Y;
                    if (sdx * sdx + sdy * sdy >= minStepSq)
                    {
                        preferredCount = 1;
                        preferred = (x, y);
                    }
                    else
                    {
                        ringOtherCount++;
                        if (rng.Next(ringOtherCount) == 0) ringOther = (x, y);
                    }
                }
                else
                {
                    innerOtherCount++;
                    if (rng.Next(innerOtherCount) == 0) innerOther = (x, y);
                }
            }
        }

        if (preferredCount > 0) return preferred;
        if (ringOtherCount > 0) return ringOther;
        if (innerOtherCount > 0) return innerOther;
        return fallback;
    }

    internal static bool FlickerHasSight((int X, int Y) a, (int X, int Y) b, Func<int, int, int> sightCell) =>
        !ClientPathfinder.LineBelow(a, b, sightCell, 1);

    internal static bool TryFlickerDetour((int X, int Y) playerAt, (int X, int Y) targetAt,
        Func<int, int, bool> walkable, Func<int, int, int> sightCell, int mapW, int mapH,
        int maxRange, int teleportRange, out (int X, int Y)? pathEnd)
    {
        pathEnd = null;
        var path = ClientPathfinder.FindPath(playerAt, targetAt, walkable, mapW, mapH,
            blockers: null, moverSize: 1, minRange: 0, maxRange: maxRange,
            tolerance: -1, limit: ClientPathfinder.SearchLimit.Expansions1000,
            sight: sightCell, precision: 1, out bool reached);
        if (!reached) return false;
        double pathLen = 0;
        for (int i = 1; i < path.Count; i++) pathLen += Dist(path[i - 1], path[i]);
        if (pathLen > Math.Max(80, teleportRange * 2.5)) return false;
        if (path.Count > 0) pathEnd = path[^1];
        return true;
    }

    internal static (uint Id, (int X, int Y) At, (int X, int Y) Landing)? SelectFlickerCandidate(
        List<(uint Id, (int X, int Y) At, int Size, bool Hostile)> monsters,
        (int X, int Y) playerAt, (int X, int Y) aim, int range, uint clicked, bool randomTarget,
        Random rng, FlickerLandingResolver tryLanding, out int blocked)
    {
        blocked = 0;
        if (randomTarget)
        {
            // On Multistrike repeats, prefer direct-sight targets with zero A* calls and only spend the bounded
            // detour budget if every in-range monster is obstructed.
            int zeroBudget = 0;
            (uint Id, (int X, int Y) At)? deferred0 = null, deferred1 = null;
            while (monsters.Count > 0)
            {
                var picked = PickRandomFlickerTarget(monsters, playerAt, range, rng);
                if (picked is not { } pick) break;
                if (tryLanding(pick.Id, pick.At, ref zeroBudget) is { } landing)
                    return (pick.Id, pick.At, landing);
                if (deferred0 is null) deferred0 = pick;
                else if (deferred1 is null) deferred1 = pick;
                blocked++;
                RemoveFlickerMonster(monsters, pick.Id);
            }
            int repeatBudget = FlickerMaxDetourSearches;
            if (deferred0 is { } d0 && repeatBudget > 0 && tryLanding(d0.Id, d0.At, ref repeatBudget) is { } l0)
                return (d0.Id, d0.At, l0);
            if (deferred1 is { } d1 && repeatBudget > 0 && tryLanding(d1.Id, d1.At, ref repeatBudget) is { } l1)
                return (d1.Id, d1.At, l1);
            return null;
        }

        int detourBudget = FlickerMaxDetourSearches;
        while (monsters.Count > 0)
        {
            var picked = FlickerStrike.Pick(monsters, playerAt, aim, range, clicked);
            if (picked is not { } pick) break;
            if (tryLanding(pick.Id, pick.At, ref detourBudget) is { } landing)
                return (pick.Id, pick.At, landing);
            blocked++;
            RemoveFlickerMonster(monsters, pick.Id);
            if (clicked == pick.Id) clicked = 0;
        }
        return null;
    }

    static void RemoveFlickerMonster(List<(uint Id, (int X, int Y) At, int Size, bool Hostile)> monsters, uint id)
    {
        for (int i = monsters.Count - 1; i >= 0; i--)
        {
            if (monsters[i].Id != id) continue;
            monsters[i] = monsters[^1];
            monsters.RemoveAt(monsters.Count - 1);
            return;
        }
    }

    static (int X, int Y)? TryFlickerLandingAround(Player player, int effect, IReadOnlyDictionary<uint, int> stats,
        (int X, int Y) playerAt, uint targetId, (int X, int Y) targetAt, (int X, int Y) direct, int range,
        Random rng, ref int detourBudget)
    {
        var layout = player.Layout;
        if (layout.Walkable is not { } floor) return direct;
        player.Area.Monsters.TryGetValue(targetId, out var targetMonster);
        int size = Math.Clamp((targetMonster?.Variety?.ObjectSize ?? 1) - 1, 0, 127);
        int outer = FlickerLandingOuterRadius(size);

        var sight = layout.Sight;
        var sightBarrier = player.SightBarrier;
        var barrier = player.Barrier;
        int strikeReach = MeleeSkillReach(player, WeaponFor(player), effect, stats) + 2;
        if (OffhandWeaponFor(player) is { } offWeapon)
            strikeReach = Math.Min(strikeReach, MeleeSkillReach(player, offWeapon, effect, stats) + 2);

        bool InBounds(int x, int y) =>
            (layout.GridW <= 0 || (uint)x < (uint)layout.GridW)
            && (layout.GridH <= 0 || (uint)y < (uint)layout.GridH);

        bool WalkableCell(int x, int y) => InBounds(x, y) && floor(x, y) && !barrier.Contains((x, y));

        bool InStrikeReach((int X, int Y) cell) =>
            targetMonster is null || (MonsterFlight.IsMeleeReachable(targetMonster) && SwingInReach(player, targetMonster, cell, targetAt, strikeReach));

        int SightCell(int x, int y) =>
            !InBounds(x, y) || sightBarrier.Contains((x, y)) ? 0
            : sight is not null ? sight(x, y)
            : ((x, y) == targetAt || WalkableCell(x, y) ? 1 : 0);

        Func<int, int, int> sightCell = SightCell;
        long ddx = (long)direct.X - targetAt.X, ddy = (long)direct.Y - targetAt.Y;
        bool directReached = ddx * ddx + ddy * ddy <= (long)outer * outer && FlickerHasSight(direct, targetAt, sightCell);
        (int X, int Y)? fallback = directReached && InStrikeReach(direct) ? direct : null;

        if (!directReached)
        {
            if (detourBudget <= 0) return null;
            detourBudget--;
            // Direct sight clipped an obstacle (tree, pillar, corner, or solid wall). Allow blinking straight to
            // the target when a short walkable detour connects to a cell with sight of it; reject sealed walls /
            // closed doors instead of stopping short and spending a Frenzy Charge to swing at empty air.
            int mapW = layout.GridW > 0 ? layout.GridW : 4096;
            int mapH = layout.GridH > 0 ? layout.GridH : 4096;
            if (!TryFlickerDetour(playerAt, targetAt, WalkableCell, sightCell, mapW, mapH,
                    Math.Max(outer, strikeReach), range, out var pathEnd))
                return null;
            if (WalkableCell(targetAt.X, targetAt.Y) && InStrikeReach(targetAt))
                fallback = targetAt;
            else if (pathEnd is { } end && WalkableCell(end.X, end.Y) && InStrikeReach(end))
                fallback = end;
        }

        // Clear of the stationary objects the player collides with (NPCs, stashes, chests), as the client keeps a mover out
        // of them (ClientPathfinder.ObjectBlocks): the terrain's clearance alone lets a landing sit inside one.
        var blockers = player.PlayerStationaryBlockers;
        const int threshold = LivingCollision.PlayerSize + 1;
        bool CanStand(int x, int y, int clearance) =>
            WalkableCell(x, y) && layout.WalkableFor(x, y, clearance)
            && !ClientPathfinder.ObjectBlocks(blockers, x, y, threshold, threshold + 3)
            && FlickerHasSight(targetAt, (x, y), sightCell) && InStrikeReach((x, y));

        (int X, int Y) none = (int.MinValue, int.MinValue);
        var chosen = PickFlickerLanding(playerAt, targetAt, size, none, (x, y) => CanStand(x, y, 1), rng);
        if (chosen == none)
            chosen = PickFlickerLanding(playerAt, targetAt, size, none, (x, y) => CanStand(x, y, 0), rng);
        return chosen != none ? chosen : fallback;
    }

    // A Flicker Strike use refused for want of a monster in range (the client sent it for one it had not yet seen die):
    // nothing is paid, so the mana the client spent when it started the use is given back, as for an attack-move.
    public static Task FlickerRefused(Player player,
        string skill, (int X, int Y)? playerAt = null)
    {
        string where = playerAt is { } p ? $" from ({p.X}, {p.Y})" : "";
        string? detail = FlickerSearches.TryGetValue(player, out var search)
            ? Interlocked.Exchange(ref search.Refusal, null) : null;
        Console.WriteLine($"[gateway] {player.Connection.Remote} {skill}: refused, no monster in range{where}{detail}");
        return SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} ({skill} refused, cost back)");
    }

    // Flicker Strike's buff, BuffDefinitions 1344 flicker_strike_speed_boost ("You have increased Movement Speed",
    // StatsKeys base_movement_velocity_+%): each use gives it again for the skill's duration, with the gem's
    // flicker_strike_buff_movement_speed_+%. Network stats run no calculators, so the bonus goes into the movement speed
    // the server sends (the pools, FlickerMovementPct) while the buff lasts, as Shield Charge's does.
    const ushort FlickerSpeedBuffRow = 1344;
    sealed class FlickerSpeed { public int Percent, Token; public ushort Buff; }
    static readonly Store<Player, FlickerSpeed> FlickerSpeeds = new();

    // The running buff's movement bonus, for the pools (PoolsFor); 0 when none runs.
    public static int FlickerMovementPct(Player player) => FlickerSpeeds.TryGetValue(player, out var s) ? s.Percent : 0;

    // After an accepted Flicker Strike use: the buff and the faster movement speed, and both gone when it runs out
    // (a later use's buff takes over).
    public static async Task GrantFlickerSpeed(Player player,
        ushort skillId)
    {
        var own = SupportedSkill(player, skillId).Stats;
        int basePercent = GolemStat(own, Stat.FlickerStrikeBuffMovementSpeedPlusPct);
        if (basePercent == 0) return;
        var playerStats = CharacterPlayerStats(player);
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        long totalEffectPct = Math.Max(0L, 100L + GolemStat(own, Stat.SkillBuffEffectPlusPct)
            + Player(Stat.SkillBuffEffectPlusPct) + Player(Stat.BuffEffectOnSelfPlusPct));
        int percent = ActorScale.Saturate((long)basePercent * totalEffectPct / 100L);
        double seconds = SkillDurationModifiers.Seconds(GolemStat(own, Stat.BaseSkillEffectDuration), Player,
            name => GolemStat(own, name));
        if (seconds <= 0) return;
        var speed = FlickerSpeeds.GetOrCreateValue(player);
        int token;
        token = ++speed.Token;
        // The use's message keeps one stats snapshot for its whole flow (PlayerStatScope), taken before this bonus, and the
        // end below runs on that flow too: both build theirs fresh, or the panel kept the old speed (live 2026-11-09:
        // 123% after the buff had ended, until a charge change sent new stats).
        using var fresh = new PlayerStatScope(player, fresh: true);
        await Send(player, [], $"0x01c1 Flicker Strike buff: +{percent}% movement speed for {seconds:0.##} s",
            atGate: () =>
            {
                if (player.Closed || player.LeavingArea || player.RageRetired || speed.Token != token) return null;
                var bytes = new List<byte>();
                speed.Buff = 1;
                player.Area.Buffs.Set(player.Id, new(FlickerSpeedBuffRow, player.Id, skillId, U68: Buff.Seconds(seconds)));
                if (speed.Percent != percent)
                {
                    speed.Percent = percent;
                    RecomputePoolsAndSpeed(player);
                    bytes.AddRange(PlayerStatsOffFrames(player));
                }
                return [.. bytes];
            });
        SendAfter(player, seconds, async () =>
        {
            using var ended = new PlayerStatScope(player, fresh: true);
            await Send(player, [], "0x01c2 Flicker Strike buff ends", atGate: () =>
            {
                if (player.Closed || player.LeavingArea || player.RageRetired || speed.Token != token || speed.Buff == 0) return null;
                var bytes = new List<byte>();
                player.Area.Buffs.Clear(player.Id, FlickerSpeedBuffRow, player.Id);
                speed.Buff = 0;
                speed.Percent = 0;
                RecomputePoolsAndSpeed(player);
                bytes.AddRange(PlayerStatsOffFrames(player));
                return [.. bytes];
            });
        });
    }
}
