public static partial class Game
{
    // EmptyActionTriggerTriggerCascade plays the Architect's clip. The nested
    // cascade fans the delayed triggers around the original target (variation 1).
    internal const int ArchitectLightning = 7930, LightningCascade = 8438;
    internal const int LightningTrigger = 7812, SparkDaemon = 7816;

    internal static async Task IncursionLightningCascade(Player player, uint id, SpawnedMonster monster, int action,
        ushort sequence, double contact, (int X, int Y) from, (int X, int Y) aim,
        MonsterAttack trigger, MonsterAttack bolt, MonsterAttack summon)
    {
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, LightningCascade, monster.Level) is not { } cascade
            || NativeMonsterSkillStats(catalog, LightningTrigger, monster.Level) is not { } stats) return;
        int count = cascade.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes);
        int distance = cascade.GetValueOrDefault(Stat.TriggerCascadeB) * count;
        int stride = cascade.GetValueOrDefault(Stat.TriggerCascadeA);
        int arms = 1 + cascade.GetValueOrDefault(Stat.TriggerCascadeNumberOfArms);
        double gap = cascade.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        double delay = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (count <= 0 || distance <= 0 || arms <= 0 || delay <= 0
            || !await WaitMonsterActionTime(player, id, monster, action, contact)
            || !await TriggerAt(player, id, monster, action, sequence, trigger, from, aim)) return;

        // 3.29.3d 0x141c61cf0 tries both ends of a diameter before drawing
        // another bearing. Rotate the chosen arm and step back toward the aim.
        var random = new AnimationVariantSelector.NativeRandom([sequence, 1u, id, 0, 0, 0, 0, 0]);
        double bearing = 0;
        bool Ground((int X, int Y) cell) => cell.X >= 0 && cell.Y >= 0
            && cell.X < player.Layout.GridW && cell.Y < player.Layout.GridH
            && (player.Layout.Ground?.Invoke(cell.X, cell.Y) > 0
                || player.Layout.Ground is null && player.Layout.Walkable?.Invoke(cell.X, cell.Y) != false);
        for (int attempt = 0; attempt < 10; attempt++)
        {
            bearing = random.Range(0, MathF.Tau);
            var (dx, dy) = Math.SinCos(bearing);
            if (Ground(CascadeCell(aim, dx, -dy, distance))) break;
            bearing += Math.PI;
            if (Ground(CascadeCell(aim, -dx, dy, distance))) break;
        }

        double angle = cascade.GetValueOrDefault(Stat.TriggerCascadeAngleBetweenArms) * Math.PI / 180;
        double radius = bolt.AreaRadius * monster.Effects.AreaScaleFactor;
        for (int i = 0; i < count; i++)
        {
            if (i > 0 && !await WaitMonsterActionTime(player, id, monster, action, contact + gap * i)) return;
            for (int arm = 0; arm < arms; arm++)
            {
                var (dx, dy) = Math.SinCos(bearing + arm * angle);
                var cell = CascadeCell(aim, dx, -dy, distance - stride * i);
                if (!Ground(cell)) continue;
                if (!await TriggerAt(player, id, monster, action, sequence, bolt, cell, cell)) return;
                await MonsterAreaHit(player, id, monster, bolt, action, cell, radius, sequence);
                // Each delayed trigger owns one independent spark nova. Keep the
                // origin in the area when the player who drew the cast leaves.
                ushort seed = unchecked((ushort)(sequence + i * arms + arm));
                await PlaceMonsterMarker(player, id, monster, summon, new(delay, null, null, 0, false), cell, sequence: seed);
            }
        }
    }
}
