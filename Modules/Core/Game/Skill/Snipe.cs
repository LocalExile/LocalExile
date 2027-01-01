using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// Snipe (effect <c>Snipe</c>, ActiveSkill <c>channelled_snipe</c>, support half <c>ChannelledSnipeSupport</c>;
/// also granted at level 30 by Assailum via <c>GrantsHighLevelSnipeUnique__1</c> and
/// <c>GrantsHighLevelSnipeSupportUnique__1</c>): channelling charges bow stages up to <c>snipe_max_stacks</c>
/// (6 base + gem quality + Assailum's +2 + helm enchant's +1), displayed by BuffDefinitions 1494 (<c>snipe_stacks</c>,
/// ShowCount, BuffVisuals 1285 <c>snipe_stages</c>). On release, triggers linked eligible bow attack skills (up to
/// one per stage gained, in socket order) with <c>snipe_triggered_skill_damage_+%_final</c> (-40%) and per-stage
/// <c>snipe_triggered_skill_hit_damage_+%_final_per_stage</c> and
/// <c>snipe_triggered_skill_ailment_damage_+%_final_per_stage</c>; when no bow skill is linked, fires Snipe's own
/// default arrow (<c>Metadata/Projectiles/ChannelledSnipeDefaultProjectile</c>) with those per-stage multipliers.
/// </summary>
public static partial class Game
{
    public const string SnipeEffect = "Snipe";
    public const string SnipeSupportEffect = "ChannelledSnipeSupport";

    /// <summary>BuffDefinitions 1494 <c>snipe_stacks</c> (ShowCount, BuffVisuals 1285 <c>snipe_stages</c>).</summary>
    public const ushort SnipeStagesBuffRow = 1494;

    internal sealed class SnipeRuntime
    {
        public ushort SkillId;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem;
        public int Action;
        public int ChannelGeneration;
        public int Epoch;
        public object? Rules;
        public int Stages;
        public bool Channelling;
        public bool ReleasedByInput;
        public (int X, int Y) Aim;
        public ushort PresentedBuff;
        public int PresentedStages = -1;
        public CancellationTokenSource? WaitCancel;
    }

    static readonly RuleTable<Player, SnipeRuntime> SnipeRuntimes = new();

    static int SnipeStunAvoidance(Player player, int chance) =>
        chance != 0 && SnipeRuntimes.TryGetValue(player, out var state) && state.Channelling
        && state.SkillId == player.ChannelSkill && state.Action == player.ActionCount
        && state.ChannelGeneration == player.ChannelGeneration && state.Epoch == player.ProjectileEpoch
        && ReferenceEquals(state.Rules, CombatLifetime) ? chance : 0;

    internal static bool IsSnipeEffect(string? effectId) => effectId == SnipeEffect;

    internal static bool IsSnipe(int effect) => IsSnipeEffect(Skills.EffectId(effect));

    internal static bool IsSnipeSupportEffect(string? effectId) => effectId == SnipeSupportEffect;

    /// <summary>Whether this connection is currently channelling Snipe on <paramref name="skillId"/>.</summary>
    internal static bool IsSnipeChannelling(Player player, ushort skillId) =>
        SnipeRuntimes.TryGetValue(player, out var state) && state.Channelling && state.SkillId == skillId
        && state.Epoch == player.ProjectileEpoch && ReferenceEquals(state.Rules, CombatLifetime);

    /// <summary>Whether a linked bow attack supported by <c>ChannelledSnipeSupport</c> has a server executor.</summary>
    internal static bool SnipeTriggeredAttackExecutable(Player player, ushort skillId, SupportedGem gem) =>
        TriggerPayloadExecutable(player, skillId, gem, TriggerSourceFamily.SnipeAttack);

    /// <summary>Maximum Snipe stages from the gem/Assailum (<c>snipe_max_stacks</c> base 6, +quality, +2 Assailum, +1 enchant).</summary>
    public static int SnipeMaxStages(Player player, ushort skillId)
    {
        var stats = SupportedStats(player, skillId);
        int max = stats.GetValueOrDefault(Stat.SnipeMaxStacks);
        return Math.Clamp(max > 0 ? max : 6, 1, 32);
    }

    /// <summary>Per-stage hit and ailment damage multipliers for Snipe at <paramref name="stages"/>.</summary>
    public static (double HitFactor, double AilmentFactor) SnipeStageMultipliers(IReadOnlyDictionary<uint, int> snipeStats,
        int stages, IReadOnlyDictionary<uint, int>? linkedStats = null)
    {
        int clamped = Math.Max(0, stages);
        int hitPerStage = GolemStat(snipeStats, Stat.SnipeTriggeredSkillHitDamagePlusPctFinalPerStage);
        int ailmentPerStage = GolemStat(snipeStats, Stat.SnipeTriggeredSkillAilmentDamagePlusPctFinalPerStage);
        double baseLess = SnipeTriggeredDamageFactor(linkedStats);
        return (baseLess * Math.Max(0, 1 + (double)clamped * hitPerStage / 100.0),
            baseLess * Math.Max(0, 1 + (double)clamped * ailmentPerStage / 100.0));
    }

    static double SnipeTriggeredDamageFactor(IReadOnlyDictionary<uint, int>? linkedStats) => linkedStats is not null
        ? Math.Max(0, 1 + GolemStat(linkedStats, Stat.SnipeTriggeredSkillDamagePlusPctFinal) / 100.0) : 1;

    /// <summary>Wakes a sleeping Snipe channel wait immediately when the player releases the button.</summary>
    internal static void SnipeWakeChannel(Player player)
    {
        CancellationTokenSource? cts = null;
        if (SnipeRuntimes.TryGetValue(player, out var state))
        {
            cts = state.WaitCancel;
            state.WaitCancel = null;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Updates the release aim while channelling Snipe (C→S 0x197 / 0x198 / lockstep 0x192).</summary>
    internal static void SnipeAimedAt(Player player, (int X, int Y) aim)
    {
        if (SnipeRuntimes.TryGetValue(player, out var state) && state.Channelling
            && state.Epoch == player.ProjectileEpoch && ReferenceEquals(state.Rules, CombatLifetime))
            state.Aim = aim;
    }

    /// <summary>Token that cancels immediately when the player releases Snipe so release fires without delay.</summary>
    internal static CancellationToken SnipeWaitToken(Player player, int generation, int action)
    {
        if (!SnipeRuntimes.TryGetValue(player, out var state) || !state.Channelling
            || state.ChannelGeneration != generation || state.Action != action)
            return CancellationToken.None;
        state.WaitCancel?.Dispose();
        state.WaitCancel = new CancellationTokenSource();
        return state.WaitCancel.Token;
    }

    internal static async Task SnipeStart(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, int action, (int X, int Y) aim)
    {
        if (SnipeRuntimes.TryGetValue(player, out var old))
        {
            if (old.PresentedBuff != 0) player.Area.Buffs.Clear(player.Id, SnipeStagesBuffRow, player.Id);
            old.PresentedBuff = 0;
            old.Channelling = false;
            try { old.WaitCancel?.Cancel(); old.WaitCancel?.Dispose(); } catch (ObjectDisposedException) { }
            old.WaitCancel = null;
        }
        var runtime = new SnipeRuntime
        {
            SkillId = skillId,
            Gem = gem,
            Action = action,
            ChannelGeneration = player.ChannelGeneration,
            Epoch = player.ProjectileEpoch,
            Rules = CombatLifetime,
            Channelling = true,
            Aim = aim,
            PresentedStages = -1,
        };
        SnipeRuntimes.AddOrUpdate(player, runtime);
        await Task.CompletedTask;
    }

    /// <summary>Advances Snipe by one stage on each paid channel tick, capped at <see cref="SnipeMaxStages"/>.</summary>
    internal static int SnipeStageStep(Player player, int generation, int action)
    {
        if (!SnipeRuntimes.TryGetValue(player, out var runtime) || !runtime.Channelling
            || runtime.ChannelGeneration != generation || runtime.Action != action)
            return 0;
        int max = SnipeMaxStages(player, runtime.SkillId);
        if (runtime.Stages < max) runtime.Stages++;
        return runtime.Stages;
    }

    internal static async Task SnipePresentStages(Player player)
    {
        if (!SnipeRuntimes.TryGetValue(player, out var runtime) || !runtime.Channelling
            || runtime.Stages <= 0 || runtime.PresentedStages == runtime.Stages) return;
        int stages = runtime.Stages;
        runtime.PresentedBuff = 1;
        player.Area.Buffs.Set(player.Id, new(SnipeStagesBuffRow, player.Id, runtime.SkillId,
            Stacks: (ushort)stages, KeepInstance: true));
        runtime.PresentedStages = stages;
        await Task.CompletedTask;
    }

    /// <summary>
    /// Death, area change or rules retirement: drops the Snipe state without firing and clears its stage buff.
    /// </summary>
    internal static void SnipeRetire(Player player)
    {
        if (!SnipeRuntimes.TryGetValue(player, out var runtime)) return;
        if (runtime.PresentedBuff != 0) player.Area.Buffs.Clear(player.Id, SnipeStagesBuffRow, player.Id);
        runtime.PresentedBuff = 0;
        runtime.PresentedStages = -1;
        runtime.Channelling = false;
        var cts = runtime.WaitCancel;
        runtime.WaitCancel = null;
        SnipeRuntimes.Remove(player);
        try { cts?.Cancel(); cts?.Dispose(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Finds eligible bow attack skills supported by this Snipe source (same item and link group for a socketed
    /// Snipe gem; any socket in the granting item for Assailum's worn-granted Snipe), ordered by socket.
    /// </summary>
    public static List<(ushort Id, SupportedGem Gem, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Effect)>
        SnipeLinkedBowSkills(Player player, SupportedGem snipe)
    {
        var result = new List<(ushort, SupportedGem, (ushort, int, string, int, int, uint))>();
        uint host = snipe.WornGrant is { } grant ? grant.Host : snipe.Host;
        if (host == 0) return result;
        var effects = GemSkillEffects(player).ToDictionary(g => g.Id);
        foreach (var source in PlayerSkillSourcesLocked(player)
            .Where(s => s.Active && s.SourceGem is not null && s.Identity.Host == host)
            .OrderBy(s => s.Identity.Socket))
        {
            if (source.Effect == snipe.Effect) continue;
            var linked = SupportedSkill(player, source.Id);
            if (snipe.WornGrant is null && (snipe.Group < 0 || linked.Group != snipe.Group)) continue;
            if (!SnipeTriggeredAttackExecutable(player, source.Id, linked)) continue;
            if (!linked.Supports.Any(s => IsSnipeSupportEffect(s.Effect.Id))) continue;
            if (GemSkillInstanceDisabled(player, linked.Effect, source.Id, triggered: true) is not null) continue;
            if (effects.TryGetValue(source.Id, out var gemEffect))
                result.Add((source.Id, linked, gemEffect));
        }
        return result;
    }

    // Called under the area gate while the input's channel still owns the action.
    static void SnipeReleasedByInput(Player player, double at)
    {
        if (SnipeRuntimes.TryGetValue(player, out var current)
            && ChannelCurrent(player, current.SkillId, current.Action, current.ChannelGeneration)
            && !PlayerActionBlocked(player, at, AreaTime(player)))
            current.ReleasedByInput = true;
    }

    /// <summary>Clears the ended channel's stages and fires the payload only for an accepted input release.</summary>
    internal static async Task FinishSnipe(Player player, int generation, int action)
    {
        SnipeRuntime current;
        bool shouldFire;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!SnipeRuntimes.TryGetValue(player, out var found)
                || found.ChannelGeneration != generation || found.Action != action) return;
            current = found;
            ushort buff = current.PresentedBuff;
            current.PresentedBuff = 0;
            current.PresentedStages = -1;
            current.Channelling = false;
            var cts = current.WaitCancel;
            current.WaitCancel = null;
            SnipeRuntimes.Remove(player);
            shouldFire = current.ReleasedByInput && CurrentGameRules && ReferenceEquals(current.Rules, CombatLifetime)
                && current.Epoch == player.ProjectileEpoch && !player.Closed && !player.LeavingArea
                && !player.RageRetired && player.PlayerLife > 0 && !InTown(player) && current.Stages > 0;
            try { cts?.Dispose(); } catch (ObjectDisposedException) { }
            if (buff != 0 && !player.Closed && !player.LeavingArea)
                player.Area.Buffs.Clear(player.Id, SnipeStagesBuffRow, player.Id);
        }
        if (shouldFire) await ReleaseSnipeStages(player, current.SkillId, current.Gem, current.Stages, current.Aim);
    }

    /// <summary>
    /// Executes Snipe's release payload for <paramref name="stages"/> aimed at <paramref name="aim"/>. Exposed
    /// directly so tests and live releases share one deterministic code path.
    /// </summary>
    public static async Task<int> ReleaseSnipeStages(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) snipeGem, int stages, (int X, int Y) aim)
    {
        if (stages <= 0 || !WeaponProfileFor(player, activeSet: true).Bow) return 0;
        var snipeSupported = SupportedSkill(player, skillId);
        if (snipeSupported.Effect != snipeGem.Effect) return 0;
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PlayerLife == 0) return 0;
        var linked = SnipeLinkedBowSkills(player, snipeSupported);

        var session = ProjectilesFor(player);
        session.Advance();
        int fired = 0;

        if (linked.Count > 0)
        {
            int toTrigger = Math.Min(stages, linked.Count);
            uint totalLifeCost = 0;
            bool paidAnyCost = false;
            using (ProjectileMutation(player, advance: false))
            {
                if (!session.Active || player.PlayerLife == 0) return 0;
                double now = ProjectileWorldTime(player);
                var triggers = LinkedTriggersOf(player);
                for (int i = 0; i < toTrigger; i++)
                {
                    var (linkedId, linkedGem, linkedEffect) = linked[i];
                    if (now < triggers.ReadyAt.GetValueOrDefault(linkedGem.Effect)) continue;
                    if (GemSkillInstanceDisabled(player, linkedGem.Effect, linkedId, triggered: true) is not null) continue;
                    bool Current() => session.Active && CurrentGameRules && !player.Paused && !player.Closed
                        && !player.LeavingArea && player.PendingTransfer is null && player.PlayerLife > 0
                        && SameTriggerSource(linkedGem, SupportedSkill(player, linkedId));
                    if (!Current()) continue;

                    var (hitFactor, ailmentFactor) = SnipeStageMultipliers(snipeSupported.Stats, stages, linkedGem.Stats);
                    double dotFactor = SnipeTriggeredDamageFactor(linkedGem.Stats);
                    bool arrowRain = ArrowRain(SkillsFor(player).EffectId(linkedGem.Effect));
                    bool released = false;
                    var options = new TriggerPayloadOptions
                    {
                        WrapTriggerbots = false,
                        ClientDrawnVolley = false,
                        UseSacrifice = false,
                        ImmediateProjectileRelease = !arrowRain,
                        ArrowRainPodDamageFactor = dotFactor,
                        // Capture the critical roll inside release so the RNG order stays after payment/cooldown.
                        CriticalRollFactory = () => CaptureSkillCriticalRoll(player, linkedId),
                        ReleaseCompleted = ok => released = ok,
                        OffenseTransform = arrowRain
                            ? shot => ScaleSnipeOffense(shot, hitFactor, ailmentFactor)
                            : shot => ScaleSnipeOffense(shot, hitFactor, ailmentFactor, dotFactor)
                                with { OwnerAttackProjectile = false },
                    };
                    var release = PrepareTriggeredPayload(player, session, linkedId, aim, Current, options: options,
                        family: TriggerSourceFamily.SnipeAttack);
                    if (release is null || !Current()) continue;
                    if (!PayMana(player, linkedId, out uint mana, out uint life, 100, triggered: true)) continue;
                    if (mana > 0 || life > 0) { paidAnyCost = true; totalLifeCost += life; }

                    // ChannelledSnipeSupport's native 50 ms cooldown prevents the same skill firing twice in one release.
                    var support = linkedGem.Supports.FirstOrDefault(s => IsSnipeSupportEffect(s.Effect.Id));
                    int cooldownMs = Math.Max(SkillsFor(player).CooldownMs(linkedGem.Effect, linkedGem.Level),
                        support is null ? 50 : SkillsFor(player).CooldownMs(support.Gem.Effect, support.Gem.Level));
                    triggers.ReadyAt[linkedGem.Effect] = now + SingleUseCooldown.EffectiveSeconds(cooldownMs,
                        TriggerCooldownRate(player, CharacterPlayerStats(player), linkedGem), uses: 1);
                    release();
                    if (!released) continue;
                    fired++;
                    RecordPaidBowAttackLocked(player, linkedId, linkedGem, mana, aim);
                }
            }
            if (paidAnyCost)
                await SendSkillCost(player, totalLifeCost, $"snipe release cost ({fired} skill(s))");
            Console.WriteLine($"[gateway] {player.Connection.Remote} snipe released at {stages} stage(s): triggered {fired}/{toTrigger} linked bow skill(s) toward ({aim.X}, {aim.Y})");
            return fired;
        }

        // Unlinked Snipe (or Assailum with no socketed bow skill): fire Snipe's own default arrow with per-stage multipliers.
        {
            if (!session.Active || player.PlayerLife == 0 || ResolveProjectileDefinition(snipeGem.Effect) is null) return 0;
            var (hitFactor, ailmentFactor) = SnipeStageMultipliers(snipeSupported.Stats, stages);
            var critical = CaptureSkillCriticalRoll(player, skillId);
            var use = CaptureGemProjectile(player, session, skillId, snipeGem, aim, critical, weaponHand: null,
                additionalArrows: TakeBowArrows(player, snipeGem.Effect));
            var scaled = ScaleSnipeOffense((ProjectileOffense)use.Payload!, hitFactor, ailmentFactor);
            session.ReleaseNow(use with { Payload = scaled });
            fired = 1;
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} snipe released at {stages} stage(s): fired default Snipe arrow toward ({aim.X}, {aim.Y})");
        return fired;
    }

    static ProjectileOffense ScaleSnipeOffense(ProjectileOffense shot, double hitFactor, double ailmentFactor,
        double dotFactor = 1) => shot with
    {
        ClientPredicted = false,
        Hit = shot.Hit.Scale(hitFactor),
        AreaHit = shot.AreaHit?.Scale(hitFactor),
        HitProfileMore = shot.HitProfileMore * hitFactor,
        AilmentProfileMore = shot.AilmentProfileMore * ailmentFactor,
        DotProfileMore = shot.DotProfileMore * dotFactor,
        Ignite = ScaleSnipeIgnite(shot.Ignite, ailmentFactor),
        Bleed = ScaleSnipeIgnite(shot.Bleed, ailmentFactor),
        Poison = ScaleSnipePoison(shot.Poison, ailmentFactor),
    };

    static MonsterIgnites.Settings ScaleSnipeIgnite(MonsterIgnites.Settings value, double factor) =>
        value.ScaleDamage(factor);

    static MonsterPoisons.Settings ScaleSnipePoison(MonsterPoisons.Settings value, double factor) => value.ScaleDamage(factor);
}
