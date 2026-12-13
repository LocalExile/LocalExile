using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;

public static partial class Game
{
    const int SprigganPodEffect = 12173;
    internal const int SprigganPodObject = 12171, SprigganPodHit = 12172;

    internal static bool IsSprigganPod(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 9600 && effect == SprigganPodEffect;

    static async Task RunSprigganPod(Player player, uint id, SpawnedMonster monster, int action,
        double startedAt, double seconds, (int X, int Y) aim, ushort sequence)
    {
        if (monster.Variety is not { } variety
            || ClientTables.TableOrNull("MiscObjects")?.Row(599)?.TextOrNull("EffectVirtualPath") is not { } path
            || QuestObjectTypes.Find(path) is not { } type || !QuestObject.CanSerialize(type.Components)
            || ClientTables.TableOrNull("GeometryAttack")?.Row(889) is not { } geometry)
            return;
        double contact = SkillsFor(player).MonsterContact(variety.Id, "SpellAreaOfEffect", sequence)?.ContactFraction ?? .5;
        if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
            startedAt + seconds * contact))) return;

        var at = WalkableNear(player, aim);
        if (player.Barrier.Contains(at) || !player.Layout.WalkableFor(at.X, at.Y, 0)) return;
        var pod = new QuestObject(at.X, at.Y, type.Components) { Awake = true };
        uint podId = player.TakeObjectId();
        if (!await SendWorldCreate(player, podId,
            () => InstanceEntities.CreateObject(podId, InstanceEntities.ObjectTypeHash(path), pod.Blob()), null,
            still: () => MonsterActionCurrent(player, id, monster, action), wake: true, awaitBirth: false)) return;

        var visual = StagedAttack.Visual(player, podId);
        RetireCastVisual(player.Area, id, monster, visual, 1.25);
        var hit = BossKits.TriggeredHit(player, monster, variety, SprigganPodHit) with
        {
            Ranged = true,
            AreaRadius = geometry.Int("__col6") * monster.Effects.AreaScaleFactor,
        };
        await PlaceMonsterMarker(player, id, monster, hit,
            new MonsterDelayedStrike(.644, null,
                ClientTables.TableOrNull("MiscAnimated")?.Row(geometry.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile"), .6, StrikesTogether: false), at, sequence: sequence);
    }
}
