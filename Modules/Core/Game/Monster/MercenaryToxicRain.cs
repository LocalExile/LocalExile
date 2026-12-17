using GameServer.Core.World;
using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int MercenaryToxicRain = 9781;
    const ushort MercenaryToxicPodBuff = 1179;
    internal const int ToxicRainPodRadius = 18;

    static void ReleaseMercenaryToxicRain(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) aim, ushort sequence)
    {
        var area = player.Area;
        var session = EncounterProjectiles(player);
        if (!session.Active) return;

        var stats = GolemData.Skill(SkillsFor(player), MercenaryToxicRain, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int baseCount = Get(Stat.BaseNumberOfArrows);
        int count = Math.Clamp(baseCount + Get(Stat.ToxicRainNumOfAdditionalProjectiles)
            + Get(Stat.NumberOfAdditionalProjectiles) + Get(Stat.NumberOfAdditionalArrows)
            + monster.Effects.AdditionalProjectiles, 1, 256);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
            key => monster.Effects[key], Get);
        int slow = Get(Stat.RainOfSporesVinesMovementSpeedPlusPctFinal);
        int cap = Get(Stat.MinimumRainOfSporesMovementSpeedPlusPctFinalCap);
        System.Diagnostics.Debug.Assert(baseCount == 3 && Get(Stat.BaseSkillEffectDuration) == 1000 && slow == -5 && cap == -30);
        if (duration <= 0) return;

        double scale = monster.Effects.AreaScaleFactor;
        double radius = attack.AreaRadius * scale;
        double spread = SkillArea.Radius(24, Get, spell: false) * scale;
        int extra = monster.Effects[Stat.ProjectileDamagePlusPct] + Get(Stat.ProjectileDamagePlusPct)
            + Get(Stat.AreaDamagePlusPct) + Get(Stat.DamageOverTimePlusPct);
        int damage = (int)Math.Clamp(monster.Effects.OverTime(Get(Stat.BaseChaosDamageToDealPerMinute), DamageType.Chaos, extra),
            0, int.MaxValue);
        var podStats = new Dictionary<uint, int>
        {
            [Stat.RainOfSporesVinesMovementSpeedPlusPctFinal] = slow,
            [Stat.MinimumRainOfSporesMovementSpeedPlusPctFinalCap] = cap,
            [Stat.BaseChaosDamageTakenPerMinute] = damage,
        };
        var pod = new GroundKind("ToxicRainPod", MercenaryToxicPodBuff, 0,
            Art.Animated("toxic_rain_place", 0) ?? "", ToxicRainPodRadius * WorldPerCell, UseEffectObject: true);
        bool Current() => session.Active && ReferenceEquals(player.Area, area)
            && MonsterAreaAlive(area, id, monster) && monster.Hostile;
        var hitAttack = attack with
        {
            Damage = attack.Damage.Scale(Math.Max(0, 1 + monster.Effects[Stat.ProjectileDamagePlusPct] / 100d)),
        };
        long land = session.Runtime.Now + ProjectileRuntime.Time(.35);
        string? down = Art.Animated("toxic_rain_arrow_down", 0);
        string? bloom = Art.ObjectModel("toxic_rain_spore", 0);
        string? explosion = Art.Animated("toxic_rain_explode", 0);
        var from = monster.Walk.Position(AreaTime(player));
        var layout = player.Layout;
        foreach (var point in RainLandings("ToxicRain", ProjectileSession.Vector(aim), count, spread, [], AreaRng(player)))
        {
            (int X, int Y) centre = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            if (!layout.WalkableFor(centre.X, centre.Y, 0) || !MeleeArcSight(player, from, centre)) continue;
            session.Runtime.Schedule(land - ProjectileRuntime.Time(.224), () =>
            {
                if (Current()) session.RainArt(point, down, 1, clip: 0);
            });
            session.Runtime.Schedule(land, () =>
            {
                if (!Current()) return;
                session.RainArt(point, bloom, duration, clip: 1, endClip: (2, .966));
                session.Enqueue(() => Land(centre));
            });
            session.Runtime.Schedule(land + ProjectileRuntime.Time(duration), () =>
            {
                if (!Current()) return;
                session.RainArt(point, explosion, 1, radius);
                session.Enqueue(() => Hit(centre));
            });
        }

        async Task Land((int X, int Y) centre)
        {
            if (!Current()) return;
            await PlaceHostileGround(player, id, pod, podStats, centre, radius, duration,
                combatParticipants: monster.CombatParticipants, expectedArea: area);
            await Hit(centre);
        }

        async Task Hit((int X, int Y) centre)
        {
            if (!Current()) return;
            HashSet<uint> struck = [];
            foreach (var peer in AreaPlayers(player).Where(peer => !peer.Paused && peer.PlayerLife > 0).ToArray())
                await MonsterPeerAreaHit(peer, area, id, monster, hitAttack, centre, radius, sequence, hitOnce: struck,
                    current: Current);
        }
    }
}
