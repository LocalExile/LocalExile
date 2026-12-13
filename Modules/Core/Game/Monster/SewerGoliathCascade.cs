using GameServer.Core.World;
public static partial class Game
{
    const int SewerGoliathCascadeEffect = 8434;
    internal const int SewerGoliathPus = 6444, SewerGoliathNova = 6896;
    const string WaterPus = "Metadata/Effects/Spells/monsters_effects/act8/doedre/kinetic_blast/bubble/";
    const string WaterNova = "Metadata/Effects/Spells/monsters_effects/act8/doedre/zombie_green/death_nova_spell.ao";

    internal static bool IsSewerGoliathCascade(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 4200 && effect == SewerGoliathCascadeEffect;

    static async Task RunSewerGoliathCascade(Player player, uint id, SpawnedMonster monster, int action,
        double contactAt, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (monster.Variety is not { } variety) return;
        var catalog = SkillsFor(player);
        var cascade = GolemData.Skill(catalog, SewerGoliathCascadeEffect, monster.Level).Stats;
        int arms = Math.Clamp(cascade.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes), 0, 16);
        double delay = cascade.GetValueOrDefault(Stat.TriggerCascadeMsBetweenSpikes) / 1000d;
        double distance = cascade.GetValueOrDefault(Stat.TriggerCascadeA);
        double spacing = Math.Abs(cascade.GetValueOrDefault(Stat.TriggerCascadeC));
        var pus = Payload(SewerGoliathPus, 10);
        var nova = Payload(SewerGoliathNova, 14);
        double heading = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        for (int i = 0; i < arms; i++)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, contactAt + i * delay)) return;
            double side = (i - (arms - 1) / 2d) * spacing;
            var at = (origin.X + (int)Math.Round(distance * Math.Cos(heading) - side * Math.Sin(heading)),
                origin.Y + (int)Math.Round(distance * Math.Sin(heading) + side * Math.Cos(heading)));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0) || player.Barrier.Contains(at)) continue;
            await PlaceMonsterMarker(player, id, monster, pus,
                new MonsterDelayedStrike(delay, WaterPus + "bubble1.ao", WaterPus + "explosion_aoe.ao", .7, false), at);
            await PlaceMonsterMarker(player, id, monster, nova,
                new MonsterDelayedStrike(delay, null, WaterNova, .7, false), at);
        }

        MonsterAttack Payload(int effect, int radius)
        {
            var raw = BossKits.AttackFor(player, variety, monster.Level, effect, 0);
            var stats = GolemData.Skill(catalog, effect, monster.Level).Stats;
            int conversion = stats.GetValueOrDefault(Stat.SkillColdDamagePctToConvertToChaos);
            var damage = raw.Damage.Convert(new DamageConversion().AddSkill(DamageType.Cold, DamageType.Chaos, conversion));
            return raw with
            {
                Effect = effect, Spell = true, Ranged = true,
                AreaRadius = SkillArea.Radius(radius, stats.GetValueOrDefault, spell: true) * monster.Effects.AreaScaleFactor,
                Damage = monster.Effects.Hit(damage, monster.Level, raw.SkillPhysicalToCold),
            };
        }
    }
}
