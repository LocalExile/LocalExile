using GameServer.Core;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // An unshaped ranged spell would use the ordinary hidden-arrow hit test.
    // Take ownership only after the AI admits a member's actual cast.
    internal static bool OwnContact(Player player, uint id, SpawnedMonster body, MonsterAttack attack)
    {
        if (attack.Effect != 8533 || body.Variety is not { Row: 7394 } variety || body.LifePhases == null
            || body.SwingGeneration is not int action || action != body.ActionGeneration) return false;
        double start = body.SwingOrderedAt, duration = body.BusyUntil - start - player.LockstepActionTail;
        var catalog = SkillsFor(player);
        if (duration <= 0 || !double.IsFinite(duration)
            || catalog.MonsterContact(variety.Id, "SpellProjectileCold", body.Sequence)?.ContactFraction is not double contact)
            return false;
        var shape = Geometry(catalog, attack.Effect.Value);
        var from = body.Walk.Position(start);
        var aim = player.Walk.Position(start);
        var instance = player.Instance;
        double due = start + duration * contact + shape.Int("__col3") / 1000d;
        SendAfter(player, Math.Max(0, due - AreaTime(player)), async () =>
        {
            if (!ReferenceEquals(player.Instance, instance) || !MonsterActionCurrent(player, id, body, action)) return;
            int length = (int)(shape.Int("__col6") * body.Effects.AreaScaleFactor);
            int width = (int)(shape.Int("__col7") * body.Effects.AreaScaleFactor);
            foreach (var peer in Clients(player))
                await ArenaHazards.Hit(peer, id, body, attack with { AreaRadius = width / 2d },
                    pos => InWave(from, aim, pos, length, width),
                    () => !body.Dead && body.ActionGeneration == action && body.Hostile && ReferenceEquals(peer.Instance, instance));
        });
        return true;
    }
}
