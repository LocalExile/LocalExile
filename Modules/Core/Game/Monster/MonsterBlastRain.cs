using GameServer.Core.Projectiles;
public static partial class Game
{
    internal const int MercenaryIcicleRain = 5271;
    // BanditChampionBlastRain, BlastRainUltimatum and BlastRainUltimatumRuin.
    internal static bool MonsterBlastRain(int? effect) => effect is MercenaryIcicleRain or 5277 or 5291 or 5292;
    internal const int MercenaryArtilleryBallista = 10882;

    static void ReleaseMercenaryArtilleryBallista(Player player, uint id, SpawnedMonster totem, MonsterAttack attack,
        (int X, int Y) from, (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var session = EncounterProjectiles(player);
        if (!session.Active) return;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryArtilleryBallista, totem.Level).Stats;
        int baseCount = stats.GetValueOrDefault(Stat.BaseNumberOfArrows);
        int count = Math.Clamp(baseCount + stats.GetValueOrDefault(Stat.ArtilleryBallistaNumAdditionalArrows)
            + stats.GetValueOrDefault(Stat.NumberOfAdditionalArrows)
            + stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles) + totem.Effects.AdditionalProjectiles, 1, 256);
        System.Diagnostics.Debug.Assert(baseCount == 6 && attack.Range == 80);
        double radius = attack.AreaRadius * totem.Effects.AreaScaleFactor;
        var points = ArtilleryLandings(ProjectileSession.Vector(from), ProjectileSession.Vector(aim), count,
            cross: false, focus: false, attack.Range, []);
        long released = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player)));
        bool Current() => session.Active && ReferenceEquals(player.Area, area)
            && MonsterAreaAlive(area, id, totem) && totem.Hostile;
        var impactAttack = attack with
        {
            Damage = attack.Damage.Scale(Math.Max(0, 1 + totem.Effects[Stat.ProjectileDamagePlusPct] / 100d)),
        };
        for (int i = 0; i < points.Count; i++)
        {
            var point = points[i];
            var centre = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            // Use the ordinary Artillery Ballista's flight and arrow spacing until traced on this totem.
            long land = released + ProjectileRuntime.Time(.35 + .04 * i);
            session.Runtime.Schedule(land - ProjectileRuntime.Time(.218), () =>
            {
                if (Current()) session.RainArt(point, "Metadata/Effects/Spells/mortar_totem/arrow_down.ao", 1, clip: 0);
            });
            session.Runtime.Schedule(land, () =>
            {
                if (!Current()) return;
                session.RainArt(point, "Metadata/Effects/Spells/mortar_totem/impact.ao", 1, radius);
                session.Enqueue(Impact);
            });

            async Task Impact()
            {
                if (!Current()) return;
                HashSet<uint> struck = [];
                foreach (var peer in AreaPlayers(player).Where(peer => !peer.Paused && peer.PlayerLife > 0).ToArray())
                    await MonsterPeerAreaHit(peer, area, id, totem, impactAttack, centre, radius, sequence, hitOnce: struck,
                        current: Current);
            }
        }
    }

    static (int FallSpeed, int RadiusPercent) MonsterRainStats(IReadOnlyDictionary<uint, int> stats, MonsterModEffects effects)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int FromActor(uint key) => effects[key];
        int arrows = Get(Stat.BaseProjectileSpeedPlusPct) + Get(Stat.BaseArrowSpeedPlusPct)
            + effects[Stat.BaseProjectileSpeedPlusPct] + effects[Stat.BaseArrowSpeedPlusPct];
        int finalSpeed = (int)Math.Round(100 * ProjectileSpeed.MoreMultiplier(FromActor, Get) - 100, MidpointRounding.AwayFromZero);
        int attackSpeed = effects[Stat.AttackSpeedPlusPct] + effects[Stat.AttackAndCastSpeedPlusPct];
        double more = (1 + effects[Stat.MonsterRarityAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100d)
            * (1 + effects[Stat.MonsterBaseTypeAttackCastSpeedPlusPctAndDamageMinusPctFinal] / 100d);
        double area = effects.AreaScaleFactor;
        return (SkillAttackTiming.FinalSpeedPercent(attackSpeed + arrows / 2, more * Math.Max(0, 1 + finalSpeed / 2 / 100d)),
            SkillArea.RadiusPercent(Get, spell: false, area * area));
    }

    static int MonsterSoulEaterStat(SpawnedMonster monster, uint stat) =>
        monster.TemporaryStats.GetValueOrDefault(MonsterSoulStats)?.GetValueOrDefault(stat) ?? 0;

    // Damage was converted when the kit was scaled. Carry it to the ground intact.
    // Shots already in flight belong to the area even if their original target leaves.
    static async Task ReleaseMonsterBlastRain(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) aim, ushort sequence)
    {
        if (attack.Damage.IsZero || attack.Effect is not int effect
            || NativeMonsterSkillStats(SkillsFor(player), effect, monster.Level) is not { } stats) return;
        var effects = monster.Mods.Effects.Plus(Stat.AttackSpeedPlusPct,
            MonsterBerserkingStat(monster, Stat.AttackSpeedPlusPct))
            .Plus(Stat.AttackSpeedPlusPct, MonsterSoulEaterStat(monster, Stat.AttackSpeedPlusPct));
        var (speed, percent) = MonsterRainStats(stats, effects);
        int arrows = effect == MercenaryIcicleRain ? Math.Max(1, stats.GetValueOrDefault(Stat.BaseNumberOfArrows)) : 1;
        int count = Math.Max(1, arrows + stats.GetValueOrDefault(Stat.NumberOfAdditionalArrows) + effects.AdditionalProjectiles);
        double first = BlastRainFirstImpact(speed, MonsterBuffedSkillSeconds(monster, attack, attack.Seconds));
        double spacing = BlastRainInterval(stats.GetValueOrDefault(Stat.BlastRainArrowDelayMs));
        if (ActionClasses.OfEffect(effect)?.BaseRadius is not int baseRadius) return;
        int radius = baseRadius * (100 + percent) / 100;
        if (radius <= 0) return;
        var payload = attack with { AreaRadius = radius, Projectile = null,
            Damage = WithFightDamage(monster, attack.Damage) };
        foreach (var (cell, i) in BlastRainCells(player, aim, count, 1 + percent / 100d, sequence, id))
            await PlaceMonsterMarker(player, id, monster, payload, new(first + i * spacing, null, null, 0, false), cell, sequence: sequence);
    }
}
