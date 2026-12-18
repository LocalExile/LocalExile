using static Game;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenarySmokeMine = 2802;

    sealed record HostileSmokeMine(uint Id, uint Owner, SpawnedMonster Caster, (int X, int Y) At,
        double LandAt, double TriggerAt, double Until, IReadOnlyDictionary<uint, int> Stats)
    {
        public bool Landed;
    }

    static readonly RuleTable<GameArea, Dictionary<uint, HostileSmokeMine>> MercenarySmokeMines = new();

    static async Task ThrowMercenarySmokeMine(Player player, uint id, SpawnedMonster caster, MonsterAttack attack,
        (int X, int Y) aim, int action)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenarySmokeMine, caster.Level).Stats;
        int WithCaster(uint key) => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + caster.Effects[key]);
        if (MonsterTrapSkill(player, id, attack, MercenarySmokeMine, caster.Level, stats) is not { } skill) return;
        double flight = PlacedFlightSeconds(true, WithCaster);
        var origin = (X: 0, Y: 0);
        HostileSmokeMine? mine = null;
        await SendWorldBatch(player, [], admission =>
        {
            if (!ReferenceEquals(player.Area, area) || !MonsterActionCurrent(player, id, caster, action)) return null;
            double now = AreaTime(player);
            origin = caster.Walk.Position(now);
            if (ClampPlacedThrowAim(player.Layout, origin, aim) is not { } at || player.Barrier.Contains(at)) return null;
            uint born = player.TakeObjectId();
            double land = now + Math.Min(flight, MineLandSeconds);
            mine = new(born, id, caster, at, land, land + PlacedArmSeconds,
                land + PlacedDurationSeconds(true, WithCaster), stats);
            MercenarySmokeMines.GetOrCreateValue(area)[born] = mine;
            var bytes = new WorldRecordBuilder(player, admission);
            area.Objects.RequireParent(born, id);
            bytes.Create(born, InstanceEntities.CreateObject(born, InstanceEntities.ObjectTypeHash(PlacedObjectPath(true, WithCaster)),
                new TrapMineObject(origin.X, origin.Y, true, [skill], PlacedObjectStats(true, flight), Team: 1).Blob()));
            bytes.Presentation(born, InstanceProtocol.EnterWakeZone(born));
            if (!player.Connection.LockstepClient)
                foreach (var record in PlacedThrowRecords(player, born, origin, at, flight)) bytes.Presentation(born, record);
            return bytes.Build();
        });
        if (mine is { } placed && player.Connection.LockstepClient)
            await SendWorldRecords(player, placed.Id,
                () => ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea
                    && MercenarySmokeMines.TryGetValue(area, out var mines) && mines.ContainsKey(placed.Id)
                    ? [.. PlacedThrowRecords(player, placed.Id, origin, placed.At, flight)] : null,
                "throw a mercenary's smoke mine after birth");
    }

    static async Task TickMercenarySmokeMines(Player player)
    {
        if (!IsMonsterRunner(player)) return;
        var area = player.Area;
        if (!MercenarySmokeMines.TryGetValue(area, out var mines) || mines.Count == 0) return;
        List<(HostileSmokeMine Mine, (int X, int Y) From)> detonated = [];
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            foreach (var (id, mine) in mines.ToArray())
            {
                var caster = mine.Caster;
                if (now >= mine.Until || !MonsterPresent(player, mine.Owner, caster) || caster.WorldHidden || !caster.Hostile)
                {
                    mines.Remove(id);
                    bytes.Remove(id);
                    continue;
                }
                if (!mine.Landed)
                {
                    if (now >= mine.LandAt)
                    {
                        mine.Landed = true;
                        PlacedLandRecords(id, mine.At, bytes);
                    }
                    continue;
                }
                if (MonsterDamageSuppressed(caster, now)) continue;
                if (now < mine.TriggerAt || !MercenarySkitterbotEnemyNearby(player, caster, mine.At, now)
                    || !TriggerMercenarySkitterbot(player, bytes, mine.Owner, caster, mine.At, now)) continue;
                var from = caster.Walk.Position(now);
                var at = mine.At;
                PlacedActionRecords(bytes, id, at, from, 0x4000, 0xffff, player.MonsterOrderFlags);
                if (from != at && caster.Effects[Stat.YourMovementSkillsAreDisabled] == 0
                    && player.Layout.WalkableFor(at.X, at.Y, Math.Max(1, LivingCollision.Size(caster)))
                    && !player.Barrier.Contains(at)
                    && ClientPathfinder.Line(from, at).All(cell => !player.SightBarrier.Contains(cell)
                        && (player.Layout.Sight?.Invoke(cell.X, cell.Y) ?? (player.Layout.WalkableFor(cell.X, cell.Y, 0) ? 1 : 0)) >= 1))
                {
                    caster.Walk.Teleport(at.X, at.Y, now);
                    bytes.World(mine.Owner, InstanceProtocol.Teleport(mine.Owner, at.X, at.Y,
                        worldZ: InstanceProtocol.FollowTerrainZ));
                }
                MonsterSkills.GrantMercenarySmokeMineSpeed(player, mine.Caster, mine.Owner, mine.Stats);
                mines.Remove(id);
                bytes.Remove(id);
                detonated.Add((mine, from));
            }
            return bytes.Count == 0 ? null : bytes.Build();
        });

        foreach (var (mine, from) in detonated)
        {
            if (GroundKindOf("Smoke", mine.Stats.GetValueOrDefault(Stat.GroundSmokeArtVariation)) is not { } kind) continue;
            var caster = mine.Caster;
            int Get(uint key) => ActorScale.Saturate((long)mine.Stats.GetValueOrDefault(key) + caster.Effects[key]);
            double radius = SkillArea.Radius(SmokeMineCloudRadius, Get, spell: true);
            double seconds = SkillDurationModifiers.Seconds(
                mine.Stats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration),
                key => caster.Effects[key], mine.Stats.GetValueOrDefault, SkillDurationModifiers.Kinds.Secondary);
            await PlaceHostileGround(player, mine.Owner, kind, Act9To10Encounters.EmptyStats, from, radius, seconds,
                combatParticipants: caster.CombatParticipants, expectedArea: area);
            if (mine.At != from)
                await PlaceHostileGround(player, mine.Owner, kind, Act9To10Encounters.EmptyStats, mine.At, radius, seconds,
                    combatParticipants: caster.CombatParticipants, expectedArea: area);
        }
    }

    internal static void RemoveMercenarySmokeMinesOnUnload()
    {
        foreach (var (area, mines) in MercenarySmokeMines)
        {
            ArenaHazards.RetireObjects(area, [.. mines.Keys]);
            mines.Clear();
        }
        MercenarySmokeMines.Clear();
    }
}

public static partial class MonsterSkills
{
    internal static void GrantMercenarySmokeMineSpeed(Player player, SpawnedMonster caster, uint owner, IReadOnlyDictionary<uint, int> native)
    {
        int speed = native.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
        if (speed <= 0) return;
        var effects = caster.Effects;
        long mineDuration = native.GetValueOrDefault(Stat.AdditiveMineDurationModifiersApplyToBuffEffectDuration) != 0
            ? (long)effects[Stat.MineDurationPlusPct] + native.GetValueOrDefault(Stat.MineDurationPlusPct) : 0;
        double seconds = SkillDurationModifiers.Seconds(native.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => effects[key],
            key => key == Stat.SkillEffectDurationPlusPct
                ? ActorScale.Saturate(mineDuration + native.GetValueOrDefault(key))
                : native.GetValueOrDefault(key),
            SkillDurationModifiers.Kinds.Buff);
        if (seconds <= 0) return;
        if (MonsterBuffs.TryGetValue(caster, out var buffs))
            for (int i = buffs.Active.Count - 1; i >= 0; i--)
            {
                var buff = buffs.Active[i];
                if (buff.Effect != MercenarySmokeMine) continue;
                buffs.Active.RemoveAt(i);
                player.Area.Buffs.Clear(owner, SmokeMineSpeedRow, owner, tag: buff.Buff);
            }
        ApplyBuff(player, owner, caster, owner,
            new(MonsterSkillShape.Self, SmokeMineSpeedRow, seconds,
                new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = speed }), MercenarySmokeMine);
    }
}
