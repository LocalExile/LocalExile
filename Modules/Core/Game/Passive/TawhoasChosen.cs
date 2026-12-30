using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageType = GameServer.Core.World.DamageType;

public static partial class Game
{
    public const string SummonMirageChieftainEffect = "SummonMirageChieftain";

    // MonsterVarieties[8761] in data/client.db (3.29.3c/d): Metadata/Monsters/MirageChieftain/MirageChieftain.
    public const string MirageChieftainVariety = "Metadata/Monsters/MirageChieftain/MirageChieftain";

    // ActiveSkillType[91] = Slam in data/client.db.
    const int SlamActiveSkillType = 91;

    // "near an Enemy" radius for triggering Tawhoa's Chosen (60 cells = 6 m).
    const double TawhoaEnemyNearRadius = 60.0;

    sealed class MirageChieftainActor
    {
        public uint Id;
        public SpawnedMonster Monster = null!;
        public ushort SkillId;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) SkillEffect;
        public SupportedGem SkillGem = null!;
        public int ArtVariation;
        public (int X, int Y) Aim;
        public uint TargetId;
        public double DamageFactor = 1.0;
        public double ContactAt;
        public double FinishAt;
        public double ExpiresAt;
        public double MoveOrderAt = double.NegativeInfinity;
        public bool Attacking;
        public int ContactsRemaining;
        public DamageType? WildElement;
        public int? HitElement;
        public double ContactGap;
        public SkillCriticalRoll Critical = null!;
        public bool Done;
    }

    readonly record struct TawhoaGrant(int Effect, int Level, bool FromItem = false);

    sealed class TawhoaState
    {
        public readonly List<MirageChieftainActor> Active = [];
        public readonly Queue<(ushort SkillId, (int X, int Y) From, (int X, int Y) To, uint TargetId, TawhoaGrant Grant)> Pending = [];
        public int PassivesCount = -1;
        public int AscendancyCount = -1;
        public int NodeHash;
        public bool HardMode;
        public PassiveGrantedSkills.Grant? Grant;
    }

    static readonly RuleTable<Player, TawhoaState> TawhoaStates = new();

    static PassiveGrantedSkills.Grant? TawhoaPassiveGrantOf(Player player, TawhoaState state)
    {
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        ushort forbidden = ForbiddenPassives.GrantedFor(player) ?? 0;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = unchecked((PassiveNodesHash(passives, ascendancy) * 31 + forbidden) * 31 + TimelessReplacedHash(player));
        if (state.PassivesCount == passives.Count && state.AscendancyCount == ascendancy.Count
            && state.NodeHash == hash && state.HardMode == hardMode)
            return state.Grant;

        state.PassivesCount = passives.Count;
        state.AscendancyCount = ascendancy.Count;
        state.NodeHash = hash;
        state.HardMode = hardMode;
        ushort[] nodes = EffectivePassiveGrantNodes(player);
        var grant = (hardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes)
            .FirstOrDefault(g => g.EffectId == SummonMirageChieftainEffect);
        state.Grant = grant.Node != 0 && LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId) ? grant : null;
        return state.Grant;
    }

    static TawhoaGrant? TawhoaGrantOf(Player player, TawhoaState state)
    {
        if (TawhoaPassiveGrantOf(player, state) is { } passive)
            return new(passive.Effect, passive.Level);
        if (!LeagueFor(player).Rules.AllowsGemEffect(SummonMirageChieftainEffect)) return null;

        foreach (var worn in AllWornGrantedSkillsOf(player))
            if (worn.EffectId == SummonMirageChieftainEffect && !worn.Support && !IsInactive(player, worn.Host))
                return new(worn.Effect, worn.Level, FromItem: true);
        return null;
    }

    /// <summary>True when <paramref name="effect"/> is a non-Vaal melee Slam or Strike attack eligible for Tawhoa's Chosen.</summary>
    public static bool IsTawhoaEligibleSkill(Player player, int effect)
    {
        var catalog = SkillsFor(player);
        if (!catalog.IsAttack(effect) || catalog.IsVaal(effect)) return false;
        if (catalog.IsStrike(effect)) return true;
        return Supports.Of(effect)?.Types.Contains(SlamActiveSkillType) == true;
    }

    /// <summary>
    /// Computes the Mirage Chieftain damage factor from <c>skill_used_by_mirage_chieftain_damage_+%_final</c>
    /// (0% in 3.29 -> 1.0x full player attack damage; honours any positive/negative modifier if present).
    /// </summary>
    public static double TawhoaDamageFactor(IReadOnlyDictionary<uint, int> playerStats, IReadOnlyDictionary<uint, int> ownStats)
    {
        int pct = playerStats.GetValueOrDefault(Stat.SkillUsedByMirageChieftainDamagePlusPctFinal)
            + ownStats.GetValueOrDefault(Stat.SkillUsedByMirageChieftainDamagePlusPctFinal);
        return Math.Max(0, 1.0 + pct / 100.0);
    }

    /// <summary>
    /// Combat hook (called in <c>Combat.cs</c> when the player executes a non-Vaal melee Slam or Strike attack):
    /// checks the passive or worn <c>SummonMirageChieftain</c> grant, nearby-enemy condition, trigger chance,
    /// and 1.0 s cooldown (with player CDR), queuing Mirage Chieftains at active Triggerbots or at
    /// (<paramref name="from"/> -> <paramref name="to"/>). Returns true when triggered.
    /// </summary>
    public static bool TryTriggerTawhoasChosenLocked(Player player, ushort skillId, (int X, int Y) from,
        (int X, int Y) to, uint targetId, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player))
            return false;
        var state = TawhoaStates.GetOrCreateValue(player);
        if (TawhoaGrantOf(player, state) is not { } grant) return false;

        var gem = SupportedSkill(player, skillId);
        if (gem.Effect < 0 || !IsTawhoaEligibleSkill(player, gem.Effect)) return false;

        // "Trigger Level 20 Tawhoa's Chosen when you Attack with a Non-Vaal Slam or Strike Skill near an Enemy"
        bool enemyNear = targetId != 0
            && player.Area.Monsters.TryGetValue(targetId, out var targeted)
            && targeted is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }
            && Dist(targeted.Walk.Position(now), from) <= TawhoaEnemyNearRadius;
        if (!enemyNear)
        {
            enemyNear = player.Area.MonstersNear(from, (int)TawhoaEnemyNearRadius)
                .Any(e => e.Value is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }
                    && Dist(e.Value.Walk.Position(now), from) <= TawhoaEnemyNearRadius);
        }
        if (!enemyNear) return false;

        if (now < player.SkillReadyAt.GetValueOrDefault(grant.Effect) - 1e-9) return false;

        var skills = SkillsFor(player);
        var own = skills.EffectStats(grant.Effect, grant.Level).ToDictionary(s => s.Item1, s => s.Item2);
        int chance = own.GetValueOrDefault(Stat.TriggerOnSlamOrStrikePctChance);
        if (chance <= 0) chance = 100;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return false;

        var playerStats = CharacterPlayerStats(player);
        if (SingleUseCooldown.ForSkill(skills, Stats, grant.Effect, grant.Level, playerStats, own) is { } plan)
        {
            plan = WithAreaCooldown(player, plan, playerStats);
            var cd = CooldownStateLocked(player, grant.Effect, plan, now);
            if (!cd.Ready) return false;
            if (!CooldownResetTriggered(player, grant.Effect, null, AreaRng(player)) && !cd.TryUse(now, plan)) return false;
            player.SkillReadyAt[grant.Effect] = now + cd.RemainingSeconds;
        }
        else if (!CooldownResetTriggered(player, grant.Effect, null, AreaRng(player)))
        {
            int cdMs = skills.CooldownMs(grant.Effect, grant.Level);
            if (cdMs <= 0) cdMs = 1000;
            player.SkillReadyAt[grant.Effect] = now + SingleUseCooldown.EffectiveSeconds(cdMs,
                TriggerRecoveryRate(player, playerStats,
                    (long)own.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct) +
                    own.GetValueOrDefault(Stat.VirtualCooldownSpeedPlusPct)));
        }

        var origins = grant.FromItem && HasActiveTriggerbots(player) ? TriggerbotPositions(player, now) : [];
        if (origins.Count == 0)
            state.Pending.Enqueue((skillId, from, to, targetId, grant));
        else
            foreach (var origin in origins)
                state.Pending.Enqueue((skillId, origin, to, targetId, grant));
        return true;
    }

    static async Task TickTawhoasChosen(Player player, double now)
    {
        if (!TawhoaStates.TryGetValue(player, out var state)) return;

        List<(ushort SkillId, (int X, int Y) From, (int X, int Y) To, uint TargetId, TawhoaGrant Grant)>? pending = null;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea) return;
            if (state.Pending.Count > 0)
            {
                pending = new(state.Pending.Count);
                while (state.Pending.Count > 0) pending.Add(state.Pending.Dequeue());
            }
        }

        if (pending is not null)
            foreach (var req in pending)
                await SpawnMirageChieftainAsync(player, state, req.SkillId, req.From, req.To, req.TargetId, req.Grant);

        if (state.Active.Count == 0) return;

        List<uint> toDespawn = [];
        List<(uint Id, byte[] Packet)> packets = [];
        List<(MirageChieftainActor Actor, (int X, int Y) To)> moves = [];
        List<MirageChieftainActor> toStrike = [];
        bool retireAll = false;

        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0)
                retireAll = true;
            else if (player.Paused) return;
            else
            {
                for (int i = state.Active.Count - 1; i >= 0; i--)
                {
                    var m = state.Active[i];
                    if (m.Done || (!m.Attacking && now >= m.ExpiresAt)
                        || !player.Area.Monsters.TryGetValue(m.Id, out var held) || !ReferenceEquals(held, m.Monster))
                    {
                        player.Area.Monsters.Remove(m.Id);
                        player.MinionOrigins.TryRemove(m.Id, out _);
                        toDespawn.Add(m.Id);
                        state.Active.RemoveAt(i);
                        continue;
                    }
                    if (!m.Attacking)
                    {
                        if (AdvanceMirageChieftainApproach(player, m, now, moves) is { } action)
                            packets.Add((m.Id, action));
                        continue;
                    }
                    if (m.ContactsRemaining > 0 && now >= m.ContactAt)
                    {
                        m.ContactsRemaining--;
                        m.ContactAt += m.ContactGap;
                        toStrike.Add(m);
                    }
                    if (m.ContactsRemaining == 0 && now >= m.FinishAt)
                    {
                        m.Done = true;
                        packets.Add((m.Id, InstanceProtocol.ActionEnded(m.Id)));
                    }
                }
            }
        }

        if (retireAll) { ClearTawhoasChosen(player); return; }

        // Place the walk on the same frame as its movement record, like other owned monsters.
        foreach (var (actor, to) in moves)
            await SendWorldRecord(player, actor.Id, [], null, atGate: () =>
                !actor.Done && !actor.Attacking && player.Area.Monsters.GetValueOrDefault(actor.Id) == actor.Monster
                    ? GolemMoveAtGate(player, actor.Id, actor.Monster, to) : null);

        foreach (var chieftain in toStrike)
            await ExecuteMirageChieftainStrikeAsync(player, chieftain);

        foreach (var (id, pkt) in packets)
            await SendWorldRecord(player, id, pkt, null);

        foreach (uint id in toDespawn)
            await SendWorldRemoval(player, id, $"0x02bd mirage chieftain 0x{id:x} dissipated");
    }

    static byte[]? AdvanceMirageChieftainApproach(Player player, MirageChieftainActor actor, double now,
        List<(MirageChieftainActor Actor, (int X, int Y) To)> moves)
    {
        var here = actor.Monster.Walk.Position(now);
        static bool Eligible(SpawnedMonster? m) => m is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false };
        uint targetId = actor.TargetId;
        var target = player.Area.Monsters.GetValueOrDefault(targetId);
        if (!Eligible(target) || Dist(here, target!.Walk.Position(now)) > TawhoaEnemyNearRadius)
        {
            var picked = player.Area.MonstersNear(here, (int)TawhoaEnemyNearRadius)
                .Where(e => Eligible(e.Value))
                .OrderBy(e => Dist(e.Value.Walk.Position(now), actor.Aim)).FirstOrDefault();
            (targetId, target) = (picked.Key, picked.Value);
        }
        if (target is null) return null;

        var at = target.Walk.Position(now);
        var gem = actor.SkillGem;
        var weapon = WeaponFor(player);
        bool slam = Supports.Of(gem.Effect)?.Types.Contains(SlamActiveSkillType) == true;
        int reach = slam ? SkillRadius(player, gem.Stats, spell: false, gem.Effect)
            : MirageChieftainStrikeReach(player, weapon, gem.Effect, gem.Stats);
        if (Dist(here, at) <= reach + Math.Max(0, LivingCollision.Size(target)) && MeleeArcSight(player, here, at))
        {
            actor.Monster.Walk.Cancel(now);
            actor.Attacking = true;
            actor.TargetId = targetId;
            actor.Aim = at;
            actor.ContactAt += now;
            actor.FinishAt += now;
            return InstanceProtocol.ActionStarted(actor.Id, here.X, here.Y, at.X, at.Y, actor.SkillId, 0xffff,
                player.MonsterOrderFlags, targetObjectId: targetId);
        }
        if (now - actor.MoveOrderAt < 0.25) return null;
        actor.MoveOrderAt = now;
        moves.Add((actor, at));
        return null;
    }

    // How far from a target, before its size, the approach stops and starts an attack that is not a Slam.
    static int MirageChieftainStrikeReach(Player player, SkillCatalog.Unarmed weapon, int effect,
        IReadOnlyDictionary<uint, int> skillStats) =>
        Math.Max(MeleeSkillReach(player, weapon, effect, skillStats) + 2, 8) + 2;

    static async Task SpawnMirageChieftainAsync(Player player, TawhoaState state, ushort skillId,
        (int X, int Y) from, (int X, int Y) to, uint targetId, TawhoaGrant grant)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player))
            return;
        if (Monsters.Find(MirageChieftainVariety) is not { Supported: true } variety) return;
        var gemEffect = GemSkillEffects(player).FirstOrDefault(g => g.Id == skillId);
        if (gemEffect.Name is null) return;
        var gem = SupportedSkill(player, skillId);
        if (gem.Effect != gemEffect.Effect) return;

        var rules = CombatLifetime;
        bool Current() => CurrentGameWork && ReferenceEquals(CombatLifetime, rules)
            && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;

        var own = SkillsFor(player).EffectStats(grant.Effect, grant.Level).ToDictionary(s => s.Item1, s => s.Item2);
        var playerStats = CharacterPlayerStats(player);
        int durationMs = own.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        if (durationMs <= 0) durationMs = 3000;
        double duration = Math.Max(0.5, durationMs / 1000.0);
        double damageFactor = TawhoaDamageFactor(playerStats, own);
        double attackSeconds = Math.Max(0.15, SupportedAttackSecondsFor(player, skillId, null, selfUsed: false));
        double contact = GemAttackContactDelay(player, gem.Effect, attackSeconds, out var contactClip, out _);
        int contacts = SkillMultiStrike.StrikeCount(SkillsFor(player).EffectId(gem.Effect),
            gem.Stats.GetValueOrDefault(Stat.BaseSkillNumberOfAdditionalHits),
            immediate: false, channelled: false, spell: false, wave: false);
        double contactGap = contacts > 1 ? GemAttackStrikeGap(player, contactClip).Gap * attackSeconds : 0;

        var spawnAt = player.Layout.WalkableFor(from.X, from.Y, 0) ? from : player.Walk.Position(AreaTime(player));
        var actorSkill = BuildMirageWarriorSkill(player, skillId, gem, out int artVariation);
        var looks = Looks(player, ItemsOf(player));
        byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);

        MirageChieftainActor? actor = null;
        uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal,
            spawnAt.X, spawnAt.Y, friendly: true, log: false, scripted: true, nonBlocking: true,
            placement: MonsterPlacement.Established,
            extraStats: [(Stat.HideMiniLifeBar, 1)],
            ownedLooks: looks,
            ownedSkills: actorSkill is null ? [] : [actorSkill],
            ownedCurrent: Current,
            owned: (actorId, monster) =>
            {
                double now = AreaTime(player);
                monster.NoRewards = true;
                monster.EntranceGrace = true;
                monster.Attack = null;
                actor = new MirageChieftainActor
                {
                    Id = actorId,
                    Monster = monster,
                    SkillId = skillId,
                    SkillEffect = gemEffect,
                    SkillGem = gem,
                    ArtVariation = artVariation,
                    Aim = to,
                    TargetId = targetId,
                    DamageFactor = damageFactor,
                    ContactAt = contact,
                    ContactsRemaining = contacts,
                    ContactGap = contactGap,
                    Critical = CaptureSkillCriticalRoll(player, skillId),
                    FinishAt = Math.Max(attackSeconds, contact + (contacts - 1) * contactGap + 0.05),
                    ExpiresAt = now + duration,
                };
                state.Active.Add(actor);
            });

        if (id == 0 || actor is null) return;
        await SendWorldRecord(player, id, MirageWarriorDisplay(id),
            $"0x01c1 mirage chieftain 0x{id:x} visual", still: Current);
    }

    static void ScheduleMirageGroundSlam(Player player, ProjectileSession session, uint actor,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) skill, AttackHand hand,
        SupportedGem gem, SkillCatalog.Unarmed weapon, SkillCriticalRoll critical, (int X, int Y) from,
        (int X, int Y) aim, double now, double factor)
    {
        int radius = SkillRadius(player, gem.Stats, spell: false, gem.Effect);
        double length = GroundSlamWave.Length(radius, gem.Stats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus));
        double angle = GroundSlamWave.HalfAngle(gem.Stats.GetValueOrDefault);
        var direction = GroundSlamWave.Direction(from, aim);
        int closeDamage = gem.Stats.GetValueOrDefault(Stat.GroundslamDamageToCloseTargetsPlusPctFinal);
        var attack = CaptureAreaAttack(player, skill.Id, gem, hand, weapon, null, factor, factor, "Ground Slam")
            with { ProxyActor = (actor, from), MirageProxy = true };
        bool Current() => session.Active && player.PlayerLife > 0 && !player.LeavingArea && !player.Closed;

        foreach (var (id, target) in player.Area.MonstersNear(from, length))
        {
            if (target is not { Dead: false, Life: > 0, Hostile: true, OwnerId: null, WorldHidden: false }) continue;
            var at = target.Walk.Position(now);
            if (!GroundSlamWave.Covers(direction, from, at, angle, length)) continue;
            double distance = Dist(from, at);
            double closeMore = GroundSlamWave.CloseHitMultiplier(distance, length, closeDamage);
            session.ScheduleContact(ProjectileRuntime.Time(now + GroundSlamWave.AdvanceSeconds(distance)), Current, () =>
            {
                if (!player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(target, current)) return;
                var hit = AreaSkillHitForUse(RuthlessUse.None, player, skill.Id, skill, from, from,
                    immediate: true, sequence: 0xffff, criticalRoll: critical, radiusOverride: radius, triggeredCurrent: Current,
                    scheduledSession: session, retainedAttack: attack with { HitMore = factor * closeMore },
                    allowMeleeSplash: false, contactTargets: [id]);
                if (!hit.IsCompleted) throw new InvalidOperationException("A scheduled Ground Slam contact must not yield.");
                hit.GetAwaiter().GetResult();
            });
        }
    }

    static async Task ExecuteMirageChieftainStrikeAsync(Player player, MirageChieftainActor chieftain)
    {
        ushort skillId = chieftain.SkillId;
        var gem = chieftain.SkillEffect;
        var hits = new List<(uint Id, SpawnedMonster Monster, MonsterHit Hit, int Damage, byte HitCode, (int X, int Y) TargetAt, bool Critical, StunHit Stun, SpawnedMonster.NativeKnockback? Knockback)>();
        var dotPackets = new List<byte[]>();
        (int X, int Y) origin = default;

        var session = ProjectilesFor(player);
        using (ProjectileMutation(player))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !player.Area.Monsters.TryGetValue(chieftain.Id, out var actor) || !ReferenceEquals(actor, chieftain.Monster))
                return;
            double now = ProjectileWorldTime(player);
            origin = chieftain.Monster.Walk.Position(now);

            var targetMonster = chieftain.TargetId != 0 && player.Area.Monsters.TryGetValue(chieftain.TargetId, out var tm)
                && tm.Hostile && !tm.Dead && tm.Life > 0 ? tm : null;
            var aim = targetMonster?.Walk.Position(now) ?? chieftain.Aim;

            using var scope = new PlayerStatScope(player, fresh: true);
            var playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
            playerStats.Remove(Stat.KeystoneAncestralBond);
            playerStats.Remove(Stat.DealNoDamageYourself);

            var admittedGem = SupportedSkill(player, skillId);
            if (admittedGem.Effect != gem.Effect) return;
            SupportedGem? wildStrikeFollowup = null;
            DamageType? wildStrikeElement = null;
            if (IsWildStrike(gem.Effect))
            {
                wildStrikeElement = chieftain.WildElement ??= SelectWildStrikeElement(player, gem.Effect, playerStats, mirage: true);
                if (wildStrikeElement is not { } wildElementType) return;
                wildStrikeFollowup = WildStrikeDamageSource(admittedGem, wildElementType, followup: true);
                admittedGem = WildStrikeDamageSource(admittedGem, wildElementType, followup: false);
            }
            bool elementalHit = admittedGem.Stats.GetValueOrDefault(Stat.ElementalHitNoDamageOfUnchosenElementalType) != 0;
            int element = -1;
            if (elementalHit)
            {
                if (chieftain.HitElement is null)
                {
                    chieftain.HitElement = SelectMirageElement(player, admittedGem, playerStats);
                }
                element = chieftain.HitElement.Value;
                if (element < 0) return;
                admittedGem = WithMirageElement(admittedGem, element);
            }
            var skillStats = admittedGem.Stats;
            var weapon = WeaponFor(player);
            var local = weapon.LocalSources;
            var criticalRoll = chieftain.Critical;
            double factor = chieftain.DamageFactor;
            var action = SkillsFor(player).ActionHash(gem.Effect);
            if (action == IceCrashUse.Action && IceCrashUse.Handles(SkillsFor(player).EffectId(gem.Effect)))
            {
                ScheduleMirageIceCrash(player, chieftain.Id, gem, AttackHand.Main, admittedGem, weapon,
                    criticalRoll, origin, aim, now, factor);
                return;
            }
            if (IsSmite(gem.Effect))
            {
                var attack = CaptureAreaAttack(player, skillId, admittedGem, AttackHand.Main, weapon, null,
                    factor, factor, "mirage smite") with { ProxyActor = (chieftain.Id, origin), MirageProxy = true };
                ReleaseSmite(player, session, skillId, gem, origin, aim, chieftain.TargetId, criticalRoll, 0xffff,
                    repeat: 0, ruthless: RuthlessUse.None, proxy: attack);
                return;
            }

            var catalog = SkillsFor(player);
            var skillAction = catalog.ActionHash(gem.Effect);
            var effect = catalog.EffectId(gem.Effect);
            if (skillAction == EarthshatterFissures.Action)
            {
                ScheduleEarthshatterLocked(player, skillId, gem, admittedGem, origin, aim, 0xffff, repeats: 0,
                    AttackHand.Main, weapon, offCritical: null, criticalRoll, radiusMore: 1, damageMore: factor,
                    RuthlessUse.None, exerted: false, seismicExerted: false, rallyingDamage: null, contactAt: now,
                    mirage: chieftain.Id);
                return;
            }
            if (skillAction == GroundSlamWave.Action)
            {
                ScheduleMirageGroundSlam(player, session, chieftain.Id, gem, AttackHand.Main, admittedGem, weapon,
                    criticalRoll, origin, aim, now, factor);
                return;
            }
            if (skillAction == SunderWave.Action)
            {
                ScheduleMirageSunder(player, chieftain.Id, gem, AttackHand.Main, admittedGem, weapon,
                    criticalRoll, origin, aim, now, factor);
                return;
            }
            if (effect == "VolcanicFissureAltX" && skillAction is ushort fissureAction)
            {
                var attack = CaptureAreaAttack(player, skillId, admittedGem, AttackHand.Main, weapon, null, factor, factor, "fissure")
                    with { ProxyActor = (chieftain.Id, origin), MirageProxy = true };
                ScheduleSnakingFissureLocked(player, skillId, gem, attack, null, false, origin, aim, now, fissureAction,
                    sequence: 0xffff, repeat: 0, radiusMore: 1, criticalRoll, RuthlessUse.None,
                    cryExerted: false, seismicExerted: false, rallyingDamage: null, payment: null, areaStats: admittedGem.Stats);
                return;
            }
            if (IsBoneshatter(gem.Effect))
            {
                var attack = CaptureAreaAttack(player, skillId, admittedGem, AttackHand.Main, weapon, null, factor, factor, "strike")
                    with { ProxyActor = (chieftain.Id, origin), MirageProxy = true };
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
                session.Runtime.Schedule(due, () =>
                {
                    if (session.Active && player.PlayerLife > 0)
                        ReleaseBoneshatter(player, session, skillId, gem, origin, aim, chieftain.TargetId, criticalRoll,
                            0xffff, repeat: 0, cryExerted: false, ruthless: RuthlessUse.None, traumaUse: null,
                            ancestralTargets: 0, rallyingDamage: null, mirage: attack);
                });
                return;
            }

            bool hasProjectiles = wildStrikeFollowup is not null
                || UsesProjectileRuntime(gem.Effect) && ResolveProjectileDefinition(gem.Effect) is not null;
            uint meleeExcludedId = 0;
            ProjectileStrikeContact? wildStrikeContact = null;
            bool directContact = false;
            bool frostBlades = IsFrostBlades(gem.Effect);
            ProjectileStrikeContact? frostContact = null;
            bool moltenStrike = GatewayProjectileSkillProfiles.IsMoltenStrike(effect);
            List<ProjectileVector> moltenContacts = [];

            if (SupportedHitInputsFor(player, skillId, weapon: weapon, capturedGem: admittedGem,
                area: IsSmite(gem.Effect) ? true : null) is { } capturedInputs)
            {
                var hitPacket = SupportedHitFrom(capturedInputs, suppress: false).Scale(factor);
                var ignite = ScaleSnipeIgnite(SupportedIgnite(player, skillId, false, playerStats, null, 0, capturedInputs), factor);
                var bleed = ScaleSnipeIgnite(SupportedBleed(player, skillId, false, playerStats, null, melee: true, 0, capturedInputs), factor);
                var poison = ScaleSnipePoison(SupportedPoison(player, skillId, false, playerStats, null, 0, capturedInputs), factor);
                var accuracy = SupportedAccuracy(player, skillId, AttackHand.Main);
                var pen = Penetration.Of(playerStats, Stats, attack: true, skillStats, local);
                var ailmentStats = weapon.ItemClass is not null
                    ? WithWeaponHandDebuffStats(skillStats, playerStats, local,
                        weaponClass: weapon.ItemClass) ?? skillStats
                    : WithWeaponAilmentStats(skillStats, local);
                var resMods = HitResistMods(playerStats, skillStats, local);
                int critMult = SupportedCriticalMultiplier(player, skillId);
                var impale = WeaponImpaleRules(playerStats, Stats, attack: true, skillStats, weapon);
                var critImpale = WeaponImpaleRules(playerStats, Stats, attack: true, skillStats, weapon, critical: true);
                bool isArea = !elementalHit && wildStrikeFollowup is null && (Supports.Of(gem.Effect)?.Types.Contains(7) == true
                    || Supports.Of(gem.Effect)?.Types.Contains(SlamActiveSkillType) == true);
                int radius = isArea
                    ? SkillRadius(player, skillStats, spell: false, gem.Effect)
                    : Math.Max(MeleeSkillReach(player, weapon, gem.Effect, skillStats) + 2, 8);
                var centre = isArea
                    ? MeleeAreaCentre.Of(SkillsFor(player).ActionHash(gem.Effect), origin, aim, radius + weapon.Range)
                    : aim;
                if (skillStats.GetValueOrDefault(Stat.IsPlayerEarthquake) != 0)
                    ScheduleEarthquakeAftershockLocked(player, skillId, gem, admittedGem, centre, 0xffff, AttackHand.Main,
                        weapon, null, criticalRoll, now, radiusMore: 1, damageMore: factor, ruthlessUse: RuthlessUse.None,
                        cryExerted: false, seismicExerted: false, rallyingDamage: null, mirage: (chieftain.Id, origin));
                var splashMore = new Dictionary<uint, double>();
                (int Radius, double More)? splash = !isArea && SkillsFor(player).IsStrike(gem.Effect) && MeleeAttack(player, gem.Effect)
                    ? MeleeSplash.Settings(SkillAreaStats(player, skillStats, gem.Effect, playerStats).GetValueOrDefault)
                    : null;

                List<(uint Id, SpawnedMonster Monster, (int X, int Y) At)> victims;
                if (isArea)
                {
                    // A Strike's area can stop short of a large target the approach already started on.
                    int ownReach = SkillsFor(player).IsStrike(gem.Effect)
                        ? MirageChieftainStrikeReach(player, weapon, gem.Effect, skillStats) : 0;
                    victims = [.. player.Area.Monsters
                        .Where(e => MirageMeleeVictim(e.Value))
                        .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
                        .Where(e => Dist(e.At, centre) <= radius + Math.Max(0, LivingCollision.Size(e.Value))
                            || ownReach > 0 && e.Key == chieftain.TargetId
                                && Dist(origin, e.At) <= ownReach + Math.Max(0, LivingCollision.Size(e.Value)))];
                }
                else
                {
                    victims = [];
                    if (targetMonster is not null && MonsterFlight.IsMeleeReachable(targetMonster)
                        && Dist(origin, aim) <= radius + Math.Max(0, LivingCollision.Size(targetMonster)) + 2)
                        victims.Add((chieftain.TargetId, targetMonster, aim));
                    else
                    {
                        var fallback = player.Area.Monsters
                            .Where(e => MirageMeleeVictim(e.Value))
                            .Select(e => (e.Key, e.Value, At: e.Value.Walk.Position(now)))
                            .Where(e => Dist(origin, e.At) <= radius + Math.Max(0, LivingCollision.Size(e.Value)) + 2)
                            .OrderBy(e => Dist(origin, e.At)).FirstOrDefault();
                        if (fallback.Value is not null) victims.Add(fallback);
                    }
                    uint primary = victims.Count == 0 ? 0 : victims[0].Id;
                    var (extras, _, _) = StrikeExtrasLocked(player, skillId, gem.Effect, skillStats, origin, aim, 0xffff,
                        primary, now, recordLocation: false);
                    foreach (uint extra in extras)
                        if (player.Area.Monsters.TryGetValue(extra, out var extraTarget))
                            victims.Add((extra, extraTarget, extraTarget.Walk.Position(now)));
                }
                if (!elementalHit && splash is { } splashSettings && victims.Count > 0)
                {
                    var struck = victims.Select(v => v.Id).ToHashSet();
                    foreach (var (_, _, primaryAt) in victims.ToArray())
                        foreach (var (id, m) in player.Area.MonstersNear(primaryAt, splashSettings.Radius))
                        {
                            if (!MirageMeleeVictim(m)) continue;
                            var mAt = m.Walk.Position(now);
                            if (Dist(mAt, primaryAt) <= splashSettings.Radius && struck.Add(id))
                            {
                                victims.Add((id, m, mAt));
                                splashMore[id] = splashSettings.More;
                            }
                        }
                }

                var hitRolls = HitRollsFor(playerStats);
                int SkillStat(uint k) => skillStats.GetValueOrDefault(k);
                int elementalHitPerAilment = SkillStat(Stat.ElementalHitDamagePlusPctFinalPerEnemyElementalAilment);
                int elementalRadius = elementalHit ? SkillRadius(player, skillStats, spell: false, gem.Effect) : 0;
                bool elementalRadiusBonus = SkillStat(Stat.ElementalHitAreaOfEffectPlus100PctFinalVsEnemyWithAssociatedAilment) != 0;
                var damageRoll = (hitRolls with { DamageMorePct = 0 }).ForSkill(SkillStat, spell: false,
                    area: SkillsFor(player).IsArea(gem.Effect)).ForWeapon(local);
                damageRoll = WithAddedDoubleDamage(damageRoll, HeavyStrikeDoubleDamageChance(effect, playerStats));
                long criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, skillStats);
                var dualStrikeBonuses = DualStrikeBonuses.From(skillStats);
                int contactCount = victims.Count;
                bool targetSwept = victims.Any(v => v.Id == chieftain.TargetId);
                for (int i = 0; i < victims.Count; i++)
                {
                    var (id, m, targetAt) = victims[i];
                    bool direct = i < contactCount && !splashMore.ContainsKey(id);
                    if (m.Dead || m.Life == 0 || !MonsterFlight.IsMeleeReachable(m)) continue;
                    int hitChance = AttackHitChanceAt(player, id, m, now, accuracy, playerStats);
                    if (!accuracy.CannotBeEvaded && !m.AttackEvasion.Hits(hitChance, now, player.AttackAccuracyRandom)) continue;
                    int blockedPct = MonsterBlocks(m, AreaRng(player), spell: false, now, skillStats,
                        playerStats, playerId: player.Id, weapon: weapon) ? MonsterBlockedDamagePct(m) : -1;
                    if (blockedPct == 0) continue;
                    var fullLifeStrike = dualStrikeBonuses.Against(m);
                    var priorAilments = elementalHit ? ElementalHitAilmentsOn(m, now) : ElementalHitAilments.None;
                    double damageMore = fullLifeStrike.DamageMore * ElementalHitDamageMore(elementalHitPerAilment, priorAilments);
                    var addedPhysical = PoachersAddedPhysical(m, now);
                    var hitInputs = ResolveRandomElementInputs(capturedInputs, AreaRng(player));
                    var contactHit = addedPhysical.IsZero && ReferenceEquals(hitInputs, capturedInputs)
                        ? hitPacket : SupportedHitFrom(hitInputs, suppress: false, addedPhysical: addedPhysical).Scale(factor);
                    if (damageMore != 1) contactHit = contactHit.Scale(damageMore);
                    var targetRoll = damageRoll.Against(m, now);
                    var rolled = WithConditionalSupportDamageLocked(player, skillStats, attack: true, m,
                        GameEvents.WithOutgoingDamage(player, playerStats, m,
                            targetRoll.RollBeforeCritical(contactHit, AreaRng(player), criticalDoubleDamage, out var lightningLuck)), now,
                        immolateResolved: false, controlledBlaze: ignite.ControlledBlaze);
                    int critChance = CriticalChanceOn(player, id, SupportedCriticalChance(player, skillId),
                        SupportedCriticalChanceVsBlinded(player, skillId, release: false, null),
                        SupportedCriticalChanceVsGround(player, skillId, release: false, null));
                    bool critical = CanCritTarget(m, playerStats, now)
                        && RollCriticalStrike(player, fullLifeStrike.CriticalChance(critChance), skillStats,
                            attack: true, skillRoll: criticalRoll, playerStats: playerStats)
                        && EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
                    rolled = targetRoll.CompleteCriticalMultiplier(rolled, AreaRng(player), critical, criticalDoubleDamage, lightningLuck);
                    rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
                    int sourceMultiplier = CriticalMultiplierWithWeapon(critMult, m, local);
                    int multiplier = CriticalMultiplierOn(m, sourceMultiplier, now, playerStats, skillStats, player, local);
                    var (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, critical, attack: true, now, resMods, pen,
                        targetRoll.InvertsResistance(AreaRng(player)), AreaRng(player),
                        additionalElementalTakenPct: WitheredElementalHitTaken(m, chieftain.Id, now, playerStats));
                    if (critical) damage = DamageModel.CriticalDamage(damage, multiplier);
                    double splashScale = splashMore.GetValueOrDefault(id, 1);
                    if (splashScale != 1) damage = (int)Math.Floor(damage * Math.Max(0, splashScale));
                    int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: false, now, damage, takenRules);
                    if (blockedPct > 0)
                    {
                        ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now, allyAt: origin,
                            cannotKill: Cull.Of(playerStats, skillStats, critical, spell: false).WithWeapon(local).PreventsKill(m, now),
                            byMinion: true, skillStats: skillStats);
                        continue;
                    }
                    int directDamage = damage;
                    var impaleResult = WithImpaleHitLocked(player, m, damage, rolled, critical,
                        sourceMultiplier + ImpaleCriticalBonus(m, playerStats, skillStats, now, player), critical ? critImpale : impale, splashScale);
                    damage = impaleResult.Damage;
                    ulong impaleToken = impaleResult.Applied ? m.Impale.LastStoredToken : 0;
                    var stun = OwnerStun(player, gem.Effect, m, StunDamage(player, m, damage), mitigated, melee: true, spell: false, critical, playerStats,
                        skillStats, localStunReduction: local?.GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0,
                        weaponClass: weapon.ItemClass)
                        .NotThePlayers();
                    var cull = Cull.Of(playerStats, skillStats, critical, spell: false).WithWeapon(local);
                    if (!splashMore.ContainsKey(id) && skillStats.GetValueOrDefault(Stat.GlacialHammerShatterFrozenEnemiesAt33PctLife) != 0)
                        cull = cull with { ShatterFrozen = true };
                    cull = StunCullsLocked(ref stun, cull, m, playerStats, skillStats, now, AreaRng(player));
                    if (ApplyMonsterHitCoreLocked(player, m, damage, rampageSource: null, playerStats: null, allyAt: origin,
                        cull: cull, cullPlayer: playerStats,
                        chaosDamage: chaosDamage, critical: critical, breakdown: mitigated, impaleBonus: damage - directDamage) is not { } applied) continue;
                    if (applied.StageStarts)
                    {
                        CommitBossStage(player, id, m, now);
                        applied = applied with { StageStarts = false };
                    }
                    SpawnedMonster.NativeKnockback? knockback = null;
                    if (!m.Invulnerable)
                    {
                        if (direct && effect == "InfernalBlow")
                        {
                            var attack = CaptureAreaAttack(player, skillId, admittedGem, AttackHand.Main, weapon, null,
                                factor, factor, "charge explosion") with { ProxyActor = (chieftain.Id, origin), MirageProxy = true };
                            var use = new InfernalBlowUse(skillId, gem, admittedGem, criticalRoll, 0xffff, RuthlessUse.None, 0,
                                Exerted: false, MirageAttack: attack);
                            ApplyInfernalBlowContact(player, id, m, use, immolation: false, splash: false, playerStats, now);
                        }
                        AilmentsOnHitLocked(player, id, m, mitigated, spell: false, critical, multiplier, playerStats, ailmentStats, now,
                            AreaRng(player), attackGains: default, projectileDamage: false, projectileFreezeChance: 0,
                            sourceEffect: gem.Effect, poison: damageMore == 1 ? poison : RepeatAilment(poison, damageMore),
                            hitOrigin: origin, attackerSize: LivingCollision.Size(chieftain.Monster),
                            sourceSkill: skillId, blind: BlindHitInput.Capture(playerStats, skillStats, local),
                            ownHit: false, playerAilmentOwned: false,
                            weaponWitherChance: capturedInputs.Secondary ? 0
                                : local?.GetValueOrDefault(Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                            weaponAllDamageChills: !capturedInputs.Secondary
                                && MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats,
                                    spell: false, weapon),
                            witherAttacker: chieftain.Id);
                        if (!m.Invulnerable)
                            HallowOnMeleeHit(player, m, ailmentStats, now, playerStats, actor: chieftain.Id);
                        var hitIgnite = ReferenceEquals(hitInputs, capturedInputs) ? ignite
                            : ScaleSnipeIgnite(SupportedIgnite(player, skillId, false, playerStats, null, 0, hitInputs), factor);
                        knockback = TakeNativeKnockbackLocked(m);
                        if (hitIgnite.CanIgnite(rolled)
                            && IgniteOnHitLocked(player, id, m, damageMore == 1 ? hitIgnite : RepeatAilment(hitIgnite, damageMore),
                                critical, now, default, out _, playerIgnite: false, ailmentOwned: false) is { } ign)
                            dotPackets.AddRange(ign);
                        if (!m.Ailments.Shattered && rolled[DamageType.Physical].Max > 0
                            && BleedOnHitLocked(player, id, m, damageMore == 1 ? bleed : RepeatAilment(bleed, damageMore),
                                critical, now, reflect: false, playerOwned: false, playerStats: playerStats,
                                attackHit: true, impaleToken: impaleToken, spreadOwner: player) is { } bld)
                            dotPackets.AddRange(bld);
                    }
                    if (direct && meleeExcludedId == 0 && !m.Invulnerable && IsLightningStrike(gem.Effect)) meleeExcludedId = id;
                    directContact |= direct && !m.Invulnerable;
                    if (!splashMore.ContainsKey(id) && !m.Invulnerable && IsFrostBladesOfKatabasis(gem.Effect))
                        PlaceFrostBladesKatabasisGroundLocked(player, gem.Effect, skillStats, playerStats, targetAt);
                    if (wildStrikeFollowup is not null && wildStrikeContact is null && !m.Invulnerable && !splashMore.ContainsKey(id))
                        wildStrikeContact = new(id, targetAt, session.ActorKey(id, m), 0);
                    if (frostBlades && frostContact is null && !m.Invulnerable && !splashMore.ContainsKey(id))
                        frostContact = new(
                            id, targetAt, session.ActorKey(id, m), 0);
                    // An area sweep hits neighbours too; only the struck target launches balls then, as for the player.
                    if (moltenStrike && direct && (!isArea || id == chieftain.TargetId || !targetSwept) && 
                        !m.Invulnerable)
                        moltenContacts.Add(ProjectileSession.Vector(targetAt));
                    hits.Add((id, m, applied, damage, HitCode(mitigated), targetAt, critical, stun, knockback));
                    if (!direct || !elementalHit || m.Invulnerable) continue;
                    int burstRadius = elementalRadiusBonus
                        ? ElementalHitRadius(elementalRadius, element, priorAilments) : elementalRadius;
                    int reach = Math.Max(burstRadius, splash?.Radius ?? 0);
                    if (reach <= 0) continue;
                    foreach (var (nearId, nearby) in player.Area.MonstersNear(targetAt, reach))
                    {
                        if (victims.Any(v => v.Id == nearId) || nearby is not { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false }) continue;
                        var nearAt = nearby.Walk.Position(now);
                        double distance = Dist(nearAt, targetAt);
                        if (distance > reach) continue;
                        victims.Add((nearId, nearby, nearAt));
                        if ((burstRadius <= 0 || distance > burstRadius) && splash is { } burstSplash)
                            splashMore[nearId] = burstSplash.More;
                    }
                }
                // A sweep without its target still launches from one hit, the one nearest the aim.
                if (isArea && moltenContacts.Count > 1)
                {
                    var aimed = ProjectileSession.Vector(aim);
                    moltenContacts = [moltenContacts.MinBy(at => (at - aimed).Length)];
                }
            }

            if (directContact && IsStaticStrike(gem.Effect) && !IsGatheringLightning(gem.Effect))
            {
                var attack = CaptureAreaAttack(player, skillId, admittedGem, AttackHand.Main, weapon, null,
                    factor, factor, "static strike beam") with { ProxyActor = (chieftain.Id, origin), MirageProxy = true };
                StartProxyStaticStrike(player, session, gem, attack, origin, () => true);
            }

            if (hasProjectiles && session.Active && (!frostBlades || frostContact is not null)
                && (!moltenStrike || moltenContacts.Count > 0)
                && (wildStrikeFollowup is null || wildStrikeContact is not null))
            {
                var use = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null, from: origin,
                    capturedSkill: wildStrikeFollowup, capturedArtVariation: chieftain.ArtVariation);
                var shot = (ProjectileOffense)use.Payload!;
                ProjectileActorKey? excluded = meleeExcludedId != 0 && player.Area.Monsters.TryGetValue(meleeExcludedId, out var exM)
                    ? session.ActorKey(meleeExcludedId, exM) : null;
                var mirageShot = shot with
                {
                    MirageSource = null,
                    Mirage = true,
                    CriticalTrigger = null,
                    ClientPredicted = false,
                    ActualCaster = playerStats,
                    ExcludedTarget = excluded,
                    AccuracyProfile = meleeExcludedId != 0 && shot.AccuracyProfile is { } projectileAccuracy
                        ? projectileAccuracy with { CannotBeEvaded = true } : shot.AccuracyProfile,
                    Leech = new(DamagePacket.Empty, DamagePacket.Empty, DamagePacket.Empty),
                    Hit = shot.Hit.Scale(factor),
                    AreaHit = shot.AreaHit?.Scale(factor),
                    HitProfileMore = shot.HitProfileMore * factor,
                    AilmentProfileMore = shot.AilmentProfileMore * factor,
                    Ignite = ScaleSnipeIgnite(shot.Ignite, factor),
                    Bleed = ScaleSnipeIgnite(shot.Bleed, factor),
                    Poison = ScaleSnipePoison(shot.Poison, factor),
                };
                var emitter = session.ActorKey(chieftain.Id, chieftain.Monster);
                var volley = use with { Payload = mirageShot, Emitter = emitter, ReturnAnchor = emitter, ReturnAnchorFallback = use.Origin };
                if (frostContact is { } contact)
                    volley = FrostBladesVolley(player, volley, skillStats, now, origin, aim, contact, more: 1);
                if (wildStrikeElement is { } wildElement && wildStrikeFollowup is { } wildSource
                    && wildStrikeContact is { Excluded: { } wildPrimary } strike)
                    ReleaseWildStrikeFollowup(player, session, volley, mirageShot, wildSource, playerStats, origin, wildPrimary, strike.At, wildElement);
                else if (moltenStrike)
                    EmitMoltenStrikeBallsLocked(player, session, skillId, gem, origin, aim, criticalRoll,
                        sequence: 0xffff, repeatsLeft: 0, releaseDelay: 0, repeatMore: 1, moltenContacts,
                        AreaRng(player), fifthAttack: false, cryExerted: false, otherWarcryExertions: 0,
                        rallyingDamage: null, ancestralExerted: false, prepared: volley);
                else
                    session.ReleaseNow(volley);
            }
        }

        foreach (var pkt in dotPackets)
            await Send(player, pkt, null);

        var deaths = new List<(uint Id, SpawnedMonster Monster)>();
        foreach (var (id, m, hit, damage, hitCode, targetAt, critical, stun, knockback) in hits)
        {
            ushort flags = MonsterHitFlags(blocked: false, critical: critical);
            byte kind = 0x03, angle = HitAngle(targetAt.X - origin.X, targetAt.Y - origin.Y);
            ApplyNativeKnockback(knockback, ref flags, ref kind, ref angle, out ushort speed, out ushort distance);
            await SendWorldRecord(player, chieftain.Id,
                InstanceProtocol.ActionHit(chieftain.Id, 0xffff, id,
                    flags: flags, kind: kind, code: hitCode, angle: angle, u3c: speed, u3e: distance),
                null);
            await NotifyMonsterHit(player, id, m, hit, damage,
                $"Tawhoa's Chosen ({gem.Name})", deaths: deaths, stun: stun);
        }
        foreach (var (id, m) in deaths)
            await MonsterKilled(player, id, m);
    }

    static void ClearTawhoasChosen(Player player)
    {
        if (!TawhoaStates.TryGetValue(player, out var state)) return;
        if (player.Area is not null)
        {
            foreach (var m in state.Active)
            {
                player.Area.Monsters.Remove(m.Id);
                player.MinionOrigins.TryRemove(m.Id, out _);
                player.RetiredCombatObjects.Add(m.Id);
            }
        }
        state.Active.Clear();
        state.Pending.Clear();
        TawhoaStates.Remove(player);
    }
}
