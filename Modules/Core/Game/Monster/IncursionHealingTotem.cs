using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int ArchitectTotems = 3471, ArchitectHealingBeam = 9582;

    // A healing totem follows its summoner even when no hostile target is in attack range.
    static void StartArchitectHealingBeam(Player player, uint id, SpawnedMonster totem, uint ownerId, SpawnedMonster owner)
    {
        const ushort beamRow = 91; // MiscBeams.ArchitectHealingTotemBeam
        const double reach = 55;
        int rate = GolemData.Skill(SkillsFor(player), ArchitectHealingBeam, totem.Level).Stats
            .GetValueOrDefault(Stat.LifeRegenerationRatePerMinutePct);
        if (rate <= 0) return;
        var area = player.Area;
        var frames = player.Frames;
        uint beamId = 0;
        double carry = 0;
        SendAfter(player, .2, Tick);

        async Task Tick()
        {
            var viewer = frames.Players().FirstOrDefault(p => ReferenceEquals(p.Area, area) && !p.Closed && !p.LeavingArea);
            if (viewer is null) return;
            bool Present() => MonsterPresent(viewer, id, totem) && MonsterSummonerCurrentLocked(viewer, ownerId, owner);
            double now = AreaTime(viewer);
            var from = totem.Walk.Position(now);
            var to = owner.Walk.Position(now);
            if (!Present() || owner.Life >= owner.MaxLife || ArenaHazards.Distance(from, to) > reach)
            {
                if (beamId != 0) await SendWorldRemoval(viewer, beamId);
                beamId = 0;
                if (Present()) SendAfter(viewer, .2, Tick);
                return;
            }
            if (beamId == 0)
            {
                uint effectId = viewer.TakeObjectId();
                var beam = new BeamEffectObject(from.X, from.Y, id, to.X * BeamEffectObject.WorldPerCell,
                    to.Y * BeamEffectObject.WorldPerCell, ownerId, beamRow);
                if (await SendWorldCreate(viewer, effectId, () => InstanceEntities.CreateObject(effectId,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), null, still: Present, awaitBirth: false))
                    beamId = effectId;
            }
            await SendWorldRecord(viewer, ownerId, [], null, atGate: () =>
            {
                if (!Present() || owner.Life >= owner.MaxLife) return null;
                carry += owner.MaxLife * (rate / 6000d) * .2;
                uint restored = (uint)Math.Min(owner.MaxLife - owner.Life, Math.Floor(carry));
                if (restored == 0) return null;
                owner.Life += restored;
                carry -= restored;
                return InstanceProtocol.LifeUpdate(ownerId, owner.Life);
            });
            SendAfter(viewer, .2, Tick);
        }
    }
}
