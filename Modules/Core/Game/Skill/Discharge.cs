using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

// Discharge (and Discharge of Misery): a spell whose base damage and area grow per removable Endurance, Frenzy and
// Power Charge (SkillHitPlan.ChargeBase, SkillArea), which it spends when it lands. Converted charges (Brutal,
// Affliction, Absorption) are not removable and stay.
// One use's count of its charges, shared by its repeats (Spell Echo) and cascade areas (Spell Cascade): they all deal
// damage for these charges, and the first of them to land spends them, once.
public sealed class DischargeUse(IReadOnlyDictionary<ChargeType, int> charges)
{
    int spent;
    public IReadOnlyDictionary<ChargeType, int> Charges { get; } = charges;
    public int Total => Charges.Values.Sum();
    public bool TakeSpend() => Interlocked.Exchange(ref spent, 1) == 0;
}

static partial class Game
{
    static bool IsDischarge(string? effect) => effect is "Discharge" or "DischargeAltX" or "DischargeAltY";

    // The charges a use can spend, per type: the held ones above the minimum.
    internal static Dictionary<ChargeType, int> RemovableCharges(Player player)
    {
        var removable = new Dictionary<ChargeType, int>();
        var session = ChargesOf(player);
        foreach (var type in Charges.Types)
            removable[type] = session.Converted(type) ? 0 : Math.Max(0, session.Effective(type) - session.Limits(type).Minimum);
        return removable;
    }

    // A use of a charge-spending skill counts its charges once (null for other skills).
    internal static DischargeUse? DischargeUseFor(Player player, int effect, int level, int quality) =>
        SkillHitPlan.ForSkill(SkillsFor(player), effect, level, quality).SpendsCharges ? new(RemovableCharges(player)) : null;

    // The worn skill effect of the gem's base (one Cosmetics tab slot covers Discharge and its transfigured versions),
    // for the log: the client draws Discharge's art from the skill record's skill_art_variation (0: the default).
    static uint DischargeSkinHash(Player player, uint gem)
    {
        foreach (var (key, worn) in CharacterSaves.SkillCosmetics(CharacterName(player)))
            if (CharacterSaves.SkillCosmeticGem(key) == gem && Mtx.Resolve(worn) is { } record
                && SavedSkillEffect(player, gem, key, record.MtxTypeHash) is not null)
                return record.MtxTypeHash;
        return 0;
    }

    static string DischargeSkin(Player player, uint gem) =>
        DischargeSkinHash(player, gem) is > 0 and var hash
            ? $"mtx 0x{hash:x8} art variation {SkillArtVariation(player, gem)}" : "none";

    // A use landed: its first landed sweep spends the charges it counted, unless the gem's quality roll keeps them
    // (discharge_chance_not_to_consume_charges_%). The caster's own charges: only its connection spends them.
    internal static bool SpendDischargedCharges(Player player, string skill, uint gem, DischargeUse use,
        int keepChance, int hit)
    {
        if (!use.TakeSpend()) return false;
        bool keep = keepChance > 0 && AreaRng(player).Next(100) < keepChance;
        if (!keep)
            foreach (var (type, count) in use.Charges)
                if (count > 0) ChargesOf(player).Enqueue(new ChargeEvent.Spend(type, count, skill));
        Console.WriteLine($"[gateway] {player.Connection.Remote} {skill} discharged {string.Join(", ", use.Charges.Select(d => $"{d.Value} {Charges.Name(d.Key)}"))}"
            + $", hit {hit} monster(s){(keep ? $", charges kept ({keepChance}% chance)" : "")}, skin {DischargeSkin(player, gem)}");
        return true;
    }

    // MtxTypes HASH32 of the two Discharge skins (MicrotransactionFlareDischarge, MicrotransactionCelestialDischargeEffect).
    const uint FlareDischargeHash = 0xefeb283a, CelestialDischargeHash = 0xe393e8e7;

    // A triggered Discharge (Cast On Critical Strike) runs its action without the cast clip, and the clip is what draws
    // the explosion: the server draws it instead (MiscAnimated DischargeFire/Cold/Lightning and the skins' rows), one
    // per charge type spent, at the area centre and scaled to the radius. A cast by hand draws its own.
    internal static async Task ShowTriggeredDischarge(Player player,
        uint gem, DischargeUse use, (int X, int Y) at, int radius)
    {
        uint skin = DischargeSkinHash(player, gem);
        var arts = new List<string>();
        foreach (var (type, count) in use.Charges)
            if (count > 0) arts.AddRange(DischargeArt(type, skin));
        var ids = new List<uint>();
        if (player.Closed || player.LeavingArea) return;
        foreach (var _ in arts) ids.Add(player.TakeObjectId());
        for (int i = 0; i < arts.Count; i++)
        {
            // Native area art radii are world units; the area radius is in grid cells. The cold and lightning cores share
            // the fire core's 200 (only its row carries one); art with no radius plays at its own size.
            int? native = Art.ArtRadius(arts[i]) ?? (arts[i].StartsWith(DischargeCore, StringComparison.Ordinal) ? 200 : null);
            float scale = native is int n and > 0 ? (float)(radius * (250d / 23) / n) : 1;
            await Send(player, CreateEffectObject(ids[i], new EffectObject(at.X, at.Y, arts[i]) { Scale = scale }),
                $"0x02bb triggered discharge effect 0x{ids[i]:x} {arts[i]} at ({at.X}, {at.Y}), scale {scale:0.###}");
        }
        Console.WriteLine($"[gateway] {player.Connection.Remote} triggered discharge art: {arts.Count} effect(s), skin 0x{skin:x8}, radius {radius}");
        var created = ids.ToArray();
        SendAfter(player, TriggeredDischargeArtSeconds, async () =>
        {
            if (player.Closed || player.LeavingArea) return;
            foreach (uint id in created) await Send(player, InstanceProtocol.RemoveObject(id), null);
        });
    }

    const double TriggeredDischargeArtSeconds = 2;
    const string DischargeCore = "Metadata/Effects/Spells/discharge_03/discharge_core";

    // The art of one charge type's explosion: lightning for Power, fire for Endurance, cold for Frenzy, in the worn skin.
    static IEnumerable<string> DischargeArt(ChargeType type, uint skin)
    {
        const string fx = "Metadata/Effects/Spells/discharge_03/", mtx = "Metadata/Effects/Microtransactions/Spells/discharge/";
        string element = type switch { ChargeType.Power => "lightning", ChargeType.Endurance => "fire", _ => "cold" };
        if (skin == CelestialDischargeHash)
            return [$"{mtx}celestial2/{element}_discharge_core.ao"];
        if (skin == FlareDischargeHash)
        {
            string folder = element == "cold" ? "ice" : element;
            return [$"{mtx}solar_flare/{folder}/solarflare_{folder}.ao", $"{mtx}solar_flare/{folder}/dischargeshockwave.ao"];
        }
        return element switch
        {
            "fire" => [$"{fx}discharge_core.ao", $"{fx}discharge_wave.ao"],
            "cold" => [$"{fx}discharge_core_ice.ao", $"{fx}ice/discharge_ice_wave.ao"],
            _ => [$"{fx}discharge_core_lightning.ao", $"{fx}lightning/discharge_lightning_wave.ao"],
        };
    }
}
