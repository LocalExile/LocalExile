using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

internal static class ErsiVolatileRing
{
    internal const int Slam = 11218, Impact = 11219;
    const int Summon = 11226, Detonate = 11196;
    const double ClipSeconds = 3.166, ContactSeconds = 2.4, DaemonLifetime = 5;
    const string SeedArt = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/seed_volatiles/seed_thorn.ao";
    const string BlastArt = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/seed_volatiles/blast_thorn.ao";

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 8637 && effect == Slam;
    internal static bool IsChild(int effect) => effect is Impact or 11220 or 10180 or Summon or 11189;

    internal static async Task Resolve(Player player, uint id, SpawnedMonster boss, int action, (int X, int Y) origin,
        (int X, int Y) aim, double start, double duration, ushort sequence)
    {
        if (boss.Kit.FirstOrDefault(skill => skill.Effect == Impact)?.Attack is not { } impact
            || !await WaitMonsterActionTime(player, id, boss, action, start + duration * ContactSeconds / ClipSeconds))
            return;
        var direction = GroundSlamWave.Direction(origin, aim);
        var centre = (origin.X + (int)Math.Round(direction.X * 5.6), origin.Y + (int)Math.Round(direction.Y * 5.6));
        if (!await SendMonsterAction(player, id, boss, action, () => InstanceProtocol.InstantAction(id, impact.SkillId,
                origin.X, origin.Y, centre, targetObjectId: 0, sequence: sequence, triggered: true))) return;
        await MonsterAreaHit(player, id, boss, impact, action, centre, impact.AreaRadius * boss.Effects.AreaScaleFactor, sequence);

        var summon = MonsterSummonOf(SkillsFor(player), Summon, boss.Level);
        if (summon is not { Count: 1 } || Monsters.Find(summon.Variety) is not { Supported: true } variety) return;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterPresent(player, id, boss);
        var blast = BossKits.AttackFor(player, variety, boss.Level, Detonate, SkillCatalog.FirstSkillId);
        var conversion = GolemData.Skill(SkillsFor(player), Detonate, boss.Level).Stats
            .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToFire);
        blast = blast with
        {
            Effect = Detonate, AreaRadius = 13, AreaHitsAllPlayers = true,
            Damage = blast.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire, conversion)).Round(),
        };
        var sites = new HashSet<(int X, int Y)>();
        for (int i = 0; i < 9 && Current(); i++)
        {
            double angle = Math.Atan2(direction.Y, direction.X) + i * Math.Tau / 9;
            var point = (centre.Item1 + (int)Math.Round(25 * Math.Cos(angle)),
                centre.Item2 + (int)Math.Round(25 * Math.Sin(angle)));
            var at = CampaignBossHelpers.WalkableNear(player, point);
            if (!sites.Add(at) || player.Barrier.Contains(at)) continue;
            uint daemon = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                log: false, nonBlocking: true, instanceOwned: true, ownedCurrent: Current, owned: (_, child) =>
                {
                    child.NoRewards = true;
                    child.DamageImmune = true;
                    child.ScriptHeld = true;
                    child.SummonerId = id;
                });
            if (daemon == 0) continue;
            var effects = new List<CampaignBossHelpers.TimedEffect>();
            double deadline = AreaTime(player) + DaemonLifetime;
            await CampaignBossHelpers.SpawnTimedEffect(player, effects, at, SeedArt, deadline);
            SendAfter(player, .05, () => Watch(daemon, at, deadline, effects));
        }

        async Task Watch(uint daemon, (int X, int Y) at, double deadline, List<CampaignBossHelpers.TimedEffect> effects)
        {
            try
            {
                while (Current() && AreaTime(player) < deadline)
                {
                    double now = AreaTime(player);
                    if (Peers().Any(peer => ArenaHazards.Distance(at, peer.Walk.Position(now)) <= 10))
                    {
                        await AreaDelay(player, .55);
                        if (!Current()) return;
                        await CampaignBossHelpers.ExpireEffects(player, effects, double.PositiveInfinity);
                        await CampaignBossHelpers.SpawnTimedEffect(player, effects, at, BlastArt, AreaTime(player) + 1);
                        await Task.WhenAll(Peers().Select(peer => ArenaHazards.Hit(peer, id, boss, blast,
                            spot => ArenaHazards.Distance(at, spot) <= blast.AreaRadius, Current)));
                        await AreaDelay(player, 1);
                        return;
                    }
                    await AreaDelay(player, .05);
                }
            }
            finally
            {
                if (ReferenceEquals(player.Instance, instance))
                {
                    await CampaignBossHelpers.ExpireEffects(player, effects, double.PositiveInfinity);
                    await CampaignBossHelpers.RetireMonsters(player, [daemon]);
                }
            }
        }

        IEnumerable<Player> Peers() => instance.Presence.PlayersExcept(player.Id).Prepend(player)
            .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance) && peer.PlayerLife > 0);
    }
}
