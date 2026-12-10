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

    sealed class MinotaurArcField(MinotaurArcLane[] lanes, DamagePacket lightning)
    {
        public MinotaurArcLane[] Lanes { get; } = lanes;
        public DamagePacket Lightning { get; } = lightning;
        public readonly Dictionary<uint, ArcExposure> Exposure = [];
        public int Active;
    }

    sealed class ArcExposure
    {
        public readonly ArenaHazards.Exposure Damage = new();
        public double RefreshShockAt;
    }

    sealed class MinotaurArcLane((int X, int Y) from, (int X, int Y) to, CampaignBossHelpers.ArenaMarker? endpoint)
    {
        public (int X, int Y) From { get; } = from;
        public (int X, int Y) To { get; } = to;
        public CampaignBossHelpers.ArenaMarker? Endpoint { get; } = endpoint;
        public uint Beam;
        public bool Touches((int X, int Y) at) => ArakaaliLasers.Field.LineDistance(at, From, To) <= MinotaurArcWidth;
    }

    internal static async Task TickMinotaurArcTraps(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        var guardian = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == MinotaurVariety);
        bool Current() => ReferenceEquals(player.Area, area) && guardian.Value is { } boss && MonsterPresent(player, guardian.Key, boss);
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea).ToArray();
        if (!Current())
        {
            if (!MinotaurArcFields.TryGetValue(area, out var retired) || retired.Active == 0) return;
            foreach (var lane in retired.Lanes.Take(retired.Active))
            {
                if (lane.Beam != 0) await SendWorldRemoval(player, lane.Beam, null);
                await PresentMinotaurArcEndpoint(player, lane, 1);
                lane.Beam = 0;
            }
            foreach (var peer in peers) await ReleasePlayerDebuff(peer, retired);
            retired.Active = 0;
            retired.Exposure.Clear();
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
            await CampaignBossHelpers.BindSceneMarkers(player, markers, "Minotaur arc trap endpoint");
            var lanes = new List<MinotaurArcLane>();
            foreach (var start in placements.Of(MinotaurArcTrapType + "1"))
            {
                if (endpoints.Count == 0) break;
                var from = (start.X, start.Y);
                int index = Enumerable.Range(0, endpoints.Count)
                    .MinBy(i => Dist(from, (endpoints[i].X, endpoints[i].Y)));
                var end = endpoints[index];
                endpoints.RemoveAt(index);
                lanes.Add(new(from, (end.X, end.Y), markers.FirstOrDefault(m => m.X == end.X && m.Y == end.Y)));
            }

            var stats = GolemData.Skill(SkillsFor(player), MinotaurArcTrap, minotaur.Level).Stats;
            double min = stats.GetValueOrDefault(Stat.SecondaryMinimumBaseLightningDamage);
            double max = stats.GetValueOrDefault(Stat.SecondaryMaximumBaseLightningDamage);
            double scaled = (min + max) / 2 * DamageFactor(stats.GetValueOrDefault(Stat.DamagePlusPctVsPlayers));
            var lightning = DamagePacket.Of(DamageType.Lightning, scaled, scaled);
            field = MinotaurArcFields.GetValue(area, _ => new(lanes.ToArray(), lightning));
        }

        field.Active = Math.Max(field.Active, Math.Min(stage, field.Lanes.Length));
        var active = field.Lanes.Take(field.Active).ToArray();
        foreach (var lane in active)
        {
            if (lane.Beam != 0 || !Current()) continue;
            uint visual = player.TakeObjectId();
            var beam = new BeamEffectObject(lane.From.X, lane.From.Y, 0, lane.To.X * BeamEffectObject.WorldPerCell,
                lane.To.Y * BeamEffectObject.WorldPerCell, 0, MinotaurArcBeam);
            if (!await SendWorldCreate(player, visual, () => InstanceEntities.CreateObject(visual,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), "Minotaur lightning wall",
                Current, wake: true, awaitBirth: false)) continue;
            lane.Beam = visual;
            await PresentMinotaurArcEndpoint(player, lane, 2);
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
                            15, .35, now, defences, peer.IncomingHitRandom));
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

    static async Task PresentMinotaurArcEndpoint(Player player, MinotaurArcLane lane, byte state)
    {
        if (lane.Endpoint is not { } marker || !player.Instance.World.SceneObjects.TryGetValue(marker.Key, out var entry)) return;
        state = Math.Clamp(state, (byte)1, (byte)2);
        int index = QuestObject.TransitionableIndex(entry.Object.Components);
        if (index < 0) return;
        player.Instance.World.SceneObjects[marker.Key] = (entry.Id, entry.Type, entry.Object with { TransitionState = state });
        await SendWorldRecord(player, marker.Id, InstanceEntities.TransitionableUpdate(marker.Id, (byte)index, state), null);
    }
}
