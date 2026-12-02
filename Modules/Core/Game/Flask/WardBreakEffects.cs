using System.Text.Json;
using GameServer.Core;


public static class WardBreakEffects
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadWardBreakEffectsData()
    {
        adrenaline = LoadAdrenaline();
    }

    public const uint AdrenalineSource = Stat.GainAdrenalineWhenWardBreaksMs;
    public const uint StunRecoverySource = Stat.RegeneratePctLifeOver1SecondWhenStunned;
    public const ushort AdrenalineDefinition = 1090, WardBrokenDefinition = 1878;
    static IReadOnlyDictionary<uint, int> adrenaline = default!;

    static IReadOnlyDictionary<uint, int> LoadAdrenaline()
    {
        var templates = ClientTables.Table("BuffTemplates");
        var definitions = ClientTables.Table("BuffDefinitions");
        var template = templates[503];
        if (template.Int("BuffDefinitionsKey") != AdrenalineDefinition)
            throw new InvalidDataException("Target Adrenaline template mismatch");
        var definition = definitions[AdrenalineDefinition];
        return definition.Ints("StatsKeys").Select(k => (uint)(k + 1))
            .Zip(template.Ints("Buff_StatValues"))
            .ToDictionary(p => p.First, p => p.Second);
    }
    public static IReadOnlyDictionary<uint, int> AdrenalineStats => adrenaline;

    static readonly string[] DistanceInput = ["distance"];
    static int _distanceFormulaVersion = -1;
    static Formula? _farShotFormula, _pointBlankFormula;

    static void RefreshDistanceFormulas()
    {
        int version = Quantities.Version;
        if (version == _distanceFormulaVersion) return;
        _farShotFormula = Quantities.For("projectile_far_shot_multiplier", DistanceInput, inDoubles: true);
        _pointBlankFormula = Quantities.For("projectile_point_blank_multiplier", DistanceInput, inDoubles: true);
        _distanceFormulaVersion = version;
    }

    // PoB CalcOffence 16de4b8: attack-projectile Far Shot ramp, in the server's combat-distance units.
    // Use cumulative projectile travel, never the owner's live distance; spells and melee never use this ramp.
    public static double FarShot(double distance)
    {
        RefreshDistanceFormulas();
        double code = distance <= 10 ? .8 : distance < 25
            ? .8 + (distance - 10) * .2 / 15 : distance < 70 ? 1 + (distance - 25) * .6 / 45 : 1.6;
        return _farShotFormula is { } f ? Quantities.RunDouble(f, code, [distance]) : code;
    }

    // PoB CalcOffence: the Point Blank keystone's 30% more, ramped {{10,1},{35,0},{120,-1}} over the same travel; it
    // multiplies with Far Shot when both apply.
    public static double PointBlank(double distance)
    {
        RefreshDistanceFormulas();
        double code = distance <= 10 ? 1.3 : distance < 35
            ? 1.3 - (distance - 10) * .3 / 25 : distance < 120 ? 1 - (distance - 35) * .3 / 85 : .7;
        return _pointBlankFormula is { } f ? Quantities.RunDouble(f, code, [distance]) : code;
    }

    public static int RangedPhysical(int mitigated, bool rangedAttack, Func<uint, int> get) =>
        rangedAttack ? (int)Math.Clamp((long)mitigated + get(Stat.PhysicalRangedAttackDamageTakenPlus), 0, int.MaxValue)
            : mitigated;
}
