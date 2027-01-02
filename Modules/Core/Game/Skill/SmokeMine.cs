using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const string SmokeMineEffect = "SmokeMine";
    public const int SmokeMineCloudRadius = 18;
    public static ushort SmokeMineSpeedRow { get; private set; }
    static Dictionary<int, (string Ao, int ArtRadius)> SmokeMineArt = [];

    sealed class SmokeMineSpeed
    {
        public Buff? Display;
    }

    static readonly PlayerEffectTable<SmokeMineSpeed> SmokeMineSpeedBuffs = new();

    static void LoadSmokeMineData()
    {
        SmokeMineSpeedRow = BuffRow("smoke_mine_movement_speed", 233);
        if (!ClientTables.Has("GroundEffects") || !ClientTables.Has("GroundEffectTypes")) return;
        int? smoke = ClientTables.Table("GroundEffectTypes").Where(row => row.Text("Id") == "Smoke")
            .Select(row => (int?)row.Index).FirstOrDefault();
        if (smoke is null) return;
        SmokeMineArt = ClientTables.Table("GroundEffects")
            .Where(row => row.IntOrNull("GroundEffectTypesKey") == smoke && row.Int("__col2") == 2)
            .Select(row => (Variation: row.Int("__col1"), Ao: row.Texts("AOFile").FirstOrDefault(), Radius: row.Int("__col4")))
            .Where(art => !string.IsNullOrEmpty(art.Ao))
            .ToDictionary(art => art.Variation, art => (art.Ao!, art.Radius));
    }

    static void TriggerSmokeMine(Player player, PlacedSkills.Placed mine, double now, WorldRecordBuilder bytes)
    {
        var from = player.Walk.Position(now);
        var to = mine.At;
        var owner = CharacterPlayerStats(player);
        int Own(uint stat) => mine.Own.GetValueOrDefault(stat);
        int Owner(uint stat) => owner.GetValueOrDefault(stat);
        PlacedActionRecords(bytes, mine.Id, to, from, 0x4000, 0xffff, player.MonsterOrderFlags);

        // Walls prevent the teleport, but the detonation still releases smoke at both ends.
        if (from != to && player.PendingTransfer is null && Owner(Stat.YourMovementSkillsAreDisabled) == 0
            && player.Layout.WalkableFor(to.X, to.Y, 1) && !player.Barrier.Contains(to)
            && !ClientPathfinder.ObjectBlocks(player.Blockers, to.X, to.Y, LivingCollision.PlayerSize + 1, LivingCollision.PlayerSize + 4)
            && ClientPathfinder.Line(from, to).All(cell => !player.SightBarrier.Contains(cell)
                && (player.Layout.Sight?.Invoke(cell.X, cell.Y) ?? (player.Layout.WalkableFor(cell.X, cell.Y, 0) ? 1 : 0)) >= 1))
        {
            player.Walk.TeleportForSkill(to.X, to.Y, now);
            bytes.World(player.Id, InstanceProtocol.Teleport(player.Id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ), "Smoke Mine teleport");
        }

        double cloudSeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration),
            Owner, Own, SkillDurationModifiers.Kinds.Secondary);
        if (cloudSeconds > 0)
        {
            int radius = SkillRadius(player, SmokeMineCloudRadius, mine.Own, spell: true, mine.Effect, owner);
            AddSmokeMineCloudLocked(player, from, radius, now + cloudSeconds, Own(Stat.GroundSmokeArtVariation));
            if (to != from)
                AddSmokeMineCloudLocked(player, to, radius, now + cloudSeconds, Own(Stat.GroundSmokeArtVariation));
            PresentNearby(player);
        }

        long mineDuration = Own(Stat.AdditiveMineDurationModifiersApplyToBuffEffectDuration) != 0
            ? (long)Owner(Stat.MineDurationPlusPct) + Own(Stat.MineDurationPlusPct) : 0;
        double buffSeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Owner,
            stat => stat == Stat.SkillEffectDurationPlusPct ? ActorScale.Saturate(mineDuration + Own(stat)) : Own(stat),
            SkillDurationModifiers.Kinds.Buff) / RecipientEffectTime.Rate(1, Owner);
        int speed = Own(Stat.BaseMovementVelocityPlusPct);
        if (buffSeconds > 0 && speed > 0) GrantSmokeMineSpeed(player, mine, speed, buffSeconds);
    }

    public static void AddSmokeMineCloudLocked(Player player, (int X, int Y) at, int radius, double until, int variation)
    {
        const FlaskGrounds.Kind kind = FlaskGrounds.Kind.SmokeCloud;
        uint? art = SmokeMineArt.TryGetValue(variation, out var visual)
            ? QueueGroundArtLocked(player, visual, at, radius) : QueueGroundArtLocked(player, kind, at, radius);
        player.FlaskGrounds.Add(new(kind, at.X, at.Y, radius, until, art));
    }

    public static bool TryCompanionSmokeMineTeleport(Player player, SpawnedMonster source, (int X, int Y) from,
        (int X, int Y) to, double now)
    {
        if (from == to || player.PendingTransfer is not null || source.Effects[Stat.YourMovementSkillsAreDisabled] != 0
            || !player.Layout.WalkableFor(to.X, to.Y, Math.Max(1, LivingCollision.Size(source))) || player.Barrier.Contains(to)
            || !MeleeArcSight(player, from, to)) return false;
        source.Walk.Teleport(to.X, to.Y, now);
        return true;
    }

    static void GrantSmokeMineSpeed(Player player, PlacedSkills.Placed mine, int speed, double seconds)
    {
        var owner = player.Registration.Entity;
        if (!player.CanPublishToArea) return;
        var area = player.Area;
        var state = SmokeMineSpeedBuffs.GetValue(player, _ => new());
        var entity = new EntityId(player.Id);
        var stats = new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = speed };
        area.SetStatBuffForEntity(entity, owner, state, stats);
        ushort source = GemSkillEffects(player).Any(g => g.Id == mine.Skill && g.Effect == mine.Effect) ? mine.Skill : (ushort)0;
        var display = BuffRows.Spec(SmokeMineSpeedRow, player.Id, stats, seconds) with { SourceSkill = source };
        state.Display = display;
        area.Buffs.TrySetTimedGrant(player, display, owner);
        // The rule table may already have been emptied by the time a reload drops timers.
        void End() => RemoveSmokeMineSpeed(area, entity, owner, state, display);
        AfterSeconds(player, seconds, End, cancelled: End, recipient: owner);
    }

    static void ClearSmokeMineSpeed(Player player)
    {
        if (SmokeMineSpeedBuffs.TryGetValue(player, out var state) && state.Display is { } display)
            RemoveSmokeMineSpeed(player.Area, new(player.Id), player.Registration.Entity, state, display);
    }

    static void RemoveSmokeMineSpeed(GameArea area, EntityId id, Player.AreaRegistration owner,
        SmokeMineSpeed state, Buff display)
    {
        if (!ReferenceEquals(state.Display, display)) return;
        state.Display = null;
        area.RemoveStatBuff(id, state, owner);
        area.Buffs.ClearIfCurrent(id.Value, display);
    }
}
