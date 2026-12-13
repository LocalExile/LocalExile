using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static async Task DoubleSlash(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double start, double duration, (int X, int Y) aim, ushort sequence)
    {
        const string art = "Metadata/Effects/Spells/monsters_effects/BoneStalker/double_slash/shockwave/rig.ao";
        var clip = monster.Variety is { } variety ? SkillsFor(player).MonsterContact(variety.Id, "DoubleSlash", sequence) : null;
        // The two trail activations provide timings if the contact corpus has no keys for this action.
        double clipLength = clip is { LengthMs: > 1290 } ? clip.LengthMs / 1000d : 1.5;
        var area = player.Area;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, monster, action);
        for (int slash = 0; slash < 2; slash++)
        {
            double contact = clip?.ContactFractionAt(slash) ?? (slash == 0 ? .737076 : 1.184970) / clipLength;
            if (!await WaitMonsterActionTime(player, id, monster, action, start + duration * contact)) return;
            var at = monster.Walk.Position(AreaTime(player));
            var forward = GroundSlamWave.Direction(at, aim);
            double reach = Math.Max(attack.Range, 14) * monster.Effects.AreaScaleFactor;
            uint visual = player.TakeObjectId();
            var effect = new EffectObject(at.X, at.Y, art)
            {
                Rotation = (float)Math.Atan2(forward.Y, forward.X),
                Flags0 = EffectObject.FixedRotation, AnimatedFlags = 8, AnimationId = (uint)(slash + 1),
            };
            await SendWorldCreate(player, visual, () => InstanceEntities.CreateObject(visual,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
                ServerTrace.Combat ? $"Double Slash {slash + 1} from {at} towards {aim}" : null, wake: true, awaitBirth: false);
            SendAfter(player, .6, () => ReferenceEquals(player.Area, area)
                ? SendWorldRemoval(player, visual, null) : Task.CompletedTask);
            await Task.WhenAll(player.Instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .Where(peer => ReferenceEquals(peer.Area, area)).Select(peer => ArenaHazards.Hit(peer, id, monster, attack,
                target =>
                {
                    double dx = target.X - at.X, dy = target.Y - at.Y;
                    return dx * forward.X + dy * forward.Y >= 0 && dx * dx + dy * dy <= reach * reach;
                }, Current)));
        }
    }
}
