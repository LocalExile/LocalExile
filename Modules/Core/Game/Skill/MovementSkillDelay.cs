using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // BuffDefinitions instant_movement_skill_delay (row 1301): while the player has it from another action, Flame Dash and
    // Leap Slam play their start-up instead of skipping it (0x141944d40 finds it in the Buffs component and compares its
    // list entry 0, buff +0x80, with the new action's hash, 0x14193fe70). The client never creates it.
    const ushort InstantMovementSkillDelayBuff = 1301;

    sealed class MovementSkillDelay
    {
        public AreaLayout? Area;
        public double Until;
        public ushort Sequence, Buff;
    }

    static readonly Store<Player, MovementSkillDelay> MovementSkillDelays = new();

    // Whether a Flame Dash or Leap Slam with this sequence, started at `at`, plays its start-up: a delay from another use
    // still runs.
    static bool MovementSkillDelayed(Player player, double at, ushort sequence) =>
        MovementSkillDelays.TryGetValue(player, out var delay) && ReferenceEquals(delay.Area, player.Layout)
            && at < delay.Until && delay.Sequence != sequence;

    // The delay a use starts. GGG's server grants the buff, by a policy the client does not show; GGG staff (Jatin_GGG,
    // pathofexile.com forum thread 2537995, 2019): "Most movement skills are now instant when you first use them, but have
    // an attack/cast time when used consecutively. There's a delay before it's instant again, this delay is reduced by
    // increasing your attack/cast speed based on the skill you're using." So it lasts the use's own attack or cast time,
    // from its start. The buff goes out a frame later, after the use's 0x1ab, so that use keeps its own skip.
    static void StartMovementSkillDelay(Player player, ushort sequence, double at, double seconds)
    {
        if (seconds <= 0) return;
        var delay = MovementSkillDelays.GetValue(player, static _ => new());
        ushort previous, buff;
        lock (delay)
        {
            previous = ReferenceEquals(delay.Area, player.Layout) ? delay.Buff : (ushort)0;
            buff = player.NextBuff++;
            if (buff == 0) buff = player.NextBuff++;
            (delay.Area, delay.Until, delay.Sequence, delay.Buff) = (player.Layout, at + seconds, sequence, buff);
        }
        AfterAsPlayer(player, FrameSeconds, async p =>
        {
            if (p.PlayerLife <= 0 || !ReferenceEquals(delay.Area, p.Layout)) return;
            double left = delay.Until - AreaTime(p);
            if (delay.Buff != buff || left <= 0) return;
            byte[] add = InstanceEntities.AddBuff(p.Id, buff, InstantMovementSkillDelayBuff, p.Id,
                u68: BitConverter.SingleToUInt32Bits((float)left), list: [0]);
            await SendWorldRecords(p, p.Id,
                () => previous != 0 ? [InstanceEntities.RemoveBuff(p.Id, previous), add] : [add],
                $"0x01c1 instant_movement_skill_delay for {left:0.000} s");
        });
        AfterAsPlayer(player, seconds, async p =>
        {
            if (delay.Buff != buff) return;
            delay.Buff = 0;
            if (p.PlayerLife <= 0 || !ReferenceEquals(delay.Area, p.Layout)) return;
            await SendWorldRecords(p, p.Id, () => [InstanceEntities.RemoveBuff(p.Id, buff)]);
        });
    }

    // How long after its start a Flame Dash moves the player: at once when it skips its start-up, else at its clip's
    // contact (live 2026-12-08: a dash 0.28 s after another played from 0.024 of its clip and teleported 430 ms into a
    // 729 ms action, the clip's contact 533 of 900 ms). 0 when it moves at once.
    static double FlameDashMoveDelay(Player player, ushort skill, int effect, ushort sequence, double at)
    {
        if (!MovementSkillDelayed(player, at, sequence) || SpellRepeats(player, skill, effect) > 0) return 0;
        var skills = SkillsFor(player);
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? skills.ClassFor(player.Character.ClassRow).AnimatedObject;
        double delay = Animations.CastContactFraction(ao, AnimationWeaponProfileFor(player), CastAnimationKind.Projectile) is double contact
            ? MovementSkillUseSeconds(player, skill, effect, sequence, leap: false) * contact : 0;
        if (delay <= 0 || !player.Connection.LockstepClient) return delay;
        double frame = Program.FrameMs / 1000.0;
        return Math.Ceiling(delay / frame - 1e-9) * frame;
    }

    // A Flame Dash's single cast time (as LockstepActionHold's, without repeats) or a Leap Slam's attack time.
    static double MovementSkillUseSeconds(Player player, ushort skill, int effect, ushort sequence, bool leap) => leap
        ? SupportedAttackSeconds(player, skill, sequence)
        : (SpellTimingFor(player, effect, skill)?.DurationSeconds ?? SkillsFor(player).CastTimeMs(effect) / 1000d)
            / PlayerActionFactor(player);
}
