using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryDivineIreEffect = 10493;

    static async Task RunMercenaryDivineIre(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double stageSeconds, (int X, int Y) origin, (int X, int Y) aim)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenaryDivineIreEffect, monster.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        int cap = Math.Max(0, Get(Stat.DivineTempestBaseNumberOfNearbyEnemiesToZap)
            + Get(Stat.DivineTempestNumberOfAdditionalNearbyEnemiesToZap));
        double radius = attack.AreaRadius * monster.Effects.AreaScaleFactor;
        double halfWidth = Math.Max(0, (DivineIreBaseBeamWidth + Get(Stat.DivineTempestBeamWidthPlus))
            * DamageFactor(Get(Stat.DivineTempestBeamWidthPlusPct)) / 2);
        var direction = (ProjectileSession.Vector(aim) - ProjectileSession.Vector(origin)).Unit;
        var conversion = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Lightning,
            Get(Stat.SkillPhysicalDamagePctToConvertToLightning));
        attack = attack with { Damage = attack.Damage.Convert(conversion) };
        var zap = attack with { Damage = attack.Damage.Scale(DamageFactor(Get(Stat.DivineTempestDamagePlusPctFinalWhileChannelling))) };
        var area = player.Area;
        bool Current() => MonsterActionCurrent(player, id, monster, action);
        bool Visible((int X, int Y) at) => DivineIreVisible(player, origin, at);
        bool InBeam((int X, int Y) at) => direction.Length > 0 && DivineIreBeamContains(origin, direction, halfWidth, at);
        int stages = 0;
        try
        {
            while (stages < DivineIreMaxStages
                && await WaitMonsterActionTime(player, id, monster, action, startedAt + (stages + 1) * stageSeconds))
            {
                if (!await SendMonsterAction(player, id, monster, action, () =>
                    InstanceEntities.StatsUpdate(id, [(Stat.DivineTempestCurrentNumberOfStages, stages + 1)]))) return;
                stages++;
                if (cap > 0)
                {
                    var contacted = new HashSet<uint>();
                    foreach (var target in AreaPlayers(player))
                        await MonsterPeerAreaHit(target, area, id, monster, zap, origin, radius, sequence,
                            hitOnce: contacted, covers: (_, at) => Current() && contacted.Count < cap && Dist(origin, at) <= radius && Visible(at));
                }
                // shortcut: release as the target leaves the charging radius, until encounter AI timing is available.
                if (Dist(origin, player.Walk.Position(AreaTime(player))) > radius) break;
            }
            if (stages == 0 || !await SendMonsterAction(player, id, monster, action, () =>
            {
                monster.BusyUntil = AreaTime(player) + player.LockstepActionTail;
                return InstanceProtocol.ChannelFinished(id, sequence);
            })) return;

            double hit = DamageFactor((stages - 1) * Get(Stat.DivineTempestHitDamagePlusPctFinalPerStage));
            double ailments = DamageFactor((stages - 1) * Get(Stat.DivineTempestAilmentDamagePlusPctFinalPerStage));
            var beam = attack with { Damage = attack.Damage.Scale(hit), DamagingAilmentFactor = hit > 0 ? ailments / hit : 1 };
            foreach (var target in AreaPlayers(player))
            {
                await MonsterPeerAreaHit(target, area, id, monster, beam, origin, DivineIreBeamLength + halfWidth, sequence,
                    covers: (_, at) => Current() && InBeam(at) && Visible(at));
                await MonsterPeerAreaHit(target, area, id, monster, attack, origin, radius, sequence,
                    covers: (_, at) => Current() && Dist(origin, at) <= radius && !InBeam(at) && Visible(at));
            }
        }
        finally
        {
            if (stages > 0)
                await SendWorldRecord(player, id, [], null, atGate: () =>
                    MonsterPresent(player, id, monster) && (monster.ActionGeneration == action || monster.SwingGeneration is null)
                        ? InstanceEntities.StatsUpdate(id, [(Stat.DivineTempestCurrentNumberOfStages, 0)]) : null);
        }
    }
}
