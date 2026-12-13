using GameServer.Core.Projectiles;

/// <summary>Clip-owned attacks of Gravicius and Thane Jorgin.</summary>
internal static class BetrayalCombatCues
{
    const string BetrayalFolder = "Metadata/Monsters/LeagueBetrayal/";
    const int GraviciusCombo = 7965, GraviciusThrow = 9024, GraviciusSlam = 9162;
    const int ThaneCombo1 = 7958, ThaneCombo2 = 7959, ThaneCleave = 1779, ThaneMortar = 9985;
    const int ThaneStep = 9755, ThaneMortarHole = 9210;

    static bool IsGravicius(MonsterCatalog.Variety? variety) =>
        variety?.Id is BetrayalFolder + "BetrayalGravicius" or BetrayalFolder + "StandaloneGravicius";

    static bool IsThane(MonsterCatalog.Variety? variety) =>
        variety?.Id is BetrayalFolder + "BetrayalThane" or BetrayalFolder + "StandaloneThane";

    internal static bool IsStandaloneForbidden(MonsterCatalog.Variety? variety, int? effect) =>
        (effect is GraviciusThrow or GraviciusSlam && IsGravicius(variety))
        || (effect is ThaneCleave or ThaneMortar or ThaneStep or ThaneMortarHole && IsThane(variety));

    internal static int? ClipChild(MonsterCatalog.Variety variety, int parent, string cue) => parent switch
    {
        GraviciusCombo when IsGravicius(variety) => cue switch
        {
            "contact" => GraviciusSlam,
            "throw" => GraviciusThrow,
            _ => null,
        },
        ThaneCombo1 when IsThane(variety) && cue == "cleave_shot" => ThaneCleave,
        ThaneCombo2 when IsThane(variety) && MortarIndex(cue) > 0 => ThaneMortar,
        _ => null,
    };

    static int MortarIndex(string cue) =>
        cue.StartsWith("mortar", StringComparison.Ordinal)
        && int.TryParse(cue.AsSpan("mortar".Length), out int index) && index is >= 1 and <= 12 ? index : 0;

    internal static (int X, int Y)? ThaneMortarAim(SkillCatalog catalog, MonsterCatalog.Variety? variety, byte level,
        uint owner, ushort sequence, MonsterComboStep step, (int X, int Y) actor, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (step.ChildEffect != ThaneMortar || !IsThane(variety) || step.Point is null || MortarIndex(step.EventName) is not (> 0 and var index))
            return null;
        if (Game.NativeMonsterSkillStats(catalog, ThaneMortar, level) is not { } stats) return null;
        int distance = stats.GetValueOrDefault(Stat.MortarProjectileDistanceOverride);
        if (distance <= 0 || aim == actor) return null;
        int spread = Math.Max(0, stats.GetValueOrDefault(Stat.ProjectileSpreadRadius));
        var contact = new ProjectileVector(origin.X, origin.Y);
        // The exported clip provides all twelve positions. Use the shared cast bearing when the individual
        // contact directions are unavailable, so the native distance and scatter retain those offsets.
        var direction = new ProjectileVector(aim.X - actor.X, aim.Y - actor.Y).Unit;
        var target = contact + direction * distance;
        target = new(Math.Floor(target.X + .5), Math.Floor(target.Y + .5));
        target = Game.MonsterMortarTarget(contact, contact, target, minimumRange: 0, spread, sequence, owner, index - 1);
        return ((int)target.X, (int)target.Y);
    }
}
