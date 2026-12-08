using GameServer.Core.Protocol.Instance;
using static CampaignBossHelpers;
using static Game;

public static class SareshCleaveOrbs
{
    public const int Cast = 9912;
    public const int Explosion = 7684;
    public const string Type = "Metadata/Monsters/FaridunLeague/FaridunSareshBoss/SareshCleaveFloatingOrb";
    const string Impact = "Metadata/Effects/Spells/monsters_effects/League_Faridun/Saresh/sand_orb_impact.ao";

    // The blood_cleave_01 sweep in saresh.ao, with its three spawned objects spread across the arc.
    static readonly (double At, double Forward, double Side, float Height)[] Contacts =
        [(.490, 144.64, -175.68, -313.98f), (.527, -41.25, -223.81, -122.93f), (.550, -142.12, -128.24, -109.55f)];

    public static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 10536 && effect is Cast or Explosion;

    internal static (double Offset, (int X, int Y) Position, float Height) Contact(int index,
        (int X, int Y) from, (int X, int Y) aim)
    {
        var contact = Contacts[index];
        double angle = (from == aim ? 0 : Math.Atan2(aim.Y - from.Y, aim.X - from.X)) + Math.PI / 2;
        double sin = Math.Sin(angle), cos = Math.Cos(angle);
        return (contact.At,
            (from.X + (int)Math.Round((contact.Forward * cos - contact.Side * sin) / WorldUnits.PerCell),
             from.Y + (int)Math.Round((contact.Forward * sin + contact.Side * cos) / WorldUnits.PerCell)),
            contact.Height);
    }

    internal static string ExplosionArt => Impact;
}

public static partial class MonsterSkills
{
    static async Task PlaySareshCleaveOrbs(Player player, uint id, SpawnedMonster saresh, int action,
        (int X, int Y) from, (int X, int Y) aim, double start, ushort sequence)
    {
        if (QuestObjectTypes.Find(SareshCleaveOrbs.Type) is not { } type
            || !QuestObject.CanSerialize(type.Components)) return;
        var instance = player.Instance;
        var orbs = new List<(uint Id, (int X, int Y) Position)>();
        var impacts = new List<TimedEffect>();
        bool Current() => MonsterActionCurrent(player, id, saresh, action);
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var contact = SareshCleaveOrbs.Contact(i, from, aim);
                if (!await WaitMonsterActionTime(player, id, saresh, action, start + contact.Offset)) return;
                var at = WalkableNear(player, contact.Position);
                uint orb = player.TakeObjectId();
                var obj = new QuestObject(at.X, at.Y, type.Components, Height: contact.Height);
                if (await SendWorldCreate(player, orb,
                    () => InstanceEntities.CreateObject(orb, InstanceEntities.ObjectTypeHash(SareshCleaveOrbs.Type), obj.Blob()),
                    null, still: Current, wake: true, awaitBirth: false))
                    orbs.Add((orb, at));
            }

            if (!await WaitMonsterActionTime(player, id, saresh, action, start + .98)) return;
            double radius = BossKits.AreaRadius(SkillsFor(player), SareshCleaveOrbs.Explosion, saresh.Level) ?? 25;
            foreach (var orb in orbs.ToArray())
            {
                await SendWorldRemoval(player, orb.Id, null);
                orbs.Remove(orb);
                await SpawnTimedEffect(player, impacts, orb.Position, SareshCleaveOrbs.ExplosionArt, start + 1.3);
                await LandSareshPhase(player, id, saresh, SareshCleaveOrbs.Explosion, orb.Position, radius, sequence);
            }
            await WaitMonsterActionTime(player, id, saresh, action, start + 1.3);
        }
        finally
        {
            if (LiveAreaPlayer(player, instance) is { } runner)
            {
                foreach (var orb in orbs) await SendWorldRemoval(runner, orb.Id, null);
                await ClearAllEffects(runner, impacts);
            }
        }
    }
}
