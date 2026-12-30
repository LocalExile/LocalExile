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
            Damage = MonsterModEffects.ConvertHit(blast.Damage, new DamageConversion()
                .AddSkill(DamageType.Physical, DamageType.Chaos,
                GolemData.Skill(skills, Detonation, monster.Level).Stats
                    .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToChaos))).Round(),
        };
        double opens = start + seconds + underground;
        bool Present(Player viewer) => ReferenceEquals(viewer.Instance, instance) && MonsterPresent(viewer, id, monster);
        Player? Viewer() => LiveAreaPlayer(player, instance);
        bool Casting() => MonsterActionCurrent(player, id, monster, action);
        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * .50597)) return;
        using var submerged = StagedAttack.Submerge(player, id, monster);
        double emerging = MonsterBuffedSkillSeconds(monster, emerge, emerge.Seconds);
        monster.BusyUntil = Math.Max(monster.BusyUntil, opens + emerging);
        await SpawnRing(origin, ring.Int("__col8"), 0);
        if (!await WaitMonsterActionTime(player, id, monster, action, opens)) return;
        if (!await SendMonsterAction(player, id, monster, action, () =>
        {
            end = ArenaHazards.Landing(player, monster, origin, end);
            monster.Walk.Teleport(end.X, end.Y, AreaTime(player));
            submerged.Dispose();
            return InstanceProtocol.ActionStartedNow(id, end.X, end.Y, end.X, end.Y, emerge.SkillId, sequence,
                player.MonsterOrderFlags, targetObjectId: 0);
        })) return;
        if (!await WaitMonsterActionTime(player, id, monster, action, opens + emerging * .04533)) return;
        await MonsterAreaHit(player, id, monster, emerge, action, end,
            emerge.AreaRadius * monster.Effects.AreaScaleFactor, sequence);
        await SpawnRing(end, ring.Int("__col7"), Math.PI / Math.Max(1, ring.Int("__col11")));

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
                var effects = new List<CampaignBossHelpers.TimedEffect>();
                StagedAttack? cleanup = null;
                uint pod = await SpawnMonster(player, daemon, monster.Level, MonsterRarity.Normal, at.X, at.Y,
                    log: false, alone: true, nonBlocking: true, instanceOwned: true, placement: MonsterPlacement.Established,
                    ownedCurrent: Casting, owned: (childId, child) =>
                    {
                        RegisterMonsterSummonLocked(child, id, monster, summon);
                        child.NoRewards = true;
                        cleanup = new StagedAttack(player.Area, area =>
                        {
                            ArenaHazards.RetireObjects(area, [.. effects.Select(effect => effect.Id)]);
                            if (ReferenceEquals(area.Monsters.GetValueOrDefault(childId), child))
                                CampaignBossHelpers.RetireMonsters(area, instance.World, [childId]);
                        });
                        child.DamageImmune = true;
                        child.ScriptHeld = true;
                    });
                if (pod == 0 || cleanup is null)
                {
                    cleanup?.Dispose();
                    continue;
                }
                double expires = AreaTime(player) + 5;
                try
                {
                    if (await CampaignBossHelpers.SpawnTimedEffect(player, effects, at, SeedArt, expires, still: Casting) == 0)
                    {
                        cleanup.Dispose();
                        continue;
                    }
                    StagedAttack.After(player, .05, () => WatchPod(pod, at, expires, effects, cleanup));
                }
                catch
                {
                    cleanup.Dispose();
                    throw;
                }
            }
        }

        async Task WatchPod(uint pod, (int X, int Y) at, double expires,
            List<CampaignBossHelpers.TimedEffect> effects, StagedAttack cleanup)
        {
            using var lifetime = cleanup;
            bool Active(Player peer) => Present(peer) && peer.Area.Monsters.TryGetValue(pod, out var seed)
                && !seed.Dead && seed.Life > 0 && seed.SummonerId == id;
            while (Viewer() is { } viewer && Active(viewer) && AreaTime(viewer) < expires)
            {
                double now = AreaTime(viewer);
                bool triggered = false;
                foreach (var peer in instance.PlayersSnapshot)
                    if (StagedAttack.Eligible(peer, instance) && Dist(at, peer.Walk.Position(now)) <= radius * .67)
                    {
                        triggered = true;
                        break;
                    }
                if (!triggered)
                {
                    await AreaDelay(viewer, .05);
                    continue;
                }
                await AreaDelay(viewer, .55);
                if (Viewer() is not { } current || !Active(current)) return;
                await CampaignBossHelpers.ClearAllEffects(current, effects);
                await CampaignBossHelpers.SpawnTimedEffect(current, effects, at, BlastArt, AreaTime(current) + 1,
                    still: () => Active(current));
                foreach (var peer in instance.PlayersSnapshot)
                    if (StagedAttack.Eligible(peer, instance))
                        await ArenaHazards.Hit(peer, id, monster, blast, spot => Dist(spot, at) <= radius, () => Active(peer));
                await AreaDelay(current, 1);
                return;
            }
        }
    }
}
