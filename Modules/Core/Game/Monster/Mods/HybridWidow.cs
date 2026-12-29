using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.World;

/// <summary>Hybrid Widow (Arachnid Tomb's boss, MonsterVarieties 2606 to 2608) carries the daemon mod
/// <c>MonsterCoverInSpidersDaemon</c>, whose daemon has GrantedEffect 6237 <c>CoverInSpiders</c> (cooldown 20 s;
/// stat set
/// 6245: movement speed +100%, 50% less damage, 50% less attack and cast speed, for 10 s; debuff row 781).</summary>
public static partial class Game
{
    const string HybridWidowMod = "MonsterCoverInSpidersDaemon";
    const ushort CoveredInSpidersDebuffRow = 781;
    const int CoveredInSpidersEffect = 6237;
    const double HybridWidowCooldownSeconds = 20;
    // How soon an aggroed boss with no player in reach looks again: at most this much later the debuff lands.
    const double HybridWidowRetrySeconds = .5;

    /// <summary>The area's Hybrid Widow bosses and the area time of each one's next cast.</summary>
    static readonly RuleTable<GameArea, ConcurrentDictionary<uint, double>> HybridWidows = new();

    /// <summary>The less damage alone, for damage that takes no <see cref="SkillDamageContext"/>.</summary>
    static double CoveredInSpidersMore(int pct) => Math.Max(0, 1 + pct / 100d);

    static void ShowHybridWidow(GameArea area, uint id, MonsterCatalog.Variety? variety)
    {
        if (BossMods.Has(variety, HybridWidowMod)) HybridWidows.GetOrCreateValue(area).TryAdd(id, 0);
    }

    /// <summary>On area start or a module reload, takes up the Hybrid Widows already in the area.</summary>
    internal static void RestartHybridWidows(GameArea area, Player player)
    {
        foreach (var (id, monster) in area.Monsters.ToArray())
            if (!monster.Dead && monster.Life > 0) ShowHybridWidow(area, id, monster.Variety);
        foreach (var (id, monster) in area.DormantMonsters) ShowHybridWidow(area, id, monster.Variety);
    }

    /// <summary>Area tick, on the monster runner: an awake, aggroed Hybrid Widow casts when its cooldown is over and a
    /// player is in reach. A failed tick only loses that cast: the next tick runs again.</summary>
    internal static async Task TickHybridWidows(Player player, double seconds)
    {
        var area = player.Area;
        if (!HybridWidows.TryGetValue(area, out var widows) || !IsMonsterRunner(player)) return;
        foreach (var (id, next) in widows)
        {
            // The cast before is awaited: the player may have left or stopped running monsters, or the module unloaded.
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Area, area)
                || !IsMonsterRunner(player)) break;
            if (!area.Monsters.TryGetValue(id, out var boss) || boss.Asleep || !boss.Aggro || !boss.Hostile) continue;
            if (boss.Dead || boss.Life == 0) { widows.TryRemove(id, out _); continue; }
            double now = AreaTime(player);
            if (now < next) continue;
            // Set before the awaits, so a tick that starts while this cast is still sending does not cast again.
            widows[id] = now + HybridWidowRetrySeconds;
            await CastCoverInSpiders(player, widows, id, boss, now);
        }
    }

    /// <summary>Casts on every player in the boss arena room the boss stands in ("will no longer apply unless you are
    /// in
    /// the boss' arena", 2.4.1), or, outside any arena, within its attack range.</summary>
    static async Task CastCoverInSpiders(Player player, ConcurrentDictionary<uint, double> widows, uint id,
        SpawnedMonster boss, double now)
    {
        var instance = player.Instance;
        var area = player.Area;
        var layout = player.Layout;
        var at = boss.Walk.Position(now);
        double reach = boss.Variety?.AttackRange ?? 8;
        var arena = RoomAt(layout, at) is { } room && (IsBossArenaRoom(layout, room) || RoomHasBossSpawnPoint(room))
            ? room : null;
        // Checked again right before each application: a player may transfer, die, enter a grace period or walk out
        // while the one before is awaited.
        bool Covers(Player p)
        {
            if (!StagedAttack.Eligible(p, instance) || !ReferenceEquals(p.Area, area)) return false;
            var spot = p.Walk.Position(AreaTime(p));
            if (arena is not null) return ReferenceEquals(RoomAt(layout, spot), arena);
            double dx = spot.X - at.X, dy = spot.Y - at.Y;
            return dx * dx + dy * dy <= reach * reach;
        }
        var targets = player.Frames.Players().Where(Covers).ToArray();
        if (targets.Length == 0) return;
        widows[id] = now + HybridWidowCooldownSeconds;
        var native = GolemData.Skill(SkillsFor(player), CoveredInSpidersEffect, boss.Level).Stats;
        double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration, 10000) / 1000d;
        var stats = new Dictionary<uint, int>();
        foreach (var (key, value) in native)
            if (key is Stat.BaseMovementVelocityPlusPct or Stat.CoveredInSpidersDamagePlusPctFinal
                or Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal)
                stats[key] = value;
        Console.WriteLine(
            $"[map-content] hybrid-widow boss 0x{id:x} casts CoverInSpiders on {targets.Length} player(s)");
        foreach (var target in targets)
        {
            // While the application before was awaited, the module may have unloaded, or the boss died or left.
            if (!CurrentGameWork || boss.Dead || boss.Life == 0 || !boss.Hostile
                || !area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, boss)) break;
            if (!Covers(target)) continue;
            try { await AddPlayerDebuff(target, CoveredInSpidersDebuffRow, id, stats, seconds); }
            catch (Exception ex) when (ErebixDarkness.IsOutputFailure(target, ex))
            {
                Console.WriteLine($"[map-content] hybrid-widow debuff on {CharacterName(target)} failed: "
                    + $"{ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
