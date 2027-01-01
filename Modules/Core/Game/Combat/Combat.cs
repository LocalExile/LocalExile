using System.Net.Sockets;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using WalkEstimator = GameServer.Core.World.WalkEstimator;
using Progression = GameServer.Core.World.Progression;
using DamageModel = GameServer.Core.World.DamageModel;
using TargetAccuracy = GameServer.Core.World.TargetAccuracy;
using DamageType = GameServer.Core.World.DamageType;
using DamageTypes = GameServer.Core.World.DamageTypes;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageRange = GameServer.Core.World.DamageRange;
using HitResistances = GameServer.Core.World.HitResistances;
using RandomRolls = GameServer.Core.World.RandomRolls;

public static partial class Game
{
    static void ClearPaidChannel(Player player)
    {
        if (player.PaidChannel is null) return;
        player.PaidChannel = null;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PaidChannel);
    }

    // Record the first paid use of a channel before asynchronous output. Under conn.Monsters.
    public static int BeginPaidChannel(Player player, ushort skill, int effect, int action, ushort sequence)
    {
        StartPaidChannelRecovery(player, player.PaidChannel, AreaTime(player));
        EndCycloneStages(player, player.ChannelGeneration, AreaTime(player));
        RetireDivineIre(player, player.ChannelGeneration);
        RetireStormbind(player, player.ChannelGeneration);
        RetireIncinerateLocked(player, player.ChannelGeneration);
        RetireFlameblastLocked(player, player.ChannelGeneration);
        RetireDeathWishLocked(player, player.ChannelGeneration);
        int generation = ++player.ChannelGeneration;
        player.LastChannelUpdateAt = AreaTime(player);
        SetChannelSkill(player, skill, player.LastChannelUpdateAt);
        player.ChannelSkillSequence = sequence;
        if (player.Connection.LockstepClient) player.LockstepSkill.Channelling(sequence);
        player.PaidChannel = CombatLifetime is { IsActive: true } rules
            ? new(skill, effect, action, generation, rules) { StartedAt = player.LastChannelUpdateAt } : null;
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PaidChannel);
        ArmPaidChannelThresholds(player, generation, player.LastChannelUpdateAt);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        return generation;
    }

    internal static void AbortStartedChannel(Player player, int? generation)
    {
        if (generation is not int started) return;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (player.ChannelGeneration != started) return;
            ChannelHitSupports.Remove(player);
            double at = AreaTime(player);
            RetireChargedDashLocked(player, started);
            RetireBladeFlurry(player, started);
            RetireDivineIre(player, started);
            RetireStormbind(player, started);
            RetireFlameblastLocked(player, started);
            RetireDeathWishLocked(player, started);
            RetireIncinerateLocked(player, started);
            if (player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill)
            {
                if (player.Connection.LockstepClient) player.Walk.Cancel(at);
                else
                {
                    var (x, y) = player.Walk.Position(at);
                    player.Walk.Order(x, y, at);
                }
            }
            EndCycloneStages(player, started, at);
            SetChannelSkill(player, 0, at);
            StartPaidChannelRecovery(player, player.PaidChannel, at);
            ClearPaidChannel(player);
            player.ChannelGeneration++;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            SnipeWakeChannel(player);
        }
    }

    // Sample both moving actors at the hit time, after the approach and contact delay.
    public static (int Accuracy, bool Unique, bool CloseRange) AttackAccuracyAt(
        Player player, SpawnedMonster target, double at)
    {
        bool unique = target.Rarity == MonsterRarity.Unique;
        bool close = TargetAccuracy.InCloseRange(Dist(player.Walk.Position(at), target.Walk.Position(at)));
        return (TargetAccuracy.AgainstTarget(PlayerAccuracy(player), player.Pools.AccuracyMoreVsUniquePct,
            player.Pools.AccuracyMoreInCloseRangePct, unique, close), unique, close);
    }

    // Both accuracy checks use the same target context. Only the first check consumes the defender's entropy.
    static AttackAccuracyProfile WithSwordMeleeAccuracy(Player player, AttackAccuracyProfile profile,
        IReadOnlyDictionary<uint, int> stats, bool melee) =>
        melee && !profile.CannotBeEvaded && stats.GetValueOrDefault(global::Stat.MeleeHitsCannotBeEvadedWhileWieldingSword) != 0
            && WeaponProfileFor(player, activeSet: true).Sword
            ? profile with { CannotBeEvaded = true } : profile;

    public static int AttackHitChanceAt(Player player, uint id, SpawnedMonster target, double at,
        AttackAccuracyProfile profile, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        AttackHitChanceAt(player, id, target, at, profile, playerStats, ownerAttack: true);

    static int AttackHitChanceAt(Player player, uint id, SpawnedMonster target, double at,
        AttackAccuracyProfile profile, IReadOnlyDictionary<uint, int>? playerStats, bool ownerAttack)
    {
        if (profile.CannotBeEvaded || TargetCannotEvade(target.Effects.Stats)
            || profile.AlwaysHitsBurningEnemies && BurningTarget(player, target, at)) return 100;
        int evasion = EnemyEvasionAt(target, target.Effects, Monsters.BaseEvasion(target.Variety, target.Level) ?? 0,
            at, ownerAttack ? player : null);
        evasion = MonsterBlindRating(player, id, target, evasion, at, playerStats);
        bool close = TargetAccuracy.InCloseRange(Dist(player.Walk.Position(at), target.Walk.Position(at)));
        bool marked = profile.MoreVsMarked != 0 && target.HasCurses && target.Curses.HasMark(player.Id, at);
        bool blinded = profile.CannotBeEvadedVsBlinded && Blinded(player, id, at);
        return MonsterAdditionalEvasion(target, profile.Chance(evasion, target.Rarity == MonsterRarity.Unique, close, marked, blinded));
    }

    public static int MonsterAdditionalEvasion(SpawnedMonster target, int hitChance) =>
        (int)Math.Clamp((long)hitChance - target.Effects[Stat.ChanceToEvadeAttacksPct], 5, 100);

    // A ground ranged shot reserves pacing and its action token at admission. Only a forced
    // lockstep shot defers the stop until the frame carrying its echo.
    public static bool TryBeginRangedAttack(Player player, double requestedAt, double duration,
        ushort skill, ushort sequence, out (int Action, int X, int Y, SkillCriticalRoll CriticalRoll) started,
        int? walkAction = null) =>
        TryBeginRangedAttack(player, requestedAt, duration, skill, sequence, out started, walkAction, deferStop: false);

    static bool TryBeginRangedAttack(Player player, double requestedAt, double duration,
        ushort skill, ushort sequence, out (int Action, int X, int Y, SkillCriticalRoll CriticalRoll) started,
        int? walkAction, bool deferStop)
    {
        started = default;
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            double start = deferStop ? LockstepScheduledAt(player, now) : now;
            if (player.Closed || player.LeavingArea || player.RageRetired || player.Paused || player.PlayerLife == 0
                || walkAction.HasValue && player.ActionCount != walkAction.Value
                || PlayerActionBlocked(player, requestedAt, now)
                || !AttackReadyAt(player, start, player.NextAttackAt, duration)) return false;
            requestedAt = Math.Max(requestedAt, player.ProjectileRuntime?.Runtime.Now / 120000d ?? requestedAt);
            player.NextAttackAt = AttackTiming.After(start, player.NextAttackAt, duration);
            int action = BumpPlayerAction(player);
            var (x, y) = player.Walk.Position(requestedAt);
            if (!deferStop) player.Walk.Order(x, y, requestedAt);
            SetChannelSkill(player, skill, requestedAt);
            player.ChannelSkillSequence = sequence;
            started = (action, x, y, CaptureSkillCriticalRoll(player, skill));
            return true;
        }
    }

    // Whether an attack may start now: the shared attack timer (the default attack and the attack gem skills) is over, or
    // the use is no more than a quarter of an attack early (the client's jitter). Does not reserve the timer: an attack used
    // on a monster waits for the walk into reach, and CastGemSkill reserves it when the swing starts.
    public static double SkillAttackSeconds(Player player, int effect, int level) =>
        Math.Max(TickSeconds, SkillAttackTiming.ForSkill(SkillsFor(player), effect, level, WeaponFor(player),
            CharacterPlayerStats(player), actionSpeed: PlayerActionFactor(player)));

    static double PreBypassOrAttackSeconds(Player player, ushort skillId, ushort sequence, CooldownUseTicket? ticket, bool starting) =>
        ticket?.PreBypassAttackSeconds is { } pre
            ? AttackHandFor(player, skillId, sequence) switch
            {
                AttackHand.Main => pre.Main,
                AttackHand.Off => pre.Off,
                _ => (pre.Main + pre.Off) / 2,
            }
            : (starting ? StartingAttackSeconds(player, skillId, sequence) : SupportedAttackSeconds(player, skillId, sequence));

    public static bool AttackReady(Player player, ushort skillId, int effect, int level, out double seconds, ushort sequence = 0)
    {
        // The supported skill's own speed includes its gem/support inputs; the generic fallback is for callers without
        // a skill id (ordinary weapon timing). Keep the gate and the interval CastGemSkill reserves on the same value:
        // both take the use's hand (AttackHands, from its sequence).
        seconds = skillId != 0
            ? (ShieldWeapon(player, skillId) is { } shieldWeapon
                ? SupportedOffHandAttackSeconds(player, skillId, shieldWeapon)
                : StartingAttackSeconds(player, skillId, sequence))
            : SkillAttackSeconds(player, effect, level);
        double now = LockstepScheduledAt(player, AreaTime(player));
        return AttackReadyAt(player, now, player.NextAttackAt, seconds);
    }

    // The 0x1af hit angle (0..255 = a full turn), the direction the hit comes from (attacker → target) in the client's
    // facing convention atan2(dx, −dy), like Positioned's rotation.
    public static byte HitAngle(int dx, int dy)
    {
        double a = Math.Atan2(dx, -dy);
        if (a < 0) a += 2 * Math.PI;
        return (byte)((int)Math.Round(a * 256.0 / (2 * Math.PI)) & 0xff);
    }

    // The 0x1af presentation type (code & 7; 3.29.3c table 0x1435d7520: 0 Physical, 1 Cold, 2 Fire, 3 Lightning,
    // 4 Chaos): the hit's largest damage component, Physical on a tie or an empty packet. One type, not the amounts.
    public static byte HitCode(GameServer.Core.World.DamagePacket packet)
    {
        var type = GameServer.Core.World.DamageType.Physical;
        double most = double.NegativeInfinity;
        foreach (var candidate in GameServer.Core.World.DamageTypes.ConversionOrder)
        {
            var range = packet[candidate];
            if (!range.IsZero && range.Min > most) { most = range.Min; type = candidate; }
        }
        return type switch
        {
            GameServer.Core.World.DamageType.Cold => 1,
            GameServer.Core.World.DamageType.Fire => 2,
            GameServer.Core.World.DamageType.Lightning => 3,
            GameServer.Core.World.DamageType.Chaos => 4,
            _ => 0,
        };
    }

    // Encodes the hit-size variation (0..2) into bits 3..4 of 0x1af's code byte (DamageParticleEffects Variation:
    // e.g. Fire 2 -> default_fire_damage.pet, 10 -> default_fire_damage2.pet, 18 -> default_fire_damage3.pet).
    public static byte HitCodeWithVariation(byte baseCode, int damage, uint maxLife, bool heavy = false)
    {
        int variation = heavy || (maxLife > 0 && damage * 100L >= (long)maxLife * 40) ? 2
            : maxLife > 0 && damage * 100L >= (long)maxLife * 15 ? 1
            : 0;
        return (byte)((baseCode & 7) | (variation << 3));
    }

    public static byte HitCode(GameServer.Core.World.DamagePacket packet, int damage, uint maxLife, bool heavy = false) =>
        HitCodeWithVariation(HitCode(packet), damage, maxLife, heavy);

    // The 0x1af primary damage-type flag bit (0x0001 Physical, 0x0002 Cold, 0x0004 Fire, 0x0008 Lightning, 0x0010 Chaos),
    // which selects the client's elemental impact sound & damage particle path (FUN_141602cd0).
    public static ushort HitTypeFlag(byte hitCode) => (ushort)(1 << (hitCode & 7));

    // A positive offset on the hit's contact timing (seconds): the client starts its swing a beat after the server's 0x1ab
    // echo (the walk estimate leads the client's own walk, so the contact keyframe alone leaves the blood early). A fixed
    // offset is a compromise over the variable walk-sync; Game_HIT_OFFSET_MS overrides it (150 ms here covers most of the
    // walk-into-range error without overshooting a swing). A value that is not a finite number keeps the default.
    public static double HitContactOffsetSeconds() =>
        (double.TryParse(Environment.GetEnvironmentVariable("Game_HIT_OFFSET_MS"), System.Globalization.CultureInfo.InvariantCulture, out var hitOff)
            && double.IsFinite(hitOff) ? hitOff : 150) / 1000.0;

    // How much earlier than its contact an attack's server-created projectile is released. The client started the clip
    // before the server read the action, and the release then waits for a 30 Hz tick and the output queue: Frida
    // 2026-10-31 had Burning Arrow's object about 75 ms after the client's flash at the contact, the default arrow about
    // 50 ms after the contact. Game_RELEASE_LEAD_MS overrides it; a value that is not a finite number keeps the default.
    public static double AttackReleaseDelay(double contactDelay) => Math.Max(0, contactDelay
        - (double.TryParse(Environment.GetEnvironmentVariable("Game_RELEASE_LEAD_MS"), System.Globalization.CultureInfo.InvariantCulture, out var lead)
            && double.IsFinite(lead) ? lead : 60) / 1000.0);

    // The attack's contact time in seconds (AttackTiming.ContactDelay): the attack time scaled to the active weapon's attack1
    // contact keyframe, plus the walk-in offset for an attack that approached its target first, and always before the next
    // attack may start (which would cancel the hit).
    public static double AttackContactDelay(Player player, double attackSeconds, bool approach)
    {
        string ao = PlayerAnimatedObject(player);
        double contact = Animations.AttackContact(ao, AnimationWeaponProfileFor(player));
        return AttackTiming.ContactDelay(attackSeconds, contact, approach ? HitContactOffsetSeconds() : 0);
    }

    // A gem melee attack's contact: the exact single clip its ACT stance names (animation_skill_clips: Heavy Strike), then
    // the skill's own rig clip when the data has one (Ground Slam's groundslam_maul, 0.633
    // of the attack), else the class's attack1 keyframe (AttackContactDelay: 0.692 for the Str rig's attack1_maul, the
    // default attack's own swing). The clip is taken to stretch to the attack time, as the client plays it, so the
    // server's hit lands where the client's weapon visually hits. clip/fraction come back for the sweep's log.
    public static double GemAttackContactDelay(Player player, int effect, double attackSeconds,
        out string? clip, out double fraction)
    {
        string ao = PlayerAnimatedObject(player);
        var weapon = AnimationWeaponProfileFor(player);
        // A transfigured gem (Id + AltX / AltY) swings its base gem's clip: Holy Sweep of Hammerfalls (SweepAltX) shares
        // Sweep's Animation row (173) and its sweep_maul, whose contact is 350 of 1375 ms; without it the hit fell back
        // to attack1's 0.69 and landed long after the swing (live 2026-11-09).
        if (SkillsFor(player).EffectId(effect) is { } effectId
            && (Animations.ActAttackContact(ao, weapon, effectId)
                ?? Animations.SkillAttackContact(ao, weapon, SkillClipName(effectId))
                ?? (TransfiguredBase(effectId) is { } baseId ? Animations.SkillAttackContact(ao, weapon, SkillClipName(baseId)) : null)) is { } found)
        {
            (clip, fraction) = (found.Name, found.Contact);
            return AttackTiming.ContactDelay(attackSeconds, found.Contact, 0);
        }
        clip = null;
        fraction = Animations.AttackContact(ao, weapon);
        return AttackTiming.ContactDelay(attackSeconds, fraction, 0);
    }

    // The rig clip a skill is named by: its GrantedEffects Id without separators ("GroundSlam" → "groundslam",
    // "Cleave" → "cleave"), which is how the rigs name groundslam_maul and cleave_maul.
    // A transfigured gem's base GrantedEffects Id ("SweepAltX" → "Sweep"), null for any other.
    public static string? TransfiguredBase(string effectId) =>
        effectId.Length > 4 && (effectId.EndsWith("AltX", StringComparison.Ordinal) || effectId.EndsWith("AltY", StringComparison.Ordinal))
            ? effectId[..^4] : null;

    public static string SkillClipName(string effectId) =>
        new([.. effectId.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    public static (double Gap, bool Keyframe) GemAttackStrikeGap(Player player, string? contactClip)
    {
        if (contactClip is not null)
        {
            string ao = PlayerAnimatedObject(player);
            var weapon = AnimationWeaponProfileFor(player);
            if (Animations.SkillAttackContactAt(ao, weapon, contactClip, 0) is { } first
                && Animations.SkillAttackContactAt(ao, weapon, contactClip, 1) is { } second && second.Contact > first.Contact)
                return (second.Contact - first.Contact, true);
        }
        return (0.5, false);
    }

    // PlayerActionCurrent's state half, without its action-token test: a gem melee swing keeps its hit when the player
    // only walks on (AreaSkillHit's holdsItsSwing), while a death, an area change, a retirement, a pause, a freeze or a
    // stun's hit recovery still ends it.
    public static bool PlayerStateAllowsAction(Player player)
    {
        return !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0 && !player.Paused
            && player.ElementalAilments.ActionFactor(AreaTime(player)) > 0
            && !player.HitRecovery.Active(AreaTime(player));
    }

    // The default attack's contact: its stance clip as the client plays it (DefaultAttackClip.ContactSeconds: a one-hand
    // sword's lands 0.56 s into a 0.645 s swing, not at the attack1 keyframe's 0.45). The walk-in compensation comes
    // from the actual approach result, rather than adding walk-in latency to a stationary swing; a lockstep client walks
    // up on the server's start as the estimate does (no lead to compensate), and the server paces its repeats, so no
    // early use cancels the hit.
    public static double DefaultAttackContactDelay(Player player, double attackSeconds,
        (int X, int Y) from, (int X, int Y) stop, double departedAt, double arrivedAt, ushort sequence)
    {
        string ao = PlayerAnimatedObject(player);
        double contact = Animations.DefaultAttackContactSeconds(ao, AnimationWeaponProfileFor(player), sequence, attackSeconds) / attackSeconds;
        bool approach = !player.Connection.LockstepClient && arrivedAt > departedAt && stop != from;
        return AttackTiming.ContactDelay(attackSeconds, contact, approach ? HitContactOffsetSeconds() : 0, early: !player.Connection.LockstepClient);
    }

    // The player's predictive walk-up retry timer (0x141e95400: Actor +0x278 = 0.05 s for Player;
    // 0x141e957f0 retries the pending walk-up in mode 1 when it expires). The action has no pursuit deadline.
    // A lockstep walk-up runs on its frames (StepWalkUp).
    const double SwingFollowSeconds = .05;

    // The projectile grid value a ranged attack's line to its target must hold, the action's precision for the walk-up and
    // the swing (0x141e95400 → MoveTo +0x528): 3 for the bow's and the wand's default attack, 1 for a one-hand sword's
    // and for a Move (live 2026-11-03, the client's searches). Attack gems' are taken to be the bow's.
    const int RangedPrecision = 3;

    static int AttackPrecision(Player player) =>
        OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true)) is not null ? RangedPrecision : 1;

    // The walk-up's own goal, as the client's action tests it before the swing: in reach, the monster's size (StopRange - 2,
    // its ObjectSize - 1) widening it, with the line to the monster's body on the projectile grid at the order's precision.
    // Target-life-dependent critical strike chance (Criticals6 full-life +% and Assassin low-life / not-low-life %_final).
    internal static int TargetStateCriticalChance(Player player, SpawnedMonster target, int chance,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats,
        bool spell, bool includeFullLifeIncrease, double? at = null, uint? targetId = null, bool melee = false,
        long extraIncreased = 0, bool secondary = false, Func<uint, long, int, int>? projectChance = null)
    {
        if (target.MaxLife == 0) return chance;
        double now = at ?? ProjectileWorldTime(player);
        bool attack = !spell && !secondary;
        if (AlwaysCritShockedTarget(target, playerStats, skillStats, now)
            && !CriticalProhibitedBy(playerStats, attack, skillStats))
            return 10_000;
        if (!TargetStateModifiers.HasAnyCriticalModifier(playerStats, skillStats, spell, attack && melee, includeFullLifeIncrease)
            && extraIncreased == 0 && MaimCriticalChanceMore(target, now) == 0)
            return chance;
        uint id = targetId ?? target.ObjectId;
        var state = TargetStateSnapshot.From(target, now, player, player.Id,
            blinded: Blinded(player, id, now),
            onConsecratedGround: id != 0 && EnemyOnConsecratedGround(player, id)) with { League = LeagueFor(player) };
        var context = new TargetStateContext(Spell: spell, Secondary: secondary, Melee: attack && melee);
        var effects = TargetStateModifiers.Evaluate(in state, context, playerStats, skillStats,
            includeFullLifeCritIncrease: includeFullLifeIncrease);
        if (extraIncreased != 0)
            effects = effects with { CritChanceIncreased = ActorScale.Saturate(ClampLong((Int128)effects.CritChanceIncreased + extraIncreased)) };
        if (effects.CritChanceIncreased == 0 && effects.BaseCritPermyriad == 0 && effects.CritChanceMoreFactor == 1.0)
            return chance;
        bool prohibited = CriticalProhibitedBy(playerStats, attack, skillStats);
        if (prohibited) return 0;
        if (effects.CritChanceIncreased == 0 && effects.BaseCritPermyriad == 0)
            return chance <= 0 ? chance
                : (int)Math.Clamp(Math.Round(chance * effects.CritChanceMoreFactor), 0, 10_000);
        if (projectChance is not null)
        {
            int projected = projectChance(id, effects.CritChanceIncreased, ActorScale.Saturate(effects.BaseCritPermyriad));
            return effects.CritChanceMoreFactor == 1.0 ? projected
                : (int)Math.Clamp(Math.Round(projected * effects.CritChanceMoreFactor), 0, 10_000);
        }
        if (chance <= 0 && effects.BaseCritPermyriad <= 0) return chance;
        return TargetStateModifiers.CriticalChance(chance,
            TargetStateBaseIncrease(player, playerStats, skillStats, attack, spell), in effects, prohibited);
    }

    static long TargetStateBaseIncrease(Player player, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int>? skillStats, bool attack, bool spell)
    {
        var weapons = WeaponProfileFor(player, activeSet: true);
        if (attack)
            return AttackBaseCriticalStrike.IncreasedSum(weapons,
                key => (long)playerStats.GetValueOrDefault(key) + (skillStats?.GetValueOrDefault(key) ?? 0));
        long Sum(uint key) => (long)playerStats.GetValueOrDefault(key) + (skillStats?.GetValueOrDefault(key) ?? 0);
        return (spell ? Sum(Stat.SpellCriticalStrikeChancePlusPct) : 0)
            + GlobalCriticalIncrease(weapons, playerStats.GetValueOrDefault)
            + (skillStats is null ? 0L : GlobalCriticalIncrease(weapons, skillStats.GetValueOrDefault));
    }

    static bool SwingInReach(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) target, double reach) =>
        player.Walk.InReachOf(from, target, (int)reach, m.StopRange - 2);

    // The walk-up's max range: the weapon's range less one, as the client's action gives its MoveTo (0x141e95400: max
    // range +0x168() − 1, min range +0x158() − 1, each from 1 when 0; tolerance +0x180, precision +0x170; live
    // 2026-11-03: max range 10 for the Rusted Sword's 11, 119 for a bow's 120), as a monster's chase walk-up takes it.
    // The swing's hit still tests the whole range (+ 2).
    static int WalkUpRange(SkillCatalog.Unarmed weapon) => Math.Max(weapon.Range, 1) - 1;

    // How far an attack used on a monster (targeted) or at a point acts, as its client class gives the walk-up its range
    // (ActionClasses.AttackDistance: Ground Slam's wave, a sweep's area, 120 for a sweep at a point); null for a class
    // without its own, which keeps the weapon's (MeleeSkillReach).
    static int? ClassAttackReach(Player player, int effect, IReadOnlyDictionary<uint, int> skillStats, AttackHand hand,
        bool targeted)
    {
        if (ActionClasses.OfEffect(effect)?.AttackDistance is not { } distance) return null;
        var area = SkillAreaStats(player, skillStats, effect);
        int Get(uint key) => area.GetValueOrDefault(key);
        double now = AreaTime(player);
        int radius = CleaveAttack(SkillsFor(player).EffectId(effect))
            ? CleaveRadius(player, effect, skillStats, player.Walk.Position(now), now)
            : SkillRadius(player, skillStats, spell: false, effect);
        return Math.Max(1, distance(new(Get, targeted, radius, hand == AttackHand.Off,
            extra => SkillArea.RadiusPercent(key => key == SkillArea.BaseIncreased ? Get(key) + extra : Get(key), spell: false))));
    }

    static int MeleeWeaponRangeBonus(SkillCatalog.Unarmed weapon, Func<uint, int> Val)
    {
        int bonus = Val(Stat.MeleeRangePlus) + Val(Stat.MeleeWeaponRangePlus);
        string cls = weapon.ItemClass ?? "";
        if (cls is "Staff" or "Warstaff") bonus += Val(Stat.MeleeRangePlusWithStaff);
        else if (cls is "One Hand Axe" or "Two Hand Axe") bonus += Val(Stat.MeleeRangePlusWithAxe);
        else if (cls is "One Hand Sword" or "Thrusting One Hand Sword" or "Two Hand Sword") bonus += Val(Stat.MeleeRangePlusWithSword);
        else if (cls is "One Hand Mace" or "Sceptre" or "Two Hand Mace") bonus += Val(Stat.MeleeRangePlusWithMace);
        else if (cls is "Dagger" or "Rune Dagger") bonus += Val(Stat.MeleeRangePlusWithDagger);
        else if (cls is "Claw") bonus += Val(Stat.MeleeRangePlusWithClaw);
        if (cls.StartsWith("Two Hand", StringComparison.Ordinal) || cls is "Staff" or "Warstaff")
            bonus += Val(Stat.MeleeRangePlusWithTwoHanded);
        else if (!string.IsNullOrEmpty(cls))
            bonus += Val(Stat.MeleeRangePlusWithOneHanded);
        return bonus;
    }

    // Effective melee swing reach in cells: weapon/unarmed base range plus character and skill melee strike range bonuses.
    public static int MeleeSkillReach(Player player, SkillCatalog.Unarmed weapon, int effect,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (!weapon.Melee) return weapon.Range;
        var ps = CharacterPlayerStats(player);
        int Val(uint k) => ps.GetValueOrDefault(k) + (skillStats?.GetValueOrDefault(k) ?? 0);
        int bonus = MeleeWeaponRangeBonus(weapon, Val);
        if (OffhandWeaponFor(player) is not null) bonus += Val(Stat.MeleeRangePlusWhileDualWielding);
        else if (ActiveOffHand(player)?.Type?.Class == "Shield") bonus += Val(Stat.MeleeRangePlusWhileWieldingShield);
        if (Val(Stat.MeleeRangePlusWhileAtLeast5EnemiesNearby) is int nearbyBonus and not 0)
        {
            bool nearby = HasAtLeastNearbyHostileEnemies(player, 5, Slayer.NearbyRadius);
            if (SkillDynamic.Tracker is not null)
                SkillDynamic.RecordBool(SkillDynamicKey.NearbyEnemies, nearby);
            if (nearby) bonus += nearbyBonus;
        }
        return Math.Max(1, weapon.Range + bonus);
    }

    static bool HasAtLeastNearbyHostileEnemies(Player player, int required, int radius)
    {
        if (required <= 0) return true;
        double now = AreaTime(player);
        var here = player.Walk.Position(now);
        int count = 0;
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (m is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false, NonTargetable: false }
                || MonsterAsleep(player, id)
                || player.Instance is not null && !MonsterShown(player, id))
                continue;
            if (Dist(m.Walk.Position(now), here) <= radius && ++count >= required)
                return true;
        }
        return false;
    }

    static double MeleeAreaSwingReach(Player player, SkillCatalog.Unarmed weapon, int effect,
        IReadOnlyDictionary<uint, int> skillStats, int swingReach, AttackHand hand)
    {
        double reach = swingReach + 2;
        if (!weapon.Melee || !SkillsFor(player).IsArea(effect) || SkillsFor(player).IsStrike(effect)) return reach;
        string? effectId = SkillsFor(player).EffectId(effect);
        int radius;
        if (CleaveAttack(effectId))
        {
            double now = AreaTime(player);
            radius = CleaveRadius(player, effect, skillStats, player.Walk.Position(now), now);
        }
        else radius = SkillRadius(player, skillStats, spell: false, effect);
        double areaReach = SkillsFor(player).ActionHash(effect) == GroundSlamWave.Action
            ? GroundSlamWave.Length(radius, skillStats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus))
            : IceCrashUse.Handles(effectId)
                ? SkillRadius(player, IceCrashUse.BaseRadius(IceCrashUse.Cadence(effectId) ? (hand == AttackHand.Off ? 1 : 0) : 2,
                    skillStats), skillStats, spell: false, effect) + swingReach
                : radius + swingReach;
        return Math.Max(reach, areaReach);
    }

    // A predictive client's walk-up to a monster for a swing at it, from where the estimate has the player at `now`. Swing:
    // the swing starts at once, when MoveTo finds its goal where the player stands (0x141e81c20 → 0x141e81950). A walk-up
    // with steps swings once it is over at a cell in reach. A lockstep client's is PlaceLockstepAttack's.
    public static ((int X, int Y) Here, (int X, int Y) Stop, double At, bool Swing) WalkUpToSwing(Player player,
        SpawnedMonster m, (int X, int Y) target, SkillCatalog.Unarmed weapon, double now, int precision)
    {
        int reach = WalkUpRange(weapon);
        var (here, stop, at) = player.Walk.Approach(target.X, target.Y, reach, now, tolerance: m.StopRange - 2, precision);
        return (here, stop, at, SwingInReach(player, m, here, target, reach) || at <= now && SwingInReach(player, m, stop, target, reach));
    }

    // Walks up to a monster until it is in reach, whenever it moves or bodies cut the way: the client's action keeps going
    // until then, whatever the first path said, and its tick paths it again. A walk-up that swings at once (WalkUpToSwing's
    // Swing) returns at once. A lockstep client's walk-up is the step pass's (LockstepAttackStart), and this only waits for
    // its decision. Returns where the swing is swung from, when the walk-up got there and when the swing began (on a
    // lockstep client both the start of the frame it began in); null when the walk-up failed or another action replaced it.
    public static async Task<((int X, int Y) Stop, double Arrive, double Begun)?> FollowMonsterToSwing(Player player,
        SpawnedMonster m, SkillCatalog.Unarmed weapon, Func<bool> current, Func<double, double, Task<bool>> until,
        (int X, int Y) stop, double arrive, bool swing, double now, int precision = 1, LockstepAttack? lockstep = null)
    {
        if (lockstep is not null)
        {
            // Woken by the step pass's decision, or every 16 ms to see whether another action took over.
            while (!lockstep.Decided.IsCompleted && current() && !player.Closed && !player.LeavingArea)
            {
                var woke = await Task.WhenAny(lockstep.Decided, AreaWait(PlayerUpdateRole.Player, 16));
                if (woke != lockstep.Decided) await woke;   // a stopped area's wait throws, as every AreaWait does
            }
            return lockstep.Decided.IsCompleted && await lockstep.Decided is { } decided ? (decided.From, decided.Start, decided.Start) : null;
        }
        int reach = WalkUpRange(weapon);
        if (swing) return (stop, arrive, now);
        while (true)
        {
            double next = arrive > now ? Math.Min(arrive, now + SwingFollowSeconds) : now + SwingFollowSeconds;
            if (!await until(next, now) || !current()) return null;
            using (ProjectileMutation(player))
            {
                now = ProjectileWorldTime(player);
                if (!current()) return null;
                var target = m.Walk.Position(now);
                bool done = m.Life == 0;
                if (now >= arrive && (done || SwingInReach(player, m, stop, target, reach))) return (stop, arrive, now);
                if (done) continue;
                (_, stop, arrive, swing) = WalkUpToSwing(player, m, target, weapon, now, precision);
                if (swing) return (stop, arrive, now);
            }
        }
    }

    // An attack gem used at the ground out of the weapon's reach (an attack-move): the client's action walks up to the
    // weapon's range less one of the aim and swings there by itself, with no word to the server (07 §5: an aim 17 cells
    // off with range 10 walked 8 and 5 cells, then swung, near a monster and on empty ground). Without this the server
    // only walked, and that swing hit nothing. On the estimate's arrival, if no other action replaced the walk, the server
    // swings at the aim as CastOn does after its walk-up: it pays, echoes the swing from where it stands and runs the skill.
    public static async Task SwingAtGroundOnArrival(Player player,
        InstanceProtocol.UseSkillAtLocation use, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        int action, double arrive, (int Range, int Tolerance)? projectileGoal = null)
    {
        try
        {
            while (true)
            {
                if (player.Closed || player.LeavingArea || !PlayerActionCurrent(player, action)) return;
                if (!player.Paused && AreaTime(player) >= arrive) break;
                await AreaDelay(player, 0.016);
            }
            if (!AttackReady(player, use.SkillId, gem.Effect, gem.Level, out _, use.Slot)) return;
            (int X, int Y) aim = (use.X, use.Y);
            (int X, int Y) stop = default;
            bool ReachedAim()
            {
                stop = player.Walk.Position(ProjectileWorldTime(player));
                if (projectileGoal is { } goal) return player.Walk.InReachOf(stop, aim, goal.Range, goal.Tolerance);
                var hand = AttackHandFor(player, use.SkillId, use.Slot);
                var weapon = HandWeapon(player, hand);
                var stats = SupportedSkill(player, use.SkillId).Stats;
                double reach = Math.Max(MeleeAreaSwingReach(player, weapon, gem.Effect, stats,
                    HandMeleeSkillReach(player, gem.Effect, hand, use.Slot, stats, weapon), hand),
                    ClassAttackReach(player, gem.Effect, stats, hand, targeted: false) ?? 0);
                return !GroundAttackWalks(stop, aim, reach);
            }
            // A blocked or cancelled approach can end short of the aim. Only pay and release from an admissible cell.
            if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect, CooldownForSkill(player, use.SkillId), false,
                () => { }, out var cooldownUse, actionToken: action, admit: ReachedAim))
                return;
            bool projectileRuntime = UsesProjectileRuntime(gem.Effect);
            if (projectileRuntime) _ = CastGemSkillWithAdmission(player, null, use.SkillId, stop, aim,
                sequence: use.Slot, actionToken: action, cooldownUse: cooldownUse, flags: use.Flags);
            bool acknowledged = false;
            await SendWorldRecords(player, player.Id, () => [InstanceProtocol.ActionStarted(player.Id, stop.X, stop.Y,
                aim.X, aim.Y, use.SkillId, use.Slot, use.Flags), InstanceProtocol.ActionEnded(player.Id)],
                $"0x01ab player skill 0x{use.SkillId:x4} {gem.Name} at ({aim.X}, {aim.Y}) from ({stop.X}, {stop.Y}) after its walk-up (t={AreaTime(player):0.000})",
                still: () => acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                    () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action)));
            if (acknowledged) await SendNativeCooldownRefresh(player);
            if (!projectileRuntime && acknowledged) _ = CastGemSkillWithAdmission(player, null, use.SkillId, stop, aim,
                sequence: use.Slot, actionToken: action, cooldownUse: cooldownUse, flags: use.Flags);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    // The player uses a skill on a monster (C→S 0x24, e.g. the default attack on a left click). The client walks into range
    // first, so the server walks its estimate too (WalkUpToSwing, reach = the weapon's MaxAttackDistance in cells less one,
    // centre to centre) and only then starts the swing: it echoes the action aimed at the monster (0x1ab, flags | 0x80 +
    // target id) and, at the contact point (AttackContactDelay: the attack animation's contact keyframe), lowers the monster's life (0x1b1) by the unarmed damage
    // (Characters.dat MinDamage..MaxDamage raised by the increased melee physical damage stats). Any later action (a move, another click) cancels both.
    // One attack per attack time (WeaponSpeed ms scaled by the player's attack speed stats, a quarter early allowed for
    // jitter); earlier repeats of 0x24 are ignored. At 0 the client's Life component runs its death; the corpse stays.
    public static async Task Attack(Player player,
        InstanceTransfer.UseSkillOnObject use, SpawnedMonster m, double requestedAt)
    {
        if (m.OwnerId is not null || m.NonTargetable) return;
        using var _scope = EnterSkillDamageSource(player, use.SkillId);
        int projectileEpoch;
        projectileEpoch = player.ProjectileEpoch;
        // Dual wielding: this use's hand (AttackHands, from the client's sequence) gives its weapon, time and hit.
        var hand = DefaultAttackHand(player, use.Sequence);
        var weapon = HandWeapon(player, hand);
        var weaponTriggers = CaptureWeaponHitTriggers(player, use.SkillId, hand, weapon);
        var weaponContactSource = SkeletonWeaponContactSource(player, hand, weapon.LocalSources);
        string handNote = HandNote(player, hand);
        string? ordinaryProjectile = OrdinaryRangedAttack.ProjectileId(WeaponProfileFor(player, activeSet: true));
        bool ranged = ordinaryProjectile is not null;
        bool shootInPlace = ranged && (use.Flags & 1) != 0;
        if (ranged) weapon = weapon with { Range = OrdinaryRangedApproachRange(player, weapon) };
        else if (weapon.Melee) weapon = weapon with { Range = MeleeSkillReach(player, weapon, effect: -1) };
        int precision = ranged ? RangedPrecision : 1;
        double now = AreaTime(player), duration;
        duration = Math.Max(TickSeconds,
            DefaultAttackSeconds(player, hand, CharacterPlayerStats(player)) / PlayerActionFactor(player));
        // The client sends one 0x24 per swing while the button is held; jitter makes the next one arrive a little before a
        // full attack time, so accept it up to a quarter of an attack early.
        if ((ranged && player.Paused) || !AttackReadyAt(player, now, player.NextAttackAt, duration))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 skill 0x{use.SkillId:x4} seq 0x{use.Sequence:x4} ignored: {player.NextAttackAt - now:0.000} s before the next attack");
            return;
        }
        int action;
        (int X, int Y) target, here, stop;
        double arrive;
        bool atOnce;
        double departedAt;
        using (ProjectileMutation(player))
        {
            now = ProjectileWorldTime(player);
            departedAt = now;
            if (player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0
                || PlayerActionBlocked(player, requestedAt, now)) return;
            action = BumpPlayerAction(player);
            target = m.Walk.Position(now);
            // A lockstep client's walk-up is placed where its 0x1ab goes out (LockstepAttackStart).
            if (player.Connection.LockstepClient) (here, stop, arrive, atOnce) = (player.Walk.Position(now), player.Walk.Position(now), now, false);
            else if (shootInPlace)
            {
                here = stop = player.Walk.Position(now);
                player.Walk.Cancel(now);
                arrive = now;
                atOnce = true;
            }
            else (here, stop, arrive, atOnce) = WalkUpToSwing(player, m, target, weapon, now, precision);
        }
        // "no path": no cell in reach with the line to the monster was found (nor the line from here at precision 1), so the
        // estimate stands; the swing then waits for the monster to come into reach (FollowMonsterToSwing) or is called off.
        string walkUp = arrive <= now && !atOnce ? " (no path)" : "";
        if (!player.Connection.LockstepClient)
            Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 skill 0x{use.SkillId:x4} seq 0x{use.Sequence:x4} on 0x{use.TargetId:x}: player ({here.X}, {here.Y}), " +
                $"monster ({target.X}, {target.Y}), distance {Dist(here, target):0.0}; swing from ({stop.X}, {stop.Y}) in {arrive - now:0.00} s{walkUp}, attack time {duration:0.000} s");
        // A lockstep client's action starts now and walks up by itself (Lockstep.cs); the swing below then says nothing.
        var lockstep = await LockstepAttackStart(player, use, m, weapon, precision, action, "attack");
        bool started = lockstep is not null;
        bool Current() => player.ActionCount == action && (!ranged || OrdinaryRangedReleaseCurrent(player, action, projectileEpoch));
        async Task<bool> Until(double at, double from)
        {
            if (ranged) return await WaitProjectileTime(player, at, projectileEpoch);
            await AreaDelay(player, at - from);
            return true;
        }
        if (await FollowMonsterToSwing(player, m, weapon, Current, Until, stop, arrive, atOnce, now, precision, lockstep) is not { } swing)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{use.TargetId:x} cancelled before the swing");
            player.Connection.Performance.Count("use cancelled before the swing");
            LockstepAttackOver(player, action);
            return;
        }
        (stop, arrive, double begun) = swing;
        now = AreaTime(player);
        // A lockstep client's swing began at the start of its goal frame (LockstepAttackSwings), tested against the monster's
        // cell then; the hit and the next attack count from there.
        if (!started) begun = now;
        SkillCriticalRoll criticalRoll;
        bool inReach;
        target = m.Walk.Position(begun);
        // The swing holds a lockstep player from when it began until the client lets a Move cut it short
        // (LockstepAttackSwings); the next attack waits the attack time (NextAttackAt). On a lockstep client the
        // next attack, the hit and the release take the attack time the swing began with, as the hold does.
        if (started) duration = LockstepAttackSeconds(player, use.SkillId, use.Sequence);
        player.NextAttackAt = AttackTiming.After(begun, player.NextAttackAt, duration);
        criticalRoll = CaptureSkillCriticalRoll(player, SkillCatalog.FirstSkillId);
        inReach = shootInPlace || ((!weapon.Melee || ranged || MonsterFlight.IsMeleeReachable(m)) && SwingInReach(player, m, stop, target, weapon.Range + 2));
        LockstepAttackOver(player, action);
        if (!inReach)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{use.TargetId:x} out of reach: {Dist(stop, target):0.0} > {weapon.Range}");
            return;
        }
        using (ProjectileMutation(player))
            if (Current() && !m.Dead && player.Area.Monsters.GetValueOrDefault(use.TargetId) == m)
                TriggerGhostCannonsOnAttackLocked(player, hand, weapon, null, target, begun);
        bool cryExerted;
        using var celestialAttack = PlayerActionCurrent(player, action) ? BeginCelestialAttack(player, use.SkillId) : null;
        var distiller = await ConsumeMasterDistillerAsync(player, channelled: false,
            still: () => PlayerActionCurrent(player, action), attack: true);
        criticalRoll.Forced |= ConsumeLashOfRetributionCritLocked(player, begun);
        RecordUsedSkillLocked(player, begun);
        player.RecentEvents.Record("attacked", begun);
        RecordFanaticismAttack(player, begun);
        bool eligibleWarcry = weapon.Melee && !ranged && !ConsumeAmbush(player, weapon, criticalRoll);
        var warcries = eligibleWarcry ? CryOf(player) : null;
        bool consumeWarcry = eligibleWarcry && !ExertedAttackKeepsCountLocked(player);
        cryExerted = warcries is not null && IntimidatingCryExerts(player) > 0;
        if (warcries is not null) CaptureCorruptingCryExertion(warcries, criticalRoll, strike: true, slam: false);
        if (cryExerted && consumeWarcry) warcries!.Exerts--;
        var warcryTriggers = warcries is null ? null : ConsumeMeleeWarcryTriggers(warcries, criticalRoll, consumeWarcry);
        int ancestralTargets = warcries is null ? 0 : ConsumeAncestralCry(warcries, consumeWarcry);
        int? defaultRallying = warcries is null ? null : ConsumeRallyingCry(warcries, consumeWarcry);
        if (eligibleWarcry) SyncExertedAttackBuffsLocked(player);
        int defaultOtherWarcries = (ancestralTargets > 0 ? 1 : 0) + (warcryTriggers?.Count ?? 0);
        int defaultTotalWarcries = (cryExerted ? 1 : 0) + defaultOtherWarcries + (defaultRallying.HasValue ? 1 : 0);
        ExertedAttackSelfHitLocked(player, defaultTotalWarcries, begun);
        PhaseRunOnSkillUse(player, use.SkillId, duration);
        WitheringStepOnSkillUse(player, use.SkillId);
        SpiritBurstOnSkillUse(player, target, begun);
        TriggerCraftedWeaponSpells(player, target, begun);
        TriggerStormCascade(player, target);
        if (ranged && weapon.Bow) TriggerItemBowAttacksLocked(player, use.SkillId, -1, target, begun);
        TriggerVoidGazeOnSkillUse(player, target, begun);
        // As GGG does for every action but Move: the client counts unanswered actions and would ask for a resync.
        byte[][] actionRecords = [InstanceProtocol.ActionStarted(player.Id, stop.X, stop.Y, target.X, target.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), InstanceProtocol.ActionEnded(player.Id)];
        string actionLog = $"0x01ab player skill 0x{use.SkillId:x4} on monster 0x{use.TargetId:x} ({m.Label}, life {m.Life}/{m.MaxLife}), attack time {duration:0.000} s{handNote}";
        if (ordinaryProjectile is { } projectileId)
        {
            // The runtime schedules the release first, anchored to this acceptance (a lockstep client's to its swing's
            // start, as the melee hit is); the echo follows through the gate.
            await LaunchOrdinaryRanged(player, target, duration, action, projectileEpoch, projectileId, use.Sequence,
                criticalRoll, swingAt: started ? begun : null, distiller: distiller);
            if (!started && !await SendOrdinaryRangedAction(player, actionRecords, actionLog, action, projectileEpoch)) return;
        }
        else if (!started) await SendWorldRecords(player, player.Id, () => actionRecords, actionLog, still: () => PlayerActionCurrent(player, action));
        if (m.Life == 0) return;
        // A ranged target is an aim, not a reserved hit: the released arrow/bolt owns collision and damage.
        if (ranged) return;
        // A Strike's spirit strikes and previous-location strike are chosen as the swing starts, as the client chooses them
        // (StrikeTargets): the default attack is a Strike.
        int attackEffect = SkillEffectId(player, SkillCatalog.FirstSkillId) is { } attackId ? SkillsFor(player).EffectRow(attackId) : -1;
        var ownPenetration = attackEffect >= 0
            ? SkillsFor(player).EffectStats(attackEffect, 1).ToDictionary(kv => kv.Item1, kv => kv.Item2) : null;
        if (distiller.Any)
        {
            ownPenetration ??= new Dictionary<uint, int>();
            AddMasterDistillerStats(ownPenetration, distiller);
        }
        List<uint> spirit;
        ((int X, int Y) Player, (int X, int Y) Centre)? echo;
        byte[]? memoryBuff;
        using (ProjectileMutation(player))
            (spirit, echo, memoryBuff) = StrikeExtrasLocked(player, use.SkillId, attackEffect, ownPenetration ?? new Dictionary<uint, int>(), stop, target,
                use.Sequence, use.TargetId, ProjectileWorldTime(player), exertedTargets: ancestralTargets, meleeOnly: weapon.Melee && !ranged);
        if (memoryBuff is not null)
            await SendWorldRecord(player, player.Id, memoryBuff, $"0x01c1 player buff skill_location_memory for skill 0x{use.SkillId:x4}");
        // The hit lands at the attack animation's contact keyframe (data/animation-contacts.json), not a fixed half: the
        // client stretches the clip to the attack time, so the blood and the weapon impact sound line up with the swing.
        double contact = DefaultAttackContactDelay(player, duration, here, stop, departedAt, arrive, use.Sequence);
        await AreaDelay(player, started ? Math.Max(0, begun + contact - AreaTime(player)) : contact);
        await WhilePaused(player);
        // A swing breaks the breakables it reaches, as a click or a chest-opening warcry does (GameEvents.BreakablesHit).
        await GameEvents.RunBreakablesHit(player, target, 2);
        // One use, one Fortification, one Rage gain and one once-per-use charge roll, whichever of its hits lands first.
        bool fortified = false, raged = false, primaryCharged = false;
        var splashOrigins = weapon.Melee ? new List<(uint SourceId, (int X, int Y) At)>(1) : null;
        // Waited for once every target of the swing is hit: a busy or failing flask bar holds up none of them.
        List<Task>? critFlasks = null;
        bool unwinding = false;
        try
        {
            if (!await HitTarget(use.TargetId, m, target)) return;
            List<(uint Id, SpawnedMonster M, (int X, int Y) At)> extras;
            double now2 = AreaTime(player);
            extras = [.. spirit.Where(id => player.Area.Monsters.TryGetValue(id, out var s) && !s.Dead && s.Life > 0
                    && !s.NonTargetable && (!weapon.Melee || ranged || MonsterFlight.IsMeleeReachable(s)))
                .Select(id => (id, player.Area.Monsters[id], player.Area.Monsters[id].Walk.Position(now2)))];
            // The previous location's strike: the monster nearest it within the weapon's reach (a single-target hit, as the
            // default attack's own).
            if (echo?.Centre is { } echoAt && player.Area.MonstersNear(echoAt, weapon.Range).Where(e => e.Key != use.TargetId && !spirit.Contains(e.Key) && e.Value.Hostile
                    && (!weapon.Melee || ranged || MonsterFlight.IsMeleeReachable(e.Value))
                    && !e.Value.Dead && e.Value.Life > 0 && Dist(e.Value.Walk.Position(now2), echoAt) <= weapon.Range + LivingCollision.Size(e.Value))
                .OrderBy(e => Dist(e.Value.Walk.Position(now2), echoAt)).Select(e => (e.Key, e.Value)).FirstOrDefault() is (var echoId, { } echoed))
                extras.Add((echoId, echoed, echoed.Walk.Position(now2)));
            foreach (var (extraId, extra, at) in extras)
                if (!await HitTarget(extraId, extra, at)) return;
            if (weapon.Melee && splashOrigins is { Count: > 0 })
            {
                var merged = SkillAreaStats(player, ownPenetration ?? new Dictionary<uint, int>(), attackEffect);
                if (MeleeSplash.Settings(key => merged.GetValueOrDefault(key)) is { } splash)
                {
                    double splashNow = AreaTime(player);
                    var splashTargets = new List<(uint Id, SpawnedMonster M, (int X, int Y) At)>();
                    foreach (var (sourceId, splashAt) in splashOrigins)
                        foreach (var (sid, sm) in player.Area.MonstersNear(splashAt, splash.Radius + 10))
                            if (sid != sourceId && sm.Hostile && !sm.Dead && sm.Life > 0 && sm.OwnerId is null && !sm.WorldHidden
                                && !sm.NonTargetable && MonsterFlight.IsMeleeReachable(sm) && sm.Walk.Position(splashNow) is var smAt
                                && MeleeSplash.InRange(splash.Radius, Dist(smAt, splashAt), LivingCollision.Size(sm))
                                && MeleeArcSight(player, splashAt, smAt))
                                splashTargets.Add((sid, sm, smAt));
                    foreach (var (sid, sm, smAt) in splashTargets)
                        if (!await HitTarget(sid, sm, smAt, splash.More, isSplash: true)) return;
                }
            }
        }
        catch
        {
            unwinding = true;
            throw;
        }
        finally
        {
            await AwaitCritFlasksAsync(critFlasks, unwinding);
        }

        // One hit of this swing on one monster: accuracy, block, impale, crit and on-hit as the target's own. False when a
        // later action replaced the swing.
        async Task<bool> HitTarget(uint targetId, SpawnedMonster m, (int X, int Y) target,
            double splashDamageMore = 1, bool isSplash = false)
        {
            uint life = 0;
            bool stageStarts = false;
            // Existing impales trigger one separate reflected hit and consume one remaining hit each. The actual
            // direct physical roll may then store a new instance; it never consumes that new instance itself.
            double stored = 0, impaleStored = 0;
            int impaleStacks = 0, damage = 0;
            byte hitCode = 0;
            bool impaled = false, critical = false, evaded = false, blockedHit = false;
            string? resistance = null;
            List<byte[]>? ignited = null, bled = null;
            string igniteLog = "", bleedLog = "";
            StunHit stun = default;
            StunHit? blockedStun = null;
            SpawnedMonster.NativeKnockback? nativeKnockback = null;
            using (ProjectileMutation(player))
            {
                if (m.Dead || m.Life == 0 || m.NonTargetable || player.Area.Monsters.GetValueOrDefault(targetId) != m
                    || (weapon.Melee && !ranged && !MonsterFlight.IsMeleeReachable(m))
                    || BanditChoices.IsProtectedLeader(player, m)) return true;
                if (!PlayerActionCurrent(player, action) || player.Paused)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{targetId:x} cancelled by a later action");
                    return false;
                }
                // A message-level scope can predate the swing; contact reads a fresh caller snapshot.
                using var contactStats = new PlayerStatScope(player, fresh: true);
                // Settle Rage at accepted contact before this hit's gain. It is a final multiplier on the attack packet,
                // never on an existing impale bonus or on generic damage/DoT.
                var playerStats = CharacterPlayerStats(player);
                long defaultExertedAccuracy = ExertedAttackAccuracyIncrease(defaultTotalWarcries, playerStats, ownPenetration);
                var accuracy = AttackAccuracyProfile.From(player.Pools, playerStats, Stats, ownPenetration, weapon.LocalSources)
                    with { Rating = HandAccuracy(player, hand, playerStats, defaultExertedAccuracy) };
                long defaultExertedIncreased = ExertedAttackIncreasedDamage(playerStats, ownPenetration, defaultTotalWarcries,
                    ancestralExerted: ancestralTargets > 0);
                int celestialCold = CelestialAttackCold(player, use.SkillId);
                var defaultDamageStats = defaultExertedIncreased == 0 && distiller.PhysicalAsChaosPct == 0
                    && celestialCold == 0 && distiller.AilmentDotMultiplierPlus == 0 ? playerStats
                    : WithDefaultAttackDamageBonuses(playerStats, defaultExertedIncreased, distiller.PhysicalAsChaosPct,
                        celestialCold, distiller.AilmentDotMultiplierPlus);
                IEnumerable<(uint, int)> conversionStats = ownPenetration is null ? [] :
                    ownPenetration.Select(pair => (pair.Key, pair.Value));
                var conversion = SupportedAttackDamage.WithWeaponGains(
                    DamageStats.Conversion(defaultDamageStats, conversionStats, Stats, attack: true), weapon,
                    key => defaultDamageStats.GetValueOrDefault(key));
                if (conversion.HasRandomElementGain)
                    conversion = conversion.ResolveRandomElement(AreaRng(player));
                var prehit = DefaultMeleePrehitProfileLocked(player, targetId, m, defaultDamageStats, weapon, conversion,
                    ownPenetration, ProjectileWorldTime(player), accuracy.Rating);
                if (prehit is null)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{targetId:x} cancelled: the target is no longer " +
                        "the registered living hostile monster");
                    return true;
                }
                double exertedMore = ExertedAttackMore(ownPenetration, cryExerted,
                    defaultOtherWarcries, defaultRallying, playerStats, ambush: criticalRoll.AmbushExerted);
                if (exertedMore != 1)
                    prehit = prehit with
                    {
                        Ignite = RepeatAilment(prehit.Ignite, exertedMore),
                        Bleed = RepeatAilment(prehit.Bleed, exertedMore),
                        Poison = RepeatAilment(prehit.Poison, exertedMore)
                    };
                if (InfernalIgniteMore(warcryTriggers, playerStats) is var igniteMore && igniteMore != 1)
                    prehit = prehit with { Ignite = RepeatAilment(prehit.Ignite, igniteMore) };
                double contactAt = AreaTime(player);
                if (m.Effects.BaseCannotBeDamaged
                    || MapPlayerRadiusBlocksDamage(player, m, ProjectileWorldTime(player))
                    || MapEssences.ProximityShieldBlocksLocked(player, m, null)
                    || MonsterProximityShieldBlocksLocked(player, m, null))
                    return true;
                var effectiveAccuracy = AccuracyAgainst(player, targetId, contactAt,
                    WithSwordMeleeAccuracy(player, accuracy, playerStats, weapon.Melee));
                int hitChance = AttackHitChanceAt(player, targetId, m, contactAt, effectiveAccuracy, playerStats);
                if (!effectiveAccuracy.CannotBeEvaded && !m.AttackEvasion.Hits(hitChance, contactAt, player.AttackAccuracyRandom))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{targetId:x} evaded ({hitChance}% chance to hit)");
                    evaded = true;
                    goto ContactResolved;
                }
                bool monsterBlocked = MonsterBlocks(m, AreaRng(player), spell: false, now: contactAt, skill: ownPenetration, attacker: playerStats, playerId: player.Id, weapon: weapon);
                if (monsterBlocked)
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{targetId:x} ({m.Label}) blocked");
                    QueueMonsterTempestShieldLocked(player, m, AreaTime(player));
                    blockedHit = true;
                    if (MonsterBlockedDamagePct(m) == 0 && !HitReaction.CanStun(m, contactAt, blocked: true)) goto ContactResolved;
                }
                var pen = Penetration.Of(playerStats, Stats, attack: true, ownPenetration, weapon.LocalSources);
                var resistanceMods = HitResistMods(playerStats, ownPenetration, weapon.LocalSources);
                var hit = prehit.Hit;
                if (weapon.Melee)
                    hit = WithMeleeProximityLocked(player, playerStats, ownPenetration, m, hit, contactAt);
                var hitRolls = HitRollsFor(playerStats);
                var damageRoll = WithExertedAttackRollModifiers(hitRolls.WithoutDamageScaling(), cryExerted,
                    defaultTotalWarcries, playerStats, ownPenetration, criticalRoll.AmbushExerted).ForWeapon(weapon.LocalSources).Against(m, contactAt);
                damageRoll = WithAilmentDoubleDamage(damageRoll, player.Id, m, contactAt, playerStats);
                // Mace Mastery: "chance to deal Double Damage with Attacks if Attack Time is longer than 1 second".
                int longAttackDouble = playerStats.GetValueOrDefault(Stat.ChanceToDealDoubleAttackDamagePctIfAttackTimeLongerThan1Second);
                if (longAttackDouble > 0 && DefaultAttackSeconds(player, hand, playerStats) > 1.0)
                    damageRoll = damageRoll with
                    {
                        DoubleDamageChance = ActorScale.Saturate((long)damageRoll.DoubleDamageChance + longAttackDouble),
                    };
                long criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, ownPenetration);
                var ownRolled = GameEvents.WithOutgoingDamage(player, playerStats, m,
                    damageRoll.RollBeforeCritical(hit, AreaRng(player), criticalDoubleDamage, out var lightningLuck));
                var hallowingFlame = AddHallowingFlameDamageLocked(player, m, ref ownRolled, contactAt);
                int defaultExertedBaseCrit = ActorScale.Saturate((long)ExertedAttackBonusCritPermyriad(defaultTotalWarcries, playerStats, ownPenetration)
                    + criticalRoll.AmbushBaseCrit);
                int defaultCritChance = TargetStateCriticalChance(player, m, CriticalChanceOn(player, targetId,
                    HandAttackCriticalChance(player, hand, playerStats, defaultExertedBaseCrit, extraIncreasedCrit: distiller.CriticalChancePct),
                    AttackCriticalChanceVsBlinded(player, playerStats, release: false, hand, defaultExertedBaseCrit, extraIncreasedCrit: distiller.CriticalChancePct),
                    AttackCriticalChanceVsGround(player, playerStats, release: false, hand, defaultExertedBaseCrit, extraIncreasedCrit: distiller.CriticalChancePct),
                    applyTargetStateFactors: false),
                    playerStats, ownPenetration, spell: false, includeFullLifeIncrease: true, at: contactAt, targetId: targetId, melee: weapon.Melee);
                critical = CanCritTarget(m, playerStats, contactAt)
                    && RollCriticalStrike(player, WeaponCriticalChanceOverride(defaultCritChance, weapon.LocalSources),
                        ownPenetration, skillRoll: criticalRoll)
                    && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
                ownRolled = damageRoll.CompleteCriticalMultiplier(ownRolled, AreaRng(player), critical, criticalDoubleDamage, lightningLuck);
                ownRolled = HitRollModifiers.ApplyStrikeDamage(ownRolled, critical, playerStats);
                double partyScale = m.Hostile ? PartyOutgoingDamageFactor(player) : 1;
                if (partyScale < 1) ownRolled = ownRolled.Scale(partyScale);
                if (exertedMore != 1) ownRolled = ownRolled.Scale(exertedMore);
                var equipped = WeaponProfileFor(player, activeSet: true);
                var selected = AttackWeaponProfile(equipped, weapon);
                long familyMultiplier = selected == equipped ? 0
                    : AttackFamilyCriticalMultiplier(selected, playerStats.GetValueOrDefault)
                        - AttackFamilyCriticalMultiplier(equipped, playerStats.GetValueOrDefault);
                long weaponMultiplier = AttackCriticalMultiplier(player, playerStats) + familyMultiplier
                    + ClawDaggerCriticalBonus(weapon, playerStats, ownPenetration) + criticalRoll.AmbushCritMultiplier
                    + JewelRound5HandCriticalMultiplierBonus(playerStats, hand)
                    + (weapon.Melee
                        && playerStats.GetValueOrDefault(Stat.MeleeCriticalStrikeMultiplierPlusWhileWieldingShield) is int shieldMeleeCrit and not 0
                        && WeaponProfileFor(player, activeSet: true).Shield
                        ? shieldMeleeCrit : 0);
                double at = ProjectileWorldTime(player);
                int sourceCriticalMultiplier = CriticalMultiplierWithWeapon(
                    CriticalHitMultiplier(weaponMultiplier, playerStats, ownPenetration), m, weapon.LocalSources);
                int criticalMultiplier = CriticalMultiplierOn(m, sourceCriticalMultiplier, at, playerStats, ownPenetration, player, weapon.LocalSources);
                int witheredElemental = WitheredElementalHitTaken(m, player.Id, at, playerStats);
                int overwhelmPhys = TargetStateModifiers.OverwhelmPhysicalPct(playerStats, ownPenetration, weapon.LocalSources, attack: true);
                bool cannotSuppress = TargetStateModifiers.CannotSuppressSpell(m, at, player.Id, playerStats, ownPenetration);
                (damage, resistance, var mitigated, var takenRules) = ResolveMonsterHit(m, ownRolled, critical, attack: true, at, resistanceMods,
                    PenetrationAgainst(player, targetId, at, pen),
                    OffHandInvertsElementalResistance(hand, playerStats) || damageRoll.InvertsResistance(AreaRng(player)),
                    AreaRng(player), additionalElementalTakenPct: witheredElemental,
                    overwhelmPhysicalReduction: overwhelmPhys, cannotSuppress: cannotSuppress);
                if (!monsterBlocked && (damage > 0 || m.Impale.Stacks > 0) && AvoidsMonsterHit(m)) return true;
                if (!monsterBlocked && !isSplash) splashOrigins?.Add((targetId, m.Walk.Position(contactAt)));
                if (!monsterBlocked && hallowingFlame is not null) ConsumeHallowingFlameLocked(player, m, hallowingFlame, contactAt);
                if (!monsterBlocked && m.Hostile && !m.Invulnerable)
                {
                    QueueMonsterThornsLocked(player, m, contactAt);
                    ApplyCorruptingRetaliationLocked(player, m, contactAt);
                }
                hitCode = HitCode(mitigated);
                if (critical) damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
                if (splashDamageMore != 1) damage = (int)Math.Floor(damage * Math.Max(0, splashDamageMore));
                if (monsterBlocked)
                {
                    blockedStun = OwnerStun(player, m, damage, mitigated, weapon.Melee, spell: false, critical, playerStats, ownPenetration,
                        localStunReduction: weapon.LocalSources?.GetValueOrDefault(
                            Stat.LocalStunThresholdReductionPlusPct) ?? 0,
                        weaponClass: weapon.ItemClass ?? "") with { Blocked = true };
                    if (MonsterBlockedDamagePct(m) is > 0 and var blockedPct)
                        ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage,
                            MonsterHitChaosDamage(m, mitigated, false, at, damage, takenRules), at,
                            cannotKill: Cull.Of(playerStats, ownPenetration, critical, false)
                                .WithWeapon(weapon.LocalSources).PreventsKill(m, at),
                            meleeKill: weapon.Melee, partyScaled: true,
                            onAccepted: hallowingFlame is null ? null
                                : () => ConsumeHallowingFlameLocked(player, m, hallowingFlame, contactAt));
                }
                else
                {
                int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: false, at, damage, takenRules);
                var defaultTaken = MonsterTakenComponents(m, mitigated, spell: false, at, takenRules);
                int directDamage = damage;
                double arcticPreview = MonsterArcticArmourFactor(m, contactAt);
                LeechOnHitTargetLocked(player, m,
                    arcticPreview == 1 ? defaultTaken : defaultTaken.Scale(arcticPreview),
                    arcticPreview == 1 ? damage : (int)(damage * arcticPreview),
                    Game.WithExertedAttackLeech(
                        MasteryMechanics.WithClawHandGain(
                            HitLeechSources(playerStats, true, ownPenetration, weapon.LocalSources, weapon.Melee),
                            playerStats, weapon, hand == AttackHand.Off),
                        defaultTotalWarcries, playerStats, ownPenetration,
                        ambush: criticalRoll.AmbushExerted),
                    targetId, critical);
                bool impaledBeforeBowHit = weapon.Bow && m.Impale.LiveStacks(at) > 0;
                var ailmentsBeforeHit = (Bleeding: m.Bleeds.Burning || m.Bleeds.IgnitedAt(at), Frozen: m.Ailments.FrozenAtDeath(at));
                (damage, stored, impaled) = WithImpaleHitLocked(player, m, damage, ownRolled, critical,
                    ActorScale.Saturate((long)sourceCriticalMultiplier + ImpaleCriticalBonus(m, playerStats, ownPenetration, at, player)),
                    WeaponImpaleRules(playerStats, Stats, attack: true, ownPenetration, weapon, critical, melee: weapon.Melee), splashDamageMore);
                if (impaled) player.RecentEvents.Record("impaled", at);
                impaleStacks = m.Impale.Stacks;
                impaleStored = m.Impale.Bonus;
                int impaleDamage = damage - directDamage;
                double armourFactor = MonsterArcticArmourHit(player.Area, m, damage, contactAt);
                if (armourFactor != 1)
                {
                    damage = (int)(damage * armourFactor);
                    chaosDamage = (int)(chaosDamage * armourFactor);
                    directDamage = (int)(directDamage * armourFactor);
                    defaultTaken = defaultTaken.Scale(armourFactor);
                    impaleDamage = Math.Max(0, damage - directDamage);
                }
                var fortificationDamage = RawFortificationDamage(ownRolled, critical, criticalMultiplier);
                var fortifySkill = WithStrikeFortifySkillStat(playerStats, ownPenetration, weapon.Melee);
                int overlordFortifyMs = ClusterNotableMechanics.OverlordFortifyMs(playerStats, weapon.ItemClass);
                bool fortifiedThisHit = !fortified && (fortified = FortificationOnHitLocked(player, m, fortificationDamage,
                    weapon.Melee, playerStats, fortifySkill, random: null, movement: false, extraFortifyMs: overlordFortifyMs));
                if (fortifiedThisHit) AfterFortificationGainLocked(player, playerStats);
                stun = OwnerStun(player, m, damage, mitigated, weapon.Melee,
                    spell: false, critical, playerStats, ownPenetration,
                    localStunReduction: weapon.LocalSources?.GetValueOrDefault(
                        Stat.LocalStunThresholdReductionPlusPct) ?? 0,
                    weaponClass: weapon.ItemClass ?? "")
                    with { FortificationDamage = fortificationDamage, Fortified = fortifiedThisHit };
                {
                    var priorStun = stun.OnStunDuration;
                    bool twoHandedMeleeStun = m.Hostile && IsTwoHandMeleeClass(weapon.ItemClass);
                    if (priorStun is null)
                        stun = stun with
                        {
                            OwnerStunNotify = true, OwnerStunAt = at,
                            OwnerStunTwoHanded = twoHandedMeleeStun, OwnerStunCrucible = false,
                        };
                    else
                        stun = WithPriorStun(stun, priorStun, player, m, -1, at, twoHandedMeleeStun, crucible: false);
                }
                bool targetFrozen = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, at) > 0;
                uint lifeBefore = m.Life;
                uint shieldBefore = CaptureMonsterShieldForHitLocked(player.Area, m);
                int initialChaosDamage = chaosDamage;
                bool defaultLowLifeBeforeHit = EnemyOnLowLife(m);
                var rampageSource = RampageOnMeleeHitLocked(player, m, weapon.Melee, playerStats);
                int beforeAegis = damage;
                int afterAegis = AbsorbMonsterAegisLocked(player.Area, m, damage, impaleDamage,
                    chaosDamage, defaultTaken, null, contactAt);
                if (afterAegis != beforeAegis && beforeAegis > 0)
                {
                    double ratio = AbsorbedHitRatio(beforeAegis, afterAegis);
                    damage = afterAegis;
                    impaleDamage = ScaleAbsorbedDamage(impaleDamage, ratio, damage);
                    directDamage = ScaleAbsorbedDamage(directDamage, ratio, damage);
                    defaultTaken = defaultTaken.Scale(ratio);
                    chaosDamage = ScaleAbsorbedDamage(chaosDamage, ratio, damage);
                    initialChaosDamage = Math.Min(damage, chaosDamage);
                }
                int beforeFrost = afterAegis;
                int afterFrostShield = AbsorbMercenaryFrostShieldLocked(player, m, afterAegis, ref chaosDamage, null, contactAt);
                if (afterFrostShield != beforeFrost && beforeFrost > 0)
                {
                    double ratio = AbsorbedHitRatio(beforeFrost, afterFrostShield);
                    damage = afterFrostShield;
                    impaleDamage = ScaleAbsorbedDamage(impaleDamage, ratio, damage);
                    directDamage = ScaleAbsorbedDamage(directDamage, ratio, damage);
                    defaultTaken = defaultTaken.Scale(ratio);
                    initialChaosDamage = Math.Min(damage, chaosDamage);
                }
                int beforeMolten = afterFrostShield;
                int afterMoltenShell = AbsorbMercenaryMoltenShell(player.Area, m, afterFrostShield, ref chaosDamage, contactAt);
                if (afterMoltenShell != beforeMolten && beforeMolten > 0)
                {
                    double ratio = AbsorbedHitRatio(beforeMolten, afterMoltenShell);
                    damage = afterMoltenShell;
                    impaleDamage = ScaleAbsorbedDamage(impaleDamage, ratio, damage);
                    directDamage = ScaleAbsorbedDamage(directDamage, ratio, damage);
                    defaultTaken = defaultTaken.Scale(ratio);
                    initialChaosDamage = Math.Min(damage, chaosDamage);
                }
                int beforeShell = afterMoltenShell;
                int afterShell = AbsorbSomaticShell(m, afterMoltenShell, ref chaosDamage, contactAt, bypassesShell: false);
                if (afterShell != beforeShell && beforeShell > 0)
                {
                    double ratio = AbsorbedHitRatio(beforeShell, afterShell);
                    damage = afterShell;
                    impaleDamage = ScaleAbsorbedDamage(impaleDamage, ratio, damage);
                    directDamage = ScaleAbsorbedDamage(directDamage, ratio, damage);
                    defaultTaken = defaultTaken.Scale(ratio);
                    initialChaosDamage = Math.Min(damage, chaosDamage);
                }
                int beforeWard = afterShell;
                int afterWard = AbsorbMonsterWardLocked(player.Area, m, afterShell, ref chaosDamage, contactAt);
                var attackCull = Cull.Of(playerStats, ownPenetration, critical, spell: false).WithWeapon(weapon.LocalSources)
                    .WithHand(playerStats, AttackHand.Main);
                afterWard = ShareHitWithPackMinionsLocked(player, m, afterWard, ref chaosDamage, contactAt, attackCull);
                if (afterWard != beforeWard && beforeWard > 0)
                {
                    double ratio = AbsorbedHitRatio(beforeWard, afterWard);
                    damage = afterWard;
                    impaleDamage = ScaleAbsorbedDamage(impaleDamage, ratio, damage);
                    directDamage = ScaleAbsorbedDamage(directDamage, ratio, damage);
                    defaultTaken = defaultTaken.Scale(ratio);
                    initialChaosDamage = Math.Min(damage, chaosDamage);
                }
                int beforeEs = afterWard;
                int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, m, afterWard, chaosDamage, contactAt);
                if (lifeDamage != beforeEs && beforeEs > 0)
                {
                    double ratio = AbsorbedHitRatio(beforeEs, lifeDamage);
                    damage = lifeDamage;
                    impaleDamage = ScaleAbsorbedDamage(impaleDamage, ratio, damage);
                    directDamage = ScaleAbsorbedDamage(directDamage, ratio, damage);
                    defaultTaken = defaultTaken.Scale(ratio);
                    initialChaosDamage = ScaleAbsorbedDamage(initialChaosDamage, ratio, damage);
                }
                RecordMonsterPreHitEsLocked(m, shieldBefore, contactAt);
                var hitCull = StunCullsLocked(ref stun, attackCull,
                    m, playerStats, ownPenetration, contactAt, AreaRng(player));
                var partHit = m.Invulnerable || directDamage <= 0 ? null : CaptureMonsterPartHit(player, m);
                (m.Life, stageStarts) = TakeOwnerHitLocked(player, m, lifeDamage, hitCull, rampageSource, playerStats);
                if (partHit is { } capturedPartHit)
                    ProcessMonsterPartHitLocked(player, m, capturedPartHit, directDamage, m.Walk.Position(contactAt), player.Walk.Position(contactAt), contactAt);
                ApplyMonsterReflectToPlayerLocked(player, targetId, m, defaultTaken, directDamage, critical, at,
                    playerStats, ownPenetration);
                AlchemistChargeOnHitLocked(player, m, contactAt);
                NonUniqueFlaskChargeOnHitLocked(player, m, playerStats, contactAt);
                if (m.Hostile) TryGainLifeFlaskChargesOnEnemyHitLocked(player, contactAt, playerStats);
                ReplicaHallowOnHitLocked(player, m, contactAt, playerStats);
                PenanceMarkOnHitLocked(player, m, contactAt);
                TryRestoreWardOnHitLocked(player, contactAt, playerStats);
                if (m.Life == 0)
                {
                    SoulEaterWeaponKill(player, m, weapon.LocalSources, contactAt);
                    if (weapon.Melee)
                        UnholyMightOnMeleeKill(player, m, playerStats);
                    if (weapon.Melee)
                        FearsomeWarriorOnMeleeKillLocked(player, m, contactAt,
                            playerStats.GetValueOrDefault(Stat.ChanceToIntimidateNearbyEnemiesOnMeleeKillPct),
                            playerStats.GetValueOrDefault(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), AreaRng(player));
                }
                CaptureHitCorpseDestructionLocked(player, m, directPlayerHit: true, playerStats);
                CaptureEquippedHitExplosionLocked(m, playerStats);
                CaptureAttackKillEffectsLocked(m, playerStats, wand: weapon.ItemClass == "Wand");
                if (stageStarts)
                {
                    CommitBossStage(player, targetId, m, ProjectileWorldTime(player));
                    stageStarts = false;
                }
                life = m.Life;
                var weaponDebuffStats = WithWeaponHandDebuffStats(ownPenetration, playerStats, weapon.LocalSources,
                    offHand: hand == AttackHand.Off,
                    otherWeapon: hand == AttackHand.Both ? OffhandWeaponFor(player)?.LocalSources : null,
                    weaponClass: weapon.ItemClass);
                if (weapon.Melee)
                {
                    GainValourFromMeleeLocked(player, m, life == 0, at, playerStats);
                    if (GoreShockwaveForHit(player, playerStats) is { } gore)
                        TriggerGoreShockwaveLocked(player, gore, m.Walk.Position(at), at);
                    HallowOnMeleeHit(player, m, weaponDebuffStats, contactAt, playerStats);
                    ExcommunicateOnMeleeHit(player, m, ownPenetration, contactAt, playerStats);
                }
                m.PlayerHitAt = AreaTime(player);
                RecordOwnerEnemyHitLocked(player, m, m.PlayerHitAt);
                // The "recently" stats (issue #504): hit an enemy, and crit with it when the roll was a critical one.
                player.RecentEvents.RecordHit(m.PlayerHitAt, critical, attack: true);
                ClawStealChargeOnHitLocked(player, weapon.ItemClass, weapon.LocalSources, playerStats, m, at);
                if (m.Hostile)
                {
                    player.RecentEvents.Record(OwnedEnemyHitRecently, m.PlayerHitAt);
                    if (WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw"))
                        player.RecentEvents.Record(ClawHitRecently, m.PlayerHitAt);
                }
                if (critical) TriggerConsecrateOnCriticalHitLocked(player, m);
                TriggerIntuitivePlayerLinkLocked(player, m, at);
                GainConvergenceOnHitLocked(player, m, ProjectileWorldTime(player), playerStats);
                if (ElementalOverloadCritLocked(player, SkillCatalog.FirstSkillId, null, playerStats, critical) is { } eoBuff)
                    ProjectilesFor(player).Packet(eoBuff, "elemental overload (default attack)");
                if (life == 0) { m.Aggro = false; m.Dead = true; CleanupDeadMonsterLocked(player.Area, targetId, m); CollectVaalSoulAtDeathLocked(player, m); }
                else if (m.Hostile)
                {
                    var pos = m.Walk.Position(contactAt);
                    if (!(m.ReturningHome && m.SpawnAnchor != default && Dist(pos, m.SpawnAnchor) > 2.0 * Math.Max(40, m.AggroRange)))
                    {
                        bool wasAggro = m.Aggro;
                        m.Aggro = true;
                        m.ReturningHome = false;
                        if (!wasAggro) AlertPackLocked(player, m, pos, contactAt);
                    }
                }
                ReportMonsterHitLocked(player, targetId, m, damage, impaleDamage, initialChaosDamage,
                    lifeBefore, shieldBefore, critical, directPlayerHit: true, reflected: false, contactAt,
                    breakdown: defaultTaken);
                int ignitedBleedChance = IgnitedBleedChance(m, at, weapon.LocalSources);
                bool preCursed = m.HasCurses && m.Curses.HasActive(at);
                AilmentsOnHitLocked(player, targetId, m, mitigated, spell: false, critical, criticalMultiplier, playerStats,
                    weaponDebuffStats,
                    at, AreaRng(player), poison: prehit.Poison,
                    blind: WithWeaponHandBlind(BlindHitInput.Capture(playerStats, weaponLocal: weapon.LocalSources), playerStats, ownPenetration, hand == AttackHand.Off),
                    attackGains: AttackAilmentGains.Capture(playerStats, attack: true),
                    targetLowLifeBeforeHit: defaultLowLifeBeforeHit,
                    projectileDamage: false, projectileFreezeChance: 0, meleeAttack: weapon.Melee,
                    weaponWitherChance: weapon.LocalSources?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                    meleeStrike: weapon.Melee, defaultWeaponAttack: true,
                    weaponAllDamageChills: MasteryMechanics.WeaponAllDamageCanChill(playerStats, ownPenetration, spell: false, weapon),
                    hallowHandledByMelee: weapon.Melee);
                MasteryMechanics.OnHitChargeBuffsLocked(player, playerStats, ownPenetration, m, spell: false, attack: true, at, AreaRng(player));
                if (critical) TryDeathmarkedLocked(player, m, at, playerStats);
                nativeKnockback = TakeNativeKnockbackLocked(m);
                var hitIgnite = StunningMeleeIgnite(prehit.Ignite, stun);
                // A killing hit ignites and cuts the corpse too, unless it shattered.
                if (hitIgnite.CanIgnite(ownRolled)
                    && IgniteOnHitLocked(player, targetId, m, hitIgnite,
                        critical, at, AttackAilmentGains.Capture(playerStats, attack: true), out _,
                        playerIgnite: true, ownIgnite: true, playerStats: playerStats, skillStats: ownPenetration,
                        cursedBeforeHit: preCursed) is { } packets)
                    (ignited, igniteLog) = (packets, IgnitedLog(targetId, m, critical, at));
                bool physicalBleedHit = ownRolled[DamageType.Physical].Max > 0;
                if (!m.Ailments.Shattered && (physicalBleedHit || CanAggravateBleed(prehit.Bleed, m, at)
                        || (defaultTotalWarcries > 0 && MasteryMechanics.ExertedAggravateChance(playerStats, ownPenetration) > 0))
                    && BleedOnHitLocked(player, targetId, m, prehit.Bleed, critical, at,
                        BleedReflected(playerStats), playerOwned: true, playerStats: playerStats, skillStats: ownPenetration,
                        cursedBeforeHit: preCursed, physicalHit: physicalBleedHit, attackHit: true, exerted: defaultTotalWarcries > 0,
                        impaleToken: impaled ? m.Impale.LastStoredToken : 0, ignitedBleedChance: ignitedBleedChance) is { } cut)
                    (bled, bleedLog) = (cut, BleedingLog(targetId, m, critical, at));
                TriggerElementalRelicLocked(player, m, hit: damage > 0, killed: life == 0);
                if (!isSplash)
                {
                    if (criticalRoll.CorruptingCryExerts is not null)
                        ApplyCorruptingCryExertionLocked(player, criticalRoll, targetId, m, at);
                    ExertedMeleeHitLocked(player, warcryTriggers, target, at);
                }
                if (!raged) raged = RageOnHitWithWeaponLocked(player, attack: true, melee: weapon.Melee, critical, weapon.ItemClass, target: m);
                if (weapon.ItemClass is not null)
                {
                    RecordWeaponContactLocked(player, at, weaponContactSource, critical);
                    if (m.Hostile)
                        RecordWeaponHitEventsLocked(player, m.PlayerHitAt, hand, weapon.ItemClass, weapon.LocalSources, critical);
                }
                if (weaponTriggers is not null) ReleaseWeaponHitTriggers(player, weaponTriggers, m, at, critical);
                TriggerGloveEnchantsOnHitLocked(player, m, attack: true, critical, at);
                TriggerItemElementalOnHitLocked(player, m, attack: true, critical, at, targetFrozen, melee: weapon.Melee,
                    impaledBeforeBowHit, ailmentsBeforeHit);
                if (critical) ItemMinionsOnWeaponCriticalLocked(player, weaponContactSource, m, at);
                if (life == 0) RecordTinctureKill(m, TinctureKillBonusFor(player, playerStats, hand));
                if (player.TinctureEffects.AnyEffective)
                    TinctureOnWeaponHitLocked(player, playerStats, m, lifeBefore, at, AreaRng(player),
                        meleeWeapon: weapon.Melee && weapon.ItemClass is not null);
                if (m.Hostile && !m.Invulnerable) ReflectAttackSelfHitLocked(player, playerStats, at, ownPenetration, critical, monster: m);
                }
            }
        ContactResolved:
            if (evaded)
            {
                if (use.Sequence != 0 && use.Sequence != 0xffff)
                {
                    var evadeOrder = HitOrder(player, player.Id);
                    await SendWorldRecord(player, player.Id,
                        InstanceProtocol.ActionResultFlag(player.Id, use.Sequence, targetId, flag: false,
                            orderKey: evadeOrder.Key, checkpoint: evadeOrder.Hit),
                        $"0x01b0 player attack on monster 0x{targetId:x} evaded (sequence 0x{use.Sequence:x4})");
                }
                return true;
            }
            if (blockedHit)
            {
                byte blockAngle = HitAngle(target.X - stop.X, target.Y - stop.Y);
                var blockOrder = HitOrder(player, player.Id);
                ushort blockMs = blockedStun is { } blocked
                    ? RollActionHitRecoveryLocked(player, targetId, m, blocked, AreaTime(player), AreaRng(player), log: true)
                    : (ushort)0;
                await SendWorldRecord(player, player.Id,
                    MeleeHitFeedback(player.Id, use.Sequence, targetId, hitCode, blockAngle, critical,
                        impactArt: null, orderKey: blockOrder.Key, checkpoint: blockOrder.Hit,
                        stunMs: blockMs, blocked: true),
                    $"0x01af player hit on monster 0x{targetId:x} blocked (sequence 0x{use.Sequence:x4})");
                return true;
            }
            ChargesOnHit(player, m, critical, spell: false, primary: !primaryCharged);
            primaryCharged = true;
            if (critical) StartCritFlaskCharges(player, ref critFlasks);   // the hit landed
            if (critical) await MaybeCreateProfaneGround(player, target);
            // At 0 the client's Life tick (0x141e70730) stops notifying its listeners, so the mini life bar would keep the last
            // value: hide it with the stat its listener watches (hide_mini_life_bar) and mark Stat.IsDead = 1 as on retail.
            if (life == 0)
                { SetStats(player, targetId, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]); Note($"0x01b3 monster 0x{targetId:x} hide_mini_life_bar = 1, is_dead = 1"); }
            // The hit result for the client's damage/effect pipeline (0x1af): drives blood, weapon impact audio,
            // native directional TakeHit stun (0x0400 + u34 ms via 0x141e9cda0, avoiding duplicate 0x01d1 spam), and
            // killing-blow audio (0x8000); 0x1b1 stays authoritative on life.
            var order = HitOrder(player, player.Id);
            byte hitAngle = HitAngle(target.X - stop.X, target.Y - stop.Y);
            ushort stunMs = RollActionHitRecoveryLocked(player, targetId, m, stun, AreaTime(player), AreaRng(player), log: true);
            ushort hitFlags = (ushort)(0x4200 | HitTypeFlag(hitCode) | (critical ? 0x0020 : 0)
                | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0)
                | (life == 0 ? InstanceProtocol.ActionHitKillingBlow : 0));
            byte hitKind = 0x03, angle = hitAngle;
            ApplyNativeKnockback(nativeKnockback, ref hitFlags, ref hitKind, ref angle, out ushort hitU3c, out ushort hitU3e);
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionHit(player.Id, use.Sequence, targetId,
                    flags: hitFlags, kind: hitKind, code: hitCode, angle: angle, u34: stunMs,
                    u3c: hitU3c, u3e: hitU3e, orderKey: order.Key, checkpoint: order.Hit),
                $"0x01af player hit on monster 0x{targetId:x} (sequence 0x{use.Sequence:x4})");
            if (stored > 0)
                await SendWorldRecord(player, player.Id,
                    SecondaryHitFeedback(player.Id, targetId, hitAngle, killingBlow: life == 0,
                        orderKey: order.Key, checkpoint: order.Hit),
                    $"0x01af impale reflected hit on monster 0x{targetId:x}");
            Note($"0x01b1 monster 0x{targetId:x} hit for {damage}{(critical ? " (critical)" : "")}{handNote}" +
                (resistance is { } note ? $", {note}" : "") +
                (stored > 0 ? $", impale +{stored:0.#} ({impaleStacks} stack(s))" : "") +
                (impaled ? $", impaled ({impaleStacks} stack(s), {impaleStored:0.#} stored)" : "") +
                $", life {life}/{m.MaxLife}{(life == 0 ? " (dies)" : "")}");
            await SendDotBuff(player, ignited, igniteLog);
            await SendDotBuff(player, bled, bleedLog);
            if (life == 0) await MonsterKilled(player, targetId, m, byMinion: false, byHit: true, skillStats: null, meleeKill: weapon.Melee);
            if (stageStarts) _ = RunBossStage(player, targetId, m);
            if (m.ThresholdReached) await QuestThreshold(player, targetId, m);
            return true;
        }
    }

    /// <summary>The immutable default-melee hit and damaging-ailment outputs chosen for one contact.</summary>
    public sealed record DefaultMeleePrehitProfile(DamagePacket Hit, MonsterIgnites.Settings Ignite,
        MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison);

    /// <summary>The immutable hit and damaging-ailment outputs chosen for one AreaSkillHit victim.</summary>
    public sealed record AreaSkillDamageProfile(DamagePacket Hit, MonsterIgnites.Settings Ignite,
        MonsterIgnites.Settings Bleed, MonsterPoisons.Settings Poison)
    {
        internal SweepHandHits? HandHits { get; init; }
    }

    // Split the existing roll by component without rerolling either hand or counting ordinary cold twice.
    internal readonly record struct SweepHandHits(DamagePacket Main, DamagePacket Off)
    {
        public DamagePacket TakenFromHand(bool main, DamagePacket rollRange, DamagePacket rolled, DamagePacket mitigated,
            double fireBeforeHallow = 0, double hallowFire = 0)
        {
            var hits = this;
            double HandFraction(DamageType type)
            {
                var hand = (main ? hits.Main : hits.Off)[type];
                if (hand.IsZero) return 0;
                var total = hits.Main[type].Add(hits.Off[type]);
                var scaled = rollRange[type];
                double position = scaled.Max > scaled.Min
                    ? Math.Clamp((rolled[type].Min - scaled.Min) / (scaled.Max - scaled.Min), 0, 1) : 0;
                double handDamage = hand.Min + (hand.Max - hand.Min) * position;
                double totalDamage = total.Min + (total.Max - total.Min) * position;
                return totalDamage > 0 ? Math.Clamp(handDamage / totalDamage, 0, 1) : 0;
            }

            return mitigated.Select((type, range) =>
            {
                double fraction = HandFraction(type);
                if (type == DamageType.Fire && hallowFire > 0)
                    fraction = (fireBeforeHallow * fraction + hallowFire * HandFraction(DamageType.Physical))
                        / (fireBeforeHallow + hallowFire);
                return range.Scale(fraction);
            });
        }
    }

    static MonsterIgnites.Settings SupportedHandIgnite(Player player, ushort skillId, bool spell, string hand,
        IReadOnlyDictionary<uint, int> playerStats, SupportedHitInputs inputs, long additionalIncreased)
    {
        if (spell || hand == "main_hand")
            return SupportedIgnite(player, skillId, spell, playerStats, null, additionalIncreased, inputs);
        var get = SupportedAilmentStats(player, skillId, playerStats, inputs);
        NoteIgniteArt(player, skillId);
        var settings = IgniteWithTargetCondition(SupportedAilmentRowsFrom(inputs, hand, additionalIncreased),
            inputs, hand, get, additionalIncreased, player);
        var skill = SupportedSkill(player, skillId);
        return WithOverheat(player, skillId,
            WithIgniteSpread(WithControlledBlazeIgnite(settings, get, skillId, skill.Effect),
                playerStats, skill.Stats, spell: false, hand), inputs);
    }

    static MonsterIgnites.Settings SupportedHandBleed(Player player, ushort skillId, bool spell, string hand,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon, bool melee,
        SupportedHitInputs inputs, long additionalIncreased)
    {
        if (spell) return MonsterIgnites.Settings.None;
        if (hand == "main_hand")
            return SupportedBleed(player, skillId, false, playerStats, weapon, melee, additionalIncreased, inputs);
        var get = SupportedAilmentStats(player, skillId, playerStats, inputs);
        var rows = SupportedAilmentRowsFrom(inputs, hand, additionalIncreased);
        return WithOverheat(player, skillId, BleedSettings(rows, hand, get, weapon?.LocalSources, melee, inputs.WieldingBow, player: player), inputs);
    }

    static MonsterPoisons.Settings SupportedHandPoison(Player player, ushort skillId, bool spell, string hand,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon,
        SupportedHitInputs inputs, long additionalIncreased)
    {
        if (spell || hand == "main_hand")
            return SupportedPoison(player, skillId, spell, playerStats, weapon, additionalIncreased, inputs);
        var get = SupportedAilmentStats(player, skillId, playerStats, inputs);
        var rows = SupportedAilmentRowsFrom(inputs, hand, additionalIncreased, capturePoisonAgainstVines: true);
        return WithOverheat(player, skillId, PoisonSettingsFrom(rows, hand, get, weapon?.LocalSources,
            player: player, melee: inputs.Melee, weaponClass: weapon?.ItemClass), inputs);
    }

    static MonsterIgnites.Settings MergeSwingAilment(MonsterIgnites.Settings main, MonsterIgnites.Settings? off,
        double mainMore, double dualMore)
    {
        if (off is not { } second)
            return mainMore * dualMore == 1 ? main : main.ScaleDamage(mainMore * dualMore);
        static MonsterIgnites.DamageRanges Combine(MonsterIgnites.DamageRanges a, MonsterIgnites.DamageRanges b,
            double aMore, double totalMore) =>
            new((a.Min * aMore + b.Min) * totalMore, (a.Max * aMore + b.Max) * totalMore,
                (a.CriticalMin * aMore + b.CriticalMin) * totalMore, (a.CriticalMax * aMore + b.CriticalMax) * totalMore);
        int agg = Math.Max(main.Aggravate, second.Aggravate);
        int critAgg = Math.Max(main.CriticalAggravate, second.CriticalAggravate);
        bool aggravated = main.Aggravated || second.Aggravated;
        var merged = main.Seconds > 0 ? main : second;
        if (merged.Seconds <= 0)
            return agg > 0 || critAgg > 0
                ? main with { Min = 0, Max = 0, CriticalMin = 0, CriticalMax = 0, Seconds = 0, Aggravate = agg, CriticalAggravate = critAgg }
                : MonsterIgnites.Settings.None;
        var chilled = main.ChilledTarget is not null || second.ChilledTarget is not null
            ? Combine(main.ChilledTarget ?? main.Ranges, second.ChilledTarget ?? second.Ranges, mainMore, dualMore)
            : (MonsterIgnites.DamageRanges?)null;
        return merged.WithRanges(Combine(main.Ranges, second.Ranges, mainMore, dualMore)) with
        {
            Chance = Math.Max(main.Chance, second.Chance),
            CriticalChance = Math.Max(main.CriticalChance, second.CriticalChance),
            Aggravate = agg,
            CriticalAggravate = critAgg,
            Aggravated = aggravated,
            ChilledTarget = chilled,
        };
    }

    static MonsterPoisons.Settings MergeSwingPoison(MonsterPoisons.Settings main, MonsterPoisons.Settings? off,
        double mainMore, double dualMore)
    {
        if (off is not { } second)
        {
            double factor = mainMore * dualMore;
            return factor == 1 ? main : main.ScaleDamage(factor);
        }
        var merged = main.Seconds > 0 || main.RecentDuration is not null ? main : second;
        if (merged.Seconds <= 0 && merged.RecentDuration is null) return MonsterPoisons.Settings.None;
        MonsterIgnites.DamageRanges Merge(MonsterIgnites.DamageRanges a, MonsterIgnites.DamageRanges b) =>
            new((a.Min * mainMore + b.Min) * dualMore, (a.Max * mainMore + b.Max) * dualMore,
                (a.CriticalMin * mainMore + b.CriticalMin) * dualMore, (a.CriticalMax * mainMore + b.CriticalMax) * dualMore);
        MonsterPoisons.ContactPoisonRanges RangesFor(int condition)
        {
            var a = main.RangesFor(condition);
            var b = second.RangesFor(condition);
            return new(Merge(a.Regular, b.Regular), a.AgainstVines is null && b.AgainstVines is null
                ? null : Merge(a.AgainstVines ?? a.Regular, b.AgainstVines ?? b.Regular));
        }
        var baseRanges = RangesFor(0);
        MonsterPoisons.ContactPoisonRanges?[]? conditionalRanges =
            main.TargetConditions is null && second.TargetConditions is null
                ? null : [null, RangesFor(MonsterPoisons.FreshTarget), RangesFor(MonsterPoisons.BleedingTarget),
                    RangesFor(MonsterPoisons.FreshTarget | MonsterPoisons.BleedingTarget)];
        return merged with
        {
            Min = baseRanges.Regular.Min, Max = baseRanges.Regular.Max,
            CriticalMin = baseRanges.Regular.CriticalMin, CriticalMax = baseRanges.Regular.CriticalMax,
            WeaponChance = Math.Max(main.WeaponChance, second.WeaponChance),
            AllDamageWithWeapon = main.AllDamageWithWeapon || second.AllDamageWithWeapon,
            AdditionalWithWeapon = Math.Max(main.AdditionalWithWeapon, second.AdditionalWithWeapon),
            AllDamageAgainstVines = baseRanges.AgainstVines,
            TargetConditions = conditionalRanges,
        };
    }

    // Build the default melee contact's damage and ailment inputs from one saved weapon and caster snapshot. The caller
    // holds Monsters and uses the result through the contact without reading the player or weapon again.
    public static DefaultMeleePrehitProfile? DefaultMeleePrehitProfileLocked(Player player, uint targetId,
        SpawnedMonster target, IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed weapon,
        GameServer.Core.World.DamageConversion conversion, IReadOnlyDictionary<uint, int>? own, double at, int? accuracy = null)
    {
        if (!target.Hostile || target.Dead || target.Life == 0
            || !player.Area.Monsters.TryGetValue(targetId, out var registered) || !ReferenceEquals(registered, target))
            return null;
        long additionalIncreased = 0;
        bool blinded = Blinded(player, targetId, at);
        if (blinded && PlayerHitDamage.VsBlindedDamageStat is var key)
            additionalIncreased = (long)playerStats.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        int webs = target.SpiderWebs.Count(at);
        additionalIncreased += SpiderDamageIncrease(n => GolemStat(playerStats, n), webs);
        playerStats = SpiderAttackStats(playerStats, webs);
        bool lowLife = EnemyOnLowLife(target);
        int Get(uint key) => GolemStat(playerStats, key);
        var contact = ContactDamage(player, target, at, playerStats, weapon.LocalSources);
        conversion = conversion.WithAdditionalGain(DamageType.Cold, DamageType.Fire, contact.ColdAsFire);
        var modifiers = TargetModifiers(Get, lowLife, EnemyMaimed(target, at),
            weapon.Melee && (Get(Stat.MeleeDamagePlusPctAtCloseRange) != 0
                || Get(Stat.CloseCombatDamageToCloseRangePlusPct) != 0) && InCloseRange(player, target, at),
            claw: lowLife && WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw"), contact: contact);
        var tsSnapshot = TargetStateSnapshotLocked(player, targetId, target, at, blinded: blinded);
        var tsContext = new TargetStateContext(Spell: false, Melee: weapon.Melee, Bow: weapon.Bow, HasWeapon: weapon.LocalSources is not null);
        var tsEffects = TargetStateModifiers.Evaluate(in tsSnapshot, tsContext, playerStats, own, weapon.LocalSources);
        playerStats = TypedTargetDamageStats(playerStats, target.Ignites.IgnitedAt(at), target.Bleeds.IgnitedAt(at), lowLife, blinded: blinded);
        playerStats = WithAilmentTargetAddedStats(playerStats, contact);
        playerStats = WithElementalOverload(player, SkillCatalog.FirstSkillId, playerStats);
        int rating = accuracy ?? PlayerAccuracy(player, playerStats);
        // The swinging hand's rating: an off-hand swing uses its own local accuracy (accuracy-scaled added damage).
        var hit = AttackHitConverted(weapon, TargetHitStats(playerStats, contact), weapon.Melee, conversion, new(rating),
            additionalIncreased + modifiers.HitIncrease,
            PoachersAddedPhysical(target, at).Add(MasterOfMetalAddedPhysical(playerStats, target)), tsEffects);
        if (modifiers.HitMore != 1) hit = hit.Scale(modifiers.HitMore);
        if (weapon.Melee && BurningWeaponMeleeBonus(player, weapon, at) is int burningWeapon and not 0)
            hit = hit.Scale(Math.Max(0, 1 + burningWeapon / 100d));
        hit = contact.ApplyTypedMore(hit);
        long ailmentIncrease = additionalIncreased + modifiers.AilmentIncrease + tsEffects.AilmentIncreased;
        var ignite = DefaultAttackIgnite(player, playerStats, weapon, ailmentIncrease, conversion, rating, tsEffects);
        var bleed = DefaultAttackBleed(player, playerStats, weapon, ailmentIncrease, conversion, rating, tsEffects);
        bool bleeding = target.Bleeds.IgnitedAt(at);
        int poisonIncrease = ActorScale.Saturate((target.Poisons.Stacks(at) == 0 ? (long)Get(Stat.PoisonOnNonPoisonedEnemiesDamagePlusPct) : 0)
            + (bleeding ? Get(Stat.PoisonDamagePlusPctVsBleedingEnemies) : 0));
        int bleedingPoisonDotMulti = bleeding ? Get(Stat.PoisonDotMultiplierPlusVsBleedingEnemies) : 0;
        var poison = DefaultAttackPoisonForContact(player, playerStats, weapon, ailmentIncrease, conversion, rating, tsEffects,
            poisonIncrease, bleedingPoisonDotMulti);
        double ailmentMore = modifiers.AilmentMore * tsEffects.GeneralMoreFactor;
        if (ailmentMore != 1)
        {
            ignite = RepeatAilment(ignite, ailmentMore);
            bleed = RepeatAilment(bleed, ailmentMore);
        }
        double poisonMore = ailmentMore * contact.ChaosFactor;
        if (poisonMore != 1) poison = RepeatAilment(poison, poisonMore);
        return new(hit, ignite, bleed, poison);
    }

    // A gem skill used on a monster (C→S 0x24 with a skill id other than the default attack's). A spell stops and casts from
    // where the player stands: the server echoes the action from there, aimed at the monster, so the client plays the cast.
    // An attack gem (Holy Strike, Ground Slam …) is used like the default attack (see Attack): the client walks into reach
    // first, so the server walks its estimate too and only echoes the swing — and pays the skill's cost — on arrival. Before
    // 2026-10-25 the attack cast at the click from out of reach: the mana was gone at once and the hit landed around the
    // player, hitting nothing. CastGemSkill pays the cost and runs the skill's effect (projectile, area hit, aura, self-cast).
    public static Task CastOn(Player player,
        InstanceTransfer.UseSkillOnObject use, SpawnedMonster m, double requestedAt, bool walkedUp = false) =>
        CastOn(player, use, m, requestedAt, walkedUp, rawRequestedAt: null);

    static async Task CastOn(Player player,
        InstanceTransfer.UseSkillOnObject use, SpawnedMonster m, double requestedAt, bool walkedUp,
        double? rawRequestedAt, WhirlingBladesInput? bufferedWhirl = null)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
        string? effectId = SkillsFor(player).EffectId(gem.Effect);
        bool vaalAscension = effectId is "VaalAbsolution" or "VaalDomination";
        bool corpseRaise = CorpseRaiseEffect(effectId);
        if (m.NonTargetable) return;
        if (m.OwnerId is not null && (m.OwnerId != player.Id
            || !vaalAscension && (!IsOfferingEffect(effectId)
                || LivingOfferingZombie(player, m, PlayerStat(player, Stat.RaisedZombiesAreUsableAsCorpsesWhenAlive) > 0) is null)))
            return;
        if (gem.Name is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4}: unknown dynamic skill id (action not started)");
            return;
        }
        if (gem.Name is not null && GemSkillInstanceDisabled(player, gem.Effect, use.SkillId) is not null) return;
        if (gem.Name is not null && !ProjectilePathAvailable(player, use.SkillId, gem.Effect)) return;
        if (gem.Name is not null && !VaalMinionTargetAvailable(player, use.SkillId, use.TargetId)) return;
        // A movement attack (Flicker Strike, Leap Slam) closes the distance itself, and an attack used with "always attack
        // without moving" (Flags bit 0) swings from where the player stands: both keep the immediate cast.
        // A trapped or mined attack is thrown from where the player stands, at the throwing time (Messages.cs).
        bool thrown = gem.Name is not null && PlacedKind(SupportedSkill(player, use.SkillId)) is not { Trap: false, Mine: false };
        if (gem.Name is not null && !vaalAscension && !thrown && !IsTotemSkill(player, use.SkillId)
            && SkillsFor(player).IsAttack(gem.Effect) && AttackUsesWalkUp(player, gem.Effect) && (use.Flags & 0x1) == 0)
        {
            if (!AttackReady(player, use.SkillId, gem.Effect, gem.Level, out double attackSeconds, use.Sequence))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x}: ignored, the previous attack is still running (attack time {attackSeconds:0.00} s) (t={AreaTime(player):0.000})");
                return;
            }
            // The reach of the weapon this use swings (AttackHands): a dual-wielded off hand walks up to its own.
            var swingHand = AttackHandFor(player, use.SkillId, use.Sequence);
            var weapon = HandWeapon(player, swingHand);
            var projectile = ProjectileApproach(player, use.SkillId, gem.Effect, weapon, use.Sequence);
            int range;
            double admitReach;
            if (projectile is { } shot) admitReach = range = shot.Range;
            else
            {
                var stats = SupportedSkill(player, use.SkillId).Stats;
                int weaponReach = HandMeleeSkillReach(player, gem.Effect, swingHand, use.Sequence, stats, weapon);
                int? classReach = ClassAttackReach(player, gem.Effect, stats, swingHand, targeted: true);
                range = classReach ?? weaponReach;
                admitReach = Math.Max(MeleeAreaSwingReach(player, weapon, gem.Effect, stats, weaponReach, swingHand),
                    (classReach ?? 0) + 2);
            }
            weapon = weapon with { Range = range };
            int precision = projectile?.Precision ?? AttackPrecision(player);
            double now = AreaTime(player);
            int action = 0;
            (int X, int Y) target = default, here = default, stop = default;
            double arrive = now;
            bool atOnce = false;
            if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
                CooldownForSkill(player, use.SkillId), false,
                () =>
                {
                    now = ProjectileWorldTime(player);
                    action = BumpPlayerAction(player);
                    target = m.Walk.Position(now);
                    // A lockstep client's walk-up is placed where its 0x1ab goes out (LockstepAttackStart).
                    if (player.Connection.LockstepClient) (here, stop, arrive, atOnce) = (player.Walk.Position(now), player.Walk.Position(now), now, false);
                    else (here, stop, arrive, atOnce) = WalkUpToSwing(player, m, target, weapon, now, precision);
                }, out var approachTicket, reserve: false, requestedAt: requestedAt)) return;
            if (!player.Connection.LockstepClient)
                Console.WriteLine($"[gateway] {player.Connection.Remote} <= 0x0024 skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x}: player ({here.X}, {here.Y}), " +
                    $"monster ({target.X}, {target.Y}), distance {Dist(here, target):0.0}; swing from ({stop.X}, {stop.Y}) in {arrive - now:0.00} s (t={now:0.000})");
            // A lockstep client's action starts now and walks up by itself (Lockstep.cs); the swing below then says nothing.
            var lockstep = await LockstepAttackStart(player, use, m, weapon, precision, action, gem.Name);
            bool started = lockstep is not null;
            async Task<bool> Walked(double at, double from)
            {
                await AreaDelay(player, at - from);
                return true;
            }
            if (await FollowMonsterToSwing(player, m, weapon, () => player.ActionCount == action && approachTicket?.Current(player) != false,
                Walked, stop, arrive, atOnce, now, precision, lockstep) is not { } swing)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x} cancelled before the swing");
                player.Connection.Performance.Count("use cancelled before the swing");
                LockstepAttackOver(player, action);
                return;
            }
            (stop, arrive, double begun) = swing;
            now = AreaTime(player);
            // A lockstep client's swing began at the start of its goal frame, tested against the monster's cell then.
            target = m.Walk.Position(started ? begun : now);
            if ((projectile is null && MeleeAttack(player, gem.Effect) && !MonsterFlight.IsMeleeReachable(m))
                || !SwingInReach(player, m, stop, target, admitReach))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x} out of reach: {Dist(stop, target):0.0} > {admitReach:0.#}");
                LockstepAttackOver(player, action);
                return;
            }
            if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
                CooldownForSkill(player, use.SkillId), false,
                () => { }, out var cooldownUse, actionToken: action))
            {
                LockstepAttackOver(player, action);
                return;
            }
            // The swing's hold was set when it began (LockstepAttackSwings); its timer, hit and release count from then
            // too, as the default attack's do.
            LockstepAttackOver(player, action);
            double? swingAt = started ? begun : now;
            bool acknowledged = false;
            bool projectileRuntime = UsesProjectileRuntime(gem.Effect);
            Task<bool>? attackTask = projectileRuntime ? CastGemSkill(player, use.SkillId, stop, target,
                use.TargetId, sequence: use.Sequence, actionToken: action, cooldownUse: cooldownUse, swingAt: swingAt) : null;
            if (attackTask is { IsCompletedSuccessfully: true, Result: false }) return;
            if (started)
                acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                    () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action));
            else await SendWorldRecords(player, player.Id, () => [InstanceProtocol.ActionStarted(player.Id, stop.X, stop.Y, target.X, target.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), InstanceProtocol.ActionEnded(player.Id)],
                $"0x01ab player skill 0x{use.SkillId:x4} {gem.Name} on monster 0x{use.TargetId:x} ({m.Label}) from ({stop.X}, {stop.Y}) to ({target.X}, {target.Y}), flags 0x{use.Flags:x4} (t={AreaTime(player):0.000})",
                still: () => acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                    () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action)));
            if (acknowledged) await SendNativeCooldownRefresh(player);
            if (!projectileRuntime && !acknowledged) return;
            if (!projectileRuntime) _ = CastGemSkill(player, use.SkillId, stop, target, use.TargetId, sequence: use.Sequence,
                actionToken: action, cooldownUse: cooldownUse, swingAt: swingAt);
            return;
        }
        bool leapSkill = gem.Name is not null && !IsTotemSkill(player, use.SkillId) && IsLeapSlam(player, gem.Effect);
        int chargeBonus = gem.Name is null ? 0 : ShieldChargeBonusPct(player, use.SkillId, gem.Effect);
        bool shieldCharge = chargeBonus != 0;
        bool whirlingBlades = gem.Name is not null && IsWhirlingBlades(SkillsFor(player).EffectId(gem.Effect));
        bool immediateAttack = !vaalAscension && !thrown && !IsTotemSkill(player, use.SkillId)
            && SkillsFor(player).IsAttack(gem.Effect) && (!SkillsFor(player).IsMovement(gem.Effect)
                || shieldCharge || whirlingBlades || IsConsecratedPath(SkillsFor(player).EffectId(gem.Effect))
                || SkillsFor(player).ActionHash(gem.Effect) == FlickerStrike.Action);
        ((int X, int Y) From, (int X, int Y) Aim, (int X, int Y) Landing, double WalkAt)? sampledWhirlingBlades = null;
        bool moves = gem.Name is not null && !shieldCharge && LandsAtAim(player, gem.Effect)
            && PlayerCastsTravelSkill(SupportedSkill(player, use.SkillId));
        bool predictiveWhirl = immediateAttack && moves && whirlingBlades && !player.Connection.LockstepClient;
        if (immediateAttack && !predictiveWhirl
            && !AttackReady(player, use.SkillId, gem.Effect, gem.Level, out double immediateAttackSeconds, use.Sequence))
        {
            if (shieldCharge && QueueChargeAfterBash(player, use.SkillId, target: use)) return;
            ClearShieldChargeFollowUp(player, disable: false);
            ResyncPredictiveBypassCharge(player, use.SkillId, gem.Effect);
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x}: ignored, the previous attack is still running (attack time {immediateAttackSeconds:0.00} s) (t={AreaTime(player):0.000})");
            return;
        }
        // A distant target must wait for the previous bash just like a ground aim.
        // Starting the approach replaces the action token and would cancel the pending hit.
        if (shieldCharge && (use.Flags & 1) == 0)
        {
            double at = WalkUpStart(player, requestedAt);
            if (ChargeApproach(player, use.SkillId, m.Walk.Position(at), at, m) is { } chargeWalk)
            {
                await StartChargeAtMonster(player, use, m, chargeWalk, requestedAt);
                return;
            }
        }
        double castAt = AreaTime(player);
        int castAction = 0;
        (int X, int Y) aim = default, stand = default, landing = default;
        if (gem.Name is not null && IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            (int X, int Y) dashAim;
            dashAim = m.Walk.Position(ProjectileWorldTime(player));
            if (!TryCommitDashUse(player, use.SkillId, gem.Effect, dashAim, out var dashUse, requestedAt, flags: use.Flags))
                return;
            await CastGemSkill(player, use.SkillId, dashUse!.From, dashAim, use.TargetId, use.Sequence, dashReceipt: dashUse);
            return;
        }
        // Flicker Strike's client action strikes without moving the player: the server teleports it (FlickerStrike).
        bool flicker = moves && SkillsFor(player).ActionHash(gem.Effect) == FlickerStrike.Action, flickers = false;
        bool ambush = SkillsFor(player).EffectId(gem.Effect) == AmbushEffect;
        bool ravenous = SkillsFor(player).EffectId(gem.Effect) == RavenousEffect;
        bool detonateDead = NeedsDetonateDeadCorpseAdmission(player, use.SkillId, gem.Effect);
        bool illusoryWarp = SkillsFor(player).EffectId(gem.Effect) == IllusoryWarpEffect;
        var moveEffect = moves ? SkillsFor(player).EffectId(gem.Effect) : null;
        bool flameDash = IsFlameDashEffect(moveEffect);
        bool resolvedTravel = flameDash || moveEffect == MistyReflectionEffect;
        ((int X, int Y) Aim, (int X, int Y) Landing)? travelTo = null;
        double? travelAt = null;
        // The monster Flicker Strike goes to, which may not be the clicked one (FlickerStrike.Pick): its strike's target.
        uint struckId = use.TargetId;
        (uint Id, (int X, int Y) At, (int X, int Y) Landing)? flickerTo = null;
        (int X, int Y)? flickerFrom = null;
        bool noFlickerTarget = false;
        // With no monster in range, Flicker Strike is not used: no cost, cooldown use or charge (the client may still
        // send it for a monster it has not yet seen die).
        bool FlickerAdmit()
        {
            // Lockstep samples the action frame's start consistently for admission, stand capture, Walk.Cancel and the
            // 0x01b7 send gate (ProjectileWorldTime can already be inside a later frame).
            double t = LockstepFrameStartOr(player, ProjectileWorldTime(player));
            // Predictive PlayerWalk runs on ClockAt (Move / ApplyMovementSpeed), which can be ahead of AreaTime after
            // slow frames; query the player's position on that clock while monsters stay on AreaTime.
            double walkAt = player.Connection.LockstepClient ? t : Math.Max(requestedAt, t);
            var playerAt = player.Walk.Position(walkAt);
            flickerFrom = playerAt;
            flickerTo = FlickerDestination(player, gem.Effect, use.SkillId, playerAt, m.Walk.Position(t), use.TargetId, t);
            noFlickerTarget = flickerTo is null;
            return !noFlickerTarget;
        }
        LeapSlam.Use? leap = null;
        double dashMoveDelay = 0;
        double delayActionAt = 0;
        void StartCast()
        {
            bool lockstep = player.Connection.LockstepClient;
            castAt = travelAt ?? leap?.At ?? ProjectileWorldTime(player);
            double actionAt = lockstep && player.Connection.LockstepFrame is { } frame ? frame.Start : castAt;
            delayActionAt = actionAt;
            if (lockstep) StepWalkers(player, actionAt);
            AdvanceShieldChargeForUse(player, actionAt, immediateAttack);
            if (chargeBonus == 0) EndShieldChargeIfInterrupted(player);
            castAction = BumpPlayerAction(player);
            double walkAt = sampledWhirlingBlades?.WalkAt
                ?? ((flicker || whirlingBlades) && !lockstep ? Math.Max(requestedAt, actionAt) : actionAt);
            aim = sampledWhirlingBlades?.Aim ?? m.Walk.Position(actionAt);
            stand = sampledWhirlingBlades?.From ?? player.Walk.Position(walkAt);
            if (chargeBonus == 0)
            {
                if (lockstep) player.Walk.Cancel(actionAt);
                else player.Walk.Order(stand.X, stand.Y, flicker || whirlingBlades ? walkAt : castAt);
                player.Walk.Face(stand, aim);
            }
            // A movement skill aimed at a monster travels as one aimed at the ground does.
            if (leap is not null) CommitLeapSlam(player, leap);
            else if (flicker && flickerTo is { } to)
            {
                // Commit player.Walk.Teleport atomically at the ActionRecords send gate alongside 0x01ab/0x01b7 so an
                // unacknowledged use never moves the server without teleporting the client.
                (aim, landing, flickers, struckId) = (to.At, to.Landing, true, to.Id);
            }
            else if (resolvedTravel && travelTo is { } fd)
            {
                (aim, landing) = fd;
                // A Flame Dash that plays its start-up moves at its contact (FlameDashMoveDelay).
                dashMoveDelay = flameDash
                    ? FlameDashMoveDelay(player, use.SkillId, gem.Effect, use.Sequence, actionAt, castAction) : 0;
                if (dashMoveDelay > 0)
                {
                    var (dashTo, moving) = (landing, castAction);
                    AfterSeconds(player, dashMoveDelay, () =>
                    {
                        if (PlayerActionCurrent(player, moving)) player.Walk.TeleportForSkill(dashTo.X, dashTo.Y, AreaTime(player));
                    });
                }
                else player.Walk.TeleportForSkill(landing.X, landing.Y, lockstep ? actionAt : castAt);
                player.Walk.Face(stand, aim);
            }
            else if (moves && chargeBonus == 0)
            {
                landing = sampledWhirlingBlades?.Landing
                    ?? MovementLanding(player, gem.Effect, stand, aim, use.SkillId, use.Flags);
                player.Walk.TeleportForSkill(landing.X, landing.Y, lockstep ? actionAt : whirlingBlades ? walkAt
                    : castAt);
            }
        }
        CooldownUseTicket? spellUse;
        bool admitted;
        if (leapSkill)
        {
            admitted = TryBeginAttackUse(player, use.SkillId, gem.Effect, requestedAt,
                _ => StartCast(), out spellUse,
                at => (leap = PlanLeapSlam(player, use.SkillId, gem.Effect, m.Walk.Position(at), at,
                    use.Sequence)) is not null,
                use.Sequence, out var beforeLeap);
            if (!admitted)
                await ReconcileRejectedPredictiveLeap(player, gem.Effect, use.Sequence, beforeLeap);
        }
        else if (predictiveWhirl)
        {
            // Sample once under the movement lock. Reserve this slide's duration before StartCast moves the
            // player, so the cast pipeline never rechecks readiness against a later position in the pack.
            using (ProjectileMutation(player))
            {
                double now = ProjectileWorldTime(player);
                double walkAt = Math.Max(requestedAt, now);
                var from = player.Walk.Position(walkAt);
                if (bufferedWhirl is { } input && !ReferenceEquals(input.Binding, m.Binding)) return;
                var point = bufferedWhirl is { } held ? (from.X + held.Offset.X, from.Y + held.Offset.Y)
                    : WhirlingBladesAim(player.Walk, m.Walk, from, now, rawRequestedAt);
                var to = MovementLanding(player, gem.Effect, from, point, use.SkillId, use.Flags);
                travelAt = now;
                sampledWhirlingBlades = (from, point, to, walkAt);
                double duration = WhirlingBladesDuration(StartingAttackSeconds(player, use.SkillId, use.Sequence), from, to);
                admitted = TryBeginCooldownUseCore(player, gem.Effect, CooldownForSkill(player, use.SkillId), false,
                    StartCast, out spellUse, null, true, now, use.SkillId,
                    () => WhirlingBladesStarts(player, use.SkillId, use.Sequence, gem.Effect, from, point, atObject: true),
                    reserveAttack: true, triggered: false, advanceProjectiles: false, attackDuration: duration);
                if (!admitted) ClearShieldChargeFollowUp(player, disable: false);
            }
        }
        else if (resolvedTravel)
            admitted = TryBeginResolvedTravelUse(player, use.SkillId, gem.Effect, use.Flags, requestedAt,
                t => m.Walk.Position(t),
                (acceptedAt, _, resolvedAim, resolvedLanding) =>
                {
                    travelAt = acceptedAt;
                    travelTo = (resolvedAim, resolvedLanding);
                    StartCast();
                }, out spellUse);
        else admitted = TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect,
            gem.Name is null ? null : CooldownForSkill(player, use.SkillId), false,
            StartCast, out spellUse, reserve: !ambush, requestedAt: requestedAt, admit: flicker ? FlickerAdmit : ambush ? () =>
            {
                double t = ProjectileWorldTime(player);
                return FindAmbushTarget(player, gem.Effect, use.TargetId, m.Walk.Position(t), t) is not null
                    && CanPaySkillCost(player, use.SkillId);
            } : ravenous ? () => FindRavenousCorpseLocked(player, default, use.TargetId) is not null
                : detonateDead ? () =>
                {
                    double t = ProjectileWorldTime(player);
                    return DetonateDeadCorpseInReachLocked(player, use.SkillId, gem.Effect,
                        player.Walk.Position(t), m.Walk.Position(t), use.TargetId, t);
                }
                : corpseRaise ? () => TryPlanSummonCorpse(player, use.SkillId, gem.Effect,
                    m.Walk.Position(ProjectileWorldTime(player)), use.TargetId, out _)
                : illusoryWarp ? () =>
                {
                    double t = ProjectileWorldTime(player);
                    return IllusoryWarpLanding(player, player.Walk.Position(t), m.Walk.Position(t)) is not null;
                }
                : IsWhirlingBlades(moveEffect) ? () =>
                {
                    double t = LockstepFrameStartOr(player, ProjectileWorldTime(player));
                    double walkAt = player.Connection.LockstepClient ? t : Math.Max(requestedAt, t);
                    return WhirlingBladesStarts(player, use.SkillId, use.Sequence, gem.Effect,
                        player.Walk.Position(walkAt),
                        m.Walk.Position(t), atObject: true);
                } : null);
        if (!admitted)
        {
            if (gem.Name is not null) ResyncPredictiveBypassCharge(player, use.SkillId, gem.Effect);
            if (noFlickerTarget) await FlickerRefused(player, gem.Name!, flickerFrom);
            else if (ambush) await SendPlayerMana(player, "Ambush: skill refused, cost back");
            else if (ravenous) await SendPlayerMana(player, "Ravenous: skill refused, cost back");
            else if (detonateDead) await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
            else if (corpseRaise) await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
            else if (illusoryWarp) await SendPlayerMana(player, "Illusory Warp: skill refused, cost back");
            return;
        }
        Action? startCharge = null;
        bool spellAcknowledged = false;
        bool spellProjectileRuntime = UsesProjectileRuntime(gem.Effect) || leapSkill || shieldCharge;
        double? immediateSwingAt = leap?.At ?? (immediateAttack || player.Connection.LockstepClient
            ? LockstepScheduledAt(player, castAt) : null);
        bool movedByCast = flickers && landing != stand || moves && chargeBonus == 0 && landing != stand;
        Task<bool>? spellTask = spellProjectileRuntime ? CastGemSkillWithAdmission(player,
            shieldCharge ? start => startCharge = start : null, use.SkillId, stand,
            IsWhirlingBlades(moveEffect) ? landing : aim,
            use.TargetId, sequence: use.Sequence, actionToken: spellUse?.ActionToken ?? castAction, cooldownUse: spellUse,
            swingAt: immediateSwingAt, leap: leap, movedByCast: movedByCast) : null;
        if (shieldCharge && !await spellTask!) return;
        if (spellTask is { IsCompletedSuccessfully: true, Result: false }) return;
        byte[][] ActionRecords()
        {
            Interlocked.Exchange(ref startCharge, null)?.Invoke();
            // A peer resolving the monster again can reverse the dash after it crosses the player.
            // Only the action echo uses ground aim. Combat still owns the original target.
            var echo = aim;
            if (predictiveWhirl)
            {
                // If terrain rules out every equivalent ground ray, place peers at the actual landing.
                if (WhirlingBladesPeerAim(player, use.SkillId, use.Sequence, gem.Effect, stand, aim) is not { } point)
                    return [InstanceProtocol.ActionEnded(player.Id),
                        InstanceProtocol.Teleport(player.Id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ)];
                echo = point;
            }
            var started = InstanceProtocol.ActionStarted(player.Id, stand.X, stand.Y, echo.X, echo.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: predictiveWhirl ? null : use.TargetId);
            if (flickers)
            {
                using (ProjectileMutation(player, phase: "send"))
                {
                    double t = ProjectileWorldTime(player);
                    double walkAt = player.Connection.LockstepClient ? delayActionAt : Math.Max(requestedAt, t);
                    player.Walk.TeleportForSkill(landing.X, landing.Y, walkAt);
                    player.Walk.Face(landing, aim);
                }
                return [started, InstanceProtocol.ActionEnded(player.Id),
                    InstanceProtocol.Teleport(player.Id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ)];
            }
            return [started, InstanceProtocol.ActionEnded(player.Id)];
        }
        bool Acknowledge() => spellAcknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
            () => spellUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, castAction));
        bool predictedMovement = PredictsMovementAction(player, SkillsFor(player).EffectId(gem.Effect), use.Sequence,
            shieldCharge: shieldCharge);
        string ackPrefix = predictedMovement
            ? $"0x01ac predicted {gem.Name} acknowledged"
            : "0x01ab player skill";
        string acknowledgement = $"{ackPrefix} 0x{use.SkillId:x4} cast on monster 0x{use.TargetId:x} "
            + $"({m.Label}) from ({stand.X}, {stand.Y}) to ({aim.X}, {aim.Y}), "
            + $"flags 0x{use.Flags:x4} (t={castAt:0.000})";
        // A charge walked up to its monster: the client's action has run since the walk-up's 0x1ab.
        if (walkedUp && shieldCharge)
        {
            if (Acknowledge())
                Interlocked.Exchange(ref startCharge, null)?.Invoke();
        }
        else if (predictedMovement)
            await Send(player, [], acknowledgement, still: Acknowledge,
                atGate: () => LeapSlamAcknowledgement(player,
                    predictiveWhirl && player.Instance?.PlayersSnapshot.Length is not > 1
                        ? null : [.. ActionRecords().SelectMany(p => p)]));
        else
            await SendWorldRecords(player, player.Id, ActionRecords, acknowledgement, still: Acknowledge);
        if (shieldCharge && !spellAcknowledged) return;
        if (spellAcknowledged && (leap is not null || flameDash && travelTo is not null))
            StartMovementSkillDelay(player, use.Sequence, delayActionAt,
                MovementSkillUseSeconds(player, use.SkillId, gem.Effect, use.Sequence, leap is not null),
                spellUse?.ActionToken ?? castAction);
        if (flickers && spellAcknowledged)
            await FlickerArt(player, gem.Gem, stand, landing);
        if (flicker && spellAcknowledged) await GrantFlickerSpeed(player, use.SkillId);
        if (spellAcknowledged && movedByCast && flameDash)
        {
            var (from, to, dashAction) = (stand, landing, castAction);
            async Task Burn()
            {
                await SendWorldRecord(player, player.Id,
                    FlameDashGroundSegment(player, use.SkillId, gem.Effect, use.Sequence, from, to),
                    $"0x02c8 Flame Dash burning ground ({from.X}, {from.Y}) -> ({to.X}, {to.Y})");
                PlaceFlameDashGround(player, from, to, use.SkillId, gem.Effect, AreaTime(player));
            }
            if (dashMoveDelay > 0)
                AfterAsPlayer(player, dashMoveDelay, async p => { if (PlayerActionCurrent(p, dashAction)) await Burn(); });
            else await Burn();
        }
        if (spellAcknowledged) await SendNativeCooldownRefresh(player);
        else if (ChargeSessions.TryGetValue(player, out var charges)) charges.ReleasePresentation();
        if (leap is { } jump)
            ResyncAfter(player,
                Math.Max(0, jump.At + jump.Timing.End - AreaTime(player)), gem.Name!);
        else if (moves) ResyncAfter(player,
            MovementSeconds(player, gem.Effect, gem.Level, use.SkillId), gem.Name!);
        if (!spellProjectileRuntime && !spellAcknowledged) return;
        if (!spellProjectileRuntime && (!flameDash || movedByCast)) _ = CastGemSkill(player, use.SkillId,
            flicker ? landing : stand, flameDash || IsWhirlingBlades(moveEffect) ? landing : aim, struckId,
            sequence: use.Sequence, actionToken: spellUse?.ActionToken ?? castAction, cooldownUse: spellUse, swingAt: immediateSwingAt,
            movedByCast: movedByCast);
    }

    /// <summary>One Dash whose source, resources, cooldown, displacement and recent events committed together. The past
    /// event is immutable; delayed publication and acknowledgement still require the original owner and source to be
    /// current. They never move, pay or record again.</summary>
    public sealed record DashUseReceipt(Player Player, GameServer.Modding.IModuleLifetime Lifetime,
        ushort SkillId, int Effect, GemSkillIds.Gem Source, int ActionToken, int ProjectileEpoch, double AcceptedAt,
        (int X, int Y) From, (int X, int Y) To,
        SingleUseCooldownState Cooldown, int UseVersion, uint ManaCost, uint LifeCost)
    {
        bool paymentPublished, completed, nativeCommitted;
        public IReadOnlyList<(SingleUseCooldownState State, int Version, ushort Skill)> SharedUses { get; init; } = [];
        public double MovementDuration { get; init; }
        public double SegmentDuration { get; init; }
        public int RepeatCount { get; init; }
        public int ActionInterruption { get; init; } = -1;
        public ushort Flags { get; init; }
        public bool CooldownReset { get; init; }
        public int ResetBaseMilliseconds { get; init; }

        public bool Matches(ushort skillId, int effect) => SkillId == skillId && Effect == effect;

        public bool PublishPayment()
        {
            if (paymentPublished) return false;
            paymentPublished = true;
            return true;
        }

        public bool Complete()
        {
            if (completed) return false;
            completed = true;
            return true;
        }

        public bool ConfirmNativeUse(Player player)
        {
            if (!ReferenceEquals(Player, player)) return false;
            using var mutation = ProjectileMutation(player, advance: false);
            if (nativeCommitted || !CurrentLocked(player)) return false;
            if (CooldownReset)
                Cooldown.SynchronizeNativeReset(SkillId, ResetBaseMilliseconds);
            else
                Cooldown.ConfirmNativeUse(UseVersion, SkillId, synchronizeProgress: false);
            foreach (var (state, version, skill) in SharedUses)
                state.ConfirmNativeUse(version, skill, synchronizeProgress: true);
            nativeCommitted = true;
            return true;
        }

        public bool Current(Player player)
        {
            if (!ReferenceEquals(Player, player)) return false;
            using var mutation = ProjectileMutation(player, advance: false);
            return CurrentLocked(player);
        }

        public bool CurrentLocked(Player player) =>
            ReferenceEquals(Player, player) && CurrentGameRules && ReferenceEquals(Lifetime, CombatLifetime)
            && player.ProjectileActive(ProjectileEpoch) && player.PlayerLife > 0 && !player.Paused
            && player.PendingTransfer is null && player.ActionCount == ActionToken
            && (ActionInterruption < 0 || player.ActionInterruptionGeneration == ActionInterruption)
            && CurrentDashSourceLocked(player, SkillId, Effect, out _)?.Identity == Source;
    }

    // Requirements and their equipment/inactive snapshot are refreshed before the source list's Active filter. A stale
    // panel cache may retain the grant id, but neither an unmet host nor a removed source can admit or revive Dash work.
    static PlayerSkillSource? CurrentDashSourceLocked(Player player, ushort skillId, int effect, out SupportedGem supported)
    {
        supported = new(-1, 1, 0, [], new Dictionary<uint, int>());
        var equipment = ItemsOf(player).EquipmentSnapshot();
        var requirements = CurrentGemRequirements(player, equipment);
        var source = PlayerSkillSourcesAt(CharacterName(player), equipment, requirements.Inactive, LeagueFor(player),
                GrantedSkillsOf(player), WornGrantedSkillsOf(player, equipment))
            .FirstOrDefault(s => s.Id == skillId && s.Effect == effect && s.Active);
        if (source is null || !IsDashMovementEffect(SkillsFor(player).EffectId(effect))) return null;
        supported = SupportedSkillAt(player, skillId, requirements);
        if (supported.Effect != effect || !supported.RequirementsMet
            || ActorSkillInstanceDisabled(player, effect, skillId) is not null
            || AllTravelSkillsDisabled(player, effect) is not null
            || TravelSkillsExceptDashDisabled(player, effect, skillId) is not null
            || WeaponRestricted(player, effect) is not null
            || SkillsFor(player).EffectId(effect) is { } effectId
                && ProjectileDefinition(effectId)?.Unavailable?.Invoke(player) is not null)
            return null;
        return source;
    }

    sealed class DashRefusal
    {
        public ushort Skill;
        public string? Reason;
        public double At;
    }
    static readonly Store<Player, DashRefusal> DashRefusals = new();

    // A held request retries every frame, sometimes with a new cursor cell. Limit only the diagnostic.
    static bool RefuseDash(Player player, ushort skill, (int X, int Y) aim, string reason, double remaining = 0)
    {
        if (!DashRefusals.TryGetValue(player, out var last)) last = DashRefusals.GetOrCreateValue(player);
        double now = AreaTime(player);
        if (last.Skill == skill && last.Reason == reason && now - last.At is >= 0 and < 1) return false;
        (last.Skill, last.Reason, last.At) = (skill, reason, now);
        if (reason == "cost") reason = DashCostRefusal(player, skill);
        string delay = remaining > 0 ? $" ({remaining * 1000:0} ms remaining)" : "";
        Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skill:x4} Dash refused: {reason}{delay} at {aim} (t={now:0.000})");
        return false;
    }

    static string DashCostRefusal(Player player, ushort skill)
    {
        if (SkillCostLocked(player, skill, SupportedSkill(player, skill), out uint mana, out int life, out uint es,
                out uint fromEs, out int rage, out var stats)) return "reservation refused";
        if (es > player.EnergyShield.Current) return "insufficient energy shield";
        if (rage > 0 && player.Rage.Read(ProjectileWorldTime(player), RageStats.Inputs(player, stats.GetValueOrDefault)).Current < rage)
            return "insufficient rage";
        if (mana - fromEs > player.PlayerMana) return "insufficient mana";
        if (life > 0 && life >= player.PlayerLife) return "insufficient life";
        return "payment refused";
    }

    // Dash admission is its own transaction because unlike the ordinary cooldown ticket its movement is part of the
    // accepted use. Resolve the exact current source, landing, readiness and cost first; only then spend cooldown and
    // resources and commit displacement plus its original-time recents in the same Monsters critical section.
    public static bool TryCommitDashUse(Player player, ushort skillId, int effect, (int X, int Y) aim,
        out DashUseReceipt? receipt, double? requestedAt = null, bool beginAction = true, ushort flags = 0)
    {
        receipt = null;
        using (ProjectileMutation(player))
        {
            using var sourceAdmission = AscendancyPolicies.Enter(player, player.Character.MainAscendancy.Selection);
            if (!CurrentGameRules || player.Closed || player.LeavingArea || player.RageRetired || player.PendingTransfer is not null)
                return RefuseDash(player, skillId, aim, "inactive player or area");
            if (player.PlayerLife == 0) return RefuseDash(player, skillId, aim, "dead");
            if (player.Paused) return RefuseDash(player, skillId, aim, "paused");
            if (InTown(player)) return RefuseDash(player, skillId, aim, "in town");
            if (requestedAt is double asked && PlayerActionBlocked(player, asked, AreaTime(player)))
                return RefuseDash(player, skillId, aim, "action blocked");
            var source = CurrentDashSourceLocked(player, skillId, effect, out var supported);
            if (source is null) return RefuseDash(player, skillId, aim, "no active source");
            var playerStats = CharacterPlayerStats(player);
            var cooldown = CooldownPlan(player, supported, playerStats);
            int key = CooldownKey(player, effect, skillId);
            bool quickDodge = IsDashEffect(SkillsFor(player).EffectId(effect));
            int repeatCount = quickDodge ? DashRepeatCount(player, skillId, effect, supported.Stats, playerStats) : 0;
            double acceptedAt;
            if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame)
            {
                StepWalkers(player, frame.Start);
                acceptedAt = quickDodge ? LockstepScheduledAt(player, frame.Start) : frame.Start;
            }
            else
                acceptedAt = ProjectileWorldTime(player);
            if (!TryDashLanding(player, effect, aim, out var from, out var to, acceptedAt, skillId, flags))
                return RefuseDash(player, skillId, aim, "blocked landing");
            if (cooldown is not { } plan) return RefuseDash(player, skillId, aim, "no cooldown plan");
            if (!CanPaySkillCost(player, skillId)) return RefuseDash(player, skillId, aim, "cost");
            var state = CooldownStateLocked(player, key, plan, acceptedAt);
            double readyAt = player.SkillReadyAt.GetValueOrDefault(key);
            if (!state.Ready || acceptedAt < readyAt)
                return RefuseDash(player, skillId, aim, "cooldown", Math.Max(state.RemainingSeconds, readyAt - acceptedAt));
            var peers = SharedCooldownPeers(player, effect, key, plan, acceptedAt);
            if (!PayMana(player, skillId, out uint manaCost, out uint lifeCost))
                return RefuseDash(player, skillId, aim, "payment refused");

            // Nothing below can refuse: payment, cooldown use, action, displacement and recents are one commit.
            if (DashRefusals.TryGetValue(player, out var last)) last.Reason = null;
            state.Refresh(acceptedAt, plan.RecoveryRate);
            state.Capacity(plan.Uses);
            bool cooldownReset = CooldownResetTriggered(player, effect, skillId, AreaRng(player));
            if (!cooldownReset)
            {
                _ = state.TryUse(acceptedAt, plan);
                if (SkillsFor(player).EffectId(effect) == QuickstepEffect)
                    state.ApplyUseRecoveryBonus(acceptedAt, state.UseVersion,
                        QuickstepRecoveryBonus(player, supported.Stats, from, acceptedAt));
            }
            player.SkillReadyAt[key] = acceptedAt + state.RemainingSeconds;
            var sharedUses = cooldownReset ? [] : SpendSharedCooldownPeers(player, key, effect, skillId, plan, acceptedAt, peers);
            int action = beginAction ? BumpPlayerAction(player) : player.ActionCount;
            double dashDuration = SkillsFor(player).CastTimeMs(effect) / 1000.0 / PlayerActionFactor(player);
            if (quickDodge)
            {
                player.Walk.SlideToRoundedCell(from, to, dashDuration, acceptedAt);
                player.LandingUntil = Math.Max(player.LandingUntil, acceptedAt + dashDuration);
            }
            else
            {
                if (beginAction) player.Walk.Order(from.X, from.Y, acceptedAt);
                player.Walk.TeleportForSkill(to.X, to.Y, acceptedAt);
            }
            PhaseRunOnSkillUse(player, skillId);
            WitheringStepOnSkillUse(player, skillId);
            RecordAcceptedGemUseAt(player, effect, to, acceptedAt, manualSkill: skillId, manaCost: manaCost);
            if (player.ProjectileRuntime is { Active: true } stormRuntime) stormRuntime.StormOrbOnLightningUse(effect, acceptedAt);
            if (CastingSpell(player, effect) && !SkillsFor(player).IsInstant(effect))
                RecordNonInstantSpellUseLocked(player, effect, acceptedAt);
            RecordActiveSkillImmunity(player, action, supported.Stats, acceptedAt,
                quickDodge ? dashDuration * (1 + repeatCount) : dashDuration);
            receipt = new(player, CombatLifetime!, skillId, effect, source.Identity, action, player.ProjectileEpoch,
                acceptedAt, from, to, state, state.UseVersion, manaCost, lifeCost)
            {
                SharedUses = sharedUses,
                MovementDuration = quickDodge ? dashDuration * (1 + repeatCount) : 0,
                SegmentDuration = quickDodge ? dashDuration : 0,
                RepeatCount = repeatCount,
                ActionInterruption = player.ActionInterruptionGeneration,
                Flags = flags,
                CooldownReset = cooldownReset,
                ResetBaseMilliseconds = cooldownReset ? plan.BaseMilliseconds : 0,
            };
            return true;
        }
    }

    internal static int DashRepeatCount(Player player, ushort skillId, int effect,
        IReadOnlyDictionary<uint, int> skillStats, IReadOnlyDictionary<uint, int> playerStats) =>
        Math.Clamp(SpellRepeats(player, skillId, effect, k =>
            k == Stat.DisableSkillRepeats
                ? skillStats.GetValueOrDefault(k) | playerStats.GetValueOrDefault(k)
                : ActorScale.Saturate((long)skillStats.GetValueOrDefault(k) + playerStats.GetValueOrDefault(k))), 0, 4);

    static async Task RunDashRepeats(Player player, DashUseReceipt dash, (int X, int Y) originalAim)
    {
        try
        {
            var previousLanding = dash.To;
            for (int r = 1; r <= dash.RepeatCount; r++)
            {
                double segmentAt = dash.AcceptedAt + r * dash.SegmentDuration;
                if (!await WaitProjectileTime(player, segmentAt, dash.ProjectileEpoch)) return;
                using (ProjectileMutation(player))
                {
                    if (!dash.CurrentLocked(player)) return;
                    double now = ProjectileWorldTime(player);
                    if (PlayerActionBlocked(player, now, now)) return;
                    var repeatAim = DashRepeatAim(player.Layout, previousLanding, dash.From, originalAim);
                    if (!TryDashLandingFrom(player, dash.Effect, previousLanding, repeatAim, out var nextTo,
                            dash.SkillId, dash.Flags))
                        return;
                    player.Walk.SlideToRoundedCell(previousLanding, nextTo, dash.SegmentDuration, segmentAt);
                    player.LandingUntil = Math.Max(player.LandingUntil, segmentAt + dash.SegmentDuration);
                    previousLanding = nextTo;
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    static async Task<bool> AcknowledgeDashUse(Player player, DashUseReceipt dash, (int X, int Y) aim,
        ushort sequence, string name, int level, uint? targetId)
    {
        bool acknowledged = false;
        await SendWorldRecords(player, player.Id, () =>
        {
            if (!(acknowledged = dash.ConfirmNativeUse(player))) return null;
            // 0x141b41145 projects the full distance, applies reverse and traces terrain from the aim.
            // Re-projecting the rounded landing can change that line. In lockstep freeze an object aim
            // too: 0x14219aa10 would otherwise replace it with the target's cell at playback.
            // 0x1ac balances the pending count and does not stop a lockstep Dash (protocol/07 §6).
            return [InstanceProtocol.ActionStarted(player.Id, dash.From.X, dash.From.Y, aim.X, aim.Y,
                dash.SkillId, sequence, dash.Flags, targetObjectId: player.Connection.LockstepClient ? null : targetId),
                InstanceProtocol.ActionEnded(player.Id)];
        }, $"0x01ab player skill 0x{dash.SkillId:x4} {name}: accepted from {dash.From} to {dash.To}, aim {aim} (t={dash.AcceptedAt:0.000})");
        if (!acknowledged) return false;
        ResyncAfter(player, Math.Max(dash.MovementDuration, MovementSeconds(player, dash.Effect, level, dash.SkillId)), name);
        await SendNativeCooldownRefresh(player);
        if (dash.RepeatCount > 0 && dash.SegmentDuration > 0)
            _ = AreaFrames.Start(() => RunDashRepeats(player, dash, aim));
        return true;
    }

    static int QuickstepRecoveryBonus(Player player, IReadOnlyDictionary<uint, int> stats, (int X, int Y) from, double now)
    {
        bool any = false;
        foreach (var (_, enemy) in player.Area.MonstersNear(from, PresenceRadius))
        {
            if (!QuickstepEnemy(enemy) || Dist(enemy.Walk.Position(now), from) > PresenceRadius) continue;
            if (enemy.Rarity == MonsterRarity.Unique)
                return stats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctWhenAUniqueEnemyInYourPresence);
            any = true;
        }
        return any ? 0 : stats.GetValueOrDefault(Stat.CooldownRecoveryRatePlusPctIfNoEnemiesInYourPresence);
    }

    public static async Task<bool> PublishDashUse(Player player, DashUseReceipt receipt)
    {
        bool sendCost;
        using (ProjectileMutation(player, advance: false))
        {
            if (!receipt.CurrentLocked(player)) return false;
            sendCost = receipt.PublishPayment() && (receipt.ManaCost > 0 || receipt.LifeCost > 0);
        }
        if (sendCost)
            await SendSkillCost(player, receipt.LifeCost,
                $"0x01b1 player cost {player.PlayerMana} mana, {player.PlayerLife} life " +
                $"(-{receipt.ManaCost} mana, -{receipt.LifeCost} life for Dash) (t={receipt.AcceptedAt:0.000})");
        using (ProjectileMutation(player, advance: false))
        {
            if (!receipt.CurrentLocked(player) || !receipt.Complete()) return false;
            if (SkillsFor(player).IsTravel(receipt.Effect))
                QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel);
        }
        if (!receipt.Current(player)) return false;
        foreach (var handler in GameEvents.SkillCastAt.For(player))
            if (handler(player, SkillsFor(player).EffectId(receipt.Effect), receipt.SkillId, receipt.To,
                    () => receipt.Current(player)) is not null)
                break;
        _ = GameEvents.RunSkillCast(player, SkillsFor(player).EffectId(receipt.Effect), receipt.SkillId,
            receipt.From, () => receipt.Current(player));
        return receipt.Current(player);
    }

    // A gem skill's cast: Righteous Fire puts its buff on, any other skill launches its projectile (if it has one). False when
    // it was refused (cooldown, mana), so its use is not confirmed to the client. An attack's timer, hit and release
    // count from swingAt when its swing began before now (a lockstep walk-up's goal frame, CastOn), else from now.
    public static Task<bool> CastGemSkill(Player player,
        ushort skillId, (int X, int Y) from, (int X, int Y) to, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, bool locationInstant = false,
        DashUseReceipt? dashReceipt = null, double? swingAt = null, LeapSlam.Use? leap = null, Action? guardStart = null,
        bool movedByCast = false) =>
        CastGemSkillWithAdmission(player, null, skillId, from, to, targetId, sequence, actionToken, cooldownUse,
            locationInstant, dashReceipt, swingAt, leap, guardStart, movedByCast);

    // The damage source of a player's skill use, for the DPS breakdown: a base action's name (the default attack), else
    // the name of the gem (or transfigured gem) whose effect the skill plays, else its id.
    // Unobserved (no mod listens to a damage event) it is the default source, without the name lookups.
    static DamageSource SkillDamageSource(Player player, ushort skillId, string kind = "hit") =>
        !DamageSourceScope.Observed ? default
            : new(kind, SkillsFor(player).ActionName(skillId) ?? GemSkillName(player,
                skillId) ?? skillId.ToString("x4"));

    static Dictionary<int, string>? gemNamesByEffect;

    static string? GemSkillName(Player player, ushort skillId)
    {
        if (Program.Items is not { } items) return null;
        var names = Volatile.Read(ref gemNamesByEffect);
        if (names is null)
        {
            names = [];
            foreach (var type in items.All)
                if (items.Gem(type) is { } gem)
                    foreach (var variant in gem.Variants)
                        if (variant.Effect >= 0) names.TryAdd(variant.Effect, variant.Name);
            Volatile.Write(ref gemNamesByEffect, names);
        }
        return names.TryGetValue(SupportedSkill(player, skillId).Effect, out var name) ? name : null;
    }

    static IDisposable EnterSkillDamageSource(Player player, ushort skillId)
    {
        return DamageSourceScope.Enter(SkillDamageSource(player, skillId));
    }

    static Task<bool> CastGemSkillWithAdmission(Player player, Action<Action>? onShieldChargeReady,
        ushort skillId, (int X, int Y) from, (int X, int Y) to, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, bool locationInstant = false,
        DashUseReceipt? dashReceipt = null, double? swingAt = null, LeapSlam.Use? leap = null, Action? instantBuffStart = null,
        bool movedByCast = false, bool deferMineDetonation = false, ushort flags = 0)
    {
        // Scope the skill's damage source; the cast task copies this context, so delayed projectiles keep it.
        using var _scope = EnterSkillDamageSource(player, skillId);
        return ExecuteGemSkillCastAsync(new SkillCastContext
        {
            Player = player, SkillId = skillId, From = from, To = to, TargetId = targetId, Sequence = sequence, Flags = flags,
            ActionToken = actionToken, CooldownUse = cooldownUse, LocationInstant = locationInstant,
            DashReceipt = dashReceipt, SwingAt = swingAt, Leap = leap, MovedByCast = movedByCast,
            OnShieldChargeReady = onShieldChargeReady, InstantBuffStart = instantBuffStart, DeferMineDetonation = deferMineDetonation,
        });
    }

    // Record only after payment/cooldown/effect admission. The instant-location path calls this after its own
    // final 0x1ce at-gate commit, so a stale or cancelled Frostblink cannot activate a recent event.
    static (int X, int Y)? RecordAcceptedGemUse(Player player, int effect, (int X, int Y) aim, bool activated = true,
        ushort? manualSkill = null, SkillCriticalRoll? criticalRoll = null, bool triggered = false, uint manaCost = 0) =>
        RecordAcceptedGemUseAt(player, effect, aim, AreaTime(player), activated, manualSkill, criticalRoll, triggered, manaCost);

    const string UsedTravelSkillRecently = "used_travel_skill";

    const string NonInstantCastHistory = "non_instant_cast_history";
    internal static readonly uint NonInstantAttackMore = Stat.Of("virtual_attack_hit_damage_+%_final");

    static void RecordNonInstantSpellUseLocked(Player player, int effect, double now)
    {
        player.RecentEvents.RecordIndexed(NonInstantCastHistory, effect, now, RecentEvents.EightSecondWindow);
        if (player.StatSourcesCache?.Sources is { } sources
            && (sources.GetValueOrDefault(Stat.CastSpeedPlusPctPerNumUniqueSpellsCastRecently) != 0
                || sources.GetValueOrDefault(Stat.InquisitorAttackDamagePlusPctFinalPerNonInstantSpellCastIn8SecondsMax30Pct) != 0))
            MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    internal static (int X, int Y)? RecordAcceptedGemUseAt(Player player, int effect, (int X, int Y) aim, double acceptedAt,
        bool activated = true, ushort? manualSkill = null, SkillCriticalRoll? criticalRoll = null, bool triggered = false, uint manaCost = 0)
    {
        RecordUsedSkillLocked(player, acceptedAt, effect, activated, manualSkill, triggered, manaCost);
        bool movement = SkillsFor(player).IsMovement(effect);
        if (movement)
        {
            player.RecentEvents.Record(StatConditions.UsedMovementSkill, acceptedAt);
            var movementStats = activated ? PlayerStatValues(player) : null;
            if (movementStats?.GetValueOrDefault(Stat.GainArcaneSurgeOnMovementSkillUse) > 0)
                GainArcaneSurgeLocked(player, acceptedAt);
            // Also the Labyrinth hazard totem's aura (MapLabyrinthTotems): a share of life and energy shield, through the same self hit.
            int physical = (movementStats?.GetValueOrDefault(Stat.SelfPhysicalDamageOnMovementSkillUse) ?? 0)
                + (activated ? MapLabyrinthTotems.MovementDamage(player, acceptedAt) + BindingRelicDamage(player, acceptedAt) : 0);
            if (physical > 0)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                if (player.PlayerLife == 0) return null;
                ApplySelfHitLocked(player, DamagePacket.Of(DamageType.Physical, physical, physical), acceptedAt);
                var session = ProjectilesFor(player);
                if (player.PlayerLife == 0)
                {
                    int deathEpoch = player.IncomingHitEpoch;
                    session.Enqueue(() => PlayerDiedAtEpoch(player, "death from movement skill self-damage", deathEpoch));
                    return null;
                }
                player.Frames.Area?.Life.Changed(player);
                if (player.Frames.Area is null)
                    session.World(player.Id, PlayerLifeUpdate(player), "life after movement skill self-damage");
                ReleaseDamageTakenTriggers(player, session);
            }
        }
        if (SkillsFor(player).IsTravel(effect))
        {
            player.RecentEvents.Record(UsedTravelSkillRecently, acceptedAt);
            if (activated && !triggered) RecordTravelCriticalUse(player, criticalRoll);
        }
        if (movement && IsDashEffect(SkillsFor(player).EffectId(effect)))
            player.RecentEvents.Record(StatConditions.UsedDash, acceptedAt);
        if (SkillsFor(player).HasType(effect, "Fire"))
            player.RecentEvents.Record(StatConditions.UsedFireSkill, acceptedAt);
        if (SkillsFor(player).HasType(effect, "Cold"))
            player.RecentEvents.Record(StatConditions.UsedColdSkill, acceptedAt);
        if (SkillsFor(player).IsSpell(effect))
        {
            player.RecentEvents.Record("cast_spell", acceptedAt);
            if (activated && manualSkill is ushort spellSkill && !SkillsFor(player).IsAttack(effect))
                QueueMaloneySpellCast(player, spellSkill, aim);
        }
        if (SkillsFor(player).IsAttack(effect))
        {
            player.RecentEvents.Record("attacked", acceptedAt);
            RecordFanaticismAttack(player, acceptedAt);
            if (activated && manualSkill is ushort attack && !IsTotemSkill(player, attack))
            {
                TriggerStormCascade(player, aim);
                if (PlacedKind(SupportedSkill(player, attack)) is (false, false))
                    TriggerItemBowAttacksLocked(player, attack, effect, aim, acceptedAt);
            }
        }
        if (SkillsFor(player).HasType(effect, "Mark"))
            player.RecentEvents.Record("cast_a_mark_spell", acceptedAt);
        if (SkillsFor(player).HasType(effect, "Minion"))
            player.RecentEvents.Record(StatConditions.UsedMinionSkill, acceptedAt);
        if (SkillsFor(player).IsBrand(effect))
            RecordBrandSkillUsedLocked(player, acceptedAt);
        SpiritBurstOnSkillUse(player, aim, acceptedAt);
        TriggerCraftedWeaponSpells(player, aim, acceptedAt);
        TriggerWeaponTornado(player, effect, aim, acceptedAt);
        TriggerCrucibleWeaponSkillsLocked(player, effect, aim, acceptedAt);
        TriggerVoidGazeOnSkillUse(player, aim, acceptedAt);
        if (!activated || manualSkill is not ushort skill) return null;
        TryTriggerShadeFormOnChestSkillUse(player, skill, acceptedAt);
        TryTriggerBrineTorrent(player, skill, effect, aim, acceptedAt);
        return TryTriggerSocketedFlameDash(player, skill, effect, aim);
    }

    // Lockstep instant replies join the ordinary action sequence. At 0x14219c1f0, flag 0x100 reaches
    // 0x141e98bb0 and suppresses local action-event dispatch; 0x20 is only the transported target marker.
    public static byte[] PlayerInstantAction(Player player, ushort skill, (int X, int Y) aim, uint? target = null)
    {
        return InstanceProtocol.InstantAction(player.Id, skill, aim.X, aim.Y, target,
            player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0);
    }

    // An instant skill (C→S 0x191): its effect, then S→C 0x1ce, which has the client run the skill's action without animation
    // and consume a use of it: the skill bar's cooldown starts (the tooltip showed the cooldown, the bar did not run it).
    public static Task UseInstantSkill(Player player,
        ushort skillId, uint targetId, (int X, int Y) at)
        => UseInstantSkill(player, skillId, targetId, at, null);

    static async Task UseInstantSkill(Player player,
        ushort skillId, uint? targetId, (int X, int Y) at, (int X, int Y)? aim)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        string? effectId = gem.Name is not null ? SkillsFor(player).EffectId(gem.Effect) : null;
        bool guard = effectId is not null && GuardSpellEffect(effectId);
        bool focus = effectId == FocusEffect;
        bool detonateMines = IsMineDetonation(effectId);
        if (gem.Name is not null && GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return;
        if (gem.Name is not null && targetId is uint target && InstantLocationSkill.Supported(SkillsFor(player), gem.Effect))
        {
            await UseInstantSkillAtLocation(player, skillId, default, target);
            return;
        }
        if (gem.Name is null || !ObjectInstantSupported(player, gem.Effect, skillId)) return;
        var cooldownPlan = CooldownForSkill(player, skillId);
        bool signalPrey = SkillsFor(player).EffectId(gem.Effect) == "SignalPrey";
        int epoch;
        epoch = player.ProjectileEpoch;
        if (!player.ProjectileActive(epoch) || player.Paused || !player.Connection.PlayerSent || player.PendingTransfer is not null) return;
        if (detonateMines)
        {
            using (ProjectileMutation(player, advance: false))
                if (!CanDetonateMines(player)) return;
        }
        if (!TryBeginSkillCooldownUse(player, skillId, gem.Effect,
            cooldownPlan,
            true, () => { }, out var cooldownUse,
            admit: signalPrey && targetId is > 0 ? () => SignalPreyTargetAvailable(player, targetId.Value) : null))
        {
            // A press the running guard refuses still made the client predict a sweep of its own; a zero-rate entry
            // that follows it freezes it, as the accepted path's does behind the instant action (issue #1127).
            if (guard)
                _ = player.Frames.Run(() => Send(player, [],
                    "0x02bc guard cooldown re-held after a refused press",
                    atGate: () => HeldGuardCooldownRefresh(player)));
            return;
        }
        // The guard starts after the instant action, so the action's record carries no guard work before it and the
        // guard's one lock entry goes out right behind it (StartGuard publishes it).
        Action? instantBuffStart = guard
            ? () =>
            {
                var session = ProjectilesFor(player);
                StartTriggeredGuard(player, session, skillId, AreaTime(player), cooldownUse?.CooldownReset == true);
            }
            : focus ? () => StartFocus(player, skillId, aim ?? at) : null;
        if (await CastGemSkillWithAdmission(player, null, skillId, at, aim ?? at, targetId ?? 0, cooldownUse: cooldownUse,
                instantBuffStart: instantBuffStart, deferMineDetonation: detonateMines))
        {
            // A guard's cooldown is server-owned and held at full while its buff runs. Publish that held rate-0 entry
            // before the instant action: the client skips its press prediction (startCooldown) when a zero-rate entry
            // already exists, so the bar's ring does not sweep before the freeze (issue #1127). The instant action's
            // native use refresh then briefly restores the recovery rate, which StartTriggeredGuard's held entry behind
            // it freezes again; the remaining time stays full throughout, so neither flicker moves the ring.
            if (guard && cooldownUse?.CooldownReset != true
                && GuardCooldownPreEntry(player, skillId, gem.Effect) is { Length: > 0 } preEntry)
                await SendOwnWorldRecord(player, preEntry, "0x02bc guard cooldown held before its instant action");
            bool committed = false;
            await SendWorldRecord(player, player.Id, [],
                $"0x01ce player skill 0x{skillId:x4}: instant action (its use and cooldown)",
                atGate: () =>
                {
                    if (!player.ProjectileActive(epoch) || player.PlayerLife <= 0 || player.Paused
                        || ActorSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return null;
                    if (detonateMines)
                    {
                        using (ProjectileMutation(player, advance: false))
                        {
                            if (!CanDetonateMines(player)) return null;
                            if (cooldownUse?.CommitNativeUse(player, skillId) == false) return null;
                            DetonateMinesLocked(player, AreaTime(player), aim ?? at, skillId);
                        }
                        committed = true;
                        return PlayerInstantAction(player, skillId, aim ?? at, targetId);
                    }
                    if (cooldownUse?.CommitNativeUse(player, skillId) == false) return null;
                    committed = true;
                    return PlayerInstantAction(player, skillId, aim ?? at, targetId);
                });
            if (committed) instantBuffStart?.Invoke();
            await SendNativeCooldownRefresh(player);
            // The client's own use refresh may run after the guard's held entry: S→C 0x1ce waits for the area frame
            // while the held send goes out at once, so the action consumes that entry and starts its sweeping
            // prediction with nothing left to freeze it (live 2026-11-25: the ring swept through a whole buff and
            // restarted when it ended). Publish the held entry again once that refresh has run; a zero-rate entry
            // that follows the prediction freezes it without restarting its animation (#1127).
            if (guard && committed)
                _ = Task.Delay(4 * FrameMs + 16).ContinueWith(_ =>
                {
                    if (player.Closed || player.LeavingArea || !player.ProjectileActive(epoch)) return;
                    _ = player.Frames.Run(() => Send(player, [],
                        "0x02bc guard cooldown re-held after its instant action",
                        atGate: () => HeldGuardCooldownRefresh(player)));
                });
        }
    }

    static bool ObjectInstantSupported(Player player, int effect, ushort skillId) =>
        InstantLocationSkill.ObjectTargetSupported(SkillsFor(player), effect) || InPlaceSelfBuff(player, effect)
        // Blasphemy makes its linked hex an instant reservation without changing the base effect's types.
        || CurseCatalog.Hex(SkillsFor(player).EffectId(effect))
            && SupportedSkill(player, skillId).Supports.Any(s => IsBlasphemySupport(s.Effect.Id))
        // The client's 0x2064 (skill_is_instant) is what EffectStats publishes from IsInstant; reading the type here
        // skips a full supported-skill stat build (51 ms on a live press, measured 2026-11-18).
        || !SkillsFor(player).IsMovement(effect) && (SkillsFor(player).IsInstant(effect)
            // Vaal Immortal Call has a 0 cast time but no Instant active-skill type (only InstantShiftAttackForLeftMouse),
            // so accept the instant request (0x191) for it as well as the ordinary cast.
            || VaalImmortalCallSpell(player, effect));

    public static async Task UseInstantSkillAtLocation(Player player, ushort skillId, (uint X, uint Y) aim, uint? targetObjectId = null)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gem.Name is null || GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return;
        if (!InstantLocationSkill.Supported(SkillsFor(player), gem.Effect))
        {
            // A self buff aimed at empty ground uses 0x190 too; it still applies at its caster.
            string? effect = SkillsFor(player).EffectId(gem.Effect);
            if (IsMineDetonation(effect) || effect == FocusEffect)
            {
                if (aim.X < player.Layout.GridW && aim.Y < player.Layout.GridH)
                    await UseInstantSkill(player, skillId, null, player.Walk.Position(AreaTime(player)), ((int)aim.X, (int)aim.Y));
            }
            else if (ObjectInstantSupported(player, gem.Effect, skillId))
                await UseInstantSkill(player, skillId, player.Id, player.Walk.Position(AreaTime(player)));
            return;
        }
        // This instant request moves the player. A trap, mine or totem owns its own cast instead.
        if (!PlayerCastsTravelSkill(SupportedSkill(player, skillId))) return;
        var own = SkillsFor(player).EffectStats(gem.Effect, gem.Level, gem.Quality).ToDictionary(kv => kv.Item1, kv => kv.Item2);
        int epoch;
        (int X, int Y) from, to;
        // GemSkills places the skill's own stat over the player's; use the same inputs for native distance resolution.
        Func<uint, int> CurrentStats()
        {
            var playerStats = FinalPlayerStats(player).ToDictionary(kv => kv.Item1, kv => kv.Item2);
            return name => name is var k ? own.TryGetValue(k, out int value) ? value : playerStats.GetValueOrDefault(k) : 0;
        }
        epoch = player.ProjectileEpoch;
        bool monsterTarget = false;
        if (targetObjectId is uint target)
        {
            if (!InstantLocationSkill.TryResolveObject(player, epoch, target, InTown(player), CurrentStats(),
                out from, out to, out _, out monsterTarget)) return;
        }
        else if (!InstantLocationSkill.TryResolve(player, epoch, aim, InTown(player), CurrentStats(), out from, out to)) return;
        CooldownUseTicket? cooldownUse = null;
        (uint Mana, uint Life)? directPaid = null;
        SkillCriticalRoll? travelCritical = null;
        bool accepted = false;
        // Keep the raw aim: IceDash resolves it from the client's position when 0x1ce runs. Sending an already rounded
        // endpoint can normalize a short diagonal twice and move another cell. Resolve the server copy at this gate too,
        // and only reserve cooldown/pay cost after the final endpoint is validated so a failed gate never spends resources.
        await SendWorldRecord(player, player.Id, [],
            $"0x01ce player skill 0x{skillId:x4}: instant {(targetObjectId is uint id ? $"on 0x{id:x}" : $"location ({aim.X}, {aim.Y})")}", atGate: () =>
            {
                using (ProjectileMutation(player))
                {
                    var current = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
                    if (current != gem || InTown(player) || player.PlayerLife == 0
                        || GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return null;
                    (int X, int Y) rawAim;
                    bool lockstepFrame = player.Connection.LockstepClient && player.Connection.LockstepFrame is not null;
                    double acceptedAt;
                    if (lockstepFrame)
                    {
                        acceptedAt = player.Connection.LockstepFrame!.Value.Start;
                        StepWalkers(player, acceptedAt);
                    }
                    else
                    {
                        acceptedAt = ProjectileWorldTime(player);
                        // A blink replaces the entire walk. Resolve its last body checks first, or the
                        // landing can be measured from a cell the walker could never enter.
                        if (!player.Connection.LockstepClient && IsMonsterRunner(player) && player.Walk.ArrivesAt > player.WalkersSteppedTo)
                            StepWalkers(player, acceptedAt);
                    }
                    from = player.Walk.Position(acceptedAt);
                    if (targetObjectId is uint target)
                    {
                        if (!InstantLocationSkill.TryResolveObjectAt(player, epoch, target, InTown(player), CurrentStats(),
                            acceptedAt, out from, out to, out rawAim, out monsterTarget)) return null;
                    }
                    else
                    {
                        if (!InstantLocationSkill.TryResolveAt(player, epoch, aim, InTown(player), CurrentStats(),
                            acceptedAt, out from, out to)) return null;
                        rawAim = ((int)aim.X, (int)aim.Y);
                    }
                    var cooldownPlan = CooldownForSkill(player, skillId);
                    if (!TryBeginCooldownUseCore(player, gem.Effect, cooldownPlan, instant: true, () => { },
                        out cooldownUse, actionToken: null, reserve: true, requestedAt: null, skillId: skillId,
                        admit: null, reserveAttack: false, triggered: false, advanceProjectiles: false)) return null;
                    if (cooldownUse is null && PaysOnUse(player, skillId, gem.Effect))
                    {
                        if (!PayMana(player, skillId, out uint mana, out uint life)) return null;
                        directPaid = (mana, life);
                    }
                    if (cooldownUse?.CommitNativeUse(player, skillId) == false) return null;
                    if (!player.Connection.LockstepClient && player.Walk.ArrivesAt > acceptedAt)
                        BlinkWalks.AddOrUpdate(player, new(epoch, player.ActionCount, System.Diagnostics.Stopwatch.GetTimestamp(), rawAim));
                    player.Walk.TeleportForSkill(to.X, to.Y, acceptedAt);
                    if (player.Connection.LockstepClient && InAreaFrame(player))
                        LockstepBlinkFrames.AddOrUpdate(player, new(player.Area, player.Connection.ServerFrame));
                    if (cooldownUse is { } blink) FinishFrostblinkCooldown(player, skillId, blink, from, to);
                    ChargesOnSkillUse(player, gem.Effect, false, to, skillId);
                    PhaseRunOnSkillUse(player, skillId);
                    WitheringStepOnSkillUse(player, skillId);
                    accepted = true;
                    var roll = new SkillCriticalRoll(0);
                    RecordAcceptedGemUseAt(player, gem.Effect, to, acceptedAt, manualSkill: skillId, criticalRoll: roll,
                        manaCost: (cooldownUse?.Paid ?? directPaid)?.Mana ?? 0);
                    if (roll.Forced) travelCritical = roll;
                    return PlayerInstantAction(player, skillId, rawAim, monsterTarget ? targetObjectId : null);
                }
            });
        if (accepted)
        {
            SyncLandingBlockers(player, "Frostblink", epoch, blink: true);
            var paid = cooldownUse?.Paid ?? directPaid;
            if (paid is { } spent && (spent.Mana > 0 || spent.Life > 0))
                await SendSkillCost(player, spent.Life,
                    $"0x01b1 player cost {player.PlayerMana} mana, {player.PlayerLife} life (-{spent.Mana} mana, -{spent.Life} life for {gem.Name}) (t={AreaTime(player):0.000})");
            if (player.PlayerLife == 0) return;
            if (SkillsFor(player).IsTravel(gem.Effect)) { QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel); LoyaltyTravelSkillTriggered(player); }
            var distiller = await ConsumeMasterDistillerAsync(player, channelled: SkillsFor(player).IsChannelled(gem.Effect));
            using var distillerScope = distiller.Any ? new MasterDistillerScope(new(player, skillId, distiller)) : null;
            await FrostblinkAreas(player, gem, from, to, cooldownUse, triggeredCurrent: null, criticalRoll: travelCritical);
            await SendNativeCooldownRefresh(player);
        }
    }

    static bool PlayerCastsTravelSkill(SupportedGem gem) =>
        gem.Stats.GetValueOrDefault(Stat.IsTotem) == 0
        && !gem.Supports.Any(s => s.Effect.Added.Any(type => type is 25 or 32 or 35));

    // Input can contain a new Move press after the blink, or a release before the action pass.
    // On lockstep clients same-frame Moves are deferred by one frame, so the Move emitted on or after
    // IceDash's frame can interrupt its cooldown sweep.
    sealed record PendingBlink(long Frame, CooldownUseTicket Use);
    sealed record BlinkFrame(GameArea Area, long Frame);
    static readonly RuleTable<Player, PendingBlink> PendingBlinks = new();
    static readonly RuleTable<Player, BlinkFrame> LockstepBlinkFrames = new();

    static void FinishFrostblinkCooldown(Player player, ushort skillId, CooldownUseTicket blink,
        (int X, int Y) from, (int X, int Y) to) =>
        FinishFrostblinkCooldown(player, skillId, blink,
            FrostblinkRecoveryBonus(player, skillId, blink.Effect, from, to));

    // Applies IceDash's nearby-enemy recovery percentage to the cooldown ticket. Zero bonus is still applied so
    // ticket-backed trigger paths keep the same SkillReadyAt synchronization as manual/Automation Frostblink.
    static void ApplyFrostblinkCooldownRecovery(Player player, ushort skillId, CooldownUseTicket blink, int recoveryBonus)
    {
        if (blink is { CooldownReset: false, State: { } cooldown })
        {
            double now = AreaTime(player);
            cooldown.ApplyUseRecoveryBonus(now, blink.UseVersion, recoveryBonus);
            player.SkillReadyAt[CooldownKey(player, blink.Effect, skillId)] = now + cooldown.RemainingSeconds;
        }
    }

    // Manual instant/Automation Frostblink: apply the recovery and defer the native refresh until the delimiter
    // frame has passed. Triggered ticket callers already own one refresh, so they use ApplyFrostblinkCooldownRecovery.
    static void FinishFrostblinkCooldown(Player player, ushort skillId, CooldownUseTicket blink, int recoveryBonus)
    {
        ApplyFrostblinkCooldownRecovery(player, skillId, blink, recoveryBonus);
        DeferFrostblinkRefresh(player, blink);
    }

    // Ticket-less trigger cooldown ledgers store an absolute ready time computed from base ms and recovery rate.
    // IceDash's bonus adds its percentage to that recovery rate, matching SingleUseCooldownState.ApplyUseRecoveryBonus.
    static double TriggeredReadyAt(double now, int milliseconds, double rate, bool reset, int recoveryBonus)
    {
        if (reset) return now;
        return now + SingleUseCooldown.EffectiveSeconds(milliseconds,
            recoveryBonus > 0 ? rate + recoveryBonus / 100.0 : rate, uses: 1);
    }

    static void DeferFrostblinkRefresh(Player player, CooldownUseTicket blink)
    {
        if (!player.Connection.LockstepClient || !InAreaFrame(player)) return;
        // IceDash executes at the delimiter. A 0x02bc decoded in this frame would pre-spend the queued use.
        long frame = player.Connection.ServerFrame;
        blink.DeferNativeRefreshUntil(frame + 1);
        if (blink.State is { NeedsNativeRefresh: false })
            PendingBlinks.AddOrUpdate(player, new(frame, blink));
        AfterSeconds(player, 0, () =>
        {
            if (PendingBlinks.TryGetValue(player, out var pending) && ReferenceEquals(pending.Use, blink))
                PendingBlinks.Remove(player);
            if (player.ProjectileActive(blink.ProjectileEpoch)) _ = SendNativeCooldownRefresh(player);
        });
    }

    static void RefreshBlinkOnMove(Player player)
    {
        if (PendingBlinks.TryGetValue(player, out var pending) && pending.Frame <= player.Connection.ServerFrame
            && player.ProjectileActive(pending.Use.ProjectileEpoch))
            pending.Use.State?.RequestNativeProgress(pending.Use.UseVersion);
    }

    static int FrostblinkRecoveryBonus(Player player, ushort skillId, int effect, (int X, int Y) from, (int X, int Y) to)
    {
        var stats = SupportedSkill(player, skillId).Stats;
        int common = stats.GetValueOrDefault(Stat.IceDashCooldownRecoveryPerNearbyNormalOrMagicEnemy);
        int rare = stats.GetValueOrDefault(Stat.IceDashCooldownRecoveryPerNearbyRareOrUniqueEnemy);
        if (common == 0 && rare == 0) return 0;
        int radius = SkillRadius(player, stats, spell: true, effect);
        double now = ProjectileWorldTime(player);
        var counted = new HashSet<uint>();
        long bonus = 0;
        Count(from);
        Count(to);
        return ActorScale.Saturate(bonus);

        void Count((int X, int Y) centre)
        {
            foreach (var (id, enemy) in player.Area.MonstersNear(centre, radius))
            {
                if (enemy is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false, NonTargetable: false }
                    || Dist(enemy.Walk.Position(now), centre) > radius || !counted.Add(id)) continue;
                bonus += enemy.Rarity is MonsterRarity.Rare or MonsterRarity.Unique ? rare : common;
            }
        }
    }

    internal const int FrostblinkGroundBaseRadius = 16;
    public static Task FrostblinkAreas(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) from, (int X, int Y) to,
        CooldownUseTicket? use, Func<bool>? triggeredCurrent = null) =>
        FrostblinkAreas(player, gem, from, to, use, triggeredCurrent, null);

    internal static bool ReleaseProxyFrostblink(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem source,
        (int X, int Y) origin, (int X, int Y) aim, uint? targetId, Func<bool> current,
        IReadOnlyDictionary<uint, int> caster, double damageMore,
        Action<(int X, int Y), double, double> hit,
        Action<(int X, int Y)>? teleport = null)
    {
        if (!session.Active || !current()) return false;
        var own = source.Stats;
        var playerStats = caster;
        int Own(uint name) => GolemStat(own, name);
        int Player(uint name) => GolemStat(playerStats, name);
        string? effectId = SkillsFor(player).EffectId(gem.Effect);
        bool wintry = effectId == "FrostblinkAltX";
        (int X, int Y) landing;
        if (wintry)
        {
            landing = WintryBlastLanding(player, gem.Id, origin, aim, targetId, ProjectileWorldTime(player), own, playerStats);
        }
        else
        {
            int travelPct = ActorScale.Saturate((long)Own(Stat.SkillMaximumTravelDistancePlusPct)
                + Player(Stat.SkillMaximumTravelDistancePlusPct));
            landing = InstantLocationSkill.TryResolveLanding(player, origin, aim, travelPct,
                allowTerrainFallback: true, out var resolved) ? resolved : origin;
        }
        var groundStats = SkillAreaStats(player, own, gem.Effect, playerStats);
        int groundRadius = SkillArea.Radius(16, groundStats.GetValueOrDefault, spell: true);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player,
            key => key == SkillDurationModifiers.IncreasedDuration
                ? ActorScale.Saturate((long)Own(key) + Player(Stat.IceDashDurationPlusPct) + Own(Stat.IceDashDurationPlusPct))
                : Own(key));
        int hitRadius = SkillRadius(player, SkillArea.BaseRadius(effectId, own.GetValueOrDefault), own, spell: true, gem.Effect, caster);
        if (landing != origin) teleport?.Invoke(landing);
        if (!wintry && duration > 0 && groundRadius > 0)
        {
            if (ChillingAreaIncreasesColdTaken(groundStats))
            {
                PlaceSkillChillingGroundLocked(player, origin, groundRadius, duration, groundStats, proxy: true);
                if (landing != origin)
                    PlaceSkillChillingGroundLocked(player, landing, groundRadius, duration, groundStats, proxy: true);
            }
            else
            {
                double until = ProjectileWorldTime(player) + duration;
                AddChilledGroundLocked(player, origin, until, groundRadius, SkillChilledGroundArt);
                if (landing != origin)
                    AddChilledGroundLocked(player, landing, until, groundRadius, SkillChilledGroundArt);
            }
        }
        hit(origin, hitRadius, damageMore);
        if (landing != origin) hit(landing, hitRadius, damageMore);
        return true;
    }

    static async Task FrostblinkAreas(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) from, (int X, int Y) to,
        CooldownUseTicket? use, Func<bool>? triggeredCurrent, SkillCriticalRoll? criticalRoll)
    {
        var own = SupportedSkill(player, gem.Id).Stats;
        var playerStats = CharacterPlayerStats(player);
        int Own(uint name) => GolemStat(own, name);
        int Player(uint name) => GolemStat(playerStats, name);
        var groundStats = SkillAreaStats(player, own, gem.Effect, playerStats);
        int groundRadius = SkillArea.Radius(FrostblinkGroundBaseRadius, groundStats.GetValueOrDefault, spell: true);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player,
            key => key == SkillDurationModifiers.IncreasedDuration
                ? ActorScale.Saturate((long)Own(key) + Player(Stat.IceDashDurationPlusPct) + Own(Stat.IceDashDurationPlusPct))
                : Own(key));
        var crit = criticalRoll ?? CaptureSkillCriticalRoll(player, gem.Id);
        var sacrifice = new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem, triggered: triggeredCurrent is not null);
        if (use is not null ? !use.Current(player) : triggeredCurrent is null || !triggeredCurrent()) return;
        if (ChillingAreaIncreasesColdTaken(groundStats))
        {
            using var mutation = ProjectileMutation(player);
            PlaceSkillChillingGroundLocked(player, from, groundRadius, duration, groundStats);
            if (to != from) PlaceSkillChillingGroundLocked(player, to, groundRadius, duration, groundStats);
        }
        else
        {
            double until = AreaTime(player) + duration;
            AddChilledGroundLocked(player, from, until, groundRadius, SkillChilledGroundArt);
            if (to != from) AddChilledGroundLocked(player, to, until, groundRadius, SkillChilledGroundArt);
        }
        foreach (var centre in to != from ? new[] { from, to } : new[] { from })
            await ExecuteAreaSkillHitAsync(new SkillCastContext
            {
                Player = player, SkillId = gem.Id, Gem = gem, From = centre, To = centre,
                Immediate = true, CooldownUse = use, TriggeredCurrent = triggeredCurrent,
                UseOverlay = new() { CriticalRoll = crit, Sacrifice = sacrifice },
            });
    }

    static async Task FrostblinkWintryBlastCast(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim, uint? targetId,
        int repeat, int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll? criticalRoll,
        SacrificeUse sacrifice, double repeatDelay, double damageMore, double? swingAt)
    {
        int? castDuration = CastMs(player, gem.Effect, skillId);
        if (castDuration is null) return;
        double delay = castDuration.Value / 1000.0
            * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject))
            + repeatDelay;
        if (swingAt is { } swung) delay -= AreaTime(player) - swung;
        await AreaDelay(player, Math.Max(0.05, delay));
        await WhilePaused(player);
        (int X, int Y) origin, landing;
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || player.PlayerLife <= 0 || InTown(player)) return;
            if (cooldownUse is not null ? !cooldownUse.Current(player) : actionToken is int token && player.ActionCount != token)
                return;
            double now = ProjectileWorldTime(player);
            origin = player.Walk.Position(now);
            landing = WintryBlastLanding(player, skillId, origin, aim, targetId, now);
            if (landing != origin)
                player.Walk.TeleportForSkill(landing.X, landing.Y, now);
        }
        foreach (var centre in landing != origin ? new[] { origin, landing } : new[] { origin })
            await ExecuteAreaSkillHitAsync(new SkillCastContext
            {
                Player = player, SkillId = skillId, Gem = gem, From = centre, To = centre,
                Immediate = true, ActionToken = actionToken, CooldownUse = cooldownUse, Repeat = repeat,
                UseOverlay = new() { CriticalRoll = criticalRoll, Sacrifice = sacrifice, DamageMore = damageMore },
            });
    }

    static (int X, int Y) WintryBlastLanding(Player player, ushort skillId, (int X, int Y) origin,
        (int X, int Y) aim, uint? targetId, double now,
        IReadOnlyDictionary<uint, int>? ownStats = null, IReadOnlyDictionary<uint, int>? casterStats = null)
    {
        var own = ownStats ?? SupportedSkill(player, skillId).Stats;
        var caster = casterStats ?? CharacterPlayerStats(player);
        int travelPct = GolemStat(own, Stat.SkillMaximumTravelDistancePlusPct)
            + GolemStat(caster, Stat.SkillMaximumTravelDistancePlusPct);
        if (targetId is uint id && player.Area.Monsters.TryGetValue(id, out var target)
            && !target.Dead && target.Life > 0 && target.Variety is { ObjectSize: >= 1 and <= 128 } variety)
        {
            var position = target.Walk.Position(now);
            aim = InstantLocationSkill.ObjectAim(origin, position, 1, variety.ObjectSize - 1)?.End ?? position;
        }
        return InstantLocationSkill.TryResolveLanding(player, origin, aim, travelPct, allowTerrainFallback: true, out var landing)
            ? landing : origin;
    }

    static Action PrepareTriggeredWintryBlast(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, uint targetId,
        (int X, int Y) aim, Func<bool> current, SpawnedMonster? brandedTarget)
    {
        var critical = CaptureSkillCriticalRoll(player, skillId);
        var sacrifice = new SacrificeUse(player, skillId, gem.Effect, gem.Gem, triggered: true);
        bool Current() => current() && sacrifice.Current && player.PlayerLife > 0 && !InTown(player);
        return () => session.Enqueue(async () =>
        {
            if (!Current()) return;
            var now = ProjectileWorldTime(player);
            var origin = player.Walk.Position(now);
            var landing = WintryBlastLanding(player, skillId, origin, aim, targetId, now);
            if (landing != origin)
            {
                if (await CommitTravelLanding(player, landing, Current) is not { } departure) return;
                origin = departure;
            }
            await Hit(origin);
            if (landing != origin) await Hit(landing);
        });

        Task Hit((int X, int Y) centre) => AreaSkillHitForUse(null, player, skillId, gem, centre, centre,
            immediate: true, sacrifice: sacrifice, criticalRoll: critical, triggeredCurrent: Current, brandedTarget: brandedTarget);
    }

    // Aura skills toggle: the first cast reserves their mana and puts their buff on the player, the next cast turns them
    // off. The reserved mana is sent in the Life pool and in every later 0x1b1 mana update; the client does not derive it.
    public static async Task<bool> ToggleAura(Player player,
        ushort skillId, int effect, string name, SkillCatalog.ReservationCost reservation, int level, int quality)
    {
        string? effectId = SkillsFor(player).EffectId(effect);
        if (effectId is null || !AuraCatalog.Supported(effectId))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {name}: reservation is known but this aura's effect is not implemented yet");
            return false;
        }
        // Both stance gems have one atomic source/cooldown/action admission. A direct generic toggle would bypass it.
        if (StanceCatalog.IsSource(effectId)) return false;
        if (effectId == ManaInfusedStaffEffect && (player.Pools.Mana == 0 || WeaponRestricted(player, effect) is not null))
            return false;
        AuraCatalog.Aura? ended = null;
        AuraCatalog.Aura? started = null;
        // Locked commit backstop: a source may have changed after dispatch/cooldown preflight.
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player)
            || EternalBlessingDisables(player, skillId) || OwnAuraSkillRestricted(player, effect, skillId)
            || CastingSpell(player, effect) && SpellsDisabled(player)) return false;
        var supported = SupportedSkill(player, skillId);
        string family = AuraCatalog.Family(effectId);
        bool recalledLife = false;
        if (effectId == "TemporalRift" && player.Auras.ContainsKey(skillId))
        {
            uint lifeBefore = player.PlayerLife;
            var packets = RecallTemporalRiftLocked(player);
            if (packets.Length == 0) return false;
            player.Minions.OutputQueue.Add(new(packets, "Temporal Rift recalls resources and position"));
            if (player.PlayerLife != lifeBefore)
            {
                recalledLife = true;
                player.MarkStatsDirty(StatInput.Life);
                player.Frames.Area?.Life.ChangedLife(player);
            }
            started = player.Auras[skillId];
        }
        else if (player.Auras.Remove(skillId, out var old))
        { ended = old; EndReservationRuntimeLocked(player, old); }
        // Several Spellslingers run side by side (each reserves for its own linked spells), as live.
        else if (effectId != SpellslingerEffect
            && player.Auras.Values.FirstOrDefault(a => AuraCatalog.Family(a.EffectId) == family) is { } same
            && !(IsBlessingSkill(supported) && IsBlessingAura(same))
            && !(supported.Stats.GetValueOrDefault(Stat.SkillAuraAlsoDisablesNonBlessingManaReservationSkills) != 0
                && AuraSupport(player, skillId).AffectsSelf && OrdinaryManaAura(same)))
        {
            // One aura of a kind at a time: a second gem of the same aura can't start it.
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {name}: refused, {same.Name} already runs (skill 0x{same.SkillId:x4})");
            return false;
        }
        else if (AuraCatalog.IsAspect(effectId) && AnyAspectActive(player))
            return false;
        else if (IsHeraldAura(effectId) && RawStatSourceValues(player).GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0
            && player.Auras.Values.Any(a => a.IsHerald))
            return false;
        else
        {
            if (WeaponRestricted(player, effect) is not null) return false;
            if (!GuardianBlessingAvailableLocked(player, supported)) return false;
            var (supportEffect, affectsSelf) = AuraSupport(player, skillId);
            var context = ReservationContext(player, skillId);
            string? stance = AuraCatalog.IsStance(effectId) ? player.Stance : null;
            bool hasSource = OwnAuraRestriction.IsAura(supported.Stats);
            var (artVariation, hideVisual, sourceVisual, buffVisual) =
                ReservationCosmeticVisuals(player, skillId, effectId, hasSource);
            var casterStats = RawStatSourceValues(player);
            var aura = new AuraCatalog.Aura(skillId, effect, effectId, name, player.NextBuff++,
                AuraCatalog.BuffRow(effectId, stance), reservation.ManaFlat, reservation.ManaPercent,
                Level: level, Quality: quality, LifeFlat: reservation.LifeFlat, LifePercent: reservation.LifePercent,
                SourceBuff: hasSource ? player.NextBuff++ : null,
                WornGrant: supported.WornGrant,
                SkillStats: [.. supported.Stats.Select(kv => (kv.Key, kv.Value))],
                SupportEffectPct: supportEffect, AffectsSelf: affectsSelf, Stance: stance,
                ReservesLife: context.Life, ReservationEfficiencyPct: context.Efficiency, IsHerald: IsHeraldAura(effectId),
                ArtVariation: artVariation, HideVisual: hideVisual, SourceVisual: sourceVisual, BuffVisual: buffVisual)
                { FixedManaReservation = reservation.FixedMana, FixedLifeReservation = reservation.FixedLife };
            aura = WithCasterAuraStamps(player, aura, casterStats);
            bool blessing = IsBlessingAura(aura);
            bool eternal = EternalBlessingAura(aura);
            var proposedAuras = player.Auras.Values.Where(a => (!blessing || !IsBlessingAura(a))
                && (!eternal || !OrdinaryManaAura(a))).Append(aura).ToArray();
            long reserved = (long)AuraCatalog.RequiredMana(player.Pools, proposedAuras)
                + (eternal ? 0 : PetrifiedBlood.RequiredMana(player.Pools, player.PetrifiedBlood))
                + (eternal ? 0 : CraftedAspectsReservedMana(player, player.Pools))
                + PlacedSkills.Reserved(player.Pools, player.Placed.All.Values, false)
                + CooldownTriggerReservation(player, life: false);
            var lifeReservation = LifeReservationFor(player, proposedAuras);
            int requiredLife = lifeReservation.Required;
            if (reserved > player.Pools.Mana || requiredLife >= player.Pools.Life)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {name}: needs {reserved} mana and " +
                    $"{requiredLife} life reserved, maximum is {player.Pools.Mana} mana and {player.Pools.Life} life");
                return false;
            }
            if (blessing) EndOtherBlessingsLocked(player);
            player.Auras[skillId] = aura;
            StartGuardianBlessingLocked(player, aura, supported);
            if (eternal) SuspendManaReservedAurasLocked(player);
            if (aura.EffectId == HeraldHiveEffect) EnsureHeraldHiveLocked(player, aura, AreaTime(player));
            started = aura;
            ClampReservedResources(player);
        }
        if (started is not null)
        {
            PhaseRunOnSkillUse(player, skillId);
            WitheringStepOnSkillUse(player, skillId);
        }
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.EnergyShield.SetMaximum(player.Pools.EnergyShield);
        player.ApplyMovementSpeed();
        player.AuraStatsDirty = true;
        CharacterSaves.SetAuraActive(CharacterName(player), effectId, started is not null
            || effectId == SpellslingerEffect && player.Auras.Values.Any(a => a.EffectId == SpellslingerEffect));
        var life = LifeReservationOf(player);
        bool lifeReservationAchievement = started is not null && life.Maximum > 0
            && life.Reserved * 100L >= life.Maximum * 95L;

        await SendOwnAuraChanges(player);
        await SendCharacterStats(player, PlayerStatChange.Auras);
        await SendPlayerMana(player,
            $"0x01b1 player mana {player.PlayerMana}/{player.Pools.Mana}, {ReservedMana(player)} reserved");
        await SendPlayerEnergyShield(player);
        if (recalledLife)
            await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player),
                $"0x01b1 player life {player.PlayerLife}/{player.Pools.Life} (Temporal Rift recall)");
        // The toggle's skill refresh can empty the aura's own bound slot (live 2026-11-22: Malevolence with Eternal
        // Blessing left Q), and the full refresh above resends the skill list without the bar, so the saved bar goes out
        // again after it — forced, because the bar can read the same while a slot still has to be restored.
        await RestoreSkillBarAfterActorUpdate(player, force: true);
        if (lifeReservationAchievement)
            await AwardAchievementItem(player, "LifeReservedNinetyFivePercent");
        return true;
    }

    // Each Spellslinger keeps its own buff instance (same row, same source): tagged with its skill id.
    static ushort OwnAuraBuffTag(AuraCatalog.Aura aura) =>
        aura.EffectId == SpellslingerEffect ? aura.SkillId :
        aura.EffectId == "VaalDiscipline" ? (ushort)BuffTag.VaalAura :
        StanceCatalog.SourceFamily(aura.EffectId) == StanceCatalog.BloodAndSand
            ? (ushort)BuffTag.BloodAndSand : (ushort)0;

    static uint AuraSourceFilterMask(AuraCatalog.Aura aura) =>
        CurseCatalog.Hex(aura.EffectId) || aura.EffectId is "Pride" or "FleshAndStone" or "BloodStance" or "SandStance" or "AspectOfTheSpider"
            ? 0x00004004u
            : aura.EffectId is "WarBanner" or "DefianceBanner" or "DreadBanner" or "BloodstainedBanner"
                ? 0x00020202u
                : 0x00000203u;

    public static IEnumerable<Buff> AuraBuffs(uint id, AuraCatalog.Aura aura, double? seconds = null) =>
        AuraBuffs(id, aura, seconds, auraRadius: null, auraFilter: null);

    public static IEnumerable<Buff> AuraBuffs(uint id, AuraCatalog.Aura aura, double? seconds,
        byte? auraRadius, uint? auraFilter = null)
    {
        ushort tag = OwnAuraBuffTag(aura);
        byte radius = Math.Max((byte)1, auraRadius ?? (byte)Math.Clamp(AuraCatalog.BaseRadius, 1, 255));
        uint filter = auraFilter ?? AuraSourceFilterMask(aura);
        if (seconds is not double duration)
        {
            foreach (var raw in AuraCatalog.Buffs(aura, id, Skills.ActionHash(aura.Effect), aura.AffectsSelf ? null : (byte?)0, tag))
            {
                var buff = aura.EffectId == ManaInfusedStaffEffect ? WithManaStaffBuffValues(raw, aura) : raw;
                // Flesh and Stone's source buff draws the stance's ring at the aura's radius (the received one keeps
                // its hidden-ring default; HideVisual suppresses the ring for Invisible Buff Effect cosmetics).
                if (buff.AuraSource && AuraCatalog.Family(aura.EffectId) == StanceCatalog.FleshAndStone)
                    buff = buff with { List = BuffRows.BloodSandArmourList(aura.Stance == "Sand", aura.HideVisual ? 0 : radius) };
                yield return buff.AuraSource ? buff with { AuraRadius = radius, AuraFilter = filter } : buff;
            }
            yield break;
        }
        if (aura.SourceBuff is not null)
            yield return new(aura.BuffRow, id, aura.SkillId, AuraSource: true, DisplayState: 0, Visual: aura.SourceVisual,
                List: AuraCatalog.Family(aura.EffectId) == StanceCatalog.FleshAndStone
                    ? BuffRows.BloodSandArmourList(aura.Stance == "Sand", aura.HideVisual ? 0 : radius) : null, Tag: tag)
            {
                AuraRadius = radius,
                AuraFilter = filter,
            };
        yield return new(aura.BuffRow, id, aura.SkillId, U68: Buff.Seconds(duration),
            ActiveSkill: tag != (ushort)BuffTag.VaalAura && Skills.ActionHash(aura.Effect) is ushort hash ? (aura.SkillId, hash) : null,
            Visual: aura.BuffVisual, Tag: tag);
    }

    public static async Task DisableReservations(Player player, string name)
    {
        bool all = name.Equals("all", StringComparison.OrdinalIgnoreCase);
        string compactName = string.Concat(name.Where(c => !char.IsWhiteSpace(c)));
        string stanceFamily = compactName.Equals(StanceCatalog.BloodAndSand, StringComparison.OrdinalIgnoreCase)
            ? StanceCatalog.BloodAndSand
            : compactName.Equals(StanceCatalog.FleshAndStone, StringComparison.OrdinalIgnoreCase)
                ? StanceCatalog.FleshAndStone : "";
        bool MatchesSource(string effectId) =>
            stanceFamily.Length > 0 && StanceCatalog.SourceFamily(effectId) == stanceFamily;
        var matches = player.Auras.Values.Where(a => all
            || a.EffectId.Equals(name, StringComparison.OrdinalIgnoreCase)
            || MatchesSource(a.EffectId)
            || a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var saved = CharacterSaves.Load(CharacterName(player));
        var remembered = (saved?.ActiveAuras ?? []).Where(id => all || id.Equals(name, StringComparison.OrdinalIgnoreCase)
            || MatchesSource(id)
            || GemSkillEffects(player).Any(g => SkillsFor(player).EffectId(g.Effect) == id
                && g.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        bool petrified = (all || name.Equals("Petrified Blood", StringComparison.OrdinalIgnoreCase)
            || name.Equals(PetrifiedBlood.EffectId, StringComparison.OrdinalIgnoreCase))
            && (player.PetrifiedBlood.Active || saved?.PetrifiedBlood == true);
        if (!all && matches.Length == 0 && remembered.Length == 0 && !petrified)
            throw new ArgumentException("No active reservation matches that name; use /auras to list them.");
        foreach (string id in remembered) CharacterSaves.SetAuraActive(CharacterName(player), id, false);
        if (petrified)
        { player.PetrifiedBlood.Suspend(); CharacterSaves.SetPetrifiedBlood(CharacterName(player), false); }
        foreach (var aura in matches)
        {
            player.Auras.Remove(aura.SkillId);
            CharacterSaves.SetAuraActive(CharacterName(player), aura.EffectId, false);
            EndReservationRuntimeLocked(player, aura);
        }
        if (matches.Any(a => StanceCatalog.IsStance(a.EffectId)))
            ReconcileStanceSelectionLocked(player, persist: true);
        player.AuraStatsDirty = true;
        player.Pools = BuildPoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        await SendOwnAuraChanges(player);
        await SendCharacterStats(player, PlayerStatChange.Auras);
        await SendPlayerMana(player);
    }

    public static Task LaunchProjectile(Player player,
        ushort skillId, (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, SkillCriticalRoll? criticalRoll = null,
        int? channelGeneration = null, double? swingAt = null, LeapSlam.Use? leap = null) =>
        LaunchProjectileForUse(player, null, skillId, from, to, recoveryGeneration, targetId, sequence, actionToken,
            cooldownUse, criticalRoll, channelGeneration, swingAt, leap);

    static Task LaunchProjectileForUse(Player player, Action<Action>? onShieldChargeReady,
        ushort skillId, (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, SkillCriticalRoll? criticalRoll = null,
        int? channelGeneration = null, double? swingAt = null, LeapSlam.Use? leap = null, double? previousNextAttackAt = null,
        DoubleStrikePairs? doubleStrikePairs = null, double useDamageMore = 1, bool movedByCast = false)
    {
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gem.Name is null) return Task.CompletedTask;
        // Overheat Support: "consume all Fortification on use" - once for the use, before its hit or any projectile it
        // releases, so every ailment this use inflicts gets the more damage the consumed stacks paid for.
        var overheatStats = SupportedSkill(player, skillId).Stats;
        OverheatConsumeLocked(player, skillId,
            name => name is var key ? overheatStats.GetValueOrDefault(key) : 0,
            AreaTime(player));
        var effectId = SkillsFor(player).EffectId(gem.Effect);
        if (ArrowRain(effectId))
        {
            var rainCritical = criticalRoll ?? CaptureSkillCriticalRoll(player, skillId);
            var session = ProjectilesFor(player);
            session.Advance();
            var source = SupportedSkill(player, skillId);
            double start = swingAt ?? AreaTime(player);
            double attackSeconds = SupportedAttackSeconds(player, skillId, sequence);
            double release = start + AttackReleaseDelay(AttackContactDelay(player, attackSeconds, false));
            var pen = actionToken is int rainAction
                ? SchedulePoetsPen(player, session, skillId, sequence, rainAction, start + attackSeconds, to) : null;
            session.Runtime.Schedule(Math.Max(session.Runtime.Now, GameServer.Core.Projectiles.ProjectileRuntime.Time(release)), () =>
            {
                if (session.Active && player.PlayerLife > 0 && player.ActionInterruptionGeneration == recoveryGeneration
                    && SameTriggerSource(source, SupportedSkill(player, skillId)) && GemSkillInstanceDisabled(player, gem.Effect, skillId) is null)
                {
                    ReleaseArrowRain(session, skillId, gem, to, rainCritical, sequence, actionStart: start,
                        additionalArrows: TakeBowArrows(player, gem.Effect));
                    pen?.Invoke();
                }
            });
            return Task.CompletedTask;
        }
        // Winter Orb's orb fires its own volleys while the channel runs (WinterOrb.cs), not once at the cast.
        if (IsWinterOrb(gem.Effect)) return Task.CompletedTask;
        // Snipe charges stages while channelling and fires on release (Snipe.cs), not at channel start.
        if (IsSnipe(gem.Effect)) return Task.CompletedTask;
        if (IsChannelledScourgeArrow(gem.Effect)) return Task.CompletedTask;
        criticalRoll ??= CaptureSkillCriticalRoll(player, skillId);
        var (cryExerted, seismicArea, ancestralTargets, rallyingDamage) = ConsumeMeleeWarcryExertsLocked(player, skillId, gem.Effect, criticalRoll,
            eligible: channelGeneration is null, sequence: sequence);
        // The paid charge owns one exertion decision for every path hit and its landing.
        int chargeBonus = ShieldChargeBonusPct(player, skillId, gem.Effect);
        if (chargeBonus != 0)
        {
            var distiller = CastingMasterDistiller(player, skillId);
            void StartCharge()
            {
                using var distillerScope = distiller is null ? null : new MasterDistillerScope(distiller);
                int chargeAction = actionToken ?? player.ActionCount;
                int token = BeginShieldCharge(player, skillId, chargeBonus, to.X, to.Y, AreaTime(player), chargeAction,
                    out bool charged, targetObjectId: targetId, previousNextAttackAt: previousNextAttackAt);
                _ = RunShieldChargeHits(player, token, charged, skillId, sequence, chargeAction, cooldownUse, cryExerted, criticalRoll, rallyingDamage);
            }
            if (onShieldChargeReady is null) StartCharge();
            else onShieldChargeReady(WrapCelestialAttackScheduled(StartCharge));
            return Task.CompletedTask;
        }
        if (IsWhirlingBlades(effectId))
        {
            ScheduleWhirlingBlades(player, gem, from, to, sequence, actionToken ?? player.ActionCount,
                recoveryGeneration, cooldownUse, swingAt, criticalRoll, cryExerted, rallyingDamage);
            return Task.CompletedTask;
        }
        if (IsBaseChainHook(effectId))
            return ScheduleBaseChainHook(player, skillId, gem, to, targetId, recoveryGeneration,
                actionToken ?? player.ActionCount, sequence, swingAt, cooldownUse, criticalRoll, cryExerted, rallyingDamage);
        if (IsAnglingChainHook(effectId))
            return ScheduleAnglingChainHook(player, skillId, gem, to, targetId, recoveryGeneration,
                actionToken ?? player.ActionCount, sequence, swingAt, cooldownUse, criticalRoll, cryExerted, rallyingDamage);
        var supported = SupportedSkill(player, skillId);
        var traumaUse = channelGeneration is null ? TraumaUseFor(player, supported) : null;
        if (GatewayProjectileSkillProfiles.IsMoltenStrike(SkillsFor(player).EffectId(gem.Effect)))
            return ScheduleMoltenStrike(player, skillId, gem, from, to, recoveryGeneration,
                targetId, sequence, actionToken, cooldownUse, criticalRoll, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        if (IsLightningStrike(gem.Effect) || IsFrostBlades(gem.Effect) || IsWildStrike(gem.Effect))
            return ScheduleProjectileStrike(player, skillId, gem, from, to, targetId,
                recoveryGeneration, cooldownUse, criticalRoll,
                sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        if (IsSmite(gem.Effect))
            return ScheduleSmite(player, skillId, gem, from, to, targetId,
                recoveryGeneration, cooldownUse, criticalRoll, sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse, useDamageMore);
        if (IsStaticStrike(gem.Effect))
            return ScheduleStaticStrike(player, skillId, gem, from, to, targetId,
                recoveryGeneration, cooldownUse, criticalRoll, sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        if (IsBoneshatter(gem.Effect))
            return ScheduleBoneshatter(player, skillId, gem, from, to, targetId,
                recoveryGeneration, cooldownUse, criticalRoll, sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        var beidat = CastingBeidatSpell(player, skillId);
        int seals = UnleashSeals(player, skillId, supported, ProjectileWorldTime(player), spend: true);
        double reoccurrenceMore = Math.Max(0, 1 + GolemStat(supported.Stats, Stat.SupportSpellRapidFireRepeatUseDamagePlusPctFinal) / 100d);
        int reoccurrenceBonusPerStep = seals > 0
            ? GolemStat(CharacterPlayerStats(player), Stat.AlternateAscendancyRapidFireSupportUseDamagePlusPctFinalPerReoccurance) : 0;
        if (UsesProjectileRuntime(gem.Effect) && !IsVolcanicFissure(gem.Effect) && !IsDirectedFissure(SkillsFor(player).EffectId(gem.Effect))
            && !CremationEffect(SkillsFor(player).EffectId(gem.Effect)))
            return ScheduleGemProjectile(player, skillId, gem, to,
                actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount, recoveryGeneration, cooldownUse, criticalRoll,
                sequence, swingAt, cryExerted, seals, reoccurrenceMore, rallyingDamage, reoccurrenceBonusPerStep);
        // A channelled skill (Cyclone, ActiveSkillType 47) hits as it starts: its spin is already in motion, and the later
        // sweeps follow on the attack timer (RunChannel).
        bool channelled = Supports.Of(gem.Effect)?.Types.Contains(47) == true;
        // A spell's repeats (SpellRepeats) land again a cast time apart, with the use's critical roll; a melee attack's
        // Multistrike repeats are swings of the same paid use, each a full attack time apart.
        int spellRepeats = Math.Max(0, SpellRepeats(player, skillId, gem.Effect)
            - ShockNovaProcessionRepeats(player, gem.Effect, gem.Level, gem.Quality));
        int meleeRepeats = channelled || spellRepeats > 0 ? 0 : MeleeAttackRepeats(player, skillId);
        double repeatInterval = meleeRepeats > 0 ? PreBypassOrAttackSeconds(player, skillId, sequence, cooldownUse, starting: false) : 0;
        if (meleeRepeats > 0) actionToken ??= player.ActionCount;
        var repeatStats = meleeRepeats > 0 ? supported.Stats : null;
        RuthlessUse? repeatRuthless = repeatStats is null ? null : CaptureRuthlessUse(player, skillId,
            key => repeatStats.GetValueOrDefault(key));
        var repeatTargets = CaptureMeleeRepeatTargets(player, skillId, supported, meleeRepeats, sequence, targetId, to);
        if (repeatTargets is not null) swingAt ??= AreaTime(player);
        // Fist of War: every ancestral_slam_interval_duration the next slam use gains more damage and increased area.
        double fistMore = 1;
        int fistArea = 0;
        double seismicRadiusMore = seismicArea is int extraArea ? SkillArea.RadiusMultiplier(extraArea) : 1;
        bool spell = SkillsFor(player).IsSpell(gem.Effect);
        if (!spell && !channelled)
        {
            var fistStats = SupportedSkill(player, skillId).Stats;
            int Fist(uint key) => fistStats.GetValueOrDefault(key);
            if (Fist(Stat.SupportAncestralSlamBigHitMaxCount) > 0)
            {
                double interval = Math.Max(0, Fist(Stat.AncestralSlamIntervalDuration)) / 1000.0;
                double now = AreaTime(player);
                bool ready;
                ready = now >= player.FistOfWarAt.GetValueOrDefault(skillId, double.NegativeInfinity);
                if (ready) player.FistOfWarAt[skillId] = now + interval;
                if (ready)
                {
                    fistMore = 1 + Fist(Stat.SupportAncestralSlamBigHitDamageWithHitsAndAilmentsPlusPctFinal) / 100.0;
                    fistArea = Fist(Stat.SupportAncestralSlamBigHitAreaPlusPct);
                }
            }
        }
        if (leap is not null && IsLeapSlam(player, gem.Effect))
            return ScheduleLeapSlam(player, skillId, gem, leap, criticalRoll,
                sequence, fistMore, seismicRadiusMore, cryExerted, seismicArea.HasValue, rallyingDamage, fistArea);
        var sacrifice = new SacrificeUse(player, skillId, gem.Effect, gem.Gem);
        var immolationUse = SkillsFor(player).EffectId(gem.Effect) == "InfernalBlowAltX" ? new ImmolationChargeAdmission() : null;
        // Spell Cascade: the spell also lands in the areas beside the target, one per side along the aim and, with
        // support_spell_cascade_sideways, one per side across it. Each centre is one effective radius from the aim
        // (live 2026-11-04: Reap at the character's area of effect had radius 28.5 and repeats 28-29 cells apart; the
        // client draws each effect half a radius toward the caster, so the hit centre is the aim +- one radius).
        List<(int X, int Y)> cascadeAreas = spell ? SpellCascadeAreas(player, gem.Effect, supported.Stats, from, to) : [];
        int cascadeCount = cascadeAreas.Count;
        double WaveDelay(int index) => index < 0 || index >= cascadeCount ? 0 : CascadeDelay(supported.Stats, index);
        if (beidat is { ExtraAreas: > 0 })
            AppendBeidatAreas(player, gem.Effect, supported.Stats, from, to, beidat.ExtraAreas, cascadeAreas);
        var jobs = new List<Task>();
        // Discharge: one use, one count of its charges, for every repeat and cascade area (DischargeUse).
        var discharge = DischargeUseFor(player, gem.Effect, gem.Level, gem.Quality);
        bool darkBargain = IsDarkBargain(player, gem.Effect);
        bool arc = PlacedArcPayload(SkillsFor(player).EffectId(gem.Effect));
        bool wintryBlast = SkillsFor(player).EffectId(gem.Effect) == "FrostblinkAltX";
        // Storm Call sets a marker at every landing (each repeat and cascade area) that strikes later (StormCall.cs).
        bool stormCall = IsStormCall(SkillsFor(player).EffectId(gem.Effect));
        var timedAreaCast = TimedAreaSpellEffect(SkillsFor(player).EffectId(gem.Effect)) ? CastMs(player, gem.Effect, skillId) : null;
        var fallingStorm = IsFallingStorm(player, gem.Effect) && CastMs(player, gem.Effect, skillId) is int stormCast
            ? (Session: ProjectilesFor(player), Cast: stormCast) : ((ProjectileSession Session, int Cast)?)null;
        bool CanReleaseTimedSpell() => cooldownUse?.Current(player) ?? (actionToken is null || player.ActionCount == actionToken);
        if (doubleStrikePairs is { } pairs) return PlayDoubleStrikePairs(pairs);
        if (!spell && meleeRepeats > 0 && SkillsFor(player).ActionHash(gem.Effect) == FlickerStrike.Action)
            return PlayFlickerStrikeRepeats();
        if (movedByCast && spellRepeats > 0 && IsFlameDashEffect(effectId)
            && supported.Stats.GetValueOrDefault(Stat.FlameDashRepeatsTargetPreviousLocation) != 0
            && CastMs(player, gem.Effect, skillId) is int dashCast)
            return PlayFlameDashRepeats(dashCast / 1000.0);

        async Task PlayFlickerStrikeRepeats()
        {
            double start = swingAt ?? AreaTime(player);
            int action = actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount;
            int epoch = player.ProjectileEpoch;
            var rules = CombatLifetime;
            var currentFrom = from;
            var currentTo = to;
            uint currentTarget = targetId;
            if (!player.Connection.LockstepClient)
                ResyncAfter(player, Math.Max(0, start + repeatInterval * (1 + meleeRepeats) - AreaTime(player)), gem.Name);

            Task Swing(int repeat, double at) => AreaSkillHitForUse(repeatRuthless, player, skillId, gem, currentFrom,
                currentTo, immediate: false, sequence: sequence, actionToken: action, cooldownUse: cooldownUse,
                criticalRoll: criticalRoll, channelGeneration: channelGeneration, targetId: currentTarget, repeat: repeat,
                swingAt: at, repeatDelay: 0, radiusMore: seismicRadiusMore, fistArea: repeat == 0 ? fistArea : 0, sacrifice: sacrifice,
                damageMore: MeleeRepeatDamageMore(player, skillId, repeat), discharge: discharge,
                cryExerted: cryExerted, hitAndAilmentMore: (repeat == 0 ? fistMore : 1) * (beidat?.More ?? 1) * useDamageMore,
                seismicExerted: seismicArea.HasValue, ancestralTargets: ancestralTargets,
                rallyingDamage: rallyingDamage, traumaUse: traumaUse, repeatTargets: null, immolationUse: immolationUse);

            await Swing(0, start);
            double baseEnd = start + (1 + meleeRepeats) * repeatInterval;
            double lastSwingEnd = start + repeatInterval;
            double extendedEnd = 0;
            const double tickSlack = 0.035; // 1 server frame (33 ms) of normal AreaDelay quantization
            for (int repeat = 1; repeat <= meleeRepeats; repeat++)
            {
                double repeatStart = start + repeat * repeatInterval;
                (int X, int Y) departFrom = currentFrom;
                (uint Id, (int X, int Y) At, (int X, int Y) Landing)? picked = null;
                bool teleported = false;
                bool admitted = false;
                async Task AdmitRepeat(double frameNow, bool lockstepFrame)
                {
                    admitted = await SendWorldBatch(player, [], admission =>
                    {
                        if (!CurrentGameWork || !ReferenceEquals(CombatLifetime, rules) || !player.ProjectileActive(epoch)) return null;
                        using var mutation = ProjectileMutation(player);
                        if (!PlayerStateAllowsAction(player) || player.ActionInterruptionGeneration != recoveryGeneration
                            || !PlayerActionCurrent(player, action) || !CanReleaseTimedSpell()
                            || !SameTriggerSource(supported, SupportedSkill(player, skillId))
                            || GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return null;
                        double now = lockstepFrame ? frameNow : ProjectileWorldTime(player);
                        double walkAt = lockstepFrame ? frameNow : Math.Max(player.Clock.Elapsed.TotalSeconds, now);
                        departFrom = player.Walk.Position(walkAt);
                        picked = FlickerDestination(player, gem.Effect, skillId, departFrom, currentTo, clicked: 0, now, randomTarget: true);
                        if (picked is not { } next)
                        {
                            if (player.NextAttackAt > lastSwingEnd) player.NextAttackAt = lastSwingEnd;
                            MeleeRepeatUses.Remove(player);
                            return null;
                        }
                        // Keep held Flicker Strike inputs from cancelling their own unfinished Multistrike repeats (and
                        // double-spending a Frenzy Charge) when a tick/frame pushes a repeat past repeatStart. Once the
                        // final repeat starts (remaining == 0), release the temporary EarlyAllowance guard back to baseEnd
                        // (unless genuinely delayed past one 33 ms frame) so the next held press is not ignored.
                        // Manual Move / travel-skill inputs still cancel via CancelMeleeRepeats as in retail 3.7+.
                        int remaining = meleeRepeats - repeat;
                        double hold = MeleeRepeatUses.TryGetValue(player, out var prevUse) ? prevUse.Hold : 0;
                        if (remaining > 0)
                        {
                            double holdUntil = now + (1 + remaining) * repeatInterval + repeatInterval * AttackTiming.EarlyAllowance;
                            if (holdUntil > player.NextAttackAt)
                            {
                                player.NextAttackAt = holdUntil;
                                extendedEnd = holdUntil;
                                MeleeRepeatUses.AddOrUpdate(player, new(now, repeatInterval, remaining, holdUntil, hold));
                            }
                        }
                        else
                        {
                            double finalEnd = now <= repeatStart + tickSlack ? baseEnd : Math.Max(baseEnd, now + repeatInterval);
                            if (finalEnd > player.NextAttackAt
                                || extendedEnd > 0 && player.NextAttackAt == extendedEnd && finalEnd < player.NextAttackAt)
                            {
                                player.NextAttackAt = finalEnd;
                                extendedEnd = 0;
                                MeleeRepeatUses.AddOrUpdate(player, new(now, repeatInterval, 0, finalEnd, hold));
                            }
                        }
                        double swingEnd = now <= repeatStart + tickSlack ? repeatStart + repeatInterval : now + repeatInterval;
                        lastSwingEnd = Math.Max(lastSwingEnd, swingEnd);
                        player.Walk.Face(next.Landing, next.At);
                        var bytes = new WorldRecordBuilder(player, admission);
                        if (next.Landing != departFrom)
                        {
                            player.Walk.TeleportForSkill(next.Landing.X, next.Landing.Y, walkAt);
                            teleported = true;
                            bytes.World(player.Id, InstanceProtocol.Teleport(player.Id, next.Landing.X, next.Landing.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                                $"0x01b7 {gem.Name} repeat {repeat} to ({next.Landing.X}, {next.Landing.Y}) for monster 0x{next.Id:x} at ({next.At.X}, {next.At.Y})");
                        }
                        return bytes.Build();
                    });
                }
                if (player.Connection.LockstepClient)
                {
                    // The repeat's 0x01b7 belongs to the exact frame its repeatStart falls in; run it in the lockstep
                    // pre-frame pass (before this frame's Move cut-in) instead of after EndWorldFrame.
                    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ScheduleLockstepPreFrame(player, repeatStart, async frameStart =>
                    {
                        try { await AdmitRepeat(frameStart, true); }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException) { admitted = false; }
                        finally { gate.TrySetResult(true); }
                    }, () => gate.TrySetResult(false));
                    await gate.Task;
                }
                else
                {
                    double wait = repeatStart - AreaTime(player);
                    if (wait > 0) await AreaDelay(player, wait);
                    await WhilePaused(player);
                    await AdmitRepeat(repeatStart, false);
                }
                if (!admitted || picked is not { } nextTarget) break;
                if (teleported) _ = FlickerArt(player, gem.Gem, departFrom, nextTarget.Landing);
                currentFrom = nextTarget.Landing;
                currentTo = nextTarget.At;
                currentTarget = nextTarget.Id;
                await Swing(repeat, repeatStart);
            }
        }

        async Task PlayFlameDashRepeats(double castSeconds)
        {
            double start = swingAt ?? AreaTime(player);
            double contact = castSeconds * Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject);
            int action = actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount;
            int epoch = player.ProjectileEpoch;
            var rules = CombatLifetime;
            var previous = from;
            var current = to;
            if (!player.Connection.LockstepClient)
                ResyncAfter(player, Math.Max(0, start + castSeconds * (1 + spellRepeats) - AreaTime(player)), gem.Name);

            await HitLanding(previous, current, 0);
            for (int repeat = 1; repeat <= spellRepeats; repeat++)
            {
                await AreaDelay(player, Math.Max(0, start + castSeconds * repeat + contact - AreaTime(player)));
                await WhilePaused(player);
                var landing = current;
                bool moved = await SendWorldBatch(player, [], admission =>
                {
                    if (!CurrentGameWork || !ReferenceEquals(CombatLifetime, rules) || !player.ProjectileActive(epoch)) return null;
                    using var mutation = ProjectileMutation(player);
                    if (!PlayerStateAllowsAction(player) || player.ActionInterruptionGeneration != recoveryGeneration
                        || !PlayerActionCurrent(player, action) || !CanReleaseTimedSpell()
                        || !SameTriggerSource(supported, SupportedSkill(player, skillId))
                        || GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return null;
                    double now = ProjectileWorldTime(player);
                    if (player.Walk.Position(now) != current) return null;
                    // The repeat targets the preceding segment's origin even if the first landing was shortened.
                    landing = FlameDashLanding(player, current, previous, skillId, minRange: 0);
                    if (landing == current) return null;
                    var segment = FlameDashGroundSegment(player, skillId, gem.Effect, sequence, current, landing);
                    player.Walk.TeleportForSkill(landing.X, landing.Y, now);
                    PlaceFlameDashGround(player, current, landing, skillId, gem.Effect, now);
                    var bytes = new WorldRecordBuilder(player, admission);
                    bytes.World(player.Id, InstanceProtocol.Teleport(player.Id, landing.X, landing.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                        $"0x01b7 Flame Dash repeat ({current.X}, {current.Y}) -> ({landing.X}, {landing.Y})");
                    bytes.World(player.Id, segment, "0x02c8 Flame Dash repeat burning ground");
                    return bytes.Build();
                });
                if (!moved || landing == current) return;
                (previous, current) = (current, landing);
                await HitLanding(previous, current, repeat);
            }

            Task HitLanding((int X, int Y) origin, (int X, int Y) landing, int repeat)
            {
                var areas = repeat == 0 ? cascadeAreas : SpellCascadeAreas(player, gem.Effect, supported.Stats, origin, landing);
                if (repeat > 0 && beidat is { ExtraAreas: > 0 })
                    AppendBeidatAreas(player, gem.Effect, supported.Stats, origin, landing, beidat.ExtraAreas, areas);
                return Task.WhenAll(areas.Prepend(landing).Select((centre, index) => ExecuteAreaSkillHitAsync(new SkillCastContext
                {
                    Player = player, SkillId = skillId, Gem = gem, From = origin, To = centre,
                    Immediate = repeat > 0, RepeatDelay = WaveDelay(index - 1),
                    Sequence = sequence, ActionToken = action, CooldownUse = cooldownUse,
                    TargetId = repeat == 0 ? targetId : 0, Repeat = repeat, SwingAt = repeat == 0 ? swingAt : null,
                    UseOverlay = new()
                    {
                        CriticalRoll = criticalRoll, Sacrifice = sacrifice,
                        HitAndAilmentMore = (beidat?.More ?? 1) * useDamageMore,
                    },
                })));
            }
        }

        async Task PlayDoubleStrikePairs(DoubleStrikePairs use)
        {
            double pairAt = use.Start;
            for (int pair = 0; pair < use.Durations.Length; pair++)
            {
                double duration = use.Durations[pair];
                if (pair > 0)
                {
                    await AreaDelay(player, Math.Max(0, pairAt - AreaTime(player)));
                    await WhilePaused(player);
                    if (!CanReleaseTimedSpell() || player.ActionInterruptionGeneration != recoveryGeneration
                        || !PlayerStateAllowsAction(player)) break;
                    if (CurrentPlayerSkillSourceLocked(player, skillId) is not { Active: true } source
                        || source.Effect != gem.Effect || source.Gem != gem.Gem) break;
                    BeginDoubleStrikePair(player, use.Maximum, AreaTime(player));
                }
                jobs.Add(ExecuteAreaSkillHitAsync(new SkillCastContext
                {
                    Player = player, SkillId = skillId, Gem = gem, From = from, To = to,
                    Sequence = sequence, ActionToken = actionToken, CooldownUse = cooldownUse,
                    TargetId = targetId, Repeat = pair, SwingAt = pairAt, StrikeSeconds = duration,
                    UseOverlay = new()
                    {
                        RuthlessUse = repeatRuthless, CriticalRoll = criticalRoll, Sacrifice = sacrifice,
                        CryExerted = cryExerted, DamageMore = MeleeRepeatDamageMore(player, skillId, pair),
                        AncestralTargets = ancestralTargets, RallyingDamage = rallyingDamage,
                        TraumaUse = traumaUse, RepeatTargets = repeatTargets,
                    },
                }));
                pairAt += duration;
            }
            await Task.WhenAll(jobs);
        }
        if (SkillsFor(player).EffectId(gem.Effect) == VaalReaveEffect)
            StartVaalReave(player, supported.Stats);
        var frostboltNova = effectId == FrostboltNovaEffect && spellRepeats > 0
            ? new FrostboltNovaUse(player.ProjectileEpoch, spellRepeats) : null;
        int? ringArt = !channelled && SkillsFor(player).ActionHash(gem.Effect) == IceNovaRing.Action
            ? SentSkillStat(player, skillId, Stat.SkillArtVariation, gem.Effect)
                ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem),
                    SupportedStats(player, skillId).GetValueOrDefault(Stat.SkillArtVariation))
            : null;
        double sealGap = seals == 0 ? 0 : (CastMs(player, gem.Effect, skillId) ?? 0) / 10000d;
        for (int release = 0; release <= Math.Max(spellRepeats, meleeRepeats) + seals; release++)
        {
            int repeat = Math.Max(0, release - seals);
            double sealDelay = Math.Min(release, seals) * sealGap;
            double reoccurrenceScale = UnleashReoccurrenceMore(reoccurrenceMore, release, seals, reoccurrenceBonusPerStep);
            double more = useDamageMore * reoccurrenceScale;
            if (arc && CastMs(player, gem.Effect, skillId) is int arcMs)
            {
                double windup = sealDelay + arcMs / 1000d
                    * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject));
                var session = ProjectilesFor(player);
                long due = GameServer.Core.Projectiles.ProjectileRuntime.Time(Math.Max(AreaTime(player),
                    session.Runtime.Now / (double)GameServer.Core.Projectiles.ProjectileRuntime.QuantaPerSecond) + windup);
                ScheduleArcContact(player, session, gem, to, null, () => CanReleaseTimedSpell()
                    && player.ActionInterruptionGeneration == recoveryGeneration
                    && SameTriggerSource(supported, SupportedSkill(player, skillId)), targetId, due, sequence,
                    criticalRoll ?? CaptureSkillCriticalRoll(player, skillId), sacrifice, more, beidat?.Chains ?? 0, beidat?.More ?? 1,
                    repeat: repeat, suspend: release == 0);
                continue;
            }
            if (timedAreaCast is int timedAreaWindup)
            {
                double windup = sealDelay + timedAreaWindup / 1000d
                    * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject));
                var session = ProjectilesFor(player);
                session.ScheduleTimedAreaSpell(gem, to, targetId, windup, sequence, CanReleaseTimedSpell, criticalRoll, sacrifice, more, repeat,
                    suspendExtraAreas: release == 0 ? cascadeAreas : null);
                for (int i = 0; i < cascadeAreas.Count; i++)
                    session.ScheduleTimedAreaSpell(gem, cascadeAreas[i], 0, windup + WaveDelay(i), sequence, CanReleaseTimedSpell, criticalRoll, sacrifice, more, repeat);
                continue;
            }
            if (fallingStorm is { } storm)
            {
                double windup = sealDelay + storm.Cast / 1000d
                    * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject));
                storm.Session.ScheduleFallingStorm(gem, to, windup, CanReleaseTimedSpell, sacrifice, criticalRoll, repeat, more,
                    suspendExtraAreas: release == 0 ? cascadeAreas : null);
                for (int i = 0; i < cascadeAreas.Count; i++)
                    storm.Session.ScheduleFallingStorm(gem, cascadeAreas[i], windup + WaveDelay(i), CanReleaseTimedSpell, sacrifice, criticalRoll, repeat, more);
                continue;
            }
            if (stormCall)
            {
                jobs.Add(PlaceStormCall(player, skillId, gem, to, repeat, actionToken, cooldownUse,
                    criticalRoll, sacrifice, sealDelay, more, release == 0 ? cascadeAreas : null));
                for (int i = 0; i < cascadeAreas.Count; i++)
                    jobs.Add(PlaceStormCall(player, skillId, gem, cascadeAreas[i], repeat, actionToken, cooldownUse,
                        criticalRoll, sacrifice, sealDelay + WaveDelay(i), more));
                continue;
            }
            // Dark Bargain explodes at skeletons (or the player), not at the aim: each repeat pays and chains again.
            if (darkBargain)
            {
                jobs.Add(DarkBargainCast(player, skillId, gem, to, repeat, actionToken, cooldownUse, criticalRoll, sacrifice, sealDelay, more));
                continue;
            }
            // Frostblink of Wintry Blast (IceDash, 850 ms cast): teleports at the cast contact frame using the native
            // 32/42-cell IceDash landing and hits both ends without creating chilled ground.
            if (wintryBlast)
            {
                jobs.Add(FrostblinkWintryBlastCast(player, skillId, gem, to, targetId, repeat, actionToken, cooldownUse,
                    criticalRoll, sacrifice, repeat * repeatInterval + sealDelay, more, swingAt));
                continue;
            }
            if (SpatialSpellEffect(SkillsFor(player).EffectId(gem.Effect)) && CastMs(player, gem.Effect, skillId) is int spatialCast)
            {
                bool Current() => cooldownUse?.Current(player) ?? (actionToken is null || player.ActionCount == actionToken);
                double windup = sealDelay + spatialCast / 1000d
                    * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject));
                var session = ProjectilesFor(player);
                for (int i = -1; i < cascadeAreas.Count; i++)
                    session.ScheduleSpatialSpell(gem, from, i < 0 ? to : cascadeAreas[i], windup + WaveDelay(i),
                        Current, sacrifice, criticalRoll, sequence, repeat, more, targetId: i < 0 ? targetId : 0);
                continue;
            }
            void Hit((int X, int Y) centre, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null, double wave = 0) => jobs.Add(ExecuteAreaSkillHitAsync(new SkillCastContext
            {
                Player = player, SkillId = skillId, Gem = gem, From = from, To = centre,
                Immediate = channelled, Sequence = sequence, ActionToken = actionToken, CooldownUse = cooldownUse,
                ChannelGeneration = channelGeneration, TargetId = targetId, Repeat = repeat, SwingAt = swingAt,
                RepeatDelay = repeat * repeatInterval + sealDelay + wave,
                UseOverlay = new()
                {
                    RuthlessUse = repeatRuthless, CriticalRoll = criticalRoll, RadiusMore = seismicRadiusMore,
                    FistArea = repeat == 0 ? fistArea : 0,
                    ImmolationUse = immolationUse,
                    Sacrifice = sacrifice,
                    DamageMore = reoccurrenceScale
                        * (meleeRepeats > 0 ? MeleeRepeatDamageMore(player, skillId, repeat) : 1),
                    AilmentMore = reoccurrenceScale,
                    Discharge = discharge, CryExerted = cryExerted,
                    HitAndAilmentMore = (repeat == 0 ? fistMore : 1) * (beidat?.More ?? 1) * useDamageMore,
                    SeismicExerted = seismicArea.HasValue, AncestralTargets = ancestralTargets,
                    RallyingDamage = rallyingDamage, TraumaUse = traumaUse, RepeatTargets = repeatTargets,

                    SuspendExtraAreas = suspendExtraAreas,
                    RingArt = ringArt,
                    // Unleash reoccurrences also have repeat == 0. They select their own centres without
                    // replacing the original bolts that Spell Echo follows or shortening the cast hold again.
                    FrostboltNova = centre == to && (release == 0 || repeat > 0) ? frostboltNova : null,
                },
            }));
            Hit(to, spell && !channelled && release == 0 ? cascadeAreas : null);
            for (int i = 0; i < cascadeAreas.Count; i++) Hit(cascadeAreas[i], wave: WaveDelay(i));
        }
        return Task.WhenAll(jobs);
    }

    // A channelled skill's hits (Cyclone): one sweep around the player every attack time (SupportedAttackSeconds: the
    // skill's own speed, its supports and the player's attack speed, as the tooltip shows) for as long as the channel
    // runs. The hits used to wait for the client's position updates (C→S 0x197), which do not come at that rate, so a
    // short channel landed one late sweep. The channel ends with C→S 0x199, a replacement action, insufficient mana,
    // death or travel. A moving channel also stops if its periodic 0x197 updates go silent. For a stationary channel,
    // 0x198 reports a change of aim, and an unchanged cursor can stay silent for the whole hold.
    public static double FocusedChannelMore(double seconds, int perSecond) =>
        1 + Math.Clamp(Math.Floor(seconds) * perSecond, 0, 60) / 100d;

    // Focused Channelling's other half: "Supported Skills have 20% more Cost per second Channelled, up to a maximum of
    // 100%" (poewiki; the client constant support_focus_channel_cost_+%_final_per_second_channelling_up_to_100% is 20 at
    // every level). Paid ticks use the time since the current channel began, including for Winter Orb.
    // Spells released by Cast while Channelling pay their own cost.
    public static int FocusedChannelCostPercent(double seconds, int perSecond) =>
        100 + (int)Math.Clamp(Math.Floor(seconds) * perSecond, 0, 100);

    public const double ChannelSilenceSeconds = 1.0;

    sealed class ChannelEndTracker { public int FinishedGeneration = -1; }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, ChannelEndTracker> ChannelEnds = new();

    public static Task EmitPredictiveChannelFinished(Player player, int generation, ushort sequence) =>
        EmitPredictiveChannelFinished(player, generation, sequence, null);

    static async Task EmitPredictiveChannelFinished(Player player, int generation, ushort sequence, (int X, int Y)? landing)
    {
        if (player.Closed || player.LeavingArea || player.Connection.LockstepClient) return;
        var tracker = ChannelEnds.GetOrCreateValue(player);
        lock (tracker)
        {
            if (generation <= tracker.FinishedGeneration) return;
            tracker.FinishedGeneration = generation;
        }
        await SendWorldRecord(player, player.Id, ChannelFinishedRecord(player, sequence, landing),
            $"0x01ae channel 0x{sequence:x4} ended");
    }

    public static Task RunChannel(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, int action,
        (int X, int Y) initialAim = default) => RunChannel(player, skillId, gem, action, initialAim, initialCostPaid: false);

    static async Task RunChannel(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, int action,
        (int X, int Y) initialAim, bool initialCostPaid)
    {
        int generation = player.ChannelGeneration;
        ushort channelSequence = player.ChannelSkillSequence;
        double channelStarted = AreaTime(player);
        var paymentAtStart = player.PaidChannel;
        var lycia = initialCostPaid ? StartLyciaChannel(player, skillId, gem.Effect, action, generation, initialAim, channelStarted) : null;
        bool Running() => ChannelCurrent(player, skillId, action, generation);
        // Winter Orb's orb and its firing loop live in WinterOrb.cs: the loop starts with the channel and outlives it,
        // while this channel's cast ticks only build the orb's stages.
        uint orbEffect = 0;
        bool snipe = IsSnipe(gem.Effect);
        bool scourge = IsChannelledScourgeArrow(gem.Effect);
        var flameblast = FlameblastChannels.TryGetValue(player, out var flame)
            && flame.Skill == skillId && flame.Generation == generation && flame.Action == action ? flame : null;
        var deathWish = DeathWishChannels.TryGetValue(player, out var dw)
            && dw.Skill == skillId && dw.Generation == generation && dw.Action == action ? dw : null;
        var aimedPulse = ActiveAimedPulseChannel(player);
        bool blight = aimedPulse is not null && IsBlightChannel(SkillsFor(player).EffectId(gem.Effect));
        bool scorchingRay = aimedPulse is not null && IsScorchingRay(SkillsFor(player).EffectId(gem.Effect));
        int rayInterruption = player.ActionInterruptionGeneration;
        bool vaalFlurry = SkillsFor(player).EffectId(gem.Effect) == VaalBladeFlurryEffect;
        int flurryInterruption = player.ActionInterruptionGeneration;
        var incinerate = aimedPulse?.Incinerate;
        bool stormBurst = aimedPulse is not null && IsStormBurst(SkillsFor(player).EffectId(gem.Effect));
        bool firstStagePaid = snipe
            || initialCostPaid && (flameblast is not null || deathWish is not null || incinerate is not null);
        ChargedDashChannel? dash;
        lock (LevelUpdatesFor(player).Gate) dash = CurrentChargedDash(player);
        bool OwnsChannel() => player.ChannelGeneration == generation && player.ChannelSkill == skillId && player.ActionCount == action;
        async Task EndPaidChannel(double now)
        {
            (int X, int Y)? dashLanding;
            bool lockstep;
            lock (LevelUpdatesFor(player).Gate)
            {
                if (!OwnsChannel()) return;
                dashLanding = EndChannel(player, now);
                ClearPaidChannel(player);
                MarkPlayerStats(player, PlayerStatStep.Sources);
                lockstep = player.Connection.LockstepClient;
                if (lockstep) player.LockstepSkill.Clear();
            }
            if (!lockstep)
            {
                await EmitPredictiveChannelFinished(player, generation, channelSequence, dashLanding);
                return;
            }
            await SendWorldRecord(player, player.Id, ChannelFinishedRecord(player, channelSequence, dashLanding),
                $"0x01ae {gem.Name} 0x{channelSequence:x4} ended");
        }
        bool divineIre = IsDivineIre(player, gem.Effect);
        var divine = divineIre ? CurrentDivineIre(player) : null;
        bool stormbind = IsStormbind(player, gem.Effect);
        var storm = stormbind ? CurrentStormbind(player) : null;
        ushort winterHydrosphere = IsWinterOrb(gem.Effect) ? WinterHydrosphereSkill(player) : (ushort)0;

        Task AimedPulse(AimedPulseChannel pulse, double elapsed)
        {
            double pact = lycia?.Pact.DamageMore ?? 1;
            if (stormBurst)
            {
                if (pulse.StormBurst is { } burst) PulseStormBurst(player, pulse, burst, gem, elapsed, pact);
                return Task.CompletedTask;
            }
            if (!blight) return PulseLightningTendrils(player, pulse, gem, action, elapsed, pact);
            PulseBlight(player, pulse, gem.Effect, action, elapsed, pact);
            return Task.CompletedTask;
        }
        try
        {
            if (initialCostPaid && aimedPulse is not null && incinerate is null)
            {
                if (scorchingRay)
                {
                    if (SupportedChannelSeconds(player, skillId) is double startInterval)
                        PayScorchingRayPulse(
                            player, aimedPulse, gem.Effect, action, startInterval, 0, lycia?.Pact.DamageMore ?? 1);
                }
                else
                    await AimedPulse(aimedPulse, 0);
            }
            if (dash is not null) StartChargedDashWave(player, dash, channelStarted);
            if (IsWinterOrb(gem.Effect))
            {
                orbEffect = await WinterOrbStart(player, skillId, gem, action);
                if (initialCostPaid && winterHydrosphere != 0)
                    TriggerWinterHydrosphere(player, winterHydrosphere, initialAim, generation);
            }
            else if (snipe)
                await SnipeStart(player, skillId, gem, action, initialAim);
            else if (scourge)
                StartScourgeChannel(player, gem, action, generation, channelSequence, initialAim, initialCostPaid);
            else if (initialCostPaid && divine is not null && SkillsFor(player).EffectId(gem.Effect) != "DivineIre")
                PulseDivineIre(player, divine, gem, lycia?.Pact.DamageMore ?? 1);
            else if (initialCostPaid && storm is not null)
                PulseStormbind(player, storm, storm.InitialMana, lycia?.Pact.DamageMore ?? 1);
            // Overheat's per-3 value, read once for the channel rather than a skill build on every tick.
            const uint overheatStat = Stat.SupportOverheatAilmentDamagePlusPctFinalPer3FortificationConsumed;
            int overheatPerThree = overheatStat is var overheatKey
                ? SupportedSkill(player, skillId).Stats.GetValueOrDefault(overheatKey) : 0;
            byte channelActionByte = 0;
            // A deadline exactly three frames away can subtract to 0.09900000000000375.
            // AreaDelay rounds up to frames, so tolerate the same roundoff on both sides
            // of the wait. Keep the fractional deadline for the next hit.
            const double frameEpsilon = 1e-9;
            while (true)
            {
                if (!Running()) return;
                double tolerance = player.Frames.Running ? frameEpsilon : 0;
                double wait = player.NextChannelHitAt - AreaTime(player) - tolerance;
                if (wait > 0)
                {
                    if (snipe)
                    {
                        try { await AreaDelay(player, wait, SnipeWaitToken(player, generation, action)); }
                        catch (OperationCanceledException) { }
                    }
                    else if (!player.Frames.Running && AreaUpdateContext.Value is { Schedule: { } schedule })
                        await schedule.Wait((int)Math.Ceiling(wait * 1000), CancellationToken.None);
                    else await AreaDelay(player, wait);
                }
                await WhilePaused(player);
                if (!Running()) return;
                double now = AreaTime(player);
                if (paymentAtStart?.DeferredCooldown is { } deferred && deferred.State.SpentUses > 1)
                    lock (LevelUpdatesFor(player).Gate)
                    {
                        // Let earlier charges finish. Publish rate zero when the held use reaches the front.
                        deferred.State.Refresh(now, deferred.State.Rate);
                        if (deferred.State.RecoveryFrozen && player.ProjectileRuntime is { Active: true } session)
                            session.Enqueue(() => SendNativeCooldownRefresh(player));
                    }
                uint cost, lifeCost;
                if (!Running() || player.Paused || now + tolerance < player.NextChannelHitAt) continue;
                // A freeze or a stun's hit recovery interrupts the channelled action: no stage is paid or swept until it
                // ends. The client's updates are dropped meanwhile, so a longer one ends the channel by silence.
                bool blocked = PlayerActionBlocked(player, now, now);
                if (dash is not null && (blocked || dash.Interruption != player.ActionInterruptionGeneration))
                {
                    await EndPaidChannel(now);
                    return;
                }
                if (divine is not null && (blocked || divine.Interruption != player.ActionInterruptionGeneration)
                    || storm is not null && (blocked || !StormbindChannelCurrent(player, storm))
                    || flameblast is not null && (blocked || flameblast.Interruption != player.ActionInterruptionGeneration)
                    || vaalFlurry && (blocked || flurryInterruption != player.ActionInterruptionGeneration)
                    || scorchingRay && (blocked || rayInterruption != player.ActionInterruptionGeneration)
                    || incinerate is not null && (blocked || incinerate.Interruption != player.ActionInterruptionGeneration)
                    || aimedPulse?.StormBurst is { } burst && (blocked || burst.Interruption != player.ActionInterruptionGeneration))
                {
                    AbortStartedChannel(player, generation);
                    return;
                }
                if (blocked) { player.NextChannelHitAt = now + TickSeconds; continue; }
                var activeGem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
                if (activeGem.Name is null || activeGem.Effect != gem.Effect
                    || GemSkillInstanceDisabled(player, activeGem.Effect, skillId) is not null)
                { SetChannelSkill(player, 0, now); player.ChannelGeneration++; return; }
                gem = activeGem;
                player.Connection.Performance.RecordMilliseconds(LatencyPhase.ChannelLate, (now - player.NextChannelHitAt) * 1000);
                if (SupportedChannelSeconds(player, skillId) is not double interval)
                { SetChannelSkill(player, 0, now); player.ChannelGeneration++; ClearPaidChannel(player); return; }
                player.NextChannelHitAt = Math.Max(player.NextChannelHitAt, now - 0.05) + interval;
                if (vaalFlurry)
                {
                    if (TickVaalBladeFlurry(player, generation, now))
                    {
                        await EndPaidChannel(now);
                        return;
                    }
                    continue;
                }
                if (flameblast is not null)
                {
                    await TickFlameblast(player, flameblast, now, firstStagePaid, overheatPerThree, lycia);
                    firstStagePaid = false;
                    continue;
                }
                if (deathWish is not null)
                {
                    await TickDeathWish(player, deathWish, now, firstStagePaid, lycia);
                    firstStagePaid = false;
                    continue;
                }
                // Payment and admission share the channel's generation check.
                if (firstStagePaid)
                {
                    // The cast already paid for the first stage.
                    cost = lifeCost = 0;
                    firstStagePaid = false;
                }
                else if (!PayMana(player, skillId, out cost, out lifeCost, 100, useSpell: false, triggered: true,
                             channelSeconds: now - channelStarted, upfront: false))
                {
                    await EndPaidChannel(now);
                    await SendPlayerMana(player, "channel stopped");
                    return;
                }
                else
                {
                    var priorPaid = player.PaidChannel;
                    if (CombatLifetime is not { IsActive: true } rules) ClearPaidChannel(player);
                    else
                    {
                        player.PaidChannel = player.PaidChannel is { } prior && prior.Generation == generation
                            && prior.Action == action && prior.Skill == skillId && ReferenceEquals(prior.Rules, rules)
                            && double.IsFinite(prior.StartedAt) ? prior with { }
                            : new(skillId, gem.Effect, action, generation, rules) { StartedAt = now };
                        if (!Equals(priorPaid, player.PaidChannel)) SkillDynamic.MarkChanged(player, SkillDynamicKey.PaidChannel);
                    }
                    if (cost > 0 && SkillsFor(player).IsAttack(gem.Effect) && WeaponProfileFor(player, activeSet: true).Bow)
                    {
                        var channelAim = snipe && SnipeRuntimes.TryGetValue(player, out var snipeState)
                            ? snipeState.Aim
                            : scourge && ScourgeChannels.TryGetValue(player, out var scourgeState)
                                ? scourgeState.Aim : initialAim;
                        RecordPaidBowAttackLocked(player, skillId, SupportedSkill(player, skillId), cost, channelAim);
                    }
                    // Overheat: every paid channel tick is a use, so it consumes the Fortification gained since the
                    // last one; the first tick's use already consumed in LaunchProjectile.
                    if (overheatPerThree > 0)
                        OverheatConsumeLocked(player, skillId, name => name == overheatStat ? overheatPerThree : 0, now);
                }
                if (!Running()) { await SendPlayerMana(player, "channel stopped"); return; }
                if (cost > 0 || lifeCost > 0) await SendSkillCost(player, lifeCost, $"channel cost {cost} mana, {lifeCost} life");
                if (!Running()) return;
                // Winter Orb's orb pelts nearby enemies on its own loop (WinterOrb.cs); it does not sweep around the
                // player. This cast tick only builds a stage, so a faster caster charges the orb sooner.
                if (IsWinterOrb(gem.Effect))
                {
                    WinterOrbStageStep(player);
                    if (winterHydrosphere != 0)
                        TriggerWinterHydrosphere(player, winterHydrosphere, initialAim, generation);
                    await WinterOrbPresentStages(player);
                    continue;
                }
                if (snipe)
                {
                    SnipeStageStep(player, generation, action);
                    await SnipePresentStages(player);
                    continue;
                }
                if (scourge)
                {
                    GainScourgeStage(player, generation, action);
                    continue;
                }
                if (divineIre)
                {
                    if (divine is not null) PulseDivineIre(player, divine, gem, lycia?.Pact.DamageMore ?? 1);
                    continue;
                }
                if (stormbind)
                {
                    if (storm is not null) PulseStormbind(player, storm, cost, lycia?.Pact.DamageMore ?? 1);
                    continue;
                }
                if (ActiveWitherChannel(player) is { } wither)
                {
                    using (ProjectileMutation(player))
                        if (Running()) WitherPulseLocked(player, SupportedSkill(player, skillId), wither.Aim, AreaTime(player));
                    continue;
                }
                if (aimedPulse is not null)
                {
                    if (scorchingRay)
                        PayScorchingRayPulse(player, aimedPulse, gem.Effect, action, interval, now - channelStarted,
                            lycia?.Pact.DamageMore ?? 1);
                    else if (incinerate is not null)
                        await PulseIncinerate(player, aimedPulse, incinerate, gem, lycia?.Pact.DamageMore ?? 1);
                    else await AimedPulse(aimedPulse, now - channelStarted);
                    continue;
                }
                double focusedMore = FocusedChannelMore(now - channelStarted,
                    GolemStat(SupportedSkill(player, skillId).Stats, Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));
                if (dash is not null)
                {
                    StepChargedDash(player, dash, now, focusedMore);
                    continue;
                }
                var at = player.Walk.Position(AreaTime(player));
                channelActionByte = (byte)(channelActionByte == byte.MaxValue ? 1 : channelActionByte + 1);
                await ExecuteAreaSkillHitAsync(new SkillCastContext
                {
                    Player = player, SkillId = skillId, Gem = gem, From = at, To = at,
                    Immediate = true, Sequence = player.ChannelSkillSequence, ChannelActionByte = channelActionByte,
                    ActionToken = action, ChannelGeneration = generation,
                    UseOverlay = new() { DamageMore = focusedMore, HitAndAilmentMore = lycia?.Pact.DamageMore ?? 1 },
                });
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        finally
        {
            if (lycia is not null && player.ProjectileRuntime is ProjectileSession lyciaSession)
                using (ProjectileMutation(player, advance: false))
                    FinishLyciaChannel(lyciaSession, lycia, GameServer.Core.Projectiles.ProjectileRuntime.Time(AreaTime(player)));
            // Winter Orb's orb outlives its channel (WinterOrb.cs): it keeps firing on its decaying stages until the
            // duration they leave runs out, and death or an area change retires it with the connection. It has no object
            // of its own to remove: the client draws the orb from the stage buff.
            if (orbEffect != 0) WinterOrbRelease(player, generation, action);
            if (snipe) await FinishSnipe(player, generation, action);
            if (scourge) RetireScourgeChannel(player, generation, action);
            lock (LevelUpdatesFor(player).Gate)
            {
                if (paymentAtStart is { } starting && starting.Generation == generation && starting.Action == action)
                    StartPaidChannelRecovery(player, starting, AreaTime(player));
                if (player.PaidChannel is { } payment && payment.Generation == generation && payment.Action == action)
                    ClearPaidChannel(player);
                if (ChannelHitSupports.TryGetValue(player, out var support) && support.Generation == generation)
                    ChannelHitSupports.Remove(player);
                if (OwnsChannel() && IsMovingChannel(player, gem.Effect))
                {
                    double endedAt = AreaTime(player);
                    if (player.Connection.LockstepClient) player.Walk.Cancel(endedAt);
                    else
                    {
                        var (x, y) = player.Walk.Position(endedAt);
                        player.Walk.Order(x, y, endedAt);
                    }
                    SetChannelSkill(player, 0, endedAt);
                    player.ChannelGeneration++;
                    MarkPlayerStats(player, PlayerStatStep.Sources);
                }
                if (SkillsFor(player).EffectId(gem.Effect) == WitherEffect
                    && WitherChannels.TryGetValue(player, out var wither) && wither.Generation == generation)
                    WitherChannels.Remove(player);
                if (flameblast?.Blood is not null && player.ChannelGeneration == generation)
                {
                    AbortStartedChannel(player, generation);
                    if (player.Connection.LockstepClient) player.LockstepSkill.Clear();
                }
                else if (flameblast is not null) RetireFlameblastLocked(player, generation);
                if (deathWish is not null) RetireDeathWishLocked(player, generation);
                if (aimedPulse is not null && AimedPulseChannels.TryGetValue(player, out var currentPulse)
                    && ReferenceEquals(aimedPulse, currentPulse))
                {
                    if (incinerate is not null) RetireIncinerateLocked(player, generation);
                    else AimedPulseChannels.Remove(player);
                }
            }
            EndCycloneStages(player, generation, AreaTime(player));
            RetireBladeFlurry(player, generation);
            (int X, int Y)? dashLanding = null;
            if (dash is not null)
                lock (LevelUpdatesFor(player).Gate)
                {
                    RetireChargedDashLocked(player, generation);
                    dashLanding = dash.Landing;
                }
            if (storm is not null)
                lock (LevelUpdatesFor(player).Gate)
                {
                    RetireStormbind(player, generation);
                    dashLanding ??= storm.Landing;
                }
            if (!player.Connection.LockstepClient)
                await EmitPredictiveChannelFinished(player, generation, channelSequence, dashLanding);
            if (divine is not null)
                lock (LevelUpdatesFor(player).Gate) RetireDivineIre(player, generation);
        }
    }

    // Cyclone moves while it is channelled: its final movement modifier (cyclone_movement_speed_+%_final, from the gem's
    // stats with its supports); null for a channel that stands (Blade Flurry …).
    public static int? ChannelWalkPercent(Player player, ushort skillId, int effect) =>
        IsMovingChannel(player, effect)
            ? GolemStat(SupportedSkill(player, skillId).Stats, Stat.CycloneMovementSpeedPlusPctFinal) : null;

    static bool IsMovingChannel(Player player, int effect) => SkillArea.IsCyclone(SkillsFor(player).EffectId(effect));

    // C→S 0x197: the point the held channel is aimed at now (the cursor's cell), not the player's cell: it can be the
    // whole screen away the moment the channel starts. The client walks Cyclone's player toward it at the movement speed
    // with the skill's final modifier, as an order re-aimed on every update; the sweeps follow that walk (RunChannel).
    // A channel that stands keeps the player where it is.
    public static void ChannelAimedAt(Player player, int x, int y, double at) => ApplyChannelAim(player, x, y, at);

    static bool ApplyChannelAim(Player player, int x, int y, double at)
    {
        bool dashAimed = AimChargedDash(player, (x, y), at);
        AimChannelTriggers(player, (x, y));
        if (player.ProjectileRuntime is ProjectileSession { LyciaChannel: { } lycia }
            && lycia.Generation == player.ChannelGeneration && lycia.Action == player.ActionCount) lycia.Aim = (x, y);
        SnipeAimedAt(player, (x, y));
        ScourgeAimedAt(player, (x, y));
        if (player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill)
            ApplyCycloneAimMovement(player, x, y, at);
        bool aimed = AimDivineIre(player, (x, y));
        bool stormAimed = AimStormbind(player, (x, y));
        if (ActiveWitherChannel(player) is { } wither && wither.Aim != (x, y))
        {
            wither.Aim = (x, y);
            return true;
        }
        return AimPulseChannel(player, (x, y)) || AimBladeFlurry(player, (x, y)) || dashAimed || aimed || stormAimed;
    }

    // 3.29 CycloneChannelled::UpdateMovement (0x141d47c60): the cursor distance squared selects a deadzone and four
    // speed tiers over the walk's usual speed (base 4, step 4): <16 stops, 16..64 0.25x, 65..144 0.50x, 145..256
    // 0.75x, >256 1.00x. PlayerWalk's scaled order keeps Walk.Speed untouched. The action's own path block always asks
    // for a phasing path (its constructor 0x1412d1630 sets +0x7a6; the body test 0x141e65ae0), and its steps' blocked
    // test answers no: living bodies never stop or turn a Cyclone, with or without phasing.
    static void ApplyCycloneAimMovement(Player player, int x, int y, double at)
    {
        var here = player.Walk.Position(at);
        long dx = x - here.X, dy = y - here.Y;
        long distSq = dx * dx + dy * dy;
        if (distSq < 16)
        {
            player.Walk.Cancel(at);
            return;
        }
        double scale = distSq <= 64 ? 0.25 : distSq <= 144 ? 0.50 : distSq <= 256 ? 0.75 : 1.0;
        player.Walk.Order(x, y, at, scale, () => player.PhasingBlockers);
    }

    // C→S 0x193 (class 0x1431767e8, writer 0x140911210, sender 0x14011ecb0): retarget an active held or channelled
    // action onto an object in the area. Applies in both lockstep and predictive modes; safely ignored when idle,
    // blocked, or when the target object is absent or dead.
    public static async Task RetargetAction(Player player, uint targetId, long readAt = 0)
    {
        if (player.Closed || player.LeavingArea) return;
        (int X, int Y)? fallbackPos = null;
        if (targetId != player.Id)
        {
            if (player.Npcs.TryGetValue(targetId, out var npc)) fallbackPos = (npc.X, npc.Y);
            if (fallbackPos is null && player.Instance?.Ground.Get(targetId) is { } ground)
                fallbackPos = (ground.GridX, ground.GridY);
        }

        bool aimLockstepChannel = false;
        (ushort Sequence, (int X, int Y) Aim)? predictiveAim = null;
        {
            double now = AreaTime(player);
            double at = Math.Max(player.ClockAt(readAt), player.ProjectileRuntime?.Runtime.Now / 120000d ?? 0);
            if (player.Closed || player.LeavingArea || PlayerActionBlocked(player, at, now))
                return;

            (int X, int Y) aim;
            bool isMonster = false;
            int heldEffect = player.LockstepSkill.Held
                ? GemSkillEffects(player).FirstOrDefault(g => g.Id == player.LockstepSkill.Skill).Effect : -1;
            bool heldCorpseRaise = CorpseRaiseEffect(SkillsFor(player).EffectId(heldEffect));
            var animated = AnimatedCastDefinition(player, heldEffect);
            if (animated is not null && AnimatedGroundTargetHidden(player, targetId)) return;
            bool keepTarget = animated is null && !heldCorpseRaise && player.LockstepSkill.KeepObjectTarget;
            if (player.Area.Monsters.TryGetValue(targetId, out var monster))
            {
                if (monster.Dead || monster.Life == 0)
                {
                    if (!heldCorpseRaise
                        || !monster.Hostile || monster.CorpseConsumed || monster.Ailments.Shattered
                        || !CorpseTypeAllowsUse(monster, minionSkill: true))
                        return;
                    keepTarget = true;
                    isMonster = true;
                }
                else if (!heldCorpseRaise)
                {
                    isMonster = true;
                }
                aim = monster.Walk.Position(at);
            }
            else if (targetId == player.Id)
                aim = player.Walk.Position(at);
            else if (animated is not null && AnimatedObjectAim(player, animated, targetId) is { } animatedAim)
            {
                keepTarget = true;
                aim = animatedAim;
            }
            else if (fallbackPos is { } pos)
                aim = pos;
            else
                return;

            bool lockstepActive = player.LockstepHold.Active || player.LockstepSkill.Active;
            if (player.Connection.LockstepClient || lockstepActive)
            {
                player.LockstepHold.Update(aim);
                if (player.LockstepSkill.Held)
                {
                    player.LockstepSkill.Retarget(isMonster || animated is not null && keepTarget ? targetId : null, aim, keepTarget);
                    if (player.ChannelSkill != 0 && player.LockstepSkill.Channel == player.ChannelSkillSequence)
                    {
                        player.LastChannelUpdateAt = now;
                        bool movingChannel = player.ChannelMovement.Skill != 0
                            && player.ChannelMovement.Skill == player.ChannelSkill;
                        if (movingChannel && HeldLockstepAimedChannel(player))
                        {
                            player.LockstepChannelAimPending = true;
                            AimChannelTriggers(player, aim);
                        }
                        else
                        {
                            ChannelAimedAt(player, aim.X, aim.Y, at);
                            if (HeldLockstepAimedChannel(player))
                            {
                                player.LastLockstepChannelAim = (aim, at);
                                player.LastLockstepChannelSentAim = aim;
                                player.LockstepChannelAimPending = false;
                            }
                            aimLockstepChannel = true;
                        }
                    }
                    else
                        aimLockstepChannel = player.LockstepSkill.Channel is not null;
                }
            }
            else if (player.ChannelSkill != 0)
            {
                if (ApplyChannelAim(player, aim.X, aim.Y, at)) predictiveAim = (player.ChannelSkillSequence, aim);
                player.LastChannelUpdateAt = now;
            }
        }
        if (aimLockstepChannel)
            await AimLockstepChannel(player);
        else if (predictiveAim is { } changed)
            await SendChannelAim(player, changed.Sequence, changed.Aim);
    }

    // C→S 0x199: the button let go. The channel ends, and a walking one stops where the player is (it was walking only
    // as part of the channel); the walk gets its usual speed back.
    public static void ChannelReleased(Player player, double at) => EndChannel(player, at);

    internal static (int X, int Y)? EndChannel(Player player, double at)
    {
        var session = player.ProjectileRuntime as ProjectileSession;
        var lycia = session?.LyciaChannel;
        if (session is not null && lycia is not null)
            using (ProjectileMutation(player, advance: false))
                FinishLyciaChannel(session, lycia, GameServer.Core.Projectiles.ProjectileRuntime.Time(at));
        lock (LevelUpdatesFor(player).Gate)
        {
            var landing = ReleaseChargedDashLocked(player, at);
            ReleaseDivineIreLocked(player, at, lycia);
            landing ??= ReleaseStormbindLocked(player, at);
            ReleaseFlameblastLocked(player, at, lycia);
            ReleaseDeathWishLocked(player, at, lycia);
            ReleaseIncinerateLocked(player, at, lycia);
            ReleaseStormBurstLocked(player, at);
            SnipeReleasedByInput(player, at);
            ReleaseScourgeChannel(player, at);
            _ = ReleaseBladeFlurry(player, at);
            if (player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill)
            {
                if (player.Connection.LockstepClient) player.Walk.Cancel(at);
                else
                {
                    var (x, y) = player.Walk.Position(at);
                    player.Walk.Order(x, y, at);
                }
            }
            SetChannelSkill(player, 0, at);
            StartPaidChannelRecovery(player, player.PaidChannel, at);
            ClearPaidChannel(player);
            EndCycloneStages(player, player.ChannelGeneration, at);
            player.ChannelGeneration++;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            SnipeWakeChannel(player);
            return landing;
        }
    }

    public static bool ChannelCurrent(Player player, ushort skill, int action, int generation) =>
        ChannelCurrent(player, skill, action, generation, AreaTime(player));

    static bool ChannelCurrent(Player player, ushort skill, int action, int generation, double now)
    {
        return !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0
            && player.ChannelSkill == skill && player.ActionCount == action && player.ChannelGeneration == generation
            // Stationary skills (including Winter Orb) hold the last aim until the button is released.
            && (player.OrbRuntime is { Channelling: true } orb && orb.SkillId == skill
                // Lockstep records the held button and its release. A stationary aim can be silent for the whole hold.
                || player.Connection.LockstepClient && player.LockstepSkill.Held && player.LockstepSkill.Skill == skill
                    && player.LockstepSkill.Channel == player.ChannelSkillSequence
                || IsSnipeChannelling(player, skill)
                || IsScourgeChannelling(player, skill, generation, action)
                || IsBladeFlurryChannelling(player, skill, generation, action)
                || CurrentChargedDash(player) is not null
                || !player.Connection.LockstepClient && player.PaidChannel is { } paid
                    && paid.Skill == skill && paid.Action == action && paid.Generation == generation
                    && !IsMovingChannel(player, paid.Effect)
                || player.PaidChannel is { } pulsePaid && pulsePaid.Skill == skill
                    && (IsAimedPulseEffect(SkillsFor(player).EffectId(pulsePaid.Effect))
                        || IsDivineIre(player, pulsePaid.Effect) || IsFlameblast(SkillsFor(player).EffectId(pulsePaid.Effect))
                        || IsDeathWish(SkillsFor(player).EffectId(pulsePaid.Effect)))
                || now - player.LastChannelUpdateAt <= ChannelSilenceSeconds);
    }

    static bool ChannelPaymentActionCurrent(Player player, ChannelPaymentReceipt receipt, double now) =>
        ReferenceEquals(receipt, player.PaidChannel) && ReferenceEquals(receipt.Rules, CombatLifetime)
        && receipt.Rules.IsActive && !player.Paused
        && ChannelCurrent(player, receipt.Skill, receipt.Action, receipt.Generation, now)
        && !PlayerActionBlocked(player, now, now);

    public static bool PaidChannelCurrent(Player player, ChannelPaymentReceipt receipt)
    {
        if (!CurrentGameWork || !ChannelPaymentActionCurrent(player, receipt, AreaTime(player))) return false;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == receipt.Skill);
        return gem.Name is not null && gem.Effect == receipt.Effect
            && Supports.Of(gem.Effect)?.Types.Contains(47) == true
            && GemSkillInstanceDisabled(player, gem.Effect, receipt.Skill) is null;
    }

    // Centres are appended in pairs, along the aim first and then perpendicular to it.
    internal static double CascadeDelay(IReadOnlyDictionary<uint, int> skill, int index) =>
        (1 + index / 2) * .10 * Math.Max(0, 1 + skill.GetValueOrDefault(Stat.SupportSpellCascadeAreaDelayPlusPct) / 100d);

    public static List<(int X, int Y)> SpellCascadeAreas(Player player, int effect, IReadOnlyDictionary<uint, int> stats,
        (int X, int Y) from, (int X, int Y) to, int? resolvedRadius = null)
    {
        var areas = new List<(int X, int Y)>();
        int sides = stats.GetValueOrDefault(Stat.SupportSpellCascadeNumberOfCascadesPerSide);
        if (sides <= 0 || from == to) return areas;
        int radius = resolvedRadius ?? SkillRadius(player, stats, spell: true, effect);
        if (radius <= 0) return areas;
        bool sideways = stats.GetValueOrDefault(Stat.SupportSpellCascadeSideways) != 0;
        double dx = to.X - from.X, dy = to.Y - from.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        double ax = dx / length, ay = dy / length;
        for (int side = 1; side <= sides; side++)
        {
            int alongX = (int)Math.Round(ax * radius * side);
            int alongY = (int)Math.Round(ay * radius * side);
            areas.Add((to.X + alongX, to.Y + alongY));
            areas.Add((to.X - alongX, to.Y - alongY));
            if (sideways)
            {
                areas.Add((to.X - alongY, to.Y + alongX));
                areas.Add((to.X + alongY, to.Y - alongX));
            }
        }
        return areas;
    }

    // The radius in cells of a gem skill's hit around its aimed point (AreaSkillHit): its own
    // active_skill_base_area_of_effect_radius, else Cyclone's 16 or the generic 12, grown by the player's area stats
    // (SkillArea). The radius stat is in cells (Righteous Fire's 18 is its 1.8 m, verified against the real game 2026-10-23).
    public static int SkillRadius(Player player, IReadOnlyDictionary<uint, int> skillStats, bool spell, int effect,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        var areaStats = SkillAreaStatOverlay(player, skillStats, effect, playerStats);
        Func<uint, int> get = areaStats.GetValueOrDefault;
        return SkillArea.Radius(SkillArea.BaseRadius(SkillsFor(player).EffectId(effect), get), get, spell);
    }

    // A gem skill's secondary radius in cells (active_skill_base_secondary_area_of_effect_radius: Holy Sweep's hammers'
    // 12), grown by the player's area stats as the main one is; 0 for a skill without one.
    public static int SkillSecondaryRadius(Player player, IReadOnlyDictionary<uint, int> skillStats, bool spell, int effect = -1) =>
        SkillSecondaryRadius(player, skillStats, spell, effect, null, null);

    internal static int SkillSecondaryRadius(Player player, IReadOnlyDictionary<uint, int> skillStats, bool spell, int effect,
        IReadOnlyDictionary<uint, int>? playerStats, SkillStatTracker? tracker)
    {
        IReadOnlyDictionary<uint, int> areaStats = effect >= 0
            ? playerStats is not null && tracker is not null
                ? SkillAreaStatsTracked(player, skillStats, effect, playerStats, tracker)
                : SkillAreaStats(player, skillStats, effect, playerStats)
            : MergeSkillStats(playerStats ?? AreaPlayerStats(player), skillStats);
        int Get(uint k) => areaStats.GetValueOrDefault(k);
        int baseRadius = Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        return baseRadius > 0 ? SkillArea.Radius(baseRadius, Get, spell) : 0;
    }

    // An area spell's centre: the aimed point, but a self-targeted spell (Ice Nova, Discharge, Vaal Cold Snap) goes off
    // around the caster wherever it was aimed, as the client's action does (FUN_1419439e0). A Nova among them goes off at
    // the aim when the caster has nova_spells_cast_at_target_location (Devout of Lunaris: "Nova Spells Cast at the
    // targeted location instead of around you"; the client's 0x2a6e).
    public static (int X, int Y) SpellCentre(Player player, int effect, (int X, int Y) from, (int X, int Y) to)
    {
        var skills = SkillsFor(player);
        if (skills.IsNova(effect))
        {
            var caster = CharacterPlayerStats(player);
            if (caster.GetValueOrDefault(Stat.NovaSpellsCastAtMarkedTarget) != 0)
            {
                double now = AreaTime(player);
                if (ActiveMarkTarget(player, now) is { WorldHidden: false } marked)
                    return marked.Walk.Position(now);
            }
            if (caster.GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0) return to;
        }
        return skills.IsSelfTargeted(effect) ? from : to;
    }

    // A gem skill without a projectile (strikes, slams, area spells): a first, simple hit (2026-10-23). It lands once, after
    // the attack contact (attacks) or the area cast clip's contact (spells: AnimationContacts.SpellAreaRelease), on every
    // living monster within the skill's area radius
    // (active_skill_base_area_of_effect_radius, else AreaSkillRadius cells, grown by area of effect: SkillArea) of the aimed point, or of the player for a
    // point too far for a melee skill. Attacks deal the weapon's hit as the default attack does, spells their own damage
    // (SkillCatalog.HitDamage) with the player's stats; both convert, crit and roll per monster. An attack's hit carries
    // the skill's damage effectiveness (SkillCatalog.DamageEffectiveness). Not modelled yet: the skills' own shapes (waves,
    // cones, chains) and stun.
    public static Task AreaSkillHit(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) from, (int X, int Y) to,
        bool immediate = false, ushort sequence = 0, int? actionToken = null, CooldownUseTicket? cooldownUse = null, bool? melee = null,
        double damageMore = 1, uint excludeMonster = 0, SkillCriticalRoll? criticalRoll = null, int? channelGeneration = null,
        uint targetId = 0, int repeat = 0, int? radiusOverride = null, ISet<uint>? once = null, double repeatDelay = 0,
        double radiusMore = 1, SacrificeUse? sacrifice = null, double? swingAt = null, Func<bool>? triggeredCurrent = null,
        DischargeUse? discharge = null, int scaledBlastChaos = 0, uint? singleStrikeTarget = null, Action<uint>? onHit = null,
        ProjectileSession? scheduledSession = null, bool? cryExerted = null, long addedChaos = 0, long baseChaos = 0, HolySweepHammers.Settings? hammer = null,
        bool seismicExerted = false, int? rallyingDamage = null) =>
        AreaSkillHitForUse(null, player, skillId, gem, from, to, immediate, sequence, actionToken,
            cooldownUse, melee, damageMore, excludeMonster, criticalRoll, channelGeneration, targetId, repeat,
            radiusOverride, once, repeatDelay, radiusMore, sacrifice, swingAt, triggeredCurrent, discharge, scaledBlastChaos,
            singleStrikeTarget, onHit, scheduledSession, cryExerted, addedChaos, baseChaos, hammer, seismicExerted: seismicExerted, rallyingDamage: rallyingDamage);

    static Task AreaSkillHitForUse(RuthlessUse? ruthlessUse, Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) from, (int X, int Y) to,
        bool immediate = false, ushort sequence = 0, int? actionToken = null, CooldownUseTicket? cooldownUse = null, bool? melee = null,
        double damageMore = 1, uint excludeMonster = 0, SkillCriticalRoll? criticalRoll = null, int? channelGeneration = null,
        uint targetId = 0, int repeat = 0, int? radiusOverride = null, ISet<uint>? once = null, double repeatDelay = 0,
        double radiusMore = 1, SacrificeUse? sacrifice = null, double? swingAt = null, Func<bool>? triggeredCurrent = null,
        DischargeUse? discharge = null, int scaledBlastChaos = 0, uint? singleStrikeTarget = null, Action<uint>? onHit = null,
        ProjectileSession? scheduledSession = null, bool? cryExerted = null, long addedChaos = 0, long baseChaos = 0, HolySweepHammers.Settings? hammer = null, SpawnedMonster? brandedTarget = null,
        Func<uint, (int X, int Y), bool>? targetFilter = null, int extraStunThresholdReduction = 0, int extraStunDurationPct = 0,
        int extraKnockbackDistancePct = 0, bool removeStunAndKnockback = false, bool offHandWeapon = false,
        int extraCriticalIncrease = 0, IReadOnlyList<uint>? additionalStrikeTargets = null,
        VaalUseReservation? savedVaalPayment = null, VaalFlickerCuts? flickerCuts = null,
        double hitAndAilmentMore = 1, Action<uint>? onDirectHit = null, bool allowMeleeSplash = true,
        BoneshatterContact? boneshatter = null, InfernalBlowUse? infernalBlast = null,
        double? strikeSeconds = null, int extraShockChance = 0, CascadeBurst cascadeBurst = CascadeBurst.None,
        BladeFlurryChannel? flurryRelease = null, bool nearbyOnly = false, bool seismicExerted = false, int ancestralTargets = 0,
        int? rallyingDamage = null, RetainedAreaAttack? retainedAttack = null, IReadOnlyList<uint>? contactTargets = null,
        double hitMore = 1, double spellMore = 1, double ailmentMore = 1, bool forceCritical = false, IncinerateWave? incinerateWave = null,
        TraumaUse? traumaUse = null, SupportedGem? triggeredSpellSource = null, MeleeRepeatTargets? repeatTargets = null,
        double decayMore = 1, int fistArea = 0, ImmolationChargeAdmission? immolationUse = null, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null,
        SuspendedAreaSpell? suspendedSpell = null, bool projectileImpact = false, int extraCriticalMultiplier = 0, long extraDamageIncreased = 0,
        bool extraUnnerveOnHit = false, byte channelActionByte = 0, byte feedbackDerived = 0) =>
        AreaSkillHitStrike(player, skillId, gem, from, to, immediate, sequence, actionToken, cooldownUse,
            melee, damageMore, excludeMonster, criticalRoll, channelGeneration, targetId, repeat, radiusOverride, once,
            repeatDelay, radiusMore, sacrifice, swingAt, triggeredCurrent, discharge, 0, null, ruthlessUse, null, scaledBlastChaos,
            singleStrikeTarget, onHit, scheduledSession, cryExerted, addedChaos, baseChaos, hammer, brandedTarget,
            extraCriticalIncrease, targetFilter, extraStunThresholdReduction, extraStunDurationPct, extraKnockbackDistancePct,
            removeStunAndKnockback, offHandWeapon, retainedAttack: retainedAttack, additionalStrikeTargets: additionalStrikeTargets,
            savedVaalPayment: savedVaalPayment, flickerCuts: flickerCuts,
            hitAndAilmentMore: hitAndAilmentMore, onDirectHit: onDirectHit, allowMeleeSplash: allowMeleeSplash,
            boneshatter: boneshatter, infernalBlast: infernalBlast, strikeSeconds: strikeSeconds,
            extraShockChance: extraShockChance, cascadeBurst: cascadeBurst,
            flurryRelease: flurryRelease, nearbyOnly: nearbyOnly, seismicExerted: seismicExerted, ancestralTargets: ancestralTargets,
            rallyingDamage: rallyingDamage, contactTargets: contactTargets, hitMore: hitMore, spellMore: spellMore, ailmentMore: ailmentMore,
            forceCritical: forceCritical, incinerateWave: incinerateWave, traumaUse: traumaUse,
            triggeredSpellSource: triggeredSpellSource, repeatTargets: repeatTargets, decayMore: decayMore, fistArea: fistArea, immolationUse: immolationUse,
            suspendExtraAreas: suspendExtraAreas, suspendedSpell: suspendedSpell, projectileImpact: projectileImpact,
            extraCriticalMultiplier: extraCriticalMultiplier, extraDamageIncreased: extraDamageIncreased, extraUnnerveOnHit: extraUnnerveOnHit,
            channelActionByte: channelActionByte, feedbackDerived: feedbackDerived);

    private static Task AreaSkillHitStrike(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) from, (int X, int Y) to,
        bool immediate, ushort sequence, int? actionToken, CooldownUseTicket? cooldownUse, bool? melee,
        double damageMore, uint excludeMonster, SkillCriticalRoll? criticalRoll, int? channelGeneration,
        uint targetId, int repeat, int? radiusOverride, ISet<uint>? once, double repeatDelay,
        double radiusMore, SacrificeUse? sacrifice, double? swingAt, Func<bool>? triggeredCurrent, DischargeUse? discharge,
        int strikeIndex, double? firstContactAt, RuthlessUse? ruthlessUse, ISet<uint>? priorTargets, int scaledBlastChaos,
        uint? singleStrikeTarget, Action<uint>? onHit, ProjectileSession? scheduledSession, bool? cryExerted, long prepaidRawExtra, long baseChaos, HolySweepHammers.Settings? hammer,
        SpawnedMonster? brandedTarget = null, int extraCriticalIncrease = 0,
        Func<uint, (int X, int Y), bool>? targetFilter = null, int extraStunThresholdReduction = 0, int extraStunDurationPct = 0,
        int extraKnockbackDistancePct = 0, bool removeStunAndKnockback = false, bool offHandWeapon = false,
        RetainedAreaAttack? retainedAttack = null, ShieldCrushUse? shieldUse = null,
        IReadOnlyList<uint>? additionalStrikeTargets = null,
        VaalUseReservation? savedVaalPayment = null, VaalFlickerCuts? flickerCuts = null,
        double hitAndAilmentMore = 1, Action<uint>? onDirectHit = null, bool allowMeleeSplash = true,
        BoneshatterContact? boneshatter = null, InfernalBlowUse? infernalBlast = null,
        double? strikeSeconds = null, int extraShockChance = 0, CascadeBurst cascadeBurst = CascadeBurst.None,
        IReadOnlyList<uint>? contactTargets = null, BladeFlurryChannel? flurryRelease = null, bool nearbyOnly = false,
        LacerateUse? lacerate = null, SupportedGem? triggeredSpellSource = null, bool seismicExerted = false,
        int ancestralTargets = 0, int? rallyingDamage = null, TraumaUse? traumaUse = null, int extraOtherWarcries = 0,
        double hitMore = 1, double spellMore = 1, double ailmentMore = 1, bool forceCritical = false, IncinerateWave? incinerateWave = null,
        MeleeRepeatTargets? repeatTargets = null, double decayMore = 1, int fistArea = 0, ImmolationChargeAdmission? immolationUse = null,

        IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null, SuspendedAreaSpell? suspendedSpell = null, bool projectileImpact = false,
        int extraCriticalMultiplier = 0, long extraDamageIncreased = 0, bool extraUnnerveOnHit = false,
        byte channelActionByte = 0, byte feedbackDerived = 0) =>
        ExecuteAreaSkillHitAsync(new SkillCastContext
        {
            Player = player, SkillId = skillId, Gem = gem, From = from, To = to, TargetId = targetId, Sequence = sequence,
            ActionToken = actionToken, CooldownUse = cooldownUse, Immediate = immediate,
            ChannelActionByte = channelActionByte, FeedbackDerived = feedbackDerived,
            ChannelGeneration = channelGeneration, Repeat = repeat, RepeatDelay = repeatDelay, SwingAt = swingAt,
            StrikeIndex = strikeIndex, FirstContactAt = firstContactAt, StrikeSeconds = strikeSeconds,
            TriggeredCurrent = triggeredCurrent,
            UseOverlay = new SkillUseModifiers
            {
                Melee = melee, DamageMore = damageMore, HitAndAilmentMore = hitAndAilmentMore,
                HitMore = hitMore, SpellMore = spellMore, AilmentMore = ailmentMore, DecayMore = decayMore,
                PrepaidRawExtra = prepaidRawExtra, BaseChaos = baseChaos, ScaledBlastChaos = scaledBlastChaos,
                ExtraDamageIncreased = extraDamageIncreased,
                RadiusOverride = radiusOverride, RadiusMore = radiusMore, NearbyOnly = nearbyOnly,
                AllowMeleeSplash = allowMeleeSplash, OffHandWeapon = offHandWeapon,
                CriticalRoll = criticalRoll, ExtraCriticalIncrease = extraCriticalIncrease,
                ExtraCriticalMultiplier = extraCriticalMultiplier,
                ExtraUnnerveOnHit = extraUnnerveOnHit,
                ForceCritical = forceCritical, ExtraShockChance = extraShockChance,
                ExtraStunThresholdReduction = extraStunThresholdReduction,
                ExtraStunDurationPct = extraStunDurationPct, ExtraKnockbackDistancePct = extraKnockbackDistancePct,
                RemoveStunAndKnockback = removeStunAndKnockback, CascadeBurst = cascadeBurst,
                CryExerted = cryExerted, SeismicExerted = seismicExerted, AncestralTargets = ancestralTargets,
                RallyingDamage = rallyingDamage, ExtraOtherWarcries = extraOtherWarcries,
                RuthlessUse = ruthlessUse, Sacrifice = sacrifice, Discharge = discharge, TraumaUse = traumaUse,
                ExcludeMonster = excludeMonster, SingleStrikeTarget = singleStrikeTarget,
                Once = once, PriorTargets = priorTargets, TargetFilter = targetFilter,
                AdditionalStrikeTargets = additionalStrikeTargets, ContactTargets = contactTargets,
                RepeatTargets = repeatTargets, BrandedTarget = brandedTarget,
                Hammer = hammer, RetainedAttack = retainedAttack, ShieldUse = shieldUse,
                Boneshatter = boneshatter, InfernalBlast = infernalBlast, FlurryRelease = flurryRelease,
                Lacerate = lacerate, TriggeredSpellSource = triggeredSpellSource, IncinerateWave = incinerateWave,
                SavedVaalPayment = savedVaalPayment, FlickerCuts = flickerCuts,

                FistArea = fistArea, ImmolationUse = immolationUse,
                SuspendExtraAreas = suspendExtraAreas, SuspendedSpell = suspendedSpell,
                OnHit = onHit, OnDirectHit = onDirectHit, ScheduledSession = scheduledSession, ProjectileImpact = projectileImpact,
            },
        });

    // Holy Sweep's hammers (HolySweepHammers): each falls on its point and slams FallSeconds later, an AreaSkillHit of
    // its own around that point (the secondary radius, grown by area of effect) for the sweep's hit with the hammers'
    // less damage. Holy Sweep's land on up to holy_sweep_number_of_holy_bolts_to_create enemies the sweep struck, once
    // each; Hammerfalls' waves fall on the monsters around where it swung (HolySweepHammers.Wave), one wave every rate
    // (faster with the main hand's attack speed) while its duration lasts. Both draw as the client draws its hammers, from
    // the use's sequence, in the client's grid order (ClientEntityGrid). They outlive the swing (a later action does not
    // stop them); a death, an area change or a closed connection does. The hammer hits send no 0x1af: the client draws
    // its own hammers (11-skills.md §9a). Its Holy Sweep candidates are the enemies its own hit roll accepted, which can
    // differ from the server's struck ones. The hammers are hits of the sweep's use, so they share its critical roll.
    static async Task RunHolyHammers(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, HolySweepHammers.Settings hammers,
        IReadOnlyDictionary<uint, int> skillStats, (int X, int Y) centre, (int X, int Y) facing, int sweepRadius,
        List<(uint Id, (int X, int Y) At)> struck, double damageMore, ushort sequence, int repeat, SkillCriticalRoll? criticalRoll,
        bool cryExerted, double hitAndAilmentMore = 1, RetainedAreaAttack? mirage = null)
    {
        try
        {
            int epoch = player.ProjectileEpoch;
            double start = AreaTime(player);
            var areaStats = SkillAreaStats(player, skillStats, gem.Effect);
            int Area(uint k) => areaStats.GetValueOrDefault(k);
            int radius = SkillArea.Radius(hammers.BaseRadius, Area, spell: false);
            var waves = new List<(double At, List<(int X, int Y)> Points)>();
            // The swings this use repeats after this one (Multistrike), which the client's keys carry (HolySweepHammers).
            int repeatsLeft = mirage is null ? Math.Max(0, MeleeAttackRepeats(player, skillId) - repeat) : 0;
            uint source = mirage?.ProxyActor?.Id ?? player.Id;
            if (!hammers.Hammerfall)
            {
                List<(uint Id, (int X, int Y) At)> ordered;
                ordered = ClientEntityGrid.Ordered(player, struck, s => s.Id, s => s.At);
                var picked = HolySweepHammers.Pick(ordered, hammers.Count, sequence, source,
                    s => HolySweepHammers.SweepAngle(centre, facing, s.At), repeatsLeft);
                if (picked.Count == 0) return;
                waves.Add((HolySweepHammers.FallSeconds, [.. picked.Select(p => p.At)]));
                if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                    Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {picked.Count} holy hammer(s) of "
                        + $"{hammers.Count} fall on {string.Join(", ", picked.Select(p => $"0x{p.Id:x}"))} of {struck.Count} struck, "
                        + $"{radius} cells each, {hammers.More:0.##}x damage{(hammers.CannotBeEvaded ? ", cannot be evaded" : "")}");
            }
            else
            {
                // The player's own and the skill's own increases each once: Area holds both.
                var playerStats = CharacterPlayerStats(player);
                int Player(uint k) => GolemStat(playerStats, k);
                int Own(uint k) => skillStats.GetValueOrDefault(k);
                double duration = SkillDurationModifiers.Seconds(hammers.DurationMs, Player, Own, DurationKinds(player, gem.Effect));
                // The rate the client's controller holds: the combined_main_hand_attack_speed_+% of the skill list it last
                // received, not the character's attack speed now (a Rage or charge change since is not in it until the
                // list goes out again).
                int attackSpeed = SentSkillStat(player, skillId, Stat.CombinedMainHandAttackSpeedPlusPct)
                    ?? SupportedMainHandAttackSpeedPct(player, skillId);
                double every = HolySweepHammers.WaveSeconds(hammers.RateSeconds, attackSpeed);
                var times = HolySweepHammers.WaveTimes(every, duration);
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: hammerfall at ({centre.X}, {centre.Y}) "
                    + $"within {sweepRadius} cells for {duration:0.##} s, {times.Count} wave(s) of {hammers.Count} every "
                    + $"{every:0.###} s ({attackSpeed}% attack speed), {radius} cells each, {hammers.More:0.##}x damage");
                // Each wave picks its hammers among the monsters there at that moment (HolySweepHammers.Wave), and they
                // hit HammerfallHitSeconds later where they fell.
                var taken = new Dictionary<uint, int>();
                bool Walkable(int x, int y) => player.Layout.Walkable is not { } floor || floor(x, y) && !player.Barrier.Contains((x, y));
                for (int index = 0; index < times.Count; index++)
                {
                    double at = times[index];
                    if (!await WaitProjectileTime(player, start + at, epoch)) return;
                    List<(uint Id, (int X, int Y) At, int Size)> monsters = [];
                    double now = AreaTime(player);
                    foreach (var (id, m) in player.Area.Monsters)
                        if (m.Hostile && !m.Dead && m.Life > 0 && !m.NonTargetable && m.OwnerId is null)
                            monsters.Add((id, m.Walk.Position(now), Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, -1, 127)));
                    monsters = ClientEntityGrid.Ordered(player, monsters, m => m.Id, m => m.At);
                    var wave = HolySweepHammers.Wave(monsters, taken, centre, sweepRadius, hammers.Count, Walkable,
                        sequence, player.Id, index, repeatsLeft);
                    Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: hammer wave at {at:0.##} s: "
                        + string.Join(", ", wave.Select(h => h.Id is uint id ? $"0x{id:x}" : $"({h.At.X}, {h.At.Y})")));
                    if (!await WaitProjectileTime(player, start + at + HolySweepHammers.HammerfallHitSeconds, epoch)) return;
                    foreach (var (_, point) in wave)
                        await ExecuteAreaSkillHitAsync(new SkillCastContext
                        {
                            Player = player, SkillId = skillId, Gem = gem, From = point, To = point,
                            Immediate = true, Sequence = sequence, Repeat = repeat,
                            UseOverlay = new()
                            {
                                Melee = false, DamageMore = mirage is null ? damageMore * hammers.More : 1, RetainedAttack = mirage, HitAndAilmentMore = hitAndAilmentMore,
                                CriticalRoll = criticalRoll, RadiusOverride = radius, Hammer = hammers, CryExerted = cryExerted,
                            },
                        });
                }
                return;
            }
            foreach (var (at, points) in waves)
            {
                if (!await WaitProjectileTime(player, start + at, epoch)) return;
                foreach (var point in points)
                    await ExecuteAreaSkillHitAsync(new SkillCastContext
                    {
                        Player = player, SkillId = skillId, Gem = gem, From = point, To = point,
                        Immediate = true, Sequence = sequence, Repeat = repeat,
                        UseOverlay = new()
                        {
                            Melee = false, DamageMore = mirage is null ? damageMore * hammers.More : 1, RetainedAttack = mirage, HitAndAilmentMore = hitAndAilmentMore,
                            CriticalRoll = criticalRoll, RadiusOverride = radius, Hammer = hammers, CryExerted = cryExerted,
                        },
                    });
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    public static async Task<bool> WaitProjectileTime(Player player, double until, int epoch)
    {
        while (true)
        {
            if (!player.ProjectileActive(epoch) || player.RageRetired) return false;
            if (!player.Paused && AreaTime(player) >= until) return true;
            await AreaDelay(player, 0.016);
        }
    }

    // A hit on a living monster: life is mutated once in the area's frame, then notifications await outside the lock. False when
    // the monster was dead already or the action was replaced (the hit did not land).
    public static Task<bool> HitMonster(Player player, uint id, SpawnedMonster m,
        int damage, string by, bool log = true, bool melee = false, ushort sequence = 0, int? actionToken = null,
        CooldownUseTicket? cooldownUse = null, Action? accepted = null, Func<int>? damageAtContact = null,
        List<(uint Id, SpawnedMonster M)>? deaths = null) =>
        HitMonsterFromSource(player, id, m, damage, by, playerSource: true, log, melee, sequence, actionToken,
            cooldownUse, accepted, damageAtContact, deaths);

    public static async Task<bool> HitMonsterFromSource(Player player, uint id, SpawnedMonster m,
        int damage, string by, bool playerSource, bool log = true, bool melee = false, ushort sequence = 0, int? actionToken = null,
        CooldownUseTicket? cooldownUse = null, Action? accepted = null, Func<int>? damageAtContact = null,
        List<(uint Id, SpawnedMonster M)>? deaths = null)
    {
        MonsterHit? hit;
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0 || player.Paused) return false;
            if (cooldownUse is not null ? !cooldownUse.Current(player) : actionToken is int token && !PlayerActionCurrent(player, token)) return false;
            if (m.Dead || m.Life == 0 || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)) return false;
            if (melee && !MonsterFlight.IsMeleeReachable(m)) return false;
            if (damageAtContact is not null) damage = damageAtContact();
            hit = HitUnlessBlockedLocked(player, m, damage, playerSource);
            if (hit is { StageStarts: true } staged)
            {
                CommitBossStage(player, id, m, ProjectileWorldTime(player));
                hit = staged with { StageStarts = false };
            }
            if (hit is not null) accepted?.Invoke();
        }
        if (hit is { } applied) await NotifyMonsterHit(player, id, m, applied, damage, by, log, melee, sequence, deaths);
        return hit is not null;
    }

    // The damage a player's outgoing hit deals to its monster: one roll per type, then each type's own base resistance
    // with the hit's penetration subtracted from the capped value (HitMitigation), summed to the total the critical
    // multiplier later applies to. Damage over time has neither here and keeps its own path. Internal for the tests.
    // Without a time the target's chill and shock do not count: a player hit path uses MonsterHitDamage.
    public static int MonsterDamage(SpawnedMonster m, DamagePacket hit, Random random, Penetration.PerType pen) =>
        MonsterTakes(m, hit, random, spell: false, pen);

    // Resolve an already-rolled packet using its single critical draw; target damage taken follows mitigation. Without
    // the target's chill and shock: a player hit path uses MonsterHitDamage.
    public static (int Damage, string? Resistance) MonsterDamage(SpawnedMonster m, DamagePacket rolled,
        bool critical, bool attack, HitResistances.Mods mods, Penetration.PerType pen = default, bool invertElemental = false)
    {
        var (damage, resistance, _, _) = ResolveMonsterHit(m, rolled, critical, attack, double.NaN, mods, pen, invertElemental);
        return (damage, resistance);
    }

    public static (int Damage, string? Resistance) MonsterDamage(SpawnedMonster m, DamagePacket rolled,
        bool critical, bool attack, HitResistances.Mods mods, Penetration.PerType pen, out DamagePacket taken, bool invertElemental = false)
    {
        var (damage, resistance, mitigated, rules) = ResolveMonsterHit(m, rolled, critical, attack, double.NaN, mods, pen, invertElemental);
        taken = MonsterTakenComponents(m, mitigated, spell: !attack, double.NaN, rules);
        return (damage, resistance);
    }

    // A player's hit as MonsterDamage, with the target's damage taken at now (its shock, Glacial Wave's chill) and the
    // resisted packet that AilmentsOnHitLocked needs: every player hit path calls both (surfcaster.md, Hit paths).
    public static (int Damage, string? Resistance, DamagePacket Mitigated) MonsterHitDamage(SpawnedMonster m, DamagePacket rolled,
        bool critical, bool attack, double now, HitResistances.Mods mods, Penetration.PerType pen = default,
        bool invertElemental = false, Random? random = null, bool trapOrMine = false, int additionalTakenPct = 0)
    {
        var (damage, resistance, mitigated, _) = ResolveMonsterHit(m, rolled, critical, attack, now,
            mods, pen, invertElemental, random, trapOrMine, additionalTakenPct);
        return (damage, resistance, mitigated);
    }

    internal readonly record struct SplitWeaponResistance(DamagePacket Main, DamagePacket Off, Penetration.PerType OffPenetration,
        bool MainCritical, bool OffCritical);

    internal static (int Damage, string? Resistance, DamagePacket Mitigated, HitTakenRules Rules) ResolveMonsterHit(
        SpawnedMonster m, DamagePacket rolled, bool critical, bool attack, double now, HitResistances.Mods mods, Penetration.PerType pen = default,
        bool invertElemental = false, Random? random = null, bool trapOrMine = false, int additionalTakenPct = 0,
        int additionalElementalTakenPct = 0, bool? spell = null, int overwhelmPhysicalReduction = 0, bool cannotSuppress = false,
        SplitWeaponResistance? weaponResistance = null, bool? suppressed = null) =>
        ResolveMonsterHitCore(m, rolled, critical, attack, now, mods, pen, invertElemental, random, trapOrMine, additionalTakenPct,
            additionalElementalTakenPct, spell, overwhelmPhysicalReduction, cannotSuppress, weaponResistance, out _, suppressed);

    internal static (int Damage, string? Resistance, DamagePacket Mitigated, HitTakenRules Rules) ResolveMonsterHitWithTaken(
        SpawnedMonster m, DamagePacket rolled, bool critical, bool attack, double now, HitResistances.Mods mods, Penetration.PerType pen,
        bool invertElemental, Random? random, bool trapOrMine, int additionalTakenPct,
        int additionalElementalTakenPct, bool? spell, int overwhelmPhysicalReduction, bool cannotSuppress,
        SplitWeaponResistance? weaponResistance, out DamagePacket taken, bool? suppressed = null) =>
        ResolveMonsterHitCore(m, rolled, critical, attack, now, mods, pen, invertElemental, random, trapOrMine, additionalTakenPct,
            additionalElementalTakenPct, spell, overwhelmPhysicalReduction, cannotSuppress, weaponResistance, out taken, suppressed);

    static (int Damage, string? Resistance, DamagePacket Mitigated, HitTakenRules Rules) ResolveMonsterHitCore(
        SpawnedMonster m, DamagePacket rolled, bool critical, bool attack, double now, HitResistances.Mods mods, Penetration.PerType pen,
        bool invertElemental, Random? random, bool trapOrMine, int additionalTakenPct,
        int additionalElementalTakenPct, bool? spell, int overwhelmPhysicalReduction, bool cannotSuppress,
        SplitWeaponResistance? weaponResistance, out DamagePacket taken, bool? suppressed = null)
    {
        List<string>? described = null;
        mods = MonsterHitResistanceRules(m, now, mods);
        var strike = new HitResistances.Strike(Critical: weaponResistance?.MainCritical ?? critical, Attack: attack);
        var offStrike = new HitResistances.Strike(Critical: weaponResistance?.OffCritical ?? critical, Attack: attack);
        rolled = PlayerDamageTaken.ShiftMonsterHit(m.Effects, rolled);
        if (weaponResistance is { } unshifted)
            weaponResistance = unshifted with
            {
                Main = PlayerDamageTaken.ShiftMonsterHit(m.Effects, unshifted.Main),
                Off = PlayerDamageTaken.ShiftMonsterHit(m.Effects, unshifted.Off),
            };
        var elemental = ReadElementalHitResistances(m, rolled, now, pen, strike, mods);
        var offElemental = weaponResistance is { } weapons
            ? ReadElementalHitResistances(m, rolled, now, weapons.OffPenetration, offStrike, mods)
            : null;

        var effects = m.Effects;
        Span<DamageRange> mitigatedRanges = stackalloc DamageRange[5];
        for (int i = 0; i < mitigatedRanges.Length; i++)
        {
            var type = (DamageType)i;
            var range = rolled[type];
            if (range.IsZero) { mitigatedRanges[i] = range; continue; }
            if (effects.IsImmuneTo(type) || AvoidsMonsterDamageType(m, random)) { mitigatedRanges[i] = default; continue; }
            if (type != DamageType.Physical && weaponResistance is { } split && !split.Off[type].IsZero)
            {
                double off = split.Off[type].Max;
                double main = split.Main[type].Max;
                double offFactor = MonsterResistanceFactor(m, type, split.OffPenetration, now, offStrike, mods,
                    offElemental, invertElemental, ref described);
                if (main <= 0) { mitigatedRanges[i] = range.Scale(offFactor); continue; }
                double mainFactor = MonsterResistanceFactor(m, type, pen, now, strike, mods, elemental,
                    invertElemental, ref described);
                // The combined hit's damage modifiers scale each damage type's two weapon contributions.
                mitigatedRanges[i] = range.Scale((main * mainFactor + off * offFactor) / (main + off));
                continue;
            }
            mitigatedRanges[i] = range.Scale(MonsterResistanceFactor(m, type, pen, now, strike, mods, elemental,
                invertElemental, ref described));
        }
        var pendingChaos = rolled.PendingChaosGain;
        var pendingChaosChanged = default(DamageRange);
        if (!pendingChaos.IsZero && !(effects.IsImmuneTo(DamageType.Chaos) || AvoidsMonsterDamageType(m, random)))
        {
            if (weaponResistance is { } pendingSplit && !pendingSplit.Off[DamageType.Chaos].IsZero)
            {
                double off = pendingSplit.Off[DamageType.Chaos].Max;
                double main = pendingSplit.Main[DamageType.Chaos].Max;
                double offFactor = MonsterResistanceFactor(m, DamageType.Chaos, pendingSplit.OffPenetration, now,
                    offStrike, mods, offElemental, invertElemental, ref described);
                pendingChaosChanged = main <= 0 ? pendingChaos.Scale(offFactor)
                    : pendingChaos.Scale((main * MonsterResistanceFactor(m, DamageType.Chaos, pen, now, strike, mods,
                        elemental, invertElemental, ref described) + off * offFactor) / (main + off));
            }
            else
                pendingChaosChanged = pendingChaos.Scale(MonsterResistanceFactor(m, DamageType.Chaos, pen, now, strike,
                    mods, elemental, invertElemental, ref described));
        }
        var mitigated = rolled.SelectRanges(mitigatedRanges, pendingChaosChanged);
        mitigated = ApplyMonsterElementalArmour(m, mitigated, now);
        int ignorePhysicalChance = ActorScale.Saturate((long)mods.IgnorePhysicalReductionChance
            + (attack ? mods.TincturedWeaponIgnorePhysicalReductionChance : 0));
        bool ignorePhys = mods.IgnorePhysicalReduction || (rolled[DamageType.Physical].Max > 0
            && GameServer.Core.World.RandomRolls.Chance(ignorePhysicalChance, 100, random ?? Random.Shared));
        int takenPct = additionalTakenPct + (trapOrMine ? BearTrapDamageTaken(m, now) : 0);
        bool isSpell = spell ?? !attack;
        bool secondary = !attack && !isSpell;
        var (damage, takenPacket) = MonsterTakesMitigatedCoreWithTaken(m, mitigated, spell: isSpell, now, takenPct, ignorePhys, random,
            additionalElementalTakenPct, overwhelmPhysicalReduction: overwhelmPhysicalReduction, cannotSuppress: cannotSuppress,
            suppressed: suppressed, secondary: secondary);
        taken = takenPacket;
        return (damage,
            described is { Count: > 0 } ? string.Join(", ", described) : null, mitigated,
            new(takenPct, additionalElementalTakenPct, ignorePhys, overwhelmPhysicalReduction, secondary));
    }

    static int MonsterElementalArmourShare(SpawnedMonster m, DamageType type, double now)
    {
        if (!DamageTypes.IsElemental(type)) return 0;
        var effects = m.Effects;
        if (effects[Stat.KeystonePrismaticBulwark] != 0
            || type == DamageType.Lightning && effects[Stat.BaseArmourAppliesToLightningDamage] != 0) return 100;
        long share = effects[Stat.ArmourPctAppliesToFireColdLightningDamage];
        if (now - m.LastBlockedAt is >= 0 and <= 4)
            share += effects[Stat.ArmourPctAppliesToFireColdLightningDamageIfHaveBlockedRecently];
        if (type == DamageType.Lightning) share += effects[Stat.BaseArmourPctAppliesToLightningDamage];
        return (int)Math.Clamp(share, 0, 100);
    }

    static DamagePacket ApplyMonsterElementalArmour(SpawnedMonster m, DamagePacket mitigated, double now)
    {
        if (!mitigated.Components.Any(component => DamageTypes.IsElemental(component.Type)
            && component.Range.Min > 0 && MonsterElementalArmourShare(m, component.Type, now) > 0)) return mitigated;
        int armour = MonsterArmourAt(m, Monsters.BaseArmour(m.Variety, m.Level) ?? 0, now);
        if (armour <= 0) return mitigated;
        return mitigated.Select((type, range) =>
        {
            if (!DamageTypes.IsElemental(type) || range.Min <= 0) return range;
            int share = MonsterElementalArmourShare(m, type, now);
            if (share <= 0) return range;
            int scaled = (int)Math.Min(int.MaxValue, Math.Round((double)armour * share / 100d));
            int damageForArmour = (int)Math.Clamp(Math.Round(range.Min), 1, int.MaxValue);
            int reduction = DamageModel.ArmourReduction(scaled, damageForArmour);
            return reduction > 0 ? range.Scale(1 - reduction / 100d) : range;
        });
    }

    static double MonsterResistanceFactor(SpawnedMonster m, DamageType type, Penetration.PerType penetration,
        double now, HitResistances.Strike contact, HitResistances.Mods mods, ElementalHitResistanceSample? sample,
        bool invertElemental, ref List<string>? described)
    {
        var (resistanceType, value) = ElementalHitResistance(m, type, penetration, now, contact, mods, sample);
        if (type == DamageType.Chaos
            && mods.ChaosSelection != HitResistances.ResistanceSelection.Default)
        {
            bool highest = mods.ChaosSelection == HitResistances.ResistanceSelection.Highest;
            int selected = DamageModel.Capped(value.Value, value.Maximum);
            foreach (var alternative in DamageTypes.ConversionOrder)
            {
                if (!DamageTypes.IsElemental(alternative)) continue;
                var candidate = MonsterHitResistance(m, alternative, penetration, now);
                int resistance = DamageModel.Capped(candidate.Value, candidate.Maximum);
                if (highest ? resistance <= selected : resistance >= selected) continue;
                selected = resistance;
                resistanceType = alternative;
                value = candidate;
            }
        }
        if (HitResistances.Describe(resistanceType, value, contact, mods) is { } note) (described ??= []).Add(note);
        double effective = HitResistances.FinalValue(resistanceType, value, contact, mods, invertElemental);
        return Math.Max(0, 1 - effective / 100);
    }

    public static HitResistances.Mods HitResistMods(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? skill = null) => HitResistMods(player, skill, null);

    public static HitResistances.Mods HitResistMods(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? skill, IReadOnlyDictionary<uint, int>? weaponLocal)
    {
        var a = HitResistances.Mods.From(player, Stats.Key);
        var b = skill is null ? default : HitResistances.Mods.From(skill, Stats.Key);
        bool ignoreResistances = Has(Stat.HitsIgnoreAllEnemyMonsterResistances);
        return new(a.CriticalIgnoreElemental | b.CriticalIgnoreElemental,
            a.AttackCriticalIgnoreElemental | b.AttackCriticalIgnoreElemental,
            a.NonCriticalPenetration + b.NonCriticalPenetration, a.CannotPenetrateOrIgnore | b.CannotPenetrateOrIgnore,
            UnconditionalIgnoreElemental: ignoreResistances,
            IgnoreFire: Has(Stat.VirtualHitsIgnoreEnemyFireResistance),
            IgnoreLightning: Has(Stat.VirtualHitsIgnoreEnemyLightningResistance),
            IgnoreChaos: ignoreResistances || Has(Stat.VirtualHitsIgnoreEnemyChaosResistance),
            IgnorePhysicalReduction: Has(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction),
            IgnorePhysicalReductionChance: ActorScale.Saturate((long)Value(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance)
                + (weaponLocal?.GetValueOrDefault(Stat.LocalHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance) ?? 0)))
        {
            IgnoreCold = Has(Stat.VirtualHitsIgnoreEnemyColdResistance),
            InvertChaosOnAttack = weaponLocal?.GetValueOrDefault(Stat.LocalTreatTreatEnemyChaosResistancesAsNegatedOnHit) > 0,
            ElementalUsesLowestResistance = Has(Stat.ElementalDamageResistedByLowestElementalResistance),
            ChaosSelection = Has(Stat.ChaosDamageResistedByHighestResistance) ? HitResistances.ResistanceSelection.Highest
                : Has(Stat.ChaosDamageResistedByLowestResistance) ? HitResistances.ResistanceSelection.Lowest
                : HitResistances.ResistanceSelection.Default,
            TincturedWeaponIgnorePhysicalReductionChance = Has(Stat.TinctureApplied)
                ? Value(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChanceWithTincturedWeapons) : 0,
            CriticalPenetration = Value(Stat.CriticalStrikesPenetratesPctElementalResistancesWhileAffectedByZealotry),
        };

        bool Has(uint name) => name is var key
            && (player.GetValueOrDefault(key) != 0 || (skill?.GetValueOrDefault(key) ?? 0) != 0);
        int Value(uint key) => ActorScale.Saturate((long)player.GetValueOrDefault(key) + (skill?.GetValueOrDefault(key) ?? 0));
    }

    // The short state mutation is shared with projectile impact; no awaits in the area's frame. A minion's hit (allyAt: where
    // it hits from) is not the player's hit for his hit-recently.
    public static MonsterHit? ApplyMonsterHitLocked(Player player, SpawnedMonster m, int damage,
        bool? rampageSource = null, IReadOnlyDictionary<uint, int>? playerStats = null, (int X, int Y)? allyAt = null,
        Cull cull = default) =>
        ApplyMonsterHitLocked(player, m, damage, rampageSource, playerStats, allyAt, cull, null);

    static MonsterHit? ApplyTypedMonsterHitLocked(Player player, SpawnedMonster m, int damage, int chaosDamage,
        (int X, int Y)? allyAt = null, IReadOnlyDictionary<uint, int>? playerStats = null, Cull cull = default, bool critical = false,
        Action? onAccepted = null, DamagePacket? breakdown = null, int impaleBonus = 0, bool reflected = false,
        DamageType? singleType = null, DamageType? damageOverTimeType = null, ImpaleContact? impale = null) =>
        ApplyMonsterHitCoreLocked(player, m, damage, null, playerStats, allyAt, cull, null, chaosDamage,
            critical: critical, onAccepted: onAccepted, breakdown: breakdown, impaleBonus: impaleBonus,
            reflected: reflected, singleType: singleType, damageOverTimeType: damageOverTimeType, impale: impale);

    static MonsterHit? ApplyMonsterIndirectDamageLocked(Player player, SpawnedMonster monster, int damage,
        int chaosDamage = 0, (int X, int Y)? allyAt = null, IReadOnlyDictionary<uint, int>? playerStats = null,
        DamagePacket? breakdown = null, bool reflected = false, DamageType? singleType = null,
        DamageType? damageOverTimeType = null) =>
        ApplyMonsterHitCoreLocked(player, monster, damage, null, playerStats, allyAt, default, null, chaosDamage,
            hitContact: false, breakdown: breakdown, reflected: reflected, singleType: singleType,
            damageOverTimeType: damageOverTimeType);

    // The area-hit caller passes the attack's cached snapshot as `cullPlayer` for every victim: Rampage's `player` is
    // rebuilt only for the first target, so the two contexts must stay separate. This is an overload rather than an
    // extra optional parameter so the seven-argument entry point keeps its reflection-visible signature.
    public static MonsterHit? ApplyMonsterHitLocked(Player player, SpawnedMonster m, int damage,
        bool? rampageSource, IReadOnlyDictionary<uint, int>? playerStats, (int X, int Y)? allyAt,
        Cull cull, IReadOnlyDictionary<uint, int>? cullPlayer) =>
        ApplyMonsterHitLocked(player, m, damage, rampageSource, playerStats, allyAt, cull, cullPlayer, chaosDamage: 0);

    public static MonsterHit? ApplyMonsterHitLocked(Player player, SpawnedMonster m, int damage,
        bool? rampageSource, IReadOnlyDictionary<uint, int>? playerStats, (int X, int Y)? allyAt,
        Cull cull, IReadOnlyDictionary<uint, int>? cullPlayer, int chaosDamage) =>
        ApplyMonsterHitCoreLocked(player, m, damage, rampageSource, playerStats, allyAt, cull, cullPlayer, chaosDamage);

    static bool AvoidsMonsterDamageType(SpawnedMonster monster, Random? random) =>
        monster.PerTypeHitAvoidancePct > 0
        && RandomRolls.Chance(monster.PerTypeHitAvoidancePct, 100, random ?? Random.Shared);

    static bool AvoidsMonsterHit(SpawnedMonster monster) =>
        monster.Effects.AvoidDamagePct - (long)monster.PerTypeHitAvoidancePct is > 0 and var chance
        && RandomRolls.Chance((int)Math.Min(chance, 100), 100, Random.Shared);

    const string OwnedEnemyHitRecently = "owned_enemy_hit";

    static uint CaptureMonsterShieldForHitLocked(GameArea area, SpawnedMonster m) =>
        HasAreaMonsterEs(area) ? MonsterEnergyShieldOf(m).Current : 0u;

    static uint CaptureMonsterShieldForDotLocked(GameArea area, SpawnedMonster m) =>
        GameEvents.MonsterDamageOverTime.Any && HasAreaMonsterEs(area) ? MonsterEnergyShieldOf(m).Current : 0u;

    static (int Physical, int Fire, int Cold, int Lightning, int Chaos) MonsterHitDamageByType(
        SpawnedMonster m, int damage, int impaleBonus, int chaosDamage, DamagePacket? breakdown, DamageType? singleType)
    {
        int phys = 0, fire = 0, cold = 0, lightning = 0, chaos = 0;
        int clampedDamage = Math.Max(0, damage);
        int extraPhys = Math.Clamp(impaleBonus, 0, clampedDamage);
        int baseDamage = clampedDamage - extraPhys;
        if (singleType is { } only)
        {
            switch (only)
            {
                case DamageType.Physical: phys = baseDamage; break;
                case DamageType.Fire: fire = baseDamage; break;
                case DamageType.Cold: cold = baseDamage; break;
                case DamageType.Lightning: lightning = baseDamage; break;
                case DamageType.Chaos: chaos = baseDamage; break;
            }
        }
        else if (breakdown is not null)
        {
            chaos = Math.Clamp(chaosDamage, 0, baseDamage);
            int nonChaos = baseDamage - chaos;
            if (nonChaos > 0)
            {
                double wPhys = m.Effects[Stat.PhysicalImmunity] != 0 ? 0 : Math.Max(0, breakdown[DamageType.Physical].Min);
                double wFire = Math.Max(0, breakdown[DamageType.Fire].Min);
                double wCold = Math.Max(0, breakdown[DamageType.Cold].Min);
                double wLight = Math.Max(0, breakdown[DamageType.Lightning].Min);
                double total = wPhys + wFire + wCold + wLight;
                if (total > 0)
                {
                    double acc = wPhys;
                    int p1 = (int)Math.Round(nonChaos * (acc / total));
                    acc += wFire;
                    int p2 = (int)Math.Round(nonChaos * (acc / total));
                    acc += wCold;
                    int p3 = wLight == 0 ? nonChaos : (int)Math.Round(nonChaos * (acc / total));
                    phys = p1;
                    fire = p2 - p1;
                    cold = p3 - p2;
                    lightning = nonChaos - p3;
                }
            }
        }
        else
        {
            chaos = Math.Clamp(chaosDamage, 0, baseDamage);
            phys = Math.Max(0, baseDamage - chaos);
        }
        phys += extraPhys;
        return (phys, fire, cold, lightning, chaos);
    }

    static double AbsorbedHitRatio(int before, int after) =>
        before > 0 && after != before ? (double)after / before : 1;

    static int ScaleAbsorbedDamage(int value, double ratio, int cap) =>
        Math.Min(Math.Max(0, cap), (int)Math.Round(value * ratio));

    static void ReportMonsterHitLocked(Player player, uint targetId, SpawnedMonster m, int damage, int impaleBonus,
        int chaosDamage, uint lifeBefore, uint shieldBefore, bool critical, bool directPlayerHit, bool reflected,
        double now, DamagePacket? breakdown = null, DamageType? singleType = null, DamageSource? source = null)
    {
        if (damage > 0 && !reflected && m.Hostile && m.Mods.Effects[Stat.UniqueGainOnslaughtWhenHitDurationMs] is int ms and > 0)
            GrantEnemyBuff(player.Area, targetId, m, EnemyOnslaughtRow, ms / 1000d);
        if (!GameEvents.MonsterHitDealt.Any) return;
        int lifeLost = (int)Math.Min(int.MaxValue, Math.Max(0L, (long)lifeBefore - m.Life));
        int shieldLost = shieldBefore > 0
            ? (int)Math.Min(int.MaxValue, Math.Max(0L, (long)shieldBefore - MonsterEnergyShieldOf(m).Current))
            : 0;
        if (damage <= 0 && lifeLost == 0 && shieldLost == 0) return;

        var (phys, fire, cold, lightning, chaos) = MonsterHitDamageByType(
            m, damage, impaleBonus, chaosDamage, breakdown, singleType);

        GameEvents.RunMonsterHitDealt(new MonsterHitDealt(
            player, targetId, m, damage, lifeLost, shieldLost,
            phys, fire, cold, lightning, chaos,
            critical, directPlayerHit, lifeBefore > 0 && m.Life == 0, reflected, now)
        {
            // A hit the player didn't deal directly comes from a device or a minion: the ambient scope's kind when it
            // names one (a trap, mine, totem or minion scope), else unknown (the skill of the scope kept): never
            // guessed as a minion.
            Source = ResolveDamageSource(source ?? (directPlayerHit || reflected ? null
                    : DamageSourceScope.Current is { Kind: "trap" or "mine" or "totem" or "minion" } device ? device
                    : new DamageSource("unknown", DamageSourceScope.Current?.Skill)),
                reflected ? "reflect" : null),
        });
    }

    // The source a report carries: the caller's, else the ambient one (DamageSourceScope), else unknown. Work no scope
    // covers (an aura's tick, a deferred callback) is not guessed from the player's last cast.
    static DamageSource ResolveDamageSource(DamageSource? source, string? kind = null)
    {
        if (source is { } given) return given;
        var ambient = DamageSourceScope.Current;
        if (kind is not null) return new DamageSource(kind, ambient?.Skill);
        return ambient ?? DamageSource.Unknown;
    }

    static void ReportMonsterDotLocked(Player player, uint targetId, SpawnedMonster m, DamageType type,
        int damage, uint lifeBefore, uint shieldBefore, double now, DamageSource? source = null)
    {
        StoreBrineRotLocked(m, damage);
        if (!GameEvents.MonsterDamageOverTime.Any) return;
        int lifeLost = (int)Math.Min(int.MaxValue, Math.Max(0L, (long)lifeBefore - m.Life));
        int shieldLost = shieldBefore > 0
            ? (int)Math.Min(int.MaxValue, Math.Max(0L, (long)shieldBefore - MonsterEnergyShieldOf(m).Current))
            : 0;
        if (damage <= 0 && lifeLost == 0 && shieldLost == 0) return;
        GameEvents.RunMonsterDamageOverTime(new MonsterDamageOverTime(
            player, targetId, m, type, damage, lifeLost, shieldLost, lifeBefore > 0 && m.Life == 0, now)
        {
            Source = ResolveDamageSource(source, "dot"),
        });
    }

    // One tick dealt by several applications (strongest ignite, every poison stack): one report per damage type and per
    // owner and skill, so the reports sum to the tick and to its actual life and shield change. A tick that is partly
    // taken as chaos (an ignite's "taken as chaos" share, chaosDamage) is reported per type: the chaos that bypasses
    // energy shield (chaosBypassPct of it) is charged to life, the rest of the tick to the shield first, as applied.
    // Each part goes to its own owner while that player is still in the runner's instance (DotOwner), else to the
    // player credited with the tick (the lethal owner, else the runner); the killing blow is on exactly one report, the
    // credited player's last when it has one.
    static void ReportMonsterDotPartsLocked(Player player, uint targetId, SpawnedMonster m, DamageType type,
        int damage, uint lifeBefore, uint shieldBefore, double now, string kind,
        List<(Player? Owner, string? Skill, int Damage)> parts, int chaosDamage = 0, int chaosBypassPct = 100)
    {
        StoreBrineRotLocked(m, damage);
        if (!GameEvents.MonsterDamageOverTime.Any) return;
        int lifeLost = (int)Math.Min(int.MaxValue, Math.Max(0L, (long)lifeBefore - m.Life));
        int shieldLost = shieldBefore > 0
            ? (int)Math.Min(int.MaxValue, Math.Max(0L, (long)shieldBefore - MonsterEnergyShieldOf(m).Current))
            : 0;
        if (damage <= 0 && lifeLost == 0 && shieldLost == 0) return;
        bool killed = lifeBefore > 0 && m.Life == 0;
        // The tick's types: the set's own and, when a share of it was taken as chaos, chaos apart.
        chaosDamage = type == DamageType.Chaos ? 0 : Math.Clamp(chaosDamage, 0, Math.Max(0, damage));
        Span<(DamageType Type, int Damage, int Life, int Shield)> groups = stackalloc (DamageType, int, int, int)[2];
        int groupCount;
        if (chaosDamage > 0 && chaosDamage < damage)
        {
            int other = damage - chaosDamage;
            // The bypassing chaos went straight to life; the rest of the tick shared the shield, then life.
            int bypass = (int)Math.Min(lifeLost, (long)chaosDamage * Math.Clamp(chaosBypassPct, 0, 100) / 100);
            int restChaos = chaosDamage - bypass, rest = damage - bypass;
            int chaosLife = bypass, chaosShield = 0;
            if (restChaos > 0 && rest > 0 && chaosBypassPct < 100)
            {
                chaosLife += (int)Math.Round((lifeLost - bypass) * ((double)restChaos / rest));
                chaosShield = (int)Math.Round(shieldLost * ((double)restChaos / rest));
            }
            groups[0] = (type, other, lifeLost - chaosLife, shieldLost - chaosShield);
            groups[1] = (DamageType.Chaos, chaosDamage, chaosLife, chaosShield);
            groupCount = 2;
        }
        else
        {
            groups[0] = (chaosDamage > 0 ? DamageType.Chaos : type, damage, lifeLost, shieldLost);
            groupCount = 1;
        }
        long sum = 0;
        foreach (var part in parts) if (part.Damage > 0) sum += part.Damage;
        var events = new List<MonsterDamageOverTime>(Math.Max(1, parts.Count) * groupCount);
        int lethal = -1;
        for (int g = 0; g < groupCount; g++)
        {
            var (groupType, groupDamage, groupLife, groupShield) = groups[g];
            if (parts.Count == 0 || sum <= 0)
            {
                if (killed) lethal = events.Count;
                events.Add(new MonsterDamageOverTime(player, targetId, m, groupType, groupDamage, groupLife,
                    groupShield, false, now)
                    { Source = new DamageSource(kind) });
                continue;
            }
            long acc = 0;
            int prevDamage = 0, prevLife = 0, prevShield = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Damage <= 0) continue;
                acc += parts[i].Damage;
                bool last = acc >= sum;
                double through = (double)acc / sum;
                int nextDamage = last ? groupDamage : (int)Math.Round(groupDamage * through);
                int nextLife = last ? groupLife : (int)Math.Round(groupLife * through);
                int nextShield = last ? groupShield : (int)Math.Round(groupShield * through);
                var owner = parts[i].Owner is { } own ? DotOwner(player, own) ?? player : player;
                if (killed && (lethal < 0 || ReferenceEquals(owner, player))) lethal = events.Count;
                events.Add(new MonsterDamageOverTime(owner, targetId, m, groupType, nextDamage - prevDamage,
                    nextLife - prevLife, nextShield - prevShield, false, now)
                    { Source = new DamageSource(kind, parts[i].Skill) });
                (prevDamage, prevLife, prevShield) = (nextDamage, nextLife, nextShield);
            }
        }
        if (lethal >= 0) events[lethal] = events[lethal] with { KillingBlow = true };
        foreach (var e in events) GameEvents.RunMonsterDamageOverTime(e);
    }

    static readonly RuleTable<GameArea, List<uint>> BindingRelics = new();

    static int BindingRelicDamage(Player player, double at)
    {
        if (!BindingRelics.TryGetValue(player.Area, out var ids)) return 0;
        var here = player.Walk.Position(at);
        bool affected = false;
        for (int i = ids.Count - 1; i >= 0; i--)
        {
            if (!player.Area.Monsters.TryGetValue(ids[i], out var relic)
                || relic is not { Dead: false, Life: > 0, Hostile: true, Variety.Row: 2675 })
            {
                ids.RemoveAt(i);
                continue;
            }
            var pos = relic.Walk.Position(at);
            double dx = pos.X - here.X, dy = pos.Y - here.Y;
            if (dx * dx + dy * dy <= 24 * 24) affected = true;
        }
        return affected ? (int)(player.PlayerMaxLife / 5) : 0;
    }

    static MonsterHit? ApplyMonsterHitCoreLocked(Player player, SpawnedMonster m, int damage,
        bool? rampageSource, IReadOnlyDictionary<uint, int>? playerStats, (int X, int Y)? allyAt,
        Cull cull, IReadOnlyDictionary<uint, int>? cullPlayer, int chaosDamage, ImpaleContact? impale = null, bool hitAvoidanceResolved = false,
        bool bypassesShell = false, bool ignoresProximityShield = false, bool? ownHit = null, bool hitContact = true,
        Player? reapHitOwner = null, bool critical = false, Action? onAccepted = null,
        DamagePacket? breakdown = null, int impaleBonus = 0, bool reflected = false,
        DamageType? singleType = null, DamageType? damageOverTimeType = null, bool playerSource = true,
        SweepHitCoreFast? fast = null, (int X, int Y)? partOrigin = null, bool byTotem = false)
    {
        if (m.Dead || m.Life == 0 || m.NonTargetable || (m.EntranceGrace && BanditChoices.IsProtectedLeader(player, m))) return null;
        // The Divine shrine's aura: a monster wearing base_cannot_be_damaged (MonsterAuraEffect puts it in the monster's
        // EncounterStats, whether it was there when the shrine spawned or walked in later) takes no hit at all, so every
        // path through this funnel leaves its life alone.
        double hitNow = ProjectileWorldTime(player);
        if (m.Effects.BaseCannotBeDamaged
            || (fast is null ? MapPlayerRadiusBlocksDamage(player, m, hitNow)
                : fast.MapRadiusBlock && MapPlayerRadiusBlocksDamage(player, m, hitNow))) return null;
        bool dot = damageOverTimeType is not null;
        // A closed door between the player and the monster stops the player's own hits, whatever the skill (a minion's hit
        // comes from its own place, allyAt). Damage over time already running and reflected damage go on.
        if (!dot && !reflected && playerSource && allyAt is null && player.SightBarrier.Count > 0)
        {
            double doorNow = ProjectileWorldTime(player);
            if (DoorSides.Separated(player, player.Walk.Position(doorNow), m.Walk.Position(doorNow))) return null;
        }
        // A proximity shield rejects hits outside the ring. Whole-hit avoidance is separate from type avoidance.
        // Damage over time bypasses hit-only guards (proximity shield, hit avoidance, Somatic Shell, monster Ward).
        if (!dot && !ignoresProximityShield && (MapEssences.ProximityShieldBlocksLocked(player, m, allyAt)
            || MonsterProximityShieldBlocksLocked(player, m, allyAt, hitContact))) return null;
        if (!dot && !hitAvoidanceResolved && damage > 0 && AvoidsMonsterHit(m)) return null;
        onAccepted?.Invoke();
        if (!dot && !reflected && hitContact && damage >= 0 && m.Hostile && !m.Invulnerable && (ownHit ?? (allyAt is null)))
        {
            if (m.Effects.MaxFireThorns > 0 || MonsterSkills.AnyBuffs)
                QueueMonsterThornsLocked(player, m, AreaTime(player));
            if (m.Effects.CorruptBloodOnHitPower > 0 && m.Effects.CorruptBloodOnHitDurationMs > 0 && m.Variety is not null)
                ApplyCorruptingRetaliationLocked(player, m, hitNow);
        }
        double partyScale = playerSource && m.Hostile && !reflected ? PartyOutgoingDamageFactor(player) : 1;
        if (partyScale < 1)
        {
            damage = (int)Math.Round(damage * partyScale);
            chaosDamage = (int)Math.Round(chaosDamage * partyScale);
            impaleBonus = (int)Math.Round(impaleBonus * partyScale);
            breakdown = breakdown?.Scale(partyScale);
            if (impale is { } unscaled) impale = unscaled with { Physical = unscaled.Physical * partyScale };
        }
        int totalImpaleBonus = impaleBonus;
        if (!dot && impale is { } contact)
        {
            int beforeImpales = m.Impale.Stacks;
            int beforeImpaleDamage = damage;
            var impaleResult = ApplyImpaleContact(m, damage, contact.Physical, contact.At, hitNow, contact.Rules, contact.Random);
            damage = impaleResult.Damage;
            totalImpaleBonus = ActorScale.Saturate((long)totalImpaleBonus + Math.Max(0, damage - beforeImpaleDamage));
            if (impaleResult.Applied || m.Impale.Stacks != beforeImpales) NotifyMonsterImpaleChanged(player, m);
        }
        double armourFactor = hitContact && damageOverTimeType is null
            ? MonsterArcticArmourHit(player.Area, m, damage, hitNow) : 1;
        if (armourFactor != 1)
        {
            damage = (int)(damage * armourFactor);
            chaosDamage = (int)(chaosDamage * armourFactor);
            totalImpaleBonus = (int)(totalImpaleBonus * armourFactor);
            breakdown = breakdown?.Scale(armourFactor);
        }
        if (playerSource && damage > 0 && damageOverTimeType is null)
        {
            int taken = m.Effects.BlightTakenFromPlayerPct;
            if (taken != 0)
            {
                long multiplier = Math.Max(0, 100L + taken);
                damage = ActorScale.Saturate(damage * multiplier / 100);
                chaosDamage = ActorScale.Saturate(chaosDamage * multiplier / 100);
                totalImpaleBonus = ActorScale.Saturate(totalImpaleBonus * multiplier / 100);
                breakdown = breakdown?.Scale(multiplier / 100d);
            }
        }
        if (playerSource && EnemySigils.TryGetValue(player.Area, out var zones))
        {
            int less = 0;
            var attackerAt = allyAt ?? player.Walk.Position(hitNow);
            foreach (var zone in zones)
                if (zone.Full && zone.Source.CanFight(player) && zone.Contains(attackerAt, hitNow))
                    less = Math.Min(less, zone.Stats.GetValueOrDefault(Stat.CircleOfPowerEnemyDamagePlusPctFinalAtMaxStages));
            if (less < 0)
            {
                double scale = Math.Max(0, 1 + less / 100d);
                damage = (int)(damage * scale);
                chaosDamage = (int)(chaosDamage * scale);
                totalImpaleBonus = Math.Min(damage, (int)(totalImpaleBonus * scale));
                breakdown = breakdown?.Scale(scale);
            }
        }
        int initialChaosDamage = chaosDamage;
        var hitArea = player.Area;
        uint shieldBefore = dot
            ? CaptureMonsterShieldForDotLocked(hitArea, m)
            : CaptureMonsterShieldForHitLocked(hitArea, m);
        // Non-DOT indirect hits (impale, Call of Steel, reflected guards, secondary explosions) are hits for Aegis absorption too.
        int beforeAegis = damage;
        int afterAegis = damageOverTimeType is null
            ? AbsorbMonsterAegisLocked(hitArea, m, damage, totalImpaleBonus, chaosDamage, breakdown, singleType, hitNow)
            : damage;
        if (!dot && afterAegis != beforeAegis && beforeAegis > 0)
        {
            double ratio = AbsorbedHitRatio(beforeAegis, afterAegis);
            damage = afterAegis;
            totalImpaleBonus = ScaleAbsorbedDamage(totalImpaleBonus, ratio, damage);
            chaosDamage = ScaleAbsorbedDamage(chaosDamage, ratio, damage);
            initialChaosDamage = Math.Min(damage, chaosDamage);
            breakdown = breakdown?.Scale(ratio);
        }
        int beforeFrost = afterAegis;
        int afterFrostShield = !dot && (hitContact || reflected)
            ? AbsorbMercenaryFrostShieldLocked(player, m, afterAegis, ref chaosDamage, allyAt, hitNow)
            : afterAegis;
        if (!dot && afterFrostShield != beforeFrost && beforeFrost > 0)
        {
            double ratio = AbsorbedHitRatio(beforeFrost, afterFrostShield);
            damage = afterFrostShield;
            totalImpaleBonus = ScaleAbsorbedDamage(totalImpaleBonus, ratio, damage);
            initialChaosDamage = Math.Min(damage, chaosDamage);
            breakdown = breakdown?.Scale(ratio);
        }
        int beforeMolten = afterFrostShield;
        int afterMoltenShell = !dot && (hitContact || reflected)
            ? AbsorbMercenaryMoltenShell(hitArea, m, afterFrostShield, ref chaosDamage, hitNow)
            : afterFrostShield;
        if (!dot && afterMoltenShell != beforeMolten && beforeMolten > 0)
        {
            double ratio = AbsorbedHitRatio(beforeMolten, afterMoltenShell);
            damage = afterMoltenShell;
            totalImpaleBonus = ScaleAbsorbedDamage(totalImpaleBonus, ratio, damage);
            initialChaosDamage = Math.Min(damage, chaosDamage);
            breakdown = breakdown?.Scale(ratio);
        }
        int beforeShell = afterMoltenShell;
        int afterShell = dot ? damage : AbsorbSomaticShell(m, afterMoltenShell, ref chaosDamage, hitNow, bypassesShell);
        if (!dot && afterShell != beforeShell && beforeShell > 0)
        {
            double ratio = AbsorbedHitRatio(beforeShell, afterShell);
            damage = afterShell;
            totalImpaleBonus = ScaleAbsorbedDamage(totalImpaleBonus, ratio, damage);
            initialChaosDamage = Math.Min(damage, chaosDamage);
            breakdown = breakdown?.Scale(ratio);
        }
        int beforeWard = afterShell;
        int afterWard = dot ? afterShell
            : m.Effects.BaseWardPct > 0 || AnyMonsterWardState
                ? AbsorbMonsterWardLocked(hitArea, m, afterShell, ref chaosDamage, hitNow) : afterShell;
        if (!dot) afterWard = ShareHitWithPackMinionsLocked(player, m, afterWard, ref chaosDamage, hitNow, cull,
            byMinion: allyAt is not null || ownHit == false, byTotem: byTotem);
        if (!dot && afterWard != beforeWard && beforeWard > 0)
        {
            double ratio = AbsorbedHitRatio(beforeWard, afterWard);
            damage = afterWard;
            totalImpaleBonus = ScaleAbsorbedDamage(totalImpaleBonus, ratio, damage);
            initialChaosDamage = Math.Min(damage, chaosDamage);
            breakdown = breakdown?.Scale(ratio);
        }
        int beforeEs = afterWard;
        int lifeDamage = AnyMonsterEsState || m.LifeConvertedToShield
            ? AbsorbMonsterEnergyShieldLocked(hitArea, m, afterWard, chaosDamage, AreaTime(player))
            : afterWard;
        if (!dot && lifeDamage != beforeEs && beforeEs > 0)
        {
            double ratio = AbsorbedHitRatio(beforeEs, lifeDamage);
            damage = lifeDamage;
            totalImpaleBonus = ScaleAbsorbedDamage(totalImpaleBonus, ratio, damage);
            initialChaosDamage = ScaleAbsorbedDamage(initialChaosDamage, ratio, damage);
            breakdown = breakdown?.Scale(ratio);
        }
        if (!dot) RecordMonsterPreHitEsLocked(m, shieldBefore, hitNow);
        uint before = m.Life;
        if (!dot && hitContact && playerSource && !reflected && (ownHit ?? (allyAt is null)) && !m.Invulnerable
            && LabyrinthDay.HasAnyTrinket(player.Character.Name) && GameEvents.ConsumeLethalTrinket(player, m))
            lifeDamage = Math.Max(lifeDamage, (int)Math.Min(before, int.MaxValue));
        var hitStats = cullPlayer ?? playerStats;
        if (hitContact && !dot && allyAt is null) SpiderHitRewardsLocked(player, m, hitNow, hitStats);
        if (allyAt is not null || ownHit == false) cull = cull with { Proxy = true };
        var partHit = hitContact && !dot && !reflected && !m.Invulnerable && damage > totalImpaleBonus
            ? CaptureMonsterPartHit(player, m) : null;
        (m.Life, bool starts) = dot
            ? TakeOwnerDamageLocked(player, m, lifeDamage, rampageSource, playerStats)
            : TakeOwnerHitLocked(player, m, lifeDamage, cull, rampageSource, playerStats, cullPlayer);
        if (dot && m.Life == 0) m.Overkill = 0;
        if (!dot && hitContact && damage >= 0)
        {
            if (ownHit ?? (allyAt is null))
            {
                AlchemistChargeOnHitLocked(player, m, hitNow);
                // Both flask charge rolls can share a single source lookup when the hit has no snapshot.
                var flaskStats = hitStats;
                if (allyAt is null && m.Hostile && (fast is null || fast.LifeFlaskChargeOnHit))
                {
                    flaskStats ??= StatSourceValues(player);
                    TryGainLifeFlaskChargesOnEnemyHitLocked(player, hitNow, flaskStats);
                }
                if (fast is null || fast.NonUniqueFlaskChargeOnHit)
                    NonUniqueFlaskChargeOnHitLocked(player, m, flaskStats, hitNow);
                TryRestoreWardOnHitLocked(player, hitNow, hitStats);
                if (allyAt is null && m.Hostile && (fast is null || fast.DivineChargeOnHit))
                    OnUniqueKeystonePlayerHitEnemyLocked(player, m, flaskStats!, hitNow);
                if (allyAt is null && (fast is null || fast.HallowOnHit))
                    ReplicaHallowOnHitLocked(player, m, hitNow, flaskStats);
                if (critical) TriggerConsecrateOnCriticalHitLocked(player, m);
            }
            PenanceMarkOnHitLocked(player, m, hitNow);
        }
        if (!dot && m.Life == 0) m.Overkill = (int)Math.Clamp((long)lifeDamage - before, 0, int.MaxValue);
        if (m.Kit.Count > 0) BossKits.TakeDamage(m, (long)before - m.Life, dot: dot);
        if (partHit is { } capturedPartHit)
            ProcessMonsterPartHitLocked(player, m, capturedPartHit, damage - totalImpaleBonus, m.Walk.Position(hitNow),
                partOrigin ?? allyAt ?? player.Walk.Position(hitNow), hitNow);
        if (!dot) CaptureHitCorpseDestructionLocked(player, m, directPlayerHit: allyAt is null, hitStats);
        if (!dot && m is { Hostile: true, Invulnerable: false, EntranceGrace: false } && (ownHit ?? (allyAt is null)))
        {
            player.RecentEvents.Record(OwnedEnemyHitRecently, hitNow);
            if (hitContact && !player.Reservations.Secondary) TriggerIntuitivePlayerLinkLocked(player, m, hitNow);
        }
        if (!dot && allyAt is null)
        {
            m.PlayerHitAt = hitNow;
            RecordOwnerEnemyHitLocked(player, m, hitNow);
            player.RecentEvents.Record(StatConditions.HitEnemy, m.PlayerHitAt);
            GainConvergenceOnHitLocked(player, m, m.PlayerHitAt, hitStats);
        }
        if (m.Life == 0)
        {
            m.Aggro = false;
            m.Dead = true;
            BeginPortTransition(player, m.ObjectId, m);
            CleanupDeadMonsterLocked(hitArea, m.ObjectId, m, reapHitOwner);
            CollectVaalSoulAtDeathLocked(player, m);
        }
        else if (m.Hostile && !m.NonTargetable)
        {
            if (!dot && (fast is null || fast.MonsterChargeWhenHit)) GainMonsterChargeWhenHitLocked(player, m, hitNow);
            if (m.ReturningHome && m.SpawnAnchor != default
                && Dist(m.Walk.Position(hitNow), m.SpawnAnchor) > 2.0 * Math.Max(40, m.AggroRange))
            {
            }
            else
            {
                bool wasAggro = m.Aggro;
                m.Aggro = true;
                m.ReturningHome = false;
                m.LastTarget = null;
                if (!wasAggro) AlertPackLocked(player, m, m.Walk.Position(hitNow), hitNow);
            }
        }
        if (m.Rarity is MonsterRarity.Rare or MonsterRarity.Unique || m.Life == 0)
            TriggerElementalRelicLocked(player, m, hit: !dot && damage > 0, killed: m.Life == 0, allyAt);
        if (!dot && allyAt is null && damage > 0 && !player.Reservations.Secondary) ReservationHitLocked(player, m);
        if (damageOverTimeType is { } dotType)
            ReportMonsterDotLocked(player, m.ObjectId, m, dotType, damage, before, shieldBefore, hitNow);
        else
            ReportMonsterHitLocked(player, m.ObjectId, m, damage, totalImpaleBonus, initialChaosDamage,
                before, shieldBefore, critical, directPlayerHit: ownHit ?? (allyAt is null), reflected: reflected, hitNow,
                breakdown: breakdown, singleType: singleType);
        return new(m.Life, starts);
    }

    // Keep the signature used by mods built against 0.6.0-beta.
    public static Task NotifyMonsterHit(Player player, uint id, SpawnedMonster m,
        MonsterHit hit, int damage, string by, bool log, bool melee, ushort sequence,
        List<(uint Id, SpawnedMonster M)>? deaths, byte hitCode, StunHit? stun, bool critical, string? impactArt) =>
        NotifyMonsterHit(player, id, m, hit, damage, by, log, melee, sequence, deaths, hitCode, stun, critical, impactArt,
            knockback: null);

    public static Task NotifyMonsterHit(Player player, uint id, SpawnedMonster m,
        MonsterHit hit, int damage, string by, bool log = true, bool melee = false, ushort sequence = 0,
        List<(uint Id, SpawnedMonster M)>? deaths = null, byte hitCode = 0, StunHit? stun = null, bool critical = false, string? impactArt = null,
        SpawnedMonster.NativeKnockback? knockback = null, IReadOnlyDictionary<uint, int>? skillStats = null) =>
        NotifyMonsterHitCore(player, id, m, hit, damage, by, log, melee, sequence, deaths, hitCode, stun,
            critical: critical, impactArt: impactArt, knockback: knockback, skillStats: skillStats);

    /// <summary>Ends a dead magic or rare monster's glow buff (MonsterRarityBuffs). The client kept drawing it on the
    /// corpse, and the area's buffs sent it again to a player who came in later. Unique monsters have no glow buff; an
    /// Astral-touched map boss's buff ends here too (MapAstralTouched.cs). Both kill paths (MonsterKilledBy,
    /// CommitProjectileKill) call it.</summary>
    internal static void ClearCorpseRarityLook(Player player, uint id, SpawnedMonster m) =>
        ClearCorpseRarityLook(player.Area, id, m);

    /// <summary>The same for a body the area cleans up with no player to run it (a deferred suicide blast).</summary>
    internal static void ClearCorpseRarityLook(GameArea area, uint id, SpawnedMonster m)
    {
        if (MonsterRarityBuffs.Row(m.Rarity) is ushort glow) area.Buffs.ClearRow(id, glow);
        ClearAstralTouched(area, id, m);
    }

    static async Task NotifyMonsterHitCore(Player player, uint id, SpawnedMonster m,
        MonsterHit hit, int damage, string by, bool log = true, bool melee = false, ushort sequence = 0,
        List<(uint Id, SpawnedMonster M)>? deaths = null, byte hitCode = 0, StunHit? stun = null, bool critical = false, string? impactArt = null,
        SpawnedMonster.NativeKnockback? knockback = null, IReadOnlyDictionary<uint, int>? skillStats = null,
        byte actionByte = 0, bool impaleReflected = false, bool stunEventsPossible = true, byte skillIndex = 0)
    {
        var (life, stageStarts) = hit;
        if (life == 0)
        {
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
            Note(!log ? null : $"0x01b3 monster 0x{id:x} hide_mini_life_bar = 1, is_dead = 1");
            EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
        }
        var effectiveStun = stun ?? new(damage);
        // The hit result for the client's damage/effect pipeline (0x1af): drives blood, weapon impact audio,
        // native directional TakeHit stun (0x0400 + u34 ms via 0x141e9cda0, avoiding duplicate 0x01d1 spam), and
        // killing-blow audio (0x8000); 0x1b1 stays authoritative on life.
        if (melee)
        {
            var order = HitOrder(player, player.Id);
            double now = AreaTime(player);
            var (px, py) = player.Walk.Position(now);
            var (mx, my) = m.Walk.Position(now);
            byte hitAngle = HitAngle(mx - px, my - py);
            ushort stunMs = RollActionHitRecoveryLocked(player, id, m, effectiveStun, now, AreaRng(player), log, triggerStunEvents: stunEventsPossible);
            await SendFreshWorldRecord(player, player.Id,
                MeleeHitFeedback(player.Id, sequence, id, hitCode, hitAngle, critical, impactArt,
                    order.Key, order.Hit, knockback, actionByte: actionByte, skillIndex: skillIndex, stunMs: stunMs, killingBlow: life == 0),
                !log || !GameServer.Core.Diagnostics.ServerTrace.Hits ? null : $"0x01af player hit on monster 0x{id:x} (skill, sequence 0x{sequence:x4})");
            if (impaleReflected)
                await SendFreshWorldRecord(player, player.Id,
                    SecondaryHitFeedback(player.Id, id, hitAngle, killingBlow: life == 0, order.Key, order.Hit),
                    !log || !GameServer.Core.Diagnostics.ServerTrace.Hits ? null : $"0x01af impale reflected hit on monster 0x{id:x}");
            if (impactArt is not null) await PresentMeleeImpact(player, impactArt, (px, py), (mx, my));
        }
        else if (damage > 0)
        {
            double now = AreaTime(player);
            var (px, py) = player.Walk.Position(now);
            var (mx, my) = m.Walk.Position(now);
            var hitOrder = HitOrder(player, player.Id);
            byte code = HitCodeWithVariation(hitCode, damage, m.MaxLife, critical || life == 0);
            byte baseAngle = HitAngle(mx - px, my - py);
            ushort stunMs = RollActionHitRecoveryLocked(player, id, m, effectiveStun, now, AreaRng(player), log, triggerStunEvents: stunEventsPossible);
            ushort flags = (ushort)(0x4000 | HitTypeFlag(code) | (critical ? 0x0020 : 0)
                | (stunMs > 0 ? InstanceProtocol.ActionHitStun : 0)
                | (life == 0 ? InstanceProtocol.ActionHitKillingBlow : 0));
            byte kind = 0x03, angle = baseAngle;
            ApplyNativeKnockback(knockback, ref flags, ref kind, ref angle, out ushort u3c, out ushort u3e);
            // Even sentinel 0xfffe when stunned avoids 3.29.3c FUN_141e97e20 ES stun suppression ((seq * 0x41a7) & 1).
            ushort hitSeq = sequence == 0 ? (ushort)(stunMs > 0 ? 0xfffe : 0xffff) : sequence;
            await SendFreshWorldRecord(player, player.Id,
                InstanceProtocol.ActionHit(player.Id, hitSeq, id,
                    actionByte: actionByte, skillIndex: skillIndex, flags: flags, kind: kind, code: code, angle: angle, u34: stunMs,
                    u3c: u3c, u3e: u3e, orderKey: hitOrder.Key, checkpoint: hitOrder.Hit),
                !log || !GameServer.Core.Diagnostics.ServerTrace.Hits ? null : $"0x01af spell/area hit on monster 0x{id:x} (sequence 0x{sequence:x4})");
            if (impaleReflected)
                await SendFreshWorldRecord(player, player.Id,
                    SecondaryHitFeedback(player.Id, id, baseAngle, killingBlow: life == 0, hitOrder.Key, hitOrder.Hit),
                    !log || !GameServer.Core.Diagnostics.ServerTrace.Hits ? null : $"0x01af impale reflected hit on monster 0x{id:x}");
        }
        else
        {
            // Non-damaging / scripted stun with no ActionHit: fall back to explicit 0x01d1 TakeHit recovery.
            await SendFlinch(player, id, m, effectiveStun, log);
        }
        if (life == 0 || (log && GameServer.Core.Diagnostics.ServerTrace.Hits))
            Note($"0x01b1 monster 0x{id:x} hit by {by} for {damage}, life {life}/{m.MaxLife}{(life == 0 ? " (dies)" : "")}");
        // One sweep's deaths (loot, experience, quests) wait until every monster of the sweep has its hit (AreaSkillHit).
        if (life == 0) { if (deaths is not null) deaths.Add((id, m)); else await MonsterKilled(player, id, m, skillStats: skillStats); }
        if (stageStarts) _ = RunBossStage(player, id, m);
        if (m.ThresholdReached) await QuestThreshold(player, id, m);
    }

    // The hit reaction: one of the rig's TakeHit clips and its SoundEvent, S→C 0x1b2 kind 0 (see Attack and HitMonster).
    // A killing blow gets none: the client's Life component runs the death instead, and the flinch would only be cut off.
    // The gates (HitReaction) keep it a stun-like reaction rather than a loop; see that class. The monster is checked again
    // inside the send gate: a hit that kills it meanwhile marks it Dead before it sends its own 0x1b1, so the flinch either
    // goes out before the death or not at all.
    public static Task SendFlinch(Player player, uint id,
        SpawnedMonster m, StunHit stun, bool log) => SendMonsterFlinch(player, id, m, stun, log);

    // StunnedNearby: Stun Mastery queued 0x1d1s of nearby monsters on the minion outbox, sent after the player's own.
    public sealed record PlayerRecoveryIntent(int Epoch, int Action, double Until, float Seconds, bool StunnedNearby = false);

    sealed record SpellWindup(int Action, int Recovery, int Epoch, double Until);
    static readonly RuleTable<Player, SpellWindup> SpellWindups = new();
    static readonly RuleTable<Player, SpellWindup> RetaliationWindups = new();

    static bool RetaliationPreventsStun(Player player, double now) =>
        RetaliationWindups.TryGetValue(player, out var windup)
        && now < windup.Until && windup.Action == player.ActionCount
        && windup.Recovery == player.ActionInterruptionGeneration && windup.Epoch == player.ProjectileEpoch;

    sealed record ActiveSkillImmunity(int Action, int Recovery, int Epoch, double Until, double StunUntil, int StunAvoidancePct,
        bool CannotBeInterrupted, bool CannotBeKnockedBack, int Effect = -1);
    static readonly RuleTable<Player, ActiveSkillImmunity> ActiveSkillImmunities = new();

    internal static void RecordActiveSkillImmunity(Player player, int action, IReadOnlyDictionary<uint, int> skillStats,
        double now, double durationSeconds, double? contactSeconds = null, int effect = -1)
    {
        if (durationSeconds <= 0) return;
        bool noStun = skillStats.GetValueOrDefault(Stat.SkillCannotBeStunned) != 0;
        if (!noStun && effect >= 0 && SkillsFor(player).HasType(effect, "Chaos"))
        {
            var cached = player.StatSourcesCache?.Sources;
            if ((cached is null || cached.GetValueOrDefault(Stat.CannotBeStunnedWhileUsingChaosSkill) != 0)
                && CharacterPlayerStats(player).GetValueOrDefault(Stat.CannotBeStunnedWhileUsingChaosSkill) != 0)
                noStun = true;
        }
        bool noStunBeforeContact = !noStun && skillStats.GetValueOrDefault(Stat.SkillCannotBeStunnedBeforeContactPoint) != 0;
        int stunAvoidance = Math.Clamp(skillStats.GetValueOrDefault(Stat.AvoidInterruptionWhileUsingThisSkillPct), 0, 100);
        bool noInterrupt = skillStats.GetValueOrDefault(Stat.SkillCannotBeInterrupted) != 0;
        bool noKnockback = skillStats.GetValueOrDefault(Stat.SkillCannotBeKnockedBack) != 0;
        if (!noStun && !noStunBeforeContact && !noInterrupt && !noKnockback && stunAvoidance == 0) return;
        double stunUntil = noStun ? now + durationSeconds
            : noStunBeforeContact ? now + Math.Max(0, contactSeconds ?? durationSeconds)
            : double.NegativeInfinity;
        ActiveSkillImmunities.AddOrUpdate(player, new(action, player.ActionInterruptionGeneration,
            player.ProjectileEpoch, now + durationSeconds, stunUntil, stunAvoidance, noInterrupt, noKnockback, effect));
    }

    static ActiveSkillImmunity? CurrentActiveSkillImmunity(Player player, double now, bool includeStunAvoidanceRepeats = false) =>
        ActiveSkillImmunities.TryGetValue(player, out var active)
            && active.Action == player.ActionCount
            && active.Recovery == player.ActionInterruptionGeneration && active.Epoch == player.ProjectileEpoch
            && (now < active.Until || includeStunAvoidanceRepeats && active.StunAvoidancePct != 0
                && MeleeRepeatUses.TryGetValue(player, out var use) && player.NextAttackAt == use.End && now < use.End)
            ? active : null;

    static bool PaidChannelHasSkillStat(Player player, uint stat) =>
        player.PaidChannel is { } channel && PaidChannelCurrent(player, channel)
            && SupportedSkill(player, channel.Skill).Stats.GetValueOrDefault(stat) != 0;

    static int ActiveSkillStunAvoidance(Player player, double now)
    {
        if (VaalCycloneHolds(player, now)) return 100;
        var active = CurrentActiveSkillImmunity(player, now, includeStunAvoidanceRepeats: true);
        if (active is not null && now < active.StunUntil) return 100;
        if (ActiveChaosSkillCannotBeStunned(player, now)) return 100;
        if (player.PaidChannel is { } channel && PaidChannelCurrent(player, channel))
        {
            var stats = SupportedSkill(player, channel.Skill).Stats;
            return stats.GetValueOrDefault(Stat.SkillCannotBeStunned) != 0 ? 100
                : Math.Clamp(stats.GetValueOrDefault(Stat.AvoidInterruptionWhileUsingThisSkillPct), 0, 100);
        }
        return active?.StunAvoidancePct ?? 0;
    }

    /// <summary>Whether the skill currently executing prevents or always avoids stuns.</summary>
    public static bool ActiveSkillCannotBeStunned(Player player, double now) => ActiveSkillStunAvoidance(player, now) == 100;

    /// <summary>Whether the player is actively executing a skill that cannot be interrupted
    /// (<c>skill_cannot_be_interrupted</c>).</summary>
    public static bool ActiveSkillCannotBeInterrupted(Player player, double now) =>
        (CurrentActiveSkillImmunity(player, now) is { CannotBeInterrupted: true })
        || PaidChannelHasSkillStat(player, Stat.SkillCannotBeInterrupted);

    /// <summary>Whether the player is actively executing a skill that cannot be knocked back
    /// (<c>skill_cannot_be_knocked_back</c>).</summary>
    public static bool ActiveSkillCannotBeKnockedBack(Player player, double now) =>
        VaalCycloneHolds(player, now) || CurrentActiveSkillImmunity(player, now) is { CannotBeKnockedBack: true }
        || PaidChannelHasSkillStat(player, Stat.SkillCannotBeKnockedBack)
        // ActiveSkills rows 327/328 (Cyclone, Vaal Cyclone) grant cannot_be_knocked_back intrinsically, not via a StatSet.
        || player.PaidChannel is { } moving && PaidChannelCurrent(player, moving) && IsMovingChannel(player, moving.Effect);

    static int ChannelInterruptionAvoidance(Player player, int global)
    {
        if (player.PaidChannel is not { } channel || !PaidChannelCurrent(player, channel)) return global;
        var skill = SupportedSkill(player, channel.Skill);
        return (int)Math.Clamp((long)global + skill.Stats.GetValueOrDefault(Stat.AvoidInterruptionWhileCastingPct), 0, 100);
    }

    static bool InSpellCast(Player player, double now) =>
        player.PaidChannel is { } channel && CastingSpell(player, channel.Effect) && PaidChannelCurrent(player, channel)
        || SpellWindups.TryGetValue(player, out var windup)
            && now < windup.Until && windup.Action == player.ActionCount
            && windup.Recovery == player.ActionInterruptionGeneration && windup.Epoch == player.ProjectileEpoch;

    // Cancellation belongs to the hit boundary; the native animation is a projection of that committed interval.
    static int HitRecoveryStat(IReadOnlyDictionary<uint, int> stats, uint key) =>
        key switch
        {
            Stat.AvoidStunPct => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + stats.GetValueOrDefault(Stat.BaseAvoidStunPct)),
            Stat.BaseAvoidStunPct => 0, // Already included above, even when opposing modifiers cancel.
            _ => stats.GetValueOrDefault(key),
        };

    public static PlayerRecoveryIntent? CommitPlayerHitRecoveryLocked(Player player, int damage, double now) =>
        CommitPlayerHitRecoveryLocked(player, damage, now, attacker: 0);

    static PlayerRecoveryIntent? CommitPlayerHitRecoveryLocked(Player player, int damage, double now, uint attacker,
        bool melee = true, bool attack = true, bool spell = false, bool physicalOnly = true,
        bool? hadShield = null, double stunDurationIncrease = 0)
    {
        if (damage <= 0 || RetaliationPreventsStun(player, now) || KiaraImmunityAt(player, now)) return null;
        var stats = CharacterPlayerStats(player);
        int Get(uint key) => HitRecoveryStat(stats, key);
        void Trace(string reason)
        {
            if (Get(WardBreakEffects.StunRecoverySource) > 0)
                Console.WriteLine($"[gateway] Turtle Shell stun: {reason}");
        }
        // Only grant skill stun immunity while actively executing a skill carrying skill_cannot_be_stunned
        // (e.g. during Dash's 150 ms cast), never permanently just for having the gem socketed.
        int skillAvoidance = ActiveSkillStunAvoidance(player, now);
        if (skillAvoidance == 100)
        { Trace("active skill cannot be stunned"); return null; }
        // A freeze already holds the player, and its action factor would stretch the recovery a hundredfold.
        if (player.ElementalAilments.ActionFactor(now) == 0) { Trace("frozen"); return null; }
        // Soul of the Brine King: cannot be stunned if stunned or blocked a stunning hit in the past 2 seconds.
        if (Get(Stat.CannotBeStunnedIfHaveBeenStunnedOrBlockedStunningHitInPast2Seconds) != 0
            && now - player.LastStunnedOrBlockedStunAt < 2.0)
        { Trace("brine king stun immunity"); return null; }
        if (Get(Stat.CannotBeStunnedWith25Rage) != 0
            && player.Rage.Read(ProjectileWorldTime(player), RageStats.Inputs(player, Get)).Effective >= 25) return null;
        bool hasCurrentEs = (hadShield ?? player.EnergyShield.Current > 0)
            && Get(Stat.KeystoneEldritchBattery) == 0
            && Get(Stat.VirtualEnergyShieldProtectsMana) == 0;
        int extraAvoidStun = Get(Stat.AvoidStunPctFor4SecondsOnKill) is > 0 and var killAvoid
            && player.RecentEvents.Happened(StatConditions.KilledEnemy, now) ? killAvoid : 0;
        var hit = new PlayerHitRecovery.HitContext(Melee: melee, PhysicalShare: physicalOnly ? 1 : 0,
            Attack: attack, Spell: spell, OnlyPhysical: physicalOnly,
            HasCurrentEnergyShield: hasCurrentEs)
        {
            MaximumEnergyShield = player.EnergyShield.Maximum,
            MaximumMana = player.Pools.Mana,
            ExtraAvoidStunPct = ActorScale.Saturate((long)extraAvoidStun
                + SnipeStunAvoidance(player, Get(Stat.AvoidStunPctWhileChannelingSnipe))),
            HitRecently = player.RecentEvents.Happened(StatConditions.BeenHit, now),
        };
        double chance = PlayerHitRecovery.Chance(damage, player.Pools.LifeBasedHitThreshold, Get, hit);
        if (skillAvoidance > 0) chance *= (100 - skillAvoidance) / 100d;
        int ignoreWhileCasting = ChannelInterruptionAvoidance(player, Get(Stat.AvoidInterruptionWhileCastingPct));
        if (chance > 0 && ignoreWhileCasting > 0 && InSpellCast(player, now))
            chance *= (100 - Math.Min(ignoreWhileCasting, 100)) / 100d;
        float seconds = PlayerHitRecovery.Duration(Get, PlayerActionFactor(player), melee, stunDurationIncrease);
        if (seconds <= 0 || AreaRng(player).NextDouble() * 100 >= chance
            || player.Closed || player.PlayerLife == 0 || !player.HitRecovery.Begin(now, seconds))
        { Trace($"not accepted (chance {chance:0.###}%, duration {seconds:0.###} s)"); return null; }
        Trace($"accepted ({seconds:0.###} s, {Get(WardBreakEffects.StunRecoverySource)}% Life over one second)");
        player.LastStunnedOrBlockedStunAt = now;
        player.RecentEvents.Record(StatConditions.BeenStunned, now);
        RecordUniqueTriggerStunnedLocked(player, stats, now);
        WardBreakOnStunLocked(player, now, Get);
        if (Get(Stat.GainAdrenalineForXMsPer100MsStunDurationOnYou) is > 0 and var adrenalinePer100)
            AdrenalineOnStunnedLocked(player, now, seconds, adrenalinePer100);
        bool stunnedNearby = StunNearbyEnemiesWhenStunnedLocked(player, now, Get(Stat.StunNearbyEnemiesWhenStunnedChancePct));
        bool uninterruptible = ActiveSkillCannotBeInterrupted(player, now);
        int action = uninterruptible ? player.ActionCount : BumpPlayerAction(player);
        bool wasCharging = IsShieldChargeActive(player);
        if (!uninterruptible)
        {
            CancelMeleeRepeats(player, now);
            ClearLeapRecovery(player);
            EndShieldChargeIfInterrupted(player);
            SetChannelSkill(player, 0, now); player.NextAttackAt = now;
            // A lockstep client's held channel starts again after the recovery: the server repeats a held key.
            if (player.Connection.LockstepClient) player.LockstepSkill.Interrupt();
            player.LockstepActionBackswingUntil = 0;
            player.LockstepActionBackswingSnapped = false;
            player.LockstepActionScheduledAt = 0;
            // A predictive client stops for the recovery and then goes on with its walk (live 2026-11-01: 30 cells apart when
            // this ended it). A lockstep one ends its walk in the frame the 0x1d1 reaches it (PlayerHitRecoveryRecordLocked).
            if (!player.Connection.LockstepClient)
            {
                if (wasCharging) player.Walk.Cancel(now);
                else player.Walk.Pause(now, seconds);
            }
        }
        RecordIncomingHitTriggers(player, 0, now, stunned: true, attacker: attacker);
        return new(player.ProjectileEpoch, action, player.HitRecovery.Until, seconds, stunnedNearby);
    }

    public static async Task SendPlayerHitRecovery(Player player, PlayerRecoveryIntent recovery)
    {
        await SendWorldRecord(player, player.Id, [], "0x01d1 player TakeHit recovery", atGate: () =>
        {
            return PlayerHitRecoveryRecordLocked(player, recovery, AreaTime(player));
        });
        // Stun Mastery's stuns of nearby enemies queued their 0x1d1s on the minion outbox.
        if (recovery.StunnedNearby && CurrentGameWork) await PublishMinionOutcomes(player);
    }

    // The recovery's 0x1d1, written in its send gate (under conn.Monsters). The client's TakeHit handler (0x141e9c700) ends
    // the player's current action, and on a lockstep client nothing takes the walk up again: it stops after the steps of
    // the frame the message arrives in (the deferred stop of 0x141e38420) and stands, keeping its step's fraction, until
    // its next order (tick trace 2026-11-10: 14 frames, to the held Move that followed the recovery). So the walk ends
    // here, in the frame being sent, not when the hit was committed.
    public static byte[]? PlayerHitRecoveryRecordLocked(Player player, PlayerRecoveryIntent recovery, double now)
    {
        double remaining = recovery.Until - now;
        if (!player.ProjectileActive(recovery.Epoch) || player.PlayerLife == 0 || player.Paused
            || player.ActionCount != recovery.Action || remaining <= 0) return null;
        float seconds = (float)Math.Min(remaining, recovery.Seconds);
        if (player.Connection.LockstepClient)
        {
            EndShieldChargeIfInterrupted(player);
            player.Walk.Cancel(now);
            if (player.Connection.LockstepFrame is { } frame)
                player.LockstepBusyUntil = Math.Max(player.LockstepBusyUntil, LockstepRecoveryEnds(frame, seconds));
        }
        // The stun pins the player where the server has it: GGG sends the resync in the same tick as every stun.
        return [.. InstanceProtocol.ActorAnimation(player.Id, seconds, PlayerHitRecovery.TakeHitAnimation),
            .. ResyncPacketLocked(player, now)];
    }

    public static bool PlayerActionCurrent(Player player, int action)
    {
        return !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0
            && player.ActionCount == action && player.ElementalAilments.ActionFactor(AreaTime(player)) > 0 && !player.HitRecovery.Active(AreaTime(player));
    }

    // leap_slam_cannot_die_during_action (Hillock's and Vagan's leaps): while that action runs, the monster stays at 1 life.
    static bool UndyingDuringActionLocked(SpawnedMonster m, double now)
        => m.UndyingSwing == m.ActionGeneration && m.SwingGeneration == m.ActionGeneration
            && now >= m.SwingOrderedAt && now < m.BusyUntil;

    // A hit's damage off a monster's life (in the area's frame): the new life, and whether the hit starts its boss stage
    // (BossFights; the stage is then taken, so it runs once).
    public static (uint Life, bool StageStarts) TakeDamageLocked(SpawnedMonster m, int damage, GameArea? area = null)
    {
        var (life, starts) = TakeDamageCoreLocked(m, damage, area);
        // A CannotDie monster keeps at least 1 Life, whichever path computed the loss.
        return m.CannotDie && life == 0 ? (1, starts) : (life, starts);
    }

    static (uint Life, bool StageStarts) TakeDamageCoreLocked(SpawnedMonster m, int damage, GameArea? area)
    {
        // While the stage runs the boss cannot die: its life fills up at the end anyway. The humanoid King also waits for
        // the maze/treant phase before the treant form takes over; a burst cannot skip it. Its floor is 50% life (the
        // phase 2 trigger), while the treant's emergence grace refuses all damage. A Mystic Fetish is immune until the
        // King's ritual reaches it.
        if (m.Invulnerable)
        {
            // A Final Gasp ghost hit again: this call did not start its window, so it does not name the killer.
            MapFinalGasp.Settled(m);
            return (m.Life, false);
        }
        // An earlier aura tick cannot keep an ally alive after the totem dies or the ally leaves its range.
        if (m.Life > 0 && damage >= m.Life && area is not null && UndyingTotemProtectsLocked(area, m))
            damage = (int)(m.Life - 1);
        // leap_slam_cannot_die_during_action (Hillock's and Vagan's leaps): held at 1 life while that action runs.
        if (m.Life > 0 && damage >= m.Life && area is not null && UndyingDuringActionLocked(m, area.Time))
            damage = (int)(m.Life - 1);
        if (m.LifePhases is { } phases) return (phases.Damage(m.Life, m.MaxLife, damage), false);
        if (m.StageRunning || m.KingPhaseLocked)
            return ((uint)Math.Max(m.KingPhaseLocked ? (long)m.MaxLife * 50 / 100 : 1,
                (long)m.Life - damage), false);
        // A quest threshold (Kitava): the hit that reaches it leaves the monster alive; it never dies.
        if (m.Threshold is { } threshold)
        {
            long floor = Math.Min(m.Life, Math.Max(1, (long)m.MaxLife * threshold.LifePct / 100));
            long left = Math.Max(floor, (long)m.Life - damage);
            if (left * 100 <= (long)m.MaxLife * threshold.LifePct) { m.ThresholdReached = true; m.PresentationChanged?.Invoke(); }
            return ((uint)left, false);
        }
        // A one-shot lethal hook (Final Gasp): the first lethal hit leaves 1 life and hands the death to its owner. A
        // CannotDie monster's hit is not lethal (it stays at 1 below), so the hook stays armed for a later real one.
        if (m.OnFirstLethal is { } firstLethal && m.Life > 0 && damage >= m.Life && !m.CannotDie)
        {
            m.OnFirstLethal = null;
            m.Life = 1;
            firstLethal(m);
            return (1, false);
        }
        // Encounter-owned non-lethal life floor: damage lowers life normally, stops at 1 instead of killing, and notifies
        // the controller once in the area's frame.
        if (m.OnNonLethalZero is { } onNonLethalZero && !m.CannotDie)
        {
            long left = (long)m.Life - damage;
            if (left > 0) return ((uint)left, false);
            m.Life = 1;
            onNonLethalZero(m);
            return (1, false);
        }
        var (life, starts) = BossFights.Damage(m.Life, m.MaxLife, damage, m.StageTaken ? null : m.Stage);
        if (starts)
        {
            m.StageTaken = m.StageRunning = true;
            m.SwingGeneration = null;
            m.ActionGeneration++;   // no queued ordinary order may revive after this stage finishes
            if ((area ?? m.Target?.Area) is { } stageArea)
            {
                NotifyConduitTargetChanged(m, stageArea.Time);
                CancelMonsterAction(stageArea, m);
            }
        }
        return (life, starts);
    }

    // A boss's stage (BossFights): it stops and uses its stage skill in place (0x1ab, the skill's animation: Hillock pulls
    // out his sword), then its Transitionable steps to the stage's state (0x2bc: the sword in his hand) and its life fills
    // up (0x1b1).
    public static async Task RunBossStage(Player player, uint id, SpawnedMonster m)
    {
        var stage = m.Stage!;
        while (!m.StageActionStarted)
        {
            if (!MonsterPresent(player, id, m) || !m.StageRunning) return;
            await Send(player, [], null, atGate: () =>
            {
                if (!MonsterPresent(player, id, m) || !m.StageRunning || m.StageActionStarted || player.Paused) return null;
                double now = AreaTime(player);
                var at = m.Walk.Position(now);
                m.Walk.Order(at.X, at.Y, now);
                m.LastTarget = null;
                m.BusyUntil = now + stage.CastSeconds;
                m.StageEffectAt = now + stage.EffectSeconds(m.Variety is { } variety
                    ? SkillsFor(player).MonsterContact(variety.Id, "Throw", 0xffff) : null);
                m.StageActionStarted = true;
                CampaignBossHelpers.SetInvulnerable(player, id, m, true, BossForms.CannotBeDamagedBuff);
                Console.WriteLine($"[gateway] {player.Connection.Remote} => monster 0x{id:x} ({m.Label}) starts its stage at " +
                    $"{m.Life}/{m.MaxLife} life, game time {now:0.000}; effect at {m.StageEffectAt:0.000}, recovery at {m.BusyUntil:0.000}");
                return [.. InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y, StageSkillId, m.NextSequence(), player.MonsterOrderFlags), .. InstanceProtocol.ActionEnded(id)];
            });
            if (!m.StageActionStarted) await AreaWait(PlayerUpdateRole.MonsterAction, 16);
        }
        await CompleteMonsterStage(player, id, m);
    }

    // A boss whose variety has the big life bar (MonsterVarieties BossHealthBar) shows it at the top of the screen once it
    // aggroes: its StateMachine's boss_life_bar (Metadata/Monsters/BossLifeBar.ot) and aggro (Hillock's aggro effect) go to 1.
    public static async Task ShowBossLifeBar(uint id, SpawnedMonster m, Player player)
    {
        await SendWorldRecord(player, id, [],
            $"0x02bc monster 0x{id:x} ({m.Label}) StateMachine: boss_life_bar 1, aggro 1",
            atGate: () => BossLifeBarRecord(player, id, m));
        if (m.Variety?.Id == "Metadata/Monsters/Brute/BossBrute")
        {
            ushort line = (ushort)AreaRng(player).Next(898, 905); // BrutusIntroRandom..BrutusIntro7
            await Send(player, InstanceNpcs.TextAudio(id, 7, line),
                $"0x01c7 Brutus intro dialogue {line}");
        }
        // Act 4's Harvest guardians and Daresso greet the player as the fight starts (NPCTextAudio *FightIntro*, Daresso3Intro).
        else if (BossIntroLines(m.Variety?.Id) is { } intro)
        {
            ushort line = intro.Length == 1 ? intro[0] : intro[AreaRng(player).Next(intro.Length)];
            await Send(player, InstanceNpcs.TextAudio(id, 7, line), $"0x01c7 {m.Label} intro dialogue {line}");
        }
        else if (m.Variety?.Id == "Metadata/Monsters/seawitchillusion/BossMerveil")
        {
            // Hold Merveil invulnerable and idle while her Transitionable 1 -> 2 speech_intro + MerveilStartFight
            // ("This is love's true face!") plays so combat orders and player hits cannot cut the intro short.
            // If PlanMonsterAi did not already start the intro (e.g. direct ShowBossLifeBar callers), start it before
            // awaiting SetMonsterTransition so an aborted send cannot leak invulnerability.
            if (!m.EntranceGrace)
                BossForms.BeginIntro(player, id, m, BossForms.MerveilIntroSeconds);
            await CampaignBossHelpers.SetMonsterTransition(player, id, m, 2,
                $"0x02bc Merveil 0x{id:x} fight intro Transitionable → 2");
        }
    }

    internal static void OwnerStunDurationLocked(Player player, SpawnedMonster m, int effect, double at,
        bool twoHandedMeleeStun, bool crucible)
    {
        player.RecentEvents.Record("stunned_an_enemy", at);
        if (twoHandedMeleeStun) player.RecentEvents.Record(StatConditions.StunnedWithTwoHandedMeleeWeapon, at);
        if (crucible) TriggerCrucibleBoneCorpsesOnStunLocked(player, effect, m.Walk.Position(at), at);
    }

    static ushort[]? BossIntroLines(string? variety) => variety switch
    {
        "Metadata/Monsters/Maligaro/Maligaro" => [881, 882, 883],      // MaligaroFightIntroRandom, 2, 3
        "Metadata/Monsters/Shavronne/Shavronne" => [887, 888, 889],    // ShavronneFightIntroRandom, 2, 3
        _ => null,
    };

    internal static byte[]? BossLifeBarRecord(Player player, uint id, SpawnedMonster m)
    {
        if (!MonsterPresent(player, id, m) || !m.BossBarShown || MonsterAsleep(player, id)
            || m.Variety is not { } v || m.States is not { } states) return null;
        int index = v.ComponentsOrBase.ToList().IndexOf("StateMachine");
        if (index < 0) return null;
        var next = states.Set("boss_life_bar", 1).Set("aggro", 1);
        if (v.Id == "Metadata/Monsters/Brute/BossBrute") next = next.Set("dialogue_lines", 1);
        m.States = next;
        return InstanceEntities.StateMachineUpdate(id, (byte)index, m.States);
    }

    const double CorpseBlockDelaySeconds = .165;
    // How long a kill waits for its death message on a lockstep client before the monster is taken as dead in the frame
    // then being sent (a kill whose life update is never written).
    const double CorpseDeathWaitSeconds = 1;

    // Where a hit and the life it leaves go in a lockstep client's frame. GGG writes both into the attacker's own turn:
    // keyed by the attacker (or by its projectile), the hit at checkpoint 0x7000 or 0x7001 and the target's life update
    // with the same key two checkpoints up, never at the frame's start (recordings of 2026-11-04: 842 and 251 hits keyed
    // by their actor at those two checkpoints; of the hits with their target's life update in the same frame, 245 and
    // 102 have it on the hit's key at the hit's checkpoint + 2). There an actor's order always came before its own hit
    // of the same frame (475 and 24 frames, none the other way). Written at the frame's start, key 0, the player's hit
    // could come before his own order of that frame, and the client's action gate (0x141e941a0) then refuses the order
    // with its +0x238 count raised and takes it in the Actor's tick: a Move's first step came a frame late (live
    // 2026-11-10: 3 of 3 Moves written after the player's own hit, none of 2 190 other orders). A predictive client
    // applies a message on arrival and keeps key 0.
    public const ushort HitCheckpoint = 0x7000, HitLifeCheckpoint = 0x7002;
    // A component writes the change at the frame's end (AreaLife, AreaStats); what it was is only logged.
    public static void Note(string? log) { if (log is not null) Console.WriteLine($"[gateway] {log}"); }

    /// <summary>The entity's stats now: the Stats component writes the changed ones at the frame's start (AreaStats).</summary>
    public static void SetStats(Player player, uint id, IEnumerable<(uint Key, int Value)> stats)
    {
        foreach (var (key, value) in stats)
            if (id == player.Id) player.Area.Stats.SetForPlayer(player, key, value);
            else player.Area.Stats.Set(id, key, value);
    }

    public static (uint Key, ushort Hit, ushort Life) HitOrder(Player player, uint attacker) =>
        player.Connection.LockstepClient ? (attacker, HitCheckpoint, HitLifeCheckpoint) : default;

    // The ticks of its death clip that a corpse's body lasts on a lockstep client, the death's own frame included. The
    // client's Actor clears the body from Positioned (+0x1e5 & 8, what its path searches and step checks read) when the
    // clip reaches its remove_collidability event (0x141e9a160), and the clip gains the frame's length each tick from
    // the frame the death is applied in; a clip without the event clears it with the death (0x141e9c200). 150 ms, most
    // monsters' value, is the fifth tick. Not traced: an event exactly on a tick, and a death clip played at another
    // speed.
    public static int CorpseBodyTicks(int? unblockMs)
    {
        if (unblockMs is not { } ms) return 0;
        float at = ms / 1000f, played = 0, length = FrameMs / 1000f;
        int ticks = 0;
        while (played < at && ticks < 100_000) { played += length; ticks++; }
        return ticks;
    }

    // The client keeps routing around a corpse until its body is cleared. A predictive client is told 165 ms after the
    // kill (S→C 0x2b2, as GGG sends it). A lockstep client's copy is exact: its monster walks until the death message's
    // frame and its body lasts the death clip's ticks from there (Player.Corpse), so the body is kept at the kill
    // or at the death message, whichever comes first (KeepCorpseLocked), its clock starts where the death is written
    // (CorpseDeathsWritten), and the 0x2b2 follows in the frame after the client's own clear, where it changes nothing.
    // Differs from GGG: its 0x2b2 comes 4 or 5 frames after a 150 ms death, 0 after one without the event and 54 or 55
    // after Hillock's 1833 ms, by its own world's count of the clip; ours counts as the client does and sends it a frame
    // after that (5, 0 and 56 frames).
    public static void StopCorpseBlocking(Player player, uint id, SpawnedMonster m)
    {
        RememberCursedCorpse(player, id, m);
        bool kept = KeepCorpseLocked(player, id, m);
        if (!kept)
        {
            // A non-blocking corpse has no death-clip callback to stop its displacement.
            if ((m.Walk.Slides || m.Walk.ChargesThrough) && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m))
                InterruptMonsterWalk(m, AreaTime(player));
            // Match the variety's native remove_collidability clip timing on predictive clients instead of delaying
            // varieties without one by a fixed 165 ms.
            double delay = PredictiveCorpseDelay(m);
            if (delay <= 0) _ = CorpseCleared(player, id, m);
            else SendAfter(player, delay, () => CorpseCleared(player, id, m));
        }
    }

    static double PredictiveCorpseDelay(SpawnedMonster m) =>
        m.Variety is { } v ? (Monsters.CorpseUnblockMs(v.Id) ?? 0) / 1000d : CorpseBlockDelaySeconds;

    // Keeps the killed monster's body on a lockstep client and starts what ends it: the wait for its death message's
    // frame and, a death clip later, the 0x2b2. Called by the kill and by the death message's own write, in whichever
    // order they come: the periodic view of the monsters can write the death a frame before the hit's own message, and
    // either can go out before the kill's bookkeeping gets here (live 2026-11-10: a corpse whose clock started with the
    // second message blocked a frame longer than the client's, and a monster standing against it took another way
    // round; two whose messages both went out first blocked for the guard's whole second). False when there is no body
    // to keep, or its death was written and its body is gone again. Under conn.Monsters.
    static bool KeepCorpseLocked(Player player, uint id, SpawnedMonster m)
    {
        if (m.Binding is not { } binding || binding.Id != id || !ReferenceEquals(binding.Area, player.Area)) return false;
        if (player.CorpseWalks(id, m)) return true;
        int ticks = CorpseBodyTicks(m.Variety is { } variety ? Monsters.CorpseUnblockMs(variety.Id) : 150);
        if (!player.RetainCorpseBody(id, m, ticks) || player.CorpseDeath(id, m) is not { } death) return false;
        bool Current() => ReferenceEquals(m.Binding, binding) && ReferenceEquals(player.CorpseDeath(id, m), death);
        // Consumption can remove the body before Life publishes a death. Release this visit
        // on detach, before the id or even the same monster can be used again.
        void OnLeave(GameArea area, uint entity)
        {
            if (entity != id || !ReferenceEquals(area, binding.Area)) return;
            m.LeftArea -= OnLeave;
            if (ReferenceEquals(player.CorpseDeath(id, m), death)) player.ReleaseCorpseBody(id, m);
        }
        m.LeftArea += OnLeave;
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                if (!Current()) return;
                using var delayCts = new CancellationTokenSource();
                var waitTask = PlayerAreaDelay(player, CorpseDeathWaitSeconds, delayCts.Token);
                var winner = await Task.WhenAny(death, waitTask);
                delayCts.Cancel();
                if (!Current()) return;
                if (winner != death && player.Connection.LockstepFrame is { } frame)
                    FinishCorpseWalk(player, id, m, frame);
                if (!death.IsCompletedSuccessfully) return;
                // The clear waits for the frame that starts at the death plus its clip's frames.
                for (double at = death.Result + ticks * (FrameMs / 1000d); AreaTime(player) < at - 1e-6 && !player.Closed && !player.LeavingArea;)
                    await AreaWait(PlayerUpdateRole.MonsterAction, FrameMs);
                if (Current()) await CorpseCleared(player, id, m);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
            finally { m.LeftArea -= OnLeave; }
        });
        return true;
    }

    static Task CorpseCleared(Player player, uint id, SpawnedMonster m) =>
        SendWorldRecord(player, id, [], GameServer.Core.Diagnostics.ServerTrace.Combat || GameServer.Core.Diagnostics.ServerTrace.Ai
            ? $"0x02b2 corpse of 0x{id:x} stops blocking" : null, atGate: () =>
        {
            using (ProjectileMutation(player, phase: "send"))
            {
                if (player.Closed || player.LeavingArea || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m))
                {
                    player.ReleaseCorpseBody(id, m);
                    return null;
                }
                StepWalkers(player, ProjectileWorldTime(player));
                player.ReleaseCorpseBody(id, m);
                return InstanceProtocol.StopBlocking(id);
            }
        });

    // In a lockstep client's send gate, for the records about to be admitted to the frame being sent: a monster whose
    // life reaches 0 in one of them dies on the client in this frame (the client applies the 0x1b1 before the frame's
    // ticks), if this is the first such message it is written. Its corpse is kept here when the kill has not kept it
    // yet; its walk is stepped up to the frame and ends with the frame's steps, and its body's clock starts.
    public static void CorpseDeathsWritten(Player player, OutputBatch batch)
    {
        if (!batch.Records.Any(record => record.LifeWritten is not null)) return;
        if (player.Connection.LockstepFrame is not { } frame) return;
        foreach (var record in batch.Records)
        {
            if (record.LifeWritten is not { } life || record.Object is not { } target) continue;
            NoteMonsterLifeWrittenLocked(player, target.Id, life, frame);
        }
    }

    // AreaLife publishes monster 0x01b1 life updates directly into Area.Delta (bypassing SendWorldBatch): observe them
    // here as each lockstep client's frame ends so corpse blocking starts immediately instead of waiting out the 1 s
    // CorpseDeathWaitSeconds timeout.
    public static void CorpseDeathsWritten(Player player, IReadOnlyList<AreaDelta.Record> delta)
    {
        if (player.Connection.LockstepFrame is not { } frame) return;
        // Grounding a stopped slide can append a placement to this very frame.
        int count = delta.Count;
        for (int i = 0; i < count; i++)
        {
            var record = delta[i];
            if (!record.For(player) || record.Bytes is not { Length: >= 21 }) continue;
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(record.Bytes) != InstanceProtocol.LifeUpdateId) continue;
            if (record.Bytes[20] != AreaLife.LifePool) continue;
            uint life = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(record.Bytes.AsSpan(12));
            NoteMonsterLifeWrittenLocked(player, record.Entity, life, frame);
        }
    }

    static void NoteMonsterLifeWrittenLocked(Player player, uint id, uint life, (double Start, double End) frame)
    {
        if (!player.Area.Monsters.TryGetValue(id, out var m)) return;
        bool kept = life == 0 && !player.DeathWritten(id, m) && KeepCorpseLocked(player, id, m);
        player.NoteLifeWritten(id, m, life);
        if (kept) FinishCorpseWalk(player, id, m, frame);
    }

    static void FinishCorpseWalk(Player player, uint id, SpawnedMonster m, (double Start, double End) frame)
    {
        if (!player.CorpseAwaitsDeathOf(id) || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), m)) return;
        StepWalkers(player, frame.Start);
        if (m.Walk.Slides || m.Walk.DisplacementAction is not null)
            InterruptMonsterTravel(m, frame.Start, () => player.CorpseDied(id, frame));
        else player.CorpseDied(id, frame);
    }

    // A monster died (its life reached 0 from the player's attack or skill): the player gains its experience when near
    // enough and it drops its items around where it fell (ItemDrops). Its corpse stays where it fell for as long as the
    // player is in the area (it stays in Monsters as Dead: no AI, body cleared by StopCorpseBlocking); leaving does not save it.
    // A minion's kill (byMinion) is not the player's for his on-kill effects.
    public static Task MonsterKilled(Player player, uint id, SpawnedMonster m,
        bool byMinion = false, bool byHit = true, IReadOnlyDictionary<uint, int>? skillStats = null) =>
        MonsterKilled(player, id, m, byMinion, byHit, skillStats, meleeKill: false);

    public static async Task MonsterKilled(Player player, uint id, SpawnedMonster m,
        bool byMinion, bool byHit, IReadOnlyDictionary<uint, int>? skillStats, bool meleeKill)
    {
        await MonsterKilledBy(player, id, m, playerKill: !byMinion, byHit, skillStats, meleeKill: meleeKill);
        // The map overlay's "X monsters remain" (S→C 0x1a0): one fewer of the area's monsters is alive. Its corpse stays
        // in the roster, so the count is the living ones (MonsterRemaining.cs).
        await SendRemainingMonsters(player);
    }

    sealed class KillNotified { public int Sent; }
    static readonly RuleTable<SpawnedMonster, KillNotified> ActorOnKillSent = new();

    // Wire credit is independent of the gameplay decision to award on-kill effects. Keep the slayer even
    // when the device or summon has already left the monster table by the time the packets are written.
    public sealed record KillPresentation(Player Player, SpawnedMonster Monster, uint Victim, uint CreditedActor,
        uint Killer, WorldOrder Order, bool Breakout)
    {
        internal List<byte[]>? Effects;
        public void AddEffect(byte[] packet) => (Effects ??= []).Add(packet);

        internal byte[] Build()
        {
            var packet = InstanceProtocol.ActorOnKill(CreditedActor, Victim, Killer, Breakout, Order.Key, Order.Checkpoint);
            if (GameHooks.ActorKill.Any)
                foreach (var (owner, run) in GameHooks.ActorKill.Subscribers(Player))
                    GameEventOwners.Guard(owner, nameof(GameHooks.ActorKill), () => run(this));
            return packet;
        }
    }

    internal static byte[]? TryBuildActorOnKill(Player player, uint victimId, SpawnedMonster m, uint creditedId) =>
        TryBuildActorOnKill(player, victimId, m, creditedId, creditedId, KillOrder(player, creditedId), out _);

    static WorldOrder KillOrder(Player player, uint cause)
    {
        var order = HitOrder(player, cause);
        return new(order.Key, order.Hit);
    }

    static byte[]? TryBuildActorOnKill(Player player, uint victimId, SpawnedMonster m, uint creditedActor,
        uint killer, WorldOrder order, out List<byte[]>? effects)
    {
        effects = null;
        if (player.Closed || player.LeavingArea || !m.Hostile || creditedActor == 0 || killer == 0) return null;
        if (creditedActor != player.Id && !player.Area.Monsters.ContainsKey(creditedActor)) return null;
        if (Interlocked.Exchange(ref ActorOnKillSent.GetOrCreateValue(m).Sent, 1) != 0) return null;
        var kill = new KillPresentation(player, m, victimId, creditedActor, killer, order, Breakout: false);
        var packet = kill.Build();
        effects = kill.Effects;
        return packet;
    }

    internal static Task EmitActorOnKill(Player player, uint victimId, SpawnedMonster m, uint? creditedId = null) =>
        EmitActorOnKill(player, victimId, m, creditedId ?? player.Id, creditedId ?? player.Id, KillOrder(player, creditedId ?? player.Id));

    static async Task EmitActorOnKill(Player player, uint victimId, SpawnedMonster m, uint actor, uint killer, WorldOrder order)
    {
        if (TryBuildActorOnKill(player, victimId, m, actor, killer, order, out var effects) is not { } packet) return;
        await SendWorldRecord(player, actor, packet, null);
        if (effects != null)
            foreach (var effect in effects) await SendWorldRecord(player, actor, effect, null);
    }

    // Flag 1 presents the release of a live actor. It never claims ActorOnKillSent or runs any death hooks.
    public static async Task PresentBreakout(Player player, uint id, SpawnedMonster monster, uint killer, WorldOrder order)
    {
        if (player.Closed || player.LeavingArea || monster.Dead || player.Area.Monsters.GetValueOrDefault(id) != monster) return;
        var release = new KillPresentation(player, monster, id, player.Id, killer, order, Breakout: true);
        await SendWorldRecord(player, player.Id, release.Build(), null);
        if (release.Effects != null)
            foreach (var effect in release.Effects) await SendWorldRecord(player, player.Id, effect, null);
    }

    static async Task MonsterKilledBy(Player player,
        uint id, SpawnedMonster m, bool playerKill, bool byHit = true, IReadOnlyDictionary<uint, int>? skillStats = null,
        bool meleeKill = false, uint killerId = 0)
    {
        var recipients = GameEvents.TakeKillRecipients(player, m);
        BeginPortTransition(player, id, m);
        // Capture before scheduling cleanup or awaiting callbacks: a delayed corpse burst can remove the origin.
        bool sharedWorldMonster = player.Instance?.World.MonsterOrigins.ContainsKey(id) == true;
        if (player.Area.Owned) player.Area.Delta.DiscardActions(id);
        if (m.ShockedAtDeath is null) CaptureLootAilmentsAtDeath(m, ProjectileWorldTime(player));
        double deathNow = AreaTime(player);
        bool creditedByGravebind = !playerKill && GravebindCreditsKill(player, m.Walk.Position(deathNow), deathNow);
        if (playerKill) RecordVaalDeathFortification(player, m);
        playerKill = CountsAsPlayerKill(player, m, playerKill || creditedByGravebind);
        var gravebindRecipient = GravebindPartyRecipient(player, id, m.Walk.Position(deathNow), deathNow);
        bool personalKill = playerKill && gravebindRecipient is null;
        // Guarantee hide_mini_life_bar and Stat.IsDead = 1 are set for every kill path (AreaStats deduplicates).
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        ClearCorpseRarityLook(player, id, m);
        if (m.HasCurses || personalKill && m.Impale.Stacks > 0 || personalKill && m.Hostile && (HitMarkedMonsters.TryGetValue(m, out _)
                || !IndexedHitMarkAreas.TryGetValue(player.Area, out _)))
            using (ProjectileMutation(player, advance: false))
                if (CurrentGameWork && !player.Closed && !player.LeavingArea
                    && player.Area.Monsters.GetValueOrDefault(id) == m)
                {
                    double deathAt = ProjectileWorldTime(player);
                    if (personalKill && m.Hostile) IndexExistingHitMarksLocked(player);
                    if (personalKill && m.Hostile && HitMarkedMonsters.TryGetValue(m, out _))
                        HitSummonsOnDeathLocked(player, id, m, deathAt);
                    TransferCursesOnDeathLocked(player, m, deathAt);
                    if (personalKill) QueueItemKillImpaleReflectionLocked(player, m, deathAt);
                }
        TinctureKillBonus? tinctureKill;
        // The lethal hit froze this decision before its notifications could yield. Consume only that exact receipt.
        bool destroyCorpse;
        tinctureKill = playerKill && byHit ? TakeTinctureKill(player, m) : null;
        destroyCorpse = playerKill && ((byHit && TakeUnhingedHitKillLocked(player, m)) || ExorcisesOnKill(player, m));
        QueueEssenceDeathSpawnLocked(player, id, m);
        if (playerKill) QueueMadnessExplosionLocked(player, id, m);
        if (!destroyCorpse || HardcoreProgressBlocked(player) || m.Variety is null || !m.Hostile)
            StopCorpseBlocking(player, id, m);
        DetonateExplosiveFusesOnDeath(m);
        QueueInfernalBlowDeath(m, ProjectileWorldTime(player));
        QueueInfernalCryDeath(id, m, ProjectileWorldTime(player));
        QueueVoltaxicBurstDeath(id, m, ProjectileWorldTime(player));
        SpreadPestilentStrike(player, id, m, ProjectileWorldTime(player));
        if (!destroyCorpse && !m.DevourCorpse && VoidSpheres.TryGetValue(player.Area, out var spheres) && spheres.Count != 0)
        {
            bool consumed;
            using (ProjectileMutation(player, advance: false))
                consumed = ConsumeVoidSphereCorpseLocked(player, id, m, ProjectileWorldTime(player));
            if (consumed) await SendWorldRemoval(player, id, $"0x02bd corpse 0x{id:x} consumed by Void Sphere");
        }
        if (SpreadContagion(player, id, m) is { } contagion)
            await ShowContagionSpread(player, contagion.At, contagion.Radius, contagion.Ao);
        double now = AreaTime(player);
        int flaskChargesPct = ActorScale.Saturate((long)(tinctureKill?.FlaskChargesPct ?? 0)
            + BleedingKillFlaskChargesPct(player, m.BleedSourcesAtDeath?.Contains(player.Id) == true));
        (int X, int Y) at, playerAt;
        at = m.Walk.Position(now); playerAt = player.Walk.Position(now);
        var explosionEquipment = personalKill ? CaptureKillEquipment(player, m, at, now) : default;
        QueueDeathBurst(player, id, m, at);
        bool blocked = HardcoreProgressBlocked(player);
        await SendVaalSouls(player);
        // Every kill in a survivors run feeds the run's own experience, whoever landed it (survivors-mode.md).
        // A dead Hardcore character's kills (an ignite still burning) make no progress, as a projectile's (CommitProjectileKill).
        if (blocked || m.Variety is not { } variety || !m.Hostile) return;
        // A Mystic Fetish is a destructible arena object: breaking it interrupts the King's ritual and gives no
        // experience, loot or quest progress of its own.
        if (KingInMists.IsFetish(variety)) return;
        var killer = PlayerOf(player);
        var monster = DescribeMonster(m, at, recipients);
        if (killerId != 0)
            await EmitActorOnKill(player, id, m, player.Id, killerId, KillOrder(player, killerId));
        else if (playerKill)
            await EmitActorOnKill(player, id, m);
        if (personalKill)
        {
            WitchbaneOnKill(player, m, AreaTime(player));
            GainMaddeningPresenceOnKill(player, m, now);
            if (MapDeathMarkDuration(player, m) is > 0 and var markMs)
                await ApplyMapDeathMarkOnKill(player, markMs);
            await GameEvents.RunMonsterKilled(new(player, monster));
            if (OnslaughtOnKill(player, AreaTime(player), m.TauntedAtDeath, m)) await SendKillOnslaught(player);
            GainChaoticMightOnKill(player, AreaTime(player));
            double killNow = AreaTime(player);
            if (m.TauntedAtDeath) RecordTauntedKillLocked(player, killNow);
            if (GrantKillBuffsLocked(player, m, meleeKill, killNow, AreaRng(player))) await SendWardBreak(player);
            await ApplyJewelRound5PunishmentOnKillLocked(player, CharacterPlayerStats(player), killNow);
            var killEvent = ChargesOnKillEvent(player, m, skillStats);
            if (RecoverOnKill(player, m, tinctureKill) is int deathEpoch)
                await PlayerDiedAtEpoch(player, "death from life lost on kill", deathEpoch,
                    cause: DeathCause.LifeLostOnKill);
            else if (player.PlayerLife > 0)
            {
                if (killEvent is not null) GainAfterKillRecovery(player, killEvent);
                else GainPhasingOnKill(player);
            }
            QueueEquipmentKillTriggersLocked(player, m, at);
        }
        if (playerKill)
        {
            // ChargesOnKill recorded this accepted kill before the explosion samples its conditions.
            bool shattered = ShatterCorpseLocked(player, id, m);
            bool corpseDestroyed = !shattered && destroyCorpse && DestroyHitKillCorpseLocked(player, id, m);
            bool corpseConsumed, devoured;
            now = AreaTime(player);
            // Devour's corpse is taken before the tattoo's roll: one killing blow consumes a corpse once.
            devoured = !corpseDestroyed && ConsumeDevouredCorpseLocked(player, id, m, now);
            corpseConsumed = corpseDestroyed || devoured || personalKill && ConsumeCorpseOnKillLocked(player, id, m, now);
            if (shattered) await SendShatter(player, id, m, at);
            if (corpseDestroyed) await SendDestroyedCorpseArt(player, at);
            if (corpseConsumed)
                await Game.SendWorldRemoval(player, id,
                    $"0x02bd corpse 0x{id:x} ({m.Label}) {(corpseDestroyed ? "destroyed on hit kill" : devoured ? "devoured by the supported skill" : "consumed by the killing blow")}");
        }
        if (personalKill)
        {
            SporeguardOnKillLocked(player, at, now);
            await ExplodeOnKill(player, id, m, at, explosionEquipment, skillStats);
        }
        else
        {
            if (ShatterCorpseLocked(player, id, m)) await SendShatter(player, id, m, at);
            if (IsTotemKill(m)) await ExplodeOnKill(player, id, m, at, totemOnly: true);
        }
        // Soul Eater eats the souls of anything killed nearby, the player's kill or not.
        SoulEaterSoul(player, id, at);
        if (HasAreaSummons(player))
            using (ProjectileMutation(player, advance: false))
                MinionSoulEaterSoulLocked(player, m, at, now);
        // Kin-death charge grants (Dread Primates / Undying Grapplers) & generic CastsOnDeath skills.
        MonsterKits.GrantKinDeathChargesLocked(player.Area, id, m, now, player);
        _ = AreaFrames.Start(() => MonsterKits.ExecuteDeathSkills(player, id, m, at));
        bool firstBossKill = AnyFirstKill(player, variety.Id);
        await SetQuestFlags(player, QuestFlagsOnKill(player, variety.Id));
        // The party's kill: every living player within the experience range takes their share
        // (Progression.PartyMultiplier), the killer included. The presence of a private area is the party (an area is
        // entered as the party's instance).
        var partyShares = PartyExperienceShares(player, at);
        ShareKillCore(player, id, m, variety, at, partyShares, deathNow, gravebindRecipient,
            sharedWorldMonster, monster);
        if (gravebindRecipient is null)
            await GameEvents.RunKill(new(player, m, variety.Id, at)
            {
                PlayerKill = playerKill, CreditedByGravebind = creditedByGravebind,
                RecipientsAtDeath = recipients,
            });
        // A summoned monster whose skill says so gives neither experience nor items, and so does a boss's first stage
        // (BossMods: Malachai, Shakari and Piety's escape give no experience; their own rows say so).
        if (!MonsterGivesNoRewards(m) && player.PlayerLife > 0 && Dist(at, playerAt) <= ExperienceRange)
        {
            var (xp, gemXp) = ComputeKillExperience(player, m, variety, monster, PartyExperienceShareOf(partyShares, player));
            // The gems gain their share of the kill only (not a quest's level or /add_xp), at the character's cap too:
            // 10% of the kill's experience before the level penalty.
            if (gemXp > 0) await GainGemExperience(player, gemXp);
            if (xp > 0) await GainExperience(player, xp, $"{m.Rarity} {m.Label} 0x{id:x}");
        }
        // A quest kill that levels the character up (a1q1: Hillock → at least level 2), wherever the player stands.
        if (player.PlayerLife > 0 && QuestsOf(player).LevelAfterKill(player.Layout.Id, variety.Id) is int level and > 1
            && level <= CharacterStats.LevelStarts.Count)
        {
            uint needed = CharacterStats.LevelStarts[level - 1], have;
            have = player.Character.Experience;
            if (have < needed) await GainExperience(player, needed - have, $"quest: {m.Label} killed, level {level}");
        }
        int speciesFlaskPct = SpeciesFlaskChargesPct(player, m);
        if (MonsterGrantsKillFlaskCharges(m, speciesFlaskPct))
            await GainKillCharges(player, m.Rarity, $"{m.Rarity} {m.Label} 0x{id:x} killed",
                flaskChargesPct, MarkedKillFlaskGain(player, m), speciesFlaskPct);
        await DropLoot(player, m, at, firstBossKill);
    }

    // The monster's items (ItemDrops.Roll) as WorldItem objects scattered around where it died, on walkable cells when the
    // area's walk map is known. Like dropped items they lie in the instance (InstanceStore).
    public static async Task DropLoot(Player player, SpawnedMonster m, (int X, int Y) at, bool firstBossKill = false)
    {
        var rng = AreaRng(player);
        bool animate = AnimateMapWeaponDrops(player, m);
        var stacked = RollKillLoot(player, m, at, rng, firstBossKill, award: true);
        if (stacked.Count == 0) return;
        int delay = m.Effects[Stat.MonsterDelayItemDropsMillis];
        // In a running frame these admissions are synchronous and shared. Direct output can suspend or fail
        // between drops, so commit the whole roll (including scatter and allocation) before the first such write.
        List<(uint Id, WorldItemObject Item, string Log)>? deferred = delay > 0 || !InAreaFrame(player) ? new(stacked.Count) : null;
        foreach (var drop in stacked)
        {
            var (x, y) = ScatterDropPosition(player, at, rng);
            if (animate && drop.Type.Components.Contains("Weapon")
                && await MapStrongboxes.SpawnAnimatedReward(player.Instance, player, drop, (x, y), m.Level)) continue;
            var ground = new WorldItemObject(x, y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            // The add may have turned a currency drop into another (GroundItemPreparing).
            string name = ItemsFor(player).ByHash(ground.Item.TypeHash)?.Name ?? drop.Type.Name;
            string log = $"0x02bb create world item 0x{id:x} {name} (item level {ground.Item.ItemLevel}) " +
                $"dropped by {m.Label} at ({x}, {y})";
            if (deferred != null) deferred.Add((id, ground, log));
            else await PresentSharedDrop(player, id, ground, log, framed: true);
        }
        if (deferred != null) await PresentDrops(player, deferred, delay / 1000d);
    }

    // Committed ground may outlive everyone who saw the kill or chest. Retain the
    // shared creates if the opening packet fails or nobody is here when the timer fires.
    public static async Task PresentDrops(Player player, List<(uint Id, WorldItemObject Item, string Log)> drops,
        double delaySeconds, Func<Task>? open = null)
    {
        void Retain()
        {
            foreach (var (id, item, log) in drops) ShareDrop(player, id, item, log);
        }

        if (open is not null)
        {
            try { await open(); }
            catch { Retain(); throw; }
        }
        if (drops.Count == 0) return;
        if (delaySeconds > 0 && player.HasClient && player.Frames.Running
            && Program.ViewOf.Value is null && QuestKillCommitOutput is null
            && GameEvents.AllowsLoot(player) && drops.All(d => player.Instance.Ground.Origin(d.Id).Shared))
        {
            var ground = player.Instance.Ground;
            InArea(player, area => ScheduleSharedDrops(area, ground, drops, delaySeconds));
            return;
        }
        await ChestAnimations.DropAfterOpen(player, delaySeconds, viewer => PresentDrops(viewer, drops));
    }

    // Staggered loot-fountain overload (keeps the 4-argument overload intact for binary mod compatibility).
    // All drops must already be committed into instance.Ground so unload/disconnect/exit never loses items.
    // Scoped calls (ViewOf != null or QuestKillCommitOutput != null) present only player's own personal drops.
    static async Task<Exception?> SendPersonalDropSafe(Player recipient, GameArea area, InstanceGround ground,
        (uint Id, WorldItemObject Item, string Log) drop, bool captureTransport = false)
    {
        if (recipient.Closed || recipient.LeavingArea || !recipient.Connection.CanReceiveArea
            || !ReferenceEquals(recipient.Area, area)
            || !ReferenceEquals(recipient.Instance?.Ground, ground)
            || recipient.Area.Objects.Has(drop.Id) || !ReferenceEquals(ground.Get(drop.Id), drop.Item))
            return null;
        try
        {
            await Private(recipient, () => SendGroundItem(recipient, drop.Id, drop.Item, drop.Log, justDropped: true));
            return null;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            return captureTransport ? ex : null;
        }
    }

    public static async Task PresentDrops(Player player, List<(uint Id, WorldItemObject Item, string Log)> drops,
        double delaySeconds, double staggerSeconds, Func<Task>? open = null,
        double maxSpreadSeconds = ChestAnimations.MaxFountainSpreadSeconds)
    {
        var sourceArea = player.Area;
        var sourceGround = player.Instance.Ground;
        void RunInSourceArea(Action<GameArea> action)
        {
            if (sourceArea.Driven && !sourceArea.Owned) sourceArea.Defer(action);
            else action(sourceArea);
        }
        async Task RetainAsync()
        {
            if (Program.ViewOf.Value is null && QuestKillCommitOutput is null)
            {
                List<(uint Id, WorldItemObject Item, string Log)>? shared = null;
                List<(uint Id, WorldItemObject Item, string Log)>? personal = null;
                foreach (var drop in drops)
                {
                    var (by, isShared) = sourceGround.Origin(drop.Id);
                    if (by is Player owner && !GameEvents.AllowsLoot(owner)) continue;
                    if (isShared) (shared ??= []).Add(drop);
                    else if (by is Player recipient && !recipient.Closed && !recipient.LeavingArea && recipient.Connection.CanReceiveArea)
                    {
                        if (recipient.HasClient && recipient.Frames.Running)
                            (personal ??= []).Add(drop);
                        else
                            await SendPersonalDropSafe(recipient, sourceArea, sourceGround, drop);
                    }
                }
                if (shared is { Count: > 0 })
                    RunInSourceArea(area => ScheduleSharedDrops(area, sourceGround, shared, 0));
                if (personal is { Count: > 0 })
                    RunInSourceArea(area => PublishPersonalDrops(area, sourceGround, personal));
                return;
            }
            // Scoped calls (ViewOf or QuestKillCommitOutput) leave already-committed items in sourceGround for the caller.
        }

        if (open is not null)
        {
            try { await open(); }
            catch { await RetainAsync(); throw; }
        }
        if (drops.Count == 0) return;
        bool unscoped = Program.ViewOf.Value is null && QuestKillCommitOutput is null;
        if (!player.HasClient || !player.Frames.Running || ((!double.IsFinite(delaySeconds) || delaySeconds <= 0) && (!double.IsFinite(staggerSeconds) || staggerSeconds <= 0)))
        {
            List<(uint Id, WorldItemObject Item, string Log)>? shared = null;
            List<(Player Recipient, (uint Id, WorldItemObject Item, string Log) Drop)>? personal = null;
            List<(uint Id, WorldItemObject Item, string Log)>? own = null;
            foreach (var drop in drops)
            {
                var (by, isShared) = sourceGround.Origin(drop.Id);
                if (by is Player owner && !GameEvents.AllowsLoot(owner)) continue;
                if (isShared)
                    (shared ??= []).Add(drop);
                else if (by is Player recipient)
                {
                    if (unscoped)
                        (personal ??= []).Add((recipient, drop));
                    else if (ReferenceEquals(recipient, player))
                        (own ??= []).Add(drop);
                }
            }
            Exception? playerFault = null;
            if (shared is { Count: > 0 })
            {
                if (unscoped && (!GameEvents.AllowsLoot(player) || !player.HasClient))
                    RunInSourceArea(area => ScheduleSharedDrops(area, sourceGround, shared, 0));
                else
                {
                    try { await PresentDrops(player, shared); }
                    catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
                    {
                        playerFault = ex;
                    }
                }
            }
            if (personal is { Count: > 0 })
            {
                foreach (var (recipient, drop) in personal)
                {
                    var fault = await SendPersonalDropSafe(recipient, sourceArea, sourceGround, drop, captureTransport: ReferenceEquals(recipient, player));
                    playerFault ??= fault;
                }
            }
            if (own is { Count: > 0 })
            {
                try { await Private(player, () => PresentDrops(player, own)); }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
                {
                    playerFault ??= ex;
                }
            }
            if (playerFault is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(playerFault).Throw();
            return;
        }
        double clampedDelay = double.IsFinite(delaySeconds) && delaySeconds > 0 ? delaySeconds : 0;
        bool hasView = Program.ViewOf.Value is not null;
        var (batchSize, stepSeconds) = ChestAnimations.FountainStep(drops.Count, staggerSeconds, maxSpreadSeconds);
        int emittedBatchIndex = 0;
        for (int i = 0; i < drops.Count; i += batchSize)
        {
            int end = Math.Min(i + batchSize, drops.Count);
            List<(uint Id, WorldItemObject Item, string Log)>? sharedBatch = null;
            List<(uint Id, WorldItemObject Item, string Log)>? personalBatch = null;
            for (int j = i; j < end; j++)
            {
                var drop = drops[j];
                var (by, isShared) = sourceGround.Origin(drop.Id);
                if (by is Player owner && !GameEvents.AllowsLoot(owner)) continue;
                if (isShared) (sharedBatch ??= []).Add(drop);
                else if (unscoped || ReferenceEquals(by, player)) (personalBatch ??= []).Add(drop);
            }
            if (sharedBatch is not { Count: > 0 } && personalBatch is not { Count: > 0 }) continue;
            double when = clampedDelay + emittedBatchIndex++ * stepSeconds;
            if (sharedBatch is { Count: > 0 })
            {
                if (unscoped)
                {
                    RunInSourceArea(area => ScheduleSharedDrops(area, sourceGround, sharedBatch, when));
                }
                else if (when <= 0)
                {
                    if (hasView)
                    {
                        var previousView = Program.ViewOf.Value;
                        Program.ViewOf.Value = player;
                        try { await PresentDrops(player, sharedBatch); }
                        finally { Program.ViewOf.Value = previousView; }
                    }
                    else await PresentDrops(player, sharedBatch);
                }
                else await ChestAnimations.DropAfterOpen(player, when, viewer => PresentDrops(viewer, sharedBatch), personal: hasView);
            }
            if (personalBatch is { Count: > 0 })
            {
                if (!unscoped)
                {
                    if (when <= 0) await Private(player, () => PresentDrops(player, personalBatch));
                    else await ChestAnimations.DropAfterOpen(player, when, viewer => PresentDrops(viewer, personalBatch), personal: true);
                }
                else
                {
                    List<(uint Id, WorldItemObject Item, string Log)>? framedPersonal = null;
                    List<(Player Recipient, (uint Id, WorldItemObject Item, string Log) Drop)>? unframedPersonal = null;
                    foreach (var drop in personalBatch)
                    {
                        if (sourceGround.Origin(drop.Id).By is not Player recipient) continue;
                        if (recipient.HasClient && recipient.Frames.Running)
                            (framedPersonal ??= []).Add(drop);
                        else
                            (unframedPersonal ??= []).Add((recipient, drop));
                    }
                    if (framedPersonal is { Count: > 0 })
                    {
                        if (when <= 0)
                            RunInSourceArea(area => PublishPersonalDrops(area, sourceGround, framedPersonal));
                        else
                            RunInSourceArea(area => CommitAfter(area, when, here => PublishPersonalDrops(here, sourceGround, framedPersonal)));
                    }
                    if (unframedPersonal is { Count: > 0 })
                    {
                        if (when <= 0 || !sourceArea.Driven)
                        {
                            foreach (var (recipient, drop) in unframedPersonal)
                                await SendPersonalDropSafe(recipient, sourceArea, sourceGround, drop);
                        }
                        else
                        {
                            RunInSourceArea(area => CommitAfter(area, when, here =>
                            {
                                List<(uint Id, WorldItemObject Item, string Log)>? nowFramed = null;
                                List<(Player Recipient, (uint Id, WorldItemObject Item, string Log) Drop)>? stillUnframed = null;
                                foreach (var entry in unframedPersonal)
                                {
                                    if (entry.Recipient.HasClient && entry.Recipient.Frames.Running)
                                        (nowFramed ??= []).Add(entry.Drop);
                                    else
                                        (stillUnframed ??= []).Add(entry);
                                }
                                if (nowFramed is { Count: > 0 })
                                    PublishPersonalDrops(here, sourceGround, nowFramed);
                                if (stillUnframed is { Count: > 0 })
                                {
                                    if (CombatLifetime is { IsActive: true })
                                        _ = DeliverUnframedPersonalDropsAsync(here, sourceGround, stillUnframed);
                                    else
                                        foreach (var entry in stillUnframed)
                                            sourceGround.DeferViewChange(entry.Recipient, entry.Drop.Id, show: true);
                                }
                            }));
                        }
                    }
                }
            }
        }
    }

    static void PublishPersonalDrops(GameArea here, InstanceGround ground,
        List<(uint Id, WorldItemObject Item, string Log)> batch)
    {
        foreach (var (id, item, log) in batch)
        {
            var (by, shared) = ground.Origin(id);
            if (shared || by is not Player recipient) continue;
            if (recipient.Closed || recipient.LeavingArea || !ReferenceEquals(recipient.Area, here)
                || !recipient.HasClient || !recipient.Frames.Running || !recipient.Connection.CanReceiveArea) continue;
            if (here.Objects.Has(id) || here.Delta.HasCreateFor(id, recipient)
                || !ReferenceEquals(recipient.Instance?.Ground.Get(id), item)) continue;
            var create = InstanceEntities.CreateObject(id,
                InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
                GroundBlob(ground, id, item, justDropped: true));
            here.Delta.Add(id, create, log, AreaDelta.Kind.Create, only: recipient);
            here.Delta.Add(id, InstanceProtocol.EnterWakeZone(id), only: recipient);
        }
    }

    static async Task DeliverUnframedPersonalDropsAsync(GameArea area, InstanceGround ground,
        List<(Player Recipient, (uint Id, WorldItemObject Item, string Log) Drop)> batch)
    {
        try
        {
            for (int i = 0; i < batch.Count; i++)
            {
                var (recipient, drop) = batch[i];
                if (CombatLifetime is not { IsActive: true })
                {
                    for (int j = i; j < batch.Count; j++)
                        ground.DeferViewChange(batch[j].Recipient, batch[j].Drop.Id, show: true);
                    break;
                }
                await SendPersonalDropSafe(recipient, area, ground, drop);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[combat] delayed personal drop delivery failed: {ex.Message}");
        }
    }

    // An ordinary delay loses its continuation on rules unload. Finish the committed batch on
    // cancellation too, without retaining a connection or re-rolling its allocation.
    internal static void ScheduleSharedDrops(GameArea area, InstanceGround ground,
        List<(uint Id, WorldItemObject Item, string Log)> drops, double seconds)
    {
        void Publish()
        {
            foreach (var (id, item, log) in drops) RecordSharedDrop(area, ground, id, item, log);
        }

        if (!area.Driven) Publish();
        else CommitAfter(area, seconds, _ => Publish());
    }

    static async Task PresentSharedDrop(Player viewer, uint id, WorldItemObject item, string log, bool framed)
    {
        if (!ReferenceEquals(viewer.Instance.Ground.Get(id), item)) return;
        bool sent;
        try
        {
            sent = await SendWorldCreate(viewer, id, () => GroundItemPresentation(viewer, id, true, item, includeWake: false),
                log, wake: true);
        }
        catch (ObjectDisposedException) when (framed && viewer.Connection.WorldOutput.Closed) { sent = false; }
        if (sent)
        {
            if (!framed && viewer.Instance.PlayersSnapshot.Length > 1)
                ShareDrop(viewer, id, item, log, direct: true);
        }
        else ShareDrop(viewer, id, item, log);
    }

    // Presentation alone is repeatable: delayed drops may already have been shown on re-entry, or picked up.
    public static async Task PresentDrops(Player viewer, List<(uint Id, WorldItemObject Item, string Log)> drops)
    {
        bool framed = InAreaFrame(viewer);
        int i = 0;
        try
        {
            for (; i < drops.Count; ++i)
            {
                var (id, item, log) = drops[i];
                if (viewer.Area.Objects.Has(id) || !ReferenceEquals(viewer.Instance.Ground.Get(id), item)) continue;
                if (!viewer.Instance.Ground.Origin(id).Shared)
                    await Private(viewer, () => SendGroundItem(viewer, id, item, log, justDropped: true));
                // One admission in a running area. A direct send followed by a deferred broadcast
                // could also be replayed by a join in between.
                else if (!framed && viewer.Area.Driven && Program.ViewOf.Value == null && QuestKillCommitOutput == null)
                    ShareDrop(viewer, id, item, log);
                else await PresentSharedDrop(viewer, id, item, log, framed);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            for (int j = i; j < drops.Count; j++)
            {
                var (id, item, log) = drops[j];
                ShareDrop(viewer, id, item, log, direct: !framed && i == j);
            }
            throw;
        }
    }

    // A direct create is retained for later entrants, but only addressed to its sender. Share it with
    // the others, and any still unpresented drops with everyone, without rolling or allocating again.
    static void ShareDrop(Player viewer, uint id, WorldItemObject item, string log, bool direct = false)
    {
        if (Program.ViewOf.Value != null || QuestKillCommitOutput != null || !GameEvents.AllowsLoot(viewer)) return;
        var area = viewer.Area;
        var ground = viewer.Instance.Ground;
        var recipient = direct ? viewer : null;
        if (area.Driven && !area.Owned) area.Defer(Share);
        else Share(area);

        void Share(GameArea here) => RecordSharedDrop(here, ground, id, item, log, recipient);
    }

    static void RecordSharedDrop(GameArea area, InstanceGround ground, uint id, WorldItemObject item, string log,
        Player? directRecipient = null)
    {
        if (!ReferenceEquals(ground.Get(id), item) || !ground.Origin(id).Shared) return;
        bool retained = area.Objects.Has(id);
        if (retained && directRecipient is null) return;
        if (!area.Driven && directRecipient is null)
        {
            var retainedCreate = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
                GroundBlob(ground, id, item, justDropped: false));
            area.Objects.RecordSharedCreate(id, retainedCreate, log);
            return;
        }
        var except = retained ? directRecipient : null;
        var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(WorldItemObject.MetadataPath),
            GroundBlob(ground, id, item, justDropped: true));
        area.Delta.Add(id, create, log, AreaDelta.Kind.Create, except);
        area.Delta.Add(id, InstanceProtocol.EnterWakeZone(id), except: except);
    }
}
