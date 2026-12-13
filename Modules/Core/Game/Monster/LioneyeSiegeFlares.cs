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
            || QuestObject.TransitionableIndex(type.Components) is not (>= 0 and var component)) return;

        var instance = player.Instance;
        var flares = new List<(uint Id, (int X, int Y) At)>();
        bool scheduled = false;
        try
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * (1.24737 / 3))) return;
            int count = Math.Clamp(placements.Int("__col11"), 1, 12);
            var center = ArenaHazards.Toward(origin, aim, placements.Int("__col7"));
            double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
            for (int i = 0; i < count; i++)
            {
                double angle = heading + i * Math.Tau / count;
                double spacing = placements.Int("__col6") * (i % 2 + 2);
                var at = WalkableNear(player, (center.X + (int)Math.Round(spacing * Math.Cos(angle)),
                    center.Y + (int)Math.Round(spacing * Math.Sin(angle))));
                if (flares.Any(flare => flare.At == at)) continue;
                uint flareId = player.TakeObjectId();
                var flare = new QuestObject(at.X, at.Y, type.Components, TransitionState: 2);
                if (await SendWorldCreate(player, flareId, InstanceEntities.CreateObject(flareId,
                    InstanceEntities.ObjectTypeHash(path), flare.Blob()), null))
                    flares.Add((flareId, at));
            }

            if (!await WaitMonsterActionTime(player, id, boss, action, start + seconds * (2.27383 / 3))) return;
            foreach (var flare in flares)
                await SendWorldRecord(player, flare.Id, InstanceEntities.TransitionableUpdate(flare.Id, (byte)component, 3), null);

            double lasting = 0;
            for (int lane = 0; lane < 2; lane++)
            {
                if (triggers.Row(16 + lane) is not { } trigger
                    || Monsters.Find((7724 + lane).ToString()) is not { } daemon
                    || ClientTables.TableOrNull("EffectDrivenSkill")?.Row(11 + lane) is not { } strike) continue;
                int effect = trigger.Int("GrantedEffect");
                double span = trigger.Int("__col4") / 1000d;
                lasting = Math.Max(lasting, span);
                var raw = BossKits.AttackFor(player, daemon, boss.Level, effect, 0);
                var hit = raw with
                {
                    Effect = effect, Ranged = true,
                    Damage = boss.Effects.Hit(raw.Damage, boss.Level, raw.SkillPhysicalToCold),
                };
                var art = ClientTables.TableOrNull("MiscAnimated")?.Row(strike.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile");
                double radius = strike.Int("__col18") * boss.Effects.AreaScaleFactor;
                int shots = Math.Min(flares.Count, trigger.Int("__col11"));
                for (int shot = 0; shot < shots; shot++)
                {
                    var flare = flares[shot];
                    SendAfter(player, span * (shot + 1) / (shots + 1), () => Strike(flare.At, hit, art, radius));
                }
            }
            SendAfter(player, lasting, async () =>
            {
                if (!ReferenceEquals(player.Instance, instance)) return;
                foreach (var flare in flares)
                    await SendWorldRecord(player, flare.Id, InstanceEntities.TransitionableUpdate(flare.Id, (byte)component, 4), null);
                SendAfter(player, .5, RemoveFlares);
            });
            scheduled = true;
        }
        finally
        {
            if (!scheduled) await RemoveFlares();
        }

        async Task Strike((int X, int Y) at, MonsterAttack hit, string? art, double radius)
        {
            bool Current() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss) && !boss.Dead;
            if (!Current()) return;
            await PlaceMonsterMarker(player, id, boss, hit with { AreaRadius = radius },
                new MonsterDelayedStrike(.3, art, null, 0, StrikesTogether: false), at);
        }

        async Task RemoveFlares()
        {
            if (!ReferenceEquals(player.Instance, instance)) return;
            foreach (var flare in flares)
                await SendWorldRemoval(player, flare.Id, null);
        }
    }
}
