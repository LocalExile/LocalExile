using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Mercenary;

public sealed partial class MercenaryModule
{
    /// <summary>Live runtime state for a player's active allied mercenary follower in a combat area.</summary>
    sealed class CompanionRuntime
    {
        public required uint EntityId { get; init; }
        public required SpawnedMonster Monster { get; init; }
        public required HiredMercenary Mercenary { get; init; }
        public required byte SkillLevel { get; init; }
        public required MercenaryTables.Class Kind { get; init; }
        public required MercenaryTables.Build Build { get; init; }
        public required MercenaryEquipment.ComputedStats Computed { get; set; }
        public readonly EnergyShield ShieldPool = new();
        public bool LastSentEsRecharging;
        public readonly RecoupRecovery Recoup = new();
        public List<MonsterKitSkill> BaseKit { get; set; } = [];
        public List<MonsterKitSkill> Kit { get; set; } = [];
        public readonly Dictionary<int, int> EffectToSkillRow = [];
        public readonly Dictionary<int, Dictionary<uint, int>> SupportStatsByEffect = [];
        public ushort[] LastSentSkillIds { get; set; } = [];
        public readonly Dictionary<int, double> Cooldowns = [];
        public double DivineRetributionUntil;
        public readonly AvatarOfFireRotation Avatar = new();
        public (PendingCompanionAttack Attack, double Until, double Next)? StaticStrike;
        public readonly Dictionary<uint, SpawnedMonster> FormationBallistas = [];
        public bool FormationSpawning;
        public SpawnedMonster? HolyRelic;
        public bool HolyRelicSpawning;
        public double NextRelicNova;
        public readonly List<(long Expires, ProjectileUse Use)> VenomBlades = [];
        public readonly List<SpawnedMonster> BindingRelics = [];
        public bool BindingRelicsSpawning;
        public readonly Dictionary<int, double> LastUsedAt = [];
        public PlayerMinions.Aura[] SharedAuras { get; set; } = [];
        public PlayerMinions.Aura? SmiteAura;
        public double SmiteAuraUntil;
        public List<BlasphemyAura> BlasphemyAuras { get; set; } = [];
        public readonly Dictionary<string, HashSet<SpawnedMonster>> BlasphemyRecipients = new(StringComparer.Ordinal);
        public readonly HashSet<SpawnedMonster> BlasphemyInRangeScratch = [];
        public readonly List<ActiveSelfBuff> ActiveSelfBuffs = [];
        public readonly List<ActiveAllyBuff> IssuedAllyBuffs = [];
        /// <summary>The player auras reaching it (its owner's and other players'), and their buff-bar icons.</summary>
        public Dictionary<uint, int>? AuraStats;
        public IReadOnlyDictionary<uint, int>? LinkedFlaskStats;
        public long LastBuffEffectsRevision = -1;
        public IReadOnlyDictionary<uint, int>? LastBuffEffectsStats;
        public List<(ushort Row, uint Source, ushort SkillId)> AuraIcons = [];
        public double LastAuraSync = double.NegativeInfinity;
        /// <summary>The enemy it fights, kept until it dies or gets out of reach.</summary>
        public uint? TargetId;
        /// <summary>When the companion was first blocked chasing <see cref="TargetId"/> (used to switch away from walled targets).</summary>
        public double BlockedTargetSince = double.PositiveInfinity;
        /// <summary>Recently walled/blocked target IDs backed off until the given area time so target selection does not re-lock immediately.</summary>
        public readonly Dictionary<uint, double> BlockedTargetsUntil = [];
        /// <summary>How many attack pool skills it has used, for the every-third secondary turn.</summary>
        public int AttackPoolActions;
        /// <summary>When its last combat voice Function was called (<see cref="CompanionSkillVoiceLocked"/>).</summary>
        public double LastCombatVoice = double.NegativeInfinity;
        public int TectonicSlams;
        public readonly List<CompanionDelayedStrike> ActiveStrikes = [];
        public double OfferingUntil;
        public readonly Queue<uint> DesecratedCorpses = new();
        public readonly Dictionary<bool, SpawnedMonster> Skitterbots = [];
        public bool SkitterbotsSpawning;
        public (int X, int Y)? ArcticTrailAt;
        public (double Until, int Hits, int TakenPercent) VaalIceShell;
        public double DrainRecoveryCarry;
        public LeechRecoveryState? SoulrendLeech;
        public readonly List<CompanionTrap> ActiveTraps = [];
        public readonly List<(uint Id, double RemoveAt)> RetiringTrapVisuals = [];
        public readonly List<CompanionGround> ActiveGrounds = [];
        public double EarthquakeUntil;
        public CompanionCyclone? Cyclone;
        public (PendingCompanionAttack Attack, double Interval, double NextPulse, int Stages)? DivineIre;
        public (MonsterAttack FirstHit, int Charges, double Expires)? Immolation;
        public readonly Dictionary<uint, SpawnedMonster> DominatedSentinels = [];
        public readonly Dictionary<uint, SpawnedMonster> Spectres = [];
        public bool SpectreSpawning;
        public readonly Dictionary<uint, SpawnedMonster> WeaponFighters = [];
        public readonly List<CompanionSummon> ActiveSummons = [];
        public int GuardPoolRemaining;
        public int GuardAbsorbPct;
        public double GuardUntil = double.NegativeInfinity;
        public double LastTick;
        public double LastDamagedAt = double.NegativeInfinity;
        public double LastBlasphemySync = double.NegativeInfinity;
        public double RegenCarry;
        public double PoisonChaosCarry;
        public double PoisonNonChaosCarry;
        public readonly global::Game.CompanionHitRecovery HitRecovery = new();
        public required Action<Player, CompanionRuntime> OnLifeDepleted { get; init; }
        public readonly global::Game.CompanionCharges Charges = new();
        public bool NextOffHand;
        public readonly HashSet<uint> WitheringStepTargets = [];
        public (double Until, int Radius, int Stacks, double WitherSeconds) WitheringStep;
        public int IntimidatingExerts;
        public double NextSpiderPulse;
        public readonly HashSet<SpawnedMonster> PrideTargets = [];
        public PlayerMinions.Aura? VaalVitalityAura;
        public double VaalVitalityEnds;
        public PendingCompanionAttack? BladefallSource;
        public double NextBladefallVolley;
        public readonly SoulEaterState Souls = new(nonPlayer: true);
        public readonly StolenMods Stolen = new();
        public bool TakingFireDotLastTick;
        public double LastStoppedTakingFireDotAt = double.NegativeInfinity;
        public double NextSquirmingWormsAt;
        public readonly PriorityQueue<double, double> Trauma = new();
        public double FeastReadyAt;
        public PendingCompanionAttack? PendingAttack;
        /// <summary>The element its last Wild Strike rolled: that use's conversion and follow-up.</summary>
        public DamageType? StrikeElement;
        public uint LastSentEs;
        public bool Closed;
    }

    sealed record BlasphemyAura(string CanonicalName, Dictionary<uint, int> Stats, double Radius);
    sealed record ActiveSelfBuff(int Effect, ushort BuffRow, ushort Tag, IReadOnlyDictionary<uint, int> Stats, double Until);
    static readonly IReadOnlyDictionary<uint, int> EmptyAllyBuffStats = new Dictionary<uint, int>();

    sealed record ActiveAllyBuff(
        Player Recipient,
        GameArea Area,
        uint SourceEntityId,
        int Effect,
        ushort BuffRow,
        ushort Tag,
        IReadOnlyDictionary<uint, int> Stats,
        double Until,
        bool IsGuardAlly = false,
        int Strength = 0);

    static int AllyBuffStrength(IReadOnlyDictionary<uint, int> stats)
    {
        long total = 0;
        foreach (var v in stats.Values)
            total += Math.Abs((long)v);
        return (int)Math.Min(int.MaxValue, total);
    }

    /// <summary>Copy-on-write per-player ally-buff storage: writes synchronize on <c>gate</c> and publish an immutable
    /// array so <see cref="WithCompanionAllyBuffStats"/> reads O(1) lock-free with zero allocations on the hot stat path.</summary>
    sealed class PlayerAllyBuffHolder
    {
        readonly Lock gate = new();
        volatile ActiveAllyBuff[] entries = [];

        public ActiveAllyBuff[] Snapshot() => entries;

        public void Add(ActiveAllyBuff grant)
        {
            lock (gate)
            {
                var current = entries;
                var next = new ActiveAllyBuff[current.Length + 1];
                Array.Copy(current, next, current.Length);
                next[current.Length] = grant;
                entries = next;
            }
        }

        public bool Remove(uint sourceEntityId, int effect, ushort tag)
        {
            lock (gate)
            {
                var current = entries;
                int keep = 0;
                for (int i = 0; i < current.Length; i++)
                {
                    var x = current[i];
                    if (x.SourceEntityId == sourceEntityId && x.Effect == effect && x.Tag == tag) continue;
                    keep++;
                }
                if (keep == current.Length) return false;
                if (keep == 0) { entries = []; return true; }
                var next = new ActiveAllyBuff[keep];
                int w = 0;
                for (int i = 0; i < current.Length; i++)
                {
                    var x = current[i];
                    if (x.SourceEntityId == sourceEntityId && x.Effect == effect && x.Tag == tag) continue;
                    next[w++] = x;
                }
                entries = next;
                return true;
            }
        }

        public ActiveAllyBuff[] ClearAll()
        {
            lock (gate)
            {
                var prev = entries;
                entries = [];
                return prev;
            }
        }
    }
    static MercenaryEquipment.Wearer ReadCompanionWearer(Player player, CompanionRuntime comp, double now,
        MercenaryEquipment.Wearer watch = ~MercenaryEquipment.Wearer.None)
    {
        const MercenaryEquipment.Wearer FortMask =
            MercenaryEquipment.Wearer.Fortified | MercenaryEquipment.Wearer.MaximumFortification;
        var state = MercenaryEquipment.ReadWearer(comp.Monster, now, watch & ~FortMask);
        if ((watch & FortMask) != 0)
        {
            var stacks = CompanionFortificationAtLocked(player, comp.Monster, now);
            if (stacks.Current > 0)
            {
                state |= MercenaryEquipment.Wearer.Fortified;
                if (stacks.Maximum > 0 && stacks.Current >= stacks.Maximum)
                    state |= MercenaryEquipment.Wearer.MaximumFortification;
            }
        }
        if ((watch & MercenaryEquipment.Wearer.Leech) == 0) return state & watch;
        var active = comp.HitRecovery.ActiveLeech(now);
        if (active.Life) state |= MercenaryEquipment.Wearer.LifeLeech;
        if (active.EnergyShield || comp.SoulrendLeech?.Active(now) == true)
            state |= MercenaryEquipment.Wearer.ShieldLeech;
        return state & watch;
    }

    static Dictionary<uint, int> BuildCompanionOnslaughtBuffStats(MonsterModEffects effects)
    {
        var stats = new Dictionary<uint, int>();
        MercenaryEquipment.ApplyMercenaryOnslaught(stats, effects[Stat.OnslaughtEffectPlusPct],
            effects[Stat.BaseAvoidChillPctWhileHaveOnslaught]);
        MercenaryEquipment.ApplyOnslaughtEquipment(stats, key => effects[key]);
        return stats;
    }

    const ushort CompanionOnslaughtRow = 215;
    const int CompanionOnslaughtKey = int.MaxValue;
    sealed record CompanionDelayedStrike(uint MarkerId, bool HasVisual, MonsterAttack Attack, int Effect,
        (int X, int Y) At, double Radius, double StrikeAt, string? ImpactArt, double ImpactSeconds)
    {
        /// <summary>What it does to the enemies in its area every half second before it goes off (Frost Bomb).</summary>
        public CompanionStrikePulse? Pulse { get; init; }
        public double NextPulseAt { get; init; }
        public bool StrikesTogether { get; init; }
    }
    sealed record CompanionStrikePulse(string Art, int Exposure, int Recovery, double Seconds);
    sealed record CompanionTrap(uint id, MonsterAttack payload, int effect, (int X, int Y) at,
        double armedAt, double expiresAt, double triggerRadius, bool hasVisual, bool expiresToTrigger)
    {
        public readonly uint Id = id;
        public readonly MonsterAttack Payload = payload;
        public readonly int Effect = effect;
        public readonly (int X, int Y) At = at;
        public double ArmedAt { get; init; } = armedAt;
        public bool Mine { get; init; }
        public bool CannotRearm { get; init; }
        public bool SkitterTriggered { get; init; }
        public readonly double ExpiresAt = expiresAt;
        public readonly double TriggerRadius = triggerRadius;
        public readonly bool HasVisual = hasVisual;
        public readonly bool ExpiresToTrigger = expiresToTrigger;
    }
    sealed class CompanionShieldCharge((int X, int Y) start)
    {
        public (int X, int Y) Previous = start;
        public readonly HashSet<uint> PathTargets = [];
    }

    sealed class CompanionGround(MonsterAttack attack, int effect, (int X, int Y) at, double radius,
        double expiresAt, double nextTickAt, double interval = .5, double damageScale = .35,
        bool useOffHand = false, uint markerId = 0)
    {
        public readonly MonsterAttack Attack = attack;
        public readonly int Effect = effect;
        public readonly (int X, int Y) At = at;
        public readonly double Radius = radius;
        public readonly double ExpiresAt = expiresAt;
        public double NextTickAt = nextTickAt;
        public readonly double Interval = interval;
        public readonly double DamageScale = damageScale;
        public readonly bool UseOffHand = useOffHand;
        public readonly uint MarkerId = markerId;
    }
    sealed class CompanionSummon(int sourceEffect, MonsterAttack bodyAttack, (int X, int Y) at,
        double expiresAt, double nextActAt)
    {
        public SpawnedMonster? FiringTotem { get; init; }
        public (SpawnedMonster Body, (int X, int Y) Aim)? Formation { get; init; }
        public readonly int SourceEffect = sourceEffect;
        public uint RaySourceId { get; init; }
        public readonly MonsterAttack BodyAttack = bodyAttack;
        public readonly (int X, int Y) At = at;
        public readonly double ExpiresAt = expiresAt;
        public double NextActAt = nextActAt;
        public int OwnerMeleeDamageMore { get; init; }
        public int OwnerActivationRange { get; init; }
    }
    const int SteelskinAllyEffect = 10614;

    sealed record CompanionCyclone(PendingCompanionAttack Attack, double Ends, double Interval, double SpeedScale, double Next);
    sealed record CompanionDomination(Player Owner, CompanionRuntime Source, double Until, double SentinelSeconds, int Limit);
    static readonly RuleTable<SpawnedMonster, Dictionary<uint, CompanionDomination>> CompanionDominations = new();

    sealed record PendingCompanionAttack(MonsterKitSkill Skill, MonsterAttack ScaledAttack, uint TargetId,
        SpawnedMonster Target, (int X, int Y) From, (int X, int Y) Aim, double ContactAt, int Generation,
        bool UseOffHand, (int X, int Y)? TravelLanding = null, ushort Sequence = 0xffff, Player? GuardRecipient = null,
        CompanionShieldCharge? Charge = null, uint ProtectionTarget = 0, bool IntimidatingExert = false);

    sealed record BuiltCompanionKit(
        List<MonsterKitSkill> BaseKit,
        List<MonsterKitSkill> ScaledKit,
        Dictionary<int, int> EffectToSkillRow,
        Dictionary<int, Dictionary<uint, int>> SupportStatsByEffect,
        PlayerMinions.Aura[] SharedAuras,
        List<BlasphemyAura> BlasphemyAuras);

    readonly record struct CompanionOffence(
        MonsterAttack Attack,
        int BaseCritPermyriad,
        int CriticalIncrease,
        int CriticalMultiplier,
        int AdditionalAccuracy,
        int AdditionalAccuracyPct,
        Penetration.PerType Penetration,
        bool CannotCrit,
        bool IgnoreEvasion,
        IReadOnlyDictionary<uint, int>? SkillStats,
        bool OffHand,
        bool CannotInflictAilments,
        MonsterIgnites.Settings Ignite,
        MonsterIgnites.Settings Bleed,
        MonsterPoisons.Settings Poison,
        IReadOnlyDictionary<uint, int>? WeaponLocal,
        int AdditionalWitherChance,
        int AdditionalChains,
        int PierceCount,
        bool AlwaysPierce,
        bool ProjectilesReturn,
        bool ProjectilesNova,
        int ProjectileSpeedPct,
        double AreaScaleFactor,
        int ExtraTrapsToThrow,
        int ExtraTrapsAllowed,
        int ExtraTotemsAllowed,
        bool OverrideFinalCrit = false);

    const double CompanionTeleportDistance = 120.0;
    const double CompanionFollowDistance = 14.0;
    const double CompanionAggroRange = 75.0;
    const double CompanionOwnerMaxRange = 95.0;
    const double OutOfCombatDelaySeconds = 4.0;
    const double OutOfCombatRegenPerSecondFraction = 0.08; // 8%/s out-of-combat regen

    // ---- Spawning & Despawning ------------------------------------------------------------------------------------------------

    Task OnPlayerResurrected(Player player)
    {
        // A resurrection that changes areas will spawn the follower on entry to the new area.
        if (player.Closed || player.LeavingArea || player.Companion is not null || !CanHaveCompanionInArea(player))
            return Task.CompletedTask;

        return ResurrectCompanionAsync(player);
    }

    async Task ResurrectCompanionAsync(Player player)
    {
        var gate = TransitionGate(player);
        await gate.WaitAsync();
        try
        {
            if (player.Closed || player.LeavingArea || player.Companion is not null || !CanHaveCompanionInArea(player))
                return;
            var area = player.Area;
            var expectedInstance = player.Instance;
            long epoch = CurrentAreaEpoch(player);
            var roster = LoadRoster(player);
            var key = ActiveCompanionKey(player, roster);
            bool spawned = await SpawnActiveCompanionIfEligible(
                player, roster, expectedArea: area, expectedEpoch: epoch);
            if (spawned && key is byte k && SameOpenArea(player, area, epoch) && IsHideout(player))
                await DespawnLoadoutNpcForKey(player, area, expectedInstance, k);
        }
        finally { gate.Release(); }
    }

    [ThreadStatic] static List<EntityId>? presenceCandidates;

    // Presence belongs to the wearer. The owner's position and the follower's own unique rarity do not count.
    internal static MercenaryEquipment.Presence PresenceAtLocked(Player player, (int X, int Y) at, double now,
        MercenaryEquipment.Presence watched)
    {
        var nearby = MercenaryEquipment.Presence.None;
        var area = player.Area;
        if (watched == nearby || area.Monsters.Count == 0 || !double.IsFinite(now)) return nearby;
        var candidates = presenceCandidates ??= [];
        candidates.Clear();
        area.Grid.Near(at, PresenceRadius + GameArea.WalkSlack, candidates);
        for (int i = 0; i < candidates.Count; i++)
        {
            if (!area.Monsters.TryGetValue(candidates[i].Value, out var enemy)
                || !enemy.Hostile || enemy.Dead || enemy.Life == 0 || Dist(at, enemy.Walk.Position(now)) > PresenceRadius)
                continue;
            if (enemy.Rarity == MonsterRarity.Unique) nearby |= MercenaryEquipment.Presence.Unique;
            if ((watched & MercenaryEquipment.Presence.Pinnacle) != 0 && BossMods.Has(enemy.Variety, BossMods.PinnacleAtlasBoss))
                nearby |= MercenaryEquipment.Presence.Pinnacle;
            if ((nearby & watched) == watched) break;
        }
        return nearby & watched;
    }

    async Task<bool> SpawnActiveCompanionIfEligible(Player player, RosterState roster, (int X, int Y)? spawnAt = null,
        KeptCompanion? resume = null, GameArea? expectedArea = null, long? expectedEpoch = null)
    {
        var area = expectedArea ?? player.Area;
        var expectedInstance = player.Instance;
        long epoch = expectedEpoch ?? CurrentAreaEpoch(player);
        if (!CanKeepCompanion(player, area, epoch) || !CanHaveCompanionInArea(player)) return false;
        if (EffectiveInvitedKey(player, roster) is not byte key) return false;
        if (!roster.Slots.TryGetValue(key, out var merc) || merc.Dead) return false;
        if (merc.IsPermanent && withdrawnMercenaries.TryGetValue(player, out var withdrawn)
            && withdrawn.TryGetValue(key, out int seed) && seed == merc.Seed) return false;
        if (MercenaryTables.ClassOf(merc.ClassRow) is not { } kind
            || MercenaryTables.BuildOf(merc.BuildRow) is not { } build) return false;
        if (Monsters.Find(kind.AlliedPath) is not { Supported: true } allied) return false;
        if (States(allied, MercenaryWire.HiredStates) is not { } hired) return false;

        if (resume is null)
        {
            await DespawnCompanion(player);
            if (!CanKeepCompanion(player, area, epoch) || !CanHaveCompanionInArea(player)) return false;
        }
        else if (resume.Key != key || resume.Seed != merc.Seed) return false;

        var invRow = PlayerInventories.MercenaryRowForKey(key);
        var items = invRow is byte r ? ItemsOf(player).Items(r) : [];
        var looks = MercenaryEquipment.VisualsFromItems(kind, build, items);
        var computed = MercenaryEquipment.ComputeStats(player, kind, build, merc.Level, AreaLevelOf(player), items, merc.IsPermanent, merc.Skills);
        var at = resume is null ? spawnAt ?? NextToPlayer(player, Math.Clamp(allied.ObjectSize - 1, 0, 127)) : default;
        if (computed.Watched != MercenaryEquipment.Presence.None)
        {
            var nearby = MercenaryEquipment.Presence.None;
            using (ProjectileMutation(player))
            {
                double now = AreaTime(player);
                bool hasPos = resume is null;
                if (resume is not null && player.Area.Monsters.TryGetValue(resume.Id, out var kept))
                {
                    at = kept.Walk.Position(now);
                    hasPos = true;
                }
                if (hasPos) nearby = PresenceAtLocked(player, at, now, computed.Watched);
            }
            if (nearby != MercenaryEquipment.Presence.None)
                computed = MercenaryEquipment.ComputeEquipped(player, kind, build, merc.Level, AreaLevelOf(player), items,
                    merc.IsPermanent, merc.Skills, null, false, nearby);
        }
        uint initialEs = computed.StartsWithEmptyShield ? 0 : computed.MaxEnergyShield;
        byte skillLevel = merc.IsPermanent ? (byte)MercenaryTables.EffectiveLevel(merc.Level, AreaLevelOf(player)) : merc.Level;
        var builtKit = BuildCompanionKit(player, allied, merc, skillLevel, computed);
        var actorSkills = BuildCompanionActorSkills(player, allied, merc, skillLevel, builtKit.ScaledKit);
        uint id;
        SpawnedMonster monster;
        if (resume is not null)
        {
            id = resume.Id;
            if (!area.Monsters.TryGetValue(id, out monster!) || !monster.IsAlliedCompanion
                || monster.Dead || monster.Life == 0) return false;
            monster.IsPermanentCompanion = merc.IsPermanent;
        }
        else
        {
            string displayName = MercenaryTables.FormatName(merc.FirstNameHash32, merc.SecondNameHash32) ?? build.Name;
            id = await SpawnMonster(player, allied, merc.Level, MonsterRarity.Unique, at.X, at.Y,
                friendly: true, instanceOwned: false, scripted: true, ownedLooks: looks,
                mods: computed.Mods, extraStats: computed.ClientStats,
                owned: (_, m) =>
                {
                    m.IsAlliedCompanion = true;
                    m.IsPermanentCompanion = merc.IsPermanent;
                },
                ownedCurrent: () => CanKeepCompanion(player, area, epoch) && CanHaveCompanionInArea(player),
                ownedAdmission: () => CanKeepCompanion(player, area, epoch) && CanHaveCompanionInArea(player),
                ownedSkills: actorSkills,
                ownedBaseData: _ => MercenaryWire.AlliedBaseData(player.Id),
                ownedMaximumLife: computed.MaxLife, ownedMaximumEnergyShield: computed.MaxEnergyShield,
                ownedEnergyShield: initialEs,
                shape: m => m with
                {
                    Name = displayName,
                    Team = MercenaryWire.AlliedTeam,
                    IsMinion = true,
                    StateMachine = hired,
                    MercenaryBuild = build.Hash16,
                    NpcFlags = 0,
                    Stats = computed.ClientStats,
                });
            if (id == 0) return false;
            if (!CanKeepCompanion(player, area, epoch) || !CanHaveCompanionInArea(player)
                || !area.Monsters.TryGetValue(id, out monster!))
            {
                await CleanupAbortedCompanionSpawn(player, area, expectedInstance, id);
                return false;
            }
            area.Stats.Created(id, computed.ClientStats);
        }

        monster.States = hired;
        monster.Mods = computed.Mods;
        monster.Aggro = true;
        RecordEntitySync(player, id, looks, computed.ClientStats, monster.Life);
        RecordPlayerSnapshot(player);

        var runtime = new CompanionRuntime
        {
            EntityId = id,
            OnLifeDepleted = (owner, active) =>
            {
                HashSet<Player>? refresh = null;
                HandleCompanionDeathLocked(owner, active, enqueuePackets: true, ref refresh);
            },
            Monster = monster,
            Mercenary = merc,
            SkillLevel = skillLevel,
            Kind = kind,
            Build = build,
            Computed = computed,
            BaseKit = builtKit.BaseKit,
            Kit = builtKit.ScaledKit,
            SharedAuras = builtKit.SharedAuras,
            BlasphemyAuras = builtKit.BlasphemyAuras,
            LastSentSkillIds = [.. actorSkills.Select(s => s.Id)],
            LastTick = AreaTime(player),
            LastSentEs = initialEs,
        };
        foreach (var (eff, row) in builtKit.EffectToSkillRow) runtime.EffectToSkillRow[eff] = row;
        foreach (var (eff, supp) in builtKit.SupportStatsByEffect) runtime.SupportStatsByEffect[eff] = supp;
        runtime.ShieldPool.SetMaximum(computed.MaxEnergyShield, refill: initialEs != 0);
        runtime.Avatar.Reconcile(null, 0, computed.AvatarHosts, runtime.LastTick);

        if (resume is not null)
        {
            runtime.LastCombatVoice = resume.LastCombatVoice ?? double.NegativeInfinity;
            if (!computed.StartsWithEmptyShield) runtime.ShieldPool.Restore(resume.Shield, runtime.LastTick);
            runtime.LastSentEs = runtime.ShieldPool.Current;
            runtime.LastSentEsRecharging = runtime.ShieldPool.Recharging;
            foreach (var (effect, ready) in resume.Cooldowns) runtime.Cooldowns[effect] = ready;
            foreach (var (effect, used) in resume.LastUsedAt) runtime.LastUsedAt[effect] = used;
        }

        var activeHandle = new ActiveCompanion(id, monster, merc.IsPermanent)
        {
            EquippedUniqueCount = computed.EquippedUniqueCount,
            OnBlockLocked = now => OpenCompanionRetributionLocked(player, runtime, now),
            DivertDamageToLifeLocked = (p, amount, now) => ApplyCompanionDamageLocked(p, runtime, amount, now,
                enqueueDeathPackets: true, out _, out _, diverted: true),
            OnBlockedHitLocked = (attacker, source, now) => TriggerCompanionTempestShieldLocked(player, runtime, attacker, source, now),
            ExtraSpellBlock = () => CompanionTempestShieldStats(player, runtime)?.GetValueOrDefault(Stat.ShieldSpellBlockPct) ?? 0,
            OnEnemyTravelLocked = (enemy, from, now) => TriggerCompanionBindingRelicLocked(player, runtime, enemy, from, now),
            CurrentEnergyShield = () => runtime.ShieldPool.Current,
            EnergyShieldFull = () => runtime.ShieldPool.Full,
            ActionSpeedFloorAura = computed.HasActionSpeedFloorAura,
            PerquilsToeAura = computed.HasPerquilsToeAura,
            KingmakerAura = computed.KingmakerAura,
            ApplyDamageLocked = (p, amount, now) => ApplyCompanionDamageLocked(p, runtime, amount, now),
            ModifyTakenHitLocked = (amount, now) => ConsumeCompanionIceShell(player, runtime, amount, now),
            ApplyTypedDamageLocked = (p, amount, bypassEs, now) => ApplyCompanionDamageLocked(p, runtime, amount, now, bypassEnergyShield: bypassEs, isHit: false),
            ApplyHitTypedDamageLocked = (p, amount, bypassEs, now) => ApplyCompanionDamageLocked(p, runtime, amount, now, bypassEnergyShield: bypassEs, isHit: true),
            ApplyDamageAsync = (p, amount, now) => ApplyCompanionDamageAsync(p, runtime, amount, now),
            RecoverEnergyShieldLocked = (p, amount) =>
            {
                int ceiling = global::Game.CompanionRecoveryCeilingPct(monster);
                uint shieldCap = (uint)((long)runtime.ShieldPool.Maximum * ceiling / 100);
                runtime.ShieldPool.Recover(amount, shieldCap);
                if (runtime.LastSentEs == runtime.ShieldPool.Current) return;
                runtime.LastSentEs = runtime.ShieldPool.Current;
                p.Area.Life.Set(runtime.EntityId, AreaLife.EnergyShieldPool, runtime.LastSentEs);
            },
            OnHitEnemy = (p, target) => OnCompanionHitEnemyLocked(p, runtime, target, AreaTime(p)),
        };

        runtime.FeastReadyAt = runtime.LastTick + FeastOfFleshIntervalMs / 1000d;
        runtime.HitRecovery.Bind(activeHandle, runtime.ShieldPool, () =>
        {
            var hands = runtime.Computed.Weapons;
            return (hands.MainHand?.ItemClass is "Staff" or "Warstaff", hands.HasShield);
        });
        activeHandle.Ward.SetMaximum(computed.MaxWard);
        var aegisSkills = SkillsFor(player);
        bool hasAegis = false;
        foreach (var rolled in merc.Skills)
        {
            if (MercenaryTables.SkillOf(rolled.SkillRow) is not { GrantedEffect: var effect }
                || aegisSkills.EffectId(effect) != "PhysicalAegisMercenary"
                || NativeMonsterSkillStats(aegisSkills, effect, skillLevel) is not { } native) continue;
            int maximum = native.GetValueOrDefault(Stat.AegisUniqueShieldMaxValue);
            int delay = native.GetValueOrDefault(Stat.AegisRechargeDelayMs);
            if (maximum <= 0 || delay <= 0) continue;
            var aegis = activeHandle.PhysicalAegis;
            aegis.Install(maximum, delay / 1000d, native.GetValueOrDefault(Stat.ActiveSkillDisplayAegisVariation));
            hasAegis = true;
            break;
        }
        if (resume is not null)
        {
            // Publish any remapped/added/removed skills, equipment or stat deltas against the retained origin before resuming AI.
            IReadOnlyList<GrantedSkill> oldSkills = [];
            IReadOnlyList<VisibleItem>? oldLooks = null;
            IReadOnlyList<(uint Key, int Value)>? oldStats = null;
            if (player.MinionOrigins.TryGetValue(id, out var retainedOrigin))
            {
                oldSkills = retainedOrigin.Object.Skills ?? [];
                oldLooks = retainedOrigin.Object.Equipped;
                oldStats = retainedOrigin.Object.Stats;
                player.MinionOrigins.TryUpdate(id, retainedOrigin with
                {
                    Object = retainedOrigin.Object with
                    {
                        Equipped = looks,
                        Skills = actorSkills,
                        Stats = computed.ClientStats,
                    },
                }, retainedOrigin);
            }
            var skillCatalog = SkillsFor(player);
            monster.SkillIds =
            [
                .. actorSkills.Select(s => skillCatalog.EffectsPerLevel((int)s.EffectsPerLevelRow) is { } ge
                    ? (ge.Effect, s.Id) : (-1, (ushort)0)).Where(static x => x.Item1 >= 0),
            ];
            var nextIds = actorSkills.Select(static s => s.Id).ToHashSet();
            ushort[] removedIds = [.. oldSkills.Select(static s => s.Id).Where(oldId => !nextIds.Contains(oldId)).Distinct()];
            if (!player.Area.Stats.HasWritten(id) && oldStats is { Count: > 0 })
                player.Area.Stats.Created(id, oldStats);
            player.Area.Stats.SetAll(id, computed.ClientStats);
            if (runtime.ShieldPool.Recharging)
            {
                int esRecovery = (int)Math.Clamp(Math.Floor(
                    EnergyShield.PredictionPerMinute(runtime.ShieldPool.Maximum, stat => computed.Mods.Effects[stat], recharging: true)), 0, int.MaxValue);
                SetStats(player, id, [(Stat.EnergyShieldRecoveryPerMinute, esRecovery)]);
            }
            if (oldLooks is not null && !LooksEqual(oldLooks, looks))
            {
                var dummyObj = new MonsterObject(0, 0, monster.Life, allied.ComponentsOrBase) { Equipped = looks };
                if (InstanceEntities.MonsterEquipmentUpdate(id, dummyObj) is { } equipUpdate)
                    await SendWorldRecord(player, id, equipUpdate, $"0x02bc mercenary 0x{id:x} resume equipment update",
                        still: () => CanKeepCompanion(player, area, epoch));
            }
            if (removedIds.Length > 0 || !SkillsEqual(oldSkills, actorSkills))
            {
                await SendWorldRecord(player, id, InstanceEntities.PlayerSkillsChange(id, actorSkills, removedIds),
                    $"0x02bc mercenary 0x{id:x} resume skills update ({actorSkills.Count} skills)",
                    still: () => CanKeepCompanion(player, area, epoch));
            }
        }

        if (!CanKeepCompanion(player, area, epoch) || !CanHaveCompanionInArea(player))
        {
            await CleanupAbortedCompanionSpawn(player, area, expectedInstance, id);
            return false;
        }
        companions.AddOrUpdate(player, runtime);
        player.Companion = activeHandle;
        if (hasAegis)
        {
            double aegisNow = AreaTime(player);
            activeHandle.PhysicalAegis.Changed = () =>
                PresentCompanionAegis(player, activeHandle,
                    area.Driven && area.Frame > 0 ? area.Time : player.Clock.Elapsed.TotalSeconds, area);
            PresentCompanionAegis(player, activeHandle, aegisNow, area);
        }
        SyncCompanionResistanceAuras(player, id, computed.TyrantResistance, computed.EyeResistance);
        SyncAllyEquipmentEnemyAuras(player, id, computed.HelmetEnemyAuras, computed.HasGarbNoCritAura);
        if (HasCompanionAllyAura(activeHandle, id, out bool hasKingmaker))
            NotifyCompanionAllyAurasChanged(player, hasKingmaker);
        if (runtime.SharedAuras.Length > 0)
            SyncCompanionSharedAuras(player, activeHandle, runtime.SharedAuras, AreaTime(player), scaleByLuminary: true);
        runtime.LastBuffEffectsRevision = GameEvents.CompanionBuffEffects.Revision;
        runtime.LastBuffEffectsStats = computed.StatValues;
        SyncCompanionBuffEffectsOutsideLock(
            player, id, computed.StatValues, SnapshotCompanionShrineRowsLocked(runtime));

        if (resume is not null)
        {
            context.Log($"{player.Layout.Id}: resumed mercenary {build.Name} (key {key}) on 0x{id:x}");
            return true;
        }
        try
        {
            await SendCompanionMinion(player, id, listed: true,
                still: () => CanKeepCompanion(player, area, epoch) && CanHaveCompanionInArea(player));
        }
        catch (Exception ex) when (IsOutputFailure(player, ex))
        {
            // Companion state is already committed; re-entry reconciles the client view.
        }
        context.Log($"{player.Layout.Id}: spawned {(merc.IsPermanent ? "permanent" : "temporary")} mercenary {build.Name} (key {key}, lvl {merc.Level}, {actorSkills.Count} skills) as 0x{id:x}");
        return true;
    }

    async Task CleanupAbortedCompanionSpawn(Player player, GameArea area, InstanceState? expectedInstance,
        uint entityId)
    {
        void ClearArea(GameArea a)
        {
            a.Monsters.Remove(entityId);
            a.Stats.Removed(entityId);
            a.Buffs.Clear(entityId, PhysicalAegisBuffRow, entityId);
            a.Buffs.Clear(entityId, PhysicalAegisDepletedBuffRow, entityId);
            a.Buffs.Clear(entityId, PhysicalAegisPersistBuffRow, entityId);
        }
        if (!area.Driven || area.Owned) ClearArea(area);
        else area.Defer(ClearArea);
        if (ReferenceEquals(player.Area, area))
        {
            player.MinionOrigins.TryRemove(entityId, out _);
            RemoveEntitySync(player, entityId);
            lastPlayerSnapshot.Remove(player);
        }
        await RemoveWorldObjectInArea(player, area, expectedInstance, entityId,
            removeBlocker: false, unregisterHideoutEditor: false,
            $"0x02bd remove aborted companion spawn 0x{entityId:x}");
    }

    static bool SkillsEqual(IReadOnlyList<GrantedSkill> a, IReadOnlyList<GrantedSkill> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Id != y.Id || x.EffectsPerLevelRow != y.EffectsPerLevelRow
                || x.StatSetsPerLevelRow != y.StatSetsPerLevelRow || x.CooldownMs != y.CooldownMs
                || x.CooldownBypassType != y.CooldownBypassType || x.Parent != y.Parent
                || x.Supports.Count != y.Supports.Count || x.ExtraStatSets.Count != y.ExtraStatSets.Count)
                return false;
            var xs = x.Stats;
            var ys = y.Stats;
            int xCount = xs?.Count ?? 0, yCount = ys?.Count ?? 0;
            if (xCount != yCount) return false;
            for (int j = 0; j < xCount; j++)
                if (xs![j] != ys![j]) return false;
        }
        return true;
    }

    async Task DespawnCompanion(Player player)
    {
        uint entityId;
        List<uint> cleanupIds;
        GameArea expectedArea = player.Area;
        InstanceState? expectedInstance = player.Instance;
        HashSet<Player>? allyRefresh = null;
        using (ProjectileMutation(player))
        {
            if (!companions.TryGetValue(player, out var comp)) return;
            expectedArea = player.Area;
            expectedInstance = player.Instance;
            companions.Remove(player);
            comp.Closed = true;
            entityId = comp.EntityId;
            cleanupIds = CollectAndClearCompanionObjects(player, comp);
            ClearCompanionSharedAuras(player, entityId);
            ClearCompanionBlasphemyAurasLocked(player, comp, AreaTime(player));
            ClearCompanionTauntsLocked(player, entityId);
            ClearCompanionSelfBuffs(player, comp);
            ClearCompanionAllyBuffsLocked(player, comp, ref allyRefresh);
            bool hadAllyAura = HasCompanionAllyAura(player.Companion, entityId, out bool hadKingmaker);
            if (player.Companion is { } activeComp && activeComp.EntityId == entityId)
            {
                ClearCompanionBootEffectsLocked(activeComp);
                player.Companion = null;
            }
            if (hadAllyAura) NotifyCompanionAllyAurasChanged(player, hadKingmaker);
            RemoveEntitySync(player, entityId);
            player.Area.Monsters.Remove(entityId);
            if (player.Instance?.World.Area is { } worldArea)
                worldArea.Monsters.Remove(entityId);
            player.MinionOrigins.TryRemove(entityId, out _);
        }
        RefreshAllyBuffRecipientsOutsideLock(allyRefresh, player);
        GameEvents.SyncCompanionBuffEffects(player, entityId, EmptyCompanionStats);
        foreach (uint objId in cleanupIds)
            await RemoveWorldObjectInArea(player, expectedArea, expectedInstance, objId,
                removeBlocker: false, unregisterHideoutEditor: false,
                $"0x02bd despawn mercenary object 0x{objId:x}");
        if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, expectedArea))
        {
            try
            {
                await SendCompanionMinion(player, entityId, listed: false,
                    still: () => !player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, expectedArea));
            }
            catch (Exception ex) when (IsOutputFailure(player, ex))
            {
                // Continue removing the companion for co-op peers in expectedArea.
            }
        }
        await RemoveWorldObjectInArea(player, expectedArea, expectedInstance, entityId,
            removeBlocker: false, unregisterHideoutEditor: false,
            $"0x02bd despawn mercenary companion 0x{entityId:x}");
    }

    /// <summary>Kind of a hired Mercenary in the owner's Actor minion list (0x0100). The client's party-frame update
    /// (0x140227800) draws the top-left Mercenary portrait and life bar (MercPartyMember, MercLife) for a minion of
    /// this kind whose source skill's action is Melee (0xb188): the default attack, PlayerMelee at FirstSkillId. It
    /// then takes the Mercenary from the 0xa2 roster: the invited key, else the temporary key 3.</summary>
    const ushort MercenaryMinionType = 0x49;

    Task SendCompanionMinion(Player player, uint entityId, bool listed, Func<bool>? still = null)
    {
        byte[] bytes = InstanceEntities.PlayerMinionsChange(player.Id,
            [new(entityId, listed ? SkillCatalog.FirstSkillId : (ushort)0, MercenaryMinionType)],
            CanDetonateMines(player));
        return SendOwnWorldRecord(player, bytes,
            $"0x02bc player minion {(listed ? "add" : "remove")} mercenary 0x{entityId:x}",
            still is null ? null : () => still() ? bytes : null);
    }

    async Task OnPlayerLeaving(Player player, string why)
    {
        CloseCompanionTransient(player);
        // Leaving the area mid-duel forfeits it, as dying does; leaving mid-delay after losing cleans up leavers immediately.
        if (Peek(player) is { } run)
        {
            if (run.Stage is Stage.Duel or Stage.Countdown && IsDuelInitiator(player, run))
                await LoseDuel(player, run, $"the initiator left the area ({why})", leaving: true);
            else if (run.Stage is Stage.Duel or Stage.Countdown && ClientHasQuestFlag(player, MercenaryCombatStartedFlag))
                await SetQuestFlags(player, [MercenaryCombatStartedFlag], on: false);
            else if (run.Stage == Stage.Failed && (IsDuelInitiator(player, run) || !Members(player).Any()))
                await RemoveFailedLeavers(player, run);
        }
    }

    void CloseCompanionTransient(Player player)
    {
        BumpAreaEpoch(player);
        HashSet<Player>? allyRefresh = null;
        uint clearedCompanionId = 0;
        using (ProjectileMutation(player))
        {
            if (companions.TryGetValue(player, out var comp))
            {
                clearedCompanionId = comp.EntityId;
                comp.Closed = true;
                RetirePlacedObjects(player, player.Area, CollectAndClearCompanionObjects(player, comp));
                ClearCompanionSharedAuras(player, comp.EntityId);
                ClearCompanionBlasphemyAurasLocked(player, comp, player.Closed ? player.Area.Time : AreaTime(player));
                ClearCompanionTauntsLocked(player, comp.EntityId);
                ClearCompanionSelfBuffs(player, comp);
                ClearCompanionAllyBuffsLocked(player, comp, ref allyRefresh);
                companions.Remove(player);
                bool hadAllyAura = HasCompanionAllyAura(player.Companion, comp.EntityId, out bool hadKingmaker);
                if (player.Companion is { } activeComp && activeComp.EntityId == comp.EntityId)
                {
                    ClearCompanionBootEffectsLocked(activeComp);
                    player.Companion = null;
                }
                if (hadAllyAura) NotifyCompanionAllyAurasChanged(player, hadKingmaker);
                player.Area.Monsters.Remove(comp.EntityId);
                player.Instance?.World.Area.Monsters.Remove(comp.EntityId);
                player.MinionOrigins.TryRemove(comp.EntityId, out _);
            }
            PurgeReceivedAllyBuffsLocked(player);
            if (loadoutNpcs.TryGetValue(player, out var map))
            {
                uint[] npcIds;
                lock (map) { npcIds = [.. map.Keys]; map.Clear(); }
                foreach (uint entityId in npcIds)
                {
                    player.Area.Monsters.Remove(entityId);
                    player.Instance?.World.Area.Monsters.Remove(entityId);
                    player.MinionOrigins.TryRemove(entityId, out _);
                    lock (player.Npcs) player.Npcs.Remove(entityId);
                }
                loadoutNpcs.Remove(player);
            }
            hideoutBanners.Remove(player);
            townStandards.Remove(player);
            lastEntitySync.Remove(player);
            lastPlayerSnapshot.Remove(player);
        }
        RefreshAllyBuffRecipientsOutsideLock(allyRefresh, player);
        if (clearedCompanionId != 0)
            GameEvents.SyncCompanionBuffEffects(player, clearedCompanionId, EmptyCompanionStats);
    }

    static List<uint> CollectAndClearCompanionObjects(Player player, CompanionRuntime comp)
    {
        List<uint> ids = [];
        foreach (var (id, totem) in comp.FormationBallistas)
            if (RetireCompanionSentinelLocked(player, id, totem)) ids.Add(id);
        comp.FormationBallistas.Clear();
        if (comp.HolyRelic is { } relic && RetireCompanionSentinelLocked(player, relic.ObjectId, relic)) ids.Add(relic.ObjectId);
        comp.HolyRelic = null;
        foreach (var binding in comp.BindingRelics)
            if (RetireCompanionSentinelLocked(player, binding.ObjectId, binding)) ids.Add(binding.ObjectId);
        comp.BindingRelics.Clear();
        foreach (var (id, sentinel) in comp.DominatedSentinels)
            if (RetireCompanionSentinelLocked(player, id, sentinel)) ids.Add(id);
        comp.DominatedSentinels.Clear();
        foreach (var (id, spectre) in comp.Spectres)
            if (RetireCompanionSentinelLocked(player, id, spectre)) ids.Add(id);
        comp.Spectres.Clear();
        foreach (var (id, fighter) in comp.WeaponFighters)
            if (RetireCompanionSentinelLocked(player, id, fighter)) ids.Add(id);
        comp.WeaponFighters.Clear();
        foreach (var s in comp.ActiveStrikes)
            if (s.HasVisual && s.MarkerId != 0) ids.Add(s.MarkerId);
        foreach (var t in comp.ActiveTraps)
            if (t.HasVisual && t.Id != 0) ids.Add(t.Id);
        foreach (var (id, _) in comp.RetiringTrapVisuals)
            if (id != 0) ids.Add(id);
        comp.ActiveStrikes.Clear();
        comp.Skitterbots.Clear();
        comp.SkitterbotsSpawning = false;
        comp.DesecratedCorpses.Clear();
        comp.OfferingUntil = 0;
        comp.DrainRecoveryCarry = 0;
        comp.SoulrendLeech = null;
        comp.ActiveTraps.Clear();
        comp.RetiringTrapVisuals.Clear();
        foreach (var ground in comp.ActiveGrounds)
            if (ground.MarkerId != 0) ids.Add(ground.MarkerId);
        comp.ActiveGrounds.Clear();
        comp.ActiveSummons.Clear();
        comp.VenomBlades.Clear();
        if (comp.PendingAttack?.Charge is not null) comp.Monster.Walk.ChargesThrough = false;
        comp.PendingAttack = null;
        if (comp.StaticStrike is not null)
        {
            comp.StaticStrike = null;
            player.Area.Buffs.Clear(comp.EntityId, StaticStrikeBuffRow, comp.EntityId);
        }
        if (comp.Cyclone is { } cyclone)
        {
            comp.Cyclone = null;
            comp.Monster.Walk.ChargesThrough = false;
            comp.Monster.Walk.SetSpeed(comp.Monster.Walk.Speed / cyclone.SpeedScale, AreaTime(player));
            if (comp.Monster.Ailments.WalkFactor <= 0) comp.Monster.WalkSpeedAtZeroFactor /= cyclone.SpeedScale;
        }
        if (comp.DivineIre is { } ire)
        {
            comp.DivineIre = null;
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ChannelFinished(comp.EntityId, ire.Attack.Sequence),
                null, comp.EntityId, comp.Monster, WorldId: comp.EntityId));
            player.Minions.OutputQueue.Add(new(InstanceEntities.StatsUpdate(comp.EntityId,
                [(Stat.DivineTempestCurrentNumberOfStages, 0)]), null, comp.EntityId, comp.Monster, WorldId: comp.EntityId));
        }
        if (comp.Immolation is not null)
        {
            comp.Immolation = null;
            player.Area.Buffs.Clear(comp.EntityId, InfernalBlowDebuffRow, comp.EntityId);
        }
        ClearVoltaxicBurstActor(player, comp.EntityId);
        ClearMonsterCastProximityShieldLocked(player.Area, comp.EntityId, comp.Monster);
        if (player.ProjectileRuntime is ProjectileSession { Active: true } projectileSession)
        {
            projectileSession.RemoveVoidSphereForCaster(comp.EntityId);
            projectileSession.RemoveStormOrbForCaster(comp.EntityId);
            projectileSession.ClearCompanionIcestorms();
            projectileSession.ClearCompanionBladefallBlades();
        }
        EndCompanionZoneSpellsLocked(player);
        comp.EarthquakeUntil = 0;
        comp.SpectreSpawning = false;
        comp.FormationSpawning = false;
        comp.HolyRelicSpawning = false;
        comp.NextRelicNova = 0;
        comp.BindingRelicsSpawning = false;
        comp.DivineRetributionUntil = 0;
        return ids;
    }

    static void ClearCompanionSelfBuffs(Player player, CompanionRuntime comp, bool bodyRemains = false)
    {
        if (!bodyRemains) ClearEncounterShrines(player, comp.Monster);
        foreach (var b in comp.ActiveSelfBuffs)
            if (b.BuffRow > 0)
                player.Area.Buffs.Clear(comp.EntityId, b.BuffRow, comp.EntityId, tag: b.Tag);
        comp.Souls.Clear();
        if (comp.Souls.SentStacks > 0)
        {
            player.Area.Buffs.Clear(comp.EntityId, SoulEaterBuffRow, comp.EntityId);
            comp.Souls.SentStacks = 0;
        }
        if (player.Companion is { } aegisOwner && aegisOwner.EntityId == comp.EntityId && aegisOwner.PhysicalAegis.Exists)
        {
            aegisOwner.PhysicalAegis.Changed = null;
            aegisOwner.PhysicalAegis.Retire();
            PresentCompanionAegis(player, aegisOwner, comp.LastTick);
        }
        if (comp.Trauma.Count > 0)
        {
            comp.Trauma.Clear();
            PresentCompanionTrauma(player, comp, comp.LastTick);
        }
        if (comp.PrideTargets.Count > 0)
        {
            foreach (var enemy in comp.PrideTargets)
                SetCompanionPrideLocked(player, comp.EntityId, comp.Monster, enemy, 0, 0, 0, comp.LastTick);
            comp.PrideTargets.Clear();
        }
        comp.WitheringStepTargets.Clear();
        comp.WitheringStep = default;
        comp.BladefallSource = null;
        comp.IntimidatingExerts = 0;
        comp.ArcticTrailAt = null;
        ClearCompanionIceShell(player, comp);
        comp.VaalVitalityAura = null;
        comp.VaalVitalityEnds = 0;
        comp.ActiveSelfBuffs.Clear();
        comp.LastBuffEffectsRevision = -1;
        comp.LastBuffEffectsStats = null;
        if (!bodyRemains)
        {
            comp.Stolen.Step(AreaTime(player), dead: true);
            player.Area.Buffs.Clear(comp.EntityId, StolenMods.BuffRow, comp.EntityId);
            player.Area.Buffs.Clear(comp.EntityId, StolenMods.InspiredLearningBuffRow, comp.EntityId);
        }
        foreach (var (row, source, _) in comp.AuraIcons) player.Area.Buffs.Clear(comp.EntityId, row, source);
        comp.AuraIcons = [];
        comp.AuraStats = null;
        comp.Monster.BuffStats = null;
        comp.GuardPoolRemaining = 0;
        comp.GuardUntil = double.NegativeInfinity;
        comp.HitRecovery.Clear(AreaTime(player));
    }

    // ---- Kit, Actor Skills & Shared Aura Construction -------------------------------------------------------------------------

    static BuiltCompanionKit BuildCompanionKit(Player player, MonsterCatalog.Variety variety, HiredMercenary merc, byte skillLevel,
        MercenaryEquipment.ComputedStats computed)
    {
        var skills = SkillsFor(player);
        var sharedAuras = new List<PlayerMinions.Aura>(computed.EquipmentAuras);
        var blasphemyAuras = new List<BlasphemyAura>();
        var combatEffects = new List<int>();
        var effectToSkillRow = new Dictionary<int, int>();
        var supportStatsByEffect = new Dictionary<int, Dictionary<uint, int>>();
        int gearAuraPct = computed.Mods.Effects[Stat.AuraEffectPlusPct]
            + computed.Mods.Effects[Stat.NonCurseAuraEffectPlusPct];

        foreach (var rolled in merc.Skills)
        {
            if (MercenaryTables.SkillOf(rolled.SkillRow) is not { } skillRow) continue;
            int effect = skillRow.GrantedEffect;
            if (effect < 0) continue;

            var suppStats = MercenaryTables.SupportStatsOf([rolled]);

            if (skills.EffectId(effect) is "AspectOfTheSpiderMercenary" or "PrideMercenary" or "SummonSkitterbotsMercenary")
            {
                if (effect == 10824) effectToSkillRow[effect] = rolled.SkillRow;
                supportStatsByEffect[effect] = suppStats;
                continue;
            }
            if (MercenaryTables.FriendlyAuraFamily(skills, effect) is { } family)
            {
                ushort buffRow = AuraCatalog.BuffRow(family);
                var baseStats = PlayerMinions.AuraStatsAt(skills, Stats, effect, family, skillLevel);
                var poolBonus = PlayerMinions.AuraPoolBonusAt(skills, Stats, effect, family, skillLevel);
                int generosityBonus = suppStats.GetValueOrDefault(Stat.NonCurseAuraEffectPlusPct)
                    + suppStats.GetValueOrDefault(Stat.AuraEffectPlusPct);
                int specificAuraPct = AuraCatalog.PerAuraEffectStats.TryGetValue(family, out uint specificKey)
                    ? computed.Mods.Effects[specificKey] + suppStats.GetValueOrDefault(specificKey) : 0;
                bool noSelf = suppStats.GetValueOrDefault(Stat.AuraCannotAffectSelf) > 0;
                int effectLevel = skills.MaxLevelAt(effect, skillLevel);
                var own = skills.EffectStats(effect, effectLevel).ToDictionary(s => s.Item1, s => s.Item2);
                int gearAuraAoe = computed.Mods.Effects[Stat.BaseSkillAreaOfEffectPlusPct]
                    + computed.Mods.Effects[Stat.BaseAuraAreaOfEffectPlusPct];
                int radius = SkillArea.Radius(AuraCatalog.BaseRadius,
                    k => own.GetValueOrDefault(k) + suppStats.GetValueOrDefault(k)
                        + (k == Stat.BaseSkillAreaOfEffectPlusPct ? gearAuraAoe : 0),
                    spell: false);

                // Keep base stats unscaled and carry ownAuraBonus so SyncCompanionSharedAuras adds Bestowed Knighthood linearly.
                int ownAuraBonus = gearAuraPct + generosityBonus + specificAuraPct;
                var aura = new PlayerMinions.Aura(family, buffRow, Math.Max(1, radius), baseStats)
                {
                    SharesWithAllies = true,
                    AffectsSource = !noSelf,
                    OwnAuraEffectPct = ownAuraBonus,
                    PoolBonus = poolBonus,
                    RadiusIncludesSourceArea = true,
                };
                sharedAuras.Add(aura);
                // An attack whose hits grant the aura (Smite) is also one of its attacks: the Warpriest's main one.
                if (skills.IsAttack(effect) && !combatEffects.Contains(effect))
                {
                    combatEffects.Add(effect);
                    effectToSkillRow[effect] = rolled.SkillRow;
                    supportStatsByEffect[effect] = suppStats;
                }
            }
            else if (MercenaryTables.IsBlasphemyCurse(skills, skillRow)
                && MercenaryTables.CanonicalCurseName(skills.EffectId(effect)) is { } blasphemyName)
            {
                var own = GolemData.Skill(skills, effect, skillLevel).Stats;
                int gearCurseAuraAoe = computed.Mods.Effects[Stat.BaseSkillAreaOfEffectPlusPct]
                    + computed.Mods.Effects[Stat.BaseAuraAreaOfEffectPlusPct]
                    + computed.Mods.Effects[Stat.CurseAreaOfEffectPlusPct]
                    + computed.Mods.Effects[Stat.CurseAuraSkillAreaOfEffectPlusPct];
                int radius = SkillArea.Radius(22,
                    k => own.GetValueOrDefault(k) + suppStats.GetValueOrDefault(k)
                        + (k == Stat.BaseSkillAreaOfEffectPlusPct ? gearCurseAuraAoe : 0),
                    spell: true);
                blasphemyAuras.Add(new BlasphemyAura(blasphemyName, own, Math.Max(1, radius)));
            }
            else
            {
                if (!combatEffects.Contains(effect))
                    combatEffects.Add(effect);
                effectToSkillRow[effect] = rolled.SkillRow;
                supportStatsByEffect[effect] = suppStats;
            }
        }

        // Build kit with keepUnshaped=true so mercenary skills without a BossKits.Shaped form (slams, marks, rains,
        // totems, weapon skills) are kept; never insert MeleeFallbackEffect at index 0 ahead of build skills.
        var baseKit = combatEffects.Count > 0
            ? BossKits.KitFromEffects(player, variety, skillLevel, combatEffects, modifiers: null, keepUnshaped: true).ToList()
            : [];

        if (!baseKit.Any(k => k.Attack.Use is null && k.TriggerThreshold == 0) && MercenaryTables.MeleeFallbackEffect >= 0)
        {
            var fallback = BossKits.KitFromEffects(player, variety, skillLevel,
                [.. combatEffects, MercenaryTables.MeleeFallbackEffect], modifiers: null, keepUnshaped: true);
            if (fallback.Count > 0) baseKit = [.. fallback];
        }
        // Pure utility and deferred payloads have no immediate hit for the generic kit filter.
        foreach (int effect in combatEffects)
        {
            if (effect is not (2843 or 669) || baseKit.Any(entry => entry.Effect == effect)) continue;
            var cast = BossKits.AttackFor(player, variety, skillLevel, effect, (ushort)(0x4000 + baseKit.Count))
                with { Effect = effect, Spell = true };
            cast = effect == 2843
                ? cast with { Use = new(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>()) }
                : cast with { Use = null, Ranged = true, Range = 45 };
            baseKit.Add(new(effect, cast, skills.CooldownMs(effect, skills.MaxLevelAt(effect, skillLevel)) / 1000d));
        }

        if (combatEffects.Contains(2529) && !baseKit.Any(skill => skill.Effect == 2529))
        {
            var spin = BossKits.AttackFor(player, variety, skillLevel, 2529, (ushort)(0x4000 + baseKit.Count));
            baseKit.Add(new(2529, spin with { Effect = 2529, AreaAtSelf = true, AreaRadius = 16,
                Range = Math.Max(32, spin.Range), Use = null }, 0));
        }

        if (combatEffects.Contains(982) && !baseKit.Any(skill => skill.Effect == 982))
        {
            var raise = BossKits.AttackFor(player, variety, skillLevel, 982, (ushort)(0x4000 + baseKit.Count));
            baseKit.Add(new(982, raise with { Effect = 982 }, 0));
        }

        if (combatEffects.Contains(11475) && !baseKit.Any(skill => skill.Effect == 11475))
        {
            var steel = BossKits.AttackFor(player, variety, skillLevel, 11475, (ushort)(0x4000 + baseKit.Count));
            baseKit.Add(new(11475, steel with { Effect = 11475 }, 0));
        }
        int steelIndex = baseKit.FindIndex(skill => skill.Effect == 11475);
        if (steelIndex >= 0)
        {
            var skill = baseKit[steelIndex];
            baseKit[steelIndex] = skill with { Attack = skill.Attack with
            {
                AreaAtSelf = true,
                Use = new(MonsterSkillShape.Self, 0, 0, new Dictionary<uint, int>()),
            } };
        }

        if (combatEffects.Contains(8910) && !baseKit.Any(k => k.Effect == 8910))
        {
            var triggered = BossKits.AttackFor(player, variety, skillLevel, 8910, (ushort)(0x4000 + baseKit.Count));
            baseKit.Add(new MonsterKitSkill(8910, triggered with { Effect = 8910, AreaAtSelf = true,
                AreaRadius = BossKits.AreaRadius(skills, 8910, skillLevel) ?? 16 }, 0));
        }
        if (combatEffects.Contains(2335) && !baseKit.Any(k => k.Effect == 2335 && k.Attack.Use is { Shape: MonsterSkillShape.Self }))
        {
            const int arctic = 2335;
            var own = GolemData.Skill(skills, arctic, skillLevel).Stats;
            int index = baseKit.FindIndex(k => k.Effect == arctic);
            var attack = new MonsterAttack((ushort)(0x4000 + (index < 0 ? baseKit.Count : index)),
                skills.CastTimeMs(arctic) / 1000d, 55, DamagePacket.Empty)
            {
                Effect = arctic, Spell = true, Ranged = true,
                Use = new(MonsterSkillShape.Self, BuffRows.Find("new_arctic_armour"), 4, own),
            };
            var skill = new MonsterKitSkill(arctic, attack, skills.CooldownMs(arctic, skills.MaxLevelAt(arctic, skillLevel)) / 1000d);
            if (index < 0) baseKit.Add(skill); else baseKit[index] = skill;
        }

        foreach (int effect in combatEffects.Where(e => skills.EffectId(e) is "VaalGraceMercenary" or "VaalArcticArmourMercenary" or "EnrageMercenary" or "TemporalAnomalyMercenary" or "BladefallAltMercenary" or "CGEOilGroundSlowMercenary" or "VaalVitalityMercenary"))
        {
            var (_, native, _, _) = GolemData.Skill(skills, effect, skillLevel);
            int index = baseKit.FindIndex(k => k.Effect == effect);
            double seconds = native.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
            var buffStats = new Dictionary<uint, int>();
            ushort buffRow = 0;
            if (skills.EffectId(effect) == "EnrageMercenary")
            {
                foreach (uint key in new[] { Stat.AttackAndCastSpeedPlusPct, Stat.BaseMovementVelocityPlusPct, Stat.DamagePlusPct })
                    buffStats[key] = native.GetValueOrDefault(key);
                buffRow = BuffRows.Find("rhoa_enrage");
            }
            var utility = new MonsterKitSkill(effect,
                new MonsterAttack((ushort)(0x4000 + (index < 0 ? baseKit.Count : index)),
                    skills.CastTimeMs(effect) / 1000d, 55, DamagePacket.Empty)
                { Effect = effect, Spell = true, Ranged = true,
                    Use = new(MonsterSkillShape.Self, buffRow, seconds, buffStats) },
                Math.Max(seconds, skills.CooldownMs(effect, skills.MaxLevelAt(effect, skillLevel)) / 1000d));
            if (index < 0) baseKit.Add(utility); else baseKit[index] = utility;
        }
        // Actor skills name rolled slots (0x8080 + 0x400*index); the AI orders the same ids.
        baseKit = [.. MercenaryActorSkills.RemapKit(baseKit, merc.Skills, encounter: false)];

        // These skills are driven by dedicated companion handlers even when they have no generic hit or self-buff.
        foreach (int effect in combatEffects.Where(e => e is 4616 or 4623 or 11460 or 9485 or 3290 or 3300 or 5504 or 3255 or 4343 or 5542 or 5852 or 10471))
        {
            if (baseKit.Any(k => k.Effect == effect)) continue;
            var native = BossKits.AttackFor(player, variety, skillLevel, effect, (ushort)(0x4000 + baseKit.Count));
            double cooldown = skills.CooldownMs(effect, skills.MaxLevelAt(effect, skillLevel)) / 1000d;
            if (effect == 5504)
                native = native with { Summon = MonsterTotemOf(skills, effect, skillLevel), Use = null };
            baseKit.Add(new(effect, native with { Effect = effect, Spell = effect is not (4616 or 4623 or 9485), Range = Math.Max(30, native.Range) }, cooldown));
        }

        for (int i = 0; i < baseKit.Count; i++)
        {
            var entry = baseKit[i];
            // DonutCircleMercenary has the centre multiplier and final radius stat but no Area tag.
            if (entry.Effect == 10045 && entry.Attack.AreaRadius <= 0
                && NativeMonsterSkillStats(skills, entry.Effect, skillLevel) is { } crush)
            {
                int Get(uint key) => crush.GetValueOrDefault(key);
                int radius = SkillArea.Radius(SkillArea.BaseRadius(skills.EffectId(entry.Effect), Get), Get, spell: false);
                baseKit[i] = entry = entry with { Attack = entry.Attack with { AreaRadius = radius } };
            }
            if (entry.Effect == 5463 && entry.Attack.AreaRadius <= 0)
                baseKit[i] = entry = entry with { Attack = entry.Attack with { AreaRadius = SkillArea.BaseRadius("EarthquakeAltX", _ => 0) } };
            if (entry.Effect == 9569 && entry.Attack.AreaRadius <= 0)
                baseKit[i] = entry = entry with { Attack = entry.Attack with { AreaRadius = GroundSlamWave.GenericAreaRadius } };
            if (entry.Effect == 5294 && entry.Attack.Projectile is null
                && skills.Projectile("Metadata/Projectiles/ShrapnelShotSpecificRange") is { } arrow)
                baseKit[i] = entry = entry with { Attack = entry.Attack with
                    { Projectile = new(arrow.Id, arrow.Speed, false, skills.ProjectileContactCells(arrow.Id) ?? 2) } };
            if (entry.Effect == 66 && NativeMonsterSkillStats(skills, entry.Effect, skillLevel) is { } nova
                && nova.GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0)
                baseKit[i] = entry = entry with { Attack = entry.Attack with
                {
                    AreaAtSelf = false,
                    AreaRadius = nova.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius),
                } };
            if (skills.EffectId(entry.Effect) == "WitheringStepMercenary"
                && NativeMonsterSkillStats(skills, entry.Effect, skillLevel) is { } slither)
            {
                double duration = slither.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
                baseKit[i] = entry = entry with { Attack = entry.Attack with
                {
                    Use = new(MonsterSkillShape.Self, WitheringStepBuffRow, duration,
                        new Dictionary<uint, int> { [Stat.PhaseThroughObjects] = 1 }),
                } };
            }
            if (entry.Effect == 2761 && skills.Projectile("Metadata/Projectiles/LightningTrap") is { } lightning)
            {
                var payload = entry.Attack.Trap ?? entry.Attack;
                baseKit[i] = entry with { Attack = entry.Attack with
                {
                    Use = null,
                    Trap = payload with
                    {
                        Use = null, Trap = null,
                        Projectile = new("Metadata/Projectiles/LightningTrap", lightning.Speed, false, 1),
                    },
                } };
            }
            if (skills.EffectId(entry.Effect) == "LightningWarpTrapsMercenary")
            {
                var payload = entry.Attack.Trap ?? entry.Attack;
                baseKit[i] = entry with { Attack = entry.Attack with
                    { Use = null, Trap = payload with { Use = null, Trap = null } } };
            }
            if (entry.Attack.Projectile is null
                && skills.EffectId(entry.Effect) is "KineticBlastAltMercenary" or "PowerSiphonMercenary")
                baseKit[i] = entry with { Attack = entry.Attack with
                    { Projectile = new("Metadata/Projectiles/WandProjectile", 3260, false, 1) } };
            if (skills.EffectId(entry.Effect) == "SmokeMineMercenary")
                baseKit[i] = entry with { Attack = entry.Attack with
                    { Use = null, Range = Math.Max(45, entry.Attack.Range), Trap = entry.Attack with { Use = null, Trap = null } } };
        }

        // Scale each kit skill's Attack once using equipped weapon, build ExtraStats, gear, supports, and Luminary bonuses
        // so Actor.Skills wire records carry accurate attack/cast times, projectile counts, and damage.
        var scaledKit = new List<MonsterKitSkill>(baseKit.Count);
        for (int i = 0; i < baseKit.Count; i++)
        {
            var entry = baseKit[i];
            supportStatsByEffect.TryGetValue(entry.Effect, out var supp);
            var offence = EvaluateCompanionOffence(player, variety, merc, skillLevel, computed, entry, supp,
                selfBuffStats: null, linkOff: default, target: null, now: 0, useOffHand: false);
            double cd = ScaleCooldown(entry.CooldownSeconds, computed.StatValues, supp,
                SkillsFor(player).IsTravel(entry.Effect));
            scaledKit.Add(entry with { Attack = offence.Attack, CooldownSeconds = cd });
        }

        scaledKit = [.. MercenaryActorSkills.RemapKit(scaledKit, merc.Skills, encounter: false)];
        return new BuiltCompanionKit(baseKit, scaledKit, effectToSkillRow, supportStatsByEffect,
            [.. sharedAuras], blasphemyAuras);
    }

    static IReadOnlyList<GrantedSkill> BuildCompanionActorSkills(Player player, MonsterCatalog.Variety variety,
        HiredMercenary merc, byte skillLevel, IReadOnlyList<MonsterKitSkill> kit)
    {
        var actorSkills = MercenaryActorSkills.Build(player, variety, skillLevel, merc.Skills, encounter: false, kit);
        var withPortal = WithPortalOut(player, variety, skillLevel, actorSkills) ?? actorSkills;
        return [.. withPortal.OrderBy(s => s.Id)];
    }

    (IReadOnlyList<GrantedSkill> Skills, ushort[] RemovedIds) RebuildCompanionKitAndAuras(Player player, CompanionRuntime comp,
        MercenaryTables.Class kind, MercenaryTables.Build build)
    {
        if (comp.Monster.Variety is not { } variety)
            return ([], []);

        var built = BuildCompanionKit(player, variety, comp.Mercenary, comp.SkillLevel, comp.Computed);
        comp.BaseKit = built.BaseKit;
        comp.Kit = built.ScaledKit;
        comp.EffectToSkillRow.Clear();
        foreach (var (eff, row) in built.EffectToSkillRow) comp.EffectToSkillRow[eff] = row;
        comp.SupportStatsByEffect.Clear();
        foreach (var (eff, supp) in built.SupportStatsByEffect) comp.SupportStatsByEffect[eff] = supp;
        comp.SharedAuras = built.SharedAuras;
        if (comp.BlasphemyRecipients.Count > 0)
        {
            double now = AreaTime(player);
            var activeNames = built.BlasphemyAuras.Select(a => a.CanonicalName).ToHashSet(StringComparer.Ordinal);
            foreach (string oldName in comp.BlasphemyRecipients.Keys.Where(k => !activeNames.Contains(k)).ToArray())
            {
                foreach (var enemy in comp.BlasphemyRecipients[oldName])
                    ScriptedAllyRemoveCurseLocked(player, comp.EntityId, enemy, oldName, now);
                comp.BlasphemyRecipients.Remove(oldName);
            }
        }
        SyncCompanionResistanceAuras(player, comp.EntityId, comp.Computed.TyrantResistance, comp.Computed.EyeResistance);
        SyncAllyEquipmentEnemyAuras(player, comp.EntityId, comp.Computed.HelmetEnemyAuras, comp.Computed.HasGarbNoCritAura);
        comp.BlasphemyAuras = built.BlasphemyAuras;

        if (player.Companion is { } ac && ac.EntityId == comp.EntityId)
            PublishCompanionAuras(player, comp, ac, AreaTime(player));

        var actorSkills = BuildCompanionActorSkills(player, variety, comp.Mercenary, comp.SkillLevel, built.ScaledKit);
        var nextIds = actorSkills.Select(s => s.Id).ToHashSet();
        var removed = comp.LastSentSkillIds.Where(id => !nextIds.Contains(id)).ToArray();
        comp.LastSentSkillIds = [.. actorSkills.Select(s => s.Id)];
        return (actorSkills, removed);
    }

    /// <summary>Whether a hit's target is a Mercenary (it was created with a build) or a Rogue Exile.</summary>
    static bool IsMercenaryOrRogueExile(Player player, SpawnedMonster target) =>
        player.Instance?.World.MonsterOrigins.TryGetValue(target.ObjectId, out var origin) == true
        && (origin.Object.MercenaryBuild != 0 || origin.Object.Stats?.Any(s => s.Key == Stat.IsRogueExile && s.Value > 0) == true);

    static double ScaleCooldown(double baseSeconds, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int>? supp, bool travel)
    {
        if (baseSeconds <= 0) return 0;
        int cdr = stats.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct)
            + (supp?.GetValueOrDefault(Stat.BaseCooldownSpeedPlusPct) ?? 0);
        if (travel) cdr += stats.GetValueOrDefault(Stat.TravelSkillCooldownSpeedPlusPct)
            + (supp?.GetValueOrDefault(Stat.TravelSkillCooldownSpeedPlusPct) ?? 0);
        return Math.Max(0.2, baseSeconds / Math.Max(0.2, 1.0 + cdr / 100.0));
    }

    // ---- Full PoE 3.29 Weapon, Gear, ExtraStats, Support & Luminary Offence Calculation ---------------------------------------

    // Pre-resolved stat tables for companion offence (zero per-hit string allocations).
    static readonly uint MinimumAddedPhysicalDamageStat = Stat.Of("minimum_added_physical_damage");
    static readonly uint MaximumAddedPhysicalDamageStat = Stat.Of("maximum_added_physical_damage");
    static readonly (DamageType Type, uint SpellMin, uint SpellMax, uint SecondaryMin, uint SecondaryMax)[] SkillBaseDamageStats =
        [.. DamageTypes.ConversionOrder.Select(t =>
        {
            string s = t.ToString().ToLowerInvariant();
            return (t, Stat.Of($"spell_minimum_base_{s}_damage"), Stat.Of($"spell_maximum_base_{s}_damage"),
                Stat.Of($"secondary_minimum_base_{s}_damage"), Stat.Of($"secondary_maximum_base_{s}_damage"));
        })];
    static readonly (DamageType Type, uint WeaponMin, uint WeaponMax, uint BowMin1, uint BowMin2, uint BowMax1, uint BowMax2,
        uint WandMin1, uint WandMin2, uint WandMax1, uint WandMax2)[] AttackAddedDamageStats =
        [.. DamageTypes.ConversionOrder.Select(t =>
        {
            string s = t.ToString().ToLowerInvariant();
            return (t,
                Stat.Of($"attack_minimum_added_{s}_damage_with_weapons"), Stat.Of($"attack_maximum_added_{s}_damage_with_weapons"),
                Stat.Of($"attack_minimum_added_{s}_damage_with_bow"), Stat.Of($"attack_minimum_added_{s}_damage_with_bows"),
                Stat.Of($"attack_maximum_added_{s}_damage_with_bow"), Stat.Of($"attack_maximum_added_{s}_damage_with_bows"),
                Stat.Of($"attack_minimum_added_{s}_damage_with_wand"), Stat.Of($"attack_minimum_added_{s}_damage_with_wands"),
                Stat.Of($"attack_maximum_added_{s}_damage_with_wand"), Stat.Of($"attack_maximum_added_{s}_damage_with_wands"));
        })];
    static readonly (string Family, (DamageType Type, uint Min, uint Max)[] Ranges)[] MeleeFamilyAddedDamageStats =
    [
        ("claw", [.. DamageTypes.ConversionOrder.Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_claws"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_claws")))]),
        ("dagger", [.. DamageTypes.ConversionOrder.Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_daggers"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_daggers")))]),
        ("axe", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_axes"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_axes")))]),
        ("sword", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_swords"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_swords")))]),
        ("mace", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_maces"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_maces")))]),
        ("staff", [.. DamageTypes.ConversionOrder.Where(t => t != DamageType.Chaos).Select(t => (t, Stat.Of($"attack_minimum_added_{t.ToString().ToLowerInvariant()}_damage_with_staves"),
            Stat.Of($"attack_maximum_added_{t.ToString().ToLowerInvariant()}_damage_with_staves")))]),
    ];

    static bool CompanionWeaponMatchesMeleeFamily(MercenaryEquipment.WeaponHand hand, string family) => family switch
    {
        "claw" => WeaponIdentity.CountsAs(hand.ItemClass, hand.LocalStats, "Claw"),
        "dagger" => WeaponIdentity.CountsAs(hand.ItemClass, hand.LocalStats, "Dagger") || hand.ItemClass == "Rune Dagger",
        "axe" => WeaponIdentity.CountsAs(hand.ItemClass, hand.LocalStats, "One Hand Axe") || hand.ItemClass == "Two Hand Axe",
        "sword" => WeaponIdentity.CountsAs(hand.ItemClass, hand.LocalStats, "One Hand Sword")
            || hand.ItemClass is "Thrusting One Hand Sword" or "Two Hand Sword",
        "mace" => WeaponIdentity.CountsAs(hand.ItemClass, hand.LocalStats, "One Hand Mace")
            || hand.ItemClass is "Two Hand Mace" or "Sceptre",
        "staff" => hand.ItemClass is "Staff" or "Warstaff",
        _ => false,
    };

    static WeaponProfile AttackingProfile(MercenaryEquipment.EquippedWeapons weapons, MercenaryEquipment.WeaponHand? hand,
        bool melee, bool bow, bool wand, bool unarmed)
    {
        static bool Claw(MercenaryEquipment.WeaponHand? w) => WeaponIdentity.CountsAs(w?.ItemClass, w?.LocalStats, "Claw");
        bool oneHandMelee = hand is { IsMelee: true, IsTwoHand: false };
        var shape = new WeaponProfile(weapons.HasShield, weapons.IsDualWielding, hand?.ItemClass is "Staff" or "Warstaff",
            bow, Claw(weapons.MainHand) && Claw(weapons.OffHand), Unarmed: unarmed,
            OneHand: oneHandMelee || wand, TwoHand: hand?.IsTwoHand == true, Melee: melee,
            OneHandMelee: oneHandMelee, TwoHandMelee: hand is { IsMelee: true, IsTwoHand: true });
        return WithAttackFamily(shape, hand?.ItemClass, hand?.LocalStats) with { Wand = wand };
    }

    // TemporaryStats publishes a new immutable snapshot on each change. Reuse its layers across stat reads and attacks.
    static readonly RuleTable<IReadOnlyDictionary<string, IReadOnlyDictionary<uint, int>>, IReadOnlyDictionary<uint, int>[]> CompanionLayers = new();

    static IReadOnlyDictionary<uint, int>[] TemporaryLayers(SpawnedMonster? monster) =>
        monster?.TemporaryStats is { Count: > 0 } snapshot
            ? CompanionLayers.GetValue(snapshot, static layers => layers.Values.ToArray()) : [];

    static int TemporaryStatSum(IReadOnlyDictionary<uint, int>[] layers, uint stat)
    {
        long total = 0;
        foreach (var layer in layers)
            total += layer.GetValueOrDefault(stat);
        return ActorScale.Saturate(total);
    }

    internal static int CompanionSelfAttackRepeats(SkillCatalog catalog, int effect, bool isAttack,
        bool isTrapOrMine, Func<uint, int> get) =>
        !isAttack || isTrapOrMine || catalog.IsVaal(effect) || catalog.IsChannelled(effect)
            || get(Stat.DisableAttackRepeats) != 0 || get(Stat.DisableSkillRepeats) != 0
            ? 0 : Math.Clamp(get(Stat.AttacksYouUseYourselfRepeatCount), 0, 4);

    static int CompanionContactRepeats(Player player, CompanionRuntime comp, int effect, MonsterAttack attack)
    {
        var body = comp.Monster;
        if (attack.Spell || attack.Secondary || attack.Trap is not null || body.Effects[Stat.AttacksYouUseYourselfRepeatCount] <= 0)
            return 0;
        return ReadRepeats(SkillsFor(player), comp, effect);

        static int ReadRepeats(SkillCatalog skills, CompanionRuntime comp, int effect)
        {
            var body = comp.Monster;
            var own = NativeMonsterSkillStats(skills, effect, body.Level) is { } native
                ? CompanionSkillStats(comp, effect, native) : null;
            int Get(uint key) => body.Effects[key] + (own?.GetValueOrDefault(key) ?? 0);
            return CompanionSelfAttackRepeats(skills, effect, true,
                skills.HasType(effect, "RemoteMined") || Get(Stat.IsRemoteMine) != 0, Get);
        }
    }

    static CompanionOffence EvaluateCompanionOffence(
        Player player, MonsterCatalog.Variety variety, HiredMercenary merc, byte skillLevel,
        MercenaryEquipment.ComputedStats computed, MonsterKitSkill entry,
        IReadOnlyDictionary<uint, int>? supportStats,
        IReadOnlyDictionary<uint, int>? selfBuffStats,
        CompanionLinkOffence linkOff, SpawnedMonster? target, double now, bool useOffHand, DamageType? strikeElement = null,
        bool? hasEnergyShield = null, SpawnedMonster? companion = null, bool piercedTarget = false, bool avatar = false,
        bool iceShotCone = false, bool explosiveBlast = false)
    {
        var catalog = SkillsFor(player);
        var baseAttack = entry.Attack;
        int effect = entry.Effect;
        var native = GolemData.TrySkill(catalog, effect, skillLevel, out var ns) ? ns : (1, new Dictionary<uint, int>(), 1.0, 0);
        var skillStats = native.Item2;
        double baseMult = double.IsFinite(native.Item3) ? Math.Max(0.1, native.Item3) : 1.0;
        double dmgEff = MercenaryTables.DamageEffectiveness(effect, skillLevel);
        int frenzyCharges = effect == 367 && companion is not null ? MonsterEffectiveCharges(companion, ChargeType.Frenzy) : 0;
        if (!double.IsFinite(dmgEff) || dmgEff < 0) dmgEff = 1.0;

        var layers = TemporaryLayers(companion);
        int Get(uint stat) => avatar && stat == Stat.DealNoNonFireDamage ? 1 : ActorScale.Saturate(
            (long)computed.StatValues.GetValueOrDefault(stat)
            + (supportStats?.GetValueOrDefault(stat) ?? 0)
            + (selfBuffStats?.GetValueOrDefault(stat) ?? 0)
            + TemporaryStatSum(layers, stat)
            + skillStats.GetValueOrDefault(stat));

        // Read skill/support-only stats for skill-local stats that shouldn't double-count
        int SkillOrSupp(uint stat) => ActorScale.Saturate(
            (long)(supportStats?.GetValueOrDefault(stat) ?? 0) + skillStats.GetValueOrDefault(stat));

        bool unholyMight = Get(Stat.HasUnholyMight) > 0
            || !(hasEnergyShield ?? (computed.MaxEnergyShield > 0)) && Get(Stat.UnholyMightWhileYouHaveNoEnergyShield) > 0;
        bool isSpell = baseAttack.Spell;
        bool isAttack = !isSpell;
        int shieldLocalMin = skillStats.GetValueOrDefault(Stat.OffHandLocalMinimumAddedPhysicalDamage);
        int shieldLocalMax = skillStats.GetValueOrDefault(Stat.OffHandLocalMaximumAddedPhysicalDamage);
        int shieldPer15Min = skillStats.GetValueOrDefault(Stat.OffHandMinimumAddedPhysicalDamagePer15ShieldArmourAndEvasionRating);
        int shieldPer15Max = skillStats.GetValueOrDefault(Stat.OffHandMaximumAddedPhysicalDamagePer15ShieldArmourAndEvasionRating);
        bool isShieldAttack = isAttack && (shieldLocalMax > 0 || shieldPer15Max > 0);
        var weapons = computed.Weapons;
        var hand = isShieldAttack ? null : useOffHand && weapons.OffHand is not null ? weapons.OffHand : weapons.MainHand;
        bool isBow = isAttack && !isShieldAttack && (hand?.IsBow == true || catalog.HasType(effect, "Bow"));
        bool isWand = isAttack && !isShieldAttack && (hand?.IsWand == true || catalog.HasType(effect, "WandAttack"));
        bool projectileStrike = isAttack && catalog.IsMelee(effect) && catalog.IsProjectile(effect);
        bool isMelee = isAttack && !isBow && !isWand
            && (projectileStrike ? baseAttack.Projectile is null && !baseAttack.Ranged
                : catalog.IsMelee(effect) || hand?.IsMelee == true || !baseAttack.Ranged);
        bool isProjectile = projectileStrike ? baseAttack.Projectile is not null
            : baseAttack.Projectile is not null || catalog.IsProjectile(effect) || isBow || isWand;
        bool isArea = baseAttack.AreaRadius > 0 || catalog.HasType(effect, "Area") || catalog.HasType(effect, "AreaSpell")
            || catalog.HasType(effect, "Rain") || catalog.HasType(effect, "Slam");
        // The payload no longer has a Trap child. Some builds trap an ordinary spell through native flags alone.
        bool isTrap = baseAttack.Trap is not null || catalog.HasType(effect, "Trapped")
            || skillStats.GetValueOrDefault(Stat.IsTrap) != 0 || skillStats.GetValueOrDefault(Stat.BaseSkillIsTrapped) != 0;
        bool isTrapOrMine = isTrap || catalog.HasType(effect, "RemoteMined");
        bool isSlam = catalog.HasType(effect, "Slam");

        // 1. Base Damage (off-hand shield damage for shield attacks; weapon local damage * skill BaseMultiplier for attacks;
        //    native spell damage for spells)
        bool usedFallbackBaseDamage = false;
        DamagePacket damage;
        if (isShieldAttack)
        {
            int rating15 = Math.Max(0, weapons.ShieldArmour + weapons.ShieldEvasion) / 15;
            double lo = shieldLocalMin + rating15 * (double)shieldPer15Min;
            double hi = Math.Max(lo, shieldLocalMax + rating15 * (double)shieldPer15Max);
            if (hi > 0)
            {
                damage = DamagePacket.Of(DamageType.Physical, lo, hi).Scale(baseMult);
            }
            else
            {
                damage = baseAttack.Damage;
                usedFallbackBaseDamage = true;
            }
        }
        else if (isAttack && !baseAttack.Secondary && baseAttack.Use is null && !baseAttack.Damage.IsZero)
        {
            if (hand is not null && !hand.LocalDamage.IsZero)
            {
                damage = hand.LocalDamage.Scale(baseMult);
                if (effect == 314 && weapons.IsDualWielding
                    && (useOffHand ? weapons.MainHand : weapons.OffHand) is { } other)
                {
                    damage = damage.Add(DamageType.Lightning, new(0, computed.MaxEnergyShield
                        * ((other.LocalStats?.GetValueOrDefault(Stat.EphemeralEdgeMaximumLightningDamageFromEsPct) ?? 0) / 100d) * dmgEff));
                    if (target?.Poisons.Stacks(now) >= 5)
                        damage = damage.Add(DamageType.Chaos, new DamageRange(
                            (other.LocalStats?.GetValueOrDefault(Stat.MinimumAddedChaosDamageVsEnemiesWith5PlusPoisons) ?? 0) * dmgEff,
                            (other.LocalStats?.GetValueOrDefault(Stat.MaximumAddedChaosDamageVsEnemiesWith5PlusPoisons) ?? 0) * dmgEff));
                    foreach (var (type, range) in other.LocalDamage.Components)
                        damage = damage.Add(type, range.Scale(baseMult));
                }
            }
            else if (Monsters.BaseDamage(variety, skillLevel) is var (bMin, bMax))
            {
                damage = DamagePacket.Of(DamageType.Physical, bMin, bMax).Scale(baseMult);
            }
            else
            {
                damage = baseAttack.Damage;
                usedFallbackBaseDamage = true;
            }
        }
        else if (isAttack && baseAttack.Use is { Shape: MonsterSkillShape.Travel } && !baseAttack.Damage.IsZero)
        {
            if (hand is not null && !hand.LocalDamage.IsZero)
            {
                damage = hand.LocalDamage.Scale(baseMult);
            }
            else
            {
                damage = baseAttack.Damage;
                usedFallbackBaseDamage = true;
            }
        }
        else
        {
            // BossKits.AttackFor pre-converts SkillLightningDamagePctToConvertToChaos (e.g. VoltaxicBurstMercenary).
            // Rebuild unconverted native spell/secondary base damage so conversion runs once with full type history.
            DamagePacket rawNative = DamagePacket.Empty;
            if (!baseAttack.Damage.IsZero && skillStats.GetValueOrDefault(Stat.SkillLightningDamagePctToConvertToChaos) > 0)
            {
                foreach (var (type, sMin, sMax, secMin, secMax) in SkillBaseDamageStats)
                {
                    int min = skillStats.GetValueOrDefault(baseAttack.Secondary ? secMin : sMin);
                    int max = skillStats.GetValueOrDefault(baseAttack.Secondary ? secMax : sMax);
                    if (max > 0) rawNative = rawNative.Add(type, new(min, Math.Max(min, max)));
                }
            }
            if (!rawNative.IsZero)
            {
                damage = rawNative;
            }
            else
            {
                damage = baseAttack.Damage;
                usedFallbackBaseDamage = true;
            }
        }

        var attacking = AttackingProfile(weapons, hand, isMelee, isBow, isWand,
            unarmed: !isShieldAttack && hand is null && !isBow && !isWand);
        bool attackContact = isAttack && !baseAttack.Secondary;
        int additionalAccuracy = 0, additionalAccuracyPct = 0, resolvedAccuracy = 0;
        if (attackContact)
        {
            // The snapshot already contains global equipment and aura stats. Support
            // stats are added at contact. Only carry the skill and hand-specific delta.
            long Specific(uint key) => key is Stat.AccuracyRating or Stat.AccuracyRatingPlusPct
                ? skillStats.GetValueOrDefault(key) : Get(key);
            long flat = AccuracyRating.Flat(attacking, Specific)
                + (hand?.LocalStats?.GetValueOrDefault(Stat.LocalAccuracyRating) ?? 0);
            if (Get(Stat.GainAccuracyRatingEqualToIntelligence) != 0
                || isWand && Get(Stat.GainWandAccuracyRatingEqualToIntelligence) != 0)
                flat += Get(Stat.Intelligence);
            if (Get(Stat.GainAccuracyRatingEqualToStrength) != 0) flat += Get(Stat.Strength);
            if (Get(Stat.GainAccuracyRatingEqualTo2TimesStrength) != 0) flat += 2L * Get(Stat.Strength);
            additionalAccuracy = ActorScale.Saturate(flat);
            additionalAccuracyPct = ActorScale.Saturate(AccuracyRating.Increased(attacking, Specific));

            long basisAccuracy = (long)(Monsters.BaseAccuracy(skillLevel) ?? 0) + Get(Stat.AccuracyRating)
                + additionalAccuracy - skillStats.GetValueOrDefault(Stat.AccuracyRating);
            long increased = (long)Get(Stat.AccuracyRatingPlusPct) + linkOff.Accuracy + additionalAccuracyPct
                - skillStats.GetValueOrDefault(Stat.AccuracyRatingPlusPct);
            resolvedAccuracy = (int)Math.Clamp(Math.Round(basisAccuracy * Math.Max(0, 1 + increased / 100d)), 0, int.MaxValue);
        }

        // 2. Flat Added Damage from gear, quivers, rings, amulets, gloves, supports, skill stats, Battlemage, and Flame Link
        var ignite = MonsterIgnites.Settings.None;
        var bleed = MonsterIgnites.Settings.None;
        var poison = MonsterPoisons.Settings.None;
        if (!damage.IsZero)
        {
            int mainWeaponType = WeaponTypeStats.Of(weapons.MainHand?.ItemClass);
            int offWeaponType = weapons.OffHand is not null ? WeaponTypeStats.Of(weapons.OffHand.ItemClass)
                : weapons.HasShield ? WeaponTypeStats.Shield : WeaponTypeStats.EmptyHand;
            int mainAllOneHand = WeaponIdentity.AllOneHandMelee(weapons.MainHand?.LocalStats) ? 1 : 0;
            int offAllOneHand = WeaponIdentity.AllOneHandMelee(weapons.OffHand?.LocalStats) ? 1 : 0;
            bool onLowLife = companion is not null && !companion.Dead
                && LowLife.Is(companion.Life, companion.MaxLife,
                    LowLife.Threshold(Get(Stat.LowLifeThresholdPctOverride), Get(Stat.LowLifeThresholdPct)));
            bool onFullEs = companion is not null && computed.MaxEnergyShield > 0
                && player.Companion is { } esComp && esComp.EntityId == companion.ObjectId
                && esComp.EnergyShieldFull?.Invoke() == true;

            // Maximum pools belong to the follower, independent of current life and ward.
            int AddedStat(uint key) => key switch
            {
                Stat.Level => merc.Level,
                Stat.MaximumLife => (int)Math.Min(int.MaxValue, computed.MaxLife),
                Stat.MaximumMana => computed.MaxMana,
                Stat.MaximumEnergyShield => (int)Math.Min(int.MaxValue, computed.MaxEnergyShield),
                Stat.Ward => (int)Math.Min(int.MaxValue, computed.MaxWard),
                Stat.AccuracyRating => resolvedAccuracy,
                Stat.MainHandWeaponType => mainWeaponType,
                Stat.OffHandWeaponType => offWeaponType,
                WeaponIdentity.MainAllOneHandMelee => mainAllOneHand,
                WeaponIdentity.OffAllOneHandMelee => offAllOneHand,
                Stat.OnLowLife => onLowLife || Get(Stat.OnLowLife) != 0 ? 1 : 0,
                Stat.OnFullEnergyShield => onFullEs || Get(Stat.OnFullEnergyShield) != 0 ? 1 : 0,
                // MonsterModHit applies Enfeeble once from companion.Effects during live hits.
                Stat.EnfeebleDamagePlusPctFinal when companion is not null => 0,
                _ => Get(key),
            };
            bool attackHit = isAttack && !baseAttack.Secondary;
            SkillCatalog.Unarmed? weaponProfile = attackHit && !isShieldAttack
                ? hand is not null
                    ? new SkillCatalog.Unarmed(hand.AttackMs, 0, 0, hand.Range)
                    {
                        ItemClass = hand.ItemClass,
                        LocalSources = hand.LocalStats,
                        Bow = hand.IsBow,
                        WieldingWand = hand.IsWand,
                        Melee = hand.IsMelee,
                        OffHand = useOffHand && weapons.OffHand is not null,
                    }
                    : new SkillCatalog.Unarmed(variety.AttackMs, 0, 0, Math.Max(1, (int)variety.AttackRange))
                    {
                        Melee = isMelee,
                    }
                : null;

            var added = DamagePacket.Empty;
            if (!baseAttack.Secondary)
                added = DamageStats.RawAdded(DamagePacket.Empty, AddedStat, isSpell, dmgEff, retype: false);
            else
            {
                added = DamageStats.AddGlobalBaseDamage(DamagePacket.Empty, AddedStat);
                int minPhys = AddedStat(MinimumAddedPhysicalDamageStat), maxPhys = AddedStat(MaximumAddedPhysicalDamageStat);
                if (maxPhys > 0) added = added.Add(DamageType.Physical, new(minPhys, Math.Max(minPhys, maxPhys)));
                double wardChaos = DamageStats.WardAddedChaos(AddedStat);
                if (wardChaos > 0) added = added.Add(DamageType.Chaos, new(wardChaos, wardChaos));
                added = added.Scale(dmgEff);
            }

            if (attackHit)
                added = added.Add(SupportedAttackDamage.AddScaledAttackDamage(DamagePacket.Empty, AddedStat, resolvedAccuracy,
                    isMelee && !isShieldAttack && hand is null).Scale(dmgEff));

            foreach (var row in AttackAddedDamageStats)
            {
                long minAdd = 0, maxAdd = 0;
                if (attackHit)
                {
                    if (hand is not null)
                    {
                        minAdd += Get(row.WeaponMin);
                        maxAdd += Get(row.WeaponMax);
                    }
                    if (isBow)
                    {
                        minAdd += (long)Get(row.BowMin1) + Get(row.BowMin2);
                        maxAdd += (long)Get(row.BowMax1) + Get(row.BowMax2);
                    }
                    if (isWand)
                    {
                        minAdd += (long)Get(row.WandMin1) + Get(row.WandMin2);
                        maxAdd += (long)Get(row.WandMax1) + Get(row.WandMax2);
                    }
                }
                if (row.Type == DamageType.Fire && linkOff.FireMax > 0)
                {
                    minAdd += linkOff.FireMin;
                    maxAdd += linkOff.FireMax;
                }
                if (maxAdd > 0)
                {
                    double effMin = Math.Max(0, minAdd * dmgEff);
                    double effMax = Math.Max(effMin, maxAdd * dmgEff);
                    added = added.Add(row.Type, new DamageRange(effMin, effMax));
                }
            }
            if (attackHit && hand is not null)
            {
                foreach (var (family, ranges) in MeleeFamilyAddedDamageStats)
                {
                    if (!CompanionWeaponMatchesMeleeFamily(hand, family)) continue;
                    foreach (var (type, minStat, maxStat) in ranges)
                    {
                        int lo = Get(minStat), hi = Get(maxStat);
                        if (hi > 0)
                            added = added.Add(type, new DamageRange(Math.Max(0, lo * dmgEff), Math.Max(Math.Max(0, lo * dmgEff), hi * dmgEff)));
                    }
                }
                if (hand.LocalStats is { } localSources)
                {
                    void AddWeaponLocalPer10(DamageType type, uint minStat, uint maxStat, uint attrStat)
                    {
                        int lo = localSources.GetValueOrDefault(minStat), hi = localSources.GetValueOrDefault(maxStat);
                        if (lo == 0 && hi == 0) return;
                        double groups = Math.Max(0, AddedStat(attrStat)) / 10;
                        if (groups > 0)
                            added = added.Add(type, new DamageRange(groups * lo * dmgEff, groups * hi * dmgEff));
                    }
                    AddWeaponLocalPer10(DamageType.Cold, Stat.AttacksWithThisWeaponMinimumAddedColdDamagePer10Dexterity,
                        Stat.AttacksWithThisWeaponMaximumAddedColdDamagePer10Dexterity, Stat.Dexterity);
                    AddWeaponLocalPer10(DamageType.Fire, Stat.AttackMinimumAddedFireDamagePer10Strength,
                        Stat.AttackMaximumAddedFireDamagePer10Strength, Stat.Strength);
                    AddWeaponLocalPer10(DamageType.Lightning, Stat.AttackMinimumAddedLightningDamagePer10Dex,
                        Stat.AttackMaximumAddedLightningDamagePer10Dex, Stat.Dexterity);
                    AddWeaponLocalPer10(DamageType.Lightning, Stat.AttackMinimumAddedLightningDamagePer10Int,
                        Stat.AttackMaximumAddedLightningDamagePer10Int, Stat.Intelligence);
                    int esPct = localSources.GetValueOrDefault(Stat.EphemeralEdgeMaximumLightningDamageFromEsPct);
                    if (esPct > 0 && AddedStat(Stat.MaximumEnergyShield) is int maxEs and > 0)
                        added = added.Add(DamageType.Lightning, new DamageRange(0, (long)maxEs * esPct / 100.0 * dmgEff));
                    int lifePct = localSources.GetValueOrDefault(Stat.LocalFireDamageFromLifePct);
                    if (lifePct > 0 && AddedStat(Stat.MaximumLife) is int maxLife and > 0)
                    {
                        double fire = (long)maxLife * lifePct / 100.0 * dmgEff;
                        added = added.Add(DamageType.Fire, new DamageRange(fire, fire));
                    }
                }
            }
            if (!added.IsZero)
            {
                if (DamageStats.AddedRetyper(AddedStat) is { } retype)
                    added = retype(added, spell: isSpell && !baseAttack.Secondary, effectiveness: dmgEff);
                damage = damage.Add(added);
            }

            if (target is not null)
                damage = damage.Add(DamageType.Physical, PoachersAddedPhysical(target, now).Scale(dmgEff));

            if (explosiveBlast)
            {
                damage = damage.Scale(Math.Max(0, 1 + Get(Stat.ExplosiveArrowExplosionBaseDamagePlusPermyriad) / 10000d));
                int fireMin = Get(Stat.ExplosiveArrowExplosionMinimumAddedFireDamage);
                int fireMax = Get(Stat.ExplosiveArrowExplosionMaximumAddedFireDamage);
                if (fireMax > 0) damage = damage.Add(DamageType.Fire, new(fireMin, Math.Max(fireMin, fireMax)));
            }

            // Battlemage: spells gain % of main-hand weapon damage as added spell damage
            if (isSpell && !baseAttack.Secondary && weapons.MainHand is { } bmWeapon)
            {
                int bmPct = Get(Stat.SpellsYouCastGainPctOfBaseMainHandWeaponDamageAsAddedSpellDamage);
                if (bmPct > 0)
                    damage = damage.Add(bmWeapon.LocalDamage.Scale(bmPct / 100.0 * dmgEff));
            }

            // 3. Damage Conversion & Gain-as-Extra (PoE conversion order: Physical -> Lightning -> Cold -> Fire -> Chaos)
            // Skill, support and buff values stack with the equipment values. Keep skill conversion
            // separate so only the unclaimed share is available to equipment and Unholy Might.
            var conversionStats = new Dictionary<uint, int>(computed.StatValues);
            void Include(IReadOnlyDictionary<uint, int>? source)
            {
                if (source is null) return;
                foreach (var key in source.Keys) conversionStats[key] = Get(key);
            }
            Include(skillStats);
            Include(supportStats);
            Include(selfBuffStats);
            foreach (var layer in layers) Include(layer);
        if (iceShotCone) conversionStats[Stat.SkillPhysicalDamagePctToConvertToCold] = 100;
            var conversion = DamageStats.Conversion(conversionStats, Stats, baseAttack.Secondary ? null : isAttack);
            var local = attackHit ? hand?.LocalStats : null;
            var contact = target is not null && companion is not null
                ? AllyContactDamage(player, companion, target, now, conversionStats, local, AddedStat, attackHit,
                    attackHit && isMelee, attackHit && attacking.Claw, catalog.EffectId(effect))
                : default;
            if (contact.Flat is { } conditional) damage = damage.Add(conditional.Scale(dmgEff));
            if (contact.ColdAsFire > 0) conversion.AddGain(DamageType.Cold, DamageType.Fire, contact.ColdAsFire);
            TargetStateEffects against = default;
            if (target is not null && TargetStateModifiers.HasAnyHitModifier(key => conversionStats.GetValueOrDefault(key), local))
            {
                var state = AllyTargetSnapshot(player, companion, target, now, isProjectile);
                if (companion is not null && MonsterEffectiveCharges(companion, ChargeType.Power) is > 0 and var charges)
                    conversionStats[Stat.CurrentPowerCharges] = charges;
                var hitContext = new TargetStateContext(Spell: isSpell, Secondary: baseAttack.Secondary,
                    Melee: attackHit && isMelee, Projectile: isProjectile, Bow: isBow, HasWeapon: attackHit && hand is not null,
                    EffectId: catalog.EffectId(effect)) { UsesShield = isShieldAttack };
                against = TargetStateModifiers.Evaluate(in state, hitContext, conversionStats, weaponLocal: local);
                damage = against.AddBaseTo(damage, dmgEff);
                conversion = against.ApplyConversionGain(conversion);
            }
            if (avatar)
            {
                conversion.AddGlobal(DamageType.Physical, DamageType.Fire, 50 + Get(Stat.PhysicalDamagePctToConvertToFireWhileYouHaveAvatarOfFire));
                conversion.AddGlobal(DamageType.Cold, DamageType.Fire, 50);
                conversion.AddGlobal(DamageType.Lightning, DamageType.Fire, 50);
            }
            if (unholyMight) conversion.AddGlobal(DamageType.Physical, DamageType.Chaos, 100);
            if (strikeElement is { } element)
                conversion.AddSkill(DamageType.Physical, element, Get(Stat.ElementalStrikePhysicalDamagePctToConvert));
            if (attackHit && hand is not null)
            {
                int eachEle = hand.LocalStats?.GetValueOrDefault(Stat.WeaponPhysicalDamagePctToAddAsEachElement) ?? 0;
                if (eachEle > 0)
                    conversion.AddGain(DamageType.Physical, DamageType.Lightning, eachEle)
                        .AddGain(DamageType.Physical, DamageType.Cold, eachEle)
                        .AddGain(DamageType.Physical, DamageType.Fire, eachEle);
                int weaponRandGain = hand.LocalStats is not null
                    ? hand.LocalStats.GetValueOrDefault(Stat.WeaponPhysicalDamagePctToAddAsRandomElement)
                    : Get(Stat.WeaponPhysicalDamagePctToAddAsRandomElement);
                if (weaponRandGain > 0) conversion.AddPhysicalRandomElementGain(weaponRandGain);
                int weaponRandConvert = hand.LocalStats is not null
                    ? hand.LocalStats.GetValueOrDefault(Stat.LocalPhysicalDamagePctToConvertToARandomElement)
                    : Get(Stat.LocalPhysicalDamagePctToConvertToARandomElement);
                if (weaponRandConvert <= 0)
                    weaponRandConvert = Get(useOffHand && weapons.OffHand is not null
                        ? Stat.OffHandPhysicalDamagePctToConvertToARandomElement
                        : Stat.MainHandPhysicalDamagePctToConvertToARandomElement);
                if (weaponRandConvert > 0) conversion.AddPhysicalRandomElementConvert(weaponRandConvert);
                int coldOrLight = hand.LocalStats?.GetValueOrDefault(Stat.LocalPhysicalDamagePctToGainAsColdOrLightning) ?? 0;
                if (coldOrLight > 0) conversion.AddPhysicalColdOrLightningGain(coldOrLight);
            }
            if (isWand)
            {
                conversion.AddGlobal(DamageType.Physical, DamageType.Lightning, AddedStat(Stat.WandPhysicalDamagePctToConvertToLightning));
                SupportedAttackDamage.AddWandGains(conversion, AddedStat);
            }
            if (target is not null && conversion.HasRandomElementGain)
                conversion = conversion.ResolveRandomElement(AreaRng(player));

            if (target is not null)
            {
                string ailmentHand = baseAttack.Secondary ? "secondary"
                    : isSpell ? "spell"
                    : isShieldAttack || (useOffHand && weapons.OffHand is not null) ? "off_hand"
                    : "main_hand";
                var context = new AilmentPanelStats.Context(ailmentHand, isSpell && !baseAttack.Secondary, isMelee)
                {
                    WeaponStats = attackHit ? hand?.LocalStats : null,
                    BleedIncreased = against.BleedIncreased,
                    BleedMorePct = against.BleedMorePct,
                    BleedDotMultiplierPlus = against.BleedDotMultiplierPlus,
                    IgniteIncreased = against.IgniteIncreased,
                    CapturePoisonAgainstVines = true,
                };
                int AilmentStat(uint key) => key switch
                {
                    Stat.CriticalAilmentDotMultiplierPlus => ActorScale.Saturate((long)AddedStat(key) + 50),
                    Stat.DamagePlusPct => ActorScale.Saturate(AddedStat(key) + against.AilmentIncreased + contact.AilmentIncrease),
                    Stat.PhysicalDamagePlusPct => ActorScale.Saturate((long)AddedStat(key) + contact.Physical),
                    Stat.FireDamagePlusPct => ActorScale.Saturate((long)AddedStat(key) + contact.Fire),
                    Stat.ElementalDamagePlusPct => ActorScale.Saturate((long)AddedStat(key) + against.ElementalIncreased),
                    _ => AddedStat(key),
                };
                double ailmentMore = (companion is not null ? contact.AilmentMore : 1.0) * against.GeneralMoreFactor;
                var ailmentBase = ailmentMore != 1 ? damage.Scale(ailmentMore) : damage;
                var rows = AilmentPanelStats.Compute(context, ailmentBase, conversion, AilmentStat);
                if (Get(Stat.DealNoElementalDamage) == 0 && Get(Stat.ApplyScorchInsteadOfIgnite) == 0)
                {
                    ignite = MonsterIgnites.Settings.From(rows, ailmentHand, AilmentStat);
                    if (attackHit && ailmentHand == "main_hand"
                        && hand?.LocalStats?.GetValueOrDefault(Stat.UniqueIgniteChancePctWhenInMainHand) is > 0 and var dyadusIgnite)
                        ignite = ignite with { Chance = (int)Math.Min(100, (long)ignite.Chance + dyadusIgnite) };
                }
                if (attackHit)
                    bleed = BleedSettings(rows, ailmentHand, AilmentStat, hand?.LocalStats, isMelee, isBow, isProjectile);
                if (attackHit && baseAttack.AlwaysBleedsOnHit) bleed = bleed with { Chance = 100 };
                // Equipment and supports can enable poison on other skills too.
                var poisonLocal = attackHit ? hand?.LocalStats : null;
                if (!MonsterPoisons.Prohibited(AilmentStat))
                {
                    poison = MonsterPoisons.Settings.From(rows, ailmentHand, AilmentStat, poisonLocal,
                        projectileAttack: attackHit && isProjectile);
                    if (companion is not null && contact.ChaosMore != 0)
                        poison = RepeatAilment(poison, Math.Max(0.0, 1.0 + contact.ChaosMore / 100.0));
                    poison = poison with
                    {
                        Seconds = effect == 1087 ? poison.Seconds * Get(Stat.BaseSkillEffectDuration) / (1000 * Ailments.PoisonDurationSeconds) : poison.Seconds,
                        Chance = ActorScale.Saturate((long)Get(Stat.BaseChanceToPoisonOnHitPct)
                            + (attackHit ? Get(Stat.ChanceToPoisonOnHitWithAttacksPct)
                                : baseAttack.Secondary ? 0 : Get(Stat.SpellsChanceToPoisonOnHitPct))),
                        MeleeAttack = attackHit && isMelee,
                    };
                    if (attackHit && hand is { } armed && poisonLocal is not null)
                    {
                        long dagger = (long)AilmentStat(Stat.ChanceToPoisonOnCriticalStrikeWithDaggerPct)
                            + (AilmentStat(Stat.PoisonOnCriticalStrikeWithDagger) != 0 ? 100L : 0);
                        long bow = (long)AilmentStat(Stat.ChanceToPoisonOnCriticalStrikeWithBowPct)
                            + (AilmentStat(Stat.PoisonOnCriticalStrikeWithBow) != 0 ? 100L : 0);
                        long criticalChance = armed.ItemClass == "Bow" ? bow
                            : WeaponTypeDamage.FamilyOf(armed.ItemClass) == "dagger" || WeaponIdentity.AllOneHandMelee(poisonLocal)
                                ? dagger : 0;
                        poison = poison with
                        {
                            WeaponChance = poisonLocal.GetValueOrDefault(Stat.LocalPoisonOnHit) != 0
                                ? ActorScale.Saturate(100L + poison.WeaponChance) : poison.WeaponChance,
                            WeaponCriticalChance = ActorScale.Saturate((long)poison.WeaponCriticalChance + criticalChance),
                        };
                    }
                }
            }
            // Hit-only additions must stay out of the ailment bases above.
            damage = against.AddHitOnlyTo(damage, dmgEff);

            // 4. Resolve each conversion path before merging equal destination types.
            // The shared hit resolver owns generic, attack/spell, aura and damage-type modifiers.
            long extraInc = Get(Stat.MinionDamageIncreasesAndReductionsAlsoAffectsYou) != 0 ? Get(Stat.MinionDamagePlusPct) : 0;
            int onBurning = Get(Stat.DamagePlusPctWhenOnBurningGround);
            if (onBurning != 0 && companion is not null
                && (MapEssences.EssenceGroundContactAt(player, companion.Walk.Position(now), now) & GroundContact.Burning) != 0)
                extraInc += onBurning;
            if (isBow && piercedTarget && Get(Stat.ArrowDamagePlus50PctVsPiercedTargets) != 0) extraInc += 50;
            if (Get(Stat.LightRadiusAdditiveModifiersApplyToDamage) != 0) extraInc += Get(Stat.LightRadiusPlusPct);
            if (target?.Rarity == MonsterRarity.Rare) extraInc += Get(Stat.DamagePlusPctVsRareMonsters);
            extraInc += against.HitIncreased + contact.HitIncrease;
            if (Get(Stat.DamageWhileNoFrenzyChargesPlusPct) is not 0 and var noFrenzyDamage
                && (companion is null
                    ? MonsterEffectiveCharges(computed.StatValues, default, ChargeType.Frenzy) == 0
                    : MonsterEffectiveCharges(companion, ChargeType.Frenzy) == 0))
                extraInc += noFrenzyDamage;
            Func<uint, int> hitStat = AddedStat;
            HitIncreases weaponIncreases = default;
            if (attackHit)
            {
                int perArmour = Get(ArmourAttackDamage.Per450Armour), perEvasion = Get(ArmourAttackDamage.Per450Evasion);
                if (perArmour != 0 || perEvasion != 0)
                {
                    var defences = computed.Mods.Effects;
                    int armour = (int)Math.Clamp(Math.Round(CompanionArmour(defences,
                        !(hasEnergyShield ?? (computed.MaxEnergyShield > 0)))), 0, int.MaxValue);
                    int evasion = defences.Evasion(Monsters.BaseEvasion(skillLevel) ?? 0,
                        defences[Stat.CombinedArmourAndEvasionRatingPlusPct]);
                    extraInc += ArmourAttackDamage.Total(0, armour, perArmour, evasion, perEvasion);
                }
                if (weapons.HasShield && Get(Stat.AttackDamagePlusPctPer75ArmourOrEvasionOnShield) is int perShield75 and not 0)
                    extraInc += (long)(Math.Max(0, weapons.ShieldArmour + weapons.ShieldEvasion) / 75) * perShield75;
                if (isMelee && (companion is null || companion.Life == companion.MaxLife))
                    extraInc += Get(Stat.MeleeDamagePlusPctWhenOnFullLife);
                if (weaponProfile is not null)
                {
                    hitStat = SupportedAttackDamage.HitModifiers(weaponProfile, AddedStat, resolvedAccuracy);
                    if (hand is not null) hitStat = WeaponAttributeDamage.Read(armed: true, hitStat);
                    extraInc += SupportedAttackDamage.WeaponIncrease(weaponProfile, hitStat, isMelee);
                    weaponIncreases = WeaponTypeDamage.Of(weaponProfile, hitStat, isMelee);
                }
                else if (isShieldAttack)
                {
                    var shieldStub = new SkillCatalog.Unarmed(variety.AttackMs, 0, 0, Math.Max(1, (int)variety.AttackRange))
                        { ItemClass = "Shield" };
                    hitStat = SupportedAttackDamage.HitModifiers(shieldStub, AddedStat, resolvedAccuracy);
                    weaponIncreases = WeaponTypeDamage.Of(shieldStub, hitStat, isMelee);
                }
            }
            if (isTrapOrMine)
                extraInc += (long)Get(isTrap ? Stat.TrapDamagePlusPct : Stat.MineDamagePlusPct) + Get(Stat.TrapOrMineDamagePlusPct);

            // Common More multipliers (Luminary + skill/support *_final)
            int trauma = linkOff.Trauma;
            long traumaMore = (long)trauma * Get(Stat.TraumaStrikeDamagePlusPctFinalPerTrauma)
                + Math.Min(200, (long)trauma * Get(Stat.TraumaStrikeDamagePlusPctFinalPerTraumaCapped));
            double commonMore = against.GeneralMoreFactor * Math.Max(0, 1 + traumaMore / 100d)
                * Math.Max(0, 1 + frenzyCharges * (double)Get(Stat.FrenzySkillAttackDamagePlusPctFinalPerFrenzyCharge) / 100);
            if (effect == 12226 && target is not null && FlaskRecovery.LowLife(target.Life, target.MaxLife))
                commonMore = MulMore(commonMore, selfBuffStats?.GetValueOrDefault(Stat.VaalCleaveExecutionerDamageAgainstEnemiesOnLowLifePlusPct) ?? 0);
            if (target is not null && companion is not null) commonMore *= contact.HitMore;
            if (merc.IsPermanent)
                commonMore *= LuminaryBonusesOf(player).MercenaryDamageMoreFactor(merc.Level, computed.EquippedUniqueCount)
                    * global::Game.MapMinionDamageFactor(player);

            static double MulMore(double acc, int pct) => pct != 0 ? acc * Math.Max(0.0, 1.0 + pct / 100.0) : acc;

            if (target is not null && computed.StatValues.GetValueOrDefault(Stat.MapAlliedMercenaryDamagePlusPctFinalVsMercenariesAndRogueExiles)
                is int vsMercs and not 0 && IsMercenaryOrRogueExile(player, target))
                commonMore = MulMore(commonMore, vsMercs);

            // Avoid double-applying skill-native ActiveSkillDamagePlusPctFinal if BossKits.AttackFor already baked it into a fallback hit
            if (!usedFallbackBaseDamage || (isSpell && effect != 8887))
                commonMore = MulMore(commonMore, SkillOrSupp(Stat.ActiveSkillDamagePlusPctFinal));
            else
                commonMore = MulMore(commonMore, supportStats?.GetValueOrDefault(Stat.ActiveSkillDamagePlusPctFinal) ?? 0);
            if (attackHit)
                commonMore = MulMore(commonMore, Get(Stat.ActiveSkillAttackDamagePlusPctFinal));
            else if (isSpell && !baseAttack.Secondary)
                commonMore = MulMore(commonMore, Get(Stat.ActiveSkillSpellDamagePlusPctFinal));
            if (isProjectile)
            {
                commonMore = MulMore(commonMore, Get(Stat.ActiveSkillProjectileDamagePlusPctFinal));
                commonMore = MulMore(commonMore, Get(Stat.ActiveSkillHitAilmentDamageWithProjectilePlusPctFinal));
                commonMore = MulMore(commonMore, Get(Stat.SupportMultipleProjectileDamagePlusPctFinal));
            }
            if (isArea)
            {
                commonMore = MulMore(commonMore, Get(Stat.SupportAreaConcentrateAreaDamagePlusPctFinal));
                if (isMelee) commonMore = MulMore(commonMore, Get(Stat.SupportPulveriseMeleeAreaDamagePlusPctFinal));
            }
            if (isMelee) commonMore = MulMore(commonMore, Get(Stat.SupportMultipleAttackDamagePlusPctFinal));
            if (isMelee && attackHit) commonMore = MulMore(commonMore, linkOff.OwnerMeleeMore);
            if (isTrapOrMine) commonMore = MulMore(commonMore, Get(Stat.SupportTrapAndMineDamagePlusPctFinal));
            if (isSlam) commonMore = MulMore(commonMore, Get(Stat.SupportAncestralSlamBigHitDamageWithHitsAndAilmentsPlusPctFinal));
            commonMore = MulMore(commonMore, Get(Stat.SupportBetterAilmentsHitDamagePlusPctFinal));
            if (target is not null && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, now) > 0)
                commonMore = MulMore(commonMore, Get(Stat.SupportHypothermiaDamagePlusPctVsChilledEnemiesFinal));

            weaponIncreases = against.CombineIncreases(weaponIncreases);
            int blindFire = companion is null ? Get(Stat.FireDamagePlusPctToBlindedEnemies) : 0;
            var extra = weaponIncreases with
            {
                Elemental = ActorScale.Saturate((long)weaponIncreases.Elemental
                    + (attackHit && hand is not null ? Get(Stat.WeaponElementalDamagePlusPct) : 0)),
                Cold = ActorScale.Saturate((long)weaponIncreases.Cold + contact.ColdHit),
                Lightning = ActorScale.Saturate((long)weaponIncreases.Lightning + contact.LightningHit),
                ChaosMorePct = ActorScale.Saturate((long)weaponIncreases.ChaosMorePct + contact.ChaosMore),
                Fire = ActorScale.Saturate((long)weaponIncreases.Fire + contact.Fire
                    + (target is not null && blindFire != 0 && Blinded(player, target.ObjectId, now) ? blindFire : 0)),
                Physical = ActorScale.Saturate((long)weaponIncreases.Physical + contact.Physical
                    + (attackHit && weapons.IsDualWielding ? Get(Stat.PhysicalDamageWhileDualWieldingPlusPct) : 0)),
            };

            double SkillMore(DamageTypeHistory history)
            {
                double more = commonMore;
                if ((history & DamageTypeHistory.Physical) != 0)
                {
                    if (isMelee && attackHit) more = MulMore(more, Get(Stat.SupportMeleePhysicalDamagePlusPctFinal));
                    more = MulMore(more, Get(Stat.SupportBrutalityPhysicalDamagePlusPctFinal));
                    more = MulMore(more, Get(Stat.ActiveSkillPhysicalDamagePlusPctFinal));
                }
                if ((history & DamageTypeHistory.Elemental) != 0)
                {
                    more = MulMore(more, Get(Stat.SupportGemElementalDamagePlusPctFinal));
                    more = MulMore(more, Get(Stat.ActiveSkillElementalDamagePlusPctFinal));
                    if (attackHit)
                    {
                        more = MulMore(more, Get(Stat.SupportAttackSkillsElementalDamagePlusPctFinal));
                        more = MulMore(more, Get(Stat.SupportWeaponElementalDamagePlusPctFinal));
                    }
                }
                if ((history & DamageTypeHistory.Fire) != 0) more = MulMore(more, Get(Stat.ActiveSkillFireDamagePlusPctFinal));
                if ((history & DamageTypeHistory.Cold) != 0) more = MulMore(more, Get(Stat.ActiveSkillColdDamagePlusPctFinal));
                if ((history & DamageTypeHistory.Lightning) != 0) more = MulMore(more, Get(Stat.ActiveSkillLightningDamagePlusPctFinal));
                if ((history & DamageTypeHistory.Chaos) != 0) more = MulMore(more, Get(Stat.ActiveSkillChaosDamagePlusPctFinal));
                return double.IsFinite(more) ? more : 0.0;
            }

            damage = PlayerHitDamage.Resolve(damage, hitStat, conversion, isSpell, isMelee, isArea, isProjectile,
                secondary: baseAttack.Secondary, wieldingWand: isWand, additionalIncreased: extraInc,
                wieldingBow: isBow, additional: extra, typedMore: SkillMore).Round();
        }

        // 5. Attack / Cast / Trap / Warcry Speed Scaling
        double baseSec;
        double speedInc;
        double speedMore = 1.0;
        if (isTrapOrMine)
        {
            baseSec = baseAttack.Seconds;
            speedInc = Get(isTrap ? Stat.TrapThrowingSpeedPlusPct : Stat.MineLayingSpeedPlusPct);
            if (!catalog.HasType(effect, "RemoteMined") && Get(Stat.IsRemoteMine) == 0
                && Get(Stat.AdditiveCastSpeedModifiersApplyToTrapThrowingSpeed) != 0)
                speedInc += (long)Get(Stat.BaseCastSpeedPlusPct) + Get(Stat.CastSpeedPlusPct) + Get(Stat.AttackAndCastSpeedPlusPct);
            speedMore = Math.Max(0.2, 1.0 + Get(Stat.SupportTrapAndMineDamageTrapThrowingSpeedPlusPctFinal) / 100.0);
        }
        else if (catalog.IsWarcry(effect))
        {
            baseSec = catalog.CastTimeMs(effect) is > 0 and var wcMs ? wcMs / 1000.0 : baseAttack.Seconds;
            speedInc = Get(Stat.WarcrySpeedPlusPct);
        }
        else if (isSpell)
        {
            baseSec = catalog.CastTimeMs(effect) is > 0 and var ctMs ? ctMs / 1000.0 : variety.AttackMs / 1000.0;
            speedInc = Get(Stat.BaseCastSpeedPlusPct) + Get(Stat.CastSpeedPlusPct) + Get(Stat.AttackAndCastSpeedPlusPct);
            speedMore = Math.Max(0.2, 1.0 + Get(Stat.ActiveSkillCastSpeedPlusPctFinal) / 100.0);
        }
        else
        {
            // Weapon base attack time (+ Leap Slam additional_weapon_base_attack_time_ms)
            int weaponMs = hand?.AttackMs ?? variety.AttackMs;
            int extraMs = Get(Stat.AdditionalWeaponBaseAttackTimeMs);
            baseSec = Math.Max(0.15, (weaponMs + extraMs) / 1000.0);
            speedInc = AttackSpeedIncrease(attacking, Get);
            // Undeniable uses 150 despite the legacy stat name (AccuracyAttackSpeedDelta).
            speedInc += (long)Get(Stat.AttackSpeedPlusPctPer200AccuracyRating) * (resolvedAccuracy / 150);
            if (companion is null || companion.Life == companion.MaxLife)
                speedInc += Get(Stat.AttackSpeedPlusPctWhenOnFullLife);
            if (useOffHand && weapons.OffHand is not null)
            {
                int WeaponStat(uint key) => key switch
                {
                    Stat.MainHandWeaponType => WeaponTypeStats.Of(weapons.MainHand?.ItemClass),
                    Stat.OffHandWeaponType => WeaponTypeStats.Of(weapons.OffHand.ItemClass),
                    WeaponIdentity.MainAllOneHandMelee => WeaponIdentity.AllOneHandMelee(weapons.MainHand?.LocalStats) ? 1 : 0,
                    WeaponIdentity.OffAllOneHandMelee => WeaponIdentity.AllOneHandMelee(weapons.OffHand.LocalStats) ? 1 : 0,
                    _ => Get(key),
                };
                speedInc += OffHandAttackSpeedBonus(attacking, WeaponStat);
            }
            // The companion's fallback attack uses the variety's timing without unarmed alternation.
            if (hand is not null) speedMore *= 1 + InherentAttackSpeedMore(attacking, Get) / 100d;
            int geplSpeedMult = MercenaryTables.AttackSpeedMultiplierPct(effect, skillLevel);
            if (geplSpeedMult != 0) speedMore *= Math.Max(0.2, 1.0 + geplSpeedMult / 100.0);
            speedMore *= Math.Max(0.2, 1.0 + Get(Stat.ActiveSkillAttackSpeedPlusPctFinal) / 100.0);
            if (!isTrapOrMine)
                speedMore *= Math.Max(0.2, 1.0 + Get(Stat.AttacksYouUseYourselfAttackSpeedPlusPctFinalFromLioneyeGlare) / 100.0);
            speedMore *= Math.Max(.2, 1 + frenzyCharges * (double)Get(Stat.FrenzySkillAttackSpeedPlusPctFinalPerFrenzyCharge) / 100);
            if (isMelee)
            {
                speedMore *= Math.Max(0.2, 1.0 + Get(Stat.SupportMultipleAttacksMeleeAttackSpeedPlusPctFinal) / 100.0);
                speedMore *= Math.Max(0.2, 1.0 + Get(Stat.SupportPulveriseAttackSpeedPlusPctFinal) / 100.0);
            }
        }
        if (!isTrapOrMine && !catalog.IsWarcry(effect) && player.Companion is { } activeCompanion
            && now < activeCompanion.WarcryOnslaughtUntil && Get(Stat.CurrentlyHasOnslaught) == 0)
            speedInc += 20;
        double scaledSeconds = Math.Clamp(baseSec / Math.Max(0.2, 1.0 + speedInc / 100.0) / Math.Max(0.2, speedMore), 0.15, 4.0);

        // 6. Area, Projectiles, Penetration, Crit, & Special Support Modifiers
        long lightArea = (long)Get(Stat.LightRadiusPlusPct) * Get(Stat.LightRadiusAdditiveModifiersApplyToAreaPctValue) / 100;
        double aoeInc = 1.0 + (Get(Stat.BaseSkillAreaOfEffectPlusPct) + lightArea) / 100.0;
        double aoeMore = 1.0 + Get(Stat.SupportConcentratedEffectSkillAreaOfEffectPlusPctFinal) / 100.0;
        double areaScale = Math.Sqrt(Math.Clamp(aoeInc * aoeMore, 0.2, 6.0));
        double scaledArea = baseAttack.AreaRadius > 0 ? baseAttack.AreaRadius * areaScale : 0;

        int extraProj = Math.Max(0, computed.StatValues.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles)
            + (supportStats?.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles) ?? 0)
            + (isAttack && hand?.IsBow == true && Get(Stat.SkillCanFireArrows) != 0
                ? Get(Stat.NumberOfAdditionalArrows) - skillStats.GetValueOrDefault(Stat.NumberOfAdditionalArrows) : 0));
        bool projNova = Get(Stat.ProjectilesNova) != 0;
        var scaledProj = baseAttack.Projectile;
        if (scaledProj is not null && (extraProj > 0 || projNova || areaScale != 1.0))
        {
            int nextCount = Math.Clamp(Math.Max(1, scaledProj.Count) + extraProj, 1, 24);
            double nextSpread = projNova ? Math.Tau
                : nextCount > 1 && scaledProj.SpreadRadians == 0 ? 0.45 : scaledProj.SpreadRadians;
            scaledProj = scaledProj with
            {
                Count = nextCount,
                SpreadRadians = nextSpread,
                AreaRadius = scaledProj.AreaRadius > 0 ? scaledProj.AreaRadius * areaScale : scaledProj.AreaRadius,
            };
        }

        double scaledRange = baseAttack.Range;
        if (SkillCatalog.ActionTypeId(effect) == "ShieldWaves")
        {
            // Shield Crush (ShieldWaves, ActionClasses.cs:136): 3 overlapping frontal waves, base reach 18 + active_skill_base_radius_+.
            double waveReach = Math.Max(14, (18 + Math.Max(0, Get(Stat.ActiveSkillBaseRadiusPlus))) * areaScale);
            scaledRange = Math.Max(scaledRange, waveReach);
            scaledArea = Math.Max(scaledArea, waveReach);
        }
        if (isMelee && hand is not null && baseAttack.Use is null && !baseAttack.Ranged)
            scaledRange = Math.Max(scaledRange, hand.Range + Math.Max(0, Get(Stat.MeleeWeaponRangePlus)));
        if (baseAttack.AreaAtSelf && scaledArea > 0)
            scaledRange = Math.Max(scaledRange, scaledArea);
        if ((isBow || isWand || scaledProj is not null) && scaledRange < 45)
            scaledRange = 45;

        // Dual Strike already folds both hands into one damage packet. Keep only independent repeats.
        int baseHits = effect == 314 && weapons.IsDualWielding
            ? 1 + Math.Max(0, skillStats.GetValueOrDefault(Stat.BaseSkillNumberOfAdditionalHits)) : baseAttack.Hits;
        int selfRepeat = CompanionSelfAttackRepeats(catalog, effect, isAttack, isTrapOrMine, Get);
        int hits = Math.Max(1, baseHits + (isMelee ? Math.Max(0, Get(Stat.BaseMeleeAttackRepeatCount)) : 0) + selfRepeat);

        // Generic chance and multiplier are already on the hit snapshot. Only project
        // the typed bonuses and the active skill's own contribution into those buckets.
        bool spellHit = isSpell && !baseAttack.Secondary;
        bool strikingOffHand = attackContact && !isShieldAttack && useOffHand && weapons.OffHand is not null;
        int intrinsic = hand?.BaseCritPermyriad ?? MonsterModEffects.DefaultBaseCriticalChance;
        if (strikingOffHand)
            intrinsic = ActorScale.Saturate((long)intrinsic
                + Get(Stat.AdditionalOffHandCriticalStrikeChanceWhileDualWielding)
                + Get(Stat.AdditionalOffHandCriticalStrikeChancePermyriad));
        if (attackContact && !isShieldAttack)
        {
            int replacement = Get(hand is null ? AttackBaseCriticalStrike.UnarmedBaseStat : AttackBaseCriticalStrike.WeaponOverrideStat);
            if (replacement > 0) intrinsic = replacement;
        }
        bool destructiveLinkCrit = isAttack && !isShieldAttack && !strikingOffHand && linkOff.MainHandCrit is int;
        long basis = destructiveLinkCrit ? linkOff.MainHandCrit!.Value
            : isSpell ? (long)(catalog.SpellCritChance(effect, skillLevel) ?? MonsterModEffects.DefaultBaseCriticalChance)
                + Get(Stat.BaseSpellCriticalStrikeChance)
            : (long)intrinsic + (catalog.AttackCritChance(effect, skillLevel) ?? 0);
        if (!destructiveLinkCrit)
        {
            basis += Get(AddedBaseCriticalStrike.Generic);
            if (attackContact) basis += Get(AddedBaseCriticalStrike.Attack);
            if (spellHit) basis += Get(AddedBaseCriticalStrike.Spell);
        }
        int baseCrit = (int)Math.Clamp(basis, 0, destructiveLinkCrit ? 10_000 : int.MaxValue);

        int Typed(uint key) => key is Stat.CriticalStrikeChancePlusPct or Stat.BaseCriticalStrikeMultiplierPlus
            ? skillStats.GetValueOrDefault(key) : Get(key);
        long critIncrease = 0, critMultiplier = 0;
        if (attackContact)
        {
            var selected = strikingOffHand ? AttackHand.Off : AttackHand.Main;
            if (!destructiveLinkCrit)
                critIncrease = AttackBaseCriticalStrike.IncreasedSum(attacking, key => Typed(key))
                    + (long)Get(Stat.AttackCriticalStrikeChancePlusPctPer200AccuracyRating) * (resolvedAccuracy / 200);
            critMultiplier = AttackCriticalMultiplierBonus(attacking, Typed)
                + JewelRound5SkillCriticalMultiplierBonus(catalog, effect, attacking, hand is not null ? selected : AttackHand.Main, Get);
            if (!destructiveLinkCrit && hand is not null)
                critIncrease += JewelRound5AttackCriticalChanceBonusPct(computed.StatValues, selected);
        }
        else if (spellHit)
        {
            var held = attacking with { Bow = hand?.IsBow == true };
            critIncrease = SpellCriticalIncrease(held, Typed);
            critMultiplier = SpellCriticalMultiplierBonus(held, Typed);
        }

        bool rt = Get(Stat.ResoluteTechnique) != 0;
        int overcapFirePen = 0;
        if (Get(Stat.OvercappedFireResistanceGainAsFirePenetration) != 0)
        {
            if (companion is not null)
            {
                var fireRes = global::Game.CompanionHitResistance(companion, DamageType.Fire, now);
                overcapFirePen = Math.Min(200, DamageModel.Overcap(fireRes.Value, fireRes.Maximum));
            }
            else
                overcapFirePen = Math.Min(200, DamageModel.Overcap(computed.UncappedFireResistance, computed.MaxFireResistance));
        }
        // The follower's raw stats include both spellings of each elemental roll. The player's
        // non-base rows are panel totals, so this translation belongs only to the follower.
        long ExtraPenetration(uint key)
        {
            long extra = (long)(supportStats?.GetValueOrDefault(key) ?? 0)
                + (selfBuffStats?.GetValueOrDefault(key) ?? 0)
                + TemporaryStatSum(layers, key);
            return extra + (key switch
            {
                Stat.BaseReduceEnemyFireResistancePct => (long)Get(Stat.ReduceEnemyFireResistancePct) + overcapFirePen,
                Stat.BaseReduceEnemyColdResistancePct => Get(Stat.ReduceEnemyColdResistancePct),
                Stat.BaseReduceEnemyLightningResistancePct => Get(Stat.ReduceEnemyLightningResistancePct),
                _ => 0,
            });
        }
        var pen = Penetration.FromSources(computed.StatValues, attackContact, skillStats,
            attackContact && !isShieldAttack ? hand?.LocalStats : null, ExtraPenetration);

        var scaledTrap = baseAttack.Trap is { } trap
            ? trap with
            {
                Damage = damage,
                AreaRadius = trap.AreaRadius > 0 ? trap.AreaRadius * areaScale : 0,
                Projectile = trap.Projectile is { } tp
                    ? tp with
                    {
                        Count = Math.Clamp(Math.Max(1, tp.Count) + extraProj, 1, 24),
                        SpreadRadians = projNova ? Math.Tau : tp.SpreadRadians,
                    } : null,
            }
            : null;

        var scaledAttack = baseAttack with
        {
            Damage = damage,
            Seconds = scaledSeconds,
            Range = scaledRange,
            AreaRadius = scaledArea,
            Projectile = scaledProj,
            Trap = scaledTrap,
            Hits = hits,
            DualWielding = weapons.IsDualWielding,
        };

        return new CompanionOffence(
            Attack: scaledAttack,
            BaseCritPermyriad: baseCrit,
            CriticalIncrease: ActorScale.Saturate(critIncrease),
            CriticalMultiplier: ActorScale.Saturate(critMultiplier),
            AdditionalAccuracy: additionalAccuracy,
            AdditionalAccuracyPct: additionalAccuracyPct,
            Penetration: pen,
            CannotCrit: rt || Get(Stat.GlobalCannotCrit) != 0 || Get(Stat.VirtualGlobalCannotCrit) != 0
                || attackContact && Get(Stat.CannotCriticalStrikeWithAttacks) != 0,
            IgnoreEvasion: explosiveBlast || rt || Get(Stat.GlobalAlwaysHit) != 0,
            SkillStats: skillStats.Count > 0 ? skillStats : null,
            OffHand: strikingOffHand,
            CannotInflictAilments: Get(Stat.CannotInflictStatusAilments) != 0,
            Ignite: ignite,
            Bleed: bleed,
            Poison: poison,
            WeaponLocal: isAttack && !baseAttack.Secondary ? hand?.LocalStats : null,
            AdditionalWitherChance: unholyMight ? 25 : 0,
            AdditionalChains: Math.Max(0, Get(Stat.NumberOfChains)),
            PierceCount: Math.Max(0, Get(Stat.ProjectileBaseNumberOfTargetsToPierce)),
            AlwaysPierce: Get(Stat.AlwaysPierce) != 0,
            ProjectilesReturn: Get(Stat.ProjectilesReturn) != 0,
            ProjectilesNova: projNova,
            ProjectileSpeedPct: Get(Stat.BaseProjectileSpeedPlusPct) + Get(Stat.ProjectileSpeedPlusPct),
            AreaScaleFactor: areaScale,
            ExtraTrapsToThrow: Math.Max(0, Get(Stat.NumberOfAdditionalTrapsToThrow)
                + (isTrap && weapons.IsDualWielding ? Get(Stat.ThrowXAdditionalTrapsIfDualWielding) : 0)),
            ExtraTrapsAllowed: Math.Max(0, Get(Stat.NumberOfAdditionalTrapsAllowed)),
            ExtraTotemsAllowed: Math.Max(0, Get(Stat.BaseNumberOfTotemsAllowed)),
            OverrideFinalCrit: destructiveLinkCrit);
    }

    // ---- Companion Tick (AI, Follow/Teleport, Regen/Recoup/ES, Auras, Skills, Strikes, Traps, Grounds, Summons) ---------------

    static readonly IReadOnlyDictionary<uint, int> EmptyCompanionStats = new Dictionary<uint, int>();

    static HashSet<ushort>? SnapshotCompanionShrineRowsLocked(CompanionRuntime comp)
    {
        HashSet<ushort>? rows = null;
        if (comp.Computed.Mods.ShrineBuffRows is { Count: > 0 } encounterRows)
            rows = [.. encounterRows];
        for (int i = 0; i < comp.ActiveSelfBuffs.Count; i++)
        {
            ushort row = comp.ActiveSelfBuffs[i].BuffRow;
            if (row != 0) (rows ??= []).Add(row);
        }
        return rows;
    }

    static void SyncCompanionBuffEffectsOutsideLock(Player player, uint entityId,
        IReadOnlyDictionary<uint, int> stats, HashSet<ushort>? existingRows) =>
        GameEvents.SyncCompanionBuffEffects(
            player, entityId, stats, existingRows is not null ? existingRows.Contains : null, affectedByFlasks: false);

    async Task TickCompanion(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || player.Paused) return;
        if (!companions.TryGetValue(player, out var quickComp) || quickComp.Closed) return;

        List<uint>? removals = null;
        List<(uint Id, byte[] Create, byte[] Wake)>? spawns = null;
        List<(uint Id, byte[] Packet, bool EndAction)>? trapDetonations = null;
        HashSet<Player>? allyStatRefresh = null;
        bool launchedProjectile = false;
        byte? auraRefreshKey = null;
        uint clearBuffsEntityId = 0;
        uint syncBuffsEntityId = 0;
        IReadOnlyDictionary<uint, int>? syncBuffsStats = null;
        HashSet<ushort>? syncBuffsExisting = null;
        long buffEffectsRev = GameEvents.CompanionBuffEffects.Revision;

        using (ProjectileMutation(player))
        {
            if (!companions.TryGetValue(player, out var comp) || comp.Closed) return;
            var m = comp.Monster;
            if (player.Closed || player.LeavingArea) return;
            if (m.Dead || m.Life == 0 || !player.Area.Monsters.TryGetValue(comp.EntityId, out var held) || !ReferenceEquals(held, m))
            {
                if (player.Companion is { } deadComp && deadComp.EntityId == comp.EntityId)
                    ClearCompanionBootEffectsLocked(deadComp);
                ClearCompanionSharedAuras(player, comp.EntityId);
                ClearCompanionBlasphemyAurasLocked(player, comp, now);
                ClearCompanionTauntsLocked(player, comp.EntityId);
                ClearCompanionSelfBuffs(player, comp);
                clearBuffsEntityId = comp.EntityId;
                ClearCompanionAllyBuffsLocked(player, comp, ref allyStatRefresh);
                goto FlushAsync;
            }

            double dotFrom = comp.LastTick;
            double elapsed = Math.Max(0, now - dotFrom);
            comp.LastTick = now;

            bool grace = InGracePeriod(player);
            bool nonCombat = IsTownOrHideout(player);
            // 1. Expire self-buffs, ally target buffs (Prismplate, etc.) & guard shield
            if (ExpireCompanionSelfBuffsLocked(player, comp, now)) auraRefreshKey = comp.Mercenary.Key;
            if (comp.LastBuffEffectsRevision != buffEffectsRev
                || !ReferenceEquals(comp.LastBuffEffectsStats, comp.Computed.StatValues))
            {
                comp.LastBuffEffectsRevision = buffEffectsRev;
                comp.LastBuffEffectsStats = comp.Computed.StatValues;
                syncBuffsEntityId = comp.EntityId;
                syncBuffsStats = comp.Computed.StatValues;
                syncBuffsExisting = SnapshotCompanionShrineRowsLocked(comp);
            }
            if (StepCompanionStolenModsLocked(player, comp, now)) RebuildCompanionBuffStatsLocked(comp);
            ExpireCompanionAllyBuffsLocked(player, comp, now, ref allyStatRefresh);
            if (player.Companion is { } activeCompanion && activeCompanion.EntityId == comp.EntityId)
            {
                ExpireCompanionChargesLocked(player.Area, activeCompanion, now);
                TickCompanionDeathWalkLocked(player, activeCompanion, now);
                if (nonCombat)
                {
                    ClearCompanionBootEffectsLocked(activeCompanion);
                }
                else if (!grace)
                {
                    LeaveCompanionBootGroundLocked(player, activeCompanion, now);
                    TickCompanionBootScorchLocked(player, activeCompanion, now);
                    if (comp.Computed.SquirmingTerrorWorms > 0 && now >= comp.NextSquirmingWormsAt)
                    {
                        comp.NextSquirmingWormsAt = now + 2.0;
                        QueueWrithingWorms(player, comp.Computed.SquirmingTerrorWorms, now, m.Walk.Position(now));
                    }
                }
                if (!nonCombat)
                {
                    bool fireDotImmune =
                        m.Effects[Stat.TakeNoFireDamageOverTimeIfStoppedTakingFireDamageOverTimeRecently] != 0
                        && now < comp.LastStoppedTakingFireDotAt + RecentEvents.WindowSeconds;
                    var (dotNonChaos, dotChaos, dotChaosBypassesEs, dotAt, dotHealed, activeFireDot) =
                        StepCompanionDotsLocked(
                            player, activeCompanion, dotFrom, now, ref comp.PoisonChaosCarry,
                            ref comp.PoisonNonChaosCarry, fireDotImmune: fireDotImmune);
                    if (comp.TakingFireDotLastTick && !activeFireDot) comp.LastStoppedTakingFireDotAt = now;
                    comp.TakingFireDotLastTick = activeFireDot && !fireDotImmune;
                    if (dotHealed)
                        player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
                    if (dotNonChaos > 0)
                    {
                        ApplyCompanionDamageLocked(player, comp, dotNonChaos, dotAt ?? now, enqueueDeathPackets: true,
                            out _, out var dotRefresh, bypassEnergyShield: false, diverted: false, isHit: false);
                        if (dotRefresh is not null) (allyStatRefresh ??= []).UnionWith(dotRefresh);
                    }
                    if (dotChaos > 0 && !m.Dead && !comp.Closed)
                    {
                        ApplyCompanionDamageLocked(player, comp, dotChaos, dotAt ?? now, enqueueDeathPackets: true,
                            out _, out var chaosRefresh, bypassEnergyShield: dotChaosBypassesEs,
                            diverted: false, isHit: false);
                        if (chaosRefresh is not null) (allyStatRefresh ??= []).UnionWith(chaosRefresh);
                    }
                    if (m.Dead || comp.Closed) goto FlushAsync;
                }
            }
            // 2. Life regeneration, Loyal Bodyguard Recoup, Out-of-Combat Regen, Energy Shield recharge
            if (!nonCombat && !grace)
                ApplyCompanionWitheringStepLocked(player, comp, now);
            SyncCompanionSoulsLocked(player, comp, now);
            if (player.Companion is { } aegisHandle && aegisHandle.EntityId == comp.EntityId && aegisHandle.PhysicalAegis.Advance(now))
                PresentCompanionAegis(player, aegisHandle, now);
            int traumaBefore = comp.Trauma.Count;
            while (comp.Trauma.TryPeek(out double expires, out _) && expires <= now) comp.Trauma.Dequeue();
            if (traumaBefore != comp.Trauma.Count) PresentCompanionTrauma(player, comp, now);
            bool lifeChanged = StepCompanionFeastLocked(player, comp, now, nonCombat);
            lifeChanged |= StepCompanionResourcesLocked(player, comp, now, elapsed);
            if (lifeChanged)
                player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
            if (comp.ShieldPool.Current != comp.LastSentEs)
            {
                comp.LastSentEs = comp.ShieldPool.Current;
                player.Area.Life.Set(comp.EntityId, AreaLife.EnergyShieldPool, comp.ShieldPool.Current);
            }
            if (comp.ShieldPool.Recharging != comp.LastSentEsRecharging)
            {
                comp.LastSentEsRecharging = comp.ShieldPool.Recharging;
                int esRecovery = (int)Math.Clamp(Math.Floor(
                    EnergyShield.PredictionPerMinute(comp.ShieldPool.Maximum, stat => m.Effects[stat], comp.ShieldPool.Recharging)), 0, int.MaxValue);
                SetStats(player, comp.EntityId, [(Stat.EnergyShieldRecoveryPerMinute, esRecovery)]);
            }

            // 3. Non-curse aura sharing (scaled by Bestowed Knighthood) + Blasphemy curse auras
            if ((comp.SharedAuras.Length > 0 || comp.SmiteAura is not null || comp.VaalVitalityAura is not null)
                && player.Companion is { } ac && ac.EntityId == comp.EntityId)
                PublishCompanionAuras(player, comp, ac, now);
            // Field Medicine changes the equipment calculation (including attack timing), once per use or expiry.
            var flasks = player.Companion is { } handle && handle.EntityId == comp.EntityId
                ? handle.LinkedFlaskStats : null;
            if (!ReferenceEquals(comp.LinkedFlaskStats, flasks))
            {
                comp.LinkedFlaskStats = flasks;
                auraRefreshKey = comp.Mercenary.Key;
            }
            if (now - comp.LastAuraSync >= 0.25)
            {
                comp.LastAuraSync = now;
                if (SyncReceivedAurasLocked(player, comp)
                    || comp.Computed.WatchedWearer != MercenaryEquipment.Wearer.None
                        && ReadCompanionWearer(player, comp, now, comp.Computed.WatchedWearer) != comp.Computed.AppliedWearer
                    || comp.Computed.EventsChanged(comp.HitRecovery.Recent, now)
                    || comp.Computed.ChargeSnapshot is { } charges && charges != MonsterChargesOf(m)
                    || comp.Computed.Watched != MercenaryEquipment.Presence.None
                        && PresenceAtLocked(player, m.Walk.Position(now), now, comp.Computed.Watched) != comp.Computed.Applied)
                    auraRefreshKey = comp.Mercenary.Key;
            }
            if (!grace && !nonCombat && player.PlayerLife > 0)
            {
                PulseCompanionSpiderAspectLocked(player, comp, now);
                PulseCompanionPrideLocked(player, comp, now);
            }
            if (!grace && !nonCombat && comp.BlasphemyAuras.Count > 0 && now - comp.LastBlasphemySync >= 0.2)
            {
                comp.LastBlasphemySync = now;
                SyncCompanionBlasphemyAurasLocked(player, comp, now);
            }

            StepCompanionCycloneLocked(player, comp, now, grace || nonCombat || player.PlayerLife == 0);

            // 4. Tick companion-owned delayed strikes, traps, grounds, and totems/summons
            if (!grace && !nonCombat)
                launchedProjectile |= StepCompanionHazardsLocked(player, comp, now,
                    ref trapDetonations, ref removals, ref allyStatRefresh);

            // Keep NPC click coordinates synchronized with current walk position
            var here = m.Walk.Position(now);
            if (!grace && !nonCombat) StepCompanionArcticTrail(player, comp, here, now);
            lock (player.Npcs)
                if (player.Npcs.TryGetValue(comp.EntityId, out var npc) && (npc.X != here.X || npc.Y != here.Y))
                    player.Npcs[comp.EntityId] = npc with { X = here.X, Y = here.Y };

            bool channelActive = TickCompanionDivineIreLocked(player, comp, here, now,
                blocked: grace || nonCombat || player.PlayerLife == 0);
            if (comp.StaticStrike is { } activeStatic && now >= activeStatic.Until)
            {
                comp.StaticStrike = null;
                player.Area.Buffs.Clear(comp.EntityId, StaticStrikeBuffRow, comp.EntityId);
            }
            if (player.PlayerLife == 0 || grace) goto FlushAsync;
            if (CompanionRelicAlive(player, comp) && comp.HolyRelic is { } relic && Dist(relic.Walk.Position(now), here) > 8)
                relic.Walk.Order(here.X, here.Y, now);
            if (!nonCombat) PulseCompanionStaticStrikeLocked(player, comp, now);
            if (m.Dead || comp.Closed || channelActive) goto FlushAsync;

            // 5. Resolve pending skill contact
            if (comp.PendingAttack is { } pending)
            {
                if (pending.Generation != m.ActionGeneration || nonCombat)
                {
                    if (pending.Charge is not null)
                    {
                        m.Walk.ChargesThrough = false;
                        m.Walk.Order(here.X, here.Y, now);
                    }
                    comp.PendingAttack = null;
                }
                else
                {
                    if (pending.Charge is not null) SweepCompanionShieldChargeLocked(player, comp, pending, here, now);
                    if (m.Dead || comp.Closed || now < pending.ContactAt) goto FlushAsync;
                    comp.PendingAttack = null;
                    launchedProjectile |= CommitCompanionSkillLocked(player, comp, pending, now, ref spawns, ref removals, ref allyStatRefresh);
                }
            }

            if (comp.VaalIceShell.Hits > 0)
            {
                if (now < comp.VaalIceShell.Until) goto FlushAsync;
                ClearCompanionIceShell(player, comp);
            }
            if (m.Busy(now) || now < m.FlinchUntil) goto FlushAsync;
            double actionRate = MonsterActionFactor(m, now);
            if (actionRate <= 0) goto FlushAsync;

            var ownerAt = player.Walk.Position(now);

            // 6. Teleport to player if too far away
            if (Dist(here, ownerAt) > CompanionTeleportDistance)
            {
                var dest = NextToPlayer(player, LivingCollision.Size(m), comp.EntityId);
                m.Walk = player.NewMonsterWalk(comp.EntityId, dest.X, dest.Y, m.Walk.Speed, LivingCollision.Size(m), false);
                if (comp.ArcticTrailAt is not null) comp.ArcticTrailAt = dest;
                m.ActionGeneration++;
                m.LastTarget = null;
                comp.TargetId = null;
                comp.BlockedTargetSince = double.PositiveInfinity;
                comp.BlockedTargetsUntil.Clear();
                player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(comp.EntityId, m, dest, "mercenary teleports to player"));
                goto FlushAsync;
            }

            if (nonCombat)
            {
                FollowOwnerLocked(player, comp, here, ownerAt, now);
                goto FlushAsync;
            }

            if (TryStartCompanionSpectreLocked(player, comp, here, now, actionRate)) goto FlushAsync;

            // 7. Find nearest hostile target within aggro/owner leash range
            var target = FindCompanionTargetLocked(player, comp, here, ownerAt, now);
            if (target is not { } tgt)
            {
                FollowOwnerLocked(player, comp, here, ownerAt, now);
                goto FlushAsync;
            }

            // 8. Pick a ready skill from the mercenary's kit (buffs, warcries, curses/marks, totems, travel, specials, LRU 0-cd)
            double dist = Dist(here, tgt.At);
            var (chosen, travelLanding) = ChooseCompanionSkillLocked(player, comp, here, dist, tgt.Monster, tgt.At, now);
            if (chosen is null)
            {
                double desiredRange = DesiredCompanionRange(comp);
                // In reach but behind a wall: walk round it to a cell near the target rather than wait where it stands.
                if (!CompanionSeesLocked(player, here, tgt.At)) desiredRange = Math.Min(desiredRange, BlockedApproachRange);
                int targetSize = Math.Max(0, LivingCollision.Size(tgt.Monster));
                bool moved = ApproachCompanionTargetLocked(player, comp, here, tgt.At, desiredRange, targetSize, now);
                if (moved)
                {
                    comp.BlockedTargetSince = double.PositiveInfinity;
                    comp.BlockedTargetsUntil.Remove(tgt.Id);
                }
                else
                {
                    if (double.IsPositiveInfinity(comp.BlockedTargetSince))
                        comp.BlockedTargetSince = now;
                    else if (now - comp.BlockedTargetSince >= 1.0)
                    {
                        comp.BlockedTargetsUntil[tgt.Id] = now + BlockedTargetBackoffSeconds;
                        comp.TargetId = null;
                        comp.BlockedTargetSince = double.PositiveInfinity;
                    }
                }
                goto FlushAsync;
            }
            comp.BlockedTargetSince = double.PositiveInfinity;
            comp.BlockedTargetsUntil.Remove(tgt.Id);

            // 9. Start the skill action
            StartCompanionSkillLocked(player, comp, chosen, here, tgt.Id, tgt.Monster, tgt.At, travelLanding, now, actionRate);
        }

    FlushAsync:
        if (clearBuffsEntityId != 0)
            GameEvents.SyncCompanionBuffEffects(player, clearBuffsEntityId, EmptyCompanionStats);
        else if (syncBuffsEntityId != 0 && syncBuffsStats is not null)
            SyncCompanionBuffEffectsOutsideLock(player, syncBuffsEntityId, syncBuffsStats, syncBuffsExisting);
        if (spawns is { Count: > 0 } && !player.Closed && !player.LeavingArea)
        {
            foreach (var (objId, create, wake) in spawns)
            {
                await SendWorldCreate(player, objId, () => create, null, wake: false, awaitBirth: false);
                await SendWorldRecord(player, objId, wake, null);
            }
        }
        if (trapDetonations is { Count: > 0 } && !player.Closed && !player.LeavingArea)
        {
            foreach (var (trapId, packet, endAction) in trapDetonations)
                await SendWorldRecords(player, trapId, () => endAction ? [packet, InstanceProtocol.ActionEnded(trapId)] : [packet]);
        }
        if (removals is { Count: > 0 } && !player.Closed && !player.LeavingArea)
        {
            foreach (uint objId in removals)
                await SendWorldRemoval(player, objId, $"0x02bd remove mercenary object 0x{objId:x}");
        }
        if (launchedProjectile)
            ProjectilesFor(player).Advance();
        if (allyStatRefresh is { Count: > 0 })
            RefreshAllyBuffRecipientsOutsideLock(allyStatRefresh, player);
        if (auraRefreshKey is byte refreshKey && !player.Closed && !player.LeavingArea)
            await RefreshMercenaryAppearanceAndStats(player, refreshKey, equipmentChanged: false);
    }

    /// <summary>Returns whether a shrine buff ended: its stats are part of the Mercenary's computed stats, so the caller
    /// recomputes them.</summary>
    static bool ExpireCompanionSelfBuffsLocked(Player player, CompanionRuntime comp, double now)
    {
        if (comp.GuardPoolRemaining > 0 && now >= comp.GuardUntil)
        {
            comp.GuardPoolRemaining = 0;
            comp.GuardAbsorbPct = 0;
        }
        if (comp.ActiveSelfBuffs.Count == 0) return false;
        bool changed = false, shrine = false;
        for (int i = comp.ActiveSelfBuffs.Count - 1; i >= 0; i--)
        {
            var b = comp.ActiveSelfBuffs[i];
            if (now < b.Until) continue;
            comp.ActiveSelfBuffs.RemoveAt(i);
            if (b.BuffRow > 0)
                player.Area.Buffs.Clear(comp.EntityId, b.BuffRow, comp.EntityId, tag: b.Tag);
            changed = true;
            shrine |= IsShrineBuff(b);
        }
        if (changed) RebuildCompanionBuffStatsLocked(comp);
        return shrine;
    }

    // Shrine buffs take their own self-buff slot below zero; skill buffs key by GrantedEffects row.
    static int ShrineBuffKey(ushort buffRow) => -1 - buffRow;
    static bool IsShrineBuff(ActiveSelfBuff b) => b.Effect < 0;

    /// <summary>The stats the Mercenary receives from others: the players' auras, linked flasks and shared shrine buffs.
    /// They are part of its computed stats (<see cref="MercenaryEquipment.ComputeStats"/>), so its resistances, life and
    /// Defence panel include them, not only its hits.</summary>
    static Dictionary<uint, int>? ReceivedStats(CompanionRuntime comp)
    {
        Dictionary<uint, int>? sum = comp.AuraStats is { } auras ? new(auras) : null;
        if (comp.LinkedFlaskStats is { } flasks)
            foreach (var (k, v) in flasks)
                (sum ??= [])[k] = ActorScale.Saturate((long)sum.GetValueOrDefault(k) + v);
        foreach (var b in comp.ActiveSelfBuffs)
            if (IsShrineBuff(b))
                foreach (var (k, v) in b.Stats)
                    (sum ??= [])[k] = ActorScale.Saturate((long)sum.GetValueOrDefault(k) + v);
        return sum;
    }

    /// <summary>[ESTIMATE] How near (cells) the hired Mercenary must be to its owner to share a shrine buff: on screen. Wider
    /// than a party member's 20 cells from the shrine (ShrineManager.NearbyRadius), by choice.</summary>
    const double CompanionShrineShareRange = 60.0;

    /// <summary>A buff shrine its owner claims also goes to their hired Mercenary when it is near, like to a nearby party
    /// member: only buff shrines (a spell shrine acts around the player, and a lesser shrine is not shared), with the
    /// owner's final values (shrine buff effect and duration modifiers such as Syncretism included), for the same
    /// duration.</summary>
    async Task ShareShrineBuff(Player player, ushort buffRow, IReadOnlyList<(uint Key, int Value)> stats, double seconds)
    {
        if (seconds <= 0 || player.Closed || player.LeavingArea) return;
        if (!companions.TryGetValue(player, out var quickComp) || quickComp.Closed) return;
        byte mercKey;
        using (ProjectileMutation(player))
        {
            if (!companions.TryGetValue(player, out var comp) || comp.Closed || comp.Monster.Dead || comp.Monster.Life == 0)
                return;
            double now = AreaTime(player);
            if (Dist(comp.Monster.Walk.Position(now), player.Walk.Position(now)) > CompanionShrineShareRange)
                return;
            // Sharing the same shrine cannot stack a second copy on a temporary recruit.
            if (comp.Computed.Mods.ShrineBuffRows?.Contains(buffRow) == true) return;
            int key = ShrineBuffKey(buffRow);
            for (int i = comp.ActiveSelfBuffs.Count - 1; i >= 0; i--)
            {
                var old = comp.ActiveSelfBuffs[i];
                if (old.Effect != key) continue;
                comp.ActiveSelfBuffs.RemoveAt(i);
                player.Area.Buffs.Clear(comp.EntityId, old.BuffRow, comp.EntityId, tag: old.Tag);
            }
            var values = stats.GroupBy(s => s.Key).ToDictionary(g => g.Key, g => ActorScale.Saturate(g.Sum(s => (long)s.Value)));
            ushort tag = player.NextBuff++;
            comp.ActiveSelfBuffs.Add(new ActiveSelfBuff(key, buffRow, tag, values, now + seconds));
            RebuildCompanionBuffStatsLocked(comp);
            player.Area.Buffs.Set(comp.EntityId, global::BuffRows.Spec(buffRow, comp.EntityId, values, seconds, tag: tag));
            context.Log($"{player.Layout.Id}: mercenary 0x{comp.EntityId:x} shares shrine buff {buffRow} for {seconds:0.#} s");
            mercKey = comp.Mercenary.Key;
        }
        if (!player.Closed && !player.LeavingArea)
            await RefreshMercenaryAppearanceAndStats(player, mercKey, equipmentChanged: false);
    }

    /// <summary>Retail: a player's auras affect "you and nearby allies", and a hired Mercenary is an ally, so every
    /// non-curse aura of its owner and of the other players whose radius reaches it applies to it, at the caster's aura
    /// effect, with the caster's buff icon on it. The radius is each aura's own (its skill's, with area modifiers).
    /// Returns whether the stats changed: the caller then recomputes its stats (<see cref="RefreshMercenaryAppearanceAndStats"/>)
    /// outside the lock, so its combat, its regeneration and its Defence panel all include them.</summary>
    bool SyncReceivedAurasLocked(Player player, CompanionRuntime comp)
    {
        var values = global::Game.AllyAuraStats(player, comp.EntityId, comp.Monster, out List<(ushort Row, uint Source, ushort SkillId)> icons);
        var next = values.Where(p => p.Value != 0).ToDictionary(p => p.Key, p => p.Value);
        bool same = comp.AuraStats is { } old ? old.Count == next.Count && old.All(p => next.TryGetValue(p.Key, out int v) && v == p.Value)
            : next.Count == 0;
        foreach (var (row, source, _) in comp.AuraIcons)
            if (!icons.Any(i => i.Row == row && i.Source == source))
                player.Area.Buffs.Clear(comp.EntityId, row, source);
        foreach (var (row, source, skillId) in icons)
            if (!comp.AuraIcons.Contains((row, source, skillId)))
                player.Area.Buffs.Set(comp.EntityId, new(row, source, skillId));
        comp.AuraIcons = icons;
        if (same) return false;
        comp.AuraStats = next.Count == 0 ? null : next;
        context.Log($"{player.Layout.Id}: mercenary 0x{comp.EntityId:x} receives {icons.Count} aura(s) [{string.Join(", ", icons.Select(i => i.Row))}], "
            + $"{next.Count} stat(s)");
        return true;
    }

    static bool StepCompanionStolenModsLocked(Player player, CompanionRuntime comp, double now)
    {
        if (comp.Stolen.Step(now, dead: false, out var belt, out var jewel) is null) return false;
        void Sync(ushort row, StolenMods.Buff buff)
        {
            if (buff.Count > 0 && buff.Remaining > 0)
                player.Area.Buffs.Set(comp.EntityId, new(row, comp.EntityId,
                    U68: Buff.Seconds(buff.Remaining), Stacks: (ushort)Math.Min(ushort.MaxValue, buff.Count)));
            else
                player.Area.Buffs.Clear(comp.EntityId, row, comp.EntityId);
        }
        Sync(StolenMods.BuffRow, belt);
        Sync(StolenMods.InspiredLearningBuffRow, jewel);
        return true;
    }

    static void TryStealCompanionRareModsLocked(Player player, CompanionRuntime comp, SpawnedMonster target,
        MonsterModEffects effects, Random rng, double now)
    {
        if (target.Rarity != MonsterRarity.Rare || !target.Mods.Affixes.Any()) return;
        var catalog = ItemsFor(player).Mods;
        bool stole = false;
        if (effects[StolenMods.SourceStat] > 0)
        {
            comp.Stolen.Steal(target.Mods, catalog, now);
            stole = true;
        }
        int randomCount = effects[StolenMods.RandomSourceStat];
        int randomMs = effects[Stat.Gain1RandomRareMonsterModOnKillMs];
        if (randomMs == 20_000) randomCount = ActorScale.Saturate((long)randomCount + 1);
        else if (randomMs > 0 && comp.Stolen.StealRandom(target.Mods, catalog, 1, now, rng, randomMs / 1000d).Count > 0)
            stole = true;
        if (RandomRolls.Chance(effects[Stat.Gain1RareMonsterModsOnKillFor20SecondsPct], 100, rng))
            randomCount = ActorScale.Saturate((long)randomCount + 1);
        if (randomCount > 0 && comp.Stolen.StealRandom(target.Mods, catalog, randomCount, now, rng, 20).Count > 0)
            stole = true;
        if (stole && StepCompanionStolenModsLocked(player, comp, now))
            RebuildCompanionBuffStatsLocked(comp);
    }

    static void RebuildCompanionBuffStatsLocked(CompanionRuntime comp)
    {
        int souls = comp.Souls.SentStacks;
        int stolenCount = comp.Stolen.Count;
        if (comp.ActiveSelfBuffs.Count == 0 && souls == 0 && stolenCount == 0)
        {
            comp.Monster.BuffStats = null;
            return;
        }
        var sum = new Dictionary<uint, int>();
        if (souls > 0)
            sum[Stat.AttackAndCastSpeedPlusPct] = souls * 5;
        if (stolenCount > 0)
            foreach (var (k, v) in comp.Stolen.Stats())
                sum[k] = ActorScale.Saturate((long)sum.GetValueOrDefault(k) + v);
        foreach (var b in comp.ActiveSelfBuffs)
        {
            if (IsShrineBuff(b)) continue; // already in its computed stats (ReceivedStats)
            if (b.Effect == CompanionOnslaughtKey && comp.Computed.Mods.Effects[Stat.CurrentlyHasOnslaught] != 0) continue;
            foreach (var (k, v) in b.Stats)
                sum[k] = ActorScale.Saturate((long)sum.GetValueOrDefault(k) + v);
        }
        comp.Monster.BuffStats = sum;
    }

    static void SyncCompanionBlasphemyAurasLocked(Player player, CompanionRuntime comp, double now)
    {
        var here = comp.Monster.Walk.Position(now);
        var inRange = comp.BlasphemyInRangeScratch;
        foreach (var aura in comp.BlasphemyAuras)
        {
            if (!comp.BlasphemyRecipients.TryGetValue(aura.CanonicalName, out var previous))
                comp.BlasphemyRecipients[aura.CanonicalName] = previous = [];
            inRange.Clear();
            foreach (var (_, enemy) in player.Area.MonstersNear(here, aura.Radius + 4))
            {
                if (!MinionMayTarget(enemy)) continue;
                if (Dist(here, enemy.Walk.Position(now)) > aura.Radius) continue;
                inRange.Add(enemy);
                ScriptedAllyApplyCurseLocked(player, comp.EntityId, enemy, 0, aura.CanonicalName,
                    aura.Stats, now, comp.Computed.StatValues, aura: true);
            }
            if (previous.Count > 0)
            {
                foreach (var old in previous)
                    if (!inRange.Contains(old))
                        ScriptedAllyRemoveCurseLocked(player, comp.EntityId, old, aura.CanonicalName, now);
            }
            previous.Clear();
            foreach (var enemy in inRange) previous.Add(enemy);
        }
        inRange.Clear();
    }

    static void ClearCompanionBlasphemyAurasLocked(Player player, CompanionRuntime comp, double now)
    {
        if (comp.BlasphemyRecipients.Count == 0) return;
        foreach (var (curseName, recipients) in comp.BlasphemyRecipients)
            foreach (var enemy in recipients)
                ScriptedAllyRemoveCurseLocked(player, comp.EntityId, enemy, curseName, now);
        comp.BlasphemyRecipients.Clear();
    }

    bool StepCompanionHazardsLocked(Player player, CompanionRuntime comp, double now,
        ref List<(uint Id, byte[] Packet, bool EndAction)>? trapDetonations, ref List<uint>? removals, ref HashSet<Player>? allyStatRefresh)
    {
        var m = comp.Monster;
        bool launchedProjectile = false;

        for (int i = comp.RetiringTrapVisuals.Count - 1; i >= 0; i--)
        {
            if (now < comp.RetiringTrapVisuals[i].RemoveAt) continue;
            (removals ??= []).Add(comp.RetiringTrapVisuals[i].Id);
            comp.RetiringTrapVisuals.RemoveAt(i);
        }
        if (comp.Immolation is { } immolation && now >= immolation.Expires)
            ReleaseCompanionImmolationLocked(player, comp, immolation.FirstHit, immolation.Charges, now);

        StepCompanionBladefallLocked(player, comp, now);
        // 1. Delayed Strikes (e.g. Storm Call / Frost Bomb)
        HashSet<int>? strikingTogether = null;
        foreach (var strike in comp.ActiveStrikes)
            if (strike.StrikesTogether && now >= strike.StrikeAt)
                (strikingTogether ??= []).Add(strike.Effect);
        for (int i = comp.ActiveStrikes.Count - 1; i >= 0; i--)
        {
            var strike = comp.ActiveStrikes[i];
            if (strike.Pulse is { } pulse && now >= strike.NextPulseAt && now < strike.StrikeAt)
            {
                PulseCompanionStrikeLocked(player, strike, pulse, now);
                comp.ActiveStrikes[i] = strike with { NextPulseAt = strike.NextPulseAt + 0.5 };
            }
            if (now < strike.StrikeAt && (!strike.StrikesTogether || strikingTogether?.Contains(strike.Effect) != true)) continue;
            comp.ActiveStrikes.RemoveAt(i);
            if (strike.HasVisual && strike.MarkerId != 0)
                (removals ??= []).Add(strike.MarkerId);
            if (strike.ImpactArt is { } impact) PresentAreaImpact(player, impact, strike.At, strike.At, strike.Radius);
            if (SkillsFor(player).EffectId(strike.Effect) == "StormCallAltMercenary")
                PlaceCompanionBloodGroundLocked(player, comp, strike.Effect, strike.At, strike.Radius,
                    Stat.BaseSecondarySkillEffectDuration, SkillDurationModifiers.Kinds.Secondary, defaultArt: 10);
            ApplyCompanionAreaDamageLocked(player, comp, strike.Effect, strike.Attack, strike.At, strike.Radius, now,
                useOffHand: false, useOverrideBase: true);
        }

        StepCompanionSkitterbots(player, comp, now);

        // 2. Traps (e.g. Lightning Trap, Ice Trap, Bear Trap, Blade Trap)
        for (int i = comp.ActiveTraps.Count - 1; i >= 0; i--)
        {
            var trap = comp.ActiveTraps[i];
            bool expired = now >= trap.ExpiresAt;
            bool smokeMine = SkillsFor(player).EffectId(trap.Effect) == "SmokeMineMercenary";
            if (expired && !trap.ExpiresToTrigger)
            {
                comp.ActiveTraps.RemoveAt(i);
                if (trap.HasVisual) (removals ??= []).Add(trap.Id);
                continue;
            }
            if (now < trap.ArmedAt || trap.ExpiresToTrigger && !expired) continue;
            if (smokeMine)
            {
                comp.ActiveTraps.RemoveAt(i);
                var from = m.Walk.Position(now);
                if (trap.HasVisual)
                {
                    (trapDetonations ??= []).Add((trap.Id, InstanceProtocol.ActionStarted(trap.Id,
                        trap.At.X, trap.At.Y, from.X, from.Y, 0x4000, 0xffff, player.MonsterOrderFlags), true));
                    (removals ??= []).Add(trap.Id);
                }
                var own = GolemData.Skill(SkillsFor(player), trap.Effect, comp.SkillLevel).Stats;
                if (TryCompanionSmokeMineTeleport(player, m, from, trap.At, now))
                    player.Minions.OutputQueue.Add(PlayerMinions.Output.Teleport(comp.EntityId, m, trap.At, groundZ: 0));
                int move = own.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct);
                long mineDuration = own.GetValueOrDefault(Stat.AdditiveMineDurationModifiersApplyToBuffEffectDuration) != 0
                    ? (long)m.Effects[Stat.MineDurationPlusPct] + own.GetValueOrDefault(Stat.MineDurationPlusPct) : 0;
                double buffSeconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    m.Effects.Stats.GetValueOrDefault,
                    stat => stat == Stat.SkillEffectDurationPlusPct
                        ? ActorScale.Saturate(mineDuration + own.GetValueOrDefault(stat))
                        : own.GetValueOrDefault(stat),
                    SkillDurationModifiers.Kinds.Buff);
                if (move != 0 && buffSeconds > 0)
                    ExecuteCompanionSelfSkillLocked(player, comp, trap.Effect,
                        new(MonsterSkillShape.Self, SmokeMineSpeedRow, buffSeconds,
                            new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = move }), now, ref allyStatRefresh);
                double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration),
                    m.Effects.Stats.GetValueOrDefault, own.GetValueOrDefault, SkillDurationModifiers.Kinds.Secondary);
                if (seconds > 0)
                {
                    int radius = SkillArea.Radius(SmokeMineCloudRadius,
                        key => own.GetValueOrDefault(key) + m.Effects[key], spell: true);
                    int variation = own.GetValueOrDefault(Stat.GroundSmokeArtVariation);
                    AddSmokeMineCloudLocked(player, from, radius, now + seconds, variation);
                    if (trap.At != from) AddSmokeMineCloudLocked(player, trap.At, radius, now + seconds, variation);
                }
                continue;
            }

            SpawnedMonster? trigger = null;
            uint triggerId = 0;
            (int X, int Y) triggerAt = trap.At;
            foreach (var (eid, enemy) in player.Area.MonstersNear(trap.At, trap.TriggerRadius + 4))
            {
                if (!MinionMayTarget(enemy)) continue;
                var eat = enemy.Walk.Position(now);
                if (Dist(trap.At, eat) <= trap.TriggerRadius + Math.Max(0, LivingCollision.Size(enemy)))
                {
                    trigger = enemy;
                    triggerId = eid;
                    triggerAt = eat;
                    break;
                }
            }
            var skitter = (trigger is null || trap.Mine) && !trap.SkitterTriggered
                ? comp.Skitterbots.Values.FirstOrDefault(bot => CompanionFiringTotemAlive(player, bot)
                    && now >= bot.SummonReadyAt && Dist(bot.Walk.Position(now), trap.At) <= 8)
                : null;
            if (!expired && (trigger is null && skitter is null)) continue;
            if (skitter is not null)
            {
                skitter.SummonReadyAt = now + 3;
                if (trigger is null && NearestCompanionTargetLocked(player, trap.At, player.Walk.Position(now), now,
                    CompanionAggroRange, CompanionOwnerMaxRange) is { } sought)
                    (triggerId, trigger, triggerAt) = (sought.Id, sought.Monster, sought.At);
            }

            bool rearm = trap.Mine && skitter is not null && !trap.CannotRearm && now + .35 < trap.ExpiresAt;
            if (rearm) comp.ActiveTraps[i] = trap with { ArmedAt = now + .35, SkitterTriggered = true };
            else comp.ActiveTraps.RemoveAt(i);
            string? trapEffectId = SkillsFor(player).EffectId(trap.Effect);
            bool sustainedVisual = trapEffectId == "BladeTrapMercenary" || IsLightningSpireTrap(trapEffectId);
            if (trap.HasVisual)
            {
                (trapDetonations ??= []).Add((trap.Id, InstanceProtocol.ActionStarted(
                    trap.Id, trap.At.X, trap.At.Y, triggerAt.X, triggerAt.Y,
                    0x4000, 0xffff, player.MonsterOrderFlags,
                    targetObjectId: SkillCatalog.ActionTypeId(trap.Effect) == "TrapBeartrap" ? triggerId : null), !sustainedVisual && !rearm));
                if (!sustainedVisual && !rearm) (removals ??= []).Add(trap.Id);
            }

            var payload = trap.Payload;
            if (trapEffectId == "LightningWarpTrapsMercenary")
            {
                var destination = player.Layout.Near(triggerAt);
                if (trap.HasVisual && trap.At != destination)
                    (trapDetonations ??= []).Add((trap.Id, InstanceProtocol.Teleport(trap.Id, destination.X, destination.Y), false));
                var scaled = EvaluateForEffectLocked(player, comp, trap.Effect, payload, null, now,
                    useOffHand: false, useOverrideBase: true).Attack;
                double radius = scaled.AreaRadius > 0 ? scaled.AreaRadius : 16;
                ApplyCompanionAreaDamageLocked(player, comp, trap.Effect, payload, trap.At, radius, now,
                    useOffHand: false, useOverrideBase: true);
                if (destination != trap.At)
                    ApplyCompanionAreaDamageLocked(player, comp, trap.Effect, payload, destination, radius, now,
                        useOffHand: false, useOverrideBase: true);
                continue;
            }
            if (trapEffectId == "BladeTrapMercenary")
            {
                double displaySeconds = StartCompanionBladeTrapLocked(player, comp, trap, now);
                if (trap.HasVisual) comp.RetiringTrapVisuals.Add((trap.Id, now + Math.Max(.6, displaySeconds)));
                continue;
            }
            if (IsLightningSpireTrap(trapEffectId))
            {
                double displaySeconds = StartCompanionLightningSpireLocked(player, comp, trap, now);
                if (trap.HasVisual) comp.RetiringTrapVisuals.Add((trap.Id, now + .6 + Math.Max(0, displaySeconds)));
                continue;
            }
            if (trap.Effect == 5818 && NativeMonsterSkillStats(SkillsFor(player), trap.Effect, comp.Monster.Level) is { } vortex
                && CompanionProjectileSessionLocked(player, now) is { } vortexSession)
            {
                var own = CompanionSkillStats(comp, trap.Effect, vortex);
                vortexSession.PlaceVortexGround(trap.At, trap.Effect, own, CompanionLuminaryDamageMore(player, comp),
                    casterOverride: comp.Monster.Effects.Stats, companionTrap: true);
            }
            if (trap.Effect == 5179 && NativeMonsterSkillStats(SkillsFor(player), trap.Effect, comp.Monster.Level) is { } iceTrap
                && CompanionProjectileSessionLocked(player, now) is { } iceSession)
            {
                var own = CompanionSkillStats(comp, trap.Effect, iceTrap);
                var areaStats = NonPlayerSkillAreaStats(player, own, trap.Effect, comp.Monster.Effects.Stats);
                bool Current() => CompanionContactCurrent(player, iceSession, comp);
                ReleaseCompanionIceTrap(iceSession, trap.Id, trap.At, now, areaStats.GetValueOrDefault, Current, (at, radius, when) =>
                {
                    if (ApplyCompanionAreaDamageLocked(player, comp, trap.Effect, payload, at, radius, when,
                        useOffHand: false, useOverrideBase: true, lineOfSight: true))
                        iceSession.Enqueue(() => PublishMinionOutcomes(player));
                });
                continue;
            }
            if (trap.Effect == 2458 && payload.Projectile is null)
            {
                const string orbitingBall = "Metadata/Projectiles/BallLightningPlayer";
                if (SkillsFor(player).Projectile(orbitingBall) is { } asset)
                    payload = payload with { Projectile = new(orbitingBall, asset.Speed, false, 1) };
            }
            if (payload.Projectile is not null && triggerAt == trap.At) triggerAt.X++;
            if (payload.Projectile is { } trapProj)
            {
                launchedProjectile |= LaunchCompanionProjectileLocked(player, comp, trap.Effect, payload, trapProj,
                    trap.At, triggerAt, now, useOffHand: false, useOverrideBase: true);
            }
            else if (payload.AreaRadius > 0)
            {
                double radius = EvaluateForEffectLocked(player, comp, trap.Effect, payload, null, now,
                    useOffHand: false, useOverrideBase: true).Attack.AreaRadius;
                ApplyCompanionAreaDamageLocked(player, comp, trap.Effect, payload, trap.At, Math.Max(payload.AreaRadius, radius), now,
                    useOffHand: false, useOverrideBase: true);
            }
            else if (trigger is not null && Dist(trap.At, triggerAt) <= trap.TriggerRadius + LivingCollision.Size(trigger))
            {
                var off = EvaluateForEffectLocked(player, comp, trap.Effect, payload, trigger, now, useOffHand: false, useOverrideBase: true);
                CommitCompanionSingleHitLocked(player, comp, triggerId, trigger, off, now, isProjectile: false);
            }
        }

        // 3. Ground Effects (chilled ground, burning/caustic ground, Flame Wall)
        for (int i = comp.ActiveGrounds.Count - 1; i >= 0; i--)
        {
            var g = comp.ActiveGrounds[i];
            if (now >= g.ExpiresAt)
            {
                if (g.MarkerId != 0) (removals ??= []).Add(g.MarkerId);
                comp.ActiveGrounds.RemoveAt(i);
                continue;
            }
            if (now < g.NextTickAt) continue;
            g.NextTickAt = g.NextTickAt + g.Interval > now ? g.NextTickAt + g.Interval : now + g.Interval;
            if (!g.Attack.Damage.IsZero)
            {
                ApplyCompanionAreaDamageLocked(player, comp, g.Effect, g.Attack, g.At, g.Radius, now,
                    g.UseOffHand, useOverrideBase: true, damageScale: g.DamageScale);
            }
        }

        // 4. Totems & Summons (periodically attack nearby hostiles)
        for (int i = comp.ActiveSummons.Count - 1; i >= 0; i--)
        {
            var s = comp.ActiveSummons[i];
            if (now >= s.ExpiresAt || s.FiringTotem is { } retired && !CompanionFiringTotemAlive(player, retired))
            {
                comp.ActiveSummons.RemoveAt(i);
                if (s.FiringTotem is { } expired) comp.WeaponFighters.Remove(expired.ObjectId);
                if (s.FiringTotem is { } orb && (s.SourceEffect == 11830 || s.SourceEffect is 4616 or 4623))
                {
                    if (RetireCompanionSentinelLocked(player, orb.ObjectId, orb))
                    {
                        if (s.SourceEffect is 4616 or 4623)
                        {
                            if (CompanionMinimapIconIndex(orb.Variety) is int mi)
                                player.Minions.OutputQueue.Add(new(InstanceEntities.HideMinimapIcon(orb.ObjectId,
                                    (byte)mi), null,
                                    WorldId: orb.ObjectId));
                            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(orb.ObjectId), null,
                                WorldId: orb.ObjectId, RemovesObject: true));
                        }
                        else
                        {
                            (removals ??= []).Add(orb.ObjectId);
                        }
                    }
                }
                continue;
            }
            if (s.SourceEffect == 11830 && s.FiringTotem is { } seeking)
            {
                launchedProjectile |= StepCompanionSeekingVoid(player, comp, s, seeking, now);
                continue;
            }
            if (now < s.NextActAt || s.OwnerActivationRange > 0
                && Dist(s.At, comp.Monster.Walk.Position(now)) > s.OwnerActivationRange) continue;
            if (s.RaySourceId != 0)
            {
                PulseCompanionRayTotemLocked(player, comp, s, now);
                continue;
            }
            s.NextActAt = now + Math.Max(s.SourceEffect == 5504 ? .05 : .4, s.BodyAttack.Seconds);
            if (s.Formation is { } shot)
            {
                comp.ActiveSummons.RemoveAt(i);
                var body = shot.Body;
                if (body.Dead || body.Life == 0 || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(body.ObjectId), body)) continue;
                ushort sequence = body.NextSequence();
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(body.ObjectId, s.At.X, s.At.Y,
                    shot.Aim.X, shot.Aim.Y, s.BodyAttack.SkillId, sequence, player.MonsterOrderFlags),
                    null, body.ObjectId, body, WorldId: body.ObjectId));
                if (s.BodyAttack.Projectile is { } projectile)
                    launchedProjectile |= LaunchCompanionProjectileLocked(player, comp, s.SourceEffect, s.BodyAttack, projectile,
                        s.At, shot.Aim, now, false, sequence: sequence, emitter: body);
                body.ExpiresAt = Math.Min(body.ExpiresAt, now + Math.Max(.15, s.BodyAttack.Seconds));
                continue;
            }

            var tgt = NearestCompanionTargetLocked(player, s.At, player.Walk.Position(now), now, CompanionAggroRange, CompanionOwnerMaxRange, summon: s.BodyAttack);
            if (tgt is not { } enemy) continue;
            if (Dist(s.At, enemy.At) > Math.Max(45, s.BodyAttack.Range) + LivingCollision.Size(enemy.Monster)) continue;

            if (s.SourceEffect == 5504 && s.FiringTotem is { } wither)
            {
                PulseCompanionWitherTotemLocked(player, comp, wither, s.BodyAttack, enemy.At, now);
            }
            else if (s.FiringTotem is { } totem && s.BodyAttack.Projectile is { } totemShot)
            {
                ushort sequence = totem.NextSequence();
                if (LaunchCompanionProjectileLocked(player, comp, s.SourceEffect, s.BodyAttack, totemShot,
                    s.At, enemy.At, now, useOffHand: false, useOverrideBase: true, sequence: sequence, emitter: totem))
                {
                    launchedProjectile = true;
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(totem.ObjectId, s.At.X, s.At.Y,
                        enemy.At.X, enemy.At.Y, s.BodyAttack.SkillId, sequence, player.MonsterOrderFlags),
                        null, totem.ObjectId, totem, WorldId: totem.ObjectId));
                }
            }
            else if (s.BodyAttack.Projectile is { } proj)
                launchedProjectile |= LaunchCompanionProjectileLocked(player, comp, s.SourceEffect, s.BodyAttack, proj,
                    s.At, enemy.At, now, useOffHand: false, useOverrideBase: true);
            else if (s.BodyAttack.AreaRadius > 0)
            {
                double radius = EvaluateForEffectLocked(player, comp, s.SourceEffect, s.BodyAttack, null, now,
                    useOffHand: false, useOverrideBase: true).Attack.AreaRadius;
                ApplyCompanionAreaDamageLocked(player, comp, s.SourceEffect, s.BodyAttack,
                    s.BodyAttack.AreaAtSelf ? s.At : enemy.At, Math.Max(s.BodyAttack.AreaRadius, radius), now,
                    useOffHand: false, useOverrideBase: true);
            }
            else
            {
                var off = EvaluateForEffectLocked(player, comp, s.SourceEffect, s.BodyAttack, enemy.Monster, now, useOffHand: false, useOverrideBase: true);
                CommitCompanionSingleHitLocked(player, comp, enemy.Id, enemy.Monster, off, now, isProjectile: s.BodyAttack.Ranged);
            }
        }

        return launchedProjectile;
    }

    static bool StepCompanionResourcesLocked(Player player, CompanionRuntime comp, double now, double elapsed)
    {
        if (elapsed <= 0) return false;
        var m = comp.Monster;
        if (player.Companion is { } chargeOwner && chargeOwner.EntityId == comp.EntityId && ReferenceEquals(chargeOwner.Monster, m))
            comp.Charges.Step(player, chargeOwner, now - elapsed, now,
                comp.Cyclone is not null || comp.DivineIre is not null, comp.DivineIre is not null);
        var effects = m.Effects;
        int Get(uint stat) => effects[stat];
        int ceiling = global::Game.CompanionRecoveryCeilingPct(m);
        uint lifeCap = (uint)((long)m.MaxLife * ceiling / 100);
        uint shieldCap = (uint)((long)comp.ShieldPool.Maximum * ceiling / 100);
        int frostRegen = m.Effects[Stat.LifeRegenerationRatePerMinutePctWhenOnChilledGround];
        int shockMove = m.Effects[Stat.MovementVelocityPlusPctWhenOnShockedGround];
        const string movementSource = "mercenary_item_ground_movement";
        if (frostRegen != 0 || shockMove != 0)
        {
            var ground = MapEssences.EssenceGroundContactAt(player, m.Walk.Position(now), now);
            if ((ground & GroundContact.Chilled) == 0) frostRegen = 0;
            if ((ground & GroundContact.Shocked) == 0) shockMove = 0;
        }
        if (shockMove == 0) m.RemoveTemporaryStats(movementSource);
        else if (m.TemporaryStats.GetValueOrDefault(movementSource)?.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) != shockMove)
            m.SetTemporaryStats(movementSource, new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = shockMove });
        var regen = global::Game.CompanionRegenerationPerMinute(m, comp.ShieldPool.Maximum, now, frostRegen);
        double healing = regen.Life * elapsed / 60;

        // Only the part of this frame past the out-of-combat delay earns the bonus.
        double active = Math.Clamp(now - comp.LastDamagedAt - OutOfCombatDelaySeconds, 0, elapsed);
        double extra = active * m.MaxLife * OutOfCombatRegenPerSecondFraction;
        if (comp.Mercenary.IsPermanent && (m.Life < lifeCap || comp.ShieldPool.Current < shieldCap))
            extra += elapsed * global::Game.CompanionLifeRegeneration(player, m, now);
        if (Get(Stat.LifeRegenerationPerMinutePerNearbyCorpse) is > 0 and var regenPerCorpse)
            extra += elapsed * regenPerCorpse * NearbyCorpsewalkerCorpses(player, m.Walk.Position(now), now) / 60;
        double shieldRegen = regen.EnergyShield * elapsed / 60;
        if (extra > 0)
        {
            var bonus = PanelStats.FlatLifeRegeneration(Get, extra, 1);
            healing += bonus.Life;
            shieldRegen += bonus.EnergyShield;
        }
        double blocked = comp.HitRecovery.TakeBlockRegen(now);
        if (PanelStats.ZealotsOath(Get))
        {
            if (!PanelStats.LifeRegenerationBlocked(Get) && EnergyShield.ConversionAllowed(Get)) shieldRegen += blocked;
        }
        else if (!PanelStats.LifeRegenerationBlocked(Get)) healing += blocked;
        if (Get(Stat.LifeRecoveryFromRegenerationIsNotApplied) != 0) healing = 0;
        comp.ShieldPool.Advance(now - elapsed, now, Get, alive: true, shieldCap);
        if (comp.SoulrendLeech is { } leech)
        {
            double recovered = leech.TakeRecovery(now);
            if (m.Effects[Stat.CannotRecoverEnergyShield] == 0 && m.Effects[Stat.NoEnergyShieldRecovery] == 0)
                comp.ShieldPool.Gain(recovered * Math.Max(0, 1 + m.Effects[Stat.EnergyShieldRecoveryRatePlusPct] / 100d), shieldCap);
            if (comp.ShieldPool.Current >= shieldCap || comp.ShieldPool.Maximum == 0 || leech.Count == 0) comp.SoulrendLeech = null;
        }
        if (shieldRegen > 0) comp.ShieldPool.Gain(shieldRegen, shieldCap);

        // Consume the elapsed recovery even while capped or blocked. Leech survives Vaal Pact.
        double recoup = comp.Recoup.Take(now) + comp.HitRecovery.TakeRecoup(m, comp.ShieldPool, now);
        double leeched = comp.HitRecovery.Take(player, m, comp.ShieldPool, now);
        if (m.Life >= lifeCap || Get(Stat.CannotRecoverLife) != 0)
        {
            comp.RegenCarry = 0;
            return false;
        }
        healing = LifeRecovery.NonLeechBlocked(Get) ? 0 : healing + recoup;
        healing += leeched;
        if (!double.IsFinite(healing) || healing <= 0) return false;
        comp.RegenCarry += healing;
        // Subtracting the hit time from a leech expiry can leave a whole point a few ulps short.
        uint whole = (uint)Math.Min(lifeCap - m.Life, Math.Floor(comp.RegenCarry + 1e-9));
        if (whole == 0) return false;
        uint before = m.Life;
        m.Life += whole;
        comp.RegenCarry = m.Life == lifeCap ? 0 : Math.Max(0, comp.RegenCarry - whole);
        if (m.Life == m.MaxLife) comp.HitRecovery.PoolsChanged(m, comp.ShieldPool, now);
        return m.Life != before;
    }

    // ---- Movement, Targeting, Skill Selection & Rotation ----------------------------------------------------------------------

    static void FollowOwnerLocked(Player player, CompanionRuntime comp, (int X, int Y) here, (int X, int Y) ownerAt, double now)
    {
        if (Dist(here, ownerAt) <= CompanionFollowDistance) return;
        var dest = NextToPlayer(player, LivingCollision.Size(comp.Monster), comp.EntityId);
        MoveCompanionLocked(player, comp, here, dest, now);
    }

    /// <summary>Moves the companion toward <paramref name="targetAt"/> stopping within <paramref name="desiredRange"/>
    /// using the real pathfinder (<see cref="PlayerWalk.Approach"/>) so obstacles and body collisions never cause
    /// 30 Hz run-in-place move spam. Returns true if walking or a valid move was issued, false if blocked.</summary>
    static bool ApproachCompanionTargetLocked(Player player, CompanionRuntime comp, (int X, int Y) here,
        (int X, int Y) targetAt, double desiredRange, int targetSize, double now)
    {
        var m = comp.Monster;
        if (m.LastTarget is { } last && Math.Abs(last.X - targetAt.X) + Math.Abs(last.Y - targetAt.Y) < 3)
        {
            if (now < m.Walk.ArrivesAt) return true;
            if (now < m.NextChaseRetryAt) return false;
        }
        double at = player.Connection.LockstepClient ? LockstepOrderStart(player, now) : now;
        var saved = m.Walk.Save();
        var walk = m.Walk.Approach(targetAt.X, targetAt.Y, Math.Max(1, desiredRange - 1), at, targetSize);
        var dest = walk.Stop;
        if (dest == walk.Here)
        {
            m.Walk.Restore(saved);
            m.LastTarget = targetAt;
            m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
            return false;
        }
        if (player.Connection.LockstepClient && !LockstepTakesMove(walk.Here, dest))
        {
            // Stop cell is within 2 cells (client rejects lockstep Move < 3 cells): try stepping straight to targetAt
            // if reachable; otherwise back off instead of looping.
            m.Walk.Restore(saved);
            if (!LockstepTakesMove(walk.Here, targetAt))
            {
                m.LastTarget = targetAt;
                m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                return false;
            }
            var direct = m.Walk.Order(targetAt.X, targetAt.Y, at);
            dest = m.Walk.Destination;
            if (dest == direct || !LockstepTakesMove(direct, dest))
            {
                m.Walk.Restore(saved);
                m.LastTarget = targetAt;
                m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
                return false;
            }
            m.LastTarget = targetAt;
            m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
            player.Minions.OutputQueue.Add(new(
                InstanceProtocol.ActionStarted(comp.EntityId, direct.X, direct.Y, dest.X, dest.Y, 0x2909,
                    player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence(), player.MonsterOrderFlags),
                null, comp.EntityId, m, WorldId: comp.EntityId));
            return true;
        }
        // Re-issue Walk.Order to the exact reachable Approach stop cell so client and server walk identical endpoints.
        m.Walk.Restore(saved);
        var start = m.Walk.Order(dest.X, dest.Y, at);
        if (m.Walk.Destination == start || (player.Connection.LockstepClient && !LockstepTakesMove(start, m.Walk.Destination)))
        {
            m.Walk.Restore(saved);
            m.LastTarget = targetAt;
            m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
            return false;
        }
        var finalDest = m.Walk.Destination;
        m.LastTarget = targetAt;
        m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
        player.Minions.OutputQueue.Add(new(
            InstanceProtocol.ActionStarted(comp.EntityId, start.X, start.Y, finalDest.X, finalDest.Y, 0x2909,
                player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence(), player.MonsterOrderFlags),
            null, comp.EntityId, m, WorldId: comp.EntityId));
        return true;
    }

    static bool MoveCompanionLocked(Player player, CompanionRuntime comp, (int X, int Y) here, (int X, int Y) to, double now)
    {
        var m = comp.Monster;
        if (m.LastTarget is { } last && Math.Abs(last.X - to.X) + Math.Abs(last.Y - to.Y) < 3)
        {
            if (now < m.Walk.ArrivesAt) return true;
            if (now < m.NextChaseRetryAt) return false;
        }
        double at = player.Connection.LockstepClient ? LockstepOrderStart(player, now) : now;
        var saved = m.Walk.Save();
        var start = m.Walk.Order(to.X, to.Y, at);
        var dest = m.Walk.Destination;
        if (dest == start || (player.Connection.LockstepClient && !LockstepTakesMove(start, dest)))
        {
            m.Walk.Restore(saved);
            m.LastTarget = to;
            m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
            return false;
        }
        m.LastTarget = to;
        m.NextChaseRetryAt = now + MonsterAiCadence.RetrySeconds;
        player.Minions.OutputQueue.Add(new(
            InstanceProtocol.ActionStarted(comp.EntityId, start.X, start.Y, dest.X, dest.Y, 0x2909,
                player.Connection.LockstepClient ? m.NextSequence() : player.NextActionSequence(), player.MonsterOrderFlags),
            null, comp.EntityId, m, WorldId: comp.EntityId));
        return true;
    }

    const double BlockedTargetBackoffSeconds = 4.0;

    /// <summary>[ESTIMATE] How near (cells) a Mercenary walks to a target it cannot see, to get a clear line to it.</summary>
    const double BlockedApproachRange = 10.0;

    /// <summary>Whether nothing that blocks sight (a wall, not a low obstacle) stands between the two cells.</summary>
    static bool CompanionSeesLocked(Player player, (int X, int Y) from, (int X, int Y) to) =>
        player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(from, to, sight, 1);

    static bool CompanionCanReach(CompanionRuntime comp, SpawnedMonster enemy, double now) =>
        MonsterFlight.IsMeleeReachable(enemy) || comp.Kit.Any(k => k.TriggerThreshold <= 0
            && !k.Attack.Damage.IsZero && comp.Cooldowns.GetValueOrDefault(k.Effect) <= now
            && MonsterAttackCanReach(enemy, k.Attack));

    /// <summary>Retail: an allied Mercenary is an aggressive ally. Its MonsterVarieties row gives MinAgroRange 105 and
    /// MaxAgroRange 200 (a Raised Zombie: 45 and 45), so it notices an enemy within 105 cells of itself and keeps chasing
    /// the one it fights until that enemy is 200 cells away (<see cref="Game.MonsterNoticeRange"/>,
    /// <see cref="Game.MonsterLeashRange"/>), instead of switching to whatever is nearest. Neither may lead it past the
    /// distance at which it teleports back to its owner.</summary>
    static (uint Id, SpawnedMonster Monster, (int X, int Y) At)? FindCompanionTargetLocked(
        Player player, CompanionRuntime comp, (int X, int Y) here, (int X, int Y) ownerAt, double now)
    {
        var m = comp.Monster;
        if (global::Game.MercenaryCryTaunter(m, now) is { } taunter && MinionMayTarget(taunter)
            && taunter.CanFight(player) && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(taunter.ObjectId), taunter))
        {
            comp.TargetId = taunter.ObjectId;
            return (taunter.ObjectId, taunter, taunter.Walk.Position(now));
        }
        int notice = global::Game.MonsterNoticeRange(m), leash = global::Game.MonsterLeashRange(m);
        PruneBlockedTargets(comp.BlockedTargetsUntil, now);
        if (comp.TargetId is uint held
            && (!comp.BlockedTargetsUntil.TryGetValue(held, out double blockedUntil) || now >= blockedUntil)
            && player.Area.Monsters.TryGetValue(held, out var current) && MinionMayTarget(current) && CompanionCanReach(comp, current, now))
        {
            var at = current.Walk.Position(now);
            // An enemy behind a wall is not kept, so one beside it takes over.
            if (Dist(here, at) <= leash && Dist(ownerAt, at) <= CompanionTeleportDistance
                && CompanionSeesLocked(player, here, at))
                return (held, current, at);
        }
        var best = NearestCompanionTargetLocked(player, here, ownerAt, now, notice, CompanionTeleportDistance, comp);
        comp.TargetId = best?.Id;
        return best;
    }

    static void PruneBlockedTargets(Dictionary<uint, double> blockedUntil, double now)
    {
        if (blockedUntil.Count == 0) return;
        List<uint>? expired = null;
        foreach (var (id, until) in blockedUntil)
            if (now >= until) (expired ??= []).Add(id);
        if (expired is not null)
            foreach (uint id in expired) blockedUntil.Remove(id);
    }

    // The nearest enemy within `reach` of `here` and `ownerReach` of the owner (the Mercenary's summons use the shorter ones).
    // Skips recently blocked/walled targets and prefers line-of-sight enemies over enemies behind walls.
    static (uint Id, SpawnedMonster Monster, (int X, int Y) At)? NearestCompanionTargetLocked(
        Player player, (int X, int Y) here, (int X, int Y) ownerAt, double now, double reach, double ownerReach,
        CompanionRuntime? comp = null, MonsterAttack? summon = null)
    {
        (uint Id, SpawnedMonster Monster, (int X, int Y) At)? bestClear = null;
        double bestClearDist = double.MaxValue;
        (uint Id, SpawnedMonster Monster, (int X, int Y) At)? bestOccluded = null;
        double bestOccludedDist = double.MaxValue;
        foreach (var (id, enemy) in player.Area.MonstersNear(here, reach, now))
        {
            if (!MinionMayTarget(enemy)) continue;
            if (comp is not null && (comp.BlockedTargetsUntil.TryGetValue(id, out double until) && now < until
                || !CompanionCanReach(comp, enemy, now))) continue;
            if (summon is not null && !MonsterAttackCanReach(enemy, summon)) continue;
            var at = enemy.Walk.Position(now);
            double d = Dist(here, at);
            if (d > reach || (bestClear is not null && d >= bestClearDist) || Dist(ownerAt, at) > ownerReach) continue;
            bool clear = CompanionSeesLocked(player, here, at);
            if (clear)
            {
                if (d < bestClearDist) { bestClearDist = d; bestClear = (id, enemy, at); }
            }
            else if (bestClear is null && d < bestOccludedDist)
            {
                bestOccludedDist = d;
                bestOccluded = (id, enemy, at);
            }
        }
        return bestClear ?? bestOccluded;
    }

    /// <summary>Retail 3.29 builds give their set-up skills (curses, marks, warcries, Frost Bomb, Ensnaring Arrow) a
    /// cooldown in GrantedEffectsPerLevel and their damage skills none, so the no-cooldown skills are the attack pool.
    /// This is one of those, not the melee fallback.</summary>
    static bool IsAttackPoolSkill(MonsterKitSkill k) =>
        k.TriggerThreshold <= 0 && k.Attack.Use is null && k.Attack.Summon is null && k.CooldownSeconds <= 0
        && k.Effect != MercenaryTables.MeleeFallbackEffect && k.Effect != 8910;

    /// <summary>The attack pool skill dealing the most average damage per second of use time: its main attack.</summary>
    static MonsterKitSkill? PrimaryCompanionAttack(CompanionRuntime comp) =>
        comp.Kit.Where(IsAttackPoolSkill).MaxBy(k => k.Attack.Damage.AverageTotal / Math.Max(0.2, k.Attack.Seconds));

    /// <summary>Preferred engagement distance: its main attack's reach, so a melee Mercenary closes in and a ranged one
    /// keeps its distance. Without an attack pool, the longest build skill's reach (a fallback swing never decides).</summary>
    static double DesiredCompanionRange(CompanionRuntime comp)
    {
        if (PrimaryCompanionAttack(comp) is { } primary)
            return Math.Min(Math.Max(primary.Attack.Range, 5), CompanionAggroRange - 5);
        double bestNonFallback = 0;
        double anyFallback = 0;
        foreach (var k in comp.Kit)
        {
            if (k.TriggerThreshold > 0 || k.Attack.Use is not null || k.Effect == 8910) continue;
            if (k.Effect == MercenaryTables.MeleeFallbackEffect)
            {
                anyFallback = Math.Max(anyFallback, k.Attack.Range);
                continue;
            }
            if (k.Attack.Range > bestNonFallback) bestNonFallback = k.Attack.Range;
        }
        double chosen = bestNonFallback > 0 ? bestNonFallback : (anyFallback > 0 ? anyFallback : 10);
        return Math.Min(chosen, CompanionAggroRange - 5);
    }

    static bool HasActiveSelfBuff(CompanionRuntime comp, int effect, double now)
    {
        for (int i = 0; i < comp.ActiveSelfBuffs.Count; i++)
            if (comp.ActiveSelfBuffs[i].Effect == effect && now < comp.ActiveSelfBuffs[i].Until - 0.5)
                return true;
        return false;
    }

    static bool TargetAlreadyCursedBy(CompanionRuntime comp, SpawnedMonster target, string canonicalName, double now)
    {
        if (!target.HasCurses) return false;
        return target.Curses.All.TryGetValue((comp.EntityId, canonicalName), out var c) && now < c.Until - 0.5;
    }

    static (int X, int Y)? CompanionTravelLanding(Player player, SpawnedMonster m, (int X, int Y) from, (int X, int Y) targetAt)
    {
        int size = Math.Max(0, LivingCollision.Size(m));
        double dx = from.X - targetAt.X, dy = from.Y - targetAt.Y, d = Math.Sqrt(dx * dx + dy * dy);
        if (d < 1) return null;
        for (double back = 4; back >= 1; back--)
        {
            int x = targetAt.X + (int)Math.Round(dx / d * back);
            int y = targetAt.Y + (int)Math.Round(dy / d * back);
            if (!player.Layout.WalkableFor(x, y, size) || player.Barrier.Contains((x, y))) continue;
            if (!CompanionSeesLocked(player, from, (x, y))) continue;
            bool blocked = false;
            foreach (var cell in ClientPathfinder.Line(from, (x, y)))
                if (player.Barrier.Contains(cell)) { blocked = true; break; }
            if (!blocked) return (x, y);
        }
        return null;
    }

    const int CompanionDivineRetribution = 12478;

    static void OpenCompanionRetributionLocked(Player player, CompanionRuntime comp, double now)
    {
        if (!comp.Kit.Any(skill => skill.Effect == CompanionDivineRetribution)
            || NativeMonsterSkillStats(SkillsFor(player), CompanionDivineRetribution, comp.Monster.Level) is not { } native)
            return;
        var stats = CompanionSkillStats(comp, CompanionDivineRetribution, native);
        comp.DivineRetributionUntil = now + RetaliationWindowSeconds(stats, comp.Monster.Effects.Stats);
    }

    static (MonsterKitSkill? Skill, (int X, int Y)? TravelLanding) ChooseCompanionSkillLocked(
        Player player, CompanionRuntime comp, (int X, int Y) here, double distance,
        SpawnedMonster target, (int X, int Y) targetAt, double now)
    {
        var catalog = SkillsFor(player);
        int targetSize = Math.Max(0, LivingCollision.Size(target));
        bool IsReady(MonsterKitSkill s) => s.Effect is not (CompanionTempestShield or 4029)
            && (s.Effect != CompanionDivineRetribution || now < comp.DivineRetributionUntil)
            && (s.Effect != 9792 || !comp.HolyRelicSpawning && !CompanionRelicAlive(player, comp))
            && (s.Effect is not (1993 or 3290 or 3300) || (s.Effect == 1993 ? now >= comp.VaalVitalityEnds : now >= comp.OfferingUntil && FindCompanionOfferingCorpse(player, here, now, 35) is not null))
            && (!comp.Cooldowns.TryGetValue(s.Effect, out double readyAt) || now >= readyAt);

        if (BastionProtectionTargets(player, comp, here, now).Any())
            foreach (var skill in comp.Kit)
                if (IsBastionProtection(skill.Effect) && IsReady(skill))
                    return (skill, null);
        foreach (var ward in comp.Kit)
            if (ward.Effect == 2843 && IsReady(ward) && !HasActiveSelfBuff(comp, ward.Effect, now))
                return (ward, null);
        if (!comp.HolyRelicSpawning && !CompanionRelicAlive(player, comp))
            foreach (var relic in comp.Kit)
                if (relic.Effect == 9792 && IsReady(relic)) return (relic, null);
        // A skill aimed at the target needs a clear line to it: in reach behind a wall, a projectile hit the wall and a
        // strike swung at it. Without one it closes in instead (the tick's approach), or the blocked-target backoff moves
        // it on to an enemy it can see.
        bool sightClear = CompanionSeesLocked(player, here, targetAt);

        // 1. Self-buffs / Ally target buffs (Prismplate, Impenetrable Bastion, etc.) / Warcries / Guards when in combat
        var ownerAt = player.Walk.Position(now);
        double ownerDist = Dist(here, ownerAt);
        foreach (var skill in comp.Kit)
        {
            if (IsBastionProtection(skill.Effect) || skill.TriggerThreshold > 0 || skill.Effect == 982
                || skill.Attack.Use is not { Shape: MonsterSkillShape.Self }) continue;
            if (!IsReady(skill)) continue;
            if (MercenaryTables.AllyBuffOf(catalog.EffectId(skill.Effect)) is { } allySpec)
            {
                if (allySpec.IsGuardAlly)
                {
                    if (SelectMercenaryGuardRecipient(player, comp.EntityId, here, skill.Attack.Range, now) is null) continue;
                    if (distance > Math.Max(65, skill.Attack.Range)) continue;
                    return (skill, null);
                }
                else if (HasActiveAllyBuff(comp, skill.Effect, now)) continue;
                double allyReach = allySpec.Radius > 0 ? Math.Max(allySpec.Radius, 45) : 65;
                if (ownerDist > allyReach || distance > Math.Max(65, skill.Attack.Range)) continue;
                return (skill, null);
            }
            if (HasActiveSelfBuff(comp, skill.Effect, now) || comp.BladefallSource?.Skill.Effect == skill.Effect) continue;
            if (skill.Effect == 11475 && !CompanionCanCallSteel(player, comp.Monster, here, now)) continue;
            if (distance > Math.Max(45, skill.Attack.Range)) continue;
            return (skill, null);
        }

        // 2. Hexes & Marks when off cooldown and target doesn't already have this curse from this companion
        foreach (var skill in comp.Kit)
        {
            if (skill.TriggerThreshold > 0 || skill.Attack.Use is not { Shape: MonsterSkillShape.Curse }) continue;
            if (!IsReady(skill) || !sightClear || distance > skill.Attack.Range + targetSize) continue;
            string? canonical = MercenaryTables.CanonicalCurseName(catalog.EffectId(skill.Effect));
            if (canonical is not null && TargetAlreadyCursedBy(comp, target, canonical, now)) continue;
            return (skill, null);
        }

        // 3. Totems / Summons when below active limit
        foreach (var skill in comp.Kit)
        {
            if (skill.TriggerThreshold > 0 || skill.Effect == 982 || skill.Attack.Summon is not { } sum) continue;
            if (skill.Effect == 11829 && (comp.BindingRelicsSpawning || comp.BindingRelics.Any(relic => BindingRelicAlive(player, relic)))) continue;
            // Summons can also hit the selected enemy directly (Absolution, Holy Strike).
            if (!sightClear || !IsReady(skill) || distance > Math.Max(45, skill.Attack.Range) + targetSize) continue;
            comp.SupportStatsByEffect.TryGetValue(skill.Effect, out var supp);
            int limit = Math.Max(1, sum.Limit) + Math.Max(0,
                comp.Computed.StatValues.GetValueOrDefault(Stat.BaseNumberOfTotemsAllowed)
                + (supp?.GetValueOrDefault(Stat.BaseNumberOfTotemsAllowed) ?? 0));
            int activeCount = catalog.EffectId(skill.Effect) == "DecoyTotemMercenary"
                ? player.Totems.All.Count(t => ReferenceEquals(t.MercenaryOwner, comp.Monster) && t.Alive(now))
                : comp.ActiveSummons.Count(a => a.SourceEffect == skill.Effect);
            if (skill.Effect == 5160 && (comp.FormationSpawning || comp.ActiveSummons.Any(s => s.SourceEffect == skill.Effect))) continue;
            if (activeCount < limit)
                return (skill, null);
        }

        // 4. Offensive skills in range: cooldown set-up skills (MercenaryBuilds Skills1 first, then Skills2 and Skills3, least
        // recently used among equals) and the no-cooldown attack pool, led by its main attack. Never let the melee
        // fallback beat build skills.
        MonsterKitSkill? bestSpecial = null;
        (int Tier, double Used) bestSpecialRank = (int.MaxValue, double.MaxValue);
        MonsterKitSkill? bestPlain = null;
        var attackPool = new List<MonsterKitSkill>();
        MonsterKitSkill? fallbackMelee = null;
        bool hasRangedOffensiveInReach = false;

        // When standing within the lockstep < 3-cell minimum Move threshold, allow a small 2-cell reach grace so a
        // melee companion standing right next to its target never stalls unable to step closer or swing.
        double lockstepGrace = player.Connection.LockstepClient && now >= comp.Monster.Walk.ArrivesAt
            && !LockstepTakesMove(here, targetAt) ? 2.0 : 0.0;

        foreach (var skill in comp.Kit)
        {
            if (skill.TriggerThreshold > 0 || skill.Attack.Use is not null || skill.Attack.Summon is not null
                || skill.Effect is 982 or 8910) continue;
            if (!IsReady(skill) || !MonsterAttackCanReach(target, skill.Attack)) continue;
            if (!sightClear && !skill.Attack.AreaAtSelf) continue;
            double reach = skill.Effect == 2529 ? Math.Max(skill.Attack.Range, 32) : skill.Attack.Range;
            if (distance > reach + targetSize + lockstepGrace) continue;
            if (skill.MinRange > 0 && distance < skill.MinRange) continue;

            if (skill.Effect == MercenaryTables.MeleeFallbackEffect)
            {
                fallbackMelee ??= skill;
                continue;
            }
            if (skill.Attack.Ranged || skill.Attack.Projectile is not null)
                hasRangedOffensiveInReach = true;

            if (skill.CooldownSeconds > 0)
            {
                var rank = (MercenaryTables.SkillTier(comp.Build, skill.Effect),
                    comp.LastUsedAt.GetValueOrDefault(skill.Effect, double.NegativeInfinity));
                if (bestSpecial is null || rank.CompareTo(bestSpecialRank) < 0)
                {
                    bestSpecial = skill;
                    bestSpecialRank = rank;
                }
            }
            else
                attackPool.Add(skill);
        }

        // The attack pool takes turns: the skill in reach used least recently goes next, so a build with two damage skills
        // uses both alike rather than its strongest two swings in three (it read as a basic attack on repeat). The main
        // attack (most damage per second) still decides whether it closes in.
        if (attackPool.Count > 0)
        {
            var primary = PrimaryCompanionAttack(comp);
            bool primaryInReach = primary is not null && attackPool.Any(s => s.Effect == primary.Effect);
            // Out of reach of its main attack it closes in (or uses a special or travel skill), except on a secondary turn and
            // once its walk has ended without reaching or is backing off from a blocked chase.
            bool closeIn = primary is not null && !primaryInReach && IsReady(primary) && distance > primary.Attack.Range + targetSize
                && comp.AttackPoolActions % 3 != 2
                && !(comp.Monster.LastTarget is not null && now >= comp.Monster.Walk.ArrivesAt)
                && now >= comp.Monster.NextChaseRetryAt;
            if (closeIn) fallbackMelee = null;
            bestPlain = closeIn ? null
                : attackPool.MinBy(s => comp.LastUsedAt.GetValueOrDefault(s.Effect, double.NegativeInfinity));
        }

        // 5. Travel / Gap-closer (Leap Slam, Shield Charge, Flicker Strike, Flame Dash, Frostblink) when target is at mid/far range
        if (!hasRangedOffensiveInReach || bestPlain is null)
        {
            foreach (var skill in comp.Kit)
            {
                if (skill.TriggerThreshold > 0 || skill.Attack.Use is not { Shape: MonsterSkillShape.Travel } use) continue;
                if (!IsReady(skill) || !MonsterAttackCanReach(target, skill.Attack)) continue;
                double minR = Math.Max(skill.MinRange, Math.Max(use.MinRange, 10));
                if (distance < minR || distance > skill.Attack.Range + targetSize) continue;
                if (CompanionTravelLanding(player, comp.Monster, here, targetAt) is { } landing)
                    return (skill, landing);
            }
        }

        // A cooldown skill in reach goes as soon as it is ready: its cooldown already spaces it out, and holding it back a
        // turn after another one kept the Mercenary on its plain attacks.
        if (bestSpecial is not null)
            return (bestSpecial, null);
        if (bestPlain is not null)
        {
            comp.AttackPoolActions++;
            return (bestPlain, null);
        }
        if (fallbackMelee is not null)
            return (fallbackMelee, null);

        return (null, null);
    }

    // ---- Skill Execution: Start & Contact -------------------------------------------------------------------------------------

    void StartCompanionSkillLocked(Player player, CompanionRuntime comp, MonsterKitSkill skill,
        (int X, int Y) here, uint targetId, SpawnedMonster target, (int X, int Y) targetAt,
        (int X, int Y)? travelLanding, double now, double actionRate)
    {
        var m = comp.Monster;
        CompanionSkillVoiceLocked(player, comp, now);
        bool useOffHand = comp.Computed.Weapons.IsDualWielding && !skill.Attack.Spell && comp.NextOffHand;
        if (comp.Computed.Weapons.IsDualWielding && !skill.Attack.Spell)
            comp.NextOffHand = !comp.NextOffHand;

        if (SkillPoisonStats.ActiveSkillId(skill.Effect) == "wild_strike") comp.StrikeElement = RollWildStrikeElement(player, comp);

        // Evaluate live scaled attack timing (including self-buffs and supports)
        var baseEntry = comp.BaseKit.FirstOrDefault(k => k.Effect == skill.Effect) ?? skill;
        comp.SupportStatsByEffect.TryGetValue(skill.Effect, out var supp);
        var offence = EvaluateCompanionOffence(player, m.Variety!, comp.Mercenary, comp.SkillLevel, comp.Computed, baseEntry, supp,
            m.BuffStats, default, target, now, useOffHand, comp.StrikeElement, comp.ShieldPool.Current > 0, m, avatar: comp.Avatar.Read(now).Active);
        var attack = offence.Attack with { SkillId = skill.Attack.SkillId };

        Player? guardRecipient = null;
        if (skill.Effect == SteelskinAllyEffect)
        {
            guardRecipient = SelectMercenaryGuardRecipient(player, comp.EntityId, here, attack.Range, now);
            if (guardRecipient is null)
            {
                comp.Cooldowns[skill.Effect] = now + .5;
                return;
            }
        }

        int selfFire = m.Effects[Stat.SelfFireDamageOnSkillUse];
        if (selfFire > 0 && !InGracePeriod(player) && player.Companion is { } selfComp && selfComp.EntityId == comp.EntityId)
        {
            int taken = global::Game.CompanionResolveSelfFireHitLocked(player, selfComp, selfFire, now, out _);
            if (taken > 0) ApplyCompanionDamageLocked(player, comp, taken, now, isHit: true, selfDamage: true);
            if (m.Dead || m.Life == 0 || comp.Closed) return;
        }

        int sacrificePct = m.Effects[Stat.SacrificePctLifeOnSpellSkill];
        if (attack.Spell && sacrificePct > 0 && m.Life > 1)
        {
            m.Life -= (uint)Math.Min(m.Life - 1, (long)m.Life * sacrificePct / 100);
            player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
        }

        double duration = Math.Max(0.15, attack.Seconds / Math.Max(0.2, actionRate));
        int gen = ++m.ActionGeneration;
        m.BusyUntil = now + duration;
        m.LastTarget = null;
        // A skill use is one event, even if it misses or releases multiple projectiles.
        var recent = comp.HitRecovery.Recent;
        var catalog = SkillsFor(player);
        if (catalog.HasType(skill.Effect, "Fire")) recent.Record(StatConditions.UsedFireSkill, now);
        if (catalog.HasType(skill.Effect, "Cold")) recent.Record(StatConditions.UsedColdSkill, now);
        if (catalog.IsWarcry(skill.Effect)) recent.RecordAmount(StatConditions.UsedWarcry, now);
        if (catalog.IsVaal(skill.Effect)) recent.Record(StatConditions.UsedVaalSkill, now);
        if (catalog.IsMovement(skill.Effect))
        {
            recent.Record(StatConditions.UsedMovementSkill, now);
            string? effectId = catalog.EffectId(skill.Effect);
            if (effectId == "DashMercenary" || IsDashEffect(effectId)) recent.Record(StatConditions.UsedDash, now);
        }
        comp.LastUsedAt[skill.Effect] = now;
        comp.Charges.SkillStarted(player, comp.EntityId, m, skill.Effect, attack,
            m.Effects[Stat.GainPowerChargeOnCurseCastPct] != 0
                && MercenaryTables.CanonicalCurseName(SkillsFor(player).EffectId(skill.Effect)) is not null,
            offence.SkillStats, now);
        if (skill.Effect == CompanionDivineRetribution) comp.DivineRetributionUntil = 0;
        if (comp.ShieldPool.Current < comp.ShieldPool.Maximum
            && RandomRolls.Chance(m.Effects[Stat.EnergyShieldRechargesOnSkillUseChancePct], 100, AreaRng(player)))
            comp.ShieldPool.StartRecharge(now, stat => m.Effects[stat]);

        if (skill.CooldownSeconds > 0)
            comp.Cooldowns[skill.Effect] = now + skill.CooldownSeconds;

        double travelDelay = 0;
        var aim = skill.Effect is 3290 or 3300 ? here : targetAt;
        uint? actionTargetId = targetId;
        uint protectionTarget = 0;
        if (IsBastionProtection(skill.Effect))
        {
            var ally = BastionProtectionTargets(player, comp, here, now).FirstOrDefault();
            protectionTarget = ally.Id;
            actionTargetId = protectionTarget == 0 ? null : protectionTarget;
            aim = protectionTarget == 0 ? here : ally.At;
            m.Walk.Order(here.X, here.Y, now);
        }
        else if (skill.Effect == 2529)
        {
            actionTargetId = null;
            aim = MonsterSkills.CycloneDestination(player, m, here, targetAt) ?? here;
        }
        else if (skill.Effect == 2843 || attack.Use is { Shape: MonsterSkillShape.Self })
        {
            if (MercenaryTables.AllyBuffOf(SkillsFor(player).EffectId(skill.Effect)) is not null)
            {
                aim = player.Walk.Position(now);
                actionTargetId = player.Id;
            }
            else
            {
                aim = SkillsFor(player).EffectId(skill.Effect) is "TemporalAnomalyMercenary" or "CGEOilGroundSlowMercenary" ? targetAt : here;
                actionTargetId = SkillCatalog.ActionTypeId(skill.Effect) == "FireShield" ? comp.EntityId : null;
            }
            if (guardRecipient is not null)
            {
                aim = guardRecipient.Walk.Position(now);
                actionTargetId = guardRecipient.Id;
            }
            m.Walk.Order(here.X, here.Y, now);
        }
        else if (skill.Effect != 4616 && attack.Use is { Shape: MonsterSkillShape.Travel } && travelLanding is { } land)
        {
            aim = land;
            actionTargetId = null;
            if (SkillCatalog.ActionTypeId(skill.Effect) == "LightningWarp")
            {
                m.Walk.Order(here.X, here.Y, now);
                double speed = m.Walk.Speed > 0 ? m.Walk.Speed : m.WalkSpeedAtZeroFactor;
                int walkMs = (int)Math.Min(int.MaxValue, 1000 * Dist(here, land) / Math.Max(0.01, speed));
                var native = NativeMonsterSkillStats(SkillsFor(player), skill.Effect, m.Level);
                travelDelay = Math.Clamp(.1 + SkillDurationModifiers.Seconds(walkMs, k => m.Effects[k],
                    k => (native?.GetValueOrDefault(k) ?? 0) + (supp?.GetValueOrDefault(k) ?? 0)), 0.1, 10.0);
            }
            else
            {
                if (skill.Effect == 214)
                {
                    m.Walk.Charge(land.X, land.Y, (int)Dist(here, land) + 1, now);
                    m.Walk.ChargesThrough = true;
                }
                else m.Walk.Teleport(land.X, land.Y, now);
                if (land != here && SkillsFor(player).IsTravel(skill.Effect))
                    PlaceCompanionBoilingBloodLocked(player, comp, here);
            }
        }
        else
        {
            m.Walk.Order(here.X, here.Y, now);
            if (attack.AreaAtSelf && skill.Effect is not (3306 or 6273 or 12018))
            {
                actionTargetId = null;
                if (skill.Effect is not (120 or 8976 or 4807 or 9569 or 10478 or 10492 or 11074)
                    && SkillsFor(player).EffectId(skill.Effect) is not (
                        "SunderAltMercenary" or "VolcanicFissureAltMercenary" or "LacerateMercenary"
                        or "RemoteSlamMercenary" or "PerforateMercenary" or "ChainHookAltMercenary"))
                    aim = here;
            }
            // A spell or non-melee ranged projectile attack is cast where it stands, at the target's cell: an action
            // naming an object makes the client walk the actor toward it first, so the Mercenary slid while casting.
            else if (attack.Spell || (attack.Projectile is not null && !SkillsFor(player).IsMelee(skill.Effect)))
                actionTargetId = null;
        }

        double contactAt = now + duration * (attack.Release?.Fraction ?? 0.5) + travelDelay;
        // A numbered action, as a monster's (Monsters: m.NextSequence()): its hits name it, so the client plays the
        // skill's own impact art on them.
        ushort sequence = m.NextSequence();
        var charge = skill.Effect == 214 && travelLanding is not null ? new CompanionShieldCharge(here) : null;
        if (charge is not null)
        {
            contactAt = Math.Max(contactAt, m.Walk.ArrivesAt);
            m.BusyUntil = Math.Max(m.BusyUntil, contactAt);
        }
        bool intimidating = skill.Effect is not (2529 or 10492) && comp.IntimidatingExerts > 0
            && CompanionAttackCanExert(player, m, skill.Effect, attack, supp);
        if (intimidating) comp.IntimidatingExerts--;
        var admitted = new PendingCompanionAttack(skill, attack, targetId, target, here, aim, contactAt, gen, useOffHand,
            travelLanding, sequence, guardRecipient, charge, protectionTarget, intimidating);
        if (skill.Effect == 2529)
        {
            var native = NativeMonsterSkillStats(SkillsFor(player), skill.Effect, m.Level);
            int speedMore = native?.GetValueOrDefault(Stat.CycloneMovementSpeedPlusPctFinal) ?? 0;
            double speedScale = Math.Max(.25, 1 + speedMore / 100d);
            m.Walk.SetSpeed(m.Walk.Speed * speedScale, now);
            if (m.Ailments.WalkFactor <= 0) m.WalkSpeedAtZeroFactor *= speedScale;
            m.Walk.Charge(aim.X, aim.Y, MonsterSkills.CycloneMaxDistance, now);
            m.Walk.ChargesThrough = true;
            double interval = Math.Clamp(duration * .5, .22, .5);
            double ends = Math.Max(m.Walk.ArrivesAt, now + Math.Max(.45, interval * 2));
            m.BusyUntil = Math.Max(m.BusyUntil, ends);
            comp.Cyclone = new(admitted, ends, interval, speedScale, now + interval * .5);
        }
        else if (skill.Effect == 10492)
            comp.DivineIre = (admitted, duration, now + duration, 0);
        else if (skill.Effect == 5852)
            StartCompanionBlightLocked(player, comp, admitted, now, duration);
        else if (skill.Effect == 9485)
            StartCompanionChargedDashLocked(player, comp, admitted, now, duration);
        else comp.PendingAttack = admitted;

        // A strike the client plays by walking to its target is a server-driven action that starts the moment it is
        // ordered: 0x1ab followed by the same tick's 0x1ac, as MinionAttacks.MinionSwing and Monsters.PlanMonsterAi
        // send it. Without the 0x1ac the client keeps the action in its walk-to-target state (the aim is the target's
        // cell, not the actor's) and never plays the swing, while the server's contact still lands on its own clock:
        // the Mercenary walked into packs and they died with no attack animation.
        // A melee strike counts even when the tables flag it RangedAttack (Frost Blades: MonsterAttack.InPlace is true,
        // yet the client's IceStrike action still walks to the target), so the test is IsMelee, not !InPlace.
        bool walksToTarget = attack.Use is null && actionTargetId is not null
            && (SkillsFor(player).IsMelee(skill.Effect) || !attack.InPlace);
        var action = walksToTarget
            ? InstanceProtocol.ActionStartedNow(comp.EntityId, here.X, here.Y, aim.X, aim.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags, actionTargetId!.Value)
            : InstanceProtocol.ActionStarted(comp.EntityId, here.X, here.Y, aim.X, aim.Y,
                attack.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: actionTargetId);
        player.Minions.OutputQueue.Add(new(action, null, comp.EntityId, m, WorldId: comp.EntityId));
    }

    sealed class MercenaryLightningArrowLegs(double speed, int redirects, int parity) : IProjectileLegs
    {
        // shortcut: fixed leg length and turn angle until a client trajectory measures both.
        const double Length = 18, Angle = Math.PI / 3;
        double heading;
        int turns;

        public double Lifetime => (redirects + 1) * Length / speed + 1;
        public bool EndsAfterLegs => true;

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim)
        {
            var delta = aim - from;
            heading = Math.Atan2(delta.Y, delta.X);
            return Leg(from);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked) => Leg(from);

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked)
        {
            if (blocked || turns >= redirects) return null;
            heading += ((turns++ + parity) & 1) == 0 ? Angle : -Angle;
            return new(Leg(from));
        }

        ProjectileLeg Leg(ProjectileVector from) =>
            new(from + new ProjectileVector(Math.Cos(heading), Math.Sin(heading)) * Length, speed);
    }

    static void ReleaseCompanionVaalGroundSlamLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 9580;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Get(uint key) => ActorScale.Add(key, native.GetValueOrDefault(key), actor.Effects[key], support?.GetValueOrDefault(key) ?? 0);
        int radius = SkillArea.Radius(GroundSlamWave.VaalBaseRadius, Get, spell: false);
        if (radius <= 0) return;
        var session = ProjectilesFor(player);
        bool Current() => session.Active && !comp.Closed && !actor.Dead && player.Companion?.EntityId == comp.EntityId;
        HashSet<uint> seen = [];
        double reached = -1;
        const double tick = (double)ProjectileRuntime.TickQuanta / ProjectileRuntime.QuantaPerSecond;
        const double duration = GroundSlamWave.VaalTravelSeconds;
        for (double frame = 0; frame < duration + tick; frame += tick)
        {
            double elapsed = Math.Min(frame, duration);
            session.ScheduleContact(ProjectileRuntime.Time(now + elapsed), Current, () =>
            {
                double when = ProjectileWorldTime(player);
                double front = radius * elapsed / duration;
                foreach (var (id, enemy) in player.Area.MonstersNear(pending.From, front + 8))
                {
                    if (seen.Contains(id) || !MinionMayTarget(enemy)) continue;
                    var at = enemy.Walk.Position(when);
                    double distance = Dist(pending.From, at);
                    double contact = Math.Max(0, distance - Math.Max(0, LivingCollision.Size(enemy)));
                    if (contact <= reached || contact > front || !MeleeArcSight(player, pending.From, at)) continue;
                    seen.Add(id);
                    double more = GroundSlamWave.CloseHitMultiplier(distance, radius,
                        Get(Stat.GroundslamDamageToCloseTargetsPlusPctFinal));
                    var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, enemy, when, pending.UseOffHand);
                    hit = hit with { Attack = hit.Attack with { Damage = hit.Attack.Damage.Scale(more) } };
                    CommitCompanionSingleHitLocked(player, comp, id, enemy, hit, when, isProjectile: false,
                        sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
                }
                reached = front;
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    static void PruneWeaponFighters(Player player, CompanionRuntime comp, double now)
    {
        foreach (var (id, body) in comp.WeaponFighters.ToArray())
            if (body.Dead || body.ExpiresAt <= now || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), body))
                comp.WeaponFighters.Remove(id);
    }

    static void QueueCompanionHitSentinelLocked(Player player, CompanionRuntime comp, string family,
        (int X, int Y) at, int limit, double seconds)
    {
        if (limit <= 0 || seconds <= 0 || Monsters.Find(family) is not { Supported: true } variety) return;
        var session = ProjectilesFor(player);
        bool Current() => session.Active && CurrentGameWork && !comp.Closed && !comp.Monster.Dead
            && !player.Closed && !player.LeavingArea && player.Companion?.EntityId == comp.EntityId;
        var spot = player.Layout.Near(at);
        session.EnqueueLater(async () =>
        {
            await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, spot.X, spot.Y,
                friendly: true, instanceOwned: true, unrisen: false, ownedCurrent: Current,
                extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: true),
                ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                owned: (id, sentinel) =>
                {
                    ApplyCompanionMinionLuminaryMore(player, comp, sentinel);
                    double born = AreaTime(player);
                    var active = comp.WeaponFighters.Values.Where(body => body.Variety == variety && body.ExpiresAt > born
                        && CompanionFiringTotemAlive(player, body)).OrderBy(body => body.ExpiresAt).ToArray();
                    foreach (var old in active.Take(Math.Max(0, active.Length + 1 - limit)))
                    {
                        comp.WeaponFighters.Remove(old.ObjectId);
                        if (RetireCompanionSentinelLocked(player, old.ObjectId, old))
                            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(old.ObjectId), null,
                                WorldId: old.ObjectId, RemovesObject: true));
                    }
                    sentinel.SummonerId = comp.EntityId;
                    sentinel.Aggro = true;
                    sentinel.AlliedFighter = true;
                    sentinel.NoRewards = true;
                    sentinel.ExpiresAt = born + seconds;
                    PruneWeaponFighters(player, comp, born);
                    comp.WeaponFighters[id] = sentinel;
                });
            await PublishMinionOutcomes(player);
        });
    }

    static void ReleaseCompanionTectonicSlamLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        int effect = pending.Skill.Effect;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Get(uint key) => ActorScale.Add(key, native.GetValueOrDefault(key), actor.Effects[key], support?.GetValueOrDefault(key) ?? 0);
        int charges = MonsterEffectiveCharges(actor, ChargeType.Endurance);
        int chance = Get(Stat.TectonicSlamSideCrackAdditionalChancePct)
            + charges * Get(Stat.TectonicSlamSideCrackAdditionalChancePctPerEnduranceCharge);
        int area = charges * Get(Stat.ActiveSkillAreaOfEffectPlusPctFinalPerEnduranceCharge);
        if (++comp.TectonicSlams == 3)
        {
            comp.TectonicSlams = 0;
            SpendMonsterEnduranceChargeLocked(player.Area, actor, now);
        }
        double scale = SkillArea.RadiusMultiplier(area) * (100 + SkillArea.RadiusPercent(Get, spell: false)) / 100d;
        var paths = TectonicFissures.Plan(pending.From, pending.Aim, pending.Sequence, comp.EntityId,
            0, chance, false, extra => (float)(scale * SkillArea.RadiusMultiplier(extra)));
        var session = ProjectilesFor(player);
        HashSet<uint> seen = [];
        bool Current() => session.Active && !comp.Closed && !actor.Dead && player.Companion?.EntityId == comp.EntityId;
        const double tick = (double)ProjectileRuntime.TickQuanta / ProjectileRuntime.QuantaPerSecond;
        double duration = paths.Max(path => path.Ends);
        for (double frame = 0; frame < duration + tick; frame += tick)
        {
            double elapsed = Math.Min(frame, duration);
            session.ScheduleContact(ProjectileRuntime.Time(now + elapsed), Current, () =>
            {
                double when = ProjectileWorldTime(player);
                foreach (var path in paths)
                {
                    if (path.Starts > elapsed || path.Ends < elapsed - tick || path.ScanWidth <= 0) continue;
                    float start = path.DistanceAt(elapsed - tick) - path.SectionLength / 2;
                    float end = path.DistanceAt(elapsed) + path.SectionLength / 2;
                    var centre = path.Origin + path.Direction * ((start + end) / 2);
                    double halfWidth = path.ScanWidth / 2d;
                    foreach (var (id, enemy) in player.Area.MonstersNear(((int)centre.X, (int)centre.Y), (end - start) / 2 + halfWidth + 8))
                    {
                        if (seen.Contains(id) || !MinionMayTarget(enemy)) continue;
                        var cell = enemy.Walk.Position(when);
                        var offset = new System.Numerics.Vector2(cell.X + .5f, cell.Y + .5f) - path.Origin;
                        double along = System.Numerics.Vector2.Dot(offset, path.Direction);
                        double lateral = Math.Abs(offset.X * path.Direction.Y - offset.Y * path.Direction.X);
                        int size = Math.Max(0, LivingCollision.Size(enemy));
                        if (along < start - size || along > end + size || lateral > halfWidth + size) continue;
                        seen.Add(id);
                        var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, enemy, when, pending.UseOffHand);
                        CommitCompanionSingleHitLocked(player, comp, id, enemy, hit, when, isProjectile: false,
                            sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
                    }
                }
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    bool CommitCompanionSkillLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now,
        ref List<(uint Id, byte[] Create, byte[] Wake)>? spawns, ref List<uint>? removals,
        ref HashSet<Player>? allyStatRefresh)
    {
        var m = comp.Monster;
        if (m.Dead || m.Life == 0) return false;
        var attack = pending.ScaledAttack;
        int effect = pending.Skill.Effect;

        if (effect == 10471)
        {
            ReleaseCompanionBaneLocked(player, comp, pending, now);
            return false;
        }

        if (effect is 3290 or 3300)
        {
            ReleaseCompanionOfferingLocked(player, comp, effect, now);
            return false;
        }

        if (effect == 3255)
        {
            QueueCompanionDesecrateLocked(player, comp, pending.Aim, now);
            return false;
        }

        if (effect is 4343 or 5542)
        {
            ReleaseCompanionChaosGroundLocked(player, comp, effect, pending.Aim, now);
            return false;
        }

        if (effect is 5269 or 5271)
        {
            var shot = attack.Projectile ?? new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/DefaultArrow", 1000, false, 1);
            return LaunchCompanionProjectileLocked(player, comp, effect, attack, shot,
                m.Walk.Position(now), pending.Aim, now, pending.UseOffHand, sequence: pending.Sequence);
        }

        if (effect == 5385 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } orb
            && CompanionProjectileSessionLocked(player, now) is { } orbSession)
        {
            var area = player.Area;
            var own = CompanionSkillStats(comp, effect, orb);
            bool Current() => CompanionContactCurrent(player, orbSession, comp) && ReferenceEquals(player.Area, area);
            orbSession.ReleaseStormOrb(comp.EntityId, effect, attack.SkillId, own, pending.Aim, Current, (_, _, ids, struck) =>
            {
                double when = ProjectileWorldTime(player);
                bool hit = false;
                foreach (uint id in ids)
                {
                    if (area.Monsters.GetValueOrDefault(id) is not { } enemy || !MinionMayTarget(enemy)) continue;
                    var offence = EvaluateForEffectLocked(player, comp, effect, attack, enemy, when, pending.UseOffHand);
                    if (!CommitCompanionSingleHitLocked(player, comp, id, enemy, offence, when, false, pending.Sequence)) continue;
                    struck(id);
                    hit = true;
                }
                if (hit) orbSession.Enqueue(() => PublishMinionOutcomes(player));
            }, companion: m);
            return false;
        }
        if (attack.Spell && CompanionProjectileSessionLocked(player, now) is { } lightningSession)
            lightningSession.CompanionStormOrbOnLightningUse(comp.EntityId, m, effect, now);

        if (effect == 1047 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } shockNova
            && CompanionProjectileSessionLocked(player, now) is { } shockSession)
        {
            var own = CompanionSkillStats(comp, effect, shockNova);
            bool Current() => CompanionContactCurrent(player, shockSession, comp);
            shockSession.ScheduleShockNova(effect, m.Level, 0, pending.From, pending.Aim, own, m.Effects.Stats, Current, pulse =>
            {
                const string pulseSource = "mercenary shock nova pulse";
                var pulseStats = new Dictionary<uint, int>
                {
                    [Stat.ChanceToShockPct] = pulse.ExtraShockChance,
                    [Stat.ShockMaximumMagnitudePlus] = own.GetValueOrDefault(Stat.ShockMaximumMagnitudePlus),
                };
                if (pulse.RingDamageIncreased != 0) pulseStats[Stat.DamagePlusPct] = pulse.RingDamageIncreased;
                m.SetTemporaryStats(pulseSource, pulseStats);
                try
                {
                    if (ApplyCompanionAreaDamageLocked(player, comp, effect, attack, pulse.Centre, pulse.Radius,
                        ProjectileWorldTime(player), pending.UseOffHand, damageScale: pulse.DamageMore,
                        sequence: pending.Sequence, contactFilter: (_, at) => pulse.OutsideInnerRadius(at)))
                        shockSession.Enqueue(() => PublishMinionOutcomes(player));
                }
                finally { m.RemoveTemporaryStats(pulseSource); }
            }, companion: true);
            return false;
        }

        if (IsBastionProtection(effect))
        {
            var recipient = BastionProtectionTargets(player, comp, m.Walk.Position(now), now)
                .FirstOrDefault(ally => ally.Id == pending.ProtectionTarget);
            if (recipient.Id != 0 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } nativeProtection)
            {
                var stats = CompanionSkillStats(comp, effect, nativeProtection);
                double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    key => m.Effects[key], stats.GetValueOrDefault, SkillDurationModifiers.Kinds.Buff);
                if (seconds > 0)
                {
                    GrantBastionProtectionLocked(recipient.Owner, recipient.Companion, comp.EntityId, effect == 8959, seconds, now);
                    comp.Cooldowns[effect] = Math.Max(now + seconds, comp.Cooldowns.GetValueOrDefault(effect));
                }
            }
            return false;
        }

        if (effect == SteelskinAllyEffect && attack.Use is { } guard)
        {
            if (pending.GuardRecipient is { } recipient
                && MercenaryGuardRecipient(player, recipient, m.Walk.Position(now), attack.Range, now)
                && MercenaryTables.AllyBuffOf(SkillsFor(player).EffectId(effect)) is { } allySpec)
                ExecuteCompanionAllyBuffLocked(player, comp, effect, allySpec, guard, now, ref allyStatRefresh,
                    singleRecipient: recipient);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "FrostShieldMercenary"
            && player.Companion is { } active && active.EntityId == comp.EntityId)
        {
            var native = GolemData.Skill(SkillsFor(player), effect, comp.SkillLevel).Stats;
            CreateCompanionFrostShieldLocked(player, active, comp.ShieldPool, attack.SkillId, effect, native, now);
            return false;
        }

        if (effect == 12018)
        {
            var origin = m.Walk.Position(now);
            var nativeCrush = NativeMonsterSkillStats(SkillsFor(player), effect, m.Level);
            var crushStats = nativeCrush is not null ? CompanionSkillStats(comp, effect, nativeCrush) : null;
            var area = crushStats is not null
                ? NonPlayerSkillAreaStats(player, crushStats, effect, m.Effects.Stats)
                : NonPlayerSkillAreaStats(player, EmptyAllyBuffStats, effect, m.Effects.Stats);
            var waves = ShieldCrushWaves.At(origin, pending.Aim, area.GetValueOrDefault, 1.0);
            int reach = Math.Max(waves.CentreRadius, waves.SideRadius) + 8;
            foreach (var (id, enemy) in player.Area.MonstersNear(waves.Origin, reach).ToArray())
            {
                if (m.Dead || comp.Closed) break;
                if (!MinionMayTarget(enemy)) continue;
                var at = enemy.Walk.Position(now);
                if (!MeleeArcSight(player, origin, at)) continue;
                int overlaps = 0;
                for (int wave = 0; wave < 3; wave++)
                    if (waves.Covers(wave, false, at, LivingCollision.Size(enemy))) overlaps++;
                if (overlaps == 0) continue;
                var hit = EvaluateForEffectLocked(player, comp, effect, attack, enemy, now, pending.UseOffHand);
                for (int i = 0; i < Math.Min(2, overlaps) && MinionMayTarget(enemy) && !m.Dead && !comp.Closed; i++)
                    CommitCompanionSingleHitLocked(player, comp, id, enemy, hit, now, isProjectile: false,
                        sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            }
            return false;
        }

        if (effect is 9503 or 9781 or 11062 or 12014 or 12024)
        {
            var shot = attack.Projectile ?? (effect == 12024
                ? BossKits.ArtShot(SkillsFor(player), effect, m.Level)
                : new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/DefaultArrow", 1000, false, 1));
            return shot is not null && LaunchCompanionProjectileLocked(player, comp, effect, attack, shot,
                m.Walk.Position(now), pending.Aim, now, pending.UseOffHand, sequence: pending.Sequence);
        }

        if (effect == 669)
        {
            QueueCompanionFallingZombieLocked(player, comp, pending.Aim, now);
            return false;
        }

        if (effect == 9792)
        {
            QueueCompanionHolyRelicLocked(player, comp, now);
            return false;
        }

        if (effect == 3306 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } cascade)
        {
            if (CompanionProjectileSessionLocked(player, now) is not { } session) return false;
            var own = CompanionSkillStats(comp, effect, cascade);
            var from = m.Walk.Position(now);
            int basis = SkillArea.BaseRadius("GlacialCascade", own.GetValueOrDefault);
            bool Current() => CompanionContactCurrent(player, session, comp);
            session.ScheduleGlacialCascade("ChaosGlacialCascadeMercenary", from, pending.Aim, own, m.Effects.Stats,
                () => NonPlayerSkillRadius(player, basis, own, spell: true, effect, m.Effects.Stats), Current, pulse =>
                {
                    if (!MeleeArcSight(player, from, pulse.Centre)) return;
                    ApplyCompanionAreaDamageLocked(player, comp, effect, attack, pulse.Centre, pulse.Radius,
                        ProjectileWorldTime(player), pending.UseOffHand, damageScale: pulse.DamageMore, sequence: pending.Sequence,
                        lineOfSight: true);
                    session.Enqueue(() => PublishMinionOutcomes(player));
                });
            return false;
        }

        if (effect == 5954)
        {
            ReleaseCompanionDarkBargainLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 11443 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } sphere)
        {
            if (CompanionProjectileSessionLocked(player, now) is not { } session) return false;
            var own = CompanionSkillStats(comp, effect, sphere);
            bool Current() => CompanionContactCurrent(player, session, comp);
            session.ReleaseVoidSphere(comp.EntityId, effect, own, pending.Aim, Current, (at, radius, when) =>
            {
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, radius, when, pending.UseOffHand,
                    sequence: pending.Sequence, lineOfSight: true);
                session.Enqueue(() => PublishMinionOutcomes(player));
            }, m.Effects.Stats);
            return false;
        }

        if (effect == 11977)
        {
            ReleaseCompanionVoltaxicBurstLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 1017 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } wall)
        {
            var session = ProjectilesFor(player);
            comp.SupportStatsByEffect.TryGetValue(effect, out var support);
            var own = support is null ? wall : MergeSkillStats(wall, support);
            bool Current() => session.Active && !comp.Closed && !m.Dead && player.Companion?.EntityId == comp.EntityId;
            session.ReleaseFrostWall(comp.EntityId, effect, own, m.Effects.Stats, pending.From, pending.Aim, Current, contact =>
            {
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, contact.At, contact.Radius,
                    ProjectileWorldTime(player), pending.UseOffHand, damageScale: contact.More, sequence: pending.Sequence,
                    contactFilter: contact.Covers, onHit: contact.Hit);
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
            return false;
        }

        if (effect == 9580)
        {
            ReleaseCompanionVaalGroundSlamLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 8976)
        {
            ReleaseCompanionTectonicSlamLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 9569)
        {
            ReleaseCompanionGroundSlamLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "LacerateMercenary")
        {
            ReleaseCompanionLacerateLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "VolcanicFissureAltMercenary")
        {
            ReleaseCompanionSnakingFissureLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "SunderAltMercenary")
        {
            ReleaseCompanionSunderLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "FlameWallMercenary")
        {
            var own = GolemData.Skill(SkillsFor(player), effect, comp.SkillLevel).Stats;
            // Create the clock before advancing it, even when the wall is the first projectile effect.
            var session = ProjectilesFor(player);
            using var mutation = ProjectileMutation(player);
            if (session.Active)
                session.ReleaseFlameWall(comp.EntityId, effect, own, m.Effects.Stats, m.Walk.Position(now), pending.Aim,
                    more: 1, limitSource: comp.EntityId);
            return false;
        }

        if (effect == 2843 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } ward)
        {
            var own = CompanionSkillStats(comp, effect, ward);
            int radius = NonPlayerSkillRadius(player, MonsterCastShieldRadius, own, spell: true, effect, m.Effects.Stats);
            double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                key => m.Effects[key], own.GetValueOrDefault);
            if (seconds > 0 && radius > 0)
            {
                StartMonsterCastProximityShieldLocked(player.Area, comp.EntityId, m, now, seconds, friendly: true, radius: radius);
                comp.ActiveSelfBuffs.Add(new(effect, 0, player.NextBuff++, new Dictionary<uint, int>(), now + seconds));
            }
            return false;
        }

        if (effect == 982)
        {
            QueueCompanionSpectreLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 10403)
        {
            ReleaseCompanionPurifyingFlameLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 12127)
        {
            ReleaseCompanionTornadoLocked(player, comp, pending, now);
            return false;
        }

        if (effect is 10478 or 10479)
        {
            ReleaseCompanionConvictionLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 4807)
        {
            ReleaseCompanionIceCrashLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 9566)
        {
            ReleaseCompanionVaalDoubleStrikeLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 120)
        {
            ReleaseCompanionHolySweepLocked(player, comp, pending, now);
            return false;
        }

        if (effect == 11074)
        {
            ReleaseCompanionHolyHammersLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "BladeVortexAltMercenary")
        {
            ReleaseCompanionBladeVortexLocked(player, comp, effect, attack);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "KineticRainAltXMercenary")
        {
            ReleaseCompanionKineticRainLocked(player, comp, pending);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "ChainHookAltMercenary")
        {
            AttachCompanionTrarthusLocked(player, m, attack.SkillId, effect, pending.Aim, pending.TargetId, now,
                (at, radius, when) =>
                {
                    ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, radius, when, pending.UseOffHand,
                        sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert,
                        lineOfSight: true);
                });
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "RemoteSlamMercenary")
        {
            ReleaseCompanionTunnelslamLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "PerforateMercenary")
        {
            ReleaseCompanionPerforateLocked(player, comp, pending, now);
            return false;
        }

        if (SkillsFor(player).EffectId(effect) == "BladestormMercenary")
        {
            var origin = m.Walk.Position(now);
            ApplyCompanionAreaDamageLocked(player, comp, effect, attack, origin,
                attack.AreaRadius > 0 ? attack.AreaRadius : 20, now, pending.UseOffHand,
                sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            PlaceCompanionBladestormLocked(player, comp, pending, origin, now, ref spawns, ref removals);
            return false;
        }

        if (effect == 11460 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } sigil)
        {
            CastCompanionSigil(player, effect, pending.Aim, CompanionSkillStats(comp, effect, sigil), m.Effects.Stats,
                () => !comp.Closed && !m.Dead && m.Life > 0 && player.Companion?.EntityId == comp.EntityId
                    && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(comp.EntityId), m));
            return false;
        }

        // 1. Self-Buffs, Ally Target Buffs (Prismplate, Impenetrable Bastion, etc.), Warcries & Guards
        if (attack.Use is { Shape: MonsterSkillShape.Self } selfUse)
        {
            if (effect == 12340)
            {
                StartCompanionIceShell(player, comp, now);
            }
            else if (SkillsFor(player).EffectId(effect) == "TemporalAnomalyMercenary"
                && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } anomaly)
            {
                int Get(uint k) => ActorScale.Saturate((long)anomaly.GetValueOrDefault(k) + m.Effects[k]);
                double duration = SkillDurationModifiers.Seconds(anomaly.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    k => m.Effects[k], anomaly.GetValueOrDefault);
                int radius = SkillArea.Radius(24, Get, spell: true);
                SpawnGlimpseOfEternityZoneLocked(player, attack.SkillId, pending.Aim, radius,
                    anomaly.GetValueOrDefault(Stat.ActionSpeedMinusPct), duration, now, comp.EntityId);
                if (GroundKindOf("TemporalAnomaly", anomaly.GetValueOrDefault(Stat.GroundTemporalAnomalyArtVariation)) is { } art)
                    ProjectilesFor(player).RainArt(ProjectileSession.Vector(pending.Aim), art.Art, duration, radius);
            }
            else if (SkillsFor(player).EffectId(effect) == "BladefallAltMercenary")
            {
                comp.BladefallSource = pending;
                comp.NextBladefallVolley = now;
            }
            else if (SkillsFor(player).EffectId(effect) == "CGEOilGroundSlowMercenary"
                && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } oil)
            {
                int Own(uint key) => oil.GetValueOrDefault(key);
                var art = GroundKindOf("Oil", Own(Stat.GroundOilArtVariation));
                int radius = SkillArea.Radius(art is { ArtCells: > 0 } ? (int)Math.Round(art.ArtCells) : 10,
                    key => ActorScale.Add(key, m.Effects[key], Own(key)), spell: true);
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => m.Effects[key], Own);
                var session = ProjectilesFor(player);
                session.PlaceDamageGround(ProjectileSession.Vector(pending.Aim), radius, duration, DamageType.Physical,
                    0, ProjectileRuntime.Time(now), Own(Stat.GroundOilArtVariation),
                    oilSlow: -Own(Stat.BaseMovementVelocityPlusPct));
            }
            else
            {
                ExecuteCompanionSelfSkillLocked(player, comp, effect, selfUse, now, ref allyStatRefresh);
                if (effect == 2335) comp.ArcticTrailAt = m.Walk.Position(now);
            }
            return false;
        }

        // 2. Curses (Hexes) & Marks
        if (attack.Use is { Shape: MonsterSkillShape.Curse } curseUse)
        {
            ExecuteCompanionCurseLocked(player, comp, pending, curseUse, now);
            return false;
        }

        // 3. Travel skill landing impact
        if (effect != 4616 && attack.Use is { Shape: MonsterSkillShape.Travel })
        {
            if (pending.TravelLanding is { } warp && SkillCatalog.ActionTypeId(effect) == "LightningWarp")
            {
                var before = m.Walk.Position(now);
                m.Walk.Teleport(warp.X, warp.Y, now);
                if (warp != before) PlaceCompanionBoilingBloodLocked(player, comp, before);
            }
            var landAt = pending.TravelLanding ?? m.Walk.Position(now);
            double radius = attack.AreaRadius > 0 ? attack.AreaRadius : 14.0;
                if (pending.Charge is not null)
                {
                    landAt = m.Walk.Position(now);
                    m.Walk.ChargesThrough = false;
                    radius = ShieldChargeEndRadius * EvaluateForEffectLocked(player, comp, effect, attack,
                        null, now, pending.UseOffHand).AreaScaleFactor;
                }
            if (effect == 329 && pending.TravelLanding.HasValue) ReleaseCompanionVenomBladesLocked(player, comp, pending.From, landAt, now);
            if (pending.TravelLanding.HasValue && IsLeapSlam(player, effect))
                LeapSlamDisplaceOccupants(player, landAt, radius, now, pending.From, LivingCollision.Size(m));
            if (!attack.Damage.IsZero)
            {
                var impact = attack with { Use = null };
                if (pending.TravelLanding is not null && (effect == 1251 || SkillsFor(player).EffectId(effect) == "BodyswapMercenary" || SkillCatalog.ActionTypeId(effect) == "LightningWarp"))
                    ApplyCompanionAreaDamageLocked(player, comp, effect, impact, pending.From, radius, now, pending.UseOffHand,
                        sequence: pending.Sequence, lineOfSight: effect == 1251, intimidatingExert: pending.IntimidatingExert);
                if (!m.Dead && !comp.Closed)
                    ApplyCompanionAreaDamageLocked(player, comp, effect, impact, landAt, radius, now, pending.UseOffHand,
                        sequence: pending.Sequence, lineOfSight: effect == 1251 || pending.Charge is not null,
                        intimidatingExert: pending.IntimidatingExert,
                        chargedFrom: pending.Charge is null ? null : pending.From);
            }
            if (!m.Dead && !comp.Closed && pending.TravelLanding is { } consecratedAt && effect == 9627
                && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } path)
            {
                var pathStats = CompanionSkillStats(comp, effect, path);
                double seconds = SkillDurationModifiers.Seconds(pathStats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    m.Effects.Stats.GetValueOrDefault, pathStats.GetValueOrDefault);
                int groundRadius = (int)Math.Round(15 * EvaluateForEffectLocked(player, comp, effect, attack,
                    null, now, pending.UseOffHand).AreaScaleFactor);
                PlaceCompanionConsecratedGroundLocked(player, consecratedAt, seconds, now, groundRadius);
            }

            if (!m.Dead && !comp.Closed && pending.TravelLanding is { } leapAt && IsLeapSlam(player, effect)
                && comp.BaseKit.FirstOrDefault(k => k.Effect == 8910) is { } fireSlam)
            {
                var fire = EvaluateForEffectLocked(player, comp, fireSlam.Effect, fireSlam.Attack, null, now,
                    pending.UseOffHand).Attack;
                ApplyCompanionAreaDamageLocked(player, comp, fireSlam.Effect, fire, leapAt,
                    fire.AreaRadius > 0 ? fire.AreaRadius : 16, now, pending.UseOffHand, lineOfSight: true);
            }
            if (effect == 10655 && pending.TravelLanding is { } frostAt && frostAt != pending.From
                && m.Walk.Position(now) == frostAt && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } frost
                && CompanionProjectileSessionLocked(player, now) is { } frostSession)
            {
                var own = CompanionSkillStats(comp, effect, frost);
                var caster = m.Effects.Stats;
                var localGround = NonPlayerSkillAreaStats(player, own, effect, caster);
                int localRadius = SkillArea.Radius(16, localGround.GetValueOrDefault, spell: true);
                double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    caster.GetValueOrDefault, key => key == SkillDurationModifiers.IncreasedDuration
                        ? ActorScale.Saturate((long)own.GetValueOrDefault(key) + localGround.GetValueOrDefault(Stat.IceDashDurationPlusPct))
                        : own.GetValueOrDefault(key));
                PlaceSkillChillingGroundLocked(player, pending.From, localRadius, duration, localGround, session: frostSession);
                PlaceSkillChillingGroundLocked(player, frostAt, localRadius, duration, localGround, session: frostSession);
            }
            if (effect is 4969 or 4970 && pending.TravelLanding is { } dashAt && dashAt != pending.From
                && m.Walk.Position(now) == dashAt)
                ReleaseCompanionFlameDashLocked(player, comp, pending, dashAt, now);
            return false;
        }

        // 3b. Blink Arrow / Mirror Arrow clones (Mercenary bow builds: Manyshot, Sniper, Toxicologist, etc.)
        if (SkillsFor(player).EffectId(effect) is var arrowCloneId
            && arrowCloneId is "BlinkArrowMercenary" or "MirrorArrowMercenary")
        {
            return ExecuteCompanionArrowCloneLocked(player, comp, pending, arrowCloneId == "BlinkArrowMercenary", now);
        }

        if (effect == 5305 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } bladefall
            && CompanionProjectileSessionLocked(player, now) is { } bladefallSession)
        {
            var own = CompanionSkillStats(comp, effect, bladefall);
            var areaStats = NonPlayerSkillAreaStats(player, own, effect, m.Effects.Stats);
            int radius = (int)Math.Round(attack.AreaRadius > 0 ? attack.AreaRadius
                : SkillArea.Radius(SkillArea.BaseRadius("Bladefall", areaStats.GetValueOrDefault),
                    areaStats.GetValueOrDefault, spell: true));
            bool Current() => CompanionContactCurrent(player, bladefallSession, comp);
            bladefallSession.ReleaseCompanionBladefall(attack.SkillId, radius, own, stat => m.Effects[stat],
                pending.From, pending.Aim, Current, (at, areaRadius, more) =>
                {
                    double when = ProjectileWorldTime(player);
                    if (ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, areaRadius, when,
                        pending.UseOffHand, damageScale: more, sequence: pending.Sequence))
                        bladefallSession.Enqueue(() => PublishMinionOutcomes(player));
                });
            return false;
        }

        // 4. Totems & Summons
        if (attack.Summon is { } summon)
        {
            ExecuteCompanionSummonLocked(player, comp, pending, summon, now);
            return false;
        }

        // 5. Traps & Mines (store unscaled base trap payload so detonation evaluates scaling once)
        if (attack.Trap is { } trapPayload)
        {
            var baseTrapPayload = comp.BaseKit.FirstOrDefault(k => k.Effect == effect)?.Attack.Trap ?? trapPayload;
            ExecuteCompanionTrapThrowLocked(player, comp, pending, baseTrapPayload, now, ref spawns, ref removals);
            return false;
        }

        if (effect == 4293)
        {
            ReleaseCompanionFaithBeaconsLocked(player, comp, pending, now);
            return false;
        }

        // 6. Delayed Strikes (Storm Call, Frost Bomb)
        if (attack.Strike is null && SkillPoisonStats.ActiveSkillId(effect) == "frost_bomb")
        {
            ExecuteCompanionFrostBombLocked(player, comp, pending, now, ref spawns);
            return false;
        }
        if (attack.Strike is { } strike)
        {
            ExecuteCompanionDelayedStrikeLocked(player, comp, pending, strike, now, ref spawns);
            return false;
        }

        // 7. Combo Parents (S3 multi-step skills)
        if (effect != 8887 && attack.ComboSteps is { Count: > 0 } steps)
        {
            bool launched = false;
            var at = m.Walk.Position(now);
            foreach (var step in steps)
            {
                var child = step.ChildAttack;
                if (child.Projectile is { } cp)
                    launched |= LaunchCompanionProjectileLocked(player, comp, step.ChildEffect, child, cp, at, pending.Aim, now,
                        pending.UseOffHand, useOverrideBase: true, sequence: pending.Sequence);
                else if (child.AreaRadius > 0)
                    ApplyCompanionAreaDamageLocked(player, comp, step.ChildEffect, child, child.AreaAtSelf ? at : pending.Aim,
                        child.AreaRadius, now, pending.UseOffHand, useOverrideBase: true, sequence: pending.Sequence);
                else if (!pending.Target.Dead && MinionMayTarget(pending.Target))
                {
                    var off = EvaluateForEffectLocked(player, comp, step.ChildEffect, child, pending.Target, now,
                        pending.UseOffHand, useOverrideBase: true);
                    CommitCompanionSingleHitLocked(player, comp, pending.TargetId, pending.Target, off, now, isProjectile: child.Ranged,
                        sequence: pending.Sequence);
                }
            }
            return launched;
        }

        if (effect == 12349)
            QueueCompanionSharpshootersLocked(player, comp, pending, now);
        if (effect == 1511) attack = attack with { Projectile = null };
        if (effect == 10016)
            attack = attack with { Projectile = new("Metadata/Projectiles/LancingSteelNewProjectile", SkillsFor(player).Projectile("Metadata/Projectiles/LancingSteelNewProjectile")?.Speed ?? 1000, false, 1) };

        // 8. Projectiles (fire real server projectiles on ProjectileSession against hostiles!)
        if (effect == 5037 && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } iceStorm
            && CompanionProjectileSessionLocked(player, now) is { } iceStormSession)
        {
            var own = CompanionSkillStats(comp, effect, iceStorm);
            int hitRadius = attack.AreaRadius > 0 ? (int)Math.Round(attack.AreaRadius)
                : NonPlayerSkillRadius(player, Math.Max(1, own.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius, 16)),
                    own, spell: true, effect, m.Effects.Stats);
            bool Current() => CompanionContactCurrent(player, iceStormSession, comp);
            iceStormSession.ReleaseCompanionIcestorm(effect, pending.Aim, Math.Max(1, hitRadius), own, m.Effects.Stats,
                Current, (at, radius) =>
                {
                    ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, radius, ProjectileWorldTime(player),
                        pending.UseOffHand, sequence: pending.Sequence, lineOfSight: true);
                    iceStormSession.Enqueue(() => PublishMinionOutcomes(player));
                });
            return false;
        }

        if (effect is 3104 or 3109)
        {
            ReleaseCompanionFlameblastLocked(player, comp, pending, now);
            return false;
        }

        var emittedProjectile = attack.Projectile;
        if (emittedProjectile is null && effect is 2262 or 12349)
            emittedProjectile = new("Metadata/Projectiles/DefaultArrow", 1000, false, 1);
        if (emittedProjectile is null && effect == 12083)
            emittedProjectile = new("Metadata/Projectiles/FrozenSphere", 300, false, 1);
        if (emittedProjectile is null && effect == 5)
            emittedProjectile = new("Metadata/Projectiles/Fireball", 1040, false, 1);
        if (emittedProjectile is null && effect == 5100)
            emittedProjectile = new("Metadata/Projectiles/MagmaOrbShort", 750, true, 1);
        if (emittedProjectile is null && effect is 3160 or 3161)
            emittedProjectile = new("Metadata/Projectiles/DefaultArrow", 1000, false, 1);
        if (emittedProjectile is null && effect is 688 or 6873)
            emittedProjectile = new("Metadata/Projectiles/DefaultArrow", 1000, effect == 6873, 1);
        if (effect == 8887)
            emittedProjectile = new("Metadata/Projectiles/MercDeceleratingArrow", 1260, false, 2);
        if (effect == 9771 && SkillsFor(player).Projectile("Metadata/Projectiles/VirulentArrowLesser") is { } menace)
            emittedProjectile = new("Metadata/Projectiles/VirulentArrowLesser", menace.Speed, false, 1);
        if (effect == 3990) emittedProjectile = new("Metadata/Projectiles/TornadoShotArrow", 2173, false, 2);
        if (emittedProjectile is { } projectile)
        {
            var from = m.Walk.Position(now);
            var aim = !pending.Target.Dead && MinionMayTarget(pending.Target)
                ? pending.Target.Walk.Position(now) : pending.Aim;
            bool launched = LaunchCompanionProjectileLocked(player, comp, effect, attack, projectile, from, aim, now, pending.UseOffHand,
                sequence: pending.Sequence);
            int selfRepeats = CompanionContactRepeats(player, comp, effect, attack);
            if (selfRepeats > 0 && CompanionProjectileSessionLocked(player, now) is { } repeatSession)
            {
                double step = Math.Max(0.05, attack.Seconds);
                m.BusyUntil = Math.Max(m.BusyUntil + step * selfRepeats, now + step * selfRepeats);
                bool Current() => CompanionContactCurrent(player, repeatSession, comp)
                    && m.ActionGeneration == pending.Generation;
                for (int r = 1; r <= selfRepeats; r++)
                {
                    repeatSession.ScheduleContact(ProjectileRuntime.Time(now + step * r), Current, () =>
                    {
                        double when = ProjectileWorldTime(player);
                        var repeatFrom = m.Walk.Position(when);
                        var repeatAim = !pending.Target.Dead && MinionMayTarget(pending.Target)
                            ? pending.Target.Walk.Position(when) : pending.Aim;
                        LaunchCompanionProjectileLocked(player, comp, effect, attack, projectile, repeatFrom, repeatAim,
                            when, pending.UseOffHand, sequence: pending.Sequence);
                    });
                }
            }
            return launched;
        }

        // 9. Area / Nova / Slam / Rain hits (+ Ground effect)
        if (effect is not (4722 or 1511) && attack.AreaRadius > 0)
        {
            var center = attack.AreaAtSelf ? m.Walk.Position(now) : pending.Aim;
            if (!attack.AreaAtSelf && effect != 66 && !pending.Target.Dead && MinionMayTarget(pending.Target))
                center = pending.Target.Walk.Position(now);
            ApplyCompanionAreaDamageLocked(player, comp, effect, attack, center, attack.AreaRadius, now, pending.UseOffHand,
                sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            int areaRepeats = CompanionContactRepeats(player, comp, effect, attack);
            if (areaRepeats > 0 && CompanionProjectileSessionLocked(player, now) is { } repeatSession)
            {
                double step = Math.Max(0.05, attack.Seconds);
                m.BusyUntil = Math.Max(m.BusyUntil + step * areaRepeats, now + step * areaRepeats);
                bool Current() => CompanionContactCurrent(player, repeatSession, comp)
                    && m.ActionGeneration == pending.Generation;
                for (int r = 1; r <= areaRepeats; r++)
                {
                    repeatSession.ScheduleContact(ProjectileRuntime.Time(now + step * r), Current, () =>
                    {
                        double when = ProjectileWorldTime(player);
                        var repeatCenter = attack.AreaAtSelf ? m.Walk.Position(when)
                            : effect != 66 && !pending.Target.Dead && MinionMayTarget(pending.Target)
                                ? pending.Target.Walk.Position(when) : pending.Aim;
                        ApplyCompanionAreaDamageLocked(player, comp, effect, attack, repeatCenter, attack.AreaRadius, when,
                            pending.UseOffHand, sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
                        repeatSession.Enqueue(() => PublishMinionOutcomes(player));
                    });
                }
            }
            if (!m.Dead && !comp.Closed && SkillsFor(player).EffectId(effect) == "EarthquakeAltMercenary")
                ScheduleCompanionEarthquakeLocked(player, comp, pending, center, now);
            if (SkillsFor(player).EffectId(effect) == "VaalReapMercenary"
                && NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is { } reap)
                PlaceCompanionBloodGroundLocked(player, comp, effect, center, attack.AreaRadius,
                    Stat.BaseSecondarySkillEffectDuration, SkillDurationModifiers.Kinds.Vaal | SkillDurationModifiers.Kinds.Secondary,
                    defaultArt: 4, linger: reap.GetValueOrDefault(Stat.BloodGroundLeavingAreaLastsForMs) / 1000d);
            else if (attack.Ground is { } areaGround)
                AddCompanionGroundLocked(comp, effect, UnscaledBaseAttack(comp, effect, pending.Skill.Attack), center, Math.Max(attack.AreaRadius, areaGround.Radius), areaGround.Seconds, now);
            return false;
        }

        // 10. Direct Single-Target / Chaining / Multi-hit attack or spell
        var target = pending.Target;
        // Lightning Strike's bolts leave the weapon as it swings, whether the strike lands or not (Game.LightningStrike).
        bool flamebolt = effect == 1511;
        bool swingVolley = !flamebolt && SkillPoisonStats.ActiveSkillId(effect) == "lightning_strike"
            && StrikeFollowUpLocked(player, comp, pending, target, target.Dead ? pending.Aim : target.Walk.Position(now), now);
        if (target.Dead || target.Life == 0 || !MinionMayTarget(target)
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(pending.TargetId), target))
            return flamebolt && StrikeFollowUpLocked(player, comp, pending, target, pending.Aim, now);

        var offence = EvaluateForEffectLocked(player, comp, effect, attack, target, now, pending.UseOffHand);
        int hits = Math.Clamp(offence.Attack.Hits, 1, 4);
        bool anyHit = false, strikeFollowUp = swingVolley;
        var struckAt = target.Walk.Position(now);
        for (int h = 0; h < hits && !target.Dead && target.Life > 0; h++)
        {
            bool hadColdAilment = effect == 290 && CompanionHasColdAilment(target, now);
            double previousFlinch = target.FlinchUntil;
            if (!CommitCompanionSingleHitLocked(player, comp, pending.TargetId, target, offence, now, isProjectile: attack.Ranged && !flamebolt,
                sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert)) continue;
            anyHit = true;
            if (!target.Dead && target.FlinchUntil > Math.Max(now, previousFlinch))
                ReleaseCompanionBoneshatterPulse(player, comp, pending, target.FlinchUntil - now, struckAt, now);
            if (!swingVolley && !flamebolt) strikeFollowUp |= StrikeFollowUpLocked(player, comp, pending, target, struckAt, now, hadColdAilment);
        }
        if (anyHit && effect == 4722) StartCompanionStaticStrikeLocked(player, comp, pending, now);
        if (flamebolt)
            strikeFollowUp = StrikeFollowUpLocked(player, comp, pending, target, struckAt, now, landedMelee: anyHit);

        if (anyHit && !attack.Spell && !attack.Ranged && !attack.Secondary)
            GainCompanionTraumaLocked(player, comp, effect, now);
        // Chaining skills without projectile (e.g., Arc): chain to nearby distinct hostiles
        var catalog = SkillsFor(player);
        if (anyHit && !strikeFollowUp && !catalog.IsMelee(effect) && !catalog.IsProjectile(effect)
            && (catalog.HasType(effect, "Chains") || offence.AdditionalChains > 0))
        {
            var nativeStats = GolemData.TrySkill(catalog, effect, comp.SkillLevel, out var ns) ? ns.Item2 : null;
            int chains = Math.Clamp((nativeStats?.GetValueOrDefault(Stat.NumberOfChains) ?? 0)
                + offence.AdditionalChains + (catalog.HasType(effect, "Chains") ? 3 : 0), 0, 12);
            if (chains > 0)
            {
                var hitSet = new HashSet<uint> { pending.TargetId };
                var chainFrom = target.Walk.Position(now);
                for (int c = 0; c < chains; c++)
                {
                    (uint Id, SpawnedMonster Monster, (int X, int Y) At)? next = null;
                    double bestD = double.MaxValue;
                    foreach (var (eid, enemy) in player.Area.MonstersNear(chainFrom, 38))
                    {
                        if (hitSet.Contains(eid) || !MinionMayTarget(enemy)) continue;
                        var eat = enemy.Walk.Position(now);
                        double d = Dist(chainFrom, eat);
                        if (d <= 35 && d < bestD) { bestD = d; next = (eid, enemy, eat); }
                    }
                    if (next is not { } chained) break;
                    hitSet.Add(chained.Id);
                    var chainOff = EvaluateForEffectLocked(player, comp, effect, attack, chained.Monster, now, pending.UseOffHand);
                    CommitCompanionSingleHitLocked(player, comp, chained.Id, chained.Monster, chainOff, now, isProjectile: false,
                        sequence: pending.Sequence);
                    chainFrom = chained.At;
                }
            }

        }

        if (attack.Ground is { } ground)
            AddCompanionGroundLocked(comp, effect, UnscaledBaseAttack(comp, effect, pending.Skill.Attack), target.Walk.Position(now), ground.Radius, ground.Seconds, now);

        return false;
    }

    // ---- Self-Buffs, Ally Target Buffs, Warcries, Guards, Curses, Traps, Strikes, Summons, Projectiles, AoE ------------------

    /// <summary>Hot-path-cheap <see cref="GameEvents.PlayerStatSources"/> contributor: adds active Mercenary ally-target
    /// buffs (e.g. Bastion's Prismplate <c>armour_%_applies_to_fire_cold_lightning_damage</c>, Impenetrable Bastion,
    /// Taste of Blood, Brutal Teachings, Trarthan Agility). Lock-free O(1) zero-allocation snapshot read.</summary>
    Dictionary<uint, int> WithCompanionAllyBuffStats(Player player, Dictionary<uint, int> sources)
    {
        if (player.PlayerLife == 0 || !playerAllyBuffs.TryGetValue(player, out var holder))
            return sources;
        var grants = holder.Snapshot();
        if (grants.Length == 0) return sources;
        var area = player.Area;
        double now = AreaTime(player);
        for (int i = 0; i < grants.Length; i++)
        {
            var g = grants[i];
            if (g.Area != area || g.Until <= now) continue;
            StatsChangeIn(g.Until - now);
            // Only the strongest active copy per BuffRow applies (first on ties).
            bool superseded = false;
            for (int j = 0; j < grants.Length; j++)
            {
                if (j == i) continue;
                var other = grants[j];
                if (other.Area != area || other.Until <= now || other.BuffRow != g.BuffRow) continue;
                if (other.Strength > g.Strength || (other.Strength == g.Strength && j < i))
                {
                    superseded = true;
                    break;
                }
            }
            if (superseded) continue;
            foreach (var (key, value) in g.Stats)
                if (value != 0)
                    sources[key] = ActorScale.Add(key, sources.GetValueOrDefault(key), value);
        }
        return sources;
    }

    static bool HasActiveAllyBuff(CompanionRuntime comp, int effect, double now)
    {
        for (int i = 0; i < comp.IssuedAllyBuffs.Count; i++)
            if (comp.IssuedAllyBuffs[i].Effect == effect && now < comp.IssuedAllyBuffs[i].Until - 0.5)
                return true;
        return false;
    }

    void ExpireCompanionAllyBuffsLocked(Player player, CompanionRuntime comp, double now, ref HashSet<Player>? refresh)
    {
        if (comp.IssuedAllyBuffs.Count == 0) return;
        for (int i = comp.IssuedAllyBuffs.Count - 1; i >= 0; i--)
        {
            var b = comp.IssuedAllyBuffs[i];
            bool alive = !b.Recipient.Closed && !b.Recipient.LeavingArea
                && b.Recipient.PlayerLife > 0 && b.Recipient.Area == b.Area
                && (b.IsGuardAlly ? HasActiveAllyQuickGuard(b.Recipient, b.SourceEntityId, now) : now < b.Until);
            if (alive) continue;
            comp.IssuedAllyBuffs.RemoveAt(i);
            RemoveAllyBuffGrantLocked(b, ref refresh);
        }
    }

    void ClearCompanionAllyBuffsLocked(Player player, CompanionRuntime comp, ref HashSet<Player>? refresh)
    {
        if (comp.IssuedAllyBuffs.Count == 0) return;
        for (int i = comp.IssuedAllyBuffs.Count - 1; i >= 0; i--)
        {
            var b = comp.IssuedAllyBuffs[i];
            comp.IssuedAllyBuffs.RemoveAt(i);
            RemoveAllyBuffGrantLocked(b, ref refresh);
        }
    }

    void RemoveAllyBuffGrantLocked(ActiveAllyBuff grant, ref HashSet<Player>? refresh)
    {
        if (grant.IsGuardAlly)
        {
            double at = grant.Recipient.Closed ? grant.Area.Time : AreaTime(grant.Recipient);
            if (ClearAllyQuickGuard(grant.Recipient, grant.SourceEntityId, at)
                && !grant.Recipient.Closed && grant.Recipient.Area == grant.Area)
            {
                InvalidatePlayerStatSources(grant.Recipient);
                (refresh ??= []).Add(grant.Recipient);
            }
            return;
        }
        if (playerAllyBuffs.TryGetValue(grant.Recipient, out var holder))
            holder.Remove(grant.SourceEntityId, grant.Effect, grant.Tag);
        if (!grant.Recipient.Closed && grant.Recipient.Area == grant.Area)
        {
            grant.Area.Buffs.Clear(grant.Recipient.Id, grant.BuffRow, grant.SourceEntityId, tag: grant.Tag);
            InvalidatePlayerStatSources(grant.Recipient);
            (refresh ??= []).Add(grant.Recipient);
        }
    }

    bool PurgeReceivedAllyBuffsLocked(Player player)
    {
        if (!playerAllyBuffs.TryGetValue(player, out var holder)) return false;
        var cleared = holder.ClearAll();
        if (cleared.Length == 0) return false;
        foreach (var g in cleared)
            if (g.Area == player.Area)
                player.Area.Buffs.Clear(player.Id, g.BuffRow, g.SourceEntityId, tag: g.Tag);
        InvalidatePlayerStatSources(player);
        return true;
    }

    void PurgeReceivedAllyBuffs(Player player)
    {
        bool purged;
        using (ProjectileMutation(player))
            purged = PurgeReceivedAllyBuffsLocked(player);
        if (purged && !player.Closed && !player.LeavingArea && player.PlayerLife > 0)
        {
            MarkPlayerStats(player, PlayerStatStep.Sources);
            RecomputePoolsAndSpeed(player);
        }
    }

    static bool HasCompanionAllyAura(ActiveCompanion? companion, uint entityId, out bool hasKingmaker)
    {
        if (companion is null || companion.EntityId != entityId)
        {
            hasKingmaker = false;
            return false;
        }
        var km = companion.KingmakerAura;
        hasKingmaker = km.Fortify > 0 || km.Culling || km.CritMulti > 0 || km.Iir > 0;
        return companion.ActionSpeedFloorAura || companion.PerquilsToeAura || hasKingmaker;
    }

    static void NotifyCompanionAllyAurasChanged(Player player, bool fortificationChanged = false)
    {
        if (!player.Closed && !player.LeavingArea)
        {
            PresentNearby(player);
            if (fortificationChanged)
            {
                MarkPlayerStats(player, PlayerStatStep.Sources);
                ProjectilesFor(player).EnqueueLater(() => SendFortification(player));
            }
        }
        if (player.Instance is { } instance)
            foreach (var peer in instance.PlayersExcept(player.Id))
            {
                PresentNearby(peer);
                if (fortificationChanged)
                {
                    MarkPlayerStats(peer, PlayerStatStep.Sources);
                    ProjectilesFor(peer).EnqueueLater(() => SendFortification(peer));
                }
            }
    }

    static readonly RuleTable<SpawnedMonster, CompanionRuntime> DirectCompanionKills = new();
    const int CompanionGravebindRadius = 40;

    void OnCompanionGravebindKill(KillContext kill)
    {
        var player = kill.Player;
        if (player.Closed || player.LeavingArea || !companions.TryGetValue(player, out var comp) || comp.Closed) return;
        var m = comp.Monster;
        if (m.Dead || m.Life == 0 || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(comp.EntityId), m)) return;
        if (DirectCompanionKills.TryGetValue(kill.Monster, out var direct) && ReferenceEquals(direct, comp)) return;
        double now = AreaTime(player);
        if (m.Effects[Stat.LocalDisplayEnemiesKilledNearbyCountAsBeingKilledByYou] == 0
            || Dist(m.Walk.Position(now), kill.At) > CompanionGravebindRadius) return;
        int legacyChance = m.Effects[Stat.ScorchedEnemiesExplodeOnDeathFor8PctLifeAsFireDegenChance];
        if (legacyChance > 0) TryTriggerLegacyOfFuryBurnLocked(player, kill.Monster, legacyChance, now);
        TryStealCompanionRareModsLocked(player, comp, kill.Monster, m.Effects, AreaRng(player), now);
    }

    static void RefreshAllyBuffRecipientsOutsideLock(HashSet<Player>? recipients, Player? directPlayer = null)
    {
        if (recipients is null) return;
        foreach (var r in recipients)
        {
            if (r.Closed || r.LeavingArea || r.PlayerLife == 0) continue;
            if (directPlayer is null || ReferenceEquals(r, directPlayer))
            {
                MarkPlayerStats(r, PlayerStatStep.Sources);
                RecomputePoolsAndSpeed(r);
            }
            else
            {
                EnqueueAllyBuffRecipientRefresh(r);
            }
        }
    }

    static void EnqueueAllyBuffRecipientsRefresh(HashSet<Player>? recipients)
    {
        if (recipients is null) return;
        foreach (var r in recipients)
            EnqueueAllyBuffRecipientRefresh(r);
    }

    static void EnqueueAllyBuffRecipientRefresh(Player recipient)
    {
        if (recipient.Closed || recipient.LeavingArea || recipient.PlayerLife == 0) return;
        ProjectilesFor(recipient).Enqueue(() =>
        {
            if (recipient.Closed || recipient.LeavingArea || recipient.PlayerLife == 0) return Task.CompletedTask;
            MarkPlayerStats(recipient, PlayerStatStep.Sources);
            RecomputePoolsAndSpeed(recipient);
            return Task.CompletedTask;
        });
    }

    void ExecuteCompanionAllyBuffLocked(Player player, CompanionRuntime comp, int effect,
        MercenaryTables.AllyBuffSpec spec, MonsterSkillUse use, double now, ref HashSet<Player>? allyStatRefresh,
        Player? singleRecipient = null)
    {
        var catalog = SkillsFor(player);
        comp.SupportStatsByEffect.TryGetValue(effect, out var supp);
        int durInc = comp.Computed.StatValues.GetValueOrDefault(Stat.SkillEffectDurationPlusPct)
            + (supp?.GetValueOrDefault(Stat.SkillEffectDurationPlusPct) ?? 0);
        int durMore = supp?.GetValueOrDefault(Stat.SupportReducedDurationSkillEffectDurationPlusPctFinal) ?? 0;
        double baseDuration = use.Seconds > 0 ? use.Seconds : 8.0;
        double duration = Math.Clamp(baseDuration * Math.Max(0.2, 1.0 + durInc / 100.0) * Math.Max(0.2, 1.0 + durMore / 100.0), 1.0, 60.0);

        var buffStats = new Dictionary<uint, int>(spec.FixedStats);
        Dictionary<uint, int>? nativeStats = null;
        if (spec.SkillStatKeys.Length > 0 || spec.IsGuardAlly)
            nativeStats = GolemData.TrySkill(catalog, effect, comp.SkillLevel, out var ns) ? ns.Item2 : null;
        if (nativeStats is not null)
        {
            foreach (uint key in spec.SkillStatKeys)
                if (nativeStats.TryGetValue(key, out int val) && val != 0)
                    buffStats[key] = val;
        }

        int guardAbsorbPct = 75;
        int guardAbsorbLimit = 500;
        if (spec.IsGuardAlly)
        {
            int rawPct = use.Stats.GetValueOrDefault(Stat.QuickGuardDamageAbsorbedPct);
            if (rawPct <= 0) rawPct = nativeStats?.GetValueOrDefault(Stat.QuickGuardDamageAbsorbedPct) ?? 0;
            guardAbsorbPct = Math.Clamp(rawPct > 0 ? rawPct : 75, 1, 100);
            int rawLimit = use.Stats.GetValueOrDefault(Stat.QuickGuardDamageAbsorbLimit);
            if (rawLimit <= 0) rawLimit = nativeStats?.GetValueOrDefault(Stat.QuickGuardDamageAbsorbLimit) ?? 500;
            guardAbsorbLimit = Math.Max(100, rawLimit);
        }

        var here = comp.Monster.Walk.Position(now);
        var recipients = new List<Player>();
        if (singleRecipient is not null)
        {
            if (!singleRecipient.Closed && !singleRecipient.LeavingArea && singleRecipient.PlayerLife > 0)
                recipients.Add(singleRecipient);
        }
        else
        {
            if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0
                && (spec.Radius <= 0 || Dist(here, player.Walk.Position(now)) <= spec.Radius))
                recipients.Add(player);
            if (spec.Radius > 0 && player.Instance is not null)
            {
                foreach (var peer in player.Frames.Players())
                {
                    if (ReferenceEquals(peer, player) || peer.Closed || peer.LeavingArea || peer.PlayerLife == 0) continue;
                    if (Dist(here, peer.Walk.Position(now)) <= spec.Radius)
                        recipients.Add(peer);
                }
            }
        }

        foreach (var recipient in recipients)
        {
            if (spec.IsGuardAlly)
            {
                if (!StartAllyQuickGuard(recipient, comp.EntityId, guardAbsorbPct, guardAbsorbLimit, duration, now))
                    continue;
                for (int i = comp.IssuedAllyBuffs.Count - 1; i >= 0; i--)
                {
                    var old = comp.IssuedAllyBuffs[i];
                    if (ReferenceEquals(old.Recipient, recipient) && old.Effect == effect)
                        comp.IssuedAllyBuffs.RemoveAt(i);
                }
                double guardUntil = AllyQuickGuardUntil(recipient, comp.EntityId, now) ?? (now + duration);
                comp.IssuedAllyBuffs.Add(new ActiveAllyBuff(recipient, player.Area, comp.EntityId, effect, spec.BuffRow, 0,
                    EmptyAllyBuffStats, guardUntil, IsGuardAlly: true));
                InvalidatePlayerStatSources(recipient);
                (allyStatRefresh ??= []).Add(recipient);
                continue;
            }
            for (int i = comp.IssuedAllyBuffs.Count - 1; i >= 0; i--)
            {
                var old = comp.IssuedAllyBuffs[i];
                if (!ReferenceEquals(old.Recipient, recipient) || old.Effect != effect) continue;
                comp.IssuedAllyBuffs.RemoveAt(i);
                RemoveAllyBuffGrantLocked(old, ref allyStatRefresh);
            }
            ushort tag = recipient.NextBuff++;
            var grant = new ActiveAllyBuff(recipient, player.Area, comp.EntityId, effect, spec.BuffRow, tag, buffStats,
                now + duration, Strength: AllyBuffStrength(buffStats));
            comp.IssuedAllyBuffs.Add(grant);
            playerAllyBuffs.GetOrCreateValue(recipient).Add(grant);
            var wireBuff = global::BuffRows.Spec(spec.BuffRow, comp.EntityId, buffStats, duration, tag: tag);
            player.Area.Buffs.Set(recipient.Id, wireBuff);
            InvalidatePlayerStatSources(recipient);
            (allyStatRefresh ??= []).Add(recipient);
        }

        if (spec.AffectsSelf && (buffStats.Count > 0 || spec.BuffRow > 0))
        {
            for (int i = comp.ActiveSelfBuffs.Count - 1; i >= 0; i--)
            {
                var old = comp.ActiveSelfBuffs[i];
                if (old.Effect != effect) continue;
                comp.ActiveSelfBuffs.RemoveAt(i);
                if (old.BuffRow > 0)
                    player.Area.Buffs.Clear(comp.EntityId, old.BuffRow, comp.EntityId, tag: old.Tag);
            }
            ushort selfTag = player.NextBuff++;
            comp.ActiveSelfBuffs.Add(new ActiveSelfBuff(effect, spec.BuffRow, selfTag, buffStats, now + duration));
            RebuildCompanionBuffStatsLocked(comp);
            player.Area.Buffs.Set(comp.EntityId, global::BuffRows.Spec(spec.BuffRow, comp.EntityId, buffStats, duration, tag: selfTag));
        }
    }

    static bool MercenaryGuardRecipient(Player owner, Player ally, (int X, int Y) from, double range, double now) =>
        ally.PlayerLife > 0 && ally.PlayerMaxLife > 0 && !ally.Closed && !ally.LeavingArea
        && ReferenceEquals(ally.Area, owner.Area) && Dist(from, ally.Walk.Position(now)) <= range;

    static Player? SelectMercenaryGuardRecipient(Player owner, uint entityId, (int X, int Y) from, double range, double now) =>
        (owner.Instance?.PlayersExcept(owner.Id) ?? []).Prepend(owner)
            .Where(ally => MercenaryGuardRecipient(owner, ally, from, range, now) && CanApplyAllyQuickGuard(ally, entityId, now))
            .MinBy(ally => ((double)ally.PlayerLife / ally.PlayerMaxLife, Dist(from, ally.Walk.Position(now)), ally.Id));

    void ExecuteCompanionSelfSkillLocked(Player player, CompanionRuntime comp, int effect, MonsterSkillUse use, double now,
        ref HashSet<Player>? allyStatRefresh)
    {
        var m = comp.Monster;
        var catalog = SkillsFor(player);
        if (effect == 12136)
        {
            if (TryStartMercenaryFlameLinkLocked(player, m, now, out double seconds))
                SetCompanionSelfBuffLocked(player, comp, effect, 0, new Dictionary<uint, int>(), seconds, now);
            return;
        }
        if (effect == 11475)
        {
            if (CompanionProjectileSessionLocked(player, now) is { } session
                && NativeMonsterSkillStats(catalog, effect, m.Level) is { } steelNative)
            {
                var steel = CompanionSkillStats(comp, effect, steelNative);
                DetonateCalledImpales(session, m.Walk.Position(now), m.Effects.Stats,
                    key => ActorScale.Add(key, steel.GetValueOrDefault(key), m.Effects[key]), playerKill: false);
            }
            return;
        }
        if (MercenaryTables.AllyBuffOf(catalog.EffectId(effect)) is { } allySpec)
        {
            ExecuteCompanionAllyBuffLocked(player, comp, effect, allySpec, use, now, ref allyStatRefresh);
            return;
        }
        if (effect == 11985 && NativeMonsterSkillStats(catalog, effect, m.Level) is { } cry)
            use = BattlemagesCryBuff(player, comp, CompanionSkillStats(comp, effect, cry), m.Walk.Position(now), use, now);
        double duration = use.Seconds > 0 ? use.Seconds : 2.0;
        // Abyssal Cry carries its enemy movement penalty on the skill, not on the caster.
        if ((use.Stats.Count > 0 || use.BuffRow > 0)
            && !use.Stats.ContainsKey(Stat.AbyssalCryMovementVelocityPlusPctPerOneHundredNearbyEnemies))
            SetCompanionSelfBuffLocked(player, comp, effect, use.BuffRow, use.Stats, duration, now);

        // Guard skill (Molten Shell / Steelskin): absorb incoming hit damage into temporary guard pool
        if (catalog.HasType(effect, "Guard") || use.Stats.ContainsKey(Stat.MoltenShellDamageAbsorbedPct))
        {
            int absorbPct = Math.Clamp(use.Stats.GetValueOrDefault(Stat.MoltenShellDamageAbsorbedPct), 50, 80);
            int armourLimitPct = use.Stats.GetValueOrDefault(Stat.MoltenShellDamageAbsorbLimitPctOfArmour);
            int maxAbsorb = use.Stats.GetValueOrDefault(Stat.MoltenShellMaxDamageAbsorbed);
            int armour = (int)Math.Clamp(Math.Round(CompanionArmour(m.Effects, comp.ShieldPool.Current == 0)), 0, int.MaxValue);
            int pool = use.Stats.ContainsKey(Stat.MoltenShellDamageAbsorbLimitPctOfArmour)
                ? (int)Math.Min(Math.Max(0, maxAbsorb), (long)armour * Math.Max(0, armourLimitPct) / 100)
                : Math.Max(300, (int)(m.MaxLife * 0.25));
            comp.GuardPoolRemaining = pool;
            comp.GuardAbsorbPct = absorbPct;
            comp.GuardUntil = now + duration;
        }


        if (catalog.EffectId(effect) is ("VaalVitalityMercenary" or "VaalGraceMercenary")
            && NativeMonsterSkillStats(catalog, effect, m.Level) is { } auraStats)
        {
            bool grace = effect == 1993;
            var own = CompanionSkillStats(comp, effect, auraStats);
            int Own(uint stat) => own.GetValueOrDefault(stat);
            int radius = NonPlayerSkillRadius(player, AuraCatalog.BaseRadius, own, spell: true, effect, m.Effects.Stats);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), k => m.Effects[k], Own,
                SkillDurationModifiers.Kinds.Vaal);
            uint stat = grace ? Stat.ChanceToEvadeAttacksPct : Stat.LifeRegenerationRatePerMinutePct;
            int amount = Own(stat);
            if (radius > 0 && seconds > 0 && amount > 0)
            {
                comp.VaalVitalityAura = new PlayerMinions.Aura(grace ? "VaalGrace" : "VaalVitality",
                    grace ? global::BuffRows.Find("vaal_aura_dodge") : global::BuffRows.Find("vaal_aura_life_regen"), radius, [(stat, amount)])
                {
                    SharesWithAllies = true,
                    AffectsSource = true,
                    OwnAuraEffectPct = m.Effects[Stat.NonCurseAuraEffectPlusPct] + m.Effects[Stat.AuraEffectPlusPct]
                        + own.GetValueOrDefault(Stat.NonCurseAuraEffectPlusPct)
                        + own.GetValueOrDefault(Stat.AuraEffectPlusPct),
                };
                comp.VaalVitalityEnds = now + seconds;
                if (player.Companion is { } owner && owner.EntityId == comp.EntityId)
                    PublishCompanionAuras(player, comp, owner, now);
            }
        }

        if (catalog.EffectId(effect) == "WitheringStepMercenary"
            && NativeMonsterSkillStats(catalog, effect, m.Level) is { } slither)
        {
            comp.SupportStatsByEffect.TryGetValue(effect, out var support);
            int Own(uint k) => slither.GetValueOrDefault(k) + (support?.GetValueOrDefault(k) ?? 0);
            int Get(uint k) => ActorScale.Saturate((long)Own(k) + m.Effects[k]);
            int radius = SkillArea.Radius(WitheringStepBaseRadius, Get, spell: true);
            double baseSeconds = SkillDurationModifiers.Seconds(slither.GetValueOrDefault(Stat.ActiveSkillWitheredBaseDurationMs),
                k => m.Effects[k], Own);
            double seconds = WitherDurationSeconds(baseSeconds, Get);
            comp.WitheringStepTargets.Clear();
            comp.WitheringStep = (now + duration, radius, slither.GetValueOrDefault(Stat.SlitherWitherStacks), seconds);
            ApplyCompanionWitheringStepLocked(player, comp, now);
        }

        // Warcry: taunt nearby enemies, and grant Endurance charges for Enduring Cry
        if (catalog.IsWarcry(effect))
        {
            var native = NativeMonsterSkillStats(catalog, effect, m.Level);
            comp.SupportStatsByEffect.TryGetValue(effect, out var crySupport);
            int CryStat(uint key) => ActorScale.Add(key, m.Effects[key],
                (native?.GetValueOrDefault(key) ?? 0) + (crySupport?.GetValueOrDefault(key) ?? 0));
            bool intimidates = (native?.GetValueOrDefault(Stat.EnemiesTauntedByYourWarciesAreIntimidated) ?? 0) != 0;
            var here = m.Walk.Position(now);
            int power = 0;
            if (player.Companion is { } ac && ac.EntityId == comp.EntityId)
            {
                foreach (var (_, enemy) in player.Area.MonstersNear(here, 45))
                {
                    if (!MinionMayTarget(enemy) || Dist(here, enemy.Walk.Position(now)) > 45) continue;
                    power += WarcryPower(enemy.Rarity);
                    if (TryApplyCompanionTauntLocked(player, ac, enemy, now, extraChancePct: 100) && intimidates)
                        ApplyIntimidateLocked(enemy, now, now + FlaskGrounds.TauntSeconds / enemy.RecipientDebuffRate,
                            m.Effects[Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct], key => m.Effects[key]);
                }
            }
            if (effect == 4827 && comp.Computed.Weapons.MainHand is { } weapon && native is not null)
                GrantCompanionRallyingCryLocked(player, comp.EntityId, m, weapon.LocalDamage,
                    CompanionSkillStats(comp, effect, native), here, now);
            if (native is not null && native.ContainsKey(Stat.AbyssalCryMovementVelocityPlusPctPerOneHundredNearbyEnemies))
            {
                int radius = SkillArea.Radius(38, CryStat, spell: false);
                var targets = player.Area.MonstersNear(here, radius).Where(pair =>
                    MinionMayTarget(pair.Value) && Dist(here, pair.Value.Walk.Position(now)) <= radius).ToArray();
                int slow = -native.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct)
                    - native.GetValueOrDefault(Stat.AbyssalCryMovementVelocityPlusPctPerOneHundredNearbyEnemies) * targets.Length / 100;
                foreach (var (_, enemy) in targets)
                    ApplyAbyssalHinderLocked(enemy, now, duration, slow);
            }
            if (catalog.EffectId(effect) == "IntimidatingCryMercenary")
                comp.IntimidatingExerts = Math.Max(0, native?.GetValueOrDefault(Stat.SkillEmpowersNextXMeleeAttacks) ?? 0);
            if (native is not null && native.GetValueOrDefault(Stat.InfernalCryPctMaxLifeAsFireOnDeath) > 0)
            {
                IReadOnlyDictionary<uint, int> infernalOwn = native;
                if (crySupport is { Count: > 0 })
                {
                    var merged = new Dictionary<uint, int>(native);
                    foreach (var (k, v) in crySupport)
                        merged[k] = ActorScale.Add(k, merged.GetValueOrDefault(k), v);
                    infernalOwn = merged;
                }
                int radius = SkillArea.Radius(45, CryStat, spell: false);
                ApplyInfernalCryDebuffLocked(player, 0, effect, infernalOwn, here, radius, now, m);
                GrantCompanionInfernalCryLocked(player, m, infernalOwn, here, radius, now);
            }
            if (effect == 4836 && native is not null && CryStat(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) == 0)
                GrantInspiringCryLocked(player, comp.EntityId, native, here, SkillArea.Radius(45, CryStat, spell: false), now, duration);
            if (catalog.EffectId(effect)?.Contains("EnduringCry", StringComparison.OrdinalIgnoreCase) == true)
            {
                int additional = use.Stats.GetValueOrDefault(Stat.EnduringCryGrantsXAdditionalEnduranceCharges);
                GrantMonsterChargeLocked(player.Area, comp.EntityId, m, ChargeType.Endurance, now, power / 5 + additional,
                    allowFriendly: true);
            }
        }

        // Rally charge skills (MassFrenzy / MassPower)
        if (use.RallyCharge is ChargeType rally && use.RallyCount > 0)
        {
            GrantMonsterChargeLocked(player.Area, comp.EntityId, m, rally, now, use.RallyCount, allowFriendly: true);
            GrantNearbyChargesLocked(player, m.Walk.Position(now), now, effect == 1603 ? use.Radius : 45,
                new(rally, use.RallyCount, catalog.EffectId(effect) ?? "mercenary rally"), includeOwner: true, exceptFighter: comp.EntityId);
        }
    }

    void ExecuteCompanionCurseLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        MonsterSkillUse use, double now)
    {
        var catalog = SkillsFor(player);
        int effect = pending.Skill.Effect;
        string? canonical = MercenaryTables.CanonicalCurseName(catalog.EffectId(effect));
        var center = !pending.Target.Dead && MinionMayTarget(pending.Target)
            ? pending.Target.Walk.Position(now) : pending.Aim;

        // Bane: deals area damage in addition to hexing
        if (!pending.ScaledAttack.Damage.IsZero)
        {
            double dmgRadius = pending.ScaledAttack.AreaRadius > 0 ? pending.ScaledAttack.AreaRadius : 22;
            ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack with { Use = null }, center, dmgRadius, now, false);
        }

        if (canonical is null) return;
        bool isMark = CurseCatalog.All.TryGetValue(canonical, out var def) && def.Mark;
        var rawStats = GolemData.TrySkill(catalog, effect, comp.SkillLevel, out var ns) ? ns.Item2 : new Dictionary<uint, int>(use.Stats);

        if (isMark)
        {
            if (!pending.Target.Dead && MinionMayTarget(pending.Target))
                ScriptedAllyApplyCurseLocked(player, comp.EntityId, pending.Target, pending.ScaledAttack.SkillId,
                    canonical, rawStats, now, comp.Computed.StatValues);
        }
        else
        {
            double radius = SkillArea.Radius(22, k => rawStats.GetValueOrDefault(k)
                + comp.Computed.StatValues.GetValueOrDefault(k), spell: true);
            foreach (var (_, enemy) in player.Area.MonstersNear(center, radius + 4))
            {
                if (!MinionMayTarget(enemy)) continue;
                if (Dist(center, enemy.Walk.Position(now)) <= radius + Math.Max(0, LivingCollision.Size(enemy)))
                    ScriptedAllyApplyCurseLocked(player, comp.EntityId, enemy, pending.ScaledAttack.SkillId,
                        canonical, rawStats, now, comp.Computed.StatValues);
            }
        }
    }

    static void ExecuteCompanionSummonLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        SkillCatalog.MonsterSummonInfo summon, double now)
    {
        int effect = pending.Skill.Effect;
        var at = !pending.Target.Dead && MinionMayTarget(pending.Target)
            ? pending.Target.Walk.Position(now) : pending.Aim;
        // Place totem/summon slightly beside target/companion
        var here = comp.Monster.Walk.Position(now);
        var placeAt = ((here.X + at.X) / 2, (here.Y + at.Y) / 2);

        if (effect == 11829)
        {
            QueueCompanionBindingRelicsLocked(player, comp, summon, here, now);
            return;
        }

        if (effect == 5160)
        {
            QueueCompanionBallistaFormationLocked(player, comp, pending, summon, now);
            return;
        }

        if (SkillsFor(player).EffectId(effect) == "DecoyTotemMercenary")
        {
            comp.SupportStatsByEffect.TryGetValue(effect, out var support);
            int decoyLimit = Math.Max(1, summon.Limit) + Math.Max(0, comp.Monster.Effects[Stat.BaseNumberOfTotemsAllowed]
                + (support?.GetValueOrDefault(Stat.BaseNumberOfTotemsAllowed) ?? 0));
            ProjectilesFor(player).Enqueue(() => CreateMercenaryDecoyTotem(player, comp.EntityId, comp.Monster,
                effect, summon.Variety, placeAt, decoyLimit, support));
            return;
        }

        // A timed offering needs the summoned minion's own defensive and action stats.
        if (effect == 1289 && Monsters.Find(summon.Variety.ToString()) is { Supported: true } minion)
        {
            if (CompanionProjectileSessionLocked(player, now) is not { } session) return;
            bool Current() => CompanionContactCurrent(player, session, comp);
            session.EnqueueLater(async () =>
            {
                for (int n = 0; n < Math.Max(1, summon.Count) && Current(); n++)
                {
                    var at = player.Layout.Near(placeAt);
                    await SpawnMonster(player, minion, comp.Monster.Level, MonsterRarity.Normal, at.X, at.Y, friendly: true,
                        nonBlocking: true, ownedCurrent: Current,
                        extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: true),
                        ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                        owned: (id, body) =>
                        {
                            ApplyCompanionMinionLuminaryMore(player, comp, body);
                            foreach (var (key, previous) in comp.WeaponFighters)
                                if (!CompanionFiringTotemAlive(player, previous)) comp.WeaponFighters.Remove(key);
                            var existing = comp.WeaponFighters.Where(pair => pair.Value.Variety == minion
                                && CompanionFiringTotemAlive(player, pair.Value))
                                .OrderBy(pair => pair.Key).ToArray();
                            foreach (var (key, old) in existing.Take(Math.Max(0, existing.Length + 1 - Math.Max(1, summon.Limit))))
                            {
                                comp.WeaponFighters.Remove(key);
                                if (RetireCompanionSentinelLocked(player, key, old))
                                    player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(key), null,
                                        WorldId: key, RemovesObject: true));
                            }
                            body.SummonerId = comp.EntityId;
                            body.NoRewards = true;
                            body.ExpiresAt = AreaTime(player) + summon.Lifetime;
                            comp.WeaponFighters[id] = body;
                        });
                }
                await PublishMinionOutcomes(player);
            });
            return;
        }

        MonsterAttack bodyAttack;
        if (summon.Effect >= 0 && Monsters.Find(summon.Variety.ToString()) is { } bodyVar
            && BossKits.BodyAttack(player, bodyVar, comp.SkillLevel, summon.Effect, 0x4000) is { } resolved)
        {
            bodyAttack = resolved;
        }
        else
        {
            bodyAttack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack) with
            {
                Summon = null,
                Range = Math.Max(45, pending.ScaledAttack.Range),
            };
        }
        if (effect == 10865 && NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is { } shrapnel)
        {
            const string bolts = "Metadata/Projectiles/CrossbowShotgunProjectile";
            int count = Math.Max(1, shrapnel.GetValueOrDefault(Stat.BaseNumberOfArrows));
            bodyAttack = bodyAttack with
            {
                Range = shrapnel.GetValueOrDefault(Stat.BaseTotemRange), Ranged = true,
                Projectile = new(bolts, SkillsFor(player).Projectile(bolts)?.Speed ?? 1000, false, 1) { Count = count },
            };
            QueueCompanionFiringTotemLocked(player, comp, effect, summon, bodyAttack, placeAt, now);
            return;
        }
        if (effect == 2348 && NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is { } holy)
        {
            const string spray = "Metadata/Projectiles/TotemHolyFireSpray";
            bodyAttack = bodyAttack with
            {
                Range = holy.GetValueOrDefault(Stat.BaseTotemRange), Ranged = true,
                Projectile = new(spray, SkillsFor(player).Projectile(spray)?.Speed ?? 900, false, 1)
                    { Count = Math.Max(1, holy.GetValueOrDefault(Stat.BaseNumberOfProjectiles)) },
            };
            QueueCompanionFiringTotemLocked(player, comp, effect, summon, bodyAttack, placeAt, now);
            return;
        }

        if (effect == 11830)
        {
            const int bolt = 6530;
            if (Monsters.Find(summon.Variety.ToString()) is { Supported: true } orb
                && BossKits.BodyAttack(player, orb, comp.Monster.Level, bolt, 0x4000) is { Projectile: not null } shot)
                QueueCompanionFiringTotemLocked(player, comp, effect, summon, shot, placeAt, now);
            return;
        }
        if (effect is 12003 or 10882 or 5504)
        {
            QueueCompanionFiringTotemLocked(player, comp, effect, summon, bodyAttack, placeAt, now);
            return;
        }

        // If the skill itself deals immediate hit damage (e.g. Absolution / Holy Strike), apply that hit too!
        if (effect != 6055 && !pending.ScaledAttack.Damage.IsZero && !pending.Target.Dead && MinionMayTarget(pending.Target))
        {
            var off = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, pending.Target, now, pending.UseOffHand);
            CommitCompanionSingleHitLocked(player, comp, pending.TargetId, pending.Target, off, now, isProjectile: false);
        }

        comp.SupportStatsByEffect.TryGetValue(effect, out var supp);
        int limit = Math.Max(1, summon.Limit) + Math.Max(0,
            comp.Computed.StatValues.GetValueOrDefault(Stat.BaseNumberOfTotemsAllowed)
            + (supp?.GetValueOrDefault(Stat.BaseNumberOfTotemsAllowed) ?? 0));
        while (comp.ActiveSummons.Count(s => s.SourceEffect == effect) >= limit)
        {
            int idx = comp.ActiveSummons.FindIndex(s => s.SourceEffect == effect);
            if (idx >= 0) comp.ActiveSummons.RemoveAt(idx);
            else break;
        }

        double lifetime = 8.0;
        var native = GolemData.TrySkill(SkillsFor(player), effect, comp.SkillLevel, out var ns) ? ns.Item2 : null;
        if (native is not null)
        {
            int durMs = Math.Max(native.GetValueOrDefault(Stat.BaseTotemDuration), native.GetValueOrDefault(Stat.BaseSkillEffectDuration));
            if (durMs > 0) lifetime = Math.Clamp(durMs / 1000.0, 3.0, 20.0);
        }
        if (effect == 6055)
        {
            double interval = Math.Max(.03, pending.ScaledAttack.Seconds);
            comp.ActiveSummons.Add(new CompanionSummon(effect, bodyAttack with { Seconds = interval },
                placeAt, now + lifetime, now + interval) { RaySourceId = player.TakeObjectId() });
            return;
        }
        comp.ActiveSummons.Add(new CompanionSummon(effect, bodyAttack, placeAt, now + lifetime, now + 0.3)
        {
            OwnerMeleeDamageMore = native?.GetValueOrDefault(Stat.SlamAncestorTotemGrantOwnerMeleeDamagePlusPctFinal) ?? 0,
            OwnerActivationRange = native?.GetValueOrDefault(Stat.AncestorTotemParentActiviationRange) ?? 0,
        });
    }

    static bool ExecuteCompanionArrowCloneLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        bool blink, double now)
    {
        int effect = pending.Skill.Effect;
        var actor = comp.Monster;
        if (CompanionProjectileSessionLocked(player, now) is not { } session
            || actor.Variety is not { } variety || comp.Computed.Weapons.MainHand is not { IsBow: true } hand
            || NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return false;
        var own = CompanionSkillStats(comp, effect, native);
        var here = actor.Walk.Position(now);
        var aim = !pending.Target.Dead && MinionMayTarget(pending.Target)
            ? pending.Target.Walk.Position(now) : pending.Aim;
        var destination = blink ? CompanionTravelLanding(player, actor, here, aim) : player.Layout.Near(aim);
        if (destination is not { } target || target == here) return false;
        double lifetime = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => actor.Effects[key], own.GetValueOrDefault);
        if (lifetime <= 0) lifetime = 3.0;
        const string arrow = "Metadata/Projectiles/DefaultArrow";
        const int cloneLimit = 3;
        var flight = new ProjectileProfile(arrow)
        {
            Range = Dist(here, target), Speed = ProjectileSpeed.CellsPerSecond(1000, key => actor.Effects[key], own.GetValueOrDefault),
            DirectDamage = false, Lobbed = true, CannotReturn = true,
        };
        bool Current() => CompanionContactCurrent(player, session, comp);
        var owner = session.ActorKey(comp.EntityId, actor);
        var use = new ProjectileUse(flight, owner, owner, 1, ProjectileSession.Vector(here), ProjectileSession.Vector(target))
        {
            Sequence = pending.Sequence,
            Payload = new ObjectProjectileOffense("mercenary clone arrow", (_, _) => ProjectileHitResult.Miss)
            {
                OnEnd = contact =>
                {
                    if (contact.Reason != ProjectileEndReason.Landing || !Current()) return;
                    double at = ProjectileWorldTime(player);
                    if (blink)
                    {
                        actor.Walk.Teleport(target.X, target.Y, at);
                        if (comp.ArcticTrailAt is not null) comp.ArcticTrailAt = target;
                        session.World(comp.EntityId, () => MonsterPositionCorrection(comp.EntityId, actor, target), "mercenary Blink Arrow landing");
                    }
                    const int cloneAttackEffect = 469; // BlinkMirrorArrowMelee
                    var cloneAt = blink ? here : target;
                    var basic = new MonsterAttack(0x4000, Math.Max(.15, pending.ScaledAttack.Seconds), 60, hand.LocalDamage)
                    {
                        Effect = effect, Ranged = true, Projectile = new(arrow, 1000, false, 1),
                    };
                    var skills = BossKits.SkillsOf(player, variety, actor.Level,
                        [new(cloneAttackEffect, basic with { Effect = cloneAttackEffect }, 0)]);
                    session.EnqueueLater(async () =>
                    {
                        var items = PlayerInventories.MercenaryRowForKey(comp.Mercenary.Key) is byte row
                            ? ItemsOf(player).Items(row) : [];
                        var looks = MercenaryEquipment.VisualsFromItems(comp.Kind, comp.Build, items);
                        await SpawnMonster(player, variety, actor.Level, MonsterRarity.Normal, cloneAt.X, cloneAt.Y,
                            friendly: true, nonBlocking: true, scripted: true, ownedCurrent: Current, ownedSkills: skills,
                            extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
                            ownedLooks: looks, extraStats: [(Stat.MainHandWeaponType, WeaponTypeStats.Bow)],
                            ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                            // Clones share the mercenary's variety (Mercenary.ot carries a sticky MinimapIcon).
                            // Hide it on creation (and therefore MonsterOrigins replay) so temp clones leave no icon.
                            shape: o =>
                                o with { HideMinimapIcon = true, HasDialogue = false, NpcFlags = 0,
                                    InteractionFlags = 0 },
                            owned: (id, body) =>
                            {
                                double born = AreaTime(player);
                                var existing = comp.ActiveSummons.Where(s => s.SourceEffect == effect
                                    && s.FiringTotem is { } old && CompanionFiringTotemAlive(player, old))
                                    .OrderBy(s => s.FiringTotem!.ObjectId).ToArray();
                                foreach (var previous in existing.Take(Math.Max(0, existing.Length + 1 - cloneLimit)))
                                {
                                    var old = previous.FiringTotem!;
                                    comp.ActiveSummons.Remove(previous);
                                    comp.WeaponFighters.Remove(old.ObjectId);
                                    if (RetireCompanionSentinelLocked(player, old.ObjectId, old))
                                    {
                                        if (CompanionMinimapIconIndex(old.Variety) is int mi)
                                            player.Minions.OutputQueue
                                                .Add(new(InstanceEntities.HideMinimapIcon(old.ObjectId, (byte)mi), null,
                                                WorldId: old.ObjectId));
                                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(old.ObjectId), null,
                                            WorldId: old.ObjectId, RemovesObject: true));
                                    }
                                }
                                body.SummonerId = comp.EntityId;
                                body.NoRewards = true;
                                body.ExpiresAt = born + lifetime;
                                comp.WeaponFighters[id] = body;
                                comp.ActiveSummons.Add(new(effect, basic, cloneAt, body.ExpiresAt, born + .35) { FiringTotem = body });
                            });
                        await PublishMinionOutcomes(player);
                    });
                },
            },
        };
        session.Schedule(session.Runtime.Now, Current, () => use);
        return true;
    }

    static void ExecuteCompanionTrapThrowLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        MonsterAttack payload, double now, ref List<(uint Id, byte[] Create, byte[] Wake)>? spawns, ref List<uint>? removals)
    {
        int effect = pending.Skill.Effect;
        var off = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, null, now, false);
        int limit = MonsterTrapsAllowed + off.ExtraTrapsAllowed;
        int count = Math.Min(limit, Math.Clamp(1 + off.ExtraTrapsToThrow, 1, 6));
        var aim = !pending.Target.Dead && MinionMayTarget(pending.Target) ? pending.Target.Walk.Position(now) : pending.Aim;
        var catalog = SkillsFor(player);
        if (catalog.EffectId(effect) == "LightningWarpTrapsMercenary")
        {
            var source = comp.Monster.Walk.Position(now);
            double distance = Dist(source, aim);
            if (distance > 1)
            {
                double offset = Math.Min(8, distance / 2) / distance;
                aim = player.Layout.Near((aim.X + (int)Math.Round((source.X - aim.X) * offset),
                    aim.Y + (int)Math.Round((source.Y - aim.Y) * offset)));
            }
        }
        var native = GolemData.TrySkill(catalog, effect, comp.SkillLevel, out var ns) ? ns.Item2 : new Dictionary<uint, int>();
        bool mine = native.GetValueOrDefault(Stat.IsRemoteMine) != 0 || native.GetValueOrDefault(Stat.BaseSkillIsMined) != 0;
        double lifetime = native.GetValueOrDefault(mine ? Stat.BaseMineDuration : Stat.BaseTrapDuration) is > 0 and var ms ? ms / 1000.0 : 4.0;
        bool smokeMine = catalog.EffectId(effect) == "SmokeMineMercenary";
        bool expiresToTrigger = !smokeMine && comp.Monster.Effects[Stat.TrapsCannotBeTriggeredByEnemies] != 0;
        if (smokeMine) lifetime = native.GetValueOrDefault(Stat.BaseMineDuration, 8000) / 1000d;
        lifetime *= Math.Max(.01, 1 + comp.Monster.Effects[smokeMine ? Stat.MineDurationPlusPct : Stat.TrapDurationPlusPct] / 100d);
        double triggerRadius = Math.Max(10, 12 * off.AreaScaleFactor);

        while (comp.ActiveTraps.Count + count > limit && comp.ActiveTraps.Count > 0)
        {
            var old = comp.ActiveTraps[0];
            comp.ActiveTraps.RemoveAt(0);
            if (old.HasVisual && old.Id != 0) (removals ??= []).Add(old.Id);
        }

        var trapSkill = MonsterTrapSkill(player, comp.EntityId, pending.ScaledAttack, effect, comp.SkillLevel, native, comp.Monster);
        uint trapType = InstanceEntities.ObjectTypeHash(PlacedObjectPath(smokeMine || mine, key => native.GetValueOrDefault(key)));
        var rng = AreaRng(player);
        for (int i = 0; i < count; i++)
        {
            int ox = count > 1 ? rng.Next(-4, 5) : 0;
            int oy = count > 1 ? rng.Next(-4, 5) : 0;
            var land = (X: aim.X + ox, Y: aim.Y + oy);
            uint trapId = player.TakeObjectId();
            if (trapSkill is not null)
            {
                byte[] create = InstanceEntities.CreateObject(trapId, trapType,
                    new TrapMineObject(land.X, land.Y, smokeMine || mine, [trapSkill], [], Team: 0).Blob());
                byte[] wake = InstanceProtocol.EnterWakeZone(trapId);
                (spawns ??= []).Add((trapId, create, wake));
            }
            comp.ActiveTraps.Add(new CompanionTrap(trapId, payload with { IsPlacedDeviceHit = true }, effect, land, now + 0.35, now + lifetime, triggerRadius, trapSkill is not null, expiresToTrigger) { Mine = mine, CannotRearm = native.GetValueOrDefault(Stat.MineCannotRearm) != 0 });
        }
    }

    static void ExecuteCompanionDelayedStrikeLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        MonsterDelayedStrike strike, double now, ref List<(uint Id, byte[] Create, byte[] Wake)>? spawns)
    {
        var aim = !pending.Target.Dead && MinionMayTarget(pending.Target) ? pending.Target.Walk.Position(now) : pending.Aim;
        double radius = pending.ScaledAttack.AreaRadius > 0 ? pending.ScaledAttack.AreaRadius : 16;
        int effect = pending.Skill.Effect;
        var baseAttack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack) with { Strike = null };
        var centres = new List<(int X, int Y)> { aim };
        if (effect == 3024 && NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is { } native)
        {
            comp.SupportStatsByEffect.TryGetValue(effect, out var support);
            var own = support is null ? native : MergeSkillStats(native, support);
            centres.AddRange(SpellCascadeAreas(player, effect, own, pending.From, aim, (int)Math.Round(radius)));
        }
        foreach (var centre in centres)
        {
            if (centre != aim && !player.Layout.WalkableFor(centre.X, centre.Y, 0)) continue;
            uint markerId = 0;
            if (strike.MarkerArt is { } art)
            {
                markerId = player.TakeObjectId();
                byte[] create = InstanceEntities.CreateObject(markerId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(centre.X, centre.Y, art) { Flags0 = EffectObject.FixedRotation }.Blob());
                byte[] wake = InstanceProtocol.EnterWakeZone(markerId);
                (spawns ??= []).Add((markerId, create, wake));
            }
            comp.ActiveStrikes.Add(new CompanionDelayedStrike(markerId, markerId != 0, baseAttack,
                effect, centre, radius, now + strike.Seconds, strike.ImpactArt, strike.ImpactSeconds)
            {
                StrikesTogether = strike.StrikesTogether,
            });
        }
    }

    static void PlaceCompanionBloodGroundLocked(Player player, CompanionRuntime comp, int effect,
        (int X, int Y) at, double radius, uint durationStat, SkillDurationModifiers.Kinds durationKind,
        int defaultArt, double linger = 0)
    {
        if (NativeMonsterSkillStats(SkillsFor(player), effect, comp.SkillLevel) is not { } native) return;
        var (dps, duration, variation) = CompanionBloodDamage(comp, effect, native, durationStat, durationKind, area: true);
        var session = ProjectilesFor(player);
        session.PlaceDamageGround(ProjectileSession.Vector(at), radius, duration, DamageType.Physical,
            dps, session.Runtime.Now, variation > 0 ? variation : defaultArt, linger: linger);
    }

    static (double Dps, double Seconds, int Art) CompanionBloodDamage(CompanionRuntime comp, int effect,
        IReadOnlyDictionary<uint, int> native, uint durationStat, SkillDurationModifiers.Kinds durationKind, bool area)
    {
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Own(uint stat) => ActorScale.Saturate((long)native.GetValueOrDefault(stat) + (support?.GetValueOrDefault(stat) ?? 0));
        int Caster(uint stat) => comp.Monster.Effects[stat];
        int Get(uint stat) => ActorScale.Saturate((long)Own(stat) + Caster(stat));
        if (DamageStats.Prohibited(DamageType.Physical, Get)) return default;
        double duration = SkillDurationModifiers.Seconds(Own(durationStat), Caster, Own, durationKind);
        double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.PhysicalDamagePlusPct)
            + (area ? Get(Stat.AreaDamagePlusPct) : 0) + Get(Stat.DamageOverTimePlusPct)
            + Get(Stat.PhysicalDamageOverTimePlusPct) + Get(Stat.DamageOverTimePlusPctWithSpells);
        if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0) increased += DamageStats.SpellIncrease(Get);
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.PhysicalDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100;
        double dps = Own(Stat.BasePhysicalDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100)
            * Math.Max(0, multiplier) * DamageStats.SkillDotMore(DamageType.Physical, Get);
        return (dps, duration, Own(Stat.GroundBloodArtVariation));
    }

    static void PlaceCompanionBoilingBloodLocked(Player player, CompanionRuntime comp, (int X, int Y) from)
    {
        const int boilingBlood = 5760;
        if (!comp.Mercenary.Skills.Any(slot => MercenaryTables.SkillOf(slot.SkillRow)?.GrantedEffect == boilingBlood)
            || NativeMonsterSkillStats(SkillsFor(player), boilingBlood, comp.SkillLevel) is not { } native) return;
        int radius = SkillArea.Radius(22, k => ActorScale.Saturate((long)native.GetValueOrDefault(k) + comp.Monster.Effects[k]), spell: true);
        PlaceCompanionBloodGroundLocked(player, comp, boilingBlood, from, radius,
            Stat.BaseSkillEffectDuration, SkillDurationModifiers.Kinds.None, defaultArt: 8);
    }

    static void ApplyCompanionWitheringStepLocked(Player player, CompanionRuntime comp, double now)
    {
        var step = comp.WitheringStep;
        if (now >= step.Until || step.Stacks <= 0) return;
        var centre = comp.Monster.Walk.Position(now);
        foreach (var (id, monster) in player.Area.MonstersNear(centre, step.Radius))
            if (MinionMayTarget(monster) && !ArenaHazards.Untargetable(player, monster)
                && Dist(centre, monster.Walk.Position(now)) <= step.Radius && comp.WitheringStepTargets.Add(id))
                ApplyWitherStacksLocked(monster, step.Stacks, step.WitherSeconds, k => comp.Monster.Effects[k], now, comp.EntityId);
    }

    static bool CompanionAttackCanExert(Player player, SpawnedMonster monster, int effect, MonsterAttack attack,
        IReadOnlyDictionary<uint, int>? supports)
    {
        var catalog = SkillsFor(player);
        return !attack.Ranged && !attack.Spell && !attack.Secondary && attack.Summon is null && attack.Trap is null
            && catalog.IsAttack(effect) && catalog.IsMelee(effect) && !catalog.IsVaal(effect) && !catalog.IsChannelled(effect)
            && !catalog.IsRetaliation(effect) && !catalog.HasType(effect, "Triggered") && !catalog.HasType(effect, "NeverExertable")
            && (supports?.GetValueOrDefault(Stat.SkillCannotBeExerted) ?? 0) == 0
            && (supports?.GetValueOrDefault(Stat.BaseMeleeAttackRepeatCount) ?? 0) == 0
            && (!catalog.IsTravel(effect) || monster.Effects[Stat.TravelSkillsCannotBeExerted] == 0);
    }

    static void PulseCompanionSpiderAspectLocked(Player player, CompanionRuntime comp, double now)
    {
        const int spiderAspect = 9401;
        if (now < comp.NextSpiderPulse || !comp.SupportStatsByEffect.TryGetValue(spiderAspect, out var support)
            || NativeMonsterSkillStats(SkillsFor(player), spiderAspect, comp.Monster.Level) is not { } native) return;
        int Own(uint key) => native.GetValueOrDefault(key) + support.GetValueOrDefault(key);
        int Caster(uint key) => comp.Monster.Effects[key];
        int Get(uint key) => ActorScale.Saturate((long)Own(key) + Caster(key));
        int interval = Get(Stat.SpiderAspectWebIntervalMsOverride);
        if (interval <= 0) interval = Own(Stat.SpiderAspectWebIntervalMs);
        if (interval <= 0) return;
        bool first = comp.NextSpiderPulse == 0;
        comp.NextSpiderPulse = now + interval / 1000d;
        if (first) return;
        int maximum = Own(Stat.SpiderAspectMaxWebCount) + Get(Stat.AspectOfTheSpiderWebCountPlus);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            k => Caster(k) + (k == Stat.SkillEffectDurationPlusPct ? Get(Stat.SpiderAspectDebuffDurationPlusPct) : 0), Own);
        if (maximum <= 0 || seconds <= 0) return;
        double radius = SkillArea.Radius(SpiderSimulationRadius,
            k => k == Stat.BaseSkillAreaOfEffectPlusPct ? Get(k) + Get(Stat.SpiderAspectSkillAreaOfEffectPlusPct) : Get(k), spell: true);
        int taken = (int)Math.Round(Own(Stat.BaseDamageTakenPlusPct) * Math.Max(0, 1 + Get(Stat.AspectOfTheSpiderDebuffEffectPlusPct) / 100d));
        var here = comp.Monster.Walk.Position(now);
        foreach (var (_, enemy) in player.Area.MonstersNear(here, radius))
        {
            if (!MinionMayTarget(enemy) || ArenaHazards.Untargetable(player, enemy)
                || Dist(here, enemy.Walk.Position(now)) > radius) continue;
            player.Area.HasSpiderWebs = true;
            enemy.SpiderWebs.Apply(comp.EntityId, now, seconds, maximum, taken,
                Get(Stat.ResistAllPctForEnemiesYouInflictSpidersWebUpon), Get(Stat.DamagePlusPctForEnemiesYouInflictSpidersWebUpon));
        }
    }

    static void PulseCompanionPrideLocked(Player player, CompanionRuntime comp, double now)
    {
        const int pride = 10684;
        if (!comp.SupportStatsByEffect.TryGetValue(pride, out var support)
            || NativeMonsterSkillStats(SkillsFor(player), pride, comp.Monster.Level) is not { } native) return;
        int Get(uint k) => ActorScale.Saturate((long)native.GetValueOrDefault(k) + comp.Monster.Effects[k]
            + support.GetValueOrDefault(k));
        double effect = Math.Max(0, 1 + (Get(Stat.AuraEffectPlusPct) + Get(Stat.NonCurseAuraEffectPlusPct)) / 100d);
        int minimum = (int)Math.Round(native.GetValueOrDefault(Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct) * effect);
        int maximum = (int)Math.Round(native.GetValueOrDefault(Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPctMax) * effect);
        int radius = SkillArea.Radius(AuraCatalog.BaseRadius, Get, spell: true);
        var here = comp.Monster.Walk.Position(now);
        comp.PrideTargets.RemoveWhere(enemy =>
        {
            if (MinionMayTarget(enemy) && Dist(here, enemy.Walk.Position(now)) <= radius) return false;
            SetCompanionPrideLocked(player, comp.EntityId, comp.Monster, enemy, radius, 0, 0, now);
            return true;
        });
        foreach (var (_, enemy) in player.Area.MonstersNear(here, radius))
            if (MinionMayTarget(enemy) && !ArenaHazards.Untargetable(player, enemy)
                && Dist(here, enemy.Walk.Position(now)) <= radius)
            {
                comp.PrideTargets.Add(enemy);
                SetCompanionPrideLocked(player, comp.EntityId, comp.Monster, enemy, radius, minimum, maximum, now);
            }
    }

    void StepCompanionBladefallLocked(Player player, CompanionRuntime comp, double now)
    {
        if (comp.BladefallSource is not { } pending || now < comp.NextBladefallVolley || player.PlayerLife == 0) return;
        int effect = pending.Skill.Effect;
        if (comp.BaseKit.All(k => k.Effect != effect)
            || NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is not { } native)
        {
            comp.BladefallSource = null;
            return;
        }
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Own(uint k) => native.GetValueOrDefault(k) + (support?.GetValueOrDefault(k) ?? 0);
        int Get(uint k) => ActorScale.Saturate((long)Own(k) + comp.Monster.Effects[k]);
        int interval = BladefallVolleys.FrequencyMs(Own(Stat.BladefallBaseVolleyFrequencyMs),
            Own(Stat.BladefallVolleyFrequencyPlusPctPer100MaximumMana), Math.Max(0, Get(Stat.MaximumMana)));
        comp.NextBladefallVolley = now + Math.Max(1d / 120, interval / 1000d);
        int count = Own(Stat.BladefallCreateXLingeringBladesPerVolley);
        int radius = SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true);
        int bladeRadius = SkillArea.Radius(Own(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: true);
        if (count <= 0 || radius <= 0 || bladeRadius <= 0) return;
        var centre = comp.Monster.Walk.Position(now);
        bool CanLand((int X, int Y) cell) => player.Layout.WalkableFor(cell.X, cell.Y, 0) && !player.Barrier.Contains(cell);
        var points = player.Area.MonstersNear(centre, radius).Where(p => MinionMayTarget(p.Value))
            .Select(p => (p.Key, At: p.Value.Walk.Position(now)))
            .Where(p => Dist(centre, p.At) <= radius && CanLand(p.At))
            .OrderBy(p => Dist(centre, p.At)).ThenBy(p => p.Key).Take(count).Select(p => p.At).ToList();
        var random = AreaRng(player);
        while (points.Count < count)
        {
            var point = centre;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                double angle = random.NextDouble() * Math.Tau, range = Math.Sqrt(random.NextDouble()) * radius;
                var cell = (X: centre.X + (int)Math.Round(Math.Cos(angle) * range), Y: centre.Y + (int)Math.Round(Math.Sin(angle) * range));
                if (Dist(cell, centre) <= radius && CanLand(cell)) { point = cell; break; }
            }
            points.Add(point);
        }
        var session = ProjectilesFor(player);
        var area = player.Area;
        var damage = DamagePacket.Of(DamageType.Physical, Own(Stat.SpellMinimumBasePhysicalDamage), Own(Stat.SpellMaximumBasePhysicalDamage));
        var attack = pending.ScaledAttack with { Use = null, Damage = damage, AreaRadius = bladeRadius };
        bool Current() => session.Active && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && !comp.Monster.Dead && ReferenceEquals(player.Area, area) && ReferenceEquals(comp.BladefallSource, pending)
            && player.Companion?.EntityId == comp.EntityId;
        session.ScheduleContact(ProjectileRuntime.Time(now + BladefallTrarthusImpactSeconds), Current, () =>
        {
            double at = ProjectileWorldTime(player);
            var struck = new HashSet<uint>();
            foreach (var point in points)
            {
                session.RainArt(ProjectileSession.Vector(point), BladefallTrarthusImpactArt, 1);
                foreach (var (id, enemy) in area.MonstersNear(point, bladeRadius))
                {
                    if (!MinionMayTarget(enemy) || Dist(point, enemy.Walk.Position(at)) > bladeRadius || !struck.Add(id)) continue;
                    var offence = EvaluateForEffectLocked(player, comp, effect, attack, enemy, at, false, useOverrideBase: true);
                    CommitCompanionSingleHitLocked(player, comp, id, enemy, offence, at, isProjectile: false);
                }
            }
            if (struck.Count > 0) session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void SyncCompanionSoulsLocked(Player player, CompanionRuntime comp, double now, bool rareOrUniqueHit = false)
    {
        var souls = comp.Souls;
        int cooldown = comp.Computed.StatValues.GetValueOrDefault(SoulEaterHitStat);
        if (cooldown > 0)
        {
            souls.HitFed = true;
            souls.HitCooldownSeconds = cooldown / 1000d;
            souls.SetMaximum(SoulEaterMaximum(comp.Computed.StatValues));
            if (rareOrUniqueHit) souls.TryHitSoul(now);
        }
        else if (souls.HitFed) souls.Clear();

        int count = souls.Stacks(now);
        if (souls.SentStacks == count) return;
        souls.SentStacks = count;
        RebuildCompanionBuffStatsLocked(comp);
        player.Area.Stats.Set(comp.EntityId, Stat.VirtualSoulEaterMaximumStacks, count > 0 ? souls.Limit : 0);
        if (count > 0)
            player.Area.Buffs.Set(comp.EntityId, new(SoulEaterBuffRow, comp.EntityId, Stacks: (ushort)count));
        else
            player.Area.Buffs.Clear(comp.EntityId, SoulEaterBuffRow, comp.EntityId);
    }

    static void PresentCompanionAegis(Player player, ActiveCompanion handle, double now, GameArea? targetArea = null)
    {
        var aegis = handle.PhysicalAegis;
        var buffs = (targetArea ?? player.Area).Buffs;
        uint id = handle.EntityId;
        if (aegis.Active)
        {
            buffs.Clear(id, PhysicalAegisDepletedBuffRow, id);
            buffs.Set(id, new(PhysicalAegisBuffRow, id, Values: [(uint)Math.Max(0, aegis.Variation) + 1],
                Stacks: (ushort)Math.Clamp(aegis.Current, 0, ushort.MaxValue)));
        }
        else
        {
            buffs.Clear(id, PhysicalAegisBuffRow, id);
            if (aegis.Depleted)
                buffs.Set(id, new(PhysicalAegisDepletedBuffRow, id, U68: Buff.Seconds(aegis.RestoresAt - now)));
            else
                buffs.Clear(id, PhysicalAegisDepletedBuffRow, id);
        }
        if (aegis.Exists) buffs.Keep(id, new(PhysicalAegisPersistBuffRow, id));
        else buffs.Clear(id, PhysicalAegisPersistBuffRow, id);
    }

    static void PresentCompanionTrauma(Player player, CompanionRuntime comp, double now)
    {
        int count = comp.Trauma.Count;
        player.Area.Stats.Set(comp.EntityId, Stat.CurrentTrauma, count);
        if (count > 0)
            player.Area.Buffs.Set(comp.EntityId, new(TraumaBuffRow, comp.EntityId,
                U68: Buff.Seconds(comp.Trauma.UnorderedItems.Max(item => item.Priority) - now),
                Stacks: (ushort)Math.Min(ushort.MaxValue, count)));
        else player.Area.Buffs.Clear(comp.EntityId, TraumaBuffRow, comp.EntityId);
    }

    void GainCompanionTraumaLocked(Player player, CompanionRuntime comp, int effect, double now)
    {
        var m = comp.Monster;
        if (m.Dead || comp.Closed) return;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is not { } stats) return;
        int duration = stats.GetValueOrDefault(Stat.BoneshatterTraumaBaseDurationMs);
        int damage = stats.GetValueOrDefault(Stat.TraumaStrikeSelfDamagePerTrauma);
        if (duration <= 0 || damage <= 0) return;
        double seconds = SkillDurationModifiers.Seconds(duration, key => m.Effects[key], stats.GetValueOrDefault);
        if (seconds <= 0) return;
        double expires = now + seconds;
        comp.Trauma.Enqueue(expires, expires);
        PresentCompanionTrauma(player, comp, now);
        int basis = ActorScale.Saturate((long)damage * comp.Trauma.Count);
        int Get(uint key) => m.Effects[key];
        int armour = (int)Math.Clamp(CompanionArmour(m.Effects, comp.ShieldPool.Current == 0), 0, int.MaxValue);
        int reduction = Get(Stat.NoPhysicalDamageReduction) != 0 ? 0
            : m.Effects.PhysicalReduction
                + (m.Walk.Moving(now) ? 0 : Get(Stat.PhysicalDamageReductionRatingPctWhileNotMoving))
                - CrushReduction(m, now);
        int value = PlayerHitMitigation.AfterResistance(DamageType.Physical, basis, reduction, 0, armour,
            PlayerHitMitigation.ArmourPercent(DamageType.Physical, Get, false), Get(Stat.KeystoneSacredBastion) != 0, 0);
        double fortificationFactor = CompanionFortificationHitFactorLocked(player, m, now);
        value = (int)Math.Clamp(Math.Round(value * Math.Max(0, 1 + Get(Stat.PhysicalDamageTakenPlusPct) / 100d)
            * fortificationFactor), 0, int.MaxValue);
        if (value > 0)
            comp.HitRecovery.Recoup(m, comp.ShieldPool, DamagePacket.Of(DamageType.Physical, value, value),
                now, suppressed: false, critical: false, enemy: false);
        if (player.Companion is { } handle && handle.EntityId == comp.EntityId)
            value = handle.PhysicalAegis.Absorb(value, now);
        if (value > 0) ApplyCompanionDamageLocked(player, comp, value, now, isHit: true, selfDamage: true);
    }

    void ReleaseCompanionBoneshatterPulse(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        double stunSeconds, (int X, int Y) at, double now)
    {
        int effect = pending.Skill.Effect;
        var m = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is not { } stats) return;
        int perStep = stats.GetValueOrDefault(Stat.TraumaStrikeShockwaveAreaOfEffectPlusPctPer100msStunDurationUpTo400Pct);
        if (perStep <= 0) return;
        int increased = Math.Min(400, (int)Math.Floor(10 * stunSeconds) * perStep);
        int radius = SkillArea.Radius(14, key => ActorScale.Saturate((long)stats.GetValueOrDefault(key) + m.Effects[key]
            + (key == SkillArea.BaseIncreased ? increased : 0)), spell: false);
        if (radius <= 0) return;
        var attack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack) with { AreaRadius = radius };
        ProjectilesFor(player).BoneshatterPulse(at, radius, 0);
        ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, radius, now, pending.UseOffHand,
            useOverrideBase: true, excludeTarget: pending.TargetId, sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
    }

    static bool StepCompanionFeastLocked(Player player, CompanionRuntime comp, double now, bool nonCombat)
    {
        var m = comp.Monster;
        if (m.Dead || comp.Closed || comp.Computed.Feast is not { } grant || now < comp.FeastReadyAt || InGracePeriod(player)
            || player.PlayerLife == 0 || player.PendingTransfer is not null || nonCombat) return false;
        comp.FeastReadyAt = now + FeastOfFleshIntervalMs / 1000d;
        var stats = SkillsFor(player).EffectStats(grant.Effect, grant.Level).ToDictionary(s => s.Item1, s => s.Item2);
        var at = m.Walk.Position(now);
        int radius = SkillArea.Radius(FeastOfFleshBaseRadius,
            k => ActorScale.Add(k, m.Effects[k], stats.GetValueOrDefault(k)), spell: true);
        int count = ConsumeFeastCorpsesLocked(player, ProjectilesFor(player), at, now, radius,
            stats.GetValueOrDefault(Stat.NumberOfCorpsesToConsume, 10));
        if (count == 0) return false;
        int ceiling = CompanionRecoveryCeilingPct(m);
        uint shieldBefore = comp.ShieldPool.Current;
        int shield = stats.GetValueOrDefault(Stat.FeastOfFleshGainXEnergyShieldPerCorpseConsumed);
        if (shield > 0 && m.Effects[Stat.CannotRecoverEnergyShield] == 0 && m.Effects[Stat.NoEnergyShieldRecovery] == 0)
        {
            uint shieldCap = (uint)((long)comp.ShieldPool.Maximum * ceiling / 100);
            comp.ShieldPool.Recover((uint)Math.Min(uint.MaxValue, (long)shield * count), shieldCap);
        }
        uint before = m.Life;
        if (m.Effects[Stat.CannotRecoverLife] == 0 && !LifeRecovery.NonLeechBlocked(key => m.Effects[key]))
        {
            uint lifeCap = (uint)((long)m.MaxLife * ceiling / 100);
            if (m.Life < lifeCap)
                m.Life = (uint)Math.Min(lifeCap, m.Life + (long)count * stats.GetValueOrDefault(Stat.FeastOfFleshGainXLifePerCorpseConsumed));
        }
        if (m.Life != before || comp.ShieldPool.Current != shieldBefore)
            comp.HitRecovery.PoolsChanged(m, comp.ShieldPool, now);
        return m.Life != before;
    }

    void ReleaseCompanionBladeVortexLocked(Player player, CompanionRuntime comp, int effect, MonsterAttack attack)
    {
        var catalog = SkillsFor(player);
        var (level, native, _, _) = GolemData.Skill(catalog, effect, comp.Monster.Level);
        var session = ProjectilesFor(player);
        var actor = comp.Monster;
        var area = player.Area;
        var source = new SupportedGem(effect, level, 0, [], native);
        bool Current() => session.Active && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && !actor.Dead && player.Companion?.EntityId == comp.EntityId
            && ReferenceEquals(area.Monsters.GetValueOrDefault(comp.EntityId), actor);
        session.ReleaseBladeVortex(comp.EntityId, attack.SkillId, catalog.ArtVariation(effect), source,
            actor.Effects.Stats, Current, (radius, damageMore, _, _) =>
            {
                double now = ProjectileWorldTime(player);
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, actor.Walk.Position(now), radius, now,
                    useOffHand: false, damageScale: damageMore);
                session.Enqueue(() => PublishMinionOutcomes(player));
            }, actorEffect: effect);
    }

    void ReleaseCompanionKineticRainLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending)
    {
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is not { } native) return;
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Get(uint k) => ActorScale.Saturate((long)native.GetValueOrDefault(k) + comp.Monster.Effects[k]
            + (support?.GetValueOrDefault(k) ?? 0));
        int reach = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false);
        int width = SkillArea.Radius(Get(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius), Get, spell: false);
        int radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius), Get, spell: false);
        if (reach <= 0 || width <= 0 || radius <= 0) return;
        int count = Math.Clamp(Get(Stat.BaseNumberOfProjectiles) + Get(Stat.NumberOfAdditionalProjectiles), 1, 64);
        var session = ProjectilesFor(player);
        var area = player.Area;
        var origin = ProjectileSession.Vector(pending.From);
        var target = ProjectileSession.Vector(pending.Aim);
        var points = KineticRainLandings(session, origin, target, reach, width, count, 1, session.ActorKey(comp.EntityId, comp.Monster));
        bool Current() => session.Active && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && !comp.Monster.Dead && ReferenceEquals(player.Area, area) && player.Companion?.EntityId == comp.EntityId;
        ScheduleKineticRain(session, points, Current, point =>
        {
            var cell = ((int)Math.Round(point.X), (int)Math.Round(point.Y));
            ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, cell, radius,
                ProjectileWorldTime(player), pending.UseOffHand, sequence: pending.Sequence);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    void ReleaseCompanionTunnelslamLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        var origin = actor.Walk.Position(now);
        var end = origin;
        foreach (var cell in ClientPathfinder.Line(origin, pending.Aim))
        {
            if (cell.X < 0 || cell.Y < 0 || cell.X >= player.Layout.GridW || cell.Y >= player.Layout.GridH
                || !player.Layout.WalkableFor(cell.X, cell.Y, 0) || player.Barrier.Contains(cell)) break;
            end = cell;
        }
        // [ESTIMATE] the burrow asset has no server-side velocity, calibrate against a client timing receipt.
        double travel = Math.Max(.12, Dist(origin, end) / 35);
        const string art = "Metadata/Effects/Spells/monsters_effects/BlacksmithGolem/Remote_slam/";
        var session = ProjectilesFor(player);
        var area = player.Area;
        session.TravelEffect(origin, end, art + "BSgolem_upheaval1.ao", travel);
        var attack = pending.ScaledAttack;
        double radius = attack.AreaRadius > 0 ? attack.AreaRadius : 15;
        bool Current() => session.Active && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && !actor.Dead && player.Companion?.EntityId == comp.EntityId
            && ReferenceEquals(area.Monsters.GetValueOrDefault(comp.EntityId), actor);
        session.ScheduleContact(ProjectileRuntime.Time(now + travel), Current, () =>
        {
            session.RainArt(ProjectileSession.Vector(end), art + "BSgolem_upheaval_impact.ao", .5, radius);
            ApplyCompanionAreaDamageLocked(player, comp, pending.Skill.Effect, attack, end, radius,
                ProjectileWorldTime(player), pending.UseOffHand, sequence: pending.Sequence,
                intimidatingExert: pending.IntimidatingExert, lineOfSight: true);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    void ReleaseCompanionPerforateLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        int effect = pending.Skill.Effect;
        var actor = comp.Monster;
        var stats = NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level);
        int Own(uint key) => stats?.GetValueOrDefault(key) ?? 0;
        var origin = actor.Walk.Position(now);
        var attack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack);
        int scale = (int)((100 + SkillArea.RadiusPercent(Own, spell: false)) * actor.Effects.AreaScaleFactor);
        var steps = PerforateSteps(origin, pending.Aim, Math.Max(0, (int)Math.Round(pending.ScaledAttack.Range)),
            Own(Stat.BloodSpearsBaseNumberOfSpears), sand: false, bloodshed: false, scale,
            Own(Stat.BloodSpearsAoeModifiersApplyToBloodSpearPlacementRangeAtPctValue), pending.Sequence, comp.EntityId);
        double damageScale = Math.Max(0, 1 + Own(Stat.BloodSpearsDamagePlusPctFinalInBloodStance) / 100d);
        var session = ProjectilesFor(player);
        var area = player.Area;
        bool Current() => session.Active && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Area, area) && !actor.Dead
            && ReferenceEquals(area.Monsters.GetValueOrDefault(comp.EntityId), actor)
            && player.Companion?.EntityId == comp.EntityId;

        for (int index = 0; index < steps.Length; index++)
        {
            var step = steps[index];
            if (step.Radius <= 0 || !MeleeArcSight(player, origin, step.Centre)) continue;
            session.ScheduleContact(ProjectileRuntime.Time(now + index * .05), Current, () =>
            {
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, step.Centre, step.Radius,
                    ProjectileWorldTime(player), pending.UseOffHand, damageScale: damageScale,
                    sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert);
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    static void PlaceCompanionBladestormLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        (int X, int Y) origin, double now, ref List<(uint Id, byte[] Create, byte[] Wake)>? spawns, ref List<uint>? removals)
    {
        int effect = pending.Skill.Effect;
        var stats = NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level);
        int Own(uint key) => stats?.GetValueOrDefault(key) ?? 0;
        int limit = Own(Stat.BladestormMaximumNumberOfStormsAllowed);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
            key => comp.Monster.Effects[key], Own, SkillDurationModifiers.Kinds.None);
        double scale = Math.Max(0, 1 + Own(Stat.BladestormStormDamagePlusPctFinal) / 100d);
        if (limit <= 0 || seconds <= 0 || scale <= 0) return;
        while (comp.ActiveGrounds.Count(g => g.Effect == effect) >= limit)
        {
            int oldest = comp.ActiveGrounds.FindIndex(g => g.Effect == effect);
            var replaced = comp.ActiveGrounds[oldest];
            comp.ActiveGrounds.RemoveAt(oldest);
            if (replaced.MarkerId != 0) (removals ??= []).Add(replaced.MarkerId);
        }

        double radius = SkillArea.Radius(20, key => comp.Monster.Effects[key] + Own(key), spell: false);
        double interval = Math.Max(.05, pending.ScaledAttack.Seconds);
        uint id = player.TakeObjectId();
        var visual = new EffectObject(origin.X, origin.Y, "Metadata/Effects/Spells/blood_sand_storm/storm_BLOOD.ao")
            { Flags0 = EffectObject.FixedRotation, Scale = (float)(radius / 20) };
        (spawns ??= []).Add((id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
            visual.Blob()), InstanceProtocol.EnterWakeZone(id)));
        var attack = UnscaledBaseAttack(comp, effect, pending.Skill.Attack) with { Ground = null, AlwaysBleedsOnHit = true };
        comp.ActiveGrounds.Add(new CompanionGround(attack, effect, origin, radius, now + seconds, now + interval,
            interval, scale, pending.UseOffHand, id));
    }

    static void SetCompanionSelfBuffLocked(Player player, CompanionRuntime comp, int effect, ushort row,
        IReadOnlyDictionary<uint, int> stats, double seconds, double now)
    {
        if (seconds <= 0) return;
        ushort tag = player.NextBuff++;
        for (int i = comp.ActiveSelfBuffs.Count - 1; i >= 0; i--)
        {
            var old = comp.ActiveSelfBuffs[i];
            if (old.Effect != effect || old.BuffRow != row) continue;
            comp.ActiveSelfBuffs.RemoveAt(i);
            if (old.BuffRow > 0)
                player.Area.Buffs.Clear(comp.EntityId, old.BuffRow, comp.EntityId, tag: old.Tag);
        }
        comp.ActiveSelfBuffs.Add(new ActiveSelfBuff(effect, row, tag, stats, now + seconds));
        RebuildCompanionBuffStatsLocked(comp);
        if (row > 0)
            player.Area.Buffs.Set(comp.EntityId, global::BuffRows.Spec(row, comp.EntityId, stats, seconds, tag: tag));
    }

    static MonsterAttack UnscaledBaseAttack(CompanionRuntime comp, int effect, MonsterAttack fallback)
        => comp.BaseKit.FirstOrDefault(k => k.Effect == effect)?.Attack ?? fallback;

    static void AddCompanionGroundLocked(CompanionRuntime comp, int effect, MonsterAttack unscaledAttack,
        (int X, int Y) center, double radius, double seconds, double now)
    {
        if (comp.ActiveGrounds.Count(g => g.MarkerId == 0) >= 6)
            comp.ActiveGrounds.RemoveAt(comp.ActiveGrounds.FindIndex(g => g.MarkerId == 0));
        comp.ActiveGrounds.Add(new CompanionGround(unscaledAttack with { Ground = null }, effect, center,
            Math.Max(8, radius), now + Math.Clamp(seconds, 1.0, 12.0), now + 0.5));
    }

    bool LaunchCompanionProjectileLocked(Player player, CompanionRuntime comp, int effect, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo proj, (int X, int Y) from, (int X, int Y) aim, double now, bool useOffHand,
        bool useOverrideBase = false, uint excludeTarget = 0, Func<int, double, double[]>? volleyAngles = null,
        string? flightVisual = null, Func<int, (ProjectileVector[] Targets, double[] Speeds, double Seconds)>? landings = null,
        ushort sequence = 0xffff, SpawnedMonster? emitter = null, bool ignoreProjectileEvasion = false)
    {
        if (CompanionProjectileSessionLocked(player, now) is not { } session) return false;

        var m = comp.Monster;
        var catalog = SkillsFor(player);
        var off = EvaluateForEffectLocked(player, comp, effect, attack, null, now, useOffHand, useOverrideBase);
        var riteTotem = effect == 12003 ? emitter : null;
        int riteBacklash = 0;
        if (riteTotem is not null)
        {
            var native = NativeMonsterSkillStats(catalog, effect, riteTotem.Level);
            if (native is null) return false;
            uint shield = MonsterEnergyShieldOf(riteTotem).Max;
            double chaos = (riteTotem.MaxLife * (double)native.GetValueOrDefault(Stat.SkillBaseChaosDamagePctMaximumLife)
                + shield * (double)native.GetValueOrDefault(Stat.SkillBaseChaosDamagePctMaximumEnergyShield)) / 100d;
            attack = attack with { Damage = attack.Damage.Add(DamageType.Chaos, new(chaos, chaos)) };
            riteBacklash = (int)Math.Clamp((riteTotem.MaxLife * (double)native.GetValueOrDefault(Stat.SoulfeastTakePctMaximumLifeAsChaosDamage)
                + shield * (double)native.GetValueOrDefault(Stat.SoulfeastTakePctMaximumEnergyShieldAsChaosDamage)) / 100d,
                0, int.MaxValue);
        }
        var scaledProj = off.Attack.Projectile ?? off.Attack.Trap?.Projectile ?? proj;
        if (effect is 3990 or 8887 or 9771) scaledProj = proj;
        if (effect == 5100)
            scaledProj = scaledProj with { Metadata = "Metadata/Projectiles/MagmaOrbShort", Lobbed = true };
        var baseProj = useOverrideBase
            ? proj
            : (UnscaledBaseAttack(comp, effect, attack).Projectile
                ?? UnscaledBaseAttack(comp, effect, attack).Trap?.Projectile ?? proj);
        if (effect == 10016) scaledProj = proj;

        comp.SupportStatsByEffect.TryGetValue(effect, out var supp);
        var skillStats = GolemData.TrySkill(catalog, effect, comp.SkillLevel, out var ns) ? ns.Item2 : null;
        var layers = TemporaryLayers(comp.Monster);
        int Get(uint stat) => ActorScale.Saturate(
            (long)comp.Computed.StatValues.GetValueOrDefault(stat)
            + (supp?.GetValueOrDefault(stat) ?? 0)
            + (comp.Monster.BuffStats?.GetValueOrDefault(stat) ?? 0)
            + TemporaryStatSum(layers, stat)
            + (skillStats?.GetValueOrDefault(stat) ?? 0));

        var hand = useOffHand && comp.Computed.Weapons.OffHand is not null
            ? comp.Computed.Weapons.OffHand : comp.Computed.Weapons.MainHand;
        bool isBow = !attack.Spell && hand?.IsBow == true && Get(Stat.SkillCanFireArrows) != 0;

        var fromVec = ProjectileSession.Vector(from);
        var toVec = off.ProjectilesNova && effect != 9771 ? fromVec + new ProjectileVector(1, 0) : ProjectileSession.Vector(aim);
        if ((toVec - fromVec).Length < 0.5) toVec = fromVec + new ProjectileVector(1, 0);
        double distance = Math.Max(1, (toVec - fromVec).Length);

        // Projectiles rows give world units per second (ProjectileSpeed: 250/23 per cell), as a minion's shot reads them.
        double speed = Math.Max(1.0, ProjectileSpeed.CellsPerSecond(scaledProj.Speed, Get, Get));
        double maxRange = scaledProj.Lobbed || effect is 688 or 6873 ? distance : SystemSettings.Default.ProjectileMaximumRangeCells;
        double splashRadius = Math.Max(scaledProj.AreaRadius, off.Attack.AreaRadius);
        bool lightningArrow = effect is 1943 or 1944 or 12345;
        int extraTargets = lightningArrow ? Get(Stat.LightningArrowMaximumNumberOfExtraTargets) : 0;
        int nearbyRadius = lightningArrow
            ? SkillArea.Radius(Math.Max(18, Get(Stat.ActiveSkillBaseAreaOfEffectRadius)), Get, spell: false) : 0;

        bool explosiveArrow = effect == 1106;
        var baseProfile = new ProjectileProfile(scaledProj.Metadata)
        {
            Count = Math.Max(1, baseProj.Count),
            Speed = speed,
            Radius = Math.Max(1, scaledProj.CollisionRadius),
            SpreadRadians = scaledProj.SpreadRadians,
            Range = maxRange,
            Lobbed = scaledProj.Lobbed,
            DirectDamage = !scaledProj.Lobbed,
            SkipDeniedContacts = true,
            SkipDeniedReturnContacts = true,
            ExcludeTurnaroundTarget = true,
            ReturnOvershoot = 150,
            ContactArea = !explosiveArrow && !lightningArrow && !scaledProj.Lobbed && splashRadius > 0
                ? new("mercenary splash", splashRadius) : null,
            ContactTargets = extraTargets > 0 && nearbyRadius > 0 ? new("lightning-arrow-targets", extraTargets, nearbyRadius) : null,
            EndArea = scaledProj.Lobbed ? new("mercenary mortar", Math.Max(10, splashRadius)) : null,
            EndAreaReasons = scaledProj.Lobbed
                ? new HashSet<ProjectileEndReason> { ProjectileEndReason.Landing, ProjectileEndReason.Terrain } : null,
        };
        // Use the companion's selected hand. ArtShot already counted the skill's additional projectiles and arrows.
        int modGet(uint stat) => stat switch
        {
            Stat.MainHandWeaponType when hand?.IsBow == true => WeaponTypeStats.Bow,
            Stat.MainHandWeaponType when hand?.IsWand == true => WeaponTypeStats.Of("Wand"),
            Stat.ProjectileDistanceOverride when scaledProj.Lobbed => 0,
            Stat.NumberOfAdditionalProjectiles or Stat.NumberOfAdditionalArrows =>
                Get(stat) - (skillStats?.GetValueOrDefault(stat) ?? 0),
            _ => Get(stat),
        };
        var profile = effect == 10016
            ? GatewayProjectileSkillProfiles.Resolve("LancingSteel", scaledProj.Metadata, Get, speed, attack: true)
            : catalog.EffectId(effect) == "KineticBlastAltMercenary"
            ? GatewayProjectileSkillProfiles.Resolve("KineticBlastAltX", scaledProj.Metadata, Get, speed, attack: true)
                with { Radius = baseProfile.Radius, Range = baseProfile.Range, SkipDeniedContacts = true }
            : GatewayProjectileModifiers.Resolve(baseProfile, modGet, attack: !attack.Spell, arrows: isBow);
        if (effect == 3990) profile = MonsterTornadoShot(profile with { ContactArea = null }, distance, Get(Stat.TornadoShotNumOfSecondaryProjectiles));
        string? nativeProjectile = effect switch
        {
            5 => "FireballAltX",
            5100 => "RollingMagma",
            3160 or 3161 => "Barrage",
            938 => "Spark",
            11456 => "SplittingSteel",
            10038 => "ShatteringSteel",
            2262 => "IceShot",
            12349 => "VaalIceShot",
            2859 when attack.IsPlacedDeviceHit => "SpectralThrowAltY",
            2458 when attack.IsPlacedDeviceHit => "BallLightningAltX",
            _ => null,
        };
        if (nativeProjectile is not null)
        {
            profile = GatewayProjectileSkillProfiles.Resolve(nativeProjectile, scaledProj.Metadata, Get, speed,
                attack: !attack.Spell, arrows: isBow);
            profile = GatewayProjectileSkillProfiles.ScaleAreas(profile, nativeProjectile, Get, spell: attack.Spell)
                with { SkipDeniedContacts = true };
        }
        if (effect == 8887)
        {
            double stopRange = Math.Clamp(distance, 1, profile.Range);
            double deceleration = Math.Max(1, Get(Stat.DeceleratingProjectileSpeedVariationPlusPct)) / 100d;
            profile = profile with
            {
                Count = 1, Range = stopRange, ContactArea = null, EndArea = null,
                CannotChain = true, CannotFork = true, CannotSplit = true, CannotReturn = true,
                Legs = _ => new CompanionDeceleratingArrow(stopRange, speed, deceleration),
            };
        }
        if (effect == 9771) profile = profile with { Pierce = profile.CannotPierce ? 0 : -1, ContactArea = null };
        if (effect == 12083)
            profile = EyeOfWinterProfile("EyeOfWinter", Get, speed) with { SkipDeniedContacts = true };
        if (nativeProjectile == "BallLightningAltX")
            profile = profile with
            {
                Lobbed = false, Pierce = -1, ContactArea = null, EndArea = null, CannotReturn = true,
            };
        int count = Math.Clamp(Math.Max(1, profile.Count), 1, 24);
        if (effect == 5 && profile.EndArea is { } fireballExplosion)
        {
            int perExtra = Get(Stat.ActiveSkillHasSkillAreaOfEffectPlusPctFinalPerAdditionalProjectile);
            double scale = SkillArea.RadiusMultiplier((count - 1) * perExtra);
            profile = profile with { EndArea = fireballExplosion with { Radius = Math.Floor(fireballExplosion.Radius * scale) } };
        }
        double spread = off.ProjectilesNova ? Math.Tau
            : count > 1 && profile.SpreadRadians <= 0 ? 0.45 : profile.SpreadRadians;
        ProjectileNativeVolley? nativeVolley = off.ProjectilesNova
            ? new() { Nova = true }
            : volleyAngles is not null ? new() { Angles = volleyAngles(count, profile.Range) } : null;
        var ownStats = skillStats is null ? null : CompanionSkillStats(comp, effect, skillStats);
        if (effect == 938 && ownStats is not null)
        {
            double life = SkillDurationModifiers.Seconds(ownStats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                m.Effects.Stats.GetValueOrDefault, ownStats.GetValueOrDefault);
            if (life <= 0) return false;
            profile = ClientDrawnProfile(player, profile with
            {
                CannotReturn = true,
                NativeVolley = new() { Angles = RandomVolleyAngles(sequence, count, comp.EntityId, toVec - fromVec) },
            }, Get, sequence, toVec - fromVec, emitter: comp.EntityId);
            profile = SparkFlight(profile, sequence, comp.EntityId, life, Get(Stat.SparkRandomDurationPct));
        }
        if (Get(Stat.PowerSiphonBaseFireAtXTargets) is > 0 and var siphonLimit)
        {
            var direction = toVec - fromVec;
            double along = Math.Atan2(direction.Y, direction.X);
            var angles = player.Area.MonstersNear(from, profile.Range)
                .Where(entry => MinionMayTarget(entry.Value))
                .Select(entry => ProjectileSession.Vector(entry.Value.Walk.Position(now)) - fromVec)
                .Where(offset => offset.Length <= profile.Range && offset.X * direction.X + offset.Y * direction.Y >= 0)
                .OrderBy(offset => offset.Length)
                .Take(Math.Min(24, siphonLimit))
                .Select(offset => Math.Atan2(offset.Y, offset.X) - along)
                .ToArray();
            if (angles.Length == 0) angles = [0];
            count = angles.Length;
            nativeVolley = new() { Angles = angles };
        }
        profile = profile with { Count = count, SpreadRadians = spread, NativeVolley = nativeVolley ?? profile.NativeVolley };
        if (effect == 3730 && scaledProj.Lobbed && Get(Stat.MoltenStrikeProjectilesChainWhenImpactingGround) != 0)
            profile = profile with
            {
                GroundChains = profile.CannotChain ? 0 : Math.Max(0, profile.Chain + Get(Stat.MoltenStrikeChainCountPlus)),
                Chain = 0, GroundBounceKeepsRange = true,
            };
        if (effect == 10865)
            profile = profile with { Range = Math.Max(1, attack.Range), HitRule = new(ProjectileHitScope.Projectile), ContactArea = null };
        HashSet<ProjectileActorKey>? steelHits = effect == 10016 ? [] : null;
        double steelRepeat = Math.Max(0, 1 + Get(Stat.LancingSteelDamagePlusPctFinalAfterFirstHitOnTarget) / 100d);
        if (effect == 12361 && Get(Stat.ProjectilesForkAfterTravelingXUnitsDistance) is > 0 and var forkDistance)
            profile = profile with
            {
                Pierce = -1,
                Fork = Math.Clamp(profile.Fork, 0, 8),
                ForkAfterDistance = forkDistance,
            };
        if (effect == 10849)
            profile = profile with { Returns = true, ReturnOvershoot = 0 };
        if (effect == 12345)
        {
            int redirects = Math.Max(0, Get(Stat.VaalLightningArrowNumberOfRedirects));
            if (Get(Stat.VaalLightningArrowForkAndChainModifiersApplyToNumberOfRedirects) != 0)
                redirects += Math.Max(0, profile.Chain) + Math.Max(0, profile.Fork);
            profile = profile with
            {
                Pierce = -1, CannotChain = true, CannotFork = true, CannotReturn = true,
                Legs = i => new MercenaryLightningArrowLegs(speed, Math.Clamp(redirects, 0, 64), sequence + i),
            };
        }
        if (effect == 5294)
        {
            int ordinarySpeed = Get(Stat.ProjectileSpeedPlusPct) + Get(Stat.BaseProjectileSpeedPlusPct);
            int skillSpeed = Get(Stat.GalvanicArrowProjectileSpeedPlusPct);
            int areaSpeedBonus = Get(Stat.ShrapnelShotRadiusPlusPct)
                + (Get(Stat.AdditiveArrowSpeedModifiersApplyToAreaOfEffect) != 0 ? ordinarySpeed + skillSpeed : 0);
            int ConeStat(uint key) => key == SkillArea.Increase
                ? ActorScale.Saturate((long)Get(key) + areaSpeedBonus) : Get(key);
            int radius = SkillArea.Radius(SkillArea.BaseRadius("GalvanicArrow", Get), ConeStat, spell: false);
            double flightScale = Math.Max(.01, 1 + (ordinarySpeed + skillSpeed) / 100d)
                * Math.Max(.01, 1 + Get(Stat.SupportSlowerProjectilesProjectileSpeedPlusPctFinal) / 100d)
                * Math.Max(.01, 1 + Get(Stat.ActiveSkillProjectileSpeedPlusPctFinal) / 100d);
            profile = profile with
            {
                Speed = profile.Speed * Math.Max(1d, 100d + ordinarySpeed + skillSpeed) / Math.Max(1d, 100d + ordinarySpeed),
                Range = Math.Min(profile.Range, Math.Max(1, 40 * flightScale)),
                ContactArea = null,
                LaunchArea = new("galvanic cone", radius) { ConeHalfAngle = Math.PI / 4, ReplacesDirectContact = false },
            };
        }
        if (catalog.EffectId(effect) == "KineticBoltMercenary")
            profile = GatewayProjectileSkillProfiles.WithKineticBoltLegs(profile, sequence);
        double returnMultiplier = ProjectileReturn.DamageMore(Get);
        var strikeElement = comp.StrikeElement; // this use's: the next Wild Strike rolls another while this one flies
        bool spectralTrap = nativeProjectile == "SpectralThrowAltY";
        if (spectralTrap)
        {
            double thrown = profile.Speed;
            double deceleration = Math.Max(.01, 1 + Get(Stat.SpectralThrowProjectileDecelerationPlusPct) / 100d);
            profile = profile with
            {
                Legs = _ => new SpectralThrowLegs(thrown, deceleration),
                LegLeash = SpectralThrowLegs.Leash(thrown, deceleration),
                ReturnOvershoot = 0,
                ReturnSpeedMultiplier = profile.ReturnSpeedMultiplier * SpectralThrowLegs.ReturnSpeedMultiplier,
            };
        }
        bool canReturn = (profile.Returns || profile.ReturnChancePercent > 0) && !profile.CannotReturn;

        var owner = session.ActorKey(comp.EntityId, m);
        double flightCells = scaledProj.Lobbed ? distance : profile.Range;
        var landing = landings?.Invoke(count);
        var presentation = MonsterProjectilePresentation(catalog.Clips(scaledProj.Metadata), landing?.Seconds ?? flightCells / profile.Speed);
        if (attack.Release?.Point is { } launch)
            presentation = (presentation ?? new ProjectilePresentation()) with { LaunchHeight = launch.HeightSteps };
        if (flightVisual is not null)
            presentation = (presentation ?? new ProjectilePresentation()) with { FlightVisual = flightVisual };

        double luminaryMore = CompanionLuminaryDamageMore(player, comp);
        bool Current() => CompanionContactCurrent(player, session, comp);
        bool CanLaunch() => Current()
            && (emitter is null || effect is not (12003 or 10882) || CompanionFiringTotemAlive(player, emitter));
        MonsterEssenceDrain.Cast? drain = null;
        if (effect == 5513 && ownStats is not null && !DamageStats.Prohibited(DamageType.Chaos, Get))
        {
            int Own(uint key) => ownStats.GetValueOrDefault(key);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => m.Effects[key], Own)
                * Math.Max(0, 1 + Get(Stat.SiphonDurationPlusPct) / 100d);
            double increased = DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get)
                + Get(Stat.ChaosDamagePlusPct) + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct)
                + Get(Stat.DamageOverTimePlusPctWithSpells) + Get(Stat.EssenceDrainDamagePlusPct);
            double multiplier = 1 + (Get(Stat.DotMultiplierPlus) + (double)Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d;
            double dps = Own(Stat.BaseChaosDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100)
                * Math.Max(0, multiplier) * DamageStats.SkillDotMore(DamageType.Chaos, Get) * luminaryMore;
            if (dps > 0 && seconds > 0)
                drain = new(dps, seconds, Math.Max(0, Get(Stat.SiphonLifeLeechFromDamagePermyriad)), attack.SkillId)
                {
                    SourceId = comp.EntityId, CanSpread = false,
                    RecoverLife = life =>
                    {
                        if (!Current() || m.Effects[Stat.CannotRecoverLife] != 0) return;
                        if (m.Life == m.MaxLife)
                        {
                            comp.DrainRecoveryCarry = 0;
                            return;
                        }
                        double recovery = life + comp.DrainRecoveryCarry;
                        uint gained = (uint)Math.Min(m.MaxLife - m.Life, Math.Floor(recovery));
                        m.Life += gained;
                        comp.DrainRecoveryCarry = m.Life == m.MaxLife ? 0 : recovery - gained;
                        if (gained > 0) player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
                    },
                };
        }

        int damagePerRemainingChain = effect == 10791 ? Get(Stat.CobraLashHitAndAilmentDamagePlusPctFinalForEachRemainingChain) : 0;
        bool creepingFrost = catalog.EffectId(effect) == "CreepingFrostTrapMercenary" && ownStats is not null;
        MonsterContagion.Cast? soulrend = null;
        if (effect == 10413 && ownStats is not null)
        {
            int Own(uint key) => ownStats.GetValueOrDefault(key);
            int radius = NonPlayerSkillRadius(player, SoulrendRadius, ownStats, spell: true, effect, m.Effects.Stats);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => m.Effects[key], Own);
            double increased = DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get)
                + Get(Stat.ChaosDamagePlusPct) + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct)
                + Get(Stat.DamageOverTimePlusPctWithSpells) + Get(Stat.SoulrendDamagePlusPct);
            double multiplier = 1 + (Get(Stat.DotMultiplierPlus) + (double)Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d;
            double dps = Own(Stat.BaseChaosDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100)
                * Math.Max(0, multiplier) * DamageStats.SkillDotMore(DamageType.Chaos, Get) * luminaryMore;
            if (dps > 0 && radius > 0 && seconds > 0 && !DamageStats.Prohibited(DamageType.Chaos, Get))
            {
                soulrend = new(dps, seconds, radius);
                const long interval = ProjectileRuntime.TickQuanta;
                profile = profile with
                {
                    Pierce = -1, ContactArea = null, Steering = SoulrendSteering(session),
                    Pulse = new(SoulrendPulseStage, radius, interval)
                    {
                        HitRule = new(ProjectileHitScope.Projectile, ProjectileRepeat.Interval, interval),
                    },
                };
            }
        }

        ProjectileHitResult ApplyProjectileHit(ProjectileSession s, ProjectileDamage contact,
            double hitScale = 1.0, double? ailmentScale = null, bool explosiveBlast = false)
        {
            if (!Current() || !CurrentGameWork || player.Closed || player.LeavingArea)
                return ProjectileHitResult.Miss;
            // Outgoing strike follow-ups pass through the enemy they came from (Frost Blades, Wild Strike);
            // returning projectiles (Phase > 0) may hit it.
            if ((contact.Phase == 0 && contact.Target.Id == excludeTarget)
                || player.Area.Monsters.GetValueOrDefault(contact.Target.Id) is not { } victim || !MinionMayTarget(victim))
                return ProjectileHitResult.Miss;
            double hitAt = Math.Max(AreaTime(player), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
            if (contact.Stage == SoulrendPulseStage && soulrend is not null)
                return ApplySoulrendDamage(player, contact.Target.Id, victim, soulrend, hitAt);
            if (steelHits?.Contains(contact.Target) == true)
                contact = contact with { Multiplier = contact.Multiplier * steelRepeat };
            var hitOff = EvaluateForEffectLocked(player, comp, effect, attack, victim, hitAt, useOffHand, useOverrideBase, strikeElement,
                piercedTarget: !contact.IsArea && contact.PiercesTarget, iceShotCone: contact.Stage == "ice-shot-cone",
                explosiveBlast: explosiveBlast);
            double chainsMore = Math.Max(0, 1 + (double)damagePerRemainingChain * contact.Projectile.ChainsRemaining / 100);
            double farShotMore = !attack.Spell && !attack.Secondary && m.Effects[Stat.PlayerFarShot] != 0
                ? WardBreakEffects.FarShot(contact.Projectile.Distance) : 1.0;
            double phaseScale = contact.Multiplier * (contact.Phase > 0 ? returnMultiplier : 1.0) * chainsMore * farShotMore;
            hitOff = ScaleCompanionOffence(hitOff, phaseScale * hitScale, phaseScale * (ailmentScale ?? hitScale));
            if (ignoreProjectileEvasion) hitOff = hitOff with { IgnoreEvasion = true };
            bool hit = CommitCompanionSingleHitLocked(player, comp, contact.Target.Id, victim, hitOff, hitAt, isProjectile: !contact.IsArea,
                sequence: sequence);
            if (hit) steelHits?.Add(contact.Target);
            if (hit)
            {
                if (!contact.IsArea && drain is not null && !victim.Dead && victim.Life > 0)
                    EssenceDrainOnHitLocked(contact.Target.Id, victim, drain, hitAt);
                if (!creepingFrost && effect is not (688 or 6873) && attack.Ground is { } ground)
                {
                    var unscaledGround = useOverrideBase ? attack : UnscaledBaseAttack(comp, effect, attack);
                    AddCompanionGroundLocked(comp, effect, unscaledGround, victim.Walk.Position(hitAt), ground.Radius, ground.Seconds, hitAt);
                }
                s.Enqueue(() => PublishMinionOutcomes(player));
            }
            return hit ? ProjectileHitResult.Hit : ProjectileHitResult.Miss;
        }

        var offense = new ObjectProjectileOffense($"mercenary 0x{comp.EntityId:x} {scaledProj.Metadata}",
            (s, contact) => ApplyProjectileHit(s, contact))
        {
            Quiet = true,
            Presentation = presentation,
            Ensnare = effect == 10872 ? CaptureEnsnare(Get, Get) : null,
            OnEnd = creepingFrost ? value =>
            {
                if (Current())
                    session.CreepingGroundAtEnd(value, effect, ownStats!, m.Effects.Stats);
            } : null,
        };
        if (explosiveArrow && ownStats is not null)
        {
            double duration = SkillDurationModifiers.Seconds(ownStats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                m.Effects.Stats.GetValueOrDefault, key => ownStats.GetValueOrDefault(key)
                    + (key == Stat.SkillEffectDurationPlusPct ? Get(Stat.ExplosiveArrowDurationPlusPct) : 0));
            int limit = Math.Clamp(Get(Stat.ExplosiveArrowStackLimit), 1, 256);
            var fuseArea = NonPlayerSkillAreaStats(player, ownStats, effect, m.Effects.Stats);
            int FuseAreaStat(uint key) => key == SkillArea.BaseIncreased
                ? ActorScale.Saturate((long)fuseArea.GetValueOrDefault(key) + Get(Stat.ExplosiveArrowRadiusPlusPct))
                : fuseArea.GetValueOrDefault(key);
            var explosion = offense;
            if (duration > 0)
                offense = offense with
                {
                    OnEnd = end =>
                    {
                        if (!Current()) return;
                        session.AddSpectreExplosiveFuse(end, Math.Max(1, ProjectileRuntime.Time(duration)), limit, (use, at, fuses) =>
                        {
                            if (!Current()) return;
                            double hitMore = Math.Max(0, 1 + fuses * Get(Stat.ExplosiveArrowHitDamagePlusPctFinalPerStack) / 100d);
                            double ailmentMore = Math.Max(0, 1 + fuses * Get(Stat.ExplosiveArrowAilmentDamagePlusPctFinalPerStack) / 100d);
                            int baseRadius = Math.Max(0, 15 + fuseArea.GetValueOrDefault(Stat.ActiveSkillBaseRadiusPlus)
                                + Math.Min(Get(Stat.ExplosiveArrowMaximumBonusExplosionRadius),
                                    fuses * Get(Stat.FuseArrowExplosionRadiusPlusPerFuseArrowOrb)));
                            double radius = SkillArea.Radius(baseRadius, FuseAreaStat, spell: false);
                            var blast = explosion with
                            {
                                Hit = (s, hit) => ApplyProjectileHit(s, hit, hitScale: fuses * hitMore,
                                    ailmentScale: fuses * ailmentMore, explosiveBlast: true),
                            };
                            if (radius > 0 && (hitMore > 0 || ailmentMore > 0))
                                session.ImpactSpectreExplosiveFuse(use with { Payload = blast }, at, radius, "mercenary-explosive-arrow");
                        }, fixedDeadline: true);
                    },
                };
        }

        if (effect == 8887 && m.Variety is { } variety)
        {
            const int burst = 6943;
            var localExplosion = attack.ComboSteps?.FirstOrDefault(step => step.ChildEffect == burst)?.ChildAttack
                ?? BossKits.AttackFor(player, variety, m.Level, burst, attack.SkillId);
            int radius = NonPlayerSkillRadius(player, 12, ownStats ?? new Dictionary<uint, int>(),
                spell: localExplosion.Spell, burst, m.Effects.Stats);
            offense = offense with { OnEnd = end =>
            {
                if (!Current()) return;
                var cell = ((int)Math.Round(end.Position.X), (int)Math.Round(end.Position.Y));
                ApplyCompanionAreaDamageLocked(player, comp, burst, localExplosion, cell,
                    localExplosion.AreaRadius > 0 ? localExplosion.AreaRadius : radius, ProjectileWorldTime(player), useOffHand,
                    useOverrideBase: true, sequence: sequence);
                session.Enqueue(() => PublishMinionOutcomes(player));
            } };
        }
        if (effect is 688 or 6873 && ownStats is not null)
        {
            var own = ownStats;
            var caster = m.Effects.Stats;
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration), caster.GetValueOrDefault,
                key => own.GetValueOrDefault(key) + (effect == 688 && key == Stat.SkillEffectDurationPlusPct
                    ? Get(Stat.CausticArrowDurationPlusPct) : 0));
            var groundArea = NonPlayerSkillAreaStats(player, own, effect, caster);
            int basis = SkillArea.BaseRadius(effect == 688 ? "CausticArrow" : "DropArrow", groundArea.GetValueOrDefault);
            int radius = SkillArea.Radius(groundArea.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius) > 0
                ? basis : effect == 688 ? 20 : 12, groundArea.GetValueOrDefault, spell: false);
            double dps = (effect == 688 ? ChaosGroundDps(Get, own.GetValueOrDefault, Stat.CausticArrowDamagePlusPct)
                : FireSpellGroundDps(player, own, caster, groundArea, duration,
                    own.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute), playerCaster: false)) * luminaryMore;
            if (duration > 0 && radius > 0 && dps > 0)
            {
                var art = GroundArt.Of("CausticCloud", own.GetValueOrDefault(Stat.GroundCausticArtVariation))
                    ?? GroundArt.Of("CausticCloud", 2);
                offense = offense with { OnEnd = end =>
                {
                    if (!Current()) return;
                    if (effect == 688) session.PlaceCausticGround(end.Position, radius, duration, dps, art);
                    else session.PlaceDamageGround(end.Position, radius, duration, DamageType.Fire, dps, end.At,
                        own.GetValueOrDefault(Stat.GroundFireArtVariation));
                } };
            }
        }
        if (riteTotem is not null && riteBacklash > 0)
        {
            bool paid = false;
            offense = offense with
            {
                OnSpawn = _ =>
                {
                    if (paid || !Current() || !CompanionFiringTotemAlive(player, riteTotem)) return;
                    paid = true;
                    uint id = riteTotem.ObjectId;
                    int resistance = (riteTotem.Variety is { } variety
                        ? Monsters.BaseResistance(variety, riteTotem.Level, DamageType.Chaos) ?? 0 : 0)
                        + riteTotem.Effects[Stat.ChaosDamageResistancePct];
                    int damage = DamageModel.Mitigate(riteBacklash, resistance);
                    int lifeDamage = AbsorbMonsterEnergyShieldLocked(player.Area, riteTotem, damage, damage, ProjectileWorldTime(player));
                    riteTotem.Life -= Math.Min(riteTotem.Life, (uint)Math.Max(0, lifeDamage));
                    player.Area.Life.Set(id, AreaLife.LifePool, riteTotem.Life);
                    if (riteTotem.Life != 0) return;
                    comp.WeaponFighters.Remove(id);
                    if (RetireCompanionSentinelLocked(player, id, riteTotem))
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(id), null,
                            WorldId: id, RemovesObject: true));
                    session.Enqueue(() => PublishMinionOutcomes(player));
                },
            };
        }
        if (effect == 2761 && attack.IsPlacedDeviceHit && ownStats is not null
            && Get(Stat.LightningTrapProjectilesLeaveShockingGround) != 0
            && GroundKindOf("Lightning") is { ArtCells: > 0 } shockedGround)
        {
            int radius = Math.Max(1, (int)Math.Round(shockedGround.ArtCells));
            int shock = Get(Stat.ShockedGroundBaseMagnitudeOverride);
            double seconds = SkillDurationModifiers.Seconds(ownStats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                m.Effects.Stats.GetValueOrDefault, ownStats.GetValueOrDefault, SkillDurationModifiers.Kinds.Vaal);
            var caster = new Dictionary<uint, int>(m.Effects.Stats);
            if (seconds > 0 && shock > 0)
            {
                var marker = new ProjectileProfile(scaledProj.Metadata)
                    { HideVisual = true, DirectDamage = false, Speed = 1, Range = .01 };
                profile = profile with
                {
                    Pierce = -1,
                    TravelEmission = new(marker, Interval: Math.Max(1, ProjectileRuntime.Time(radius / profile.Speed)))
                    {
                        ChildPayload = parent => parent is ObjectProjectileOffense source
                            ? source with { OnEnd = end =>
                            {
                                if (Current()) PlaceAlliedShockedGroundLocked(player,
                                    ((int)Math.Round(end.Position.X), (int)Math.Round(end.Position.Y)),
                                    radius, shock, seconds, caster, ProjectileWorldTime(player));
                            } }
                            : parent,
                    },
                };
            }
        }
        if (effect == 9771)
        {
            var parentHit = offense.Hit;
            double more = Math.Max(0, 1 + Get(Stat.VirulentArrowPodProjectileDamagePlusPctFinal) / 100d);
            var thorn = offense with { Presentation = null,
                Hit = (s, hit) => parentHit(s, hit with { Multiplier = hit.Multiplier * more }) };
            offense = offense with { OnSpawn = arrow => session.ScheduleScourgePods(arrow,
                Math.Clamp(Get(Stat.ScourgeArrowXPodsPerProjectile), 0, 32), Get(Stat.VirulentArrowNumberOfPodProjectiles),
                0, thorn, Current) };
        }
        if (effect == 12243 && ownStats is not null)
        {
            int Own(uint key) => ownStats.GetValueOrDefault(key);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), m.Effects.Stats.GetValueOrDefault,
                key => Own(key) + (key == Stat.SkillEffectDurationPlusPct ? Get(Stat.CausticArrowDurationPlusPct) : 0),
                SkillDurationModifiers.Kinds.Vaal);
            double dps = ChaosGroundDps(Get, Own, Stat.CausticArrowDamagePlusPct) * luminaryMore;
            int radius = NonPlayerSkillRadius(player, 20, ownStats, spell: false, effect, m.Effects.Stats);
            var art = GroundArt.Of("CausticCloud", Own(Stat.VaalCausticArrowGroundArtVariation)) ?? GroundArt.Of("CausticCloud", 2);
            if (duration > 0 && dps > 0 && radius > 0)
                offense = offense with { OnSpawn = flight => StartCompanionCausticTrail(session, flight, radius, duration, dps, art, Current) };
        }
        if (effect == 10849 && ownStats is not null)
        {
            double lifetime = SkillDurationModifiers.Seconds(ownStats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                key => m.Effects[key], ownStats.GetValueOrDefault);
            int capacity = Math.Clamp(Get(Stat.MaximumNumberOfSnappingAdderProjectiles), 0, 256);
            if (lifetime > 0 && capacity > 0)
                offense = offense with
                {
                    OnReturn = flight =>
                    {
                        if (!Current()) return;
                        comp.VenomBlades.RemoveAll(blade => blade.Expires <= session.Runtime.Now);
                        if (comp.VenomBlades.Count < capacity)
                            comp.VenomBlades.Add((session.Runtime.Now + ProjectileRuntime.Time(lifetime), flight.Use));
                    },
                };
        }
        var emitterKey = emitter is null ? owner : session.ActorKey(emitter.ObjectId, emitter);
        var use = new ProjectileUse(profile, owner, emitterKey, 1, fromVec, toVec)
        {
            EnemyContactsFrom = Get(Stat.CloseRangeEnemiesAvoidYourProjectiles) != 0
                ? TargetAccuracy.CloseRangeCells : 0,
            Payload = offense,
            ReturnAnchor = canReturn && !spectralTrap ? owner : null,
            ReturnPoint = spectralTrap ? fromVec : null,
            ProjectileTargets = landing?.Targets,
            ProjectileSpeeds = landing?.Speeds,
            Sequence = sequence,
        };
        if (effect == 12024)
        {
            var helix = SpectralHelixProfile(profile with { ContactArea = null }, Get);
            use = ReleaseSpectralHelix(use with { Profile = helix }, Get(Stat.SpectralHelixRotationsPct), useOffHand);
        }
        if (steelHits is not null)
            use = AimLancingSteelCluster(session, use with { CanEmit = Current }, Get(Stat.LancingSteelTargetingRangePlusPct), steelHits.Contains);
        if (effect == 6273 && ownStats is not null)
        {
            const string shardArt = "Metadata/Projectiles/TrarthanShieldThrowSecondary";
            double more = Math.Max(0, 1 + Get(Stat.ThrownShieldSecondaryProjectileDamagePlusPctFinal) / 100d);
            // The native additional projectiles belong to the lodged shield, not its single carrier.
            var shard = GatewayProjectileModifiers.Resolve(
                GatewayProjectileDefaults.Create(shardArt, Get, catalog.Projectile(shardArt)?.Speed ?? scaledProj.Speed),
                Get, attack: true);
            var burst = new ProjectileEmissionRecipe(shard, Radial: true)
            {
                ChildPayload = _ => offense with
                {
                    Hit = (s, hit) => ApplyProjectileHit(s, hit, hitScale: more),
                },
                ExcludeImpactTarget = true,
                EndReasons = new HashSet<ProjectileEndReason> { ProjectileEndReason.Distance, ProjectileEndReason.Terrain },
            };
            use = StationaryShieldRelease(use with
            {
                CanEmit = Current,
                ReturnAnchor = null,
                Profile = profile with
                {
                    Count = 1, CountConsumer = ProjectileCountConsumer.Children, EndEmission = burst, Pierce = -1,
                    ContactArea = null, CannotReturn = true, NativeVolley = null,
                },
            }, ownStats.GetValueOrDefault);
        }
        if (effect == 10882 && emitter is not null && ownStats is not null)
        {
            int arrows = Math.Clamp(Get(Stat.BaseNumberOfArrows) + Get(Stat.NumberOfAdditionalProjectiles), 0, 256);
            var area = NonPlayerSkillAreaStats(player, ownStats, effect, m.Effects.Stats);
            int radius = SkillArea.Radius(SkillArea.BaseRadius("ArtilleryBallista", area.GetValueOrDefault),
                area.GetValueOrDefault, spell: false);
            var points = ArtilleryLandings(fromVec, toVec, arrows, Get(Stat.ArtilleryBallistaCrossStrafePattern) != 0,
                false, attack.Range, []);
            ScheduleCompanionRainImpacts(session, use, points, radius, .35, .04, "Artillery Ballista",
                "Metadata/Effects/Spells/mortar_totem/arrow_down.ao", "Metadata/Effects/Spells/mortar_totem/impact.ao", Current);
        }
        else if (effect == 5271 && ownStats is not null)
        {
            int arrows = Math.Clamp(Get(Stat.BaseNumberOfArrows) + Get(Stat.NumberOfAdditionalProjectiles), 0, 256);
            int radius = NonPlayerSkillRadius(player, Math.Max(10, ownStats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius)),
                ownStats, spell: false, effect, m.Effects.Stats);
            double interval = Math.Max(0, Get(Stat.BlastRainArrowDelayMs)) / 1000d;
            ScheduleCompanionRainImpacts(session, use, Enumerable.Repeat(toVec, arrows).ToArray(), radius, .35, interval,
                "Icicle Rain", "Metadata/Effects/Spells/blast_rain/arrow_drop.ao",
                "Metadata/Effects/Spells/blast_rain/blastrainexplosion_aoe.ao", Current);
        }
        else if (effect == 5269 && ownStats is not null)
        {
            var caster = m.Effects.Stats;
            double seconds = SkillDurationModifiers.Seconds(ownStats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, ownStats.GetValueOrDefault);
            var burn = BowRainBurnDamage(null, ownStats, caster, seconds, false, false, false, luminaryMore);
            var area = NonPlayerSkillAreaStats(player, ownStats, effect, caster);
            int radius = SkillArea.Radius(area.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius),
                area.GetValueOrDefault, spell: false);
            int wave = SkillArea.Radius(area.GetValueOrDefault(Stat.ActiveSkillBaseSecondaryAreaOfEffectRadius),
                area.GetValueOrDefault, spell: false);
            int localSpeed = Math.Max(-90, Get(Stat.AttackSpeedPlusPct) + Get(Stat.ProjectileSpeedPlusPct) / 2);
            var rainUse = use with { CanEmit = Current };
            if (burn.DamagePerSecond > 0 && burn.RemainingSeconds > 0)
            {
                var burning = offense with
                {
                    Hit = (s, hit) =>
                    {
                        var result = ApplyProjectileHit(s, hit);
                        if (result == ProjectileHitResult.Hit && player.Area.Monsters.TryGetValue(hit.Target.Id, out var enemy)
                            && !enemy.Dead)
                            ApplyTrarthusBurn(player, hit.Target.Id, enemy, burn, ProjectileWorldTime(player));
                        return result;
                    },
                };
                rainUse = rainUse with { Payload = burning };
            }
            ScheduleTrarthusBlastRain(session, rainUse, radius, wave, localSpeed, burn, now, Current);
        }
        else if (effect is 3160 or 3161 && Get(Stat.ProjectilesBarrage) != 0)
        {
            int shots = Math.Clamp(count + Get(Stat.BarrageNumOfAdditionalProjectiles), 1, 24);
            int extra = Math.Clamp(Get(Stat.BarrageFinalVolleyFiresXAdditionalProjectilesSimultaneously), 0, 24);
            double interval = Math.Max(.03, attack.Seconds / (2 * shots));
            int generation = m.ActionGeneration;
            m.BusyUntil = Math.Max(m.BusyUntil, now + shots * interval);
            long start = session.Runtime.Now;
            for (int i = 0; i < shots; i++)
            {
                int ordinal = i;
                int arrows = i == shots - 1 ? 1 + extra : 1;
                var volley = profile with { Count = arrows, NativeVolley = null, SequentialDelay = 0,
                    SpreadRadians = arrows == 1 ? 0 : Math.Max(.2, profile.SpreadRadians) };
                session.Schedule(start + ProjectileRuntime.Time(ordinal * interval), () => Current() && m.ActionGeneration == generation, () =>
                {
                    double angle = Get(Stat.NoBarrageProjectileSpread) != 0 ? 0 : (AreaRng(player).NextDouble() - .5) * Math.PI / 36;
                    return use with { Profile = volley, Aim = fromVec + (toVec - fromVec).Rotate(angle) };
                });
            }
        }
        else if (effect == 9781 && ownStats is not null)
        {
            var caster = m.Effects.Stats;
            int Own(uint key) => ownStats.GetValueOrDefault(key);
            var (radius, podSpread) = RainArea(player, "ToxicRain", effect, ownStats, caster, playerCaster: false);
            int arrows = GatewayProjectileDefaults.Resolve("Metadata/Projectiles/DefaultArrow", Get, 1000, true, true).Count;
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), caster.GetValueOrDefault, Own);
            double dps = ToxicPodDps(Get, Own) * luminaryMore;
            long land = session.Runtime.Now + ProjectileRuntime.Time(.35);
            var podUse = use with { CanEmit = Current };
            if (radius > 0 && duration > 0)
                foreach (var at in RainLandings("ToxicRain", toVec, Math.Clamp(arrows, 1, 256), podSpread, [], AreaRng(player)))
                {
                    var cell = ((int)Math.Round(at.X), (int)Math.Round(at.Y));
                    if (!player.Layout.WalkableFor(cell.Item1, cell.Item2, 0) || !MeleeArcSight(player, from, cell)) continue;
                    session.ScheduleContact(land, Current, () =>
                    {
                        session.RainImpact(podUse, at, new("Toxic Rain landing", radius));
                        session.RainArt(at, Art.ObjectModel("toxic_rain_spore", 0), duration, clip: 1, endClip: (2, .966));
                        session.PlaceToxicPod(podUse, at, radius, duration, dps,
                            -Get(Stat.RainOfSporesVinesMovementSpeedPlusPctFinal),
                            -Get(Stat.MinimumRainOfSporesMovementSpeedPlusPctFinalCap), Art.Animated("toxic_rain_explode", 0));
                    });
                }
        }
        else if (effect == 9503 && ownStats is not null)
        {
            var area = NonPlayerSkillAreaStats(player, ownStats, effect, m.Effects.Stats);
            double radiusScale = (100d + SkillArea.RadiusPercent(area.GetValueOrDefault, spell: false)) / 100;
            int radius = (int)(10 * radiusScale);
            int arrows = Math.Clamp(GatewayProjectileDefaults.Resolve("Metadata/Projectiles/DefaultArrow", Get, 1000, true, true).Count, 1, 256);
            var enemies = player.Area.MonstersNear(aim, Math.Max(50, 4 * arrows * radiusScale))
                .Where(entry => MinionMayTarget(entry.Value)).Select(entry => ProjectileSession.Vector(entry.Value.Walk.Position(now))).ToArray();
            int fallSpeed = Get(Stat.AttackSpeedPlusPct) + (Get(Stat.ProjectileSpeedPlusPct)
                + Get(Stat.BaseArrowSpeedPlusPct) + Get(Stat.BaseProjectileSpeedPlusPct)) / 2;
            double fallTime = 100d / (100 + Math.Max(-99, fallSpeed));
            bool Clear(ProjectileVector point)
            {
                var cell = ((int)point.X, (int)point.Y);
                return player.Layout.WalkableFor(cell.Item1, cell.Item2, 0) && MeleeArcSight(player, from, cell);
            }
            if (radius > 0 && Clear(toVec))
                foreach (var (at, ring) in RainSaturationRings(toVec, arrows, radiusScale, enemies, Clear, AreaRng(player)))
                {
                    long land = session.Runtime.Now + ProjectileRuntime.Time(.5 * Math.Min(2.4, fallTime)
                        + ring * .21 * Math.Clamp(fallTime, .5, 2));
                    session.ScheduleContact(land, Current, () =>
                    {
                        session.RainImpact(use, at, new("Rain of Arrows of Saturation", radius));
                        session.RainArt(at, Art.Animated("expanding_rain_of_arrows_explosion", 0), 1, radius);
                    });
                }
        }
        else if (effect == 11062 && ownStats is not null)
        {
            var caster = m.Effects.Stats;
            double burnSeconds = SkillDurationModifiers.Seconds(ownStats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration),
                caster.GetValueOrDefault, ownStats.GetValueOrDefault, SkillDurationModifiers.Kinds.Secondary);
            var burn = BowRainBurnDamage(null, ownStats, caster, burnSeconds, false, false, false, luminaryMore);
            double more = Math.Max(0, 1 + Get(Stat.NapalmArrowDetonationHitDamagePlusPctFinal) / 100d);
            var blast = offense with
            {
                Hit = (s, hit) =>
                {
                    var result = ApplyProjectileHit(s, hit, hitScale: more);
                    if (result == ProjectileHitResult.Hit && burn.DamagePerSecond > 0 && burn.RemainingSeconds > 0
                        && player.Area.Monsters.TryGetValue(hit.Target.Id, out var enemy) && !enemy.Dead)
                        ApplyConflagrationBurn(player, hit.Target.Id, enemy, burn, ProjectileWorldTime(player));
                    return result;
                },
            };
            ReleaseConflagration(session, use with { CanEmit = Current }, attack.SkillId, effect, ownStats, caster, luminaryMore,
                false, false, now, blast);
        }
        else if (effect == 12014 && ownStats is not null)
            ReleaseStormRain(session, use with
            {
                CanEmit = Current,
                Profile = profile with { Range = Math.Max(1, attack.Range) },
            }, "StormRain", attack.SkillId, effect, ownStats, m.Effects.Stats, now);
        else if (effect is 5269 or 5271 or 9503 or 9781 or 10882 or 11062 or 12014) return false;
        else session.Schedule(session.Runtime.Now, CanLaunch, () => use);
        return true;
    }

    static bool ApplyCompanionAreaDamageLocked(Player player, CompanionRuntime comp, int effect, MonsterAttack attack,
        (int X, int Y) center, double radius, double now, bool useOffHand, bool useOverrideBase = false, double damageScale = 1.0,
        uint excludeTarget = 0, ushort sequence = 0xffff, bool intimidatingExert = false, bool lineOfSight = false,
        double ailmentScale = 1, bool immolationExplosion = false, bool unavoidable = false,
        List<(int X, int Y)>? struck = null, Func<uint, (int X, int Y), bool>? contactFilter = null, DamageType? strikeElement = null,
        Action<uint>? onHit = null, (int X, int Y)? chargedFrom = null)
    {
        if (attack.Damage.IsZero || radius <= 0) return false;
        bool landed = false;
        foreach (var (enemyId, enemy) in player.Area.MonstersNear(center, radius + 8).ToArray())
        {
            if (enemyId == excludeTarget || !MinionMayTarget(enemy)) continue;
            var at = enemy.Walk.Position(now);
            if (Dist(center, at) > radius + Math.Max(0, LivingCollision.Size(enemy))
                || lineOfSight && !MeleeArcSight(player, center, at) || contactFilter?.Invoke(enemyId, at) == false) continue;
            var off = EvaluateForEffectLocked(player, comp, effect, attack, enemy, now, useOffHand, useOverrideBase, strikeElement);
            double more = damageScale;
            if (attack.DamageMoreAtAreaCentre != 0 && Dist(center, at) <= radius / 3)
                more *= Math.Max(0, 1 + attack.DamageMoreAtAreaCentre / 100d);
            off = ScaleCompanionOffence(off, more, more * ailmentScale);
            if (unavoidable) off = off with { IgnoreEvasion = true };
            if (chargedFrom is { } start)
                off = off with { Attack = off.Attack with {
                    StunThresholdReductionPct = MonsterSkills.ChargeStunReduction(off.SkillStats, start, center) } };
            if (CommitCompanionSingleHitLocked(player, comp, enemyId, enemy, off, now, isProjectile: false, sequence: sequence,
                intimidatingExert: intimidatingExert, ailmentScale: ailmentScale, immolationExplosion: immolationExplosion))
            {
                landed = true;
                struck?.Add(at);
                onHit?.Invoke(enemyId);
            }
        }
        return landed;
    }

    static CompanionOffence EvaluateForEffectLocked(Player player, CompanionRuntime comp, int effect,
        MonsterAttack fallbackAttack, SpawnedMonster? target, double now, bool useOffHand, bool useOverrideBase = false,
        DamageType? strikeElement = null, bool piercedTarget = false, bool iceShotCone = false, bool explosiveBlast = false)
    {
        var baseEntry = useOverrideBase
            ? new MonsterKitSkill(effect, fallbackAttack, 0)
            : (comp.BaseKit.FirstOrDefault(k => k.Effect == effect) ?? new MonsterKitSkill(effect, fallbackAttack, 0));
        comp.SupportStatsByEffect.TryGetValue(effect, out var supp);
        CompanionLinkOffence linkOff = player.Companion is { } ac && ac.EntityId == comp.EntityId
            ? CompanionLinkOffenceAt(player, ac, PlayerStatValues(player), now)
            : default;
        var here = comp.Monster.Walk.Position(now);
        int ownerMeleeMore = 0;
        if (!useOverrideBase)
            foreach (var summon in comp.ActiveSummons)
                if (summon.OwnerMeleeDamageMore > ownerMeleeMore && now < summon.ExpiresAt
                    && Dist(here, summon.At) <= summon.OwnerActivationRange)
                    ownerMeleeMore = summon.OwnerMeleeDamageMore;
        linkOff = linkOff with { OwnerMeleeMore = ownerMeleeMore, Trauma = comp.Trauma.Count };
        var sigilStats = new Dictionary<uint, int>();
        AddMinionSigilLightning(player, here, now, sigilStats);
        var buffs = sigilStats.Count == 0 ? comp.Monster.BuffStats
            : comp.Monster.BuffStats is { } existing ? MergeSkillStats(existing, sigilStats) : sigilStats;
        return EvaluateCompanionOffence(player, comp.Monster.Variety!, comp.Mercenary, comp.SkillLevel, comp.Computed,
            baseEntry, supp, buffs, linkOff, target, now, useOffHand, strikeElement ?? comp.StrikeElement,
            comp.ShieldPool.Current > 0, comp.Monster, piercedTarget, avatar: comp.Avatar.Read(now).Active,
            iceShotCone: iceShotCone, explosiveBlast: explosiveBlast);
    }

    static bool CommitCompanionSingleHitLocked(Player player, CompanionRuntime comp, uint targetId, SpawnedMonster target,
        CompanionOffence offence, double now, bool isProjectile, ushort sequence = 0xffff,
        bool intimidatingExert = false, double ailmentScale = 1, bool immolationExplosion = false)
    {
        var m = comp.Monster;
        if (m.Dead || target.Dead || target.Life == 0 || !MinionMayTarget(target)
            || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(targetId), target))
            return false;

        var rng = AreaRng(player);
        comp.SupportStatsByEffect.TryGetValue(offence.Attack.Effect ?? -1, out var supportStats);
        CompanionLinkOffence linkOff = player.Companion is { } ac && ac.EntityId == comp.EntityId
            ? CompanionLinkOffenceAt(player, ac, PlayerStatValues(player), now)
            : default;

        // Mods are stepped once per frame. A temporary assignment would be gone before
        // the next step. Start with the current snapshot, including buffs and curses.
        var effects = m.Effects;
        int avatarCrit = comp.Avatar.Read(now).Active ? effects[Stat.CriticalStrikeChancePlusPctWhileYouHaveAvatarOfFire] : 0;
        if (avatarCrit != 0 || offence.AdditionalWitherChance != 0 || supportStats is { Count: > 0 } || offence.AdditionalAccuracy != 0 || offence.AdditionalAccuracyPct != 0
            || offence.CriticalIncrease != 0 || offence.CriticalMultiplier != 0
            || linkOff.Ignite != 0 || linkOff.CritMultiplier != 0 || linkOff.Accuracy != 0)
        {
            var merged = new Dictionary<uint, int>(effects.Stats);
            void AddStat(uint key, int delta)
            {
                if (delta != 0) merged[key] = ActorScale.Saturate((long)merged.GetValueOrDefault(key) + delta);
            }
            if (supportStats is not null)
                foreach (var (k, v) in supportStats)
                    AddStat(k, v);
            AddStat(Stat.WitheredOnHitChancePct, offence.AdditionalWitherChance);
            AddStat(Stat.BaseChanceToIgnitePct, linkOff.Ignite);
            AddStat(Stat.BaseCriticalStrikeMultiplierPlus, linkOff.CritMultiplier);
            AddStat(Stat.AccuracyRatingPlusPct, linkOff.Accuracy);
            AddStat(Stat.CriticalStrikeChancePlusPct, offence.CriticalIncrease);
            AddStat(Stat.CriticalStrikeChancePlusPct, avatarCrit);
            AddStat(Stat.BaseCriticalStrikeMultiplierPlus, offence.CriticalMultiplier);
            AddStat(Stat.AccuracyRating, offence.AdditionalAccuracy);
            AddStat(Stat.AccuracyRatingPlusPct, offence.AdditionalAccuracyPct);
            effects = new MonsterModEffects(merged);
        }

        int webShieldGain = m.Effects[Stat.EnergyShieldGainWhenYouHitEnemyAffectedBySpidersWeb];
        bool restoreWebShield = webShieldGain > 0 && target.SpiderWebs.Count(now) > 0;
        var hands = comp.Computed.Weapons;
        bool weaponHit = !offence.Attack.Spell && !offence.Attack.Secondary;
        var hand = !weaponHit ? null : offence.OffHand ? hands.OffHand : hands.MainHand;
        bool meleeHit = weaponHit && !isProjectile && !offence.Attack.Ranged;
        var profile = AttackingProfile(hands, hand, meleeHit, hand?.IsBow == true, hand?.IsWand == true, hand is null);

        uint previousLife = target.Life;
        bool reaping = offence.Attack is { Effect: 10415, Spell: true };
        bool bearTrap = offence.Attack is { Effect: 2100, IsPlacedDeviceHit: true };
        long beforePools = reaping || bearTrap ? (long)target.Life + MonsterEnergyShieldOf(target).Current : 0;
        bool attackDamageDealt = false;
        var attack = intimidatingExert ? offence.Attack with { IntimidatingExert = true } : offence.Attack;
        double priorIgnite = offence.Attack.Effect == 3224 ? target.Ignites.PerSecond(now) : 0;
        bool hit = ScriptedAllyHitLocked(player, comp.EntityId, m, targetId, target, attack, now, rng,
            projectile: isProjectile, ailmentScale: ailmentScale,
            baseCritPermyriad: offence.BaseCritPermyriad,
            penetration: offence.Penetration.ResolveTarget(offence.Penetration.FireVsBlinded != 0 && Blinded(player, targetId, now)),
            hitCode: out byte code, blocked: out _, hitEffects: effects,
            cannotCrit: offence.CannotCrit,
            ignoreEvasion: offence.IgnoreEvasion,
            cannotInflictAilments: offence.CannotInflictAilments, ignite: offence.Ignite,
            weaponLocal: offence.WeaponLocal, bleed: offence.Bleed, poison: offence.Poison,
            onDamage: (mitigated, damage, critical) =>
            {
                if (beforePools > 0)
                {
                    long lost = beforePools - target.Life - MonsterEnergyShieldOf(target).Current;
                    if (lost > 0 && reaping) GrantCompanionSoulrendLeech(player, comp, target, lost, now);
                    if (lost > 0 && bearTrap && !target.Dead && target.Life > 0 && NativeMonsterSkillStats(SkillsFor(player), 2100, m.Level) is { } native)
                        BearTrapOnHitLocked(target, ActorScale.Saturate(lost), now, stat => m.Effects[stat],
                            CompanionSkillStats(comp, 2100, native).GetValueOrDefault);
                }
                attackDamageDealt = weaponHit;
                int claws = (hands.MainHand?.ItemClass == "Claw" ? 1 : 0) + (hands.OffHand?.ItemClass == "Claw" ? 1 : 0);
                comp.HitRecovery.Hit(player, comp.EntityId, m, comp.ShieldPool, claws, targetId, target, previousLife,
                    offence.Attack, isProjectile, effects, offence.SkillStats, offence.WeaponLocal, mitigated, damage, critical, rng, now);
                comp.Charges.Hit(player, comp.EntityId, m, target, effects, offence.SkillStats, profile,
                    offence.Attack.Spell, meleeHit, critical, sequence, rng, now);
            },
            onNewChill: effects[Stat.RecoverPctLifeWhenYouChillANonChilledEnemy] > 0 ? RecoverFromChill : null,
            onCriticalHit: comp.Computed.Consecrate is not null || effects[Stat.OnslaughtOnCritDurationMs] > 0 ? OnCompanionCriticalHit : null,
            onKill: () =>
            {
                if (m.Dead || comp.Closed) return;
                DirectCompanionKills.AddOrUpdate(target, comp);
                int legacyChance = effects[Stat.ScorchedEnemiesExplodeOnDeathFor8PctLifeAsFireDegenChance];
                if (legacyChance > 0) TryTriggerLegacyOfFuryBurnLocked(player, target, legacyChance, now);
                TryStealCompanionRareModsLocked(player, comp, target, effects, rng, now);
                comp.HitRecovery.Killed(player, comp.EntityId, m, comp.ShieldPool, comp.Mercenary.Level,
                    target, effects, offence.SkillStats, rng, now);
                if (m.Life == 0)
                {
                    comp.OnLifeDepleted(player, comp);
                    return;
                }
                comp.Charges.Killed(player, comp.EntityId, m, target, effects, offence.SkillStats, profile, rng, now);
                if (target.Rarity is (MonsterRarity.Rare or MonsterRarity.Unique)
                    && offence.Attack.Effect == 12226
                    && NativeMonsterSkillStats(SkillsFor(player), 12226, m.Level) is { } cleave)
                {
                    int Own(uint key) => cleave.GetValueOrDefault(key);
                    double Seconds(uint key, SkillDurationModifiers.Kinds kind) =>
                        SkillDurationModifiers.Seconds(Own(key), k => m.Effects[k], Own, kind | SkillDurationModifiers.Kinds.Vaal);
                    SetCompanionSelfBuffLocked(player, comp, 12226, VaalCleaveExecutionerBuffRow, new Dictionary<uint, int>
                    {
                        [Stat.VaalCleaveExecutionerAreaOfEffectPlusPct] = Own(Stat.VaalCleaveExecutionerAreaOfEffectPlusPct),
                        [Stat.VaalCleaveExecutionerDamageAgainstEnemiesOnLowLifePlusPct] = Own(Stat.VaalCleaveExecutionerDamageAgainstEnemiesOnLowLifePlusPct),
                    }, Seconds(Stat.BaseSecondarySkillEffectDuration, SkillDurationModifiers.Kinds.Secondary), now);
                    if (target.Rarity == MonsterRarity.Rare && Own(Stat.VaalCleaveStealModsOnKill) != 0
                        && VaalCleaveStolenStats(player, target) is { Count: > 0 } stolen)
                        SetCompanionSelfBuffLocked(player, comp, 12226, VaalCleaveStolenModsBuffRow, stolen,
                            Seconds(Stat.BaseSkillEffectDuration, SkillDurationModifiers.Kinds.None), now);
                }
                if (effects[Stat.GainAdrenalineForXSecondsOnKill] is > 0 and var seconds
                    && !m.Dead && !comp.ActiveSelfBuffs.Any(b => b.BuffRow == WardBreakEffects.AdrenalineDefinition && now < b.Until))
                {
                    var stats = WardBreakEffects.AdrenalineStats;
                    ushort row = WardBreakEffects.AdrenalineDefinition, tag = player.NextBuff++;
                    comp.ActiveSelfBuffs.Add(new(0, row, tag, stats, now + seconds));
                    RebuildCompanionBuffStatsLocked(comp);
                    player.Area.Buffs.Set(comp.EntityId, global::BuffRows.Spec(row, comp.EntityId, stats, seconds, tag: tag));
                }
            },
            skillStats: offence.SkillStats, offHand: offence.OffHand,
            overrideBaseCritAsFinal: offence.OverrideFinalCrit);

        if (hit && priorIgnite > 0 && NativeMonsterSkillStats(SkillsFor(player), 3224, m.Level) is { } surge
            && CompanionProjectileSessionLocked(player, now) is { } surgeSession)
        {
            var own = CompanionSkillStats(comp, 3224, surge);
            double dps = priorIgnite * own.GetValueOrDefault(Stat.FlameSurgeIgniteDamageAsBurningGroundDamagePct) / 100d;
            surgeSession.PlaceFlameSurgeGround(target, 3224, combusting: false, now, dps, own, m.Effects.Stats, companion: true);
        }
        void RecoverFromChill()
        {
            if (m.Dead || LifeRecovery.NonLeechBlocked(key => m.Effects[key])) return;
            uint cap = (uint)((long)m.MaxLife * global::Game.CompanionRecoveryCeilingPct(m) / 100);
            if (m.Life >= cap) return;
            int pct = m.Effects[Stat.RecoverPctLifeWhenYouChillANonChilledEnemy];
            m.Life = (uint)Math.Min(cap, m.Life + (long)m.MaxLife * pct / 100);
            if (m.Life == m.MaxLife) comp.HitRecovery.PoolsChanged(m, comp.ShieldPool, now);
            player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
        }

        void OnCompanionCriticalHit()
        {
            int onslaughtMs = m.Effects[Stat.OnslaughtOnCritDurationMs];
            int index = onslaughtMs > 0 ? comp.ActiveSelfBuffs.FindIndex(buff => buff.Effect == CompanionOnslaughtKey) : -1;
            // Refresh our own timed grant, but never add it to map or charge Onslaught.
            if (onslaughtMs > 0 && (m.Effects[Stat.CurrentlyHasOnslaught] == 0
                || (index >= 0 && comp.Computed.Mods.Effects[Stat.CurrentlyHasOnslaught] == 0)))
            {
                double seconds = onslaughtMs / 1000d;
                var stats = BuildCompanionOnslaughtBuffStats(m.Effects);
                ushort tag = index < 0 ? player.NextBuff++ : comp.ActiveSelfBuffs[index].Tag;
                var buff = new ActiveSelfBuff(CompanionOnslaughtKey, CompanionOnslaughtRow, tag,
                    stats, now + seconds);
                if (index < 0) comp.ActiveSelfBuffs.Add(buff);
                else comp.ActiveSelfBuffs[index] = buff;
                RebuildCompanionBuffStatsLocked(comp);
                player.Area.Buffs.Set(comp.EntityId, global::BuffRows.Spec(CompanionOnslaughtRow, comp.EntityId,
                    stats, seconds, tag: tag));
            }

            if (comp.Computed.Consecrate is not { } grant || now < comp.Cooldowns.GetValueOrDefault(grant.Effect)) return;
            int cooldown = SkillsFor(player).CooldownMs(grant.Effect, grant.Level);
            System.Diagnostics.Debug.Assert(cooldown > 0);
            if (cooldown > 0 && PlaceCompanionConsecrateLocked(player, m, grant, now))
                comp.Cooldowns[grant.Effect] = now + cooldown / 1000d;
        }

        if (hit && !m.Dead && !comp.Closed)
        {
            if (!offence.Attack.Spell && !offence.Attack.Secondary)
                TriggerCompanionHolyRelicLocked(player, comp, now);
            if (target.Dead && target.Rarity != MonsterRarity.Unique && comp.EffectToSkillRow.ContainsKey(4029)
                && target.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, now) > 0)
                target.Ailments.Shatter();
            if (target.Dead && target.Ailments.Shattered)
                QueueCompanionHeraldOfIceLocked(player, comp, targetId, target.Walk.Position(now), now);
            if (offence.Attack is { Effect: 367, Spell: false, Secondary: false })
                GrantMonsterChargeLocked(player.Area, comp.EntityId, m, ChargeType.Frenzy, now, 1, allowFriendly: true);
            if (offence.Attack.Effect == 1005 && !target.Dead
                && NativeMonsterSkillStats(SkillsFor(player), 1005, m.Level) is { } iceCageNative
                && CompanionProjectileSessionLocked(player, now) is { } iceSession)
            {
                var iceCage = CompanionSkillStats(comp, 1005, iceCageNative);
                double seconds = SkillDurationModifiers.Seconds(iceCage.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                    m.Effects.Stats.GetValueOrDefault, iceCage.GetValueOrDefault, SkillDurationModifiers.Kinds.Vaal);
                double radius = Math.Max(12, SkillArea.Radius(11,
                    key => ActorScale.Add(key, m.Effects[key], iceCage.GetValueOrDefault(key)), spell: false));
                var centre = target.Walk.Position(now);
                bool Current() => CompanionContactCurrent(player, iceSession, comp);
                if (seconds > 0)
                    iceSession.ScheduleContact(ProjectileRuntime.Time(now), Current,
                        () => iceSession.ReleaseFrostWallRing(comp.EntityId, centre, radius, seconds, team: 2, Current));
            }
            if (!offence.Attack.Spell && !offence.Attack.Secondary && !target.Dead && target.Life > 0
                && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                && comp.ActiveSelfBuffs.Any(buff => buff.Effect == 4033 && buff.Until > now)
                && NativeMonsterSkillStats(SkillsFor(player), 4033, m.Level) is { } purity
                && RandomRolls.Chance(purity.GetValueOrDefault(Stat.HeraldOfLightSummonChampionOnUniqueOrRareEnemyHitPct), 100, rng))
                QueueCompanionHitSentinelLocked(player, comp, "Metadata/Monsters/Axis/AxisEliteSoldierHeraldOfLight",
                    target.Walk.Position(now), purity.GetValueOrDefault(Stat.BaseNumberOfChampionsOfLightAllowed),
                    purity.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d);
            if (offence.Attack.Effect == 11989 && !target.Dead && target.Life > 0
                && target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                && NativeMonsterSkillStats(SkillsFor(player), 11989, m.Level) is { } absolution
                && RandomRolls.Chance(absolution.GetValueOrDefault(Stat.AbsolutionBlastChanceToSummonOnHittingRareOrUniquePct), 100, rng))
                QueueCompanionHitSentinelLocked(player, comp, "Metadata/Monsters/TemplarJudge/AbsolutionTemplarJudge",
                    target.Walk.Position(now), absolution.GetValueOrDefault(Stat.BaseMaxNumberOfAbsolutionSentinels),
                    absolution.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) / 1000d);
            if (offence.Attack.Effect == 11078 && !target.Dead)
                QueueCompanionHolyArmamentLocked(player, comp, target, now);
            if (offence.Attack.Effect == 1339 && !target.Dead)
                MarkCompanionDominationLocked(player, comp, targetId, target, now);
            if (!immolationExplosion && offence.Attack.Effect == 9574)
                ChargeCompanionImmolationLocked(player, comp, offence.Attack, now);
            if (!target.Dead && offence.Attack.Effect is int bloodEffect
                && SkillsFor(player).EffectId(bloodEffect) is ("ExsanguinateMercenary" or "ReapMercenary")
                && NativeMonsterSkillStats(SkillsFor(player), bloodEffect, m.Level) is { } bloodStats)
            {
                bool reap = SkillsFor(player).EffectId(bloodEffect) == "ReapMercenary";
                var (dps, seconds, _) = CompanionBloodDamage(comp, bloodEffect, bloodStats,
                    Stat.BaseSkillEffectDuration, SkillDurationModifiers.Kinds.None, area: reap);
                if (dps > 0 && seconds > 0)
                    ApplyBloodSpellLocked(player.Area, targetId, target,
                        new BloodSpellCast(player, offence.Attack.SkillId, dps, seconds, reap, BloodCharges: false, Type: DamageType.Physical, SourceId: comp.EntityId), now);
            }
            if (target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
                SyncCompanionSoulsLocked(player, comp, now, rareOrUniqueHit: true);
            var at = m.Walk.Position(now);
            var to = target.Walk.Position(now);
            ushort flags = MonsterHitFlags(blocked: false, critical: false);
            byte kind = 0x03, angle = HitAngle(to.X - at.X, to.Y - at.Y);
            ushort speed = 0, distance = 0;
            if (isProjectile && attackDamageDealt && target.Life > 0 && comp.Computed.Weapons.MainHand?.IsBow == true
                && (effects[Stat.UniqueChinSolCloseRangeKnockback] != 0
                    || offence.WeaponLocal?.GetValueOrDefault(Stat.UniqueChinSolCloseRangeKnockback) > 0)
                && TargetAccuracy.InCloseRange(Dist(at, to))
                && KnockbackOnHitLocked(player, target, effects.Stats, null, now, rng,
                    origin: at, attackerSize: LivingCollision.Size(m), guaranteed: true))
                ConsumeNativeKnockbackLocked(target, ref flags, ref kind, ref angle, out speed, out distance);
            player.Minions.OutputQueue.Add(new(
                InstanceProtocol.ActionHit(comp.EntityId, sequence, targetId,
                    flags: flags, kind: kind, code: code, angle: angle, u3c: speed, u3e: distance),
                null, targetId, target, WorldId: comp.EntityId));

            // ScriptedAllyHitLocked has already rolled the shared contact debuffs.
            if (!target.Dead)
            {
                foreach (var debuff in offence.Attack.Debuffs)
                    if (debuff.Row > 0 && debuff.Seconds > 0)
                        player.Area.Buffs.Set(targetId, global::BuffRows.Spec(debuff.Row, comp.EntityId, debuff.Stats, debuff.Seconds));
            }

            if (offence.Attack.Effect is int effect && SkillsFor(player).EffectId(effect) == "SmiteMercenary"
                && player.Companion is { IsPermanent: true } ownerCompanion && ownerCompanion.EntityId == comp.EntityId)
                StartCompanionSmiteAura(player, comp, ownerCompanion, effect, now);
            if (restoreWebShield && !m.Dead && m.Effects[Stat.NoEnergyShieldRecovery] == 0
                && m.Effects[Stat.CannotRecoverEnergyShield] == 0)
            {
                uint shieldCap = (uint)((long)comp.ShieldPool.Maximum * global::Game.CompanionRecoveryCeilingPct(m) / 100);
                comp.ShieldPool.Gain(webShieldGain, shieldCap);
                comp.HitRecovery.PoolsChanged(m, comp.ShieldPool, now);
                comp.LastSentEs = comp.ShieldPool.Current;
                player.Area.Life.Set(comp.EntityId, AreaLife.EnergyShieldPool, comp.ShieldPool.Current);
            }
            OnCompanionHitEnemyLocked(player, comp, target, now);
            if (player.Companion is { } activeComp && activeComp.EntityId == comp.EntityId)
                ReleaseCompanionIntuitiveLinkLocked(player, activeComp, to, now);
        }
        return hit;
    }

    static void StartCompanionSmiteAura(Player player, CompanionRuntime comp, ActiveCompanion companion, int effect, double now)
    {
        var (_, stats, _, _) = GolemData.Skill(SkillsFor(player), effect, comp.Monster.Level);
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration),
            comp.Computed.StatValues.GetValueOrDefault, Get, SkillDurationModifiers.Kinds.Buff);
        if (seconds <= 0) return;
        int min = Get(Stat.MinimumAddedLightningDamageFromSkill), max = Get(Stat.MaximumAddedLightningDamageFromSkill);
        int shock = Get(Stat.BaseChanceToShockPctFromSkill);
        comp.SmiteAura = new("Smite", 1171, AuraCatalog.BaseRadius,
            [(Stat.AttackMinimumAddedLightningDamage, min), (Stat.AttackMaximumAddedLightningDamage, max),
             (Stat.SpellMinimumAddedLightningDamage, min), (Stat.SpellMaximumAddedLightningDamage, max),
             (Stat.BaseChanceToShockPct, shock)])
        {
            BuffValues = [0, (uint)shock, (uint)min, (uint)max, 0, 0, 0, 0, 0, 0],
            OwnAuraEffectPct = comp.Computed.StatValues.GetValueOrDefault(Stat.NonCurseAuraEffectPlusPct)
                + comp.Computed.StatValues.GetValueOrDefault(Stat.AuraEffectPlusPct),
        };
        comp.SmiteAuraUntil = now + seconds;
        PublishCompanionAuras(player, comp, companion, now);
    }

    static void PublishCompanionAuras(Player player, CompanionRuntime comp, ActiveCompanion companion, double now)
    {
        if (now >= comp.SmiteAuraUntil) comp.SmiteAura = null;
        if (now >= comp.VaalVitalityEnds) comp.VaalVitalityAura = null;
        var auras = comp.SharedAuras;
        if (comp.SmiteAura is { } smite) auras = [.. auras, smite];
        if (comp.VaalVitalityAura is { } vitality) auras = [.. auras, vitality];
        SyncCompanionSharedAuras(player, companion, auras, now);
    }

    static void OnCompanionHitEnemyLocked(Player player, CompanionRuntime comp, SpawnedMonster target, double now)
    {
        if (player.Companion is { } ac && ac.EntityId == comp.EntityId)
            TryApplyCompanionTauntLocked(player, ac, target, now);
    }

    // ---- Taking Damage (Guard / Post-Mitigation / Loyal Bodyguard Diversion), Recoup & Death ----------------------------------

    int ApplyCompanionDamageLocked(Player player, CompanionRuntime comp, int damage, double now,
        bool enqueueDeathPackets = true, bool bypassEnergyShield = false, bool isHit = false, bool selfDamage = false)
        => ApplyCompanionDamageLocked(player, comp, damage, now, enqueueDeathPackets, out _, out _, bypassEnergyShield,
            diverted: false, isHit: isHit, selfDamage: selfDamage);

    int ApplyCompanionDamageLocked(Player player, CompanionRuntime comp, int damage, double now,
        bool enqueueDeathPackets, out List<uint>? cleanupIds, out HashSet<Player>? allyRefresh,
        bool bypassEnergyShield = false, bool diverted = false, bool isHit = false, bool selfDamage = false)
    {
        cleanupIds = null;
        allyRefresh = null;
        var m = comp.Monster;
        if (comp.Closed || m.Dead || m.Life == 0 || damage <= 0 || InGracePeriod(player)) return 0;
        if (m.Mods.Effects[Stat.BaseCannotBeDamaged] != 0
            || BastionProtectionStat(player.Area, m, BastionInvulnerabilityBuffRow, now) != 0) return 0;

        comp.LastDamagedAt = now;
        comp.ShieldPool.Interrupt(now);
        if (comp.LastSentEsRecharging != comp.ShieldPool.Recharging)
        {
            comp.LastSentEsRecharging = comp.ShieldPool.Recharging;
            int esRecovery = (int)Math.Clamp(Math.Floor(
                EnergyShield.PredictionPerMinute(comp.ShieldPool.Maximum, stat => m.Effects[stat], comp.ShieldPool.Recharging)), 0, int.MaxValue);
            SetStats(player, comp.EntityId, [(Stat.EnergyShieldRecoveryPerMinute, esRecovery)]);
        }

        if (!diverted && isHit && !selfDamage) CompanionRecoupHitLocked(player, m, comp.Mercenary.IsPermanent, damage, comp.Recoup, now);

        // Guard skill absorption (Molten Shell / Steelskin) applies to hits only, before ES & Life
        int remaining = damage;
        if (isHit && !diverted && comp.GuardPoolRemaining > 0 && now < comp.GuardUntil && comp.GuardAbsorbPct > 0)
        {
            int absorb = Math.Min(comp.GuardPoolRemaining, remaining * comp.GuardAbsorbPct / 100);
            comp.GuardPoolRemaining -= absorb;
            remaining -= absorb;
            if (remaining <= 0) return 0;
        }

        if (!diverted && comp.ShieldPool.Current > 0 && !bypassEnergyShield)
        {
            remaining = comp.ShieldPool.Damage(remaining, bypassEnergyShield, now);
            comp.LastSentEs = comp.ShieldPool.Current;
            player.Area.Life.Set(comp.EntityId, AreaLife.EnergyShieldPool, comp.ShieldPool.Current);
        }

        int lifeLost = (int)Math.Min(remaining, (long)m.Life);
        if (lifeLost > 0)
        {
            m.Life -= (uint)lifeLost;
            player.Area.Life.Set(comp.EntityId, AreaLife.LifePool, m.Life);
            if (enqueueDeathPackets)
                player.Minions.OutputQueue.Add(new([], null, comp.EntityId, m, PlayerMinions.OutputKind.Life));
        }

        comp.HitRecovery.PoolsChanged(m, comp.ShieldPool, now);
        if (m.Life == 0)
            cleanupIds = HandleCompanionDeathLocked(player, comp, enqueueDeathPackets, ref allyRefresh);

        return lifeLost;
    }

    async Task<int> ApplyCompanionDamageAsync(Player player, CompanionRuntime comp, int amount, double now)
    {
        int taken;
        bool diedHere;
        uint lifeAfter, esBefore, esAfter;
        List<uint>? cleanupIds;
        HashSet<Player>? allyRefresh;
        using (ProjectileMutation(player))
        {
            bool wasDead = comp.Monster.Dead;
            esBefore = comp.ShieldPool.Current;
            taken = ApplyCompanionDamageLocked(player, comp, amount, now, enqueueDeathPackets: false, out cleanupIds, out allyRefresh);
            diedHere = !wasDead && comp.Monster.Dead;
            lifeAfter = comp.Monster.Life;
            esAfter = comp.ShieldPool.Current;
        }
        RefreshAllyBuffRecipientsOutsideLock(allyRefresh, player);
        if (diedHere)
            GameEvents.SyncCompanionBuffEffects(player, comp.EntityId, EmptyCompanionStats);
        if (esAfter != esBefore && !diedHere && !comp.Monster.Dead)
        {
            await SendWorldRecord(player, comp.EntityId,
                InstanceProtocol.LifeUpdate(comp.EntityId, esAfter, 0, AreaLife.EnergyShieldPool),
                $"0x01b1 mercenary 0x{comp.EntityId:x} es {esAfter}");
        }
        if (taken > 0 && !diedHere && !comp.Monster.Dead)
        {
            await SendWorldRecord(player, comp.EntityId, InstanceProtocol.LifeUpdate(comp.EntityId, lifeAfter),
                $"0x01b1 mercenary 0x{comp.EntityId:x} life {lifeAfter}");
        }
        if (diedHere)
        {
            if (cleanupIds is { Count: > 0 } && !player.Closed && !player.LeavingArea)
            {
                foreach (uint objId in cleanupIds)
                    await SendWorldRemoval(player, objId, $"0x02bd remove dead mercenary object 0x{objId:x}");
            }
            // Its Retreat line (merc_fleeing_dialogue): it leaves at once, so the line comes from no object.
            await SayVoice(player, comp.Kind, comp.Build, "Retreat", "it fell");
            await Send(player, InstanceMercenaries.AreaSetDead(comp.Mercenary.Key),
                $"0x02c9 ruleset 0xa2 sub 5 mercenary key {comp.Mercenary.Key} died");
            await SendCompanionMinion(player, comp.EntityId, listed: false);
            await SendWorldRemoval(player, comp.EntityId, $"0x02bd remove dead mercenary 0x{comp.EntityId:x}");
        }
        return taken;
    }

    List<uint> HandleCompanionDeathLocked(Player player, CompanionRuntime comp, bool enqueuePackets, ref HashSet<Player>? allyRefresh)
    {
        var m = comp.Monster;
        m.Dead = true;
        m.Aggro = false;
        comp.Closed = true;
        var cleanupIds = CollectAndClearCompanionObjects(player, comp);
        ClearCompanionDotsLocked(player, comp.EntityId, m);
        ClearCompanionSharedAuras(player, comp.EntityId);
        ClearCompanionBlasphemyAurasLocked(player, comp, AreaTime(player));
        ClearCompanionTauntsLocked(player, comp.EntityId);
        ClearCompanionSelfBuffs(player, comp);
        if (enqueuePackets)
        {
            uint deadEntityId = comp.EntityId;
            player.Area.Defer(_ => GameEvents.SyncCompanionBuffEffects(player, deadEntityId, EmptyCompanionStats));
        }
        ClearCompanionAllyBuffsLocked(player, comp, ref allyRefresh);
        if (enqueuePackets && allyRefresh is not null)
        {
            EnqueueAllyBuffRecipientsRefresh(allyRefresh);
            allyRefresh = null;
        }

        bool hadAllyAura = HasCompanionAllyAura(player.Companion, comp.EntityId, out bool hadKingmaker);
        if (player.Companion is { } deadActive && deadActive.EntityId == comp.EntityId)
        {
            ClearCompanionBootEffectsLocked(deadActive);
            player.Companion = null;
        }
        if (hadAllyAura) NotifyCompanionAllyAurasChanged(player, hadKingmaker);

        byte key = comp.Mercenary.Key;
        if (comp.Mercenary.IsPermanent)
            withdrawnMercenaries.GetOrCreateValue(player)[key] = comp.Mercenary.Seed;
        MutateRoster(player, r =>
        {
            if (r.Slots.TryGetValue(key, out var rec))
                rec.Dead = true;
        });

        SetStats(player, comp.EntityId, [(Stat.HideMiniLifeBar, 1)]);
        if (enqueuePackets)
        {
            foreach (uint objId in cleanupIds)
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(objId),
                    $"0x02bd remove dead mercenary object 0x{objId:x}", WorldId: objId, RemovesObject: true));
            if (VoicePacket(comp.Kind, comp.Build, "Retreat") is { } retreat)
                player.Minions.OutputQueue.Add(new(retreat, "0x01c7 mercenary Retreat line (it fell)"));
            player.Minions.OutputQueue.Add(new(InstanceMercenaries.AreaSetDead(key),
                $"0x02c9 ruleset 0xa2 sub 5 mercenary key {key} died"));
            player.Minions.OutputQueue.Add(new(
                InstanceEntities.PlayerMinionsChange(player.Id,
                    [new(comp.EntityId, 0, MercenaryMinionType)], CanDetonateMines(player)),
                $"0x02bc player minion remove mercenary 0x{comp.EntityId:x}", WorldId: player.Id) { Private = true });
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(comp.EntityId),
                $"0x02bd remove dead mercenary 0x{comp.EntityId:x}", WorldId: comp.EntityId, RemovesObject: true));
        }
        player.Area.Monsters.Remove(comp.EntityId);
        player.Instance?.World.Area.Monsters.Remove(comp.EntityId);
        player.MinionOrigins.TryRemove(comp.EntityId, out _);
        RemoveEntitySync(player, comp.EntityId);
        companions.Remove(player);
        return cleanupIds;
    }

    static void QueueCompanionBallistaFormationLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        SkillCatalog.MonsterSummonInfo summon, double now)
    {
        if (comp.FormationSpawning || Monsters.Find(summon.Variety.ToString()) is not { Supported: true } variety
            || NativeMonsterSkillStats(SkillsFor(player), 5160, comp.Monster.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, 5160, native);
        int count = Math.Clamp(stats.GetValueOrDefault(Stat.ActiveSkillSummonXTotemsInRingOverride), 0, 20);
        if (count == 0) return;
        double radius = Math.Max(1, stats.GetValueOrDefault(Stat.TotemFormationRadiusOverride)) * count;
        var attack = UnscaledBaseAttack(comp, 5160, pending.Skill.Attack);
        var projectile = attack.Projectile ?? new SkillCatalog.MonsterProjectileInfo("Metadata/Projectiles/DefaultArrow", 1000, false, 1);
        attack = attack with { Summon = null, Projectile = projectile };
        var skills = BossKits.SkillsOf(player, variety, comp.Monster.Level, [new(5160, attack, 0)]);
        var aim = pending.Aim;
        var area = player.Area;
        var used = new HashSet<(int X, int Y)>();
        bool Current() => CurrentGameWork && !comp.Closed && !comp.Monster.Dead && !player.Closed && !player.LeavingArea
            && player.PlayerLife > 0 && ReferenceEquals(player.Area, area) && player.Companion?.EntityId == comp.EntityId;
        foreach (var (id, old) in comp.FormationBallistas.ToArray())
            if (old.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), old))
                comp.FormationBallistas.Remove(id);
        comp.FormationSpawning = true;
        session.EnqueueLater(async () =>
        {
            try
            {
                bool spawnedAny = false;
                for (int i = 0; i < count && Current(); i++)
                {
                    var (sin, cos) = Math.SinCos(i * Math.Tau / count);
                    var spot = player.Layout.Near((aim.X + (int)Math.Round(cos * radius), aim.Y + (int)Math.Round(sin * radius)));
                    if (spot == aim || !used.Add(spot)) continue;
                    uint spawned = await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, spot.X, spot.Y,
                        friendly: true, instanceOwned: true, unrisen: false, ownedCurrent: Current, ownedSkills: skills,
                        extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
                        owned: (id, body) =>
                        {
                            double born = AreaTime(player);
                            body.SummonerId = comp.EntityId;
                            body.NoRewards = true;
                            body.ExpiresAt = born + summon.Lifetime;
                            comp.FormationBallistas[id] = body;
                            comp.ActiveSummons.Add(new CompanionSummon(5160, attack, spot, body.ExpiresAt, born + .3)
                                { Formation = (body, aim) });
                        });
                    spawnedAny |= spawned != 0;
                }
                if (spawnedAny) await PublishMinionOutcomes(player);
            }
            finally { comp.FormationSpawning = false; }
        });
    }

    static IReadOnlyDictionary<uint, int> CompanionSkillStats(CompanionRuntime comp, int effect,
        IReadOnlyDictionary<uint, int> native) =>
        comp.SupportStatsByEffect.TryGetValue(effect, out var support) && support.Count > 0
            ? MergeSkillStats(native, support) : native;

    static ProjectileSession? CompanionProjectileSessionLocked(Player player, double now)
    {
        var session = ProjectilesFor(player);
        if (!session.Active) return null;
        long at = ProjectileRuntime.Time(now);
        if (session.Runtime.Now < at) session.AdvanceTo(at);
        return session;
    }

    static double CompanionLuminaryDamageMore(Player player, CompanionRuntime comp) =>
        comp.Mercenary.IsPermanent ? LuminaryBonusesOf(player).MercenaryDamageMoreFactor(comp.Mercenary.Level, comp.Computed.EquippedUniqueCount) : 1;

    static double CompanionMinionLuminaryDamageFactor(Player player, CompanionRuntime comp)
    {
        if (!comp.Mercenary.IsPermanent) return 1;
        var bonuses = LuminaryBonusesOf(player);
        return Math.Max(0, 1 + bonuses.DamageIncreasedPct / 100.0)
            * bonuses.MercenaryDamageMoreFactor(comp.Mercenary.Level, comp.Computed.EquippedUniqueCount);
    }

    static MonsterModSet? CompanionMinionLuminaryMods(Player player, CompanionRuntime comp, bool includeDamage)
    {
        if (!comp.Mercenary.IsPermanent) return null;
        var bonuses = LuminaryBonusesOf(player);
        int lifePct = bonuses.MaxLifeIncreasedPct;
        int dmgPct = includeDamage ? bonuses.DamageIncreasedPct : 0;
        if (lifePct == 0 && dmgPct == 0) return null;
        var stats = new Dictionary<uint, int>(2);
        if (lifePct != 0) stats[Stat.MaximumLifePlusPct] = lifePct;
        if (dmgPct != 0) stats[Stat.DamagePlusPct] = dmgPct;
        return new([], [], new MonsterModEffects(stats));
    }

    static void ApplyCompanionMinionLuminaryMore(Player player, CompanionRuntime comp, SpawnedMonster minion)
    {
        double more = CompanionLuminaryDamageMore(player, comp);
        if (Math.Abs(more - 1.0) > 1e-6 && minion.Attack is { } attack && !attack.Damage.IsZero)
            minion.Attack = attack with { Damage = attack.Damage.Scale(more) };
    }

    static bool CompanionContactCurrent(Player player, ProjectileSession session, CompanionRuntime comp) =>
        CurrentGameWork && !player.Closed && !player.LeavingArea
        && session.Active && !comp.Closed && !comp.Monster.Dead && comp.Monster.Life > 0 && player.PlayerLife > 0
        && player.Companion?.EntityId == comp.EntityId
        && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(comp.EntityId), comp.Monster);

    static CompanionOffence ScaleCompanionOffence(CompanionOffence off, double hitScale, double? ailmentScale = null)
    {
        double dotScale = ailmentScale ?? hitScale;
        if (Math.Abs(hitScale - 1.0) > 1e-6)
            off = off with { Attack = off.Attack with { Damage = off.Attack.Damage.Scale(hitScale) } };
        if (Math.Abs(dotScale - 1.0) > 1e-6)
            off = off with
            {
                Ignite = RepeatAilment(off.Ignite, dotScale),
                Bleed = RepeatAilment(off.Bleed, dotScale),
                Poison = RepeatAilment(off.Poison, dotScale),
            };
        return off;
    }

    void ScheduleCompanionEarthquakeLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        (int X, int Y) center, double now)
    {
        if (now < comp.EarthquakeUntil) return;
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } stats) return;
        int Own(uint key) => stats.GetValueOrDefault(key);
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Source(uint key) => ActorScale.Add(key, actor.Effects[key], support?.GetValueOrDefault(key) ?? 0);
        int Area(uint key) => ActorScale.Add(key, Source(key), Own(key));
        var (seconds, radius, hitMore, ailmentMore) = EarthquakeAftershock(Own, Source, Area);
        if (radius <= 0 || hitMore <= 0 || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        comp.EarthquakeUntil = now + seconds;
        session.RainArt(ProjectileSession.Vector(center), "Metadata/Effects/Spells/quake_slam/marker_animations.ao", seconds);
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.ScheduleContact(ProjectileRuntime.Time(now + seconds), Current, () =>
        {
            comp.EarthquakeUntil = 0;
            session.RainArt(ProjectileSession.Vector(center), "Metadata/Effects/Spells/quake_slam/quakeslam_one.ao", .5, radius);
            ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, center, radius,
                ProjectileWorldTime(player), pending.UseOffHand, damageScale: hitMore, sequence: pending.Sequence,
                intimidatingExert: pending.IntimidatingExert, ailmentScale: ailmentMore / hitMore);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void ReleaseCompanionSunderLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } stats
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var area = new Dictionary<uint, int>(stats);
        foreach (var (key, value) in actor.Effects.Stats)
            area[key] = ActorScale.Add(key, area.GetValueOrDefault(key), value);
        if (comp.SupportStatsByEffect.TryGetValue(effect, out var supports))
            foreach (var (key, value) in supports)
                area[key] = ActorScale.Add(key, area.GetValueOrDefault(key), value);
        var wave = new SunderWave(player, actor.Walk.Position(now), pending.Aim, stats, area, 1, player.ProjectileEpoch,
            excluded: 0, onlyTarget: null, once: null, filter: null, mirage: true);
        bool Current() => CompanionContactCurrent(player, session, comp);
        void Advance()
        {
            var contacts = new List<(uint Id, SpawnedMonster M)>();
            if (!wave.AppendWaveSegment(contacts, triggerOwnerSpikes: false)) return;
            double at = ProjectileWorldTime(player);
            foreach (var (id, target) in contacts)
            {
                var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, at, pending.UseOffHand);
                if (CommitCompanionSingleHitLocked(player, comp, id, target, hit, at, false,
                        pending.Sequence, intimidatingExert: pending.IntimidatingExert) && !target.Invulnerable)
                    wave.RecordEmitter(id, target.Walk.Position(at));
            }
            contacts.Clear();
            wave.AppendShockwaves(contacts);
            foreach (var (id, target) in contacts)
            {
                var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, at, pending.UseOffHand);
                hit = ScaleCompanionOffence(hit, wave.ShockwaveMore);
                CommitCompanionSingleHitLocked(player, comp, id, target, hit, at, false,
                    pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            }
            session.Enqueue(() => PublishMinionOutcomes(player));
            if (wave.HasWaveSegments) session.ScheduleContact(ProjectileRuntime.Time(wave.DueAt), Current, Advance);
        }

        session.ScheduleContact(ProjectileRuntime.Time(now), Current, Advance);
    }

    static void ReleaseCompanionSnakingFissureLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        var skills = SkillsFor(player);
        if (skills.ActionHash(effect) is not ushort action
            || NativeMonsterSkillStats(skills, effect, actor.Level) is not { } own
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Get(uint key) => ActorScale.Add(key, ActorScale.Add(key, own.GetValueOrDefault(key), actor.Effects[key]),
            support?.GetValueOrDefault(key) ?? 0);
        bool Current() => CompanionContactCurrent(player, session, comp);
        ScheduleSnakingFissureContacts(player, session, comp.EntityId, pending.ScaledAttack.SkillId, action, pending.Sequence,
            actor.Walk.Position(now), pending.Aim, now, Get, 1, Current, Hit, triggerOwnerSpikes: false);

        void Hit((int X, int Y) _, int _radius, List<uint> targets, Action<uint>? onHit, string _phase)
        {
            double at = ProjectileWorldTime(player);
            bool changed = false;
            foreach (uint id in targets)
            {
                if (!player.Area.Monsters.TryGetValue(id, out var target)) continue;
                var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, at, pending.UseOffHand);
                if (!CommitCompanionSingleHitLocked(player, comp, id, target, hit, at, false,
                        pending.Sequence, intimidatingExert: pending.IntimidatingExert)) continue;
                onHit?.Invoke(id);
                changed = true;
            }
            if (changed) session.Enqueue(() => PublishMinionOutcomes(player));
        }
    }

    static void ReleaseCompanionLacerateLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } own) return;
        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
        int Get(uint key) => ActorScale.Add(key, ActorScale.Add(key, actor.Effects[key], own.GetValueOrDefault(key)),
            support?.GetValueOrDefault(key) ?? 0);
        int radius = SkillArea.Radius(LacerateWaves.BaseRadius, Get, spell: false);
        var from = actor.Walk.Position(now);
        var waves = LacerateWaves.At(from, pending.Aim, radius, 60);
        Strike(0, now);

        if (CompanionProjectileSessionLocked(player, now) is not { } session) return;
        double firstFraction = pending.ScaledAttack.Release?.Fraction ?? .5;
        double after = Math.Max(0, actor.BusyUntil - pending.ContactAt);
        double untilSecond = Math.Clamp((2d / 3 - firstFraction) / Math.Max(.01, 1 - firstFraction), .15, .95) * after;
        bool Current() => CompanionContactCurrent(player, session, comp) && actor.ActionGeneration == pending.Generation;
        session.ScheduleContact(ProjectileRuntime.Time(pending.ContactAt + untilSecond), Current, () =>
        {
            Strike(1, ProjectileWorldTime(player));
            session.Enqueue(() => PublishMinionOutcomes(player));
        });

        void Strike(int phase, double at)
        {
            bool offHand = phase == 1 && comp.Computed.Weapons.IsDualWielding ? !pending.UseOffHand : pending.UseOffHand;
            foreach (var (id, target) in player.Area.MonstersNear(waves.Origin, radius + 8).ToArray())
            {
                if (!MinionMayTarget(target)) continue;
                var position = target.Walk.Position(at);
                if (!waves.Covers(phase, position, LivingCollision.Size(target)) || !MeleeArcSight(player, from, position)) continue;
                var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, at, offHand);
                CommitCompanionSingleHitLocked(player, comp, id, target, hit, at, false,
                    pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            }
        }
    }

    static void PlaceCompanionConsecratedGroundLocked(Player player, (int X, int Y) at, double seconds, double now,
        int radius, bool flush = true, Func<double, bool>? sourceAlive = null, bool grantsCurseImmunity = false)
    {
        if (seconds <= 0) return;
        const FlaskGrounds.Kind kind = FlaskGrounds.Kind.ConsecratedGround;
        player.FlaskGrounds.Add(new(kind, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, kind, at, radius))
        {
            SourceAlive = sourceAlive,
            GrantsCurseImmunity = grantsCurseImmunity,
        });
        PresentNearby(player);
        if (flush) CompanionProjectileSessionLocked(player, now)?.Enqueue(() => PublishFlaskChanges(player));
    }

    static void ChargeCompanionImmolationLocked(Player player, CompanionRuntime comp, MonsterAttack attack, double now)
    {
        if (NativeMonsterSkillStats(SkillsFor(player), 9574, comp.Monster.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, 9574, native);
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            comp.Monster.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault);
        if (seconds <= 0) return;
        if (comp.Immolation is { } old && now >= old.Expires)
            ReleaseCompanionImmolationLocked(player, comp, old.FirstHit, old.Charges, now);
        var firstHit = comp.Immolation?.FirstHit ?? attack;
        int charges = (comp.Immolation?.Charges ?? 0) + 1;
        if (charges >= InfernalBlowChargeLimit)
        {
            ReleaseCompanionImmolationLocked(player, comp, firstHit, charges, now);
            return;
        }
        comp.Immolation = (firstHit, charges, now + seconds);
        player.Area.Buffs.Set(comp.EntityId, new(InfernalBlowDebuffRow, comp.EntityId,
            Values: [0u], U68: Buff.Seconds(seconds), Stacks: (ushort)charges));
    }

    static void ReleaseCompanionImmolationLocked(Player player, CompanionRuntime comp, MonsterAttack attack, int charges, double now)
    {
        comp.Immolation = null;
        player.Area.Buffs.Clear(comp.EntityId, InfernalBlowDebuffRow, comp.EntityId);
        if (CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var actor = comp.Monster;
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.ScheduleContact(ProjectileRuntime.Time(now), Current, () =>
        {
            const int effect = 9574;
            if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
            var stats = CompanionSkillStats(comp, effect, native);
            int percent = stats.GetValueOrDefault(Stat.InfernalBlowExplosionDamagePctOfTotalPerStack);
            if (percent <= 0) return;
            double when = ProjectileWorldTime(player);
            var at = actor.Walk.Position(when);
            int baseRadius = stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
            int radius = SkillArea.Radius(baseRadius > 0 ? baseRadius : 14,
                key => ActorScale.Add(key, actor.Effects[key], stats.GetValueOrDefault(key)), spell: false);
            session.ShowInfernalBlowExplosion(at, radius, corpse: false);
            ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, radius, when, false,
                damageScale: percent * charges / 100d, lineOfSight: true, immolationExplosion: true);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void ReleaseCompanionGroundSlamLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, effect, native);
        int Own(uint key) => stats.GetValueOrDefault(key);
        int Get(uint key) => ActorScale.Add(key, actor.Effects[key], Own(key));
        int radius = SkillArea.Radius(GroundSlamWave.GenericAreaRadius, Get, spell: false);
        double reach = GroundSlamWave.Length(radius, Own(Stat.ActiveSkillBaseRadiusPlus));
        if (reach <= 0 || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var from = actor.Walk.Position(now);
        var direction = GroundSlamWave.Direction(from, pending.Aim);
        double halfAngle = GroundSlamWave.HalfAngle(Own);
        double last = -1;
        HashSet<uint> struck = [];
        bool Current() => CompanionContactCurrent(player, session, comp);
        void Advance()
        {
            double when = ProjectileWorldTime(player);
            double front = Math.Clamp((when - now) * GroundSlamWave.CellsPerSecond, 0, reach);
            foreach (var (id, target) in player.Area.MonstersNear(from, front + 8).ToArray())
            {
                if (!MinionMayTarget(target) || struck.Contains(id)) continue;
                var at = target.Walk.Position(when);
                double distance = Dist(from, at);
                if (distance <= last || !GroundSlamWave.Covers(direction, from, at, halfAngle, front)
                    || !MeleeArcSight(player, from, at)) continue;
                struck.Add(id);
                var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, when, pending.UseOffHand);
                double more = GroundSlamWave.CloseHitMultiplier(distance, reach, Own(Stat.GroundslamDamageToCloseTargetsPlusPctFinal));
                hit = ScaleCompanionOffence(hit, more);
                CommitCompanionSingleHitLocked(player, comp, id, target, hit, when, false,
                    pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            }
            last = front;
            session.Enqueue(() => PublishMinionOutcomes(player));
            if (front < reach)
                session.ScheduleContact(ProjectileRuntime.Time(when + .025), Current, Advance);
        }
        session.ScheduleContact(ProjectileRuntime.Time(now), Current, Advance);
    }

    static void ReleaseCompanionFaithBeaconsLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 4293;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, effect, native);
        int count = stats.GetValueOrDefault(Stat.NumberOfBeacons);
        int scatter = stats.GetValueOrDefault(Stat.BeaconPlacementRadius);
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            actor.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault);
        if (count <= 0 || scatter <= 0 || seconds <= 0
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var aim = MinionMayTarget(pending.Target) ? pending.Target.Walk.Position(now) : pending.Aim;
        var random = AreaRng(player);
        HashSet<(int X, int Y)> cells = [aim];
        for (int attempt = 0; cells.Count < count && attempt < count * 12; attempt++)
        {
            double angle = random.NextDouble() * Math.Tau;
            double offset = Math.Sqrt(random.NextDouble()) * scatter;
            var cell = player.Layout.Near((aim.X + (int)Math.Round(Math.Cos(angle) * offset),
                aim.Y + (int)Math.Round(Math.Sin(angle) * offset)));
            if (Dist(aim, cell) <= scatter) cells.Add(cell);
        }
        foreach (var cell in cells)
            session.RainArt(ProjectileSession.Vector(cell), "Metadata/Effects/Spells/monsters_effects/storm_call/stormcall_idle.ao", seconds);

        bool Current() => CompanionContactCurrent(player, session, comp);
        session.ScheduleContact(ProjectileRuntime.Time(now + seconds), Current, () =>
        {
            double when = ProjectileWorldTime(player);
            var attack = pending.ScaledAttack;
            double radius = attack.AreaRadius > 0 ? attack.AreaRadius
                : SkillArea.Radius(16, key => ActorScale.Add(key, actor.Effects[key], stats.GetValueOrDefault(key)), spell: true);
            foreach (var cell in cells)
            {
                session.RainArt(ProjectileSession.Vector(cell),
                    "Metadata/Effects/Spells/monsters_effects/storm_call/stormcall_impact.ao", .8, radius);
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, cell, radius, when, pending.UseOffHand,
                    sequence: pending.Sequence);
                PlaceCompanionConsecratedGroundLocked(player, cell, 6, when, 13, flush: false);
            }
            session.Enqueue(() => PublishFlaskChanges(player));
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void MarkCompanionDominationLocked(Player player, CompanionRuntime comp, uint id, SpawnedMonster enemy, double now)
    {
        if (enemy.Rarity == MonsterRarity.Unique || enemy.Effects[Stat.CannotBeDominated] != 0
            || enemy.Effects[Stat.CannotBeConvertedOrDominated] != 0
            || NativeMonsterSkillStats(SkillsFor(player), 1339, comp.Monster.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, 1339, native);
        uint cap = enemy.Rarity switch
        {
            MonsterRarity.Rare => Stat.BaseMaxNumberOfDominatedRareMonsters,
            MonsterRarity.Magic => Stat.BaseMaxNumberOfDominatedMagicMonsters,
            _ => Stat.BaseMaxNumberOfDominatedNormalMonsters,
        };
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            comp.Monster.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault);
        double sentinelSeconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration),
            comp.Monster.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault, SkillDurationModifiers.Kinds.Secondary);
        int limit = stats.GetValueOrDefault(cap);
        if (seconds <= 0 || sentinelSeconds <= 0 || limit <= 0) return;
        CompanionDominations.GetOrCreateValue(enemy)[comp.EntityId] = new(player, comp, now + seconds, sentinelSeconds, limit);
        player.Area.Buffs.Set(id, new(107, comp.EntityId, U68: Buff.Seconds(seconds)));
    }

    static void OnCompanionDominatedKill(KillContext kill)
    {
        if (!CompanionDominations.TryGetValue(kill.Monster, out var marks)) return;
        CompanionDominations.Remove(kill.Monster);
        double now = AreaTime(kill.Player);
        foreach (var mark in marks.Values.Where(mark => now < mark.Until))
            kill.Later(() => RaiseCompanionSentinel(mark, kill.Monster, kill.At));
    }

    static async Task RaiseCompanionSentinel(CompanionDomination mark, SpawnedMonster corpse, (int X, int Y) at)
    {
        var player = mark.Owner;
        var comp = mark.Source;
        if (Monsters.Find("Metadata/Monsters/Axis/AxisEliteSoldierDominatingBlow") is not { Supported: true } variety) return;
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !comp.Closed
            && player.Companion?.EntityId == comp.EntityId && !comp.Monster.Dead && corpse.Dead
            && !corpse.CorpseConsumed && !corpse.Ailments.Shattered
            && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(corpse.ObjectId), corpse);
        if (!Current()) return;
        byte level = comp.Monster.Level;
        var mods = MonsterModRolls.CreateWithHeld(corpse.Mods.Affixes.ToArray(), corpse.Mods.NameWords,
            corpse.Rarity, level);
        var spot = player.Layout.Near(at);
        uint spawned = await SpawnMonster(player, variety, level, corpse.Rarity, spot.X, spot.Y,
            friendly: true, instanceOwned: true, mods: mods,
            extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: true),
            unrisen: false, ownedCurrent: Current,
            ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SourceKey, 0, corpse.ObjectId),
                (MonsterObject.SelfKey, 1, id)],
            owned: (id, sentinel) =>
            {
                ApplyCompanionMinionLuminaryMore(player, comp, sentinel);
                double born = AreaTime(player);
                foreach (var (oldId, old) in comp.DominatedSentinels.ToArray())
                    if (old.Dead || old.ExpiresAt <= born || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(oldId), old))
                        comp.DominatedSentinels.Remove(oldId);
                var sameRarity = comp.DominatedSentinels.Where(pair => pair.Value.Rarity == corpse.Rarity)
                    .OrderBy(pair => pair.Value.ExpiresAt).ToArray();
                for (int i = 0; i <= sameRarity.Length - mark.Limit; i++)
                {
                    var (oldId, old) = sameRarity[i];
                    if (RetireCompanionSentinelLocked(player, oldId, old))
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(oldId), "Mercenary Sentinel replaced",
                            WorldId: oldId, RemovesObject: true));
                    comp.DominatedSentinels.Remove(oldId);
                }
                sentinel.SummonerId = comp.EntityId;
                sentinel.Aggro = true;
                sentinel.AlliedFighter = true;
                sentinel.NoRewards = true;
                sentinel.ExpiresAt = born + mark.SentinelSeconds;
                comp.DominatedSentinels[id] = sentinel;
                corpse.CorpseConsumed = true;
                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(corpse.ObjectId), "Mercenary Sentinel consumes corpse",
                    WorldId: corpse.ObjectId, RemovesObject: true));
            });
        if (spawned != 0) await PublishMinionOutcomes(player);
    }

    static void StepCompanionSkitterbots(Player player, CompanionRuntime comp, double now)
    {
        const int effect = 10824;
        if (!comp.EffectToSkillRow.ContainsKey(effect)
            || NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is not { } native) return;
        if (!comp.SkitterbotsSpawning && comp.Skitterbots.Count < 2) QueueCompanionSkitterbots(player, comp, now);

        var own = CompanionSkillStats(comp, effect, native);
        int Own(uint stat) => own.GetValueOrDefault(stat);
        int radius = NonPlayerSkillRadius(player, 30, own, spell: true, effect, comp.Monster.Effects.Stats);
        foreach (var (cold, bot) in comp.Skitterbots)
        {
            if (!CompanionFiringTotemAlive(player, bot)) continue;
            var here = bot.Walk.Position(now);
            var ailment = cold ? MonsterElementalAilments.Kind.Chill : MonsterElementalAilments.Kind.Shock;
            foreach (var (_, enemy) in player.Area.MonstersNear(here, radius))
                if (MinionMayTarget(enemy) && Dist(here, enemy.Walk.Position(now)) <= radius)
                    enemy.Ailments.ApplyAura(ailment, bot.ObjectId, .25, now, Own, stat => enemy.Effects[stat]);
            var device = now >= bot.SummonReadyAt ? comp.ActiveTraps.Where(trap => !trap.SkitterTriggered
                    && now >= trap.ArmedAt && now < trap.ExpiresAt
                    && Dist(trap.At, comp.Monster.Walk.Position(now)) <= 100)
                .MinBy(trap => Dist(trap.At, here)) : null;
            var enemyAt = NearestCompanionTargetLocked(player, here, player.Walk.Position(now), now,
                MonsterNoticeRange(bot), CompanionOwnerMaxRange)?.At;
            var goal = device?.At ?? enemyAt ?? comp.Monster.Walk.Position(now);
            if (Dist(here, goal) > (device is not null ? 8 : Math.Max(5, radius / 2))
                && (bot.LastTarget is not { } last || Dist(last, goal) >= 3 || now >= bot.Walk.ArrivesAt)
                && GolemMoveAtGate(player, bot.ObjectId, bot, goal) is { } move)
                player.Minions.OutputQueue.Add(new(move, null, bot.ObjectId, bot, WorldId: bot.ObjectId));
        }
    }

    static void QueueCompanionSkitterbots(Player player, CompanionRuntime comp, double now)
    {
        if (CompanionProjectileSessionLocked(player, now) is not { } session) return;
        comp.SkitterbotsSpawning = true;
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.EnqueueLater(async () =>
        {
            try
            {
                foreach (bool cold in new[] { true, false })
                {
                    if (!Current() || comp.Skitterbots.ContainsKey(cold)) continue;
                    string path = cold ? "Metadata/Monsters/Skitterbot/SkitterbotCold" : "Metadata/Monsters/Skitterbot/SkitterbotLightning";
                    if (Monsters.Find(path) is not { Supported: true } variety) continue;
                    var at = comp.Monster.Walk.Position(AreaTime(player));
                    await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, at.X, at.Y, friendly: true,
                        nonBlocking: true, ownedCurrent: Current,
                        extraStats: [(Stat.BaseCannotBeDamaged, 1), (Stat.HideMiniLifeBar, 1)],
                        ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                        owned: (id, bot) =>
                        {
                            bot.SummonerId = comp.EntityId;
                            bot.NoRewards = true;
                            comp.Skitterbots[cold] = bot;
                            comp.WeaponFighters[id] = bot;
                        });
                }
            }
            finally
            {
                using (ProjectileMutation(player)) comp.SkitterbotsSpawning = false;
            }
        });
    }

    bool StepCompanionSeekingVoid(Player player, CompanionRuntime comp, CompanionSummon summon,
        SpawnedMonster orb, double now)
    {
        var here = orb.Walk.Position(now);
        int notice = MonsterNoticeRange(orb);
        if (NearestCompanionTargetLocked(player, here, player.Walk.Position(now), now, notice, CompanionOwnerMaxRange)
            is not { } target) return false;

        double distance = Dist(here, target.At);
        if (distance > 6 + LivingCollision.Size(target.Monster)
            && (orb.LastTarget is not { } last || Dist(last, target.At) >= 3 || now >= orb.Walk.ArrivesAt)
            && GolemMoveAtGate(player, orb.ObjectId, orb, target.At) is { } order)
            player.Minions.OutputQueue.Add(new(order, null, orb.ObjectId, orb, WorldId: orb.ObjectId));
        if (now < summon.NextActAt || summon.BodyAttack.Projectile is not { } bolt || !MeleeArcSight(player, here, target.At))
            return false;

        var attack = summon.BodyAttack;
        summon.NextActAt = now + Math.Max(.05, attack.Seconds);
        // MercenarySoulrendOrb (ritual_chaos_orb.ao) only has emerge/idle/submerge animations, so emit the real
        // projectile objects from the orb without sending ActionStarted (whose Melee animation fails on the orb).
        return LaunchCompanionProjectileLocked(player, comp, summon.SourceEffect, attack, bolt, here, target.At, now,
            useOffHand: false, useOverrideBase: true, sequence: orb.NextSequence(), emitter: orb);
    }

    static void GrantCompanionSoulrendLeech(Player player, CompanionRuntime comp, SpawnedMonster target, long damage, double now)
    {
        var shield = comp.ShieldPool;
        var m = comp.Monster;
        if (shield.Maximum == 0 || shield.Full
            || m.Effects[Stat.CannotRecoverEnergyShield] != 0 || m.Effects[Stat.NoEnergyShieldRecovery] != 0
            || target.Effects[Stat.CannotHaveEnergyShieldLeechedFrom] != 0
            || target.Effects[Stat.MapMonstersCannotBeLeechedFrom] != 0
            || NativeMonsterSkillStats(SkillsFor(player), 10415, m.Level) is not { } native) return;
        int fraction = CompanionSkillStats(comp, 10415, native).GetValueOrDefault(Stat.BaseEnergyShieldLeechFromSpellDamagePermyriad);
        if (fraction <= 0) return;
        var leech = comp.SoulrendLeech ??= new();
        uint maximum = shield.Maximum;
        leech.Configure(now, new(1, maximum * LeechLimits.BaseEnergyShieldRatePercentPerMinute / 6000d, 1));
        leech.Grant(now, damage * (double)fraction / 10_000d, maximum, maximum * LeechLimits.BaseInstancePercent / 100d);
    }

    const int VaalFlameblastMaxStages = 15;
    const int VaalFlameblastBurstStep = 3;
    const int VaalFlameblastBaseRadius = 45;

    void ReleaseCompanionFlameblastLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        int effect = pending.Skill.Effect;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        bool vaal = effect == 3109;
        int maximum = vaal ? VaalFlameblastMaxStages : Math.Max(1, own.GetValueOrDefault(Stat.FlameblastMaximumStages));
        int first = vaal ? VaalFlameblastBurstStep : maximum;
        int baseRadius = vaal ? VaalFlameblastBaseRadius : own.GetValueOrDefault(Stat.FlameblastBaseRadiusOverride, 2);
        const double tick = (double)ProjectileRuntime.TickQuanta / ProjectileRuntime.QuantaPerSecond;
        double interval = Math.Max(tick, pending.ScaledAttack.Seconds);
        var stats = NonPlayerSkillAreaStats(player, own, effect, actor.Effects.Stats);
        bool Current() => CompanionContactCurrent(player, session, comp)
            && (vaal || actor.ActionGeneration == pending.Generation);
        if (!vaal) actor.BusyUntil = Math.Max(actor.BusyUntil, now + (maximum - 1) * interval + tick);
        int initialRadius = SkillArea.Radius(baseRadius, stats.GetValueOrDefault, spell: true);
        if (maximum > 1)
            session.RainArt(ProjectileSession.Vector(pending.Aim), HarbingerCatalog.FlameblastMarkerAo, (first - 1) * interval, initialRadius);
        long start = session.Runtime.Now;
        for (int stage = first; stage <= maximum; stage += first)
        {
            int burst = stage;
            session.ScheduleContact(start + ProjectileRuntime.Time((burst - 1) * interval), Current, () =>
            {
                int basis = Math.Max(vaal ? 6 : 0, baseRadius + (burst - 1) * own.GetValueOrDefault(Stat.VaalFlameblastRadiusPlusPerStage));
                int radius = SkillArea.Radius(basis, stats.GetValueOrDefault, spell: true);
                double damage = Math.Max(0, 1 + burst * own.GetValueOrDefault(Stat.ChargedBlastSpellDamagePlusPctFinalPerStack) / 100d);
                double ailments = Math.Max(0, 1 + burst * own.GetValueOrDefault(Stat.FlameblastAilmentDamagePlusPctFinalPerStack) / 100d);
                session.RainArt(ProjectileSession.Vector(pending.Aim), HarbingerCatalog.FlameblastExplodeAo, .4, radius);
                ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, pending.Aim, radius,
                    ProjectileWorldTime(player), pending.UseOffHand, damageScale: damage,
                    ailmentScale: damage > 0 ? ailments / damage : 0, sequence: pending.Sequence);
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    void ReleaseCompanionFlameDashLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        (int X, int Y) landing, double now)
    {
        int effect = pending.Skill.Effect;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        var attack = pending.ScaledAttack;
        double luminaryMore = CompanionLuminaryDamageMore(player, comp);
        var previous = pending.From;
        var current = landing;
        Lay(previous, current);
        if (own.GetValueOrDefault(Stat.FlameDashRepeatsTargetPreviousLocation) == 0) return;
        int repeats = Math.Clamp(own.GetValueOrDefault(Stat.BaseSpellRepeatCount), 0, 10);
        double interval = Math.Max(.15, attack.Seconds);
        actor.BusyUntil = Math.Max(actor.BusyUntil, now + interval * repeats + .05);
        bool Current() => CompanionContactCurrent(player, session, comp) && actor.ActionGeneration == pending.Generation;
        long start = session.Runtime.Now;
        for (int repeat = 1; repeat <= repeats; repeat++)
            session.ScheduleContact(start + ProjectileRuntime.Time(interval * repeat), Current, () =>
            {
                double when = ProjectileWorldTime(player);
                if (actor.Walk.Position(when) != current || !player.Layout.WalkableFor(previous.X, previous.Y, Math.Max(0, LivingCollision.Size(actor)))
                    || ClientPathfinder.Line(current, previous).Any(player.Barrier.Contains)
                    || player.Layout.Sight is { } sight && ClientPathfinder.LineBelow(current, previous, sight, 1)) return;
                actor.Walk.Teleport(previous.X, previous.Y, when);
                if (comp.ArcticTrailAt is not null) comp.ArcticTrailAt = previous;
                var landing = previous;
                session.World(comp.EntityId, () => MonsterPositionCorrection(comp.EntityId, actor, landing), "mercenary Flame Dash repeat");
                Lay(current, previous);
                (previous, current) = (current, previous);
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack with { Use = null }, current,
                    attack.AreaRadius > 0 ? attack.AreaRadius : 14, when, pending.UseOffHand, sequence: pending.Sequence);
                session.Enqueue(() => PublishMinionOutcomes(player));
            });

        void Lay((int X, int Y) from, (int X, int Y) to)
        {
            double seconds = PlaceCompanionFlameDashGround(session, from, to, attack.SkillId, effect, own,
                actor.Effects.Stats, luminaryMore);
            if (seconds > 0)
                session.World(comp.EntityId, FlameDashGroundSegment(player, comp.EntityId, attack.SkillId, effect,
                    pending.Sequence, from, to, seconds), "mercenary Flame Dash burning ground");
        }
    }

    static bool CompanionFiringTotemAlive(Player player, SpawnedMonster body) =>
        !body.Dead && body.Life > 0 && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(body.ObjectId), body);

    static void QueueCompanionFiringTotemLocked(Player player, CompanionRuntime comp, int effect,
        SkillCatalog.MonsterSummonInfo summon, MonsterAttack attack, (int X, int Y) position, double now)
    {
        string mortar = effect == 12003 ? "Metadata/Projectiles/SoulfeastPrimaryMortar" : "Metadata/Projectiles/DefaultArrow";
        if (Monsters.Find(summon.Variety.ToString()) is not { Supported: true } variety
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var catalog = SkillsFor(player);
        int skillEffect = attack.Effect ?? effect;
        var shot = attack.Projectile ?? BossKits.ArtShot(catalog, skillEffect, comp.Monster.Level);
        if (effect != 5504 && shot is null && catalog.Projectile(mortar) is { } asset)
            shot = new(mortar, asset.Speed, true, 1);
        if (effect != 5504 && shot is null) return;
        attack = attack with
        {
            SkillId = 0x4000, Projectile = effect == 5504 ? null : shot! with { Lobbed = effect is not (11830 or 10865 or 2348) },
            Summon = null, Proxy = true,
        };
        var skills = effect == 11830 ? null : BossKits.SkillsOf(player, variety, comp.Monster.Level, [new(skillEffect, attack, 0)]);
        var at = player.Layout.Near(position);
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.EnqueueLater(async () =>
        {
            await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, at.X, at.Y, friendly: true,
                nonBlocking: true, ownedCurrent: Current, ownedSkills: skills,
                extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
                extraStats: effect is 10882 or 10865 ? [(Stat.MainHandWeaponType, WeaponTypeStats.Bow)] : null,
                ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                owned: (id, body) =>
                {
                    double born = AreaTime(player);
                    var active = comp.ActiveSummons.Where(s => s.SourceEffect == effect
                        && s.FiringTotem is { } old && CompanionFiringTotemAlive(player, old))
                        .OrderBy(s => s.FiringTotem!.ObjectId).ToArray();
                    foreach (var previous in active.Take(Math.Max(0, active.Length + 1 - Math.Max(1, summon.Limit))))
                    {
                        var old = previous.FiringTotem!;
                        comp.ActiveSummons.Remove(previous);
                        comp.WeaponFighters.Remove(old.ObjectId);
                        if (RetireCompanionSentinelLocked(player, old.ObjectId, old))
                            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(old.ObjectId), null,
                                WorldId: old.ObjectId, RemovesObject: true));
                    }
                    body.SummonerId = comp.EntityId;
                    body.NoRewards = true;
                    // shortcut: keep the existing eight-second lifetime for the orb until native AI timings are available.
                    if (effect is 10865 or 2348) PruneWeaponFighters(player, comp, born);
                    body.ExpiresAt = born + (effect == 11830 && !double.IsFinite(summon.Lifetime) ? 8 : summon.Lifetime);
                    comp.WeaponFighters[id] = body;
                    comp.ActiveSummons.Add(new(effect, attack, at, body.ExpiresAt, born + .3) { FiringTotem = body });
                    if (effect == 2348 && NativeMonsterSkillStats(catalog, effect, comp.Monster.Level) is { } native)
                    {
                        comp.SupportStatsByEffect.TryGetValue(effect, out var support);
                        int Get(uint key) => ActorScale.Add(key, comp.Monster.Effects[key], native.GetValueOrDefault(key),
                            support?.GetValueOrDefault(key) ?? 0);
                        int radius = SkillArea.Radius(16, key => Get(key) + (key == SkillArea.Increase
                            ? Get(Stat.HolyFlameTotemConsecratedGroundAreaPlusPct) : 0), spell: true);
                        PlaceCompanionConsecratedGroundLocked(player, at, body.ExpiresAt - born, born, radius,
                            sourceAlive: _ => CompanionFiringTotemAlive(player, body), grantsCurseImmunity: Get(Stat.ConsecratedGroundImmuneToCurses) != 0);
                    }
                });
            await PublishMinionOutcomes(player);
        });
    }

    static void PulseCompanionWitherTotemLocked(Player player, CompanionRuntime comp, SpawnedMonster body,
        MonsterAttack attack, (int X, int Y) centre, double now)
    {
        const int effect = 5504;
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, effect, body.Level) is not { } native) return;
        var own = CompanionSkillStats(comp, effect, native);
        int Own(uint key) => own.GetValueOrDefault(key);
        var area = NonPlayerSkillAreaStats(player, own, effect, body.Effects.Stats);
        int Get(uint key) => area.GetValueOrDefault(key);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => body.Effects[key], Own);
        double wither = WitherDurationSeconds(
            SkillDurationModifiers.Seconds(Own(Stat.ActiveSkillWitheredBaseDurationMs), key => body.Effects[key], Own), Get);
        int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
        if (slow == 0 && NativeMonsterSkillStats(catalog, catalog.EffectRow(WitherEffect), body.Level) is { } ordinary)
            slow = Math.Max(0, -ordinary.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct));
        int radius = SkillArea.Radius(SkillArea.BaseRadius(WitherEffect, Get), Get, spell: true);
        var from = body.Walk.Position(now);
        if (!MeleeArcSight(player, from, centre)) return;
        player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(body.ObjectId, from.X, from.Y,
            centre.X, centre.Y, attack.SkillId, body.NextSequence(), player.MonsterOrderFlags),
            null, body.ObjectId, body, WorldId: body.ObjectId));
        ApplyWitherPulseLocked(player, body.ObjectId, centre, radius, wither, hinder, slow, Get, now);
    }

    const ushort CompanionIceShellRow = 2175;
    const string CompanionIceShellSource = "mercenary vaal arctic armour";

    static void StartCompanionIceShell(Player player, CompanionRuntime comp, double now)
    {
        var m = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), 12340, m.Level) is not { } native) return;
        var own = CompanionSkillStats(comp, 12340, native);
        int hits = own.GetValueOrDefault(Stat.VaalArcticArmourNumberOfHitsAbsorbed);
        double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            stat => m.Effects[stat], own.GetValueOrDefault, SkillDurationModifiers.Kinds.Vaal);
        if (hits <= 0 || seconds <= 0) return;
        int percent = Math.Max(0, 100 + own.GetValueOrDefault(Stat.VaalArcticArmourDamageTakenPlusPctFinalFromHits));
        comp.VaalIceShell = (now + seconds, hits, percent);
        int shieldRegen = own.GetValueOrDefault(Stat.BaseEnergyShieldRegenerationRatePerMinute);
        if (shieldRegen > 0)
            m.SetTemporaryStats(CompanionIceShellSource, new Dictionary<uint, int>
            {
                [Stat.BaseEnergyShieldRegenerationRatePerMinute] = shieldRegen,
            });
        var here = m.Walk.Position(now);
        m.Walk.Order(here.X, here.Y, now);
        m.LastTarget = null;
        player.Area.Buffs.Set(comp.EntityId, new(CompanionIceShellRow, comp.EntityId,
            U68: Buff.Seconds(seconds), Stacks: (ushort)hits));
    }

    static int ConsumeCompanionIceShell(Player player, CompanionRuntime comp, int damage, double now)
    {
        var shell = comp.VaalIceShell;
        if (shell.Hits <= 0) return damage;
        if (now >= shell.Until)
        {
            ClearCompanionIceShell(player, comp);
            return damage;
        }
        if (--shell.Hits == 0) ClearCompanionIceShell(player, comp);
        else
        {
            comp.VaalIceShell = shell;
            player.Area.Buffs.Set(comp.EntityId, new(CompanionIceShellRow, comp.EntityId,
                U68: Buff.Seconds(shell.Until - now), Stacks: (ushort)shell.Hits));
        }
        return ActorScale.Saturate((long)damage * shell.TakenPercent / 100);
    }

    static void ClearCompanionIceShell(Player player, CompanionRuntime comp)
    {
        comp.Monster.RemoveTemporaryStats(CompanionIceShellSource);
        if (comp.VaalIceShell.Hits == 0) return;
        comp.VaalIceShell = default;
        player.Area.Buffs.Clear(comp.EntityId, CompanionIceShellRow, comp.EntityId);
    }

    static void StepCompanionArcticTrail(Player player, CompanionRuntime comp, (int X, int Y) at, double now)
    {
        if (comp.ArcticTrailAt is not { } previous) return;
        if (!HasActiveSelfBuff(comp, 2335, now))
        {
            comp.ArcticTrailAt = null;
            return;
        }
        if (!comp.Monster.Walk.Moving(now) || Dist(previous, at) < 5
            || NativeMonsterSkillStats(SkillsFor(player), 2335, comp.Monster.Level) is not { } native
            || GroundKindOf("Ice", native.GetValueOrDefault(Stat.GroundIceArtVariation)) is not { } art
            || CompanionProjectileSessionLocked(player, now) is not { } session)
            return;
        comp.ArcticTrailAt = at;
        if (Dist(previous, at) > 25) return;
        var own = CompanionSkillStats(comp, 2335, native);
        var chillStats = MergeSkillStats(comp.Monster.Effects.Stats, own);
        var last = previous;
        foreach (var cell in ClientPathfinder.Line(previous, at))
        {
            if (Dist(last, cell) < 5 || !player.Layout.WalkableFor(cell.X, cell.Y, 0)) continue;
            last = cell;
            // shortcut: a two-second patch until the native Arctic Armour ground lifetime is captured.
            PlaceSkillChillingGroundLocked(player, cell, 5, 2, chillStats, art.Art, session: session);
        }
    }

    void StartCompanionChargedDashLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        double now, double duration)
    {
        const int effect = 9485;
        var m = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, m.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        var area = NonPlayerSkillAreaStats(player, own, effect, m.Effects.Stats);
        int Get(uint stat) => area.GetValueOrDefault(stat);
        var path = new ChargedDashPath(pending.From, Get(Stat.SkillTravelDistancePlusPct));
        double limit = Dist(pending.From, pending.Aim);
        double speed = m.Walk.Speed * Math.Max(0, 1 + Get(Stat.ChargedDashMovementSpeedPlusPctFinal) / 100d)
            * Math.Max(0, 1 + Get(Stat.ChargedDashSkillInherentMovementSpeedPlusPctFinal) / 100d);
        int scale = 100 + SkillArea.RadiusPercent(Get, pending.ScaledAttack.Spell);
        int finalRadius = Get(Stat.ChargedDashAreaOfEffectRadiusPlusOfFinalExplosion);
        double interval = Math.Max(.06, duration / 4);
        double previous = now;
        int stages = 0;
        long start = session.Runtime.Now;
        bool Current() => CompanionContactCurrent(player, session, comp) && m.ActionGeneration == pending.Generation;

        for (double at = now + interval; at < now + duration - .01; at += interval) QueueWave(at, release: false);
        QueueWave(now + duration, release: true);
        m.BusyUntil = now + duration + ChargedDashWaveStep * 12;

        void QueueWave(double due, bool release) => session.ScheduleContact(start + ProjectileRuntime.Time(Math.Max(0, due - now)), Current, () =>
        {
            double before = path.Distance;
            path.Advance(pending.Aim, Math.Min(Math.Max(0, limit - before), (due - previous) * speed), player.Layout, player.Barrier);
            previous = due;
            if (path.Distance > before + .01) stages++;
            bool stopped = path.Stopped || path.Distance >= limit - .01;
            var points = path.WavePoints();
            if (stopped && points[^1] != path.End) points = [.. points, path.End];
            var (hitMore, stageMore) = ChargedDashDamage(own, release, stopped, stages);
            var hit = new HashSet<uint>();
            long waveStart = session.Runtime.Now;
            for (int i = 0; i < points.Length; i++)
            {
                var at = points[i];
                int radius = ChargedDashRadius(path.Progress, scale, i == points.Length - 1 ? finalRadius + (release ? 5 : 0) : 0);
                long impact = waveStart + ProjectileRuntime.Time(i * ChargedDashWaveStep);
                session.ScheduleContact(impact, Current, () =>
                {
                    if (ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, at, radius,
                        ProjectileWorldTime(player), pending.UseOffHand, damageScale: hitMore * stageMore,
                        sequence: pending.Sequence, lineOfSight: true,
                        contactFilter: (id, _) => !hit.Contains(id), onHit: id => hit.Add(id)))
                        session.Enqueue(() => PublishMinionOutcomes(player));
                });
            }
        });
    }

    static void ReleaseCompanionBaneLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 10471;
        var catalog = SkillsFor(player);
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(catalog, effect, actor.Level) is not { } native) return;
        var own = CompanionSkillStats(comp, effect, native);
        int Own(uint key) => own.GetValueOrDefault(key);
        var area = NonPlayerSkillAreaStats(player, own, effect, actor.Effects.Stats);
        int Get(uint key) => area.GetValueOrDefault(key);
        int radius = SkillArea.Radius(Own(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: true);
        double baseDps = ChaosGroundDps(Get, Own, Stat.DarkRitualDamagePlusPct) * CompanionLuminaryDamageMore(player, comp);
        var hexes = comp.Kit.Select(skill => (Skill: skill, Hex: MercenaryTables.CanonicalCurseName(catalog.EffectId(skill.Effect))))
            .Where(entry => entry.Hex is not null && CurseCatalog.Hex(entry.Hex))
            .Select(entry => (entry.Skill.Attack.SkillId, Hex: entry.Hex!,
                Stats: NativeMonsterSkillStats(catalog, entry.Skill.Effect, actor.Level) is { } hexNative
                    ? CompanionSkillStats(comp, entry.Skill.Effect, hexNative) : null)).ToArray();
        var at = pending.Aim;
        foreach (var (_, monster) in player.Area.MonstersNear(at, radius))
        {
            var point = monster.Walk.Position(now);
            if (!MinionMayTarget(monster) || Dist(at, point) > radius || !MeleeArcSight(player, at, point)) continue;
            int applied = 0;
            foreach (var (skill, curse, stats) in hexes)
                if (stats is not null && ScriptedAllyApplyCurseLocked(player, comp.EntityId, monster, skill, curse, stats, now, actor.Effects.Stats))
                    applied++;
            double dps = baseDps * Math.Max(0, 1 + applied * Own(Stat.DarkRitualDamagePlusPctFinalPerCurseApplied) / 100d);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => actor.Effects[key],
                key => key == SkillDurationModifiers.IncreasedDuration
                    ? ActorScale.Saturate((long)Own(key) + (long)applied * Own(Stat.DarkRitualSkillEffectDurationPlusPctPerCurseApplied))
                    : Own(key));
            if (dps > 0 && seconds > 0)
                (monster.Bane ??= new()).Apply(now, new(dps, seconds, radius, SpreadMore: 0, SkillId: pending.ScaledAttack.SkillId));
        }
    }

    static bool CompanionOfferingCorpse(SpawnedMonster corpse) => corpse.Hostile && corpse.Dead && corpse.Life == 0
        && !corpse.CorpseConsumed && !corpse.Ailments.Shattered && CorpseTypeAllowsUse(corpse, minionSkill: true);

    static SpawnedMonster? FindCompanionOfferingCorpse(Player player, (int X, int Y) from, double now, int radius) =>
        player.Area.Monsters.Values.Where(CompanionOfferingCorpse)
            .Where(corpse => Dist(from, corpse.Walk.Position(now)) <= radius)
            .MinBy(corpse => Dist(from, corpse.Walk.Position(now)));

    static void ReleaseCompanionOfferingLocked(Player player, CompanionRuntime comp, int effect, double now)
    {
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        var first = FindCompanionOfferingCorpse(player, actor.Walk.Position(now), now, 35);
        if (first is null) return;
        var stats = CompanionSkillStats(comp, effect, native);
        int radius = NonPlayerSkillRadius(player, 15, stats, spell: true, effect, actor.Effects.Stats);
        var centre = first.Walk.Position(now);
        var corpses = player.Area.Monsters
            .Where(entry => CompanionOfferingCorpse(entry.Value) && Dist(centre, entry.Value.Walk.Position(now)) <= radius)
            .OrderBy(entry => ReferenceEquals(entry.Value, first) ? 0 : 1)
            .ThenBy(entry => Dist(centre, entry.Value.Walk.Position(now))).ThenBy(entry => entry.Key).Take(5).ToArray();
        if (corpses.Length == 0) return;
        foreach (var (id, corpse) in corpses)
        {
            corpse.CorpseConsumed = true;
            player.Area.Monsters.Remove(id);
            player.Instance.World.MonsterOrigins.TryRemove(id, out _);
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(id), null, WorldId: id, RemovesObject: true));
        }

        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration)
            + (corpses.Length - 1) * stats.GetValueOrDefault(Stat.OfferingSkillEffectDurationPerCorpse),
            key => actor.Effects[key], stats.GetValueOrDefault);
        if (seconds <= 0) return;
        comp.OfferingUntil = now + seconds;
        bool flesh = effect == 3290;
        ushort row = flesh ? (ushort)295 : (ushort)296;
        IReadOnlyDictionary<uint, int> buff = flesh ? new Dictionary<uint, int>
        {
            [Stat.AttackSpeedPlusPct] = stats.GetValueOrDefault(Stat.AttackSpeedPlusPctGrantedFromSkill),
            [Stat.BaseCastSpeedPlusPct] = stats.GetValueOrDefault(Stat.CastSpeedPlusPctGrantedFromSkill),
            [Stat.BaseMovementVelocityPlusPct] = stats.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct),
        } : new Dictionary<uint, int>
        {
            [Stat.MonsterBaseBlockPct] = stats.GetValueOrDefault(Stat.MonsterBaseBlockPct),
            [Stat.BaseSpellBlockPct] = stats.GetValueOrDefault(Stat.BaseSpellBlockPct),
            [Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently] = stats.GetValueOrDefault(Stat.MinionLifeRegenerationRatePerMinutePctIfBlockedRecently),
        };
        if (CompanionProjectileSessionLocked(player, now) is not { } session) return;
        long endsAt = session.Runtime.Now + ProjectileRuntime.Time(seconds);
        foreach (var ally in comp.WeaponFighters.Values.Where(ally => ally.SummonerId == comp.EntityId
            && !ally.Dead && ally.Life > 0 && !comp.ActiveSummons.Any(s => ReferenceEquals(s.FiringTotem, ally))))
        {
            const string source = "mercenary offering";
            ally.SetTemporaryStats(source, buff);
            player.Area.Buffs.Set(ally.ObjectId, BuffRows.Spec(row, comp.EntityId, buff, seconds));
            session.ScheduleContact(endsAt,
                () => session.Active && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(ally.ObjectId), ally), () =>
                {
                    if (ally.TemporaryStats.TryGetValue(source, out var current) && ReferenceEquals(current, buff))
                    {
                        ally.RemoveTemporaryStats(source);
                        player.Area.Buffs.Clear(ally.ObjectId, row, comp.EntityId);
                    }
                });
        }
    }

    static void QueueCompanionDesecrateLocked(Player player, CompanionRuntime comp, (int X, int Y) aim, double now)
    {
        const int effect = 3255;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        int count = own.GetValueOrDefault(Stat.DesecrateNumberOfCorpsesToCreate);
        int maximum = own.GetValueOrDefault(Stat.DesecrateMaximumNumberOfCorpses);
        if (count <= 0 || maximum < count) return;
        int areaLevel = Packs.For(player.Layout.Id)?.AreaLevel ?? actor.Level;
        int limit = own.GetValueOrDefault(Stat.DesecrateCorpseLevel);
        byte level = (byte)Math.Clamp(Math.Min(areaLevel, limit > 0 ? limit : actor.Level), 1, 100);
        int lifePlus = ActorScale.Saturate((long)actor.Effects[Stat.MaximumLifePlusPctForCorpsesYouCreate]
            + own.GetValueOrDefault(Stat.MaximumLifePlusPctForCorpsesYouCreate));
        var at = player.Layout.Near(aim);
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.EnqueueLater(async () =>
        {
            if (await SpawnDesecratedCorpses(player, [at], comp.DesecratedCorpses, count, maximum, level, lifePlus, Current, comp.EntityId))
                await PublishMinionOutcomes(player);
        });
    }

    static void StartCompanionBlightLocked(Player player, CompanionRuntime comp, PendingCompanionAttack action,
        double now, double interval)
    {
        const int effect = 5852;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        int Own(uint key) => own.GetValueOrDefault(key);
        var area = NonPlayerSkillAreaStats(player, own, effect, actor.Effects.Stats);
        if (area.GetValueOrDefault(Stat.BlightRadiusPlusPct) is int blightArea and not 0)
            area[SkillArea.Increase] = ActorScale.Saturate((long)area.GetValueOrDefault(SkillArea.Increase) + blightArea);
        int Get(uint key) => area.GetValueOrDefault(key);
        int radius = SkillArea.Radius(26, Get, spell: true);
        int limit = Own(Stat.DisplayMaxBlightStacks);
        int slow = Math.Max(0, -Own(Stat.BaseMovementVelocityPlusPct));
        double layer = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => actor.Effects[key], Own);
        double hinder = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), key => actor.Effects[key], Own,
            SkillDurationModifiers.Kinds.Secondary);
        double dps = ChaosGroundDps(Get, Own, null) * CompanionLuminaryDamageMore(player, comp);
        if (radius <= 0 || limit <= 0 || layer <= 0 || interval <= 0) return;
        bool Current() => CompanionContactCurrent(player, session, comp) && actor.ActionGeneration == action.Generation
            && !InGracePeriod(player);
        actor.BusyUntil = Math.Max(actor.BusyUntil, now + interval * SpectreBlightPulses);
        long start = session.Runtime.Now;
        for (int pulse = 1; pulse <= SpectreBlightPulses; pulse++)
        {
            bool last = pulse == SpectreBlightPulses;
            session.ScheduleContact(start + ProjectileRuntime.Time(pulse * interval), Current, () =>
            {
                double when = ProjectileWorldTime(player);
                if (actor.FlinchUntil <= when && MonsterActionFactor(actor, when) > 0)
                    ApplyActorBlightPulse(player, actor, action.Aim, radius, dps, limit, layer, slow, hinder, when);
                if (!last) return;
                player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(comp.EntityId), null,
                    comp.EntityId, actor, WorldId: comp.EntityId));
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    static void ReleaseCompanionChaosGroundLocked(Player player, CompanionRuntime comp, int effect,
        (int X, int Y) aim, double now)
    {
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        int Own(uint key) => own.GetValueOrDefault(key);
        var area = NonPlayerSkillAreaStats(player, own, effect, actor.Effects.Stats);
        int Get(uint key) => area.GetValueOrDefault(key);
        bool storm = effect == 4343;
        int radius = SkillArea.Radius(SkillArea.BaseRadius(storm ? "SandstormChaosElementalMapBoss" : "OfferingOfJudgementChaos", Get),
            Get, spell: true);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => actor.Effects[key], Own);
        double dps = ChaosGroundDps(Get, Own, null) * CompanionLuminaryDamageMore(player, comp);
        if (dps <= 0 || duration <= 0 || radius <= 0) return;
        var from = actor.Walk.Position(now);
        if (storm)
        {
            session.PlaceDamageGround(ProjectileSession.Vector(from), radius, duration, DamageType.Chaos,
                dps, session.Runtime.Now, motionAnchor: actor, groundArt: "ChaosSandstorm");
            return;
        }
        var at = player.Layout.Near(aim);
        double speed = SkillsFor(player).Projectile("Metadata/Projectiles/OfferingOfJudgementProjectileChaos")?.Speed ?? 1000;
        double travel = Dist(from, at) / Math.Max(1, speed / WorldUnits.PerCell);
        session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(travel),
            () => CompanionContactCurrent(player, session, comp),
            () => session.PlaceDamageGround(ProjectileSession.Vector(at), radius, duration, DamageType.Chaos,
                dps, session.Runtime.Now, groundArt: "ChaosOfferingOfJudgement"));
    }

    sealed class CompanionDeceleratingArrow(double range, double speed, double variation) : IProjectileLegs
    {
        const int legs = 8;
        int index;
        ProjectileVector direction;
        public double Lifetime => 1 + range / Math.Max(1, speed) * (1 + variation);
        public bool EndsAfterLegs => true;

        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim)
        {
            direction = (aim - from).Unit;
            return Next(from, blocked: false);
        }

        public ProjectileLeg Next(ProjectileVector from, bool blocked)
        {
            // shortcut: use straight equal-distance legs until a mercenary projectile trace supplies the continuous curve.
            double progress = index++ / (double)legs;
            return new(from + direction * (range / legs), Math.Max(1, speed / (1 + variation * progress)));
        }

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked) =>
            blocked || index >= legs ? null : new(Next(from, blocked));
    }

    static void ScheduleCompanionRainImpacts(ProjectileSession session, ProjectileUse use,
        IReadOnlyList<ProjectileVector> points, int radius, double delay, double interval,
        string stage, string drop, string impact, Func<bool> current)
    {
        long start = session.Runtime.Now;
        var facing = use.Aim - use.Origin;
        float angle = (float)Math.Atan2(facing.X, -facing.Y);
        for (int i = 0; i < points.Count; i++)
        {
            var point = points[i];
            long land = start + ProjectileRuntime.Time(delay + i * interval);
            long falls = Math.Max(start, land - ProjectileRuntime.Time(.218));
            session.ScheduleContact(falls, current, () => session.RainArt(point, drop, 1, rotation: angle, clip: 0));
            session.ScheduleContact(land, current, () =>
            {
                session.RainImpact(use, point, new(stage, radius));
                session.RainArt(point, impact, 1, radius);
            });
        }
    }

    static int? CompanionMinimapIconIndex(MonsterCatalog.Variety? variety)
    {
        if (variety?.ComponentsOrBase is not { } components) return null;
        for (int i = 0; i < components.Count; i++)
            if (components[i] == "MinimapIcon") return i;
        return null;
    }

    static bool RetireCompanionSentinelLocked(Player player, uint id, SpawnedMonster sentinel)
    {
        if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), sentinel)) return false;
        sentinel.Dead = true;
        sentinel.Life = 0;
        sentinel.ActionGeneration++;
        player.Area.Monsters.Remove(id);
        player.Area.MonstersVersion++;
        player.Instance.World.MonsterOrigins.TryRemove(id, out _);
        player.MinionOrigins.TryRemove(id, out _);
        player.Minions.Attacks.Remove(id);
        return true;
    }

    static void StepCompanionCycloneLocked(Player player, CompanionRuntime comp, double now, bool blocked)
    {
        if (comp.Cyclone is not { } cyclone) return;
        var actor = comp.Monster;
        bool interrupted = blocked || actor.ActionGeneration != cyclone.Attack.Generation || now < actor.FlinchUntil;
        if (!interrupted && now >= cyclone.Next && cyclone.Next <= cyclone.Ends)
        {
            var attack = cyclone.Attack;
            double radius = attack.ScaledAttack.AreaRadius > 0 ? attack.ScaledAttack.AreaRadius : 16;
            ApplyCompanionAreaDamageLocked(player, comp, attack.Skill.Effect, attack.ScaledAttack,
                actor.Walk.Position(now), radius, now, attack.UseOffHand, sequence: attack.Sequence, lineOfSight: true);
            comp.Cyclone = cyclone with { Next = now + cyclone.Interval };
        }
        if (!interrupted && now < cyclone.Ends) return;
        comp.Cyclone = null;
        actor.Walk.ChargesThrough = false;
        actor.Walk.SetSpeed(actor.Walk.Speed / cyclone.SpeedScale, now);
        if (actor.Ailments.WalkFactor <= 0) actor.WalkSpeedAtZeroFactor /= cyclone.SpeedScale;
        if (!interrupted)
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionEnded(comp.EntityId), "Mercenary Cyclone ends",
                comp.EntityId, actor, WorldId: comp.EntityId));
    }

    static void ReleaseCompanionHolyHammersLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        int effect = pending.Skill.Effect;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, effect, native);
        int cascades = Math.Max(0, stats.GetValueOrDefault(Stat.HolyHammersMaximumNumberOfHammerslamCascades));
        double initial = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.HolyHammersDamagePlusPctFinalForInitialHammerInCascade) / 100d);
        double radius = pending.ScaledAttack.AreaRadius > 0 ? pending.ScaledAttack.AreaRadius : 18;
        var from = actor.Walk.Position(now);
        var direction = GroundSlamWave.Direction(from, pending.Aim);
        if (direction == default || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        (int X, int Y) Offset((int X, int Y) at, double distance) =>
            (at.X + (int)Math.Floor(direction.X * distance), at.Y + (int)Math.Floor(direction.Y * distance));
        var centre = from;
        var intended = Offset(from, Math.Max(0, radius - LivingCollision.Size(actor) - 2));
        foreach (var cell in ClientPathfinder.Line(from, intended))
        {
            if (player.Barrier.Contains(cell) || !player.Layout.WalkableFor(cell.X, cell.Y, 0)) break;
            centre = cell;
        }
        bool Current() => CompanionContactCurrent(player, session, comp);
        void Slam((int X, int Y) at, int left, double multiplier)
        {
            double when = ProjectileWorldTime(player);
            bool hit = ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, at, radius,
                when, pending.UseOffHand, damageScale: multiplier, sequence: pending.Sequence,
                intimidatingExert: pending.IntimidatingExert, lineOfSight: true);
            session.Enqueue(() => PublishMinionOutcomes(player));
            if (!hit || left == 0 || actor.Dead || comp.Closed) return;
            var next = Offset(at, radius * 1.4);
            if (!player.Layout.WalkableFor(next.X, next.Y, 0) || player.Barrier.Contains(next)
                || !MeleeArcSight(player, at, next)) return;
            session.ScheduleContact(ProjectileRuntime.Time(when + HolySweepHammers.FallSeconds), Current,
                () => Slam(next, left - 1, 1));
        }
        Slam(centre, cascades, initial);
    }

    static void ReleaseCompanionHolySweepLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 120;
        var actor = comp.Monster;
        var at = actor.Walk.Position(now);
        var attack = pending.ScaledAttack;
        List<(int X, int Y)> struck = [];
        ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, attack.AreaRadius > 0 ? attack.AreaRadius : 18,
            now, pending.UseOffHand, sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert,
            lineOfSight: true, struck: struck);
        if (actor.Dead || comp.Closed || struck.Count == 0
            || NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, effect, native);
        if (HolySweepHammers.For(stats.GetValueOrDefault) is not { } hammer
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        double radius = SkillArea.Radius(hammer.BaseRadius, key => ActorScale.Add(key, actor.Effects[key], stats.GetValueOrDefault(key)),
            spell: false);
        var places = HolySweepHammers.Pick(struck, hammer.Count, pending.Sequence, comp.EntityId,
            cell => HolySweepHammers.SweepAngle(at, pending.Aim, cell));
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.ScheduleContact(ProjectileRuntime.Time(now + HolySweepHammers.FallSeconds), Current, () =>
        {
            double when = ProjectileWorldTime(player);
            foreach (var cell in places)
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, cell, radius, when, pending.UseOffHand,
                    damageScale: hammer.More, sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert,
                    lineOfSight: true, unavoidable: hammer.CannotBeEvaded);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void ReleaseCompanionVaalDoubleStrikeLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 9566;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        int limit = stats.GetValueOrDefault(Stat.MaximumNumberOfSummonedDoubles);
        int hits = Math.Clamp(1 + stats.GetValueOrDefault(Stat.BaseSkillNumberOfAdditionalHits), 1, 2);
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            actor.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault, SkillDurationModifiers.Kinds.Vaal);
        bool Current() => CompanionContactCurrent(player, session, comp) && actor.ActionGeneration == pending.Generation;
        void Strike()
        {
            var target = pending.Target;
            if (!MinionMayTarget(target)) return;
            double when = ProjectileWorldTime(player);
            var from = actor.Walk.Position(when);
            var at = target.Walk.Position(when);
            if (Dist(from, at) > pending.ScaledAttack.Range + LivingCollision.Size(target)
                || !MeleeArcSight(player, from, at)) return;
            var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, when, pending.UseOffHand);
            if (!CommitCompanionSingleHitLocked(player, comp, pending.TargetId, target, hit, when, false, pending.Sequence)) return;
            const string variety = "Metadata/Monsters/Double/DoubleDuelistTwo";
            var bodyAttack = hit.Attack with { Effect = 280, SkillId = 0x4000, Use = null, AreaRadius = 0, Hits = 1 };
            session.EnqueueLater(() => SpawnCompanionWeaponFighter(player, comp, variety, bodyAttack, from, seconds, limit,
                damageAlreadyScaled: true));
        }
        Strike();
        if (hits == 2 && !actor.Dead && !comp.Closed)
        {
            // shortcut: use half the remaining action for the second impact until the mercenary clip's second event is traced.
            double second = now + Math.Max(.025, (actor.BusyUntil - now) * .5);
            session.ScheduleContact(ProjectileRuntime.Time(second), Current, () =>
            {
                Strike();
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    static async Task SpawnCompanionWeaponFighter(Player player, CompanionRuntime comp, string path, MonsterAttack attack,
        (int X, int Y) from, double seconds, int limit, bool weaponOnly = false, SpawnedMonster? initialTarget = null,
        bool damageAlreadyScaled = false)
    {
        if (seconds <= 0 || limit <= 0 || attack.Effect is not int effect || Monsters.Find(path) is not { Supported: true } variety) return;
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !comp.Closed
            && !comp.Monster.Dead && player.Companion?.EntityId == comp.EntityId;
        if (!Current()) return;
        if (!damageAlreadyScaled && !attack.Damage.IsZero)
        {
            double scale = CompanionMinionLuminaryDamageFactor(player, comp);
            if (Math.Abs(scale - 1.0) > 1e-6)
                attack = attack with { Damage = attack.Damage.Scale(scale) };
        }
        var items = PlayerInventories.MercenaryRowForKey(comp.Mercenary.Key) is byte row ? ItemsOf(player).Items(row) : [];
        var looks = MercenaryEquipment.VisualsFromItems(comp.Kind, comp.Build, items);
        if (weaponOnly) looks = [.. looks.Where(look => look.Slot == MercenaryGear.MainHand)];
        var skills = BuildCompanionActorSkills(player, variety, comp.Mercenary, comp.SkillLevel, [new(effect, attack, 0)]);
        var at = player.Layout.Near(from);
        uint spawned = await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, at.X, at.Y,
            friendly: true, instanceOwned: true, ownedCurrent: Current, ownedSkills: skills, ownedLooks: looks, nonBlocking: true,
            extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
            ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
            owned: (id, fighter) =>
            {
                double born = AreaTime(player);
                PruneWeaponFighters(player, comp, born);
                var sameKind = comp.WeaponFighters.Where(pair => pair.Value.Variety?.Id == path)
                    .OrderBy(pair => pair.Value.ExpiresAt).ToArray();
                for (int i = 0; i <= sameKind.Length - limit; i++)
                {
                    var (oldId, old) = sameKind[i];
                    if (RetireCompanionSentinelLocked(player, oldId, old))
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(oldId), "Mercenary fighter replaced",
                            WorldId: oldId, RemovesObject: true));
                    comp.WeaponFighters.Remove(oldId);
                }
                fighter.Attack = attack;
                if (initialTarget is not null) SetInitialAlliedFighterTarget(fighter, initialTarget);
                fighter.SummonerId = comp.EntityId;
                fighter.Aggro = fighter.AlliedFighter = fighter.NoRewards = fighter.DamageImmune = true;
                fighter.ExpiresAt = born + seconds;
                comp.WeaponFighters[id] = fighter;
            });
        if (spawned != 0) await PublishMinionOutcomes(player);
    }

    static void QueueCompanionSharpshootersLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 12349;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        int count = Math.Clamp(stats.GetValueOrDefault(Stat.MaximumNumberOfVaalIceShotMirages), 0, 24);
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            actor.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault, SkillDurationModifiers.Kinds.Vaal);
        if (count == 0 || seconds <= 0) return;
        var attack = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, null, now, pending.UseOffHand).Attack;
        if (attack.Projectile is not { } projectile) return;
        var shot = attack with { Projectile = projectile with { Count = 1 }, Ground = null, Summon = null };
        var origin = actor.Walk.Position(now);
        double rear = Math.Atan2(origin.Y - pending.Aim.Y, origin.X - pending.Aim.X);
        for (int i = 0; i < count; i++)
        {
            double angle = rear + (count == 1 ? 0 : i / (double)(count - 1) - .5) * Math.Tau / 3;
            var (sin, cos) = Math.SinCos(angle);
            var spot = (origin.X + (int)Math.Round(cos * 10), origin.Y + (int)Math.Round(sin * 10));
            session.EnqueueLater(() => SpawnCompanionWeaponFighter(player, comp, "Metadata/Monsters/Mirage/RangerMirage",
                shot, spot, seconds, count, damageAlreadyScaled: true));
        }
    }

    static void StartCompanionCausticTrail(ProjectileSession session, ProjectileEntity flight, int radius, double duration,
        double dps, GroundArt? art, Func<bool> current)
    {
        var runtime = session.Runtime;
        double spacing = Math.Max(1, radius / 2d);
        var last = flight.Position;
        session.PlaceCausticGround(last, radius, duration, dps, art);
        Schedule();
        void Schedule() => runtime.Schedule(runtime.Now + ProjectileRuntime.Time(Math.Clamp(spacing / Math.Max(1, flight.Speed), .01, .1)), Sample);
        void Sample()
        {
            if (!session.Active || !current() || !runtime.InFlight(flight.Id)) return;
            var segment = flight.Position - last;
            int pieces = Math.Min(64, (int)Math.Floor(segment.Length / spacing));
            for (int i = 0; i < pieces; i++)
            {
                last += segment.Unit * spacing;
                session.PlaceCausticGround(last, radius, duration, dps, art);
            }
            Schedule();
        }
    }

    static void SweepCompanionShieldChargeLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending,
        (int X, int Y) here, double now)
    {
        var charge = pending.Charge!;
        if (charge.Previous == here) return;
        var start = ProjectileSession.Vector(charge.Previous);
        var movement = ProjectileSession.Vector(here) - start;
        charge.Previous = here;
        int effect = pending.Skill.Effect;
        var attack = pending.ScaledAttack;
        var scale = EvaluateForEffectLocked(player, comp, effect, attack, null, now, pending.UseOffHand).AreaScaleFactor;
        double radius = ShieldChargePathRadius * scale;
        foreach (var (id, enemy) in player.Area.MonstersNear(here, movement.Length + radius + 8).ToArray())
        {
            if (comp.Monster.Dead || comp.Closed) break;
            if (!MinionMayTarget(enemy) || charge.PathTargets.Contains(id)) continue;
            var at = enemy.Walk.Position(now);
            var relative = ProjectileSession.Vector(at) - start;
            var offset = relative - movement.Unit * Math.Clamp(relative.Dot(movement.Unit), 0, movement.Length);
            int body = LivingCollision.Size(enemy);
            if (offset.Length > radius + body || !MeleeArcSight(player, here, at)) continue;
            charge.PathTargets.Add(id);
            var hit = EvaluateForEffectLocked(player, comp, effect, attack, enemy, now, pending.UseOffHand);
            hit = hit with { Attack = hit.Attack with {
                StunThresholdReductionPct = MonsterSkills.ChargeStunReduction(hit.SkillStats, pending.From, here) } };
            if (!CommitCompanionSingleHitLocked(player, comp, id, enemy, hit, now, isProjectile: false,
                sequence: pending.Sequence, intimidatingExert: pending.IntimidatingExert) || !KnockbackAllowed(enemy, now)) continue;
            var behind = ((int)Math.Round(at.X - movement.Unit.X * 4), (int)Math.Round(at.Y - movement.Unit.Y * 4));
            if (KnockbackDestination(behind, at, 4,
                (x, y) => player.Layout.WalkableFor(x, y, body) && !player.Barrier.Contains((x, y))) is { } pushed)
                KnockbackCommitLocked(enemy, pushed, now, player.Area);
        }
    }

    static void StartCompanionStaticStrikeLocked(Player player, CompanionRuntime comp, PendingCompanionAttack attack, double now)
    {
        int effect = attack.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is not { } native) return;
        var own = CompanionSkillStats(comp, effect, native);
        int Own(uint key) => own.GetValueOrDefault(key);
        int Get(uint key) => ActorScale.Add(key, comp.Monster.Effects[key], Own(key));
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), key => comp.Monster.Effects[key], Own);
        if (duration <= 0) return;
        bool active = comp.StaticStrike is { } previous && previous.Until > now;
        comp.StaticStrike = (attack, now + duration, active ? comp.StaticStrike!.Value.Next : now + Interval(Get));
        player.Area.Buffs.Set(comp.EntityId, new(StaticStrikeBuffRow, comp.EntityId, attack.Sequence, U68: Buff.Seconds(duration),
            ActiveSkill: (attack.ScaledAttack.SkillId, SkillsFor(player).ActionHash(effect) ?? 0x2254)));
    }

    static double Interval(Func<uint, int> get) =>
        Math.Max(1, get(Stat.StaticStrikeBaseZapFrequencyMs)) / 1000d
        / Math.Max(.01, 1 + get(Stat.StaticStrikeZapSpeedPlusPct) / 100d);

    static void PulseCompanionStaticStrikeLocked(Player player, CompanionRuntime comp, double now)
    {
        if (comp.StaticStrike is not { } state) return;
        if (now >= state.Until)
        {
            comp.StaticStrike = null;
            player.Area.Buffs.Clear(comp.EntityId, StaticStrikeBuffRow, comp.EntityId);
            return;
        }
        if (state.Next > now) return;
        int effect = state.Attack.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is not { } native) return;
        var own = CompanionSkillStats(comp, effect, native);
        int Get(uint key) => ActorScale.Add(key, comp.Monster.Effects[key], own.GetValueOrDefault(key));
        comp.StaticStrike = (state.Attack, state.Until, now + Interval(Get));
        int radius = NonPlayerSkillRadius(player, 25, own, spell: false, effect, comp.Monster.Effects.Stats);
        int reach = Math.Max(1, (int)Math.Round(radius * (100.0 + Get(Stat.ChainingRangePlusPct)) / 100.0));
        int count = Math.Clamp(Get(Stat.StaticStrikeNumberOfBeamTargets) + Get(Stat.StaticStrikeAdditionalNumberOfBeamTargets), 1, 24);
        int chains = Math.Clamp(FinalChainCount(Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal)), 0, 24);
        double more = Math.Max(0, 1 + Get(Stat.StaticStrikeBeamDamagePlusPctFinal) / 100d);
        var attack = state.Attack.ScaledAttack;
        foreach (var (id, _) in StaticStrikeTargets(player, comp.Monster.Walk.Position(now), radius, reach, count, chains, now))
        {
            if (comp.Monster.Dead || comp.Closed) break;
            if (!player.Area.Monsters.TryGetValue(id, out var enemy) || !MinionMayTarget(enemy)) continue;
            var off = EvaluateForEffectLocked(player, comp, effect, attack, enemy, now, state.Attack.UseOffHand);
            off = ScaleCompanionOffence(off, more);
            CommitCompanionSingleHitLocked(player, comp, id, enemy, off, now, false, state.Attack.Sequence);
        }
    }

    static bool IsBastionProtection(int effect) => effect is 6868 or 8959;

    static IEnumerable<(Player Owner, ActiveCompanion? Companion, uint Id, (int X, int Y) At)> BastionProtectionTargets(
        Player player, CompanionRuntime source, (int X, int Y) from, double now)
    {
        const int reach = 45;
        var allies = new List<(Player Owner, ActiveCompanion? Companion, uint Id, (int X, int Y) At)>();
        foreach (var peer in (player.Instance?.PlayersExcept(player.Id) ?? []).Prepend(player))
        {
            if (peer.Area != player.Area || peer.PlayerLife == 0 || peer.Closed || peer.LeavingArea) continue;
            var at = peer.Walk.Position(now);
            if (Dist(from, at) <= reach && MeleeArcSight(player, from, at)) allies.Add((peer, null, peer.Id, at));
            if (peer.Companion is not { } companion || companion.EntityId == source.EntityId
                || !CompanionAliveInArea(peer, companion)) continue;
            at = companion.Monster.Walk.Position(now);
            if (Dist(from, at) <= reach && MeleeArcSight(player, from, at)) allies.Add((peer, companion, companion.EntityId, at));
        }
        return allies.OrderBy(ally => Dist(from, ally.At)).ThenBy(ally => ally.Id);
    }

    static void QueueCompanionHeraldOfIceLocked(Player player, CompanionRuntime comp, uint victim,
        (int X, int Y) at, double now)
    {
        const int effect = 4029;
        if (!comp.EffectToSkillRow.ContainsKey(effect)
            || NativeMonsterSkillStats(SkillsFor(player), effect, comp.Monster.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        var damage = DamagePacket.Of(DamageType.Cold, stats.GetValueOrDefault(Stat.SecondaryMinimumBaseColdDamage),
            stats.GetValueOrDefault(Stat.SecondaryMaximumBaseColdDamage));
        if (damage.IsZero) return;
        var source = comp.BaseKit.FirstOrDefault(k => k.Effect == effect)?.Attack
            ?? BossKits.AttackFor(player, comp.Monster.Variety!, comp.Monster.Level, effect, 0x4000);
        var explosion = source with { Damage = damage, Secondary = true, Spell = false, Use = null, Hits = 1 };
        int radius = NonPlayerSkillRadius(player, stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius),
            stats, spell: false, effect, comp.Monster.Effects.Stats);
        if (radius <= 0) return;
        session.ScheduleContact(ProjectileRuntime.Time(now), () => CompanionContactCurrent(player, session, comp), () =>
        {
            double when = ProjectileWorldTime(player);
            ApplyCompanionAreaDamageLocked(player, comp, effect, explosion, at, radius, when, false,
                useOverrideBase: true, excludeTarget: victim, lineOfSight: true, unavoidable: true);
            session.RainArt(ProjectileSession.Vector(at), Art.Animated("herald_of_ice_impact", 0), 1, radius);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static bool CompanionRelicAlive(Player player, CompanionRuntime comp) =>
        comp.HolyRelic is { Dead: false, Life: > 0 } body
        && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(body.ObjectId), body);

    static void QueueCompanionHolyRelicLocked(Player player, CompanionRuntime comp, double now)
    {
        if (comp.HolyRelicSpawning || CompanionRelicAlive(player, comp)
            || Monsters.Find("Metadata/Monsters/AnimatedItem/HolyLivingRelic") is not { Supported: true } variety
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var at = player.Layout.Near(comp.Monster.Walk.Position(now));
        var area = player.Area;
        bool Current() => CurrentGameWork && !comp.Closed && !comp.Monster.Dead && !player.Closed && !player.LeavingArea
            && player.PlayerLife > 0 && ReferenceEquals(player.Area, area) && player.Companion?.EntityId == comp.EntityId;
        var nova = BossKits.AttackFor(player, variety, comp.Monster.Level, 9927, 0x4000);
        double luminaryScale = CompanionMinionLuminaryDamageFactor(player, comp);
        if (Math.Abs(luminaryScale - 1.0) > 1e-6 && !nova.Damage.IsZero)
            nova = nova with { Damage = nova.Damage.Scale(luminaryScale) };
        var skills = BossKits.SkillsOf(player, variety, comp.Monster.Level, [new(9927, nova, 0)]);
        comp.HolyRelicSpawning = true;
        session.EnqueueLater(async () =>
        {
            try
            {
                uint spawned = await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, at.X, at.Y,
                    friendly: true, instanceOwned: true, nonBlocking: true, ownedCurrent: Current, ownedSkills: skills,
                    extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
                    ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                    owned: (_, body) =>
                    {
                        body.SummonerId = comp.EntityId;
                        body.NoRewards = true;
                        body.Attack = nova;
                        comp.HolyRelic = body;
                        comp.NextRelicNova = 0;
                    });
                if (spawned != 0) await PublishMinionOutcomes(player);
            }
            finally { comp.HolyRelicSpawning = false; }
        });
    }

    static void TriggerCompanionHolyRelicLocked(Player player, CompanionRuntime comp, double now)
    {
        const int summon = 9792, effect = 9927;
        if (comp.NextRelicNova > now || !CompanionRelicAlive(player, comp) || comp.HolyRelic is not { } relic) return;
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, summon, relic.Level) is not { } nativeOwn
            || NativeMonsterSkillStats(catalog, effect, relic.Level) is not { } native
            || relic.Attack is not { } attack
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, summon, nativeOwn);
        int cooldown = catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, relic.Level));
        comp.NextRelicNova = now + Math.Max(1, cooldown) / 1000d;
        bool Current() => CompanionContactCurrent(player, session, comp) && ReferenceEquals(comp.HolyRelic, relic)
            && CompanionRelicAlive(player, comp);
        session.ScheduleContact(ProjectileRuntime.Time(now), Current, () =>
        {
            double when = ProjectileWorldTime(player);
            var at = relic.Walk.Position(when);
            var novaStats = MergeSkillStats(native, own);
            int radius = NonPlayerSkillRadius(player, attack.AreaRadius > 0 ? (int)Math.Round(attack.AreaRadius) : 20,
                novaStats, spell: true, effect, relic.Effects.Stats);
            ushort sequence = relic.NextSequence();
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(relic.ObjectId, at.X, at.Y,
                at.X, at.Y, attack.SkillId, sequence, player.MonsterOrderFlags), null, relic.ObjectId, relic, WorldId: relic.ObjectId));
            foreach (var (id, target) in player.Area.MonstersNear(at, radius + 8).ToArray())
            {
                var spot = target.Walk.Position(when);
                if (!MinionMayTarget(target) || Dist(at, spot) > radius + LivingCollision.Size(target)
                    || !MeleeArcSight(player, at, spot)) continue;
                ScriptedAllyHitLocked(player, relic.ObjectId, relic, id, target, attack, when, AreaRng(player));
            }
            double regenSeconds = SkillDurationModifiers.Seconds(native.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                _ => 0, key => ActorScale.Add(key, native.GetValueOrDefault(key), own.GetValueOrDefault(key)));
            GrantHolyRelicRegenerationLocked(player, relic.ObjectId, at, radius, regenSeconds, own, when);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void ReleaseCompanionVoltaxicBurstLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 11977;
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, effect, native);
        var attack = pending.ScaledAttack;
        long due = session.Runtime.Now + ProjectileRuntime.Time(VoltaxicBurstDelaySeconds(player, effect, own, actor.Effects.Stats));
        ulong cast = RegisterVoltaxicBurstCast(player, comp.EntityId, attack.SkillId, effect,
            session.Runtime.Now, due, syncClient: true);
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.Runtime.Schedule(due, () =>
        {
            if (!TryConsumeVoltaxicBurstCast(player, comp.EntityId, attack.SkillId, effect, cast, session.Runtime.Now,
                syncClient: true, out int stacks) || !Current()) return;
            double when = ProjectileWorldTime(player);
            var centre = actor.Walk.Position(when);
            int radius = VoltaxicBurstRadius(player, effect, own, actor.Effects.Stats, playerCaster: false);
            session.RainArt(ProjectileSession.Vector(centre), VoltaxicBurstAo, VoltaxicBurstArtSeconds, radius);
            ApplyCompanionAreaDamageLocked(player, comp, effect, attack, centre, radius, when, pending.UseOffHand,
                damageScale: VoltaxicBurstStackMore(stacks, own), sequence: pending.Sequence, lineOfSight: true,
                onHit: id => MarkVoltaxicBurstHit(player, id, pending.ScaledAttack.SkillId, effect, own, [], when, radius, playerOwned: false, companionBlast: CorpseBlast));
            session.Enqueue(() => PublishMinionOutcomes(player));
        });

        void CorpseBlast(VoltaxicBurstDeath death, double when)
        {
            if (!Current()) return;
            double raw = (death.Corpse.MaxLifeWithoutParty ?? death.Corpse.MaxLife) * (double)death.Mark.LifePercent / 100;
            var blast = attack with { Damage = DamagePacket.Of(DamageType.Lightning, raw, raw), Spell = false,
                Secondary = true, Use = null, Hits = 1 };
            ApplyCompanionAreaDamageLocked(player, comp, effect, blast, death.At, death.Mark.Radius, when, false,
                useOverrideBase: true, excludeTarget: death.Entity, sequence: pending.Sequence, lineOfSight: true, unavoidable: true);
            session.Enqueue(() => PublishMinionOutcomes(player));
        }
    }

    static void ReleaseCompanionDarkBargainLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        const int effect = 5954, ordinary = 5955;
        var actor = comp.Monster;
        var catalog = SkillsFor(player);
        if (NativeMonsterSkillStats(catalog, effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var parent = NativeMonsterSkillStats(catalog, ordinary, actor.Level);
        var own = CompanionSkillStats(comp, effect, native);
        int Get(uint key) => own.GetValueOrDefault(key);
        // The mercenary row uses zero here to suppress payment in the no-skeleton case.
        int percent = Math.Max(Get(Stat.SkeletalChainsAoePctHealthDealtAsChaosDamage),
            parent?.GetValueOrDefault(Stat.SkeletalChainsAoePctHealthDealtAsChaosDamage) ?? 0);
        int chains = FinalChainCount((native.ContainsKey(Stat.NumberOfChains) ? 0 : parent?.GetValueOrDefault(Stat.NumberOfChains) ?? 0)
            + Get(Stat.NumberOfChains), Get(Stat.SupportChainCountPlusPctFinal));
        var origin = actor.Walk.Position(now);
        var skeletons = (player.Instance?.PlayersExcept(player.Id) ?? []).Prepend(player)
            .Where(ally => ally.Area == player.Area && ally.PlayerLife > 0 && !ally.Closed && !ally.LeavingArea)
            .SelectMany(ally => ally.Summons.Fighters.Values.Where(golem =>
                golem.Definition.Kind is "Skeleton" or "VaalSkeleton" && GolemCurrent(ally, golem)
                && golem.Monster is { Dead: false, Life: > 0 }))
            .ToDictionary(golem => golem.Id, golem => golem.Monster);
        var blasts = DarkBargainChain([.. skeletons.Select(pair =>
            (pair.Key, pair.Value.Walk.Position(now), pair.Value.Life, pair.Value.MaxLife))], pending.Aim, origin, percent, chains);
        if (blasts.Count == 0) blasts.Add((origin, 0, 0));
        var skill = UnscaledBaseAttack(comp, effect, pending.Skill.Attack);
        int basis = skill.AreaRadius > 0 ? (int)Math.Round(skill.AreaRadius) : 20;
        int radius = NonPlayerSkillRadius(player, basis, own, spell: true, effect, actor.Effects.Stats);
        bool Current() => CompanionContactCurrent(player, session, comp);
        for (int i = 0; i < blasts.Count; i++)
        {
            var (initialAt, _, id) = blasts[i];
            session.ScheduleContact(ProjectileRuntime.Time(now + i * DarkBargainChainSeconds), Current, () =>
            {
                double when = ProjectileWorldTime(player);
                var at = initialAt;
                int paid = 0;
                if (id != 0)
                {
                    if (skeletons[id] is not { Dead: false, Life: > 0 } skeleton
                        || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), skeleton)) return;
                    at = skeleton.Walk.Position(when);
                    paid = DarkBargainLifePaid(skeleton.Life, skeleton.MaxLife, percent);
                    if (paid > 0)
                    {
                        skeleton.Life -= (uint)paid;
                        player.Area.Life.Set(id, AreaLife.LifePool, skeleton.Life);
                    }
                }
                double more = id == 0 ? Math.Max(0, 1 + Get(Stat.SkeletalChainsNoMinionsDamagePlusPctFinal) / 100d) : 1;
                var attack = skill with { Damage = skill.Damage.Add(DamageType.Chaos, new(paid, paid)) };
                ApplyCompanionAreaDamageLocked(player, comp, effect, attack, at, radius, when,
                    pending.UseOffHand, useOverrideBase: true, damageScale: more, sequence: pending.Sequence, lineOfSight: true);
                session.RainArt(ProjectileSession.Vector(at), id == 0 ? DarkBargainPlayerAo : DarkBargainSkeletonAo, 1.5, radius);
                session.Enqueue(() => PublishMinionOutcomes(player));
            });
        }
    }

    static void ReleaseCompanionVenomBladesLocked(Player player, CompanionRuntime comp,
        (int X, int Y) from, (int X, int Y) at, double now)
    {
        if (comp.VenomBlades.Count == 0
            || NativeMonsterSkillStats(SkillsFor(player), 10849, comp.Monster.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session)
            return;
        var own = CompanionSkillStats(comp, 10849, native);
        comp.VenomBlades.RemoveAll(blade => blade.Expires <= session.Runtime.Now);
        int limit = Math.Clamp(own.GetValueOrDefault(Stat.SnappingAdderMaximumProjectilesReleased), 0, 256);
        int retain = Math.Clamp(own.GetValueOrDefault(Stat.SnappingAdderPctChanceToRetainProjectileOnRelease), 0, 100);
        double more = Math.Max(0, 1 + own.GetValueOrDefault(Stat.SnappingAdderReleasedProjectileDamagePlusPctFinal) / 100d);
        var blades = comp.VenomBlades.Take(limit).ToArray();
        var origin = ProjectileSession.Vector(at);
        var delta = origin - ProjectileSession.Vector(from);
        var heading = delta.Length > 1e-6 ? delta.Unit : new ProjectileVector(1, 0);
        for (int i = 0; i < blades.Length; i++)
        {
            var blade = blades[i];
            if (blade.Use.Payload is not ObjectProjectileOffense shot) continue;
            if (AreaRng(player).Next(100) >= retain) comp.VenomBlades.Remove(blade);
            var profile = blade.Use.Profile with
            {
                Id = Art.Projectile(VenomGyreReleased, 0), Count = 1,
                Returns = false, CannotReturn = true, ReturnChancePercent = 0, ReturnRolls = null,
                ParallelOrigins = null, NativeVolley = null, SequentialDelay = 0,
            };
            double progress = i / (double)blades.Length;
            var direction = heading.Rotate(progress * Math.Tau);
            var use = blade.Use with
            {
                Profile = profile, Origin = origin, Aim = origin + direction * profile.Range,
                Payload = shot with { OnReturn = null, Hit = (s, hit) => shot.Hit(s, hit with { Multiplier = hit.Multiplier * more }) },
                ReturnAnchor = null, RadialLaunchOffset = 0, ProjectileSpeeds = null, ProjectileTargets = null, ProjectilePayloads = null,
            };
            session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(.2 * progress),
                () => CompanionContactCurrent(player, session, comp), () => session.ReleaseNow(use));
        }
    }

    static bool BindingRelicAlive(Player player, SpawnedMonster relic) => !relic.Dead && relic.Life > 0
        && ReferenceEquals(player.Area.Monsters.GetValueOrDefault(relic.ObjectId), relic);

    static void QueueCompanionBindingRelicsLocked(Player player, CompanionRuntime comp,
        SkillCatalog.MonsterSummonInfo summon, (int X, int Y) origin, double now)
    {
        if (comp.BindingRelicsSpawning || Monsters.Find(summon.Variety.ToString()) is not { Supported: true } variety
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        comp.BindingRelicsSpawning = true;
        comp.BindingRelics.RemoveAll(relic => !BindingRelicAlive(player, relic));
        var area = player.Area;
        bool Current() => CurrentGameWork && !comp.Closed && !comp.Monster.Dead && !player.Closed && !player.LeavingArea
            && player.PlayerLife > 0 && ReferenceEquals(player.Area, area) && player.Companion?.EntityId == comp.EntityId;
        session.EnqueueLater(async () =>
        {
            try
            {
                bool spawnedAny = false;
                int count = Math.Clamp(summon.Count, 1, 8);
                for (int i = 0; i < count && Current(); i++)
                {
                    var (sin, cos) = Math.SinCos(i * Math.Tau / count);
                    var at = player.Layout.Near((origin.X + (int)Math.Round(7 * cos), origin.Y + (int)Math.Round(7 * sin)));
                    uint spawned = await SpawnMonster(player, variety, comp.Monster.Level, MonsterRarity.Normal, at.X, at.Y,
                        friendly: true, instanceOwned: true, nonBlocking: true, ownedCurrent: Current,
                        extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
                        owned: (_, relic) =>
                        {
                            relic.NoRewards = true;
                            relic.SummonerId = comp.EntityId;
                            relic.ExpiresAt = AreaTime(player) + summon.Lifetime;
                            comp.BindingRelics.Add(relic);
                        });
                    spawnedAny |= spawned != 0;
                }
                if (spawnedAny) await PublishMinionOutcomes(player);
            }
            finally { comp.BindingRelicsSpawning = false; }
        });
    }

    static void TriggerCompanionBindingRelicLocked(Player player, CompanionRuntime comp, SpawnedMonster enemy,
        (int X, int Y) from, double now)
    {
        if (comp.Closed || comp.Monster.Dead || !MinionMayTarget(enemy)
            || NativeMonsterSkillStats(SkillsFor(player), 11829, comp.Monster.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var own = CompanionSkillStats(comp, 11829, native);
        // shortcut: the native relic row supplies no aura radius or damage percentage; replace these values when extracted.
        int radius = NonPlayerSkillRadius(player, 30, own, spell: true, 11829, comp.Monster.Effects.Stats);
        var relic = comp.BindingRelics.FirstOrDefault(body => BindingRelicAlive(player, body)
            && Dist(body.Walk.Position(now), from) <= radius);
        if (relic is null) return;
        session.ScheduleContact(ProjectileRuntime.Time(now),
            () => CompanionContactCurrent(player, session, comp) && BindingRelicAlive(player, relic), () =>
        {
            if (!MinionMayTarget(enemy) || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(enemy.ObjectId), enemy)) return;
            double when = ProjectileWorldTime(player);
            double raw = (enemy.MaxLifeWithoutParty ?? enemy.MaxLife) * .05 * CompanionMinionLuminaryDamageFactor(player, comp);
            var attack = new MonsterAttack(0x4000, .1, radius, DamagePacket.Of(DamageType.Physical, raw, raw)) { Secondary = true };
            ScriptedAllyHitLocked(player, relic.ObjectId, relic, enemy.ObjectId, enemy, attack, when, AreaRng(player),
                false, 0, default, out _, cannotCrit: true, ignoreEvasion: true, cannotInflictAilments: true);
            session.Enqueue(() => PublishMinionOutcomes(player));
        });
    }

    static void QueueCompanionFallingZombieLocked(Player player, CompanionRuntime comp, (int X, int Y) aim, double now)
    {
        const int impact = 7133;
        const string path = "Metadata/Monsters/RaisedZombies/RaisedZombieStandard";
        byte level = comp.Monster.Level;
        if (Monsters.Find(path) is not { Supported: true } variety
            || BossKits.BodyAttack(player, variety, level, impact, 0x4000) is not { } attack
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var at = player.Layout.Near(aim);
        double zombieScale = CompanionMinionLuminaryDamageFactor(player, comp);
        if (Math.Abs(zombieScale - 1.0) > 1e-6 && !attack.Damage.IsZero)
            attack = attack with { Damage = attack.Damage.Scale(zombieScale) };
        var skills = BossKits.SkillsOf(player, variety, level, [new(impact, attack, 0)]);
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea
            && CompanionContactCurrent(player, session, comp);
        session.EnqueueLater(async () =>
        {
            await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y, friendly: true, instanceOwned: true,
                nonBlocking: true, ownedCurrent: Current, ownedSkills: skills,
                extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: false),
                ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                owned: (id, body) =>
                {
                    double born = AreaTime(player);
                    body.SummonerId = comp.EntityId;
                    body.NoRewards = body.DamageImmune = true;
                    body.ExpiresAt = born + Math.Max(1.0, attack.Seconds + 0.5);
                    comp.WeaponFighters[id] = body;
                    ushort sequence = body.NextSequence();
                    player.Minions.OutputQueue.Add(new(InstanceProtocol.ActionStarted(id, at.X, at.Y, at.X, at.Y,
                        attack.SkillId, sequence, player.MonsterOrderFlags), null, id, body, WorldId: id));
                    // GAZombieCorpseGroundImpact defines its circle in GeometryAttack, not the stat set.
                    double radius = ClientTables.TableOrNull("GeometryAttack")?.By("Id")[SkillsFor(player).BehaviourVariation(impact)]
                        .Where(static row => row.IntOrNull("__col4") == 1)
                        .Select(static row => row.IntOrNull("__col6")).FirstOrDefault() ?? attack.AreaRadius;
                    var liveSession = CompanionProjectileSessionLocked(player, born) ?? session;
                    liveSession.ScheduleContact(liveSession.Runtime.Now + ProjectileRuntime.Time(Math.Max(.05, attack.Seconds * (attack.Release?.Fraction ?? .5))),
                        Current, () =>
                        {
                            if (!comp.WeaponFighters.Remove(id) || body.Dead) return;
                            double when = ProjectileWorldTime(player);
                            foreach (var (targetId, target) in player.Area.MonstersNear(at, radius + 8).ToArray())
                            {
                                var point = target.Walk.Position(when);
                                if (MinionMayTarget(target) && Dist(at, point) <= radius + LivingCollision.Size(target)
                                    && MeleeArcSight(player, at, point))
                                    ScriptedAllyHitLocked(player, id, body, targetId, target, attack, when, AreaRng(player));
                            }
                            if (RetireCompanionSentinelLocked(player, id, body))
                                player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(id), null,
                                    WorldId: id, RemovesObject: true));
                            liveSession.Enqueue(() => PublishMinionOutcomes(player));
                        });
                });
            await PublishMinionOutcomes(player);
        });
    }


    const int CompanionTempestShield = 1571;

    static IReadOnlyDictionary<uint, int>? CompanionTempestShieldStats(Player player, CompanionRuntime comp) =>
        comp.Computed.Weapons.HasShield && comp.EffectToSkillRow.ContainsKey(CompanionTempestShield)
            ? NativeMonsterSkillStats(SkillsFor(player), CompanionTempestShield, comp.Monster.Level) : null;

    static void TriggerCompanionTempestShieldLocked(Player player, CompanionRuntime comp, uint id,
        SpawnedMonster target, double now)
    {
        const int effect = CompanionTempestShield;
        if (comp.Closed || comp.Monster.Dead || CompanionTempestShieldStats(player, comp) is not { } stats
            || !MinionMayTarget(target) || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), target)) return;
        var source = comp.BaseKit.FirstOrDefault(k => k.Effect == effect)?.Attack
            ?? BossKits.AttackFor(player, comp.Monster.Variety!, comp.Monster.Level, effect, 0x4000);
        var attack = source with { Spell = true, Use = null };
        var own = CompanionSkillStats(comp, effect, stats);
        int Get(uint key) => ActorScale.Add(key, comp.Monster.Effects[key], own.GetValueOrDefault(key));
        int chains = Math.Clamp(FinalChainCount(
            Get(Stat.NumberOfChains) + (long)Get(Stat.TempestShieldNumOfAdditionalProjectilesInChain),
            Get(Stat.SupportChainCountPlusPctFinal)), 0, 24);
        int radius = Math.Max(1, (int)Math.Round(60 * (100.0 + Get(Stat.ChainingRangePlusPct)) / 100));
        var used = new HashSet<uint>();
        for (int hop = 0; hop <= chains && !comp.Monster.Dead && !comp.Closed; hop++)
        {
            used.Add(id);
            var at = target.Walk.Position(now);
            var hit = EvaluateForEffectLocked(player, comp, effect, attack, target, now, false, useOverrideBase: true);
            CommitCompanionSingleHitLocked(player, comp, id, target, hit, now, isProjectile: false);
            if (comp.Monster.Dead || comp.Closed) break;
            var next = player.Area.MonstersNear(at, radius)
                .Where(e => !used.Contains(e.Key) && MinionMayTarget(e.Value))
                .Select(e => (e.Key, e.Value, Pos: e.Value.Walk.Position(now)))
                .Select(e => (e.Key, e.Value, e.Pos, Distance: Dist(at, e.Pos)))
                .Where(e => e.Distance <= radius && MeleeArcSight(player, at, e.Pos))
                .OrderBy(e => e.Distance).ThenBy(e => e.Key).FirstOrDefault();
            if (next.Key == 0) break;
            (id, target) = (next.Key, next.Value);
        }
    }

    static void QueueCompanionHolyArmamentLocked(Player player, CompanionRuntime comp, SpawnedMonster target, double now)
    {
        if (comp.Computed.Weapons.MainHand is not { IsMelee: true } hand || hand.LocalDamage.IsZero
            || NativeMonsterSkillStats(SkillsFor(player), 11078, comp.Monster.Level) is not { } nativeStats) return;
        var stats = CompanionSkillStats(comp, 11078, nativeStats);
        if (stats.GetValueOrDefault(Stat.HolyStrikeAnimatesOwnersMainHandWeapon) == 0) return;
        const string path = "Metadata/Monsters/AnimatedItem/HolyStrikeAnimatedWeapon";
        const int effect = 11080;
        if (Monsters.Find(path) is not { Supported: true } variety
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var native = BossKits.AttackFor(player, variety, comp.Monster.Level, effect, 0x4000);
        int toLightning = stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToLightning);
        var damage = toLightning > 0
            ? hand.LocalDamage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Lightning, toLightning))
            : hand.LocalDamage;
        double minionMore = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.ActiveSkillMinionDamagePlusPctFinal) / 100d);
        damage = damage.Scale(minionMore);
        if (damage.IsZero) return;
        var attack = native with
        {
            Effect = effect,
            Seconds = Math.Max(0.15, hand.AttackMs / 1000d),
            Damage = damage,
            Range = Math.Max(native.Range, hand.Range) + Math.Max(0, stats.GetValueOrDefault(Stat.MinionMeleeRangePlus)),
        };
        var at = target.Walk.Position(now);
        double seconds = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            comp.Monster.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault);
        int limit = Math.Max(1, stats.GetValueOrDefault(Stat.BaseHolyStrikeMaximumNumberOfAnimatedWeapons));
        if (seconds > 0)
            session.EnqueueLater(() => SpawnCompanionWeaponFighter(player, comp, path, attack, at, seconds, limit,
                weaponOnly: true, initialTarget: target));
    }

    static void ReleaseCompanionIceCrashLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        var area = new Dictionary<uint, int>(actor.Effects.Stats);
        foreach (var (key, value) in stats)
            area[key] = ActorScale.Add(key, value, area.GetValueOrDefault(key));
        var from = actor.Walk.Position(now);
        var centre = IceCrashUse.Impact(player, from, pending.Aim, Math.Max(0, IceCrashUse.BaseRadius(0, stats) - LivingCollision.Size(actor)));
        var ice = new IceCrashUse(player, centre, player.ProjectileEpoch, AttackHand.Main, false,
            area, stats, 1, null, 0, null, null, (_, at) => MeleeArcSight(player, centre, at));
        bool Current() => CompanionContactCurrent(player, session, comp);
        void Strike(int stage)
        {
            double when = ProjectileWorldTime(player);
            List<(uint Id, SpawnedMonster M)> targets = [];
            var evaluated = ice.AppendStage(stage, when, targets);
            foreach (var (id, target) in targets)
            {
                var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, when, pending.UseOffHand);
                hit = ScaleCompanionOffence(hit, evaluated.More);
                CommitCompanionSingleHitLocked(player, comp, id, target, hit, when, false,
                    pending.Sequence, intimidatingExert: pending.IntimidatingExert);
            }
            session.Enqueue(() => PublishMinionOutcomes(player));
        }
        Strike(0);
        for (int phase = 1; phase < ice.StageCount; phase++)
        {
            int stage = phase;
            session.ScheduleContact(ProjectileRuntime.Time(now + phase * IceCrashUse.Interval), Current, () => Strike(stage));
        }
    }

    static void ReleaseCompanionConvictionLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        var from = actor.Walk.Position(now);
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.ReleaseConvictionWave(comp.EntityId, effect, stats, actor.Effects.Stats, from, pending.Aim, Current,
            (at, radius, covers) =>
            {
                ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, at, Math.Max(1, radius),
                    ProjectileWorldTime(player), pending.UseOffHand, sequence: pending.Sequence, contactFilter: covers);
                session.Enqueue(() => PublishMinionOutcomes(player));
            }, playerCaster: false);
    }

    static bool TickCompanionDivineIreLocked(Player player, CompanionRuntime comp, (int X, int Y) here, double now, bool blocked)
    {
        if (comp.DivineIre is not { } channel) return false;
        var pending = channel.Attack;
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (blocked || pending.Generation != actor.ActionGeneration || now < actor.FlinchUntil || MonsterActionFactor(actor, now) <= 0
            || NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native)
        {
            EndChannel();
            return false;
        }
        if (now < channel.NextPulse) return true;

        var stats = CompanionSkillStats(comp, effect, native);
        int stages = channel.Stages + 1;
        int radius = SkillArea.Radius(DivineIreBaseRadius,
            key => ActorScale.Add(key, actor.Effects[key], stats.GetValueOrDefault(key)), spell: true);
        int count = Math.Max(0, stats.GetValueOrDefault(Stat.DivineTempestBaseNumberOfNearbyEnemiesToZap)
            + actor.Effects[Stat.DivineTempestNumberOfAdditionalNearbyEnemiesToZap]);
        double more = Math.Max(0, 1 + stats.GetValueOrDefault(Stat.DivineTempestDamagePlusPctFinalWhileChannelling) / 100d);
        foreach (var (id, target) in player.Area.MonstersNear(here, radius)
            .Where(e => MinionMayTarget(e.Value)
                && Dist(here, e.Value.Walk.Position(now)) <= radius
                && DivineIreVisible(player, here, e.Value.Walk.Position(now)))
            .OrderBy(e => Dist(here, e.Value.Walk.Position(now))).ThenBy(e => e.Key).Take(count).ToArray())
        {
            var hit = EvaluateForEffectLocked(player, comp, effect, pending.ScaledAttack, target, now, false);
            hit = ScaleCompanionOffence(hit, more);
            if (CommitCompanionSingleHitLocked(player, comp, id, target, hit, now, false, pending.Sequence)
                && (target.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
                    ? stats.GetValueOrDefault(Stat.DivineTempestStageOnHittingRareUnique) != 0
                    : RandomRolls.Chance(stats.GetValueOrDefault(Stat.DivineTempestStageOnHittingNormalMagicPctChance), 100, AreaRng(player))))
                stages++;
        }

        if (actor.Dead || comp.Closed)
        {
            EndChannel();
            return false;
        }

        stages = Math.Min(DivineIreMaxStages, stages);
        if (stages < DivineIreMaxStages && MinionMayTarget(pending.Target))
        {
            player.Minions.OutputQueue.Add(new(InstanceEntities.StatsUpdate(comp.EntityId,
                [(Stat.DivineTempestCurrentNumberOfStages, stages)]), null, comp.EntityId, actor, WorldId: comp.EntityId));
            comp.DivineIre = (pending, channel.Interval, now + channel.Interval, stages);
            return true;
        }

        var aim = MinionMayTarget(pending.Target) ? pending.Target.Walk.Position(now) : pending.Aim;
        var direction = aim == here ? new ProjectileVector(1, 0) : (ProjectileSession.Vector(aim) - ProjectileSession.Vector(here)).Unit;
        DivineIreReleaseShape(player, effect, stats, actor.Effects.Stats, here, direction, stages, false,
            (reach, hit, ailments, shape) => ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack,
                here, reach, now, false, damageScale: hit, sequence: pending.Sequence,
                ailmentScale: hit > 0 ? ailments / hit : 0,
                contactFilter: (_, at) => shape(at) && DivineIreVisible(player, here, at)),
            playerCaster: false);
        EndChannel();
        actor.BusyUntil = Math.Max(actor.BusyUntil, now + .15);
        return false;

        void EndChannel()
        {
            comp.DivineIre = null;
            player.Minions.OutputQueue.Add(new(InstanceProtocol.ChannelFinished(comp.EntityId, pending.Sequence),
                null, comp.EntityId, actor, WorldId: comp.EntityId));
            player.Minions.OutputQueue.Add(new(InstanceEntities.StatsUpdate(comp.EntityId,
                [(Stat.DivineTempestCurrentNumberOfStages, 0)]), null, comp.EntityId, actor, WorldId: comp.EntityId));
        }
    }

    static void ReleaseCompanionTornadoLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        var element = TornadoElement(player, stats);
        bool Current() => CompanionContactCurrent(player, session, comp);
        session.ReleaseTornado(comp.EntityId, effect, actor.Level, stats, actor.Effects.Stats, element,
            actor.Walk.Position(now), pending.Aim, Current, (at, radius) =>
            {
                ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, at, radius,
                    ProjectileWorldTime(player), false, sequence: pending.Sequence, lineOfSight: true, strikeElement: element);
                session.Enqueue(() => PublishMinionOutcomes(player));
            }, playerCaster: false);
    }

    static void ReleaseCompanionPurifyingFlameLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var actor = comp.Monster;
        int effect = pending.Skill.Effect;
        if (NativeMonsterSkillStats(SkillsFor(player), effect, actor.Level) is not { } native
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var stats = CompanionSkillStats(comp, effect, native);
        var origin = actor.Walk.Position(now);
        bool Current() => CompanionContactCurrent(player, session, comp);
        SchedulePurifyingFlame(player, session, effect, stats, actor.Effects.Stats, origin, pending.Aim, Current,
            (radius, filter, more, onHit) =>
            {
                ApplyCompanionAreaDamageLocked(player, comp, effect, pending.ScaledAttack, pending.Aim, radius,
                    ProjectileWorldTime(player), false, damageScale: more, sequence: pending.Sequence,
                    contactFilter: filter, onHit: onHit);
                session.Enqueue(() => PublishMinionOutcomes(player));
            }, placeGround: (radius, duration, when) => PlaceCompanionConsecratedGroundLocked(player, pending.Aim, duration, when, radius),
            playerCaster: false);
    }

    static void PulseCompanionRayTotemLocked(Player player, CompanionRuntime comp, CompanionSummon totem, double now)
    {
        var catalog = SkillsFor(player);
        var actor = comp.Monster;
        if (NativeMonsterSkillStats(catalog, totem.SourceEffect, actor.Level) is not { } native) return;
        var own = CompanionSkillStats(comp, totem.SourceEffect, native);
        var caster = actor.Effects.Stats;
        double length = RayBaseLength * Math.Max(0, 1 + (caster.GetValueOrDefault(Stat.FireBeamLengthPlusPct)
            + own.GetValueOrDefault(Stat.FireBeamLengthPlusPct)) / 100d);
        if (length <= 0) return;
        totem.NextActAt = now + Math.Max(.03, totem.BodyAttack.Seconds);
        var target = player.Area.MonstersNear(totem.At, length)
            .Where(entry => MinionMayTarget(entry.Value) && !entry.Value.Invulnerable)
            .Select(entry => entry.Value.Walk.Position(now))
            .Where(at => Dist(totem.At, at) <= length && MeleeArcSight(player, totem.At, at))
            .OrderBy(at => Dist(totem.At, at)).Select(at => ((int X, int Y)?)at).FirstOrDefault();
        if (target is { } aim)
        {
            double luminaryMore = comp.Mercenary.IsPermanent
                ? LuminaryBonusesOf(player).MercenaryDamageMoreFactor(comp.Mercenary.Level, comp.Computed.EquippedUniqueCount) : 1;
            PulseTotemScorchingRayLocked(player, totem.RaySourceId, totem.At, own, caster, aim, now, luminaryMore);
        }
    }

    bool TryStartCompanionSpectreLocked(Player player, CompanionRuntime comp, (int X, int Y) here, double now, double actionRate)
    {
        if (comp.SpectreSpawning || now < comp.Cooldowns.GetValueOrDefault(982)
            || comp.Kit.FirstOrDefault(skill => skill.Effect == 982) is not { } raise
            || NativeMonsterSkillStats(SkillsFor(player), 982, comp.Monster.Level) is not { } native)
            return false;
        var stats = CompanionSkillStats(comp, 982, native);
        foreach (var (id, spectre) in comp.Spectres.ToArray())
            if (spectre.Dead || now >= spectre.ExpiresAt || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), spectre))
                comp.Spectres.Remove(id);
        int cap = Math.Max(1, stats.GetValueOrDefault(Stat.BaseNumberOfSpectresAllowed)
            + comp.Monster.Effects[Stat.BaseNumberOfSpectresAllowed]);
        if (comp.Spectres.Count >= cap || SummonCorpse(player, here, 0, Math.Max(15, raise.Attack.Range),
                cannotUseSpectreCorpses: stats.GetValueOrDefault(Stat.CannotUseSpectreCorpses) != 0, raisingSpectre: true) is not { } corpse)
            return false;
        var at = corpse.Walk.Position(now);
        if (!MeleeArcSight(player, here, at)) return false;
        StartCompanionSkillLocked(player, comp, raise, here, corpse.ObjectId, corpse, at, null, now, actionRate);
        return true;
    }

    static void QueueCompanionSpectreLocked(Player player, CompanionRuntime comp, PendingCompanionAttack pending, double now)
    {
        var corpse = pending.Target;
        var actor = comp.Monster;
        if (corpse.Variety is not { } body || RaisedSpectreVariety(body) is not { Supported: true } variety
            || NativeMonsterSkillStats(SkillsFor(player), 982, actor.Level) is not { } native) return;
        var stats = CompanionSkillStats(comp, 982, native);
        double duration = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.SpectresHaveBaseDurationMs),
            actor.Effects.Stats.GetValueOrDefault, stats.GetValueOrDefault);
        if (duration <= 0 || comp.SpectreSpawning
            || CompanionProjectileSessionLocked(player, now) is not { } session) return;
        var at = corpse.Walk.Position(now);
        var spot = player.Layout.Near(at);
        var area = player.Area;
        bool Current() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0 && !comp.Closed
            && ReferenceEquals(player.Area, area) && player.Companion?.EntityId == comp.EntityId && !actor.Dead
            && SummonCorpse(player, at, pending.TargetId,
                cannotUseSpectreCorpses: stats.GetValueOrDefault(Stat.CannotUseSpectreCorpses) != 0, raisingSpectre: true) == corpse;

        comp.SpectreSpawning = true;
        session.Enqueue(async () =>
        {
            try
            {
                if (!Current()) return;
                byte level = (byte)Math.Clamp(stats.GetValueOrDefault(Stat.RaisedSpectreLevel, actor.Level), 1, 100);
                uint spawned = await SpawnMonster(player, variety, level, MonsterRarity.Normal, spot.X, spot.Y,
                    friendly: true, instanceOwned: true, unrisen: false, ownedCurrent: Current,
                    extraMods: CompanionMinionLuminaryMods(player, comp, includeDamage: true),
                    ownedBaseData: id => [(MonsterObject.OwnerKey, 0, comp.EntityId), (MonsterObject.SelfKey, 1, id)],
                    owned: (id, spectre) =>
                    {
                        ApplyCompanionMinionLuminaryMore(player, comp, spectre);
                        spectre.SummonerId = comp.EntityId;
                        spectre.Aggro = spectre.AlliedFighter = spectre.NoRewards = true;
                        spectre.ExpiresAt = AreaTime(player) + duration;
                        comp.Spectres[id] = spectre;
                        corpse.CorpseConsumed = true;
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(corpse.ObjectId), "Mercenary raises spectre",
                            WorldId: corpse.ObjectId, RemovesObject: true));
                    });
                if (spawned != 0) await PublishMinionOutcomes(player);
            }
            finally { comp.SpectreSpawning = false; }
        });
    }

    static MonsterSkillUse BattlemagesCryBuff(Player player, CompanionRuntime comp, IReadOnlyDictionary<uint, int> own,
        (int X, int Y) at, MonsterSkillUse use, double now)
    {
        const string effect = "BattlemagesCry";
        var actor = comp.Monster.Effects.Stats;
        int Get(uint key) => ActorScale.Add(key, actor.GetValueOrDefault(key), own.GetValueOrDefault(key));
        if (Get(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0 || Get(Stat.KeystoneCallToArms) != 0
            || WarcryBuffRow(effect) is not ushort row) return use;
        int radius = SkillArea.Radius(45, Get, spell: false);
        int power = WarcryPowerAt(player, at, radius, now, effect, actor, 0, own: own);
        double strength = Math.Max(0, 1 + (Get(Stat.WarcryBuffEffectPlusPct) + (double)Get(Stat.SkillBuffEffectPlusPct)
            + Get(Stat.BattlemagesCryBuffEffectPlusPct)) / 100d);
        if (WarcryBuffStats(effect, power, strength, own.GetValueOrDefault) is not { } values || values[0].Value <= 0) return use;
        double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            actor.GetValueOrDefault, own.GetValueOrDefault);
        return use with { BuffRow = row, Stats = values.ToDictionary(v => v.Key, v => v.Value),
            Seconds = seconds > 0 ? seconds : use.Seconds };
    }
}
