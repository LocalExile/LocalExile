using GameServer.Core;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryWitheringStep = 10803;
    const string MercenarySlitherStats = "mercenary Withering Step";
    static readonly RuleTable<GameArea, Dictionary<SpawnedMonster, MercenarySlither>> MercenarySlithers = new();

    sealed record MercenarySlither(uint Id, MonsterAttack Attack, double Started, double Until,
        double Initial, double Decay, double Minimum, double Rising,
        int Radius, double WitherSeconds, int Stacks, IReadOnlyDictionary<uint, int> Withered)
    {
        public readonly HashSet<uint> Affected = [];
        public int Movement = -1, Avoidance = -1;

        public double EffectAt(double now)
        {
            double age = Math.Max(0, now - Started);
            double rise = Math.Min(age, Rising);
            double effect = Initial + Decay * rise - Decay * Math.Max(0, age - Rising);
            return effect > Minimum || (Rising > 0 && age < Rising && Initial + Decay * Rising > Minimum && effect > 0)
                ? Math.Max(0, effect) : 0;
        }
    }

    internal static void StartMercenaryWitheringStep(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        IReadOnlyDictionary<uint, int> own)
    {
        if (monster.Effects[Stat.AffectedByElusive] != 0 || own.GetValueOrDefault(Stat.PhaseThroughObjects) == 0) return;
        int Own(uint stat) => own.GetValueOrDefault(stat);
        var effects = monster.Effects;
        int Get(uint stat) => ActorScale.Saturate((long)Own(stat) + effects[stat]);
        double initial = Math.Max(0, 100d + Get(Stat.ElusiveEffectPlusPct) + Get(Stat.SlitherElusiveEffectPlusPct)
            + Get(Stat.ElusiveEffectOnSelfPlusPct) + Get(Stat.BuffEffectOnSelfPlusPct));
        double minimum = Math.Max(0, Get(Stat.ElusiveMinimumEffectPct));
        double decay = 20 * Math.Max(.01, 1 + Get(Stat.ElusiveLossRatePlusPct) / 100d);
        double rising = Math.Max(0, Get(Stat.ElusiveTicksUpInsteadForXMs)) / 1000d;
        double seconds = Math.Max(0, 2 * rising + (initial - minimum) / decay);
        if (initial <= 0 || seconds <= 0) return;
        double now = AreaTime(player);
        double wither = WitherDurationSeconds(SkillDurationModifiers.Seconds(
            Own(Stat.ActiveSkillWitheredBaseDurationMs), key => effects[key], Own), Get);
        int magnitude = (int)Math.Clamp(WitheredPct * (1 + Get(Stat.WitheredEffectPlusPct) / 100d), 0, int.MaxValue);
        var slither = new MercenarySlither(id, attack, now, now + seconds, initial, decay, minimum, rising,
            SkillArea.Radius(WitheringStepBaseRadius, Get, spell: true), wither, Own(Stat.SlitherWitherStacks),
            new Dictionary<uint, int> { [Stat.ChaosDamageTakenPlusPct] = magnitude });
        MercenarySlithers.GetOrCreateValue(player.Area).Add(monster, slither);
        player.Area.Buffs.Set(id, new(WitheringStepBuffRow, id, attack.SkillId, Values: [1, 1, 1], U68: Buff.Seconds(seconds)));
        player.Area.Buffs.Set(id, new(ElusiveBuffRow, id, attack.SkillId, U68: Buff.Seconds(seconds),
            U82: unchecked((ushort)((int)Math.Min(initial, ushort.MaxValue) - 100))));
        PresentMercenarySlither(monster, slither, now);
    }

    static void PresentMercenarySlither(SpawnedMonster monster, MercenarySlither slither, double now)
    {
        double effect = slither.EffectAt(now);
        int movement = (int)Math.Min(int.MaxValue, effect * .30);
        int avoidance = (int)Math.Min(int.MaxValue, effect * .15);
        if (slither.Movement == movement && slither.Avoidance == avoidance) return;
        (slither.Movement, slither.Avoidance) = (movement, avoidance);
        monster.SetTemporaryStats(MercenarySlitherStats, new Dictionary<uint, int>
        {
            [Stat.PhaseThroughObjects] = 1,
            [Stat.AffectedByElusive] = 1,
            [Stat.BaseMovementVelocityPlusPct] = movement,
            [Stat.AvoidDamagePct] = avoidance,
        });
    }

    static void EndMercenaryWitheringStep(GameArea area, SpawnedMonster monster, double? now = null)
    {
        if (!MercenarySlithers.TryGetValue(area, out var active) || !active.Remove(monster, out var slither)) return;
        monster.RemoveTemporaryStats(MercenarySlitherStats);
        area.Buffs.Clear(slither.Id, WitheringStepBuffRow, slither.Id);
        area.Buffs.Clear(slither.Id, ElusiveBuffRow, slither.Id);
        if (now is double at && !monster.Dead && monster.Life > 0)
            BossKits.Consume(monster, slither.Attack, Math.Min(at, slither.Until));
    }

    internal static void RemoveMercenaryWitheringStepsOnUnload()
    {
        foreach (var (area, active) in MercenarySlithers)
        {
            var entries = active.ToArray();
            void Remove(GameArea world)
            {
                foreach (var (monster, slither) in entries)
                {
                    monster.RemoveTemporaryStats(MercenarySlitherStats);
                    world.Buffs.Clear(slither.Id, WitheringStepBuffRow, slither.Id);
                    world.Buffs.Clear(slither.Id, ElusiveBuffRow, slither.Id);
                }
                active.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        MercenarySlithers.Clear();
    }

    static async Task TickMercenaryWitheringStep(Player player)
    {
        if (!IsMonsterRunner(player) || !CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
        var area = player.Area;
        if (!MercenarySlithers.TryGetValue(area, out var active) || active.Count == 0) return;
        KeyValuePair<SpawnedMonster, MercenarySlither>[] casts;
        using (ProjectileMutation(player, advance: false)) casts = active.ToArray();
        foreach (var (monster, slither) in casts)
        {
            bool Current(double now) => ReferenceEquals(active.GetValueOrDefault(monster), slither)
                && now < slither.Until && !monster.Dead && monster.Life > 0
                && ReferenceEquals(area.Monsters.GetValueOrDefault(slither.Id), monster);
            bool CanWilt(Player target, double now) => ReferenceEquals(target.Area, area) && !target.Closed
                && !target.LeavingArea && !target.Paused && target.PlayerLife > 0 && target.Connection.PlayerSent
                && !InGracePeriod(target) && monster.CanFight(target)
                && Dist(monster.Walk.Position(now), target.Walk.Position(now)) <= slither.Radius;
            double now = AreaTime(player);
            using (ProjectileMutation(player, advance: false))
            {
                if (!Current(now))
                {
                    if (ReferenceEquals(active.GetValueOrDefault(monster), slither))
                        EndMercenaryWitheringStep(area, monster, now);
                    continue;
                }
                PresentMercenarySlither(monster, slither, now);
            }
            foreach (var target in AreaPlayers(player).ToArray())
            {
                if (!CanWilt(target, now) || target.PlayerUpdatesState is not PlayerUpdatesState updates) continue;
                await AsPlayer(target, updates, async () =>
                {
                    using (ProjectileMutation(target, advance: false))
                    {
                        double at = AreaTime(target);
                        if (!Current(at) || !CanWilt(target, at) || !slither.Affected.Add(target.Id)) return;
                    }
                    for (int i = 0; i < slither.Stacks; i++)
                        await ApplyPlayerDebuff(target, WitheredBuffRow, slither.Id, slither.Withered, slither.WitherSeconds,
                            holder: null, endsOnDeath: true, stackLimit: WitheredMaxStacks);
                });
            }
        }
    }
}
