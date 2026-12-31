using System.IO;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

/// <summary>
/// Winter Orb (effect <c>WinterOrb</c>, ActiveSkillType Channel): channelling conjures an orb above the player that
/// pelts nearby enemies with mortar projectiles that impact the ground and explode. The exported stats (3.29.3c,
/// GrantedEffectStatSets "WinterOrb") carry the damage (<c>spell_minimum/maximum_base_cold_damage</c> 39–59 at gem
/// level 1), the cadence (<c>frost_fury_base_fire_interval_ms</c> 1200,
/// <c>frost_fury_fire_speed_+%_final_while_channelling</c> 80), the stages (<c>frost_fury_max_number_of_stages</c> 8 plus
/// the quality's <c>frost_fury_additional_max_number_of_stages</c>, <c>frost_fury_fire_speed_+%_per_stage</c> 20,
/// <c>frost_fury_duration_+%_per_stage</c> 30, <c>base_skill_effect_duration</c> 1600), the projectiles
/// (<c>base_number_of_projectiles</c> 2 up to gem level 13, 3 from level 14; <c>additional_projectiles_fired_with_distance_offset</c>
/// 100), the critical strike chance (GESSPL SpellCritChance 750 permyriad = 7.5% at every level) and the 25% chance
/// to freeze (<c>base_chance_to_freeze_%</c> 25, read by the hit's ailment pass). Cast speed is additive with the
/// frequency increases and the first stage adds none (PoE Wiki, Winter Orb, "Projectile Rate").
/// The orb is its own runtime: the channel's cast ticks build stages, but the orb keeps firing after the button comes up,
/// with the 80% more frequency gone, while its stages decay one at a time across the duration they leave (the gem's
/// 1.6 s grown by 30% per stage). When the last stage goes the orb is removed.
/// The stages also show in the buff bar, as the game's own <c>frost_fury_stage</c> row (BuffDefinitions 1216, ShowCount,
/// its icon the skill's own): the count is the orb's (bit2) and, once the button is up, the icon counts down the
/// duration the stages leave (bit1). The row's BuffVisuals carries the client's Winter Orb channelling art, which reads
/// this buff's trailing u32 list (buff +0x80) at entries 1 and 2 with no length check: an empty list dereferenced null
/// at 0x1417b6067 and killed the client (three live tests 2026-11-09), so every 0x1c1 here carries three entries.
/// The orb itself is the client's own art: the buff above plays the skill's channelling effect, which draws the orb and
/// its swirl at the caster (live 2026-11-09, seen with no effect object of the player's). An effect object of
/// MiscAnimated FrostFurySphere 2494 at the player's cell was a second, ground-level orb beside it, so none is created.
/// Each impact is still an effect object of FrostFuryExplode 2495 at its cell.
/// </summary>
static partial class Game
{
    // The orb's own art comes from the client (see the class summary); only its impacts are objects of ours.
    const string WinterOrbImpactArt = "Metadata/Effects/Spells/FrostFury/projectile_impact.ao";

    // FrostFuryExplode's clip is 250 ms (MiscAnimated __col4 250): the object goes when it has played.
    const int WinterOrbImpactMilliseconds = 250;

    /// <summary>
    /// One orb, from its channel until the duration its stages leave runs out. It outlives the channel that made it, so
    /// the firing loop (and not the channel's) owns both the interval and the deadline.
    /// </summary>
    internal sealed class WinterOrbRuntime
    {
        /// <summary>Identifies this orb against a later one on the same connection: its loop stops when it changes.</summary>
        public long Generation;

        public uint ObjectId;
        public ushort SkillId;
        public ushort Sequence;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Gem;
        public int Action;
        /// <summary>The channel generation that last held the orb: an older channel's end must not release a newer one.</summary>
        public int ChannelGeneration;
        public double PactDamageMore = 1;
        public int Stages;
        /// <summary>True while the button is held: stages build and the frequency keeps its 80% more.</summary>
        public bool Channelling;
        public double NextFireAt;
        /// <summary>When the stages left at the release have all decayed; zero while channelling.</summary>
        public double ExpiresAt;
        public double NextDecayAt;
        /// <summary>Seconds each stage lasts after the release: the remaining duration divided by the stages it holds.</summary>
        public double DecaySeconds;
        /// <summary>The 0x1c1 instance the buff bar shows the stages under; zero while no icon is up.</summary>
        public ushort PresentedBuff;
        /// <summary>The count the last 0x1c1 carried: an unchanged count sends no packet.</summary>
        public int PresentedStages = -1;
        /// <summary>Seconds held in previous channels, used for Focused Channelling's projectile damage.</summary>
        public double FocusHeldSeconds;
        /// <summary>When the current channel began counting; NaN while the button is up.</summary>
        public double FocusChannelStartedAt = double.NaN;
    }

    /// <summary>
    /// Focused Channelling's projectile damage uses the total time spent channelling this orb. The bonus
    /// persists while the orb fires after release and resumes growing when the same orb is channelled again.
    /// </summary>
    internal static double WinterOrbChannelledSeconds(WinterOrbRuntime runtime, double now) =>
        runtime.FocusHeldSeconds + (runtime.Channelling && double.IsFinite(runtime.FocusChannelStartedAt)
            ? Math.Max(0, now - runtime.FocusChannelStartedAt) : 0);

    // A release, replacement or interruption ends the hold at the action time. The old payment
    // worker can still be asleep when the player starts another channel.
    internal static void SetChannelSkill(Player player, ushort skill, double at)
    {
        if (player.OrbRuntime is { Channelling: true } orb && orb.SkillId != skill && double.IsFinite(orb.FocusChannelStartedAt))
        {
            orb.FocusHeldSeconds = WinterOrbChannelledSeconds(orb, at);
            orb.FocusChannelStartedAt = double.NaN;
        }
        if (player.ChannelSkill != skill)
        {
            bool clearedMovement = player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill;
            player.ChannelSkill = skill;
            if (clearedMovement)
            {
                // Re-publish the cleared moving-channel stats at the caller's frame time (not wall clock), so the
                // 0x01b3 MovementVelocityPlusPct reset lands before the next 0x01ab on a lockstep client.
                SyncCycloneMovementStats(player, at);
            }
            SkillDynamic.MarkChanged(player, SkillDynamicKey.PaidChannel);
        }
    }

    /// <summary>Focused Channelling's more damage on a volley of this orb, from the seconds channelled into it (held
    /// after the release); <paramref name="own"/> is the supported skill's stats.</summary>
    internal static double WinterOrbFocusedMore(WinterOrbRuntime runtime, IReadOnlyDictionary<uint, int> own, double now) =>
        FocusedChannelMore(WinterOrbChannelledSeconds(runtime, now),
            own.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));

    static long WinterOrbOrbs;

    internal static bool IsWinterOrb(int effect) =>
        IsWinterOrb(Skills.EffectId(effect));

    internal static bool IsWinterOrb(string? effect) => effect is "WinterOrb" or "WinterOrbAltX" or "WinterOrbAltY";

    /// <summary>
    /// Seconds between the orb's volleys: the base fire interval divided by the frequency increases. Only additive
    /// (increased/reduced) cast speed applies (display_frost_fury_additive_cast_speed_modifiers_apply_to_fire_speed),
    /// not more/less cast speed or action speed. The first stage adds none, then the 80% more while channelling
    /// multiplies the result (PoE Wiki: 1/1.2 × (1 + 0.2 × stages past the first + increased cast speed) × 1.8). That
    /// multiplier belongs to the channel, so the caller passes the stages alone and the interval is slower once the
    /// button is up.
    /// </summary>
    internal static double WinterOrbFireSeconds(Player player, ushort skillId, int effect, int stages,
        bool channelling = true)
    {
        var own = SupportedSkill(player, skillId).Stats;
        var playerStats = CharacterPlayerStats(player);
        int castSpeed = AdditiveCastSpeedPct(player, effect, playerStats, own);
        return WinterOrbFireSeconds(own, castSpeed, stages, channelling);
    }

    static int AdditiveCastSpeedPct(Player player, int effect, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own)
    {
        var skills = SkillsFor(player);
        if (own.GetValueOrDefault(Stat.SpellCastTimeCannotBeModified) != 0
            || SpellCastTiming.IsCastTimeUnmodified(skills, effect))
            return 0;
        return playerStats.GetValueOrDefault(Stat.CastSpeedPlusPct)
            + own.GetValueOrDefault(Stat.BaseCastSpeedPlusPct)
            + BrandCastSpeedBonusPct(player, effect, playerStats.GetValueOrDefault, own.GetValueOrDefault)
            + TaggedCastSpeedBonusPct(player, effect, playerStats.GetValueOrDefault, own.GetValueOrDefault);
    }

    internal static double WinterOrbFireSeconds(IReadOnlyDictionary<uint, int> own, int additiveCastSpeedPct, int stages,
        bool channelling)
    {
        int Stat(uint name) => own.GetValueOrDefault(name);
        double baseSeconds = Math.Max(.05,
            (Stat(global::Stat.FrostFuryBaseFireIntervalMs) is > 0 and var milliseconds ? milliseconds : 1200) / 1000.0);
        double increased = additiveCastSpeedPct / 100.0
            + Stat(global::Stat.FrostFuryFireSpeedPlusPctPerStage) * Math.Max(0, stages - 1) / 100.0;
        double more = channelling
            ? Math.Max(.01, 1 + Stat(global::Stat.FrostFuryFireSpeedPlusPctFinalWhileChannelling) / 100.0) : 1;
        return baseSeconds / (Math.Max(.01, 1 + increased) * more);
    }

    // Quality adds stages on the gem and the helmet enchant adds them on the caster.
    static int WinterOrbMaxStages(IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> caster)
    {
        int max = own.GetValueOrDefault(Stat.FrostFuryMaxNumberOfStages);
        long extra = (long)own.GetValueOrDefault(Stat.FrostFuryAdditionalMaxNumberOfStages)
            + caster.GetValueOrDefault(Stat.FrostFuryAdditionalMaxNumberOfStages);
        return (int)Math.Clamp((max > 0 ? max : 8) + Math.Max(0, extra), 1, 32);
    }

    // The whole volley leaves at the same stage. Keep the usual impact calculation when no stage bonus applies.
    static int? WinterOrbVolleyRadius(Player player, int effect, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> caster, int stages)
    {
        long perStage = (long)own.GetValueOrDefault(Stat.AreaOfEffectPlusPctPerFrostFuryStage)
            + own.GetValueOrDefault(Stat.FrostFuryAreaOfEffectPlusPctPerStage)
            + caster.GetValueOrDefault(Stat.FrostFuryAreaOfEffectPlusPctPerStage);
        if (perStage == 0 || stages <= 0) return null;
        var area = WithIncreasedSkillArea(own, ActorScale.Saturate(perStage * stages));
        return SkillRadius(player, area, spell: true, effect, caster);
    }

    /// <summary>The game's own stage row: BuffDefinitions 1216 <c>frost_fury_stage</c> (ShowCount, the skill's icon).</summary>
    const ushort WinterOrbStagesBuffRow = 1216;

    // The trailing u32 list every stage buff carries; an empty one makes the client's art dereference null.
    static readonly uint[] WinterOrbStagesList = [0, 0, 0];

    /// <summary>
    /// The orb's stages in the top-left buff bar. The count is the orb's own, so it never shows a stage the orb does not
    /// hold; a changed count replaces the instance (0x1c2 for the old one, then 0x1c1, as the charge buffs do), and the
    /// icon stays up while the released orb's stages decay. While channelling it has no timer; after the release it
    /// counts the duration the stages leave, re-sent with every stage that goes.
    /// The three trailing u32 entries are required: this row's visual starts the client's Winter Orb channelling art
    /// (0x1415d17d0 → 0x1417b6030), which reads entries 1 and 2 of the buff's list without checking its length (a
    /// non-totem, first-form visual is all zeroes). Nothing else consumes them.
    /// </summary>
    internal static async Task WinterOrbPresentStages(Player player)
    {
        var runtime = player.OrbRuntime;
        if (runtime is null || runtime.Stages <= 0 || runtime.PresentedStages == runtime.Stages) return;
        double left = runtime.Channelling ? 0 : runtime.ExpiresAt - AreaTime(player);
        // The same instance is updated in place: replacing it (0x1c2 + a new 0x1c1) restarted the client's timer with
        // every stage, so a duration it draws could never be seen running.
        runtime.PresentedBuff = 1;
        player.Area.Buffs.Set(player.Id, new(WinterOrbStagesBuffRow, player.Id, runtime.SkillId,
            U68: left > 0 ? Buff.Seconds(left) : null, Stacks: (ushort)runtime.Stages, List: WinterOrbStagesList, KeepInstance: true));
        runtime.PresentedStages = runtime.Stages;
        await Task.CompletedTask;
    }

    /// <summary>
    /// The channel started (or started again while the orb is still up): one orb per player, not one per channel, so a
    /// second channel keeps the runtime it finds and only refreshes it — no second sphere, and the stages it already
    /// built are kept instead of being dropped.
    /// </summary>
    internal static async Task<uint> WinterOrbStart(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, int action)
    {
        WinterOrbRuntime runtime;
        bool created = false;
        double now = AreaTime(player);
        if (player.OrbRuntime is { Channelling: false, ExpiresAt: > 0 } previous && now >= previous.ExpiresAt)
            WinterOrbRetire(player);
        runtime = player.OrbRuntime ?? new WinterOrbRuntime();
        if (runtime.ObjectId == 0)
        {
            runtime.ObjectId = player.TakeObjectId();
            runtime.Generation = ++WinterOrbOrbs;
            player.OrbRuntime = runtime;
            created = true;
        }
        runtime.SkillId = skillId;
        runtime.Sequence = player.ChannelSkillSequence;
        runtime.Gem = gem;
        runtime.Action = action;
        runtime.ChannelGeneration = player.ChannelGeneration;
        runtime.PactDamageMore = LyciaDamageMore(player, skillId, runtime.ChannelGeneration);
        // A repeat use while the button is still held folds the running channel in; an idle orb keeps what it holds.
        runtime.FocusHeldSeconds = WinterOrbChannelledSeconds(runtime, now);
        runtime.FocusChannelStartedAt = now;
        runtime.Channelling = true;
        runtime.ExpiresAt = 0;
        runtime.NextDecayAt = 0;
        // The first moment of channelling is the first stage; a fresh orb therefore never fires at zero. A count
        // carried from an earlier orb never exceeds this gem's maximum, which another gem or quality can lower.
        runtime.Stages = Math.Clamp(runtime.Stages, 1, WinterOrbMaxStages(SupportedSkill(player, skillId).Stats, CharacterPlayerStats(player)));
        runtime.NextFireAt = now + WinterOrbFireSeconds(player, skillId, gem.Effect, runtime.Stages);
        // A held stage has no countdown: the release resends the icon with the duration its stages leave.
        runtime.PresentedStages = -1;
        if (!created)
            Console.WriteLine($"[gateway] {player.Connection.Remote} winter orb 0x{runtime.ObjectId:x} re-channelled at {runtime.Stages} stages");
        await WinterOrbPresentStages(player);
        if (created)
        {
            // The loop outlives this channel and this call: it must not inherit the channel's output delegates.
            using (ExecutionContext.SuppressFlow())
                _ = AreaFrames.Start(() => RunWinterOrb(player, runtime, runtime.Generation));
        }
        return runtime.ObjectId;
    }

    /// <summary>
    /// One more stage for this channel's cast tick, up to the maximum; the cast tick paces it, so a faster caster charges
    /// the orb sooner. The channel does not stop at the maximum.
    /// </summary>
    internal static int WinterOrbStageStep(Player player)
    {
        var runtime = player.OrbRuntime;
        if (runtime is null) return 0;
        int max = WinterOrbMaxStages(SupportedSkill(player, runtime.SkillId).Stats, CharacterPlayerStats(player));
        if (runtime.Stages < max) runtime.Stages++;
        return runtime.Stages;
    }

    /// <summary>
    /// The channel ended. The orb stays: the stages it holds then decay one at a time over the duration they leave
    /// (<c>base_skill_effect_duration</c> grown by <c>frost_fury_duration_+%_per_stage</c> per stage and by the player's
    /// duration stats), and the loop keeps firing all the while, without the while-channelling multiplier. The ending
    /// channel's generation and action both identify it: the client repeats the use while the button is held, and those
    /// repeats share the connection's channel generation (only a release or another action bumps it), so an older repeat
    /// ending must not release the orb the newest one has just taken.
    /// </summary>
    internal static void WinterOrbRelease(Player player, int generation, int action)
    {
        var runtime = player.OrbRuntime;
        if (runtime is null || !runtime.Channelling || runtime.ChannelGeneration != generation
            || runtime.Action != action) return;
        double now = AreaTime(player);
        double duration = WinterOrbDuration(CharacterPlayerStats(player), SupportedSkill(player, runtime.SkillId).Stats,
            runtime.Stages);
        runtime.FocusHeldSeconds = WinterOrbChannelledSeconds(runtime, now);
        runtime.FocusChannelStartedAt = double.NaN;
        runtime.Channelling = false;
        runtime.ExpiresAt = now + duration;
        runtime.DecaySeconds = duration / Math.Max(1, runtime.Stages);
        runtime.NextDecayAt = now + runtime.DecaySeconds;
        // The next volley comes at the released frequency, not the channelled one.
        double interval = WinterOrbFireSeconds(player, runtime.SkillId, runtime.Gem.Effect, runtime.Stages,
            channelling: false);
        runtime.NextFireAt = Math.Min(runtime.NextFireAt, now + interval);
        // The icon now counts down, so the same count is presented again with the time left.
        runtime.PresentedStages = -1;
        Console.WriteLine($"[gateway] winter orb released at {runtime.Stages} stages: "
            + $"{duration:0.00}s over {runtime.DecaySeconds:0.00}s a stage");
    }

    /// <summary>
    /// Death: the orb ends with the connection's combat work, but its stage icon is owned by the runtime, and
    /// <c>RetireOwnedCombat</c> drops that runtime without touching the client. The loop's own cleanup then finds the orb
    /// already detached and removes nothing, so the icon stayed — with the stages the player died with and the orb art
    /// the buff draws, but no orb and no loop behind it (live 2026-11-09). Queue the instance for removal before the
    /// runtime goes: the combat worker flushes it after the respawn, when the client will accept it.
    /// </summary>
    internal static void WinterOrbRetire(Player player)
    {
        var runtime = player.OrbRuntime;
        if (runtime is null) return;
        if (runtime.PresentedBuff != 0) player.Area.Buffs.Clear(player.Id, WinterOrbStagesBuffRow, player.Id);
        runtime.PresentedBuff = 0;
        runtime.PresentedStages = -1;
        runtime.Channelling = false;
        player.OrbRuntime = null;
        Console.WriteLine($"[gateway] winter orb 0x{runtime.ObjectId:x} retired at {runtime.Stages} stages");
    }

    /// <summary>
    /// The orb's own loop, one per orb: fire when due, decay after the release, and end when the last stage or the
    /// duration goes. It holds no channel reference, so moving, releasing or aiming elsewhere cannot end it early; death,
    /// an area change, a pause-menu reload or a connection close can.
    /// </summary>
    static async Task RunWinterOrb(Player player, WinterOrbRuntime runtime, long generation)
    {
        bool Current()
        {
            return CurrentGameRules && !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0
                && ReferenceEquals(player.OrbRuntime, runtime) && runtime.Generation == generation;
        }
        try
        {
            while (true)
            {
                double wait;
                bool fire = false, expire = false;
                if (!Current()) return;
                double now = AreaTime(player);
                if (player.Paused) wait = .1;
                else
                {
                    if (!runtime.Channelling)
                    {
                        while (runtime.Stages > 0 && now >= runtime.NextDecayAt)
                        {
                            runtime.Stages--;
                            runtime.NextDecayAt += runtime.DecaySeconds;
                        }
                        expire = runtime.Stages <= 0 || now >= runtime.ExpiresAt;
                    }
                    if (expire) wait = 0;
                    else
                    {
                        fire = now >= runtime.NextFireAt;
                        wait = runtime.NextFireAt - now;
                        if (!runtime.Channelling) wait = Math.Min(wait, runtime.NextDecayAt - now);
                    }
                }
                if (expire) break;
                // The count follows the orb: each stage that decays re-sends the icon, as does the release's timer.
                await WinterOrbPresentStages(player);
                if (wait > 0)
                {
                    // A quarter of a second at most: a release, a retirement or an expiry is heard without waiting for a
                    // long interval to pass.
                    await AreaDelay(player, Math.Min(wait, .25));
                    continue;
                }
                if (!fire) continue;
                bool channelling;
                if (!Current()) return;
                now = AreaTime(player);
                // Fixed cadence: a late volley must not stretch every later one.
                double interval = WinterOrbFireSeconds(player, runtime.SkillId, runtime.Gem.Effect, runtime.Stages,
                    runtime.Channelling);
                do runtime.NextFireAt += interval; while (runtime.NextFireAt <= now);
                channelling = runtime.Channelling;
                if (!channelling)
                    Console.WriteLine($"[gateway] {player.Connection.Remote} winter orb fires after the release at {runtime.Stages} stages");
                await WinterOrbVolley(player, runtime);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally
        {
            uint id = 0;
            ushort buff = 0;
            bool remove = false, resume = false;
            bool current = ReferenceEquals(player.OrbRuntime, runtime) && runtime.Generation == generation;
            // A re-channel that lands between the loop's last expiry check and this cleanup sets the orb live again,
            // and a re-channel never starts a second loop: the orb must keep this one rather than be torn down.
            resume = current && runtime.Channelling && CurrentGameRules && !player.Closed && !player.LeavingArea
                && !player.RageRetired && player.PlayerLife > 0;
            bool retire = !resume;
            if (current && retire)
            {
                player.OrbRuntime = null;
                runtime.Channelling = false;
            }
            if (retire)
            {
                // The icon belongs to this loop even when something else already detached the runtime (death retires
                // the orb from the hit handler before PlayerDiedAtEpoch): remove it here rather than leave the stages
                // the player died with on the client until the next orb replaces them.
                id = runtime.ObjectId;
                buff = runtime.PresentedBuff;
                runtime.PresentedBuff = 0;
                runtime.PresentedStages = -1;
                remove = id != 0 && !player.Closed && !player.LeavingArea;
            }
            if (resume)
            {
                using (ExecutionContext.SuppressFlow())
                    _ = AreaFrames.Start(() => RunWinterOrb(player, runtime, generation));
            }
            else
            {
                if (remove)
                    Console.WriteLine($"[gateway] {player.Connection.Remote} winter orb 0x{id:x} expired");
                // The icon leaves with the orb: the last stage going, death, an area change or a closed connection.
                if (buff != 0 && !player.Closed && !player.LeavingArea)
                    player.Area.Buffs.Clear(player.Id, WinterOrbStagesBuffRow, player.Id);
            }
        }
    }

    /// <summary>
    /// The seconds the stages left at the release are worth: the gem's <c>base_skill_effect_duration</c> with each stage's
    /// <c>frost_fury_duration_+%_per_stage</c> (30) as an increase, which is additive with the player's duration stats the
    /// way the game's duration system is, not a multiplication of the whole.
    /// </summary>
    static double WinterOrbDuration(IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own, int stages)
    {
        int Own(uint key) => own.GetValueOrDefault(key);
        int perStage = Math.Max(0, Own(Stat.FrostFuryDurationPlusPctPerStage));
        return Math.Max(.1, SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), caster.GetValueOrDefault,
            name => Own(name) + (name == SkillDurationModifiers.IncreasedDuration ? perStage * stages : 0)));
    }

    /// <summary>An impact's art at its landing cell, removed once FrostFuryExplode has played.</summary>
    internal static async Task WinterOrbImpact(Player player, (int X, int Y) at)
    {
        uint id;
        id = player.TakeObjectId();
        try
        {
            await Send(player,
                InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, WinterOrbImpactArt).Blob()), null);
            await Send(player, InstanceProtocol.EnterWakeZone(id), null);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return; }
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                await AreaDelay(player, WinterOrbImpactMilliseconds / 1000.0);
                await Send(player, InstanceProtocol.RemoveObject(id), null);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
        });
    }

    /// <summary>
    /// One volley of the orb: each projectile is the row's own mortar
    /// (<c>Metadata/Projectiles/FrostFuryMortar</c>), sent from the player's cell and glided to a landing cell around
    /// the nearest enemy, where it explodes for the skill's area hit. The volley spreads along a line across the aim,
    /// one <c>additional_projectiles_fired_with_distance_offset</c> (10 cells) per extra projectile, as the wiki
    /// describes multiple projectiles landing in a rough line rather than a cluster; concentrating them on one enemy
    /// means a volley on a single target lands every projectile on it instead of scattering over three different enemies.
    /// The hit lands when the projectile does, not when the button does, so it carries neither the channel's action nor
    /// its generation: the orb keeps firing after the release, when the player has no such action any more.
    /// </summary>
    internal static List<((int X, int Y) At, double Distance, int Order)>? SelectWinterOrbTargets(
        MonsterTable monsters, (int X, int Y) from, double now, double maxRange)
    {
        List<((int X, int Y) At, double Distance, int Order)>? targets = null;
        int order = 0;
        foreach (var e in monsters)
        {
            var m = e.Value;
            if (!m.Hostile || m.Dead || m.Life <= 0 || m.OwnerId is not null) continue;
            var at = m.Walk.Position(now);
            double distance = Dist(at, from);
            if (!double.IsFinite(distance) || !(distance <= maxRange)) continue;
            (targets ??= []).Add((at, distance, order++));
        }
        if (targets is { Count: > 1 })
            targets.Sort(static (a, b) =>
            {
                int cmp = a.Distance.CompareTo(b.Distance);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });
        return targets;
    }

    internal static async Task WinterOrbVolley(Player player, WinterOrbRuntime runtime)
    {
        if (runtime.Stages <= 0) return;
        ushort skillId = runtime.SkillId;
        ushort sequence = runtime.Sequence;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gem.Name is null || gem.Effect != runtime.Gem.Effect) return;
        int epoch = player.ProjectileEpoch;
        double now = ProjectileWorldTime(player);
        var from = player.Walk.Position(now);
        var targets = SelectWinterOrbTargets(player.Area.Monsters, from, now,
            SystemSettings.Default.ProjectileMaximumRangeCells);
        if (targets is null) return;
        var session = ProjectilesFor(player);
        (int X, int Y)? anchor = null;
        foreach (var target in targets)
            if (WinterOrbTerrainClear(player, session, from, target.At))
            {
                anchor = target.At;
                break;
            }
        if (anchor is not { } aim) return;
        var source = SupportedSkill(player, skillId);
        // Counted once per volley through the general projectile path, on the player's sheet laid over the skill's own,
        // so additional projectiles, the count gate and the single-projectile cap apply as they do for other skills.
        // One SupportedSkill per volley: the count lambda used to call it once per key the general path queries.
        var playerStats = CharacterPlayerStats(player);
        var landings = WinterOrbVolleyLandings(from, aim, playerStats, source.Stats);
        int? radius = WinterOrbVolleyRadius(player, gem.Effect, source.Stats, playerStats, runtime.Stages);
        // One stat sheet for the whole volley: its shots leave together, so its speed cannot change between them.
        float cellsPerSecond = WinterOrbProjectileSpeed(gem.Effect, playerStats, source.Stats);
        double damageMore = runtime.PactDamageMore * WinterOrbFocusedMore(runtime, source.Stats, AreaTime(player));
        foreach (var landing in landings)
        {
            var at = WinterOrbTerrainStop(player, session, from, landing);
            double seconds = WinterOrbFlightSeconds(cellsPerSecond, from, at);
            uint projectile = await WinterOrbProjectile(player, from, at, seconds);
            if (projectile == 0) continue;
            _ = LandWinterOrbProjectile(player, skillId, sequence, gem, source, epoch, projectile, from, at, seconds, damageMore, radius);
        }
    }

    /// <summary>How many mortars one volley fires: the row's base count plus the additional projectiles, resolved through
    /// <see cref="GatewayProjectileModifiers.Resolve"/> as a spell so its gates and caps apply.</summary>
    internal static int WinterOrbVolleyCount(Func<uint, int> get) =>
        Math.Clamp(GatewayProjectileDefaults.Resolve(WinterOrbProjectileArt, get, 1000, attack: false).Count, 1, 16);

    static List<(int X, int Y)> WinterOrbVolleyLandings((int X, int Y) from, (int X, int Y) anchor,
        IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own)
    {
        int count = WinterOrbVolleyCount(key => caster.GetValueOrDefault(key) + own.GetValueOrDefault(key));
        // The offset stat is in 1/100 m; cells are 1/10 m.
        int spacing = Math.Max(0, own.GetValueOrDefault(Stat.AdditionalProjectilesFiredWithDistanceOffset) / 10);
        return WinterOrbLandings(from, anchor, count, spacing);
    }

    /// <summary>The landing cells of one volley: a line across the aim through the anchor, <paramref name="spacing"/>
    /// cells apart and centred on it. A target on the caster's own cell has no direction, so the line runs east-west.</summary>
    internal static List<(int X, int Y)> WinterOrbLandings((int X, int Y) from, (int X, int Y) anchor, int count, int spacing)
    {
        double dx = anchor.X - from.X, dy = anchor.Y - from.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        double acrossX = length < 1e-6 ? 0 : -dy / length, acrossY = length < 1e-6 ? 1 : dx / length;
        var landings = new List<(int X, int Y)>(count);
        for (int i = 0; i < count; i++)
        {
            double offset = spacing * (i - (count - 1) / 2.0);
            landings.Add(((int)Math.Round(anchor.X + acrossX * offset), (int)Math.Round(anchor.Y + acrossY * offset)));
        }
        return landings;
    }

    /// <summary>The row's own mortar: its Projectiles.dat AOFiles are <c>FrostFury/projectile.ao</c>, so the client
    /// animates the shot itself once the object names this metadata.</summary>
    const string WinterOrbProjectileArt = "Metadata/Projectiles/FrostFuryMortar";

    static bool WinterOrbTerrainClear(Player player, ProjectileSession session, (int X, int Y) from, (int X, int Y) to) =>
        MeleeArcSight(player, from, to)
        && session.TraceTerrain(ProjectileSession.Vector(from), ProjectileSession.Vector(to)) is null;

    /// <summary>
    /// Stops a mortar's landing cell just before the first terrain cell between the launch cell and
    /// <paramref name="landing"/>: the shot hits the wall instead of crossing it.
    /// </summary>
    static (int X, int Y) WinterOrbTerrainStop(Player player, ProjectileSession session, (int X, int Y) from, (int X, int Y) landing)
    {
        var start = ProjectileSession.Vector(from);
        var end = ProjectileSession.Vector(landing);
        var wall = session.TraceTerrain(start, end);
        if (wall is null && player.Layout.Sight is { } sight
            && ProjectileGrid.Of(player.Layout.Id, player.Seed) is null)
            wall = ProjectileGeometry.TraceGrid(start, end, (x, y) => sight(x, y) < 1);
        if (wall is not { } hit) return landing;
        var direction = end - start;
        var contact = start + direction * hit.Fraction - direction.Unit * .01;
        if ((contact - start).Dot(direction) <= 0) contact = start;
        return ((int)Math.Round(contact.X), (int)Math.Round(contact.Y));
    }

    /// <summary>
    /// The row's own speed through <see cref="ProjectileSpeed"/>, so projectile speed modifiers move the landing.
    /// Resolved once per volley: the player's stat sheet and the skill's row are the same for every mortar in it.
    /// </summary>
    static float WinterOrbProjectileSpeed(int effect, IReadOnlyDictionary<uint, int> caster, IReadOnlyDictionary<uint, int> own)
    {
        int units = Skills.ProjectileFor(effect)?.Speed ?? 1500;
        return ProjectileSpeed.CellsPerSecond(units, caster.GetValueOrDefault, own.GetValueOrDefault,
            Environment.GetEnvironmentVariable("Game_PROJECTILE_SPEED"));
    }

    /// <summary>
    /// The time a mortar spends in the air over the distance it has to cover. The floor keeps a shot on the player's own
    /// cell visible and the cap keeps a far one from hanging.
    /// </summary>
    static double WinterOrbFlightSeconds(float cellsPerSecond, (int X, int Y) from, (int X, int Y) to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double cells = Math.Sqrt(dx * dx + dy * dy);
        return Math.Clamp(cells / Math.Max(20, cellsPerSecond), .05, 1.5);
    }

    /// <summary>
    /// One mortar in flight: a projectile object created at the launch cell and glided to its landing cell over
    /// <paramref name="seconds"/> (0x1ba carries a duration, not a speed). The projectile blob wakes the object, so it
    /// needs no 0x1a9 of its own.
    /// </summary>
    static async Task<uint> WinterOrbProjectile(Player player, (int X, int Y) from, (int X, int Y) to, double seconds)
    {
        uint id;
        id = player.TakeObjectId();
        try
        {
            await Send(player,
                CreateProjectileObject(id, new ProjectileObject(WinterOrbProjectileArt, from.X, from.Y)),
                $"0x02bb winter orb projectile 0x{id:x} ({from.X},{from.Y})->({to.X},{to.Y}) {seconds:0.000}s");
            await Send(player,
                ProjectileHeight.Terrain.MoveTo(id, to.X, to.Y, (float)seconds), null);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return 0; }
        return id;
    }

    /// <summary>
    /// The mortar lands: its object goes, FrostFuryExplode plays and the skill's area hit lands at that cell. Death, an
    /// area change and a closed connection drop a shot that is still in the air.
    /// </summary>
    static async Task LandWinterOrbProjectile(Player player, ushort skillId, ushort sequence,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        int epoch, uint projectile, (int X, int Y) from, (int X, int Y) at, double seconds, double damageMore, int? radius)
    {
        try
        {
            await AreaDelay(player, seconds);
            if (!CurrentGameRules || !player.ProjectileActive(epoch) || player.PlayerLife == 0) return;
            await Send(player, InstanceProtocol.RemoveObject(projectile), null);
            await WinterOrbImpact(player, at);
            if (!player.ProjectileActive(epoch) || !SameTriggerSource(source, SupportedSkill(player, skillId))) return;
            var session = ProjectilesFor(player);
            await AreaSkillHitForUse(null, player, skillId, gem, from, at, immediate: true, sequence: sequence,
                hitAndAilmentMore: damageMore, projectileImpact: true, radiusOverride: radius,
                targetFilter: (_, target) => WinterOrbTerrainClear(player, session, at, target));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { }
    }
}
