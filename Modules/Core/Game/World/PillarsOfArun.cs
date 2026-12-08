using static Game;
using GameServer.Data.Terrain.Generation;

internal static class PillarsOfArun
{
    public const string Area = "MapWorldsDunesUnique";
    internal const int DelayedBlastStarter = 7892;
    const int DelayedBlast = 2726, ResidualFire = 5684;
    const string Talin = "Metadata/Monsters/Statue/StatueChurchMapBossVastiri";
    const string BlastDaemon = "Metadata/Monsters/Daemon/VastiriDelayedBlastDaemon";
    internal const string BlastMarker = "Metadata/Effects/Spells/monsters_effects/act3/citystalker_richmens/delayblast_01.ao";
    // Keep the marker through its final native release cue at 2.104s.
    const double BlastWindup = 2.11;

    internal static bool IsTalinBlast(MonsterCatalog.Variety variety, int effect) =>
        variety.Id == Talin && effect == DelayedBlastStarter;

    internal static MonsterAttack? BuildBlast(Player player, MonsterCatalog.Variety talin, byte level, ushort id)
    {
        if (Game.Monsters.Find(BlastDaemon) is not { } daemon) return null;
        var catalog = Game.SkillsFor(player);
        var blast = BossKits.AttackFor(player, daemon, level, DelayedBlast, id);
        if (blast.Damage.IsZero) return null;
        var blastStats = GolemData.Skill(catalog, DelayedBlast, level).Stats;
        var fireStats = GolemData.Skill(catalog, ResidualFire, level).Stats;
        int fireRate = fireStats.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
        int fireDuration = fireStats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        MonsterGroundSpec? ground = fireRate > 0 && fireDuration > 0
            ? new("Fire", fireStats.GetValueOrDefault(Stat.GroundFireArtVariation),
                new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = fireRate },
                SkillArea.Radius(14, fireStats.GetValueOrDefault, spell: true), fireDuration / 1000d)
            : null;
        // A marker carries the server-only daemon's payload at the cast's locked aim.
        return blast with
        {
            Effect = DelayedBlastStarter,
            Seconds = catalog.CastTimeMs(DelayedBlastStarter) / 1000d,
            Range = talin.AggroRange,
            Spell = true,
            Ranged = true,
            Projectile = null,
            AreaRadius = SkillArea.Radius(14, blastStats.GetValueOrDefault, spell: true),
            Strike = new(BlastWindup, BlastMarker, null, 0, StrikesTogether: false),
            Ground = ground,
        };
    }

    const string Statue = "Metadata/Terrain/EndGame/MapPillarsOfVastiri/Objects/StoneGazeStatue";
    const string GazeArt = "Metadata/Effects/Environment/maps/pillars_of_vastiri/statue_stonegaze.ao";
    // The native cast is five seconds and has a sound cue at 0.453s.
    // Coverage and the temporary slow use the server's existing petrification encounters as a reference.
    const double GazeCycle = 5, Windup = 0.45, SlowSeconds = 2.2, GazeDot = 0.82;
    static readonly IReadOnlyDictionary<uint, int> Petrified = new Dictionary<uint, int>
    {
        [Stat.ActionSpeedMinusPct] = 90,
    };
    static readonly RuleTable<InstanceState, Encounter> Encounters = new();

    sealed class Encounter(PlacedTileObject[] statues)
    {
        public readonly PlacedTileObject[] Statues = statues;
        public readonly double[] Impact = new double[statues.Length];
        public readonly double[] Ready = new double[statues.Length];
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    internal static PlacedTileObject[] Statues(IReadOnlyList<PlacedTileObject> points) =>
        [.. points.Where(p => p.Type.Equals(Statue, StringComparison.OrdinalIgnoreCase)).DistinctBy(p => (p.X, p.Y))];

    internal static bool InGaze(PlacedTileObject statue, (int X, int Y) target)
    {
        double dx = (double)target.X - statue.X, dy = (double)target.Y - statue.Y;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        // Room angles point along -Y at zero, and along +X at a quarter turn.
        return distance <= Game.PetrificationStatueRange
            && (distance <= 2 || dx * Math.Sin(statue.Rotation) - dy * Math.Cos(statue.Rotation) >= distance * GazeDot);
    }

    public static async Task Tick(Player player)
    {
        if (!Game.CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea
            || player.Paused || player.PlayerLife == 0 || player.Layout.Level is not { } level) return;
        var encounter = Encounters.GetValue(player.Instance, _ => new(Statues(level.RoomObjects)));
        if (!encounter.Gate.Wait(0)) return;
        try
        {
            double now = Game.AreaTime(player);
            await CampaignBossHelpers.ExpireEffects(player, encounter.Effects, now);
            var players = CampaignBossHelpers.ActivePlayers(player)
                .Where(p => p.PlayerLife > 0 && !p.Paused && !Game.InGracePeriod(p)).ToArray();
            for (int i = 0; i < encounter.Statues.Length; i++)
            {
                var statue = encounter.Statues[i];
                var origin = (statue.X, statue.Y);
                bool Exposed(Player target) => InGaze(statue, target.Walk.Position(now));

                if (encounter.Impact[i] > 0 && now >= encounter.Impact[i])
                {
                    encounter.Impact[i] = 0;
                    foreach (var target in players.Where(Exposed))
                        if (Game.PlayerStatValues(target).GetValueOrDefault(Stat.ImmuneToPetrification) == 0
                            && !Game.HasPlayerDebuff(target, Game.PetrificationStatueGazeBuffRow))
                            await Game.AddPlayerDebuff(target, Game.PetrificationStatueGazeBuffRow, 0,
                                Petrified, SlowSeconds, endsOnDeath: true);
                }
                if (now < encounter.Ready[i] || !players.Any(Exposed)) continue;
                encounter.Ready[i] = now + GazeCycle;
                encounter.Impact[i] = now + Windup;
                await CampaignBossHelpers.SpawnTimedEffect(player, encounter.Effects, origin, GazeArt,
                    now + GazeCycle, rotation: statue.Rotation);
            }
        }
        finally { encounter.Gate.Release(); }
    }
}
