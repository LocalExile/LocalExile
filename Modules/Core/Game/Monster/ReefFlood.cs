using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;

public static partial class Game
{
    internal const string ReefFloodArea = "MapWorldsReef";
    const int ReefNassar = 5496, ReefFloodEffect = 6362;
    const string ReefWave = "Metadata/Effects/Spells/monsters_effects/act6/Brine_King/tidal_wave/tidal_wave";
    static readonly RuleTable<GameArea, ReefFlood> ReefFloods = new();

    sealed class ReefFlood((int X, int Y) center, double radius)
    {
        public readonly (int X, int Y) Center = center;
        public readonly double Radius = radius;
        public readonly Dictionary<Player, ArenaHazards.Exposure> Exposure = [];
        public readonly HashSet<Player> WaveViews = [];
        public uint Wave;
        public double Started, Ends;
        public byte WaveState;
    }

    internal static bool ReefFloodSkill(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == ReefNassar && effect == ReefFloodEffect;

    static StateMachineData? ReefStartStates(string area, MonsterCatalog.Variety variety) =>
        area == ReefFloodArea && variety.Row == ReefNassar ? variety.StateMachine?.Set("rock_mode", 1) : null;

    static LifePhaseGate? ReefFloodPhases(string area, MonsterCatalog.Variety variety) =>
        area == ReefFloodArea && variety.Row == ReefNassar ? new([75, 50, 25]) : null;

    internal static async Task TickReefFlood(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        var found = area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == ReefNassar && !entry.Value.Dead);
        if (found.Value is not { LifePhases: { } phases } boss)
        {
            if (ReefFloods.TryGetValue(area, out var previous) && previous.Wave != 0)
            {
                uint wave = previous.Wave;
                previous.Wave = 0;
                foreach (var viewer in previous.WaveViews.Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea))
                    await SendWorldRemoval(viewer, wave, null);
                previous.WaveViews.Clear();
                previous.Exposure.Clear();
            }
            return;
        }

        uint id = found.Key;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, id, boss);
        double now = AreaTime(player);
        var flood = ReefFloods.GetValue(area, _ =>
        {
            var placed = AreaPlacements(player);
            var middle = placed.Of("Metadata/MiscellaneousObjects/ArenaMiddle").FirstOrDefault();
            var center = middle is null ? boss.SpawnAnchor : (middle.X, middle.Y);
            var edges = placed.Of("Metadata/Monsters/BrineKing/Minion/BrineKingMinionSpawner");
            double radius = edges.Count == 0 ? 67 : edges.Average(edge => ArenaHazards.Distance(center, (edge.X, edge.Y)));
            return new(center, radius > 0 ? radius : 67);
        });
        bool started;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            started = phases.Begin(boss.Life, boss.MaxLife);
            if (started)
            {
                var at = boss.Walk.Position(now);
                boss.Walk.Teleport(at.X, at.Y, now);
                boss.ActionGeneration++;
                boss.ClientSwingAt = null;
                boss.BusyUntil = double.PositiveInfinity;
                SetInvulnerable(player, id, boss, true, 350);
                flood.Started = now;
                flood.Ends = now + SkillsFor(player).CastTimeMs(ReefFloodEffect) / 1000d;
            }
        }
        if (started && boss.Kit.FirstOrDefault(skill => skill.Effect == ReefFloodEffect) is { } cast)
        {
            var at = boss.Walk.Position(now);
            await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id, at.X, at.Y,
                flood.Center.X, flood.Center.Y, cast.Attack.SkillId, player.NextActionSequence(), player.MonsterOrderFlags, targetObjectId: 0),
                "[Reef] Nassar floods the arena", Current);
        }
        if (!phases.Active && phases.Completed == 0) return;
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea).ToArray();
        foreach (var peer in flood.Exposure.Keys.Where(peer => !peers.Contains(peer)).ToArray())
            flood.Exposure.Remove(peer);
        flood.WaveViews.RemoveWhere(peer => !peers.Contains(peer));
        bool ending = phases.Active && now >= flood.Ends;
        int round = phases.Completed;
        double outside = flood.Radius * (1 - .25 * round);
        if (phases.Active)
            outside += (flood.Radius * .25 - outside) * Math.Clamp((now - flood.Started) / 3, 0, 1);

        byte state = phases.Active
            ? (byte)((now < flood.Started + 3 ? 2 : 3) + 4 * round)
            : (byte)(round == 3 ? 11 : 1 + 4 * round);
        if (flood.Wave == 0) flood.Wave = player.TakeObjectId();
        uint waveId = flood.Wave;
        var raw = ArenaHazards.Dot(player, ReefFloodEffect, boss.Level, minion: false);
        var minionRaw = ArenaHazards.Dot(player, ReefFloodEffect, boss.Level, minion: true);
        foreach (var peer in peers)
        {
            bool ViewerCurrent() => Current() && ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea;
            if (!flood.WaveViews.Contains(peer))
            {
                var wave = new QuestObject(flood.Center.X, flood.Center.Y, ["Positioned", "BaseEvents", "Animated", "Transitionable"],
                    TransitionState: state);
                if (await SendWorldCreate(peer, waveId,
                    () => InstanceEntities.CreateObject(waveId, InstanceEntities.ObjectTypeHash(ReefWave), wave.Blob()),
                    "[Reef] tidal wall", ViewerCurrent, wake: true, awaitBirth: false))
                    flood.WaveViews.Add(peer);
            }
            else if (state != flood.WaveState)
                await SendWorldRecord(peer, waveId, InstanceEntities.TransitionableUpdate(waveId, 3, state), null, ViewerCurrent);
            if (!flood.Exposure.TryGetValue(peer, out var exposure))
                flood.Exposure[peer] = exposure = new() { Last = now };
            await ArenaHazards.Ground(peer, exposure, ending ? flood.Ends : now, (at, minion) =>
            {
                double distance = ArenaHazards.Distance(at, flood.Center);
                return distance > outside && distance <= flood.Radius + 10
                    ? minion ? minionRaw : raw : DamagePacket.Empty;
            }, ViewerCurrent);
        }
        flood.WaveState = state;
        if (!ending) return;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            SetInvulnerable(player, id, boss, false, 350);
            phases.Finish();
            boss.BusyUntil = now + .5;
        }
    }
}
