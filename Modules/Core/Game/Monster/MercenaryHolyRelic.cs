using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const int MercenarySummonHolyRelic = 9792, MercenaryHolyRelicVariety = 7184, MercenaryRelicNova = 9927;
    const ushort HolyRelicRegenerationBuff = 1181;

    sealed record MercenaryRelic(uint Id, SpawnedMonster Body, MonsterAttack Nova, double Cooldown, double Duration,
        int TriggerChance, int AllyRatePerMinute, int MinionRatePerSecond)
    {
        public double ReadyAt;
    }

    sealed record RelicRegen(double Since, double Until, double PerSecond);
    static readonly RuleTable<SpawnedMonster, MercenaryRelic> MercenaryHolyRelics = new();
    static readonly RuleTable<SpawnedMonster, RelicRegen> MercenaryRelicRegeneration = new();

    static SkillCatalog.MonsterSummonInfo? MercenaryHolyRelicSummon(SkillCatalog catalog, int effect, byte level)
    {
        int limit = NativeMonsterStat(NativeMonsterSkillStats(catalog, effect, level), Stat.BaseNumberOfRelicsAllowed);
        if (limit <= 0 || Monsters.Find(MercenaryHolyRelicVariety) is not { Supported: true }) return null;
        return new(MercenaryHolyRelicVariety, 1, 0, NoRewards: true, catalog.CastTimeMs(effect) / 1000d,
            catalog.CooldownMs(effect, catalog.MaxLevelAt(effect, level)) / 1000d)
        {
            Limit = limit,
            DiesWithParent = true,
            DiesWhenParentDeleted = true,
        };
    }

    static MonsterAttack MercenaryRelicNovaAttack(Player player, MonsterCatalog.Variety variety, byte level)
    {
        var catalog = SkillsFor(player);
        var stats = GolemData.Skill(catalog, MercenaryRelicNova, level).Stats;
        // The nova has no explicit base radius stat and uses the same base as the player's relic.
        double radius = BossKits.AreaRadius(catalog, MercenaryRelicNova, level) ?? SkillArea.Radius(10,
            key => stats.GetValueOrDefault(key), spell: true);
        return BossKits.AttackFor(player, variety, level, MercenaryRelicNova, 0x4000) with
        {
            Effect = MercenaryRelicNova,
            Spell = true,
            AreaRadius = radius,
        };
    }

    static void RegisterMercenaryRelicLocked(Player player, SpawnedMonster owner, uint id, SpawnedMonster body, MonsterAttack nova)
    {
        var catalog = SkillsFor(player);
        var summon = NativeMonsterSkillStats(catalog, MercenarySummonHolyRelic, owner.Level);
        var stats = NativeMonsterSkillStats(catalog, MercenaryRelicNova, body.Level);
        int Nova(uint key) => NativeMonsterStat(stats, key);
        int Summon(uint key) => NativeMonsterStat(summon, key);
        double cooldown = catalog.CooldownMs(MercenaryRelicNova, catalog.MaxLevelAt(MercenaryRelicNova, body.Level)) / 1000d;
        System.Diagnostics.Debug.Assert(cooldown > 0 && Nova(Stat.HolyRelicTriggerOnParentAttackPct) > 0);
        MercenaryHolyRelics.AddOrUpdate(owner, new(id, body, nova, cooldown, Nova(Stat.BaseSkillEffectDuration) / 1000d,
            Nova(Stat.HolyRelicTriggerOnParentAttackPct), Summon(Stat.HolyRelicNovaLifeRegenerationRatePerMinute),
            Summon(Stat.HolyRelicNovaMinionLifeRegenerationRatePerSecond)));
    }

    static void FollowMercenaryRelic(Player player, SpawnedMonster owner, MercenaryRelic relic, double now)
    {
        var child = relic.Body;
        var goal = owner.Walk.Position(now);
        if (child.Asleep || owner.Dead || owner.Life == 0 || now < relic.ReadyAt
            || Dist(child.Walk.Destination, goal) < 10 || Dist(child.Walk.Position(now), goal) <= 12) return;
        _ = AreaFrames.Start(() => MonsterPresent(player, relic.Id, child)
            ? Act6To8Driver.MoveToward(player, relic.Id, child, goal, now) : Task.CompletedTask);
    }

    static void MercenaryRelicOnAttackHitLocked(Player player, SpawnedMonster owner, double now)
    {
        if (!owner.Hostile || owner.Dead || owner.Life == 0 || !MercenaryHolyRelics.TryGetValue(owner, out var relic)
            || now < relic.ReadyAt || !MonsterPresent(player, relic.Id, relic.Body)
            || !GameServer.Core.World.RandomRolls.Chance(relic.TriggerChance, 100, AreaRng(player))) return;
        var area = player.Area;
        var centre = relic.Body.Walk.Position(now);
        double radius = relic.Nova.AreaRadius * relic.Body.Effects.AreaScaleFactor;
        relic.ReadyAt = now + relic.Cooldown;
        foreach (var (allyId, ally) in area.Monsters)
        {
            if (!ally.Hostile || ally.Dead || ally.Life == 0 || !ReferenceEquals(ally.CombatParticipants, owner.CombatParticipants)
                || Dist(centre, ally.Walk.Position(now)) > radius) continue;
            double rate = ally.SummonerId.HasValue ? relic.MinionRatePerSecond : relic.AllyRatePerMinute / 60d;
            if (rate <= 0 || relic.Duration <= 0) continue;
            double since = now;
            if (MercenaryRelicRegeneration.TryGetValue(ally, out var current) && current.Until > now)
            {
                if (current.PerSecond > rate) continue;
                if (current.PerSecond == rate) since = current.Since;
            }
            MercenaryRelicRegeneration.AddOrUpdate(ally, new(since, now + relic.Duration, rate));
            area.Buffs.ClearRow(allyId, HolyRelicRegenerationBuff);
            area.Buffs.Set(allyId, new(HolyRelicRegenerationBuff, relic.Id, U68: Buff.Seconds(relic.Duration)));
        }
        _ = AreaFrames.Start(async () =>
        {
            bool Current() => ReferenceEquals(player.Area, area) && MonsterPresent(player, relic.Id, relic.Body);
            ushort sequence = player.NextActionSequence();
            if (!await SendWorldRecord(player, relic.Id, () => Current() ? InstanceProtocol.ActionStarted(relic.Id,
                centre.X, centre.Y, centre.X, centre.Y, relic.Nova.SkillId, sequence, player.MonsterOrderFlags) : null)) return;
            foreach (var peer in AreaPlayers(player).ToArray())
                await MonsterPeerAreaHit(peer, area, relic.Id, relic.Body, relic.Nova, centre, radius, sequence, current: Current);
        });
    }
}
