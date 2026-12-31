using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    // No stat gives the time of a cyclone's desecrated ground: Desecrate's base duration.
    const int CycloneDesecrationMs = 4000;

    /// <summary>The ground a monster's cyclone leaves on its path: burning (Barkhul), desecrated (Q'ura), chilled, shocked or
    /// tar, by the <c>cyclone_places_ground_*</c> stat of the skill. Null for a cyclone that leaves none, and for the Essence
    /// Maelström, whose trail MapEssences lays.</summary>
    internal static CycloneTrail? CycloneTrailOf(Player player, uint id, SpawnedMonster m, int effect, (int X, int Y) from)
    {
        if (!m.Hostile || m.Variety?.Id == MapEssences.HorrorMaelstromVariety) return null;
        var own = GolemData.Skill(SkillsFor(player), effect, m.Level).Stats;
        int Get(uint key) => own.GetValueOrDefault(key);
        int Taken(int perMinute, DamageType type) => (int)Math.Clamp(Math.Round(m.Mods.Effects.OverTime(perMinute, type,
            m.Effects[MonsterModEffects.FightDamagePlusPct])
            * SigilEnemyDamageFactor(player, m, AreaTime(player))), 0, int.MaxValue);
        (string Type, uint Variation, uint Stat, int Value, uint Radius) ground;
        if (Get(Stat.CyclonePlacesGroundFireDamagePerMinute) is > 0 and var fire)
            ground = ("Fire", Stat.GroundFireArtVariation, Stat.BaseFireDamageTakenPerMinute, Taken(fire, DamageType.Fire), 0);
        else if (Get(Stat.CyclonePlacesGroundDesecrationChaosDamagePerMinute) is > 0 and var chaos)
            ground = ("Desecration", Stat.DesecratedGroundArtVariation, Stat.BaseChaosDamageTakenPerMinute, Taken(chaos, DamageType.Chaos), 0);
        else if (Get(Stat.CyclonePlacesGroundIce) != 0)
            ground = ("Ice", Stat.GroundIceArtVariation, Stat.ActionSpeedMinusPctFromChill,
                Get(Stat.ChilledGroundBaseMagnitudeOverride) is > 0 and var chill ? chill : 10, Stat.CycloneIcePathRadius);
        else if (Get(Stat.CyclonePlacesGroundLightning) != 0)
            ground = ("Lightning", Stat.GroundLightningArtVariation, Stat.BaseDamageTakenPlusPctFromShock,
                Get(Stat.ShockedGroundBaseMagnitudeOverride) is > 0 and var shock ? shock : 15, Stat.CycloneLightningPathRadius);
        else if (Get(Stat.CyclonePlacesGroundTarMovementSpeedPlusPct) is not 0 and var slow)
            ground = ("Tar", Stat.GroundTarArtVariation, Stat.BaseMovementVelocityPlusPct, slow, 0);
        else return null;
        if (ground.Value == 0 || GroundKindOf(ground.Type, Get(ground.Variation)) is not { } kind) return null;
        double radius = ground.Radius != 0 && Get(ground.Radius) is > 0 and var path ? path : kind.ArtCells;
        double seconds = SkillDurationModifiers.Seconds(
            Get(Stat.BaseSkillEffectDuration) is > 0 and var ms ? ms : ground.Type == "Desecration" ? CycloneDesecrationMs : 0,
            key => m.Effects[key], Get);
        return radius > 0 && seconds > 0
            ? new(player, id, kind, new Dictionary<uint, int> { [ground.Stat] = ground.Value }, radius, seconds, from) : null;
    }

    /// <summary>Lays a cyclone's ground behind the monster, a patch each <paramref name="radius"/> cells of its path.</summary>
    internal sealed class CycloneTrail(Player player, uint id, GroundKind kind, IReadOnlyDictionary<uint, int> stats,
        double radius, double seconds, (int X, int Y) from)
    {
        (int X, int Y) last = from;
        bool laid;

        public async Task Follow((int X, int Y) at)
        {
            double distance = Dist(last, at);
            if (laid && distance < radius) return;
            var start = last;
            if (laid)
                start = (last.X + (int)Math.Round((at.X - last.X) * radius / distance),
                    last.Y + (int)Math.Round((at.Y - last.Y) * radius / distance));
            laid = true;
            last = at;
            await PlaceHostileGround(player, id, kind, stats, start, radius, seconds, trailEnd: at);
        }
    }
}
