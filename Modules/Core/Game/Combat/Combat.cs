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
                var (x, y) = player.Walk.Position(at);
                player.Walk.Order(x, y, at);
            }
            EndCycloneStages(player, started, at);
            SetChannelSkill(player, 0, at);
            StartPaidChannelRecovery(player, player.PaidChannel, at);
            player.PaidChannel = null;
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
    public static int AttackHitChanceAt(Player player, uint id, SpawnedMonster target, double at,
        AttackAccuracyProfile profile, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        AttackHitChanceAt(player, id, target, at, profile, playerStats, ownerAttack: true);

    static int AttackHitChanceAt(Player player, uint id, SpawnedMonster target, double at,
        AttackAccuracyProfile profile, IReadOnlyDictionary<uint, int>? playerStats, bool ownerAttack)
    {
        if (profile.CannotBeEvaded || profile.AlwaysHitsBurningEnemies && BurningTarget(player, target, at)) return 100;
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

    // A ground ranged shot reserves pacing, its action token and stationary walk together with the input-time gate.
    public static bool TryBeginRangedAttack(Player player, double requestedAt, double duration,
        ushort skill, ushort sequence, out (int Action, int X, int Y, SkillCriticalRoll CriticalRoll) started,
        int? walkAction = null)
    {
        started = default;
        using (ProjectileMutation(player))
        {
            double now = ProjectileWorldTime(player);
            if (player.Closed || player.LeavingArea || player.RageRetired || player.Paused || player.PlayerLife == 0
                || walkAction.HasValue && player.ActionCount != walkAction.Value
                || PlayerActionBlocked(player, requestedAt, now)
                || !AttackReadyAt(player, now, player.NextAttackAt, duration)) return false;
            requestedAt = Math.Max(requestedAt, player.ProjectileRuntime?.Runtime.Now / 120000d ?? requestedAt);
            player.NextAttackAt = AttackTiming.After(now, player.NextAttackAt, duration);
            int action = Interlocked.Increment(ref player.ActionCount);
            var (x, y) = player.Walk.Position(requestedAt);
            player.Walk.Order(x, y, requestedAt);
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
        foreach (var (candidate, range) in packet.Components)
            if (range.Min > most) { most = range.Min; type = candidate; }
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
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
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
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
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
            string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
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
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject;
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
        long extraIncreased = 0)
    {
        if (target.MaxLife == 0) return chance;
        double now = at ?? ProjectileWorldTime(player);
        if (!TargetStateModifiers.HasAnyCriticalModifier(playerStats, skillStats, spell, melee, includeFullLifeIncrease)
            && extraIncreased == 0 && MaimCriticalChanceMore(target, now) == 0)
            return chance;
        uint id = targetId ?? target.ObjectId;
        var state = TargetStateSnapshot.From(target, now, player.Id,
            blinded: Blinded(player, id, now),
            onConsecratedGround: id != 0 && EnemyOnConsecratedGround(player, id));
        var context = new TargetStateContext(Spell: spell, Melee: !spell && melee);
        var effects = TargetStateModifiers.Evaluate(in state, context, playerStats, skillStats,
            includeFullLifeCritIncrease: includeFullLifeIncrease);
        if (extraIncreased != 0)
            effects = effects with { CritChanceIncreased = ActorScale.Saturate(effects.CritChanceIncreased + extraIncreased) };
        if (effects.CritChanceIncreased == 0 && effects.BaseCritPermyriad == 0 && effects.CritChanceMoreFactor == 1.0)
            return chance;
        if (chance <= 0 && effects.BaseCritPermyriad <= 0) return chance;
        long Sum(uint key) => (long)playerStats.GetValueOrDefault(key) + (skillStats?.GetValueOrDefault(key) ?? 0);
        var weapons = WeaponProfileFor(player, activeSet: true);
        long baseInc = spell
            ? Sum(Stat.CriticalStrikeChancePlusPct) + Sum(Stat.SpellCriticalStrikeChancePlusPct)
                + (weapons.Staff ? Sum(Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingStaff) : 0)
                + (weapons.Bow ? Sum(Stat.GlobalCriticalStrikeChancePlusPctWhileHoldingBow) : 0)
                + (weapons.Shield ? Sum(Stat.CriticalStrikeChanceWhileWieldingShieldPlusPct) : 0)
            : AttackBaseCriticalStrike.IncreasedSum(weapons, Sum)
                + (melee && weapons.Unarmed ? AttackBaseCriticalStrike.UnarmedClawIncrease(Sum) : 0);
        return TargetStateModifiers.CriticalChance(chance, baseInc, in effects,
            CriticalProhibitedBy(playerStats, !spell, skillStats));
    }

    internal static int StunnedTargetCriticalMultiplier(SpawnedMonster target, int multiplier,
        IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int>? skillStats, double now)
    {
        if (!(target.FlinchUntil > now)) return multiplier;
        long bonus = (long)playerStats.GetValueOrDefault(Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies)
            + (skillStats?.GetValueOrDefault(Stat.CriticalStrikeMultiplierPlusVsStunnedEnemies) ?? 0);
        return ActorScale.Saturate(multiplier + bonus);
    }

    static bool SwingInReach(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) target, double reach) =>
        player.Walk.InReachOf(from, target, (int)reach, m.StopRange - 2);

    // The walk-up's max range: the weapon's range less one, as the client's action gives its MoveTo (0x141e95400: max
    // range +0x168() − 1, min range +0x158() − 1, each from 1 when 0; tolerance +0x180, precision +0x170; live
    // 2026-11-03: max range 10 for the Rusted Sword's 11, 119 for a bow's 120), as a monster's chase walk-up takes it.
    // The swing's hit still tests the whole range (+ 2).
    static int WalkUpRange(SkillCatalog.Unarmed weapon) => Math.Max(weapon.Range, 1) - 1;

    // Effective melee swing reach in cells: weapon/unarmed base range plus character and skill melee strike range bonuses.
    public static int MeleeSkillReach(Player player, SkillCatalog.Unarmed weapon, int effect,
        IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        if (!weapon.Melee) return weapon.Range;
        var ps = CharacterPlayerStats(player);
        int Val(uint k) => ps.GetValueOrDefault(k) + (skillStats?.GetValueOrDefault(k) ?? 0);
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
        if (OffhandWeaponFor(player) is not null) bonus += Val(Stat.MeleeRangePlusWhileDualWielding);
        else if (ActiveOffHand(player)?.Type?.Class == "Shield") bonus += Val(Stat.MeleeRangePlusWhileWieldingShield);
        if (Val(Stat.MeleeRangePlusWhileAtLeast5EnemiesNearby) is int nearbyBonus and not 0
            && HasAtLeastNearbyHostileEnemies(player, 5, Slayer.NearbyRadius))
            bonus += nearbyBonus;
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
            if (m is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }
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
                double reach = MeleeAreaSwingReach(player, weapon, gem.Effect, stats,
                    MeleeSkillReach(player, weapon, gem.Effect, stats), hand);
                return !GroundAttackWalks(stop, aim, reach);
            }
            // A blocked or cancelled approach can end short of the aim. Only pay and release from an admissible cell.
            if (!TryBeginSkillCooldownUse(player, use.SkillId, gem.Effect, CooldownForSkill(player, use.SkillId), false,
                () => { }, out var cooldownUse, actionToken: action, admit: ReachedAim))
                return;
            bool projectileRuntime = UsesProjectileRuntime(gem.Effect);
            if (projectileRuntime) _ = CastGemSkill(player, use.SkillId, stop, aim,
                sequence: use.Slot, actionToken: action, cooldownUse: cooldownUse);
            bool acknowledged = false;
            await SendWorldRecords(player, player.Id, () => [InstanceProtocol.ActionStarted(player.Id, stop.X, stop.Y,
                aim.X, aim.Y, use.SkillId, use.Slot, use.Flags), InstanceProtocol.ActionEnded(player.Id)],
                $"0x01ab player skill 0x{use.SkillId:x4} {gem.Name} at ({aim.X}, {aim.Y}) from ({stop.X}, {stop.Y}) after its walk-up (t={AreaTime(player):0.000})",
                still: () => acknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
                    () => cooldownUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, action)));
            if (acknowledged) await SendNativeCooldownRefresh(player);
            if (!projectileRuntime && acknowledged) _ = CastGemSkill(player, use.SkillId, stop, aim,
                sequence: use.Slot, actionToken: action, cooldownUse: cooldownUse);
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
        if (m.OwnerId is not null) return;
        int projectileEpoch;
        projectileEpoch = player.ProjectileEpoch;
        // Dual wielding: this use's hand (AttackHands, from the client's sequence) gives its weapon, time and hit.
        var hand = DefaultAttackHand(player, use.Sequence);
        var weapon = HandWeapon(player, hand);
        var weaponTriggers = CaptureWeaponHitTriggers(player, use.SkillId, hand, weapon);
        TriggerGhostCannonsOnAttackLocked(player, hand, weapon, null, m.Walk.Position(AreaTime(player)), AreaTime(player));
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
            action = Interlocked.Increment(ref player.ActionCount);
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
        inReach = shootInPlace || SwingInReach(player, m, stop, target, weapon.Range + 2);
        LockstepAttackOver(player, action);
        if (!inReach)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{use.TargetId:x} out of reach: {Dist(stop, target):0.0} > {weapon.Range}");
            return;
        }
        bool cryExerted;
        NotePlayerAttack(player);
        var distiller = await ConsumeMasterDistillerAsync(player, channelled: false,
            still: () => PlayerActionCurrent(player, action));
        RecordUsedSkillLocked(player, begun);
        player.RecentEvents.Record("attacked", begun);
        RecordFanaticismAttack(player, begun);
        bool eligibleWarcry = weapon.Melee && !ranged && !ConsumeAmbush(player, weapon, criticalRoll);
        var warcries = eligibleWarcry ? CryOf(player) : null;
        cryExerted = warcries is not null && IntimidatingCryExerts(player) > 0;
        bool consumeWarcry = warcries is not null && HasMeleeWarcryExerts(warcries, strike: true, slam: false)
            && !ExertedAttackKeepsCountLocked(player);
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
                use.Sequence, use.TargetId, ProjectileWorldTime(player), exertedTargets: ancestralTargets);
        if (memoryBuff is not null)
            await SendWorldRecord(player, player.Id, memoryBuff, $"0x01c1 player buff skill_location_memory for skill 0x{use.SkillId:x4}");
        // The hit lands at the attack animation's contact keyframe (data/animation-contacts.json), not a fixed half: the
        // client stretches the clip to the attack time, so the blood and the weapon impact sound line up with the swing.
        double contact = DefaultAttackContactDelay(player, duration, here, stop, departedAt, arrive, use.Sequence);
        await AreaDelay(player, started ? Math.Max(0, begun + contact - AreaTime(player)) : contact);
        await WhilePaused(player);
        // One use, one Fortification, one Rage gain and one once-per-use charge roll, whichever of its hits lands first.
        bool fortified = false, raged = false, primaryCharged = false;
        var splashOrigins = weapon.Melee ? new List<(uint SourceId, (int X, int Y) At)>(1) : null;
        if (!await HitTarget(use.TargetId, m, target)) return;
        List<(uint Id, SpawnedMonster M, (int X, int Y) At)> extras;
        double now2 = AreaTime(player);
        extras = [.. spirit.Where(id => player.Area.Monsters.TryGetValue(id, out var s) && !s.Dead && s.Life > 0)
            .Select(id => (id, player.Area.Monsters[id], player.Area.Monsters[id].Walk.Position(now2)))];
        // The previous location's strike: the monster nearest it within the weapon's reach (a single-target hit, as the
        // default attack's own).
        if (echo?.Centre is { } echoAt && player.Area.MonstersNear(echoAt, weapon.Range).Where(e => e.Key != use.TargetId && !spirit.Contains(e.Key) && e.Value.Hostile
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
                            && sm.Walk.Position(splashNow) is var smAt
                            && MeleeSplash.InRange(splash.Radius, Dist(smAt, splashAt), LivingCollision.Size(sm))
                            && MeleeArcSight(player, splashAt, smAt))
                            splashTargets.Add((sid, sm, smAt));
                foreach (var (sid, sm, smAt) in splashTargets)
                    if (!await HitTarget(sid, sm, smAt, splash.More, isSplash: true)) return;
            }
        }

        // One hit of this swing on one monster: accuracy, block, impale, crit and on-hit as the target's own. False when a
        // later action replaced the swing.
        async Task<bool> HitTarget(uint targetId, SpawnedMonster m, (int X, int Y) target,
            double splashDamageMore = 1, bool isSplash = false)
        {
            uint life;
            bool stageStarts = false;
            // Existing impales trigger one separate reflected hit and consume one remaining hit each. The actual
            // direct physical roll may then store a new instance; it never consumes that new instance itself.
            double stored, impaleStored;
            int impaleStacks, damage;
            byte hitCode = 0;
            bool impaled, critical;
            string? resistance;
            List<byte[]>? ignited = null, bled = null;
            string igniteLog = "", bleedLog = "";
            StunHit stun;
            SpawnedMonster.NativeKnockback? nativeKnockback = null;
            using (ProjectileMutation(player))
            {
                if (m.Life == 0) return true;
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
                var defaultDamageStats = defaultExertedIncreased == 0 && distiller.PhysicalAsChaosPct == 0 ? playerStats
                    : WithDefaultAttackDamageBonuses(playerStats, defaultExertedIncreased, distiller.PhysicalAsChaosPct);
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
                double contactAt = AreaTime(player);
                if (m.Effects[Stat.BaseCannotBeDamaged] > 0
                    || MapEssences.ProximityShieldBlocksLocked(player, m, null)
                    || MonsterProximityShieldBlocksLocked(player, m, null))
                    return true;
                var effectiveAccuracy = AccuracyAgainst(player, targetId, contactAt, accuracy);
                int hitChance = AttackHitChanceAt(player, targetId, m, contactAt, effectiveAccuracy, playerStats);
                if (!effectiveAccuracy.CannotBeEvaded && !m.AttackEvasion.Hits(hitChance, contactAt, player.AttackAccuracyRandom))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{targetId:x} evaded ({hitChance}% chance to hit)");
                    return true;
                }
                if (MonsterBlocks(m, AreaRng(player), spell: false, now: contactAt, skill: ownPenetration, attacker: playerStats, playerId: player.Id, weapon: weapon))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} attack on 0x{targetId:x} ({m.Label}) blocked");
                    QueueMonsterTempestShieldLocked(player, m, AreaTime(player));
                    return true;
                }
                if (!isSplash) splashOrigins?.Add((targetId, m.Walk.Position(contactAt)));
                var pen = Penetration.Of(playerStats, Stats, attack: true, ownPenetration, weapon.LocalSources);
                var resistanceMods = HitResistMods(playerStats, ownPenetration, weapon.LocalSources);
                var hit = prehit.Hit;
                if (weapon.Melee)
                    hit = WithMeleeProximityLocked(player, playerStats, ownPenetration, m, hit, contactAt);
                var hitRolls = HitRollsFor(playerStats);
                var damageRoll = WithExertedAttackRollModifiers(hitRolls.WithoutDamageScaling(), cryExerted,
                    defaultTotalWarcries, playerStats, ownPenetration).ForWeapon(weapon.LocalSources).Against(m, contactAt);
                damageRoll = WithAilmentDoubleDamage(damageRoll, player.Id, m, contactAt, playerStats);
                long criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, ownPenetration);
                var ownRolled = GameEvents.WithOutgoingDamage(player, playerStats, m,
                    damageRoll.RollBeforeCritical(hit, AreaRng(player), criticalDoubleDamage));
                var hallowingFlame = AddHallowingFlameDamageLocked(player, m, ref ownRolled, contactAt);
                int defaultExertedBaseCrit = ActorScale.Saturate((long)ExertedAttackBonusCritPermyriad(defaultTotalWarcries, playerStats, ownPenetration)
                    + criticalRoll.AmbushBaseCrit);
                int defaultCritChance = TargetStateCriticalChance(player, m, CriticalChanceOn(player, targetId,
                    HandAttackCriticalChance(player, hand, playerStats, defaultExertedBaseCrit, extraIncreasedCrit: distiller.CriticalChancePct),
                    AttackCriticalChanceVsBlinded(player, playerStats, release: false, hand, defaultExertedBaseCrit, extraIncreasedCrit: distiller.CriticalChancePct),
                    AttackCriticalChanceVsGround(player, playerStats, release: false, hand, defaultExertedBaseCrit, extraIncreasedCrit: distiller.CriticalChancePct),
                    applyTargetStateFactors: false),
                    playerStats, ownPenetration, spell: false, includeFullLifeIncrease: true, at: contactAt, targetId: targetId, melee: weapon.Melee);
                critical = RollCriticalStrike(player, WeaponCriticalChanceOverride(defaultCritChance, weapon.LocalSources),
                        ownPenetration, skillRoll: criticalRoll)
                    && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
                ownRolled = damageRoll.CompleteCriticalMultiplier(ownRolled, AreaRng(player), critical, criticalDoubleDamage);
                ownRolled = HitRollModifiers.RestrictCriticalDamage(ownRolled, critical, playerStats, ownPenetration);
                if (exertedMore != 1) ownRolled = ownRolled.Scale(exertedMore);
                long weaponMultiplier = (long)AttackCriticalMultiplier(player, playerStats)
                    + (weapon.OffHand ? OffHandAbyssCriticalMultiplier(playerStats) : 0)
                    + ClawDaggerCriticalBonus(weapon, playerStats, ownPenetration) + criticalRoll.AmbushCritMultiplier;
                double at = ProjectileWorldTime(player);
                int sourceCriticalMultiplier = StunnedTargetCriticalMultiplier(m, CriticalMultiplierWithWeapon(
                    CriticalHitMultiplier(weaponMultiplier, playerStats, ownPenetration), m, weapon.LocalSources),
                    playerStats, ownPenetration, at);
                int criticalMultiplier = CriticalMultiplierOn(m, sourceCriticalMultiplier, at, playerStats, ownPenetration);
                int witheredElemental = WitheredElementalHitTaken(m, player.Id, at, playerStats);
                int overwhelmPhys = TargetStateModifiers.OverwhelmPhysicalPct(playerStats, ownPenetration, weapon.LocalSources, attack: true);
                bool cannotSuppress = TargetStateModifiers.CannotBeBlockedOrSuppressed(m, at, player.Id, playerStats, ownPenetration);
                (damage, resistance, var mitigated, var takenRules) = ResolveMonsterHit(m, ownRolled, critical, attack: true, at, resistanceMods,
                    PenetrationAgainst(player, targetId, at, pen),
                    damageRoll.InvertsResistance(AreaRng(player)), AreaRng(player), additionalElementalTakenPct: witheredElemental,
                    overwhelmPhysicalReduction: overwhelmPhys, cannotSuppress: cannotSuppress);
                if ((damage > 0 || m.Impale.Stacks > 0) && AvoidsMonsterHit(m)) return true;
                if (hallowingFlame is not null) ConsumeHallowingFlameLocked(player, m, hallowingFlame, contactAt);
                if (m.Hostile && !m.Invulnerable) QueueMonsterColdThornsLocked(player, m, contactAt);
                hitCode = HitCode(mitigated);
                if (critical) damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
                if (splashDamageMore != 1) damage = (int)Math.Floor(damage * Math.Max(0, splashDamageMore));
                int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: false, at, damage, takenRules);
                var defaultTaken = MonsterTakenComponents(m, mitigated, spell: false, at, takenRules);
                int directDamage = damage;
                LeechOnHitTargetLocked(player, m, defaultTaken, damage,
                    MasteryMechanics.WithClawHandGain(
                        HitLeechSources(playerStats, true, ownPenetration, weapon.LocalSources, weapon.Melee),
                        playerStats, weapon, hand == AttackHand.Off),
                    targetId, critical);
                (damage, stored, impaled) = WithImpaleHitLocked(player, m, damage, ownRolled, critical,
                    ActorScale.Saturate((long)sourceCriticalMultiplier + LifeCriticalMultiplier(m, playerStats, ownPenetration)),
                    WeaponImpaleRules(playerStats, Stats, attack: true, ownPenetration, weapon, critical, melee: weapon.Melee), splashDamageMore);
                if (impaled) player.RecentEvents.Record("impaled", at);
                impaleStacks = m.Impale.Stacks;
                impaleStored = m.Impale.BonusAt(at);
                var fortificationDamage = RawFortificationDamage(ownRolled, critical, criticalMultiplier);
                var fortifySkill = WithStrikeFortifySkillStat(playerStats, ownPenetration, weapon.Melee);
                bool fortifiedThisHit = !fortified && (fortified = FortificationOnDamageLocked(player, m, fortificationDamage,
                    weapon.Melee, playerStats, fortifySkill, weaponClass: weapon.ItemClass));
                if (fortifiedThisHit) AfterFortificationGainLocked(player, playerStats);
                stun = OwnerStun(player, m, damage, mitigated, weapon.Melee, spell: false, critical, playerStats, ownPenetration,
                    weaponClass: weapon.ItemClass ?? "")
                    with { FortificationDamage = fortificationDamage, Fortified = fortifiedThisHit };
                {
                    var priorStun = stun.OnStunDuration;
                    bool twoHandedMeleeStun = m.Hostile && IsTwoHandMeleeClass(weapon.ItemClass);
                    stun = stun with
                    {
                        OnStunDuration = seconds =>
                        {
                            priorStun?.Invoke(seconds);
                            player.RecentEvents.Record("stunned_an_enemy", at);
                            if (twoHandedMeleeStun) player.RecentEvents.Record(StatConditions.StunnedWithTwoHandedMeleeWeapon, at);
                        }
                    };
                }
                uint lifeBefore = m.Life;
                var rampageSource = RampageOnMeleeHitLocked(player, m, weapon.Melee, playerStats);
                int afterShell = AbsorbSomaticShell(m, damage, ref chaosDamage, contactAt, bypassesShell: false);
                int afterWard = AbsorbMonsterWardLocked(player.Area, m, afterShell, ref chaosDamage, contactAt);
                int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, m, afterWard, chaosDamage, contactAt);
                (m.Life, stageStarts) = TakeOwnerHitLocked(player, m, lifeDamage,
                    Cull.Of(playerStats, ownPenetration, critical, spell: false).WithWeapon(weapon.LocalSources), rampageSource, playerStats);
                ReplicaHallowOnHitLocked(player, m, contactAt, playerStats);
                ApplyMonsterReflectToPlayerLocked(player, targetId, m, defaultTaken, directDamage, critical, at,
                    playerStats, ownPenetration);
                ApplyPunishmentOnHitLocked(player, m, contactAt);
                AlchemistChargeOnHitLocked(player, m, contactAt);
                NonUniqueFlaskChargeOnHitLocked(player, m, playerStats, contactAt);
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
                CaptureAttackKillExplosionLocked(m, playerStats, wand: weapon.ItemClass == "Wand");
                if (stageStarts)
                {
                    CommitBossStage(player, targetId, m, ProjectileWorldTime(player));
                    stageStarts = false;
                }
                life = m.Life;
                if (weapon.Melee)
                {
                    if (life == 0) FortificationOnMeleeKillLocked(player, m, playerStats, ownPenetration);
                    GainValourFromMeleeLocked(player, m, life == 0, at, playerStats);
                    if (life > 0 && m.Hostile && !m.Invulnerable)
                        HallowOnMeleeHit(player, m, skill: null, now: at, playerStats);
                    if (GoreShockwaveForHit(player, playerStats) is { } gore)
                        TriggerGoreShockwaveLocked(player, gore, m.Walk.Position(at), at);
                }
                m.PlayerHitAt = AreaTime(player);
                RecordOwnerEnemyHitLocked(player, m, m.PlayerHitAt);
                // The "recently" stats (issue #504): hit an enemy, and crit with it when the roll was a critical one.
                player.RecentEvents.RecordHit(m.PlayerHitAt, critical, attack: true);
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
                bool preCursed = m.HasCurses && m.Curses.HasActive(at);
                AilmentsOnHitLocked(player, targetId, m, mitigated, spell: false, critical, criticalMultiplier, playerStats,
                    WithWeaponHandDebuffStats(ownPenetration, playerStats, weapon.LocalSources, offHand: hand == AttackHand.Off),
                    at, AreaRng(player), poison: prehit.Poison,
                    maceOrSceptreContact: MaceOrSceptreContact(weapon.ItemClass, weapon.LocalSources),
                    blind: WithWeaponHandBlind(BlindHitInput.Capture(playerStats, weaponLocal: weapon.LocalSources), playerStats, ownPenetration, hand == AttackHand.Off),
                    attackGains: AttackAilmentGains.Capture(playerStats, attack: true),
                    projectileDamage: false, projectileFreezeChance: 0, meleeAttack: weapon.Melee,
                    weaponWitherChance: weapon.LocalSources?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                    meleeStrike: weapon.Melee,
                    weaponAllDamageChills: MasteryMechanics.WeaponAllDamageCanChill(playerStats, ownPenetration, spell: false, weapon));
                MasteryMechanics.OnHitChargeBuffsLocked(player, playerStats, ownPenetration, m, spell: false, attack: true, at, AreaRng(player));
                if (critical) TryDeathmarkedLocked(player, m, at, playerStats);
                nativeKnockback = TakeNativeKnockbackLocked(m);
                if (life > 0 && prehit.Ignite.CanIgnite(ownRolled)
                    && IgniteOnHitLocked(player, targetId, m, prehit.Ignite,
                        critical, at, AttackAilmentGains.Capture(playerStats, attack: true), out _,
                        playerIgnite: true, ownIgnite: true, playerStats: playerStats, skillStats: ownPenetration,
                        cursedBeforeHit: preCursed) is { } packets)
                    (ignited, igniteLog) = (packets, IgnitedLog(targetId, m, critical, at));
                bool physicalBleedHit = ownRolled[DamageType.Physical].Max > 0;
                if (life > 0 && (physicalBleedHit || CanAggravateBleed(prehit.Bleed, m, at)
                        || (defaultTotalWarcries > 0 && MasteryMechanics.ExertedAggravateChance(playerStats, ownPenetration) > 0))
                    && BleedOnHitLocked(player, targetId, m, prehit.Bleed, critical, at,
                        BleedReflected(playerStats), playerOwned: true, playerStats: playerStats, skillStats: ownPenetration,
                        cursedBeforeHit: preCursed, physicalHit: physicalBleedHit, attackHit: true, exerted: defaultTotalWarcries > 0) is { } cut)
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
                    RecordWeaponContactLocked(player, at, weaponContactSource, critical && m.Hostile);
                    if (m.Hostile)
                        RecordWeaponHitEventsLocked(player, m.PlayerHitAt, hand, weapon.ItemClass, weapon.LocalSources, critical);
                }
                if (weaponTriggers is not null) ReleaseWeaponHitTriggers(player, weaponTriggers, m, at, critical);
                TriggerGloveEnchantsOnHitLocked(player, m, attack: true, critical, at);
                TriggerItemElementalOnHitLocked(player, m, attack: true, critical, at, melee: weapon.Melee);
                if (critical) ItemMinionsOnWeaponCriticalLocked(player, weaponContactSource, m, at);
                if (life == 0) RecordTinctureKill(m, TinctureKillBonusFor(player, playerStats, hand));
                if (player.TinctureEffects.AnyEffective)
                    TinctureOnWeaponHitLocked(player, playerStats, m, lifeBefore, at, AreaRng(player),
                        meleeWeapon: weapon.Melee && weapon.ItemClass is not null);
                if (m.Hostile && !m.Invulnerable) ReflectAttackSelfHitLocked(player, playerStats, at, ownPenetration, critical);

                void ReflectAttackSelfHitLocked(Player owner, IReadOnlyDictionary<uint, int> stats, double time,
                    IReadOnlyDictionary<uint, int>? attackStats, bool wasCritical) =>
                    Game.ReflectAttackSelfHitLocked(owner, stats, time, attackStats, wasCritical, WeaponReflectedPhysical(weapon.LocalSources));
            }
            ChargesOnHit(player, m, critical, spell: false, primary: !primaryCharged);
            primaryCharged = true;
            if (critical) _ = GainFlaskChargesOnCrit(player);   // the hit landed
            if (critical) await MaybeCreateProfaneGround(player, target);
            // At 0 the client's Life tick (0x141e70730) stops notifying its listeners, so the mini life bar would keep the last
            // value: hide it with the stat its listener watches (hide_mini_life_bar).
            if (life == 0)
                { SetStats(player, targetId, [(Stat.HideMiniLifeBar, 1)]); Note($"0x01b3 monster 0x{targetId:x} hide_mini_life_bar = 1"); }
            // The hit reaction: one of the rig's TakeHit clips and its SoundEvent (0x1b2).
            await SendFlinch(player, targetId, m, stun, log: true);
            // The hit result for the client's damage/effect pipeline (0x1af): the client applies the hit locally (the target's
            // blood, the weapon impact sound "bonk") and 0x1b1 stays authoritative on life. flags 0x4201 is the real server's
            // player-melee hit (bit 0 hit, 0x200 damage, 0x4000 attack), kind 0x03 = action hit with hit data, the angle drives
            // the directional blood.
            var order = HitOrder(player, player.Id);
            ushort hitFlags = (ushort)(0x4201 | (critical ? 0x0020 : 0));
            byte hitKind = 0x03, hitAngle = HitAngle(target.X - stop.X, target.Y - stop.Y);
            ApplyNativeKnockback(nativeKnockback, ref hitFlags, ref hitKind, ref hitAngle, out ushort hitU3c, out ushort hitU3e);
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionHit(player.Id, use.Sequence, targetId,
                    flags: hitFlags, kind: hitKind, code: hitCode,
                    angle: hitAngle, u3c: hitU3c, u3e: hitU3e, orderKey: order.Key, checkpoint: order.Hit),
                $"0x01af player hit on monster 0x{targetId:x} (sequence 0x{use.Sequence:x4})");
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
        internal MonsterIgnites.Settings? WeaponIgnite { get; init; }

        internal AreaSkillDamageProfile ScaleSweepIgnite(double factor) => this with
        {
            Ignite = RepeatAilment(Ignite, factor),
            WeaponIgnite = WeaponIgnite is { } weapon ? RepeatAilment(weapon, factor) : null,
        };
    }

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
        int per = get(Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinal);
        if (per > 0)
        {
            int cap = get(Stat.SupportRecentIgnitesIgniteDamagePerRecentIgnitePlusPctFinalMaximum);
            int recent = RecentlyIgnitedCount(player, ProjectileWorldTime(player));
            settings = settings.ScaleDamage(ControlledBlazeIgniteFactor(per, cap, recent));
        }
        return WithOverheat(player, skillId,
            WithIgniteSpread(settings, playerStats, SupportedSkill(player, skillId).Stats, spell: false, hand));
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
        return WithOverheat(player, skillId, BleedSettings(rows, hand, get, weapon?.LocalSources, melee, inputs.WieldingBow, player: player));
    }

    static MonsterPoisons.Settings SupportedHandPoison(Player player, ushort skillId, bool spell, string hand,
        IReadOnlyDictionary<uint, int> playerStats, SkillCatalog.Unarmed? weapon,
        SupportedHitInputs inputs, long additionalIncreased)
    {
        if (spell || hand == "main_hand")
            return SupportedPoison(player, skillId, spell, playerStats, weapon, additionalIncreased, inputs);
        var get = SupportedAilmentStats(player, skillId, playerStats, inputs);
        var rows = SupportedAilmentRowsFrom(inputs, hand, additionalIncreased, capturePoisonAgainstVines: true);
        return WithOverheat(player, skillId, PoisonSettingsFrom(rows, hand, get, weapon?.LocalSources, player: player));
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

    static AreaSkillDamageProfile WithSwingWeaponIgnite(AreaSkillDamageProfile profile,
        MonsterIgnites.Settings main, MonsterIgnites.Settings? off, bool mainInflicts, double mainMore, double dualMore)
    {
        var source = mainInflicts ? main : off.GetValueOrDefault();
        return profile with
        {
            Ignite = profile.Ignite with { Guaranteed = false },
            WeaponIgnite = source.ScaleDamage((mainInflicts ? mainMore : 1) * dualMore) with { Guaranteed = true },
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
        var merged = main.Seconds > 0 ? main : second;
        if (merged.Seconds <= 0) return MonsterPoisons.Settings.None;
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
            Min = (main.Min * mainMore + second.Min) * dualMore,
            Max = (main.Max * mainMore + second.Max) * dualMore,
            CriticalMin = (main.CriticalMin * mainMore + second.CriticalMin) * dualMore,
            CriticalMax = (main.CriticalMax * mainMore + second.CriticalMax) * dualMore,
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
            weapon.Melee && HasMeleeCloseRangeIncrease(Get) && InCloseRange(player, target, at),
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
        var poison = DefaultAttackPoisonForContact(player, playerStats, weapon, ailmentIncrease, conversion, rating, tsEffects,
            contact.FreshPoisonIncrease, contact.PoisonDotMultiplierPlus);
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
    public static async Task CastOn(Player player,
        InstanceTransfer.UseSkillOnObject use, SpawnedMonster m, double requestedAt)
    {
        if (m.OwnerId is not null) return;
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == use.SkillId);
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
        if (gem.Name is not null && !thrown && !IsTotemSkill(player, use.SkillId)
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
                range = MeleeSkillReach(player, weapon, gem.Effect, stats);
                admitReach = MeleeAreaSwingReach(player, weapon, gem.Effect, stats, range, swingHand);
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
                    action = Interlocked.Increment(ref player.ActionCount);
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
            if (!SwingInReach(player, m, stop, target, admitReach))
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
        bool immediateAttack = gem.Name is not null && !thrown && !IsTotemSkill(player, use.SkillId)
            && SkillsFor(player).IsAttack(gem.Effect) && (!SkillsFor(player).IsMovement(gem.Effect)
                || shieldCharge || IsConsecratedPath(SkillsFor(player).EffectId(gem.Effect))
                || SkillsFor(player).ActionHash(gem.Effect) == FlickerStrike.Action);
        if (immediateAttack && !AttackReady(player, use.SkillId, gem.Effect, gem.Level, out double immediateAttackSeconds, use.Sequence))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x}: ignored, the previous attack is still running (attack time {immediateAttackSeconds:0.00} s) (t={AreaTime(player):0.000})");
            return;
        }
        double castAt = AreaTime(player);
        int castAction = 0;
        (int X, int Y) aim = default, stand = default, landing = default;
        bool moves = gem.Name is not null && !shieldCharge && LandsAtAim(player, gem.Effect);
        if (gem.Name is not null && IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            (int X, int Y) dashAim;
            dashAim = m.Walk.Position(ProjectileWorldTime(player));
            if (!TryCommitDashUse(player, use.SkillId, gem.Effect, dashAim, out var dashUse, requestedAt, flags: use.Flags))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{use.SkillId:x4} {gem.Name}: Dash refused before object admission");
                return;
            }
            if (!await CastGemSkill(player, use.SkillId, dashUse!.From, dashAim,
                    use.TargetId, use.Sequence, dashReceipt: dashUse)) return;
            bool dashAcknowledged = false;
            await SendWorldRecords(player, player.Id, () =>
                [InstanceProtocol.ActionStarted(player.Id, dashUse.From.X, dashUse.From.Y, dashAim.X, dashAim.Y,
                    use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), InstanceProtocol.ActionEnded(player.Id)],
                $"0x01ab player skill 0x{use.SkillId:x4} {gem.Name} on 0x{use.TargetId:x}: accepted Dash from " +
                $"({dashUse.From.X}, {dashUse.From.Y}) to ({dashUse.To.X}, {dashUse.To.Y}) (t={dashUse.AcceptedAt:0.000})",
                still: () => dashAcknowledged = dashUse.ConfirmNativeUse(player));
            if (!dashAcknowledged) return;
            await SendNativeCooldownRefresh(player);
            ResyncAfter(player, MovementSeconds(player, gem.Effect, gem.Level, use.SkillId), gem.Name);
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
            double t = ProjectileWorldTime(player);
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
        void StartCast()
        {
            bool lockstep = player.Connection.LockstepClient;
            castAt = travelAt ?? leap?.At ?? ProjectileWorldTime(player);
            double actionAt = lockstep && player.Connection.LockstepFrame is { } frame ? frame.Start : castAt;
            if (lockstep) StepWalkers(player, actionAt);
            AdvanceShieldChargeForUse(player, actionAt, immediateAttack);
            if (chargeBonus == 0) EndShieldChargeIfInterrupted(player);
            castAction = Interlocked.Increment(ref player.ActionCount);
            aim = m.Walk.Position(actionAt);
            double walkAt = flicker && !lockstep ? Math.Max(requestedAt, actionAt) : actionAt;
            stand = player.Walk.Position(walkAt);
            if (chargeBonus == 0)
            {
                if (lockstep) player.Walk.Cancel(actionAt);
                else player.Walk.Order(stand.X, stand.Y, flicker ? walkAt : castAt);
                player.Walk.Face(stand, aim);
            }
            // A movement skill aimed at a monster travels as one aimed at the ground does.
            if (leap is not null) CommitLeapSlam(player, leap);
            else if (flicker && flickerTo is { } to)
            {
                (aim, landing, flickers, struckId) = (to.At, to.Landing, true, to.Id);
                player.Walk.Teleport(landing.X, landing.Y, walkAt);
                player.Walk.Face(landing, aim);
            }
            else if (resolvedTravel && travelTo is { } fd)
            {
                (aim, landing) = fd;
                player.Walk.Teleport(landing.X, landing.Y, castAt);
                player.Walk.Face(stand, aim);
            }
            else if (moves && chargeBonus == 0)
            {
                landing = MovementLanding(player, gem.Effect, stand, aim, use.SkillId, use.Flags);
                player.Walk.Teleport(landing.X, landing.Y, castAt);
            }
        }
        CooldownUseTicket? spellUse;
        bool admitted;
        if (leapSkill)
            admitted = TryBeginAttackUse(player, use.SkillId, gem.Effect, requestedAt,
                _ => StartCast(), out spellUse,
                at => (leap = PlanLeapSlam(player, use.SkillId, gem.Effect, m.Walk.Position(at), at)) is not null);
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
                : illusoryWarp ? () =>
                {
                    double t = ProjectileWorldTime(player);
                    return IllusoryWarpLanding(player, player.Walk.Position(t), m.Walk.Position(t)) is not null;
                } : null);
        if (!admitted)
        {
            if (noFlickerTarget) await FlickerRefused(player, gem.Name!, flickerFrom);
            else if (ambush) await SendPlayerMana(player, "Ambush: skill refused, cost back");
            else if (ravenous) await SendPlayerMana(player, "Ravenous: skill refused, cost back");
            else if (detonateDead) await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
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
            shieldCharge ? start => startCharge = start : null, use.SkillId, stand, aim,
            use.TargetId, sequence: use.Sequence, actionToken: spellUse?.ActionToken ?? castAction, cooldownUse: spellUse,
            swingAt: immediateSwingAt, leap: leap, movedByCast: movedByCast) : null;
        if (shieldCharge && !await spellTask!) return;
        if (spellTask is { IsCompletedSuccessfully: true, Result: false }) return;
        byte[][] ActionRecords()
        {
            Interlocked.Exchange(ref startCharge, null)?.Invoke();
            return [InstanceProtocol.ActionStarted(player.Id, stand.X, stand.Y, aim.X, aim.Y,
                use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId), InstanceProtocol.ActionEnded(player.Id)];
        }
        bool Acknowledge() => spellAcknowledged = SkillAcknowledgementAllowed(player, gem.Effect, use.SkillId,
            () => spellUse?.CommitNativeUse(player, use.SkillId) ?? PlayerActionCurrent(player, castAction));
        bool predictedLeap = PredictsLeapSlam(player, SkillsFor(player).EffectId(gem.Effect), use.Sequence);
        string acknowledgement = $"{(predictedLeap ? "0x01ac predicted Leap Slam acknowledged" : "0x01ab player skill")} 0x{use.SkillId:x4} cast on monster 0x{use.TargetId:x} ({m.Label}) from ({stand.X}, {stand.Y}) to ({aim.X}, {aim.Y}), flags 0x{use.Flags:x4} (t={castAt:0.000})";
        if (predictedLeap)
            await Send(player, [], acknowledgement, still: Acknowledge,
                atGate: () => LeapSlamAcknowledgement(player, [.. ActionRecords().SelectMany(p => p)]));
        else
            await SendWorldRecords(player, player.Id, ActionRecords, acknowledgement, still: Acknowledge);
        if (shieldCharge && !spellAcknowledged) return;
        if (flickers && spellAcknowledged)
        {
            await FlickerArt(player, gem.Gem, stand, landing);
            await SendWorldRecord(player, player.Id, InstanceProtocol.Teleport(player.Id, landing.X, landing.Y),
                $"0x01b7 {gem.Name} to ({landing.X}, {landing.Y}) for the monster at ({aim.X}, {aim.Y}) (t={castAt:0.000})");
        }
        if (flicker && spellAcknowledged) await GrantFlickerSpeed(player, use.SkillId);
        if (spellAcknowledged && movedByCast && flameDash)
        {
            await SendWorldRecord(player, player.Id,
                FlameDashGroundSegment(player, use.SkillId, gem.Effect, use.Sequence, stand, landing),
                $"0x02c8 Flame Dash burning ground ({stand.X}, {stand.Y}) -> ({landing.X}, {landing.Y})");
            PlaceFlameDashGround(player, stand, landing, use.SkillId, gem.Effect, castAt);
        }
        if (spellAcknowledged) await SendNativeCooldownRefresh(player);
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
            return CurrentLocked(player);
        }

        public bool CurrentLocked(Player player) =>
            ReferenceEquals(Player, player) && CurrentGameRules && ReferenceEquals(Lifetime, CombatLifetime)
            && player.ProjectileActive(ProjectileEpoch) && player.PlayerLife > 0 && !player.Paused
            && player.PendingTransfer is null && player.ActionCount == ActionToken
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
            if (!CurrentGameRules || player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0
                || player.Paused || InTown(player) || requestedAt is double asked
                    && PlayerActionBlocked(player, asked, AreaTime(player)))
                return false;
            var source = CurrentDashSourceLocked(player, skillId, effect, out var supported);
            if (source is null) return false;
            var cooldown = CooldownPlan(player, supported, CharacterPlayerStats(player));
            int key = CooldownKey(player, effect, skillId);
            double acceptedAt;
            if (player.Connection.LockstepClient && player.Connection.LockstepFrame is { } frame)
            {
                StepWalkers(player, frame.Start);
                acceptedAt = frame.Start;
            }
            else
                acceptedAt = ProjectileWorldTime(player);
            if (!TryDashLanding(player, effect, aim, out var from, out var to, acceptedAt, skillId, flags)) return false;

            if (cooldown is not { } plan || !CanPaySkillCost(player, skillId)) return false;
            var state = CooldownStateLocked(player, key, plan, acceptedAt);
            if (!state.Ready
                || acceptedAt < player.SkillReadyAt.GetValueOrDefault(key))
                return false;
            var peers = SharedCooldownPeers(player, effect, key, plan, acceptedAt);
            if (!PayMana(player, skillId, out uint manaCost, out uint lifeCost)) return false;

            // Nothing below can refuse: payment, cooldown use, action, displacement and recents are one commit.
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
            int action = beginAction ? Interlocked.Increment(ref player.ActionCount) : player.ActionCount;
            if (beginAction) player.Walk.Order(from.X, from.Y, acceptedAt);
            player.Walk.Teleport(to.X, to.Y, acceptedAt);
            PhaseRunOnSkillUse(player, skillId);
            WitheringStepOnSkillUse(player, skillId);
            RecordAcceptedGemUseAt(player, effect, to, acceptedAt, manualSkill: skillId);
            if (player.ProjectileRuntime is { Active: true } stormRuntime) stormRuntime.StormOrbOnLightningUse(effect, acceptedAt);
            if (CastingSpell(player, effect) && !SkillsFor(player).IsInstant(effect))
                RecordNonInstantSpellUseLocked(player, effect, acceptedAt);
            double dashDuration = SkillsFor(player).CastTimeMs(effect) / 1000.0 / PlayerActionFactor(player);
            RecordActiveSkillImmunity(player, action, supported.Stats, acceptedAt, dashDuration);
            receipt = new(player, CombatLifetime!, skillId, effect, source.Identity, action, player.ProjectileEpoch,
                acceptedAt, from, to, state, state.UseVersion, manaCost, lifeCost)
            {
                SharedUses = sharedUses,
                CooldownReset = cooldownReset,
                ResetBaseMilliseconds = cooldownReset ? plan.BaseMilliseconds : 0,
            };
            return true;
        }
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
        if (!receipt.Current(player)) return false;
        if (receipt.PublishPayment() && (receipt.ManaCost > 0 || receipt.LifeCost > 0))
            await SendSkillCost(player, receipt.LifeCost,
                $"0x01b1 player cost {player.PlayerMana} mana, {player.PlayerLife} life " +
                $"(-{receipt.ManaCost} mana, -{receipt.LifeCost} life for Dash) (t={receipt.AcceptedAt:0.000})");
        if (!receipt.Current(player) || !receipt.Complete()) return false;
        if (SkillsFor(player).IsTravel(receipt.Effect))
            {
                if (!receipt.CurrentLocked(player)) return false;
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

    static async Task<bool> CastGemSkillWithAdmission(Player player, Action<Action>? onShieldChargeReady,
        ushort skillId, (int X, int Y) from, (int X, int Y) to, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, bool locationInstant = false,
        DashUseReceipt? dashReceipt = null, double? swingAt = null, LeapSlam.Use? leap = null, Action? instantBuffStart = null,
        bool movedByCast = false)
    {
        int action = actionToken ?? player.ActionCount;
        int recoveryGeneration = 0;
        int? channelGeneration = null;
        VaalUseReservation? vaalUse = null;
        SupportedGem? beastCompanion = null;
        PlacedCastAdmission? placedAdmission = null;
        SupportedGem? paidIntensity = null, paidMomentum = null;
        GhorrCast? pactSpell = null;
        BeidatCast? beidatSpell = null;
        using var castScope = new PlayerStatScope(player);
        var momentumTravel = player.Walk.ObserveTravel(AreaTime(player));
        var baseSkill = BaseSupportedSkill(player, skillId);
        if (SkillsFor(player).EffectId(baseSkill.Effect) is TwisterEffect or CatStealthCryEffect or KineticAnomalyEffect
            or ThunderburstEffect or FleshrendEffect or HydrosphereTriggeredEffect or TornadoTriggeredEffect
            || IsCrucibleWeaponTriggerEffect(SkillsFor(player).EffectId(baseSkill.Effect))) return false;
        if (actionToken is not null && (player.ActionCount != action || player.ElementalAilments.ActionFactor(AreaTime(player)) == 0 || player.HitRecovery.Active(AreaTime(player)))) return false;
        if (VaalArcticArmourActive(player, AreaTime(player)) && cooldownUse?.Instant != true && !locationInstant
            && !SkillsFor(player).IsInstant(baseSkill.Effect)) return false;
        if (!TryCapturePlacedCastAdmissionLocked(player, skillId, out placedAdmission)) return false;
        if (InTown(player) || player.PlayerLife == 0) return false;
        // Direct callers do not go through the action handler that already reserves placed-skill cooldowns.
        if (actionToken is null && cooldownUse is null && !locationInstant && placedAdmission is { } placement
            && CooldownForSkill(player, skillId) is { } placedCooldown
            && !TryBeginSkillCooldownUse(player, skillId, placement.Effect, placedCooldown, false, () => { },
                out cooldownUse, requestedAt: AreaTime(player),
                admit: () => PlacedCastAdmissionCurrent(player, placement) && GemSkillInstanceDisabled(player, placement.Effect, skillId) is null))
            return false;
        await EndGracePeriod(player, action: true);
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gem.Name is null) return false;
        if (VaalArcticArmourActive(player, AreaTime(player)) && cooldownUse?.Instant != true && !locationInstant
            && !SkillsFor(player).IsInstant(gem.Effect)) return false;
        if (!PlacedCastFamilyCurrent(player, skillId, placedAdmission)) return false;
        if (IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            if (dashReceipt is null)
            {
                if (cooldownUse is not null || !TryCommitDashUse(player, skillId, gem.Effect, to, out dashReceipt,
                        beginAction: false))
                    return false;
            }
            if (dashReceipt is null || !dashReceipt.Matches(skillId, gem.Effect)) return false;
            return await PublishDashUse(player, dashReceipt);
        }
        bool Current()
        {
            return !player.Closed && !player.LeavingArea && !player.RageRetired && player.PlayerLife > 0
                && (cooldownUse?.Current(player) ?? (actionToken is null || PlayerActionCurrent(player, action)))
                && (vaalUse is null || VaalAdmissionCurrent(player, vaalUse))
                && (channelGeneration is not int generation || ChannelCurrent(player, skillId, action, generation));
        }
        // The placement's own gate: upstream's model (the polling wait, SourceCurrent(), the lifetime checks) is kept
        // whole, and the one clause it must NOT inherit is the action token. That wait is 0.6-1.0 s and the client lets
        // the player act long before it is over, so PlayerActionCurrent's `conn.ActionCount == action` cancelled
        // placements whose mana had already been paid (live 2026-11-09: six of seven casts). "The player acted" is not
        // "the placement skill went away". What still cancels a placement is everything else: the skill's own cooldown
        // ticket and Vaal admission here, and inside PlaceTotem the combat lifetime, SourceCurrent() (the gem's host,
        // supports and physical identity), CurrentGameWork, death, an area change and a closed connection. With no
        // cooldown ticket this predicate is therefore true, and those checks are what hold the placement honest: it is
        // not unconditional, it just no longer dies because the player moved.
        bool TotemPlacementCurrent()
        {
            return !player.Closed && !player.LeavingArea && !player.RageRetired
                && (cooldownUse?.Current(player, ignoreAction: true) ?? true)
                && (vaalUse is null || VaalAdmissionCurrent(player, vaalUse))
                && (channelGeneration is not int generation || ChannelCurrent(player, skillId, action, generation));
        }
        if (!Current()) return false;
        if (gem.Name is not null && !ProjectilePathAvailable(player, skillId, gem.Effect)) return false;
        if (locationInstant && (gem.Name is null || !InstantLocationSkill.Supported(SkillsFor(player), gem.Effect))) return false;
        bool spell = CastingSpell(player, gem.Effect);
        int? spellCastMs = spell ? CastMs(player, gem.Effect, skillId) : null;
        if (spell && spellCastMs is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: invalid cast duration (no effect or mana cost)");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (invalid cast duration, cost back)");
            return false;
        }
        // Shared backstop for actor restrictions and gem requirements, before cooldown/payment/effect admission.
        if (GemSkillInstanceDisabled(player, gem.Effect, skillId) is { } disabled)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {disabled} (disabled)");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (disabled skill, cost back)");
            return false;
        }
        if (gem.Name is not null && SelfBuffRefused(player, gem.Effect, skillId) is { } refused)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {refused}");
            return false;
        }
        if (gem.Name is not null && AilmentBearerRefused(player, gem.Effect) is { } ailmentBearerRefused)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {ailmentBearerRefused}");
            return false;
        }
        if (SkillsFor(player).EffectId(gem.Effect) == AmbushEffect)
        {
            using var mutation = ProjectileMutation(player, advance: false);
            double now = ProjectileWorldTime(player);
            if (cooldownUse is not { Reserved: false } || spellCastMs is not int duration
                || FindAmbushTarget(player, gem.Effect, targetId, to, now) is not { } target) return false;
            RecordSpellWindup();
            return ScheduleAmbush(player, skillId, gem.Effect, target, duration, action, swingAt, Current);
        }
        // A placed cast (trap, mine) looks for its corpse at the trigger point, and a cost paid when the cooldown use was
        // accepted is already spent: both keep the release's own check.
        SpawnedMonster? plannedCorpse = null;
        if (gem.Name is not null && placedAdmission is null && cooldownUse?.Paid is null
            && !TryPlanSummonCorpse(player, skillId, gem.Effect, to, targetId, out plannedCorpse))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: no corpse in reach");
            await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
            return false;
        }
        // Detonate Dead finds its corpse only at release, after the cost is paid: refuse
        // before payment when no usable corpse is in reach of the aim (or any cascade area).
        // Totem, trap and mine casts, prepaid cooldown uses, and committed Vaal uses keep
        // their own admission / release check.
        if (gem.Name is not null && placedAdmission is null && cooldownUse?.Paid is null
            && SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null
            && !IsTotemSkill(player, skillId)
            && DetonateDeadEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            bool inReach;
            using (ProjectileMutation(player, advance: false))
                inReach = DetonateDeadCorpseInReachLocked(player, skillId, gem.Effect, from, to, targetId, ProjectileWorldTime(player));
            if (!inReach)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: no corpse in reach");
                await SendPlayerMana(player, $"0x01b1 player mana {player.PlayerMana} (no corpse, nothing paid)");
                return false;
            }
        }
        (uint Id, SpawnedMonster Corpse)? ravenousCorpse = null;
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == RavenousEffect)
        {
            using (ProjectileMutation(player, advance: false))
                ravenousCorpse = FindRavenousCorpseLocked(player, to, targetId);
            if (ravenousCorpse is null)
            {
                await SendPlayerMana(player, "Ravenous: no usable corpse");
                return false;
            }
        }
        BodyswapDestination? corporealTarget = null;
        if (SkillsFor(player).EffectId(gem.Effect) == CorpseBodyswapEffect && placedAdmission is null
            && !IsTotemSkill(player, skillId))
        {
            using (ProjectileMutation(player, advance: false))
            {
                double now = ProjectileWorldTime(player);
                corporealTarget = FindCorpseBodyswapTarget(player, gem.Effect, player.Walk.Position(now), to, targetId, now);
            }
            if (corporealTarget is null)
            {
                await SendPlayerMana(player, "Bodyswap: no valid target");
                return false;
            }
        }
        if (IsSummonBeastialCompanionEffect(SkillsFor(player).EffectId(gem.Effect)))
        {
            beastCompanion = SupportedSkill(player, skillId);
            if (beastCompanion.Effect != gem.Effect
                || !BeastCompanionAdmissionCurrent(player, beastCompanion, skillId))
                return false;
        }
        SpawnedMonster? bodyswapTarget = null;
        if (SkillsFor(player).EffectId(gem.Effect) == BodyswapSacrificeEffect
            && placedAdmission is null && !IsTotemSkill(player, skillId)
            && (bodyswapTarget = BodyswapSacrificeTarget(player, from, to, targetId, AreaTime(player))) is null)
        {
            await SendPlayerMana(player, "Bodyswap of Sacrifice: no valid target");
            return false;
        }
        bool vaalCast = SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is not null;
        if (placedAdmission is { } placedPreflight && (!PlacedCastAdmissionCurrent(player, placedPreflight)
            || placedPreflight.Mine && cooldownUse?.Paid is null
                && !CanReserveMineThrow(player, skillId, SupportedSkill(player, skillId))))
            return false;
        if (vaalCast && (vaalUse = ExecuteVaalUse(player, skillId, gem.Effect)) is null)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: no executable paid Vaal admission");
            return false;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == ApproachingFlamesEffect
            && (InTown(player) || SupportedSkill(player, skillId).WornGrant is not { EffectId: ApproachingFlamesEffect } flameSource
                || !FlameSourceCurrent(player, flameSource)))
            return false;
        bool shieldCharge = gem.Name is not null && ShieldChargeBonusPct(player, skillId, gem.Effect) != 0;
        if (cooldownUse is null && RetaliationOpportunity(SkillsFor(player).EffectId(gem.Effect)) is not null
            && !TryBeginSkillCooldownUse(player, skillId, gem.Effect, CooldownForSkill(player, skillId),
                instant: false, () => { }, out cooldownUse, actionToken)) return false;
        // Eligible uses arrive with their one original preflight reservation. Never reserve again after an await.
        if (cooldownUse is not null)
        {
            if (!cooldownUse.TryExecute(player, gem.Effect)) return false;
            if (!cooldownUse.Instant)
            {
                if (UsesProjectileRuntime(gem.Effect) || leap is not null || shieldCharge) ProjectilesFor(player)
                    .Enqueue(() => SendNativeCooldownRefresh(player));
                else await SendNativeCooldownRefresh(player);
            }
            if (!Current()) return false;
        }
        else if (gem.Name is not null && CooldownForSkill(player, skillId) is not null)
            return false;
        // Multi-use and unsupported cooldown mechanics retain their existing raw-deadline behavior.
        else if (gem.Name is not null && SkillsFor(player).CooldownMs(gem.Effect, gem.Level) is int cooldown and > 0)
        {
            double now = AreaTime(player), readyAt;
            int key = CooldownKey(player, gem.Effect, skillId);
            readyAt = player.SkillReadyAt.GetValueOrDefault(key);
            if (now >= readyAt)
            {
                player.SkillReadyAt[key] = now + cooldown / 1000.0;
                player.SingleUseCooldowns.Remove(key);
            }
            if (now < readyAt)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: on cooldown for {(readyAt - now) * 1000:0} ms more");
                return false;
            }
        }
        if (gem.Name is not null && BannerAuraRow(SkillsFor(player).EffectId(gem.Effect)) != 0)
        {
            var (accepted, activated) = await ToggleBanner(player, skillId, Current);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, to, activated, skillId);
            }
            return accepted;
        }
        if (gem.Name is not null && CooldownTriggerController(SkillsFor(player).EffectId(gem.Effect)) != 0)
        {
            var (accepted, activated) = await ToggleCooldownTrigger(player, skillId, Current);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, to, activated, skillId);
            }
            return accepted;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == ApproachingFlamesEffect)
        {
            var (accepted, activated) = await ToggleApproachingFlames(player, skillId, Current);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, to, activated, skillId);
            }
            return accepted;
        }
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == UnhingeEffect)
            return await ToggleUnhinged(player, skillId, gem.Effect, Current);
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == MadnessEffect)
        {
            var (accepted, activated) = await ToggleMadnessWithActivation(player, skillId, gem.Effect, Current, cooldownUse);
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, to, activated, skillId);
            }
            return accepted;
        }
        // An attack gem swings with the weapon's attack time, like the default attack (see Attack): while the button is held
        // the client keeps aiming it, and every use used to pay its cost and start a swing (live 2026-10-25: Holy Strike on
        // the right mouse button, twelve swings a second at 6 mana each). The timer is shared with the default attack, so
        // two attacks cannot start at once either.
        // Paid Vaal admission already reserved this swing atomically with its cost, before the native echo.
        if (cooldownUse?.Attack is { } admittedAttack
            && (admittedAttack.Skill != skillId || cooldownUse.Effect != gem.Effect)) return false;
        double? reservedNextAttackAt = null;
        DoubleStrikePairs? doubleStrikePairs = null;
        // A trapped or mined attack is a throw: it neither waits for the weapon's attack time nor reserves it.
        if (vaalUse is null && cooldownUse?.Attack is null && gem.Name is not null
            && !IsTotemSkill(player, skillId) && SkillsFor(player).IsAttack(gem.Effect)
            && PlacedKind(SupportedSkill(player, skillId)) is { Trap: false, Mine: false })
        {
            double duration = ShieldWeapon(player, skillId) is { } shieldWeapon
                ? SupportedOffHandAttackSeconds(player, skillId, shieldWeapon)
                : PreBypassOrAttackSeconds(player, skillId, sequence, cooldownUse, starting: true);
            double now = swingAt ?? AreaTime(player), next;
            bool ready;
            next = player.NextAttackAt;
            ready = AttackReadyAt(player, now, next, duration);
            if (ready)
            {
                reservedNextAttackAt = next;
                player.NextAttackAt = AttackTiming.After(now, next, duration);
            }
            if (!ready)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: ignored, {next - now:0.000} s before the next attack (t={now:0.000})");
                return false;
            }
        }
        // A link gem (Soul Link …) links its target at the end of its cast; it has no upfront cost, only its cost over time.
        void RecordSpellWindup()
        {
            if (actionToken is null || locationInstant || placedAdmission is not null
                || SkillsFor(player).IsInstant(gem.Effect) || SkillsFor(player).IsChannelled(gem.Effect)
                || IsTotemSkill(player, skillId)) return;
            double now = AreaTime(player);
            var supportedStats = SupportedSkill(player, skillId).Stats;
            if (spellCastMs is > 0)
            {
                double duration = spellCastMs.Value / 1000d * (1d + SpellRepeats(player, skillId, gem.Effect));
                if (CharacterPlayerStats(player).GetValueOrDefault(Stat.AvoidInterruptionWhileCastingPct) > 0)
                    SpellWindups.AddOrUpdate(player, new(action, player.ActionInterruptionGeneration, player.ProjectileEpoch,
                        now + duration));
                double contact = spellCastMs.Value / 1000d
                    * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
                RecordActiveSkillImmunity(player, action, supportedStats, now, duration, contact);
            }
            else if (SkillsFor(player).IsAttack(gem.Effect))
            {
                double attackSeconds = SupportedAttackSeconds(player, skillId, sequence);
                double contact = GemAttackContactDelay(player, gem.Effect, attackSeconds, out _, out _);
                RecordActiveSkillImmunity(player, action, supportedStats, now, attackSeconds, contact);
            }
        }
        if (gem.Name is not null && IsLinkSkill(player, gem.Effect))
        {
            RecordSpellWindup();
            if (!await CastLink(player, skillId, gem.Effect, targetId, Current)) return false;
            TryTriggerBrineTorrent(player, skillId, gem.Effect, to, AreaTime(player));
            return true;
        }
        if (placedAdmission is null && !vaalCast && gem.Name is not null && PlacedKind(SupportedSkill(player, skillId)) is { Trap: false, Mine: false }
            && SkillsFor(player).EffectId(gem.Effect) != BloodSacramentEffect
            && SupportedReservationCost(player, skillId) is { } reservation)
        {
            if (!Current()) return false;
            bool accepted;
            bool activated = true;
            string? effectId = SkillsFor(player).EffectId(gem.Effect);
            if (StanceCatalog.IsSource(effectId))
            {
                if (cooldownUse?.Stance is not { } stanceUse) return false;
                accepted = await PublishStanceUse(player, stanceUse, gem.Name);
            }
            else if (effectId == PetrifiedBlood.EffectId)
            {
                activated = !player.PetrifiedBlood.Active;
                accepted = await TogglePetrifiedBlood(player, skillId, gem.Effect, gem.Name, reservation,
                    SupportedSkill(player, skillId).Level, SupportedSkill(player, skillId).Quality);
            }
            else if (IsCraftedAspectEffect(effectId))
            {
                activated = !CraftedAspectActive(player, effectId!);
                accepted = await ToggleCraftedAspect(player, skillId, gem.Effect, gem.Name, reservation);
            }
            else if (effectId == ThirstForBloodEffect)
            {
                activated = !ThirstForBloodActive(player);
                accepted = await ToggleThirstForBlood(player, skillId, gem.Effect, gem.Name, reservation);
            }
            else
            {
                activated = effectId == "TemporalRift" || !player.Auras.ContainsKey(skillId);
                accepted = await ToggleAura(player, skillId, gem.Effect, gem.Name, reservation,
                    SupportedSkill(player, skillId).Level, SupportedSkill(player, skillId).Quality);
                if (accepted) RecordAcceptedGemUse(player, gem.Effect, to, activated, skillId);
                return accepted;
            }
            if (accepted)
            {
                if (activated) { PhaseRunOnSkillUse(player, skillId); WitheringStepOnSkillUse(player, skillId); }
                RecordAcceptedGemUse(player, gem.Effect, to, activated, skillId);
            }
            return accepted;
        }
        (int X, int Y) dashFrom = default, dashTo = default;
        bool dash = gem.Name is not null && IsDashMovementEffect(SkillsFor(player).EffectId(gem.Effect));
        if (dash)
        {
            if (!TryDashLanding(player, gem.Effect, to, out dashFrom, out dashTo)) return false;
        }
        SkillCriticalRoll? criticalRoll = vaalUse?.CriticalRoll;
        int skillLifePaid = 0;
        PlayerStatScope? postPaymentScope = null;
        try
        {
        if (gem.Name is not null && !vaalCast)
        {
            uint cost, lifeCost;
            bool paid;
            int? channelWalk = ChannelWalkPercent(player, skillId, gem.Effect);
            {
                if (!Current()) return false;
                if (dash && !TryDashLanding(player, gem.Effect, to, out dashFrom, out dashTo)) return false;
                // Reuse the freshly built payment snapshot through SendSkillCost and LaunchProjectileForUse when
                // lifeCost == 0 (no Corrupting Fever / life-spent stat change), avoiding 2-3 redundant stat rebuilds.
                postPaymentScope = new PlayerStatScope(player, fresh: true);
                var paymentGem = SupportedSkill(player, skillId);
                if (placedAdmission is { } admission)
                {
                    if (!PlacedCastAdmissionCurrentLocked(player, admission, paymentGem)) return false;
                }
                else
                {
                    var currentKind = PlacedKind(paymentGem);
                    if (currentKind.Trap || currentKind.Mine) return false;
                }
                // A cooldown use paid when it was accepted (TryBeginCooldownUseCore) is not paid again.
                if (cooldownUse?.Paid is { } prepaid)
                    (paid, cost, lifeCost, skillLifePaid) = (true, prepaid.Mana, prepaid.Life, cooldownUse.SkillLifePaid);
                else
                {
                    if (placedAdmission is { Mine: true } && !CanReserveMineThrow(player, skillId, paymentGem))
                        return false;
                    paid = PayMana(player, skillId, out cost, out lifeCost, out skillLifePaid);
                }
                if (paid && dash) player.Walk.Teleport(dashTo.X, dashTo.Y, ProjectileWorldTime(player));
                if (paid)
                {
                    bool stunImmuneUntilContact = paymentGem.Stats.GetValueOrDefault(Stat.SkillCannotBeStunnedBeforeContactPoint) != 0;
                    if (placedAdmission is null && stunImmuneUntilContact && !IsTotemSkill(player, skillId))
                    {
                        double activeAt = AreaTime(player);
                        double duration = locationInstant ? FrameSeconds
                            : spellCastMs is int castMs && castMs > 0 ? castMs / 1000d : SupportedAttackSeconds(player, skillId);
                        double until = activeAt + Math.Max(FrameSeconds, duration);
                        var skills = SkillsFor(player);
                        if (skills.IsWarcry(gem.Effect))
                            until = activeAt + WarcryCastSeconds(player, gem.Effect, AreaPlayerStats(player), paymentGem.Stats);
                        else if (!locationInstant && skills.IsAttack(gem.Effect))
                            until = (swingAt ?? cooldownUse?.Attack?.At ?? activeAt)
                                + GemAttackContactDelay(player, gem.Effect, SupportedAttackSeconds(player, skillId, sequence), out _, out _);
                        else if (!locationInstant)
                            until = activeAt + duration * Animations.SpellAreaRelease(skills.ClassFor(player.Character.ClassRow).AnimatedObject);
                        RetaliationWindups.AddOrUpdate(player, new(action, player.ActionInterruptionGeneration,
                            player.ProjectileEpoch, until));
                    }
                    RecordSpellWindup();
                    if (!locationInstant && placedAdmission is null)
                    {
                        if (spell)
                        {
                            pactSpell = TakeGhorrSpell(player, skillId, paymentGem);
                            beidatSpell = TakeBeidatSpell(player, skillId, paymentGem);
                        }
                        if (paymentGem.Stats.GetValueOrDefault(Stat.VirtualSkillGainsIntensity) != 0) paidIntensity = paymentGem;
                        if (paymentGem.Stats.GetValueOrDefault(Stat.SupportMomentumMaxStacks) > 0
                            && !IsTotemSkill(player, skillId)) paidMomentum = paymentGem;
                    }
                    criticalRoll = CaptureSkillCriticalRoll(player, skillId, cooldownUse?.ForcedCritical == true);
                    // Reserve the whole paid use before cost publication can yield to another held input.
                    if (placedAdmission is null && !IsTotemSkill(player, skillId) && SkillsFor(player).IsAttack(gem.Effect)
                        && !SkillsFor(player).IsChannelled(gem.Effect) && !shieldCharge)
                    {
                        double? pairBase = reservedNextAttackAt ?? cooldownUse?.Attack?.At;
                        if (pairBase is double previous && SkillsFor(player).EffectId(gem.Effect) == "DoubleStrikeAltY")
                            doubleStrikePairs = BeginDoubleStrikeUse(player, skillId, paymentGem, sequence,
                                cooldownUse?.Attack?.At ?? swingAt ?? AreaTime(player), previous);
                        if (doubleStrikePairs is null)
                            ReserveMeleeRepeats(player, skillId, PreBypassOrAttackSeconds(player, skillId, sequence, cooldownUse, starting: false));
                    }
                }
                if (paid && cost > 0)
                    RecordPaidBowAttackLocked(player, skillId, paymentGem, cost, to);
                if (paid && beastCompanion is { } beast)
                    QueueBeastCompanionLocked(player, beast, skillId, actionToken);
                // The native Holy Flame skill is tagged Channel for the totem's payload. Its owner places it with a
                // single cast. Starting an owner channel would tie the placement to the input that movement clears.
                if (paid && Supports.Of(gem.Effect)?.Types.Contains(47) == true && !IsTotemSkill(player, skillId))
                {
                    bool bladeFlurry = IsBladeFlurry(player, gem.Effect);
                    bool chargedDash = IsChargedDash(player, gem.Effect);
                    lock (LevelUpdatesFor(player).Gate)
                    {
                        channelGeneration = BeginPaidChannel(player, skillId, gem.Effect, action, sequence);
                        DeferPaidChannelCooldown(player, paymentGem, cooldownUse);
                        if (player.PaidChannel is { } paidChannel)
                            CaptureChannelHitSupport(player, paidChannel, paymentGem, ItemsOf(player));
                        if (IsDivineIre(player, gem.Effect))
                            BeginDivineIre(player, skillId, sequence, paymentGem, channelGeneration.Value, action, to);
                        if (IsStormbind(player, gem.Effect))
                            BeginStormbind(player, paymentGem, gem, sequence, channelGeneration.Value, action, to, cost);
                        string? aimedEffect = SkillsFor(player).EffectId(gem.Effect);
                        if (aimedEffect == WitherEffect)
                            WitherChannels.AddOrUpdate(player, new(skillId, channelGeneration.Value, to));
                        if (IsAimedPulseEffect(aimedEffect))
                            AimedPulseChannels.AddOrUpdate(player, new(skillId, channelGeneration.Value, to)
                            {
                                Incinerate = IsIncinerate(aimedEffect) ? BeginIncinerate(player, paymentGem, action) : null,
                                StormBurst = IsStormBurst(aimedEffect)
                                    ? BeginStormBurst(player, skillId, sequence, paymentGem, action) : null,
                            });
                        if (IsFlameblast(aimedEffect))
                            BeginFlameblast(player, paymentGem, skillId, action, channelGeneration.Value, sequence, to);
                        if (IsDeathWish(aimedEffect))
                            BeginDeathWish(player, paymentGem, skillId, action, channelGeneration.Value, sequence);
                        if (bladeFlurry)
                            BeginBladeFlurry(player, paymentGem, skillId, action, channelGeneration.Value, sequence, to);
                        if (chargedDash)
                            BeginChargedDash(player, paymentGem, skillId, sequence, action, channelGeneration.Value,
                                player.Walk.Position(AreaTime(player)), to, AreaTime(player));
                        if (paidMomentum is { } channelMomentum)
                        {
                            GainMomentumOnUse(player, skillId, channelMomentum, action, channelGeneration, AreaTime(player));
                            paidMomentum = null;
                        }
                        bool walkChanges = channelWalk is not null || player.ChannelMovement.Skill != 0;
                        player.ChannelMovement = channelWalk is int walkPercent ? (skillId, walkPercent) : default;
                        BeginCycloneStages(player, skillId, paymentGem, action, channelGeneration.Value, AreaTime(player));
                        if (walkChanges) player.ApplyMovementSpeed();
                    }
                    player.LastLockstepChannelAim = null;
                    player.LockstepChannelAimPending = HeldLockstepAimedChannel(player);
                    if (bladeFlurry || chargedDash
                        || GolemStat(SupportedSkill(player, skillId).Stats, Stat.CastWhileChannellingTimeMs) > 0)
                        BeginChannelTriggers(player, ProjectilesFor(player), skillId,
                            action, player.ChannelGeneration, to, AreaTime(player));
                }
                // Capture at paid admission, before output or release scheduling can catch up other hits.
                recoveryGeneration = player.ActionInterruptionGeneration;
            }
            if (!paid)
            {
                if (reservedNextAttackAt is double prevNext) player.NextAttackAt = prevNext;
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: not enough mana or life " +
                    $"({player.PlayerMana} < {cost}, {player.PlayerLife} life for {lifeCost})");
                return false;
            }
            if (cost > 0 || lifeCost > 0)
            {
                if (lifeCost > 0) { postPaymentScope?.Dispose(); postPaymentScope = null; }
                if (UsesProjectileRuntime(gem.Effect) || leap is not null || shieldCharge) ProjectilesFor(player)
                    .Enqueue(() => SendSkillCost(player, lifeCost, $"skill cost paid: {gem.Name}"));
                else await SendSkillCost(player, lifeCost,
                    $"0x01b1 player cost {player.PlayerMana} mana, {player.PlayerLife} life (-{cost} mana, -{lifeCost} life for {gem.Name}) (t={AreaTime(player):0.000})");
            }
        }
        if (gem.Name is not null && placedAdmission is null) ChargesOnSkillUse(player, gem.Effect, vaalCast);
        if (vaalCast)
        {
            recoveryGeneration = vaalUse!.RecoveryGeneration;
            if (Current()) RecordSpellWindup();
            await PublishVaalUse(player, vaalUse);
        }
        if (!Current() || gem.Name is not null && GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null)
        {
            AbortStartedChannel(player, channelGeneration);
            return false;
        }
        if (!PlacedCastFamilyCurrent(player, skillId, placedAdmission))
        {
            AbortStartedChannel(player, channelGeneration);
            return false;
        }
        if (!locationInstant && gem.Name is not null && placedAdmission is null)
        {
            if (RecordAcceptedGemUse(player, gem.Effect, to, manualSkill: skillId) is { } origin)
                from = origin;
            if (player.PlayerLife == 0)
            {
                AbortStartedChannel(player, channelGeneration);
                return true;
            }
            if (player.ProjectileRuntime is { Active: true } stormRuntime)
            {
                lock (LevelUpdatesFor(player).Gate)
                    if (stormRuntime.HasStormOrb(player.Id) && !IsTotemSkill(player, skillId))
                        stormRuntime.StormOrbOnLightningUse(gem.Effect, AreaTime(player));
            }
            if (spell && cooldownUse?.Instant != true && !SkillsFor(player).IsInstant(gem.Effect)
                && !IsTotemSkill(player, skillId))
                RecordNonInstantSpellUseLocked(player, gem.Effect, AreaTime(player));
            NoteGemAttackUse(player, skillId, gem.Effect, to);
            if (!vaalCast && !IsTotemSkill(player, skillId) && IsTawhoaEligibleSkill(player, gem.Effect))
                using (ProjectileMutation(player, advance: false))
                    TryTriggerTawhoasChosenLocked(player, skillId, from, to, targetId, ProjectileWorldTime(player));
            PhaseRunOnSkillUse(player, skillId);
            WitheringStepOnSkillUse(player, skillId);
        }
        var distiller = !locationInstant && gem.Name is not null
            ? await ConsumeMasterDistillerAsync(player,
                channelled: SkillsFor(player).IsChannelled(gem.Effect) && !IsTotemSkill(player, skillId),
                still: () => Current() && (placedAdmission is not null || actionToken is null || PlayerActionCurrent(player, action)))
            : MasterDistillerBonus.None;
        using var distillerScope = distiller.Any ? new MasterDistillerScope(new(player, skillId, distiller)) : null;
        using var pactScope = pactSpell is null ? null : new GhorrCastScope(pactSpell);
        using var beidatScope = beidatSpell is null ? null : new BeidatCastScope(beidatSpell);
        var intensity = CaptureIntensityCast(player, skillId, paidIntensity);
        using var intensityScope = intensity is null ? null : new IntensityScope(intensity);
        bool CompleteSupportedUse(bool accepted)
        {
            if (!accepted) return false;
            intensity?.Complete();
            if (paidMomentum is { } momentum)
            {
                double now = AreaTime(player);
                bool movedDuringUse = movedByCast || (leap is not null && leap.Landing != leap.From)
                    || player.Walk.ObserveTravel(now) != momentumTravel;
                GainMomentumOnUse(player, skillId, momentum, action, channelGeneration, now, movedDuringUse);
            }
            return true;
        }
        if (beastCompanion is not null) return true;
        if (channelGeneration is not null)
        {
            if (!Current()) { AbortStartedChannel(player, channelGeneration); return false; }
            if (SupportedChannelSeconds(player, skillId) is not double interval)
            { AbortStartedChannel(player, channelGeneration); return false; }
            double firstInterval = IsSnipe(gem.Effect) ? interval / 2 : IsIncinerate(SkillsFor(player).EffectId(gem.Effect))
                ? interval * IncinerateFirstStageFraction : interval;
            player.NextChannelHitAt = AreaTime(player) + firstInterval;
            _ = RunChannel(player, skillId, gem, action, to, initialCostPaid: true, initialLifePaid: skillLifePaid);
            if (IsDivineIre(player, gem.Effect) || IsStormbind(player, gem.Effect)
                || IsFlameblast(SkillsFor(player).EffectId(gem.Effect))
                || IsDeathWish(SkillsFor(player).EffectId(gem.Effect))
                || IsAimedPulseEffect(SkillsFor(player).EffectId(gem.Effect))) return CompleteSupportedUse(true);
            if (SkillsFor(player).EffectId(gem.Effect) == WitherEffect)
            {
                using (ProjectileMutation(player))
                {
                    if (!Current()) return false;
                    WitherPulseLocked(player, SupportedSkill(player, skillId), to, AreaTime(player));
                }
                return CompleteSupportedUse(true);
            }
            if (IsChargedDash(player, gem.Effect))
            {
                if (SkillsFor(player).IsTravel(gem.Effect))
                {
                    QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel);
                    LoyaltyTravelSkillTriggered(player);
                }
                return CompleteSupportedUse(true);
            }
        }
        // The instant's two areas are resolved at the endpoints accepted by the outgoing movement record.
        if (locationInstant) return true;
        if (gem.Name is not null && IsMineDetonation(SkillsFor(player).EffectId(gem.Effect)))
        { DetonateMinesLocked(player, AreaTime(player), to); return true; }
        if (placedAdmission is { } placed)
            return await PlaceSkill(player, TryTriggerSocketedFlameDash(player, skillId, gem.Effect, to) ?? from,
                to, placed, recoveryGeneration, Current);
        if (gem.Name is not null)
        {
            if (SkillsFor(player).IsTravel(gem.Effect)) { QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel); LoyaltyTravelSkillTriggered(player); }
            if (SkillsFor(player).IsGuard(gem.Effect)) QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Guard);
        }
        // The Portal skill: a town portal, as the Portal Scroll's, once its cast (2.5 s) is over.
        if (actionToken is not null && !PlayerActionCurrent(player, action)) return false;
        if (gem.Name is not null)
            foreach (var handler in GameEvents.SkillCastAt.For(player))
                if (handler(player, SkillsFor(player).EffectId(gem.Effect), skillId, to,
                    () => !player.Closed && PlayerActionCurrent(player, action) && Current()) is { } accepted) return CompleteSupportedUse(accepted);
        if (gem.Name is not null && GameEvents.RunSkillCast(player, SkillsFor(player).EffectId(gem.Effect), skillId, from,
                () => !player.Closed && PlayerActionCurrent(player, action) && Current()) is { } taken) return CompleteSupportedUse(taken);
        if (gem.Name is not null && CurseCatalog.All.ContainsKey(SkillsFor(player).EffectId(gem.Effect) ?? "")
            && !IsTotemSkill(player, skillId))
            return CompleteSupportedUse(await CastCurse(player, skillId, to, targetId, recoveryGeneration, Current));
        if (gem.Name is not null && IsVaalMinion(SkillsFor(player).EffectId(gem.Effect)))
            return await RepeatSummonCast(player, skillId, recoveryGeneration, Current, false,
                () => ReleaseVaalMinions(player, skillId, to, Current, targetId));
        if (gem.Name is not null && MinionUtility(SkillsFor(player).EffectId(gem.Effect)) && !IsTotemSkill(player, skillId))
            return await CastMinionUtility(player, skillId, to, targetId, recoveryGeneration, Current);
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && GolemData.Find(SkillsFor(player).EffectId(gem.Effect)) is { } golem)
            return await CastGolem(player, skillId, golem, to, recoveryGeneration, Current);
        if (bodyswapTarget is not null && spellCastMs is int bodyswapCast)
            return CompleteSupportedUse(ScheduleBodyswapSacrifice(player, gem, bodyswapTarget, bodyswapCast, sequence,
                swingAt, recoveryGeneration, Current, criticalRoll, vaalUse?.PactDamageMore ?? 1));
        if (gem.Name is not null && !IsTotemSkill(player, skillId)
            && IsLightningWarpEffect(SkillsFor(player).EffectId(gem.Effect)))
            return CompleteSupportedUse(ScheduleLightningWarp(player, gem, to, Current, criticalRoll, vaalUse?.PactDamageMore ?? 1));
        if (gem.Name is not null && spellCastMs is int warpCast && SkillsFor(player).EffectId(gem.Effect) == IllusoryWarpEffect)
            return CompleteSupportedUse(ScheduleIllusoryWarp(player, skillId, gem.Effect, to, warpCast, swingAt, Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == MistyReflectionEffect)
            return CompleteSupportedUse(movedByCast && await CreateMistyReflection(player, skillId, from, TotemPlacementCurrent));
        if (corporealTarget is { } body && spellCastMs is int corporealCast)
            return CompleteSupportedUse(ScheduleCorpseBodyswap(player, gem, body, corporealCast, sequence,
                swingAt, recoveryGeneration, Current, criticalRoll));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == DarkEffigyEffect)
            return await RepeatSummonCast(player, skillId, recoveryGeneration, TotemPlacementCurrent, triggered: false,
                () => ReleaseDarkEffigy(player, skillId, to, TotemPlacementCurrent));
        if (ravenousCorpse is { } food)
            return CompleteSupportedUse(await RepeatSummonCast(player, skillId, recoveryGeneration, TotemPlacementCurrent, triggered: false,
                () => Task.FromResult(ReleaseRavenous(player, skillId, food, TotemPlacementCurrent))));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == AfflictionEffect)
            return CompleteSupportedUse(await RepeatSummonCast(player, skillId, recoveryGeneration, TotemPlacementCurrent, triggered: false,
                () => Task.FromResult(ReleaseAffliction(player, SupportedSkill(player, skillId), to, TotemPlacementCurrent))));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == ShaperMemoryEffect)
            return CompleteSupportedUse(await CastShaperMemory(player, skillId, to, Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == PetrificationStatueEffect)
            return CompleteSupportedUse(await CastPetrificationStatue(player, skillId, to, Current));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == QueensDemandEffect && spellCastMs is int queenCast)
            return CompleteSupportedUse(ScheduleQueensDemand(player, skillId, to, queenCast,
                swingAt ?? AreaTime(player), recoveryGeneration, Current));
        // A summon's mana is paid at the cast's start and its minion arrives after the cast time, as a totem placement's does: the
        // next action (the held key's next cast, a walk) must not cancel it, so it takes the placement's gate, not the action token.
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) is string sentinel
            && IsSentinelOfRadianceSkill(sentinel) && !IsTotemSkill(player, skillId))
            return await RepeatSummonCast(player, skillId, recoveryGeneration, TotemPlacementCurrent, false,
                async () => await SummonSentinelOfRadianceAsync(player, skillId, sentinel, to, TotemPlacementCurrent) != 0);
        if (gem.Name is not null && !IsTotemSkill(player, skillId) && SummonData.Find(SkillsFor(player).EffectId(gem.Effect)) is { } summon)
            return await CastSummon(player, skillId, summon, to, targetId, recoveryGeneration, TotemPlacementCurrent,
                plannedCorpse: plannedCorpse);
        if (gem.Name is not null && IsDesecrateEffect(SkillsFor(player).EffectId(gem.Effect)))
            return CompleteSupportedUse(await Desecrate(player, skillId, to, Current));
        if (gem.Name is not null && IsTotemSkill(player, skillId)
            && TotemVariety(player, gem.Effect, SupportedSkill(player, skillId).Stats) is { } totem)
        {
            _ = PlaceTotem(player, skillId, gem.Effect, gem.Level, totem,
                TotemPlacementPoint(player, skillId, from, to), TotemPlacementCurrent,
                vaalUse?.TotemPlacements ?? cooldownUse?.TotemPlacements ?? TotemsPerUse(player, skillId));
            return true;
        }
        if (gem.Name is not null && UseWarcryInstance(player, skillId, gem.Effect)) return true;
        if (gem.Name is not null && IsBrandSkill(player, gem.Effect))
            return CompleteSupportedUse(await CastBrand(player, skillId, gem, from, to, recoveryGeneration, Current, criticalRoll));
        if (gem.Name is not null && IsBrandRecall(player, gem.Effect))
            return CompleteSupportedUse(await CastBrandRecall(player, skillId, gem, Current));
        if (gem.Name is not null && IsBrandsurge(player, gem.Effect))
            return CompleteSupportedUse(await CastBrandsurge(player, skillId, gem, from, to, recoveryGeneration, Current, criticalRoll));
        if (gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == CallOfSteelEffect)
            return CompleteSupportedUse(ScheduleCallOfSteel(player, skillId, recoveryGeneration, Current));
        if (gem.Name is not null && IsBladefallTrarthus(gem.Effect))
            return CompleteSupportedUse(await ActivateBladefallTrarthus(player, skillId));
        if (vaalUse?.FireSacrifice is not null)
        {
            StartVaalRighteousFire(player, vaalUse);
            return CompleteSupportedUse(true);
        }
        if (vaalUse is not null && SkillsFor(player).EffectId(gem.Effect) == VaalArcticArmourEffect)
        {
            StartVaalArcticArmour(player, skillId, CastMs(player, gem.Effect, skillId) ?? SkillsFor(player).CastTimeMs(gem.Effect), AreaTime(player));
            return true;
        }
        if (vaalUse is not null && spellCastMs is int arcCast && SkillsFor(player).EffectId(gem.Effect) == VaalArcEffect)
        {
            ScheduleVaalArc(player, gem, to, targetId, sequence, arcCast, swingAt ?? AreaTime(player), vaalUse, Current);
            return CompleteSupportedUse(true);
        }
        if (gem.Name is not null && vaalUse is not null && VaalImmortalCallSpell(player, gem.Effect))
        {
            var session = ProjectilesFor(player);
            StartVaalImmortalCall(player, session, skillId, AreaTime(player));
            return true;
        }
        if (gem.Name is not null && vaalUse is not null && SkillsFor(player).EffectId(gem.Effect) is { } auraEffect
            && TimedVaalAuraBuffRows.TryGetValue(auraEffect, out ushort auraRow))
            return await ActivateTimedVaalAura(player, skillId, auraEffect, auraRow, Current);
        if (gem.Name is not null && IsBlessing(SupportedSkill(player, skillId)))
            return ScheduleBlessing(player, skillId, recoveryGeneration, Current);
        // The instant action publishes its buff after the skill acknowledgement and before secondary casts.
        bool focus = SkillsFor(player).EffectId(gem.Effect) == FocusEffect;
        if (instantBuffStart is not null && (focus || GuardSpellEffect(SkillsFor(player).EffectId(gem.Effect))))
            return true;
        if (focus)
            return StartFocus(player, skillId, to);
        if (spellCastMs is int pactCast && IsPactSkill(player, gem.Effect))
            return CompleteSupportedUse(SchedulePact(player, skillId, to == from ? null : to, pactCast,
                recoveryGeneration, swingAt, Current));
        if (spellCastMs is int frozenCast && IsFrozenLegionEffect(SkillsFor(player).EffectId(gem.Effect)))
            return CompleteSupportedUse(ScheduleFrozenLegion(player, gem, from, to, sequence, frozenCast,
                recoveryGeneration, swingAt, cooldownUse, Current));
        if (spellCastMs is int bladeCast && SkillsFor(player).EffectId(gem.Effect) == EnergyBladeEffect)
            return CompleteSupportedUse(ScheduleEnergyBlade(player, skillId, gem.Effect, bladeCast,
                recoveryGeneration, swingAt, Current));
        // The self buffs a player casts by hand: the guards, Phase Run, Blood Rage.
        if (gem.Name is not null && await CastSelfBuff(player, skillId, gem.Effect)) return true;
        if (gem.Name is not null && IsRighteousFire(gem.Effect))
            await ActivateRighteousFire(player, skillId, gem.Effect, gem.Level, gem.Quality, gem.Gem);
        else
            await LaunchProjectileForUse(player, onShieldChargeReady, skillId, from, to, recoveryGeneration, targetId, sequence: sequence,
                actionToken: actionToken, cooldownUse: cooldownUse, criticalRoll: criticalRoll, channelGeneration: channelGeneration,
                swingAt: cooldownUse?.Attack?.At ?? swingAt, leap: leap, previousNextAttackAt: reservedNextAttackAt,
                doubleStrikePairs: doubleStrikePairs, useDamageMore: vaalUse?.PactDamageMore
                    ?? LyciaDamageMore(player, skillId, channelGeneration), movedByCast: movedByCast, skillLifePaid: skillLifePaid);
        return CompleteSupportedUse(true);
        }
        finally { postPaymentScope?.Dispose(); }
    }

    // Record only after payment/cooldown/effect admission. The instant-location path calls this after its own
    // final 0x1ce at-gate commit, so a stale or cancelled Frostblink cannot activate a recent event.
    static (int X, int Y)? RecordAcceptedGemUse(Player player, int effect, (int X, int Y) aim, bool activated = true,
        ushort? manualSkill = null) => RecordAcceptedGemUseAt(player, effect, aim, AreaTime(player), activated, manualSkill);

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
        bool activated = true, ushort? manualSkill = null)
    {
        RecordUsedSkillLocked(player, acceptedAt, effect, activated);
        bool movement = SkillsFor(player).IsMovement(effect);
        if (movement)
        {
            player.RecentEvents.Record(StatConditions.UsedMovementSkill, acceptedAt);
            var movementStats = activated ? PlayerStatValues(player) : null;
            if (movementStats?.GetValueOrDefault(Stat.GainArcaneSurgeOnMovementSkillUse) > 0)
                GainArcaneSurgeLocked(player, acceptedAt);
            if (movementStats?.GetValueOrDefault(Stat.SelfPhysicalDamageOnMovementSkillUse) is > 0 and int physical)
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
        if (SkillsFor(player).IsTravel(effect)) player.RecentEvents.Record(UsedTravelSkillRecently, acceptedAt);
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
            {
                QueueMaloneySpellCast(player, spellSkill, aim);
                QueueSpellChestOpening(player, spellSkill, effect, acceptedAt);
            }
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

    static void QueueSpellChestOpening(Player player, ushort skill, int effect, double acceptedAt)
    {
        int chance = PlayerStat(player, Stat.OpenNearbyChestsOnCastChancePct);
        if (chance <= 0) return;
        var catalog = SkillsFor(player);
        if (catalog.HasType(effect, "Triggered") || catalog.HasType(effect, "InbuiltTrigger") || IsTotemSkill(player, skill)
            || PlacedKind(SupportedSkill(player, skill)) is (true, _) or (_, true)
            || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        const int radius = 30;
        var at = player.Walk.Position(acceptedAt);
        int epoch = player.ProjectileEpoch;
        ProjectilesFor(player).EnqueueLater(() => player.ProjectileActive(epoch) && player.PlayerLife > 0
            ? OpenChestsInRadius(player, at, radius) : Task.CompletedTask);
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
        bool guard = gem.Name is not null && GuardSpellEffect(SkillsFor(player).EffectId(gem.Effect));
        bool focus = gem.Name is not null && SkillsFor(player).EffectId(gem.Effect) == FocusEffect;
        if (gem.Name is not null && GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return;
        if (gem.Name is not null && targetId is uint target && InstantLocationSkill.Supported(SkillsFor(player), gem.Effect))
        {
            await UseInstantSkillAtLocation(player, skillId, default, target);
            return;
        }
        if (gem.Name is null || !ObjectInstantSupported(player, gem.Effect, skillId)) return;
        var cooldownPlan = CooldownForSkill(player, skillId);
        int epoch;
        epoch = player.ProjectileEpoch;
        if (!player.ProjectileActive(epoch) || player.Paused || !player.Connection.PlayerSent || player.PendingTransfer is not null) return;
        if (!TryBeginSkillCooldownUse(player, skillId, gem.Effect,
            cooldownPlan,
            true, () => { }, out var cooldownUse))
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
                StartTriggeredGuard(player, session, skillId, AreaTime(player));
            }
            : focus ? () => StartFocus(player, skillId, aim ?? at) : null;
        if (await CastGemSkill(player, skillId, at, aim ?? at, targetId ?? 0, cooldownUse: cooldownUse,
                guardStart: instantBuffStart))
        {
            // A guard's cooldown is server-owned and held at full while its buff runs. Publish that held rate-0 entry
            // before the instant action: the client skips its press prediction (startCooldown) when a zero-rate entry
            // already exists, so the bar's ring does not sweep before the freeze (issue #1127). The instant action's
            // native use refresh then briefly restores the recovery rate, which StartTriggeredGuard's held entry behind
            // it freezes again; the remaining time stays full throughout, so neither flicker moves the ring.
            if (guard && GuardCooldownPreEntry(player, skillId, gem.Effect) is { Length: > 0 } preEntry)
                await SendOwnWorldRecord(player, preEntry, "0x02bc guard cooldown held before its instant action");
            bool committed = false;
            await SendWorldRecord(player, player.Id, [],
                $"0x01ce player skill 0x{skillId:x4}: instant action (its use and cooldown)",
                atGate: () =>
                {
                    if (!player.ProjectileActive(epoch) || player.PlayerLife <= 0 || player.Paused
                        || ActorSkillInstanceDisabled(player, gem.Effect, skillId) is not null
                        || cooldownUse?.CommitNativeUse(player, skillId) == false) return null;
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
        if (!TryBeginSkillCooldownUse(player, skillId, gem.Effect,
            CooldownForSkill(player, skillId),
            true, () => { }, out var cooldownUse)) return;
        if (!await CastGemSkill(player, skillId, from, to, cooldownUse: cooldownUse, locationInstant: true)) return;
        bool accepted = false;
        // Keep the raw aim: IceDash resolves it from the client's position when 0x1ce runs. Sending an already rounded
        // endpoint can normalize a short diagonal twice and move another cell. Resolve the server copy at this gate too.
        await SendWorldRecord(player, player.Id, [],
            $"0x01ce player skill 0x{skillId:x4}: instant {(targetObjectId is uint id ? $"on 0x{id:x}" : $"location ({aim.X}, {aim.Y})")}", atGate: () =>
            {
                using (ProjectileMutation(player))
                {
                    var current = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
                    if (current != gem || cooldownUse?.Current(player) == false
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
                        acceptedAt = ProjectileWorldTime(player);
                    from = player.Walk.Position(acceptedAt);
                    if (targetObjectId is uint target)
                    {
                        if (lockstepFrame)
                        {
                            if (!InstantLocationSkill.TryResolveObjectAt(player, epoch, target, InTown(player), CurrentStats(),
                                acceptedAt, out from, out to, out rawAim, out monsterTarget)) return null;
                            player.Walk.Teleport(to.X, to.Y, acceptedAt);
                        }
                        else if (!InstantLocationSkill.TryCommitObject(player, epoch, target, InTown(player), CurrentStats(),
                            out rawAim, out to, out monsterTarget)) return null;
                    }
                    else
                    {
                        if (lockstepFrame)
                        {
                            if (!InstantLocationSkill.TryResolveAt(player, epoch, aim, InTown(player), CurrentStats(),
                                acceptedAt, out from, out to)) return null;
                            player.Walk.Teleport(to.X, to.Y, acceptedAt);
                        }
                        else if (!InstantLocationSkill.TryCommit(player, epoch, aim, InTown(player), CurrentStats(), out to)) return null;
                        rawAim = ((int)aim.X, (int)aim.Y);
                    }
                    if (cooldownUse?.CommitNativeUse(player, skillId) == false) return null;
                    if (cooldownUse is { CooldownReset: false, State: { } cooldown })
                    {
                        double now = AreaTime(player);
                        cooldown.ApplyUseRecoveryBonus(now, cooldownUse.UseVersion,
                            FrostblinkRecoveryBonus(player, skillId, gem.Effect, from, to));
                        player.SkillReadyAt[CooldownKey(player, gem.Effect, skillId)] = now + cooldown.RemainingSeconds;
                    }
                    if (player.Connection.LockstepClient && InAreaFrame(player) && cooldownUse is { } blink)
                    {
                        // The client executes 0x01ce at the frame delimiter; 0x02bc updates uses during decoding.
                        // A correction anywhere in this frame would pre-spend the client's queued IceDash.
                        long nextFrame = player.Connection.ServerFrame + 1;
                        blink.State?.DeferNativeRefreshUntil(nextFrame);
                        foreach (var (state, _, _) in blink.SharedUses)
                            state.DeferNativeRefreshUntil(nextFrame);
                        AfterSeconds(player, 0, () =>
                        {
                            if (player.ProjectileActive(epoch)) _ = SendNativeCooldownRefresh(player);
                        });
                    }
                    PhaseRunOnSkillUse(player, skillId);
                    WitheringStepOnSkillUse(player, skillId);
                    accepted = true;
                    RecordAcceptedGemUseAt(player, gem.Effect, to, acceptedAt, manualSkill: skillId);
                    return PlayerInstantAction(player, skillId, rawAim, monsterTarget ? targetObjectId : null);
                }
            });
        if (accepted)
        {
            if (player.PlayerLife == 0) return;
            if (SkillsFor(player).IsTravel(gem.Effect)) { QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Travel); LoyaltyTravelSkillTriggered(player); }
            var distiller = await ConsumeMasterDistillerAsync(player, channelled: SkillsFor(player).IsChannelled(gem.Effect));
            using var distillerScope = distiller.Any ? new MasterDistillerScope(new(player, skillId, distiller)) : null;
            await FrostblinkAreas(player, gem, from, to, cooldownUse);
            await SendNativeCooldownRefresh(player);
        }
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
                if (enemy is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }
                    || Dist(enemy.Walk.Position(now), centre) > radius || !counted.Add(id)) continue;
                bonus += enemy.Rarity is MonsterRarity.Rare or MonsterRarity.Unique ? rare : common;
            }
        }
    }

    public static async Task FrostblinkAreas(Player player,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) from, (int X, int Y) to,
        CooldownUseTicket? use, Func<bool>? triggeredCurrent = null)
    {
        var own = SupportedSkill(player, gem.Id).Stats;
        var playerStats = CharacterPlayerStats(player);
        int Own(uint name) => GolemStat(own, name);
        int Player(uint name) => GolemStat(playerStats, name);
        var groundStats = SkillAreaStats(player, own, gem.Effect, playerStats);
        int groundRadius = SkillArea.Radius(16, groundStats.GetValueOrDefault, spell: true);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own);
        var crit = CaptureSkillCriticalRoll(player, gem.Id);
        var sacrifice = new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem, triggered: triggeredCurrent is not null,
            lifePaid: use?.SkillLifePaid ?? 0);
        if (use?.Current(player) != true) return;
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
            await AreaSkillHit(player, gem.Id, gem, centre, centre,
                immediate: true, cooldownUse: use, criticalRoll: crit, sacrifice: sacrifice,
                triggeredCurrent: triggeredCurrent);
    }

    static async Task FrostblinkWintryBlastCast(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim, uint? targetId,
        int repeat, int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll? criticalRoll,
        SacrificeUse sacrifice, double repeatDelay, double damageMore, double? swingAt)
    {
        int? castDuration = CastMs(player, gem.Effect, skillId);
        if (castDuration is null) return;
        double delay = castDuration.Value / 1000.0
            * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject))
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
                player.Walk.Teleport(landing.X, landing.Y, now);
        }
        foreach (var centre in landing != origin ? new[] { origin, landing } : new[] { origin })
            await AreaSkillHit(player, skillId, gem, centre, centre, immediate: true,
                actionToken: actionToken, cooldownUse: cooldownUse, criticalRoll: criticalRoll,
                repeat: repeat, sacrifice: sacrifice, damageMore: damageMore);
    }

    static (int X, int Y) WintryBlastLanding(Player player, ushort skillId, (int X, int Y) origin,
        (int X, int Y) aim, uint? targetId, double now)
    {
        var own = SupportedSkill(player, skillId).Stats;
        var playerStats = CharacterPlayerStats(player);
        int travelPct = GolemStat(own, Stat.SkillMaximumTravelDistancePlusPct)
            + GolemStat(playerStats, Stat.SkillMaximumTravelDistancePlusPct);
        if (targetId is uint tid && player.Area.Monsters.TryGetValue(tid, out var target)
            && !target.Dead && target.Life > 0 && target.Variety is { ObjectSize: >= 1 and <= 128 } variety)
        {
            var targetPos = target.Walk.Position(now);
            aim = InstantLocationSkill.ObjectAim(origin, targetPos, 1, variety.ObjectSize - 1)?.End ?? targetPos;
        }
        return InstantLocationSkill.TryResolveLanding(player, origin, aim, travelPct, allowTerrainFallback: true, out var landing)
            ? landing : origin;
    }

    static Action PrepareTriggeredWintryBlast(Player player, ProjectileSession session,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) aim, uint targetId, Func<bool> current)
    {
        var sacrifice = new SacrificeUse(player, gem.Id, gem.Effect, gem.Gem, triggered: true);
        var critical = CaptureSkillCriticalRoll(player, gem.Id);
        bool Current() => current() && sacrifice.Current && player.PlayerLife > 0 && !InTown(player);
        return () => session.ScheduleContact(session.Runtime.Now, Current, () =>
        {
            double now = ProjectileWorldTime(player);
            var origin = player.Walk.Position(now);
            var landing = WintryBlastLanding(player, gem.Id, origin, aim, targetId == 0 ? null : targetId, now);
            if (landing != origin)
            {
                player.Walk.Teleport(landing.X, landing.Y, now);
                session.World(player.Id, InstanceProtocol.Teleport(player.Id, landing.X, landing.Y), "triggered Frostblink landing");
            }
            Hit(origin);
            if (landing != origin) Hit(landing);
        });

        void Hit((int X, int Y) centre)
        {
            var hit = AreaSkillHit(player, gem.Id, gem, centre, centre, immediate: true, sequence: 0xffff,
                criticalRoll: critical, sacrifice: sacrifice, triggeredCurrent: Current, scheduledSession: session);
            if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Frostblink hit must not yield.");
            hit.GetAwaiter().GetResult();
        }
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
        if (effectId == "TemporalRift" && player.Auras.ContainsKey(skillId))
        {
            var packets = RecallTemporalRiftLocked(player);
            if (packets.Length == 0) return false;
            player.Minions.OutputQueue.Add(new(packets, "Temporal Rift recalls resources and position"));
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
        else if (AuraCatalog.IsAspect(effectId) && player.Auras.Values.Any(a => AuraCatalog.IsAspect(a.EffectId)))
            return false;
        else if (IsHeraldAura(effectId) && CharacterStatSources(player).Stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0
            && player.Auras.Values.Any(a => a.IsHerald))
            return false;
        else
        {
            if (!GuardianBlessingAvailableLocked(player, supported)) return false;
            var (supportEffect, affectsSelf) = AuraSupport(player, skillId);
            var context = ReservationContext(player, skillId);
            string? stance = AuraCatalog.IsStance(effectId) ? player.Stance : null;
            bool hasSource = OwnAuraRestriction.IsAura(supported.Stats);
            var (artVariation, hideVisual, sourceVisual, buffVisual) =
                ReservationCosmeticVisuals(player, skillId, effectId, hasSource);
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
            aura = WithCasterAuraStamps(player, aura, CharacterStatSources(player).Stats);
            bool blessing = IsBlessingAura(aura);
            bool eternal = EternalBlessingAura(aura);
            var proposedAuras = player.Auras.Values.Where(a => (!blessing || !IsBlessingAura(a))
                && (!eternal || !OrdinaryManaAura(a))).Append(aura).ToArray();
            long reserved = (long)AuraCatalog.RequiredMana(player.Pools, proposedAuras)
                + (eternal ? 0 : PetrifiedBlood.RequiredMana(player.Pools, player.PetrifiedBlood))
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

    public static IEnumerable<Buff> AuraBuffs(uint id, AuraCatalog.Aura aura, double? seconds = null)
    {
        ushort tag = OwnAuraBuffTag(aura);
        if (seconds is not double duration)
        {
            foreach (var buff in AuraCatalog.Buffs(aura, id, Skills.ActionHash(aura.Effect), aura.AffectsSelf ? null : (byte?)0, tag))
                yield return aura.EffectId == ManaInfusedStaffEffect ? WithManaStaffBuffValues(buff, aura) : buff;
            yield break;
        }
        if (aura.SourceBuff is not null)
            yield return new(aura.BuffRow, id, aura.SkillId, AuraSource: true, DisplayState: 0, Visual: aura.SourceVisual, Tag: tag);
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
            cooldownUse, criticalRoll, channelGeneration, swingAt, leap, skillLifePaid: cooldownUse?.SkillLifePaid ?? 0);

    static Task LaunchProjectileForUse(Player player, Action<Action>? onShieldChargeReady,
        ushort skillId, (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, SkillCriticalRoll? criticalRoll = null,
        int? channelGeneration = null, double? swingAt = null, LeapSlam.Use? leap = null, double? previousNextAttackAt = null,
        DoubleStrikePairs? doubleStrikePairs = null, double useDamageMore = 1, bool movedByCast = false, int skillLifePaid = 0)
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
                    ReleaseArrowRain(session, skillId, gem, to, rainCritical, sequence, actionStart: start);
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
            else onShieldChargeReady(StartCharge);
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
                recoveryGeneration, cooldownUse, criticalRoll, sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        if (IsStaticStrike(gem.Effect))
            return ScheduleStaticStrike(player, skillId, gem, from, to, targetId,
                recoveryGeneration, cooldownUse, criticalRoll, sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        if (IsBoneshatter(gem.Effect))
            return ScheduleBoneshatter(player, skillId, gem, from, to, targetId,
                recoveryGeneration, cooldownUse, criticalRoll, sequence, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse);
        var beidat = CastingBeidatSpell(player, skillId);
        int seals = UnleashSeals(player, skillId, supported, ProjectileWorldTime(player), spend: true);
        double reoccurrenceMore = Math.Max(0, 1 + GolemStat(supported.Stats, Stat.SupportSpellRapidFireRepeatUseDamagePlusPctFinal) / 100d);
        if (UsesProjectileRuntime(gem.Effect) && !IsVolcanicFissure(gem.Effect)
            && !CremationEffect(SkillsFor(player).EffectId(gem.Effect)))
            return ScheduleGemProjectile(player, skillId, gem, to,
                actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount, recoveryGeneration, cooldownUse, criticalRoll,
                sequence, swingAt, cryExerted, seals, reoccurrenceMore, rallyingDamage, skillLifePaid);
        // A channelled skill (Cyclone, ActiveSkillType 47) hits as it starts: its spin is already in motion, and the later
        // sweeps follow on the attack timer (RunChannel).
        bool channelled = Supports.Of(gem.Effect)?.Types.Contains(47) == true;
        // A spell's repeats (SpellRepeats) land again a cast time apart, with the use's critical roll; a melee attack's
        // Multistrike repeats are swings of the same paid use, each a full attack time apart.
        int spellRepeats = IsShockNovaProcession(effectId) ? 0 : SpellRepeats(player, skillId, gem.Effect);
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
        var sacrifice = new SacrificeUse(player, skillId, gem.Effect, gem.Gem, lifePaid: skillLifePaid);
        var immolationUse = effectId == "InfernalBlowAltX" ? new ImmolationChargeAdmission() : null;
        // Spell Cascade: the spell also lands in the areas beside the target, one per side along the aim and, with
        // support_spell_cascade_sideways, one per side across it. Each centre is one effective radius from the aim
        // (live 2026-11-04: Reap at the character's area of effect had radius 28.5 and repeats 28-29 cells apart; the
        // client draws each effect half a radius toward the caster, so the hit centre is the aim +- one radius).
        List<(int X, int Y)> cascadeAreas = spell ? SpellCascadeAreas(player, gem.Effect, supported.Stats, from, to) : [];
        if (beidat is { ExtraAreas: > 0 })
            AppendBeidatAreas(player, gem.Effect, supported.Stats, from, to, beidat.ExtraAreas, cascadeAreas);
        var jobs = new List<Task>();
        // Discharge: one use, one count of its charges, for every repeat and cascade area (DischargeUse).
        var discharge = DischargeUseFor(player, gem.Effect, gem.Level, gem.Quality);
        bool darkBargain = IsDarkBargain(player, gem.Effect);
        bool arc = PlacedArcPayload(SkillsFor(player).EffectId(gem.Effect));
        bool wintryBlast = SkillsFor(player).EffectId(gem.Effect) == FrostblinkWintryBlastEffect;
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
                swingAt: at, repeatDelay: 0, radiusMore: seismicRadiusMore, sacrifice: sacrifice,
                damageMore: (repeat == 0 ? fistMore : 1) * MeleeRepeatDamageMore(player, skillId, repeat), discharge: discharge,
                cryExerted: cryExerted, hitAndAilmentMore: (beidat?.More ?? 1) * useDamageMore,
                seismicExerted: seismicArea.HasValue, ancestralTargets: ancestralTargets,
                rallyingDamage: rallyingDamage, traumaUse: traumaUse, repeatTargets: null, fistArea: repeat == 0 ? fistArea : 0);

            await Swing(0, start);
            double baseEnd = start + (1 + meleeRepeats) * repeatInterval;
            double lastSwingEnd = start + repeatInterval;
            double extendedEnd = 0;
            const double tickSlack = 0.035; // 1 server frame (33 ms) of normal AreaDelay quantization
            for (int repeat = 1; repeat <= meleeRepeats; repeat++)
            {
                double repeatStart = start + repeat * repeatInterval;
                double wait = repeatStart - AreaTime(player);
                if (wait > 0) await AreaDelay(player, wait);
                await WhilePaused(player);
                (int X, int Y) departFrom = currentFrom;
                (uint Id, (int X, int Y) At, (int X, int Y) Landing)? picked = null;
                bool teleported = false;
                bool admitted = await SendWorldBatch(player, [], admission =>
                {
                    if (!CurrentGameWork || !ReferenceEquals(CombatLifetime, rules) || !player.ProjectileActive(epoch)) return null;
                    using var mutation = ProjectileMutation(player);
                    if (!PlayerStateAllowsAction(player) || player.ActionInterruptionGeneration != recoveryGeneration
                        || !PlayerActionCurrent(player, action) || !CanReleaseTimedSpell()
                        || !SameTriggerSource(supported, SupportedSkill(player, skillId))
                        || GemSkillInstanceDisabled(player, gem.Effect, skillId) is not null) return null;
                    double now = ProjectileWorldTime(player);
                    double walkAt = player.Connection.LockstepClient ? now : Math.Max(player.Clock.Elapsed.TotalSeconds, now);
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
                        player.Walk.Teleport(next.Landing.X, next.Landing.Y, walkAt);
                        teleported = true;
                        bytes.World(player.Id, InstanceProtocol.Teleport(player.Id, next.Landing.X, next.Landing.Y),
                            $"0x01b7 {gem.Name} repeat {repeat} to ({next.Landing.X}, {next.Landing.Y}) for monster 0x{next.Id:x} at ({next.At.X}, {next.At.Y})");
                    }
                    return bytes.Build();
                });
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
            double contact = castSeconds * Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject);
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
                    player.Walk.Teleport(landing.X, landing.Y, now);
                    PlaceFlameDashGround(player, current, landing, skillId, gem.Effect, now);
                    var bytes = new WorldRecordBuilder(player, admission);
                    bytes.World(player.Id, InstanceProtocol.Teleport(player.Id, landing.X, landing.Y),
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
                return Task.WhenAll(areas.Prepend(landing).Select(centre => AreaSkillHitForUse(null, player, skillId, gem,
                    origin, centre, immediate: repeat > 0, sequence: sequence, actionToken: action,
                    cooldownUse: cooldownUse, criticalRoll: criticalRoll, targetId: repeat == 0 ? targetId : 0,
                    repeat: repeat, swingAt: repeat == 0 ? swingAt : null, sacrifice: sacrifice,
                    hitAndAilmentMore: (beidat?.More ?? 1) * useDamageMore)));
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
                jobs.Add(AreaSkillHitForUse(repeatRuthless, player, skillId, gem, from, to,
                    sequence: sequence, actionToken: actionToken, cooldownUse: cooldownUse, criticalRoll: criticalRoll,
                    targetId: targetId, repeat: pair, swingAt: pairAt, sacrifice: sacrifice, cryExerted: cryExerted,
                    damageMore: MeleeRepeatDamageMore(player, skillId, pair), strikeSeconds: duration, ancestralTargets: ancestralTargets,
                    rallyingDamage: rallyingDamage, traumaUse: traumaUse, repeatTargets: repeatTargets));
                pairAt += duration;
            }
            await Task.WhenAll(jobs);
        }
        if (SkillsFor(player).EffectId(gem.Effect) == VaalReaveEffect)
            StartVaalReave(player, supported.Stats);
        double sealGap = seals == 0 ? 0 : (CastMs(player, gem.Effect, skillId) ?? 0) / 10000d;
        for (int release = 0; release <= Math.Max(spellRepeats, meleeRepeats) + seals; release++)
        {
            int repeat = Math.Max(0, release - seals);
            bool reoccurrence = release > 0 && release <= seals;
            double sealDelay = Math.Min(release, seals) * sealGap;
            double more = useDamageMore * (reoccurrence ? reoccurrenceMore : 1);
            if (arc && CastMs(player, gem.Effect, skillId) is int arcMs)
            {
                double windup = sealDelay + arcMs / 1000d
                    * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject));
                var session = ProjectilesFor(player);
                long due = GameServer.Core.Projectiles.ProjectileRuntime.Time(Math.Max(AreaTime(player),
                    session.Runtime.Now / (double)GameServer.Core.Projectiles.ProjectileRuntime.QuantaPerSecond) + windup);
                ScheduleArcContact(player, session, gem, to, null, () => CanReleaseTimedSpell()
                    && player.ActionInterruptionGeneration == recoveryGeneration
                    && SameTriggerSource(supported, SupportedSkill(player, skillId)), targetId, due, sequence,
                    criticalRoll ?? CaptureSkillCriticalRoll(player, skillId), sacrifice, more, beidat?.Chains ?? 0, beidat?.More ?? 1, repeat: repeat);
                continue;
            }
            if (timedAreaCast is int timedAreaWindup)
            {
                double windup = sealDelay + timedAreaWindup / 1000d
                    * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject));
                var session = ProjectilesFor(player);
                session.ScheduleTimedAreaSpell(gem, to, targetId, windup, sequence, CanReleaseTimedSpell, criticalRoll, sacrifice, more, repeat);
                foreach (var area in cascadeAreas)
                    session.ScheduleTimedAreaSpell(gem, area, 0, windup, sequence, CanReleaseTimedSpell, criticalRoll, sacrifice, more, repeat);
                continue;
            }
            if (fallingStorm is { } storm)
            {
                double windup = sealDelay + storm.Cast / 1000d
                    * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject));
                foreach (var area in cascadeAreas.Prepend(to))
                    storm.Session.ScheduleFallingStorm(gem, area, windup, CanReleaseTimedSpell, sacrifice, criticalRoll, repeat, more);
                continue;
            }
            if (stormCall)
            {
                foreach (var area in cascadeAreas.Prepend(to))
                    jobs.Add(PlaceStormCall(player, skillId, gem, area, repeat, actionToken, cooldownUse,
                        criticalRoll, sacrifice, sealDelay, more));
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
                    * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject));
                var session = ProjectilesFor(player);
                foreach (var area in cascadeAreas.Prepend(to))
                    session.ScheduleSpatialSpell(gem, from, area, windup, Current, sacrifice, criticalRoll, sequence, repeat, more,
                        targetId: area == to ? targetId : 0);
                continue;
            }
            void Hit((int X, int Y) centre) => jobs.Add(AreaSkillHitForUse(repeatRuthless, player, skillId, gem, from,
                centre, immediate: channelled, sequence: sequence, actionToken: actionToken, cooldownUse: cooldownUse,
                criticalRoll: criticalRoll, channelGeneration: channelGeneration, targetId: targetId, repeat: repeat, swingAt: swingAt,
                repeatDelay: repeat * repeatInterval + sealDelay,
                radiusMore: seismicRadiusMore, sacrifice: sacrifice,
                damageMore: (repeat == 0 ? fistMore : 1) * (reoccurrence ? reoccurrenceMore : 1)
                    * (meleeRepeats > 0 ? MeleeRepeatDamageMore(player, skillId, repeat) : 1),
                discharge: discharge, cryExerted: cryExerted, hitAndAilmentMore: (beidat?.More ?? 1) * useDamageMore,
                seismicExerted: seismicArea.HasValue, ancestralTargets: ancestralTargets, rallyingDamage: rallyingDamage,
                traumaUse: traumaUse, repeatTargets: repeatTargets, fistArea: repeat == 0 ? fistArea : 0, immolationUse: immolationUse));
            Hit(to);
            foreach (var area in cascadeAreas) Hit(area);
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
        (int X, int Y) initialAim, bool initialCostPaid, int initialLifePaid = 0)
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
        var incinerate = aimedPulse?.Incinerate;
        bool stormBurst = aimedPulse is not null && IsStormBurst(SkillsFor(player).EffectId(gem.Effect));
        bool firstStagePaid = snipe || initialCostPaid && (flameblast is not null || deathWish is not null || scorchingRay || incinerate is not null);
        ChargedDashChannel? dash;
        lock (LevelUpdatesFor(player).Gate) dash = CurrentChargedDash(player);
        bool OwnsChannel() => player.ChannelGeneration == generation && player.ChannelSkill == skillId && player.ActionCount == action;
        async Task EndPaidChannel(double now)
        {
            (int X, int Y)? dashLanding;
            lock (LevelUpdatesFor(player).Gate)
            {
                if (!OwnsChannel()) return;
                dashLanding = EndChannel(player, now);
                player.PaidChannel = null;
                MarkPlayerStats(player, PlayerStatStep.Sources);
                if (!player.Connection.LockstepClient) return;
                player.LockstepSkill.Clear();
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
            if (initialCostPaid && aimedPulse is not null && !scorchingRay && incinerate is null)
                await AimedPulse(aimedPulse, 0);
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
            else if (initialCostPaid && divine is not null)
                PulseDivineIre(player, divine, gem, lycia?.Pact.DamageMore ?? 1, initialLifePaid);
            else if (initialCostPaid && storm is not null)
                PulseStormbind(player, storm, storm.InitialMana, lycia?.Pact.DamageMore ?? 1);
            // Overheat's per-3 value, read once for the channel rather than a skill build on every tick.
            const uint overheatStat = Stat.SupportOverheatAilmentDamagePlusPctFinalPer3FortificationConsumed;
            int overheatPerThree = overheatStat is var overheatKey
                ? SupportedSkill(player, skillId).Stats.GetValueOrDefault(overheatKey) : 0;
            while (true)
            {
                if (!Running()) return;
                double wait = player.NextChannelHitAt - AreaTime(player);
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
                int stageLifePaid = 0;
                if (!Running() || player.Paused || now < player.NextChannelHitAt) continue;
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
                { SetChannelSkill(player, 0, now); player.ChannelGeneration++; player.PaidChannel = null; return; }
                player.NextChannelHitAt = Math.Max(player.NextChannelHitAt, now - 0.05) + interval;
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
                    stageLifePaid = initialLifePaid;
                    firstStagePaid = false;
                }
                else if (!PayMana(player, skillId, out cost, out lifeCost, out stageLifePaid, useSpell: false, triggered: true,
                             channelSeconds: now - channelStarted, upfront: false))
                {
                    if (dash is not null || divineIre || stormbind || incinerate is not null || stormBurst) await EndPaidChannel(now);
                    else
                    {
                        lock (LevelUpdatesFor(player).Gate)
                        {
                            if (!OwnsChannel()) return;
                            SnipeReleasedByInput(player, now);
                            _ = ReleaseBladeFlurry(player, now);
                            SetChannelSkill(player, 0, now);
                            player.ChannelGeneration++;
                            StartPaidChannelRecovery(player, player.PaidChannel, now);
                            player.PaidChannel = null;
                        }
                    }
                }
                else
                {
                    if (CombatLifetime is not { IsActive: true } rules) player.PaidChannel = null;
                    else
                    {
                        player.PaidChannel = player.PaidChannel is { } prior && prior.Generation == generation
                            && prior.Action == action && prior.Skill == skillId && ReferenceEquals(prior.Rules, rules)
                            && double.IsFinite(prior.StartedAt) ? prior with { }
                            : new(skillId, gem.Effect, action, generation, rules) { StartedAt = now };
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
                    if (divine is not null) PulseDivineIre(player, divine, gem, lycia?.Pact.DamageMore ?? 1, stageLifePaid);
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
                await AreaSkillHitForUse(null, player, skillId, gem, at, at,
                    immediate: true, sequence: player.ChannelSkillSequence, actionToken: action, channelGeneration: generation,
                    sacrifice: new SacrificeUse(player, skillId, gem.Effect, gem.Gem, lifePaid: stageLifePaid), damageMore: focusedMore,
                    hitAndAilmentMore: lycia?.Pact.DamageMore ?? 1);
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
                    player.PaidChannel = null;
                if (ChannelHitSupports.TryGetValue(player, out var support) && support.Generation == generation)
                    ChannelHitSupports.Remove(player);
                if (OwnsChannel() && IsMovingChannel(player, gem.Effect))
                {
                    double endedAt = AreaTime(player);
                    var (x, y) = player.Walk.Position(endedAt);
                    player.Walk.Order(x, y, endedAt);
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
        if (player.ChannelMovement.Skill != 0 && player.ChannelMovement.Skill == player.ChannelSkill) player.Walk.Order(x, y, at);
        bool aimed = AimDivineIre(player, (x, y));
        bool stormAimed = AimStormbind(player, (x, y));
        if (ActiveWitherChannel(player) is { } wither && wither.Aim != (x, y))
        {
            wither.Aim = (x, y);
            return true;
        }
        return AimPulseChannel(player, (x, y)) || AimBladeFlurry(player, (x, y)) || dashAimed || aimed || stormAimed;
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
            if (player.Area.Monsters.TryGetValue(targetId, out var monster))
            {
                if (monster.Dead || monster.Life == 0) return;
                aim = monster.Walk.Position(at);
                isMonster = true;
            }
            else if (targetId == player.Id)
                aim = player.Walk.Position(at);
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
                    player.LockstepSkill.Retarget(isMonster ? targetId : null, aim);
                    if (player.ChannelSkill != 0 && player.LockstepSkill.Channel == player.ChannelSkillSequence)
                    {
                        ChannelAimedAt(player, aim.X, aim.Y, at);
                        player.LastChannelUpdateAt = now;
                        if (HeldLockstepAimedChannel(player))
                        {
                            player.LastLockstepChannelAim = (aim, at);
                            player.LockstepChannelAimPending = false;
                        }
                    }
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

    static (int X, int Y)? EndChannel(Player player, double at)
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
                var (x, y) = player.Walk.Position(at);
                player.Walk.Order(x, y, at);
            }
            SetChannelSkill(player, 0, at);
            StartPaidChannelRecovery(player, player.PaidChannel, at);
            player.PaidChannel = null;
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

    static List<(int X, int Y)> SpellCascadeAreas(Player player, int effect, IReadOnlyDictionary<uint, int> stats,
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
    public static int SkillRadius(Player player, IReadOnlyDictionary<uint, int> skillStats, bool spell, int effect)
    {
        var areaStats = SkillAreaStats(player, skillStats, effect);
        int Get(uint k) => areaStats.GetValueOrDefault(k);
        return SkillArea.Radius(SkillArea.BaseRadius(SkillsFor(player).EffectId(effect), Get), Get, spell);
    }

    // A gem skill's secondary radius in cells (active_skill_base_secondary_area_of_effect_radius: Holy Sweep's hammers'
    // 12), grown by the player's area stats as the main one is; 0 for a skill without one.
    public static int SkillSecondaryRadius(Player player, IReadOnlyDictionary<uint, int> skillStats, bool spell, int effect = -1)
    {
        var areaStats = effect >= 0 ? SkillAreaStats(player, skillStats, effect) : MergeSkillStats(AreaPlayerStats(player), skillStats);
        int Get(uint k) => areaStats.GetValueOrDefault(k);
        int baseRadius = Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius);
        return baseRadius > 0 ? SkillArea.Radius(baseRadius, Get, spell) : 0;
    }

    // An area spell's centre: the aimed point, but a self-targeted spell (Ice Nova, Discharge, Vaal Cold Snap) goes off
    // around the caster wherever it was aimed, as the client's action does (FUN_1419439e0). A Nova among them goes off at
    // the aim when the caster has nova_spells_cast_at_target_location (Devout of Lunaris: "Nova Spells Cast at the
    // targeted location instead of around you"; the client's 0x2a6e).
    public static (int X, int Y) SpellCentre(Player player, int effect, (int X, int Y) from, (int X, int Y) to) =>
        !SkillsFor(player).IsSelfTargeted(effect) || SkillsFor(player).IsNova(effect)
            && Stat.NovaSpellsCastAtTargetLocation is var key && CharacterPlayerStats(player).GetValueOrDefault(key) != 0
            ? to : from;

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
        double hitAndAilmentMore = 1, Action<uint>? onDirectHit = null, bool allowMeleeSplash = true,
        BoneshatterContact? boneshatter = null, InfernalBlowUse? infernalBlast = null,
        double? strikeSeconds = null, int extraShockChance = 0, CascadeBurst cascadeBurst = CascadeBurst.None,
        BladeFlurryChannel? flurryRelease = null, bool nearbyOnly = false, bool seismicExerted = false, int ancestralTargets = 0,
        int? rallyingDamage = null, RetainedAreaAttack? retainedAttack = null, IReadOnlyList<uint>? contactTargets = null,
        double hitMore = 1, double spellMore = 1, double ailmentMore = 1, bool forceCritical = false, IncinerateWave? incinerateWave = null,
        TraumaUse? traumaUse = null, SupportedGem? triggeredSpellSource = null, MeleeRepeatTargets? repeatTargets = null,
        double decayMore = 1, int fistArea = 0, ImmolationChargeAdmission? immolationUse = null, bool projectileImpact = false) =>
        AreaSkillHitStrike(player, skillId, gem, from, to, immediate, sequence, actionToken, cooldownUse,
            melee, damageMore, excludeMonster, criticalRoll, channelGeneration, targetId, repeat, radiusOverride, once,
            repeatDelay, radiusMore, sacrifice, swingAt, triggeredCurrent, discharge, 0, null, ruthlessUse, null, scaledBlastChaos,
            singleStrikeTarget, onHit, scheduledSession, cryExerted, addedChaos, baseChaos, hammer, brandedTarget,
            extraCriticalIncrease, targetFilter, extraStunThresholdReduction, extraStunDurationPct, extraKnockbackDistancePct,
            removeStunAndKnockback, offHandWeapon, retainedAttack: retainedAttack, additionalStrikeTargets: additionalStrikeTargets,
            hitAndAilmentMore: hitAndAilmentMore, onDirectHit: onDirectHit, allowMeleeSplash: allowMeleeSplash,
            boneshatter: boneshatter, infernalBlast: infernalBlast, strikeSeconds: strikeSeconds,
            extraShockChance: extraShockChance, cascadeBurst: cascadeBurst,
            flurryRelease: flurryRelease, nearbyOnly: nearbyOnly, seismicExerted: seismicExerted, ancestralTargets: ancestralTargets,
            rallyingDamage: rallyingDamage, contactTargets: contactTargets, hitMore: hitMore, spellMore: spellMore, ailmentMore: ailmentMore,
            forceCritical: forceCritical, incinerateWave: incinerateWave, traumaUse: traumaUse,
            triggeredSpellSource: triggeredSpellSource, repeatTargets: repeatTargets, decayMore: decayMore, fistArea: fistArea,
            immolationUse: immolationUse, projectileImpact: projectileImpact);

    private static async Task AreaSkillHitStrike(Player player,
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
        double hitAndAilmentMore = 1, Action<uint>? onDirectHit = null, bool allowMeleeSplash = true,
        BoneshatterContact? boneshatter = null, InfernalBlowUse? infernalBlast = null,
        double? strikeSeconds = null, int extraShockChance = 0, CascadeBurst cascadeBurst = CascadeBurst.None,
        IReadOnlyList<uint>? contactTargets = null, BladeFlurryChannel? flurryRelease = null, bool nearbyOnly = false,
        LacerateUse? lacerate = null, SupportedGem? triggeredSpellSource = null, bool seismicExerted = false,
        int ancestralTargets = 0, int? rallyingDamage = null, TraumaUse? traumaUse = null, int extraOtherWarcries = 0,
        double hitMore = 1, double spellMore = 1, double ailmentMore = 1, bool forceCritical = false, IncinerateWave? incinerateWave = null,
        MeleeRepeatTargets? repeatTargets = null, double decayMore = 1, int fistArea = 0,
        ImmolationChargeAdmission? immolationUse = null, bool projectileImpact = false)
    {
        var paidVaal = SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null ? null : player.VaalUse;
        var hitPlan = SkillHitPlan.ForSkill(SkillsFor(player), gem.Effect, gem.Level, gem.Quality);
        if (triggeredSpellSource?.CapturedSpellBase is { } capturedBase && hitPlan.Kind == SkillHitKind.Spell)
            hitPlan = hitPlan with { SpellBase = capturedBase };
        bool spell = hitPlan.Kind == SkillHitKind.Spell;
        bool attack = hitPlan.Kind == SkillHitKind.Attack;
        // A gem melee swing keeps its hit when the player only walks on: the client queues a Move until its clip's
        // cut-in instead of running it (Lockstep.cs, measured live 2026-11-03), so the Move the server hears first is a
        // queued order, not a replacement of the swing. Everything else keeps the action-token rule (a Move cancels the
        // swing), and a real interruption (death, area change, pause, freeze, stun recovery) still ends this one.
        bool holdsItsSwing = repeat == 0 && !spell && !immediate && channelGeneration is null && SkillsFor(player).IsMelee(gem.Effect);
        bool preservesSwing = repeat == 0 && (strikeIndex > 0 || shieldUse is not null || lacerate is not null)
            && !spell && channelGeneration is null && SkillsFor(player).IsMelee(gem.Effect);
        int interruption = player.ActionInterruptionGeneration;
        bool TokenCurrent() => holdsItsSwing || preservesSwing
            ? PlayerStateAllowsAction(player)
            : cooldownUse?.Current(player) ?? (actionToken is null || player.ActionCount == actionToken);
        bool Current() => (triggeredCurrent?.Invoke() ?? true) && TokenCurrent()
            && (lacerate?.Current(player) ?? true)
            && (repeat == 0 || spell || player.ActionInterruptionGeneration == interruption)
            && (SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null
                || paidVaal is not null && VaalAdmissionCurrent(player, paidVaal))
            && (channelGeneration is not int generation || ChannelCurrent(player, skillId, actionToken ?? player.ActionCount, generation));
        if (!Current()) return;
        if (repeat > 0 && repeatTargets is not null && swingAt is double began)
        {
            await WaitForMeleeRepeat(player, began + repeatDelay);
            if (!Current() || !PlayerStateAllowsAction(player)) return;
            using (ProjectileMutation(player))
            {
                double now = ProjectileWorldTime(player);
                from = player.Walk.Position(now);
                (targetId, to) = repeatTargets.Select(repeat, now);
            }
        }
        using var setupStats = new PlayerStatScope(player);
        var currentGem = SupportedSkill(player, skillId);
        var admittedGem = lacerate?.Source ?? flurryRelease?.Source ?? infernalBlast?.Source ?? retainedAttack?.Gem
            ?? triggeredSpellSource ?? currentGem;
        bool ownerContact = retainedAttack?.ProxyActor is null;
        bool linkedSource = ownerContact && (retainedAttack is null && infernalBlast is null && flurryRelease is null && lacerate is null
            || currentGem.Effect == admittedGem.Effect
            && currentGem.Host == admittedGem.Host && ReferenceEquals(currentGem.SourceGem, admittedGem.SourceGem));
        var criticalTrigger = spell || !linkedSource ? null : CaptureCriticalTriggerSource(player, skillId);
        var meleeKillTrigger = spell || !linkedSource ? null : CaptureMeleeKillTriggerSource(player, skillId);
        if (retainedAttack is null && infernalBlast is null)
            sacrifice ??= new SacrificeUse(player, skillId, gem.Effect, gem.Gem, triggered: triggeredCurrent is not null,
                lifePaid: cooldownUse?.SkillLifePaid ?? 0);
        var skillStats = admittedGem.Stats;
        bool mirageProxy = retainedAttack?.MirageProxy == true;
        bool presentAttacker = !mirageProxy || retainedAttack?.ProxyActor is { } mirageActor
            && player.Area.Monsters.ContainsKey(mirageActor.Id);
        bool shockwaveSupport = linkedSource && !spell
            && skillStats.GetValueOrDefault(global::Stat.SupportBluntChanceToTriggerShockwaveOnHitPct) > 0;
        bool pyreSupport = linkedSource && !spell && skillStats.GetValueOrDefault(PyreTriggerChance) > 0;
        bool wildStrike = IsWildStrike(gem.Effect);
        if (wildStrike && WildStrikeElements.TryGetValue(player, out var choices)
            && choices.TryGetValue(gem.Effect, out var strikeElement))
        {
            admittedGem = WildStrikeDamageSource(admittedGem, strikeElement, followup: false);
            skillStats = admittedGem.Stats;
        }
        // Vaal Heavy Strike's action knocks back its target on contact.
        if (SkillsFor(player).EffectId(gem.Effect) == "VaalHeavyStrike")
            skillStats = new Dictionary<uint, int>(skillStats) { [global::Stat.GlobalKnockback] = 1 };
        bool retaliation = SkillsFor(player).IsRetaliation(gem.Effect);
        // An attack gem's share of the weapon's damage ("Deals 177.3% of base Attack Damage"): the hit below uses it.
        int effectiveness = SkillsFor(player).DamageEffectiveness(gem.Effect, gem.Level);
        int Stat(uint k) => skillStats.GetValueOrDefault(k);
        int inversionChance = Stat(global::Stat.TreatEnemyResistancesAsNegatedOnElementalDamageHitPctChance);
        var dualStrikeBonuses = DualStrikeBonuses.From(skillStats);
        if (Stat(global::Stat.BaseDealNoDamage) != 0) return;
        double chargeAttackMore = 1, chargeRadius = 1;
        int perChargeDamage = Stat(global::Stat.ActiveSkillAttackDamagePlusPctFinalPerEnduranceCharge);
        // Normal Tectonic Slam resolves its per-Endurance-Charge area in CommitTectonicSlamLocked before spending on every 3rd slam.
        int perChargeArea = SkillsFor(player).EffectId(gem.Effect) == "TectonicSlam" ? 0
            : Stat(global::Stat.ActiveSkillAreaOfEffectPlusPctFinalPerEnduranceCharge);
        if (!spell && (perChargeDamage != 0 || perChargeArea != 0))
        {
            int charges = cooldownUse?.EnduranceChargesAfterCost ?? EffectiveEnduranceCharges(player);
            chargeAttackMore = Math.Max(0, 1 + perChargeDamage * (double)charges / 100);
            chargeRadius = SkillArea.RadiusMultiplier(ActorScale.Saturate((long)perChargeArea * charges));
        }
        hitPlan = ManaStaffHitPlan(player, hitPlan, skillStats);
        if (!hitPlan.CanHit)
        {
            setupStats.Dispose();
            if (IsBane(player, gem.Effect))
                await CastBane(player, skillId, admittedGem, from, to, repeat, radiusMore, Current);
            else if (ContagionCast(player, skillId, gem.Effect) is { } contagion)
                await CastContagion(player, gem.Effect, skillId, from, to,
                    contagion with { SpreadAo = ContagionSkinAo(player, gem.Gem) }, repeat, radiusMore,
                    actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount, cooldownUse?.Instant == true, Current);
            if (Current()) CastingIntensity(player, skillId)?.Complete();
            return;
        }
        criticalRoll ??= CaptureSkillCriticalRoll(player, skillId);
        if (cryExerted is null)
        {
            var (intimidating, seismicArea, extraStrikes, rallying) = ConsumeMeleeWarcryExertsLocked(player, skillId, gem.Effect, criticalRoll,
                eligible: !immediate && triggeredCurrent is null && repeat == 0 && channelGeneration is null, sequence: sequence);
            cryExerted = intimidating;
            seismicExerted = seismicArea.HasValue;
            ancestralTargets = extraStrikes;
            rallyingDamage = rallying;
            if (seismicArea is int area) radiusMore *= SkillArea.RadiusMultiplier(area);
        }
        var warcryTriggers = !attack ? null : MeleeWarcryTriggersFor(criticalRoll);
        int otherWarcries = (seismicExerted ? 1 : 0) + (ancestralTargets > 0 ? 1 : 0) + (warcryTriggers?.Count ?? 0) + extraOtherWarcries;
        // Discharge: the charges it spends are counted as the use starts; with none it deals nothing.
        if (hitPlan.SpendsCharges) discharge ??= new(RemovableCharges(player));
        if (discharge is not null && discharge.Total == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name}: no removable charges, nothing discharged");
            return;
        }
        // A dual-wielded attack's hand for this use (AttackHands): its weapon, time, hit, chance and local modifiers.
        var swingHands = lacerate?.Hand ?? retainedAttack?.Hand
            ?? (spell ? AttackHand.Main : AttackHandFor(player, skillId, sequence));
        if (lacerate is null && !immediate && !spell && LacerateEffect(SkillsFor(player).EffectId(gem.Effect)))
            lacerate = StartLacerate(player, admittedGem, skillId, from, to, swingHands,
                (swingAt ?? AreaTime(player)) + repeatDelay, radiusMore);
        var hand = lacerate?.Hand ?? swingHands;
        var itemCriticalTrigger = spell || !ownerContact ? null : CaptureItemCriticalTriggerSource(player, skillId, hand);
        var weapon = retainedAttack?.Weapon ?? HandWeapon(player, hand);
        // Read once per use: the per-victim hit log and the target-conditional critical chances reuse them.
        string handNote = spell ? "" : HandNote(player, hand);
        int? offCritical = hand != AttackHand.Main && OffhandWeaponFor(player) is not null
            ? HandWeaponCritical(player, AttackHand.Off) : null;
        int? swingCritical = hand == AttackHand.Off ? offCritical : null;
        int? castDuration = spell && !immediate ? CastMs(player, gem.Effect, skillId) : 0;
        if (castDuration is null) return;
        // Ruthless: whether this use is its skill's Ruthless Blow, counted as it starts.
        // A holy hammer (hammer: RunHolyHammers) is a hit of its sweep's use, not a use of its own.
        ruthlessUse ??= spell || hammer is not null ? RuthlessUse.None : CaptureRuthlessUse(player, skillId, Stat);
        var ruthless = ruthlessUse.Value;
        bool ruthlessMelee = !spell && infernalBlast is null && SkillsFor(player).IsMelee(gem.Effect);
        double ruthlessAilmentMore = ruthlessMelee ? ruthless.AilmentMore : 1;
        ushort? areaAction = SkillsFor(player).ActionHash(gem.Effect);
        var effectId = SkillsFor(player).EffectId(gem.Effect);
        bool bladestorm = !spell && IsBladestorm(effectId);
        bool swordstorm = !spell && IsSwordstorm(effectId);
        bool crushingFist = areaAction == CrushingFistAction && retainedAttack is null;
        double? fistStartedAt = crushingFist ? swingAt ?? AreaTime(player) : null;
        double fistPlacementDelay = 0;
        double? stormPeriod = bladestorm && retainedAttack is null
            ? strikeSeconds ?? SupportedAttackSeconds(player, skillId, hand) : null;
        bool ownSlam = !spell && (triggeredCurrent is null || IsLeapSlam(player, gem.Effect)
            || retainedAttack is not null)
            && (Stat(global::Stat.SupportFissureTriggerFissureOnSlamSkillImpactChancePct) != 0
                || Stat(global::Stat.SupportCrystalfallChanceToTriggerCrystalfallOnHitPct) != 0)
            && SkillsFor(player).HasType(gem.Effect, "Slam");
        double delay;
        // A spell lands at its area cast clip's contact keyframe (a repeat a whole cast later each), an attack at its
        // swing's own clip (GemAttackContactDelay; the player swings where it stands, so without the walk-in offset).
        string? contactClip = null;
        double contactFraction = 0;
        if (lacerate is not null)
        {
            contactClip = lacerate.Clip;
            contactFraction = lacerate.Fraction;
            delay = lacerate.DueAt - (swingAt ?? AreaTime(player));
        }
        else if (crushingFist)
        {
            delay = CrushingFistContactDelay(player, hand, strikeSeconds ?? SupportedAttackSeconds(player, skillId, hand),
                out fistPlacementDelay, out contactClip, out contactFraction) + repeatDelay;
        }
        else delay = retainedAttack is not null ? 0 : spell
            ? castDuration.Value / 1000.0 * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject)) + repeatDelay
            : (areaAction == HolyHammersAction
                ? HolyHammersContactDelay(player, strikeSeconds ?? SupportedAttackSeconds(player, skillId, hand),
                    out contactClip, out contactFraction)
                : GemAttackContactDelay(player, gem.Effect, stormPeriod ?? strikeSeconds ?? SupportedAttackSeconds(player, skillId, hand),
                    out contactClip, out contactFraction))
                + repeatDelay;
        // A caller's own shape (Shield Charge's path and end, ShieldCharge.cs) replaces the skill's area radius.
        bool isFinalSpellRepeat = spell && repeat > 0 && repeat == SpellRepeats(player, skillId, gem.Effect);
        int RepeatAreaStat(uint key) => key == global::Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct
            ? ActorScale.Saturate((long)Stat(key) + PlayerStat(player, key)) : Stat(key);
        int repeatArea = spell ? RepeatSpellAreaIncrease(RepeatAreaStat, repeat, isFinalSpellRepeat) : 0;
        var areaStats = WithIncreasedSkillArea(skillStats, ActorScale.Saturate((long)repeatArea + fistArea));
        int flameSurgeBurningMore = effectId == "FlameSurge" ? Stat(global::Stat.FlameWhipDamagePlusPctFinalVsBurningEnemies) : 0;
        int flameSurgeExistingIgnite = effectId == "FlameSurge" ? Stat(global::Stat.FlameSurgeIgniteDamageAsBurningGroundDamagePct) : 0;
        int flameSurgeNewIgnite = effectId == "FlameSurgeAltX" ? Stat(global::Stat.FlameSurgeBurningGroundOnIgniteDamagePct) : 0;
        bool divineBlast = effectId is "DivineBlast" or "DivineBlastAltX";
        bool reave = IsReave(effectId);
        bool infernalStrike = infernalBlast is null && IsInfernalBlow(effectId);
        bool viperStrike = IsViperStrike(effectId);
        bool immolation = effectId == "InfernalBlowAltX";
        bool pestilentStrike = IsPestilentStrike(effectId);
        bool katabasisStrike = effectId == "FrostBladesAltX";
        bool flickerStrike = !spell && areaAction == FlickerStrike.Action;
        bool holyPath = !spell && !immediate && strikeIndex == 0 && IsConsecratedPath(effectId);
        double phaseDamageMore = divineBlast && immediate && scheduledSession is not null
            ? Math.Max(0, 1 + Stat(global::Stat.DiscusSlamDamagePlusPctFinalForShockwave) / 100d)
            : infernalBlast is not null ? damageMore : 1;
        if (shieldUse is null && !spell && areaAction == ShieldCrushWaves.Action)
        {
            var shieldStats = SkillAreaStats(player, areaStats, gem.Effect);
            var waves = ShieldCrushWaves.At(from, to, key => shieldStats.GetValueOrDefault(key), radiusMore);
            var actor = SkillsFor(player).ClassFor(player.Character.ClassRow);
            string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO") ?? actor.AnimatedObject;
            var animation = Animations.ActAnimationEvents(ao, AnimationWeaponProfileFor(player), "ShieldBash", "wave");
            double attackSeconds = SupportedAttackSeconds(player, skillId, hand);
            double start = swingAt ?? AreaTime(player);
            shieldUse = new(waves, reversed: actor.IntegerId == (int)CharacterClass.Templar, start + repeatDelay, attackSeconds, animation);
            contactFraction = shieldUse.Fraction(contactFraction);
            contactClip = shieldUse.Clip ?? contactClip;
            delay = AttackTiming.ContactDelay(attackSeconds, contactFraction, 0) + repeatDelay;
        }
        var shieldWaves = shieldUse?.Waves;
        CleaveArc? cleave = null;
        bool cleaveAttack = !spell && CleaveAttack(effectId);
        bool tumultContact = channelGeneration is not null && effectId == "CycloneAltX" && radiusOverride is null;
        if (channelGeneration is int paidGeneration && radiusOverride is null
            && player.PaidChannel is { } paidRadius && paidRadius.Generation == paidGeneration
            && paidRadius.Skill == skillId && paidRadius.Effect == gem.Effect
            && Stat(global::Stat.LightningTendrilsChannelledBaseRadiusPlusPerSecondWhileChannelling) is > 0 and var radiusPerSecond)
        {
            double elapsed = Math.Max(0, AreaTime(player) - paidRadius.StartedAt);
            int basis = SkillArea.BaseRadius(effectId, key => areaStats.GetValueOrDefault(key));
            int expanded = (int)Math.Min(int.MaxValue, basis + Math.Floor(elapsed * radiusPerSecond));
            radiusOverride = SkillRadius(player, expanded, areaStats, spell, gem.Effect);
        }
        int radius = tumultContact || cleaveAttack ? 0 : lacerate?.Waves.Radius ?? shieldWaves?.CentreRadius
            ?? (int)Math.Round((radiusOverride ?? (divineBlast && !immediate
            ? SkillRadius(player, Stat(global::Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), areaStats, spell: false, gem.Effect)
            : SkillRadius(player, areaStats, spell, gem.Effect))) * radiusMore * chargeRadius);
        // Ground Slam's wave: the skills whose action is the data's "DistanceScaledGroundSlam" travel forward from where
        // the player stands instead of landing one circle (GroundSlamWave; its length, half angle and direction are read
        // once here, so the log after the sweep can report them). Vaal Ground Slam has a radial wave of its own.
        bool wave = !immediate && !spell && areaAction == GroundSlamWave.Action;
        bool vaalSlam = SkillsFor(player).EffectId(gem.Effect) == "VaalGroundSlam";
        bool vaalSweep = effectId == "VaalSweep";
        bool vaalWave = !immediate && !spell && vaalSlam;
        bool fissure = !immediate && IsVolcanicFissure(gem.Effect);
        double waveLength = wave ? GroundSlamWave.Length(radius, skillStats.GetValueOrDefault(global::Stat.ActiveSkillBaseRadiusPlus)) : 0;
        int waveCloseDamage = wave ? Stat(global::Stat.GroundslamDamageToCloseTargetsPlusPctFinal) : 0;
        double waveHalfAngle = wave ? GroundSlamWave.HalfAngle(Stat) : 0;
        (double X, double Y) waveDir = wave ? GroundSlamWave.Direction(from, to) : (0, 0);
        var cascadePush = spell && GlacialCascadeHasFinalBurst(effectId)
            ? GroundSlamWave.Direction(from, to) : default;
        // A wave starts where the player stands and only takes its direction from the aim; a melee skill aimed far away
        // still lands in front of the player, and a sweep around it (MeleeAreaCentre); a self-targeted spell goes off
        // around the caster.
        var centre = shieldWaves is { } shieldArea ? shieldArea.Origin
            : katabasisStrike || flickerStrike || contactTargets is not null || infernalBlast is not null
                || swordstorm && retainedAttack is not null || IsSmite(gem.Effect) && singleStrikeTarget is null ? to
            : wave || vaalSlam || bladestorm || vaalSweep ? from
            : spell ? SpellCentre(player, gem.Effect, from, to)
            : MeleeAreaCentre.Of(SkillsFor(player).ActionHash(gem.Effect), from, to, radius + MeleeSkillReach(player, weapon, gem.Effect, skillStats));
        int action = actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount;
        ConsecratedPathUse holyPathUse = default;
        if (holyPath)
        {
            using (ProjectileMutation(player, advance: scheduledSession is null))
            {
                const uint range = global::Stat.HolyPathTeleportRangePlusPct;
                int increased = ActorScale.Saturate((long)Stat(range) + CharacterPlayerStats(player).GetValueOrDefault(range));
                holyPathUse = PlanConsecratedPath(player, from, to, targetId, radius, increased, ProjectileWorldTime(player));
            }
            centre = holyPathUse.Impact;
        }
        if (divineBlast) centre = to;
        if (lacerate is not null) centre = lacerate.Waves.Origin;
        if (cleaveAttack) centre = from;
        // Cold Snap needs line of sight to where it lands: a point behind a wall moves back to the last cell the caster
        // can see along the line (the client's sight layer; Ice Crash and Sunder stop at the floor's edge the same way).
        if (spell && IsColdSnap(effectId) && centre != from && player.Layout.Sight is { } coldSnapSight
            && GameServer.Core.World.ClientPathfinder.LineBelow(from, centre, coldSnapSight, 1, out var coldSnapSeen))
        {
            if (GameServer.Core.Diagnostics.ServerTrace.Skills)
                Console.WriteLine($"[gateway] Cold Snap aimed out of sight at ({centre.X},{centre.Y}) from ({from.X},{from.Y}): " +
                $"lands at ({coldSnapSeen.X},{coldSnapSeen.Y})");
            centre = coldSnapSeen;
        }
        // A later action (a Move, another use) replaces the swing; nothing of it lands from then on. The ordinary attack
        // says so at its own contact (Attack's HitTarget); this says so for a gem skill's sweep, whose drop was otherwise
        // invisible in the log (the live tests cannot count what a swing did without it).
        bool Replaced()
        {
            if (triggeredCurrent is not null || cooldownUse?.Instant == true || player.ActionCount == action) return false;
            // A gem melee swing survives the Move the client queued behind its swing (holdsItsSwing): the walk order
            // stands, the hit still lands, and only a real interruption (which PlayerStateAllowsAction refuses) drops it.
            if ((holdsItsSwing || preservesSwing) && PlayerStateAllowsAction(player))
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: the swing keeps its hit over the "
                    + $"queued move order (action {action} -> {player.ActionCount})");
                return false;
            }
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: the swing was replaced by action "
                + $"{player.ActionCount} before its hit (action {action}), no hit lands");
            return true;
        }
        if (Replaced()) return;
        // A Strike's spirit strikes and previous-location strike, chosen as it starts, as the client chooses them
        // (StrikeTargets). Each monster takes one hit of the use, whichever of them reaches it.
        IReadOnlyList<uint> spirit = additionalStrikeTargets ?? [];
        ((int X, int Y) Player, (int X, int Y) Centre)? echo = null;
        byte[]? memoryBuff = null;
        if (retainedAttack is null && infernalBlast is null && !spell && channelGeneration is null && singleStrikeTarget is null
            && strikeIndex == 0 && additionalStrikeTargets is null && shieldUse is null && hammer is null
            && boneshatter?.Pulse != true && !IsSmite(gem.Effect))
            using (ProjectileMutation(player, advance: scheduledSession is null))
                (spirit, echo, memoryBuff) = StrikeExtrasLocked(player, skillId, gem.Effect, skillStats, from, centre, sequence,
                    targetId, ProjectileWorldTime(player), exertedTargets: ancestralTargets);
        if (memoryBuff is not null)
        {
            string description = $"0x01c1 player buff skill_location_memory for skill 0x{skillId:x4}";
            if (scheduledSession is not null) scheduledSession.World(player.Id, memoryBuff, description);
            else await SendWorldRecord(player, player.Id, memoryBuff, description);
        }
        // A channel's hits (Cyclone, C→S 0x197) land at once, where the player is. A swing that began before now
        // (swingAt) lands its contact after its start.
        setupStats.Dispose();
        if (fistStartedAt is { } fistStart)
        {
            if (!immediate)
            {
                double remaining = fistStart + repeatDelay + fistPlacementDelay - AreaTime(player);
                if (remaining > 0) await AreaDelay(player, remaining);
                await WhilePaused(player);
                if (Replaced() || player.Closed || !Current()) return;
            }
            using (ProjectileMutation(player, advance: scheduledSession is null))
                centre = PlaceCrushingFist(player, gem.Effect, weapon, skillStats, to, targetId);
        }
        if ((swingAt ?? fistStartedAt) is { } swung) delay -= AreaTime(player) - swung;
        bool shockConduit = ConsumesConduitShock(effectId);
        ushort feedbackSequence = ConduitFeedbackSequence(effectId, sequence);
        using var conduitCast = shockConduit && !immediate ? HoldConduitShocks(player, centre, radius, Math.Max(.05, delay),
            () => Current() && (cooldownUse?.Instant == true || player.ActionCount == action)) : null;
        if (!immediate)
        {
            // Respect AttackTiming.ContactDelay (already 0 at high APS) for Flicker Strike instead of imposing a
            // 50 ms floor per swing that stretches 4-hit Multistrike sequences far past NextAttackAt.
            bool exactDelay = crushingFist || flickerStrike;
            if (!exactDelay || delay > 0) await AreaDelay(player, exactDelay ? delay : Math.Max(0.05, delay));
            await WhilePaused(player);
            if (Replaced() || player.Closed || !Current()) return;
        }
        if (holyPath && holyPathUse.Landing != from
            && await CommitTravelLanding(player, holyPathUse.Landing, Current) is null) return;
        if (lacerate is not null && !SameTriggerSource(lacerate.Source, SupportedSkill(player, skillId))) return;
        int addedChaos;
        int glacialFreezeMore = 0;
        bool shatteringCritical = false;
        bool shatterFrozen = !spell && Stat(global::Stat.GlacialHammerShatterFrozenEnemiesAt33PctLife) != 0;
        double contactAt = firstContactAt ?? AreaTime(player);
        int strikes = lacerate is not null ? 1 : SkillMultiStrike.StrikeCount(SkillsFor(player).EffectId(gem.Effect), Stat(global::Stat.BaseSkillNumberOfAdditionalHits),
            immediate, channelGeneration is not null, spell, wave);
        ISet<uint>? alreadyHit = priorTargets ?? SkillMultiStrike.SnapshotPriorTargets(once, strikes);
        List<(uint Id, SpawnedMonster M)> targets;
        int sweep;
        // Melee Splash victims and their damage multiplier (see MeleeSplash).
        // Per-victim index map allows overlapping splashes from distinct Ancestral Call spirit strikes without
        // misclassifying a struck monster's own direct hit as splash damage.
        var splashMore = new Dictionary<uint, double>();
        Dictionary<int, (double More, bool ColdOnly)>? splashByIndex = null;
        bool hasColdSplash = false;
        // Ice Nova's ring reaches each victim in turn (IceNovaRing) and Ground Slam's wave does the same by distance
        // (GroundSlamWave). Incinerate sweeps immediately while held and travels on release.
        bool ring = !immediate && SkillsFor(player).ActionHash(gem.Effect) == IceNovaRing.Action;
        bool travellingSweep = ring || wave || vaalWave || fissure || incinerateWave is not null;
        TectonicFissureUse? tectonic = null;
        int frostboltCap = ring ? Stat(global::Stat.IceNovaNumberOfFrostBoltsToCastOn) : 0;
        double frostboltMore = 1;
        bool hexblast = IsHexblastEffect(effectId);
        int conduitHitPct = shockConduit ? Stat(global::Stat.EnergyReleaseDamagePlusPctFinalPer5PctIncreasedDamageTakenFromShockOnTarget) : 0;
        bool hexblastExpanded = false;
        bool reaveGained = false;
        ReaveArc? reaveArc = null;
        bool elementalHit = !spell && Stat(global::Stat.ElementalHitNoDamageOfUnchosenElementalType) != 0;
        int element = 3, elementalHitContacts = 0;
        int elementalHitPerAilment = elementalHit ? Stat(global::Stat.ElementalHitDamagePlusPctFinalPerEnemyElementalAilment) : 0;
        HashSet<uint>? elementalHitStruck = null;
        (int Radius, double More)? elementalHitSplash = null;
        int artVariation = ring ? SkillArtVariation(player, gem.Gem) : 0;
        BladeFlurryBonus flurryBonus = default;
        double sweepStart = 0;
        double[] reach = [];
        (int X, int Y) fissureEnd = default;
        HashSet<uint> struck;
        int epoch = player.ProjectileEpoch;
        SunderWave? sunder = null;
        IceCrashUse? iceCrash = null;
        using (ProjectileMutation(player, advance: scheduledSession is null))
        {
            using var collectStats = new PlayerStatScope(player);
            double now = ProjectileWorldTime(player);
            if (!Current() || sacrifice is { Current: false }) return;
            if (holyPath) CreateConsecratedPathGroundLocked(player, centre, skillStats, now);
            if (effectId == VaalReapEffect && repeat == 0)
                ReleasePlayerVaalReapLocked(player, admittedGem, skillId, centre, radius, damageMore, now);
            addedChaos = sacrifice?.AddedChaos() ?? 0;
            // A freeze or stun that landed after this stage was paid interrupts it before the sweep.
            if (channelGeneration is not null
                && PlayerActionBlocked(player, AreaTime(player), AreaTime(player))) return;
            CastingIntensity(player, skillId)?.Complete();
            if (!spell && areaAction == IceCrashUse.Action && IceCrashUse.Handles(effectId) && scheduledSession is null)
            {
                centre = IceCrashUse.Impact(player, from, to, MeleeSkillReach(player, weapon, gem.Effect, skillStats));
                iceCrash = new(player, centre, epoch, hand, IceCrashUse.Cadence(effectId),
                    SkillAreaStats(player, areaStats, gem.Effect), skillStats, radiusMore * chargeRadius, radiusOverride,
                    excludeMonster, singleStrikeTarget, once, targetFilter);
                radius = iceCrash.Extent;
            }
            if (!spell && !immediate && triggeredCurrent is null && strikeIndex == 0)
            {
                int freezeMore = Stat(global::Stat.GlacialHammerThirdHitFreezeAsThoughDealtDamagePlusPct);
                bool alwaysCrit = Stat(global::Stat.GlacialHammerThirdHitAlwaysCrits) != 0;
                if ((freezeMore != 0 || alwaysCrit)
                    && ThirdGlacialHammerStrikeLocked(player, skillId, gem.Effect, action, now))
                {
                    glacialFreezeMore = freezeMore;
                    shatteringCritical = alwaysCrit;
                }
            }
            if (ownSlam && retainedAttack is null && strikeIndex == 0)
            {
                var slamOrigin = holyPath ? holyPathUse.Landing : from;
                var fissureAt = slamOrigin;
                foreach (var cell in GameServer.Core.World.ClientPathfinder.Line(slamOrigin, centre))
                {
                    if (!player.Layout.WalkableFor(cell.X, cell.Y, 0) || player.Barrier.Contains(cell)) break;
                    fissureAt = cell;
                }
                TriggerSlamSupportLocked(player, skillId, admittedGem, hand, weapon, offCritical, fissureAt, now,
                    global::Stat.SupportFissureTriggerFissureOnSlamSkillImpactChancePct, "TriggeredSupportFissure");
            }
            if (!spell && strikeIndex == 0 && retainedAttack is null
                && player.ProjectileRuntime is { HasBonespires: true } bonespires
                && (!immediate || IsLeapSlam(player, gem.Effect)) && SkillsFor(player).HasType(gem.Effect, "Slam"))
            {
                double spikeRange = wave ? SkillRadius(player, 37, areaStats, spell: false, gem.Effect) * radiusMore : radius;
                bonespires.DetonateBonespires(centre, spikeRange, now);
            }
            if (!spell && retainedAttack is null && areaAction == EarthshatterFissures.Action)
            {
                ScheduleEarthshatterLocked(player, skillId, gem, admittedGem, from, to, sequence, repeat, hand, weapon,
                    offCritical, criticalRoll, radiusMore * chargeRadius, damageMore * hitAndAilmentMore, ruthless,
                    cryExerted == true, seismicExerted, rallyingDamage, now);
                return;
            }
            if (retainedAttack is null && strikeIndex == 0 && areaAction == PerforateAction)
            {
                SchedulePerforateLocked(player, gem, admittedGem, from, to, sequence, repeat, hand, weapon, offCritical,
                    criticalRoll, radiusMore * chargeRadius, damageMore, ruthless, cryExerted == true, seismicExerted, now, rallyingDamage);
                return;
            }
            if (stormPeriod is double interval && strikeIndex == 0)
                CreateBladestormLocked(player, gem, admittedGem, hand, weapon, offCritical, from, to, interval,
                    sequence, now, radiusMore * chargeRadius, damageMore * hitAndAilmentMore, ruthless, cryExerted,
                    rallyingDamage, otherWarcries, criticalRoll);
            if (retainedAttack is null && strikeIndex == 0 && IsRageVortex(effectId))
                TryCreateRageVortexLocked(player, gem, admittedGem, hand, weapon, offCritical, from, to,
                    SupportedAttackSeconds(player, skillId, hand), sequence, now, radiusMore * chargeRadius,
                    damageMore * hitAndAilmentMore, ruthless, cryExerted, rallyingDamage, otherWarcries, criticalRoll);
            if (swordstorm && retainedAttack is null)
            {
                ScheduleSwordstormLocked(player, gem, admittedGem, weapon, criticalRoll, to, sequence, now, radius, damageMore, ruthless);
                return;
            }
            if (areaAction == GlacialShieldSwipeAction && retainedAttack is null)
            {
                ScheduleGlacialShieldSwipeLocked(player, gem, admittedGem, criticalRoll, to, sequence, now, radius, damageMore, ruthless);
                return;
            }
            if (areaAction == EviscerateAction && retainedAttack is null)
            {
                int width = (int)Math.Round(SkillSecondaryRadius(player, areaStats, spell: false, gem.Effect)
                    * radiusMore * chargeRadius);
                ScheduleEviscerateLocked(player, gem, admittedGem, weapon, criticalRoll, to, sequence, now,
                    radius, width, damageMore, ruthless);
                return;
            }
            if (areaAction == ShieldOfLightAction && retainedAttack is null)
            {
                int allyRadius = (int)Math.Round(SkillSecondaryRadius(player, areaStats, spell: false, gem.Effect)
                    * radiusMore * chargeRadius);
                ScheduleShieldOfLightLocked(player, gem, admittedGem, criticalRoll, to, sequence, now,
                    radius, allyRadius, damageMore, ruthless);
                return;
            }
            if (retainedAttack is null && strikeIndex == 0 && areaAction == HolyHammersAction)
            {
                ScheduleHolyHammersLocked(player, gem, admittedGem, from, to, sequence, repeat, hand, weapon, offCritical,
                    criticalRoll, radius, damageMore, ruthless, cryExerted == true, now, rallyingDamage, seismicExerted);
                return;
            }
            if (divineBlast && !immediate && strikeIndex == 0)
                ProjectilesFor(player).PlaceDivineBlastOrb(gem, centre, admittedGem, criticalRoll);
            if (strikeIndex == 0 && retainedAttack is null)
            {
                if (IsColdSnap(effectId))
                    ProjectilesFor(player).PlaceColdSnapGround(gem, centre, admittedGem, damageMore);
                else if (!immediate && IsVortexGround(effectId))
                    ProjectilesFor(player).PlaceVortexGround(centre, gem.Effect, admittedGem.Stats, damageMore * GhorrDotMore(player, skillId));
            }
            // Queued mana output may outlast movement: resolve a channel at its current position.
            if (channelGeneration is not null)
            {
                centre = player.Walk.Position(now);
                if (tumultContact)
                    radius = (int)Math.Round(CycloneHitRadius(player, skillId, gem.Effect, areaStats) * radiusMore * chargeRadius);
            }
            BladeFlurryChannel? flurry = flurryRelease;
            if (channelGeneration is int stageGeneration && IsBladeFlurry(player, gem.Effect))
            {
                if (!BladeFlurryChannels.TryGetValue(player, out flurry) || flurry.Generation != stageGeneration) return;
                GainBladeFlurryStage(player, flurry);
            }
            if (flurry is not null)
            {
                if (!BladeFlurryContact(player, flurry, areaStats, now, flurryRelease is not null, out centre, out radius)) return;
                flurryBonus = BladeFlurryStageBonus(flurry.Source.Stats, flurry.Stages, flurry.Maximum);
                hitAndAilmentMore *= flurryBonus.Damage;
            }
            if (retainedAttack is null && strikeIndex == 0 && effectId == "VolcanicFissureAltX" && areaAction is { } fissureAction)
            {
                var source = CaptureExertedAreaAttack(player, skillId, admittedGem, hand, weapon, offCritical,
                    damageMore, damageMore, "fissure", cryExerted == true, otherWarcries, rallyingDamage, criticalRoll);
                ScheduleSnakingFissureLocked(player, skillId, gem, source, from, to, now, fissureAction,
                    sequence, repeat, radiusMore * chargeRadius, criticalRoll, ruthless, cryExerted == true, seismicExerted, rallyingDamage, areaStats);
                return;
            }
            if (retainedAttack is null && strikeIndex == 0 && Stat(global::Stat.IsPlayerEarthquake) != 0)
                ScheduleEarthquakeAftershockLocked(player, skillId, gem, admittedGem, centre, sequence, hand, weapon,
                    offCritical, criticalRoll, now, radiusMore, damageMore, ruthless, cryExerted == true, seismicExerted, rallyingDamage, areaStats);
            if (!spell && strikeIndex == 0 && scheduledSession is null && triggeredCurrent is null)
            {
                bool cataclysm = Stat(global::Stat.QualityDisplayAlternateTectonicSlamIsGem) != 0;
                if (cataclysm || SkillsFor(player).EffectId(gem.Effect) == "TectonicSlam")
                {
                    var slam = CommitTectonicSlamLocked(player, skillId, gem.Effect, cataclysm, Stat, now);
                    radius = (int)Math.Floor(radius * slam.RadiusFactor);
                    damageMore *= slam.HitFactor;
                    if (areaAction == TectonicFissures.Action)
                    {
                        var area = SkillAreaStats(player, areaStats, gem.Effect);
                        int GetArea(uint key) => area.GetValueOrDefault(key);
                        double increased = 1 + SkillArea.Increased(GetArea, spell: false) / 100d;
                        double ordinaryArea = SkillArea.Modifier(GetArea, spell: false);
                        double size = radiusMore * slam.RadiusFactor
                            * Math.Max(0, 1 + GetArea(global::Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);
                        float Scale(int otherIncreased) => increased <= 0 ? 0
                            : (float)(Math.Floor(100 * Math.Sqrt(ordinaryArea / increased
                                * Math.Max(0, increased + otherIncreased / 100d))) / 100 * size);
                        uint repeatsLeft = (uint)Math.Max(0, MeleeAttackRepeats(player, skillId) - repeat);
                        var paths = TectonicFissures.Plan(from, to, sequence, player.Id, repeatsLeft,
                            slam.BranchChance, slam.ExtraBranch, Scale);
                        tectonic = new(player, paths, AreaTime(player), epoch, excludeMonster, singleStrikeTarget, once, targetFilter);
                    }
                }
            }
            if (!spell && strikeIndex == 0 && areaAction != EarthshatterFissures.Action
                && EarthshatterSpikes.TryGetValue(player.Area, out var spikes) && spikes.Count != 0
                && (!immediate || IsLeapSlam(player, gem.Effect) || retainedAttack is not null)
                && SkillsFor(player).HasType(gem.Effect, "Slam"))
            {
                // The client scans a circle for spikes even when Ground Slam's damage uses its forward wave.
                double spikeRange = wave ? SkillRadius(player, 37, areaStats, spell: false, gem.Effect) * radiusMore : radius;
                TriggerEarthshatterSpikesLocked(player, centre, spikeRange, now);
            }
            if (!spell && retainedAttack is null && IsTrarthusChainHook(effectId))
            {
                if (GemSkillInstanceDisabled(player, gem.Effect, skillId) is null
                    && SameTriggerSource(admittedGem, SupportedSkill(player, skillId)))
                    AttachTrarthusLocked(player, gem, admittedGem, to, targetId, now, hand, weapon, offCritical,
                        criticalRoll, sequence, radiusMore * chargeRadius, damageMore * hitAndAilmentMore,
                        ruthless, cryExerted, rallyingDamage);
                return;
            }
            if (cleaveAttack)
            {
                var cleaveFrom = player.Walk.Position(now);
                int arcRadius = CleaveRadius(player, gem.Effect, areaStats, cleaveFrom, now);
                var direction = cleaveFrom == to ? (0d, -1d) : GroundSlamWave.Direction(cleaveFrom, to);
                radius = Math.Max(0, (int)(arcRadius * radiusMore * chargeRadius));
                cleave = new(cleaveFrom, direction, radius);
                centre = cleaveFrom;
            }
            var reaveFrom = from;
            if (reave)
            {
                int stages = ReaveStages(player);
                var reaveStats = SkillAreaStats(player, skillStats, gem.Effect);
                double stageMore = 1 + Stat(global::Stat.ReaveAreaOfEffectPlusPctFinalPerStage) * stages / 100d;
                // The client scans from one body radius behind the player (FUN_141bdd210),
                // with a 22-cell basis before gem levels and area modifiers (FUN_141bd9540).
                radius = (int)Math.Floor(SkillArea.Radius(22, key => reaveStats.GetValueOrDefault(key),
                    spell: false, stageMore) * radiusMore);
                reaveFrom = player.Walk.Position(now);
                reaveArc = ReaveArea(reaveFrom, to, radius, Stat(global::Stat.ReaveRotationOnRepeat), repeat);
                centre = reaveArc.Value.Origin;
                if (Stat(global::Stat.SkillConvertPctPhysicalDamageToRandomElement) is int conversion and > 0)
                {
                    admittedGem = ReaveConversion(player, admittedGem, conversion);
                    skillStats = admittedGem.Stats;
                }
            }
            double reachLimit = wave ? waveLength : radius;
            if (areaAction == SunderWave.Action && !spell && !immediate)
                sunder = new(player, from, to, skillStats, SkillAreaStats(player, areaStats, gem.Effect),
                    radiusMore * chargeRadius, epoch, excludeMonster, singleStrikeTarget, once, targetFilter);
            // Ice Nova of Frostbolts expands from up to N active player Frostbolt projectiles near the aimed point,
            // with its native damage multiplier, instead of only expanding once around the caster.
            List<(int X, int Y)>? centres = null;
            if (frostboltCap > 0 && player.ProjectileRuntime is { Active: true } session)
            {
                var frostbolts = session.Runtime.Projectiles
                    .Where(p => p.Use.Owner.Id == player.Id
                        && p.Use.Payload is ProjectileOffense { FromTotem: false, FromTrapOrMine: false } shot
                        && SkillsFor(player).EffectId(shot.Effect) is "FrostBolt" or "FrostBoltAltX" or "FrostBoltAltY" or "FrostBoltRoyale")
                    .Select(p => (X: (int)Math.Round(p.Position.X), Y: (int)Math.Round(p.Position.Y)))
                    .Where(p => Dist(to, p) <= Math.Max(60, radius + 30))
                    .OrderBy(p => Dist(to, p))
                    .Take(frostboltCap)
                    .ToList();
                if (frostbolts.Count > 0)
                {
                    centres = frostbolts;
                    frostboltMore = Math.Max(0, 1 + Stat(global::Stat.IceNovaDamageWhenCastOnFrostboltPlusPctFinal) / 100.0);
                }
            }
            bool shapeUsesNearby = boneshatter is not null || lacerate is not null
                || cleave is not null || reaveArc is not null || crushingFist || nearbyOnly || shockConduit;
            IEnumerable<(uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance)> TargetsAt((int X, int Y) c) =>
                (contactTargets is null
                    ? (shapeUsesNearby ? player.Area.MonstersNear(c, radius) : player.Area.Monsters)
                    : contactTargets.Select(id => new KeyValuePair<uint, SpawnedMonster>(id, player.Area.Monsters.GetValueOrDefault(id)!))
                        .Where(entry => entry.Value is not null))
                .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
                .Select(e => (e.Key, e.Value, e.At, Distance: Dist(e.At, c)))
                .Where(e => e.Key != excludeMonster && e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0 && e.Value.OwnerId is null
                    && (singleStrikeTarget is null || e.Key == singleStrikeTarget)
                    && (e.Distance <= reachLimit + (crushingFist ? LivingCollision.Size(e.Value) : 0)
                        || contactTargets is not null || shieldWaves is not null
                        || lacerate is not null || cleave is not null || reaveArc is not null)
                    && (!crushingFist || !e.Value.WorldHidden && MeleeArcSight(player, c, e.At))
                    && (lacerate is null || !e.Value.WorldHidden && lacerate.Waves.Covers(lacerate.Phase, e.At, LivingCollision.Size(e.Value))
                        && MeleeArcSight(player, from, e.At))
                    && (cleave is not { } arc || !e.Value.WorldHidden
                        && arc.Covers(e.At, e.Distance, LivingCollision.Size(e.Value)) && MeleeArcSight(player, c, e.At))
                    && (reaveArc is not { } sweep || !e.Value.WorldHidden && sweep.Covers(e.At, LivingCollision.Size(e.Value))
                        && MeleeArcSight(player, reaveFrom, e.At))
                    && (strikeIndex > 0 ? !SkillMultiStrike.WasHitBeforeUse(alreadyHit, e.Key) : once?.Contains(e.Key) != true)
                    && (!wave || GroundSlamWave.Covers(waveDir, from, e.At, waveHalfAngle, waveLength))
                    && (targetFilter is null || targetFilter(e.Key, e.At)));
            bool meleeSingleStrike = !spell && singleStrikeTarget is null && contactTargets is null
                && targetFilter is null && boneshatter?.Pulse != true && infernalBlast is null && hammer is null
                && !IsSmite(gem.Effect) && sunder is null && iceCrash is null && tectonic is null && shieldUse is null
                && lacerate is null && cleave is null && reaveArc is null && !crushingFist && !wave && !vaalWave && !fissure
                && !infernalStrike && !katabasisStrike && !elementalHit && !pestilentStrike
                && SkillsFor(player).IsStrike(gem.Effect) && MeleeAttack(player, gem.Effect);
            List<(uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance)> found;
            if (fissure)
                found = [];
            else if (spell && IsBloodTendrils(effectId) && contactTargets is null)
            {
                var caster = CharacterPlayerStats(player);
                bool Allowed(uint id, (int X, int Y) at) => id != excludeMonster
                    && (singleStrikeTarget is null || id == singleStrikeTarget) && once?.Contains(id) != true
                    && targetFilter?.Invoke(id, at) != false;
                found = SelectBloodTendrils(player, from, to, targetId, now, skillStats, caster, Allowed)
                    .Select(pair =>
                    {
                        var at = pair.Value.Walk.Position(now);
                        return (pair.Key, pair.Value, at, Dist(at, from));
                    }).ToList();
            }
            else if (infernalStrike && singleStrikeTarget is null)
            {
                int extraReach = MeleeSkillReach(player, weapon, gem.Effect, skillStats) - WeaponFor(player).Range;
                uint primary = repeat > 0 && repeatTargets is not null && targetId == 0
                    ? 0 : LightningStrikeTarget(player, player.Walk.Position(now), to, targetId, now, extraReach);
                found = primary != 0 && player.Area.Monsters.TryGetValue(primary, out var struckTarget)
                    ? TargetsAt(struckTarget.Walk.Position(now)).Where(e => e.Key == primary).ToList() : [];
            }
            else if (katabasisStrike)
            {
                // The chilling area's radius does not increase the reach or target count of the strike.
                uint requested = singleStrikeTarget ?? targetId;
                if (requested != 0 && player.Area.Monsters.TryGetValue(requested, out var selected))
                    centre = selected.Walk.Position(now);
                int strikeReach = MeleeSkillReach(player, weapon, gem.Effect, skillStats) + 2;
                found = requested == 0 && repeat > 0 && repeatTargets is not null ? [] : TargetsAt(centre)
                    .Where(entry => (requested == 0 || entry.Key == requested) && !entry.Value.WorldHidden
                        && SwingInReach(player, entry.Value, from, entry.At, strikeReach))
                    .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key).Take(1).ToList();
            }
            else if (flickerStrike && singleStrikeTarget is null)
            {
                // Flicker Strike is a single-target melee Strike: only the teleported/clicked target (or nearest
                // hostile within melee strike reach when untargeted / on repeats after target death) is struck.
                int strikeReach = MeleeSkillReach(player, weapon, gem.Effect, skillStats) + 2;
                bool Eligible(uint id, SpawnedMonster monster, (int X, int Y) pos) =>
                    id != excludeMonster && monster.Hostile && !monster.Dead && monster.Life > 0
                    && monster.OwnerId is null && !monster.WorldHidden
                    && SwingInReach(player, monster, from, pos, strikeReach)
                    && (strikeIndex > 0 ? !SkillMultiStrike.WasHitBeforeUse(alreadyHit, id) : once?.Contains(id) != true)
                    && (targetFilter is null || targetFilter(id, pos));
                uint requested = targetId;
                if (requested != 0 && player.Area.Monsters.TryGetValue(requested, out var selected)
                    && !selected.Dead && selected.Life > 0)
                {
                    var selectedAt = selected.Walk.Position(now);
                    centre = selectedAt;
                    found = Eligible(requested, selected, selectedAt) ? [(requested, selected, selectedAt, 0d)] : [];
                }
                else if (requested != 0 && repeat == 0)
                    found = [];
                else
                    found = player.Area.Monsters
                        .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
                        .Where(e => Eligible(e.Key, e.Value, e.At))
                        .Select(e => (e.Key, e.Value, e.At, Distance: Dist(e.At, centre)))
                        .OrderBy(e => e.Distance).ThenBy(e => e.Key).Take(1).ToList();
            }
            else if (meleeSingleStrike)
            {
                int strikeReach = MeleeSkillReach(player, weapon, gem.Effect, skillStats) + 2;
                bool EligibleStrike(uint id, SpawnedMonster m) =>
                    id != excludeMonster && m.Hostile && !m.Dead && m.Life > 0 && m.OwnerId is null && !m.WorldHidden
                    && (strikeIndex > 0 ? !SkillMultiStrike.WasHitBeforeUse(alreadyHit, id) : once?.Contains(id) != true);
                (uint Key, SpawnedMonster Value, (int X, int Y) At, double Distance) primary = default;
                if (targetId != 0 && player.Area.Monsters.TryGetValue(targetId, out var targeted)
                    && EligibleStrike(targetId, targeted))
                {
                    var targetedAt = targeted.Walk.Position(now);
                    if (SwingInReach(player, targeted, from, targetedAt, strikeReach)
                        && (targetFilter is null || targetFilter(targetId, targetedAt)))
                        primary = (targetId, targeted, targetedAt, Dist(targetedAt, to));
                }
                if (primary.Value is null)
                {
                    // Ground-aimed melee strikes sweep only the forward 60-degree half-angle strike arc (0x141ca2d90).
                    double aimDx = to.X - from.X, aimDy = to.Y - from.Y;
                    double aimLen = Math.Sqrt(aimDx * aimDx + aimDy * aimDy);
                    bool InStrikeArc((int X, int Y) at)
                    {
                        if (aimLen == 0) return true;
                        double tx = at.X - from.X, ty = at.Y - from.Y;
                        double tLen = Math.Sqrt(tx * tx + ty * ty);
                        return tLen == 0 || aimDx * tx + aimDy * ty >= aimLen * tLen * 0.5;
                    }
                    primary = player.Area.Monsters
                        .Where(e => EligibleStrike(e.Key, e.Value))
                        .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
                        .Where(e => SwingInReach(player, e.Value, from, e.At, strikeReach) && InStrikeArc(e.At)
                            && (targetFilter is null || targetFilter(e.Key, e.At)))
                        .Select(e => (e.Key, e.Value, e.At, Distance: Dist(e.At, to)))
                        .OrderBy(e => e.Distance).ThenBy(e => e.Key)
                        .FirstOrDefault();
                }
                found = primary.Value is not null ? [primary] : [];
                if (primary.Value is not null) centre = primary.At;
            }
            else
            {
                var candidates = centres is null ? TargetsAt(centre) : centres.SelectMany(TargetsAt);
                found = sunder is not null || iceCrash is not null || tectonic is not null ? []
                    : shieldUse is null ? candidates.ToList() : candidates.Where(target =>
                    shieldUse.Includes(target.Key, target.At, LivingCollision.Size(target.Value))).ToList();
                if (elementalHit)
                {
                    element = SelectElementalHitElement(player, skillId, admittedGem, sequence, repeat);
                    if (element >= ElementalHitOnly.Length) return;
                    skillStats = new Dictionary<uint, int>(skillStats) { [ElementalHitOnly[element]] = 1 };
                    admittedGem = admittedGem with { Stats = skillStats };
                    int strikeReach = MeleeSkillReach(player, weapon, gem.Effect, skillStats) + 2;
                    var primary = found.Where(entry => (targetId == 0 || entry.Key == targetId)
                            && !entry.Value.WorldHidden && SwingInReach(player, entry.Value, from, entry.At, strikeReach))
                        .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key).FirstOrDefault();
                    found.Clear();
                    if (primary.Value is not null) found.Add(primary);
                }
                if (pestilentStrike && singleStrikeTarget is null)
                {
                    int strikeReach = MeleeSkillReach(player, weapon, gem.Effect, skillStats) + 2;
                    var origin = player.Walk.Position(now);
                    var primary = found.Where(entry => (targetId == 0 || entry.Key == targetId)
                            && !entry.Value.WorldHidden && SwingInReach(player, entry.Value, origin, entry.At, strikeReach))
                        .OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key).FirstOrDefault();
                    found.Clear();
                    if (primary.Value is not null) found.Add(primary);
                }
            }
            if (hexblast)
            {
                var primary = targetId != 0 ? found.Find(entry => entry.Key == targetId)
                    : found.OrderBy(entry => entry.Distance).ThenBy(entry => entry.Key).FirstOrDefault();
                found.Clear();
                if (primary.Value is not null)
                {
                    found.Add(primary);
                    centre = primary.At;
                    if (HexblastHex(primary.Value, now) is not null)
                        found.AddRange(TargetsAt(primary.At).Where(entry => entry.Key != primary.Key));
                }
            }
            // Hits that may reach each monster only once across several sweeps record it here.
            if (once is not null) foreach (var f in found) once.Add(f.Key);
            if (travellingSweep) sweepStart = AreaTime(player);
            if (travellingSweep && !fissure)
            {
                found.Sort((a, b) => a.Distance.CompareTo(b.Distance));
                reach = vaalWave
                    ? [.. found.Select(f => GroundSlamWave.VaalAdvanceSeconds(f.Distance, radius))]
                    : wave
                        ? [.. found.Select(f => GroundSlamWave.AdvanceSeconds(f.Distance))]
                        : incinerateWave is { } fireWave
                            ? [.. found.Select(f => f.Distance / fireWave.Speed)]
                            : [.. found.Select(f => IceNovaRing.Reach(f.Distance, radius, artVariation))];
            }
            if (fissure)
            {
                fissureEnd = VolcanicFissureSweep.End(player.Layout, from, to, radius);
                ScheduleFissureEruption(player, ProjectilesFor(player), skillId, gem, from, fissureEnd,
                    now, epoch, criticalRoll, sequence, repeat, damageMore, cryExerted == true, seismicExerted, radiusMore, rallyingDamage, fistArea);
            }
            targets = [.. found.Select(f => (f.Key, f.Value))];
            if (vaalSweep && ownerContact && Stat(global::Stat.VaalSweepAdditionalBaseRadiusForPush) is > 0 and var extraPushRadius)
            {
                var pushStats = SkillAreaStats(player, areaStats, gem.Effect);
                int pushBase = SkillArea.BaseRadius(effectId, pushStats.GetValueOrDefault) + extraPushRadius;
                double pushRadius = SkillArea.Radius(pushBase, pushStats.GetValueOrDefault, spell: false) * radiusMore * chargeRadius;
                PushVaalSweepOuterRingLocked(player, centre, radius, pushRadius, now, skillStats);
            }
            if (!travellingSweep && targetId == 0 && contactTargets is null && targetFilter is null && ownerContact
                && player.ProjectileRuntime is { Active: true } hydroRuntime)
                hydroRuntime.HydrospheresInArea(skillId, gem.Effect, centre, radius, spell, criticalRoll);
            sweep = targets.Count;
            // shortcut: spirit and echo targets come after the ring's own and get no ring delay; time them by their
            // distance too once the client's rule for them is read.
            struck = targets.Select(t => t.Id).ToHashSet();
            foreach (uint id in spirit)
                if (struck.Add(id) && player.Area.Monsters.TryGetValue(id, out var s) && !s.Dead && s.Life > 0
                    && (additionalStrikeTargets is null || s is { Hostile: true, OwnerId: null, WorldHidden: false }))
                    targets.Add((id, s));
            if (echo?.Centre is { } at)
                targets.AddRange(player.Area.MonstersNear(at, radius).Where(e => e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0
                    && Dist(e.Value.Walk.Position(now), at) <= radius && struck.Add(e.Key)).Select(e => (e.Key, e.Value)));
            if (elementalHit)
            {
                elementalHitStruck = struck;
                elementalHitContacts = targets.Count;
            }
            // Melee Splash: each distinct struck enemy splashes onto the enemies around it (Melee Strike skills only).
            // Each strike's splash excludes only its own strike target so distinct Ancestral Call spirit strikes can
            // overlap their splashes onto the same enemies (retail PoE behavior).
            if (!spell && hammer is null && allowMeleeSplash && boneshatter?.Pulse != true && infernalBlast is null
                && (targets.Count > 0 || elementalHit)
                && SkillsFor(player).IsStrike(gem.Effect) && MeleeAttack(player, gem.Effect))
            {
                var merged = SkillAreaStats(player, SupportedSkill(player, skillId).Stats, gem.Effect);
                int SplashStat(uint key) => merged.GetValueOrDefault(key);
                var ordinarySplash = MeleeSplash.Settings(SplashStat);
                bool coldOnly = ordinarySplash is null && effectId == "GlacialHammer"
                    && SplashStat(global::Stat.GlacialHammerMeleeSplashWithColdDamage) != 0;
                var strikeSplash = coldOnly ? MeleeSplash.Settings(SplashStat, inherentDamagePct: 0) : ordinarySplash;
                if (elementalHit) elementalHitSplash = ordinarySplash;
                else if (strikeSplash is { } splash)
                    foreach (var (strikeId, m) in targets.ToArray())
                    {
                        var splashAt = m.Walk.Position(now);
                        foreach (var (sid, sm) in player.Area.MonstersNear(splashAt, splash.Radius + 10))
                            if (sid != strikeId && sm.Hostile && !sm.Dead && sm.Life > 0 && sm.OwnerId is null && !sm.WorldHidden
                                && sm.Walk.Position(now) is var smAt
                                && MeleeSplash.InRange(splash.Radius, Dist(smAt, splashAt), LivingCollision.Size(sm))
                                && MeleeArcSight(player, splashAt, smAt))
                            {
                                (splashByIndex ??= [])[targets.Count] = (splash.More, coldOnly);
                                hasColdSplash |= coldOnly;
                                targets.Add((sid, sm));
                                once?.Add(sid);
                            }
                    }
            }
        }
        var fissureOrigin = ProjectileSession.Vector(from);
        var fissurePath = fissure ? ProjectileSession.Vector(fissureEnd) - fissureOrigin : default;
        double fissureLength = fissurePath.Length;
        var fissureDirection = fissurePath.Unit;
        double fissureFront = -1;
        List<(uint Id, SpawnedMonster M, double Distance)>? fissureContacts = fissure ? [] : null;

        async Task<bool> AddFissureContacts()
        {
            var contacts = fissureContacts!;
            contacts.Clear();
            while (fissureFront < fissureLength)
            {
                double speed = GroundSlamWave.CellsPerSecond;
                double next = fissureFront < 0 ? 0 : Math.Min(fissureLength, fissureFront + speed * FrameMs / 1000d);
                if (!await WaitProjectileTime(player, sweepStart + GroundSlamWave.AdvanceSeconds(next), epoch))
                    return false;
                using (ProjectileMutation(player, advance: scheduledSession is null))
                {
                    if (!player.ProjectileActive(epoch) || player.PlayerLife == 0) return false;
                    double start = Math.Max(0, fissureFront);
                    if (fissureFront >= 0)
                        next = Math.Clamp((AreaTime(player) - sweepStart) * speed, next, fissureLength);
                    fissureFront = next;

                    // The client's fissure checks the actors around each new path segment. Look up only the
                    // newly covered capsule, using the same area clock as the walkers.
                    var midpoint = fissureOrigin + fissureDirection * ((start + next) / 2);
                    double now = ProjectileWorldTime(player);
                    foreach (var (id, monster) in player.Area.MonstersNear((midpoint.X, midpoint.Y), radius + (next - start) / 2))
                    {
                        if (id == excludeMonster || !monster.Hostile || monster.Dead || monster.Life == 0 || monster.OwnerId is not null
                            || monster.WorldHidden || struck.Contains(id) || (singleStrikeTarget is not null && id != singleStrikeTarget)
                            || (strikeIndex > 0 ? SkillMultiStrike.WasHitBeforeUse(alreadyHit, id) : once?.Contains(id) == true)) continue;
                        var at = monster.Walk.Position(now);
                        double distance = VolcanicFissureSweep.ContactDistance(fissureOrigin, fissureDirection, start, next, at, radius);
                        if (double.IsFinite(distance) && (targetFilter is null || targetFilter(id, at)))
                            contacts.Add((id, monster, distance));
                    }
                    contacts.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Id.CompareTo(b.Id));
                    foreach (var (id, monster, _) in contacts)
                    {
                        struck.Add(id);
                        once?.Add(id);
                        targets.Add((id, monster));
                    }
                }
                if (contacts.Count > 0) return true;
            }
            return false;
        }

        // One simultaneous sweep, independent of notification latency. A holy hammer's hits are melee area hits that can
        // grant Fortification (the wiki's Holy Sweep of Hammerfalls); Rage stays with its sweep.
        bool fortificationGranted = shieldUse?.FortificationGranted == true || lacerate?.FortificationGranted == true;
        bool rageGranted = hammer is not null || shieldUse?.RageGranted == true || lacerate?.RageGranted == true; // Only a positive gain takes this sweep's latch.
        // The enemies this sweep struck and where, for Holy Sweep's hammers (RunHolyHammers).
        var holyHammers = hammer is null && !spell ? HolySweepHammers.For(Stat) : null;
        List<(uint Id, (int X, int Y) At)>? hammerTargets = holyHammers is not null ? [] : null;
        double bloodMore = BloodChargeDamageMore(player, Stat);
        bool bloodSpell = spell && IsBloodSpell(effectId);
        bool reap = bloodSpell && IsReap(effectId);
        BloodSpellCast? bloodDebuff = null;
        int landed = 0;
        if (infernalStrike && immolation) immolationUse ??= new();
        // One sweep, one hit: its offensive inputs are read once, at the first contact (inside the projectile mutation, after
        // earlier contacts caught up), and rolled per monster. They were computed again for every monster (a whole stat
        // calculation each), which spread one sweep's hits over a second in a crowd.
        Dictionary<uint, int>? playerStats = null;
        IReadOnlyDictionary<uint, int>? ailmentSkillStats = null;
        Penetration.PerType pen = default;
        HitResistances.Mods mods = default;
        int extraArcRolls = 0;
        AreaSkillDamageProfile sweepProfile = default!;
        AreaSkillDamageProfile? blindedProfile = null;
        AreaSkillDamageProfile? coldSplashProfile = null, blindedColdSplashProfile = null;
        DamagePacket? alternateBurningHit = null, alternateBlindedBurningHit = null;
        SweepHandHits? alternateBurningHands = null, alternateBlindedBurningHands = null;
        bool initiallyBurning = false;
        int burningMain = 0, burningOff = 0;
        SpiderDamageSource? sweepSpider = null, sweepOffSpider = null;
        double mainHandMore = 1, dualWieldMore = 1;
        int sweepMultiplier = 0;
        AttackAccuracyProfile accuracy = default;
        LeechSources? leech = null;
        bool weaponAttack = false, maceOrSceptreContact = false, clawAttack = false;
        bool primaryMace = false, mixedMace = false, captureHandHits = false;
        bool primaryFate = false, mixedFate = false;
        Item? weaponContactSource = null, secondWeaponContactSource = null;
        WeaponHitTrigger[]? weaponTriggers = null;
        BowKillTrigger? bowKillTrigger = null;
        PlayerSkillSource? goreShockwave = null;
        TinctureKillBonus? tinctureKill = null;
        IReadOnlyDictionary<uint, int>? weaponLocal = null, offHandLocal = null;
        int weaponWitherChance = 0;
        string? sweepWeaponClass = null, secondSweepWeaponClass = null;
        ImpaleRules impale = default, criticalImpale = default;
        // Every monster gets its hit before the sweep's deaths run their loot, experience and quest work, and before a
        // Mirrored monster's reflected ailments reach the player (its freeze would end the action between two targets).
        var deaths = new List<(uint Id, SpawnedMonster M)>();
        var reflected = new List<MonsterElementalAilments.Effect>();
        PlayerStatScope? sweepStats = null;
        HitRollModifiers hitRolls = default, sweepDamageRoll = default;
        long criticalDoubleDamage = 0, vsBleedingCritIncrease = 0, vsFullLifeCritIncrease = 0;
        double overexertionMore = 1;
        int hitExertWarcries = 0, exertedCritBonus = 0, baseSourceMultiplier = 0, perChill = 0;
        bool isMeleeSkill = false, isAttackSkill = false, isStrikeSkill = false, isMovementSkill = false, isRetaliationSkill = false;
        int retaliationRageOnHit = 0;
        bool isLeapSlam = false, ignoresProximityShield = false, removeChillOnHit = false;
        bool hasProfaneGroundChance = false, hasElusiveCrit = false, cachedElusiveActive = false;
        bool sweepCritReady = false, extraCritCached = false;
        int sweepUseCrit = 0, cachedExtraUseCrit = 0;
        int? sweepCritVsBlinded = null, cachedExtraCritVsBlinded = null;
        GroundCritical sweepCritVsGround = default, cachedExtraCritVsGround = default;
        long cachedTargetExtraCrit = 0;
        Cull cullNormal = default, cullCritical = default;
        KillLootSupport sweepKillLoot = default;
        BlindHitInput sweepBlind = default;
        AttackAilmentGains sweepAttackGains = default;
        IReadOnlyDictionary<uint, int> fortifySkill = skillStats;
        string? impactArt = !spell && hammer is null ? MeleeImpactArt(effectId) : null;
        int settledDeaths = 0;

        async Task SettleSweep()
        {
            if (reflected.Count > 0 && playerStats is not null)
                using (ProjectileMutation(player, advance: scheduledSession is null))
                    ReflectPendingAilmentsLocked(player, reflected, ProjectileWorldTime(player), playerStats, AreaRng(player));
            if (settledDeaths < deaths.Count)
            {
                bool sentRemaining = false;
                using (HoldMonstersRemaining(player))
                {
                    while (settledDeaths < deaths.Count)
                    {
                        var (deadId, dead) = deaths[settledDeaths++];
                        if (scheduledSession is { } scheduled)
                            CommitProjectileKill(scheduled, deadId, dead, scheduled.Runtime.Now, AreaRng(player),
                                playerKill: ownerContact, skillStats: skillStats, meleeKill: isMeleeSkill);
                        else
                        {
                            sentRemaining = true;
                            await MonsterKilled(player, deadId, dead, byMinion: false, byHit: true, skillStats: skillStats, meleeKill: isMeleeSkill);
                        }
                    }
                }
                if (sentRemaining) await SendRemainingMonsters(player);
            }
        }

        bool primaryChargeUsed = false;
        try
        {
            for (int victim = 0; ; victim++)
            {
                if (victim == targets.Count)
                {
                    if (sunder is not null)
                    {
                        sweepStats?.Dispose();
                        sweepStats = null;
                        sweepCritReady = false;
                        extraCritCached = false;
                        await SettleSweep();
                        if (!await sunder.AppendContacts(targets)) break;
                    }
                    else if (iceCrash is not null)
                    {
                        sweepStats?.Dispose();
                        sweepStats = null;
                        sweepCritReady = false;
                        extraCritCached = false;
                        await SettleSweep();
                        if (!await iceCrash.AppendContacts(targets)) break;
                    }
                    else if (tectonic is not null)
                    {
                        sweepStats?.Dispose();
                        sweepStats = null;
                        sweepCritReady = false;
                        extraCritCached = false;
                        await SettleSweep();
                        if (!await tectonic.AppendContacts(targets)) break;
                    }
                    else if (!fissure || !await AddFissureContacts()) break;
                }
                if (hexblast && victim > 0 && !hexblastExpanded) break;
                var (id, m) = targets[victim];
                (double More, bool ColdOnly) strikeSplash = default;
                double splashScale = 1;
                bool indexedSplash = splashByIndex?.TryGetValue(victim, out strikeSplash) == true;
                bool isSplashVictim = indexedSplash || splashMore.TryGetValue(id, out splashScale);
                if (indexedSplash) splashScale = strikeSplash.More;
                bool coldSplash = indexedSplash && strikeSplash.ColdOnly;
                bool sunderShockwave = sunder?.IsShockwave == true;
                // A ring and a wave arrive over time: the victim nearest the caster (or the player) first, each one when its
                // front reaches it. A retired wave (death, area change, a closed connection) stops the rest of the sweep.
                if (travellingSweep && victim < reach.Length && reach[victim] > 0
                    && !await WaitProjectileTime(player, sweepStart + reach[victim], epoch))

                {
                    if (wave || vaalWave) Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: the wave was retired "
                        + $"{AreaTime(player) - sweepStart:0.###} s in, {targets.Count - victim} monster(s) left unhit");
                    break;
                }
                if ((wave || vaalWave) && victim < reach.Length)
                {
                    double cellsPerSecond = vaalWave ? radius / GroundSlamWave.VaalTravelSeconds : GroundSlamWave.CellsPerSecond;
                    Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name} wave reaches 0x{id:x} at {reach[victim] * cellsPerSecond:0.#} cells {reach[victim]:0.###} s after the slam");
                }
                MonsterHit? applied;
                byte hitCode;
                int damage;
                bool critical;
                string? resistance;
                List<byte[]>? ignited = null, bled = null;
                string igniteLog = "", bleedLog = "";
                StunHit stun;
                SpawnedMonster.NativeKnockback? nativeKnockback = null;
                using (ProjectileMutation(player, advance: scheduledSession is null))
                {
                    // Catch up earlier projectile contacts before reading any live offensive input. The first accepted
                    // target opens one fresh character scope, which every victim reuses until this sweep's loop exits.
                    if (player.Closed || player.LeavingArea || player.RageRetired || (triggeredCurrent is null && player.PlayerLife == 0) || player.Paused
                        || (sunder is not null || iceCrash is not null || tectonic is not null) && !player.ProjectileActive(epoch)
                        || !(travellingSweep || hammer is not null || sunder is not null || iceCrash is not null || tectonic is not null)
                            && (!Current() || !holdsItsSwing && !preservesSwing && cooldownUse is null
                                && triggeredCurrent is null && !PlayerActionCurrent(player, action))) break;
                    if (m.Dead || m.Life == 0 || !m.Hostile
                        || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m)) continue;
                    double conduitShock = shockConduit ? m.Ailments.Magnitude(ConduitShock, ProjectileWorldTime(player)) : 0;
                    if (shockConduit && (conduitShock <= 0 || !ConduitTarget(player, id, m))) continue;
                    if (incinerateWave is not null && targetFilter is not null
                        && !targetFilter(id, m.Walk.Position(AreaTime(player)))) continue;
                    if (sweepStats is null)
                    {
                        sweepStats = new PlayerStatScope(player, fresh: true);
                        sweepCritReady = false;
                        extraCritCached = false;
                    }
                    bool freshPlayer = playerStats is null;
                    if (playerStats is null)
                    {
                        playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
                        if (bloodSpell)
                            bloodDebuff = CaptureBloodSpell(player, skillId, reap, playerStats, skillStats,
                                bloodMore * damageMore, ProjectileWorldTime(player));
                        if (!spell && linkedSource && SkillsFor(player).IsMelee(gem.Effect)
                            && admittedGem.WornGrant is not { EffectId: GoreShockwaveEffect })
                            goreShockwave = GoreShockwaveForHit(player, playerStats);
                        if (spell) extraArcRolls = ArcExtraRolls(player, effectId, playerStats);
                        // Capture the admitted gem and actual source weapon once. The ordinary main hand keeps its local
                        // sources; a shield skill's off hand intentionally carries none of the main hand's local values.
                        var shield = spell || retainedAttack is not null ? null : ShieldWeapon(player, skillId);
                        // A dual-wielded use swings its hand's weapon (AttackHands); both hands at once add the off hand's
                        // hit to the main hand's (SupportedSwingHit), each from its own captured inputs.
                        var swingWeapon = retainedAttack?.Weapon ?? shield ?? OffHandSwing(player, hand);
                        var sourceWeapon = retainedAttack?.Weapon ?? shield ?? HandWeapon(player, hand);
                        if (!spell) sweepWeaponClass = sourceWeapon.ItemClass ?? "";
                        var local = spell || shield is not null ? null : sourceWeapon.LocalSources;
                        weaponLocal = local;
                        bool attackContact = !spell && shield is null && SkillsFor(player).IsAttack(gem.Effect);
                        weaponAttack = attackContact && sourceWeapon.ItemClass is not null;
                        if (weaponAttack)
                        {
                            clawAttack = WeaponIdentity.CountsAs(sourceWeapon.ItemClass, local, "Claw");
                            tinctureKill = TinctureKillBonusFor(player, playerStats, hand);
                            weaponContactSource = SkeletonWeaponContactSource(player, hand, local);
                            weaponWitherChance = local?.GetValueOrDefault(global::Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0;
                        }
                        bool? hitArea = boneshatter?.Pulse ?? (infernalBlast is not null ? true
                            : infernalStrike || pestilentStrike ? false : IsSmite(gem.Effect) ? singleStrikeTarget is null : (bool?)null);
                        int paidLifeCost = sacrifice?.LifePaid ?? 0;
                        if (SupportedHitInputsFor(player, skillId, weapon: sourceWeapon, charges: discharge?.Charges,
                                capturedGem: admittedGem, area: hitArea, paidLifeCost: paidLifeCost) is not { } capturedInputs) break;
                        var bothOff = shield is null && hand == AttackHand.Both ? OffhandWeaponFor(player) : null;
                        var offInputs = bothOff is not null
                            ? SupportedHitInputsFor(player, skillId, weapon: bothOff, charges: discharge?.Charges,
                                capturedGem: admittedGem, area: hitArea, paidLifeCost: paidLifeCost)
                            : null;
                        primaryMace = attackContact && !capturedInputs.Secondary && MaceOrSceptreContact(sourceWeapon.ItemClass, local);
                        bool offMace = attackContact && offInputs is { Secondary: false }
                            && MaceOrSceptreContact(bothOff?.ItemClass, bothOff?.LocalSources);
                        maceOrSceptreContact = primaryMace || offMace;
                        mixedMace = offInputs is not null && primaryMace != offMace
                            && (playerStats.GetValueOrDefault(global::Stat.AllDamageFromMaceAndSceptreAlsoChills) != 0
                                || skillStats.GetValueOrDefault(global::Stat.AllDamageFromMaceAndSceptreAlsoChills) != 0);
                        primaryFate = attackContact && !capturedInputs.Secondary
                            && local?.GetValueOrDefault(global::Stat.LocalHitsAlwaysInflictElementalAilments) > 0;
                        bool offFate = attackContact && offInputs is { Secondary: false }
                            && bothOff?.LocalSources?.GetValueOrDefault(global::Stat.LocalHitsAlwaysInflictElementalAilments) > 0;
                        mixedFate = offInputs is not null && primaryFate != offFate;
                        captureHandHits = mixedMace || mixedFate;
                        if (ownerContact && attackContact && !capturedInputs.Secondary
                            && (weaponAttack || sourceWeapon.Melee && SkillsFor(player).IsMelee(gem.Effect)))
                        {
                            weaponTriggers = retainedAttack is null
                                ? CaptureWeaponHitTriggers(player, skillId, hand, sourceWeapon, offInputs is null ? null : bothOff)
                                : retainedAttack.WeaponHitTriggers;
                            TriggerGhostCannonsOnAttackLocked(player, hand, sourceWeapon, offInputs is null ? null : bothOff,
                                m.Walk.Position(AreaTime(player)), AreaTime(player));
                        }
                        if (ownerContact && weaponAttack && !capturedInputs.Secondary && retainedAttack is null)
                            bowKillTrigger = CaptureBowKillTrigger(player, sourceWeapon, playerStats);
                        if (weaponAttack && offInputs is not null)
                        {
                            offHandLocal = bothOff?.LocalSources;
                            secondWeaponContactSource = SkeletonWeaponContactSource(player, AttackHand.Off, offHandLocal);
                            secondSweepWeaponClass = bothOff?.ItemClass;
                            clawAttack |= WeaponIdentity.CountsAs(secondSweepWeaponClass, bothOff?.LocalSources, "Claw");
                            weaponWitherChance = Math.Max(weaponWitherChance,
                                offHandLocal?.GetValueOrDefault(global::Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0);
                        }
                        // Sacrifice's prepaid chaos is flat added damage. Apply the admitted skill's effectiveness
                        // before the shared hit and ailment ancestry, so increases, more multipliers and prohibition
                        // rules see it exactly as they see any other spell-added damage.
                        if (addedChaos > 0 || prepaidRawExtra > 0 || baseChaos > 0)
                        {
                            double added = baseChaos + ((double)addedChaos + prepaidRawExtra) * AddedEffectiveness(player, admittedGem.Effect, admittedGem.Level);
                            capturedInputs = capturedInputs with
                            {
                                Raw = capturedInputs.Raw.Add(DamageType.Chaos, new(added, added)),
                            };
                            offInputs = offInputs is null ? null : offInputs with
                            {
                                Raw = offInputs.Raw.Add(DamageType.Chaos, new(added, added)),
                            };
                        }
                        int totalExertWarcries = !attack ? 0 : (cryExerted == true ? 1 : 0) + otherWarcries + (rallyingDamage.HasValue ? 1 : 0);
                        long exertedIncreased = !attack ? 0 : ExertedAttackIncreasedDamage(playerStats, skillStats,
                            totalExertWarcries, seismicExerted, ancestralTargets > 0);
                        long additionalIncreased = PlayerHitDamage.VsBlindedDamageStat is var key
                            ? (long)playerStats.GetValueOrDefault(key) + admittedGem.Stats.GetValueOrDefault(key) : 0;
                        DamagePacket Hit(long increased, out SweepHandHits? handHits, bool? burning = null)
                        {
                            SweepHandHits? capturedHands = null;
                            DamagePacket HandHit(SupportedHitInputs inputs) => SupportedHitFrom(
                                burning is bool active ? inputs with
                                { BurningWeaponMeleeBonus = active ? inputs.BurningWeaponMeleeModifier : 0 } : inputs,
                                suppress: !mirageProxy, additionalIncreased: increased);
                            var hit = shield is not null ? HandHit(capturedInputs)
                                : SupportedSwingHit(player, skillId, hand, w =>
                                {
                                    bool isOff = w is not null && offInputs is not null;
                                    var result = HandHit(isOff ? offInputs! : capturedInputs);
                                    if (captureHandHits)
                                    {
                                        var captured = capturedHands ?? new SweepHandHits(DamagePacket.Empty, DamagePacket.Empty);
                                        capturedHands = isOff ? captured with { Off = result } : captured with { Main = result };
                                    }
                                    return result;
                                });
                            handHits = capturedHands;
                            if (handHits is { } parts)
                            {
                                var (mainMore, _) = HandDamageMore(player, admittedGem.Stats);
                                handHits = parts with { Main = mainMore == 1 ? parts.Main : parts.Main.Scale(mainMore) };
                            }
                            if (ruthless.HitMore != 1) hit = hit.Scale(ruthless.HitMore);
                            if (scaledBlastChaos > 0) hit = hit.Add(DamageType.Chaos, new(scaledBlastChaos, scaledBlastChaos));
                            return hit;
                        }
                        burningMain = capturedInputs.BurningWeaponMeleeModifier;
                        burningOff = offInputs?.BurningWeaponMeleeModifier ?? 0;
                        if (burningMain != 0 || burningOff != 0)
                        {
                            initiallyBurning = capturedInputs.BurningWeaponMeleeBonus != 0 || (offInputs?.BurningWeaponMeleeBonus ?? 0) != 0;
                            alternateBurningHit = Hit(exertedIncreased, out alternateBurningHands, !initiallyBurning);
                            if (additionalIncreased != 0)
                                alternateBlindedBurningHit = Hit(exertedIncreased + additionalIncreased, out alternateBlindedBurningHands, !initiallyBurning);
                        }
                        AreaSkillDamageProfile Profile(long increased, DamageType? ailmentSourceType = null)
                        {
                            var hit = Hit(increased, out var handHits);
                            var ailmentInputs = ailmentSourceType is null ? capturedInputs
                                : capturedInputs with { AilmentSourceType = ailmentSourceType };
                            var (handMain, handDual) = !spell && shield is null
                                ? HandDamageMore(player, admittedGem.Stats) : (1d, 1d);
                            if (hand == AttackHand.Off) handMain = 1;
                            bool isMelee = SkillsFor(player).IsMelee(gem.Effect);
                            string primaryHand = spell ? "spell" : hand == AttackHand.Off ? "off_hand" : "main_hand";
                            var mainIgnite = SupportedHandIgnite(player, skillId, spell, primaryHand, playerStats, ailmentInputs, increased);
                            var mainBleed = SupportedHandBleed(player, skillId, spell, primaryHand, playerStats, swingWeapon, isMelee, ailmentInputs, increased);
                            var mainPoison = SupportedHandPoison(player, skillId, spell, primaryHand, playerStats, swingWeapon, ailmentInputs, increased);
                            MonsterIgnites.Settings? offIgnite = null, offBleed = null;
                            MonsterPoisons.Settings? offPoison = null;
                            if (!spell && shield is null && offInputs is not null && bothOff is not null)
                            {
                                var offAilmentInputs = ailmentSourceType is null ? offInputs
                                    : offInputs with { AilmentSourceType = ailmentSourceType };
                                offIgnite = SupportedHandIgnite(player, skillId, false, "off_hand", playerStats, offAilmentInputs, increased);
                                offBleed = SupportedHandBleed(player, skillId, false, "off_hand", playerStats, bothOff, isMelee, offAilmentInputs, increased);
                                offPoison = SupportedHandPoison(player, skillId, false, "off_hand", playerStats, bothOff, offAilmentInputs, increased);
                            }
                            var result = new AreaSkillDamageProfile(hit,
                                MergeSwingAilment(mainIgnite, offIgnite, handMain, handDual),
                                MergeSwingAilment(mainBleed, offBleed, handMain, handDual),
                                MergeSwingPoison(mainPoison, offPoison, handMain, handDual)) { HandHits = handHits };
                            return mixedFate
                                ? WithSwingWeaponIgnite(result, mainIgnite, offIgnite, primaryFate, handMain, handDual)
                                : result;
                        }
                        sweepProfile = Profile(exertedIncreased);
                        double targetEffectiveness = AddedEffectiveness(player, admittedGem.Effect, admittedGem.Level);
                        sweepSpider = CaptureSpiderDamage(player, capturedInputs, targetEffectiveness, context: true, local: local,
                            bow: false, offHand: hand == AttackHand.Off,
                            required: HasLocalTargetDamage(bothOff?.LocalSources) || (offInputs?.Conversion.HasRandomElementGain ?? false),
                            extraIncreased: exertedIncreased, forMarkedTarget: true);
                        if (sweepSpider is not null && !spell && shield is null)
                        {
                            if (hand != AttackHand.Off)
                                (mainHandMore, dualWieldMore) = HandDamageMore(player, admittedGem.Stats);
                            else
                                (_, dualWieldMore) = HandDamageMore(player, admittedGem.Stats);
                            if (offInputs is not null)
                                sweepOffSpider = CaptureSpiderDamage(player, offInputs, targetEffectiveness, context: true,
                                    local: OffhandWeaponFor(player)?.LocalSources, bow: false, offHand: true, required: true,
                                    extraIncreased: exertedIncreased);
                        }
                        if (additionalIncreased != 0) blindedProfile = Profile(exertedIncreased + additionalIncreased);
                        if (hasColdSplash)
                        {
                            coldSplashProfile = Profile(exertedIncreased, DamageType.Cold);
                            blindedColdSplashProfile = additionalIncreased == 0 ? null
                                : Profile(exertedIncreased + additionalIncreased, DamageType.Cold);
                        }
                        pen = Penetration.Of(playerStats, Stats, attack: !spell, skillStats, local);
                        if (!spell && effectId == "FrostBlades"
                            && playerStats.GetValueOrDefault(Penetration.ElementalProhibition) == 0
                            && skillStats.GetValueOrDefault(Penetration.ElementalProhibition) == 0)
                            pen = pen with { Cold = ActorScale.Saturate((long)pen.Cold
                                + playerStats.GetValueOrDefault(global::Stat.FrostBladesMeleeDamagePenetratesPctColdResistance)
                                + skillStats.GetValueOrDefault(global::Stat.FrostBladesMeleeDamagePenetratesPctColdResistance)) };
                        mods = HitResistMods(playerStats, skillStats, local);
                        sweepMultiplier = (retainedAttack?.CriticalMultiplier ?? SupportedCriticalMultiplier(player, skillId, sourceWeapon))
                            + flurryBonus.CriticalMultiplier;
                        if (!spell)
                        {
                            long exertedAcc = !attack ? 0 : ExertedAttackAccuracyIncrease(totalExertWarcries, playerStats, skillStats);
                            accuracy = retainedAttack is not null
                                ? retainedAttack.Accuracy
                                : SupportedAccuracy(player, skillId, hand, exertedAcc);
                        }
                        bool meleeStrike = !spell && SkillsFor(player).IsMelee(gem.Effect);
                        leech = MasteryMechanics.WithClawHandGain(
                            HitLeechSources(playerStats, !spell, skillStats, local, meleeStrike,
                                secondary: hitPlan.Kind == SkillHitKind.Secondary),
                            playerStats, sourceWeapon, hand == AttackHand.Off);
                        impale = WeaponImpaleRules(playerStats, Stats, !spell, skillStats, spell || shield is not null ? null : sourceWeapon, melee: meleeStrike);
                        criticalImpale = WeaponImpaleRules(playerStats, Stats, !spell, skillStats, spell || shield is not null ? null : sourceWeapon, critical: true, melee: meleeStrike);
                        if (removeStunAndKnockback)
                        {
                            var adjusted = new Dictionary<uint, int>(skillStats)
                            {
                                [global::Stat.BaseGlobalChanceToKnockbackPct] = -playerStats.GetValueOrDefault(global::Stat.BaseGlobalChanceToKnockbackPct),
                            };
                            ailmentSkillStats = adjusted;
                        }
                        else if (extraKnockbackDistancePct != 0 || (offHandWeapon && skillStats.GetValueOrDefault(global::Stat.GlobalKnockback) != 0))
                        {
                            var adjusted = new Dictionary<uint, int>(skillStats);
                            if (extraKnockbackDistancePct != 0)
                                adjusted[global::Stat.KnockbackDistancePlusPct] = adjusted.GetValueOrDefault(global::Stat.KnockbackDistancePlusPct) + extraKnockbackDistancePct;
                            if (offHandWeapon && adjusted.GetValueOrDefault(global::Stat.GlobalKnockback) != 0
                                && adjusted.GetValueOrDefault(global::Stat.BaseGlobalChanceToKnockbackPct) < 100)
                                adjusted[global::Stat.BaseGlobalChanceToKnockbackPct] = 100;
                            ailmentSkillStats = adjusted;
                        }
                        else
                            ailmentSkillStats = skillStats;
                        if (retaliation)
                        {
                            uint durationKey = global::Stat.RetaliationSkillsAllAilmentDurationPlusPct;
                            long duration = (long)playerStats.GetValueOrDefault(durationKey) + skillStats.GetValueOrDefault(durationKey);
                            if (duration != 0)
                            {
                                uint ailmentDurationKey = global::Stat.BaseAllAilmentDurationPlusPct;
                                ailmentSkillStats = new Dictionary<uint, int>(ailmentSkillStats)
                                {
                                    [ailmentDurationKey] = ActorScale.Saturate(ailmentSkillStats.GetValueOrDefault(ailmentDurationKey) + duration),
                                };
                            }
                        }
                        if (weaponAttack)
                            ailmentSkillStats = WithWeaponHandDebuffStats(ailmentSkillStats, playerStats, local,
                                offHand: hand == AttackHand.Off, otherWeapon: offInputs is not null ? bothOff?.LocalSources : null);
                        var skillCatalog = SkillsFor(player);
                        isMeleeSkill = !spell && skillCatalog.IsMelee(gem.Effect);
                        isRetaliationSkill = skillCatalog.IsRetaliation(gem.Effect);
                        if (isRetaliationSkill)
                            retaliationRageOnHit = ActorScale.Saturate((long)playerStats.GetValueOrDefault(global::Stat.RetaliationSkillsGainXRagePerEnemyHit)
                                + skillStats.GetValueOrDefault(global::Stat.RetaliationSkillsGainXRagePerEnemyHit));
                        isAttackSkill = !spell && skillCatalog.IsAttack(gem.Effect);
                        isStrikeSkill = !spell && skillCatalog.IsStrike(gem.Effect);
                        isMovementSkill = skillCatalog.IsMovement(gem.Effect);
                        isLeapSlam = IsLeapSlam(player, gem.Effect);
                        ignoresProximityShield = Stat(global::Stat.IgnoresProximityShield) != 0;
                        perChill = GolemStat(skillStats, global::Stat.FrostblinkDamagePlusPctFinalPer5PctChillEffectOnTarget);
                        removeChillOnHit = GolemStat(skillStats, global::Stat.RemoveChillOnEnemyWhenYouHit) != 0;
                        hitRolls = HitRollsFor(playerStats);
                        hitExertWarcries = !attack ? 0 : (cryExerted == true ? 1 : 0) + otherWarcries + (rallyingDamage.HasValue ? 1 : 0);
                        bool finalSpellRepeat = repeat == SpellRepeats(player, skillId, gem.Effect);
                        sweepDamageRoll = WithExertedAttackRollModifiers(hitRolls.WithoutDamageScaling()
                            .ForSkill(Stat, spell, finalRepeat: finalSpellRepeat,
                                intelligence: player.Pools.Intelligence, elementalSkill: IsElementalSkill(player, gem.Effect),
                                effectId: effectId, area: skillCatalog.IsArea(gem.Effect)),
                            cryExerted == true, hitExertWarcries, playerStats, skillStats)
                            .ForWeapon(weaponLocal).WithSkillLuck(extraArcRolls);
                        criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, skillStats);
                        overexertionMore = !attack ? 1 : ExertedAttackMore(skillStats, cryExerted == true, otherWarcries, rallyingDamage,
                            playerStats, ambush: retainedAttack?.AmbushExerted ?? criticalRoll.AmbushExerted);
                        exertedCritBonus = !attack ? 0 : ActorScale.Saturate((long)ExertedAttackBonusCritPermyriad(hitExertWarcries, playerStats, skillStats)
                            + criticalRoll.AmbushBaseCrit);
                        vsBleedingCritIncrease = spell ? 0
                            : (long)Stat(global::Stat.CriticalStrikeChancePlusPctVsBleedingEnemies)
                                + playerStats.GetValueOrDefault(global::Stat.CriticalStrikeChancePlusPctVsBleedingEnemies);
                        vsFullLifeCritIncrease = (long)Stat(global::Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct)
                            + playerStats.GetValueOrDefault(global::Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct);
                        hasElusiveCrit = skillStats.GetValueOrDefault(global::Stat.AdditionalCriticalStrikeChancePermyriadWhileAffectedByElusive) != 0;
                        cachedElusiveActive = hasElusiveCrit && ElusiveFactor(player) > 0;
                        baseSourceMultiplier = ActorScale.Saturate((long)sweepMultiplier + (attack && retainedAttack is null ? criticalRoll.AmbushCritMultiplier : 0));
                        cullNormal = Cull.Of(playerStats, skillStats, critical: false, spell).WithWeapon(weaponLocal);
                        cullCritical = Cull.Of(playerStats, skillStats, critical: true, spell).WithWeapon(weaponLocal);
                        sweepKillLoot = KillLootSupport.Read(skillStats);
                        sweepBlind = WithWeaponHandBlind(
                            BlindHitInput.Capture(playerStats, skillStats, weaponLocal).WithWeapon(offHandLocal),
                            playerStats, skillStats, offHandWeapon);
                        sweepAttackGains = AttackAilmentGains.Capture(playerStats, ownerContact && isAttackSkill);
                        fortifySkill = WithStrikeFortifySkillStat(playerStats, skillStats, isStrikeSkill) ?? skillStats;
                        hasProfaneGroundChance = FlaskGrounds.ProfaneChance(key => playerStats.GetValueOrDefault(key)) > 0;
                    }
                    // The target's condition is chosen before accuracy, crit RNG, on-hit hooks and the hit's own Blind.
                    bool useBlindedProfile = blindedProfile is not null && Blinded(player, id);
                    var profile = coldSplash
                        ? (useBlindedProfile ? blindedColdSplashProfile ?? coldSplashProfile : coldSplashProfile)!
                        : useBlindedProfile ? blindedProfile! : sweepProfile;
                    double hitAt = ProjectileWorldTime(player);
                    // Both hit variants use the admitted hand. Contacts can straddle a change in burning state.
                    bool burningChanged = alternateBurningHit is not null && PlayerBurningAt(player, hitAt) != initiallyBurning;
                    if (burningChanged)
                        profile = profile with
                        {
                            Hit = useBlindedProfile ? alternateBlindedBurningHit! : alternateBurningHit!,
                            HandHits = useBlindedProfile ? alternateBlindedBurningHands : alternateBurningHands,
                        };
                    bool blindedAtContact = Blinded(player, id, hitAt);
                    var addedPhysical = PoachersAddedPhysical(m, hitAt).Add(MasterOfMetalAddedPhysical(playerStats, m));
                    var immolateFire = sweepSpider is not null
                        ? ImmolateAddedFire(player, sweepSpider.Stats, m, hitAt) : default;
                    if (sweepSpider is { } spider && (spider.HasTargetConditions || !addedPhysical.IsZero || !immolateFire.IsZero))
                    {
                        var effectiveSpider = immolateFire.IsZero ? spider
                            : spider with { Raw = spider.Raw.Add(DamageType.Fire, immolateFire.Scale(spider.AddedDamageEffectiveness)) };
                        if (burningChanged)
                            effectiveSpider = effectiveSpider with { BurningWeaponMeleeBonus = initiallyBurning ? 0 : burningMain };
                        int webs = m.SpiderWebs.Count(hitAt);
                        bool maimed = EnemyMaimed(m, hitAt), lowLife = EnemyOnLowLife(m);
                        bool targetIgnited = m.Ignites.IgnitedAt(hitAt), bleeding = m.Bleeds.IgnitedAt(hitAt);
                        bool close = spider.Melee && HasMeleeCloseRangeIncrease(spider.Stats.GetValueOrDefault)
                            && InCloseRange(player, m, hitAt);
                        bool nearbyTarget = spider.Projectile && Dist(from, m.Walk.Position(hitAt)) <= TargetStateModifiers.NearbyProjectileCells;
                        var tsSnapshot = TargetStateSnapshotLocked(player, id, m, hitAt, blinded: blindedAtContact, nearby: nearbyTarget);
                        var tsContext = new TargetStateContext(
                            Spell: !spider.Attack && !spider.Secondary,
                            Secondary: spider.Secondary,
                            Melee: spider.Melee,
                            Projectile: spider.Projectile,
                            Bow: spider.Bow,
                            HasWeapon: spider.Local is not null,
                            EffectId: effectId);
                        var tsEffects = TargetStateModifiers.Evaluate(in tsSnapshot, tsContext, spider.Stats, null, spider.Local);
                        var conditionalDamage = ContactDamage(player, m, hitAt, spider.Stats, spider.Local, viperStrike)
                            with { AddedPhysical = addedPhysical };
                        var woven = SpiderDamageProfile(effectiveSpider, webs, blindedAtContact, targetIgnited, bleeding,
                            lowLife, maimed, close, conditionalDamage, evaluatedEffects: tsEffects, random: AreaRng(player),
                            ailmentSourceType: coldSplash ? DamageType.Cold : null);
                        var conditionalHit = mainHandMore == 1 ? woven.Hit : woven.Hit.Scale(mainHandMore);
                        PlacedSkills.DamageProfile? offWoven = null;
                        if (sweepOffSpider is { } off)
                        {
                            var effectiveOff = immolateFire.IsZero ? off
                                : off with { Raw = off.Raw.Add(DamageType.Fire, immolateFire.Scale(off.AddedDamageEffectiveness)) };
                            if (burningChanged)
                                effectiveOff = effectiveOff with { BurningWeaponMeleeBonus = initiallyBurning ? 0 : burningOff };
                            var offContext = tsContext with { HasWeapon = off.Local is not null };
                            var offEffects = TargetStateModifiers.Evaluate(in tsSnapshot, offContext, off.Stats, null, off.Local);
                            offWoven = SpiderDamageProfile(effectiveOff, webs, blindedAtContact, targetIgnited, bleeding,
                                lowLife, maimed, close, ContactDamage(player, m, hitAt, off.Stats, off.Local, viperStrike)
                                    with { AddedPhysical = addedPhysical }, evaluatedEffects: offEffects, random: AreaRng(player),
                                ailmentSourceType: coldSplash ? DamageType.Cold : null);
                            conditionalHit = conditionalHit.Add(offWoven.Hit);
                        }
                        var handHits = captureHandHits && offWoven is not null
                            ? new SweepHandHits(mainHandMore == 1 ? woven.Hit : woven.Hit.Scale(mainHandMore), offWoven.Hit)
                            : profile.HandHits;
                        double contactMore = ruthless.HitMore * dualWieldMore;
                        if (contactMore != 1) conditionalHit = conditionalHit.Scale(contactMore);
                        if (scaledBlastChaos > 0) conditionalHit = conditionalHit.Add(DamageType.Chaos, new(scaledBlastChaos, scaledBlastChaos));
                        profile = new(conditionalHit,
                            MergeSwingAilment(woven.Ignite, offWoven?.Ignite, mainHandMore, dualWieldMore),
                            MergeSwingAilment(woven.Bleed, offWoven?.Bleed, mainHandMore, dualWieldMore),
                            MergeSwingPoison(woven.Poison, offWoven?.Poison, mainHandMore, dualWieldMore)) { HandHits = handHits };
                        if (mixedFate)
                            profile = WithSwingWeaponIgnite(profile, woven.Ignite, offWoven?.Ignite, primaryFate, mainHandMore, dualWieldMore);
                    }
                    var fullLifeStrike = dualStrikeBonuses.Against(m);
                    double profileMore = phaseDamageMore * hitAndAilmentMore * fullLifeStrike.DamageMore;
                    if (boneshatter is not null)
                    {
                        profileMore *= boneshatter.More;
                        if (m.FlinchUntil > ProjectileWorldTime(player))
                            profileMore *= Math.Max(0, 1 + Stat(global::Stat.ActiveSkillDamagePlusPctFinalVsStunnedEnemies) / 100d);
                    }
                    if (profileMore != 1 || hitMore != 1 || spellMore != 1 || ailmentMore != 1 || ruthlessAilmentMore != 1)
                    {
                        double damagingAilments = profileMore * ailmentMore * ruthlessAilmentMore;
                        profile = profile.ScaleSweepIgnite(damagingAilments) with
                        {
                            Hit = profile.Hit.Scale(profileMore * hitMore * spellMore),
                            Bleed = RepeatAilment(profile.Bleed, damagingAilments),
                            Poison = RepeatAilment(profile.Poison, damagingAilments),
                        };
                    }
                    if (incinerateWave is { } fireWave)
                    {
                        var ignite = RepeatAilment(profile.Ignite, fireWave.IgniteMore);
                        if (fireWave.AlwaysIgnites) ignite = ignite with { Chance = 100 };
                        profile = profile with { Ignite = ignite };
                    }
                    if (!spell && repeat > 0 && retainedAttack is null)
                    {
                        double repeatMore = MeleeRepeatDamageMore(player, skillId, repeat);
                        profile = profile.ScaleSweepIgnite(repeatMore) with
                        {
                            Bleed = RepeatAilment(profile.Bleed, repeatMore),
                            Poison = RepeatAilment(profile.Poison, repeatMore),
                        };
                    }
                    if (overexertionMore != 1)
                    {
                        profile = profile.ScaleSweepIgnite(overexertionMore) with
                        {
                            Bleed = RepeatAilment(profile.Bleed, overexertionMore),
                            Poison = RepeatAilment(profile.Poison, overexertionMore),
                        };
                    }
                    double elementalAt = elementalHit || hexblast ? ProjectileWorldTime(player) : 0;
                    var elementalAilments = elementalHit ? ElementalHitAilmentsOn(m, elementalAt) : ElementalHitAilments.None;
                    double elementalMore = elementalHit ? ElementalHitDamageMore(elementalHitPerAilment, elementalAilments) : 1;
                    var hex = hexblast ? HexblastHex(m, elementalAt) : null;
                    double targetAilmentMore = hex is null ? elementalMore
                        : Math.Max(0, 1 + Stat(global::Stat.HexblastAilmentDamagePlusPctFinalIfHexed) / 100d);
                    if (targetAilmentMore != 1)
                        profile = profile.ScaleSweepIgnite(targetAilmentMore) with
                        {
                            Bleed = RepeatAilment(profile.Bleed, targetAilmentMore),
                            Poison = RepeatAilment(profile.Poison, targetAilmentMore),
                        };
                    var contactHit = elementalMore == 1 ? profile.Hit : profile.Hit.Scale(elementalMore);
                    if (shockConduit) contactHit = contactHit.Scale(ConduitHitMore(conduitShock, conduitHitPct));
                    if (retainedAttack is { } savedAttack)
                    {
                        contactHit = contactHit.Scale(savedAttack.HitMore);
                        profile = profile.ScaleSweepIgnite(savedAttack.AilmentMore) with
                        {
                            Bleed = RepeatAilment(profile.Bleed, savedAttack.AilmentMore),
                            Poison = RepeatAilment(profile.Poison, savedAttack.AilmentMore),
                        };
                    }
                    double waveDamageMore = sunderShockwave ? sunder!.ShockwaveMore : iceCrash?.DamageMore ?? 1;
                    if (waveDamageMore != 1)
                    {
                        contactHit = contactHit.Scale(waveDamageMore);
                        profile = profile.ScaleSweepIgnite(waveDamageMore) with
                        {
                            Bleed = RepeatAilment(profile.Bleed, waveDamageMore),
                            Poison = RepeatAilment(profile.Poison, waveDamageMore),
                        };
                    }
                    if (frostboltMore != 1) contactHit = contactHit.Scale(frostboltMore);
                    if (chargeAttackMore != 1) contactHit = contactHit.Scale(chargeAttackMore);
                    if (spell && repeat > 0) contactHit = contactHit.Scale(GreaterEchoHitMore(repeat, Stat));
                    if (waveCloseDamage != 0 && victim < reach.Length)
                        contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(
                            reach[victim] * GroundSlamWave.CellsPerSecond, waveLength, waveCloseDamage));
                    else if (holyPath)
                        contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(
                            Dist(holyPathUse.Landing, m.Walk.Position(ProjectileWorldTime(player))), radius,
                            Stat(global::Stat.GroundslamDamageToCloseTargetsPlusPctFinal)));
                    else if (vaalSlam)
                    {
                        double distance = vaalWave && victim < reach.Length
                            ? reach[victim] * radius / GroundSlamWave.VaalTravelSeconds
                            : Dist(from, m.Walk.Position(ProjectileWorldTime(player)));
                        contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(distance, radius,
                            Stat(global::Stat.GroundslamDamageToCloseTargetsPlusPctFinal)));
                    }
                    if (isMeleeSkill)
                        contactHit = WithMeleeProximityLocked(player, playerStats, skillStats, m, contactHit, hitAt);
                    // The wave rolls accuracy to create a shockwave. The shockwave itself hits the surrounding enemies.
                    var effectiveAccuracy = AccuracyAgainst(player, id, ProjectileWorldTime(player), accuracy);
                    int hitChance = spell || sunderShockwave ? 100 : AttackHitChanceAt(player, id, m,
                        ProjectileWorldTime(player), effectiveAccuracy, playerStats, ownerContact);
                    if (!spell && !sunderShockwave && !effectiveAccuracy.CannotBeEvaded && hammer?.CannotBeEvaded != true
                        && !m.AttackEvasion.Hits(hitChance, ProjectileWorldTime(player), player.AttackAccuracyRandom)) continue;
                    if (MonsterBlocks(m, AreaRng(player), spell, hitAt, skillStats,
                            attacker: playerStats, playerId: player.Id, weaponClass: sweepWeaponClass, weaponLocal: weaponLocal))
                    {
                        Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name} on 0x{id:x} ({m.Label}) blocked");
                        if (ownerContact) QueueMonsterTempestShieldLocked(player, m, AreaTime(player));
                        continue;
                    }
                    var damageRoll = sweepDamageRoll.Against(m, hitAt);
                    if (SkillsFor(player).EffectId(gem.Effect) == "HeavyStrike")
                        damageRoll = damageRoll with { DoubleDamageChance = ActorScale.Saturate((long)damageRoll.DoubleDamageChance
                            + playerStats.GetValueOrDefault(global::Stat.HeavyStrikeChanceToDealDoubleDamagePct)) };
                    damageRoll = WithAilmentDoubleDamage(damageRoll, player.Id, m, hitAt, playerStats);
                    if (!spell && ownerContact && SkillsFor(player).IsMelee(gem.Effect))
                    {
                        double bleedMore = 1;
                        int fullLifeMore = skillStats.GetValueOrDefault(global::Stat.SupportDamageWhileOnFullLifePlusPctFinal);
                        if (fullLifeMore != 0 && AttackSupportOnFullLife(player))
                            bleedMore *= Math.Max(0, 1 + fullLifeMore / 100d);
                        int chilledMore = skillStats.GetValueOrDefault(global::Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal);
                        if (chilledMore != 0 && m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, ProjectileWorldTime(player)) > 0)
                            bleedMore *= Math.Max(0, 1 + chilledMore / 100d);
                        if (bleedMore != 1) profile = profile with { Bleed = RepeatAilment(profile.Bleed, bleedMore) };
                    }
                    var rollRange = DamagePacket.Empty;
                    var baseRoll = profile.HandHits is null
                        ? damageRoll.RollBeforeCritical(contactHit, AreaRng(player), criticalDoubleDamage)
                        : damageRoll.RollBeforeCritical(contactHit, AreaRng(player), criticalDoubleDamage, out rollRange);
                    var rolled = WithConditionalSupportDamageLocked(player, skillStats, !spell, m,
                        GameEvents.WithOutgoingDamage(player, playerStats, m, baseRoll),
                        ProjectileWorldTime(player), immolateResolved: sweepSpider is not null);
                    double targetHitMore = hex is null ? 1
                        : Math.Max(0, 1 + Stat(global::Stat.HexblastHitDamagePlusPctFinalIfHexed) / 100d);
                    if (targetHitMore != 1) rolled = rolled.Scale(targetHitMore);
                    double fireBeforeHallow = rolled[DamageType.Fire].Min;
                    // Add an eligible Hallowing Flame's damage now, and remove that stack only on an accepted hit.
                    var hallowingFlame = spell ? null : AddHallowingFlameDamageLocked(player, m, ref rolled, ProjectileWorldTime(player));
                    double hallowFire = hallowingFlame is not null ? rolled[DamageType.Fire].Min - fireBeforeHallow : 0;
                    if (attack)
                        rolled = WithExertedAttackDamage(rolled, skillStats, cryExerted == true, otherWarcries, rallyingDamage,
                            playerStats, ambush: retainedAttack?.AmbushExerted ?? criticalRoll.AmbushExerted);
                    // The shared roll meets each target's current chance; reuse sweep-invariant crit terms while still
                    // applying per-victim ground, blind, curse/mark, brittle, bleeding and full/low-life modifiers.
                    double at = ProjectileWorldTime(player);
                    bool meleeSkill = !spell && SkillsFor(player).IsMelee(gem.Effect);
                    bool twiceCritical = false;
                    if (!linkedSource && retainedAttack is { } source)
                    {
                        int capturedChance = TargetStateCriticalChance(player, m,
                            CriticalChanceOn(player, id, source.CriticalChance, source.CriticalVsBlind, source.CriticalVsGround,
                                applyTargetStateFactors: false),
                            playerStats, skillStats, spell: false, includeFullLifeIncrease: true, at: at, targetId: id, melee: meleeSkill);
                        critical = RollCriticalStrike(player, WeaponCriticalChanceOverride(capturedChance, weaponLocal),
                                skillStats, attack: true, skillRoll: criticalRoll, playerStats: playerStats)
                            && GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
                    }
                    else
                    {
                        if (hasElusiveCrit)
                        {
                            bool elusiveNow = ElusiveFactor(player) > 0;
                            if (elusiveNow != cachedElusiveActive)
                            {
                                cachedElusiveActive = elusiveNow;
                                sweepCritReady = false;
                                extraCritCached = false;
                            }
                        }
                        long targetExtraCrit = (vsBleedingCritIncrease != 0 && m.Bleeds.IgnitedAt(hitAt) ? vsBleedingCritIncrease : 0)
                            + (vsFullLifeCritIncrease != 0 && m.MaxLife > 0 && m.Life >= m.MaxLife ? vsFullLifeCritIncrease : 0);
                        int useCriticalChance;
                        int? vsBlindedCrit;
                        GroundCritical vsGroundCrit;
                        if (targetExtraCrit == 0)
                        {
                            if (!sweepCritReady)
                            {
                                sweepUseCrit = extraCriticalIncrease == 0
                                    ? SupportedCriticalChance(player, skillId, hand, offCritical, extraIncrease: 0, extraBaseCrit: exertedCritBonus)
                                    : SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: extraCriticalIncrease, weaponCritical: null, extraBaseCrit: exertedCritBonus);
                                sweepCritVsBlinded = SupportedCriticalChanceVsBlinded(player, skillId, release: false, swingCritical, extraIncrease: 0, extraBaseCrit: exertedCritBonus);
                                sweepCritVsGround = SupportedCriticalChanceVsGround(player, skillId, release: false, swingCritical, extraIncrease: 0, extraBaseCrit: exertedCritBonus);
                                sweepCritReady = true;
                            }
                            useCriticalChance = sweepUseCrit;
                            vsBlindedCrit = sweepCritVsBlinded;
                            vsGroundCrit = sweepCritVsGround;
                        }
                        else if (extraCritCached && cachedTargetExtraCrit == targetExtraCrit)
                        {
                            useCriticalChance = cachedExtraUseCrit;
                            vsBlindedCrit = cachedExtraCritVsBlinded;
                            vsGroundCrit = cachedExtraCritVsGround;
                        }
                        else
                        {
                            long totalCritIncrease = extraCriticalIncrease + targetExtraCrit;
                            useCriticalChance = totalCritIncrease == 0
                                ? SupportedCriticalChance(player, skillId, hand, offCritical, extraIncrease: 0, extraBaseCrit: exertedCritBonus)
                                : extraCriticalIncrease == 0
                                    ? SupportedCriticalChance(player, skillId, hand, offCritical, targetExtraCrit, exertedCritBonus)
                                    : SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: totalCritIncrease, weaponCritical: null, extraBaseCrit: exertedCritBonus);
                            vsBlindedCrit = SupportedCriticalChanceVsBlinded(player, skillId, release: false, swingCritical, extraIncrease: targetExtraCrit, extraBaseCrit: exertedCritBonus);
                            vsGroundCrit = SupportedCriticalChanceVsGround(player, skillId, release: false, swingCritical, extraIncrease: targetExtraCrit, extraBaseCrit: exertedCritBonus);
                            cachedTargetExtraCrit = targetExtraCrit;
                            cachedExtraUseCrit = useCriticalChance;
                            cachedExtraCritVsBlinded = vsBlindedCrit;
                            cachedExtraCritVsGround = vsGroundCrit;
                            extraCritCached = true;
                        }
                        int criticalChance = CriticalChanceOn(player, id, useCriticalChance, vsBlindedCrit, vsGroundCrit,
                            applyTargetStateFactors: false);
                        if (flurryBonus.CriticalMore != 0)
                            criticalChance = Math.Min(10_000, (int)(criticalChance * flurryBonus.CriticalMore));
                        criticalChance = TargetStateCriticalChance(player, m, criticalChance, playerStats, skillStats, spell, includeFullLifeIncrease: false,
                            at: at, targetId: id, melee: meleeSkill);
                        int targetChance = forceCritical || shatteringCritical ? 10_000 : fullLifeStrike.CriticalChance(criticalChance);
                        critical = RollCriticalStrike(player, WeaponCriticalChanceOverride(targetChance, weaponLocal), out twiceCritical, own: skillStats,
                                attack: !spell, skillRoll: criticalRoll, playerStats: playerStats, forced: forceCritical || shatteringCritical,
                                finalRepeat: isFinalSpellRepeat)
                            && (spell || GameServer.Core.World.EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom));
                    }
                    rolled = damageRoll.CompleteCriticalMultiplier(rolled, AreaRng(player), critical, criticalDoubleDamage);
                    int sourceMultiplier = StunnedTargetCriticalMultiplier(m, CriticalMultiplierWithWeapon(
                        baseSourceMultiplier, m, weaponLocal), playerStats, skillStats, at);
                    int multiplier = CriticalMultiplierOn(m, sourceMultiplier, at, playerStats, skillStats);
                    // Deferred manual hits use the same lifetime guard as automatic payloads. The native link
                    // resolver excludes triggered skills from these supports.
                    var resonance = WithResonanceHitLocked(player, skillStats, rolled, mods, pen.ResolveTarget(blindedAtContact), at);
                    rolled = HitRollModifiers.RestrictCriticalDamage(resonance.Packet, critical, playerStats, skillStats);
                    if (coldSplash) rolled = DamagePacket.Empty.Add(DamageType.Cold, rolled[DamageType.Cold]);
                    int witheredElemental = WitheredElementalHitTaken(m, player.Id, at, playerStats);
                    int overwhelmPhys = TargetStateModifiers.OverwhelmPhysicalPct(playerStats, skillStats, weaponLocal, attack: !spell);
                    bool cannotSuppress = TargetStateModifiers.CannotBeBlockedOrSuppressed(m, at, player.Id, playerStats, skillStats);
                    (damage, resistance, var mitigated, var takenRules) = ResolveMonsterHit(m, rolled, critical, attack: !spell, at,
                        resonance.Mods, PenetrationAgainst(player, id, at, resonance.Penetration),
                        damageRoll.InvertsResistance(AreaRng(player), inversionChance), AreaRng(player),
                        additionalTakenPct: projectileImpact ? ProjectileCurseStat(m, global::Stat.ProjectileDamageTakenPlusPct, at) : 0,
                        additionalElementalTakenPct: witheredElemental,
                        overwhelmPhysicalReduction: overwhelmPhys, cannotSuppress: cannotSuppress);
                    hitCode = HitCode(mitigated);
                    var taken = MonsterTakenComponents(m, mitigated, spell, at, takenRules);
                    if (critical) damage = DamageModel.CriticalDamage(damage, BifurcatedCriticalMultiplier(multiplier, twiceCritical));
                    double more = (infernalBlast is null ? damageMore : 1) * bloodMore;
                    if (flameSurgeBurningMore != 0 && BurningTarget(player, m, at))
                        more *= Math.Max(0, 1 + flameSurgeBurningMore / 100d);
                    double flameSurgeGroundDps = flameSurgeExistingIgnite > 0
                        ? m.Ignites.PerSecond(at) * flameSurgeExistingIgnite / 100d : 0;
                    if (perChill > 0)
                    {
                        double chill = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, at);
                        if (chill >= 5) more *= 1 + Math.Floor(chill / 5.0) * perChill / 100.0;
                    }
                    if (ReferenceEquals(brandedTarget, m))
                        more *= Math.Max(0, 1 + GolemStat(skillStats, global::Stat.TriggerBrandSupportHitDamagePlusPctFinalVsBrandedEnemy) / 100.0);
                    if (isSplashVictim) more *= splashScale;
                    if (cleaveAttack) more *= VaalCleaveExecutionerLowLifeMore(player, m, at);
                    if (more != 1) damage = (int)Math.Floor(damage * Math.Max(0, more));
                    int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell, at, damage, takenRules);
                    if (ownerContact) LeechOnHitTargetLocked(player, m, taken, damage, leech!, id, critical);
                    int directDamage = damage;
                    var impaleResult = WithImpaleHitLocked(player, m, damage, rolled, critical,
                        BifurcatedCriticalMultiplier(ActorScale.Saturate((long)sourceMultiplier + LifeCriticalMultiplier(m, playerStats, skillStats)), twiceCritical),
                        critical ? criticalImpale : impale, more);
                    damage = impaleResult.Damage;
                    if (impaleResult.Applied && ownerContact) player.RecentEvents.Record("impaled", at);
                    if (removeStunAndKnockback)
                        stun = default;
                    else
                    {
                        stun = OwnerStun(player, gem.Effect, m, damage, mitigated, isMeleeSkill, spell, critical,
                            playerStats, skillStats, localStunReduction: offHandWeapon ? 0 : null, weaponClass: sweepWeaponClass);
                        if (ruthlessMelee && ruthless.BaseStunSeconds > 0)
                            stun = stun with { BaseSeconds = ruthless.BaseStunSeconds };
                        long thresholdReduction = extraStunThresholdReduction;
                        long stunDuration = extraStunDurationPct;
                        if (retaliation)
                        {
                            long Bonus(uint key) => (long)playerStats.GetValueOrDefault(key) + skillStats.GetValueOrDefault(key);
                            // The native modifier is negative for reduced enemy threshold.
                            thresholdReduction -= Bonus(global::Stat.RetaliationSkillStunThresholdPlusPct);
                            stunDuration += Bonus(global::Stat.RetaliationSkillStunDurationPlusPct);
                        }
                        if (thresholdReduction != 0 || stunDuration != 0)
                            stun = stun with
                            {
                                ThresholdReductionPct = ActorScale.Saturate(stun.ThresholdReductionPct + thresholdReduction),
                                DurationPct = ActorScale.Saturate(stun.DurationPct + stunDuration),
                            };
                        if (ownerContact)
                        {
                            var priorStun = stun.OnStunDuration;
                            bool twoHandedMeleeStun = m.Hostile && weaponAttack
                                && (IsTwoHandMeleeClass(sweepWeaponClass) || IsTwoHandMeleeClass(secondSweepWeaponClass));
                            stun = stun with
                            {
                                OnStunDuration = seconds =>
                                {
                                    priorStun?.Invoke(seconds);
                                    player.RecentEvents.Record("stunned_an_enemy", at);
                                    if (twoHandedMeleeStun)
                                        player.RecentEvents.Record(StatConditions.StunnedWithTwoHandedMeleeWeapon, at);
                                    TriggerCrucibleBoneCorpsesOnStunLocked(player, gem.Effect, m.Walk.Position(at), at);
                                }
                            };
                        }
                    }
                    // Only the first victim has a freshly built player snapshot. After notification awaits, resolve the
                    // current raw source so a refund between victims cannot keep granting from the sweep's old snapshot.
                    var rampagePlayer = freshPlayer ? playerStats : null;
                    var rampageSource = RampageOnMeleeHitLocked(player, m, ownerContact && isMeleeSkill, rampagePlayer);
                    bool pyreTarget = pyreSupport && m.Ignites.IgnitedAt(at);
                    uint lifeBefore = m.Life;
                    uint shieldBefore = ownerContact ? MonsterEnergyShieldOf(m).Current : 0;
                    var cull = critical ? cullCritical : cullNormal;
                    if (shatterFrozen && !isSplashVictim) cull = cull with { ShatterFrozen = true };
                    if (cleaveAttack && VaalCleaveExecutionerCullingActive(player, at) && !cull.CannotKill)
                        cull = cull with { Threshold = Math.Max(cull.Threshold, 10) };
                    applied = ApplyMonsterHitCoreLocked(player, m, damage, rampageSource, rampagePlayer, allyAt: null,
                        cull: cull, cullPlayer: playerStats, chaosDamage: chaosDamage,
                        ignoresProximityShield: ignoresProximityShield,
                        ownHit: ownerContact,
                        reapHitOwner: reap ? player : null, critical: critical,
                        onAccepted: hallowingFlame is null ? null : () => ConsumeHallowingFlameLocked(player, m, hallowingFlame, at));
                    if (applied is not null)
                    {
                        if (bloodDebuff is not null) ApplyBloodSpellLocked(player.Area, id, m, bloodDebuff, at);
                        if (elementalHitStruck is not null && victim < elementalHitContacts)
                        {
                            int splashRadius = Stat(global::Stat.ElementalHitAreaOfEffectPlus100PctFinalVsEnemyWithAssociatedAilment) != 0
                                ? ElementalHitRadius(radius, element, elementalAilments) : radius;
                            AddElementalHitNearby(player, m.Walk.Position(at), at, splashRadius, elementalHitSplash,
                                targets, elementalHitStruck, splashMore, once);
                        }
                        if (ownerContact && (applied.Value.Life < lifeBefore || MonsterEnergyShieldOf(m).Current < shieldBefore))
                            RecordResonanceHitLocked(player, m, skillStats, rolled, at);
                        if (ownerContact) CrueltyOnHitLocked(player, skillId, damage, lifeBefore, m.MaxLife, skillStats, at);
                        if (!spell)
                        {
                            ReleaseCriticalTrigger(player, ProjectilesFor(player),
                                criticalTrigger, critical, m.Hostile, m.Walk.Position(at), at);
                            ReleaseItemCriticalTrigger(player, ProjectilesFor(player),
                                itemCriticalTrigger, critical, m.Hostile, m.Walk.Position(at), at);
                        }
                        else ArcaneSurgeOnSpellHitLocked(player, playerStats, m);
                        if (ownSlam)
                            TriggerSlamSupportLocked(player, skillId, admittedGem, hand, weapon, offCritical, m.Walk.Position(at), at,
                                global::Stat.SupportCrystalfallChanceToTriggerCrystalfallOnHitPct, "TriggeredSupportCrystalfall");
                        if (!spell && applied.Value.Life == 0) ReleaseMeleeKillTrigger(player,
                            ProjectilesFor(player), meleeKillTrigger, true, m.Hostile, m.Walk.Position(at), at);
                        if (ownerContact) player.RecentEvents.RecordCriticalOutcome(at, critical, attack: hitPlan.Kind == SkillHitKind.Attack);
                        if (ownerContact && ElementalOverloadCritLocked(player, skillId, SkillsFor(player).EffectId(gem.Effect), playerStats, critical)
                            is { } eoBuff)
                            ProjectilesFor(player).Packet(eoBuff, $"elemental overload on skill 0x{skillId:x4}");
                        landed++;
                        if (infernalStrike && (!immolation || immolationUse!.TryGain()))
                        {
                            var use = new InfernalBlowUse(skillId, gem, admittedGem, criticalRoll, sequence, ruthless,
                                repeat, cryExerted == true, ownerContact);
                            ApplyInfernalBlowContact(player, id, m, use, immolation, !immolation && isSplashVictim, playerStats, at);
                        }
                        else if (infernalBlast is not null && !immolation
                            && (m.Life == 0 || RandomRolls.Chance(
                                playerStats.GetValueOrDefault(global::Stat.InfernalBlowExplosionAppliesUnchargedDebuffOnHitPctChance)
                                    + Stat(global::Stat.InfernalBlowExplosionAppliesUnchargedDebuffOnHitPctChance), 100, AreaRng(player))))
                            ApplyInfernalBlowContact(player, id, m, infernalBlast, immolation: false,
                                splash: true, playerStats, at);
                        if (pestilentStrike && !isSplashVictim)
                            MarkPestilentStrike(player, id, m, gem.Effect, skillStats, playerStats, at);
                        if (IsFrostBladesOfKatabasis(gem.Effect) && !isSplashVictim)
                            PlaceFrostBladesKatabasisGroundLocked(player, gem.Effect, admittedGem.Stats, playerStats, m.Walk.Position(at));
                        hammerTargets?.Add((id, m.Walk.Position(at)));
                        sweepKillLoot.Record(m);
                        if (ownerContact) SoulEaterHit(player, m);
                        if (ownerContact)
                        {
                            if (clawAttack) player.RecentEvents.Record(ClawHitRecently, at);
                            if (weaponAttack)
                            {
                                RecordWeaponContactLocked(player, at, weaponContactSource, critical && m.Hostile, secondWeaponContactSource);
                                if (m.Hostile)
                                    RecordWeaponHitEventsLocked(player, at, hand, sweepWeaponClass, weaponLocal, critical,
                                        secondSweepWeaponClass, offHandLocal);
                            }
                            if (weaponTriggers is not null) ReleaseWeaponHitTriggers(player, weaponTriggers, m, at, critical);
                            TriggerGloveEnchantsOnHitLocked(player, m, attack: !spell, critical, at);
                            TriggerItemElementalOnHitLocked(player, m, attack: !spell, critical, at,
                                melee: !spell && SkillsFor(player).IsMelee(gem.Effect));
                            if (weaponAttack && critical)
                            {
                                ItemMinionsOnWeaponCriticalLocked(player, weaponContactSource, m, at);
                                if (!ReferenceEquals(weaponContactSource, secondWeaponContactSource))
                                    ItemMinionsOnWeaponCriticalLocked(player, secondWeaponContactSource, m, at);
                            }
                        }
                        if (ownerContact && applied.Value.Life == 0)
                        {
                            if (bowKillTrigger is { } bow) ReleaseBowKillTrigger(player, ProjectilesFor(player), bow, m, at);
                            if (!spell && SkillsFor(player).IsMelee(gem.Effect)) UnholyMightOnMeleeKill(player, m, playerStats);
                            RecordTinctureKill(m, tinctureKill);
                            if (weaponAttack)
                            {
                                SoulEaterWeaponKill(player, m, weaponLocal, at);
                                if (hand == AttackHand.Both && offHandLocal is not null && !ReferenceEquals(weaponLocal, offHandLocal))
                                    SoulEaterWeaponKill(player, m, offHandLocal, at);
                            }
                            ReflectKillingBlowImpalesLocked(player, m,
                                skillStats.GetValueOrDefault(global::Stat.ApplyEnemyImpaleDamageToNearbyEnemiesOnKillingBlowPctChance),
                                at, playerStats, playerKill: true);
                        }
                        if (ownerContact && !spell && player.TinctureEffects.AnyEffective) TinctureOnWeaponHitLocked(player, playerStats, m, lifeBefore, at, AreaRng(player));
                        // Devour: a killing blow recovers the support's life/mana and consumes the corpse (the kill removes it).
                        if (ownerContact && applied.Value.Life == 0)
                        {
                            DevourOnKill(player, m, skillStats);
                            if (isAttackSkill)
                                CaptureAttackKillExplosionLocked(m, playerStats,
                                    wand: sweepWeaponClass == "Wand" || secondSweepWeaponClass == "Wand");
                        }
                        void TinctureOnWeaponHitLocked(Player owner, IReadOnlyDictionary<uint, int> stats, SpawnedMonster enemy,
                            uint enemyLifeBefore, double hitAt, Random? rng, bool? meleeWeapon = null)
                        {
                            if (weaponAttack)
                                Game.TinctureOnWeaponHitLocked(owner, stats, enemy, enemyLifeBefore, hitAt, rng,
                                    meleeWeapon ?? (WeaponIdentity.OneHandMelee(sweepWeaponClass) || IsTwoHandMeleeClass(sweepWeaponClass)));
                        }

                        bool preCursed = m.HasCurses && m.Curses.HasActive(at);
                        DamagePacket? mainHandTaken = null, offHandTaken = null;
                        DamagePacket TakeFromHand(bool main) => profile.HandHits?.TakenFromHand(main, rollRange, baseRoll,
                            mitigated, fireBeforeHallow, hallowFire) ?? DamagePacket.Empty;
                        DamagePacket HandTaken(bool main) => main
                            ? mainHandTaken ??= TakeFromHand(true) : offHandTaken ??= TakeFromHand(false);
                        AilmentsOnHitLocked(player, id, m, mitigated, spell, critical, multiplier, playerStats, ailmentSkillStats!, at,
                            AreaRng(player), sourceEffect: gem.Effect, reflected: ownerContact ? reflected : null,
                            poison: profile.Poison, sourceSkill: skillId,
                            blind: sweepBlind,
                            hitOrigin: cascadePush == default ? retainedAttack?.ProxyActor?.At ?? (vaalSweep || isLeapSlam ? centre : null)
                                : CascadeKnockbackOrigin(m.Walk.Position(at), cascadePush),
                            attackGains: sweepAttackGains,
                            playerHit: ownerContact, attackerSize: ownerContact ? LivingCollision.PlayerSize : 1, ownHit: ownerContact,
                            projectileDamage: false, projectileFreezeChance: 0, glacialFreezeMore: glacialFreezeMore,
                            weaponWitherChance: weaponWitherChance, extraShockChance: extraShockChance, cascadeBurst: cascadeBurst,
                            meleeSplashHit: isSplashVictim,
                            decay: decayMore == 1 ? default : new(DecayActor.Player, More: decayMore),
                            meleeStrike: !spell && SkillsFor(player).IsStrike(gem.Effect), maceOrSceptreContact: maceOrSceptreContact,
                            maceChillDamage: mixedMace ? HandTaken(primaryMace) : null,
                            weaponGuaranteedDamage: mixedFate ? HandTaken(primaryFate) : null,
                            weaponAllDamageChills: MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats, spell, sweepWeaponClass, weaponLocal));
                        if (ownerContact)
                            MasteryMechanics.OnHitChargeBuffsLocked(player, playerStats, skillStats, m, spell, !spell, at, AreaRng(player));
                        if (ownerContact && critical && hitPlan.Kind == SkillHitKind.Attack)
                            TryDeathmarkedLocked(player, m, at, playerStats);
                        if (removeChillOnHit)
                            if (m.Ailments.RemoveActive(MonsterElementalAilments.Kind.Chill, at)) EndGlacialCageChills(m, at);
                        if (shockConduit) m.Ailments.RemoveActive(ConduitShock, at);
                        if (presentAttacker && (scheduledSession is not null || (melee ?? !spell) || damage > 0))
                            nativeKnockback = TakeNativeKnockbackLocked(m);
                        if (flameSurgeGroundDps > 0)
                            ProjectilesFor(player).PlaceFlameSurgeGround(m, gem.Effect, combusting: false, at,
                                flameSurgeGroundDps, skillStats, playerStats);
                        // As a projectile's hit: a hit with fire that leaves the monster alive may ignite it, an attack with
                        // physical damage bleed it.
                        if (m.Life > 0 && (critical ? profile.Ignite.CriticalMax : profile.Ignite.Max) > 0
                            && IgniteOnHitLocked(player, id, m, profile.Ignite, critical, at,
                                sweepAttackGains,
                                out double igniteDps, playerIgnite: ownerContact, ownIgnite: ownerContact,
                                playerStats: playerStats, skillStats: skillStats, cursedBeforeHit: preCursed,
                                weaponIgnite: profile.WeaponIgnite is { } localIgnite && profile.HandHits is { } hands
                                    && localIgnite.CanIgnite(hands.TakenFromHand(primaryFate, rollRange, baseRoll, rolled,
                                        fireBeforeHallow, hallowFire))
                                    ? localIgnite : null) is { } packets)
                        {
                            (ignited, igniteLog) = (packets, IgnitedLog(id, m, critical, at));
                            if (flameSurgeNewIgnite > 0)
                                ProjectilesFor(player).PlaceFlameSurgeGround(m, gem.Effect, combusting: true, at,
                                    igniteDps * flameSurgeNewIgnite / 100d, skillStats, playerStats);
                        }
                        bool physicalBleedHit = rolled[DamageType.Physical].Max > 0;
                        if (m.Life > 0 && !spell && (physicalBleedHit || CanAggravateBleed(profile.Bleed, m, at)
                                || (hitExertWarcries > 0 && MasteryMechanics.ExertedAggravateChance(playerStats, skillStats) > 0))
                            && BleedOnHitLocked(player, id, m, profile.Bleed, critical, at,
                                BleedReflected(playerStats), playerOwned: ownerContact, playerStats: playerStats,
                                skillStats: skillStats, cursedBeforeHit: preCursed, physicalHit: physicalBleedHit,
                                attackHit: true, exerted: hitExertWarcries > 0) is { } cut)
                            (bled, bleedLog) = (cut, BleedingLog(id, m, critical, at));
                        if (hex is not null)
                        {
                            if (victim == 0) hexblastExpanded = true;
                            TryConsumeHexblastHex(player, id, m, hex, Stat(global::Stat.HexblastPctChanceToNotConsumeHex), at);
                        }
                    }
                    if (applied is { StageStarts: true } staged)
                    {
                        CommitBossStage(player, id, m, ProjectileWorldTime(player));
                        applied = staged with { StageStarts = false };
                    }
                    if (ownerContact && applied is not null)
                    {
                        if (!spell && (melee ?? SkillsFor(player).IsMelee(gem.Effect)))
                            IntimidateOnRuthlessHitLocked(m, ruthless.HitMore, playerStats, at);
                        if (sunder is not null && !sunderShockwave) sunder.RecordEmitter(id, m.Walk.Position(at));
                        var fortificationDamage = RawFortificationDamage(rolled, critical, multiplier);
                        if (isStrikeSkill) BeheadOnStrikeLocked(player, m, skillStats, applied.Value.Life == 0, weaponAttack && weapon.Melee);
                        if (effectId == "VaalCleave" && applied.Value.Life == 0)
                            VaalCleaveOnKillLocked(player, m, skillStats, playerStats);
                        bool fortifiedThisHit = !fortificationGranted && (fortificationGranted = FortificationOnDamageLocked(player, m,
                            fortificationDamage, isMeleeSkill, playerStats, fortifySkill,
                            movement: isMovementSkill, retaliation: isRetaliationSkill,
                            weaponClass: sweepWeaponClass, secondWeaponClass: secondSweepWeaponClass));
                        if (fortifiedThisHit) AfterFortificationGainLocked(player, playerStats);
                        stun = stun with { FortificationDamage = fortificationDamage, Fortified = fortifiedThisHit };
                        if (!rageGranted) rageGranted = RageOnHitWithWeaponLocked(player, attack: !spell,
                            melee: isMeleeSkill, critical, sweepWeaponClass, skillStats, playerStats: playerStats,
                            secondWeaponClass: secondSweepWeaponClass, target: m, retaliationRage: retaliationRageOnHit);
                        if (isMeleeSkill)
                        {
                            if ((criticalRoll.CorruptingCryExerts is not null || warcryTriggers is not null) && !isSplashVictim)
                            {
                                if (criticalRoll.CorruptingCryExerts is not null)
                                    ApplyCorruptingCryExertionLocked(player, criticalRoll, id, m, at);
                                if (warcryTriggers is not null) ExertedMeleeHitLocked(player, warcryTriggers, m.Walk.Position(at), at);
                            }
                            if (shockwaveSupport)
                                TriggerShockwaveLocked(player, skillId, admittedGem, hand, weapon, offCritical, m.Walk.Position(at), at);
                            if (pyreTarget)
                                TriggerPyreLocked(player, skillId, admittedGem, hand, weapon, offCritical, m.Walk.Position(at), at);
                            if (goreShockwave is { } gore)
                                TriggerGoreShockwaveLocked(player, gore, m.Walk.Position(at), at);
                            if (applied.Value.Life == 0) FortificationOnMeleeKillLocked(player, m, playerStats, skillStats);
                            GainValourFromMeleeLocked(player, m, applied.Value.Life == 0, at, playerStats);
                            CombatRushOnHit(player, skillStats, at);
                            HallowOnMeleeHit(player, m, skillStats, at, playerStats);
                            ExcommunicateOnMeleeHit(player, m, skillStats, at);
                        }
                        ApplyMonsterReflectToPlayerLocked(player, id, m, taken, directDamage, critical, at, playerStats, skillStats);
                        if (isAttackSkill && m.Hostile && !m.Invulnerable)
                            ReflectAttackSelfHitLocked(player, playerStats, at, skillStats, critical,
                                (long)WeaponReflectedPhysical(weaponLocal) + WeaponReflectedPhysical(offHandLocal));
                    }
                }
                if (applied is not { } hit) continue;
                if (!wildStrike || !isSplashVictim) onHit?.Invoke(id);
                if (onDirectHit is not null && !sunderShockwave && !isSplashVictim) onDirectHit(id);
                if (reave && !reaveGained && !isSplashVictim)
                {
                    reaveGained = true;
                    GainReaveStage(player, Stat);
                }
                if (boneshatter is { Pulse: false } traumaStrike && !isSplashVictim)
                {
                    traumaStrike.DirectHits.Add(id);
                    var source = m.Walk.Position(ProjectileWorldTime(player));
                    var priorStun = stun.OnStunDuration;
                    stun = stun with { OnStunDuration = seconds => { priorStun?.Invoke(seconds); traumaStrike.Stuns.Add((source, seconds)); } };
                }
                if (scheduledSession is { } scheduled)
                {
                    using (ProjectileMutation(player, advance: false))
                    {
                        if (ownerContact)
                        {
                            ChargesOnHit(player, m, critical, spell, gem.Effect, gem.Level, gem.Quality, primary: !primaryChargeUsed, skillStats: skillStats);
                            primaryChargeUsed = true;
                        }
                        if (reflected.Count > 0 && playerStats is not null)
                            ReflectPendingAilmentsLocked(player, reflected, ProjectileWorldTime(player), playerStats, AreaRng(player));
                        CommitScheduledMeleeHit(scheduled, id, m, hit, damage, critical, stun, feedbackSequence,
                            infernalBlast is not null ? $"{gem.Name} charge explosion"
                                : retainedAttack is null ? gem.Name : $"{gem.Name} ({retainedAttack.Phase})",
                            settleKill: singleStrikeTarget is not null, hitCode: hitCode, knockback: nativeKnockback,
                            actionHit: infernalBlast is null && presentAttacker, proxyActor: retainedAttack?.ProxyActor,
                            playerKill: ownerContact, meleeKill: isMeleeSkill, skillStats: skillStats);
                        if (singleStrikeTarget is null && hit.Life == 0) deaths.Add((id, m));
                    }
                    scheduled.Enqueue(() => SendDotBuff(player, ignited, igniteLog));
                    scheduled.Enqueue(() => SendDotBuff(player, bled, bleedLog));
                    continue;
                }
                if (critical) _ = GainFlaskChargesOnCrit(player);
                if (critical && hasProfaneGroundChance) await MaybeCreateProfaneGround(player, m.Walk.Position(ProjectileWorldTime(player)));
                await NotifyMonsterHit(player, id, m, hit, damage,
                    $"{gem.Name}{(hammer is not null ? " (holy hammer)" : sunderShockwave ? " (shockwave)" : "")}{(critical ? " (critical)" : "")}{handNote}{(resistance is null ? "" : $", {resistance}")}",
                    melee: melee ?? !spell, sequence: feedbackSequence, deaths: deaths, hitCode: hitCode, stun: stun, critical: critical,
                    impactArt: impactArt,
                    knockback: nativeKnockback);
                await SendDotBuff(player, ignited, igniteLog);
                await SendDotBuff(player, bled, bleedLog);
                ChargesOnHit(player, m, critical, spell, gem.Effect, gem.Level, gem.Quality, primary: !primaryChargeUsed, skillStats: skillStats);
                primaryChargeUsed = true;
            }
        }
        finally
        {
            if (sweepStats is { } stats) stats.Dispose();
        }
        await SettleSweep();
        if (landed > 0 && ownerContact && !spell && traumaUse is { Gained: false }
            && boneshatter is null && infernalBlast is null && hammer is null && retainedAttack is null)
            using (ProjectileMutation(player, advance: scheduledSession is null))
                TryGainTraumaLocked(player, scheduledSession, admittedGem, traumaUse, ProjectileWorldTime(player), "Trauma");
        if (holyPath) await PublishFlaskChanges(player);
        // The wave reports its own shape (the tunables to calibrate, GroundSlamWave) instead of the circle; a gem melee
        // attack reports the clip its contact came from (GemAttackContactDelay), which the live check can compare with the
        // client's animation.
        string shape = wave
            ? $"in a wave {waveLength:0.#} cells long from ({from.X}, {from.Y}) toward ({waveDir.X:0.##}, {waveDir.Y:0.##}), "
                + $"half angle {waveHalfAngle:0.#} deg at {GroundSlamWave.CellsPerSecond:0.#} cells/s"
            : shieldUse is { } shieldWave
                ? $"in shield wave {shieldWave.Phase + 1} from ({centre.X}, {centre.Y}), "
                    + $"side radius {shieldWave.Waves.SideRadius}, centre radius {shieldWave.Waves.CentreRadius}"
                : sunder is not null ? "along the Sunder wave"
                : tectonic is not null ? $"along fissures starting at ({from.X}, {from.Y})"
                : lacerate is { } slash
                    ? $"in Lacerate wave {slash.Phase + 1}, {slash.Waves.Angle} deg, {radius} cells from ({centre.X}, {centre.Y})"
                    : cleave is { }
                        ? $"in Cleave's forward arc of {radius} cells from ({centre.X}, {centre.Y})"
                        : $"within {radius} cells of ({centre.X}, {centre.Y})";
        string contact = holdsItsSwing
            ? $", contact {contactFraction:0.###} of the attack ({(contactClip is null ? "the attack1 fallback" : contactClip)})"
            : "";
        Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: {(hammer is not null ? "holy hammer" : spell ? "spell" : "attack")} hit {targets.Count} monster(s) {shape}{contact}{handNote} (t={AreaTime(player):0.000})");
        // An immediate (triggered) spell has no cast clip to draw Discharge's explosion: the server draws it.
        if (discharge is not null
            && SpendDischargedCharges(player, gem.Name, gem.Gem, discharge, Stat(global::Stat.DischargeChanceNotToConsumeChargesPct), targets.Count)
            && immediate && spell)
            await ShowTriggeredDischarge(player, gem.Gem, discharge, centre, radius);
        // Holy Sweep's hammers fall on enemies this sweep struck; Hammerfalls' waves fall around the player's cell, as
        // the client centres them (its controller's +0x35c is the owner's cell).
        if (holyHammers is { } hammers)
            _ = RunHolyHammers(player, skillId, gem, hammers, skillStats, from, to, radius,
                hammerTargets!, damageMore, sequence, repeat, criticalRoll);
        if (effectId != VaalReapEffect && BloodCharges.Uses(Stat) && playerStats is not null)
        {
            bool changed;
            changed = player.PlayerLife > 0 && SettleBloodChargesLocked(player, playerStats, deaths.Count, landed - deaths.Count);
            if (changed)
            {
                if (scheduledSession is { } scheduled)
                    scheduled.Enqueue(() => SendBloodCharges(player, $"{gem.Name}: {landed} hit, {deaths.Count} killed"));
                else await SendBloodCharges(player, $"{gem.Name}: {landed} hit, {deaths.Count} killed");
            }
        }
        bool nextWave = shieldUse?.TryAdvance() == true || lacerate?.TryAdvance() == true;
        if (nextWave || shieldUse is null && strikeIndex == 0 && strikes > 1)
        {
            double next;
            if (nextWave)
            {
                if (lacerate is not null)
                {
                    lacerate.FortificationGranted = fortificationGranted;
                    lacerate.RageGranted = rageGranted;
                    next = lacerate.DueAt;
                }
                else
                {
                    shieldUse!.FortificationGranted = fortificationGranted;
                    shieldUse.RageGranted = rageGranted;
                    next = shieldUse.DueAt;
                }
            }
            else
            {
                (double gap, bool keyframe) = GemAttackStrikeGap(player, contactClip);
                next = contactAt + gap * (strikeSeconds ?? SupportedAttackSeconds(player, skillId, hand));
                if (!keyframe) contactClip = null;
            }
            double wait = next - AreaTime(player);
            if (!nextWave || wait > 0) await AreaDelay(player, Math.Max(0, wait));
            await WhilePaused(player);
            if (Replaced() || player.Closed || !Current()) return;
            if (!nextWave)
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: strike 2 at {next:0.000} "
                    + $"({contactClip ?? "modelled half-attack gap"})");
            await AreaSkillHitStrike(player, skillId, gem, from, to, immediate: true,
                sequence: sequence, actionToken: actionToken, cooldownUse: cooldownUse, melee: melee, damageMore: damageMore,
                excludeMonster: excludeMonster, criticalRoll: criticalRoll, channelGeneration: channelGeneration, targetId: targetId,
                repeat: repeat, radiusOverride: radiusOverride, once: null, repeatDelay: repeatDelay, radiusMore: radiusMore,
                sacrifice: sacrifice, swingAt: null, triggeredCurrent: triggeredCurrent, discharge: discharge,
                strikeIndex: nextWave ? 0 : 1, firstContactAt: next, ruthlessUse: ruthlessUse, priorTargets: alreadyHit, scaledBlastChaos: scaledBlastChaos,
                singleStrikeTarget: singleStrikeTarget, onHit: onHit, scheduledSession: scheduledSession, cryExerted: cryExerted, prepaidRawExtra: prepaidRawExtra, baseChaos: baseChaos, hammer: hammer, brandedTarget: brandedTarget,
                targetFilter: targetFilter, extraStunThresholdReduction: extraStunThresholdReduction, extraStunDurationPct: extraStunDurationPct,
                extraKnockbackDistancePct: extraKnockbackDistancePct, removeStunAndKnockback: removeStunAndKnockback,
                offHandWeapon: offHandWeapon, shieldUse: shieldUse, additionalStrikeTargets: additionalStrikeTargets,
                lacerate: lacerate, seismicExerted: seismicExerted, ancestralTargets: ancestralTargets, rallyingDamage: rallyingDamage,
                traumaUse: traumaUse, fistArea: fistArea);
        }
    }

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
        List<(uint Id, (int X, int Y) At)> struck, double damageMore, ushort sequence, int repeat, SkillCriticalRoll? criticalRoll)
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
            int repeatsLeft = Math.Max(0, MeleeAttackRepeats(player, skillId) - repeat);
            if (!hammers.Hammerfall)
            {
                List<(uint Id, (int X, int Y) At)> ordered;
                ordered = ClientEntityGrid.Ordered(player, struck, s => s.Id, s => s.At);
                var picked = HolySweepHammers.Pick(ordered, hammers.Count, sequence, player.Id,
                    s => HolySweepHammers.SweepAngle(centre, facing, s.At), repeatsLeft);
                if (picked.Count == 0) return;
                waves.Add((HolySweepHammers.FallSeconds, [.. picked.Select(p => p.At)]));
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
                        if (m.Hostile && !m.Dead && m.Life > 0 && m.OwnerId is null)
                            monsters.Add((id, m.Walk.Position(now), Math.Clamp((m.Variety?.ObjectSize ?? 1) - 1, -1, 127)));
                    monsters = ClientEntityGrid.Ordered(player, monsters, m => m.Id, m => m.At);
                    var wave = HolySweepHammers.Wave(monsters, taken, centre, sweepRadius, hammers.Count, Walkable,
                        sequence, player.Id, index, repeatsLeft);
                    Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: hammer wave at {at:0.##} s: "
                        + string.Join(", ", wave.Select(h => h.Id is uint id ? $"0x{id:x}" : $"({h.At.X}, {h.At.Y})")));
                    if (!await WaitProjectileTime(player, start + at + HolySweepHammers.HammerfallHitSeconds, epoch)) return;
                    foreach (var (_, point) in wave)
                        await AreaSkillHit(player, skillId, gem, point, point, immediate: true, sequence: sequence,
                            melee: false, damageMore: damageMore * hammers.More, criticalRoll: criticalRoll, repeat: repeat,
                            radiusOverride: radius, hammer: hammers);
                }
                return;
            }
            foreach (var (at, points) in waves)
            {
                if (!await WaitProjectileTime(player, start + at, epoch)) return;
                foreach (var point in points)
                    await AreaSkillHit(player, skillId, gem, point, point, immediate: true, sequence: sequence,
                        melee: false, damageMore: damageMore * hammers.More, criticalRoll: criticalRoll, repeat: repeat,
                        radiusOverride: radius, hammer: hammers);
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

    internal static async Task<bool> HitMonsterFromSource(Player player, uint id, SpawnedMonster m,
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

    internal static (int Damage, string? Resistance, DamagePacket Mitigated, HitTakenRules Rules) ResolveMonsterHit(
        SpawnedMonster m, DamagePacket rolled, bool critical, bool attack, double now, HitResistances.Mods mods, Penetration.PerType pen = default,
        bool invertElemental = false, Random? random = null, bool trapOrMine = false, int additionalTakenPct = 0,
        int additionalElementalTakenPct = 0, bool? spell = null, int overwhelmPhysicalReduction = 0, bool cannotSuppress = false)
    {
        var described = new List<string>();
        rolled = m.Effects.RemoveImmuneDamage(rolled);
        mods = ImpurityHitMods(m, now, mods);
        var strike = new HitResistances.Strike(Critical: critical, Attack: attack);
        var elemental = ReadElementalHitResistances(m, rolled, now, pen, strike, mods);
        var mitigated = rolled.Select((type, range) =>
        {
            if (range.IsZero) return range;
            if (AvoidsMonsterDamageType(m, random)) return default;
            var (resistanceType, value) = ElementalHitResistance(m, type, pen, now, strike, mods, elemental);
            if (type == DamageType.Chaos
                && mods.ChaosSelection != HitResistances.ResistanceSelection.Default)
            {
                bool highest = mods.ChaosSelection == HitResistances.ResistanceSelection.Highest;
                int selected = DamageModel.Capped(value.Value, value.Maximum);
                foreach (var alternative in DamageTypes.ConversionOrder)
                {
                    if (!DamageTypes.IsElemental(alternative)) continue;
                    var candidate = MonsterHitResistance(m, alternative, pen, now);
                    int resistance = DamageModel.Capped(candidate.Value, candidate.Maximum);
                    if (highest ? resistance <= selected : resistance >= selected) continue;
                    selected = resistance;
                    resistanceType = alternative;
                    value = candidate;
                }
            }
            if (HitResistances.Describe(resistanceType, value, strike, mods) is { } note) described.Add(note);
            double effective = HitResistances.FinalValue(resistanceType, value, strike, mods, invertElemental);
            return range.Scale(Math.Max(0, 1 - effective / 100));
        });
        int ignorePhysicalChance = ActorScale.Saturate((long)mods.IgnorePhysicalReductionChance
            + (attack ? mods.TincturedWeaponIgnorePhysicalReductionChance : 0));
        bool ignorePhys = mods.IgnorePhysicalReduction || (rolled[DamageType.Physical].Max > 0
            && GameServer.Core.World.RandomRolls.Chance(ignorePhysicalChance, 100, random ?? Random.Shared));
        int takenPct = additionalTakenPct + (trapOrMine ? BearTrapDamageTaken(m, now) : 0);
        int damage = MonsterTakesMitigatedCore(m, mitigated, spell: spell ?? !attack, now, takenPct, ignorePhys, random,
            additionalElementalTakenPct, overwhelmPhysicalReduction: overwhelmPhysicalReduction, cannotSuppress: cannotSuppress);
        return (damage,
            described.Count > 0 ? string.Join(", ", described) : null, mitigated,
            new(takenPct, additionalElementalTakenPct, ignorePhys, overwhelmPhysicalReduction));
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
            IgnoreChaos: ignoreResistances || Has(Stat.VirtualHitsIgnoreEnemyChaosResistance),
            IgnoreLightning: Has(Stat.VirtualHitsIgnoreEnemyLightningResistance),
            IgnorePhysicalReduction: Has(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReduction),
            IgnorePhysicalReductionChance: ActorScale.Saturate((long)Value(Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance)
                + (weaponLocal?.GetValueOrDefault(Stat.LocalHitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance) ?? 0)))
        {
            IgnoreCold = Has(Stat.VirtualHitsIgnoreEnemyColdResistance),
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
        Action? onAccepted = null) =>
        ApplyMonsterHitCoreLocked(player, m, damage, null, playerStats, allyAt, cull, null, chaosDamage,
            critical: critical, onAccepted: onAccepted);

    static MonsterHit? ApplyMonsterIndirectDamageLocked(Player player, SpawnedMonster monster, int damage,
        int chaosDamage = 0, (int X, int Y)? allyAt = null, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        ApplyMonsterHitCoreLocked(player, monster, damage, null, playerStats, allyAt, default, null, chaosDamage, hitContact: false);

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
        monster.Effects[Stat.AvoidDamagePct] - (long)monster.PerTypeHitAvoidancePct is > 0 and var chance
        && RandomRolls.Chance((int)Math.Min(chance, 100), 100, Random.Shared);

    const string OwnedEnemyHitRecently = "owned_enemy_hit";

    static MonsterHit? ApplyMonsterHitCoreLocked(Player player, SpawnedMonster m, int damage,
        bool? rampageSource, IReadOnlyDictionary<uint, int>? playerStats, (int X, int Y)? allyAt,
        Cull cull, IReadOnlyDictionary<uint, int>? cullPlayer, int chaosDamage, ImpaleContact? impale = null,
        bool bypassesShell = false, bool ignoresProximityShield = false, bool? ownHit = null, bool hitContact = true,
        Player? reapHitOwner = null, bool critical = false, bool playerSource = true, Action? onAccepted = null)
    {
        if (m.Dead || m.Life == 0) return null;
        // The Divine shrine's aura: a monster wearing base_cannot_be_damaged (MonsterAuraEffect puts it in the monster's
        // EncounterStats, whether it was there when the shrine spawned or walked in later) takes no hit at all, so every
        // path through this funnel leaves its life alone.
        if (m.Effects[Stat.BaseCannotBeDamaged] > 0) return null;
        // A proximity shield rejects hits outside the ring. Whole-hit avoidance is separate from type avoidance.
        if (!ignoresProximityShield && (MapEssences.ProximityShieldBlocksLocked(player, m, allyAt)
            || MonsterProximityShieldBlocksLocked(player, m, allyAt, hitContact))) return null;
        if (damage > 0 && AvoidsMonsterHit(m)) return null;
        onAccepted?.Invoke();
        double hitNow = ProjectileWorldTime(player);
        if (hitContact && damage >= 0 && m.Hostile && !m.Invulnerable && (ownHit ?? (allyAt is null)))
            QueueMonsterColdThornsLocked(player, m, AreaTime(player));
        if (impale is { } contact)
        {
            int beforeImpales = m.Impale.Stacks;
            var impaleResult = ApplyImpaleContact(m, damage, contact.Physical, contact.At, hitNow, contact.Rules, contact.Random);
            damage = impaleResult.Damage;
            if (impaleResult.Applied || m.Impale.Stacks != beforeImpales) NotifyMonsterImpaleChanged(player, m);
        }
        if (playerSource)
        {
            int taken = m.Effects[Stat.BlightMonstersDamageTakenFromPlayerSourcesPlusPctFinal];
            if (taken != 0)
            {
                long multiplier = Math.Max(0, 100L + taken);
                damage = ActorScale.Saturate(damage * multiplier / 100);
                chaosDamage = ActorScale.Saturate(chaosDamage * multiplier / 100);
            }
        }
        int afterShell = AbsorbSomaticShell(m, damage, ref chaosDamage, hitNow, bypassesShell);
        int afterWard = AbsorbMonsterWardLocked(player.Area, m, afterShell, ref chaosDamage, hitNow);
        int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, m, afterWard, chaosDamage, AreaTime(player));
        uint before = m.Life;
        if (allyAt is null) SpiderHitRewardsLocked(player, m, hitNow, playerStats);
        (m.Life, bool starts) = TakeOwnerHitLocked(player, m, lifeDamage, cull, rampageSource, playerStats, cullPlayer);
        if (hitContact && damage >= 0)
        {
            if (ownHit ?? (allyAt is null))
            {
                AlchemistChargeOnHitLocked(player, m, hitNow);
                NonUniqueFlaskChargeOnHitLocked(player, m, playerStats, hitNow);
                TryRestoreWardOnHitLocked(player, hitNow, playerStats);
                if (allyAt is null) ReplicaHallowOnHitLocked(player, m, hitNow, playerStats ?? PlayerStatValues(player));
                if (critical) TriggerConsecrateOnCriticalHitLocked(player, m);
            }
            PenanceMarkOnHitLocked(player, m, hitNow);
        }
        if (m.Life == 0) m.Overkill = (int)Math.Clamp((long)lifeDamage - before, 0, int.MaxValue);
        if (m.Kit.Count > 0) BossKits.TakeDamage(m, (long)before - m.Life);
        CaptureHitCorpseDestructionLocked(player, m, directPlayerHit: allyAt is null, playerStats);
        if (m is { Hostile: true, Invulnerable: false, EntranceGrace: false } && (ownHit ?? (allyAt is null)))
        {
            player.RecentEvents.Record(OwnedEnemyHitRecently, hitNow);
            if (!player.Reservations.Secondary) TriggerIntuitivePlayerLinkLocked(player, m, hitNow);
        }
        if (allyAt is null)
        {
            m.PlayerHitAt = hitNow;
            RecordOwnerEnemyHitLocked(player, m, hitNow);
            player.RecentEvents.Record(StatConditions.HitEnemy, m.PlayerHitAt);
            GainConvergenceOnHitLocked(player, m, m.PlayerHitAt, playerStats);
        }
        if (m.Life == 0)
        {
            m.Aggro = false;
            m.Dead = true;
            CleanupDeadMonsterLocked(player.Area, m.ObjectId, m, reapHitOwner);
            CollectVaalSoulAtDeathLocked(player, m);
        }
        else if (m.Hostile)
        {
            if (hitContact && damage >= 0) ApplyPunishmentOnHitLocked(player, m, hitNow);
            GainMonsterChargeWhenHitLocked(player, m, hitNow);
            var pos = m.Walk.Position(hitNow);
            if (!(m.ReturningHome && m.SpawnAnchor != default && Dist(pos, m.SpawnAnchor) > 2.0 * Math.Max(40, m.AggroRange)))
            {
                bool wasAggro = m.Aggro;
                m.Aggro = true;
                m.ReturningHome = false;
                m.LastTarget = null;
                if (!wasAggro) AlertPackLocked(player, m, pos, hitNow);
            }
        }
        TriggerElementalRelicLocked(player, m, hit: damage > 0, killed: m.Life == 0, allyAt);
        if (allyAt is null && damage > 0 && !player.Reservations.Secondary) ReservationHitLocked(player, m);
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

    static async Task NotifyMonsterHitCore(Player player, uint id, SpawnedMonster m,
        MonsterHit hit, int damage, string by, bool log, bool melee, ushort sequence,
        List<(uint Id, SpawnedMonster M)>? deaths, byte hitCode, StunHit? stun, bool critical, string? impactArt,
        SpawnedMonster.NativeKnockback? knockback = null, IReadOnlyDictionary<uint, int>? skillStats = null)
    {
        var (life, stageStarts) = hit;
        if (life == 0)
        {
            SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]); Note(!log ? null : $"0x01b3 monster 0x{id:x} hide_mini_life_bar = 1");
            EndDot(player, id, ref m.Poisons.Buff, m.Poisons.BuffSource);
        }
        // The hit result for the client's damage/effect pipeline (0x1af): a melee hit plays the target's blood and the weapon
        // impact sound "bonk" locally, 0x1b1 stays authoritative on life. Spells and projectiles have their own impact and skip it.
        // The life update follows its hit message in the attacker's turn; one with no hit message stays where it was.
        var order = melee ? HitOrder(player, player.Id) : default;
        if (melee)
        {
            double now = AreaTime(player);
            var (px, py) = player.Walk.Position(now);
            var (mx, my) = m.Walk.Position(now);
            await SendWorldRecord(player, player.Id, MeleeHitFeedback(player.Id, sequence, id, hitCode,
                    HitAngle(mx - px, my - py), critical, impactArt, order.Key, order.Hit, knockback),
                !log ? null : $"0x01af player hit on monster 0x{id:x} (skill, sequence 0x{sequence:x4})");
            if (impactArt is not null) await PresentMeleeImpact(player, impactArt, (px, py), (mx, my));
        }
        else if (damage > 0)
        {
            double now = AreaTime(player);
            var (px, py) = player.Walk.Position(now);
            var (mx, my) = m.Walk.Position(now);
            var hitOrder = HitOrder(player, player.Id);
            byte code = HitCodeWithVariation(hitCode, damage, m.MaxLife, critical || life == 0);
            ushort flags = (ushort)(0x4000 | HitTypeFlag(code) | (critical ? 0x0020 : 0));
            byte kind = 0x03, angle = HitAngle(mx - px, my - py);
            ApplyNativeKnockback(knockback, ref flags, ref kind, ref angle, out ushort u3c, out ushort u3e);
            await SendWorldRecord(player, player.Id, InstanceProtocol.ActionHit(player.Id, sequence == 0 ? (ushort)0xffff : sequence, id,
                    flags: flags, kind: kind, code: code, angle: angle, u3c: u3c, u3e: u3e, orderKey: hitOrder.Key, checkpoint: hitOrder.Hit),
                !log ? null : $"0x01af spell/area hit on monster 0x{id:x} (sequence 0x{sequence:x4})");
        }
        // The hit reaction: one of the rig's TakeHit clips and its SoundEvent (0x1b2), as in Attack.
        await SendFlinch(player, id, m, stun ?? new(damage), log);
        Note(!log && life > 0 ? null : $"0x01b1 monster 0x{id:x} hit by {by} for {damage}, life {life}/{m.MaxLife}{(life == 0 ? " (dies)" : "")}");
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

    public sealed record PlayerRecoveryIntent(int Epoch, int Action, double Until, float Seconds);

    sealed record SpellWindup(int Action, int Recovery, int Epoch, double Until);
    static readonly RuleTable<Player, SpellWindup> SpellWindups = new();
    static readonly RuleTable<Player, SpellWindup> RetaliationWindups = new();

    static bool RetaliationPreventsStun(Player player, double now) =>
        RetaliationWindups.TryGetValue(player, out var windup)
        && now < windup.Until && windup.Action == player.ActionCount
        && windup.Recovery == player.ActionInterruptionGeneration && windup.Epoch == player.ProjectileEpoch;

    sealed record ActiveSkillImmunity(int Action, int Recovery, int Epoch, double Until, double StunUntil, int StunAvoidancePct,
        bool CannotBeInterrupted, bool CannotBeKnockedBack);
    static readonly RuleTable<Player, ActiveSkillImmunity> ActiveSkillImmunities = new();

    static void RecordActiveSkillImmunity(Player player, int action, IReadOnlyDictionary<uint, int> skillStats,
        double now, double durationSeconds, double? contactSeconds = null)
    {
        if (durationSeconds <= 0) return;
        bool noStun = skillStats.GetValueOrDefault(Stat.SkillCannotBeStunned) != 0;
        bool noStunBeforeContact = !noStun && skillStats.GetValueOrDefault(Stat.SkillCannotBeStunnedBeforeContactPoint) != 0;
        int stunAvoidance = Math.Clamp(skillStats.GetValueOrDefault(Stat.AvoidInterruptionWhileUsingThisSkillPct), 0, 100);
        bool noInterrupt = skillStats.GetValueOrDefault(Stat.SkillCannotBeInterrupted) != 0;
        bool noKnockback = skillStats.GetValueOrDefault(Stat.SkillCannotBeKnockedBack) != 0;
        if (!noStun && !noStunBeforeContact && !noInterrupt && !noKnockback && stunAvoidance == 0) return;
        double stunUntil = noStun ? now + durationSeconds
            : noStunBeforeContact ? now + Math.Max(0, contactSeconds ?? durationSeconds)
            : double.NegativeInfinity;
        ActiveSkillImmunities.AddOrUpdate(player, new(action, player.ActionInterruptionGeneration,
            player.ProjectileEpoch, now + durationSeconds, stunUntil, stunAvoidance, noInterrupt, noKnockback));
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
        var active = CurrentActiveSkillImmunity(player, now, includeStunAvoidanceRepeats: true);
        if (active is not null && now < active.StunUntil) return 100;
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
        (CurrentActiveSkillImmunity(player, now) is { CannotBeKnockedBack: true })
        || PaidChannelHasSkillStat(player, Stat.SkillCannotBeKnockedBack);

    static bool InSpellCast(Player player, double now) =>
        player.PaidChannel is { } channel && CastingSpell(player, channel.Effect) && PaidChannelCurrent(player, channel)
        || SpellWindups.TryGetValue(player, out var windup)
            && now < windup.Until && windup.Action == player.ActionCount
            && windup.Recovery == player.ActionInterruptionGeneration && windup.Epoch == player.ProjectileEpoch;

    // Cancellation belongs to the hit boundary; the native animation is a projection of that committed interval.
    public static PlayerRecoveryIntent? CommitPlayerHitRecoveryLocked(Player player, int damage, double now) =>
        CommitPlayerHitRecoveryLocked(player, damage, now, attacker: 0);

    static PlayerRecoveryIntent? CommitPlayerHitRecoveryLocked(Player player, int damage, double now, uint attacker,
        bool melee = true, bool attack = true, bool spell = false, bool physicalOnly = true,
        bool? hadShield = null, double stunDurationIncrease = 0)
    {
        if (damage <= 0 || RetaliationPreventsStun(player, now) || KiaraImmunityAt(player, now)) return null;
        var stats = CharacterPlayerStats(player);
        int Get(uint key) => stats.GetValueOrDefault(key);
        void Trace(string reason)
        {
            if (Get(WardBreakEffects.StunRecoverySource) > 0)
                Console.WriteLine($"[gateway] Turtle Shell stun: {reason}");
        }
        // WithRage folds the mastery into stun_threshold_+%. Its source coefficient stays in the stat snapshot.
        if (stats.FirstOrDefault(s => s.Value != 0 && s.Key != Stat.StunThresholdPlusPctPerRage
                && PlayerHitRecovery.UnsupportedStat(s.Key)) is { Key: > 0 } unsupported)
        { Trace("unsupported stat " + Stats.Name(unsupported.Key)); return null; }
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
        var hit = new PlayerHitRecovery.HitContext(Melee: melee, PhysicalShare: physicalOnly ? 1 : 0,
            Attack: attack, Spell: spell, OnlyPhysical: physicalOnly,
            HasCurrentEnergyShield: hadShield ?? player.EnergyShield.Current > 0)
        {
            MaximumEnergyShield = player.EnergyShield.Maximum,
            MaximumMana = player.Pools.Mana,
        };
        double chance = PlayerHitRecovery.Chance(damage, player.PlayerMaxLife, Get, hit);
        if (skillAvoidance > 0) chance *= (100 - skillAvoidance) / 100d;
        int ignoreWhileCasting = Get(Stat.AvoidInterruptionWhileCastingPct);
        if (chance > 0 && ignoreWhileCasting > 0 && InSpellCast(player, now))
            chance *= (100 - Math.Min(ignoreWhileCasting, 100)) / 100d;
        float seconds = PlayerHitRecovery.Duration(Get, PlayerActionFactor(player), melee, stunDurationIncrease);
        if (seconds <= 0 || AreaRng(player).NextDouble() * 100 >= chance
            || player.Closed || player.PlayerLife == 0 || !player.HitRecovery.Begin(now, seconds))
        { Trace($"not accepted (chance {chance:0.###}%, duration {seconds:0.###} s)"); return null; }
        Trace($"accepted ({seconds:0.###} s, {Get(WardBreakEffects.StunRecoverySource)}% Life over one second)");
        player.LastStunnedOrBlockedStunAt = now;
        player.RecentEvents.Record(StatConditions.BeenStunned, now);
        player.WardBreak.Stunned(now, PanelStats.ZealotsOath(Get) ? player.Pools.EnergyShield : player.PlayerMaxLife,
            Get(WardBreakEffects.StunRecoverySource));
        bool uninterruptible = ActiveSkillCannotBeInterrupted(player, now);
        int action = uninterruptible ? player.ActionCount : Interlocked.Increment(ref player.ActionCount);
        bool wasCharging = IsShieldChargeActive(player);
        if (!uninterruptible)
        {
            CancelMeleeRepeats(player, now);
            EndShieldChargeIfInterrupted(player);
            SetChannelSkill(player, 0, now); player.NextAttackAt = now;
            player.LockstepActionBackswingUntil = 0;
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
        return new(player.ProjectileEpoch, action, player.HitRecovery.Until, seconds);
    }

    public static Task SendPlayerHitRecovery(Player player,
        PlayerRecoveryIntent recovery) => SendWorldRecord(player, player.Id, [], "0x01d1 player TakeHit recovery", atGate: () =>
        {
            return PlayerHitRecoveryRecordLocked(player, recovery, AreaTime(player));
        });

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

    // A hit's damage off a monster's life (in the area's frame): the new life, and whether the hit starts its boss stage
    // (BossFights; the stage is then taken, so it runs once).
    public static (uint Life, bool StageStarts) TakeDamageLocked(SpawnedMonster m, int damage, GameArea? area = null)
    {
        // While the stage runs the boss cannot die: its life fills up at the end anyway. The humanoid King also waits for
        // the maze/treant phase before the treant form takes over; a burst cannot skip it. Its floor is 50% life (the
        // phase 2 trigger), while the treant's emergence grace refuses all damage. A Mystic Fetish is immune until the
        // King's ritual reaches it.
        if (m.Invulnerable) return (m.Life, false);
        // An earlier aura tick cannot keep an ally alive after the totem dies or the ally leaves its range.
        if (m.Life > 0 && damage >= m.Life && area is not null && UndyingTotemProtectsLocked(area, m))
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
        // Encounter-owned non-lethal life floor: damage lowers life normally, stops at 1 instead of killing, and notifies
        // the controller once in the area's frame.
        if (m.OnNonLethalZero is { } onNonLethalZero)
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
        else if (m.Variety?.Id == "Metadata/Monsters/seawitchillusion/BossMerveil")
        {
            int transition = m.Variety.ComponentsOrBase.ToList().IndexOf("Transitionable");
            if (transition >= 0)
                await SendWorldRecord(player, id,
                    InstanceEntities.TransitionableUpdate(id, (byte)transition, 2),
                    $"0x02bc Merveil 0x{id:x} fight intro Transitionable → 2");
        }
    }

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
        foreach (var (key, value) in stats) player.Area.Stats.Set(id, key, value);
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
            // Match the variety's native remove_collidability clip timing on predictive clients instead of delaying
            // varieties without one by a fixed 165 ms.
            double delay = m.Variety is { } v ? (Monsters.CorpseUnblockMs(v.Id) ?? 0) / 1000d : CorpseBlockDelaySeconds;
            if (delay <= 0) _ = CorpseCleared(player, id, m);
            else SendAfter(player, delay, () => CorpseCleared(player, id, m));
        }
    }

    // Keeps the killed monster's body on a lockstep client and starts what ends it: the wait for its death message's
    // frame and, a death clip later, the 0x2b2. Called by the kill and by the death message's own write, in whichever
    // order they come: the periodic view of the monsters can write the death a frame before the hit's own message, and
    // either can go out before the kill's bookkeeping gets here (live 2026-11-10: a corpse whose clock started with the
    // second message blocked a frame longer than the client's, and a monster standing against it took another way
    // round; two whose messages both went out first blocked for the guard's whole second). False when there is no body
    // to keep, or its death was written and its body is gone again. Under conn.Monsters.
    static bool KeepCorpseLocked(Player player, uint id, SpawnedMonster m)
    {
        if (player.CorpseWalks(id, m)) return true;
        int ticks = CorpseBodyTicks(m.Variety is { } variety ? Monsters.CorpseUnblockMs(variety.Id) : 150);
        if (!player.RetainCorpseBody(id, m, ticks) || player.CorpseDeath(id, m) is not { } death) return false;
        _ = AreaFrames.Start(async () =>
        {
            try
            {
                if (await Task.WhenAny(death, AreaDelay(player, CorpseDeathWaitSeconds)) != death)
                    if (player.Connection.LockstepFrame is { } frame && player.CorpseAwaitsDeathOf(id))
                    {
                        StepWalkers(player, frame.Start);
                        player.CorpseDied(id, frame);
                    }
                if (!death.IsCompletedSuccessfully) return;
                // The clear waits for the frame that starts at the death plus its clip's frames.
                for (double at = death.Result + ticks * (FrameMs / 1000d); AreaTime(player) < at - 1e-6 && !player.Closed && !player.LeavingArea;)
                    await AreaWait(PlayerUpdateRole.MonsterAction, FrameMs);
                await CorpseCleared(player, id, m);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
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
        foreach (var record in delta)
        {
            if (!record.For(player) || record.Bytes.Length < 21) continue;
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
        if (!kept || !player.CorpseAwaitsDeathOf(id)) return;
        StepWalkers(player, frame.Start);
        player.CorpseDied(id, frame);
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

    static async Task MonsterKilledBy(Player player,
        uint id, SpawnedMonster m, bool playerKill, bool byHit = true, IReadOnlyDictionary<uint, int>? skillStats = null, bool meleeKill = false)
    {
        if (player.Area.Owned) player.Area.Delta.DiscardActions(id);
        if (m.ShockedAtDeath is null) CaptureLootAilmentsAtDeath(m, ProjectileWorldTime(player));
        double deathNow = AreaTime(player);
        bool creditedByGravebind = !playerKill && GravebindCreditsKill(player, m.Walk.Position(deathNow), deathNow);
        if (playerKill) RecordVaalDeathFortification(player, m);
        playerKill = CountsAsPlayerKill(player, m, playerKill || creditedByGravebind);
        // Guarantee the mini life bar is hidden for every kill path (AreaStats deduplicates when already set at the hit/DoT site).
        SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
        if (m.HasCurses || playerKill && m.Impale.Stacks > 0 || playerKill && m.Hostile && (HitMarkedMonsters.TryGetValue(m, out _)
                || !IndexedHitMarkAreas.TryGetValue(player.Area, out _)))
            using (ProjectileMutation(player, advance: false))
                if (CurrentGameWork && !player.Closed && !player.LeavingArea
                    && player.Area.Monsters.GetValueOrDefault(id) == m)
                {
                    double deathAt = ProjectileWorldTime(player);
                    if (playerKill && m.Hostile) IndexExistingHitMarksLocked(player);
                    if (playerKill && m.Hostile && HitMarkedMonsters.TryGetValue(m, out _))
                        HitSummonsOnDeathLocked(player, id, m, deathAt);
                    TransferCursesOnDeathLocked(player, m, deathAt);
                    if (playerKill) QueueItemKillImpaleReflectionLocked(player, m, deathAt);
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
        var explosionEquipment = playerKill ? CaptureKillEquipment(player, m, at, now) : default;
        bool blocked = HardcoreProgressBlocked(player);
        await SendVaalSouls(player);
        // Every kill in a survivors run feeds the run's own experience, whoever landed it (survivors-mode.md).
        // A dead Hardcore character's kills (an ignite still burning) make no progress, as a projectile's (CommitProjectileKill).
        if (blocked || m.Variety is not { } variety || !m.Hostile) return;
        // A Mystic Fetish is a destructible arena object: breaking it interrupts the King's ritual and gives no
        // experience, loot or quest progress of its own.
        if (KingInMists.IsFetish(variety)) return;
        var killer = PlayerOf(player);
        var monster = ModMonster(m, at);
        if (playerKill)
        {
            WitchbaneOnKill(player, m, AreaTime(player));
            GainMaddeningPresenceOnKill(player, m, now);
            if (MapDeathMarkDuration(player, m) is > 0 and var markMs)
                await ApplyMapDeathMarkOnKill(player, markMs);
            await GameEvents.RunMonsterKilled(new(player, monster));
            if (OnslaughtOnKill(player, AreaTime(player), m.TauntedAtDeath)) await SendKillOnslaught(player);
            GainChaoticMightOnKill(player, AreaTime(player));
            if (GrantKillBuffsLocked(player, m, meleeKill, AreaTime(player), AreaRng(player))) await SendWardBreak(player);
            ChargesOnKill(player, m, skillStats);
            if (RecoverOnKill(player, m, tinctureKill) is int deathEpoch)
                await PlayerDiedAtEpoch(player, "death from life lost on kill", deathEpoch);
            else if (player.PlayerLife > 0)
                GainPhasingOnKill(player);
            QueueEquipmentKillTriggersLocked(player, m, at);
            // ChargesOnKill recorded this accepted kill before the explosion samples its conditions.
            bool corpseDestroyed = destroyCorpse && DestroyHitKillCorpseLocked(player, id, m);
            bool corpseConsumed, devoured;
            now = AreaTime(player);
            // Devour's corpse is taken before the tattoo's roll: one killing blow consumes a corpse once.
            devoured = !corpseDestroyed && ConsumeDevouredCorpseLocked(player, id, m, now);
            corpseConsumed = corpseDestroyed || devoured || ConsumeCorpseOnKillLocked(player, id, m, now);
            if (corpseDestroyed) await SendDestroyedCorpseArt(player, at);
            if (corpseConsumed)
                await Game.SendWorldRemoval(player, id,
                    $"0x02bd corpse 0x{id:x} ({m.Label}) {(corpseDestroyed ? "destroyed on hit kill" : devoured ? "devoured by the supported skill" : "consumed by the killing blow")}");
            SporeguardOnKillLocked(player, at, now);
            await ExplodeOnKill(player, id, m, at, explosionEquipment, skillStats);
        }
        // Soul Eater eats the souls of anything killed nearby, the player's kill or not.
        SoulEaterSoul(player, id, at);
        if (HasAreaSummons(player))
            using (ProjectileMutation(player, advance: false))
                MinionSoulEaterSoulLocked(player, m, at, now);
        // Kin-death charge grants (Dread Primates / Undying Grapplers) & generic CastsOnDeath skills.
        MonsterKits.GrantKinDeathChargesLocked(player.Area, id, m, now);
        _ = AreaFrames.Start(() => MonsterKits.ExecuteDeathSkills(player, id, m, at));
        bool firstBossKill = HasUnsetKillQuestFlag(player, variety.Id);
        if (!firstBossKill && player.Instance is { } killInstance)
        {
            foreach (var peer in killInstance.Presence.PlayersExcept(player.Id))
            {
                if (peer is not { Closed: false, LeavingArea: false } other || !other.Connection.PlayerSent
                    || HardcoreProgressBlocked(other)) continue;
                if (HasUnsetKillQuestFlag(other, variety.Id)) { firstBossKill = true; break; }
            }
        }
        await SetQuestFlags(player, QuestFlagsOnKill(player, variety.Id));
        // The party's kill: every living player within the experience range takes their share
        // (Progression.PartyMultiplier), the killer included. The presence of a private area is the party (an area is
        // entered as the party's instance).
        var partyShares = PartyExperienceShares(player, at);
        ShareKill(player, id, m, variety, at, partyShares, deathNow);
        await GameEvents.RunKill(new(player, m, variety.Id, at) { PlayerKill = playerKill, CreditedByGravebind = creditedByGravebind });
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
        if (MonsterGrantsKillFlaskCharges(m))
            await GainKillCharges(player, m.Rarity, $"{m.Rarity} {m.Label} 0x{id:x} killed",
                flaskChargesPct, MarkedKillFlaskGain(player, m));
        await DropLoot(player, m, at, firstBossKill);
    }

    // The monster's items (ItemDrops.Roll) as WorldItem objects scattered around where it died, on walkable cells when the
    // area's walk map is known. Like dropped items they lie in the instance (InstanceStore).
    public static async Task DropLoot(Player player, SpawnedMonster m, (int X, int Y) at, bool firstBossKill = false)
    {
        var rng = AreaRng(player);
        var stacked = RollKillLoot(player, m, at, rng, firstBossKill, award: true);
        if (stacked.Count == 0) return;
        foreach (var drop in stacked)
        {
            var (x, y) = ScatterDropPosition(player, at, rng);
            var ground = new WorldItemObject(x, y, drop.Item);
            uint id = player.Instance.Ground.Add(ground, player);
            await SendGroundItem(player, id, ground,
                $"0x02bb create world item 0x{id:x} {drop.Type.Name} (item level {drop.Item.ItemLevel}) dropped by {m.Label} at ({x}, {y})", justDropped: true);
        }
    }
}
