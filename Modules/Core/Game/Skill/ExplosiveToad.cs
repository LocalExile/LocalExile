using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    const string ExplosiveToadEffect = "BloodShrineUniqueTriggeredExplodingToad";
    const string ExplosiveToadArt = "Metadata/Monsters/LeagueAzmeri/GiantUglyToadCritter/GiantUglyToadCritterSupport.ao";
    const string ExplosiveToadBlast = "Metadata/Effects/Spells/monsters_effects/League_Azmeri/monster_fx/vodoo_king_boss/frog_explode_support.ao";

    internal static void TriggerExplosiveToadOnKill(KillContext kill)
    {
        var player = kill.Player;
        var victim = kill.Monster;
        if (!kill.PlayerKill || !victim.Hostile || !CurrentGameWork
            || player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        int chance = StatSourceValues(player).GetValueOrDefault(Stat.ExplodingToadTriggerPctChanceFromUnique);
        if (chance <= 0) return;
        int effect = SkillsFor(player).EffectRow(ExplosiveToadEffect);
        if (effect >= 0 && RandomRolls.Chance(chance, 100, AreaRng(player)))
            ProjectilesFor(player).SpawnExplosiveToad(victim, kill.At, effect);
    }

    public sealed partial class ProjectileSession
    {
        internal void SpawnExplosiveToad(SpawnedMonster victim, (int X, int Y) start, int effect)
        {
            if (!Active) return;
            var catalog = SkillsFor(Player);
            var own = catalog.EffectStats(effect, 1).ToDictionary(pair => pair.Item1, pair => pair.Item2);
            double now = ProjectileWorldTime(Player);
            var landing = Player.Area.MonstersNear(start, 30)
                .Where(entry => ArcProxyTarget(Player, entry.Key, entry.Value))
                .Select(entry => (entry.Key, Point: entry.Value.Walk.Position(now)))
                .Where(entry => Dist(start, entry.Point) <= 30 && Player.Layout.WalkableFor(entry.Point.X, entry.Point.Y, 0))
                .OrderBy(entry => Dist(start, entry.Point)).ThenBy(entry => entry.Key)
                .Select(entry => ((int X, int Y)?)entry.Point).FirstOrDefault() ?? start;
            double seconds = catalog.CastTimeMs(effect) / 1000d;
            long landingAt = Runtime.Now + ProjectileRuntime.Time(seconds);
            Effect(start.X, start.Y, ExplosiveToadArt, ProjectileRuntime.Time(seconds),
                captureMovement: move => move(landing.X, landing.Y, (float)seconds));
            ScheduleContact(landingAt, () => Player.PlayerLife > 0, () => Explode());
            void Explode()
            {
                int radius = SkillRadius(Player, own, spell: false, effect);
                if (radius <= 0) return;
                Effect(landing.X, landing.Y, ExplosiveToadBlast, ProjectileRuntime.Time(.2), radius);
                var stats = PlayerStatValues(Player);
                int Get(uint key) => stats.GetValueOrDefault(key);
                var conversion = DamageStats.Conversion(stats, Stats, attack: null);
                double chaos = victim.MaxLife * .4;
                ReleaseSkillCorpseExplosion(this, victim.ObjectId, victim, landing, ProjectileWorldTime(Player), radius,
                    DamagePacket.Of(DamageType.Chaos, chaos, chaos),
                    packet => PlayerHitDamage.Resolve(packet, Get, conversion, spell: false, area: true, secondary: true),
                    stats, Penetration.Of(stats, Stats, attack: false), Get(Stat.CannotPenetrateOrIgnoreElementalResistances),
                    "Explosive Toad", consumeCorpse: false);
            }
        }
    }
}
