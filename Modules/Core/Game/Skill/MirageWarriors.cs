using GameServer.Core.Accounts;
using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;
using DamageModel = GameServer.Core.World.DamageModel;
using DamagePacket = GameServer.Core.World.DamagePacket;
using DamageType = GameServer.Core.World.DamageType;

/// <summary>
/// General's Cry (<c>GeneralsCry</c> / <c>GeneralsCryAltX</c> / <c>GeneralsCryAltY</c>, support half
/// <c>GeneralsCrySupport</c>): warcry that counts power from nearby enemies and corpses (<c>warcry_gain_mp_from_corpses</c>,
/// <c>warcry_count_power_from_enemies</c>), uses nearby corpses up to <c>maximum_number_of_spiritual_cry_warriors</c>
/// (5 base + gem quality + <c>generals_cry_maximum_warriors_+</c>), and summons non-blocking Mirage Warriors
/// (<c>Metadata/Monsters/MirageWarrior/MirageWarrior&lt;Class&gt;</c>, BuffVisuals 1215 <c>mirage_warrior_visual</c>).
/// Each Mirage Warrior rushes a nearby living enemy, executes a linked melee attack skill using the player's attack
/// stats scaled by <c>support_spiritual_cry_damage_+%_final</c> (-60%..-51%), and despawns once its attack finishes
/// or its <c>base_skill_effect_duration</c> (4.0–4.9 s scaled by duration modifiers) expires.
/// </summary>
public static partial class Game
{
    public const string GeneralsCrySupportEffect = "GeneralsCrySupport";
    public const string UniqueMirageWarriorsEffect = "UniqueMirageWarriors";
    const string VaalDoubleStrikeEffect = "VaalDoubleStrike";

    /// <summary>BuffDefinitions 1748 (<c>mirage_archer_mirage_display_buff</c>) with BuffVisuals 1215 (<c>mirage_warrior_visual</c>).</summary>
    const ushort MirageWarriorDisplayBuffRow = 1748;
    const ushort MirageWarriorVisualRow = 1215;

    /// <summary>MirageWarriorBase.ot sets <c>base_movement_velocity_+% = 50</c>; server walk estimate matches it.</summary>
    const double MirageWarriorBaseSpeedFactor = 1.5;
    const double MirageWarriorAggroRange = 80;
    const double MirageWarriorChannelLimit = 0.6;

    enum MirageWarriorPhase { Seeking, Attacking, Releasing, Done }

    sealed class MirageWarrior
    {
        public uint Id;
        public SpawnedMonster Monster = null!;
        public ushort LinkedSkillId;
        public (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) LinkedEffect;
        public SupportedGem LinkedGem = null!;
        public int ArtVariation;
        public double DamageFactor;
        public double SpawnedAt;
        public double ExpiresAt;
        public int ActiveLimit;
        public double? ActivatedAt;
        public bool Replaced;
        public MirageWarriorPhase Phase = MirageWarriorPhase.Seeking;
        public uint TargetId;
        public (int X, int Y)? WarcryAim;
        public double MoveOrderAt = double.NegativeInfinity;
        public double ContactAt;
        public double FinishAt;
        public int ContactsRemaining;
        public double ContactGap;
        public bool ContactStarted;
        public uint FirstStrikeTarget;
        public SkillCriticalRoll? AttackCritical;
        public CorruptingCryBlood? CorruptedBlood;
        public AttackHand Hand;
        public bool Channelled;
        public double ChannelInterval;
        public BladeFlurryChannel? Flurry;
        public ChargedDashChannel? Dash;
        public LacerateUse? Lacerate;
        public ShieldCrushUse? ShieldCrush;
        public double ShieldFallbackFraction;
        public bool Repeating;
        public object? Cry;
        public bool VaalDouble;
        public int ExertingWarcries;
    }

    sealed record RepeatingMirageRequest(ushort AttackSkillId, SupportedGem AttackGem,
        SupportedGem SourceGem, (int X, int Y) At, int Epoch, bool VaalDouble = false, double DamageMore = 1);

    sealed class MirageWarriorState(int epoch, object? rules)
    {
        public readonly int Epoch = epoch;
        public readonly object? Rules = rules;
        public readonly List<MirageWarrior> Warriors = [];
        public readonly List<RepeatingMirageRequest> PendingMirages = [];
        public object? LatestCry;
    }

    static readonly RuleTable<Player, MirageWarriorState> MirageWarriors = new();

    internal static bool IsGeneralsCryEffect(string? effectId) =>
        effectId is "GeneralsCry" or "GeneralsCryAltX" or "GeneralsCryAltY";

    internal static bool IsGeneralsCry(Player player, int effect) =>
        IsGeneralsCryEffect(SkillsFor(player).EffectId(effect));

    internal static bool IsGeneralsCrySupportEffect(string? effectId) =>
        effectId == GeneralsCrySupportEffect;

    static byte[] MirageWarriorDisplay(uint actor) =>
        InstanceEntities.AddBuff(actor, 1, MirageWarriorDisplayBuffRow, visual: MirageWarriorVisualRow, list: [0, 0, 0]);

    internal static byte[]? MirageWarriorPeerDisplay(Player owner, uint actor, uint recipient) =>
        MirageWarriors.TryGetValue(owner, out var state)
            && state.Warriors.Any(w => w.Id == actor)
            ? MirageWarriorDisplay(recipient) : null;

    /// <summary>General's Cry Mirage Warrior damage factor from <c>GeneralsCrySupport</c>'s <c>support_spiritual_cry_damage_+%_final</c>.</summary>
    public static double MirageWarriorDamageFactor(Player player, int cryLevel, int cryQuality)
    {
        int supportRow = SkillsFor(player).EffectRow(GeneralsCrySupportEffect);
        if (supportRow < 0) return 1;
        var stats = SkillsFor(player).EffectStats(supportRow, cryLevel, cryQuality);
        int pct = stats.Where(s => s.Item1 == Stat.SupportSpiritualCryDamagePlusPctFinal).Sum(s => s.Item2);
        return Math.Max(0, 1 + pct / 100.0);
    }

    // General's Cry is the warcry exerting its own Mirage Warriors. The hidden support carries
    // number_of_warcries_exerting_this_action = 1 in client data; fall back to the single source warcry if the row
    // is absent rather than treating the unset per-skill stat as zero.
    static int GeneralsCryExertingWarcries(Player player, SupportedGem cryGem)
    {
        int supportRow = SkillsFor(player).EffectRow(GeneralsCrySupportEffect);
        if (supportRow < 0) return 1;
        int count = SkillsFor(player).EffectStats(supportRow, cryGem.Level, cryGem.Quality)
            .Where(s => s.Item1 == Stat.NumberOfWarcriesExertingThisAction).Sum(s => s.Item2);
        return count > 0 ? count : 1;
    }

    /// <summary>
    /// Eligible melee attacks from the General's Cry host item, ordered by socket.
    /// Socketed gems share the cry's link group, and Doryani's Touch is granted by the host itself.
    /// Uses native <c>GeneralsCrySupport</c> compatibility rules (Melee &amp; Attack; excludes Cooldown, Triggered,
    /// Totem/Trap/Mine, Vaal, Spell, Instant, Reservation).
    /// </summary>
    public static List<(ushort Id, SupportedGem Gem, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) Effect)>
        GeneralsCryLinkedMeleeSkills(Player player, SupportedGem cryGem)
    {
        var result = new List<(ushort, SupportedGem, (ushort, int, string, int, int, uint))>();
        if (cryGem.Host == 0 || cryGem.Group < 0) return result;
        int supportRow = SkillsFor(player).EffectRow(GeneralsCrySupportEffect);
        var support = Supports.Of(supportRow);
        if (support is null) return result;
        var effects = GemSkillEffects(player).ToDictionary(g => g.Id);
        foreach (var source in PlayerSkillSourcesLocked(player)
            .Where(s => s.Active && s.Identity.Host == cryGem.Host
                && (s.SourceGem is not null || s.WornGrant is { EffectId: "DoryanisTouch" }))
            .OrderBy(s => s.Identity.Socket))
        {
            if (source.Effect == cryGem.Effect) continue;
            var linked = SupportedSkill(player, source.Id);
            if (!linked.RequirementsMet || source.SourceGem is not null && linked.Group != cryGem.Group) continue;
            if (Supports.Of(linked.Effect) is not { } target) continue;
            var types = target.Types.Concat(linked.Supports
                .Where(s => s.Effect.Row != supportRow)
                .SelectMany(s => s.Effect.Added)).ToHashSet();
            if (!GemSupports.Compatible(support, types, [], null)) continue;
            if (WeaponRestricted(player, linked.Effect) is not null) continue;
            if (GemSkillInstanceDisabled(player, linked.Effect, source.Id, triggered: true) is not null) continue;
            if (!SkillHitPlan.ForSkill(SkillsFor(player), linked.Effect, linked.Level, linked.Quality).CanHit) continue;
            if (effects.TryGetValue(source.Id, out var gemEffect))
                result.Add((source.Id, linked, gemEffect));
        }
        return result;
    }

    static string MirageCharacterClass(Player player) => VisualClassRow(player) switch
    {
        0 => "Marauder", 1 => "Witch", 2 => "Scion", 3 => "Ranger", 4 => "Duelist", 5 => "Shadow", _ => "Templar",
    };

    static MonsterCatalog.Variety? MirageWarriorVariety(Player player)
    {
        return Monsters.Find($"Metadata/Monsters/MirageWarrior/MirageWarrior{MirageCharacterClass(player)}")
            ?? Monsters.Find("Metadata/Monsters/MirageWarrior/MirageWarriorDuelist");
    }

    // Weapon trees can trade two warriors for faster cooldown recovery.
    static int MirageWarriorLimit(int baseMax, int playerBonus, int skillBonus) =>
        (int)Math.Clamp((baseMax > 0 ? baseMax : 5) + (long)playerBonus + skillBonus, 1, 20);

    /// <summary>
    /// Resolves General's Cry when its warcry finishes: counts warcry power from nearby enemies and corpses,
    /// selects up to the allowed number of nearby corpses, and spawns non-blocking Mirage Warriors.
    /// </summary>
    public static Task<int> GeneralsCryReleased(Player player, ushort crySkillId, (int X, int Y) at, int radius, int epoch) =>
        GeneralsCryReleased(player, crySkillId, at, radius, epoch, mirageBlood: null, aim: null);

    static async Task<int> GeneralsCryReleased(Player player, ushort crySkillId, (int X, int Y) at, int radius, int epoch,
        CorruptingCryBlood? mirageBlood, (int X, int Y)? aim)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || !player.ProjectileActive(epoch) || player.PlayerLife == 0)
            return 0;
        var cryGem = SupportedSkill(player, crySkillId);
        if (!IsGeneralsCry(player, cryGem.Effect)) return 0;
        var linked = GeneralsCryLinkedMeleeSkills(player, cryGem);
        if (linked.Count == 0)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} General's Cry: no eligible linked melee attack skill");
            return 0;
        }
        if (MirageWarriorVariety(player) is not { Supported: true } variety) return 0;

        var playerStats = CharacterPlayerStats(player);
        int Own(uint key) => GolemStat(cryGem.Stats, key);
        int PlayerStat(uint key) => playerStats.GetValueOrDefault(key);

        int maxWarriors = MirageWarriorLimit(Own(Stat.MaximumNumberOfSpiritualCryWarriors),
            PlayerStat(Stat.GeneralsCryMaximumWarriorsPlus), Own(Stat.GeneralsCryMaximumWarriorsPlus));
        int perFive = Own(Stat.SpiritualCryDoublesSummonedPer5MP) is > 0 and var p5 ? p5 : 2;
        double duration = Math.Max(0.5, SkillDurationModifiers.Seconds(
            Own(Stat.BaseSkillEffectDuration) is > 0 and var baseDur ? baseDur : 4000,
            PlayerStat, Own, DurationKinds(player, cryGem.Effect)));
        double damageFactor = MirageWarriorDamageFactor(player, cryGem.Level, cryGem.Quality);
        int exertingWarcries = GeneralsCryExertingWarcries(player, cryGem);
        int extraMovePct = PlayerStat(Stat.SpiritualCryDoubleMovementVelocityPlusPct) + Own(Stat.SpiritualCryDoubleMovementVelocityPlusPct);
        double speedFactor = MirageWarriorBaseSpeedFactor * Math.Max(0.25, 1 + extraMovePct / 100.0);

        List<(int X, int Y)> spawnPoints;
        int power = 0;
        {
            if (!CurrentGameRules || player.Closed || player.LeavingArea || !player.ProjectileActive(epoch) || player.PlayerLife == 0)
                return 0;
            double now = ProjectileWorldTime(player);
            var corpsePool = new List<(uint Id, SpawnedMonster Corpse)>();
            MonsterSkills.CollectCorpsesNear(player.Area, at, radius, now, corpsePool);
            var nearbyCorpses = new List<(uint Key, SpawnedMonster Monster, (int X, int Y) At)>();
            for (int ci = 0; ci < corpsePool.Count; ci++)
            {
                var (cid, corpse) = corpsePool[ci];
                if (!IsCorpse(corpse)) continue;
                var cat = corpse.Walk.Position(now);
                if (Dist(cat, at) <= radius) nearbyCorpses.Add((cid, corpse, cat));
            }
            if (nearbyCorpses.Count == 0)
            {
                Console.WriteLine($"[gateway] {player.Connection.Remote} General's Cry: no usable corpses within {radius} cells");
                return 0;
            }
            nearbyCorpses.Sort((a, b) =>
            {
                int cmp = Dist(a.At, at).CompareTo(Dist(b.At, at));
                return cmp != 0 ? cmp : a.Key.CompareTo(b.Key);
            });
            power = WarcryPowerAt(player, at, radius, now, "GeneralsCry", playerStats, nearbyAllies: 0, own: cryGem.Stats);
            // At least 1 Mirage Warrior when a corpse is available; +perFive per 5 Power, capped by maxWarriors and corpses.
            int wanted = Math.Clamp(Math.Max(1, power / 5 * perFive), 1, maxWarriors);
            spawnPoints = nearbyCorpses.Take(wanted).Select(e => e.At).ToList();
        }

        var rules = CombatLifetime;
        var releaseState = MirageWarriorStateOfLocked(player);
        var cry = new object();
        releaseState.LatestCry = cry;
        var looks = Looks(player, ItemsOf(player));
        var extraStats = new (uint Key, int Value)[]
        {
            (Stat.HideMiniLifeBar, 1),
        };
        var movement = new MonsterMovement { SpeedFactor = speedFactor, ThroughBodies = true };
        byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
        int spawned = 0;

        bool Current() => CurrentGameRules && ReferenceEquals(CombatLifetime, rules)
            && MirageWarriors.TryGetValue(player, out var state) && ReferenceEquals(state, releaseState)
            && !player.Closed && !player.LeavingArea && player.ProjectileActive(epoch) && player.PlayerLife > 0;
        double spawnTime = AreaTime(player) + 0.3;
        for (int i = 0; i < spawnPoints.Count; i++)
        {
            while (Current() && AreaTime(player) < spawnTime) await AreaDelay(player, 0.016);
            if (!Current()) break;
            spawnTime = AreaTime(player) + 0.2;
            var spawnAt = spawnPoints[i];
            if (!player.Layout.WalkableFor(spawnAt.X, spawnAt.Y, 0)) spawnAt = at;
            var (linkedId, linkedGem, linkedEffect) = linked[i % linked.Count];
            var actorSkill = BuildMirageWarriorSkill(player, linkedId, linkedGem, out int artVariation);
            MirageWarrior? warrior = null;
            uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal,
                spawnAt.X, spawnAt.Y, friendly: true, log: false, scripted: true, nonBlocking: true,
                placement: MonsterPlacement.Established, movement: movement,
                extraStats: extraStats, ownedLooks: looks,
                ownedSkills: actorSkill is null ? [] : [actorSkill],
                ownedCurrent: Current,
                owned: (actorId, actor) =>
                {
                    double now = ProjectileWorldTime(player);
                    actor.NoRewards = true;
                    actor.EntranceGrace = true;
                    actor.Attack = null;
                    warrior = new MirageWarrior
                    {
                        Id = actorId,
                        Monster = actor,
                        LinkedSkillId = linkedId,
                        LinkedEffect = linkedEffect,
                        LinkedGem = linkedGem,
                        ArtVariation = artVariation,
                        DamageFactor = damageFactor,
                        SpawnedAt = now,
                        ExpiresAt = now + duration,
                        ActiveLimit = maxWarriors,
                        Cry = cry,
                        CorruptedBlood = mirageBlood,
                        WarcryAim = aim,
                        Channelled = SkillsFor(player).IsChannelled(linkedGem.Effect),
                        ExertingWarcries = exertingWarcries,
                    };
                    releaseState.Warriors.Add(warrior);
                });
            if (id == 0 || warrior is null) continue;
            spawned++;
            await SendWorldRecord(player, id, MirageWarriorDisplay(id),
                $"0x01c1 mirage warrior 0x{id:x} visual", still: Current);
        }

        Console.WriteLine($"[gateway] {player.Connection.Remote} General's Cry: {power} power, "
            + $"summoned {spawned} Mirage Warrior(s) ({duration:0.0}s, {damageFactor:0.##}x damage) using {linked[0].Effect.Name}");
        return spawned;
    }

    static GrantedSkill? BuildMirageWarriorSkill(Player player, ushort linkedId, SupportedGem linkedGem, out int projectileArt)
    {
        var merged = SupportedStats(player, linkedId);
        var catalog = SkillsFor(player);
        uint artKey = Stat.SkillArtVariation;
        int rawArt = merged.GetValueOrDefault(artKey);
        projectileArt = SentSkillStat(player, linkedId, artKey, linkedGem.Effect)
            ?? SkillArtBase.Variation(catalog, linkedGem.Effect, WornSkillArt(player, linkedGem.SourceGem?.TypeHash ?? 0), rawArt);
        int actorArt = SkillArtBase.ProxyVariation(catalog, linkedGem.Effect, projectileArt, rawArt);
        var stats = merged.Select(kv => (kv.Key, kv.Value));
        if (actorArt != rawArt) stats = stats.Where(kv => kv.Key != artKey).Append((artKey, actorArt));
        return catalog.FindByRow(linkedId, linkedGem.Effect, linkedGem.Level, [.. stats]);
    }

    static MirageWarriorState MirageWarriorStateOfLocked(Player player)
    {
        if (MirageWarriors.TryGetValue(player, out var state)
            && state.Epoch == player.ProjectileEpoch && ReferenceEquals(state.Rules, CombatLifetime))
            return state;
        MirageWarriors.Remove(player);
        MirageWarriors.Add(player, state = new(player.ProjectileEpoch, CombatLifetime));
        return state;
    }

    /// <summary>Death, area change or combat retirement: drops Mirage Warriors and queues removals.</summary>
    internal static void MirageWarriorsRetire(Player player)
    {
        if (!MirageWarriors.TryGetValue(player, out var state)) return;
        foreach (var w in state.Warriors)
        {
            player.Area.Monsters.Remove(w.Id);
            player.MinionOrigins.TryRemove(w.Id, out _);
            player.RetiredCombatObjects.Add(w.Id);
        }
        state.Warriors.Clear();
        MirageWarriors.Remove(player);
    }

    static async Task DespawnMirageWarriors(Player player)
    {
        List<uint> remove = [];
        if (!MirageWarriors.TryGetValue(player, out var state)) return;
        MirageWarriors.Remove(player);
        for (int i = state.Warriors.Count - 1; i >= 0; i--)
        {
            var w = state.Warriors[i];
            state.Warriors.RemoveAt(i);
            player.Area.Monsters.Remove(w.Id);
            player.MinionOrigins.TryRemove(w.Id, out _);
            remove.Add(w.Id);
        }
        foreach (uint id in remove)
            await SendWorldRemoval(player, id, $"0x02bd mirage warrior 0x{id:x} replaced");
    }

    /// <summary>
    /// Steps active Mirage Warriors at game time <paramref name="now"/>: acquires the strongest nearby enemies, rushes into melee reach, executes the linked melee attack skill using player stats + General's Cry
    /// damage scaling, and despawns warriors after attacking or when expired.
    /// </summary>
    // S-431 (UniqueMirageWarriors / The Saviour): queues a repeating Reflection copying the critting attack skill.
    public static bool QueueSaviourReflectionLocked(Player player, ushort attackSkillId, SupportedGem attackGem,
        SupportedGem reflectionGem, (int X, int Y) at)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PlayerLife == 0 || InTown(player))
            return false;
        if (attackSkillId == 0 || attackGem.Effect < 0) return false;
        var skills = SkillsFor(player);
        if (!skills.IsAttack(attackGem.Effect)) return false;
        if (Supports.Of(attackGem.Effect) is { } target
            && (target.Types.Contains(5) || target.Types.Contains(6) || target.Types.Contains(15) || target.Types.Contains(16)))
            return false; // exclude totem/trap/mine/vaal
        var state = MirageWarriorStateOfLocked(player);
        state.PendingMirages.Add(new(attackSkillId, attackGem, reflectionGem, at, player.ProjectileEpoch));
        return true;
    }

    static void QueueVaalDoubleLocked(Player player, ushort skillId, SupportedGem gem, (int X, int Y) at, double damageMore)
    {
        var state = MirageWarriorStateOfLocked(player);
        int count = Math.Clamp(gem.Stats.GetValueOrDefault(Stat.NumberOfMonstersToSummon), 0, 8);
        for (int i = 0; i < count; i++)
            state.PendingMirages.Add(new(skillId, gem, gem, at, player.ProjectileEpoch, VaalDouble: true, damageMore));
    }

    static async Task DrainRepeatingMirages(Player player, double now)
    {
        if (!MirageWarriors.TryGetValue(player, out var state) || state.PendingMirages.Count == 0) return;
        RepeatingMirageRequest[] pending = [.. state.PendingMirages];
        state.PendingMirages.Clear();
        var rules = CombatLifetime;
        var looks = Looks(player, ItemsOf(player));
        var extraStats = new (uint Key, int Value)[] { (Stat.HideMiniLifeBar, 1) };
        byte level = (byte)Math.Clamp(player.Pools.Level, 1, 100);
        var playerStats = CharacterPlayerStats(player);
        int PlayerStat(uint k) => playerStats.GetValueOrDefault(k);
        var effects = GemSkillEffects(player).ToDictionary(g => g.Id);

        foreach (var req in pending)
        {
            bool Current() => CurrentGameRules && ReferenceEquals(CombatLifetime, rules)
                && !player.Closed && !player.LeavingArea && player.ProjectileActive(req.Epoch) && player.PlayerLife > 0;
            if (!Current()) break;

            var variety = req.VaalDouble
                ? Monsters.Find($"Metadata/Monsters/Clone/{MirageCharacterClass(player)}Clone")
                : MirageWarriorVariety(player);
            if (variety is not { Supported: true }) continue;

            int Own(uint k) => GolemStat(req.SourceGem.Stats, k);
            int limit = req.VaalDouble
                ? Math.Clamp(Own(Stat.MaximumNumberOfSummonedDoubles), 1, 8)
                : Math.Clamp(Own(Stat.MaximumNumberOfMirageWarriors) is > 0 and var cap ? cap : 2, 1, 10);
            double duration = SkillDurationModifiers.Seconds(
                Own(Stat.BaseSkillEffectDuration) is > 0 and var dur ? dur : 10_000,
                PlayerStat, Own, DurationKinds(player, req.SourceGem.Effect));
            if (!req.VaalDouble) duration = Math.Max(.5, duration);
            if (duration <= 0) continue;
            int dmgPct = Own(Stat.SkillUsedByMirageWarriorDamagePlusPctFinal);
            double damageFactor = req.VaalDouble ? req.DamageMore : Math.Max(0, 1 + (dmgPct != 0 ? dmgPct : -50) / 100.0);
            double speedFactor = req.VaalDouble ? Math.Max(.01, 1 + Own(Stat.DoublesHaveMovementSpeedPlusPct) / 100d)
                : MirageWarriorBaseSpeedFactor;
            var movement = new MonsterMovement { SpeedFactor = speedFactor, ThroughBodies = true };
            string label = req.VaalDouble ? "Vaal Double Strike double" : "saviour reflection";

            List<uint> replaced = [];
            var repeating = state.Warriors.Where(w => w.Repeating && w.VaalDouble == req.VaalDouble && w.ExpiresAt > now)
                .OrderBy(w => w.SpawnedAt).ToList();
            if (!req.VaalDouble && repeating.Count(w => w.LinkedGem.Effect == req.AttackGem.Effect) >= limit) continue;
            while (repeating.Count >= limit)
            {
                var oldest = req.VaalDouble ? repeating[0] : repeating.First(w => w.LinkedGem.Effect != req.AttackGem.Effect);
                repeating.Remove(oldest);
                state.Warriors.Remove(oldest);
                player.Area.Monsters.Remove(oldest.Id);
                player.MinionOrigins.TryRemove(oldest.Id, out _);
                replaced.Add(oldest.Id);
            }
            foreach (uint oldId in replaced)
                await SendWorldRemoval(player, oldId, $"0x02bd {label} 0x{oldId:x} replaced");

            var spawnAt = player.Layout.WalkableFor(req.At.X, req.At.Y, 0) ? req.At : player.Walk.Position(now);
            var actorSkill = BuildMirageWarriorSkill(player, req.AttackSkillId, req.AttackGem, out int artVariation);
            var linkedEffect = effects.TryGetValue(req.AttackSkillId, out var eff)
                ? eff : (req.AttackSkillId, req.AttackGem.Effect, SkillsFor(player).EffectId(req.AttackGem.Effect) ?? "Attack",
                    req.AttackGem.Level, req.AttackGem.Quality, req.AttackGem.SourceGem?.TypeHash ?? 0u);
            MirageWarrior? warrior = null;
            uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal,
                spawnAt.X, spawnAt.Y, friendly: true, log: false, scripted: true, nonBlocking: true,
                placement: MonsterPlacement.Established, movement: movement,
                extraStats: extraStats, ownedLooks: looks,
                ownedSkills: actorSkill is null ? [] : [actorSkill],
                ownedCurrent: Current,
                owned: (actorId, actor) =>
                {
                    double spawnNow = ProjectileWorldTime(player);
                    actor.NoRewards = true;
                    actor.EntranceGrace = true;
                    actor.Attack = null;
                    warrior = new MirageWarrior
                    {
                        Id = actorId,
                        Monster = actor,
                        LinkedSkillId = req.AttackSkillId,
                        LinkedEffect = linkedEffect,
                        LinkedGem = req.AttackGem,
                        ArtVariation = artVariation,
                        DamageFactor = damageFactor,
                        SpawnedAt = spawnNow,
                        ExpiresAt = spawnNow + duration,
                        Channelled = SkillsFor(player).IsChannelled(req.AttackGem.Effect),
                        Repeating = true,
                        VaalDouble = req.VaalDouble,
                        // Repeating mirages (The Saviour's Reflections and Vaal doubles) are not summoned by an
                        // exerting warcry and never inherit General's Cry exertion.
                        ExertingWarcries = 0,
                    };
                    MirageWarriorStateOfLocked(player).Warriors.Add(warrior);
                });
            if (id != 0 && warrior is not null)
                await SendWorldRecord(player, id, MirageWarriorDisplay(id),
                    $"0x01c1 {label} 0x{id:x} visual", still: Current);
        }
    }

    public static async Task MirageWarriorsTick(Player player, double now)
    {
        await DrainRepeatingMirages(player, now);
        List<uint> toDespawn = [];
        List<(uint Id, byte[] Packet, string? Log)> actions = [];
        List<(MirageWarrior Warrior, bool FollowUp)> toStrike = [];
        List<MirageWarrior> toReleaseChannel = [];
        bool retireAll = false;

        {
            if (!MirageWarriors.TryGetValue(player, out var state) || state.Warriors.Count == 0) return;
            if (!CurrentGameRules || !ReferenceEquals(state.Rules, CombatLifetime)
                || state.Epoch != player.ProjectileEpoch || player.Closed || player.LeavingArea || player.PlayerLife == 0)
            {
                retireAll = true;
            }
            else if (player.Paused) return;
            else
            {
                var weapon = WeaponFor(player);
                bool replaced = false;
                for (int i = 0; i < state.Warriors.Count; i++)
                {
                    var w = state.Warriors[i];
                    if (w.Replaced) continue;
                    // Expiry caps the channel. Finish the earned release before retiring its actor.
                    bool finishingChannel = w.Channelled && w.Phase is MirageWarriorPhase.Attacking or MirageWarriorPhase.Releasing;
                    if (w.Phase == MirageWarriorPhase.Done || now >= w.ExpiresAt && !finishingChannel
                        || !player.Area.Monsters.TryGetValue(w.Id, out var held) || !ReferenceEquals(held, w.Monster))
                    {
                        player.Area.Monsters.Remove(w.Id);
                        player.MinionOrigins.TryRemove(w.Id, out _);
                        toDespawn.Add(w.Id);
                        state.Warriors.RemoveAt(i--);
                        continue;
                    }

                    var here = w.Monster.Walk.Position(now);
                    if (w.Phase == MirageWarriorPhase.Seeking)
                    {
                        bool melee = MeleeAttack(player, w.LinkedEffect.Effect);
                bool rangedChannelStart = w.Channelled
                    && (IsBladeFlurry(player, w.LinkedGem.Effect) || IsChargedDash(player, w.LinkedGem.Effect));
                var target = rangedChannelStart
                    ? PickMirageWarriorTargetLocked(player, here, w.TargetId, now, melee, requireSight: true)
                    : null;
                bool visibleChannelTarget = target is not null;
                target ??= PickMirageWarriorTargetLocked(player, here, w.TargetId, now, melee);
                        if (target is not { } picked)
                        {
                            if (w.WarcryAim is { } destination && here != destination && now - w.MoveOrderAt >= 0.25)
                            {
                                var goal = w.Monster.Walk.Order(destination.X, destination.Y, now);
                                w.MoveOrderAt = now;
                                if (goal != here)
                                    actions.Add((w.Id, InstanceProtocol.ActionStarted(w.Id, here.X, here.Y,
                                        goal.X, goal.Y, 0x2909, 0xffff, player.MonsterOrderFlags), null));
                            }
                            continue;
                        }
                        w.TargetId = picked.Id;
                        if (!w.Repeating && w.ActivatedAt is null)
                        {
                            w.ActivatedAt = now;
                            var older = state.Warriors.Where(other => other != w && !other.Repeating && !other.Replaced
                                && other.Phase != MirageWarriorPhase.Done && other.ExpiresAt > now
                                && other.ActivatedAt is not null)
                                .OrderBy(other => other.ActivatedAt).ThenBy(other => other.SpawnedAt).ToList();
                            int excess = older.Count + 1 - w.ActiveLimit;
                            for (int j = 0; j < excess; j++)
                            {
                                var prior = older[j];
                                prior.Replaced = true;
                                replaced = true;
                                player.Area.Monsters.Remove(prior.Id);
                                player.MinionOrigins.TryRemove(prior.Id, out _);
                                toDespawn.Add(prior.Id);
                            }
                        }

                        double reach = MirageWarriorReach(player, w, weapon, picked.Monster);
                        double dist = Dist(here, picked.At);
                        bool canWarp = dist > reach && IsConsecratedPath(SkillsFor(player).EffectId(w.LinkedGem.Effect))
                            && MirageConsecratedPath(player, w.LinkedGem, here, picked.At, picked.Id, now).Landing != here;
                        bool canCharge = SkillsFor(player).EffectId(w.LinkedGem.Effect) == "ShieldCharge"
                            && ShieldWeapon(player, w.LinkedSkillId) is not null
                            && MeleeArcSight(player, here, picked.At);
                        if (rangedChannelStart ? visibleChannelTarget : dist <= reach || canWarp || canCharge)
                        {
                            w.Phase = MirageWarriorPhase.Attacking;
                            w.Monster.Walk.Cancel(now);
                            var skill = SupportedSkill(player, w.LinkedSkillId);
                            w.Hand = skill.Stats.GetValueOrDefault(Stat.SkillDoubleHitsWhenDualWielding) != 0
                                && SelectAttackHand(player, w.LinkedSkillId, 0) == AttackHand.Both
                                ? AttackHand.Both : AttackHand.Main;
                            double attackSeconds = Math.Max(0.15, AttackSecondsForHand(player, w.LinkedSkillId, w.Hand, startingPair: false, selfUsed: false));
                            double contact = GemAttackContactDelay(player, w.LinkedGem.Effect, attackSeconds, out var contactClip, out _);
                            if (w.Channelled)
                            {
                                double interval = Math.Max(0.1, SupportedChannelSeconds(player, w.LinkedSkillId) ?? attackSeconds);
                                w.ChannelInterval = interval;
                                w.AttackCritical = null;
                                w.Flurry = IsBladeFlurry(player, skill.Effect)
                                    ? new(skill, w.LinkedSkillId, 0, 0, player.ProjectileEpoch, 0, 0xffff, picked.At,
                                        BladeFlurryMaxStages(skill.Stats, CharacterPlayerStats(player)), false, player.Area, null)
                                    : null;
                                if (IsChargedDash(player, skill.Effect))
                                {
                                    int travel = ActorScale.Saturate((long)skill.Stats.GetValueOrDefault(Stat.SkillTravelDistancePlusPct)
                                        + PlayerStat(player, Stat.SkillTravelDistancePlusPct));
                                    w.Dash = new(skill, w.LinkedSkillId, 0xffff, 0, 0, player.ProjectileEpoch, 0, now, here, picked.At, travel, w.AttackCritical);
                                    toStrike.Add((w, false)); // Opening wave, before the first paid interval.
                                }
                                w.ContactAt = w.Dash is null ? now + Math.Min(0.1, interval * 0.5) : now + interval;
                                w.FinishAt = Math.Min(w.ExpiresAt, now + MirageWarriorChannelLimit);
                            }
                            else
                            {
                                var effect = SkillsFor(player).EffectId(w.LinkedGem.Effect);
                                w.Lacerate = LacerateEffect(effect)
                                    ? StartLacerate(player, skill, w.LinkedSkillId, here, picked.At,
                                        SelectAttackHand(player, w.LinkedSkillId, 0), now, radiusMore: 1)
                                    : null;
                                w.ShieldCrush = SkillsFor(player)
                                    .ActionHash(w.LinkedGem.Effect) == ShieldCrushWaves.Action
                                    ? StartMirageShieldCrush(player, skill, here, picked.At, now, attackSeconds)
                                    : null;
                                if (w.ShieldCrush is { } shield)
                                {
                                    w.ContactsRemaining = 3;
                                    w.ShieldFallbackFraction = contact / attackSeconds;
                                    contact = shield.DueAtFor(0, w.ShieldFallbackFraction) - now;
                                }
                                else if (w.Lacerate is { } slash)
                                {
                                    w.ContactsRemaining = 2;
                                    contact = slash.DueAt - now;
                                    w.ContactGap = slash.LastContactAt - slash.DueAt;
                                }
                                else
                                {
                                    w.ContactsRemaining = SkillMultiStrike.StrikeCount(effect,
                                        skill.Stats.GetValueOrDefault(Stat.BaseSkillNumberOfAdditionalHits),
                                        immediate: false, channelled: false, spell: false, wave: false);
                                    if (w.ContactsRemaining > 1)
                                        w.ContactGap = GemAttackStrikeGap(player, contactClip).Gap * attackSeconds;
                                }
                                if (canCharge)
                                {
                                    contact = 0;
                                    w.ContactsRemaining = 1;
                                }
                                w.AttackCritical = CaptureSkillCriticalRoll(player, w.LinkedSkillId);
                                w.ContactAt = now + contact;
                                double lastContact = w.ShieldCrush is { } waves
                                    ? waves.DueAtFor(2, w.ShieldFallbackFraction) - now
                                    : contact + (w.ContactsRemaining - 1) * w.ContactGap;
                                w.FinishAt = Math.Min(w.ExpiresAt, now + Math.Max(attackSeconds, lastContact + 0.05));
                            }
                            actions.Add((w.Id, InstanceProtocol.ActionStarted(w.Id, here.X, here.Y,
                                picked.At.X, picked.At.Y, w.LinkedSkillId, 0xffff, player.MonsterOrderFlags,
                                targetObjectId: picked.Id),
                                $"0x01ab mirage warrior 0x{w.Id:x} uses {w.LinkedEffect.Name} on 0x{picked.Id:x}"));
                        }
                        else if (now - w.MoveOrderAt >= 0.25)
                        {
                            w.Monster.Walk.Order(picked.At.X, picked.At.Y, now);
                            w.MoveOrderAt = now;
                            actions.Add((w.Id, InstanceProtocol.ActionStarted(w.Id, here.X, here.Y,
                                picked.At.X, picked.At.Y, 0x2909, 0xffff, player.MonsterOrderFlags), null));
                        }
                    }
                    else if (w.Phase == MirageWarriorPhase.Attacking)
                    {
                        if (w.Channelled)
                        {
                            if (now < w.FinishAt && now >= w.ContactAt)
                            {
                                w.ContactAt = now + w.ChannelInterval;
                                toStrike.Add((w, false));
                            }
                            if (now >= w.FinishAt)
                            {
                                w.ContactStarted = false;
                                if (w.Flurry is { Stages: > 0 } flurry)
                                {
                                    w.Phase = MirageWarriorPhase.Releasing;
                                    w.FinishAt = now + .13 + flurry.Stages * .025;
                                    toReleaseChannel.Add(w);
                                    actions.Add((w.Id, InstanceProtocol.ChannelFinished(w.Id, 0xffff), null));
                                }
                                else if (w.Dash is not null)
                                {
                                    w.Phase = MirageWarriorPhase.Releasing;
                                    w.FinishAt = now + .4;
                                    toReleaseChannel.Add(w);
                                }
                                else
                                {
                                    w.Phase = w.Repeating && now < w.ExpiresAt ? MirageWarriorPhase.Seeking : MirageWarriorPhase.Done;
                                    actions.Add((w.Id, InstanceProtocol.ActionEnded(w.Id), null));
                                }
                            }
                        }
                        else
                        {
                            if (w.ContactsRemaining > 0 && now >= w.ContactAt)
                            {
                                toStrike.Add((w, w.ContactStarted));
                                w.ContactStarted = true;
                                w.ContactsRemaining--;
                                if (w.ShieldCrush is { } waves && w.ContactsRemaining > 0)
                                    w.ContactAt = waves.DueAtFor(3 - w.ContactsRemaining, w.ShieldFallbackFraction);
                                else w.ContactAt += w.ContactGap;
                            }
                            if (w.ContactsRemaining == 0 && now >= w.FinishAt)
                            {
                                if (IsTrarthusChainHook(SkillsFor(player).EffectId(w.LinkedGem.Effect))
                                    && ProjectilesFor(player).HasTrarthusLinks(w.Id))
                                {
                                    w.Phase = MirageWarriorPhase.Releasing;
                                    w.FinishAt = w.ExpiresAt;
                                }
                                else w.Phase = w.Repeating && now < w.ExpiresAt
                                    ? MirageWarriorPhase.Seeking : MirageWarriorPhase.Done;
                                w.ContactStarted = false;
                                actions.Add((w.Id, InstanceProtocol.ActionEnded(w.Id), null));
                            }
                        }
                    }
                    else if (w.Phase == MirageWarriorPhase.Releasing
                        && (now >= w.FinishAt || IsTrarthusChainHook(SkillsFor(player).EffectId(w.LinkedGem.Effect))
                            && !ProjectilesFor(player).HasTrarthusLinks(w.Id)))
                    {
                        w.Flurry = null;
                        w.Dash = null;
                        w.Phase = w.Repeating && now < w.ExpiresAt ? MirageWarriorPhase.Seeking : MirageWarriorPhase.Done;
                    }
                }
                if (replaced) state.Warriors.RemoveAll(w => w.Replaced);
            }
        }

        if (retireAll)
        {
            await DespawnMirageWarriors(player);
            return;
        }

        foreach (var (id, packet, log) in actions)
            if (!toDespawn.Contains(id))
                await SendWorldRecord(player, id, packet, log);

        foreach (var (warrior, followUp) in toStrike)
            await ExecuteMirageWarriorHit(player, warrior, followUp);
        foreach (var warrior in toReleaseChannel)
            await ExecuteMirageWarriorHit(player, warrior, followUp: false, releaseChannel: true);

        foreach (uint id in toDespawn)
            await SendWorldRemoval(player, id, $"0x02bd mirage warrior 0x{id:x} vanishes");
    }

    static ShieldCrushUse StartMirageShieldCrush(Player player, SupportedGem gem, (int X, int Y) from,
        (int X, int Y) aim, double now, double attackSeconds)
    {
        var stats = SkillAreaStats(player, gem.Stats, gem.Effect);
        var waves = ShieldCrushWaves.At(from, aim, stats.GetValueOrDefault, radiusMore: 1);
        var actor = VisualClassFor(player);
        string ao = PlayerAnimatedObject(actor);
        var animation = Animations.ActAnimationEvents(ao, AnimationWeaponProfileFor(player), "ShieldBash", "wave");
        return new(waves, reversed: actor.IntegerId == (int)CharacterClass.Templar, now, attackSeconds, animation);
    }

    static ConsecratedPathUse MirageConsecratedPath(Player player, SupportedGem gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, double now)
    {
        int radius = SkillRadius(player, gem.Stats, spell: false, gem.Effect);
        const uint range = Stat.HolyPathTeleportRangePlusPct;
        int increased = ActorScale.Saturate((long)gem.Stats.GetValueOrDefault(range) + PlayerStat(player, range));
        return PlanConsecratedPath(player, from, aim, targetId, radius, increased, now);
    }

    static void ReleaseMirageChargedDashWave(Player player, ProjectileSession session, MirageWarrior warrior,
        ChargedDashChannel dash, SupportedGem gem, SkillCatalog.Unarmed weapon, SkillCriticalRoll critical,
        (int X, int Y) origin, double now, double factor, bool release)
    {
        var path = dash.Path;
        bool opening = !release && !warrior.ContactStarted;
        if (opening) warrior.ContactStarted = true;
        double previous = path.Distance;
        double advance = Math.Max(0, now - dash.At) * warrior.Monster.Walk.Speed * ChargedDashMovement(gem.Stats);
        path.Advance(dash.Aim, advance, player.Layout, player.Barrier);
        dash.At = now;
        if (!release && !opening && path.Distance > previous) dash.Stages++;
        if (!release && !opening && (++dash.PaidSteps & 1) != 0) return;

        if (release)
        {
            var finished = InstanceProtocol.ChannelFinished(warrior.Id, dash.Sequence);
            bool moves = SkillsFor(player).IsMovement(gem.Effect);
            var landing = moves
                ? path.Landing(player.Layout, player.Barrier, player.Blockers, Math.Max(0, LivingCollision.Size(warrior.Monster)))
                : origin;
            if (moves) warrior.Monster.Walk.Teleport(landing.X, landing.Y, now);
            session.World(warrior.Id, [.. finished, .. InstanceProtocol.Teleport(warrior.Id, landing.X, landing.Y)]);
        }

        var wave = CaptureChargedDashWave(dash);
        var stats = SkillAreaStats(player, gem.Stats, gem.Effect);
        int scale = 100 + SkillArea.RadiusPercent(stats.GetValueOrDefault, spell: false);
        int final = stats.GetValueOrDefault(Stat.ChargedDashAreaOfEffectRadiusPlusOfFinalExplosion) + (release ? 5 : 0);
        double more = factor * ChargedDashDamage(gem.Stats, release, wave.Stopped, wave.Stages).Hit;
        var attack = CaptureAreaAttack(player, warrior.LinkedSkillId, gem, warrior.Hand, weapon, null, more, factor, "Charged Dash")
            with { ProxyActor = (warrior.Id, origin), MirageProxy = true };
        var struck = new HashSet<uint>();
        bool Current() => session.Active && player.PlayerLife > 0 && !warrior.Replaced && !player.Closed && !player.LeavingArea;
        for (int i = 0; i < wave.Points.Length; i++)
        {
            var centre = wave.Points[i];
            int radius = ChargedDashRadius(wave.Progress, scale, i == wave.Points.Length - 1 ? final : 0);
            if (radius <= 0) continue;
            session.ScheduleContact(ProjectileRuntime.Time(now + i * ChargedDashWaveStep), Current, () =>
            {
                var hit = AreaSkillHitForUse(RuthlessUse.None, player, warrior.LinkedSkillId, warrior.LinkedEffect, centre, centre,
                    immediate: true, sequence: dash.Sequence, criticalRoll: critical, radiusOverride: radius, once: struck,
                    triggeredCurrent: Current, targetFilter: (id, at) => player.Area.Monsters.TryGetValue(id, out var target)
                        && !target.WorldHidden && MeleeArcSight(player, centre, at),
                    scheduledSession: session,
                    retainedAttack: attack, allowMeleeSplash: false, nearbyOnly: true);
                if (!hit.IsCompleted) throw new InvalidOperationException("A scheduled Charged Dash wave must not yield.");
                hit.GetAwaiter().GetResult();
            });
        }
    }

    static void ScheduleMirageGroundSlam(Player player, ProjectileSession session, MirageWarrior warrior,
        SupportedGem gem, SkillCatalog.Unarmed weapon, SkillCriticalRoll critical, (int X, int Y) from,
        (int X, int Y) aim, double now, double factor)
    {
        int radius = SkillRadius(player, gem.Stats, spell: false, gem.Effect);
        double length = GroundSlamWave.Length(radius, gem.Stats.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus));
        double angle = GroundSlamWave.HalfAngle(gem.Stats.GetValueOrDefault);
        var direction = GroundSlamWave.Direction(from, aim);
        int closeDamage = gem.Stats.GetValueOrDefault(Stat.GroundslamDamageToCloseTargetsPlusPctFinal);
        var attack = CaptureAreaAttack(player, warrior.LinkedSkillId, gem, warrior.Hand, weapon, null, factor, factor, "Ground Slam")
            with { ProxyActor = (warrior.Id, from), MirageProxy = true };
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
                if (!player.Area.Monsters.TryGetValue(id, out var current) || !ReferenceEquals(target, current) || current.WorldHidden) return;
                var hit = AreaSkillHitForUse(RuthlessUse.None, player, warrior.LinkedSkillId, warrior.LinkedEffect, from, from,
                    immediate: true, sequence: 0xffff, criticalRoll: critical, radiusOverride: radius, triggeredCurrent: Current,
                    scheduledSession: session,
                    retainedAttack: attack with { HitMore = factor * closeMore },
                    allowMeleeSplash: false, contactTargets: [id]);
                if (!hit.IsCompleted) throw new InvalidOperationException("A scheduled Ground Slam contact must not yield.");
                hit.GetAwaiter().GetResult();
            });
        }
    }

    static double MirageWarriorReach(Player player, MirageWarrior w, SkillCatalog.Unarmed weapon, SpawnedMonster target)
    {
        double body = Math.Max(0, LivingCollision.Size(target));
        double baseReach = Math.Max(weapon.Range + 2, 8) + body;
        if (Supports.Of(w.LinkedGem.Effect)?.Types.Contains(7) == true)
        {
            int radius = SkillRadius(player, w.LinkedGem.Stats, spell: false, w.LinkedGem.Effect);
            return Math.Max(baseReach, Math.Min(radius, 24) + body);
        }
        return baseReach;
    }

    static bool MirageMeleeVictim(SpawnedMonster m) =>
        m is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false } && MonsterFlight.IsMeleeReachable(m);

    static (uint Id, SpawnedMonster Monster, (int X, int Y) At)? PickMirageWarriorTargetLocked(
        Player player, (int X, int Y) from, uint currentTarget, double now, bool melee, bool requireSight = false)
    {
        bool Eligible(SpawnedMonster m) => MinionMayTarget(m) && m.OwnerId is null && !m.WorldHidden
            && (!melee || MonsterFlight.IsMeleeReachable(m));

        // Keep current alive target if still within aggro range.
        if (currentTarget != 0 && player.Area.Monsters.TryGetValue(currentTarget, out var kept)
            && Eligible(kept))
        {
            var keptAt = kept.Walk.Position(now);
            if (Dist(from, keptAt) <= MirageWarriorAggroRange && (!requireSight || MeleeArcSight(player, from, keptAt)))
                return (currentTarget, kept, keptAt);
        }

        (uint Id, SpawnedMonster Monster, (int X, int Y) At)? best = null;
        double bestDistance = double.MaxValue;
        foreach (var (id, m) in player.Area.MonstersNear(from, MirageWarriorAggroRange, now))
        {
            if (!Eligible(m)) continue;
            var at = m.Walk.Position(now);
            double d = Dist(from, at);
            if (d > MirageWarriorAggroRange || requireSight && !MeleeArcSight(player, from, at)) continue;
            if (best is { } found && (m.Rarity < found.Monster.Rarity
                || m.Rarity == found.Monster.Rarity && d >= bestDistance)) continue;
            bestDistance = d;
            best = (id, m, at);
        }
        return best;
    }

    /// <summary>
    /// Executes one melee attack hit for a Mirage Warrior using the player's attack stats + General's Cry damage
    /// factor, handling melee strikes, area/slam/channelling melee skills, and melee-with-projectile attacks
    /// (e.g. Lightning Strike, Molten Strike, Frost Blades, Volcanic Fissure).
    /// </summary>
    static async Task ExecuteMirageWarriorHit(Player player, MirageWarrior w, bool followUp, bool releaseChannel = false)
    {
        ushort skillId = w.LinkedSkillId;
        var gem = w.LinkedEffect;
        var hits = new List<(uint Id, SpawnedMonster Monster, MonsterHit Hit, int Damage, byte HitCode,
            (int X, int Y) TargetAt, bool Critical, StunHit Stun, SpawnedMonster.NativeKnockback? Knockback)>();
        var dotPackets = new List<byte[]>();
        (int X, int Y) warriorPos = default;
        (int X, int Y)? landing = null;

        var session = ProjectilesFor(player);
        {
            if (!CurrentGameRules || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || !player.Area.Monsters.TryGetValue(w.Id, out var actor) || !ReferenceEquals(actor, w.Monster)) return;
            double now = ProjectileWorldTime(player);
            warriorPos = w.Monster.Walk.Position(now);

            uint targetId = followUp ? w.FirstStrikeTarget : w.TargetId;
            var targetMonster = targetId != 0 && player.Area.Monsters.TryGetValue(targetId, out var tm)
                && tm.Hostile && !tm.Dead && tm.Life > 0 ? tm : null;
            var aim = targetMonster?.Walk.Position(now) ?? warriorPos;

            using var scope = new PlayerStatScope(player, fresh: true);
            var playerStats = new Dictionary<uint, int>(CharacterPlayerStats(player));
            // Ancestral Bond / "deal no damage yourself" apply to the player, not to Mirage Warriors.
            playerStats.Remove(Stat.KeystoneAncestralBond);
            playerStats.Remove(Stat.DealNoDamageYourself);

            var admittedGem = SupportedSkill(player, skillId);
            if (admittedGem.Effect != gem.Effect) return;
            SupportedGem? wildStrikeFollowup = null;
            DamageType? wildStrikeElement = null;
            if (IsWildStrike(gem.Effect))
            {
                wildStrikeElement = SelectWildStrikeElement(player, gem.Effect, playerStats, mirage: true);
                if (wildStrikeElement is not { } selectedElement) return;
                wildStrikeFollowup = WildStrikeDamageSource(admittedGem, selectedElement, followup: true);
                admittedGem = WildStrikeDamageSource(admittedGem, selectedElement, followup: false);
            }
            bool elementalHit = admittedGem.Stats.GetValueOrDefault(Stat.ElementalHitNoDamageOfUnchosenElementalType) != 0;
            int element = -1;
            if (elementalHit)
            {
                if (MirageElementalHit(player, admittedGem, playerStats, out element) is not { } selected) return;
                admittedGem = selected;
            }
            // Reave of Refraction: each strike rolls its own conversion element, as the player's use does.
            if (IsReave(
                SkillsFor(player).EffectId(gem.Effect))
                && admittedGem.Stats.GetValueOrDefault(
                    Stat.SkillConvertPctPhysicalDamageToRandomElement) is int conversion and > 0)
                admittedGem = ReaveConversion(player, admittedGem, conversion);
            var skillStats = admittedGem.Stats;
            ConsecratedPathUse? holyPath = null;
            if (IsConsecratedPath(SkillsFor(player).EffectId(gem.Effect)))
            {
                holyPath = MirageConsecratedPath(player, admittedGem, warriorPos, aim, targetId, now);
                if (holyPath.Value.Landing != warriorPos)
                {
                    warriorPos = holyPath.Value.Landing;
                    w.Monster.Walk.Teleport(warriorPos.X, warriorPos.Y, now);
                    landing = warriorPos;
                }
                using (ProjectileMutation(player, advance: false))
                    CreateConsecratedPathGroundLocked(player, holyPath.Value.Impact, skillStats, admittedGem.Effect, now);
            }
            var slash = w.Lacerate;
            var shieldCrush = w.ShieldCrush;
            if (followUp)
            {
                slash?.TryAdvance();
                shieldCrush?.TryAdvance();
            }
            var shieldWeapon = ShieldWeapon(player, skillId);
            if (shieldWeapon is null && (SkillsFor(player).ActionHash(gem.Effect) == ShieldCrushWaves.Action
                    || SkillsFor(player).EffectId(gem.Effect) == "ShieldCharge"))
                return;
            var swingHand = slash?.Hand ?? w.Hand;
            var weapon = shieldWeapon ?? HandWeapon(player, swingHand);
            var local = weapon.LocalSources;
            int? offCritical = swingHand != AttackHand.Main && OffhandWeaponFor(player) is not null
                ? HandWeaponCritical(player, AttackHand.Off) : null;
            var criticalRoll = w.AttackCritical ?? CaptureSkillCriticalRoll(player, skillId);
            criticalRoll.MirageWarcryExerted = !w.Repeating;
            long exertedIncreased = ExertedAttackIncreasedDamage(playerStats, skillStats, criticalRoll.MirageWarcryExerted ? 1 : 0);
            if (w.CorruptedBlood is { } blood)
            {
                w.AttackCritical = criticalRoll;
                criticalRoll.CorruptingCryExerts = [blood];
                w.CorruptedBlood = null;
            }
            // Repeating mirages (The Saviour's Reflections and Vaal doubles) have no exerting warcry.
            int exertingWarcries = w.VaalDouble || w.Repeating ? 0
                : GolemStat(skillStats, Stat.NumberOfWarcriesExertingThisAction) is > 0 and var statWarcries
                    ? statWarcries : w.ExertingWarcries;
            double factor = exertingWarcries <= 0 ? w.DamageFactor
                : w.DamageFactor * ExertedAttackMore(skillStats, true, exertingWarcries - 1, playerStats: playerStats);
            if (w.Dash is { } dash)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ReleaseMirageChargedDashWave(player, session, w, dash, admittedGem, weapon, criticalRoll, warriorPos, now, factor,
                    releaseChannel);
                return;
            }
            if (w.Flurry is { } flurry)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                if (targetMonster is not null && !releaseChannel) flurry.Aim = aim;
                var attack = CaptureAreaAttack(player, skillId, admittedGem, swingHand, weapon, null, factor, factor, "Blade Flurry")
                    with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                bool Current() => session.Active && player.PlayerLife > 0 && !w.Replaced && !player.Closed && !player.LeavingArea;
                void Hit()
                {
                    var pending = AreaSkillHitForUse(RuthlessUse.None, player, skillId, gem, warriorPos, flurry.Aim,
                        immediate: true, sequence: flurry.Sequence, criticalRoll: criticalRoll, triggeredCurrent: Current,
                        scheduledSession: session, flurryRelease: flurry, retainedAttack: attack, allowMeleeSplash: false);
                    if (!pending.IsCompleted) throw new InvalidOperationException("A scheduled Blade Flurry hit must not yield.");
                    pending.GetAwaiter().GetResult();
                }

                if (releaseChannel)
                {
                    for (int hit = 0; hit < flurry.Stages; hit++)
                    {
                        int remaining = flurry.Stages - hit;
                        session.ScheduleContact(ProjectileRuntime.Time(now + .08 + hit * .025), Current, () =>
                        {
                            flurry.ReleaseRemaining = remaining;
                            Hit();
                        });
                    }
                }
                else
                {
                    flurry.Stages = Math.Min(flurry.Maximum, flurry.Stages + 1);
                    Hit();
                }
                return;
            }
            if (IsBoneshatter(gem.Effect))
            {
                using var mutation = ProjectileMutation(player, advance: false);
                var attack = CaptureAreaAttack(player, skillId, admittedGem, swingHand, weapon, null,
                    factor, factor, "strike") with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now));
                session.Runtime.Schedule(due, () =>
                {
                    if (session.Active && player.PlayerLife > 0)
                        ReleaseBoneshatter(player, session, skillId, gem, warriorPos, aim, targetId, criticalRoll,
                            0xffff, repeat: 0, cryExerted: false, ruthless: RuthlessUse.None, traumaUse: null,
                            ancestralTargets: 0, rallyingDamage: null, mirage: attack);
                });
                return;
            }
            var action = SkillsFor(player).ActionHash(gem.Effect);
            if (action == EarthshatterFissures.Action)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ScheduleEarthshatterLocked(player, skillId, gem, admittedGem, warriorPos, aim, 0xffff, repeats: 0, swingHand,
                    weapon, offCritical: null, criticalRoll, radiusMore: 1, damageMore: factor, RuthlessUse.None,
                    exerted: false, seismicExerted: false, rallyingDamage: null, contactAt: now, mirage: w.Id);
                return;
            }
            if (SkillsFor(player).EffectId(gem.Effect) == "VolcanicFissureAltX" && action is ushort fissureAction)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                var attack = CaptureAreaAttack(player, skillId, admittedGem, swingHand, weapon, null, factor, factor, "fissure")
                    with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                ScheduleSnakingFissureLocked(player, skillId, gem, attack, null, false, warriorPos, aim, now, fissureAction,
                    sequence: 0xffff, repeat: 0, radiusMore: 1, criticalRoll, RuthlessUse.None,
                    cryExerted: false, seismicExerted: false, rallyingDamage: null, payment: null, areaStats: admittedGem.Stats);
                return;
            }
            if (IsTrarthusChainHook(SkillsFor(player).EffectId(gem.Effect)))
            {
                using var mutation = ProjectileMutation(player, advance: false);
                AttachTrarthusLocked(player, gem, admittedGem, aim, targetId, now, swingHand, weapon, offCritical: null,
                    criticalRoll, sequence: 0xffff, radiusMore: 1, damageMore: factor, RuthlessUse.None,
                    cryExerted: false, rallyingDamage: null, mirage: (w.Id, warriorPos));
                return;
            }
            if (SkillsFor(player).EffectId(gem.Effect) == "ShieldCharge")
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ScheduleMirageShieldCharge(player, session, w, admittedGem, weapon, criticalRoll, warriorPos, aim, now, factor);
                return;
            }
            if (action == HolyHammersAction)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                int radius = SkillRadius(player, skillStats, spell: false, gem.Effect);
                ScheduleHolyHammersLocked(player, gem, admittedGem, warriorPos, aim, 0xffff, repeat: 0, swingHand,
                    weapon, offCritical: null, criticalRoll, radius, factor, RuthlessUse.None, exerted: false,
                    now, rallyingDamage: null, mirage: w.Id);
                return;
            }
            if (action == TectonicFissures.Action)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ScheduleMirageTectonicSlam(player, session, w, admittedGem, weapon, criticalRoll, warriorPos, aim, now, factor);
                return;
            }
            if (action == GroundSlamWave.Action)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ScheduleMirageGroundSlam(player, session, w, admittedGem, weapon, criticalRoll, warriorPos, aim, now, factor);
                return;
            }
            if (action == SunderWave.Action)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ScheduleMirageSunder(player, w.Id, gem, w.Hand, admittedGem, weapon, criticalRoll, warriorPos, aim, now, factor);
                return;
            }
            if (action == IceCrashUse.Action
                && IceCrashUse.Handles(SkillsFor(player).EffectId(gem.Effect)))
            {
                using var mutation = ProjectileMutation(player, advance: false);
                ScheduleMirageIceCrash(player, w.Id, gem, swingHand, admittedGem, weapon, criticalRoll, warriorPos, aim, now, factor);
                return;
            }
            if (action == PerforateAction)
            {
                using var mutation = ProjectileMutation(player, advance: false);
                SchedulePerforateLocked(player, gem, admittedGem, warriorPos, aim, 0xffff, repeat: 0, swingHand,
                    weapon, offCritical: null, criticalRoll, radiusMore: 1, damageMore: factor, ruthless: RuthlessUse.None,
                    exerted: false, seismicExerted: false, now, mirage: w.Id);
                return;
            }

            // Projectile component for hybrid melee skills (Lightning Strike, Molten Strike, Frost Blades, Volcanic Fissure, etc.).
            if (IsSmite(gem.Effect))
            {
                var attack = CaptureAreaAttack(player, skillId, admittedGem, swingHand, HandWeapon(player, swingHand), offCritical,
                    factor, factor, "mirage smite") with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                ReleaseSmite(player, session, skillId, gem, warriorPos, aim, targetId, criticalRoll, 0xffff,
                    repeat: 0, ruthless: RuthlessUse.None, proxy: attack);
                return;
            }
            if (IsBladestorm(SkillsFor(player).EffectId(gem.Effect)))
                CreateBladestormLocked(player, gem, admittedGem, swingHand, HandWeapon(player, swingHand), offCritical,
                    warriorPos, aim, SupportedAttackSeconds(player, skillId, swingHand), 0xffff, now,
                    radiusMore: 1, damageMore: factor, ruthless: RuthlessUse.None, cryExerted: false,
                    rallyingDamage: null, otherWarcries: 0, critical: criticalRoll, proxyId: w.Id);

            bool hasProjectiles = wildStrikeFollowup is not null
                || (UsesProjectileRuntime(gem.Effect) && ResolveProjectileDefinition(gem.Effect) is not null);
            bool frostBlades = IsFrostBlades(gem.Effect);
            bool fissure = IsVolcanicFissure(gem.Effect);
            bool moltenStrike = GatewayProjectileSkillProfiles.IsMoltenStrike(SkillsFor(player).EffectId(gem.Effect));
            List<ProjectileVector> moltenContacts = [];
            ProjectileStrikeContact? frostContact = null;
            ProjectileStrikeContact? wildStrikeContact = null;
            bool staticStrikeContact = false;
            uint meleeExcludedId = 0;

            // Projectile-only attacks deliver their damage through the projectile runtime.
            if (!fissure && (!hasProjectiles || MeleeAttack(player, gem.Effect))
                && SupportedHitInputsFor(player, skillId, weapon: weapon, capturedGem: admittedGem,
                area: IsSmite(gem.Effect) ? true : null) is { } capturedInputs)
            {
                var off = shieldWeapon is null && swingHand == AttackHand.Both ? OffhandWeaponFor(player) : null;
                var offInputs = off is null ? null
                    : SupportedHitInputsFor(player, skillId, weapon: off, capturedGem: admittedGem);
                string? effectId = SkillsFor(player).EffectId(gem.Effect);
                bool splitDualStrike = offInputs is not null && IsDualStrike(effectId);
                double coveredMore =
                    CoveredInSpidersMore(playerStats.GetValueOrDefault(Stat.CoveredInSpidersDamagePlusPctFinal));
                DamagePacket WeaponHit(SupportedHitInputs main, SupportedHitInputs? second, DamageRange addedPhysical)
                {
                    DamagePacket Contact(SupportedHitInputs source) =>
                        SupportedHitFrom(source, suppress: false, addedPhysical: addedPhysical, additionalIncreased: exertedIncreased);
                    return (second is not null
                        ? SupportedSwingHit(player, skillId, swingHand, hand => Contact(hand is not null ? second : main))
                        : Contact(main)).Scale(factor * coveredMore);
                }
                var hitPacket = WeaponHit(capturedInputs, offInputs, default);
                string hand = swingHand == AttackHand.Off ? "off_hand" : "main_hand";
                var (handMain, handDual) = offInputs is null ? (1d, 1d) : HandDamageMore(player, skillStats);
                MonsterIgnites.Settings Ignite(SupportedHitInputs main, SupportedHitInputs? second) =>
                    ScaleSnipeIgnite(MergeSwingAilment(
                        SupportedHandIgnite(player, skillId, false, hand, playerStats, main, exertedIncreased),
                        second is null ? null : SupportedHandIgnite(player, skillId, false, "off_hand", playerStats, second, exertedIncreased),
                        handMain, handDual), factor);
                var ignite = Ignite(capturedInputs, offInputs);
                var bleed = ScaleSnipeIgnite(MergeSwingAilment(
                    SupportedHandBleed(player, skillId, false, hand, playerStats, weapon, true, capturedInputs, exertedIncreased),
                    offInputs is null ? null : SupportedHandBleed(player, skillId, false, "off_hand", playerStats, off, true, offInputs, exertedIncreased),
                    handMain, handDual), factor);
                var poison = ScaleSnipePoison(MergeSwingPoison(
                    SupportedHandPoison(player, skillId, false, hand, playerStats, weapon, capturedInputs, exertedIncreased),
                    offInputs is null ? null : SupportedHandPoison(player, skillId, false, "off_hand", playerStats, off, offInputs, exertedIncreased),
                    handMain, handDual), factor);
                var accuracy = SupportedAccuracy(player, skillId, splitDualStrike ? AttackHand.Main : swingHand);
                AttackAccuracyProfile? offAccuracy = swingHand == AttackHand.Both && off is not null
                    ? SupportedAccuracy(player, skillId, AttackHand.Off) : null;
                var pen = Penetration.Of(playerStats, Stats, attack: true, skillStats, local);
                var mainPen = splitDualStrike ? WithLowManaLightningPenetration(player, playerStats, skillStats, pen) : pen;
                var ailmentStats = shieldWeapon is null && weapon.ItemClass is not null
                    ? WithWeaponHandDebuffStats(skillStats, playerStats, local, offHand: swingHand == AttackHand.Off,
                        otherWeapon: off?.LocalSources, weaponClass: weapon.ItemClass) ?? skillStats
                    : WithWeaponAilmentStats(skillStats, local, otherWeapon: off?.LocalSources);
                var resMods = HitResistMods(playerStats, skillStats, local);
                int critMult = SupportedCriticalMultiplier(player, skillId, weapon);
                bool meleeStrike = SkillsFor(player).IsMelee(gem.Effect);
                var impale = WeaponImpaleRules(playerStats, Stats, attack: true, skillStats, weapon, melee: meleeStrike);
                var critImpale = WeaponImpaleRules(playerStats, Stats, attack: true, skillStats, weapon, critical: true, melee: meleeStrike);
                bool isArea = !elementalHit && wildStrikeFollowup is null && (Supports.Of(gem.Effect)?.Types.Contains(7) == true
                    || SkillsFor(player).IsChannelled(gem.Effect));
                int radius = isArea
                    ? SkillRadius(player, skillStats, spell: false, gem.Effect)
                    : Math.Max(weapon.Range + 2, 8);
                string? effect = SkillsFor(player).EffectId(gem.Effect);
                CleaveArc? cleave = CleaveAttack(effect)
                    ? new(warriorPos, warriorPos == aim ? (0d, -1d) : GroundSlamWave.Direction(warriorPos, aim),
                        CleaveRadius(player, gem.Effect, skillStats, warriorPos, now))
                    : null;
                ReaveArc? reave = IsReave(effect)
                    ? ReaveArea(warriorPos, aim, SkillArea.Radius(22,
                        SkillAreaStats(player, skillStats, gem.Effect).GetValueOrDefault, spell: false), rotation: 0, repeat: 0)
                    : null;
                var centre = slash?.Waves.Origin ?? shieldCrush?.Waves.Origin ?? cleave?.Origin ?? reave?.Origin ?? holyPath?.Impact ?? (isArea
                    ? MeleeAreaCentre.Of(SkillsFor(player).ActionHash(gem.Effect), warriorPos, aim, radius + weapon.Range)
                    : aim);
                if (skillStats.GetValueOrDefault(Stat.IsPlayerEarthquake) != 0)
                {
                    using var mutation = ProjectileMutation(player, advance: false);
                    ScheduleEarthquakeAftershockLocked(player, skillId, gem, admittedGem, centre, 0xffff, AttackHand.Main,
                        weapon, null, criticalRoll, now, radiusMore: 1, damageMore: factor, ruthlessUse: RuthlessUse.None,
                        cryExerted: false, seismicExerted: false, rallyingDamage: null, mirage: (w.Id, warriorPos));
                }
                var splashMore = new Dictionary<uint, double>();
                (int Radius, double More)? splash = !isArea && SkillsFor(player).IsStrike(gem.Effect) && MeleeAttack(player, gem.Effect)
                    ? MeleeSplash.Settings(SkillAreaStats(player, skillStats, gem.Effect, playerStats).GetValueOrDefault)
                    : null;

                IEnumerable<(uint Key, SpawnedMonster Value, (int X, int Y) At)> WaveTargets(int reach) =>
                    player.Area.MonstersNear(centre, reach)
                        .Where(e => e.Value is { Hostile: true, Dead: false, Life: > 0, OwnerId: null, WorldHidden: false })
                        .Select(e => (e.Key, e.Value, e.Value.Walk.Position(now)));

                List<(uint Id, SpawnedMonster Monster, (int X, int Y) At)> victims;
                if (slash is not null)
                {
                    victims = [.. WaveTargets(slash.Waves.Radius)
                        .Where(e => slash.Waves.Covers(slash.Phase, e.At, LivingCollision.Size(e.Value))
                            && MeleeArcSight(player, warriorPos, e.At))];
                }
                else if (shieldCrush is not null)
                {
                    int reach = shieldCrush.Phase == 1 ? shieldCrush.Waves.CentreRadius : shieldCrush.Waves.SideRadius;
                    victims = [.. WaveTargets(reach)
                        .Where(e => MeleeArcSight(player, warriorPos, e.At)
                            && shieldCrush.Includes(e.Key, e.At, LivingCollision.Size(e.Value)))];
                }
                else if (cleave is not null || reave is not null)
                {
                    victims = [.. WaveTargets(cleave?.Radius ?? reave!.Value.Radius)
                        .Where(e => (cleave is { } arc
                            ? arc.Covers(e.At, Dist(centre, e.At), LivingCollision.Size(e.Value))
                            : reave!.Value.Covers(e.At, LivingCollision.Size(e.Value)))
                            && MeleeArcSight(player, centre, e.At))];
                }
                else if (isArea)
                {
                    victims = [];
                    foreach (var (id, m) in player.Area.MonstersNear(centre, radius + 8, now))
                    {
                        if (!MirageMeleeVictim(m)) continue;
                        var mAt = m.Walk.Position(now);
                        if (Dist(mAt, centre) <= radius + Math.Max(0, LivingCollision.Size(m)))
                            victims.Add((id, m, mAt));
                    }
                    // A Strike's area can stop short of a large target the approach already started on.
                    if (SkillsFor(player)
                        .IsStrike(gem.Effect) && victims.All(v => v.Id != w.TargetId)
                        && player.Area.Monsters.TryGetValue(w.TargetId, out var approached) && 
                        MirageMeleeVictim(approached))
                    {
                        var approachedAt = approached.Walk.Position(now);
                        if (Dist(warriorPos, approachedAt) <= 
                            MirageWarriorReach(player, w, WeaponFor(player), approached))
                            victims.Add((w.TargetId, approached, approachedAt));
                    }
                }
                else
                {
                    victims = [];
                    if (targetMonster is not null && MonsterFlight.IsMeleeReachable(targetMonster)
                        && Dist(warriorPos, aim) <= radius + Math.Max(0, LivingCollision.Size(targetMonster)) + 2)
                        victims.Add((targetId, targetMonster, aim));
                    else if (!followUp)
                    {
                        (uint Id, SpawnedMonster Monster, (int X, int Y) At) fallback = default;
                        double bestDist = double.MaxValue;
                        foreach (var (id, m) in player.Area.MonstersNear(warriorPos, radius + 10, now))
                        {
                            if (!MirageMeleeVictim(m)) continue;
                            var mAt = m.Walk.Position(now);
                            double d = Dist(warriorPos, mAt);
                            if (d <= radius + Math.Max(0, LivingCollision.Size(m)) + 2 && d < bestDist)
                            {
                                bestDist = d;
                                fallback = (id, m, mAt);
                            }
                        }
                        if (fallback.Monster is not null) victims.Add(fallback);
                    }
                    if (!followUp && victims.Count > 0) w.FirstStrikeTarget = victims[0].Id;
                }
                var hitRolls = HitRollsFor(playerStats);
                int SkillStat(uint k) => skillStats.GetValueOrDefault(k);
                int TargetStat(uint k) => ActorScale.Saturate((long)playerStats.GetValueOrDefault(k) + SkillStat(k));
                int elementalHitPerAilment = SkillStat(Stat.ElementalHitDamagePlusPctFinalPerEnemyElementalAilment);
                int elementalRadius = elementalHit ? SkillRadius(player, skillStats, spell: false, gem.Effect) : 0;
                bool elementalRadiusBonus = SkillStat(Stat.ElementalHitAreaOfEffectPlus100PctFinalVsEnemyWithAssociatedAilment) != 0;
                var damageRoll = WithExertedAttackRollModifiers(hitRolls.WithoutDamageScaling().ForSkill(SkillStat, spell: false,
                    intelligence: player.Pools.Intelligence, elementalSkill: IsElementalSkill(player, gem.Effect),
                    area: SkillsFor(player).IsArea(gem.Effect)), intimidating: false, exertingWarcries, playerStats, skillStats).ForWeapon(local);
                damageRoll = WithAddedDoubleDamage(damageRoll, HeavyStrikeDoubleDamageChance(effectId, playerStats));
                long criticalDoubleDamage = HitRollModifiers.CriticalDoubleDamageOf(playerStats, skillStats);
                var dualStrikeBonuses = DualStrikeBonuses.From(skillStats);
                bool pestilentStrike = IsPestilentStrike(effectId);
                bool immolation = effectId == "InfernalBlowAltX";
                bool gainedImmolation = false;
                var offPen = splitDualStrike ? WithLowManaLightningPenetration(player, playerStats, skillStats,
                    Penetration.Of(playerStats, Stats, attack: true, skillStats, off?.LocalSources)) : default;
                var (mainMore, dualMore) = splitDualStrike ? (handMain, handDual) : (1d, 1d);
                bool targetSwept = victims.Any(v => v.Id == targetId);
                for (int i = 0; i < victims.Count; i++)
                {
                    var (id, m, targetAt) = victims[i];
                    if (m.Dead || m.Life == 0 || !MonsterFlight.IsMeleeReachable(m)) continue;
                    var effectiveAccuracy = AccuracyAgainst(player, id, now, accuracy);
                    int hitChance = AttackHitChanceAt(player, id, m, now, effectiveAccuracy, playerStats, ownerAttack: false);
                    bool mainHit = true, offHit = false;
                    int offHitChance = 100;
                    if (splitDualStrike)
                    {
                        mainHit = effectiveAccuracy.CannotBeEvaded
                            || m.AttackEvasion.Hits(hitChance, now, player.AttackAccuracyRandom);
                        var effectiveOffAccuracy = AccuracyAgainst(player, id, now, offAccuracy!.Value);
                        offHitChance = AttackHitChanceAt(player, id, m, now, effectiveOffAccuracy, playerStats, ownerAttack: false);
                        offHit = effectiveOffAccuracy.CannotBeEvaded
                            || m.AttackEvasion.Hits(offHitChance, now, player.AttackAccuracyRandom);
                        if (!mainHit && !offHit) continue;
                    }
                    else if (!effectiveAccuracy.CannotBeEvaded
                        && !m.AttackEvasion.Hits(hitChance, now, player.AttackAccuracyRandom)) continue;
                    int blockedPct = MonsterBlocks(m, AreaRng(player), spell: false, now, skillStats, playerStats,
                        playerId: player.Id, weaponClass: weapon.ItemClass, weaponLocal: local) ? MonsterBlockedDamagePct(m) : -1;
                    if (blockedPct == 0) continue;
                    var fullLifeStrike = dualStrikeBonuses.Against(m);
                    var priorAilments = elementalHit ? ElementalHitAilmentsOn(m, now) : ElementalHitAilments.None;
                    double elementalMore = ElementalHitDamageMore(elementalHitPerAilment, priorAilments);
                    double damageMore = fullLifeStrike.DamageMore * elementalMore;
                    var targetModifiers = TargetModifiers(TargetStat, MonsterOnLowLife(m));
                    double ailmentMore = damageMore * targetModifiers.AilmentMore;
                    damageMore *= targetModifiers.HitMore;
                    var addedPhysical = PoachersAddedPhysical(m, now);
                    var hitInputs = ResolveRandomElementInputs(capturedInputs, AreaRng(player));
                    var offHitInputs = offInputs is null ? null : ResolveRandomElementInputs(offInputs, AreaRng(player));
                    var contactHit = addedPhysical.IsZero && ReferenceEquals(hitInputs, capturedInputs)
                        && ReferenceEquals(offHitInputs, offInputs)
                        ? hitPacket : WeaponHit(hitInputs, offHitInputs, addedPhysical);
                    double proximityMore = meleeStrike ? MeleeProximityMore(playerStats, skillStats, Dist(warriorPos, targetAt)) : 1;
                    if (damageMore * proximityMore != 1) contactHit = contactHit.Scale(damageMore * proximityMore);
                    if (holyPath is not null)
                        contactHit = contactHit.Scale(GroundSlamWave.CloseHitMultiplier(Dist(warriorPos, targetAt), radius,
                            SkillStat(Stat.GroundslamDamageToCloseTargetsPlusPctFinal)));
                    HallowingFlameEntry? flame = null;
                    var targetRoll = damageRoll.Against(m, now);
                    bool critical;
                    bool mainCritical = false, offHandCritical = false;
                    if (swingHand == AttackHand.Both && off is not null)
                    {
                        int offWeaponCrit = HandWeaponCritical(player, AttackHand.Off, playerStats);
                        int mainCrit = fullLifeStrike.CriticalChance(CriticalChanceOn(player, id,
                            SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: 0, weaponCritical: null),
                            SupportedCriticalChanceVsBlinded(player, skillId, release: false, null),
                            SupportedCriticalChanceVsGround(player, skillId, release: false, null)));
                        int offCrit = fullLifeStrike.CriticalChance(CriticalChanceOn(player, id,
                            SupportedCriticalChanceFor(player, skillId, release: false, extraIncrease: 0, weaponCritical: offWeaponCrit),
                            SupportedCriticalChanceVsBlinded(player, skillId, release: false, offWeaponCrit),
                            SupportedCriticalChanceVsGround(player, skillId, release: false, offWeaponCrit)));
                        var effectiveOffAccuracy = AccuracyAgainst(player, id, now, offAccuracy!.Value);
                        offHitChance = AttackHitChanceAt(player, id, m, now, effectiveOffAccuracy, playerStats, ownerAttack: false);
                        bool canCrit = CanCritTarget(m, playerStats, now);
                        (bool Main, bool Off) confirmed = default;
                        bool rolledCritical = canCrit && RollDualWieldBothHandsCriticalStrike(player,
                            WeaponCriticalChanceOverride(mainCrit, local), WeaponCriticalChanceOverride(offCrit, off.LocalSources),
                            out confirmed, skillStats, mainHitChance: hitChance, offHitChance: offHitChance, skillRoll: criticalRoll, playerStats: playerStats);
                        if (splitDualStrike)
                        {
                            mainCritical = mainHit && confirmed.Main;
                            offHandCritical = offHit && confirmed.Off;
                            critical = mainCritical || offHandCritical;
                        }
                        else critical = rolledCritical;
                    }
                    else
                    {
                        int? swingCrit = SwingWeaponCritical(player, swingHand, playerStats);
                        int critChance = CriticalChanceOn(player, id, SupportedCriticalChance(player, skillId, swingHand),
                            SupportedCriticalChanceVsBlinded(player, skillId, release: false, swingCrit),
                            SupportedCriticalChanceVsGround(player, skillId, release: false, swingCrit));
                        critical = CanCritTarget(m, playerStats, now) && RollCriticalStrike(player,
                            WeaponCriticalChanceOverride(fullLifeStrike.CriticalChance(critChance), local), skillStats,
                            attack: true, skillRoll: criticalRoll, playerStats: playerStats)
                            && EvasionEntropy.ConfirmsCritical(hitChance, player.AttackAccuracyRandom);
                    }
                    int sourceMultiplier = CriticalMultiplierWithWeapon(critMult, m, local);
                    int multiplier = CriticalMultiplierOn(m, sourceMultiplier, now, playerStats, skillStats, player, local);
                    MonsterIgnites.Settings hitIgniteSettings = ignite;
                    MonsterIgnites.Settings hitBleedSettings = bleed;
                    MonsterPoisons.Settings hitPoisonSettings = poison;
                    if (splitDualStrike)
                    {
                        hitIgniteSettings = ScaleSnipeIgnite(MergeSwingAilment(
                            mainHit ? SupportedHandIgnite(player, skillId, false, hand, playerStats, hitInputs, exertedIncreased) : MonsterIgnites.Settings.None,
                            offHit && offHitInputs is not null
                                ? SupportedHandIgnite(player, skillId, false, "off_hand", playerStats, offHitInputs, exertedIncreased) : null,
                            handMain, handDual), factor);
                        hitBleedSettings = ScaleSnipeIgnite(MergeSwingAilment(
                            mainHit ? SupportedHandBleed(player, skillId, false, hand, playerStats, weapon, true, hitInputs, exertedIncreased) : MonsterIgnites.Settings.None,
                            offHit && offHitInputs is not null
                                ? SupportedHandBleed(player, skillId, false, "off_hand", playerStats, off, true, offHitInputs, exertedIncreased) : null,
                            handMain, handDual), factor);
                        hitPoisonSettings = ScaleSnipePoison(MergeSwingPoison(
                            mainHit ? SupportedHandPoison(player, skillId, false, hand, playerStats, weapon, hitInputs, exertedIncreased) : MonsterPoisons.Settings.None,
                            offHit && offHitInputs is not null
                                ? SupportedHandPoison(player, skillId, false, "off_hand", playerStats, off, offHitInputs, exertedIncreased) : null,
                            handMain, handDual), factor);
                    }
                    DamagePacket mainRolled = DamagePacket.Empty, offRolled = DamagePacket.Empty;
                    DamagePacket beforeCritical;
                    if (splitDualStrike)
                    {
                        double scale = factor * damageMore * dualMore * proximityMore * coveredMore;
                        var mainPacket = mainHit
                            ? SupportedHitFrom(hitInputs, suppress: false, addedPhysical: addedPhysical, additionalIncreased: exertedIncreased).Scale(scale * mainMore)
                            : DamagePacket.Empty;
                        var offPacket = offHit && offHitInputs is not null
                            ? SupportedHitFrom(offHitInputs, suppress: false, addedPhysical: addedPhysical, additionalIncreased: exertedIncreased).Scale(scale)
                            : DamagePacket.Empty;
                        int offSourceMultiplier = offHit && off is not null
                            ? CriticalMultiplierWithWeapon(SupportedCriticalMultiplier(player, skillId, off, AttackHand.Off), m, off.LocalSources)
                            : 100;
                        int offMultiplier = offHit && off is not null
                            ? CriticalMultiplierOn(m, offSourceMultiplier, now, playerStats, skillStats, player, off.LocalSources)
                            : 100;
                        (mainRolled, offRolled) = targetRoll.RollPairedHit(mainPacket, offPacket, AreaRng(player),
                            mainCritical ? multiplier : 100, offHandCritical ? offMultiplier : 100,
                            mainCritical, offHandCritical, criticalDoubleDamage);
                        mainRolled = HitRollModifiers.ApplyStrikeDamage(mainRolled, mainCritical, playerStats);
                        offRolled = HitRollModifiers.ApplyStrikeDamage(offRolled, offHandCritical, playerStats);
                        flame = AddHallowingFlameDamageLocked(player, m, ref mainRolled, now, actor: w.Id);
                        flame = AddHallowingFlameDamageLocked(player, m, ref offRolled, now, actor: w.Id) ?? flame;
                        beforeCritical = mainRolled.Add(offRolled);
                    }
                    else
                    {
                        beforeCritical = targetRoll.RollBeforeCritical(contactHit, AreaRng(player), criticalDoubleDamage, out var lightningLuck);
                        beforeCritical = targetRoll.CompleteCriticalMultiplier(beforeCritical, AreaRng(player), critical, criticalDoubleDamage, lightningLuck);
                    }
                    if (!splitDualStrike) flame = AddHallowingFlameDamageLocked(player, m, ref beforeCritical, now, actor: w.Id);
                    var rolled = WithConditionalSupportDamageLocked(player, skillStats, attack: true, m,
                        GameEvents.WithOutgoingDamage(player, playerStats, m, beforeCritical), now,
                        immolateResolved: false, controlledBlaze: hitIgniteSettings.ControlledBlaze);
                    if (!splitDualStrike) rolled = HitRollModifiers.ApplyStrikeDamage(rolled, critical, playerStats);
                    var weaponResistance = splitDualStrike
                        ? new SplitWeaponResistance(mainRolled, offRolled, PenetrationAgainst(player, id, now, offPen),
                            mainCritical, offHandCritical)
                        : (SplitWeaponResistance?)null;
                    var (damage, _, mitigated, takenRules) = ResolveMonsterHit(m, rolled, critical, attack: true, now, resMods,
                        PenetrationAgainst(player, id, now, mainPen),
                        targetRoll.InvertsResistance(AreaRng(player)),
                    AreaRng(player), weaponResistance: weaponResistance,
                        additionalElementalTakenPct: WitheredElementalHitTaken(m, w.Id, now, playerStats));
                    if (critical && !splitDualStrike) damage = DamageModel.CriticalDamage(damage, multiplier);
                    double splashScale = splashMore.GetValueOrDefault(id, 1);
                    if (splashScale != 1) damage = (int)Math.Floor(damage * Math.Max(0, splashScale));
                    int chaosDamage = MonsterHitChaosDamage(m, mitigated, spell: false, now, damage, takenRules);
                    if (blockedPct > 0)
                    {
                        ApplyMonsterBlockedDamageLocked(player, m, blockedPct, damage, chaosDamage, now, allyAt: warriorPos,
                            cannotKill: Cull.Of(playerStats, skillStats, critical, spell: false).WithWeapon(local).PreventsKill(m, now),
                            byMinion: true, skillStats: skillStats,
                            onAccepted: flame is null ? null
                                : () => ConsumeHallowingFlameLocked(player, m, flame, now));
                        continue;
                    }
                    int directDamage = damage;
                    var impaleResult = WithImpaleHitLocked(player, m, damage, rolled, critical,
                        sourceMultiplier + ImpaleCriticalBonus(m, playerStats, skillStats, now, player), critical ? critImpale : impale, splashScale);
                    damage = impaleResult.Damage;
                    ulong impaleToken = impaleResult.Applied ? m.Impale.LastStoredToken : 0;
                    bool offOnlyStun = splitDualStrike && !mainHit && offHit && off is not null;
                    var stun = OwnerStun(player, gem.Effect, m, StunDamage(player, m, damage), mitigated,
                        melee: true, spell: false, critical, playerStats, skillStats,
                        localStunReduction: (offOnlyStun ? off!.LocalSources : local)?
                            .GetValueOrDefault(Stat.LocalStunThresholdReductionPlusPct) ?? 0,
                        weaponClass: (offOnlyStun ? off!.ItemClass : weapon.ItemClass) ?? "").NotThePlayers();
                    var cull = Cull.Of(playerStats, skillStats, critical, spell: false).WithWeapon(local);
                    if (i == 0 && skillStats.GetValueOrDefault(Stat.GlacialHammerShatterFrozenEnemiesAt33PctLife) != 0)
                        cull = cull with { ShatterFrozen = true };
                    cull = StunCullsLocked(ref stun, cull, m, playerStats, skillStats, now, AreaRng(player));
                    if (ApplyMonsterHitCoreLocked(player, m, damage, rampageSource: null, playerStats: null, allyAt: warriorPos,
                        cull: cull, cullPlayer: playerStats, chaosDamage: chaosDamage,
                        critical: critical, onAccepted: flame is null ? null : () => ConsumeHallowingFlameLocked(player, m, flame, now),
                        breakdown: mitigated, impaleBonus: damage - directDamage) is not { } applied) continue;
                    if (applied.StageStarts)
                    {
                        CommitBossStage(player, id, m, now);
                        applied = applied with { StageStarts = false };
                    }
                    if (!splashMore.ContainsKey(id))
                        ApplyCorruptingCryExertionLocked(player, criticalRoll, id, m, now);
                    SpawnedMonster.NativeKnockback? knockback = null;
                    if (!m.Invulnerable)
                    {
                        if (meleeStrike)
                            HallowOnMeleeHit(player, m, ailmentStats, now, playerStats, actor: w.Id);
                        if (i == 0 && pestilentStrike)
                            MarkPestilentStrike(player, id, m, gem.Effect, skillStats, playerStats, now);
                        if (i == 0 && effectId == "InfernalBlow" || immolation && !gainedImmolation && !splashMore.ContainsKey(id))
                        {
                            using var mutation = ProjectileMutation(player, advance: false);
                            var attack = CaptureAreaAttack(player, skillId, admittedGem, AttackHand.Main, weapon,
                                null, factor, factor, "charge explosion") with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                            var use = new InfernalBlowUse(skillId, gem, admittedGem, criticalRoll, 0xffff, RuthlessUse.None, 0,
                                Exerted: false, MirageAttack: attack);
                            ApplyInfernalBlowContact(player, id, m, use, immolation, splash: false, playerStats, now,
                                mirage: immolation ? w.Monster : null);
                            gainedImmolation |= immolation;
                        }
                        ExcommunicateOnMeleeHit(player, m, skillStats, now);
                        AilmentsOnHitLocked(player, id, m, mitigated, spell: false, critical, multiplier, playerStats, ailmentStats, now,
                            AreaRng(player), attackGains: default, projectileDamage: false, projectileFreezeChance: 0,
                            sourceEffect: gem.Effect, poison: ailmentMore == 1 ? hitPoisonSettings : RepeatAilment(hitPoisonSettings, ailmentMore),
                            sourceSkill: skillId, blind: WithWeaponHandBlind(
                                BlindHitInput.Capture(playerStats, skillStats, local).WithWeapon(off?.LocalSources),
                                playerStats, skillStats, swingHand == AttackHand.Off || off is not null),
                            ownHit: false, playerAilmentOwned: false,
                            weaponAllDamageChills: MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats, spell: false, weapon)
                                || offInputs is not null && MasteryMechanics.WeaponAllDamageCanChill(playerStats, skillStats, spell: false, off),
                            hitOrigin: warriorPos, attackerSize: LivingCollision.Size(w.Monster),
                            weaponWitherChance: Math.Max(local?.GetValueOrDefault(
                                Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0,
                                off?.LocalSources?.GetValueOrDefault(
                                    Stat.LocalWitheredOnHitFor2SecondsPctChance) ?? 0),
                            decay: new(DecayActor.Player, More: factor), witherAttacker: w.Id);
                    knockback = TakeNativeKnockbackLocked(m);
                        var hitIgnite = splitDualStrike ? hitIgniteSettings
                            : ReferenceEquals(hitInputs, capturedInputs) && ReferenceEquals(offHitInputs, offInputs)
                                ? ignite : Ignite(hitInputs, offHitInputs);
                        if (hitIgnite.CanIgnite(rolled)
                            && IgniteOnHitLocked(player, id, m, ailmentMore == 1 ? hitIgnite : RepeatAilment(hitIgnite, ailmentMore),
                                critical, now, default, out _, playerIgnite: false, ailmentOwned: false) is { } ign)
                            dotPackets.AddRange(ign);
                        if (!m.Ailments.Shattered && rolled[DamageType.Physical].Max > 0
                            && BleedOnHitLocked(player, id, m,
                                (ailmentMore == 1 ? hitBleedSettings : RepeatAilment(hitBleedSettings, ailmentMore))
                                    with { KillCreditOnly = true },
                                critical, now, reflect: false, playerOwned: false, playerStats: playerStats,
                                attackHit: true, impaleToken: impaleToken,
                                spreadOwner: player) is { } bld)
                            dotPackets.AddRange(bld);
                    }
                    if (i == 0 && !m.Invulnerable && IsLightningStrike(gem.Effect)) meleeExcludedId = id;
                    // A sweep's order says nothing of the target; only the struck target launches balls,
                    // as for the player.
                    if (moltenStrike && (isArea ? id == targetId || !targetSwept : i == 0) && !m.Invulnerable)
                        moltenContacts.Add(ProjectileSession.Vector(targetAt));
                    if (i == 0 && frostBlades && !m.Invulnerable)
                        frostContact = new(id, targetAt, session.ActorKey(id, m), 0);
                    if (!splashMore.ContainsKey(id) && !m.Invulnerable && IsFrostBladesOfKatabasis(gem.Effect))
                        PlaceFrostBladesKatabasisGroundLocked(player, gem.Effect, skillStats, playerStats, targetAt);
                    if (i == 0 && wildStrikeFollowup is not null && !m.Invulnerable)
                        wildStrikeContact = new(id, targetAt, session.ActorKey(id, m), 0);
                    hits.Add((id, m, applied, damage, HitCode(mitigated), targetAt, critical, stun, knockback));
                    if (i == 0 && !m.Invulnerable)
                    {
                        staticStrikeContact = true;
                        int burstRadius = elementalRadiusBonus
                            ? ElementalHitRadius(elementalRadius, element, priorAilments) : elementalRadius;
                        int reach = Math.Max(burstRadius, splash?.Radius ?? 0);
                        if (reach <= 0) continue;
                        foreach (var (nearId, nearby) in player.Area.MonstersNear(targetAt, reach))
                        {
                            if (nearId == id || !MirageMeleeVictim(nearby)) continue;
                            var nearAt = nearby.Walk.Position(now);
                            double distance = Dist(nearAt, targetAt);
                            if (distance > reach) continue;
                            victims.Add((nearId, nearby, nearAt));
                            if ((burstRadius <= 0 || distance > burstRadius) && splash is { } splashSettings)
                                splashMore[nearId] = splashSettings.More;
                        }
                    }
                }
                // A sweep without its target still launches from one hit, the one nearest the aim.
                if (isArea && moltenContacts.Count > 1)
                {
                    var aimed = ProjectileSession.Vector(aim);
                    moltenContacts = [moltenContacts.MinBy(at => (at - aimed).Length)];
                }
            }

            if (staticStrikeContact && IsStaticStrike(gem.Effect) && !IsGatheringLightning(gem.Effect) && w.Cry is { } cry)
            {
                var attack = CaptureExertedAreaAttack(player, skillId, admittedGem, swingHand, HandWeapon(player, swingHand), offCritical,
                    factor, factor, "static strike beam", cryExerted: true, otherWarcries: 0, rallyingDamage: null)
                    with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                StartProxyStaticStrike(player, session, gem, attack, warriorPos, () =>
                    MirageWarriors.TryGetValue(player, out var latest) && ReferenceEquals(latest.LatestCry, cry));
            }

            if (hits.Count > 0 && HolySweepHammers.For(skillStats.GetValueOrDefault) is { Hammerfall: false } hammers)
            {
                double more = factor * hammers.More;
                var attack = CaptureAreaAttack(player, skillId, admittedGem, swingHand, weapon, null, more, more, "holy hammer")
                    with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                int radius = SkillRadius(player, skillStats, spell: false, gem.Effect);
                _ = RunHolyHammers(player, skillId, gem, hammers, skillStats, warriorPos, aim, radius,
                    [.. hits.Select(hit => (hit.Id, hit.TargetAt))], 1, 0xffff, repeat: 0, criticalRoll, cryExerted: false, mirage: attack);
            }

            // Release linked projectiles (e.g. Lightning Strike bolts, Molten Strike balls, Frost Blades, Volcanic Fissure).
            if (hasProjectiles && session.Active && (!frostBlades || frostContact is not null)
                && (!moltenStrike || moltenContacts.Count > 0) && (wildStrikeFollowup is null || wildStrikeContact is not null))
            {
                var use = CaptureGemProjectile(player, session, skillId, gem, aim, criticalRoll, weaponHand: null, from: warriorPos,
                    capturedSkill: wildStrikeFollowup, capturedArtVariation: w.ArtVariation);
                var shot = (ProjectileOffense)use.Payload!;
                ProjectileActorKey? excluded = meleeExcludedId != 0 && player.Area.Monsters.TryGetValue(meleeExcludedId, out var exM)
                    ? session.ActorKey(meleeExcludedId, exM) : null;
                var mirageShot = shot with
                {
                    MirageSource = null,
                    MirageAttacker = w.Id,
                    Mirage = true,
                    CriticalTrigger = null,
                    ClientPredicted = false,
                    ActualCaster = playerStats,
                    ExcludedTarget = excluded,
                    AccuracyProfile = excluded is not null && shot.AccuracyProfile is { } projectileAccuracy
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
                var emitter = session.ActorKey(w.Id, w.Monster);
                var volley = use with { Payload = mirageShot, Emitter = emitter, ReturnAnchor = emitter, ReturnAnchorFallback = use.Origin };
                if (frostContact is { } contact)
                    volley = FrostBladesVolley(player, volley, skillStats, now, warriorPos, aim, contact, more: 1);
                if (wildStrikeElement is { } followupElement && wildStrikeFollowup is { } followupSource
                    && wildStrikeContact is { Excluded: { } primary } strike)
                {
                    ReleaseWildStrikeFollowup(player, session, use, mirageShot with { AreaVisual = null },
                        followupSource, playerStats, warriorPos, primary, strike.At, followupElement);
                }
                else if (moltenStrike)
                {
                    using var mutation = ProjectileMutation(player, advance: false);
                    EmitMoltenStrikeBallsLocked(player, session, skillId, gem, warriorPos, aim, criticalRoll,
                        sequence: 0xffff, repeatsLeft: 0, releaseDelay: 0, repeatMore: 1, moltenContacts, AreaRng(player),
                        fifthAttack: false, cryExerted: false, otherWarcryExertions: 0, rallyingDamage: null,
                        ancestralExerted: false, weaponHand: swingHand, prepared: volley);
                }
                else if (fissure)
                {
                    int radius = SkillRadius(player, skillStats, spell: false, gem.Effect);
                    var end = VolcanicFissureSweep.End(player.Layout, warriorPos, aim, radius);
                    using var mutation = ProjectileMutation(player, advance: false);
                    var attack = CaptureAreaAttack(player, skillId, admittedGem, swingHand, weapon, null, factor, factor, "fissure path")
                        with { ProxyActor = (w.Id, warriorPos), MirageProxy = true };
                    bool Current() => session.Active && player.PlayerLife > 0 && !player.LeavingArea && !player.Closed;
                    ScheduleVolcanicFissureSweep(player, session, warriorPos, end, radius, now, Current,
                        target => target is { Hostile: true, Dead: false, Life: > 0, OwnerId: null },
                        entry =>
                        {
                            var pending = AreaSkillHitStrike(player, skillId, gem, end, end, immediate: true, sequence: 0xffff,
                                actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0, criticalRoll,
                                channelGeneration: null, targetId: 0, repeat: 0, radiusOverride: radius, once: null, repeatDelay: 0,
                                radiusMore: 1, sacrifice: null, swingAt: null, triggeredCurrent: Current, discharge: null,
                                strikeIndex: 0, firstContactAt: null, RuthlessUse.None, priorTargets: null, scaledBlastChaos: 0,
                                singleStrikeTarget: null, onHit: null, scheduledSession: session,
                                cryExerted: false, prepaidRawExtra: 0, baseChaos: 0, hammer: null, retainedAttack: attack, allowMeleeSplash: false,
                                contactTargets: [entry.Key]);
                            if (!pending.IsCompleted) throw new InvalidOperationException("A scheduled fissure contact must not yield.");
                            pending.GetAwaiter().GetResult();
                        });
                    ScheduleFissureEruption(player, session, skillId, gem, warriorPos, end, now, player.ProjectileEpoch,
                        criticalRoll, sequence: 0xffff, repeat: 0, more: 1, cryExerted: false, seismicExerted: false,
                        radiusMore: 1, rallyingDamage: null, prepared: volley, mirage: w.Id);
                }
                else session.ReleaseNow(volley);
            }
        }

        if (landing is { } destination)
            await SendWorldRecord(player, w.Id, InstanceProtocol.Teleport(w.Id, destination.X, destination.Y), null);
        foreach (var pkt in dotPackets)
            await Send(player, pkt, null);

        var deaths = new List<(uint Id, SpawnedMonster Monster)>();
        foreach (var (id, m, hit, damage, hitCode, targetAt, critical, stun, knockback) in hits)
        {
            ushort flags = MonsterHitFlags(blocked: false, critical: critical);
            byte kind = 0x03, angle = HitAngle(targetAt.X - warriorPos.X, targetAt.Y - warriorPos.Y);
            ApplyNativeKnockback(knockback, ref flags, ref kind, ref angle, out ushort speed, out ushort distance);
            await SendWorldRecord(player, w.Id,
                InstanceProtocol.ActionHit(w.Id, 0xffff, id,
                    flags: flags, kind: kind, code: hitCode, angle: angle, u3c: speed, u3e: distance),
                null);
            await NotifyMonsterHit(player, id, m, hit, damage,
                $"Mirage Warrior ({gem.Name})", deaths: deaths, stun: stun);
        }
        foreach (var (id, m) in deaths)
            await MonsterKilled(player, id, m);
    }
}
