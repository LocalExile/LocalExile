using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string PrimalAegisEffect = "PrimalAegis";

    // BuffDefinitions rows verified in data/client.db (3.29.3c/d):
    // [1702] aegis_primal_buff (Name='Primal Aegis', ShowCount=1, Visual=1470, StatsKeys=['has_aegis_shield_type'])
    // [1703] aegis_primal_depleted (Name='Primal Aegis', ShowCount=1, Visual=1470)
    // [1704] aegis_primal_persist_value (invisible, CancelOnDeath=0)
    public const ushort PrimalAegisBuffRow = 1702;
    public const ushort PrimalAegisDepletedBuffRow = 1703;
    public const ushort PrimalAegisPersistBuffRow = 1704;

    public sealed class PrimalAegisState
    {
        public ushort SourceNode;
        public int Effect;
        public int Level;
        public int Maximum;
        public int Current;
        public int Variation;
        public double RechargeDelay;
        public double RestoresAt = double.PositiveInfinity;

        // Fast-path cache keyed on passive counts/hash + cluster count + hardmode flag + equipment snapshot (no item-mod sums).
        public int PassivesCount = -1;
        public int AscendancyCount = -1;
        public int ClusterCount = -1;
        public int NodeHash;
        public bool HardMode;
        public bool HasGrant;
        public IReadOnlyList<(byte Row, InventoryItem Item)>? EquipmentSnapshot;
        public long ItemChanges = -1;
        public IReadOnlySet<uint>? Inactive;

        // Last presented buff state so Tick only touches Buffs when something changes.
        public bool PresentedExists;
        public bool PresentedDepleted;
        public int PresentedCurrent = -1;
        public double PresentedRestoresAt = double.NaN;

        public bool Exists => HasGrant && Maximum > 0;
        public bool Depleted => Exists && Current == 0;
        public bool Active => Exists && Current > 0;

        public void Install(ushort node, int effect, int level, int maximum, double rechargeDelay, int variation)
        {
            bool changedSource = SourceNode != node || Effect != effect || Level != level;
            int prevMax = Maximum;
            SourceNode = node;
            Effect = effect;
            Level = level;
            Maximum = Math.Max(0, maximum);
            Variation = variation;
            RechargeDelay = Math.Max(0, rechargeDelay);
            HasGrant = Maximum > 0;
            if (changedSource || prevMax == 0)
            {
                Current = Maximum;
                RestoresAt = double.PositiveInfinity;
            }
            else if (Current > Maximum)
            {
                Current = Maximum;
            }
            else if (Current == prevMax && double.IsPositiveInfinity(RestoresAt))
            {
                // Full shield tracks newly allocated notables immediately.
                Current = Maximum;
            }
        }

        public bool Advance(double now)
        {
            if (!Exists || double.IsPositiveInfinity(RestoresAt) || now < RestoresAt) return false;
            Current = Maximum;
            RestoresAt = double.PositiveInfinity;
            return true;
        }

        /// <summary>
        /// Absorbs incoming elemental hit damage before Guard/Ward/ES/Mana/Life. A hit that spends Aegis starts its
        /// recharge delay. Once depleted, incoming damage cannot delay the recharge.
        /// </summary>
        public int Absorb(int elementalDamage, double now)
        {
            Advance(now);
            if (!Active || elementalDamage <= 0) return Math.Max(0, elementalDamage);
            int absorbed = Math.Min(Current, elementalDamage);
            Current -= absorbed;
            RestoresAt = now + RechargeDelay;
            return elementalDamage - absorbed;
        }

        public void Clear()
        {
            SourceNode = 0;
            Effect = 0;
            Level = 0;
            Maximum = 0;
            Current = 0;
            Variation = 0;
            RechargeDelay = 0;
            RestoresAt = double.PositiveInfinity;
            HasGrant = false;
        }
    }

    static readonly RuleTable<Player, PrimalAegisState> PrimalAegisStates = new();

    static int PassiveNodesHash(IReadOnlyList<ushort> passives, IReadOnlyList<ushort> ascendancy)
    {
        int hash = 17;
        for (int i = 0; i < passives.Count; i++) hash = unchecked(hash * 31 + passives[i]);
        for (int i = 0; i < ascendancy.Count; i++) hash = unchecked(hash * 31 + ascendancy[i]);
        return hash;
    }

    /// <summary>
    /// Counts allocated Notable passive skills (main tree + ascendancy + allocated cluster jewel notables,
    /// deduplicated) for Bastion of Elements' <c>aegis_unique_shield_max_value_per_allocated_notable</c> (75 each).
    /// </summary>
    public static int AllocatedNotableCount(Player player)
    {
        var tree = PassivesFor(player);
        var seen = new HashSet<ushort>();
        int count = 0;
        foreach (ushort node in player.Character.Passives)
            if (seen.Add(node) && tree.Find(node) is { IsNotable: true }) count++;
        foreach (ushort node in player.Character.MainAscendancy.Allocated)
            if (seen.Add(node) && tree.Find(node) is { IsNotable: true }) count++;
        foreach (ushort node in player.Character.DescendancyNodes)
            if (seen.Add(node) && tree.Find(node) is { IsNotable: true }) count++;
        if (player.Character.ClusterPassives.Count > 0)
        {
            foreach (var item in ItemsOf(player).Items(PlayerInventories.PassiveJewels))
            {
                if (Passives.IsAtlasJewelSlot(item.X)) continue;
                if (ClusterJewelLayout.For(item.X, item.Item) is not { } layout) continue;
                foreach (ushort id in player.Character.ClusterPassives)
                {
                    if (id < layout.Base || id >= layout.Base + layout.Total) continue;
                    if (layout.ByOffset.GetValueOrDefault(id - layout.Base) == ClusterJewelLayout.Kind.Notable)
                        count++;
                }
            }
        }
        foreach (ushort node in AnointPassives.GrantedFor(player))
            if (seen.Add(node) && tree.Find(node) is { IsNotable: true }) count++;
        foreach (ushort node in JewelAllocatedNodes(player))
            if (seen.Add(node) && tree.Find(node) is { IsNotable: true }) count++;
        if (ForbiddenPassives.GrantedFor(player) is ushort fg && seen.Add(fg) && tree.Find(fg) is { IsNotable: true })
            count++;
        return count;
    }

    static int PrimalAegisNodesHash(Player player)
    {
        int hash = PassiveNodesHash(player.Character.Passives, player.Character.MainAscendancy.Allocated);
        foreach (ushort node in player.Character.DescendancyNodes) hash = unchecked(hash * 31 + node);
        if (player.Character.ClusterPassives.Count > 0)
            foreach (ushort node in player.Character.ClusterPassives) hash = unchecked(hash * 31 + node);
        foreach (ushort node in JewelAllocatedNodes(player)) hash = unchecked(hash * 31 + node);
        if (ForbiddenPassives.GrantedFor(player) is ushort fg) hash = unchecked(hash * 31 + fg);
        return hash;
    }

    static bool HasPrimalAegisTickWork(Player player)
    {
        var state = PrimalAegisStates.GetOrCreateValue(player);
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        int clusterCount = player.Character.ClusterPassives.Count;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = unchecked(PrimalAegisNodesHash(player) * 31 + TimelessReplacedHash(player));
        if (state.PassivesCount == passives.Count && state.AscendancyCount == ascendancy.Count
            && state.ClusterCount == clusterCount && state.NodeHash == hash && state.HardMode == hardMode)
            return state.HasGrant || state.PresentedExists;
        return true;
    }

    static PrimalAegisState ReconcilePrimalAegis(Player player, double now, bool advance)
    {
        var state = PrimalAegisStates.GetOrCreateValue(player);
        var passives = player.Character.Passives;
        var ascendancy = player.Character.MainAscendancy.Allocated;
        int clusterCount = player.Character.ClusterPassives.Count;
        bool hardMode = LeagueFor(player).HardMode;
        int hash = unchecked(PrimalAegisNodesHash(player) * 31 + TimelessReplacedHash(player));

        // The notable count reads the cluster jewels, which the equipment snapshot does not hold, and the anoints of
        // active items.
        long itemChanges = ItemsOf(player).Changes;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        var equipment = state.HasGrant ? ItemsOf(player).EquipmentSnapshot() : null;
        if (state.PassivesCount != passives.Count || state.AscendancyCount != ascendancy.Count
            || state.ClusterCount != clusterCount || state.NodeHash != hash || state.HardMode != hardMode
            || (state.HasGrant && (state.ItemChanges != itemChanges || !SameInactiveItems(state.Inactive, inactive)
                || !ReferenceEquals(state.EquipmentSnapshot, equipment))))
        {
            state.PassivesCount = passives.Count;
            state.AscendancyCount = ascendancy.Count;
            state.ClusterCount = clusterCount;
            state.NodeHash = hash;
            state.HardMode = hardMode;
            state.ItemChanges = itemChanges;
            state.Inactive = inactive;
            state.EquipmentSnapshot = equipment ?? ItemsOf(player).EquipmentSnapshot();

            ushort[] nodes = EffectivePassiveGrantNodes(player, includeJewelNodes: true);
            var grant = (hardMode ? RuthlessGrantedSkills : GrantedSkills).For(nodes)
                .FirstOrDefault(g => g.EffectId == PrimalAegisEffect);
            if (grant.Node == 0 || !LeagueFor(player).Rules.AllowsGemEffect(grant.EffectId))
            {
                state.Clear();
            }
            else
            {
                var own = SkillsFor(player).EffectStats(grant.Effect, grant.Level)
                    .ToDictionary(s => s.Item1, s => s.Item2);
                int perNotable = own.GetValueOrDefault(Stat.AegisUniqueShieldMaxValuePerAllocatedNotable);
                int delayMs = own.GetValueOrDefault(Stat.AegisRechargeDelayMs);
                int variation = own.GetValueOrDefault(Stat.ActiveSkillDisplayAegisVariation);
                int notables = AllocatedNotableCount(player);
                int maximum = (int)Math.Clamp((long)perNotable * notables, 0, int.MaxValue);
                if (maximum > 0 && delayMs > 0)
                    state.Install(grant.Node, grant.Effect, grant.Level, maximum, delayMs / 1000.0, variation);
                else
                    state.Clear();
            }
        }

        if (player.PlayerLife == 0)
        {
            if (state.Exists)
            {
                state.Current = state.Maximum;
                state.RestoresAt = double.PositiveInfinity;
            }
        }
        else if (advance)
        {
            state.Advance(now);
        }

        return state;
    }

    /// <summary>Inspects the player's current Primal Aegis state (reconciling passive allocation without advancing recharge).</summary>
    public static PrimalAegisState PrimalAegisStatus(Player player, double now) =>
        ReconcilePrimalAegis(player, now, advance: false);

    /// <summary>
    /// Incoming-damage hook (called in <c>IncomingDamage.cs</c> <c>DamagePlayerHitFrom</c> right after
    /// <c>PhysicalAegisDamage</c>): absorbs elemental hit damage (<paramref name="elemental"/>) before Guard, Ward,
    /// Energy Shield, Mana and Life, returning the remaining elemental hit damage.
    /// </summary>
    public static int PrimalAegisDamage(Player player, int elemental, double now)
    {
        if (elemental <= 0) return Math.Max(0, elemental);
        var state = ReconcilePrimalAegis(player, now, advance: false);
        if (!state.Exists) return elemental;
        int remaining = state.Absorb(elemental, now);
        PresentPrimalAegisBuffsLocked(player, state, now);
        return remaining;
    }

    static void PresentPrimalAegisBuffsLocked(Player player, PrimalAegisState state, double now)
    {
        if (player.Area is null) return;
        bool exists = state.Exists && player.PlayerLife > 0;
        bool depleted = exists && state.Depleted;
        int current = exists ? state.Current : 0;
        double restoresAt = exists ? state.RestoresAt : double.NaN;

        if (state.PresentedExists == exists && state.PresentedDepleted == depleted
            && state.PresentedCurrent == current
            && (double.IsNaN(state.PresentedRestoresAt) && double.IsNaN(restoresAt)
                || state.PresentedRestoresAt == restoresAt))
            return;

        state.PresentedExists = exists;
        state.PresentedDepleted = depleted;
        state.PresentedCurrent = current;
        state.PresentedRestoresAt = restoresAt;

        var buffs = player.Area.Buffs;
        ushort wanted = !exists ? (ushort)0 : depleted ? PrimalAegisDepletedBuffRow : PrimalAegisBuffRow;
        if (wanted != PrimalAegisBuffRow) buffs.Clear(player.Id, PrimalAegisBuffRow, player.Id);
        if (wanted != PrimalAegisDepletedBuffRow) buffs.Clear(player.Id, PrimalAegisDepletedBuffRow, player.Id);
        if (!exists)
        {
            buffs.Clear(player.Id, PrimalAegisPersistBuffRow, player.Id);
            return;
        }
        // Client AegisBuff (0x1415c7660) indexes Data/AegisVariations.dat by Values[0] - 1 (1-based).
        buffs.Keep(player.Id, new(PrimalAegisPersistBuffRow, player.Id));
        buffs.Set(player.Id, depleted
            ? new(wanted, player.Id, U68: Buff.Seconds(Math.Max(0, state.RestoresAt - now)))
            : new(wanted, player.Id, Values: [(uint)Math.Max(0, state.Variation) + 1],
                Stacks: (ushort)Math.Clamp(state.Current, 0, ushort.MaxValue)));
    }

    static void TickPrimalAegisLocked(Player player, double now)
    {
        if (player.Closed || player.LeavingArea) return;
        var state = ReconcilePrimalAegis(player, now, advance: true);
        PresentPrimalAegisBuffsLocked(player, state, now);
    }

    static void ClearPrimalAegis(Player player)
    {
        if (PrimalAegisStates.TryGetValue(player, out var state))
        {
            if (player.Area is not null)
            {
                player.Area.Buffs.Clear(player.Id, PrimalAegisBuffRow, player.Id);
                player.Area.Buffs.Clear(player.Id, PrimalAegisDepletedBuffRow, player.Id);
                player.Area.Buffs.Clear(player.Id, PrimalAegisPersistBuffRow, player.Id);
            }
            PrimalAegisStates.Remove(player);
        }
    }
}
