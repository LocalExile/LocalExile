using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryFlameblastEffect = 3105;

    static int MercenaryFlameblastStages(Player player, SpawnedMonster monster) =>
        Math.Max(1, NativeMonsterStat(NativeMonsterSkillStats(SkillsFor(player), MercenaryFlameblastEffect, monster.Level),
            Stat.FlameblastMaximumStages));

    static async Task RunMercenaryFlameblast(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double stageSeconds, (int X, int Y) centre)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryFlameblastEffect, monster.Level).Stats;
        int maximum = MercenaryFlameblastStages(player, monster);
        double areaScale = monster.Effects.AreaScaleFactor;
        bool AnyPeerInArea()
        {
            foreach (var peer in AreaPlayersIn(instance, area))
                if (!peer.Paused && peer.PlayerLife > 0 && !InGracePeriod(peer)
                    && Dist(centre, peer.Walk.Position(AreaTime(peer))) <= attack.AreaRadius * areaScale) return true;
            return false;
        }
        int stages = 0;
        while (stages < maximum)
        {
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, monster, action,
                startedAt + (stages + 1) * stageSeconds))) return;
            stages++;
            // shortcut: release if no live peer remains in the full area, until native AI timing is available.
            if (!AnyPeerInArea()) break;
        }
        if (!await SendMonsterAction(player, id, monster, action, () =>
        {
            monster.BusyUntil = AreaTime(player) + player.LockstepActionTail;
            return InstanceProtocol.ChannelFinished(id, sequence);
        })) return;

        System.Diagnostics.Debug.Assert(stages >= 1 && stages <= maximum);
        var (baseRadius, hit, ailments) = FlameblastRelease(stats, stages);
        double radius = SkillArea.Radius(baseRadius, stats.GetValueOrDefault, spell: true) * areaScale;
        var explosion = attack with { Damage = attack.Damage.Scale(hit),
            DamagingAilmentFactor = attack.DamagingAilmentFactor * (hit > 0 ? ailments / hit : 1) };
        // The target may have left after the last wait; resolve a live viewer for the release, and if none remains
        // still finish the channel for clients that can see it.
        var sender = AreaViewer(player, instance, area);
        if (sender is null) return;
        player = sender;
        await MonsterAreaHit(player, id, monster, explosion, action, centre, radius, sequence);
    }

    static readonly RuleTable<Player, FlameblastChannel> FlameblastChannels = new();

    sealed class FlameblastChannel(SupportedGem source, ushort skill, int action, int generation, int epoch,
        int interruption, ushort sequence, (int X, int Y) aim, double startedAt, int startingStages, bool autoDetonates)
    {
        public readonly SupportedGem Source = source;
        public readonly ushort Skill = skill, Sequence = sequence;
        public readonly int Action = action, Generation = generation, Epoch = epoch, Interruption = interruption;
        public readonly (int X, int Y) Aim = aim;
        public readonly double StartedAt = startedAt;
        public readonly int Maximum = Math.Max(1, source.Stats.GetValueOrDefault(Stat.FlameblastMaximumStages));
        public readonly bool AutoDetonates = autoDetonates;
        public int Stages, StartingStages = startingStages;
        public BloodSacramentReservation? Blood;
    }

    static bool IsFlameblast(string? effect) =>
        IsFlameblastGem(effect) || effect == BloodSacramentEffect;

    static bool IsFlameblastGem(string? effect) => effect is "Flameblast" or "FlameblastAltX" or "FlameblastAltY";

    static void BeginFlameblast(Player player, SupportedGem source, ushort skill, int action, int generation,
        ushort sequence, (int X, int Y) aim)
    {
        string? effect = SkillsFor(player).EffectId(source.Effect);
        bool bloodSacrament = effect == BloodSacramentEffect;
        int extra = bloodSacrament ? 0
            : Math.Max(0, CharacterPlayerStats(player).GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages)
                + source.Stats.GetValueOrDefault(Stat.FlameblastStartsWithXAdditionalStages));
        var channel = new FlameblastChannel(source, skill, action, generation, player.ProjectileEpoch,
            player.ActionInterruptionGeneration, sequence, aim, AreaTime(player), startingStages: 0,
            effect == "FlameblastAltX")
        {
            Blood = bloodSacrament ? new() : null,
        };
        // Flameblast's first stage is prepaid on channel start; releasing before the first tick must still detonate.
        // Blood Sacrament keeps Stages = 0 until its first tick actually reserves life.
        if (!bloodSacrament)
            channel.Stages = Math.Min(channel.Maximum, 1 + extra);
        FlameblastChannels.AddOrUpdate(player, channel);
    }

    static bool FlameblastCurrent(Player player, FlameblastChannel channel) =>
        channel.Skill == player.ChannelSkill && channel.Generation == player.ChannelGeneration
            && channel.Action == player.ActionCount && channel.Interruption == player.ActionInterruptionGeneration;

    static async Task TickFlameblast(Player player, FlameblastChannel channel, double now, bool prepaid,
        int overheatPerThree, LyciaChannel? lycia)
    {
        uint mana = 0, life = 0;
        bool stopped;
        Task? explosion = null;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!FlameblastCurrent(player, channel)) return;
            stopped = !prepaid && !PayMana(player, channel.Skill, out mana, out life, 100,
                useSpell: false, triggered: true, channelSeconds: now - channel.StartedAt, upfront: false);
            if (!stopped && channel.Blood is { } blood)
                stopped = !TryReserveBloodSacramentStage(player, channel.Skill, blood);
            if (stopped)
            {
                ReleaseFlameblastLocked(player, now, lycia);
                AbortStartedChannel(player, channel.Generation);
                if (player.Connection.LockstepClient) player.LockstepSkill.Clear();
            }
            else
            {
                if (!prepaid && overheatPerThree > 0)
                    OverheatConsumeLocked(player, channel.Skill, key =>
                        key == Stat.SupportOverheatAilmentDamagePlusPctFinalPer3FortificationConsumed ? overheatPerThree : 0, now);
                if (!prepaid || channel.Blood is not null)
                {
                    channel.Stages = Math.Min(channel.Maximum, channel.Stages + 1 + channel.StartingStages);
                    channel.StartingStages = 0;
                }
                if (channel.AutoDetonates && channel.Stages == channel.Maximum)
                {
                    explosion = ExplodeFlameblast(player, channel, channel.Stages, now, lycia);
                    channel.Stages = 0;
                }
            }
        }
        if (stopped)
        {
            await SendPlayerMana(player, "channel stopped");
            if (player.Connection.LockstepClient)
                await SendWorldRecord(player, player.Id, ChannelFinishedRecord(player, channel.Sequence, null),
                    $"0x01ae Flameblast 0x{channel.Sequence:x4} ended");
        }
        else if (mana > 0 || life > 0)
            await SendSkillCost(player, life, $"channel cost {mana} mana, {life} life");

        if (explosion is not null) await explosion;
    }

    internal static void RetireFlameblastLocked(Player player, int generation)
    {
        if (!FlameblastChannels.TryGetValue(player, out var channel) || channel.Generation != generation) return;
        FlameblastChannels.Remove(player);
        if (channel.Blood is { } blood) ClearBloodSacramentReservation(player, blood);
    }

    static void ReleaseFlameblastLocked(Player player, double now, LyciaChannel? lycia)
    {
        if (!FlameblastChannels.TryGetValue(player, out var channel) || channel.Generation != player.ChannelGeneration)
            return;
        RetireFlameblastLocked(player, channel.Generation);
        if (channel.Stages > 0 && FlameblastCurrent(player, channel) && !PlayerActionBlocked(player, now, now))
            _ = ExplodeFlameblast(player, channel, channel.Stages, now, lycia);
    }

    static async Task ExplodeFlameblast(Player player, FlameblastChannel channel, int stages, double now, LyciaChannel? lycia)
    {
        double pact = lycia?.Generation == channel.Generation ? lycia.Pact.DamageMore : 1;
        bool Current() => CurrentGameWork && PlayerStateAllowsAction(player) && player.ProjectileEpoch == channel.Epoch
            && player.ActionInterruptionGeneration == channel.Interruption;
        try
        {
            // Leave the channel mutation boundary before applying contacts or publishing hits.
            await AreaDelay(player, .001);
            if (!Current()) return;
            var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == channel.Skill);
            if (gem.Name is null || gem.Effect != channel.Source.Effect
                || GemSkillInstanceDisabled(player, gem.Effect, channel.Skill) is not null
                || !SameTriggerSource(channel.Source, SupportedSkill(player, channel.Skill))) return;

            var stats = channel.Source.Stats;
            var (baseRadius, hitMore, ailmentMore) = FlameblastRelease(stats, stages);
            if (channel.Blood is { } blood)
                (baseRadius, hitMore, ailmentMore) = BloodSacramentRelease(stats, blood.Reserved, blood.MaximumLife);
            var area = SkillAreaStats(player, stats, gem.Effect);
            int radius = SkillArea.Radius(baseRadius, area.GetValueOrDefault, spell: true);
            double focus = FocusedChannelMore(now - channel.StartedAt,
                stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));
            var from = player.Walk.Position(now);
            await AreaSkillHitForUse(null, player, channel.Skill, gem, from, channel.Aim, immediate: true,
                sequence: channel.Sequence, actionToken: null, triggeredCurrent: Current, radiusOverride: radius,
                hitAndAilmentMore: pact * focus, spellMore: hitMore, ailmentMore: ailmentMore);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    internal static (int BaseRadius, double HitMore, double AilmentMore) FlameblastRelease(IReadOnlyDictionary<uint, int> stats, int stages)
    {
        int baseRadius = stats.GetValueOrDefault(Stat.FlameblastBaseRadiusOverride, 2);
        return (Math.Max(0, baseRadius + (stages - 1) * stats.GetValueOrDefault(Stat.VaalFlameblastRadiusPlusPerStage)),
            Math.Max(0, 1 + stages * stats.GetValueOrDefault(Stat.ChargedBlastSpellDamagePlusPctFinalPerStack) / 100d),
            Math.Max(0, 1 + stages * stats.GetValueOrDefault(Stat.FlameblastAilmentDamagePlusPctFinalPerStack) / 100d));
    }
}
