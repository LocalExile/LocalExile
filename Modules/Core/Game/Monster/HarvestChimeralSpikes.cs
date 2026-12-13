using GameServer.Core;
public static partial class Game
{
    const int HarvestChimeralSpikes = 8158;
    internal const int HarvestChimeralSpikesHit = 7103;
    static readonly double[] HarvestChimeralReleases = [.152285, .281498, .426730, .559411, .704642, .836426];

    internal static bool IsHarvestChimeralSpikes(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8620 && effect == HarvestChimeralSpikes;

    internal static MonsterAttack BuildHarvestChimeralSpikes(SkillCatalog catalog, MonsterAttack raw) => raw with
    {
        Effect = HarvestChimeralSpikes, Range = 55, Ranged = true, StationaryAttack = true,
        Projectile = null, Seconds = catalog.CastTimeMs(HarvestChimeralSpikes) / 1000d,
    };

    static async Task RunHarvestChimeralSpikes(Player player, uint id, SpawnedMonster caster, int action,
        double start, double seconds, (int X, int Y) aim, ushort sequence)
    {
        if (caster.Variety is not { } variety || ClientTables.TableOrNull("GeometryAttack")?.Row(481) is not { } geometry)
            return;
        var raw = BossKits.AttackFor(player, variety, caster.Level, HarvestChimeralSpikesHit, 0);
        double scale = caster.Effects.AreaScaleFactor;
        int radius = geometry.Int("__col6");
        var hit = raw with
        {
            Effect = HarvestChimeralSpikesHit, AreaRadius = radius * scale, Spell = true, Ranged = true,
            Damage = caster.Effects.Hit(raw.Damage, caster.Level, raw.SkillPhysicalToCold),
        };
        var strike = new MonsterDelayedStrike(geometry.Int("__col26") / 1000d,
            ClientTables.TableOrNull("MiscAnimated")?.Row(geometry.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile"),
            null, 0, StrikesTogether: false);
        for (int i = 0; i < HarvestChimeralReleases.Length; i++)
        {
            if (!await WaitMonsterActionTime(player, id, caster, action,
                start + seconds * (HarvestChimeralReleases[i] / 5.2))) return;
            double angle = (i / (double)(HarvestChimeralReleases.Length - 1) + sequence / 65536d) * Math.Tau;
            double offset = i == 0 ? 0 : 2.5 * radius * scale;
            var at = (aim.X + (int)Math.Round(Math.Cos(angle) * offset), aim.Y + (int)Math.Round(Math.Sin(angle) * offset));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0) || player.Barrier.Contains(at)) continue;
            await PlaceMonsterMarker(player, id, caster, hit, strike, at);
        }
    }
}
