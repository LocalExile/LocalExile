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
}
