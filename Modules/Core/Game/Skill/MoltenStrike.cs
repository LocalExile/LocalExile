using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// Molten Strike's projectile distribution, ballistic sector sampling and melee-strike target selection
/// (3.29.3c RE: 0x141a6a4b0 melee hit gate, 0x141ba8c50 target split, 0x141b6ade0 270° sector and 2–25 cell scaling,
/// 0x141b6b39a 633 ms flight clip synchronization, 0x141b6baa0 base radius 9).
/// </summary>
public static class MoltenStrikeGeometry
{
    public const int BaseExplosionRadius = 9;
    public const double BaseMinDistance = 2.0;
    public const double BaseMaxDistance = 25.0;
    public const double SectorHalfAngleRadians = 2.356194490192345; // 135 degrees (270° sector; 90° blank behind target)
    public const double DefaultClipSeconds = 0.633;

    public static int[] DistributeCount(int totalProjectiles, int hitTargetCount)
    {
        if (totalProjectiles <= 0 || hitTargetCount <= 0) return [];
        int perTarget = totalProjectiles / hitTargetCount;
        int remainder = totalProjectiles % hitTargetCount;
        var counts = new int[hitTargetCount];
        for (int i = 0; i < hitTargetCount; i++) counts[i] = perTarget + (i < remainder ? 1 : 0);
        return counts;
    }

    public static (double MinDistance, double MaxDistance) DistanceBounds(int radiusPercent, int projectileSpeedPct,
        int chainingRangePct) => DistanceBounds(radiusPercent, Math.Max(0, 100 + projectileSpeedPct) / 100.0, chainingRangePct);

    internal static (double MinDistance, double MaxDistance) DistanceBounds(int radiusPercent, double projectileSpeedFactor,
        int chainingRangePct)
    {
        int aoePct = Math.Max(0, 100 + radiusPercent);
        double chainFactor = Math.Max(0, 100 + chainingRangePct) / 100.0;
        int minScaled = (int)((int)(BaseMinDistance * aoePct / 100.0) * projectileSpeedFactor * chainFactor);
        int maxScaled = (int)((int)(BaseMaxDistance * aoePct / 100.0) * projectileSpeedFactor * chainFactor);
        double min = Math.Max(BaseMinDistance, minScaled);
        double max = Math.Max(min, maxScaled);
        return (min, max);
    }

    public static int EffectiveAnimationSpeedPct(int statAnimSpeedPct, int projectileCount) =>
        statAnimSpeedPct + 10 * Math.Max(0, projectileCount);

    public static ProjectileVector SwingOrigin((int X, int Y) playerAt, (int X, int Y) aim, double weaponRange)
    {
        double dx = aim.X - playerAt.X, dy = aim.Y - playerAt.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 1e-6) return new(playerAt.X, playerAt.Y);
        double reach = Math.Min(len, Math.Max(1.0, weaponRange * 0.5));
        return new(playerAt.X + dx / len * reach, playerAt.Y + dy / len * reach);
    }

    public static (ProjectileVector Target, double Speed) SampleBall(ProjectileVector origin,
        ProjectileVector aimDirection, double minDist, double maxDist, double clipSeconds, int animSpeedPct,
        Random random)
    {
        var forward = aimDirection.Length > 1e-6 ? aimDirection.Unit : new ProjectileVector(1, 0);
        double angleOffset = (random.NextDouble() * 2 - 1) * SectorHalfAngleRadians;
        var dir = forward.Rotate(angleOffset);
        double dist = Math.Max(BaseMinDistance, minDist + (maxDist - minDist) * random.NextDouble());
        var target = origin + dir * dist;
        double animScale = Math.Max(0.01, 1 + animSpeedPct / 100.0);
        double flightSeconds = Math.Max(0.001, clipSeconds / animScale * (0.9 + random.NextDouble() * 0.2));
        return (target, dist / flightSeconds);
    }

    public static uint? SelectGroundStrikeTarget(IEnumerable<(uint Id, (int X, int Y) Pos, int Size)> candidates,
        (int X, int Y) playerAt, (int X, int Y) aim, double weaponRange)
    {
        double dx = aim.X - playerAt.X, dy = aim.Y - playerAt.Y;
        double aimLen = Math.Sqrt(dx * dx + dy * dy);
        (double X, double Y) tip = aimLen <= weaponRange || aimLen <= 0
            ? (aim.X, aim.Y)
            : (playerAt.X + dx / aimLen * weaponRange, playerAt.Y + dy / aimLen * weaponRange);
        uint? bestId = null;
        double bestTip = double.PositiveInfinity, bestPlayer = double.PositiveInfinity;
        foreach (var (id, pos, size) in candidates)
        {
            double distPlayer = Math.Sqrt((pos.X - playerAt.X) * (double)(pos.X - playerAt.X)
                + (pos.Y - playerAt.Y) * (double)(pos.Y - playerAt.Y));
            if (distPlayer > weaponRange + Math.Max(0, size) + 2) continue;
            double distTip = Math.Sqrt((pos.X - tip.X) * (pos.X - tip.X) + (pos.Y - tip.Y) * (pos.Y - tip.Y));
            if (distTip < bestTip || (Math.Abs(distTip - bestTip) < 1e-9
                && (distPlayer < bestPlayer || (Math.Abs(distPlayer - bestPlayer) < 1e-9 && id < (bestId ?? uint.MaxValue)))))
            {
                bestId = id;
                bestTip = distTip;
                bestPlayer = distPlayer;
            }
        }
        return bestId;
    }
}

public static partial class Game
{
    internal const int MercenaryVaalMoltenStrikeEffect = 3731;
    const ushort MoltenStrikeFifthAttackBuffRow = 2353;

    internal static bool IsMercenaryMoltenStrike(int? effect) => effect is >= 3723 and <= 3725;

    static void ReleaseMercenaryMoltenStrike(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        ProjectileVector origin, (int X, int Y) target, double now, ushort sequence)
    {
        if (!MonsterPresent(player, id, monster) || !monster.CanFight(player) || MonsterDamageSuppressed(monster, now)) return;
        var catalog = SkillsFor(player);
        const string metadata = "Metadata/Projectiles/MoltenStrikeChunk";
        if (catalog.Projectile(metadata) is not { } art) return;
        if (attack.Effect is not int effect) return;
        var own = GolemData.Skill(catalog, effect, monster.Level).Stats;
        int Get(uint stat) => own.GetValueOrDefault(stat);
        int count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles));
        int chains = Get(Stat.MoltenStrikeProjectilesChainWhenImpactingGround) == 0 ? 0 : Math.Max(0, Get(Stat.NumberOfChains));
        double radius = SkillArea.Radius(MoltenStrikeGeometry.BaseExplosionRadius + Get(Stat.ActiveSkillBaseRadiusPlus),
            Get, spell: false) * monster.Effects.AreaScaleFactor;
        var projectile = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, true,
            catalog.ProjectileContactCells(art.Id) ?? 1) { Count = count, AreaRadius = radius };
        int RadiusStat(uint stat) => Get(stat) + monster.Effects[stat];
        var (min, max) = MoltenStrikeGeometry.DistanceBounds(SkillArea.RadiusPercent(RadiusStat, spell: false),
            RadiusStat(Stat.ProjectileSpeedPlusPct), RadiusStat(Stat.ChainingRangePlusPct));
        var forward = (ProjectileSession.Vector(target) - ProjectileSession.Vector(monster.Walk.Position(now))).Unit;
        if (forward.Length == 0) forward = new(1, 0);
        double clip = (catalog.Clips(metadata)?.Flight?.Ms ?? 633) / 1000d;
        int animation = MoltenStrikeGeometry.EffectiveAnimationSpeedPct(Get(Stat.MoltenStrikeProjectileAnimationSpeedPlusPct), count);
        var area = player.Area;
        int seed = AreaRng(player).Next();
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && monster.CanFight(peer)).ToArray();
        var at = ((int)Math.Round(origin.X), (int)Math.Round(origin.Y));
        var ballAttack = IsMercenaryMoltenStrike(effect)
            ? attack with { Damage = attack.Damage.Scale(DamageFactor(Get(Stat.ActiveSkillHitAilmentDamageWithProjectilePlusPctFinal))) }
            : attack;
        ReleaseMercenaryProjectiles(player, peers, id, monster, ballAttack, projectile, null, at, forward, sequence, use =>
        {
            var random = new Random(seed);
            var targets = new ProjectileVector[use.Profile.Count];
            var speeds = new double[use.Profile.Count];
            for (int i = 0; i < targets.Length; i++)
                (targets[i], speeds[i]) = MoltenStrikeGeometry.SampleBall(origin, forward, min, max, clip, animation, random);
            System.Diagnostics.Debug.Assert(targets.All(target => (target - origin).Length >= min - 1e-6));
            return use with
            {
                Origin = origin, Aim = targets[0], ProjectileTargets = targets, ProjectileSpeeds = speeds,
                Profile = use.Profile with { GroundChains = chains, GroundBounceKeepsRange = chains > 0 },
            };
        });
    }

    /// <summary>Resolves Molten Strike's melee contact delay against the skill clip or the class ACT's defaultAttack pool
    /// (never clamped by EarlyAllowance or shifted earlier than the client's late pair view).</summary>
    public static double MoltenStrikeContactDelay(Player player, int effect, double attackSeconds, ushort sequence,
        out string? clip, out double fraction, out double earliestSeconds)
    {
        string ao = PlayerAnimatedObject(player);
        var weapon = AnimationWeaponProfileFor(player);
        double latestLimit = Math.Max(0, attackSeconds - AttackTiming.LandMargin);
        if (SkillsFor(player).EffectId(effect) is { } effectId
            && Animations.SkillAttackContact(ao, weapon, SkillClipName(effectId)) is { } found)
        {
            double delay = AttackTiming.ContactDelay(attackSeconds, found.Contact, 0, early: false);
            (clip, fraction, earliestSeconds) = (found.Name, found.Contact, delay);
            return delay;
        }
        if (Animations.DefaultAttackContactBounds(ao, weapon, sequence, attackSeconds) is { } bounds)
        {
            double delay = Math.Clamp(bounds.LatestSeconds, 0, latestLimit);
            earliestSeconds = Math.Clamp(bounds.EarliestSeconds, 0, delay);
            clip = bounds.Animation;
            fraction = attackSeconds > 0 ? delay / attackSeconds : 0;
            return delay;
        }
        clip = null;
        fraction = Animations.AttackContact(ao, weapon);
        double fallback = AttackTiming.ContactDelay(attackSeconds, fraction, 0, early: false);
        earliestSeconds = fallback;
        return fallback;
    }

    public static Task ScheduleMoltenStrike(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId = 0, ushort sequence = 0,
        int? actionToken = null, CooldownUseTicket? cooldownUse = null, SkillCriticalRoll? criticalRoll = null,
        double? swingAt = null, bool cryExerted = false, int ancestralTargets = 0, int? rallyingDamage = null) =>
        ScheduleMoltenStrike(player, skillId, gem, from, to, recoveryGeneration, targetId, sequence, actionToken,
            cooldownUse, criticalRoll, swingAt, cryExerted, ancestralTargets, rallyingDamage, traumaUse: null);

    internal static Task ScheduleMoltenStrike(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId, ushort sequence,
        int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll? criticalRoll,
        double? swingAt, bool cryExerted, int ancestralTargets, int? rallyingDamage, TraumaUse? traumaUse)
    {
        var hitPlan = SkillHitPlan.ForSkill(SkillsFor(player), gem.Effect, gem.Level, gem.Quality);
        if (!hitPlan.CanHit) return Task.CompletedTask;
        var source = SupportedSkill(player, skillId);
        var initialStats = source.Stats;
        int InitialStat(uint k) => initialStats.GetValueOrDefault(k);
        if (InitialStat(Stat.BaseDealNoDamage) != 0) return Task.CompletedTask;

        var ruthless = CaptureRuthlessUse(player, skillId, InitialStat);
        int meleeRepeats = MeleeAttackRepeats(player, skillId);
        double attackSeconds = SupportedAttackSeconds(player, skillId, sequence);
        double repeatInterval = meleeRepeats > 0 ? attackSeconds : 0;
        double acceptedAt = swingAt ?? AreaTime(player);
        var repeatTargets = CaptureMeleeRepeatTargets(player, skillId, source, meleeRepeats, sequence, targetId, to);
        var roll = criticalRoll ?? CaptureSkillCriticalRoll(player, skillId);
        bool hasFifthMechanic = InitialStat(Stat.MoltenStrikeEvery5thAttackFireXAdditionalProjectiles) > 0
            || InitialStat(Stat.MoltenStrikeEvery5thAttackProjectilesDamagePlusPctFinal) != 0;
        bool fifthAttack = false;
        ushort armFifthBuff = 0;
        if (hasFifthMechanic)
        {
            if (!player.MoltenStrikeFifthBuffs.TryGetValue(skillId, out ushort buffId) || buffId == 0)
            {
                player.MoltenStrikeFifthBuffs[skillId] = buffId = 1;
                armFifthBuff = buffId;
            }
            int next = player.MoltenStrikeAttackCounts.GetValueOrDefault(skillId) + 1;
            if (next >= 5)
            {
                fifthAttack = true;
                player.MoltenStrikeAttackCounts[skillId] = 0;
            }
            else
            {
                player.MoltenStrikeAttackCounts[skillId] = next;
            }
        }
        var jobs = new List<Task>();
        for (int repeat = 0; repeat <= meleeRepeats; repeat++)
            jobs.Add(ExecuteMoltenStrikeSwing(player, skillId, gem, from, to,
                recoveryGeneration, targetId, sequence, actionToken, cooldownUse, roll, acceptedAt,
                repeat, meleeRepeats, attackSeconds, repeat * repeatInterval, ruthless,
                fifthAttack, repeat == 0 ? armFifthBuff : (ushort)0, cryExerted, ancestralTargets, rallyingDamage, traumaUse, repeatTargets));
        return Task.WhenAll(jobs);
    }

    public static Task ExecuteMoltenStrikeSwing(Player player, ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId, ushort sequence,
        int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll criticalRoll, double? swingAt,
        int repeat, int totalRepeats, double attackSeconds, double repeatDelay, double ruthless,
        bool fifthAttack = false, ushort armFifthBuff = 0, bool cryExerted = false, int ancestralTargets = 0, int? rallyingDamage = null) =>
        ExecuteMoltenStrikeSwing(player, skillId, gem, from, to, recoveryGeneration, targetId, sequence, actionToken,
            cooldownUse, criticalRoll, swingAt, repeat, totalRepeats, attackSeconds, repeatDelay, new(ruthless, 1, 0),
            fifthAttack, armFifthBuff, cryExerted, ancestralTargets, rallyingDamage, traumaUse: null);

    static async Task ExecuteMoltenStrikeSwing(Player player, ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) to, int recoveryGeneration, uint targetId, ushort sequence,
        int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll criticalRoll, double? swingAt,
        int repeat, int totalRepeats, double attackSeconds, double repeatDelay, RuthlessUse ruthless,
        bool fifthAttack, ushort armFifthBuff, bool cryExerted, int ancestralTargets, int? rallyingDamage, TraumaUse? traumaUse,
        MeleeRepeatTargets? repeatTargets = null)
    {
        var paidVaal = SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null ? null : player.VaalUse;
        bool Current() => PlayerStateAllowsAction(player)
            && player.ActionInterruptionGeneration == recoveryGeneration
            && (SkillsFor(player).VaalBudget(gem.Effect, gem.Level) is null
                || paidVaal is not null && VaalAdmissionCurrent(player, paidVaal));
        if (!Current()) return;

        var startStats = SupportedSkill(player, skillId).Stats;
        bool cannotCancel = Stat.CannotCancelSkillBeforeContactPoint is var cancelKey
            && startStats.GetValueOrDefault(cancelKey) != 0;
        bool vaalBehaviour = SkillsFor(player).BehaviourVariation(gem.Effect) == 2;

        double delay;
        double earliestContact;
        string? contactClip;
        double contactFraction;
        delay = MoltenStrikeContactDelay(player, gem.Effect, attackSeconds, sequence,
            out contactClip, out contactFraction, out earliestContact);
        double swung = swingAt ?? AreaTime(player);
        // From here on the swing has connected for the client: a later use (accepted from 1 - EarlyAllowance of the
        // attack time, AttackReady) or a queued Move no longer takes it back, as AreaSkillHit's holdsItsSwing and Lightning
        // Strike keep theirs. A later Multistrike swing still belongs to the original action and is cancelled with it.
        double keptFrom = Math.Min(earliestContact,
            Math.Max(0, attackSeconds * (1 - AttackTiming.EarlyAllowance) - AttackTiming.LandMargin));
        double earliestAt = swung + keptFrom;

        int action = actionToken ?? cooldownUse?.ActionToken ?? player.ActionCount;
        bool Replaced()
        {
            if (cooldownUse?.Instant == true || player.ActionCount == action) return false;
            if (repeat > 0) return true;
            if (cannotCancel) return false;
            if (AreaTime(player) >= earliestAt && PlayerStateAllowsAction(player)) return false;
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: the swing was replaced by action "
                + $"{player.ActionCount} before its hit (action {action}), no hit lands");
            return true;
        }
        if (Replaced()) return;

        if (repeat > 0 && repeatTargets is not null)
        {
            await WaitForMeleeRepeat(player, swung + repeatDelay);
            if (Replaced() || !Current()) return;
        }
        List<uint> spirit = [];
        ((int X, int Y) Player, (int X, int Y) Centre)? echo = null;
        byte[]? memoryBuff = null;
        using (ProjectileMutation(player))
        {
            if (repeat > 0 && repeatTargets is not null)
            {
                double now = ProjectileWorldTime(player);
                from = player.Walk.Position(now);
                (targetId, to) = repeatTargets.Select(repeat, now);
            }
            (spirit, echo, memoryBuff) = StrikeExtrasLocked(player, skillId, gem.Effect, startStats, from, to,
                sequence, targetId, ProjectileWorldTime(player), exertedTargets: ancestralTargets);
        }
        if (memoryBuff is not null && repeat == 0)
            await SendWorldRecord(player, player.Id, memoryBuff,
                $"0x01c1 player buff skill_location_memory for skill 0x{skillId:x4}");
        if (armFifthBuff != 0)
            player.Area.Buffs.Set(player.Id, new(MoltenStrikeFifthAttackBuffRow, player.Id, skillId,
                ActiveSkill: SkillsFor(player).ActionHash(gem.Effect) is ushort hash ? (skillId, hash) : null, Stacks: 1, Tag: skillId));

        double remaining = swung + delay + repeatDelay - AreaTime(player);
        if (remaining > 0)
            await AreaDelay(player, remaining);
        await WhilePaused(player);
        if (Replaced() || player.Closed || !Current()) return;

        double repeatMore = (repeat > 0 ? MeleeRepeatDamageMore(player, skillId, repeat) : 1) * (paidVaal?.PactDamageMore ?? 1);
        var results = new List<(uint Id, SpawnedMonster Monster, MonsterHit Hit, int Damage, bool Critical, string? Resistance,
            List<byte[]>? Ignited, string IgniteLog, List<byte[]>? Bled, string BleedLog, StunHit Stun)>();
        var deaths = new List<(uint Id, SpawnedMonster M)>();
        var reflected = new List<MonsterElementalAilments.Effect>();
        Dictionary<uint, int>? playerStats = null;
        int emitted = 0;
        int hitTargets = 0;
        int totalTargets = 0;

        using (ProjectileMutation(player))
        {
            if (!Current() || Replaced() || player.Closed || player.LeavingArea || player.RageRetired || player.PlayerLife == 0 || player.Paused)
                return;
            double now = ProjectileWorldTime(player);
            var playerAt = player.Walk.Position(now);
            // A dual-wielded use's hand (AttackHands): its reach, hit, chance and local modifiers.
            var hand = AttackHandFor(player, skillId, sequence);
            var weapon = HandWeapon(player, hand);
            var weaponContactSource = SkeletonWeaponContactSource(player, hand, weapon.LocalSources);
            var supported = SupportedSkill(player, skillId);
            var skillStats = supported.Stats;
            int Stat(uint k) => skillStats.GetValueOrDefault(k);
            if (Stat(global::Stat.BaseDealNoDamage) != 0) return;

            static bool CanStrike(SpawnedMonster m) =>
                m.Hostile && !m.Dead && m.Life > 0 && m.OwnerId is null && MonsterFlight.IsMeleeReachable(m);
            var targets = new List<(uint Id, SpawnedMonster Monster, bool IsStrikeTarget)>();
            var struck = new HashSet<uint>();
            uint? primaryId = targetId != 0
                ? targetId
                : repeat > 0 && repeatTargets is not null ? null : MoltenStrikeGeometry.SelectGroundStrikeTarget(
                    player.Area.Monsters.Where(e => CanStrike(e.Value))
                        .Select(e => (e.Key, e.Value.Walk.Position(now), LivingCollision.Size(e.Value))),
                    playerAt, to, weapon.Range);
            if (primaryId is uint pid && player.Area.Monsters.TryGetValue(pid, out var pm)
                && CanStrike(pm)
                && Dist(playerAt, pm.Walk.Position(now)) <= weapon.Range + Math.Max(0, LivingCollision.Size(pm)) + 2
                && struck.Add(pid))
                targets.Add((pid, pm, true));
            foreach (uint sid in spirit)
                if (player.Area.Monsters.TryGetValue(sid, out var sm) && CanStrike(sm) && struck.Add(sid))
                    targets.Add((sid, sm, true));
            if (echo?.Centre is { } echoAt
                && MoltenStrikeGeometry.SelectGroundStrikeTarget(
                    player.Area.Monsters.Where(e => CanStrike(e.Value) && !struck.Contains(e.Key))
                        .Select(e => (e.Key, e.Value.Walk.Position(now), LivingCollision.Size(e.Value))),
                    echoAt, echoAt, weapon.Range) is uint eid
                && player.Area.Monsters.TryGetValue(eid, out var em) && struck.Add(eid))
                targets.Add((eid, em, true));

            var splashMore = new Dictionary<uint, double>();
            var merged = SkillAreaStats(player, SupportedSkill(player, skillId).Stats, gem.Effect);
            int SplashStat(uint k) => merged.GetValueOrDefault(k);
            if (targets.Count > 0 && MeleeSplash.Settings(SplashStat) is { } splash)
                foreach (var (_, strikeMonster, _) in targets.ToArray())
                {
                    var splashAt = strikeMonster.Walk.Position(now);
                    foreach (var (sid, sm) in player.Area.Monsters)
                        if (CanStrike(sm) && !sm.WorldHidden
                            && Dist(sm.Walk.Position(now), splashAt) <= splash.Radius && struck.Add(sid))
                        {
                            targets.Add((sid, sm, false));
                            splashMore[sid] = splash.More;
                        }
                }

            totalTargets = targets.Count;
            ruthless = ruthless.Release();
            if (targets.Count == 0 && !vaalBehaviour)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: melee swing whiffed at ({to.X}, {to.Y}), no projectiles emitted (t={AreaTime(player):0.000})");
                return;
            }

            playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
            var goreShockwave = GoreShockwaveForHit(player, playerStats);
            var attackSource = HandWeapon(player, hand);
            var weaponTriggers = CaptureWeaponHitTriggers(player, skillId, hand, attackSource,
                hand == AttackHand.Both ? OffhandWeaponFor(player) : null);
            var local = attackSource.LocalSources;
            bool offHand = hand == AttackHand.Off;
            var ailmentStats = WithWeaponHandDebuffStats(skillStats, playerStats, local, offHand,
                otherWeapon: hand == AttackHand.Both ? OffhandWeaponFor(player)?.LocalSources : null,
                weaponClass: attackSource.ItemClass);
            var blind = WithWeaponHandBlind(
                BlindHitInput.Capture(playerStats, skillStats, local)
                    .WithWeapon(hand == AttackHand.Both ? OffhandWeaponFor(player)?.LocalSources : null),
                playerStats, skillStats, offHand || hand == AttackHand.Both && OffhandWeaponFor(player) is not null);
            bool allDamageChills = MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats, spell: false, attackSource);
            var swingWeapon = OffHandSwing(player, hand);
            var pen = Penetration.Of(playerStats, Stats, attack: true, skillStats, local);
            var mods = HitResistMods(playerStats, skillStats, local);
            var warcryTriggers = MeleeWarcryTriggersFor(criticalRoll);
            int otherWarcries = (ancestralTargets > 0 ? 1 : 0) + (warcryTriggers?.Count ?? 0);
            int totalExertWarcries = (cryExerted ? 1 : 0) + otherWarcries + (rallyingDamage.HasValue ? 1 : 0);
            long exertedIncreased = ExertedAttackIncreasedDamage(playerStats, skillStats, totalExertWarcries,
                ancestralExerted: ancestralTargets > 0);
            var mainInputs = SupportedHitInputsFor(player, skillId, weapon: swingWeapon);
            var offInputs = hand == AttackHand.Both ? SupportedHitInputsFor(player, skillId, weapon: OffhandWeaponFor(player)) : null;
            bool hasRandomElement = (mainInputs?.Conversion.HasRandomElementGain ?? false)
                || (offInputs?.Conversion.HasRandomElementGain ?? false);
            DamagePacket MeleeHit(DamageRange addedPhysical, SupportedHitInputs? resolvedMain = null, SupportedHitInputs? resolvedOff = null, DamageRange addedFire = default)
            {
                var hit = SupportedSwingHit(player, skillId, hand, w =>
                {
                    var inputs = w is not null && offInputs is not null
                        ? (resolvedOff ?? offInputs)
                        : (resolvedMain ?? mainInputs) ?? SupportedHitInputsFor(player, skillId, weapon: w);
                    if (inputs is not null && !addedFire.IsZero)
                        inputs = inputs with { Raw = inputs.Raw.Add(DamageType.Fire, addedFire.Scale(inputs.AddedDamageEffectiveness)) };
                    return inputs is not null
                        ? SupportedHitFrom(inputs, suppress: true, addedPhysical, additionalIncreased: exertedIncreased)
                        : SupportedHitFor(player, skillId, suppress: true, weapon: w);
                });
                return ruthless.HitMore == 1 ? hit : hit.Scale(ruthless.HitMore);
            }
            var meleeHit = hasRandomElement ? DamagePacket.Empty : MeleeHit(default);
            int criticalMultiplierBase = SupportedCriticalMultiplier(player, skillId, swingWeapon, hand: hand);
            var accuracy = SupportedAccuracy(player, skillId, hand, ExertedAttackAccuracyIncrease(totalExertWarcries, playerStats, skillStats));
            var leech = Game.WithExertedAttackLeech(
                MasteryMechanics.WithClawHandGain(HitLeechSources(playerStats, true, skillStats, local, melee: true),
                    playerStats, attackSource, offHand),
                totalExertWarcries, playerStats, skillStats, ambush: criticalRoll.AmbushExerted);
            var impale = WeaponImpaleRules(playerStats, Stats, true, skillStats, attackSource, melee: true);
            var criticalImpale = WeaponImpaleRules(playerStats, Stats, true, skillStats, attackSource, critical: true, melee: true);
            var ignite = SupportedIgnite(player, skillId, spell: false, playerStats, swingWeapon, exertedIncreased);
            var bleed = SupportedBleed(player, skillId, spell: false, playerStats, swingWeapon, melee: true, exertedIncreased);
            var poison = SupportedPoison(player, skillId, spell: false, playerStats, swingWeapon, exertedIncreased);
            double ailmentMore = ruthless.AilmentMore * repeatMore * ExertedAttackMore(skillStats, cryExerted, otherWarcries, rallyingDamage,
                playerStats, ambush: criticalRoll.AmbushExerted);
            ignite = RepeatAilment(ignite, ailmentMore);
            bleed = RepeatAilment(bleed, ailmentMore);
            poison = RepeatAilment(poison, ailmentMore);
            var attackAilmentGains = AttackAilmentGains.Capture(playerStats, attack: true);
            var criticalTrigger = CaptureCriticalTriggerSource(player, skillId);
            var meleeKillTrigger = CaptureMeleeKillTriggerSource(player, skillId);
            bool fortificationGranted = false;
            bool rageGranted = false;
            var hitOrigins = new List<ProjectileVector>();

            foreach (var (id, m, isStrikeTarget) in targets)
            {
                if (!CanStrike(m) || !player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(current, m))
                    continue;
                var effectiveAccuracy = AccuracyAgainst(player, id, now, accuracy);
                int hitChance = AttackHitChanceAt(player, id, m, now, effectiveAccuracy, playerStats);
                if (!effectiveAccuracy.CannotBeEvaded && !m.AttackEvasion.Hits(hitChance, now, player.AttackAccuracyRandom))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name} on 0x{id:x} ({m.Label}) evaded ({hitChance}% chance to hit)");
                    continue;
                }
                int blockedPct = -1;
                if (MonsterBlocksPlayerHit(player, m, AreaRng(player), spell: false, now, skillStats, attacker: playerStats,
                    weapon: attackSource))
                {
                    Console.WriteLine($"[gateway] {player.Connection.Remote} {gem.Name} on 0x{id:x} ({m.Label}) blocked");
                    blockedPct = MonsterBlockedDamagePct(m);
                    if (blockedPct == 0) continue;
                }
                var addedPhysical = PoachersAddedPhysical(m, now);
                var resolvedMain = hasRandomElement && mainInputs is not null
                    ? ResolveRandomElementInputs(mainInputs, AreaRng(player)) : null;
                var resolvedOff = hasRandomElement && offInputs is not null
                    ? ResolveRandomElementInputs(offInputs, AreaRng(player)) : null;
                var addedFire = ImmolateAddedFire(player, skillStats, m, now);
                var contactHit = WithMeleeProximityLocked(player, playerStats, skillStats, m,
                    !hasRandomElement && addedPhysical.IsZero && addedFire.IsZero ? meleeHit : MeleeHit(addedPhysical, resolvedMain, resolvedOff, addedFire), now);
                if (EnemyOnLowLife(m))
                    contactHit = contactHit.Scale(GladiatorLowLifeAxeHitFactor(key => playerStats.GetValueOrDefault(key)));
                var hitRolls = HitRollsFor(playerStats);
                var damageRoll = WithExertedAttackRollModifiers(
                    hitRolls.WithoutDamageScaling().ForSkill(Stat, spell: false, finalRepeat: repeat == totalRepeats,
                        intelligence: player.Pools.Intelligence, elementalSkill: IsElementalSkill(player, gem.Effect)),
                    cryExerted, totalExertWarcries, playerStats, skillStats).ForWeapon(local).Against(m, now);
                damageRoll = WithAilmentDoubleDamage(damageRoll, player.Id, m, now, playerStats);
                long criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, skillStats);
                var rolled = WithConditionalSupportDamageLocked(player, skillStats, attack: true, m,
                    GameEvents.WithOutgoingDamage(player, playerStats, m,
                        damageRoll.RollBeforeCritical(contactHit, AreaRng(player), criticalDoubleDamage, out var lightningLuck)), now, immolateResolved: true,
                    controlledBlaze: ignite.ControlledBlaze);
                var hallowingFlame = AddHallowingFlameDamageLocked(player, m, ref rolled, now);
                rolled = WithExertedAttackDamage(rolled, skillStats, cryExerted, otherWarcries, rallyingDamage,
                    playerStats, ambush: criticalRoll.AmbushExerted);
                int exertedBaseCrit = ActorScale.Saturate((long)ExertedAttackBonusCritPermyriad(totalExertWarcries, playerStats, skillStats)
                    + criticalRoll.AmbushBaseCrit);
                int? moltenOffCrit = hand != AttackHand.Main && EquippedOffhandWeaponFor(player) is not null
                    ? HandWeaponCritical(player, AttackHand.Off, playerStats) : null;
                int? moltenSwingCrit = SwingWeaponCritical(player, hand, playerStats);
                int criticalChance = CriticalChanceOn(player, id,
                    SupportedCriticalChance(player, skillId, hand, moltenOffCrit, extraIncrease: 0, extraBaseCrit: exertedBaseCrit),
                    SupportedCriticalChanceVsBlinded(player, skillId, release: false, moltenSwingCrit, extraIncrease: 0, extraBaseCrit: exertedBaseCrit),
                    SupportedCriticalChanceVsGround(player, skillId, release: false, moltenSwingCrit, extraIncrease: 0, extraBaseCrit: exertedBaseCrit));
                bool critical = CanCritTarget(m, playerStats, now)
                    && RollCriticalStrike(player, criticalChance, skillStats, attack: true, skillRoll: criticalRoll, playerStats: playerStats)
                    && EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
                rolled = damageRoll.CompleteCriticalMultiplier(rolled, AreaRng(player), critical, criticalDoubleDamage, lightningLuck);
                int sourceMultiplier = CriticalMultiplierWithWeapon(
                    ActorScale.Saturate((long)criticalMultiplierBase + criticalRoll.AmbushCritMultiplier), m, local);
                int multiplier = CriticalMultiplierOn(m, sourceMultiplier, now, playerStats, skillStats, player, local);
                var resonance = WithResonanceHitLocked(player, skillStats, rolled, mods, pen, now,
                    out double unholyMultiplier, out double elementalMultiplier);
                rolled = HitRollModifiers.ApplyStrikeDamage(resonance.Packet, critical, playerStats);
                int witheredElemental = WitheredElementalHitTaken(m, player.Id, now, playerStats);
                var (damage, resistance, mitigated, takenRules) = ResolveMonsterHit(m, rolled, critical, attack: true, now,
                    resonance.Mods, PenetrationAgainst(player, id, now, resonance.Penetration),
                    damageRoll.InvertsResistance(AreaRng(player)), AreaRng(player), additionalElementalTakenPct: witheredElemental);
                var taken = MonsterTakenComponents(m, mitigated, spell: false, now, takenRules);
                if (critical) damage = DamageModel.CriticalDamage(damage, multiplier);
                double more = repeatMore * splashMore.GetValueOrDefault(id, 1);
                if (more != 1) damage = (int)Math.Floor(damage * Math.Max(0, more));
                int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: false, now, damage, takenRules);
                if (blockedPct > 0)
                {
                    ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now,
                        cannotKill: Cull.Of(playerStats, skillStats, critical, spell: false).WithWeapon(local).PreventsKill(m, now),
                        skillStats: skillStats, meleeKill: true,
                        onAccepted: hallowingFlame is null ? null
                            : () => ConsumeHallowingFlameLocked(player, m, hallowingFlame, now));
                    continue;
                }
                double arctic = MonsterArcticArmourFactor(m, ProjectileWorldTime(player));
                LeechOnHitTargetLocked(player, m, MonsterArcticPacket(taken, arctic),
                    MonsterArcticInt(damage, arctic), leech, id, critical);
                int directDamage = damage;
                var impaleResult = WithImpaleHitLocked(player, m, damage, rolled, critical,
                    sourceMultiplier + ImpaleCriticalBonus(m, playerStats, skillStats, now, player),
                    critical ? criticalImpale : impale, more);
                damage = impaleResult.Damage;
                ulong impaleToken = impaleResult.Applied ? m.Impale.LastStoredToken : 0;
                var stun = OwnerStun(player, gem.Effect, m, MonsterArcticInt(damage, arctic), mitigated, melee: true, spell: false, critical, playerStats, skillStats,
                    localStunReduction: local?.GetValueOrDefault(global::Stat.LocalStunThresholdReductionPlusPct) ?? 0,
                    weaponClass: (swingWeapon ?? WeaponFor(player)).ItemClass ?? "");
                {
                    var priorStun = stun.OnStunDuration;
                    bool twoHandedMeleeStun = m.Hostile && IsTwoHandMeleeClass(weapon.ItemClass);
                    stun = stun with
                    {
                        OnStunDuration = seconds =>
                        {
                            priorStun?.Invoke(seconds);
                            player.RecentEvents.Record(StatConditions.StunnedEnemy, now);
                            if (twoHandedMeleeStun) player.RecentEvents.Record(StatConditions.StunnedWithTwoHandedMeleeWeapon, now);
                        }
                    };
                }
                if (ruthless.BaseStunSeconds > 0) stun = stun with { BaseSeconds = ruthless.BaseStunSeconds };
                var mAt = m.Walk.Position(now);
                var rampageSource = RampageOnMeleeHitLocked(player, m, melee: true, playerStats);
                bool pyreTarget = skillStats.GetValueOrDefault(PyreTriggerChance) > 0 && m.Ignites.IgnitedAt(now);
                bool targetFrozen = m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0;
                uint lifeBefore = m.Life;
                uint shieldBefore = MonsterEnergyShieldOf(m).Current;
                var cull = StunCullsLocked(ref stun, Cull.Of(playerStats, skillStats, critical, spell: false).WithWeapon(local).WithHand(playerStats, hand),
                    m, playerStats, skillStats, now, AreaRng(player));
                var applied = ApplyMonsterHitCoreLocked(player, m, damage, rampageSource, playerStats, allyAt: null,
                    cull: cull, cullPlayer: null,
                    chaosDamage: chaosDamage, critical: critical, onAccepted: hallowingFlame is null ? null : () => ConsumeHallowingFlameLocked(player, m, hallowingFlame, now),
                    breakdown: taken, impaleBonus: damage - directDamage);
                if (applied is not { } hit) continue;
                IntimidateOnRuthlessHitLocked(m, ruthless.HitMore, playerStats, now);
                if (hit.Life < lifeBefore || MonsterEnergyShieldOf(m).Current < shieldBefore)
                    RecordResonanceHitLocked(player, m, skillStats, rolled, now);
                if (weapon.ItemClass is not null)
                {
                    ClawStealChargeOnHitLocked(player, weapon.ItemClass, weapon.LocalSources, playerStats, m, now);
                    RecordWeaponContactLocked(player, now, weaponContactSource, critical);
                    if (m.Hostile)
                        RecordWeaponHitEventsLocked(player, now, hand, weapon.ItemClass, weapon.LocalSources, critical);
                }
                if (weaponTriggers is not null) ReleaseWeaponHitTriggers(player, weaponTriggers, m, now, critical);
                TriggerGloveEnchantsOnHitLocked(player, m, attack: true, critical, now);
                TriggerItemElementalOnHitLocked(player, m, attack: true, critical, now, targetFrozen, melee: true);
                if (critical) ItemMinionsOnWeaponCriticalLocked(player, weaponContactSource, m, now);
                if (hit.Life == 0)
                {
                    UnholyMightOnMeleeKill(player, m, playerStats);
                    RecordTinctureKill(m, TinctureKillBonusFor(player, playerStats, hand));
                }
                if (player.TinctureEffects.AnyEffective)
                    TinctureOnWeaponHitLocked(player, playerStats, m, lifeBefore, now, AreaRng(player));
                // Cruelty, as AreaSkillHit's hit grants it: this pipeline is a copy of that one.
                CrueltyOnHitLocked(player, skillId, MonsterArcticInt(damage, arctic), lifeBefore, m.MaxLife, skillStats, now);

                GainValourFromMeleeLocked(player, m, hit.Life == 0, now, playerStats);
                if (isStrikeTarget) hitOrigins.Add(ProjectileSession.Vector(mAt));
                ReleaseCriticalTrigger(player, ProjectilesFor(player), criticalTrigger, critical, m.Hostile, mAt, now);
                if (hit.Life == 0) ReleaseMeleeKillTrigger(player, ProjectilesFor(player),
                    meleeKillTrigger, true, m.Hostile, mAt, now);
                player.RecentEvents.RecordCriticalOutcome(now, critical, attack: true);
                if (ElementalOverloadCritLocked(player, skillId, null, playerStats, critical) is { } eoBuff)
                    ProjectilesFor(player).Packet(eoBuff, $"elemental overload on skill 0x{skillId:x4}");
                KillLootSupport.Read(skillStats).Record(m);
                SoulEaterHit(player, m);
                if (hit.Life == 0)
                {
                    DevourOnKill(player, m, skillStats);
                    CaptureAttackKillEffectsLocked(m, playerStats);
                }
                var targetPoison = unholyMultiplier != 1 && (poison.Max > 0 || poison.CriticalMax > 0)
                    ? poison.ScaleDamage(unholyMultiplier) : poison;
                AilmentsOnHitLocked(player, id, m, mitigated, spell: false, critical, multiplier, playerStats, ailmentStats, now,
                    AreaRng(player), sourceEffect: gem.Effect, reflected: reflected, poison: targetPoison, sourceSkill: skillId,
                    blind: blind,
                    attackGains: attackAilmentGains,
                    projectileDamage: false, projectileFreezeChance: 0, meleeStrike: true,
                    weaponWitherChance: local?.GetValueOrDefault(global::Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                    weaponAllDamageChills: allDamageChills, hallowHandledByMelee: true);
                MasteryMechanics.OnHitChargeBuffsLocked(player, playerStats, skillStats, m, spell: false, attack: true, now, AreaRng(player));
                if (critical) TryDeathmarkedLocked(player, m, now, playerStats);
                List<byte[]>? ignited = null, bled = null;
                string igniteLog = "", bleedLog = "";
                var hitIgnite = hasRandomElement && resolvedMain is not null
                    ? RepeatAilment(SupportedIgnite(player, skillId, spell: false, playerStats, swingWeapon, exertedIncreased,
                        capturedInputs: resolvedMain), ailmentMore)
                    : ignite;
                double igniteResonance = elementalMultiplier * unholyMultiplier;
                if (igniteResonance != 1 && (hitIgnite.Max > 0 || hitIgnite.CriticalMax > 0))
                    hitIgnite = hitIgnite.ScaleDamage(igniteResonance);
                if (InfernalIgniteMore(warcryTriggers, playerStats) is var igniteMore && igniteMore != 1)
                    hitIgnite = RepeatAilment(hitIgnite, igniteMore);
                hitIgnite = StunningMeleeIgnite(hitIgnite, stun);
                int ignitedBleedChance = IgnitedBleedChance(m, now, swingWeapon?.LocalSources);
                if (hitIgnite.CanIgnite(rolled) && IgniteOnHitLocked(player, id, m, hitIgnite, critical, now, attackGains: attackAilmentGains) is { } ignitePackets)
                    (ignited, igniteLog) = (ignitePackets, IgnitedLog(id, m, critical, now));
                bool physicalHit = rolled[DamageType.Physical].Max > 0;
                var targetBleed = unholyMultiplier != 1 && (bleed.Max > 0 || bleed.CriticalMax > 0)
                    ? bleed.ScaleDamage(unholyMultiplier) : bleed;
                if (!m.Ailments.Shattered && (physicalHit || CanAggravateBleed(targetBleed, m, now)
                        || totalExertWarcries > 0 && MasteryMechanics.ExertedAggravateChance(playerStats, skillStats) > 0)
                    && BleedOnHitLocked(player, id, m, targetBleed, critical, now, BleedReflected(playerStats), playerOwned: true,
                        playerStats: playerStats, skillStats: skillStats, physicalHit: physicalHit, attackHit: true,
                        exerted: totalExertWarcries > 0, impaleToken: impaleToken, ignitedBleedChance: ignitedBleedChance) is { } cut)
                    (bled, bleedLog) = (cut, BleedingLog(id, m, critical, now));
                if (hit.StageStarts)
                {
                    CommitBossStage(player, id, m, now);
                    hit = hit with { StageStarts = false };
                }
                // As AreaSkillHit's: the stun carries the hit's Fortification damage, so "Melee Hits which Stun have X%
                // chance to Fortify" rolls for this skill too.
                var fortificationDamage = RawFortificationDamage(rolled, critical, multiplier);
                var fortifySkill = WithStrikeFortifySkillStat(playerStats, skillStats, strike: true);
                int overlordFortifyMs = ClusterNotableMechanics.OverlordFortifyMs(playerStats, weapon.ItemClass,
                    hand == AttackHand.Both ? OffhandWeaponFor(player)?.ItemClass : null);
                bool fortifiedThisHit = !fortificationGranted && (fortificationGranted = FortificationOnHitLocked(player, m,
                    fortificationDamage, melee: true, playerStats, fortifySkill, random: null, movement: false,
                    extraFortifyMs: overlordFortifyMs));
                if (fortifiedThisHit) AfterFortificationGainLocked(player, playerStats);
                stun = stun with { FortificationDamage = fortificationDamage, Fortified = fortifiedThisHit };
                if (!rageGranted)
                    rageGranted = RageOnHitWithWeaponLocked(player, attack: true, melee: true, critical,
                        weapon.ItemClass, skillStats, playerStats: playerStats, target: m);
                CombatRushOnHit(player, skillStats, now, playerStats);
                HallowOnMeleeHit(player, m, ailmentStats, now, playerStats);
                ExcommunicateOnMeleeHit(player, m, skillStats, now, playerStats);
                if (isStrikeTarget)
                {
                    BeheadOnStrikeLocked(player, m, skillStats, hit.Life == 0, weapon.ItemClass is not null && weapon.Melee);
                    if (criticalRoll.CorruptingCryExerts is not null)
                        ApplyCorruptingCryExertionLocked(player, criticalRoll, id, m, now);
                    if (warcryTriggers is not null) ExertedMeleeHitLocked(player, warcryTriggers, m.Walk.Position(now), now);
                }
                if (skillStats.GetValueOrDefault(global::Stat.SupportBluntChanceToTriggerShockwaveOnHitPct) > 0)
                    TriggerShockwaveLocked(player, skillId, supported, hand, weapon,
                        SwingWeaponCritical(player, hand), m.Walk.Position(now), now, id);
                if (pyreTarget)
                    TriggerPyreLocked(player, skillId, supported, hand, weapon, SwingWeaponCritical(player, hand), mAt, now);
                if (goreShockwave is { } gore)
                    TriggerGoreShockwaveLocked(player, gore, m.Walk.Position(now), now);
                ApplyMonsterReflectToPlayerLocked(player, id, m, MonsterArcticPacket(taken, arctic),
                    MonsterArcticInt(directDamage, arctic), critical, now, playerStats, skillStats);
                if (m.Hostile && !m.Invulnerable) ReflectAttackSelfHitLocked(player, playerStats, now, skillStats, critical, monster: m);
                results.Add((id, m, hit, damage, critical, resistance, ignited, igniteLog, bled, bleedLog, stun));
            }

            hitTargets = hitOrigins.Count;
            if (hitOrigins.Count == 0 && vaalBehaviour)
                hitOrigins.Add(MoltenStrikeGeometry.SwingOrigin(playerAt, to, weapon.Range));
            if (hitOrigins.Count > 0)
            {
                var session = ProjectilesFor(player);
                emitted = EmitMoltenStrikeBallsLocked(player, session, skillId, gem, playerAt, to, criticalRoll,
                    sequence, (uint)(totalRepeats - repeat), delay, repeatMore, hitOrigins, AreaRng(player), fifthAttack, cryExerted: cryExerted,
                    otherWarcryExertions: ancestralTargets > 0 ? 1 : 0, rallyingDamage: rallyingDamage, ancestralExerted: ancestralTargets > 0);
            }
            if (results.Count > 0 && traumaUse is { Gained: false })
                TryGainTraumaLocked(player, ProjectilesFor(player), supported, traumaUse, now, "Trauma");
        }

        var supportedStats = SupportedSkill(player, skillId).Stats;
        List<Task>? critFlasks = null;
        bool unwinding = false;
        try
        {
            foreach (var r in results)
            {
                if (r.Critical) StartCritFlaskCharges(player, ref critFlasks);
                if (r.Critical) await MaybeCreateProfaneGround(player, r.Monster.Walk.Position(ProjectileWorldTime(player)));
                await NotifyMonsterHit(player, r.Id, r.Monster, r.Hit, r.Damage,
                    $"{gem.Name}{(r.Critical ? " (critical)" : "")}{(r.Resistance is null ? "" : $", {r.Resistance}")}",
                    melee: true, sequence: sequence, deaths: deaths, stun: r.Stun);
                await SendDotBuff(player, r.Ignited, r.IgniteLog);
                await SendDotBuff(player, r.Bled, r.BleedLog);
                ChargesOnHit(player, r.Monster, r.Critical, spell: false, gem.Effect, gem.Level, gem.Quality, primary: r.Id == results[0].Id,
                    skillStats: supportedStats);
            }
            if (reflected.Count > 0 && playerStats is not null)
                using (ProjectileMutation(player)) ReflectAilmentsLocked(player, reflected, ProjectileWorldTime(player), playerStats, AreaRng(player));
            foreach (var (deadId, dead) in deaths)
                await MonsterKilled(player, deadId, dead, byMinion: false, byHit: true, skillStats: supportedStats, meleeKill: true);
            string contactNote = contactClip is null ? "the attack1 fallback" : contactClip;
            Console.WriteLine($"[gateway] {player.Connection.Remote} skill 0x{skillId:x4} {gem.Name}: melee hit {hitTargets}/{totalTargets} monster(s), "
                + $"launched {emitted} molten projectile(s), contact {contactFraction:0.###} of the attack ({contactNote}) (t={AreaTime(player):0.000})");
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
    }

    /// <summary>Distributes and releases Molten Strike's balls across struck targets. Call in the area's frame.</summary>
    public static int EmitMoltenStrikeBallsLocked(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) playerAt, (int X, int Y) aim, SkillCriticalRoll criticalRoll, ushort sequence,
        uint repeatsLeft, double releaseDelay, double repeatMore, IReadOnlyList<ProjectileVector> hitOrigins,
        Random random, bool fifthAttack = false, bool cryExerted = false, int otherWarcryExertions = 0,
        int? rallyingDamage = null) =>
        EmitMoltenStrikeBallsLocked(player, session, skillId, gem, playerAt, aim, criticalRoll, sequence, repeatsLeft,
            releaseDelay, repeatMore, hitOrigins, random, fifthAttack, cryExerted, otherWarcryExertions, rallyingDamage,
            ancestralExerted: false);

    internal static int EmitMoltenStrikeBallsLocked(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) playerAt, (int X, int Y) aim, SkillCriticalRoll criticalRoll, ushort sequence,
        uint repeatsLeft, double releaseDelay, double repeatMore, IReadOnlyList<ProjectileVector> hitOrigins,
        Random random, bool fifthAttack, bool cryExerted, int otherWarcryExertions,
        int? rallyingDamage, bool ancestralExerted, AttackHand? weaponHand = null, ProjectileUse? prepared = null)
    {
        if (hitOrigins.Count == 0) return 0;
        ProjectileUse baseUse;
        try
        {
            baseUse = prepared ?? CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: weaponHand, sequence: sequence,
                repeatsLeft: repeatsLeft, releaseDelay: releaseDelay, cryExerted: cryExerted,
                otherWarcryExertions: otherWarcryExertions, rallyingDamage: rallyingDamage, ancestralExerted: ancestralExerted);
        }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine($"[gateway] {session.Player.Connection.Remote} {gem.Name} projectile release skipped: {ex.Message}");
            return 0;
        }
        var own = SupportedSkill(player, skillId).Stats;
        var playerStats = CharacterPlayerStats(player);
        var merged = MergeSkillStats(playerStats, own);
        int Merged(uint k) => merged.GetValueOrDefault(k);

        int totalCount = baseUse.Profile.Count;
        var shot = (ProjectileOffense)baseUse.Payload!;
        double damageScale = repeatMore;
        if (fifthAttack)
        {
            int fifthExtra = Math.Max(0, Merged(Stat.MoltenStrikeEvery5thAttackFireXAdditionalProjectiles));
            int fifthMorePct = Merged(Stat.MoltenStrikeEvery5thAttackProjectilesDamagePlusPctFinal);
            if (Merged(Stat.MaximumNumberOfProjectilesToFireIs1) == 0) totalCount += fifthExtra;
            if (fifthMorePct != 0) damageScale *= Math.Max(0, 1 + fifthMorePct / 100.0);
        }
        shot = shot.ScaleHitAndAilmentDamage(damageScale);

        var areaStats = SkillAreaStats(player, own, gem.Effect);
        int AreaGet(uint name) => name == SkillArea.BaseIncreased
            ? own.GetValueOrDefault(name) + areaStats.GetValueOrDefault(Stat.MoltenStrikeRadiusPlusPct)
            : areaStats.GetValueOrDefault(name);
        int radiusPercent = SkillArea.RadiusPercent(AreaGet, spell: false);
        double projectileSpeedFactor = ProjectileSpeed.Scale(1, playerStats.GetValueOrDefault, own.GetValueOrDefault);
        var (minDist, maxDist) = MoltenStrikeGeometry.DistanceBounds(radiusPercent, projectileSpeedFactor,
            Merged(Stat.ChainingRangePlusPct));
        double clipSeconds = (SkillsFor(player).Clips(baseUse.Profile.Id)?.Flight?.Ms ?? 633) / 1000.0;
        // Client 0x141b6b3cf..0x141b6b411 adds 10 * base projectile count (before Zenith's 5th-attack +5) to molten_strike_projectile_animation_speed_+%.
        int animSpeedPct = MoltenStrikeGeometry.EffectiveAnimationSpeedPct(
            Merged(Stat.MoltenStrikeProjectileAnimationSpeedPlusPct), baseUse.Profile.Count);
        int[] counts = MoltenStrikeGeometry.DistributeCount(totalCount, hitOrigins.Count);
        var playerVec = ProjectileSession.Vector(playerAt);
        var aimVec = ProjectileSession.Vector(aim);
        int launched = 0;
        for (int t = 0; t < hitOrigins.Count; t++)
        {
            int count = Math.Min(counts[t], ProjectileLimits.Count); // the fifth attack adds to a count that may be at the limit
            if (count <= 0) continue;
            var origin = hitOrigins[t];
            var forward = origin - playerVec;
            if (forward.Length <= 1e-6) forward = aimVec - playerVec;
            var targets = new ProjectileVector[count];
            var speeds = new double[count];
            for (int k = 0; k < count; k++)
                (targets[k], speeds[k]) = MoltenStrikeGeometry.SampleBall(origin, forward, minDist, maxDist,
                    clipSeconds, animSpeedPct, random);
            var groupUse = baseUse with
            {
                Origin = origin,
                Aim = targets[0],
                Payload = launched == 0 ? shot : shot with { OwnerAttackProjectile = false },
                Profile = baseUse.Profile with { Count = count },
                ProjectileTargets = targets,
                ProjectileSpeeds = speeds
            };
            session.ReleaseNow(groupUse);
            launched += count;
        }
        return launched;
    }
}
