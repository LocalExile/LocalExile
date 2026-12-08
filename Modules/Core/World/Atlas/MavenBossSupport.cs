using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using static Game;

namespace GameServer.Modules.Atlas;

internal sealed class MavenBossSupport
{
    internal const int HealEffect = 8207;
    internal const int GuardEffect = 10617;
    internal const ushort GuardBuff = 1302;
    internal const double HealSeconds = 3;
    // The original buff names both recovery stats. The server keeps the previous local 15% heal budget.
    const int RegenerationPerMinute = 300;
    static readonly IReadOnlyDictionary<uint, int> Recovery = new Dictionary<uint, int>
    {
        [Stat.LifeRegenerationRatePerMinutePct] = RegenerationPerMinute,
        [Stat.BaseEnergyShieldRegenerationRatePerMinutePct] = RegenerationPerMinute,
    };
    static readonly MonsterSkillUse Heal = new(MonsterSkillShape.TargetDebuff, MavenWitnessing.MavenBossHealBuffRow,
        HealSeconds, Recovery);

    readonly SemaphoreSlim gate = new(1, 1);
    readonly HashSet<uint> healed = [];
    Pending? pending;
    double nextGuardAt;
    public uint ActorId { get; private set; }

    sealed record Pending(uint TargetId, SpawnedMonster Target, double At, MonsterKitSkill Skill);

    internal static int VarietyFor(bool crucible) => crucible ? 9029 : 9026;

    internal static MonsterKitSkill HealSkill(SkillCatalog catalog, byte level)
    {
        var stats = GolemData.Skill(catalog, HealEffect, level).Stats;
        int range = ActionClasses.SpellActionDistance(HealEffect, stat => stats.GetValueOrDefault(stat));
        return new(HealEffect, new MonsterAttack(0x4000, catalog.CastTimeMs(HealEffect) / 1000d, range, DamagePacket.Empty)
        {
            Effect = HealEffect,
            Spell = true,
            Use = Heal,
        }, 0);
    }

    internal static MonsterKitSkill GuardSkill(SkillCatalog catalog, byte level)
    {
        var stats = GolemData.Skill(catalog, GuardEffect, level).Stats;
        var use = new MonsterSkillUse(MonsterSkillShape.TargetDebuff, GuardBuff,
            stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, stats);
        int range = ActionClasses.SpellActionDistance(GuardEffect, stat => stats.GetValueOrDefault(stat));
        return new(GuardEffect, new MonsterAttack(0x4001, catalog.CastTimeMs(GuardEffect) / 1000d, range, DamagePacket.Empty)
        {
            Effect = GuardEffect,
            Spell = true,
            Use = use,
        }, catalog.CooldownMs(GuardEffect, catalog.MaxLevelAt(GuardEffect, level)) / 1000d);
    }

    internal static bool ApplyGuard(GameArea area, uint id, SpawnedMonster boss, uint source, MonsterKitSkill skill, double now)
    {
        if (!Eligible(boss) || skill.Attack.Use is not { Seconds: > 0 } use) return false;
        int pct = Math.Clamp(use.Stats.GetValueOrDefault(Stat.QuickGuardDamageAbsorbedPct), 0, 100);
        int capacity = use.Stats.GetValueOrDefault(Stat.QuickGuardDamageAbsorbLimit);
        if (pct == 0 || capacity <= 0) return false;
        SetMonsterHitGuard(boss, id, source, GuardBuff, pct, capacity, now + use.Seconds);
        area.Buffs.Set(id, global::BuffRows.Spec(GuardBuff, source, use.Stats, use.Seconds));
        return true;
    }

    internal static bool IsInjured(SpawnedMonster boss) =>
        boss.Life < boss.MaxLife || MonsterEnergyShieldOf(boss) is var shield && shield.Current < shield.Max;

    internal static bool Eligible(SpawnedMonster boss) =>
        MonsterLiving(boss) && !boss.Invulnerable && !boss.WorldHidden && !boss.Asleep;

    internal static void ApplyHeal(Player player, uint id, SpawnedMonster boss, uint actor)
    {
        if (Eligible(boss) && IsInjured(boss))
            MonsterSkills.ApplyBuff(player, id, boss, actor, Heal, HealEffect);
    }

    internal async Task EnsureActor(Player player, (int X, int Y) center)
    {
        if (ActorId != 0 || player.Instance is not { } instance || !gate.Wait(0)) return;
        try
        {
            if (ActorId != 0 || Monsters.Find(VarietyFor(player.Layout.Id == MavenWitnessing.MavenHubAreaId).ToString())
                is not { Supported: true } variety) return;
            byte level = (byte)Math.Clamp(MapRunOf(player)?.Area.Level ?? 73, 1, 100);
            var at = player.Layout.Near((center.X + 6, center.Y - 12));
            bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
            await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y, friendly: true,
                scripted: true, instanceOwned: true, nonBlocking: true, log: false, ownedCurrent: Current,
                extraKit: [HealSkill(SkillsFor(player), level), GuardSkill(SkillsFor(player), level)], owned: (id, actor) =>
                {
                    ActorId = id;
                    actor.DamageImmune = true;
                    actor.NoRewards = true;
                });
        }
        finally { gate.Release(); }
    }

    internal async Task Tick(Player player, IReadOnlyList<uint> candidates)
    {
        if (ActorId == 0 || !gate.Wait(0)) return;
        try
        {
            if (!player.Area.Monsters.TryGetValue(ActorId, out var actor) || !MonsterPresent(player, ActorId, actor)) return;
            double now = AreaTime(player);
            if (pending is { } cast)
            {
                if (now < cast.At) return;
                pending = null;
                if (candidates.Contains(cast.TargetId) && MonsterPresent(player, cast.TargetId, cast.Target)
                    && Eligible(cast.Target)
                    && Dist(actor.Walk.Position(now), cast.Target.Walk.Position(now)) <= cast.Skill.Attack.Range)
                {
                    bool healedTarget = false;
                    bool guardedTarget = false;
                    using (ProjectileMutation(player, advance: false))
                    {
                        if (cast.Skill.Effect == GuardEffect)
                            guardedTarget = ApplyGuard(player.Area, cast.TargetId, cast.Target, ActorId, cast.Skill, now);
                        else if (IsInjured(cast.Target))
                        {
                            ApplyHeal(player, cast.TargetId, cast.Target, ActorId);
                            healedTarget = healed.Add(cast.TargetId);
                        }
                    }
                    if (guardedTarget || healedTarget)
                        await MavenWitnessing.PlayMavenDialog(player, guardedTarget ? "MavenGuardSkill" : "MavenHealSkill", ActorId);
                }
                return;
            }

            var heal = actor.Kit.FirstOrDefault(k => k.Effect == HealEffect);
            var guard = actor.Kit.FirstOrDefault(k => k.Effect == GuardEffect);
            foreach (uint id in candidates)
            {
                if (!player.Area.Monsters.TryGetValue(id, out var boss) || !Eligible(boss) || !IsInjured(boss)) continue;
                var shield = MonsterEnergyShieldOf(boss);
                bool guardNeeded = boss.Life * 100L < boss.MaxLife * 85L || shield.Current * 100L < shield.Max * 85L;
                var skill = guardNeeded && now >= nextGuardAt && guard is not null ? guard
                    : healed.Contains(id) ? null : heal;
                if (skill is null) continue;
                var from = actor.Walk.Position(now);
                var at = boss.Walk.Position(now);
                if (Dist(from, at) > skill.Attack.Range)
                {
                    from = player.Layout.Near((at.X + 6, at.Y - 12));
                    actor.Walk.Teleport(from.X, from.Y, now);
                    await SendWorldRecord(player, ActorId, InstanceProtocol.Teleport(ActorId, from.X, from.Y), null);
                }
                var instance = player.Instance;
                await SendWorldRecord(player, ActorId, [], $"Maven casts boss support {skill.Effect}", atGate: () =>
                {
                    if (!ReferenceEquals(player.Instance, instance) || !MonsterPresent(player, ActorId, actor)
                        || !MonsterPresent(player, id, boss) || !Eligible(boss) || !IsInjured(boss)) return null;
                    double started = AreaTime(player);
                    pending = new(id, boss, started + skill.Attack.Seconds, skill);
                    if (skill.Effect == GuardEffect) nextGuardAt = started + skill.CooldownSeconds;
                    return InstanceProtocol.ActionStarted(ActorId, from.X, from.Y, at.X, at.Y, skill.Attack.SkillId,
                        player.NextActionSequence(), player.MonsterOrderFlags, targetObjectId: id);
                });
                return;
            }
        }
        finally { gate.Release(); }
    }
}
