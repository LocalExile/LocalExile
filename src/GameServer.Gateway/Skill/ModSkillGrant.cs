using System.Collections.Immutable;
using GameServer.Core.Protocol.Instance;

[Flags]
public enum ModSkillFlags { None = 0, GroundPlaceable = 1, HiddenFromBar = 2 }

/// <summary>A virtual skill. Owner comes from the subscription. SourceKey must be stable and unique per owner.</summary>
public sealed record ModSkillGrant(string Owner, string SourceKey, string EffectId, int Level = 1, int Quality = 0,
    IReadOnlyList<string>? LinkedSupportEffectIds = null, IReadOnlyDictionary<uint, int>? ExtraStats = null,
    ModSkillFlags SkillFlags = ModSkillFlags.None, ushort? OverrideSkillId = null, int? SlotHint = null,
    bool AllowItemSupports = false, int? CooldownMs = null, int? ManaCostOverride = null)
{
    static string ValidOwner(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        return owner;
    }

    public string Owner { get; init => field = ValidOwner(value); } = ValidOwner(Owner);
    public bool IgnoreRequirements { get; init; }
    public IReadOnlyList<string>? LinkedSupportEffectIds { get; init => field = value?.ToImmutableArray(); }
        = LinkedSupportEffectIds?.ToImmutableArray();
    public IReadOnlyDictionary<uint, int>? ExtraStats { get; init => field = value?.ToImmutableDictionary(); }
        = ExtraStats?.ToImmutableDictionary();
    public GrantedSkill? Legacy { get; internal init; }
    public long Registration { get; internal init; }
    public string Binding => $"Mod/{Uri.EscapeDataString(Owner)}/{Uri.EscapeDataString(SourceKey)}/{Uri.EscapeDataString(EffectId)}";
}
