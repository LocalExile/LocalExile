using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

public static class SareshPhase
{
    public const string Area = "FaridunLeagueBoss";
    public const int Slam = 8380;
    public const int Emerge = 8381;
    public const int Initial = 7704;
    public const int Final = 7705;
    public const double InitialContact = 1.919;
    public const double SlamStart = 2.6;
    public const double SlamContact = 2.0265;
    const string ImpactArt = "Metadata/Effects/Spells/monsters_effects/League_Faridun/Saresh/transition_slam.ao";
    static readonly RuleTable<SpawnedMonster, Sequence> Sequences = new();

    sealed class Sequence
    {
        public double Start;
        public ushort ActionSequence;
        public (int X, int Y) Body;
        public (int X, int Y) SlamAt;
        public int Step;
        public bool WasNonBlocking;
        public List<TimedEffect> Effects { get; } = [];
    }

    public static bool Continuation(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 10536 && effect is Slam or Emerge or Initial or Final;

    public static LifePhaseGate? Phases(string area, MonsterCatalog.Variety variety) =>
        area == Area && variety.Row == 10536 ? new([50]) : null;

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || player.Paused || player.Closed || player.LeavingArea || !IsMonsterRunner(player)) return;
        double now = AreaTime(player);
        await ExpireSareshPillarEffects(player, now);
        var found = player.Area.Monsters.FirstOrDefault(entry => entry.Value.Variety?.Row == 10536);
        if (found.Value is not { LifePhases: { } phases } boss || !MonsterPresent(player, found.Key, boss)) return;
        uint id = found.Key;
        await TickSareshPillars(player, id, boss, now);
        var sequence = Sequences.GetValue(boss, _ => new());
        if (sequence.Step == 0)
        {
            using (ProjectileMutation(player))
            {
                if (!phases.Active && !phases.Begin(boss.Life, boss.MaxLife)) return;
                sequence.Start = now;
                sequence.WasNonBlocking = boss.NonBlocking;
                sequence.Body = boss.Walk.Position(now);
                boss.ActionGeneration++;
                boss.ClientSwingAt = null;
                boss.NonBlocking = true;
                boss.BusyUntil = double.PositiveInfinity;
                boss.Walk.Teleport(sequence.Body.X, sequence.Body.Y, now);
            }
            sequence.Step = 1;
            await SetMonsterStateAsync(player, id, boss, "phase_sequence", 1);
            await Cast(Emerge, sequence.Body);
            return;
        }
        if (!phases.Active) return;
        double elapsed = now - sequence.Start;
        if (sequence.Step == 1 && elapsed >= InitialContact)
        {
            sequence.Step = 2;
            await Land(Initial, sequence.Body, radius: 23);
            return;
        }
        if (sequence.Step == 2 && elapsed >= SlamStart)
        {
            sequence.Step = 3;
            var aim = player.Walk.Position(now);
            double angle = Math.Atan2(aim.Y - sequence.Body.Y, aim.X - sequence.Body.X);
            double contact = 230.634 / WorldUnits.PerCell;
            sequence.SlamAt = WalkableNear(player, ((int)Math.Round(sequence.Body.X + contact * Math.Cos(angle)),
                (int)Math.Round(sequence.Body.Y + contact * Math.Sin(angle))));
            await Cast(Slam, sequence.SlamAt);
            return;
        }
        if (sequence.Step == 3 && elapsed >= SlamStart + SlamContact)
        {
            sequence.Step = 4;
            await SetMonsterStateAsync(player, id, boss, "phase_sequence", 2);
            await SpawnTimedEffect(player, sequence.Effects, sequence.SlamAt, ImpactArt, now + 1.35);
            await Land(Final, sequence.SlamAt, radius: 32);
            return;
        }
        if (sequence.Step != 4 || elapsed < SlamStart + 4.198) return;
        await ClearAllEffects(player, sequence.Effects);
        using (ProjectileMutation(player))
        {
            if (!MonsterPresent(player, id, boss)) return;
            phases.Finish();
            boss.NonBlocking = sequence.WasNonBlocking;
            boss.BusyUntil = now;
            boss.Aggro = true;
        }
        sequence.Step = 5;

        async Task Cast(int effect, (int X, int Y) at)
        {
            if (boss.Kit.FirstOrDefault(e => e.Effect == effect) is not { } skill) return;
            sequence.ActionSequence = player.NextActionSequence();
            await SendWorldRecord(player, id, InstanceProtocol.ActionStartedNow(id,
                sequence.Body.X, sequence.Body.Y, at.X, at.Y, skill.Attack.SkillId, sequence.ActionSequence, player.MonsterOrderFlags, 0),
                null, () => MonsterPresent(player, id, boss));
        }

        Task Land(int effect, (int X, int Y) at, double radius) =>
            LandSareshPhase(player, id, boss, effect, at, radius, sequence.ActionSequence);
    }
}

public static partial class Game
{
    internal static async Task LandSareshPhase(Player player, uint id, SpawnedMonster boss, int effect,
        (int X, int Y) at, double radius, ushort sequence, DamageType damageType = DamageType.Physical)
    {
        if (boss.Kit.FirstOrDefault(e => e.Effect == effect) is not { } skill) return;
        var (min, max) = Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (1, 1);
        var native = GolemData.Skill(SkillsFor(player), effect, boss.Level);
        var hit = skill.Attack with { Spell = true,
            Damage = DamagePacket.Of(damageType, min, max).Scale(native.Multiplier) };
        var area = player.Area;
        foreach (var peer in AreaPlayers(player))
        {
            bool Present() => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area)
                && MonsterPresent(player, id, boss);
            if (Present() && peer.PlayerUpdatesState is PlayerUpdatesState updates)
                await AsPlayer(peer, updates, () => MonsterDetachedAreaHit(peer, id, boss, hit, at,
                    radius * boss.Effects.AreaScaleFactor, sequence, Present));
        }
    }
}
