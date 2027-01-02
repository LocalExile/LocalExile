using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const string MinotaurArea = "MapWorldsMinotaur";
    const int MinotaurVariety = 5182, MinotaurArcTrap = 6041;
    const ushort MinotaurArcBeam = 35;
    const double MinotaurArcWidth = 3;
    const string MinotaurArcTrapType = "Metadata/Monsters/Minotaur/MinotaurArctrap";
    static readonly RuleTable<GameArea, MinotaurArcField> MinotaurArcFields = new();
    static readonly IReadOnlyDictionary<uint, int> MinotaurArcDebuff =
        new Dictionary<uint, int> { [Stat.ActionSpeedMinusPct] = 30 };

    sealed class MinotaurArcField(InstanceWorld world, MinotaurArcLane[] lanes, DamagePacket lightning)
    {
        public InstanceWorld World { get; } = world;
        public MinotaurArcLane[] Lanes { get; } = lanes;
        public DamagePacket Lightning { get; } = lightning;
        public readonly Dictionary<uint, ArcExposure> Exposure = [];
        public int Active;
        public bool Bound;
    }

    sealed class ArcExposure
    {
        public readonly ArenaHazards.Exposure Damage = new();
        public double RefreshShockAt;
    }

    sealed class MinotaurArcLane(GlyphQuest.Placement start, (int X, int Y) to, CampaignBossHelpers.ArenaMarker? endpoint)
    {
        public GlyphQuest.Placement Start { get; } = start;
        public (int X, int Y) From => (Start.X, Start.Y);
        public (int X, int Y) To { get; } = to;
        public uint InnerId;
        public byte InnerComponent;
        public byte InnerState = 1;
        public CampaignBossHelpers.ArenaMarker? Endpoint { get; } = endpoint;
        public uint Beam;
        public bool Touches((int X, int Y) at) => ArakaaliLasers.Field.LineDistance(at, From, To) <= MinotaurArcWidth;
    }

    internal static async Task TickMinotaurArcTraps(Player player)
    {
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == MinotaurVariety);
        bool Current() => !guardianArenasUnloading && ReferenceEquals(player.Area, area) && guardian.Value is { } boss && MonsterPresent(player, guardian.Key, boss);
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea).ToArray();
        if (guardian.Value is not { Dead: false, Life: > 0 })
        {
            if (MinotaurArcFields.TryGetValue(area, out var retired) && retired.Active > 0)
                await ClearMinotaurArcField(area, retired, peers);
            return;
        }

        var minotaur = guardian.Value!;
        if (minotaur.EntranceGrace) return;
        int stage = Math.Clamp((int)(((long)minotaur.MaxLife - minotaur.Life) * 5 / Math.Max(1u, minotaur.MaxLife)), 0, 4);
        if (stage == 0) return;
        if (!MinotaurArcFields.TryGetValue(area, out var field))
        {
            var placements = CampaignBossHelpers.AreaPlacements(player);
            var endpoints = placements.Of(MinotaurArcTrapType + "2").ToList();
            var markers = CampaignBossHelpers.RegisterSceneMarkers(player.Instance, "minotaur-arc:", endpoints);
            var lanes = new List<MinotaurArcLane>();
            foreach (var start in placements.Of(MinotaurArcTrapType + "1").DistinctBy(p => (p.X, p.Y)))
            {
                if (endpoints.Count == 0) break;
                var from = (start.X, start.Y);
                int index = Enumerable.Range(0, endpoints.Count)
                    .MinBy(i => Dist(from, (endpoints[i].X, endpoints[i].Y)));
                var end = endpoints[index];
                endpoints.RemoveAt(index);
                lanes.Add(new(start, (end.X, end.Y), markers.FirstOrDefault(m => m.X == end.X && m.Y == end.Y)));
            }

            var stats = GolemData.Skill(SkillsFor(player), MinotaurArcTrap, minotaur.Level).Stats;
            double min = stats.GetValueOrDefault(Stat.SecondaryMinimumBaseLightningDamage);
            double max = stats.GetValueOrDefault(Stat.SecondaryMaximumBaseLightningDamage);
            double scaled = (min + max) / 2 * DamageFactor(stats.GetValueOrDefault(Stat.DamagePlusPctVsPlayers));
            var lightning = DamagePacket.Of(DamageType.Lightning, scaled, scaled);
            field = MinotaurArcFields.GetValue(area, _ => new(player.Instance.World, lanes.ToArray(), lightning));
        }
        if (!field.Bound)
        {
            var markers = field.Lanes.Select(lane => lane.Endpoint).OfType<CampaignBossHelpers.ArenaMarker>();
            if (!await CampaignBossHelpers.BindSceneMarkers(player, markers, "Minotaur arc trap endpoint") || !Current()) return;
            foreach (var lane in field.Lanes)
            {
                if (!Current() || !await BindMinotaurArcInner(player, lane, Current)) return;
            }
            field.Bound = true;
        }

        field.Active = Math.Max(field.Active, Math.Min(stage, field.Lanes.Length));
        var active = field.Lanes.Take(field.Active).ToArray();
        foreach (var lane in active)
        {
            if (!Current()) return;
            if (lane.Beam != 0)
            {
                PresentMinotaurArcLane(area, field.World, lane, 2);
                continue;
            }
            uint visual = player.TakeObjectId();
            var beam = new BeamEffectObject(lane.From.X, lane.From.Y, 0, lane.To.X * BeamEffectObject.WorldPerCell,
                lane.To.Y * BeamEffectObject.WorldPerCell, 0, MinotaurArcBeam);
            if (!await SendWorldCreate(player, visual, () =>
            {
                if (!Current()) return null;
                var bytes = InstanceEntities.CreateObject(visual, InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob());
                lane.Beam = visual;
                return bytes;
            }, "Minotaur lightning wall", Current, wake: true, awaitBirth: false)) continue;
            if (Current()) PresentMinotaurArcLane(area, field.World, lane, 2);
        }

        double now = AreaTime(player);
        ushort slow = BuffRows.Find("minotaur_arctrap_debuff");
        bool IsContact((int X, int Y) at) => active.Any(lane => lane.Touches(at));
        foreach (var peer in peers)
        {
            bool PeerCurrent() => Current() && ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea;
            if (!PeerCurrent()) continue;
            bool touching = peer.PlayerLife > 0 && !peer.Immune && !InGracePeriod(peer) && IsContact(peer.Walk.Position(now));
            if (!field.Exposure.TryGetValue(peer.Id, out var exposure))
                field.Exposure.Add(peer.Id, exposure = new());
            if (touching)
            {
                if (slow > 0) await HoldPlayerDebuff(peer, field, slow, guardian.Key, MinotaurArcDebuff);
                if (now >= exposure.RefreshShockAt)
                {
                    using var mutation = ProjectileMutation(peer);
                    if (PeerCurrent() && IsContact(peer.Walk.Position(now)))
                    {
                        // Refresh before the previous shock expires. A stronger shock still takes precedence.
                        exposure.RefreshShockAt = now + .15;
                        var stats = CharacterPlayerStats(peer);
                        var defences = PlayerElementalDefencesAt(peer, now, stats.GetValueOrDefault);
                        ApplyPlayerAilmentsLocked(peer, now, ailments => ailments.Inflict(PlayerElementalAilments.Kind.Shock,
                            15, .35, now, defences, peer.IncomingHitRandom, canInflict: null, source: guardian.Key));
                    }
                }
            }
            else
            {
                exposure.RefreshShockAt = now;
                await ReleasePlayerDebuff(peer, field);
            }
            await ArenaHazards.Ground(peer, exposure.Damage, now, (at, _) => IsContact(at) ? field.Lightning : DamagePacket.Empty,
                PeerCurrent, affectsMinions: false);
        }
    }

    internal static async Task LeaveMinotaurArcTraps(Player player)
    {
        if (!MinotaurArcFields.TryGetValue(player.Area, out var field)) return;
        field.Exposure.Remove(player.Id);
        await ReleasePlayerDebuff(player, field);
    }

    static Task ClearMinotaurArcField(GameArea area, MinotaurArcField field, IEnumerable<Player> peers)
    {
        foreach (var lane in field.Lanes)
        {
            RemoveGuardianObject(area, lane.Beam);
            PresentMinotaurArcLane(area, field.World, lane, 1);
            lane.Beam = 0;
        }
        field.Active = 0;
        field.Exposure.Clear();
        return Task.WhenAll(peers.Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed)
            .Select(peer => ReleasePlayerDebuff(peer, field)));
    }

    static async Task<bool> BindMinotaurArcInner(Player player, MinotaurArcLane lane, Func<bool> current)
    {
        if (lane.InnerId != 0) return true;
        var spot = lane.Start;
        var type = QuestObjectTypes.Find(spot.Type);
        if (type is null || !MonsterObject.CanSerializeActor(type.Components, haveStateMachine: false)) return true;
        int component = QuestObject.TransitionableIndex(type.Components);
        if (component < 0) return true;
        uint id = player.TakeObjectId();
        var pylon = new MonsterObject(spot.X, spot.Y, 1, type.Components,
            Stats: [(Stat.HideMiniLifeBar, 1), (Stat.BaseCannotBeDamaged, 1)], TransitionState: 1)
        { Rotation = spot.Rotation, Blocking = false };
        return await SendWorldCreate(player, id, () =>
        {
            if (!current()) return null;
            var bytes = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(spot.Type), pylon.Blob());
            lane.InnerId = id;
            lane.InnerComponent = (byte)component;
            return bytes;
        }, "Minotaur inner arc pylon", current, wake: true, awaitBirth: false);
    }

    static void PresentMinotaurArcLane(GameArea area, InstanceWorld world, MinotaurArcLane lane, byte state)
    {
        state = Math.Clamp(state, (byte)1, (byte)2);
        SetGuardianMarker(area, world, lane.Endpoint, state);
        if (lane.InnerId == 0 || lane.InnerState == state || !area.Objects.Has(lane.InnerId)) return;
        lane.InnerState = state;
        area.Delta.Add(lane.InnerId, InstanceEntities.TransitionableUpdate(lane.InnerId, lane.InnerComponent, state));
    }
}
