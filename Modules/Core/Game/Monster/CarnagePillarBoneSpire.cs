using GameServer.Core;
public static partial class Game
{
    const int CarnagePillarBoneSpireEffect = 6346;

    internal static bool IsCarnagePillarBoneSpire(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 1073 && effect == CarnagePillarBoneSpireEffect;

    static async Task RunCarnagePillarBoneSpire(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double starts, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (!await WaitMonsterActionTime(player, id, monster, action, starts)) return;
        var area = player.Area;
        var skill = GolemData.Skill(SkillsFor(player), CarnagePillarBoneSpireEffect, monster.Level).Stats;
        int count = Math.Clamp(skill.GetValueOrDefault(Stat.UpheavalNumberOfSpikes), 0, 32);
        double duration = skill.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (count == 0 || duration <= 0) return;
        double cadence = duration / count;
        double scale = monster.Effects.AreaScaleFactor;
        var hit = attack with { AreaRadius = SkillArea.Radius(6, skill.GetValueOrDefault, spell: true) * scale };
        var art = ClientTables.TableOrNull("MiscAnimated");
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        var cells = new HashSet<(int, int)>();
        for (int i = 0; i < count; i++)
        {
            double angle = facing + i * Math.PI * (3 - Math.Sqrt(5));
            double range = Math.Sqrt((i + 1d) / count) * 30 * scale;
            var at = (origin.X + (int)Math.Round(Math.Cos(angle) * range), origin.Y + (int)Math.Round(Math.Sin(angle) * range));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0) || player.Barrier.Contains(at) || !cells.Add(at))
                continue;
            string? effect = art?.Row(796 + i % 3)?.TextOrNull("AOFile");
            SendAfter(player, i * cadence, () =>
                ReferenceEquals(player.Area, area) && MonsterPresent(player, id, monster) && !monster.Dead
                    ? PlaceMonsterMarker(player, id, monster, hit, new MonsterDelayedStrike(cadence,
                        null, effect, .6, StrikesTogether: false), at)
                    : Task.CompletedTask);
        }
    }
}
