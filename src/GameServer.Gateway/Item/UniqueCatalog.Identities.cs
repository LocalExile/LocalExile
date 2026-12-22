using GameServer.Core;

public sealed partial class UniqueCatalog
{
    public sealed partial record Definition
    {
        public string? VisualIdentityId { get; init; }
    }

    UniqueName? Identity(Definition definition, ItemCatalog.BaseType? baseType = null) =>
        IdentityWithOverlays(definition, baseType, CurrentSnapshot().OverlayNames);
}
