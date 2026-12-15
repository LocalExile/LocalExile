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
        var instance = player.Instance;
        StagedAttack? visual = null;
        double carry = 0;
        StagedAttack.After(player, .2, Tick);

        async Task Tick()
        {
            if (StagedAttack.Viewer(player, instance, area) is not { } viewer)
            {
                visual?.Dispose();
                return;
            }
            bool Present() => MonsterPresent(viewer, id, totem) && MonsterSummonerCurrentLocked(viewer, ownerId, owner)
                && AreaTime(viewer) < totem.ExpiresAt;
            bool CanHeal() => Present() && owner.Life < owner.MaxLife && AreaTime(viewer) >= totem.FlinchUntil
                && MonsterActionFactor(totem, AreaTime(viewer)) > 0
                && ArenaHazards.Distance(totem.Walk.Position(AreaTime(viewer)), owner.Walk.Position(AreaTime(viewer))) <= reach;
            if (!CanHeal())
            {
                visual?.Dispose();
                visual = null;
                if (Present()) StagedAttack.After(viewer, .2, Tick);
                return;
            }
            if (visual is null)
            {
                double now = AreaTime(viewer);
                var from = totem.Walk.Position(now);
                var to = owner.Walk.Position(now);
                uint effectId = viewer.TakeObjectId();
                var beam = new BeamEffectObject(from.X, from.Y, id, to.X * BeamEffectObject.WorldPerCell,
                    to.Y * BeamEffectObject.WorldPerCell, ownerId, beamRow);
                if (await SendWorldCreate(viewer, effectId, () => InstanceEntities.CreateObject(effectId,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), null, still: CanHeal, wake: true, awaitBirth: false))
                    visual = StagedAttack.Visual(viewer, effectId);
            }
            await SendWorldRecord(viewer, ownerId, [], null, atGate: () =>
            {
                if (!CanHeal()) return null;
                carry += owner.MaxLife * (rate / 6000d) * .2;
                uint restored = (uint)Math.Min(owner.MaxLife - owner.Life, Math.Floor(carry));
                if (restored == 0) return null;
                owner.Life += restored;
                carry -= restored;
                return InstanceProtocol.LifeUpdate(ownerId, owner.Life);
            });
            StagedAttack.After(viewer, .2, Tick);
        }
    }
}
