using GameServer.Core.Projectiles;

public static partial class Game
{
    internal const int PurunaVariety = 1085, PurunaNova = 98;

    internal static bool IsPurunaBolt(int? effect) => effect is 5810 or 5811;

    static void MaybeQueuePurunaNova(ProjectileSession session, SpawnedMonster source, int? effect, ushort sequence,
        ProjectileVector aim)
    {
        if (!IsPurunaBolt(effect)) return;
        var player = session.Player;
        var puruna = source.Variety?.Row == PurunaVariety ? source
            : source.SummonerId is uint summoner ? player.Area.Monsters.GetValueOrDefault(summoner) : null;
        if (puruna?.Variety?.Row != PurunaVariety) return;

        var catalog = SkillsFor(player);
        var native = GolemData.Skill(catalog, PurunaNova, puruna.Level).Stats;
        int Get(uint key) => native.GetValueOrDefault(key);
        int maximum = Get(Stat.IceNovaNumberOfFrostBoltsToCastOn);
        if (maximum <= 0 || !GameServer.Core.World.RandomRolls.Chance(
                Get(Stat.CastWhenTriggeredByOtherSkillPct), 100, AreaRng(player))) return;

        uint owner = puruna.ObjectId;
        session.Runtime.Schedule(session.Runtime.Now + ProjectileRuntime.Time(.5), () =>
        {
            if (!session.Active || !MonsterPresent(player, owner, puruna)) return;
            var centers = session.Runtime.Projectiles
                .Where(projectile => projectile.Use.Payload is HostileProjectileOffense shot
                    && ReferenceEquals(shot.Monster, source) && shot.Sequence == sequence && IsPurunaBolt(shot.Attack.Effect))
                .OrderBy(projectile => (projectile.Position - aim).Length).ThenBy(projectile => projectile.Id)
                .Take(maximum).Select(projectile => ((int)Math.Round(projectile.Position.X),
                    (int)Math.Round(projectile.Position.Y))).ToArray();
            foreach (var center in centers)
                session.Enqueue(() => ReleasePurunaNova(player, owner, puruna, center));
        });
    }

    static Task ReleasePurunaNova(Player player, uint id, SpawnedMonster puruna, (int X, int Y) at)
    {
        if (!MonsterPresent(player, id, puruna) || puruna.Variety is not { } variety) return Task.CompletedTask;

        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, PurunaNova, puruna.Level).Stats;
        var raw = BossKits.AttackFor(player, variety, puruna.Level, PurunaNova, 0x4000);
        double radius = (BossKits.AreaRadius(catalog, PurunaNova, puruna.Level) ?? 26) * puruna.Effects.AreaScaleFactor;
        var nova = raw with
        {
            Effect = PurunaNova,
            AreaRadius = radius,
            Damage = puruna.Effects.Hit(raw.Damage.Scale(Monsters.MapBossScaling(puruna.Level).Damage),
                puruna.Level, raw.SkillPhysicalToCold),
            Ground = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) is > 0 and var ms
                ? new("Ice", stats.GetValueOrDefault(Stat.GroundIceArtVariation),
                    new Dictionary<uint, int> { [Stat.ActionSpeedMinusPctFromChill] = 10 }, radius, ms / 1000d)
                : null,
        };
        const string art = "Metadata/Effects/Spells/icenova_02/ice_nova.ao";
        return PlaceMonsterMarker(player, id, puruna, nova, new(0, null, art, 1, false), at);
    }
}
