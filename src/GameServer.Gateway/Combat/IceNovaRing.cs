/// <summary>
/// Ice Nova's ring: from its release the nova expands to its radius over 0.2 s (0.25 s with skill_art_variation 3) and
/// hits each target when the ring reaches it. The IceNova action's update (0x141c02c10, vtable 0x143545408 slot 0x118)
/// grows the ring by elapsed / duration × active_skill_area_of_effect_radius and hits every target whose distance is
/// within it, so a monster at the edge takes its hit one ring duration after one at the centre.
/// </summary>
public static class IceNovaRing
{
    /// <summary>ActionTypes "IceNova" HASH16 (row 34): the action whose constructor 0x141c02130 takes it.</summary>
    public const ushort Action = 0x2748;

    static readonly string[] s_iceNovaRingSecondsInputs = ["art_variation"];
    static readonly string[] s_iceNovaRingReachInputs = ["distance", "radius", "art_variation"];

    public static double Seconds(int artVariation)
    {
        double code = artVariation == 3 ? 0.25 : 0.2;
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("ice_nova_ring_seconds", code, s_iceNovaRingSecondsInputs, [artVariation]);
    }

    /// <summary>Seconds after the release the ring reaches a target <paramref name="distance"/> cells from the centre.</summary>
    public static double Reach(double distance, int radius, int artVariation)
    {
        double code = Seconds(artVariation) * Math.Clamp(distance / Math.Max(1, radius), 0, 1);
        return !Quantities.HasOverrides ? code
            : Quantities.OfDouble("ice_nova_ring_reach", code, s_iceNovaRingReachInputs, [distance, radius, artVariation]);
    }
}
