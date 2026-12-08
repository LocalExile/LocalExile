using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

public static class SareshGroundBeam
{
    public const int Ground = 5779;
    public const int Cast = 9548;
    public const int Explosion = 7706;
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Faridun/Saresh/";
    internal const string BeamArt = Art + "ground_beam.ao";
    internal const string ExplosionArt = Art + "ground_beam_hit.ao";

    public static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 10536 && effect is Ground or Cast or Explosion;

    public static bool Intersects(MonsterPlacedObjects.Ground ground, uint owner, int triggerId, double at,
        (int X, int Y) from, (int X, int Y) to)
    {
        if (ground.Owner != owner || triggerId == 0 || ground.TriggerId != triggerId || ground.Until <= at) return false;
        var segment = new ProjectileVector(to.X - from.X, to.Y - from.Y);
        if (segment.Length <= 0) return false;
        var offset = new ProjectileVector(ground.At.X - from.X, ground.At.Y - from.Y);
        double fraction = Math.Clamp(offset.Dot(segment) / segment.Dot(segment), 0, 1);
        return (offset - segment * fraction).Length <= ground.Radius;
    }
}

public static partial class MonsterSkills
{
    static async Task PlaySareshGroundBeam(Player player, uint id, SpawnedMonster saresh, int action,
        int effect, double start, double seconds, ushort sequence)
    {
        var catalog = SkillsFor(player);
        var skill = GolemData.Skill(catalog, effect, saresh.Level);
        var aim = player.Walk.Position(start);
        if (!await WaitMonsterActionTime(player, id, saresh, action, start + seconds * .65)) return;
        if (effect == SareshGroundBeam.Ground)
        {
            int variation = skill.Stats.GetValueOrDefault(Stat.GroundCausticArtVariation);
            if (GroundKindOf("CausticCloud", variation) is not { } kind) return;
            int trigger = skill.Stats.GetValueOrDefault(Stat.GenericSkillTriggerId);
            int damage = skill.Stats.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute);
            var stats = new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = damage };
            double radius = kind.ArtCells * Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
            double lifetime = skill.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
            await PlaceHostileGround(player, id, kind, stats, WalkableNear(player, aim), radius, lifetime, triggerId: trigger);
            return;
        }
        if (saresh.Kit.FirstOrDefault(s => s.Effect == SareshGroundBeam.Explosion) is not { } child) return;
        int triggerId = skill.Stats.GetValueOrDefault(Stat.GenericSkillTriggerSkillsWithId);
        var explosion = GolemData.Skill(catalog, SareshGroundBeam.Explosion, saresh.Level);
        if (explosion.Stats.GetValueOrDefault(Stat.GenericSkillTriggerId) != triggerId) return;
        var from = saresh.Walk.Position(AreaTime(player));
        double facing = Math.Atan2(aim.Y - from.Y, aim.X - from.X);
        int length = ClientTables.TableOrNull("TriggerBeam")?.Row(38)?.Int("__col8") ?? 85;
        var to = ((int)Math.Round(from.X + length * Math.Cos(facing)), (int)Math.Round(from.Y + length * Math.Sin(facing)));
        var patches = HostileGroundsIn(player.Area).Where(patch =>
            SareshGroundBeam.Intersects(patch, id, triggerId, AreaTime(player), from, to))
            .OrderBy(patch => Dist(from, patch.At)).ToArray();
        var (min, max) = Monsters.BaseDamage(saresh.Variety!, saresh.Level) ?? (1, 1);
        var hit = child.Attack with
        {
            Damage = DamagePacket.Of(DamageType.Chaos, min, max).Scale(explosion.Multiplier),
            Spell = true,
            AreaHitsAllPlayers = true,
        };
        var effects = new List<TimedEffect>();
        double ends = start + seconds;
        try
        {
            await SpawnTimedEffect(player, effects, from, SareshGroundBeam.BeamArt, ends, rotation: (float)facing);
            foreach (var patch in patches)
            {
                if (!MonsterActionCurrent(player, id, saresh, action)) return;
                await SpawnTimedEffect(player, effects, patch.At, SareshGroundBeam.ExplosionArt, ends);
                await MonsterAreaHit(player, id, saresh, hit, action, patch.At,
                    (BossKits.AreaRadius(catalog, SareshGroundBeam.Explosion, saresh.Level) ?? 15) * saresh.Effects.AreaScaleFactor, sequence);
            }
            await WaitMonsterActionTime(player, id, saresh, action, ends);
        }
        finally { await ClearAllEffects(player, effects); }
    }
}
