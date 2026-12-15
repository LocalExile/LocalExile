using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort FallenSpectreBuff = 62;
    const string FallenSpectreArt = "Metadata/Monsters/DisabledSpectre/DisabledSpectre.ao";

    static void ShowFallenSpectreLocked(Player player, GolemState.Golem spectre, double now)
    {
        var visuals = player.Summons.FallenSpectreVisuals;
        if (visuals.ContainsKey(spectre.Id)) return;
        uint effectId = player.TakeObjectId();
        visuals.Add(spectre.Id, effectId);
        player.TrackProjectileObject(effectId);
        var at = player.Walk.Position(now);
        // Ride the owner so the orb follows the same predicted movement on each client.
        var effect = new EffectObject(at.X, at.Y, FallenSpectreArt) { Parent = player.Id, Awake = true };
        player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(effectId,
            InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
            "fallen spectre orb", WorldId: effectId, CreatesObject: true));
        player.Area.Buffs.Set(player.Id, new(FallenSpectreBuff, player.Id, Stacks: (ushort)visuals.Count));
    }

    static void RemoveFallenSpectreVisualLocked(Player player, uint spectre)
    {
        var visuals = player.Summons.FallenSpectreVisuals;
        if (!visuals.Remove(spectre, out uint effectId)) return;
        if (player.Closed || player.LeavingArea)
            ClearLeavingFallenSpectreVisualLocked(player, effectId);
        else
            // MinionOutcomes untracks effectId at the SendWorldRemoval gate; keep it tracked until then so an
            // intervening area transfer still removes the orb from the old area.
            player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(effectId), "fallen spectre orb removed",
                WorldId: effectId, RemovesObject: true));
        if (visuals.Count == 0)
            player.Area.Buffs.Clear(player.Id, FallenSpectreBuff, player.Id);
        else
            player.Area.Buffs.Set(player.Id, new(FallenSpectreBuff, player.Id, Stacks: (ushort)visuals.Count));
    }

    static void ClearLeavingFallenSpectreVisualsLocked(Player left)
    {
        var visuals = left.Summons.FallenSpectreVisuals;
        if (visuals.Count == 0) return;
        foreach (uint effectId in visuals.Values)
            ClearLeavingFallenSpectreVisualLocked(left, effectId);
        visuals.Clear();
        left.Area?.Buffs.Clear(left.Id, FallenSpectreBuff, left.Id);
    }

    static void ClearLeavingFallenSpectreVisualLocked(Player player, uint effectId)
    {
        // Area transfers already swept ProjectileObjects via SendWorldRemoval; only still-tracked objects
        // (such as a disconnect without TryBeginAreaChange) still need shared removal.
        if (!player.UntrackProjectileObject(effectId) || player.Area is not { } area) return;
        var remove = InstanceProtocol.RemoveObject(effectId);
        if (area.Owned)
            area.Delta.Add(effectId, remove, "fallen spectre orb removed", AreaDelta.Kind.Remove, except: player);
        else
            area.Objects.RecordDirect(effectId, remove, AreaDelta.Kind.Remove, player);
    }
}
