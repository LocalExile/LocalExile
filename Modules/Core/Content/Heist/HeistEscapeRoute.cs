using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Heist;

// The wing's escape route is its HeistEscapeRouteLabel ladder (HeistGeneration's teleport pads). Retail draws it on the
// minimap with MinimapIcons HeistEscapeRoute (a ladder), the icon of EscapeRouteMarker.ot; that type is in no client
// register, so the ladder transition itself takes the icon as an override instead of its AreaTransition arrow.
static class HeistEscapeRoute
{
    const string LabelKey = "HeistEscapeRouteLabel";
    const string IconId = "HeistEscapeRoute";
    // Metadata/MiscellaneousObjects/AreaTransition.ot: Positioned, BaseEvents, Animated, AreaTransition, Stats,
    // ObjectMagicProperties, MinimapIcon (6), InteractionAction.
    const byte MinimapIconComponent = 6;

    // The override names the MinimapIcons row + 1, as monsters' does (row 539 drew HeistDisplayCase, row 538, in the client).
    static readonly Lazy<int> IconRow = new(() =>
        ClientTables.Table("MinimapIcons").Where(r => r.Text("Id") == IconId).Select(r => r.Index).DefaultIfEmpty(-1).First());

    // Sent on every entry: the client rebuilds the area's transitions on each load and the area keeps no record of the
    // override to replay, so a player coming back into the same wing needs it again.
    public static async Task Show(Player p)
    {
        if (!HeistTables.IsMissionArea(p.Layout.Id, p.Layout.Hash) || IconRow.Value < 0 || AreaTransitionCatalog.LabelHash(LabelKey) is not { } label) return;
        var previous = Program.ViewOf.Value;
        Program.ViewOf.Value = p;
        try
        {
            foreach (var (id, gate) in p.Layout.AreaTransitions)
            {
                if (gate.Label != label) continue;
                ushort icon = (ushort)(IconRow.Value + 1);
                await SendWorldRecord(p, id, InstanceEntities.ComponentUpdate(id, MinimapIconComponent,
                    [0x01, (byte)icon, (byte)(icon >> 8)]), $"Heist escape route 0x{id:x} minimap icon {IconId}");
            }
        }
        finally { Program.ViewOf.Value = previous; }
    }
}
