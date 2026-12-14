using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    static async Task SolarCannon(Player player, uint id, SpawnedMonster caster, MonsterAttack attack,
        int action, double startedAt, double duration, (int X, int Y) aim, ushort sequence)
    {
        const string path = "Metadata/Effects/Spells/monsters_effects/act8/Special_Beam_Cannon/fire/";
        const double beamContact = .598517;
        var area = player.Area;
        double hitAt = startedAt + duration;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, caster, action);

        async Task Show(string art, double seconds)
        {
            if (!Current()) return;
            uint visual = player.TakeObjectId();
            var effect = new EffectObject(aim.X, aim.Y, path + art);
            await SendWorldCreate(player, visual, () => InstanceEntities.CreateObject(visual,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()), null, wake: true, awaitBirth: false);
            SendAfter(player, seconds, () => ReferenceEquals(player.Area, area)
                ? SendWorldRemoval(player, visual, null) : Task.CompletedTask);
        }

        double beamLead = duration * beamContact / 2.5;
        await Show("marker.ao", Math.Max(.1, hitAt - AreaTime(player)));
        if (!await WaitMonsterActionTime(player, id, caster, action, hitAt - beamLead)) return;
        await Show("fire_beam.ao", beamLead + .5);
        if (!await WaitMonsterActionTime(player, id, caster, action, hitAt)) return;
        await Show("firebeamnova.ao", 1);
        double radius = 14 * caster.Effects.AreaScaleFactor;
        foreach (var peer in player.Instance.Presence.PlayersExcept(player.Id).Prepend(player))
            if (ReferenceEquals(peer.Area, area))
                await MonsterDetachedAreaHit(peer, id, caster, attack, aim, radius, sequence, Current);
    }
}
