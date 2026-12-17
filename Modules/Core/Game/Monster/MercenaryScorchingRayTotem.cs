using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryScorchingRayTotemEffect = 6056;

    static async Task RunMercenaryScorchingRayTotem(Player player, uint id, SpawnedMonster totem, int action,
        ushort sequence, double startedAt, double interval, (int X, int Y) aim)
    {
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryScorchingRayTotemEffect, totem.Level).Stats;
        var effects = totem.Effects;
        int Own(uint key) => stats.GetValueOrDefault(key);
        int Get(uint key) => ActorScale.Saturate((long)Own(key) + effects[key]);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => effects[key], Own);
        double length = RayBaseLength * Math.Max(0, 1 + Get(Stat.FireBeamLengthPlusPct) / 100d);
        double turnSpeed = Math.Tau * Math.Clamp(SkillsFor(player).CastTimeMs(MercenaryScorchingRayTotemEffect) / (1000 * interval), 0, 2.5)
            * Math.Max(0, 1 + Get(Stat.FireBeamRotationSpeedPlusPct) / 100d);
        int maximum = Math.Max(1, Own(Stat.DisplayMaxFireBeamStacks));
        double extraStage = DamageFactor(Own(Stat.FireBeamAdditionalStackDamagePlusPctFinal));
        // effects.OverTime already adds the monster's global/fire/elemental/DoT increases and burn/DoT multipliers;
        // only the skill's own copies, the beam/with-spells increases and spell damage (if it applies to the DoT) remain.
        int inc = Own(Stat.DamagePlusPct) + Own(Stat.DamageOverTimePlusPct) + Own(Stat.FireDamagePlusPct)
            + Own(Stat.BurnDamagePlusPct) + Own(Stat.ElementalDamagePlusPct) + Own(Stat.FireDamageOverTimePlusPct)
            + Get(Stat.FireBeamDamagePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0) inc += Get(Stat.SpellDamagePlusPct);
        double baseDamage = effects.OverTime(Own(Stat.BaseFireDamageToDealPerMinute), DamageType.Fire, inc)
            * OverTimeDotCorrection(effects, DamageType.Fire,
                (double)Get(Stat.DotMultiplierPlus) + Get(Stat.FireDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells))
            * DamageStats.ElementalMore(Get(Stat.CombinedElementalDamagePlusPctFinal));
        int exposure = Own(Stat.BaseFireDamageResistancePct);
        var exposureStats = new Dictionary<uint, int> { [Stat.BaseFireDamageResistancePct] = exposure };
        var origin = totem.Walk.Position(startedAt);
        double angle = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double previous = startedAt;
        double ends = Math.Min(totem.ExpiresAt, startedAt + Own(Stat.BaseTotemDuration) / 1000d);
        bool Current() => MonsterActionRunning(area, id, totem, action);
        System.Diagnostics.Debug.Assert(maximum > 1 && duration > 0 && baseDamage > 0);
        interval = Math.Max(.02, interval);
        for (double pulse = startedAt + interval; pulse < ends; pulse += interval)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, totem, action, pulse))) break;
            double now = AreaTime(player);
            if (now >= ends) break;
            origin = totem.Walk.Position(now);
            var target = aim;
            double desired = Math.Atan2(target.Y - origin.Y, target.X - origin.X);
            double turn = Math.IEEERemainder(desired - angle, Math.Tau);
            double step = turnSpeed * Math.Max(0, now - previous);
            previous = now;
            angle += Math.Clamp(turn, -step, step);
            var (sin, cos) = Math.SinCos(angle);
            if (Math.Abs(turn) > .001)
                await SendMonsterAction(player, id, totem, action, () =>
                    InstanceProtocol.Orientation(id, (float)Math.Atan2(cos, -sin), locked: false));

            foreach (var peer in AreaPlayers(player).ToArray())
                if (ReferenceEquals(peer.Area, area) && totem.CanFight(peer) && !peer.Paused
                    && peer.Connection.PlayerSent && peer.PlayerUpdatesState is PlayerUpdatesState updates)
                    await AsPlayer(peer, updates, () => Apply(peer, cos, sin));
        }

        if (Current())
            await SendMonsterAction(player, id, totem, action, () =>
            {
                totem.BusyUntil = AreaTime(player) + player.LockstepActionTail;
                return InstanceProtocol.ChannelFinished(id, sequence);
            });

        async Task Apply(Player target, double cos, double sin)
        {
            if (!Current() || !ReferenceEquals(target.Area, area) || AreaTime(target) >= ends) return;
            double now = AreaTime(target);
            var at = target.Walk.Position(now);
            double dx = at.X - origin.X, dy = at.Y - origin.Y;
            double along = dx * cos + dy * sin;
            if (along < 0 || along > length || Math.Abs(dx * sin - dy * cos) > RayHalfWidth
                || target.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, at, sight, 1)) return;

            int previousStages = ActivePlayerDebuffs(target, now)
                .FirstOrDefault(burn => burn.Row == ScorchingRayBuffRow && burn.Caster == id)?.RayStages ?? 0;
            ushort stages = (ushort)Math.Min(maximum, previousStages + 1);
            double rate = MonsterDamageSuppressed(totem, now) ? 0 : baseDamage * (1 + (stages - 1) * extraStage);
            var burn = new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = (int)Math.Clamp(rate, 0, int.MaxValue) };
            if (await ApplyPlayerDebuff(target, ScorchingRayBuffRow, id, burn, duration, holder: null, endsOnDeath: true, rayStages: stages)
                && stages == maximum && exposure < 0)
                await AddPlayerDebuff(target, ExposureBuffRows[0], id, exposureStats, ExposureSeconds, endsOnDeath: true);
        }
    }
}
