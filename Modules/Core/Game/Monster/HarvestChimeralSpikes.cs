using GameServer.Core;
public static partial class Game
{
    const int HarvestChimeralSpikes = 8158;
    internal const int HarvestChimeralSpikesHit = 7103;
    const int HarvestChimeralSpikeCount = 6;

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
        double scale = caster.Effects.AreaScaleFactor;
        int radius = geometry.Int("__col6");
        var hit = BossKits.TriggeredHit(player, caster, variety, HarvestChimeralSpikesHit) with
        {
            AreaRadius = radius * scale, Spell = true, Ranged = true,
        };
        var strike = new MonsterDelayedStrike(geometry.Int("__col26") / 1000d,
            ClientTables.TableOrNull("MiscAnimated")?.Row(geometry.Ints("Animation").FirstOrDefault())?.TextOrNull("AOFile"),
            null, 0, StrikesTogether: false);
        // The clip has 41 contacts over 950–4510 ms. Approximate the six releases by
        // sampling that window at equal intervals, including both endpoints.
        var clip = SkillsFor(player).MonsterContact(variety.Id, "GlacialHammer", sequence);
        var contacts = clip?.Events.Where(e => e.Name == "contact").ToArray();
        for (int i = 0; i < HarvestChimeralSpikeCount; i++)
        {
            double progress = i / (double)(HarvestChimeralSpikeCount - 1);
            double fraction = clip is { LengthMs: > 0 } && contacts is { Length: >= HarvestChimeralSpikeCount }
                ? contacts[(int)Math.Round(progress * (contacts.Length - 1))].Ms / (double)clip.LengthMs
                : (.95 + progress * 3.56) / 5;
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, caster, action,
                start + seconds * fraction))) return;
            double angle = (progress + sequence / 65536d) * Math.Tau;
            double offset = i == 0 ? 0 : 2.5 * radius * scale;
            var at = (aim.X + (int)Math.Round(Math.Cos(angle) * offset), aim.Y + (int)Math.Round(Math.Sin(angle) * offset));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0) || player.Barrier.Contains(at)) continue;
            await PlaceMonsterMarker(player, id, caster, hit, strike, at, action, sequence);
        }
    }
}
