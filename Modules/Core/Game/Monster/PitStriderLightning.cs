using GameServer.Core;
public static partial class Game
{
    internal const int PitStriderLightningToss = 8395, PitStriderSpear = 3953, PitStriderBolt = 7757;
    internal const double PitStriderTossSeconds = 5.2;
    static readonly double[] PitStriderTossContacts = [1.280932, 1.644540, 2.282596, 2.668160, 3.268686, 3.626953];

    static bool UsesPitStriderToss(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 10667 && effect == PitStriderLightningToss;

    static void LaunchPitStriderSpears(Player player, uint id, SpawnedMonster owner, int action, ushort sequence,
        double start, double seconds, (int X, int Y) aim)
    {
        if (owner.Kit.FirstOrDefault(skill => skill.Effect == PitStriderSpear)?.Attack is not { Projectile: { } shot } spear)
            return;
        using (ProjectileMutation(player))
            foreach (double contact in PitStriderTossContacts)
            {
                double offset = seconds * contact / PitStriderTossSeconds;
                double due = player.Connection.LockstepClient ? LockstepShotAt(start, offset) : start + offset;
                LaunchMonsterProjectile(player, id, owner, spear, shot, action, aim, due, sequence);
            }
    }

    static Task StrikePitStriderBolt(Player player, uint id, SpawnedMonster owner, (int X, int Y) at)
    {
        if (owner.Kit.FirstOrDefault(skill => skill.Effect == PitStriderBolt)?.Attack is not { } bolt
            || ClientTables.TableOrNull("GeometryAttack")?.Row(1325) is not { } geometry)
            return Task.CompletedTask;
        const string impact = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/CorpseStrider/Barrage_Impact.ao";
        var strike = new MonsterDelayedStrike(geometry.Int("__col3") / 1000d, null, impact, .4, false);
        return PlaceMonsterMarker(player, id, owner,
            bolt with { AreaRadius = geometry.Int("__col6") * owner.Effects.AreaScaleFactor }, strike, at);
    }
}
