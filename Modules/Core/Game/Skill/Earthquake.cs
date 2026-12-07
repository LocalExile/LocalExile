using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    // Delayed area hits keep the source gem and weapon when the player moves or unsockets the gem.
    internal sealed record RetainedAreaAttack(SupportedGem Gem, AttackHand Hand, SkillCatalog.Unarmed Weapon,
        AttackAccuracyProfile Accuracy, int CriticalChance, int CriticalMultiplier, int? CriticalVsBlind,
        GroundCritical CriticalVsGround, double HitMore, double AilmentMore, string Phase)
    {
        internal (uint Id, (int X, int Y) At)? ProxyActor { get; init; }
        internal bool MirageProxy { get; init; }
        internal bool AmbushExerted { get; init; }
        internal VaalUseReservation? VaalPayment { get; init; }
        internal ProjectileUse? FissureMortar { get; init; }
        internal WeaponHitTrigger[]? WeaponHitTriggers { get; init; }
    }

    static RetainedAreaAttack CaptureAreaAttack(Player player, ushort skillId, SupportedGem gem, AttackHand hand,
        SkillCatalog.Unarmed weapon, int? offCritical, double hitMore, double ailmentMore, string phase,
        long extraAccuracyIncrease = 0, int extraBaseCrit = 0)
    {
        int? swingCritical = hand == AttackHand.Off ? offCritical : null;
        return new(gem, hand, weapon, SupportedAccuracy(player, skillId, hand, extraAccuracyIncrease),
            SupportedCriticalChance(player, skillId, hand, offCritical, extraIncrease: 0, extraBaseCrit: extraBaseCrit),
            SupportedCriticalMultiplier(player, skillId, weapon),
            SupportedCriticalChanceVsBlinded(player, skillId, release: false, swingCritical, extraIncrease: 0, extraBaseCrit: extraBaseCrit),
            SupportedCriticalChanceVsGround(player, skillId, release: false, swingCritical, extraIncrease: 0, extraBaseCrit: extraBaseCrit),
            hitMore, ailmentMore, phase)
        {
            WeaponHitTriggers = CaptureWeaponHitTriggers(player, skillId, hand, weapon,
                hand == AttackHand.Both ? OffhandWeaponFor(player) : null,
                allowUnarmedCritical: ShieldWeapon(player, skillId) is null && SkillsFor(player).IsMelee(gem.Effect),
                meleeHit: SkillsFor(player).IsMelee(gem.Effect)),
        };
    }

    static RetainedAreaAttack CaptureExertedAreaAttack(Player player, ushort skillId, SupportedGem gem, AttackHand hand,
        SkillCatalog.Unarmed weapon, int? offCritical, double hitMore, double ailmentMore, string phase,
        bool cryExerted, int otherWarcries, int? rallyingDamage, SkillCriticalRoll? critical = null)
    {
        int totalWarcries = (cryExerted ? 1 : 0) + otherWarcries + (rallyingDamage.HasValue ? 1 : 0);
        var playerStats = CharacterPlayerStats(player);
        long exertedAcc = ExertedAttackAccuracyIncrease(totalWarcries, playerStats, gem.Stats);
        int exertedCrit = ActorScale.Saturate((long)ExertedAttackBonusCritPermyriad(totalWarcries, playerStats, gem.Stats)
            + (critical?.AmbushBaseCrit ?? 0));
        var attack = CaptureAreaAttack(player, skillId, gem, hand, weapon, offCritical, hitMore, ailmentMore, phase, exertedAcc, exertedCrit);
        return critical is { AmbushExerted: true }
            ? attack with { AmbushExerted = true, CriticalMultiplier = ActorScale.Saturate((long)attack.CriticalMultiplier + critical.AmbushCritMultiplier) }
            : attack;
    }

    public sealed partial class ProjectileSession
    {
        internal bool EarthquakePending { get; private set; }

        internal void ScheduleEarthquake(long at, Action erupt)
        {
            EarthquakePending = true;
            Runtime.Schedule(at, () =>
            {
                EarthquakePending = false;
                if (Active && Player.PlayerLife != 0) erupt();
            });
        }
    }

    static (double Seconds, int Radius, double HitMore, double AilmentMore) EarthquakeAftershock(Player player, SupportedGem admitted,
        SkillDurationModifiers.Kinds kinds = SkillDurationModifiers.Kinds.None,
        IReadOnlyDictionary<uint, int>? areaStats = null)
    {
        var stats = CharacterPlayerStats(player);
        int PlayerStat(uint key) => stats.GetValueOrDefault(key);
        int Own(uint key) => admitted.Stats.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), PlayerStat, Own, kinds);
        int steps = (int)Math.Floor(seconds * 10 + 1e-9);
        int commonMore = Own(Stat.QuakeSlamFullyChargedExplosionDamagePlusPctFinal);
        double More(uint key) => Math.Max(0, 1 + (commonMore + Own(key) * (double)steps) / 100);
        double areaMore = Math.Max(0, 1 + Own(Stat.EarthquakeSkillAftershockAreaOfEffectPlusPctFinalPer100msDuration) * (double)steps / 100);
        var area = SkillAreaStats(player, areaStats ?? admitted.Stats, admitted.Effect, stats);
        int radius = SkillArea.Radius(28, key => area.GetValueOrDefault(key), spell: false, areaMore);
        return (seconds, radius, More(Stat.EarthquakeSkillAftershockHitDamagePlusPctFinalPer100msDuration),
            More(Stat.EarthquakeSkillAftershockAilmentDamagePlusPctFinalPer100msDuration));
    }

    static void ScheduleEarthquakeAftershockLocked(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem admitted,
        (int X, int Y) centre, ushort sequence, AttackHand hand, SkillCatalog.Unarmed weapon, int? offCritical,
        SkillCriticalRoll critical, double now, double radiusMore, double damageMore, RuthlessUse ruthlessUse, bool cryExerted,
        bool seismicExerted, int? rallyingDamage, (uint Id, (int X, int Y) At)? mirage = null,
        IReadOnlyDictionary<uint, int>? areaStats = null)
    {
        var session = ProjectilesFor(player);
        var vaal = mirage is null ? critical.VaalEarthquake : null;
        if (vaal is null && mirage is null && session.EarthquakePending) return;
        var kinds = vaal is null ? SkillDurationModifiers.Kinds.None : SkillDurationModifiers.Kinds.Vaal;
        var (seconds, radius, hitMore, ailmentMore) = EarthquakeAftershock(player, admitted, kinds, areaStats);
        var source = CaptureExertedAreaAttack(player, skillId, admitted, hand, weapon, offCritical,
            hitMore * damageMore, ailmentMore * damageMore, "aftershock",
            cryExerted, (seismicExerted ? 1 : 0) + (MeleeWarcryTriggersFor(critical)?.Count ?? 0), rallyingDamage, critical);

        if (mirage is not null)
            source = source with { ProxyActor = mirage, MirageProxy = true };

        void Impact((int X, int Y) point, int impactRadius, RetainedAreaAttack attack, Func<bool> current)
        {
            if (!current()) return;
            var hit = AreaSkillHitStrike(player, skillId, gem, point, point, immediate: true, sequence,
                actionToken: null, cooldownUse: null, melee: true, damageMore: 1, excludeMonster: 0, critical,
                channelGeneration: null, targetId: 0, repeat: 0, radiusOverride: impactRadius, once: null, repeatDelay: 0,
                radiusMore, sacrifice: null, swingAt: null, triggeredCurrent: current, discharge: null, strikeIndex: 0,
                firstContactAt: null, ruthlessUse, priorTargets: null, scaledBlastChaos: 0,
                singleStrikeTarget: null, onHit: null, scheduledSession: session, cryExerted, prepaidRawExtra: 0,
                baseChaos: 0, hammer: null, retainedAttack: attack, seismicExerted: seismicExerted, rallyingDamage: rallyingDamage);
            if (!hit.IsCompleted) throw new InvalidOperationException("Scheduled Earthquake contact must not yield.");
            hit.GetAwaiter().GetResult();
        }

        bool Current() => session.Active && player.PlayerLife != 0;
        if (vaal is not { Payment.Executed: true } vaalUse)
        {
            long at = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(now + seconds));
            void Erupt() => Impact(centre, radius, source, Current);
            if (mirage is null) session.ScheduleEarthquake(at, Erupt);
            else session.Runtime.Schedule(at, Erupt);
            return;
        }
        var lease = CaptureGemSourceLifetimeLocked(player, skillId, gem.Effect);
        bool VaalCurrent() => Current() && (lease is null
            ? SameTriggerSource(admitted, SupportedSkill(player, skillId))
            : GemSourceLifetimeCurrentLocked(player, skillId, gem.Effect, lease));
        int Own(uint key) => admitted.Stats.GetValueOrDefault(key);
        var caster = CharacterPlayerStats(player);
        double runSeconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), caster.GetValueOrDefault,
            Own, kinds | SkillDurationModifiers.Kinds.Secondary);
        var step = source with { VaalPayment = vaalUse.Payment, HitMore = damageMore, AilmentMore = damageMore, Phase = "footstep" };
        var aftershock = source with { VaalPayment = vaalUse.Payment };
        session.StartVaalEarthquake(centre, skillId, now, seconds, runSeconds, Own(Stat.VaalEarthquakeMaximumAftershocks),
            VaalCurrent, at => Impact(at, vaalUse.ImpactRadius, step, VaalCurrent),
            at => Impact(at, radius, aftershock, VaalCurrent), radius);
    }
}
