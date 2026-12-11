using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort FallenSpectreBuff = 62;
    const string FallenSpectreArt = "Metadata/Monsters/DisabledSpectre/DisabledSpectre.ao";
    static readonly RuleTable<Player, Dictionary<uint, uint>> FallenSpectreVisuals = new();

    static void ShowFallenSpectreLocked(Player player, GolemState.Golem spectre, double now)
    {
        var visuals = FallenSpectreVisuals.GetOrCreateValue(player);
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
        if (!FallenSpectreVisuals.TryGetValue(player, out var visuals) || !visuals.Remove(spectre, out uint effectId)) return;
        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(effectId), "fallen spectre orb removed",
            WorldId: effectId, RemovesObject: true));
        if (visuals.Count == 0)
        {
            player.Area.Buffs.Clear(player.Id, FallenSpectreBuff, player.Id);
            FallenSpectreVisuals.Remove(player);
        }
        else player.Area.Buffs.Set(player.Id, new(FallenSpectreBuff, player.Id, Stacks: (ushort)visuals.Count));
    }
}
