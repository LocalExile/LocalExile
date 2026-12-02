using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    /// <summary>Recent-event key recorded whenever a non-Vaal Guard buff expires or depletes (Veteran's Awareness).</summary>
    public const string GuardBuffLostEvent = "guard_buff_lost";

    static readonly RuleTable<Player, StrongBox<int>> ArsenalHitCounters = new();
    static readonly RuleTable<Player, StrongBox<double>> DiscipleKitavaNextAt = new();

    /// <summary>Whether the player has no active main-hand weapon, off-hand weapon/shield, or gloves (Hollow Palm Technique).</summary>
    public static bool IsUnencumbered(IEnumerable<(byte Slot, InventoryItem Item)> equipment, IReadOnlySet<uint> inactive)
    {
        foreach (var (slot, item) in equipment)
        {
            if (inactive.Contains(item.Id)) continue;
            if (slot is PlayerInventories.Weapon1 or PlayerInventories.Offhand1 or PlayerInventories.Gloves)
                return false;
        }
        return true;
    }

    public const int HollowPalmAttackSpeedMorePct = 40;
    public const int HollowPalmMinPhysPer10Dex = 14;
    public const int HollowPalmMaxPhysPer10Dex = 20;

    public const double DiscipleOfKitavaIntervalSeconds = 1.0;
    public const int DiscipleOfKitavaCorpseRadius = 60;
    public const int DiscipleOfKitavaRecoveryPct = 5;
    public const int DiscipleOfKitavaPenaltyMoreDamageTakenPct = 10;

    public const ushort GraspingVinesBuffRow = 981;
    public const int NaturesPatienceMaxVines = 10;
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
        public int ShownGraspingVineStacks;

        public bool WasNonVaalGuardActive;
        public double ActiveGuardUntil;
        public double LastNonVaalGuardEndedAt = double.NegativeInfinity;
        public bool ShownVeteransPenalty;

        public int LastWarcrySpeed;
        public Func<double>? AreaTimeClock;

        public bool HasAnyActiveState =>
            double.IsFinite(NextKitavaAt)
            || double.IsFinite(LastKitavaCorpseAt)
            || ShownKitavaPenalty
            || double.IsFinite(StationaryBeganAt)
            || GraspingVineStacks > 0
            || ShownGraspingVineStacks > 0
            || WasNonVaalGuardActive
            || double.IsFinite(LastNonVaalGuardEndedAt)
            || ShownVeteransPenalty
            || LastWarcrySpeed > 0;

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
            ShownGraspingVineStacks = 0;
            WasNonVaalGuardActive = false;
            ActiveGuardUntil = 0;
            LastNonVaalGuardEndedAt = double.NegativeInfinity;
            ShownVeteransPenalty = false;
            LastWarcrySpeed = 0;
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
        if (!KeystoneStates.TryGetValue(player, out var state)) return;
        if (state.ShownGraspingVineStacks > 0)
            player.Area.Buffs.Clear(player.Id, GraspingVinesBuffRow, player.Id);
        state.ResetAll();
        KeystoneStates.Remove(player);
    }

    // ---- Hollow Palm Technique ----

    public static WeaponProfile WithHollowPalm(this WeaponProfile profile, bool unencumbered) =>
        unencumbered ? profile with { DualWield = true } : profile;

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

    public static bool HasActiveGloves(IEnumerable<(byte Slot, InventoryItem Item)> equipment, IReadOnlySet<uint> inactive)
    {
        foreach (var (slot, item) in equipment)
            if (slot == PlayerInventories.Gloves && !inactive.Contains(item.Id)) return true;
        return false;
    }

    /// <summary>Hollow Palm Technique is active when the keystone is allocated and the character is Unencumbered.</summary>
    public static bool HollowPalmActive(IReadOnlyDictionary<uint, int> stats, WeaponProfile weapons, bool hasGloves = false) =>
        stats.GetValueOrDefault(Stat.KeystoneHollowPalmTechnique) != 0 && weapons.Unarmed && !weapons.Shield && !hasGloves;

    /// <summary>Hollow Palm Technique adds 14 to 20 Attack Physical Damage per 10 Dexterity while Unencumbered.</summary>
    public static (int Min, int Max) HollowPalmAddedPhysical(int dexterity)
    {
        int steps = Math.Max(0, dexterity) / 10;
        return (ActorScale.Saturate(14L * steps), ActorScale.Saturate(20L * steps));
    }

    /// <summary>Nature's Patience: gain 2 Grasping Vines each second while stationary (up to 10); broken on moving.</summary>
    public static int NaturesPatienceVines(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneNaturesPresence) == 0
            || player.Walk.Moving(now) || !double.IsFinite(player.StationarySince))
            return 0;
        double elapsed = Math.Max(0, now - player.StationarySince);
        return Math.Min(10, (int)Math.Floor(elapsed) * 2);
    }

    /// <summary>Nature's Patience: 2% chance to deal Double Damage per Grasping Vine (up to 20%).</summary>
    public static int NaturesPatienceDoubleDamagePct(Player player, double now, IReadOnlyDictionary<uint, int> stats) =>
        NaturesPatienceVines(player, now, stats) * 2;

    /// <summary>Multiplicative damage-taken factor from active Keystones (Veteran's Awareness, Disciple of Kitava, Nature's Patience).</summary>
    public static double KeystoneDamageTakenFactor(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        double factor = 1.0;
        if (stats.GetValueOrDefault(Stat.KeystoneVeteransAwareness) != 0
            && player.RecentEvents.Happened(GuardBuffLostEvent, now))
            factor *= 1.20;
        if (stats.GetValueOrDefault(Stat.KeystoneDiscipleOfKitava) != 0
            && !player.RecentEvents.Happened(StatConditions.ConsumedCorpse, now))
            factor *= 1.10;
        int vines = NaturesPatienceVines(player, now, stats);
        if (vines > 0) factor *= Math.Max(0, 1.0 - 0.01 * vines);
        return factor;
    }

    /// <summary>Disciple of Kitava: every second, consume a nearby corpse (within 60 cells) to recover 5% of Life and Mana.</summary>
    public static bool StepDiscipleOfKitavaLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneDiscipleOfKitava) == 0 || player.PlayerLife == 0) return false;
        var timer = DiscipleKitavaNextAt.GetOrCreateValue(player);
        if (timer.Value > now) return false;
        timer.Value = now + 1.0;

        var here = player.Walk.Position(now);
        SpawnedMonster? best = null;
        double bestDist = double.MaxValue;
        foreach (var m in player.Area.Monsters.Values)
        {
            if (!m.Dead || m.CorpseConsumed) continue;
            double d = Dist(here, m.Walk.Position(now));
            if (d <= 60 && d < bestDist) { bestDist = d; best = m; }
        }
        if (best is null) return false;

        best.CorpseConsumed = true;
        NoteCorpseConsumedLocked(player, best);
        player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);

        if (!LifeRecovery.NonLeechBlocked(stats.GetValueOrDefault))
        {
            uint lifeGain = (uint)Math.Max(1, Math.Round(player.PlayerMaxLife * 0.05));
            player.PlayerLife = (uint)Math.Min(player.PlayerMaxLife, (long)player.PlayerLife + lifeGain);
        }
        uint manaGain = (uint)Math.Max(1, Math.Round(player.Pools.Mana * 0.05));
        uint manaCap = (uint)Math.Max(0, UnreservedMana(player));
        if (player.PlayerMana < manaCap)
            player.PlayerMana = (uint)Math.Min(manaCap, (long)player.PlayerMana + manaGain);
        return true;
    }

    /// <summary>Arsenal of Vengeance: Damaging Retaliation Skills become usable every 6th Hit from Enemies instead of on Block.</summary>
    public static bool RecordArsenalOfVengeanceHit(Player player, IReadOnlyDictionary<uint, int>? stats, double now)
    {
        if (stats is null || stats.GetValueOrDefault(Stat.KeystoneRetaliationHits) == 0) return false;
        var box = ArsenalHitCounters.GetOrCreateValue(player);
        box.Value++;
        if (box.Value % 6 != 0) return false;
        OpenRetaliationWindows(player, blocked: true, now);
        return true;
    }

    /// <summary>Lone Messenger: 50% more Effect of Herald Buffs on you, 100% more Hit Damage, 50% more DoT, 25% more Minion Damage, disables Auras, max 1 Herald.</summary>
    public static bool LoneMessengerBlocksToggle(IReadOnlyDictionary<uint, int> stats, IEnumerable<AuraCatalog.Aura> activeAuras,
        string effectId, bool isAuraSkill)
    {
        if (stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) == 0) return false;
        bool isHerald = IsHeraldAura(effectId);
        if (!isHerald && isAuraSkill) return true;
        if (isHerald && activeAuras.Any(a => a.IsHerald)) return true;
        return false;
    }

    public static int LoneMessengerHeraldEffectPct(IReadOnlyDictionary<uint, int> stats, int baseHeraldEffectPct) =>
        stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0
            ? ActorScale.Saturate((long)Math.Round((100.0 + baseHeraldEffectPct) * 1.5) - 100)
            : baseHeraldEffectPct;

    public static double LoneMessengerHeraldHitFactor(IReadOnlyDictionary<uint, int> stats, bool isHerald) =>
        isHerald && stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0 ? 2.0 : 1.0;

    public static double LoneMessengerHeraldDotFactor(IReadOnlyDictionary<uint, int> stats, bool isHerald) =>
        isHerald && stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0 ? 1.5 : 1.0;

    public static double LoneMessengerHeraldMinionFactor(IReadOnlyDictionary<uint, int> stats, bool isHerald) =>
        isHerald && stats.GetValueOrDefault(Stat.KeystoneHeraldOfDoom) != 0 ? 1.25 : 1.0;

    /// <summary>Gloomfang: projectiles that have chained gain #% of non-chaos damage as extra chaos damage.</summary>
    public static DamagePacket WithGloomfangChainedChaos(DamagePacket packet, int percent)
    {
        if (percent <= 0) return packet;
        double nonChaosMin = 0, nonChaosMax = 0;
        foreach (var c in packet.Components)
        {
            if (c.Type == DamageType.Chaos) continue;
            nonChaosMin += c.Range.Min;
            nonChaosMax += c.Range.Max;
        }
        if (nonChaosMax <= 0) return packet;
        double factor = percent / 100.0;
        return packet.Add(DamagePacket.Of(DamageType.Chaos, nonChaosMin * factor, nonChaosMax * factor));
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
            foreach (var (key, value) in ClusterJewelStats.For(
                player, ItemsOf(player).Items(PlayerInventories.PassiveJewels), ItemsFor(player).Mods, Stats))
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

    static bool TryGetActiveNonVaalGuard(Player player, double now, out double guardUntil)
    {
        guardUntil = 0;
        if (!TriggeredGuards.TryGetValue(player, out var guard) || !TriggeredGuardCurrent(player, guard))
            return false;
        if (guard.Effect == VaalMoltenShellEffect || guard.Until <= now) return false;
        guardUntil = guard.Until;
        return true;
    }

    static bool UpdateGuardTracking(Player player, KeystoneState state, double now,
        out bool guardActive, out bool recentlyExpired, out double activeUntil, out double penaltyUntil)
    {
        guardActive = TryGetActiveNonVaalGuard(player, now, out activeUntil);
        if (guardActive)
        {
            state.WasNonVaalGuardActive = true;
            state.ActiveGuardUntil = activeUntil;
        }
        else if (state.WasNonVaalGuardActive)
        {
            double endedAt = state.ActiveGuardUntil > 0 && now >= state.ActiveGuardUntil ? state.ActiveGuardUntil : now;
            state.LastNonVaalGuardEndedAt = endedAt;
            state.WasNonVaalGuardActive = false;
            state.ActiveGuardUntil = 0;
        }
        recentlyExpired = double.IsFinite(state.LastNonVaalGuardEndedAt)
            && now >= state.LastNonVaalGuardEndedAt
            && now - state.LastNonVaalGuardEndedAt <= RecentEvents.WindowSeconds;
        penaltyUntil = recentlyExpired ? state.LastNonVaalGuardEndedAt + RecentEvents.WindowSeconds : double.PositiveInfinity;
        return guardActive || recentlyExpired;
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

        int vineStacks = natures ? UpdateNaturesPatienceStacks(player, state, now) : 0;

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
            merged[Stat.ChanceToDealDoubleDamagePct] = ActorScale.Saturate(
                (long)merged.GetValueOrDefault(Stat.ChanceToDealDoubleDamagePct)
                + (long)vineStacks * NaturesPatienceDoubleDamagePctPerVine);
            merged[NaturesPatienceDamageTakenFinalStat] = -vineStacks * NaturesPatienceLessDamageTakenPctPerVine;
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
            state.ActiveGuardUntil = 0;
            state.LastNonVaalGuardEndedAt = double.NegativeInfinity;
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

        if (poolsDirty)
            player.Pools = PoolsFor(player, player.Pools.Level);
        if (statsDirty)
            MarkPlayerStats(player, PlayerStatStep.Sources);
        if (speedDirty)
            player.ApplyMovementSpeedAt(now);
        if (!state.HasAnyActiveState && !hasKitava && !hasNatures && !hasVeterans && !warcryActive)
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
