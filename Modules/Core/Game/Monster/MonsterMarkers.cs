using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// A monster's delayed strikes, for any monster skill whose area lands after its cast (MonsterAttack.Strike: Storm
/// Call's): the action's contact sets a marker at its aim with the skill's marker art, and when the marker's time is up
/// its area hit lands there with the owner's stats, the impact art drawn at the area's size. A strike that calls the
/// other markers down calls every marker of the same skill its owner has out. Markers leave with their owner.
/// </summary>
public static partial class Game
{
    sealed class AreaMarkers
    {
        public readonly Dictionary<uint, MonsterPlacedObjects.Marker> Markers = [];
        public readonly Dictionary<uint, double> Impacts = [];
    }
    static readonly RuleTable<GameArea, AreaMarkers> MonsterMarkers = new();

    static async Task PlaceMonsterMarker(Player player, uint id, SpawnedMonster m, MonsterAttack a,
        MonsterDelayedStrike strike, (int X, int Y) aim)
    {
        if (a.Effect is not int effect) return;
        uint placed = 0;
        await SendWorldBatch(player, [], admission =>
        {
            if (!MonsterPresent(player, id, m)) return null;
            double now = AreaTime(player);
            uint marker = player.TakeObjectId();
            var payload = a with { Strike = null };
            if (strike.PulseSeconds > 0)
            {
                double areaScale = m.Effects.AreaScaleFactor;
                strike = strike with { PulseRadius = strike.PulseRadius * areaScale, TargetRadius = strike.TargetRadius * areaScale };
            }
            MonsterMarkers.GetOrCreateValue(player.Area).Markers[marker] = new(marker, id, m, effect, payload, strike, aim, now + strike.Seconds)
            {
                NextPulseAt = now + strike.PulseSeconds,
            };
            placed = marker;
            if (strike.MarkerArt is not { } art) return null;
            var bytes = new WorldRecordBuilder(player, admission);
            bytes.Create(marker, InstanceEntities.CreateObject(marker, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(aim.X, aim.Y, art) { Flags0 = EffectObject.FixedRotation }.Blob()));
            bytes.Presentation(marker, InstanceProtocol.EnterWakeZone(marker));
            return bytes.Build();
        });
        if (placed != 0)
            Console.WriteLine($"[gateway] {player.Connection.Remote} monster 0x{id:x} ({m.Label}) sets marker 0x{placed:x} at ({aim.X}, {aim.Y}), "
                + $"strikes in {strike.Seconds:0.00}s, radius {a.AreaRadius:0.#}; art {strike.MarkerArt ?? "none"}");
    }

    /// <summary>Each tick: markers whose owner is gone leave, due markers (with the others they call down) strike, and
    /// impact art whose time is up leaves.</summary>
    static async Task MonsterMarkersTick(Player player)
    {
        var area = player.Area;
        if (!MonsterMarkers.TryGetValue(area, out var placed) || (placed.Markers.Count == 0 && placed.Impacts.Count == 0))
            return;
        List<MonsterPlacedObjects.Marker> struck = [];
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area))
                return null;
            double now = AreaTime(player);
            var bytes = new WorldRecordBuilder(player, admission);
            foreach (var (impact, until) in placed.Impacts.ToArray())
                if (now >= until)
                {
                    placed.Impacts.Remove(impact);
                    bytes.Remove(impact);
                }
            foreach (var marker in placed.Markers.Values.ToArray())
            {
                if (!placed.Markers.ContainsKey(marker.Id)) continue;
                bool owner = MarkerOwnerPresent(area, marker);
                if (owner && now < marker.StrikeAt)
                {
                    double interval = marker.Strike.PulseSeconds;
                    if (interval > 0 && now >= marker.NextPulseAt)
                    {
                        marker.NextPulseAt += (1 + Math.Floor((now - marker.NextPulseAt) / interval)) * interval;
                        if (MonsterMarkerPulseTarget(player, marker, now) is { } target)
                            Strike(marker with { At = target, Payload = marker.Payload with { AreaRadius = marker.Strike.PulseRadius } });
                    }
                    continue;
                }
                var going = !owner || !marker.Strike.StrikesTogether ? [marker]
                    : placed.Markers.Values.Where(o => o.Owner == marker.Owner && o.Effect == marker.Effect).ToList();
                foreach (var gone in going)
                {
                    placed.Markers.Remove(gone.Id);
                    if (gone.Strike.MarkerArt is not null) bytes.Remove(gone.Id);
                    if (owner) Strike(gone);
                }
            }
            return bytes.Count > 0 ? bytes.Build() : null;

            void Strike(MonsterPlacedObjects.Marker going)
            {
                struck.Add(going);
                if (going.Strike.ImpactArt is not { } art) return;
                uint impact = player.TakeObjectId();
                placed.Impacts[impact] = now + going.Strike.ImpactSeconds;
                bytes.Create(impact, InstanceEntities.CreateObject(impact, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(going.At.X, going.At.Y, art)
                    { Flags0 = EffectObject.FixedRotation, Scale = AreaArtScale(going.Payload.AreaRadius, art) }.Blob()));
                bytes.Presentation(impact, InstanceProtocol.EnterWakeZone(impact));
            }
        });
        if (struck.Count == 0) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} monster markers strike: " + string.Join(", ", struck.Select(s => $"0x{s.Id:x} of 0x{s.Owner:x}")));
        var peers = AreaPlayers(player).ToArray();
        foreach (var marker in struck)
        {
            await Task.WhenAll(peers.Select(peer => StrikeMarker(peer, area, marker)));
            if (ReferenceEquals(player.Area, area) && MarkerOwnerPresent(area, marker))
                await LeaveSkillGround(player, marker.Owner, marker.Payload, marker.At);
        }
    }

    static Task StrikeMarker(Player peer, GameArea area, MonsterPlacedObjects.Marker marker)
    {
        bool Owner() => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area)
            && MarkerOwnerPresent(area, marker);
        if (!Owner() || !peer.Connection.PlayerSent || peer.PlayerUpdatesState is not PlayerUpdatesState updates)
            return Task.CompletedTask;
        return AsPlayer(peer, updates, () => MonsterDetachedAreaHit(peer, marker.Owner, marker.Monster,
            marker.Payload with { Ground = null }, marker.At, marker.Payload.AreaRadius, peer.NextActionSequence(), Owner));
    }

    static bool MarkerOwnerPresent(GameArea area, MonsterPlacedObjects.Marker marker) =>
        ReferenceEquals(area.Monsters.GetValueOrDefault(marker.Owner), marker.Monster)
        && !marker.Monster.Dead && marker.Monster.Life > 0;
    static (int X, int Y)? MonsterMarkerPulseTarget(Player player, MonsterPlacedObjects.Marker marker, double now)
    {
        if (InGracePeriod(player)) return null;
        List<(int X, int Y)> targets = [];
        if (player.PlayerLife > 0) Consider(player.Walk.Position(now));
        var fighters = player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values);
        foreach (var fighter in fighters.DistinctBy(fighter => fighter.Id))
            if (fighter.Monster.Life > 0 && !fighter.Monster.Dead) Consider(fighter.Monster.Walk.Position(now));
        return targets.Count == 0 ? null : targets[AreaRng(player).Next(targets.Count)];

        void Consider((int X, int Y) at)
        {
            if (Dist(marker.At, at) <= marker.Strike.TargetRadius) targets.Add(at);
        }
    }
}
