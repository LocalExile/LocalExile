using System.Numerics;
using GameServer.Core.World;

public static partial class Game
{
    const int MercenaryPhysicalTectonicSlam = 8975, MercenaryTectonicSlam = 8976;
    internal static bool IsMercenaryTectonicSlam(int? effect) => effect is MercenaryPhysicalTectonicSlam or MercenaryTectonicSlam;


    static readonly RuleTable<SpawnedMonster, TectonicCadence> MercenarySlamCadences = new();

    static async Task ReleaseMercenaryTectonicSlam(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        int effect, int action, ushort sequence, (int X, int Y) from, (int X, int Y) aim)
    {
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area) && source.Hostile && MonsterPresent(player, id, source)
            && !MonsterDamageSuppressed(source, AreaTime(player));
        var stats = GolemData.Skill(SkillsFor(player), effect, source.Level).Stats;
        int Get(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + source.Effects[key]);
        var paths = new List<TectonicFissures.Path>();
        double start = 0;
        await SendWorldRecord(player, id, () =>
        {
            if (!Current() || !MonsterActionCurrent(player, id, source, action)) return null;
            start = AreaTime(player);
            int held = MonsterCharges.TryGetValue(source, out var charges) && start < charges.EnduranceUntil
                ? charges.Endurance : 0;
            var cadence = MercenarySlamCadences.GetValue(source, _ => new());
            if (cadence.Advance()) SpendMonsterChargeLocked(area, id, source, ChargeType.Endurance, start);
            int chance = Get(Stat.TectonicSlamSideCrackAdditionalChancePct)
                + Get(Stat.TectonicSlamSideCrackAdditionalChance1PctPer2StatValue) / 2
                + held * Get(Stat.TectonicSlamSideCrackAdditionalChancePctPerEnduranceCharge);
            int areaPct = held * Get(Stat.ActiveSkillAreaOfEffectPlusPctFinalPerEnduranceCharge);
            double scale = SkillArea.RadiusMultiplier(areaPct) * (100 + SkillArea.RadiusPercent(Get, spell: false)) / 100d;
            float Size(int increased) => (float)(scale * SkillArea.RadiusMultiplier(increased));
            paths = TectonicFissures.Plan(from, aim, sequence, id, 0, chance, false, Size);
            return null;
        });
        if (paths.Count == 0) return;

        var origin = new Vector2(from.X, from.Y);
        double reach = paths.Max(path => Math.Max(Vector2.Distance(origin, path.Origin), Vector2.Distance(origin, path.End))
            + (path.ScanWidth + path.SectionLength) / 2 + LivingCollision.PlayerSize + 5);
        double duration = paths.Max(path => path.Ends);
        int Trace(int x, int y) => player.Barrier.Contains((x, y)) ? 0
            : player.Layout.Sight?.Invoke(x, y) ?? (player.Layout.WalkableFor(x, y, 0) ? 1 : 0);
        SendAfter(player, 0, async () =>
        {
            var struck = new HashSet<uint>();
            double elapsed = -TickSeconds;
            while (elapsed < duration)
            {
                double previous = elapsed;
                elapsed = Math.Min(elapsed + TickSeconds, duration);
                await AreaDelay(player, Math.Max(0, start + elapsed - AreaTime(player)));
                if (!Current()) return;
                var peers = AreaPlayers(player).ToArray();
                var targets = MercenaryCombatTargets(peers, area, source, AreaTime(player)).Select(target => target.Id).ToHashSet();
                bool Coverage((int X, int Y) at) => paths.Any(path => TectonicFissures.Covers(path, previous, elapsed, at)
                    && !ClientPathfinder.LineBelow(((int)path.Origin.X, (int)path.Origin.Y), at, Trace, 1));
                foreach (var peer in peers)
                    await MonsterPeerAreaHit(peer, area, id, source, attack, from, reach, sequence,
                        hitOnce: struck, coverage: Coverage, current: Current, targets: targets);
            }
        });
    }
}
