using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string BismuthFlaskMetadata = "Metadata/Items/Flasks/FlaskUtility15";
    const string DiamondFlaskMetadata = "Metadata/Items/Flasks/FlaskUtility1";
    const string AmethystFlaskMetadata = "Metadata/Items/Flasks/FlaskUtility7";

    public readonly record struct MasterDistillerBonus(int ElementalPenetrationPct, int CriticalChancePct, int PhysicalAsChaosPct)
    {
        public static readonly MasterDistillerBonus None = default;
        public int AilmentDotMultiplierPlus { get; init; }
        public bool Any => ElementalPenetrationPct != 0 || CriticalChancePct != 0 || PhysicalAsChaosPct != 0
            || AilmentDotMultiplierPlus != 0;
    }

    internal sealed class MasterDistillerCast(Player owner, ushort skill, MasterDistillerBonus bonus)
    {
        public readonly MasterDistillerBonus Bonus = bonus;
        public bool IsFor(Player player, ushort id) => ReferenceEquals(owner, player) && skill == id;
    }

    static readonly AsyncLocal<MasterDistillerCast?> MasterDistillerInUse = new();
    static readonly RuleTable<PlacedSkills.Placed, MasterDistillerCast> PlacedDistillers = new();
    static readonly RuleTable<TotemState.Totem, MasterDistillerCast> TotemDistillers = new();
    static readonly RuleTable<ActiveBrand, MasterDistillerCast> BrandDistillers = new();

    static Action WrapMasterDistillerScheduled(Action command) =>
        MasterDistillerInUse.Value is not { } cast ? command : () =>
        {
            using var scope = new MasterDistillerScope(cast);
            command();
        };

    static Func<Task> WrapMasterDistillerAsync(Func<Task> intent) =>
        MasterDistillerInUse.Value is not { } cast ? intent : () =>
        {
            using var scope = new MasterDistillerScope(cast);
            return intent();
        };

    internal sealed class MasterDistillerScope : IDisposable
    {
        readonly MasterDistillerCast? previous = MasterDistillerInUse.Value;
        public MasterDistillerScope(MasterDistillerCast cast) => MasterDistillerInUse.Value = cast;
        public void Dispose() => MasterDistillerInUse.Value = previous;
    }

    internal static MasterDistillerCast? CastingMasterDistiller(Player player, ushort skill) =>
        MasterDistillerInUse.Value is { } cast && cast.IsFor(player, skill) ? cast : null;

    static SupportedGem ApplyCurrentMasterDistiller(Player player, ushort skillId, SupportedGem gem)
    {
        if (CastingMasterDistiller(player, skillId) is not { } cast || !cast.Bonus.Any) return gem;
        return gem with { Stats = WithMasterDistillerStats(gem.Stats, cast.Bonus) };
    }

    internal static Dictionary<uint, int> WithMasterDistillerStats(IReadOnlyDictionary<uint, int> stats, MasterDistillerBonus bonus)
    {
        var merged = new Dictionary<uint, int>(stats);
        AddMasterDistillerStats(merged, bonus);
        return merged;
    }

    internal static Dictionary<uint, int> WithDefaultAttackDamageBonuses(IReadOnlyDictionary<uint, int> playerStats,
        long exertedIncreased, int physicalAsChaosPct, int attackCold = 0, int ailmentMultiplier = 0)
    {
        var updated = new Dictionary<uint, int>(playerStats);
        if (exertedIncreased != 0)
            updated[Stat.DamagePlusPct] = ActorScale.Saturate((long)playerStats.GetValueOrDefault(Stat.DamagePlusPct) + exertedIncreased);
        if (physicalAsChaosPct != 0)
            updated[Stat.PhysicalDamagePctToAddAsChaos] = ActorScale.Add(Stat.PhysicalDamagePctToAddAsChaos,
                playerStats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsChaos), physicalAsChaosPct);
        if (attackCold > 0) AddCelestialAttackCold(updated, attackCold);
        if (ailmentMultiplier != 0)
            updated[Stat.AilmentDotMultiplierPlus] = ActorScale.Add(Stat.AilmentDotMultiplierPlus,
                playerStats.GetValueOrDefault(Stat.AilmentDotMultiplierPlus), ailmentMultiplier);
        return updated;
    }

    internal static void AddMasterDistillerStats(IDictionary<uint, int> stats, MasterDistillerBonus bonus)
    {
        if (bonus.ElementalPenetrationPct != 0)
            stats[Stat.BasePenetrateElementalResistancesPct] = ActorScale.Add(
                Stat.BasePenetrateElementalResistancesPct,
                stats.TryGetValue(Stat.BasePenetrateElementalResistancesPct, out int pen) ? pen : 0,
                bonus.ElementalPenetrationPct);
        if (bonus.CriticalChancePct != 0)
            stats[Stat.CriticalStrikeChancePlusPct] = ActorScale.Add(
                Stat.CriticalStrikeChancePlusPct,
                stats.TryGetValue(Stat.CriticalStrikeChancePlusPct, out int crit) ? crit : 0,
                bonus.CriticalChancePct);
        if (bonus.PhysicalAsChaosPct != 0)
            stats[Stat.PhysicalDamagePctToAddAsChaos] = ActorScale.Add(
                Stat.PhysicalDamagePctToAddAsChaos,
                stats.TryGetValue(Stat.PhysicalDamagePctToAddAsChaos, out int chaos) ? chaos : 0,
                bonus.PhysicalAsChaosPct);
        if (bonus.AilmentDotMultiplierPlus != 0)
            stats[Stat.AilmentDotMultiplierPlus] = ActorScale.Add(
                Stat.AilmentDotMultiplierPlus,
                stats.TryGetValue(Stat.AilmentDotMultiplierPlus, out int ailment) ? ailment : 0,
                bonus.AilmentDotMultiplierPlus);
    }

    static bool HasQualifyingMasterDistillerFlask(PlayerInventories items, ItemCatalog catalog, int chargeCost)
    {
        foreach (var flask in items.Items(PlayerInventories.Flask))
        {
            if (flask.Item.Charges < chargeCost || catalog.ByHash(flask.Item.TypeHash) is not { } type) continue;
            if (type.Id is BismuthFlaskMetadata or DiamondFlaskMetadata or AmethystFlaskMetadata)
                return true;
        }
        return false;
    }

    static int LifeFlaskHalfCapacity(InventoryItem flask, ItemCatalog catalog)
    {
        const string lifeFlaskClass = "LifeFlask";
        if (catalog.ByHash(flask.Item.TypeHash) is not { Class: lifeFlaskClass } type
            || catalog.FlaskOf(type) is not { } use)
            return -1;
        return FlaskCharges.Of(use, ItemModStats.Local(flask.Item, catalog.Mods)).MaxCharges / 2;
    }

    internal static async Task<MasterDistillerBonus> ConsumeMasterDistillerAsync(Player player, bool channelled,
        Func<bool>? still = null, bool attack = false)
    {
        if (channelled || !CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || still is not null && !still())
            return MasterDistillerBonus.None;
        var stats = CharacterPlayerStats(player);
        int chargeCost = stats.GetValueOrDefault(Stat.PathfinderSkillsConsumeXChargesFromABismuthDiamondOrAmethystFlask);
        int perLifeCharge = attack ? stats.GetValueOrDefault(Stat.ConsumeUpTo50PctLifeFlaskChargesOnAttackForAilmentDotMultiplierPlusPerCharge) : 0;
        if (chargeCost <= 0 && perLifeCharge == 0) return MasterDistillerBonus.None;

        var catalog = ItemsFor(player);
        if (perLifeCharge == 0 && !HasQualifyingMasterDistillerFlask(ItemsOf(player), catalog, chargeCost))
            return MasterDistillerBonus.None;

        bool consumedBismuth = false, consumedDiamond = false, consumedAmethyst = false;
        int consumedLifeCharges = 0;
        await ChangeFlaskBar(player, items =>
        {
            if (still is not null && !still()) return null;
            InventoryItem? bismuth = null, diamond = null, amethyst = null, life = null;
            int lifeHalf = 0;
            foreach (var flask in items.Items(PlayerInventories.Flask))
            {
                if (perLifeCharge != 0 && (life is null || flask.X < life.X)
                    && LifeFlaskHalfCapacity(flask, catalog) is >= 0 and var half && flask.Item.Charges > half)
                {
                    life = flask;
                    lifeHalf = half;
                }
                if (chargeCost <= 0 || flask.Item.Charges < chargeCost || catalog.ByHash(flask.Item.TypeHash) is not { } type) continue;
                if (type.Id == BismuthFlaskMetadata)
                {
                    if (bismuth is null || flask.X < bismuth.X) bismuth = flask;
                }
                else if (type.Id == DiamondFlaskMetadata)
                {
                    if (diamond is null || flask.X < diamond.X) diamond = flask;
                }
                else if (type.Id == AmethystFlaskMetadata)
                {
                    if (amethyst is null || flask.X < amethyst.X) amethyst = flask;
                }
            }
            if (bismuth is null && diamond is null && amethyst is null && life is null) return null;

            var changed = new List<InventoryItem>(4);
            var removed = new List<uint>(4);
            void Deduct(InventoryItem? target, ref bool flag)
            {
                if (target is null) return;
                if (items.ChangeUnsaved(PlayerInventories.Flask, target.Id, i => i.Charges >= chargeCost ? i with { Charges = i.Charges - chargeCost } : i) is { } done
                    && done.Item.Charges < target.Item.Charges)
                {
                    changed.Add(done);
                    removed.Add(done.Id);
                    flag = true;
                }
            }
            Deduct(bismuth, ref consumedBismuth);
            Deduct(diamond, ref consumedDiamond);
            Deduct(amethyst, ref consumedAmethyst);
            if (life is not null && items.ChangeUnsaved(PlayerInventories.Flask, life.Id,
                item => item.Charges > lifeHalf ? item with { Charges = lifeHalf } : item) is { } drained
                && drained.Item.Charges < life.Item.Charges)
            {
                consumedLifeCharges = life.Item.Charges - drained.Item.Charges;
                changed.Add(drained);
                removed.Add(drained.Id);
            }
            return changed.Count == 0 ? null : ([.. removed], changed);
        }, changed => $"0x00c6 {(consumedLifeCharges > 0 ? "skill flask charges" : "Master Distiller")}: {string.Join(", ", changed.Select(c => $"{c.X}: {c.Item.Charges}"))} charges");

        if (!consumedBismuth && !consumedDiamond && !consumedAmethyst && consumedLifeCharges == 0)
            return MasterDistillerBonus.None;

        int pen = consumedBismuth ? stats.GetValueOrDefault(Stat.PathfinderSkillsPenetrateElementalResistancesPctIfChargesConsumedFromBismuthFlask) : 0;
        int crit = consumedDiamond ? stats.GetValueOrDefault(Stat.PathfinderSkillsCriticalStrikeChancePlusPctIfChargesConsumedFromDiamondFlask) : 0;
        int chaos = consumedAmethyst ? stats.GetValueOrDefault(Stat.PathfinderSkillsPhysicalDamagePctToAddAsChaosIfChargesConsumedFromAmethystFlask) : 0;
        return new(pen, crit, chaos) { AilmentDotMultiplierPlus = ActorScale.Saturate((long)perLifeCharge * consumedLifeCharges) };
    }
}
