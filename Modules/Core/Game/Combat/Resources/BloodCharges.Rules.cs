using System.Collections.Concurrent;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    // Reap's Blood Charges (BloodCharges): held on the connection (Player.BloodCharges, in the area's frame),
    // settled by the skill's area sweep (AreaSkillHit), shown by BuffDefinitions 1822 and the Charges tab rows.

    // Whether a GrantedEffects row uses Blood Charges (its per-charge damage stat, a constant at every level), decided
    // once per row: CharacterPlayerStats asks on every hit, and resolving a stat set each time would cost a crowd's hits.
    public static readonly ConcurrentDictionary<(bool HardMode, int Effect), bool> BloodChargeEffects = new();

    public static bool UsesBloodCharges(Player player, int effect) => BloodChargeEffects.GetOrAdd((LeagueFor(player).HardMode, effect),
        key => BloodCharges.Uses(name => name is var k
            ? SkillsFor(player).EffectStats(key.Effect, 1).Where(s => s.Item1 == k).Select(s => s.Item2).FirstOrDefault() : 0));

    // The Charges tab's rows: the count, the maximum (Character.ot's 5 plus the raw maximum_blood_scythe_charges sources,
    // the Reap enchantment) and show_blood_charge_info while a gem socketed in an active item uses the charges. get reads
    // the sources before this publication, so the base adds once.
    public static List<(uint Stat, int Value)> BloodChargePanelRows(Player player, Func<uint, int> get)
    {
        var (held, shown) = BloodChargePanelInputs(player);
        return BloodChargePanelRows(held, shown, get, player.BloodChargeCapacityBonus);
    }

    // The count held and whether the rows show, as the stat snapshot reads them before its tail.
    public static (int Held, bool Shown) BloodChargePanelInputs(Player player)
    {
        int held;
        held = player.BloodCharges;
        var inactive = InactiveItems.GetValueOrDefault(CharacterName(player));
        bool shown = ItemsOf(player).SocketedGemsByItem().Any(g => inactive?.Contains(g.ItemId) != true
            && ItemsFor(player).GemEffects(g.Gem).Any(effect => UsesBloodCharges(player, effect)));
        return (held, shown);
    }

    public static List<(uint Stat, int Value)> BloodChargePanelRows(int held, bool shown, Func<uint, int> get, int bonus = 0)
    {
        return
        [
            (BloodCharges.Current, held),
            (BloodCharges.Maximum, (int)Math.Clamp((long)get(BloodCharges.Maximum) + BloodCharges.BaseMaximum + bonus, 0, int.MaxValue)),
            (BloodCharges.Show, shown ? 1 : 0),
        ];
    }

    // The maximum as the character's final stats publish it (BloodChargePanelRows).
    public static int BloodChargeMaximum(IReadOnlyDictionary<uint, int> player) =>
        BloodCharges.Maximum is var key ? Math.Max(0, player.GetValueOrDefault(key)) : BloodCharges.BaseMaximum;

    // The skill's more damage from the charges held now, read under the lock with the sweep's other inputs.
    public static double BloodChargeDamageMore(Player player, Func<uint, int> own)
    {
        if (!BloodCharges.Uses(own)) return 1;
        int bloodCharges = SkillDynamic.RecordInt(SkillDynamicKey.BloodCharges, player.BloodCharges);
        return BloodCharges.More(own(BloodCharges.DamagePerCharge), bloodCharges);
    }

    // A use of a Blood Charge skill landed: kills take a charge each, a hit without kills gives one. True when the count changed.
    public static bool SettleBloodChargesLocked(Player player, IReadOnlyDictionary<uint, int> playerStats, int kills, int survivors)
    {
        int before = player.BloodCharges;
        player.BloodCharges = BloodCharges.Settle(before, kills, survivors, BloodChargeMaximum(playerStats));
        if (player.BloodCharges != before) SkillDynamic.MarkChanged(player, SkillDynamicKey.BloodCharges);
        return player.BloodCharges != before;
    }

    // Death takes the charges (BuffDefinitions CancelOnDeath; the client drops the buff itself).
    public static void ClearBloodChargesOnDeath(Player player)
    {
        ResetVaalReapCapacity(player);
        player.BloodCharges = 0;
        player.BloodChargeBuff = 0;
        player.SentBloodCharges = 0;
    }

    // The buff with the new count (0x1c2 for the old instance, 0x1c1 with the stacks) and the stats and skills that read
    // the count (SendChargeStats: the panel rows and the skill's damage).
    public static async Task SendBloodCharges(Player player, string why, bool capacityChanged = false)
    {
        int held = player.BloodCharges;
        if (held != player.SentBloodCharges)
        {
            player.BloodChargeBuff = (ushort)(held > 0 ? 1 : 0);
            player.SentBloodCharges = held;
            MarkPlayerStats(player, PlayerStatStep.TailPanels);
            if (held > 0)
                player.Area.Buffs.Set(player.Id, new(BloodCharges.BuffRow, player.Id, Stacks: (ushort)Math.Clamp(held, 0, ushort.MaxValue)));
            else player.Area.Buffs.Clear(player.Id, BloodCharges.BuffRow, player.Id);
            Console.WriteLine($"[gateway] {player.Connection.Remote} blood charges {held} ({why}) (t={AreaTime(player):0.000})");
        }
        else if (!capacityChanged) return;
        await SendChargeStats(player, $"blood charges {held}");
    }
}
