using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;

public static partial class Game
{
    const int LioneyeFlareCast = 10106;
    internal const int LioneyeFlareObject = 9841;

    internal static bool IsLioneyeFlare(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 7723 && effect == LioneyeFlareCast;

    internal static MonsterAttack BuildLioneyeFlare(SkillCatalog catalog, MonsterAttack raw) => raw with
    {
        Effect = LioneyeFlareCast, Range = 60, Ranged = true, StationaryAttack = true, Projectile = null,
        Seconds = catalog.CastTimeMs(LioneyeFlareCast) / 1000d,
    };

    static async Task RunLioneyeFlare(Player player, uint id, SpawnedMonster boss, int action, double start, double seconds,
        (int X, int Y) origin, (int X, int Y) aim)
    {
        if (ClientTables.TableOrNull("GeometryTrigger") is not { } triggers
            || triggers.Row(15) is not { } placements
            || ClientTables.TableOrNull("MiscObjects")?.Row(301)?.TextOrNull("EffectVirtualPath") is not { } path
            || QuestObjectTypes.Find(path) is not { } type || !QuestObject.CanSerialize(type.Components)
            || QuestObject.TransitionableIndex(type.Components) is not (>= 0 and <= byte.MaxValue and var component)) return;

        var instance = player.Instance;
        var area = player.Area;
        var flares = new List<(uint Id, (int X, int Y) At)>();
        var visuals = new StagedAttack(area, world => ArenaHazards.RetireObjects(world, [.. flares.Select(f => f.Id)]));
        bool Casting() => MonsterActionCurrent(player, id, boss, action);
        bool Present(Player peer) => MonsterPresent(peer, id, boss) && !StagedAttack.HeldGeneral(boss);
        bool scheduled = false;
        try
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, boss, action, start + seconds * (1.24737 / 3)))) return;
            int count = Math.Clamp(placements.Int("__col11"), 1, 12);
            var center = ArenaHazards.Toward(origin, aim, placements.Int("__col7"));
            double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
            for (int i = 0; i < count; i++)
            {
                double angle = heading + i * Math.Tau / count;
                double spacing = placements.Int("__col6") * (i % 2 + 2);
                var at = WalkableNear(player, (center.X + (int)Math.Round(spacing * Math.Cos(angle)),
                    center.Y + (int)Math.Round(spacing * Math.Sin(angle))));
                if (flares.Any(flare => flare.At == at) || player.Barrier.Contains(at)
                    || !player.Layout.WalkableFor(at.X, at.Y, 0)) continue;
                uint flareId = player.TakeObjectId();
                var flare = new QuestObject(at.X, at.Y, type.Components, TransitionState: 2);
                if (await SendWorldCreate(player, flareId, () => InstanceEntities.CreateObject(flareId,
                    InstanceEntities.ObjectTypeHash(path), flare.Blob()), null, still: Casting, wake: true, awaitBirth: false))
                    flares.Add((flareId, at));
            }

            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, boss, action, start + seconds * (2.27383 / 3)))) return;
            if (flares.Count == 0) return;
            foreach (var flare in flares)
                await SendWorldRecord(player, flare.Id, InstanceEntities.TransitionableUpdate(flare.Id, (byte)component, 3),
                    null, still: Casting);
            if (!Casting()) return;

            double lasting = 0;
            for (int lane = 0; lane < 2; lane++)
            {
                if (triggers.Row(16 + lane) is not { } trigger
                    || Monsters.Find((7724 + lane).ToString()) is not { } daemon
                    || ClientTables.TableOrNull("EffectDrivenSkill")?.Row(11 + lane) is not { } strike) continue;
                int effect = trigger.Int("GrantedEffect");
                double span = trigger.Int("__col4") / 1000d;
                lasting = Math.Max(lasting, span);
                var hit = BossKits.TriggeredHit(player, boss, daemon, effect) with { Ranged = true };
                var art = ClientTables.TableOrNull("MiscAnimated")?.Row(strike.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile");
                double radius = strike.Int("__col18") * boss.Effects.AreaScaleFactor;
                int shots = Math.Min(flares.Count, trigger.Int("__col11"));
                for (int shot = 0; shot < shots; shot++)
                {
                    var flare = flares[shot];
                    StagedAttack.After(player, span * (shot + 1) / (shots + 1), () => Strike(flare.At, hit, art, radius));
                }
            }
            RetireCastVisual(area, id, boss, visuals, lasting + .5);
            StagedAttack.After(player, lasting, async () =>
            {
                if (StagedAttack.Viewer(player, instance, area) is not { } viewer || !Present(viewer)) return;
                foreach (var flare in flares)
                    await SendWorldRecord(viewer, flare.Id, InstanceEntities.TransitionableUpdate(flare.Id, (byte)component, 4),
                        null, still: () => Present(viewer));
            });
            scheduled = true;
        }
        finally
        {
            if (!scheduled) visuals.Dispose();
        }

        async Task Strike((int X, int Y) at, MonsterAttack hit, string? art, double radius)
        {
            if (StagedAttack.Viewer(player, instance, area) is not { } viewer || !Present(viewer)) return;
            await PlaceMonsterMarker(viewer, id, boss, hit with { AreaRadius = radius },
                new MonsterDelayedStrike(.3, art, null, 0, StrikesTogether: false), at);
        }
    }
}
