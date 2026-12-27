using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    public sealed record RageTransfer(string Character, DateTime At, RageState.Carried State);
    public static readonly ConcurrentDictionary<uint, RageTransfer> CarriedRage = new();

    public static int RageStat(IReadOnlyDictionary<uint, int> stats, uint name) =>
        name is var key ? stats.GetValueOrDefault(key) : 0;

    // Called after raw character/utility inputs and before attack damage/panel calculations. Derived values are
    // authoritative: setting current_rage cannot create resources or bypass gain prevention.
    public static void WithRage(Player player, StatMap stats)
    {
        if (!CurrentGameWork) return;
        if (player.RageRetired || player.PlayerLife == 0) return;
        var inputs = RageStats.Inputs(player, name => RageStat(stats, name));
        // Stat projections must not advance Rage past an unprocessed projectile contact.
        var value = player.Rage.Read(ProjectileWorldTime(player), inputs);
        if (player.Rage.NextChangeAt() is double next) StatsChangeAt(next, () => ProjectileWorldTime(player));
        RageStats.ExpandItems(stats, value.Effective);
        if (value.Effective >= 4 && RageStat(stats, Stat.ChanceToDealDoubleDamagePctPer4Rage) is int doubleChance and not 0)
            stats[Stat.ChanceToDealDoubleDamagePct] = ActorScale.Saturate(
                RageStat(stats, Stat.ChanceToDealDoubleDamagePct) + (long)doubleChance * (value.Effective / 4));
        // Painshed counts complete groups of current Rage. Its displayed cap is 30% despite the older stat name.
        if (value.Current >= 5 && RageStat(stats, Stat.DamageTakenPlusPctFinalPer5RageFromPainshedCappedAt50PctLess) is int perFive and not 0)
            stats[RageStats.PainshedTakenFinal] = (int)Math.Clamp((long)perFive * (value.Current / 5), -30, int.MaxValue);
        if (value.Effective > 0)
        {
            int stun = RageStat(stats, Stat.StunThresholdPlusPctPerRage);
            if (stun != 0)
                stats[Stat.StunThresholdPlusPct] = ActorScale.Saturate(
                    (long)RageStat(stats, Stat.StunThresholdPlusPct) + (long)stun * value.Effective);
            if (inputs.Maximum > 0 && value.Effective >= inputs.Maximum
                && RageStat(stats, Stat.MaximumTotalLifeRecoveryPerSecondFromLeechPlusPctWhileAtMaxRage) is int maxRageLeech and not 0)
                stats[Stat.MaximumLifeLeechRatePlusPct] = ActorScale.Saturate(
                    (long)RageStat(stats, Stat.MaximumLifeLeechRatePlusPct) + maxRageLeech);
        }
        int speedPerRage = RageStat(stats, Stat.AttackSpeedPlusPctPerRage);
        long rageAttackSpeed = (long)speedPerRage * value.Effective;
        if (speedPerRage != 0)
            stats[Stat.AttackSpeedPlusPctFromRage] = ActorScale.Saturate(rageAttackSpeed);
        int movePer5Rage = RageStat(stats, Stat.MovementSpeedPlusPctPer5Rage);
        if (movePer5Rage != 0)
            stats[Stat.MovementSpeedPlusPctFromRage] = ActorScale.Saturate((long)(value.Effective / 5) * movePer5Rage);
        bool grantsCastSpeed = rageAttackSpeed != 0 && RageStat(stats, Stat.RageGrantsCastSpeedInstead) != 0;
        if (grantsCastSpeed)
            stats[Stat.CastSpeedPlusPct] = ActorScale.Saturate(
                (long)RageStat(stats, Stat.CastSpeedPlusPct) + rageAttackSpeed);
        long increased = (grantsCastSpeed ? 0L : rageAttackSpeed)
            + CorpsePactSpeed(player, stats, AreaTime(player))
            + LabBootEnchantMechanics.AttackSpeedOnKill(player, stats, AreaTime(player));
        if (RageStat(stats, Stat.AttackSpeedPlusPctPerMinionUpTo80Pct) is int perMinion and > 0)
            increased += Math.Min(80L, (long)perMinion * stats.GetValueOrDefault(Stat.NumberOfActiveMinions));
        if (increased != 0)
        {
            var pools = player.Pools;
            stats[Stat.MainHandAttackSpeedPlusPct] = ActorScale.Saturate(
                (long)RageStat(stats, Stat.MainHandAttackSpeedPlusPct)
                + pools.AttackSpeedWithIncrease(increased) - pools.AttackSpeedPct);
        }
        bool grantsSpellDamage = RageStat(stats, Stat.RageGrantsSpellDamageInstead) != 0
            || RageStat(stats, Stat.RageGrantsSpellDamageInsteadAt50PctValue) != 0;
        foreach (var (key, amount) in RageStats.Display(value, inputs))
            stats[key] = grantsSpellDamage && key == Stat.AttackDamagePlusPctFinalFromRage ? 0 : amount;
    }

    // Only accepted contacts call these, in the same Monsters critical section as life mutation, before any await.
    public static bool RageOnHitLocked(Player player, bool attack, bool melee, bool critical,
        IReadOnlyDictionary<uint, int>? own = null, Random? random = null, IReadOnlyDictionary<uint, int>? playerStats = null)
        => RageOnHitWithWeaponLocked(player, attack, melee, critical, null, own, random, playerStats);

    static bool RageOnHitWithWeaponLocked(Player player, bool attack, bool melee, bool critical, string? weaponClass,
        IReadOnlyDictionary<uint, int>? own = null, Random? random = null, IReadOnlyDictionary<uint, int>? playerStats = null,
        string? secondWeaponClass = null, SpawnedMonster? target = null, bool retaliation = false, string? skillEffect = null)
    {
        if (player.Character.Name is null || player.Closed || player.LeavingArea || player.RageRetired
            || player.Paused || player.PlayerLife == 0) return false;
        playerStats ??= CharacterPlayerStats(player);
        int Get(uint name) => (int)Math.Clamp((long)RageStat(playerStats, name)
            + (own is null ? 0 : RageStat(own, name)), int.MinValue, int.MaxValue);
        var inputs = RageStats.Inputs(player, Get);
        if (retaliation && target is { Hostile: true, Invulnerable: false }
            && Get(Stat.RetaliationSkillsGainXRagePerEnemyHit) is > 0 and var retaliationRage)
        {
            // Retaliation adds to the same on-hit grant and uses its existing cooldown.
            inputs = inputs with { GainOnHit = ActorScale.Saturate((long)inputs.GainOnHit + retaliationRage) };
        }
        if (attack)
        {
            string? primary = WeaponTypeDamage.FamilyOf(weaponClass);
            string? secondary = WeaponTypeDamage.FamilyOf(secondWeaponClass);
            bool axe = primary == "axe" || secondary == "axe";
            if (axe || primary == "sword" || secondary == "sword")
            {
                long weaponRage = Get(Stat.GainXRageOnHitWithAxesSwords);
                if (axe) weaponRage += Get(Stat.GainXRageOnHitWithAxes);
                inputs = inputs with { GainOnAttackHit = ActorScale.Saturate(inputs.GainOnAttackHit + weaponRage) };
            }
        }
        if (attack && target is not null && TrarthusAttachmentRage(player, target) is > 0 and var trarthusRage)
            inputs = inputs with { GainOnAttackHit = ActorScale.Saturate((long)inputs.GainOnAttackHit + trarthusRage) };
        if (attack && critical && Get(Stat.KaomsPrimacyGainRageOnAttackCritCooldownMs) > 0)
            inputs = inputs with { GainOnAttackCritical = ActorScale.Saturate((long)inputs.GainOnAttackCritical + 1) };
        // Both legacy enchant tiers now describe one Rage if Chain Hook hits. Use the shared hit cooldown.
        if (attack && (IsBaseChainHook(skillEffect) || IsAnglingChainHook(skillEffect) || IsTrarthusChainHook(skillEffect))
            && Get(Stat.ChainStrikeGainRageOnHitPctChance) > 0)
            inputs = inputs with { GainOnAttackHit = ActorScale.Saturate((long)inputs.GainOnAttackHit + 1) };
        if (attack && Get(Stat.GloveImplicitGainRageOnAttackHitCooldownMs) > 0)
            inputs = inputs with { GainOnAttackHit = ActorScale.Saturate((long)inputs.GainOnAttackHit + 1) };
        double now = ProjectileWorldTime(player);
        return player.Rage.Hit(now, inputs, attack, melee, critical, (random ?? AreaRng(player)).Next(100),
            soulGainPrevention: Get(Stat.HasSoulGainPrevention) != 0);
    }

    internal static void RageOnMarkedStunLocked(Player player, int rage, double now)
    {
        if (player.RageRetired || player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return;
        var stats = CharacterPlayerStats(player);
        int Get(uint name) => RageStat(stats, name);
        player.Rage.Gain(rage, ProjectileWorldTime(player), RageStats.Inputs(player, Get), Get(Stat.HasSoulGainPrevention) != 0);
    }

    public static void RageWhenHitLocked(Player player)
    {
        if (player.RageRetired || player.Closed || player.LeavingArea || player.Paused) return;
        // The lethal hit retires combat here, before PlayerDiedAtEpoch: the orb's stage icon must be queued for removal
        // first, or RetireOwnedCombat drops the runtime and the icon keeps the charges the player died with.
        if (player.PlayerLife == 0)
        {
            player.Rage.Clear();
            player.Rampage.Clear();
            ClearCycloneStages(player);
            ClearReaveStages(player);
            RetireBladeFlurry(player, player.ChannelGeneration);
            WinterOrbRetire(player);
            SnipeRetire(player);
            MirageWarriorsRetire(player);
            player.RetireOwnedCombat();
            return;
        }
        if (player.Character.Name is null) return;
        var stats = CharacterPlayerStats(player);
        var inputs = RageStats.Inputs(player, name => RageStat(stats, name));
        double now = ProjectileWorldTime(player);
        int before = player.Rage.Read(now, inputs).Effective;
        player.Rage.EnemyHit(now, inputs, AreaRng(player).Next(100), soulGainPrevention: RageStat(stats, Stat.HasSoulGainPrevention) != 0);
        if (RageStat(stats, Stat.ArmourPlusPctPerRage) != 0 && player.Rage.Read(now, inputs).Effective != before)
            player.Pools = PoolsFor(player, player.Pools.Level);
    }

    /// <summary>Kaom's Spirit: 1 Rage for every X life regenerated, whatever regenerates it. The gloves' "Life Recovery from Regeneration
    /// is not applied" does not lower it; regeneration that is blocked or goes to Energy Shield gives none.</summary>
    static void RageFromLifeRegenerationLocked(Player player, Func<uint, int> get, double life)
    {
        int divisor = get(Stat.Regenerate1RagePerXLifeRegeneration);
        if (divisor <= 0 || !double.IsFinite(life) || life <= 0 || player.RageRetired || player.Closed
            || player.LeavingArea || player.Paused || player.PlayerLife == 0 || InTown(player)
            || PanelStats.LifeRegenerationBlocked(get) || PanelStats.ZealotsOath(get)) return;
        player.Rage.Regenerate(life / divisor, ProjectileWorldTime(player), RageStats.Inputs(player, get));
    }

    static void AdvanceRageLifeLossLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (player.RageRetired || !player.Rage.HasActiveDrain
            && stats.GetValueOrDefault(Stat.LifeLossPctPerMinutePerRageWhileNotLosingRage) <= 0) return;
        uint loss = player.Rage.TakeActiveDrain(ProjectileWorldTime(player), RageStats.Inputs(player, stats.GetValueOrDefault),
            player.PlayerMaxLife);
        if (loss == 0) return;
        player.PlayerLife = VaalImmortalCallLife(player, player.PlayerLife - Math.Min(player.PlayerLife, loss), now);
        if (player.PlayerLife > 0) return;
        player.Rage.Clear();
        player.InvalidateIncomingHits();
        RecordHardcoreDeath(player);
    }

    public static void ClearRageOnDeath(Player player)
    {
        player.Rage.Clear();
    }

    // Successful Auth transfer moves count, loss fraction, activity age and shared interval exactly once. Loading time
    // is frozen by policy. The old connection is retired even when empty; it cannot mint a second carried balance.
    public static void CarryRage(Player player, uint ticket)
    {
        if (player.RageRetired || player.Closed) return;
        var stats = CharacterPlayerStats(player);
        if (player.PlayerLife == 0) player.Rage.Clear();
        var state = player.Rage.Carry(AreaTime(player), RageStats.Inputs(player, name => RageStat(stats, name)));
        player.Retire();
        foreach (var (old, entry) in CarriedRage)
            if (DateTime.UtcNow - entry.At > TimeSpan.FromMinutes(5)) CarriedRage.TryRemove(old, out _);
        CarriedRage.TryAdd(ticket, new(CharacterName(player), DateTime.UtcNow, state));
    }

    public static void RestoreRage(Player player)
    {
        if (player.Closed || player.RageRetired || !CarriedRage.TryGetValue(player.Ticket, out var entry)
            || entry.Character != CharacterName(player)) return;
        if (!CarriedRage.TryRemove(new KeyValuePair<uint, RageTransfer>(player.Ticket, entry))) return;
        if (DateTime.UtcNow - entry.At <= TimeSpan.FromMinutes(5) && player.PlayerLife > 0)
            player.Rage.Restore(entry.State, AreaTime(player));
    }

    static bool RagePresented(Player player, RageState.Value value) => player.SentRage == value
        && (value.Current == 0 || player.Area.Buffs.Get(player.Id, 1060, player.Id)?.Stacks == value.Current);

    // Executed inside the connection's send gate so a queued refresh cannot resurrect a dead/retired balance or buff.
    public static byte[]? RagePresentation(Player player, RagePrepared? prepared = null)
    {
        if (!CurrentGameWork) return null;
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        // Reconcile before all Rage reads/snapshots, even when the Rage value itself has not changed.
        var bytes = WithOwnAuraChanges(player, () => RageSnapshot(player, prepared));
        return bytes.Length == 0 ? null : bytes;
    }

    // Called only by RagePresentation under the send gate and state lock; no send or reconciliation recursion.
    public static byte[] RageSnapshot(Player player, RagePrepared? prepared = null)
    {
        if (!CurrentGameWork) return [];
        var stats = CharacterPlayerStats(player);
        var inputs = RageStats.Inputs(player, name => RageStat(stats, name));
        var value = player.Rage.Read(ProjectileWorldTime(player), inputs);
        bool prevention = RageStat(stats, Stat.HasSoulGainPrevention) != 0;
        // "when you reach Maximum Rage while a Unique Enemy is in your Presence" (Loyalty Tattoo of Akoya).
        if (value.Maximum > 0 && value.Current >= value.Maximum
            && (player.SentRage is not { } sent || sent.Maximum == 0 || sent.Current < sent.Maximum))
            LoyaltyMaxRageLocked(player, stats);
        if (RagePresented(player, value) && player.SentVaalPrevention == prevention) return [];
        bool speedChanged = RageStat(stats, Stat.MovementSpeedPlusPctPer5Rage) != 0
            && (player.SentRage?.Effective ?? 0) / 5 != value.Effective / 5;
        bool armourChanged = RageStat(stats, Stat.ArmourPlusPctPerRage) != 0
            && (player.SentRage?.Effective ?? 0) != value.Effective;
        if (speedChanged || armourChanged)
        {
            // Update pools so both incoming-hit armour and panel stats follow the new Rage; update predictive walk speed too.
            player.Pools = PoolsFor(player, player.Pools.Level);
            if (speedChanged) player.ApplyMovementSpeedAt(AreaTime(player));
            stats = CharacterPlayerStats(player);
        }
        var bytes = new List<byte>();
        player.RageBuff = (ushort)(value.Current > 0 ? 1 : 0);
        if (value.Current > 0) player.Area.Buffs.SetForPlayer(player, new(1060, player.Id, Stacks: (ushort)Math.Min(ushort.MaxValue, value.Current)));
        else player.Area.Buffs.ClearForPlayer(player, 1060, player.Id);
        bytes.AddRange(PlayerStatsOffFrames(player));
        // A provider can revoke a grant without changing its registration. Validate the grants of the
        // prepared list itself. A newer build at the gate may already have replaced its cache entry.
        var skills = prepared is { } p && p.Value == value && p.Inputs?.Matches(player, stats) == true
            && PlayerSkillsStates.TryGetValue(player, out var state) && ReferenceEquals(player.PlayerSkillsCache, state.Container)
            && ReferenceEquals(p.Skills, state.Container.Current) && ExtraSkillsMatch(player, state.ExtraSkills)
            ? p.Skills : PlayerSkills(player);
        bytes.AddRange(PlayerSkillsIfChanged(player, skills));
        player.SentRage = value;
        player.SentVaalPrevention = prevention;
        if (ServerTrace.Combat)
            ServerLog.EnqueueDiagnostic($"[gateway] {CharacterName(player)} Rage {value.Current}/{value.Maximum}, "
                + $"effective {value.Effective}, policy v{RageState.PolicyVersion} "
                + $"(t={AreaTime(player):0.000})");
        return [.. bytes];
    }

    /// <summary>A Rage value and the skill list built for it ahead of the send gate.</summary>
    public sealed record RagePrepared(RageState.Value Value, IReadOnlyList<GrantedSkill> Skills,
        SkillSnapshotInputs? Inputs = null);

    // A Rage value alone cannot identify a skill list: gems, equipment, conditional stats, pools, art and client mode also matter.
    // A match reads life as the states a build reads (LifeStatus: none, low, full), not the amount (Life, which keeps
    // its place in the constructor compiled mods call): the skill records read the current life only through those
    // (low life: a life cost or crit modifier, Blood Price; none: Cast on Death), and their threshold stats are in
    // Stats. Petrified Blood's own threshold is read when a use pays, not by the records. A degeneration, regeneration
    // or leech tick that moves the amount within a state keeps the list (2026-12-05: a Blood Rage Slayer built all its
    // skills again on every tick, 18 ms and 9.9 MB a build in PerfBench skills).
    public readonly record struct LifeState(bool None, bool Low, bool Full)
    {
        public static LifeState Of(Player player, IReadOnlyDictionary<uint, int> stats) => new(player.PlayerLife == 0,
            CriticalOnLowLife(player.PlayerLife, player.PlayerMaxLife, stats),
            CountsAsFullLife(player.PlayerLife, player.PlayerMaxLife, stats));
    }

    public sealed record SkillSnapshotInputs(Dictionary<uint, int> Stats,
        InventoryItem[] Equipment, Dictionary<string, CharacterSaves.SavedCosmetic> Cosmetics,
        CharacterStats.Pools Pools, uint Life, bool LockstepClient)
    {
        public LifeState LifeStatus { get; init; }
        public string Stance { get; init; } = StanceCatalog.BloodSelection;
        public bool RecoveryWaivesManaCost { get; init; }
        public long ItemExtraModsRevision { get; init; }
        public long SkillHooksRevision { get; init; }
        public long FxOverlayRevision { get; init; }
        public long ChargeEffectsRevision { get; init; }
        public int SeismicSlamArea { get; init; }
        public (double More, ushort Skill) LyciaPanel { get; init; }
        public int BowArrows { get; init; }
        public ushort[] Passives { get; init; } = [];
        public ushort[] Ascendancy { get; init; } = [];
        public ushort[] Descendancy { get; init; } = [];
        public ushort[] ClusterPassives { get; init; } = [];
        public object? AscendancySelection { get; init; }
        public byte DescendancyRow { get; init; }
        public int TattooRevision { get; init; }
        public HashSet<uint>? Inactive { get; init; }
        public long RequirementExemptionsRevision { get; init; }
        public long GrantedPassivesRevision { get; init; }
        public int QuantityRevision { get; init; }
        public int WorldRevision { get; init; }
        public long CatalogRevision { get; init; }
        public int EffectRulesRevision { get; init; }
        internal SkillDynamicSnapshot Dynamic { get; init; } = SkillDynamicSnapshot.Empty;

        public static SkillSnapshotInputs Capture(Player player, IReadOnlyDictionary<uint, int> stats)
        {
            var character = player.Character;
            var name = CharacterName(player);
            var inactive = InactiveItems.GetValueOrDefault(name);
            return new(new Dictionary<uint, int>(stats), [.. ItemsOf(player).EquipmentSnapshot().Select(e => e.Item)],
                new(CharacterSaves.SkillCosmetics(name)), player.Pools, player.PlayerLife, player.Connection.LockstepClient)
            {
                LifeStatus = LifeState.Of(player, stats), Stance = player.Stance, RecoveryWaivesManaCost = RecoveryFlaskWaivesManaCost(player),
                ItemExtraModsRevision = GameEvents.ItemExtraMods.Revision,
                SkillHooksRevision = GameHooks.SkillHooksRevision, FxOverlayRevision = GameData.OverlayRevision,
                ChargeEffectsRevision = ChargeEffects.TableRevision, SeismicSlamArea = Game.SeismicSlamArea(player),
                LyciaPanel = LyciaPanelState(player), BowArrows = NextBowArrows(player, stats),
                Passives = [.. character.Passives], Ascendancy = [.. character.MainAscendancy.Allocated],
                Descendancy = SortedNodes(character.DescendancyNodes), ClusterPassives = SortedNodes(character.ClusterPassives),
                AscendancySelection = character.MainAscendancy.Selection, DescendancyRow = character.DescendancyRow,
                TattooRevision = character.TattooRevision,
                Inactive = inactive is { Count: > 0 } ? new HashSet<uint>(inactive) : null,
                RequirementExemptionsRevision = GameEvents.RequirementExemptions.Revision,
                GrantedPassivesRevision = GameEvents.GrantedPassives.Revision,
                QuantityRevision = Quantities.Version, WorldRevision = GameData.Current.Revision,
                CatalogRevision = ItemsFor(player).Revision, EffectRulesRevision = EffectRules.Revision,
            };
        }

        static ushort[] SortedNodes(HashSet<ushort> nodes)
        {
            var result = nodes.ToArray();
            Array.Sort(result);
            return result;
        }

        static bool SameNodes(ushort[] snapshot, IReadOnlyList<ushort> current)
        {
            if (snapshot.Length != current.Count) return false;
            for (int i = 0; i < snapshot.Length; i++)
                if (snapshot[i] != current[i]) return false;
            return true;
        }

        static bool SameNodeSet(ushort[] sorted, HashSet<ushort> current)
        {
            if (sorted.Length != current.Count) return false;
            foreach (ushort node in current)
                if (Array.BinarySearch(sorted, node) < 0) return false;
            return true;
        }

        public bool StatsMatch(IReadOnlyDictionary<uint, int> stats) =>
            Stats.Count == stats.Count && Stats.All(kv => stats.TryGetValue(kv.Key, out int value) && value == kv.Value);

        public bool MatchesNonStat(Player player, IReadOnlyDictionary<uint, int> stats) =>
            Pools == player.Pools && MatchesSkillInputs(player, stats);

        // Only the incremental builder replays changed stats. A prepared Rage packet above still needs an exact match.
        // ClassAttributes projects movement speed into the tracked stat map. Experience within a level isn't a skill
        // input. Keep all other fields (including level and the direct pool reads in damage calculations) conservative.
        internal bool CanUpdateSkills(Player player, IReadOnlyDictionary<uint, int> stats)
        {
            var current = player.Pools;
            if (Pools.MovementVelocityPct != current.MovementVelocityPct || Pools.Experience != current.Experience)
                current = current with { MovementVelocityPct = Pools.MovementVelocityPct, Experience = Pools.Experience };
            return Pools == current && MatchesSkillInputs(player, stats);
        }

        bool MatchesSkillInputs(Player player, IReadOnlyDictionary<uint, int> stats)
        {
            var character = player.Character;
            if (LockstepClient != player.Connection.LockstepClient || Stance != player.Stance
                || LifeStatus != LifeState.Of(player, stats) || RecoveryWaivesManaCost != RecoveryFlaskWaivesManaCost(player)
                || ItemExtraModsRevision != GameEvents.ItemExtraMods.Revision || SkillHooksRevision != GameHooks.SkillHooksRevision
                || FxOverlayRevision != GameData.OverlayRevision || ChargeEffectsRevision != ChargeEffects.TableRevision
                || SeismicSlamArea != Game.SeismicSlamArea(player)
                || LyciaPanel != LyciaPanelState(player)
                || BowArrows != NextBowArrows(player, stats)
                || RequirementExemptionsRevision != GameEvents.RequirementExemptions.Revision
                || GrantedPassivesRevision != GameEvents.GrantedPassives.Revision
                || QuantityRevision != Quantities.Version || WorldRevision != GameData.Current.Revision
                || CatalogRevision != ItemsFor(player).Revision || EffectRulesRevision != EffectRules.Revision
                || DescendancyRow != character.DescendancyRow || TattooRevision != character.TattooRevision
                || !Equals(AscendancySelection, character.MainAscendancy.Selection)
                || !SameNodes(Passives, character.Passives) || !SameNodes(Ascendancy, character.MainAscendancy.Allocated)
                || !SameNodeSet(Descendancy, character.DescendancyNodes)
                || !SameNodeSet(ClusterPassives, character.ClusterPassives)) return false;
            var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
            if (Inactive is null ? inactive is { Count: > 0 } : inactive is null || !Inactive.SetEquals(inactive)) return false;
            var equipment = ItemsOf(player).EquipmentSnapshot();
            if (equipment.Count != Equipment.Length) return false;
            for (int i = 0; i < equipment.Count; i++)
            {
                var held = equipment[i].Item;
                if (held.Id != Equipment[i].Id || !SameSkillItem(held.Item, Equipment[i].Item, ItemsFor(player))) return false;
            }
            var cosmetics = CharacterSaves.SkillCosmetics(CharacterName(player));
            return cosmetics.Count == Cosmetics.Count && Cosmetics.All(kv => cosmetics.TryGetValue(kv.Key, out var value) && value == kv.Value);
        }

        public bool Matches(Player player, IReadOnlyDictionary<uint, int> stats) =>
            StatsMatch(stats) && MatchesNonStat(player, stats) && Dynamic.Matches(player);
    }

    // Gem XP rewrites an equipped host on every kill. XP within the same gem level changes neither its requirements
    // nor its skill records. Compare every other item field, socket colour and gem field normally.
    public static bool SameSkillItem(Item a, Item b, ItemCatalog catalog)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Sockets.Count != b.Sockets.Count || a with { Sockets = b.Sockets } != b) return false;
        for (int i = 0; i < a.Sockets.Count; i++)
        {
            var left = a.Sockets[i]; var right = b.Sockets[i];
            if (left.Colour != right.Colour) return false;
            if (ReferenceEquals(left.Gem, right.Gem)) continue;
            if (left.Gem is not { } first || right.Gem is not { } second
                || first with { GemExperience = second.GemExperience } != second
                || catalog.GemLevel(first) != catalog.GemLevel(second)) return false;
        }
        return true;
    }

    // The skill list is the expensive part of a Rage change (every gem's panel damage): build it before the send gate, so
    // the gate, which every hit and echo waits on, normally holds only comparison and packet assembly. Changed inputs
    // fall back to a current build rather than publishing the prepared list under the wrong owner state.
    public static Task SendRage(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return Task.CompletedTask;
        RagePrepared? prepared = null;
        // Neither the stats nor the skill list hold the combat lock for their whole calculation; only the read does.
        var stats = CharacterPlayerStats(player);
        RageState.Value? changed = null;
        if (CurrentGameWork && !player.Closed && !player.LeavingArea && !player.RageRetired)
        {
            var value = player.Rage.Read(AreaTime(player), RageStats.Inputs(player, name => RageStat(stats, name)));
            if (!RagePresented(player, value)) changed = value;
        }
        // An unchanged value goes nowhere near the send gate: RagePresentation rebuilds the player's stats under it, and the
        // 10 checks a second held every hit, echo and move behind that work (live 2026-11-05: the input queue grew to 16 s,
        // the move echoes went out for clicks seconds old and put the player back where they had been).
        if (changed is null) return Task.CompletedTask;
        if (changed is { } next)
        {
            if (!CurrentGameWork) return Task.CompletedTask;
            var inputs = SkillSnapshotInputs.Capture(player, stats);
            var skills = PlayerSkills(player);
            if (PlayerSkillsStates.TryGetValue(player, out var skillState)
                && ReferenceEquals(player.PlayerSkillsCache, skillState.Container))
                inputs = inputs with { Dynamic = skillState.Inputs.Dynamic };
            // A change during the build cannot be cached under the earlier inputs.
            if (inputs.Matches(player, new Dictionary<uint, int>(CharacterPlayerStats(player)))) prepared = new(next, skills, inputs);
        }
        return Send(player, [], null, atGate: () => RagePresentation(player, prepared));
    }
}
