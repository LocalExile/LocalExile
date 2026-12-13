using GameServer.Core.World;
using GameServer.Core;
public static partial class Game
{
    const int NapuatziRetractingPulse = 9497;

    internal static bool IsNapuatziRetractingPulse(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 7816 && effect == NapuatziRetractingPulse;

    internal static void ScheduleNapuatziRetractingPulse(Player player, uint id, SpawnedMonster caster,
        MonsterAttack attack, (int X, int Y) origin)
    {
        if (ClientTables.TableOrNull("ExpandingPulse")?.Row(9) is not { } pulse) return;
        var sizes = pulse.Ints("__col2");
        var delays = pulse.Reals("__col3");
        if (sizes.Length != delays.Length + 1) return;

        int chaos = GolemData.Skill(SkillsFor(player), NapuatziRetractingPulse, caster.Level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos);
        var hit = attack with { Damage = attack.Damage.Convert(
            new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos, chaos)) };
        var instance = player.Instance;
        double scale = caster.Effects.AreaScaleFactor;
        double elapsed = 0;
        for (int i = 0; i < delays.Length; i++)
        {
            elapsed += delays[i];
            double outer = sizes[i] * scale;
            double inner = sizes[i + 1] * scale;
            SendAfter(player, elapsed, async () =>
            {
                bool Current() => ReferenceEquals(player.Instance, instance) && !caster.Dead && MonsterPresent(player, id, caster);
                if (!Current()) return;
                foreach (var target in instance.Presence.PlayersExcept(player.Id).Prepend(player))
                {
                    if (!ReferenceEquals(target.Instance, instance)) continue;
                    await ArenaHazards.Hit(target, id, caster, hit, point =>
                    {
                        double radius = Dist(point, origin);
                        return radius <= outer && (inner == 0 || radius > inner);
                    }, Current);
                }
            });
        }
    }
}
