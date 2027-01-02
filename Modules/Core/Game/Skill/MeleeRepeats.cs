using GameServer.Core.Projectiles;

public static partial class Game
{
    sealed record MeleeRepeatUse(double Start, double Seconds, int Repeats, double End, double Hold, double[]? Pairs = null)
    {
        public (double At, double Seconds, double Hold) SwingAt(double now)
        {
            if (Pairs is null)
            {
                int swing = Math.Clamp((int)Math.Floor(Math.Max(0, now - Start) / Seconds), 0, Repeats);
                return (Start + swing * Seconds, Seconds, Hold);
            }
            int pair = 0;
            double at = Start;
            while (pair < Pairs.Length - 1 && now >= at + Pairs[pair])
                at += Pairs[pair++];
            return (at, Pairs[pair], Hold * (Pairs[pair] / Seconds));
        }
    }
    static readonly Store<Player, MeleeRepeatUse> MeleeRepeatUses = new();

    // The first swing has already reserved NextAttackAt. Repeats cost nothing and hold the same use's cadence; a ranged
    // attack's repeats (RangedAttackRepeats) restart the same action as a melee one's do.
    public static void ReserveMeleeRepeats(Player player, ushort skill, double seconds)
    {
        int repeats = AttackRepeats(player, skill);
        if (repeats == 0) return;
        double start = player.NextAttackAt - seconds;
        player.NextAttackAt += repeats * seconds;
        MeleeRepeatUses.AddOrUpdate(player, new(start, seconds, repeats, player.NextAttackAt,
            Math.Clamp(player.LockstepBusyUntil - start, 0, seconds)));
    }

    static void ReserveVariableMeleeRepeats(Player player, double start, double[] pairs)
    {
        player.NextAttackAt = start + pairs.Sum();
        if (pairs.Length > 1)
            MeleeRepeatUses.AddOrUpdate(player, new(start, pairs[0], pairs.Length - 1, player.NextAttackAt,
                Math.Clamp(player.LockstepBusyUntil - start, 0, pairs[0]), pairs));
        else
            MeleeRepeatUses.Remove(player);
    }

    /// <summary>The attack deadline after a replacement cancels only the repeats that have not started.</summary>
    public static double MeleeRepeatAttackDeadline(Player player, double at)
    {
        if (!MeleeRepeatUses.TryGetValue(player, out var use) || player.NextAttackAt != use.End)
            return player.NextAttackAt;
        var swing = use.SwingAt(at);
        return swing.At + swing.Seconds;
    }

    // Native 0x1419e6460 lets Multistrike use each swing's cancellation gate. A replacement ends the unstarted
    // repeats, but the swing already in progress keeps its attack-time cost (0x141942b50).
    public static void CancelMeleeRepeats(Player player, double at)
    {
        double deadline = MeleeRepeatAttackDeadline(player, at);
        MeleeRepeatUses.Remove(player);
        player.NextAttackAt = deadline;
    }

    public static bool MeleeRepeatAllowsMove(Player player, double at)
    {
        if (!MeleeRepeatUses.TryGetValue(player, out var use) || at >= use.End) return true;
        var swing = use.SwingAt(at);
        return at >= swing.At + swing.Hold;
    }

    readonly record struct MeleeRepeatAim(uint Target, (int X, int Y) At);

    // Native repeat ranking (3.29.3c, 0x141b64ad0): visits and distance from the first aim.
    static long MeleeRepeatTargetScore(int visits, int bias, (int X, int Y) initial, (int X, int Y) at)
    {
        long x = at.X - (long)initial.X, y = at.Y - (long)initial.Y;
        return 1000L * visits + bias * (x * x + y * y);
    }

    // One paid use keeps the original aim and the targets selected by each swing, whether they were hit or not.
    sealed class MeleeRepeatTargets(Player player, int repeats, MeleeRepeatAim initial, int bias, int reach, ushort sequence)
    {
        readonly MeleeRepeatAim[] aims = new MeleeRepeatAim[repeats + 1];
        int selected;

        public MeleeRepeatAim At(int repeat) => repeat == 0 ? initial : aims[repeat];

        public MeleeRepeatAim Select(int repeat, double now)
        {
            if (repeat <= selected) return At(repeat);
            var here = player.Walk.Position(now);
            for (int step = selected + 1; step <= repeat; step++)
            {
                var aim = At(step - 1) with { Target = 0 };
                long bestScore = long.MaxValue;
                uint bestTie = uint.MaxValue;
                foreach (var (id, target) in player.Area.MonstersNear(here, reach))
                {
                    if (!target.Hostile || target.Dead || target.Life == 0 || target.OwnerId is not null || target.WorldHidden
                        || target.NonTargetable || !MonsterFlight.IsMeleeReachable(target)) continue;
                    var at = target.Walk.Position(now);
                    if (!SwingInReach(player, target, here, at, reach)) continue;
                    var effects = target.Effects;
                    if (effects[Stat.IgnoredByEnemyTargetSelection] != 0 || effects[Stat.IsTrapObject] != 0
                        || effects[Stat.IsRemoteMine] != 0 || effects[Stat.IsWaterSphereOwnerId] != 0) continue;

                    int visits = 0;
                    for (int index = 0; index < step; index++)
                        if (At(index).Target == id) visits++;
                    long score = MeleeRepeatTargetScore(visits, bias, initial.At, at);
                    uint tie = id ^ (16807u * sequence);
                    if (score > bestScore || score == bestScore && tie >= bestTie) continue;
                    bestScore = score;
                    bestTie = tie;
                    aim = new(id, at);
                }
                aims[step] = aim;
                selected = step;
            }
            return aims[repeat];
        }
    }

    static MeleeRepeatTargets? CaptureMeleeRepeatTargets(Player player, ushort skillId, SupportedGem gem, int repeats, ushort sequence,
        uint target, (int X, int Y) aim)
    {
        if (repeats == 0) return null;
        int bias = gem.Stats.GetValueOrDefault(Stat.RepeatTargetSelectionDistanceFromInitialTargetBias);
        if (bias <= 0) return null;
        int reach = MeleeRepeatReach(player, skillId, gem, sequence);
        if (player.Area.Monsters.TryGetValue(target, out var first))
            aim = first.Walk.Position(ProjectileWorldTime(player));
        return new(player, repeats, new(target, aim), bias, reach, sequence);
    }

    // The repeat action's target query (0x141b587f0) uses its own reach. A wave can hit farther than it picks targets,
    // and a strike's extra range can extend its contact without extending the repeat query.
    static int MeleeRepeatReach(Player player, ushort skillId, SupportedGem gem, ushort sequence)
    {
        var skills = SkillsFor(player);
        string? effect = skills.EffectId(gem.Effect);
        if (skills.ActionHash(gem.Effect) == GroundSlamWave.Action)
            return Math.Max(0, SkillRadius(player, 37, gem.Stats, spell: false, gem.Effect) - 1);
        if (LacerateEffect(effect))
            return Math.Max(0, SkillRadius(player, 38, gem.Stats, spell: false, gem.Effect) - 1);
        if (CleaveAttack(effect))
        {
            double now = ProjectileWorldTime(player);
            return CleaveRadius(player, gem.Effect, gem.Stats, player.Walk.Position(now), now);
        }
        if (effect is "Sunder" or "SunderAltX") return 29; // the native repeat uses 27 before the caster's two cells
        if (IsVolcanicFissure(gem.Effect)) return 82;
        if (IceCrashUse.Handles(effect)) return 2;
        var weapon = HandWeapon(player, AttackHandFor(player, skillId, sequence));
        return Math.Max(0, weapon.Range + 2
            + CharacterPlayerStats(player).GetValueOrDefault(Stat.AttackMaximumActionDistancePlus)
            + gem.Stats.GetValueOrDefault(Stat.AttackMaximumActionDistancePlus));
    }

    static void ScheduleMeleeRepeatTarget(ProjectileSession session, MeleeRepeatTargets? targets, int repeat,
        double start, Func<bool> current, Action<MeleeRepeatAim, double>? selected = null)
    {
        if (targets is null || repeat == 0) return;
        session.Runtime.Schedule(ProjectileRuntime.Time(start), () =>
        {
            if (!current()) return;
            double now = ProjectileWorldTime(session.Player);
            var aim = targets.Select(repeat, now);
            selected?.Invoke(aim, now);
        });
    }

    static async Task WaitForMeleeRepeat(Player player, double start)
    {
        double remaining = start - AreaTime(player);
        if (remaining > 0) await AreaDelay(player, remaining);
        await WhilePaused(player);
    }

    public static MonsterIgnites.Settings RepeatAilment(MonsterIgnites.Settings ailment, double more) =>
        ailment.ScaleDamage(more);

    public static MonsterPoisons.Settings RepeatAilment(MonsterPoisons.Settings ailment, double more) => ailment.ScaleDamage(more);
}
