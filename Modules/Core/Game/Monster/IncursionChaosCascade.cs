using GameServer.Core.World;

public static partial class Game
{
    // IncursionMeteorUpheavalUltimate uses AbberathMeteorUpheaval art 2.
    // Its ten-cell spike base also sets the spacing before radius modifiers.
    const int UpheavalBase = 10;
    internal const int ChaosCascade = 8439, ChaosUpheaval = 6750;

    internal static MonsterAttack IncursionUpheaval(SkillCatalog catalog, byte level, MonsterAttack raw)
    {
        var stats = GolemData.Skill(catalog, ChaosUpheaval, level).Stats;
        var conversion = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos,
            stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos));
        return raw with
        {
            AreaRadius = SkillArea.Radius(UpheavalBase, stats.GetValueOrDefault, spell: true),
            Damage = MonsterModEffects.ConvertHit(raw.Damage, conversion).Round(),
        };
    }

    internal static async Task IncursionChaosCascade(Player player, uint id, SpawnedMonster monster, int action,
        ushort sequence, (int X, int Y) from, (int X, int Y) aim, MonsterAttack trigger, MonsterAttack payload)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, ChaosCascade, monster.Level) is not { } cascade
            || NativeMonsterSkillStats(catalog, ChaosUpheaval, monster.Level) is not { } upheaval) return;
        int arms = 1 + cascade.GetValueOrDefault(Stat.TriggerCascadeNumberOfArms);
        int angle = cascade.GetValueOrDefault(Stat.TriggerCascadeAngleBetweenArms);
        int offset = cascade.GetValueOrDefault(Stat.TriggerCascadeArmAngleOffset);
        int distance = cascade.GetValueOrDefault(Stat.TriggerCascadeB) * cascade.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes)
            + cascade.GetValueOrDefault(Stat.TriggerCascadeC);
        int spikes = upheaval.GetValueOrDefault(Stat.UpheavalNumberOfSpikes);
        if (distance <= 0 || spikes <= 0 || !await TriggerAt(player, id, monster, action, sequence, trigger, from, aim))
            return;

        // 141c61cf0: rotate the first (backward) spike around the caster.
        // The nine arms at 72 degrees revisit four of the same five cells.
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        var attack = payload with { AreaRadius = payload.AreaRadius * monster.Effects.AreaScaleFactor };
        HashSet<(int X, int Y)> fired = [];
        HashSet<(int X, int Y, int Ms)> placed = [];
        HashSet<uint> hitOnce = [];
        const int spacing = UpheavalBase * 3 / 2;
        int Ground(int x, int y) => player.Layout.Ground?.Invoke(x, y) ?? (player.Layout.Walkable?.Invoke(x, y) == false ? 0 : 1);
        for (int arm = 0; arm < arms; arm++)
        {
            var (dy, dx) = Math.SinCos(facing + (offset + angle * arm) * Math.PI / 180);
            var start = CascadeCell(from, dx, dy, -distance);
            if (!fired.Add(start) || Ground(start.X, start.Y) == 0) continue;
            if (!await TriggerAt(player, id, monster, action, sequence, payload, from, start)) return;

            // 1419e8180: truncate before multiplying, trace on ground layer 0
            // and recompute the number of inward steps from the clear length.
            int factor = (int)(spacing * spikes / Dist(start, from));
            var target = (start.X + (from.X - start.X) * factor, start.Y + (from.Y - start.Y) * factor);
            ClientPathfinder.LineBelow(start, target, Ground, 1, out var end);
            int steps = 1 + (int)(Dist(start, end) / spacing);
            // 1419e8500 / 1419e8580: the initial spike lands at 630 ms, then
            // 100 ms to the first advance and 125 ms per subsequent step.
            for (int i = 0; i <= steps; i++)
            {
                int ms = i == 0 ? 630 : 730 + (i - 1) * 125;
                int x = start.X + (end.X - start.X) * i / steps;
                int y = start.Y + (end.Y - start.Y) * i / steps;
                if (placed.Add((x, y, ms)))
                    await PlaceMonsterMarker(player, id, monster, attack, new(ms / 1000d, null, null, 0, false), (x, y), sequence: sequence, hitOnce: hitOnce);
            }
        }
    }
}
