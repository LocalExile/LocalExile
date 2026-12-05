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

    /// <summary>Where Flicker Strike takes the player: the monster the client's action picks (FlickerStrike) and the
    /// landing next to it. Null when no monster is in range: the use is then refused (FlickerRefused).</summary>
    public static (uint Id, (int X, int Y) At, (int X, int Y) Landing)? FlickerDestination(Player player, int effect,
        ushort skillId, (int X, int Y) playerAt, (int X, int Y) aim, uint clicked, double now)
    {
        var stats = SupportedSkill(player, skillId).Stats;
        int range = FlickerStrike.Range(GolemStat(stats, Stat.FlickerStrikeTeleportRangePlusPct),
            GolemStat(stats, Stat.ApplyCutDebuffOnHit) != 0);
        var monsters = new List<(uint, (int, int), int, bool)>();
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (m.Dead || m.Life <= 0 || m.OwnerId is not null || MonsterAsleep(player, id)
                || player.Instance is not null && !MonsterShown(player, id)) continue;
            monsters.Add((id, m.Walk.Position(now), Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, -1, 127), m.Hostile));
        }
        if (FlickerStrike.Pick(monsters, playerAt, aim, range, clicked) is not { } pick) return null;
        var wall = player.SightBarrier;
        bool Walled((int X, int Y) a, (int X, int Y) b)
        {
            if (wall.Count == 0) return false;
            foreach (var cell in ClientPathfinder.Line(a, b))
                if (wall.Contains(cell)) return true;
            return false;
        }
        // A closed door or quest wall on the way stops the trip as it stops other movement skills (11-skills.md §9a).
        if (Walled(playerAt, pick.At)) return (pick.Id, pick.At, MovementLanding(player, effect, playerAt, pick.At));
        int size = player.Area.Monsters.TryGetValue(pick.Id, out var target) ? Math.Max(0, LivingCollision.Size(target)) : 0;
        var layout = player.Layout;
        var floor = layout.Walkable;
        var sight = layout.Sight;
        var barrier = player.Barrier;
        var blockers = player.PlayerStationaryBlockers;
        const int threshold = LivingCollision.PlayerSize + 1;
        // The projectile grid with the door walls closed: the strike's own reach test (ClientPathfinder.InReach, open up to
        // the target's body) on it.
        Func<int, int, int>? line = wall.Count == 0 ? sight
            : sight is null ? (cx, cy) => wall.Contains((cx, cy)) ? 0 : 1
            : (cx, cy) => wall.Contains((cx, cy)) ? 0 : sight(cx, cy);
        // A landing the player can stand on, clear of objects, reached without crossing a door wall.
        bool stands(int x, int y) => (floor is null || floor(x, y) && !barrier.Contains((x, y)))
            && !ClientPathfinder.ObjectBlocks(blockers, x, y, threshold, threshold + 3) && !Walled(playerAt, (x, y));
        // Best with nothing between it and the target's body; else anywhere beside it.
        var landing = FlickerLanding((x, y) => stands(x, y) && ClientPathfinder.InReach((x, y), pick.At, 0, 1000, size, line, 1),
                playerAt, pick.At, size + threshold)
            ?? FlickerLanding(stands, playerAt, pick.At, size + threshold) ?? playerAt;
        return (pick.Id, pick.At, landing);
    }

    /// <summary>Where Flicker Strike lands the player beside its target (11-skills.md §9a: not on the client, a local
    /// rule): on the line from the target back to where the player stood, <paramref name="contact"/> cells from the
    /// target in Chebyshev distance (the client keeps a mover out of a body when the distance less the body's size is
    /// below the mover's size + 1, ClientPathfinder.ObjectBlocks); when that cell does not fit, the fitting cell of that
    /// square ring nearest to the line, then of the rings further out, up to 30 more; null when none fits.</summary>
    public static (int X, int Y)? FlickerLanding(Func<int, int, bool> fits, (int X, int Y) from, (int X, int Y) target,
        int contact)
    {
        contact = Math.Max(1, contact);
        int dx = from.X - target.X, dy = from.Y - target.Y, longest = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (longest == 0) (dx, longest) = (1, 1);
        // The point of a ring on the line: its longer axis exactly at the ring.
        (int X, int Y) OnLine(int ring) => (target.X + (int)Math.Round((double)dx * ring / longest),
            target.Y + (int)Math.Round((double)dy * ring / longest));
        var ideal = OnLine(contact);
        if (fits(ideal.X, ideal.Y)) return ideal;
        const int reach = 30;
        for (int ring = contact; ring <= contact + reach; ring++)
        {
            var near = OnLine(ring);
            (int X, int Y)? best = null;
            long bestDistance = long.MaxValue;
            void Consider(int x, int y)
            {
                long d = (long)(x - near.X) * (x - near.X) + (long)(y - near.Y) * (y - near.Y);
                if (d < bestDistance && fits(x, y)) (best, bestDistance) = ((x, y), d);
            }
            for (int x = target.X - ring; x <= target.X + ring; x++)
            {
                Consider(x, target.Y - ring);
                Consider(x, target.Y + ring);
            }
            for (int y = target.Y - ring + 1; y < target.Y + ring; y++)
            {
                Consider(target.X - ring, y);
                Consider(target.X + ring, y);
            }
            if (best is { } cell) return cell;
        }
        return null;
    }

    // A Flicker Strike use refused for want of a monster in range (the client sent it for one it had not yet seen die):
    // nothing is paid, so the mana the client spent when it started the use is given back, as for an attack-move.
    public static Task FlickerRefused(Player player,
        string skill)
    {
        Console.WriteLine($"[gateway] {player.Connection.Remote} {skill}: refused, no monster in range");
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
