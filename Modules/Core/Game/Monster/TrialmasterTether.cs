using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

internal static class TrialmasterTether
{
    internal const int Effect = 11839;
    const string Art = "Metadata/Effects/Spells/monsters_effects/League_Ultimatum/Trialmaster/";
    const ushort DisplayBuff = 1805, SlowBuff = 1804, BeamRow = 432;
    const double SnapArtRemoveSeconds = .5;
    static readonly IReadOnlyDictionary<uint, int> DisplayStats = new Dictionary<uint, int>
    {
        [Stat.YourTravelSkillsAreDisabled] = 1,
    };
    static readonly Store<Player, Tether> Players = new();
    static readonly ConcurrentDictionary<PendingArt, byte> PendingArtRemovals = new();
    static volatile bool unloaded;

    internal enum Pressure { Slack, Slow, Snap }

    internal sealed record Profile(int SlowRange, int BreakRange, int MovementPct)
    {
        public Pressure At(double distance) =>
            distance > BreakRange ? Pressure.Snap : distance > SlowRange ? Pressure.Slow : Pressure.Slack;
    }

    sealed class Tether
    {
        public readonly SemaphoreSlim Sync = new(1, 1);
        public Chain? Active;
    }

    sealed record Chain(InstanceState Instance, uint Boss, SpawnedMonster Source, MonsterAttack Attack,
        uint Heart, uint Beam, byte HeartTransition, byte BeamTransition, (int X, int Y) At, double Until, Profile Profile,
        IReadOnlyDictionary<uint, int> SlowStats);

    sealed record PendingArt(InstanceState Instance, uint Beam, uint Heart);

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        effect == Effect && variety?.Row is 9055 or 9057;

    internal static MonsterSkillUse Use(SkillCatalog catalog, byte level)
    {
        var stats = GolemData.Skill(catalog, Effect, level).Stats;
        return new(MonsterSkillShape.TargetDebuff, DisplayBuff,
            stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, stats);
    }

    internal static Profile Parameters(IReadOnlyDictionary<uint, int> stats) =>
        new(stats.GetValueOrDefault(Stat.GeometryAttackLength), stats.GetValueOrDefault(Stat.WallMaximumLength),
            stats.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal));

    public static async Task Start(Player player, uint boss, SpawnedMonster source, int action, MonsterAttack attack, MonsterSkillUse use)
    {
        if (unloaded || player.Instance is not { } instance || QuestObjectTypes.Find(Art + "TetherSpike") is not { } heart
            || QuestObjectTypes.Find(Art + "TetherBeam") is not { } beam || !QuestObject.CanSerialize(heart.Components)) return;
        int heartComponent = QuestObject.TransitionableIndex(heart.Components);
        int beamComponent = QuestObject.TransitionableIndex(beam.Components);
        var profile = Parameters(use.Stats);
        if (heartComponent < 0 || beamComponent < 0 || profile.BreakRange <= profile.SlowRange || use.Seconds <= 0) return;

        var state = Players.GetValue(player, _ => new());
        await state.Sync.WaitAsync();
        try
        {
            if (unloaded || !ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, boss, source, action)
                || player.PlayerLife == 0 || InGracePeriod(player)) return;
            if (Interlocked.Exchange(ref state.Active, null) is { } prior) await End(player, state, prior, snap: false);
            if (unloaded || !ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, boss, source, action)
                || player.PlayerLife == 0 || InGracePeriod(player)) return;

            double now = AreaTime(player);
            var at = player.Walk.Position(now);
            uint heartId = player.TakeObjectId(), beamId = player.TakeObjectId();
            var shape = new QuestObject(at.X, at.Y, heart.Components, TransitionState: 1) { Awake = true };
            var rope = new BeamEffectObject(at.X, at.Y, heartId, at.X * BeamEffectObject.WorldPerCell,
                at.Y * BeamEffectObject.WorldPerCell, player.Id, BeamRow) { TransitionState = 1 };
            var snap = attack with
            {
                Use = null,
                NoContact = false,
                StunDurationIncrease = use.Stats.GetValueOrDefault(Stat.BaseStunDurationPlusPct),
            };
            var slowStats = new Dictionary<uint, int>
            {
                [Stat.TrialmasterTetherMovementSpeedPlusPctFinal] = profile.MovementPct,
            };
            var chain = new Chain(instance, boss, source, snap, heartId, beamId,
                (byte)heartComponent, (byte)beamComponent, at, now + use.Seconds, profile, slowStats);
            bool heartCreated = false, beamCreated = false, committed = false;
            try
            {
                heartCreated = await SendWorldCreate(player, heartId, InstanceEntities.CreateObject(heartId,
                    InstanceEntities.ObjectTypeHash(Art + "TetherSpike"), shape.Blob()), "Trialmaster's heart");
                if (!heartCreated || !Current(player, chain)) return;
                beamCreated = await SendWorldCreate(player, beamId, InstanceEntities.CreateObject(beamId,
                    InstanceEntities.ObjectTypeHash(Art + "TetherBeam"), rope.Blob()), "Trialmaster's tether");
                if (!beamCreated || !Current(player, chain)) return;
                state.Active = chain;
                await HoldPlayerDebuff(player, chain, DisplayBuff, heartId, DisplayStats);
                if (!Current(player, chain))
                {
                    await End(player, state, chain, snap: false);
                    committed = true;
                    return;
                }
                committed = true;
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
            finally
            {
                if (!committed)
                {
                    Interlocked.CompareExchange(ref state.Active, null, chain);
                    await SafeReleaseDebuff(player, chain);
                    await SafeReleaseDebuff(player, state);
                    var areaObjects = instance.World.Area.Objects;
                    uint removeBeam = beamCreated || areaObjects.Has(beamId) ? beamId : 0;
                    uint removeHeart = heartCreated || areaObjects.Has(heartId) ? heartId : 0;
                    if (removeBeam != 0 || removeHeart != 0)
                        await RemoveArt(player, instance, removeBeam, removeHeart);
                }
            }
        }
        finally { state.Sync.Release(); }
    }

    static bool Current(Player player, Chain chain) =>
        !unloaded && !player.Closed && !player.LeavingArea
        && ReferenceEquals(player.Instance, chain.Instance)
        && MonsterPresent(player, chain.Boss, chain.Source)
        && player.PlayerLife > 0;

    public static async Task Tick(Player player)
    {
        if (unloaded || !Players.TryGetValue(player, out var state) || !state.Sync.Wait(0)) return;
        try
        {
            if (state.Active is not { } chain) return;
            double now = AreaTime(player);
            if (!Current(player, chain) || now >= chain.Until)
            {
                await End(player, state, chain, snap: false);
                return;
            }
            var pressure = chain.Profile.At(ArenaHazards.Distance(chain.At, player.Walk.Position(now)));
            if (pressure == Pressure.Snap)
                await End(player, state, chain, snap: true);
            else if (pressure == Pressure.Slow)
            {
                try { await HoldPlayerDebuff(player, state, SlowBuff, chain.Heart, chain.SlowStats); }
                catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
            }
            else
                await SafeReleaseDebuff(player, state);
        }
        finally { state.Sync.Release(); }
    }

    public static async Task Leave(Player player)
    {
        var instance = player.Instance;
        if (Players.TryGetValue(player, out var state))
        {
            await state.Sync.WaitAsync();
            try
            {
                if (Interlocked.Exchange(ref state.Active, null) is { } chain)
                    await End(player, state, chain, snap: false);
            }
            finally { state.Sync.Release(); }
        }
        if (instance is not null && LiveAreaPlayer(player, instance) is null)
        {
            foreach (var pending in PendingArtRemovals.Keys)
                if (ReferenceEquals(pending.Instance, instance) && PendingArtRemovals.TryRemove(pending, out _))
                    RemoveArtDeferred(instance.World.Area, pending.Beam, pending.Heart, player);
        }
    }

    internal static void CleanupOnUnload()
    {
        unloaded = true;
        foreach (var (player, state) in Players)
        {
            if (Interlocked.Exchange(ref state.Active, null) is not { } chain) continue;
            _ = SafeReleaseDebuff(player, chain);
            _ = SafeReleaseDebuff(player, state);
            RemoveArtDeferred(chain.Instance.World.Area, chain.Beam, chain.Heart, player);
        }
        foreach (var pending in PendingArtRemovals.Keys)
            if (PendingArtRemovals.TryRemove(pending, out _))
                RemoveArtDeferred(pending.Instance.World.Area, pending.Beam, pending.Heart);
    }

    static async Task SafeReleaseDebuff(Player player, object holder)
    {
        try { await ReleasePlayerDebuff(player, holder); }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
    }

    static async Task End(Player player, Tether state, Chain chain, bool snap)
    {
        Interlocked.CompareExchange(ref state.Active, null, chain);
        await SafeReleaseDebuff(player, chain);
        await SafeReleaseDebuff(player, state);
        if (!ReferenceEquals(player.Instance, chain.Instance))
        {
            await RemoveArt(player, chain.Instance, chain.Beam, chain.Heart);
            return;
        }
        if (snap && !unloaded)
        {
            MonsterHitOutcome? hit = null;
            try
            {
                await SendWorldRecord(player, chain.Boss, [], null, atGate: () =>
                {
                    if (!Current(player, chain) || InGracePeriod(player)) return null;
                    double now = AreaTime(player);
                    hit = CommitMonsterHitLocked(player, chain.Boss, chain.Source, chain.Attack, now,
                        player.Walk.Position(now), chain.At, checkRange: false, sequence: player.NextActionSequence());
                    return hit?.HitPacket;
                });
                if (hit is not null) await PresentMonsterHit(player, chain.Boss, hit);
                await SendWorldRecord(player, chain.Beam, InstanceEntities.TransitionableUpdate(chain.Beam, chain.BeamTransition, 2), null);
                await SendWorldRecord(player, chain.Heart, InstanceEntities.TransitionableUpdate(chain.Heart, chain.HeartTransition, 2), null);
            }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
            {
                await RemoveArt(player, chain.Instance, chain.Beam, chain.Heart);
                return;
            }
            var pending = new PendingArt(chain.Instance, chain.Beam, chain.Heart);
            PendingArtRemovals[pending] = 0;
            if (unloaded)
            {
                if (PendingArtRemovals.TryRemove(pending, out _))
                    RemoveArtDeferred(chain.Instance.World.Area, chain.Beam, chain.Heart, player);
                return;
            }
            SendAfter(player, SnapArtRemoveSeconds, () => RemovePendingArt(player, pending));
        }
        else await RemoveArt(player, chain.Instance, chain.Beam, chain.Heart);
    }

    static async Task RemovePendingArt(Player preferred, PendingArt pending)
    {
        if (!PendingArtRemovals.TryRemove(pending, out _)) return;
        await RemoveArt(preferred, pending.Instance, pending.Beam, pending.Heart);
    }

    static async Task RemoveArt(Player preferred, InstanceState instance, uint beam, uint heart)
    {
        if (beam == 0 && heart == 0) return;
        var area = instance.World.Area;
        if (!instance.World.Clock.IsRunning)
        {
            RemoveArtDeferred(area, beam, heart, preferred);
            return;
        }
        if (beam != 0 && LiveAreaPlayer(preferred, instance) is { } beamLive)
        {
            try { await SendWorldRemoval(beamLive, beam, "Trialmaster's tether ends"); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }
        if (heart != 0 && LiveAreaPlayer(preferred, instance) is { } heartLive)
        {
            try { await SendWorldRemoval(heartLive, heart, "Trialmaster's heart vanishes"); }
            catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        }
        uint leftoverBeam = beam != 0 && area.Objects.Has(beam) ? beam : 0;
        uint leftoverHeart = heart != 0 && area.Objects.Has(heart) ? heart : 0;
        if (leftoverBeam != 0 || leftoverHeart != 0)
            RemoveArtDeferred(area, leftoverBeam, leftoverHeart, preferred);
    }

    static void RemoveArtDeferred(GameArea area, uint beam, uint heart, Player? actor = null)
    {
        if (beam == 0 && heart == 0) return;
        void Remove(GameArea world)
        {
            if (beam != 0) world.Delta.RemoveSharedObject(beam, InstanceProtocol.RemoveObject(beam), "Trialmaster's tether ends");
            if (heart != 0) world.Delta.RemoveSharedObject(heart, InstanceProtocol.RemoveObject(heart), "Trialmaster's heart vanishes");
        }
        if (!area.Driven || area.Owned)
        {
            Remove(area);
            return;
        }
        if (actor is not null)
        {
            if (beam != 0) area.Objects.RecordDirect(beam, InstanceProtocol.RemoveObject(beam), AreaDelta.Kind.Remove, actor, "Trialmaster's tether ends");
            if (heart != 0) area.Objects.RecordDirect(heart, InstanceProtocol.RemoveObject(heart), AreaDelta.Kind.Remove, actor, "Trialmaster's heart vanishes");
        }
        area.Defer(Remove);
    }
}
