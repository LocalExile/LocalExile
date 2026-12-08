using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int GeyserCast = 7998, GeyserBlast = 6932, GeyserQuietBlast = 6933;
    const int PlaceGeyser = 9824, TriggerGeyser = 9778;
    const string GeyserType = "Metadata/Monsters/ProtoVaal/ProtoVaalMapBossGeyser";

    internal static bool LithomancerGeyser(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 7526 && effect is GeyserCast or PlaceGeyser or TriggerGeyser or GeyserBlast or GeyserQuietBlast;

    static async Task RunLithomancerGeysers(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) aim, double start, double duration, ushort sequence)
    {
        var area = player.Area;
        List<(uint Id, (int X, int Y) At, byte Component, int Blast)> geysers = [];
        (int X, int Y)[] offsets = [(0, 0), (-15, 0), (13, 8), (4, -15)];
        try
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, start + duration * .18)) return;
            for (int slot = 0; slot < offsets.Length; slot++)
            {
                string type = slot == 0 ? GeyserType : GeyserType + (slot + 1);
                if (QuestObjectTypes.Find(type) is not { } info
                    || !QuestObject.CanSerialize(info.Components, haveStateMachine: true)
                    || QuestObject.TransitionableIndex(info.Components) is not (>= 0 and var component)) continue;
                var offset = offsets[slot];
                var at = CampaignBossHelpers.WalkableNear(player, (aim.X + offset.X, aim.Y + offset.Y));
                if (geysers.Any(geyser => geyser.At == at)) continue;
                uint objectId = player.TakeObjectId();
                var obj = new QuestObject(at.X, at.Y, info.Components)
                {
                    Awake = true, StateMachine = new([1], 0, ["animate"]),
                };
                if (await SendWorldCreate(player, objectId, InstanceEntities.CreateObject(objectId,
                    InstanceEntities.ObjectTypeHash(type), obj.Blob()), "[High Lithomancer] dormant geyser"))
                    geysers.Add((objectId, at, (byte)component, slot == 0 ? GeyserBlast : GeyserQuietBlast));
            }

            var skills = SkillsFor(player);
            double warning = skills.CastTimeMs(TriggerGeyser) / 1000d;
            double detonate = start + duration * .9;
            if (!await WaitMonsterActionTime(player, id, boss, action, detonate - warning)) return;
            foreach (var geyser in geysers)
                await SendWorldRecord(player, geyser.Id, InstanceEntities.TransitionableUpdate(geyser.Id, geyser.Component, 2),
                    "[High Lithomancer] geyser detonates", () => MonsterActionCurrent(player, id, boss, action));

            if (!await WaitMonsterActionTime(player, id, boss, action, detonate)) return;
            foreach (var geyser in geysers)
            {
                if (boss.Kit.FirstOrDefault(skill => skill.Effect == geyser.Blast) is not { } hit) continue;
                double radius = (hit.Attack.AreaRadius > 0 ? hit.Attack.AreaRadius : 12) * boss.Effects.AreaScaleFactor;
                await MonsterAreaHit(player, id, boss, hit.Attack with { AreaHitsAllPlayers = true },
                    action, geyser.At, radius, sequence);
            }
        }
        finally
        {
            if (ReferenceEquals(player.Area, area))
                foreach (var geyser in geysers)
                    await SendWorldRemoval(player, geyser.Id, null);
        }
    }
}
