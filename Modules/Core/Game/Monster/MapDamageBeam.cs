using GameServer.Core.World;

public static partial class Game
{
    const int SeawitchLightningBeam = 3149, GoddessFireBeam = 5975;
    internal const double MapDamageBeamReach = 80;
    const double MapDamageBeamHalfWidth = 5, MapDamageBeamSample = .1;

    internal static bool IsMapDamageBeam(MonsterCatalog.Variety variety, int effect) =>
        (variety.Row, effect) is (2462, SeawitchLightningBeam) or (4811, GoddessFireBeam);

    internal static double MapDamageBeamSeconds(SkillCatalog catalog, int effect, byte level)
    {
        double duration = GolemData.Skill(catalog, effect, level).Stats
            .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        return duration > 0 ? duration : catalog.CastTimeMs(effect) / 1000d;
    }

    static async Task RunMapDamageBeam(Player player, uint id, SpawnedMonster caster, int action, int effect,
        (int X, int Y) aim, double start, double duration)
    {
        if (!await WaitMonsterActionTime(player, id, caster, action, start)) return;
        var area = player.Area;
        var from = caster.Walk.Position(start);
        double rotation = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        double x = Math.Cos(rotation), y = Math.Sin(rotation);
        double width = MapDamageBeamHalfWidth * caster.Effects.AreaScaleFactor;
        var players = new Dictionary<Player, ArenaHazards.Exposure>();
        var raw = ArenaHazards.Dot(player, effect, caster.Level, minion: false);
        var minionRaw = ArenaHazards.Dot(player, effect, caster.Level, minion: true);
        double end = start + duration;
        for (double due = Math.Min(start + MapDamageBeamSample, end);; due = Math.Min(due + MapDamageBeamSample, end))
        {
            if (!await WaitMonsterActionTime(player, id, caster, action, due)) return;
            double now = Math.Min(AreaTime(player), end);
            foreach (var peer in AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea).ToArray())
            {
                if (!players.TryGetValue(peer, out var exposure))
                    players[peer] = exposure = new() { Last = Math.Max(start, due - MapDamageBeamSample) };
                await ArenaHazards.Ground(peer, exposure, now, (at, minion) =>
                {
                    double dx = at.X - from.X, dy = at.Y - from.Y;
                    double along = dx * x + dy * y;
                    if (along < 0 || along > MapDamageBeamReach || Math.Abs(dy * x - dx * y) > width)
                        return DamagePacket.Empty;
                    if (peer.Layout.Sight is { } sight && ClientPathfinder.LineBelow(from, at, sight, 1)
                        || ClientPathfinder.Line(from, at).Any(peer.SightBarrier.Contains))
                        return DamagePacket.Empty;
                    return minion ? minionRaw : raw;
                }, () => ReferenceEquals(peer.Area, area) && MonsterActionCurrent(player, id, caster, action));
            }
            if (now >= end || due >= end) return;
        }
    }
}
