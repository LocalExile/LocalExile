using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

namespace GameServer.Modules.Abyss;

/// <summary>
/// The Crystal Spires in Amanamu's area (<c>AbyssLeagueBoss2</c>): 3.29.1 added "an additional arena mechanic where crystal
/// spires will periodically fire beams towards each other" (patch notes, poewiki). The client data has three
/// <c>Metadata/Monsters/AbyssTwoLeague/AbyssalSpireDepths</c> ("Crystal Spire", MonsterVarieties 10649) in a triangle in
/// <c>rooms_boss2/feature_01..03.arm</c>, granted <c>EASCrystalSpireWave</c>, <c>GSCrystalSpireExpandingWave</c> and
/// <c>GSAbyssCrystalSpireBeam</c> (GrantedEffects 8417, 7781, 7791). The level carries them as room objects, which the
/// population does not spawn, so <see cref="Populated"/> spawns them with the beam on their actor (the ordinary kit
/// leaves a GS without a use out). No EAS fires the beam (an .ais script does, which the server does not have), so the
/// area tick fires it: each <see cref="Interval"/> one living spire beams the next one, in turn, as a triggered action
/// aimed at that spire (S→C 0x1ce with a target object), and the beam hits a player on the line. Rarity Normal, the
/// interval, the order and the beam's width are ESTIMATED (no number in the client data).
/// </summary>
static class AbyssCrystalSpires
{
    public const string Arena = "AbyssLeagueBoss2";
    const string Spire = "Metadata/Monsters/AbyssTwoLeague/AbyssalSpireDepths";
    /// <summary>GrantedEffects 7791 <c>GSAbyssCrystalSpireBeam</c>.</summary>
    const int BeamEffect = 7791;
    /// <summary>Seconds between two beams. ESTIMATED.</summary>
    const double Interval = 6;
    /// <summary>Cells either side of the line a beam hits. ESTIMATED.</summary>
    const double HalfWidth = 2;

    sealed class State { public double Next; public int Turn; }
    static readonly ConditionalWeakTable<GameArea, State> States = new();

    /// <summary><see cref="GameEvents.AreaPopulated"/>: a new instance of the arena spawns the level's Crystal Spires.</summary>
    public static async Task Populated(AreaPopulated area)
    {
        var player = area.Player;
        if (player.Layout.Id != Arena || player.Layout.Level is not { } level
            || Monsters.Find(Spire) is not { Supported: true } variety) return;
        // The beam on the actor only: no reach, no damage, a threshold no fight reaches, so the AI never plays it itself.
        var beam = BossKits.AttackFor(player, variety, area.Level, BeamEffect, 0x4000) with
        {
            Seconds = 1, Range = -1, Damage = DamagePacket.Empty, NoContact = true, Spell = true, Projectile = null,
            Summon = null, Storm = null, Release = null, ReleaseEffect = null, Effect = BeamEffect,
        };
        List<MonsterKitSkill> extra = [new MonsterKitSkill(BeamEffect, beam, 0) { TriggerThreshold = int.MaxValue }];
        foreach (var o in level.RoomObjects.Where(o => o.Type == Spire))
            await SpawnMonster(player, variety, area.Level, MonsterRarity.Normal, o.X, o.Y, alone: true, unrisen: false,
                extraKit: extra, instanceOwned: true);
    }

    /// <summary><see cref="GameEvents.AreaTick"/> in the arena, stepped by the connection that runs the area's monsters.</summary>
    public static async Task Tick(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent || !IsMonsterRunner(player)) return;
        var state = States.GetOrCreateValue(player.Area);
        double now = AreaTime(player);
        if (now < state.Next) return;
        // Stepped before the count check, so an arena with fewer than two spires left scans once per interval, not every tick.
        state.Next = now + Interval;
        if (!player.Area.Monsters.Values.Any(m => !m.Dead && m.Life > 0
            && m.Variety?.Id == "Metadata/Monsters/ReligiousTemplar/AbyssLichBoss2")) return;
        var spires = player.Area.Monsters.Where(p => !p.Value.Dead && p.Value.Life > 0 && p.Value.Variety?.Id == Spire)
            .OrderBy(p => p.Key).ToList();
        if (spires.Count < 2) return;
        var (fromId, from) = spires[state.Turn++ % spires.Count];
        var (toId, to) = spires[state.Turn % spires.Count];
        // The beam's skill as the spire's actor carries it (an action naming a skill the actor lacks is never sent).
        if (from.Kit.FirstOrDefault(k => k.Effect == BeamEffect) is not { } entry
            || !from.SkillIds.Any(s => s.Id == entry.Attack.SkillId)) return;
        ushort beam = entry.Attack.SkillId;
        var a = from.Walk.Position(now);
        var b = to.Walk.Position(now);
        await global::Game.SendWorldRecord(player, fromId,
            InstanceProtocol.InstantAction(fromId, beam, b.X, b.Y, targetObjectId: toId, triggered: true),
            $"0x01ce Crystal Spire 0x{fromId:x} beams Crystal Spire 0x{toId:x} (0x{beam:x4}) from ({a.X}, {a.Y}) to ({b.X}, {b.Y})");

        MonsterAttack? attack = from.Variety is { } variety
            ? BossKits.AttackFor(player, variety, from.Level, BeamEffect, 0x4000) : null;
        if (attack is null || attack.Damage.IsZero) return;
        foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player)
                     .Where(p => !p.Closed && !p.LeavingArea && p.Instance == player.Instance).Distinct().ToList())
            await ArenaHazards.Hit(member, fromId, from, attack, pos => OnLine(pos, a, b),
                () => !from.Dead && player.Area.Monsters.GetValueOrDefault(fromId) == from);
    }

    /// <summary>Whether <paramref name="p"/> lies within <see cref="HalfWidth"/> of the segment <paramref name="a"/>–<paramref name="b"/>.</summary>
    internal static bool OnLine((int X, int Y) p, (int X, int Y) a, (int X, int Y) b, double width = HalfWidth)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
        double t = len2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        double ex = a.X + t * dx - p.X, ey = a.Y + t * dy - p.Y;
        return ex * ex + ey * ey <= width * width;
    }
}
