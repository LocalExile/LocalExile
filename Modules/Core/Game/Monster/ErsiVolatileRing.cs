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

    // Area timers can be discarded on unload without resuming the watcher.
    static readonly RuleTable<InstanceState, Dictionary<uint, List<CampaignBossHelpers.TimedEffect>>> Seeds = new();

    static void Retire(InstanceState instance, uint id, Dictionary<uint, List<CampaignBossHelpers.TimedEffect>> seeds)
    {
        var area = instance.World.Area;
        void Remove(GameArea world)
        {
            if (!seeds.Remove(id, out var effects)) return;
            ArenaHazards.RetireObjects(world, [.. effects.Select(effect => effect.Id)]);
            CampaignBossHelpers.RetireMonsters(world, instance.World, [id]);
        }
        if (area.Driven && !area.Owned) area.Defer(Remove);
        else Remove(area);
    }

    internal static void CleanupOnUnload()
    {
        foreach (var (instance, seeds) in Seeds)
        {
            var area = instance.World.Area;
            void Clear(GameArea world)
            {
                foreach (uint id in seeds.Keys.ToArray()) Retire(instance, id, seeds);
            }
            if (area.Driven && !area.Owned) area.Defer(Clear);
            else Clear(area);
        }
    }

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
        blast = BossKits.ApplyNativeConversion(blast) with { Effect = Detonate, AreaRadius = 13, AreaHitsAllPlayers = true };
        var seeds = Seeds.GetOrCreateValue(instance);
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
            seeds.Add(daemon, effects);
            try
            {
                await CampaignBossHelpers.SpawnTimedEffect(player, effects, at, SeedArt, deadline, still: Current);
                SendAfter(player, .05, () => Watch(daemon, at, deadline, effects));
            }
            catch
            {
                Retire(instance, daemon, seeds);
                throw;
            }
        }

        async Task Watch(uint daemon, (int X, int Y) at, double deadline, List<CampaignBossHelpers.TimedEffect> effects)
        {
            // A planted seed belongs to the area even if the player who saw the slam transfers.
            var viewer = player;
            bool Active()
            {
                if (!MonsterPresent(viewer, id, boss))
                {
                    var next = instance.Presence.PlayersSnapshot.FirstOrDefault(peer =>
                        InstancePresence.IsInGame(peer) && ReferenceEquals(peer.Instance, instance) && MonsterPresent(peer, id, boss));
                    if (next is null) return false;
                    viewer = next;
                }
                return instance.World.Area.Monsters.TryGetValue(daemon, out var seed)
                    && !seed.Dead && seed.Life > 0 && seed.SummonerId == id;
            }
            try
            {
                while (Active() && AreaTime(viewer) < deadline)
                {
                    double now = AreaTime(viewer);
                    if (Peers().Any(peer => ArenaHazards.Distance(at, peer.Walk.Position(now)) <= 10))
                    {
                        await AreaDelay(viewer, .55);
                        if (!Active()) return;
                        await CampaignBossHelpers.ExpireEffects(viewer, effects, double.PositiveInfinity);
                        await CampaignBossHelpers.SpawnTimedEffect(viewer, effects, at, BlastArt, AreaTime(viewer) + 1);
                        await Task.WhenAll(Peers().Select(peer => ArenaHazards.Hit(peer, id, boss, blast,
                            spot => ArenaHazards.Distance(at, spot) <= blast.AreaRadius, Active)));
                        await AreaDelay(viewer, 1);
                        return;
                    }
                    await AreaDelay(viewer, .05);
                }
            }
            finally { Retire(instance, daemon, seeds); }
        }

        IEnumerable<Player> Peers() => instance.Presence.PlayersSnapshot
            .Where(peer => InstancePresence.IsInGame(peer) && ReferenceEquals(peer.Instance, instance)
                && peer.PendingTransfer is null && !peer.Paused && !peer.Immune && peer.PlayerLife > 0 && !InGracePeriod(peer));
    }
}
