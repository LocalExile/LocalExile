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
        var monsters = new List<(uint Id, (int X, int Y) At, int Size, bool Hostile)>();
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (m.Dead || m.Life <= 0 || m.OwnerId is not null || m.WorldHidden || MonsterAsleep(player, id)
                || player.Instance is not null && !MonsterShown(player, id)) continue;
            var effects = m.Effects;
            if (effects[Stat.BaseCannotBeDamaged] > 0
                || effects[Stat.IgnoredByEnemyTargetSelection] != 0
                || effects[Stat.IsTrapObject] != 0
                || effects[Stat.IsRemoteMine] != 0
                || effects[Stat.IsWaterSphereOwnerId] != 0) continue;
            monsters.Add((id, m.Walk.Position(now), Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, -1, 127), m.Hostile));
        }
        var rng = AreaRng(player);
        int blocked = 0;
        while (monsters.Count > 0)
        {
            var picked = randomTarget
                ? FlickerStrike.PickRandom(monsters, playerAt, range, rng)
                : FlickerStrike.Pick(monsters, playerAt, aim, range, clicked);
            if (picked is not { } pick) break;
            var direct = MovementLanding(player, effect, playerAt, pick.At);
            if (TryFlickerLandingAround(player, effect, stats, playerAt, pick.Id, pick.At, direct, range, rng) is { } landing)
                return (pick.Id, pick.At, landing);
            blocked++;
            monsters.RemoveAll(entry => entry.Id == pick.Id);
            if (clicked == pick.Id) clicked = 0;
        }
        if (!randomTarget)
        {
            double nearest = double.PositiveInfinity;
            foreach (var entry in monsters)
            {
                if (!entry.Hostile) continue;
                double d = Math.Max(0, Dist(playerAt, entry.At) - Math.Max(0, entry.Size));
                if (d < nearest) nearest = d;
            }
            string detail = blocked > 0 ? $" ({blocked} in-range blocked by obstacle)"
                : double.IsFinite(nearest) ? $" (nearest {nearest:0.1} > {range})" : " (no awake hostile)";
            LastFlickerRefusalDetail.AddOrUpdate(player, detail);
        }
        return null;
    }

    static readonly Store<Player, string> LastFlickerRefusalDetail = new();

    static (int X, int Y)? TryFlickerLandingAround(Player player, int effect, IReadOnlyDictionary<uint, int> stats,
        (int X, int Y) playerAt, uint targetId, (int X, int Y) targetAt, (int X, int Y) direct, int range, Random rng)
    {
        var layout = player.Layout;
        if (layout.Walkable is not { } floor) return direct;
        player.Area.Monsters.TryGetValue(targetId, out var targetMonster);
        int size = Math.Clamp((targetMonster?.Variety?.ObjectSize ?? 1) - 1, 0, 127);
        int outer = FlickerStrike.LandingOuterRadius(size);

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
            targetMonster is null || SwingInReach(player, targetMonster, cell, targetAt, strikeReach);

        bool HasSight((int X, int Y) a, (int X, int Y) b)
        {
            foreach (var cell in ClientPathfinder.Line(a, b))
            {
                if (sightBarrier.Contains(cell) || sight is not null && sight(cell.X, cell.Y) < 1) return false;
                if (sight is null && cell != a && (!floor(cell.X, cell.Y) || barrier.Contains(cell))) return false;
            }
            return true;
        }

        int SightCell(int x, int y) =>
            !InBounds(x, y) || sightBarrier.Contains((x, y)) ? 0
            : sight is not null ? sight(x, y)
            : ((x, y) == targetAt || WalkableCell(x, y) ? 1 : 0);

        long ddx = (long)direct.X - targetAt.X, ddy = (long)direct.Y - targetAt.Y;
        bool directReached = ddx * ddx + ddy * ddy <= (long)outer * outer && HasSight(direct, targetAt);
        (int X, int Y)? fallback = directReached && InStrikeReach(direct) ? direct : null;

        if (!directReached)
        {
            // Direct sight clipped an obstacle (tree, pillar, corner, or solid wall). Allow blinking straight to
            // the target when a short walkable detour connects to a cell with sight of it; reject sealed walls /
            // closed doors instead of stopping short and spending a Frenzy Charge to swing at empty air.
            int mapW = layout.GridW > 0 ? layout.GridW : 4096;
            int mapH = layout.GridH > 0 ? layout.GridH : 4096;
            var path = ClientPathfinder.FindPath(playerAt, targetAt, WalkableCell, mapW, mapH,
                blockers: null, moverSize: 1, minRange: 0, maxRange: Math.Max(outer, strikeReach),
                tolerance: -1, limit: ClientPathfinder.SearchLimit.Expansions1000,
                sight: SightCell, precision: 1, out bool reached);
            if (!reached) return null;
            double pathLen = 0;
            for (int i = 1; i < path.Count; i++) pathLen += Dist(path[i - 1], path[i]);
            if (pathLen > Math.Max(80, range * 2.5)) return null;
            if (WalkableCell(targetAt.X, targetAt.Y) && InStrikeReach(targetAt))
                fallback = targetAt;
            else if (path.Count > 0 && WalkableCell(path[^1].X, path[^1].Y) && InStrikeReach(path[^1]))
                fallback = path[^1];
        }

        bool CanStand(int x, int y, int clearance) =>
            WalkableCell(x, y) && layout.WalkableFor(x, y, clearance)
            && HasSight(targetAt, (x, y)) && InStrikeReach((x, y));

        (int X, int Y) none = (int.MinValue, int.MinValue);
        var chosen = FlickerStrike.PickLanding(playerAt, targetAt, size, none, (x, y) => CanStand(x, y, 1), rng);
        if (chosen == none)
            chosen = FlickerStrike.PickLanding(playerAt, targetAt, size, none, (x, y) => CanStand(x, y, 0), rng);
        return chosen != none ? chosen : fallback;
    }

    // A Flicker Strike use refused for want of a monster in range (the client sent it for one it had not yet seen die):
    // nothing is paid, so the mana the client spent when it started the use is given back, as for an attack-move.
    public static Task FlickerRefused(Player player,
        string skill, (int X, int Y)? playerAt = null)
    {
        string where = playerAt is { } p ? $" from ({p.X}, {p.Y})" : "";
        string detail = LastFlickerRefusalDetail.TryGetValue(player, out var d) ? d : "";
        LastFlickerRefusalDetail.Remove(player);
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
        int percent = GolemStat(own, Stat.FlickerStrikeBuffMovementSpeedPlusPct);
        if (percent == 0) return;
        var playerStats = CharacterPlayerStats(player);
        int Player(uint key) => playerStats.GetValueOrDefault(key);
        percent = ActorScale.Saturate(percent * Math.Max(0L, 100L + Player(Stat.BuffEffectOnSelfPlusPct)) / 100);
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
