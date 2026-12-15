using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string FireAegisEffect = "FireAegis";
    public const string ColdAegisEffect = "ColdAegis";
    public const string ElementalAegisEffect = "ElementalAegis";
    public const string LightningAegisEffect = "LightningAegis";

    // BuffDefinitions rows verified in data/client.db (3.29.3c/d):
    // 956..959 active buffs, 961..964 depleted countdowns, 966..969 invisible persist markers.
    public const ushort FireAegisBuffRow = 956, FireAegisDepletedBuffRow = 961, FireAegisPersistBuffRow = 966;
    public const ushort ColdAegisBuffRow = 957, ColdAegisDepletedBuffRow = 962, ColdAegisPersistBuffRow = 967;
    public const ushort ElementalAegisBuffRow = 958, ElementalAegisDepletedBuffRow = 963, ElementalAegisPersistBuffRow = 968;
    public const ushort LightningAegisBuffRow = 959, LightningAegisDepletedBuffRow = 964, LightningAegisPersistBuffRow = 969;

    internal enum ElementalAegisKind : byte { Fire = 0, Cold = 1, Elemental = 2, Lightning = 3 }

    readonly record struct ElementalAegisDescriptor(
        ElementalAegisKind Kind, string EffectId, ushort BuffRow, ushort DepletedRow, ushort PersistRow);

    static readonly ElementalAegisDescriptor[] ElementalAegisDescriptors =
    [
        new(ElementalAegisKind.Fire, FireAegisEffect, FireAegisBuffRow, FireAegisDepletedBuffRow, FireAegisPersistBuffRow),
        new(ElementalAegisKind.Cold, ColdAegisEffect, ColdAegisBuffRow, ColdAegisDepletedBuffRow, ColdAegisPersistBuffRow),
        new(ElementalAegisKind.Elemental, ElementalAegisEffect, ElementalAegisBuffRow, ElementalAegisDepletedBuffRow, ElementalAegisPersistBuffRow),
        new(ElementalAegisKind.Lightning, LightningAegisEffect, LightningAegisBuffRow, LightningAegisDepletedBuffRow, LightningAegisPersistBuffRow),
    ];

    public sealed class ElementalAegisSlot
    {
        public object? Owner;
        public WornGrantedSkills.Grant? Source;
        public int Maximum;
        public int Current;
        public int Variation;
        public double RechargeDelay;
        public double RestoresAt = double.PositiveInfinity;

        public bool Exists => Source is not null && Maximum > 0;
        public bool Active => Exists && Current > 0;
        public bool Depleted => Exists && Current == 0;

        public void Install(object owner, WornGrantedSkills.Grant grant, int maximum, double rechargeDelay, int variation)
        {
            Owner = owner;
            Source = grant;
            Maximum = Math.Max(0, maximum);
            Current = Maximum;
            Variation = variation;
            RechargeDelay = Math.Max(0, rechargeDelay);
            RestoresAt = double.PositiveInfinity;
        }

        public bool Advance(double now)
        {
            if (!Exists || double.IsPositiveInfinity(RestoresAt) || now < RestoresAt) return false;
            Current = Maximum;
            RestoresAt = double.PositiveInfinity;
            return true;
        }

        public int Absorb(int damage, double now, out bool changed)
        {
            changed = Advance(now);
            if (!Active || damage <= 0) return Math.Max(0, damage);
            int absorbed = Math.Min(Current, damage);
            Current -= absorbed;
            RestoresAt = now + RechargeDelay;
            changed = true;
            return damage - absorbed;
        }

        public bool Retire()
        {
            bool had = Exists;
            Owner = null;
            Source = null;
            Maximum = 0;
            Current = 0;
            Variation = 0;
            RechargeDelay = 0;
            RestoresAt = double.PositiveInfinity;
            return had;
        }
    }

    sealed class ElementalAegisBundle
    {
        public readonly ElementalAegisSlot[] Slots = [new(), new(), new(), new()];
        public object? CheckedOwner;
        public object? CheckedStatSources;
        public long CheckedInventoryMutations = -1;
        public bool CheckedHasAnyGrant;

        public ElementalAegisSlot Slot(ElementalAegisKind kind) => Slots[(int)kind];
    }

    static readonly RuleTable<Player, ElementalAegisBundle> ElementalAegisBundles = new();

    static ElementalAegisBundle ElementalAegisAt(Player player, double now, bool advance)
    {
        var bundle = ElementalAegisBundles.GetOrCreateValue(player);
        var owner = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, owner))
        {
            RetireAllElementalAegis(bundle);
            return bundle;
        }

        var items = ItemsOf(player);
        long invMutations = items.Mutations;
        var statSources = player.StatSourcesCache;
        if (ReferenceEquals(bundle.CheckedOwner, owner) && ReferenceEquals(bundle.CheckedStatSources, statSources)
            && bundle.CheckedInventoryMutations == invMutations && !bundle.CheckedHasAnyGrant)
            return bundle;

        bool disabled = statSources?.Sources.GetValueOrDefault(Stat.YourAegisSkillsExceptPrimalAreDisabled) is int and not 0;
        var equipment = disabled ? [] : items.EquipmentSnapshot();
        var worn = disabled ? [] : AllWornGrantedSkillsOf(player, equipment);

        bundle.CheckedOwner = owner;
        bundle.CheckedStatSources = statSources;
        bundle.CheckedInventoryMutations = invMutations;

        bool any = false;
        var rules = LeagueFor(player).Rules;
        for (int i = 0; i < ElementalAegisDescriptors.Length; i++)
        {
            var desc = ElementalAegisDescriptors[i];
            var slot = bundle.Slots[i];
            WornGrantedSkills.Grant grant = default;
            if (!disabled)
            {
                for (int j = 0; j < worn.Count; j++)
                {
                    var g = worn[j];
                    if (g.EffectId == desc.EffectId && !g.Support && !g.ManuallyCast
                        && !IsInactive(player, g.Host) && rules.AllowsGemEffect(g.EffectId))
                    {
                        grant = g;
                        break;
                    }
                }
            }

            if (grant.Host == 0 || PhysicalAegisGeometry(player, grant) is not { } geometry)
            {
                slot.Retire();
                continue;
            }

            any = true;
            if (!ReferenceEquals(slot.Owner, owner) || slot.Source != grant
                || slot.Maximum != geometry.Maximum || slot.RechargeDelay != geometry.Seconds
                || slot.Variation != geometry.Variation)
            {
                slot.Install(owner, grant, geometry.Maximum, geometry.Seconds, geometry.Variation);
            }
            if (advance) slot.Advance(now);
        }

        bundle.CheckedHasAnyGrant = any;
        return bundle;
    }

    static void RetireAllElementalAegis(ElementalAegisBundle bundle)
    {
        for (int i = 0; i < bundle.Slots.Length; i++) bundle.Slots[i].Retire();
        bundle.CheckedHasAnyGrant = false;
    }

    /// <summary>Inspects the current item-granted elemental Aegis slot without advancing recharge.</summary>
    public static ElementalAegisSlot ElementalAegisStatus(Player player, string effectId, double now)
    {
        var bundle = ElementalAegisAt(player, now, advance: false);
        return effectId switch
        {
            FireAegisEffect => bundle.Slot(ElementalAegisKind.Fire),
            ColdAegisEffect => bundle.Slot(ElementalAegisKind.Cold),
            LightningAegisEffect => bundle.Slot(ElementalAegisKind.Lightning),
            _ => bundle.Slot(ElementalAegisKind.Elemental),
        };
    }

    /// <summary>
    /// Absorbs incoming elemental hit damage with item-granted Fire, Cold, Lightning, and Elemental Aegis shields
    /// before Primal Aegis, Guard, Ward, Energy Shield, Mana, and Life.
    /// </summary>
    public static int ElementalItemAegisDamage(Player player, int elemental, DamagePacket types, double now) =>
        ElementalItemAegisDamage(player, elemental, ref types, now);

    static int ElementalItemAegisDamage(Player player, int elemental, ref DamagePacket types, double now)
    {
        if (elemental <= 0) return Math.Max(0, elemental);
        var bundle = ElementalAegisAt(player, now, advance: false);
        if (!bundle.CheckedHasAnyGrant) return elemental;

        var fireSlot = bundle.Slot(ElementalAegisKind.Fire);
        var coldSlot = bundle.Slot(ElementalAegisKind.Cold);
        var lightningSlot = bundle.Slot(ElementalAegisKind.Lightning);
        var elemSlot = bundle.Slot(ElementalAegisKind.Elemental);
        if (!fireSlot.Exists && !coldSlot.Exists && !lightningSlot.Exists && !elemSlot.Exists)
            return elemental;

        double tf = Math.Max(0, types[DamageType.Fire].Min);
        double tc = Math.Max(0, types[DamageType.Cold].Min);
        double tl = Math.Max(0, types[DamageType.Lightning].Min);
        double sum = tf + tc + tl;

        bool changed = false;
        int remaining;
        if (sum > 0)
        {
            // Round cumulative shares so a missing element has zero width and the portions add up to the hit total.
            int fire = (int)Math.Round(elemental * (tf / sum));
            int fireAndCold = (int)Math.Round(elemental * ((tf + tc) / sum));
            int cold = fireAndCold - fire;
            int lightning = elemental - fireAndCold;

            if (fire > 0 && fireSlot.Exists)
            {
                fire = fireSlot.Absorb(fire, now, out bool c);
                changed |= c;
            }
            if (cold > 0 && coldSlot.Exists)
            {
                cold = coldSlot.Absorb(cold, now, out bool c);
                changed |= c;
            }
            if (lightning > 0 && lightningSlot.Exists)
            {
                lightning = lightningSlot.Absorb(lightning, now, out bool c);
                changed |= c;
            }
            remaining = fire + cold + lightning;
            if (remaining != elemental)
            {
                types = DamagePacket.Empty;
                if (fire > 0) types = types.Add(DamageType.Fire, new(fire, fire));
                if (cold > 0) types = types.Add(DamageType.Cold, new(cold, cold));
                if (lightning > 0) types = types.Add(DamageType.Lightning, new(lightning, lightning));
            }
        }
        else
        {
            remaining = elemental;
        }

        if (remaining > 0 && elemSlot.Exists)
        {
            remaining = elemSlot.Absorb(remaining, now, out bool c);
            changed |= c;
        }

        if (changed) PresentStats(player);
        return remaining;
    }

    public static Task SendElementalAegis(Player player) =>
        SendWorldRecords(player, player.Id, () => ElementalAegisPresentationRecords(player));

    static byte[][]? ElementalAegisPresentationRecords(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.RageRetired) return null;
        double now = ResourceEffectsTime(player);
        var bundle = ElementalAegisAt(player, now, advance: true);
        var buffs = player.Area.Buffs;
        for (int i = 0; i < ElementalAegisDescriptors.Length; i++)
        {
            var desc = ElementalAegisDescriptors[i];
            var slot = bundle.Slots[i];
            if (slot.Exists && double.IsFinite(slot.RestoresAt))
                PresentIn(player, slot.RestoresAt - now);
            ushort wanted = !slot.Exists ? (ushort)0 : slot.Depleted ? desc.DepletedRow : desc.BuffRow;
            if (wanted != desc.BuffRow) buffs.Clear(player.Id, desc.BuffRow, player.Id);
            if (wanted != desc.DepletedRow) buffs.Clear(player.Id, desc.DepletedRow, player.Id);
            if (!slot.Exists)
            {
                buffs.Clear(player.Id, desc.PersistRow, player.Id);
                continue;
            }
            // Client AegisBuff (0x1415c7660) indexes Data/AegisVariations.dat by Values[0] - 1 (1-based: 1=Fire..6=Primal);
            // sending 0 for FireAegis (variation 0) passes -1 and crashes at 0x1415c77a3.
            buffs.Keep(player.Id, new(desc.PersistRow, player.Id));
            buffs.Keep(player.Id, slot.Depleted
                ? new(wanted, player.Id, U68: Buff.Seconds(slot.RestoresAt - now))
                : new(wanted, player.Id, Values: [(uint)Math.Max(0, slot.Variation) + 1],
                    Stacks: (ushort)Math.Clamp(slot.Current, 0, ushort.MaxValue)));
        }
        return null;
    }
}
