using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Ahuatotli, the Blind blood meteor skill ids
    internal const int AhuatotliSpawnBloodMeteors = 9948;
    internal const int AhuatotliFireBloodMeteors = 9949;

    // Projectile profile for blood meteors
    internal const string DelveBloodMeteorPath = "Metadata/Projectiles/DelveBloodMeteor";

    // Own choices for the arena and barrage: client tables give no values. With the barrage's scatter of 0 to 11 cells
    // around one aim and the landing radius of 10 (BossKits), a player who stands still is under most of its meteors,
    // each hitting on its own.
    private const int ArenaMeteorsMinCells = 10;
    private const int ArenaMeteorsMaxCells = 50;
    private const int BarrageMeteorsMaxCells = 12;

    internal static bool AhuatotliBloodMeteors(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 7072 && (effect == AhuatotliSpawnBloodMeteors || effect == AhuatotliFireBloodMeteors);

    internal static async Task PlayAhuatotliBloodMeteors(Player player, uint id, SpawnedMonster boss, int action,
        MonsterAttack attack, double baseCast)
    {
        if (baseCast <= 0 || attack.Projectile is not { } shot) return;

        // Determine which skill this is and get its count
        bool isSpawn = attack.Effect == AhuatotliSpawnBloodMeteors;
        bool isFire = attack.Effect == AhuatotliFireBloodMeteors;
        if (!isSpawn && !isFire) return;

        // Get the skill's count from its own stat
        // (number_of_blood_meteors_to_create or number_of_blood_meteors_to_fire)
        var skill = GolemData.Skill(SkillsFor(player),
            isSpawn ? AhuatotliSpawnBloodMeteors : AhuatotliFireBloodMeteors, boss.Level).Stats;
        int count = skill.GetValueOrDefault(
            isSpawn ? Stat.NumberOfBloodMeteorsToCreate : Stat.NumberOfBloodMeteorsToFire);

        if (count <= 0) return;
        // As the spirals: added projectiles join the total once (the kit's shot holds the permanent ones), and each
        // release is one meteor.
        count = MonsterVolleyCount(boss, count + shot.Count - 1, skill);

        var payload = attack with { Use = null, Projectile = shot with { Count = 1 } };

        // Send the cast action once, as the generic path does. The meteors are booked at its send gate: the target may
        // die or leave before the send returns, and the others in the area still get them.
        (int X, int Y) from = default, aim = default;
        double start = 0, seconds = 0;
        ushort sequence = 0;
        await SendMonsterAction(player, id, boss, action, () =>
        {
            if (MonsterSwingOrderLocked(player, boss, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            (from, aim, sequence) = (order.From, order.Player, order.Sequence);
            (start, seconds) = (order.StartedAt, order.Seconds);
            BookMeteors();
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, aim.X, aim.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags);
        }, $"0x01ab monster 0x{id:x} ({boss.Label}) uses blood meteor skill 0x{attack.SkillId:x4}" +
            $", {attack.Seconds:0.00} s");

        void BookMeteors()
        {
            // Release each meteor at evenly spaced times
            for (int i = 0; i < count; i++)
            {
                double release = start + (i + 0.5) / count * seconds;

                // Get a walkable position for this meteor
                (int X, int Y) target;
                if (isSpawn)
                {
                    // SpawnBloodMeteors: the skill's count, spread around the arena
                    double angle = i * 2 * Math.PI / count;
                    // Add jitter from AreaRng
                    double jitter = AreaRng(player).NextDouble();
                    double distance = ArenaMeteorsMinCells + (ArenaMeteorsMaxCells - ArenaMeteorsMinCells) * jitter;
                    int targetX = from.X + (int)Math.Round(Math.Cos(angle) * distance);
                    int targetY = from.Y + (int)Math.Round(Math.Sin(angle) * distance);
                    target = CampaignBossHelpers.WalkableNear(player, (targetX, targetY));
                }
                else
                {
                    // FireBloodMeteors: barrage scattered all around the aim
                    double jitter = AreaRng(player).NextDouble();
                    int distance = (int)(BarrageMeteorsMaxCells * jitter);
                    double angle = AreaRng(player).NextDouble() * 2 * Math.PI;
                    int targetX = aim.X + (int)Math.Round(Math.Cos(angle) * distance);
                    int targetY = aim.Y + (int)Math.Round(Math.Sin(angle) * distance);
                    target = CampaignBossHelpers.WalkableNear(player, (targetX, targetY));
                }

                // The release outlives the target's session, and in a party each landing is shared (StagedMortar).
                ScheduleStagedShot(player, id, boss, payload, payload.Projectile!, action,
                    target, release, sequence, releasedFrom: from);
            }
        }
    }
}
