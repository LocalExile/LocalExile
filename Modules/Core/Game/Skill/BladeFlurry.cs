using GameServer.Core.World;

public static partial class Game
{
    const ushort BladeFlurryStagesBuff = 640;
    const string VaalBladeFlurryEffect = "VaalBladeFlurry";
    const ushort VaalBladeFlurryStagesBuff = 2157;
    const int VaalBladeFlurryMaxBaseRadius = 90;
    static readonly RuleTable<Player, BladeFlurryChannel> BladeFlurryChannels = new();

    sealed class BladeFlurryChannel(SupportedGem source, ushort skill, int action, int generation, int epoch,
        int interruption, ushort sequence, (int X, int Y) aim, int maximum, bool vaal,
        GameArea area, VaalUseReservation? payment)
    {
        public readonly SupportedGem Source = source;
        public readonly ushort Skill = skill;
        public readonly int Action = action;
        public readonly int Generation = generation;
        public readonly int Epoch = epoch;
        public readonly int Interruption = interruption;
        public readonly ushort Sequence = sequence;
        public readonly int Maximum = maximum;
        public readonly bool Vaal = vaal;
        public readonly GameArea Area = area;
        public readonly VaalUseReservation? Payment = payment;
        public readonly HashSet<SpawnedMonster>? Blinded = vaal ? [] : null;
        public readonly Dictionary<uint, int> PreviousTargets = [];
        public (int X, int Y) Aim = aim;
        public (int X, int Y)? SearchCentre;
        public int Stages, ReleaseRemaining;
    }

    internal readonly record struct BladeFlurryBonus(double Damage, double CriticalMore, int CriticalMultiplier);

    static bool IsBladeFlurry(Player player, int effect) => SkillsFor(player).ActionHash(effect) == 0xaf62;

    internal static int BladeFlurryMaxStages(IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> player)
    {
        int maximum = own.GetValueOrDefault(Stat.DisplayMaxChargedAttackStats);
        return Math.Clamp(maximum + (player.GetValueOrDefault(Stat.Plus1MaxChargedAttackStages) != 0 ? 1 : 0), 1, 255);
    }

    internal static BladeFlurryBonus BladeFlurryStageBonus(IReadOnlyDictionary<uint, int> own, int count, int maximum)
    {
        int stage = Math.Clamp(count, 0, maximum);
        int maximumDamage = stage == maximum ? own.GetValueOrDefault(Stat.BladeFlurryDamagePlusPctFinalWhileAtMaxStages) : 0;
        int maximumCritical = stage == maximum ? own.GetValueOrDefault(Stat.BladeFlurryCriticalStrikeMultiplierPlusWhileAtMaxStages) : 0;
        double damage = 1 + stage * own.GetValueOrDefault(Stat.ChargedAttackDamagePerStackPlusPctFinal) / 100.0;
        double critical = 1 + stage * own.GetValueOrDefault(Stat.BladeFlurryCriticalStrikeChancePerStagePlusPctFinal) / 100.0;
        return new(damage * (1 + maximumDamage / 100.0), critical, maximumCritical);
    }

    internal static void BeginBladeFlurry(Player player, SupportedGem gem, ushort skill, int action, int generation,
        ushort sequence, (int X, int Y) aim, VaalUseReservation? vaal = null)
    {
        int maximum = vaal is null ? BladeFlurryMaxStages(gem.Stats, CharacterPlayerStats(player)) : 0;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (BladeFlurryChannels.TryGetValue(player, out var previous))
                RetireBladeFlurryLocked(player, previous);
            BladeFlurryChannels.AddOrUpdate(player, new(gem, skill, action, generation, player.ProjectileEpoch,
                player.ActionInterruptionGeneration, sequence, aim, maximum, vaal is not null, player.Area, vaal));
        }
    }

    static bool IsBladeFlurryChannelling(Player player, ushort skill, int generation, int action) =>
        BladeFlurryChannels.TryGetValue(player, out var flurry) && flurry.Skill == skill
            && flurry.Generation == generation && flurry.Action == action;

    static bool AimBladeFlurry(Player player, (int X, int Y) aim)
    {
        if (!BladeFlurryChannels.TryGetValue(player, out _)) return false;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!BladeFlurryChannels.TryGetValue(player, out var flurry)
                || flurry.Generation != player.ChannelGeneration || flurry.Action != player.ActionCount
                || flurry.Vaal || aim == flurry.Aim) return false;
            flurry.Aim = aim;
            flurry.SearchCentre = null;
            return true;
        }
    }

    static void GainBladeFlurryStage(Player player, BladeFlurryChannel flurry)
    {
        if (!flurry.Vaal && flurry.Stages == flurry.Maximum) return;
        flurry.Stages++;
        player.Area.Stats.Set(player.Id, Stat.CurrentChargedAttackStacks, flurry.Stages);
        var row = flurry.Vaal ? VaalBladeFlurryStagesBuff : BladeFlurryStagesBuff;
        player.Area.Buffs.Set(player.Id, new(row, player.Id, flurry.Skill,
            Values: flurry.Vaal
                ? [unchecked((uint)flurry.Source.Stats.GetValueOrDefault(Stat.VaalChargedAttackDamageTakenPlusPctFinal)),
                    player.VaalPreventionUntil > VaalResourceTime(player) ? 1u : 0u]
                : null,
            Stacks: (ushort)flurry.Stages, KeepInstance: true));
    }

    static void RetireBladeFlurry(Player player, int generation)
    {
        if (!BladeFlurryChannels.TryGetValue(player, out _)) return;
        lock (LevelUpdatesFor(player).Gate)
            if (BladeFlurryChannels.TryGetValue(player, out var flurry) && flurry.Generation == generation)
                RetireBladeFlurryLocked(player, flurry);
    }

    static void RetireBladeFlurryLocked(Player player, BladeFlurryChannel flurry)
    {
        BladeFlurryChannels.Remove(player);
        if (flurry.Blinded is { } blinded)
        {
            foreach (var target in blinded)
                SetMonsterAreaBlind(flurry.Area, player, target, flurry, 0, (ushort)BuffTag.VaalBladeFlurryBlind);
            blinded.Clear();
        }
        if (flurry.Stages > 0 && flurry.Epoch == player.ProjectileEpoch && !player.LeavingArea && !player.Closed)
        {
            player.Area.Stats.Set(player.Id, Stat.CurrentChargedAttackStacks, 0);
            player.Area.Buffs.Clear(player.Id, flurry.Vaal ? VaalBladeFlurryStagesBuff : BladeFlurryStagesBuff, player.Id);
        }
    }

    internal static (int X, int Y) BladeFlurrySearchCentre((int X, int Y) origin, (int X, int Y) aim,
        int distance, ushort sequence, uint actorId)
    {
        double dx = (double)aim.X - origin.X, dy = (double)aim.Y - origin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length == 0)
        {
            var random = new AnimationVariantSelector.NativeRandom([sequence, actorId]);
            float angle = random.Uniform(0, 1024) * (MathF.PI / 512);
            (dx, dy, length) = (MathF.Cos(angle), MathF.Sin(angle), 1);
        }
        return (origin.X + (int)(dx * distance / length), origin.Y + (int)(dy * distance / length));
    }

    static bool BladeFlurryContact(Player player, BladeFlurryChannel flurry, IReadOnlyDictionary<uint, int> own,
        double at, bool release, out (int X, int Y) centre, out int hitRadius,
        (uint Id, (int X, int Y) At)? actor = null)
    {
        var area = SkillAreaStats(player, own, flurry.Source.Effect);
        int scale = 100 + SkillArea.RadiusPercent(area.GetValueOrDefault, spell: false);
        int acquisition = (release ? 28 : 22) * scale / 100;
        hitRadius = 14 * scale / 100;
        centre = default;
        if (acquisition <= 0 || hitRadius <= 0) return false;
        var origin = actor?.At ?? player.Walk.Position(at);
        var search = release && flurry.SearchCentre is { } previous ? previous
            : BladeFlurrySearchCentre(origin, flurry.Aim, 22 * scale / 100, flurry.Sequence, actor?.Id ?? player.Id);
        if (!release) flurry.SearchCentre = search;
        uint chosen = 0, total = 0;
        var random = new AnimationVariantSelector.NativeRandom(
            [(uint)(release ? flurry.ReleaseRemaining : flurry.Stages), flurry.Sequence, (uint)flurry.PreviousTargets.Count]);
        var candidates = player.Area.MonstersNear(search, acquisition)
            .Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false })
            .Select(e => (Id: e.Key, Monster: e.Value, At: e.Value.Walk.Position(at)))
            .OrderBy(e => e.At.Y / 23).ThenBy(e => e.At.X / 23).ThenBy(e => e.Id);
        foreach (var (id, monster, target) in candidates)
        {
            double distance = Dist(target, search);
            if (distance > acquisition + LivingCollision.Size(monster)
                || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, target, sight, 1)) continue;
            flurry.PreviousTargets.TryAdd(id, 0);
            uint weight = (uint)Math.Max(1, 1_000_000 / Math.Max(1, ((int)distance + flurry.PreviousTargets[id] * 5) * 10));
            total += weight;
            if (random.Uniform(total) >= weight) continue;
            chosen = id;
            centre = target;
        }
        if (chosen == 0) return false;
        flurry.PreviousTargets[chosen] = flurry.PreviousTargets.GetValueOrDefault(chosen) + 1;
        return true;
    }

    static int VaalBladeFlurryBaseRadius(BladeFlurryChannel flurry)
    {
        var stats = flurry.Source.Stats;
        const int startingRadius = 10;
        return startingRadius + flurry.Stages * Math.Max(1, stats.GetValueOrDefault(Stat.VaalChargedAttackRadiusPlusPerStage));
    }

    static IEnumerable<SpawnedMonster> VaalBladeFlurryTargets(Player player, BladeFlurryChannel flurry, double at)
    {
        var origin = player.Walk.Position(at);
        int radius = SkillRadius(player, VaalBladeFlurryBaseRadius(flurry), flurry.Source.Stats,
            spell: false, flurry.Source.Effect);
        if (radius <= 0) yield break;
        foreach (var (_, enemy) in player.Area.MonstersNear(origin, radius))
        {
            if (enemy is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }) continue;
            var position = enemy.Walk.Position(at);
            if (Dist(origin, position) > radius + LivingCollision.Size(enemy)
                || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(origin, position, sight, 1)) continue;
            yield return enemy;
        }
    }

    static bool TickVaalBladeFlurry(Player player, int generation, double now)
    {
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!BladeFlurryChannels.TryGetValue(player, out var flurry) || flurry.Generation != generation
                || flurry.Blinded is not { } previous || player.ChannelGeneration != generation) return false;
            GainBladeFlurryStage(player, flurry);
            var next = VaalBladeFlurryTargets(player, flurry, now)
                .Where(enemy => enemy.Mods.Effects[Stat.CannotBeBlinded] == 0).ToHashSet();
            int increased = PlayerStat(player, Stat.BlindEffectPlusPct)
                + flurry.Source.Stats.GetValueOrDefault(Stat.BlindEffectPlusPct);
            int less = (int)Math.Clamp(20L * Math.Max(0L, 100L + increased), 0, 10000) / 100;
            const ushort tag = (ushort)BuffTag.VaalBladeFlurryBlind;
            foreach (var enemy in previous)
                if (!next.Contains(enemy)) SetMonsterAreaBlind(player.Area, player, enemy, flurry, 0, tag);
            foreach (var enemy in next)
                if (!previous.Contains(enemy)) SetMonsterAreaBlind(player.Area, player, enemy, flurry, less, tag);
            previous.Clear();
            previous.UnionWith(next);
            return VaalBladeFlurryBaseRadius(flurry) >= VaalBladeFlurryMaxBaseRadius;
        }
    }

    static double VaalBladeFlurryTakenFactor(Player player, double now)
    {
        if (!BladeFlurryChannels.TryGetValue(player, out var channel) || !channel.Vaal
            || player.PaidChannel is not { } paid || paid.Generation != channel.Generation
            || !ChannelPaymentActionCurrent(player, paid, now)) return 1;
        return Math.Max(0, 1 + channel.Source.Stats.GetValueOrDefault(Stat.VaalChargedAttackDamageTakenPlusPctFinal) / 100d);
    }

    static async Task ReleaseVaalBladeFlurry(Player player, BladeFlurryChannel flurry, double at, Func<bool> current)
    {
        if (flurry.Payment is not { } paid) return;
        (int X, int Y)[] centres;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!ReferenceEquals(player.Area, flurry.Area) || !current()) return;
            centres = VaalBladeFlurryTargets(player, flurry, at).OrderBy(enemy => enemy.ObjectId)
                .Select(enemy => enemy.Walk.Position(at)).ToArray();
        }
        if (centres.Length == 0) return;
        await AreaDelay(player, Math.Max(0, at + .08 - AreaTime(player)));
        await WhilePaused(player);
        if (!current()) return;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == flurry.Skill);
        if (gem.Name is null || GemSkillInstanceDisabled(player, gem.Effect, flurry.Skill) is not null) return;
        var origin = player.Walk.Position(at);
        int radius = SkillRadius(player, 14, flurry.Source.Stats, spell: false, gem.Effect);
        double damage = BladeFlurryStageBonus(flurry.Source.Stats, flurry.Stages, flurry.Stages).Damage;
        foreach (var centre in centres)
        {
            if (!current()) return;
            await AreaSkillHitForUse(ruthlessUse: RuthlessUse.None, player, flurry.Skill, gem, origin, centre, immediate: true,
                sequence: flurry.Sequence, triggeredCurrent: current, radiusOverride: radius, criticalRoll: paid.CriticalRoll,
                hitAndAilmentMore: damage * paid.PactDamageMore, savedVaalPayment: paid);
        }
    }

    internal static Task ReleaseBladeFlurry(Player player, double at)
    {
        if (!BladeFlurryChannels.TryGetValue(player, out _)) return Task.CompletedTask;
        BladeFlurryChannel flurry;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!BladeFlurryChannels.TryGetValue(player, out var current) || current.Skill != player.ChannelSkill
                || current.Generation != player.ChannelGeneration || current.Action != player.ActionCount)
                return Task.CompletedTask;
            RetireBladeFlurryLocked(player, current);
            flurry = current;
        }
        return flurry.Stages == 0 || PlayerActionBlocked(player, at, at)
            ? Task.CompletedTask : RunBladeFlurryRelease(player, flurry, at);
    }

    static async Task RunBladeFlurryRelease(Player player, BladeFlurryChannel flurry, double at)
    {
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && player.ProjectileEpoch == flurry.Epoch
            && player.ActionInterruptionGeneration == flurry.Interruption
            && !PlayerActionBlocked(player, AreaTime(player), AreaTime(player))
            && SameTriggerSource(flurry.Source, SupportedSkill(player, flurry.Skill));
        try
        {
            if (flurry.Vaal)
            {
                await ReleaseVaalBladeFlurry(player, flurry, at, Current);
                return;
            }
            for (int hit = 0; hit < flurry.Stages; hit++)
            {
                await AreaDelay(player, Math.Max(0, at + .08 + hit * .025 - AreaTime(player)));
                await WhilePaused(player);
                if (!Current()) return;
                var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == flurry.Skill);
                if (gem.Name is null || !IsBladeFlurry(player, gem.Effect)
                    || GemSkillInstanceDisabled(player, gem.Effect, flurry.Skill) is not null) return;
                flurry.ReleaseRemaining = flurry.Stages - hit;
                var origin = player.Walk.Position(AreaTime(player));
                await AreaSkillHitForUse(ruthlessUse: RuthlessUse.None, player, flurry.Skill, gem, origin, flurry.Aim, immediate: true,
                    sequence: flurry.Sequence, actionToken: null, triggeredCurrent: Current, flurryRelease: flurry);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }
}
