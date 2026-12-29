using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    public static bool OwnHideout(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null) return false;
        if (IsGuildHideoutInstance(player))
            return !player.Character.Ssf
                && (!GameEvents.GuildStorageKey.Any || SameGuildHideoutOwner(player))
                && GameEvents.CanManageGuildStash(player);
        return player.InstanceOwner is null
            || string.Equals(player.InstanceOwner, CharacterName(player), StringComparison.OrdinalIgnoreCase)
            || player.Character.Account is not null && string.Equals(HideoutAccount(player, true), player.Character.Account, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<string, HideoutPlacement>? SavedHideoutPlacements(Player player) =>
        SharedHideout(player, instanceOwner: true) is { } shared
            ? shared.Placements.GetValueOrDefault(player.Layout.Id)
            : CharacterSaves.Load(player.InstanceOwner ?? CharacterName(player))?.HideoutPlacements?.GetValueOrDefault(player.Layout.Id);

    public static WaypointObject ApplyHideoutWaypointAppearance(Player player, WaypointObject waypoint)
    {
        if (SavedHideoutAppearances(player)?.GetValueOrDefault("waypoint") is not { } app) return waypoint;
        uint hash = waypoint.Hideout?.Hash ?? HideoutCatalog.FixedBaseHash("Waypoint") ?? 0u;
        byte variation = HideoutCatalog.ClampVariation(hash, app.Variation);
        string? model = HideoutCatalog.ModelForVariation(hash, variation) ?? waypoint.Model;
        var hd = waypoint.Hideout is { } existing
            ? existing with { Variation = variation }
            : new HideoutDoodad(hash, variation);
        return waypoint with { Model = model, Hideout = hd, Mirrored = app.Mirrored };
    }

    public static void PrepareHideoutWaypoint(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is null || player.Layout.Waypoint is not { } waypoint) return;
        if (SavedHideoutPlacements(player)?.GetValueOrDefault("waypoint") is { } p)
            player.MoveWaypoint(waypoint = waypoint with { GridX = p.X, GridY = p.Y, Rotation = p.Rotation });
        var styled = ApplyHideoutWaypointAppearance(player, waypoint);
        if (!ReferenceEquals(styled, waypoint))
            player.MoveWaypoint(waypoint = styled);
        // Portal returns arrive at their recorded cell beside the map device (ArriveAt); logins and waypoint/command warps start at the waypoint.
        if (player.ArriveAt is null)
            player.Use(player.Layout with { SpawnX = waypoint.GridX, SpawnY = waypoint.GridY });
        player.HideoutEditor.Register(WaypointCatalog.ObjectId, "waypoint", waypoint.GridX, waypoint.GridY,
            waypoint.Rotation, -1);
    }

    /// <summary>Persists and exports the current hideout layout (S→C 0x0213) for /save_hideout (C→S 0x16 command 50 or chat).</summary>
    public static async Task SaveHideoutLayout(Player player)
    {
        if (!OwnHideout(player) || HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout)
        {
            await player.Commands!.Reply("You must be in your own hideout to save its layout.");
            return;
        }
        var (name, placements, decorations, statues, music) = HideoutLayoutSummary(player);
        var layout = BuildExportHideoutLayout(player, hideout, music);
        await Send(player, InstanceHideoutEditing.EncodeLayout(layout),
            $"0x0213 hideout layout export \"{name}\" ({layout.Doodads.Count} doodad(s), music 0x{layout.MusicHash:x4})");
        string musicNote = music is ushort row && HideoutCatalog.HideoutMusicName(row) is { } track ? $", music: {track}" : "";
        Console.WriteLine($"[gateway] {player.Connection.Remote} /save_hideout {name}: {placements} placement(s), {decorations} decoration(s), {statues} statue(s){musicNote}");
        await player.Commands!.Reply($"Hideout \"{name}\" layout saved ({placements} placement(s), {decorations} decoration(s), {statues} statue(s){musicNote}).");
    }

    static InstanceHideoutEditing.Layout BuildExportHideoutLayout(Player player, HideoutCatalog.Hideout hideout, ushort? musicRow)
    {
        var doodads = new List<InstanceHideoutEditing.LayoutDoodad>();
        var savedPositions = SavedHideoutPlacements(player);
        var savedAppearances = SavedHideoutAppearances(player);
        void AddFunctional(string key, HideoutCatalog.Doodad? template, int x, int y, float rotation,
            byte? variationOverride = null, bool? mirroredOverride = null)
        {
            if (template is null || template.Hash == 0) return;
            if (savedPositions?.TryGetValue(key, out var p) == true) (x, y, rotation) = (p.X, p.Y, p.Rotation);
            var app = savedAppearances?.GetValueOrDefault(key);
            byte variation = variationOverride ?? app?.Variation ?? (byte)Math.Clamp(template.Variation, 0, 0x7f);
            bool mirrored = mirroredOverride ?? app?.Mirrored ?? false;
            doodads.Add(new(template.Hash, (ushort)Math.Clamp(x, 0, ushort.MaxValue),
                (ushort)Math.Clamp(y, 0, ushort.MaxValue),
                InstanceHideoutEditing.EncodeRotation(rotation),
                InstanceHideoutEditing.PackFv((byte)Math.Clamp((int)variation, 0, 0x7f), mirrored)));
        }
        if (hideout.First(WaypointObject.MetadataPath) is { } wp)
            AddFunctional("waypoint", wp, player.Layout.Waypoint?.GridX ?? wp.X,
                player.Layout.Waypoint?.GridY ?? wp.Y, player.Layout.Waypoint?.Rotation ?? wp.Rotation);
        if (HideoutFurniture(player) is { } scene)
        {
            var guildTemplate = hideout.First(StashObject.GuildMetadataPath);
            AddFunctional("stash", scene.Stash, scene.Stash.X, scene.Stash.Y, scene.Stash.Rotation);
            AddFunctional("guild-stash", guildTemplate, scene.Guild.X, scene.Guild.Y, guildTemplate?.Rotation ?? 0f);
            AddFunctional("bench", scene.Bench, scene.Bench.X, scene.Bench.Y, scene.Bench.Rotation);
            AddFunctional("map-device", scene.Device, scene.Device.X, scene.Device.Y, scene.Device.Rotation,
                variationOverride: (byte)Math.Clamp(scene.Device.Variation, 0, 0x7f),
                mirroredOverride: scene.Device.Mirrored);
        }
        foreach (var deco in AccountHideoutDecorations(player))
        {
            doodads.Add(new(deco.Hash, (ushort)Math.Clamp(deco.X, 0, ushort.MaxValue),
                (ushort)Math.Clamp(deco.Y, 0, ushort.MaxValue),
                InstanceHideoutEditing.EncodeRotation(deco.Rotation),
                InstanceHideoutEditing.PackFv(deco.Variation, deco.Mirrored)));
        }
        ushort musicHash = musicRow is ushort row ? HideoutCatalog.HideoutMusicHash(row) : (ushort)0;
        return new(hideout.Hash16, musicHash, 0, doodads);
    }
}
