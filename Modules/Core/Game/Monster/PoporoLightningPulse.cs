using static Game;

public static partial class MonsterSkills
{
    internal const int PoporoLightningPulse = 5993;

    static readonly double[] PoporoPulseFractions = [0, 1.25 / 3, 1.75 / 3, 2.0 / 3];

    static async Task PlayPoporoPulses(Player player, uint id, SpawnedMonster poporo, int action,
        MonsterSkillUse use, double start, double seconds)
    {
        const ushort row = 742;
        if (use.Seconds <= 0 || use.Stats.GetValueOrDefault(Stat.BaseLightningDamageResistancePct) >= 0) return;
        var area = player.Area;
        double radius = MapEssences.PulseRadius * poporo.Effects.AreaScaleFactor;
        foreach (double fraction in PoporoPulseFractions)
        {
            if (!await WaitMonsterActionTime(player, id, poporo, action, start + seconds * fraction)) return;
            double now = AreaTime(player);
            var from = poporo.Walk.Position(now);
            foreach (var peer in player.Frames.Players().Where(peer => ReferenceEquals(peer.Area, area)
                && !peer.Closed && !peer.LeavingArea && !peer.Paused && peer.Connection.PlayerSent
                && peer.PlayerLife > 0 && !InGracePeriod(peer)
                && Dist(from, peer.Walk.Position(now)) <= radius).ToArray())
                await AddPlayerDebuff(peer, row, id, use.Stats, use.Seconds);
        }
    }
}
