using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class SinPurgerGroundBeams
{
    const int Cast = 10101, Spawn = 9839, Detonate = 9657, Impact = 9256;
    const double CastTime = 3, Contact = .799500, Detonation = 2.259;
    const string ObjectType = "Metadata/Monsters/LegionLeague/Templar/LegionTemplarGroundMarker";
    const string MarkerArt = "Metadata/Effects/Spells/monsters_effects/League_Legion/Templar/multibeamgeyser/marker.ao";
    static readonly StateMachineData Idle = new([0], 0, ["disappear"]);

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7777 && effect == Cast;
    internal static bool IsPayload(int effect) => effect is Spawn or Detonate or Impact;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, ushort skill) =>
        BossKits.AttackFor(player, variety, level, Cast, skill) with
        {
            Effect = Cast, Damage = DamagePacket.Empty, Range = 50, Seconds = CastTime,
            Spell = true, Ranged = true, Use = null, CannotBeStunnedDuringAction = true,
        };

    internal static async Task Play(Player player, uint id, SpawnedMonster purger, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double seconds)
    {
        var tables = ClientTables.TableOrNull("MiscAnimated");
        if (purger.Variety is not { } variety
            || ClientTables.TableOrNull("GeometryTrigger")?.Row(11) is not { } trigger
            || trigger.Int("GrantedEffect") != Spawn
            || ClientTables.TableOrNull("SpawnObject")?.Row(20) is not { } spawn
            || !spawn.Ints("MiscObjects").Contains(296)
            || ClientTables.TableOrNull("MiscObjects")?.Row(296)?.TextOrNull("EffectVirtualPath") != ObjectType
            || ClientTables.TableOrNull("ExecuteGEAL")?.Row(31) is not { } release
            || release.TextOrNull("Id") != "32" || !release.Texts("MetadataIDs").Contains(ObjectType)
            || ClientTables.TableOrNull("GeometryAttack")?.Row(225) is not { } shape) return;

        var instance = player.Instance;
        var area = player.Area;
        bool Present(Player peer) => ReferenceEquals(peer.Instance, instance) && ReferenceEquals(peer.Area, area)
            && !peer.Closed && !peer.LeavingArea;
        IEnumerable<Player> Viewers() => instance.Presence.PlayersExcept(player.Id).Prepend(player).Where(Present);
        bool Current() => Present(player) && MonsterActionCurrent(player, id, purger, action);
        int count = Math.Clamp(trigger.Int("__col3"), 1, 16);
        double deployAt = start + seconds * Contact / CastTime;
        double span = trigger.Int("__col4") / 1000d;
        var direction = GroundSlamWave.Direction(origin, aim);
        var markers = new List<(uint Id, (int X, int Y) At, int Transition)>();
        var effects = new List<CampaignBossHelpers.TimedEffect>();
        var type = QuestObjectTypes.Find(ObjectType);
        int transition = type is not null && QuestObject.CanSerialize(type.Components, haveStateMachine: true)
            ? QuestObject.TransitionableIndex(type.Components) : -1;
        string? wave = tables?.Row(release.Ints("MiscAnimated").FirstOrDefault())?.TextOrNull("AOFile");
        string? geyser = tables?.Row(shape.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile");
        var hit = BossKits.AttackFor(player, variety, purger.Level, Impact, 0) with { Effect = Impact, Spell = true };
        double radius = shape.Int("__col6") * purger.Effects.AreaScaleFactor;

        bool queued = false;
        try
        {
            for (int point = 0; point < count; point++)
            {
                if (!await WaitMonsterActionTime(player, id, purger, action, deployAt + span * point / count)) return;
                double angle = point * Math.Tau / count + Math.Atan2(direction.Y, direction.X);
                double reach = (point % 2 == 0 ? .35 : .65) * trigger.Int("__col7");
                var at = (X: aim.X + (int)Math.Round(reach * Math.Cos(angle)),
                    Y: aim.Y + (int)Math.Round(reach * Math.Sin(angle)));
                if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
                if (type is not null && transition is >= 0 and <= byte.MaxValue)
                {
                    uint entity = player.TakeObjectId();
                    var body = new QuestObject(at.X, at.Y, type.Components) { StateMachine = Idle };
                    if (await SendWorldCreate(player, entity, () => InstanceEntities.CreateObject(entity,
                        InstanceEntities.ObjectTypeHash(ObjectType), body.Blob()), null, still: Current, wake: true, awaitBirth: false))
                        markers.Add((entity, at, transition));
                }
                else
                {
                    uint entity = await CampaignBossHelpers.SpawnTimedEffect(player, effects, at, MarkerArt, start + seconds);
                    markers.Add((entity, at, -1));
                }
            }

            double waveAt = start + seconds * Detonation / CastTime;
            if (!await WaitMonsterActionTime(player, id, purger, action, waveAt)) return;
            double triggerDelay = release.Int("__col2") / 1000d;
            var center = purger.Walk.Position(AreaTime(player));
            if (wave is not null)
                await CampaignBossHelpers.SpawnTimedEffect(player, effects, center, wave, waveAt + triggerDelay);

            double limit = release.Int("__col5");
            queued = true;
            SendAfter(player, triggerDelay, async () =>
            {
                if (Viewers().FirstOrDefault() is not { } viewer) return;
                try
                {
                    bool SourcePresent() => MonsterPresent(viewer, id, purger);
                    if (!SourcePresent()) return;
                    foreach (var marker in markers.Where(m => ArenaHazards.Distance(m.At, center) <= limit))
                    {
                        if (marker.Transition >= 0)
                            await SendWorldRecord(viewer, marker.Id, InstanceEntities.TransitionableUpdate(marker.Id, (byte)marker.Transition, 2), null);
                        if (geyser is not null)
                            await CampaignBossHelpers.SpawnTimedEffect(viewer, effects, marker.At, geyser, AreaTime(viewer) + .5);
                        foreach (var peer in Viewers())
                            await ArenaHazards.Hit(peer, id, purger, hit, at => ArenaHazards.Distance(at, marker.At) <= radius, SourcePresent);
                    }
                }
                finally
                {
                    SendAfter(viewer, .5, Cleanup);
                }
            });
        }
        finally
        {
            if (!queued) await Cleanup();
        }

        async Task Cleanup()
        {
            if (Viewers().FirstOrDefault() is not { } peer) return;
            foreach (var marker in markers.Where(m => m.Transition >= 0))
                await SendWorldRemoval(peer, marker.Id);
            await CampaignBossHelpers.ClearAllEffects(peer, effects);
        }
    }
}
