using GameServer.Core.Protocol.Instance;
using static GeneralAdusBasiliskEncounters;

public static partial class Game
{
    internal static bool SulphurGorgonGaze(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 6152 && effect == BasiliskGaze;

    static async Task RunSulphurGorgonGaze(Player player, uint id, SpawnedMonster boss, int action,
        (int X, int Y) origin, (int X, int Y) aim, double start, double seconds)
    {
        var area = player.Area;
        var frames = player.Frames;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, boss, action);
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        double contact = start + .27 * seconds;
        var telegraph = new List<CampaignBossHelpers.TimedEffect>();
        var front = CampaignBossHelpers.RingSpot(player, origin, facing, 14);
        await CampaignBossHelpers.SpawnTimedEffect(player, telegraph, front, StoneGazeArt, contact,
            scale: 1.4f, rotation: (float)(facing + Math.PI / 2));
        uint beamId = 0;
        try
        {
            if (!await WaitMonsterActionTime(player, id, boss, action, contact)) return;
            var to = (X: origin.X + StoneGazeRange * Math.Cos(facing), Y: origin.Y + StoneGazeRange * Math.Sin(facing));
            var beam = new BeamEffectObject(origin.X, origin.Y, 0, (float)(to.X * BeamEffectObject.WorldPerCell),
                (float)(to.Y * BeamEffectObject.WorldPerCell), 0, 64);
            uint effectId = player.TakeObjectId();
            if (await SendWorldCreate(player, effectId, () => InstanceEntities.CreateObject(effectId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()),
                "[Gorgon] Stone Gaze", Current, awaitBirth: false)) beamId = effectId;

            double now = AreaTime(player);
            foreach (var peer in frames.Players())
            {
                if (!Current()) break;
                if (ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea && !peer.Paused
                    && peer.PlayerLife > 0 && !InGracePeriod(peer) && InStoneGaze(peer.Walk.Position(now), origin, facing))
                    await ApplyStoneGaze(peer, id);
            }
            await WaitMonsterActionTime(player, id, boss, action, Math.Min(start + seconds, contact + .8));
        }
        finally
        {
            var runner = frames.Players().FirstOrDefault(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea);
            if (runner is not null)
            {
                await CampaignBossHelpers.ClearAllEffects(runner, telegraph);
                if (beamId != 0) await SendWorldRemoval(runner, beamId, null);
            }
        }
    }
}
