using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const string SiloReflectionArea = "MapWorldsSilo";
    internal const int SiloReflectionEffect = 8897, SiloEnrageEffect = 6203;
    const int SiloEnragedMelee = 485;
    static readonly IReadOnlyDictionary<uint, int> SiloEnrageStats = new Dictionary<uint, int>
    {
        [Stat.AttackSpeedPlusPct] = 30,
        [Stat.BaseMovementVelocityPlusPct] = 25,
    };

    internal static bool SiloStanceAllows(Player player, uint id, SpawnedMonster boss, int? effect)
    {
        if (boss.Variety?.Row != 6688 || player.Layout.Id != SiloReflectionArea
            || effect is not (SiloEnrageEffect or SiloEnragedMelee)) return true;
        bool enraged = player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin) && origin.Object.ActorStance == 1;
        return effect == SiloEnragedMelee ? enraged : !enraged && (long)boss.Life * 2 <= boss.MaxLife;
    }

    internal static void ApplySiloEnrage(Player player, uint id, SpawnedMonster boss)
    {
        if (!player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin)
            || !SiloStanceAllows(player, id, boss, SiloEnrageEffect)) return;
        player.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { ActorStance = 1 } };
        boss.SetTemporaryStats("silo_vilenta_enrage", SiloEnrageStats);
        boss.RebuildStats();
        player.Area.Buffs.Set(id, new(684, id));
    }
    const string SiloPillar = "Metadata/Monsters/AtlasBosses/TheElder/ArenaObjects/Tower/BeamTarget";
    const double SiloBeamWidth = 3, SiloBeamTick = .1;

    internal static bool SiloReflectionSkill(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 6688 && effect == SiloReflectionEffect;

    static async Task RunSiloReflection(Player player, uint id, SpawnedMonster boss, int action,
        double start, double seconds)
    {
        var area = player.Area;
        var placed = CampaignBossHelpers.AreaPlacements(player);
        var groups = Enumerable.Range(1, 4).Select(side => placed.Of(SiloPillar + side)
            .Select(point => (point.X, point.Y)).Distinct().ToArray()).ToArray();
        var raw = ArenaHazards.Dot(player, SiloReflectionEffect, boss.Level, minion: false);
        var minionRaw = ArenaHazards.Dot(player, SiloReflectionEffect, boss.Level, minion: true);
        var exposures = new Dictionary<Player, ArenaHazards.Exposure>();
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, boss, action);

        for (int side = 0; side < groups.Length; side++)
        {
            double fromTime = start + side * seconds / groups.Length;
            double until = start + (side + 1) * seconds / groups.Length;
            if (!await WaitMonsterActionTime(player, id, boss, action, fromTime)) return;
            var targets = groups[(side + 2) % groups.Length].ToList();
            var lanes = new List<((int X, int Y) From, (int X, int Y) To, uint Beam)>();
            try
            {
                foreach (var from in groups[side])
                {
                    if (!Current() || targets.Count == 0) break;
                    var to = targets.MinBy(point => Dist(from, point));
                    targets.Remove(to);
                    uint beamId = player.TakeObjectId();
                    var beam = new BeamEffectObject(from.X, from.Y, 0, to.X * BeamEffectObject.WorldPerCell,
                        to.Y * BeamEffectObject.WorldPerCell, 0, (ushort)(392 + side));
                    if (await SendWorldCreate(player, beamId,
                        () => InstanceEntities.CreateObject(beamId, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()),
                        "[Silo] Reflection pillar fire", Current, awaitBirth: false))
                        lanes.Add((from, to, beamId));
                }
                for (double due = Math.Min(fromTime + SiloBeamTick, until);; due = Math.Min(due + SiloBeamTick, until))
                {
                    if (!await WaitMonsterActionTime(player, id, boss, action, due)) return;
                    double now = Math.Min(AreaTime(player), until);
                    foreach (var peer in AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea).ToArray())
                    {
                        if (!exposures.TryGetValue(peer, out var exposure))
                            exposures[peer] = exposure = new() { Last = Math.Max(fromTime, due - SiloBeamTick) };
                        await ArenaHazards.Ground(peer, exposure, now, (at, minion) =>
                            lanes.Any(lane => ArakaaliLasers.LineDistance(at, lane.From, lane.To) <= SiloBeamWidth)
                                ? minion ? minionRaw : raw : DamagePacket.Empty,
                            () => Current() && ReferenceEquals(peer.Area, area));
                    }
                    if (due >= until || now >= until) break;
                }
            }
            finally
            {
                var runner = ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea ? player
                    : AreaPlayers(player).FirstOrDefault(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea);
                if (runner is not null)
                    foreach (var lane in lanes)
                        await SendWorldRemoval(runner, lane.Beam, null);
            }
        }
    }
}
