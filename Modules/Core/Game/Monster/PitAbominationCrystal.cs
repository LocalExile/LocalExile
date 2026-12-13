using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int PitAbominationCrystal = 9917, PitAbominationZap = 7743;
    internal const double PitAbominationChargeSeconds = 1.666;

    static async Task RunPitAbominationCharge(Player player, uint id, SpawnedMonster monster, MonsterAttack cast,
        int action, double started, double seconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (monster.Variety is not { Row: 10652 } variety
            || ClientTables.TableOrNull("GeometryAttack")?.Row(1310) is not { } geometry) return;
        bool Current() => MonsterActionCurrent(player, id, monster, action);
        await SendWorldRecord(player, id,
            InstanceProtocol.AnimationUpdate(id, 0, 9, (float)(PitAbominationChargeSeconds / seconds)), null, Current);
        if (!await WaitMonsterActionTime(player, id, monster, action, started + seconds * (1.169150 / PitAbominationChargeSeconds)))
            return;

        const string crystal = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/Cocoon/abyss_crystal.ao";
        const string zap = "Metadata/Effects/Spells/monsters_effects/League_AbyssTwo/Cocoon/abyssal_beam_hit.ao";
        const double charge = .7101233;
        var hit = BossKits.AttackFor(player, variety, monster.Level, PitAbominationZap, cast.SkillId);
        var payload = hit with
        {
            Effect = PitAbominationZap, Damage = monster.Effects.Hit(hit.Damage, monster.Level, hit.SkillPhysicalToCold),
            AreaRadius = geometry.Int("__col6") * monster.Effects.AreaScaleFactor,
        };
        var at = ArenaHazards.Landing(player, monster, origin, aim);
        var marker = new MonsterDelayedStrike(charge, crystal, zap, .4, false);
        await PlaceMonsterMarker(player, id, monster, payload, marker, at, readyAfter: charge);
    }
}
