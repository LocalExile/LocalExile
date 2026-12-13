using GameServer.Core;
/// <summary>Bladefall of Trarthus (BladefallAltZ): an instant toggle that rains a volley around the player every
/// <c>bladefall_volley_frequency_ms</c> while it spends mana. That stat is virtual: the client reads it but does not derive
/// it from a network stat snapshot, so without it the interval was 0 and the client hung on the first use (#584). The
/// game module runs the toggle (BladefallTrarthus.cs).</summary>
public static class BladefallVolleys
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadGameData()
    {
        BuffRows = LoadBuffRows();
    }

    public const string EffectId = "BladefallAltZ";
    /// <summary>skill_cost_over_time: its GrantedStats are the spent-per-minute stats, set on the player while it lasts.</summary>
    public const string CostBuff = "skill_cost_over_time";
    /// <summary>righteous_blades: the buff icon and its BuffVisuals (the blades raining around the player).</summary>
    public const string BladesBuff = "righteous_blades";
    /// <summary>The blade a volley leaves where it fell (MiscAnimated BladefallGroundBladeAudio), as Bladefall's.</summary>
    public const string GroundBlade = "Metadata/MiscellaneousObjects/GroundBlade";
    public const string GroundBladeArt = "BladefallGroundBladeAudio";
    /// <summary>The blade the client draws for a worn skill effect (MiscAnimatedArtVariations; its variant 0 is the
    /// object type's own blade_fell.ao): 3999 default, 3992 Gold, 3991 Red, 3993-3996 Sawblade, 4042 Illusionist,
    /// 5721 Void Emperor. These rows draw the blade without its sound.</summary>
    public const string GroundBladeArtTable = "bladefall_ground_blade";
    /// <summary>The same blades' sound, sent beside the art as an object of its own (MiscAnimatedArtVariations):
    /// 7781 default, 7776 Gold, 7775 Red, 7777-7780 Sawblade, 7782 Illusionist, 7783 Void Emperor.</summary>
    public const string GroundBladeSoundTable = "bladefall_ground_blade_audio";

    static readonly string[] s_bladefallVolleyFrequencyMsInputs = ["base_ms", "inc_per_100", "max_mana"];
    static readonly string[] s_bladefallManaPerMinuteInputs = ["pct_per_min", "max_mana"];

    /// <summary>The volley interval: the gem's base interval, faster by its increase per whole 100 maximum mana (PoB:
    /// base / (1 + increase)).</summary>
    public static int FrequencyMs(int baseMs, int increasePer100Mana, long maximumMana)
    {
        long percent = Math.Max(1, 100 + increasePer100Mana * Math.Max(0, maximumMana / 100));
        int code = baseMs <= 0 ? 0 : (int)Math.Clamp(baseMs * 100L / percent, 1, int.MaxValue);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("bladefall_volley_frequency_ms", code, s_bladefallVolleyFrequencyMsInputs,
                [baseMs, increasePer100Mana, maximumMana]), 0, int.MaxValue);
    }

    /// <summary>The mana it spends per minute: <c>base_mana_cost_%_per_minute</c> (CostTypes 9) of maximum mana. The
    /// original server set <c>mana_spent_per_minute</c> 2073 at 691 maximum mana for the gem's 300.</summary>
    public static int ManaPerMinute(int percentPerMinute, long maximumMana)
    {
        int code = percentPerMinute <= 0 || maximumMana <= 0 ? 0 : (int)Math.Min(int.MaxValue, maximumMana * percentPerMinute / 100);
        return !Quantities.HasOverrides ? code
            : (int)Math.Clamp(Quantities.OfDouble("bladefall_mana_per_minute", code, s_bladefallManaPerMinuteInputs,
                [percentPerMinute, maximumMana]), 0, int.MaxValue);
    }

    /// <summary>The BuffDefinitions row of <see cref="CostBuff"/> or <see cref="BladesBuff"/>, or null without the table.</summary>
    public static ushort? BuffRow(string id) => BuffRows.TryGetValue(id, out ushort row) ? row : null;

    static Dictionary<string, ushort> BuffRows = default!;

    static Dictionary<string, ushort> LoadBuffRows()
    {
        var rows = new Dictionary<string, ushort>(StringComparer.Ordinal);
        if (!ClientTables.Has("BuffDefinitions")) return rows;
        var table = ClientTables.Table("BuffDefinitions");
        int row = 0;
        foreach (var buff in table)
        {
            if (buff.Text("Id") is { } id and (CostBuff or BladesBuff)) rows.TryAdd(id, (ushort)row);
            row++;
        }
        return rows;
    }
}
