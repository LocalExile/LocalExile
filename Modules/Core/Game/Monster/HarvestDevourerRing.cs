using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class HarvestDevourerRing
{
    const int Burrow = 2641, Emerge = 2651, Ring = 10176, Shroom = 3549, Detonation = 11195;
    const string SeedArt = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/seed_volatiles/seed_Scale.ao";
    const string BlastArt = "Metadata/Effects/Spells/monsters_effects/LeagueHarvest/harvest_monsters/seed_volatiles/blast_scale.ao";

    internal static bool Handles(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8600 && effect is Burrow or Emerge or Ring or Shroom;
    internal static bool IsCast(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 8600 && effect == Burrow;

    internal static MonsterKitSkill? Build(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        if (effect is not (Burrow or Emerge)) return null;
        var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
        {
            Effect = effect, Use = null, Ranged = true, Range = 45,
            Seconds = SkillsFor(player).CastTimeMs(effect) / 1000d,
        };
        if (effect == Burrow)
            return new(effect, attack with { Damage = DamagePacket.Empty }, MonsterKits.NativeCooldown(player, effect, level));
        return new MonsterKitSkill(effect, attack with
        {
            AreaHitsAllPlayers = true, AreaRadius = BossKits.AreaRadius(SkillsFor(player), effect, level) ?? variety.AttackRange,
        }, 0) { ContinuationOnly = true };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, int action,
        (int X, int Y) origin, (int X, int Y) aim, double start, double seconds, ushort sequence)
    {
        var skills = SkillsFor(player);
        var geometry = ClientTables.TableOrNull("GeometryTrigger")?.Row(165);
        if (geometry is not { } ring || ring.Int("GrantedEffect") != Shroom
            || MonsterSummonOf(skills, Shroom, monster.Level) is not { } summon
            || Monsters.Find(summon.Variety) is not { Supported: true } daemon
            || monster.Kit.FirstOrDefault(skill => skill.Effect == Emerge)?.Attack is not { } emerge) return;

        var instance = player.Instance;
        if (instance is null) return;
        var end = ArenaHazards.Landing(player, monster, origin, aim);
        double underground = GolemData.Skill(skills, Burrow, monster.Level).Stats
            .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        var blast = BossKits.AttackFor(player, daemon, monster.Level, Detonation, 0x4000) with { Effect = Detonation };
        int radius = ClientTables.TableOrNull("GeometryAttack")?.Row(453)?.Int("__col6") ?? 15;
        blast = blast with
        {
            Damage = blast.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Chaos,
                GolemData.Skill(skills, Detonation, monster.Level).Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos))).Round(),
        };
        double opens = start + seconds + underground;
        bool blocking = monster.NonBlocking, immune = monster.DamageImmune;
        bool Present(Player viewer) => ReferenceEquals(viewer.Instance, instance) && MonsterPresent(viewer, id, monster);
        Player? Viewer() => instance.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(peer =>
            ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea);

        try
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * .50597)) return;
            using (ProjectileMutation(player))
            {
                monster.NonBlocking = true;
                monster.DamageImmune = true;
                monster.BusyUntil = Math.Max(monster.BusyUntil, opens + emerge.Seconds);
            }
            await SpawnRing(origin, ring.Int("__col8"), 0);
            if (!await WaitMonsterActionTime(player, id, monster, action, opens)) return;
            if (!await SendMonsterAction(player, id, monster, action, () =>
            {
                monster.Walk.Teleport(end.X, end.Y, AreaTime(player));
                monster.NonBlocking = blocking;
                monster.DamageImmune = immune;
                return InstanceProtocol.ActionStartedNow(id, end.X, end.Y, end.X, end.Y, emerge.SkillId, sequence,
                    player.MonsterOrderFlags, targetObjectId: 0);
            })) return;
            if (!await WaitMonsterActionTime(player, id, monster, action, opens + emerge.Seconds * .04533)) return;
            await MonsterAreaHit(player, id, monster, emerge, action, end,
                emerge.AreaRadius * monster.Effects.AreaScaleFactor, sequence);
            await SpawnRing(end, ring.Int("__col7"), Math.PI / Math.Max(1, ring.Int("__col11")));
        }
        finally
        {
            using (ProjectileMutation(Viewer() ?? player))
            {
                monster.NonBlocking = blocking;
                monster.DamageImmune = immune;
            }
        }

        async Task SpawnRing((int X, int Y) centre, int reach, double offset)
        {
            int count = Math.Clamp(ring.Int("__col11"), 1, 12);
            for (int point = 0; point < count; point++)
            {
                if (!MonsterActionCurrent(player, id, monster, action)) return;
                double angle = offset + Math.Tau * point / count;
                var at = (X: centre.X + (int)Math.Round(reach * Math.Cos(angle)),
                    Y: centre.Y + (int)Math.Round(reach * Math.Sin(angle)));
                if (!player.Layout.WalkableFor(at.X, at.Y, 0) || player.Barrier.Contains(at)) continue;
                uint pod = await SpawnMonster(player, daemon, monster.Level, MonsterRarity.Normal, at.X, at.Y,
                    log: false, alone: true, nonBlocking: true, instanceOwned: true, placement: MonsterPlacement.Established,
                    ownedCurrent: () => Present(player), owned: (_, child) =>
                    {
                        RegisterMonsterSummonLocked(child, id, monster, summon);
                        child.DamageImmune = true;
                        child.ScriptHeld = true;
                    });
                if (pod == 0) continue;
                var effects = new List<CampaignBossHelpers.TimedEffect>();
                double expires = AreaTime(player) + 5;
                await CampaignBossHelpers.SpawnTimedEffect(player, effects, at, SeedArt, expires);
                SendAfter(player, .05, () => WatchPod(pod, at, expires, effects));
            }
        }

        async Task WatchPod(uint pod, (int X, int Y) at, double expires, List<CampaignBossHelpers.TimedEffect> effects)
        {
            try
            {
                while (Viewer() is { } viewer && Present(viewer) && AreaTime(viewer) < expires)
                {
                    var peers = instance.PlayersExcept(viewer.Id).Prepend(viewer).Where(peer =>
                        ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0).ToArray();
                    double now = AreaTime(viewer);
                    if (peers.Any(peer => Dist(at, peer.Walk.Position(now)) <= radius * .67))
                    {
                        await AreaDelay(viewer, .55);
                        if (Viewer() is not { } current || !Present(current)) return;
                        await CampaignBossHelpers.ClearAllEffects(current, effects);
                        await CampaignBossHelpers.SpawnTimedEffect(current, effects, at, BlastArt, AreaTime(current) + 1);
                        await Task.WhenAll(peers.Select(peer => ArenaHazards.Hit(peer, id, monster, blast,
                            spot => Dist(spot, at) <= radius, () => Present(peer))));
                        await AreaDelay(current, 1);
                        return;
                    }
                    await AreaDelay(viewer, .05);
                }
            }
            finally
            {
                if (Viewer() is { } current)
                {
                    await CampaignBossHelpers.ClearAllEffects(current, effects);
                    await CampaignBossHelpers.RetireMonsters(current, [pod]);
                }
            }
        }
    }
}
