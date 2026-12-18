using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    static readonly (string Name, uint Stat, int Value)[] JourneyTattoos =
    [
        ("Journey Tattoo of the Body", Stat.BaseMaximumLife, 25),
        ("Journey Tattoo of the Mind", Stat.BaseMaximumMana, 30),
        ("Journey Tattoo of the Soul", Stat.BaseMaximumEnergyShield, 40),
    ];

    // PassiveSkillTattoos.Tribe indexes these ten tribes in this order.
    static readonly (uint Count, uint LeadershipEffect)[] TribeTattooStats =
    [
        (Stat.NumNgamahuTattoos, Stat.AncestralEmbraceEffectPlusPctPerNgamahuTattoo),
        (Stat.NumKitavaTattoos, Stat.AncestralEmbraceEffectPlusPctPerKitavaTattoo),
        (Stat.NumTukohamaTattoos, Stat.AncestralEmbraceEffectPlusPctPerTukohamaTattoo),
        (Stat.NumRongokuraiTattoos, Stat.AncestralEmbraceEffectPlusPctPerRongokuraiTattoo),
        (Stat.NumTasalioTattoos, Stat.AncestralEmbraceEffectPlusPctPerTasalioTattoo),
        (Stat.NumArohonguiTattoos, Stat.AncestralEmbraceEffectPlusPctPerArohonguiTattoo),
        (Stat.NumRamakoTattoos, Stat.AncestralEmbraceEffectPlusPctPerRamakoTattoo),
        (Stat.NumHinekoraTattoos, Stat.AncestralEmbraceEffectPlusPctPerHinekoraTattoo),
        (Stat.NumTawhoaTattoos, Stat.AncestralEmbraceEffectPlusPctPerTawhoaTattoo),
        (Stat.NumValakoTattoos, Stat.AncestralEmbraceEffectPlusPctPerValakoTattoo),
    ];

    /// <summary>The counting tattoos' aggregate stats: Journey Body/Mind/Soul grant their flat pool per allocated
    /// copy, and Ancestral Bloodlines grants recovery per distinct tribe among the allocated tattoos. The marker
    /// stats on each node are ignored by consumers; this pass emits the real stat keys once per character.</summary>
    public static Dictionary<uint, int> TattooCountingStats(IReadOnlyDictionary<ushort, string> tattoos,
        IReadOnlySet<ushort> allocated, IReadOnlyDictionary<ushort, int>? tattooEffect = null)
    {
        var result = new Dictionary<uint, int>();
        int PerTattoo(string name, int value, bool perAllocatedCopy = false)
        {
            var copies = tattoos.Where(kv => allocated.Contains(kv.Key) && kv.Value == name).ToArray();
            int scaled = copies.Sum(kv => RadiusJewelCatalogue.ScaleEffect(value, tattooEffect?.GetValueOrDefault(kv.Key) ?? 0));
            return perAllocatedCopy ? copies.Length * scaled : scaled;
        }
        void Add(uint stat, int value)
        {
            if (stat is var key) result[key] = result.GetValueOrDefault(key) + value;
        }
        foreach (var (name, stat, value) in JourneyTattoos)
        {
            int total = PerTattoo(name, value, perAllocatedCopy: true);
            if (total != 0) Add(stat, total);
        }
        bool ancestral = tattoos.Any(kv => allocated.Contains(kv.Key)
            && kv.Value == "Ancestral Tattoo of Bloodlines");
        int tribes = ancestral
            ? tattoos
                .Where(kv => allocated.Contains(kv.Key) && TattooCatalogue.Find(kv.Value)?.IsRunegraft != true)
                .Select(kv => TattooCatalogue.Find(kv.Value)?.Tribe ?? 11)
                .Where(tribe => tribe is >= 0 and <= 10)
                .Distinct()
                .Count()
            : 0;
        if (tribes > 0)
        {
            int recovery = tribes * PerTattoo("Ancestral Tattoo of Bloodlines", 2);
            Add(Stat.LifeRecoveryRatePlusPct, recovery);
            Add(Stat.ManaRecoveryRatePlusPct, recovery);
            Add(Stat.EnergyShieldRecoveryRatePlusPct, recovery);
        }
        foreach (var (node, name) in tattoos)
        {
            if (!allocated.Contains(node) || TattooCatalogue.Find(name) is not { } entry) continue;
            if (entry.IsRunegraft) Add(Stat.NumberOfRunegraftedMasteries, 1);
            else if ((uint)entry.Tribe < TribeTattooStats.Length) Add(TribeTattooStats[entry.Tribe].Count, 1);
        }
        return result;
    }

    /// <summary>Commits an applied or removed tattoo under the area combat lock, reconciling gem source lifetimes
    /// and clamping reserved pools when an attribute replacement invalidates an active skill source.</summary>
    public static void CommitTattooChange(Player player, Dictionary<ushort, string> next,
        Dictionary<ushort, ushort> nextKeystones)
    {
        lock (player.Area.Monsters)
        {
            var sourcesBefore = CaptureGemSourceRowsLocked(player);
            player.Character.Tattoos = next;
            player.Character.TattooKeystones = nextKeystones;
            player.Character.TattooRevision++;
            SourceRevisionClock.Bump();
            using (new PlayerStatScope(player, fresh: true))
                RecomputePoolsAndSpeed(player);
            ReconcileEquipmentSourceLifetimesLocked(player, sourcesBefore);
            using (new PlayerStatScope(player, fresh: true))
            {
                player.PlayerLife = LifeReservation.Clamp(player.PlayerLife, LifeReservationOf(player));
                player.PlayerMana = Math.Min(player.PlayerMana, (uint)UnreservedMana(player));
            }
        }
    }
}
