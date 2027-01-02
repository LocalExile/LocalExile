using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const int HollowPalmAttackSpeedMorePct = 40;
    public const int HollowPalmMinPhysPer10Dex = 14;
    public const int HollowPalmMaxPhysPer10Dex = 20;

    public const double DiscipleOfKitavaIntervalSeconds = 1.0;
    public const int DiscipleOfKitavaCorpseRadius = 60;
    public const int DiscipleOfKitavaRecoveryPct = 5;
    public const int DiscipleOfKitavaPenaltyMoreDamageTakenPct = 10;

    public const ushort GraspingVinesBuffRow = 2033;
    public const int NaturesPatienceMaxVines = 10;
    /// <summary>Client ReminderText 177: up to 10 Vines can grasp you, shared by Nature's Patience and monster hits.</summary>
    public const int GraspingVinesMaxOnPlayer = 10;
    public const int NaturesPatienceVinesPerSecond = 2;
    public const int NaturesPatienceDoubleDamagePctPerVine = 2;
    public const int NaturesPatienceLessDamageTakenPctPerVine = 1;
    public const int NaturesPatienceLessMovementSpeedPctPerVine = 8;

    public const int VeteransAwarenessEleResPct = 10;
    public const int VeteransAwarenessMaxEleResPct = 10;
    public const int VeteransAwarenessPhysDrPct = 20;
    public const int VeteransAwarenessPenaltyMoreDamageTakenPct = 20;

    public const int GuardianWarcryAllyRadius = 60;

    public static readonly uint DiscipleOfKitavaDamageTakenFinalStat = Stat.Of("server_disciple_of_kitava_damage_taken_+%_final");
    public static readonly uint NaturesPatienceDamageTakenFinalStat = Stat.Of("server_natures_patience_damage_taken_+%_final");
    public static readonly uint VeteransAwarenessDamageTakenFinalStat = Stat.Of("server_veterans_awareness_damage_taken_+%_final");

    static int _keystoneMechanicsInstalled;
    static readonly RuleTable<Player, KeystoneState> KeystoneStates = new();
    static readonly RuleTable<InstanceState, GuardianWarcryTracker> GuardianWarcryInstances = new();

    sealed class GuardianWarcryTracker
    {
        readonly object gate = new();
        readonly HashSet<uint> members = [];
        public uint[] Bearers = [];

        public void SetBearer(uint playerId, bool hasStat)
        {
            lock (gate)
            {
                bool changed = hasStat ? members.Add(playerId) : members.Remove(playerId);
                if (changed) Volatile.Write(ref Bearers, [.. members]);
            }
        }
    }

    static uint[] GuardianWarcryBearers(InstanceState instance) =>
        GuardianWarcryInstances.TryGetValue(instance, out var tracker) ? Volatile.Read(ref tracker.Bearers) : [];

    static void TrackGuardianWarcryBearer(Player player, bool hasStat)
    {
        if (player.Instance is not { } instance) return;
        if (hasStat)
            GuardianWarcryInstances.GetOrCreateValue(instance).SetBearer(player.Id, true);
        else if (GuardianWarcryInstances.TryGetValue(instance, out var tracker))
            tracker.SetBearer(player.Id, false);
    }

    /// <summary>Hollow Palm Technique: adds 14 to 20 Attack Physical Damage to Melee Skills per 10 Dexterity while
    /// Unencumbered. Single source of truth shared between derived stats and supported attack damage.</summary>
    public static DamageRange HollowPalmAddedPhysical(Func<uint, int> get, bool melee, bool armed)
    {
        if (!melee || armed) return default;
        int min = get(Stat.HollowPalmTechniqueMeleeSkillAttackMinimumAddedPhysicalDamage);
        int max = get(Stat.HollowPalmTechniqueMeleeSkillAttackMaximumAddedPhysicalDamage);
        if (min > 0 || max > 0) return new(Math.Max(0, min), Math.Max(0, max));
        if (get(Stat.KeystoneHollowPalmTechnique) == 0 || get(Stat.UnarmedCountsAsDualWielding) == 0) return default;
        var damage = HollowPalmDamageForDexterity(get(Stat.Dexterity));
        return new(damage.Min, damage.Max);
    }

    static (int Min, int Max) HollowPalmDamageForDexterity(int dexterity)
    {
        long groups = Math.Max(0, dexterity) / 10;
        return (ActorScale.Saturate(groups * HollowPalmMinPhysPer10Dex), ActorScale.Saturate(groups * HollowPalmMaxPhysPer10Dex));
    }

    sealed class KeystoneState
    {
        public double NextKitavaAt = double.NegativeInfinity;
        public double LastKitavaCorpseAt = double.NegativeInfinity;
        public double KitavaLifeCarry;
        public double KitavaManaCarry;
        public bool ShownKitavaPenalty;

        public double StationaryBeganAt = double.NegativeInfinity;
        public double LastWalkArrivesAt = double.NaN;
        public int GraspingVineStacks;
        /// <summary>Vines added by monster hits (Nightmare map "Grasping"); share the one buff row with Nature's Patience.</summary>
        public int HitVineStacks;
        public double HitVineTravel;
        public int ShownGraspingVineStacks;

        public bool WasNonVaalGuardActive;
        public bool ShownVeteransPenalty;

        public int LastWarcrySpeed;
        public (int Damage, bool Onslaught) Radiant, EmittedRadiant;
        public Func<double>? AreaTimeClock;

        public bool HasAnyActiveState =>
            double.IsFinite(NextKitavaAt)
            || double.IsFinite(LastKitavaCorpseAt)
            || ShownKitavaPenalty
            || double.IsFinite(StationaryBeganAt)
            || GraspingVineStacks > 0
            || HitVineStacks > 0
            || ShownGraspingVineStacks > 0
            || WasNonVaalGuardActive
            || ShownVeteransPenalty
            || LastWarcrySpeed > 0 || Radiant != default;

        public void ResetAll()
        {
            NextKitavaAt = double.NegativeInfinity;
            LastKitavaCorpseAt = double.NegativeInfinity;
            KitavaLifeCarry = 0;
            KitavaManaCarry = 0;
            ShownKitavaPenalty = false;
            StationaryBeganAt = double.NegativeInfinity;
            LastWalkArrivesAt = double.NaN;
            GraspingVineStacks = 0;
            HitVineStacks = 0;
            HitVineTravel = 0;
            ShownGraspingVineStacks = 0;
            WasNonVaalGuardActive = false;
            ShownVeteransPenalty = false;
            LastWarcrySpeed = 0;
            Radiant = EmittedRadiant = default;
        }
    }

    sealed class KeystoneMechanicsRegistration(IDisposable[] handles) : IDisposable
    {
        int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            for (int i = 0; i < handles.Length; i++) handles[i].Dispose();
            Interlocked.Exchange(ref _keystoneMechanicsInstalled, 0);
        }
    }

    sealed class NoopKeystoneDisposable : IDisposable
    {
        public static readonly NoopKeystoneDisposable Instance = new();
        public void Dispose() { }
    }

    /// <summary>Registers the Round 2 keystone and ascendancy stat/tick handlers and final damage-taken multipliers.
    /// Idempotent and safe to call from both <c>GameModule.Load</c> and unit tests.</summary>
    public static IDisposable InstallKeystoneMechanics()
    {
        if (Interlocked.Exchange(ref _keystoneMechanicsInstalled, 1) != 0)
            return NoopKeystoneDisposable.Instance;
        const string owner = "Game";
        IDisposable[] handles =
        [
            IncomingResourceDefences.HandOverFinalTaken([
                DiscipleOfKitavaDamageTakenFinalStat,
                NaturesPatienceDamageTakenFinalStat,
                VeteransAwarenessDamageTakenFinalStat,
            ]),
            GameEvents.PlayerStatSources.Add(owner, WithKeystoneMechanicStats),
            GameEvents.DerivedStats.Add(owner, WithKeystoneDerivedStats),
            GameEvents.AreaTick.Add(owner, GameEvents.Always(TickKeystoneMechanics)),
            GameEvents.PlayerLeaving.Add(owner, (player, _) =>
            {
                ForgetKeystoneMechanics(player);
                return Task.CompletedTask;
            }),
        ];
        return new KeystoneMechanicsRegistration(handles);
    }

    static void ForgetKeystoneMechanics(Player player)
    {
        TrackGuardianWarcryBearer(player, false);
        TrackRadiantBearer(player, null);
        if (!KeystoneStates.TryGetValue(player, out var state)) return;
        if (state.ShownGraspingVineStacks > 0)
            player.Area.Buffs.Clear(player.Id, GraspingVinesBuffRow, player.Id);
        state.ResetAll();
        KeystoneStates.Remove(player);
    }

    // ---- Hollow Palm Technique ----

    public static WeaponProfile WithHollowPalm(this WeaponProfile profile, bool unencumbered) =>
        profile.Unarmed && unencumbered ? profile with { DualWield = true } : profile;

    /// <summary>True when <paramref name="equipment"/> has no active Weapon1, Offhand1, or Gloves.</summary>
    public static bool IsUnencumberedSlots(
        IReadOnlyList<(byte Row, InventoryItem Item)> equipment, Func<uint, bool> isInactive)
    {
        for (int i = 0; i < equipment.Count; i++)
        {
            var (row, item) = equipment[i];
            if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1 or PlayerInventories.Gloves
                && !isInactive(item.Id)) return false;
        }
        return true;
    }

    /// <summary>True when <paramref name="player"/> has no active Weapon1, Offhand1, or Gloves equipped.</summary>
    public static bool IsUnencumberedSlots(Player player)
    {
        var equipment = ItemsOf(player).EquipmentSnapshot();
        for (int i = 0; i < equipment.Count; i++)
        {
            var (row, item) = equipment[i];
            if (row is PlayerInventories.Weapon1 or PlayerInventories.Offhand1 or PlayerInventories.Gloves
                && !IsInactive(player, item.Id)) return false;
        }
        return true;
    }

    /// <summary>True when <paramref name="player"/> has Hollow Palm Technique active and is Unencumbered.</summary>
    public static bool IsHollowPalmUnencumbered(Player player) =>
        HasHollowPalmKeystoneFast(player) && IsUnencumberedSlots(player);

    static bool HasHollowPalmKeystoneFast(Player player)
    {
        if (player.StatSourcesCache?.Sources is { } cached)
            return cached.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0;
        return HasTreeOrClusterStat(player, Stat.KeystoneHollowPalmTechnique);
    }

    static bool HasTreeOrClusterStat(Player player, uint statId)
    {
        var tree = PassivesFor(player);
        var passives = player.Character.Passives;
        for (int i = 0; i < passives.Count; i++)
            if (NodeHasStat(tree, passives[i], statId)) return true;
        foreach (ushort node in AnointPassives.GrantedFor(player))
            if (NodeHasStat(tree, node, statId)) return true;
        if (player.Character.ClusterPassives.Count > 0)
        {
            var jewels = ItemsOf(player).Items(PlayerInventories.PassiveJewels);
            foreach (var (key, value) in ClusterJewelStats.For(
                player, jewels, ItemsFor(player).Mods, Stats))
                if (key == statId && value != 0) return true;
        }
        return false;
    }

    static bool NodeHasStat(PassiveTree tree, ushort nodeId, uint statId)
    {
        if (tree.Find(nodeId) is not { } node) return false;
        foreach (var (key, value) in node.Stats)
            if (key == statId && value != 0) return true;
        return false;
    }

    // ---- Spellslinger cooldown duration / recovery rate ----

    /// <summary>Returns the <c>spellslinger_cooldown_duration_+% </c> recovery bonus for <paramref name="supported"/>
    /// when it is supported by Spellslinger; otherwise 0.</summary>
    public static long SpellslingerCooldownSpeedBonus(SupportedGem supported, IReadOnlyDictionary<uint, int> playerStats) =>
        FindSpellslingerSupport(supported) is null ? 0
            : (long)playerStats.GetValueOrDefault(Stat.SpellslingerCooldownDurationPlusPct)
              + supported.Stats.GetValueOrDefault(Stat.SpellslingerCooldownDurationPlusPct);

    // ---- Life recovery from regeneration suppression ----

    /// <summary>True when life recovery from regeneration must not be applied to Life (Zealot's Oath or
    /// <c>life_recovery_from_regeneration_is_not_applied</c>), while leaving panel totals and regen-derived effects intact.</summary>
    public static bool IsLifeRegenRecoverySuppressed(Func<uint, int> get) =>
        PanelStats.ZealotsOath(get) || get(Stat.LifeRecoveryFromRegenerationIsNotApplied) != 0;

    // ---- Nearby enemy physical-to-fire conversion (Kaom's Binding / Born under Fire) ----

    /// <summary>Applies <c>local_nearby_enemies_base_physical_damage_%_to_convert_to_fire</c> for enemies within 60 cells,
    /// adding only the share not already accounted for by passive enemy buff auras so nodes with both stat and buff template
    /// are never double-counted.</summary>
    public static void ApplyNearbyEnemyPhysicalToFire(Dictionary<uint, int> conversionStats,
        (int X, int Y) monsterAt, (int X, int Y) playerAt, Func<uint, int>? stat, int alreadyAppliedFromPassiveBuffs)
    {
        if (stat is null || Dist(monsterAt, playerAt) > DiscipleOfKitavaCorpseRadius) return;
        int totalPct = stat(Stat.LocalNearbyEnemiesBasePhysicalDamagePctToConvertToFire);
        int extra = totalPct - Math.Max(0, alreadyAppliedFromPassiveBuffs);
        if (extra <= 0) return;
        uint key = Stat.BasePhysicalDamagePctToConvertToFire;
        conversionStats[key] = ActorScale.Saturate((long)conversionStats.GetValueOrDefault(key) + extra);
    }

    // ---- Guardian Warcry speed aura (self, peer players, minions/allies) ----

    static int GuardianWarcrySpeedForPlayer(Player player, IReadOnlyDictionary<uint, int> selfSources, double now,
        out double nextExpiry)
    {
        nextExpiry = double.PositiveInfinity;
        int best = 0;
        if (player.PlayerLife <= 0) return 0;
        int ownPct = selfSources.GetValueOrDefault(Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct);
        if (ownPct > 0 && player.RecentEvents.Happened(StatConditions.UsedWarcry, now))
        {
            best = ownPct;
            if (player.RecentEvents.LastWindow(StatConditions.UsedWarcry) is { } ownWin && ownWin.Until > now)
                nextExpiry = Math.Min(nextExpiry, ownWin.Until);
        }
        if (player.Instance is { } instance && GuardianWarcryBearers(instance) is { Length: > 0 } bearers)
        {
            var here = player.Walk.Position(now);
            foreach (uint id in bearers)
            {
                if (id == player.Id || instance.Player(id) is not { PlayerLife: > 0 } peer) continue;
                if (Dist(here, peer.Walk.Position(now)) > GuardianWarcryAllyRadius) continue;
                int peerPct = peer.StatSourcesCache?.Sources.GetValueOrDefault(
                    Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct) ?? 0;
                if (peerPct <= 0 || !peer.RecentEvents.Happened(StatConditions.UsedWarcry, now)) continue;
                if (peerPct > best) best = peerPct;
                if (peer.RecentEvents.LastWindow(StatConditions.UsedWarcry) is { } peerWin && peerWin.Until > now)
                    nextExpiry = Math.Min(nextExpiry, peerWin.Until);
            }
        }
        return best;
    }

    /// <summary>Adds <c>guardian_warcry_grant_attack_cast_and_movement_speed_to_you_and_nearby_allies_+% </c> bonuses
    /// for a nearby ally (minion or mercenary) at <paramref name="at"/>.</summary>
    public static void AddAllyGuardianWarcrySpeed(Player player, (int X, int Y) at, double now,
        Dictionary<uint, int> values)
    {
        if (player.PlayerLife == 0 || InTown(player)) return;
        int best = 0;
        void Consider(Player source)
        {
            if (source.Closed || source.LeavingArea || source.PlayerLife == 0) return;
            if (Dist(at, source.Walk.Position(now)) > GuardianWarcryAllyRadius) return;
            var srcStats = source.StatSourcesCache?.Sources ?? StatSourceValues(source);
            int pct = srcStats?.GetValueOrDefault(Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct) ?? 0;
            if (pct > best && source.RecentEvents.Happened(StatConditions.UsedWarcry, now))
                best = pct;
        }
        Consider(player);
        if (player.Instance is { } instance)
            foreach (uint id in GuardianWarcryBearers(instance))
                if (id != player.Id && instance.Player(id) is { } peer) Consider(peer);
        if (best <= 0) return;
        values[Stat.AttackSpeedPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.AttackSpeedPlusPct) + best);
        values[Stat.BaseCastSpeedPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + best);
        values[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate((long)values.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + best);
    }

    // ---- Disciple of Kitava / Nature's Patience / Veteran's Awareness state transitions ----

    static bool HasRecentCorpse(Player player, KeystoneState state, double now, out double expiry)
    {
        expiry = double.PositiveInfinity;
        bool recent = false;
        if (player.RecentEvents.Happened(StatConditions.ConsumedCorpse, now))
        {
            recent = true;
            if (player.RecentEvents.LastWindow(StatConditions.ConsumedCorpse) is { } win && win.Until > now)
                expiry = win.Until;
        }
        if (double.IsFinite(state.LastKitavaCorpseAt) && now >= state.LastKitavaCorpseAt
            && now - state.LastKitavaCorpseAt <= RecentEvents.WindowSeconds)
        {
            recent = true;
            double localExpiry = state.LastKitavaCorpseAt + RecentEvents.WindowSeconds;
            if (double.IsFinite(expiry)) expiry = Math.Max(expiry, localExpiry);
            else expiry = localExpiry;
        }
        return recent;
    }

    static void UpdateGuardTracking(Player player, KeystoneState state, double now,
        out bool guardActive, out bool recentlyExpired, out double activeUntil, out double penaltyUntil)
    {
        activeUntil = 0;
        double endedAt = double.NegativeInfinity;
        if (TriggeredGuards.TryGetValue(player, out var guard) && TriggeredGuardCurrent(player, guard))
        {
            endedAt = guard.VeteranGuardLostAt;
            if (guard.Effect != VaalMoltenShellEffect)
            {
                if (guard.Until > now) activeUntil = guard.Until;
                else if (guard.Until > 0) endedAt = guard.Until;
            }
        }
        guardActive = state.WasNonVaalGuardActive = activeUntil > now;
        double expiry = endedAt + RecentEvents.WindowSeconds;
        recentlyExpired = now >= endedAt && now <= expiry;
        penaltyUntil = recentlyExpired ? expiry : double.PositiveInfinity;
    }

    /// <summary>Adds <paramref name="count"/> Grasping Vines from a monster hit (cap 10 including Nature's Patience's).
    /// Hit vines break gradually by observed travel, one per <c>GraspingVineBreakSeconds</c> of movement (estimated;
    /// the client text only says "Broken by moving"). Nature's Patience's damage bonuses count only its own stacks by
    /// choice: the client stats are per grasping_vine_count, to confirm live.</summary>
    public static void AddHitGraspingVinesLocked(Player player, int count, double now)
    {
        if (count <= 0 || player.PlayerLife == 0) return;
        var state = KeystoneStates.GetOrCreateValue(player);
        if (HitVinesAfterMovement(player, state, now) == 0)
            state.HitVineTravel = player.Walk.ObserveTravel(now).Moving;
        state.HitVineStacks = Math.Min(GraspingVinesMaxOnPlayer, state.HitVineStacks + count);
    }

    static int HitVinesAfterMovement(Player player, KeystoneState state, double now)
    {
        if (state.HitVineStacks == 0) return 0;
        if (player.PlayerLife == 0)
        {
            state.HitVineStacks = 0;
            return 0;
        }
        double moved = Math.Max(0, player.Walk.ObserveTravel(now).Moving - state.HitVineTravel);
        int broken = (int)Math.Min(state.HitVineStacks, moved / GraspingVineBreakSeconds);
        state.HitVineStacks -= broken;
        state.HitVineTravel += broken * GraspingVineBreakSeconds;
        return state.HitVineStacks;
    }

    static int UpdateNaturesPatienceStacks(Player player, KeystoneState state, double now)
    {
        bool moving = player.PlayerLife == 0 || player.Walk.Moving(now);
        double arrivesAt = player.Walk.ArrivesAt;
        bool movedSinceLast = !double.IsNaN(state.LastWalkArrivesAt) && arrivesAt != state.LastWalkArrivesAt;
        if (moving || movedSinceLast)
        {
            state.GraspingVineStacks = 0;
            state.StationaryBeganAt = moving ? double.NegativeInfinity
                : double.IsFinite(arrivesAt) && arrivesAt <= now ? arrivesAt : now;
            state.LastWalkArrivesAt = arrivesAt;
            if (moving) return 0;
        }
        if (!double.IsFinite(state.StationaryBeganAt))
        {
            state.StationaryBeganAt = double.IsFinite(arrivesAt) && arrivesAt <= now ? arrivesAt : now;
            state.LastWalkArrivesAt = arrivesAt;
        }
        double elapsed = Math.Max(0, now - state.StationaryBeganAt);
        int stacks = Math.Clamp((int)Math.Floor(elapsed) * NaturesPatienceVinesPerSecond, 0, NaturesPatienceMaxVines);
        state.GraspingVineStacks = stacks;
        return stacks;
    }

    // ---- GameEvents.PlayerStatSources & GameEvents.DerivedStats ----

    /// <summary><c>GameEvents.PlayerStatSources</c>: applies Hollow Palm Technique, Disciple of Kitava, Nature's Patience,
    /// Veteran's Awareness, and Guardian Warcry speed bonuses with zero allocation when none apply.</summary>
    public static Dictionary<uint, int> WithKeystoneMechanicStats(Player player, Dictionary<uint, int> sources) =>
        WithKeystoneMechanicStats(player, sources, AreaTime(player));

    /// <summary>Deterministic time-parameterized overload of <see cref="WithKeystoneMechanicStats(Player, Dictionary{uint, int})"/>.</summary>
    public static Dictionary<uint, int> WithKeystoneMechanicStats(Player player, Dictionary<uint, int> sources, double now)
    {
        bool hollowPalm = sources.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0 && IsUnencumberedSlots(player);
        bool kitava = sources.GetValueOrDefault(Stat.KeystoneDiscipleOfKitava) != 0;
        bool natures = sources.GetValueOrDefault(Stat.KeystoneNaturesPresence) != 0;
        bool veterans = sources.GetValueOrDefault(Stat.KeystoneVeteransAwareness) != 0;
        TrackRadiantBearer(player, sources);
        TrackGuardianWarcryBearer(player,
            sources.GetValueOrDefault(Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct) > 0);
        int warcrySpeed = GuardianWarcrySpeedForPlayer(player, sources, now, out double warcryExpiry);

        bool hasState = KeystoneStates.TryGetValue(player, out var existingState);
        if (!hollowPalm && !kitava && !natures && !veterans && warcrySpeed <= 0 && !hasState)
            return sources;

        var state = existingState ?? KeystoneStates.GetOrCreateValue(player);
        var clock = state.AreaTimeClock ??= () => AreaTime(player);
        bool kitavaPenalty = false;
        double kitavaExpiry = double.PositiveInfinity;
        if (kitava)
        {
            kitavaPenalty = !HasRecentCorpse(player, state, now, out kitavaExpiry);
            if (!kitavaPenalty && double.IsFinite(kitavaExpiry))
                StatsChangeAt(kitavaExpiry + 1e-6, clock);
        }

        int natureStacks = natures ? UpdateNaturesPatienceStacks(player, state, now) : 0;
        int vineStacks = Math.Min(GraspingVinesMaxOnPlayer, natureStacks + HitVinesAfterMovement(player, state, now));

        bool guardActive = false, guardPenalty = false;
        double guardActiveUntil = 0, guardPenaltyUntil = double.PositiveInfinity;
        if (veterans)
        {
            UpdateGuardTracking(player, state, now, out guardActive, out guardPenalty, out guardActiveUntil, out guardPenaltyUntil);
            if (guardActive && guardActiveUntil > now)
                StatsChangeAt(guardActiveUntil + 1e-6, clock);
            if (guardPenalty && double.IsFinite(guardPenaltyUntil))
                StatsChangeAt(guardPenaltyUntil + 1e-6, clock);
        }

        if (warcrySpeed > 0 && double.IsFinite(warcryExpiry))
            StatsChangeAt(warcryExpiry + 1e-6, clock);

        if (!hollowPalm && !kitavaPenalty && vineStacks <= 0 && !guardActive && !guardPenalty && warcrySpeed <= 0)
            return sources;

        var merged = new Dictionary<uint, int>(sources);
        if (hollowPalm)
        {
            merged[Stat.UnarmedCountsAsDualWielding] = 1;
            merged[Stat.HollowPalmTechniqueMeleeSkillAttackSpeedPlusPctFinalFromKeystone] = HollowPalmAttackSpeedMorePct;
        }
        if (kitavaPenalty)
            merged[DiscipleOfKitavaDamageTakenFinalStat] = DiscipleOfKitavaPenaltyMoreDamageTakenPct;
        if (vineStacks > 0)
        {
            merged[Stat.GraspingVineCount] = vineStacks;
            if (natureStacks > 0)
            {
                merged[Stat.ChanceToDealDoubleDamagePct] = ActorScale.Saturate(
                    (long)merged.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct)
                    + (long)natureStacks * NaturesPatienceDoubleDamagePctPerVine);
                merged[NaturesPatienceDamageTakenFinalStat] = -natureStacks * NaturesPatienceLessDamageTakenPctPerVine;
            }
            merged[Stat.GraspingVinesMovementSpeedPlusPctFinal] = -vineStacks * NaturesPatienceLessMovementSpeedPctPerVine;
            merged[Stat.YourTravelSkillsAreDisabled] = 1;
        }
        if (guardActive)
        {
            merged[Stat.BaseResistAllElementsPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.BaseResistAllElementsPct) + VeteransAwarenessEleResPct);
            merged[Stat.AdditionalMaximumAllElementalResistancesPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.AdditionalMaximumAllElementalResistancesPct) + VeteransAwarenessMaxEleResPct);
            merged[Stat.BaseAdditionalPhysicalDamageReductionPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.BaseAdditionalPhysicalDamageReductionPct) + VeteransAwarenessPhysDrPct);
        }
        if (guardPenalty)
            merged[VeteransAwarenessDamageTakenFinalStat] = VeteransAwarenessPenaltyMoreDamageTakenPct;
        if (warcrySpeed > 0)
        {
            merged[Stat.AttackSpeedPlusPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.AttackSpeedPlusPct) + warcrySpeed);
            merged[Stat.BaseCastSpeedPlusPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.BaseCastSpeedPlusPct) + warcrySpeed);
            merged[Stat.BaseMovementVelocityPlusPct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) + warcrySpeed);
        }
        return merged;
    }

    /// <summary><c>GameEvents.DerivedStats</c>: writes Hollow Palm's Dexterity-scaled added physical damage stats
    /// after <c>ClassAttributes</c> has finalized <c>Stat.Dexterity</c>.</summary>
    public static void WithKeystoneDerivedStats(Player player, StatMap stats)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) == 0 || !IsUnencumberedSlots(player))
            return;
        var damage = HollowPalmDamageForDexterity(stats.GetValueOrDefault(Stat.Dexterity));
        if (damage.Min == 0) return;
        stats[Stat.HollowPalmTechniqueMeleeSkillAttackMinimumAddedPhysicalDamage] = damage.Min;
        stats[Stat.HollowPalmTechniqueMeleeSkillAttackMaximumAddedPhysicalDamage] = damage.Max;
    }

    // ---- AreaTick ----

    internal static bool NeedsKeystoneTick(Player player)
    {
        if (KeystoneStates.TryGetValue(player, out var state) && state.HasAnyActiveState) return true;
        if (RadiantBearers(player).Length != 0) return true;
        var cached = player.StatSourcesCache?.Sources;
        if (cached is not null)
        {
            if (cached.GetValueOrDefault(Stat.KeystoneDiscipleOfKitava) != 0
                || cached.GetValueOrDefault(Stat.KeystoneNaturesPresence) != 0
                || cached.GetValueOrDefault(Stat.KeystoneVeteransAwareness) != 0
                || cached.GetValueOrDefault(Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct) != 0
                    && player.RecentEvents.Happened(StatConditions.UsedWarcry, AreaTime(player)))
                return true;
        }
        else if (HasTreeOrClusterStat(player, Stat.KeystoneDiscipleOfKitava)
            || HasTreeOrClusterStat(player, Stat.KeystoneNaturesPresence)
            || HasTreeOrClusterStat(player, Stat.KeystoneVeteransAwareness)
            || HasTreeOrClusterStat(player, Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct)
                && player.RecentEvents.Happened(StatConditions.UsedWarcry, AreaTime(player)))
        {
            return true;
        }
        if (player.Instance is { } instance && GuardianWarcryBearers(instance) is { Length: > 0 } bearers)
        {
            double now = AreaTime(player);
            foreach (uint id in bearers)
                if (id != player.Id && instance.Player(id) is { PlayerLife: > 0 } peer
                    && peer.RecentEvents.Happened(StatConditions.UsedWarcry, now)
                    && Dist(player.Walk.Position(now), peer.Walk.Position(now)) <= GuardianWarcryAllyRadius)
                    return true;
        }
        return false;
    }

    internal static Task TickKeystoneMechanics(Player player, double dt)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !NeedsKeystoneTick(player))
            return Task.CompletedTask;
        return TickActiveKeystones(player);
    }

    static Task TickActiveKeystones(Player player) =>
        Send(player, [], null, atGate: () =>
        {
            if (CurrentGameWork && !player.Closed && !player.LeavingArea)
                StepKeystoneMechanicsLocked(player, AreaTime(player));
            return null;
        });

    /// <summary>Advances Disciple of Kitava corpse consumption, Nature's Patience Grasping Vines, Veteran's Awareness
    /// guard-expiry window, and Guardian Warcry speed transitions at <paramref name="now"/>.</summary>
    public static void StepKeystoneMechanicsLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea || !NeedsKeystoneTick(player)) return;
        var state = KeystoneStates.GetOrCreateValue(player);
        var cached = player.StatSourcesCache?.Sources;
        if (cached is not null)
            TrackGuardianWarcryBearer(player,
                cached.GetValueOrDefault(Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct) > 0);
        bool hasKitava = cached is not null
            ? cached.GetValueOrDefault(Stat.KeystoneDiscipleOfKitava) != 0
            : HasTreeOrClusterStat(player, Stat.KeystoneDiscipleOfKitava);
        bool hasNatures = cached is not null
            ? cached.GetValueOrDefault(Stat.KeystoneNaturesPresence) != 0
            : HasTreeOrClusterStat(player, Stat.KeystoneNaturesPresence);
        bool hasVeterans = cached is not null
            ? cached.GetValueOrDefault(Stat.KeystoneVeteransAwareness) != 0
            : HasTreeOrClusterStat(player, Stat.KeystoneVeteransAwareness);

        bool statsDirty = false;
        bool poolsDirty = false;
        bool speedDirty = false;

        // 1. Disciple of Kitava: consume 1 nearby corpse every 1s in combat area for 5% max life & mana.
        if (hasKitava && player.PlayerLife > 0 && !InTown(player) && !player.Paused)
        {
            if (!double.IsFinite(state.NextKitavaAt))
                state.NextKitavaAt = now + DiscipleOfKitavaIntervalSeconds;
            if (now >= state.NextKitavaAt)
            {
                long intervals = (long)Math.Floor((now - state.NextKitavaAt) / DiscipleOfKitavaIntervalSeconds) + 1;
                state.NextKitavaAt += intervals * DiscipleOfKitavaIntervalSeconds;
                if (TryConsumeDiscipleCorpseLocked(player, state, now))
                    statsDirty = true;
            }
        }
        else if (!hasKitava || player.PlayerLife == 0 || InTown(player))
        {
            state.NextKitavaAt = double.NegativeInfinity;
        }
        bool kitavaPenalty = hasKitava && !HasRecentCorpse(player, state, now, out _);
        if (kitavaPenalty != state.ShownKitavaPenalty)
        {
            state.ShownKitavaPenalty = kitavaPenalty;
            statsDirty = true;
        }

        // 2. Nature's Patience: gain 2 Grasping Vines per second while stationary (max 10); moving clears stacks.
        int vines = hasNatures ? UpdateNaturesPatienceStacks(player, state, now) : 0;
        vines = Math.Min(GraspingVinesMaxOnPlayer, vines + HitVinesAfterMovement(player, state, now));
        if (!hasNatures)
        {
            state.GraspingVineStacks = 0;
            state.StationaryBeganAt = double.NegativeInfinity;
        }
        if (vines != state.ShownGraspingVineStacks)
        {
            state.ShownGraspingVineStacks = vines;
            if (vines > 0)
                player.Area.Buffs.Set(player.Id, new(GraspingVinesBuffRow, player.Id, Stacks: (ushort)vines,
                    Values: [unchecked((uint)(-vines * NaturesPatienceLessMovementSpeedPctPerVine)), 0u, 0u, 1u]));
            else
                player.Area.Buffs.Clear(player.Id, GraspingVinesBuffRow, player.Id);
            statsDirty = true;
            poolsDirty = true;
            speedDirty = true;
        }

        // 3. Veteran's Awareness: non-Vaal guard buffs & 4s post-expiry penalty.
        if (hasVeterans)
        {
            bool wasActive = state.WasNonVaalGuardActive;
            UpdateGuardTracking(player, state, now, out bool guardActive, out bool guardPenalty, out _, out _);
            if (wasActive != guardActive || guardPenalty != state.ShownVeteransPenalty)
            {
                state.ShownVeteransPenalty = guardPenalty;
                statsDirty = true;
                poolsDirty = true;
            }
        }
        else
        {
            if (state.ShownVeteransPenalty)
            {
                state.ShownVeteransPenalty = false;
                statsDirty = true;
            }
            state.WasNonVaalGuardActive = false;
        }

        // 4. Guardian Warcry speed transition (self or nearby peer warcry start/expiry).
        int warcrySpeed = cached is not null
            ? GuardianWarcrySpeedForPlayer(player, cached, now, out _)
            : (HasTreeOrClusterStat(player, Stat.GuardianWarcryGrantAttackCastAndMovementSpeedToYouAndNearbyAlliesPlusPct)
                && player.RecentEvents.Happened(StatConditions.UsedWarcry, now) ? 1 : 0);
        bool warcryActive = warcrySpeed > 0;
        if (warcrySpeed != state.LastWarcrySpeed)
        {
            state.LastWarcrySpeed = warcrySpeed;
            statsDirty = true;
            poolsDirty = true;
            speedDirty = true;
        }

        state.EmittedRadiant = RadiantEmission(player, cached, now);
        var radiant = player.PlayerLife > 0 ? RadiantEffects(player, player.Walk.Position(now), now) : default;
        if (state.Radiant != radiant)
        {
            state.Radiant = radiant;
            statsDirty = poolsDirty = speedDirty = true;
        }

        if (poolsDirty)
            player.Pools = PoolsFor(player, player.Pools.Level);
        if (statsDirty)
            MarkPlayerStats(player, PlayerStatStep.Sources);
        if (speedDirty)
            player.ApplyMovementSpeedAt(now);
        if (!state.HasAnyActiveState && !hasKitava && !hasNatures && !hasVeterans && !warcryActive && RadiantBearers(player).Length == 0)
            KeystoneStates.Remove(player);
    }

    static bool TryConsumeDiscipleCorpseLocked(Player player, KeystoneState state, double now)
    {
        if (player.Area.Monsters.Count == 0) return false;
        var here = player.Walk.Position(now);
        uint bestId = 0;
        SpawnedMonster? bestCorpse = null;
        double bestDist = double.PositiveInfinity;
        foreach (var (id, corpse) in player.Area.SyncDeadMonsters())
        {
            if (!corpse.Hostile || !IsCorpse(corpse) || corpse.Ailments.Shattered || IsSpectreCorpse(corpse)) continue;
            if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), corpse)) continue;
            double d = Dist(corpse.Walk.Position(now), here);
            if (d <= DiscipleOfKitavaCorpseRadius && (d < bestDist || d == bestDist && id < bestId))
            {
                bestId = id;
                bestCorpse = corpse;
                bestDist = d;
            }
        }
        if (bestCorpse is null) return false;

        if (player.ProjectileRuntime is { Active: true } session)
            session.ConsumeSpellCorpse(bestId, bestCorpse, now);
        else
        {
            bestCorpse.CorpseConsumed = true;
            NoteCorpseConsumedLocked(player, bestCorpse);
            player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
            player.Area.Monsters.Remove(bestId);
        }
        state.LastKitavaCorpseAt = now;

        var recoveryStats = player.StatSourcesCache?.Sources ?? StatSourceValues(player);
        if (!LifeRecovery.NonLeechBlocked(recoveryStats.GetValueOrDefault) && player.PlayerLife > 0)
        {
            var leech = LeechOf(player);
            uint lifeBefore = player.PlayerLife;
            uint maxLife = player.Pools.Life > 0 ? player.Pools.Life : player.PlayerMaxLife;
            player.PlayerLife = PetrifiedBlood.RecoverLife(player, lifeBefore,
                maxLife * (DiscipleOfKitavaRecoveryPct / 100.0), ref state.KitavaLifeCarry, minimum: 1);
            if (player.PlayerLife != lifeBefore)
            {
                leech.InstantLifeChanged = true;
                player.Frames.Area?.Life.Changed(player);
            }
        }
        uint maxMana = player.Pools.Mana;
        if (maxMana > 0)
        {
            uint manaBefore = player.PlayerMana;
            uint manaCap = player.Pools.Mana > 0 ? (uint)Math.Max(0, UnreservedMana(player)) : maxMana;
            player.PlayerMana = RecoveryPool.Advance(manaBefore, manaCap,
                maxMana * (DiscipleOfKitavaRecoveryPct / 100.0), ref state.KitavaManaCarry);
            if (player.PlayerMana != manaBefore)
            {
                LeechOf(player).InstantManaChanged = true;
                player.Frames.Area?.Life.Changed(player);
            }
        }
        return true;
    }
}
