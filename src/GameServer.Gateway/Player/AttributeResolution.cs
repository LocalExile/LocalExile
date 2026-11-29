using System.Collections.Immutable;

/// <summary>The class's innate attributes, the debug attribute bonus and wide active-source totals.
/// The raw keys retain single, paired and all-attribute modifiers separately, before ordinary scaling.</summary>
public readonly record struct AttributeResolutionInput(
    (int Strength, int Dexterity, int Intelligence) ClassAttributes, int GodBonus,
    IReadOnlyDictionary<uint, long> Raw);

/// <summary>Attributes for stat calculations, attributes available for item and gem requirements,
/// and additional stats to add once after the active equipment set has settled.</summary>
public sealed record AttributeResolution(
    (int Strength, int Dexterity, int Intelligence) Actual,
    (int Strength, int Dexterity, int Intelligence) Requirements,
    ImmutableDictionary<uint, int>? AdditionalStats = null);

/// <summary>Declare other raw stat keys read by the rule. The resolver may call it for several candidate
/// equipment sets from the same build. Use the supplied inputs only, and return null to defer.</summary>
public sealed record AttributeResolutionRule(ImmutableHashSet<uint> AdditionalInputKeys,
    Func<AttributeResolutionInput, AttributeResolution?> Resolve);
