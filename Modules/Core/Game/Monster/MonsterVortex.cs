public static partial class Game
{
    internal const int AurelioFrostbolt = 5808;
    internal const int AurelioVortex = 5843;
    internal const int MercenaryVortexTrapEffect = 5819;

    public sealed partial class ProjectileSession
    {
        internal void ReleaseAurelioVortex(uint owner, SpawnedMonster monster, MonsterAttack attack,
            (int X, int Y) aim, ushort sequence)
        {
            bool Current() => Active && MonsterPresent(Player, owner, monster);
            if (!Current()) return;
            Advance();
            var stats = NativeMonsterSkillStats(SkillsFor(Player), AurelioVortex, monster.Level);
            int Own(uint key) => NativeMonsterStat(stats, key);
            int maximum = Own(Stat.FrostBoltNovaNumberOfFrostBoltsToDetonate);
            double scale = monster.Effects.AreaScaleFactor;
            var bolts = Runtime.Projectiles.Where(p => p.Use.Payload is HostileProjectileOffense shot
                && shot.MonsterId == owner && ReferenceEquals(shot.Monster, monster) && shot.Attack.Effect == AurelioFrostbolt)
                .Select(p => (p.Id, At: ((int)Math.Round(p.Position.X), (int)Math.Round(p.Position.Y))))
                .Where(p => Dist(aim, p.At) <= Math.Max(60, attack.AreaRadius * scale + 30))
                .OrderBy(p => Dist(aim, p.At)).ThenBy(p => p.Id).Take(maximum).ToArray();
            double radiusMore = SkillArea.RadiusMultiplier(Own(Stat.ActiveSkillAreaOfEffectPlusPctFinalWhenCastOnFrostbolt))
                * SkillArea.RadiusMultiplier(Own(Stat.VortexAreaOfEffectPlusPctWhenCastOnFrostbolt));
            double damageMore = Math.Max(0, 1 + Own(Stat.ActiveSkillIfUsedThroughFrostboltDamagePlusPctFinal) / 100d);
            bool detonated = false;
            foreach (var bolt in bolts)
            {
                if (!Runtime.Consume(bolt.Id)) continue;
                detonated = true;
                Burst(bolt.At, scale * radiusMore, damageMore);
            }
            if (!detonated) Burst(monster.Walk.Position(AreaTime(Player)), scale, 1);

            void Burst((int X, int Y) at, double area, double damage)
            {
                double radius = attack.AreaRadius * area;
                var payload = attack with { AreaRadius = radius, Damage = attack.Damage.Scale(damage) };
                if (payload.Ground is { } ground)
                    payload = payload with { Ground = ground with { Radius = ground.Radius * area } };
                Enqueue(() => MonsterDetachedAreaHit(Player, owner, monster, payload, at, radius, sequence, Current));
            }
        }
    }
}
