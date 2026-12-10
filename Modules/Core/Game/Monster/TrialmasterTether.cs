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
    static readonly IReadOnlyDictionary<uint, int> NoStats = new Dictionary<uint, int>();
    static readonly Store<Player, Tether> Players = new();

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
        uint Heart, uint Beam, byte HeartTransition, byte BeamTransition, (int X, int Y) At, double Until, Profile Profile);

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
        if (player.Instance is not { } instance || QuestObjectTypes.Find(Art + "TetherSpike") is not { } heart
            || QuestObjectTypes.Find(Art + "TetherBeam") is not { } beam || !QuestObject.CanSerialize(heart.Components)) return;
        int heartComponent = QuestObject.TransitionableIndex(heart.Components);
        int beamComponent = QuestObject.TransitionableIndex(beam.Components);
        var profile = Parameters(use.Stats);
        if (heartComponent < 0 || beamComponent < 0 || profile.BreakRange <= profile.SlowRange || use.Seconds <= 0) return;

        var state = Players.GetValue(player, _ => new());
        await state.Sync.WaitAsync();
        try
        {
            if (!ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, boss, source, action)
                || player.PlayerLife == 0 || InGracePeriod(player)) return;
            if (state.Active is { } prior) await End(player, state, prior, snap: false);
            if (!ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, boss, source, action)) return;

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
            var chain = new Chain(instance, boss, source, snap, heartId, beamId,
                (byte)heartComponent, (byte)beamComponent, at, now + use.Seconds, profile);
            state.Active = chain;
            await SendWorldCreate(player, heartId, InstanceEntities.CreateObject(heartId,
                InstanceEntities.ObjectTypeHash(Art + "TetherSpike"), shape.Blob()), "Trialmaster's heart");
            if (!Current(player, chain)) return;
            await SendWorldCreate(player, beamId, InstanceEntities.CreateObject(beamId,
                InstanceEntities.ObjectTypeHash(Art + "TetherBeam"), rope.Blob()), "Trialmaster's tether");
            if (Current(player, chain)) await HoldPlayerDebuff(player, chain, DisplayBuff, heartId, NoStats);
        }
        finally { state.Sync.Release(); }
    }

    static bool Current(Player player, Chain chain) =>
        ReferenceEquals(player.Instance, chain.Instance) && MonsterPresent(player, chain.Boss, chain.Source) && player.PlayerLife > 0;

    public static async Task Tick(Player player)
    {
        if (!Players.TryGetValue(player, out var state) || !state.Sync.Wait(0)) return;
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
                await HoldPlayerDebuff(player, state, SlowBuff, chain.Heart,
                    new Dictionary<uint, int> { [Stat.TrialmasterTetherMovementSpeedPlusPctFinal] = chain.Profile.MovementPct });
            else
                await ReleasePlayerDebuff(player, state);
        }
        finally { state.Sync.Release(); }
    }

    public static async Task Leave(Player player)
    {
        if (!Players.TryGetValue(player, out var state)) return;
        await state.Sync.WaitAsync();
        try
        {
            if (state.Active is { } chain) await End(player, state, chain, snap: false);
        }
        finally { state.Sync.Release(); }
    }

    static async Task End(Player player, Tether state, Chain chain, bool snap)
    {
        state.Active = null;
        await ReleasePlayerDebuff(player, chain);
        await ReleasePlayerDebuff(player, state);
        if (!ReferenceEquals(player.Instance, chain.Instance)) return;
        if (snap)
        {
            MonsterHitOutcome? hit = null;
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
            SendAfter(player, .5, () => RemoveArt(player, chain));
        }
        else await RemoveArt(player, chain);
    }

    static async Task RemoveArt(Player player, Chain chain)
    {
        if (!ReferenceEquals(player.Instance, chain.Instance)) return;
        await SendWorldRemoval(player, chain.Beam, "Trialmaster's tether ends");
        if (ReferenceEquals(player.Instance, chain.Instance))
            await SendWorldRemoval(player, chain.Heart, "Trialmaster's heart vanishes");
    }
}
