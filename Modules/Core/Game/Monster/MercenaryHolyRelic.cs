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

    sealed record RelicRegen(double Since, double Until, double PerSecond, uint Source);
    static readonly RuleTable<SpawnedMonster, MercenaryRelic> MercenaryHolyRelics = new();
    static readonly RuleTable<SpawnedMonster, RelicRegen> MercenaryRelicRegeneration = new();

    static void ClearMercenaryRelicRegenFor(GameArea area, uint sourceId)
    {
        List<SpawnedMonster> cleared = [];
        foreach (var (ally, regen) in MercenaryRelicRegeneration)
        {
            if (regen.Source != sourceId) continue;
            cleared.Add(ally);
            uint allyId = ally.ObjectId;
            if (allyId != 0) area.Buffs.ClearRow(allyId, HolyRelicRegenerationBuff);
        }
        foreach (var ally in cleared) MercenaryRelicRegeneration.Remove(ally);
    }

    internal static void CleanupMercenaryRelicsOnDeath(GameArea area, uint id, SpawnedMonster monster)
    {
        if (MercenaryHolyRelics.TryGetValue(monster, out var owned))
            ClearMercenaryRelicRegenFor(area, owned.Id);
        MercenaryHolyRelics.Remove(monster);
        foreach (var (owner, relic) in MercenaryHolyRelics.ToArray())
            if (ReferenceEquals(relic.Body, monster))
            {
                ClearMercenaryRelicRegenFor(area, relic.Id);
                MercenaryHolyRelics.Remove(owner);
            }
    }

    internal static void RemoveMercenaryRelicsOnUnload()
    {
        foreach (var (ally, regen) in MercenaryRelicRegeneration)
        {
            if (ally.ActiveArea is not { } area) continue;
            uint id = ally.ObjectId;
            if (id == 0) continue;
            void Remove(GameArea world) => world.Buffs.ClearRow(id, HolyRelicRegenerationBuff);
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        MercenaryRelicRegeneration.Clear();
        MercenaryHolyRelics.Clear();
        MercenaryHolyArmamentTargets.Clear();
    }

    /// <summary>Whether <paramref name="ally"/> belongs to a mercenary's party/retinue: explicitly scoped participants
    /// compare by set, and an unscoped wild mercenary reaches only itself and its own summons. Ordinary map monsters
    /// and unrelated summons are never included.</summary>
    internal static bool MercenaryAllyInParty(SpawnedMonster owner, uint ownerId, SpawnedMonster ally, uint allyId) =>
        ally.Hostile && !ally.Dead && ally.Life > 0
        && (owner.CombatParticipants is { } mine
            ? ally.CombatParticipants is { } theirs && mine.SetEquals(theirs)
            : allyId == ownerId || ally.SummonerId == ownerId);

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
        double cooldown = Math.Max(1, catalog.CooldownMs(MercenaryRelicNova, catalog.MaxLevelAt(MercenaryRelicNova, body.Level))) / 1000d;
        System.Diagnostics.Debug.Assert(cooldown > 0 && Nova(Stat.HolyRelicTriggerOnParentAttackPct) > 0);
        nova = BossKits.ScaleOwnedKit([new MonsterKitSkill(MercenaryRelicNova, nova, 0)], body.Mods.Effects, body.Level)[0].Attack;
        body.Attack = nova;
        double duration = SkillDurationModifiers.Seconds(Nova(Stat.BaseSkillEffectDuration),
            key => body.Effects[key], key => ActorScale.Add(key, Nova(key), Summon(key)));
        double effect = Math.Max(0, 1 + ActorScale.Saturate((long)Summon(Stat.SkillBuffEffectPlusPct)
            + Summon(Stat.HolyRelicBuffEffectPlusPct) + owner.Effects[Stat.SkillBuffEffectPlusPct]
            + owner.Effects[Stat.HolyRelicBuffEffectPlusPct]) / 100d);
        int Rate(int native) => ActorScale.Saturate((long)Math.Round(native * effect));
        int allyRate = Rate(Summon(Stat.HolyRelicNovaLifeRegenerationRatePerMinute));
        int minionRate = Rate(Summon(Stat.HolyRelicNovaMinionLifeRegenerationRatePerSecond));
        MercenaryHolyRelics.AddOrUpdate(owner, new(id, body, nova, cooldown, duration,
            Nova(Stat.HolyRelicTriggerOnParentAttackPct), allyRate, minionRate));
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
        uint ownerId = owner.ObjectId;
        foreach (var (allyId, ally) in area.Monsters)
        {
            if (!MercenaryAllyInParty(owner, ownerId, ally, allyId)
                || Dist(centre, ally.Walk.Position(now)) > radius) continue;
            double rate = ally.SummonerId == ownerId ? relic.MinionRatePerSecond : relic.AllyRatePerMinute / 60d;
            if (rate <= 0 || relic.Duration <= 0) continue;
            double since = now;
            if (MercenaryRelicRegeneration.TryGetValue(ally, out var current) && current.Until > now)
            {
                if (current.PerSecond > rate) continue;
                if (current.PerSecond == rate) since = current.Since;
            }
            MercenaryRelicRegeneration.AddOrUpdate(ally, new(since, now + relic.Duration, rate, relic.Id));
            area.Buffs.ClearRow(allyId, HolyRelicRegenerationBuff);
            area.Buffs.Set(allyId, new(HolyRelicRegenerationBuff, relic.Id, U68: Buff.Seconds(relic.Duration)));
        }
        if (player.Instance is not { } instance) return;
        MonsterAreaAfter(player, area, 0, async () =>
        {
            var view = AreaViewer(player, instance, area);
            if (view is null) return;
            bool Current() => MonsterAreaAlive(area, relic.Id, relic.Body)
                && !MonsterDamageSuppressed(owner, AreaTime(view));
            if (!Current()) return;
            ushort sequence = view.NextActionSequence();
            if (!await SendWorldRecord(view, relic.Id, () => Current() ? InstanceProtocol.ActionStarted(relic.Id,
                centre.X, centre.Y, centre.X, centre.Y, relic.Nova.SkillId, sequence, view.MonsterOrderFlags) : null)) return;
            var struck = new HashSet<uint>();
            foreach (var peer in AreaPlayersIn(instance, area))
                await MonsterPeerAreaHit(peer, area, relic.Id, relic.Body, relic.Nova, centre, radius, sequence,
                    hitOnce: struck, current: Current);
        });
    }
}
